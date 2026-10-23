<div align="center">

<img src="desktop/Assets/mark-gold.png" width="112" alt="Alvoxa logo">

# Alvoxa

**One window for a pile of Discord accounts â€” join channels, play audio, and actually hear the room.**

![Version](https://img.shields.io/badge/version-0.0.4-orange)
![Python](https://img.shields.io/badge/python-3.11%2B-3776AB?logo=python&logoColor=white)
![Platform](https://img.shields.io/badge/platform-Windows-0078D4?logo=windows&logoColor=white)
![License](https://img.shields.io/badge/license-MIT-3ba55c)
![Dependencies](https://img.shields.io/badge/dependencies-1-brightgreen)

</div>

---

> ### âš ï¸ Beta, and use at your own risk
>
> This is **v0.0.4**. It works, but it is early and things break.
>
> Automating a **user** account breaks Discord's Terms of Service. Your account
> can get rate-limited, suspended or banned, and the ban can land by account,
> by IP/network or by device â€” so **other accounts on the same connection,
> including your main one, can be affected even if you never used this tool on
> them**. I have no control over that and take no responsibility for it. Don't
> run this on an account you care about.
>
> Full text: [SECURITY.md â†’ Disclaimer and terms of use](SECURITY.md#disclaimer-and-terms-of-use).

## What is this?

Alvoxa is a Windows desktop app that keeps several Discord accounts signed in
at the same time and drives their voice connections from one screen. Send every
account to the same channel, split them across servers, mute or deafen them one
by one, play an audio file into a channel, and â€” the part that took me the
longest â€” **listen to what's actually happening in the channel** through your
own speakers.

It's one program in two halves â€” a Python engine that does the talking and a
small WPF window that does the drawing. `Alvoxa.bat` builds the window on first
run and starts both together. The first build downloads and verifies its pinned
Windows build dependencies. The only Python runtime dependency is
`discord.py-self` with the voice extra.

## Why I built it

I run a few accounts for testing voice bots, and Discord's own client is not
great at holding a session together once you're the one driving it. Joining a
voice channel kept timing out, it gave up without telling me why, and there was
no way to check whether the join had actually worked. So this started as "one
window where I can see all of them" and grew a real voice receive pipeline
along the way.

The receive side is the interesting part. discord.py-self hands you the voice
socket and the `SPEAKING` event, which is enough for both the packets and the
`ssrc â†’ user_id` map. After that it's decrypt (DAVE/E2EE when the channel uses
it) â†’ Opus decode â†’ mix â†’ play. Playback goes through `winmm` via `ctypes`, so
nothing extra gets installed.

## Screenshots

**Dashboard** â€” account state, quick actions, and the link back to this repo.

<img src="docs/Dashboard.png" width="920" alt="Alvoxa dashboard">

**Accounts** â€” add, edit and bulk-import your tokens.

<img src="docs/Account.png" width="920" alt="Alvoxa accounts tab">

**Join Server** â€” accept an invite with every selected account at once.

<img src="docs/Join Server.png" width="920" alt="Alvoxa join server tab">

**Voice** â€” search a server or channel by name and send accounts there, play an
audio file, and open the Live Listen window.

<img src="docs/Voice.png" width="920" alt="Alvoxa voice tab">

**Live Listen (Discord-style tiles, green ring while talking, mute per user)** â€” who is in the channel, per-speaker volume, and the
mute / record / test-tone buttons.

<img src="docs/Live Listen.png" width="920" alt="Alvoxa live listen window">

**Routing** â€” fan the accounts out over different servers and channels.

<img src="docs/Routing.png" width="920" alt="Alvoxa routing window">

## Features

- As many accounts as you like, each with its own state, name and avatar.
- Voice joins that don't hang: moving an account to another channel reuses the
  existing connection instead of disconnecting and reconnecting.
- When a join fails you get a reason instead of a spinner: channel full
  (`99 user limit`), missing `CONNECT` permission, locked channel, or the raw
  Discord error.
- Live listen: every speaker in the channel that account is sitting in, mixed
  into your speakers.
- Per-speaker volume sliders and a mute-for-me toggle.
- Record what you hear â€” the âº button dumps the last 10 seconds to a WAV file.
- A speaker test tone, so you can tell "no audio" apart from "wrong output
  device".
- Play an audio file into a channel, with optional looping and its own
  volume/boost controls.
- A routing window for fanning accounts out across servers and channels.
- Mini Discord: read a channel and write in it, with Discord's own padlock on
  the channels that are not for everyone, and an eye button that hides or
  reveals the hidden ones. A channel you cannot write in is still listed, marked
  **read only**.
- A writing box shaped like Discord's: the emoji chooser and the upload button
  sit inside it, a custom emoji appears as its real picture as you pick it, and
  an upload is measured against the **server's own limit** before it is sent. A
  message Discord refuses says why, under the box.
- Emoji in colour, custom ones included: the same Twemoji pictures Discord uses
  are fetched once and drawn inline, and `<:name:id>` markup is drawn as the
  real picture. Reactions that are already on a message can be reused with one
  click â€” which is the only way to send a custom one.
- Pictures on a message are drawn inline and cached on disk; video and audio
  open in the system player. A small avatar strip at the bottom of Mini Discord
  always shows which account you are reading as.
- Voice, laid out as the question: server, then channel, both searchable, then
  **who is already in the channel** (seen before joining, as the small avatars
  Discord draws under a channel - click one to pick it), then the accounts -
  each with a green or amber box saying whether it is in the picked server.
- Voice bulk actions: **Send all here** (every account that is in the picked
  server), **Move playing here** (gather everyone who is playing into the picked
  channel - a move keeps the sound going), **All leave**, **Mute all**,
  **Deafen all**.
- Reactions: paste a message link and the message is drawn the way Discord draws
  it, with its own reactions as pills - click one and every ticked account sends
  exactly that, custom emoji included.
- Routing tells you whether the accounts can reach the destination: the server
  list says how many of the ticked accounts are in each server, and a move for an
  account that is not in the server is skipped with a reason instead of failing.
- Auto-un-deafen: Discord doesn't send audio to a deafened member, so the app
  quietly undoes it while the listener is on.
- A stall watchdog: if packets stop arriving on a channel that's clearly alive,
  the listener gets re-attached on its own.

## What it is

Two halves of one program:

| Half | Where | What it is |
| --- | --- | --- |
| **Engine** | `engine/` | Python. Accounts, voice, listening, routing. No UI. |
| **Window** | `desktop/` | C# WPF. Every button and every pixel. |

The window starts the engine itself and talks to it over a pipe, so you never
start them one at a time. Double-click `Alvoxa.bat` and both come up together.

## Requirements

- 64-bit Windows 10 version 1903 or later, or Windows 11
- Python 3.11+ (developed on 3.13)
- `discord.py-self[voice]` - the launcher installs it for you if it is missing
- .NET Framework 4.8 or later - included with the supported Windows versions
- Internet access on the first build so the pinned WebView2 SDK and Roslyn
  compiler can be downloaded and hash-verified into `%LOCALAPPDATA%\Alvoxa`.
- FFmpeg, only for the "play a file" feature. It is found on `PATH`, in
  `%LOCALAPPDATA%\Microsoft\WinGet\Links\ffmpeg.exe`, or as `ffmpeg.exe` in the
  project folder.
- No Visual Studio or .NET SDK is required: `build.bat` uses the MSBuild tools
  included with Windows and downloads pinned build dependencies outside the
  repository.

## Packaged builds

Run `installer\build.bat` to create three distributable files in
`installer\dist`:

- `Alvoxa-Setup-Online-v0.0.4.exe` is the standard installer. It installs the
  shared WebView2 runtime from Microsoft's online bootstrapper when needed.
- `Alvoxa-Setup-Offline-v0.0.4.exe` is the complete installer. The WebView2
  runtime is bundled app-locally, so setup itself works without internet.
- `Alvoxa-Portable-v0.0.4.exe` is one compressed, self-extracting file with the
  app, engine, and fixed WebView2 runtime. It does not install Alvoxa or need
  internet to extract; Alvoxa still needs internet to connect to Discord.

The portable launcher extracts next to itself when possible, or under
`%LOCALAPPDATA%\Programs\Alvoxa\Portable` when its folder is read-only. These
releases target 64-bit Windows 10 version 1903 or later and Windows 11. The
app still requires the .NET Framework 4.8 or later provided by those Windows
versions. FFmpeg remains optional and is needed only to play audio files.
Account tokens and logs are stored under `%LOCALAPPDATA%\Alvoxa` and are not
included in any release. Inno Setup 6.4+ is required only on the build machine.

## Quick start

```bat
git clone https://github.com/Bxat01/Alvoxa
cd Alvoxa
Alvoxa.bat
```

`Alvoxa.bat` finds Python, installs the engine's one library if it is missing,
builds the window if it has not been built yet, and starts it. By hand it is:

```bat
py -3.13 -m pip install -r requirements.txt
build.bat
desktop\bin\Release\Alvoxa.exe
```

Then go to the **Accounts** page and add a token - name, token, done. Tokens are
written to `accounts.json` in the project folder. That file is git-ignored, and
it should stay that way.

The WebView2 SDK and Roslyn compiler are declared with pinned versions and
SHA-256 hashes in `tools\restore-build-dependencies.ps1`. The script stores
them under `%LOCALAPPDATA%\Alvoxa\build-deps`; no third-party DLLs or compiler
binaries need to be committed to the repository.

## Using it

| Page | What it does |
| --- | --- |
| **Dashboard** | Six numbers - accounts, online, in voice, playing, servers, listening - and one line for the engine. |
| **Accounts** | Add, edit, remove, connect, or bulk-import tokens (paste a whole dump, or `name:token` lines). |
| **Join Server** | Join a server from an invite for all selected accounts at once - each account gets its own result, or the reason it could not. |
| **Servers** | The servers and channels each account is sitting in, with the server's icon. |
| **Voice** | Pick a server, pick a voice channel (both searchable), see who is already inside as small avatars, then send the ticked accounts in â€” or use the bulk buttons: Send all here, Move playing here, All leave, Mute all, Deafen all. |
| **Live Listen** | Who is in the channel, per-speaker volume, the mute / record / test-tone buttons. |
| **Reactions** | Tick the accounts, pick a server and a channel (the server list says how many of them are in it), and react from the reactions already on a message - or paste a message link and the message is drawn with its reactions, ready to reuse. |
| **Mini Discord** | Read a channel and write in it, with the emoji chooser and upload button inside the writing box, locks on private channels, and a button that shows or hides the hidden ones. |
| **Routing** | Fan the accounts out over different servers and channels; the server list says which ones the ticked accounts are actually in. |

Live Listen has its own window â€” the sidebar lists every account that's in a
voice channel, pick one and hit **Start listening**, and everyone in that
channel comes out of your speakers. **Test my speakers** plays a tone and
**Save 10s** writes a WAV.

Two more windows open from inside the app:

- **Settings** â€” theme, where `accounts.json` lives, and shortcuts to the
  folders Alvoxa writes to.
- **Captcha** â€” only when Discord asks for one. It is shown in the app and the
  answer goes straight back to the engine.

The sidebar also folds down to a strip of icons, from the button at the left of
the title bar, so the window fits a narrow screen. The choice is remembered.

## How listening works

```
voice UDP socket â”€â”€â–º add_socket_listener
        â”‚
        â”œâ”€ parse RTP header (plus the encrypted header extension)
        â”œâ”€ decrypt payload      â”€â”€ davey (DAVE / E2EE) when the channel uses it
        â”œâ”€ Opus decode          â”€â”€ discord.opus (libopus that ships with discord.py-self)
        â”œâ”€ mix into a small jitter buffer keyed on the RTP timestamp
        â”‚                          (~4 frames, so late packets still land in order)
        â””â”€ winmm waveOut        â”€â”€ ctypes, nothing extra to install
```

A few things I ran into, in case you want to poke at it:

- The `SPEAKING` event on the voice websocket is the only source for the
  `ssrc â†’ user_id` map, so the websocket hook has to be in place before packets
  start arriving.
- Discord's E2EE header extension sits in front of the DAVE frame, and the
  length isn't signalled directly. The code tries the plausible split points and
  keeps whichever one decrypts (a wrong guess just fails the auth tag).
- Playback is scheduled by RTP timestamp, not by arrival time. That's what keeps
  it from crackling.

`engine/voice_listen.py` is self-contained: it takes any discord.py-self
`VoiceClient` and gives you decoded PCM. The UI never touches it directly - the
live-listen commands on the protocol drive it from `engine/listener.py`.

## When a join fails

The account row says what happened instead of spinning forever:

| What you see | Meaning |
| --- | --- |
| `channel is full` | The channel hit its user limit. |
| `no permission` | The account is missing `CONNECT` on that channel. |
| `channel is private/locked` | The channel is hidden or denied for that account. |
| `joining voiceâ€¦` / `moving voiceâ€¦` | Handshake in progress. The app retries with a longer window before it gives up. |
| a raw Discord error | Passed through as-is so you can search for it. |

## Troubleshooting

**I hear nothing.**
Check the account isn't deafened (the app un-deafens it while listening), check
your Windows output device, and press **Test my speakers**. Silent tone means the
problem is your output device, not Discord.

**The audio crackles.**
You're probably clipping. Pull **Listen volume** / **Boost** back towards 100% â€”
both sliders go higher than that on purpose and will distort.

**The first join into a server is slow.**
The voice handshake involves a UDP discovery round trip and sometimes an extra
retry. The app waits and retries instead of giving up. After the first join,
switching channels is basically instant.

**"play a file" does nothing.**
FFmpeg isn't on `PATH`. Install it (`winget install Gyan.FFmpeg`) or drop
`ffmpeg.exe` in the project folder.

## Project layout

```
Alvoxa/
â”œâ”€ engine/                     # the Python half - accounts, voice, listening, routing
â”‚  â”œâ”€ __main__.py              # entry point: python -m engine
â”‚  â”œâ”€ engine.py                # the facade the protocol talks to
â”‚  â”œâ”€ server.py                # request/response pump thread
â”‚  â”œâ”€ loop.py                  # the one background asyncio thread
â”‚  â”œâ”€ controller.py            # every command lands here
â”‚  â”œâ”€ accounts.py  audio.py  chat.py  guilds.py  invites.py
â”‚  â”œâ”€ listener.py  voice_listen.py  reactions.py  captcha.py
â”‚  â”œâ”€ scheduler.py  worker.py  deps.py  errors.py  log.py
â”‚  â””â”€ config.py  protocol.py
â”œâ”€ desktop/                    # the C# half - the window
â”‚  â”œâ”€ Alvoxa.Desktop.csproj
â”‚  â”œâ”€ App.xaml(.cs)  MainWindow.xaml(.cs)
â”‚  â”œâ”€ Views/                   # one file per page
â”‚  â”œâ”€ Controls/  Dialogs/  Models/  Services/  Theme/
â”‚  â””â”€ Assets/                  # the mark and the .ico
â”œâ”€ docs/                       # documentation, screenshots and the logo
â”œâ”€ logos/                      # source art for the mark
â”œâ”€ tools/                       # build-dependency restore script (source only)
â”œâ”€ Alvoxa.bat                  # double-click this - engine and window together
â”œâ”€ build.bat                   # build just the window
â”œâ”€ run.bat                     # forwards to Alvoxa.bat
â”œâ”€ CHANGELOG.md                # what changed since the first version
â”œâ”€ requirements.txt            # one line, on purpose
â””â”€ accounts.json               # your tokens (git-ignored, never commit this)
```

Two files beside this one are worth knowing about: [`CHANGELOG.md`](CHANGELOG.md)
lists everything that changed since the first version, and
[`docs/ENGINE.md`](docs/ENGINE.md) writes down the protocol the two halves
speak.

## Notes and warnings

- `accounts.json` holds **user tokens**. Treat it like a password file: keep it
  out of git, out of screenshots, out of bug reports.
- **The tokens never leave your machine.** There is no server, no account, no
  telemetry and no analytics here. The app talks to Discord and to nothing else,
  and `accounts.json` is a plain local file you can delete at any time.
- One session per token. If you're logged into the same account somewhere else,
  the older session gets dropped.
- Read the [disclaimer](SECURITY.md#disclaimer-and-terms-of-use) before you
  point this at an account you'd be sad to lose.

## Contributing

Bug reports, ideas and pull requests are all welcome â€” see
[CONTRIBUTING.md](CONTRIBUTING.md). If it's security-related,
[SECURITY.md](SECURITY.md) explains how to report it privately.

## License

[MIT](LICENSE).
