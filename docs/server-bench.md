# Local 1x server benchmark

**Observed** in [server-bench.py](../tools/scripts/server-bench.py) and [BotSwarm](../src/Meitou.Simulation/Replication/Bots/BotSwarm.cs).
Use Python 3.9+, a Release executable, `KENSHI_PATH` and a new private output directory outside the checkout for each run.

```powershell
python tools/scripts/server-bench.py --exe $server --output $quick --scenario quick --players 20 --towns Heft,Shark
python tools/scripts/server-bench.py --exe $server --output $run --scenario realistic --save $archive --remap --reference $reference --threads 14 --slowshift always
```

Each stage starts a separate server and swarm with local game data and mods, private data directories, loopback listeners, 1x forced,
automatic slowshift and a 15 sends/s target. `--slowshift always` fixes the clock at 15 Hz. Record builds, save, mods, CPU, `--threads`
and `--nav-prebake` (default `towns`, `none` loads on demand). Use `--bot-exe` to hold bots fixed across wire-compatible builds.

## Scenarios

**Observed** in [bench_profiles.py](../tools/scripts/bench_profiles.py). Override stage sizes with `--players 100 300 500` and duration with
`--seconds`. A stage takes a new copy of the input or starts a new world. Profiled scenarios default to 500 seats.

| Scenario | Seconds | Workload |
| --- | ---: | --- |
| legacy (default) | 120 | Original random walks at 300, 400 and 450 seats |
| quick | 120 | Mixed roles, suitable for a new world |
| realistic | 900 | Mixed roles on a private save with returning clan members. Requires `--save` and `--remap` |
| mass-combat | 300 | 75% warriors, 15% squad, 10% casual. Spawn 20 hostiles per group near up to five warriors |
| join-storm | 300 | Start connections without the normal 20 ms gap. Inspect admission and warmup separately |
| autosave | 600 | Request an isolated save at measurement start and every 60 seconds |
| endurance | 7200 | Sustained mixed activity |

- `--seed 42` fixes role assignment and each bot's random stream. The default mix in percent is
  `--mix manager=30,explorer=20,warrior=15,trader=10,squad=10,casual=10,afk=5`. Omitted roles get zero weight.
  `--order 6` sets the mean decision interval in seconds. Timing, available targets and the simulation affect outcomes.
- [Bots](../src/Meitou.Simulation/Replication/Bots/BotBehaviour.cs) act on their replicas through ordinary client commands.
  Managers use existing construction sites, machines, jobs and craft queues. Explorers continue trips while moving.
  Warriors attack, treat and loot. Traders approach merchants, attempt transactions and close the panel. Squad leaders rotate
  groups. Casual players inspect characters and inventories. AFK seats observe their party and stay connected.
- `--towns Heft,Shark` adds spawn choices for new starters where the start allows it. `--connect-gap-ms` spaces attempts.
  `--join-rate` limits admissions per second (default unlimited). `--battle N` controls hostile count per group (1–30),
  normally at the first bot. `--enemy` selects a character or squad record. `--save-during-run` saves once and
  `--save-every N` repeats at window boundaries (minimum 10 seconds).
  Sampling continues during a save. Overlapping saves are deferred.

## Private saves and bot hosts

**Observed** in [bench_save.py](../tools/scripts/bench_save.py) and [BenchmarkIdentities](../src/Meitou.Game/Host/BenchmarkIdentities.cs).
Supply a trusted completed save directory, zip or tar archive with `quick.save` at its root. Keep the input, output, logs and any
derived saves private. The runner copies the save into each stage. On Windows, remapping can also rename nonportable Linux platoon
files in that copy and update the corresponding content references. Original saves and live accounts stay untouched.

`--remap` assigns temporary keys to saved members with control of a living squad. Owners and members with living starters take priority,
then recent clans. Extra bots get fresh starts. The isolated server rewrites account references in memory. Each client proves its
temporary identity in the usual handshake. Check `identities`, `roles.*.resumed` and `created`. A mismatch fails the run.
Names and other private world content may still be present. Never publish or restore these copies to a live server.

