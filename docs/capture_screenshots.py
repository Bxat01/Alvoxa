"""Refresh docs screenshots from the current Alvoxa WPF desktop application.

Build the app first, then run:

    py -3.11 docs\\capture_screenshots.py

The app runs with an isolated, empty data directory and auto-login disabled.
The screenshots therefore contain no personal accounts or server data.
"""
from __future__ import annotations

import ctypes
import ctypes.wintypes as wt
import os
import struct
import subprocess
import sys
import tempfile
import time
import zlib

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DOCS = os.path.join(ROOT, "docs")
APP = os.path.join(ROOT, "desktop", "bin", "Release", "Alvoxa.exe")


# ---------------------------------------------------------------------------
# Win32 calls - without the argtypes/restype below, ctypes truncates the 64-bit
# handles to 32 bits on 64-bit Python and everything falls apart.
# ---------------------------------------------------------------------------
user32 = ctypes.windll.user32
gdi32 = ctypes.windll.gdi32

# Without this Windows reports the wrong window size on a scaled display and
# the capture comes out cropped.
for _mode in (2, 1):                       # 2 = per-monitor v2, 1 = system
    try:
        ctypes.windll.shcore.SetProcessDpiAwareness(_mode)
        break
    except Exception:
        try:
            user32.SetProcessDPIAware()
            break
        except Exception:
            pass

HWND = ctypes.c_void_p
HANDLE = ctypes.c_void_p

user32.GetWindowDC.argtypes = [HWND]
user32.GetWindowDC.restype = HANDLE
user32.GetDC.argtypes = [HWND]
user32.GetDC.restype = HANDLE
user32.ReleaseDC.argtypes = [HWND, HANDLE]
user32.ReleaseDC.restype = ctypes.c_int
user32.GetWindowRect.argtypes = [HWND, ctypes.POINTER(wt.RECT)]
user32.GetWindowRect.restype = wt.BOOL
user32.PrintWindow.argtypes = [HWND, HANDLE, wt.UINT]
user32.PrintWindow.restype = wt.BOOL
user32.EnumWindows.argtypes = [
    ctypes.WINFUNCTYPE(wt.BOOL, HWND, wt.LPARAM),
    wt.LPARAM,
]
user32.EnumWindows.restype = wt.BOOL
user32.GetWindowThreadProcessId.argtypes = [HWND, ctypes.POINTER(wt.DWORD)]
user32.GetWindowThreadProcessId.restype = wt.DWORD
user32.GetWindowTextLengthW.argtypes = [HWND]
user32.GetWindowTextLengthW.restype = ctypes.c_int
user32.GetWindowTextW.argtypes = [HWND, wt.LPWSTR, ctypes.c_int]
user32.GetWindowTextW.restype = ctypes.c_int
user32.IsWindowVisible.argtypes = [HWND]
user32.IsWindowVisible.restype = wt.BOOL
user32.SetForegroundWindow.argtypes = [HWND]
user32.SetForegroundWindow.restype = wt.BOOL
user32.ShowWindow.argtypes = [HWND, ctypes.c_int]
user32.ShowWindow.restype = wt.BOOL
user32.SetCursorPos.argtypes = [ctypes.c_int, ctypes.c_int]
user32.SetCursorPos.restype = wt.BOOL
user32.mouse_event.argtypes = [
    wt.DWORD, wt.DWORD, wt.DWORD, wt.DWORD, ctypes.c_size_t,
]
user32.PostMessageW.argtypes = [HWND, wt.UINT, wt.WPARAM, wt.LPARAM]
user32.PostMessageW.restype = wt.BOOL

gdi32.CreateCompatibleDC.argtypes = [HANDLE]
gdi32.CreateCompatibleDC.restype = HANDLE
gdi32.CreateCompatibleBitmap.argtypes = [HANDLE, ctypes.c_int, ctypes.c_int]
gdi32.CreateCompatibleBitmap.restype = HANDLE
gdi32.SelectObject.argtypes = [HANDLE, HANDLE]
gdi32.SelectObject.restype = HANDLE
gdi32.DeleteObject.argtypes = [HANDLE]
gdi32.DeleteObject.restype = wt.BOOL
gdi32.DeleteDC.argtypes = [HANDLE]
gdi32.DeleteDC.restype = wt.BOOL
gdi32.BitBlt.argtypes = [HANDLE, ctypes.c_int, ctypes.c_int, ctypes.c_int,
                         ctypes.c_int, HANDLE, ctypes.c_int, ctypes.c_int,
                         wt.DWORD]
