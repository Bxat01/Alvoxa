import asyncio
import unittest
from types import SimpleNamespace
from unittest.mock import patch

from engine.follow_me_bot import FollowMeBot


class FakeClient:
    def __init__(self, intents):
        self.intents = intents
        self.user = SimpleNamespace(name="Authorized bot", bot=True)
        self.events = {}
        self.closed = False

    def event(self, callback):
        self.events[callback.__name__] = callback
        return callback

    def get_guild(self, guild_id):
        return getattr(self, "guild", None)

    async def close(self):
        self.closed = True


class FakeDiscord:
    @staticmethod
    def Intents_default():
        return SimpleNamespace()

    class Intents:
        @staticmethod
        def default():
            return SimpleNamespace()

    @staticmethod
    def PermissionOverwrite(**values):
        return values

    @staticmethod
    def Client(intents):
        return FakeClient(intents)


class FakeChannel:
    def __init__(self, channel_id, guild, members=None):
        self.id = channel_id
        self.guild = guild
        self.members = members or []
        self.category = object()
        self.overwrites = {}
        self.deleted = False

    def permissions_for(self, member):
        return SimpleNamespace(
            view_channel=True, manage_channels=True, move_members=True)

    async def delete(self, reason=None):
        self.deleted = True


class FakeGuild:
    def __init__(self, channel_id, create_gate=None, create_error=None):
        self.id = 70
        self.me = SimpleNamespace(guild_permissions=SimpleNamespace(
            manage_channels=True, move_members=True))
        self.create_gate = create_gate
        self.create_error = create_error
        self.created = []
        self.create_started = asyncio.Event()
        self.channels = {}
        self.members = {}
        self.creator = FakeChannel(channel_id, self)
        self.channels[channel_id] = self.creator
        self.client = None

    def get_channel(self, channel_id):
        return self.channels.get(channel_id)

    def get_member(self, user_id):
        return self.members.get(user_id)

    async def create_voice_channel(self, name, category=None,
                                   overwrites=None, reason=None):
        self.create_started.set()
        if self.create_gate is not None:
            await self.create_gate.wait()
        if self.create_error is not None:
            raise self.create_error
        channel = FakeChannel(900 + len(self.created), self)
        channel.name = name
        channel.category = category
        channel.overwrites = overwrites or {}
        self.created.append(channel)
        self.channels[channel.id] = channel
        return channel


class FakeMember:
    def __init__(self, guild, user_id=42):
        self.id = user_id
        self.guild = guild
        self.name = "Test user"
        self.display_name = "Test user"
        self.voice = SimpleNamespace(channel=guild.creator)
        self.move_count = 0
        self.move_error = None
        self.client = None
        guild.members[user_id] = self
        guild.creator.members.append(self)

    async def move_to(self, channel, reason=None):
        self.move_count += 1
        if self.move_error is not None:
            raise self.move_error
        before_channel = self.voice.channel
        if self in getattr(before_channel, "members", []):
            before_channel.members.remove(self)
        channel.members.append(self)
        self.voice.channel = channel
        await self.client.events["on_voice_state_update"](
            self, SimpleNamespace(channel=before_channel),
            SimpleNamespace(channel=channel))


