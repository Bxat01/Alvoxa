"""Every verb the desktop app can call, in one table.

A command does as little as possible: check the arguments, call the module
that owns the feature, return something JSON-shaped.  Anything slow (a join, a
lookup) is started and then reported through the state events, so the caller
never waits on the pipe.
"""

from __future__ import annotations

import math
import os

from . import guilds, invites, social, direct
from .accounts import parse_id
from .errors import EngineError
from .log import info
from .controller import LOOP


# ----------------------------------------------------------------------
# argument helpers
# ----------------------------------------------------------------------
def _str(args: dict, key: str, default: str = "") -> str:
    value = args.get(key, default)
    return "" if value is None else str(value)


def _ids(args: dict) -> list:
    """Accept "ids": [...], a single "id", or a lone string."""
    raw = args.get("ids")
    if raw is None:
        raw = args.get("id")
    if raw is None:
        return []
    if isinstance(raw, (str, int)):
        raw = [raw]
    return [str(item) for item in raw if str(item or "").strip()]


def _num(args: dict, key: str, default: float = 0.0) -> float:
    try:
        return float(args.get(key, default))
    except (TypeError, ValueError):
        return float(default)


def _flag(args: dict, key: str, default: bool = False) -> bool:
    value = args.get(key, default)
    if isinstance(value, str):
        return value.strip().lower() in ("1", "true", "yes", "on")
    return bool(value)


def _target(args: dict) -> tuple:
    guild_id = parse_id(_str(args, "guild_id"))
    channel_id = parse_id(_str(args, "channel_id"))
    if not guild_id or not channel_id:
        raise EngineError("Pick a server and a voice channel first.",
                          "bad_target")
    return guild_id, channel_id


def _need_ids(args: dict) -> list:
    ids = _ids(args)
    if not ids:
        raise EngineError("Select at least one account.", "no_selection")
    return ids


def _need_id(args: dict) -> str:
    ids = _ids(args)
    if not ids:
        raise EngineError("No account given.", "no_selection")
    return ids[0]


# ----------------------------------------------------------------------
# system
# ----------------------------------------------------------------------
def cmd_hello(engine, args: dict) -> dict:
    state = engine.snapshot()
    return {
        "name": state["name"],
        "version": state["version"],
        "capabilities": state["capabilities"],
        "accounts_file": state["accounts_file"],
        "commands": sorted(COMMANDS),
    }


def cmd_ping(engine, args: dict) -> dict:
    return {"pong": True}


def cmd_state(engine, args: dict) -> dict:
    return engine.snapshot()


# ----------------------------------------------------------------------
# accounts
# ----------------------------------------------------------------------
def cmd_accounts_list(engine, args: dict) -> dict:
    return {"accounts": [a.state() for a in engine.controller.accounts]}


def cmd_accounts_get(engine, args: dict) -> dict:
    return engine.account_detail(_need_id(args))


def cmd_accounts_add(engine, args: dict) -> dict:
    token = _str(args, "token").strip()
    if len(token) < 20:
        raise EngineError("That does not look like a Discord token.",
                          "bad_token")
    acc = engine.controller.add_account(_str(args, "name"), token,
                                        connect=_flag(args, "connect", True))
    message = f"Added {acc.name}."
    if _flag(args, "connect", True):
        message += " Connecting now."
    return {"id": acc.id, "message": message}


def cmd_accounts_update(engine, args: dict) -> dict:
    acc_id = _need_id(args)
    if engine.controller.find(acc_id) is None:
        raise EngineError("That account no longer exists.", "not_found")
    engine.controller.update_account(acc_id, _str(args, "name"),
                                     _str(args, "token"))
    return {"id": acc_id, "message": "Saved."}


def cmd_accounts_remove(engine, args: dict) -> dict:
    removed = 0
    for acc_id in _need_ids(args):
        if engine.controller.find(acc_id) is not None:
            engine.controller.delete_account(acc_id)
            removed += 1
    return {"removed": removed}

def cmd_accounts_connect(engine, args: dict) -> dict:
    ids = _need_ids(args)
    for acc_id in ids:
        engine.controller.start_account(acc_id)
    return {"count": len(ids), "message": "Connecting…"}


def cmd_accounts_disconnect(engine, args: dict) -> dict:
    ids = _need_ids(args)
    for acc_id in ids:
        engine.controller.stop_account(acc_id)
    return {"count": len(ids), "message": "Disconnected."}


def cmd_accounts_connect_all(engine, args: dict) -> dict:
    engine.controller.start_all()
    return {"count": len(engine.controller.accounts),
            "message": "Connecting every account…"}


