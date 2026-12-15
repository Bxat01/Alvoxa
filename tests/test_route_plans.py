import asyncio
import unittest
from types import SimpleNamespace

from engine.commands import cmd_voice_route
from engine.controller import Controller
from engine.errors import EngineError
from engine.guilds import voice_channels


class RoutePlanTests(unittest.IsolatedAsyncioTestCase):
    def make_controller(self, account, worker):
        controller = object.__new__(Controller)
        controller.accounts = [account]
        controller.workers = {account.id: worker}
        controller._route_tasks = {}
        controller._route_modes = {}
        controller.on_change = lambda: None
        return controller

    async def test_move_once_visits_each_step_and_stops(self):
        account = SimpleNamespace(
            id="one", name="One", logged_in=True, voice_channel_id=None,
            self_mute=False, self_deaf=False, auto_rejoin=False, note="", error="")
        joined = []

        class Worker:
            async def connect_voice(self, guild_id, channel_id, mute, deaf):
                joined.append(channel_id)
                account.voice_channel_id = channel_id

        controller = self.make_controller(account, Worker())
        await controller._run_route_plan({
            "id": account.id,
            "mode": "sequence_once",
            "interval": 0,
            "steps": [
                ("guild", "first", "First"),
                ("guild", "second", "Second"),
            ],
        })

        self.assertEqual(joined, ["first", "second"])
        self.assertEqual(controller._route_tasks, {})
        self.assertEqual(account.note, "")

    async def test_normal_joins_first_wire_then_follows_manual_moves(self):
        account = SimpleNamespace(
            id="one", name="One", logged_in=True, voice_channel_id=None,
            self_mute=False, self_deaf=False, auto_rejoin=False, note="Route active",
            error="")
        joined = []

        class Worker:
            async def connect_voice(self, guild_id, channel_id, mute, deaf):
                joined.append(channel_id)
                account.voice_channel_id = channel_id

        controller = self.make_controller(account, Worker())
        plan = {
            "id": account.id,
            "mode": "normal",
            "interval": 30,
            "steps": [
                ("guild", "first", "First"),
                ("guild", "second", "Second"),
            ],
        }
        task = asyncio.create_task(controller._run_route_plan(plan))
        controller._route_tasks[account.id] = task
        controller._route_modes[account.id] = "normal"
        await asyncio.sleep(0)

        self.assertEqual(joined, ["first"])
        self.assertEqual(account.voice_channel_id, "first")
        self.assertTrue(account.auto_rejoin)
        self.assertTrue(account.follow_voice_moves)
        self.assertEqual(account.note, "Following your voice channel")
        self.assertFalse(task.done())

        await controller._join_voice_many(
            [account.id], "guild", "moved", False, False, True)
        self.assertEqual(joined, ["first", "moved"])
        self.assertEqual(account.voice_channel_id, "moved")
        self.assertFalse(task.done())
        self.assertEqual(controller._route_tasks[account.id], task)

        await controller._cancel_routes([account.id])
        self.assertTrue(task.done())
        self.assertEqual(controller._route_tasks, {})
        self.assertFalse(account.follow_voice_moves)
        self.assertEqual(account.note, "")

    async def test_cycle_waits_until_stopped(self):
        account = SimpleNamespace(
            id="one", name="One", logged_in=True, voice_channel_id=None,
            self_mute=False, self_deaf=False, auto_rejoin=False, note="", error="")
        joined = []
        third_step = asyncio.Event()

        class Worker:
            async def connect_voice(self, guild_id, channel_id, mute, deaf):
                joined.append(channel_id)
                account.voice_channel_id = channel_id
                if len(joined) >= 3:
                    third_step.set()

        controller = self.make_controller(account, Worker())
        plan = {
            "id": account.id,
            "mode": "cycle",
            "interval": 0.001,
            "steps": [
                ("guild", "first", "First"),
                ("guild", "second", "Second"),
            ],
        }
        task = asyncio.create_task(controller._run_route_plan(plan))
        controller._route_tasks[account.id] = task
        await asyncio.wait_for(third_step.wait(), timeout=1)
        await controller._cancel_routes([account.id])

        self.assertGreaterEqual(len(joined), 3)
        self.assertEqual(joined[0], joined[2])
        self.assertTrue(task.done())
        self.assertEqual(controller._route_tasks, {})

    def test_route_command_validates_live_voice_channels(self):
        account = SimpleNamespace(
            id="one", name="One", logged_in=True, guilds={"12345": "Guild"})

        class Channel:
            id = 23456
            name = "Voice"
            type = SimpleNamespace(name="voice")

        channel = Channel()
        guild = SimpleNamespace(
            get_channel=lambda channel_id: channel if channel_id == channel.id else None,
            voice_channels=[channel],
            stage_channels=[],
            channels=[channel])
        worker = SimpleNamespace(
            bot=SimpleNamespace(get_guild=lambda guild_id: guild if guild_id == 12345 else None))
        controller = SimpleNamespace(
            find=lambda acc_id: account if acc_id == account.id else None,
            worker=lambda acc_id: worker if acc_id == account.id else None,
            dispatch_route_plans=lambda plans: len(plans))
        engine = SimpleNamespace(controller=controller)
        args = {
            "plans": [{
                "id": "one",
                "mode": "stay",
                "interval": 30,
                "steps": [{
                    "guild_id": "12345",
                    "channel_id": "23456",
                    "channel_name": "Voice",
                }],
            }]
        }

        result = cmd_voice_route(engine, args)
        self.assertEqual(result["count"], 1)

        args["plans"][0]["mode"] = "normal"
        result = cmd_voice_route(engine, args)
        self.assertEqual(result["count"], 1)

        # A channel that is known to be a text channel is still refused; a
        # cold cache (no voice list, no channel object) is the only case that
        # is let through so the join itself can report the truth.
        args["plans"][0]["steps"] = [{
            "guild_id": "12345",
            "channel_id": "23456",
            "channel_name": "Voice",
        }]
        channel.type = SimpleNamespace(name="text")
        guild.voice_channels = []
        args["plans"][0]["mode"] = "stay"
        with self.assertRaises(EngineError) as raised:
            cmd_voice_route(engine, args)
        self.assertEqual(raised.exception.code, "voice_channel_not_found")

    def test_normal_route_without_wires_uses_current_voice_channel(self):
        account = SimpleNamespace(
            id="one", name="One", logged_in=True,
            guilds={"12345": "Guild"},
            voice_guild_id="12345", voice_channel_id="23456",
            voice_channel_name="Voice")
        channel = SimpleNamespace(
            id=23456, name="Voice", type=SimpleNamespace(name="voice"))
        guild = SimpleNamespace(
            get_channel=lambda channel_id: channel if channel_id == channel.id else None,
            voice_channels=[channel],
            stage_channels=[],
            channels=[channel])
        worker = SimpleNamespace(
            bot=SimpleNamespace(
                get_guild=lambda guild_id: guild if guild_id == 12345 else None))
        dispatched = []
        controller = SimpleNamespace(
            find=lambda acc_id: account if acc_id == account.id else None,
            worker=lambda acc_id: worker if acc_id == account.id else None,
            dispatch_route_plans=lambda plans: dispatched.extend(plans) or len(plans))

        result = cmd_voice_route(
            SimpleNamespace(controller=controller),
            {"plans": [{"id": "one", "mode": "normal"}]})

        self.assertEqual(result["count"], 1)
        self.assertEqual(dispatched[0]["steps"], [
            ("12345", "23456", "Voice")
        ])

    async def test_stopping_a_route_with_leave_walks_the_account_out(self):
        account = SimpleNamespace(
            id="one", name="One", logged_in=True, voice_channel_id="123",
            note="", error="")

        class Worker:
            def __init__(self):
                self.left = False

            async def leave_voice(self):
                self.left = True
                account.voice_channel_id = None

        worker = Worker()
        controller = self.make_controller(account, worker)
        task = asyncio.create_task(asyncio.sleep(60))
        controller._route_tasks[account.id] = task

        await controller._stop_routes([account.id], True)

        self.assertTrue(worker.left)
        self.assertTrue(task.cancelled())
        self.assertEqual(controller._route_tasks, {})
        self.assertIsNone(account.voice_channel_id)

    def test_voice_channels_reports_whether_an_account_can_join(self):
        class Permissions:
            def __init__(self, connect):
                self.connect = connect

        class Channel:
            def __init__(self, channel_id, name, members, limit, connect):
                self.id = channel_id
                self.name = name
                self.members = members
                self.user_limit = limit
                self._connect = connect

            def permissions_for(self, me):
                return Permissions(self._connect)

        channels = {
            1: Channel(1, "Open", [object()], 0, True),
            2: Channel(2, "Full", [object(), object()], 2, True),
            3: Channel(3, "Locked", [], 0, False),
        }
        guild = SimpleNamespace(
            me=object(),
            get_channel=lambda channel_id: channels.get(channel_id))
        worker = SimpleNamespace(
            bot=SimpleNamespace(get_guild=lambda guild_id: guild))
        controller = SimpleNamespace(
            voice_channels=lambda guild_id, acc_id="": [
                ("1", "Open"), ("2", "Full"), ("3", "Locked")],
            worker=lambda acc_id: worker,
            workers={"one": worker})

        rows = {row["id"]: row for row in voice_channels(controller, "9", "one")}

        self.assertTrue(rows["1"]["can_join"])
        self.assertFalse(rows["2"]["can_join"])
        self.assertFalse(rows["3"]["can_join"])
        self.assertEqual(rows["2"]["members"], 2)
        self.assertEqual(rows["2"]["limit"], 2)

    def test_voice_channels_aggregates_channels_and_permissions(self):
        class Channel:
            id = 12
            name = "Lounge"
            members = []
            user_limit = 0

            def __init__(self, can_connect):
                self.can_connect = can_connect

            def permissions_for(self, member):
                return SimpleNamespace(connect=self.can_connect)

        class Guild:
            me = object()

            def __init__(self, channel):
                self.channel = channel

            def get_channel(self, channel_id):
                return self.channel if channel_id == 12 else None

        channel = Channel(True)
        allowed = SimpleNamespace(
            bot=SimpleNamespace(get_guild=lambda guild_id: Guild(channel)))
        denied = SimpleNamespace(
            bot=SimpleNamespace(get_guild=lambda guild_id: Guild(Channel(False))))
        controller = SimpleNamespace(
            voice_channels=lambda guild_id, acc_id="": [("12", "Lounge")],
            worker=lambda acc_id: None,
            workers={"denied": denied, "allowed": allowed})

        rows = voice_channels(controller, "9")

        self.assertEqual(len(rows), 1)
        self.assertTrue(rows[0]["can_join"])


    async def test_start_index_rotates_where_the_route_begins(self):
        """A logic box can start each account at a different channel: the
        engine must rotate the step list, not ignore the field."""
        account = SimpleNamespace(
            id="one", name="One", logged_in=True, voice_channel_id=None,
            self_mute=False, self_deaf=False, auto_rejoin=False, note="", error="")
        joined = []

        class Worker:
            async def connect_voice(self, guild_id, channel_id, mute, deaf):
                joined.append(channel_id)
                account.voice_channel_id = channel_id

        controller = self.make_controller(account, Worker())
        await controller._run_route_plan({
            "id": account.id,
            "mode": "sequence_once",
            "interval": 0,
            "start_index": 2,
            "steps": [
                ("guild", "first", "First"),
                ("guild", "second", "Second"),
                ("guild", "third", "Third"),
            ],
        })

        self.assertEqual(joined, ["third", "first", "second"])

    async def test_start_offset_waits_before_the_first_join(self):
        """Stagger is just an offset; a route with one must not join at once."""
        import time
        account = SimpleNamespace(
            id="one", name="One", logged_in=True, voice_channel_id=None,
            self_mute=False, self_deaf=False, auto_rejoin=False, note="", error="")
        joined = []

        class Worker:
            async def connect_voice(self, guild_id, channel_id, mute, deaf):
                joined.append(channel_id)
                account.voice_channel_id = channel_id

        controller = self.make_controller(account, Worker())
        started = time.monotonic()
        await controller._run_route_plan({
            "id": account.id,
            "mode": "sequence_once",
            "interval": 0,
            "offset": 0.25,
            "steps": [("guild", "only", "Only")],
        })
        elapsed = time.monotonic() - started

        self.assertEqual(joined, ["only"])
        self.assertGreaterEqual(elapsed, 0.2)

    async def test_mass_move_moves_each_account_and_keeps_its_mute_state(self):
        """Mass Move is one channel for everyone, but mute/deafen stay
        per-account unless the caller explicitly forces them."""
        first = SimpleNamespace(
            id="one", name="One", logged_in=True, voice_channel_id=None,
            self_mute=True, self_deaf=False, auto_rejoin=False, note="", error="")
        second = SimpleNamespace(
            id="two", name="Two", logged_in=True, voice_channel_id=None,
            self_mute=False, self_deaf=True, auto_rejoin=False, note="", error="")
        calls = []

        class Worker:
            def __init__(self, account):
                self.account = account

            async def connect_voice(self, guild_id, channel_id, mute, deaf):
                calls.append((self.account.id, channel_id, mute, deaf))
                self.account.voice_channel_id = channel_id

        controller = object.__new__(Controller)
        controller.accounts = [first, second]
        controller.workers = {"one": Worker(first), "two": Worker(second)}
        controller._route_tasks = {}
        controller._route_modes = {}
        controller.on_change = lambda: None

        await controller._mass_move(["one", "two"], "guild", "room", 0, None, None)

        self.assertEqual(calls, [
            ("one", "room", True, False),
            ("two", "room", False, True),
        ])
        self.assertTrue(first.auto_rejoin)
        self.assertTrue(second.auto_rejoin)

    async def test_mass_move_with_zero_delay_starts_every_join_together(self):
        """The "together" setting must not hide a sequential connect loop."""
        first = SimpleNamespace(
            id="one", name="One", logged_in=True, voice_channel_id=None,
            self_mute=False, self_deaf=False, auto_rejoin=False, note="", error="")
        second = SimpleNamespace(
            id="two", name="Two", logged_in=True, voice_channel_id=None,
            self_mute=False, self_deaf=False, auto_rejoin=False, note="", error="")
        started = []
        finished = []
        gate = asyncio.Event()

        class Worker:
            def __init__(self, account):
                self.account = account

            async def connect_voice(self, guild_id, channel_id, mute, deaf):
                started.append(self.account.id)
                await gate.wait()
                finished.append(self.account.id)

        controller = object.__new__(Controller)
        controller.accounts = [first, second]
        controller.workers = {"one": Worker(first), "two": Worker(second)}
        controller._route_tasks = {}
        controller._route_modes = {}
        controller.on_change = lambda: None

        task = asyncio.create_task(controller._mass_move(
            ["one", "two"], "guild", "room", 0, None, None))
        # A couple of turns: one to get through route cancellation, one for
        # the gathered connect tasks to start.
        for _ in range(20):
            await asyncio.sleep(0.01)
            if len(started) == 2:
                break

        # Both accounts must be inside connect_voice before the first one is
        # allowed to finish; otherwise "together" is just a hidden delay.
        self.assertEqual(started, ["one", "two"])
        self.assertEqual(finished, [])

        gate.set()
        await task
        self.assertEqual(finished, ["one", "two"])

    async def test_mass_move_skips_an_account_that_is_not_connected(self):
        online = SimpleNamespace(
            id="one", name="One", logged_in=True, voice_channel_id=None,
            self_mute=False, self_deaf=False, auto_rejoin=False, note="", error="")
        offline = SimpleNamespace(
            id="two", name="Two", logged_in=False, voice_channel_id=None,
            self_mute=False, self_deaf=False, auto_rejoin=False, note="", error="")
        joined = []

        class Worker:
            async def connect_voice(self, guild_id, channel_id, mute, deaf):
                joined.append(channel_id)

        controller = object.__new__(Controller)
        controller.accounts = [online, offline]
        controller.workers = {"one": Worker(), "two": Worker()}
        controller._route_tasks = {}
        controller._route_modes = {}
        controller.on_change = lambda: None

        await controller._mass_move(["one", "two"], "guild", "room", 0, None, None)

        self.assertEqual(joined, ["room"])
        self.assertEqual(offline.voice_channel_id, None)

    async def test_ghost_many_marks_each_account_and_asks_its_worker(self):
        first = SimpleNamespace(id="one", name="One", ghost=False)
        second = SimpleNamespace(id="two", name="Two", ghost=False)
        seen = []

        class Worker:
            def __init__(self, account):
                self.account = account

            async def set_ghost(self, on):
                seen.append((self.account.id, on))

        controller = object.__new__(Controller)
        controller.accounts = [first, second]
        controller.workers = {"one": Worker(first), "two": Worker(second)}
        changes = []
        controller.on_change = lambda: changes.append(True)

        await controller._ghost_many(["one", "two"], True)
        self.assertEqual(seen, [("one", True), ("two", True)])
        self.assertTrue(first.ghost)
        self.assertTrue(second.ghost)

        await controller._ghost_many(["two"], False)
        self.assertEqual(seen[-1], ("two", False))
        self.assertTrue(first.ghost)
        self.assertFalse(second.ghost)
        self.assertTrue(changes)


    def test_route_command_drops_music_that_is_not_on_disk(self):
        """A logic box may name a music file that has since been deleted; the
        route still has to start, just without the music."""
        account = SimpleNamespace(
            id="one", name="One", logged_in=True, guilds={"12345": "Guild"})

        class Channel:
            id = 23456
            name = "Voice"

        channel = Channel()
        guild = SimpleNamespace(
            get_channel=lambda channel_id: channel if channel_id == channel.id else None,
            voice_channels=[channel],
            stage_channels=[])
        worker = SimpleNamespace(
            bot=SimpleNamespace(get_guild=lambda guild_id: guild if guild_id == 12345 else None))
        captured = []
        controller = SimpleNamespace(
            find=lambda acc_id: account,
            worker=lambda acc_id: worker,
            dispatch_route_plans=lambda plans: captured.extend(plans) or len(plans))
        engine = SimpleNamespace(controller=controller)
        args = {
            "plans": [{
                "id": "one",
                "mode": "stay",
                "interval": 30,
                "music_path": "C:/definitely/not/here.mp3",
                "music_loop": True,
                "offset": 12,
                "start_index": 1,
                "steps": [{
                    "guild_id": "12345",
                    "channel_id": "23456",
                    "channel_name": "Voice",
                }],
            }]
        }

        cmd_voice_route(engine, args)

        self.assertEqual(captured[0]["music_path"], "")
        self.assertEqual(captured[0]["music_loop"], True)
        self.assertEqual(captured[0]["offset"], 12)
        self.assertEqual(captured[0]["start_index"], 1)


if __name__ == "__main__":
    unittest.main()