class FollowMeBotCreatorRouteTests(unittest.IsolatedAsyncioTestCase):
    def setUp(self):
        self.discord_patch = patch("engine.follow_me_bot.discord", FakeDiscord)
        self.discord_patch.start()
        self.addCleanup(self.discord_patch.stop)

    def make_bot(self, guild):
        bot = FollowMeBot(
            "bot-token", creator_channel_id="10",
            creator_user_id="42", creator_enabled=True)
        client = bot._build()
        guild.client = client
        client.guild = guild
        member = FakeMember(guild)
        member.client = client
        return bot, client, member

    async def enter_creator(self, client, member):
        await client.events["on_voice_state_update"](
            member, SimpleNamespace(channel=None),
            SimpleNamespace(channel=member.guild.creator))

    async def test_creator_join_creates_one_room_and_confirms_move(self):
        guild = FakeGuild(10)
        bot, client, member = self.make_bot(guild)

        await self.enter_creator(client, member)

        self.assertEqual(len(guild.created), 1)
        destination = guild.created[0]
        self.assertIs(member.voice.channel, destination)
        self.assertEqual(member.move_count, 1)
        self.assertEqual(bot._destinations[(str(guild.id), str(member.id))],
                         str(destination.id))

    async def test_duplicate_creator_events_create_only_one_destination(self):
        gate = asyncio.Event()
        guild = FakeGuild(10, create_gate=gate)
        bot, client, member = self.make_bot(guild)

        first = asyncio.create_task(self.enter_creator(client, member))
        await guild.create_started.wait()
        duplicate = asyncio.create_task(self.enter_creator(client, member))
        await asyncio.sleep(0)
        gate.set()
        await asyncio.gather(first, duplicate)

        self.assertEqual(len(guild.created), 1)
        self.assertEqual(member.move_count, 1)
        self.assertIs(member.voice.channel, guild.created[0])

    async def test_voice_update_in_destination_does_not_route_back(self):
        guild = FakeGuild(10)
        bot, client, member = self.make_bot(guild)
        await self.enter_creator(client, member)
        destination = guild.created[0]

        await client.events["on_voice_state_update"](
            member, SimpleNamespace(channel=destination),
            SimpleNamespace(channel=destination, self_mute=True))

        self.assertIs(member.voice.channel, destination)
        self.assertEqual(member.move_count, 1)
        self.assertEqual(bot._destinations[(str(guild.id), str(member.id))],
                         str(destination.id))

    async def test_failed_move_is_not_reported_as_success_and_room_is_cleaned(self):
        guild = FakeGuild(10)
        bot, client, member = self.make_bot(guild)
        member.move_error = RuntimeError("move permission denied")

        await self.enter_creator(client, member)

        self.assertEqual(member.voice.channel, guild.creator)
        self.assertEqual(member.move_count, 1)
        self.assertTrue(guild.created[0].deleted)
        self.assertNotIn((str(guild.id), str(member.id)), bot._destinations)
        self.assertIn("failed", bot.status.lower())
        await self.enter_creator(client, member)
        self.assertEqual(len(guild.created), 1)
        self.assertEqual(member.move_count, 1)

    async def test_disconnect_during_creation_cancels_the_pending_move(self):
        gate = asyncio.Event()
        guild = FakeGuild(10, create_gate=gate)
        bot, client, member = self.make_bot(guild)

        route = asyncio.create_task(self.enter_creator(client, member))
        await guild.create_started.wait()
        member.voice.channel.members.remove(member)
        member.voice.channel = None
        await client.events["on_voice_state_update"](
            member, SimpleNamespace(channel=guild.creator),
            SimpleNamespace(channel=None))
        gate.set()
        await route

        self.assertEqual(member.move_count, 0)
        self.assertEqual(len(guild.created), 1)
        self.assertTrue(guild.created[0].deleted)
        self.assertNotIn((str(guild.id), str(member.id)), bot._destinations)

    async def test_two_users_use_independent_route_locks(self):
        gate = asyncio.Event()
        guild = FakeGuild(10, create_gate=gate)
        bot, client, first_member = self.make_bot(guild)
        second_member = FakeMember(guild, user_id=43)
        second_member.client = client
        bot.creator_user_id = "42,43"
        bot.creator_user_ids = {"42", "43"}

        first = asyncio.create_task(self.enter_creator(client, first_member))
        second = asyncio.create_task(self.enter_creator(client, second_member))
        await asyncio.wait_for(guild.create_started.wait(), timeout=1)
        await asyncio.sleep(0)
        gate.set()
        await asyncio.gather(first, second)

        self.assertEqual(len(guild.created), 2)
        self.assertEqual(first_member.move_count, 1)
        self.assertEqual(second_member.move_count, 1)
        self.assertIsNot(first_member.voice.channel, second_member.voice.channel)

    async def test_manual_move_after_room_does_not_trigger_a_return(self):
        guild = FakeGuild(10)
        bot, client, member = self.make_bot(guild)
        await self.enter_creator(client, member)
        destination = guild.created[0]
        other = FakeChannel(777, guild, members=[])
        destination.members.remove(member)
        other.members.append(member)
        member.voice.channel = other

        await client.events["on_voice_state_update"](
            member, SimpleNamespace(channel=destination),
            SimpleNamespace(channel=other))

        self.assertIs(member.voice.channel, other)
        self.assertEqual(member.move_count, 1)
        self.assertNotIn((str(guild.id), str(member.id)), bot._destinations)

    async def test_duplicate_failed_join_is_not_retried_until_a_new_entry(self):
        guild = FakeGuild(10)
        bot, client, member = self.make_bot(guild)
        member.move_error = RuntimeError("move denied")

        await self.enter_creator(client, member)
        await self.enter_creator(client, member)

        self.assertEqual(len(guild.created), 1)
        self.assertEqual(member.move_count, 1)
        self.assertEqual(member.voice.channel, guild.creator)

    async def test_create_permission_failure_does_not_attempt_a_move(self):
        guild = FakeGuild(10, create_error=RuntimeError("missing permissions"))
        bot, client, member = self.make_bot(guild)

        await self.enter_creator(client, member)

        self.assertEqual(member.move_count, 0)
        self.assertEqual(member.voice.channel, guild.creator)
        self.assertEqual(guild.created, [])
        self.assertIn("failed", bot.status.lower())

    async def test_non_bot_identity_is_rejected(self):
        guild = FakeGuild(10)
        bot, client, member = self.make_bot(guild)
        client.user.bot = False

        await client.events["on_ready"]()
        await self.enter_creator(client, member)

        self.assertFalse(bot.creator_enabled)
        self.assertEqual(guild.created, [])
        self.assertEqual(member.move_count, 0)
        self.assertTrue(client.closed)

    async def test_close_cancels_bot_and_preserves_occupied_room(self):
        guild = FakeGuild(10)
        bot, client, member = self.make_bot(guild)
        await self.enter_creator(client, member)
        destination = guild.created[0]

        await bot.close()

        self.assertIs(member.voice.channel, destination)
        self.assertFalse(destination.deleted)
        self.assertTrue(client.closed)
        self.assertEqual(bot._destinations, {})


if __name__ == "__main__":
    unittest.main()
