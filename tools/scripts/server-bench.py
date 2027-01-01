#!/usr/bin/env python3
"""Measure an isolated dedicated server and seeded replica bots per stage."""
import argparse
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
import tarfile
import zipfile
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager

import bench_profiles as profiles
import bench_remote
import bench_save
import bench_workload as live
from bench_remote import BASE, LOCAL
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
    parser.add_argument("--save", type=Path, help="Save directory, zip or tar archive with quick.save at its root")
    parser.add_argument("--players", type=int, nargs="+", help="Stage sizes, default 500 in synthetic scenarios")
    parser.add_argument("--seconds", type=int, help="Measured seconds per stage, rounded up to whole log windows")
    parser.add_argument("--warmup", type=int, default=30, help="Seconds after every bot is ready")
    parser.add_argument("--timeout", type=int, default=600, help="Seconds allowed for startup and then for admission")
    parser.add_argument("--order", type=float, default=6, help="Mean decision interval per active bot in seconds")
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
    profiles.add_arguments(parser)
    bench_remote.add_arguments(parser)
    opts = parser.parse_args()
    profiles.configure(opts, parser)
    bench_remote.validate(opts, parser)
    if opts.bot_ssh and opts.bot_exe:
        parser.error("Use --remote-bot-exe for a separate bot machine")
    if opts.save:
        opts.save = opts.save.resolve()
    opts.exe = opts.exe.resolve()
    opts.bot_exe = opts.bot_exe.resolve() if opts.bot_exe else opts.exe
    if not opts.exe.is_file() or not opts.bot_exe.is_file() or (opts.save and not opts.save.exists()):
        parser.error("Provide the executable and, if loading, a local save directory or archive")
    if min(opts.players) < 1 or max(opts.players) > 500 or opts.seconds < 1 or opts.warmup < 0 or opts.timeout < 1 or not 0 <= opts.join_rate <= 50:
        parser.error("Use 1-500 players, positive duration and timeout, warmup nonnegative and join rate 0-50")
    if not math.isfinite(opts.order) or opts.order < 0.5 or opts.send_rate < 1 or (opts.threads is not None and opts.threads < 1):
        parser.error("Order interval must be at least 0.5 seconds, send rate and thread count positive")
    if not 0 <= opts.battle <= 30 or not opts.enemy.strip() or any(c in opts.enemy for c in '"\r\n'):
        parser.error("Battle size must be 0-30 and enemy a single record name or id without double quotes")
    opts.output = opts.output.resolve()
    if opts.save and opts.save.is_dir() and opts.save in opts.output.parents:
        parser.error("Keep the output outside the source save")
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
        if command:
            return live.admin_request(self.port, self.password, "/api/rcon", command)
        return live.admin_request(self.port, self.password, f"/api/load?since={since}")["samples"]

    def sample(self):
        return live.admin_request(self.port, self.password, "/api/live")


@contextmanager
def process(exe, folder, name, args, **extra):
    root = folder / name
    root.mkdir(mode=0o700, exist_ok=True)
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


def bot_status(stream, players, profiled):
    # Publish a report only after the matching activity line has arrived.
    while True:
        offset = stream.tell()
        line = stream.readline()
        if not line.endswith("\n"):
            stream.seek(offset)
            return
        match = BOT.search(line)
        if not match:
            continue
        state = dict(zip(BOT_KEYS, map(int, match.groups())))
        if state["refused"] or state["closed"] or state["total"] != players:
            raise RuntimeError("Bot connection loss or refusal, see bots.log")
        if profiled:
            ready = re.search(r", (\d+) ready", line)
            if not ready:
                raise RuntimeError("Bot build lacks synthetic profile support")
            activity = stream.readline()
            if not activity.endswith("\n"):
                stream.seek(offset)
                return
            if not activity.startswith("botactivity "):
                raise RuntimeError("Missing profile activity report")
            state.update(ready=int(ready[1]), activity=json.loads(activity.split(" ", 1)[1]))
        else:
            state["ready"] = state["ordered"]
        yield state


def wait_ready(opts, server, bots, stream, players, admin, admission):
    launch = time.monotonic()
    ready = None
    while True:
        check(server, bots)
        admission.add(admin.sample())
        for state in bot_status(stream, players, opts.scenario != "legacy"):
            if ready is None:
                print(f"{state['seated']}/{players} seated, {state['ready']} ready", flush=True)
                if state["ready"] == state["seated"] == players:
                    start = time.monotonic()
                    ready = state
            else:
                ready = state
        if ready is not None and time.monotonic() - start >= opts.warmup:
            return ready, round(start - launch, 2)
        if ready is None and time.monotonic() - launch >= opts.timeout:
            raise RuntimeError("Timed out waiting for all seats and role readiness, see bots.log")
        time.sleep(1)


def wait_window(admin, server, bots, since, workload):
    deadline = time.monotonic() + 60
    while time.monotonic() < deadline:
        check(server, bots)
        workload.add(admin.sample())
        rows = admin.request(since=since)
        if rows:
            return rows[0]
        time.sleep(1)
    raise RuntimeError("No complete load window for 60 seconds")


