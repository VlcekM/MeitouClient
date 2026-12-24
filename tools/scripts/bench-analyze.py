#!/usr/bin/env python3
"""Analyze MeitouClient play-benchmark outputs (frames.csv, result.json, gi-diag.csv).

GPL-3.0-or-later, as MeitouClient. Stdlib only (Python 3.9+).
Runs locally or streams itself over SSH with --ssh <host> (no remote temp files).

Usage:
  bench-analyze.py [--ssh HOST] summary <dir> [--segment NAME] [--all] [--cols a,b]
  bench-analyze.py [--ssh HOST] compare <dir_a> <dir_b> [--segment NAME] [--all] [--cols a,b]
  bench-analyze.py [--ssh HOST] verify-gi <diag_dir> [--plain <dir>] [--segment spin] [--columns]
  bench-analyze.py [--ssh HOST] gi-spikes <dir> [--segment spin] [--period 1.5] [--window 3] [--turns sample|all|0,1] [--top 8]
  bench-analyze.py [--ssh HOST] inspect <dir> --frames 2555,3223-3226 [--window 0] [--source auto|gi|frames] [--vertical] [--cols a,b]
"""
from __future__ import annotations

import argparse
import csv
import json
import math
import os
import shlex
import statistics
import subprocess
import sys
from pathlib import Path
from typing import Callable, Iterable

CORE_METRICS = ["frame_ms", "gpu_total_ms", "cpu_gi", "gpu_gi", "gpu_lamp-shadows"]
PARITY_KEYS = ["schema", "scenario", "tier", "fingerprint", "applied"]

CPU_GI_TOP = [
    "cpu_lamps",
    "cpu_gi_scene",
    "cpu_lamp_tiles",
    "cpu_sun_volume",
    "cpu_probes",
    "cpu_traced_sun",
    "cpu_gi_resolve",
    "cpu_reflections",
]

GPU_GI_TOP = [
    "gpu_gi_scene",
    "gpu_lamp_tiles",
    "gpu_sun_volume",
    "gpu_probes",
    "gpu_traced_sun_trace",
    "gpu_traced_sun_filter",
    "gpu_gi_cache",
    "gpu_gi_resolve",
    "gpu_reflections",
]

SPIKE_COMPARE_COLS = [
    "cpu_gi",
    "cpu_gi_scene",
    "cpu_terrain_install",
    "cpu_foliage_gather",
    "cpu_foliage",
    "cpu_grass",
    "cpu_top",
    "cpu_objects",
    "cpu_far_objects",
    "gpu_gi",
    "gpu_lamp_shadows",
    "gpu_gi_scene",
    "gpu_step_terrain",
    "gpu_terrain_build",
    "gpu_terrain_copy",
    "gpu_step_objects",
    "gpu_step_foliage",
    "gpu_step_far_objects",
    "gpu_step_grass",
    "gpu_grass_map",
    "gpu_grass_refit",
    "gpu_step_characters",
    "gpu_top_build",
    "gpu_lamp_tiles",
    "gpu_sun_volume",
    "gpu_probes",
    "gpu_traced_sun_trace",
    "gpu_traced_sun_filter",
    "gpu_gi_cache",
    "gpu_gi_cache_trace",
    "gpu_gi_resolve",
    "gpu_reflections",
]

DEFAULT_INSPECT_GI_COLS = [
    "frame",
    "segment",
    "t",
    "yaw_deg",
    "commit",
    "origin_shift",
    "cpu_gi",
    "gpu_gi",
    "gpu_gi_scene",
    "gpu_terrain_build",
    "gpu_step_foliage",
    "gpu_step_grass",
    "gpu_top_build",
    "gpu_probes",
    "gpu_gi_cache",
    "gpu_lamp_shadows",
    "cpu_terrain_install",
    "cpu_foliage_gather",
    "cpu_grass",
    "terrain_built_fine",
    "terrain_built_mid",
    "terrain_built_coarse",
    "grass_builds",
    "grass_dropped",
    "foliage_stale",
    "top_mode",
]

DEFAULT_INSPECT_FRAME_COLS = [
    "frame",
    "segment",
    "t",
    "frame_ms",
    "update_ms",
    "busy_ms",
    "gpu_total_ms",
    "cpu_gi",
    "gpu_gi",
    "gpu_lamp-shadows",
    "gc0",
    "gc1",
    "gc2",
    "gc_pause_ms",
    "vram_mb",
    "top_system",
    "top_system_ms",
]


def parse_float(raw: str | None) -> float | None:
    if raw is None or raw == "":
        return None
    try:
        val = float(raw)
    except ValueError:
        return None
    return val if math.isfinite(val) else None


def gv(row: dict[str, str], col: str) -> float:
    val = parse_float(row.get(col))
    return val if val is not None else 0.0


def pct(values: list[float], q: float) -> float:
    """Matches BenchmarkResult percentile: sorted value at round(p/100*(n-1))."""
    if not values:
        return float("nan")
    ordered = sorted(values)
    return ordered[round(q / 100.0 * (len(ordered) - 1))]


def load_csv(path: str) -> tuple[list[str], list[dict[str, str]]]:
    with open(path, newline="") as f:
        reader = csv.DictReader(f)
        return list(reader.fieldnames or []), list(reader)


def load_json_optional(path: str) -> dict | None:
    if not os.path.exists(path):
        return None
    with open(path) as f:
        return json.load(f)


def split_cols(raw: str | None) -> list[str]:
    if not raw:
        return []
    return [c.strip() for c in raw.split(",") if c.strip()]


