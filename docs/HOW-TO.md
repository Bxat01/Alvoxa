# Alvoxa — How to use everything

Alvoxa is one window (WPF) plus one engine (Python 3.13). The window never talks
to Discord directly: every action is a command to the engine, and every list you
see comes back from it. That is why the same account can be connected, routed,
played to, and chatted through without opening Discord.

This guide covers every page and every terminal command. If something does not
behave, the **Dashboard** and the **engine.log** in `%LOCALAPPDATA%\Alvoxa` say
what the engine answered.

---

## 1. First run

1. Start `Alvoxa.bat` (or `desktop\bin\Release\Alvoxa.exe` once it is built).
2. Open **Accounts** and press **Add account**.
3. Paste the account token (or import a JSON list). Give the account a name you
   recognise; the name is only a label in this app.
4. Press **Connect**. The engine logs in as that account.
5. Repeat for every account. Connect all / Disconnect all work on the whole
   list.

The token is stored locally in `accounts.json`. It is never sent anywhere except
to Discord itself.

> Discord sometimes asks for a captcha on first login. The captcha window opens
> automatically; solve it and the login continues.

---

## 2. Accounts page

- **Connect / Disconnect** — one account at a time, or every account at once.
- **Edit** — change the label, token, or notes.
- **Remove** — deletes the account from `accounts.json`.
- **Status dots** — green = connected, amber = connecting/playing, red = error.
- The search box filters by name, tag, or voice channel.
- **All / None** (everywhere in the app) ticks or unticks every account, even
  the rows that are currently scrolled out of view.

A connected account keeps its session until you disconnect it or the token is
revoked.

---

## 3. Voice

The Voice page answers four questions in order: **which server → which voice
channel → who is already inside → which accounts go there.**

1. Pick a server on the left.
2. Pick a voice channel. The channel row shows who is already inside.
3. Tick accounts on the right (or use **All**, **None**, **Not in voice**).
4. Press **Join / move selected**.

Useful options:

- **Join muted / Join deafened** — the state used at the moment of joining.
- **Move accounts from other voice channels** — on by default. Off leaves
  accounts that are already in another voice channel where they are.
- **Send all here** — every account that is in the picked server joins.
- **Move playing here** — picks up every account that is playing music.
- **All leave** — every account leaves voice.
- **Mute all / Deafen all** — server-mute or server-deafen everyone in voice.
- **Listen** — opens Live Listen (section 10).

Moving an account that is already in a voice channel is handled by the engine as
a move, not a second join, so it does not produce “destination is not a voice
channel” errors.

---

## 4. Music

There are two music pages, and they are deliberately different.

### 4.1 Music (the shared player)

One source, played on the accounts you tick, in one voice channel.

1. Tick the accounts.
2. Pick the server and the voice channel.
3. Choose a source:
   - **Browse** — a file on this PC: mp3, wav, ogg, opus, m4a, flac, mp4, webm.
   - **Paste link** — a direct media URL or supported music page. You can
     also type a song title to search.
   - A YouTube playlist link downloads and plays every item in order.
4. Choose **Loop forever** to repeat the track, or the complete playlist.
5. Press **Play here**. Alvoxa joins the selected accounts to the channel,
   shows joining/downloading/playing status, then starts the music.

**Save as default** remembers the source, server, channel, and loop setting.
**Your music** separates favorites from recent sources. **Select** fills the
source box; **▶** starts that item immediately. Use **☆** to favorite an item,
**×** to remove one, or **Clear recent** to clear recent items without deleting
favorites. **Clear source** empties the current selection. **Hear here** previews
a local file on this PC; it does not play in Discord.

### 4.2 Music by account

Every account on the stage keeps its own track, volume, boost, and loop, and
they can all play at the same time.

1. Press **Add accounts…**, tick speakers, add them to the stage.
2. Each row has its own path box, **...** (Browse), **Paste** (link), and
   **Hear**.
3. Set **Volume** (0–200%) and **Boost** (0–300%) per account.
4. **Loop forever** per account.
5. **Play** plays that one account. **Play all** starts every row that has a
   source.

The settings are written to `%APPDATA%\Alvoxa\music-by-account.json` as you
change them, so the stage comes back the next time the app opens.

