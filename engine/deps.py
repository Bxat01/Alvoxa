"""What is installed and what is missing - detected once, in one place.

The desktop app asks for summary() on startup and shows the answer on the
Dashboard, so a missing piece (no davey, no opus, no ffmpeg) is a line of
text instead of a mysterious failure later.
"""

from __future__ import annotations

import sys

try:
    import discord
    DISCORD_ERR = ""
except Exception as exc:                      # pragma: no cover
    discord = None
    DISCORD_ERR = str(exc)

# Voice now runs over the E2EE (DAVE) protocol; without this package the
# client joins and is immediately dropped again.
try:
    import davey as _davey  # noqa: F401
    DAVEY_OK = True
except Exception:
    DAVEY_OK = False

try:
    from . import voice_listen
    LISTEN_ERR = ""
except Exception as exc:                      # pragma: no cover
    voice_listen = None
    LISTEN_ERR = str(exc)

HAVE_DISCORD = discord is not None
HAVE_LISTEN = voice_listen is not None


def make_bot(captcha_handler=None):
    """A self-bot client, whatever this version of discord.py-self wants.

    ``captcha_handler`` is handed straight to the library: it calls it when
    Discord asks for a human, and waits for the answer.
    """
    if discord is None:
        raise RuntimeError("discord library is not available")

    extra = {}
    if captcha_handler is not None:
        extra["captcha_handler"] = captcha_handler

    try:
        return discord.Client(self_bot=True, **extra)
    except TypeError:
        # Either an old build (no captcha_handler) or one that does not take
        # self_bot.  Fall back one step at a time rather than giving up.
        try:
            return discord.Client(**extra)
        except TypeError:
            return discord.Client()


def opus_ready() -> bool:
    if voice_listen is None:
        return False
    try:
        return bool(voice_listen.ensure_opus())
    except Exception:
        return False


def speaker_ready() -> bool:
    if voice_listen is None:
        return False
    try:
        return bool(voice_listen.speaker_available())
    except Exception:
        return False


def summary() -> dict:
    """The capability strip shown on the Dashboard."""
    from .audio import find_ffmpeg
    return {
        "python": sys.version.split()[0],
        "discord": HAVE_DISCORD,
        "discord_error": DISCORD_ERR,
        "davey": DAVEY_OK,
        "opus": opus_ready(),
        "listen": HAVE_LISTEN,
        "listen_error": LISTEN_ERR,
        "speaker": speaker_ready(),
        "ffmpeg": find_ffmpeg() or "",
    }
