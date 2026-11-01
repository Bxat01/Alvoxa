"""The account list plus the workers, and everything you can do to them.

This is the same Controller the Tkinter build had; the only thing that
changed is that "refresh the UI" is now a callback into the event emitter
instead of a widget redraw.
"""

from __future__ import annotations

import asyncio
import threading
import time
import uuid
from typing import Callable, Dict, List, Optional, Tuple

from . import accounts as account_store
from .audio import PlaybackSession
from .log import info, warn
from .loop import LOOP
from .worker import AccountWorker


class Controller:
    def __init__(self, on_change: Callable[[], None],
                 captcha_handler=None, captcha_finish=None) -> None:
        self.accounts = account_store.load_accounts()
        self.workers: Dict[str, AccountWorker] = {}
        self.on_change = on_change
        self.captcha_handler = captcha_handler
        self.captcha_finish = captcha_finish
        # Callables run against every worker as it is created.  This is how
        # the chat manager gets to listen on each account's gateway without
        # the two modules having to know about each other.
        self.worker_hooks: List[Callable[[AccountWorker], None]] = []
        self._stop = False
        self._join_lock: Optional[asyncio.Lock] = None
        self.session = PlaybackSession()
        threading.Thread(target=self._watchdog, name="watchdog",
                         daemon=True).start()

    # ---------------- lookups ----------------
    def find(self, acc_id: str):
        return next((a for a in self.accounts if a.id == acc_id), None)

    def worker(self, acc_id: str) -> Optional[AccountWorker]:
        return self.workers.get(acc_id)

    def voice_channels(self, guild_id: str) -> List[Tuple[str, str]]:
        """Every voice channel we can see in ``guild_id``, by (id, name)."""
        out: Dict[str, str] = {}
        try:
            gid = int(guild_id)
        except (TypeError, ValueError):
            return []
        for worker in list(self.workers.values()):
            bot = worker.bot
            if bot is None:
                continue
            try:
                guild = bot.get_guild(gid)
            except Exception:
                guild = None
            if guild is None:
                continue
            for channel in list(getattr(guild, "voice_channels", [])):
                out[str(channel.id)] = channel.name
        return sorted(out.items(), key=lambda kv: kv[1].lower())

    def known_guilds(self) -> Dict[str, str]:
        out: Dict[str, str] = {}
        for acc in self.accounts:
            for gid, name in acc.guilds.items():
                out.setdefault(gid, name)
        return out

    def known_guild_icons(self) -> Dict[str, str]:
        """The icon hash of every known server, so the window can draw it."""
        out: Dict[str, str] = {}
        for acc in self.accounts:
            for gid, icon in getattr(acc, "guild_icons", {}).items():
                out.setdefault(gid, icon)
        return out

    # ---------------- account management ----------------
    def add_account(self, name: str, token: str, connect: bool = True):
        token = (token or "").strip()
        acc = account_store.Account(
            id=uuid.uuid4().hex[:8],
            name=(name or "").strip() or account_store.guess_name(token),
            token=token)
        self.accounts.append(acc)
        account_store.save_accounts(self.accounts)
        if connect:
            self.start_account(acc.id)
        self.on_change()
        return acc

    def update_account(self, acc_id: str, name: str, token: str) -> None:
        acc = self.find(acc_id)
        if acc is None:
            return
        self.stop_account(acc_id)
        if name:
            acc.name = name.strip()
        if token:
            acc.token = token.strip()
        acc.error = ""
        account_store.save_accounts(self.accounts)
        self.start_account(acc_id)

    def delete_account(self, acc_id: str) -> None:
        self.stop_account(acc_id)
        self.accounts = [a for a in self.accounts if a.id != acc_id]
        account_store.save_accounts(self.accounts)
        self.on_change()

    def start_account(self, acc_id: str) -> None:
        acc = self.find(acc_id)
        if acc is None or acc_id in self.workers:
            return
        try:
            acc.error = ""
            acc.note = "connecting…"
            worker = AccountWorker(acc, self.on_change, self.captcha_handler,
                                   self.captcha_finish)
            self.workers[acc_id] = worker
            for hook in list(self.worker_hooks):
                try:
                    hook(worker)
                except Exception as exc:
                    warn(f"worker hook: {exc}")
            worker.start()
        except Exception as exc:
            acc.note = ""
            acc.error = f"Start failed: {exc}"
            warn(f"start {acc.name}: {exc}")
        self.on_change()

    def stop_account(self, acc_id: str) -> None:
        worker = self.workers.pop(acc_id, None)
        if worker is not None:
            worker.stop()
        acc = self.find(acc_id)
        if acc is not None:
            acc.logged_in = False
            acc.note = ""
            acc.voice_channel_id = None
            acc.voice_guild_id = None
            acc.voice_channel_name = ""
        self.on_change()

    def start_all(self) -> None:
        LOOP.submit(self._start_all_staggered())

    async def _start_all_staggered(self) -> None:
        # One at a time: N gateways opening at the same instant get rate
        # limited and dropped.
        for acc in list(self.accounts):
            self.start_account(acc.id)
            await asyncio.sleep(1.2)

    def stop_all(self) -> None:
        for acc_id in list(self.workers.keys()):
            self.stop_account(acc_id)

    def shutdown(self) -> None:
        self._stop = True
        self.stop_all()

    def online_ids(self) -> List[str]:
        return [a.id for a in self.accounts if a.logged_in]

    def in_voice_ids(self) -> List[str]:
        return [a.id for a in self.accounts if a.voice_channel_id]

    # ---------------- servers ----------------
    def leave_guilds(self, acc_ids: List[str], guild_id: str) -> int:
        """Make every named account leave one server."""
        ids = [i for i in acc_ids if i in self.workers]
        if not ids:
            return 0
        LOOP.submit(self._leave_guilds_many(ids, guild_id))
        return len(ids)

    async def _leave_guilds_many(self, acc_ids, guild_id: str) -> None:
        async def one(index: int, acc_id: str) -> None:
            await asyncio.sleep(index * 0.5)
            worker = self.workers.get(acc_id)
            if worker is not None:
                await worker.leave_guild(guild_id)

        await asyncio.gather(*(one(i, a) for i, a in enumerate(acc_ids)))
        self.on_change()

    # ---------------- invites ----------------
    def join_invite(self, acc_ids: List[str], invite: str) -> int:
        ids = [i for i in acc_ids if i in self.workers]
        if not ids:
            return 0
        LOOP.submit(self._join_invite_many(ids, invite))
        return len(ids)

    async def _join_invite_many(self, acc_ids: List[str], invite: str) -> None:
        async def one(index: int, acc_id: str) -> None:
            await asyncio.sleep(index * 0.6)
            worker = self.workers.get(acc_id)
            if worker is not None:
                await worker.join_invite(invite)

        await asyncio.gather(*(one(i, acc_id)
                               for i, acc_id in enumerate(acc_ids)))

    # ---------------- voice ----------------
    def join_voice(self, acc_ids: List[str], guild_id: str, channel_id: str,
                   mute: bool = False, deaf: bool = False,
                   auto_rejoin: bool = True) -> None:
        LOOP.submit(self._join_voice_many(list(acc_ids), guild_id, channel_id,
                                          mute, deaf, auto_rejoin))

    async def _join_voice_many(self, acc_ids, guild_id, channel_id, mute, deaf,
                               auto_rejoin) -> None:
        if self._join_lock is None:
            self._join_lock = asyncio.Lock()

        async def one(index, acc_id):
            await asyncio.sleep(index * 0.4)
            worker = self.workers.get(acc_id)
            if worker is None:
                return
            acc = self.find(acc_id)
            if acc is not None:
                acc.auto_rejoin = bool(auto_rejoin)
            await worker.connect_voice(guild_id, channel_id, mute, deaf)

        async with self._join_lock:
            await asyncio.gather(*(one(i, a) for i, a in enumerate(acc_ids)))

    def leave_voice(self, acc_ids: List[str]) -> None:
        LOOP.submit(self._leave_many(list(acc_ids)))

    async def _leave_many(self, acc_ids) -> None:
        async def one(acc_id):
            worker = self.workers.get(acc_id)
            if worker is not None:
                await worker.leave_voice()
        await asyncio.gather(*(one(a) for a in acc_ids))

    def set_voice_state(self, acc_ids: List[str],
                        mute: Optional[bool] = None,
                        deaf: Optional[bool] = None) -> None:
        LOOP.submit(self._state_many(list(acc_ids), mute, deaf))

    async def _state_many(self, acc_ids, mute, deaf) -> None:
        async def one(acc_id):
            worker = self.workers.get(acc_id)
            if worker is not None:
                await worker.apply_state(mute, deaf)
        await asyncio.gather(*(one(a) for a in acc_ids))

    def move_account(self, acc_id: str, guild_id: str, channel_id: str) -> None:
        acc = self.find(acc_id)
        mute = acc.self_mute if acc is not None else False
        deaf = acc.self_deaf if acc is not None else False
        self.join_voice([acc_id], guild_id, channel_id, mute, deaf, True)

    def dispatch_route(self, intents: List[Tuple[str, str, str]]) -> int:
        """Scatter accounts: each intent is (acc_id, guild_id, channel_id)."""
        if not intents:
            return 0
        LOOP.submit(self._dispatch(list(intents)))
        return len(intents)

    async def _dispatch(self, intents) -> None:
        if self._join_lock is None:
            self._join_lock = asyncio.Lock()

        async def one(index, acc_id, guild_id, channel_id):
            await asyncio.sleep(index * 0.5)
            worker = self.workers.get(acc_id)
            if worker is None:
                return
            acc = self.find(acc_id)
            mute = acc.self_mute if acc is not None else False
            deaf = acc.self_deaf if acc is not None else False
            if acc is not None:
                acc.auto_rejoin = True
            await worker.connect_voice(guild_id, channel_id, mute, deaf)

        async with self._join_lock:
            await asyncio.gather(*(one(i, a, g, c)
                                   for i, (a, g, c) in enumerate(intents)))

    # ---------------- playback ----------------
    def play_song(self, acc_ids, path: str, volume: float, boost: float,
                  loop: bool, restart: bool = False) -> None:
        """Play ``path``, keeping every account on the same second.

        If the same file is already loaded the accounts carry on from where
        the song is, so adding one more account does not restart it for the
        rest.  ``restart`` (and switching files) starts from zero.
        """
        session = self.session
        with session.lock:
            if restart or session.path != path:
                session.load(path, volume, boost, loop)
                position = 0.0
            else:
                session.volume = volume
                session.boost = boost
                session.loop = loop
                session.resume()
                position = session.position()
                # A song that already ran to the end starts again, rather
                # than seeking past the end and playing silence.
                if session.duration and position >= session.duration - 0.25:
                    session.load(path, volume, boost, loop)
                    position = 0.0
            song = session.path
        LOOP.submit(self._play_many(list(acc_ids) if acc_ids else None,
                                    song, volume, boost, loop, position))

    async def _play_many(self, acc_ids, path, volume, boost, loop,
                         start: float = 0.0) -> None:
        if not acc_ids:
            acc_ids = [a.id for a in self.accounts if a.voice_channel_id]
        # Build every source first (this is the slow part - it spawns ffmpeg),
        # then start them in one tight loop so they begin together.
        built = []
        for acc_id in acc_ids:
            worker = self.workers.get(acc_id)
            if worker is None:
                continue
            source = worker.build_playback(path, volume, boost,
                                           loop=loop, start=start)
            if source is not None:
                built.append((worker, source))
        started = 0
        for worker, source in built:
            if worker.start_playback(source, path, volume, boost):
                started += 1
        info(f"playing '{path}' at {start:0.1f}s on {started}/{len(acc_ids)}")
        self.on_change()

    def stop_audio(self, acc_ids: Optional[List[str]] = None) -> None:
        LOOP.submit(self._stop_many(list(acc_ids) if acc_ids else None))

    async def _stop_many(self, acc_ids) -> None:
        if not acc_ids:
            acc_ids = [a.id for a in self.accounts if a.voice_channel_id]
        for acc_id in acc_ids:
            worker = self.workers.get(acc_id)
            if worker is not None:
                worker.stop_playback()
        await asyncio.sleep(0.1)
        # Nobody is playing any more: remember the spot so the next play
        # carries on from here instead of starting over.
        if not any(a.playing for a in self.accounts):
            self.session.freeze()
        self.on_change()

    def set_playback_volume(self, volume: float,
                            acc_ids: Optional[List[str]] = None) -> None:
        self.session.volume = max(0.0, float(volume))
        LOOP.submit(self._volume_many(list(acc_ids) if acc_ids else None,
                                      volume))

    async def _volume_many(self, acc_ids, volume: float) -> None:
        if not acc_ids:
            acc_ids = [a.id for a in self.accounts]
        for acc_id in acc_ids:
            worker = self.workers.get(acc_id)
            if worker is not None:
                worker.set_volume(volume)

    def set_playback_boost(self, boost: float,
                           acc_ids: Optional[List[str]] = None) -> None:
        self.session.boost = max(0.0, float(boost))
        LOOP.submit(self._boost_many(list(acc_ids) if acc_ids else None, boost))

    async def _boost_many(self, acc_ids, boost: float) -> None:
        if not acc_ids:
            acc_ids = [a.id for a in self.accounts]
        for acc_id in acc_ids:
            worker = self.workers.get(acc_id)
            if worker is not None:
                worker.set_boost(boost)

    def seek_relative(self, delta: float,
                      acc_ids: Optional[List[str]] = None) -> None:
        """Jump ``delta`` seconds (negative = back) and keep playing."""
        session = self.session
        with session.lock:
            if not session.path:
                return
            pos = max(0.0, session.position() + float(delta))
            if session.duration > 1.0 and pos >= session.duration - 0.3:
                pos = 0.0 if session.loop else max(0.0, session.duration - 1.0)
            session.load(session.path, session.volume, session.boost,
                         session.loop, start=pos)
            song, volume, boost, loop = (session.path, session.volume,
                                         session.boost, session.loop)
        LOOP.submit(self._play_many(list(acc_ids) if acc_ids else None,
                                    song, volume, boost, loop, pos))

    # ---------------- watchdog ----------------
    def _watchdog(self) -> None:
        while not self._stop:
            time.sleep(4)
            if self._stop:
                break
            for acc in list(self.accounts):
                if not acc.auto_rejoin or not acc.logged_in:
                    continue
                if not acc.last_intent_guild or not acc.last_intent_channel:
                    continue
                worker = self.workers.get(acc.id)
                if worker is not None:
                    LOOP.submit(worker.rejoin_if_needed())
