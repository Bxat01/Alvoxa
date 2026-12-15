"""CAPTCHA challenges, and the one place that waits for a person to solve one.

Discord sometimes answers a request with "prove you are human" instead of
doing what was asked.  discord.py-self does not try to be clever about that:
it calls the callback it was given and waits for the answer, then retries the
request with the answer attached.

That callback is this module.  It parks the challenge somewhere the desktop
app can see it (the state snapshot) and then simply waits.  The app shows the
challenge in its own embedded browser; whatever the browser produces comes
back through ``submit`` and the original request carries on as if nothing had
happened.  Nothing is filled in automatically and no account is touched
without the person in front of the screen doing it.
"""

from __future__ import annotations

import asyncio
import uuid
from typing import Dict, List, Optional

from .log import info, warn
from .loop import LOOP


# How long a parked challenge waits before it gives up.  Five minutes is
# roughly "you went to find your phone, came back, and typed the code".
DEFAULT_TIMEOUT = 300.0


class Challenge:
    """One unsolved CAPTCHA."""

    __slots__ = ("id", "account_id", "account_name", "account_user_id",
                 "account_avatar", "service", "sitekey", "rqdata",
                 "rqtoken", "session_id", "invisible", "status", "message",
                 "future")

    def __init__(self, request_id: str, account, required) -> None:
        self.id = request_id
        self.account_id = str(getattr(account, "id", "") or "")
        self.account_name = str(getattr(account, "name", "") or "")
        self.account_user_id = str(getattr(account, "user_id", "") or "")
        self.account_avatar = str(getattr(account, "avatar", "") or "")
        self.service = str(getattr(required, "service", "hcaptcha") or "hcaptcha")
        self.sitekey = str(getattr(required, "sitekey", "") or "")
        self.rqdata = str(getattr(required, "rqdata", "") or "")
        self.rqtoken = str(getattr(required, "rqtoken", "") or "")
        self.session_id = str(getattr(required, "session_id", "") or "")
        self.invisible = bool(getattr(required, "should_serve_invisible", False))
        self.status = "solving"
        self.message = ""
        self.future: Optional[asyncio.Future] = None

    def state(self) -> dict:
        """The copy that travels to the desktop app."""
        return {
            "id": self.id,
            "account_id": self.account_id,
            "account_name": self.account_name,
            "account_user_id": self.account_user_id,
            "account_avatar": self.account_avatar,
            "service": self.service,
            "sitekey": self.sitekey,
            "rqdata": self.rqdata,
            "rqtoken": self.rqtoken,
            "invisible": self.invisible,
            "status": self.status,
            "message": self.message,
        }


class CaptchaAborted(Exception):
    """Raised when a challenge is given up on, so the request fails cleanly."""


class CaptchaBroker:
    def __init__(self, on_change) -> None:
        self.on_change = on_change
        self.controller = None            # set once the controller exists
        self.pending: Dict[str, Challenge] = {}
        self._order: List[str] = []
        self._timeout = DEFAULT_TIMEOUT

    # ------------------------------------------------------------------
    # the callback discord.py-self awaits
    # ------------------------------------------------------------------
    def handler(self, required, client):
        return self._ask(required, client)

    async def _ask(self, required, client) -> str:
        account = self._account_of(client)
        request = Challenge(uuid.uuid4().hex[:8], account, required)
        request.future = asyncio.get_running_loop().create_future()

        # A new challenge for the same account means Discord wants a fresh
        # answer; whatever was parked for that account is now dead.  This
        # also covers the case where Discord rejected the previous answer:
        # leaving the dead challenge in the queue would keep the window
        # showing something that can no longer be solved while the engine
        # waits on the new one.
        for previous in list(self.pending.values()):
            if previous.account_id == request.account_id:
                self._remove(previous.id)

        self.pending[request.id] = request
        self._order.append(request.id)
        info(f"captcha requested for "
             f"{request.account_name or request.account_id or 'an account'} "
             f"({request.service})")
        self._changed()

        try:
            return await asyncio.wait_for(request.future, self._timeout)
        except asyncio.TimeoutError:
            warn(f"captcha {request.id} was never answered")
            raise CaptchaAborted(
                "The verification was not completed in time.")
        finally:
            # Keep a submitted challenge visible until the operation that
            # triggered it reports Discord's decision.
            if request.status != "checking":
                self._remove(request.id)

    def _account_of(self, client):
        """Which account does this bot belong to?"""
        controller = self.controller
        if controller is None:
            return None
        for worker in list(controller.workers.values()):
            if worker.bot is client:
                return worker.acc
        return None

    # ------------------------------------------------------------------
    # answers, from the embedded browser
    # ------------------------------------------------------------------
    def submit(self, request_id: str, key: str) -> dict:
        key = (key or "").strip()
        if not key:
            raise ValueError("The browser did not return a solution.")
        request = self.pending.get(request_id)
        if request is None or request.future is None:
            # The request was answered, timed out, or cancelled while the
            # person was still looking at it.  Not an error worth shouting
            # about - the retry below will simply ask for another one.
            return {"ok": False, "message": "That challenge is no longer waiting."}
        if not request.future.done():
            request.status = "checking"
            LOOP.loop.call_soon_threadsafe(request.future.set_result, key)
        info(f"captcha {request_id} answered")
        self._changed()
        return {"ok": True, "message": "Response sent; waiting for Discord to check it."}

    def cancel(self, request_id: str) -> dict:
        request = self.pending.get(request_id)
        if request is None or request.future is None:
            return {"ok": False, "message": "Nothing to cancel."}
        if request.status != "solving":
            self._remove(request_id)
            return {"ok": True, "message": "Closed."}
        if not request.future.done():
            LOOP.loop.call_soon_threadsafe(
                request.future.set_exception,
                CaptchaAborted("The verification was cancelled."))
        return {"ok": True, "message": "Cancelled."}

    def finish_account(self, account_id: str, accepted: bool,
                       message: str = "") -> None:
        """Publish the result after the original Discord operation finishes."""
        for request in list(self.pending.values()):
            if request.account_id != str(account_id) or request.status != "checking":
                continue
            request.status = "accepted" if accepted else "rejected"
            request.message = message or (
                "Discord accepted the response." if accepted
                else "Discord did not accept the response.")
            self._changed()
            # Either way the challenge is finished.  A rejection stays on
            # screen for a moment so the wording can be read, then it makes
            # room for the next challenge (Discord usually asks again).
            LOOP.loop.call_later(3.0 if accepted else 6.0, self._remove,
                                 request.id)

    def _remove(self, request_id: str) -> None:
        self.pending.pop(request_id, None)
        if request_id in self._order:
            self._order.remove(request_id)
        self._changed()

    # ------------------------------------------------------------------
    def status(self) -> dict:
        # Newest first: a challenge that just arrived is the one a person can
        # still answer.  An older one is either waiting for Discord's verdict
        # or already dead, and must not hide the live one.
        first = self._order[-1] if self._order else None
        return {
            "pending": len(self.pending),
            "request": self.pending[first].state() if first else None,
        }

    def _changed(self) -> None:
        try:
            self.on_change()
        except Exception:
            pass
