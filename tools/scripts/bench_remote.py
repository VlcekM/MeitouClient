"""Run a bot swarm on another machine over a private OpenSSH stream-local reverse forward."""
import asyncio
import base64
import json
import os
from pathlib import Path, PurePosixPath
import re
import secrets
import shlex
import signal
import subprocess
import sys
import tempfile
from contextlib import contextmanager

LOCAL = "127.0.0.1"
BASE = ["--no-gpu", "--low-end", "--texture-quality", "4", "--no-steam-online"]
KEY_LIMIT = 1024 * 1024


def add_arguments(parser):
    parser.add_argument("--bot-ssh", help="SSH host of an isolated POSIX bot machine (requires --transport tcp)")
    parser.add_argument("--remote-bot-exe", help="Absolute MeitouClient path on that machine")


def validate(opts, parser):
    if opts.bot_ssh is None and opts.remote_bot_exe is None:
        return
    if not opts.bot_ssh or not re.fullmatch(r"(?:[\w.][\w.-]*@)?[\w][\w.-]*", opts.bot_ssh, re.ASCII):
        parser.error("--bot-ssh needs a host alias or user@hostname")
    if not opts.remote_bot_exe or not PurePosixPath(opts.remote_bot_exe).is_absolute():
        parser.error("--remote-bot-exe needs an absolute path on the bot machine")
    if opts.transport != "tcp":
        parser.error("Remote bot stages require --transport tcp")


def _remote_profile(profile, players):
    """Inline only the generated benchmark keys, never a save or a player's credentials."""
    if not profile or not profile.get("keys"):
        return profile
    path = Path(profile["keys"])
    if path.name != "bench.keys" or path.is_symlink() or not path.is_file():
        raise RuntimeError("Expected generated bench.keys")
    with path.open("rb") as stream:
        keys = stream.read(KEY_LIMIT + 1)
    if len(keys) > KEY_LIMIT or not keys.startswith(b"MBK1") or int.from_bytes(keys[4:8], "little") != players:
        raise RuntimeError("Unexpected format or size for generated bench.keys")
    return dict(profile, keys=base64.b64encode(keys).decode("ascii"))


