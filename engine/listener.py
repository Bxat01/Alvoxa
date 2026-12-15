"""Live listen: hear the voice channel locally, and manage who is in it.

The receiving itself is voice_listen.py.  This file is the state machine
around it, lifted out of the old "Live Listen & Members" window:

  * attaching to the right voice socket, and retrying while a fresh join is
    still negotiating (a big E2EE channel can take a while to answer),
  * quietly undeafening the account while listening, because Discord sends
    deafened clients no audio at all,
  * noticing that the socket went quiet and re-binding it,
  * server-muting a member when we have the permission, and hiding them
    locally when we do not.
"""

from __future__ import annotations

import os
import threading
import time
from typing import Dict, List, Optional

from . import scheduler
from .deps import voice_listen, HAVE_LISTEN, LISTEN_ERR, opus_ready
from .log import info, warn
from .loop import LOOP
from .pictures import avatar_hash

MAX_ATTACH_ATTEMPTS = 12

try:
    from discord.utils import MISSING as _MISSING
except Exception:  # pragma: no cover
    _MISSING = None


class ListenManager:
    def __init__(self, controller, on_change) -> None:
        self.controller = controller
        self.on_change = on_change
        self.listener = None
        self.acc_id: Optional[str] = None
        self.local_muted: Dict[str, bool] = {}
        self.message = ""
        self.volume = 100          # 0..200
        self.boost = 100           # 100..800
        self.recording = False
        self.record_file = ""
        self._attempt = 0
        self._attaching = False
        self._attach_gen = 0
        self._record_gen = 0
        self._undeafening = False
        self._undeafen_at = 0.0
        self._stall_cooldown = 0.0
        self._retry_at = 0.0
        self._record_seen = ""
        self._record_seen_at = 0.0
        scheduler.start()
        scheduler.every(1.0, self._maintain)

    # ------------------------------------------------------------------
    # what the desktop app reads
    # ------------------------------------------------------------------
    def gain(self) -> float:
        return (max(0, self.volume) / 100.0) * (max(0, self.boost) / 100.0)

    def status(self) -> dict:
        """The whole live-listen panel state, ready for the desktop app."""
        acc = self.controller.find(self.acc_id) if self.acc_id else None
        channel = self._channel(acc)
        stats = {}
        if self.listener is not None:
            try:
                stats = self.listener.stats()
            except Exception:
                stats = {}

        packets = int(stats.get("packets", 0) or 0)
        decoded = int(stats.get("decoded", 0) or 0)
        peak = int(stats.get("peak", 0) or 0)
        idle = float(stats.get("idle", -1.0) or 0.0)
        speakers = int(stats.get("users", 0) or 0)
        if channel is not None:
            channel_name = getattr(channel, "name", "") or ""
            member_count = len(getattr(channel, "members", []) or [])
        else:
            channel_name = acc.voice_channel_name if acc is not None else ""
            member_count = int(acc.voice_member_count or 0) if acc else 0

        return {
            "available": HAVE_LISTEN,
            "error": LISTEN_ERR,
            "active": self.listener is not None,
            "attaching": self._attaching,
            "account_id": self.acc_id or "",
            "account_name": acc.name if acc is not None else "",
            "guild_id": (acc.voice_guild_id or "") if acc is not None else "",
            "channel_id": (acc.voice_channel_id or "") if acc is not None else "",
            "channel_name": channel_name,
            "member_count": member_count,
            "volume": self.volume,
            "boost": self.boost,
            "gain": round(self.gain(), 3),
            "message": self.message,
            "recording": self.recording,
            "record_file": self.record_file or self._record_seen,
            # The meter in the UI: 0..8, roughly "how loud the last second was".
            "meter": max(0, min(8, peak // 900)) if self.listener else 0,
            "speaker_ok": bool(stats.get("speaker_ok", True)),
            "speaker_error": stats.get("speaker_error", "") or "",
            "stats": {
                "packets": packets,
                "decoded": decoded,
                "speakers": speakers,
                "idle": round(idle, 1),
                "dave_fail": int(stats.get("dave_fail", 0) or 0),
                "decrypt_fail": int(stats.get("decrypt_fail", 0) or 0),
                "decode_fail": int(stats.get("decode_fail", 0) or 0),
                "muted": int(stats.get("muted", 0) or 0),
                "rebinds": int(stats.get("rebinds", 0) or 0),
            },
            "members": self.members(),
        }

    # ------------------------------------------------------------------
    # attach / detach
    # ------------------------------------------------------------------
    def start(self, acc_id: str) -> str:
        """Begin listening on ``acc_id``; returns a short status sentence."""
        acc = self.controller.find(acc_id)
        if acc is None:
            return "That account does not exist."
        if not acc.voice_channel_id:
            return "That account is not in a voice channel yet - join first."
        if not HAVE_LISTEN:
            return f"Listen module unavailable: {LISTEN_ERR}"
        if self.listener is not None and self.acc_id == acc_id:
            return "Already listening."

        self.stop(quiet=True)
        self.acc_id = acc_id
        self._attempt = 0
        self._retry_at = 0.0
        self._attach_gen += 1
        gen = self._attach_gen

        # Attaching can block for a moment while the socket is grabbed, so it
        # runs off the protocol thread and reports back through the events.
        self.message = "starting…"
        self._attaching = True
        self.on_change()
        threading.Thread(target=self._attach_loop, args=(gen,), daemon=True,
                         name="listen-attach").start()
        return "Starting…"

    def _attach_loop(self, gen: Optional[int] = None) -> None:
        if gen is None:
            gen = self._attach_gen
        self._attaching = True
        acc = self.controller.find(self.acc_id) if self.acc_id else None
        if acc is None or gen != self._attach_gen:
            self._attaching = False
            return

        # A deafened account receives nothing at all, so undo it first.
        if acc.self_deaf:
            self.message = "undeafening this account first…"
            self.on_change()
            self._undeafening = True
            self._undeafen_at = time.time()
            self.controller.set_voice_state([acc.id], deaf=False)
            time.sleep(0.3)

        reason = ""
        for attempt in range(MAX_ATTACH_ATTEMPTS):
            if self.acc_id != acc.id or gen != self._attach_gen:
                self._attaching = False
                return
            worker = self.controller.worker(acc.id)
            vc = None
            if worker is None:
                reason = "the account is still connecting"
            else:
                try:
                    vc = worker.voice_client()
                except Exception:
                    vc = None
                if vc is None:
                    reason = "the account is not in a voice channel yet"
                else:
                    conn = getattr(vc, "_connection", None)
                    sock = getattr(conn, "socket", None) if conn is not None else None
                    skey = getattr(conn, "secret_key", None) if conn is not None else None
                    if (conn is None or sock is None or sock is _MISSING
                            or skey is None or skey is _MISSING or not skey):
                        reason = "the voice handshake has not finished"
                    else:
                        try:
                            listener = voice_listen.VoiceListener(vc)
                            if listener.start():
                                if self.acc_id != acc.id or gen != self._attach_gen:
                                    # Stop was pressed while the socket was
                                    # being grabbed; do not resurrect it.
                                    try:
                                        listener.stop()
                                    except Exception:
                                        pass
                                    self._attaching = False
                                    return
                                self.listener = listener
                                self._attaching = False
                                self._apply_gain()
                                for uid, muted in list(self.local_muted.items()):
                                    if muted:
                                        listener.mute_user(uid, True)
                                if not listener.speaker_ok and listener.speaker_error:
                                    self.message = ("listening, but Windows could not "
                                                    "open the speakers: " +
                                                    listener.speaker_error)
                                else:
                                    self.message = ""
                                info(f"listening on {acc.name}")
                                self.on_change()
                                return
                            reason = "the voice socket refused the listener"
                        except Exception as exc:
                            reason = f"{type(exc).__name__}: {exc}"
                            warn(f"listen attach: {exc}")
            self.message = f"waiting for the voice connection… ({attempt + 1})"
            self.on_change()
            time.sleep(0.35)

        self._attaching = False
        if not opus_ready():
            self.message = ("opus decoder missing - run: py -3.13 -m pip "
                            'install "discord.py-self[voice]"')
        elif reason:
            self.message = ("could not listen: " + reason +
                            " - it will retry on its own")
        else:
            self.message = ("could not attach to the voice socket - "
                            "it will retry on its own")
        self._retry_at = time.time() + 1.5
        self.on_change()

    def _drop_listener(self) -> None:
        """Close the listener but keep the chosen account and local mutes,
        so a reconnect can attach to the same channel again."""
        listener = self.listener
        self.listener = None
        self._attaching = False
        if listener is not None:
            try:
                listener.stop()
            except Exception:
                pass

    def stop(self, quiet: bool = False) -> None:
        self._drop_listener()
        self.acc_id = None
        self.recording = False
        if not quiet:
            self.message = ""
            self.on_change()

    def toggle(self, acc_id: str) -> str:
        if self.listener is not None and self.acc_id == acc_id:
            self.stop()
            return "Stopped listening."
        return self.start(acc_id)

    # ------------------------------------------------------------------
    # controls
    # ------------------------------------------------------------------
    def set_gain(self, volume: Optional[int] = None,
                 boost: Optional[int] = None) -> None:
        if volume is not None:
            self.volume = max(0, min(200, int(volume)))
        if boost is not None:
            self.boost = max(0, min(800, int(boost)))
        self._apply_gain()

    def _apply_gain(self) -> None:
        if self.listener is None:
            return
        try:
            self.listener.set_gain(self.gain())
        except Exception:
            pass

    def test_tone(self) -> None:
        """Play a short tone through the default output device."""
        if not HAVE_LISTEN:
            self.message = f"listen module unavailable: {LISTEN_ERR}"
            self.on_change()
            return
        self.message = "playing a test tone…"
        self.on_change()

        def run():
            try:
                ok, err = voice_listen.test_tone()
            except Exception as exc:
                ok, err = False, str(exc)
            self.message = ("test tone played - did you hear it?" if ok
                            else f"audio output problem: {err}")
            self.on_change()

        threading.Thread(target=run, daemon=True, name="test-tone").start()

    def record(self, seconds: float = 10.0) -> str:
        """Save the next ``seconds`` of what the speakers get."""
        if self.listener is None:
            return "start listening first"
        folder = os.path.join(os.path.expanduser("~"), "Desktop")
        if not os.path.isdir(folder):
            folder = os.environ.get("TEMP", ".")
        out = os.path.join(folder,
                           f"alvoxa_hear_{time.strftime('%H%M%S')}.wav")
        try:
            if self.listener.record(out, float(seconds)):
                self.recording = True
                self.record_file = out
                self._record_seen = out
                self._record_seen_at = time.time()
                self._record_gen += 1
                rec_gen = self._record_gen
                self.message = f"recording {int(seconds)}s -> {os.path.basename(out)}"
                scheduler.later(float(seconds) + 0.5,
                                lambda g=rec_gen: self._record_done(g))
                self.on_change()
                return out
        except Exception as exc:
            warn(f"record: {exc}")
        err = getattr(self.listener, "record_error", "") or "could not start"
        self.message = f"recording failed: {err}"
        self.on_change()
        return ""

    def _record_done(self, gen: Optional[int] = None) -> None:
        if gen is not None and gen != self._record_gen:
            return
        self.recording = False
        if self.record_file:
            self.message = f"saved {os.path.basename(self.record_file)}"
        self.on_change()

    # ------------------------------------------------------------------
    # members
    # ------------------------------------------------------------------
    def _channel(self, acc):
        """The live voice-channel object for ``acc`` (or None)."""
        if acc is None or not acc.voice_channel_id:
            return None
        own_worker = self.controller.worker(acc.id)
        workers = [own_worker] if own_worker is not None else []
        for worker in list(self.controller.workers.values()):
            if worker is not own_worker:
                workers.append(worker)
        for worker in workers:
            bot = worker.bot
            if bot is None:
                continue
            try:
                guild = bot.get_guild(int(acc.voice_guild_id))
            except (TypeError, ValueError):
                continue
            if guild is None:
                continue
            channel = guild.get_channel(int(acc.voice_channel_id))
            if channel is not None:
                return channel
        return None

    def _target_channel(self):
        """Channel for whichever account is being watched (listen target)."""
        return self._channel(self.controller.find(self.acc_id)) if self.acc_id else None

    def _me_id(self, acc) -> str:
        worker = self.controller.worker(acc.id) if acc else None
        bot = getattr(worker, "bot", None) if worker else None
        if bot is not None and bot.user is not None:
            return str(bot.user.id)
        return ""

    def members(self) -> List[dict]:
        """Everyone in the watched channel, sorted by display name."""
        acc = self.controller.find(self.acc_id) if self.acc_id else None
        channel = self._channel(acc)
        if channel is None:
            return []
        me_id = self._me_id(acc)
        worker = self.controller.worker(self.acc_id) if self.acc_id else None
        bot = getattr(worker, "bot", None) if worker is not None else None
        out = []
        try:
            people = list(channel.members)
        except Exception:
            people = []
        listening = self.listener
        for member in people:
            uid = str(getattr(member, "id", ""))
            talking = False
            if listening is not None:
                try:
                    talking = listening.is_talking(uid)
                except Exception:
                    talking = False
            state = getattr(member, "voice", None)
            server_muted = bool(getattr(state, "mute", False))
            self_muted = bool(getattr(state, "self_mute", False))
            deafened = bool(getattr(state, "self_deaf", False)
                            or getattr(state, "deaf", False))
            if server_muted:
                note = "server-muted"
            elif self_muted:
                note = "muted"
            else:
                note = "speaking"
            if deafened:
                note += " · deafened"
            if uid == me_id:
                note += " · this account"
            if self.local_muted.get(uid):
                note += " · hidden locally"
            friend = False
            if bot is not None and uid and uid != me_id:
                try:
                    relationship = bot.get_relationship(int(uid))
                    kind = getattr(getattr(relationship, "type", None),
                                   "name",
                                   getattr(relationship, "type", ""))
                    friend = str(kind).lower() == "friend"
                except Exception:
                    friend = False
            out.append({
                "id": uid,
                "avatar": avatar_hash(member),
                "talking": talking,
                "name": getattr(member, "display_name", None)
                        or getattr(member, "name", "?"),
                "tag": str(getattr(member, "name", "")),
                "note": note,
                "self": uid == me_id,
                "server_muted": server_muted,
                "self_muted": self_muted,
                "deafened": deafened,
                "local_muted": bool(self.local_muted.get(uid, False)),
                "friend": friend,
            })
        out.sort(key=lambda m: (m["self"], m["name"].lower()))
        return out

    def toggle_member_mute(self, user_id: str) -> str:
        """Server-mute the member when we can, otherwise hide them locally."""
        user_id = str(user_id)
        acc = self.controller.find(self.acc_id) if self.acc_id else None
        channel = self._channel(acc)
        worker = self.controller.worker(acc.id) if acc else None
        me_id = self._me_id(acc)

        if channel is not None and worker is not None and worker.bot is not None:
            try:
                guild = channel.guild
                member = guild.get_member(int(user_id))
                perms = channel.permissions_for(guild.me)
                if (member is not None and getattr(perms, "mute_members", False)
                        and str(member.id) != me_id):
                    new = not bool(getattr(getattr(member, "voice", None),
                                           "mute", False))
                    LOOP.submit(member.edit(mute=new))
                    return (f"server-muted {member.display_name}" if new
                            else f"unmuted {member.display_name}")
            except Exception as exc:
                warn(f"server mute: {exc}")

        # No permission (or the member object is not cached): mute them for
        # our own listening only.
        new = not self.local_muted.get(user_id, False)
        self.local_muted[user_id] = new
        if self.listener is not None:
            try:
                self.listener.mute_user(user_id, new)
            except Exception:
                pass
        self.on_change()
        return ("hidden locally (no server-mute permission)" if new
                else "unhidden locally")

    # ------------------------------------------------------------------
    # upkeep
    # ------------------------------------------------------------------
    def _others_in_channel(self, acc) -> bool:
        channel = self._channel(acc)
        if channel is None:
            return False
        try:
            return len(list(channel.members)) > 1
        except Exception:
            return False

    def _maintain(self) -> None:
        """Runs every second: heal the socket, keep the account undeafened."""
        acc = self.controller.find(self.acc_id) if self.acc_id else None
        if acc is None or not acc.voice_channel_id:
            if self.listener is not None or self._attaching:
                self.stop()
            return

        worker = self.controller.worker(acc.id)
        vc = None
        try:
            vc = worker.voice_client() if worker is not None else None
        except Exception:
            vc = None

        if self.listener is None:
            # The first attach may have run before Discord finished the
            # handshake.  Keep trying quietly instead of leaving the panel
            # stuck on an error until the button is pressed again.
            if not self._attaching and time.time() >= self._retry_at:
                self._retry_at = time.time() + 0.5
                self._attaching = True
                self._attach_gen += 1
                gen = self._attach_gen
                threading.Thread(target=self._attach_loop, args=(gen,),
                                 daemon=True, name="listen-retry").start()
            return

        # Discord sends nothing to a deafened client; undo that quietly while
        # we listen, without spamming the gateway.
        if acc.self_deaf:
            if not self._undeafening or time.time() - self._undeafen_at > 1.5:
                self._undeafening = True
                self._undeafen_at = time.time()
                self.controller.set_voice_state([acc.id], deaf=False)

        if vc is None:
            # The voice client vanished mid-listen (a rejoin is negotiating).
            # Drop the dead socket but keep the target so it can come back.
            info("voice connection gone - waiting to re-attach the listener")
            self._drop_listener()
            self.message = "voice connection dropped - re-attaching…"
            self._retry_at = time.time() + 2.0
            self.on_change()
            return

        # A reconnect swaps the connection under the same VoiceClient, so
        # comparing the client alone is not enough.
        same = (vc is getattr(self.listener, "vc", None)
                and getattr(vc, "_connection", None)
                is getattr(self.listener, "conn", None))
        try:
            stats = self.listener.stats()
        except Exception:
            stats = {}
        stalled = (same
                   and int(stats.get("packets", 0) or 0) > 0
                   and float(stats.get("idle", 0.0) or 0.0) > 15.0
                   and time.time() > self._stall_cooldown
                   and self._others_in_channel(acc))
        if same and not stalled:
            return

        if not same:
            # Swap the socket in place first: the speaker, jitter buffer and
            # recording stay alive, so there is no audible gap and no retry
            # loop to get stuck in.
            try:
                rebound = self.listener.rebind(vc)
            except Exception as exc:
                warn(f"listen rebind: {exc}")
                rebound = False
            if rebound:
                info("voice connection changed - listener re-bound in place")
                self.message = ""
                self.on_change()
                return
            warn("voice connection changed - starting a fresh listener")
            self._drop_listener()
        else:
            self._stall_cooldown = time.time() + 45.0
            warn("no audio for 15s - re-binding the listener")
            self._drop_listener()

        keep_mutes = dict(self.local_muted)
        self.acc_id = acc.id
        self.local_muted = keep_mutes
        self._retry_at = time.time() + 2.0
        threading.Thread(target=self._attach_loop, daemon=True,
                         name="listen-rebind").start()
