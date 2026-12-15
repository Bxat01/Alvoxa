import os
import tempfile
import unittest
from types import SimpleNamespace

from engine import commands
from engine.commands import cmd_playback_trackLevel, cmd_playback_tracks
from engine.errors import EngineError


class RecordingController:
    """Just the two calls the playback commands make."""

    def __init__(self):
        self.tracks = []
        self.levels = []

    def play_tracks(self, tracks):
        self.tracks.extend(tracks)
        return len(tracks)

    def set_track_levels(self, acc_id, volume, boost):
        self.levels.append((acc_id, volume, boost))


def engine_with(controller):
    return SimpleNamespace(controller=controller)


class PlaybackTrackCommandTests(unittest.TestCase):
    def test_both_commands_are_registered(self):
        self.assertIn("playback.tracks", commands.COMMANDS)
        self.assertIn("playback.trackLevel", commands.COMMANDS)

    def test_empty_selection_is_refused(self):
        controller = RecordingController()
        with self.assertRaises(EngineError) as raised:
            cmd_playback_tracks(engine_with(controller), {"tracks": []})
        self.assertEqual(raised.exception.code, "no_selection")

    def test_a_missing_file_is_refused_before_anything_starts(self):
        controller = RecordingController()
        with self.assertRaises(EngineError) as raised:
            cmd_playback_tracks(engine_with(controller), {
                "tracks": [{"id": "one", "path": "C:/nope/never.mp3"}]
            })
        self.assertEqual(raised.exception.code, "route_sound_missing")
        self.assertEqual(controller.tracks, [])

    def test_each_account_keeps_its_own_levels(self):
        controller = RecordingController()
        with tempfile.NamedTemporaryFile(suffix=".mp3", delete=False) as handle:
            path = handle.name
            handle.write(b"\x00" * 32)
        try:
            reply = cmd_playback_tracks(engine_with(controller), {
                "tracks": [
                    {"id": "one", "path": path, "volume": 0.5,
                     "boost": 2.0, "loop": True},
                    {"id": "two", "path": path, "volume": 0.1,
                     "boost": 0.0, "loop": False},
                ]
            })
        finally:
            os.unlink(path)

        self.assertEqual(reply["count"], 2)
        self.assertEqual([track["id"] for track in controller.tracks],
                         ["one", "two"])
        self.assertAlmostEqual(controller.tracks[0]["volume"], 0.5)
        self.assertAlmostEqual(controller.tracks[0]["boost"], 2.0)
        self.assertTrue(controller.tracks[0]["loop"])
        self.assertFalse(controller.tracks[1]["loop"])

    def test_a_track_without_an_account_is_dropped(self):
        controller = RecordingController()
        with tempfile.NamedTemporaryFile(suffix=".mp3", delete=False) as handle:
            path = handle.name
        try:
            with self.assertRaises(EngineError):
                cmd_playback_tracks(engine_with(controller), {
                    "tracks": [{"id": "", "path": path}]
                })
        finally:
            os.unlink(path)
        self.assertEqual(controller.tracks, [])

    def test_level_change_is_forwarded(self):
        controller = RecordingController()
        cmd_playback_trackLevel(engine_with(controller), {
            "id": "one", "volume": 0.75, "boost": 1.5
        })
        self.assertEqual(controller.levels, [("one", 0.75, 1.5)])


if __name__ == "__main__":
    unittest.main()
