# Changelog

Everything that changed from the **first version** of Alvoxa to the one in this
repo today.

## v0.0.8

- Verify the engine handshake and its asset commands before connecting accounts,
  report the engine executable path, and fail clearly if a packaged install is
  missing its bundled engine. This prevents old or unrelated Python engines
  from silently handling production requests.
- Start the selected engine without an unnecessary 1.6-second startup delay.
- Keep animated GIF emoji previews playing in Copy Me.

## v0.0.7

- Copy Me asks how to arrange downloads, can remember that choice for one week,
  and lets the user clear it from Settings. Downloads now open the selected
  save folder and show progress for every file.
- Copy Me counts the whole selection (emojis and stickers, every server), has
  one button that clears every selection, and numbers duplicate file names
  instead of silently skipping one of them.
- Clone and Paste Me treat "that file is already in the server" as skipped
  rather than failed, and report Discord's own wording for real refusals and
  asset limits.
- **Captcha now follows a retry.** When Discord rejects an answer and asks
  again, the new challenge replaces the dead one instead of the window staying
  on something that can no longer be solved. reCAPTCHA and invisible challenges
  are handled too, and the page is rendered on the origin Discord's site keys
  expect.
- Emoji and sticker previews request smaller Discord CDN images when possible,
  keeping the full-size source URL for downloads. Animated emoji previews play
  their GIF frames, and downloads retain the original animated GIF file.
- Asset uploads recognize Administrator access and no longer block a real
  upload when the engine cannot read the member's permission data.
- In a channel the account cannot write to, the emoji chooser and upload button
  are hidden with the composer, and the box says why it is quiet.
- Dashboard quick access is grouped into Accounts & servers, Voice & chat, and
  Assets.
- Bump the packaged runtime version so installs cannot reuse the stale 0.0.6
  engine that lacks recent asset commands.

## v0.0.6

- **The production-only "accounts do not connect" bug is fixed.** The engine
  wrote its JSON to the window using the Windows ANSI code page. A single
  server name in Cyrillic or Arabic made that write fail, the entire state
  event was thrown away, and the window looked empty even though the account
  was online. The wire is now UTF-8 in both directions; a message that still
  cannot be encoded is escaped rather than lost.
- A failed write to the window is now written to `engine.log` instead of being
  swallowed, so a silent drop can be diagnosed next time.
- **Accounts look like people, not placeholders.** Once an account connects, the
  list shows its real Discord username and avatar. The name you typed stays as a
  second line, unless it was an automatic `Account 1` label.
- **Copy Me** (new page): pick accounts, tick one server or all of them, and save
  that server's custom emojis and stickers into
  `Pictures\Alvoxa\Copy Me\<server>\Emojis` and `...\Stickers`. Files already
  saved are skipped, so running it again is cheap.
- **Stickers in Mini Discord.** Messages that carry a sticker now draw it like
  any other picture instead of showing an empty message.
- **Emoji that failed once are tried again.** A custom emoji that could not be
  downloaded (usually because the network was not up yet) used to show
  `:name:` until the app restarted. It is retried after a few minutes.
- **Resizable Mini Discord channel list.** Drag the edge between the channel
  list and the messages; it remembers its width between 170 and 460 pixels.
- **Settings grew up.** A cache card shows how much emoji and sticker data is
  on disk, with buttons to open or clear it, and a shortcut card lists the new
  keys: `Ctrl+1…9` for the first nine pages, `Ctrl+0` for Copy Me, `Ctrl+,` for
  Settings, and `Esc` to close it.
- **The dashboard got quick access.** Join Server, Mini Discord, Voice and Copy
  Me are one click from the front page, and the long warning text wraps instead
  of running off the edge of the window.
- Account rows put the typed label on the status line, so a long Discord name
  can no longer run into the status pill in a narrow list.
- **Broken characters fixed.** The Mini Discord hints and the changelog
  contained double-encoded text (`â€¦`, `Â·`); they now read as `…` and `·`.
- Version strings, installer names and the portable runtime folder all move to
  `0.0.6`.

## v0.0.5

- Fix `"engine could not be started"`: the desktop app now launches the bundled
  `AlvoxaEngine.exe` first and only falls back to a system Python, so end users
  never have to install Python.
