"""What is installed and what is missing - detected once, in one place.

The desktop app asks for summary() on startup and shows the answer on the
Dashboard, so a missing piece (no davey, no opus, no ffmpeg) is a line of
text instead of a mysterious failure later.
"""

from __future__ import annotations

import json
import os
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

# Optional: turns YouTube/Spotify/Apple links into a playable audio file.
# Local files work without it.  The version is read from package metadata
# instead of importing yt-dlp: that import is one of the slowest parts of
# startup (and tens of megabytes of RAM) for something most launches never
# use.  audio.py imports it lazily, the first time a link actually needs it.
def _optional_version(distribution: str, module: str) -> str:
    try:
        from importlib import metadata as _metadata
        return _metadata.version(distribution)
    except Exception:
        pass
    try:
        import importlib.util as _util
        if _util.find_spec(module) is not None:
            return "installed"
    except Exception:
        pass
    return ""


YTDLP_VERSION = _optional_version("yt-dlp", "yt_dlp")

HAVE_DISCORD = discord is not None
HAVE_LISTEN = voice_listen is not None

try:
    from discord.ext.native_voice import (
        FFmpegMediaSource,
        FFmpegVideoSource,
        StreamClient,
        VideoTranscoderConfig,
        VoiceClient as NativeVoiceClient,
    )
    SCREEN_SHARE_ERR = ""
except Exception as exc:                      # pragma: no cover
    FFmpegMediaSource = None
    FFmpegVideoSource = None
    VideoTranscoderConfig = None
    StreamClient = None
    NativeVoiceClient = None
    SCREEN_SHARE_ERR = str(exc)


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


def _cache_file() -> str:
    base = os.environ.get("ALVOXA_DATA_DIR")
    if not base:
        base = os.path.join(
            os.environ.get("LOCALAPPDATA", os.path.expanduser("~")), "Alvoxa")
    return os.path.join(base, "capabilities.json")


def cached_summary():
    """The last answer, read from disk in a few milliseconds.

    The Dashboard can draw the whole strip immediately on the second launch
    while a fresh check runs in the background.  A stale answer is still
    better than an empty card, and the refresh replaces it a moment later.
    """
    try:
        with open(_cache_file(), "r", encoding="utf-8") as handle:
            data = json.load(handle)
        if isinstance(data, dict) and data.get("_cache") == 1:
            data.pop("_cache", None)
            return data
    except Exception:
        pass
    return None


def _remember(answer: dict) -> None:
    try:
        path = _cache_file()
        folder = os.path.dirname(path)
        if folder:
            os.makedirs(folder, exist_ok=True)
        payload = dict(answer)
        payload["_cache"] = 1
        with open(path, "w", encoding="utf-8") as handle:
            json.dump(payload, handle)
    except Exception:
        pass


def summary() -> dict:
    """The capability strip shown on the Dashboard."""
    from .audio import find_ffmpeg
    answer = {
        "python": sys.version.split()[0],
        "discord": HAVE_DISCORD,
        "discord_error": DISCORD_ERR,
        "davey": DAVEY_OK,
        "opus": opus_ready(),
        "listen": HAVE_LISTEN,
        "listen_error": LISTEN_ERR,
        "speaker": speaker_ready(),
        "screen_share": NativeVoiceClient is not None,
        "screen_share_error": SCREEN_SHARE_ERR,
        "ffmpeg": find_ffmpeg() or "",
        "ytdlp": YTDLP_VERSION,
    }
    _remember(answer)
    return answer