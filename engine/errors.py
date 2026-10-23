"""The one exception type the desktop app knows about.

Anything raised as an EngineError comes back to the caller as
``{"ok": false, "error": {"code": ..., "message": ...}}`` and the UI shows the
message as-is, so the text has to be written for a human.
"""

from __future__ import annotations


class EngineError(Exception):
    def __init__(self, message: str, code: str = "error") -> None:
        super().__init__(message)
        self.message = str(message)
        self.code = code or "error"
