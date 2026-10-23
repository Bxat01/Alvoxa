"""Invite links: read one, look it up before joining, accept it with accounts.

Discord's own wording for these failures is unhelpful ("Unknown Invite" covers
everything from a typo to an expired link), so _explain() turns the common
ones into a sentence worth showing.
"""

from __future__ import annotations

from .log import info, warn
from .loop import LOOP


def parse_code(invite: str) -> str:
    """``https://discord.gg/abc?x=1`` / ``discord.gg/abc`` / ``abc`` -> abc."""
    text = (invite or "").strip()
    if not text:
        return ""
    text = text.split("?")[0].strip().rstrip("/")
    return text.split("/")[-1].strip()


def _first_bot(controller):
    """Any logged-in account - the invite is looked up through one of them."""
    for acc in controller.accounts:
        if not acc.logged_in:
            continue
        worker = controller.worker(acc.id)
        if worker is not None and worker.bot is not None:
            return worker.bot
    return None


async def _fetch(bot, code: str):
    try:
        return await bot.fetch_invite(code, with_counts=True)
    except TypeError:
        return await bot.fetch_invite(code)


def _explain(exc: Exception) -> str:
    text = str(exc)
    low = text.lower()
    if "unknown" in low or "404" in text:
        return "That invite does not exist any more (or the code is wrong)."
    if "expired" in low:
        return "That invite has expired."
    if "already" in low:
        return "You are already in that server."
    if "banned" in low:
        return "That account is banned from this server."
    if "rate" in low or "429" in text:
        return "Discord is rate limiting us - wait a few seconds."
    if "timeout" in low:
        return "Discord did not answer in time."
    return f"Could not read that invite: {text}"


def resolve(controller, invite: str, timeout: float = 12.0) -> dict:
    """Look up an invite without accepting it, for the preview card."""
    code = parse_code(invite)
    if not code:
        return {"code": "", "ok": False, "error": "Paste an invite link first."}

    bot = _first_bot(controller)
    if bot is None:
        return {"code": code, "ok": False,
                "error": "Log an account in first - the invite is read with it."}

    try:
        found = LOOP.run(_fetch(bot, code), timeout)
    except Exception as exc:
        warn(f"invite resolve {code}: {exc}")
        return {"code": code, "ok": False, "error": _explain(exc)}

    guild = getattr(found, "guild", None)
    channel = getattr(found, "channel", None)
    guild_id = str(getattr(guild, "id", "") or "")
    already = False
    if guild_id:
        for acc in controller.accounts:
            if guild_id in acc.guilds:
                already = True
                break
    return {
        "code": code,
        "ok": True,
        "error": "",
        "guild_id": guild_id,
        "guild_name": getattr(guild, "name", "") or "(group invite)",
        "channel_name": getattr(channel, "name", "") or "",
        "members": int(getattr(found, "approximate_member_count", 0) or 0),
        "online": int(getattr(found, "approximate_presence_count", 0) or 0),
        "already_in": already,
    }


def join(controller, acc_ids, invite: str) -> dict:
    """Accept an invite with the given accounts."""
    code = parse_code(invite)
    if not code:
        return {"count": 0, "message": "Paste an invite link first."}
    ids = [a for a in (acc_ids or []) if controller.find(a) is not None]
    if not ids:
        return {"count": 0, "message": "No accounts selected."}
    started = controller.join_invite(ids, code)
    info(f"accepting invite {code} with {started} account(s)")
    return {"count": started,
            "message": f"Accepting the invite with {started} account(s)…"}