By default the bots share CPU and memory with the server, using up to eight replica workers. For a trusted separate POSIX bot host
use `--transport tcp --bot-ssh <alias> --remote-bot-exe <absolute-path>`. [bench_remote.py](../tools/scripts/bench_remote.py)
needs Python 3.9+, a known SSH host key, noninteractive login, private OpenSSH stream-local forwarding, and a compatible game
installation and mods on that host. Only the game connection is forwarded. The bot profile and any temporary keys go over SSH
stdin. Account for tunnel overhead and TCP when comparing runs.

## Workload comparison

**Observed** in [bench_workload.py](../tools/scripts/bench_workload.py). On the server machine with `MEITOU_ADMIN_PASSWORD` set,
capture anonymous aggregates through the local admin port. The capture command performs only reads.

```sh
python3 tools/scripts/bench_workload.py --port 8080 --seconds 120 > reference.json
```

- `--reference` takes this capture or a prior stage's `summary.json`. It supplies movement distance weights where available
  (under 250, 250 to under 1,000, and at least 1,000 horizontal units). Use the same save and settings across builds.
- `--calibrate-from` also takes a previous synthetic summary with the same `--order`. It adjusts each active role's decision rate
  from its corresponding per-seat command or interest rate versus the reference. Each adjustment is bounded to 0.5–2×,
  overall 0.25–4×. Unobserved activity needs suitable world conditions or a different mix.
- `comparison` compares mean workload inputs, excluding performance outcomes. The default `--tolerance 0.20` allows 20% per field
  and requires zero for a zero target. `--require-match` exits unsuccessfully after reporting if a metric differs too much or
  either side lacks required data. Older servers support partial comparison only.
- Extended `/api/live` samples distinguish connections from active seats, measure player squad and zone occupancy, jobs, machines,
  craft queues and combat target groups, and count admitted commands before coalescing, refusals, path requests, view and interest
  changes, joins, reconnects and disconnects. Rates use consecutive unpaused samples. A join storm measures initial admission.
  Steady-state bots stay connected. The runner reports live joins, reconnects and disconnects separately in
  `comparison.churn` and excludes them from the steady-state tolerance check.

## Reading the numbers

The runner requires every seat to observe its party and send an action or enter AFK (legacy requires a walk), waits `--warmup`
seconds (30), then discards the partial [load window](dedicated-server.md) and records whole ten-second windows. A lost connection,
missing bot telemetry, paused simulation or mismatched count fails the stage.

- `settings.json` records run parameters. Each stage has `windows.csv`, `summary.json` and `workload.jsonl`. Check `readySeconds`,
  `admissionAndWarmup` and measured `workload` separately. Per-role sends are attempts. Check fallbacks, observed movement and
  server counters to see what the workload actually exercised.
- Check minimum speed and TPS alongside averages. The 1x budget is 33.33 ms at 30 Hz, 66.67 ms at 15 Hz and 100 ms at 10 Hz.
  TPS uses rounded dashboard speed and budget. `simulationMs` covers simulation alone. Timestamp-matched `loopprof` adds
  step-weighted work including replication, completion gaps, process GC pauses and allocations. Work divides batch cost among
  steps. Gaps include sleep. Summary percentiles are the worst window percentiles. Older hosts may omit these fields.
- [Managed allocations](dedicated-server.md#log) use decimal MB. Check `allocatedMBPerStep`, elapsed-time mean `allocatedMBps`,
  highest sampled `peakAllocatedMBps` and longest sampling gap `allocationGapMs`. `preMeasurementPeakAllocatedMBps` covers earlier
  logged windows with steps, including joins and warmup. The first measured rolling second can overlap warmup.
- Frame failures, decisions, received frames and worst bot gap use five-second reports. Their boundaries can differ from server windows.