def cmd_accounts_disconnect_all(engine, args: dict) -> dict:
    engine.controller.stop_all()
    return {"count": len(engine.controller.accounts),
            "message": "Disconnected every account."}


def cmd_accounts_import(engine, args: dict) -> dict:
    result = engine.import_accounts(_str(args, "text"),
                                    connect=_flag(args, "connect", True))
    result["message"] = (f"Imported {result['added']} account(s)"
                         + (f", skipped {result['skipped']} duplicate(s)."
                            if result["skipped"] else "."))
    return result


def cmd_accounts_export(engine, args: dict) -> dict:
    return engine.export_accounts()


# ----------------------------------------------------------------------
# invites
# ----------------------------------------------------------------------
def cmd_invites_resolve(engine, args: dict) -> dict:
    return invites.resolve(engine.controller, _str(args, "invite"))


def cmd_invites_join(engine, args: dict) -> dict:
    return invites.join(engine.controller, _need_ids(args),
                        _str(args, "invite"))


# ----------------------------------------------------------------------
# servers and channels
# ----------------------------------------------------------------------
def cmd_guilds_list(engine, args: dict) -> dict:
    return {"guilds": guilds.known_guilds(engine.controller)}


def cmd_channels_voice(engine, args: dict) -> dict:
    guild_id = parse_id(_str(args, "guild_id"))
    if not guild_id:
        raise EngineError("Pick a server first.", "bad_target")
    acc_id = parse_id(_str(args, "acc_id")) if args.get("acc_id") else ""
    return {"channels": guilds.voice_channels(engine.controller, guild_id, acc_id)}


def cmd_channels_search(engine, args: dict) -> dict:
    return {"channels": guilds.search_channels(
        engine.controller, _str(args, "query"),
        parse_id(_str(args, "guild_id")),
        int(_num(args, "limit", 120)))}


# ----------------------------------------------------------------------
# voice
# ----------------------------------------------------------------------
def cmd_voice_join(engine, args: dict) -> dict:
    ids = _need_ids(args)
    guild_id, channel_id = _target(args)
    engine.controller.join_voice(ids, guild_id, channel_id,
                                 _flag(args, "mute"),
                                 _flag(args, "deaf"),
                                 _flag(args, "auto_rejoin", True))
    return {"count": len(ids), "message": f"Sending {len(ids)} account(s)…"}


def cmd_voice_leave(engine, args: dict) -> dict:
    ids = _ids(args)
    if not ids:
        ids = engine.controller.in_voice_ids()
    engine.controller.leave_voice(ids)
    return {"count": len(ids), "message": "Leaving voice…"}


def cmd_voice_state(engine, args: dict) -> dict:
    ids = _need_ids(args)
    mute = args.get("mute")
    deaf = args.get("deaf")
    engine.controller.set_voice_state(
        ids,
        None if mute is None else _flag(args, "mute"),
        None if deaf is None else _flag(args, "deaf"))
    return {"count": len(ids)}


def cmd_voice_move(engine, args: dict) -> dict:
    acc_id = _need_id(args)
    guild_id, channel_id = _target(args)
    engine.controller.move_account(acc_id, guild_id, channel_id)
    return {"message": "Moving…"}


def cmd_voice_move_all(engine, args: dict) -> dict:
    ids = _need_ids(args)
    guild_id, channel_id = _target(args)
    mute = None if args.get("mute") is None else _flag(args, "mute")
    deaf = None if args.get("deaf") is None else _flag(args, "deaf")
    engine.controller.mass_move(ids, guild_id, channel_id,
                                _num(args, "delay", 0.8), mute, deaf)
    return {"count": len(ids), "message": "Moving accounts…"}


def cmd_voice_ghost(engine, args: dict) -> dict:
    ids = _need_ids(args)
    on = _flag(args, "on", True)
    engine.controller.set_ghost(ids, on)
    return {"count": len(ids), "ghost": on,
            "message": ("Ghost mode on" if on else "Ghost mode off")}