@contextmanager
def remote_bots(opts, folder, port, players, profile=None):
    """Only the isolated game port is forwarded. The SSH session owns the swarm's lifetime."""
    sock = f"/tmp/meitou-{secrets.token_hex(16)}.sock"
    job = dict(exe=opts.remote_bot_exe, sock=sock, count=players, interval=opts.order, profile=_remote_profile(profile, players),
               lifetime=opts.timeout + opts.warmup + opts.seconds + 180)
    # A Unix listener avoids sshd GatewayPorts overriding a loopback TCP bind. Only static code goes on the command line.
    command = "python3 -u -c " + shlex.quote(Path(__file__).read_text(encoding="utf-8"))
    ssh = ["ssh", "-T", "-a", "-x", "-oBatchMode=yes", "-oStrictHostKeyChecking=yes", "-oControlPath=none",
           "-oExitOnForwardFailure=yes", "-oConnectTimeout=15", "-oServerAliveInterval=10", "-oServerAliveCountMax=2",
           "-R", f"{sock}:{LOCAL}:{port}", opts.bot_ssh, command]
    with (folder / "bots.log").open("wb") as log:
        proc = subprocess.Popen(ssh, stdin=subprocess.PIPE, stdout=log, stderr=subprocess.STDOUT,
                                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        try:
            proc.stdin.write(json.dumps(job, allow_nan=False).encode("ascii") + b"\n")
            proc.stdin.flush()
            yield proc
        finally:
            try:
                proc.stdin.close()
            except BrokenPipeError:
                pass
            try:
                proc.wait(15)
            except subprocess.TimeoutExpired:
                proc.kill()
                proc.wait()


async def _pump(reader, writer):
    while chunk := await reader.read(65536):
        writer.write(chunk)
        await writer.drain()


async def _bridge(reader, writer, sock):
    """Copy one bot connection to the private SSH socket until either side closes."""
    tasks = []
    try:
        upstream, output = await asyncio.open_unix_connection(sock)
        tasks = [asyncio.create_task(_pump(reader, output)), asyncio.create_task(_pump(upstream, writer))]
        await asyncio.wait(tasks, return_when=asyncio.FIRST_COMPLETED)
    finally:
        writer.close()
        if tasks:
            output.close()
            for task in tasks:
                task.cancel()
            await asyncio.gather(*tasks, return_exceptions=True)


def _environment(root, profile):
    """Use a private throwaway data directory on the bot machine."""
    env = {k: v for k, v in os.environ.items() if not k.startswith("MEITOU_") or k == "MEITOU_MODS_CFG"}
    if env.get("MEITOU_MODS_CFG"):
        env["MEITOU_MODS_CFG"] = str(Path(env["MEITOU_MODS_CFG"]).resolve())
    env["MEITOU_DATA_DIR"] = str(root)
    for name in ("meitou.server.json", "meitou.user.json"):
        (root / name).write_text("{}", encoding="utf-8")

    if profile is not None:
        if profile.get("keys"):
            path = root / "bench.keys"
            path.write_bytes(base64.b64decode(profile["keys"], validate=True))
            profile["keys"] = str(path)
        path = root / "profile.json"
        path.write_text(json.dumps(profile), encoding="utf-8")
        env["MEITOU_BOT_PROFILE"] = str(path)
    return env


async def _supervise(job, port, root):
    """EOF, hangup or a bounded runtime ends the swarm even if the runner has gone away."""
    loop = asyncio.get_running_loop()
    stop = asyncio.Event()
    loop.add_reader(sys.stdin.fileno(), stop.set)
    for sig in (signal.SIGTERM, signal.SIGHUP, signal.SIGINT):
        loop.add_signal_handler(sig, stop.set)
    args = [job["exe"], *BASE, "--connect", f"tcp://{LOCAL}:{port}", "--bots", str(job["count"]),
            "--bot-order", str(job["interval"]), "--quit-after", str(job["lifetime"])]
    proc = await asyncio.create_subprocess_exec(*args, cwd=root, env=_environment(root, job["profile"]),
                                                stdin=subprocess.DEVNULL, start_new_session=True)
    done = asyncio.create_task(proc.wait())
    closing = asyncio.create_task(stop.wait())
    try:
        await asyncio.wait((done, closing), timeout=job["lifetime"], return_when=asyncio.FIRST_COMPLETED)
    finally:
        loop.remove_reader(sys.stdin.fileno())
        closing.cancel()
        if proc.returncode is None:
            proc.terminate()
            try:
                await asyncio.wait_for(proc.wait(), 8)
            except asyncio.TimeoutError:
                proc.kill()
                await proc.wait()
    return proc.returncode


async def _run(job):
    """Entry point on the SSH host. Bind the swarm endpoint only on IPv4 loopback."""
    os.umask(0o077)
    sock = Path(job["sock"])
    if not sock.is_socket() or sock.is_symlink() or sock.stat().st_uid != os.getuid():
        raise RuntimeError("SSH did not create its private forwarding socket")
    try:
        if sock.stat().st_mode & 0o077:
            raise RuntimeError("SSH forwarding socket must be private to the bot account")
        with tempfile.TemporaryDirectory(prefix="meitou-bots-") as root:
            async with await asyncio.start_server(lambda r, w: _bridge(r, w, str(sock)), LOCAL, 0) as listener:
                return await _supervise(job, listener.sockets[0].getsockname()[1], Path(root))
    finally:
        sock.unlink(missing_ok=True)


if __name__ == "__main__":
    sys.exit(asyncio.run(_run(json.loads(sys.stdin.buffer.readline()))))
