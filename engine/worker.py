"""One worker per account: one login, one voice connection, one stream.

The tricky parts of the original app all live in this file, because they are
all about the same thing - keeping a single account's voice connection in a
sane state:

  * Discord does not answer when it refuses a join, so we work out *why* from
    the channel itself (hidden, no Connect, full) instead of timing out with
    nothing to show for it.
  * A user can only sit in one voice channel, so everything else is dropped
    before a join - that is what produced "Already connected" errors.
  * A join keeps retrying for a while, because a big E2EE channel honestly
    can take 20-30 seconds to negotiate.
"""

from __future__ import annotations

import asyncio
import time
from typing import Callable, Optional

from .audio import build_audio_source
from .deps import discord, make_bot
from .errors import EngineError
from .log import info, warn
from .loop import LOOP
from .pictures import asset_hash, avatar_hash


def _icon_of(guild) -> str:
    """A server's icon hash, or "" when it has never had one set.

    ``guild.icon`` is an asset, and the window needs the hash inside it
    rather than the whole address, so it is unwrapped in one place.
    """
    if guild is None:
        return ""
    try:
        return asset_hash(getattr(guild, "icon", None))
    except Exception:
        return ""


class AccountWorker:
    def __init__(self, account, on_change: Callable[[], None],
                 captcha_handler=None, captcha_finish=None,
                 on_exit: Optional[Callable[["AccountWorker"], None]] = None,
                 on_playback_end: Optional[Callable[[], None]] = None,
                 on_profile: Optional[Callable[[], None]] = None
                 ) -> None:
        self.acc = account
        self.on_change = on_change
        self.captcha_handler = captcha_handler
        self.captcha_finish = captcha_finish
        self.on_exit = on_exit
        self.on_playback_end = on_playback_end
        # Called once a login has told us the user id and avatar hash, so the
        # account keeps its own picture across restarts.
        self.on_profile = on_profile
        self.bot = None
        # Callables: (account, message) -> None. The chat manager hangs one
        # here so incoming messages reach the window as they arrive.
        self.message_hooks: list = []
        self._busy = False            # a connect/disconnect is in progress
        self._closing = False
        self._voice_task = None
        self._voice_request_id = 0
        self._voice_target = None
        self._source = None           # current outgoing source (for volume)
        self._playing_path = None
        self._playing_volume = 1.0
        self._playing_boost = 1.0
        self._playback_client = None
        self._playback_generation = 0
        self._screen_share_stream = None
        self._screen_share_channel_id = None
        self._screen_share_lock = asyncio.Lock()
        # What the user asked for, separate from what Discord is doing.  A
        # share that drops on its own (a viewer joining, a gateway hiccup) is
        # rebuilt while this stays true; only an explicit stop clears it.
        self._screen_share_wanted = False
        self._screen_share_args = None
        self._screen_share_restart_task = None
        self._screen_share_recovery_task = None
        self._screen_share_generation = 0
        # Serialises voice work for this account so a watchdog rejoin can never
        # race a manual join.
        self._lock = asyncio.Lock()
        self._shutdown_lock = asyncio.Lock()
        self._shutdown_future = None
        self._rejoin_attempts = 0
        self._next_rejoin_at = 0.0

    # ------------------------------------------------------------------
    # lifecycle
    # ------------------------------------------------------------------
    def start(self) -> None:
        LOOP.submit(self._run())

    async def _run(self) -> None:
        try:
            if self._closing:
                return
            self.bot = make_bot(self.captcha_handler)
            self._bind(self.bot)
            await self.bot.start(self.acc.token)
        except asyncio.CancelledError:
            if not self._closing:
                self.acc.error = "The account connection was cancelled."
        except Exception as exc:
            self.acc.logged_in = False
            self.acc.note = ""
            self.acc.error = self._friendly_error(exc)
            if self.captcha_finish is not None:
                self.captcha_finish(self.acc.id, False, self.acc.error)
            warn(f"{self.acc.name} login failed: {exc}")
            self._changed()
        finally:
            was_closing = self._closing
            self._closing = True
            self._cancel_voice_operation()
            if not was_closing:
                self.acc.logged_in = False
                self.acc.auto_rejoin = False
                self.acc.last_intent_guild = None
                self.acc.last_intent_channel = None
                self._clear_voice_state()
                if not self.acc.error:
                    self.acc.error = (
                        "Discord closed the connection. Reconnect this account.")
                self._changed()
            await self._shutdown()
            if self.on_exit is not None:
                try:
                    self.on_exit(self)
                except Exception as exc:
                    warn(f"account cleanup {self.acc.name}: {exc}")

    def stop(self):
        if self._closing:
            return self._shutdown_future
        self._closing = True
        self.acc.auto_rejoin = False
        self._voice_request_id += 1
        self._cancel_voice_operation()
        self._shutdown_future = LOOP.submit(self._shutdown())
        return self._shutdown_future

    def _cancel_voice_operation(self) -> None:
        task = self._voice_task
        if task is None or task.done():
            return
        try:
            LOOP.loop.call_soon_threadsafe(task.cancel)
        except RuntimeError as exc:
            warn(f"{self.acc.name} voice cancellation failed: {exc}")

    async def _shutdown(self) -> None:
        async with self._shutdown_lock:
            bot = self.bot
            async with self._lock:
                try:
                    await self.stop_screen_share()
                except Exception as exc:
                    warn(f"screen-share cleanup {self.acc.name}: {exc}")
                self.stop_playback()
                if bot is None:
                    self.acc.logged_in = False
                    return
                try:
                    voice_clients = list(bot.voice_clients)
                except Exception as exc:
                    warn(f"voice cleanup {self.acc.name}: {exc}")
                    voice_clients = []
                for vc in voice_clients:
                    await self._safe_disconnect(vc)
                try:
                    if not bot.is_closed():
                        await bot.close()
                except Exception as exc:
                    warn(f"close {self.acc.name}: {exc}")
                finally:
                    self.acc.logged_in = False

    def _clear_voice_state(self) -> None:
        self.stop_playback()
        self.acc.voice_guild_id = None
        self.acc.voice_channel_id = None
        self.acc.voice_channel_name = ""
        self.acc.voice_member_count = 0
        self.acc.self_mute = False
        self.acc.self_deaf = False

    # -- finding the real channel and the real connection ----------------

    def _guild_of(self, guild_id):
        if self.bot is None:
            return None
        try:
            return self.bot.get_guild(int(guild_id))
        except (TypeError, ValueError):
            return None

    def _locate_voice_channel(self, guild, channel_id):
        """Find a channel by id, preferring the planned guild but falling back
        to every guild the account is in.

        A blueprint card can outlive a server id (or be read from a cold
        cache), and Discord then answered "voice channel not found" for a
        channel that was plainly there.  The channel is the truth, so look
        for it everywhere before believing the card.
        """
        try:
            key = int(channel_id)
        except (TypeError, ValueError):
            return None
        if guild is not None:
            found = guild.get_channel(key)
            if found is not None:
                return found
        if self.bot is None:
            return None
        for other in self.bot.guilds:
            if guild is not None and getattr(other, "id", None) == getattr(guild, "id", None):
                continue
            found = other.get_channel(key)
            if found is not None:
                return found
        return None

    def _live_voice_client(self):
        """The connection Discord actually has right now, if any."""
        if self.bot is None:
            return None
        for guild in self.bot.guilds:
            vc = guild.voice_client
            if vc is not None and vc.is_connected():
                return vc
        return None

    async def _wait_voice_channel(self, guild, channel_id, timeout: float = 3.0):
        """Wait for the voice client to really sit in that channel.

        ``connect`` on the channel and ``change_voice_state`` both return
        when Discord accepts the request, not when the VOICE_STATE_UPDATE
        arrives.  Marking the account as in voice at that moment is what put
        the green dot on accounts that were never actually connected.
        """
        wanted = str(channel_id)
        deadline = time.monotonic() + max(0.2, timeout)
        while time.monotonic() < deadline:
            vc = guild.voice_client if guild is not None else None
            chan = getattr(vc, "channel", None) if vc is not None else None
            if (vc is not None and vc.is_connected() and chan is not None
                    and str(getattr(chan, "id", "")) == wanted):
                return vc
            await asyncio.sleep(0.15)
        return None

    def _reconcile_voice_state(self) -> bool:
        """Make the account's voice fields match the real voice client.

        A dropped or refused connection used to leave ``voice_channel_id``
        set forever, so the window kept saying "in voice" for an account that
        was not.  Returns True when something changed.
        """
        acc = self.acc
        if self.bot is None:
            return False
        vc = self._live_voice_client()
        if vc is None:
            # A client that exists but is still shaking hands is not stale;
            # only clear when there is no client at all.
            if any(guild.voice_client is not None for guild in self.bot.guilds):
                return False
            if not (acc.voice_channel_id or acc.voice_guild_id
                    or acc.voice_channel_name):
                return False
            self._clear_voice_state()
            return True
        chan = getattr(vc, "channel", None)
        guild = getattr(chan, "guild", None)
        if chan is None or guild is None:
            return False
        if (str(acc.voice_channel_id) == str(chan.id)
                and str(acc.voice_guild_id) == str(guild.id)):
            return False
        acc.voice_guild_id = str(guild.id)
        acc.voice_channel_id = str(chan.id)
        acc.voice_channel_name = chan.name
        acc.voice_member_count = len(getattr(chan, "members", []) or [])
        if getattr(acc, "follow_voice_moves", False):
            # Normal mode: the room the account is really in is the new
            # target, so the watchdog can never drag it back to the wire.
            acc.last_intent_guild = str(guild.id)
            acc.last_intent_channel = str(chan.id)
        return True

    @staticmethod
    def _friendly_error(exc: Exception) -> str:
        text = str(exc)
        low = text.lower()
        if "captcha" in low:
            return "Captcha required - verify this account (phone/email)"
        if "unauthorized" in low or "401" in text:
            return "Invalid token (wrong, expired or regenerated)"
        if "rate limit" in low or "429" in text:
            return "Rate limited by Discord - wait a minute and retry"
        # Discord uses 40002 for accounts that must complete phone or email
        # verification before they can accept an invite. This is an account
        # verification gate, not an hCaptcha challenge, so the embedded
        # CAPTCHA window will not be opened for it.
        if "40002" in text or "verify your account" in low:
            return ("Discord requires phone or email verification for this account "
                    "(40002). Verify it in Discord, then retry.")
        if "forbidden" in low or "403" in text:
            return "Discord refused the login (403)"
        if "cloudflare" in low or "cloudflare" in low:
            return "Blocked by Cloudflare - try a different network"
        if "cannot connect" in low or "connection" in low:
            return "Could not reach Discord - check the connection"
        return text or exc.__class__.__name__

    # ------------------------------------------------------------------
    # gateway events
    # ------------------------------------------------------------------
    def _bind(self, bot) -> None:
        acc = self.acc

        @bot.event
        async def on_ready():
            acc.logged_in = True
            self.acc.error = ""
            self.acc.note = ""
            if self.captcha_finish is not None:
                self.captcha_finish(acc.id, True, "Discord accepted the response.")
            user = getattr(bot, "user", None)
            if user is not None:
                self.acc.user_id = str(user.id)
                self.acc.tag = str(user)
                try:
                    self.acc.avatar = avatar_hash(user)
                except Exception:
                    self.acc.avatar = ""
            self.acc.guilds = {str(g.id): g.name for g in self.bot.guilds}
            self.acc.guild_icons = {str(g.id): _icon_of(g) for g in self.bot.guilds}
            if self.on_profile is not None:
                try:
                    self.on_profile()
                except Exception as exc:
                    warn(f"profile save: {exc}")
            info(f"{self.acc.name} is online as {self.acc.tag}")
            if acc.ghost:
                # Reconnects arrive here with a fresh presence; put the account
                # back to invisible so ghost mode survives a gateway reset.
                await self.set_ghost(True)
            self._changed()

        @self.bot.event
        async def on_guild_join(guild):
            self.acc.guilds[str(guild.id)] = guild.name
            self.acc.guild_icons[str(guild.id)] = _icon_of(guild)
            self._changed()

        @self.bot.event
        async def on_guild_remove(guild):
            self.acc.guilds.pop(str(guild.id), None)
            self.acc.guild_icons.pop(str(guild.id), None)
            self._changed()

        @self.bot.event
        async def on_message(message):
            # The chat page keeps one channel open at a time; it picks out
            # the messages it cares about itself.  A hook that throws must
            # never take the gateway down with it.
            for hook in list(self.message_hooks):
                try:
                    hook(acc, message)
                except Exception:
                    pass

        @self.bot.event
        async def on_voice_state_update(member, before, after):
            acc = self.acc
            if self.bot.user is None:
                return
            if member.id != self.bot.user.id:
                # Somebody else moved - only the member count we display
                # changes, and only if it happened in our channel.
                if acc.voice_channel_id:
                    for chan in (before.channel, after.channel):
                        guild = getattr(chan, "guild", None)
                        if guild is not None and str(guild.id) == str(acc.voice_guild_id):
                            live = guild.get_channel(int(acc.voice_channel_id))
                            if live is not None:
                                acc.voice_member_count = len(
                                    getattr(live, "members", []) or [])
                                self._changed()
                            break
                return

            if (self._screen_share_stream is not None
                    and (after.channel is None
                         or str(after.channel.id)
                         != self._screen_share_channel_id)):
                try:
                    await self.stop_screen_share()
                except Exception as exc:
                    acc.screen_share_error = str(exc)
                    warn(f"{acc.name} screen-share cleanup failed: {exc}")

            if after.channel is not None:
                acc.voice_guild_id = str(after.channel.guild.id)
                acc.voice_channel_id = str(after.channel.id)
                acc.voice_channel_name = after.channel.name
                acc.voice_member_count = len(
                    getattr(after.channel, "members", []) or [])
                acc.self_mute = bool(after.self_mute)
                acc.self_deaf = bool(after.self_deaf)
                if getattr(acc, "follow_voice_moves", False):
                    acc.last_intent_guild = acc.voice_guild_id
                    acc.last_intent_channel = acc.voice_channel_id
                    acc.last_intent_mute = acc.self_mute
                    acc.last_intent_deaf = acc.self_deaf
                    acc.auto_rejoin = True
                acc.error = ""
                if acc.note.startswith("joining voice"):
                    acc.note = ""
            else:
                self.stop_playback()
                acc.voice_guild_id = None
                acc.voice_channel_id = None
                acc.voice_channel_name = ""
                acc.self_mute = False
                acc.self_deaf = False
                if getattr(acc, "follow_voice_moves", False):
                    # A channel-less voice update may be the first half of a
                    # move. Do not let the watchdog reconnect to the previous
                    # wire before Discord reports the destination.
                    acc.auto_rejoin = False
                    acc.last_intent_guild = None
                    acc.last_intent_channel = None
                    self._changed()
                    return
                if (acc.auto_rejoin and acc.last_intent_guild
                        and acc.last_intent_channel and not self._busy
                        and not self._closing):
                    asyncio.create_task(self._delayed_rejoin())

            self._changed()

    async def _delayed_rejoin(self, delay: float = 2.0) -> None:
        await asyncio.sleep(delay)
        await self.rejoin_if_needed()

    # ------------------------------------------------------------------
    # voice
    # ------------------------------------------------------------------
    async def start_screen_share(self, mode: str, media_path: str = "",
                                 loop: bool = False) -> dict:
        mode = (mode or "").strip().lower()
        async with self._screen_share_lock:
            if self._screen_share_stream is not None:
                await self._stop_screen_share_unlocked()
            self._screen_share_args = (mode, media_path, bool(loop))
            self._screen_share_wanted = True
            result = await self._start_screen_share_unlocked()
            return result

    async def _start_screen_share_unlocked(self) -> dict:
        """Open one stream.  The caller holds ``_screen_share_lock``."""
        from . import deps
        from .private_libs.screenshare import create_source

        args = self._screen_share_args
        if not args:
            raise EngineError("No screen share is configured.",
                              "screen_share_unavailable")
        mode, media_path, loop = args
        if deps.NativeVoiceClient is None or deps.StreamClient is None:
            detail = deps.SCREEN_SHARE_ERR or "native voice support is unavailable"
            raise EngineError("Screen sharing is unavailable: " + detail,
                              "screen_share_unavailable")
        voice_client = self._live_voice_client()
        channel = getattr(voice_client, "channel", None)
        if (voice_client is None or not voice_client.is_connected()
                or channel is None):
            raise EngineError("Join a voice channel before starting a share.",
                              "not_in_voice")

        # Building the source probes encoders and spawns ffmpeg.  That is
        # blocking work, so it runs in a thread: doing it on the event
        # loop froze every account's voice/heartbeat while a share started.
        try:
            source = await asyncio.to_thread(
                create_source, mode, media_path, loop)
        except EngineError as exc:
            self.acc.screen_share_error = str(exc)
            self._changed()
            raise
        except Exception as exc:
            message = "Could not prepare the screen share: %s" % exc
            self.acc.screen_share_error = message
            self._changed()
            warn("%s screen-share preparation failed: %s" % (
                self.acc.name, exc))
            raise EngineError(message, "screen_share_start_failed") from exc
        stream = None
        try:
            stream = await asyncio.wait_for(
                voice_client.create_stream(cls=deps.StreamClient),
                timeout=60.0)

            # ``create_stream`` returns a registered client instead of making
            # a new one.  If a previous share left a stopped client behind,
            # that object is not connected and play() would fail at once; drop
            # it and ask again before giving up.
            try:
                connected = bool(stream.is_connected())
            except Exception:
                connected = True
            if not connected:
                try:
                    await stream.disconnect(force=True)
                except Exception:
                    pass
                try:
                    stream.cleanup()
                except Exception:
                    pass
                stream = await asyncio.wait_for(
                    voice_client.create_stream(cls=deps.StreamClient),
                    timeout=60.0)

            self._screen_share_generation += 1
            generation = self._screen_share_generation

            # Store the stream before playing: an immediate ``after`` callback
            # (a source that dies at once) must recognise this stream and
            # schedule a restart instead of being ignored as "not mine".
            self._screen_share_stream = stream
            self._screen_share_channel_id = str(channel.id)
            self.acc.screen_sharing = True
            self.acc.screen_share_mode = mode
            self.acc.screen_share_error = ""

            # The stop path has already told the old player to finish; give it
            # a moment before play() refuses with "already playing media".
            await self._wait_stream_idle(stream)
            await self._play_on_stream(stream, source, generation)
        except Exception as exc:
            if self._screen_share_stream is stream:
                self._screen_share_stream = None
                self._screen_share_channel_id = None
                self.acc.screen_sharing = False
                self.acc.screen_share_mode = ""
            if stream is not None:
                try:
                    await stream.disconnect(force=True)
                except Exception as cleanup_error:
                    warn(f"{self.acc.name} stream cleanup failed: "
                         f"{cleanup_error}")
                try:
                    stream.cleanup()
                except Exception:
                    pass
            try:
                source.cleanup()
            except Exception as cleanup_error:
                warn(f"{self.acc.name} media cleanup failed: "
                     f"{cleanup_error}")
            raise EngineError("Could not start screen sharing: " + str(exc),
                              "screen_share_start_failed") from exc

        self._changed()
        return {"mode": mode, "channel_id": str(channel.id)}

    async def stop_screen_share(self) -> bool:
        async with self._screen_share_lock:
            self._screen_share_wanted = False
            self._screen_share_args = None
            self._cancel_screen_share_restart()
            self._cancel_screen_share_recovery()
            return await self._stop_screen_share_unlocked()

    async def _stop_screen_share_unlocked(self) -> bool:
        stream = self._screen_share_stream
        self._screen_share_wanted = False
        self._screen_share_args = None
        self._cancel_screen_share_restart()
        self._cancel_screen_share_recovery()
        if stream is None:
            return False

        self._screen_share_stream = None
        self._screen_share_channel_id = None
        self.acc.screen_sharing = False
        self.acc.screen_share_mode = ""
        self.acc.screen_share_error = ""
        self._changed()

        failure = None
        try:
            stream.stop()
        except Exception as exc:
            failure = exc
        try:
            await stream.disconnect(force=True)
        except Exception as exc:
            if failure is None:
                failure = exc
        # The library keeps a stopped stream client in its state cache until
        # cleanup() is called, and create_stream() then hands that dead object
        # back instead of opening a new one.  Any later Start would connect to
        # nothing and fail instantly - the usual "changing the source kills
        # the share" report.
        try:
            stream.cleanup()
        except Exception:
            pass
        if failure is not None:
            raise EngineError("Could not stop screen sharing: " + str(failure),
                              "screen_share_stop_failed") from failure
        return True

    def _cancel_screen_share_restart(self) -> None:
        task = self._screen_share_restart_task
        self._screen_share_restart_task = None
        if task is not None and not task.done():
            task.cancel()

    def _cancel_screen_share_recovery(self) -> None:
        task = self._screen_share_recovery_task
        self._screen_share_recovery_task = None
        if task is not None and not task.done():
            task.cancel()

    async def _play_on_stream(self, stream, source, generation) -> None:
        def after(error):
            LOOP.task(self._screen_share_finished(stream, error, generation))

        # A reconnected stream can still remember the video codec of the
        # previous RTC transport.  play() only calls start_video() while the
        # codec is empty, so without this reset the transport would never be
        # renegotiated and viewers got a live card with no picture.
        try:
            if getattr(stream, "_video_codec", None) is not None:
                await stream.stop_video()
        except Exception as exc:
            warn(f"{self.acc.name} could not reset video transport: {exc}")

        # ``preview_provider=MISSING`` lets the native client build the
        # Discord preview from the media source itself, so the card does not
        # show a black rectangle before anyone starts watching.
        stream.play(source, after=after, bitrate=128,
                    video_bitrate=4_000_000)

    @staticmethod
    async def _wait_stream_idle(stream, timeout: float = 6.0) -> None:
        """Wait until the stream has no player running (or give up quietly)."""
        loop = asyncio.get_running_loop()
        deadline = loop.time() + timeout
        while loop.time() < deadline:
            try:
                if not stream.is_playing():
                    return
            except Exception:
                return
            await asyncio.sleep(0.1)

    @staticmethod
    def _stream_needs_reconnect(stream) -> bool:
        """True while the library is still bouncing or rebuilding a stream.

        A viewer joining makes the stream RTC transport unavailable for a
        moment.  The native ``StreamClient`` handles that itself: it stops
        playback, marks the stream unavailable, and reconnects when Discord
        announces it again.  Racing it with our own teardown/reconnect is
        what made the share blink and restart in a loop.
        """
        try:
            if bool(getattr(getattr(stream, "stream", None),
                            "unavailable", False)):
                return True
        except Exception:
            pass
        try:
            if bool(getattr(stream, "_reconnect_on_available", False)):
                return True
        except Exception:
            pass
        try:
            return not bool(stream.is_connected())
        except Exception:
            return False

    def _schedule_screen_share_resume(self, stream, generation) -> None:
        task = self._screen_share_recovery_task
        if task is not None and not task.done():
            return
        self._screen_share_recovery_task = asyncio.create_task(
            self._resume_screen_share(stream, generation))

    async def _resume_screen_share(self, stream, generation) -> None:
        """Wait out a transport bounce, then restart the media.

        The native client owns the RTC reconnect.  We only rebuild the media
        source once it is connected again; if it never comes back we drop the
        dead stream and ask for a completely fresh one.  There is deliberately
        no 3-second "is it alive?" teardown here: that watchdog used to kill a
        perfectly healthy reconnect before it could finish.
        """
        loop = asyncio.get_running_loop()
        deadline = loop.time() + 30.0
        await asyncio.sleep(0.6)
        while True:
            if not self._screen_share_wanted:
                return
            if stream is not self._screen_share_stream:
                return
            if generation != self._screen_share_generation:
                return
            if not self._stream_needs_reconnect(stream):
                if await self._replay_screen_share(stream, generation):
                    return
            if loop.time() >= deadline:
                break
            await asyncio.sleep(0.7)

        await self._drop_screen_share_stream(stream, generation)
        self._schedule_screen_share_restart()

    async def _replay_screen_share(self, stream, generation) -> bool:
        """Build a fresh media source and play it on the same stream.

        Returns True when the media is playing again.  False means the caller
        should keep waiting (the transport bounced, or the share was stopped
        while ffmpeg was starting).
        """
        from .private_libs.screenshare import create_source

        args = self._screen_share_args
        if not args:
            return False
        mode, media_path, loop = args
        try:
            source = await asyncio.to_thread(
                create_source, mode, media_path, loop)
        except Exception as exc:
            warn(f"{self.acc.name} could not rebuild screen-share media: "
                 f"{exc}")
            await self._drop_screen_share_stream(stream, generation)
            self._schedule_screen_share_restart()
            return False

        # Wait for the old player before taking the lock: a Stop press must
        # never sit behind this delay.
        await self._wait_stream_idle(stream)

        failure = None
        async with self._screen_share_lock:
            if (not self._screen_share_wanted
                    or stream is not self._screen_share_stream
                    or generation != self._screen_share_generation):
                source.cleanup()
                return False
            if self._stream_needs_reconnect(stream):
                # It dropped again while ffmpeg was starting.  Leave the
                # source for the resume loop rather than playing into a
                # half-open transport.
                source.cleanup()
                return False
            self._screen_share_generation += 1
            new_generation = self._screen_share_generation
            try:
                await self._play_on_stream(stream, source, new_generation)
            except Exception as exc:
                failure = exc
                try:
                    source.cleanup()
                except Exception:
                    pass
            else:
                self.acc.screen_sharing = True
                self.acc.screen_share_mode = mode
                self.acc.screen_share_error = ""
                self.acc.note = ""
                info(f"{self.acc.name} screen share resumed")
            self._changed()
        if failure is not None:
            warn(f"{self.acc.name} could not resume screen share: {failure}")
            await self._drop_screen_share_stream(stream, new_generation)
            self._schedule_screen_share_restart()
            return False
        return True

    async def _drop_screen_share_stream(self, stream, generation) -> None:
        async with self._screen_share_lock:
            if stream is not self._screen_share_stream:
                return
            if generation != self._screen_share_generation:
                return
            self._screen_share_stream = None
            self._screen_share_channel_id = None
            self.acc.screen_sharing = self._screen_share_wanted
            self.acc.screen_share_error = "Reconnecting…"
            self.acc.note = "Screen share dropped; reconnecting…"
            self._changed()
            try:
                await stream.disconnect(force=True)
            except Exception as exc:
                warn(f"{self.acc.name} screen-share stream cleanup failed: "
                     f"{exc}")
            try:
                stream.cleanup()
            except Exception:
                pass

    def _schedule_screen_share_restart(self) -> None:
        task = self._screen_share_restart_task
        if task is not None and not task.done():
            return
        self._screen_share_restart_task = asyncio.create_task(
            self._restart_screen_share())

    async def _restart_screen_share(self) -> None:
        last_error = ""
        for attempt in range(6):
            await asyncio.sleep(min(6.0, 0.8 + attempt * 1.2))
            async with self._screen_share_lock:
                if not self._screen_share_wanted:
                    return
                if not getattr(self.acc, "voice_channel_id", None):
                    # The account left voice; the share cannot be rebuilt.
                    self._screen_share_wanted = False
                    self.acc.screen_sharing = False
                    self.acc.screen_share_error = ""
                    self._changed()
                    return
                try:
                    await self._start_screen_share_unlocked()
                    self.acc.note = ""
                    info(f"{self.acc.name} screen share restarted")
                    return
                except asyncio.CancelledError:
                    raise
                except Exception as exc:
                    last_error = str(exc)
                    self.acc.screen_share_error = last_error
                    warn(f"{self.acc.name} screen-share restart "
                         f"{attempt + 1}/6 failed: {exc}")
                    self._changed()
        async with self._screen_share_lock:
            self._screen_share_wanted = False
            self.acc.screen_sharing = False
            self.acc.screen_share_error = (
                "Screen share kept stopping: " + (last_error or "unknown"))
            self._changed()

    async def _screen_share_finished(self, stream, error,
                                     generation=None) -> None:
        resume = False
        if generation is None:
            generation = self._screen_share_generation

        async with self._screen_share_lock:
            if self._screen_share_stream is not stream:
                return
            if generation != self._screen_share_generation:
                return

            args = self._screen_share_args or ("", "", False)
            mode = args[0]
            loop = bool(args[2]) if len(args) > 2 else False
            continuous = mode in ("image", "black") or loop
            wanted = self._screen_share_wanted
            reconnecting = self._stream_needs_reconnect(stream)

            # A black screen, a still image, or a looping video never runs
            # out.  An error-less end on one of those is a dropped transport
            # (a viewer joining is the usual trigger), not the media ending.
            # If the stream itself went away, the native client is already
            # reconnecting; we wait for it and then replay.  Only a finite,
            # still-connected video is allowed to finish for good.
            resume = wanted and (reconnecting or continuous or error is not None)

            if resume:
                self.acc.screen_sharing = True
                self.acc.screen_share_error = "Reconnecting…"
                self.acc.note = ("Screen share dropped; reconnecting…"
                                 if reconnecting else "Restarting screen share…")
                if error:
                    warn(f"{self.acc.name} screen share ended with an error: "
                         f"{type(error).__name__}: {error}")
                else:
                    info(f"{self.acc.name} screen share ended; waiting for a "
                         f"clean reconnect (mode={mode or '?'} loop={loop})")
            else:
                self._screen_share_stream = None
                self._screen_share_channel_id = None
                self.acc.screen_sharing = False
                self.acc.screen_share_mode = ""
                self.acc.screen_share_error = str(error) if error else ""
                if error:
                    warn(f"{self.acc.name} screen share ended with an error: "
                         f"{type(error).__name__}: {error}")
                else:
                    self._screen_share_wanted = False
                    info(f"{self.acc.name} screen share finished "
                         f"(mode={mode or '?'} loop={loop})")
                try:
                    await stream.disconnect(force=True)
                except Exception as exc:
                    warn(f"{self.acc.name} screen-share stream cleanup "
                         f"failed: {exc}")
                # Drop the dead client from the library's registry; otherwise
                # the next create_stream() returns it instead of connecting.
                try:
                    stream.cleanup()
                except Exception:
                    pass
            self._changed()

        if resume:
            self._schedule_screen_share_resume(stream, generation)


    async def set_ghost(self, on: bool) -> None:
        """Hide this account's presence while it stays connected.

        Discord has no "invisible voice join": the voice-state update that
        joins a channel is the same message that tells the guild you are
        there, so the voice channel always lists the account.  This switch
        only changes presence (``Status.invisible``), which keeps the account
        out of the online member list; it cannot hide it from the voice
        channel.  Sending ``Status.offline`` is rejected by the gateway.
        """
        if self.bot is None or discord is None:
            return
        try:
            status = discord.Status.invisible if on else discord.Status.online
        except Exception:
            return
        try:
            await self.bot.change_presence(status=status)
            self.acc.note = ("Presence hidden" if on else "Presence visible")
        except Exception as exc:
            warn(f"{self.acc.name}: could not change presence: {exc}")
            self.acc.note = "Could not change presence"

    async def connect_voice(self, guild_id: str, channel_id: str,
                            mute: bool, deaf: bool) -> None:
        target = (str(guild_id), str(channel_id), bool(mute), bool(deaf))
        active_task = self._voice_task
        if (active_task is not None and not active_task.done()
                and self._voice_target == target):
            # The exact join is already in flight.  Wait for it instead of
            # asking Discord twice.
            await asyncio.shield(active_task)
            return

        self._voice_request_id += 1
        request_id = self._voice_request_id

        # The connection runs in its own task.  It used to run in the caller's
        # task, and the rejoin watchdog cancelled "the active voice task" -
        # which was the route/spam loop itself.  That cancellation was why a
        # spam route worked for a few hops and then died with no message.
        if active_task is not None and not active_task.done():
            active_task.cancel()

        task = asyncio.create_task(
            self._guarded_connect(request_id, guild_id, channel_id,
                                  mute, deaf))
        self._voice_task = task
        self._voice_target = target
        try:
            await asyncio.shield(task)
        except asyncio.CancelledError:
            current = asyncio.current_task()
            if current is not None and current.cancelling():
                task.cancel()
                raise
            # Superseded by a newer join: the caller is not cancelled, so let
            # it carry on.  The route loop will see the voice state below.
            return
        finally:
            if self._voice_task is task:
                self._voice_task = None
                self._voice_target = None

    async def _guarded_connect(self, request_id: int, guild_id: str,
                               channel_id: str, mute: bool, deaf: bool) -> None:
        async with self._lock:
            if self._closing or request_id != self._voice_request_id:
                return
            try:
                await self._connect_voice(guild_id, channel_id, mute, deaf)
            except asyncio.CancelledError:
                # A newer request replaced this one; it will do the work.
                if self._closing:
                    raise
                return

    async def _connect_voice(self, guild_id: str, channel_id: str,
                             mute: bool, deaf: bool) -> None:
        acc = self.acc
        if self.bot is None:
            return
        if (acc.last_intent_guild != guild_id
                or acc.last_intent_channel != channel_id):
            self._rejoin_attempts = 0
            self._next_rejoin_at = 0.0
        acc.last_intent_guild = guild_id
        acc.last_intent_channel = channel_id
        acc.last_intent_mute = mute
        acc.last_intent_deaf = deaf

        self._busy = True
        try:
            guild = self._guild_of(guild_id)
            channel = self._locate_voice_channel(guild, channel_id)
            if channel is not None:
                # The channel is the truth.  If it lives in a different guild
                # than the card thought, follow the channel there.
                owner = getattr(channel, "guild", None)
                if owner is not None:
                    guild = owner
            if guild is None:
                acc.error = "Guild not found (is this account in it?)"
                acc.auto_rejoin = False
                self._clear_voice_state()
                return

            if channel is None:
                # The cache may simply be cold, so this is a retryable miss,
                # not a dead end.  Do not wipe a real voice state either.
                acc.error = "Voice channel not found"
                acc.note = ""
                self._defer_rejoin()
                self._reconcile_voice_state()
                return
            if (self._screen_share_stream is not None
                    and self._screen_share_channel_id != str(channel.id)):
                await self.stop_screen_share()

            vc = guild.voice_client
            already_there = (str(acc.voice_channel_id) == str(channel_id)
                             and str(acc.voice_guild_id) == str(guild_id)
                             and vc is not None and vc.is_connected()
                             and str(getattr(getattr(vc, "channel", None),
                                             "id", "")) == str(channel_id))
            if already_there:
                await self._apply(guild, channel, mute, deaf)
                acc.voice_channel_name = channel.name
                acc.voice_member_count = len(getattr(channel, "members", []) or [])
                acc.self_mute = mute
                acc.self_deaf = deaf
                acc.error = ""
                acc.note = ""
                self._rejoin_attempts = 0
                self._next_rejoin_at = 0.0
                return

            # Decide the two cases we can decide locally, so a refusal comes
            # back as a sentence instead of a handshake that never finishes.
            blocked = self._voice_blocked(channel)
            if blocked:
                # A refusal we can read off the channel itself will not get
                # better by asking again, so stop the watchdog asking.
                acc.auto_rejoin = False
                acc.error = blocked
                warn(f"{acc.name} voice refused: {blocked}")
                return

            started = time.monotonic()
            acc.error = ""
            acc.note = "joining voice…"
            self._changed()

            # Fast path - already connected elsewhere in this guild.  Discord
            # can just move us, which keeps the existing socket and is quick.
            if vc is not None and vc.is_connected():
                acc.error = ""
                self._changed()
                try:
                    await self._apply(guild, channel, mute, deaf)
                    moved = await self._wait_voice_channel(guild, channel.id, 3.0)
                    if moved is not None:
                        await self._disconnect_other_guilds(guild)
                        acc.voice_guild_id = str(guild.id)
                        acc.voice_channel_id = str(channel.id)
                        acc.voice_channel_name = channel.name
                        acc.voice_member_count = len(
                            getattr(channel, "members", []) or [])
                        acc.self_mute = mute
                        acc.self_deaf = deaf
                        acc.error = ""
                        acc.note = ""
                        self._rejoin_attempts = 0
                        self._next_rejoin_at = 0.0
                        info(f"{acc.name} moved to {channel.name} "
                             f"({time.monotonic() - started:.1f}s)")
                        return
                    warn(f"{acc.name} move to {channel.name} did not land, "
                         "reconnecting")
                except Exception as exc:
                    warn(f"{acc.name} move failed ({exc.__class__.__name__}), "
                         "reconnecting")

            had_voice = await self._disconnect_everywhere()
            if had_voice:
                # Let Discord process the leave before asking to join.  The
                # old 400 ms pause was long enough to feel like a stuck
                # button; the gateway usually settles in well under 100 ms.
                await asyncio.sleep(0.12)

            acc.error = ""
            acc.note = "joining voice…"
            self._changed()
            try:
                # Discord's voice handshake takes 1-8 seconds on a busy
                # connection, and a farm joining many accounts at once pushes
                # the slow end.  The old 12 s ceiling turned a handshake that
                # was about to succeed into "Discord never let us in".
                connect_options = {
                    "self_mute": mute,
                    "self_deaf": deaf,
                    "reconnect": True,
                    "timeout": 30.0,
                }
                from . import deps
                if deps.NativeVoiceClient is not None:
                    connect_options["cls"] = deps.NativeVoiceClient
                await channel.connect(**connect_options)
            except Exception as exc:
                timed_out = (isinstance(exc, asyncio.TimeoutError)
                             or "timeout" in str(exc).lower())
                if "already" in str(exc).lower():
                    await self._disconnect_everywhere()
                    await asyncio.sleep(0.3)
                elif timed_out:
                    # A slow handshake often completes a moment after the
                    # timeout fires.  Disconnecting immediately (which the
                    # last build did) killed joins that were about to land -
                    # that is why moving an account between channels failed.
                    for _ in range(40):
                        await asyncio.sleep(0.2)
                        late = await self._wait_voice_channel(guild, channel.id, 0.4)
                        if late is not None:
                            acc.voice_guild_id = str(guild.id)
                            acc.voice_channel_id = str(channel.id)
                            acc.voice_channel_name = channel.name
                            acc.voice_member_count = len(
                                getattr(channel, "members", []) or [])
                            acc.self_mute = mute
                            acc.self_deaf = deaf
                            acc.error = ""
                            acc.note = ""
                            self._rejoin_attempts = 0
                            self._next_rejoin_at = 0.0
                            info(f"{acc.name} joined {channel.name} "
                                 f"({time.monotonic() - started:.1f}s, late)")
                            return
                    await self._disconnect_everywhere()
                acc.error = self._voice_failure(channel, exc)
                acc.note = ""
                if self._voice_fatal(acc.error):
                    acc.auto_rejoin = False
                else:
                    self._defer_rejoin()
                self._clear_voice_state()
                warn(f"{acc.name} voice failed: {acc.error}")
                return

            # The handshake returning is not proof of a live connection.  Wait
            # for the voice client to actually sit in the channel before the
            # window is told this account is in voice.
            live = await self._wait_voice_channel(guild, channel.id, 2.5)
            if live is None:
                live = self._live_voice_client()
            if live is None:
                acc.error = "Discord did not finish the voice connection"
                acc.note = ""
                self._defer_rejoin()
                self._reconcile_voice_state()
                warn(f"{acc.name} voice did not confirm for {channel.name}")
                return
            live_channel = getattr(live, "channel", None) or channel
            live_guild = getattr(live_channel, "guild", None) or guild
            acc.voice_guild_id = str(getattr(live_guild, "id", guild.id))
            acc.voice_channel_id = str(getattr(live_channel, "id", channel.id))
            acc.voice_channel_name = getattr(live_channel, "name", channel.name)
            acc.voice_member_count = len(
                getattr(live_channel, "members", []) or [])
            acc.self_mute = mute
            acc.self_deaf = deaf
            acc.error = ""
            acc.note = ""
            self._rejoin_attempts = 0
            self._next_rejoin_at = 0.0
            info(f"{acc.name} joined {acc.voice_channel_name} "
                 f"({time.monotonic() - started:.1f}s)")
        except Exception as exc:
            acc.error = self._voice_failure(None, exc)
            if self._voice_fatal(acc.error):
                acc.auto_rejoin = False
            else:
                self._defer_rejoin()
            self._clear_voice_state()
            warn(f"{acc.name} voice failed: {acc.error}")
        finally:
            self._busy = False
            self._changed()

    # -- why a join did not work ---------------------------------------
    def _voice_blocked(self, channel) -> str:
        """A human reason for the refusals we can see before connecting."""
        if channel is None:
            return ""
        guild = getattr(channel, "guild", None)
        me = getattr(guild, "me", None)
        try:
            perms = channel.permissions_for(me)
        except Exception:
            perms = None
        if perms is not None:
            if not getattr(perms, "view_channel", True):
                return "Cannot join: this channel is hidden (no View Channel)"
            if not getattr(perms, "connect", True):
                return "Cannot join: no Connect permission for this channel"
        try:
            limit = int(getattr(channel, "user_limit", 0) or 0)
        except (TypeError, ValueError):
            limit = 0
        me_id = getattr(me, "id", None)
        members = [m for m in (getattr(channel, "members", None) or [])
                   if getattr(m, "id", None) != me_id]
        if limit and len(members) >= limit:
            return f"Cannot join: channel is full ({len(members)}/{limit})"
        return ""

    def _voice_fatal(self, reason: str) -> bool:
        """Refusals that no amount of asking again will get past.

        Auto rejoin exists for the transient things - a dropped socket, a
        full channel, a gateway that went quiet.  A missing permission is
        not one of those, so it turns the retrying off instead of hammering
        Discord every few seconds for the rest of the session.
        """
        low = (reason or "").lower()
        return ("no connect permission" in low or "no view channel" in low
                or "no permission" in low or "not found" in low
                or "hidden" in low)

    def _defer_rejoin(self) -> None:
        self._rejoin_attempts = min(self._rejoin_attempts + 1, 5)
        delay = min(60.0, 5.0 * (2 ** (self._rejoin_attempts - 1)))
        self._next_rejoin_at = time.monotonic() + delay
        info(f"{self.acc.name} voice retry scheduled in {int(delay)}s")

    def _voice_failure(self, channel, exc) -> str:
        text = str(exc).strip() if exc is not None else ""
        low = text.lower()
        name = getattr(channel, "name", None) or "the voice channel"

        if channel is not None:
            blocked = self._voice_blocked(channel)
            if blocked:
                return blocked

        forbidden = getattr(discord, "Forbidden", ()) if discord else ()
        if isinstance(exc, asyncio.TimeoutError) or "timeout" in low:
            return (f"Cannot join {name}: Discord never let us in "
                    "(private, full, or you are blocked)")
        if (forbidden and isinstance(exc, forbidden)) or "403" in text \
                or "forbidden" in low:
            return "Cannot join: no permission for this voice channel"
        if "full" in low or "user limit" in low:
            return "Cannot join: voice channel is full"
        if "already connected" in low:
            return "Already connected to another voice channel"
        if "not found" in low:
            return "Voice channel not found (were you removed from the server?)"
        if "closed" in low or "connection" in low or "websocket" in low:
            return f"Voice connection dropped ({text or 'connection closed'})"
        if not text:
            return f"Cannot join {name}: no answer from Discord"
        return f"Voice error: {text}"

    # -- disconnect helpers --------------------------------------------
    async def _disconnect_everywhere(self, exclude_guild=None) -> bool:
        """Drop every voice connection for this account (one channel max)."""
        if self.bot is None:
            return False
        keep = getattr(exclude_guild, "id", None)
        had_voice = False
        for vc in list(self.bot.voice_clients):
            channel_guild = getattr(getattr(vc, "channel", None), "guild", None)
            if (exclude_guild is not None
                    and getattr(channel_guild, "id", None) == keep):
                continue
            await self._safe_disconnect(vc)
            had_voice = True
        return had_voice

    async def _disconnect_other_guilds(self, keep_guild) -> None:
        await self._disconnect_everywhere(exclude_guild=keep_guild)

    async def _safe_disconnect(self, vc) -> None:
        """Disconnect without waiting out a slow gateway."""
        conn = getattr(vc, "_connection", None)
        if conn is not None:
            try:
                # Disconnect waits for the confirming voice_state_update;
                # shorten it so a silent gateway cannot hold a join for
                # half a minute.
                conn.timeout = min(3.0, float(conn.timeout or 3.0))
            except Exception:
                pass
        try:
            await asyncio.wait_for(vc.disconnect(force=True), timeout=3.0)
        except asyncio.TimeoutError:
            warn(f"{self.acc.name} voice disconnect timed out")
        except Exception as exc:
            warn(f"{self.acc.name} voice disconnect failed: {exc}")

    async def _apply(self, guild, channel, mute: bool, deaf: bool) -> None:
        await guild.change_voice_state(channel=channel, self_mute=bool(mute),
                                       self_deaf=bool(deaf))

    async def apply_state(self, mute: Optional[bool] = None,
                          deaf: Optional[bool] = None) -> None:
        acc = self.acc
        if self.bot is None:
            return
        async with self._lock:
            new_mute = acc.self_mute if mute is None else bool(mute)
            new_deaf = acc.self_deaf if deaf is None else bool(deaf)
            changed = False
            for guild in list(self.bot.guilds):
                vc = guild.voice_client
                if vc is None or not vc.is_connected():
                    continue
                try:
                    channel = guild.get_channel(int(acc.voice_channel_id)) \
                        if acc.voice_channel_id else None
                except (TypeError, ValueError):
                    channel = None
                if channel is None:
                    continue
                try:
                    await self._apply(guild, channel, new_mute, new_deaf)
                    changed = True
                except Exception as exc:
                    acc.error = f"State: {exc}"
            if changed:
                acc.self_mute = new_mute
                acc.self_deaf = new_deaf
        self._changed()

    async def leave_voice(self) -> None:
        acc = self.acc
        acc.auto_rejoin = False
        acc.last_intent_guild = None
        acc.last_intent_channel = None
        self._voice_request_id += 1
        self._voice_target = None
        self._next_rejoin_at = 0.0
        task = self._voice_task
        if task is not None and task is not asyncio.current_task():
            task.cancel()
        if self.bot is None:
            self._clear_voice_state()
            self._changed()
            return
        async with self._lock:
            self._busy = True
            try:
                await self.stop_screen_share()
                self.stop_playback()
                await self._disconnect_everywhere()
            finally:
                self._busy = False
        self._clear_voice_state()
        self._changed()

    async def rejoin_if_needed(self) -> None:
        acc = self.acc
        if not acc.auto_rejoin or self._busy or self._closing or self.bot is None:
            return
        if time.monotonic() < self._next_rejoin_at:
            return
        if not acc.last_intent_guild or not acc.last_intent_channel:
            return
        # Trust the real voice client over the fields the window shows: an
        # account that says "in voice" with no connection is cleared here.
        if self._reconcile_voice_state():
            self._changed()
        guild = self._guild_of(acc.last_intent_guild)
        channel = self._locate_voice_channel(guild, acc.last_intent_channel)
        if channel is not None and getattr(channel, "guild", None) is not None:
            guild = channel.guild
        if guild is None:
            acc.auto_rejoin = False
            acc.error = "Cannot rejoin: this account is no longer in that server."
            self._changed()
            return
        vc = guild.voice_client
        chan = getattr(vc, "channel", None) if vc is not None else None
        if vc is not None and vc.is_connected() and chan is not None:
            if getattr(acc, "follow_voice_moves", False):
                # Normal follow: whatever room Discord shows is the intent.
                # Reconnecting to the old wire here was the bug that pulled
                # an account back after a bot moved it.
                owner = getattr(chan, "guild", None)
                acc.last_intent_guild = str(
                    getattr(owner, "id", acc.last_intent_guild))
                acc.last_intent_channel = str(chan.id)
                return
            if str(getattr(chan, "id", "")) == acc.last_intent_channel:
                return
        await self.connect_voice(acc.last_intent_guild, acc.last_intent_channel,
                                 acc.last_intent_mute, acc.last_intent_deaf)

    async def join_invite(self, invite: str) -> None:
        """Accept an invite with this account; the outcome lands on the account
        itself, so the window can say what happened to each one."""
        acc = self.acc
        acc.note = ""
        if self.bot is None:
            acc.error = "Not connected"
            self._changed()
            return
        code = invite.strip().rstrip("/").split("/")[-1]
        before = set(acc.guilds.keys())
        try:
            await self.bot.accept_invite(code)
            acc.error = ""
            acc.guilds = {str(g.id): g.name for g in self.bot.guilds}
            acc.guild_icons = {str(g.id): _icon_of(g) for g in self.bot.guilds}
            fresh = [name for gid, name in acc.guilds.items() if gid not in before]
            acc.note = "Joined " + (fresh[0] if fresh else "the server")
            if self.captcha_finish is not None:
                self.captcha_finish(acc.id, True, acc.note)
            info(f"{acc.name} accepted invite {code}")
        except Exception as exc:
            acc.error = f"Join: {self._friendly_error(exc)}"
            if self.captcha_finish is not None:
                self.captcha_finish(acc.id, False, acc.error)
            warn(f"{acc.name} invite failed: {exc}")
        self._changed()

    # ------------------------------------------------------------------
    # servers
    # ------------------------------------------------------------------
    async def leave_guild(self, guild_id: str) -> str:
        """Leave one server. Returns "" on success, or a sentence saying why."""
        acc = self.acc
        if self.bot is None:
            acc.error = "Not connected"
            self._changed()
            return acc.error

        try:
            guild = self.bot.get_guild(int(guild_id))
        except (TypeError, ValueError):
            guild = None
        if guild is None:
            acc.error = "Not in that server any more."
            self._changed()
            return acc.error

        # Sitting in the server's voice channel while walking out of it is
        # the kind of thing that leaves a half-dead connection behind.
        if acc.voice_guild_id and str(acc.voice_guild_id) == str(guild_id):
            await self.leave_voice()

        name = guild.name or guild_id
        try:
            await guild.leave()
            acc.guilds.pop(str(guild_id), None)
            acc.error = ""
            info(f"{acc.name} left {name}")
            self._changed()
            return ""
        except Exception as exc:
            acc.error = f"Leave: {self._friendly_error(exc)}"
            warn(f"{acc.name} could not leave {name}: {exc}")
            self._changed()
            return acc.error

    # ------------------------------------------------------------------
    # audio playback
    # ------------------------------------------------------------------
    def _voice_client(self):
        if self.bot is None:
            return None
        for vc in list(self.bot.voice_clients):
            try:
                connected = vc.is_connected()
            except Exception as exc:
                warn(f"{self.acc.name} voice status check failed: {exc}")
                continue
            if connected:
                return vc
        return None

    def voice_client(self):
        """Public accessor - listener.py needs the raw client."""
        return self._voice_client()

    async def build_playback(self, path: str, volume: float = 1.0,
                             boost: float = 1.0, loop: bool = False,
                             start: float = 0.0):
        if not discord:
            self.acc.error = "Play: Discord voice support is unavailable."
            return None
        if self._voice_client() is None:
            self.acc.error = "Play: join a voice channel first."
            return None
        try:
            source = await asyncio.to_thread(
                build_audio_source, path, volume, boost, loop=loop, start=start)
        except Exception as exc:
            self.acc.error = f"Play: {exc}"
            warn(f"{self.acc.name} could not prepare audio: {exc}")
            return None
        if source is None:
            self.acc.error = (
                "Play: could not open this audio file; check FFmpeg and the file format.")
        return source

    def start_playback(self, source, path=None, volume: float = 1.0,
                       boost: float = 1.0) -> bool:
        acc = self.acc
        vc = self._voice_client()
        if vc is None or source is None:
            return False
        try:
            self._playback_generation += 1
            generation = self._playback_generation
            if vc.is_playing() or vc.is_paused():
                vc.stop()
            self._source = source
            self._playback_client = vc
            self._playing_path = path
            self._playing_volume = max(0.0, float(volume))
            self._playing_boost = max(0.0, float(boost))
            vc.play(source, after=lambda error: self._after_play(generation, error))
            acc.playing = True
            acc.error = ""
            return True
        except Exception as exc:
            acc.playing = False
            self._source = None
            self._playback_client = None
            self._playing_path = None
            acc.error = f"Play: {exc}"
            warn(f"{acc.name} playback: {exc}")
            return False

    def set_volume(self, volume: float) -> None:
        self._playing_volume = max(0.0, float(volume))
        src = self._source
        if src is not None:
            try:
                src.volume = self._playing_volume
            except Exception:
                pass

    def set_boost(self, boost: float) -> None:
        self._playing_boost = max(0.0, float(boost))
        src = self._source
        if src is not None:
            try:
                src.boost = self._playing_boost
            except Exception:
                pass

    def stop_playback(self) -> None:
        was_playing = self.acc.playing
        self._playback_generation += 1
        self.acc.playing = False
        self._playing_path = None
        self._source = None
        vc = self._playback_client
        self._playback_client = None
        if vc is not None:
            try:
                if vc.is_playing() or vc.is_paused():
                    vc.stop()
            except Exception as exc:
                warn(f"{self.acc.name} playback stop failed: {exc}")
        if was_playing and self.on_playback_end is not None:
            self.on_playback_end()

    def _after_play(self, generation: int, error) -> None:
        try:
            LOOP.loop.call_soon_threadsafe(
                self._finish_playback, generation, error)
        except RuntimeError as exc:
            warn(f"{self.acc.name} playback callback could not be scheduled: {exc}")

    def _finish_playback(self, generation: int, error) -> None:
        if generation != self._playback_generation:
            return
        self.acc.playing = False
        self._source = None
        self._playback_client = None
        self._playing_path = None
        if error is not None:
            self.acc.error = f"Playback stopped: {error}"
            warn(f"{self.acc.name} playback stopped: {error}")
        if self.on_playback_end is not None:
            self.on_playback_end()
        self._changed()

    # ------------------------------------------------------------------
    def _changed(self) -> None:
        """Tell the app something moved - never let a callback error escape."""
        try:
            self.on_change()
        except Exception:
            pass