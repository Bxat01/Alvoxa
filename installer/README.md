# Alvoxa packaging

Run `build.bat` from this folder (or double-click it) to create three releases:

- `dist\Alvoxa-Setup-Online-v0.0.6.exe` — the standard dark-mode installer.
  It includes a small Microsoft WebView2 bootstrapper and installs the shared
  runtime only if it is missing; internet access is needed in that case.
- `dist\Alvoxa-Setup-Offline-v0.0.6.exe` — the dark-mode installer for machines
  without internet. It relies on the WebView2 runtime that Windows already ships
  with and makes no network calls of its own.
- `dist\Alvoxa-Portable-v0.0.6.exe` — one compressed, self-extracting portable
  file containing the app and the bundled engine. Run it from anywhere: it never
  writes next to itself and unpacks to `%LOCALAPPDATA%\Alvoxa\runtime`, reusing
  that copy until the payload changes. Alvoxa still needs internet to connect to
  Discord and other online services.

All three releases target **64-bit Windows 10 (version 1903 or later) and
Windows 11**. Those Windows versions include .NET Framework 4.8 or later, which
the WPF application and portable launcher require, and the WebView2 runtime used
for CAPTCHA windows. Python is not required; the engine is packaged as an
executable. FFmpeg remains optional for audio-file playback.

The installers display the project license and security notice, install to
`%LOCALAPPDATA%\Programs\Alvoxa`, offer Start menu and desktop shortcut
options, and can launch the app when setup finishes. The app, portable launcher,
engine, and setup files carry product/file version and publisher metadata.

The payload intentionally excludes `accounts.json` and all logs, caches, and
account data. Packaged builds keep account data in `%LOCALAPPDATA%\Alvoxa`,
encrypted with Windows DPAPI.

To build, install Python 3.13 and Inno Setup 6.4 or later. The Windows .NET
Framework MSBuild is used for the desktop app and portable launcher. On first
build, `..\tools\restore-build-dependencies.ps1` downloads the pinned WebView2 SDK
and Roslyn compiler from NuGet, verifies their SHA-256 hashes, and caches them
under `%LOCALAPPDATA%\Alvoxa\build-deps`, outside the source tree. `build.bat`
also downloads the official WebView2 bootstrapper, then produces all three
releases.
