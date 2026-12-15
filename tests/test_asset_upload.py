import unittest
from types import SimpleNamespace

from engine.guilds import _can_manage_assets, _uploader_for


def permissions(manage):
    return SimpleNamespace(
        administrator=False,
        manage_guild_expressions=False,
        manage_emojis_and_stickers=manage,
        manage_emojis=False)


def guild_for(guild_id, manage, label):
    return SimpleNamespace(
        id=int(guild_id),
        label=label,
        me=SimpleNamespace(guild_permissions=permissions(manage)))


class UploaderChoiceTests(unittest.TestCase):
    """Discord authorises the account that makes the call, so an upload has to
    be made by an account that can actually manage expressions in that guild."""

    def controller(self, workers, accounts):
        return SimpleNamespace(
            workers=workers,
            find=lambda acc_id: accounts.get(acc_id),
            worker=lambda acc_id: workers.get(acc_id))

    def build(self, can={"one": False, "two": True}):
        guilds = {}
        workers = {}
        accounts = {}
        for acc_id, manage in can.items():
            guild = guild_for("42", manage, acc_id)
            guilds[acc_id] = guild
            workers[acc_id] = SimpleNamespace(
                bot=SimpleNamespace(get_guild=lambda gid, g=guild: g
                                    if gid == 42 else None))
            accounts[acc_id] = SimpleNamespace(id=acc_id, name=acc_id,
                                               logged_in=True)
        return self.controller(workers, accounts), guilds

    def test_preferred_account_is_used_when_it_can_manage(self):
        controller, guilds = self.build({"one": True, "two": True})
        used, guild = _uploader_for(controller, "42", "one")
        self.assertEqual(used, "one")
        self.assertIs(guild, guilds["one"])

    def test_another_account_is_borrowed_when_the_picked_one_cannot(self):
        controller, guilds = self.build({"one": False, "two": True})
        used, guild = _uploader_for(controller, "42", "one")
        self.assertEqual(used, "two")
        self.assertIs(guild, guilds["two"])

    def test_picked_account_is_kept_when_nobody_can_manage(self):
        controller, guilds = self.build({"one": False, "two": False})
        used, guild = _uploader_for(controller, "42", "one")
        self.assertEqual(used, "one",
                         "with no capable account Discord must be the one to "
                         "refuse, not the app")
        self.assertIs(guild, guilds["one"])

    def test_unknown_guild_returns_nothing(self):
        controller, _ = self.build({"one": True})
        controller.workers["one"] = SimpleNamespace(
            bot=SimpleNamespace(get_guild=lambda gid: None))
        used, guild = _uploader_for(controller, "999", "one")
        self.assertIsNone(used)
        self.assertIsNone(guild)

    def test_permission_flags_are_read_from_the_member(self):
        self.assertTrue(_can_manage_assets(
            SimpleNamespace(guild_permissions=permissions(True))))
        self.assertFalse(_can_manage_assets(
            SimpleNamespace(guild_permissions=permissions(False))))
        self.assertIsNone(_can_manage_assets(None))


if __name__ == "__main__":
    unittest.main()