def exercise(opts, admin, plan):
    if not opts.battle:
        return 0
    # Multiple groups of hostiles keep a mass battle from being confined to one client's view.
    warriors = [i for i, role in enumerate(plan["roles"]) if role == "warrior"] if plan else []
    targets = (warriors or [0])[:5] if opts.scenario == "mass-combat" else [0]
    for index in targets:
        reply = admin.request(f'spawn "{opts.enemy}" @bot-{index:04d} --count {opts.battle} --faction hostile')
        if not reply.startswith(f"spawned {opts.battle} x "):
            raise RuntimeError("Hostile spawn failed, check --enemy and bots.log")
    return len(targets)


def activity_delta(before, after):
    """Report only decisions during the measured windows. Seat populations are gauges."""
    result = {}
    for role, counts in after.items():
        first = before[role]
        measured = {}
        for key, value in counts.items():
            if key == "sent":
                measured[key] = {k: v - first[key].get(k, 0) for k, v in value.items()}
            elif key in ("bots", "created", "resumed", "ready"):
                measured[key] = value
            else:
                measured[key] = value - first[key]
        result[role] = measured
    return result


def request_save(admin):
    if not admin.request("save server-bench").startswith("saved (server-bench)"):
        raise RuntimeError("Local save failed, see server.log")


def record_windows(opts, admin, server, bots, stream, players, workload, start, profiled):
    """Continue sampling while the save request waits for disk. Never queue another save behind an outstanding one."""
    since = start
    rows = []
    statuses = []
    saves = []
    next_save = 0 if opts.save_during_run else math.inf
    pending = None
    with ThreadPoolExecutor(max_workers=1) as writer:
        while since - start < opts.seconds:
            if pending and pending.done():
                pending.result()
                pending = None
            if pending is None and since - start >= next_save:
                pending = writer.submit(request_save, admin)
                saves.append(since - start)
                next_save = since - start + (opts.save_every or math.inf)
            row = dict(zip(LOAD, wait_window(admin, server, bots, since, workload)))
            if row["clients"] != players or row["simulationMs"] is None:
                raise RuntimeError("Unexpected client count or paused simulation")
            statuses.extend(bot_status(stream, players, profiled))
            since = row["end"]
            row["tps"] = round(row["effectiveSpeed"] * 1000 / row["budgetMs"], 3)
            rows.append(row)
            print(f"{players} clients, {since-start}s, {row['tps']} TPS, {row['effectiveSpeed']}x, "
                  f"{row['sendsPerSecond']} sends/s", flush=True)
        if pending:
            pending.result()
    return rows, statuses, saves


def measure(opts, folder, players, admin, server, bots, stream, ready, plan, admission, metadata):
    old = admin.request()
    start = wait_window(admin, server, bots, old[-1][0] if old else 0, admission)[0]
    for state in bot_status(stream, players, plan is not None):
        ready = state
    workload = live.Workload()
    workload.add(admin.sample())
    metadata["battleGroups"] = exercise(opts, admin, plan)
    rows, statuses, saves = record_windows(opts, admin, server, bots, stream, players, workload, start, plan is not None)
    if not statuses or any(s["seated"] != players or s["ready"] != players for s in statuses):
        raise RuntimeError("Missing or incomplete bot telemetry")
    if statuses[-1]["frames"] <= ready["frames"]:
        raise RuntimeError("Bots applied no frames during measurement")
    if len(workload.rows) < 2:
        raise RuntimeError("Insufficient unpaused workload samples for rates")
    metadata.update(saveOffsets=saves, workload=workload.summary(), admissionAndWarmup=admission.summary())
    if plan:
        metadata.update(roles=activity_delta(ready["activity"], statuses[-1]["activity"]), pace=plan["pace"],
                        order=opts.order, walkMix=plan.get("walkMix"))
        if opts.remap and sum(role["resumed"] for role in metadata["roles"].values()) != metadata["identities"]["mapped"]:
            raise RuntimeError("The number of returning bots differs from the saved clan mapping")
    if opts.target:
        metadata["comparison"] = live.compare(metadata["workload"]["mean"], opts.target, opts.tolerance)
    with (folder / "workload.jsonl").open("w", encoding="utf-8") as file:
        for period, series in (("admissionAndWarmup", admission), ("measurement", workload)):
            for sample in series.rows:
                print(json.dumps(dict(period=period, **sample)), file=file)
    return report(folder, rows, ready, statuses, metadata)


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


def report(folder, rows, ready, statuses, metadata):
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
    print(json.dumps(summary), flush=True)
    summary.update(metadata)
    write_json(folder / "summary.json", summary)
    if "comparison" in summary:
        match = summary["comparison"]
        print("Workload outside tolerance:", ", ".join(match["deviations"]) or "none", flush=True)
        if match["missing"]:
            print("Unavailable workload metrics:", ", ".join(match["missing"]), flush=True)
        if match["referenceUnavailable"]:
            print("Partial reference, missing", len(match["referenceUnavailable"]), "metrics. See summary.json.", flush=True)
    return summary


