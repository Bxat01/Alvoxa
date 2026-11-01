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
                 captcha_handler=None, captcha_finish=None) -> None:
        self.acc = account
        self.on_change = on_change
        self.captcha_handler = captcha_handler
        self.captcha_finish = captcha_finish
        self.bot = None
        # Callables: (account, message) -> None. The chat manager hangs one
        # here so incoming messages reach the window as they arrive.
        self.message_hooks: list = []
        self._busy = False            # a connect/disconnect is in progress
        self._closing = False
        self._source = None           # current outgoing source (for volume)
        self._playing_path = None
        self._playing_volume = 1.0
        self._playing_boost = 1.0
        # Serialises voice work for this account so a watchdog rejoin can never
        # race a manual join.
        self._lock = asyncio.Lock()

    # ------------------------------------------------------------------
    # lifecycle
    # ------------------------------------------------------------------
    def start(self) -> None:
        LOOP.submit(self._run())

    async def _run(self) -> None:
        try:
            self.bot = make_bot(self.captcha_handler)
            self._bind(self.bot)
            await self.bot.start(self.acc.token)
        except asyncio.CancelledError:
            pass
        except Exception as exc:
            self.acc.logged_in = False
            self.acc.note = ""
            self.acc.error = self._friendly_error(exc)
            if self.captcha_finish is not None:
                self.captcha_finish(self.acc.id, False, self.acc.error)
            warn(f"{self.acc.name} login failed: {exc}")
            self._changed()

    def stop(self) -> None:
        self._closing = True
        self.acc.auto_rejoin = False
        LOOP.submit(self._shutdown())

    async def _shutdown(self) -> None:
        bot = self.bot
        if bot is None:
            return
        try:
            for guild in list(bot.guilds):
                vc = guild.voice_client
                if vc is not None and vc.is_connected():
                    await self._safe_disconnect(vc)
            await bot.close()
        except Exception as exc:
            warn(f"close {self.acc.name}: {exc}")
        finally:
            self.acc.logged_in = False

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
            info(f"{self.acc.name} is online as {self.acc.tag}")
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

            if after.channel is not None:
                acc.voice_guild_id = str(after.channel.guild.id)
                acc.voice_channel_id = str(after.channel.id)
                acc.voice_channel_name = after.channel.name
                acc.voice_member_count = len(
                    getattr(after.channel, "members", []) or [])
                acc.self_mute = bool(after.self_mute)
                acc.self_deaf = bool(after.self_deaf)
                acc.error = ""
            else:
                acc.voice_guild_id = None
                acc.voice_channel_id = None
                acc.voice_channel_name = ""
                acc.self_mute = False
                acc.self_deaf = False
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
    async def connect_voice(self, guild_id: str, channel_id: str,
                            mute: bool, deaf: bool) -> None:
        async with self._lock:
            await self._connect_voice(guild_id, channel_id, mute, deaf)

    async def _connect_voice(self, guild_id: str, channel_id: str,
                             mute: bool, deaf: bool) -> None:
        acc = self.acc
        if self.bot is None:
            return
        acc.auto_rejoin = True
        acc.last_intent_guild = guild_id
        acc.last_intent_channel = channel_id
        acc.last_intent_mute = mute
        acc.last_intent_deaf = deaf

        self._busy = True
        try:
            try:
                guild = self.bot.get_guild(int(guild_id))
            except (TypeError, ValueError):
                guild = None
            if guild is None:
                acc.error = "Guild not found (is this account in it?)"
                return

            channel = guild.get_channel(int(channel_id))
            if channel is None:
                acc.error = "Voice channel not found"
                return

            vc = guild.voice_client
            already_there = (str(acc.voice_channel_id) == str(channel_id)
                             and str(acc.voice_guild_id) == str(guild_id))
            if vc is not None and vc.is_connected() and already_there:
                await self._apply(guild, channel, mute, deaf)
                acc.voice_channel_name = channel.name
                acc.voice_member_count = len(getattr(channel, "members", []) or [])
                acc.self_mute = mute
                acc.self_deaf = deaf
                acc.error = ""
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

            # Fast path - already connected elsewhere in this guild.  Discord
            # can just move us, which keeps the existing socket and is quick.
            if vc is not None and vc.is_connected():
                acc.error = "joining voice…"
                self._changed()
                try:
                    await self._apply(guild, channel, mute, deaf)
                    await self._disconnect_other_guilds(guild)
                    acc.voice_guild_id = str(guild.id)
                    acc.voice_channel_id = str(channel.id)
                    acc.voice_channel_name = channel.name
                    acc.voice_member_count = len(
                        getattr(channel, "members", []) or [])
                    acc.self_mute = mute
                    acc.self_deaf = deaf
                    acc.error = ""
                    vc2 = guild.voice_client
                    if vc2 is not None and vc2.is_connected():
                        info(f"{acc.name} moved to {channel.name} "
                             f"({time.monotonic() - started:.1f}s)")
                        return
                except Exception as exc:
                    warn(f"{acc.name} move failed ({exc.__class__.__name__}), "
                         "reconnecting")

            had_voice = await self._disconnect_everywhere()
            if had_voice:
                # Let Discord process the leave before asking to join.
                await asyncio.sleep(0.4)

            connected = False
            for attempt, conn_timeout in ((1, 20.0), (2, 35.0)):
                acc.error = "joining voice…"
                self._changed()
                try:
                    await channel.connect(self_mute=mute, self_deaf=deaf,
                                          reconnect=True, timeout=conn_timeout)
                    connected = True
                    break
                except Exception as exc:
                    if "already" in str(exc).lower():
                        await self._disconnect_everywhere()
                        await asyncio.sleep(0.6)
                    if attempt < 2:
                        acc.error = ("joining voice… (retrying, "
                                     f"{exc.__class__.__name__})")
                        self._changed()
            if not connected:
                acc.error = self._voice_failure(channel, None)
                if self._voice_fatal(acc.error):
                    acc.auto_rejoin = False
                warn(f"{acc.name} voice failed: {acc.error}")
                return

            acc.voice_guild_id = str(guild.id)
            acc.voice_channel_id = str(channel.id)
            acc.voice_channel_name = channel.name
            acc.voice_member_count = len(getattr(channel, "members", []) or [])
            acc.self_mute = mute
            acc.self_deaf = deaf
            acc.error = ""
            info(f"{acc.name} joined {channel.name} "
                 f"({time.monotonic() - started:.1f}s)")
        except Exception as exc:
            acc.error = self._voice_failure(None, exc)
            if self._voice_fatal(acc.error):
                acc.auto_rejoin = False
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
        for guild in list(self.bot.guilds):
            if exclude_guild is not None and guild.id == keep:
                continue
            vc = guild.voice_client
            if vc is None:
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
                conn.timeout = min(5.0, float(conn.timeout or 5.0))
            except Exception:
                pass
        try:
            await asyncio.wait_for(vc.disconnect(force=True), timeout=8.0)
        except Exception:
            pass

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
        if self.bot is None:
            return
        async with self._lock:
            self._busy = True
            try:
                self.stop_playback()
                await self._disconnect_everywhere()
            finally:
                self._busy = False
        acc.voice_guild_id = None
        acc.voice_channel_id = None
        acc.voice_channel_name = ""
        acc.voice_member_count = 0
        acc.self_mute = False
        acc.self_deaf = False
        self._changed()

    async def rejoin_if_needed(self) -> None:
        acc = self.acc
        if not acc.auto_rejoin or self._busy or self._closing or self.bot is None:
            return
        if not acc.last_intent_guild or not acc.last_intent_channel:
            return
        try:
            guild = self.bot.get_guild(int(acc.last_intent_guild))
        except (TypeError, ValueError):
            guild = None
        if guild is None:
            return
        vc = guild.voice_client
        if vc is not None and vc.is_connected():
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
        for guild in list(self.bot.guilds):
            try:
                vc = guild.voice_client
            except Exception:
                vc = None
            if vc is not None and vc.is_connected():
                return vc
        return None

    def voice_client(self):
        """Public accessor - listener.py needs the raw client."""
        return self._voice_client()

    def build_playback(self, path: str, volume: float = 1.0,
                       boost: float = 1.0, loop: bool = False, start: float = 0.0):
        if not discord or self._voice_client() is None:
            return None
        return build_audio_source(path, volume, boost, loop=loop, start=start)

    def start_playback(self, source, path=None, volume: float = 1.0,
                       boost: float = 1.0) -> bool:
        acc = self.acc
        vc = self._voice_client()
        if vc is None or source is None:
            return False
        try:
            if vc.is_playing():
                vc.stop()
            self._source = source
            self._playing_path = path
            self._playing_volume = max(0.0, float(volume))
            self._playing_boost = max(0.0, float(boost))
            vc.play(source, after=lambda _e: self._after_play())
            acc.playing = True
            acc.error = ""
            return True
        except Exception as exc:
            acc.playing = False
            self._source = None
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
        self.acc.playing = False
        self._source = None
        vc = self._voice_client()
        if vc is None:
            return
        try:
            if vc.is_playing():
                vc.stop()
        except Exception:
            pass

    def _after_play(self) -> None:
        self.acc.playing = False
        self._changed()

    # ------------------------------------------------------------------
    def _changed(self) -> None:
        """Tell the app something moved - never let a callback error escape."""
        try:
            self.on_change()
        except Exception:
            pass
