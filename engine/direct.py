"""Direct messages.

One account at a time: the conversations it has open, the recent messages of
one of them, sending into one, and opening a brand new conversation with a
user.  The message shape is the same one Mini Discord uses, so the window can
draw both with the same code.
"""

from __future__ import annotations

import asyncio
import io
import os
import random
from typing import List

from .chat import _shape
from .deps import discord
from .errors import EngineError
from .log import warn
from .loop import LOOP


def _worker(controller, acc_id: str):
    worker = controller.worker(acc_id)
    bot = getattr(worker, "bot", None) if worker is not None else None
    if bot is None:
        raise EngineError("Connect the account first.", "not_connected")
    return worker, bot


def _status_name(value) -> str:
    name = getattr(value, "name", None)
    return str(name or value or "offline")


def _avatar_of(user) -> str:
    try:
        avatar = getattr(user, "avatar", None)
        return avatar.key if avatar is not None else ""
    except Exception:
        return ""


def list_dms(controller, acc_id: str) -> List[dict]:
    """Every open DM of this account, newest conversation first is not
    available, so they are sorted by name - predictable beats random."""
    worker, bot = _worker(controller, acc_id)
    out = []
    try:
        channels = list(bot.private_channels)
    except Exception as exc:
        raise EngineError("Could not read the DM list: " + str(exc),
                          "dms_unavailable")

    for channel in channels:
        recipient = getattr(channel, "recipient", None)
        if recipient is None:
            continue        # a group DM: not shown here
        name = (getattr(recipient, "display_name", None)
                or getattr(recipient, "name", "") or "")
        out.append({
            "id": str(getattr(channel, "id", "")),
            "user_id": str(getattr(recipient, "id", "")),
            "name": str(name),
            "avatar": _avatar_of(recipient),
            "status": _status_name(getattr(recipient, "status", "offline")),
        })
    out.sort(key=lambda row: row["name"].lower())
    return out


def messages(controller, acc_id: str, channel_id: str,
             limit: int = 50) -> List[dict]:
    worker, bot = _worker(controller, acc_id)
    try:
        target = int(str(channel_id))
    except (TypeError, ValueError):
        raise EngineError("That conversation is not valid.", "bad_input")

    async def run():
        channel = bot.get_channel(target)
        if channel is None:
            try:
                channel = await bot.fetch_channel(target)
            except Exception:
                channel = None
        if channel is None:
            raise EngineError("That conversation is no longer open.",
                              "not_found")
        collected = []
        async for message in channel.history(limit=max(1, min(int(limit), 80))):
            collected.append(_shape(worker.acc, message))
        collected.reverse()
        return collected

    return LOOP.run(run(), 25.0)


def send(controller, acc_id: str, channel_id: str, content: str) -> dict:
    worker, bot = _worker(controller, acc_id)
    text = (content or "").strip()
    if not text:
        raise EngineError("Type a message first.", "bad_input")

    async def run():
        try:
            cid = int(str(channel_id))
        except (TypeError, ValueError):
            raise EngineError("Invalid conversation id.", "bad_input")
        channel = bot.get_channel(cid)
        if channel is None:
            try:
                channel = await bot.fetch_channel(cid)
            except Exception:
                channel = None
        if channel is None:
            raise EngineError("That conversation is no longer open.",
                              "not_found")
        await channel.send(text)
        return str(getattr(channel, "id", channel_id))

    LOOP.run(run(), 30.0)
    return {"message": "Sent."}


