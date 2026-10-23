# Alvoxa packaging

Run `build.bat` from this folder (or double-click it) to create three releases:

- `dist\Alvoxa-Setup-Online-v0.0.4.exe` — the standard dark-mode installer.
  It includes a small Microsoft WebView2 bootstrapper and installs the shared
  runtime only if it is missing; internet access is needed in that case.
- `dist\Alvoxa-Setup-Offline-v0.0.4.exe` — the dark-mode installer with the
  fixed WebView2 runtime bundled next to the app. Installation works without an
  internet connection and does not install the browser runtime globally.
- `dist\Alvoxa-Portable-v0.0.4.exe` — one compressed, self-extracting portable
  file containing the app, engine, and fixed WebView2 runtime. Run it from a
  writable folder; it extracts to `Alvoxa-Portable` next to the launcher, or
  under `%LOCALAPPDATA%\Programs\Alvoxa\Portable` when that folder is read-only.
  It does not install Alvoxa or need internet to extract its components; Alvoxa
  still needs internet to connect to Discord and other online services.

All three releases target **64-bit Windows 10 (version 1903 or later) and
Windows 11**. Those Windows versions include .NET Framework 4.8 or later, which
the WPF application and portable launcher require. The portable file bundles
the fixed WebView2 runtime so CAPTCHA browser features do not depend on a
separately installed Edge WebView2 Runtime. Python is not required; the engine
is packaged as an executable. FFmpeg remains optional for audio-file playback.

The installers display the project license and security notice, install to
`%LOCALAPPDATA%\Programs\Alvoxa`, offer Start menu and desktop shortcut
options, and can launch the app when setup finishes. The app, portable launcher,
engine, and setup files carry product/file version and publisher metadata.
Microsoft WebView2 runtime notices are included with the bundled runtime.

The payload intentionally excludes `accounts.json` and all logs, caches, and
account data. Packaged builds keep account data in `%LOCALAPPDATA%\Alvoxa`.

To build, install Python 3.13 and Inno Setup 6.4 or later. The Windows .NET
Framework MSBuild is used for the desktop app and portable launcher. On first
build, `..\tools\restore-build-dependencies.ps1` downloads the pinned WebView2 SDK
and Roslyn compiler from NuGet, verifies their SHA-256 hashes, and caches them
under `%LOCALAPPDATA%\Alvoxa\build-deps`, outside the source tree. `build.bat`
also downloads the official WebView2 bootstrapper and fixed runtime from
Microsoft, then produces all three releases.