def cmd_voice_route(engine, args: dict) -> dict:
    raw_plans = args.get("plans")
    if raw_plans is not None:
        if not isinstance(raw_plans, list) or not raw_plans:
            raise EngineError("Add at least one account route first.",
                              "no_selection")

        plans = []
        seen_accounts = set()
        for raw in raw_plans:
            if not isinstance(raw, dict):
                raise EngineError("A route plan is malformed.", "bad_input")
            acc_id = str(raw.get("id") or "")
            mode = str(raw.get("mode") or "stay")
            interval = _num(raw, "interval", 30.0)
            repeat = int(_num(raw, "repeat", 1))
            sound = str(raw.get("sound") or "")
            music_path = str(raw.get("music_path") or "")
            raw_steps = raw.get("steps")

            if not acc_id or acc_id in seen_accounts:
                raise EngineError("Each route must have one unique account.",
                                  "bad_input")
            seen_accounts.add(acc_id)
            if mode not in ("stay", "normal", "sequence_once", "cycle", "spam",
                            "play_then_leave"):
                raise EngineError(
                    "Choose Stay, Normal, Move once, Cycle, Spam join/leave, "
                    "or Play then leave for each account.", "bad_route_mode")
            if not math.isfinite(interval) or interval < 0.5 or interval > 3600:
                raise EngineError(
                    "Route intervals must be between 0.5 and 3600 seconds.",
                    "bad_route_interval")
            if repeat < 0 or repeat > 100000:
                raise EngineError("Route repeat counts must be between 0 and 100000.",
                                  "bad_route_repeat")
            if mode == "normal" and raw_steps is None:
                raw_steps = []
            if not isinstance(raw_steps, list) or (not raw_steps and mode != "normal"):
                raise EngineError("Each route needs at least one voice channel.",
                                  "bad_input")
            if len(raw_steps) > 32:
                raise EngineError("A route can contain at most 32 channels.",
                                  "route_too_long")
            if mode in ("sequence_once", "cycle") and len(raw_steps) < 2:
                raise EngineError("Move once and Cycle need at least two channels.",
                                  "route_needs_multiple_channels")
            if mode == "play_then_leave" and sound and not (
                    os.path.isfile(sound) or
                    sound.startswith(("http://", "https://"))):
                raise EngineError(
                    "The sound for 'Play then leave' no longer exists on disk.",
                    "route_sound_missing")

            account = engine.controller.find(acc_id)
            worker = engine.controller.worker(acc_id)
            if account is None:
                raise EngineError("A planned account no longer exists.",
                                  "account_not_found")
            if not account.logged_in or worker is None:
                raise EngineError(
                    f"{account.name} is offline. Connect it before starting its route.",
                    "account_offline")
            if mode == "normal" and not raw_steps:
                guild_id = str(getattr(account, "voice_guild_id", "") or "")
                channel_id = str(getattr(account, "voice_channel_id", "") or "")
                if not guild_id or not channel_id:
                    raise EngineError(
                        f"{account.name} must already be in a voice channel, "
                        "or have a channel wire, before Normal / follow me can start.",
                        "normal_route_needs_voice_target")
                raw_steps = [{
                    "guild_id": guild_id,
                    "channel_id": channel_id,
                    "channel_name": str(
                        getattr(account, "voice_channel_name", "") or channel_id),
                }]

            steps = []
            seen_targets = set()
            for raw_step in raw_steps:
                if not isinstance(raw_step, dict):
                    raise EngineError("A route channel is malformed.", "bad_input")
                guild_id = parse_id(str(raw_step.get("guild_id") or ""))
                channel_id = parse_id(str(raw_step.get("channel_id") or ""))
                if not guild_id or not channel_id:
                    raise EngineError("A route channel needs a server and channel.",
                                      "bad_target")
                target = (guild_id, channel_id)
                if target in seen_targets:
                    raise EngineError("A route cannot repeat the same channel.",
                                      "duplicate_route_step")
                seen_targets.add(target)

                if guild_id not in account.guilds:
                    raise EngineError(
                        f"{account.name} is not in the server for one of its route steps.",
                        "account_not_in_server")
                bot = worker.bot
                try:
                    guild = bot.get_guild(int(guild_id)) if bot is not None else None
                    channel = guild.get_channel(int(channel_id)) if guild else None
                except (TypeError, ValueError):
                    channel = None
                    guild = None
                voice_ids = set()
                if guild is not None:
                    for attr in ("voice_channels", "stage_channels"):
                        voice_ids.update(
                            str(getattr(candidate, "id", ""))
                            for candidate in (getattr(guild, attr, []) or []))
                    for candidate in (getattr(guild, "channels", []) or []):
                        kind = str(getattr(getattr(candidate, "type", ""), "name", ""))
                        if kind in ("voice", "stage"):
                            voice_ids.add(str(getattr(candidate, "id", "")))
                # Be forgiving about a cold cache: a channel id that is simply
                # not loaded yet is allowed through and the join reports the
                # truth.  A channel we *do* know is not a voice/stage channel
                # is rejected, and so is one that the loaded voice list does
                # not contain.
                kind = str(getattr(getattr(channel, "type", None), "name", "")).lower()
                if channel is not None and kind:
                    if kind not in ("voice", "stage"):
                        raise EngineError(
                            f"The selected destination is not a voice channel available to {account.name}.",
                            "voice_channel_not_found")
                elif channel is not None and voice_ids and channel_id not in voice_ids:
                    raise EngineError(
                        f"The selected destination is not a voice channel available to {account.name}.",
                        "voice_channel_not_found")
                steps.append((
                    guild_id,
                    channel_id,
                    str(raw_step.get("channel_name") or
                        getattr(channel, "name", "") or channel_id)))

            plans.append({
                "id": acc_id,
                "mode": mode,
                "interval": interval,
                "repeat": repeat,
                "sound": sound,
                "steps": steps,
                # A logic box on the blueprint may stagger the start, rotate
                # the channel each account begins at, or give the account its
                # own music once it is in a channel.
                "offset": (0.0 if mode == "normal" else
                           max(0.0, min(3600.0, _num(raw, "offset", 0.0)))),
                "start_index": max(0, int(_num(raw, "start_index", 0))),
                "music_path": (music_path
                               if music_path and
                               (music_path.startswith(("http://", "https://"))
                                or os.path.isfile(music_path))
                               else ""),
                "music_volume": max(0.0, min(4.0, _num(raw, "music_volume", 1.0))),
                "music_boost": max(0.0, min(6.0, _num(raw, "music_boost", 1.0))),
                "music_loop": bool(raw.get("music_loop")),
            })

        count = engine.controller.dispatch_route_plans(plans)
        info(f"starting {count} account route plan(s)")
        return {
            "count": count,
            "message": f"Starting {count} account route plan(s)…",
        }

    intents = []
    for item in args.get("intents") or []:
        acc_id = str(item.get("id") or item.get("account_id") or "")
        guild_id = parse_id(str(item.get("guild_id") or ""))
        channel_id = parse_id(str(item.get("channel_id") or ""))
        if acc_id and guild_id and channel_id:
            intents.append((acc_id, guild_id, channel_id))
    if not intents:
        raise EngineError("Nothing to dispatch - pick a channel for at "
                          "least one account.", "no_selection")
    count = engine.controller.dispatch_route(intents)
    info(f"dispatching {count} route(s)")
    return {"count": count, "message": f"Dispatching {count} account(s)…"}