def upload(controller, acc_id: str, channel_id: str, path: str,
           content: str = "") -> dict:
    """Send a file into one DM, with an optional note beside it."""
    worker, bot = _worker(controller, acc_id)
    target = (path or "").strip()
    if not target:
        raise EngineError("Pick a file first.", "bad_input")
    if not os.path.isfile(target):
        raise EngineError("That file is not there any more.", "bad_input")
    try:
        channel_key = int(str(channel_id))
    except (TypeError, ValueError):
        raise EngineError("That conversation is not valid.", "bad_input")
    try:
        with open(target, "rb") as handle:
            data = handle.read()
    except Exception as exc:
        raise EngineError("Could not read that file: " + str(exc),
                          "bad_input")
    name = os.path.basename(target) or "file"
    note = (content or "").strip()

    async def run():
        channel = bot.get_channel(channel_key)
        if channel is None:
            try:
                channel = await bot.fetch_channel(channel_key)
            except Exception:
                channel = None
        if channel is None:
            raise EngineError("That conversation is no longer open.",
                              "not_found")
        file = discord.File(io.BytesIO(data), filename=name)
        await channel.send(content=(note or None), file=file)
        return str(getattr(channel, "id", channel_id))

    LOOP.run(run(), 60.0)
    return {"message": "Uploaded " + name + "."}


def open_dm(controller, acc_id: str, user_id: str) -> dict:
    """Open (or find) the conversation with one user and return its channel."""
    worker, bot = _worker(controller, acc_id)
    try:
        target = int(str(user_id))
    except (TypeError, ValueError):
        raise EngineError("That user id is not valid.", "bad_input")

    async def run():
        user = bot.get_user(target)
        if user is None:
            try:
                user = await bot.fetch_user(target)
            except Exception:
                user = None
        if user is None:
            raise EngineError("That user does not exist.", "not_found")
        channel = getattr(user, "dm_channel", None)
        if channel is None:
            channel = await user.create_dm()
        return channel

    channel = LOOP.run(run(), 30.0)
    recipient = getattr(channel, "recipient", None)
    return {
        "channel_id": str(getattr(channel, "id", "")),
        "name": str(getattr(recipient, "name", "") if recipient is not None else ""),
    }


# ----------------------------------------------------------------------
# spam direct messages
# ----------------------------------------------------------------------
def _short(exc: Exception) -> str:
    text = str(exc) or exc.__class__.__name__
    return text if len(text) <= 160 else text[:157] + "..."


def _spam_status(controller) -> dict:
    state = getattr(controller, "_spam_dm_state", None)
    if not isinstance(state, dict):
        state = {"running": False, "sent": 0, "failed": 0, "rounds": 0,
                 "targets": [], "accounts": 0, "lines": 0, "delay": 0.0,
                 "repeat": 0, "note": "Not running", "error": ""}
    return dict(state)


def spam_dm_status(controller) -> dict:
    return _spam_status(controller)


def stop_spam_dm(controller) -> dict:
    future = getattr(controller, "_spam_dm_task", None)
    controller._spam_dm_task = None
    if future is not None:
        try:
            future.cancel()
        except Exception:
            pass
    state = getattr(controller, "_spam_dm_state", None)
    if isinstance(state, dict) and state.get("running"):
        state["running"] = False
        state["note"] = "Stopped"
        try:
            controller.on_change()
        except Exception:
            pass
    return _spam_status(controller)


