"""Everything about sound: ffmpeg, gain, and the playback clock.

The same three knobs are used for the audio going *out* to a channel (volume,
boost, loop) and the audio coming *in* for local listening (handled in
listener.py), so both go through the helpers here.
"""

from __future__ import annotations

import os
import shutil
import subprocess
import sys
import threading
import time
from typing import Dict, Optional

from . import config
from .deps import discord, HAVE_DISCORD
from .log import debug, warn

AUDIO_EXTS = (".mp3", ".wav", ".m4a", ".aac", ".ogg", ".oga", ".opus",
              ".flac", ".wma", ".mp4", ".mkv", ".webm", ".mov", ".aiff")

_ffmpeg_cache: Dict[str, object] = {"checked": False, "path": None}


def find_ffmpeg() -> Optional[str]:
    """Locate ffmpeg once - PATH, the usual install folders, imageio-ffmpeg."""
    if _ffmpeg_cache["checked"]:
        return _ffmpeg_cache["path"]  # type: ignore[return-value]
    _ffmpeg_cache["checked"] = True

    exe = shutil.which("ffmpeg")
    if not exe:
        local = os.environ.get("LOCALAPPDATA", "")
        candidates = [
            os.path.join(local, "Microsoft", "WinGet", "Links", "ffmpeg.exe"),
            r"C:\ffmpeg\bin\ffmpeg.exe",
            r"C:\Program Files\ffmpeg\bin\ffmpeg.exe",
            os.path.join(config.APP_DIR, "ffmpeg.exe"),
            os.path.join(config.APP_DIR, "bin", "ffmpeg.exe"),
        ]
        exe = next((c for c in candidates if c and os.path.isfile(c)), None)

    if not exe:
        try:
            import imageio_ffmpeg  # type: ignore
            guess = imageio_ffmpeg.get_ffmpeg_exe()
            if guess and os.path.isfile(guess):
                exe = guess
        except Exception:
            exe = None

    if exe:
        debug(f"ffmpeg: {exe}")
    _ffmpeg_cache["path"] = exe
    return exe


# ----------------------------------------------------------------------
# gain
# ----------------------------------------------------------------------
def _clamp16(value: int) -> int:
    if value > 32767:
        return 32767
    if value < -32768:
        return -32768
    return value


def apply_gain(data: bytes, gain: float) -> bytes:
    """Scale 16-bit PCM by ``gain`` with clipping.

    Standard library only, because audioop was removed from modern Python.
    Anything above 1.0 makes the audio louder and clipped - which is exactly
    what the BOOST control is for.
    """
    if not data or gain == 1.0:
        return data
    if gain <= 0.0:
        return bytes(len(data))
    import array
    samples = array.array("h")
    samples.frombytes(data)
    swap = sys.byteorder != "little"
    if swap:
        samples.byteswap()
    out = array.array("h", (_clamp16(int(s * gain)) for s in samples))
    if swap:
        out.byteswap()
    return out.tobytes()


_AudioSourceBase = discord.AudioSource if HAVE_DISCORD else object


class GainSource(_AudioSourceBase):
    """Live ``volume`` (0..2) and ``boost`` (1..8) on top of any source.

    This is the only place the outgoing level is applied, so both sliders act
    on a stream that is already playing - no restart, no 2x ceiling.
    """

    def __init__(self, base, volume: float = 1.0, boost: float = 1.0) -> None:
        self.base = base
        self.volume = max(0.0, float(volume))
        self.boost = max(0.0, float(boost))

    @property
    def gain(self) -> float:
        return self.volume * self.boost

    def read(self) -> bytes:
        data = self.base.read()
        gain = self.gain
        if data and gain != 1.0:
            data = apply_gain(data, gain)
        return data

    def is_opus(self) -> bool:
        return False

    def cleanup(self) -> None:
        try:
            self.base.cleanup()
        except Exception:
            pass


class WavFileSource(_AudioSourceBase):
    """Minimal 48 kHz / 16-bit WAV reader - the fallback without ffmpeg."""

    def __init__(self, path: str, loop: bool = False, start: float = 0.0):
        import wave
        self._wave = wave.open(path, "rb")
        if self._wave.getsampwidth() != 2 or self._wave.getframerate() != 48000:
            self._wave.close()
            raise ValueError("WAV must be 16-bit / 48000 Hz (install ffmpeg)")
        self._channels = self._wave.getnchannels()
        self._loop = bool(loop)
        if start and start > 0.02:
            try:
                self._wave.setpos(int(start * 48000))
            except Exception:
                pass

    def read(self) -> bytes:
        import array
        frames = self._wave.readframes(960)
        if not frames:
            if not self._loop:
                return b""
            try:
                self._wave.rewind()
            except Exception:
                return b""
            frames = self._wave.readframes(960)
            if not frames:
                return b""
        if self._channels == 1:
            mono = array.array("h")
            mono.frombytes(frames)
            stereo = array.array("h")
            for sample in mono:
                stereo.append(sample)
                stereo.append(sample)
            return stereo.tobytes()
        return frames

    def is_opus(self) -> bool:
        return False

    def cleanup(self) -> None:
        try:
            self._wave.close()
        except Exception:
            pass


