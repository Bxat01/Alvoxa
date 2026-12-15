"""Everything about sound: ffmpeg, gain, and the playback clock.

The same three knobs are used for the audio going *out* to a channel (volume,
boost, loop) and the audio coming *in* for local listening (handled in
listener.py), so both go through the helpers here.
"""

from __future__ import annotations

import hashlib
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

# Links that are a *page*, not a media file. FFmpeg needs the direct audio
# stream resolved by yt-dlp before it can play these.
_PAGE_HOSTS = ("youtube.com", "youtu.be", "music.youtube.com",
               "spotify.com", "open.spotify.com", "music.apple.com",
               "soundcloud.com", "vimeo.com", "tiktok.com")

_media_cache: Dict[str, str] = {}
_media_titles: Dict[str, str] = {}
_media_thumbnails: Dict[str, str] = {}
_media_artists: Dict[str, str] = {}
_media_albums: Dict[str, str] = {}
_media_durations: Dict[str, float] = {}
_stream_cache: Dict[str, tuple] = {}
_playlist_cache: Dict[str, tuple] = {}
_media_download_locks: Dict[str, threading.Lock] = {}
_media_download_locks_lock = threading.Lock()


def _looks_like_page(url: str) -> bool:
    low = (url or "").lower()
    if any(host in low for host in _PAGE_HOSTS):
        return True
    clean = low.split("?", 1)[0].split("#", 1)[0]
    return not clean.endswith(AUDIO_EXTS)


def _media_cache_dir() -> str:
    base = os.environ.get("ALVOXA_DATA_DIR")
    if not base:
        base = os.path.join(
            os.environ.get("LOCALAPPDATA", os.path.expanduser("~")), "Alvoxa")
    folder = os.path.join(base, "media")
    try:
        os.makedirs(folder, exist_ok=True)
    except Exception:
        pass
    return folder


def _search_title(url: str) -> str:
    """Spotify/Apple pages do not expose a stream, but their oEmbed endpoint
    gives the title and artist.  That is enough to find the same track."""
    try:
        import json
        import urllib.request
        import urllib.parse
        endpoint = ("https://open.spotify.com/oembed?url="
                    if "spotify" in url else
                    "https://music.apple.com/oembed?url=")
        with urllib.request.urlopen(endpoint + urllib.parse.quote(url, safe=""),
                                    timeout=8) as response:
            data = json.load(response)
        return str(data.get("title") or "").strip()
    except Exception:
        return ""


def _artist_of(info: dict) -> str:
    for key in ("artist", "creator", "uploader", "channel"):
        value = str(info.get(key) or "").strip()
        if value:
            return value
    return ""


def _album_of(info: dict) -> str:
    for key in ("album", "playlist_title"):
        value = str(info.get(key) or "").strip()
        if value:
            return value
    return ""


def _thumbnail(info: dict) -> str:
    thumbnails = info.get("thumbnails") or []
    usable = [item for item in thumbnails
              if isinstance(item, dict) and item.get("url")]

    def area(item):
        try:
            return int(item.get("width") or 0) * int(item.get("height") or 0)
        except (TypeError, ValueError):
            return 0

    if usable:
        usable.sort(key=area)
        return str(usable[-1]["url"])
    return str(info.get("thumbnail") or "")