def parse_frame_spec(spec: str) -> list[int]:
    frames: list[int] = []
    seen: set[int] = set()
    for part in spec.split(","):
        part = part.strip()
        if not part:
            continue
        if "-" in part:
            lo_s, hi_s = part.split("-", 1)
            lo, hi = int(lo_s), int(hi_s)
            if lo > hi:
                lo, hi = hi, lo
            rng = range(lo, hi + 1)
        else:
            idx = int(part)
            rng = range(idx, idx + 1)
        for idx in rng:
            if idx not in seen:
                seen.add(idx)
                frames.append(idx)
    return frames


def select_segments(rows: list[dict[str, str]], segment: str | None, include_all: bool) -> list[str]:
    order: list[str] = []
    seen: set[str] = set()
    for row in rows:
        seg = row.get("segment", "")
        if seg not in seen:
            seen.add(seg)
            order.append(seg)
    if segment is not None:
        return [s for s in order if s == segment]
    if include_all:
        return order
    return [s for s in order if s != "settle"]


def extract_parity(data: dict | None) -> dict[str, object]:
    if data is None:
        return {}
    run = data.get("run") if isinstance(data.get("run"), dict) else {}
    return {k: data.get(k, run.get(k)) for k in PARITY_KEYS}


def format_result_meta(data: dict | None) -> str:
    if data is None:
        return "(no result.json)"
    hw = data.get("hardware") if isinstance(data.get("hardware"), dict) else {}
    game = data.get("game") if isinstance(data.get("game"), dict) else {}
    res = data.get("resolution")
    if isinstance(res, dict):
        res_s = f"{res.get('width')}x{res.get('height')}"
    elif isinstance(res, list) and len(res) == 2:
        res_s = f"{res[0]}x{res[1]}"
    else:
        res_s = str(res) if res is not None else "?"
    parts = [
        f"scenario={data.get('scenario', '?')}",
        f"tier={data.get('tier', '?')}",
        f"renderer={data.get('renderer', '?')}",
        f"res={res_s}",
        f"gpu={hw.get('gpu', '?')}",
        f"driver={hw.get('driver', '?')}",
        f"commit={game.get('commit', '?')}",
    ]
    return " ".join(parts)


def metric_stats(rows: list[dict[str, str]], col: str) -> tuple[int, float, float, float, float, float] | None:
    vals = [v for r in rows if (v := parse_float(r.get(col))) is not None]
    if not vals:
        return None
    return (
        len(vals),
        sum(vals) / len(vals),
        pct(vals, 50),
        pct(vals, 95),
        pct(vals, 99),
        max(vals),
    )


def print_metric_table(rows: list[dict[str, str]], metrics: list[str]) -> None:
    print(f"  {'metric':22s} {'n':>5s} {'mean':>7s} {'p50':>7s} {'p95':>7s} {'p99':>7s} {'max':>7s}")
    for col in metrics:
        st = metric_stats(rows, col)
        if st is None:
            print(f"  {col:22s}     0       -       -       -       -       -")
            continue
        n, mean, p50, p95, p99, mx = st
        print(f"  {col:22s} {n:5d} {mean:7.3f} {p50:7.3f} {p95:7.3f} {p99:7.3f} {mx:7.3f}")


def top_stages(rows: list[dict[str, str]], headers: list[str], prefix: str, limit: int = 8) -> list[tuple[str, float, float, float]]:
    scored: list[tuple[str, float, float, float]] = []
    for col in headers:
        if not col.startswith(prefix):
            continue
        st = metric_stats(rows, col)
        if st is None or st[1] < 0.005:
            continue
        scored.append((col[len(prefix):], st[1], st[3], st[5]))
    scored.sort(key=lambda x: x[1], reverse=True)
    return scored[:limit]


def print_parity_check(data_a: dict | None, hdr_a: list[str], data_b: dict | None, hdr_b: list[str]) -> bool:
    ok = True
    if data_a is not None and data_b is not None:
        pa, pb = extract_parity(data_a), extract_parity(data_b)
        keys_match = set(data_a.keys()) == set(data_b.keys())
        print(f"result.json top keys match: {keys_match}")
        if not keys_match:
            ok = False
        for key in PARITY_KEYS:
            va, vb = pa.get(key), pb.get(key)
            match = va == vb
            if not match:
                ok = False
            print(f"  {key:12s}: a={va!r} b={vb!r} match={match}")
    else:
        print("result.json parity: skipped (missing in one or both dirs)")

    hdr_match = hdr_a == hdr_b
    print(f"frames.csv header match: {hdr_match} (a={len(hdr_a)}, b={len(hdr_b)} cols)")
    if not hdr_match:
        ok = False
    return ok


def print_compare_table(
    rows_a: list[dict[str, str]],
    rows_b: list[dict[str, str]],
    segments: list[str],
    metrics: list[str],
    label_a: str,
    label_b: str,
) -> None:
    def fmt_delta(a: float, b: float) -> str:
        d = b - a
        p = (d / a * 100.0) if a != 0 else float("nan")
        p_s = f"{p:+5.1f}%" if math.isfinite(p) else "   n/a"
        return f"{d:+6.3f} ({p_s})"

    for seg in segments:
        sa = [r for r in rows_a if r.get("segment") == seg]
        sb = [r for r in rows_b if r.get("segment") == seg]
        print(f"\nSegment: {seg} ({label_a} n={len(sa)}, {label_b} n={len(sb)})")
        print(
            f"  {'metric':20s} | {label_a + ' p50/p95/p99/max':>29s} | "
            f"{label_b + ' p50/p95/p99/max':>29s} | {'Δp50 (ms/%)':>15s} | {'Δp99 (ms/%)':>15s}"
        )
        for col in metrics:
            a = metric_stats(sa, col)
            b = metric_stats(sb, col)
            if a is None or b is None:
                print(f"  {col:20s} | {'(missing)':>29s} | {'(missing)':>29s} | {'-':>15s} | {'-':>15s}")
                continue
            a_s = f"{a[2]:6.2f}/{a[3]:6.2f}/{a[4]:6.2f}/{a[5]:6.2f}"
            b_s = f"{b[2]:6.2f}/{b[3]:6.2f}/{b[4]:6.2f}/{b[5]:6.2f}"
            print(
                f"  {col:20s} | {a_s:>29s} | {b_s:>29s} | "
                f"{fmt_delta(a[2], b[2]):>15s} | {fmt_delta(a[4], b[4]):>15s}"
            )