def cmd_voice_route_stop(engine, args: dict) -> dict:
    # Stop means "get out of voice" unless a caller explicitly says otherwise.
    # Leaving the accounts sitting in the last channel made Stop look broken.
    leave = args.get("leave")
    leave = True if leave is None else bool(leave)
    count = engine.controller.stop_route_plans(_ids(args) or None, leave)
    return {
        "count": count,
        "message": ("Stopped " + str(count) + " route plan(s)" +
                    (" and made them leave voice." if leave
                     else "; accounts stay in their current channels.")),
    }


def cmd_follow_me_config(engine, args: dict) -> dict:
    from .follow_me import load, public

    if args.get("status"):
        value = engine.controller.follow_me_status()
        value["oauth_url"] = ""
        bot_id = str(value.get("bot_id") or "")
        if bot_id:
            from urllib.parse import urlencode
            value["oauth_url"] = "https://discord.com/oauth2/authorize?" + urlencode({
                "client_id": bot_id,
                "scope": "bot applications.commands",
                "permissions": "17825832",
            })
        return value

    creator_enabled = bool(args.get("creator_enabled"))
    creator_channel_id = str(args.get("creator_channel_id") or "").strip()
    creator_user_id = str(args.get("creator_user_id") or "").strip()
    creator_user_ids = [value.strip() for value in creator_user_id.split(",")
                        if value.strip()]
    if creator_enabled:
        settings = load()
        if not (str(args.get("bot_token") or "").strip()
                or settings.get("bot_token")):
            raise EngineError("Save the authorized bot token first.",
                              "follow_me_bot_not_configured")
        if (not creator_channel_id.isdigit() or not creator_user_ids
                or any(not value.isdigit() for value in creator_user_ids)):
            raise EngineError(
                "Creator routing needs a numeric voice channel ID and user ID(s).",
                "bad_input")

    value = engine.controller.configure_follow_me(
        str(args.get("bot_id") or ""),
        str(args.get("bot_token") or ""),
        str(args.get("client_secret") or ""),
        str(args.get("master_id") or ""),
        bool(args.get("enabled")),
        args.get("target_ids") or [],
        creator_channel_id,
        creator_user_id,
        creator_enabled)
    value["oauth_url"] = ""
    bot_id = str(value.get("bot_id") or "")
    if bot_id:
        from urllib.parse import urlencode
        value["oauth_url"] = "https://discord.com/oauth2/authorize?" + urlencode({
            "client_id": bot_id,
            "scope": "bot applications.commands",
            "permissions": "17825832",
        })
    return value