- Look for the engine next to the app, one folder up, and in the working
  directory, and pass `ALVOXA_APP_DIR` / `ALVOXA_DATA_DIR` to it.
- Store accounts in `%LOCALAPPDATA%\Alvoxa\accounts.json` and encrypt that file
  with Windows DPAPI. Tokens are no longer readable in plain text, and a file
  copied to another machine or user cannot be decrypted. Existing plain-text
  files are migrated automatically on first launch.
- Redact tokens from the engine's debug log.
- Stop bundling the WebView2 fixed runtime (853 MB). The app uses the WebView2
  runtime that Windows already ships with, and the online installer installs it
  when it is missing. Downloads drop from ~394 MB to under 23 MB for every
  build.
- Fix the portable launcher so it no longer re-extracts the whole payload on
  every start because of a missing `WebView2Runtime` folder.
- Show `v0.0.5` in the window header and the Dashboard exactly like the
  assembly, engine and installer versions.
- Build three Windows x64 releases: online setup, offline setup, and a
  single-file portable launcher.

## v0.0.4

- Set the current application, portable launcher, engine, and installer version
  to `0.0.4` (`0.0.4.0` for Windows file-version resources).
- Include complete product/file version information and Alvoxa branding on all
  distributable executables.
- Set the engine's reported version to `0.0.4` and provide three Windows x64
  releases: online setup, offline setup with an app-local WebView2 runtime, and
  a single-file portable launcher with the runtime bundled.
- Make the portable launcher extract beside itself when possible and use a
  per-user application-data folder when its launch folder is read-only.

## Previous packaging changes

- Use `Alvoxa` as the displayed company and copyright name.
- Add complete Windows version information and the Alvoxa icon to the packaged
  engine and installer, and update the bundled security notice version.
- Keep the standard Inno Setup dark-mode wizard and build both the portable
  single-file launcher and the setup executable from the dedicated `installer/`
  folder.