def cmd_summary(args: argparse.Namespace) -> int:
    frames_path = os.path.join(args.dir, "frames.csv")
    headers, rows = load_csv(frames_path)
    meta = load_json_optional(os.path.join(args.dir, "result.json"))
    print(f"Directory: {args.dir}")
    print(f"Metadata:  {format_result_meta(meta)}")
    if meta is not None:
        print(f"Hashes:    fingerprint={meta.get('fingerprint', '?')} applied={meta.get('applied', '?')}")
    print(f"Frames:    {len(rows)} ({len(headers)} cols)")

    metrics = CORE_METRICS + [c for c in split_cols(args.cols) if c not in CORE_METRICS]
    segments = select_segments(rows, args.segment, args.all)
    if not segments:
        print("No matching segments.")
        return 1

    for seg in segments:
        sr = [r for r in rows if r.get("segment") == seg]
        print(f"\n=== Segment: {seg} (n={len(sr)}) ===")
        print_metric_table(sr, metrics)
        for prefix, title in [("cpu_", "Top CPU stages (mean/p95/max ms)"), ("gpu_", "Top GPU stages (mean/p95/max ms)")]:
            top = top_stages(sr, headers, prefix, limit=8)
            if top:
                line = ", ".join(f"{name} {mean:.2f}/{p95:.2f}/{mx:.2f}" for name, mean, p95, mx in top)
                print(f"  {title}: {line}")
    return 0


def cmd_compare(args: argparse.Namespace) -> int:
    hdr_a, rows_a = load_csv(os.path.join(args.dir_a, "frames.csv"))
    hdr_b, rows_b = load_csv(os.path.join(args.dir_b, "frames.csv"))
    data_a = load_json_optional(os.path.join(args.dir_a, "result.json"))
    data_b = load_json_optional(os.path.join(args.dir_b, "result.json"))

    print("=== PARITY ===")
    print_parity_check(data_a, hdr_a, data_b, hdr_b)

    metrics = CORE_METRICS + [c for c in split_cols(args.cols) if c not in CORE_METRICS]
    segments = select_segments(rows_a, args.segment, args.all)
    if not segments:
        print("No matching segments.")
        return 1

    print("\n=== METRICS ===")
    print_compare_table(rows_a, rows_b, segments, metrics, "a", "b")
    return 0


def print_column_population(headers: list[str], rows: list[dict[str, str]]) -> None:
    total = len(rows)
    print("\n=== COLUMN POPULATION ===")
    for col in headers:
        vals = [r[col] for r in rows if r.get(col, "") != ""]
        if not vals:
            print(f"  {col:30s}: EMPTY (0/{total})")
            continue
        parsed = [parse_float(v) for v in vals]
        if all(p is not None for p in parsed):
            nums = [p for p in parsed if p is not None]
            nz = sum(1 for v in nums if v != 0)
            print(
                f"  {col:30s}: {len(nums):4d}/{total} (nz={nz:4d}) "
                f"min={min(nums):.3f} p50={statistics.median(nums):.3f} max={max(nums):.3f}"
            )
        else:
            counts: dict[str, int] = {}
            for v in vals:
                counts[v] = counts.get(v, 0) + 1
            top = sorted(counts.items(), key=lambda x: -x[1])[:5]
            print(f"  {col:30s}: {len(vals):4d}/{total} text {top}")


