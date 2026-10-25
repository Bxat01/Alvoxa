"""Looking things up: which servers an account is in, and which voice channels
exist in them.

Everything here goes through the workers' live discord clients, so it only
sees what the accounts themselves can see.
"""

from __future__ import annotations

from typing import Dict, List

from .errors import EngineError
from .log import info
from .pictures import asset_hash, avatar_hash


def _count(channel, attr: str, default: int = 0) -> int:
    """getattr(channel, attr) as a safe int - Discord hands these back as
    whatever type the gateway felt like using."""
    try:
        return int(getattr(channel, attr, default) or 0)
    except (TypeError, ValueError):
        return default


def known_guilds(controller) -> List[dict]:
    """Every server any account is in, merged and sorted by name."""
    out: Dict[str, str] = controller.known_guilds()
    icons = controller.known_guild_icons()
    return [{"id": gid, "name": name, "icon": icons.get(gid, "")}
            for name, gid in sorted(((n, i) for i, n in out.items()),
                                    key=lambda kv: kv[0].lower())]


def guilds_of(controller, acc_id: str) -> List[dict]:
    """The servers one specific account is in."""
    acc = controller.find(acc_id)
    if acc is None:
        return []
    icons = getattr(acc, "guild_icons", {}) or {}
    return [{"id": gid, "name": name, "icon": icons.get(gid, "")}
            for gid, name in sorted(acc.guilds.items(),
                                    key=lambda kv: kv[1].lower())]


def leave(controller, acc_ids, guild_id: str) -> dict:
    """Make the given accounts leave one server.

    Leaving is not instant and Discord does not always say why it refused, so
    this only starts the work; the result lands in each account's error line.
    """
    from .accounts import parse_id
    gid = parse_id(guild_id)
    if not gid:
        raise EngineError("Pick a server first.", "bad_target")
    ids = [a for a in (acc_ids or []) if controller.find(a) is not None]
    if not ids:
        raise EngineError("Select at least one account.", "no_selection")
    started = controller.leave_guilds(ids, gid)
    info(f"{started} account(s) leaving {gid}")
    return {"count": started,
            "message": f"Leaving with {started} account(s)…"}


def voice_channels(controller, guild_id: str) -> List[dict]:
    """Voice channels in a guild, with the numbers the picker shows."""
    entries = controller.voice_channels(guild_id)
    out: List[dict] = []
    for channel_id, name in entries:
        info = {"id": channel_id, "name": name, "members": 0, "limit": 0}
        # Enrich when one of the accounts can actually see the channel.
        for worker in list(controller.workers.values()):
            bot = worker.bot
            if bot is None:
                continue
            try:
                guild = bot.get_guild(int(guild_id))
            except (TypeError, ValueError):
                continue
            channel = guild.get_channel(int(channel_id)) if guild else None
            if channel is None:
                continue
            info["members"] = len(getattr(channel, "members", []) or [])
            info["limit"] = _count(channel, "user_limit")
            break
        out.append(info)
    return out


def voice_members(controller, acc_id: str, guild_id: str,
                  channel_id: str) -> dict:
    """Who is sitting in one voice channel, so it can be seen before joining.

    Any connected account that can see the channel will do - the numbers are
    the same for all of them - but the account the page is working as is
    tried first.
    """
    if not channel_id:
        raise EngineError("Pick a voice channel first.", "bad_target")

    order = []
    first = controller.worker(acc_id) if acc_id else None
    if first is not None:
        order.append(first)
    for worker in list(controller.workers.values()):
        if worker is not first:
            order.append(worker)

    try:
        cid = int(channel_id)
    except (TypeError, ValueError):
        raise EngineError("That is not a channel id.", "bad_target")
    try:
        gid = int(guild_id) if guild_id else 0
    except (TypeError, ValueError):
        gid = 0

    for worker in order:
        bot = worker.bot
        if bot is None:
            continue
        guilds = []
        if gid:
            guild = bot.get_guild(gid)
            if guild is not None:
                guilds.append(guild)
        else:
            guilds = list(getattr(bot, "guilds", []) or [])
        for guild in guilds:
            channel = guild.get_channel(cid)
            if channel is None:
                continue
            return {
                "guild_id": str(guild.id),
                "guild_name": guild.name or "",
                "channel_id": str(channel.id),
                "channel_name": channel.name or "",
                "limit": _count(channel, "user_limit"),
                "members": [_member(member) for member
                            in list(getattr(channel, "members", []) or [])],
            }

    raise EngineError("That voice channel is not there any more.", "not_found")


