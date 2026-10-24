import sys
import os

# Ensure the executable's directory and parent directories are in path
if getattr(sys, 'frozen', False):
    # Running as compiled executable
    exe_dir = os.path.dirname(sys.executable)
    sys.path.insert(0, exe_dir)
    # Also add parent if needed
    parent_dir = os.path.dirname(exe_dir)
    if parent_dir and parent_dir not in sys.path:
        sys.path.insert(0, parent_dir)

try:
    from engine.__main__ import main
    if __name__ == "__main__":
        raise SystemExit(main())
except Exception as e:
    import traceback
    traceback.print_exc(file=sys.stderr)
    sys.exit(1)
