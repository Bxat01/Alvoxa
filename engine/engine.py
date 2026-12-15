"""The engine facade: one object holding the controller, the listener and the
capability report, plus the state snapshot the desktop app renders.

Keeping this in one place means the command layer stays a thin list of verbs -
no command reaches into a worker or a global.
"""

from __future__ import annotations

import json
import threading
import time

from . import accounts as account_store
from . import config, deps, guilds
from .audio import display_name, thumbnail_for_media, artist_for_media, album_for_media
from .captcha import CaptchaBroker
from .chat import ChatManager
from .controller import Controller
from .errors import EngineError
from .listener import ListenManager
from .log import info, warn
from .loop import LOOP


class Engine:
    def __init__(self, on_change=None) -> None:
        self.on_change = on_change or (lambda: None)
        # Draw the last answer straight away (a tiny disk read), then refresh
        # it in the background.  The card is never an empty "checking…" wall.
        self.capabilities = deps.cached_summary() or {"_pending": True}

        # The broker is built first because every account's client is handed
        # its callback at login; it only learns about the controller after,
        # once there is one to ask.
        self.captcha = CaptchaBroker(self._touch)
        self.controller = Controller(self._touch, self.captcha.handler,
                                     self.captcha.finish_account)
        self.captcha.controller = self.controller

        self.chat = ChatManager(self.controller, self._touch)
        self.controller.worker_hooks.append(self.chat.attach)

        self.listen = ListenManager(self.controller, self._touch)
        self._dirty = threading.Event()
        self._started_at = time.time()
        self._closing = False
        self._capability_thread = threading.Thread(
            target=self._load_capabilities,
            name="capability-check",
            daemon=True)
        self._capability_thread.start()

    def _load_capabilities(self) -> None:
        try:
            capabilities = deps.summary()
        except Exception as exc:
            warn(f"capability check failed: {exc}")
            capabilities = {"_check_error": str(exc)}
        self.capabilities = capabilities
        self._touch()

    # ------------------------------------------------------------------
    # change notification
    # ------------------------------------------------------------------
    def _touch(self) -> None:
        self._dirty.set()
        try:
            self.on_change()
        except Exception:
            pass

    def take_dirty(self) -> bool:
        """True once per burst of changes, so the emitter can skip idle ticks."""
        if self._dirty.is_set():
            self._dirty.clear()
            return True
        return False

    @property
    def busy(self) -> bool:
        return bool(self.listen.listener is not None
                    or any(a.playing for a in self.controller.accounts))

    # ------------------------------------------------------------------
    # snapshot
    # ------------------------------------------------------------------
    def snapshot(self) -> dict:
        session = self.controller.session
        return {
            "version": config.PROJECT_VERSION,
            "name": config.PROJECT_NAME,
            "tagline": config.PROJECT_TAGLINE,
            "url": config.PROJECT_URL,
            "accounts_file": config.ACCOUNTS_FILE,
            "uptime": round(time.time() - self._started_at, 1),
            "capabilities": self.capabilities,
            "accounts": [a.state() for a in self.controller.accounts],
            "playback": {
                "path": session.path,
                "name": display_name(session.path),
                "thumbnail": thumbnail_for_media(session.path),
                "artist": artist_for_media(session.path),
                "album": album_for_media(session.path),
                "position": round(session.position(), 1),
                "duration": round(session.duration, 1),
                "running": bool(session.running),
                "volume": session.volume,
                "boost": session.boost,
                "loop": bool(session.loop),
                "playing": sum(1 for a in self.controller.accounts if a.playing),
                "playlist": self.controller.playlist_state(),
            },
            "listen": self.listen.status(),
            "chat": self.chat.status(),
            "captcha": self.captcha.status(),
            "follow_me": self.controller.follow_me_status(),
            "guilds": guilds.known_guilds(self.controller),
        }

    # ------------------------------------------------------------------
    # accounts
    # ------------------------------------------------------------------
    def account_detail(self, acc_id: str) -> dict:
        acc = self.controller.find(acc_id)
        if acc is None:
            raise EngineError("That account no longer exists.", "not_found")
        return {"id": acc.id, "name": acc.name, "token": acc.token}

    def import_accounts(self, blob: str, connect: bool = True) -> dict:
        entries = account_store.parse_token_blob(blob)
        if not entries:
            raise EngineError("No usable tokens found in that text.",
                              "bad_input")
        known = {a.token for a in self.controller.accounts}
        added = []
        for entry in entries:
            if entry["token"] in known:
                continue
            known.add(entry["token"])
            acc = self.controller.add_account(entry["name"], entry["token"],
                                              connect=False)
            added.append(acc.id)
        account_store.save_accounts(self.controller.accounts)
        if connect:
            for acc_id in added:
                self.controller.start_account(acc_id)
        info(f"imported {len(added)} account(s), skipped "
             f"{len(entries) - len(added)} duplicate(s)")
        self._touch()
        message = ("Imported " + str(len(added)) + " account(s).")
        if connect and added:
            message += " Connecting now."
        return {"added": len(added),
                "skipped": len(entries) - len(added),
                "ids": added,
                "message": message}

    def export_accounts(self) -> dict:
        return {"count": len(self.controller.accounts),
                "json": json.dumps([a.to_dict() for a in self.controller.accounts],
                                   indent=2)}

    # ------------------------------------------------------------------
    # shutdown
    # ------------------------------------------------------------------
    def shutdown(self) -> None:
        if self._closing:
            return
        self._closing = True
        info("engine shutting down")
        try:
            self.listen.stop(quiet=True)
        except Exception:
            pass
        try:
            self.controller.shutdown()
        except Exception:
            pass
        time.sleep(0.4)
        LOOP.stop()