def cmd_verify_gi(args: argparse.Namespace) -> int:
    diag_dir = args.diag_dir
    plain_dir = args.plain
    failed = False

    print("=== 1. FILE PRESENCE ===")
    diag_files = sorted(os.listdir(diag_dir))
    print(f"diag:  {diag_files}")
    for req in ["frames.csv", "summary.md", "result.json", "gi-diag.csv"]:
        if not os.path.exists(os.path.join(diag_dir, req)):
            print(f"FAIL: missing {req} in diag dir")
            failed = True
    if failed:
        return 1

    pf_hdr: list[str] = []
    pf_rows: list[dict[str, str]] = []
    if plain_dir is not None:
        plain_files = sorted(os.listdir(plain_dir))
        print(f"plain: {plain_files}")
        if os.path.exists(os.path.join(plain_dir, "gi-diag.csv")):
            print("FAIL: plain dir contains gi-diag.csv")
            failed = True
        for req in ["frames.csv", "summary.md", "result.json"]:
            if not os.path.exists(os.path.join(plain_dir, req)):
                print(f"FAIL: missing {req} in plain dir")
                failed = True
        if os.path.exists(os.path.join(plain_dir, "frames.csv")):
            pf_hdr, pf_rows = load_csv(os.path.join(plain_dir, "frames.csv"))

    df_hdr, df_rows = load_csv(os.path.join(diag_dir, "frames.csv"))
    g_hdr, g_rows = load_csv(os.path.join(diag_dir, "gi-diag.csv"))

    if plain_dir is not None:
        print("\n=== 2. RESULT.JSON & FRAMES.CSV PARITY ===")
        rp = load_json_optional(os.path.join(plain_dir, "result.json"))
        rd = load_json_optional(os.path.join(diag_dir, "result.json"))
        if not print_parity_check(rp, pf_hdr, rd, df_hdr):
            failed = True

    print("\n=== 3. GI-DIAG ALIGNMENT & INVARIANTS ===")
    print(f"frames.csv rows: {len(df_rows)}, gi-diag.csv rows: {len(g_rows)}, cols: {len(g_hdr)}")
    if len(df_rows) != len(g_rows):
        print("FAIL: row count mismatch between frames.csv and gi-diag.csv")
        failed = True

    bad_idx = 0
    nan_literals = 0
    missing_f = 0
    missing_g = 0
    mismatches: list[tuple] = []
    for i, (fr, gr) in enumerate(zip(df_rows, g_rows)):
        if fr.get("frame") != gr.get("frame") or fr.get("segment") != gr.get("segment"):
            bad_idx += 1
        for val in gr.values():
            if val and val.lower() in ("nan", "infinity", "-infinity"):
                nan_literals += 1
        fgi, ggi = parse_float(fr.get("gpu_gi")), parse_float(gr.get("gpu_gi"))
        fls, gls = parse_float(fr.get("gpu_lamp-shadows")), parse_float(gr.get("gpu_lamp_shadows"))
        if fgi is None:
            missing_f += 1
        if ggi is None:
            missing_g += 1
        if (fgi is None) != (ggi is None):
            mismatches.append((i, "gi_miss", fgi, ggi))
        elif fgi is not None and ggi is not None and abs(fgi - ggi) > 0.002:
            mismatches.append((i, "gi", fgi, ggi))
        if (fls is None) != (gls is None):
            mismatches.append((i, "ls_miss", fls, gls))
        elif fls is not None and gls is not None and abs(fls - gls) > 0.002:
            mismatches.append((i, "ls", fls, gls))

    miss_scene = [
        gr.get("frame")
        for gr in g_rows
        if gr.get("segment") in ("idle", "spin") and parse_float(gr.get("gpu_gi")) is not None and parse_float(gr.get("gpu_gi_scene")) is None
    ]
    print(f"frame/segment mismatches: {bad_idx}")
    print(f"NaN/Inf literals: {nan_literals}")
    print(f"missing gpu_gi: frames.csv={missing_f}, gi-diag.csv={missing_g}")
    print(f"gpu_gi/gpu_lamp_shadows mismatches (>0.002 ms): {len(mismatches)} {mismatches[:10]}")
    print(f"idle/spin frames with gpu_gi missing gpu_gi_scene: {len(miss_scene)} {miss_scene[:10]}")
    if bad_idx > 0 or nan_literals > 0 or mismatches:
        failed = True

    print(f"\n=== 4. ACCOUNTING ({args.segment}) ===")
    cpu_res: list[tuple[float, str, float, float]] = []
    gpu_res: list[tuple[float, str, float, float]] = []
    for row in g_rows:
        if row.get("segment") != args.segment:
            continue
        if parse_float(row.get("cpu_gi")) is not None:
            tot = gv(row, "cpu_gi")
            sub = sum(gv(row, c) for c in CPU_GI_TOP)
            cpu_res.append((tot - sub, row.get("frame", "?"), tot, sub))
        if parse_float(row.get("gpu_gi")) is not None and parse_float(row.get("gpu_gi_scene")) is not None:
            tot = gv(row, "gpu_gi")
            sub = sum(gv(row, c) for c in GPU_GI_TOP)
            gpu_res.append((tot - sub, row.get("frame", "?"), tot, sub))

    if cpu_res:
        cpu_res.sort(key=lambda x: abs(x[0]), reverse=True)
        diffs = [x[0] for x in cpu_res]
        print(f"CPU residual (cpu_gi - top): n={len(cpu_res)} p50={statistics.median(diffs):.3f} min={min(diffs):.3f} max={max(diffs):.3f}")
        print("  worst 5:", [(f"f={x[1]}", f"gi={x[2]:.3f}", f"sum={x[3]:.3f}", f"diff={x[0]:.3f}") for x in cpu_res[:5]])
    else:
        print("CPU residual: no rows")

    if gpu_res:
        gpu_res.sort(key=lambda x: abs(x[0]), reverse=True)
        diffs = [x[0] for x in gpu_res]
        print(f"GPU residual (gpu_gi - top): n={len(gpu_res)} p50={statistics.median(diffs):.3f} min={min(diffs):.3f} max={max(diffs):.3f}")
        print("  worst 5:", [(f"f={x[1]}", f"gi={x[2]:.3f}", f"sum={x[3]:.3f}", f"diff={x[0]:.3f}") for x in gpu_res[:5]])
        if max(abs(d) for d in diffs) > args.max_gpu_residual:
            print(f"WARN: max |GPU residual| exceeds threshold {args.max_gpu_residual:.3f} ms (DrawTracedSun accounts for ~0.1-0.3 ms)")
    else:
        print("GPU residual: no rows")

    if plain_dir is not None and pf_rows:
        print("\n=== 5. OVERHEAD (plain vs diag) ===")
        segs = select_segments(pf_rows, None, include_all=False)
        print_compare_table(pf_rows, df_rows, segs, CORE_METRICS, "plain", "diag")

    if args.columns:
        print_column_population(g_hdr, g_rows)

    print(f"\nVERIFY RESULT: {'FAIL' if failed else 'PASS'}")
    return 1 if failed else 0


def select_peak_windows(
    peak_entries: list[tuple[int, dict[str, str]]],
    mode: str,
) -> list[tuple[int, dict[str, str]]]:
    if mode == "all":
        return peak_entries
    if mode == "sample":
        chosen: list[tuple[int, dict[str, str]]] = []
        seen: set[str] = set()

        def add(entry: tuple[int, dict[str, str]]) -> None:
            fn = entry[1].get("frame", "")
            if fn not in seen:
                seen.add(fn)
                chosen.append(entry)

        for entry in peak_entries[:3]:
            add(entry)
        if peak_entries:
            add(max(peak_entries, key=lambda x: gv(x[1], "gpu_gi")))
        off = [e for e in peak_entries if not (205.0 <= gv(e[1], "yaw_deg") <= 220.0)]
        for entry in off[:2]:
            add(entry)
        return chosen

    wanted = {int(x.strip()) for x in mode.split(",") if x.strip()}
    return [e for e in peak_entries if e[0] in wanted]