def _resolve_page_stream(url: str, search: bool = False) -> str:
    """Resolve a page to a short-lived audio stream instead of downloading it."""
    cached = _stream_cache.get(url)
    if cached and time.time() - cached[0] < 900:
        return cached[1]
    with _media_download_locks_lock:
        lock = _media_download_locks.setdefault(url, threading.Lock())
    with lock:
        cached = _stream_cache.get(url)
        if cached and time.time() - cached[0] < 900:
            return cached[1]
        try:
            import yt_dlp  # type: ignore
        except Exception as exc:
            raise RuntimeError("yt-dlp is required to play this music link") from exc

        target = "ytsearch1:" + url if search else url
        if "spotify" in url.lower() or "music.apple.com" in url.lower():
            title = _search_title(url)
            if not title:
                raise RuntimeError("Could not read the title from this music link")
            target = "ytsearch1:" + title
        options = {
            "format": "bestaudio/best",
            "noplaylist": True,
            "quiet": True,
            "no_warnings": True,
            "skip_download": True,
            "cachedir": os.path.join(_media_cache_dir(), ".cache"),
        }
        try:
            with yt_dlp.YoutubeDL(options) as ydl:
                info = ydl.extract_info(target, download=False)
                if not info:
                    raise RuntimeError("No audio was found at this link")
                if info.get("entries"):
                    info = next((entry for entry in info["entries"] if entry), None)
                if not info:
                    raise RuntimeError("No audio was found at this link")
                stream = str(info.get("url") or "")
                if not stream:
                    formats = info.get("formats") or []
                    audio_formats = [fmt for fmt in formats
                                     if fmt.get("url") and
                                     (fmt.get("acodec") or "none") != "none"]
                    if audio_formats:
                        audio_formats.sort(
                            key=lambda fmt: int(fmt.get("abr") or 0))
                        stream = str(audio_formats[-1]["url"])
                if not stream:
                    raise RuntimeError("Could not resolve a playable audio stream")
                _media_titles[url] = str(info.get("title") or url)
                _media_thumbnails[url] = _thumbnail(info)
                _media_artists[url] = _artist_of(info)
                _media_albums[url] = _album_of(info)
                try:
                    _media_durations[url] = float(info.get("duration") or 0)
                except (TypeError, ValueError):
                    _media_durations[url] = 0.0
                _stream_cache[url] = (time.time(), stream)
                return stream
        except Exception as exc:
            warn(f"could not resolve music link: {exc}")
            raise RuntimeError(f"Could not open this music link: {exc}") from exc


def _ytdlp_download(url: str) -> str:
    with _media_download_locks_lock:
        lock = _media_download_locks.setdefault(url, threading.Lock())
    with lock:
        return _download_media_once(url)


def _download_media_once(url: str) -> str:
    """Download a page link with yt-dlp and return the local audio file."""
    if url in _media_cache and os.path.isfile(_media_cache[url]):
        return _media_cache[url]
    try:
        import yt_dlp  # type: ignore
    except Exception:
        warn("yt-dlp is not installed - YouTube/Spotify links cannot be played")
        return ""

    target = url
    if "spotify" in url.lower() or "music.apple.com" in url.lower():
        title = _search_title(url)
        if not title:
            warn("could not read the title of that music link")
            return ""
        target = "ytsearch1:" + title

    folder = _media_cache_dir()
    outtmpl = os.path.join(folder, "%(extractor)s-%(id)s.%(ext)s")
    options = {
        "format": "bestaudio/best",
        "outtmpl": outtmpl,
        "noplaylist": True,
        "quiet": True,
        "no_warnings": True,
        "nocheckcertificate": True,
        "restrictfilenames": False,
        "cachedir": os.path.join(folder, ".cache"),
    }
    try:
        with yt_dlp.YoutubeDL(options) as ydl:
            info = ydl.extract_info(target, download=True)
            if info is None:
                return ""
            if "entries" in info:
                entries = [one for one in (info.get("entries") or []) if one]
                info = entries[0] if entries else None
            if not info:
                return ""
            path = ydl.prepare_filename(info)
        if path and os.path.isfile(path):
            _media_cache[url] = path
            _media_titles[url] = str(info.get("title") or os.path.basename(path))
            _media_thumbnails[url] = _thumbnail(info)
            _media_artists[url] = _artist_of(info)
            _media_albums[url] = _album_of(info)
            debug(f"resolved media link to {path}")
            return path
    except Exception as exc:
        warn(f"could not download media link: {exc}")
    return ""


