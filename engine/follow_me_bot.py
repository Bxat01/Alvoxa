from __future__ import annotations

import asyncio

from .deps import discord
from .log import error, info, warn


class FollowMeBot:
    """Authorized bot listener for an explicitly configured creator channel."""

    CONFIRM_TIMEOUT = 10.0

    def __init__(self, token: str, on_ready=None, on_error=None,
                 on_state=None, creator_channel_id: str = "",
                 creator_user_id: str = "",
                 creator_enabled: bool = False) -> None:
        self.token = token.strip()
        self.on_ready = on_ready
        self.on_error = on_error
        self.on_state = on_state
        self.creator_channel_id = str(creator_channel_id or "").strip()
        self.creator_user_id = str(creator_user_id or "").strip()
        self.creator_user_ids = {
            user_id.strip() for user_id in self.creator_user_id.split(",")
            if user_id.strip()
        }
        self.creator_enabled = bool(creator_enabled)
        self.client = None
        self.status = "Starting"
        self._locks = {}
        self._destinations = {}
        self._pending = {}
        self._handled_creator_entries = set()
        self._operations = set()

    def _set_status(self, message: str) -> None:
        self.status = message
        if self.on_state is not None:
            self.on_state(message)

    @staticmethod
    def _channel_id(channel) -> str:
        return str(getattr(channel, "id", "") or "")

    @staticmethod
    def _guild_id(member, before, after) -> str:
        guild = (getattr(member, "guild", None)
                 or getattr(getattr(after, "channel", None), "guild", None)
                 or getattr(getattr(before, "channel", None), "guild", None))
        return str(getattr(guild, "id", "") or "")

    def _build(self):
        if discord is None:
            raise RuntimeError("Discord library is not available")
        intents = discord.Intents.default()
        intents.guilds = True
        intents.voice_states = True
        client = discord.Client(intents=intents)
        self.client = client

        @client.event
        async def on_ready():
            user = client.user
            if user is None or not getattr(user, "bot", False):
                self.creator_enabled = False
                message = (
                    "Rejected authentication: the connected identity is not a bot.")
                self._set_status(message)
                warn("Follow Me rejected a non-bot identity")
                if self.on_error:
                    self.on_error(message)
                await client.close()
                return
            name = user.name
            self._set_status("Connected as " + name)
            info("Follow Me bot connected as %s" % name)
            if self.on_ready:
                self.on_ready(name)

        @client.event
        async def on_voice_state_update(member, before, after):
            task = asyncio.current_task()
            if task is not None:
                self._operations.add(task)
            try:
                await self._on_voice_state_update(member, before, after)
            finally:
                if task is not None:
                    self._operations.discard(task)

        @client.event
        async def on_error(event_method, *args, **kwargs):
            message = "%s failed" % event_method
            warn("Follow Me bot %s" % message)
            if self.on_error:
                self.on_error(message)

        return client

    async def _on_voice_state_update(self, member, before, after) -> None:
        guild_id = self._guild_id(member, before, after)
        user_id = str(getattr(member, "id", "") or "")
        route_key = (guild_id, user_id)
        before_id = self._channel_id(getattr(before, "channel", None))
        after_channel = getattr(after, "channel", None)
        after_id = self._channel_id(after_channel)
        pending = self._pending.get(route_key)

        if pending is not None:
            if after_id and after_id == pending.get("destination_id"):
                pending["confirmed"].set()
                pending["channel"] = after_channel
                info("creator route confirmed user=%s guild=%s channel=%s" %
                     (user_id, guild_id, after_id))
                return
            if after_id == self.creator_channel_id:
                return
            if not after_id:
                pending["disconnected"].set()
                warn("creator route cancelled after user disconnect user=%s "
                     "guild=%s" % (user_id, guild_id))
                return
            pending["disconnected"].set()
            return

        if (before_id and before_id != after_id
                and before_id == self._destinations.get(route_key)):
            self._destinations.pop(route_key, None)
            self._handled_creator_entries.discard(route_key)
            await self._delete_empty_channel(
                getattr(before, "channel", None),
                "Cleaning up an empty temporary creator room")
        if before_id == self.creator_channel_id and after_id != before_id:
            self._handled_creator_entries.discard(route_key)

        if (not self.creator_enabled
                or not self.creator_channel_id
                or user_id not in self.creator_user_ids):
            return

        if after_id != self.creator_channel_id:
            return
        if before_id == self.creator_channel_id:
            return

        lock = self._locks.get(route_key)
        if lock is None:
            lock = asyncio.Lock()
            self._locks[route_key] = lock

        async with lock:
            if route_key in self._destinations:
                info("duplicate creator event ignored user=%s guild=%s "
                     "destination=%s" %
                     (user_id, guild_id, self._destinations[route_key]))
                return
            if route_key in self._pending:
                return

            if route_key in self._handled_creator_entries:
                info("duplicate creator entry ignored user=%s guild=%s" %
                     (user_id, guild_id))
                return

            current_channel = getattr(
                getattr(member, "voice", None), "channel", None)
            if self._channel_id(current_channel) != self.creator_channel_id:
                info("stale creator event ignored user=%s guild=%s current=%s" %
                     (user_id, guild_id, self._channel_id(current_channel)))
                return
            self._handled_creator_entries.add(route_key)

            guild = getattr(member, "guild", None)
            if guild is None and after_channel is not None:
                guild = getattr(after_channel, "guild", None)
            if guild is None:
                self._set_status("Creator route failed: server unavailable.")
                warn("creator route failed: guild unavailable user=%s" % user_id)
                return

            creator = after_channel
            if creator is None:
                try:
                    creator = guild.get_channel(int(self.creator_channel_id))
                except (TypeError, ValueError):
                    creator = None
            if creator is None or self._channel_id(creator) != self.creator_channel_id:
                self._set_status("Creator route failed: channel unavailable.")
                warn("creator route failed: creator channel unavailable "
                     "guild=%s channel=%s" %
                     (guild_id, self.creator_channel_id))
                return

            bot_member = getattr(guild, "me", None)
            permissions = (creator.permissions_for(bot_member)
                           if bot_member is not None else None)
            if (permissions is None
                    or not getattr(permissions, "manage_channels", False)
                    or not getattr(permissions, "move_members", False)
                    or not getattr(permissions, "view_channel", False)):
                self._set_status(
                    "Creator route failed: grant View Channel, Manage Channels, "
                    "and Move Members.")
                warn("creator route denied: bot lacks creator-channel access, "
                     "Manage Channels, or "
                     "Move Members in guild=%s" % guild_id)
                return

            pending = {
                "destination_id": "",
                "confirmed": asyncio.Event(),
                "disconnected": asyncio.Event(),
                "channel": None,
            }
            self._pending[route_key] = pending
            created = None
            self._set_status("Creating a temporary room for user " + user_id)
            info("creator route creating room user=%s guild=%s creator=%s" %
                 (user_id, guild_id, self.creator_channel_id))

            try:
                overwrites = dict(getattr(creator, "overwrites", {}) or {})
                overwrites[member] = discord.PermissionOverwrite(
                    view_channel=True, connect=True)
                name = (getattr(member, "display_name", None)
                        or getattr(member, "name", None)
                        or "member")
                created = await guild.create_voice_channel(
                    "Room - " + str(name)[:85],
                    category=getattr(creator, "category", None),
                    overwrites=overwrites,
                    reason="Authorized creator-channel routing")
                destination_id = self._channel_id(created)
                if not destination_id:
                    raise RuntimeError("Discord returned no destination channel ID")
                pending["destination_id"] = destination_id
                info("creator route room created user=%s guild=%s destination=%s" %
                     (user_id, guild_id, destination_id))

                if pending["disconnected"].is_set():
                    await self._delete_empty_channel(
                        created, "Cleaning up an unconfirmed creator route")
                    self._set_status("Creator route cancelled: user disconnected.")
                    return

                self._set_status("Moving user " + user_id + " to room " +
                                 destination_id)
                await member.move_to(
                    created, reason="Authorized creator-channel routing")
                if not pending["confirmed"].is_set():
                    await self._wait_for_confirmation(pending)

                if pending["disconnected"].is_set():
                    await self._delete_empty_channel(
                        created, "Cleaning up an unconfirmed creator route")
                    self._set_status("Creator route cancelled: user disconnected.")
                    return

                actual_channel = (
                    pending["channel"] if pending["confirmed"].is_set()
                    else self._actual_channel(guild, member))
                if self._channel_id(actual_channel) != destination_id:
                    await self._delete_empty_channel(
                        created, "Cleaning up a cancelled creator route")
                    self._set_status(
                        "Creator route failed: Discord did not confirm the move.")
                    warn("creator route move unconfirmed user=%s guild=%s "
                         "expected=%s actual=%s" %
                         (user_id, guild_id, destination_id,
                          self._channel_id(actual_channel)))
                    return

                self._destinations[route_key] = destination_id
                self._set_status("User " + user_id + " is in room " +
                                 destination_id)
                info("creator route completed user=%s guild=%s destination=%s" %
                     (user_id, guild_id, destination_id))
            except asyncio.CancelledError:
                if created is not None:
                    await self._delete_empty_channel(
                        created, "Cleaning up a cancelled creator route")
                raise
            except Exception as exc:
                actual_channel = (
                    pending["channel"] if pending["confirmed"].is_set()
                    else self._actual_channel(guild, member))
                actual_id = self._channel_id(actual_channel)
                if created is not None and actual_id == self._channel_id(created):
                    self._destinations[route_key] = actual_id
                    self._set_status("User " + user_id + " is in room " + actual_id)
                    warn("creator route request ended with an error after the "
                         "voice event confirmed user=%s destination=%s: %s" %
                         (user_id, actual_id, exc))
                    return
                if created is not None and actual_id != self._channel_id(created):
                    await self._delete_empty_channel(
                        created, "Cleaning up a failed creator route")
                self._set_status("Creator route failed: " + str(exc))
                error("creator route failed user=%s guild=%s: %s" %
                      (user_id, guild_id, exc))
                if self.on_error:
                    self.on_error("Creator route failed: " + str(exc))
            finally:
                if self._pending.get(route_key) is pending:
                    self._pending.pop(route_key, None)
                if pending["disconnected"].is_set():
                    self._handled_creator_entries.discard(route_key)

    async def _wait_for_confirmation(self, pending) -> None:
        confirmed = asyncio.create_task(pending["confirmed"].wait())
        disconnected = asyncio.create_task(pending["disconnected"].wait())
        try:
            done, _ = await asyncio.wait(
                (confirmed, disconnected),
                timeout=self.CONFIRM_TIMEOUT,
                return_when=asyncio.FIRST_COMPLETED)
            if not done:
                raise RuntimeError("Timed out waiting for the voice move event")
        finally:
            for task in (confirmed, disconnected):
                if not task.done():
                    task.cancel()
            await asyncio.gather(confirmed, disconnected,
                                 return_exceptions=True)

    @staticmethod
    def _actual_channel(guild, member):
        current = getattr(getattr(member, "voice", None), "channel", None)
        if current is not None:
            return current
        getter = getattr(guild, "get_member", None)
        cached = getter(member.id) if getter is not None else None
        return getattr(getattr(cached, "voice", None), "channel", None)

    async def _delete_empty_channel(self, channel, reason: str) -> None:
        if channel is None or list(getattr(channel, "members", []) or []):
            return
        delete = getattr(channel, "delete", None)
        if delete is None:
            return
        try:
            await delete(reason=reason)
            info("creator route removed an empty temporary room channel=%s" %
                 self._channel_id(channel))
        except Exception as exc:
            warn("creator route could not remove empty room %s: %s" %
                 (self._channel_id(channel), exc))

    async def start(self) -> None:
        if not self.token:
            raise RuntimeError("Bot token is required")
        if self.creator_enabled and (
                not self.creator_channel_id.isdigit()
                or not self.creator_user_ids
                or any(not user_id.isdigit()
                       for user_id in self.creator_user_ids)):
            raise RuntimeError(
                "Creator routing needs a numeric channel ID and user ID")
        await self._build().start(self.token)

    async def close(self) -> None:
        operations = list(self._operations)
        for task in operations:
            if task is not asyncio.current_task():
                task.cancel()
        if operations:
            await asyncio.gather(
                *(task for task in operations
                  if task is not asyncio.current_task()),
                return_exceptions=True)

        client = self.client
        if client is not None:
            for (guild_id, _), channel_id in list(self._destinations.items()):
                try:
                    guild = client.get_guild(int(guild_id))
                    channel = (guild.get_channel(int(channel_id))
                               if guild is not None else None)
                except (TypeError, ValueError):
                    channel = None
                await self._delete_empty_channel(
                    channel, "Cleaning up an empty room during bot shutdown")
            await client.close()
        self._destinations.clear()
        self._pending.clear()
        self._handled_creator_entries.clear()
