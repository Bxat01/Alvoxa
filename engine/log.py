"""Logging that never touches stdout.

stdout is the wire between the engine and the desktop app, so *everything*
here goes to stderr.  The log is mirrored into engine.log as well, which is
what you want when the desktop app swallows the console.
"""

from __future__ import annotations

import os
import sys
import threading
import time

from . import config

_lock = threading.Lock()
_log_handle = None
_to_file = True

LEVELS = ("debug", "info", "warn", "error")


def _file():
    """Open engine.log on first use; stay quiet if that is not possible."""
    global _log_handle, _to_file
    if _log_handle is None and _to_file:
        try:
            _log_handle = open(config.LOG_FILE, "a", encoding="utf-8")
        except Exception:
            _to_file = False
    return _log_handle


def disable_file_log():
    global _to_file
    _to_file = False


def log(level: str, message: str) -> None:
    """Write one line to stderr (and the log file)."""
    stamp = time.strftime("%H:%M:%S")
    line = f"{stamp} [{level.upper():5}] {message}"
    with _lock:
        try:
            sys.stderr.write(line + "\n")
            sys.stderr.flush()
        except Exception:
            pass
        handle = _file()
        if handle is not None:
            try:
                handle.write(line + "\n")
                handle.flush()
            except Exception:
                pass


def debug(message: str) -> None:
    if os.environ.get("ALVOXA_DEBUG") == "1":
        log("debug", message)


def info(message: str) -> None:
    log("info", message)


def warn(message: str) -> None:
    log("warn", message)


def error(message: str) -> None:
    log("error", message)


def close() -> None:
    global _log_handle
    with _lock:
        if _log_handle is not None:
            try:
                _log_handle.close()
            except Exception:
                pass
            _log_handle = None
