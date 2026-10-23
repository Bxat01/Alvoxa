"""A tiny timer thread - the engine's replacement for a UI event loop.

The Tkinter build used widget.after() for everything that has to happen
"a moment later": retrying a voice attach, healing a dead socket, undeafening
an account.  Widgets are gone, so this is what is left: one thread sleeping on
a condition variable until the next job is due.
"""

from __future__ import annotations

import heapq
import itertools
import threading
import time

_lock = threading.Condition()
_jobs: list = []
_counter = itertools.count()
_running = False


def _worker() -> None:
    while True:
        with _lock:
            while not _jobs:
                _lock.wait()
            when, _, _, fn = _jobs[0]
            delay = when - time.monotonic()
            if delay > 0:
                _lock.wait(delay)
                continue
            heapq.heappop(_jobs)
        try:
            fn()
        except Exception:
            # A failing job must never take the timer thread with it.
            pass


def start() -> None:
    global _running
    with _lock:
        if _running:
            return
        _running = True
    threading.Thread(target=_worker, name="scheduler", daemon=True).start()


def later(delay: float, fn) -> None:
    """Run ``fn`` once, ``delay`` seconds from now."""
    with _lock:
        heapq.heappush(_jobs, (time.monotonic() + max(0.0, delay),
                               next(_counter), 0, fn))
        _lock.notify()


def every(interval: float, fn) -> None:
    """Run ``fn`` now and then every ``interval`` seconds, forever."""
    def tick():
        try:
            fn()
        finally:
            later(interval, tick)
    later(0.0, tick)
