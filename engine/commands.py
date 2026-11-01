"""Every verb the desktop app can call, in one table.

A command does as little as possible: check the arguments, call the module
that owns the feature, return something JSON-shaped.  Anything slow (a join, a
lookup) is started and then reported through the state events, so the caller
never waits on the pipe.
"""

from __future__ import annotations

from . import guilds, invites
from .accounts import parse_id
from .errors import EngineError
from .log import info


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
    return {"channels": guilds.voice_channels(engine.controller, guild_id)}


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


def cmd_voice_route(engine, args: dict) -> dict:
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
                                _flag(args, "restart"))
    return {"message": "Playing."}


def cmd_playback_stop(engine, args: dict) -> dict:
    engine.controller.stop_audio(_ids(args) or None)
    return {"message": "Stopped."}


def cmd_playback_volume(engine, args: dict) -> dict:
    engine.controller.set_playback_volume(_num(args, "value", 1.0),
                                          _ids(args) or None)
    return {}


def cmd_playback_boost(engine, args: dict) -> dict:
    engine.controller.set_playback_boost(_num(args, "value", 1.0),
                                         _ids(args) or None)
    return {}


def cmd_playback_seek(engine, args: dict) -> dict:
    engine.controller.seek_relative(_num(args, "delta"),
                                    _ids(args) or None)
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


def cmd_chat_watch(engine, args: dict) -> dict:
    return engine.chat.watch(_need_id(args),
                             _str(args, "guild_id"),
                             _str(args, "channel_id"),
                             _str(args, "guild_name"),
                             _str(args, "channel_name"))


def cmd_chat_unwatch(engine, args: dict) -> dict:
    return engine.chat.unwatch()


def cmd_chat_send(engine, args: dict) -> dict:
    return engine.chat.send(_str(args, "text"))


def cmd_chat_upload(engine, args: dict) -> dict:
    return engine.chat.upload(_str(args, "path"), _str(args, "text"))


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
    "voice.route": cmd_voice_route,

    "playback.play": cmd_playback_play,
    "playback.stop": cmd_playback_stop,
    "playback.volume": cmd_playback_volume,
    "playback.boost": cmd_playback_boost,
    "playback.seek": cmd_playback_seek,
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