def start_spam_dm(controller, acc_ids: List[str], target_tokens: List[str],
                  text: str, delay: float = 1.5,
                  repeat: int = 0) -> dict:
    """Start a background DM spam run and return immediately.

    Every ticked account writes to every resolved target, one message at a
    time, staggered by ``delay`` so the accounts do not all write in the same
    second.  ``repeat`` counts full passes over every target; ``0`` means
    "until stopped" - the same rule spam joining uses.

    A message may contain ``{account}`` (the sending account's name) and
    ``{target}`` (the recipient's user id), and several lines take turns, so a
    run does not look like one copy-pasted sentence.
    """
    from .social import _resolve_user

    ids = [acc for acc in (acc_ids or []) if controller.worker(acc) is not None]
    if not ids:
        raise EngineError("Tick at least one connected account first.",
                          "no_selection")

    lines = [line.strip() for line in str(text or "").splitlines()
             if line.strip()]
    if not lines:
        raise EngineError("Type the message to send first.", "bad_input")

    targets: List[int] = []
    problems: List[str] = []
    seen = set()
    for token in target_tokens or []:
        try:
            user_id = _resolve_user(controller, token)
        except EngineError as exc:
            problems.append(f"{token}: {exc.message}")
            continue
        if user_id not in seen:
            seen.add(user_id)
            targets.append(user_id)
    if not targets:
        raise EngineError(
            "No recipient could be resolved." +
            (" " + " · ".join(problems[:3]) if problems else
             " Add a user id or a username a connected account has seen."),
            "bad_input")

    stop_spam_dm(controller)
    state = {
        "running": True,
        "sent": 0,
        "failed": 0,
        "rounds": 0,
        "targets": [str(user_id) for user_id in targets],
        "accounts": len(ids),
        "lines": len(lines),
        "delay": max(0.3, float(delay or 0.0)),
        "repeat": max(0, int(repeat or 0)),
        "note": "Starting",
        "error": "",
    }
    controller._spam_dm_state = state
    controller._spam_dm_task = LOOP.submit(
        _run_spam_dm(controller, state, ids, targets, lines))
    try:
        controller.on_change()
    except Exception:
        pass
    return dict(state, message="Spam DM started.",
                problems=problems)


async def _run_spam_dm(controller, state: dict, ids: List[str],
                       targets: List[int], lines: List[str]) -> None:
    delay = float(state.get("delay") or 0.3)
    repeat = int(state.get("repeat") or 0)
    rounds = 0
    cursor = 0
    stopped = False
    try:
        while True:
            for acc_id in list(ids):
                worker = controller.worker(acc_id)
                bot = getattr(worker, "bot", None) if worker is not None else None
                account = controller.find(acc_id)
                name = getattr(account, "name", acc_id) if account else acc_id
                if bot is None:
                    state["failed"] = int(state.get("failed", 0)) + 1
                    state["error"] = "An account went offline."
                    continue

                for target in list(targets):
                    body = lines[cursor % len(lines)]
                    cursor += 1
                    body = (body.replace("{account}", str(name))
                                .replace("{target}", str(target)))
                    try:
                        user = bot.get_user(target)
                        if user is None:
                            user = await bot.fetch_user(target)
                        if user is None:
                            raise EngineError("that user does not exist",
                                              "not_found")
                        channel = getattr(user, "dm_channel", None)
                        if channel is None:
                            channel = await user.create_dm()
                        await channel.send(body)
                        state["sent"] = int(state.get("sent", 0)) + 1
                        state["error"] = ""
                        if account is not None:
                            account.note = ("Spam DM: " +
                                            str(state["sent"]) + " sent")
                    except asyncio.CancelledError:
                        raise
                    except Exception as exc:
                        state["failed"] = int(state.get("failed", 0)) + 1
                        state["error"] = _short(exc)
                        warn(f"spam dm {acc_id} -> {target}: {exc}")

                    state["note"] = ("Sent " + str(state.get("sent", 0)) +
                                     " · failed " + str(state.get("failed", 0)))
                    try:
                        controller.on_change()
                    except Exception:
                        pass
                    await asyncio.sleep(delay * random.uniform(0.85, 1.2))

            rounds += 1
            state["rounds"] = rounds
            if repeat and rounds >= repeat:
                break
    except asyncio.CancelledError:
        stopped = True
        raise
    finally:
        state["running"] = False
        if stopped:
            state["note"] = "Stopped"
        elif repeat and rounds >= repeat:
            state["note"] = ("Finished · " + str(state.get("sent", 0)) +
                             " sent, " + str(state.get("failed", 0)) +
                             " failed")
        if getattr(controller, "_spam_dm_task", None) is not None:
            controller._spam_dm_task = None
        try:
            controller.on_change()
        except Exception:
            pass