def cmd_follow_me_action(engine, args: dict) -> dict:
    action = str(args.get("action") or "").strip().lower()
    if action not in ("join", "leave", "mute", "unmute",
                      "deaf", "undeaf", "copy"):
        raise EngineError("Unknown Follow Me action.", "bad_follow_me_action")
    LOOP.submit(engine.controller.follow_me_action(
        action, str(args.get("master_id") or "")))
    return {"message": "Follow Me action sent."}


def cmd_follow_me_toggle(engine, args: dict) -> dict:
    from .follow_me import load, public, save
    settings = load()
    enabled = not bool(settings.get("enabled", False))
    save(
        str(settings.get("bot_id") or ""),
        str(settings.get("bot_token") or ""),
        str(settings.get("client_secret") or ""),
        str(settings.get("master_id") or ""),
        enabled,
        settings.get("target_ids") or [])
    if enabled:
        LOOP.submit(engine.controller.start_follow_me(
            str(settings.get("master_id") or "")))
    else:
        LOOP.submit(engine.controller.stop_follow_me())
    value = public()
    value["enabled"] = enabled
    value["running"] = enabled
    return value


# ----------------------------------------------------------------------
# playback
# ----------------------------------------------------------------------
def cmd_playback_play(engine, args: dict) -> dict:
    path = _str(args, "path").strip()
    if not path:
        raise EngineError("Pick an audio file first.", "bad_input")
    ids = _ids(args) or None
    engine.controller.play_song(ids, path,
                                _num(args, "volume", 1.0),
                                _num(args, "boost", 1.0),
                                _flag(args, "loop"),
                                _flag(args, "restart"),
                                _flag(args, "one_per_channel"))
    return {"message": "Playing."}


def cmd_playback_playlist(engine, args: dict) -> dict:
    url = _str(args, "url").strip()
    if not url.startswith(("http://", "https://")):
        raise EngineError("Paste a playlist link first.", "bad_input")
    ids = _ids(args)
    if not ids:
        raise EngineError("Select at least one account.", "no_selection")
    engine.controller.play_playlist(
        ids, url, _flag(args, "loop"),
        _num(args, "volume", 1.0), _num(args, "boost", 1.0))
    return {"message": "Preparing playlist…"}


def cmd_playback_stop(engine, args: dict) -> dict:
    engine.controller.stop_audio(_ids(args) or None)
    return {"message": "Stopped."}


def cmd_playback_move(engine, args: dict) -> dict:
    acc_id = _need_id(args)
    engine.controller.move_playback(acc_id,
                                    _str(args, "guild_id"),
                                    _str(args, "channel_id"))
    return {"message": "Moving the music to that account."}


def cmd_playback_volume(engine, args: dict) -> dict:
    engine.controller.set_playback_volume(_num(args, "value", 1.0),
                                          _ids(args) or None)
    return {}


def cmd_playback_loop(engine, args: dict) -> dict:
    engine.controller.set_playback_loop(_flag(args, "value"),
                                        _ids(args) or None)
    return {}


def cmd_playback_boost(engine, args: dict) -> dict:
    engine.controller.set_playback_boost(_num(args, "value", 1.0),
                                         _ids(args) or None)
    return {}


def cmd_playback_seek(engine, args: dict) -> dict:
    if "position" in args:
        engine.controller.seek_to(_num(args, "position"),
                                  _ids(args) or None)
    else:
        engine.controller.seek_relative(_num(args, "delta"),
                                        _ids(args) or None)
    return {}


def cmd_playback_tracks(engine, args: dict) -> dict:
    """Per-account music: one file, volume, boost and loop per account."""
    raw = args.get("tracks")
    if not isinstance(raw, list) or not raw:
        raise EngineError("Add at least one account track first.",
                          "no_selection")
    tracks = []
    for item in raw:
        if not isinstance(item, dict):
            continue
        # Account ids are opaque strings from accounts.json - they are not
        # Discord snowflakes, so they must not be run through parse_id.
        acc_id = str(item.get("id") or "").strip()
        path = str(item.get("path") or "").strip()
        if not acc_id or not path:
            continue
        if (not path.startswith(("http://", "https://"))
                and not os.path.isfile(path)):
            raise EngineError(
                f"The music file for {acc_id} no longer exists on disk.",
                "route_sound_missing")
        tracks.append({
            "id": acc_id,
            "path": path,
            "volume": max(0.0, float(item.get("volume", 1.0) or 1.0)),
            "boost": max(0.0, float(item.get("boost", 1.0) or 1.0)),
            "loop": bool(item.get("loop")),
        })
    if not tracks:
        raise EngineError("No usable account track was given.", "bad_input")
    count = engine.controller.play_tracks(tracks)
    return {"count": count,
            "message": f"Playing on {count} account(s)…"}


