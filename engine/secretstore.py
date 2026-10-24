"""Windows DPAPI helpers for data that must not sit on disk in the clear.

DPAPI (CryptProtectData) ties the key to the signed-in Windows user, so an
accounts file copied to another machine - or read by another account on the
same machine - cannot be decrypted.  There is no password to store and no
key file to lose, which is exactly what a desktop app wants.

Everything degrades gracefully: on a non-Windows host (or if the API call
fails) ``available()`` returns False and callers fall back to plain JSON.
"""

from __future__ import annotations

import ctypes
from ctypes import wintypes

_CRYPTPROTECT_UI_FORBIDDEN = 0x1


class _Blob(ctypes.Structure):
    _fields_ = [
        ("cbData", wintypes.DWORD),
        ("pbData", ctypes.POINTER(ctypes.c_char)),
    ]


def _blob(data: bytes):
    buffer = ctypes.create_string_buffer(data, max(len(data), 1))
    return _Blob(len(data), ctypes.cast(buffer, ctypes.POINTER(ctypes.c_char))), buffer


def _take(blob: _Blob) -> bytes:
    try:
        return ctypes.string_at(blob.pbData, blob.cbData)
    finally:
        ctypes.windll.kernel32.LocalFree(blob.pbData)


def _crypt32():
    if not hasattr(ctypes, "windll"):
        return None
    try:
        lib = ctypes.windll.crypt32
    except (AttributeError, OSError):
        return None
    lib.CryptProtectData.argtypes = [
        ctypes.POINTER(_Blob), wintypes.LPCWSTR, ctypes.POINTER(_Blob),
        ctypes.c_void_p, ctypes.c_void_p, wintypes.DWORD,
        ctypes.POINTER(_Blob),
    ]
    lib.CryptProtectData.restype = wintypes.BOOL
    lib.CryptUnprotectData.argtypes = [
        ctypes.POINTER(_Blob), ctypes.POINTER(wintypes.LPWSTR),
        ctypes.POINTER(_Blob), ctypes.c_void_p, ctypes.c_void_p,
        wintypes.DWORD, ctypes.POINTER(_Blob),
    ]
    lib.CryptUnprotectData.restype = wintypes.BOOL
    return lib


def available() -> bool:
    return _crypt32() is not None


def protect(data: bytes) -> bytes:
    """Encrypt *data* for the current Windows user."""
    lib = _crypt32()
    if lib is None:
        raise OSError("DPAPI is not available on this platform")
    source, keep_alive = _blob(data)  # noqa: F841 - keep the buffer alive
    out = _Blob()
    if not lib.CryptProtectData(
        ctypes.byref(source), None, None, None, None,
        _CRYPTPROTECT_UI_FORBIDDEN, ctypes.byref(out),
    ):
        raise ctypes.WinError()
    return _take(out)


def unprotect(data: bytes) -> bytes:
    """Decrypt data produced by :func:`protect` for this Windows user."""
    lib = _crypt32()
    if lib is None:
        raise OSError("DPAPI is not available on this platform")
    source, keep_alive = _blob(data)  # noqa: F841 - keep the buffer alive
    out = _Blob()
    if not lib.CryptUnprotectData(
        ctypes.byref(source), None, None, None, None,
        _CRYPTPROTECT_UI_FORBIDDEN, ctypes.byref(out),
    ):
        raise ctypes.WinError()
    return _take(out)
