# Benchmarking

The world viewer's offscreen harness measures frame cost and visual effects of runtime switches.
Implementation: `tools/Meitou.ModelViewer/BenchSession.cs`, `src/Meitou.Game/Rendering/Bench/`, `BenchHarnessTests`.
Options: [viewer.md](viewer.md).

## Runs

```text
meitou-viewer --view swamp --ab shadows --ab-period 64 --bench-frames 600
meitou-viewer --view dust --ab particles
meitou-viewer --view swamp --bench-motion turn --bench-frames 600
meitou-viewer --view hub --bench-frames 600 --bench-out baseline.json
meitou-viewer --bench-compare baseline.json candidate.json
```

The world loads and settles before measurement. Two frames are in flight without VSync;
recording overlaps GPU execution. `--bench-serial` waits between frames and does not represent
normal pipelined throughput.

`--view` expands a `NamedViews.Table` preset; later options override it. Presets include
`swamp`, `swamp-rain`, `swamp-low`, `dust` and `hub`. Specify resolution, upscaler, render scale,
weather, time, seed and camera when comparing builds. Rain presets avoid dependence on initial
scheduled weather. A camera code preserves an exact view.

## A/B methodology

`--ab <name>` alternates a registered switch: A on/Meitou, B off/Faithful.
`--bench-frames` is the measured total across both sides (default 600); `--ab-period` sets frames
per side. Long periods suit target reallocations and shadow cadences. An unknown name lists
`AbToggles`; consult the registry for supported names. `--sway-step` advances grass motion;
offscreen sway otherwise stays fixed.

Compare A-minus-B and confidence intervals, means, medians, p95/p99 and stage costs. Differences
within uncertainty are inconclusive. GPU clocks, other programs, motion, cached cascades,
warm-up and streaming affect results. Alternate builds and repeat comparisons without a runtime
switch. Record conditions beside retained results. One view does not establish a general speedup.

Check the log's actual upscaler: DLSS falls back to FSR, then TAA, without its runtime (Streamline on Windows; libmeitou_ngx.so and the DLSS model on Linux) or an NVIDIA card. Two settled
baseline stills establish temporal noise before comparison. Use A/B images and
`meitou-tools image-diff` to inspect changed pixels.

Throughput is approximately the slower of overlapping CPU/GPU work, rather than their sum.
A faster GPU stage may leave a CPU-bound frame unchanged. Parallel CPU stage sums are not
elapsed time. Evaluate cached-shadow redraws by tail latency as well as mean cost.

The frame profiler splits the tail into `ui` (overlays/UI), `submit` (window-copy recording and frame
submission), and `driver-wait` (present call, including queue-lock waits; CPU only). CPU values are
elapsed time, not CPU utilisation; submission may also block inside the driver. GPU `ui` ends before
the window copy; GPU `submit` measures that copy and the command tail, not the CPU submission call.
Offscreen frames have no present wait. Render-thread benchmark totals exclude `driver-wait`.
In the game the head is split too: `host` (the host's frame work before the world draw), `blood` (the host's blood marks and pools, then
the terrain decal layers redrawn), so `upd-terrain` and `gi` hold only their own work.
`sim` (game only) is the simulation ticks run on the render thread before the frame's clock starts (`FrameProfiler.Outside`); it counts in the total. The tick run ahead during the world draw ([simulation](simulation.md#tick-ahead)) adds only the render thread's wait for it; its wall time is the `tick ahead` row.
It opens (not plotted) to the world ticks per frame and the mean tick's ms, the tick phases (`World.Profile`, `TickProfile`; on while F12 shows, and on a server with a hub, [log](dedicated-server.md#log); a
parallel phase is wall time up to its barrier), `outside ticks` (control ticks, host orders; a click opens its `camera`, the control ticks' input and camera, and `handlers`, the host's handlers of them), the ten costliest systems (all their spans: serial calls, parallel phases, effect applies), then the
parts systems mark inside their own time (`TickProfile.Part`; Ragdoll's `rag look` (parallel), `rag setup`, `rag step` (the physics), `rag back`, `rag sweep`) and, per parallel
phase, `<phase> cpu` (its jobs' time summed over the threads) and `<phase> slow` (each system's slowest job, summed): wall near `slow` is one job holding up the rest.
F12's legend groups stages (update, pre-frame, scene, present) into one summed row and line each; a click on a `+` row opens it (plotting
its stages instead), `-` closes it.
The orange line on both charts and the header's `frame` (mean of the last 30, fps, max) is the whole frame's wall time, one `BeginFrame` to the next:
the stage total plus what no stage holds (the host's work before the frame, the waits for a free frame). `upd-chars` opens to its render-thread parts (`StageClock.Part`; not plotted; the pass meter shows them as subs): `fill` (the host's draw list),
`textures` (streaming pump), `gather` (characters in range, appearances), `pose` (in parallel: their state, poses and placed parts), `materials`,
`bolts`, `portraits`, `hover` (hover masks) and `icons` (item and building icons). The offscreen bench reports them as `upd-chars/<part>`.

## Geometry and pass diagnostics

`--bench-tris` reports pass triangle counts and projected size distributions. Inspect main-view,
reflection and shadow work separately; geometry is repeated across views. Screen-size histograms
identify subpixel work that draw counts conceal.

`MEITOU_PASS_STATS=1` enables pass timing; `MEITOU_PASS_STATS_SKIP` excludes warm-up.
`MEITOU_SHAFT_STAMPS=1` separates shafts grid passes. Compare matching instrumentation settings.
Details: [renderer-native.md](renderer-native.md), [render-shafts.md](render-shafts.md),
[render-distance-benchmark.md](render-distance-benchmark.md).

Shader metrics via `VK_KHR_pipeline_executable_properties` (`PipelineExecutableMetrics`) have three separate capture modes, all preserving
`BenchmarkSpec.Fingerprint`, `result.json` and `frames.csv`:
- `--bench-shader-stats` (with `--bench-frames`): deletes any prior `<bench-out-stem>.shaders.json` sidecar before saving the new benchmark
  result, prints a summary sorted by spills, occupancy, VGPRs and code size, and atomically publishes `<bench-out-stem>.shaders.json` for
  `--bench-compare`.
- `MEITOU_PIPELINE_STATS=1`: captures metrics in any Vulkan run and prints a summary on `VulkanDisplay.Dispose()`; writes no sidecar.
- `MEITOU_PIPELINE_STATS=<file.json>`: captures metrics in any Vulkan run, atomically writes JSON to `<file.json>`, and prints a summary on
  `VulkanDisplay.Dispose()`; does not write the automatic `<bench-out-stem>.shaders.json` sidecar.

