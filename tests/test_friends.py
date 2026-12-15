import unittest
from types import SimpleNamespace

from engine import commands, social
from engine.errors import EngineError


def user(user_id, name, display=None):
    return SimpleNamespace(id=user_id, name=name,
                           display_name=display if display is not None else name)


def controller_with(users, workers=None):
    bot = SimpleNamespace(users=list(users))
    workers = workers or {"one": SimpleNamespace(bot=bot)}
    return SimpleNamespace(
        workers=workers,
        find=lambda acc_id: SimpleNamespace(id=acc_id, name=acc_id, note=""),
        worker=lambda acc_id: workers.get(acc_id))


class FriendResolutionTests(unittest.TestCase):
    def test_the_commands_are_registered(self):
        for name in ("friends.list", "friends.add", "friends.remove",
                     "presence.set"):
            self.assertIn(name, commands.COMMANDS)

    def test_a_user_id_is_used_as_it_is(self):
        controller = controller_with([])
        self.assertEqual(social._resolve_user(controller, "123456789012345678"),
                         123456789012345678)

    def test_an_id_copied_from_discord_with_a_name_works(self):
        controller = controller_with([])
        self.assertEqual(social._resolve_user(controller, "someone (445566778899)"),
                         445566778899)

    def test_an_exact_username_resolves_when_one_account_saw_them(self):
        controller = controller_with([user(111, "Alice", "alice")])
        self.assertEqual(social._resolve_user(controller, "@alice"), 111)

    def test_an_ambiguous_name_is_refused_instead_of_guessed(self):
        controller = controller_with([user(111, "alex"), user(222, "alexa")])
        with self.assertRaises(EngineError) as raised:
            social._resolve_user(controller, "ale")
        self.assertEqual(raised.exception.code, "user_ambiguous")
        self.assertIn("alex", raised.exception.message)

    def test_an_unknown_name_asks_for_the_id(self):
        controller = controller_with([user(111, "Alice")])
        with self.assertRaises(EngineError) as raised:
            social._resolve_user(controller, "bob")
        self.assertEqual(raised.exception.code, "user_not_found")
        self.assertIn("user id", raised.exception.message.lower())

    def test_an_empty_token_is_refused(self):
        with self.assertRaises(EngineError):
            social._resolve_user(controller_with([]), "   ")


class FriendErrorWordingTests(unittest.TestCase):
    def test_rate_limit_is_explained(self):
        self.assertIn("rate", social._explain(Exception("429 Too Many Requests")).lower())

    def test_a_block_is_named(self):
        self.assertIn("block", social._explain(Exception("You are blocked")).lower())

    def test_an_unknown_user_is_named(self):
        self.assertIn("does not exist",
                      social._explain(Exception("404 Unknown User")))


class PresenceValidationTests(unittest.TestCase):
    def test_an_unknown_status_is_refused_before_anything_runs(self):
        controller = controller_with([])
        with self.assertRaises(EngineError) as raised:
            social.set_status(controller, ["one"], "sleeping")
        self.assertEqual(raised.exception.code, "bad_input")

    def test_no_account_is_refused(self):
        controller = controller_with([])
        with self.assertRaises(EngineError) as raised:
            social.set_status(controller, [], "online")
        self.assertEqual(raised.exception.code, "no_selection")


class PresenceRunTests(unittest.TestCase):
    """These run the real engine loop, because the bug they cover was handing
    a future to run_coroutine_threadsafe instead of a coroutine."""

    def make(self, names):
        calls = []

        async def change_presence(status=None, **kwargs):
            calls.append(status)

        bots = {}
        workers = {}
        accounts = {}
        for name in names:
            bot = SimpleNamespace(users=[], change_presence=change_presence)
            bots[name] = bot
            workers[name] = SimpleNamespace(bot=bot)
            accounts[name] = SimpleNamespace(id=name, name=name, note="")
        controller = SimpleNamespace(
            workers=workers,
            find=lambda acc_id: accounts.get(acc_id),
            worker=lambda acc_id: workers.get(acc_id))
        return controller, calls

    def test_status_reaches_every_account(self):
        controller, calls = self.make(["one", "two", "three"])
        reply = social.set_status(controller, ["one", "two", "three"], "online")
        self.assertEqual(reply["count"], 3)
        self.assertEqual(len(calls), 3)

    def test_one_broken_account_does_not_stop_the_others(self):
        controller, calls = self.make(["one", "two"])

        async def boom(status=None, **kwargs):
            raise RuntimeError("nope")

        controller.workers["one"].bot.change_presence = boom
        reply = social.set_status(controller, ["one", "two"], "idle")
        self.assertEqual(reply["count"], 1)
        self.assertEqual(len(calls), 1)


class FriendRequestRunTests(unittest.TestCase):
    def test_a_request_is_sent_from_every_ticked_account(self):
        sent = []

        class Http:
            async def add_relationship(self, user_id, type=None, action=None):
                sent.append(user_id)

        async def no_presence(**kwargs):
            return None

        target = user(987654321, "target")
        workers = {}
        accounts = {}
        for name in ("one", "two"):
            bot = SimpleNamespace(users=[target], http=Http(),
                                  get_relationship=lambda uid: None,
                                  change_presence=no_presence)
            workers[name] = SimpleNamespace(bot=bot)
            accounts[name] = SimpleNamespace(id=name, name=name, note="")
        controller = SimpleNamespace(
            workers=workers,
            find=lambda acc_id: accounts.get(acc_id),
            worker=lambda acc_id: workers.get(acc_id))

        reply = social.add_friend(controller, ["one", "two"], "target")

        self.assertEqual(reply["count"], 2)
        self.assertEqual(sent, [987654321, 987654321])


if __name__ == "__main__":
    unittest.main()
