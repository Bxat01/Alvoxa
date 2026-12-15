"""The Mini Discord: text channels, messages, and the live feed for one
channel at a time.

A window only ever has one channel open, so the engine only ever watches one.
New messages arrive on the gateway and are dropped straight into the list that
travels with the state snapshot - which means the chat updates through exactly
the same path as everything else, and no page has to poll Discord.

Reading and writing both go through the account's own live client, so the
engine can only ever touch what that account can already see.
"""

from __future__ import annotations

import asyncio
import io
import os
from typing import Dict, List, Optional

from .deps import discord
from .errors import EngineError
from .log import info, warn
from .loop import LOOP
from .pictures import avatar_hash


# How much history a window keeps.  Enough to scroll back a little without
# making every state snapshot heavy.
MAX_MESSAGES = 80
HISTORY_LIMIT = 50

# What Discord lets an ordinary account upload when the server says nothing.
DEFAULT_UPLOAD_LIMIT = 8 * 1024 * 1024


def _human(size: int) -> str:
    """Bytes as something worth reading: "1.4 MB", "820 KB"."""
    if size >= 1024 * 1024:
        return f"{size / (1024.0 * 1024.0):.1f} MB"
    if size >= 1024:
        return f"{size / 1024.0:.0f} KB"
    return f"{size} bytes"


def _guild_limit(guild) -> int:
    """How big a file this server will take.

    Discord gives each server its own ceiling - it goes up as the server
    boosts - and discord.py exposes it, so the window can stop a doomed
    upload before it starts instead of letting it fail at the far end.
    """
    try:
        limit = int(getattr(guild, "filesize_limit", 0) or 0)
    except Exception:
        limit = 0
    return limit if limit > 0 else DEFAULT_UPLOAD_LIMIT


def _short(exc: Exception) -> str:
    """Discord's exception text, trimmed to something that fits a status line."""
    text = str(exc).strip() or exc.__class__.__name__
    return text if len(text) <= 160 else text[:157] + "…"


def _emoji_text(emoji) -> str:
    """A reaction's emoji as something the window can print."""
    name = getattr(emoji, "name", None)
    if name:
        return ":" + str(name) + ":"
    return str(emoji)


def _emoji_markup(emoji) -> str:
    """The emoji exactly as Discord writes it.

    Unicode emoji come back as themselves; custom ones become ``<:name:id>``
    (or ``<a:name:id>`` when they move) so the window can draw the real
    picture instead of the name in colons.
    """
    name = getattr(emoji, "name", None)
    if not name:
        return str(emoji)
    eid = getattr(emoji, "id", None)
    if eid is None:
        return ":" + str(name) + ":"
    head = "a" if bool(getattr(emoji, "animated", False)) else ""
    return "<{0}:{1}:{2}>".format(head, name, eid)


def _reaction_tokens(text: str) -> List[str]:
    """Split the reaction field into one emoji per token.

    The window lets several reactions be queued at once; they are separated
    by spaces or commas.  Custom emoji markup never contains either, so this
    is safe even for ``<:name:123>``.
    """
    import re as _re
    return [token for token in _re.split(r"[\s,]+", (text or "").strip())
            if token]


# How Discord's channel types read on screen.  Anything not listed keeps the
# name Discord gave it.
CHANNEL_TYPES = {
    "text": "text",
    "news": "announcement",
    "voice": "voice",
    "stage": "stage",
    "forum": "forum",
    "media": "media",
    "rules": "rules",
}

# Channels that hold people rather than words.
VOICE_TYPES = ("voice", "stage")


def _channel_type(channel) -> str:
    """text | announcement | voice | stage | forum | media | rules."""
    kind = getattr(channel, "type", None)
    name = getattr(kind, "name", None) or str(kind or "")
    return CHANNEL_TYPES.get(name, name or "text")


def _int(value, default: int = 0) -> int:
    try:
        return int(value)
    except (TypeError, ValueError):
        return default


