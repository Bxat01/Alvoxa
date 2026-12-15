import asyncio
import threading
import time
import unittest
from types import SimpleNamespace
from unittest.mock import patch

from engine.controller import Controller
from engine.audio import PlaybackSession
from engine.worker import AccountWorker


class VoiceStabilityTests(unittest.IsolatedAsyncioTestCase):
    async def test_unrelated_accounts_join_voice_concurrently(self):
        state = {"active": 0, "max_active": 0, "started": []}

        class Worker:
            async def connect_voice(self, guild_id, channel_id, mute, deaf):
                state["started"].append(time.monotonic())
                state.setdefault("targets", []).append(
                    (guild_id, channel_id, mute, deaf))
                state["active"] += 1
                state["max_active"] = max(state["max_active"], state["active"])
                await asyncio.sleep(0.6)
                state["active"] -= 1

        controller = object.__new__(Controller)
        controller._route_tasks = {}
        controller.accounts = [
            SimpleNamespace(id="one"),
            SimpleNamespace(id="two"),
        ]
        controller.workers = {"one": Worker(), "two": Worker()}

        await controller._join_voice_many(
            ["one", "two"], "guild", "channel", False, False, True)

        self.assertEqual(state["max_active"], 2)
        self.assertLess(abs(state["started"][0] - state["started"][1]), 0.15)

    async def test_new_voice_target_supersedes_the_old_join_without_cancelling_the_caller(self):
        started = asyncio.Event()
        release = asyncio.Event()
        joined = []
        account = SimpleNamespace(
            id="one", name="One", auto_rejoin=True, last_intent_guild=None,
            last_intent_channel=None)
        worker = AccountWorker(account, lambda: None)
        worker.bot = object()

        async def connect_target(guild_id, channel_id, mute, deaf):
            if channel_id == "old":
                started.set()
                await release.wait()
            joined.append((guild_id, channel_id, mute, deaf))

        worker._connect_voice = connect_target
        old_join = asyncio.create_task(
            worker.connect_voice("guild", "old", False, False))
        await started.wait()
        await worker.connect_voice("guild", "new", False, False)

        # The superseded join ends quietly.  Cancelling the caller here was
        # what killed spam routes after a rejoin; the route loop must survive.
        await old_join
        self.assertEqual(joined, [("guild", "new", False, False)])

    async def test_duplicate_voice_target_joins_share_the_active_attempt(self):
        started = asyncio.Event()
        release = asyncio.Event()
        calls = []
        account = SimpleNamespace(
            id="one", name="One", auto_rejoin=True, last_intent_guild=None,
            last_intent_channel=None)
        worker = AccountWorker(account, lambda: None)
        worker.bot = object()

        async def connect_target(guild_id, channel_id, mute, deaf):
            calls.append((guild_id, channel_id, mute, deaf))
            started.set()
            await release.wait()

        worker._connect_voice = connect_target
        first_join = asyncio.create_task(
            worker.connect_voice("guild", "same", False, False))
        await started.wait()
        duplicate_join = asyncio.create_task(
            worker.connect_voice("guild", "same", False, False))
        await asyncio.sleep(0)

        self.assertEqual(len(calls), 1)
        self.assertFalse(first_join.cancelled())

        release.set()
        await asyncio.gather(first_join, duplicate_join)
        self.assertEqual(calls, [("guild", "same", False, False)])

    async def test_normal_follow_updates_reconnect_target_after_external_move(self):
        account = SimpleNamespace(
            id="one", name="One", follow_voice_moves=True,
            last_intent_guild="original-guild",
            last_intent_channel="original-channel",
            last_intent_mute=False, last_intent_deaf=False,
            voice_guild_id=None, voice_channel_id=None,
            voice_channel_name="", voice_member_count=0,
            self_mute=False, self_deaf=False, error="", note="")

        class Bot:
            user = SimpleNamespace(id=1)

            def event(self, callback):
                setattr(self, callback.__name__, callback)
                return callback

        worker = AccountWorker(account, lambda: None)
        worker.bot = Bot()
        worker._bind(worker.bot)
        moved_channel = SimpleNamespace(
            id=3, name="Moved", guild=SimpleNamespace(id=2), members=[])
        member = SimpleNamespace(id=1)
        after = SimpleNamespace(
            channel=moved_channel, self_mute=True, self_deaf=False)

        await worker.bot.on_voice_state_update(
            member, SimpleNamespace(channel=None), after)

        self.assertEqual(account.last_intent_guild, "2")
        self.assertEqual(account.last_intent_channel, "3")
        self.assertTrue(account.last_intent_mute)
        self.assertFalse(account.last_intent_deaf)

    async def test_normal_follow_does_not_rejoin_the_old_wire_mid_move(self):
        account = SimpleNamespace(
            id="one", name="One", follow_voice_moves=True, auto_rejoin=True,
            last_intent_guild="old-guild", last_intent_channel="old-channel",
            last_intent_mute=False, last_intent_deaf=False,
            voice_guild_id="old-guild", voice_channel_id="old-channel",
            voice_channel_name="Old", voice_member_count=0,
            self_mute=False, self_deaf=False, playing=False,
            error="", note="")

        class Bot:
            user = SimpleNamespace(id=1)

            def event(self, callback):
                setattr(self, callback.__name__, callback)
                return callback

        worker = AccountWorker(account, lambda: None)
        worker.bot = Bot()
        worker._bind(worker.bot)
        member = SimpleNamespace(id=1)

        await worker.bot.on_voice_state_update(
            member, SimpleNamespace(channel=SimpleNamespace(name="Old")),
            SimpleNamespace(channel=None))

        self.assertFalse(account.auto_rejoin)
        self.assertIsNone(account.last_intent_guild)
        self.assertIsNone(account.last_intent_channel)

        destination = SimpleNamespace(
            id=3, name="New", guild=SimpleNamespace(id=2), members=[])
        await worker.bot.on_voice_state_update(
            member, SimpleNamespace(channel=None),
            SimpleNamespace(channel=destination, self_mute=False,
                            self_deaf=True))

        self.assertTrue(account.auto_rejoin)
        self.assertEqual(account.last_intent_guild, "2")
        self.assertEqual(account.last_intent_channel, "3")

    async def test_voice_moves_without_normal_follow_keep_reconnect_target(self):
        account = SimpleNamespace(
            id="one", name="One", follow_voice_moves=False,
            last_intent_guild="original-guild",
            last_intent_channel="original-channel",
            voice_guild_id=None, voice_channel_id=None,
            voice_channel_name="", voice_member_count=0,
            self_mute=False, self_deaf=False, error="", note="")

        class Bot:
            user = SimpleNamespace(id=1)

            def event(self, callback):
                setattr(self, callback.__name__, callback)
                return callback

        worker = AccountWorker(account, lambda: None)
        worker.bot = Bot()
        worker._bind(worker.bot)
        moved_channel = SimpleNamespace(
            id=3, name="Moved", guild=SimpleNamespace(id=2), members=[])
        await worker.bot.on_voice_state_update(
            SimpleNamespace(id=1), SimpleNamespace(channel=None),
            SimpleNamespace(channel=moved_channel, self_mute=False,
                            self_deaf=False))

        self.assertEqual(account.last_intent_guild, "original-guild")
        self.assertEqual(account.last_intent_channel, "original-channel")

    async def test_stop_cancels_audio_that_is_still_being_prepared(self):
        building = asyncio.Event()
        release = asyncio.Event()
        state = {"started": False, "cleaned": False}

        class Source:
            def cleanup(self):
                state["cleaned"] = True

        class Worker:
            async def build_playback(self, path, volume, boost, loop=False, start=0.0):
                state["prepared"] = (path, volume, boost, loop, start)
                building.set()
                await release.wait()
                return Source()

            def start_playback(self, source, path, volume, boost):
                state["start_path"] = (path, volume, boost, source)
                state["started"] = True
                return True

        controller = object.__new__(Controller)
        controller._playback_request_id = 1
        controller.accounts = [SimpleNamespace(id="one", playing=False)]
        controller.workers = {"one": Worker()}
        controller.session = PlaybackSession()
        controller.on_change = lambda: None

        task = asyncio.create_task(controller._play_many(
            ["one"], "track.mp3", 1.0, 1.0, False, request_id=1))
        await building.wait()
        controller._playback_request_id += 1
        release.set()
        await task

        self.assertFalse(state["started"])
        self.assertTrue(state["cleaned"])

    async def test_stop_targets_accounts_that_are_actually_playing(self):
        stopped = []
        account_playing = SimpleNamespace(id="playing", playing=True)
        account_stale = SimpleNamespace(id="stale", playing=False)

        class Worker:
            def __init__(self, account):
                self.account = account

            def stop_playback(self):
                stopped.append(self.account.id)
                self.account.playing = False

        controller = object.__new__(Controller)
        controller.accounts = [account_playing, account_stale]
        controller.workers = {
            "playing": Worker(account_playing),
            "stale": Worker(account_stale),
        }
        controller.session = PlaybackSession()
        controller.on_change = lambda: None

        await controller._stop_many(None)

        self.assertEqual(stopped, ["playing"])

    async def test_queued_reconnect_does_not_replace_new_playback_state(self):
        account = SimpleNamespace(id="one", name="One", playing=True, error="")
        worker = AccountWorker(account, lambda: None)
        source = object()
        worker._playback_generation = 2
        worker._source = source

        worker._finish_playback(1, RuntimeError("old player ended"))

        self.assertTrue(account.playing)
        self.assertIs(worker._source, source)
        self.assertEqual(account.error, "")

        worker._finish_playback(2, None)

        self.assertFalse(account.playing)
        self.assertIsNone(worker._source)

    def test_voice_retries_use_exponential_backoff_with_a_cap(self):
        account = SimpleNamespace(id="one", name="One")
        worker = AccountWorker(account, lambda: None)
        delays = []

        with patch("engine.worker.info"):
            for _ in range(6):
                before = time.monotonic()
                worker._defer_rejoin()
                delays.append(round(worker._next_rejoin_at - before))

        self.assertEqual(delays, [5.0, 10.0, 20.0, 40.0, 60.0, 60.0])

    async def test_seek_restarts_only_accounts_that_are_playing(self):
        started = []
        built = []

        class Session:
            def __init__(self):
                self.lock = threading.RLock()
                self.path = "track.mp3"
                self.volume = 1.0
                self.boost = 1.0
                self.loop = False
                self.duration = 90.0
                self.position_value = 10.0

            def load(self, path, volume, boost, loop, start=0.0):
                self.position_value = start

        class Worker:
            def __init__(self, account_id):
                self.account_id = account_id

            async def build_playback(self, path, volume, boost, loop=False, start=0.0):
                built.append(self.account_id)
                return object()

            def start_playback(self, source, path, volume, boost):
                started.append(self.account_id)
                return True

        active = SimpleNamespace(id="active", playing=True, voice_channel_id="one")
        idle = SimpleNamespace(id="idle", playing=False, voice_channel_id="two")
        controller = object.__new__(Controller)
        controller.session = Session()
        controller.accounts = [active, idle]
        controller.workers = {
            "active": Worker("active"),
            "idle": Worker("idle"),
        }
        controller._playback_request_id = 0
        controller.on_change = lambda: None
        tasks = []

        with patch("engine.controller.LOOP.submit",
                   side_effect=lambda coroutine: tasks.append(
                       asyncio.create_task(coroutine))):
            controller.seek_to(35.0)
            await asyncio.gather(*tasks)

        self.assertEqual(controller.session.position_value, 35.0)
        self.assertEqual(built, ["active"])
        self.assertEqual(started, ["active"])


if __name__ == "__main__":
    unittest.main()
