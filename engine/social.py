"""Friends and presence.

Adding a person with *every* account at once is the one thing a selfbot farm is
good at, so this is a small module of its own:

  * ``list_friends``  - who each account already has
  * ``add_friend``    - send a friend request from several accounts at once
  * ``remove_friend`` - unfriend (or cancel a request)
  * ``set_status``    - online / idle / dnd / invisible, per account or all

Discord's friend API wants a user **id**.  A username is only accepted when one
of the connected accounts has already seen that user (a guild member, a friend,
a DM), because there is no username lookup endpoint for user accounts.  When
several people match, the error lists them and asks for the id instead of
guessing.
"""

from __future__ import annotations

import asyncio
import re
from typing import List, Optional

from . import deps
from .errors import EngineError
from .log import info, warn
from .loop import LOOP


def _relationship_type_friend():
    discord = deps.discord
    value = getattr(getattr(discord, "RelationshipType", None), "friend", None)
    return int(getattr(value, "value", 1))


def _send_action():
    discord = deps.discord
    return getattr(getattr(discord, "RelationshipAction", None),
                   "send_friend_request", 1)


def _bots(controller):
    out = []
    for worker in list(controller.workers.values()):
        bot = getattr(worker, "bot", None)
        if bot is not None:
            out.append(bot)
    return out


def _avatar_of(user) -> str:
    try:
        avatar = getattr(user, "avatar", None)
        return avatar.key if avatar is not None else ""
    except Exception:
        return ""


def _status_of(relationship) -> str:
    try:
        value = relationship.status
    except Exception:
        return "offline"
    # discord.py's Status enum prints through __str__ on some versions and as
    # "Status.online" on others; the .name is always the bare word the window
    # expects.
    name = getattr(value, "name", None)
    return str(name or value)


def _relation_type(relationship) -> str:
    value = getattr(relationship, "type", None)
    # Same trap: str(RelationshipType.friend) is "RelationshipType.friend",
    # so comparing against "friend" never matched and the list came back empty.
    name = getattr(value, "name", None)
    return str(name or value)


# ----------------------------------------------------------------------
def _run_all(coroutines, timeout: float):
    """Run several coroutines on the engine loop and wait for all of them.

    ``LOOP.run`` needs a *coroutine*; ``asyncio.gather`` returns a future, and
    handing that to run_coroutine_threadsafe raises "A coroutine object is
    required" - which is exactly what broke presence and the friend requests.
    """
    async def wait_all():
        return await asyncio.gather(*coroutines)

    return LOOP.run(wait_all(), timeout=timeout)


def list_friends(controller, acc_id: str) -> List[dict]:
    worker = controller.worker(acc_id)
    bot = getattr(worker, "bot", None) if worker is not None else None
    if bot is None:
        raise EngineError("Connect the account first.", "not_connected")

    out = []
    try:
        relationships = list(bot.relationships or [])
        if not relationships:
            # A freshly logged-in account may not have the relationship list
            # yet; ask Discord once instead of showing "no friends".
            relationships = list(LOOP.run(bot.fetch_relationships(), timeout=20.0))
    except Exception as exc:
        raise EngineError("Could not read the friend list: " + str(exc),
                          "friends_unavailable")

    for relationship in relationships:
        kind = _relation_type(relationship)
        if kind not in ("friend", "outgoing_request", "incoming_request"):
            continue
        user = getattr(relationship, "user", None)
        if user is None:
            continue
        out.append({
            "id": str(getattr(user, "id", "")),
            "name": str(getattr(user, "display_name", None)
                        or getattr(user, "name", "") or ""),
            "tag": str(getattr(user, "name", "") or ""),
            "avatar": _avatar_of(user),
            "status": _status_of(relationship),
            "kind": kind,
        })
    out.sort(key=lambda row: row["name"].lower())
    return out