`--bench-compare a.json b.json` diffs matching `.shaders.json` sidecars when both exist, warning on GPU/driver mismatches, matching pipelines
by deterministic state/specialization variant as well as label, reporting added/removed executables and counters across the union on non-RADV
drivers, and flagging spill increases (`! SPILL`) or occupancy drops (`! WAVES-`) on RADV.
- **Verified** (RADV Mesa 26.3.3, `AMD Radeon 610M`, `PipelineExecutableMetricsTests`): captures 26 exact `uint64` ACO stats per executable:
  `Driver pipeline hash`, `SGPRs`, `VGPRs`, `Pre-Sched SGPRs`, `Pre-Sched VGPRs`, `Spilled SGPRs`, `Spilled VGPRs`, `Code size`,
  `LDS size` (bytes/workgroup), `Scratch size` (bytes/subgroup), `Subgroups per SIMD`, `Combined inputs`, `Combined outputs`, `Hash` (CRC32),
  `Instructions`, `Copies`, `Branches`, `Latency` (rounded integer matching `ACO_DEBUG=perfinfo`), `Inverse Throughput`, `VMEM Clause`,
  `SMEM Clause`, `VALU`, `SALU`, `VMEM`, `SMEM`, `VOPD`.
- **Verified** (same host, comparing `ACO_DEBUG=perfinfo` output): still requires `ACO_DEBUG=perfinfo` for `vmem_usage`, `lds_usage` (cycle
  demand, distinct from `LDS size` in bytes), `valu_usage`, `valu_complex_usage`, `salu_smem_usage`, `branch_sendmsg_usage`,
  `export_gds_usage`, `parallelism`, `max_utilization`, `wave64_per_cycle`, and per-instruction `(N clk)` schedule annotations.
