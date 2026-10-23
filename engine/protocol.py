"""Newline-delimited JSON over stdin/stdout.

Call protect_stdout() before anything else imports something chatty: it hands
back the real stdout (the wire) and points sys.stdout at stderr, so a stray
print() from us or from a library can never wedge itself between two protocol
messages.
"""

from __future__ import annotations

import json
import sys
import threading


class Channel:
    """The framed pipe the desktop app speaks through."""

    def __init__(self, reader=None, writer=None) -> None:
        self._reader = reader if reader is not None else sys.stdin
        self._writer = writer if writer is not None else sys.stdout
        self._lock = threading.Lock()

    def send(self, payload: dict) -> None:
        line = json.dumps(payload, ensure_ascii=False, separators=(",", ":"))
        with self._lock:
            try:
                self._writer.write(line + "\n")
                self._writer.flush()
            except Exception:
                # The app closed the pipe (or is shutting down).  Nothing
                # useful left to do at this point.
                pass

    def read(self):
        """Next message as a dict, or None once the input stream ends."""
        try:
            line = self._reader.readline()
        except Exception:
            return None
        if not line:
            return None
        line = line.strip()
        if not line:
            return {}
        try:
            data = json.loads(line)
        except Exception:
            return {"bad_json": line}
        return data if isinstance(data, dict) else {"bad_json": line}


def protect_stdout():
    """Reserve stdout for the protocol and push every other print to stderr."""
    real = sys.stdout
    if real is None:
        return None
    try:
        sys.stdout = sys.stderr
    except Exception:
        pass
    return real