def _attachment_kind(name: str, content_type: str, url: str) -> str:
    """image | video | audio | file - what the window should draw."""
    blob = ((content_type or "") + " " + (name or "") + " " + (url or "")).lower()
    if (content_type or "").startswith("image/") or blob.endswith(
            (".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp")):
        return "image"
    if (content_type or "").startswith("video/") or blob.endswith(
            (".mp4", ".webm", ".mov", ".mkv")):
        return "video"
    if (content_type or "").startswith("audio/") or blob.endswith(
            (".mp3", ".ogg", ".wav", ".m4a", ".opus", ".flac")):
        return "audio"
    return "file"


def _attachments(message) -> List[dict]:
    """Every file on a message, small enough to print and to draw inline."""
    out: List[dict] = []
    for item in list(getattr(message, "attachments", []) or []):
        name = str(getattr(item, "filename", "") or "")
        url = str(getattr(item, "url", "") or getattr(item, "proxy_url", "") or "")
        ctype = str(getattr(item, "content_type", "") or "")
        out.append({
            "name": name,
            "url": url,
            "content_type": ctype,
            "kind": _attachment_kind(name, ctype, url),
            "size": _int(getattr(item, "size", 0)),
        })
    return out


def _stickers(message) -> List[dict]:
    """Stickers on a message, shaped like an attachment so the window draws
    them with the same code it already uses for pictures."""
    out: List[dict] = []
    for sticker in list(getattr(message, "stickers", []) or []):
        sid = getattr(sticker, "id", None)
        if sid is None:
            continue
        name = str(getattr(sticker, "name", "") or "sticker")
        # 1 png, 2 apng, 3 lottie, 4 gif.  A lottie sticker is JSON, which the
        # window cannot draw, so it is skipped rather than shown as a card.
        try:
            fmt = int(getattr(getattr(sticker, "format", None), "value", 1) or 1)
        except (TypeError, ValueError):
            fmt = 1
        if fmt == 3:
            continue
        ext = "gif" if fmt == 4 else "png"
        out.append({
            "name": name,
            "url": "https://media.discordapp.net/stickers/{0}.{1}?size=320".format(sid, ext),
            "content_type": "image/" + ext,
            "kind": "image",
            "size": 0,
            "sticker": True,
        })
    return out


def _shape(account, message) -> dict:
    """One message, flattened to the handful of fields the window shows."""
    author = getattr(message, "author", None)
    author_id = str(getattr(author, "id", "") or "")
    display = (getattr(author, "display_name", None)
               or getattr(author, "name", None)
               or author_id or "?")
    files = _attachments(message) + _stickers(message)
    ref = getattr(message, "reference", None)
    ref_id = str(getattr(ref, "message_id", "") or "") if ref is not None else ""
    ref_msg = getattr(ref, "resolved", None) if ref is not None else None
    if ref_msg is None:
        ref_msg = getattr(message, "referenced_message", None)
    ref_author_obj = getattr(ref_msg, "author", None) if ref_msg is not None else None
    ref_author = ""
    if ref_author_obj is not None:
        ref_author = str(
            getattr(ref_author_obj, "display_name", None)
            or getattr(ref_author_obj, "name", None)
            or getattr(ref_author_obj, "id", "")
            or "")
    ref_content = str(getattr(ref_msg, "content", "") or "") if ref_msg is not None else ""
    if len(ref_content) > 120:
        ref_content = ref_content[:117] + "..."
    return {
        "id": str(getattr(message, "id", "") or ""),
        "author_id": author_id,
        "author": str(display),
        "author_avatar": avatar_hash(author),
        "self": bool(author_id) and author_id == str(getattr(account, "user_id", "")),
        "content": str(getattr(message, "content", "") or ""),
        "at": _stamp(message),
        "system": bool(getattr(message, "is_system", lambda: False)()),
        "edited": getattr(message, "edited_at", None) is not None,
        "reply_to_id": ref_id,
        "reply_author": ref_author,
        "reply_content": ref_content,
        "attachments": len(files),
        "files": files,
        "reactions": [
            {
                "emoji": _emoji_text(getattr(reaction, "emoji", "")),
                "markup": _emoji_markup(getattr(reaction, "emoji", "")),
                "emoji_id": str(getattr(getattr(reaction, "emoji", None),
                                        "id", "") or ""),
                "emoji_name": str(getattr(getattr(reaction, "emoji", None),
                                          "name", "") or ""),
                "animated": bool(getattr(getattr(reaction, "emoji", None),
                                         "animated", False)),
                "count": int(getattr(reaction, "count", 0) or 0),
                "me": bool(getattr(reaction, "me", False)),
            }
            for reaction in list(getattr(message, "reactions", []) or [])
        ],
    }