### 4.3 Links (YouTube / Spotify / Apple / direct)

`yt-dlp` is installed by `Alvoxa.bat` when it is missing (and listed in
`requirements.txt`). With it:

- A YouTube page is resolved to its audio stream and begins playing without
  first downloading the whole track. Stream links and artwork are refreshed
  from page metadata while playback is prepared.
- Text that is not a file path is treated as a song-title search. Existing
  paths and paths with a media-file extension remain local-file inputs.
- Spotify and Apple Music pages are matched to a YouTube audio stream using
  their title. The displayed title and cover are taken from the resolved
  track.
- YouTube playlist links in the shared player download and play all playlist
  items in order. Loop repeats the complete playlist. Large playlists take
  longer to prepare and use more disk space; cached downloads make later plays
  faster.
- A direct URL ending in a media extension is streamed as-is.
- Local files always work, with or without `yt-dlp`.

A link can be used in the shared player, in Music by account, on the Voice page,
and in a “play per-account music” logic box.

---

## 5. Friends / Add Me

The Friends page has two directions in one place: **Add Me** (send requests) and
**My Friends** (read, accept, remove).

### 5.1 Read a friend list

Tick one account on the left. The right side loads that account's friends and
pending requests automatically. **Refresh** reads it again from Discord.

Incoming requests show **Accept** and **Ignore**. Outgoing requests show
**Cancel**. Friends show **Remove**.

### 5.2 Add people in bulk

1. Tick every account that should send the request.
2. Type a **user id** or a **username** (or paste several, separated by commas).
3. Press **Send the request**.

Every ticked account sends to every name/id in the box. Results are reported per
account.

- A user id always works (`Right-click → Copy User ID` in Discord).
- A username only works when one of the connected accounts has already seen that
  person (a shared server, friend, or DM).
- If the person already sent *you* a request, Alvoxa accepts it instead of
  sending a duplicate.
- “Already friends” and “request already sent” are treated as success.

### 5.3 Status

Tick the accounts, then press **Online**, **Idle**, **DND**, or **Invisible**.
The result line names every account Discord refused.

> Discord requires a verified account for presence changes. An unverified
> account returns `403 / 40002`; verify it in Discord, then try again.

---

## 6. Direct messages

The DMs page is per account, Discord-style:

1. Pick an account.
2. Pick a conversation (or open a new one by user id).
3. Read the thread, type, press Enter to send.

Each account has its own DM list and its own history. A message that Discord
refuses (for example, “Cannot send messages to this user” / `50007`) is shown in
the page, not swallowed.

---

## 7. Mini Discord

A real channel reader built from the engine, not an embedded web page.

- Pick an account at the top right, then a server on the left, then a channel.
- Messages, attachments, reactions, edits, and deletes come from Discord.
- **Composer**: type a message, Enter sends, Shift+Enter adds a line.
- **Typing `@` opens the member list right above the box.** Pick a name and the
  half-typed `@name` is replaced with a real `<@id>` mention.
- The 👤 button opens the same member list without typing `@`.
- **Hidden / private channels are shown by default** (with a padlock). The eye
  button hides or shows them; the choice is remembered.
- Categories fold when you click their heading, and the fold is remembered per
  server.
- Hover a message for quick reactions (👍 ❤️ 😂 …), reply, or the ⋮ menu.
- **Reply** quotes the message into the composer.
- **Copy Message Link** produces a real `discord.com/channels/...` link.
- Attachment cards open in the system player; pictures open in the browser.

---

## 8. Routing — the blueprint

The Routing page is a map of **account cards**, **server cards**, and **wires**.

### 8.1 Put cards on the map

- **Add accounts…** — opens the account popup. Tick one or many and press
  **Add to canvas**. Accounts are not listed twice: the left rail holds servers
  only.
- **Add server** — adds the server picked in the drop-down, or drag a server
  from the left rail / double-click it.
- Cards can be dragged anywhere on the paper, with the left or right mouse
  button. The corner grip resizes a card.

### 8.2 Wire an account

Drag from the account's **out** dot to a channel's **in** dot. The line follows
the pointer and snaps to a nearby channel. A wire can be bent, reshaped, or
removed from its right-click menu. **Ctrl+click** a wire adds a bend point.