def print_window(rows: list[dict[str, str]], base_idx: int, radius: int, title: str) -> None:
    r0 = rows[base_idx]
    print(f"\n--- {title}: f={r0['frame']} gpu_gi={gv(r0, 'gpu_gi'):.2f} yaw={gv(r0, 'yaw_deg'):.2f} t={r0.get('t', '')} ---")
    print(
        "  off frame   yaw   c o  cpu_gi gpu_gi  g_scn g_tbld g_fol g_far g_grs g_chr g_top g_prb g_sun g_cch g_ls  "
        "| c_tins c_fgat c_grs c_top | tb_f/m/c gb   gtri fs       tm"
    )
    for off in range(-radius, radius + 1):
        idx = base_idx + off
        if idx < 0 or idx >= len(rows):
            continue
        r = rows[idx]
        tb = f"{r.get('terrain_built_fine') or '-'}/{r.get('terrain_built_mid') or '-'}/{r.get('terrain_built_coarse') or '-'}"
        tsun = gv(r, "gpu_traced_sun_trace") + gv(r, "gpu_traced_sun_filter")
        print(
            f"  {off:+3d} {r['frame']:>5s} {gv(r, 'yaw_deg'):6.2f} {r.get('commit') or '0'} {r.get('origin_shift') or '0'} "
            f"{gv(r, 'cpu_gi'):6.2f} {gv(r, 'gpu_gi'):6.2f}  {gv(r, 'gpu_gi_scene'):5.2f}  {gv(r, 'gpu_terrain_build'):5.2f} "
            f"{gv(r, 'gpu_step_foliage'):5.2f} {gv(r, 'gpu_step_far_objects'):5.2f} {gv(r, 'gpu_step_grass'):5.2f} "
            f"{gv(r, 'gpu_step_characters'):5.2f} {gv(r, 'gpu_top_build'):5.2f} {gv(r, 'gpu_probes'):5.2f} "
            f"{tsun:5.2f} {gv(r, 'gpu_gi_cache'):5.2f} {gv(r, 'gpu_lamp_shadows'):4.2f} | "
            f"{gv(r, 'cpu_terrain_install'):6.2f} {gv(r, 'cpu_foliage_gather'):6.2f} {gv(r, 'cpu_grass'):5.2f} {gv(r, 'cpu_top'):5.2f} | "
            f"{tb:8s} {r.get('grass_builds') or '-':>2s} {r.get('grass_build_triangles') or '-':>6s} "
            f"{r.get('foliage_stale') or '-':8s} {r.get('top_mode') or '-'}"
        )


