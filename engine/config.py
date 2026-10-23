"""Names, paths and the version string - in one place.

Everything else imports from here instead of repeating literals.
"""

from __future__ import annotations

import os

PROJECT_NAME = "Alvoxa"
PROJECT_VERSION = "0.0.4"
PROJECT_TAGLINE = "Multi-Account Discord Voice Control"
PROJECT_URL = "https://github.com/Bxat01/Alvoxa"

# .../engine/config.py -> the folder above engine/ is the project root.
# Packaged builds set these paths so account data never needs to live beside
# the executable or inside PyInstaller's temporary extraction directory.
APP_DIR = os.environ.get(
    "ALVOXA_APP_DIR",
    os.path.dirname(os.path.dirname(os.path.abspath(__file__))),
)
DATA_DIR = os.environ.get("ALVOXA_DATA_DIR", APP_DIR)

ACCOUNTS_FILE = os.path.join(DATA_DIR, "accounts.json")
LOG_FILE = os.path.join(DATA_DIR, "engine.log")

# Set to "1" to start the engine without logging the stored accounts in.
# The desktop app connects them itself, so this is only interesting when
# poking at the engine by hand.
NO_AUTOSTART = os.environ.get("ALVOXA_NO_AUTOSTART") == "1"