def cmd_playback_trackLevel(engine, args: dict) -> dict:
    acc_id = _need_id(args)
    engine.controller.set_track_levels(acc_id,
                                       _num(args, "volume", 1.0),
                                       _num(args, "boost", 1.0))
    return {}


def cmd_playback_status(engine, args: dict) -> dict:
    return engine.snapshot()["playback"]


# ----------------------------------------------------------------------
# live listen
# ----------------------------------------------------------------------
def cmd_listen_start(engine, args: dict) -> dict:
    return {"message": engine.listen.start(_need_id(args))}


def cmd_listen_stop(engine, args: dict) -> dict:
    engine.listen.stop()
    return {"message": "Stopped listening."}


def cmd_listen_toggle(engine, args: dict) -> dict:
    return {"message": engine.listen.toggle(_need_id(args))}


def cmd_listen_status(engine, args: dict) -> dict:
    return engine.listen.status()


def cmd_listen_gain(engine, args: dict) -> dict:
    volume = args.get("volume")
    boost = args.get("boost")
    engine.listen.set_gain(None if volume is None else int(_num(args, "volume")),
                           None if boost is None else int(_num(args, "boost")))
    return {"gain": engine.listen.gain()}


def cmd_listen_member(engine, args: dict) -> dict:
    user_id = _str(args, "user_id").strip()
    if not user_id:
        raise EngineError("No member given.", "bad_input")
    return {"message": engine.listen.toggle_member_mute(user_id)}


def cmd_listen_record(engine, args: dict) -> dict:
    seconds = _num(args, "seconds", 10.0)
    path = engine.listen.record(seconds)
    if not path:
        return {"ok": False, "message": engine.listen.message}
    return {"ok": True, "path": path,
            "message": f"Saving {int(seconds)}s…"}


def cmd_listen_tone(engine, args: dict) -> dict:
    engine.listen.test_tone()
    return {"message": "Playing a test tone…"}


# ----------------------------------------------------------------------
# servers
# ----------------------------------------------------------------------
def cmd_guilds_of(engine, args: dict) -> dict:
    return {"guilds": guilds.guilds_of(engine.controller, _need_id(args))}


def cmd_guilds_leave(engine, args: dict) -> dict:
    return guilds.leave(engine.controller, _need_ids(args),
                        _str(args, "guild_id"))


def cmd_guilds_assets(engine, args: dict) -> dict:
    """Servers with their custom emojis and stickers, for "Copy Me".

    The account list is optional: with none ticked every connected account
    is asked, which is what "all of them" means on that page.
    """
    return {"guilds": guilds.guild_assets(engine.controller, _ids(args),
                                          _str(args, "guild_id"))}


def cmd_guilds_asset_targets(engine, args: dict) -> dict:
    return {"guilds": guilds.asset_targets(engine.controller, _need_id(args))}


def cmd_guilds_asset_upload(engine, args: dict) -> dict:
    return guilds.upload_asset(
        engine.controller,
        _need_id(args),
        _str(args, "guild_id"),
        _str(args, "source"),
        _str(args, "kind"),
        _str(args, "name"))


# ----------------------------------------------------------------------
# friends and presence
# ----------------------------------------------------------------------
def cmd_friends_list(engine, args: dict) -> dict:
    return {"friends": social.list_friends(engine.controller, _need_id(args))}


def cmd_friends_add(engine, args: dict) -> dict:
    return social.add_friend(engine.controller, _need_ids(args),
                             _str(args, "user"))


def cmd_friends_remove(engine, args: dict) -> dict:
    return social.remove_friend(engine.controller, _need_id(args),
                                _str(args, "user_id"))


def cmd_friends_remove_all(engine, args: dict) -> dict:
    ids = _ids(args)
    if not ids:
        raise EngineError("Tick at least one account first.", "no_selection")
    return social.remove_friends(engine.controller, ids,
                                 _str(args, "user_id"))


def cmd_presence_set(engine, args: dict) -> dict:
    return social.set_status(engine.controller, _need_ids(args),
                             _str(args, "status"))


# ----------------------------------------------------------------------
# direct messages
# ----------------------------------------------------------------------
def cmd_dm_list(engine, args: dict) -> dict:
    return {"dms": direct.list_dms(engine.controller, _need_id(args))}


def cmd_dm_messages(engine, args: dict) -> dict:
    return {"messages": direct.messages(engine.controller, _need_id(args),
                                        _str(args, "channel_id"),
                                        int(_num(args, "limit", 50)))}


def cmd_dm_send(engine, args: dict) -> dict:
    return direct.send(engine.controller, _need_id(args),
                       _str(args, "channel_id"), _str(args, "text"))


