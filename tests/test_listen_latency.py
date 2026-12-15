import threading
import time
import unittest

from engine.voice_listen import VoiceListener


def bare_listener():
    """A VoiceListener with just the state ``_schedule`` touches.

    The real constructor wants a live voice client; the scheduler is pure
    arithmetic and clock reading, so it can be exercised on its own.
    """
    listener = object.__new__(VoiceListener)
    listener._lock = threading.Lock()
    listener._t0 = None
    listener._ssrc_base = {}
    listener._delay_slots = 2
    listener._mix = {}
    return listener


class ListenSchedulingTests(unittest.TestCase):
    def slot_now(self, listener):
        return int((time.perf_counter() - listener._t0) / 0.02)

    def test_first_frame_is_anchored_at_now(self):
        listener = bare_listener()
        slot = listener._schedule(7, 960 * 1234)
        self.assertIsNotNone(slot)
        self.assertLessEqual(abs(slot - self.slot_now(listener)), 3)

    def test_forward_timestamp_jump_is_rebased_not_delayed(self):
        """A stream that restarts with a much higher RTP timestamp used to be
        clamped five seconds into the future, and every later frame inherited
        that anchor: that is the "listen is seconds behind" bug."""
        listener = bare_listener()
        listener._schedule(7, 0)
        # +400 frames = eight seconds of RTP clock in one step.
        slot = listener._schedule(7, 960 * 400)
        now = self.slot_now(listener)
        self.assertIsNotNone(slot)
        self.assertLessEqual(slot - now, 6,
                             "a forward jump must not queue audio seconds ahead")

    def test_consecutive_frames_keep_their_spacing(self):
        listener = bare_listener()
        first = listener._schedule(7, 960 * 10)
        second = listener._schedule(7, 960 * 11)
        self.assertEqual(second - first, 1)

    def test_frame_that_arrives_late_is_dropped(self):
        """A frame that missed its slot by more than the jitter window is
        dropped, never replayed, so a hiccup cannot push playback behind."""
        listener = bare_listener()
        first = listener._schedule(7, 0)
        self.assertIsNotNone(first)
        time.sleep(0.12)                       # six slots late
        slot = listener._schedule(7, 0)        # the same frame index again
        self.assertIsNone(slot)


if __name__ == "__main__":
    unittest.main()
