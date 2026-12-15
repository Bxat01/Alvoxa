import threading
import unittest
from unittest.mock import patch

from engine.engine import Engine


class EngineStartupTests(unittest.TestCase):
    def test_capability_probe_does_not_block_engine_creation(self):
        probe_started = threading.Event()
        release_probe = threading.Event()
        created = threading.Event()
        result = {}

        def slow_summary():
            probe_started.set()
            release_probe.wait()
            return {"python": "test"}

        class Captcha:
            def __init__(self, on_change):
                self.handler = None
                self.finish_account = None

        class Controller:
            def __init__(self, on_change, handler, finish):
                self.worker_hooks = []

        class ChatManager:
            def __init__(self, controller, on_change):
                pass

            def attach(self, worker):
                pass

        class ListenManager:
            def __init__(self, controller, on_change):
                pass

        def create_engine():
            result["engine"] = Engine()
            created.set()

        with patch("engine.engine.deps.cached_summary", return_value=None), \
                patch("engine.engine.deps.summary", side_effect=slow_summary), \
                patch("engine.engine.CaptchaBroker", Captcha), \
                patch("engine.engine.Controller", Controller), \
                patch("engine.engine.ChatManager", ChatManager), \
                patch("engine.engine.ListenManager", ListenManager):
            creator = threading.Thread(target=create_engine)
            creator.start()
            try:
                self.assertTrue(probe_started.wait(1))
                self.assertTrue(created.wait(1))
                engine = result["engine"]
                self.assertIn("_pending", engine.capabilities)
            finally:
                release_probe.set()
                creator.join(2)

            engine._capability_thread.join(2)
            self.assertFalse(engine._capability_thread.is_alive())
            self.assertEqual(engine.capabilities, {"python": "test"})
            self.assertTrue(engine._dirty.is_set())


if __name__ == "__main__":
    unittest.main()
