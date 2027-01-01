# Local 1x server benchmark

**Observed** in [server-bench.py](../tools/scripts/server-bench.py) and [BotSwarm](../src/Meitou.Simulation/Replication/Bots/BotSwarm.cs).
Use Python 3, a Release executable and `KENSHI_PATH`. Give each run a new output directory outside the checkout.

```powershell
python tools/scripts/server-bench.py --exe $server --save $saveDirectory --output $newDirectory --players 300 400 450
```

Each stage starts a fresh server and bots on loopback with separate data directories, the same local game data and mods,
independent clans, 1x forced, automatic slowshift and a 15 sends/s target. Use `--slowshift always` to measure at fixed 15 Hz. Omit `--save` for a new world.
Keep logs, server state and saves private. Use `--bot-exe` to hold the current bots fixed across wire-compatible server builds.
Record build IDs, save, mods, CPU and `--threads` for comparisons. The bots share CPU and memory with the server, using up to eight replica workers.
Use `--nav-prebake none` to load meshes on demand on a memory-constrained host. Keep this setting the same across builds.

## Workloads

- Default bots confirm creation, select their characters and send a walk order every six seconds on average.
  Try `--order 1` for heavier movement or `--join-rate 2` for paced admission. The default admits without rate limiting.
- `--towns "Heft,Shark"` cycles through the original town and additional unique placements the server offers.
  Starts with forced coordinates and incompatible older hosts can leave everyone together.
- `--battle 20` asks for hostile Dust Bandits at the first bot at measurement start. Override `--enemy` with a character or squad record.
  `--save-during-run` requests a save in the isolated server directory at the same point.
- `--players 400 --seconds 1800` extends the steady run. Repeat with the same settings. Scripted replica orders
  cannot reproduce the live population, combat, bases or network conditions.

## Reading the numbers

The runner requires every bot to seat and send a move order, waits `--warmup` seconds (30), then discards the partial
[load window](dedicated-server.md) and records whole ten-second windows for `--seconds` (120). A lost connection,
missing bot telemetry, paused simulation or mismatched count fails the stage. An accepted order send does not prove a successful move.

- `settings.json` records the workload. Each stage has `windows.csv` and `summary.json`. Check minimum effective speed and TPS alongside
  averages. The requested 15 TPS at 1x gives 66.67 ms per step. At normal 30 TPS the budget is 33.33 ms. TPS uses rounded dashboard speed and budget.
- `simulationMs` covers simulation alone. Timestamp-matched `loopprof` adds step-weighted loop work including replication,
  completion gaps, process GC pauses and allocations. Work divides batch cost among steps. Gaps measure the full time between
  completed batches including sleep. Summary percentiles are the worst window percentiles. Older hosts may leave these columns empty.
- [Managed allocations](dedicated-server.md#log) use decimal MB. The summary gives `allocatedMBPerStep`, elapsed-time mean `allocatedMBps`,
  highest sampled `peakAllocatedMBps` and longest sampling gap `allocationGapMs`. `preMeasurementPeakAllocatedMBps` covers earlier logged
  windows with steps, including joins and warmup. The first measured rolling second can overlap warmup.
- Frame failures, orders, received frames and worst bot gap use five-second bot reports, so their boundaries can differ from server windows.
  Inspect gaps and failed frames even when the average speed is 1x.