def download_playlist(url: str, progress=None):
    """Download a playlist as normalized audio and return an ffconcat file.

    All items are retained in order; an ffmpeg stream loop therefore repeats
    the complete playlist rather than only its first track.
    """
    cached = _playlist_cache.get(url)
    if cached and os.path.isfile(cached[0]):
        return cached
    try:
        import yt_dlp  # type: ignore
    except Exception as exc:
        raise RuntimeError("yt-dlp is required to download playlists") from exc

    folder = _media_cache_dir()
    options = {
        "format": "bestaudio/best",
        "outtmpl": os.path.join(folder, "%(extractor)s-%(id)s.%(ext)s"),
        "noplaylist": False,
        "quiet": True,
        "no_warnings": True,
        "nocheckcertificate": True,
        "cachedir": os.path.join(folder, ".cache"),
        "postprocessors": [{
            "key": "FFmpegExtractAudio",
            "preferredcodec": "mp3",
            "preferredquality": "192",
        }],
    }
    if progress is not None:
        options["progress_hooks"] = [progress]

    try:
        with yt_dlp.YoutubeDL(options) as ydl:
            info = ydl.extract_info(url, download=True)
            if not info:
                raise RuntimeError("The playlist link returned no tracks")
            entries = info.get("entries")
            if entries is None:
                entries = [info]
            paths = []
            titles = []
            for entry in entries:
                if not entry:
                    continue
                requested = entry.get("requested_downloads") or []
                path = (requested[0].get("filepath")
                        if requested else entry.get("_filename"))
                if not path or not os.path.isfile(path):
                    path = ydl.prepare_filename(entry)
                root, extension = os.path.splitext(path)
                if extension.lower() != ".mp3" and os.path.isfile(root + ".mp3"):
                    path = root + ".mp3"
                if os.path.isfile(path):
                    paths.append(os.path.abspath(path))
                    titles.append(str(entry.get("title") or os.path.basename(path)))
    except Exception as exc:
        warn(f"could not download playlist: {exc}")
        raise RuntimeError(f"Could not download playlist: {exc}") from exc

    if not paths:
        raise RuntimeError("No playable tracks were found in that playlist")

    digest = hashlib.sha256(url.encode("utf-8")).hexdigest()
    manifest = os.path.join(folder, "playlist-" + digest + ".ffconcat")
    temporary = manifest + ".tmp"
    with open(temporary, "w", encoding="utf-8", newline="\n") as handle:
        handle.write("ffconcat version 1.0\n")
        for path in paths:
            escaped = path.replace("\\", "/").replace("'", "'\\''")
            handle.write("file '" + escaped + "'\n")
    os.replace(temporary, manifest)
    result = (manifest, str(info.get("title") or titles[0]), len(paths))
    _playlist_cache[url] = result
    _media_titles[manifest] = result[1]
    _media_thumbnails[manifest] = _thumbnail(info)
    _media_artists[manifest] = _artist_of(info)
    _media_albums[manifest] = _album_of(info)
    return result


def display_name(path: str) -> str:
    """Return a resolved media title when one is known, otherwise its name."""
    return _media_titles.get(path, os.path.basename(path) if path else "")


def thumbnail_for_media(path: str) -> str:
    return _media_thumbnails.get(path, "")


def artist_for_media(path: str) -> str:
    return _media_artists.get(path, "")


def album_for_media(path: str) -> str:
    return _media_albums.get(path, "")


def resolve_media(path: str) -> str:
    """A local file for anything the user typed.

    Direct media links are returned unchanged (ffmpeg streams them).  A
    YouTube, Spotify, Apple Music or SoundCloud page is downloaded once into
    the app's cache, because ffmpeg has no way to read a web page.
    """
    text = (path or "").strip()
    if not text:
        return ""
    if not text.startswith(("http://", "https://")):
        if os.path.isfile(text):
            return text
        if (os.path.sep in text or
                (os.path.altsep and os.path.altsep in text) or
                (len(text) > 1 and text[1] == ":") or
                os.path.splitext(text)[1].lower() in AUDIO_EXTS):
            return text
        return _resolve_page_stream(text, search=True)
    if not _looks_like_page(text):
        return text
    return _resolve_page_stream(text)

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