- Enabling stats bypasses `pipeline-cache.bin` (see [renderer-native.md](renderer-native.md#device-frame-and-lifetime)). Non-RADV drivers emit
  raw stats only; `llvmpipe` and Metal omit the extension.

## Loading and runtime settings

Measure cold and warm starts separately. `--no-load-cache` bypasses cache reads/writes.
Foliage logs report layout hits/misses and settle/busy times. The layout key hashes relevant
source rather than module/build-path identity; see [formats/foliage.md](formats/foliage.md).
OS file-cache state is separate. GPU setup, biome texture uploads, river-map generation and
streamer settling remain costs with warm caches. Separate start-up from steady-state frames.
The game's `--quit-after` log reports exposed-menu FPS, longest frame and stalls over 100ms separately from covered loading work.
With `--log-spikes`, the game's exit also prints the profiler's per-stage GPU run summary once the last frame's timestamps
arrive. A spike frame whose simulation took over 20 ms also notes each system and part of it from 2 ms (`sim <name>`). A tick run ahead over 20 ms is noted in the frame whose draw waited for it (`sim ahead tick`, `sim ahead <system>`); that wait is the `ui` part `world end`. Its render-thread list ends with the parts of `ui` (everything from the world's last stage to the submission: world end, markers, steer, hud, debug, settings, cinema, loading, pointer, composite) and of `upd-chars` from 1 ms. The exit summary also lists the run's collections and its most allocated types (the runtime's allocation samples, `BenchGcListener`). In an interactive game run, `--windowed --size WxH` holds that window size; without `--size` it starts maximized.

The game/viewer disable tiered compilation and tiered PGO. Experiments can use
`DOTNET_TieredCompilation` / `DOTNET_TieredPGO`; record these settings. ReadyToRun and tiering
affect code generation and loading. Compilation/GC stalls matter to tail latency.

The flight benchmark (`--fly-benchmark <frames>`) prints a `gc` line: gen0/gen1 counts, pause total and bytes allocated during the flight.
`--fly-csv <file>` writes a row per frame: frame number, frame and CPU ms (as the `flight` and `cpu only` lines), this process's video memory and budget (VK_EXT_memory_budget, driver allocations
included), our allocator's blocks and their used bytes. `<file>.owners.csv` holds `GpuAllocator.Breakdown` every 30 frames (long format:
frame, owner, MB, device-local MB, count); that walk runs after the frame's time is taken but can lengthen the next frame's interval when pipelined.
Allocated bytes vary about 20% between identical runs (what streams in depends on timing) and a single blocking gen2 dominates the pause total,
so compare several alternating runs of two builds (copy each build's output folder). To rank allocation sites, run the viewer under
`dotnet-trace collect --providers Microsoft-Windows-DotNETRuntime:0x1:5 -- <viewer> ...` (GC events with `AllocationTick` stacks, one sample per
~100 KB) and count only events after the induced compacting gen2 of `FinishLoading` (the flight). Tracing lengthens GC suspensions: take pause
numbers from untraced runs.

## Play benchmark

`MeitouClient --load <save> --play-bench <dir>` plays a scripted session in the real game (frame limit and VSync off) and quits
(`PlayBench`), the fps counter shown from the start (Shift+F9 hides it).
Segments: settle, idle, orbit, zoom to the farthest, pan, a 30 s travel at 3000 units/s, return, time x2 and x5, talk, trade, container, doors, pick-up, paths (a squad or each member sent 20-200 m in a random direction every 0.5 s), walk,
fight (six spawned enemies, `--scene-npc`), loot, the panels opened cold then warm (with limbs and build), a grazing horizon view, the overview, flights (each player character in turn, twice, 6 s each, as a double click on its portrait: a character flight when they are on).
Each interaction targets the nearest candidate within 150 m and retries every 3 s; a modal message box is closed and logged.
A play bench run reads `meitou.user.json` and never writes it, on both loops (`UserConfig.Load(readOnly: true)`; **Observed**: a Metal sweep
run left the file byte-identical). Graphics are the saved settings (`meitou.user.json` in the data folder, `MEITOU_DATA_DIR`, else migrated from the working directory or beside the executable): a saved `graphicsPreset` the
settings do not sit at is applied at start, with the indirect light the tier's (off below Ultra), but the anti-aliasing and render scale
stay as saved (the launcher benchmark pins TAA at scale 1). The log's `settings` line names what the run drew with ([native-ui](native-ui.md)).
`MEITOU_BENCH_ONLY=settle,zoom` keeps only the named segments (the run is deterministic from the save, so a hitch comes back at its tick).
A later `--vsync` keeps vsync on (the frame limit stays off); the summary's run line says which.
The diagnostic `presented_frames` column counts presentations since the previous sample, including generated images from AMD's
swapchain and DLSS's reported count. Offscreen and no-GPU runs report zero. The standard benchmark metrics remain based on rendered frames.
`gc0`-`gc2` and `gc_pause_ms` are read once the frame is drawn, so a collection's pause stands in the row before the long `frame_ms` it caused.
The navmesh cache changes a run: from an empty one (`--cache-root` on a copy of the cache folder without `navmesh` keeps the other caches warm)
the zones in reach are built during the script, 65-88 of them on `bench-bases-2026-10-27` by timing, and a run on the cache earlier runs
filled still builds about 20 more (**Observed**, 2026-11-19).

**Observed** (2026-11-19, Windows Release, Ryzen 5600X and RTX 4070, `settle,flights` on `bench-bases-2026-10-27`):
with the autosave interval set to one minute, live capture took 330 ms and allocated 80 MiB on the frame thread, down from
523–1,002 ms and 326–329 MiB in two baseline runs. In the detailed baseline, ruin cleanup allocated 91 MiB and updating
derived save fields allocated 86 MiB. The latter now runs on the write worker ([simulation](simulation.md#saves)).
Loading the same autosave and resaving after 300 headless ticks gave matching SHA-256 hashes for all 776 files.

**Metal** (`--renderer metal`, `MetalPlayBench`): the same script, sections and columns, with these differences.
- `gpu_total_ms` is the frame's command buffer (`GPUEndTime - GPUStartTime`) minus its overlap with the previous frame's
  (consecutive frames overlap on the GPU, so whole spans over-count); it arrives when the ring slot is reused, so the last
  three frames have none. Upload batches and the GPU-cull pre-frame are separate command buffers and not in it. No
  `gpu_<stage>` columns: Apple silicon samples counters only at encoder boundaries ([metal-performance-memory](metal-performance-memory.md)).
- `vram_mb` is `MTLDevice.currentAllocatedSize`. `late_pipelines` counts render pipeline states (all are made on first use);
  `MEITOU_METAL_TRACE=1` logs each state and each MSL library with its build time.
- `loop_begin-frame` holds the frame-slot wait; the `nextDrawable` wait comes at the end of the frame (the scene is committed
  first, so the GPU works while it waits) and is in `loop_render` and the `driver-wait` stage, which `render cpu ms` sums:
  with vsync on that column reads about the frame's idle time, not CPU work. `loop_view` also holds the navmesh,
  building and interior updates (the Metal loop runs them after the audio).
- The render-thread stages (`cpu_*`) come from the shared `WorldFrame` laps; `cpu_sim` stays 0 (`update_ms` has the ticks).
- The summary's run line names the device, scene and window sizes, the upscaler, the pacing, the GPU budget
  (`--metal-gpu-budget`) and the memory guard's state at the end. The saved graphics apply; `--benchmark-baseline` is
  not applied on Metal, so its numbers do not compare with Vulkan benchmark runs. The GPU foliage cull is the Metal default
  ([metal-gpu-cull-plan](metal-gpu-cull-plan.md)); the Metal numbers below were taken before it became the default.

**Observed** (2026-11-12, Mac mini M6 12-core GPU, 24 GB, macOS 27.2; frozen save `bench-bases-2026-10-27`,
`settle,idle,orbit,zoom,pan`; full screen 3840x2160, scene 1920x1080, MetalFX temporal 0.50, vsync off; two runs):

| budget | guard | idle fps / p99 | orbit | zoom | pan | gpu ms |
|---|---|---|---|---|---|---|
| 5120 MB | 92% after load, ranges clamped to x0.15, terrain material cache not made | 66 / 43.1 | 66 / 27.4 | 68 / 41.2 | 74 / 18.3 | 13.6-15.0 |
| 8120 MB | ok, 65% at the end | 65 / 41.1 | 62 / 29.0 | 66 / 19.9 | 72 / 19.1 | 13.9-16.1 |

The larger budget restores the material cache and the full draw ranges at about the same frame rate (more is drawn
for the same time); the frame is GPU-bound (busy time about equal to the frame). One pair. The game's default budget follows
the Mac's memory ([metal-performance-memory](metal-performance-memory.md#metal-memory-budget-default)).

The tail above 25 ms (10-30 frames a segment) is the world, not the renderer (**Observed**): `RagdollSystem` ticks of up to 37 ms and
render-thread spikes of 12-45 ms in the same frames, none of them in a frame that made a pipeline.

**Observed** (same machine and save, windowed 1920x1080 pixels, Medium-tier graphics, native, vsync off): every
segment ran at 59-60 fps with p50 16.7 ms while the GPU was busy 13.0-13.5 ms and the render thread 3-3.5 ms; the rest
was the `nextDrawable` wait (9.5-13.9 ms in `MEITOU_METAL_TRACE`). With display sync off a window (also
`--hidden-window`) still gets drawables at the 60 Hz refresh, so a loop that presents every frame is capped at the
display rate in a window; full screen is not (66-74 fps above). A benchmark no longer presents every frame
([present pacing](metal-backend.md#present-pacing)), so its numbers are the same in a window, behind other windows and in full screen.

`frames.csv` has one row per frame: interval, loop sections (`BenchLap`), render-thread stages (`StageClock`), GPU stages, world tick steps
and the slowest system (the world's `TickProfile`, as F12's sim rows), video memory (`vram_mb`, Vulkan, read every 30 frames), GC counts, bytes and pause (`BenchGcListener`: the
runtime's events in process), pipelines created while drawing. `summary.md` has per-segment percentiles, the largest stages, steps and
systems, the stutters (over 20 ms and twice the segment's median) and the collections. A frame's interval holds the previous frame's tail.

Attribution tools: `dotnet-trace collect --providers Microsoft-Windows-DotNETRuntime:0x40000019:5 -- MeitouClient ...` records the JIT
(`MethodJittingStarted` to `MethodLoadVerbose`, per thread), allocation samples and contention with stacks, without perturbing frames much.
The sample profiler (`Microsoft-DotNETCore-SampleProfiler`) suspends the runtime every millisecond: use it for where time goes, not for
timings, and expect samples parked on GC polls inside hot loops.

**Observed** (2026-10-24, a desert view with dust, 2560x1440, DLSS at 1.0, RTX 4090): GPU-bound, 130-190 fps (5-7.6 ms GPU; terrain ~3.5,
post 0.9, objects 0.7, particles 0.5, shadows 0.45); render thread ~3 ms; world tick ~1 ms. Hitches found and their causes:

| hitch | cause | change |
|---|---|---|
| gen0/gen1 GCs 20-190 ms | ~1 GB gen0 budget | `System.GC.Gen0MaxBudget` 16 MB ([engine](engine.md) "GC") |
| first moving ragdoll 200-250 ms, then 10-60 ms ticks | JIT of Bepu's generic solver and collision code (single-threaded and, with a thread dispatcher, multithreaded paths) | `RagdollPhysics.WarmUpOnce` steps both: the first moving tick 21 ms |
| overview panel 440 ms | world map (8192², BC1) decoded to RGBA8 and uploaded in the frame | read ahead, uploaded as BC1 (`UiPainter.Prefetch`) |
| 150 ms as a town fills | up to four new character appearances built in one frame | `CharacterRenderer.BuildBudgetMs` |
| every thread frozen 0.2-2.9 s at a collection while zones stream in (#1949, a busy CPU; mostly while loading) | the GC's stop waited for a below-normal streaming or navmesh thread the CPU did not schedule | no thread below normal ([engine](engine.md) "Thread priorities and GC") |
| ~35 ms on the first cloudy weather | volumetric cloud renderer made on demand | made with the first frame |
| fps: terrain 3.4 of 7 ms with the parallax off | the march's registers allocated anyway (a tenth of the warps) | colour programs without the march when it is off ([terrain](render-terrain.md) "Registers"): 2.4 ms, frame -0.9 ms |
| 0.7-3.8 s in the reflection stage, once per session | pipelines first made in play (the reflection's scene when water first comes into view; the clouds; a camera cut drew without the fog shading rate attachment, a second pipeline of everything); seconds each with a cold driver cache (the first run after a shader or driver change), 0.16 ms median with a warm one | `ReflectionPass.Warm` and `SkyClouds.Warm` during the loading warm-up; a cut draws with a neutral rate image |
| frames held 0.3-4.0 s a pipeline on the first camera turns after a load (#1857, orbiting in build mode), cold driver cache | pipelines the starting view never drew: the warm-up's reflection was skipped when no water was in view (the water test ran before the warm-up's override), so a turn towards water made the reflection's sky, terrain, impostors, foliage and rock pipelines; a pitch or zoom change picked another part of the terrain resolve (whole, near, far); the first see-through item in view made the blended pass's pipeline | the warm-up's reflection draws the whole view without the water test; the resolve makes every part's pipeline the colour set can use at its first draw; the objects' and characters' blended pipelines are made with the first frame, item in view or not. **Observed** (#1857's save and mods, a view with no water, build mode, RTX 4070, Vulkan, empty Meitou and NVIDIA caches, 360° turns at pitch 12-60 and a zoom-in): 15 pipelines made during the turns, 24.6 s in all, before; 1 (0.1 ms) after |
| a frame held 12-15 s when the loading screen lifts, then about a second a picture when the build menu first shows one (#1857), cold driver cache | the portraits were requested only once the interface showed, so the studio's pipelines (the character on the sun's depth map, then on the half-float square) were made after the lift; the icons' (the objects' colour and solid programs on the picture's RGBA8 and depth) at the first picture | the portraits are requested under the warm-up too and drawn under the cover; the icons' pipelines are made with the first frame. **Observed** (#1857's save and mods, RTX 4070, Vulkan, `--no-load-cache` and an empty NVIDIA cache, the build menu opened and two buildings chosen): after the lift 6 pipelines, 12.2-15.0 s in all, before (3 runs); 3, 32 ms, after; the icons' two take 1.6 s each under the cover |
| 120-240 ms ticks every 15 (issue #124: a town save, ~1600 characters loaded) | the NPC first-aid sweep ran the relation tests (each `World.SystemOf` a LINQ scan of the systems) on every candidate in sight, healthy ones included; the relation tests' squad-memory lookups walked a sorted tree several times a pair | `SystemOf` remembered per type; a sweep's candidates are only those with a first-aid need; NPC looting collects the lootable bodies once a pass, not per looter; the memory hashed for lookups, one per direction a test; both looks staggered by slot over their 15 ticks instead of all on one: ticks p95 121 -> 8 ms, p99 170 -> 11 (headless, same save) |
| 100-130 ms frames every few seconds (issue #124 save, in the game) | the character renderer zeroed its bone palettes in a new managed `byte[]` each frame before copying them up (~135 MB/s, megabytes per array, so on the large object heap): a background gen2 every ~4 s, gen0 pauses 22-27 ms and gen1 50-90 ms meanwhile (**Observed**, GC trace of the running game) | the frame's upload memory cleared in place; since 2026-11-02 not cleared at all (every live character's range is written, an icon clears its own): `upd-chars` 0.58-0.63 -> 0.50-0.53 ms (**Observed**, play bench, paired) |
| the same, after that fix: gen0 20-40 ms, gen1 60-107 ms | each path thread's A* scratch was dropped after any search over 65536 nodes, so the searches that ran to the iteration limit (unreachable goals) rebuilt their table and nodes each time: ~280 MB/s, mostly on the large object heap (**Observed**, same trace) | the scratch kept at whatever size a search grew it to |
| path answers held ~3 s once a session (headless, #124 save) | the long-range terrain grid (`CoarseRoute`) was built by the first long route, and every path thread asking meanwhile waited on it | built on a background task during loading (`CoarseRoute.Warm`) |
| a squad following a member stood up to 30 s at a time while it walked (#2052's save, headless with asynchronous paths and streamed zones, 2 path threads, speed 5) | its followers' short paths queued behind routes across the world (5-7 s each, an unreachable one searched twice), and a short long-range route waited 3.8 s for the coarse grid's one search buffer | short requests first and on a thread of their own (`PathService`), and short coarse searches on a buffer of their own (`CoarseRoute.ShortSearch`): stopped follower samples while the leader walked 822 → 25-45 |
| a follower walked towards the world origin after spawning and asked for a path there | a spawned character's goal was (0, 0) until its first think set one; a follower waiting it out steered at it | `CharacterTable.Spawn` starts the goal at the character's own spot |
| 20-80 ms on first use (AI, dialogue, screens) | JIT: each method compiled on its first call (no tiering) | `JitWarmup`: the Meitou assemblies compiled ahead on three background threads, simulation then rendering first (~38000 methods, about 3 s; `--no-precompile`): the game thread's JIT 4.5 -> 2.3 s, none left in play |
| character flights between far-apart squad members (a save with about 1000 characters, 5 members across the map, 1.5 s flights; two baseline runs: frames p50 24-29 ms, p95 69-80 while flying, 12-15 / 30-41 in the 1.5 s after landing, 8-9 / 19-21 at rest; GPU 7-9 ms throughout, VRAM steady) | the simulation, not the textures ("Keep textures" changes nothing): the focus moves to the landing at the flight's start, its 3 x 3 block loads 150-500 characters within a few ticks (stored town squads, saved platoons) while the old block lingers 4 s and its towns 60 s (`UnloadGraceSeconds`), so the loaded count climbs 710 -> 1660 over ten hops; a tick costs about 1.5 ms + 4.5 us a loaded character at rest (4.6 ms at 715, 9.2 at 1660) and 12-13 ms while flying (the newcomers' spawn ticks, first thinks, sight and ragdoll setups); the sim is 48% of the excess over a rest frame; the render thread's arrival stages are the rest (`StageClock`): `upd-foliage` 11%, `shadows` 9%, `upd-chars` 7%, `gi` 4% (candidates, from the code: zone layouts accepted unbounded per frame; every cascade uncovered each frame while the camera crosses kilometres; gather and pose over every loaded character); GC pauses of 4-12 ms in a tenth of the flight frames (the spawns' allocation). Only 15% of flight frames ran two ticks; capping the streaming threads at 3 changed nothing in a paired run (CPU contention is not it) | the far cadence ([simulation](simulation.md#far-cadence): a character beyond the draw reach of the camera and 1500 of every player character steps once in 4 ticks; about 650 of ~1350 loaded skipped a tick while flying) and the far cascades left undrawn while the host flies the camera ([render-shadows](render-shadows.md) "Flights"; 420 of the flights segment's frames, 0 elsewhere): **Observed** (one interleaved pair, FC6a against FL0d, 2026-11-03) flying frames p50 28.9 -> 26.2 ms, mean 34.8 -> 31.2, sim 14.0 -> 11.6 ms a frame (a tick 13.7 -> 12.3), shadows 3.2 -> 2.4; the 1.5 s after landing 19.3 -> 18.7 mean; at rest unchanged (7.6 / 7.2 ms a tick). Of the flying tick the parallel phases fell: act 2.6 -> 2.0, think 1.4 -> 1.0, sight 1.2 -> 0.9, move 0.8 -> 0.7; With the serial phases on the cadence too (the sweeps' `World.Turn`, the publish's shared snapshots; pair FS1a against FL0e, 2026-11-03): a flying tick 12.8 -> 11.4 ms, sim 11.8 -> 10.8 a frame, shadows 2.9 -> 2.3, frames unchanged (p50 26.3 against 26.6: the render thread's arrival stages are the longer pole, `upd-foliage` 2.6, `shadows` 2.3, `upd-chars` 1.9, `gi` 1.5, `ui` 1.3); the slow world did not move (1.46 ms a frame both): its cost is the ragdoll system (0.6-2.9 of its 1.5-4.9 ms a tick in the headless probe), not the sweeps, whose cost is per tick (town duty's scan of every slot, first aid's treated list). The ragdoll levers ([simulation](simulation.md#ragdolls) "Scene": 4-unit tile cells, a minute's tile life, 8 tiles and 4 starts a tick, the step single-threaded below 256 awake bodies) take a landing's 45-60 ms ragdoll tick (80-100 ground tiles and 20 builds for a zone's downed characters re-ragdolling at once) down to the budgets' 1-4 ms in the probe (setup loop at most 3.4 ms a tick). In the game (pair FS3a against FL0h, 2026-11-03, on a machine running 30-50% slower than in the morning's pairs, both runs alike, so frame times are not comparable across pairs): flying tick 16.0 -> 15.1 ms, sim 20.3 -> 19.1 a frame, frames within noise; the flights' frames with a ragdoll tick over 8 ms 34 -> 18, the worst 36 -> 34 ms, 17 of the 18 without a GC pause: the suspects are the ground probe's heightmap block reads (up to 4 starts x 5 ms a tick, the first in each 1,152-unit block) and the dispatcher above 256 awake bodies under the game's thread contention; neither is attributable from the bench's columns (top system only). Next levers: the heightmap blocks read on the zone gather's worker (`RagdollGeometry`) instead of on demand in the tick, the physics dispatcher's thread count, the render thread's arrival stages (foliage accepts bounded, zone layouts), the GC pauses of the spawns' allocation (10-25 ms, landing in whatever runs, the physics step in the probe's trace), the reloaded downed characters' re-fall (20 bodies simulated for 7 s after each landing, 0.8 ms a tick), a shorter grace for camera-block-only zones. Measured with `MEITOU_BENCH_ONLY=settle,flights`, the flights segment split by hop phase (`frames.csv` has the `far` column) |

Largest remaining allocation (shares of the ~160 MB/s before the fixes): the screens rebuild their controls and property dictionaries every frame (`MyGuiPresentation.Arrange`, ~6% with the HUD's),
snapshot records per character (~2%), particle affector delegates (~1%). The HUD's arrangement is reused while its bindings are equal (`UiBindings.ContentEquals`); the life bars are bound in steps of 1/1024 (`BarStep`, about half a pixel of a 4K bar), else hunger and blood moved them every tick and the arrangement was remade on ~30% of frames, now on a clock change or the 30-call refresh (**Observed**, the save of about 1000 characters; ~0.1 ms a frame), and the painter keeps each caption's lines and widths (`UiPainter.LayOutText`).
**Observed** (2026-11-02, a player save at 1920x1080, HUD only, paired runs): the HUD's render-thread cost 0.83 -> 0.69 ms a frame (layout 0.15 -> 0.05, paint 0.47 -> 0.43); what remains is binding and arranging the rest (~0.2 ms) and emitting the quads and glyphs (~0.4 ms).
The rest of the arrangement (bindings, squad bar, HUD text, open screens) is reused too (`PlayerInterface.ArrangedBase`): remade when the shown snapshot, the mouse, the window, the mode, the open screens, the speed, the modifiers or any input changed, while something in it animates (title, editor, map, biome banner, portrait or tutorial flashes, a held scrollbar), or after 50 ms; name tags, floaters, speech, the notice and the hover label are added every frame. **Observed** (2026-11-02, the same save, play benchmark, three clean interleaved pairs): `ui` 1.11-1.25 -> 0.87-0.91 ms idle, 1.04-1.38 -> 0.90-1.01 orbiting; allocation 0.82 -> 0.63 MB a frame idle.
The painter keeps each control's output too (`UiPainter.Cache.cs`): the quads and glyphs it added to the overlay pass, its opaque area and edit boxes, replayed for a control equal in content (fields and property values, not the object: the arrangement makes new ones each tick) in the same hover and pushed state. A control is recorded the second frame it is seen; never one with a focused caret or an icon still loading or drawn by the renderer; all records go when a painter texture, a UI font atlas (`UiFont.Changes`), the size or the mode changes. **Observed** (same save and method, three pairs): `ui` 0.99-1.06 -> 0.56-0.77 ms idle, 1.03-1.09 -> 0.61-0.68 orbiting; allocation ~0.70 -> 0.47-0.61 MB a frame; the UI showcase screenshots (`--ui-showcase`) of both builds differ only in the world's noise and a notice's timing.
Per-frame garbage removed after an allocation trace of the idle segment (**Observed**, 2026-11-02; shares of the sampled bytes before): the overlay's `PassTargets` record per flush (~9%, a pass needs only the scissor), boxed `EffectUnit` enumerators and a `Concat` in the particle walks (~7%, now indexed), a closure per character in `CaptiveSystem.BodyToEat` (~6%), the character audio's and the task bars' per-character closures (~3%), the zones' interior walks (`Zone.Interiors` is an array, `AllZones` the dictionary's values; ~2%) and `NativeFrame`'s zero bone block (a static array). In a trace after the fix none of them shows; timings were not compared (other builds loaded the machine).
Second round, same method: `ProductionSystem.SlowWorld`'s town lookup (a closure per character a tick, ~1.6%), `MedicalState`'s part summary (a record per change, now a value under a lock, ~2%), `EnclosedAt`'s site walk in the publish (a boxed enumerator per character), the door sounds (a key string per door a frame; `DoorSounds` is keyed by the snapshot's (building, door)), `TownDutySystem.Contraband` (two closures per cage) and `ZoneNavMesh.WithoutPruned` (a vertex dictionary and LINQ per polygon; its output mesh is needed). None shows after; what remains is spread thin (largest steady: debris names, bindless descriptor writes, biome gathering, ~1-2% each) besides first-play audio decoding.
Simulation side (**Observed**, headless probe of a ~1600-character town save, 2026-11-01): ~0.21 MB a tick (1.72 MB before): `World.Publish` reuses its character snapshots and layer lists (docs/simulation.md "Snapshots"), and `BodySystem.HungerFloor` and `AnimationSystem.PainHold` no longer allocate per character. Collections per 1800 ticks (a minute at 1x): ~41 before the snapshot reuse, 5-6 after.
Pipelines are made on first use (`PipelineLibrary.Prepare` has no caller): the loading warm-up's frames make what they draw, the squad portraits included
(requested under the cover though the interface is hidden), and the terrain resolve's parts, the see-through and the build menu's icon pipelines, which a
view may not draw, are made with the first frame. Still made in play: the blood decals', the hover masks' and outline's (0-19 ms each with a cold NVIDIA
cache on Linux), a particle variant's (12-26 ms after the lift) and the build mode navmesh overlay's (6-10 ms; one each per session). Every frame's count is
in `frames.csv` (`late_pipelines`).
ReadyToRun does not compile Bepu's generic instantiations ahead, so it does not replace `RagdollPhysics.WarmUpOnce`; what the game thread still compiles is
framework generics over the game's types (sorts, LINQ).
Commands are given on wall time, so two runs' simulations part after a few minutes (from "paths" the squad stands elsewhere): compare segments before that.
Precompiled code is slower and, without tiering, never replaced (**Observed**, self-contained publishes, render thread per frame): JIT 3.05 ms,
ReadyToRun 5.17, composite ReadyToRun 3.96; launch to play 21.7, 25.5, 20.0 s. The release stays JIT with `JitWarmup`.
Tried, not kept (**Observed**, Nsight GPU Trace and the bench at a save's view, 2560x1440, render scale 1): the SMs idle 29% of the frame over ~350
wait-for-idles, but leaving out the native segments' seam barriers saved only 0.13 ms (the passes mostly read what the previous wrote). The GPU
"objects" stage is stage-switch timestamps: the object draws themselves take ~0.06 ms. Terrain's remaining 2.4 ms is its materials: GI, haze or the
shadow filter off change it by 0.1 ms at most, anisotropy off by 0.12.

**Observed** (2026-11-02, the save of about 1000 characters, 1920x1080 DLSS, RTX 4070, two interleaved pairs; the second branch run's orbit was
disturbed by other load, every stage up): one reversed scene depth ([renderer-native](renderer-native.md) "Depth") against the two
slices, render-thread medians idle / orbit: terrain 0.17-0.18 -> 0.08 ms, foliage 0.90-0.92 -> 0.72-0.74 / 0.71-0.72 -> 0.53-0.62, water
0.06 -> 0.04, objects within noise (0.12-0.14); GPU frame 7.46-7.47 -> 7.07-7.13 ms idle, 7.48-7.55 -> 7.18 orbiting; frame p50 7.3-7.4
-> 7.1-7.2 ms. Pictures (viewer, offscreen, 1600x900, upscaler off): the parity views within 0.07 mean levels of master except views
that differ run to run on master itself (hub: master against master 0.6-1.4, the branch against three master runs 0.2-1.6; forest at
night: GI noise, 0.15 either way); named views, TAA, DLSS and Faithful within 0.11. Pass `--upscaler` (or `MEITOU_STREAMLINE_PATH`) to
both sides: a build with the Streamline DLLs beside it takes the configured DLSS, one without falls back to TAA.

### Sweep

`--play-bench <dir> --play-sweep <file>` (`PlaySweep`, `SweepFile`, `SweepReport`) replaces the script with measurements in one run: each tier of
the file is chosen as the settings window's Quality preset does it, the camera is placed at each view, the world settles, the frames are
recorded; then each listed switch is flipped from the tier's value and measured, and put back and measured again.

```json
{
  "tiers": ["Low", "Medium", "High", "Ultra", "Extreme", "Low"],
  "views": [{ "name": "sea", "pos": [93500, -109400], "pitch": 12, "zoom": 120, "yaw": 90 }],
  "frames": 300, "stageFrames": 120, "hour": 10.8, "weather": "Default",
  "settle": { "minSeconds": 3, "quietFrames": 30, "windowFrames": 60, "tolerance": 0.02, "timeoutSeconds": 90 },
  "attribution": [{ "tiers": ["High"], "views": ["sea"], "switches": ["Physical water shading"] }],
  "capture": [{ "tier": "High", "view": "sea" }]
}
```

- `tiers` run in order and may repeat (a repeat at the end shows drift); every tier is measured at every view (`pos` x z, angles in degrees,
  `zoom` the distance: `camera set`'s meaning). Defaults: 300 frames, 120 stage frames, the settle values above. Comments and trailing commas
  are allowed, an unknown key is an error. An attribution without `tiers` or `views` applies at all of the file's.
- Settled: at least `minSeconds` after the change, the terrain, object, foliage and character streamers idle and no pipeline made for at least
  `quietFrames` and two windows, and the two newest `windowFrames` windows' mean frame times within `tolerance` of each other. After
  `timeoutSeconds` (at most 120) the point is measured anyway and its row says so, with what was busy.
- The world is held: `hour` holds the drawn sun and sky (`GameHost.PhotoHour`, as photo mode does) while the game clock runs at speed 1, since
  water, clouds and particles animate on game time and would stop if paused; the simulation goes on. The weather is locked only at start:
  `weather` must equal the run's `--weather` (else the run exits 1).
- What a run-time tier does not apply, as the settings window marks them: terrain texture quality (its layer arrays are sized at start), water
  grid (the tiers set it: start the run with the tier's `--water-grid`) and wave resolution, HDR and the GPU. Character and object textures reload at the new level. So start the run at
  the highest texture quality the points need; a Low or Medium point then draws full terrain textures where a fresh start at that tier does not.
- Metal: frame time and `gpu_total_ms` come from frames with the stage timer off; a second pass per measurement (`stageFrames`, after 0.5 s)
  runs the profiler's stage timer (`FrameProfiler.TimeGpu`, without drawing the chart) for the `gpu_*` columns, since the timer's splits change
  the frame. Vulkan has its stages in the measured frames and no second pass (**Vulkan side untested**).
- `capture` writes one frame after that point's measurements to `<dir>/capture-m<n>-<tier>-<view>.gputrace` (`MetalGpuCapture`; Metal only, it
  needs `MTL_CAPTURE_ENABLED=1`; without it the log says why and the sweep goes on).
- `sweep.csv`, a row per measurement: `n`, `tier`, `view`, `switch`, `state`, `flipped`, `tier_read` (the preset the settings sat at), `frames`,
  `frame_ms_mean`/`_p50`/`_p95`, `gpu_total_ms`, `render_ms` (render-thread stage sum), `settle_s`, `timed_out`, `busy`, `stage_frames`,
  `stage_frame_ms`, `gpu_stages_ms` (the stages' sum), `cpu_<stage>`, `gpu_<stage>`. `attribution.csv`, a row per switch: cost (on minus off:
  the two measurements at the tier's value averaged against the flipped one) and error (those two's difference) of frame ms, GPU total, the
  stages' sum and each stage. `summary.md` starts with both as tables; the segments (`m<n>-settle`, `-frames`, `-stages`) follow as usual.

**Observed** (2026-12-20, Apple M6, Metal, headless 1920x1080, new game, `--weather Default`, hour 10.8, five tiers at three water views and
Low again): 18 measurements, 380 s of script, 408 s from launch to exit; settles 3-36 s, none timed out. The final Low points repeated the
first within 0.11 ms of frame time and 0.12 ms of GPU total. Against one fresh start per point measured 40-130 s after loading: the water
stage within 0.16 ms at every point, Low's frame and terrain within 0.15 ms; from Medium up the terrain stage 0.4-3.0 ms lower and the
render thread about half (cause not established).

## Launcher benchmark

`MeitouClient --benchmark <tier> --benchmark-out <dir> [--benchmark-scenario <id>] [--load <save>]` (`src/Meitou.Game/DevTools/Benchmark/`)
is the launcher's benchmark: the play bench machinery with a fixed workload, comparable across machines and builds.

- Tiers `potato`..`extreme` (`QualityTiers`), applied from a default `UserConfig` with tutorials off: `meitou.user.json` and the look presets
  are neither read nor written, no autosave. No mods: the base data and core mods only, no code mods, whatever `data/mods.cfg`, `--mods-cfg` or
  `MEITOU_MODS_CFG` list (`ModList.NoMods`). The install's `settings.cfg` defaults (language, edge scroll, markers, camera) still apply. Before the device: a 1920x1080 window, the tier's texture quality, no GI and no ray queries unless the tier
  turns the indirect light or a traced switch on (Ultra, Extreme; `QualityTiers.NeedsRayQueries`), anti-aliasing Potato's and Low's own (none at 0.75, FXAA at 1) or TAA at render scale 1. After the settings panel exists:
  the Meitou look, the tier, its traced switches, an upscaler (FSR, DLSS) turned TAA and render scale 1 (not Potato and Low). Frame limit, vsync and
  HDR off, default `--scene-npc`, `MEITOU_BENCH_ONLY` ignored. Later options do not override these. Vulkan by default; the Metal run is below.
- Metal (`--renderer metal`, macOS builds: `BenchmarkSpec.Renderers`, `MetalBenchmark`): the game runs in a **full-screen Space**, not a
  window: a window gets drawables at the display's refresh rate whatever vsync says (**Observed**, 2026-11-25, Apple M6, macOS 27.2,
  `shark-flyby` Medium: windowed circle-high p50 16.7 ms, 60 fps, GPU 16.6 ms; in the Space p50 14.9 ms, 72 fps, GPU 13.9 ms; one run each).
  Whatever the screen (Retina or not, any size), the scene and the interface are drawn at 1920x1080 pixels with no upscaler and no
  anti-aliasing at every tier (`MetalUpscaling.FixedSize`), and the present stretches the picture to the screen with the nearest pixel, its
  aspect ratio kept, black bars where the screen's shape differs (`MetalContext.LetterboxPicture`; **Observed** only on a 16:9 screen, where there
  are none). `resolution` in result.json is that render size. Tried, not kept (**Observed**, 2026-11-25, same machine and scenario, 3840x2160
  screen, one run each): a layer whose drawable is 1920x1080 and which the compositor shows unscaled in the middle of the screen
  (`contentsGravity` center) gave the same frame times as the stretch (all-groups 64.5 and 65.6 fps, GPU p50 15.9 and 15.8 ms; circle-high 71 and
  72 fps, the Space's refresh cap lifted in both), so the full-screen stretch costs nothing measurable here. Tiers apply to the sliders and switches the Metal panel has (`MetalBenchmark.ApplyTier`); hardware `driver`
  is "Metal", `vramMb` the recommended working set, `rayQueries` hardware ray tracing (M3 and later, [render-gi](render-gi.md#metal)): an
  M1 or M2 exits 5 at Ultra and Extreme. There those tiers turn on the probe GI, Metal's only traced effect; the panel has none of their other
  traced switches. The GPU foliage cull is on (its default); the memory guard's budget is the game's default for the Mac. The Metal fingerprint
  differs from the Vulkan one (its own fixed settings, `BenchmarkSpec.Fingerprint(scenario, renderer)`; the Vulkan one is unchanged), and
  result.json names the `renderer`. `frame_ms` is bound by the display refresh only in a window, so use the Space for comparable numbers; the
  Metal columns are those of the [play benchmark](#play-benchmark) (`gpu_total`, no GPU stages).
- Scenarios (`BenchmarkSpec.Scenarios`; `--benchmark-list <file>` writes them with their groups and measured seconds):
  - `bases` (default): the whole play bench script on save `bench-bases-2026-10-27` (`--load` required). Groups: camera (idle, orbit,
    zoom, pan), streaming (travel, return), simulation (speed-x2 to loot), ui (panels, panels-warm), views (horizon, overview, flights: the first 6 player characters, twice each, 72 s).
  - `shark-flyby`: a new game at the default start and seed 0 (`--load` refused); the settle teleports the squad to Shark, puts the
    camera over it and lasts 15 s, held (120 s at most) while fewer than 50 residents are within 5000 units or their count rose by 5 in
    the last 5 s (a cold navmesh cache fills the town a minute or more late); then `circle-high` (30 s, one turn, boom 2000, pitch 0.7 rad), `circle-low` (25 s, boom 900, pitch 0.3), `pass`
    (20 s, 4000 units along +x through the centre, boom 300, pitch 0.15). Group `flight`.
  - `stress-base`: the play bench's camera and simulation segments (`PlayBenchScript.StressBaseTimeline`) on save `stress-base-2026-11-26`
    (`--load` required; a base of 163 player characters), in this order: settle, idle, orbit, zoom, pan, paths, fight, fight-on, speed-x2,
    speed-x5 (the fight goes on at x2 and x5). Groups: camera (idle, orbit, zoom, pan), simulation (paths to speed-x5).
    **Observed** (2026-11-29, Linux Debug build, `--headless`, Low, one run): exit 0, 114 s measured, the spawned fight engaged.
  - [`hub-spin`](#hub-spin) compares a fixed view with fast rotation at maximum zoom out in The Hub. Groups `idle` and `spin`.
  - `hub-to-bad-teeth`: a new game at the default start and seed 0; settles over The Hub then pans at Shift-pan speed (`3333.33` units/s) with maximum boom (`2000`), pitch `30°`, and full simulation speed (`x5`) towards Bad Teeth. Group `travel`.
  - Every scenario has `all` (every segment but settle); settle is never counted.
  - **Observed** (2026-11-23, RTX 4070, Linux, `--headless`, Medium and High): `bases` with all 62 player characters' flights measured
    about 1005 s (flights 744 s), hence the cap; `shark-flyby` measures 75 s, 108 s with loading, 198 s on a cold navmesh cache
    (the settle held to 63 s; its circles then ran within 3 fps of the warm run's). Runs of one scenario and tier gave the same fingerprint
    and applied hash; the applied hash differed between tiers.
- Save hash: SHA-256 of the manifest `<sha256>  ./<relative path>\n` per file, sorted by path (ordinal), as `sha256sum` prints it;
  `bench-bases-2026-10-27` is `ceb2fb18…dac4ff` (**Observed**: the release zip's 1448 files with `find | sort | sha256sum` and the game's check agree).
  `stress-base-2026-11-26` is `c672e73c…41cf97` (**Observed**: its 36 files with `find | sort | sha256sum` and the game's check agree).
- Exit codes: 0 done, 1 the script did not finish (no result.json), 2 bad options (a missing `--benchmark-out` or `--load`), 5 a tier that needs ray queries on a device without them (checked on the made device, before loading), 6 the save's hash
  is not the scenario's (checked before the window), 7 an unknown scenario.
- `--benchmark-probe <file> [--renderer metal]` writes the hardware record alone (`HardwareRecord`): cpu, threads, ramGb, gpu, driver, vramMb,
  rayQueries (the device offers the three ray query extensions, whatever the run enabled), os, kernel, osFamily; with `--renderer metal` the Mac's
  Metal device. `--benchmark-list` also names the `renderers` the build runs the benchmark on (a list without the key: Vulkan only).

`result.json` beside `frames.csv` and `summary.md` (`BenchmarkResult`): `schema` 1, `benchmarkVersion`, `fingerprint`, `renderer`, `applied`,
`tier`, `scenario`, `game` (`version`: the tag without `v`; `commit`: 8 characters), `save` (null without one), `resolution`, `startedAt`
(the script's start, UTC), `hardware`, and `groups`: per group `frames`, `seconds`, `avgFps`, `p50Ms`, `p99Ms`, `maxMs`, `over33Pct`,
`over100`, `slowWorldP99Ms`, `slowWorldMaxMs`, `vramPeakMb`, `sysmemPeakMb` and `stages` (p50 and p99 of every `cpu_*`/`gpu_*` column,
keys with `_` for `-` and no `_ms`). Read back from frames.csv: percentile = sorted value at index round(p/100·(n-1)), avgFps =
1000 / mean `frame_ms`, non-finite cells skipped.

Version and fingerprint: `BenchmarkSpec.Version` is bumped by hand when the workload changes (tiers, fixed settings, default settings,
a scenario's start, segments, groups or save, metrics), never for faster code. The fingerprint is SHA-256 of `BenchmarkSpec.CanonicalText`:
the version, metric text, the scenario (start, save and hash, segments with seconds,
groups), the renderer's fixed settings, the benchmark's `UserConfig` as compact JSON without the `[BenchmarkNeutral]` settings (ones the
benchmark overrides, Metal's, and ones no run reads: file bookkeeping, menus the script never opens, key bindings) and each tier's table values
and switches; nothing from the machine. So it is per scenario and renderer, and a version with two fingerprints for one of them is a missed bump.
A fingerprint that changed without the workload is retired in the service's `BenchFingerprints`, which maps submissions and stored sessions to its
replacement: version 1 builds up to 0.23.1 hashed every setting, so each release that added one had its own (**Verified**: all six recomputed from
the 0.23.1 text minus the added keys). `applied` is SHA-256 of the settings panel's sliders and
switches after the tier (`key=value\n`, sorted), which differs by device (ray queries, DLSS).

### Hub spin

```sh
MeitouClient --headless --benchmark extreme --benchmark-scenario hub-spin --benchmark-out /tmp/hub-spin
```

A new Wanderer game (seed 0) with the camera centred on The Hub at maximum distance (2000) and the starting pitch (30°).
After 15 s of unmeasured settle, `idle` holds yaw 0 for 10 s and `spin` turns 20 times in 30 s. The pivot, pitch and distance stay fixed.

In `summary.md`, compare the F12 GI row's p50, p99 and peak between segments on the render thread and GPU (GPU stages on Vulkan only).
The row sums `gi` and `lamp-shadows` per frame. Each stage also has its own peak. The table includes the peak frame's interval and
the next one because `frame_ms` includes the previous frame's tail. Estimate yaw in degrees from `frames.csv` as
`240 × (t − first spin t) mod 360`.

**Observed** (2026-12-24, Linux Release, Vulkan, RX 9070 XT, Extreme, headless 1920×1080, two runs): 39 of 40 turns had their
largest `gpu_gi` sample near yaw 213° (211–215°). Frame p99 rose from 9.2–9.6 ms stationary to 26.5–26.6 ms turning.

#### GI diagnostics

`MEITOU_GI_DIAG=1` with any play benchmark writes `gi-diag.csv` beside `frames.csv` (same `frame` index; `GiDiag` and `GiDiagText`
list the columns). Without it nothing is recorded and the other outputs are unchanged.

- Per frame: the drawn yaw and eye, the traced scene's commit cell, commit and origin shift, and the profiler's `gi` and `lamp-shadows`
  stages on both sides, kept apart.
- `cpu_*`: render-thread time of the GI's parts: the lamps, `GiScene.Update` and each of its steps, terrain requests and installs, the
  foliage gathering, lamp tiles, the sun volume, probes, traced sun, resolve, lamp shadows, character occlusion, reflections.
- `gpu_*` (Vulkan only): timestamp spans in the frame's own query pool, read a frame ring later without waiting: the scene's opening barrier,
  each update step, terrain barrier, builds and compacted copies, grass copies, refits and map, the top level's barrier and build, the closing
  barrier, lamp tiles, sun volume, probe barrier, trace and blend, traced sun rays and filter, radiance cache and its trace, resolve, reflections.
- Counts per terrain grid (requested, sampled, built, compacted, dropped), foliage block, mesh builds and copies, grass patches and builds, and the
  top level's instances, changed instances and refits; reasons for each terrain request and install, a foliage gathering, a grass gathering,
  the grass map and the top level's mode.
- An empty time was not measured (its part did not run or its timestamps never came back); an empty count is 0. Metal fills the shared CPU
  columns only.

Analyze benchmark outputs locally or remotely with [`tools/scripts/bench-analyze.py`](../tools/scripts/bench-analyze.py)
(`summary`, `compare`, `verify-gi`, `gi-spikes`, `inspect`; pass `--ssh <host>` to run it over SSH without remote temp files).

Detailed logs/screenshots belong outside the repository. Evidence for original-game claims
belongs with the corresponding research and its Verified/Observed/Unknown label.
