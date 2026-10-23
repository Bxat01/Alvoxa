"""One asyncio loop, living on a background thread.

discord.py is async while the engine is driven by plain threads, so every
call into Discord is handed to this loop with run_coroutine_threadsafe().  A
caller that does not care about the result never waits; a caller that does
(say, resolving an invite) can block on the returned future with a timeout.
"""

from __future__ import annotations

import asyncio
import threading


class AsyncLoop:
    def __init__(self, name: str = "alvoxa-loop") -> None:
        self.loop = asyncio.new_event_loop()
        self._thread = threading.Thread(target=self._run, name=name, daemon=True)
        self._thread.start()

    def _run(self) -> None:
        asyncio.set_event_loop(self.loop)
        self.loop.run_forever()

    def submit(self, coro):
        """Schedule ``coro``; returns a concurrent.futures.Future."""
        return asyncio.run_coroutine_threadsafe(coro, self.loop)

    def task(self, coro) -> None:
        """Fire and forget - callbacks are expected to report back themselves."""
        asyncio.run_coroutine_threadsafe(coro, self.loop)

    def run(self, coro, timeout: float = 30.0):
        """Run a coroutine and wait for its result (or raise on timeout)."""
        return self.submit(coro).result(timeout)

    def stop(self) -> None:
        try:
            self.loop.call_soon_threadsafe(self.loop.stop)
        except Exception:
            pass


LOOP = AsyncLoop()
