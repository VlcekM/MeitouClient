#!/usr/bin/env python3
"""Measure a fresh local dedicated server and active replica bots per stage."""
import argparse
import base64
import csv
import http.client
import json
import math
import os
from pathlib import Path
import re
import secrets
import socket
import statistics
import subprocess
import sys
import time
from contextlib import contextmanager

LOCAL = "127.0.0.1"
BASE = ["--no-gpu", "--low-end", "--texture-quality", "4", "--no-steam-online"]
LOAD = ("end", "simulationMs", "sendsPerSecond", "clients", "budgetMs", "effectiveSpeed", "smoothedWorkMs", "thresholdMs")
LOOP = ("steps", "workMeanMs", "workP95Ms", "workP99Ms", "workMaxMs", "gapP99Ms", "gapMaxMs", "pausedMs", "allocatedMB")
ALLOCATION = ("allocationSeconds", "peakAllocatedMBps", "allocationGapMs")
BOT = re.compile(r"bots (\d+) seated, (\d+) refused, (\d+) closed of (\d+); (\d+) frames .*? (\d+) failed, (\d+) orders, "
                 r"(\d+) events, worst frame gap (\d+) ms, (\d+) ordered")
BOT_KEYS = ("seated", "refused", "closed", "total", "frames", "failed", "orders", "events", "worstGapMs", "ordered")


def arguments():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--exe", type=Path, required=True, help="MeitouClient executable")
    parser.add_argument("--bot-exe", type=Path, help="Compatible MeitouClient build to drive the bots, defaults to --exe")
    parser.add_argument("--save", type=Path, help="Local save directory, otherwise start a new game")
    parser.add_argument("--players", type=int, nargs="+", default=[300, 400, 450])
    parser.add_argument("--seconds", type=int, default=120, help="Measured seconds per stage, rounded up to whole log windows")
    parser.add_argument("--warmup", type=int, default=30, help="Seconds after every bot has ordered")
    parser.add_argument("--timeout", type=int, default=600, help="Seconds allowed for startup and then for admission")
    parser.add_argument("--order", type=float, default=6, help="Mean seconds between movement orders per bot")
    parser.add_argument("--towns", default="", help="Additional comma-separated spawn towns to distribute the bots")
    parser.add_argument("--battle", type=int, default=0, help="Spawn 1-30 hostile records at the first bot just after warmup")
    parser.add_argument("--enemy", default="Dust Bandit", help="Character or squad record name or id for --battle")
    parser.add_argument("--save-during-run", action="store_true", help="Exercise a local save during measurement")
    parser.add_argument("--slowshift", choices=["on", "off", "always"], default="on")
    parser.add_argument("--nav-prebake", choices=["none", "towns", "all"], default="towns")
    parser.add_argument("--threads", type=int, help="Server simulation threads")
    parser.add_argument("--send-rate", type=int, default=15)
    parser.add_argument("--join-rate", type=int, default=0, help="Dedicated admission limit per second, 0 to disable pacing")
    parser.add_argument("--transport", choices=["udp", "tcp"], default="udp")
    parser.add_argument("--output", type=Path, required=True, help="New local directory for measurements, private logs and data")
    opts = parser.parse_args()
    opts.exe = opts.exe.resolve()
    opts.bot_exe = opts.bot_exe.resolve() if opts.bot_exe else opts.exe
    if not opts.exe.is_file() or not opts.bot_exe.is_file() or (opts.save and not opts.save.is_dir()):
        parser.error("Provide the executable and, if loading, an existing local save directory")
    if min(opts.players) < 1 or opts.seconds < 1 or opts.warmup < 0 or opts.timeout < 1 or not 0 <= opts.join_rate <= 50:
        parser.error("Players, duration and timeout must be positive, warmup nonnegative and join rate 0-50")
    if not math.isfinite(opts.order) or opts.order < 0.5 or opts.send_rate < 1 or (opts.threads is not None and opts.threads < 1):
        parser.error("Order interval must be at least 0.5 seconds, send rate and thread count positive")
    if not 0 <= opts.battle <= 30 or not opts.enemy.strip() or any(c in opts.enemy for c in '"\r\n'):
        parser.error("Battle size must be 0-30 and enemy a single record name or id without double quotes")
    opts.output = opts.output.resolve()
    return opts


