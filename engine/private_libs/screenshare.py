"""Create screen-share media sources without capturing the desktop.

Three sources are offered: a video file (with its sound), a still image, or a
generated black screen.  Nothing here ever touches the user's real desktop.
"""

from __future__ import annotations

import os
import re
import subprocess

from .. import config, deps
from ..audio import find_ffmpeg
from ..errors import EngineError


VIDEO_EXTENSIONS = {".mp4", ".m4v", ".mov", ".mkv", ".webm", ".avi"}
IMAGE_EXTENSIONS = {".png", ".jpg", ".jpeg", ".bmp", ".webp"}
WIDTH = 1280
HEIGHT = 720
FPS = 30
BITRATE = 4_000_000
AUDIO_BITRATE_KBPS = 128

_NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)
_AUDIO_STREAM = re.compile(r"Stream #\d+:\d+.*?: Audio:")


def media_folder() -> str:
    folder = os.path.join(config.DATA_DIR, "ScreenShares")
    os.makedirs(folder, exist_ok=True)
    return folder


def _video_filters() -> tuple:
    """Normalise every source to a steady 1280x720 @ 30 fps frame.

    * ``scale`` + ``pad`` keep the original aspect ratio (black bars) instead
      of stretching a 4:3 or vertical clip to 16:9.
    * ``fps`` makes a 24 / 25 / 60 fps file emit exactly 30 frames a second.
      Without it the player consumes frames at 30/s no matter what the file
      is, so a 60 fps clip ran in slow motion and drifted away from its sound.

    No braces here: the library runs ``str.format`` over each fragment.
    """
    return (
        f"scale={WIDTH}:{HEIGHT}:force_original_aspect_ratio=decrease:"
        "force_divisible_by=2:flags=bilinear",
        f"pad={WIDTH}:{HEIGHT}:(ow-iw)/2:(oh-ih)/2:color=black",
        f"fps={FPS}",
        f"setpts=N/({FPS}*TB)",
        "format=yuv420p",
    )


def _ffmpeg_log():
    """Keep ffmpeg's own error text: ScreenShares\\ffmpeg-share.log.

    Without this the reason a share dies is thrown away.
    """
    try:
        return open(os.path.join(media_folder(), "ffmpeg-share.log"), "wb")
    except OSError:
        return None


def _transcoder():
    if deps.VideoTranscoderConfig is None:
        return None
    return deps.VideoTranscoderConfig(video_filters=_video_filters())


def has_audio_stream(ffmpeg: str, path: str) -> bool:
    """True when the file carries a sound track.

    A clip with no audio would otherwise start an audio ffmpeg that dies
    straight away.  If probing itself fails we assume there is sound.
    """
    try:
        probe = subprocess.run(
            [ffmpeg, "-hide_banner", "-i", path],
            stdout=subprocess.DEVNULL,
            stderr=subprocess.PIPE,
            timeout=15,
            check=False,
            creationflags=_NO_WINDOW,
        )
    except (OSError, subprocess.SubprocessError):
        return True
    text = (probe.stderr or b"").decode("utf-8", "replace")
    return bool(_AUDIO_STREAM.search(text))


def create_source(mode: str, media_path: str = "", loop: bool = False):
    """Blocking: call from a thread (the worker uses ``asyncio.to_thread``)."""
    mode = (mode or "").strip().lower()
    if mode not in ("video", "image", "black"):
        raise EngineError("Choose a video, an image, or a black screen.",
                          "bad_screen_share_mode")
    if deps.NativeVoiceClient is None or deps.FFmpegVideoSource is None:
        detail = deps.SCREEN_SHARE_ERR or "native voice support is unavailable"
        raise EngineError("Screen sharing is unavailable: " + detail,
                          "screen_share_unavailable")

    ffmpeg = find_ffmpeg()
    if not ffmpeg:
        raise EngineError("FFmpeg is required for screen sharing.",
                          "ffmpeg_missing")

    input_args = ["-f", "lavfi", "-i",
                  f"color=c=black:s={WIDTH}x{HEIGHT}:r={FPS}"]
    before_options = None
    source_path = "black"
    if mode in ("video", "image"):
        path = os.path.abspath(os.path.expanduser(media_path or ""))
        extension = os.path.splitext(path)[1].lower()
        allowed = VIDEO_EXTENSIONS if mode == "video" else IMAGE_EXTENSIONS
        if extension not in allowed:
            kind = "video" if mode == "video" else "image"
            raise EngineError(f"Choose a supported {kind} file.",
                              "bad_screen_share_file")
        if not os.path.isfile(path):
            raise EngineError("The selected media file does not exist.",
                              "screen_share_file_missing")
        source_path = path
        input_args = ["-i", path]
        if mode == "image":
            input_args = ["-loop", "1", "-framerate", str(FPS),
                          "-i", path]
        elif loop:
            before_options = "-stream_loop -1"
    elif loop:
        before_options = "-stream_loop -1"

    # File and generated sources must be paced in real time.  Without -re,
    # FFmpeg can emit frames as fast as possible and the native player can
    # exhaust/stop the source before the stream is established.
    if mode == "black":
        before_options = "-re -fflags +genpts"
    elif before_options == "-stream_loop -1":
        before_options = "-re -fflags +genpts -stream_loop -1"
    else:
        before_options = "-re -fflags +genpts"

    transcoder = _transcoder()
    ffmpeg_log = _ffmpeg_log()
    try:
        # A video file with a sound track: stream picture AND sound together.
        if (mode == "video" and deps.FFmpegMediaSource is not None
                and has_audio_stream(ffmpeg, source_path)):
            source = deps.FFmpegMediaSource.from_file(
                source_path,
                "H264",
                width=WIDTH,
                height=HEIGHT,
                fps=FPS,
                bitrate=BITRATE,
                executable=ffmpeg,
                audio=True,
                audio_bitrate=AUDIO_BITRATE_KBPS,
                audio_before_options=before_options,
                video_before_options=before_options,
                video_input_args=input_args,
                video_transcoder=transcoder,
                video_stderr=ffmpeg_log,
                audio_stderr=ffmpeg_log,
            )
        else:
            # Images, the black screen, and silent clips: picture only.
            source = deps.FFmpegVideoSource.from_file(
                source_path,
                "H264",
                width=WIDTH,
                height=HEIGHT,
                fps=FPS,
                bitrate=BITRATE,
                executable=ffmpeg,
                before_options=before_options,
                input_args=input_args,
                transcoder=transcoder,
                stderr=ffmpeg_log,
            )
        return source
    except Exception as exc:
        raise EngineError("Could not start the screen-share media source: "
                          + str(exc), "screen_share_source_failed") from exc
    finally:
        if ffmpeg_log is not None:
            ffmpeg_log.close()