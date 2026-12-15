# Alvoxa v0.0.5 Release Repair

This file records the inspected state, requested release changes, and the
remaining work. It is the handoff for the v0.0.5 release repair.

## Current inspected state

- Repository: `Bxat01/Alvoxa`
- Current branch: `main`
- Current commit: `9e377ed` (`docs: add release notes for 0.0.8 #Alvoxa`)
- The worktree already contains many modified and untracked files. Those
  changes must be preserved; no reset or checkout is allowed.
- The Python test baseline passed:
  - `python -m unittest discover -s tests -v`
  - 107 tests passed
- The code currently displays version `0.0.9` in several places, but the
  requested release version is `0.0.5`.

## Requested release result

The repository should be ready to publish as **v0.0.5**. The release package
must contain the source code and documentation, but must not contain:

- `.git`
- `accounts.json` or account tokens
- `engine.log` or other logs
- generated build output
- temporary editor/build files

The final deliverable should be a full source ZIP named
`Alvoxa-v0.0.5-source.zip`.

## Findings to fix

### Voice page

- The Voice page has no vertical scroll container.
- A smaller/non-fullscreen window can cut off the lower controls and playback
  section.
- The current responsive code hides the server and channel panels when the
  page becomes narrow, but it does not give the user a way to select them.
- The fix should keep the complete Voice page reachable with scrollbars and
  preserve server/channel/account selection.

### Settings

- The Settings window is currently `620 x 600`, with a minimum size of
  `560 x 520`, which is too small for the requested release.
- Settings should be larger and easier to use.
- Settings should contain a visible link/button for the GitHub repository:
  `https://github.com/Bxat01/Alvoxa`.

### Screen sharing

Screen sharing is not ready and must be removed from this release.

Known screen-share surfaces include:

- `engine/private_libs/screenshare.py`
- `engine/worker.py`
- `engine/controller.py`
- `engine/commands.py`
- `engine/accounts.py`
- `engine/deps.py`
- `desktop/Dialogs/ScreenShareWindow.xaml`
- `desktop/Dialogs/ScreenShareWindow.xaml.cs`
- `desktop/Views/VoiceView.xaml`
- `desktop/Views/VoiceView.xaml.cs`
- `desktop/Models/State.cs`
- `desktop/Models/Rows.cs`
- `tests/test_screen_share.py`
- `ScreenShares/`
- README, architecture, launcher, and dependency text mentioning screen
  sharing

The removal must be complete: no screen-share command, capability, state,
button, dialog, private module, test, folder, or documentation claim should
remain.

### Follow Me

Follow Me is not ready for this release.

- The page currently exposes working-looking controls.
- The release must clearly say it is in development and not working yet.
- The page controls should be disabled or hidden, and quick actions that
  invoke Follow Me should not remain active.
- README and changelog must not describe it as a working feature.

### Mini Discord replies

The current reply button only creates a quoted block of text:

- `MiniDiscordView.xaml.cs` -> `OnReplyMsg`
- It prefixes the original lines with `>` and does not send a real Discord
  message reference.

The requested behavior is a real reply to a specific message:

- Selecting Reply should remember the target message ID and author.
- A reply bar should show the target and allow cancellation.
- `chat.send` should accept `reply_to`.
- The engine should fetch the target message and call Discord's send API with
  the message reference.
- Sending a reply should clear the reply target only after the engine accepts
  the request.

### Version

All application/package-facing version strings must become `0.0.5`, including:

- `engine/config.py`
- `desktop/MainWindow.xaml`
- `desktop/Properties/AssemblyInfo.cs`
- `desktop/Services/AvatarImages.cs`
- `desktop/Views/CopyMeView.xaml.cs`
- `desktop/Views/DashboardView.xaml`
- `engine/guilds.py`
- installer project, portable launcher, build script, and version metadata
- README badges and release filenames
- SECURITY and CONTRIBUTING version text

The changelog section for the current release must also be changed to
`v0.0.5`.

### Changelog

The current changelog is too large and contains too much unfinished work.

The release changelog should:

- Be concise.
- Describe only features that are ready for v0.0.5.
- Mark Follow Me as in development/not working.
- Say screen sharing has been removed from this release.
- Avoid claims about features that have not been verified.
- Keep the beta warning clear.

### README and documentation

The README must:

- Show version `0.0.5`.
- Explain that the current engine is Python and may be slower than a future
  native implementation.
- Explain that a Rust rewrite is a future plan, not a current feature.
- Explain the application architecture:
  - C# WPF desktop
  - Python engine
  - newline-delimited JSON over stdin/stdout
- Explain voice listening and decryption at a high level without claiming
  that Alvoxa bypasses Discord protections.
- Clearly mark Follow Me as in development and not working.
- Clearly mark screen sharing as removed/not available.
- Describe Mini Discord as a limited Discord-style interface, not a full
  Discord client.
- Include a link to the GitHub repository.
- Include a privacy policy link.
- State that the project is for educational/research use only.
- Avoid AI-looking wording and avoid unsupported claims.

The project needs a root `PRIVACY.md` describing:

- What data stays on the machine
- Account token handling
- Logs and cache
- Discord/network traffic
- Third-party media resolution
- No server-side account database
- User responsibility and educational use

`docs/ARCHITECTURE.md` should be updated to match the final code and should
not mention screen sharing.

## Validation checklist

Before the final ZIP is created:

- Run `python -m unittest discover -s tests -v`.
- Run the desktop build with `build.bat`.
- Search the repository for `0.0.9`, screen-share identifiers, and stale
  claims.
- Verify no `accounts.json`, token, log, build output, or `.git` is in the ZIP.
- Verify the ZIP opens and contains the complete source tree.

## Completed work

- Created this handoff file.
- Established the baseline test result: 107 Python tests passed.
- Identified the requested version, UI, feature, documentation, privacy, and
  packaging changes.
