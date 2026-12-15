# Alvoxa

![Version](https://img.shields.io/badge/version-0.0.6-orange)
![Platform](https://img.shields.io/badge/platform-Windows-blue)
![Status](https://img.shields.io/badge/status-beta-yellow)

Multi-account Discord voice, audio, asset, and chat control for Windows — packaged in a dark-mode WPF desktop app backed by a local Python engine.

Repository: **https://github.com/Bxat01/Alvoxa**

> **Beta Notice (v0.0.6):** Alvoxa is in active beta. Some features are still in development or temporarily unavailable:
> - **Follow Me system:** Currently **not working** in v0.0.6 (under investigation; we are looking for a solution).
> - **Screen Share:** Removed from v0.0.6 while we rework the media pipeline.

---

## What Alvoxa Includes

- **Dashboard & Multi-Account Manager:** Run multiple accounts from one local process with live status, presence, and quick-access cards.
- **Voice & Blueprint Routing:** Join/leave voice channels across accounts, move accounts together, or design visual node-and-wire routes (`Stay`, `Move once`, `Cycle`, `Spam`, `Play & leave`) with logic boxes and a route terminal.
- **Music & Per-Account Playback:** Play local audio files (`MP3`, `WAV`, `OGG`, `FLAC`, `MP4`) or media links (`yt-dlp`) per account with independent volume, boost, and loop controls.
- **Live Listen:** Hear what a voice channel is saying in real time through Windows `waveOut`, with per-user local mute, gain control, and WAV recording.
- **Mini Discord:** A lightweight Discord-like client built right inside Alvoxa — browse servers, categories, and channels, read grouped messages, mention users (`@`), **reply to specific messages**, react with custom emojis, and upload files without opening Discord itself.
- **Copy Me & Paste Me:** Preview and download server emojis/stickers (including animated GIFs) with customizable folder layouts, or upload/clone assets across servers.
- **Friends & Direct Messages:** Manage friend lists, incoming/outgoing requests, bulk Add Me, and DMs.

---

## Install & Run

1. Download the release from [Releases](https://github.com/Bxat01/Alvoxa/releases):
   - `Alvoxa-Setup-Online-v0.0.6.exe` — standard installer.
   - `Alvoxa-Setup-Offline-v0.0.6.exe` — offline installer.
   - `Alvoxa-Portable-v0.0.6.exe` — self-extracting portable build.
2. Or run from source on Windows:
   - Run `Alvoxa.bat` (installs Python dependencies and launches the desktop app).

---

## How the Voice & Listen System Works (Encryption & Math)

Discord voice uses **two** layers of encryption over UDP/RTP packets:

### 1. Transport Encryption (Discord Voice Gateway ↔ Client)
Every RTP packet has an unencrypted header (`12 + 4 * CSRC_count` bytes, plus an optional RFC 8285 `0xBEDE` extension preamble) followed by the encrypted payload and a trailing nonce/counter:
- **`aead_xchacha20_poly1305_rtpsize`** (modern default): 24-byte nonce (`4-byte big-endian sequence` padded with zeros) + Poly1305 AEAD tag, with the RTP header + extension preamble authenticated as **Additional Authenticated Data (AAD)**.
- **`aead_aes256_gcm_rtpsize`**: 12-byte nonce (`4-byte counter` + zero padding) + AES-256-GCM tag with the same AAD split.
- **Legacy `xsalsa20_poly1305*` modes**: 24-byte nonce derived from the RTP header, suffix, or 4-byte lite counter.

### 2. DAVE (Discord Audio & Video End-to-End Encryption)
On DAVE-enabled channels, the decrypted transport payload is still E2EE-encrypted per sender using `davey.DaveSession`:
- Each speaker's SSRC maps to their Discord `user_id` via Voice WebSocket `SPEAKING` (op 5) events (or rate-limited `int` peer probing when joining mid-conversation).
- Decrypted Opus frames (`48 kHz`, stereo, `20 ms` = `960` samples/frame) are decoded via `libopus`.

### 3. Jitter Buffer & Mixing Math
Incoming frames are anchored to each speaker's RTP timestamp rather than wall-clock arrival time:
- Frame slot index:
  $$\text{slot} = \left\lfloor \frac{\text{rtp\_ts} - \text{base\_ts}}{960} \right\rfloor$$
- A `40 ms` (2-slot) jitter buffer absorbs network variance; late frames are dropped rather than replayed.
- Active speakers' `int16` PCM streams are summed per sample and clamped to `[-32768, 32767]`, then fed to `winmm` (`waveOutWrite`) in `3840`-byte frames.

---

## Project Architecture

```text
Alvoxa/
├── desktop/                  # C# WPF Desktop UI (.NET Framework 4.8)
│   ├── Controls/             # AccountPicker, ComposerBox, EmojiPicker, AvatarImage
│   ├── Dialogs/              # SettingsWindow, CaptchaWindow, AssetClone/Layout dialogs
│   ├── Models/               # State, Rows, RouteBlueprint, EmojiLibrary
│   ├── Services/             # EngineClient (named-pipe JSON), AssetThumbs, NetCache
│   ├── Theme/                # Dark/Light XAML styles & resources
│   └── Views/                # Voice, Listen, Routing, MiniDiscord, CopyMe, PasteMe, Friends, DMs, Music
├── engine/                   # Python Discord Engine (discord.py-self + davey + PyNaCl + opus)
│   ├── chat.py               # Mini Discord channel reader, replies, uploads, reactions
│   ├── controller.py         # Multi-account coordinator & command dispatcher
│   ├── voice_listen.py       # RTP transport decryption, DAVE E2EE, Opus decode, waveOut mixer
│   ├── listener.py           # Voice listener attachment & WAV recorder
│   ├── audio.py              # FFmpeg / yt-dlp audio pipeline & per-account playback
│   ├── guilds.py             # Server emojis/stickers fetch, download & upload
│   ├── social.py / direct.py # Friends & DM managers
│   └── follow_me.py          # Follow Me (in development / not working in v0.0.6)
├── installer/                # Inno Setup & portable launcher build scripts
├── docs/                     # Architecture & usage guides
└── tests/                    # Python engine test suite
```

---

## Why v0.0.6 Has Rough Edges (And What's Next: Rust Rewrite)

Let's be honest about the current state of **v0.0.6**:

- **Started for fun, grew fast:** Alvoxa started as a quick side project just to mess around and experiment, and it grew way beyond what was originally planned. Because of that, there are still bugs, rough edges, and incomplete features (like **Follow Me**).
- **Python isn't my favorite language:** The current engine in `v0.0.6` is written in **Python**. Because of Python's GIL, packaging friction, and per-packet overhead in real-time voice decryption/mixing across many accounts, heavy multi-account workloads can feel sluggish compared to native code.
- **Rebuilding in Rust (Maintenance Pause on Python):** I am moving on to **rebuild the engine and core architecture in Rust** for real performance, reliability, and cleaner concurrency. Because of that, **this Python-based v0.0.6 release will likely not receive further updates** (or very minimal ones) while the Rust version is being built. Once ready, the goal is to maintain the Rust version going forward (and optionally keep Python as legacy).

---

## Privacy Policy & Legal Disclaimer

- **Educational Purposes Only:** Alvoxa is provided strictly for educational and research purposes. Automating or using self-bot / user-token clients may violate Discord's Terms of Service. **If your account gets rate-limited, restricted, or banned, you are solely responsible.**
- **Local-First Privacy:** Alvoxa runs 100% locally on your Windows machine. Your tokens, accounts, settings, and downloaded assets stay on your disk (`%APPDATA%\Alvoxa` and `%LOCALAPPDATA%\Alvoxa`) and are never sent to any third-party analytics or external Alvoxa servers.
- **No Warranty:** Provided "as is", without warranty of any kind.
