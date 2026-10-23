"""Discord's picture objects, turned into the hash the window builds from.

A guild icon and a user avatar are handed to the library as an ``Asset``, not
as a string.  ``str(asset)`` is the whole address on the CDN - which looks
right in a log line and is completely useless to the window, which has to
write its own address from the *hash*.  ``asset.key`` is that hash.  Every
place that reads an avatar therefore goes through here.
"""

from __future__ import annotations


def asset_hash(value) -> str:
    """The hash of an avatar or icon, or "" when there is none.

    Anything whose ``.key`` is the hash goes through the first branch; a
    plain string (already a hash, or a whole URL from somewhere else) is
    accepted too, so this never has to be re-visited when the library
    changes its mind about which one it returns.
    """
    if not value:
        return ""

    try:
        key = getattr(value, "key", None)
    except Exception:
        key = None
    if key:
        return str(key)

    text = str(value).strip()
    if not text:
        return ""

    # A whole address: strip the size it asked for, then the file name.
    if "://" in text or text.startswith("//"):
        text = text.split("?", 1)[0].rstrip("/")
        text = text.rsplit("/", 1)[-1]
        if "." in text:
            text = text.rsplit(".", 1)[0]
    return text


def avatar_hash(user) -> str:
    """The global avatar of a user, whichever object was handed over.

    A ``Member`` has its own ``avatar`` for the picture it uses inside one
    server, and that one lives at a different address (``guilds/<id>/users/
    ...``) which the window cannot build from a user id and a hash.  The
    account's own picture is what is wanted in every row, so the user behind
    the member is read instead.
    """
    if user is None:
        return ""
    inner = getattr(user, "user", None)
    return asset_hash(getattr(inner if inner is not None else user,
                              "avatar", None))
