"""The account model, and reading/writing accounts.json.

accounts.json holds nothing but the id, a label and the token, and it is the
only file the engine ever writes to.  Everything else here is runtime state
that is rebuilt every launch.

On Windows the file is encrypted with DPAPI, so a copied accounts.json is
useless on another machine or under another Windows account.  A plain-text
file written by an older build is read once and rewritten encrypted.
"""

from __future__ import annotations

import json
import os
import re
import uuid
from dataclasses import dataclass, field
from typing import Dict, List, Optional

from . import config, secretstore
from .log import warn

_MAGIC = b"ALVOXA-ACCOUNTS-1\n"


@dataclass
class Account:
    id: str
    name: str
    token: str

    # runtime
    logged_in: bool = False
    tag: str = ""
    user_id: str = ""
    guilds: Dict[str, str] = field(default_factory=dict)
    # gid -> icon hash, kept beside the names so the window can draw the
    # server's own picture instead of a coloured letter.
    guild_icons: Dict[str, str] = field(default_factory=dict)
    error: str = ""
    # The last thing that went *right* - "Joined the server" and the like -
    # so the window has something to show when an action worked instead of
    # going silent.
    note: str = ""
    avatar: str = ""

    # voice state
    voice_guild_id: Optional[str] = None
    voice_channel_id: Optional[str] = None
    voice_channel_name: str = ""
    voice_member_count: int = 0
    self_mute: bool = False
    self_deaf: bool = False
    playing: bool = False

    # auto rejoin
    auto_rejoin: bool = False
    # Presence ghost: connected (and in voice if asked), but shown as
    # offline to everyone else.
    ghost: bool = False
    last_intent_guild: Optional[str] = None
    last_intent_channel: Optional[str] = None
    last_intent_mute: bool = False
    last_intent_deaf: bool = False
    follow_voice_moves: bool = False

    # ---------------------------------------------------------------- disk
    def to_dict(self) -> dict:
        """What actually goes into accounts.json.

        The token is the only secret here; the id, label, user id and avatar
        hash are kept beside it so an account that is not connected yet still
        shows its own picture instead of a coloured pair of initials.
        """
        return {"id": self.id, "name": self.name, "token": self.token,
                "user_id": self.user_id, "avatar": self.avatar}

    # ------------------------------------------------------------ protocol
    def voice_dict(self) -> dict:
        return {
            "guild_id": self.voice_guild_id or "",
            "channel_id": self.voice_channel_id or "",
            "channel_name": self.voice_channel_name,
            "member_count": int(self.voice_member_count or 0),
            "self_mute": bool(self.self_mute),
            "self_deaf": bool(self.self_deaf),
            "playing": bool(self.playing),
        }

    def state(self) -> dict:
        """The copy that travels to the desktop app (no token)."""
        if self.logged_in:
            status = "online"
        elif self.error:
            status = "error"
        else:
            status = "offline"
        return {
            "id": self.id,
            "name": self.name,
            "status": status,
            "logged_in": bool(self.logged_in),
            "tag": self.tag,
            "user_id": self.user_id,
            "avatar": self.avatar,
            "error": self.error,
            "note": self.note,
            "auto_rejoin": bool(self.auto_rejoin),
            "ghost": bool(self.ghost),
            "in_voice": bool(self.voice_channel_id),
            "voice": self.voice_dict(),
            "guilds": [{"id": gid, "name": name,
                        "icon": self.guild_icons.get(gid, "")}
                       for gid, name in sorted(self.guilds.items(),
                                               key=lambda kv: kv[1].lower())],
        }


def load_accounts(path: Optional[str] = None) -> List[Account]:
    """Read accounts.json, skipping anything without a token."""
    target = path or config.ACCOUNTS_FILE
    if not os.path.exists(target):
        return []
    legacy = False
    try:
        with open(target, "rb") as fh:
            blob = fh.read()
        if not blob.strip():
            return []
        if blob.startswith(_MAGIC):
            raw = secretstore.unprotect(blob[len(_MAGIC):]).decode("utf-8")
        else:
            # Written by a build that stored tokens in the clear.
            raw = blob.decode("utf-8", "replace")
            legacy = True
        raw = raw.strip()
        if not raw:
            return []
        data = json.loads(raw)
    except Exception as exc:
        warn(f"could not read {os.path.basename(target)}: {exc}")
        return []

    out: List[Account] = []
    for entry in data if isinstance(data, list) else []:
        if not isinstance(entry, dict):
            continue
        token = str(entry.get("token") or "").strip()
        if not token:
            continue
        out.append(Account(
            id=str(entry.get("id") or uuid.uuid4().hex[:8]),
            name=str(entry.get("name") or "Account"),
            token=token,
            user_id=str(entry.get("user_id") or ""),
            avatar=str(entry.get("avatar") or ""),
        ))
    if legacy and out:
        # Migrate on the first successful read so the plain text goes away.
        save_accounts(out, target)
    return out


def save_accounts(accounts: List[Account], path: Optional[str] = None) -> bool:
    """Write accounts.json atomically, so a crash cannot leave it half written."""
    target = path or config.ACCOUNTS_FILE
    try:
        payload = json.dumps(
            [a.to_dict() for a in accounts], indent=2).encode("utf-8")
        try:
            blob = _MAGIC + secretstore.protect(payload)
        except Exception as exc:
            warn(f"could not encrypt {os.path.basename(target)}: {exc}")
            blob = payload
        tmp = target + ".tmp"
        with open(tmp, "wb") as fh:
            fh.write(blob)
        os.replace(tmp, target)
        return True
    except Exception as exc:
        warn(f"could not write {os.path.basename(target)}: {exc}")
        return False


def parse_id(text: str) -> str:
    """Pull a snowflake out of 'Name (123456789)' or a bare id."""
    if not text:
        return ""
    match = re.search(r"(\d{5,})", str(text))
    return match.group(1) if match else ""


def parse_token_blob(blob: str) -> List[dict]:
    """Turn pasted text into account entries.

    One per line, either ``token`` on its own or ``name:token`` /
    ``name<tab>token``.  Blank lines and ``#`` comments are ignored, so a
    file of tokens can be pasted straight in.
    """
    out: List[dict] = []
    for raw in (blob or "").splitlines():
        line = raw.strip()
        if not line or line.startswith("#"):
            continue
        name = ""
        token = line
        for sep in (":", "\t", "|", ","):
            if sep in line:
                head, _, tail = line.partition(sep)
                if tail.strip():
                    name, token = head.strip(), tail.strip()
                break
        token = token.strip().strip('"').strip("'")
        if len(token) < 20:
            continue
        out.append({"name": name or f"Account {len(out) + 1}", "token": token})
    return out


def guess_name(token: str) -> str:
    """A readable placeholder for an account with no name yet."""
    return f"Account {token[:4]}…{token[-4:]}" if len(token) > 12 else "Account"