def _resolve_user(controller, token: str) -> int:
    text = (token or "").strip()
    if not text:
        raise EngineError("Type a username, a tag or a user id first.", "bad_input")

    digits = re.search(r"(\d{5,})", text)
    if digits:
        return int(digits.group(1))

    needle = text.lstrip("@").strip().lower()
    if not needle:
        raise EngineError("Type a username or a user id.", "bad_input")

    exact = []
    partial = []
    for bot in _bots(controller):
        for user in list(getattr(bot, "users", []) or []):
            name = str(getattr(user, "name", "") or "").lower()
            display = str(getattr(user, "display_name", "") or "").lower()
            if needle in (name, display):
                exact.append(user)
            elif needle in name or needle in display:
                partial.append(user)

    pool = exact or partial
    # The same person is often seen by several accounts; that is one candidate,
    # not two, or every request would look ambiguous.
    unique = {}
    for candidate in pool:
        try:
            unique[int(candidate.id)] = candidate
        except (TypeError, ValueError):
            continue
    pool = list(unique.values())
    if len(pool) == 1:
        return int(pool[0].id)
    if not pool:
        raise EngineError(
            "None of the connected accounts has seen a user called \u201c" +
            text + "\u201d. Copy the person's user id (Right-click \u2192 Copy "
            "User ID) and paste it here instead.", "user_not_found")
    names = ", ".join(sorted({str(getattr(u, "name", "") or u.id)
                              for u in pool})[:6])
    raise EngineError(
        "That matches more than one user (" + names +
        "). Paste the person's user id instead so the right one is added.",
        "user_ambiguous")


def _relationship_action(name: str):
    discord = deps.discord
    enum = getattr(discord, "RelationshipAction", None)
    if enum is None:
        # discord.py-self 2.1 keeps the enum in discord.enums and does not
        # re-export it at the package root.  The raw-http fallback needs the
        # real member (``action`` is a required keyword), so look there too.
        try:
            from discord.enums import RelationshipAction as enum
        except Exception:
            return None
    return getattr(enum, name, None)


def add_friend(controller, acc_ids: List[str], token: str) -> dict:
    ids = [acc for acc in (acc_ids or []) if controller.worker(acc) is not None]
    if not ids:
        raise EngineError("Tick at least one account first.", "no_selection")

    user_id = _resolve_user(controller, token)
    discord = deps.discord
    send_action = (_relationship_action("send_friend_request")
                   or _send_action())
    # ``type`` is a Discord relationship type, not the action.  The previous
    # build sent {"type": 1} on the PUT, which Discord reads as "accept the
    # incoming request" and answers 80005 ("you have no incoming request") -
    # that is why adding a friend never worked.  The high-level User helper
    # sends exactly what the official client sends, so use it when we can and
    # fall back to the raw call without a type otherwise.
    async def one(index: int, acc_id: str):
        await asyncio.sleep(index * 0.45)
        worker = controller.workers.get(acc_id)
        bot = getattr(worker, "bot", None) if worker is not None else None
        account = controller.find(acc_id)
        name = getattr(account, "name", acc_id) if account is not None else acc_id
        if bot is None:
            return {"id": acc_id, "ok": False,
                    "error": "not connected"}
        try:
            existing = None
            lookup = getattr(bot, "get_relationship", None)
            if lookup is not None:
                existing = lookup(user_id)
            kind = _relation_type(existing) if existing is not None else ""
            if kind == "friend":
                return {"id": acc_id, "ok": True, "note": "already a friend"}
            if kind == "outgoing_request":
                return {"id": acc_id, "ok": True, "note": "request already sent"}
            if kind == "incoming_request":
                # They already asked this account.  Accepting is the only
                # thing Discord allows - sending our own request would fail.
                await existing.accept()
                if account is not None:
                    account.note = "Friend request accepted"
                info(f"{name} accepted a friend request from {user_id}")
                return {"id": acc_id, "ok": True, "note": "accepted their request"}

            target = None
            getter = getattr(bot, "get_user", None)
            if getter is not None:
                target = getter(user_id)
            if target is not None and hasattr(target, "send_friend_request"):
                await target.send_friend_request()
            else:
                if send_action is None:
                    # The user is not cached and there is no action to send.
                    raise EngineError(
                        "That person is not cached yet. Open their profile or "
                        "paste their user id again.", "user_not_found")
                await bot.http.add_relationship(user_id, action=send_action)
            if account is not None:
                account.note = "Friend request sent"
            info(f"{name} sent a friend request to {user_id}")
            return {"id": acc_id, "ok": True, "note": "request sent"}
        except Exception as exc:
            warn(f"{name} friend request to {user_id} failed: {exc}")
            return {"id": acc_id, "ok": False,
                    "error": _explain(exc)}

    results = _run_all([one(i, acc) for i, acc in enumerate(ids)], 60.0)
    sent = sum(1 for row in results if row.get("ok"))
    return {
        "user_id": str(user_id),
        "count": sent,
        "total": len(ids),
        "results": list(results),
        "message": f"Friend request sent from {sent}/{len(ids)} account(s).",
    }


