# Architecture and implementation status

This note records the current, inspected application boundaries. It is not a
claim that every planned feature is implemented.

## Application shape

Alvoxa is a Windows desktop application with two processes:

- `desktop/` is a C# 7.3 WPF application targeting .NET Framework 4.8.
  `App.xaml` and `MainWindow.xaml` start the shell; pages are created lazily
  and receive the shared engine state.
- `engine/` is a Python package started with `python -m engine`. Its entry
  point is `engine/__main__.py`. `engine.Server` dispatches commands and
  publishes state; `engine.Engine` owns the facade, controller, chat,
  listening, and capability state.

The processes communicate over stdin/stdout using newline-delimited JSON.
`desktop/Services/EngineClient.cs` correlates command replies by request ID
and receives state events. The Python protocol reserves stdout for that
transport; logs go to stderr and the engine log.

## Runtime and dependencies

- Python runtime dependencies are declared in the root `requirements.txt`.
  The current manifest pins a `discord.py-self` development commit and also
  declares `imageio-ffmpeg` and `yt-dlp`.
- The desktop project references framework assemblies and a pinned WebView2
  SDK restored outside the repository by `tools/restore-build-dependencies.ps1`.
- Packaged builds use the installer scripts and bundle the engine and its
  runtime dependencies. The regular desktop build is `build.bat`.

The current engine's account and voice implementation uses
`discord.py-self`. That is not Discord's official bot API and user-account
automation is not an authorized integration path. New automation features
must not be built on this client; supported integrations should use an
officially installed bot and its granted permissions. CAPTCHA bypass,
unsolicited bulk messages, and invisible membership are out of scope.

## State and work ownership

- `engine/accounts.py` is the account data model and persistence boundary.
- `engine/controller.py` coordinates account workers and shared operations.
- `engine/worker.py` owns one account's connection and voice/media lifecycle.
- `engine/commands.py` is the command dispatch table; `engine/server.py`
  translates command results and errors to protocol messages.
- WPF views use `Ui.Run`/`EngineClient` instead of connecting to the engine
  independently. `EngineState` is the desktop-side snapshot model.
- The engine runs Discord-related async work on its shared asyncio loop.
  Expensive source preparation has thread-offload paths; operation-level
  cancellation and concurrency guarantees still need to be verified per
  feature.

## Existing implementation found during the audit

The repository already includes routing graph snapshots with bounded
undo/redo, map zoom and pan, wire drawing and bend points, route autosave,
search by voice-channel ID, a four-second reaction-message refresh, music
playback/history features, quick-action state rendering, and screen-share
restart/cleanup logic. Their presence does not establish that every edge case
in the master repair request is solved; each needs focused regression and,
where applicable, authorized integration testing.

## Validation entry points

- Focused Python tests: `python -m pytest tests\\<test-file>.py -q`
- Desktop build: `build.bat`
- Routing editor implementation: `desktop/Views/RoutingView*.cs` and
  `desktop/Views/RoutingView.xaml`
- Engine protocol and commands: `engine/protocol.py`, `engine/server.py`,
  and `engine/commands.py`

The current baseline build emits a warning because
`ChannelPicker.Focus` hides `UIElement.Focus()`. This audit did not change it.
