import asyncio
import unittest

from engine.worker import AccountWorker


def bare_worker():
    """Only the state ``_voice_failure`` reads; it never touches Discord."""
    return object.__new__(AccountWorker)


class VoiceFailureWordingTests(unittest.TestCase):
    """What the user is told when a join does not work.  Discord's own
    wording is useless for most of these, so the mapping is worth pinning."""

    def reason(self, error, channel=None):
        return bare_worker()._voice_failure(channel, error)

    def test_a_timeout_says_the_room_refused_us(self):
        text = self.reason(asyncio.TimeoutError())
        self.assertIn("never let us in", text)
        self.assertIn("private", text)

    def test_forbidden_says_no_permission(self):
        self.assertIn("no permission", self.reason(Exception("403 Forbidden")))

    def test_a_full_channel_says_full(self):
        self.assertIn("full", self.reason(Exception("user limit reached")))

    def test_already_connected_is_named(self):
        self.assertIn("already connected",
                      self.reason(Exception("already connected to a channel")).lower())

    def test_a_missing_channel_is_named(self):
        self.assertIn("not found", self.reason(Exception("channel not found")))

    def test_a_dropped_socket_is_named(self):
        self.assertIn("dropped",
                      self.reason(Exception("websocket connection closed")))

    def test_silence_is_not_reported_as_a_permission_problem(self):
        text = self.reason(None)
        self.assertIn("no answer", text)
        self.assertNotIn("permission", text.lower())

    def test_an_unknown_error_still_carries_discords_words(self):
        self.assertIn("something odd", self.reason(Exception("something odd")))

    def test_fatal_refusals_stop_the_rejoin_loop(self):
        worker = bare_worker()
        self.assertTrue(worker._voice_fatal(
            "Cannot join: no Connect permission for this channel"))
        self.assertTrue(worker._voice_fatal(
            "Cannot join: this channel is hidden (no View Channel)"))
        self.assertFalse(worker._voice_fatal(
            "Cannot join X: Discord never let us in (private, full, or you are blocked)"),
            "a timeout is transient, so the watchdog must keep trying")


if __name__ == "__main__":
    unittest.main()
