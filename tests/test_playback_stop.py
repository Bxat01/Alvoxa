import asyncio
import threading
import unittest
from types import SimpleNamespace
from unittest.mock import patch

from engine.controller import Controller


class PlaybackStopTests(unittest.IsolatedAsyncioTestCase):
    async def test_stop_during_link_resolve_never_starts_the_track(self):
        """Stop must win even while yt-dlp is still resolving a link."""
        started = threading.Event()
        release = threading.Event()
        submitted = []

        def resolve(_path):
            started.set()
            release.wait(2.0)
            return "/tmp/resolved-track.mp3"

        class Loop:
            def submit(self, coro):
                submitted.append(coro)
                coro.close()

        controller = object.__new__(Controller)
        controller._playback_request_id = 0
        controller._playlist_active = False
        controller.session = SimpleNamespace(lock=threading.Lock())
        controller._set_playlist = lambda **_kwargs: None

        with patch("engine.audio.resolve_media", resolve), \
                patch("engine.controller.LOOP", Loop()):
            task = asyncio.create_task(controller._prepare_and_play_song(
                ["one"], "https://example.test/track", 1.0, 1.0,
                False, True, False))
            while not started.is_set():
                await asyncio.sleep(0.01)

            # What stop_audio() does.
            controller._playback_request_id += 1
            release.set()
            await task

        self.assertEqual(submitted, [],
                         "a cancelled resolve must not reach playback")


if __name__ == "__main__":
    unittest.main()
