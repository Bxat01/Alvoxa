import os
import sys
import tempfile
import types
import unittest
from unittest.mock import patch

from engine import audio, commands
from engine.commands import cmd_playback_playlist
from engine.errors import EngineError


class RecordingController:
    def __init__(self):
        self.playlists = []

    def play_playlist(self, ids, url, loop, volume, boost):
        self.playlists.append((ids, url, loop, volume, boost))


class PlaylistCommandTests(unittest.TestCase):
    def test_command_is_registered_and_forwards_options(self):
        self.assertIn("playback.playlist", commands.COMMANDS)
        controller = RecordingController()
        reply = cmd_playback_playlist(
            types.SimpleNamespace(controller=controller),
            {"ids": ["account"], "url": "https://example.test/playlist",
             "loop": True, "volume": 0.6, "boost": 1.4})
        self.assertEqual(reply["message"], "Preparing playlist…")
        self.assertEqual(controller.playlists, [
            (["account"], "https://example.test/playlist", True, 0.6, 1.4)
        ])

    def test_playlist_requires_url_and_account(self):
        controller = RecordingController()
        engine = types.SimpleNamespace(controller=controller)
        with self.assertRaises(EngineError):
            cmd_playback_playlist(engine, {"ids": ["account"]})
        with self.assertRaises(EngineError):
            cmd_playback_playlist(engine, {"url": "https://example.test/list"})


class PlaylistDownloadTests(unittest.TestCase):
    def test_builds_full_ordered_manifest_and_uses_cache(self):
        with tempfile.TemporaryDirectory() as folder:
            files = [os.path.join(folder, "first.mp3"),
                     os.path.join(folder, "second.mp3")]
            for path in files:
                with open(path, "wb") as track:
                    track.write(b"audio")

            class FakeYoutubeDL:
                def __init__(self, options):
                    self.options = options

                def __enter__(self):
                    return self

                def __exit__(self, exc_type, exc_value, traceback):
                    return False

                def extract_info(self, url, download):
                    self.assert_playlist = not self.options["noplaylist"]
                    return {
                        "title": "My playlist",
                        "entries": [
                            {"title": "First", "requested_downloads":
                             [{"filepath": files[0]}]},
                            {"title": "Second", "requested_downloads":
                             [{"filepath": files[1]}]},
                        ],
                    }

                def prepare_filename(self, entry):
                    return entry["requested_downloads"][0]["filepath"]

            fake_module = types.SimpleNamespace(YoutubeDL=FakeYoutubeDL)
            audio._playlist_cache.clear()
            with patch.dict(os.environ, {"ALVOXA_DATA_DIR": folder}):
                with patch.dict(sys.modules, {"yt_dlp": fake_module}):
                    manifest, title, count = audio.download_playlist(
                        "https://example.test/playlist")
                    second = audio.download_playlist(
                        "https://example.test/playlist")

            self.assertEqual(title, "My playlist")
            self.assertEqual(count, 2)
            self.assertEqual(second, (manifest, title, count))
            with open(manifest, "r", encoding="utf-8") as handle:
                contents = handle.read()
            self.assertTrue(contents.startswith("ffconcat version 1.0\n"))
            self.assertLess(contents.index("first.mp3"), contents.index("second.mp3"))

    def test_loop_option_repeats_the_entire_ffconcat_playlist(self):
        with tempfile.NamedTemporaryFile(suffix=".ffconcat") as playlist:
            playlist.write(b"ffconcat version 1.0\n")
            playlist.flush()
            captured = {}

            class FakeSource:
                def cleanup(self):
                    pass

            def ffmpeg_source(path, **options):
                captured.update(options)
                return FakeSource()

            fake_discord = types.SimpleNamespace(FFmpegPCMAudio=ffmpeg_source)
            with patch.object(audio, "HAVE_DISCORD", True):
                with patch.object(audio, "discord", fake_discord):
                    with patch.object(audio, "find_ffmpeg", return_value="ffmpeg"):
                        source = audio.build_audio_source(playlist.name, loop=True)
            self.assertIsNotNone(source)
            self.assertEqual(captured["before_options"],
                             "-stream_loop -1 -safe 0")

    def test_looping_direct_stream_reopens_when_ffmpeg_reaches_eof(self):
        created = []

        class FakeSource:
            def __init__(self):
                self.read_count = 0
                self.closed = False

            def read(self):
                self.read_count += 1
                return b"pcm" if self.read_count == 1 else b""

            def cleanup(self):
                self.closed = True

        def ffmpeg_source(path, **options):
            source = FakeSource()
            created.append((path, options, source))
            return source

        fake_discord = types.SimpleNamespace(FFmpegPCMAudio=ffmpeg_source)
        with patch.object(audio, "HAVE_DISCORD", True):
            with patch.object(audio, "discord", fake_discord):
                with patch.object(audio, "find_ffmpeg", return_value="ffmpeg"):
                    source = audio.build_audio_source(
                        "https://cdn.example.test/song.mp3", loop=True)
                    self.assertEqual(source.read(), b"pcm")
                    self.assertEqual(source.read(), b"pcm")
        self.assertEqual(len(created), 2)
        self.assertTrue(created[0][2].closed)
        self.assertEqual(created[0][1]["before_options"], "-stream_loop -1")