def cmd_gi_spikes(args: argparse.Namespace) -> int:
    _, rows = load_csv(os.path.join(args.dir, "gi-diag.csv"))
    seg_rows = [r for r in rows if r.get("segment") == args.segment]
    if not seg_rows:
        print(f"No rows for segment {args.segment!r}.")
        return 1

    idx_by_frame = {r["frame"]: i for i, r in enumerate(rows)}
    seg_gpu = [r for r in seg_rows if parse_float(r.get("gpu_gi")) is not None]
    print(f"Segment: {args.segment} ({len(seg_rows)} rows, {len(seg_gpu)} with gpu_gi)")
    print(f"First: f={seg_rows[0]['frame']} t={seg_rows[0].get('t', '')} yaw={gv(seg_rows[0], 'yaw_deg'):.2f}")
    print(f"Last:  f={seg_rows[-1]['frame']} t={seg_rows[-1].get('t', '')} yaw={gv(seg_rows[-1], 'yaw_deg'):.2f}")

    peak_entries: list[tuple[int, dict[str, str]]] = []
    if args.period > 0:
        t0 = gv(seg_rows[0], "t")
        turns: dict[int, list[dict[str, str]]] = {}
        for r in seg_rows:
            turn = int((gv(r, "t") - t0) // args.period)
            turns.setdefault(turn, []).append(r)

        print(f"\n=== PER-TURN PEAKS (period={args.period}s, buckets={len(turns)}) ===")
        for turn in sorted(turns):
            tr = turns[turn]
            with_gpu = [r for r in tr if parse_float(r.get("gpu_gi")) is not None]
            if not with_gpu:
                continue
            gp = max(with_gpu, key=lambda r: gv(r, "gpu_gi"))
            cp = max(tr, key=lambda r: gv(r, "cpu_gi"))
            peak_entries.append((turn, gp))
            tb = f"{gp.get('terrain_built_fine') or '0'}/{gp.get('terrain_built_mid') or '0'}/{gp.get('terrain_built_coarse') or '0'}"
            ti = f"{gp.get('terrain_install_fine') or '-'}/{gp.get('terrain_install_mid') or '-'}/{gp.get('terrain_install_coarse') or '-'}"
            tsun = gv(gp, "gpu_traced_sun_trace") + gv(gp, "gpu_traced_sun_filter")
            print(
                f"T{turn:02d} n={len(tr):2d} | GPU f={gp['frame']:>4s} y={gv(gp, 'yaw_deg'):6.2f} gi={gv(gp, 'gpu_gi'):5.2f} "
                f"[scn={gv(gp, 'gpu_gi_scene'):5.2f} tbld={gv(gp, 'gpu_terrain_build'):5.2f} grs={gv(gp, 'gpu_step_grass'):4.2f} "
                f"fol={gv(gp, 'gpu_step_foliage'):4.2f} top={gv(gp, 'gpu_top_build'):4.2f} prb={gv(gp, 'gpu_probes'):4.2f} "
                f"sun={tsun:4.2f} cch={gv(gp, 'gpu_gi_cache'):4.2f} ls={gv(gp, 'gpu_lamp_shadows'):4.2f}] "
                f"tb={tb:7s} ti={ti} c={gp.get('commit') or '0'} o={gp.get('origin_shift') or '0'} "
                f"gb={gp.get('grass_builds') or '0':>2s} fs={gp.get('foliage_stale') or '-'} | "
                f"CPU f={cp['frame']:>4s} y={gv(cp, 'yaw_deg'):6.2f} gi={gv(cp, 'cpu_gi'):5.2f} "
                f"[ti={gv(cp, 'cpu_terrain_install'):4.2f} fg={gv(cp, 'cpu_foliage_gather'):5.2f} grs={gv(cp, 'cpu_grass'):5.2f}]"
            )
    else:
        top_peaks = sorted(seg_gpu, key=lambda r: gv(r, "gpu_gi"), reverse=True)[: args.top]
        peak_entries = list(enumerate(top_peaks))
        print(f"\n=== TOP {len(peak_entries)} GPU GI PEAKS (non-periodic mode) ===")
        for idx, gp in peak_entries:
            tb = f"{gp.get('terrain_built_fine') or '0'}/{gp.get('terrain_built_mid') or '0'}/{gp.get('terrain_built_coarse') or '0'}"
            print(
                f"#{idx:02d} f={gp['frame']:>4s} t={gp.get('t', '')} y={gv(gp, 'yaw_deg'):6.2f} "
                f"gpu_gi={gv(gp, 'gpu_gi'):5.2f} cpu_gi={gv(gp, 'cpu_gi'):5.2f} "
                f"tbld={gv(gp, 'gpu_terrain_build'):5.2f} grs={gv(gp, 'gpu_step_grass'):4.2f} "
                f"cch={gv(gp, 'gpu_gi_cache'):4.2f} tb={tb} fs={gp.get('foliage_stale') or '-'}"
            )

    selected = select_peak_windows(peak_entries, args.turns)
    print(f"\n=== ±{args.window} FRAMES AROUND SELECTED PEAKS ({len(selected)}) ===")
    for tag, gp in selected:
        label = f"Turn {tag:02d}" if args.period > 0 else f"Peak #{tag:02d}"
        print_window(rows, idx_by_frame[gp["frame"]], args.window, label)

    peak_frames = {gp["frame"] for _, gp in peak_entries}
    adj_frames: set[str] = set()
    for _, gp in peak_entries:
        base = idx_by_frame[gp["frame"]]
        for off in range(-args.window, args.window + 1):
            if off == 0:
                continue
            idx = base + off
            if 0 <= idx < len(rows) and rows[idx].get("segment") == args.segment:
                fn = rows[idx]["frame"]
                if fn not in peak_frames:
                    adj_frames.add(fn)
    other_frames = {r["frame"] for r in seg_rows} - peak_frames - adj_frames

    def bucket_stats(fset: set[str], col: str) -> tuple[float, float, float]:
        vals = [gv(rows[idx_by_frame[fn]], col) for fn in fset if parse_float(rows[idx_by_frame[fn]].get("gpu_gi")) is not None]
        if not vals:
            return (0.0, 0.0, 0.0)
        return (pct(vals, 50), pct(vals, 95), max(vals))

    print(f"\n=== PEAK VS ADJACENT (±1..{args.window}) VS OTHER ===")
    print(f"Counts: peak={len(peak_frames)}, adj={len(adj_frames)}, other={len(other_frames)}")
    print(f"{'column':24s} | {'peak p50/max':>15s} | {'adj p50/max':>15s} | {'other p50/p95/max':>22s}")
    for col in SPIKE_COMPARE_COLS:
        pp, _, pm = bucket_stats(peak_frames, col)
        ap, _, am = bucket_stats(adj_frames, col)
        op, op95, om = bucket_stats(other_frames, col)
        print(f"{col:24s} | {pp:7.3f}/{pm:7.3f} | {ap:7.3f}/{am:7.3f} | {op:6.3f}/{op95:6.3f}/{om:7.3f}")

    print(f"\n=== EVENT RECURRENCE ({args.segment}) ===")
    events: list[tuple[str, Callable[[dict[str, str]], bool]]] = [
        ("commit==1", lambda r: r.get("commit") == "1"),
        ("origin_shift==1", lambda r: r.get("origin_shift") == "1"),
        ("terrain_built_fine>0", lambda r: gv(r, "terrain_built_fine") > 0),
        ("terrain_built_mid>0", lambda r: gv(r, "terrain_built_mid") > 0),
        ("terrain_built_coarse>0", lambda r: gv(r, "terrain_built_coarse") > 0),
        (
            "any_terrain_build",
            lambda r: gv(r, "terrain_built_fine") + gv(r, "terrain_built_mid") + gv(r, "terrain_built_coarse") > 0,
        ),
        (
            "terrain_install_wait",
            lambda r: "wait"
            in (r.get("terrain_install_fine", "") + r.get("terrain_install_mid", "") + r.get("terrain_install_coarse", "")),
        ),
        ("foliage_stale!=''", lambda r: r.get("foliage_stale", "") != ""),
        ("grass_builds>0", lambda r: gv(r, "grass_builds") > 0),
        ("grass_gather!=''", lambda r: r.get("grass_gather", "") != ""),
        ("grass_map=='full'", lambda r: r.get("grass_map") == "full"),
        ("grass_map=='incremental'", lambda r: r.get("grass_map") == "incremental"),
        ("top_mode=='rebuild'", lambda r: r.get("top_mode") == "rebuild"),
        ("gpu_gi_cache>5ms", lambda r: gv(r, "gpu_gi_cache") > 5.0),
        ("gpu_gi_cache>8ms", lambda r: gv(r, "gpu_gi_cache") > 8.0),
        ("gpu_terrain_build>5ms", lambda r: gv(r, "gpu_terrain_build") > 5.0),
        ("gpu_terrain_build>10ms", lambda r: gv(r, "gpu_terrain_build") > 10.0),
    ]
    non_peak_total = max(len(seg_gpu) - len(peak_frames), 0)
    for name, pred in events:
        at_peak = sum(1 for r in seg_gpu if r["frame"] in peak_frames and pred(r))
        not_peak = sum(1 for r in seg_gpu if r["frame"] not in peak_frames and pred(r))
        vals = [gv(r, "gpu_gi") for r in seg_gpu if pred(r)]
        med = statistics.median(vals) if vals else 0.0
        mx = max(vals) if vals else 0.0
        print(f"  {name:26s}: peak={at_peak:2d}/{len(peak_frames):2d}  non-peak={not_peak:4d}/{non_peak_total:<4d}  gpu_gi p50={med:5.2f} max={mx:5.2f}")

    mc = [r for r in seg_rows if gv(r, "terrain_built_mid") > 0 or gv(r, "terrain_built_coarse") > 0]
    print(f"\n=== TERRAIN MID/COARSER SHAPES (n={len(mc)}) ===")
    by_shape: dict[tuple[str, str, str], list[dict[str, str]]] = {}
    for r in mc:
        key = (r.get("terrain_built_fine") or "-", r.get("terrain_built_mid") or "-", r.get("terrain_built_coarse") or "-")
        by_shape.setdefault(key, []).append(r)
    for key, grp in sorted(by_shape.items(), key=lambda x: -len(x[1])):
        yaws = [gv(r, "yaw_deg") for r in grp]
        tbld = [gv(r, "gpu_terrain_build") for r in grp]
        ggi = [gv(r, "gpu_gi") for r in grp]
        print(
            f"  tb={key[0]}/{key[1]}/{key[2]:<2s}: n={len(grp):3d}  "
            f"gpu_tbld p50={statistics.median(tbld):5.2f} max={max(tbld):5.2f}  "
            f"gpu_gi p50={statistics.median(ggi):5.2f} max={max(ggi):5.2f}  "
            f"yaw=[{min(yaws):5.1f}, {max(yaws):5.1f}]"
        )

    print("\n=== GRASS PATH / BUILD / DROP BUCKETS ===")
    grass_buckets: list[tuple[str, Callable[[dict[str, str]], bool]]] = [
        ("grass_fast==1", lambda r: r.get("grass_fast") == "1"),
        ("grass_fast==0 & gb==0", lambda r: r.get("grass_fast") == "0" and gv(r, "grass_builds") == 0),
        ("grass_fast==0 & 1<=gb<=23", lambda r: r.get("grass_fast") == "0" and 1 <= gv(r, "grass_builds") <= 23),
        ("grass_fast==0 & gb==24", lambda r: r.get("grass_fast") == "0" and gv(r, "grass_builds") == 24),
        ("grass_dropped>0", lambda r: gv(r, "grass_dropped") > 0),
    ]
    for label, pred in grass_buckets:
        grp = [r for r in seg_gpu if pred(r)]
        if not grp:
            continue
        cg = [gv(r, "cpu_grass") for r in grp]
        gg = [gv(r, "gpu_step_grass") for r in grp]
        gm = [gv(r, "gpu_grass_map") for r in grp]
        print(
            f"  {label:28s}: n={len(grp):4d}  cpu_grass p50={statistics.median(cg):5.2f} max={max(cg):5.2f}  "
            f"gpu_step_grass p50={statistics.median(gg):5.2f} max={max(gg):5.2f}  gpu_grass_map p50={statistics.median(gm):4.2f}"
        )

    print(f"\n=== TOP {args.top} FRAMES ===")
    for col in ["gpu_gi", "cpu_gi", "gpu_terrain_build", "gpu_gi_cache", "cpu_grass", "cpu_foliage_gather"]:
        top = sorted(seg_gpu, key=lambda r: gv(r, col), reverse=True)[: args.top]
        print(f"\nTop {args.top} by {col}:")
        for r in top:
            tb = f"{r.get('terrain_built_fine') or '-'}/{r.get('terrain_built_mid') or '-'}/{r.get('terrain_built_coarse') or '-'}"
            metric = "" if col in ("gpu_gi", "cpu_gi") else f"{col}={gv(r, col):6.2f} "
            print(
                f"  f={r['frame']:>4s} y={gv(r, 'yaw_deg'):6.2f} {metric}"
                f"gpu_gi={gv(r, 'gpu_gi'):6.2f} cpu_gi={gv(r, 'cpu_gi'):6.2f} tb={tb:7s} "
                f"gb={r.get('grass_builds') or '-':>2s} gdrop={r.get('grass_dropped') or '-':>3s} "
                f"g_map={r.get('grass_map') or '-':11s} f_st={r.get('foliage_stale') or '-':8s} "
                f"top={r.get('top_mode') or '-'}:{r.get('top_reason') or '-'}"
            )
    return 0


def cmd_inspect(args: argparse.Namespace) -> int:
    gi_path = os.path.join(args.dir, "gi-diag.csv")
    frames_path = os.path.join(args.dir, "frames.csv")
    if args.source == "gi" or (args.source == "auto" and os.path.exists(gi_path)):
        headers, rows = load_csv(gi_path)
        default_cols = DEFAULT_INSPECT_GI_COLS
        src_name = "gi-diag.csv"
    else:
        headers, rows = load_csv(frames_path)
        default_cols = DEFAULT_INSPECT_FRAME_COLS
        src_name = "frames.csv"

    wanted = parse_frame_spec(args.frames)
    if not wanted:
        print("No valid frame indices in --frames.")
        return 1

    expanded: set[int] = set()
    for fn in wanted:
        for idx in range(fn - args.window, fn + args.window + 1):
            expanded.add(idx)

    selected = [r for r in rows if (v := parse_float(r.get("frame"))) is not None and int(v) in expanded]
    if not selected:
        print(f"No matching frames in {src_name}.")
        return 1

    print(f"Source: {src_name} ({len(selected)} rows)")
    custom_cols = split_cols(args.cols)
    if args.vertical:
        cols = [c for c in (custom_cols or headers) if c in headers]
        for r in selected:
            print(f"\n--- frame {r.get('frame')} ({r.get('segment')}) ---")
            for col in cols:
                val = r.get(col, "")
                if val != "":
                    print(f"  {col:28s}: {val}")
        return 0

    cols = [c for c in (custom_cols or default_cols) if c in headers]
    widths = {c: max(len(c), max(len(r.get(c, "")) for r in selected)) for c in cols}
    print("  ".join(f"{c:<{widths[c]}}" for c in cols))
    print("  ".join("-" * widths[c] for c in cols))
    for r in selected:
        print("  ".join(f"{r.get(c, ''):<{widths[c]}}" for c in cols))
    return 0


def extract_ssh(argv: list[str]) -> tuple[str | None, list[str]]:
    """Strip --ssh HOST or --ssh=HOST from anywhere in argv without modifying other flags."""
    host: str | None = None
    rest: list[str] = []
    i = 0
    while i < len(argv):
        tok = argv[i]
        if tok == "--ssh":
            if i + 1 >= len(argv):
                raise SystemExit("error: --ssh requires a host argument")
            host = argv[i + 1]
            i += 2
            continue
        if tok.startswith("--ssh="):
            host = tok.split("=", 1)[1]
            i += 1
            continue
        rest.append(tok)
        i += 1
    return host, rest


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="Analyze MeitouClient play-benchmark outputs.")
    parser.add_argument("--ssh", metavar="HOST", help="Run this script on HOST over SSH using stdin (no remote temp files).")
    sub = parser.add_subparsers(dest="command", required=True)

    p_sum = sub.add_parser("summary", help="Summarize frames.csv and result.json.")
    p_sum.add_argument("dir", help="Benchmark output directory.")
    p_sum.add_argument("--segment", help="Filter to one segment.")
    p_sum.add_argument("--all", action="store_true", help="Include settle segment.")
    p_sum.add_argument("--cols", help="Comma-separated extra columns.")
    p_sum.set_defaults(func=cmd_summary)

    p_cmp = sub.add_parser("compare", help="Compare two benchmark output directories.")
    p_cmp.add_argument("dir_a", help="Baseline output directory.")
    p_cmp.add_argument("dir_b", help="Candidate output directory.")
    p_cmp.add_argument("--segment", help="Filter to one segment.")
    p_cmp.add_argument("--all", action="store_true", help="Include settle segment.")
    p_cmp.add_argument("--cols", help="Comma-separated extra columns.")
    p_cmp.set_defaults(func=cmd_compare)

    p_ver = sub.add_parser("verify-gi", help="Verify gi-diag.csv integrity, accounting, and overhead.")
    p_ver.add_argument("diag_dir", help="Instrumented output directory.")
    p_ver.add_argument("--plain", help="Plain (uninstrumented) output directory to verify parity/overhead.")
    p_ver.add_argument("--segment", default="spin", help="Segment for CPU/GPU accounting check (default: spin).")
    p_ver.add_argument("--columns", action="store_true", help="Print population stats for every gi-diag.csv column.")
    p_ver.add_argument("--max-gpu-residual", type=float, default=1.0, help="Warn if |gpu_gi - sum_top| exceeds this ms (default: 1.0).")
    p_ver.set_defaults(func=cmd_verify_gi)

    p_spk = sub.add_parser("gi-spikes", help="Analyze per-turn GI peaks, surrounding frames, and event recurrence.")
    p_spk.add_argument("dir", help="Instrumented output directory.")
    p_spk.add_argument("--segment", default="spin", help="Segment to analyze (default: spin).")
    p_spk.add_argument("--period", type=float, default=1.5, help="Turn period in seconds (0 disables turn bucketing; default: 1.5).")
    p_spk.add_argument("--window", type=int, default=3, help="Frames before/after each peak to display (default: 3).")
    p_spk.add_argument("--turns", default="sample", help="Which peak windows to print: sample, all, or comma-separated indices.")
    p_spk.add_argument("--top", type=int, default=8, help="Number of top frames per metric (default: 8).")
    p_spk.set_defaults(func=cmd_gi_spikes)

    p_ins = sub.add_parser("inspect", help="Inspect specific frame numbers or ranges.")
    p_ins.add_argument("dir", help="Benchmark output directory.")
    p_ins.add_argument("--frames", required=True, help="Frame list/ranges, e.g. 2555,3223-3226.")
    p_ins.add_argument("--window", type=int, default=0, help="Extra frames before/after each requested frame (default: 0).")
    p_ins.add_argument("--source", choices=["auto", "gi", "frames"], default="auto", help="CSV file to read (default: auto).")
    p_ins.add_argument("--vertical", action="store_true", help="Print all non-empty fields vertically per frame.")
    p_ins.add_argument("--cols", help="Comma-separated columns to print.")
    p_ins.set_defaults(func=cmd_inspect)

    return parser


def main() -> int:
    host, forwarded = extract_ssh(sys.argv[1:])
    if host is not None:
        remote_cmd = "python3 - " + " ".join(shlex.quote(a) for a in forwarded)
        res = subprocess.run(["ssh", host, remote_cmd], input=Path(__file__).read_bytes())
        return res.returncode

    parser = build_parser()
    args = parser.parse_args(forwarded)
    return int(args.func(args))


if __name__ == "__main__":
    raise SystemExit(main())