class RestartingSource(_AudioSourceBase):
    """Restart a streamed source if its demuxer ends despite loop options."""

    def __init__(self, base, factory) -> None:
        self.base = base
        self.factory = factory
        self._closed = False

    def read(self) -> bytes:
        if self._closed:
            return b""
        data = self.base.read()
        if data:
            return data
        try:
            self.base.cleanup()
            if self._closed:
                return b""
            self.base = self.factory()
            if self.base is None:
                self._closed = True
                return b""
            if self._closed:
                try:
                    self.base.cleanup()
                except Exception:
                    pass
                return b""
            data = self.base.read()
            if not data:
                self.base.cleanup()
                self._closed = True
            return data
        except Exception as exc:
            self._closed = True
            warn(f"could not restart looping audio stream: {exc}")
            return b""

    def is_opus(self) -> bool:
        return False

    def cleanup(self) -> None:
        self._closed = True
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
            kw = {"capture_output": True, "text": True, "timeout": 8}
            if os.name == "nt":
                kw["creationflags"] = getattr(subprocess, "CREATE_NO_WINDOW", 0)
            res = subprocess.run(
                [probe, "-v", "error", "-show_entries", "format=duration",
                 "-of", "default=nw=1:nk=1", path], **kw)
            duration = float((res.stdout or "").strip() or 0.0)
        except Exception:
            duration = 0.0
    _duration_cache[path] = duration
    return duration


def build_audio_source(path: str, volume: float = 1.0, boost: float = 1.0,
                       loop: bool = False, start: float = 0.0):
    """The single factory for outgoing audio: seek + loop + volume + boost."""
    if not HAVE_DISCORD or not path:
        return None
    # A direct media link works: ffmpeg reads http(s) itself, so a pasted
    # .mp3/.m4a URL plays exactly like a file on disk.  A YouTube/Spotify page
    # is downloaded first (see resolve_media), also exactly like a file.
    source_path = path
    path = resolve_media(path)
    if not path:
        return None
    is_link = path.startswith(("http://", "https://"))
    if not is_link and not os.path.isfile(path):
        return None

    base = None
    exe = find_ffmpeg()
    if exe:
        # ffmpeg does the seeking and looping for us, before the first frame.
        def make_ffmpeg_source():
            resolved_path = resolve_media(source_path) if is_link else path
            options = []
            if loop:
                options.append("-stream_loop -1")
            if resolved_path.lower().endswith(".ffconcat"):
                options.append("-safe 0")
            if start and start > 0.02:
                options.append(f"-ss {start:0.3f}")
            return discord.FFmpegPCMAudio(
                resolved_path, executable=exe,
                before_options=" ".join(options) if options else None)

        try:
            base = make_ffmpeg_source()
        except Exception as exc:
            warn(f"ffmpeg source failed: {exc}")
            base = None

    if base is None and not is_link:
        # No ffmpeg (or it refused the file): the plain WAV reader is the last
        # resort, and it can seek and loop by itself.  A link cannot use it.
        try:
            base = WavFileSource(path, loop=loop, start=start)
        except Exception:
            base = None

    if base is None:
        return None

    if loop and is_link:
        base = RestartingSource(base, make_ffmpeg_source)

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
            elif self.duration > 0:
                pos = min(pos, self.duration)
            return max(0.0, pos)

    def load(self, path: str, volume: float, boost: float, loop: bool,
             start: float = 0.0) -> None:
        # Probe first: it takes a moment, and the clock must only start once
        # the fields below are set, otherwise accounts would seek ahead.
        if path.startswith(("http://", "https://")):
            duration = _media_durations.get(path, 0.0)
        elif os.path.isfile(path):
            duration = probe_duration(path)
        else:
            duration = 0.0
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
