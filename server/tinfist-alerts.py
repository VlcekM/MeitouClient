#!/usr/bin/env python3
"""Drain one dedicated server's moderation notices from the existing bot service."""

import json
import os
import re
import sys
import urllib.error
import urllib.request
from pathlib import Path


class NoRedirect(urllib.request.HTTPRedirectHandler):
    """Keep the authorization header on Discord's API host."""

    def redirect_request(self, *args, **kwargs):
        return None


def deliver(folder, token, channel):
    """Leave unsent messages for the next timer run."""
    opener = urllib.request.build_opener(NoRedirect)
    url = f"https://discord.com/api/v10/channels/{channel}/messages"
    for path in sorted(folder.glob("*.txt")):
        if not re.fullmatch(r"[0-9]+-[0-9a-f]{32}\.txt", path.name) or path.is_symlink():
            continue

        content = path.read_text(encoding="utf-8")
        payload = {
            "content": content,
            "allowed_mentions": {"parse": []},
            "flags": 4,
            "nonce": path.stem[-24:],
            "enforce_nonce": True,
        }
        request = urllib.request.Request(url, data=json.dumps(payload).encode(), headers={
            "Authorization": f"Bot {token}",
            "Content-Type": "application/json",
            "User-Agent": "Meitou-Tinfist/1.0",
        })
        with opener.open(request, timeout=8) as response:
            if response.status != 200:
                return 1

        path.unlink()

    return 0


def main():
    """Never use the public status channel or print credentials and message bodies."""
    channel = os.environ.get("DISCORD_MODERATION_CHANNEL")
    if not channel:
        return 0

    token = os.environ.get("DISCORD_BOT_TOKEN")
    if not token or not re.fullmatch(r"[0-9]{17,20}", channel) or len(sys.argv) != 2:
        return 1
    if channel == os.environ.get("DISCORD_STATUS_CHANNEL"):
        return 1

    try:
        return deliver(Path(sys.argv[1]), token, channel)
    except urllib.error.HTTPError as error:
        print(f"Moderation alert deferred (HTTP {error.code})", file=sys.stderr)
    except (OSError, ValueError):
        print("Moderation alert deferred", file=sys.stderr)

    return 1


if __name__ == "__main__":
    sys.exit(main())