**Refresh wires** redraws every wire after a card moved or a channel list
changed. Wires also repaint automatically when accounts move.

### 8.3 Run the map

- **Start routes** runs each account with the logic on its card.
- **Stop routes** stops every route and makes those accounts leave voice.
- **Preview** is a dry run: it draws the servers and who joins where, without
  touching Discord.
- **Map only** hides the heading, toolbar, left rail, and hint bar so the canvas
  fills the page. **Esc** or the button in the corner brings everything back.
- **Big editor** opens the same blueprint in its own maximised window with its
  own taskbar button. The small page's left rail is hidden while it is open.

### 8.4 Save and load

- **Map ▾ → Save** / **Save as…** writes a route file.
- **Map ▾ → Import a map…** loads one.
- **Map ▾ → My history…** shows every saved map.
- Autosave runs every 8 seconds to `%APPDATA%\Alvoxa\routes`.
- **Ctrl+Z / Ctrl+Shift+Z** undo and redo wire, card, mode, and resize changes.

### 8.5 Logic box

A logic box is a rule that applies to a group of accounts, so you do not repeat
the same logic account by account.

- **Add logic box** puts one on the paper.
- Add members by dropping **account cards** on it, or by dragging a wire from an
  account's out dot onto its **in** ring.
- **Drop a whole server card on the logic box** to make the rule apply to every
  account wired into that server. That is the 100-account case: one rule, no
  per-account setup.
- Modes:
  - **Start together** — every member starts at the same moment.
  - **Random start point** — each member starts at a different channel of its
    own route.
  - **Stagger the start** — member 1 now, member 2 after the gap, and so on.
  - **Play per-account music** — each member plays the track set for it on the
    **Music by account** page (local files and links both work).

The faint dashed lines show which accounts a box rules. **Clear** removes all
members from the box without deleting the accounts.

### 8.6 Account logic modes

Each account card has its own mode:

- **Stay in the first channel** — join wire 1 and wait; other wires are ignored.
- **Normal / follow me** — Start joins the first wired channel, then keeps this
  mode active. If there is no wire but the account is already in voice, Start
  uses its current channel. When *you* move the account, its wire follows the
  live channel; manual moves do not stop the mode or bounce it back.
- **Move once** — walk every wire once, in order, then stop.
- **Cycle** — walk every wire forever.
- **Spam join / leave** — join, wait, leave, next channel, repeat. Pacing is
  automatic (about one join every 3 seconds, max 12 a minute) and the countdown
  is live, so the route does not look frozen.
- **Play a sound, then leave** — join, play the chosen source, leave, next wire.

---

## 9. Route terminal

Open **Terminal** on the Routing page. Every command below is typed there.
**Tab** opens suggestions; typing `#` or `@` opens them by itself, and picking a
row completes the command.

| Command | What it does |
| --- | --- |
| `help` / `?` / `docs` | Show the command list and the docs panel |
| `link all` | Wire every account to every channel it can join |
| `link <speaker> <#channel>` | Add one wire (speaker name or id) |
| `connect <#channel>` | Point **every** account at one channel, replacing its old wires |
| `allto <#channel>` | Same as `connect` |
| `onechannel <#channel>` | Same as `connect` |
| `unlink all` | Remove every wire |
| `join <speaker> <#channel>` | Make that account join now |
| `leave all` | Every account leaves voice |
| `start` / `stop` | Run or stop the routes (stop also leaves) |
| `logic all <mode>` | Set the mode on every account card |
| `logic server <name> <mode>` | Set the mode on every account wired into that server |
| `logic <speaker> <mode>` | Set one account's mode |
| `interval all <seconds>` | Set the wait between steps on every card |
| `interval <speaker> <seconds>` | Set it on one card |
| `repeat <speaker> <n>` | Repeat count (`0` = forever) |
| `repeat all <n>` | Repeat count on every card |
| `channels` | List every voice channel on the board, with permission/full marks |
| `select all` | Select every card |
| `delete selected` | Delete the selected cards |
| `clear selection` | Clear the selection |
| `clear` | Empty the terminal log |
| `zoom <n>` / `fit` | Camera |
| `list` | What is on the board |
| `Tab` | Pick a speaker or a real channel name |

