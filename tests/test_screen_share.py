import os
import tempfile
import unittest
from types import SimpleNamespace
from unittest.mock import patch

from engine import deps
from engine.errors import EngineError
from engine.private_libs import screenshare
from engine.worker import AccountWorker


class FakeVideoSource:
    calls = []

    @classmethod
    def from_file(cls, source, codec, **kwargs):
        cls.calls.append((source, codec, kwargs))
        return object()


class FakeMediaSource:
    calls = []

    @classmethod
    def from_file(cls, source, codec, **kwargs):
        cls.calls.append((source, codec, kwargs))
        return object()


class FakeTranscoder:
    def __init__(self, video_filters=None):
        self.video_filters = video_filters


class ScreenShareSourceTests(unittest.TestCase):
    def setUp(self):
        self.native_client = patch.object(deps, "NativeVoiceClient", object)
        self.native_source = patch.object(deps, "FFmpegVideoSource",
                                          FakeVideoSource)
        self.media_source = patch.object(deps, "FFmpegMediaSource",
                                         FakeMediaSource)
        self.transcoder = patch.object(deps, "VideoTranscoderConfig",
                                       FakeTranscoder)
        self.has_audio = patch.object(screenshare, "has_audio_stream",
                                      return_value=True)
        self.media_source.start()
        self.transcoder.start()
        self.has_audio.start()
        FakeMediaSource.calls = []
        self.ffmpeg = patch.object(screenshare, "find_ffmpeg",
                                   return_value="ffmpeg")
        self.native_client.start()
        self.native_source.start()
        self.ffmpeg.start()
        FakeVideoSource.calls = []

    def tearDown(self):
        self.native_client.stop()
        self.native_source.stop()
        self.ffmpeg.stop()
        self.media_source.stop()
        self.transcoder.stop()
        self.has_audio.stop()

    def test_black_source_uses_generated_color_not_desktop_capture(self):
        screenshare.create_source("black")

        args = FakeVideoSource.calls[-1][2]["input_args"]
        self.assertIn("lavfi", args)
        self.assertIn("color=c=black:s=1280x720:r=30", args)
        self.assertNotIn("gdigrab", args)
        self.assertNotIn("desktop", args)

    def test_image_source_repeats_a_still_image(self):
        with tempfile.NamedTemporaryFile(suffix=".png") as media:
            screenshare.create_source("image", media.name, loop=True)

        args = FakeVideoSource.calls[-1][2]["input_args"]
        self.assertEqual(args[:4], ["-loop", "1", "-framerate", "30"])
        self.assertEqual(FakeVideoSource.calls[-1][2]["before_options"],
                         "-re -fflags +genpts")

    def test_video_with_sound_uses_media_source_and_loops_both_lanes(self):
        with tempfile.NamedTemporaryFile(suffix=".mp4") as media:
            screenshare.create_source("video", media.name, loop=True)

        source, codec, kwargs = FakeMediaSource.calls[-1]
        self.assertEqual(source, os.path.abspath(media.name))
        self.assertTrue(kwargs["audio"])
        # Picture and sound must loop together or they drift apart.
        self.assertEqual(kwargs["video_before_options"],
                         "-re -fflags +genpts -stream_loop -1")
        self.assertEqual(kwargs["audio_before_options"],
                         "-re -fflags +genpts -stream_loop -1")
        self.assertEqual(kwargs["video_input_args"],
                         ["-i", os.path.abspath(media.name)])
        self.assertEqual(FakeVideoSource.calls, [])

    def test_silent_video_falls_back_to_picture_only(self):
        with patch.object(screenshare, "has_audio_stream",
                          return_value=False):
            with tempfile.NamedTemporaryFile(suffix=".mp4") as media:
                screenshare.create_source("video", media.name, loop=True)

        self.assertEqual(FakeMediaSource.calls, [])
        call = FakeVideoSource.calls[-1]
        self.assertEqual(call[2]["before_options"],
                         "-re -fflags +genpts -stream_loop -1")

    def test_every_source_is_normalised_to_30fps_and_letterboxed(self):
        screenshare.create_source("black")

        filters = FakeVideoSource.calls[-1][2]["transcoder"].video_filters
        joined = ",".join(filters)
        self.assertIn("fps=30", joined)
        self.assertIn("setpts=N/(30*TB)", joined)
        self.assertIn("force_original_aspect_ratio=decrease", joined)
        self.assertIn("pad=1280:720", joined)
        # The library runs str.format over every fragment: no stray braces.
        for fragment in filters:
            self.assertEqual(fragment, fragment.format(width=1, height=1))

    def test_rejects_unsupported_media_file(self):
        with tempfile.NamedTemporaryFile(suffix=".txt") as media:
            with self.assertRaises(EngineError):
                screenshare.create_source("video", media.name)


