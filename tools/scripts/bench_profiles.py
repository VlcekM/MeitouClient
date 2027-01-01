"""Reproducible benchmark scenarios and optional calibration from measured aggregate inputs."""
from collections import Counter
import json
import math
from pathlib import Path
import random

import bench_workload as live

DURATIONS = {"legacy": 120, "quick": 120, "realistic": 900, "mass-combat": 300, "join-storm": 300,
             "autosave": 600, "endurance": 7200}
WEIGHTS = {"manager": 30, "explorer": 20, "warrior": 15, "trader": 10, "squad": 10, "casual": 10, "afk": 5}
# Command families provide a pacing signal, not a way to infer the occupation of a particular player.
FAMILIES = {"manager": ("production", "construction"), "trader": ("trade",), "warrior": ("combat",),
            "explorer": ("move",), "squad": ("selection",), "casual": ("interestChanges",)}


def add_arguments(parser):
    parser.add_argument("--scenario", choices=DURATIONS, default="legacy")
    parser.add_argument("--seed", type=int, default=42)
    parser.add_argument("--mix", help="Comma-separated weights, e.g. manager=3,warrior=1,afk=1. Omitted roles get zero")
    parser.add_argument("--connect-gap-ms", type=int, help="Spacing between connection attempts (default 20, join-storm 0)")
    parser.add_argument("--remap", action="store_true", help="Give bots temporary identities for saved clan members")
    parser.add_argument("--reference", type=Path, help="Compare against a bench_workload.py capture or previous summary.json")
    parser.add_argument("--calibrate-from", type=Path, help="Adjust decision rates from a previous synthetic run versus --reference")
    parser.add_argument("--tolerance", type=float, default=0.20, help="Flag workload differences above this fraction")
    parser.add_argument("--require-match", action="store_true", help="Fail after reporting if the measured workload misses the reference")
    parser.add_argument("--save-every", type=int, help="Request a local save every N seconds, starting at measurement")


def configure(opts, parser):
    if opts.seconds is None:
        opts.seconds = DURATIONS[opts.scenario]
    if opts.players is None:
        opts.players = [300, 400, 450] if opts.scenario == "legacy" else [500]
    if not -(2**31) <= opts.seed < 2**31 or not math.isfinite(opts.tolerance) or opts.tolerance < 0:
        parser.error("Use a signed 32-bit seed and a finite nonnegative tolerance")
    if opts.connect_gap_ms is not None and not 0 <= opts.connect_gap_ms <= 60000:
        parser.error("Invalid connect gap")
    if opts.scenario == "legacy" and (opts.mix or opts.connect_gap_ms is not None or opts.remap or opts.calibrate_from):
        parser.error("Use --scenario quick or another synthetic scenario for profiled bots")
    if opts.remap and not opts.save:
        parser.error("--remap needs a private save copy or archive")
    if (opts.require_match or opts.calibrate_from) and not opts.reference:
        parser.error("--require-match and --calibrate-from need --reference")
    if opts.connect_gap_ms is None:
        opts.connect_gap_ms = 0 if opts.scenario == "join-storm" else 20
    if opts.scenario == "mass-combat" and not opts.battle:
        opts.battle = 20
    if opts.scenario == "autosave" and opts.save_every is None:
        opts.save_every = 60
    if opts.save_every is not None and opts.save_every < 10:
        parser.error("--save-every must be at least one 10-second measurement window")
    if opts.save_every:
        opts.save_during_run = True
    if opts.scenario == "realistic" and not opts.remap:
        parser.error("The realistic scenario requires --save and --remap for existing clan activity")
    opts.weights = weights(opts.mix, opts.scenario)
    opts.target = live.read_summary(opts.reference) if opts.reference else {}
    opts.pace = calibrate(opts) if opts.calibrate_from else {}


def weights(mix, scenario):
    if not mix:
        return {"warrior": 75, "squad": 15, "casual": 10} if scenario == "mass-combat" else WEIGHTS
    result = {}
    for pair in mix.split(","):
        role, _, weight = pair.partition("=")
        if role not in WEIGHTS or role in result or not weight.isdecimal():
            raise ValueError("Invalid or duplicate role or weight in --mix")
        result[role] = int(weight)
    if not 0 < sum(result.values()) <= 1000000:
        raise ValueError("Combined mix weight must be in [1,1000000]")
    return result


def calibrate(opts):
    """Bound each correction to avoid chasing noise or manufacturing a missing activity."""
    previous = json.loads(opts.calibrate_from.read_text(encoding="utf-8-sig"))
    before = live.read_summary(opts.calibrate_from)
    target = opts.target
    if not before.get("seated") or not target.get("seated") or not previous.get("roles"):
        raise ValueError("Calibration requires a synthetic summary and a reference with seated counts")
    if previous.get("order") != opts.order:
        raise ValueError("Keep --order the same as the previous synthetic run for calibration")
    pace = {}
    for role, names in FAMILIES.items():
        keys = [name + "PerSecond" for name in names]
        if not all(key in before and key in target for key in keys):
            raise ValueError("Calibration requires the extended counters in both captures")
        old = sum(before[key] for key in keys) / before["seated"]
        goal = sum(target[key] for key in keys) / target["seated"]
        ratio = min(2, max(0.5, goal / old)) if old > 0 else 1
        factor = previous.get("pace", {}).get(role, 1)
        pace[role] = round(min(4, max(0.25, factor * ratio)), 4)
    return pace


def profile(opts, players, keys):
    if opts.scenario == "legacy":
        return None
    # Largest remainders preserve exact proportions for multiples of 100, including the 500-player mix.
    total = sum(opts.weights.values())
    counts = Counter({role: players * weight // total for role, weight in opts.weights.items()})
    order = sorted(counts, key=lambda r: -(players * opts.weights[r] % total))
    counts.update(order[:players - sum(counts.values())])
    roles = list(counts.elements())
    random.Random(opts.seed).shuffle(roles)
    result = dict(seed=opts.seed, roles=roles, connectGapMs=opts.connect_gap_ms, pace=opts.pace)
    if opts.remap:
        result["keys"] = str(keys)
    movement = [opts.target.get("move" + b + "PerSecond", 0) for b in ("Short", "Medium", "Long")]
    if sum(movement):
        result["walkMix"] = movement
    return result