Before the Alvoxa name, the project was published as
[VoiceHive](https://github.com/Bxat01/VoiceHive). Its `v0.0.2-beta` was the
single-window Tkinter predecessor: it added modern Discord voice receive
cipher support, DAVE/E2EE handling, listener recovery, audio playback fixes,
and clearer invite-join errors. This release carries that work forward into the
separate Python engine and WPF desktop app described below.

The first version was a single Tkinter window: one `main.py` that held the UI,
the account sessions and the voice code in the same file, with `voice_listen.py`
and `mini_voice.py` beside it. It ran with `py -3.13 main.py`. It worked, but
every new thing made that one file braver, and a Tkinter window was never going
to look like something you would leave open all day.

The original desktop release was **v0.0.3-beta**. It splits the program into two halves that talk
to each other, and gives the window a real front end.

### Packaged builds

- Added a single-file portable launcher which extracts the desktop app and
  bundled Python engine to the current user's local application data.
- Added a conventional Inno Setup installer with the built-in dark wizard
  style, the existing security notice and GPL license, an installation-folder
  page, optional shortcuts, and an optional launch after setup.
- Packaged app data is kept outside the installation files; `accounts.json`,
  logs, caches, and account credentials are not bundled.

The two halves:

| Half | Where | What it is |
| --- | --- | --- |
| **Engine** | `engine/` | Python. Accounts, voice, listen, routing. No UI at all. |
| **Window** | `desktop/` | C# WPF on .NET Framework 4.8. Every button, every pixel. |

They are one program: `desktop\bin\Release\Alvoxa.exe` starts the engine itself
and speaks to it over a pipe. `Alvoxa.bat` is the file you double-click.

---

## This round — the feedback pass (still `v0.0.3-beta`)

A round of fixes and small features asked for after using the app, kept to the
same two halves: `engine/` talks to Discord, `desktop/` draws.

### Window

- **A maximised window no longer hides the bottom of the page.** Windows was
  letting the window grow to the size of the whole screen, so the last rows -
  the send button, the bulk buttons - disappeared under the taskbar. The window
  now clamps itself to the monitor's *work area*, so a maximised window fills
  everything except the taskbar, which is what every other program does.
- **The Settings button works again.** The settings and captcha dialogs asked for
  their icon at a path relative to their own folder; it is now the root path, so
  the window opens instead of falling over.

### Join Server

- **Joining now says what happened, per account.** Every account gets a line that
  goes from *joining…* to either **Joined** or the engine's own reason it could
  not (`already in it`, a captcha, a denied invite). A ticker keeps it moving and
  a reply that never comes is called out after 25 seconds as *no answer yet*
  instead of leaving the page silent.

### Servers

- **Server pictures and account avatars are drawn.** Each server tile shows the
  server's own icon, and the account at the top shows its avatar, instead of a
  letter in a circle.

### Mini Discord

- **The writing box is Discord's box.** The writing, the emoji chooser and the
  upload button live inside one rounded field.
- **Custom emoji are pictures in the box, not markup.** Picking a custom emoji
  puts its real picture into the writing box (the markup is kept behind it), so
  what is in the box is what the message will be.
- **An upload button inside the box.** A picture, a clip or any file is chosen
  with the ordinary Windows picker; the file is measured against the **server's
  own upload limit** before it is sent, so a too-large file is stopped here with
  the size instead of at Discord's end.
- **A refused message says why.** The reason is written under the box (and in the
  empty state of a quiet channel) instead of the send appearing to do nothing.

### Voice

- **Who is in a channel, Discord-style.** Each voice channel carries the small
  avatars of the people sitting in it, drawn underneath the name. Clicking one
  picks that channel and shows exactly who is inside, so the next click can send
  accounts in. The same avatars in Mini Discord's voice panel now jump to that
  channel on the Voice page when clicked.
- **Bulk buttons are back.** *Send all here* (every account that is in the picked
  server), *Move playing here* (pick up everyone who is playing and put them in
  the picked channel - a move keeps the sound going), *All leave*, *Mute all* and
  *Deafen all*. The mute/deafen buttons toggle and relabel themselves, so they
  read *Unmute all* / *Undeafen all* when everyone is already there.
- Joining the ticked accounts is unchanged, with mute and deafen applied at the
  moment of joining.

### Routing

- **The server list now answers "is this account in that server?"** With accounts
  ticked, every server says how many of them are in it, and servers none of them
  are in are dimmed.
- Assigning skips an account that is not in the destination server and says how
  many were skipped, rather than planning a move that cannot happen.

### Reactions

- **Pasting a message link draws the message.** The link is read by the account,
  and the message appears the way Discord draws it - author, body, and its real
  reactions as pills. Clicking a pill reuses exactly that reaction, custom emoji
  included, on every ticked account.
- **The server list says how many of the picked accounts are in each server,** so
  a reaction is never aimed at a server the accounts cannot reach.

---

## The Mini Discord pass (still `v0.0.3-beta`)

Everything below was done on top of the split described further down, and none of
it changed the two halves: `engine/` still does the talking to Discord, and
`desktop/` still does the drawing.

### Mini Discord

- **A padlock on the channels that are not for everyone.** A channel that the
  open account cannot see, or that Discord marks private, is listed with a small
  🔒 above its name - the same place Discord puts it.
- **Hidden channels are hidden, and one button reveals them.** The eye button
  next to the server name keeps them out of the list by default; press it and
  they appear (with their padlock) and can be opened and read like any other.
  Press it again and they are gone. The choice is per window, not per account.
- **A channel with no send permission is still listed.** It is drawn dim and
  italic with a **Read only** pill instead of being dropped, so it is obvious
  *why* it cannot be written in, and another account can still open it.
- **Messages arrive a lot faster.** The engine hands over the last messages of a
  channel in one command (`chat.preview`) instead of walking history, and the
  window keeps the last few channels in memory, so switching back to one is
  instant and does not go back to Discord at all.
- **Emoji are in colour now, and custom emoji are real pictures.** WPF draws the
  emoji characters in the system font in black and white - it never asks the
  font for its colour layers - so the same pictures Discord uses (Twemoji) are
  fetched once into `%LOCALAPPDATA%\Alvoxa\emojis` and drawn inline in the text.
  Custom `<:name:id>` and animated `<a:name:id>` emoji are drawn from the same
  cache. If a picture cannot be fetched, the plain character (or `:name:`)
  stays where it was, so a message always reads.
- **Pictures, video and voice all show up.** An image on a message is drawn
  inline (cached on disk in `%LOCALAPPDATA%\Alvoxa\media`, 12 MB cap); video and
  audio are shown as a card that opens in the system player, so nothing is
  downloaded twice and nothing is played inside the window by accident.
- **A small avatar strip at the bottom**, showing which account the page is
  working as, so a window full of messages never leaves that in doubt.

### Voice

- **The page is now the question, in order.** Servers on the left, the server's
  voice channels beside them (both with a search box, because a server can hold
  a hundred channels), and the accounts in a card on the right: pick a server,
  pick a channel, see who is already in it, tick the accounts, then **Join**.
- **You can see who is in a voice channel before joining it.** The engine reads
  the channel's members without anyone having to join, and they are shown as
  small avatars with their names, on the Voice page and in Mini Discord's voice
  panel.
- **A green or amber box over every account when a server is picked.** Green
  says *this account is in that server*; amber says it is not. With no server
  picked, every account still says how many servers it is in. The summary box
  above the list names the accounts that can actually act in the picked server -
  or says plainly that none of them can.
- **All / None, and Join/Leave**, with mute and deafen applied at the moment of
  joining rather than as a guess afterwards.
- Playback is unchanged: one file through every account that is playing, with
  the same sliders and the same controls.

### Reactions

- **The reactions that are already on a message can be reused with one click.**
  The page is walked the way Discord is: tick the accounts, pick the server,
  pick the channel, and the last messages come in with their real reactions
  attached. Most of those are custom emoji that nobody can type, so clicking a
  pill puts *exactly* that one on - which is the only way to reproduce it.
- A message link still works, for a message the list does not hold: pasting one
  fills in the server, the channel and the message instead of asking for the
  same three numbers twice.
- The shared emoji picker is the same one Mini Discord uses, custom emoji
  included.

### Window

- **A maximised window can be dragged again.** Grabbing the title bar while
  maximised now restores the window underneath the cursor - the same thing
  Windows itself does - and the drag carries straight on, so it never has to be
  restored first and then moved. The bar is also kept from being dragged above
  the top of the screen.
- No combo box is used anywhere in the app; every list in the round above is a
  searchable list of rows, so nothing blocks and nothing is a dropdown of
  hundreds of channels.

---

## Added

### The split itself

- **`engine/`** - the whole back end as a Python package with a real entry
  point (`python -m engine`), instead of logic living inside a Tkinter file.
- **`desktop/`** - a WPF application. No Tkinter anywhere: the old window is
  gone.
- **A defined wire between them.** One line of JSON per message on the engine's
  `stdin`/`stdout`: each request carries an `id`, each reply carries the same
  `id` back, and unsolicited `{"event":"state"}` snapshots arrive whenever
  anything changes. The engine keeps its own log on `stderr`, so the protocol
  stream and the log never mix.
- **`engine\ENGINE.md`** (`docs\ENGINE.md`) - the protocol written down: every
  command, every argument, every reply.

### Engine

- `engine/protocol.py` - the request/response loop, `id` matching, error
  envelopes.
- `engine/server.py` - a pump thread under the protocol, so the loop itself
  never blocks on network I/O.
- `engine/loop.py` - one background asyncio thread that owns the event loop.
- `engine/controller.py` - the single place that turns a command into work.
- `engine/accounts.py` - account storage and login, including the `name:token`
  bulk-import format the old app used.
- `engine/voice_listen.py` - the receive pipeline, carried over and kept
  self-contained.
- `engine/listener.py`, `engine/audio.py` - the jitter buffer, per-speaker
  mixing and the `waveOut` output, now under the protocol instead of the UI.
- `engine/invites.py`, `engine/guilds.py`, `engine/chat.py`,
  `engine/reactions.py` work split by feature, one file each, called from
  `controller.py` - nothing duplicated.
- `engine/deps.py` - capability probing. The app can say *what* is missing
  (opus, ffmpeg, DAVE) instead of failing in the middle of a join.
- `engine/errors.py` - every failure gets a code and a sentence written for a
  person, not for a log file.
- `engine/log.py` - one log, on `stderr`.
- `engine/scheduler.py`, `engine/worker.py` - retries and background jobs
  without blocking a button.

### Window

- **A working navigation rail** with nine pages, in this order: Dashboard,
  Accounts, Join Server, Servers, Mini Discord, Voice, Live Listen, Routing,
  Reactions. Clicking a section opens it - the page is built on first use and
  kept afterwards, so switching back is instant.
- **Day and night, instantly.** Every colour is a `{DynamicResource}` lookup
  into `Theme\Palette.Dark.xaml` or `Theme\Palette.Light.xaml`, so switching is
  one dictionary swap with no restart.
- **A sidebar collapse button on the rail's own right edge**, level with the
  top of the list. The rail goes from 212px to 64px and keeps the icons, so the
  window fits a narrow screen; the choice is remembered in `ui.json`. The
  settings row at the bottom shrinks with it and stays centered instead of
  crowding the label against the icon.
- **Toasts**, in the corner, for every result. Failures land there too, which is
  why the old dialogs-everywhere feel is gone.
- **A settings window** - theme, the accounts file, and shortcuts to the folders
  the app writes to.
- **A Mini Discord page** - read a channel and send a message from inside the
  app. It opens fast: the page paints its shell first and the data follows.
- **Real categories and real channel types.** The channel list is built from
  what the server actually has - category names as they are written, and a
  typed icon per channel: `#` text, 📢 announcement, 🔊 / 🎤 voice, 💬 / 📷 /
  📋 forum and media, 🔇 locked. Hidden permissions are drawn as they are
  reported rather than guessed.
- **Linked voice from the chat page.** The voice bar joins and leaves through
  the same `voice.*` commands the Voice page uses, so both pages always agree
  about which channel an account is in.
- **An emoji picker that renders the real characters**, including the server's
  own custom emoji, and messages that draw them in colour. Custom
  `<:name:id>` emoji are fetched once into `%LOCALAPPDATA%\Alvoxa\emojis` and
  drawn as images, with `:name:` as the fallback when an image cannot be
  fetched. Ordinary emoji are drawn with the same Twemoji pictures Discord
  uses, because WPF draws them from the system font in black and white; the
  plain character stays as the fallback. The text font is
  `Segoe UI Emoji, Segoe UI`, so nothing turns into a box.
- **A captcha window** - when Discord asks for one, it is shown in the app and
  the answer is handed straight back to the engine.

### Dashboard

- The main page is now **statistics**: accounts, online, in voice, playing,
  servers and listening, as six tiles.
- **One status line for the engine** instead of a log wall. The engine log is
  still there, behind a **Show log** button, for the times it matters.

### Accounts and import

- Add, edit, remove, connect and disconnect, singly or all at once.
- **Bulk import** picks anything token-shaped out of whatever you paste, so a
  whole dump can go in at once - the old `name:token` lines still work.
- **Inputs with a floating hint.** Click a box and the hint rides up to the top
  edge as a small caption, so the caret and what you type are never sitting
  under the placeholder.
- Opening a panel **scrolls it into view**, so the import box is on screen
  instead of somewhere below the fold.
- Every button has a real hover and press state - a wash over the face, not an
  opacity flicker that reads as the button vanishing.
- Adding something that fails **says so in the window**. It does not crash and
  the app does not close.

### Icons and logos

- **A multi-size `alvoxa.ico`** (16, 24, 32, 48, 64, 128, 256) so the taskbar
  and the window both pick a sharp frame.
- The fish is **trimmed to fill the frame** instead of sitting in a sea of
  padding, so the taskbar icon is visibly bigger.
- **`mark-white.png`** at night and **`mark-black.png`** by day, swapped with
  the theme, so the mark is clear on both backgrounds.
- **`mark-gold.png`** for the places that want the brand colour.
- A small C# tool (`iconforge`) that trims the padding and rebuilds the `.ico`
  from the source art, so the logo can be refreshed without editing files by
  hand and without new Python dependencies.

### Building and running

- **`Alvoxa.bat`** - one file at the top of the repo that starts the whole
  project: checks Python, checks the engine's dependency, builds the window if
  it has not been built, then launches it. The engine comes up with the window.
- **`build.bat`** - builds the window with MSBuild and restores its pinned
  compiler and WebView2 SDK dependencies outside the source tree.
- **`tools\restore-build-dependencies.ps1`** - downloads the pinned NuGet
  packages, verifies their SHA-256 hashes, and caches them in LocalAppData.
- `run.bat` forwards to `Alvoxa.bat`, so the two can never drift apart.
- The WebView2 SDK and compiler are not vendored in the repository. The
  .NET Framework 4.8 runtime is part of supported versions of Windows.

### Safety and privacy

- **`accounts.json` is still read-only in practice:** the app reads the tokens
  from it and writes them back only when you add or remove an account. It is
  never uploaded anywhere, and there is still no server, no telemetry and no
  analytics.
- One session per token, and a token that fails to sign in reports *why*
  (`Improper token has been passed`) instead of hanging.
- **A beta warning on the main page**, not only in the README: accounts and IP
  addresses can be banned, and nothing about any of it is Discord's doing.
- The window never blocks. Every command has a timeout, and a command that is
  never answered fails with a message rather than sitting on the screen.

### Documentation

- `CHANGELOG.md` - this file.
- `README.md` - rewritten for the two halves, with the screenshots.
- `docs\ENGINE.md` - the protocol.
- `SECURITY.md`, `CONTRIBUTING.md`, `LICENSE` - kept and updated.

---

## Changed

- **The window is WPF, not Tkinter.** The old window had Tkinter's look; this
  one is themed, resizable, and follows day/night.
- **The main page shows numbers, not a log.** Engine health is one line.
- **Hover states read as hover.** The old buttons changed opacity almost
  imperceptibly, which looked like they disappeared under the cursor; they now
  get a wash and a border.
- **Voice handshakes do not hang.** A join that goes wrong gets a reason
  (`channel is full`, `no permission`, `channel is private/locked`, or the raw
  Discord error) with a retry window, rather than a spinner.
- **The engine no longer talks to the UI through shared variables.** It speaks
  the protocol and posts state snapshots.

## Fixed

- **The engine "not starting" bug.** A stale copy of the engine package could be
  imported instead of the one in the project; the launcher now pins the import
  path to the project root, and the window reports a clear reason if the engine
  still cannot come up, with a **Try again** button.
- **The window vanishing on startup.** Whatever goes wrong on the way in is
  written to `app.log` first, so a window that never appears can still be
  diagnosed.
- **A failed command taking the window down.** UI failures are caught, logged to
  `crash.log`, and shown as a toast; the window stays up.
- **The import box's hint.** In a multi-line box the placeholder used to sit
  where you type. The hint now lives on its own row and lifts out of the way.
- **The taskbar logo looked small.** It was the art's padding, not the icon
  size; the frames are now filled.
- **Corrupted source files.** Rewritten whole rather than patched, so a bad
  edit cannot leave a half-file behind.

---

## Removed

- The Tkinter window and `main.py`'s UI half.
- `screenshot.bat` and `clean.bat` as the old, single-project helpers - the
  launcher pair (`Alvoxa.bat`, `build.bat`) replaces them.
- The old "everything in one file" layout, and the copy of the voice code that
  lived inside the UI.

---

## Notes for anyone poking at this

- **Beta.** v0.0.3-beta. It works, and things break.
- **`accounts.json` is a password file.** Keep it out of git, screenshots and
  bug reports. It is git-ignored, and it should stay that way.
- **Nothing is uploaded.** There is no server. The app talks to Discord and to
  nothing else.
- **Layout, one line each:** `engine/` Python · `desktop/` WPF · `docs/`
  documentation and screenshots · `logos/` source art · `tools/` the build
  fallback · `Alvoxa.bat` the thing you double-click.


## [2026-10-18] - round four

### Engine
- Avatar hashes clean (use Asset.key, member -> global user avatar).
- Live Listen tracks talking (active_users/is_talking), members include avatar and talking.

### Window
- Sliders fixed (visible/clickable track, larger thumb).
- Reactions crash fixed (Chip style), reaction pills show custom emoji as pictures.
- Live Listen tiles (square, green ring, mute), avatar+talking from engine.
- Voice playback split (ticked vs everyone), Routing shortcut.
- Guild icons in Voice server list + Mini Discord rail, avatar URL cleanup.
- Composer inserts unicode emoji as inline images.
