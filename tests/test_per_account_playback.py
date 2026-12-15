import asyncio
import unittest
from types import SimpleNamespace

from engine.controller import Controller


class Source:
    def __init__(self):
        self.cleaned = False

    def cleanup(self):
        self.cleaned = True


class Worker:
    def __init__(self, name):
        self.name = name
        self.built = []
        self.started = []
        self.source = Source()

    async def build_playback(self, path, volume=1.0, boost=1.0, loop=False,
                             start=0.0):
        self.built.append({"path": path, "volume": volume, "boost": boost,
                           "loop": loop, "start": start})
        return self.source

    def start_playback(self, source, path=None, volume=1.0, boost=1.0):
        self.started.append({"path": path, "volume": volume, "boost": boost,
                             "source": source})
        return True


def make_controller(workers):
    controller = object.__new__(Controller)
    controller.accounts = [SimpleNamespace(id=wid, name=wid, playing=False)
                           for wid in workers]
    controller.workers = workers
    controller.on_change = lambda: None
    controller._playback_request_id = 1
    controller._route_tasks = {}
    controller.find = lambda acc_id: next(
        (acc for acc in controller.accounts if acc.id == acc_id), None)
    return controller


class PerAccountPlaybackTests(unittest.IsolatedAsyncioTestCase):
    async def test_every_account_starts_its_own_track_with_its_own_levels(self):
        one = Worker("one")
        two = Worker("two")
        controller = make_controller({"one": one, "two": two})

        await controller._play_tracks([
            {"id": "one", "path": "a.mp3", "volume": 0.4, "boost": 2.0,
             "loop": True},
            {"id": "two", "path": "b.mp3", "volume": 1.0, "boost": 1.0,
             "loop": False},
        ], controller._playback_request_id)

        self.assertEqual(one.started[0]["path"], "a.mp3")
        self.assertAlmostEqual(one.started[0]["volume"], 0.4)
        self.assertTrue(one.built[0]["loop"])

        self.assertEqual(two.started[0]["path"], "b.mp3")
        self.assertFalse(two.built[0]["loop"])
        self.assertEqual(one.built[0]["start"], 0.0,
                         "a per-account track always starts at the top")

    async def test_an_account_that_is_not_connected_is_skipped(self):
        one = Worker("one")
        controller = make_controller({"one": one})

        await controller._play_tracks([
            {"id": "ghost", "path": "a.mp3"},
            {"id": "one", "path": "b.mp3"},
        ], controller._playback_request_id)

        self.assertEqual(len(one.started), 1)
        self.assertEqual(one.started[0]["path"], "b.mp3")

    async def test_a_superseded_request_cleans_up_instead_of_playing(self):
        one = Worker("one")
        controller = make_controller({"one": one})

        # A newer request bumped the counter while this one was building.
        await controller._play_tracks(
            [{"id": "one", "path": "a.mp3"}], 999)

        self.assertEqual(one.started, [])
        self.assertTrue(one.source.cleaned)

    async def test_an_account_that_cannot_build_audio_starts_nothing(self):
        class Deaf(Worker):
            async def build_playback(self, path, volume=1.0, boost=1.0,
                                     loop=False, start=0.0):
                return None

        one = Deaf("one")
        controller = make_controller({"one": one})
        await controller._play_tracks([{"id": "one", "path": "a.mp3"}],
                                      controller._playback_request_id)
        self.assertEqual(one.started, [])


class StopLeavesVoiceTests(unittest.IsolatedAsyncioTestCase):
    async def test_a_leave_the_gateway_ignores_is_asked_again(self):
        """One accepted leave that never shows up in the voice state used to
        leave the account sitting in the room for good."""

        account = SimpleNamespace(
            id="one", name="One", logged_in=True, voice_channel_id="123",
            note="", error="", auto_rejoin=True)

        class Worker:
            def __init__(self):
                self.calls = 0

            async def leave_voice(self):
                self.calls += 1
                if self.calls >= 2:
                    account.voice_channel_id = None

        worker = Worker()
        controller = make_controller({"one": worker})
        controller.accounts = [account]

        await controller._stop_routes(["one"], True)

        self.assertEqual(worker.calls, 2)
        self.assertIsNone(account.voice_channel_id)
        self.assertFalse(account.auto_rejoin,
                         "a stopped route must not rejoin on its own")

    async def test_a_leave_that_lands_at_once_is_not_repeated(self):
        account = SimpleNamespace(
            id="one", name="One", logged_in=True, voice_channel_id="123",
            note="", error="", auto_rejoin=True)

        class Worker:
            def __init__(self):
                self.calls = 0

            async def leave_voice(self):
                self.calls += 1
                account.voice_channel_id = None

        worker = Worker()
        controller = make_controller({"one": worker})
        controller.accounts = [account]

        await controller._stop_routes(["one"], True)

        self.assertEqual(worker.calls, 1)


class Cleanup(unittest.IsolatedAsyncioTestCase):
    async def asyncTearDown(self):
        # Nothing left running between tests.
        await asyncio.sleep(0)


if __name__ == "__main__":
    unittest.main()
