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
                self._write(line)
            except UnicodeEncodeError:
                # A single character the stream cannot hold must not cost the
                # whole message: escape it and try once more.
                self._write(json.dumps(payload, ensure_ascii=True,
                                       separators=(",", ":")))
            except Exception as exc:
                # The app closed the pipe (or is shutting down).  Nothing
                # useful left to do at this point - but say so in the log,
                # because a message the app never sees looks like a hang.
                try:
                    from .log import error
                    error(f"could not write to the app: {exc!r}")
                except Exception:
                    pass

    def _write(self, line: str) -> None:
        self._writer.write(line + "\n")
        self._writer.flush()

    def read(self):
        """Next message as a dict, or None once the input stream ends."""
        try:
            line = self._reader.readline()
        except UnicodeDecodeError:
            # Skip one line we cannot read; the connection is still alive.
            return {}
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


def _utf8(stream):
    """Point a standard stream at UTF-8, whatever Windows picked at startup.

    A piped stdout defaults to the ANSI code page.  One server name in
    Cyrillic or Arabic then fails to encode, the whole state event is thrown
    away, and the window looks like the account never connected.  A piped
    stdin has the same fault in reverse: a non-ASCII search term or message
    comes back as a decode error.  The wire is UTF-8 at both ends, always.
    """
    if stream is None:
        return None
    try:
        stream.reconfigure(encoding="utf-8", errors="replace")
        return stream
    except Exception:
        pass
    try:
        import io
        return io.TextIOWrapper(stream.buffer, encoding="utf-8",
                                errors="replace", newline="\n",
                                line_buffering=True)
    except Exception:
        return stream


def protect_stdout():
    """Reserve stdout for the protocol and push every other print to stderr."""
    real = _utf8(sys.stdout)
    try:
        sys.stdin = _utf8(sys.stdin)
    except Exception:
        pass
    try:
        sys.stderr = _utf8(sys.stderr)
    except Exception:
        pass
    if real is None:
        return None
    try:
        sys.stdout = sys.stderr
    except Exception:
        pass
    return real
