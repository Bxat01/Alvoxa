from __future__ import annotations

import json
import os
from typing import Optional

from . import config


def _path() -> str:
    return os.path.join(config.DATA_DIR, "follow-me.json")


def load() -> dict:
    try:
        with open(_path(), "r", encoding="utf-8") as handle:
            value = json.load(handle)
            return value if isinstance(value, dict) else {}
    except (OSError, ValueError):
        return {}


def save(bot_id: str, bot_token: str, client_secret: str,
         master_id: str = "", enabled: bool = False,
         target_ids: Optional[list] = None,
         creator_channel_id: str = "",
         creator_user_id: str = "",
         creator_enabled: bool = False) -> dict:
    previous = load()
    value = {
        "bot_id": bot_id.strip(),
        "bot_token": bot_token.strip() or str(previous.get("bot_token") or ""),
        "client_secret": client_secret.strip() or str(previous.get("client_secret") or ""),
        "master_id": master_id.strip(),
        "enabled": bool(enabled),
        "target_ids": sorted(set(str(value).strip() for value in (target_ids or [])
                                 if str(value).strip())),
        "creator_channel_id": creator_channel_id.strip(),
        "creator_user_id": creator_user_id.strip(),
        "creator_enabled": bool(creator_enabled),
    }
    os.makedirs(config.DATA_DIR, exist_ok=True)
    temporary = _path() + ".tmp"
    with open(temporary, "w", encoding="utf-8") as handle:
        json.dump(value, handle, ensure_ascii=False, indent=2)
    os.replace(temporary, _path())
    return value


def public() -> dict:
    value = load()
    return {
        "bot_id": value.get("bot_id", ""),
        "configured": bool(value.get("bot_token") and value.get("bot_id")),
        "master_id": value.get("master_id", ""),
        "enabled": bool(value.get("enabled")),
        "target_ids": [str(value) for value in value.get("target_ids", [])],
        "creator_channel_id": str(value.get("creator_channel_id") or ""),
        "creator_user_id": str(value.get("creator_user_id") or ""),
        "creator_enabled": bool(value.get("creator_enabled")),
        "has_secret": bool(value.get("client_secret")),
        "has_token": bool(value.get("bot_token")),
    }