def free_port(kind):
    with socket.socket(socket.AF_INET, kind) as sock:
        sock.bind((LOCAL, 0))
        return sock.getsockname()[1]


class Admin:
    """Direct loopback HTTP, no proxy, redirect, saved credentials or external server option."""

    def __init__(self):
        self.port = free_port(socket.SOCK_STREAM)
        self.password = secrets.token_urlsafe(32)

    def request(self, command=None, since=0):
        auth = base64.b64encode(("admin:" + self.password).encode()).decode()
        headers = {"Authorization": "Basic " + auth, "X-Meitou": "admin", "Content-Type": "application/json"}
        conn = http.client.HTTPConnection(LOCAL, self.port, timeout=120 if command == "save server-bench" else 15)
        try:
            if command:
                conn.request("POST", "/api/rcon", json.dumps(command), headers)
            else:
                conn.request("GET", f"/api/load?since={since}", headers=headers)
            response = conn.getresponse()
            body = response.read().decode()
            if response.status != 200:
                raise RuntimeError(f"Local admin HTTP {response.status}")
            return body if command else json.loads(body)["samples"]
        finally:
            conn.close()


@contextmanager
def process(exe, folder, name, args, **extra):
    root = folder / name
    root.mkdir()
    # Mask any fallback settings beside the executable and keep saves out of the user's data directory.
    for file in ("meitou.server.json", "meitou.user.json"):
        (root / file).write_text("{}", encoding="utf-8")
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith("MEITOU_") or k.upper() == "MEITOU_MODS_CFG"}
    if env.get("MEITOU_MODS_CFG"):
        env["MEITOU_MODS_CFG"] = str(Path(env["MEITOU_MODS_CFG"]).resolve())
    env.update(MEITOU_DATA_DIR=str(root), **extra)
    with (folder / f"{name}.log").open("wb") as log:
        proc = subprocess.Popen([str(exe), *BASE, *args], cwd=root, env=env, stdin=subprocess.DEVNULL, stdout=log,
                                stderr=subprocess.STDOUT, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        try:
            yield proc
        finally:
            if proc.poll() is None:
                proc.terminate()
                try:
                    proc.wait(10)
                except subprocess.TimeoutExpired:
                    proc.kill()
                    proc.wait()


def check(server, bots=None):
    if server.poll() is not None:
        raise RuntimeError(f"Server exited with {server.returncode}, see server.log")
    if bots and bots.poll() is not None:
        raise RuntimeError(f"Bots exited with {bots.returncode}, see bots.log")


def start_clock(server, admin, timeout):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        check(server)
        try:
            reply = admin.request("speed 1")
            if not reply.startswith("speed: 1x"):
                raise RuntimeError("The server did not acknowledge the 1x clock override")
            return
        except ConnectionRefusedError:
            time.sleep(1)
    raise RuntimeError("Server startup timed out, see server.log")


def bot_status(stream, players):
    # A summary can still be in the middle of a write when we reach the file's end.
    while True:
        offset = stream.tell()
        line = stream.readline()
        if not line.endswith("\n"):
            stream.seek(offset)
            return
        match = BOT.search(line)
        if match:
            state = dict(zip(BOT_KEYS, map(int, match.groups())))
            if state["refused"] or state["closed"] or state["total"] != players:
                raise RuntimeError("Bot connection loss or refusal, see bots.log")
            yield state


def wait_ready(opts, server, bots, stream, players):
    deadline = time.monotonic() + opts.timeout
    ready = None
    while time.monotonic() < deadline or ready is not None:
        check(server, bots)
        for state in bot_status(stream, players):
            if ready is not None:
                ready = state
                continue
            print(f"{state['seated']}/{players} seated, {state['ordered']} have ordered", flush=True)
            if state["ordered"] == state["seated"] == players:
                ready = state
                start = time.monotonic()
        if ready is not None and time.monotonic() - start >= opts.warmup:
            return ready
        time.sleep(1)
    raise RuntimeError("Timed out waiting for all bots to seat and order, see bots.log")


def wait_window(admin, server, bots, since):
    deadline = time.monotonic() + 60
    while time.monotonic() < deadline:
        check(server, bots)
        rows = admin.request(since=since)
        if rows:
            return rows[0]
        time.sleep(1)
    raise RuntimeError("No complete load window for 60 seconds")


def exercise(opts, admin):
    if opts.battle:
        reply = admin.request(f'spawn "{opts.enemy}" @bot-0000 --count {opts.battle} --faction hostile')
        if not reply.startswith(f"spawned {opts.battle} x "):
            raise RuntimeError("Hostile spawn failed, check --enemy and bots.log")
    if opts.save_during_run:
        if not admin.request("save server-bench").startswith("saved (server-bench)"):
            raise RuntimeError("Local save failed, see server.log")


def measure(opts, folder, players, admin, server, bots, stream, ready):
    # Discard the partial window containing warmup. Keep a whole number of subsequent windows.
    old = admin.request()
    start = wait_window(admin, server, bots, old[-1][0] if old else 0)[0]
    for state in bot_status(stream, players):
        ready = state
    exercise(opts, admin)
    since = start
    rows = []
    statuses = []
    while since - start < opts.seconds:
        row = dict(zip(LOAD, wait_window(admin, server, bots, since)))
        if row["clients"] != players or row["simulationMs"] is None:
            raise RuntimeError("Unexpected client count or paused simulation")
        statuses.extend(bot_status(stream, players))
        since = row["end"]
        row["tps"] = round(row["effectiveSpeed"] * 1000 / row["budgetMs"], 3)
        rows.append(row)
        print(f"{players} clients, {since-start}s, {row['tps']} TPS, {row['effectiveSpeed']}x, "
              f"{row['sendsPerSecond']} sends/s", flush=True)
    if not statuses or any(s["seated"] != players or s["ordered"] != players for s in statuses):
        raise RuntimeError("Missing or incomplete bot telemetry")
    if statuses[-1]["frames"] <= ready["frames"]:
        raise RuntimeError("Bots applied no frames during measurement")
    report(folder, rows, ready, statuses)


def add_loop_profiles(folder, rows):
    # The profile is logged on the same frame as the dashboard sample. Older hosts have no profiles.
    samples = {row["end"]: row for row in rows}
    before = []
    with (folder / "server.log").open(encoding="utf-8", errors="replace") as log:
        for line in log:
            if "loopprof " not in line:
                continue
            fields = {k: float(v) for k, v in re.findall(r"(\w+)=([0-9.]+)", line)}
            end = fields.get("at")
            if end is None:
                continue
            if end < rows[0]["end"] and "peakAllocatedMBps" in fields:
                before.append(fields["peakAllocatedMBps"])
            row = samples.get(end)
            if row is not None and all(k in fields for k in LOOP):
                row.update({k: fields[k] for k in (*LOOP, *ALLOCATION) if k in fields})
                if row.get("allocationSeconds", 0) > 0:
                    row["allocatedMBps"] = round(row["allocatedMB"] / row["allocationSeconds"], 3)
    return max(before, default=None)


def allocation_summary(rows, steps):
    result = {"allocatedMBPerStep": round(sum(r["allocatedMB"] for r in rows) / steps, 4)}
    if all(r.get("allocationSeconds", 0) > 0 for r in rows):
        seconds = sum(r["allocationSeconds"] for r in rows)
        result["allocatedMBps"] = round(sum(r["allocatedMB"] for r in rows) / seconds, 3)
    for key in ("peakAllocatedMBps", "allocationGapMs"):
        if all(key in r for r in rows):
            result[key] = max(r[key] for r in rows)
    return result


def report(folder, rows, ready, statuses):
    before_peak = add_loop_profiles(folder, rows)
    profiled = [r for r in rows if "steps" in r]
    with (folder / "windows.csv").open("w", newline="", encoding="utf-8") as file:
        writer = csv.DictWriter(file, fieldnames=[*LOAD, "tps", *LOOP, *ALLOCATION, "allocatedMBps"])
        writer.writeheader()
        writer.writerows(rows)

    summary = {k: round(statistics.mean(r[k] for r in rows), 3) for k in ("simulationMs", "effectiveSpeed", "tps", "sendsPerSecond")}
    summary.update(windows=len(rows), clients=rows[0]["clients"], worstBotGapMs=max(s["worstGapMs"] for s in statuses),
                   minTps=min(r["tps"] for r in rows), minEffectiveSpeed=min(r["effectiveSpeed"] for r in rows),
                   failedFrames=statuses[-1]["failed"] - ready["failed"], orders=statuses[-1]["orders"] - ready["orders"],
                   frames=statuses[-1]["frames"] - ready["frames"], profiledWindows=len(profiled))
    if before_peak is not None:
        summary["preMeasurementPeakAllocatedMBps"] = before_peak
    if len(profiled) == len(rows):
        steps = sum(r["steps"] for r in rows)
        summary["workMeanMs"] = round(sum(r["workMeanMs"] * r["steps"] for r in rows) / steps, 3)
        for k in ("workP95Ms", "workP99Ms", "workMaxMs", "gapP99Ms", "gapMaxMs"):
            summary["maxWindow" + k[0].upper() + k[1:]] = max(r[k] for r in rows)
        for k in ("pausedMs", "allocatedMB"):
            summary[k] = round(sum(r[k] for r in rows), 2)
        summary.update(allocation_summary(rows, steps))
    (folder / "summary.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(summary), flush=True)


def stage(opts, folder, players):
    folder.mkdir()
    admin = Admin()
    kind = socket.SOCK_DGRAM if opts.transport == "udp" else socket.SOCK_STREAM
    port = free_port(kind)
    while port == admin.port:
        port = free_port(kind)
    args = ["--server", "--listen", str(port), "--listen-bind", LOCAL, "--transport", opts.transport,
            "--admin-port", str(admin.port), "--admin-bind", LOCAL, "--plugins-dir", "off",
            "--nav-prebake", opts.nav_prebake, "--player-mode", "clans", "--slowshift", opts.slowshift, "--send-rate", str(opts.send_rate),
            "--join-rate", str(opts.join_rate), "--max-queue", "500"]
    args.extend(["--load", str(opts.save.resolve())] if opts.save else ["--new-game"])
    if opts.towns:
        args.extend(["--spawn-towns", opts.towns])
    if opts.threads:
        args.extend(["--sim-threads", str(opts.threads)])
    print(f"Starting {players} local bots in {folder}", flush=True)
    # Supply server PGO values before launch to avoid a child-process relaunch.
    with process(opts.exe, folder, "server", args, MEITOU_ADMIN_PASSWORD=admin.password, DOTNET_TieredCompilation="1",
                 DOTNET_TieredPGO="1", DOTNET_GCgen0MaxBudget="0x2000000") as server:
        start_clock(server, admin, opts.timeout)
        client = ["--connect", f"{opts.transport}://{LOCAL}:{port}", "--bots", str(players), "--bot-order", str(opts.order)]
        with process(opts.bot_exe, folder, "bots", client) as bots:
            with (folder / "bots.log").open(encoding="utf-8", errors="replace") as stream:
                ready = wait_ready(opts, server, bots, stream, players)
                measure(opts, folder, players, admin, server, bots, stream, ready)


def main():
    opts = arguments()
    opts.output.mkdir(parents=True)
    settings = {k: v for k, v in vars(opts).items() if k not in ("save", "exe", "bot_exe", "output")}
    settings.update(loadedSave=bool(opts.save), separateBotBuild=opts.exe != opts.bot_exe)
    (opts.output / "settings.json").write_text(json.dumps(settings, indent=2) + "\n", encoding="utf-8")
    for i, players in enumerate(opts.players):
        stage(opts, opts.output / f"{i+1:02d}-{players}", players)


if __name__ == "__main__":
    try:
        main()
    except (RuntimeError, OSError, http.client.HTTPException) as error:
        sys.exit(str(error))