def _explain(exc: Exception) -> str:
    text = str(exc)
    low = text.lower()
    if "already" in low:
        return "already friends"
    if "cannot" in low and "self" in low:
        return "that is the account itself"
    if "blocked" in low or "block" in low:
        return "that user has blocked this account"
    if "rate" in low or "429" in text:
        return "Discord rate-limited this account; try again in a minute"
    if "404" in text or "unknown user" in low:
        return "that user id does not exist"
    if "403" in text or "forbidden" in low:
        return "Discord refused the request (403)"
    return text or exc.__class__.__name__


def remove_friend(controller, acc_id: str, user_id: str) -> dict:
    worker = controller.worker(acc_id)
    bot = getattr(worker, "bot", None) if worker is not None else None
    if bot is None:
        raise EngineError("Connect the account first.", "not_connected")
    try:
        target = int(str(user_id))
    except (TypeError, ValueError):
        raise EngineError("That friend id is not valid.", "bad_input")

    async def run():
        relationship = bot.get_relationship(target)
        if relationship is None:
            raise EngineError("That person is not in this account's list.",
                              "not_found")
        await relationship.delete()

    LOOP.run(run(), timeout=30.0)
    return {"message": "Removed."}


def remove_friends(controller, acc_ids: List[str], user_id: str) -> dict:
    """Remove one person from every ticked account at once.

    Each account is independent: one that never had the person, or is
    offline, reports its own row instead of stopping the others.
    """
    try:
        target = int(str(user_id))
    except (TypeError, ValueError):
        raise EngineError("That friend id is not valid.", "bad_input")
    ids = [acc for acc in (acc_ids or []) if controller.worker(acc) is not None]
    if not ids:
        raise EngineError("Tick at least one connected account first.",
                          "no_selection")

    async def one(acc_id: str):
        worker = controller.worker(acc_id)
        bot = getattr(worker, "bot", None) if worker is not None else None
        account = controller.find(acc_id)
        if bot is None:
            return {"id": acc_id, "ok": False, "error": "not connected"}
        try:
            relationship = bot.get_relationship(target)
            if relationship is None:
                return {"id": acc_id, "ok": False,
                        "error": "not in this account's list"}
            await relationship.delete()
            if account is not None:
                account.note = "Friend removed"
            return {"id": acc_id, "ok": True, "error": ""}
        except Exception as exc:
            message = _explain(exc)
            warn(f"unfriend {target} from {acc_id} failed: {exc}")
            return {"id": acc_id, "ok": False, "error": message}

    results = _run_all([one(acc_id) for acc_id in ids], 60.0)
    removed = sum(1 for row in results if row.get("ok"))
    return {
        "user_id": str(target),
        "count": removed,
        "total": len(ids),
        "results": list(results),
        "message": f"Removed from {removed}/{len(ids)} account(s).",
    }


def set_status(controller, acc_ids: List[str], status: str) -> dict:
    wanted = (status or "").strip().lower()
    if wanted not in ("online", "idle", "dnd", "invisible", "offline"):
        raise EngineError("Choose online, idle, dnd or invisible.", "bad_input")
    ids = [acc for acc in (acc_ids or []) if controller.worker(acc) is not None]
    if not ids:
        raise EngineError("Tick at least one account first.", "no_selection")

    discord = deps.discord
    target = getattr(getattr(discord, "Status", None), wanted, None)

    async def one(acc_id: str):
        worker = controller.workers.get(acc_id)
        bot = getattr(worker, "bot", None) if worker is not None else None
        account = controller.find(acc_id)
        if bot is None:
            return {"id": acc_id, "ok": False, "error": "not connected"}
        try:
            if target is not None:
                await bot.change_presence(status=target)
            else:
                await bot.change_presence(status=wanted)
            if account is not None:
                account.note = "Status: " + wanted
                account.error = ""
            return {"id": acc_id, "ok": True, "error": ""}
        except Exception as exc:
            message = _explain(exc)
            warn(f"status for {acc_id} failed: {exc}")
            if account is not None:
                account.error = "Status: " + message
            return {"id": acc_id, "ok": False, "error": message}

    results = _run_all([one(acc) for acc in ids], 45.0)
    changed = sum(1 for row in results if row.get("ok"))
    failures = [row for row in results if not row.get("ok")]
    return {"count": changed,
            "total": len(ids),
            "results": failures,
            "message": (f"Status set to {wanted} on {changed}/{len(ids)} account(s)." +
                        (" " + "; ".join(
                            str(row.get("id")) + ": " + str(row.get("error"))
                            for row in failures[:4]) if failures else ""))}