def write_json(path, data):
    path.write_text(json.dumps(data, indent=2, allow_nan=False) + "\n", encoding="utf-8")


@contextmanager
def clients(opts, folder, port, players, plan):
    if opts.bot_ssh:
        with bench_remote.remote_bots(opts, folder, port, players, plan) as bots:
            yield bots
        return
    args = ["--connect", f"{opts.transport}://{LOCAL}:{port}", "--bots", str(players), "--bot-order", str(opts.order)]
    env = {}
    if plan:
        path = folder / "profile.json"
        write_json(path, plan)
        env["MEITOU_BOT_PROFILE"] = str(path)
    with process(opts.bot_exe, folder, "bots", args, **env) as bots:
        yield bots


def identity_report(folder, players):
    for line in (folder / "server.log").read_text(encoding="utf-8", errors="replace").splitlines():
        match = re.search(r"benchmap\s+available=(\d+) mapped=(\d+) fresh=(\d+)", line)
        if match:
            available, mapped, fresh = map(int, match.groups())
            if mapped and mapped + fresh == players:
                print(f"Mapped {mapped} of {players} bots to existing members, {fresh} new", flush=True)
                return dict(available=available, mapped=mapped, fresh=fresh)
    raise RuntimeError("The server did not confirm remapping the copied save")


def run_clients(opts, folder, players, admin, server, port, plan, metadata):
    start_clock(server, admin, opts.timeout)
    if opts.remap:
        metadata["identities"] = identity_report(folder, players)
    admission = live.Workload()
    admission.add(admin.sample())
    with clients(opts, folder, port, players, plan) as bots:
        with (folder / "bots.log").open(encoding="utf-8", errors="replace") as stream:
            ready, elapsed = wait_ready(opts, server, bots, stream, players, admin, admission)
            metadata["readySeconds"] = elapsed
            return measure(opts, folder, players, admin, server, bots, stream, ready, plan, admission, metadata)


def stage(opts, folder, players):
    folder.mkdir(mode=0o700)
    admin = Admin()
    kind = socket.SOCK_DGRAM if opts.transport == "udp" else socket.SOCK_STREAM
    port = free_port(kind)
    while port == admin.port:
        port = free_port(kind)
    args = ["--server", "--listen", str(port), "--listen-bind", LOCAL, "--transport", opts.transport,
            "--admin-port", str(admin.port), "--admin-bind", LOCAL, "--plugins-dir", "off",
            "--nav-prebake", opts.nav_prebake, "--player-mode", "clans", "--slowshift", opts.slowshift, "--send-rate", str(opts.send_rate),
            "--join-rate", str(opts.join_rate), "--max-queue", "500"]
    keys = folder / "server" / "bench.keys"
    plan = profiles.profile(opts, players, keys)
    metadata = dict(scenario=opts.scenario, seed=opts.seed, loadedSave=bool(opts.save))
    if opts.save:
        clone = folder / "server" / "input"
        metadata["source"] = bench_save.clone(opts.save, clone, opts.remap)
        args.extend(["--load", str(clone)])
    else:
        args.append("--new-game")
    if opts.towns:
        args.extend(["--spawn-towns", opts.towns])
    if opts.threads:
        args.extend(["--sim-threads", str(opts.threads)])
    print(f"Starting {players} {opts.scenario} bots in {folder}", flush=True)
    env = dict(MEITOU_ADMIN_PASSWORD=admin.password, DOTNET_TieredCompilation="1", DOTNET_TieredPGO="1",
               DOTNET_GCgen0MaxBudget="0x2000000")
    if opts.remap:
        env.update(MEITOU_BENCH_REMAP=str(keys), MEITOU_BENCH_PLAYERS=str(players), MEITOU_BENCH_SEED=str(opts.seed))
    try:
        with process(opts.exe, folder, "server", args, **env) as server:
            return run_clients(opts, folder, players, admin, server, port, plan, metadata)
    finally:
        if opts.remap:
            keys.unlink(missing_ok=True)


def main():
    opts = arguments()
    opts.output.mkdir(mode=0o700, parents=True)
    private = {"save", "exe", "bot_exe", "output", "bot_ssh", "remote_bot_exe", "reference", "calibrate_from"}
    settings = {k: v for k, v in vars(opts).items() if k not in private}
    settings.update(loadedSave=bool(opts.save), remoteBots=bool(opts.bot_ssh), separateBotBuild=opts.exe != opts.bot_exe)
    write_json(opts.output / "settings.json", settings)
    matched = True
    for i, players in enumerate(opts.players):
        summary = stage(opts, opts.output / f"{i+1:02d}-{players}", players)
        if opts.require_match and not summary["comparison"]["withinTolerance"]:
            matched = False
    if not matched:
        sys.exit("Workload outside the reference tolerance. See summary.json.")


if __name__ == "__main__":
    try:
        main()
    except (RuntimeError, ValueError, OSError, http.client.HTTPException, tarfile.TarError, zipfile.BadZipFile) as error:
        sys.exit(str(error))
