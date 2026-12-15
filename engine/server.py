"""The read/dispatch/push loop.

Three moving parts:

  * the reader, which is this thread - it blocks on stdin and answers one
    request at a time,
  * a pump thread, which pushes a fresh state snapshot on a fixed tick so
    positions, meters and meter text stay live,
  * everything else (Discord, the listener, ffmpeg) happening on its own
    thread and calling back into the snapshot.
"""

from __future__ import annotations

import threading
import traceback

from .commands import COMMANDS
from .errors import EngineError
from .log import debug, error, info, warn

TICK = 0.35


def _redacted(args: dict) -> dict:
    """The debug log must never keep a Discord token around in plain text."""
    return {
        key: ("***" if "token" in key.lower() or "password" in key.lower() else value)
        for key, value in args.items()
    }


class Server:
    def __init__(self, channel, engine) -> None:
        self.channel = channel
        self.engine = engine
        self._stop = threading.Event()
        self._last_busy = False

    # ------------------------------------------------------------------
    def serve(self) -> int:
        info("engine ready")
        threading.Thread(target=self._pump, name="state-pump",
                         daemon=True).start()
        self._push_state()

        while not self._stop.is_set():
            message = self.channel.read()
            if message is None:
                break
            self._handle(message)

        self.engine.shutdown()
        info("engine stopped")
        return 0

    # ------------------------------------------------------------------
    def _handle(self, message: dict) -> None:
        if "bad_json" in message:
            warn(f"ignoring a malformed line: {message['bad_json'][:80]}")
            return

        request_id = message.get("id")
        command = str(message.get("cmd") or "")
        args = message.get("args")
        if not isinstance(args, dict):
            args = {}

        if command == "shutdown":
            self._reply(request_id, {"message": "Bye."})
            self._stop.set()
            return

        handler = COMMANDS.get(command)
        if handler is None:
            self._reply_error(request_id, "unknown_command",
                              f"Unknown command '{command}'.")
            return

        debug(f"-> {command} {_redacted(args)}")
        try:
            data = handler(self.engine, args)
        except EngineError as exc:
            self._reply_error(request_id, exc.code, exc.message)
            return
        except Exception as exc:
            error(f"{command} failed: {exc}")
            for line in traceback.format_exc().splitlines()[-4:]:
                error("  " + line)
            self._reply_error(request_id, "internal",
                              f"{command} failed: {exc}")
            return
        self._reply(request_id, data if isinstance(data, dict) else {})

    # ------------------------------------------------------------------
    def _reply(self, request_id, data: dict) -> None:
        self.channel.send({"id": request_id, "ok": True, "data": data or {}})

    def _reply_error(self, request_id, code: str, message: str) -> None:
        self.channel.send({"id": request_id, "ok": False,
                           "error": {"code": code, "message": message}})

    def _push_state(self) -> None:
        try:
            self.channel.send({"event": "state",
                               "data": self.engine.snapshot()})
        except Exception as exc:
            warn(f"state push failed: {exc}")

    def _pump(self) -> None:
        """Keep the app fed, but idle quietly when nothing is happening."""
        quiet_ticks = 0
        while not self._stop.is_set():
            self._stop.wait(TICK)
            if self._stop.is_set():
                break
            changed = self.engine.take_dirty()
            busy = self.engine.busy
            if changed or busy or self._last_busy:
                self._push_state()
                quiet_ticks = 0
            else:
                # Nothing is moving: a slow heartbeat is plenty.
                quiet_ticks += 1
                if quiet_ticks >= 10:
                    quiet_ticks = 0
                    self._push_state()
            self._last_busy = busy
