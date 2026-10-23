"""Alvoxa engine - the headless half of the app.

Nothing in this package touches a window.  The desktop app (C#) starts
``python -m engine`` and then talks to it over stdin/stdout, one JSON object
per line:

    <- {"id": 7, "cmd": "voice.join", "args": {"ids": ["ab12"], ...}}
    -> {"id": 7, "ok": true, "data": {...}}
    -> {"event": "state", "data": {...}}        (pushed whenever something changes)

protocol.py owns the framing, commands.py is the list of verbs, and every
feature lives in its own module so the same code is never written twice.
"""

from .config import PROJECT_VERSION as __version__
