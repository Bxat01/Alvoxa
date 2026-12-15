import unittest
from types import SimpleNamespace

from engine.guilds import search_channels


class ChannelSearchTests(unittest.TestCase):
    def test_numeric_query_looks_up_channel_id_without_scanning_guilds(self):
        guild = SimpleNamespace(id=123, name="Server")
        channel = SimpleNamespace(
            id=456, name="Lounge", guild=guild,
            type=SimpleNamespace(name="voice"), members=[object()],
            user_limit=8)
        bot = SimpleNamespace(
            guilds=[],
            get_channel=lambda channel_id: channel if channel_id == 456 else None)
        controller = SimpleNamespace(
            workers={"one": SimpleNamespace(bot=bot)})

        rows = search_channels(controller, "456")

        self.assertEqual(rows, [{
            "guild_id": "123",
            "guild_name": "Server",
            "channel_id": "456",
            "channel_name": "Lounge",
            "members": 1,
            "limit": 8,
        }])

    def test_numeric_query_can_be_limited_to_a_server(self):
        guild = SimpleNamespace(id=123, name="Server")
        channel = SimpleNamespace(
            id=456, name="Lounge", guild=guild,
            type=SimpleNamespace(name="voice"), members=[], user_limit=0)
        bot = SimpleNamespace(
            guilds=[],
            get_channel=lambda channel_id: channel if channel_id == 456 else None)
        controller = SimpleNamespace(
            workers={"one": SimpleNamespace(bot=bot)})

        self.assertEqual(search_channels(controller, "456", "999"), [])

    def test_text_query_includes_stage_channels(self):
        channel = SimpleNamespace(
            id=456, name="Town Hall", members=[], user_limit=0)
        guild = SimpleNamespace(
            id=123, name="Server", voice_channels=[], stage_channels=[channel])
        bot = SimpleNamespace(guilds=[guild], get_channel=lambda channel_id: None)
        controller = SimpleNamespace(
            workers={"one": SimpleNamespace(bot=bot)})

        rows = search_channels(controller, "town")

        self.assertEqual([row["channel_id"] for row in rows], ["456"])


if __name__ == "__main__":
    unittest.main()