gdi32.BitBlt.restype = wt.BOOL
gdi32.GetDIBits.argtypes = [HANDLE, HANDLE, wt.UINT, wt.UINT, ctypes.c_void_p,
                            ctypes.c_void_p, wt.UINT]
gdi32.GetDIBits.restype = ctypes.c_int

SRCCOPY = 0x00CC0020
PW_RENDERFULLCONTENT = 0x00000002
WM_CLOSE = 0x0010
MOUSEEVENTF_LEFTDOWN = 0x0002
MOUSEEVENTF_LEFTUP = 0x0004


class BITMAPINFOHEADER(ctypes.Structure):
    _fields_ = [
        ("biSize", wt.DWORD),
        ("biWidth", ctypes.c_long),
        ("biHeight", ctypes.c_long),
        ("biPlanes", wt.WORD),
        ("biBitCount", wt.WORD),
        ("biCompression", wt.DWORD),
        ("biSizeImage", wt.DWORD),
        ("biXPelsPerMeter", ctypes.c_long),
        ("biYPelsPerMeter", ctypes.c_long),
        ("biClrUsed", wt.DWORD),
        ("biClrImportant", wt.DWORD),
    ]


def _pixels(mem, bmp, w, h):
    """Read a GDI bitmap back as top-down RGB rows."""
    bmi = BITMAPINFOHEADER()
    bmi.biSize = ctypes.sizeof(BITMAPINFOHEADER)
    bmi.biWidth = w
    bmi.biHeight = -h                      # negative means top-down
    bmi.biPlanes = 1
    bmi.biBitCount = 32
    bmi.biCompression = 0                  # BI_RGB

    buf = ctypes.create_string_buffer(w * h * 4)
    if gdi32.GetDIBits(mem, bmp, 0, h, buf, ctypes.byref(bmi), 0) == 0:
        raise RuntimeError("GetDIBits failed")

    raw = buf.raw
    rows = []
    for y in range(h):
        line = raw[y * w * 4:(y + 1) * w * 4]      # one pixel is B,G,R,pad
        row = bytearray(w * 3)
        row[0::3] = line[2::4]                     # keep R,G,B
        row[1::3] = line[1::4]
        row[2::3] = line[0::4]
        rows.append(bytes(row))
    return rows


def _blank(rows):
    return all(byte == 0 for row in rows for byte in row)


def capture(hwnd):
    """Return (width, height, rgb_rows) for a window handle."""
    rect = wt.RECT()
    if not user32.GetWindowRect(HWND(hwnd), ctypes.byref(rect)):
        raise RuntimeError("GetWindowRect failed")
    w = rect.right - rect.left
    h = rect.bottom - rect.top
    if w < 2 or h < 2:
        raise RuntimeError(f"window has no usable size ({w}x{h})")

    src = user32.GetWindowDC(HWND(hwnd))
    mem = gdi32.CreateCompatibleDC(src)
    bmp = gdi32.CreateCompatibleBitmap(src, w, h)
    old = gdi32.SelectObject(mem, bmp)
    try:
        # PW_RENDERFULLCONTENT asks for the real pixels, even if another window
        # is sitting on top of ours.
        user32.PrintWindow(HWND(hwnd), mem, PW_RENDERFULLCONTENT)
        rows = _pixels(mem, bmp, w, h)

        if _blank(rows):
            # Some drivers just hand back an empty bitmap. Copy the screen
            # instead - the caller has already lifted the window to the front.
            print("   (PrintWindow returned an empty bitmap, copying screen)")
            screen = user32.GetDC(None)
            gdi32.BitBlt(mem, 0, 0, w, h, screen, rect.left, rect.top, SRCCOPY)
            user32.ReleaseDC(None, screen)
            rows = _pixels(mem, bmp, w, h)
    finally:
        gdi32.SelectObject(mem, old)
        gdi32.DeleteObject(bmp)
        gdi32.DeleteDC(mem)
        user32.ReleaseDC(HWND(hwnd), src)
    return w, h, rows


