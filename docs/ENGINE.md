# Alvoxa engine

The headless half of the app. It never opens a window; it talks to the desktop
app over stdin/stdout, one JSON object per line.

```
py -3.13 -m engine
```

## Framing

One JSON object per line, in both directions.

Request:

```json
{"id": 7, "cmd": "voice.join", "args": {"ids": ["ab12"], "guild_id": "1", "channel_id": "2"}}
```

Response — every request gets exactly one, matched by `id`:

```json
{"id": 7, "ok": true, "data": {...}}
{"id": 7, "ok": false, "error": {"code": "bad_target", "message": "Pick a server and a voice channel first."}}
```

Event — pushed at any moment, no `id`:

```json
{"event": "state", "data": {...}}
```

**stdout carries nothing else.** `protocol.protect_stdout()` points
`sys.stdout` at stderr before anything else can print, so a stray `print()`
from us or from a library ends up in the log instead of corrupting the pipe.

## The state event

`data` is the whole UI model:

| key | what it is |
| --- | --- |
| `version`, `name`, `tagline`, `url` | build identity |
| `accounts` | every account: `status`, `tag`, `error`, `auto_rejoin`, `in_voice`, `voice{...}`, `guilds[...]` |
| `playback` | `path`, `position`, `duration`, `running`, `volume`, `boost`, `loop`, `playing` |
| `listen` | active flag, `volume`/`boost`, `meter`, `stats`, `members[...]`, `message` |
| `guilds` | every server any account is in |
| `capabilities` | python / discord / davey / opus / listen / speaker / ffmpeg |

Capability probes run in the background after the initial account snapshot;
the first snapshot marks them with `_pending: true`.

Tokens are **not** in this event. `accounts.get` returns one, for editing.

State changes mark the engine dirty and are published by the pump on its next
0.35 s tick while work is active. When idle, the pump publishes a heartbeat
every ten ticks (about 3.5 s). The server also publishes one snapshot when it
starts.

## Commands

### system

| cmd | args | returns |
| --- | --- | --- |
| `hello` | — | `name`, `version`, `capabilities`, `accounts_file` |
| `ping` | — | `{"pong": true}` |
| `state` | — | a full state snapshot |
| `shutdown` | — | replies, then the engine exits |

### accounts

| cmd | args |
| --- | --- |
| `accounts.list` | — |
| `accounts.get` | `id` (returns the token, for editing) |
| `accounts.add` | `name`, `token`, `connect?` |
| `accounts.update` | `id`, `name?`, `token?` |
| `accounts.remove` | `ids` |
| `accounts.connect` / `accounts.disconnect` | `ids` |
| `accounts.connectAll` / `accounts.disconnectAll` | — |
| `accounts.import` | `text`, `connect?` — `name:token` lines, `#` comments |
| `accounts.export` | — → `json` |

### invites

| cmd | args |
| --- | --- |
| `invites.resolve` | `invite` → preview (server, counts, `already_in`) |
| `invites.join` | `ids`, `invite` |

### servers and channels

| cmd | args |
| --- | --- |
| `guilds.list` | — |
| `guilds.assetTargets` | `id` → servers and emoji/sticker upload permissions |
| `guilds.assetUpload` | `id`, `guild_id`, `source` (local path or Discord CDN URL), `kind`, `name` |
| `channels.voice` | `guild_id` |
| `channels.search` | `query`, `guild_id?`, `limit?` — server name counts too |

### voice

| cmd | args |
| --- | --- |
| `voice.join` | `ids`, `guild_id`, `channel_id`, `mute?`, `deaf?`, `auto_rejoin?` |
| `voice.leave` | `ids` (empty = everyone in voice) |
| `voice.state` | `ids`, `mute?`, `deaf?` — only the keys given are changed |
| `voice.move` | `id`, `guild_id`, `channel_id` |
| `voice.moveAll` | `ids`, `guild_id`, `channel_id`, `delay?`, `mute?`, `deaf?` — one channel for everyone, staggered |
| `voice.ghost` | `ids`, `on?` — keep accounts connected while their presence reads invisible |
| `voice.route` | `intents: [{id, guild_id, channel_id}]` or `plans: [{id, mode, interval, steps: [{guild_id, channel_id, channel_name}]}]` |
| `voice.routeStop` | `ids?` — stop active plans without leaving voice |

`voice.moveAll` leaves `mute` and `deaf` at each account's current state when
they are omitted. `voice.ghost` changes presence only: Discord has no invisible
voice join, because the voice-state update that joins a channel is what lists
the account in it.

Route plans accept `stay`, `sequence_once`, or `cycle`; the interval is 5-3600
seconds. Every selected account must be online and in each destination server.
Starting a manual join or leave for an account cancels that account's route.
Repeated in-flight joins to the same server, channel, and mute state share one
connection attempt; a different target supersedes the older attempt.

### playback

| cmd | args |
| --- | --- |
| `playback.play` | `path`, `ids?`, `volume?`, `boost?`, `loop?`, `restart?` |
| `playback.stop` | `ids?` |
| `playback.volume` / `playback.boost` | `value` — live, no restart |
| `playback.seek` | `delta` seconds (negative = back) |
| `playback.status` | — |

Every account that plays the same file is kept on the same second of it: the
clock starts when the first one starts, and freezing stops everyone.

### live listen

| cmd | args |
| --- | --- |
| `listen.start` / `listen.stop` / `listen.toggle` | `id` |
| `listen.status` | — |
| `listen.gain` | `volume` 0-200, `boost` 0-800 |
| `listen.member` | `user_id` — server-mutes when permitted, hides locally when not |
| `listen.record` | `seconds` → writes a WAV to the Desktop |
| `listen.tone` | — plays a beep through the default output device |

`listen.start` returns immediately; attaching happens on a background thread
and lands in the next state event.

## Error codes

`unknown_command`, `bad_target`, `bad_input`, `bad_token`, `no_selection`,
`not_found`, `internal`, `error`. `message` is written for the person reading
it — the UI shows it as-is.

## Where things live

| file | feature |
| --- | --- |
| `protocol.py` | line framing, stdout guard |
| `commands.py` | the verb table |
| `engine.py` | facade + state snapshot |
| `accounts.py` | the model and accounts.json |
| `controller.py` | account list, workers, voice joins, playback |
| `worker.py` | one login, one voice connection, one stream |
| `listener.py` | live listen + members |
| `voice_listen.py` | the receive pipeline (RTP → opus → speakers) |
| `audio.py` | ffmpeg, gain, the playback clock |
| `guilds.py` | server / channel lookup |
| `invites.py` | invite lookup and joining |
| `scheduler.py` | the timer thread the UI event loop used to be |
| `loop.py` | the asyncio loop Discord runs on |
| `log.py` | everything to stderr, mirrored to `engine.log` |