def _member(member) -> dict:
    """One voice member, with the picture the window needs."""
    user = getattr(member, "user", member)
    return {
        "id": str(getattr(user, "id", "") or getattr(member, "id", "") or ""),
        "name": str(getattr(member, "display_name", None)
                    or getattr(user, "name", None) or ""),
        "avatar": avatar_hash(user),
        "mute": bool(getattr(member, "mute", False)),
        "deaf": bool(getattr(member, "deaf", False)),
        "self_mute": bool(getattr(member, "self_mute", False)),
        "self_deaf": bool(getattr(member, "self_deaf", False)),
    }


def guild_assets(controller, acc_ids=None, guild_id: str = "") -> List[dict]:
    """The custom emojis and stickers of every server, with download links.

    "Copy Me" needs a picture address it can save, not a Discord object, so
    each entry carries the CDN URL it is fetched from.  One connected account
    is enough to describe a server; the first one that has the server loaded
    wins, which keeps the list free of duplicates when several accounts share
    a guild.
    """
    wanted = set(acc_ids or [])
    found: Dict[str, dict] = {}

    for worker in list(controller.workers.values()):
        acc = getattr(worker, "acc", None)
        if wanted and (acc is None or acc.id not in wanted):
            continue
        bot = worker.bot
        if bot is None:
            continue
        for guild in list(getattr(bot, "guilds", []) or []):
            gid = str(guild.id)
            if guild_id and gid != guild_id:
                continue
            entry = found.get(gid)
            if entry is None:
                entry = {
                    "id": gid,
                    "name": guild.name or "",
                    "icon": asset_hash(getattr(guild, "icon", None)),
                    "emojis": [],
                    "stickers": [],
                }
                found[gid] = entry
            # Another account may already have filled this server in.
            if entry["emojis"] or entry["stickers"]:
                continue
            entry["emojis"] = _emojis_of(guild)
            entry["stickers"] = _stickers_of(guild)

    return sorted(found.values(), key=lambda g: g["name"].lower())


def _emojis_of(guild) -> List[dict]:
    out: List[dict] = []
    for emoji in list(getattr(guild, "emojis", []) or []):
        eid = getattr(emoji, "id", None)
        name = getattr(emoji, "name", None)
        if eid is None or not name:
            continue
        animated = bool(getattr(emoji, "animated", False))
        ext = "gif" if animated else "png"
        out.append({
            "id": str(eid),
            "name": str(name),
            "animated": animated,
            "ext": ext,
            "url": "https://cdn.discordapp.com/emojis/{0}.{1}".format(eid, ext),
        })
    out.sort(key=lambda e: e["name"].lower())
    return out


def _stickers_of(guild) -> List[dict]:
    out: List[dict] = []
    for sticker in list(getattr(guild, "stickers", []) or []):
        sid = getattr(sticker, "id", None)
        name = getattr(sticker, "name", None)
        if sid is None or not name:
            continue
        # 1 png, 2 apng, 3 lottie, 4 gif.  A lottie sticker is JSON rather
        # than a picture, so it is left out instead of saved as a broken file.
        try:
            fmt = int(getattr(getattr(sticker, "format", None), "value", 1) or 1)
        except (TypeError, ValueError):
            fmt = 1
        if fmt == 3:
            continue
        ext = "gif" if fmt == 4 else "png"
        out.append({
            "id": str(sid),
            "name": str(name),
            "ext": ext,
            "url": "https://media.discordapp.net/stickers/{0}.{1}?size=320".format(sid, ext),
        })
    out.sort(key=lambda s: s["name"].lower())
    return out


def search_channels(controller, query: str = "", guild_id: str = "",                    limit: int = 120) -> List[dict]:
    """Find voice channels by name - the server name counts too.

    This is what makes "just type part of the name" work instead of scrolling
    through a combo box holding every channel of every server.
    """
    needle = (query or "").strip().lower()
    wanted = str(guild_id or "").strip()
    found: Dict[str, dict] = {}

    for worker in list(controller.workers.values()):
        bot = worker.bot
        if bot is None:
            continue
        for guild in list(getattr(bot, "guilds", []) or []):
            gid = str(guild.id)
            if wanted and gid != wanted:
                continue
            guild_name = guild.name or ""
            guild_hit = needle in guild_name.lower() if needle else True
            for channel in list(getattr(guild, "voice_channels", []) or []):
                if needle and not guild_hit \
                        and needle not in (channel.name or "").lower():
                    continue
                key = gid + "/" + str(channel.id)
                if key in found:
                    continue
                found[key] = {
                    "guild_id": gid,
                    "guild_name": guild_name,
                    "channel_id": str(channel.id),
                    "channel_name": channel.name,
                    "members": len(getattr(channel, "members", []) or []),
                    "limit": _count(channel, "user_limit"),
                }

    items = list(found.values())
    items.sort(key=lambda c: (c["guild_name"].lower(),
                              c["channel_name"].lower()))
    return items[:max(1, int(limit))]
