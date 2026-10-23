# Contributing to Alvoxa

Thanks for taking a look. Alvoxa is a small project, so the process is short and
informal — there is no CLA to sign and no committee to convince. If something here is
unclear, open an issue and ask.

Alvoxa is at **v0.0.4**, so expect missing pieces and the occasional crash.
"Here's what broke and here's the log" is genuinely useful right now.

## Before you start

- Check the [open issues](https://github.com/Bxat01/Alvoxa/issues) so we don't end up
  with two people fixing the same thing.
- For anything bigger than a small fix, open an issue first and describe what you want to
  change. It is much easier to agree on a direction before the code exists.

## Setting up

```bat
git clone https://github.com/Bxat01/Alvoxa
cd Alvoxa
py -3.13 -m pip install -r requirements.txt
build.bat
desktop\bin\Release\Alvoxa.exe
```

The project has two parts: the Python engine in `engine/` and the WPF desktop
app in `desktop/`. `Alvoxa.bat` builds the desktop app when needed and starts
both parts together. For normal use, run `Alvoxa.bat`.

The first build downloads the pinned WebView2 SDK and Roslyn compiler from
NuGet. Their SHA-256 hashes are verified, and the packages are stored under
`%LOCALAPPDATA%\Alvoxa\build-deps` rather than in the repository.

### Handy switches

| Variable | Effect |
| --- | --- |
| `ALVOXA_NO_AUTOSTART=1` | Starts the engine without automatically connecting saved accounts. |

## What to work on

Good first contributions tend to be:

- A reproducible bug with a clear reproduction — a log line or the status text is gold.
- Voice join failures that report the wrong reason (or no reason).
- Crackling, dropouts or drift in the listen pipeline.
- Anything that makes the UI clearer.

## Code style

There is no formatter config to fight with; just match the file you are editing:

- Keep Discord/account and voice behavior in the Python engine; keep presentation
  behavior in the WPF desktop app. The engine and window communicate through the
  JSON-lines protocol documented in `docs/ENGINE.md`.
- Keep UI actions responsive. Network and audio work belongs on the engine's
  existing worker/event-loop paths, not in synchronous UI callbacks.
- Prefer the standard library and existing dependencies. Explain any new runtime
  dependency in the pull request.
- Prefer a clear variable over a clever one-liner. If a protocol detail is non-obvious
  (and with voice there always is one), leave a comment explaining *why*, not what.

## Please don't commit

- `accounts.json` — it contains real tokens. It is in `.gitignore`; leave it there.
- Tokens, session ids, webhook URLs or full guild/member dumps in test output or logs.
- `__pycache__`, `*.pyc`, `.venv/`, WAV captures, generated build output, or a
  bundled `ffmpeg.exe`.
- Downloaded package caches, compiler binaries, or release executables. The
  build scripts restore their pinned dependencies outside the repository;
  publish built executables as GitHub Release assets instead.

If you accidentally commit a token, treat it as compromised and reset the account's
token in Discord immediately — then read [SECURITY.md](SECURITY.md).

## Sending a pull request

1. Fork the repo and work on a branch.
2. Keep the change focused — one fix or feature per pull request.
3. Say what the change does and *why*, and mention how you tested it. "Ran it on Windows
   11 with three accounts, joined a channel, audio was clean" is a perfectly good test
   note.
4. If the change touches the voice pipeline, a short before/after description goes a long
   way.

Screenshots or a short screen recording are very welcome for UI changes.

## Reporting bugs

Please include:

- what you did, what you expected, what actually happened;
- the status text the app showed (especially for a failed voice join);
- your Windows version and Python version;
- whether the channel was using E2EE/DAVE.

**Do not paste your token**, and blank out any usernames or server names you'd rather
keep private.