class PageStreamResolutionTests(unittest.TestCase):
    def test_title_search_does_not_probe_a_local_file_duration(self):
        session = audio.PlaybackSession()
        with patch.object(audio, "probe_duration") as probe_duration:
            session.load("artist - song title", 1.0, 1.0, False)
        probe_duration.assert_not_called()
        self.assertEqual(session.duration, 0.0)

    def test_page_link_uses_cached_stream_and_exposes_metadata(self):
        calls = []

        class FakeYoutubeDL:
            def __init__(self, options):
                self.options = options

            def __enter__(self):
                return self

            def __exit__(self, exc_type, exc_value, traceback):
                return False

            def extract_info(self, url, download):
                calls.append((url, download, self.options["skip_download"]))
                return {
                    "url": "https://cdn.example.test/audio",
                    "title": "Test track",
                    "thumbnail": "https://cdn.example.test/cover.jpg",
                    "artist": "Test Artist",
                    "album": "Test Album",
                }

        fake_module = types.SimpleNamespace(YoutubeDL=FakeYoutubeDL)
        url = "https://example.test/watch?id=track"
        with patch.dict(audio._stream_cache, {}, clear=True):
            with patch.dict(audio._media_titles, {}, clear=True):
                with patch.dict(audio._media_thumbnails, {}, clear=True):
                    with patch.dict(audio._media_artists, {}, clear=True):
                        with patch.dict(audio._media_albums, {}, clear=True):
                            with patch.dict(sys.modules, {"yt_dlp": fake_module}):
                                first = audio.resolve_media(url)
                                second = audio.resolve_media(url)

                            self.assertEqual(first, "https://cdn.example.test/audio")
                            self.assertEqual(second, first)
                            self.assertEqual(audio.display_name(url), "Test track")
                            self.assertEqual(audio.thumbnail_for_media(url),
                                             "https://cdn.example.test/cover.jpg")
                            self.assertEqual(audio.artist_for_media(url),
                                             "Test Artist")
                            self.assertEqual(audio.album_for_media(url),
                                             "Test Album")
        self.assertEqual(calls, [(url, False, True)])

    def test_title_search_resolves_and_caches_a_playable_stream(self):
        calls = []

        class FakeYoutubeDL:
            def __init__(self, options):
                pass

            def __enter__(self):
                return self

            def __exit__(self, exc_type, exc_value, traceback):
                return False

            def extract_info(self, url, download):
                calls.append(url)
                return {"entries": [{
                    "url": "https://cdn.example.test/search-audio",
                    "title": "Found song",
                    "thumbnail": "https://cdn.example.test/search-cover.jpg",
                }]}

        query = "artist - song title"
        with patch.dict(audio._stream_cache, {}, clear=True):
            with patch.dict(audio._media_titles, {}, clear=True):
                with patch.dict(audio._media_thumbnails, {}, clear=True):
                    with patch.dict(sys.modules, {
                        "yt_dlp": types.SimpleNamespace(YoutubeDL=FakeYoutubeDL)
                    }):
                        first = audio.resolve_media(query)
                        second = audio.resolve_media(query)
                    self.assertEqual(first, "https://cdn.example.test/search-audio")
                    self.assertEqual(second, first)
                    self.assertEqual(audio.display_name(query), "Found song")
                    self.assertEqual(audio.thumbnail_for_media(query),
                                     "https://cdn.example.test/search-cover.jpg")
        self.assertEqual(calls, ["ytsearch1:" + query])


if __name__ == "__main__":
    unittest.main()
