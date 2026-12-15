"""Entry point: ``py -3.13 -m engine``.

Reads one JSON request per line on stdin, writes one response per line on
stdout, and pushes state events in between.  See protocol.py for the framing.
"""

from __future__ import annotations

import argparse
import sys


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(
        prog="engine",
        description="Alvoxa engine - the headless half of the app.")
    parser.add_argument("--accounts", default="",
                        help="use a different accounts.json")
    parser.add_argument("--connect", action="store_true",
                        help="log the stored accounts in on startup")
    parser.add_argument("--no-log-file", action="store_true",
                        help="do not mirror the log into engine.log")
    args = parser.parse_args(argv)

    # Nothing may print to stdout except the protocol, so grab the real
    # stream first and point sys.stdout at stderr for everyone else.
    from .protocol import Channel, protect_stdout
    real_stdout = protect_stdout()

    from . import config, log
    from .engine import Engine
    from .server import Server

    if args.no_log_file:
        log.disable_file_log()
    if args.accounts:
        config.ACCOUNTS_FILE = args.accounts

    log.info(f"{config.PROJECT_NAME} engine {config.PROJECT_VERSION} starting "
             f"(python {sys.version.split()[0]}) from {config.DATA_DIR}")
    log.info(f"accounts: {config.ACCOUNTS_FILE}")

    channel = Channel(sys.stdin, real_stdout or sys.stderr)
    engine = Engine()
    if args.connect:
        engine.controller.start_all()

    try:
        return Server(channel, engine).serve()
    except KeyboardInterrupt:
        engine.shutdown()
        return 0


if __name__ == "__main__":
    raise SystemExit(main())