def write_png(path, w, h, rows):
    """Write 8-bit RGB rows as a PNG. zlib does the hard part."""
    raw = bytearray()
    for row in rows:
        raw.append(0)                      # filter type: none
        raw += row

    def chunk(tag, data):
        body = tag + data
        return (struct.pack(">I", len(data)) + body
                + struct.pack(">I", zlib.crc32(body) & 0xFFFFFFFF))

    ihdr = struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0)   # 8-bit truecolour

    with open(path, "wb") as fh:
        fh.write(b"\x89PNG\r\n\x1a\n")
        fh.write(chunk(b"IHDR", ihdr))
        fh.write(chunk(b"IDAT", zlib.compress(bytes(raw), 9)))
        fh.write(chunk(b"IEND", b""))


def find_window(pid, timeout=30):
    """Wait for the visible Alvoxa top-level window owned by this process."""
    callback_type = ctypes.WINFUNCTYPE(wt.BOOL, HWND, wt.LPARAM)
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        matches = []

        @callback_type
        def visit(hwnd, _):
            owner = wt.DWORD()
            user32.GetWindowThreadProcessId(hwnd, ctypes.byref(owner))
            if owner.value == pid and user32.IsWindowVisible(hwnd):
                length = user32.GetWindowTextLengthW(hwnd)
                title = ctypes.create_unicode_buffer(length + 1)
                user32.GetWindowTextW(hwnd, title, length + 1)
                if title.value == "Alvoxa":
                    matches.append(hwnd)
                    return False
            return True

        user32.EnumWindows(visit, 0)
        if matches:
            return matches[0]
        time.sleep(0.2)
    raise RuntimeError("Alvoxa did not open its main window within 30 seconds")


def click_navigation(hwnd, index):
    """Select a main navigation item using its position in the left rail."""
    rect = wt.RECT()
    if not user32.GetWindowRect(hwnd, ctypes.byref(rect)):
        raise RuntimeError("GetWindowRect failed while selecting a page")

    width = rect.right - rect.left
    height = rect.bottom - rect.top
    x = rect.left + int(width * 0.04)
    y = rect.top + int(height * (0.24 + 0.0505 * index))
    if not user32.SetCursorPos(x, y):
        raise RuntimeError("Could not position the pointer over the navigation")
    user32.mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, 0)
    user32.mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, 0)


def shoot(hwnd, name):
    user32.ShowWindow(hwnd, 9)  # SW_RESTORE
    user32.SetForegroundWindow(hwnd)
    time.sleep(0.35)
    w, h, rows = capture(hwnd)
    if _blank(rows):
        raise RuntimeError(f"Capture of {name} was empty")
    write_png(os.path.join(DOCS, name), w, h, rows)
    print(f"[shots] docs/{name}  {w}x{h}")


def main():
    if sys.platform != "win32":
        raise RuntimeError("Application screenshots can only be captured on Windows")
    if not os.path.isfile(APP):
        raise FileNotFoundError(
            "Build the current desktop app first by running build.bat"
        )
    os.makedirs(DOCS, exist_ok=True)

    data_dir = tempfile.mkdtemp(prefix="Alvoxa-Screenshots-")
    env = os.environ.copy()
    env["ALVOXA_NO_AUTOSTART"] = "1"
    env["ALVOXA_DATA_DIR"] = data_dir
    env["PYTHONIOENCODING"] = "utf-8"
    app = subprocess.Popen([APP], cwd=ROOT, env=env)
    try:
        hwnd = find_window(app.pid)
        user32.ShowWindow(hwnd, 9)
        user32.SetForegroundWindow(hwnd)
        time.sleep(5)

        for index, name in (
            (0, "Dashboard.png"),
            (1, "Account.png"),
            (2, "Join Server.png"),
            (5, "Voice.png"),
            (6, "Live Listen.png"),
            (7, "Routing.png"),
        ):
            click_navigation(hwnd, index)
            time.sleep(0.8)
            shoot(hwnd, name)
    finally:
        if app.poll() is None:
            hwnd = find_window(app.pid, timeout=2)
            user32.PostMessageW(hwnd, WM_CLOSE, 0, 0)
            try:
                app.wait(timeout=10)
            except subprocess.TimeoutExpired:
                app.terminate()
                app.wait(timeout=5)

    print("[shots] 6 current Alvoxa screenshots written to docs/")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