def _stamp(message) -> str:
    """When it was sent, as an ISO string - the window formats it."""
    when = getattr(message, "created_at", None)
    try:
        return when.isoformat() if when is not None else ""
    except Exception:
        return ""


class ChatManager:
    def __init__(self, controller, on_change) -> None:
        self.controller = controller
        self.on_change = on_change

        self.acc_id = ""
        self.guild_id = ""
        self.guild_name = ""
        self.channel_id = ""
        self.channel_name = ""

        self.messages: List[dict] = []
        self.error = ""
        self.loading = False
        self._generation = 0

    # ------------------------------------------------------------------
    # per-worker hook
    # ------------------------------------------------------------------
    def attach(self, worker) -> None:
        """Called for every worker the controller creates."""
        worker.message_hooks.append(self._on_message)

    def _on_message(self, account, message) -> None:
        if not self.channel_id or str(account.id) != str(self.acc_id):
            return
        channel = getattr(message, "channel", None)
        if channel is None or str(getattr(channel, "id", "")) != str(self.channel_id):
            return
        self._append(_shape(account, message))
        self._changed()

    def _append(self, shaped: dict) -> None:
        mid = shaped.get("id")
        if mid:
            for existing in self.messages:
                if existing.get("id") == mid:
                    return
        self.messages.append(shaped)
        if len(self.messages) > MAX_MESSAGES:
            del self.messages[:-MAX_MESSAGES]

    # ------------------------------------------------------------------
    # what the window is looking at
    # ------------------------------------------------------------------
    def watch(self, acc_id: str, guild_id: str, channel_id: str,
              guild_name: str = "", channel_name: str = "") -> dict:
        if not acc_id or not channel_id:
            raise EngineError("Pick an account and a channel first.", "bad_input")

        changed = (str(channel_id) != str(self.channel_id)
                   or str(acc_id) != str(self.acc_id))
        self.acc_id = str(acc_id)
        self.guild_id = str(guild_id or "")
        self.guild_name = guild_name or ""
        self.channel_id = str(channel_id)
        self.channel_name = channel_name or ""
        self.error = ""
        self.loading = changed
        if changed:
            self.messages = []
        self._generation += 1
        generation = self._generation
        selected_acc_id = self.acc_id
        selected_guild_id = self.guild_id
        selected_channel_id = self.channel_id
        self._changed()
        LOOP.submit(self._load(
            generation, selected_acc_id, selected_guild_id, selected_channel_id))
        info(f"chat watching {self.channel_name or self.channel_id}")
        return self.status()

    def unwatch(self) -> dict:
        self._generation += 1
        self.acc_id = ""
        self.guild_id = ""
        self.guild_name = ""
        self.channel_id = ""
        self.channel_name = ""
        self.messages = []
        self.error = ""
        self.loading = False
        self._changed()
        return {"message": "Closed."}

    async def _load(self, generation: int, acc_id: str, guild_id: str,
                    channel_id: str) -> None:
        worker = self.controller.worker(acc_id)
        channel = self._channel(worker, guild_id, channel_id)
        if channel is None:
            if generation == self._generation:
                self.loading = False
                self.error = ("That account is not connected, or the channel "
                              "is not there any more.")
                self._changed()
            return

        try:
            collected: List[dict] = []
            async for message in channel.history(limit=HISTORY_LIMIT):
                collected.append(_shape(worker.acc, message))
            collected.reverse()
        except Exception as exc:
            if generation == self._generation:
                self.loading = False
                self.error = f"Could not read the channel: {exc}"
                self._changed()
            warn(f"chat history {self.channel_id}: {exc}")
            return

        if generation != self._generation:
            return
        self.messages = collected[-MAX_MESSAGES:]
        self.error = ""
        self.loading = False
        self._changed()

    # ------------------------------------------------------------------
    # one message, by its id
    # ------------------------------------------------------------------
    def fetch_message(self, acc_id: str, guild_id: str, channel_id: str,
                      message_id: str) -> dict:
        """Read one message, which is what a pasted link really is.

        The channel does not have to be open: a link names the channel and
        the message, and the account only has to be able to see them.
        """
        if not acc_id:
            raise EngineError("Pick an account first.", "bad_input")
        if not channel_id or not message_id:
            raise EngineError("Paste a message link first.", "bad_input")
        worker = self.controller.worker(acc_id)
        if worker is None or worker.bot is None:
            raise EngineError("That account is not connected.", "offline")
        return LOOP.run(
            self._fetch_message(worker, guild_id, channel_id, message_id), 20.0)

    async def _fetch_message(self, worker, guild_id: str, channel_id: str,
                             message_id: str) -> dict:
        try:
            cid = int(channel_id)
            mid = int(message_id)
        except (TypeError, ValueError):
            raise EngineError("That is not a message id.", "bad_target")

        bot = worker.bot
        channel = None
        if guild_id:
            try:
                guild = bot.get_guild(int(guild_id))
            except (TypeError, ValueError):
                guild = None
            if guild is not None:
                channel = guild.get_channel(cid)
        if channel is None:
            channel = bot.get_channel(cid)
        if channel is None:
            for guild in list(getattr(bot, "guilds", []) or []):
                found = guild.get_channel(cid)
                if found is not None:
                    channel = found
                    break
        if channel is None:
            raise EngineError("That channel is not one this account can see.",
                              "not_found")

        try:
            message = await channel.fetch_message(mid)
        except Exception as exc:
            raise EngineError("That message could not be read: " + _short(exc),
                              "not_found")
        return _shape(worker.acc, message)

    # ------------------------------------------------------------------
    # channels of a server
    # ------------------------------------------------------------------
    def channels(self, acc_id: str, guild_id: str,
                 kinds: Optional[List[str]] = None) -> List[dict]:
        if not acc_id or not guild_id:
            raise EngineError("Pick an account and a server first.", "bad_input")
        worker = self.controller.worker(acc_id)
        if worker is None or worker.bot is None:
            raise EngineError("That account is not connected.", "offline")
        return LOOP.run(self._guild_channels(worker, guild_id, kinds), 20.0)

    @staticmethod
    def _permissions(channel, guild) -> dict:
        """What this account may do in that channel.

        A channel it cannot even see is still listed - the window decides
        whether to hide it, and says so with a lock when it shows it.
        """
        me = getattr(guild, "me", None)
        if me is None:
            return {"view": True, "send": True, "connect": True}
        try:
            perms = channel.permissions_for(me)
            return {
                "view": bool(getattr(perms, "view_channel", True)),
                "send": bool(getattr(perms, "send_messages", True)),
                "connect": bool(getattr(perms, "connect", True)),
            }
        except Exception:
            return {"view": True, "send": True, "connect": True}

    @staticmethod
    def _member_preview(channel, limit: int = 10) -> List[dict]:
        """Who is sitting in a voice channel, for the list and the panel."""
        out: List[dict] = []
        for member in list(getattr(channel, "members", []) or [])[:limit]:
            user = getattr(member, "user", member)
            out.append({
                "id": str(getattr(user, "id", "") or ""),
                "name": str(getattr(member, "display_name", None)
                            or getattr(user, "name", None) or ""),
                "avatar": avatar_hash(user),
            })
        return out

    async def _guild_channels(self, worker, guild_id: str,
                              kinds: Optional[List[str]] = None) -> List[dict]:
        try:
            guild = worker.bot.get_guild(int(guild_id))
        except (TypeError, ValueError):
            guild = None
        if guild is None:
            raise EngineError("That account is not in this server.", "not_found")

        wanted = set(kinds or [])

        out: List[dict] = []
        for channel in list(getattr(guild, "channels", []) or []):
            kind = _channel_type(channel)
            if kind in ("category", "category_channel", ""):
                continue
            if wanted and kind not in wanted:
                continue

            category = getattr(channel, "category", None)
            category_name = getattr(category, "name", "") or ""
            category_position = -1
            if category is not None:
                category_position = _int(getattr(category, "position", 0), -1)

            members = 0
            limit = 0
            preview: List[dict] = []
            if kind in VOICE_TYPES:
                preview = self._member_preview(channel)
                members = len(list(getattr(channel, "members", []) or []))
                limit = _int(getattr(channel, "user_limit", 0))

            rights = self._permissions(channel, guild)

            out.append({
                "id": str(channel.id),
                "name": channel.name or "",
                "type": kind,
                "topic": (getattr(channel, "topic", "") or "")[:200],
                "category": category_name,
                "category_id": str(getattr(category, "id", "") or ""),
                "category_position": category_position,
                "position": _int(getattr(channel, "position", 0)),
                "nsfw": bool(getattr(channel, "nsfw", False)),
                "members": members,
                "limit": limit,
                "preview": preview,
                "can_view": rights["view"],
                "can_send": rights["send"],
                "can_connect": rights["connect"],
                "openable": kind in ("text", "announcement") or kind in VOICE_TYPES,
                "joinable": kind in VOICE_TYPES,
            })

        # Discord's sidebar: uncategorised channels sit at the very top, then
        # each category in its own position order, then the channels inside
        # it in their position order.  Grouping on the id (not the name)
        # keeps two categories that share a name from being merged.
        out.sort(key=lambda c: (
            0 if not c.get("category_id") else 1,
            c.get("category_position", -1) if c.get("category_id") else 0,
            c.get("position", 0),
            c["name"].lower(),
        ))
        return out

    def preview(self, acc_id: str, guild_id: str, channel_id: str,
                limit: int = 30) -> List[dict]:
        """Recent messages of a channel without opening it for reading.

        The Reactions page needs to see what is already on a message - and
        which of those reactions are custom - so it asks for the last few
        messages of a channel it is not watching.
        """
        if not acc_id or not channel_id:
            raise EngineError("Pick an account and a channel first.", "bad_input")
        worker = self.controller.worker(acc_id)
        if worker is None or worker.bot is None:
            raise EngineError("That account is not connected.", "offline")
        return LOOP.run(self._preview(worker, guild_id, channel_id, limit), 20.0)

    async def _preview(self, worker, guild_id: str, channel_id: str,
                       limit: int) -> List[dict]:
        channel = self._find_channel(worker, guild_id, channel_id)
        if channel is None:
            raise EngineError("That account cannot see that channel.", "not_found")
        collected: List[dict] = []
        async for message in channel.history(limit=max(1, min(int(limit), 60))):
            collected.append(_shape(worker.acc, message))
        collected.reverse()
        return collected

    def members(self, acc_id: str, guild_id: str, query: str = "",
                limit: int = 10) -> List[dict]:
        """People of a server, for the @ mention picker in the composer.

        The local member cache of a big server only holds the people who have
        spoken recently, so a search is asked of Discord itself; when that is
        not possible the cache is filtered instead of answering "nobody".
        """
        if not acc_id or not guild_id:
            raise EngineError("Pick an account and a server first.", "bad_input")
        worker = self.controller.worker(acc_id)
        bot = getattr(worker, "bot", None) if worker is not None else None
        if bot is None:
            raise EngineError("That account is not connected.", "offline")
        try:
            guild = bot.get_guild(int(guild_id))
        except (TypeError, ValueError):
            guild = None
        if guild is None:
            raise EngineError("That account is not in this server.", "not_found")

        async def run():
            needle = (query or "").strip().lower()
            found = []
            if needle:
                try:
                    found = list(await guild.query_members(
                        query=needle, limit=max(1, min(int(limit), 25))))
                except Exception:
                    found = []
            if not found:
                base = list(getattr(guild, "members", []) or [])
                found = [member for member in base
                         if not needle
                         or needle in str(getattr(member, "name", "")).lower()
                         or needle in str(getattr(member, "display_name", "")
                                          or "").lower()]
            found = found[:max(1, min(int(limit), 25))]
            rows = []
            for member in found:
                rows.append({
                    "id": str(getattr(member, "id", "")),
                    "name": str(getattr(member, "display_name", None)
                                or getattr(member, "name", "") or ""),
                    "tag": str(getattr(member, "name", "") or ""),
                    "avatar": avatar_hash(member),
                    "bot": bool(getattr(member, "bot", False)),
                })
            return rows

        return LOOP.run(run(), 20.0)

    def emojis(self, acc_id: str, guild_id: str) -> List[dict]:
        if not acc_id or not guild_id:
            raise EngineError("Pick an account and a server first.", "bad_input")
        worker = self.controller.worker(acc_id)
        if worker is None or worker.bot is None:
            raise EngineError("That account is not connected.", "offline")
        try:
            guild = worker.bot.get_guild(int(guild_id))
        except (TypeError, ValueError):
            guild = None
        if guild is None:
            raise EngineError("That account is not in this server.", "not_found")

        out: List[dict] = []
        for emoji in list(getattr(guild, "emojis", []) or []):
            eid = getattr(emoji, "id", None)
            name = getattr(emoji, "name", None)
            if eid is None or not name:
                continue
            animated = bool(getattr(emoji, "animated", False))
            out.append({
                "id": str(eid),
                "name": str(name),
                "animated": animated,
                "markup": _emoji_markup(emoji),
            })
        out.sort(key=lambda e: e["name"].lower())
        return out

    # ------------------------------------------------------------------
    # writing
    # ------------------------------------------------------------------
    def _make_reference(self, reply_to: str, channel_id: str):
        rid = (reply_to or "").strip()
        if not rid:
            return None
        try:
            mid = int(rid)
            cid = int(channel_id) if channel_id else None
            return discord.MessageReference(
                message_id=mid, channel_id=cid, fail_if_not_exists=False)
        except Exception:
            return None

    def send(self, text: str, reply_to: str = "") -> dict:
        text = (text or "").strip()
        if not text:
            raise EngineError("Type something first.", "bad_input")
        self._require_channel()
        acc_id = self.acc_id
        guild_id = self.guild_id
        channel_id = self.channel_id
        LOOP.submit(self._send(acc_id, guild_id, channel_id, text, reply_to or ""))
        return {"message": "Sent."}

    async def _send(self, acc_id: str, guild_id: str, channel_id: str,
                    text: str, reply_to: str = "") -> None:
        worker = self.controller.worker(acc_id)
        channel = None
        if worker is not None and worker.bot is not None and channel_id:
            try:
                channel = worker.bot.get_channel(int(channel_id))
            except (TypeError, ValueError):
                channel = None
        if channel is None:
            self.error = "That channel is not open any more."
            self._changed()
            return
        try:
            ref = self._make_reference(reply_to, channel_id)
            if ref is not None:
                message = await channel.send(text, reference=ref)
            else:
                message = await channel.send(text)
            if self.channel_id == channel_id and self.guild_id == guild_id:
                self._append(_shape(worker.acc, message))
                self.error = ""
        except Exception as exc:
            self.error = f"Could not send: {exc}"
            warn(f"chat send {channel_id}: {exc}")
        self._changed()

    def upload(self, path: str, text: str = "", reply_to: str = "") -> dict:
        """Send a file - a picture, a clip, anything - with an optional note."""
        target = (path or "").strip()
        if not target:
            raise EngineError("Pick a file first.", "bad_input")
        if not os.path.isfile(target):
            raise EngineError("That file is not there any more.", "bad_input")

        self._require_channel()
        limit = self.upload_limit()
        try:
            size = os.path.getsize(target)
        except OSError:
            size = 0
        if size > limit:
            raise EngineError(
                "That file is " + _human(size) + " and this server takes up to "
                + _human(limit) + ".", "too_big")

        self.error = ""
        acc_id = self.acc_id
        guild_id = self.guild_id
        channel_id = self.channel_id
        LOOP.submit(self._upload(
            acc_id, guild_id, channel_id, target, text or "", reply_to or ""))
        return {"message": "Uploading " + os.path.basename(target) + "…"}

    async def _upload(self, acc_id: str, guild_id: str, channel_id: str,
                      path: str, text: str, reply_to: str = "") -> None:
        worker = self.controller.worker(acc_id)
        channel = None
        if worker is not None and worker.bot is not None and channel_id:
            try:
                channel = worker.bot.get_channel(int(channel_id))
            except (TypeError, ValueError):
                channel = None
        if channel is None:
            self.error = "That channel is not open any more."
            self._changed()
            return
        try:
            with open(path, "rb") as handle:
                data = handle.read()
        except Exception as exc:
            self.error = f"Could not read that file: {exc}"
            self._changed()
            return
        try:
            # A file object built from the bytes keeps the send off the event
            # loop's blocking path, where handing over a path would read it
            # there.
            file = discord.File(io.BytesIO(data), filename=os.path.basename(path))
            ref = self._make_reference(reply_to, channel_id)
            if ref is not None:
                message = await channel.send(
                    content=(text.strip() or None), file=file, reference=ref)
            else:
                message = await channel.send(
                    content=(text.strip() or None), file=file)
            if self.channel_id == channel_id and self.guild_id == guild_id:
                self._append(_shape(worker.acc, message))
                self.error = ""
        except Exception as exc:
            self.error = f"Could not upload: {_short(exc)}"
            warn(f"chat upload {channel_id}: {exc}")
        self._changed()

    def edit(self, message_id: str, text: str) -> dict:
        text = (text or "").strip()
        if not text:
            raise EngineError("A message cannot be emptied.", "bad_input")
        self._require_channel()
        LOOP.submit(self._act(message_id, "edit", text))
        return {"message": "Edited."}

    def delete(self, message_id: str) -> dict:
        self._require_channel()
        LOOP.submit(self._act(message_id, "delete", ""))
        return {"message": "Deleted."}

    def react(self, message_id: str, emoji: str) -> dict:
        emoji = (emoji or "").strip()
        if not emoji:
            raise EngineError("Pick an emoji first.", "bad_input")
        self._require_channel()
        LOOP.submit(self._act(message_id, "react", emoji))
        return {"message": "Reacted."}

    async def _act(self, message_id: str, what: str, payload: str) -> None:
        worker = self.controller.worker(self.acc_id)
        channel = self._channel(worker)
        if channel is None:
            self.error = "That channel is not open any more."
            self._changed()
            return
        try:
            message = await channel.fetch_message(int(message_id))
            if what == "edit":
                updated = await message.edit(content=payload)
                self._replace(_shape(worker.acc, updated))
            elif what == "delete":
                await message.delete()
                self.messages = [m for m in self.messages
                                 if m.get("id") != str(message_id)]
            elif what == "react":
                for token in _reaction_tokens(payload):
                    await message.add_reaction(token)
                    await asyncio.sleep(0.25)
            self.error = ""
        except Exception as exc:
            self.error = f"Could not {what} that message: {exc}"
            warn(f"chat {what} {message_id}: {exc}")
        self._changed()

    def _replace(self, shaped: dict) -> None:
        for index, existing in enumerate(self.messages):
            if existing.get("id") == shaped.get("id"):
                self.messages[index] = shaped
                return
        self._append(shaped)

    # ------------------------------------------------------------------
    # reacting to a message we are not looking at
    # ------------------------------------------------------------------
    def react_many(self, acc_ids, guild_id: str, channel_id: str,
                   message_id: str, emoji: str) -> dict:
        """Put one reaction on one message, from several accounts at once.

        This is the Reactions page: it never opens a channel, it just needs a
        place to put an emoji.  ``guild_id`` may be blank - Discord only
        needs the channel, and the guild is worked out from it.
        """
        emoji = (emoji or "").strip()
        if not emoji:
            raise EngineError("Pick an emoji first.", "bad_input")
        if not channel_id or not message_id:
            raise EngineError("A message link or id is needed.", "bad_input")

        ids = [a for a in (acc_ids or []) if self.controller.find(a) is not None]
        if not ids:
            raise EngineError("Select at least one account.", "no_selection")

        LOOP.submit(self._react_many(list(ids), str(guild_id or ""),
                                     str(channel_id), str(message_id), emoji))
        return {"count": len(ids),
                "message": f"Reacting with {len(ids)} account(s)…"}

    async def _react_many(self, acc_ids, guild_id: str, channel_id: str,
                          message_id: str, emoji: str) -> None:
        async def one(index: int, acc_id: str) -> None:
            await asyncio.sleep(index * 0.4)
            account = self.controller.find(acc_id)
            worker = self.controller.worker(acc_id)
            if account is None:
                return
            if worker is None or worker.bot is None:
                account.error = "Not connected"
                return
            try:
                channel = self._find_channel(worker, guild_id, channel_id)
                if channel is None:
                    raise RuntimeError("this account cannot see that channel")
                message = await channel.fetch_message(int(message_id))
                for token in _reaction_tokens(emoji):
                    await message.add_reaction(token)
                    await asyncio.sleep(0.25)
                account.error = ""
            except Exception as exc:
                account.error = f"React: {_short(exc)}"
                warn(f"{account.name} react {message_id}: {exc}")

        await asyncio.gather(*(one(i, a) for i, a in enumerate(acc_ids)))
        self._changed()

    def _find_channel(self, worker, guild_id: str, channel_id: str):
        """The channel, looking through this worker's own servers."""
        try:
            gid = int(guild_id) if guild_id else 0
        except (TypeError, ValueError):
            gid = 0
        try:
            cid = int(channel_id)
        except (TypeError, ValueError):
            return None
        if gid:
            guild = worker.bot.get_guild(gid)
            return guild.get_channel(cid) if guild is not None else None
        # No guild given: the channel id is enough for Discord, and one of
        # this account's servers must contain it.
        for guild in list(getattr(worker.bot, "guilds", []) or []):
            channel = guild.get_channel(cid)
            if channel is not None:
                return channel
        return None

    # ------------------------------------------------------------------
    # helpers
    # ------------------------------------------------------------------
    def _require_channel(self) -> None:
        if not self.channel_id:
            raise EngineError("Open a channel first.", "no_channel")

    def _channel(self, worker, guild_id: Optional[str] = None,
                 channel_id: Optional[str] = None):
        if worker is None or worker.bot is None:
            return None
        selected_guild = self.guild_id if guild_id is None else guild_id
        selected_channel = self.channel_id if channel_id is None else channel_id
        try:
            guild = worker.bot.get_guild(int(selected_guild))
        except (TypeError, ValueError):
            return None
        if guild is None:
            return None
        try:
            return guild.get_channel(int(selected_channel))
        except (TypeError, ValueError):
            return None

    def status(self) -> dict:
        return {
            "account_id": self.acc_id,
            "guild_id": self.guild_id,
            "guild_name": self.guild_name,
            "channel_id": self.channel_id,
            "channel_name": self.channel_name,
            "open": bool(self.channel_id),
            "loading": bool(self.loading),
            "error": self.error,
            "upload_limit": self.upload_limit(),
            "messages": list(self.messages),
        }

    def upload_limit(self) -> int:
        """How big a file the channel on screen will take."""
        worker = self.controller.worker(self.acc_id)
        channel = self._channel(worker)
        guild = getattr(channel, "guild", None) if channel is not None else None
        return _guild_limit(guild)

    def _changed(self) -> None:
        try:
            self.on_change()
        except Exception:
            pass