Modes accepted by `logic`: `stay`, `normal` (follow), `once`, `cycle`, `spam`,
`play`.

Examples:

```text
connect #General
logic server My Server cycle
logic all normal
interval all 6
repeat all 0
```

---

## 10. Live Listen

Live Listen joins the picked voice channel as a listener and plays what is said
there on this PC.

- Tick the account that will listen (one account).
- Pick the server and channel.
- Choose **Listen** / **Stop**, set the gain, or record the channel.
- The member list shows who is speaking.
- The page scrolls normally with many accounts, and the account list itself is
  virtualised (so 100 accounts do not freeze it).

---

## 11. Settings and backup

Open **Settings**:

- **Export everything** — one `.zip` with accounts, all UI settings, music
  defaults, music-by-account tracks, and routing maps.
- **Import everything** — restores that zip. Existing files are backed up first.
- Theme, density, and quick-bar options are in the same window.

The backup is portable: the same zip works on another PC with the same Alvoxa
version.

---

## 12. Quick actions and the floating bar

- **Quick actions** can float above other applications even when the main window
  is minimised, so a route can be started without bringing Alvoxa forward.
- The quick bar is configurable in **Settings → Quick bar**.
- Hotkeys are shown next to each quick action.

---

## 13. Troubleshooting

| Symptom | Cause | Fix |
| --- | --- | --- |
| `403 / 40002` when changing status | The account is not verified | Verify the account in Discord, then retry |
| `403 / 50007` when sending a DM | The recipient does not accept DMs from this account | That is a Discord-side privacy setting |
| Add friend says “no incoming request” | Old builds sent the wrong relationship type | Fixed: Alvoxa now uses Discord's own friend-request action and accepts incoming requests |
| Friend list looks empty | The account's relationship list was not loaded yet | Press **Refresh**; Alvoxa asks Discord once before showing “no friends” |
| “destination is not a voice channel” | The channel was read before the guild cache was warm | Re-pick the channel; the engine now tolerates a cold cache |
| A YouTube link does nothing | `yt-dlp` is not installed | Run `py -3.13 -m pip install -U yt-dlp`, then restart Alvoxa |
| Music plays but is silent | The account is not in a voice channel, or the file is unreadable | Join a channel first; use **Hear** to check the file |
| Select all loses rows while scrolling | Fixed: the tick set is stored independently of the virtualised rows | Update to this build |
| Route stops by itself | Fixed: the voice rejoin watchdog used to cancel the route task | Update to this build |

If a problem remains, open `%LOCALAPPDATA%\Alvoxa\engine.log` and search for the
account name. The engine writes the exact Discord error there.

---

## ملخّص بالعربية

- **الحسابات**: أضف التوكن، اضغط Connect. كل الحسابات تُحفظ محليًا.
- **الصوت**: اختر السيرفر ثم الروم الصوتي ثم الحسابات، واضغط Join / move.
- **الموسيقى**: صفحة Music لملف واحد على عدة حسابات، وصفحة Music by account
  لكل حساب ملفه وصوته. تدعم YouTube وSpotify وApple والروابط المباشرة.
- **الأصدقاء**: اختر الحسابات، اكتب اسم المستخدم أو الآي دي (أو عدة أسماء
  مفصولة بفواصل)، واضغط Send. تظهر الطلبات الواردة مع Accept / Ignore.
- **الرسائل الخاصة**: صفحة DMs لكل حساب على حدة.
- **Mini Discord**: اكتب `@` ليظهر قائمة الأعضاء، والرومات المخفية تظهر
  افتراضيًا مع قفل.
- **Routing**: اسحب السيرفرات، أضف الحسابات من زر Add accounts…، وصّل الأسلاك.
  صندوق Logic يمكن ربطه بحسابات أو بسيرفر كامل (اسحب كرت السيرفر عليه) حتى لا
  تكرر المنطق لكل حساب.
- **التيرمنال**: `connect #روم` يربط كل الحسابات بروم واحد، و`logic all cycle`
  يغيّر منطق الكل، و`logic server <الاسم> normal` لمنطق سيرفر كامل.
- **النسخ الاحتياطي**: Settings → Export everything / Import everything.