def cmd_dm_open(engine, args: dict) -> dict:
    return direct.open_dm(engine.controller, _need_id(args),
                          _str(args, "user_id"))


def cmd_dm_upload(engine, args: dict) -> dict:
    return direct.upload(engine.controller, _need_id(args),
                         _str(args, "channel_id"), _str(args, "path"),
                         _str(args, "text"))


def cmd_dm_spam(engine, args: dict) -> dict:
    targets = args.get("targets")
    if targets is None:
        targets = _str(args, "target")
    if isinstance(targets, (str, int)):
        targets = [targets]
    tokens = []
    for item in targets or []:
        for part in str(item or "").replace(";", ",").split(","):
            part = part.strip()
            if part:
                tokens.append(part)
    return direct.start_spam_dm(
        engine.controller, _need_ids(args), tokens,
        _str(args, "text"), _num(args, "delay", 1.5),
        int(_num(args, "repeat", 0)))


def cmd_dm_spam_stop(engine, args: dict) -> dict:
    return direct.stop_spam_dm(engine.controller)


def cmd_dm_spam_status(engine, args: dict) -> dict:
    return direct.spam_dm_status(engine.controller)


# ----------------------------------------------------------------------
# mini discord
# ----------------------------------------------------------------------
def cmd_chat_channels(engine, args: dict) -> dict:
    kinds = args.get("kinds")
    if isinstance(kinds, str):
        kinds = [kinds]
    return {"channels": engine.chat.channels(_need_id(args),
                                             _str(args, "guild_id"),
                                             list(kinds) if kinds else None)}


def cmd_chat_preview(engine, args: dict) -> dict:
    """The last few messages of a channel, with whatever is already on them."""
    return {"messages": engine.chat.preview(_need_id(args),
                                            _str(args, "guild_id"),
                                            _str(args, "channel_id"),
                                            int(_num(args, "limit", 30)))}


def cmd_voice_members(engine, args: dict) -> dict:
    """Who is in a voice channel, before anyone is sent into it."""
    return guilds.voice_members(engine.controller,
                                _str(args, "id") or _str(args, "account_id"),
                                _str(args, "guild_id"),
                                _str(args, "channel_id"))


def cmd_chat_emojis(engine, args: dict) -> dict:
    return {"emojis": engine.chat.emojis(_need_id(args),
                                         _str(args, "guild_id"))}


def cmd_chat_members(engine, args: dict) -> dict:
    return {"members": engine.chat.members(_need_id(args),
                                           _str(args, "guild_id"),
                                           _str(args, "query"),
                                           int(_num(args, "limit", 10)))}


def cmd_chat_watch(engine, args: dict) -> dict:
    return engine.chat.watch(_need_id(args),
                             _str(args, "guild_id"),
                             _str(args, "channel_id"),
                             _str(args, "guild_name"),
                             _str(args, "channel_name"))


def cmd_chat_unwatch(engine, args: dict) -> dict:
    return engine.chat.unwatch()


def cmd_chat_send(engine, args: dict) -> dict:
    return engine.chat.send(_str(args, "text"), _str(args, "reply_to"))


def cmd_chat_upload(engine, args: dict) -> dict:
    return engine.chat.upload(
        _str(args, "path"), _str(args, "text"), _str(args, "reply_to"))


def cmd_chat_message(engine, args: dict) -> dict:
    """One message, read from its id - how a pasted link becomes a message.

    The shaped message travels under ``message_data`` rather than ``message``,
    so it can never be mistaken for the one-line status other commands return
    under that name.
    """
    return {"message_data": engine.chat.fetch_message(_need_id(args),
                                                      _str(args, "guild_id"),
                                                      _str(args, "channel_id"),
                                                      _str(args, "message_id"))}


def cmd_chat_edit(engine, args: dict) -> dict:
    message_id = _str(args, "message_id").strip()
    if not message_id:
        raise EngineError("No message given.", "bad_input")
    return engine.chat.edit(message_id, _str(args, "text"))


def cmd_chat_delete(engine, args: dict) -> dict:
    message_id = _str(args, "message_id").strip()
    if not message_id:
        raise EngineError("No message given.", "bad_input")
    return engine.chat.delete(message_id)


def cmd_chat_react(engine, args: dict) -> dict:
    message_id = _str(args, "message_id").strip()
    if not message_id:
        raise EngineError("No message given.", "bad_input")
    return engine.chat.react(message_id, _str(args, "emoji"))


def cmd_messages_react(engine, args: dict) -> dict:
    return engine.chat.react_many(
        _need_ids(args),
        parse_id(_str(args, "guild_id")),
        parse_id(_str(args, "channel_id")),
        parse_id(_str(args, "message_id")),
        _str(args, "emoji"))


