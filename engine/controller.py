"""The account list plus the workers, and everything you can do to them.

This is the same Controller the Tkinter build had; the only thing that
changed is that "refresh the UI" is now a callback into the event emitter
instead of a widget redraw.
"""

from __future__ import annotations

import asyncio
from concurrent.futures import Future, wait
import math
import os
import random
import threading
import time
import uuid
from typing import Callable, Dict, List, Optional, Tuple

from . import accounts as account_store
from .audio import PlaybackSession
from .errors import EngineError
from .log import info, warn
from .loop import LOOP
from .worker import AccountWorker


def _as_int(value, default: int = 0) -> int:
    try:
        return int(value)
    except (TypeError, ValueError):
        return default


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
        self._stopping: set = set()
        self._pending_start: set = set()
        self.session = PlaybackSession()
        self._playback_request_id = 0
        self._playlist_lock = threading.Lock()
        self._playlist_state = {
            "status": "idle", "title": "", "url": "", "count": 0,
            "downloaded": 0, "current": "", "loop": False, "error": "",
        }
        self._playlist_active = False
        self._route_tasks: Dict[str, asyncio.Task] = {}
        self._route_modes: Dict[str, str] = {}
        # Spam joins are paced globally, not per account: with ten accounts
        # selected, per-account pacing still let all ten join in the same
        # second.  A shared reservation queue keeps them apart.
        self._spam_lock = asyncio.Lock()
        self._spam_joins: List[float] = []
        self._spam_next_at = 0.0
        self._follow_me_task: Optional[asyncio.Task] = None
        self._follow_me_bot_task = None
        self._follow_me_bot = None
        # Spam DM: a background task started from the DMs sidebar.  The state
        # dict is read by the page so it can show live sent/failed counts.
        self._spam_dm_task = None
        self._spam_dm_state = None
        threading.Thread(target=self._watchdog, name="watchdog",
                         daemon=True).start()

    # ---------------- lookups ----------------
    def find(self, acc_id: str):
        return next((a for a in self.accounts if a.id == acc_id), None)

    def worker(self, acc_id: str) -> Optional[AccountWorker]:
        return self.workers.get(acc_id)

    def configure_follow_me(self, bot_id: str, bot_token: str,
                            client_secret: str, master_id: str = "",
                            enabled: bool = False,
                            target_ids=None,
                            creator_channel_id: str = "",
                            creator_user_id: str = "",
                            creator_enabled: bool = False) -> dict:
        from .follow_me import save, public
        settings = save(
            bot_id, bot_token, client_secret, master_id, enabled, target_ids,
            creator_channel_id, creator_user_id, creator_enabled)
        stored_token = str(settings.get("bot_token") or "").strip()
        if self._follow_me_bot_task is not None:
            self._follow_me_bot_task.cancel()
            self._follow_me_bot_task = None
        if stored_token:
            self._follow_me_bot_task = LOOP.submit(
                self.start_follow_me_bot(
                    stored_token,
                    str(settings.get("creator_channel_id") or ""),
                    str(settings.get("creator_user_id") or ""),
                    bool(settings.get("creator_enabled"))))
        if enabled:
            LOOP.submit(self.start_follow_me(master_id))
        elif self._follow_me_task is not None:
            LOOP.submit(self.stop_follow_me())
        return public()

    async def start_follow_me_bot(self, token: str,
                                  creator_channel_id: str = "",
                                  creator_user_id: str = "",
                                  creator_enabled: bool = False) -> None:
        from .follow_me_bot import FollowMeBot
        bot = FollowMeBot(
            token,
            creator_channel_id=creator_channel_id,
            creator_user_id=creator_user_id,
            creator_enabled=creator_enabled,
            on_ready=self._follow_me_bot_ready,
            on_error=lambda message: warn("Follow Me bot: %s" % message),
            on_state=self._follow_me_bot_state)
        self._follow_me_bot = bot
        self._follow_me_bot_status = "Connecting"
        self.on_change()
        try:
            await bot.start()
        except asyncio.CancelledError:
            await bot.close()
            raise
        except Exception as exc:
            self._follow_me_bot_state("Disconnected: " + str(exc))
            warn("Follow Me bot stopped: %s" % exc)
        finally:
            if self._follow_me_bot is bot:
                self._follow_me_bot = None
                self.on_change()

    def follow_me_status(self) -> dict:
        from .follow_me import public
        value = public()
        value["running"] = (self._follow_me_task is not None
                            and not self._follow_me_task.done())
        bot = self._follow_me_bot
        value["bot_status"] = (
            getattr(bot, "status", "") if bot is not None
            else getattr(self, "_follow_me_bot_status", "Not connected"))
        return value

    def _follow_me_bot_ready(self, name: str) -> None:
        info("Follow Me bot connected as %s" % name)

    def _follow_me_bot_state(self, status: str) -> None:
        self._follow_me_bot_status = status
        self.on_change()

    async def start_follow_me(self, master_id: str = "") -> int:
        from .follow_me import load
        settings = load()
        master_id = master_id or settings.get("master_id", "")
        if not master_id:
            raise EngineError("Choose the account that everyone should follow.",
                              "follow_me_no_master")
        master = self.find(master_id)
        chosen = settings.get("target_ids", [])
        targets = [a for a in self.accounts
                   if a.id != master_id and a.logged_in and
                   (not chosen or a.id in chosen)]
        if master is None or not master.logged_in:
            raise EngineError("The Follow Me source account is offline.",
                              "account_offline")
        if self._follow_me_task is not None:
            self._follow_me_task.cancel()
        self._follow_me_task = asyncio.create_task(
            self._run_follow_me(master_id, [a.id for a in targets]))
        return len(targets)

    async def stop_follow_me(self) -> None:
        task = self._follow_me_task
        self._follow_me_task = None
        if task is not None and task is not asyncio.current_task():
            task.cancel()
            try:
                await task
            except asyncio.CancelledError:
                pass

    async def follow_me_action(self, action: str, master_id: str = "") -> None:
        from .follow_me import load
        master_id = master_id or load().get("master_id", "")
        chosen = load().get("target_ids", [])
        targets = [a.id for a in self.accounts
                   if a.id != master_id and a.logged_in and
                   (not chosen or a.id in chosen)]
        master = self.find(master_id)
        if master is None:
            return
        if action == "join":
            await self._copy_master_voice(master, targets)
        elif action == "leave":
            await asyncio.gather(*(self._leave_worker(aid) for aid in targets))
        elif action in ("mute", "unmute", "deaf", "undeaf"):
            value = action in ("mute", "deaf")
            mute = value if action in ("mute", "unmute") else None
            deaf = value if action in ("deaf", "undeaf") else None
            await asyncio.gather(*(
                self.worker(aid).apply_state(mute=mute, deaf=deaf)
                for aid in targets if self.worker(aid) is not None))
        elif action == "copy":
            await asyncio.gather(*(
                self.worker(aid).apply_state(
                    mute=master.self_mute, deaf=master.self_deaf)
                for aid in targets if self.worker(aid) is not None))
            await self._copy_master_voice(master, targets)

    async def _leave_worker(self, acc_id: str) -> None:
        worker = self.worker(acc_id)
        if worker is not None:
            await worker.leave_voice()

    async def _copy_master_voice(self, master, target_ids: List[str]) -> None:
        guild_id = str(getattr(master, "voice_guild_id", "") or "")
        channel_id = str(getattr(master, "voice_channel_id", "") or "")
        channel_name = str(getattr(master, "voice_channel_name", "") or "")
        if not guild_id or not channel_id:
            return

        async def one(acc_id: str) -> None:
            worker = self.worker(acc_id)
            account = self.find(acc_id)
            if worker is None or account is None:
                return
            destination_guild = guild_id
            destination_channel = channel_id
            if guild_id not in account.guilds:
                destination_guild = ""
                destination_channel = ""
                for gid in account.guilds:
                    guild = worker.bot.get_guild(int(gid)) if worker.bot else None
                    if guild is None:
                        continue
                    for candidate in list(getattr(guild, "voice_channels", []) or []):
                        if channel_name and candidate.name == channel_name:
                            destination_guild = str(gid)
                            destination_channel = str(candidate.id)
                            break
                    if destination_channel:
                        break
            if destination_channel and destination_guild:
                await worker.connect_voice(
                    destination_guild, destination_channel,
                    master.self_mute, master.self_deaf)

        await asyncio.gather(*(one(acc_id) for acc_id in target_ids))

    async def _run_follow_me(self, master_id: str, target_ids: List[str]) -> None:
        last = None
        try:
            while True:
                master = self.find(master_id)
                if master is None:
                    await asyncio.sleep(0.5)
                    continue
                state = (
                    getattr(master, "voice_guild_id", ""),
                    getattr(master, "voice_channel_id", ""),
                    getattr(master, "voice_channel_name", ""),
                    bool(getattr(master, "self_mute", False)),
                    bool(getattr(master, "self_deaf", False)),
                )
                if state != last:
                    await self._copy_master_voice(master, target_ids)
                    await asyncio.gather(*(
                        worker.apply_state(
                            mute=bool(state[3]), deaf=bool(state[4]))
                        for worker in (self.worker(aid) for aid in target_ids)
                        if worker is not None))
                    last = state
                await asyncio.sleep(0.5)
        except asyncio.CancelledError:
            raise

    def voice_channels(self, guild_id: str,
                       acc_id: str = "") -> List[Tuple[str, str]]:
        """Every voice channel we can see in ``guild_id``, by (id, name)."""
        rows: Dict[str, tuple] = {}
        try:
            gid = int(guild_id)
        except (TypeError, ValueError):
            return []
        selected_worker = self.workers.get(acc_id) if acc_id else None
        workers = ([selected_worker] if selected_worker is not None
                   else list(self.workers.values()))
        if acc_id and selected_worker is None:
            return []
        for worker in workers:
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
                category = getattr(channel, "category", None)
                rows[str(channel.id)] = (
                    -1 if category is None else _as_int(
                        getattr(category, "position", 0), -1),
                    _as_int(getattr(channel, "position", 0), 0),
                    channel.name or "",
                    str(channel.id),
                )
        ordered = sorted(rows.values(), key=lambda row: (row[0], row[1],
                                                         row[2].lower()))
        return [(row[3], row[2]) for row in ordered]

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
        self._pending_start.discard(acc_id)
        self.accounts = [a for a in self.accounts if a.id != acc_id]
        account_store.save_accounts(self.accounts)
        self.on_change()

    def start_account(self, acc_id: str) -> None:
        acc = self.find(acc_id)
        if acc is None:
            return
        if acc_id in self._stopping:
            if not self._stop:
                self._pending_start.add(acc_id)
            return
        if acc_id in self.workers:
            return
        try:
            acc.error = ""
            acc.note = "connecting…"
            worker = AccountWorker(acc, self.on_change, self.captcha_handler,
                                   self.captcha_finish, self._worker_exited,
                                   self._playback_finished, self._save_profiles)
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

    def stop_account(self, acc_id: str) -> Optional[Future]:
        self._pending_start.discard(acc_id)
        LOOP.submit(self._cancel_routes([acc_id]))
        worker = self.workers.pop(acc_id, None)
        shutdown = None
        if worker is not None:
            self._stopping.add(acc_id)
            shutdown = worker.stop()
        acc = self.find(acc_id)
        if acc is not None:
            acc.logged_in = False
            acc.note = ""
            acc.voice_channel_id = None
            acc.voice_guild_id = None
            acc.voice_channel_name = ""
            acc.voice_member_count = 0
            acc.self_mute = False
            acc.self_deaf = False
            acc.playing = False
        if not any(account.playing for account in self.accounts):
            self.session.freeze()
        self.on_change()
        return shutdown

    def _save_profiles(self) -> None:
        """Keep the user id and avatar hash that a login just learned.

        accounts.json is encrypted already, and these two values are not
        secrets; writing them means a restart draws every account's own
        picture before Discord has even answered.
        """
        try:
            account_store.save_accounts(self.accounts)
        except Exception as exc:
            warn(f"could not save account profiles: {exc}")

    def _worker_exited(self, worker: AccountWorker) -> None:
        acc_id = worker.acc.id
        if self.workers.get(acc_id) is worker:
            self.workers.pop(acc_id, None)
        self._stopping.discard(acc_id)
        should_restart = (acc_id in self._pending_start and not self._stop
                         and self.find(acc_id) is not None)
        self._pending_start.discard(acc_id)
        self.on_change()
        if should_restart:
            self.start_account(acc_id)

    def _playback_finished(self) -> None:
        if not any(account.playing for account in self.accounts):
            self.session.freeze()
            if getattr(self, "_playlist_active", False):
                self._playlist_active = False
                self._set_playlist(status="completed")

    def _set_playlist(self, **values) -> None:
        with self._playlist_lock:
            self._playlist_state.update(values)
        self.on_change()

    def playlist_state(self) -> dict:
        with self._playlist_lock:
            return dict(self._playlist_state)

    def start_all(self) -> None:
        LOOP.submit(self._start_all_staggered())

    async def _start_all_staggered(self) -> None:
        # A tiny gap keeps five gateways from identifying in the same
        # millisecond, but it is short enough that every account is visibly
        # "connecting" at once instead of appearing one by one over six
        # seconds.
        for index, acc in enumerate(list(self.accounts)):
            self.start_account(acc.id)
            if index + 1 < len(self.accounts):
                await asyncio.sleep(0.12)

    def stop_all(self) -> None:
        self._pending_start.clear()
        for acc_id in list(self.workers.keys()):
            self.stop_account(acc_id)

    def shutdown(self) -> None:
        self._stop = True
        self._pending_start.clear()
        route_shutdown = LOOP.submit(self._cancel_routes(None))
        shutdowns = [future for acc_id in list(self.workers)
                     if (future := self.stop_account(acc_id)) is not None]
        shutdowns.append(route_shutdown)
        shutdowns.append(LOOP.submit(self._stop_follow_me_bot()))
        if shutdowns:
            _, pending = wait(shutdowns, timeout=12.0)
            for _ in pending:
                warn("account shutdown did not finish before the engine deadline")

    async def _stop_follow_me_bot(self) -> None:
        task = self._follow_me_bot_task
        self._follow_me_bot_task = None
        bot = self._follow_me_bot
        if task is not None:
            task.cancel()
        client = getattr(bot, "client", None) if bot is not None else None
        if bot is not None:
            await bot.close()
        elif client is not None:
            await client.close()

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
        await self._cancel_routes(acc_ids, preserve_normal=True)

        async def one(acc_id):
            worker = self.workers.get(acc_id)
            if worker is None:
                return
            acc = self.find(acc_id)
            if acc is not None:
                acc.auto_rejoin = bool(auto_rejoin)
            await worker.connect_voice(guild_id, channel_id, mute, deaf)

        # Each worker serializes its own voice operations. Do not serialize
        # unrelated accounts behind one account's slow Discord handshake.
        await asyncio.gather(*(one(acc_id) for acc_id in acc_ids))

    def leave_voice(self, acc_ids: List[str]) -> None:
        LOOP.submit(self._leave_many(list(acc_ids)))

    async def _leave_many(self, acc_ids) -> None:
        await self._cancel_routes(acc_ids)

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

    def mass_move(self, acc_ids: List[str], guild_id: str, channel_id: str,
                  delay: float = 0.8, mute: Optional[bool] = None,
                  deaf: Optional[bool] = None) -> None:
        """Move every ticked account to the same voice channel.

        The accounts go one after another, ``delay`` seconds apart.  A single
        room then has one connection handshake at a time, which is calmer
        than ten at once, and a slow account cannot hold up the rest.  A
        ``delay`` of zero is the opposite request: every account starts at
        the same moment, with no hidden connect time between them.  Routes
        are cancelled first, exactly like a single move, so nothing pulls an
        account back to where it was.

        ``mute``/``deaf`` left as None keep each account's own state; pass a
        bool to force it for everyone.
        """
        ids = [acc_id for acc_id in acc_ids if acc_id]
        if not ids:
            raise EngineError("Tick at least one account first.",
                              "no_selection")
        LOOP.submit(self._mass_move(ids, str(guild_id), str(channel_id),
                                    max(0.0, float(delay or 0.0)),
                                    mute, deaf))

    async def _mass_move(self, acc_ids, guild_id, channel_id, delay, mute,
                         deaf) -> None:
        await self._cancel_routes(acc_ids, preserve_normal=True)
        moved = 0
        problems = []

        async def move_one(acc_id) -> bool:
            worker = self.workers.get(acc_id)
            acc = self.find(acc_id)
            if worker is None or acc is None or not acc.logged_in:
                problems.append(acc.name if acc is not None else acc_id)
                return False
            try:
                acc.auto_rejoin = True
                acc.note = "Mass move: joining " + channel_id + "…"
                self.on_change()
                await worker.connect_voice(
                    guild_id, channel_id,
                    bool(acc.self_mute) if mute is None else bool(mute),
                    bool(acc.self_deaf) if deaf is None else bool(deaf))
                acc.note = "Mass move: joined"
                self.on_change()
                return True
            except asyncio.CancelledError:
                raise
            except Exception as exc:
                problems.append(acc.name)
                acc.note = "Mass move failed: " + str(exc)[:120]
                warn(f"mass move {acc.name}: {exc}")
                self.on_change()
                return False

        if delay <= 0:
            # "Together" means together: every account starts its handshake
            # in the same event-loop turn.  A sequential loop here put an
            # invisible connect time between the joins, which is exactly the
            # delay the user set to zero.
            results = await asyncio.gather(
                *(move_one(acc_id) for acc_id in acc_ids),
                return_exceptions=True)
            moved = sum(1 for result in results if result is True)
        else:
            for index, acc_id in enumerate(acc_ids):
                if index:
                    await asyncio.sleep(delay)
                if await move_one(acc_id):
                    moved += 1

        info("mass move: " + str(moved) + "/" + str(len(acc_ids)) +
             " moved to " + channel_id +
             (("; skipped " + ", ".join(problems[:4])) if problems else ""))

    def set_ghost(self, acc_ids: List[str], on: bool) -> None:
        """Turn presence-hiding on or off for the selected accounts.

        The account stays connected (and keeps its voice connection); only
        its presence goes invisible.  Discord does not offer an invisible
        voice join, so the voice channel still lists the account.  See the
        worker method for the protocol detail.
        """
        ids = [acc_id for acc_id in acc_ids if acc_id]
        if not ids:
            raise EngineError("Tick at least one account first.",
                              "no_selection")
        LOOP.submit(self._ghost_many(ids, bool(on)))

    async def _ghost_many(self, acc_ids, on: bool) -> None:
        for acc_id in acc_ids:
            worker = self.workers.get(acc_id)
            acc = self.find(acc_id)
            if worker is None or acc is None:
                continue
            acc.ghost = bool(on)
            await worker.set_ghost(bool(on))
        self.on_change()

    def dispatch_route(self, intents: List[Tuple[str, str, str]]) -> int:
        """Scatter accounts: each intent is (acc_id, guild_id, channel_id)."""
        if not intents:
            return 0
        LOOP.submit(self._dispatch(list(intents)))
        return len(intents)

    async def _dispatch(self, intents) -> None:
        await self._cancel_routes(
            [acc_id for acc_id, _, _ in intents], preserve_normal=True)

        async def one(acc_id, guild_id, channel_id):
            worker = self.workers.get(acc_id)
            if worker is None:
                return
            acc = self.find(acc_id)
            mute = acc.self_mute if acc is not None else False
            deaf = acc.self_deaf if acc is not None else False
            if acc is not None:
                acc.auto_rejoin = True
            await worker.connect_voice(guild_id, channel_id, mute, deaf)

        await asyncio.gather(*(one(a, g, c) for a, g, c in intents))

    def dispatch_route_plans(self, plans: List[dict]) -> int:
        if not plans:
            return 0
        LOOP.submit(self._start_route_plans(list(plans)))
        return len(plans)

    async def _start_route_plans(self, plans) -> None:
        await self._cancel_routes([plan["id"] for plan in plans])
        for plan in plans:
            account = self.find(plan["id"])
            if account is None:
                continue
            account.note = "Starting route plan…"
            mode = str(plan.get("mode") or "stay")
            account.follow_voice_moves = mode == "normal"
            self._route_modes[plan["id"]] = mode
            self._route_tasks[plan["id"]] = asyncio.create_task(
                self._run_route_plan(plan))
        self.on_change()

    # A spam route is deliberately fast, but not faster than Discord's voice
    # gateway tolerates.  One join every ~3 seconds, at most 12 a minute, is
    # the sweet spot: quick enough to feel instant, slow enough that the
    # account is not flagged or rate-limited.
    _SPAM_MIN_GAP = 3.5
    _SPAM_WINDOW = 60.0
    _SPAM_MAX_PER_WINDOW = 10

    async def _spam_gap(self, joins: List[float], account) -> None:
        """Reserve the next globally safe spam-join slot, then wait for it.

        Every account shares one reservation queue.  Without it, ten accounts
        on ten routes all saw an empty personal history and joined together,
        which is exactly the burst Discord rate-limits.  Reserving a slot
        under a lock means the joins are spread out even when the routes run
        concurrently.
        """
        async with self._spam_lock:
            now = time.monotonic()
            self._spam_joins[:] = [stamp for stamp in self._spam_joins
                                   if now - stamp < self._SPAM_WINDOW]
            reserved = max(now, getattr(self, "_spam_next_at", 0.0))
            if len(self._spam_joins) >= self._SPAM_MAX_PER_WINDOW:
                reserved = max(reserved,
                               self._spam_joins[0] + self._SPAM_WINDOW + 0.9)
            gap = self._SPAM_MIN_GAP * random.uniform(1.0, 1.4)
            self._spam_joins.append(reserved)
            self._spam_next_at = reserved + gap
        if joins is not None:
            joins.append(reserved)

        delay = reserved - time.monotonic()
        if delay > 0.05:
            deadline = time.monotonic() + delay
            announced = False
            while True:
                left = deadline - time.monotonic()
                if left <= 0.0:
                    break
                if account is not None and (left > 1.5 or not announced):
                    # A silent minute looked exactly like spam had stopped.
                    account.note = ("Spam pacing — waiting " +
                                    str(int(math.ceil(left))) +
                                    "s so Discord does not rate-limit this "
                                    "account…")
                    self.on_change()
                    announced = True
                await asyncio.sleep(min(1.0, max(0.1, left)))

    @staticmethod
    def _rate_limited(error: str) -> bool:
        text = (error or "").lower()
        return ("rate" in text or "429" in text or "4006" in text or
                "too many" in text)

    async def _join_with_retry(self, acc_id: str, guild_id: str,
                               channel_id: str, attempts: int = 3):
        """Join one channel, retrying politely instead of ending the route.

        A cycle that has been running for a while can hit a transient 4006
        or a voice-state race.  Giving up there made the whole route stop
        after a few moves; backing off and trying again keeps it alive
        without hammering Discord.
        """
        delay = 1.0
        error = ""
        for attempt in range(max(1, attempts)):
            worker = self.workers.get(acc_id)
            account = self.find(acc_id)
            if worker is None or account is None or not account.logged_in:
                return False, "offline"
            try:
                await worker.connect_voice(
                    guild_id, channel_id,
                    account.self_mute, account.self_deaf)
            except asyncio.CancelledError:
                # A voice task is shared per account: when the rejoin loop or
                # another join supersedes ours, *that* task is cancelled, and
                # the CancelledError surfaces here.  Re-raising it killed the
                # whole route after a few hops ("it works 3-4 times and then
                # nothing"), which looked like a rate limit but was this.
                # Only a cancel aimed at the route itself should end it.
                task = asyncio.current_task()
                if task is not None and task.cancelling():
                    raise
                await asyncio.sleep(0.4)
                continue
            except Exception as exc:
                error = str(exc)
                account.error = error
            error = account.error or error
            if self._rate_limited(error):
                account.note = ("Discord rate-limited this account; waiting " +
                                "before trying again…")
                self.on_change()
                await asyncio.sleep(random.uniform(8.0, 16.0))
                continue
            if await self._await_voice(account, channel_id, True, 3.0):
                return True, ""
            account.note = ("Join did not land yet; retrying " +
                            str(attempt + 1) + "/" + str(attempts) + "…")
            self.on_change()
            await asyncio.sleep(delay)
            delay = min(delay * 1.8, 8.0)
        return False, error or "join did not land"

    async def _await_voice(self, account, channel_id: str, joined: bool,
                           timeout: float = 3.0) -> bool:
        """Wait until the gateway's voice state matches what we asked for.

        ``connect_voice``/``leave_voice`` finish when Discord accepts the
        request, but the VOICE_STATE_UPDATE that updates the account can land
        a moment later.  Reading the field immediately used to make a good
        join look like a failure and stop the whole spam route, which is why
        it sometimes did nothing at all.
        """
        wanted = str(channel_id or "")
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            current = str(getattr(account, "voice_channel_id", "") or "")
            if joined and current == wanted:
                return True
            if not joined and not current:
                return True
            await asyncio.sleep(0.1)
        return False

    async def _run_route_plan(self, plan) -> None:
        acc_id = plan["id"]
        current_task = asyncio.current_task()
        account = self.find(acc_id)
        mode = plan.get("mode", "stay")
        if account is not None:
            account.follow_voice_moves = mode == "normal"
        interval = float(plan.get("interval", 30.0) or 30.0)
        try:
            repeat = int(plan.get("repeat", 1))
        except (TypeError, ValueError):
            repeat = 1
        if repeat < 0:
            repeat = 1
        if mode == "spam" and repeat == 1:
            # Older maps stored the default "1" for spam, which turned a
            # forever loop into a single pass: spam looked like it stopped
            # after a few seconds.  A one-round spam run is never useful, so
            # treat it as the forever (0) it was meant to be.
            repeat = 0
        sound = str(plan.get("sound") or "")
        # A logic box on the blueprint can stagger the start or rotate which
        # channel each account begins at, so several accounts do not walk the
        # map in lockstep.
        offset = max(0.0, float(plan.get("offset") or 0.0))
        start_index = int(plan.get("start_index") or 0)
        # Per-account music from a logic box: it can only start once the
        # account is actually in a voice channel, so it starts after the first
        # successful join of the route.
        music_path = str(plan.get("music_path") or "")
        music_volume = float(plan.get("music_volume", 1.0) or 1.0)
        music_boost = float(plan.get("music_boost", 1.0) or 1.0)
        music_loop = bool(plan.get("music_loop"))
        music_started = False
        try:
            steps = list(plan["steps"])
            if steps and start_index:
                cut = start_index % len(steps)
                steps = steps[cut:] + steps[:cut]
            if offset > 0.0:
                if account is not None:
                    account.note = ("Waiting " + str(int(round(offset))) +
                                    "s before this route starts…")
                    self.on_change()
                await asyncio.sleep(offset)
            if mode == "normal":
                if account is None or not steps:
                    if account is not None:
                        account.error = "Normal routing needs at least one wired voice channel."
                        account.note = account.error
                    self.on_change()
                    return

                guild_id, channel_id, channel_name = steps[0]
                account.note = "Normal · joining " + channel_name
                account.auto_rejoin = True
                self.on_change()
                landed, reason = await self._join_with_retry(
                    acc_id, guild_id, channel_id, 4)
                if not landed:
                    account = self.find(acc_id)
                    if account is not None:
                        account.error = "Normal route could not join " + \
                                        channel_name + ": " + reason
                        account.note = account.error
                        self.on_change()
                    return
                account = self.find(acc_id)
                if account is None:
                    return
                account.note = "Following your voice channel"
                self.on_change()
                await asyncio.Event().wait()
                return

            if mode in ("spam", "play_then_leave"):
                rounds = 0
                joins = []
                while True:
                    for index, (guild_id, channel_id, channel_name) in enumerate(steps):
                        worker = self.workers.get(acc_id)
                        account = self.find(acc_id)
                        if worker is None or account is None or not account.logged_in:
                            return

                        if mode == "spam":
                            # Discord starts refusing voice joins (4006 / 429)
                            # when an account hops too quickly.  Keep a floor
                            # between joins and a rolling cap per minute, with
                            # jitter so the pattern is not machine-perfect.
                            await self._spam_gap(joins, account)
                            joins.append(time.monotonic())

                        label = "Spam" if mode == "spam" else "Play & leave"
                        account.note = (label + " " + str(index + 1) + "/" +
                                        str(len(steps)) + " · " + channel_name)
                        account.auto_rejoin = True
                        self.on_change()
                        landed, reason = await self._join_with_retry(
                            acc_id, guild_id, channel_id, 3)
                        if not landed:
                            # A dropped join must not end the route: skip to
                            # the next channel and keep the loop alive.
                            account = self.find(acc_id)
                            if account is not None:
                                account.note = ("Could not join " + channel_name +
                                                " · " + (reason or "skipped"))
                                self.on_change()
                            await asyncio.sleep(0.8)
                            continue

                        if mode == "play_then_leave":
                            await self._play_route_sound(worker, account, sound,
                                                         interval)
                        else:
                            await asyncio.sleep(interval)

                        worker = self.workers.get(acc_id)
                        account = self.find(acc_id)
                        if worker is None or account is None:
                            return
                        await worker.leave_voice()
                        await self._await_voice(account, channel_id, False, 2.0)
                        if mode == "spam":
                            # A short settle keeps the next join from racing
                            # the gateway's leave event at 0.5s speeds.
                            await asyncio.sleep(max(0.6, min(interval, 1.2)))
                        else:
                            await asyncio.sleep(interval)
                    rounds += 1
                    if repeat > 0 and rounds >= repeat:
                        return
            while True:
                for index, (guild_id, channel_id, channel_name) in enumerate(steps):
                    worker = self.workers.get(acc_id)
                    account = self.find(acc_id)
                    if worker is None or account is None or not account.logged_in:
                        return

                    account.note = ("Route " + str(index + 1) + "/" +
                                    str(len(steps)) + " · " + channel_name)
                    account.auto_rejoin = True
                    self.on_change()
                    landed, reason = await self._join_with_retry(
                        acc_id, guild_id, channel_id, 4)
                    if not landed:
                        # Never kill a cycle on one bad hop.  Wait the normal
                        # interval and try the next channel on the next pass.
                        account = self.find(acc_id)
                        if account is not None:
                            account.note = ("Skipped " + channel_name +
                                            " · " + (reason or "join failed"))
                            self.on_change()
                        await asyncio.sleep(interval)
                        continue
                    if music_path and not music_started:
                        music_started = True
                        try:
                            source = await worker.build_playback(
                                music_path, music_volume, music_boost,
                                loop=music_loop, start=0.0)
                            if source is not None:
                                worker.start_playback(source, music_path,
                                                      music_volume, music_boost)
                                info(f"route music started for {account.name}")
                        except Exception as exc:
                            warn(f"route music for {acc_id}: {exc}")
                    if mode == "stay":
                        return
                    if mode == "sequence_once" and index == len(steps) - 1:
                        return
                    await asyncio.sleep(interval)
        except asyncio.CancelledError:
            raise
        except Exception as exc:
            if account is not None:
                account.error = f"Route failed: {exc}"
            warn(f"route for {acc_id} failed: {exc}")
        finally:
            account = self.find(acc_id)
            if account is not None:
                account.follow_voice_moves = False
            if self._route_tasks.get(acc_id) is current_task:
                self._route_tasks.pop(acc_id, None)
                self._route_modes.pop(acc_id, None)
            if account is not None and account.note.startswith(
                    ("Route ", "Starting route", "Spam ", "Play & leave ",
                     "Joining ", "Following your voice channel")):
                account.note = ""
            self.on_change()

    async def _play_route_sound(self, worker, account, sound: str,
                                interval: float) -> None:
        """Play the route's sound on one account and wait for it to finish."""
        path = sound or self.session.path
        if not path:
            await asyncio.sleep(max(interval, 0.5))
            return
        with self.session.lock:
            volume = self.session.volume
            boost = self.session.boost
        source = await worker.build_playback(path, volume, boost,
                                             loop=False, start=0.0)
        if source is None:
            await asyncio.sleep(max(interval, 0.5))
            return
        if not worker.start_playback(source, path, volume, boost):
            await asyncio.sleep(max(interval, 0.5))
            return

        # The worker flips ``playing`` off when ffmpeg reaches the end.  A
        # hard cap keeps a stuck stream from pinning the route forever.
        deadline = time.monotonic() + 600.0
        await asyncio.sleep(0.2)
        while account.playing and time.monotonic() < deadline:
            await asyncio.sleep(0.2)
        if account.playing:
            worker.stop_playback()

    def stop_route_plans(self, acc_ids: Optional[List[str]] = None,
                         leave: bool = False) -> int:
        ids = list(acc_ids) if acc_ids else None
        count = (sum(1 for acc_id in ids if acc_id in self._route_tasks)
                 if ids is not None else len(self._route_tasks))
        LOOP.submit(self._stop_routes(ids, leave))
        return count

    async def _stop_routes(self, acc_ids: Optional[List[str]],
                           leave: bool) -> None:
        """Cancel route loops, then optionally walk the accounts out.

        A route that is stopped used to leave every account sitting in the
        last channel it reached, which looked like Stop did nothing.  When
        the window asks for it, the same accounts now leave voice too.
        """
        await self._cancel_routes(acc_ids)
        if not leave:
            return
        ids = list(acc_ids) if acc_ids else list(self.workers)
        for acc_id in ids:
            worker = self.workers.get(acc_id)
            account = self.find(acc_id)
            if worker is None or account is None:
                continue
            account.auto_rejoin = False
            try:
                # leave_voice is safe even when the account is not in a
                # channel: it clears the intent and stops any rejoin loop.
                await worker.leave_voice()
            except Exception as exc:
                warn(f"leave after route stop for {account.name}: {exc}")
            # A leave that Discord accepts but the gateway never confirms used
            # to leave the account sitting in the room for good, which is
            # exactly what "Stop does nothing" looked like.  Ask once more if
            # the account is still there a moment later.
            if not await self._await_voice(account, "", False, 2.5):
                account.auto_rejoin = False
                try:
                    await worker.leave_voice()
                except Exception as exc:
                    warn(f"second leave after route stop for {account.name}: {exc}")
        self.on_change()

    async def _cancel_routes(self, acc_ids: Optional[List[str]],
                             preserve_normal: bool = False) -> None:
        ids = list(self._route_tasks) if acc_ids is None else list(acc_ids)
        tasks = []
        current_task = asyncio.current_task()
        route_modes = getattr(self, "_route_modes", {})
        for acc_id in ids:
            if preserve_normal and route_modes.get(acc_id) == "normal":
                continue
            account = self.find(acc_id)
            if account is not None:
                account.follow_voice_moves = False
            task = self._route_tasks.pop(acc_id, None)
            route_modes.pop(acc_id, None)
            if task is None or task is current_task or task.done():
                continue
            task.cancel()
            tasks.append(task)
        if tasks:
            await asyncio.gather(*tasks, return_exceptions=True)

    # ---------------- playback ----------------
    def play_song(self, acc_ids, path: str, volume: float, boost: float,
                  loop: bool, restart: bool = False,
                  one_per_channel: bool = False) -> None:
        """Play ``path``, keeping every account on the same second.

        If the same file is already loaded the accounts carry on from where
        the song is, so adding one more account does not restart it for the
        rest.  ``restart`` (and switching files) starts from zero.

        ``one_per_channel`` picks a single account for each voice channel:
        two accounts in the same room would otherwise play the same track
        twice, which is heard as a flam or an echo.
        """
        LOOP.submit(self._prepare_and_play_song(
            list(acc_ids) if acc_ids else None, path, volume, boost, loop,
            restart, one_per_channel))

    async def _prepare_and_play_song(self, acc_ids, path, volume, boost,
                                     loop, restart, one_per_channel):
        from .audio import resolve_media

        # Take the request slot before the slow part.  Stopping while a link
        # is still being resolved bumps this id, and the check below then
        # throws the resolved track away instead of starting it a few seconds
        # after the user pressed Stop.
        self._playback_request_id += 1
        request_id = self._playback_request_id
        try:
            song = await asyncio.to_thread(resolve_media, path) if (
                str(path).startswith(("http://", "https://"))
                or not os.path.isfile(path)) else path
        except Exception as exc:
            if request_id == self._playback_request_id:
                warn("could not resolve playback link %s: %s" % (path, exc))
            return
        if request_id != self._playback_request_id:
            return
        if not song:
            warn("could not resolve playback link: %s" % path)
            return

        session = self.session
        with session.lock:
            if restart or session.path != song:
                session.load(song, volume, boost, loop)
                position = 0.0
            else:
                session.volume = volume
                session.boost = boost
                session.loop = loop
                session.resume()
                position = session.position()
                if session.duration and position >= session.duration - 0.25:
                    session.load(song, volume, boost, loop)
                    position = 0.0
        self._playlist_active = path.lower().endswith(".ffconcat")
        if not self._playlist_active:
            self._set_playlist(status="idle", title="", url="", count=0,
                               downloaded=0, current="", loop=False, error="")
        LOOP.submit(self._play_many(list(acc_ids) if acc_ids else None,
                                    song, volume, boost, loop, position,
                                    request_id, one_per_channel))

    def play_playlist(self, acc_ids: List[str], url: str, loop: bool,
                      volume: float = 1.0, boost: float = 1.0) -> None:
        """Prepare and play every item in a playlist without blocking commands."""
        self._playback_request_id += 1
        self._playlist_active = True
        self._set_playlist(status="preparing", title="", url=url, count=0,
                           downloaded=0, current="Reading playlist…",
                           loop=bool(loop), error="")
        LOOP.submit(self._prepare_playlist(list(acc_ids), url, loop, volume,
                                           boost, self._playback_request_id))

    async def _prepare_playlist(self, acc_ids, url, loop, volume, boost,
                                request_id) -> None:
        from .audio import download_playlist, probe_duration, thumbnail_for_media

        last_progress = [0.0]

        def progress(info):
            if request_id != self._playback_request_id:
                raise RuntimeError("Playlist download cancelled")
            if info.get("status") != "downloading":
                return
            now = time.monotonic()
            if now - last_progress[0] < 0.6:
                return
            last_progress[0] = now
            title = str(info.get("info_dict", {}).get("title") or "track")
            index = int(info.get("info_dict", {}).get("playlist_index") or 0)
            count = int(info.get("info_dict", {}).get("playlist_count") or 0)
            self._set_playlist(status="downloading", current=title,
                               downloaded=index, count=count)

        try:
            manifest, title, count = await asyncio.to_thread(
                download_playlist, url, progress)
            if request_id != self._playback_request_id:
                return
            await asyncio.to_thread(probe_duration, manifest)
            if request_id != self._playback_request_id:
                return
            self._set_playlist(status="starting", title=title, count=count,
                               thumbnail=thumbnail_for_media(manifest),
                               downloaded=count, current="")
            self.play_song(acc_ids, manifest, volume, boost, loop,
                           restart=True, one_per_channel=True)
        except Exception as exc:
            if request_id == self._playback_request_id:
                self._playlist_active = False
                self._set_playlist(status="error", error=str(exc),
                                   current="", loop=bool(loop))
                warn(f"playlist playback failed: {exc}")

    def _one_per_channel(self, acc_ids) -> List[str]:
        """Keep the first account of each voice channel, drop its clones."""
        picked: List[str] = []
        seen = set()
        for acc_id in acc_ids:
            account = self.find(acc_id)
            if account is None:
                continue
            key = (account.voice_guild_id or "", account.voice_channel_id or "")
            if key == ("", ""):
                # Not in a channel: the join is still negotiating, so keep it.
                picked.append(acc_id)
                continue
            if key in seen:
                continue
            seen.add(key)
            picked.append(acc_id)
        return picked

    async def _play_many(self, acc_ids, path, volume, boost, loop,
                         start: float = 0.0, request_id=None,
                         one_per_channel: bool = False) -> None:
        if request_id is None:
            request_id = self._playback_request_id
        if not acc_ids:
            acc_ids = [a.id for a in self.accounts if a.voice_channel_id]
        if one_per_channel:
            acc_ids = self._one_per_channel(acc_ids)

        async def build_one(acc_id):
            worker = self.workers.get(acc_id)
            if worker is None:
                return None
            source = await worker.build_playback(
                path, volume, boost, loop=loop, start=start)
            return (worker, source) if source is not None else None

        built = [result for result in await asyncio.gather(
            *(build_one(acc_id) for acc_id in acc_ids)) if result is not None]
        if request_id != self._playback_request_id:
            for _, source in built:
                source.cleanup()
            return

        # Source construction launches ffmpeg off the gateway loop; stop and
        # connection commands remain responsive while files are prepared.
        started = 0
        for worker, source in built:
            if worker.start_playback(source, path, volume, boost):
                started += 1
        if started:
            info(f"playing '{path}' at {start:0.1f}s on {started}/{len(acc_ids)}")
            if getattr(self, "_playlist_active", False) and path.lower().endswith(".ffconcat"):
                self._set_playlist(status="playing", current="")
        else:
            self.session.freeze()
            if getattr(self, "_playlist_active", False) and path.lower().endswith(".ffconcat"):
                self._playlist_active = False
                self._set_playlist(status="error",
                                   error="No selected account could start playback.")
            warn(f"could not start '{path}' on any selected account")
        self.on_change()

    def move_playback(self, acc_id: str, guild_id: str = "",
                      channel_id: str = "") -> None:
        """Move the current track onto one account, without restarting it.

        Every other account stops first, so the same song is heard once
        instead of twice with a slight echo.  If a channel is given the
        target is moved there before the stream is rebuilt, which is what
        "move the music to this account" means when it is in another room.
        """
        LOOP.submit(self._move_playback(acc_id, guild_id, channel_id))

    async def _move_playback(self, acc_id: str, guild_id: str,
                             channel_id: str) -> None:
        session = self.session
        target = self.find(acc_id)
        worker = self.workers.get(acc_id)
        if target is None or worker is None:
            return
        with session.lock:
            path = session.path
            position = session.position() if path else 0.0
            volume, boost, loop = (session.volume, session.boost,
                                   session.loop)

        # One source of sound: silence everybody else first.
        for account in list(self.accounts):
            if account.id == acc_id or not account.playing:
                continue
            other = self.workers.get(account.id)
            if other is not None:
                other.stop_playback()

        if guild_id and channel_id:
            await worker.connect_voice(guild_id, channel_id,
                                       target.self_mute, target.self_deaf)
        if not path:
            self.on_change()
            return

        source = await worker.build_playback(
            path, volume, boost, loop=loop, start=position)
        if source is not None:
            worker.start_playback(source, path, volume, boost)
        self.on_change()

    def stop_audio(self, acc_ids: Optional[List[str]] = None) -> None:
        self._playback_request_id += 1
        LOOP.submit(self._stop_many(list(acc_ids) if acc_ids else None))

    async def _stop_many(self, acc_ids) -> None:
        if not acc_ids:
            acc_ids = [a.id for a in self.accounts if a.playing]
        for acc_id in acc_ids:
            worker = self.workers.get(acc_id)
            if worker is not None:
                worker.stop_playback()
        # Nobody is playing any more: remember the spot so the next play
        # carries on from here instead of starting over.
        if not any(a.playing for a in self.accounts):
            self.session.freeze()
            if getattr(self, "_playlist_active", False):
                self._playlist_active = False
                self._set_playlist(status="stopped")
        self.on_change()

    def set_playback_volume(self, volume: float,
                            acc_ids: Optional[List[str]] = None) -> None:
        self.session.volume = max(0.0, float(volume))
        LOOP.submit(self._volume_many(list(acc_ids) if acc_ids else None,
                                      volume))

    def set_playback_loop(self, loop: bool,
                          acc_ids: Optional[List[str]] = None) -> None:
        """Turn looping on or off for what is playing right now.

        The loop flag lives inside the audio source, so the stream is rebuilt
        at the current second with the new flag.  Without this the checkbox
        only mattered the next time a track started, which looked like the
        toggle did nothing.
        """
        self.session.loop = bool(loop)
        LOOP.submit(self._loop_many(list(acc_ids) if acc_ids else None,
                                    bool(loop)))

    async def _loop_many(self, acc_ids, loop: bool) -> None:
        session = self.session
        with session.lock:
            path = session.path
            position = session.position()
            volume, boost = session.volume, session.boost
        ids = acc_ids or [a.id for a in self.accounts if a.playing]
        if not path or not ids:
            self.on_change()
            return
        for acc_id in ids:
            worker = self.workers.get(acc_id)
            if worker is None:
                continue
            source = await worker.build_playback(
                path, volume, boost, loop=loop, start=position)
            if source is not None:
                worker.start_playback(source, path, volume, boost)
        self.on_change()

    # ---------------- per-account music ----------------
    #
    # The shared session above is for "one song everywhere".  Each worker
    # already owns its own stream, so an account can also play a track of its
    # own - a different file, its own volume and boost, its own loop - while
    # the account next to it plays something else.
    def play_tracks(self, tracks: List[dict]) -> int:
        """Start one independent track per account.  Returns the count."""
        clean = [track for track in tracks if track.get("id")]
        if not clean:
            return 0
        self._playback_request_id += 1
        request_id = self._playback_request_id
        LOOP.submit(self._play_tracks(clean, request_id))
        return len(clean)

    async def _play_tracks(self, tracks, request_id: int) -> None:
        # Two presses in a row used to look identical in the log: the first
        # request is superseded while ffmpeg is still building its audio, it
        # reports "nothing started", and only the last press actually plays.
        # Count the three outcomes apart so the log never lies.
        state = {"started": 0, "superseded": 0, "failed": 0}

        async def one(track):
            acc_id = str(track.get("id") or "")
            path = str(track.get("path") or "")
            worker = self.workers.get(acc_id)
            account = self.find(acc_id)
            if worker is None or account is None or not path:
                state["failed"] += 1
                return
            volume = float(track.get("volume", 1.0) or 1.0)
            boost = float(track.get("boost", 1.0) or 1.0)
            loop = bool(track.get("loop"))
            source = await worker.build_playback(path, volume, boost,
                                                 loop=loop, start=0.0)
            if source is None:
                state["failed"] += 1
                return
            if request_id != self._playback_request_id:
                try:
                    source.cleanup()
                except Exception:
                    pass
                state["superseded"] += 1
                return
            if worker.start_playback(source, path, volume, boost):
                state["started"] += 1
            else:
                state["failed"] += 1

        await asyncio.gather(*(one(track) for track in tracks))
        if state["started"]:
            info("per-account music started on "
                 f"{state['started']}/{len(tracks)} account(s)")
        elif state["superseded"]:
            info("per-account music: a newer request replaced this one")
        else:
            warn("per-account music: nothing started - is the account in a "
                 "voice channel, and is the file readable?")
        self.on_change()

    def set_track_levels(self, acc_id: str, volume: float,
                         boost: float) -> None:
        """Change one account's own track volume/boost without a restart."""
        def apply():
            worker = self.workers.get(acc_id)
            if worker is None:
                return
            worker.set_volume(max(0.0, float(volume)))
            worker.set_boost(max(0.0, float(boost)))

        try:
            LOOP.loop.call_soon_threadsafe(apply)
        except RuntimeError:
            apply()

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
            pos = session.position() + float(delta)
        self.seek_to(pos, acc_ids)

    def seek_to(self, position: float,
                acc_ids: Optional[List[str]] = None) -> None:
        """Seek the shared playback clock and restart only active players."""
        session = self.session
        with session.lock:
            if not session.path:
                return
            pos = max(0.0, float(position))
            if session.duration > 0.0 and pos >= session.duration:
                pos = (0.0 if session.loop
                       else max(0.0, session.duration - 1.0))
            session.load(session.path, session.volume, session.boost,
                         session.loop, start=pos)
            song, volume, boost, loop = (session.path, session.volume,
                                         session.boost, session.loop)

        targets = (list(acc_ids) if acc_ids is not None else
                   [account.id for account in self.accounts if account.playing])
        self._playback_request_id += 1
        request_id = self._playback_request_id
        if not targets:
            session.freeze()
            self.on_change()
            return
        LOOP.submit(self._play_many(targets, song, volume, boost, loop, pos,
                                    request_id))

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
