# Progress

## Normal routing / creator-channel behavior

- Inspected the existing Normal routing path and voice-state handler. Normal routing joins its configured route target and waits; the inspected path does not create temporary voice channels. The reported creator-channel return loop therefore could not be reproduced or attributed to a Normal-mode transition in the current source.
- Kept the personal-account voice engine and Normal routing behavior unchanged. Added an independent, authorized-bot creator-channel flow in Follow Me instead. A configured user joining the creator channel triggers one destination channel; the bot moves that user and treats the move as complete only after voice-state confirmation.
- Added per-user/per-server operation locking and duplicate-entry tracking, destination association, cancellation on disconnect/shutdown, permission/API error reporting, and cleanup of an empty room after a failed move. The bot verifies that its connected identity is a bot account.
- Added regression coverage for successful routing, duplicate events, unrelated voice updates, failed movement, disconnect during creation, concurrent users, subsequent manual moves, channel-creation failures, non-bot identity, and shutdown cleanup.

## Verification

- `python -m pytest tests\test_follow_me_bot.py tests\test_route_plans.py tests\test_voice_stability.py tests\test_engine_startup.py -q` — **34 passed**.
- `python -m compileall -q engine\follow_me.py engine\follow_me_bot.py engine\controller.py engine\commands.py engine\engine.py` — passed.
- `.\build.bat` — passed; produced `desktop\bin\Release\Alvoxa.exe`.
- No live Discord server/bot integration test was run. The bot must be installed in the target server with the required channel, move-member, and channel-management permissions.

The original Normal-mode loop is not claimed as fixed: the current Normal path contains no temporary-channel creation flow to fix. The bot implementation is a separate safe alternative, not a change to Normal routing.