def has_audio_support() -> bool:
    return HAVE_DISCORD and find_ffmpeg() is not None


_duration_cache: Dict[str, float] = {}


def probe_duration(path: str) -> float:
    """Length of a media file in seconds (0.0 when unknown). Cached."""
    if path in _duration_cache:
        return _duration_cache[path]
    duration = 0.0
    probe = shutil.which("ffprobe")
    if not probe:
        exe = find_ffmpeg()
        if exe:
            guess = os.path.join(os.path.dirname(exe), "ffprobe.exe")
            if os.path.isfile(guess):
                probe = guess
    if probe:
        try:
            res = subprocess.run(
                [probe, "-v", "error", "-show_entries", "format=duration",
                 "-of", "default=nw=1:nk=1", path],
                capture_output=True, text=True, timeout=8)
            duration = float((res.stdout or "").strip() or 0.0)
        except Exception:
            duration = 0.0
    _duration_cache[path] = duration
    return duration


def build_audio_source(path: str, volume: float = 1.0, boost: float = 1.0,
                       loop: bool = False, start: float = 0.0):
    """The single factory for outgoing audio: seek + loop + volume + boost."""
    if not HAVE_DISCORD or not path or not os.path.isfile(path):
        return None

    base = None
    exe = find_ffmpeg()
    if exe:
        # ffmpeg does the seeking and looping for us, before the first frame.
        options = []
        if loop:
            options.append("-stream_loop -1")
        if start and start > 0.02:
            options.append(f"-ss {start:0.3f}")
        try:
            base = discord.FFmpegPCMAudio(
                path, executable=exe,
                before_options=" ".join(options) if options else None)
        except Exception as exc:
            warn(f"ffmpeg source failed: {exc}")
            base = None

    if base is None:
        # No ffmpeg (or it refused the file): the plain WAV reader is the last
        # resort, and it can seek and loop by itself.
        try:
            base = WavFileSource(path, loop=loop, start=start)
        except Exception:
            base = None

    if base is None:
        return None

    # Seeking is done by ffmpeg only on the first read, so a non-zero start
    # with the WAV fallback is handled inside WavFileSource itself.
    if start and start > 0.02 and find_ffmpeg():
        pass
    return GainSource(base, volume, boost)


class PlaybackSession:
    """Keeps every account on the same second of the same song.

    The clock keeps running while anyone is playing, so starting the file on
    one more account continues where the others are, and stopping everyone
    freezes it for the next play.
    """

    def __init__(self) -> None:
        self.lock = threading.RLock()
        self.path = ""
        self.base = 0.0
        self.anchor = time.monotonic()
        self.running = False
        self.duration = 0.0
        self.volume = 1.0
        self.boost = 1.0
        self.loop = False

    def position(self) -> float:
        with self.lock:
            if self.running:
                pos = self.base + (time.monotonic() - self.anchor)
            else:
                pos = self.base
            if self.loop and self.duration > 0.5:
                pos = pos % self.duration
            return max(0.0, pos)

    def load(self, path: str, volume: float, boost: float, loop: bool,
             start: float = 0.0) -> None:
        # Probe first: it takes a moment, and the clock must only start once
        # the fields below are set, otherwise accounts would seek ahead.
        duration = probe_duration(path)
        with self.lock:
            self.path = path
            self.base = max(0.0, float(start))
            self.volume = float(volume)
            self.boost = float(boost)
            self.loop = bool(loop)
            self.duration = duration
            self.anchor = time.monotonic()
            self.running = True

    def resume(self) -> None:
        with self.lock:
            if not self.running:
                self.anchor = time.monotonic()
                self.running = True

    def restart(self) -> None:
        with self.lock:
            self.base = 0.0
            self.anchor = time.monotonic()
            self.running = True

    def freeze(self) -> None:
        with self.lock:
            if self.running:
                self.base = self.position()
                self.anchor = time.monotonic()
                self.running = False

    def clear(self) -> None:
        with self.lock:
            self.path = ""
            self.base = 0.0
            self.running = False
            self.duration = 0.0
            self.volume = 1.0
            self.boost = 1.0
            self.loop = False

    def snapshot(self) -> dict:
        with self.lock:
            path = self.path
            duration = self.duration
            volume = self.volume
            boost = self.boost
            loop = self.loop
            running = self.running
        return {
            "path": path,
            "name": os.path.basename(path) if path else "",
            "position": round(self.position(), 2),
            "duration": round(duration, 2),
            "running": bool(running),
            "volume": volume,
            "boost": boost,
            "loop": loop,
            "supported": has_audio_support(),
        }


def silence_check() -> str:
    """A one-line answer to 'why is there no sound?' for the status strip."""
    if not HAVE_DISCORD:
        return "discord.py-self is not installed"
    if find_ffmpeg() is None:
        warn("ffmpeg not found - only 48 kHz 16-bit WAV files can be played")
        return "ffmpeg not found - only 48 kHz WAV files can be played"
    return ""