class ScreenShareWorkerTests(unittest.IsolatedAsyncioTestCase):
    async def test_starts_and_stops_a_stream_for_the_connected_account(self):
        source = object()

        class FakeStream:
            def __init__(self):
                self.played_source = None
                self.after = None
                self.stopped = False
                self.disconnected = False

            def play(self, media_source, after, **options):
                self.played_source = media_source
                self.after = after
                self.play_options = options

            def stop(self):
                self.stopped = True

            def is_connected(self):
                return True

            def cleanup(self):
                self.cleaned = True

            async def disconnect(self, force=False):
                self.disconnected = force

        class FakeVoiceClient:
            channel = SimpleNamespace(id=42)

            def __init__(self):
                self.stream = FakeStream()

            def is_connected(self):
                return True

            async def create_stream(self, cls):
                return self.stream

        account = SimpleNamespace(
            name="Test", screen_sharing=False, screen_share_mode="",
            screen_share_error="")
        worker = AccountWorker(account, lambda: None)
        voice = FakeVoiceClient()
        worker._live_voice_client = lambda: voice

        with patch.object(deps, "NativeVoiceClient", object), \
                patch.object(deps, "StreamClient", object), \
                patch("engine.private_libs.screenshare.create_source",
                      return_value=source):
            result = await worker.start_screen_share("black")
            self.assertEqual(result["channel_id"], "42")
            self.assertIs(voice.stream.played_source, source)
            self.assertEqual(voice.stream.play_options.get("bitrate"), 128)
            self.assertTrue(account.screen_sharing)

            self.assertTrue(await worker.stop_screen_share())

        self.assertTrue(voice.stream.stopped)
        self.assertTrue(voice.stream.disconnected)
        self.assertTrue(getattr(voice.stream, "cleaned", False))
        self.assertFalse(account.screen_sharing)
        self.assertEqual(account.screen_share_mode, "")

    async def test_a_stale_stopped_stream_client_is_replaced(self):
        """A previous share can leave a dead client in the library cache.

        ``create_stream`` hands that object back instead of connecting, so a
        source change used to start and die in the same second.  The worker
        must drop it and ask for a fresh connection.
        """
        source = object()

        class FakeStream:
            def __init__(self, connected, label):
                self._connected = connected
                self.label = label
                self.played = False
                self.cleaned = False
                self.disconnected = False

            def is_connected(self):
                return self._connected

            def play(self, media_source, after, **options):
                self.played = True

            async def disconnect(self, force=False):
                self.disconnected = force
                self._connected = False

            def cleanup(self):
                self.cleaned = True

        class FakeVoiceClient:
            channel = SimpleNamespace(id=7)

            def __init__(self):
                self.stale = FakeStream(False, "stale")
                self.fresh = FakeStream(True, "fresh")
                self.made = []

            def is_connected(self):
                return True

            async def create_stream(self, cls):
                target = self.stale if not self.made else self.fresh
                self.made.append(target)
                return target

        account = SimpleNamespace(
            name="Test", screen_sharing=False, screen_share_mode="",
            screen_share_error="")
        worker = AccountWorker(account, lambda: None)
        voice = FakeVoiceClient()
        worker._live_voice_client = lambda: voice

        with patch.object(deps, "NativeVoiceClient", object), \
                patch.object(deps, "StreamClient", object), \
                patch("engine.private_libs.screenshare.create_source",
                      return_value=source):
            result = await worker.start_screen_share("black")

        self.assertEqual([s.label for s in voice.made], ["stale", "fresh"])
        self.assertTrue(voice.stale.cleaned)
        self.assertTrue(voice.fresh.played)
        self.assertEqual(result["channel_id"], "7")

    async def test_errorless_end_of_a_continuous_share_is_resumed(self):
        class FakeStream:
            def __init__(self):
                self.disconnected = False
                self.cleaned = False

            def is_connected(self):
                return True

            async def disconnect(self, force=False):
                self.disconnected = force

            def cleanup(self):
                self.cleaned = True

        account = SimpleNamespace(
            name="Test", screen_sharing=True, screen_share_mode="black",
            screen_share_error="", note="")
        worker = AccountWorker(account, lambda: None)
        stream = FakeStream()
        worker._screen_share_stream = stream
        worker._screen_share_wanted = True
        worker._screen_share_args = ("black", "", False)
        resumed = []
        worker._schedule_screen_share_resume = (
            lambda target, generation: resumed.append((target, generation)))

        await worker._screen_share_finished(stream, None)

        # A still image never "ends" by itself: rebuild the media on the
        # stream that is still connected instead of throwing it away.
        self.assertEqual(len(resumed), 1)
        self.assertIs(resumed[0][0], stream)
        self.assertTrue(worker._screen_share_wanted)
        self.assertTrue(account.screen_sharing)
        self.assertEqual(account.screen_share_error, "Reconnecting…")
        self.assertFalse(stream.disconnected)
        self.assertFalse(stream.cleaned)

    async def test_dropped_transport_waits_for_native_reconnect(self):
        class FakeStream:
            def __init__(self):
                self.disconnected = False
                self.cleaned = False
                self.stream = SimpleNamespace(unavailable=True)
                self._reconnect_on_available = True

            def is_connected(self):
                return False

            async def disconnect(self, force=False):
                self.disconnected = force

            def cleanup(self):
                self.cleaned = True

        account = SimpleNamespace(
            name="Test", screen_sharing=True, screen_share_mode="video",
            screen_share_error="", note="")
        worker = AccountWorker(account, lambda: None)
        stream = FakeStream()
        worker._screen_share_stream = stream
        worker._screen_share_wanted = True
        worker._screen_share_args = ("video", "clip.mp4", False)
        resumed = []
        worker._schedule_screen_share_resume = (
            lambda target, generation: resumed.append((target, generation)))

        await worker._screen_share_finished(stream, None,
                                            worker._screen_share_generation)

        # The native StreamClient owns the reconnect.  The worker must not
        # disconnect or clean the client out from under it - doing that was
        # what caused the share to restart in a loop whenever a viewer joined.
        self.assertEqual(len(resumed), 1)
        self.assertFalse(stream.disconnected)
        self.assertFalse(stream.cleaned)
        self.assertTrue(account.screen_sharing)

    async def test_finite_video_ending_stops_without_replaying(self):
        class FakeStream:
            async def disconnect(self, force=False):
                pass

        account = SimpleNamespace(
            name="Test", screen_sharing=True, screen_share_mode="video",
            screen_share_error="", note="")
        worker = AccountWorker(account, lambda: None)
        stream = FakeStream()
        worker._screen_share_stream = stream
        worker._screen_share_wanted = True
        worker._screen_share_args = ("video", "clip.mp4", False)
        restarted = []
        worker._schedule_screen_share_restart = lambda: restarted.append(True)

        await worker._screen_share_finished(stream, None)

        self.assertEqual(restarted, [])
        self.assertFalse(worker._screen_share_wanted)
        self.assertFalse(account.screen_sharing)
        self.assertEqual(account.screen_share_mode, "")

    async def test_ghost_uses_invisible_presence_not_offline(self):
        class FakeBot:
            def __init__(self):
                self.statuses = []

            async def change_presence(self, status=None):
                self.statuses.append(status)

        account = SimpleNamespace(name="Test", note="")
        worker = AccountWorker(account, lambda: None)
        worker.bot = FakeBot()
        statuses = SimpleNamespace(invisible="invisible", online="online")

        with patch("engine.worker.discord",
                   SimpleNamespace(Status=statuses)):
            await worker.set_ghost(True)
            await worker.set_ghost(False)

        self.assertEqual(worker.bot.statuses, ["invisible", "online"])


if __name__ == "__main__":
    unittest.main()