# ----------------------------------------------------------------------
# captcha
# ----------------------------------------------------------------------
def cmd_captcha_solve(engine, args: dict) -> dict:
    request_id = _str(args, "id").strip()
    key = _str(args, "key").strip()
    if not request_id:
        raise EngineError("No challenge given.", "bad_input")
    try:
        return engine.captcha.submit(request_id, key)
    except ValueError as exc:
        raise EngineError(str(exc), "bad_input")


def cmd_captcha_cancel(engine, args: dict) -> dict:
    return engine.captcha.cancel(_str(args, "id").strip())


# ----------------------------------------------------------------------
COMMANDS = {
    "hello": cmd_hello,
    "ping": cmd_ping,
    "state": cmd_state,

    "accounts.list": cmd_accounts_list,
    "accounts.get": cmd_accounts_get,
    "accounts.add": cmd_accounts_add,
    "accounts.update": cmd_accounts_update,
    "accounts.remove": cmd_accounts_remove,
    "accounts.connect": cmd_accounts_connect,
    "accounts.disconnect": cmd_accounts_disconnect,
    "accounts.connectAll": cmd_accounts_connect_all,
    "accounts.disconnectAll": cmd_accounts_disconnect_all,
    "accounts.import": cmd_accounts_import,
    "accounts.export": cmd_accounts_export,

    "invites.resolve": cmd_invites_resolve,
    "invites.join": cmd_invites_join,

    "guilds.list": cmd_guilds_list,
    "channels.voice": cmd_channels_voice,
    "channels.search": cmd_channels_search,

    "voice.join": cmd_voice_join,
    "voice.members": cmd_voice_members,
    "voice.leave": cmd_voice_leave,
    "voice.state": cmd_voice_state,
    "voice.move": cmd_voice_move,
    "voice.moveAll": cmd_voice_move_all,
    "voice.ghost": cmd_voice_ghost,
    "voice.route": cmd_voice_route,
    "voice.routeStop": cmd_voice_route_stop,
    "followMe.config": cmd_follow_me_config,
    "followMe.action": cmd_follow_me_action,
    "followMe.toggle": cmd_follow_me_toggle,

    "playback.play": cmd_playback_play,
    "playback.playlist": cmd_playback_playlist,
    "playback.move": cmd_playback_move,
    "playback.stop": cmd_playback_stop,
    "playback.volume": cmd_playback_volume,
    "playback.loop": cmd_playback_loop,
    "playback.boost": cmd_playback_boost,
    "playback.seek": cmd_playback_seek,
    "playback.tracks": cmd_playback_tracks,
    "playback.trackLevel": cmd_playback_trackLevel,

    "friends.list": cmd_friends_list,
    "friends.add": cmd_friends_add,
    "friends.remove": cmd_friends_remove,
    "friends.removeAll": cmd_friends_remove_all,
    "presence.set": cmd_presence_set,

    "dm.list": cmd_dm_list,
    "dm.messages": cmd_dm_messages,
    "dm.send": cmd_dm_send,
    "dm.open": cmd_dm_open,
    "dm.upload": cmd_dm_upload,
    "dm.spam": cmd_dm_spam,
    "dm.spamStop": cmd_dm_spam_stop,
    "dm.spamStatus": cmd_dm_spam_status,
    "playback.status": cmd_playback_status,

    "listen.start": cmd_listen_start,
    "listen.stop": cmd_listen_stop,
    "listen.toggle": cmd_listen_toggle,
    "listen.status": cmd_listen_status,
    "listen.gain": cmd_listen_gain,
    "listen.member": cmd_listen_member,
    "listen.record": cmd_listen_record,
    "listen.tone": cmd_listen_tone,

    "guilds.of": cmd_guilds_of,
    "guilds.leave": cmd_guilds_leave,
    "guilds.assets": cmd_guilds_assets,
    "guilds.assetTargets": cmd_guilds_asset_targets,
    "guilds.assetUpload": cmd_guilds_asset_upload,

    "chat.channels": cmd_chat_channels,
    "chat.preview": cmd_chat_preview,
    "chat.emojis": cmd_chat_emojis,
    "chat.members": cmd_chat_members,
    "chat.watch": cmd_chat_watch,
    "chat.unwatch": cmd_chat_unwatch,
    "chat.send": cmd_chat_send,
    "chat.upload": cmd_chat_upload,
    "chat.message": cmd_chat_message,
    "chat.edit": cmd_chat_edit,
    "chat.delete": cmd_chat_delete,
    "chat.react": cmd_chat_react,
    "messages.react": cmd_messages_react,

    "captcha.solve": cmd_captcha_solve,
    "captcha.cancel": cmd_captcha_cancel,
}
