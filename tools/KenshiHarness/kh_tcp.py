"""Loopback TCP front end for the installed RE_Kenshi harness. See README.md."""

import argparse
import asyncio
import hmac
import json
import os
from pathlib import Path
import secrets
import shlex
import subprocess


# Process lifetime and low-level memory diagnostics stay on the local command line.
COMMANDS = frozenset("""
    load ping cancel shot ui state containers click mouse drag scroll key type speed wait
    camera select standing track order window sound goals plans scores machines finders
""".split())
MAX_LINE = 64 * 1024
MAX_CLIENTS = 8


def arguments(command):
    """Split quoted captions and filenames without consuming Windows path separators."""
    lexer = shlex.shlex(command, posix=True)
    lexer.whitespace_split = True
    lexer.commenters = ""
    lexer.quotes = '"'
    lexer.escape = ""
    args = list(lexer)
    if not args or args[0] not in COMMANDS:
        raise ValueError("expected a KenshiHarness play command")
    if len(args) > 32 or "\0" in command:
        raise ValueError("kh accepts up to 32 arguments without NUL bytes")
    return args


def output(text):
    """Keep structured replies structured and preserve multiline console output."""
    try:
        value = json.loads(text)
        if isinstance(value, (dict, list)):
            # Non-finite game values are valid console text but cannot go on the JSON wire.
            json.dumps(value, allow_nan=False)
            return value
    except ValueError:
        pass
    return {"text": text}


async def execute(exe, command):
    """Use kh's normal pipe client, including its load completion and screenshot handling."""
    args = arguments(command)
    child = await asyncio.create_subprocess_exec(
        exe, *args, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
        creationflags=subprocess.CREATE_NO_WINDOW,
    )
    stdout, stderr = await child.communicate()
    if child.returncode:
        reason = (stderr or stdout).decode("utf-8", "replace").rstrip()
        return {"ok": False, "error": reason or f"kh exited with {child.returncode}", "exitCode": child.returncode}

    return {"ok": True, "data": output(stdout.decode("utf-8", "replace").rstrip("\r\n"))}


async def reply(exe, line):
    """Echo the caller's id, using integers for decimal ids as Meitou does."""
    key, _, command = line.strip().partition(b" ")
    request_id = key.decode("utf-8", "replace")
    if key.isdigit() and len(key) <= 19 and int(key) < 2**63:
        request_id = int(key)

    try:
        result = await execute(exe, command.decode("utf-8"))
    except (OSError, ValueError) as error:
        result = {"ok": False, "error": str(error)}
    return {"id": request_id, **result}


async def send(writer, result):
    """Each reply occupies one line even when kh printed a whole widget tree."""
    writer.write(json.dumps(result, separators=(",", ":"), allow_nan=False).encode() + b"\n")
    await asyncio.wait_for(writer.drain(), 30)


class Bridge:
    """One sequential stream per client. Other clients can ping or cancel during a wait."""

    def __init__(self, exe, token):
        self.exe = exe
        self.auth = b"AUTH " + token.encode()
        self.clients = 0

    async def accept(self, reader, writer):
        self.clients += 1
        try:
            if self.clients > MAX_CLIENTS:
                return
            line = await asyncio.wait_for(reader.readline(), 5)
            if not hmac.compare_digest(line.rstrip(b"\r\n"), self.auth):
                await send(writer, {"ok": False, "error": "authentication failed"})
                return

            await send(writer, {"ok": True})
            while line := await reader.readline():
                if not line.endswith(b"\n"):
                    break
                await send(writer, await reply(self.exe, line))
        except (OSError, asyncio.TimeoutError, ValueError):
            # A disconnect, overlong line or stalled reader ends just this session.
            pass
        finally:
            self.clients -= 1
            writer.close()


async def serve(exe, port):
    """Report the endpoint and any generated token only to the launcher."""
    token = os.environ.pop("KH_CONTROL_TOKEN", "")
    if "\n" in token or "\r" in token:
        raise ValueError("KH_CONTROL_TOKEN must fit on one line")
    generated = {} if token else {"token": secrets.token_urlsafe(32)}
    bridge = Bridge(exe, token or generated["token"])
    async with await asyncio.start_server(bridge.accept, "127.0.0.1", port, limit=MAX_LINE) as server:
        print(json.dumps({"port": server.sockets[0].getsockname()[1], **generated}), flush=True)
        await server.serve_forever()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--kh", type=Path, default=Path(__file__).with_name("kh.exe"))
    parser.add_argument("--port", type=int, default=0, help="loopback TCP port (default: automatic)")
    options = parser.parse_args()
    if not options.kh.is_file() or options.kh.name.lower() != "kh.exe":
        parser.error("supply the installed kh.exe with --kh")
    if not 0 <= options.port <= 65535:
        parser.error("port must be 0-65535")

    try:
        asyncio.run(serve(options.kh.resolve(), options.port))
    except (OSError, ValueError) as error:
        parser.error(str(error))
    except KeyboardInterrupt:
        pass


if __name__ == "__main__":
    main()
