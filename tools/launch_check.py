"""Pre-flight checks for Alvoxa.bat.

The launcher needs four answers before it can start the window:

  CORE    is the engine's Discord library installed (and new enough)?
  VOICE   is the native screen-share extension there?
  YTDLP   is the optional link resolver there?
  BUILD   is the window older than the code in this folder?

Doing them in one short Python process keeps the launcher quick.  The old
batch version started Python four times and imported ``discord`` twice just
to find out that everything was already installed.

The script prints a single line such as::

    CORE=1 VOICE=1 YTDLP=1 BUILD=0

and always exits 0; the launcher reads the flags.  A missing or unreadable
file only ever makes a flag say 0, which is the safe direction (install or
build) rather than starting a half-ready app.
"""

from __future__ import annotations

import importlib.metadata as metadata
import importlib.util
import os


ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

# The window project and anything that changes how it is built.
SOURCE_SUFFIXES = {
    ".cs", ".xaml", ".csproj", ".config", ".resx", ".manifest",
    ".ico", ".png", ".bmp",
}
SKIP_DIRS = {"bin", "obj", ".git", ".vs", "packages", "node_modules"}
EXTRA_SOURCES = (
    "build.bat",
    os.path.join("tools", "restore-build-dependencies.ps1"),
)


def module_present(name: str) -> bool:
    """True when a module can be located, without importing it."""
    try:
        return importlib.util.find_spec(name) is not None
    except (ImportError, ValueError):
        return False


def _discord_version() -> tuple:
    try:
        text = metadata.version("discord.py-self")
    except metadata.PackageNotFoundError:
        return ()
    head = text.split("+", 1)[0].replace("-", ".")
    numbers = []
    for part in head.split("."):
        digits = "".join(ch for ch in part if ch.isdigit())
        if not digits:
            break
        numbers.append(int(digits))
        if len(numbers) == 2:
            break
    return tuple(numbers)


def core_ready() -> bool:
    if not (module_present("discord") and module_present("davey")):
        return False
    version = _discord_version()
    # An unrecognised version string is not a reason to reinstall: the
    # modules are there, which is what actually matters at launch.
    return not version or version >= (2, 2)


def voice_ready() -> bool:
    try:
        spec = importlib.util.find_spec("discord")
    except (ImportError, ValueError):
        return False
    if spec is None or not spec.origin:
        return False
    return os.path.isdir(
        os.path.join(os.path.dirname(spec.origin), "ext", "native_voice"))


def newest_source() -> float:
    newest = 0.0
    desktop = os.path.join(ROOT, "desktop")
    for base, dirs, files in os.walk(desktop):
        dirs[:] = [name for name in dirs if name.lower() not in SKIP_DIRS]
        for name in files:
            if os.path.splitext(name)[1].lower() not in SOURCE_SUFFIXES:
                continue
            try:
                newest = max(newest, os.path.getmtime(os.path.join(base, name)))
            except OSError:
                pass
    for extra in EXTRA_SOURCES:
        try:
            newest = max(newest, os.path.getmtime(os.path.join(ROOT, extra)))
        except OSError:
            pass
    return newest


def build_needed() -> bool:
    exe = os.path.join(ROOT, "desktop", "bin", "Release", "Alvoxa.exe")
    if not os.path.exists(exe):
        return True
    try:
        return newest_source() > os.path.getmtime(exe)
    except OSError:
        return True


def main() -> int:
    flags = (
        ("CORE", core_ready()),
        ("VOICE", voice_ready()),
        ("YTDLP", module_present("yt_dlp")),
        ("BUILD", build_needed()),
    )
    print(" ".join(f"{name}={1 if ready else 0}" for name, ready in flags))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
