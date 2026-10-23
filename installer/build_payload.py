from __future__ import annotations

import os
import shutil
import sys
import zipfile
from pathlib import Path


ROOT = Path(__file__).resolve().parent.parent
BUILD = Path(__file__).resolve().parent / "build"
DESKTOP = ROOT / "desktop" / "bin" / "Release"
ENGINE = BUILD / "engine" / "AlvoxaEngine.exe"
WEBVIEW_FIXED_VERSION = os.environ.get("WEBVIEW_FIXED_VERSION", "156.0.4314.42")
WEBVIEW_RUNTIME = (
    BUILD
    / "WebView2Runtime"
    / f"Microsoft.WebView2.FixedVersionRuntime.{WEBVIEW_FIXED_VERSION}.x64"
)
PAYLOAD = BUILD / "payload.zip"
ONLINE_STAGE = BUILD / "stage-online"
OFFLINE_STAGE = BUILD / "stage-offline"
SECURITY_TEXT = BUILD / "SECURITY.txt"
DIST = Path(__file__).resolve().parent / "dist"


def main() -> int:
    required = [
        DESKTOP / "Alvoxa.exe",
        DESKTOP / "Microsoft.Web.WebView2.Core.dll",
        DESKTOP / "Microsoft.Web.WebView2.Wpf.dll",
        DESKTOP / "WebView2Loader.dll",
        DESKTOP / "Assets" / "captcha.html",
        ROOT / "desktop" / "Assets" / "alvoxa.ico",
        ENGINE,
        WEBVIEW_RUNTIME / "msedgewebview2.exe",
        ROOT / "LICENSE",
        ROOT / "SECURITY.md",
    ]
    missing = [path for path in required if not path.is_file()]
    if missing:
        print("Missing package inputs:")
        for path in missing:
            print(f"  {path}")
        return 1

    BUILD.mkdir(parents=True, exist_ok=True)
    DIST.mkdir(parents=True, exist_ok=True)
    for stage in (ONLINE_STAGE, OFFLINE_STAGE):
        if stage.exists():
            shutil.rmtree(stage)
        stage.mkdir(parents=True)

    entries = [
        (DESKTOP / "Alvoxa.exe", "Alvoxa.exe"),
        (DESKTOP / "Microsoft.Web.WebView2.Core.dll",
         "Microsoft.Web.WebView2.Core.dll"),
        (DESKTOP / "Microsoft.Web.WebView2.Wpf.dll",
         "Microsoft.Web.WebView2.Wpf.dll"),
        (DESKTOP / "WebView2Loader.dll", "WebView2Loader.dll"),
        (DESKTOP / "Assets" / "captcha.html", "Assets/captcha.html"),
        (ROOT / "desktop" / "Assets" / "alvoxa.ico", "Assets/alvoxa.ico"),
        (ENGINE, "AlvoxaEngine.exe"),
        (ROOT / "LICENSE", "LICENSE"),
        (ROOT / "SECURITY.md", "SECURITY.md"),
    ]
    offline_entries = [
        (path, Path("WebView2Runtime") / path.relative_to(WEBVIEW_RUNTIME))
        for path in WEBVIEW_RUNTIME.rglob("*")
        if path.is_file()
    ]

    with zipfile.ZipFile(PAYLOAD, "w", compression=zipfile.ZIP_DEFLATED,
                         compresslevel=6) as archive:
        for source, name in entries:
            archive.write(source, name)
            for stage in (ONLINE_STAGE, OFFLINE_STAGE):
                staged_file = stage / name
                staged_file.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(source, staged_file)
        for source, name in offline_entries:
            archive.write(source, name.as_posix())
            staged_file = OFFLINE_STAGE / name
            staged_file.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(source, staged_file)

    shutil.copy2(ROOT / "SECURITY.md", SECURITY_TEXT)
    print(f"Created portable payload {PAYLOAD} ({PAYLOAD.stat().st_size:,} bytes)")
    print(f"Created online installer staging folder {ONLINE_STAGE}")
    print(f"Created offline installer staging folder {OFFLINE_STAGE}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
