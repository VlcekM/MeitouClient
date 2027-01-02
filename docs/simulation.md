# Simulation

Engine contracts for `Meitou.Simulation`; game facts live in [game/](README.md#gameplay-research).
Source authority: `World*.cs`, `StandardSystems.cs` and each subsystem. Implementation choices
below do not claim original-game parity. Retain Verified/Observed/Unknown scopes in linked research.

## Time model

Control: 30 Hz real time, input/UI/camera continue while paused. The interface's own commands (selection, order toggles, run speed, job lists,
crafting/research queues, squads, inventory, shops, building and town settings, the Stop order and every order, [order queue](#order-queue)) apply between ticks while paused
(`World.ApplyPausedInterfaceCommands`); orders only set tasks, nobody moves or fights until the next tick. Of the camera views, one a frame, the queue keeps
only the last for a tick, so a pause does not pile them up (`CommandQueue.Enqueue`). A connected player's move
order (without Shift) replaces the move that player gave just before it, when that one still waits for the same tick and names the same characters (engine choice, not for
the host's own commands), so a fast clicker gives a server about one move a tick.
Simulation normally steps by 1/30 s of game time ([downshift](#server-scaling) under load).
It accumulates `min(realDt, 0.05)*speed` (the original's cap before the speed multiplier, slows below 20 fps, [game loop](game/game-loop.md#frame-clocks), **Verified**
`FUN_14082ac70`), speeds 0/1/2/5 (the 2 and 5 are Advanced settings, 1.5-4x and 5-20x in half steps). A safety budget of `ceil(2*speed)` ticks per frame stays above that cap (engine choice; a larger one let a heavy world snowball); excess is dropped and
`AchievedSpeed` reports it. Control ticks precede simulation ticks; a speed change applies
to the entire frame. `WorldSession` rejects unequal world/clock tick lengths, owns snapshots,
clocks, input and camera, and disposes systems/services. Of a frame's ticks only the last two publish
a snapshot (`RunTick(publish, views)`), the pair the host interpolates between; the earlier of them only its motion ([snapshots](#snapshots)). Advanced → Pause after loading (`PauseOnLoad`, on by default; in the game a loaded save runs at once, [game loop](game/game-loop.md)) pauses the speed after a menu load, import, `--load` or `--continue` (skipped on servers and automated benchmark, sweep or screenshot runs). Advanced → Pause while loading (`LoadingPause`, a Faithful / Meitou switch, Meitou and off by default) holds the world without touching the speed while the zones round the camera load, as the game does ([loading pause](game/game-loop.md#loading-pause)).

### Engine choices against the original's frame loop

**Verified** original behaviour (decompile), each a deliberate difference in Meitou; none changes code.
- **Character update budget** (`FUN_140786e30`, [game loop](game/game-loop.md)): the logic tick (slot 29, `FUN_1405ccd90`) runs for 8 characters a frame round robin; non-priority characters get the update (slot 28, `FUN_1405cf130`) for 6 a frame; the periodic update (slot 80, `FUN_1405d00b0`) goes to the 8 of the logic tick with the time accumulated since their last one (`+0xcc`); the rest only add the frame time to `+0xc8` while the in-view flag `+0x1a9` is clear (`FUN_1405c9f60`:151-152). Meitou steps every character every tick (timing granularity only), except movement XP, which keeps the periodic cadence, and the sneak XP, which pays `+0xc8` once a frame ([speed steps](#speed-steps)) ([character stats](game/character-stats.md#xp-below-a-float-step)). Animal growth (`FUN_1405cdf00`) is lumpy there, the total identical.
- **Medical clock** (`FUN_1405c7ae0`, `FUN_1405cfd90`, `FUN_1405c7d40`, `FUN_140652000`): not an engine choice, Meitou runs the original's clock: parts, blood, clotting and the KO timer get the character time its update budget adds up (`MedicalTimeBudget`, [character stats](game/character-stats.md#time)); hunger keeps game time.
- **Paused growth** (`FUN_140788a00` -> `FUN_140787230` -> `FUN_140786a40`): the character clock (dt x speed) is replaced by 0.01 when not above 0 and is not zeroed by pause; per paused frame one flagged character (`+0x1a9` or carried `+0x3d4`) still gets vfuncs 0xe0, 0xe8, 0x268, so an animal ages 0.01 game-s per rendered frame while paused. Meitou: nothing runs while paused (the host's frames do not reach the simulation; the difference is under a game minute of growth per real minute).
- **Zone linger timers** (`FUN_140a0b830`): the three timers (`+0x18`, `+0xc4`, `+0xc8`; defaults 4, 6, 5 s) count down with the real, capped, smoothed frame dt (`DAT_142133790`), independent of game speed. Meitou matches while running: `PopulationSystem.LingerSpeed` scales the lingers by the game speed. While paused the world runs no ticks, so its zones stay (the original's timers would run out, unloading zones nobody moves toward).
- **Birds**: a `BirdManager` thread of its own, kicked every frame with the real dt; Meitou flies flocks on the display's real time, outside the simulation: [birds](game/birds.md).

### Speed steps

**Engine choice.** `World.SpeedSteps` is 1 at 1x and headless, 2 at 2x, 5 at 5x (from `World.PhysicsSpeed`, set by the host before each tick). The staggered looks
take their period through `World.Every`, so each character looks as often per real second at every speed: Aggro's scan, the AI's think and package cadence,
TownDuty, Captive, Kidnap, Crime, FirstAid's auto look and the carry system's rescue, arm and scavenge. A period that also times something (Aggro's sightings,
the AI's away time) uses the stretched one. The body tick (`BodySystem.Act`) steps a character on its slot's turn with the ticks since its last step, unless
it is a player character, in combat, incapacitated or bleeding (those step every tick). At 5x reactions come later in game time, as in the original, whose
one update a frame covers frame time x speed ([game loop](game/game-loop.md#frame-clocks)). One frame of the original is the last of each `SpeedSteps`
ticks (`World.FrameTick`): the update budgets (`MedicalTimeBudget`: medical, sight and periodic turns, each medical turn the frame's time, the in-view
flags) run on it, so sightings, the top speed's delay and a server's periodic round take that many more ticks at speed, as frames do in the original; and an
XP gain the original pays once a frame pays there with the frame's time (`World.FrameSeconds`: operating, crossbows, turrets, engineering, the training
dummy, a meal's toughness, first aid, sneaking), so a high stat stops where the original's does at 30 fps at that speed
([XP below a float step](game/character-stats.md#xp-below-a-float-step)). 1x and the goldens are unchanged.

### Snapshots

`World.Publish` reuses its `CharacterSnapshot` objects (**engine choice**): one per slot in each of four sets, filled in place (every property, every
publish) into a set none of `Snapshot`, `PreviousSnapshot` and the one before them uses, so the shown pair stays untouched while ticks run ahead and publish twice. A
paused publish and loading keep `PreviousSnapshot`'s set out of the ring with it. Contract: a published snapshot's characters stay as they are until
two more snapshots are published; hold them across frames, not across ticks (the host's per-id index and the HUD's selection are rebuilt when the
snapshot object changes). `WorldSnapshot` itself is new on each publish. A set is filled again by the publish `World.SnapshotSets` (4) after its own, while
`World.PublishSerial` still counts the one before, so a replication send reads its capture's characters beside later ticks only while the counter is at most
`SnapshotSets - 2` past the capture's ([replication](replication.md#transport-and-fan-out), "Capture and encode").
Its outposts, speech bubbles and projectiles are the last publish's list (never changed once published) while unchanged (**engine choice**), so the
host's reference checks hold (the foliage towns are given again only when an outpost moves or changes hands).
A frame's second-to-last tick publishes a motion snapshot (**engine choice**, `World.MotionOf`): its characters and projectiles are the tick's, every
other view the last snapshot's, as the host reads nothing else of `PreviousSnapshot` (its per-id index, the turrets' angles, the bolts, the splashes'
tick). **Observed** (play bench, `bench-bases-2026-10-27`, ~270-290 characters, two interleaved pairs, 2026-11-19; with the 64-slot chunks of
[threading](#threading)): the publish 3.7-4.3 -> 1.9-2.1 ms a frame in speed-x5 and paths, 2.0-2.4 -> 1.2-1.4 ms a tick at 1x (its characters
1.1-1.5 -> 0.45-0.6).
Machine views (**Observed** in `MachineViewCache`). When a machine is due, the publish compares its snapshot values (numbers by bits,
strings and data records by reference, each stored item's fields); an unchanged machine keeps its snapshot and item views, and `Machines` and
`MachinesVersion` change when the views, membership or zones change. Machine and building lists share unchanged blocks of 256 entries
(`BlockList`). Only the machines whose windows the host shows
(`PlayerState.ShownMachines`, set by `ProductionWindows`; a change while paused publishes again) get `Storage` with its items, compared item by
item; every other machine's `Storage` is null and its storage is compared and shown by `StorageSize` and `StorageEmpty` alone, so its items are
never walked. `Machines.Worked` counts the ticks the machines work, which the smiths and
research views (they also read characters) refresh on.
Smith and craft views (**engine choice**): `SmithViewCache` keeps a bench's `CraftSmithView` while its machine, smith, name, effective level (by bits),
penalty and queued options are unchanged, and the map while every bench's is. `CraftOptionsCache` keeps one option list per bench record (shared by
its benches) until research replaces `UnlockedCrafts`, and the site map, which holds the stations the faction lists (`CraftStationsView`), until their machines
(compared by reference, in order) change.

Viewer (**engine choice**): the publish builds the snapshot for a viewer, a `PlayerState` over any seat (`PlayerRoster.ViewOf(seat)`; `World.Player` for the
host's own publish), and every read of the player in it, in the systems' publish helpers too, reads that viewer. A character is filled public members first, then
its faction's and its seat's; a world snapshot is the public views with the faction's and the seat's put on top (`WorldSnapshot.WithViewer`). What a server hands
each seat is [replication](replication.md#snapshot-members) (`World.PublishedParts`); the single player's snapshot has the same values as before the split
(**Verified** by digesting every member of the first player's snapshot every 50 ticks of a headless run from a mid-game save, before and after, with and without
a founded clan: equal). The per-faction caches of the production views (research, craft options, craft stations, owned towns, the owned buildings) hold one entry
per human faction. A server's world keeps the machines' view cache for views with no storage shown and each shown storage's view in a second cache per
machine (`Machine.ShownView`), put on top for the seats that show it.

Item grids (**engine choice**, `World.GridShown`): of the selection, the first by slot (the inventory window's default), the lead and the selected
loot or container opener get a `CharacterSnapshot.ItemGrid`. The open loot's body, the trade's held customer and characters with pinned windows
(`ShowInventoryCommand`) also get grids. A newly shown character has its grid in the same publish, paused too.
`PlayerState.AllSelectedGrids` (set each frame by the host while the TCP control channel, `--exec` or the console is active) publishes every selected
one's, as the agent's orders read the whole selection.

### Tick ahead

The game can run the next ticks on their own thread (`WorldSession.BeginTickAhead`, thread `Meitou.Tick`) during the world draw (`WorldFrame.Draw`, after
`DrawWorld`'s host prefix), and joins them right after (`EndTickAhead`), so the frame costs about the slower of the two instead of their sum. A batch runs as many ticks as a frame has owed
lately (smoothed continuous owed ticks plus `Simulation.Alpha`, rounded down after adding 0.08; at least 1, at most the frame budget), so at 2x, 3x and 5x a frame's ticks overlap the draw instead of adding to it; only its
last two publish. The ticks are ahead of the clock: they count as the next ones owed (`AdvanceSimulation` takes them, then runs the rest), and the game
clock moves as each falls due. No new batch starts until the last is due; until then `CurrentSnapshot`/`PreviousSnapshot` hold the pair from before them, so the picture is where it was; `ShownTick` is the world tick on
screen. Between `BeginTickAhead` and `EndTickAhead` nothing may touch the `World`: the renderer's host callbacks (`Source`, `PoseClock`) read only
the session's snapshots, and the world reads the renderer only through the weather source (a reference and a float per region). Consequences
(**engine choice**): a command lands a batch later (one tick, 33 ms, at 1x; about a frame's ticks at 5x); blood marks and sounds come out with the tick, up to a batch before it
shows; a pause with ticks ahead takes them at once (the picture jumps, then the paused interface's republished snapshots show); a save takes them first
(`SettleAhead`); `ReplaceWorld` drops them. Display → World tick alongside drawing (`TickAhead`): Faithful never (the world, then the draw); Meitou (when busy) once
a tick takes 4 ms (`WorldSession.TickMs`, smoothed over about ten ticks, times the game speed above 1x) until it is under 2 ms (a tick ahead is slower, sharing the cores); Always (the default)
every frame. Off whatever the setting in stills, the duel, recorded flights and the play benchmark (their ticks stay in step with the frame).
F12's `tick ahead` row is its wall time; `outside ticks` leaves it out.

The game speed is an input of one system: the ragdoll physics steps in real time (`World.PhysicsSpeed`, set by `WorldSession` before each tick, 1 without a clock; not hashed, not saved;
[ragdolls](game/ragdolls.md)), so a ragdoll's outcome, and the position of a body that follows it, differs between speeds, as in the original. Runs at one speed, headless runs and the goldens are unaffected.

**Verified** original clock: 1200/11 seconds per game hour ([game-loop.md](game/game-loop.md)).
`BodySystem.HoursPerTick=11/36000` (of a `World.ClockTick`); the medical tick takes `TickSeconds` plus the update budget's turns (`MedicalTimeBudget`, [character-stats](game/character-stats.md#time)). Population and assets split: **simulation = original**: a town site unloads with its zones (`TownUnloadGraceSeconds` = 0; the zones lapse 4-6 s after the camera / player timers, [character-stats](game/character-stats.md#time)), and its squads become pinned platoons; wild sites and roaming squads keep an engine-choice grace on game time (60 s, 10 s). **Asset cache = Meitou engine choice**: a left zone's navmesh stays loaded 120 s (real time, at most 60 left zones, oldest dropped first; then the disk cache; a zone asked for now is never dropped nor counted, #1646), so a return does not rebuild; render assets follow the camera, not the sim zones. **Observed** (Release, a game at The Hub): a town's unload costs ~0.02 ms, a second spawn of a town 0.06-12 ms, the first spawn of a town with 8 squads 65 ms (JIT included).
`RequestedPause` is independent of remembered nonzero speed. Render previous/current states
with simulation alpha; camera uses control alpha. Positions are float world coordinates;
rendering is camera-relative.

### Far cadence

**Engine choice** (`WorldSettings.FarTickPeriod`, the game 4; 1 in tests, goldens and headless worlds without a `World.ViewPosition`, where nothing changes).
Each tick, after the grid (serial, from the last tick's positions), every character is near or far: near when within `World.NearRadius` of the camera eye (8000 without a host; the game's host sets
the character renderer's draw distance plus its reach margin of 2000 at each tick's start (`WorldSession.NearReach`), so every drawn character steps every
tick: the NPC View Range of the install's `settings.cfg`, 3250 without one, then wherever its slider is moved; in a `--no-gpu` run, without a renderer, the reach it would have at that View Range. A
gigantic race, drawn 7 times further, has its own radius, `World.GiganticNearRadius`, the draw distance times 7 plus the margin), a player character the player leads, or
within `World.PlayerNearRadius` (1500) of one (the "within" tests are one lookup in a grid of the discs, `ProximityGrid`: cells as wide as the largest radius, a point checks its cell and the eight round it, so it answers exactly what a scan of every led character would, and a point with no disc near is turned away by one lookup). A player squad the player does not lead (`Squad.Independent`) or a code mod put to sleep (`Squad.Dormant`)

within `World.PlayerNearRadius` (1500) of one. A player squad the player does not lead (`Squad.Independent`) or put to sleep (`Squad.Dormant`: a code mod's, or on a server a faction no seat plays, [server scaling](#server-scaling))
counts as NPCs do; a sleeping one also gets no far step, so away from the camera and the led characters it stands still, and it asks for no zones round it. A far character steps once in `FarTickPeriod` ticks, on its slot's turn (`(Tick + slot) % period`), and its step covers the
ticks since its last (`World.StepTicks`, at most the period), so one that crosses the boundary loses no time. The pass (`CadenceSteps`) writes each slot's tier into
a byte column and takes the steps from it 64 slots at a time: a vector compare per tier gives the tier's slots as a bit mask (`ColumnBits`), the turn test is one mask
per period, and the two combined are the slots that step, the masks' bit counts the tier and skipped counts; the steps are those of the per-slot test. `World.Steps(slot)` is honoured by the parallel
per-character loops (AI think, movement think and move, combat body step, act and approach, first aid, body, animation), the ragdoll setup loop (a moving ragdoll steps
every tick: its pins follow the animation), the sight map's place probes and the decisions pass; their `dt` for a far character is `World.StepSeconds` where it
integrates time (movement, animation, the ranged timers, the body's medical step), while combat's tick timers (ready, stun, get-up ticks) stay absolute ticks, so a
far fighter acts on them at its next step. The serial per-character passes honour it too (the carry act-outs, the aggro chase bookkeeping, the pursuit schedule).
A sweep with its own cadence tests `World.Turn(slot, every)` (the slot's turn fell within the ticks its step covers), not `slot % every == phase`: a cadence that
shares a factor with the period starves slots (30 and 15 against 4: half the far slots never coincide), and the turn rule keeps a far character's sweep rate, so the
spread sweeps (AI think, aggro look, first aid, crime, captive, town duty, kidnap, scavenge) cost the same, on the step tick. A whole-system periodic job of the slow world (population check, flee, trade, arrest spotting, errands, rescue look, carry and slaver restore, AI packages, smell, feed, lock rounds, bash check, roaming) runs on its own phase of its period (`World.Beat`, phases in `TickPhases`; engine choice), so the 15, 20, 30 and 60-tick jobs do not all land on every 60th tick (roaming runs inside the population check, so it takes its phase). A tick's publish gives a character the
cadence skipped the last publish's snapshot object again (`WorldPublish.Fresh`: a buffer fills only an object no other buffer of the ring shows, as the render
thread may be reading it; a paused or loading publish fills everyone). Outside the busy server tiers, `NearRadius` must cover the renderer's reach, else a drawn character moves at
7.5 Hz. Known edge: a near fighter against a far one has an
opponent that reacts up to the period late (not on a server: [Server scaling](#server-scaling) keeps both near). **Observed** (headless flight probe, ~1,150 loaded, 470-590 skipped a tick): the publish 0.8-1.0 -> 0.6-0.7 ms a
tick; the spread sweeps unchanged (their cost is per tick: town duty's scan of every slot, first aid's treated list); the ragdoll system is 0.6-2.9 ms of the
slow world's 1.5-4.9 (its physics step 0.4-0.5 ms with one moving ragdoll, its setup 50-70 us a moving whole body). Numbers: [bench](bench.md) "character flights".

### Server scaling

**Engine** (not in the original): `WorldSettings.Server` (`ServerScaling`, set by `--server`) is how a dedicated server's world scales to many players.
It is null in a single player's game, whose state hash and saves it leaves unchanged.
`SendRate` (default 15) is the target number of updates per real second at every game speed ([replication](replication.md#transport-and-fan-out)).

**Sustained load** (**Observed** in `ServerWorkload`, `WorldSession` and `HeadlessGameLoop`). Local **Simulation downshift** and automatic
server [Slowshift](dedicated-server.md#server-config) step from 30 to 15 to 10 Hz. Local play measures simulation work. Dedicated servers
include capture and exclude the frame limiter. At reduced rates the frame time cap scales with tick length. At 1x the loop runs at most
one tick per frame and keeps up to three owed ticks (`SimulationClock.MaxBacklog`). A dedicated server sleeps only until the next tick is due.
**Verified** in a crowded no-GPU session at the Hub. Under load at 20x the clock stepped from 30 to 15 to 10 Hz and recovered
through 15 to 30 Hz at 1x. At 10 Hz, 200 manual steps advanced the clock 11 game minutes, the same as 600 steps after reloading at 30 Hz.

Tick numbers still advance by one, so fixed tick counts cover more game time at reduced rates.
`World.ClockTick` advances by two at 15 Hz or three at 10 Hz. Ages and deadlines in game hours therefore keep their duration for
corpses, bounties, shop restocks, the healing of stored squads, town and nest pools, a limb held in a mouth and status effects.
With Slowshift off, the server keeps 30 Hz and only routine NPC decisions, town, captive and loot searches count their periods at 15 Hz
(`ThinkTurn`, `RoutineTurn`). In both modes a pending NPC replan gets a step at the next classification, regardless of distance.
The captive search consumes the commitment-end signal once, even when the next decision is several ticks away.

**Observed** in `ServerWorkload.Track`. Each faster rate has its own recovery threshold, normally 80% of its budget.
If overload returns before three consecutive seconds within budget, retrying that rate requires work below 80% of the cost
at the last attempt. A stable return or a new world resets the threshold.

**Work spread over ticks** (engine choice, server only). Each machine steps every fourth tick with the time of four, a quarter of them a tick
(`ProductionSystem.ServerMachineTicks`). **Observed** in `ProductionSystem.Power`. Servers check machine state every four ticks and cache unframed NPC output
for sixteen. Towns rotate over at most thirty ticks. Unchanged generation, draws, battery rates and starting mode reuse the installed grants.
Fuel and flowing batteries advance every tick. Idle banks wake on edits, membership, ownership or research changes.
Occupied skeleton beds and racks restore their operator counts after each reset.
**Observed** in `MachineRegistry.MakeServerViews`. With fixed places the server visits one quarter of machines per publish, plus those worked
this tick or last. Operator changes update these marks directly. A repeated publish, shown storage or mod text source checks all machines.
**Observed** in `WorkSiteViews` and `SiteSnapshots`. The server gathers work sites every six ticks. After site-specific updates it checks those sites
and one sixteenth of the rest per update. A registry change or a repeated publish with changes checks all sites.
Each squad's board, new minds and held seats are looked at every fourth tick (`AiSystem.ServerSquadTurns`), an NPC gunner's post too (`TurretManning.KeepsGun`).
A worker standing at its machine is taken to be there for 16 ticks (`ServerAtSiteTicks`). The walk over every building for the plots held in others' outposts
takes 15 publishes (`PlotOutposts`). Sleepers are put back on their bed every fourth tick (`ServerBedTurns`), and who has to leave a shut building is
looked at over the 30 ticks of a round (`LeaveSweep`). A selected character's stat lines and tooltips are made again every 10 ticks, its blood and food each publish (`World.HudOf`).
The views that list or count over the whole world are made again every 4 to 30 ticks (`SlowView`: containers, smiths, shops, shop signs, map figures;
`FactionViewCache`, `WorkSiteViews`, `OwnedTownViews`), and one outpost in 15 has its level checked at each publish (`OutpostViews`).
**Observed** in `OutpostLevels`. Counts are reused until a site in the old or new town changes. Edits to a parent used for town membership,
record changes and a gap in the site journal invalidate all counts. Placed towns keep their own recalculation rules.
One wild site starts loading a tick (`SpreadsWildStarts`), those started within a second share the counts of the population's squads (`SharedCountSeconds`),
and at most one town is registered for a human faction's house a population check (`RegisterHumanHouses`). A town's rooms and lamps are worked out on the
population's build thread (`ISightSource.Prepare`) before it is registered. During incremental activation the spawn preamble follows on a later tick.
The navmesh queue is ranked at most every 0.1 s (`NavBuildQueue.ServerRankSeconds`).
A tick published again, after a command in a paused game, remakes all of these (`World.RepeatedPublish`).

**Observed** in `SiteChanges`. Locks, turrets, machines and sight consume structural building changes independently in registry order.
A new registry, missed journal entries or an unlocalized rebuild require a full refresh. Progress-only touches remain separate.
**Observed** in `MachineNeighborhood`. Unrelated building edits leave machine searches intact. A move, a tenant or source change,
or an edit to a machine site rebuilds the affected search index on demand.
**Observed** in `WorkSurfaces`. A fixed work point and reference height reuse the loaded mesh's surface answer per thread.
An off-surface height may use an adjacent mesh, so it expires on any navigation world change. Worker reach and height limits stay live.

**Observed** in `NavBackgroundBudget` and `NavStreamer`. At 82.5% of the dedicated server's step budget, distant automatic builds run serially.
Player zones with a live mesh use half the usual automatic rebuild workers (minimum one). Missing player meshes retain priority.
Pre-baking allows one outstanding zone and one submission per second. Stale cache refreshes wait four seconds between starts.
After the first gate labels, changes coalesce for five extra seconds. A refresh takes an 8 ms break between searches after at least
24 ms of work. Breaks count toward the idle interval before the next pass. Below 75% or on pause the restrictions lift.

**Lookups that do not grow with the world** (both modes, same answers). A finder that only takes what stands in its character's town walks that town's
containers, cages, stores and machines (`TownAreaIndex`, emptied when one is added, removed or moved). A wall's pieces are indexed by wall
(`BuildingRegistry.PiecesOf`), and a tick's path requests go to the path threads together (`PathService.BeginBatch`).
**Observed** in `FixtureRegistry.CagesBySite`. Wardens and captive searches share the town's cage list in registration order.
Medic searches collect cage owners once per round. Serial retries read live ownership.

**Busy server tiers** (**Observed** in `CadenceZones.BusyTier`, `CadenceSteps`). With distant stepping enabled, both overload modes use these tiers.
First match wins. Each step covers elapsed ticks. Moving into contact or combat takes effect on the next classification.
The admin counts use the same dormant marks and periods as the tick schedule.

| 30 Hz ticks | 15 Hz ticks | 10 Hz ticks | Characters |
| ---: | ---: | ---: | --- |
| 1 | 1 | 1 | Active players, fighters and targets, carriers and passengers, direct interaction partners and anyone within 150 units of a led character |
| 30 | 15 | 10 | Stationary NPC in bed |
| 3 | 2 | 1 | Moving or pathing NPC within 1,500 units of a led character |
| 10 | 5 | 3 | Stationary NPC idle or operating a machine with no path inside a loaded town |
| 6 | 3 | 2 | Other NPC in camera reach or within 1,500 units of a led character |
| 15 | 8 | 5 | Remaining middle tier |
| 30 | 15 | 10 | Remaining far tier |

Sleeping player squads retain their normal wake rule. Configured distant periods longer than the busy minimum survive, capped at 255.
A period of one disables skipping for that distant tier. The [replica](replication.md#responsiveness) smooths short movement gaps.
The shared zone stream reuses skipped characters. At 30 logical ticks/s the moving and visible tiers can change at 10 and 5 Hz respectively,
subject to the send rate. Machine production still runs on the world clock. With Slowshift off under sustained load, asynchronous wilderness builds start at
most two sites per tick in site order (`StartWildBuilds`), with each population check replacing the pending list from the active zones.

**Path requests** (`PathService`, `PathQueue`; `ServerScaling.PathThreads`, `PathRequestsPerSeatPerTick`): both singleplayer (2-4 any-request threads,
unlimited per tick) and servers queue requests per owner (`MovementSystem.PathOwner`: on a server, each seat and one shared NPC bucket; in singleplayer,
direct player orders, other player characters and NPCs) and drop stale queued requests in place without spending the owner's turn. Short-only threads
take short requests (straight distance up to 1000, so a fighter's way to its target or a follower's to its slot); any-request threads prefer short
requests but take a long one after `PathQueue.NearBurst` (2) consecutive short ones while long requests wait, so sustained short traffic cannot starve
long routes.
The owners' turns go round in the order they first asked, one request a turn, so a seat that orders 30 characters across the continent has one long
search running per turn, not 30 in a row; within an owner and lane the order is first-in-first-out. A seat has at most `PathRequestsPerSeatPerTick`
(default 16) requests taken up per tick: the others wait in the seat's own queue, short ones released first, in order, at the start of the next tick
(`PathService.BeginTick`, called by `MovementSystem.Schedule`); one a character has replaced meanwhile is dropped when its turn comes without using the
limit, none is dropped otherwise. `PathThreads` (default half the cores, 4 to 12, never above the cores) threads take any request, and a quarter of that,
at least one, take only short ones (`PathService.NearOnlyThreads`). The threads start at the world's first tick (`BeginTick`), when the world's settings
are known. Determinism is the rule above, unchanged: the queue, the limit and the owners' turns only decide when a search runs, never how its answer
enters, and a synchronous server world answers inside `Submit` with no queue, so its state hash is the same as before. **Observed** (headless probe, 12
cores, async paths with a search made to take 5 ms + 0.03 ms a unit, ticks paced at 30 Hz, 60 clan seats of one character each and one seat given 30,
whose 30 characters are ordered 8,000-9,000 units away at once while 4 seats order 2,500 away and 26 seats 300 away every 10 ticks for 150 ticks;
latency is from the order to the end of the search, two runs each, old FIFO then 6+1 threads and K 16, then the old 3+1 threads with the new queue):
a short order's median was 183 / 163 ms, p95 359 / 249 ms, max 422 / 316 ms; 133 / 132, 251 / 249, 294 / 295; 153 / 156, 282 / 259, 324 / 337. A
2,500-unit order of another seat: FIFO answered 47 and 22 of 60, the rest replaced by the next order before a thread reached them (median 289 / 262 ms); the
new queue answered all 60 (median 128 / 207 ms, p95 366 / 369 ms), with 3+1 threads 59 (median 345 / 327 ms). The 30 far orders took median 1.7 / 1.8 s, max
3.0 / 3.1 s on FIFO, 0.98 s and 1.9 s on 6+1 threads, 2.7 / 3.3 s and 6.1 / 5.1 s on 3+1 threads (the other seats' searches are now done in between). With the 30
characters ordered 800 away (the short lane itself flooded): short median 151 / 149 ms, p95 197 / 194 ms on FIFO, 112 / 110 and 153 / 154 on the new queue.
The short orders were not starved on FIFO either (the short lane and its own thread already existed), so the gain there is small: the queue's effect is on the
long and medium requests of the other seats.

**Far cadence tiers** (`ServerScaling.MidRadius`, `MidTicks`, `FarTicks`; **Engine**, not in the original): with `Settings.Server` set the cadence runs without a
`World.ViewPosition` and normally has three tiers instead of near and far (`WorldSettings.FarTickPeriod` is not read). **Near**, every tick: a led character of any human
faction, anyone within `World.PlayerNearRadius` of one, anyone within `World.NearRadius` (`GiganticNearRadius` for a gigantic race) of a view, and anyone in a
fight or fought (`CharacterCold.InCombat`, or a target in the combat system's state from the last tick, so a fighter and its opponent both step at full rate; a manned turret's gunner and its target count too).
A view is `World.ViewPosition` and each seat's `PlayerSeat.ViewPosition` (set by the network layer, any thread; an input like `ViewPosition`: not hashed, not saved;
read once a tick into `SeatEyes`, which the in-view flag reads too: [game loop](game/game-loop.md#update-time-off-screen)).
**Middle**, once in `MidTicks` ticks (default 3, 10 Hz at the 30 Hz tick): within `MidRadius` (4000) of a led character, or inside the radius (`TownSite.Radius`) of
a loaded town (`SiteStatus.Loaded`). **Far**, once in `FarTicks` ticks (default 8, 3.75 Hz): everyone else. Tiers use the same machinery as the single player's
cadence (`World.StepTicks`, `World.Turn`, the slot's turn `(Tick + slot) % period`), so every system that honours the far cadence honours the tiers; a step
covers the ticks since the last, normally at most the far period plus the middle one less a tick (a far character promoted to middle just before its far turn waits for its next middle turn), so a character promoted from far to middle or near loses no time. A sleeping squad's member gets no turn as before.
Periods of 1 or less in both turn the tiers off; the settings are at most 255 ticks. The zones are gathered once a tick (serial) from the last tick's state in
`CadenceZones`. **Observed** (probe bench, 20 clan seats each in its own town, 6 threads, 600 ticks after 32, ~175 characters, shared machine): on average 77 near, 28 middle, 75 far.
Ms a tick, tiers on against `MidTicks = FarTicks = 1`, back to back (every run): off 13.8, 13.1, 24.2, 23.0, 14.1, 14.7, 14.5 against on 12.7, 14.8, 22.7, 13.0, 12.6,
12.7, 31.9, 16.2, 27.0, 13.1: within the noise, no gain measured at this size. A view on the fixture start (300 ticks, ~210 characters) turned 74 near, 22 middle, 72 far
into 116, 14, 38: a seat's view is honoured. The default far period of 8 is twice the longest step the single player's cadence makes (4); the bench ran it without a fault.

**Cores, status towns, ragdoll limbs** (engine choice). *Threads*: `ServerScaling.Threads` (default none) is the simulation thread count; without it a
server takes all cores but `ReservedCores` (2), at most `MaxAutoThreads` (16), at least 1 (`ThreadsFor`); a single player's game keeps half the cores, 1 to 8. The user
config's `simThreads` still wins. The worker pool, the partitions (`Threads x PartitionsPerThread` buffers, at least `MinPartitionSize` awake slots each) and the
ragdoll dispatcher take any count, and the result never depends on it. **Observed** (shared 12-core machine at load 11-21, 100 players, 3,000 added bare
characters, 200 ticks, Debug): 6 threads 27.8 and 57.2 ms a tick, 10 threads 46.2 and 59.8 ms, too noisy to rank them; the 16 cap is a ceiling, not a measurement.
*Status towns*: the largest cost of a loaded server's slow world was `ArrestSystem.UpdateStatusTowns` (every 15 ticks, every character): `StatusTownAt` asks of
each town whether a human plays its faction, and `PlayerRoster.Of` scanned all factions, so a clan per player made it players x towns x characters. Two exact
speed-ups, for every world: `Of` reads a dictionary by faction index once a roster passes 8 factions (`PlayerRoster.Reindex`, remade when a faction is added or
moves; the first of two equal indexes wins, as the scan did), and the nearest town of the player's side looks only at the towns a human faction owns
(`PopulationData.PlacedSitesOwnedBy`, remade when a town's faction or the roster changes; the same towns in the same order, ties to the lowest index).
**Verified**: the probe's state hash every 100 ticks is the same before and after at 20 players (600 ticks) and at 100 players with 3,000 added characters (300
ticks), and the single-player and clan probes' hashes, part hashes and re-saved files are unchanged. **Observed** (fixture save, 20 players on 6 threads, 600
ticks, Debug, two runs each, before / after): average 17.9 and 17.0 -> 9.9 and 10.0 ms a tick, worst 88.6 and 63.9 -> 32.6 and 32.9; the slow world 3.9 and
3.7 -> 2.0 and 2.0 ms, Arrest's 1.2 and 1.0 -> 0.17, the schedule phase 4.5 and 4.1 -> 0.75 (`Of` is asked all through the AI). With 100 players and about 300
characters: the schedule 29.8 -> 5.8 ms, `UpdateStatusTowns` 3.9 -> 0.8. With 20,000 added bare characters (Release, one run each): the slow world 40.0 -> 19.6
ms, Arrest's 24.5 -> 6.6.
*Slot sweeps*: the per-slot sweeps of the slow world keep no active sets. Each tests state on the character's cold record that many places write (a task, a
request flag, a fleeing or picking-lock flag), so an active set would have to see every writer, and one it misses changes a result. A sweep whose first test is a
value kept as a table column ([World model](#world-model): the player, fleeing, a mind, slave state 1, a kidnap victim, a lock pick, forcing, bash, door job,
door walk, shackle job or ground pick-up) walks that column instead (`CharacterTable.Slots`): the slot after the last one given is tested first (a column most
slots hold the value of, the minds, costs a byte a slot), past one that does not hold it a vector compare finds the next that does, 64 slots a step, and the
sweep's own tests then run on that slot as before. The walk reads the column again from the slot after the last one it gave, and the high-water mark with it,
so a body that changes a later slot's value or adds a character sees the slots a full scan would. A `SlotFinder` whose test first asks for such a
flag reads the column on the calling thread and tests only its hits (on the workers once they make `World.ParallelFromJobs` blocks). The cadence's fight marks and
the sight map's light read the in-combat and player bytes instead of the records. Sweeps that test the task, the medical state, a faction or a squad first still
scan every slot.
*Ragdoll limbs*: a server has no camera, so `RagdollSystem.LimbReach` (300, 330 once dangling) is measured from the nearest living character of a human faction
(`LimbAnchors`, a grid of those positions made once a tick, on the first limb that asks; `PlayerRoster.IsHumanSide`) instead of `World.ViewPosition`, which a
server ignores here. A crippled limb of a character not near one follows the animation and has no Bepu body, as in play far from the camera; with no human
character in the world none dangles. The server keeps every whole-body and carried ragdoll (the root's position, water and carriers are unchanged) and the limb
bodies near a player; only far limbs, a pose only a client draws, are dropped. With the root proxy (`ServerScaling.RootProxy`, on by default; [Ragdolls](#ragdolls)) the server keeps no limb or carried body at all: each whole-body ragdoll is a single point, and limbs and a carried body's swing are what a replica runs, so this cull is only for `--ragdoll-proxy off`. **Observed** (ragdoll probe on open ground with the install's rigs: 47 non-player characters with a crippled arm, 44 within 300 of the player squad, 120 ticks,
Debug; the ragdoll system's look, setup, step and poses a tick): without the cull 47 limb ragdolls moving, 3.3 ms (4.5 with the squad moved 650 away); on a server
with the squad beside them 44 moving, 3.1 ms; with the squad moved 650 away 0 moving, 0.6 ms.

**Anchors, caps and sleepers** (**Engine**; `ZoneAnchors`, `SeatCameras`, `OfflineSleepers`; settings on `ServerScaling`). *Anchors:* the population already asks for the box
(`ZoneActivation.Box`) round every character of every human faction (`CharacterCold.IsPlayer`), clans included and whether or not seat 0 has characters, so
towns, wild sites, roamers and the navmesh load round each of them with no camera; a server's look asks once for each distinct area (`ZoneAnchors`), a
platoon of a sleeping faction asks for none, and a squad that sleeps (`Squad.Dormant`) asks for none. A `FocusCommand` carries its seat, and a server keeps each seat's last focus
(`SeatCameras`; `PopulationSystem.Focus` and the seat-0-only readers are seat 0's alone). A seat's camera counts only within `CameraLeash` (default 2250, the original's own
pull-in reach, `FUN_1406ae990`) of a character of that seat's own faction: it then asks for the 3 x 3 block round its centre zone (a centre per seat, recentred as the
original's, `ZoneActivation.Recentres`) and the sector under it is neither refilled nor given a nest top-up within 35 units of it (`InView`, `FocusBlocksNest`: every counting
camera, where a single player's world has one); beyond the leash it loads and spawns nothing. Each seat's own focus (`PopulationSystem.FocusOf`, or `ViewPosition` before the first focus) also drives its dialogue camera range, build-mode town level recalculation (`BuildModeClosed`), town discovery focus viewers, campaign announcement camera checks and cuts (`AnnouncementCuts`), and faction research bench proximity (`ProductionSystem.FactionFocusZones`). `--server` switches the loading pause off (one camera's load must not hold the world).
*Host:* `NavStreamer` loads the navmesh for `PopulationSystem.ActiveZones` and the building collision follows the requested zones (`HoldZones`), so the zones of every anchor load with no
second set; a load of a save with `--server` also waits for the navmesh round every human faction's characters (the player's and the clans'), not the first one's.
*Caps:* in Clans mode a human faction holds at most `CharactersPerPlayer` (10 by default, `--characters-per-player`) characters per distinct human member in the faction (at least one, seat 0 excluded, offline bound members included via `PlayerRoster.HumanMembersOf`); in Co-op mode the shared faction's total character limit is `CoopMaxFactionSize` (30, `--coop-faction-size`). On a server in both Clans and Co-op modes each player squad holds at most `CoopMaxSquadSize` (20, `--coop-squad-size`) members and a human faction creates at most `CoopMaxSquads` (10, `--coop-max-squads`) squads; those two names are kept for API and protocol compatibility (`ServerScaling.CoopMaxSquadSize`, `CoopMaxSquads`), which apply in both modes. All server caps are independent of singleplayer Advanced sliders (`SquadManagement.HeadCap`, `SquadSizeCap`, `MaxSquadsCap`). Clients read the server's caps from `WorldRules` (protocol 55; `SquadPanel.FactionHeadCap`, `SquadPanel.SquadSizeCap`) and each faction's member/head/squad counts from `HumanFactionView` (protocol 69). Enforced at: the recruit dialogue (`DialogueSystem.Recruit`, `IsRecruitable`, `ExtraSquadAtTheCap`), buying animals (`CharacterTrading.BuyAnimals`), clan moves (`ClanMembership`), squad creation/moves (`SquadManagement`) and a code mod's
`SpawnIntoPlayerSquad` / `JoinPlayerSquad` (`PlayerSquadFull`, now the squad's own faction's count, and the join goes to the squad's own faction). Not capped: the debug menu's recruit,
a mod's spawn with `IgnoreCaps`, the start squads of `StartClan` and the characters `FoundClanCommand` moves between factions. *Sleepers:* a human faction no seat plays (a loaded
clan nobody has taken up again), or whose every seat is `PlayerSeat.Away` (the replication hub sets it when the seat's client disconnects, [replication](replication.md#transport-and-fan-out); no path removes a seat), is put to sleep after `OfflineSleepSeconds` (300 game seconds; 0 turns it off): each squad
of it becomes `Dormant` with `DormantOwner` `meitou:server-sleep`, so its zones are not asked for and, once nobody else's box covers them, its characters are not stepped; a `SeatJoinCommand` that seats the faction wakes it at once,
and a squad a mod put to sleep stays that mod's. A load wakes them (`DropUnownedDormant`: no mod runs under that name) and the time starts again.
**Observed** (headless probe on a mid-game save, 20 clan seats each moved to a different town, 6 threads, 600 ticks, `FarTickPeriod` 4; the machine was loaded, so ms per tick
only compare within a pair): 23 towns and 59 zones loaded and about 2,300 characters alive with no camera but seat 0's, the same before and after the merged boxes (the
character count is the same: the population already followed every human faction; only a bench that stamps the seat on its teleports, as `DebugTeleport` of another seat's characters
needs, shows it); 10 of 20 seats' cameras inside the leash and 10 beyond it: 124 zones, 28 towns and about 2,900 characters, against
59, 23 and 2,372 before (the last focus sent won); a seatless clan with 5 s of sleep: its squad `Dormant` and its zone and town released (62 to 59 zones, 24 to 23 towns) once no awake
human stood in them. Headless `--server --load` of the same save with `seat-join --clan`: the clan, about 80 km from the host, had its zones' navmesh loaded (307 faces round it)
and the town's NPCs around it in `world`. ms per tick, 20 seats, 6 threads, before / after: 318 and 175 / 197 and 213 (no cameras), 306 and 273 / 181 and 203 (cameras: 22 % more
characters).

<a id="logging-off"></a>**Logging off** (**Engine**, a server's world; `OfflineDepartures`, at server load, immediately on client disconnect and on the population's check). A living character of a human faction is unattended while no
present player commands its squad (`ClanMembership.Attended`; seat 0 never counts on a server): a squad delegated to current faction members (a control list with
names still belonging to the faction, [Ownership and leadership](#ownership-and-leadership)) while none of them is connected, the owner counting only for a squad of their own (it holds a living character they brought or had before
anyone joined, and they have not stepped back from it, `IsOwnersOwn`), so ticking a member who is offline never takes the owner's own characters away; a squad of recruits alone goes with its delegates; any other squad
(including one whose list names only former members) while no connected seat of the faction may control it (every seat for an open squad, the owner alone for one denied
to all). At server load (`DepartOnLoad`, before tick 1, after `CarrySystem.RestoreSavedLinks` resolves loaded saved carry links so a carrier drops a carried player before both depart), every unattended living character that is not carried or imprisoned leaves the world immediately regardless of
combat state or nearby enemies, so offline players' squads never wake zones or face attacks after a restart or crash. On client disconnect (`HubInbound.LeaveSeat` ->
`World.DepartOffline`) and at each population check, an unattended character leaves immediately once it is not carried, imprisoned or in a fight (`CharacterCold.InCombat`),
its combat logout timer (`ServerScaling.LogoutSeconds`, 60 game seconds from leaving combat or being directly fought/targeted) has expired, no awake character of another
faction fights it, and none that regards it as an enemy aims its task at it or shares its place (`SightMap.SharePlace`: same building, both outdoors, or either on a roof) within 500 (`SightMap.IndoorSight`; an unattended character threatens only whom it
fights, so logged-off clans do not hold each other, and a prisoner or carried character threatens nobody, so captives and bounties do not hold players).
An enemy that only stands near holds it for as long as it is near, or, with `--logout-near-enemies` over 0 (`logoutNearEnemies`,
`ServerScaling.LogoutNearEnemySeconds`; default 0), for that many game seconds in which the character was free to leave (left by its
player, not carried or held) and nobody fought or aimed at it; the combat timer runs beside it. A client's leave and exit dialogs warn, and ask for confirmation, when any of its characters would stay: worked out
once as the dialog opens (`LeaveCheck`, `IServerJoin.CharactersStayOnLeave`) from what the client shows, with the timer from `WorldRules.LogoutSeconds`, so an enemy
it was not sent (away from the camera) or a fight before it connected is not counted. Leaving, a character gets out of bed and drops a carried player from another faction or squad. A carried NPC or same-squad player character
leaves and returns on its shoulder. A reciprocal NPC carry also follows the carrier's offline freeze. The suspended NPC keeps its squad loaded
so storage cannot discard its membership. No seat selects a departed character.
A departed character (`CharacterCold.Departed`) stays in the table and its squad, is suspended every tick as a held clan's
(`OfflineProtection`: nothing reaches, targets or ages it, and it asks for no zones) and is in no snapshot or squad view; it still counts for its
faction's character cap. For departed characters and those suspended by `freezeOffline`, the knockout timer alone counts down in simulation seconds.
With `--max-ko-minutes` over 0 (`maxKoMinutes`, `ServerScaling.MaxKoMinutesFor`, default 15 in Clans and 0 in Co-op), every character's knockout timer
(`MedicalState.KoTimer`) is capped to that many minutes at 1x speed (in combat, stealth/put-down/kidnap/starvation/leg-collapse knockouts, active ticks,
off-screen recovery and offline countdowns), while recovery coma and blood-loss KO keep normal healing rules.
The usual medical checks decide whether they can wake when simulation resumes for them.
A departed character is back at the first check after its squad is attended again. Once active with current local gate codes, a returning player
character still trapped by a non-allied player's locked house or gated enclosure gets a one-time [unstuck](replication.md#unstuck) to open ground.
The server checks all gate routes and respects door access, including inn leases. An outpost radius alone never triggers a move. Fighting, imprisoned
and carried characters get no independent move. A character that may not leave stays in the world as it
is, its hunger alone stopped while unattended (`MedicalContext.HungerStopped`). Nothing of this is saved: after a load unattended characters depart immediately on load (`DepartOnLoad`). A prisoner suspended by `freezeOffline` keeps the cage occupied while untargetable. Another arrest cannot
replace that prisoner in the same cage. Bases are not touched: machines run on ([`freezeOffline`](replication.md#server-rules) still pauses them).

**Offline cages** (**Engine**, a server's rule, off by default: `--offline-cages-open`, `offlineCagesOpen` in
[`meitou.server.json`](dedicated-server.md#server-config); `ServerScaling.OfflineCagesOpen`). Only a cage's owner can unlock it, and few characters
can pick a player-built cage, pole or peeler (its lock takes the clan's door lock level), so a player character held in another clan's could wait
for that clan's player. With the rule, while no connected player plays the owning human faction (`OfflineProtection.CageLetsOut`, the presence of
[`freezeOffline`](replication.md#server-rules)), its locked cage, pole or peeler does not keep in a player character of another faction
(`FixtureRegistry.LocksIn`): the prisoner's Escape, a Set Free and lifting it out work as from an unlocked cage, and the published cage and
prison views show it unlocked, so the verbs are offered. The lock stays locked (a Set Free leaves it so, where it unlocks any other cage), and
holds again once a player of the owner is back. NPC prisoners, picking, forcing, the AI's escape goals, wardens and dialogue read the lock itself.

**Save capture** (**Engine**; no setting: a server saves through the single player's path, `GameSaves.QuickSaveNow`). **Observed** (probe bench, Release, 20 clan seats, 6 threads,
shared 12-core machine at load 7-20, so only back-to-back runs compare; `CaptureState` with its base made ahead, ms; the first round of each run, JIT and caches cold, left out):
~2,200 characters 360-580 ms and 167 MiB allocated, of which NPC platoons 220-365, buildings (zones, locks, interiors, machines, ground items) 58-133, player and clan squads 7-25,
wild squads 16-55, towns and factions 5-10, memories 4-15, the clans' sidecar 4-8 and the rest under 2; then `UpdateDerived` 10-40 and the write 150-300 on the worker. With 10,000
characters added to the seats' squads of 8 (about 12,200 in all): 3,600-4,700 ms and 1.78 GiB, 2,900-3,800 of it the player and clan squads. That part was quadratic:
`FreshName` tested each candidate platoon name, counting up from the faction's counter, against every platoon of the save, so a new platoon of a faction whose counter lagged cost
its candidates times the platoons of the save. It asks `SaveBuilder.IsPlatoonNameTaken` now, a count of every platoon name that `AddPlatoon` and `RemovePlatoon` keep in step (made
again when the platoon list is not the length it was made at), so a name costs a lookup (the names chosen are the same).
`SaveBuilder.NextNumber` (a scan of the file's records, called for every record added to `quick.save`) parses each record's id once (`FcsRecord.NumberMemo`), `BuildingSave` and the wild
writer call it instead of their own copies, and the state records of a character and the platoon record are sized when made, so filling them does not resize their key tables
(allocation down 20 %). After: ~2,200 characters 326-490 ms and 134 MiB; about 12,200 characters 860-2,000 ms and 403 MiB (two runs of five rounds; the second ran with the machine
about twice as slow, as its base copy shows). **Verified**: the single player and clan probes' state hashes, part hashes and re-saved files are unchanged.
What belongs to each clan is sorted out once for all of them (`SideSquads`, `ClanParts`, `DialogueSystem.ClanLastUses`): each clan walking every squad, loaded platoon
and line use for its own was most of the pause with many clans. **Observed** (a public server's save, 2,863 clans, 10,511 files, first capture after the load): 3.8-5.0 s
before, 1.2 s after, the files differing only as two runs of one build do.

**Observed** in `SaveCapture.WriteBuildings`. After writing sites, parent links and job targets share the refreshed building index.
`TownMachineSave.Clear` removes the contiguous numbered entries and their parts in one reverse pass per CAMERA field table.

A server's capture is split (`SaveCapture.BeginState`, `PendingCapture.Finish`; stages are counted from the end of the write order, because record numbers and
handle serials follow it, so only a tail can move). Stage 1, the tail, is converted: the squads' memories, carry links, slaves' owners, order and job targets,
items' owners, the variables and the clans' sidecar are built by `Finish` on the write worker, from values `BeginState` froze (the clan model, the variables' map,
the clan-owned slave rows, the slave-list flags, copies of the squads' memories). **Observed** (same bench, steady rounds 5-7 of one run; the tick thread's pause
before / after, ms): about 2,200 characters 236-242 / 231-236 (the tail is 5.5-6 ms, the freeze 0.5-1.5), about 12,200 characters 743-775 / 718-745 (tail 25-30, freeze
1-2.5). Where the pause goes (same rounds): about 2,200 characters buildings 44, NPC platoons 155, player and clan squads 6, wild 2, wars 0.5 (up to 20 and 40 at
load); about 12,200 characters buildings 50-70, NPC platoons 165-170, player and clan squads 470-505, wild 4-14, wars 9-20. **Verified** (probe `EQ`, a check of the probe, not a repo test): the files written (SHA of each, 650 files at 2,200 characters, 1,900 at
12,200, 109 for the single-player fixture) are identical between a synchronous capture at tick T and a capture frozen at T whose `Finish` ran after 40 more ticks
and after the probe changed the relations, money, variables, slave marks, names, memories and founded a clan (strict), and with `Finish` running on a worker while
the world ticked (live); the control, a synchronous capture after the same changes, differs (21 clans against 20, other money).

**Verified** by `DeferredCharacterFieldsTests`. The server freezes base stats, body parts and inventory field values before resuming simulation.
The writer expands the detached fields before linking owners. **Observed** in `SaveCapture`. Stats with mod overlays still write synchronously.

The stages that stay on the tick thread (everything but the tail) were made cheaper by allocating less and doing each per-character step once; no byte changes. The pause is
memory-bound, not a single hot spot: a capture of about 12,200 characters allocated 403 MiB (16 KiB per character in `SaveBuilder.AddCharacter` alone), all of it live
until the write, and the game's runtime settings (Server GC, no tiered JIT: `Meitou.Game.csproj`) run no GC in that, while the probe's defaults (workstation GC, tiered JIT) ran 24 gen0
and 22 gen1 GCs, 250-460 ms of pause per capture, which is what the 718-745 ms above included. `FcsRecord` makes each of its tables (`Ints`, `Floats`, ...) when first asked for (an
empty record 760 B, now 150 B; most records use three or four of nine); `Hand` makes the five key names of a prefix once; `MedicalState.WriteSave` the key names of each part; the
next slot of a platoon reads one int, not the whole handle of every character before it; the warrior spirit of a character record is looked up once per capture; a squad of
another faction is passed over without building a list of its members (every clan's pass walks every squad); the appearance copy sizes its tables first; the ragdoll, dialogue and
population systems come from `World.SystemOf`. **Observed** (probe bench, Release, 20 clan seats, 6 threads, `Server GC` and no tiered JIT as the game runs, steady rounds 3-8 of a
run, median, two runs back to back on a machine at load 9-10; ms of the tick thread's pause, before / after): about 2,200
characters 137 / 109 (buildings 45 / 41, NPC platoons 71 / 49, player and clan squads 6.5 / 6, wild 1.9 / 1.4, allocated 133 / 90 MiB); about 12,200 characters 466 / 306 and 641 / 333
(buildings 46 / 43, NPC platoons 120 / 58, player and clan squads 267 / 174 and 368 / 184, allocated 403 / 255 MiB). With the probe's workstation GC and tiered JIT the same worlds:
about 2,200 characters 266 / 264 and 285 / 246, about 12,200 characters 585 / 442 and 1,044 / 454 (GC pause 246 / 192 and 464 / 212 ms). A server with a larger live heap than the
probe's may run a gen0 GC inside a capture; its cost follows the allocated bytes. **Verified** (probe, not a repo test): the single-player and clan probes' state hashes, part hashes
and re-saved files are unchanged (empty diffs), and one-thread worlds of 4,178 and 12,178 characters (the bench world with `CROWD` 2,000 and 10,000, whose 6-thread state is not
repeatable across processes) captured by the build before and the build after write 899 and 1,899 files with the same SHA each.


**Navmesh on a server** (`NavStreamer`, `ServerNavBudget`, `NavPrebaker`, `NavPrebakeZones`, `ZoneKeptSolver`, `NavTileReuse`; `ServerScaling.NavPrebake`,
`NavPrebakeTownRadius`, `NavZoneBudget`, `NavTileReuseZones`; `--nav-prebake`, `--nav-prebake-radius`; **Engine**, not in the original): a single player's game
keeps a left zone's mesh `NavCacheSeconds` (120), at most `NavCacheZones` (60) zones, and drops the rest in one republish of the whole mesh. With
`Settings.Server` set those two limits do not apply. The streamer loads the zones the population has active (`PopulationSystem.ActiveZones`, the requested
ones: NPCs are active only there, `World.MarkDormant`) and those the long routes lead into (`RouteZones`), marks them wanted every frame, reads no camera
itself, and keeps a left zone until it exceeds the **zone budget** (`ServerNavBudget`, `--nav-zone-budget`).
The default is `GCMemoryInfo.TotalAvailableMemoryBytes` / 3 / 3 MiB zones (`ServerScaling.NavMemoryParts`, `NavZoneBytes` round up from 2.5 MB a zone).
The first frame logs the budget. Automatic sizing gives 2,048 zones for 18 GiB and 2,730 for 24 GiB.
Available memory is the GC's heap hard limit where one is in force, else the machine's memory (**Observed**, .NET 11.0.101, a probe process outside a
container: `DOTNET_GCHeapHardLimit` of 1 GiB reports 1 GiB, `DOTNET_GCHeapHardLimitPercent` 50 half the machine's 34.2 GB, neither set 34.2 GB, each before
the first collection as after one). A menu-hosted server (`--stop-with-host`) keeps all zones, as does automatic sizing without a memory figure.
Every 5 s (`CheckSeconds`),
unless a batch is still being dropped, the loaded zones nobody wanted yet (the pre-bake's) are entered as last wanted now, and with more zones loaded than the
budget one batch drops the longest-unwanted down to the low-water mark, an eighth of the budget under it (`Band`: 32 to 128 zones, `MinBatch`, `MaxBatch`).
Only zones unwanted for 300 s (`UnwantedSeconds`) are dropped: never one wanted now, however far past the budget the wanted ones are (#1646: a wanted zone
dropped left its characters inactive), and none while fewer than 32 are that old. A batch is one `NavMeshService.Unload` on the pool, under the publish lock:
the world's slots and links renumbered once (`NavWorld.Without`), one kept-set solve, one republish, then one gate labelling. What a dropped zone leaves
behind: its cache file stays (reload 54 ms, below); its characters are inactive already, as their zone is not requested; paths handed out stay lists of points,
and the next path into it is a long route that asks for it again; a gate in it keeps the codes of the last labelling that listed it (`LockSystem`); clients
build their own mesh (`UpdateReplicaNav`) and are sent none; a zone asked for while its batch runs is loaded again once the batch is done, its characters
inactive until then as in a zone still building. An old world keeps its meshes alive, so its holders let go with the drop: the goals remembered as unreachable
are cleared at every world swap (`NavmeshWalkability.SetWorld`; an entry is only ever read for the world it was found on), the gate codes are replaced by the
labelling that follows. The numbers are engine choices from this **Observed** load (a 24-player server 5.5 h up, heap limit 19.3 GB in a 24 GiB container,
before the budget): about 1,900 zones loaded and 14 GB of navmesh (7.4 MB a zone with a float height grid per polygon), about 4 GB of everything else, about 4.6 new zones a minute, a 1.1 s full
collection every minute or two and one save lost to `OutOfMemoryException`. A zone is 2.5 MB of heap with the packed heights (**Observed**, 2026-12-16, Release, a headless server on that server's save with 20 bots and a
200-zone budget: three batches dropped 311 of 479 zones in 9 to 87 ms each and the live heap, read after a forced full collection before and after,
fell from 6.03 to 5.26 GB). By those figures the 2,048 zones of an 18 GiB limit are 5.1 GB, with the 4 GB of
everything else half that limit, and the 128 zones of a batch are 28 minutes of loading.

**Player priority** (`NavBuildQueue`). While a missing mesh under a player or at a crossing they wait for is queued or loading, the server
stops submitting pre-bake and cache refresh work. Outstanding work finishes. A rebuild with a live mesh does not hold up background work.

**Cache refresh** (`NavCacheRefresh`, [dedicated server option](dedicated-server.md#server-config)). On first server ranking, scan compatible
headers for any stamp differing from the current builder, settings and shared data stamp. Replace occupied zones first,
then other live zones, then disk-only zones without loading them into the world. One background worker builds one tile at a time with a
one-second pause between zones, checking each second while players wait. It checks the zone geometry hash before and after building,
claims the zone only to install the finished file, verifies the file is still stale with the same geometry hash,
then queues a live zone for normal publication and repathing. Restarts resume from the headers. Explicit rebuilds and clients stay strict.

**Pre-bake**: from the first frame `NavPrebaker` asks the builder for the zones of
`NavPrebake` three at a time, each from the
cache file or built: `None`; `Towns` (default), the zones of each town (`WorldLevelData.TownZones` and the town's own zone) and, with `NavPrebakeTownRadius`
(default 0), the land zones that many rings round them; `All`, those first, then every zone with land. The builder takes a zone a player's characters need
before them (`NavBuildQueue`), so a pre-bake delays one by at most the three in flight; nothing is waited for at boot. It asks for no zone once the loaded
ones reach the budget's low-water mark, and ends there with the rest of its plan left out (logged). A menu-hosted server (`--stop-with-host`)
defaults to `None` (`GameOptions.ServerSettings`; engine choice): it shares its machine with the host's own game and keeps every zone it loads, so
its zones are made when a character first needs them, as in a single player's game; `--nav-prebake` on its command line still sets it (the Host game
window passes none). A zone is land when any heightmap sample of it is at or above the water surface (`NavPrebakeZones.LandZones`; engine choice).
**Observed** (2026-12-10, Ryzen 5600X, install's data): 2,982 land
zones (the install has navtiles for 3,995, `seeds.def` seeds for 563), 388 town zones, 1,926 with radius 1, 2,772 with radius 2. **Observed** (headless
`--server --new-game`, Release, `--nav-prebake towns`, 388 zones): from an empty cache 598 s (383 built, 1.5 s a zone) and 6.5 GB resident; again from the cache 21 s
(54 ms a zone) and 4.6 GB resident, against 1.9 GB with `--nav-prebake none` (measured with a float height grid per polygon, 7.1 MB a zone; a cold build leaves ~1.9 GB more in the
gatherer's caches and unreclaimed garbage). With the packed heights a zone is 2.5 MB of heap (above) and a cache file 1.0 MB on average (538 files,
543 MB, against 5.8 MB before). So 1,926 zones are ~4.8 GB and all land ~7.5 GB; `Towns` with radius 0 is the default, and a larger set is loaded only as far as the zone budget goes. A pre-baked zone
has its cache file, so it is never built on the hot path, loaded or dropped.

**Gate codes** (`NavStreamer.UpdateGateRegions`, `NavSystem.LabelGates`). After zones go live or drop, a pool thread runs the
[gate pass](game/pathfinding.md#gate-codes). Gate order determines numbering, missing neighbours can stop floods and drops renumber zone
slots. Each pass recomputes numbering, floods and interior codes. `NavWorld.LinkedComponents` rules out pairs on separate islands of linked zones.
**Observed** in `GateCodeFlood` and `GateConnectionMemo`, each pass resolves both faces again. Cached answers require the same footprint, ordered
points, polygons and endpoint zone revisions including their border links. Pocket answers also track their proof zones and all adjacent meshes.
A* records every reached mesh and the neighbour across each reached border, including missing neighbours. Only those borders can change the
exits of reached polygons. Unasked answers expire at the end of the pass.

Within one pass, the mesh, door filter and footprint stay fixed. `GateSearchCache` reuses each polygon's exits and clearance in traversal order
and indexes search nodes by zone slot and polygon. Each A* still computes its own costs and observes the 100,000-iteration limit.
The cache recycles between searches at 786,432 entries or portals and returns its buffers after the pass. **Observed** (Release, 435 cached zones
nearest 25.31, 118 gates, empty memo): 294 of 5,038 checks ran A*, 182 hit the limit. Reusing exits and indexing nodes took 6.15 s against 7.75 s
with matching gate and face codes and about 50 MB of pooled buffers in use at peak.

Server passes start at least 10 s apart (`ServerRelabelSeconds`) and at least twice the last pass's duration apart. Passes of 1 s or more
log A* searches, how many hit the limit, and checks answered from enclosed regions. The remaining counted checks reused memoized answers.

**Republish** (`NavMeshService`): a publish holds `_publishLock`, which `KeepAt` (path threads) waits for. It works out the kept sets of the cluster of zones the
change reaches (`ZoneKeptSolver`, see "Navmesh"; before the branch point of this work, of every loaded zone), republishes only the zones whose kept set changed,
`KeepAt` tries its point on a fork of the solver, growing the kept sets from where they are (`ZoneKeptSolver.Extend`: a point only adds, so no zone starts
again and only the new polygons are matched across the borders; **Observed**, 130 cached zones, 1,200 random points with zones loaded and unloaded between:
the sets and verdicts of `Update`, median 0.2 ms against 34-47), and `NavWorld.With` keeps link tables per zone slot and makes only the zone's and its neighbours' (before: every
link copied). The published world is the same one: **Observed** (210 cached zones, then 30 calls of `KeepAt` and unloading every other zone, base and new code):
identical zone slots, polygon counts, kept counts and link lists; `KeepAt`'s accepting path did not run. **Observed** (same machine, Release, cached zones, back to
back twice): a cached rebuild with 210 zones loaded 260-300 ms before, 25-140 ms after; loading 210 zones 30.5-33.4 s before, 13.0-14.4 s after. The cluster is
large on the game's own meshes: replacing or removing a zone re-solved 103-112 of 220 loaded zones on average (40 operations of each kind), 256 ms an operation against
971 ms for a full resolve (Debug probe, loaded machine), so the cost still grows with the zones loaded, at about a quarter of the rate.
**Incremental rebuild** (`NavTileReuse`, `NavTileKey`,
`NavTileStates`, `NavSystem.TileReuseZones`, default `NavTileReuseZones` 16): a zone that was rebuilt keeps its tiles' meshes and height samples (~12 MB for a zone of
7,600 polygons); its next build hashes each tile's inputs (triangles with areas, the carvers, painters, solids and mesh solids touching it, the zone's ground and the build
settings), builds only the tiles whose key changed and runs the stitch, heights, doors and pruning as any build does. **Observed**: the mesh is byte-identical to a
build from scratch in 5 steps (a building added twice, removed twice, nothing changed) in a zone with 21 interiors, 60-64 of 64 tiles taken, 0.31-0.63 s against
1.05-1.5 s on an idle machine (tiles 0.74-0.98 s of the scratch build; the stitch ~70 ms and the interiors ~200 ms are built every time); through `NavSystem` 0.17-0.44 s
against 0.58-0.90 s in a zone without interiors. The zone's first change builds every tile (the state is kept after a rebuild, not by a first build or a cache load);
the gather and the interiors are always built whole.

**Server profile** (`World.Profile`, probe bench; **Engine** and **Observed**). A bench must give the world the game's in-memory ground (`GroundHeights`, a window
and the whole-world grid): a probe that reads the heightmap file for every `HeightAt` (one lock, one seek per sample) costs 3 times the tick, 51 ms against 16 ms
median at 20 seats and ~2,300 characters, and holds the parallel phases back on the lock. **Observed** (12 cores shared with other work, 20 clan seats in 20 towns,
6 threads, Release, ~2,300 characters, ticks 300-900, in-memory ground, load noise of up to 2x between runs; ms a tick, phases):
inputs 0.2, grid 0.2, sight 0.5, schedule 2.2, think 1.5, move 0.4, act 2.0, commit 0.2, slow world 9.4 (serial), publish 3.7; median 16-19, p99 38-49, worst 55-90 after
the first 300 ticks. The parallel phases keep 4-5 of the 6 threads busy (think cpu 6.5 ms and act cpu 8.5 ms a tick against 1.5 and 2.0 wall); the serial slow world
and the publish are two thirds of the tick, so they bound the scale-out. Per system, slow world: Ai 2.4 (of it ~0.5 a tick on average is the package cadence), TownDuty
2.0, Arrest 1.3, FirstAid 1.0, Production 0.9, Lock 0.8, Captive 0.6. **Worst ticks:** every 30th tick (`AiSystem.PackageEveryTicks`, `SlowWorld`) is 25-35 ms
over the others: `TownPlaceIndex.Refresh` (rebuilds every looked-at town's places) 9-18 ms, `TownPlaceClaims.Reserve` 6-8 ms, `UpdateSquad` of every squad 10-14 ms;
a collection lands in about one tick in 14 (~1.8 MB allocated a tick, ~270 gen0 and ~120 gen1 collections in 900 ticks on workstation GC, 1.3-2.5 s pause
process-wide; server GC, which the game runs, collected 7 times less often in one back-to-back run); the first ~130 ticks after seats teleport (the zones load, squads attach, JIT) peak at 200-500 ms,
and the first tick of 10,000 added characters is 3.7 s (their first looks all at once). **Fixed** (all exactly behaviour-equivalent; the probe's single-player and clan
digests are unchanged): `TownPlaceIndex` works out a building's ownership only for the few with a shop counter (`FixtureRegistry.PlayerOwns`; the whole town's, a pass
per human faction, took half the refresh); `PopulationSystem.MeetFactions` finds the characters round a player character through the grid (it scanned every slot twice
per character on its turn) and meets in slot order as before; `TownDutySystem` asks `HumanOwnsPropertyIn` in one pass over the properties, not one per human faction;
`AggroSystem.Insert` replaces an entry of a full block with one shift between the two places, not a removal and an insertion. **Observed** (the same machine, back to
back): 250 clan seats of ~32 characters in 27 towns (10,979 characters, 8,277 human, cap 40 a clan respected): slow world 115 -> 51 ms, TownDuty alone 71 -> 8,
Population 18 -> 11; 20 seats with `CROWD=10000` (12,178 characters, 10,047 human, 500 a clan, over the cap, all within 11 units): tick median 351 -> 217 ms, slow world 69 -> 40,
act phase 246 -> 128; at 20 seats and 2,300 characters the median is within the noise (19.3 -> 19.0), p99 49 -> 38. **Remains**, with the factor each needs
for 15,000 characters in 25 ms on 16-32 cores: (1) the serial slow world, which grows with the characters (TownDuty, Arrest, FirstAid, Production, Lock, Captive each 1-2 ms at 2,300, 7-13 ms at 15,000): 4x, by partitioning their looks
(each reads and writes by member) or keeping their candidate sets incrementally; (2) the publish (3.7 ms, 8 at 11,000 characters): serial `SnapshotOf` and the list
gather, 3x by filling them per chunk; (3) the allocation (1.8 MB a tick): pooled sense lists and effect buffers, then the collections stop being a tail.

**Looks and the package cadence** (`ServerScaling.ClanKinLooks`, `SharedPerLook`, `PackageSpread`; **Engine**). *Every world, behaviour unchanged* (refactors): the look's census hands a looker its list
(the whole player list in a single player's world), `TownPlaceIndex.Refresh` is made of steps the sliced refresh shares, and `PackageCadence` decides which of the cadence's work a
tick does (all of it on the beat). *Server only* (a server's world): (a) **kin**: a human
player's look (`AggroSystem.VisitKin`) senses its squad mates and, as the single player's does for its one side, every other character of the player; on a server
that was every human character in the world (8,277 at 250 seats), each one sensed as kin ahead of strangers, so a town of 9 clans turned the look's block of 40 over
~160 times a look. A server's look takes its own clan's characters (`LookCensus.PlayerSlotsOf`, a census by faction, slot order), skipping those past the farthest
any sense of it reaches (the larger of the looker's sight range, the shared sightings' twice that and `PlayerHearRange` 1000: nothing beyond is sensed, so that cut loses
nothing) and its squad mates, whom the squad pass visited; other clans' characters are sensed as strangers (the gather's caps). (b) **Shared sightings**: a player squad's
seen set (`SharedSightings`) held ~136 characters in a crowded town, each sensed, tagged and fitted into the full block at every look of every member; a server's look
takes in at most `SharedPerLook` (20) of those it holds no entry for, in slot order from a start that moves with the tick and the looker (a full block refuses a
stranger that is no enemy, so a fixed start would sense the same ones at every look). (c) **Package cadence** (`PackageCadence`): the AI's package pass every 30 ticks did the
claims' reservation (`TownPlaceClaims.Reserve`), the rebuild of every looked-at town's places (`TownPlaceIndex.Refresh`) and `UpdateSquad` of every squad on one tick. With
`PackageSpread` (default on) the reservation stays on the beat, the places are found again a slice of the towns a tick (`TownPlaceIndex.RefreshSlice`: on slice 0 what no
town owns, the outposts, shop counters and homes; on slice k the towns whose site number is k modulo 30 that a squad looks at, dropping the unlooked) and a squad is updated
on the tick of its own offset from the beat (its id modulo 30), still once a period; a squad that appears is updated at once as before, and its town's places are found
alone (`TownPlaceIndex.AddTown`), not all towns'. A town's places are then as old as its slice and the claims' sets as old as the beat (at most a period, as before),
and the reservation of a seat a player's order took after the beat is not seen until the next. The squads now claim one at a time over the period, so the turrets the others
hold are reserved on the beat as seats and posts are (`TownPlaceClaims.ReserveTurrets`), a squad gives its own up before it claims again, and the turret goes by offset, not
squad order, to the squad that claims first. Beds are the squad's own, work is counted as held and the gate and town posts are reserved on the beat. **Observed** (probe bench, 6 threads, Release, in-memory ground, the machine
shared at load 6-12, back to back, before / after, two runs each, 400 ticks, 100 warm-up; ms a tick). 250 clan seats, `CROWD=8000` (11,156 characters, 8,277 human,
~32 a clan): act phase 116.0 and 86.5 -> 17.0 and 12.9, commit 7.0 and 5.8 -> 2.9 and 2.5, tick median 211 and 164 -> 93 and 82, p99 442 and 205 -> 230 and 218
(the slow world, 45 and 39 -> 50 and 46, is the other systems' and the p99 follows it: an earlier pair of runs of the same pass gave act 113 and 150 -> 12 and 15 and p99 420 and 624
-> 143 and 169); the cadence's cost on a tick (claims + places + squads) peaked at 36 and 31 -> 19 and 18 (about halved), with 10 -> 5 ticks
over 5 ms and about the same total (0.8 and 0.7 -> 1.2 and 1.1 a tick). Of the remaining peak, a few beats take 14-24 ms of wall time in `claims` (also before; on ticks with and
without a collection), where the same pass is ~2 ms of thread CPU time on the beats without one (probe with `Part` measured in `CLOCK_THREAD_CPUTIME_ID`).
20 seats, `CROWD=10000` (12,355 characters, 500 a clan, over the cap): act 202 and 139 -> 56 and 35, tick median 281 and 217 -> 202 and 104.
20 seats, 2,300 characters (ticks 300-900): median 20.3 and 18.0 -> 17.2 and 19.5 (noise), p99 50 and 34 -> 37 and 30, cadence peak 52 and 24 -> 17 and 18,
ticks over 5 ms 20 -> 2-3. Counted per look at 250 seats before the shared cap (130 us a look on the loaded machine): 35 entries sensed again, 204 `SenseOne` and 159 insertions, 157 of them
into a full block, 136 of them shared sightings, 337 candidates in the cells of the gather's grid query. Warm, `Reserve` is 0.7 ms and a full `Refresh` 3.3 ms at 250 seats (679 AI squads), the 30 slices 3.9 ms
together (slice 0 0.6): spreading costs nothing in total. The probe's state hash of the single player's 300 ticks and the clan run's digests are unchanged.

**Serial slow world** (`FactionsMet`, `SlotFinder`, `TownSiteIndex`, `FixtureRegistry.Cages`; every change **exactly** behaviour-equivalent and always on: no `ServerScaling`
setting, the probe's single-player and clan digests, the bench's state hashes and the `known` digests at 20 seats are unchanged). The slow world's passes were full scans
of the character table (each a cache miss on `Cold(slot)`) or of every fixture, run again by each system. **Fixed:** the factions-met look of
`PopulationSystem` runs on the workers (two characters per job reading packed faction ids, then the serial meetings in character and slot order); the
nearest-town query of the package cadence (`AiSystem.TownAt`) uses a grid of the town sites (`PopulationData.TownIndex`, ring search with a distance bound, ties by site
order). **Observed** in `TownSiteIndex`. Player towns and nests use separate grids refreshed on town and nest centre revisions.
The same search finds the nearest non-nest town of a building (`TownLookup.NearestKey` over `PopulationData.NonNestIndex`), which an idle player character's seat search
asks of every seat past `SeatRange`; the cages are kept as their own derived list (`FixtureRegistry.Cages`, dropped with the others) and `FindCage`, `AnyCage`,
`CageSpots`, the warden, captive and first-aid cage checks and the arrest goals walk it, not every fixture, with `FindCage` skipping a cage whose weight cannot
beat the best; the corpse look of `TownDutySystem` (fetch, ditch and census) gathers the bodies and cages once a pass (`CorpseCandidates`), and `ArrestGoals.Consider` tests the distance before the wanted check; the characters that pass a flag test
(a downed body for the body, kidnap and carry systems, a lootable body, a pick-up claim) are found by `SlotFinder` (from 4,096 slots, blocks of 512 on the workers, found
slots handed back in ascending order; below that the caller scans inline, `World.ParallelFromJobs` = 8 jobs), and the system then works them serially exactly as its loop
did; the first-aid needs of all characters are listed in a parallel pass. **Observed** (12 cores shared with other work, back to back, two runs each, base b4875ebee
against this change; ms a tick of the slow world, median, p10 in brackets): 20 seats on 6 threads with `CROWD=10000` (12,178 characters): total 38-41 (31) -> 17 (13), Population
15 (11.5) -> 1.1 (0.9), TownDuty 7.6 (5.6) -> 2.9 (2.4), Arrest 3.1 (2.5) -> 2.1 (1.8), FirstAid 2.35 (1.9) -> 1.3 (1.0), Body 0.37 -> 0.12; 250 seats on 8 threads (10,979
characters, one run): 43 (35) -> 27 (20); 20 seats without the crowd (2,300 characters, two runs): 9.4 (7.4) -> 6-8.8 (4.7-6.1) with TownDuty 2.2 -> 1.0 and Arrest 1.15 -> 0.6. A
factor of 2.3-2.5 at 12,000 characters, short of the 4 aimed at. **Remains** in the slow world at 12,000 characters (median ms): TownDuty 2.4, Arrest 1.8, FirstAid 1.0,
Production 1.0, Lock 0.8, Captive 0.6, Player 0.6 and Population 0.9. Production, Lock and Captive grow with the machines and fixtures, not the characters; the rest is the
per-character goal look (`TownGoals.Look`, `ArrestGoals.Consider`), which reads a character's neighbours and writes its goal. A server runs the town goals' look
as a look round (below). The p99 is the package cadence (`AiSystem`, 28-34 ms every 30th tick), not touched here; `DecisionSystem.Look`, serial in the schedule phase, is the next paragraph's.

**A squad's sightings** (`AggroSystem.AskMates`, `Squad.SightingQuietUntil`). Every member that sensed a new enemy asked all its mates within 2 R, and a full block of
senses drops and takes up the same enemies again at every look, so in a crowd nearly the whole squad chose what to do anew on every tick. A squad is asked once in a look's turn
(engine choice); the looker itself still asks at once, and an enemy counts as new only when the senses keep it. **Observed** (`stress-base-2026-11-26`: 163 people, 438 buildings, an
i3 laptop on 2 threads, 600 ticks, back to back; ms a tick, median tick in brackets): an Attack All on 60 raiders, five runs each, 14.0 (11.8) -> 12.4 (10.0); the idle base 7.8 (6.3) and the
base copied to 3,206 buildings on 13,685 x 11,613 units 15.3 (12.5), three runs each, unchanged within the noise.

**Building work lists** (`ConstructionSystem.WorkSites`). Every builder's pick walked all buildings of its faction. The ones with work are now listed once a tick, by the first
that asks. **Observed** (the copied base above, 126 builders, same laptop, four runs each, back to back): 15.8 -> 13.8 ms a tick; the idle base 8.2 and the Attack All 13.6,
unchanged within the noise.

**Serial decision look** (`DecisionSystem.Look`, **Observed** in the chooser and job sources). Production reuses the chooser's repertoire and
switch checks and resolves a follow target once for eligibility and defence. Direct checks still validate the job. `OperatorsOf` checks potential
operators in slot order. Chairs and haul sources use `MachineRegistry.Seats` and `Suppliers` in registry order. Hauling checks carried items once,
remembering the first blocked by storage space, and skips absent ground records.

The look runs in slot order. Popping orders, ending stumbles and changing assignments can affect what the next character sees.
The ladder and starts use the slots for which this look made rows. Starts also check the live order column up to the next row,
so an earlier start can still give an order to a later slot without a row.
`FollowDefence.Due` reads the followed character. Job sources retain picks until the next check, `ProductionSystem.Site` can create sites,
and mod jobs and filters can run during a check. `ProductionSystem.Blocked` depends on the worker's inventory, faction, side, haul reach,
position, arms, operator place and furniture node. Storage hooks receive the worker's ID. Each worker therefore checks the machine separately.
From the full job pass onward the first runnable source ends the look unless tracing. On servers, a winning source already running
the same task at the same slot continues without a second check (`DecisionSystem.RunsOn`). A change elsewhere that stops it is seen at
the next look. New starts still recheck on the tick thread.
**Observed** in `FirstAidSystem.Nearby`. Local medic jobs scan live positions in slot order and skip fighters using the combat column.
Server medic finders run ahead as a look round, with a candidate list per thread and a `SlotFinder` for characters the grid cannot place.

**Server tick work** (**Engine**, observed in the named methods). `SeatEyes.Gather` indexes remote views by normal and gigantic reach for cadence and
medical visibility, even with cadence disabled. `RagdollSystem` prepares proxy looks on workers from 512 slots, applying changes in slot order.
`TurretCandidatePass` intersects a gunner's ordered sense entries with the grid rectangle. Without senses or with target callbacks it
shares sorted candidates for identical grid rectangles within one turret step. `AggroSystem.FoeScan` fills the target
finder's state in place. Only a sensory look or forced sense also gathers hearing, sight and squad inputs.
`SolidHits` holds collision cells across pieces of one ray and rechecks the gather on each piece.
`CaptiveGoals.Look` gathers loose bodies, animals carrying items in their mouths and edible farms on first use per sweep.
Body searches use a grid from 64 candidates and restore slot order before scoring. Farms keep machine order within each town.
Town proposals share occupied destinations and searchable prisoners. Servers without storage hooks group food stores by town
once per look. Each character checks its own diet and access in registry order, including stores with no assigned town.
Cage searches share cages in registration order by the union of the two search discs,
invalidated by fixture changes. Permissions, ignore lists, occupants and reservations are checked live.
`SquadMemory` schedules fade and crowded-memory expiry by squad and rechecks overdue played characters separately each tick.
`WildSquadSites` indexes wild sites by squad in site order. `PlatoonSlices` reuses the server's ordered slices until registry membership changes.
The registry retains 256 squad removals for targeted pruning, with a full check for a reader that missed removals.
`SquadGoals` still publishes every source at each query. Unchanged claims reuse an immutable index of workers by target.
`TownFoodStores` checks inventories in parallel blocks and merges in machine order. Crop candidates keep town membership across
looks but recheck edible crops and current reservations.

**Slow turns** (**Engine**). On servers, `SlowTurnIndex` batches the periods requested last tick into one worker pass when enough slots are due for scanning.
`World.SlowTurns` fills new periods and newly added slots on demand. Systems share the ordered turns but check live eligibility at their own place in the tick.
Kidnap proposals query a grid of possible victims at their committed positions. Grants resolve the town and cage checks in slot order.
Large medic goal rounds query a patient grid and restore slot order before choosing a patient.

**Look rounds** (`LookRound<T>`, `IRoundLook<T>`, **Engine**). Servers use all rounds. With at least 1024 characters and multiple simulation threads,
single player also uses the independent loot, arrest and Medic goal finders. They read no other character's pick and keep serial slot order for grants.
A slow-world look whose characters each keep
what their finders find runs as propose, then grant. *Propose*, on the workers (4 turns per job for kidnap, 8 for the medic goal and sight, 2 elsewhere;
inline below 2 jobs). Each character
that takes a turn reads only the state at the start of the pass and writes one proposal into its own entry; nothing it calls fans out (the pool is not reentrant). What
the finders would make on first need is made on the tick thread before the fan-out. A step that would write shared state (a town's fixtures registered on first need, a
cache due to be gathered again), may run a code mod's hook, or reads scratch not shown to be its own marks the proposal serial instead. *Grant*, on the tick thread in slot
order: each proposal is applied; a serial one's look runs there, at its place, as a single player's does. Every proposal is made before the first grant at any thread
count. The looks run so far take nothing in the look (each keeps picks by slot; the act-outs take), so a grant keeps the proposal as it is; what a round's look sees later
than a serial one is a write a lower slot's look made on the tick thread in the same pass (a town registered), at its next turn. *Town goals* (`TownGoals.Look`): made
before the fan-out: the lift finders' census of the tick, the corpse candidates and cage list, the lock system, the shoo finder's senses, the placed nests; serial: a
carrier's look (the bed search's node borrowing and bed filters, the cage finder's registration), a store finder's while a storage filter or priority system is registered, a look whose corpse or disposal towns, confiscation town or
stash town are not registered yet, and a disposal look while the disposals are due to be gathered again (`CorpseMachineCache.Fresh`).
Raiders (216) share standing houses per round for placed towns and per layout revision for outposts. Each thread plans its own
door and gate entries using the shared gate graph. *Loot goals* (`LootGoals.Look`):
the sweep collects the sets a turn's finders read (squad goal list, lootable characters, bodies being looted, ground items walked to, free ground weapons) on the tick
thread at the first turn that needs each, as a single player's look does; a proposal reads a copy of them. Nothing is serial: the finders call no hook, and their only
writes are the looter's own personality roll on first use (`Personality.Of`, the same value on any thread), which no other proposal reads, and what the reach test
makes on first use under a lock: the gate graph (`LockSystem.GateGraph`, from the doors as they are) and a door's leaf spot (`FixtureRegistry.DoorSpotOf`, which the
fight's threat test asks on the workers too; the flag is raised after the spot is written). *Medic goal* (`FirstAidSystem.SlowWorld`, `MedicGoalRound`): the
sweep's needs, needy list and cage owners and the squad goal list are made before the round; the finder reads no other NPC's kept pick, so the round's picks are the
serial look's. *Medic jobs in the decision look* (`MedicJobRound`, through `ILookRoundSource`): before the serial look, each character a source concerns whose think's
turn falls on the tick and whose job list holds 58, 57 or 250 runs those finders (`FirstAidSystem.RunFinder`) on the state at the start of the look (the
squad goal list, cage list and the slots the grid cannot place made first); the look's job checks read the answers. A character asked off its turn runs its finders in
the look, and so does a loaded 58, 57 or 250 entry of the second list (an order): its finder's answer may end the order, so it is never a round's. What a round's answer does not see: a lower slot's look in the same pass (a popped order, an ended stumble or second-list entry) changing a patient's task;
the start asks the finder again. Both medic rounds' only writes are the dialogue personality rolls on first use (`Personality.Of` on the medic and, for a stranger's
`Helps`, the patient; one value from any thread, the faction being fixed in the pass). *Warden goals* (`WardenGoals.Look`): the cage list is made before the
round; 86's finder hands its home to the grant, which clears the home's house flag (no finder of the look reads the flag); so the
round's picks are the serial look's. *Assault goal* (`AssaultGoals.Look`): goal 270's target pick runs on the workers (each thread its own gate planner; the build data the wall
finder reads is a concurrent memo) and is kept by slot in the grant; no finder reads a kept pick. *Rescue goals* (`RescueGoals.Look`): the bodies being
lifted and the unconscious bodies are listed and the bed search prepared before the round, as the serial look lists them once; skipped while a bed filter or
shared furniture is registered. *Carry and put-in jobs in the decision look* (`CarrySystem.CarryJobs`, `BedSystem.PutInJob`, through `ILookRoundSource`, as
the medic jobs): the rescue, forage and bed finders run before the look on its start's state; a lift, loot or bed trip started or given up in the look, by any
source (`CarrySystem.ClaimChanges`, `BedSystem.TripChanges`), drops the answers, so a later character's check finds again on the live state, as the serial
look's does; skipped while a bed filter, storage
hook or shared furniture is registered.

*Production jobs* (**Observed** in `ProductionJobRound`, four characters per worker job) check the fetch trip, list jobs and implicit work on the state
at the start of the decision look. Checks that need to create a machine or register a town stay serial. Storage, production hold, ditch,
bed or furniture hooks keep the round serial. The chooser uses an answer only for the same character, task and job, then drops it
when the look ends. *Sight* (`SightSystem.SeeOthers`): the cursor's entry and the read-only gates run on the workers; the grant moves the
cursor, lets go of a quiet pair no longer sensed and runs a passing entry's whole reaction again on the tick thread, so a reaction sees the writes of lower
slots' reactions; an entry whose gates failed on the start's state is not asked again. *Arrest goals* (`ArrestGoals.Look`): the town duties,
the crime system's senses and the cage list are made before the round; serial: a look whose cage finder would register its town candidates' fixtures first; the
finders read no pick, so the round's picks are the serial look's. The captive goals' look (`CaptiveGoals.Look`) stays serial: its desires and finders write as
they read (the kill rate's town timer made on first read, the fate finder's memory, which decides whether a later member's pick is fresh, and the
MARKED_FOR_DEATH line a fresh pick defers).

## Threading

Tick order: Inputs → Schedule → Think → Move → Act → ordered Apply → SlowWorld → Publish.
The tick thread orders Inputs, Schedule, Apply and SlowWorld. Read-only searches and independent per-slot work can fan out within a system and join before the next. Publish makes the character snapshots on the
workers in 64-slot chunks, so a few hundred characters still spread over them (each reads only the tick's state), listed in slot order.
Engine choice, to keep the publish small with ~1,400 characters: the context menu's figures (kidnap and stealth KO chances, shackles) and the AI goal text
go only to the selected, inspected and pointed character (`PlayerState.Pointed`, set by the host as the mouse moves; while paused, a move onto another
character publishes again) and the player's (goal text);
`CanStealthKo` tells the quick order (not the Alt highlight, which ignores sneak state) for everyone. A body's part figures (aggregates, worst part, blood shown) are kept until a part's
`HealthPart.Version` moves. The research view refreshes at once when the finished, queued or paid lists, the queue's order, the bench level, the
benches' stock (`BenchStockKey`) or the focus zone change, else at most once a second (progress, the other machines' changes), and at once while paused. It is not
built again at all while every value it reads is the same (`RecordResearchInputs`, compared value by value as a machine's view is: the research state's version, bench level,
rate and queue seconds, and the benches' sites and stock), so a faction that researches nothing keeps its view whatever the other machines do. Cages and shown doors are new lists only when one changed.
A system's `BeforeAct` runs right before its own `Act`, with a barrier between. Combat's body step runs there: the medical tick (`TickMedical`), the arms, getting up,
and the fight's end on going down. Every fighter's body step therefore finishes before any fighter decides. Otherwise a decision that reads its target's knock-out
or fight would depend on which partition ran first. A decision reads another fighter's fight as that fighter's body step left it, because a decision's own fight end
clears the live flag.
`CharacterHot.Previous` is read-only; a partition writes only its own `Next` slots. Spawn/remove
only in serial phases after consumers finish; generation IDs prevent stale slot references.
Combat has separate double buffers swapped at the end of its SlowWorld, not at global publish. Its checks round a target (who swings at
it, who yields, attack slots, joining, fighters at it) walk `AttackerIndex`, the per-target attacker lists rebuilt in Pursuit's and Combat's
Schedule, filtered to the grid cells a search would cover, in the grid's order. Ragdoll physics steps on `Threads` workers (Bepu deterministic mode).
`Threads` is half the cores (1 to 8) in play and all but 2 (at most 16) on a `--server` ([server scaling](#server-scaling)).
The schedule's per-slot gathers run on the workers, 512 slots a job, each reading the last tick's state and writing its own slot's entry: the far cadence's
tiers and steps (the jobs' counts summed), the dormant marks, and the sight map's places and lights (the brightest light is the largest of the jobs'). What one
character takes from another stays serial between the sight map's two passes: a carried body's place, and the floors of the carried lights' owners, which a lit
character in the same room asks for; the first asker in slot order works them out before the light pass (`SightMap.ResolveCarriedFloors`), as the serial pass did.
A light sample reads the character's cold record only once its light request is raised. **Observed** in `SightMap.FullDaylight`.
At full daylight all slots get 1. Living players consume their requests and NPCs keep theirs until the daylight falls below their threshold.
SlowWorld systems run serially in system order; inside one, a pass over independent items may fan out on the workers (`World.ParallelFor`) when
each item only reads shared state and writes its own entry, and everything order-dependent (budgets, registries, events, RNG keys, physics
bodies) stays in a serial pass in the original order. So far: the roaming stand-ins ([population](#population)) and the ragdoll
look (`RagdollSystem.PrepareAll`, 32 slots a job: each slot's wanted parts, a carried body's hang from its carrier's animation, and the pins'
animated pose of a ragdoll keeping its mask), whose builds, budgets, pins and tiles then run serially in slot order; the factions-met look
(`FactionsMet`: two characters on their turn per job reading the position and faction columns, each listing the factions its side
does not know yet; the sides meet them serially in character and slot order); the first-aid needs of every character (`FirstAidSystem.BeginSweep`,
256 slots a job, then the needy listed in slot order); the status towns of the spotting pass (`ArrestSystem.UpdateStatusTowns`, 256 slots a job: each
character's town from its own place and held town, `AiSystem.StatusTownAt`, which the parallel think asks too, written to its own record; the nests' and owned
towns' lists it makes on first use are made before the jobs); and the flag sweeps that look at one test of every character and work the few that pass
(`SlotFinder`: from 4,096 slots the test runs in blocks of 512 on the workers, and the caller works the slots found serially in slot order; the
test only reads, and the work is the old loop's body, so the result is the scan's; a test that first asks for a column flag, or that can
hold only for the down or for a few flags (`SlotGate`), is run only on the columns' hits, "Slot sweeps" above).
The look itself stays serial ([server scaling](#server-scaling), "Serial decision look").
On a server the town, loot, warden and arrest goals' looks, the Medic goal's and the decision look's job finders fan out too (`TownGoals.Look`,
`LootGoals.Look`, `KidnapGoals.Look`, `WardenGoals.Look`, `ArrestGoals.Look`, `MedicGoalRound`, `MedicJobRound`, `ProductionJobRound`).
See [server scaling](#server-scaling) under "Look rounds" for proposals and grants.

Effects sort by `(target,source,system,sequence)`; spatial-neighbour iteration order is fixed.
The neighbour grid (`SpatialGrid`) is built in Schedule from the last tick's alive and position columns and only read after: the living characters
sorted by (cell, slot), with each entry's slot, X and Z kept beside the sorted pairs in that order. `Query` visits every character of the cells
the circle overlaps, column by column, the rows ascending (a column crossing row 0 has its negative rows first), then by slot; `QueryWithin`
visits the same ones in the same order less those with `dx * dx + dz * dz > radius * radius` (float, read from the grid's columns, not the table).
It tests 64 entries of a run into a hit mask, eight a step with 256-bit vectors and four with 128-bit ones (each lane the scalar test's
operations in its order, no fused multiply-add, so the mask is the same on every CPU), and visits the hits lowest first.
Only visitors that turn those away themselves before changing anything are on it: the look's gather and the fight steering's nearest bodies.
**Observed** in `SpatialGrid.SortLiving`. A full grid merges sparse cell changes into the previous order and rereads all exact positions.
The first build, a preceding subset search and widespread changes use a full sort.
Commands apply by tick and queue order. Simplification: the original drains a character's command deque from its head each frame; the head is accepted or refused by `FUN_1405d0db0` and a refusal blocks everything behind it and is retried every frame (`FUN_1405d2c30`:15-41, **Verified**), while Meitou's `CommandQueue.TakeDue` removes every due command and a consumer that does not apply one drops it. In-tick orders use serial `World.Defer`; deferred orders
precede host orders for their due tick. No concurrent host enqueue may alter that ordering.
Randomness: stateless `Rng.Hash(seed,entityKey,purpose,counter)`; changing purpose/salt changes rolls.
The chances a player can try again by loading a save (dialogue, theft, fence, stealth knockout, kidnapping, lock picking, a craft's critical) roll from `World.RollSeed`, which the host mixes anew at every load (`World.FreshRolls`, #4307), except with `--seed` or a benchmark; the tick and the roll counters start at 0 on a load, so with the save's own seed they came out the same each time.
The schedule lists the slots that take a turn this tick (`PhaseSlots`, from the alive, dormant and step columns, 64 slots a step): those alive as of the last tick
and stepping, and those of them not dormant, ascending. A parallel phase's loop walks its partition's part of a list (`World.Awake`, `World.Stepping`) instead of
testing every slot of the range; none of the three columns changes between the schedule and the commit, so the lists are the per-slot tests' answers.
Worker partitions (engine choice): up to `Threads x PartitionsPerThread` (8), each holding the same number of awake slots, at least `MinPartitionSize` (4:
**Observed** on a server with 30 seats whose ticks step some 150 awake characters, 12 threads, the think, move and act phases together took 1.07 ms at 32,
0.86 ms at 8 and 0.72 ms at 4, against 0.71 to 0.75 ms for 24 ranges of equal width; a phase lasts as long as its slowest partition). The ranges are cut at awake slots and together cover every slot in use, so a loop over a range still sees each slot once.
Ranges of equal width were uneven (a busy town's characters sit in neighbouring slots, a far region's skip their turn): **Observed** on a server with 28 to 32
players, 20 equal ranges, the slowest range took 1.5 of the 2.0 ms the parallel phases ran. The effects are sorted before the commit, so the cut changes no result. The caller runs partitions
alongside `threads - 1` above-normal helpers that spin briefly between phases (50 us; up to 1 ms from the first think to the last act, `WorkerPool.BeginBurst`,
so a phase does not start by waking the helpers the one before left idle; on a server with five threads or more one helper spins
up to 1 ms between jobs all tick and wakes the others, `WorkerPool.Warm`), then park, each on its own signal: a job wakes only the helpers it has numbers for, and
they wake side by side, not one after another through a shared lock. One thread means caller execution. Navmesh and foliage
build loops run on their own normal-priority threads (`NavBuildScheduler`, below the above-normal helpers) besides the calling thread, not the normal-priority thread pool.
Async path and population results enter at tick boundaries and a navmesh zone goes live when its build ends, also in the middle of a tick; arrival
timing is not repeatable in play. What play reads that no tick decides (**Observed**, code reading, #1056):
- Services on their own threads: `PopulationSettings.Background` (town, wild and roamer builds), `PathService` without `SynchronousPaths`,
  `RagdollGeometry` without `Synchronous` (zone gathers; `ZoneRead` gates a zone's loading), `NavMeshService` (zone builds).
- The host's frame loop (`NavStreamer.UpdateNav`): it asks for the navmesh of `PopulationSystem.ActiveZones` and `NavmeshWalkability.RouteZones`
  (aged 30 real seconds), drops zones unwanted for 120 real seconds, and sends `RepathCommand` at most once a real second. The population's
  `ZoneGate` (the zone's mesh is live) therefore follows frame and build timing; it is read by the zone loading (`PopulationSystem.Accepted`),
  the town and wild loads and the roamers' `Ready`.
- Per-player inputs: `World.ViewPosition` (the camera eye) and `World.NearRadius` decide who the [far cadence](#far-cadence) steps, so two
  machines with another camera or NPC View Range step other characters from the first tick.

What a surface times, it times in world ticks: the world tells its walkability each tick's number and length (`IWalkability.TickStarts`), and the
navmesh forgets a goal found unreachable after `UnreachableSeconds` (10) of game time, so with synchronous paths the same tick gets the same route.

Determinism tests use synchronous services; the headless probes' building collision too
(`RagdollGeometry.Synchronous`): with zones gathered on a worker, whether a zone was in by a tick depended on the machine's load, and a sight ray it
blocks changed the look (**Observed**, #803's save, 300 + 1500 ticks: 2 runs in 48 under load ended on the hash every synchronous run gives). `PathService` runs 2-4 threads (a quarter of the cores) taking requests within 1000 units first, plus one taking only those, and drops a
request its character replaced before a thread took it up; F12's sim rows show the requests waiting. A server's service queues per owner ([server scaling](#server-scaling)).

`StateHash` is ordered, includes slot/generation/free-list and hashed subsystem state, normalizes
negative zero, and is a diagnostic rather than gameplay work. Golden scenarios must agree at
1/4/16 threads before pins change. The simulation and its wandering fixture use CoreMathSharp's correctly rounded float transcendentals,
including the angles used to construct rotations. `GoldenHashTests.Scripted_scenarios_hash_as_pinned` compares every platform against one table.
**Verified** for the 22 scripted scenarios (114 checkpoints) on Windows x64 and Linux ARM64 (#1656); the `ranged` pins, retaken after the
crossbow aim change (#1851), are verified on Linux x64 only.
The production fixture uses town 1 so its generator, battery and powered workshop share a grid. Snapshots expose living-character
identity, appearance, transform, animation, faction/squad/player/selection and body status;
selected characters also expose skills, inventory and path. Host reads double-buffered active
zones within the frame after ticks. Null appearances draw markers.

## World model

Dependencies: Core ← Data ← Simulation ← Engine ← Game; Navigation/Rendering are sibling
libraries. Characters use hot double buffers plus cold objects; squads/platoons use sorted
registries. The last tick's positions and alive and dormant flags are also held as columns (`HotColumns`: one array per value, by slot; engine
choice), which a pass that asks only where the characters are reads instead of the 80-byte rows. `CharacterTable.BeginTick` fills them from
`Previous`; inside a tick no phase writes a position there and the flags' writers (`SetDormant`, `Suspend`, `Resume`) write the column too, so
from a tick's start to its end they equal the rows. Between ticks they are stale; they are not saved or hashed. The cold values the slot sweeps test
first are columns too (`ColdColumns`, one byte per slot and value; engine choice): player, in combat, fleeing, carried, has a mind, slave state,
kidnap victim, patrol goal or front order, potential operator or gunner, mouth occupied, and whether a lock pick, lock forcing, bash, door lock job, door walk, shackle job or ground pick-up is set. A `CharacterCold` is bound
to its slot when `Spawn` takes it (its values are copied in; an object initialiser runs before there is a slot) and unbound when `Remove` frees the
slot (its bytes become 0); while bound, those properties' setters write the slot's byte, so a column always equals the records, whoever writes them,
and a free slot reads 0. A setter writes only its own slot's byte, so the parallel phases may set their own characters' values. Not saved or hashed.
**Observed** in `DecisionSystem`, `TownDutySystem` and `CarrySystem`. Setters flag off-turn decisions, orders due for a hold check,
ditch or fetch requests and free bodies by kind. The finders check medical state and claims live. Occupancy changes refresh the occupied
cage list in fixture order. Between full passes, `PatrolWaiting` resolves the current leader and draw points in squad ID order.
Faction and squad have integer columns (`ColdColumns`). `(slot,generation)` IDs and the free list participate in hashes. Static typed data
views are built over `GameRecord` once; missing fields use documented defaults. Population shares
factories/database/relations and lazy body/combat/item assembly. Research owns original formulas.

### Shared predicates

`CharacterFacts` holds one member per original predicate, named and cited after it; merge by original function, not by English word. **Verified** (by reading each copy
against the decompile): `Down` (`Character` slot 6, `FUN_1405c9e10`: out cold, dead, playing dead, carried; a whole ragdoll only ever exists for an incapacitated or carried character, so
the ragdoll test adds nothing) is one definition for the carry, dialogue, squad-intact, combat-mode and snapshot reads; `TargetDown` (state 7, `FUN_14099a5a0`) and the capture
finders' KO / crawling tags (`CaptiveSystem.Down`) are different originals and stay apart. `Perceives` stands in for "on the sensed list" (`FUN_140853960`) for finders that walk it
(the medic's, the capture and carry finders): an entry, else the sight test for one the capped block lacks (engine). `GettingUp` is `+0x278`. `RegardsEnemy` is the whole of slot 125 ([combat](game/combat.md#enemy-test)); its lookerless overload (the faction relation, coexistence both
ways) is an engine reading for systems with no looker. The UI reads
`CharacterSnapshot.Down`, `CombatMode`, `CanOpenInventory`, `Conscious` (Set Free's precondition 125, `FUN_14099a480`, **Verified**; also `LockSystem`'s), `Standing` (not dead or out cold), `Animal` (`SquadRegistry.IsAnimal`, the animal repertoire) and `HostileToPlayer` (the interface's Hostile, `CharacterFacts.HostileToPlayer`: never the player's faction; the player faction's
`Relations.IsHostile`, fighting a player character, or regarding a sensed player character as an enemy, [ui-input](game/ui-input.md)), computed once in `CharacterFacts` and published; it never re-derives them, so a replica client without systems gets them from the snapshot. The menu's own offer rules (`FUN_140796f80`, `FUN_1407a6bc0`, [ui-input](game/ui-input.md)) stay in the UI. Left as engine stand-ins, not merged: `CarrySystem.Friendly` and `CrimeSystem.Friendly` (faction-level
"regards as friendly": the full slot 126 also reads squad memory and DC 52, `DialogueSystem.RegardsFriendly`), `IsEnemy` (looker-free), the fight flags `Fighting.cs` / `CombatSystem.Threats` computing
the immediate-threat reach inline (Unknown whether they match `FUN_1404378f0`'s gate test).

### Task eligibility

`TaskStart.Eligible(world, cold, row)` is the one start-time test of the original's repertoire (`FUN_14060e840`, docs/game/ai-tasks.md "Planner"); a type with no TaskData row is allowed.
Meitou's `CharacterTask` is the act-out, the row is the `TaskType`: a pick-up is 225 for the order (246 kidnap), 148 for the rescue job, 238 foraging, 137 errands; operate 87 (97 training
dummy), haul 124, turret 146, prospect 150, build 2, door repair 95, dismantle 96, bed 98 / put in bed 99 / job 106, move 29, melee 5 (picked) or 16, a perma-job its own row, the implicit
jobs 242 / 153 / 275, pick lock 76, shackles 201 / 185 / 186 (putting shackles on has no row), set free 110, get in cage 107, open / close door 72 / 73, lock / unlock door 77 / 140, cut / break
lock 285 / 286, smash 226, item pick-up 3, container work 26 on a site (a walk only to it 29), put in cage 108, a warden's round 110 / 77 / 78. Used by `CarrySystem.CanCarry` (replaces its animal and imprisoned tests), every
start through `TaskStart.Start`, the lock orders' worker choice and the player's job `Runnable`. Consequences (the original's rows):
a crawler or one staying low (0x40, posture 1 or 2) can start only rows that register it (move, first aid, loot, talk, attacks, prospect, sleep; not carry, put down 69, stealth KO 228, Splint
Rigging 250, operate, build, repair, dismantle, put in bed, sit 275, ditch 242, set free 110, unlock door 140, put in cage 108, smash 226); an animal only 0x20 rows (so no bed, no carry,
no loot 26 / 177 / 42, no first aid, no operate, no medic, no lock, cage or door work but smashing 226; it may pick up items, 3 (Meitou: a player's animal only with the Advanced setting
"Animals pick up items", whose Faithful side is on and Meitou side (the default) off, `PlayerSystem.AnimalsPickUp`, and only into its bag, its grid being shut; a limb for its mouth always); job 289 is animal-only, so a human with that job never runs it).
Loot is 26 for the orders, 177 for NPC scavenging and 42 for an NPC arming itself. The engine's starts test their rows too ("Task starts"): a refused errand walk counts
as a walk that ended short (a lost walk, [engine goals](#engine-goals)); a refused standing task (`TaskStart.Become`) gives way to 14 Idleness, which every repertoire registers (a crippled
character does not wander, 24, after a flight or on its routine after an order). Shoo 158, ransack 216 and liberate 276 have TaskData rows and are tested.
The goal pick tests the goal's own row too (`PlanContext.TryPlan`, after the engine-run goals): a root row the repertoire lacks plans nothing, as the original's planner
(docs/game/ai-tasks.md "Leaving the night cage"), so a caravan's pack animals under its bar package never relax (214, 0x1). The seat claims (`TownPlaceClaims`) skip a
member that cannot use the seat: relaxing needs 214, staying home and sitting around 221 (human only), so animals and crawlers take no chair (#968).
The rows of the dialogue's walks are the original's (**Verified**, the dialogue action switch `FUN_140680560`): action 2 orders 102 (`Task_TalktoPlayer`), so the
approach is 102; action 30 orders the speaker 213 and 112 on the person the target carries, which the target holds until the 213 lift snatches it (no drop: it never lies on the ground to be picked up again, #1784; a code mod's carrier of the speaker's own squad lets go, as the lift refuses a body its own squad carries), action 29 240 and 112, so the arrest's takeover lift is 213 and
its cage walk 112. 126, 205 and 206 have no TaskData, and nothing starts them. The AI's own starts (`TaskStart.StartOwn`) are not tested: its planner chose the row. Not yet routed through it: the trade and talk orders. A caging ends the task through
`TaskStart.End(Stopped)` (`FixtureRegistry.Imprison`), so production's and construction's `Able` and the beds' `CanWalk` test no cage: their rows do not register the caged repertoires. The medic finder keeps its own imprisoned refusal because rows 25 / 58 register the imprisoned repertoire.
A fight is row 5 when the player picked the target, 13 for a defence, else 16 (13 and 16 register the same repertoires).

### Task starts

`TaskStart.Start(world, slot, TaskRequest)` (serial phases) is the one start path. In order: the row must be `Eligible`; a goal's or reaction's start (`TaskSource.Goal`,
`Reaction`) that is no step of a follow row is refused while an NPC's order holds the character (`StartResult.Ordered`, `DecisionSystem.Ordered`, [order queue](#order-queue);
`TaskStart.Walk` refuses it before its destination test, so the order's walk is not stood); a fight ends (the original's new task drops the fight task,
[combat](game/combat.md#fight-lifecycle-and-orders)); the task before ends through its handler (`TaskEnd.Replaced`: it lets go of its target, while the movement, the task and
the task it goes back to are the new start's); the provenance is recorded in `CharacterCold.Running` (`RunningTask`: act-out, row, `TaskSource`, job index or implicit flag,
target, site, tick, resume task); the act-out starts.
`TaskStart.End(world, slot, reason)` ends a task and drops its provenance: `TaskEnd.Stopped` from outside the act-out (the Stop order, a squad mate lifted awake, a leg giving out and the dialogue's DA 6, 7, 34, 55 and 57 run the stop `BodySystem.Stop`, `FUN_1405c8330`, which keeps the order queue, its front waiting to start again (recruiting and dismissal do the same, their duties let go), [ragdolls](game/ragdolls.md#forced-crawl); then idle);
`TaskEnd.Done` the act-out's own end (a treatment, carry, site's or machine's work, haul trip, prospecting, a job's follow: the handler lets go, then the character takes up
`RunningTask.Resume`, engine; one the [decision step](#decision-step) decides stands idle; every end also sets the replan bit). Walks (bed, item work) end by standing; their provenance then no longer runs the task. A lock order's worker (lock, shackle, cage, door, force work)
stands at its work and its provenance runs `Idle` from then (`LockSystem.AtWork`), so the next start ends the work through the lock handler (a move order given at a cage walks away). Each `CharacterTask` has one
`ITaskHandler` (Start, End, Done), registered by its system in its `ITaskOwner.RegisterTasks` into `World.Tasks` (only there; a later system's replaces an earlier one's); a task without one is set as is. Owners: movement
(GoTo, Follow, Idle, Wander), combat (Attack), first aid (Treat, Rest), carry (PickUp, PutDown, Loot, StealthKo), production (Operate, Haul, Prospect), construction (Build, Dismantle,
DeliverMaterials, FetchMaterials), beds (Sleep). A row may have its own handler, which takes that row's starts and ends whatever its act-out (the task before is ended through its running row's
handler): the lock system's rows (lock, shackle, cage, door and round work), the beds' put-in rows 99 / 106, the player system's rows 3 (item pick-up) and 26 on a site (container work), the arrest system's
put in cage 108 and combat's body orders 65, 52, 147 and 116 ([order queue](#order-queue)), all acted out by a walk (`GoTo`) or in place (`Idle`). `TaskRequest.Detail` carries an act-out's own parameters (a shackle job, a ground item, a round). A builder's
delivering, fetching and dismantling are steps of one act-out (`TaskStart.ActOut`): `RunningTask.Runs` and the debug check treat them as Build.
- Routed through it: move, follow and bodyguard (order and job), stop, every fight (`AttackOrder`: picked is an order, `Defensive` a reaction, else a goal), First Aid, Splint, the Medic
  button, medic, robotics and splint jobs, the Medic and Fixing Legs goals' treatments, Rest, pick up, kidnap, loot, open inventory, stealth KO and put down orders, the lifts and drops of errands and town duties, rescue
  (job, button, goals 148 / 142), kidnappers' and guards' lifts (`BeginPickUp`), foraging, NPC scavenging and arming, the operate, turret, haul and prospect orders, the production list jobs
  (87, 97, 124, 152, 234, the engineer 125) and implicit jobs (242, 153, 275), the build, repair, door repair and dismantle orders, the bed orders and job 106, the lock, shackle, cage,
  door and force orders, item pick-up and container walks, put in cage; the engine's starts: crime fights and the arrest mates' fights
  (`AttackOrder.Source`: `Npc`; an NPC's attack on sight is its AI's goal fight, `Goal`), kidnappers' lifts (68) and 168's lifts (170), captive jobs'
  walks (the row of their task, `CaptiveSystem.RowOf`), the ditch's and the fetch's walks (the plan step's row), the [engine goals'](#engine-goals) act-outs on their goal's row (smell hunts 176, NPC looting and arming, the wardens' goals, arrests 204, escapes, town goals), flight (35, then wander 24), NPC arming walks (42); the engine's orders' act-outs start with `TaskSource.Order` ([order queue](#order-queue)). Engine walks go through `TaskStart.Walk` (`TaskRequest.Goal`: as given, or
  `Point` onto the floor, at `Mode`; one to a building shut to the walker is refused, `StartResult.Inaccessible`, as the original's plan walk:
  [locks](game/locks.md#doors)); engine standing tasks (idle, wander, a follow of the squad's leader) through `TaskStart.Become` (the movement's handler stops the character on it).
  Sources: a package goal's act-out (town duties, captive jobs, kidnap, smell, food) `Goal`; an engine rule (flight, crime) `Npc`.
- Not serial: the AI's think (parallel, its own slot) starts its goals' walks and standing tasks with `TaskStart.StartOwn`: the provenance (row: the goal's, source `Goal`) and the
  walk or stand are written on the slot only; no fight or task before it is ended and no handler runs (the AI acts out nothing for a fighting character, and its tasks hold nothing). Its repertoire
  is not tested (the AI's planner chose the row). It does nothing while the character's order holds it. Same timing as before at any thread count.
- Engine starts of `TaskSource.Npc` are not refused: those that are no order in the original test `DecisionSystem.Ordered` themselves ([order queue](#order-queue)).
- An act-out's own system moves its character on with `TaskStart.Step` (another task of the act-out, or back to a standing task), `TaskStart.StepTo` (its next walk) and
  `TaskStart.Stand` (stop, idle): any phase, its own slot, provenance kept (it then no longer runs the task). These are the walks' arrivals and give-ups, a failed or blocked path, a
  follow whose target or leader is gone, a builder's steps, a bed reached, a fight's end (`CombatSystem.EndFight`: idle, a follow row's provenance kept for `FollowResume`), an NPC's
  stand-down back to its routine (`AggroSystem`), a knock-out (`BodySystem`), a caged character held
  in place (`FixtureRegistry`).
- Engine starts end the fight and the task before as any start does (a flight's run stops the fight at once, a dialogue act's walk ends it). An errand's own walks would end a fight
  its character is in, so they wait for it: a ditch steps nothing while its member fights (engine choice, the
  original's priority-3 reactions beat these goals).
- Provenance is the only job mark: `PermaJobs.ListJob` is the production pick's list job (its index) or implicit job it runs (not a follow row's fight step), which the implicit jobs and the circle
  break read; a list edit moves any job provenance's index (one whose job left the list keeps running with index -1). The task an act-out goes back to is `RunningTask.Resume`, for the
  characters the decision step does not decide: following or wandering when it did that, else idle (`TaskStart.Standing`); a medic or builder
  already at it keeps its own (`TaskStart.ResumeOf`).
- Engine: a fight ended in a serial phase clears both combat state arrays (`CombatSystem.Live` tells which one is current: the slow-world swap changes it).
- Debug builds check at each tick's end that every task change went through the start path (`TaskStart.CheckStarts`): `Start`, `End`, `StartOwn`, `Step`, `StepTo` and `Stand`
  stamp the task they set (`CharacterCold.TaskSet`, by `CharacterTable.Ticks`); a builder's switch between the steps of its act-out passes too. Exempt: a handler's own `Start` body
  (stamped once it returns), and a character spawned or loaded this tick (`PopulationSystem`, `PopulationStored`, `SavedPopulation` and `FixtureRegistry.Bind` set the first task of a
  new slot, which the check skips).
- **A fight under another task** (Meitou only; **Verified** by reading `CombatSystem.Act`, `PursuitSystem`): a start that overwrites a fighter's task without ending its fight (no start
  does any more) leaves `InCombat` and the fight target set. `CombatSystem.Act` does not read the task: the character keeps its target and
  re-picks, blocks and dodges, draws, and swings whenever a technique reaches the target; `PursuitSystem` and `CombatSystem.Move` steer only an `Attack` task, so the new task's walk
  moves it. The fight ends only when `Act` loses its task target or finds nothing left ([combat](game/combat.md#leaving-a-fight)), and `EndFight` then leaves the other task alone.

### Order queue

Each character's `CharacterCold.OrderQueue` (`OrderQueue`, the original's `+0x40` deque; [precedence](game/ai-tasks.md#precedence)) holds its orders as `OrderEntry` (row,
owning `IOrderOwner`, target, site, point, owner detail, and `TaskPoint`: the point the original's order goal is made at, a ground move's or a
building's on a quick right click, `OrderCommand.Clicked`, [orders' points](game/ai-tasks.md#slave-work-shout-and-capture)): the front is the order in hand.
Every order command (`OrderCommand`) goes through `PlayerOrders.Give`. The giver's check comes first (`OrderRefusal`, `FUN_1405d1940`, [order givers](game/ai-tasks.md#order-givers)): an order the character
lacks the arm or the kit for is refused with its line and leaves the queue and the task as they are, whether or not `Queued`. Else without `Queued`
(Shift) the queue is cleared, as the original's order giver `FUN_1405d20d0`; the order is queued; at the front it starts through its owner when `PlayerOrders.CanRun` says so (the row's repertoire, then
the owner's pure `IOrderOwner.CanRun`: `Run`, `Blocked` with its failure text, or `Gone` when its target or site no longer fits the verb; then the plan's
first step, `ListTests.OrderBlocked`: the first list B entry `RowStates` evaluates that fails (the walk left out) with no provider in the character's
repertoire that leads to a step (`ListTests.ProviderSearch`, the planner's rules) blocks it with that state's line, `StateFailureLines`, so a Follow on a downed character
waits silently until it is up; one with a provider is a step the act-out carries out first, the row's list B tested once the entry it provides holds:
`OrderEntry.Planned`, `OrderEntry.RowRuns`).
- On a server (`Settings.Server`) a character with 100 orders takes no more with Shift (`OrderQueue.Most`; engine choice: the original has no limit, **Verified**
  `FUN_140508380`, loading `FUN_1405092d0`, and single player keeps none): the order giver passes it over (`OrderGiver.TakesNone`) without a message, and `PlayerOrders.Give` refuses whatever else is queued. The body's own front orders
  (`GiveFront`) still go in. A load takes at most 100 into the second list. A save writes every queue in full and the chooser ranks the whole second list, so
  without the limit one player with an automatic clicker held up the whole server (**Observed**, 20 characters, 1,000 Shift clicks a second): a save took 2.6 s after 32 s of
  clicking and 27 s after 4 minutes (0.2 s without), and a server started from the first of those saves ran no tick once that player's clan was back.
- A blocked front shows its text (a bark, or a posted message) and stays queued; the character's jobs, goals and reactions go on (S5). `Gone` pops it,
  except a front not started whose target character or site resolves to nothing now and whose plan fails on that (`ListTests.BlockedOnGone`): it stays blocked, as the
  original's order keeps its hand ([vanished targets](game/ai-tasks.md#precedence)).
- A front that is done or whose desire is 0 leaves before it starts (`PlayerOrders.TryFront`), as First Aid on a healthy person and the Medic button with nobody to treat. When an
  order that emptied the queue starts nothing, blocked or gone, the task of the order it replaced ends (`PlayerOrders.EndReplaced`), so a walker stops
  ([orders with nothing to do](game/ai-tasks.md#order-givers)).
  An order given to a character out cold waits queued (the chooser does not run while it is carried, out cold or dead, `DecisionSystem.Down`, for the player's
  characters too) and is wiped when it wakes outside a bed or cage (the wake's get-up order has the clear flag, below).
- **The body's orders** (`Combat.BodyOrders`, the original's engine order givers, [order givers](game/ai-tasks.md#order-givers); any character, the player's
  included; owner and row handler for 65, 52, 147 and 116; not saved; they release no duty, `OrderEntry.Interrupts`, and keep an NPC's routine). The combat body
  step (parallel, own slot) notes in `CharacterCold.BodyEvents` what the body did, and `BodyOrders.Pass` (combat's slow world, serial) acts on it:
  going down (knocked out or dead) wipes the queue, the second list and an AI's plan and goal, the jobs kept (`PlayerOrders.Wipe`; being picked up
  does the same in `CarrySystem.Link`); waking (on the periodic turn after the knockout
  ended, [staying low](game/ragdolls.md#staying-low)) gives 65 Getting up (an animal, or waking standing) or 52 (waking staying low or crawling) with the clear flag,
  none in a bed or cage and, while carried, only once put down (the original pushes none while carried, `FUN_140598c20` false, and pushes it every
  tick its WHOLE ragdoll is on and it is able, so the first tick after the put-down; the owed wake is not saved, as a load re-requests WHOLE only for
  a body out cold or dead, [ragdolls](game/ragdolls.md#saves): one that came round on a shoulder before the save gets none, **Observed** from those reads); a return to standing from staying low or crawling (Stand Up, a leg back up; not at a
  kneeling treatment; not in a bed or cage, engine) gives 65 with the clear flag unless one is queued. One stood by a standing order (sneak off, a
  speed) stands at once and starts its 65 at its next periodic turn, and an order given before clears it, so it goes with no get-up
  (`BodyOrders.StandByOrder`, `CharacterCold.GetUpWait`, not saved; [staying low](game/ragdolls.md#staying-low)). A flight
  ends when one of these starts (`PlayerOrders.BodyHolds`; **Verified**: its body task replaces `Task_Runaway`, `FUN_1405c6ec0`, and the replan after it
  chooses again, a new run starting from a new first leg, `FUN_14034b440`); a ditch ends;
  an [engine goal](#engine-goals) ends when one starts (`AiSystem.ReplanDuty`, as the original's replan; no duty goal commits). A stagger outside a fight (`CombatSystem.Stagger`, not getting up, not at a turret;
  a squadless NPC too, whose ended front leaves the queue without a chooser, `PlayerOrders.DropEnded`, **Verified** slot 27 `FUN_1405c7c30` → `FUN_14050d920`) pushes 147 Stumbling to the front (`PlayerOrders.GiveFront`): the running front waits behind it unstarted and is started again from its
  start afterwards; 147 starts with no repertoire or list test (`OrderEntry.Forced`, `TaskRequest.Forced`); a blow during a running stumble adds another front
  147 that takes the running stumble over, the older one ending at once after it. A failed kidnap of a sleeper gives 116 with the clear flag
  (`CarrySystem.Kidnap`), which leaves the queue at once as the kidnap has got it out of bed. Each acts out standing in place (`Idle` under its row) until the
  body's hold ends: 65 / 52 the get-up's `GettingUpUntil` (set at the wake by the body step), 147 the stumble's `StaggeredUntil` (at once without a clip), which any end of the stumble's task cuts short with the clip (`BodyOrders` `End`,
  `CombatSystem.EndStumble`: an order that clears the queue, a task that replaces it, a wipe, and above all the character's next look, which ends a
  running stumble before the order step, `BodyOrders.UpdateEnds`: [stagger outside a fight](game/combat.md#fight-lifecycle-and-orders));
  65 and 52 start nothing in a bed or cage and leave.
- `PlayerOrders.Runs`: the front started and its task's provenance is an order's that runs the task (a move also needs `OrderMove`) and the handler is not `Done`. Lock work and item or
  container work done in place (`Idle`) report `Done` once the character holds no work.
- A front whose task ended leaves the queue (a move's arrival in the character's own partition, `PlayerOrders.Arrived`, which also starts a queued move at once as the move-only
  queue did; `TaskEnd.Done`; else the decision step, `PlayerOrders.Prepare`) and the next is tried at once. An interrupted move drops the queue (as `GoTo`/`Stop` dropped queued moves),
  so does `TaskEnd.Stopped` of a running front (a stop that keeps the queue sets the front back first, `PlayerOrders.Interrupt`); a start from another source replacing the running front pops it (a follow order's fight before its row runs does not). A move whose walk finds no path or is given
  up blocked leaves the queue alone and the next order is tried at the decision step (`PlayerOrders.WalkFailed`: the mover has no path, so state 1 holds).
- A body order's stand in place (65, 52, 116, [ragdolls](game/ragdolls.md)) ends at the character's look once its hold is over, before the pops (`BodyOrders.UpdateEnds`,
  `TaskEnd.Done`), as `Task_GetUp` ends itself. Any other stand in place (`Idle`) for an order ends as its order leaves the queue with its act-out done
  (`PlayerOrders.StandsOver`): a get-up given when the hold is already over (one that woke on a shoulder, at the put-down), an item taken at the character's feet, work at a lock
  or a container. Left running, its order provenance would outlast the order: a player-faction mind's goal (an obedient slave's Follow slavemaster 171) could not start over
  it, and the chooser would not be asked again (`DecisionSystem.TurnAsks`), so a job that could not start at that moment waited for a replan (an attack, an order).
- After `Give` the decision step ([below](#decision-step)) asks the front again as its source 1: a blocked one falls through to goals and jobs there.
- A done front leaves before it is asked (`PlayerOrders.PopDone`, `ListTests.OrderDone`: its row's list A, effect test and finished test, the original's
  order step, [finished tests](game/ai-tasks.md#finished-tests)), and so does one whose desire is 0 or less (`OrderDesire`: a first aid or splint order with no kit, a lift
  order once the body is carried) and a running one whose list B fails while its own row runs (`ListTests.OrderNeedsFail`; `OrderEntry.RowRuns`: list B held at its start, or the entry its plan's first step provides has held since, the plan step's end, [precedence](game/ai-tasks.md#precedence)).
  A follow order (31) running its row ends so when the followed character is attacked (16) or goes down (7): the follower falls through to its goals (15 Protect allies
  joins the fight) and does not follow again (`PlayerOrders.FollowRowRuns`; the guards' fight and the fight-step provenance are only for a follow job, or a follow
  order given while its target is already threatened, whose fight is the step before its row; that order leaves once the fight is over if its target went down meanwhile);
  a running one ends its task (`TaskEnd.Done`) when its row is done or cannot run, while a desire of 0 leaves the act-out to its own end. The decision step tests this on every
  tick a character with a front steps (`PlayerOrders.PopsNow`) and decides it then; the desire of Attack All (16), which runs its finder, only on the think's turn. So a pick order on a lock already open leaves at once. A move leaves within 12 of its point
  and its walk goes on (`Task_Move`'s end stops the mover only once it is done), so the next order or job takes the walk over there.
- `PlayerOrders.Holds` (a pure read): the character holds an order, running, waiting or queued (the original's count `+0x60`; a front whose task ended is not counted). The
  implicit ditch job 242 runs only without one ([perma-jobs](game/ai-tasks.md#perma-jobs)). `PlayerOrders.Wins` (pure): the front runs or can start, so source 1 wins.
- A row needing no melee threat (`PlayerOrders.NeedsNoThreat`: `!158` in list B, of the orders only 146 Turret gunner) is blocked while `CombatSystem.ImmediateThreat` holds; at a
  decision its running order ends (`TaskEnd.Stopped`) and waits unstarted, so the gunner falls through to self-defence and mans the turret again once the threat is gone (S3).
  An owner's `IOrderOwner.StillHolds` does the same for its own start conditions (combat's and first aid's orders). An operate or gunner order (87, 146)
  whose machine loses power ends and leaves the queue by its list B (state 93, `RowStates`), silently, as the original's plan step ends and pops it
  (`FUN_14050d970` → `FUN_14050d7d0`, **Verified** by decompile; a power cut during the walk ends it once the row starts there); given unpowered it waits
  with "It needs electricity.".
  A Loot order (26) walks through a fight; once its window is open the loot ends (`TaskEnd.Done`, closing it) when the window closes or the
  [inventory pause](#inventory-pause)'s combat rule ends it (the original's at a threat within 40, `Task_Loot_Order`'s update,
  `CarrySystem.HoldWindow`, [carry-loot](game/carry-loot.md)).
- Group orders keep their pickers (the nearest or first character that can run it: pick up, loot, stealth KO, the turret, item pick-up, containers, lock work); only that character
  gets the order, none when nobody can run it. Per-character orders (move, follow, attack, first aid, splint, rest, the Medic and Rescue buttons, put down, operate, haul, prospect,
  build, repair, dismantle, beds, put in cage) queue blocked for whoever cannot run them.
- **Talk and Trade** are order 12 Talking (`DialogueOrders`, act-out `PlayerTalks`; [player conversation](game/dialogue.md#player-conversation)): `TalkOrder` gives it, Meitou's
  `OpenTrade` gives it with the detail `DialogueOrders.Trade` (saved as `meitou tjobK` 1). Its walk runs on its own Talk task, re-aimed on a moving target (a sleeper gets up first; a caged talker, whose repertoire has
  no row 29, waits blocked until the target is in talk range, row 12 being in the 0x45 repertoires); in talk range the
  queue and second list are emptied, the task ends and event 1 fires (or the trade opens). The menu's Talk To and the quick click give it to the nearest selected character that stands and is
  no animal (the original's menu gives it to every selected one through `FUN_1407f9e20`; one talker is the owner's choice). The interface gives both clearing the queue, Shift or not, as the original's givers do
  ([order givers](game/ai-tasks.md#order-givers)); `World.GiveOrder(queued: true)` appends one. DA_TRADE opens its window with no order (`OpenTradeNow`).
- **Escape** (the caged character's menu verb, and Alt + the quick click on it in another faction's unlocked cage, `CageClickOrder`) is order 207 Escape cage (`GetOutOrder` → `Locks.CageEscape`) for every selected character, the queue cleared, as the
  original's giver: done for one in no cage (list A `!79`), held while the cage is locked (list B `!54`) and the prisoner can neither unlock it (its own cage), cut nor pick it ([locks](game/locks.md)), else Task_GetOutOfCage's leave with the escape flag.
- **Shoot At** is order 235 (`ShootAtOrder` → `Combat.ShootAt`) for every selected character, the menu clearing the queue and the quick click appending it (so behind
  a running 146 order, which never finishes, it waits): it runs only on a manned turret (list B 145, `RowStates`), where it takes over the operate task as row 235,
  the turret's target choice reading its target; it ends when the target is down (list A 7) or the gunner stops manning, and the operate task ends with it.
- **Corpse Disposal** is order 136 (`DisposeCorpseOrder` → `ProductionSystem.CorpseOrders`) on the clicked machine for every selected character (menu and quick click,
  the queue cleared): done at once for one carrying nothing (list A 100), held for one carrying a living body (99 fails), else the walk to that machine is its task and
  the corpse errand feeds the body in there; a walk that ends short ends it.
- **Stop** is no order in the original either
  (`FUN_1407f6470`, [what clears the queue](game/ai-tasks.md#what-clears-the-queue)): it wipes the queue, the second list and the goal (`PlayerOrders.Wipe`) and ends the task.
- `World.CanOrder(row, actor, target, site, point)` / `CanOrder(OrderEntry, actor)` -> `(Can, Why)` is `PlayerOrders.CanRun` as a pure read between ticks (a `Gone` verdict is `false` with no text); the queue's start and bark use the same read. It is not a menu filter (decision D5): the original's menu offers its verbs (operate, build, dismantle, prospect, ...) without testing the character and lets the order fail with its text, so Meitou's does too; no verb is greyed. Planned native multiplayer can call it on the host to gate guest commands.
- Every `OrderCommand` also applies while paused (`World.ApplyPausedInterfaceCommands`, through every `IOrderOwner`'s inputs).
- **Any character** holds orders on the same path. An NPC's queue is asked by the [decision step](#decision-step) as source 1 alone while its chooser runs
  (`DecisionSystem.TakesOrders`: it has a squad, is not carried and is neither out cold nor dead; playing dead, posture 3, counts as awake; in a bed or a cage it runs;
  its mind plays no part), as the original's AI update
  runs the task system only with a platoon (`FUN_1405112b0`) and not while carried or down (`FUN_1405d00b0`); `Give` starts its front at once only then, else it waits queued.
  While the front runs (`PlayerOrders.Wins`) `CharacterCold.OrderWins` is set (by the decision step and `Give`, serial; hashed while set, not saved; cleared for a character the
  step decides), and `DecisionSystem.Ordered` (the flag while the queue holds an order) keeps everything else off the character, as the original's order step comes before every
  goal, 32 and committed goals included ([precedence](game/ai-tasks.md#precedence)): the AI (`AiSystem.Holds`, `ChooserRuns`, `TaskStart.StartOwn`); a goal's or reaction's start
  ([task starts](#task-starts): the AI's, retaliation's and the duties' deferred fights and walks); retaliation's own defence (it answers as a player character
  does); the flight step, which also ends a running flight; the stand-down after a fight; the free tests of the plan steps' errands and the engine's own pickers (the ditch and fetch
  steps, the shut-in leave, the arrest's spotting guard and bounty hunter); and an engine reaction that is no order (`TaskSource.Npc`): a caught thief's watcher getting up from rest. The dialogue's acts ([dialogue](#dialogue)), the body's orders above and the arrest orders are orders of the receiver's queue. An
  owner's order may repeat (`IOrderOwner.Repeats`): when its task ends it waits unstarted at the front for its next step instead of leaving (22, 101, 248), until its
  row's done test, its desire or its owner's check ends it. A blocked front waits, the AI going on with its goals meanwhile, and is tried again at the think turn ([decision step](#decision-step)). Once the
  front no longer runs the mind chooses again at once; when it starts the mind's plan, goal and commitment go. An NPC's queue is not saved, and an NPC keeps a replan bit only
  while it holds an order.
- **Duties let go** when an NPC's front starts, but for the body's orders (engine design; `PlayerOrders.TryFront`, serial, before the owner's `Start`): `World.ReleaseDuties` asks every system that
  is an `IDutyRelease` (found on the world's systems, nothing registered) to let the character go through its own give-up.
  The ditch drops its record; a body carried
  for one is let go where it stands (the unlink, no knock-out); an [engine goal](#engine-goals) ends (`DutyEnd.Order`, through the AI; a town goal lets its carried body go the same way); a door way is dropped and a bash
  errand stopped. Neither the dialogue nor a trade holds anyone. The engine goals and the plan steps' errands take no
  ordered character again (the chooser does not run, `DutyGoals` ends the goal, `AiSystem.Holds` in the errands' free tests).
- **Routine after an order** (engine design): an NPC with no mind (no squad) keeps the routine it was on at the start, wandering or
  following its leader (`CharacterCold.OrderRoutine`, `OrderStep.KeepRoutine`), and takes it up again once its order no longer holds it, if it then stands idle,
  awake and held by nothing (`OrderStep.BackToRoutine`; it waits while the order's task goes on, a move's walk after the move left the
  queue). A full mind chooses again instead.
- **Orders of several steps** (`IOrderSteps`, the arrest orders 240, 213, 112): the original plans the front again on every update, so the end of one task of its plan
  is not the order's. While the owner's act-out goes on between two tasks the front still runs (`PlayerOrders.Runs`), and the plan step asks the order row's list B
  only while a task of that row runs (a provider step's, or none between steps, is not asked).
- **Engine order givers** (rows, receivers and clear flags as the original's, [order givers](game/ai-tasks.md#order-givers)): DA 29 (`ArrestSystem.OrderArrest`: 240 then 112
  queued, else 4, which `CombatSystem` owns), DA 10 / 30 / 40 (`ArrestSystem.TakeOver`: 213 then 112 queued); the arrest system also gives DA 29's orders for its engine
  arrest in a world without dialogue events; 133 to a bailed, bought or released prisoner (`Locks.FreedPrisoner`, the release's only when the releaser's faction books bounties
  or is the player's; the bail's 128 is not given, [economy 11.5](game/economy.md#115-bail-and-sentence)); 35 to the eater of a meal getting up ([eating on the
  ground](#captives)). Each is given through `PlayerOrders.Give`.
- The failure text is said only for a character of the player's faction that is not an animal (`PlayerOrders.Show`; the order step's vfunc `0x2d8` call in `FUN_140510920`,
  [precedence](game/ai-tasks.md#precedence)); anyone else's blocked order waits silently.
- Every owner takes any character's order (the order giver `FUN_1405d20d0` tests the faction only on its permanent path and the tasks none, **Verified**): moves,
  follows, attacks, build, repair and dismantle (the site, door and town are the site's own; the materials the builder's faction's stores), the machine orders and
  prospecting (87, 97, 124, 146, 150: a bench counts for the research only when the player owns it, the storages are the worker's faction's,
  `ProductionSystem.StoresFor`, and a prospect's result goes to the Prospecting window, as `Task_Prospecting`'s does), first aid, splint and rest, the Medic, Robotics
  and Rescue buttons' one look (58 / 57 / 148 as plain orders), lifts, kidnap, loot, opening an inventory or a container (26, 76: the window opens for whoever runs it,
  as `Task_Loot_Order`'s start `FUN_140354dc0` opens the interface's with no faction test, **Verified**), a door walk (72, 73, 76 on a door: the walker's own
  `CharacterCold.DoorWalk`), stealth KO, put down, beds, a ground pick-up (3), the rest of the lock work, put in cage (108), the arrest orders (240, 213, 112, 4), 133
  and 35. Their act-outs post and say the worker's own messages for the player's side only. The interface's pickers take the characters a command names, else the
  player's selection.
- Saved for player characters (`Saving/OrderSave`, in the character's GAMESTATE_AI record next to the perma-jobs; format and evidence: [save](formats/save.md#order-queue)): the queue front first,
  started or not, body orders too, as the original saves its deque as `tjob<i>`; only the queue, so the second list and a loaded queue not put in it yet are not written. A load reads
  the orders into `CharacterCold.SavedOrders` and starts nothing; the look puts them in the second list (`OrderSave.Restore`, as the loader `FUN_1405092d0` adds each through
  `FUN_1405086d0` without the permanent flag) the first time it meets the character, once every character and fixture they name is there; the chooser scores them from then on
  ([decision step](#decision-step)). Left out: a row no system owns, a target character or site that is not in the world, a handle that names nothing, ground-item pick-ups (a runtime
  item id) and the Medic / Rescue buttons' one-shot looks. An owner with a detail (`IOrderOwner.SaveKind` / `LoadDetail`) codes it in Meitou's own key. Before an order is first checked,
  its owner readies what its live command would (`IOrderOwner.Restored`): production makes the machine of a rock, town dummy or seat, which no
  save holds, and of a town's bench, which has none until an order or a worker comes (without it the operate order
  was `Gone` and a miner stood idle after a load, #598). Of the add function's job-form remaps Meitou makes all but 146 → 234 (`OrderSave.LoadedRow`; 136 → 137 has no loaded 137 entry yet, so it is dropped, [loaded entries](game/ai-tasks.md#precedence)). Hashed as the move-only
  queue was while it holds only that (nothing, a started order alone, started moves), else under its own mark.

### Decision step

Every character with a squad runs one chooser, the original's `FUN_140510ef0` (`Ladder.Run`, [precedence](game/ai-tasks.md#precedence)), player or NPC, one ladder per think. Its
rungs: the order step, committed above priority 2, the second list (`CharacterCold.SecondList`, `+0x70`: a loaded queue's orders; the look
scores each, desire x 1, x1.25 for the one running, a done one skipped; the load appends the entries in saved order (`FUN_1405092d0` → `FUN_1405086d0`) and the scorer
bumps a later equal score by 0.0001 (`FUN_14050df10`), so of equal desires the last saved starts first (Verified, decompile); with a job list they are picked at the urgent pass after the
urgent jobs, before 32 and the tier; the serial pass starts the winner through its owner, and no completion pops it; the plan step ends a running one's task as a front's,
and one whose task ended done or whose start ran nothing is spent, scoring 0, so a body order with no list A is not taken again at once (engine); emptied by an order without
Shift, a knock-out, being picked up, a get-up's or a body order's clear, the stop `BodySystem.Stop` and enslaving; the jobs panel does not show it, as the original's reads the job list
only), the urgent job pass (its pick takes the second list
and an obeying NPC's 187 Slave goals), the priority-3 tier (the second list's leftovers first, so a tie goes to the tier's goals), committed above 1, the full job pass (list jobs,
implicit jobs, then the 187 goals), the priority-2 tier, committed above 0, the priority-1 tier, the default task (14 Idleness for the player's faction, the IDLE plan for an
NPC), the mover reset. A tier scores the AI's goals (`TierRungs`: the squad blackboard's requests of the tier, [requests](game/ai.md#requests); role list, own lists, 32) with the goal sources of its step; a goal with nothing to do now is dropped
(`PlanContext.GivesNothingNow`, `FUN_14050df10`; of the goals base data lists with a desire only 14 and 45). The routes: a player-faction mind (`AiMind.PlayerSide`, every member
of a player's squad of the player's faction, not a prisoner it keeps) the ladder with its sources, 32, the own-list types in `Ladder.OnRungs` (243) and, obeying, its master's Slave
goals (`AiSystem.ThinkPlayer`; the other own-list goals weigh 0 and stay with their sources). Its winning goal is acted out as an NPC's (`AiSystem.ActChosen`) while nothing else holds it
(`PlayerSideHold.Free`: not imprisoned, carried or down), and holds it (`PlayerSideHold.Holds`, the look due on its turn) until an order, a job or a higher goal
ends it (`OrderStep.TakeOver`, `DutyEnd`); a goal over an order's or a job's task ends that task in the serial step and acts at the next tick; a source's win ends the goal (`DutyGoals.Leave`);
an autonomous squad's member the same, its role list its package's (`AiSystem.PlayerSideRoles`); an NPC the full ladder (`AiSystem.ThinkNpc`)
on whatever task, in a fight it did not start, on a flight and in its cage, but while it is carried or down or its order holds it (`ChooserRuns`); the winner is acted out on a task the
AI runs, or on its list job's (`AiSystem.RunsListJob`: a job's pick leaves its goal, a goal that wins ends the job's task first, as a player-faction mind's), from the cage, or over
a task an engine system runs (`ActOverEngineTask`, [AI](#ai)); no mind (tests only) the sources' rungs. Three
phases, no source ever called from the think:
- **Look** (`DecisionSystem.Look`, serial, end of the schedule step): a character the chooser runs for (`TakesOrders`: a squad, not carried, out cold or dead) that a source
  concerns (a player character, a player-faction mind, an order or a job list) and that is due (its think turn, `ThinkEveryTicks` anchored at tick + slot, for a player
  character only while `TurnAsks`; its replan bit, used up here; its mind's; an order that held it; a front not tried, ended or leaving now) gets a `ChooserRow`: the order
  pops (`PlayerOrders.Prepare`), then each source's `CanRun` and a goal source's score. A character of the player's faction (`DecisionSystem.Decides`: `IsPlayer` or a
  player-faction mind) is asked every source, any other the order step and the job passes. Serial because the sources keep scratch and caches ([server scaling](#server-scaling)).
- **Think** (parallel, `AiSystem.Think`, or `DecisionSystem.ThinkWithoutMind` for a row with no mind): the ladder over the row; writes only its own row and mind.
- **Starts** (`DecisionSystem.Run`, serial, slot order, the slow world right after the last of retaliation, aggro and flight): the order step asked again (an order given or
  ended since the look still wins), the sources the ladder went past passed, the pick asked again next to its `Start`. A start's own asks are dropped; a character downed since its
  look keeps the ask. Between ticks orders alone run serially (`ApplyPausedInterfaceCommands`; the bit stays). **Engine** latency (the phases): an ask raised before the look
  (inputs, schedule) starts in that tick; one raised after it (the think to the slow world: a blow, an alert, a sighting) at the next tick's look and starts; a fight the
  chooser picks is a deferred attack for the tick after its start, so a player character's 32 fights two ticks after the blow, as an NPC's (the original answers in the same update).
- **Sources** (`IDecisionSource`: `CanRun` and `Desire` pure reads, `Start`): an open list sorted by step, then `Key` (the original's list order); the engine's systems register theirs
  (`IDecisionOwner`, internal); code mods add job contributors only (`ChooserRegistry.Jobs`) and goals as [engine goals](#engine-goals). The first source that can run starts; one that runs the character's task already ends the step. Step 4 picks
  the best desire x weight (x1.25 for the goal running now, again below 1 while its task is not [finished](game/ai-tasks.md#finished-tests); a tie goes to the later-listed).
  1. Orders: the front of the queue ([order queue](#order-queue)): runs, starts, or (blocked) shows its text once (`Tried`), stays queued and the step goes on.
  2. Commitment: no source at this step; the one player goal above priority 2 with the commit flag is 35 Running away (a Slave-list goal an obedient
     player slave takes in the job pass, [captives](#captives)), held by `TierRungs.Begin` as any mind's. The priority-2 stop before step 5 is the implicit 153
     job's (`ProductionSystem.BedCommitment`, key -1 of step 5; [implicit jobs](game/ai-tasks.md#perma-jobs)).
  3. Urgent jobs: the job list as in step 5, asking only the jobs urgent now: kind-2 234 Turret guard while the character senses an enemy (AI `+0xbc`,
     `SenseBlock.Enemies`). It beats Self preservation until a melee attacker comes within 40 (234's effect is planned through 146, `!158`). 187 Obedient
     Slave has no source: the job pass's branch scores the master squad's Slave goals (`TierRungs.PickJobPass`, [captives](#captives)).
  4. Priority-3 goals: 32 Self preservation is the AI's rung (`AiSystem.SelfPreservationGoal` in every player-faction mind: the attacker that took the character as target
     within 181.7, not shooting at a gunner, passing a holder's post test, `SelfDefencePick`; desire 1 within 40, else 0.7; a deferred defence, row 13); 243 Getting food on the
     AI's rung (the own list's entry, weight 0.5, [town duties](#town-duties)); a player animal's priority-3 race goals on the AI's rung (`Ladder.OnRungs`, [captives](#captives):
     277 limb fetch 1, 278 limb play and 279 chase by their desires, x the race entry's weight); 259 Picking up food on the AI's rung (`CaptiveGoals`, animals, weight 0.5); 16 attack on sight while on Hold on the AI's rung (`AiSystem.HoldGoalOf`: the own list's Hold entry, weight 1,
     listed last as Hold adds it, `FUN_1405caa50` case 0xc; the NPC's finder `AggroSystem.FindFoe`: an enemy of its last look or a squad mate's passing the post test;
     desire 0 while Passive, sneaking outside a fight or not standing; acted out as an NPC's, row 16). Each look of a holder that finds an enemy asks it to think.
     The player faction's 15 Protect allies on the AI's rung (the faction list's entry, weight 1; the NPC's desire, finder and plan, with the distance falloff and Help Allies of a
     player-faction looker, [precedence](game/ai-tasks.md#precedence)): the aggro looks' allies valued by their fight threat (`CombatSystem.FightThreat`), a defence on row 13 against
     `CombatSystem.BestAttackerOf`'s pick for the ally, acted out as an NPC's (`AskFight`). The chooser reaches it at the think turn or any replan, so a medic or worker on its job joins, one on an order does not.
     A character woken by a failed kidnap (`CarrySystem.Kidnap`) or targeted by a failed stealth knock-out (`CarrySystem.StealthKo`), of any faction, gets no fight pushed: the
     attacker is pushed on its threats list (`CarrySystem.Threaten`, `AggroSystem.Threaten`: `FUN_1405cb0a0`, `SenseBlock.Pushed`: the immediate-threat flag at the next think,
     no chooser's list), after the knock-out's melee alert (`RetaliationSystem.UnderMeleeAttack`: the attacker on its engaged list, `AlertedAttackers`), and it thinks at the
     next tick, where 32 Self preservation (desire 1 within 40) finds a knock-out's attacker on the engaged list (`SelfDefencePick` → `CombatSystem.BestAttackerOf`) and a
     kidnapper nowhere, unless an order runs first ([carry-loot](game/carry-loot.md#kidnapping), [combat](game/combat.md#stealth-knock-out)). A sleeper's kidnap also gives it order 116 with the clear flag
     ([order queue](#order-queue)).
  5. Jobs: the job list in order (`IJobSource` contributors by type, `DecisionSystem.RegisterJob`, a mod's through `ChooserRegistry.Jobs` and extra fallback work through `ChooserRegistry.JobWork`; the original's keys N+8, N+7, ...): the jobs switch gates every type but 16, 31,
     45, 57, 58, 250 (`FUN_14050c1c0`, both passes; 289 is gated unless `World.AnimalStayCloseFix`, [optional fixes](optional-fixes.md#animal-bodyguards-stop-with-jobs-off)), a row the repertoire does not register is skipped, the first that can run starts and one that runs the task ends the
     step. So a higher job takes over a lower running one at the next decision; the running job keeps no priority beyond its place. With nothing found, a list job the task still runs
     ends when its contributor says so (`IJobSource.Stop`: production's operators, haulers and follow jobs, first aid's treatments; the other act-outs end by themselves). Contributors: production (87, 152,
     124, 97, 234 while not urgent, 125 through construction, 31 / 45 / 289 follows; `Runnable`), the carrying errands (138, 223, 273; while their lift or carry runs), first aid (58, 57,
     250; the finders, a running one's too: one that finds no one ends it, [medic jobs](game/ai-tasks.md#medic-jobs)), carry (148, 238), beds (106), aggro (16; the enemy the look offered this tick, the row's desire). Finders are asked only up to the
     first job that runs. Then the implicit jobs (`ProductionSystem.ImplicitJobs`, the squad AI options' lowest keys): over idling, a standing task or a job's task, the pick of
     `ImplicitPick` starts and runs while it is the one the character is on; one that no longer holds ends.
  6. The priority-2 goals (a player animal's race goals 233, eating a downed body, and 232, on the AI's rung), then the priority-1 goals (keys 2000 + type), then the default task
     (keys 3000 up, `+0x190`, one slot by the manoeuvre mode, `DecisionSystem.Idleness`): ROAM_FAR 14 Idleness, STAY_CLOSE (NEAR) 31 Staying close standing in place, HOLD_GROUND 30 Holding
     position walking back to the centre of movement first (no 1.0.68 input sets HOLD_GROUND: the mode's setter `FUN_140596680` is reached only from standing
     orders 8 FAR and 9 NEAR, and a load or spawn leaves ROAM_FAR, **Verified**); the scorer drops the own-list 14 (setupAI gives every character 14 at priority 1,
     weight 0.1, and 32 at priority 3, weight 1.0) while `!162 !157` hold, so it is kept while the character is prone or holds a weapon.
     A player character stands idle, its routine (player characters neither wander nor follow a leader by themselves). Idleness runs over idling, a fight and any task a plan still runs
     (an order's, a goal's, an engine act-out's: those end by their own rules), and gives up a wander or follow no plan runs; the task the think started for a goal
     its player-faction mind no longer holds is no plan's (a freed slave's 171 Follow, a stand of 62 after the request lapsed), as the original's pick installs any winner
     but the current goal (`FUN_140510650`, Verified). A task that ends (`TaskEnd.Done`) or a fight's end leaves
     the character idle and asks a decision, which lands where the original's re-plan would; nothing resumes.
- **Triggers** (`CharacterCold.Replan`, `DecisionSystem.Request`; hashed while set; an NPC keeps the bit only while it holds an order): a task end (`TaskStart.End`, any reason), an order given or the queue cleared, a stagger outside a
  fight (not for a gunner), the melee alert while the fight is off unless the target gets up or is player-side and moving (horizontal speed above 1), a job list change or the jobs switch,
  a load, a sighting for row 16 (engine: the look stands in for the sensed list's update), a mate's or ally's defence offered, a failed kidnap's, knock-out's or crime's victim and an alarm's investigator told of their threat (`Character::attackTarget`), a fight's end (a follow row then follows again,
  `MovementSystem.FollowAgain`: for an order in `PlayerOrders.Prepare`, for a job as its contributor), a running follow row (a job's, or an order's not yet running its
  own row) whose list B fails on 16 or 39 (the plan step's end, `FollowDefence.Due`). Also a front whose task ended, or one not tried yet. **Engine** turn (`TurnAsks`; the original's AI update runs the
  chooser on every call, `FUN_140511130`): a player character's think turn asks the chooser while its task is a job's, 14 Idleness's or no start's, out of a fight, or its front order runs
  its task (the original's order step tests it on every AI update); any other character's turn always asks. The job step passes
  over a job the general list tests skip (`ListTests.JobSkipped`, [finished tests](game/ai-tasks.md#finished-tests)).
- **Replan request** (`DecisionSystem.Replan`, `AiMind.AskReplan`; `AiMind.ReplanAsked`, hashed while set): the original's vfunc 3 alone
  ([precedence](game/ai-tasks.md#precedence)): an order given or pushed to the front, a job add, a load's second list, a task that ended by itself with no order queued
  (`TaskStart.End`, `TaskEnd.Done`), a fight's end, the melee alert and a blow or bolt with the fight off. The mind's next think runs no plan step and clears the goal and its plan
  unless it commits and its commitment has not run out (`TierRungs.Begin`), so the winner is planned afresh with no continuity; a committed stop it keeps picks the mover reset
  (the request stopped the goal's task). Every other ask (sightings, a mate's fight, a duty's or a mod goal's end, a walk's end, the jobs switch, a job removed or moved, the think
  turn) thinks again with the goal kept (`AiMind.Replan`, `DecisionSystem.Request`). The goal is cleared at the think, not at the ask (engine: at most a tick later). The
  request waits while the character is carried or down: the original's update skips the AI then (`FUN_1405d00b0`), so its first update after it takes the request.
- **Trace** (`DecisionSystem.Tracing`, off by default): each start pass fills `CharacterCold.Decision` (`DecisionTrace`: tick, winner, one line per source asked with its answer: an
  order's failure text, "no attacker in range", a score, a job's index), published as `CharacterSnapshot.Decision` while tracing. Not saved or hashed.
- **Player-faction characters that are not `IsPlayer`** exist only in Meitou: the sandbox's and `--crowd`'s bystanders and tests' extras (a load, a new game or a recruit makes every
  other player-faction character `IsPlayer`; the original has no player-faction character the player does not command). One with a squad gets a player-faction mind (`AiMind.PlayerSide`,
  `AiSystem.PlayerSideMinds`: setupAI's own lists, the faction goals and 243; an animal also its race goals and 259, not 230), which thinks only with its look's row, and is decided as a
  player character is (`DecisionSystem.Decides`): every source, no order hold, no routine resumed, no chase given up. One with no squad runs no chooser (as in the original) and
  gets no 243, 259 or race goal.
- Engine choices: errands' walks wait out a fight (duties, the dialogue approach); the step's starts act from the next tick (deferred fights) or at once (walks).

## Systems and their order

`StandardSystems.Build` is the single wiring authority. Ordered systems:
Population, Player, AI, Pursuit, Movement, FirstAid, Body, Carry, Construction, Combat, Animation, Ragdoll
(only with `StandardSystemOptions.Ragdolls`), Feed, Retaliation, Aggro, Flee, Crime, Arrest, Locks, Trade, Dialogue (Arrest and
Locks come with the Crime part), with Production right after Construction. Tests selecting subsets retain this relative order.
Population spawns before later SlowWorld work; player selection precedes movement orders;
AI writes tasks before movement; pursuit schedules paths before movement answers them.
First aid reads patients in its own Act barrier and applies treatment during serial commit.
Body handles medical ticks before combat (`TickMedical=false`); carry sees knockouts before
combat and drops carried targets before attacking. Combat swaps before animation/retaliation;
crime sees deeds and final positions/carry links. Game combat uses `SelfApproach=false`.

### Spread sweeps

Engine choice: a periodic per-character pass looks at each character on its slot's turn (`World.Turn`: `Tick - slot` a multiple of the period, within the far cadence's step; the AI's think anchors at `Tick + slot`, so a slot's look and think interleave), as the original runs its AI
updates 8 characters a frame in turn ([game loop](game/game-loop.md#the-character-update-budget)), instead of all on one tick: Aggro, Crime,
FirstAid, NPC looting, Captive (`SweepEveryTicks` 30, the goals' look), the town goals' finders and Kidnap (`LookEveryTicks` 15).

## Population

`PopulationSystem`, `SquadFactory`, `CharacterAssembly`, `GeneratedAppearances`: activate the loaded zones
(the camera's 3 x 3 block and the box round the player's characters, [corpses](game/character-stats.md#corpses); a server's world has a camera for each seat and keeps the characters' boxes merged by area: [server scaling](#server-scaling)), gate spawning on navmesh readiness, create residents/bar/roaming/wild/nest squads,
and assemble race appearance, gear, stats and bodies. Counts, roles, offsets, caps, spawn weights
and world-state gating follow [population research](game/factions-squads-towns.md).
Missing references become `SquadPlan.Problems`; world states are answered live (`WorldStates`, see Campaigns under the off-screen tier). Residents are housed by the original's building rules with housemates and
default residents ([town residents](game/factions-squads-towns.md#town-residents)). A town that unloads turns each squad it made into a pinned platoon holding a `StoredSquad`
(`PopulationStored.cs`): each living member's own cold state (name, look, body, kit, bounties, crime marks) with its place,
cleared of path, AI, carry, treatment, combat and stealth state, plus the squad's home building, shop, purse and AI package.
The town then holds squads and makes none of its own; the platoon is made of the same characters when the town's zone is
active again and leaves with the town's grace. A wild site with a living member of its squads in an active zone does not unload (nor counts its grace) wherever its own zone is, so a chase away from home does not end in a vanish (engine choice for the original's per-platoon unload by its own place); a nest held so makes no new squads. A town unloads with its zones whatever its squads do: one of its squads with a living member in the loaded box of an active zone, or carrying a player character, or with a member on screen, stays in the world as a loaded pinned platoon that unloads by its own place (`PopulationSystem.KeepLoaded`, [persistent platoons](game/factions-squads-towns.md#1-object-model)). This is the original's model: residents are persistent platoons kept as their
characters ([persistent platoons](game/factions-squads-towns.md#1-object-model)). A loaded town also stays while any zone of its coverage list is active, and asks for every zone of its list each frame with the largest camera or player timer among them, a copy that extends nothing, so its zones lapse with the last of those (**Verified**, `FUN_140929b20`, `FUN_140a09380`; [corrected: no permanent hold](game/character-stats.md#corpses); `PopulationSystem.AskTownZones`); the load trigger stays its own zone (s19-d036). Saves write stored squads as the town's platoons (`sqt` 1). Any platoon's
activation waits for the navmesh gate of its town's zone and of each zone of its coverage list while its town is active, which a town waiting so asks for meanwhile (a traveller, or a town-bound platoon wanted away from its inactive home town: its own zone; engine choice, `PopulationSystem.TownZonesReady`: a resident made where the mesh is not loaded yet stands on the terrain under its building's floor, #1125 World's End's library shopkeeper in the zone beside the town's own). A town made once (its pools' `started`) makes no residents again; its
badly hurt squads are made afresh within its pools (see "Off-screen tier"). `ActiveZones` is double-buffered. Zone loading/spawn planning stays off the
simulation thread; publish results at boundaries.
`World.PreparePopulation` queues nearby residents/wild squads, activates existing nearby roaming
platoons and drains completed builds during loading. It publishes matching snapshots without advancing
ticks, game hours, AI, movement or roaming timers; readiness includes navmesh-gated sites.
The original builds one queued squad request per rendered frame on the main thread (`FUN_140583310` pops one from the locked deque at world `+0x4a0` and builds it with `FUN_140581770`, **Verified**). Meitou, one tick standing for a frame: behind the loading screen (`PrepareLoading` with `_drainAll`, or `World.LoadingScreen`) all finished builds are taken and town commits complete synchronously; in play each tick finishes at most one roaming platoon build, else one squad of the finished wild builds (a wild build's site is marked loaded with its last squad). Towns are built whole on the worker (`FUN_140583a10`, not this queue), and outside `BehindLoadingScreen(world)` `CommitTown` amortizes activation across ticks (`FixtureRegistry.RegisterSiteStep` at `RegisterBuildingsPerTick = 5` buildings/tick keeping `IsRegistered(site)` false until complete, then preamble, then `SpawnSquadsPerTick = 4` squads/tick, guarded against `TickPhases.PopulationCheck` ticks) before running `ItemSlots.RegisterSite` and marking `SiteStatus.Loaded`; `Unload`, `ResetZone`, `PrepareLoading`, and `SaveCapture.BeginState` (`FlushPartialSpawns`) drain or discard pending partial spawns synchronously; the people `Unload` makes that way get their last tick's state at once (`SettleMade`), which storing them reads.

### Unique characters

The original's rules: [unique characters](game/factions-squads-towns.md#unique-characters). `World.Uniques` (`UniqueCharacters.cs`) is the
original's table (CHARACTER → claimed, live character, state 1/0/2, player flag), changed in serial phases only and hashed once it has an entry.
- **Create gate** in `SpawnSquad` (serial, so two squads built at once cannot both make one): a free unique member is claimed and made; a
  claimed one gets its first `unique replacement spawn` (look rolled then) or nobody, and the first member left leads. Animals go through the
  same gate (the original's `animals` / `animals2` loops call it, `FUN_140583a10`; six base ANIMAL_CHARACTERs are unique, e.g. Settler's Pup). The player's and sandbox squads skip the gate.
- **Handles**: bound whenever a unique enters the world (made, stored or saved squads re-made), which also claims it (engine choice: the original
  records only the handle there); dropped when a squad is stored or a corpse removed.
- **State**: deaths in the combat commit (player flag when the killer is the player's); a refresh at every population look marks the dead, the
  caged (player: the cage owner is the player's), the alive carried off by a non-ally, and frees one held or carried no more (engine summary of
  the original's ally/town tests). Off-screen losses (Meitou fights) die.
- **Release**: a squad leaving for good without being kept (Faithful despawn, a wild site unloading, a town squad remade by regeneration) frees its
  living uniques so its template makes them again, only when the entry is that character's (Meitou: knocked-out but alive counts as living); the
  dead stay claimed. Town squads stored on unload keep their claims.
- **Recruits**: a character leaving its squad for another (recruited, bought, split off) leaves the save's platoon record it was made from too
  (`SavedPopulation.Leave`); kept there, the record's unload kept it and the platoon made it again, a second copy of a recruited unique (#701).
- **Seed**: at the first population look, the uniques of each template's first `prisoners` template are imprisoned and unclaimed (kept when a
  save already has them).
- **Save**: CAMERA `usedUniques*` as the original (claimed entries; prisoners derived again). Handles are the written character's for player
  squads, else the loaded save's, else null (NPC handles are not tracked back from the writer).
- **Return**: only under a server's [boss respawn](#boss-respawn-meitou-only), which erases a dead, held or unconscious unique's entry and retires its old body.
- **Not built**, dead in the original: FACTION `special squads` (never spawned) and the `UniquePlatoon` missions that only they would run
  ([special squads](game/factions-squads-towns.md#unique-characters), **Verified**). Import is built ([save.md](formats/save.md#importing-a-game-savemanagerimportgame-fun_140378a30)).

### Off-screen tier

The original's rules: [off-screen world](game/factions-squads-towns.md#off-screen-world). It keeps only persistent platoons (residents) and
campaign squads off screen, moves them in straight lines (roads for long trips), never fights or heals there, and drives the rest by clock-based
budgets. The tier follows it, with Meitou choices marked.

**Engine choice (s18-f24).** The original examines one platoon per faction per frame (`FUN_1406b9970`: its loop bound is one; a per-faction cursor at +0x23c, wrapped past the end of the list, picks it; if that platoon has an unloaded half it runs its update and, when that returns false, activates it and returns, else the cursor advances), so each platoon is examined once per (platoon count of its faction) frames (**Verified**, decompile). Meitou steps and may activate every unloaded platoon on each `CheckEveryTicks` look (`PopulationRoaming.StepPlatoons`; a server in slices over those ticks); rates do not depend on it because each step measures its own elapsed time, only the activation latency differs.

**Town overrides** ([rule](game/factions-squads-towns.md#town-overrides)): `PopulationSystem.Replace` runs at each town load but those behind the loading
screen (`PrepareLoading`, and the new world's first tick, `World.LoadingScreen`, where a town whose navigation is ready already loads) and those a code mod holds; the winner (`TownOverrides.Choose`; never the replacement in place, so an unreplaced town may take its own TOWN, which then is the
replacement) goes into `TownSite.Replacement` (`ApplyVersion`; a code mod's choice of the town's own record is stored as none), and `TownSite.Town` (what every reader uses) becomes it with the placement's id and names
kept (engine choice) and the old faction when it names none; `SiteFactions` follows. The town then makes the replacement's residents even if it was made before.
Its unloaded own platoons whose TOWN is not the new one (a save's by `basetown`, one stored this session by `Platoon.BaseTown`, the TOWN it was stored from) are
told to `ITownSwitchObserver`s. With `OffscreenOverrides` on, those no observer moved are despawned with their uniques released, and one still in the
world then is despawned at its next activation; dropping them at the change keeps a town changed back from bringing an old garrison back (engine
choice). Off (Faithful), as the original, each is refused at its activation by spawn mode 3 (`RefuseReplacedHome`), which releases its uniques only
under a unique leader.
Until the new residents are made (`SiteState.Repopulate`, the original's `updatedTownOverrides`) each load makes them afresh without a
new choice, also for a held town; behind the loading screen and for a town of the player's faction only with `OffscreenOverrides` on or for a change made
away from a load (`SiteState.SwitchedAway`: off screen, by a code mod, or read from a save), else (the original's order) the gate comes first. Each such load resets the zone (`ResetZone`): the town's buildings there that are not the player's are registered again from the level (state, locks,
doors, contents; `FixtureRegistry.TownReplaced`; a save writes their owner and level `destroyed` into the old record of each, fixtures or not, `WriteResets`), its other buildings change owner, its homes in every zone are furnished anew ([town overrides](game/factions-squads-towns.md#town-overrides)), the zone's item slots are due at once and its loose items are removed.
Saves write `replacementTown` (and the town's `faction` while replaced) and read it back; a new game or a load clears them first. A town replaced but not
loaded since gets `meitou override pending` on its state (`PopulationSystem.OverridePendingKey`) with `OffscreenOverrides` on or after a change made away from a
load (`OverrideSaved`; Faithful leaves a load's own change unsaved, as the original's `updatedTownOverrides`), read back into `Repopulate` and `SwitchedAway`; a stored platoon's `basetown` is
its `Platoon.BaseTown` (a world squad's its platoon's), so one of an older version stays refused after a load. A code mod's change that keeps the
residents (`ApplyTownVersion(..., keepResidents: true)`, `KeepOffscreen`) sets neither `Repopulate` nor a zone reset: the town's own platoons
of the old version get the new TOWN as `BaseTown` and saved `basetown` (`Retag`), so they activate and save as its residents.

**Town claims** (Meitou; [modding](modding.md) "Town claims"): `TownSite.Town` is the placement's TOWN or its replacement (`TownSite.Version`) with
a code mod's `TownClaim` over it, so every reader sees the claimed owner and squads and `SiteFactions` follows (`PopulationData.SetClaim`).
`ClaimTown` keeps the residents as a kept change of version does (`KeepResidents`; in a town that is in the world without building swaps) or makes
them afresh (`Repopulate`, `ResetZone`; its own unloaded platoons, whose `basetown` still names the TOWN, are despawned at the change, and one that is
in the world, away from home, once it next would come back: `Platoon.Superseded`). Every change of a town's owner, a version's too, goes through
`ChangeHands`: what a new human owner had there before is marked as given apart from the town (`Locks/GivenBuildings`), and the town's outpost is made
or goes (`TownTwins.Follow`; one whose buildings its owner put up stays as an ordinary outpost round them, which a new twin takes in again). Only a
claim takes buildings from a human faction, a change of version leaves them all: those it had only through the town, neither bought, taken over nor
marked, go to the new owner with what is in them (`FixtureRegistry.TownOwnerChanging`), and the town's machines follow their buildings
(`ProductionSystem.TownChangedHands`). The town's camp ([zones](formats/zones.md)) goes to the new owner as it stands and is laid again at the next
load (`PopulationSystem.GiveCamp`, for a change of version too): round a home a human faction has only by the claim while its kept people live there,
round none of its others. Dismantle on a piece of a camp in the player's own town or Clear camp on the panel of the house it is laid round
(`ConfirmDismantle` with a piece's id both), work begun on a claimed ruin, or the mod (`ClearTownCamp`) clears all that is laid round that home but
its loose items, which stay lying as anyone's, and lists the home in `TownSite.ClearedCamps` until the town changes hands or its claim ends. Claims,
marks and cleared camps enter the state hash only while there are any. Clients get the claimed owner in `SiteView.Faction`; the squad lists stay on
the server, which alone makes residents.

Tests (the load rule only, with `OffscreenOverrides` off): `PopulationTests.A_town_takes_its_heaviest_qualifying_override_at_each_load_and_makes_its_residents`, `..._whose_residents_were_never_made_...`,
`TownOverrideSaveTests`.

Eight Faithful/Meitou switches (the fifth, campaign inheritance, under Campaigns below; `PopulationSettings`, live on `PopulationSystem`; Advanced settings (the fifth on the Fixes page), Meitou on by default; `PopulationOffscreen.cs`):
- **Squads keep their people** (`KeepRoamers`). Meitou: a roaming squad the population made keeps its characters as a `StoredSquad` from the
  first time it leaves, travels on as them and comes back as them (moved along with its stand-in); saves write it as a new platoon (`sqt` 2,
  `persistent` false). Faithful (the original): a platoon that is not a town's own is despawned as it leaves, and a stand-in out of range for
  60 s is despawned (the orphan timer); a save's despawned platoon leaves the save; no town makes roaming squads to replace them (Pools below).
  **Observed** (headless): Meitou brings back the same characters; Faithful loses them, a test save 15 of its 15 travelling platoons in six
  minutes (observed while towns still refilled roaming squads from their pools).
  A platoon kept only by this switch, the wild one or a code mod's spawn stays loaded while a member lies knocked out inside the loaded zones
  (not one the unload splits off as a captive), where the original's member-by-member thinning keeps such a member unless he lies out of view
  within 600 of the departed leader ([off-screen world](game/factions-squads-towns.md#off-screen-world)). **Observed** (headless, a reporter's
  save): with the leader sent 20000 away, his two knocked-out squad mates beside the player stay; before, both vanished.
  Loading also restores a kept roamer for a nearby living, unconscious, uncaged and uncarried saved member, waiting for that member's navmesh
  zone without moving the squad's anchor. **Verified** by `SavedRoamingTests` with synchronous/background loading and the leader's zone unavailable.
- **Knocked out stay** (`KeepDowned`). Meitou: a squad that unloads (a town's with its town, or a platoon by its own place) splits off each
  living member lying knocked out inside the loaded zones into a squad of its own, as the original splits a carried one
  (`PopulationSystem.LeftDown` in the [split at unload](game/factions-squads-towns.md#1-object-model)), so a guard carried off and put down
  stays (#1085) and rejoins his squad once up and near it. Those a squad with no home town leaves behind go together into one squad that runs
  its template's packages (`PopulationSystem.SplitDowned`; engine choice): that squad may not be kept, and with the captured NPC package they
  stood where they woke for good (#3652). Out of the world such a squad counts against its sector's limit as any homeless squad kept there does
  (`PopulationSystem.LeftBehind`). A captive's or slave's split-off squad that is free and has no squad to go back to is not kept as it leaves the world
  (`PopulationSystem.Stranded`), as in the original. Faithful (the original): he goes with his squad once no member is on screen.
- **Fights far away** (`OffscreenFights`). Meitou: every 2 s, an unloaded travelling or wild stand-in (not a town's own, not the player's,
  not a captive's: `Platoon.Captive`, not someone a player laid in a bed: `LaidInBed`, #4759, not a declared-dead one: `Platoon.Dead`, whose
  carried corpse must still load, #1813, not one the
  population is about to make in the loaded zones: `MakesNow`, as a load's first tick runs before the loading step makes the saved squads
  round the player, **Observed**: a knocked-out squad saved beside an enemy one was wiped at the load, #2292) met by an enemy
  (`AggroSystem.IsEnemy` either way) within 300 fights the first such in id order that no code mod's rule skips
  ([modding](modding.md) "Off-screen fight rules"; a rule may also name the winner); strength per member able to fight is 10 + the
  mean of melee attack, melee defence and toughness (25 for a squad never made); A wins with S_A² / (S_A² + S_B²); the loser is despawned and the
  winner loses its weakest members in the share min(1, (S_loser / S_winner)²) / 2. Dead and unconscious saved members contribute no strength even
  before their medical state is built; a newer medical state takes precedence over the record. **Verified** by `SavedRoamingTests`. Faithful: none.
- **Healing far away** (`OffscreenHealing`). Meitou: when a kept squad comes back, `MedicalState.Recover` steps the hours it was away in one go:
  wounds treated and closed, flesh healing at the part rate, stun gone, blood back at the resting rate, a KO ended if vital parts allow. Its timer
  counts down during the absence even while a coma or blood loss keeps the character down (`MedicalTransitionTests`). No
  hunger, degeneration or death. Faithful: it comes back as it left.
- **Wild squads stay** (`KeepWild`). Meitou: a wild site (sector or nest) that unloads keeps each squad with someone alive as a `StoredSquad`
  (nothing leaves a nest's pool) and makes them first, where they stood, when it loads; they count against the site like a save's wild
  platoons (but not in the area tick's load while out of the world, so the loaded sectors still refill as the original's do), heal as above, and a save writes them as wild platoons, their dead too. Faithful (the original): dropped, a nest paying for its hurt squads, and a
  save's wild platoon despawned on leaving (the orphan timer); an occupier is kept either way ([occupation](#package-classes)), and so is a squad a
  code mod's veto keeps ([modding](modding.md#registration-surface), `WildSquadDropped`).
  **Observed** (headless, synthetic sectors and nests): Meitou keeps 12 squads and brings back a renamed character; Faithful remakes the
  squads from the seed.
  A sector keeps no more squads than one of its biome group makes (`HomelessCount`, `PopulationSystem.SectorKeepsAnother`; 1 in most groups):
  those standing in it when it unloads, in the order it got them, those that walk into it unloaded and a save's homeless platoons in it, each as
  it leaves the world. The rest leave for good as in Faithful, also while neighbouring sectors hold fewer than theirs (engine choice: without a
  limit traders and other squads passing through pile up in the sectors a player comes back to, #3324). A platoon in a zone without a sector (its
  biome group makes no homeless squads: Rebirth, Port South and Okran's Shield stand in such zones) counts against the nearest one. An occupier, a
  persistent platoon and a code mod's spawn are kept over the limit and take no place in it, and so are one under a contract (bought from slavery,
  bailed, freed or hired) until its hours are over and one a player laid in a bed (`PopulationSystem.BoundToPlayer`, #4759), and slaves, escaped ones too, while their
  master is in the world or kept, slaves of slaves with them; slaves out of the world leave with a master the limit drops,
  and theirs with them, but for a squad that has slaves of another master too, who remains. A code
  mod's veto can keep any of those the limit drops (`WildSquadDropped`; a save's platoon, `PlatoonDespawned`), and what it keeps takes a place in
  the limit like any other squad. A nest's squads are bounded by its pool.
  A kept squad holds the town it is in and the hour it came in (`TownStay`, saved as `currenttown` / `towntime`), so a trader's stay of
  5 to 8 hours runs on while it is away, as in the original, whose platoon keeps its blackboard across the unload (`FUN_1407ee2d0`,
  `FUN_1407ef4b0`, `FUN_1407ebdf0`, **Verified**). So does a travelling platoon that is kept (`KeepRoamers`, a campaign's, a persistent one), until
  its stand-in is out of that town (`PopulationSystem.LeftTown`, engine choice: the original does not keep a roaming one): a raid squad left in an
  outpost goes on patrol 8 hours after it came in, however often the outpost unloads (#3450).
- **Towns keep their schedule** (`ResidentSchedule`). Meitou: a town squad that comes back after at least an hour unloaded (`ScheduleAfterHours`) is
  marked `Squad.Resume`; each member's first think picks where its plan's walk ends (its bed at night, the counter, its node, seat or gun; a ring of 4 by member index, walkable only, and never into a building whose locked doors are not its own to unlock, which it walks to instead), the serial step moves it there (Movement would overwrite a move from the parallel think) and
  the act-out goes on from there, so the town looks as if it had lived through the time; nothing runs while it is unloaded. Faithful (the
  original, which runs nothing for residents off screen): where they stood when it unloaded.
- **Towns change far away** (`OffscreenOverrides`, `PopulationSystem.StepOverrides`, state in `TownOverrides`). Meitou: at each look, after the zones'
  loads, every town whose residents are not in the world (status `Unloaded`: not loading, loaded or waiting out its unload grace), whose zone is not active
(a load a zone gate put off), not of the player's
  faction, not held by a mod and not behind the loading screen takes its winning override at once (town overrides above: old platoons dropped,
  `Repopulate`, zone reset, a `town` log line marked off screen, `OffscreenSwitches` counted), so campaigns, spawns, trade and the map see the new
  owner before the player arrives; a chain moves one step per look. Each town has its own tested states: those the entries of the TOWNs its own
  record and the version in its place reach through their lists test (a version they do not reach, a mod's or a save's, adds its own). A switch
  that would bring a town back to a version it held since the answers of its tested states last changed waits for their next change, so a pair of
  entries that both qualify moves once, not at every look (the original flips such a town at each load), and a change elsewhere does not move it;
  a load starts this afresh. A town with nothing to take is looked at again only once one of its answers or its TOWN changes (each TOWN's entries
  are read once). Engine choice. Faithful: only at the zone's load.

Implemented (`PopulationRoaming.cs`):

- **Step**: at every population look (15 ticks), every unloaded platoon that is not a town's own (or is one under a contract) steps by the look's game time in a parallel pass
  (`World.ParallelFor`, 64 stand-ins a job): the Faithful orphan timer and its travel. A step changes only its own platoon, so the result does not
  depend on the order (the roaming hashes agree at 1, 4 and 16 threads). Despawns, activations, loaded squads, pools and fights follow serially in
  id order. Town squads do no off-screen work (the original's GOHOME at home), except a hired one, which follows its employer
  ([off-screen world](game/factions-squads-towns.md#off-screen-world)). Someone a player laid in a bed (`LaidInBed`: split off
  his squad, or with an AI dialogue gave him, and every living member in a bed) stays there (engine choice, #4759), but for one under a bodyguard or base
  defence contract, whose stand-in follows that.
- **Job**: the original re-reads it every unloaded step from the blackboard's current package (`unloaded func`, `FUN_1407ee790`, `FUN_140268840`, **Verified**), a campaign's
  while the war manager holds the platoon. Meitou takes it when the squad unloads (the package it runs then) and when a campaign lets the platoon go (its package's); a change to
  GOHOME or a patrol sends a roaming stand-in on its way at once. Job 0 (no branch of its own in the original: 2 for a non-persistent platoon, 4 for a persistent one) stays the engine's travel stand-in.
- **Speeds**: per job as the original (GOHOME 55, TRAVEL_TARGET 25, TRAVEL_TARGET_FAST 60 or 90 beyond 25000), the engine's travel stand-in (job
  NONE) 25 or 90, all capped at the original mover's 70 (`StandInSpeedCap`); straight lines. A short-range patrol keeps walking at 25 (the
  original's stands still). Destinations stay the engine's (towns, patrol points near home) except a TRAVEL_TARGET job, which heads for the saved mission town ([off-screen world](game/factions-squads-towns.md#off-screen-world)): the original keeps no roaming squad off screen,
  and saves give no usable target (**Observed**, 4 owner saves: `mission target` always type 0, `target town` on 1-3 platoons, `mission town`
  mostly a TOWN).
- **Roads** (`RoadNetwork`, `PopulationData.Roads` from the level's ROAD records; the same instance serves on-screen long routes,
  [pathfinding](game/pathfinding.md)): a stand-in, or a campaign's leader, takes the roads by the
  original's rule ([roads](game/factions-squads-towns.md#off-screen-world)), worked out when its goal changes and walked point by point; a
  campaign's followers go straight for their leader (engine choice: their goal moves every look). Hidden roads count. Engine reading: the
  join pull is clamp(w) × the point's forward distance. **Observed** (base data): 2109 roads, built in 33 ms; a route takes 0.5-16 ms; 193 of
  200 random town pairs go by road at preference 0.6; about 10 % of roads have a `length` well under their drawn length (0.17-0.44 ×, median
  1.00), which the original's cost uses as is, so a faction with preference 0.3 still takes the Hub-Stack road (walked 34000 vs 16900 straight).
- **Hand-off**: a stand-in that travelled comes back on the nearest walkable point (`WalkableSpots.Nearest`: rings of 4 to 128 units, eight
  directions each). If those miss, `ActivationSpot` tries the stranded walker's nearest polygon within 600, accepting only ground level.
  Its kept characters keep their offsets round it, each moved to a walkable point within 32 if needed, else onto it, and each
  stands on the surface at terrain level there, not a ruin's upper floor or a wall's top over it, and in a building sunk into a hill on its lowest
  floor, not on the hill hidden in the room (#4187) (`WalkableSpots.Moved`, #731; engine choice), kept
  squads and a save's platoons alike. A town's
  own or wild platoon (but one a code mod drafted), or one that did not move, keeps its characters' exact places. The original (**Verified**): the activation
  (`FUN_1407ebdf0`) hands the active platoon the unloaded one's travel (its mover place +0x64 less +0x80, its place at the unload, which its
  constructor `FUN_1407ef040` sets once; disassembly) and its spawn place (the mover's); loading the characters (`FUN_140795b30`) makes each at its record's own place, whatever
  place the loader passes (`FUN_140581770` takes the record's), and moves each one of a kept platoon (`FUN_1407ec570`) by that travel
  (`FUN_1405c8460`, += on its saved place), once; one not kept is not moved. Nothing gathers the members: one that stood apart from the
  others at the unload comes back as far from them (#1702); one inside walls goes to the spawn place (`FUN_1404ffad0`). A save writes an unloaded platoon's mover place (`FUN_140372ef0`) and its
  characters' records as they left (`FUN_14036bad0`), and the load makes the platoon at that saved place (`FUN_1407f85f0`): active with no travel when its
  zone is loaded or requested, it is the player's, or it is neither a campaign's nor kept, else unloaded from there (`FUN_1407ef4b0`), so only the travel after the load moves them. Meitou the same: `SaveCapture` writes a travelled stand-in's place and its
  characters where they left; a squad a code mod drafted, and a mod's guest, take theirs along (`meitou guest anchor`).
- **Cost** (**Observed**, headless, a test save with 2000 extra travelling stand-ins, warm): the step 0.08-0.1 ms per look at 1 or 8 threads (too little
  work for the threads to pay), pools and fights 0.23-0.26 ms per look (fights run every 4th look), about 0.03 ms a tick in all; the save alone
  0.08-0.1 ms per look. Not measured in the viewer's bench harness, which does not run the population.
- **Pools** (`PopulationPools.cs`): every town and nest has the original's two pools (residents `pop`/`popd`, roaming `pop2`/`popd2`),
  read from the save's town and nest states and written back, with `started`, `ded`, `tod`; the hour they last grew is not saved (set at load,
  as the original). Every 2 s (60 ticks) they grow 0.21818 per game hour up to the desired max (roaming only once residents are within 1 of full, then credited the time it waited), for every
  town with pools (the save's from the first look, a new one once made) and the save's nests from load (a rolled nest from its first load), loaded or not. Growth is not state-hashed (as the population's other site state).
  - **Towns**: one made from its data counts its resident squads (those with a home; bar squads not, engine choice after the census) into `pop`
    and `popd` and is `started`; a started town never makes residents again, even with every squad dead (it holds what is left). Town roaming
    pools stay as loaded (0 in every base save). A town makes no roaming squads over time, as the original (only nests call the pool spawner,
    [off-screen world](game/factions-squads-towns.md#off-screen-world)); `PopulationSettings.RoamingShare` above 0 (engine extension, 0 by
    default) lets every loaded town draw from its `roaming squads` up to that share of its faction's `roaming population`.
  - **Regeneration**: on a town's load, each squad of its resident pool (`sqt` 1: residents and bar squads; platoon id order; of any faction on the town's side of player and non-player) that lost ≥ 60 % of its template's expected size
    (lost: that size less its count, a save's platoon's `char count` with its dead), while the losses fit `pop` less the count of all its pools' members and the losses
    marked so far, comes back made afresh from its template, into
    the same platoon (its old characters dropped, its save record and name kept): at the nodes of its home as a new resident squad is, wherever
    it last stood (`PopulationSystem.AtHome`, a save's never-made squad too), or at its place when it has no home or one without a general or
    shopkeeper node ([placement](game/factions-squads-towns.md#town-residents)). A template whose members are all by chance gets up to
    8 rolls. A `regenerates` squad of that pool is marked at any loss, past the share and budget tests. The town's own roamers out of the world follow
    (their pool's budget, the running living shared), each marked one coming in rolled from its template into the same platoon. A nest's load runs the same pass over the
    save's platoons of the nest (its roaming pool: share and budget tests only), and a marked one comes back made afresh into the same platoon, round the nest, at its
    place ([off-screen world](game/factions-squads-towns.md#off-screen-world)). With the Fixes setting
    "Regenerating squads keep survivors" (`World.RegenerateMembersOnlyFix`, on by default, [optional fixes](optional-fixes.md)), a marked squad
    that still has living members keeps them and spawns only its missing template members instead. A save's `regenerates` platoon that comes in with only its dead stays as its corpses
    and is made afresh when it next comes in after leaving the world.
  - **Nests**: the pool starts at 0.7 × `nest resident population` (or the save's `pop2`); a load fills it to `floor(pop2)` members, unless a player character is within 1250 of the centre it picks (then
    it only weighs, as a top-up; engine choice, the original has no load fill: #731, a save loaded beside a nest made squads 150 from the player); one nest a tick in turn (tick mod nest count; the tick stands in for the original's frame),
    so each every N ticks, N = all nests: a loaded one with room makes one squad (rolls keyed after the load's), unless a player character is within 1250, then it only weighs.
    An entry must fit the free budget, except while the pool is empty with more than 4 free (the Fog Deathyard's `Fog hive nest`, expected
    size 1 + (12 + 24) / 2 = 19, against a budget of floor(0.7 × 25) = 17). A roll that finds no entry (all weights 0 or none fits the free budget) with no [intact platoon](game/factions-squads-towns.md#off-screen-world) sets `ded` until the next load, which makes another nest instead ([save](formats/save.md#wiped-out-nests); but under a server's [nest respawn](#nest-respawn-meitou-only)), `tod`,
    and posts "<nest> has been wiped out" (a squad handle that no longer resolves keeps the nest, `FUN_1408f8740`, so squads leaving the world are forgotten by `ForgetSquad`). A squad that lost someone takes its living out of `pop2`
    when the nest unloads. Dead squads lying there still count against the template weights. **Observed** (headless): a swamp raptor nest
    (N 20, pool 14) refills an 8-duck squad after its two squads die; drained to 1 with all dead it is wiped out and saved with `ded`, `tod`,
    `pop2` 1.008, `popd2` 20.
  - **Homeless squads** (`PopulationHomeless.cs`; [original rules](game/factions-squads-towns.md#off-screen-world)): every 2 s a squad whose
    leader patrols (a PATROL goal, in any package and whatever its mission town: the Border Zone's starving bandits, a town's patrol squads, a fogman nest's Fog Prince squads under their cannibal retreat, #1107) walks to its patrol point: the leader to the point exactly (`AiSystem.ActPatrol`; the point is `Squad.PatrolPoint`, apart from the squad's home, hashed, not saved), the
    others following it; within 100 of it, or once the leader's walk to it is over (also short of it: no way there), the next is drawn (the original's "move ended"); a leader that waits for a point, at the start of its patrol or after its walk, gets it in the next tick (`PatrolWaiting`, once between two of the 2 s steps: engine choice); a town drawn with `patrol
    approaches towns` is aimed 200 outside its first gate that is not a ruin with gate code 0 or unknown (unknown = outside, engine choice) or wall
    with `interior` references, so bandits stop outside the Hub ([patrol task](game/factions-squads-towns.md#off-screen-world)).
    A squad belongs to the sector it stands in: one that walks into an unloaded sector leaves the world (after the roaming
    10 s grace outside the active zones, ≥ 1382.4 from every player character), kept there with
    `KeepWild` up to that sector's count (the limit of every squad the switch keeps, above), else dropped, unless a code mod's veto keeps it (`WildSquadDropped`). The area tick refills each island of loaded sectors by itself (`IslandsOfSectors`: the loaded zones joined by their sides, so players far apart have islands of their own): while below the sum of its sectors' shares one sector is drawn by weight and, if it makes no squad (no spot), the next in the same look, as the original. Sectors a town stands in (re-read each refill, not Ruins or points of interest) and the one under the camera focus are never refilled; a town's sector makes none at load either (#1311).
    **Server patrols** (`localPatrols`, default on). For ordinary sector patrols, count straight and diagonal steps from the
    [original spawn](formats/save.md#wild-and-nest-platoons-meitou-mapping). Keep the faction home tether only if its centre is within one sector of spawn.
    Across an edge whose farther end is d > 2 sectors from spawn, multiply the inward weight by (d − 1)² and divide the outward weight by it.
    Equal-distance moves keep their crowd weights. If placement fails, try the nearest usable sector of the same group, breaking ties toward
    spawn. This affects only PATROL waypoints, leaving combat, trader routes, campaigns, town and nest squads alone.
    **Server placement** (`adaptivePatrolSpawns`, default on). For initial wild patrols and refills, take the first valid point at least
    1382.4 world units from all living player characters. If none of the 40 rolls qualifies, take the valid point farthest from its nearest
    player, down to 500 units. Both passes exclude every counting camera's sector and points within 1382.4 of its focus, even across a
    sector boundary. The server checks clearance again before spawning. If no point qualifies the patrol waits for a future refill.
    This leaves patrol destinations, unloading, nest spawns and population targets unchanged.

    **Observed** (headless, Fog Islands, one zone loaded): a fogman squad walks a sector a few minutes; leaving, a fresh one is made.

#### Campaigns

Implemented (`PopulationCampaigns.cs`; [original rules](game/factions-squads-towns.md#campaigns),
[save](formats/save.md#war_savestate-type-9-faction-campaigns)). Almost all campaigns aim at player towns (outposts), so nothing rolls until
the player has one and stands in it; requests (victory/loss chains, ally help) can follow.

- **Data** (`Meitou.Data`, `CampaignData` from FACTION_CAMPAIGN, cached per inheritance mode): ranges × 10, `repeat limit` × 24, weighted
  trigger lists, phase packages. Fourth switch, **Raids as written** (`CampaignAncestorsOnce`): Meitou applies each ancestor's list entries
  once; Faithful twice, as the original (doubled weights and trigger chances).
- **War manager** (serial, one faction a tick; every rule reads the game clock, so the cadence does not matter, but for the phase-0 wait on an
  announcement, [campaigns](game/factions-squads-towns.md#campaigns)): the
  6 h roll, the chance with the linear falloff and `raidFrequencyMult`, targets among `World.Buildings.Towns` (biome groups, no-go zones; only a player town
  with a player character within 1250, slot 70; none with occupiers for a non-hostile campaign; the town level from its buildings of the player's faction), requests with due times, redirects (a running campaign too: `Redirect`) and retries, the
  `trigger player ally` help, and DIALOGUE_LINE `trigger campaign` (`TriggerFromDialogue`, keyed off the speaker and tick). Rolls
  are keyed off the world seed, faction and roll hour, so a run repeats. The state hash includes the managers only once one has started or
  queued something, so worlds without a campaign hash as before.
- **Clans** (Meitou). Each NPC faction rolls every six game hours for each target clan separately. Active and queued visits, repeat limits,
  follow-up marks and request removals block only that clan. A special leader already marching against another clan stays with that campaign.
  Only the owner's members activate a town and count as defenders. Allied help follows that clan's towns and threats. A transfer ends the
  active visit and sends queued requests back to the original clan's target search.
- **Server raids** use the [server budget](replication.md#server-rules) before gathering. Waiting for capacity costs no retries.
  Only extra squads raised for the raid carry the reinforcement mark. One game hour after release, the population step retires them
  unless protected by combat, captivity, a unique member, a mod hold or another retention rule. Loaded squads wait for every member
  to be clear of player characters by 150 m, falling to 50 m three hours after release. Each check searches nearby grid cells.
- **Squads**: required men = int(`num forces` × `raidSizeMult`); the `special leader`'s platoon (or the template it leads, made near the
  faction's town), then the free platoons of the original's two passes ([campaigns](game/factions-squads-towns.md#campaigns), Start): the loaded sectors' homeless
  squads with no home town, then for the 4 own towns nearest the target their free roaming platoons and the homeless squads homed there, then new
  unloaded stand-ins from `squads to use` within 700. [Clans raid scaling](replication.md#server-rules) can gather beyond that minimum.
  A drafted homeless squad leaves its sector only once the start goes, as a loaded platoon of
  its home town (a home-less one: the campaign's home, engine stand-in), written so in a save; released while loaded, it is a homeless squad of the
  loaded sector it stands in again. A cancelled start frees its platoons, the new ones included. Not drafted: a town's own squads (residents, bar
  squads), a save's homeless platoons and a squad a code mod drafted (`DraftSquad`, [modding](modding.md#registration-surface)). After the campaign a platoon is a roaming squad again, whose stand-in heads home off screen and whose loaded squad acts out its package:
  Meitou (`KeepRoamers`) with its people, Faithful under the normal despawn.
- **Phases** off screen as the original (0.8 × radius arrival, 4 / 12 / 1 h, the 20 % rule, 3 h removal); the leader travels to the target
  and the others to it at the `travel speed unloaded` speeds (serial, outside the parallel movers). With `OffscreenFights` (Meitou) campaign
  stand-ins fight like other travellers and a squad lost there leaves the list the 20 % rule counts (**Verified**, `FUN_1409c70f0`: the denominator is the platoons still registered). The fight timer is armed only in phase 1 of an assault's first 4 h, after the players' hold test passes (`FUN_1409c70f0` returns first), and reset at every phase change; phase 0's early end tests only the campaign's own target town. Faithful: an unloaded assault wins at 4 h. Engine choice: a
  campaign with no platoon left is defeated. End effects: the messages and the trigger roll or the 40-96 h retry; nothing else changes.
- **Loaded**: a campaign squad runs its blackboard with the phase package ([platoon blackboards](#ai)) and its members full minds that choose from
  the package's role lists with the normal chooser and planner ([campaigns](game/factions-squads-towns.md#campaigns)). Goal 215 Mission formation
  (`AiSystem.ActFormation`, `MissionFormation`): the lead platoon's members walk to the target town's own point, the others to the lead platoon's
  position one look old, run while 100 or more away, nearer at the campaign leader's last mode and speed (capped inside
  `CampaignPaceDistance`); the campaign leader keeps its `travel speed loaded` (WALK walk, JOG run mode, RUN and GROUPED free, NO_SPEED_CHANGE
  the others' run mode) while every intact platoon is within 6000 of the lead, else it stands within 8294.4 of its point or walks. 45 Bodyguard guards the
  leader, 129 Approaching fast has the campaign's announcement said (serial, `AiSystem.SendAnnouncements`), the phase-2 retreats walk home by their
  own goals. They fight through the normal aggro; arrival, timers and the 20 % rule run. Off screen the trail is laid each look and follower i
  heads for its point i × slots × 150 / N back. An unloaded campaign platoon stands still where the unloaded step stops any stand-in before its
  job (`PopulationSystem.StandsStill`: inside a loaded zone's trimmed box, off the grid, caged; [unloaded step](game/factions-squads-towns.md)),
  so one loaded at the player's town is made where it was saved. **Observed** (headless, #1642's save reloaded: a Dust Bandits raid at an outpost's
  raised gate, closed and locked): before, the follower platoon's stand-in walked 27 units through the gate towards its leader before it was made
  and its 12 members on the gate's landing came back on the far side; after, all 27 raiders came back on their saved spots and none crossed in
  1800 ticks.
- **Assault**: in phase 1 a loaded campaign squad also fights (`Squad.War`, read by the aggro) everyone not of its faction in the target town or in no town (not animals, fake or bandit factions: [sensing hooks](game/ai.md#package-classes)) when its
  `pt2` package is a Package_WarAssault (20, 32), else the target faction when the campaign is hostile. Looting is [goal 177](#carrying-rescue-and-looting) where the package lists it, weighed by the members'
  full minds. A cannibal assault (class 32) goes to phase 2
  when three members of one platoon carry someone or 15 game minutes after that platoon's first carrier (`CampaignInstance.CarryStarts`, per platoon, cleared while it has none; saved by Meitou only); kidnapping: [below](#kidnapping).
- **Announcement**: the leader's goal 129 (`AiSystem.ActAnnounce`) says "has arrived" once per run and `dialog announcement` when the camera and a
  target-faction member are within 2500: its lines are said as speech bubbles 2 + 0.12 × length seconds apart, or DA 12's wait, and their `interrupt` makes the next talk
  with it the negotiation, also when its faction is hostile. Its end, or the player's talk cutting it short, marks it delivered in the leader's
  status town (`DialogueSystem.MessageDelivered`, state 76, not saved); 129 then ends and is planned again, so it repeats while the conditions hold.
  The campaign waits in phase 0, with no time limit, until the lead platoon's leader has delivered it and says nothing; an unloaded leader platoon
  waits too (`PopulationSystem.LeaderDelivered`). Dialogue DA 37 sets phase 1 (2 without a
  pt2 leader package), DA 38 phase 2; DA 39 (phase 3, unhandled in the original, unused in the data) is not built. **Observed** (headless, real
  data): Dust Bandits "Invasion with demands" shout their four lines 20 s apart; talking to the boss opens the negotiation; paying takes 2000
  and sends them back (phase 2), refusing starts the assault (phase 1, the squad's targets set), stabbing him sends them back.
- **World states** (`WorldStates`, `PopulationSystem.States`): WORLD_EVENT_STATEs answered live by the original's rule
  ([world states](game/factions-squads-towns.md#relations-and-world-states)) from the unique table and the relations (a copy of the table taken every tick, serial; the original reads it live, `FUN_1409a7e00`, **Verified**; the table's own scan `RefreshUniques` still runs every `CheckEveryTicks`); the squad factory,
  wild sites, towns and campaigns all ask it. A population given its own `IWorldStates` (the pinned tests) uses that instead.
  In Clans, targeted dialogue and all campaigns (including visits and queued starts) see another clan's captures and kills as the NPC's
  initial alive state before evaluating [the record and its required value](game/factions-squads-towns.md#campaigns). The first capture records
  the carrier or cage owner. A player kill takes precedence. Release or revival clears attribution. An older player flag without a faction
  implicates nobody. NPC-only events remain global unless the record requires player involvement. The squads made for a campaign against a clan
  are gated by that clan's answers too (`Platoon.PlannedAgainst`), so one that lets the raid start does not leave its squads without men; a town's
  patrol drafted into it keeps the shared answers it was planned with. Untargeted speech, other spawns, town overrides and special
  leader availability use the shared world.
- **Save**: WAR_SAVESTATE read and written with the original's keys (unknown keys kept; numbered keys past the new counts removed); a
  characterless campaign stand-in is written as a PLATOON with content file `platoon/` so `p<i>` resolves; a loaded campaign platoon travels.
  The phase, fight, arrival, announcement and carry clocks are Meitou keys ([WAR_SAVESTATE](formats/save.md#war_savestate-type-9-faction-campaigns)), so
  a loaded campaign goes on where it was; Fixes option **Raids keep their progress** (on by default) off ignores them on load and the clocks
  restart as the original's do (the keys are still written); the trail is laid again, the announcer is not kept.
- **Observed** (headless, real data, `raidFrequencyMult` 1000): Dust Bandits "Invasion with demands" against an outpost 1500 from Dust King
  Tower gathers 1 squad of 12 for 10 men, arrives after 0.28 h, survives a save and load in phase 1 (campaign, id, phase, squads), wins at 4 h,
  is removed 3 h later and queues its follow-up. The 9 owner saves' 103 war states each come out with the same keys and values.

## Player

`PlayerSystem` / Orders: selection, stop, move/queued move, attack, treat/rest/medic, carry/rescue,
loot, stances and squad toggles are commands. Resolve empty-ID orders against the giving seat's selection (`World.Ordered`).
New-game start data seeds squad/appearance/gear/money; the start's characters are then remade in the
character editor while `PlayerState.InCreation` ([characters](characters.md#character-editor)); original start
relation/research semantics remain partly unknown. Picking/HUD are host responsibilities, never simulation input.
Squads: `SquadManagement` orders the player's squads (`Squad.Index`), keeps `PlayerState.Squad` the active one and applies the squads screen's
commands with the original's limits ([Squads tab](game/ui-screens.md#squads-tab)); the snapshot's `PlayerSquads` lists the ones the player leads for
the UI ([independent squads](#autonomous-player-squads) are in `IndependentSquads`).

### Players

`World.Players` (`PlayerRoster`) lists the human players: seats (`PlayerSeat`, numbered by `Id`) and the factions they play (`PlayerFaction`,
`Index` their place in the faction list). A seat holds what one person has in hand: selection, active squad, inspected and pointed characters, open
windows, the held item. A faction holds what its players share: money, rename, home, squad AI options, map knowledge, factions met, the debug
cheats and the character creation. `Of(index)` finds the played faction at a faction list place (none for a negative one). `World.Player`
(`PlayerState`) is seat 0 and its faction as one object, which every single-player path and the mod API use. The state hash's `player` part hashes
seat 0 and its faction in the order they were hashed as one object, then the other factions and seats, so a single player's hash is unchanged.
Every command carries the `Seat` that gave it: 0 for the host's own and the world's commands; a machine receiving one from another stamps the
seat of the connection (`ModCommands.TryDecode`), never the payload's. `World.Ordered(command, named)` is the characters an order acts on: the
named ones, else the seat's selection. Seat 0 orders anybody but another human faction's characters (debug and mod orders reach NPCs and
animals as in a single player's game); another seat only its faction's characters,
and a `SelectCommand` fills the giving seat's selection with its faction's characters only. **Verified** by `SeatCommandTests`.
Relations (**Engine**): the relation table (`FactionRelations`) answers for clans, human factions beyond the game data's (`AddClan(id, name)`):
numbered from `Count` in the order added (`Total`, `IsClan`, `IsHuman`, `FactionOf`), each a copy of the player faction's record renamed with rows of
its own, every faction's view of it, war flag and coexistence started as of the player faction by the record rule, and its own global trust and
rank (`GlobalTrustOf`, `RankOf` and their add, raise and set). A human faction's row is asked of the other side, as the player faction's always
is. Two human factions answer each other by their treaty (`Treaty`, `SetTreaty`; `FactionTreaty` Neutral 0, Allied 100, War -100, the same both
ways): `DeclareWar` and `EndWar` between them set and clear war, `Add` and `Event` change nothing. Adding a clan or changing a treaty counts as a
change (the state hash's relation part then hashes the clans and treaties); `Reset` and `RestartChanges` (a new game, a load) drop them, since the
session's worlds share the table; a load then restores the saved game's clans ([save](formats/save.md#clans)). `Contains` stays the game data's
factions and the original's files keep only those. **Verified** by `FactionClanTests`.
Modes and joining (**Engine**): `PlayerRoster.Mode` is how seats share the world, `SharedCoop` (the default: every seat plays the player faction)
or `FreeClans` (the state hash's `player` part hashes it only when not the default). The host's session commands (`SessionCommands`, applied in the
population's inputs; another seat's are refused): `PlayerModeCommand` (a `FreeClans` world stays one: a command for `SharedCoop` does nothing there,
`PlayerModes.MayBecome`, as its clans and their seats have no place in the one faction; this also holds for a server's `--player-mode coop` over a clans save), `MutualWarCommand` ([mutual war](#mutual-war)), `TreatyCommand(a, b, treaty)` by faction record ids, and
`SeatJoinCommand(clanId, clanName, startId)`, which adds the next seat: in `SharedCoop` on the player faction; in `FreeClans` on a clan founded for it
and started from the game start (`PopulationSystem.StartClan`; by default the start the game was begun with, as for a restart below) as a new game starts the player: the start's squads at
its place (in a clan each named after its first member, not `Nameless_0`; the starter's squad takes the name chosen in creation: `Clans.NameAfterLeaders`), its money, known factions and relations towards the clan, its first squad active on the seat, without the world's research or a relation reset. Two clans of one start draw different looks. A join may carry an opaque `PlayerId` (a string; the old
constructor leaves it null; on a server the player's verified identity, docs/replication.md "Identity") and a `PlayerName` (shown as the seat's `Name`,
not saved): the seat keeps both (`PlayerSeat.PlayerId`, `PlayerName`) and the roster binds it to the faction the seat plays on its first join
(`Bindings`, `FactionOfPlayer`). A join with an id already seated is refused; one with an id bound to a faction seats that faction as it stands, in
either mode, founding and starting nothing (the seat's active squad is the faction's first with members, its first member selected). In `FreeClans` an
unbound join whose clan id is the player faction's record id seats the player faction the same way, beside any seat already on it (the host's join on a loaded
save, docs/replication.md "Transport and fan-out"). Without an id (or an unbound one) a join naming a clan no seat plays seats it as it stands, and one
naming a clan a seat plays is refused (**Observed** in a live save and load through the control channel). The bindings are saved
([save](formats/save.md#clans)). **Verified** by `SeatJoinTests` and `ClanSaveExtrasTests` (a bound id seats its clan again after a load, unfounded
and unstarted); **Observed** through the control channel's `seat-*` commands on a mid-game save (docs/agent-playtest.md "Seats").
**Restart** (**Observed** in `FrontendScreens` and `SessionCommands.Restart`): in FreeClans a connected player can restart from Esc even with no
survivors, or from the HUD's top button shown while every one of its characters is dead or out cold or nobody is left in its faction (`HudBanners`),
or from the message box that asks once when nobody is left (`RestartPrompt`: a player seated on a wiped-out clan, or whose last character died), from the start the game
was begun with (`PlayerRoster.StartId`, set by `StartPlayer` and [saved](formats/save.md#clans); the Wanderer start
when unknown); the client picks none. Confirmation sends `RestartClanCommand` (seat key 208) with the old faction; its `StartId` is not read. The
server admits one remote restart per player identity every five real minutes, including across reconnects to the same hub; one refused for it
tells the player how many seconds are left (`CommandGate.Admit`).
It checks the faction, moves the seat and its binding to a fresh clan, and offers first-join creation. The old clan's members die in place with their gear and it is
[dissolved](#dissolved-clans) at once, so the new clan takes its name ("<player>'s Faction", not a numbered one), unless it is the main
faction or another seat or saved binding still plays it. The world continues.
"Nobody is left" is the server's word (**Engine**): `PlayerFaction.NobodyLeft`, set at the dissolution's look for every human faction with no living
player character in the table, published as `SeatView.NobodyLeft` (protocol 27), so it does not depend on what the client's snapshot holds. Not covered by a test.
**First join** (**Observed** in `SessionCommands.JoinClan`, `CharacterEditorPanel` and `CharacterEditing`): a new clan for an identified player offers
one character, the first member of its starting squad. The player can choose any playable race, name and appearance. The server accepts one creation edit
for that seat's starter and checks equipment against the chosen race. Changing faction clears the offer. Loading a saved binding grants no new edit.
Until that edit the clan, new or restarted, is held out of the world (**Engine**, `OfflineProtection.Held`): its characters are suspended every tick
as [`freezeOffline`](replication.md#server-rules) suspends an offline faction's (nothing reaches, targets or ages them), whatever the server's rules;
they are still published, and their squads and the seats' selections keep them mid-tick (`CharacterTable.TryResolveKept`). The held seat's edits
and restarts apply between ticks (`World.ApplyHeldCommands`), where its characters resolve.
Clans are founded by `FoundClanCommand(id, name, characters)` in `FreeClans` once a game has started (`Clans.Found`): the relation table and the roster get the clan at
once, and the named living player characters of the giving seat's faction leave their squads and the seats' selections for a new squad of the clan
(nothing is founded when none can leave).
Seats moving between factions (**Engine**, `ClanMembership`, from any seat in `FreeClans`; `SharedCoop` refuses them with a message to the seat's faction): `ClanFoundCommand(name, characters)` founds a
clan of the seat's own living player characters (none named: squads explicitly delegated to the seat, falling back to its selection; at most a squad's size; one stays behind when other seats play the faction) and the seat plays it (`PlayerRoster.MoveSeat`:
its selection becomes those characters, its active squad their new squad, its mouse item goes back and its windows close, its player's binding moves, the invitations it gave lapse); the clan keeps
the old faction's completed research, known factions and discovered and explored towns (`PlayerFaction.InheritKnowledge`).
Later discoveries belong to each faction separately.
Its id is `clan_<n>`. Typed names must be unique and meet the [naming rules](launch-options.md). Founding without a name, joining and restarting use
`<player>'s Faction` in the host's language or `Faction` if disallowed, numbered when taken; a clan's new squad is named after its first character. The faction
left keeps its characters and sleeps once no present seat plays it. `ClanInviteCommand(seat | player id)` (owner or leader) asks another seat (not seat 0, not one of the faction) to play the inviting seat's faction:
the invitation lives on the roster (`PlayerRoster.Invites`), lapses after 180 game seconds, is not saved or hashed, a repeat replaces it, and `ClanWithdrawInviteCommand(seat)` withdraws it. `ClanAcceptCommand(from, characters)` moves the invited seat
to the inviting faction (refused without an invitation, or once the inviter has moved or lost leadership), bringing the named characters into new squad(s) there, as many as the faction's character cap
(`SquadManagement.HeadCap`), the squad limit and a squad's size take (empty squads do not count here, `SquadManagement.SquadsInUse`: at the limit the first one makes way for the new squad, `SquadManagement.MakeWay`; NEW SQUAD counts them, as the original; a solo player joins only when all of theirs fit: see below); a seat that came without characters can leave only with ones it is given or the faction shares.
**Engine** (`FreeClans`): accepting keeps the previous selection in order among characters who joined and shows the first selected character's squad.
Switching squads with Tab or the squad bar selects the new squad's first member. Neither action issues orders.
When a solo player accepts an invitation (leaving no member in their old faction), all of their living characters, money (`ClanMembership.BringMoney`), houses/outposts/buildings (`PropertyTransfers.TransferAll`), completed research (`ResearchState.Merge`) and known factions transfer automatically into the target faction. When the target's character cap (counting the new member) or squad limit cannot
take all of them the join is refused, the player is told so and the invitation stays open: nobody would play the characters left behind (#3455). A squad whose last member goes to another faction (joining, leaving, a kick, a trade) is removed (`SquadManagement.DiscardVacated`), but for the faction's last one, one the players do not lead and one a code mod set up (`Squad.ModHeld`); one made with NEW SQUAD or emptied by hand stays until it makes way at the limit. `ClanDeclineCommand` closes one. `ClanKickCommand(member)` (owner only) moves another member (not seat 0) into a fresh clan of their own, inheriting the same knowledge as a voluntary split and taking the living characters they brought first, then unclaimed ones in exclusively delegated squads.
Characters of offline members that left the world count as the faction's here, and an exclusively delegated squad's go with a kicked member who is offline.
A split leaves one character behind unless all survivors came with the departing member. Their returning characters can span squads
and count towards the new clan's cap even if it has since shrunk. Departed characters return too.
**Engine** (#3193) Accept tags only characters actually admitted with the joining member's key ([save](formats/save.md#clans)).
The leave picker defaults to those characters even after squad changes or delegation. Only that member may take, trade or dismiss them. The characters of a faction played by one member are tagged as that member's when a second one joins (#3455); those in a squad the owner lets one other member alone control count as given to that member.
Characters left behind on a split become shared again.
Except for a member reclaiming their own characters, founding, leaving and accepting never take a character another played seat of the faction has selected (a remote seat not away; seat 0 unless the world is a
server's): it stays with that player, and the seat's faction is told so (in coop every seat selects from the one squad).
`ClanLeaveCommand(characters)` (with optional `Name`) is founding for a seat that shares its faction (alone in it there is nothing to leave). The host's seat (0) keeps faction 0: it may invite, never
found, accept or leave. The snapshot carries the seats (`WorldSnapshot.Players`) and, in `Viewer`, the mode and the seat's invitations, so a replica's Members tab (`ClanSection`, shown while the
session has more than one seat) works from it. **Verified** live (docs/replication.md "Replica session"); the clan commands are not covered by a test. The Members tab
(**Engine**) follows the overview's seven: the faithful window's layout gains it in code (`ClanTab`, captioned `MEMBERS`), the Meitou UI draws it under the Faction tab's `Members` sub-tab (`OverviewClanTab`);
with one seat it is hidden. Its left column holds the faction's members and offers, its right one the Leave faction picker while leaving. The players to invite are those whose player or faction name contains the
search box's text, five at most with a count of the rest (**Engine**); a right click on another player's character offers Invite to Faction
(one row per player when its faction has several; `ClanSection.InviteVerbs`, **Engine**). **Name tags** (**Observed** in `StealthView`): in clans mode, a visible living
character of another clan shows its name within the Player tag range setting (Interface settings, 0 to 3,000 horizontal units, default 3,000; 0 hides them; `UserConfig.PlayerTagRange`) of a living member of the viewer's faction, fading in and out as it enters or leaves range, unless it stands inside a building this client shows from outside (roof on), and
under it the players of that faction (`WorldSnapshot.Players`), prefixed by its three-letter tag when the faction has two or more players; a faction of more than four shows three names and how many
more it has ("+7"), all of them on hover. Hover also adds a grey "[disconnected]" when none is connected ([Logging off](#server-scaling)).
**Observed** in `StealthView.ResolveTag`: Interface → Show names → Hide obscured player tags (on by default) hides other clans' names and dots
when terrain or buildings block the camera's view of the head, using the carrier for a carried pair. This includes speakers. The viewer's clan
keeps its tags. Mods can still override visibility.
On a server only (**Engine**, `MultiplayerNameTags`), faction colours identify player lines and markers. Hover shows the full tag. Selected
characters, speakers, the viewer's clan and others get space in that order. Crowded tags can move up one row; when on-screen player characters exceed the Player tag dots slider (`UserConfig.PlayerTagDots`, Interface settings: 0 = Always to 105 = Off in steps of 5, default 20), tags that still overlap can lose the player list, shrink
to a dot or disappear if even the dot overlaps (otherwise the full tag draws). Carrier stacks, speaking, stealth and mod labels retain their information.
Sneak hides both labels until the viewer's clan spots the character ([stealth masking](replication.md#zone-chunks-and-overlays)).
The camera alone cannot reveal a tag. Other clans' task bars appear only while drawn.
Under a name tag, a pale-blue line names the faction's other present players who select that character (`WorldSnapshot.SeatSelections`, `StealthView.Subtitles`;
**Engine**); the tag is lifted by its lines (each 0.62 of the tag's height), and a carried character's also by its carrier's. The same players,
for any of the viewer's selected characters, are named in pale blue just above the squad bar in both UI modes ("Also controlled by ...",
`OtherSelectors`; **Engine**).
A faction's record is `PopulationData.FactionRecord(f)` / `FactionRelations.Record(f)`, clans included; `Knows(f)` is `Contains` with the clans
(the aggro census is sized by `Total`); the crime type arrays (booking, hunters, bandit) stay the game data's, so a clan is lawless there. A load drops
the previous game's clans, then restores the saved game's (`ClanSave`, below). The original's files never name a clan (the factions met are written for
the game data's only). **Verified** by `ClanTests`.
Clans in a save (**Engine**, [format](formats/save.md#clans)): the `meitou-factions` sidecar holds the players' mode, the clans in the order founded,
their treaties and their squads. A capture writes a clan's squads and characters with the platoon writer the player's use (same handles, same
unmodelled keys carried on), then files them out of `quick.save` and `platoon/` (`SaveGame.ShelveClanPlatoons`); the player side never takes a clan's
character (`IsPlayer` is true for it too), so a founder leaves its old platoon slot. A handle in one side's file naming a character of the other is
written as the handle of a character that is not written (null, `carrying` cleared), as for any character a save lacks. Cross-file carries survive through the sidecar's
[`carries` rows](formats/save.md#clans). The sidecar also keeps a
clan's research, formation, camps, outposts, buildings (with their machines' keys and items, containers and turrets' shots), level buildings and
claimed rocks, the slaves it owns, what squads remember of it and the player ids bound to factions, none of which the original's files can name. The load restores the mode and the clans right after the relation table
drops its own (before any faction id is resolved), through `Clans.Add` as founding does, then their state, their squads and the player faction's met
clans; a clan's loaded faction is in the roster with no seat until a join with its bound id seats it. A clan's home is not saved: `PlayerHome` finds
it again for every human faction from the buildings the load made, as for the player (**Verified** by `ClanSaveExtrasTests`). What a level building a
clan owns holds stays in the zone files, as any town building's. **Verified** by `ClanSaveTests` and `ClanSaveExtrasTests`.
Human factions against each other (**Engine**, inert with one human faction): two human factions are on one side when the same or allied by treaty.
A player character's look puts a sneaking player character of another side through the spot meter (as an NPC's does; player characters keep spot
meters as NPCs do, see [crimes](#crimes-and-bounties)). Attack on sight, turret
targets and fights follow the relation table as for NPCs, so they fight only at war; no crime or bounty comes of a fight between human factions. A
squad's shared sightings stop ageing once a member leaves, as in the original, so the squad a clan's founders left keeps seeing them.
**Verified** by `PvpTests` (spotting, attack on sight, a turret aiming at a clan only at war, no bounty).
Who "the player" is (**Engine**): `CharacterCold.IsPlayer` means "of a human faction" (it always equals "of the player's faction" in a game,
**Observed** on four saves at load and 300 ticks on). Faction state and identity are found from the character or thing concerned through the
roster (`OfCharacter`, `IsPlayed`, `SideOwns`, `OfOrFirst`): money paid or earned, cheats, squad AI options, map knowledge, recruits (they join the
faction of the conversation's player-side character), bounties, bail and thefts (never between two human factions), buildings, doors, beds, cages,
machines and turrets (their owner's faction), assault campaigns (rolled per human faction). Debug commands (cheats) act for the giving seat's faction: its switches, money, research, recruits, messages, the bounties cleared when no
character is named, and the faction an explosion spares; the stats, heal and guard upkeep run per faction with the switch on, the guard's lead
being a character of the faction a seat playing it selected (**Verified** for money and stats by `SeatStateTests`). Seat state is the command's seat's: held item, open
container and loot windows (one per seat), inspection, the active squad, speed-group keys (seat 0 the old counter, others `Id << 24 | counter`).
A character or owner of no human faction answers as the first faction, as a single player's game always did. Still for seat 0 only: the character
trading window (slaves, animals) and the character editor requests that end a conversation, `SquadMemory`'s one player entry per squad,
research, `world.Post` messages and the snapshot (`WorldPublish`, which shows seat 0's trade and conversation). **Verified** by `SeatStateTests`.
Trade and dialogue windows (**Engine**): each seat has its own trade session (`TradeWindow`: customer, trader, buy-back receipts) and its own conversation
window (`DialogueSystem`'s open conversations, by seat), and its trade, talk, choice and close commands act on the giving seat's. The seat travels from the
command through the order it gives (`OrderEntry.Seat`) to the window its talker's arrival opens, never from the character's faction (in coop two seats play
one faction). A seat other than the host's gives a Talk or Trade order only to its faction's characters, and trades only for them. A trade pays from and
into the human faction of its customer (`PlayerFaction.Money`). Shared traders and busy rules: several seats may open the same trader's shop at once and share
its live `Shop.Window` (opening another seat keeps the live grid and its buy-back receipts, an item lifted onto a seat's cursor leaves the shared grid until
bought or returned, and the view drops only once no seat shows the shop or holds its stock); several seats may also talk to a trader NPC at once, while a
non-trader NPC in one seat's conversation window stays busy for the others, whose conversation does not open and whose talker waits at it until it ends.
A talker who waits at an NPC another player recruits meanwhile is told it has nothing to say (`PlayerTalks.StepOne`). In multiplayer a reply that takes money or
leads to a recruit or a hire is checked once more when it is chosen (`DialogueSystem.StillOffered`; engine choice, the original's game is paused while its player reads): the NPC
can still be talked to, is no player character, works under no contract for another human faction nor already under the one the reply pays for, its IS_RECRUITABLE and HAS_AI_CONTRACT conditions and the reply's PLAYERMONEY
hold. Otherwise the conversation ends with a notice and nothing is paid (#3654).
Ambient and NPC-to-NPC dialogue is unchanged, and a conversation of seat 0 is hashed as before (other seats' open conversations after it). **Observed** in
`TradeSystem` and `DialogueSystem`.

A character or owner of no human faction answers as the first faction, as a single player's game always did. Per human faction (`PlayerFaction`):
research (`Research`, resolved by `PlayerRoster.ResearchOf` from a faction, a character or a building owner: a research command acts for the giving
seat's faction, a bench researches for its owner's, buildings are unlocked by their placer's, and `World.Research` is the first faction's view), the
squads' memory (`SquadMemory` keeps one player entry and TEMP_ALLY flag per squad and faction ordinal; the first's are the original's keys, the others'
are Meitou's), the clan's formation (`PlayerFaction.Formation`; the first faction's is `FactionFormations`) and the messages (`World.Post(string)` is
the first faction's, `Post(faction, text)` and `PostAbout(character or faction, text)` go to the faction concerned and `PostAll` to every human
faction; `TakeMessages()` is the first faction's, the one the UI shows). The state hash covers the first faction's research as before and appends
each other faction's by ordinal only once it changed. Still for seat 0 only: the open trade and the dialogue window (another seat's trade and
dialogue window commands are refused), the UI's messages and the snapshot (`WorldPublish`). **Verified** by `SeatStateTests` and `FactionStateTests`
(research commands, squad memory and messages stay with their faction).

#### War and peace

**Engine** (not in the original). Human factions set their own treaty (`Diplomacy`, `PeaceOffers` in `Factions/`; keys in docs/replication.md
"Commands"); the host's `TreatyCommand` still sets any. A seat of a faction's [leaders](#ownership-and-leadership) declares war for its faction on another
started human faction alone (`DeclareWarCommand`, any treaty before, allied too): their treaty becomes war at once and the peace offers between them close. In clans mode, **Attack Unprovoked** also declares war when the attack starts
against another human faction (not with [mutual war](#mutual-war)) (**Observed** in `CombatSystem.Engage` and `Diplomacy.Provoke`). Queuing or cancelling before it starts has no effect on relations.

**Observed** in `BoltScan` and `ClanShield.ShieldsFromBolt`. In both war modes, crossbow bolts and turret harpoons pass through members of
other human clans at peace, including allies, unless both characters are in the [PvP zone](#pvp-zone). They neither block aim nor trigger
friendly-fire rolls or XP. Flight checks the firing clan's current treaty. Same-clan and NPC hits follow the usual rules.
**Verified** in a local clans game with a Ranger firing at a Dust Bandit. The shot hit the bandit behind a neutral clan member,
hit the intervening character at war, then reached the bandit again after an alliance.

In Open War (free clans without mutual war), non-combat hostile acts against another human faction not at war still require declaring war first (`ClanShield`, lifted inside the [PvP zone](#pvp-zone)): looting its private containers, research benches or characters, stealing its owned loose items, picking/cutting/brute-forcing its locks (except torture racks/peelers), bashing its doors (including `LockSystem.WayIn`), stealth knock-outs, kidnapping, caging and corpse disposal all wait blocked with "You are not at war with {1}." (and direct inventory takes refuse).
With `--no-offline-war` (`ServerScaling.NoOfflineWar`, `OfflineProtection.WarBlocked`), war cannot be declared on an offline human faction ("{1} is offline."), offline allies are not pulled into the defending side, and unprovoked combat against an offline non-war faction is blocked outside the PvP zone.
Peace takes both: a seat of a faction at war
offers it (`OfferPeaceCommand`), and a seat of the other faction accepts by offering it back, or declines (`DeclinePeaceCommand`); the offering side may
withdraw (`WithdrawPeaceCommand`). One offer per direction, lapsing after 300 game seconds, closed when the two are no longer at war; runtime only, not
saved or hashed. Peace makes them neutral (`FactionRelations.SetTreaty`) and takes out of its fight every character of either whose target is of the
other (`CombatSystem.EndFightsBetween`); what the characters remember of the fight stays. Every outcome is posted to both factions. The treaty itself is
saved with the clans ([save](formats/save.md#clans)). UI, both styles, in clans mode: the Faction tab lists every other human faction, met or not; its
row is tagged New offer while it has an offer open to the viewer's faction, else At war or Allied. Opening the row (the Meitou UI's expanded row under
its players; the faithful list's line selects it and the information panel shows it) gives its lines (`DiplomacySection`): its treaty and Declare war
(pressed twice), Offer peace, Withdraw offer, or Accept peace and Decline, and alliance offers between neutral factions (**Engine**).
Alliances are the leaders' as war is (`Diplomacy.LeadersOnly`): only they offer, accept, withdraw, decline or end one; a member's is refused with
"Only your faction's leaders can make or end an alliance.", its row and alert show the offer without buttons.
The Meitou HUD also alerts each open peace, alliance or war offer made to the viewer's faction: a banner under the faction invites (at most
three, a chime when one first shows) with the row's Accept (Declare war back pressed twice, leaders only), Decline, and a close button that hides it
until a new offer replaces it (**Engine**). Right-clicking a character of a faction at war gives the same Offer peace, Accept peace or Withdraw
offer action as its faction row. Meitou UI countdown strips use the offer's remaining simulation ticks on timed banners and the Clan, Relations,
coalition and war panels (**Observed** in `DiplomacySection`, `HudBanners` and `OfferCountdown`).

#### Mutual war

**Engine** (not in the original). A host option, off by default: `PlayerRoster.MutualWar`, set by the host's `MutualWarCommand` (the host menu's
Mutual war, both UI styles) or at each world a server starts by `--mutual-war` ([server rules](replication.md#server-rules)); saved with the clans
([save](formats/save.md#clans)), hashed only when on, shown in `WorldRules.MutualWar`, and every human faction is told when it changes.
- **War takes both.** `DeclareWarCommand` offers war (a `PeaceOffer` with `War`; same lifetime, one per direction): the other faction starts it by
  declaring war back, or declines; the offering side may withdraw (`DeclinePeaceCommand` and `WithdrawPeaceCommand` act on either kind). War
  offers close at war or once the option is off. When mutual war blocks a selection's Attack Unprovoked, the leader proposes
  war between the two factions without calling allies. A reverse proposal starts the proposed war. The attack is not queued
  (**Observed** in `CombatSystem.OfferWarForAttack` and `WarRegistry.ProposeWar`). Wars already on stay; the host's `TreatyCommand` still sets any.
  Turning it on ends the fights between factions not at war (`CombatSystem.EndFightsBetween`).
- **No harm without war** (`ClanShield`): between two different started, undissolved human factions not at war, `CombatEngageFilters.Allows` refuses every fight
  start and target choice (melee, ranged, turrets, defence; before the mods' filters), and a player order waits blocked with "You are not at war with
  {1}." (`OrderQueue.CanRun`) when it attacks, shoots, knocks out, loots, kidnaps or snatches the other's character, cages it (the carried body), or
  loots, picks, cuts, brute-forces or bashes the other's container or door (owner of the fixture or site; torture racks/peelers may still be picked, cut or brute-forced), or feeds its corpse to a machine. Allies are
  kept apart too. The way into the other's locked building plans no bash, cut or pick (`LockSystem.WayIn`). Healing stays open.
- **Get dropped** (`ReleaseCarriedCommand`, seat key 210): a seat of a character's faction has its carrier let go of it (`CarrySystem.LetGo`) when
  carried after an accepted pick-up offer (`CarriedByConsent`), by a permanent ally or coalition mate (`IsTacticalAlly`), or under mutual war by a human faction not at war with it. UI: shown as a HUD banner (Meitou `HudBanners`, Faithful `CarryOfferBanner`, stacked clear of other banners) and on the carried character's right-click menu.

#### Coalitions and N-to-N wars

**Engine** (not in the original). Code: `src/Meitou.Data/Gameplay/AccessTier.cs`, `FactionRelations.cs`, `src/Meitou.Simulation/Factions/Coalition.cs`, `CoalitionRegistry.cs`, `CoalitionCommands.cs`, `CoalitionHooks.cs`, `ActiveWar.cs`, `WarRegistry.cs`, `WarCommands.cs`.

- **Terminology and grouping tiers.** Player-facing UI keeps **Clans** strictly for the multiplayer mode name (`Co-op` vs `Clans`, `Clans guide`) and calls every player group a **faction** (`Members` sub-tab/tab, `ServerRules`, tooltips, notices). Three distinct grouping tiers exist in Clans mode:
  1. **Shared faction** (`Members` tab): players merge into one faction, sharing Cats, squads/characters (delegated per squad by the owner), bases, outposts, research, NPC relations, and diplomacy. Joining merges the solo player's faction into the target and replaces their prior allies and coalition.
  2. **Permanent alliance** (`FactionTreaty.Allied`, bilateral treaty in Relations): two separate factions keep their own Cats, bases, characters, and research while sharing combat/defence/medic cooperation, manual pick-up of downed allies, building/gate repairs, `Ally`-tier access (entry, storage/workplaces, beds, shops, outpost building when allowed), allied outpost visibility, allied map pins, and war call-ins.
  3. **Coalition** (`CoalitionRegistry`, `Coalition` tab): a temporary multi-faction tactical bloc without merging bases/Cats/research or signing permanent treaties (join or leave anytime with no cooldown). Shares combat/defence/medic/repair/pick-up cooperation and war call-ins plus `Coalition`-tier access (which covers both permanent allies and coalition mates), Coalition chat (`/c`), live world map pips, `Alt+drag` tactical pings, and combined boss loot damage claims.
- **Coalitions** (`CoalitionRegistry`): temporary tactical groupings of human factions in `FreeClans` mode, separate from permanent `FactionTreaty.Allied` treaties and without merging bases, inventories, or squad ownership. No default faction cap (`--max-coalition-factions`, default `0` = unlimited) and no leave cooldown. The lead's diplomacy row shows a pending invitation as Invited - withdraw invite, which withdraws it (`CoalitionWithdrawInviteCommand`, `SeatView.CoalitionInvitesSent`). A faction belongs to at most one coalition, cannot invite or join a coalition containing a war enemy, and must leave its coalition before declaring war on or joining a war against a coalition mate. `FactionRelations` overlays active coalition pairs via `IsCoalitionMate` / `IsTacticalAlly` (war `-100` takes precedence over ally/coalition `+100`), sharing combat targeting, defence, medic AI, manual direct pick-up of downed tactical allies without a carry offer (the automatic rescue job never picks up another human faction's character), `ChatChannel.Coalition` chat, live world map pips, and in-game tactical pings (`TacticalPingCommand`: `Rally`, `Target`, `Defend`, `Medic`, 15 s TTL, rate-limited per player). Persisted in `clans.json` and covered by `ICoalitionObserver` / `IWarObserver` mod hooks.
- **N-to-N wars** (`WarRegistry`): first-class multi-faction wars with two belligerent sides (`SideA` attackers, `SideB` defenders), each led by a war leader, tracking per-faction casualties. Declaring war (`WarDeclareBlocCommand`) pulls all permanent allies and coalition mates of both the attacker and defender by default (excluding mutual allies of both sides). Under `MutualWar`, war starts as a `WarProposal` until the defending war leader accepts (with optional side opt-outs); without `MutualWar`, it begins immediately. Mid-war reinforcements (`WarRequestJoinCommand` / `WarRespondJoinCommand`) require approval from both war leaders by default (or only the joined side's leader with `--war-open-reinforcements`). Peace can be ended via **Bloc peace** (between the two war leaders) or **Separate peace** (a non-leader faction exiting against the opposing war leader). `WarRegistry.SyncTreaties` derives pairwise `FactionTreaty.War` edges; old saves with raw war treaties migrate cleanly on load.
- **Four-tier access** (`AccessTier`: `Private`, `Ally`, `Coalition`, `Public`): controls building entry (`BuildSite.EntryAccess`, `FixtureRegistry` door access: a locked door or gate set to `Ally` or `Coalition` opens for those it names and locks again behind them, `PlayerRoster.MayPassDoor`: a walk into such a building goes through it, and a right click or Open in the door's menu opens it, a gate too; a `Public` one's lock holds for everyone, and none opens for allies while its owner's base is frozen), storage/crafting/workbench and player-built bed usage (`BuildSite.UseAccess`; private by default for workplaces, ally by default for beds, waking disallowed player sleepers when narrowed, and active inn rentals still take precedence while leased), shop counter trading & market visibility (`BuildSite.TradeAccess`, separate from `UseAccess` so public counters remain safe from inventory looting), outpost trade visibility (`OutpostTradeVisibility.Coalition` / `Private`), autonomous storage hauling (`HaulReach.Coalition`), and custom map pins (`MapPinScope.Coalition`). `Coalition` grants access to both permanent allies and coalition mates (`FactionRelations.IsTacticalAlly`). Permanent allies and coalition mates can also repair each other's gates, doors and buildings (`PlayerRoster.MayRepair`, `DiplomacySection.CanRepair`, and `ConstructionSystem.EngineerPick`).
- **Outpost ally building** in Clans. Both town panels set `OutpostBuildAccess` to `Off` (default), `Ally` or `Coalition`
  (`SetTownAllyBuildAccess`, saved under `meitou ally build access`, reset on property transfer). Freezing the owner suspends access
  on the server and in snapshots (`PlayerRoster.BuildAccess`). Permitted allies can place buildings inside the [outpost limits](game/buildings-production.md#placement)
  and furniture or attachments in or on the owner's buildings. The owner gets the new sites, and the ally's Engineer job can build them.

#### Boss loot claim

**Engine** (not in the original). Code: `src/Meitou.Simulation/Population/BossLootClaim.cs`.

On servers with `--boss-loot-claim-seconds` > 0 (default `120` s), `BossLootClaims` records total damage received and per-human-faction damage dealt to unique characters (`world.Uniques.RecordOf`). When the boss is downed or killed, if one coalition (summed across its member factions) or solo human faction dealt **strictly more than 50%** of the boss's total damage received, that claimant holds exclusive loot and carry rights (`OrderQueue.CanRun`) for the claim duration before the body opens to everyone.

#### PvP zone

**Engine** (not in the original). A server option: `--pvp-zone <names>` (key `pvpZone`; [server rules](replication.md#server-rules))
names BIOME_GROUPs, comma-separated, by name (any case) or string id; each takes every group it matches that paints a zone cell; `off` turns it off.
Without it a server's zone is Bast (`PvpZone.Default`, engine choice), or none where the map has no Bast. `World.PvpZone` (`Factions/PvpZone`)
resolves them when the world is made, on the biome map with its area patches; a given name matching no such group, or a world with no areas map,
fails the start. A point is in the zone when its zone cell's group is (`WeatherAreas.CellOf`, last tick's positions).
- **Mutual war lifted.** `ClanShield` keeps nothing apart between two characters both standing in the zone (fight starts, target choices, orders on
  a character), nor from a site or carried body when the harmer stands in it (loot, locks, bashing, caging, the way into a building, Get dropped).
  An attack order from outside on a character inside still waits blocked.
- **Asked again on the way.** What the shield would refuse is asked of a running order on every tick (`PlayerOrders.Shielded`): one whose walk
  leaves the zone, or whose war ended, stops and waits blocked. A container's opening asks where the taker stands then (`ClanShield.ShieldsLoot`),
  and so does every way to take an item out of a container, a machine or a body, by click, drag or swap (`ClanShield.KeepsGoods`, which also keeps
  what a suspended base holds). **Observed** (older laptop, a million asks per kind of order): 0.01 to 0.1 microseconds an ask, nothing allocated.
- **No war started.** Clans mode without mutual war: an Attack Unprovoked between two characters both in the zone declares no war
  (`Diplomacy.Provoke`), and a member may give it (`Diplomacy.WouldProvoke`).
- **Shown.** `WorldRules.PvpZone` carries the groups' names (protocol 25); each player faction's war and peace lines on the Faction tab end with "PvP zone: {1}".
  A top-center click-through banner (`PvpZoneBanner`, Meitou `HudBanners` and Faithful `MultiplayerLayouts.PvpZoneBanner`, Metal untested) stays visible while the camera pivot stands inside the zone and briefly reports leaving it.
  Its Get dropped rows do not know the zone: one for a body carried in it does nothing.

#### Ownership and leadership

**Engine** (not in the original). Each human faction has an owner, leaders and per-squad control lists (`PlayerFaction.Roles`, `FactionRoles`;
`Leadership` in `Factions/`). A player is named by a member key (`PlayerSeat.MemberKey`): their player id, else `#` and the seat number (the host's seat is `#0`).
- **Owner.** A seat moving to a faction without an owner (a clan it founds, `PlayerRoster.MoveSeat`) owns it. Whenever seats or bindings change, a faction whose
  owner left it, or that has none (a new game, an old save), gets its first leader still in it, else its first seat a player plays, else its first bound player
  id; the faction is told when the owner changes. The members are the faction's seats (seat 0 only when the world is not a dedicated server's) and the player
  ids bound to it. So the host owns the first faction; on a dedicated server the first player to join it does. Leaving drops a player's owner and leader roles.
- **Member lists.** A bound player has no seat, so no name, until they join after a load (`WorldSnapshot.Players` lists seats only). The Faction
  tab's lists and every player count add them from `HumanFactionView.HumanMembers` (`SquadPanel.PlayersOf`), as the number "Not online since the
  server started". Only (0) is a faction no player belongs to. **Observed** on a local Clans server restarted from a save with two bound players.
- **Leaders.** The owner promotes a member to leader or demotes a leader (`FactionRoleCommand(seat, leader)`, demotion withdrawing any pending invitations they sent), or transfers ownership to another member (`TransferOwnershipCommand(seat)`, making the former owner a leader).
  The server host can also [recover ownership](replication.md#identity) for a connected member. The owner and leaders invite players (`ClanInviteCommand`),
  assign squad control (`SquadControlCommand`, for any non-owner member and offline controllers), and declare war
  (`DeclareWarCommand`, also Declare war back with mutual war); a member's is refused with "Only your faction's leaders can declare war.". A member's
  Attack Unprovoked that would declare war (clans mode without mutual war, on another human faction's character not at war: `Diplomacy.WouldProvoke`)
  waits blocked with that message (`Leadership.Refusal` in `OrderQueue.CanRun`, the order carrying its seat), also when it was queued during a war that
  has since ended. Peace, withdrawing and declining stay open to every member.
- **Squad control.** The owner or a leader lets each non-owner member control each squad or not (`SquadControlCommand(squad, seat, allowed)`). A squad with no list is open
  to every member; the first untick makes its list every member but that one, and a list holding every member again is dropped. The owner controls
  every squad except those they stepped back from (the command naming their own seat, owner only, `FactionRoles.OwnerSteppedBack`), and seat 0 every squad as the world's own,
  but for those the host stepped back from as owner (commands code mods give as seat 0 included). Stepping back stops selection and orders only: the owner still
  counts as attending the squad, but for one with other members on its list, which then leaves with them ([Logging off](#logging-off)). It ends with ownership: a transfer keeps the former owner off those squads through their lists. `PlayerSeat.MayOrder` (orders, talk, trade, inventory, jobs, the command gate) and selection
  take only characters of squads the seat's player may control; the squad commands (rename, shape, delete, move a member, reorder, make active, dismiss)
  refuse a squad they may not control with a message; a seat's active squad is one it controls. Losing control drops the squad from that seat's selection.
  A player who leaves keeps their place on the lists, so they control what they did when they come back, without keeping the squad unattended while they are
  no longer in the faction. Unseated offline members on a squad's list are counted in `SquadView.OfflineControllers` and removed together with
  `SquadControlCommand(squad, SquadControlCommand.OfflineMembers, false)`. Changing squad control, ownership or membership returns newly attended departed
  characters immediately. Lists of removed squads are dropped.
- **Saved and hashed.** Owners and leaders are in the clans' sidecar's `roles` and a squad's list on its PLATOON record ([save](formats/save.md#clans)); the
  state hash adds a faction's roles only when they say more than a single player's game (the host's seat owning the first faction, no leader, no list).
- **UI, both styles.** The Members tab lists the faction's players with their role, the owner seeing Promote and Demote
  (`ClanSection`); a member's war and peace lines show "Leaders only" instead of Declare war. In a shared faction, Leave faction opens the two-column
  leave picker (`ClanLeavePanel`) with an optional new clan name on the left and controllable squads and characters on the right (pre-picking squads
  delegated to the viewer, falling back to selected characters; characters selected by another present player are shown as in use; at most a squad's
  size, one staying behind); Found clan is merged into Leave faction and hidden when solo.
  For the owner and leaders, each squad of the Meitou Squads tab has a strip of ticks, one per controllable player (the viewer first; leaders do not see the owner's row) plus an `Offline ({1})` tick when unseated members are on its
  list (`OverviewSquadsTab`), and each faithful squad box a CONTROL button opening that list (`SquadControlList`); a squad the viewer may not control has its
  Select button off.

#### Multiplayer trade

**Engine** (`Trading.Exchange`, protocol 29). In free clans any member can right-click another faction's character and pick Trade.
Whenever a barter deal is active, both factions see a top-center HUD trade notification widget showing the partner faction, colorful live
deal state (offered, negotiating, waiting for partner, partner accepted), and an Open/Hide button (`HudBanners` in the Meitou UI,
`ExchangeWindow` in the faithful UI). A deal the other faction opens chimes once ([audio](audio.md#interface)). Opening it shows a standalone floating trade window (`MeitouExchangeWindow` / `OverviewExchangePanel`
in the Meitou UI, `ExchangeWindow` / `ExchangePanel` in the faithful UI), keeping the Clan tab free. Closing the window hides it locally
without cancelling the deal so the notification widget can reopen it. The left
column sets offered cats and groups available characters, items (one unit per click), properties, and completed technologies unknown to the partner
(either specific technologies or All technologies, searchable in the Meitou UI). Only owners and leaders can offer houses,
plots, outposts, or technologies and approve giving them away. Any member can accept incoming property or technologies. Settled technologies merge
into the recipient faction's `ResearchState` (`ResearchState.Merge`) while the offering faction keeps its own research. The right column lists each
faction's contributions and readiness, with Remove, Decline and Accept controls. Accept toggles readiness and each change clears both
approvals. Settlement rechecks both signers' authority, squad control for outgoing items, balances, property fingerprints, offered technologies,
faction limits and ownership. Both offers leave inventory before placement, so a backpack being traded away cannot receive goods.
Each stack goes to the first eligible character in range with room (selection, active squad, then faction), excluding outgoing members;
if no grid has room, a single unit equips into a free matching equipment or bag slot (`InventoryCommands.AddOrEquip`).
If any stack fails, both inventories are restored before money, members or property change hands.
In both columns, and in a counter's rows naming a stocked, carried or
sellable item (including the owner's list, grouped per record and grade tier), an item is named with its grade (`ShopQuality.LabelWithGrade`: `Katana [Edge]`) and its row shows the item's full tooltip, the one
its inventory cell shows (`ExchangeRow.Item`, `ExchangeTerm.Item`), in both UI styles.

Select or right-click a completed indoor Shop Counter to trade (hovering shows the `talk` pointer with or without a selection, quick right-click
opens its trade menu, Shift+right-click on an owned counter with characters selected assigns an `OperateMachinery` job to stand behind the counter
facing outward, and holding right-click offers `Trade`, own `Man Counter`, `Inventory`, and own `Dismantle`; **Verified** against `interiors.level`
`Node Shopkeeper` placements on `3469-otto.mod`, the keeper stands 9 units behind the counter on its local `-Z` side facing `+Z`, falling back to `+Z`
when `-Z` is off the walkable floor). Owners can open their counter in both
singleplayer (for townsfolk sales and custom prices) and multiplayer (for player trading as well). The faction's owner and leaders enable it,
toggle `Sell to townsfolk` (off by default), and set per-item, per-quality sale prices (exact quality wins, then highest matching minimum grade,
then any-quality fallback; the quality picker defaults to `Exact only` and toggles to `or higher`, and a `Default` toggle prices each item at its
default game value via `Market.UnitValue` / `ShopQuality.DefaultValue`) and buy limits — or `Permanent` buy orders that stay open without
decrementing until storage is full or funds run out (`SavedShopOrder.Permanent`, paused on the Market and customer views when linked storages have no
room via `Counter.HasSpaceFor`) — from sample goods in the counter and selected inventories (searchable and grouped by `MarketCategory` in the Meitou
UI) or the all-items catalog; active sale prices
(each counting the stocked units that resolve to it) and buy orders are listed in the right column with Clear / Remove actions, sorted A-Z by item name
and highest quality first (as are the owner's item list and customer rows). Zero stops a listing. When `Sell to townsfolk` is enabled, NPC shoppers
(`NpcTrade`) buy from the counter and its linked shop-stock storages and pay the counter's custom quality-specific sale price (falling back to the
built-in market price when unpriced). Customers in reach buy or sell one or multiple units per click (`1`, `5`, `10`, or `All`, via `ExchangeCommand.Count`
in `Counter.Fill`), including at closed outposts: the first selected
character with an open inventory in [trading range](game/economy.md#trading-range) of the counter (40 of its footprint or 60 of its position, as an
item moved by hand in or out of another faction's building) that holds the item in its inventory or worn backpack
(`Counter.CarriedGoods`, selling) or has room for it (buying, falling back to a free matching equipment or bag slot via
`InventoryCommands.AddOrEquip`) trades. A click that
trades nothing posts the customer's faction a message saying why (`Counter.Terms`, `Counter.Hand`, `Exchange.Apply`): the shop is closed; the
offer is no longer open (the menu, price or order changed since it was shown, the counter sold out, or no one in reach holds the item); the
buyer or shopkeeper can't afford it; no character selected; it is too far away; or no room. A click from a menu
that an earlier click just replaced trades the same offer at the same terms in the new menu, so quick clicks each trade or get the same
refusal (`Exchange.Panel.Finds`, #3660).
The counter holds stock and deliveries. The faction treasury pays and receives cats. A bag can be priced, sold and ordered like other goods while it is
empty, as in a trader's window (`Counter.Goods`); one with something inside is not listed.
The counter's Trade switch, Sell to townsfolk setting, sale prices and buy orders are saved with the game (`Exchange.Snapshot`, `counters` of the
[house market sidecar](formats/save.md#house-market)) and end when its building changes hands; barter offers last for the current world session.
Counters and barters also work while the game is paused (`World.ApplyPausedInterfaceCommands`, #4578); goods moved then take back a barter's
approvals as at a tick's end (`Exchange.SyncDeals`), and a player still creating their character trades nothing.
[Server option](launch-options.md) `--no-player-shops` disables counter transactions between players. The trade window of a counter is titled
with its shop's name (`PlayerShops.NameOf`): the building's custom name, which its owner sets with the building panel's Rename, else its name;
each `MarketOrderEntry` also carries `ShopName` so multi-shop outposts and towns identify which building holds each listing.

#### Player shops in town

**Engine** (`Trading.PlayerShopListings`, `Ui.TownShopsNotice`; a server's world only, none with `--no-player-shops`). Every building holding a
complete, standing shop counter its human owner built inside is a player shop, priced or not (`WorldSnapshot.PlayerShops`: building key, name,
owner, the town `MarketListings.ResolvePlace` puts it in and the faction that owns that town: an outpost's owner, a placed town's faction,
`TownOwner`). While the camera pivot and a living character of the viewer are in town (enter at its radius, leave 150 past it), a top-center
banner shows the town and shop count. Closing it hides it until the next town visit. The Meitou card shows the town owner directly,
the Faithful MyGUI banner in its tooltip. Hovering lists shop names and owners under the card or in the tooltip and outlines the buildings
in white on both backends (`BuildingSelection.OutlinedBuildings`, Building outline on). This applies to placed towns and player outposts alike.

#### Public use

**Engine** (not in the original). A complete production building or storage the player built (a site with a machine) is private by default; its
owner marks it public or private with the building panel's `Access:` toggle, both UI styles (`SetSitePublicUse`, owner only; `BuildSite.PublicUse`,
saved as [`meitou public use`](formats/save.md)). It is not the original's Open to public flag (`BuildSite.Public`, NPCs walking in). A public one is
anyone's to use, whatever the faction (`PlayerRoster.MayUse`):
- Player characters of every human faction may be ordered to it or given jobs on it (operating, Hauling to) and move items into and out of it within
  the owner's reach (`ProductionSystem.Near`).
- Where a human faction's characters pick a storage or source on their own (the operator's output storage and its fetch from a storage or producer,
  Ditch items' 242 trip and the trip it keeps, a builder making room, a Hauling to job's machine source), another faction's public one counts only
  as the **Haul to storage** reach takes it (`HaulReach`, `PlayerRoster.StoreReachOf`, one test for `MayPick` and `StoresFor`): Private, the
  default, none; Ally, those of human factions allied by treaty; Public, any. The AI tab sets the faction default, any of its seats
  (`HaulReachCommand`), and individual production and hauling job rows (`PermaJobs.HasHaulReach`: 87, 152, 124) override it per job
  (`PermaJob.HaulReach`, `SetJobHaulReach`; null inherits the faction default), both UI styles, shown only while the world has more than one human
  faction; with one, it reads as Public. A rented building stays its tenant's alone. Under Private an operate job on another clan's public machine
  finds no output storage or input source of that clan. The faction default is saved in the clans' sidecar (`haulReach`, [save](formats/save.md#clans)),
  and per-job overrides on the job (`meitou pjobReach<i>`, [save](formats/save.md)).
- Every seat may queue, cancel, reorder and repeat its crafts (`ProductionSystem.MayCraftAt`, also what lists the crafting stations, so a bench is
  listed exactly where its orders are taken) and arrange its inventory (`CommandGuards.UsableSite`); its machine is in every faction's machine
  views and crafting stations. A craft is unlocked by the research of the faction that orders it, which its item list shows, or by the owner's. Power, storage priorities, pause, rename, dismantle and the toggle stay the owner's.
- NPC haulers and builders, and every builder's material search, take it as a storage they may use (`StoresFor`, `FixtureRegistry.CanUse` for a
  site, `ConstructionSystem.OwnSource`), even of a hostile faction; the material search and row 94's fill finder (`FixtureRegistry.CanUse`) do so
  whatever the Haul to storage. Selecting it opens its window for every viewer.
- Mutual war does not refuse a loot order on it (`ClanShield.SiteHarm`).

#### Shop stock storages

**Engine** (not in the original; single player and servers). A complete player storage's panel offers a `Shop stock:` toggle (`On` / `Off`, off by default, both UI styles; `SetStorageShopStock`, `Machine.ShopStock`, saved as [`meitou shop stock`](formats/save.md)). When on, the storage's inventory is available to the owner's shop alongside its shop counters in the same building or, for an outpost shop, the same player outpost (`PlayerShops.ByBuilding`, `InBuiltBuildings`, `Counters`, `StockOf`; town and outpost shops share `PlayerShopSites`, which reads the indexed counters and marked stores in building order): NPC shoppers (`NpcTrade`) buy from the counters first then linked storages, and multiplayer player-to-player counters (`Exchange`, `MarketListings`) price, list and sell from them (buy-order deliveries spill into a linked storage that accepts the item if the counter is full).

#### Shop signs

**Engine** (`Trading.ShopSigns`, `Building.ShopSignPicker`; single player and servers). A complete shop counter's panel offers Shop sign while its
building has a sign spot. Picking sends `SetShopSign`; every counter of the faction in that building keeps the choice (`BuildSite.ShopSign`, save key
`meitou shop sign`), so it goes with the counters. A sign's family is the folder of its first part's mesh (`SignFamilies`): wall brackets
(`data/buildings/signs`), signboards (`misc`) and banners (`furniture/new_furniture01`). **Verified** (base game exterior layouts, 2026-12-14, listing
every sign of Outpost s-III's layouts): each family is placed at its own angle on the same wall, the signboards turned about 90 degrees from the
brackets, so a building has one spot per family: the first sign of that family (by layout name) in its exterior layouts whose place, within 30 units,
no sign of the layout it shows already takes, else the first. **Verified** (base game exterior layouts and sign meshes, 2026-12-16, listing every
layout sign's mesh box and which way its +X points from the building's origin): the wall signs' arms (`data/buildings/signs`) and the banners reach
out of the wall along their +X, but the police sign (`sign3_police`, a board across X mirrored about its X = 0 plane) is set either way round (4
placements out, 5 in, Stationhouse's only one in), so a spot taken from a sign that faces both ways like it is turned half round when its +X points
into the building (#2687). Stationhouse has no other spot of that family, so the sign hangs over its door. The picker offers only signs whose
family the building has a spot for (No sign first): a grid at the screen's top right in the Meitou UI (hovering a cell hangs that sign meanwhile), a non-modal list window there in the faithful one.
**Verified** (base game and installed mods, 2026-12-14, by listing `interiors.level`): the player-buildable houses with doors (`Outpost s-I` to `s-V`,
Old House, Moor Tower, Watchtower and the Swamp ones but Swamp Store) and 28 town house types have signs in their exterior layouts; Broken Watchtower
and Swamp Store have none. Because wall brackets (`data/buildings/signs`) and banners (`furniture/new_furniture01`) share the same outward +X
orientation, any building with a wall bracket spot and no banner spot (including `Swamp House` and `Swamp Shack`) also shares that spot for banners,
and `Swamp Store` (`5237-D-TwoStorey.mod`) uses fallback spots beside and above its front doorframe (`Rebel_H_DOORFRAME.mesh`, Z = +60.7, **Verified**
against `RebelStore_LightNode013`/`014`), as does `Metal Wallhouse` (`42175-Newwworld.mod`, **Verified** against `Metal-Wall-House_Porch_UPPER.mesh`
and `Metal_Wall-House_Exterior_LEVEL01.mesh`, front wall Z = +34.7..+34.9, roof overhang above Y = 63.1). `WorldSnapshot.ShopSigns` publishes each building's spots and sign; the renderer hangs a chosen sign at its family's spot as
a runtime placement keyed `<building>/shop sign`, kept out of the navmesh, so the Highlight key lights it as it does the towns' signs. It keeps its
spot's layout floor (`floornum`; Outpost s-III's Bar Sign spot is on floor 2), so the floor view hides it above the viewed floor as it hides a
town's layout sign (#2524); floor 0 is never hidden.

#### Property transfer

**Engine** (not in the original). A human faction gives a property to another (`PropertyTransfers`, `PropertyScope`, `PropertyOffers` in `Construction/`;
keys in docs/replication.md "Commands"). Three kinds (`PropertyRef`), found by membership and parent links, never by distance:
- **A bought house** (`FixtureRegistry.IsGivableHouse`: a town property the faction owns and bought or was given with its contents): the house (its owner,
  its doors', own lock's and interior fixtures', its item slots and what lies in them, its rebuild site) and the sites in or on it, whose `Parent` chain
  (`BuildingRegistry.TownRoot`) ends at the house, or whose top one is mounted on it. Its neighbours and the town around it stay.
- **An outpost the faction built** (a `PlayerTown`, not a placed town's twin): every site the faction owns whose own `Town`, else its root building's, is the
  outpost (buildings, walls, gates, farms, unfinished sites, furniture and fixtures in them), and the worked rocks that joined it (`ProductionSystem.RocksOf`).
- **A house of an outpost** (a plot, `PropertyRef.IsPlot`: the outpost's number and the root site's id): a finished house standing on its own (no wall
  or gate) in an outpost that is not a twin, by membership (`TownLookup.MemberKey`, never by distance), and the sites in or on it. Its holder may be another faction than the outpost's owner, whose outpost
  then leaves it out. `PropertyScope.RefOf` names a plot only when the faction does not own the outpost (else it gives the outpost).

A gift keeps the town number and every building id and takes storages with their contents, machines and furniture; never characters, squads, research,
money or another owner's buildings. The owner or a leader offers it (`PropertyOfferCommand`) to another human faction that has started and has a
seat; else it is refused, so a shared co-op game without clans has nobody to give to. The offer (`PropertyOffer`) holds both factions' indexes and ids,
the offering seat, the preview (`PropertyPreview`: buildings, unfinished sites, furniture, storages and their items, rocks) and a fingerprint of the
included ids and records (`PropertyScope.Fingerprint`). One offer per property (a new one replaces it), at most 8 open per offering faction, lapsing
after 300 game seconds; runtime only, not saved or hashed, so a load (a new `World`) drops them. A seat of the recipient faction accepts
(`PropertyAcceptCommand`, naming the offer and its property) or declines; a seat of the offering faction withdraws (`PropertyCancelCommand`). Every
outcome is posted to both factions. Applied in the population's inputs of a tick, not in the paused step (as the clan commands).

Acceptance requires an open offer to the seat's faction, both factions' original indexes and ids, and the offering player still leading
the faction. The giver must still own the property with the same fingerprint. Otherwise the offer is void and nothing changes.
`PropertyTransfers.Give` then changes all of it in that one inputs phase: the
sites' and their fixtures' owner, the rocks', the house's property, rebuild site, fixtures and item slots (`FixtureRegistry.GiveHouse`, without the
purchase's emptying, door opening or turning private), any leftover sites standing in or on a house or plot (`PropertyTransfers.GiveContents`, matching
town house purchases) and the outpost's (`PlayerTown.GiveTo`); the giver's seats' container windows open on them close,
a faction whose home was among them looks for one again (`PlayerHome`), and `BuildingRegistry.Changed` rebuilds the published buildings. Once the
registry's revision moves, an open offer whose property no longer has its owner or fingerprint is void (`PropertyTransfers.Step`: a building put up,
dismantled, upgraded or given away; finishing a site or moving stock is not a change). Doors, locks, beds, cages, containers and theft read the fixtures'
owner, and jobs, hauling, production, research benches and the outpost panel the site's or town's, each time they ask, so they follow the new owner.

In both UI styles the building panel offers owners and leaders "Give outpost:" or "Give house:" while another human faction plays
(`PropertyGifts`, from the snapshot's `InspectedProperty`); Give asks with the preview and the recipient (Other faction picks the next) and sends the
offer, and while it is open the line reads Withdraw. The overview's Clan tab (`ClanSection`, with two seats or more, in any mode) lists the
offers: Accept and Decline with the preview as tooltip for one made to the viewer's faction, Withdraw for one it made. Control channel:
docs/agent-playtest.md "Seats". Saved by the writers that split by owner ([save](formats/save.md#clans)); a clan's building contents are not kept, so
a gift to a clan loses its machines' stock, storages' items and interiors at the next load.
**Observed** in a synthetic multiplayer world with three seats. The server refused a member's outpost gift and transferred it on the owner's offer.

#### Eminent domain

**Engine** (not in the original; `HouseReclaims` in `Construction/`, on `PlayerRoster.Reclaims`). The faction owning a town forces a house a human
faction holds in it back: a town house bought from a static town or on the house market, an admin-placed town house (`BuildSite.TownBuilt`), or a
house of an outpost (a plot) held by another faction than the outpost's owner. Only owners and leaders may list or reprice a house for sale.
The house market handles plots like town houses
(`PropertyScope.SaleRefOf`; the outpost's owner sells one house of its own outpost from the panel's `InspectedSale`), and notes each sale's price
and buyer (a deed). A live trade (`Exchange`) offers the plots a faction holds in other factions' outposts.
- **Who.** A leader of the town's faction when that is a human faction (an outpost's owner, a played town's), paying from its money; for a town no
  human faction owns, a server admin (the command's `Admin`, stripped from a non-admin's by `CommandGate`), and the town pays (nobody's money). Never the holder's own faction (a
  single-player host is an admin).
- **Compensation.** 1.25 x the deed's price when the holder bought it on the market (at most 5 x the house's value), else 1.25 x its value: its
  BUILDING record's build target x 400, at least 1000. Nothing for a dissolved clan's house, which goes back at once. The command quotes it; a
  changed compensation, or a reclaiming faction that cannot pay, is refused.
- **Server options.** `--reclaim-notice <hours>` sets the notice (default 24; a landlord's notice to a tenant too); `--no-landlords` turns all
  of this and renting off (no plots, no reclaims, pending ones called off, every lease ended as on notice; the town-house market's sales stay)
  ([launch options](launch-options.md)); `--max-houses-per-town` caps the houses a faction holds in a town ([house cap](#house-cap)).
- **Notice.** 24 game hours by default, posted to the holder ("Empty it before then"). Meanwhile the house is not listed, sold, given or traded
  (`PlayerRoster.Locked`), and the reclaiming side may call it off. When it runs out, the holder and the town's faction must be the same (index and
  id) and the payer able to pay; the holder is paid and `PropertyTransfers.Give` hands the scope back, storages and their contents included (a town
  house to its static town's faction when a human faction plays the town, not for sale again; else an admin's reclaim gives it to the faction that
  owned it before its sale (`PopulationData.LevelOwnerOf`, so a town of no faction such as the Hub reclaims too) and puts it up for sale again;
  an admin-placed one public again). Else the reclaim is void, posted to both.
- **Rented houses.** Reclaimed from the landlord (the deed and compensation are its), and told to the tenant too; at completion the lease ends
  with the landlord refunding the tenant the unused part of the day. A town's faction renting out its own house ends the lease instead.
- **Holders in an outpost.** A faction holding a plot in another's outpost (`TownLookup.HoldsIn`) may open and close the outpost's gates
  (`ToggleDoorsOrder`, which unlocks a locked one as it opens it; the lock toggle stays the owner's); Unstuck does not move its characters out of
  that outpost; a shop counter in the house is listed under the outpost. Every outpost is made before the clans' buildings at a load, and the
  house market's sidecar keeps each plot's outpost (its owner and centre), as neither side's save files can name the other's outposts.
- **UI, both styles.** The selected building panel (`HouseReclaimLines`, from the snapshot's `InspectedReclaim` and `InspectedGateOpens`):
  "Eminent domain:" Reclaim (asks with the compensation and notice) or Call off for the reclaiming side, "Reclaimed in:" with the hours left for
  the holder, "Gate:" Open or Close on a held outpost's gate. Control channel: docs/agent-playtest.md "Seats". Saved in the house market's sidecar
  ([save](formats/save.md#house-market)).
- **Operator.** RCON `reclaim` starts the same admin reclaim for one house, or for every house a player's or clan's faction holds in towns no
  human faction owns (`HouseReclaims.OperatorReclaim`, [RCON](dedicated-server.md#rcon)).

Only built: no live run and no test covers it.

#### House cap

**Engine** (not in the original; `HouseCap` in `Construction/`). With `--max-houses-per-town <n>` (Clans server only, default 1, 0 disables;
inactive in single player and Co-op) a human faction holding n houses of one town takes no other house there: buying it from the town (a static
town's or an admin-placed one), buying or renting it on the house market, accepting it as an offer or claiming it from a dissolved clan is refused
with a message, and the offer stays open. A house counts for the faction that owns it (a tenant too) and for the landlord renting it out; plots of
outposts do not count. An operator's `property` does not ask, and houses held over the cap stay. Only built: no live run and no test covers it.

#### Renting

**Engine** (not in the original; `HouseLeases` in `Construction/`, on `PlayerRoster.Leases`; not without landlords). A house the market could sell
(a bought or admin-placed town house, or a plot, [eminent domain](#eminent-domain)) is listed for rent at a rent per game day
(`ListHouseForRentCommand`, the market listing's `Rent`). Renting it (`RentListedHouseCommand`) pays the first day and hands it to the tenant with
`PropertyTransfers.Give`, so doors, beds, storages, jobs and a held outpost's gates serve the tenant as an owner; no deed is written.
- **Rent.** Taken from the tenant's money for the landlord every 24 game hours (online or offline unless `noOfflineRent` skips offline due dates).
  One it cannot pay is retried each tick and posted to both once; `rentGraceHours` (default 24) game hours after it fell due the house goes back.
- **Ending.** The tenant hands it back at once, no refund (`EndLeaseCommand`). The landlord gives the server's reclaim notice and refunds the unused
  part of the day when it runs out. A dissolved or replaced tenant (index and id) gives it back; a gone landlord leaves it to the tenant. The
  house goes back with what is in it, the tenant's furniture and storages included (`PropertyScope.OfLease`, found without landlords too).
- **Locks.** A rented house is neither given, traded, sold, rented out again nor claimed (`PlayerRoster.Locked`), nor dismantled, cancelled,
  upgraded, downgraded or moved (`ConstructionSystem`); what stands in it is the tenant's to change.
- **UI, both styles.** Market tabs list it with its rent a day and a Rent button; the owner's panel has "Rent out:" beside "Market:"; a rented
  house's panel (`HouseLeaseLines`, the snapshot's `InspectedLease`) shows the rent and next due hour to both sides, End lease, and the notice's
  hours left. Control channel: docs/agent-playtest.md "Seats". Saved in the house market's sidecar ([save](formats/save.md#house-market)).

Only built: no live run and no test covers it.

#### Inn rentals

**Engine** (not in the original; `InnRentals` in `Construction/`, on `PlayerRoster.InnRentals`). Player-to-player per-bed, per-chest and bed+chest
combo rentals inside player-owned buildings or outposts.
- **Setup.** An owner sets a daily rent on any completed player-built bed (regular or skeleton repair) or unlinked storage chest
  (`SetInnRentCommand`, 0 unlists), and may link storage chests in the same building/outpost to a bed (`LinkInnChestCommand`) so both rent as one
  combo.
- **Renting and billing.** Another human faction rents the unit (`RentInnUnitCommand`), paying the first 24 game hours; rent auto-renews every 24
  hours (skipping offline due dates with `noOfflineRent`) with a `rentGraceHours` grace period (default 24, `GraceHours`). The tenant ends the lease at once without refund (`EndInnLeaseCommand`); the landlord gives
  `reclaimNotice` hours of notice and refunds the unused part of the day when it expires. Leftover items in rented chests stay with the owner on
  expiry; any non-allowed sleeper is woken and non-allowed container windows closed.
- **Visitors.** A character of another human faction ordered into a listed, unleased bed (or laid in it by one) pays the owner one day's rent when it
  lies down, whatever the bed's access tier (`InnRentals.VisitorRent`, `BedSystem.Cost`): "Paid c.{1} for bed rental.", and on a server the owner
  reads "Received c.{1} in rent.". The payment covers that faction in that bed for 24 game hours, as in a town bed; it makes no lease, so the bed
  stays open to others. Without the money the character is refused ("Can't afford c.{1} for bed rental."). A running payment holds while the owner unlists
  the bed or narrows its access tier; when a faction leases the bed it ends, and the owner pays the unused part of the day back. An NPC pays nothing
  by itself: a visitor who lays one in the bed pays the rent. Automatic bed searches pass over a bed that charges.
- **Access.** While leased, only the tenant faction may sleep in the bed or open/put/take/arrange the chest (`PlayerRoster.MayUse`,
  `ContainerAccess`, `ProductionSystem.Near`, `BedSystem.Cost`, `ClanShield`, `CommandGuards.UsableSite`): the landlord neither drags items in or out
  nor sees them (`World.ShownMachines` publishes a leased storage's items to its tenant alone, and selecting it opens no window), the landlord's
  hungry characters take no food from it (`TownDutySystem.Store`), and one marked as shop stock sells nothing meanwhile (`PlayerShops.ShopStorageMachineOf`). Leased sites and their host building cannot be
  dismantled, upgraded, downgraded or moved (`ConstructionSystem.RentedOut`). Rented units and the host building's doors (and outpost gates) stay
  accessible to the tenant even while the landlord is offline (`OfflineProtection.FrozenSite`, `LockSystem.PassesFrozen`) or the door is locked
  and private (`LockSystem` opens a locked door for a passing tenant and closes/re-locks it behind them, `CloseBehindDoors`). A tenant's doors
  shut the same way as [a frozen base's](replication.md#server-rules).
- **UI, both styles.** The selected building panel (`InnRentalLines`, from `WorldSnapshot.InspectedInnRental`) lets the owner set rent and link or
  unlink chests, prospective tenants rent, and landlord/tenant view due time and end the lease. Saved in `meitou-house-market.json`
  ([save](formats/save.md#house-market)). Whether a record makes a storage chest is read once per record id while the game data's
  `GameDatabase.Version` stands (`StorageRecords`; not saved or hashed): a seat inspecting a chest asks it every send.

**Observed** on a clans server with two headless clients: a visitor paying, refused without the money and covered for the day, a bed leased from the
panel, and that lease renewed and then ended for unpaid rent. Only built, with no test: linked chests, storage chests and the landlord's notice.

#### Dissolved clans

**Engine** (not in the original). Once a game second (`ClanDissolution.Step`, the population's inputs) a clan, never the first human faction, that no
seat plays (present or away), no player id is bound to and no living player character of is in the table (in the world, out cold, captured, or
suspended for the tick by `OfflineProtection`) is dissolved: `PlayerFaction.Dissolved`. It keeps its place in the relation table and the roster, so
corpses, buildings and saves still name it, but it leaves the published human factions (`FactionViewCache.Humans`: the war and peace list, the
host's Give faction, faction recovery) and every faction's published met factions (`FactionViewCache.KnownOf`, so the Faction tab drops it; the saved
met set keeps it), its names are free for founding and renaming (`ClanMembership.NameTaken`, the one test both ask), its treaties,
peace and war offers, property offers and invitations end, its squads without members are dropped, no join, Give or diplomacy command takes it again, and every player is told. Every site it
built gets the destroyed flag (a ruin without doors that needs Repair, as a beaten-down wall line); the town houses it bought stay as they are.
Founding a clan of all of a faction's characters and the last death reach it at the next look; a restart dissolves the clan its player was alone in at once (`SessionCommands.Restart`).

What it owned is abandoned: it stays the dissolved clan's (saved with it in the clans' sidecar, never the host's), is neither shielded by mutual war nor
frozen or raid-blocked as offline (`offlineCagesOpen` still opens its locked cages), and any other started human faction
may claim it. The selected building panel, both styles, shows "Abandoned:" with Claim on a building of such a property (the snapshot's
`ClaimableProperty`, made as `InspectedProperty` is, the tooltip the property's preview); Claim sends `PropertyClaimCommand`, which needs a living
character of the claiming faction within `PropertyTransfers.ClaimReach` (1000, ground plane) of a building of the property (or the house), and then
gives the whole property as an accepted gift does (`PropertyTransfers.Give`, free). A lone building of no outpost or house is no property, so it
stays the dissolved clan's ruin. **Observed** on a local headless server (2026-12-13; new Wanderer game, a clan's Small Shack outpost about 6700
east of The Hub): founding a clan of the clan's only character dissolved it and ruined the shack; a quicksave wrote it `dissolved` with the site and
outpost, a server loaded from it kept both the dissolved clan's, and a new player's character walked up and claimed the outpost. No test covers it.
A claimed ruin is stood up again with Build: it stays complete at full progress with the destroyed flag, so state 71 isBuildingDamaged counts a
destroyed building the player built as damaged (`RowStates.BuildingDamaged`); without that row 2's list A held and the order ended as it started.
**Observed** (2026-12-15, a local headless game in clans mode at 61160, -90440: a seat's Small Shack given to a second clan, that clan dissolved by
its seat joining the first, the outpost claimed): the Build order on the ruin passed its checks, started and left the builder idle (#2529).

### Order toggles

Passive/Hold/Block/Taunt/Jobs state belongs to the character (medic and rescue are job-list entries, [job lists](#production)) and relevant
systems; the rules follow [combat](game/combat.md#fight-lifecycle-and-orders). A player's character defends itself (32 Self preservation, a [decision step](#decision-step) goal) only when no order of its runs or can start (a
held Loot window ends by the [inventory pause](#inventory-pause)'s combat rule) and against an attacker within √33000 ≈ 182; Passive does not stop that but keeps it
from joining others' defence and from attack on sight. Hold adds attack on sight (goal 16, another decision-step goal; not Passive, sneaking outside a fight, or prone), and every target of a
holder (sight, self-defence, re-pick) passes the post test (`Orders.HoldPost`), measured from
its hold point; that test only says whom it may fight. It stands where it is until its target is within 40 of it and only then walks in
([fight steering](game/combat.md#fight-steering), `CombatSteering.HoldWalkIn`; no path round a blocked line either), so it does not run at an enemy that heads for it.
The hold point is `CharacterCold.HoldPoint`: where Hold was turned on, then each ground move's destination and each follow step's aim at the followed character's height (`MovementSystem.CarryHoldPoint`, as `Task_Follow`, [standing orders](game/combat.md#fight-lifecycle-and-orders)); not saved: a loaded holder holds where it stands, as setStandingOrder 12 does; **Observed**: the loader replays the jobs switch through it, Verified; Hold assumed alike. The player's own attack target (orders 5 and 61) is the exception: a melee fighter on Hold walks to it wherever it is, Passive or not (the original's chooser returns that focused target without the post test, and neither the walk-in's Hold test nor the path chase's applies to it, [fight steering](game/combat.md#fight-steering); **Verified** with the harness on the original 1.0.65: a player character with Hold and Passive on, CharStats `+0x12b` and `+0x12c` both 1, given order 5 on a Dust Bandit about 490 away ran about 270 from where Hold was turned on towards it, on "Attacking target" with its focus set, until the bandits knocked it out); a crossbowman on Hold never closes in, whoever picked its target.
On Block a melee fighter stays where it is whoever picked its target, until the enemy comes; only a blocked line sets it walking, until it is clear ([fight steering](game/combat.md#fight-steering), `Orders.Defending`).
A toggle (button or hotkey) sets every selected character to the opposite of the first one's state, so a mixed selection ends uniform (engine choice). Toggles and the run speed arrows also apply while paused ([time model](#time-model)).
New player characters start with Jobs and Ranged enabled. Jobs gates the job list and automatic rescue (the medic, robotics, splint, attacking-enemies, Bodyguard and Staying close jobs run regardless, as the original, [perma-jobs](game/ai-tasks.md#perma-jobs)). A right click on JOBS turns every job off, those too and the animals' Staying close (`CharacterOrders.AllJobsOff`, Meitou's: the original's right click does nothing), and a second one goes back to plain off; a left click turns JOBS on from either, as does any job added to the list (a Shift order, the Medic and Rescue buttons, a building's job menu), which turns the switch on as in the original. A fight already under way runs to its end (the decision step never stops a fight). The three states are one setting (`Orders.After`), and `PermaJobs.SwitchLets` is the one test of whether the switch lets a job-list job run (automatic rescue, sleep and the obedient slave's job read Jobs alone, which every job off always clears); Hold does not stop a bodyguard or follower from following (#838, [standing orders](game/combat.md#fight-lifecycle-and-orders)); direct orders still run. The saved `chase mode` is this switch. Saved toggles override
defaults, including explicit false values. Jobs is GAMESTATE_AI `jobs` ([perma-jobs](game/ai-tasks.md#perma-jobs)), every job off Meitou's bool `meitou jobs all off` beside it ([save](formats/save.md)); Meitou's older `meitou jobs enabled` is read, not written.
Sneak: sneaking speed cap and clips, quieter, smaller view factor; a hostile looker sees the sneaker only once its
spot meter fills ([perception](game/perception.md#spotting-a-sneaker)); the exposure feeds stealth XP.
Ranged (on for every NPC): a crossbow carrier takes the crossbow at any distance (Block too) and melees only when dry or with a threat
(anyone targeting it) within 40; off, it never shoots. Taunt and Passive act through the target score (`Combat.TargetScore`: Taunt +2 and its crowd term ×0.35,
Passive −1), which both the aggro look and the fighters' re-pick use.
New games select the squad's first member. The game host also selects the first member after
loading, before publishing the initial snapshot; the save reader itself retains saved selection.

### Inventory pause

**Engine choice** (Meitou only, `Player.InventoryPause`): a character holding an inventory window it was told to open, the loot window
(`OpenLootOrder`: a body, an own character, a pickpocket target) or a container's or machine's (`OpenContainerOrder`), stands still on that order while
the window is open.
- A machine's Inventory or Loot (a storage, a rock's output, a bench, a town's machine) is the same order 26 as a container's, as the original's
  (**Observed** in the original 1.0.68: a player character with only the Engineer job who opened a copper storage of his outpost and took a copper
  kept the goal Looting beside it for 1.5 game hours while its window was open, and put the copper away once it was closed). Its walk goes where
  its operators walk and arrives by their test (`ProductionSystem.MachineGoal`, `AtInventory`; a storage stowed in a carrier within its items'
  trading reach); the host shows its window once the world opens it, and that window closing, or the inventory beside it, closes it in the
  world (`ProductionWindows.CloseOpenedMachine`).
- Whether a loot opens the window or takes everything is fixed when it starts (`LootStart.OpensWindow`), so two characters of one seat can walk to
  two bodies: each opens its window on arrival, which closes the one before (#4495). Closing a window leaves a walk to another one alone.
- The window opening selects its opener alone and shows its squad, as a click on it (`InventoryPause.Focus`, the player's characters only).
- The order keeps running while the window is open (the loot's held task; a container's work in place is not `Done` while its opener holds it,
  `ContainerAccess.Holds`, a walk's arrival turning the walk's provenance into the work in place), so `DecisionSystem.Ordered` keeps every job
  (workstations, first aid, implicit jobs), goal and reaction off it. The player's next order ends it (a loot's task end closes the loot window; a
  container's window stays, as the original's).
- Combat: at the order's give (`InventoryPause.Told`) the character notes whether it, or an ally of its faction within 500
  (`isWithin50Meters`, flat), fights (in combat or attacking; for itself also a melee threat within 40). Noted fighting, its pause ignores
  combat; otherwise its pause ends once it or such an ally fights (`InventoryPause.CombatEnds`: the loot's task ends, closing its window; the
  container's work ends, the window staying).
- The player closing the window (`CloseContainer`) ends the pause, and the opener's jobs wait 0.5 s (`ResumeSeconds`, 15 ticks;
  `CharacterCold.JobsWaitUntil`, both job steps answer "an inventory window just closed"); the decision step asks it again when the wait is over.

### Lua in the tick

**Engine** (Meitou only): the KenshiLua mods run in the world's tick, not the host's frame. `LuaSimulationStep` adds `LuaTickSystem` at the
end of every world's systems (owner `kenshilua`, isolated as a mod's system, `GameMods.WorldExtensions`). Its serial inputs phase reads the
world into the bridge (hours, cats, scan, camera) before dispatching `LuaUiCommand`s (`LuaKeyDown`, `LuaHudClick`). On a tick it then steps
the scripts by 1/30 game second with the combat hits recorded since the last step. Between ticks (`World.ApplyingPausedInputs`) it only
dispatches the interface commands. Both paths drain deferred writes into [script commands](#script-commands) after the world took its due
commands. One lock guards all script calls and the drain, including on the tick-ahead thread. Each frame the host hands the bridge the
view size, camera, selection, pointer and held keys (`input.isKeyDown` reads that snapshot). The mods start, step, get keys and are listed in
`getGameWorld().activeMods` in load order (`mods.cfg`), as KenshiLua goes through the game's active mods. While paused the scripts get only the
interface's keys and clicks: their frame events, coroutines and HUD updates wait for the next tick. **Verified** by `LuaTickTests` (one step a
tick, a change applied the next tick, a key handed over in the paused step without a step). **Observed** (2026-12-09, Linux, `--no-gpu
--new-game`, a scratch Lua mod alone in `--mods-cfg`): its step count equalled the world's tick (607 at tick 607), stood still while paused,
and `step 60` moved it by exactly 60.

### Lua save data

**Engine** (Meitou only): what a KenshiLua mod writes into the GameData of its serialise handlers is kept in the save
([format](formats/save.md#mod-data)) and handed to its load handlers when that save is loaded (`LuaSimulationStep.CaptureGameData`,
`RestoreGameData`; `KenshiLuaHost`). KenshiLua runs these handlers after the original's own function (its public source,
`Hooks_PlayerInterface.cpp`; `onPlayerSerialise` and `onPlayerLoadFromSerialise` are other names of the same two events):

- `PlayerInterface::serialise`, called by `SaveManager::saveGame` (`FUN_140375360`) alone (**Verified**: one call of `FUN_1407f3e60`): at every
  save here too, the quicksave, the autosave and a report's included, between ticks. The GameData is new and empty at each save, as the original
  makes the record new, so a mod writes all it wants kept every time.
- `PlayerInterface::loadFromSerialise`, called by `SaveManager::loadGame` (`FUN_140373f00`) alone (**Verified**: one call of `FUN_1407f3fb0`): at
  every load here, once the loaded world is the session's and before its first tick, with an empty GameData when the save holds none of the mod's.
  A new game and an import do not run it, so there a script goes on with what it holds, as with KenshiLua.

Engine choices, not in KenshiLua: a script that starts (at the game's start and at a hot reload) also gets the load event, with an empty GameData or
what its serialise handlers gave right before the reload; and each mod has a GameData of its own, where the original hands all of them its own CAMERA
record, so a mod sees neither the game's fields nor another mod's. A mod whose handlers run out of the instruction budget, or write more than 256 KB,
keeps the last data it had in that world, with a log line; so does a mod the budget stopped earlier. A handler that throws is only logged, and what
it wrote before the error is what the save gets, as in KenshiLua (its `EventSystem.cpp`), so a mod that fails before writing saves nothing.

The GameData has KenshiLua's typed maps `sdata`, `idata`, `fdata`, `bdata` and `vecdata` (text keys, a value read as the map's type, nil removes,
`has`, `remove`, `clear`, `size`, `toTable`, `#`, `pairs`) with `add` and `addString`; its other fields and its lists are not there. Numbers keep
Lua's precision (KenshiLua's `idata` and `fdata` are 32-bit). `getString`, `setString`, `getNumber`, `setNumber`, `getBool`, `setBool`, `has` and
`toTable` are Meitou's own and keep their values apart from the maps, under text keys as well (5 and `"5"` are one key).

### Script commands

**Engine** (Meitou only). `ScriptSpawnCharacter` runs synchronously during Lua inputs before grid and partition construction, spending one
action. The returned object's `handle:getCharacter()` resolves the real slot and generation immediately, even beyond the 512-character scan.
A failed spawn returns nil. The squad must match the faction. An explicit player squad bypasses size caps. With no squad, the local player uses
the active squad or a new one when full, NPCs the last loaded squad of their faction or a new blank squad. A saved NPC platoon needs its
whole retained roster present so `AdoptSaved` can keep the extra member across saves and unloads. All paths check the template, walkability,
unique claims and finite coordinates and age. The population places the member on the ground at X/Z. An eligible home sets the first home of
the player faction or NPC squad. `ScriptRename` shares the editor's trim and length limits. `ScriptSetKnockoutTimer` replaces the medical timer
in seconds, including shorter durations and zero, leaving consciousness to the medical update.

**Engine** (Meitou only). `LuaActionApplier` queues deferred changes as `Scripting.ScriptCommand`s after the [scripts' step](#lua-in-the-tick).
These include name and timer changes, `ScriptGiveItems`, `ScriptRemoveItems`, `ScriptAmputate`, `ScriptSetBlood`, `ScriptAddFed`,
`ScriptSetPartHealth`, `ScriptSetAppearance`, `ScriptSetRace` and `ScriptSetStat`. `PlayerSystem` applies them in the next tick's inputs phase
or while paused with the interface's commands. Door actions queue `ToggleDoorsOrder` / `ToggleDoorLocksOrder`.
`ScriptCommandRules` holds the bounds whoever sends one: at most 20 items given (grade 0 to 100; made by the session's item factory, into the main
grid unless it is closed as a live animal's, then the backpack, stopping at the first that does not fit) and 50 removed, blood -200..200, a fed step
of -10..10 kept within 0..100, limbs 0 to 3 (left arm, right arm, left leg, right leg, matched in the parts' string ids), stats 0..1000 (through
`DebugCheats.SetStat`, covering both built-in `StatsEnumerated` and code mods' skills), and organic body part max HP 1..2000 (stored in
`HealthPart.ScriptBaseHp` and saved as `meitou basehp<k>` only when set, so unmodded saves write no extra key) with flesh clamped to `-3*max..max`
(robotic/replaced limbs are skipped); `ScriptSetAppearance` and `ScriptSetRace` share `CharacterEditing.ApplyAppearance` and
`CharacterAssembly.ApplyLook`, sanitizing pickers/sliders against the target race while keeping custom script keys, preserving trained stats,
existing medical state (blood, hunger, knockout, via `MedicalState.SetRaceParts`) and stumps/prosthetics on race changes, and rebuilding both
`Appearance` and `OwnAppearance` (leaving the character untouched if the look cannot be built); a gone character or a non-finite value does nothing. An item to remove, and `world.gamedata:getDataByName`, match a record's string id or
untranslated name (`GameRecord.BaseName`) before its shown name (`world.gamedata:getData` looks up by string id directly), and a character's
`race_id` is its race's untranslated name (with `race_string_id` carrying the FCS string id), so a script finds the same records in every language.
**Observed** (2026-12-09, Linux, `--no-gpu --new-game`, a scratch Lua mod): `giveItem` of Hashish x2 and `medical.blood = 42` on the start's
character put two Hashish in its main grid and its blood at 42 at the tick after the script ran. **Verified** by `ScriptCommandTests` (main grid,
the untranslated name, the bounds, the next tick) and `KenshiLuaTests`.

## Movement and paths

`MovementSystem`, `PursuitSystem`, `IAgentWalkability`: schedule/query asynchronously, publish at
boundaries, follow ordered path points, steer/separate using previous state and project to ground.
New move orders preserve reusable paths; attack pursuit reschedules target paths. Turning can
hold translation while facing changes. Original speeds/encumbrance and research are in
[pathfinding.md](game/pathfinding.md); footprint clearance/water costs come from nav queries.
Heights use the character's (or clicked) Y to pick stacked floors; long paths have a provisional tail.
A character out of the camera's view steps on twice the tick time, as the original's off-screen update time does
([game loop](game/game-loop.md#update-time-off-screen)); without a camera (`World.View` null) the time is the tick's.
A walk's end is `CharacterCold.WalkEnd`: `Finished` (the path followed to its last point), `Failed` (no path, blocked past the limit, stopped at a locked door) or `None` (still walking, or another system stopped it); the AI's arrival reads it ([isAtLocation](game/ai-tasks.md#planner)).
Path requests (`PathService`, `PathQueue`): an answer is taken in at the start of the next tick (`MovementSystem.Inputs`, by request id), and a synchronous
service (tests, probes, duels) answers inside `Submit`, so its order never depends on a thread. Asynchronously, a request the same character has
replaced is dropped, and the queue gives short requests (straight distance up to 1000, the near lane) to any thread before long ones, plus a thread of
their own. A server's world serves the owners in turn within each lane ([server scaling](#server-scaling)).
Squad followers follow the original ([squads travelling together](game/pathfinding.md#squads-travelling-together)): `Formation.Layout` gives each
member a slot by its faction's `squad formation` (`World.FactionFormations`, RANDOM without data), kept in `Squad.FormationSlots` and rebuilt in
`MovementSystem.Inputs` (serial) when the formation, head or members change; the draws are keyed by squad and that key. A squad mate aims at its slot
turned onto `FollowHeading`, one second of the leader's travel ahead; anyone else (a follow order across squads, a contract's mission target) keeps
20..40 from its target. `FollowSpeedFor` is the original's desired speed. Engine choices: it is capped by the top speed only (not the speed mode);
a squad's slaves go with the head (Meitou's slave owner is a faction); CARAVAN side members are placed even without a SQUAD_2 member; the building-door
aim (`ShutOutAim`) counts a building as shut when all its doors are locked and whole, and takes the outer of the door's points (15 either side of the leaf) as the side away from the leader; within `DirectDistance` 50 it steers straight, farther, or for `FollowPathSeconds` 3 after a blocked step, it takes paths. A step blocked while it steers is no blocked walk: it asks for its path at once (still every `RepathSeconds` 0.5), with no `FailedPathWait` and no count against a leftover path (**Observed**, #2052's save, headless: a squad mate blocked near 84437, 10262 stood 2 s, then took a path). At its path's end it takes no wait either ([following](game/pathfinding.md#squads-travelling-together)).
A `FollowOrder` (the context menu's Follow, order 31) makes a character follow another the same way (`CharacterCold.FollowOrder` replaces the leader; a leader following a squad mate makes that mate the formation's head) until a move order replaces it or the target is gone (then Idle); not saved.
Separation and push-out (`MovementSystem.AddSeparation`, `NotePushOut`): each character looks within its radius + 40, as the original's avoidance list.
Out of a fight it puts itself out of the deepest body it overlaps, standing, walking or closing on its spot, by the original's positional push-out and
velocity turn ([bodies in the way](game/pathfinding.md#bodies-in-the-way): circles of the two radii, footprint × size, 8 for two humans; two humans each
take half, the smaller body most of it); one in a bed or cage or sitting is not in the list, and a sitter is not moved. Overlapping standers part at once
and then stay, so a crowd round one node does not pack and a walker in it gets out (`AiTests.Squads_get_homes_keep_shop_at_its_node_and_sleep_in_their_beds`). A fighter (in combat or in its footwork) keeps the soft separation
instead: a neighbour within the two radii pushes it, and the steering needs that. Any walk ends when another body covers its last point, a walk onto a
spot too, as in the original's mode 2. **Observed** (#1585; headless scratch run, the soft push on standers): a human and a footprint-10 body ordered
together to one point, the body shoved her 5.3 off her goal and out to 14. Of the soft separation (fighters), with a fixed 8 Beak Things (footprint 16) leading a runner came
as close as 2.5 to 6 and five of them failed the [body room](game/combat.md#attack-slots-and-circling) on every ask (4251 refusals in 30 s, no bite); with the two radii the
closest pair stays 16 to 19 apart and the pack takes its bites in turn (**Observed**, headless probe, #1419).
Body contact (engine choice): standing bodies are solid over `BodyShare` 0.6 of the radius (2.4 for a human). After its step, each
character takes half the overlap with each separation neighbour's last position (not one predicted from its velocity, which in a jam is wanted, not achieved), averaged over those it overlaps (a sum shakes a packed crowd); its own velocity into a body it already touches is dropped (pressing ranks would squash the front), but a walker
blocked head-on by one body keeps a tenth of it along that body's edge (`MovementSystem.HeadOnSlide`, engine choice). A path walker is not in another
walker's way (`InTheWay`); one in a bed or cage does not give; a sitter (resting or on a used seat, no path) is
never moved, by contact, separation or push-out (**Observed**: the original pushes no sitter), and is not solid (walkers steer past), lying and carried bodies are not in the way, a character closing on its spot
is not stopped by contact, and an unwalkable result falls back to its own step.

## Navmesh

Own DotRecast builder/cache (`Meitou.Simulation.Navigation`), not Havok runtime. Default cells 2, height 0.5,
288-cell tiles, 8 a zone side (a building interior is one tile), agent height 18/max climb 5 (two cells connect over a shared free space of 18 − 5); ground/water/door
areas. A* checks portal clearance (radius per wall end, default radius 4), water costs and doors. `NavAdapter` exposes simulation interfaces;
`ZoneGate` holds population until ready. Collision and world placement rules:
[collision.md](formats/collision.md), [pathfinding.md](game/pathfinding.md).
Cache key: the zone's building hash (id, position with height, full rotation, destroyed, layout names of the buildings near it), the build settings and a content hash (`NavContentHash`, by name, size and write time: the data
files in load order, a fingerprint of each code mod's record changes in the [data phase](modding.md#data-phase), `seeds.def`, the height, blend, biome, map feature and overlay maps, every zone, level and interiors file of every
level layer, every collision file a record names (collision and boundary fields, any `.xml`) as the install resolves it (missing ones too),
its cooked file when present, and the DotRecast version). Changes trigger a rebuild, which dedicated servers can
[run in the background](dedicated-server.md#server-config). The F10 menu's Tools "Rebuild navmesh zone" (`NavSystem.RebuildZoneFresh`) builds the loaded zone
under the camera's target from scratch, skipping (and then overwriting) its cache file. A rebuilt mesh is always published again, also when its kept
set equals the old mesh's. The cache holds the zone's own pruning; the kept set of every loaded
zone is resolved again whenever one is published or unloaded (the border rule toward unloaded sides, the neighbours' kept edges, `KeepAt` points;
[zone borders](game/pathfinding.md#own-builder)); the flood, the interiors' carry and the fallback region never pass an exterior edge under 9 units
([narrow portals](game/pathfinding.md#own-builder)). Unloading a zone skips its queued build;
a running one is still cached but not published, and its task is cancelled. By default a zone's tiles and interiors build in parallel on every CPU
but one under a loading screen and a quarter of the CPUs in play (`NavMeshService.BuildSettings`). A missing mesh under a player or at a crossing
they wait for on a server gets a third in play. Under Linux hybrid pinning the increase only goes up to half the background CPUs with other
requests queued or active, or all but one for a lone request. **Observed** (Release, Ryzen 9950X3D, .NET reporting 12 CPUs, two builders,
nine simultaneous cold loads under players in the base game, median of three runs): 4.16 s with three threads per zone, 3.43 s with four.
**Observed** (allocation trace, coming down into unbuilt zones) the tile
builds allocated ~13 GB in 5 s and, on every core, starved every simulation system and the render thread into 100-180 ms frames.
A tile's heightfield stage is ours (`NavTriangleRaster`, `NavSpanField`, `NavTileSpans`, `NavCompactField`: rasterization, the two span filters, the
compact field; adapted from DotRecast, same output) in arrays rented from `ArrayPool<T>.Shared` for the tile: a rented array is longer than its
count and is the tile's only until it is built. DotRecast's own allocates an `RcSpan` object per rasterized span, a builder object per compact span
and its per-column arrays (294² columns a tile, ~0.7 MB each, so on the large object heap) for every tile, the span objects referenced until the
tile's compact field is built. **Observed** (2026-11-19, Ryzen 5600X, 32 GB at 78-88 % memory load, play benchmark of
`bench-bases-2026-10-27` from an empty navmesh cache, ~165 s of play, 65-88 zones built; DotRecast's stage, then ours): 124 -> 79 GB allocated, gen0
pauses 11.5 -> 1.8 s, gen1 20.4 -> 1.7 s, blocking gen2s 2 -> 0, frames drawn 5203 -> 7012; with `System.GC.HighMemoryPercent` at 80, under
that load ([engine.md](engine.md) "GC"), blocking gen2s 27 -> 1 (22.4 -> 0.8 s) and frames over 500 ms 34 -> 3.
The cache files of the 78 zones built by both heightfield versions are byte-identical. DotRecast's region stage accounted for about 40 of the 79 GB.
The tile region stage adapts DotRecast's watershed and monotone partitioners. Each tile rents one array for region IDs and, for watershed,
distances. The unblurred distance buffer is reused for expansion. Each worker reuses its level stacks, expansion updates, sweep buffers, region
records, adjacency lists and compact span builder. DotRecast builds the contours and polygon mesh from the resulting compact spans.
**Observed** (2026-11-19, same benchmark, two interleaved pairs, DotRecast's region stage then ours): 73-74 -> 37 GB allocated (DotRecast types
29-30 GB -> 0.3), gen0 collections 658-679 -> 269-272, gen0+gen1 pauses 2.2 -> 1.6-1.7 s, frames and segment times within the runs' spread.
Zone cache files from cold runs of both versions are byte-identical, except zones 28,29 and 49,14, which come out in one of two versions from
run to run with either version.

A change to the player's buildings (`NavSystem.AddRuntimeBuilding`, `UpdateRuntimeBuildings`, `RemoveRuntimeBuilding`; the host calls them when a site
is complete, moves or goes) rebuilds the zones the building reaches (`NavRuntimeBuildings.ZonesReached`: its own and the neighbours within `Reach` of it, one for a
building in the middle of a zone), and only those loaded (`NavMeshService.Rebuild`; the others are built with the buildings when first asked for). The worker takes
the zone's cache file when its building hash is the one in it, else gathers the whole zone and builds all its tiles and interiors; the new mesh replaces the old one
in one publish (`NavWorld.With`: the zone's border links and its neighbours' are made again, the other zones' link tables are shared). The kept sets
(`ZoneKeptSolver`) are worked out again only for what the change reaches: the zone, its neighbours, and each zone that grew past its own pruning from one of them
(`_fedBy`); the result is the one `ZoneKeptClosure.Resolve` gives for all loaded zones (**Observed**: equal after each of 370-380 random adds, removals,
replacements and standing points on 210-220 zones of the base game's cached meshes, their own kept sets thinned at random or not; the server's gains are in
[Server scaling](#server-scaling)).

## Animation

`AnimationSystem` produces named layers/weights/times; `AnimationLibrary` supplies race clips,
lengths, masks and selection data. Movement, held care/lying clips, melee/ranged actions and hit
reactions use researched animation rules. Root motion advances with clip time; relocation keeps
separation by footprint radii and drops blocked components. Rendering consumes snapshot layers;
shape/skinning belongs to the character renderer. [animation.md](animation.md).
`PursuitSystem` sets `CharacterCold.CombatRunning` by the original's rule (body gap over `CombatTuning.RunGap` 90, off under
`FootworkGap` 70, on while the target flees; footprints stand in for the radii, the navmesh-blocked chase is not modelled). Running, a
fighter keeps the plain walk/run clips, full speed and the drawn weapon; otherwise it takes the combat clips and the signed speed, capped
at `FootworkSpeed` 18 ([combat](game/combat.md#combat-stance)). A move or follow order ends the character's fight (`CombatSystem.Inputs`:
target, stance and drawn weapon dropped), as the original's new task and movement goal do; it fights again only when attacked once idle.

## Bodies

`BodySystem` / `FirstAidSystem`, `Meitou.Data.Gameplay.Bodies`: race/stat/part factories,
medical tick, blood/hunger/parts, knockout/death, healing, limb state, move speed/encumbrance and
moving XP. Combat hits use the same body state; avoid double medical ticks. Treat/rest/medic
orders find eligible still patients, walk to reach and apply aid serially. The medical time is the step's dt plus the
update budget's turns ([character-stats.md](game/character-stats.md#time), which owns the original rules).

Limbs: `HealthPart.Limb` / `Replacement` / `ReplacementItem` per slot; saves round-trip them ([save.md](formats/save.md#limbs-medical_state-limbs)).
A severed limb queues (character, limb, drops) on `CharacterTable.LimbsChanged`; between ticks the population system rebuilds the look
(`Loadout.Limbs`: stump or prosthetic mesh, natural limb hidden) and drops the race's severed-limb item (Ground items), except for an eaten
limb: the sever's third argument gates the item, 1 from a blow, the medical tick and the rack, 0 from being eaten (`FUN_14064f300`,
`FUN_14064f5c0`, `FUN_14029af90`, `FUN_140650370`, **Verified** by decompile). Prosthetics are
fitted and removed by holding them onto or off the limbs window's slots (a `*_replace` section takes a LIMB_REPLACEMENT of its side on a stump; lifting a fitted one leaves a
stump; [held item](#items-and-eating), rules in [character-stats.md](game/character-stats.md)) or by a right click (`QuickMoveItem`).

**Engine**. Multiplayer drops carry a real-time deadline (`meitou drop expiry` on the loose ITEM, Unix seconds as text; disabled in co-op). Severed limbs
last at most one hour. Weapons, crossbows, armour and prosthetics explicitly discarded from inventory or loot last at most 24 hours.
The timer ends on pickup. Bags, camp and slot loot, older unmarked drops and other placements have no such timer.

Ground items: `World.GroundItems`, loose items: the save's (zone `1-itemlist`, read and written by `Saving/GroundItemSave`,
[save.md](formats/save.md#zone-files)) and the severed limbs combat drops; at most `GroundItems.Limit` dropped in play (default 1024, up to 4096 by the Advanced setting "Dropped items kept"; the oldest of those goes; read ones
and a camp's are not capped); those not kept go when their zone unloads, as in the original ([zone unload](game/carry-loot.md#ground-items-and-zone-unload)); published with a revision. A dropped limb lies 5 units to its side of the character on the floor at or next to that spot within 20 of the character's height (`IWalkability.FloorNear`), else next to the character, else at its place (engine choice: the ground under the spot alone was the storey below where the spot is off the character's floor, past its edge or in the hole a rack or bed cuts in the floor's navmesh), an item dropped from the inventory 3 units ahead (nearer, down to its feet, while the spot is not one the character could stand on within 4 units of its own height: the simulation knows the height of walkable ground only, and off it answered the terrain under a walkway or a wall's top, **Observed** on a town platform: 37 to 40 below and 78 to 90 above within 2 units of the walkable edge; the original casts a ray down 99 from 25 above the point, [carry-loot](game/carry-loot.md#dropped-item-placement)), both at a random
yaw. The original (`FUN_14064edc0`, **Verified** by decompile) makes the RACE `severed limbs`
item of the cut slot (`SeveredLimbItem`, an `Item` subclass) at the character's `bone name 2` bone of that part: position and orientation from the bone, in-world mode set
through the item's vfunc +0x228 (`FUN_14075d9b0`; its vfunc +0x2d0 `FUN_14075d660` stores them at `+0x48` / `+0xb0`; then `FUN_14075db20` and `FUN_14075e5d0`, which creates the physics object and toggles it by the item's `persistent` key, 1 to 3 only (limbs: 0),
**Observed**), and its PhysX object (a dynamic capsule from the item's `physics file`, [collision](formats/collision.md#item-physics)) falls from there. Engine choice: the host draws that fall (`GameHost.UpdateFalls`, display only; the simulation keeps the rest point): from the stump's bone (`bone name 2`, sampled once its character is drawn), free fall at 98.1 from rest, a drift to the rest point, then a 0.25 s tip; the placement comes on landing (none in the animation sandbox, where the piece stays drawn). A dropped item that is not a limb is placed by the original's rule ([planted weapons](game/carry-loot.md#dropped-item-placement), `GameHost.PlacedPose`). A limb the host lays as it would rest
(`GameHost.LaidFlat`): its mesh bounds' thinnest axis up (the severed limb meshes are plain static meshes lying along +X, bounds read equal to their vertices, **Verified** on every `severed limbs` mesh of the install's
merged data), its yaw, tilted to the terrain slope under it (the heights round the drop point over the item's own size; not on a building's floor, where the simulation's ground is used flat), and set down so that none of a
5x5x5 lattice of points of its bounds is below the rendered terrain under it. A weapon, modelled along +Y, lies on the flat of its blade. Read items are drawn by their saved position and whole rotation (a save writes a drop's drawn pose; a yaw-only WEAPON, ARMOUR or CONTAINER is laid again: [placement](game/carry-loot.md#dropped-item-placement)). The host adds each as a runtime world-object
placement of its record's `ground mesh` / `mesh` (else `steel1.mesh`, as the original; a bare weapon's `bare sword` not modelled; `GroundItemSync`, `WorldObjectLayout.Item`). A right click on one (on its collision where it is drawn,
[collision](formats/collision.md#item-physics); pointer `pick_item`) gives `PickUpItemOrder`: the nearest able selected character walks to it and, within 15 units on the ground plane
(`PickUps.PickUpReach`) and under 20 of its height (`PickUps.PickUpHeight`, engine choice: not through a floor; the original's arrival at a loose item tests no height, [work distance](game/buildings-production.md#work-distance)), or once its walk to the item has finished whatever the height (`isAtLocation` also holds when the mover is done: an item on a high shelf is taken from the floor, #990), puts it in its inventory (`Inventory.Add`), or when it does not fit, wears it in its free equipment slot (`InventoryCommands.TryEquip`; a bag in a free `backpack_attach`, `TryWearBag`); what does not fit
stays on the ground. The Advanced setting "Loot into backpack" (`World.TakeIntoBackpack`, off by default: the original has no such option) puts a player character's pick-ups into its backpack first, and its right-click takes from loot, containers and storage as an open bag window does (`BagFirst`). Another order or a stop ends the walk. A picked-up read item keeps its ITEM record's keys in its inventory record. Engine choices.

Town interiors' loose items (`Items/ItemSlots`, the original's rules in [loose items](game/factions-squads-towns.md#loose-items-in-buildings)): each ITEM_PLACEMENT_GROUP of a town
building's interior layout (`TownBuilding.ItemSlots`, id `<building>/item<n>`) is a slot registered with the town's fixtures. A due empty slot in an active zone gets one item
(weighted pick, a weapon with a manufacturer and model, armour with the grade quality of the owner faction's armour chances: engine reading) laid flat at the slot, turned at
random for `random yaw`, owned by the building's faction (`GroundItem.OwnedBy`) and not counted against the limit; when it leaves the ground the next is due in an int of
[min, max] game hours. Builders fetching materials skip items another faction owns; taking one is stealing, as any owned loose item. A save writes each slot's item or due
hour into its group's record of the house's saved interior, and a load reads it from there ([save](formats/save.md), `PlacedItemSave`). Engine choices: an empty slot's due game hour is also saved as `meitou slot due item<n>` in its building's GAMESTATE_BUILDING (`ItemSlots.WriteDue`,
[save keys](formats/save.md)), and a slot saved empty waits for it (capped at its longest respawn time from the load) and claims nothing; on a reload each other slot
takes the nearest saved loose item of its group's records (older Meitou saves list every slot's item): one in its X and Z (0.1) up to 20 above or below (a long weapon leaning on a
rack has its middle up to 15.3 above its slot, **Observed**), else, for a slot whose group holds no item, one within 2 in XZ and 10 in height, and in both cases nearer to it in 3D than to the building's other slots (shelf spots
lie closer than 2, two in the Hub's bar 1.6 apart, **Observed**, and shelves stand above one another); a claimed one replaces the item the group holds; unclaimed saved items lying within 0.1 in 3D of an inactive interior layout's slot of a non-emptied town building (matching that slot's group) are dropped on registration so items from an older or replaced layout do not float in mid-air (#1077); upper-floor items are not hidden when a lower floor is viewed.

## Items and eating

`Inventory`, `ItemFactory`, `FeedSystem`: grids, stack limits, backpacks, quantities/charges,
load and eating. ITEM `stackable` is an integer, not boolean; gear stacks cap at one.
Transfer/split/top-up through inventory APIs. Eating follows the original's auto-eat (own items, backpack,
squad mates' backpacks; bites of 50) and NPCs are fed by their hunger floor, not rations:
[character-stats.md](game/character-stats.md#eating). Container bonuses: [economy.md](game/economy.md).

Inventory moves validate snapshot identity, bounds, occupancy, stack limits and equipment
type/armour slot. Weapon sections are 10×2 (back) and 7×1 (hip); other equipment slots hold
one compatible item (the belt: an ITEM with `slot` 14, the lanterns, [lights](formats/lights.md#carried-lanterns)). These are engine constraints, not a complete original-game rule set.
Backpacks move intact between pockets and their attachment slot; a bag goes inside a bag (a worn one or one on the ground) only empty
("Container cannot be placed here unless it is empty."), while a building's grid takes it holding items: the original refuses it only when the
receiving inventory belongs to a CONTAINER ([holding an item](game/ui-screens.md#6-inventory-trade-dialogue-build)). Equipment moves refresh worn
appearance and combat gear; pocket armour
does not grant worn bonuses. Race limits apply to every equipment and prosthetic slot of a character (drag, right click, trade, loot, captive clothing; `ItemInstance.WearableBy`, rule in [holding an item](game/ui-screens.md#6-inventory-trade-dialogue-build)); worn items are never taken off for it. `InventoryCommands.Arrange` and `Inventory.AddTo` follow the original's ARRANGE and auto-add; a limited storage's
stacks start from 1 (`Inventory.Limited`). Rules: [holding an item](game/ui-screens.md#6-inventory-trade-dialogue-build).

Held item (`Player/HeldItems.cs`, `HeldItems`, owned by `PlayerSystem`): `PlayerState.Held` is the item on the mouse with its origin (window `ItemOwner`: a character, the open trade's stock
or a site; its root inventory, section and cell) and the character holding it. `LiftItem` takes it out (the whole stack or one unit; a fitted prosthetic comes off; a machine slot's
units are made into an item), `PlaceHeld` places, merges or swaps it (the swapped item becomes the held one), `GiveHeld` adds it to a squad member in range (let go over the portrait), `DropHeld` puts it on the
ground (own windows only), `ReturnHeld` puts it back (old cell, else `Inventory.Add`, else after arranging, else the ground; for a live animal both adds leave its grid out and only its bag is arranged). Stock goes only to the customer and is bought when placed
(`TradeSystem.AffordHeld` / `PayHeld`, a stolen sale's `CaughtSelling`); out of the open loot it is marked stolen as a loot is and may butcher the body (`CarrySystem.TookHeld`); out of
another faction's container it is marked stolen. It goes back each tick when its window closed or its holder is down or gone (`KeepHeld`) and before a save (`World.ReturnHeldItem`,
`SaveCapture.Capture`). Hashed (record and quantity), not saved; the snapshot publishes `Held` and the serial of the last held command applied (`HeldSerial`).
`DebugHoldItem` (the debug menu's Items window) makes a new item on the mouse from `ItemOwner.Nowhere`: it counts as the player's own, is given at any
distance, and every way back (`ReturnHeld`, a refused placement, a save) deletes it; `KeepHeld` leaves it to the interface, which deletes it when the Items
window closes.

## Combat

`CombatSystem`, `CombatDatabase`, `Fighter`: attack scheduling, equipment/techniques, stance,
block/dodge, armour and per-part damage, stun/KO/death, combat XP. Read previous combat state;
ordered effects apply hits. `TickMedical=false` with BodySystem, `SelfApproach=false` with pursuit.
A fighter faces its target only while it has no pursuit path; on one, movement steers (facing the target each tick
undid the turn to a waypoint over 90° off the line to it, and the walker froze), and outside a swing, a defence and a stumble, in which only
`CombatSystem.FaceTechnique` turns it ([combat.md](game/combat.md#facing-and-movement-in-a-swing)).
Original formulas, constants and unresolved technique terms: [combat.md](game/combat.md).
Hits, pauses and initiative follow combat.md "Hit reactions" / "Pacing"; the combat system picks the stumble
clip (through the animation system's chooser) and holds the fighter for its length. No wait before the first swing, a swing with nobody in its attack zone waits 0.5 s and the loser of the
initiative roll 0.5 s; each blow (its packet times the hit's `power`) resolves against everyone in its attack zone, slaves in the original's case (`CombatSystem.Strike`, combat.md "Attack zone"; doors and walls are hit only by `LockSystem`'s bashing/smashing). Fighters in their footwork face their target and side-step
([animation](animation.md#side-steps)). Engine choices: the initiative roll is drawn per pair and tick so both
sides agree; a target that would not swing back (stumbling, defending, not fighting, or in
Block) is simply attacked; one that lost the roll to a fighter becomes its target.
A defence starts on the tick it is chosen and can miss the block or dodge window even after a successful roll.
The attack technique, attack slots, the 5-fighter engaged list and circling follow combat.md "Attack technique choice" /
"Attack slots and circling" with the engine readings listed there (Advanced setting "Attackers per target", 1-5: Faithful, the default, the
loaded CONSTANTS value, 1 unless a mod raises it; Meitou 3); the block break-out ignores the 10% lower bound; only a heavy bolt staggers.
Close in, fighters move by the original's force-based fight steering (combat.md "Fight steering"), not paths; from afar or without a clear line they walk paths to their technique reach (`CombatTuning.StandGap`). A landed or
blocked blow takes a defender fighting the attacker off the attacker's engaged list (`FUN_14060a2f0`), so it asks again.
Target choice (`CombatSystem.ChooseTarget`, combat.md "Target selection"): a fighter whose task target goes down ends its fight at once; one whose other target goes down
chooses again at once; while deciding it chooses again every 1 s (0.3 s on Hold), except for a player's pick. With no candidate, or when even its current target fails (a holder's
that left the post test, a player's beyond 400), it fights on without a target until nothing is left (combat.md "Leaving a fight"). Candidates are its attackers, its threats and, for a bodyguard (row 45), its protectee's attackers, each known to it or the protectee (a sense entry) (+10 for one the protectee does
not fight back that has under 2 attackers); a crippled one is left out of these lists, and their best must score above -100; not of its faction or squad (the current target excepted).
A squad mate's attackers are no candidates. With none, the enemies its senses saw or heard at their last look (`CharacterFacts.Senses`, perception.md "Senses"), the current target
among them with its stubbornness; an NPC's chase may give it up sooner (`AggroSystem`, 24 s unsensed). "Intended aggression ≤ 0" is a fight-off candidate not counting the chooser's faction an enemy (engine
reading); getting up is `CharacterCold.GettingUpUntil`, from waking for the ragdoll blend (only after a whole-body ragdoll) plus `CombatSystem.GetUpClipSeconds` (`standing up 3` to `GetUpEnd` at its play speed; none when carried or in a bed),
during which it neither walks, works nor fights (Task_GetUp, the act-out of the get-up order 65 / 52, [order queue](#order-queue); it counts as staggered for the work systems).
Only a melee fighter blocks, dodges, rolls a stumble break-out dodge, or contests initiative (while shooting a crossbow the melee fight is off, matching `Task_RangedAttack`). A landed blow on a shackled defender knocks it out 25% of the time (`PutDownKoSeconds` with 0.002: 3 s). A hit on a
character outside a fight that is getting up does nothing more; on any other (not a gunner) its task ends behind the Stumbling order 147 and starts again
afterwards (a lock's, site's or machine's progress stays with the object), and a picked stumble clip stops its walking and its work
(first aid, lockpicking, building, operating) until the stumble ends (`CharacterCold.StaggeredUntil`): at the character's next look, or the clip's end for
one whose chooser does not run. A fight's end puts no weapon away: a player's character sheathes once it is neither walking nor following on an order,
an NPC by its planner's UNEQUIP_WEAPON step (one without an AI at once).

### Ranged

Crossbow reload/steady aim, skill spread, bolt flight, ammo, obstruction and friendly hits are
simulation state; `Schedule` advances bolts. Targets without medical bodies do not stop bolts. Bolts and the line of fire stop at the
terrain heightmap and the buildings' collision triangles (the ragdolls' environment, `SolidHits`), not the walkable surfaces (a roof over
the shooter counted as ground); bolts also at the foliage's own collision, as the original's flight mask holds it
([flight collision](game/combat.md#shot-origin-and-flight-collision)). The segment is cut into 32-unit pieces and each piece tests the
triangles of the cells it spans (Möller–Trumbore), the nearest crossing kept and of equal ones the first; on `RagdollGeometry`'s cells
([ragdolls](#ragdolls), "Scene") it tests `Vector<float>.Count` triangles a step with the one-at-a-time test's float operations in its order (no
fused multiply-add), taking the lanes' crossings in triangle order and a crossing at fraction 0 from the one-at-a-time test, so every answer is the
scalar loop's. A building is there once its zone's collision has been read on a worker (about 0.1-0.2 s a zone, headless, Black Desert City),
and a zone loads only after that, as in the original ([zone loading](game/game-loop.md#zone-loading-and-collision)), so the loaded zones'
buildings are always there. Collision still being read (a zone not loaded) holds the line of fire's shot, and the closing ray (as far as its
target), the melee alert line and the sight ray (`SightRay`) count it as blocked; a flying bolt passes it, as the original's flight ray meets only what its scene holds
([flight collision](game/combat.md#shot-origin-and-flight-collision)).
A crossbow reload paused by the fight's end or a switch to melee resumes where it stopped (as the original's controller timer,
[combat.md](game/combat.md#turrets) fire gate); in a fight without a target the controller stays on (state 3) and the reload counts on.
Bolts and the line of fire hit each character's click hull, an axis-aligned box from the race's `hull size` (`CombatSystem.HullHalf`); the line of fire and the closing
ray follow the original's tests ([combat.md](game/combat.md#line-of-fire-and-the-hit-shape)). Engine bounds: the line of fire looks the loaded ammunition's range on (the crossbow's `range` for base data; at
least to the aim point), the closing ray `RangedTuning.RayReach` past its target for the ground (9216, the loaded terrain two zones on) and, where
it meets none, `RayBuildingReach` (2000) for a building; the original's rays are unbounded. The closing ray is cast once a tick by each shooter walking
in, at about 25 µs and no allocations, as with the single 2000 unit ray before it (the ground past the target is sampled every 100 units, not 20). Not modelled: the aim clip's blend before the steady time
counts, the near-camera gate on aiming, and the controller's own target choice (Meitou's crossbowmen choose as fighters do, every second).
Ranged state is hashed when used. Weapon/turret research: [combat.md](game/combat.md). A data mod's ammunition lists and per-ammunition bolt
fields (Meitou): [modding](modding.md#registration-surface), "Ammunition".

Turrets (`CombatSystem.Turrets.cs`, the gunners and gun state in `TurretManning`, facts: [combat.md](game/combat.md#turrets)): one serial step after the bolts fly finds the gunners and runs each manned turret in key
order: target choice, reload, aim point while loaded, turning the parts (`TurretRig`), and the fire decision (in range from the gunner, aimed within 1°, steady 0.4 s, line
along the barrel clear); harpoons are the gunner's bolts (hits, XP, crimes). A gunner is a player character operating its turret or a town's (`CharacterTask.Operate`, below; a town turret is a `townwork:` machine made on the
first order, `ProductionSystem.TownTurret`) or an NPC standing at the turret its squad claimed (AI turret goals); one per turret, the player's characters first (engine choice: a
player gunner takes a town turret from its NPC gunner, who stands by), then the lowest slot. A town turret's state is keyed by its building for either gunner. `CharacterCold.Gunning` names it (derived); the aggro system starts no fight with a
turret guard, and a gunner's self-defence takes no shooter (`AiSystem.SelfDefencePick`, the engine answer alike). Turret state (angles, aim, loaded harpoons, reload, target) is hashed once a turret was manned; only the loaded harpoons are saved
(`current shots`, as the exe; [save](formats/save.md#faction-trust-war-flags-bed-rent-and-turrets)), read when the turret is first manned after loading. Engine choices: town turrets have efficiency 1 and no research multiplier for any gunner, and are always powered (no NPC power grid); a player turret's efficiency is its machine's power grant
(0 unpowered) and has no mount bonus; the reload belongs to the gunner (a new gunner restarts it); the candidates are the gunner's sense entries within 1.5 × range ([combat.md](game/combat.md#turrets) target choice); "fights the
gunner" is the × 1.5 (`FUN_1405ca6f0`); a down target is "slot 0x368"; the turret's facing is its yaw; no Shoot first pass (no such option); the muzzle is the last turning
part's; the turret's own collision is not left out of the line or the flight; the shot sound is a pooled object at the muzzle. The snapshot carries the part angles
(`MannedTurret.Angles`) and the renderer turns the meshes by them ([render-objects](render-objects.md#turrets)). Meitou fix (Fixes page `Turret gunners turn`, on by
default): the turret step sets the gunner's yaw along the barrel every tick; off, it faces the turret as `Task_UseTurret` does (player: the building's place; NPC: its yaw).

### Animals

`ANIMAL_CHARACTER`, animal body/stats/size/fists and creature techniques come from typed data;
animals use faction hostility and carrying/damage rules where eligible. They age and grow, pack beasts spawn with their
bag on, DA 48 sells them, and the context menu's Follow keeps any player character beside another
([animals](game/animals.md#ageing)). Player animals feed themselves: food on the ground (259, a [captive goal](#captives): finder `FeedSystem.GroundFood`, act-out row 3's pick-up), food from their outpost's stores
(243, also for people; both the chooser's goals by AI slot 25, [rules](game/character-stats.md#eating)) and their race goals: limbs (277), limb play and chase
(278, 279) and eating downed non-allies (233) as [captive jobs](#captives) (the chooser's goals on its rungs, as an NPC animal's, by the original's desires x the entry's weight), ended by an order. Corpses (230) are dropped from the player's animals by the original;
crops (232) find nothing for them (only the player's farms are machines, and the eater must not get along with the town). Unarmed humans use
martial-arts category 5. [animals.md](game/animals.md), [characters.md](characters.md).

### Hostility and relations

`AggroSystem`, `RetaliationSystem`, `FleeSystem`: previous-position sight/hearing, faction
relations, shared targets, player self-defence as a [decision step](#decision-step) goal ([order toggles](#order-toggles)), chase give-up and return to routine. The look keeps every
living character's senses (`SenseBlock`, read through `CharacterFacts.Senses`; [perception](game/perception.md#senses)): entries, the `numEnemies` / neutral / ally counts, the threats
list and the threat sums. The fights read them: target choice (`CombatSystem.ChooseTarget`), Self preservation's threat level and the immediate threat (`CombatSystem.ThreatLevel`,
`ImmediateThreat`), the urgent turret job (step 3), the chase give-up, playing dead, the arrival lines and IS_OUTNUMBERED. Then, for a player character that may attack on sight (Hold's 16, the 16 job), the
look picks the best `Combat.TargetScore` among the entries it saw or heard (the original's attack-on-sight finder), not the nearest, and offers it to it and to its free mates whose own look takes
it (`AggroSystem.Takes`). An NPC with a mind that senses a new enemy (one its senses keep: a full block drops some at every look) only asks itself, and its squad mates within twice their own R of it
(an engine replan trigger), to think at the next tick: the combat goals decide in the chooser ([AI](#ai)). An NPC without a mind starts no fight on sight. Without the Aggro part
the look keeps the senses only.
Being taken as a target alerts the same tick ([being targeted](game/combat.md#fight-lifecycle-and-orders)): the attacker is a threat of its target at once (`AggroSystem.Force`) and an NPC with a
mind thinks at the next tick, where its 32 Self preservation fights back (row 13) or runs ([AI](#ai)); one without a mind does not answer. Others join
only by their own goals: an NPC by 143, 15 or 288 in the chooser, whose squad mates (and the attacker's) the alert asks to think
(`RetaliationSystem.AskProtectors`); a player character by its goal 15 ([decision step](#decision-step)); followers and bodyguards by their rows. So gate guards fight the Skimmers
(relation 0 to every faction, `ATTACK_ENEMIES_AND_NEUTRALS`) that attack townsfolk.
Orders defer to the next tick. Relations are live state and deed/witness effects have distinct
paths; preserve current ordering.
Relation events (`FactionDeeds`, built with the aggro part; [factions 3.5](game/factions-squads-towns.md#35-what-fires-relation-changes-observed-decompile)):
every landed melee blow and bolt, the cagings of the player, the police and kidnappers, and first aid on an unconscious or crawling member, for
any two factions, weighted by the victim's `faction importance` and the town it stands in (`PopulationData.TownAt`, its squad's
`Town`). The striker's rating is its goal's intended aggression (`TaskAggression.OfGoal`: the started order's row for an order-owned task such as 240 arrest, the mind's goal for a goal duty such as 204 or a fight its AI started, else the fight's row, a defence 0). Engine choices: a death is credited only at the killing blow (a later
bleed-out has no killer); first-aid gratitude on every bandaging update. The attack order and looting change no relation. A
witness that regards the culprit as friendly (slot 126, squad tags included) and cares about the victim takes 20 off once: its squad drops TEMP_ALLY on the culprit and tags it TEMP_ENEMY, so it no longer regards it as friendly (`CrimeSystem.Betrayed`; **Verified**, the witness function `FUN_140854d10`'s ally branch, tags 3 and 4 before the relation call). When the
culprit is of the faction the witness's squad is under contract to, the loss is left out: a hired squad's or a base defence's member says event 31
at the culprit and the contract ends on the squad's next update (package slot +0x40, `FUN_140289620`, **Verified**; `Blackboard.EmployerTurned`).
Testing the faction relation alone, every witness took 20 off every sweep and a town's allies went to war with it within seconds (#948). Wars:
`PlayerRelations.DeclareWar` / `EndWar` (one direction, the speaker's table; the war flag is not saved). Campaigns and diplomats in the aggro
(`AggroSystem.Regards`, `FinderDrops`, `LeaveAlone`; [ai-tasks](game/ai-tasks.md#combat-goals)): an enemy Diplomat is tagged NEUTRAL by a player-side looker, and by
others inside its faction's `biomes`; 16 skips members of a campaign in phase 0 and of a unique platoon; every scored target choice (the fight's, the finders', the
assault's) leaves alone, for an NPC chooser, a non-hostile Diplomat or phase-0 member its squad holds no TEMP_ENEMY on, and for a player-faction chooser an unaware,
conscious one of another faction not after one of its friends; a turret scores a Diplomat that intends no aggression 0. Original threshold/sense/retreat facts:
[perception.md](game/perception.md), [AI](game/ai.md), [factions](game/factions-squads-towns.md).

## Carrying, rescue and looting

`CarrySystem`: serial links, pickup/put-down, dropping on KO/death/attack, rescue jobs and inventory
looting. Carried bodies follow the carrier and affect load. A lift or loot walks to a floor point within 20 of the body's height (`MovementSystem.FloorApproach`: the floor under it, else
the nearest floor point within 12 round it, asked at the body's height and then lower) and reaches it within 14 on that floor; a walk to a loose item (a pick-up, the walk-only order on another faction's item, a builder's fetch) goes to the floor it lies on or over, the highest floor point at most 10 above and 30 below it (`MovementSystem.ItemApproach`: a top-shelf item 22.7 over its floor and 20.3 under the next level is reached from its own floor, #2802); a body or item on a counter, table or shelf, over the hole its furniture
cuts in the floor, is reached from the floor beside it, not from the storey above, and one by a wall from its own room, not from nearer ground outside (`MovementSystem.RoomRound`: one lying on furniture counts to a room within 2 of it, so also one on an outdoor table that close to a wall; engine choices, #4272). The player's Pick Up also lifts an awake own character that carries no one (`CarrySystem.CanBeLifted(World, …)`);
a Pick Up (Ctrl + right click) on a prisoner in a locked cage lifts no one and posts "The cage is locked." (engine choice; the original's menu offers no pick-up then);
lifted by a friendly carrier it leaves its fight and task and rides (`CharacterCold.CarriedAwake`) until put down. **Pick-up offers** (**Engine**, multiplayer): picking up another human faction's living character (standing or downed) requires an accepted pick-up offer (`CarrySystem.NeedsConsent`), except that downed characters may be picked up directly by permanent allies, coalition mates (`IsTacticalAlly`), hostile/at-war factions, or inside the PvP zone (automatic rescue AI never picks up another human faction's characters). Right-clicking another human faction's eligible non-hostile character that neither carries nor is carried offers "Offer to Pick Up" (`OfferPickUpCommand`, wire key 248; "Cancel Pick Up Offer" while open; Ctrl + right click on a downed neutral clan member also sends an offer), opening a `CarryOffer` (`PlayerRoster.CarryOffers`, runtime only, 120 game s, max 8 per target faction, published in `SeatView.CarryOffers`). An unlocked cage also allows offers. Relocking it cancels pending offers. Cage owners and tactical allies lift prisoners directly. The target's faction sees a HUD offer banner (Meitou `HudBanners`, Faithful `CarryOfferBanner`) with Accept (`AcceptPickUpOfferCommand`, 249) and Decline (`DeclinePickUpOfferCommand`, 250). Accepting orders the offering carrier to pick up the target without snatching and sets `CharacterCold.CarriedByConsent` (`CharacterSnapshot.CarriedByConsent`, protocol 61): put-down does not knock the character out, and the carried player sees a stacked HUD "Being carried" banner (and right-click option) with Get dropped (`ReleaseCarriedCommand`) to release itself at any time. A body carried awake (lifted so, or come round on the
shoulder) neither fights nor treats anyone, itself included (engine choices; `FirstAidSystem.FindPatient` / `FindSplint` skip a carried medic); a body lifted down that comes
round rides on until the player puts it down, or an NPC carrier's goals do (169 Putting down, or one that needs empty hands). Loot can raise witnessed theft and
stolen ownership marks. [carry-loot.md](game/carry-loot.md). Loot window (engine choice):
`OpenLootOrder` walks the looter over (one ordered mid-fight leaves the fight, as with `LootOrder`; one already in reach opens at once, paused too), then `PlayerState.OpenLoot` publishes the body's whole inventory
(`WorldSnapshot.OpenLoot`, the body's `ItemGrid`: grids, bag and worn gear); items are held across with the mouse ([held item](#items-and-eating)),
or right-clicked over (`TakeLootItem` / `PutLootItem`, `InventoryCommands.MoveInto`; taking counts as a loot for theft, locked-on items stay, moved gear re-dresses both); it closes as a container does, or when the
body comes round (another faction's); a carried body stays open (lootable, as the original's down test: carried counts) while the looter is in reach. The same window opens on the player's own standing character (Trade, `CarrySystem.CanBeOpened`); both characters' bags open with it, the windows in one
row (**Observed**, owner's screenshots of the original, 2026-10-24; Meitou: limbs, own bag, own character, theirs, their bag, centred, and a bag the window opened closes with it unless OPEN BAG was pressed); a death item taken butchers only a down body. An animal's inventory and loot windows use `Kenshi_InventoryAnimalWindow` (backpack slot,
main grid, grid size from its `inventory w` / `inventory h`; **Observed** in the original); its data panel follows the faction rule
([ui-screens](game/ui-screens.md)): weight and burden only for another faction's animal, the Disguise and slave rows too for the player's own (**Observed**, a Garru,
a Pack Beast, an Iron Spider and a Bonedog of the player's squad). A live animal's window (the player's own, or another faction's
not down; Trade on an own animal too) ends above the grid ([animals](game/animals.md#death-items)). It also runs the stealth knock-out
(`StealthKo` task, reusing `CarryTarget`/`LiftTime`): [combat](game/combat.md#stealth-knock-out).
- **Rescue goals** (148 Find and rescue if there's beds, 142 Find and rescue leader; facts: [carry-loot 3.2](game/carry-loot.md#32-goals-and-their-target-finders)):
  [engine goals](#engine-goals) of the chooser for anyone whose lists weigh them (`RescueGoals`, `AiSystem.WeighsGoal`; both on the ladder's
  rungs, `Ladder.OnRungs`, so a player-faction mind's own lists weigh them too). Both are `Task_Blank` rows with effect 48, so the plan is
  `[1, 68, goal]` (68 Lifting is 48's only provider). On the `AutoEveryTicks` beat a serial look keeps each one's finder pick for the think (hashed):
  148's the body the rescue finder (`CarrySystem.FindRescue`) finds while it is not on Hold, carries nothing, goal 106 would lay that body in a bed
  (`BedSystem.WouldPutIn`: no grudge tag, no bounty owed to a police-like rescuer, regarded as friendly) and the carrier's bed search finds a bed
  (`BedSystem.FindForCarrier`: it leaves out beds other carriers are on their way to, refuses beds rented by another faction, and refuses
  human-owned beds unless the sleeper belongs to that human faction - for town-bound/hired NPCs as well as townless squads, which also keep
  their `BedSearchRange` own/ally limit; engine choice); 142's the squad leader `CarrySystem.LeaderToRescue` finds down. Engine choices: the
  picks wait for the beat (up to 15 ticks), the finder runs only while anyone is down, and one not able to lift at all (`CarrySystem.CouldLift`: no
  usable left arm, or the row not in its repertoire) has no pick, while a fight, a crouch or lying down do not change the pick: a resident asleep
  in its bed wants 148 too, as the original's desire tests only Hold and carrying, and once 148 outscores its sleep goal (239 scores 1.25 against
  148's 1.0 while it commits, at most 0.05 after) it gets up. Desire: 148's 1.0 off Hold and carrying nothing, 142's 1.0, row 68's 1.0 while
  carrying nothing; row 68's states 1, 46, 7 and 48 are the body's. The chooser's start lifts the plan's body (`BeginPickUp`, the goal's row,
  `TaskSource.Goal`) unless another lift goes for it; the goal is done when the lift ends (the body on the shoulder, or given up) or the body dies
  (the walk stops), and a walk no path reaches (`CarrySystem.LiftWalkFails`) is a lost walk: 20 s ignore and a replan (**Verified**, the plan step
  `FUN_14050d970`); the rescue finders (`FUN_1408cd2d0`, `FUN_140598540`) read no ignore map, so the same body is taken again. The carrier's goals
  then take the body on ([town duties](#town-duties)): with 106 listed it lays it in a bed, else it stays on the shoulder.
- **NPC looting** (`LootGoals`, the finder `CarrySystem.LootTarget`, facts: [carry-loot 3.3](game/carry-loot.md#33-npc-looting)): goal 177 is an [engine goal](#engine-goals) of the
  chooser (desire 1 at posture 0, times its finder's factor; plan `[1, 3, 177]`, row 3 the loot). Every `AutoEveryTicks` on its slot's turn (slot mod the period, so the looks spread over the ticks, as the original's AI updates run 8 characters a frame in turn, [game loop](game/game-loop.md#the-character-update-budget)), an NPC with a mind of its own that weighs 177 (`AiSystem.WeighsGoal`) keeps its finder's pick for the think
  (engine: the original's finder runs at each score); the pick is the nearest dead body (not of its faction), else downed living one of a non-allied faction, within 100 and reachable (no shut gate route between, no building without an open door around it unless the looter is in it, `CarrySystem.Reachable`): the player's only with
  `PlayerState.BanditsLoot` (CAMERA `bl`, default on), only whom `shouldIScrewThisGuyOver` allows (classes, love/hate tags), not one its squad tagged short-term 6
  (`MemoryTag.Looted`). At the body (`Loot` task, `LiftTime` from arrival, `medic` clip) it takes after 8 s (animal 20): weapons when it has none equipped, food (functions 3, 15, the
  backpack's 3), and for a non-player-side or dead body, unless it is a Bandit or malnourished (floor < 2.8), every item and armour; a weaponless non-bandit grabs one weapon of a
  living player-side body at 0.8 s instead. Then the tag, and back to its task. On arrival it says event 33 or 32 and may get a pending Looting (`CrimeSystem.NpcLooting`,
  [looting crime](game/carry-loot.md#33-npc-looting)), which its witnesses answer as any NPC culprit's ([crimes](#crimes-and-bounties)). A police-like looter (`CrimeSystem.IsPoliceLike`) confiscates instead: past 0.8 s one unit of each stolen item of the body's inventory (`CarrySystem.Confiscate`), tagging it only when there was none. Engine choices: nearest per pass, the tag never expires.
  The chosen goal's start loots the plan's body (row 177's loot task, a goal's task); a body another member's act-out works is refused, and the goal is done when the loot
  ends (`DutyGoals.Done`); a loot whose body no path reaches (`CarrySystem.LootWalkFails`), or a pick-up whose walk ended short of its item, is a lost walk
  ([engine goals](#engine-goals)). At either end the member's finders look again at once, so the think after it never takes the body just tagged,
  and a start on a body its squad tagged (a squad mate's pick from before the tag) is refused, as the finder skips it at the score.
- **Unarmed NPCs** (`LootGoals`, the finder `CarrySystem.FindWeapon`, goal 42 "Don't be unarmed" with step 8 FIND_WEAPON, `AI::findWeapon`): an [engine goal](#engine-goals) too,
  desire 2.0, plan `[1, 3, 8, 42]` while the planner's state 4 (a weapon) fails, the finder on row 8; with a weapon the scorer drops it. On the same look an NPC without a
  weapon that weighs 42 keeps row 8's pick: the nearest free ground weapon within 100 (in a town only an unowned or enemy-owned one), else a dead body with a weapon,
  else a downed living non-ally with one (player side only with `BanditsLoot`, not one its squad loves). The start picks the ground weapon up (row 3, `PickUps`) or
  loots the body as above (row 42's loot task); the goal is done when the pick-up or loot ends. Engine choices: the body loot takes more than the weapon; the nearest
  body, not the sensed-list order; accessibility left to the walk. Engine: the look's sweep (`LootGoals.Look`) changes nothing between its characters, so both finders test
  candidates collected once a pass, in the order a full scan reads them (the lootable characters by slot, `CarrySystem.LootableBodies`; the free ground weapons in the
  registry's order, `CarrySystem.FreeGroundWeapons`); row 8's finder at the look after an act-out's end and for the 8 FIND_WEAPON order reads every slot and ground item as they are.
  A server's look is a [look round](#server-scaling) ("Look rounds").

## Ragdolls

`Ragdolls/RagdollSystem` (game behaviour: [ragdolls](game/ragdolls.md)) runs after animation
when the host passes `CharacterRigs` (the game does; tests and goldens do not). Engine choices:
- **Files**: a race's ragdoll `.phs` is read once per path (one a race and sex) and shared by every look; read per look, each character streamed in
  read it in the tick that first asked (`AnimationSystem` asks `HasRagdoll` of every character), most of the long ticks' file time (**Observed**, CPU trace
  of the play benchmark's flights, ~1,400 characters: 141 ticks over 25 ms before, 99 after).
- **Physics**: BepuPhysics2, one deterministic scene (2 solver
  iterations, 4 substeps per tick, fallback batch threshold 1024: Bepu 2.4.0's fallback batch throws
  when its last contact on a dynamic body is removed with one on a kinematic body, which big battles hit at the default 64). Bodies and joints come from the race's ragdoll `.phs`
  (`RagdollDefinition`, scaled by the animal size); revolute → hinge + twist limit, spherical →
  ball socket + swing + twist limits, fixed → weld. Joined pairs do not collide.
- **Limb reach**: a crippled limb of a standing character dangles only within `LimbReach` of the camera; a `--server` has none and measures from the
  characters of the human factions ([server scaling](#server-scaling)).
- **Parts**: `Whole` when incapacitated, `CarryMode` when carried, a human's downed limbs by their
  LOCATIONAL_DAMAGE `collapse part` (not robotic ones). Bodies outside the mask are kinematic, driven
  by velocity to the animated pose. Animation holds its layers while the whole body is a ragdoll.
- **Carried bodies**: `CarryMode` simulates the forearms and the head only, as the original does ([ragdolls](game/ragdolls.md#bodies-kinematic-or-simulated)); everything else follows the `carry me` clip. Ragdoll bodies turn at most 7 rad/s and the head's neck joint is sprung ([ragdolls](game/ragdolls.md#limits-of-motion-and-joint-springs)).
- **Published pose**: `CharacterSnapshot.Ragdoll` (model-space `BonePose` overrides, weight for the
  get-up blend); the renderer poses with it. While `Whole`, the character's position follows the root.
- **Scene**: 32-unit tiles round each moving ragdoll, terrain sampled every 4 units (the heightmap's samples are 18 apart; the Bepu mesh build is nearly all of a tile's
  cost, 0.45 ms at 2-unit cells, **Observed**), plus building
  collision from `Meitou.Simulation.Navigation.RagdollGeometry` (per zone on a worker, doors and passable parts
  skipped; the 24 most recently asked gathers besides the requested and loaded zones', which are kept (#1860); the eviction looks only after a zone was added, the
  loaded zones changed or a gathering zone could not go yet: run on every ask, its count under all the dictionary's locks cost the sight checks 1.2-4 ms
  a tick, **Observed** 2026-11-19, play benchmark, interleaved pairs: AggroSystem 1.25-1.52 -> 0.51-0.59 ms a tick at 1x, 1.8-3.8 -> 0.65-0.77 after travel) and the map features' collision (rocks, cliff blocks, Rebirth's statue: each triangle in the zone its
  centre lies in, as features reach past a building's 600; outdoor bodies hit group 14, the features' group (**Verified**,
  [pathfinding](game/pathfinding.md#own-builder) "Map features"). **Observed** (`meitou-tools navmesh --ragdoll`): map
  features add 8,475 triangles to 21.19's 9,617 (Rebirth), 2,702 to 20.32's 12,926, 4,355 to 23.22's 19,844, 792 to 34.46, 304 to 18.39;
  a zone gathers in 70..200 ms. A gather (one zone, one kind: buildings, roofs, features, foliage, posts) files each triangle under every 32-unit
  cell its plan bounds cover, in gathering order. `ZoneCells` stores the triangles once and indexes them per cell. Queries clip to occupied
  bounds and skip empty cells via a bitmap when it fits in 512 KiB per gather. Each visiting thread packs matching runs into nine coordinate
  columns, reusing runs of up to 512 triangles in a 3,840-triangle ring keyed by gather and run. Larger runs use scratch space. The ring
  stores no zone references or hit results. The tick thread, simulation workers and a replica's ragdolls read the cells without a lock.
  Gathers run on thread-pool tasks (on the asking thread when `Synchronous`), one at a time. The asking thread evicts at the end of a query.
  A gather again or an eviction drops the zone's cells whole; a reader that already holds them reads them to the end.
  A tile has ground only until its zones are gathered. Foliage collision is left out, as the original's ragdoll
  bodies collide with neither foliage group; a mod's own bodies take it with `StaticTiles.IncludeFoliage` (`IRagdollEnvironment.Foliage`,
  `ZoneGeometryGatherer.FoliageTriangles` and `CutterPosts`, each gathered per zone apart the first time it is asked for): the collision of foliage with a `collision`
  file (rocks, some trunks, walkable foliage; also what bolts test), each triangle in the zone of its centre, and for foliage with only a `navmesh cutter` (most
  trees, some stones) an upright eight-sided post from the cutter's carver's foot up to the object's top (its mesh's bounds box placed as
  the object is, at least 1 unit over its position; the carver's height when the mesh's bounds cannot be read) and 0.3 of its width across
  (engine choice: the cutter's square spans the crown's low branches, the trunk is far thinner; a stone stops a body only as high as it
  stands). **Observed** (the Hub's zone 20.32, each post's caps read back from the foliage gather): 391 posts, 3 to 354 units over their
  objects, median 65. Tiles unused for a minute (1,800 ticks) go, so a camera flight
  back to a zone finds them. **Budgets** (engine choice; `RagdollSystem.TileBudget`, `StartBudget`, `RagdollPhysics.BuildingUnits`): a tick spends at most 8 tile units (a
  ground mesh 1, a tile's building mesh 4: a town tile's is 2 ms against the ground's 0.12, and a zone's pending tiles all got theirs in the tick its buildings
  were gathered; a tile asking for buildings not yet gathered costs nothing) and starts at most 4 whole bodies falling (a knockdown, a put-down, a stored
  squad's downed member coming back); one whose tiles the budget did not reach, or whose tiles still lack their buildings (`StaticTiles.Covered`), starts on a later tick, the character animating meanwhile; a save's frozen
  ragdoll is not counted, and a get-up, a limb's dangle or a lift never waits. **Observed** (headless flight probe, the
  flights of a save with about 1000 characters): a zone's downed characters re-ragdoll when it loads, asked for 80-100 tiles and 20 builds in one tick (45-60 ms; after the budgets
  the setup loop is at most 3.4 ms a tick), and 20 whole bodies then fall for up to 7 s (the step 0.4 -> 1.3 ms a tick); a build is 0.7 ms (bodies, joints, the
  ground probe, which reads heightmap blocks on demand: 5 ms for the first in a new area).
  **Observed** in `RagdollSystem.Step` and `RagdollDispatcher`. The caller steps alone below 256 awake bodies. From 256, the world's dedicated
  workers share the step. Each solver index owns a memory pool until after scene disposal because Bepu can retain its buffers across steps.
  The passes around the solver share an ordered list that skips stationary frozen ragdolls already checked for finite poses and velocities.
  The terrain is the full-resolution heightmap (blocks of 64 samples read on demand), not the simulation's `GroundHeights`:
  outside the area loaded at the start that is a coarse grid (a sample per 144 units) off the real ground by 2.4 units
  at the median and 15 at the 90th percentile over the land, so bodies met a ground the character was not standing on.
  A [terrain patch](game/terrain-patches.md) change drops the blocks and bumps the ground generation; tiles of an older one are built again.
- **Falling through**: the ground is a one-sided mesh. A new whole-body ragdoll with a body centre under the terrain (a
  foot on a slope; 4% of starts) is lifted as one to 0.25 above it (up to 8 units); speed is capped at 200 units/s and
  spin at 30 rad/s and the contact margin is 8 units (Bepu, 30 Hz ticks: a thin limb moving more than its radius per tick
  tunnels); a dynamic body that crosses from above the terrain to more than 1 unit under it is put back on it.
- **Server root proxy** (**Engine**; `Ragdolls/RootProxies`, `ServerScaling.RootProxy` on by default, `--ragdoll-proxy off` for the articulated bodies on a
  server): on a `--server` a whole-body ragdoll is one point, the root body, and Bepu builds nothing for it, so `CharacterSnapshot.Ragdoll` is always null there
  (a replica runs the articulated ragdoll, [replication](replication.md#ragdolls-on-a-replica)). The proxy starts at the animated pose's root with the blow's
  velocity (`RagdollSystem.BlowOf`, a moving box's strike, a saved ragdoll's root, a `Launch`; the get-up is `RagdollSystem.StandUp`, the same as the articulated
  body's) and each tick has: gravity; walls (`SolidHits.BuildingHit`, 0.2 of the flat speed rebounds); the floor under it (terrain, a building's floor by a ray, a
  carrier's deck by `MovingObstacles.DeckUnder`) at the rest height of the root over it, climbing at most 4 units a step (a tick longer than the physics' 0.04 s, as under Slowshift, is made of several steps; indoors never the
  terrain, the articulated bodies' [collision group](game/ragdolls.md#collision-groups): a root with no floor within the ray's 24 units falls on;
  the ray starts no lower than the step did, so a fast fall does not pass a floor. Terrain in the hollow
  between a building's foundation and its lowest floor (the Bughouse, the Outpost s-V), where nobody stands, holds no root either.
  A root that falls out of the room under the terrain is put on it and frozen at once, an engine choice: the original does so only
  [more than 200 below](game/ragdolls.md#sleep-and-limits), but outdoors the terrain is a point's floor however far under it the point is, and one
  put on it and left to move would be back in the room and fall again); a touchdown keeping 0.45 of the flat speed
  and a bounce of 0.15 of a fall faster than 20 units/s; the ground's `SlideDrag`; a slide down a slope steeper than 2 (rise over run: the articulated bodies'
  contact friction holds them on any ground below about 60 degrees); in water buoyancy and drag for a swimmer (`Afloat`). It freezes once landed and still at 2.15 s
  of age (at the latest `FreezeEarliest` + 5 s), a body on a deck by `SettlesOnDeck`, and an unloaded zone freezes and thaws it as the articulated ones. A frozen proxy rides
  its carrier (`Ride`) and is woken by a jolt or a tilt of it (`Shaken`, `Wake`) or a `Launch`. Client-only on a server: the limbs' dangle, a carried body's forearm and head
  swing, the bones and joints, and the collision between ragdolls (a proxy meets only the ground, buildings and decks). A server's save holds no ragdoll pose
  (`RagdollSystem.SaveState` has no body for a proxy), so a downed character loaded on a server falls again from where it lies; a loaded save's ragdoll pose still
  starts a proxy at its root when the server loads one.
  **Observed** (a probe over a mid-game save's terrain: 56 dust bandits knocked down on a 14-unit grid, blows of 0, 12.5, 25, 50 and 100 units/s in turning directions;
  the articulated body against the proxy from the same starts): the freeze at 61-65 ticks (2.0-2.2 s) for both (the articulated mean 64, with a tail to 113 ticks for
  bodies that rolled; the proxy always 65); the root's height over the ground 2.28 (articulated) against 1.89 (proxy, the rest height); the flat displacement
  74.5 against 76.5 at 100 units/s, 30.3 against 31.5 at 50, 14.8 against 14.1 at 25, 11.3 against 6.6 at 12.5 and 7.8 against 0.1 from rest (the articulated body slumps up to
  8 units from where it stood) and sideways of the blow 4.5 against 0.1: all within the 10-unit tether slack of a replica. A crowd of 60 knocked down at once (Release, one thread,
  shared machine): `rag step` 2.87 -> 0.14 ms a tick over the active ticks, the ragdoll system's parts 3.6 -> 0.65 ms, the ticks with a ragdoll moving 141 -> 65, the worst tick
  112 -> 63 ms (the bodies' setup). With `Server` unset nothing of the proxy runs: the probe's state hashes (3 rounds of 7 knockdowns, and the 114 of the larger single-player run) are bit-identical to a build without it.
- **Hash**: mask, frozen, age, blend and body poses in system order.

- **Save** (Meitou key, [ragdolls](game/ragdolls.md#saves)): a whole-body ragdoll's body poses, frozen flag and age (`Saving/RagdollSave`); the loaded
  character's first ragdoll starts from them when its root lies within 20 of where it stands, else (and for carried or limb ragdolls) from the animation; a frozen pose resting
  on nothing falls again ([ragdolls](game/ragdolls.md#saves)).

Gaps: ragdolls collide with each other but not with characters that have none (as the original: a character's click hull is group 0, which
ragdoll group 3/4 skips, [ragdolls](game/ragdolls.md#collision-groups)); the building gather's
timing can change a live game's hash (goldens have no environment).

## Crimes and bounties

`CrimeSystem`: pending deeds, witnesses, booking, police eligibility, faction ledgers and expiry.
Carry/combat report deeds; serial sweep observes current positions. Bounty expiry uses
`0.04 hours/cat`, permanent at >=10000. Original categories, witness rules, imprisonment and
remaining uncertainties: [economy.md](game/economy.md). Expiry is paused while imprisoned. The police's response:
[Arrest and jail](#arrest-and-jail).
Witness sight: the original's sight test with places and light ([perception](game/perception.md#sight), `SightMap`); a
sneaking culprit is seen only once the witness's spot meter is full ([perception](game/perception.md#spotting-a-sneaker);
the aggro scan's meters, kept for every awake character, NPC or player, not saved). Player characters witness crimes through the same rules ([economy 11.6](game/economy.md#116-booking-factions-and-police-hits-observed)): a non-friendly culprit wronging the player's faction goes on the witness's threats list (`CrimeSystem.CriminalThreat`), and Crop Theft tags the eater TEMP_ENEMY (and stops before the tail while the player witness is Passive).
NPC culprits: an NPC's non-defensive attack order, and each of its landed blows, sets a pending Assault (not an
animal's; the victim may be a player character), a landed blow between it and a police-like NPC sets the police-hit Assault on it as on a player character
(`CrimeSystem.Hit`), and an NPC looter its Looting ([NPC looting](#carrying-rescue-and-looting)); both are booked like a player's (**Verified**, the witness function `FUN_140854d10` ends in the booking call with no player test; a Bandit, Diplomat or LawEnforcement class is never booked).
Every witness that sees the culprit reacts, not only the first after the booking (the witness function runs per looker, `FUN_1408580d0`): with a
stop there, a police 1480 off in sight range booked a slave hunter's assault at Sho-Battai's gate and the gate guards 40 away never reacted
(**Observed**, headless, a player save).
The setter itself refuses no NPC code (**Verified**, `FUN_140852c80`): any other crime a caller sets on an NPC (the cuffing task's Enslaving) is pending too and witnessed the same.
A player character seen carrying a slave (state 1 or 2) is set a pending code 7 by a witness of the slave's owner faction, or a Kidnapping by an `anti slavery` one that regards the slave as friendly
(`CrimeSystem.MindCarried`, [carry-loot](game/carry-loot.md#the-kidnap-victim-flag)): the 3 s crime of lifting a slave out of its cage lapses unseen and is set again at 20 in the owners' sight.
An Assault on a Diplomat standing in its faction's `biomes` is set as code 9, Terrorism ([economy 11.6](game/economy.md#116-booking-factions-and-police-hits-observed), `CrimeSystem.DiplomatVictim`). A police-like witness not fighting re-fires the witness event (41 for an Assault or code 9, 42 for a Looting) at it every
sweep, since the guards' lines (e.g. "Shek guard witness crime": DA 29, 33, 6) need it within 260 and not running; not a Trespassing
(an NPC gets one from a DA 33 in a private home), whose event-17 line only restarts a chase forever (#519). So a town's
guards turn on hungry bandits (Starving Bandits, -10 to all: not hostile, so no aggro target) attacking someone there.
Trespassing (`CrimeSystem.Trespasses`, [economy 11.2](game/economy.md#112-how-a-bounty-is-gained)): the sight pass sets it (`SightCrimes`, with
event 17 and the MY_INTRUDER tag); without one, a player character inside (`SightMap.BuildingOf`, not on the roof) a town building that a squad
lives in is a suspect each sweep and a witness that sees it and does not regard it as an enemy runs the same test (engine fallback). The test:
resident (`LockSystem.IsHouseLocked`, the flag a resident's lock-up of its own home sets, not another's lock-up there; the original also sets it
when a resident closes a lockable door) when locked up
and the building is not open (a shop by its record's designation, or `FixtureRegistry.IsPublic`: the player's toggle, else the building's setup `public day`, else its saved/level `is public day`; open
7:00-22:59); police-like in another's
building when the residents' faction and leader do not regard the culprit as an ally and the residents have locked up, or the building is not
public and the culprit has a slave state. The witness rules above then fire event 17 and a police-like witness books 100. DA 33 CRIME_ALARM (`CrimeSystem.Alarm`): the speaker attacks the target, the target's crime timer is 30 and it is recently
wanted; in the town the speaker stands in (`CrimeSystem.StandingTown`, its status town, a player's outpost too, not its squad's home town),
when its faction is not hostile to the town's, it sets Trespassing on a target with nothing pending inside its private home and raises that
town's alarm for the target's pending crime, which the investigators standing in that town answer ([town alarms](game/economy.md#town-alarms)).
Stealing (`CrimeSystem.Steal`, [carry-loot](game/carry-loot.md#theft-and-witnesses)): taking from another faction's container (right click: Theft;
drag: Looting; give to a character: Theft) sets the pending crime, then the steal roll; caught, the item stays. Pickpocketing (`CrimeSystem.Pickpocket`):
Loot on another faction's sleeper or prisoner opens its inventory (`CarrySystem.CanBePickpocketed`). Every take out of another faction's
character sets the call site's code (`CrimeSystem.TakeCode`: right click, drag, give) and rolls with the owner watching (a playing-dead owner
too); the take-all (`LootOrder`) keeps the Looting of `CrimeSystem.Loot`. Floors are `SightMap.FloorOf` / `FloorAt`. Engine choices: every squad
living in the building watches (Meitou may house more than one), the window closes when the sleeper wakes. A stolen ground pick-up inside
a building is a pending Theft with thievery XP 20, no roll; against the building's faction with its resident leader as the victim, or with the Fixes option "Pick-up thefts from the owner" (on by default)
against the item's owner (`StolePickUp`, [economy](game/economy.md#fencing-stealing-and-smuggling)).
Every witness says its witness line once per pending crime, whoever the culprit (`PendingCrime.Told`; the original on every reacting run): an NPC
culprit draws every witness's line, not only the police's (a civilian's DA 33 alarm, a mercenary's chase; a Trespassing's event 17 once, a
police witness's first line even while it fights), and the victim's guards who see the crime after the first witness still say theirs, the
Hub bar's Ninja Guards "Thief!" with DA 6 (#1251, **Observed** with the probe on the report's save).

## Cages, beds and locks

`Locks/`: `World.Fixtures` (`FixtureRegistry`) holds every door, `has lock` container, cage (function 8, pole/peeler
`Restrains`) and bed of a town (a destroyed building: no doors or own lock, `TownBuilding.Destroyed`), registered once when the population first spawns the town (`RegisterSite`, or incrementally outside the loading screen via `RegisterSiteStep` at 5 buildings/tick while keeping `IsRegistered(site)` false until all buildings are registered and `Bind`/`EmptyPurchased` run; any synchronous `RegisterSite` call finishes remaining buildings at once), kept on
unload, hashed only once non-empty. A town in which a loaded save gives a human faction a house is registered as soon as that house's zone is
active (`PopulationSystem.RegisterHumanHouses`, engine choice, #3409): the town itself waits for its own zone and the navmesh of all its zones,
and until a rebuilt house has its site it is drawn as the level's ruin, with the furniture placed in it standing free. The towns whose houses
stand in no active zone follow, all behind the loading screen of a single player's game, else at 5 buildings a tick while no town comes in
(`StepHouseTown`), since only a registered house counts as its owner's (the Plots tab, their power, a server's property upkeep). A town squad with a home
that comes in ahead of its town (its own zone is active, the town's is not) registers the town first (`PopulationSystem.RegisterHomeTown`, engine choice, #3653): its shopkeeper otherwise
finds no door to open and clears the house flag of a shop that is still locked, which then stays shut for good. Facts: [locks](game/locks.md), [economy 11.5/11.7](game/economy.md#115-bail-and-sentence).
- **Player orders on locks and cages** (`LockSystem.Force.cs`, `LockSystem.Cages.cs`; [locks](game/locks.md#player-orders-on-locks)): `ForceLockOrder` (Use Tools / Use Strength / Smash), `SetFreeOrder`, `GetInCageOrder`, `PutInCageOrder.Cage`,
  `PickLockOrder.Cage`; cages are published as `WorldSnapshot.Cages` and a prisoner's `PrisonView` names its cage and owner. Per-character state `ForcingLock`, `BashOrdered`, `Freeing`, `EnteringCage` is hashed only while set.
- **Ids** (engine): a building's own lock = its instance id; door i `<inst>#i`; interior item `<inst>/<layout index>`
  (`TownBuildings` collects them as `TownFixture`s); bed k `<inst>@bed<k>`. Owner: the placement's `owner faction ID`, else
  the town's faction. Lock levels roll from `Rng.Hash(seed, StableHash(id), Lock, 0)`: load order never changes them.
- **Doors**: a building no save has starts from its level-data GAMESTATE_BUILDING (`TownBuilding.LevelState`: lock levels and door
  state; only a gate's doors with a `state` key count as restored). `AiSystem` applies the template's `initial door state` when it assigns a home (first squad, not to doors
  restored from a save or a gate's level state). `IDoorGate` (the game's `NavAdapter` -> `NavDoors`, reset on `ReplaceWorld`) closes a building for every path while
  all its doors are effectively locked and none broken (engine: one nav door state per building; closed-unlocked doors stay passable).
  Motion (`LockSystem.Doors.cs`, serial `SlowWorld`): `StepDoors` moves opening/closing leaves by `door move speed` per second and
  locks a closed one that `wants lock`; locking a home's doors closes them (animated, the lock holds at once). Engine stand-in for
  Task_OpenDoor: every 3 ticks a walker within 40 of a closed door's leaf whose current or next path leg crosses the leaf's plane within its half
  width + 6 (`IDoorGate.DoorSpotOf`: the door collision's box via `NavDoorGeometry`; headless: none, so no walk-through opening) opens it; at an
  effectively locked one a walker within 15 of the leaf whose current leg crosses it stops ("It's locked." for the player, once per door while it stays within 40 of where it said it) unless it has a way through (a patroller has none at a gate): its own door it unlocks, another's it bashes when it wants to (drawing a melee weapon first), and on its way in an NPC, or a player's character on an order, cuts or picks
  it ([locked doors on the way](game/locks.md#doors)). Both reaches run from
  the leaf's nearest point, not its centre (a gate's leaf is 70..80 wide). The box's normal is the thinnest horizontal direction of the door
  collision's footprint (`NavDoorGeometry.Fit`), not the nearer building axis: **Verified** (that footprint for every BUILDING with `doors`, plain
  game; each leaf is one box), 9 of 47 leaves are turned in their building (Saloon and Double House 45°, Outpost s-II/s-IV and Outpost Stairs 42°,
  Ancient Lab Ramp Gate, Outpost Heavy Gate and Outpost Prison Ramp 30°, Swamp Dome 10°). The box is placed by the building's whole placement
  rotation, tilt included (`Fixture.Rotation`; door picking uses it too), not its yaw alone: **Verified** (level data placements), the Ancient Lab
  Ramp Gates in zones 41.35 and 62.25 stand 10° and 8° off level with the leaf 231 up, 42 and 33 units off it by the yaw alone. Both reaches measure
  the walker's height from the
  leaf's foot (`DoorSpot.Foot`, the box's bottom; within 40): measured from its centre, tall gates (Stack's leaf centre is 45 up) were never opened and walked through shut.
  Engine stand-in for the original's door faces, closed until `doa` 0.6 ([locks](game/locks.md#doors) "Navigation"): every tick a door less than 0.6 open is solid
  (`HoldAtLeaves`), so a character that moved into or through its leaf from one side within its width is put back at its footprint radius and waits while the leaf opens;
  one already nearer (it came along the wall, or the door closed on it) gets no nearer, never through, and is put half its radius off the leaf (engine choice)
  (**Observed**, real-data probe 2026-10-21: a walker at a Stack gate waits about 3 s and passes at 0.62). A door a walker opened stays open, as the
  original closes no door behind a walker ([locks](game/locks.md#doors)).
  The player's finished buildings register their doors (`RegisterPlayerBuilding`, site -1, unregistered when no longer finished;
  keys written by `BuildingSave`), and a cage or `has lock` building its own lock ([player-built locks](game/locks.md#lock-object)); the site menu has Open/Close Doors (`ToggleDoorsOrder`) and Lock/Unlock Doors
  (`ToggleDoorLocksOrder`), the door panel's buttons for all doors at once. Any door: `DoorOrder` (a quick right click,
  [ui-input](game/ui-input.md)) gives every selected character its row (72 open, 73 close, 76 pick; the queue's lists decide when it runs, list A 52 / !52 ends
  72 / 73 once the door is so) and walks each to the leaf's near side (12 out, reach 20) to open or close it as its row says, or picks another
  faction's locked lock (`PickingLock` on the door; a door is worked from that spot). `WorldSnapshot.DoorPicks` lists every door's leaf for picking
  (rebuilt when buildings register or go); `WorldSnapshot.Doors` publishes the player's doors and every door that is not closed and unlocked; the object renderer slides door parts by `DoorLeaf.LocalOffset` ([render-objects](render-objects.md)).
- **Containers** (`OpenContainerOrder`, [locks](game/locks.md) "Containers"): the opener opens it only within 20 of its height (engine); the window's Take and Put move items for any opener, an NPC too (`ContainerAccess.ContainerFor`; `Task_Loot_Order`'s start queues the window with no faction test, **Verified** `FUN_140354dc0`).
- **Object walks** (`MovementSystem.GoToFloor`): move orders and the player's walks to a container, ground item, door, cage, forced lock or operated machine go onto the
  object's own floor (`FloorNear` its height within 20, the goal height set); without it a goal over a furniture hole resolved to the storey above.
- **Cages/beds**: `FindCage` (original weights, own x100, home x100, a police carrier x1e-5 for a cage inside a non-public building; another faction's cage only when `CanUse` ([locks](game/locks.md#beds)) passes; engine: skips a cage the carrier can't reach, `Reachable`: its building
  shut by another faction's doors, or a walk of that faction there failed in the last 24 game hours, `MarkUnreachable`;
  no path query runs in a tick), `Imprison` (state 2, `CharacterTable.Place` at the item's origin, cage
  locked, sentence; optional carrier; every caging is in `CagingsOf(tick)` and the `Caged` event, the bounty-claim hook),
  `LiftOut` (a `PickUpOrder` on the occupant of an unlocked cage, awake or down, engine; out of another faction's cage
  the lifter gets a pending code 7 and the freed one Escaping Prison + `Escaped`), `Release` (unlock, clear, erase the releaser's and jail's bounty entries for a booking releaser),
  `GetOut` (refused while locked; Escaping Prison unless served), `EnterBed`/`LeaveBed`.
- **Bashing gates** (`LockSystem.Gates`, `GatePlan`; rules in [locks](game/locks.md#cutting-and-breaking-285--185-cut-286--186-break), codes in
  [gate codes](game/pathfinding.md#gate-codes)): `LockSystem.Regions` holds the latest `GateRegionsCommand` (null: nothing is blocked). At each bash check an NPC
  attacker (as for doors) whose target's code differs from its own, behind a route that is not open (`RouteState`: the widest path over the gates, each gate's
  state from its door fixtures: broken/open 1, closed 2, locked 3, none registered (a town not spawned) 1; codes no gate joins count as 3, engine choices), plans row 4 with `GatePlan`: 90 from the
  codes, 122's finder the first gate on the route that is not open (nearest of the equally good), 123/290/81 at it (91: within 45 of the leaf, x2 standing; crowdLimit8: under
  8 bashers on it), restricted rows open (the attacker is an NPC). A plan that bashes sets `Bashing` to the gate's main door, and the door basher takes over,
  standing on the attacker's side of the leaf. Under `AssaultGoals` (goal 270 `AssaultFortificationsPreferGates`, `DutyGoals`), an NPC raider in a non-destroyed hostile player-owned status town plans `270 -> 272 -> 67 Running` onto the route gate (locked or closed unlocked) or town wall facing its region, leaving an unreachable ranged retaliation fight to do so while turret hits keep `Alarm`/`HitReplan` without forcing melee retaliation. Under `GatePlan` (row 4 pursuit), `BlockedForFight` treats locked routes (state 3), closed-unlocked gates when `AggressiveTowards > 1` (bandits, state 2), and turret gunners on walls behind closed fortifications after `WalkEnd.Failed` as needing a gate/wall bash. A locked gate of the attacker's own faction is unlocked, not bashed (`LockSystem.UnlocksOwn`: row 78 Unlocking door, list B 70 `isObjectMine`, then 122; the lock worked 3.3 s at the leaf, then the gate opens and stays open): **Observed** from the TaskData rows, so town guards get out after a target beyond their locked gate (#595); not for an animal target: the Tech Hunters' Ancient Lab gate in Mourn stays shut on the Great White Gorillo behind it (#645). Checked before the house doors. When no gate leads to the target, 270's wall fallback smashes the nearest wall of the attacker's region (`LockSystem.Smash`, [locks](game/locks.md#doors)). A raider whose walk ends short of bash reach loses the walk: its gate or wall goes into its ignore map, and 270 and the wall fallback pass over ignored targets (engine choice).
  An unarmed attacker plans it too, with its fists (`DoorPlan.BasherHolds`). An NPC person's melee chase waits on a blocked route (`PursuitSystem.BashesFirst`)
  instead of failing its path through the gate, a basher keeps its target (`CombatSystem.CanRepick`), between two bashes too, until an
  attack on it has its fight choose again (`CombatSystem.BasherReplans`), and a check that plans no bash gives the target up
  (`LockSystem.PlanFails`), so the fight picks another (#1686).
  Coverage: `GateRegionTests` (labelling), `DoorTests.A_bandit_outside_a_locked_gate_plans_to_bash_it_and_none_once_it_is_broken` (the plan).
- **Beds** (`Locks/BedSystem`, serial; facts in [locks](game/locks.md#beds)): bed fixtures are the town interiors' beds and, registered with the player's
  buildings (`<site>@bed0`, site -1), the beds the player built; each keeps its `BedData` (function, clip, construction materials, `max operators`) and
  its sleepers in entry order (`Fixture.Occupants`, up to `Fixture.Capacity`; shared beds, [locks](game/locks.md#beds)). `UseBedOrder` (258: a quick
  right click on a bed, or its held menu's "Sleep") sends every awake, non-carrying selected character (as the original; the first to arrive fill its
  places, the rest are refused); `PutInBedOrder` (99: "Put in Bed" on the bed's menu;
  a quick click while carrying, engine) sends carriers, the cheaper rent paid, the body let go
  and laid in. In reach (`use range` + 15, on the bed's floor within 20, or a walk ended within 60) it pays the rent (`Cost`/`Pay`, player only; the 24 h memo
  is engine state, not saved) and enters, its queued orders kept (as for a cage, [what clears the queue](game/ai-tasks.md#what-clears-the-queue)); the Sleep order (258) keeps running while it lies there, until replaced, also for a
  sleeper loaded lying in that bed (#684: else its follow job got it up); 3 short walks give the bed up (`MarkUnreachable`). In a bed the task is `CharacterTask.Sleep` (held still, the
  bed's clip, `Sleeping` on the HUD); any other task gets it up (`GetUp`; a knock-out or death in bed keeps it there). The player's bed search `FindBed`
  follows the original's weights over beds within `BedSearchRange` 3953 (engine, for the town). Job 106 (in the list with the rescue job; the decision step's, `BedSystem.PutInJob`): a carrier of
  a friendly, non-hostile body with no grudge tag against it, and no bounty owed to a police-like carrier, lays it in the searched bed. An NPC
  carrier's goal 106 is weighed with its other goals ([town duties](#town-duties)), with the same desire and search. Lifting a sleeper
  takes it out. The bed search tests no power, nor does the original's place test (**Observed**, [locks](game/locks.md#beds)). An unpowered bed
  refuses the sleeper or the carrier at the bed (`BedSystem.HasPower`); a bed that refuses an NPC carrier (power or rent) counts for its faction as
  one it cannot get to (`FixtureRegistry.MarkUnreachable`, 24 game hours), so the next search moves on (engine choice). The rescue job (148) and the
  one-shot Rescue start a lift only while the bed search finds the rescuer a bed (`CarrySystem.MayRescue`).
  Saves: `HeldSave` (a player-built bed also writes the original's `in what` = its building's handle; read back through `Bind`); a loaded sleeper's task is Sleep,
  and `Bind` puts it at its lie spot still sleeping (a standing task would get it up).

- **AI sleepers** (going to bed, 153/239, which plan into 98 Sleeping, `Task_UseBed`): each walks to the free bed of its home no squad mate
  claimed (`HomeBedClaims`, [locks](game/locks.md#beds)); arrived, the serial step (`AiSystem.LieDown`) lies them in that bed, else in the nearest
  free bed of the building within 30 (engine choice); with none free they rest on the floor there. A home whose beds are all taken gives none;
  without beds at home they go to the bed `AiSystem.SpareBed` finds; with none the goal is not wanted (desire 0).
  One already in a bed keeps it: the goal's target is where it lies, so its plan is 98 alone and it stays in; the goal takes its
  sleep as its own (provenance 153/239, so the plan step 98 is its order, as the original's `Task_UseBed`), also for one loaded
  in bed or laid in by the walk's end. With the Fixes setting "Sleepers stay in bed" it keeps that goal through its hours, a load included
  ([optional fixes](optional-fixes.md#leaders-get-up-from-bed-to-reign-1670)). A goal of any other behaviour gets them out (`LeaveBed`, in the
  think). A character a carrier laid in a bed (a
  put-in, the player's or an NPC's goal 106) is the AI's once it comes round, as no task of its own keeps it there and the goal it had before it went
  down is stale (`AiSystem.Holds`, engine choice): its think lets it lie on or gets it out, as any sleeper's. This includes a member of an autonomous
  player squad ([autonomous player squads](#autonomous-player-squads)) that the player laid in a bed to heal: its AI takes it when it wakes and gets
  it out unless it chooses to sleep. One the player ordered to sleep, or on the injured-sleep job, stays, as that task keeps it there.
  `CharacterCold.InSomething`/`InWhat` name the fixture; an imprisoned character is skipped by AI, movement (held still),
  aggro, answering, `CombatSystem.Engage` as attacker (it can still be attacked) and carrying. Sentence: `SentenceStart`
  (`World.GameHours`) + `SentenceLength`; served when start + length <= now; no bounty with the cage owner: none (served).
- **Lockpicking** (`Lockpicking`, serial; the player's order is in [Arrest and jail](#arrest-and-jail)): `Step` per task update (pending crime,
  timer on the lock, seeded roll by the lock's roll counter, XP), `Allowed` (min chance; engine: conscious, an arm, not
  carried), `Sheathe` (a weapon in hand put away first by every pick and cut, one update, [locks](game/locks.md#lockpicking-task_picklock-76-task_picklock_shackles-201)), `Break` (strength > 3 x hardness); `CutLock` / `Break` also serve doors, containers and cages (Use Tools / Use Strength, `LockSystem.Force.cs`, [locks](game/locks.md#player-orders-on-locks)).
  A player-faction character (only, as the original) picking a lock or shackles at the lock gets the floating bar (`CharacterSnapshot.Bar`, drawn in the
  `Kenshi_ProgressBarPanel` layout hanging under the feet, [task bars](game/ui-screens.md#task-bars)). No bar for cutting.
- **Bashing doors** (`LockSystem.Bash`, `DoorPlan`; rules in [locks](game/locks.md)): every 30 ticks an NPC attacking whose target is in another building
  than its own (`SightMap.LocationBuildingOf`, on top of it too; state 59 asks no other building, **Verified** `FUN_140597030`) with no door open plans row 4 with the
  original's rows (85 → 72 / 81 / 287 → 82); a plan with a bash takes the building's main door (lowest door index with a spot) (`CharacterCold.Bashing`).
  Only door states and 90 DESTINATION_NOT_BLOCKED_BY_FORTIFICATIONS (`LockSystem.NotBlocked`, as for gates) are evaluated (the rest of row 4 is held); the desire is `scoreAggressiveAction` (no war-campaign case); an animal's natural weapon
  counts. The pursuit leaves it alone; it walks to 12 out from the leaf until within the door's reach (25, x2 standing, the leaf for the marker, no
  gateway 45) and swings at 0.6 of every `stonemine` cycle (`LockSystem.BashClipSeconds`, 1.5 s only without animation data; an animal swings its own first fitting attack technique's clip, restarted at 0.98, `CombatSystem.AnimalBashSeconds`); a character ahead within 10 ends it until the next check. A closed unlocked
  door is passed by the walk, so the bandit branch (bashing unlocked doors) and the break-out (287) are not acted out.
  Broken: lock unlocked, door broken and opening, the pursuit resumes. Engine: no crime for NPCs, the `Unlocked` sound for
  `Break`; headless (no door gate, no spots) nothing is bashed. Player characters never bash.
  A target outdoors is shut in by no door. Before, a target nearer a door fixture's origin than its door counted as inside: people whose enemy
  stood near a closed gate, on their own side of it, bashed the gate instead of fighting (**Observed**, a walled bar's gate shut, #3830).
  While every door of the target's house is locked (`LockSystem.ShutInHouse`) an NPC's melee fight waits for that check instead of chasing, as at a
  gate (`PursuitSystem.BashesFirst`): row 4 and the animals' row 227 need 59, so in the original no walk to the target runs and nothing marks it
  unreachable; a chase before the check failed at the locked door and left the target out of the fight's choice for 20 s, so the bashers let go at the first
  stop. Its own faction's door is unlocked there (row 78, `UnlocksOwn`). Engine: a check that gives neither, or a walk to the door that fails, gives the
  target up for those 20 s (`PursuitSystem.GiveUp`). A fight's basher that a melee attacker takes as its target, or that is hit or shot at, has its fight
  choose again at once (`CombatSystem.BasherReplans`; `FUN_140999f00` and `FUN_140999d50` ask a replan of one whose melee task does not run,
  **Verified**): the bash goes on while its door also shuts the pick in, else it ends. Before, it walked and bashed on until it was knocked out.
  A basher stopped by somebody ahead of it keeps its target until the next check (`CombatSystem.CanRepick`): the in-fight choice is part of the melee
  task's own update (`FUN_14034ca40` to `FUN_14060d6a0`, **Verified**), which does not run while the plan is at the door. Before, it chose again there, no
  longer sensed the one behind the door and stood at it without a target, or left the fight and never came back.

## Arrest and jail

`Crime/ArrestSystem` (serial `SlowWorld`, after `CrimeSystem`) and `Locks/LockSystem`. Facts: [economy 11.5, 11.7, 11.8](game/economy.md#117-arrest).
Arrests, the recognition meter and the marker are hashed only while set. What a save keeps of them: [Saves](#saves).
An arrest (`Crime.Arrest`) is the act-out of the guard's running order 240 Capture Target, 213 Lifting/Snatching or 112 Find and put in cage (`Arrest.Order`; the record
lives while that order is his started front; nothing else holds him, and another order's start leaves the arrest's carry alone). **Engine choice**: the act-out runs
the original's plan (fight 4 for state 7, lift 240 or 213; then 112's cage walk and 108's put-in; no strip: 240's and 213's list B have no 118) as serial phases, not through the AI planner; each task of an ordered
one starts with the order's provenance. The phases stay because Meitou's order step plans no order: every order is acted out by its owner (`IOrderOwner.Start`,
`IOrderSteps.Between`), and the duty goals' body act-outs (112 / 108 in `TownGoals`, 204's in `ArrestGoals`) start only from a mind's chosen goal (`DutyGoals.Ask`),
which an order's hold refuses. The chain's rows and states are in [AI tasks](game/ai-tasks.md#arrest-and-prison-rows). Goal 204 is an [engine goal](#engine-goals) (below); goals 203, 112 and 281 are not in `TaskBehaviours.Table`.
- **Triggers**: a police-like witness that books a crime acts at once (`CrimeSystem.BookingsOf`, the witnessed-crime
  events); every 15 ticks an awake NPC within 400 that sees (`Visibility`/`SneakVisibility`) a player character, awake, down or dead but neither carried nor
  caged (`ArrestSystem.Spottable`: `FUN_140856f00`, called for every sensed character, tests no more, **Verified**; slave catching and the escapee's
  arrest take awake ones only), whose
  bounty with its faction reaches its class threshold spots it while it wears no uniform piece (disguise level 0, `FUN_140856f00`) (not a looker in combat mode,
  melee or ranged, `ArrestSystem.InCombatMode`, which fills no meter, a disguise's included, nor one that regards the target as friendly,
  `CrimeSystem.RegardsFriendly`, slot 126 by real factions, squad love included; neither fires), at once while `RecentlyWanted` > 0 (250 game seconds after
  a booking or a witnessed crime; engine: the countdown), else after 45 s of being seen (engine: one meter per target,
  rate not decoded); only the nearest free police-like looker acts. MILITARY threshold: engine 2000 (original 4000 or 2000);
  the police-like NPCs of the five towns `CrimeInstallTests` loads are MILITARY (**Observed**). A MILITARY NPC is police-like only while it stands in
  its squad's home town (`FUN_140599600`, **Verified**; `CrimeSystem.StandsInHomeTown`; a roaming squad's is the town the maker gave it,
  `FUN_1408f8060`, **Verified**), a LAW_ENFORCEMENT one anywhere.
  An escaped prisoner (`CharacterCold.Escaped`) that a disguise does not hide (`EscapeShows`) gets event 45 from the sight pass (`Perception.SightCrimes`,
  [sight](game/dialogue.md#ambient-conversations)); without it (no dialogue events) a police-like NPC in its own town that sees it arrests it (engine). `AggroSystem` no longer
  attacks wanted characters.
- **Spotting talks** (`ArrestSystem.Talk`, the dialogue system, while its event lines are on): the looker fires event 44 at the target
  (`DialogueSystem.FireEvent`, a bubble now) and the data decides ([economy 11.7](game/economy.md#117-arrest)): DA 29 arrests (`ArrestFromDialogue`,
  below; an animal target, or a guard outside his town, is attacked instead: `ArrestSystem.CapturesInTown`), "Small bounty" sends the leader to talk (DA 2) and its interrupt opens the fine window (DA 8 + 49 pay and clear; the rest DA 29), others
  say nothing more. There is no retry timer: the original's spotting (`FUN_140856f00`, **Verified**) keeps no time of its own and fires at every call
  whose meter reads full, so a recognised target is fired at on every pass of a looker that is not fighting, and the lines' `chance temporary` and
  `repetition limit` decide what is said (each of the 14 base roots any dialogue package lists for event 44 has a limit: 1, 2 h, in 7; 2, 6 h, in 3;
  3 and 4 in one each; 6, 20 minutes, in "police bounty spotted" and "Shek law spots bounty"; **Verified**, the packages' `dialogs` lists in the
  gamedata dump; of the roots for events 45 and 36, which the same pass fires, "police escaping prisoner" and "slave spotting escapING" have limit 0). The target is left alone only while the guard still talks or walks up to talk (order 102 at
  his queue's front; engine); paying ends it. Paying a fine (DA 49, `DialogueSystem.ClearBounties`) or a bounty expiring (`BountyBook.Expire`)
  also forgives the target across each cleared booking faction and any faction sharing its `legal system` (engine choice,
  `DialogueSystem.ForgiveBookingFaction`; DA 49 also runs `DialogueSystem.Forgive` for the speaker and nearby allies): those squads drop their
  short-term TEMP_ENEMY, criminal and aggressor tags on the target, and the target's squad drops its TEMP_ENEMY tags on them, so a tag left by
  an arrest attempt (short-term tags fade 6 game hours after their last write; a bounty 0.04 h per cat after its last raise) cannot outlive the
  bounty and trigger an Assault cascade via `CrimeSystem.Hit`.
- **Squad defeat** (`Combat.SquadDefeat`, [factions 3.5](game/factions-squads-towns.md#35-what-fires-relation-changes-observed-decompile)): a melee blow
  that downs the last standing member of a squad fires event 15 from the striker at the victim (deferred a tick, while event lines are on);
  the law roots answering it ([economy 11.7](game/economy.md#117-arrest)) need the striker to lead its squad and pass their 50 / 50 chances,
  and their DA 29 line gives the guard 240 then 112 (**Verified** in Heng by `meitou-tools probe <save> defeat <guard>`, which fires the
  event at a knocked-out lone player character: "Lock her up", then the guard lifts and cages it).
- **Arrest orders** (DA 29, `ArrestSystem.OrderArrest`): in his own town (the town his resident squad belongs to, `Ai.AiSystem.TownAt` by its radius; engine stand-in without
  town data: within 2 x the squad's home radius of its centre) a non-animal target gets the guard 240 (his queue cleared), then 112 queued behind it; otherwise 4 Attacking
  (cleared; refused with "My arm is broken!" when no arm works), his squad tagging the target TEMP_ENEMY first, so his mates join through their own attack-on-sight
  goals (`FUN_140674300`, **Verified**); no attack task tags anything, so a capture's (240) or goal 204's fight draws the mates only through their own goals
  (a protect goal once the target fights back, attack on sight). Without dialogue events (e.g.
  headless tests) the engine gives the same orders where a spotting, an escapee seen or a booking witness would have fired its event, except that a down target it does not
  capture gets only the TEMP_ENEMY tag (`EngineArrest`: the attack would drop it at once and, given every pass, clear the guard's queue); with them a booking witness is left to
  its witness event unless it is already fighting, then it is ordered at once. There is no engine fine: a fine is the dialogue's (DA 2's talk and its window).
- **Town needs of 240** ([arrest chain](game/ai-tasks.md#arrest-and-prison-rows)): while the target stands in no town (113) the order waits queued, its task ended and the fight
  called off (the fighters the target does not fight back leave it), and the guard goes on with his package; while the guard stands in no home town (95) he leaves the fight
  the same way and runs to his squad's home under the order (127 Retreating fast), then the capture goes on. Both only with town data.
- **Arrest**: attack until the target is down (combat ends the fight; nobody beats a downed target), lift
  (`CarrySystem.BeginPickUp`), `FindCage` from the guard over his town candidates (`CageCandidates`, as kidnapping and town duty; his squad's home building; his squad mates' cages reserved), walk,
  and at the cage (`FixtureRegistry.AtCage`: within its `use range`, doubled standing, and under 15, 45 outside, from the floor under its nearest use node, `OnCageFloor`) `LetGo` + `Imprison` (`prison time` CONSTANTS). The fight
  stopping with the target up (it ran off, the guard lost it) starts it again at any distance: the order stays queued and is planned again each update,
  its need 7 planning the fight anew (the order step `FUN_140510920` pops it only on its desire or done test; a failed step pops the front only when it
  is the order's own row, `FUN_140506b10` comparing the task type, so the fight row ending pops nothing, **Verified**); only 113 / 95 above or a new order
  stop it. Meitou fix, Fixes option **Guards give up lost suspects** (`ArrestSystem.LostFix`, on by default): a fight that stopped
  while the guard's senses hold no entry of the target (the test `CombatSystem.NothingLeft` ended it by) ends the arrest and the order leaves the queue,
  so a culprit who slipped away unseen is not run down by a guard who knows nowhere to look (#1312); off starts the fight again as the original does.
  The downed target is lifted whether or not a cage is free (240's list B and desire ask for none) and snatched from any carrier outside the
  guard's squad, of his faction too; while a member of his own squad carries it, 240's desire (AI slot 59, `FUN_14059e1a0`: the carrier hand's
  container id and serial, `+0xc` / `+0x10` as `FUN_1400d1c20` writes them, are the guard's platoon's) is 0 and the order leaves the queue, then the 112 behind it with nothing carried (**Verified**). So at a full station
  guards can pass one body round. Meitou fix, Fixes option **Guards stop passing bodies** (`ArrestSystem.LiftFix`, on by default):
  240's desire is also 0 while its downed target is carried by another character of the guard's faction or no cage is free for it
  (`ArrestSystem.LiftHeld`, `GuardCage`), so the order leaves the queue unlifted (#339); off lifts as the original does.
  The same switch [keeps and resumes interrupted cage orders](optional-fixes.md#guards-carry-prisoners-past-the-jail). A hand-over's 213
  (bounty desk, below) is never held: the guard lifts the body whether or not a cage is free and rides on with it, so the player is not left
  carrying a body already paid for and handed over (#1866). Once the guard
  carries the target, 240 leaves the queue (that desire is 0 while carrying) and 112 starts (on the arrest's carry); 112 leaves the
  queue with nothing carried or no free cage (its score is desire x finder, `FUN_14060fd80` asking the finder `FUN_1408d0d30` for a row with an effect,
  **Verified**), the guard keeping what he carries for his own goals (no drop): the law-enforcement add-ons list 112, 281, 106 and 137 and no throw-out (224 / 274), so a living body rides on until 112's finder finds a cage free (**Verified**, base data `addon- law enforcement` and its no-freeing variant). A walk that ends short is a lost walk, as the
  goals' ([engine goals](#engine-goals)): the cage is ignored for 20 s and the finder picks again. At the cage the put-in is 108's, as the goals' (captor memory,
  relation event, bounty claim). The cage finders of arrest orders and of the carriers' 112 / 281 goals skip the cages of the asker's squad mates' arrests and errands only,
  as the squad's work count `FUN_1402690e0` that `FUN_1408d0770` asks reads the asker's own platoon blackboard (`FUN_140507070`; a member's entry names
  the target of the plan task it starts, `FUN_140269f70`, **Verified**): another squad's carrier may head for the same cage and, finding it taken there, picks again.
- **Cage walks** (arrest, town duty 112 / 281; engine): a walk onto the cage's floor (`TaskStart.Walk` with the cage's position, `MovementSystem.GoToFloor`), so a cage on
  an upper storey is reached by the stairs. A flat goal resolves on the walker's own storey and ends under the cage, out of `AtCage`'s height. **Observed** (#314 save, Sho-Battai
  Police Station Tower, `Outpost s-IV` `43.11:6-Newwworld-INGAME`): its 19 cages stand on the storey at y 1092, 43 above the ground floor where the guards lift raiders; the
  guards carry all eight raiders up and cage them. The captive jobs' cage walks go onto the floor too (`CaptiveSystem.Walk`). Still flat (arrival
  by distance only, so it does not loop): confiscation (212). The player's Put in Cage order (`StepTo`) is flat too but tests `AtCage`: an upper-storey cage still fails it.
- **Release**: player and NPC prisoners alike are freed by the jailers' goal 211 below; Meitou has no other release of a served prisoner.
- **Wardens' goals** (`WardenGoals`, [engine goals](#engine-goals); finders and states: [locks](game/locks.md#wardens-goals)): 211 police free prisoners
  (`[1, 110, 211]`), 155 Lock all the doors (`[163, 162, 155]`), 197 Lock all the doors - stay outside (`[199, 198, 197]`), 86 Opening up (`[82, 78, 72, 86]`)
  and 195 Lock all my cages (`[82, 77, 195]`), each chosen by the chooser like any goal of the package. A serial look (`LookEveryTicks`, 15; a server's:
  a [look round](#server-scaling)) keeps each member's finder pick of a goal it weighs: one prisoner, door or cage. The chosen goal's act-out is a round on that one target (`Round`: walk, then the
  owner's 3.3 s lock time; a door unlocked already only opens): 211 unlocks the cage and `Release`s in its faction's name, 155 / 197 close and lock the door
  from its inner / outer point (setting the house flag once no door of the home is open), 86 unlocks and opens it (clearing the flag when its finder finds
  none), 195 locks the cage. A round to a cage (211, 195) walks onto its floor (`FixtureRegistry.FloorMarker`) and works it only from there
  (`OnCageFloor`, as the states 1 and 57 test it): a flat goal at a cage's origin resolved to another storey, and the jailers freed a prisoner
  from the floor over its cage (**Observed**, #2872's save, Police Station Throne `20.28:97-Newwworld-INGAME`, cage on the storey at y 1183, the
  next 78 above). A round asks `DutyGoals.Runs` before each step and ends with `Done`; a failed walk or one ended on another storey ends it too,
  and the next think picks again.
  A target another member's act-out works is refused. 197's members inside the home get no plan, as in the original (its !107 provider 200 needs a target, which list B gets only from the goal's own empty hand, [locks](game/locks.md#doors) "Lock up from outside"). A loaded night's
  locked homes come back flagged (`meitou house locked`). **Gates** (180 Man the gate, `GateGoals`, desire 1,
  [locks](game/locks.md#doors)): a chooser goal held as any engine goal; its act-out runs the unlock round on its gate (`Blackboard.Gate`, else a gate home)
  while the gate's first door is closed or closing and whole (52, met by 72 and 78; the planner holds 52 true, so the act-out folds them in); a locked
  one only when the door is its faction's (78 needs isObjectMine) (#816); then it walks to the gate guard's place (`AiSystem.FrontOf`; its post
  without a gate) and stands; a gate shut again is opened again; a walk that ends short (a round's or its own) is a lost walk (see "Engine goals").
  An arrest's guard walking to a cage behind its faction's shut doors has them opened at once. Act-outs and locked homes are hashed only while any exist.
- **Lock orders** (`LockSystem`, context-menu verbs on a caged character): `PickLockOrder` (a prisoner its own cage or one in its reach where it
  stands, [locks](game/locks.md#lockpicking-task_picklock-76-task_picklock_shackles-201); a mate walks to it; `Lockpicking.Step` each tick in reach, floaters "Pick success!"/"Pick failed"), `GetOutOrder` (order 207, [order queue](#order-queue): held while
  locked; any other than a kidnap victim whose sentence is not served, or whose cage owner is not real or a bandit faction, books a pending Escaping Prison (refused for a
  lawless owner) and sets `Escaped` unless the cage owner is not real; [locks](game/locks.md#cages-and-beds)).
  `Imprison` clears `Escaped`; being outside every town does (`ArrestSystem.DropTownStatusOutsideTowns`, as for `Freed`); an engine release (trade, recruit,
  liberators) does too, unless the cage owner is not real; a jailer's release (`Task_ReleasePrisoner`) leaves it.
- **HUD**: `CharacterSnapshot.Prison`; the State line shows the status panel's prison text.
- **Bail** (DA 43, [economy 11.5](game/economy.md#115-bail-and-sentence); United Cities police chief, Shek bounty desk and Holy Nation Inquisitor): the conversation
  closes and the same seat's [character trading window](game/ui-screens.md#6-inventory-trade-dialogue-build) shows the prisoners from
  `ArrestSystem.BailOffers` (#4026). Pay rechecks the selected offers and available funds. For each prisoner still offered at the listed price,
  `PayBail(prisoner, payer)` calls `ArrestSystem.Bail`, which erases the jail's
  entry and forgives the prisoner across that booking faction (`DialogueSystem.ForgiveBookingFaction`), splits the prisoner from a squad of others (`DialogueSystem.Separate`, a new player squad for a player's character), unlocks its worn shackles and gives 133 (no escape); the cage stays locked. NPC prisoners are only freed, not recruited. `PayBailOrder` (no UI) is the same bail paid by a player character within 500 of the cage.
- **Put in Cage / claim** (`PutInCageOrder`, a cage's Put in while a selected character carries someone): the carrier walks to
  that cage, or with none named the best free cage within 1500 (`FindCage`; others' cages reserved), `LetGo` + `Imprison` as an arrest does, then `Claim`
  (11.4 caging tests; the slaver exception never applies; skips only captives of the carrier's own human faction, so another clan's wanted player pays in multiplayer): the cage owner's unclaimed entry, halved for a dead captive, is
  paid and marked claimed ("Received c.N reward."). A new order or 3 failed walks end it.
- **Spawn bounties** (`SpawnBounties`, 11.2): rolled for new NPCs (not the player's, not sandbox spawns) under `Spawn` keyed
  by the character id, one fuzz roll for all its factions; no `bounty factions` -> "the empire" (fcs.def), engine: the
  faction named United Cities. Inspecting an NPC shows its bounty in the HUD's bounty panel.
- **Bounty hunters** (engine identification: NPCs of an ADVENTURER faction with a `legal system`, in the base data exactly
  Bounty Hunters): in the spotting sweep they see the player's entry for their faction's booking faction (`legal system`,
  `CrimeFactions.BookingOf`); above 4000 and once recognised (the same meter) the nearest free one fires event 44 BOUNTY_SPOTTED at it
  (`FUN_140856f00`), and the data's line answers with DA 6 `ATTACK_CHASE_FOREVER`, order 101 DEFEAT_SQUAD ([economy 11.8](game/economy.md#118-bounty-spotting-and-bounty-hunters));
  with no line said (or the event lines off) nothing follows, as in the original, whose spotting only fires the event (`FUN_140856f00` ->
  `FUN_140685660`, **Verified**). There is no hunt goal and no cage (11.8), and no rest after a line: the hunter fires
  again whenever it spots the target out of a fight, and the line's `repetition limit` (2 or 6 game hours in the base bounty hunter roots, global per
  line) keeps it from repeating (`FUN_140856f00`, **Verified**). Cagings are hashed only while any exist; restarted after a load ([Saves](#saves)).
- **Goal 204 Arrest bounties** (`Crime/ArrestGoals`, an [engine goal](#engine-goals); facts: [economy 11.7](game/economy.md#117-arrest)): a look
  every 15 ticks (see [look rounds](#server-scaling)) keeps each member's finder pick (`FUN_14099bfc0`) and its free-cage and town answers; the chooser weighs 204 like any goal of the package
  and plans it (`[4 | 262, 181, 68, 203, 204]`, the fights providing 7). The act-out is the plan's front work on its target, each with the goal's
  provenance: the fight (4 or 262, deferred to the next tick; combat then takes the guard, `DutyEnd.Taken`), the strip (181, `ArrestSystem.Strip`) or the lift (68); a strip walk that ends short of the target or a lift with no path to it is a lost walk on the target. Each ends the act-out (`Done`), as the original's plan ends at row 203, which does not act: the chooser plans
  afresh, and a lifted target is 129 (carried by another faction), so the carrier's own goals (112 / 281) cage it. A body that leaves the shoulder before a
  cage ends 129, and the next score finds it again (uncarried, down, a bounty: `FUN_14099bfc0`): with 7 and 118 holding the new plan is the lift, so the guard
  lifts it again as a fresh 204 (**Verified**, `FUN_14059a380`, `FUN_14099bfc0`). A guard who weighs none of 112, 281, 224 and 274 (only a mod's package: every base package with 204 has 112)
  would so lift and put down the same body without end. Engine choice (#3443, under **Guards stop passing bodies**): row 68's desire is then 0 (`TownGoals.NowhereToTake`), so he
  still fights and strips the target and leaves it lying for a guard who cages it; 273's and 223's lift the same. A target another act-out or an ordered arrest works is refused. In
  `Gate guard  -turrets -arrests` 149 Man the turrets (weight 1.2, desire 1 idle within 1500 of a free turret, 0.3 farther) beats 204's 1.0, so only members with no free
  turret in reach arrest (**Verified**, `FUN_140598080`, `FUN_1408ccc70`, `gamedata_base.txt`). Picks and act-outs are hashed only while any exist.
- **Bounty desk** (dialogue, [economy 11.4](game/economy.md#114-claiming)): `DA_PAY_BOUNTY` (`ArrestSystem.PayBounty`) pays the carried body's
  unclaimed entry for the speaker's booking faction (halved dead, no player-faction exclusion on the carried body as in `FUN_140680560` case 10, `BookedFor`) and marks it claimed; the hand-over of DA 10, 30 and 40 (`TakeOver`) runs
  after the line's other effects (data lists them in either order): the carrier lets go and the speaker is ordered 213 on the body (cleared; refused with "I can't carry anyone
  with this arm." when his left arm cannot carry) and 112 queued behind it, so he lifts it and carries it to a cage as above; a dead body's 112 waits queued (its `!99`).
- **Shackles** (`Locks/LockSystem.Shackles.cs`, [locks](game/locks.md)): ARMOUR `is locked` items get a `LockState` (`ItemInstance.Lock`);
  `LockedOn` (effectively locked, worn) refuses moving, unequipping and selling. `ShackleOrder` (verbs Unlock Shackles / Use Tools /
  Use Strength) sends the first eligible worker (the wearer or a mate within 25; a caged one works another wearer's only in its reach, where it
  stands, `LockSystem.PrisonerReachesWearer`, [locks](game/locks.md#lockpicking-task_picklock-76-task_picklock_shackles-201)): pick (`Lockpicking.Step` rules), cut (needs a tool,
  `item function` 9; the best is consumed when hardness reaches 0) or break (strength > 3 x hardness). Another character's shackles: a pending
  code 7 against the wearer's slave owner faction (none for a wearer without an owner). The lock is saved on the item (`lock lvl`, `locked`, `broken`, `hardness`). Shackles worn in the boots or armour section, locked or open, show the portrait Slave overlay (`LockSystem.CuffSection`, as the original's flag 0x10, [ui-screens](game/ui-screens.md)): opening the lock leaves them on and the overlay with them.
- **Spawn prisoners** (`PopulationSystem.MakePrisoners`; facts: [squad factory](game/factions-squads-towns.md#squad-factory)): a housed squad's `prisoners` templates are made
  at the owner squad's spot as squads of the template's faction (else the owner's), and each member in turn is imprisoned in a random free cage of the home building
  with the factory's FOREVER sentence (`SpawnSentence`, 9999999 h: never served, so no release round frees it; getting out is Escaping Prison); the first member left
  without a cage is destroyed (Meitou never makes it, `SpawnSquad`'s `unmade`, as a town spawns in the inputs phase, where no character may be removed; a unique
  stays claimed: `FUN_1405067e0`, the only erase, is called by the unload and spawn-mode-3 releases alone) and the rest of that squad stay free, as do later entries' squads but their first member. **Observed** (headless probe, base game): all 11 of `Tengu's vault prisoners` caged in the
  Ancient Citadel's `Prison` layout (49 Prisoner Cages and a Prisoner Pole, 50 cages); Agnu in the Ancient Lab's `Labs5` (8 cages). A caged prisoner is no aggro
  target (engine choice).
- **Putting shackles on** (`PutShacklesOrder`, verb "Put on Shackles"; engine stand-in for dragging them onto the target's armour slot, which the held item does not do yet): a
  selected character carrying unworn, unbroken shackles walks to a live NPC that is down or caged and wears none, and within `ShackleReach` puts them on, locked again
  (re-locking is an engine choice); what the target wears in that slot goes into its inventory. No crime is booked. Prisoner Shackles take the boots slot.
- **Taking shackles off** (`TakeOffShacklesOrder`, verb "Take off Shackles"; engine stand-in for dragging them out of the slot in the inventory window): offered on a live
  player character wearing open shackles (`LockSystem.OpenShackles`: picked, cut or broken); they go into its inventory at once, else onto the ground, with the interface's `Item_Drop`.
- **Slave state** (`CharacterCold.SlaveState` 0/1/2, `SlaveOwner`; facts: [carry-loot](game/carry-loot.md#unknowns) item 3): `DA_ENSLAVE_TARGETS_CARRIED_PERSON` (40) is the
  hand-over of DA 30 with no town test (`ArrestSystem.TakeOver`: orders 213 and 112, nothing else, **Verified** `FUN_140680560`); the caged captive is enslaved by the
  town's slavers' processing (183), not by the caging. Only a code mod's `TakeOver(enslave: true)` enslaves at the caging. A slave's
  sentence is never served; getting out of the cage makes it an escaped slave (2, recently wanted 250); a release or bail frees it (0); an owned slave caged in another owner's cage
  changes owner, except in a police station ([locks](game/locks.md#cages-and-beds)). Dialogue conditions 59, 61, 62 and 64 read it. Saved as `slavestate` and `meitou slave owner` (`SlaveSave`). The slavers' own processing (182) of caged
  captives is [Captives](#captives). CHARACTER `slave` ("sets initial slave state"; **Verified**: fcs.def and the editor's `SlaveStateEnum` NOT_SLAVE 0, IS_SLAVE 1, ESCAPING_SLAVE 2, EX_SLAVE 3) is
  applied to every freshly made character (**Verified**, `FUN_14062b210`: gated only on there being no saved state, no record-type or squad test; the setter `FUN_1405a4940` stores it with no owner test), `PopulationSystem.SpawnSquad`; a saved one reads `slavestate`. The Slaves' "start slave" is 1, in locked Prisoner Shackles. Owner: the faction of the town the squad belongs to, the start town's for the start squads, else none (-1) (engine); 3 (ex-slave) is kept, shown with its owner, its looks-like-slave level floored at 0.01 and not doubled (`FUN_1405a51e0`, **Verified**: floor 0.01, state 2 doubled with a 0.1 floor); the other rules test it as the original does, non-zero tests count it as a slave. A player character starting in state 1 receives the obedient-slave job; the setter's "has been enslaved" message is not shown.
- **Slave squads** (`PopulationSystem.MakeSlaves`, `MakeSlavesForPlatoon`, `MakeSlavesWild`): a squad's planned `slaves` squads (the factory's role 4) are made at its spot on every template instantiation (initial town squads, activated/regenerated/unmade town and roaming platoons, and wild/nest spawns) as squads of their template's faction (else the
  owner's), with `CanRegenerate` false (`canref` false) and `sqt` 1 (counted in the hometown's residents pool unless `roaming military` overrides to 2, not the town roaming pool, **Verified** `FUN_140583a10`, `FUN_1407ec8d0`, `FUN_140796a50`), inheriting the owner's persistence; every member is a slave of the owner squad's faction and, with a home, put into random free cages after its prisoners (engine: their "Slave only squad" package's one goal is
  Slave get in Cage, 172; the rest stand by the owner). Off-screen and homeless roaming slave platoons (`Platoon.MasterPlatoon`) travel and refile with their master (`PopulationRoaming.FollowMasters`, `PopulationHomeless.RefileSlaves`), wait on `StandIn` until it builds, and skip standalone `SettleFights`. A squad of slaves whose template lists no AI package (Dialogue's `Garret slave`) is run by
  the AI as every squad is, with no home of its own: its members plan with their master's Slave AI Goals (Garret's: Follow slavemaster), so it walks
  with its master instead of the engine's wander (#938). **Observed** (probe on the #938 save, `--nav`): the slave follows Garret into the bar. A slave is police-like by its class like anyone (`FUN_140599600` tests no slave state, **Verified**; every Meitou caller mirrors an original caller of it); an owned slave starts no fights and is no aggro target but for its owner's
  enemies (engine: Heng's Outlaw slaves, uncaged without building data, drew its Samurai into fights). **Observed** (real-data
  probe 2026-10-21): Rebirth's 10 Rebirth Cage Guards squads make 34 caged Rebirth Slaves.
- **Slave catching** (`ArrestSystem.CatchSlave`, the spotting sweep; the packages' Capture Slaves, 167, in `addon- slave catching`, which Rebirth's gate guards and garrison inherit): an awake NPC of the owner faction in its own town that sees a player slave (daylight sight, full range; a sneaking one, like a sneaking escaped prisoner or bounty in the spotting sweep, only once that NPC's spot meter on it is full, `ArrestSystem.SeesSuspect`)
  with a view factor above 0.05 tags it escaping (2) by the original's test (`EscapingSlave`, [escaping slave spotted](game/ai-tasks.md#slave-work-shout-and-capture); with the sight pass `SightCrimes` tags it and fires 36 instead): sneaking, no
  shackles worn, walking a move order away from its master (its point farther than 250 from the owner and than the slave, not heading at it, and outdoors, past 433 or not
  looking like a slave), or fighting the looker's ally; the looker's own-town gate is the engine's, and so is tagging a slave whose master Meitou does not know when it
  stands outside that town. At an escaping slave the nearest police-like or slaver one fires event 36 ESCAPING_SLAVE_SPOTTED (the sight pass
  fires it itself), whose line's DA 6 `ATTACK_CHASE_FOREVER` orders it 101 DEFEAT_SQUAD; with no line nothing follows (as for event 44).
  The capture after the fight is the catchers' own package goals: 167 cuffs (chains) it, 168 lifts it and 112 cages it, the caging
  making it a slave (1) again ([captives](#captives)). A town here is `InOwnTown`'s extent, else no farther
  from its centre than its gate nearest the point plus 100 (Rebirth's gates stand about 1500 out, its radius is 184); without gates, the extent only. A caged slave's master is
  the resident squad of its cage's building (engine stand-in for `FUN_140330600` assigning the cage building's `residents` hand); a cage no squad lives at (a fog
  nest's Prisoner Pole, #2097) leaves owner, master and state as they were ([locks](game/locks.md#cages-and-beds)). **Observed** (probe `obey`, #813 save, Rebirth):
  an obedient slave standing, working or ordered toward its master stays a slave; ordered to a point 330 off, away from its master (2200 off), it is tagged outdoors within 20
  ticks; sneaking, it is tagged once the Sentinel's spot meter fills (about 80 ticks).
- **Escape far from the owner** (`ArrestSystem.EscapeFarFromOwner`, on the spotting cadence; facts: [carry-loot](game/carry-loot.md#a-slave-far-from-its-owner-escapes)): any
  slave (state 1), player or NPC, outside every town (its status town, `CharacterCold.StatusTown`, [rule](game/carry-loot.md#the-status-town), as for `Freed`) and farther than about 3 536 from its owner becomes an escaped slave. The owner is the
  slave's owner character (`CharacterCold.SlaveOwnerCharacter`, the original's owner handle, from the save's `slaver` or a mod) while it lives, else the
  master squad's leader (`ObedientSlave.OwnerOf`); without a master squad or pending saved owner handle, a slave becomes escaped even inside town. Not one held in a cage that has an owner (`ArrestSystem.CagedByOwner`; Rebirth's Prisoner Poles, which no squad lives at; **Observed**, #647 save: the start prisoner turned escaped slave in its cage within 30 ticks).
  A master squad or saved owner still waiting to load is kept; measuring to an unloaded platoon's position is not modelled.
- **Escape from beaten masters** (`Kidnap.SlaveEscape`, on the same cadence after the far rule; facts: [carry-loot](game/carry-loot.md#a-slave-whose-masters-are-beaten-escapes)):
  a slave (state 1), player or NPC, not caged, not down, with a master squad, escapes (state 2) when every member of that squad is down or not upright,
  saying event 54 at the owner's defeater (`CharacterCold.DefeatedBy`, set by a melee blow that leaves its victim down) when the slave knows it, else 55; or
  when the owner (its owner character, else the squad's leader) is down or gone and no effective leader stands, saying 55; or 45 simulation seconds after its master squad left the
  world (`CharacterCold.MasterLostTick`), saying 55; a stored squad that comes back under a new id takes its slaves with it (`PopulationSystem.RepointSlaves`). The lines' `change AI` gives it an escaping package (`Escaping slave- run away solo`, goal 202).
  Engine choices: without an owner character the owner is the squad's leader, so the original's hand-over to the effective leader changes nothing and
  the savior is the leader's defeater; the 45 s are simulation seconds, where the original counts wall-clock seconds (unscaled by game speed).
- **Slave trading** (DA 41 / 42, `CharacterTrading`; facts: [economy 12](game/economy.md#12-slaves-prisoners-animals)): the line ends the conversation and the window
  opens as it closes (a speech-bubble line opens it at once; only for a player-character target). Rows, prices and the confirm's effects as in the original, with these **engine**
  choices: the buying list is every character in slave state 1, not dead, that obeys the slaver's squad (the original's platoon ownership set), and, standing in for the
  building owner hand a caging gives (Meitou's building owner is a faction), one caged in a cage of that squad's home building (a shop's stock: Sho-Battai's is owned by
  the town's faction, not the slavers') or owned by the slaver's faction within 300 units of it; a faction-wide list offered other towns' and caravans' slaves and an enslaved shop guard lying in the street (#425); the selling
  buyer's money is the slaver's squad purse (`Squad.Money`, a trader's shop money; with Fixes "Slavers pay for slaves" at least the window's whole total, [optional-fixes](optional-fixes.md#slavers-cannot-pay-for-slaves-2615)); the confirm re-checks the window's gate (a row ticked, total within the buyer's money) and
  does nothing otherwise; a slave bought free out of a squad of others leads a new squad of the old one's template with a copy of its memory (`DialogueSystem.Separate`, as DA 28), or a new player
  squad for one of the player's; event 51 fires after it is out of its cage; the window closes when the slaver or the customer is no longer awake. It is neither saved nor hashed.
- A bought slave stands at its cage's exit spot, ordered 133 with its queue cleared (`Locks.FreedPrisoner`; its leave finds the hold already cleared:
  [locks](game/locks.md#cages-and-beds)). Its new squad has no town: its package's go-home rows lead it to the town `AiSystem.HomelessTown` finds
  ([127](game/ai-tasks.md#town-goals)), and a save writes it as a homeless platoon with its contract and `change AI`
  ([save](formats/save.md#wild-and-nest-platoons-meitou-mapping)). DA 48 opens the same window for animals ([buying animals](game/animals.md#buying-animals)). A sold character obeys the slaver's squad (187, [below](#captives)) and is chained: `Character::setChainedMode` (`FUN_14032e590`,
**Verified** by decompile) puts the ARMOUR `SHACKLES` (boots) on one wearing no shackles, locked or open (`FUN_1405c8a10`, `LockSystem.ShackleSlot`; the capture's cuff too), `SHACKLES-BODY` when its boots section is disabled.
Meitou uses `CharacterAssembly.Chain` for both sale and capture. The former occupant of the slot goes into inventory if there is room.
Loading an older Meitou save with locked boot shackles in a disabled slot restores the body pair with the existing lock when the armour can be stowed (#2111). Its other callers (a dialogue action, `FUN_1405dbd80`, `FUN_1405dc310`, `FUN_140583a10`) are not traced.

## Kidnapping

`Kidnap/KidnapSystem` (serial `SlowWorld`, right after Carry; needs the population). Facts: [carry-loot 3.2](game/carry-loot.md#32-goals-and-their-target-finders)
(the finder, 254's plan), [ai-tasks](game/ai-tasks.md) (the desires), [campaigns](game/factions-squads-towns.md#campaigns) (which packages).
- **Goal 254** "Find and kidnap (with cages) urgent" is an [engine goal](#engine-goals) (`KidnapGoals`), registered with its plan rows 132 and 68. A member weighs it when its
  role, slave or race list holds it in the hour (`AiSystem.WeighsGoal`: an AI squad's running package, a campaign platoon's phase package: the cannibal raid's assault and
  retreat; no race or faction list holds it); a squadless character never kidnaps. Mods can hand it to town law: Dialogue.mod's package `patrol town 24hr + capture`, run by
  QuestsForQuesters' Samurai Investigator squad, has police kidnap neutral player characters from bar beds (**Observed**, #1471's save).
- **Desire** (**Verified**): 254 and 132 are 0 while the member carries or two squad mates do; 254 with its squad's home town or nest as the member's status town is 0 while its running package's mission town is set elsewhere
  (`SquadTown.MissionTown`), else 1 with a free cage it may use (`HasCage`, the town candidates below) and 0 without; elsewhere 1. 68 is the lift desire
  (slot 59). Engine choice (#4202, as #339, under **Guards stop passing bodies**): elsewhere it is 0 too while the cages of the
  squad's home and of its faction's nearest town or nest are all taken (`KidnapSystem.NowhereToTake`; 1 while no cage is known there, as in a nest not
  loaded, and for a raid's assault, whose phase ends by its carriers). The original holds back only a cannibal patrol so (CAGES_ARE_ALL_FULL); by the rules as read, a wandering squad lifts anyway:
  `CannibalRetreatFromRaid` brings it home and ends there, no goal cages the victim, the leader wanders off and the retreat starts again, so the squad
  walks in and out of its full nest with the victim on a shoulder. Under the same option, outside a raid's assault it is also 0 when the member weighs
  no goal that takes a carried body on (112, 281, 224, 274) in the running lists or in the member's role list of another package on the blackboard
  (`TownGoals.NowhereToTakeOnBlackboard`): a mod board with 254 on a patrol, plain or timed override package and 112 on a `CannibalRetreat` or
  `CannibalsAtHome` package still lifts, so the lift can activate the package that cages the body (`TownGoals.NowhereToTake` keeps its running-list
  test for 204/223/273 and 68, as #3443).
- **Victim** (132's finder, the serial look every 15 ticks on the slot's turn; `IsVictim`): the nearest within sight (`RangeOf`, the rescue range) that is alive, down, of a carriable
  race that is not a robot (`is robot`: a skeleton is never kidnapped, #1366), not carried, not held in anything but a bed (a cage, a seat), not an animal, nobody's pick-up, and not of the kidnapper's faction or an ally. Player characters included; so is anyone lying in a
  bed, awake or not (the finder's bed branch, **Verified**): the lift is then a kidnap that rolls on arrival (`CarrySystem.Kidnap`: a hit knocks the sleeper out, a miss wakes it
  and raises the alarm).
- **Act-out**: plan `[1, 68, 132, 254]`; the start lifts the plan's victim (`CarrySystem.BeginPickUp`, row 68, back to standing) unless another member works it; the goal is done
  (`DutyGoals.Done`) when the pick-up ends, with the body on the shoulder or not; a lift whose walk no path gets to the victim (`CarrySystem.LiftWalkFails`) is a
  lost walk on it ([engine goals](#engine-goals)). A player victim's message "is carrying X away". The carrier then chooses again with all
  its goals and acts the winner out as anyone ([holding](#engine-goals)): its goals 112 / 281 ([town goals](#town-duties)) cage the body, 141 follows its leader with it.
  By the rows as read, a goal of the carrier's that needs empty hands and outscores those (237 Worshiping 1.0 against 112's 0.1 x 2 away from a town, while a
  captive is eaten at the nearest nest) puts the victim down (69), and 254, a higher tier, lifts it again at once, without end. Engine choice (#4202, as #3605's
  142, under **Guards stop passing bodies**): while the victim is still down, fewer than two squad mates carry and 254's town factor wants a victim there
  (`KidnapGoals.WantsAgain`, asked at the lift and at each look), a goal ranking below 254 whose plan begins with 69 plans nothing (`TierRungs.KeepsBody`), so the
  carrier takes the victim on.
  A kidnapper stumbling or getting up loses the goal (replanned) and chooses again. In the cannibal raid's assault (no cage goal listed) the carriers carry at most
  15 clock minutes or until 3 carry, then the campaign switches to `Cannibal Raid Retreat` (`PopulationCampaigns.CannibalsLoaded`), whose 112 cages at home
  ([carry-loot](game/carry-loot.md#32-goals-and-their-target-finders)).
- **Caging**: a victim that leaves its 254 carrier's shoulder into a cage (seen at the next kidnap step, `KidnapGoals`' lift record) is `CharacterCold.Kidnapped` in a cage of
  the carrier's own faction, and a player victim gets "has been kidnapped by F".
- **Prisoner**: `Kidnapped` = held without a sentence: it is never served (no release round), no bail is offered, and getting out is no escape crime. Set only in a cage of the kidnapper's own faction: in another faction's cage (one `canIUseThisBuilding` lets it use, a public barracks') the victim is that faction's prisoner and its goal-211 jailers free it once served, as the original, which has no such hold (#628; a prisoner with a slave state is never served there either, `FUN_1405c9f00`). The cage is locked; rescue is the usual
  lock work, or a lift out of an unlocked cage ([Cages](#cages-beds-and-locks)).
- **Save**: the cage state is the existing `in something` / `in what` (an interior cage's entry, written with its house's interior when the save has none, plus Meitou's keys), and `meitou kidnapped` ([save](formats/save.md)). Carry links are saved and restored
  (`CarrySystem.RestoreLinks`); the goal records, lifts and carries are not, so a loaded carrier chooses again and its town goal cages the body. Hashed only while any exist.
- What happens to the captive next: [Captives](#captives).
- An NPC kidnapping is no crime for witnesses, as in the original (its lift is 68, not `Task_Kidnapping`; [carry-loot](game/carry-loot.md#the-kidnap-victim-flag)),
  but for a sleeper taken from a bed, which the engine lifts through the kidnap roll.
  A carrier whose squad leaves the world lets its victim go where it stands and keeps the link, taking it up again when both are back ([Carrying](#carrying-rescue-and-looting)
  and the save's `carrying` link, `CarrySystem.DropForUnload`). The victim's own platoon splits it off into a squad of its own when it unloads ([split at unload](game/factions-squads-towns.md)), so a bounty carried away from its town stays on the carrier's shoulder. A split-off member made from a save's platoon leaves that record (`SavedMember.Gone`) and is saved with its new platoon, where it is (#622: kept in the old record it loaded only with its home squad).
- Activation of a player-owned empty platoon (**Verified**, `FUN_1404ffad0`: members are made from the template only when the owner has no player flag): it is removed, not filled (`PopulationRoaming.Activate`).
- Activation repair (**Verified**): a platoon's squad made in a player town's open ground by a faction that is not the player's has the members that came up inside walls moved to its place, with a red message "Character <name> of <squad> tried to spawn inside walls!" (**Verified**, `FUN_1404ffad0`: the place's gate code 0, a member alive, up, not in a bed or cage and with its own code above 0, once at the build; Meitou `PopulationRoaming.MoveOutOfPlayerWalls`, for every platoon load: roaming, town-pool and never-made town squads (a saved squad's characters keep their saved places unless `World.RaidGateFix` relocates them), plain colour, told only to the town owner's player, nothing where the codes are unknown). With Fixes "Raids wait outside outer gates" (`World.RaidGateFix`, on by default, [optional-fixes](optional-fixes.md#raids-activate-and-announce-inside-bases)), `PopulationRoaming.EvictFromPlayerBase` relocates non-player stand-ins out of sealed player walls (for phase-0 campaigns or closed gates) and moves phase-0 campaigns out of gated target outposts before spawning members, and `MoveOutOfPlayerWalls` also checks each inside-walls member's town when the squad's code-0 place sits outside the outpost's radius.
  The original's unload test (`ActivePlatoon::unloadCheck` `FUN_1404febd0`, **Verified** by decompile) holds a platoon loaded while a member carries (Character `+0x348`) a player-faction
  character (`+0x380` hand, `HandleManager::isPlayerFaction`), its 4.5 s countdown reset to 4, whatever the zone at the platoon's place (per carrier, not through the leader's zone; Meitou `PopulationRoaming.SquadCarriesPlayer`); with an NPC load it
  unloads as usual.

### Blood smell

`SmellSystem` (serial `SlowWorld`, every 30 ticks; facts: [perception](game/perception.md#blood-smell)): each zone's blood target is its corpses with flies, its
position their centroid ((0, 0) without corpses), an unloaded zone dropped once its target is 0; the value rises 1/60 and falls 1/240 per game second. Corpses get flies 4 game hours after
death while the weather there acts on no one (`BodySystem.Flies`, `CharacterCold.HasFlies`; none in a world without weather). The host draws the effect and plays the sound at them (`CorpseFlies`).
Goal 176 HUNTING_BLOODSMELL is an [engine goal](#engine-goals) (`SmellSystem.BloodHunt`): the same serial step keeps, for each animal-led squad whose leader weighs 176 now
(`AiSystem.WeighsGoal`: its role list in the hour's window), the zone with the best value (own x1, neighbour x0.8, other x0.5) above the leader's ANIMAL_CHARACTER `smell blood`
while the value holds (the squad data's zone, which the original's desire writes; here the serial step writes it and the desire reads it); the desire is 1 for an animal whose
squad keeps a zone, else 0. The chooser weighs it at the package record's tier and weight like any goal and plans `[176]` (list B !26, 60); the start runs the character to the
zone's position (row 176, `SpeedMode.Run`), the step re-aims it as the position moves, and the goal ends as every engine goal does. Only the squad leader has the goal in the
base data, so the members follow it ([perception](game/perception.md#blood-smell)). Engine: every loaded zone is a candidate; a hunter stops within 50; the leader's threshold
stands for the asker's.

### Town duties

The town goals are [engine goals](#engine-goals) of the one chooser (`Kidnap/TownGoals`, act-outs in `Kidnap/TownDutySystem`, serial `SlowWorld` after the kidnapping): an NPC with a
full mind of its own weighs each one its role, slave or race list holds in the hour by the original's desire, finder, tier and weight against all its other goals; no sweep, free
test or cap of their own. The finders run in a serial look on the member's slot turn normally every 15 ticks (every tick, on a server every 4, for a carrier no goal holds, which chooses at once; again after an
act-out ends) and keep their picks by slot (hashed while any); the think reads them. No finder reads a pick, so each slot's look writes only its own picks
and shared state made on first need (a town's fixtures are registered at the first search in it, `FixtureRegistry.RegisterSite`; the lift finders share the
tick's census of downed and reserved bodies, `TownDutySystem.CountBodies`, made through a `SlotFinder`). A single player's look runs serially in slot order; a
server's is a [look round](#server-scaling) ("Look rounds"). A cage search tests the carrier's town candidates before a cage's
occupants and doors (`FixtureRegistry.FindCageAmong`). An act-out walks or lifts with `TaskSource.Goal` tasks on the goal's row, steps only while
its goal holds the member (`DutyGoals.Runs`: a fight, an order, an order on its body or a better goal ends the goal) and ends with `DutyGoals.Done` at the original's end.
An end never drops a carried body, an order's neither (the carry link persists whatever happens to the task, [carry-loot](game/carry-loot.md#lift-and-put-down-timing)). A carrier thinks with
all its goals as anyone ([holding](#engine-goals)), so whoever lifted a body (a lift goal, an arrest, a kidnap, a rescue, a save) takes its carried-body goals from its own lists.
Facts: [ai-tasks](game/ai-tasks.md) "Finders of the jobs", [carry-loot 3.2](game/carry-loot.md#32-goals-and-their-target-finders).
- **Lifts 273 / 223 / 138** (plan `[67, 68, goal]`; the goal row has an empty list A, so the plan ends with the lift and the carried body's goals take the body on). Row 68's and
  223's desire is AI slot 59 (`FUN_14059e1a0`, **Verified**): 0 while carrying, 1.0 for a character target, 0.5 for any other (`DAT_14167e8d8`); the scorer clears a fresh
  candidate's target, so a new 273 or 223 scores 0.5 and the one held 1.0. 273's (slot 60 `FUN_140597f20`, **Verified**) is that, 0 in a current town that is no Town (a nest:
  vfunc `0x268` null; the town builder `FUN_140581770` makes the cut-down class only for TOWN `type` 0, **Verified**), has no gates (`Town::hasGates`,
  `TownExit.HasGates`: a building whose record has `is gateway`, gates and gateway walls alike, [condition 49](game/dialogue.md)) or has its walls locked up (Town slot 96, `LockSystem.TownLockedUp`, a player town's `PlayerTownLockedUp`) for a member of the player's faction. 138's is 1.0, 0 on Hold or while carrying (**Verified**).
  - **273** (finder `FUN_14099c250`): in its home town, the town its occupation holds or a town of its faction (`Ownerships::isMyTown`), the nearest knocked-out character it
    senses within its sight in that town inside its walls (`amInsideTownWalls` > 0: its [gate code](game/pathfinding.md#gate-codes) is a walled region; where the codes are
    unknown, the built-up area: a placed town's radius, a player town's farthest building from its centre), not carried or caged (Meitou: nor in a bed; the original lifts a
    patient, issue 751), not of its faction or an ally.
  - **223** (finder `FUN_14099c110`): a knocked-out, carriable character inside the squad's home building (`SightMap.BuildingOf`), not carried, caged or in a bed, not friendly,
    sensed and within its sight. Engine choice (#4626, as #3443, under **Guards stop passing bodies**): its desire is 0 while the way out (224's, else 274's)
    ends inside that home (`TownGoals.BackInHome`) and no free cage takes the body. With one, the carrier's 224 and 274 are 0, so 112 takes it.
  - **138** (finder `CorpseDisposal.FindCorpse`): a dead non-robot body in a cage of its faction in reach, else the nearest dead uncarried body in sight. The lift takes that cage corpse out (`CarrySystem.BeginPickUp` / `TownDutySystem.StartLift`; an own cage, locked too), so a corpse left in a cage or peeler does not pin the finder on a body the lift then refuses. Engine choice (#2265): standalone 138 has desire 0 while the member has no usable free disposal and weighs no other carried-corpse goal (281, 224, 274), so it does not lift a corpse only to put it down again in a loop.
  - An intruder is taken only once a lift clip starts or it is carried: every member whose finder gives it walks to it and the first in reach lifts it; the others' starts are
    refused. **Observed** for 223 (original 1.0.65, the #1024 save, thralls of `ash dome mob` in their home): three thralls on the body's level converged on it and one lifted it
    1.8 s after the load. A lift with no path to the body, or whose walk is given up blocked past the limit (`CarrySystem.LiftWalkFails`), is a lost walk on the body (ignored 20 s); the walk to it has
    no time limit, as `Task_LiftSomething` times only its clip (`FUN_140354ff0`, **Verified**).
- **Carried body: 112 / 281, 274 / 224, 106, 137**, weighed by the chooser with every other goal (a higher tier first: an urgent 112 or a 224 before 274). Their desires are read
  in the look for the body carried then.
  - **112** (a living body: list B `!99`) / **281** (any body), plan `[1, 108, goal]`: `CageDesire` (`FUN_1405a1140` with `FUN_1405a0f10`, **Verified**: 0.1 with no status town, a nest being one,
    0 while the running package's mission town is another (`SquadTown.MissionTown`: a plain package's is the home town), 0 for an animal, 1.4 police with a bounty-free slave or escapee, 0 friendly, 0.5 dead, 2.0 alive) times the cage finder's 1.0
    with a free cage (`FUN_1408d0d30`: the best free cage of its town candidates, an occupier's occupied town included, not one a squad mate's errand or arrest takes a body to). At the cage it is locked up with
    the usual put-in sentence (108 `Task_PutInSomething` sets none without a bounty, [economy 11.5](game/economy.md#115-bail-and-sentence); not `Kidnapped`, **Verified**
    `FUN_140358670`), with the relation event and the bounty claim. A cage taken or a lost walk (the cage ignored for 20 s, which the cage finder skips: `FUN_1408d0770` asks `FUN_1405b0290`) end the goal with
    the body on the shoulder. **Observed** (#314 save): a Sho-Battai police guard loaded carrying a raider cages it.
    [Guards stop passing bodies](optional-fixes.md#guards-carry-prisoners-past-the-jail) lets returning guards ignore an overlapping outpost here.
  - **274** (plan `[274]`, list A 164) and **224** (plan `[224]`, list A 137): desire 2.0 unless the carrier regards the body as friendly (`FUN_1405a13a0`, **Verified**; no
    town, animal or death test). 274 walks to its town's exit point (`TownExit`: 200 outward from the first gate outside the walls or wall with an interior of its gate set, a player town's last built asked first, the same for every
    carrier, **Verified** `FUN_140927120`), 224 to the point past the home's first door (`AiSystem.LeavePoint`; a home with no door: the exit point of the home building's town, not the
    carrier's, **Verified** `FUN_140335480` with `FUN_1400f6c20`; Meitou `TownDutySystem.HomeTown`, so a home beyond its town's radius has a point too, #2705;
    **Observed**, original 1.0.65 in the harness, twice, in a save the original wrote: a weak player character knocked out by Re_Dev blunt damage on the upper floor of
    the Scraphouse's doorless Ancient Factory, about 640 from the town centre; a Soldierbot guard walked it down the ramp and put it down at the centre of the gateless
    Scraphouse (11189, -13893 and 11190, -13885; Meitou's point 11190, -13888), then went back, and nobody lifted it again (watched 1.1 h and 2.5 h);
    **Observed**, original 1.0.65, #1024 save: the thrall put the body down at 105525, 125662, Meitou's exit point is 105520, 125641). States 164
    INTRUDER_IS_OUTSIDE_GATES (`FUN_140598fa0`) and 137 INTRUDER_IS_OUTSIDE (`FUN_140598ef0`), **Verified**: true with no intruder or a friendly one, false while the asker carries
    it. Both end with the task's own unlink (`FUN_1403356e0` calls `FUN_1405ce1e0`, **Verified**): the body falls where the carrier stands and is not knocked out again
    (**Observed**, original 1.0.65, #1024 save). 224 carries at a walk (`FUN_1403355e0`, **Verified**; `TownDutySystem.CarryOutMode`), 274 at a run (`FUN_140335830`, **Verified**; `MoveStart.ThrowOut`; [force speed](game/pathfinding.md#force-speed)).
    The update (`FUN_1403356e0`, **Verified**) waits while the carrier moves and lets go once the movement reports the walk over (`CharMovement` slot 12 `FUN_14065edb0`:
    no path, or the path followed to its end), wherever it ended; a walk whose path failed (slot 10 `FUN_14065e830`: path state 3) away from its point (`isAtLocation`
    `FUN_1405a2450` for a position: flat squared distance below 144 and |dy| below 20, **Verified** `DAT_1416ad830` / `DAT_141683188`) is the plan step's lost walk
    (`FUN_14050d970`) with no target: the body stays on the shoulder and the carrier chooses again. Meitou `TownDutySystem.StepOut` (`WalkEnd`; engine choice: one that
    failed within 12 lets go at once, the 5 standing minutes not kept).
  - **106** (plan `[1, 99, 106]`): `BedSystem.PutInDesire` (2.0 for a body the carrier would lay in a bed, [carry-loot 3.2](game/carry-loot.md#32-goals-and-their-target-finders))
    times the bed search's (`BedSystem.FindForCarrier`); the bed system walks the carrier and lays the body in (`BedSystem.PutIn`, row 106, `TaskSource.Goal`).
  - **137** (list B 99 a dead body carried; plan `[1, 136, 137]`, else `[67, 68, 138, 137]`): desire 1.0 (slot 43, **Verified**) times the disposal finder's (`FUN_1408d1090`:
    `CorpseDisposal.Find`, skipping one whose operator places other errands hold or whose walk failed, 20 s). A member carrying no corpse does not take it up fresh (its results hold, [finished tests](game/ai-tasks.md#finished-tests)); as the current goal it lifts row 138's first; the plan ends
    with the lift and 137 is weighed again with it on the shoulder. At the disposal the body is fed in (removed with its items, the machine's label floats up). Disposals: the
    player's function-11 machines, the registered towns' placed function-11 buildings and their interiors' (`TownBuilding.Disposals`); chosen by the cage finder's rules (town
    reach, `canIUseThisBuilding`, weight x100 own / home, x1e-5 police in a private building). **Verified** desires and finders: [ai-tasks](game/ai-tasks.md#perma-jobs).
  - With none of them wanted the carrier keeps the body.
- **243 Getting food** (plan `[1, 244, 243]`; a ditch first when 244's room test 82 fails, the planner's 114 and 93): the desire of AI slots 26, 24, 25 ([eating](game/character-stats.md#eating):
  0 outside a town, in another faction's town; the occupied branch; else slot 25: hungry (wanting food, an empty stomach, hunger below 2.5, `FUN_1405c7f70`) with hunger at most 2.4, then
  0 under a threat to it (AI `+0xb0`); with its allies threatened (`+0xb4`) 0.1 below hunger 1.2, else 0; with neither 1.0 while it carries no food (item types 15 and 3, `FUN_1403344c0`);
  wanting food is always true for a slave (state 1) or a player-faction character (`+0x250`), else hunger below 2.1 (`FUN_1405c9d90`). Meitou: `FeedSystem.EatDesire` (the threats
  are the senses' `ThreatToMe` / `ThreatToAllies`; the carried food counts the bag too). An NPC on the ordinary hunger floor 3 wants none; a `malnourished` squad's floor (1 + 1.2 x rand) is below 2.1 on most rolls and the free food refills only an
  empty stomach, so it wants food for part of every cycle: starving raiders occupying a town (`hostile occupy town`, `campaign victory occupy town` list 243) take food from its
  storages and eat it (**Verified**, `FUN_140597d30`, `FUN_1405c9d90`, the free food `FUN_1407ee2d0`, `gamedata_base.txt`). The finder: the nearest store with food of
  the blackboard's target town, else the current one, else the 3 x 3 zone cells round it (a player town's complete storage, else an unlocked container); 244 takes one item, not while a sensed ally
  fights (state 12). A player-faction character's store: [eating](game/character-stats.md#eating). With Fixes
  "Eat from a food store with a full bag" a hungry character's failed room test still starts the run when the store holds a meal, and the bite comes from the store
  ([optional-fixes](optional-fixes.md#full-bags-cannot-eat-from-a-food-store)).
- **131 Looting food** (plan `[1, 284, 131]`, desire 1.0): the same finder, not a container of its own faction (engine reading of the own-shop skip); 284 takes up to 10 units of
  the first record the store lists (`Task_EmptyMachine` with flag 1, `FUN_14033cd10`, **Verified**: one unit per pass while the store holds the record and there is room; the
  record is the first the store's inventory lists, food or not, **Verified** `FUN_140299990`). State 68 is state 66's evaluator (**Verified**,
  `FUN_140610250`): the looter carries the store's output item, never for a container.
- **184 Ditching loot** (desire 2.0, list A `!121`, plan `[1, 93, 184]`; `FUN_14059b040`, [rules](game/ai-tasks.md#arrest-and-prison-rows)): carrying an item stolen for it (state
  121: inventory or worn backpack; none for a lawless faction), the nearest storage (function 2 or 13) of its town within 6517 that takes one (function 2 by its `itemtype limit` and list, function 13
  anything a player could put in, so a town chest takes stolen armour, #1713, what the member wears of it, #3578, and a bag lying in its grid with what it holds, never the worn backpack), where every stolen item that fits goes in. A member with a home building standing in a TOWN-type town reads that building's storages, any owner; else the current town's, owned by its own faction alone (#4836).
  Engine choice: only the stolen items go in, and the stolen mark stays on them.
- **212 Confiscating goods** (plan `[1, 3, 212]`; `AI::findPrisonerWithContraband`): in its own town, the first occupied cage (list order) whose prisoner's inventory holds an item
  stolen for it; at the cage it waits 0.8 s and confiscates as a police looter does ([NPC looting](#carrying-rescue-and-looting)).
- **158 / 283 Shooing** (plan `[161, goal]`, list A `!108`; `AI::findStrangersInMyBuilding`; 283's desire, slot 71, is 1.0 only while the home is private): the stranger the finder of
  states 108 / 141 gives ([Stranger states](game/ai-tasks.md#stranger-states), `AiSystem.Stranger`), passing over one a shoo errand already holds; the member walks at it and sends event 9 every tick (17 to one it regards as an enemy, a disguise counted, or, with its house locked up, to one it does not regard as friendly: `FUN_140335e00`, **Verified**; `TownDutySystem.ShooEventFor`), as the task update fires it every character update (`FUN_14034c7c0`, **Verified**; the dialogue refuses it while the member talks, the data escalates); after 25 game minutes, once the stranger is
  getting away, event 60 and done; over once it is out.
- **216 Ransacking town** (plan `[156, 216]`, `[6, 156, 216]` with no weapon drawn: list B 5; `AI::findRandomBuildingInTown`): one look draws a random standing house (function key 19:
  an interior, no wall, gate or functionality of its own) in the squad's town as the blackboard gives it (the override's mission town, else the running package's; a raid's is its target, a player outpost included),
  else where it stands; an outpost's are the player's complete, standing houses ([216](game/ai-tasks.md#town-goals)); among those the planner gets it into
  (row 156's B list 59 `hasAnOpenDoor` and 90, **Observed**): `DoorPlan.PlansEntry` plans 216 with the exact state 59, so a closed unlocked door is opened (72) or, for a
  character that wants to (`AggressiveTowards`), bashed first (81: `LockSystem.BashForErrand`); a locked door nobody will bash or unlock leaves the building out. A closed gate on
  the route is planned the same way (`LockSystem.GateEntry`, `GatePlan.PlansEntry`). Once that bash ends (the door or gate broken, by the
  raider or a mate, or given up), the run goes on to the building as the plan's next step, 156 (`TownDutySystem.StepRansack`; **Observed**, #1570: on a
  report's save of a player outpost, raiders that broke its inner gate otherwise stood at it, their walk left with no path). It runs into the building and the goal is done once inside (156's update
  `FUN_1403359a0`, **Verified**: it walks at the building and ends only when the character's building is it); a walk whose path failed is a lost walk (20 s). Engine
  choice: a walk followed to its end outside ends the goal too (the original walks on).
- **Arrival at a store, a disposal, a cage or a bed** (rows 244, 284, 93, 92, 136, 108, 99 and state 1 in the plans): `isAtLocation` for a building is
  `AI::isWithinChoppingRange` (`FUN_14059c6d0`, [work distance](game/buildings-production.md#work-distance)): the building's use range, doubled once the character
  stops, at its height; a walk followed to its end out of it is a lost walk (the target ignored 20 s). Meitou `TownDutySystem.AtStore` (a player machine's
  `ProductionSystem.AtMachine`, a container's `FixtureRegistry.AtFixture`), `TownDutySystem.AtDisposal` (`ProductionSystem.AtDisposal`), `FixtureRegistry.AtCage`; the
  planner's state 1 reads the same tests on the last tick's place. The bed's put-in walk is `BedSystem.PutIn`'s own.
- Not goals: the ditch the plan's step 93 asks for (rows 113, 114, 242; `AiMind.DitchRequest`; its store `TownDutySystem.DitchStore`, a function 2 one only,
  [ditching](game/ai-tasks.md#ditching)) is held by that step (`AiSystem.RunsDitchStep`: the AI
  holds its walk and may choose another goal over it, which ends it), and so is the fetch step 92 asks for at row 94's loose item or storage
  (`AiMind.FetchRequest`, `AiSystem.RunsFetchStep`, the `Fetch` errand). A fight interrupts their walk (`TownDutySystem.IsErrandRow`), an order on
  the body ends them.
- Occupiers' **36 / 37** town goals walk to a random complete building of the player town (`AiSystem.OccupiedSpot`, engine choice; the original's 36 scatters round the
  occupied town's centre, [town goals](game/ai-tasks.md#town-goals)), 36 drawing again after every walk.
- Every act-out's walk that ends short (a lift with no path to its body too) is a lost walk (see "Engine goals"), the errand no goal holds (a ditch) marking its store the same way. Engine choices: sight `AggroSystem.OutdoorSight`, arrival 40 (a cage: its `use range` + 15).

## Captives

`Kidnap/CaptiveSystem` (serial `SlowWorld`, right after Kidnap; with the population and the AI). Facts: [ai-tasks, prisoner fate and slave rows](game/ai-tasks.md#prisoner-fate-and-slave-rows),
[ai, prisoner and slaver packages](game/ai.md#prisoner-and-slaver-packages). Each goal is an [engine goal](#engine-goals) (`CaptiveGoals`) of a member with a full mind whose role list (an obeying
slave's: its master's Slave list) or own lists hold it in its hours; its act-out is a job of the worker (`CaptiveJob` with its `Goal` and `Target`), begun by
`IDutyGoal.Start` on the plan's target (refused when the target is gone, no longer fits or is another job's), stepped only while `DutyGoals.Runs`, and done
(`DutyGoals.Done`) at the original's end. Cages are those of the squad's town (`Fixture.Site`) unless said otherwise. A walk to a cage ends within `use range` + 15, or a walk that ended within 200; a
job's walk that ends short of its place is a lost walk ([engine goals](#engine-goals)); its own faction's shut doors are unlocked first. A job gives up after 600 game s (engine).
A job's walk is its own, run as the job's row (`CaptiveSystem.WalksOwn`): one the worker was on when the job started, its AI's or an errand's, is replaced at once, as a
goal taken up ends the plan before it ([precedence](game/ai-tasks.md#precedence)). **Observed** (a local probe's state 0.5 hold, Rebirth, N = 1): the workmasters take their
gather jobs while walking home under 43, and a job that waited on that walk reached its cage only after about 90 of the hold's 110 s.
- **Look**: normally every 30 ticks on its slot's turn, and after its job ends, a serial look (`CaptiveGoals.Look`) keeps for each listed goal its desire and its finder's
  target (the job's while the goal holds the member: the original keeps the running goal's finder hand); the think reads only those picks and its own state; hashed
  while any. The look stays serial, in slot order: its desires and finders write (the kill timer is made at the first read from a shared roll counter, the fate finder remembers its cage and defers the
  occupant's event 10). 277's finder tests a kept list of the loose limbs (`GroundItemView`, made again when `GroundItems.Revision` moves), and a gatherer's cage
  search takes the squads' goal list once (`CaptiveSystem.GatherTarget`). While the member is committed (`TierRungs.CommittedTo`) the look keeps only that goal and those of a tier above its priority, and of an obeyed
  master's Slave list all unless the commitment is above priority 2: committed mode scores no other goal (`FUN_140510ef0`, **Verified**; the urgent job pass
  `FUN_14050e5b0` scores job 187's Slave goals before that return), so no other finder runs: on a fresh pick 139's finder `FUN_1408d0d90` has the occupant say
  event 10 at the picker (**Verified**), which never happens for a seated eater committed to 43. Desires (**Verified**): 135 and 282 1 once the kill timer is due (read first, creating it); 173 and 245 1 while the platoon has at most 3 slaves
  neither down nor held in anything (slot 63, `FUN_14059b940`); 217 in an export town; 188, 192 and 194 0.25 x the platoon's slave list; 218 that only in a
  prison or slave camp the leader stands in (slot 66, `FUN_140597c70`); 167, 183 and 260 1 while carrying nothing at posture 0, once on the job while carrying nothing (slot 61, then 59); 168 the rescue desire;
  278 and 279 their own; the rest 1. Of the rows on the way, 3 is 0 while down and 170 while carrying. The finder's factor is 1 with a target.
  168's plan is `[1, 25, 170, 168]`: 170 needs `!22`, so a slaver first-aids a hurt downed slave and then lifts it (`FirstAidSystem.TreatBeforeLift`; **Verified**, 170's
  list B in `FUN_140319a60`). 260 and 183 find the same fresh captive (`FUN_1408cc110`, `FUN_1408cd630`): in `Patrol map reavers` 183 (weight 1.1) wins, in
  `empire vault prison` the 1.0 tie goes to the later-listed 260 ([pick](game/ai-tasks.md#planner)); both plan 182 (**Verified**, data).
- **Plans** are the planner's. The rows the job carries out are registered: 134; 220; 231; 236; 3; 40; 182, 166 and 181; 170 and 25; 174; 159; 53; 107; 110. Their
  states are asked of `CaptiveGoals` for the target (character, cage, farm, limb; evaluators in [ai-tasks](game/ai-tasks.md#prisoner-fate-and-slave-rows)), the
  at-location test passing at the job's work or within its reach. Mod-held minds take none; a player-faction mind takes its obeyed master's Slave goals and its own lists' types
  on the chooser's rungs (`Ladder.OnRungs`: an animal's race goals, [animals](#animals)), under the engine's empty board.
- **Kill** (135; the desire reads the town and creates its timer first, whatever the worker carries; its plan then draws a weapon, `DrawWeapon`: one in a back or hip slot, else a melee weapon of its inventory put in a free slot, else a person's fists (`CharacterCold.FistsDrawn`); refused only when row 6 cannot run: an animal, or a person swimming or with no working arm): when the kill timer of the town the worker stands in (else its squad's: engine reading) has run out or all the faction's cages there are held; the best occupied cage by the cage finder's weights
  and usable test (`FindCage` in its occupied mode over `CageCandidates`: the worker's status town (a standing nest too), else its faction's nearest, plus its home's; x100 own faction, x100 home building; another faction's cage only when `CanUse` passes), not a robot. At the cage it holds `chop down static` (`CharacterCold.ActionClip`, which the animation system plays for an idle character) and strikes once per
  clip length at 0.55 of it (`CombatSystem.Execute`: the weapon packet landed through armour, no defence, no crime) until the captive dies. Events 10 (on picking) and 11 (each blow).
- **Eat** (139 always; 282 "Dinner time" at the kill rate): same target, weapon sheathed, `eat` held, `MedicalState.BeingEaten` each tick at lerp(2, 0.4, toughness/100) a second
  (limbs severed unless dismemberment is Never; `DeathCause.Eaten` and "{1} has been eaten alive." when nothing is left). Events 52 and 11 every 10 s (engine throttle).
- A captive's death by either resets the town's timer to now + uniform[1, 15) h; the first ask sets it. Timers and jobs are not saved (engine); hashed once any exists.
  **Observed** (headless probe, real data): a cannibal village kills a caged player character within 16 s of work once its timer is due; a fishman lab eats one in about 160 s.
- **Process** (260: an awake non-slave occupant anywhere in the town; 183: first the nearest slave of state 1 or 2 in sight that needs processing, free (walked to with no cage) or caged (its cage, wherever it stands; **Observed**, #1392 save: a Sentinel 267 off in a house processed a player caged in the street in 17 s) (the characters within sight range that the watcher senses, `CharacterFacts.Perceives`, stand in for the sensed list: none before the watcher's first look, and a sneaker on its feet only once its look senses it; not one in a bed, engine choice; **Observed** #759 save: a guard's first think after load took a sneaking escaped slave 480 away and followed her), else an occupant on the worker's floor and in its building within 180 in 3D, whose owner is an ally or none, and that needs processing: an escaped or ex-slave, or a slave not both shaven and looking like one): cages of the worker's faction or an ally,
  not the player's. 3 s of `medic`, then a human captive without worn shackles is cuffed first (182 needs 134 `isChained`, which only 166 Restraining gives, [ai-tasks](game/ai-tasks.md) planner table;
  166 needs 7 `isTargetDown`, which holds for a caged captive. Meitou filters out a loose unshackled slave that is up and abandons loose processing if the target gets up unshackled before it completes. Worn shackles count even with the lock open): it is chained (`CharacterAssembly.Chain`) and becomes a slave of the worker's faction and squad, as `setChainedMode` makes the cuffer the owner, so that squad's medics treat it in its cage. **Observed** (probe, #508 and #509 saves):
  a sold slave caged unshackled was stripped again and again, and Rebirth's caged player slaves that had taken their shackles off were neither re-shackled nor bandaged; now both are chained once and then bandaged. Then the captive's weapons, armour, items and bags (not locked shackles, slave garments or the worker faction's `slave clothing`; weapons and items stay when the worker's faction has `allow slaves weapons`) go to the worker's worn backpack, else its free equipment slots of their type (a bag its free bag slot: it wears the captive's backpack, #1791), else its grid ([ai-tasks](game/ai-tasks.md) row 182; else the ground; engine for the original's
  storage), its faction's `slave clothing` is put on where free, event 35 (37 for a shaven captive), its head is shaven, and it becomes the worker's faction's slave unless it has an owner already (a recaptured escaped slave keeps its owner and master squad); its queued orders and perma-jobs are cleared. Kidnapped player characters are
  processed too, and so are the worker's own faction's people (**Observed** in the original, 1.0.68: a knocked-out Slaver Guard put in a Sho-Battai
  Slave Traders cage became a slave while still of their faction); the Fixes setting "Guards spare their own" (`CaptiveSettings.SpareOwnFaction`,
  off by default) skips an occupant of the worker's faction that is no slave, on 260 and 183 and in the gathering finders (173, 245, 217). **Observed** (probe): a player character caged next to the Slave Farm's Cage Wardens is enslaved about 7 s later. **Observed** in the original
  (1.0.68, #508's save): a player character who gets into an empty Slave Traders cage at Sho-Battai unshackled is processed once by the Slaver Boss
  ("has been enslaved") and left shaven, in slave trousers and in locked `SHACKLES`, and the boss does not come back, as the chaining above does.
- **Gather** (173, 245: while the squad has at most 3 slaves up and uncaged on its slave list, which is its slave members and the slaves of other
  squads that obey it, `CaptiveSystem.SlavesOf`; 217: in a town or outpost, and in one of the player's faction or an anti-slavery one only for its allies): the nearest occupied cage of the gatherer's faction in the 3x3 zone cells round it, of the town it stands in or of any town when it stands in none (173 and 245, **Verified** `FUN_1409fc450`; 217 needs the town) (173,
  245: its faction's, the first in finder order (no distance sort) whose occupant is a woman or of another race, with no test of the occupant being a player character, down or busy; 217: any but the player's). The captive becomes the gatherer's faction's slave (state 1), owned by
  the gatherer's squad, and stays in its own squad. Ordering slaves (174) needs a chained target, so the gatherer restrains an unshackled prisoner first.
  The release clears the hold and opens the cage, and the queued ownership change gives the captive the new master's Slave AI Goals (job 187,
  `AiSystem.ObeyedRoles`), mostly 171 Follow slavemaster or 189 Worker. See [174](game/ai-tasks.md#prisoner-fate-and-slave-rows) for the original's task and message. 217's finder runs at
  the choice with the cage limit 0 (`FUN_1408cc600`, **Verified**): a cage a squad mate works is out, so its job's start asks the squad's claims again
  (`CaptiveSystem.ExportClaimed`) and one squad's gatherers no longer race for one cage from picks looked at on earlier ticks. All three finders
  skip a cage on the gatherer's give-up list (`FUN_1408db510` -> `FUN_1405b0290`, **Verified**), so one whose walk was lost waits out its 20 s
  instead of being picked again next tick (#1383). Player captives are gathered too: 173's finder excludes player-owned cages, not player occupants
  (`FUN_1408db680` -> `FUN_1408db510`, **Observed**, 1.0.68 decompile); so do 217's finder (`FUN_1408cc600`) and the prisoner gathering package's
  start test (`FUN_140290b70`), which read the player flag of the cage's owner only (**Verified**, 1.0.68 decompile). 217 is in the `Slaver caravan`
  template's packages (base data: `hang out in a bar with slave gathering`, `Slaver deliver to work camp`), the gathering that ships a town's caged
  slaves to a work camp (#2954).
  **Observed** (a local probe's hold, Rebirth, 2026-11-09): the original's gathered slaves keep their squads all hour (Pao 40, Mu 44).
  **Observed** (probe): the Slave Farm's workmasters take the caged slaves out by day; at night their slaves' 172 puts them back.
- **Deliver** (192, the squad leader under a shipping package): its plan's 53 is the travel task (`TownTravel.StepGoal`, [town goals](game/ai-tasks.md#town-goals)): to the squad's town (the shipping package's mission town: the nearest slave camp, or for signal 28 a nearer TOWN with slave pens, [packages](game/ai.md#prisoner-and-slaver-packages)) by its waypoint at the functor's pace, done once state 36 holds; a walk with no path to the town is a lost walk. **Sell** (194,
  or 218 in a prison or slave camp): the finder (`FUN_1408ca950`, **Verified**) picks at random a slave pen (a house of designation 10 in the 3x3 zone cells round the
  leader, of the town it stands in, not ignored, of its faction or one it may use, `FUN_1408ca5d0`) and takes its owner squad's effective leader; none, the goal is
  unwanted. The leader walks up and says event 39 SLAVE_DELIVERY (row 159); the job ends once its dialogue is free. The base data answers it (`slave delivery`, package
  `slaver guard MAIN`), and its line's DA 24 hands the slaves over ([dialogue](game/dialogue.md#effects)): no squad change, no cage. **Observed** (probe, Slave Hunters
  at Stone Camp): the receiver's line ran DA 24 and the slave's master became the pen keeper's squad. A captive the carriers cage first (112) takes the cage's
  owner (`FUN_140330600`; Meitou's master is the resident squad of the cage's building, `FixtureRegistry.CageMaster`; with none the caging changes nothing), so 194 hands over
  only the rest. **Observed** (same run): 3 of 4 changed hands by caging; the 4th, in a cage whose building had no loaded squad, by DA 24.
- **Get in the cage** (172, a Slave AI Goal): a slave not held walks to the nearest free cage of its owner's faction in the 3x3 zone cells round it, in any town, and gets in. A player's slave goes there, and to the workplaces of 189 / 190, at its own speed setting (`MoveStart.OwnOr`, [force speed](game/pathfinding.md#force-speed)).
  Every cage job (172, the gatherers, the fate goals, the liberators) walks onto the cage's floor and is at the cage only on its level: row 107's
  `isAtLocation` for a building is `AI::isWithinChoppingRange` (`FUN_14059c6d0`, **Verified**: flat distance and the same floor), and `Task_UseCage`'s
  start (`FUN_140358040`, **Verified**) teleports the character in wherever it stands, so a flat test put a slave under an upper-storey cage into it.
  Meitou's level (`FixtureRegistry.OnCageFloor`, engine stand-in for the floor number, shared by every cage test) is within 15 (45 for a cage outside
  any building) of the floor under the cage's use node nearest the worker (`FixtureRegistry.FloorMarker`), not of the cage's origin: rebirth's Storm House cages stand 17 to 19 over their floor (**Observed**, #1383).
  A cage a squad mate works on or the slave ignores is passed over; another squad's work does not count (172 and 245, `FUN_1408db510` with limit 0 on the squad's own
  blackboard, `FUN_1402690e0`, **Verified**).
  A job on a body lying free (167, 168, processing a loose slave, eating a body) does the same: it walks onto the floor the body lies on and is at it only there (`CaptiveSystem.AtBody`,
  `WalkToBody`): their rows reach a character through `isAtLocation`, `AI::isWithinChoppingRange` (`FUN_14059c6d0`, **Verified**: the flat distance and the same floor, or heights close enough), #4564.
- **Packages** (`PackageClass` 8 to 11, rules in `AiSystem.Captives.cs` as the facts): cannibal retreat (1, 25; it ends when the effective leader's status town is of the squad's faction, so a wiped
  squad keeps it), cannibals at home (27), prisoner gathering (10, 24), slave shipping (11, 28); the cannibal patrol (4) does not start while the town's cages
  are full. A squad's slaves are its live slave members in slave state 1 (engine reading of the platoon's slave list).
- **Capture** (167, `CaptiveSystem.Capture.cs`; facts: [slave work, shout and capture](game/ai-tasks.md#slave-work-shout-and-capture)): started by a standing (posture 0) capturer with one working arm (the lift needs the left); the nearest (3D) downed, uncarried, uncaged character on its sensed list that is
  not of the capturer's side (engine reading of the sensed-class masks; the entries not tagged ally, then whoever within sight the capped block lacks that passes `SightMap.Sees`: `CharacterFacts.Perceives`, shared with the medic finder; so none in another building unless either stands on top; 168's carry the same, its mask excluding imprisoned instead of ally), no slave (state 1), not law enforcement, trader or diplomat (an escaped slave still in its shackles is taken, #3576). The capturer walks to it, strips the `hip` and
  `back` items into its inventory (0.8 s of `medic`), cuffs it (10 s, engine choice; locked stock `SHACKLES` put on, what it wore in that slot goes to its inventory; event 37); the cuff makes it a slave (state 1) of the capturer's faction obeying its squad (`CaptiveSystem.Chain`, the original's `setChainedMode`, [slave work](game/ai-tasks.md#slave-work-shout-and-capture); the original's owner is the cuffer character). Neither 167 nor 168 needs a cage. **Carry** (168): a downed slave owned by the carrier's faction, the fresh captive included, is treated when it needs it (row 25) and lifted (row 170, `TaskSource.Goal`); the lift ends the goal (its desire is 0 while carrying), and the carrier's own goals take the slave on: 112 cages it, 141 follows the leader with it. 168 runs not on Hold (the raw bit, even sneaking: its desire is the rescue one, [goals](game/carry-loot.md#32-goals-and-their-target-finders)). A capture's caged target that got up is beaten down first (196, an armed capturer: a `chop down static` blow per clip, `CombatSystem.Execute`), any other is given up; a carry is given up once its slave is no longer down (knocked out or crawling out of combat, `CarrySystem.CanBeLifted`), unless a treatment of it runs (`CaptiveSystem.GotUp`), so the carrier does not trail a slave that walks off. A job that gives up leaves no wait on its target (no captive finder reads a give-up list). **Observed** (probe, Rebirth, real data): a downed character of the player's faction
  beside the garrison leader is stripped, shackled, carried to a cage and enslaved by the Cage Wardens in about 1250 ticks; its squad then remembers the capturer as captor. **Observed** (probe, Stoat, real data): the Slave Traders cuff a downed player character, cage it in a cage of the slave shop and enslave it in about 500 ticks.
- **Liberate** (276): the first cage in the fixture registry's order within the 3 x 3 zone cells round the worker, of its status town (any town's with none), of no faction or one
  neither its own nor allied, not on its path-impossible list, holding a live occupant that is not its enemy, that its squad does not hate and that no squad mate
  works (another squad's liberator may head for it too; [finder](game/ai-tasks.md)). At the cage `FixtureRegistry.Release` at once (`Task_ReleasePrisoner`
  frees the prisoner in its start, `FUN_1403570a0`, and its update ends the task, `FUN_140337c90`, **Verified**; no crime is booked for an NPC liberator).
- **Eating on the ground** (230 / 233, `CaptiveJobKind.EatBody`; also from the member's own lists): the nearest body within sight that
  the finder takes; the eater walks to it and eats it as a caged meal is eaten (`eat`, event 52, `MedicalState.BeingEaten`, which can kill a living one). The eat action has no dead test (`FUN_140353c50`, `FUN_1404356f0`, `FUN_140650370`, **Verified**): a corpse is bitten the
  same way until no part is left to eat and the passes run out (more than 5), when the original destroys the character with the reason "eaten" (`FUN_140799af0`); Meitou removes the corpse at once (`CaptiveSystem.StepEatBody`, as the body system removes a decayed one). A living one eaten away is not removed but left dead (**not modelled**). A meal that
  gets up (not a robot; the bite wakes one playing dead) is bitten once more, then the job ends and the eater is ordered 35 Running away on it, its queue cleared
  ([order givers](game/ai-tasks.md#order-givers); `CaptiveSystem.RunFrom`, given after the job loop): `FleeSystem` owns 35, runs it as `Task_Runaway` (from the sensed
  enemies, then hops) and drops it once its list A holds (no melee threat, no enemy sensed).
- **Fogman worship** (237 / 236, `CaptiveJobKind.Worship`): in the town nearest it (a standing nest counts, nest markers do not), the first cage whose occupant is being eaten (a running Eat job); within 60 it faces the cage,
  plays `bowing` and barks event 53 every 3-14 game s; ends once the cage is empty or the job grows old (the original runs on while the cage stands).
- **Dogs' limb play** (race goals 277-279): 277 sends an animal with an empty mouth (an adult only when its stomach is empty and hunger at most 2.75) to the nearest limb within
  200, which the pick-up takes into its mouth; 278 (a mouthful, not a player squad's adult over 0.95) sprints in random 1000-1400 legs while it holds it; 279 (any NPC animal, a player
  squad's only under 0.95) runs after the first allied animal in sight with something in its mouth. Engine: the play's first leg is random too. With Fixes "Player dogs play near their squad and obey Hold" (`World.DogPlayLeashFix`, on by default) a player's dog plays in legs of 80-180 round its nearest squad mate and does none of the three on Hold: [Dogs run off with limbs](optional-fixes.md#dogs-run-off-with-limbs-3726-3935). An NPC's 277 is the pick-up (row 3, `TaskSource.Goal`), done once it ends.
  A player's dog holding a limb so leaves its Bodyguard and Staying close jobs until it eats the limb ([mouth](game/character-stats.md)): the Bonedog race lists 278 urgent at
  weight 1.4 (0.42 for a player dog of 0.4-0.95), the chooser weighs every urgent goal before the job list (`chooseGoal` `FUN_140510ef0`, **Verified**), and Protect allies for a
  charge more than 32 away is near 0 (its distance weighing, [precedence](game/ai-tasks.md#precedence)); only an attack on the dog itself (32 Self preservation, 0.7 to 1) beats it
  (**Observed**, headless probe of a feedback report's save: the dog sprinted off with a limb while its charge was knocked out 220 away, #1593).
  An NPC squad's bonedog (such as `Bounty hunters wandering between towns`, spawned at age 0.7-0.9 under `Wandering from town to town`, whose `141 Follow leader` is non-urgent at weight 1 and desire 0.5)
  likewise falls behind its travelling squad to fetch and play with limbs (urgent 277/278; 277's hunger gate starts only above age 0.9) and to eat corpses in sight (non-urgent 230 at weight 1 and desire 1 with no hunger check, beating 141's 0.5; **Verified**, merged base data and decompiled desires; **Observed**, headless probe of a feedback save where the dog ate a corpse 5536 behind its leader, #1958).
- **Food on the ground** (259, a player-faction animal's own goal, [eating](game/character-stats.md#eating)): AI slot 25's desire, the nearest free food within 100, then 277's
  pick-up of it, marked fetched to eat (`CharacterCold.FetchingFood`), done once it ends. Meitou also offers a player animal a severed limb when no food lies near
  (`World.AnimalsEatLimbs`, [eating](game/character-stats.md#eating)).
- **Crop raiding** (232, `CaptiveJobKind.EatCrops`): in a player town whose faction its own does not coexist with (no relation is read, so the raptors, neutral at 0,
  eat too; `CaptiveSystem.EatsCropsOf`; between two human factions only a hostile one's, engine choice), a random farm with food; at it, `eat`, crime
  14 each tick, one plant per game second (`ProductionSystem.EatCrop`). Only player towns' farms are eaten.
- **Escapes** (`EscapeGoals`, [engine goals](#engine-goals), facts: [ai-tasks](game/ai-tasks.md)): 256 Get out of cage (`[256]`, only while its cage's lock is
  not effectively locked), 207 Escape cage (`[207]`) and 202 Escaping (tier 3), chosen by the chooser, in a cage too ([caged](#engine-goals)). 202's plan
  is the planner's: its own shackles picked (201) or cut with a tool (185) in place (the shackle job), taken off (219, destroyed as the
  original's), then out of the cage (133, 207 or 256, `FixtureRegistry.GetOut` / `GetOutLegit`), a locked one picked (76, skill 166) or cut with a tool (285) where it stands first
  (the lock system's cage pick or forced lock; 70 `isObjectMine` of the cage as a warden reads it, so 78 Unlocking door opens no other's cage). **Observed** (probe, #1716's save): a
  caged City Hero (lockpicking 45) whose shackles the probe opened takes them off, picks its level-27 cage lock, escapes, and is recaught and shackled again, leaving no shackles behind. The act-out
  works the plan's front row and is done when that work ends; 202 is planned afresh at each think and dropped once neither chained nor caged. A cage that stays
  shut refuses the start. Act-outs are hashed while any.
- **Shout** (188): a worker with slaves of its squad's list up and uncaged says event 38 at a random one, walks to it and stands within 40, following it
  when it moves on; it says the event again at each of its think turns until its worker speaks (the task fires it only at its start and ends once the dialogue is free, `FUN_14034c5a0` / `FUN_14034c7c0`, **Verified**, so the next plan, an AI update later, fires it again) (`DialogueSystem.Engages`; the row's B list
  `isDialogDelivered` is read differently, [ai-tasks](game/ai-tasks.md)), and the chooser then picks a slave again with no pause. A worker with no
  event-38 line, or with the event lines off, never speaks: it shouts on while 188 holds it, as the original restarts 159 at every plan, and its job
  ends when the slave goes or the chooser takes another goal. Captive jobs have no timer and leave no wait on their target: the original's give-up list
  (AI task system `+0x218`, 20 s) is written only by lost walks (`FUN_140796ed0`; Meitou `DutyGoals.LostWalk`), and the capture, carry, shout and watch
  finders (`FUN_1408cdd00`, `FUN_1408cdf50`, `FUN_1408cd940`, `FUN_1408cd630`) read only the squad's claims (`FUN_1402690e0`), **Verified**.
- **Work** (189, 190; `AiBehaviour.Work` in the AI, not a job: it competes by score like any goal): a worker of a town with a mine, research bench, refinery or crafting bench (BuildingFunction 1, 3, 4,
  10) walks to a random one (a pick of the character and `AiMind.WorkEpoch`, kept while it works there; 189 only one it can run, `AiSystem.RealWork`: a mine,
  or a machine running there with its inputs, [ai-tasks](game/ai-tasks.md#slave-work-shout-and-capture); each holds one of the workplace's
  `max operators` slots, `AiMind.WorkPost`) to within its functionality's `use range` of its position, or twice that once stopped (30 without one; `AiSystem.AtWork`, [work distance](game/buildings-production.md#work-distance)), faces it and plays its functionality's clip (`stonemine` by default) as
  `ActionClip` and operates the building's town machine ([NPC town machines](game/buildings-production.md#npc-town-machines)); the worker takes the building's `hunger rate` (`AiMind.WorkHungerRate`). **Observed** (probe, Rebirth, real data): 35 workers, slaves among them, stand at the mines of the Holy Nation's towns by day.
- **Obedient Slave** (187, [facts](game/ai-tasks.md#slave-work-shout-and-capture)): an AI slave holds the job in effect (`AiSystem.ObeyedRoles`: state 1, not sneaking, the jobs switch on, not `ObedienceLost`), and the chooser's job passes score the Slave role list of the squad it obeys, `CharacterCold.SlaveMaster` (after a load, the squad of the owner character its `slaver` handle names, [save](formats/save.md)), priorities 1 to 3, before its own tiers: the urgent pass with the second list, the full pass after the list and implicit jobs (`TierRungs.PickJobPass`, also first in a caged or pre-empted choice); its own role's list is weighed only when none plans, whether the master squad is another or its own. The engine's sweeps read the Slave list as the list it plans with, for its captive goals too (so a slave whose own package lists Slave get in Cage all day goes to its cage only in its master's hours).
  **A player character** has the job in its list (`Kidnap/ObedientSlave.cs`): `FixtureRegistry.SetSlave` (every route to slave state 1: sale, arrest, processing, a cage, a delivery) destroys its jobs and order
  queue and adds the job toward the master squad's leader (`CharacterCold.SlaveMaster`; handing a slave to another master resets it, engine choice), and removes it when the state leaves 1 (freed, escaped, bail).
  While it holds the job (`ObedientSlave.HasJob`), is a slave and does not sneak, its player-faction mind obeys as an NPC slave does: `ObeyedRoles` names the master squad's Slave list, the job passes
  score it (no job source answers for 187), and the winner is acted out on the NPC's path (`AiSystem.ActChosen`): **171** follows the owner (the follower sets its sneaking from the leader's every update, **Verified**, so a following
  slave cannot sneak away), **189 / 190** work the town the slave itself stands in (its status town)
  (`AiMind.WorkTown`, stamped by the schedule; the operator slot claimed on the cadence, `AiSystem.ClaimSlaveWork`; production by the AI's workers' pass and the planner, 89 held false),
  **172** is the captive goals' cage walk, **41** / **143** the AI's combat goals, **35** the run with the player-faction vetoes (`AiSystem.PlayerSideRunDesire`; `FleeSystem` runs it as an NPC's goal 35, no faction test, and an order ends it with the goal), **14** stands. An order beats
  it (step 1) and it beats Self preservation and the other goals; the Jobs switch off stops it (as any job). Its senses side with the master (`CharacterFacts.RegardsEnemy`, [sense tags](game/perception.md#sense-tags-who-is-an-enemy)):
  never the master's faction, nor anyone the master calls friendly; chained, the master's side never picks it as a fight target (`TargetScore.SparesSlave`).
  `SlaveMaster` is runtime only, so after a load the master comes back from the save's `slaver` handle or the job's saved handle (a character, `CaptiveSystem.RestoreSlavers`), else the slave obeys nobody; 41's finder and the senses read it.
- **Eaten**: a meal still awake gains toughness XP (`XpService.Continuous`, amount 10). **Process** (183) re-processes a slave of an allied owner that is not shaven or does not look like one (`CaptiveSystem.LooksLikeASlave`: the watcher's
  faction's slave clothing or garments on torso and legs, locked shackles or a locked torso piece on a shaven head), or an escaped or ex-slave (state 2, 3).
- **Status lines**: a slave, escaped slave or ex-slave selected shows the bounty panel with its status rows ("Slave" / "Escaped slave" / "Ex-slave" and the owner's text, the player-character hints) in its tooltip, ahead of the
  bounty rows (`CharacterSnapshot.Slave`, `TooltipRuntime.SlaveRows`; [ui-screens, information panel](game/ui-screens.md#4-hud-mainbargui)). The tooltip's "Looks like a slave", "Situation" and "Time remaining" rows are not built.
- **Squad memory**: a caged captive's squad remembers the captor (5, through `FactionDeeds.CagedHook`), a freed prisoner's squad the liberator (3 and TEMP ALLY, event 13), a sold slave's squad the customer
  (5), a bought one's the buyer (3).
- **Shipping off screen**: the shipping squads are town roaming squads and homeless spawns (base data), so the original despawns them as they leave (Faithful). A kept stand-in
  (`KeepRoamers`) whose package is a shipping one (TRAVEL_TARGET, [ai](game/ai.md#unknowns)) with a living slave goes on at 25 to the town its package chose (none chosen: the
  loaded package's rule, `SlaveShipping.Town`: the nearest slave camp not hostile to it, or for signal 28 a nearer TOWN with slave pens) and stays there, the original's TRAVEL_TARGET rule ([off-screen world](game/factions-squads-towns.md#off-screen-world)); the handover
  waits for it to load (`PopulationSystem.ShippingCamp`); a save's travelling platoon not made yet ships too, its slaves read from the save (slave role, `slavestate` 1), to the nearest
  such camp (the save's mission town is not read). Not
  shipped off screen: wild ones (a save's homeless platoons and the squads `KeepWild` keeps), which their sector makes again where they stood, so they stay there as other wild squads.
- Not built: short-term tag 6 of the strip. Town workers run real machines:
  [NPC town machines](game/buildings-production.md#npc-town-machines).

### Infrastructure maintenance

**Engine** (not in the original; `InfrastructureMaintenance` in `Construction/`). Dedicated servers maintain NPC infrastructure and clean up
abandoned holdings according to `ServerScaling`:
- **NPC town gates** (`--npc-gate-repair`, default `24` game hours, `0` disables): broken or damaged static-town gate fixtures repair once that
  many game hours pass since first observation, unless currently being bashed.
- **NPC doors** (`--npc-door-repair`, default `on`): destroyed or damaged non-gate static-town doors repair once each game day when crossing 03:00,
  unless currently being bashed.
- **NPC buildings** (`--npc-building-repair`, default `24` game hours to full, `0` disables): damaged or destroyed NPC-owned `BuildSite`s, houses
  sold back half rebuilt (and non-ruined static-town buildings with `BuildingConditions` between `0` and `1`) repair gradually while no living
  character is in combat within 60 m (600 world units) and nobody is bashing them.
- **NPC turrets** (`--npc-turret-repair`, default `48` game hours, `0` disables): broken NPC-owned turret `BuildSite`s repair after that many
  game hours while out of combat. Static `TownBuilding` turrets have no damage or broken state.
- **Abandoned city houses** (`--abandoned-house-reclaim`, default `14` real days, `0` disables): player-owned houses in towns no human faction owns
  are reclaimed via `HouseReclaims` once the owning clan has been offline for at least that many real days (`LastOnlineUtc > 0`; unknown times are
  skipped). Looked for once a real minute, through the houses only while some clan is past the limit.
- **Abandoned solo buildings** (`--abandoned-building-dismantle`, default `7` real days, `0` disables): player-built buildings owned by a
  solo faction (`HumanMembersOf == 1`, including offline bindings) with no active permanent treaty ally or coalition mate (`SideOf`) are
  automatically dismantled once inactive for at least that many real days (`LastOnlineUtc > 0`). Refunded ingredients go into the faction's
  claimable `DismantleStash` and players are notified on login. Looked for once a real minute.
- **Empty outposts** (`--remove-empty-outposts`, default `on`): non-twin, non-hibernated player outposts with no meaningful or occupied sites are
  removed, clearing `BuildSite.Town` on any leftover temporary camp items so they continue normal expiry. Partially built structures
  (`Progress > 0` or `Deliverable > 0`), ruins, active upgrades/dismantles, completed non-camp buildings and unexpired non-camp plans keep their
  outpost alive. Looked for when a building has changed (`BuildingRegistry.Revision`), else once a real minute.

## Buildings

**Engine**. Multiplayer servers expire standalone camping structures (`building category` `CAMPING`), standalone furniture (`is interior furniture` or
`is exterior furniture` with no parent building, wall parent or outpost, and not `creates player town` or `links together`) and empty build plans
after 72 in-game hours, once vacant (containers expire regardless of contents; disabled in co-op). Furniture or camp items inside a building or outpost do not expire.
Any progress or material delivery protects a non-furniture partial build indefinitely; upgrades and dismantling are excluded.
A dissolved clan's player-built ruins remain claimable for 72 real hours before removal starts, one root site per real second, children first.
Claiming cancels ruin removal. Leased, carried, hibernated and occupied sites wait. Wall pieces follow their root. No refund. Deadlines start on
first observation, including older saves; real-time ruin deadlines run through pauses and downtime, while in-game hour deadlines advance with
`World.GameHours`. Both building inspectors show the countdown, the build window warns for expiring blueprints and standalone ghosts, and container
inventory windows display a decay warning banner with the remaining countdown. GAMESTATE_BUILDING stores real-time Unix seconds in
`meitou site expiry` (also reads `meitou campfire expiry`) and in-game hours (`double` `"R"`) in `meitou site expiry hours`. BuildingSnapshot sends
`ExpiryUnixSeconds` (protocol 120) and `ExpiryGameHours` (protocol 134).
**Observed** in `SiteDeadlines`. Each expiry pass merges changed sites, elapsed deadlines and retries in registry order.
Unfinished plans with mutable material slots and blocked removals stay on the retry list. A roster change or lost history rebuilds the timers.
**Observed** in `BuildingRegistry.TakeWork`. The construction reset visits sites that took work and broken attachments waiting for their wall.
**Verified** by reading BUILDING headers in `gamedata.base` and `rebirth.mod`: Campfire is `16848-nodes_otto1.mod`, Camp Bed is `16845-nodes_otto1.mod`.

Player construction contract (Faithful UI). Facts: [construction](game/buildings-production.md#construction),
[placement](game/buildings-production.md#placement), [build menu](game/buildings-production.md#build-menu),
[build tasks](game/ai-tasks.md#build-tasks), [save keys](formats/zones.md#placement-keys). Outposts have no
residents in the original ([the outpost](game/buildings-production.md#placement)) and are on the [map](game/ui-screens.md#map); raids on them: [campaigns](#off-screen-tier). Not built: the door x3 rule ("Wall termites" is disabled in the original).
Damage: wall smashing (`CombatSystem.StrikeWall` via `LockSystem`) and door bashing (`LockSystem.Strike`,
[repair](game/buildings-production.md#work-distance)). Production, power and research: [Production](#production).

**Shared types** (stubs f4cb78c, filled by the simulation track):
- `Meitou.Data/Gameplay/Construction/BuildingBuildData.cs`: `BuildingBuildData.From/LoadAll` (build fields, material
  entries), `MaterialCost`, `Target` (sum of required), `Rate` (`build speed mult` / (1200/11)), `EstimatedHours(buildSpeed)`
  (the build window's estimate, **Verified** algebra: materials / (`build speed mult` x CONSTANTS `build speed` x option)).
- `.../ResearchGate.cs`: `StartResearch(db, start)` (the start-off's `research`, or the default start research when it lists none),
  `Unlocked(db, completed)` (union of `enable buildings`, BUILDING targets only), `DefaultStartId`.
- `.../PlacementRules.cs`: `PlacementFailure` (one value per original message), `PlacementTown`,
  `TownBlock(BuildingBuildData, Vector2 at, IReadOnlyList<PlacementTown>, string playerFactionId)`, `Message(PlacementFailure)`
  (the original's texts; `InvalidFloor` is "Invalid placing floor number." because the rest of that text is not in the
  docs, `NotAvailable` is the engine's "That building is not available yet.", `HouseOnBuilding` its "Can't build a house on another building."),
  `IsHouse`.
- `Meitou.Simulation/Construction/ConstructionCommands.cs`: `PlannedBuilding(Record, Position, Rotation, Floor, Parent)`;
  `PlaceBuildings(Plans)` (Confirm), `BuildOrder(Characters, Site, Repair)` (orders 2/95), `DismantleOrder(Characters, Site)`
  (96), `ConfirmDismantle(Site)` (the selection panel's Dismantle: the player's site at once, its furniture destroyed, refused while a non-furniture building stands in it;
  [selected building](game/ui-screens.md#selected-building)), `CancelSite(Site)` (engine: only a site with nothing delivered), `PauseSite(Site, Paused)`, `UpgradeSite(Site)` / `DowngradeSite(Site)`
  ([upgrades](game/buildings-production.md#upgrades)), `SetBuildingPublic(Building, Public)` (a site's `Public`, else an owned town building's
  flag in `World.Fixtures`), `RenameSite(Site, Name)` (engine: the player's own player-built site's `CustomName`, trimmed, control characters
  dropped, at most 40 characters, blank clears it; hashed, on `BuildingSnapshot.CustomName`). Sites are named by instance id.
- `.../ConstructionSnapshot.cs` + `WorldSnapshot`: `Buildings` (`BuildingSnapshot`: `Id`, `Record`, `Position` absolute,
  `Rotation`, `Floor`, `Parent`, `Owner` faction index, `Progress`/`Target` in material units, `Materials` (item,
  required, delivered), `Complete`, `Paused`, `Dismantling`, `Public`, `TownName`), `BuildingsRevision`, `UnlockedBuildings`.

**Simulation state.** `World.Buildings` (`Construction.BuildingRegistry`, sites as `BuildSite`): player-built sites in
creation order, by id, holding the snapshot's fields plus rate, builder counter and the destroyed flags. Owned town houses needing repair also register, with `LevelPlacement` and a zone-qualified id; completed restored houses stay registered for their scene overlay. Ids `<n>-zone<X>.<Y>-INGAME`, n from a per-zone counter (hashed) that starts above every such id
in the loaded save (generated interiors share the pattern; `Reserve(id)`); a number whose id a site holds or the zone's level building list
holds with a target (`LevelBuildingIds`, asked live so level-editor buildings count; 106 such level ids) is skipped. Engine choice: the id is
issued at placement from a counter of player sites, where the original issues it at the zone's next save from the zone container's counter, which
every record of every zone save and unload advances ([id rule](formats/zones.md#containers-and-ids)). `World.Research` (`Construction.ResearchState`): completed RESEARCH ids and the
`Unlocked` set (replaced, never changed in place). A new game completes the start-off's `research`, or the default start research
(`ResearchGate.DefaultStartId`, [build menu](game/buildings-production.md#build-menu)) when it lists none
(`PopulationSystem.StartPlayer`); a load takes the save's. Research benches change it ([Production](#production), which says when it is hashed).

**Town-house repairs.** `FixtureRegistry` registers an owned damaged/incomplete house on purchase or town activation.
Buying a ruin leaves it destroyed; an explicit Repair order from an able selected player character starts rebuilding,
applying the [ruin transition](game/buildings-production.md#construction-tick) once and restoring doors and indoor sight.
Build, DeliverMaterials and FetchMaterials use the same work and resource rules as new construction. Shift also adds
Engineer (125), which resumes available work after supplies arrive; a direct order stops when no source exists.
Jobs retain their queue priority and switch. Queued orders ([order queue](formats/save.md#order-queue)), persistent jobs and the house's progress,
delivered materials and ownership are ([save](formats/save.md#zone-files)). Normal damage to a complete house needs no materials.
Town houses cannot be dismantled, cancelled or upgraded through this seam. The original town and instance remain unchanged.
Building inside one names the level instance as parent (as any owned town building; build mode's floor is the level one), refused while it is being repaired.
**Verified** implementation coverage: `HouseRepairTests` and `HouseRepairUiTests` (both UI modes, original Storm House data).

**Outposts.** `World.Buildings.Towns` (`PlayerTown`: `Number` 1.., `Name`, `Position`, `Owner`, `Public`; removed with its last building, and on loading a save of Meitou that left it without one (#4840); renamed and ticked public by the [town panel](game/ui-screens.md#town-panel)) and
`BuildSite.Town` (a number, 0 none). `PlaceBuildings` gives each new site its town by the
[outpost rule](game/buildings-production.md#placement): the parent's (none in a level town's building); else the nearest player town within 5000 (X/Z);
else the town of the nearest player site within 2500; else a `creates player town` non-wall makes "Your Outpost" at its
position, and every player site whose nearest town (level towns and outposts) within 8000 is it moves in. After the
batch, `links together` sites still without a town take the batch's last player town, else the nearest town within 16000
of their mean, else a new outpost there; a level town of another faction leaves them without one (engine:
`BuildSite.Town` names player towns only). After each placement, removal and load the town's `Position` and `Override`
radius are [reassessed](game/buildings-production.md#placement) (`PlayerTown.Radius`, what campaigns, the AI's current town and
dialogue use). Hashed (towns, and `Town` when set) only once there is one.
Every placement refits every outpost, so one whose centre and zone meshes in reach are unchanged keeps its last snap (`TownSnapMemo`), and the members of
all are grouped in one pass (`TownMembers`); **Engine**, the results are the same.

**ConstructionSystem** (`StandardParts.Construction`, in `All`; `StandardSystemSet.Construction`) runs after Carry, before
Combat; all of it is serial. `ConstructionSettings`: `BuildingSpeed` (the option, 1), `Footprint` (record -> radius,
optional), `EdgeGap` (site, point -> gap to its footprint hull; the host's).
- `Inputs`: `PlaceBuildings` re-checks only the data half (a BUILDING, unlocked, `TownBlock`, a parent no other human faction owns); a failing plan is dropped
  with `World.Post(Message)`. A total of 0 completes at once, so a free building is complete from the first snapshot.
  `BuildOrder` (player characters, awake, not carried or caged, with a working arm: row 2 needs state 38 `hasOneWorkingArm`, **Observed**, and the engineer job likewise; Build and Repair alike work a site that `NeedsWork`:
  unfinished, or complete with progress below its target, the original's damage) and `DismantleOrder` set the
  `CharacterTask`s `Build` / `Dismantle` and `CharacterCold.BuildSite`
  (the selection when the list is empty). Dismantling is refused, by the builder's bark when the order starts, with the original's texts while a site stands in the
  site ("I have to dismantle the furniture first." for interior furniture and nodes, else "I have to unmount the
  buildings first."). `CancelSite` removes an incomplete site with nothing delivered, else posts "Dismantle it to get the
  materials back."; `PauseSite` sets `Paused` (only the auto-job skips it). Cancel, pause, dismantle and rename act only on a site of the giving
  seat's faction, the host's seat too. `PlaceBuildings`, `CancelSite`, `ConfirmDismantle` and `PauseSite`
  also apply while paused (`ApplyPausedInterfaceCommands`).
- `Schedule`: a worker walks to the site like a medic to a patient (goal = site XZ, free speed, asked again after a wait
  when the path failed). A builder starting on a stalled site it carries nothing for starts as *FetchMaterials* when `Source`
  finds one (`FetchFirst`), as the original's row 2 plan starts with 247 at the 115 finder's source
  ([material delivery](game/buildings-production.md#material-delivery)). It has arrived within the [work distance](game/buildings-production.md#work-distance) (`SiteReach`:
  40, walls 60, twice that once stopped, from the footprint hull). A fetcher walks to its source instead (a storage within its
  `use range`; a ground item within `PickUps.PickUpReach`, twice that once stopped; a source that is gone sends it back
  to building). Work ends when the site is gone,
  no longer `NeedsWork` (building), the character is down, carried, carrying or caged, or another task replaced it (a fight
  too: its start ends the work, [task starts](#task-starts)).
- `SlowWorld`: arrived workers in slot order. *Build*: a stalled site (`sum(min(delivered, required)) <= progress`) turns
  into *DeliverMaterials* if the builder carries a missing item, else into *FetchMaterials* when `Source` finds one, else
  the work ends;
  otherwise progress += rate x `lerp(0.3, 2, e/100)` x dt x `BuildingSpeed` x CONSTANTS `build speed` x 0.75^k, e the
  engineering stat times its injury multiplier (engine choice), dt = `TickSeconds`, k the builders that already worked
  the site this tick (capped at 15, above
  100 it restarts), engineering XP (`XpService.Engineering`); a rate of 0 or less completes at once; at
  `progress >= target` the site completes (`Complete`, for the player's faction posting "Building '<name>' construction complete
  at '<town>'." when its town belongs to the player's faction, else "Building '<name>' construction complete."); a repair (complete, never stalled, no materials) stops at the target. *DeliverMaterials*: the bar fills at
  0.2 per second (`CharacterCold.BuildBar`); full, it hands over one unit of each missing type (inventory first, then
  backpack) and the task returns to *Build*.
  *FetchMaterials* (`CharacterCold.FetchSite` / `FetchItem` / `FetchRecord`, hashed with the site): `Source` follows the
  [original's finder](game/buildings-production.md#material-delivery) for each owed material in list order: a loose item
  of it within 1200 of the builder (engine: the nearest), else the nearest player storage holding it, else the nearest
  player machine whose output holds it, both within squared distance 4.246733e7 (the AI's default range mode; engine:
  no town filter, no remembered source, exact record). At a building it takes up to 2 units (`World.FetchAllFix`: what the site
  still owes of that record, less what it carries) while it has room, a loose item whole (the rest stays); with something taken it walks back as *Build* (`World.FetchAllFix`: first on to the next source of what the site still owes beyond what it carries, while a unit fits, #2805), with nothing taken but something owed carried back as well, else the work ends. *Dismantle*: a complete site first
  becomes incomplete with progress at most target - 1; then progress -= dt x `lerp(0.05, 4, e/100)` x 4 x rate (no option
  or constant), XP as building; at 0 the delivered materials come back and the site is removed. The `medic` clip plays
  for building and delivering, `stonemine` for dismantling and for a door or wall basher in reach (an animal: its bash technique's clip,
  `CharacterCold.BashSwing`) (`AnimationSystem.HeldClip`).
- Refund: entry i with something delivered gives `max(1, trunc(U x delivered))` units, U = m + (1 - m) x
  `Rng.Float(Rng.Hash(seed, StableHash(id), RngPurpose.Build, i))`, m = CONSTANTS `min dismantle materials percentage` /
  100; each unit is its own ground item (`GroundItems.Drop`, yaw 0) at x, z = position + (2u - 1) r, u from streams
  `2000 + (i << 16) + 2k` and `+1`, r = the footprint radius, at least `Reach` (engine: the original's bounding box is
  not in the sim). A destroyed flag (a save's, or a wall line hit to 0) turns a player-built building into a ruin on the next tick; a town house waits for Repair
  (**Verified** rule: progress 0.4 x target, delivered floor(delivered x U[0.3, 0.5) + 0.5)).
- Engineer job (125, run by the [job lists](#production)): `EngineerWork` scores the faction's sites (an obedient slave's: its owner's, which
  its material sources follow too, `ConstructionSystem.WorkOwner`) that `NeedsWork`,
  not paused, destroyed, attached or being dismantled, and the doors needing repair of its complete ones and of the town houses it owns (at the leaf),
  `max(2 (1 - d^2/9000^2), 0.0001) / (n + 1)` (d 3D, n others working it), skipping a stalled site the character carries
  nothing for and `Source` cannot feed; `StartBuilding` sends it there (a door: the door repair). Without the job nobody builds unordered (the original has no other auto-build).
- `BuildingsRevision` bumps on add, complete, a complete building becoming a site (dismantling started), destroyed and
  remove. `Version` (progress, delivery, pause) only rebuilds the published list.

**Hash and determinism.** `World.StateHash` adds the registry (per-zone counters, then each site's fields in creation
order, then the outposts) only once it holds a site or an outpost, like `Fixtures`; `CharacterCold.BuildSite` with its bar and resume task hashes only
when set. Existing golden hashes are unchanged while there are no sites; the `build` scenario pins one with sites.
Decisions read only world state and command order, never collision or navmesh readiness (paths stay the usual
asynchronous input).

**Host seam: snapshot diff.** The host keeps the last visible building revision ([replicas](replication.md#zone-chunks-and-overlays)) it acted on (-1 after `ReplaceWorld`) and,
when it differs, diffs `Buildings` by id: added → render overlay (and navmesh if it qualifies), removed → out of both,
newly complete → navmesh and lamps (lamps leave when it is no longer complete). Progress does not bump the revision; the scaffold reads `Progress/Target` each frame (rule in
[construction look](game/buildings-production.md#construction-look)). An event queue would lose changes across dropped
ticks and loads; the diff does not. **Observed** in `BuildingSync`. A server skips shared snapshot blocks for edits and appends.
It checks the full list on removals, changed order or nests, and changes affecting hidden sites or level ruins.
Navmesh membership (engine reading of the Observed rebuild on placing):
`PathMode != 0` and (`Complete` or `BuildThreshold == 0`). Rebuilt zones that publish go into the host's next
`RepathCommand` (with its zones, [long routes](game/pathfinding.md)).
- Overlay type: `BuildingPlacement` (`StateId` null for new buildings, `WorldY` = absolute Y). Town repairs retain the
  original state and instance ids, overriding only `Destroyed`; render and nav replace by global `Key`, never append a second house; removing the override lays its zone out again from the level data.
  A repaired town house replaces only its objects and interior in the resident zone; floors are invalidated and its nav overlay applies from repair start even below build threshold.
  House lamps and layout lamps replace the old lights, with none during reconstruction.
- Rendering: `WorldObjects.AddRuntime/RemoveRuntime(BuildingPlacement)` merged into `BuildZone`. Engine choice: a loaded
  zone takes the placement incrementally (no reload); the scaffold is an approximation ([render-objects](render-objects.md#player-buildings-and-the-placement-ghost)).
- Navigation: one thread-safe overlay store shared by every `ZoneGeometryGatherer` (`NearBuildings` and `BuildingHash`
  see it, so the cache key changes), `NavSystem.AddRuntimeBuilding/RemoveRuntimeBuilding` and `RebuildZone(zone)` for
  each zone within `BuildingReach`. Shapes that are no game building (a parked carrier's open floor: boxes, walkable or obstacles) go the
  same way through `NavSystem.AddRuntimeShape/RemoveRuntimeShape` ([navmesh shapes](modding.md#navmesh-shapes)).

**Placement validation.** Host: `Meitou.Game/Building/PlacementCheck.Evaluate(PlacementQuery) -> PlacementFailure`,
pure over the query (build data, transform, floor, queued ghosts, snapshot characters and sites, towns) and services
(heightmap, collision cache, water level). It calls `PlacementRules.TownBlock` first and returns the first failure in
the original's order. The geometric half depends on asynchronously loaded collision, so the simulation trusts it and
rechecks [town limits](game/buildings-production.md#placement), foreign parents and server road clearance. Ghost controls, tilt and the
unconfirmed ghost queue (Undo) are host UI state.
Implemented host-side, in the original's order: town block, resource row (`PlacementRules.Readout` /
`ResourceBlock`: a farm's fertility factor or crop yield (x crop match), or a `world resource mining` building's
`ResourceField.Yield`, below 0.01; no readout without an areas map, or for iron/copper/carbon without known rocks; the
readout is also the ghost's popup, `BuildMode`, a floating tooltip centred over the collision box's top), site under the ghost, static building under it, interior
rule, footprint overlap with static buildings, sites and queued ghosts (convex hulls of the collision shape, SAT),
characters within 2.5 of the hull, LAND parts below the water level 98, slope (four rotated bounding-box corners, `max slope`,
`match slope` tilts fully) and normal.y < 0.2. **Indoors:** the ghost (not walls) stands on the first building floor the
cursor ray meets before the terrain, using the movement pick up to the viewed floor (the build window's floor arrows), untilted,
or on a finished piece of furniture the ray meets first (a table's top, refused when its face leans over 5 deg from the furniture's up);
it queues with that building as parent (a site's id, a level building's instance id) and its floor. The building must be
a finished player site or a level building the player's faction owns (its state's `owner faction ID`, else its town's
faction; else the original's "don't own" / "incomplete" texts); the parent is left out of the overlap tests, the slope test is skipped (floor taken as
level), and interior-only furniture is refused only off a floor. Engine stand-in for the original's node boxes against the
building's walls: the footprint must lie within the building's indoor hull. **Not decided** (never fail, so the ghost may
show valid where the original refuses): snap nodes, usage nodes, blocked use nodes, the floor-number
check above floor 0, vertical margins, the 5 deg object-surface rule on a building's own floors. A `ceiling placement` ghost hangs its origin 1 below the
lowest collision over the floor point (a slab's or roof's underside, from 5 up; its meshes hang below their origin, Ceiling Lamp
y -19..+4) and fails with the floor-number text when there is none. A site inside another (its parent) is picked through
the parent's roof and walls while the interior view shows the parent; a site in a level building takes the usual town rules. Messages: `PlacementRules.Message`, else the original's text table in `PlacementCheck`.

Build mode (B, `Kenshi_BuildWindow`, Faithful UI only): categories and groups list `WorldSnapshot.UnlockedBuildings` in
the original's order ([build menu](game/buildings-production.md#build-menu)) and the Commands box shows its text (`BuildMode.BuildCommandsText`); the window estimates hours as materials / (`build speed mult` x 6),
rounded up (rounding **Unknown**). Left click or Space queues a valid ghost, Backspace or Undo drops the last, Confirm sends
`PlaceBuildings`; leaving build mode drops the queue. The HUD panels the window covers are hidden meanwhile. Right click
on a site with characters selected gives `BuildOrder` (held 0.2 s: menu with Build, Dismantle -> `DismantleOrder`, Cancel
Construction -> `CancelSite` while nothing is delivered); the pointer is `build` over a site.

Walls (`Building/WallLine.cs`, facts in [walls](game/buildings-production.md#walls)): a `links together` normal wall, or
a snapped tower/gate, is laid as a line: first click (or Space) starts it at the ghost, which snaps to the nearest link
point of a queued wall or player wall site; each frame `WallLine.Layout` lays bend pieces at snapped ends and the
straight run to the cursor (end snapped to a start, or an end for a backwards line), and every piece runs `Evaluate`
as a `WallPiece` (own pitch for slope; `Ignore` skips connectors, wedges and walls at a snapped joint). The next click
queues every piece as its own ghost and chains a line from the far end; right click or Backspace drops the line. Each
piece becomes its own site; `ConstructionSystem` allows a subsection when a BUILDING listing it in `wall subsections`
is unlocked. `ConstructionSystem.AttachWalls` (after placing, and at the end of `BuildingSave.Read`) gives each short,
connector or wedge without parent or children a `WallParent`: the root of the first wall site, with the same complete
flag, that has a link point within sqrt 10 of one of the piece's link points or its middle (engine choice: the middle
catches crest shorts; a normal/single root wins over a subsection root; gates never parent). Orders, builders and the
auto-job act on the root; its progress sets the children's (`min(p/target, 1) x child target`) and completes them; its
removal removes them. So an attached piece costs nothing; the link is not saved or hashed. A destroyed attached piece
just follows its wall again (original **Unknown**). Level (NPC town) walls are snap candidates and, at a snapped joint, do not block a
piece as sites and ghosts do not (`PlacementCheck.Blocks`, [snapping](game/buildings-production.md#walls)). **Engine gaps**: indoor lines (radius 25), the steep-climb straight extension, the offset clamp and the arrows are not built; the stretch
is recomputed each frame from the signed overshoot. The snapshot carries `WallParent`; picking an attached piece in the
UI picks its wall (name, verbs and Cancel's nothing-delivered check are the wall's).

**Saves.** `Saving/BuildingSave.cs` writes each site as a GAMESTATE_BUILDING (`<id>-S23`) plus its entry in the zone
file's `0-buildinglist` (keys per [zones](formats/zones.md#placement-keys)); a zone without a file gets one, the slot
list and the handle (`C` = zone container, `CS` 11111, next free `I`) follow, and player-built entries the world no
longer has (a dismantled building) are removed. The instance Y is the height above the terrain, as in all game-made
`-zoneX.Y-INGAME` buildings of the samples ([placement height](formats/zones.md#placement-height)); a load prefers `world Y pos`. `is complete` is written
explicitly. The parent is `isInsideBuilding` plus Meitou's `meitou parent` (instance id, wins on load). On load it
reserves every `-zoneX.Y-INGAME` id of the save and reads the player faction's such buildings back, in zone and list
order (the player's start has none, base placements use other container names). `town` is the outpost's handle,
`residents` the null handle. Outposts go to `quick.save` as [town-list entries](formats/save.md#player-outposts)
(made when the save has no list); an outpost read back keeps its entry id, state and handle, a new one gets the next
town container `C` and a seeded `CS`; a load reads the
player faction's non-nest entries in list order and matches buildings by the handle's `C`/`CS`. The state's name
is "Town state <name>" and gives the name back; a new state is written `discovered` and `explored` (Meitou choice). `Saving/ResearchSave.cs` reads and writes the RESEARCH record's `finished<k>`
and `num finished`. Not compared with a real file that has a player-built building (the sample saves have none).
The first snapshot after a load carries every site, so the host seam needs nothing extra.

**Files.** Simulation track: `Meitou.Data/Gameplay/Construction/*`, `Meitou.Simulation/Construction/*`,
`StandardSystems.cs`, `World.cs`, `World.Interface.cs`, `WorldPublish.cs`, `Movement.cs`, `CharacterTable.cs` (cold fields),
`Rng.cs`, `PopulationSystem.Player.cs`, `AnimationSystem.cs` (held clips), `Saving/*`, `Meitou.Data/Save/SaveBuilder.cs`
(a comment). Host track:
`Meitou.Game/BuildingSync` (diff, overlays, rebuilds, repath), `BuildMode` (Kenshi_BuildWindow,
ghost, commands), `Building/PlacementCheck.cs`, `Building/BuildMenu.cs` (categories and groups from
`BuildingBuildData` and `UnlockedBuildings`), `KeyMap.cs` (build map), `ContextMenuWindow` and
`WorldPicking` (site verbs), `GameLoop` (hook), `Meitou.Game/Host` if needed,
`Meitou.Game/Ui/*`; `Meitou.Game/Rendering/Objects/WorldObjects.cs`, `ObjectStreamer.cs` and the object shader plumbing;
`Meitou.Simulation/Navigation/NavSystem.cs`, `NavMeshService.cs`, `ZoneGeometryGatherer*.cs`, new `NavRuntimeBuildings.cs`.

## Production

`Production/ProductionSystem` runs the player's complete buildings: mines, wells, refiners (function 4), farms, research and
crafting benches, generators and batteries. Facts: [production](game/buildings-production.md#production), [crafting](game/buildings-production.md#crafting),
[farming](game/buildings-production.md#farming), [research](game/buildings-production.md#research), [power](game/buildings-production.md#power).
- **Reuse across ticks** (engine choice). `SeatFacings` groups targets by parent or outdoor town in placement order, original tables first.
  `BuildingRegistry.LayoutRevision` covers structural edits, moves and direct property changes. Grid membership also tracks machine order,
  site resolution, town centres, rentals and frozen owners. Independent towns share power in parallel and publish totals in town order.
  Between shares only batteries integrate the last grants. Weather and fuel still step every tick. Job rounds count operators by site,
  with a live scan for training dummies that also accept pretend users. `OperatorArrivals` reuses a stopped
  worker's successful use-node check only for matching geometry, reach, navmesh and door state.
- **Machines** (`Production/Machines.cs`, data `Construction/MachineData.cs`). A machine is made when a player site completes
  or loads (complete or not), a fuel generator's or battery's when placed (switched off until completion), and dropped with the site; its items fall on the ground. It holds:
  - the recipe inputs and the output, as item counts plus a level or progress (engine choice: crops and water have no quality);
  - the storage grid of a `has inventory` building (a bench's books), as a real `Inventory`;
  - the farm's plants.
- **Yield.** Set at creation from the ground under the building: a resource's value (`ResourceField.Yield`; 0 stays 0 for the player), ore from the
  nearest foliage rock (`FoliageResourceNodes`, given by the host; none headless), and for a farm its
  fertility factor, crop match and water rate.
  - Fertility and the crop match come from the BIOME_GROUP's ENVIRONMENT_RESOURCES at the weather-area cell.
  - The altitude test uses the building's y.
  - **Observed** with the vanilla map: only the central biomes give farming ground.
- **Operating.** `OperateOrder` sets `CharacterTask.Operate`. The character walks within the building's `use range` ([work
  distance](game/buildings-production.md#work-distance)) and works it every tick; work is scaled by its skill factor and trains the stat.
  - Producers make output from their inputs. An item furnace burns its grid into Raw Iron while its Active button is on ([item furnace](game/buildings-production.md#item-furnace)).
  - Farms are harvested and cleared.
  - Research benches add to the research queue; crafting benches work their queue.
  - More characters than `max operators` are refused with "X is already in use.".
  - Farms tick whether anyone is there; rain tops up an outdoor farm's water (`FarmTick`, [farming](game/buildings-production.md#farming)). Unloaded zones: the *Production far away* switch (Meitou on: farms, automatic machines and generator fuel
    run everywhere, and an NPC farm outside the active zones grows as if watered, as the catch-up treats it (`WateredFarAway`; a dry town
    farm, e.g. UCTM's Heft, #918, would otherwise never grow); Faithful off: only in `World.ActiveZones`, and a farm back after over an hour runs `TimeSkip` from its `save time` stamp,
    `FarmState.LiveHours`); facts in [unloaded zones](game/buildings-production.md#unloaded-zones).
- **Rocks** (`ProductionSystem.Natural.cs`, UI `FurnitureUse`; facts in [resources](game/buildings-production.md#resources)). A foliage
  rock is a natural site, operated like a mine: a right click on it with characters selected is an `OperateOrder`, with Shift an Operating machine
  job. Its site id `natural:<BUILDING>@x,y,z` (the rock's position) is all the sim needs: the site is made from it (a BUILDING
  whose machine is operable, whatever its `world resource mining`; with a rock source, one of it must stand there), owned by no faction, so player-only lookups skip it. Its machine
  yields `ResourceField.NodeYield` (at least 0.1) and is kept in memory, not saved; a saved job keeps the id (`meitou pjob<i>`). The ore stays in
  the rock's output (5) until taken: a left click selects the rock and opens its machine window once it has been mined (**Observed** by the
  owner: the base game's ore is picked up by hand); once mined, the held right-click menu adds Loot (26, [ui-input](game/ui-input.md#context-menu-verbs)),
  which walks the selection to the miner's walk point (`RockGoal`) and opens that window beside the character's inventory; or a storage within the haulers' 4.246733e7 bound takes it as for any machine. Engine choices: the rock is picked by its mesh's triangles where the instance places them (the original picks its building's collision); its radius, the longest half-extent of the mesh's bounds box scaled by the instance and at least `NodeRadius` 25, sizes its resource richness (the original takes the mesh's bounds the same way); without the mesh file a rock is picked as a sphere of 25 round its origin; the pointer over a rock is `mine` for a mine, else `use` (with characters selected, after sites and doors, as the click order is); level-placed `is foliage`
  buildings (not drawn, not in `FoliageResourceNodes`) cannot be mined. An NPC town's farms and producers are machines of their own from its registration, saved in their buildings' zone states (`TownWork`, [NPC town machines](game/buildings-production.md#npc-town-machines)); `ProductionSystem.WarmForPlay` pre-warms `MachineData`, town/power lookup caches, wind rotors, and power-frame methods behind the loading screen (`PrepareLoading` / `World.LoadingScreen`).
- **Town training dummies** (`ProductionSystem.TownDummy`, fixtures `FixtureKind.Training`, UI `FurnitureUse`). A town building's BF_TRAINING
  furniture (its interior layout's, or the building itself) is a fixture `<building>@dummy<n>` (n in layout order) of the building's owner; like a rock it is no
  registry site, so it is neither drawn, saved nor built: the production system makes a complete site of it once its town has registered, and its machine is kept in
  memory, not saved. A right click with characters selected is an `OperateOrder` (Training, 97), with Shift the Training job, whoever owns the dummy
  ([UseableStuff verbs](game/ui-input.md#context-menu-verbs)); a saved order or job keeps the id. Picked as a bed is (its collision, else its middle within
  30 px); pointer `use`. Selected, its panel shows `Training:`, Workers and Max Skill Level ([Selected building](game/ui-screens.md#selected-building)). One user at a time across both sides: a resident pretend-operating it (221, town goals) counts as an operator, so an order or job finds it in use, and a dummy a character operates (walking there included) is skipped by the residents' staying-home and sitting-around claims, a held claim dropped (`ProductionSystem.OperatorsOf`, `TownPlaceClaims`).
- **Items.** `PutInMachine` and `TakeFromMachine` move items between a character within 40 of the building's footprint and the machine:
  inputs, output, or storage cells. A take goes into the character's open bag window first, as the original's right click does
  ([ui-input](game/ui-input.md)); a rock's or bench's output too, not only storage (`ProductionSystem.Placed` with `bagFirst`, #1481).
- **Research** (`Construction/ResearchState`). A queue paid at queue time from the benches' storage; a paid id is never
  charged again.
  - Bench level is the best `tech level` a complete player bench reached; it never falls (0 again on a load).
  - Several operators add with the 0.6^k falloff.
  - Partial progress is kept off the queue (in memory only).
  - Blueprints ([rules](game/buildings-production.md#blueprints)): `GameDatabase.AddGearBlueprints` makes the `.TECH.1` research after loading;
    `ItemFactory.Blueprint` makes the item (type `BLUEPRINT`); the own-window right click (`QuickMoves.QuickMove`) calls `ProductionSystem.Learn`.
- **Hash.** Machines and research join the world hash only once the player has one; golden hashes are unchanged. Yields read the
  biome map and rock source, so a replay without them (headless) hashes other yields than the host.
  RNG: `RngPurpose.Farm` (replanting, harvest rolls), `RngPurpose.Craft` (critical rolls).
- **Crafting** (`ProductionSystem.Crafting.cs`, data `Construction/CraftingData.cs`). `QueueCraft` (at most 20),
  `CancelCraft`, `RepeatCrafts`. The first craft binds the input sections to its ingredients (other items in a section
  stay as leftovers that stop the bench until an operator takes them, [leftover ingredients](game/buildings-production.md#crafting)); finished items wait in the output (section `out`) up to the option's store, then the bench reports
  output full. Benches listing fewer `consumes` than a recipe's ingredients get extra sections. A repeating queue puts
  each finished craft back at its end. Crafts no research lists are always available.
  **Engine**. For [crafting bills](game/buildings-production.md#meitou-crafting-bills), `CraftBillStocks` groups stock sources only for
  settlements with bills. **Observed** in `SettlementSites`. The grouping tracks source machines, benches, their sites and ancestors,
  including unresolved ids. Unrelated site edits leave membership intact. Each refresh counts live
  quantities before any bench rebinds its inputs. Independent settlement jobs apply quantity differences to uncapped totals and rebuild
  when stack membership or order changes. Benches share published totals until a count changes.
  **Observed** in `CraftBillWork` and `CraftJob.UpdateStock`. Each slot reuses its destinations until a site, job, storage reach or
  settlement grouping changes. Only characters with a destination in a settlement with stock targets scan their bags. Delivery and
  storage eligibility are checked live. Unchanged bills reuse their pause state while both published counts still match.
- **Research repeats.** A `repeats` research can be done repeats+1 times, each paid at `cost x repeat mult^n`.
- **Power** (`ProductionSystem.Power.cs`). Generators (fuelled or wind), batteries and consumers are machines; each
  town (sites grouped by `Town`, 0 included) shares power as the [original](game/buildings-production.md#power) after the
  operators, so grants follow last tick's operators. The factor scales production, crafting, research and farm growth;
  research `improve buildings` (`ResearchState.Upgrades`) scales rates and adds output and capacity. Engine choices: health
  is 1; wind generators give their blades' share of the region's wind ([rotating parts](game/buildings-production.md#rotating-parts)), loaded or not; battery mode is not saved. HUD: output, fuel use, charge,
  "No power" / "Low power". The step's first pass lists the machines that are not frozen with each one's site and power town, and the fuel pass
  (generators only) and the state pass walk that list; the state pass looks a machine's research upgrade up once, and takes the first pass's
  power town while the machine's site resolves to the same one. A level town's frame walks only its buildings and layout objects whose records can draw or generate
  (`LevelPowerParts`, made again when the town's list is swapped), and a layout object's saved entry has its zone's `imported` flag from when the
  save's entries were indexed (`SavedPiece.Fresh`: finding the zone's building list scans the zone file's records).
  **Observed** (play bench, `bench-bases-2026-10-27`, two interleaved pairs, 2026-11-19, about 50-60 drawing objects in each NPC town frame):
  `ProductionSystem` 1.3-1.7 -> 0.5-0.6 ms a tick at 5x, 8.9-10.2 -> 2.0-2.2 ms a frame in speed-x5 and paths; headless probe of the save at 5x
  (`--nav`, 3,300 ticks): state hashes identical.
- **Hauling** (`ProductionSystem.Hauling.cs`, `ProductionSettings.AutoHaul`, default on; facts in
  [buildings-production](game/buildings-production.md#hauling)). An operator at its machine first puts carried items
  into empty input room. It takes a full output only when a storage will accept it (else the machine stays full, its job is skipped and an order at it waits or ends, as in the game; with "Workers carry what no storage takes", Meitou, `World.CarryUnstoredOutput`, on in the settings, it takes all of it that fits its inventory and works on, but not at another faction's machine whose goods the Loot window would mark as stolen, nor while it [waits for a storage](optional-fixes.md#workers-fill-up-while-their-storage-is-full), #2428, #2910) and
  carries it to the nearest storage (function 2 or 13) that accepts it and has room, or machine of the finder's mask and another record whose input of it has room (its inputs get it), of the worker's faction (the player's too for one of its side, `FUN_14059acd0`, `StoresFor`, [storage pick](game/buildings-production.md#hauling)); or it fetches an empty input's item (a "Hauling to" job's hauler also that of an input with room, [job lists](#job-lists)) from the nearest storage holding it, else the nearest machine of another record whose output holds it (a well's water for a farm). A
  storage accepts an item when `itemtype limit` matches and `limit inventory` (a function 2 storage's only) is empty or lists it; `stackable bonus
  mult` scales its stacks. The player's drops into a storage follow the same rule ("does not take").
  Excess fetched inputs stay with the operator. A fetch's source and a storage taking output are within squared distance 4.246733e7 (3D),
  the bound of the original's fill and per-item storage finders in the default ROAM_FAR mode (`FUN_14059d000`,
  `FUN_14059acd0`, [material delivery](game/buildings-production.md#material-delivery); they measure from the character): the source from the
  machine, the output's target from where the operator stands (a large mine's work spot is some 180 from its origin), a job's look from afar
  from the machine (#963, #965, #1406). Before walking to a machine whose input is empty (or, for a "Hauling to" job on a machine, has room) and not already carried, the operator or hauler sets out straight for the source (or picks up immediately when already standing there, e.g. at a mine whose first stone woke a higher processor job; `ProductionSystem.FetchBeforeWalk`, #4038). An operator's fetch claims at its source the units it will take (its machine's room for the item, read live off active operator trips via `HaulClaims.FetchClaimed` and snapshotted per parallel job round), and a storage or producer is a source for another operator only while it holds more than the fetches under way there have claimed, so of several farmers on one well one goes for its water and the rest neither go nor, on a job, walk to their dry farms empty-handed (`ProductionSystem.Claimed`, `SetsOutFirst`); a player's order still walks there, and a farm whose water is all claimed shows no stuck cause. A "Hauling to" hauler's and row 152's fetches neither claim nor go by claims, as the original's. An operator whose fetch comes up empty goes on from there to the next source, or on a job with none and no other work at its machine stops there (`FetchElsewhere`). An operator's fetch takes the item it went for, up to the room this machine's inputs have for it (engine choice; [the original's operator](game/buildings-production.md#hauling)); a "Hauling to" job's hauler takes what the town wants, the NPC fetch's take (`FillDemand`, [NPC town machines](game/buildings-production.md#npc-town-machines)), not what this machine's inputs have room for. Engine choices: ties by site id; the trip is not saved. The finders walk, in the registry's order, only the machines each can pick (`MachineRegistry.Stores` for a storage, `PutTargets` for the output's target, `Suppliers` for a fetch's producer; listed again at each change of the machine set). A crafting bench's output is its finished items: an operator
  takes the first once the first craft's store is full and a storage takes it; with no storage it keeps the items in its inventory and works on, as the original's does, until one no longer fits (the
  job then passes on, an order ends; [blocked output](game/buildings-production.md#blocked-output), #3292); a "Hauling to" job fetches the first entry of the bench's list its storage takes, the instances themselves (quality and model
  kept) (#762). Each take moves at most the target's count ([NPC town machines](game/buildings-production.md#npc-town-machines)), 5 for a storage (with Haulers carry full loads, Meitou, what the storage has room for beside the loads others are bringing it). Carried output
  goes only with a full output just taken, while the output stays full, or when an empty input needs fetching and the operator has no room for
  it: a stray unit otherwise sends no one on a trip (#388). A delivery its target had too little room for goes straight on to the next storage or
  machine that takes the rest, and only then back to the machine (#4040; row 87's `!89`, [state evaluators](game/buildings-production.md#hauling)).
  A trip goes to the nearest target for the item just taken, else for the machine's current output (at a bench its first craft's item or its first
  finished item) or a carried material the machine makes (engine choice: the original's finder takes any carried material and the bench's leftovers
  too, [what starts a trip](game/buildings-production.md#hauling)); a repair kit or a weapon the operator was given starts none while the bench makes
  something else (`ProductionSystem.OutputStorage`, #3291). At the storage it puts in what it takes of all the machine makes, a carried kit the bench
  can craft among it. Fetching an empty input (and a "Hauling to" source pick) requires room for a unit in the inventory or backpack, so a
  full-inventory worker unloads carried output first when a storage takes it and otherwise skips the job instead of looping empty-handed.
  A walker
  stopped within reach of a site whose height has no floor (furniture on an upper storey the navmesh lacks, the Hub's Storm House)
  counts as there (`ProductionSystem.OffFloor`). Leg beat (engine choice): a worker's walk stops where a leg ends (a pick-up, a fetch, a fill, a
  drop-off) and it stands `ProductionSystem.StepPauseSeconds` (0.5 s) before the next leg or job; a path left to finish by itself set a wanderer's 5-10 s wait.
- **Automatic machines** (`MachineData.IsAutomatic`, raw `max operators` 0; [facts](game/buildings-production.md#production)) produce
  every tick with nobody at them at s = 1 (producers only: refineries, mines, auto-looms, campfires), and their power demand is full. A character
  hauling for one (152, job or order, or the 124 job on it) does not work it: it only hauls as above, every round whatever `AutoHaul` says.
- **Job lists** (`PermaJobs.cs`, `ProductionSystem.Jobs.cs`, `Saving/PermaJobSave`; facts in [perma-jobs](game/ai-tasks.md#perma-jobs)).
  `CharacterCold.Jobs` is the ordered list; `AddJob` (Shift + right click on a finished machine or storage) adds through the original's rules
  (remap, duplicate refusal, companion, switch on), a code mod's offered job type by its offer ([modding](modding.md#registration-surface), Mod jobs);
  `RemoveJob` is the list's X. Every job runs through the [decision step](#decision-step) (step 5, 234 also step 3): the first job of the
  list that can run starts, so a higher job takes over as soon as it can run and a blocked one passes to the next. The production pick's jobs below (`ProductionSystem.ListJobs`) run while
  `Runnable` holds: a job whose site (or the engineer finder's pick) is `JobRangeSq` 4.246733e7 (≈ 6517, 3D) or more from the character is skipped
  ([range](game/ai-tasks.md#perma-jobs); players are treated as ROAM_FAR and the home-town exception is left out), as is every job but Bodyguard / Staying close while the
  character gets up (`GettingUpUntil`), and Operating machine, Turret guard and Training without a working arm; a carrier or a carried character looks at none and keeps the one it is on;
  an order replaces the job's task, and the list resumes once the order is done. A job that ends leaves the character idle, decided again at once. The other jobs'
  contributors are further below:
  - 97 Training (Shift + right click on a training dummy, function 7, or the "Training" verb): the Operate task at the dummy; `Train` raises the building's `stat used` by the capped continuous
    XP entry (`XpService.Capped`, rate 2, cap = the building's `+0x1a4`, `MachineData.OutputValue` = `output rate` x `production mult` / `max operators` when above 1, **Verified** `FUN_14029e460`; [facts](game/ai-tasks.md#perma-jobs)); `HoldForTraining` draws the weapon at a Melee Attack dummy and puts it away at the others. Blocked while the dummy has no free place or the character has no working arm.
  - 45 Bodyguard / 31 Staying close (`PermaJob.Character`; the "Follow" and "Bodyguard" verbs with Shift, `AddOrderJob` with the target): the character follows the job's character with a follow order
    (`MovementSystem.Follow`); blocked when it is gone, for 31 also while it is down; saved with the target's handle and found again from it after a load. Defending the followed
    character is the row's plan ([precedence](game/ai-tasks.md#precedence)): when the row's first unmet list-B entry is 16 (the followed character threatened within 40; for 45 also 39,
    itself), the job's contributor or the follow order's owner starts 13 on the followed character's attacker `CombatSystem.BestAttackerOf` scores best (`FollowDefence`, a defence of
    the row's provenance, from the next tick), unless the chain's attack is worth nothing (no working arm; crawling without a threat within 40 of itself, for an NPC not of the player's side;
    deep water; the Hold post test), when the row cannot run; a running follow whose list B fails asks the decision step (`FollowDefence.Due`). A bodyguard (45, the verb always gives the job;
    `Guarding` is a running row 45, `CharacterCold.Running`) has its fights also score the followed character's attackers. A defence or goal fight started while a follow row runs is a step of the row (`TaskStart.Start` keeps the provenance), so both follow
    again once that fight leaves them idle (`FollowResume`; the fight's end asks the decision step, `MovementSystem.FollowAgain`); any other start in between replaces the row. The jobs run with the switch off (`IgnoresSwitch`). Bodyguard given to an animal adds 289 (animal Staying close) instead of 31 (`PermaJobs.Add`): the same
    follow with the same down test; the original does not exempt it, so it runs only with the jobs switch on unless `World.AnimalStayCloseFix` is on
    (`PermaJobs.IgnoresSwitch(World, TaskType)`, [optional fixes](optional-fixes.md#animal-bodyguards-stop-with-jobs-off)) (the row's destination-accessible-animal state 168 is not modelled).
    Adding a follow job or a one-shot follow removes what would close a circle (`MovementSystem.BreakCircle`: the other side's follow and its 31 / 45 jobs on the chain, [facts](game/animals.md#following)); a job starting does not.
  - 137 / 138 corpse disposal and 223 / 273 intruders (`ProductionSystem.Errands.cs`, `ErrandJobs`; a carry under way is stepped every `ErrandEveryTicks` 15): two corpse jobs, as the
    original's rows ([lift and delivery](game/ai-tasks.md#perma-jobs)): 138 lifts the body its finder gives (`CorpseDisposal.FindCorpse`, as the NPCs'; not on Hold, not while
    carrying), including a corpse in a cage or peeler of its faction, and is over with the lift; 137, while a disposal is found, delivers a carried dead body (list B 99) to the disposal `CorpseDisposal.Find` gives ([Town duties](#town-duties)'
    rules), and with nothing carried lifts first (its plan's 138); in its reach it lets go and the body is removed (items with it). A lift or delivery under way runs on for the job
    that started it. For the player's side, a lift whose body, or a delivery whose disposal, lies behind a gate that is not open (`LockSystem.NotBlocked`, state 90) does not run,
    and one under way stops when its gate shuts (a delivery's carrier keeps the body): its walk's state 90 has only restricted providers ([lift and delivery](game/ai-tasks.md#perma-jobs),
    #1640). A gated disposal does not stop 137's lift (its plan then is only the lift's), so the body is lifted and held. The Corpse Disposal order (136) is not held back. With 223 and 224 (or 273 and 274) it lifts
    a knocked-out, alive character of another faction in the player's building (with doors) it stands in and puts it down just outside the door (273: outside the town's gates, `TownExit.Of`); a
    carry-out drops the body where its walk ends or after 5 minutes standing (`CarryOutOver`); a walk that found no way keeps the body, as the plan step's lost walk (`FUN_14050d970`) and the NPC duty do, and is tried again (#3457). 274's walk out of the town does not run while a gate that is not open shuts it (its list B 90,
    `CarryOutShut`; 224 has no 90): the carrier keeps the body until the gate opens (#1690). Engine choices: the building test (a footprint round the origin), the friendly exclusion, the reach,
    and 223's "home" (the building the carrier is in).
  - 234 Turret guard (Shift + quick right click on a turret: 146 becomes 234): mans the turret as an operator; blocked while someone else mans it, and while a melee attacker is within
    40 (146's `!158`). Urgent (step 3, before Self preservation) while the character senses an enemy.
  - 87 Operating machine: blocked while others hold every operator place or the machine has no work (no power; no queued research or craft; a
    farm growing with water, or with no water it holds or can get, or ripe with no plant left or no room; an empty input the operator cannot fill from its pack, a storage or a machine's output;
    a full output no storage takes (a bench's first craft at its store: only once it does not fit the operator's inventory either)); an operate order runs by the same output test (`OutputStuck`). A growing watered farm needs no work (`FarmNeedsNoWork`, matching
    `FarmBuilding::dontNeedWorkRightNow`): a manual operate order is blocked while the crop grows with water, and an active operate task (order or
    job) ends as soon as harvesting, clearing or watering finishes, with no hoeing clip or Farming XP ([farming](game/buildings-production.md#farming)).
  - 124 Hauling to, at a function 2 storage (`CharacterTask.Haul`, [hauling](game/buildings-production.md#hauling); at a machine it fills the
    inputs, told with 152 below): items the hauler already carries that the storage's `limit inventory` lists or some machine makes or crafts
    go first; else the nearest loose item of a listed record within 1200 of the hauler (a gear storage with no list, `MachineData.HaulsAnyOfType`:
    any loose or carried, not equipped, item of its `itemtype limit`; engine choice) is picked up and carried there (`ProductionSystem.LooseFor`, the
    original's source order, [hauling](game/buildings-production.md#hauling)), never one another faction owns (engine choice: the ownership test alone
    lets a hauler in a player town take such an item, which marks it stolen); else the nearest player machine within that 4.246733e7 bound (3D) of the storage whose output
    (a bench's: its finished items) the storage takes is emptied into the hauler's pack and carried there. Blocked with none. The walk stops at
    the pick-up and the drop-off ([leg beat](#production), engine choice).
  - 152 Operating automatic machine (Shift + Auto-Haul on an automatic machine; its companion 124 lands on the same machine): the hauler at the machine takes
    its output, held or carried, to a storage. Blocked, unless mid-trip, at desire x finder 0 or less (`ProductionSystem.AutoHaulScore`, as the job pass skips it,
    [order pops](game/ai-tasks.md#finished-tests)): so never at a fuel generator. 124 on an automatic machine (or a production building
    worked by hand) fills the inputs: blocked unless mid-trip, carrying an item an input has room for, or with a source for an input the
    fill finder walks (`AutoWork`): an empty one or, with none empty, one with room ([sources of 124](game/buildings-production.md#hauling));
    it fetches that item (`StartHaul`), so its hauler tops a machine up as soon as it has used a unit.
  - 125 Engineer (ordered as 2 Build or 95 Repair; Shift + quick right click on an unfinished site): builds the site or repairs the door of
    `ConstructionSystem.EngineerWork`'s pick, whatever the job's target ([buildings](#buildings)); its tasks are *Build*, *DeliverMaterials* and
    *FetchMaterials*. Blocked with nothing to work. The range and the room for the material are tested on the pick only when the job starts;
    once at work it goes on with its site, whatever the finder would pick from where the builder now stands (`EngineerGoesOn`), while the finder
    has any work and the builder's own target is in range (out of range, it starts anew on the pick).
  - Implicit jobs (`ImplicitPick`, `ImplicitJobs`, the decision step's step 5 after the list): with no list job to run, the switch on, not sneaking and not a slave (Sleep and Sit also not while holding position), the squad AI options (`PlayerState.SquadAi`, the
    overview's AI tab, on by default) start, in this order: Ditch items (242: carried ITEMs of function 0 or 15, and food but the first, go to the nearest
    function 2 storage within the 4.246733e7 bound (3D) of the character that takes them (finder `FUN_1405a59a0`, **Verified**; `ProductionSystem.TakesDitched`), as a Haul trip; only with no queued orders; re-tested every pass, so a trip whose storage no longer takes a carried item, or that gained a queued order, drops out or re-picks at once, **Verified** `FUN_14050e5b0`), Sleep when injured (153: a character in a player town or a player building whose rested level is at most 0.9 and whose organic
    first aid need is 0 (`WantsBed`, [the original's test](game/ai-tasks.md#perma-jobs); engine choice: a part within half a point of its maximum counts
    as full, as the treated pool can leave a hundredth unhealed, #500) lies in the bed the bed search finds, a `BedSystem` trip (task Sleep, the bed
    id in `OperateSite`), until its rested level passes 0.9; job lists are then looked at even with no machine; 257 gets up a rested player sleeper with no order and no job
    too, such as one loaded asleep: `GetsUpHealed`), Sit when idle (275: the nearest free chair or
    throne of the player town the character stands in, anywhere in it within the bound of a job's walk ([the original's finder](game/ai-tasks.md#town-goals)
    takes the whole town's), or any other it may use within `SeatRange` 600 (engine choice), and none it found no way to, or whose walk ended
    short of it (`WalkEndedShort`), in the last 20 s (`FindSeat`); only one that is public itself, `BuildSite.Public`; a seat closed that way is left, and a sitter on it gets up;
    not while selected). The one running is kept while it holds; any list job preempts it, but not a bed trip or sleep while its commitment
    runs (`BedCommitted`: 2 + r x 8 game hours from the job's start, `CharacterCold.ImplicitCommitUntil`, not saved, as the original saves no current goal; over once rested or when the bed is gone; orders,
    urgent jobs and the priority-3 goals still take over, #1034). A sitter commits too (`SitCommitted`: 0.2 + r x 0.8 game hours from the job's start):
    one the implicit pass no longer offers its seat (selected, holding position, the switch or an option off, sneaking) stays seated until it passes,
    unless a list job, another implicit job or a priority-2 goal takes it up (#2740). Its sitting has a timer of its own, rolled when it sits
    (`SitTimer`, `CharacterCold.ImplicitTaskUntil`): when that passes, a sitter still committed sits on, one still offered the seat commits again and
    sits on, and any other gets up. Distances are from the character, or its
    squad leader while it follows, so it gets up when the leader walks off. Sitters are put on the seat's origin facing its way;
    the medic job counts them as idle.
  - The list is reordered by dragging a row (`MoveJob`).
  - Jobs on characters: the Medic and Rescue buttons (H, J) start one look for a patient or body, with Shift they add 58 (+ 57, then 250, an engine addition) / 148 (+ 106); Shift with
    the First Aid, Splint Injuries, attack or Loot verb (context menu or quick order) adds the job the order becomes (`AddOrderJob`: 58, or 57 on a
    robot, 250, 16, 238). An NPC of a robot race (a person, not of the player's faction) is made with 57 in its list (`CharacterAssembly.GiveRoboticsJob`,
    [order givers](game/ai-tasks.md#order-givers): CharacterHuman's slot 111 `FUN_14062ef70`), new or loaded. Each is the decision step's (switch on unless
    the type ignores it), the first in list order that finds a target:
    - 58 Medic / 57 Robotics (`FirstAidSystem.FindPatient`) and 250 Splint Rigging (`FindSplint`): the original's finders
      ([medic jobs](game/ai-tasks.md#medic-jobs)) over characters within sight (stand-in for the sensed list): score = need (untreated HP for
      the kits it has) × relation factor × nearness (1 - d²/1843²); the medic itself scores its need. 58 skips robot races. Splinting takes
      only its own faction, at skill min(medic, kit quality), and needs a splint kit in the medic's own inventory or backpack (as the original, [kit search](game/character-stats.md#first-aid-update)); its weight is 0.1 ([splints](game/character-stats.md#splints)). Engine: no same-building floor, no give-up list.
    - 148 rescue (`CarrySystem.FindRescue`; a player character its own faction, with Rescue Allies also allied factions; an NPC rescuer allied factions always; never animals, bed or cage occupants, nor one of an allied faction that the rescuer's squad fought and remembers as an enemy, which goal 106 would lay in no bed; `CarrySystem.Rescues`, `TakenForAlly`). An NPC's rescue job runs on the job passes as anyone's.
    - 238 Foraging animals (`CarrySystem.FindForage`): the nearest downed, uncarried animal within sight holding items, not of its own faction
      (engine choice), is looted (take-all and butchering).
    - 16 Attacking enemies: `AggroSystem` looks for the character as for an NPC (`HuntsEnemies`: the job and row 16's desire, not Passive, not sneaking outside a fight, standing) and
      the job's contributor (`AttackJob`) takes goal 16's finder (`FindFoe`), asked at the look and before the start; never gives up a chase; after the fight it stands idle and is decided again.
  - Engine choices: the re-ask period; the ranges, a bed's clip (`sleeponfloor`) and a seat's facing (its own, not the table it faces).
  - Saves: GAMESTATE_AI `pjob<i>` / `pjobT<i>` / `jobs` as the original, plus `meitou pjob<i>` (the site id) for a building the handle cannot
    name; the older `meitou jobs enabled` is read, not written; `chase mode` is written and read as the switch. The squad AI options are the
    CAMERA bools ([squad AI options](game/ai-tasks.md#squad-ai-options)). A job's trip is not saved.
- **Squad AI options** (`PlayerState.SquadAi`, the overview's AI tab, defaults as the owner's saves): Ditch, Sleep, Sit above; Heal Allies
  (the medic jobs take allied factions' patients scoring ≥ 0.1), Help Allies (`AiSystem.PlayerFactionWeigh`: the fighters of allied factions count in
  goal 15's finder, their weight squared, [precedence](game/ai-tasks.md#precedence)), Rescue Allies (above), Share Food (`FeedSystem`: a player character with no food takes it from a squad mate's backpack within 200,
  only with the option), Feed Animals (off: the player's animals do not eat), Shoot first (`SquadAiRules.ShootsFirstAt`: with no enemy in its
  sights a player turret gunner also takes dangerous neutrals at weight 0.6); Meitou-only Heal Neutrals and Heal All (player medics also treat downed non-hostile
  strangers, or any downed character), Heal Players (only the downed non-hostile characters and animals of other factions people play, a clan's or
  the host's) and Heal Carried (on: outside any town they treat carried non-allies, as the original;
  [squad AI options](game/ai-tasks.md#squad-ai-options)).
- **Saves** (`Saving/MachineSave`, `ResearchSave`). Each building's production and farm keys go into its
  GAMESTATE_BUILDING. Items go into the INVENTORY_STATE the building lists first (a new one `<site>-inventory`), in the original's
  [sections](formats/save.md#folder-and-state-mapping) `in<k + 1>`, `out` and `backpack_content` (a furnace's grid `in1`); older Meitou
  inventories (`in0`, `main`) migrate on load; one whose items are as loaded stays as saved ([machine inventories](formats/save.md#folder-and-state-mapping)).
  - A loaded farm's plants all take its growth (**not modelled**: the game adds 0.2 x U[0, 1) to each, [save](game/buildings-production.md#farming)).
- **UI** (Faithful, `ProductionWindows`).
  - Selecting a machine opens its window at the screen's left edge, vertically centred, an open inventory moved right of it (**Observed**, original screenshot 2026-10-26, mined iron rock): `Kenshi_GenericBuildingWindow`, or for a bench
    `Kenshi_InventoryResearchWindow`. Items are held in and out with the mouse (an input takes its record up to its capacity; `out` takes nothing).
  - The site menu gains Operate (also the quick right click); Shift + quick right click adds a job instead ([job lists](#production)).
  - The HUD shows the farm's crop yield and growth rate, workers, and crop bars (growth, condition, remaining plants and harvest deadline;
    [farm panel](game/ui-screens.md#selected-building)); the separate machine window shows its input/output stock.
  - A crafting bench's window shows the current craft and QUEUE... (opens the Craft tab); finished items are lifted out of `out`.
  - The overview's Craft tab lists stations, their crafts (click to queue; red: locked), the queue (click to cancel),
    Repeat Queue and the hovered craft's time and inputs.
  - The overview's research tab lists categories, blueprints (click to queue), the queue (click to cancel) and a
    description with the cost.
- **Engine gaps:**
  - A quick right click on the player's furnace walks the selection there and opens its window
    (the original's 26 LOOT_TARGET); on the player's turret the nearest able selected character operates it (146 USE_TURRET, `UseTurretOrder`): it
    walks to its gunner spot (as for town turrets below; a spot found while the turret's zone has no navmesh yet lies on the terrain and is found
    again until the mesh loads, so a wall's gunner is not left at its foot, #1422 **Observed**: that save's `--stream` probe) and mans it from within the turret's `use range` of its usage node ([gunner's place](game/combat.md#turrets); doubled once stopped, on the
    turret's floor number or near the node's height; the original's arrival rule, [work distance](game/buildings-production.md), no settle slack), facing it holding `combatstance`, counts as its operator (so it draws power) and the
    combat system fires it ([Ranged](#ranged)); one gunner, engine choice; someone else at it: "is already in use".

### Prospecting

Facts: [Prospecting](game/ui-screens.md#prospecting), [Task_Prospecting](game/ai-tasks.md#prospecting). `ProductionSystem` (`ProductionSystem.Prospecting.cs`, `Production/Prospecting.cs`) owns it because it holds the `ResourceField`.
- `ProspectOrder` names one player character (the host picks the selected one nearest the camera pivot). If it is awake, not carried, carrying, caged or swimming (water state 3) it stops (a fight ends, [task starts](#task-starts)) and takes
  `CharacterTask.Prospect` with `CharacterCold.Prospecting` = 0 (hashed only while set, not saved). A character already prospecting is left alone; when done it is `Idle`.
- Each tick (`SlowWorld`, before the early returns) the progress grows by the tick's game seconds. At `ProspectSeconds` = 1 (**Verified**) the task ends (`Idle`) and a `ProspectReport` is published as `World.Prospected` and as the ordering
  seat's last result (`World.ProspectedOf`): the prospector's name and science (raw stat), the spot (its position), the zone name and the crop coverages, and the five resource values from `ResourceField.Yield` at the spot. Another task (a move,
  an attack, a stop) or the character going down ends it with no report. The report is display only: nothing in the simulation reads it, the state hash does not see it, a save does not hold it. The snapshot carries it only to the seat that
  ordered the prospecting, so a co-op seat sharing the faction does not get the results window.
- **Observed** in `ProductionSystem.PublishProspect` and `ProspectingPanel`. Local worlds include the map in the report. Servers send the exact science stat with the spot readings and wind.
  The ordering client shows the readings immediately and samples the map on a worker using the replicated terrain and map patches. Both paths use `ProspectSampler` for ground heights
  (`IWalkability.TerrainHeight`), field values (`ResourceField.FieldYield` with the spot's record) and nearby rocks (`NodeYield`). The window colours the selected resource and draws the
  camera marker at the pivot, turned by the direction from the eye to it.
- Animation: the `medic` clip (`AnimationSystem.HeldClip`). HUD goal text "Prospecting", floating progress bar "Prospecting" (`WorldPublish.ProspectBar`). **Not modelled:** the state field `+0x198`.
- Engine choice: the nearest-to-pivot rule uses the selection (the original's iterates the player interface's list, **Observed**).

## Trade

`TradeSystem`: trader-squad stock/purse/restock, open trade, buying/selling/fencing. Charge,
quality, culture, market, forbidden/stolen factors follow [economy.md](game/economy.md).
A homeless NPC squad whose members wear backpacks keeps its shop goods in those worn backpacks (`Shop.UsesBags`, `TradeSystem.SquadBags`, pack animals first), while a code mod's faction shop or a homeless squad without worn backpacks holds one 18 x 18 `Shop.Stock` grid; in either case its trade window is a copy of the goods without the money items (`Shop.Window`, `ShopView`), which `ArrangeStock` arranges. A housed trader whose template makes no
prisoners or slaves and whose home has stock containers gets a building shop instead ([building shops](game/economy.md#building-shops-observed-decompile)): its goods lie in
those containers and its trade window is a copy of them written back as it changes (`Shop.ForBuilding`, `ShopView`), its own purse rule, the containers' locks opened at each fill. Stock cells stack 50 x an item's `stackable`. A housed squad with vendors that is no
trader has its home's containers filled instead (`FillHome`). A squad without a shop that a Trade line opens a trade with trades from its home's stock containers, its members' worn backpacks, or an empty virtual stock (`StockFor`, [who trades](game/economy.md#who-trades)). A trader on a walk (a caravan's boss) stops for the customer's walk-up and its AI goes on once the trade opens (engine choice; the original holds no trader for a trade). Only members that trade
(`DialogueSystem.Trades`, [who trades](game/economy.md#who-trades)) publish `IsTrader`; the Trade verb and pointer go to one that
answers a talk or has no Trade line (`CharacterSnapshot.TradesWithoutTalk`).
Shop state is hashed; the open trade, the trader windows and the vendor list tables (`VendorTables`: per world and unsaved, as the original resets its list cache with every load, [economy](game/economy.md#building-shops-observed-decompile)) are not, except the buyback receipts (below). A shop is saved on its platoon (`Saving/ShopSave`: a virtual squad shop's stock, bag-backed mark, fill count,
`inventory refresh time`, [economy](game/economy.md#building-shops-observed-decompile)) and kept by a saved platoon that leaves the world; a save without it (the original's) keeps a building shop's or bag-backed caravan's goods until that time and gives a bagless squad shop a fresh fill ([economy](game/economy.md#building-shops-observed-decompile)).
Customer: the original buys into the character window the stock is dropped on (`FUN_140712490`, **Observed**). Meitou keeps one customer; the inventory window shows the lead
selected character, also while trading, except that a trade opens with the customer's window, as the original's, and keeps it until the player selects one
of their characters (`TradeView.HoldsCustomer`; a selection made before the open does not pass the trade, #1760). A buy or sell names the window's character (`BuyItem.Into`, `SellItem.From`, a held item's window; `SellItem.Site` a machine of the player's, which trades for the customer's faction) and the trade passes to them within
`PassRange` 1000 of the trader (`TradeWith`; the original's unflagged item limit, [trading range](game/economy.md#trading-range)); farther nothing moves and "Out of trading range."
is posted. With no window named the trade follows the selection (`FollowSelection`). The view prices the goods of every player character within that reach for its seller (`TradeView.GoodsOf`),
so any of their windows shows sell prices and the fencing prompt and asks before a risky sale. An open trade stays open at any distance, through fights and knock-outs, as the original's, closing with every inventory window (`World.CloseInventories`: caught stealing or fencing, smuggling, a town alarm; [closing a trade](game/economy.md#trading-range)); opening needs the talk range (`DialogueSystem.InTalkRange`, the customer stops there, [opening a trade](game/economy.md#trading-range)), reached by the Trade order's walk (order 12, [order queue](#order-queue): follows the trader, dropped by another order). The context menu's Trade sends the selected standing character nearest the trader.
Transfers and money changes must succeed together. Stealing from containers: [crimes](#crimes-and-bounties). Smuggling: the refusal and event 8 (`TradeSystem.Smuggling`) and the held item's prompt ([economy](game/economy.md#fencing-stealing-and-smuggling)); not built: a smuggler's own answer (read by no caller seen).

Bags (engine choice): a bag trades whole, the same instance with its contents grid, and only empty ("That bag
isn't empty."), since its contents would otherwise go unpriced and unchecked for theft; a bag's contents are not shown as stock. A right click tries
the open worn bag first, even for an empty bag. It then tries a free backpack slot for a bag or `TryEquip` for other goods, then the inventory grid.
A live animal's shut main grid takes no buy, only its bag slot and worn bag do ([animals](game/animals.md#pack-animals)).

Buyback (the original's: [economy](game/economy.md#buyback-during-an-open-trade)): a purchase or sale leaves a receipt on the moved units (`TradeReceipt`, the coins paid per
unit, kept through stack splits); moving them back in the same open trade costs or refunds exactly those coins and clears it. A receipt covers only the first `Units` units of its
stack, as the original's per-item count: moved units top up any stack of their kind with their receipt (`InventoryCommands.Merge`, and the drag join
`InventoryCommands.Join`; two receipts combine in `TradeReceipt.Join`), a growing stack keeps its receipt, units leave a stack receipt first, and a deal prices its buy-back
units at their coins and the rest at the market. A deal mixing the two lands its buy-back units first, so when only some fit, those placed are the ones paid for, and it is
reported to trade observers as two sales. Closing or replacing the trade voids every receipt, moved items' too. Receipts are in the state hash but not saved, so a save made
mid-trade reloads without them, with a different hash.

### Shop pursuit (Meitou only)

**Observed** in `ResidentLeash` and `ShopVendorRespawn.RegisterShops`. The server's `vendorLeash` limits combat, first aid and rescue pickups
for resident NPC shop squads, independently of [vendor respawn](#vendor-respawn-meitou-only). A stocked shop template qualifies, as does a
service vendor in a shop or bar. Town guards in other squads, roaming traders and player shops are unaffected.

The radius is horizontal from the home building's origin. [Vendor posts](#vendor-respawn-meitou-only) get one third, guards (military,
law enforcement or a role with guard duty or Attacking trouble makers) the full radius and other staff two thirds. At the Clans default
of 30 metres this gives 10, 30 and 20 metres respectively. Every interior floor counts. Shop limits take precedence over a boss assignment.

Both the resident and the target must be in bounds. A chase or treatment that crosses the boundary ends and the resident returns home
by the [boss pursuit](#boss-pursuit-meitou-only) rule, resuming normal duties once inside or near home. Self-treatment remains available.

**Verified** in a local Clans game at The Hub (Wanderer, no mods, default radius). With NPC control, ordered the Barman and two Ninja Guards
to attack a retreating Dust Bandit. At 24 m from the bar only the guards engaged. Both broke off as the bandit passed 30 m and walked back.
All three refused at 42 m and engaged a bandit at 8 m. Distances and combat states from the control channel's `world` command.

### Vendor respawn (Meitou only)

A dedicated server's rule, off by default (`--vendor-respawn [hours]`, 0-2400, bare flag or `"vendorRespawn": true` = 12 game hours in [`meitou.server.json`](dedicated-server.md#server-config);
`ServerScaling.VendorRespawnHours`). The original never replaces a lost vendor: a started town keeps what is left of its residents, and only a squad that
lost 60 % at the town's load is made afresh ([pools](#population)). Engine rules (`Population/ShopVendorRespawn`, each roam check, serial):

- Watched: a squad in the world with a shop, a town and a home building, of a faction no player plays, not declared dead, its shop no code mod's.
  Its vendor posts are the CHARACTERs its template plans (`leader` as leader, `choosefrom` as leader when it names none, else as members, `squad`,
  `squad2`) that trade in that role (`is trader`, or their dialogue reaches a Trade line: `DialogueSystem.WouldTrade`).
- Vendors without a stock: a template that keeps no shop (no `vendors`, or no `is trader`) or plans nobody who trades has as its posts the
  CHARACTERs whose talk offers another service: selling or buying slaves, buying animals, the character editor or raising faction rank
  (Shinobi Thieves membership, `DialogueSystem.WouldServe`). In the base data these are the slave shops and slave platforms (`Slaver Boss`:
  `Slaver Shop`, `Slaver Shop w/ workers`, `Slaver Shop (override)`, `Slave platform sales`), Rebirth's `Holy Slave Processing`, the `hospital`
  without `is trader`, `Crab Man Shop`, `Farmer family`, `farm village barracks peasant` and `tinfist hq`. A stocked shop squad with additional
  service posts (`Thieves Guild`'s `Thief Boss` and `Guild Plastic Surgeon`) also has each missing service post restored through `Vacant` (and
  `respawnvendor`) and leashed under `vendorLeash`. A template with neither (a bank) is not watched.
- On duty: a member of a post's record, not replaced, alive, not caged and not carried off by a stranger (the captive split's `CarriedAway`);
  knocked out at home counts. Without one the shop's wait starts (`Shop.VendorGoneHours`), naming the vendor that went (a post's member in the
  squad, else in a squad split off it: given a [lasting id](formats/save.md#character-ids), its record noted); one back on duty ends it.
- After `VendorRespawnHours` game hours (default `GoneHours` = 12 when enabled as a switch; the wait runs on while the town is unloaded, the check needs the squad in its loaded town): a new vendor of
  the missing one's post, else the template's first, is made at a node of the home (`SpawnResident`, a resident's look, body and kit), leading the
  squad when its post is the leader's or it has no leader; a claimed unique record waits. A save's platoon first takes its squad as its own
  (`AdoptSaved`, as a regenerated one: record and name kept, its characters written anew), so the new member is saved.
- The old vendor is retired (`CharacterCold.FormerVendor`): no Trade line or verb, no trade opens with it (`TradeSystem.CanOpen`), nor a slave,
  animal or character editor window (`DialogueSystem.ConversationEffect`), `IS_A_TRADER` false, never rejoins the shop squad (`Rejoins`). A living
  one still in the squad is split off as a captive is (`SplitOffMember`); one out of the world is marked where it is kept (a stored squad, a save's
  platoon as it left or its record). A shop squad the town's regeneration remakes retires the vendor its old shop waited for (`Remade`).
- A replaced vendor that gets free (not held, carried, down, enslaved or fighting) leaves the world for good once no player sees it
  (`PopulationSystem.RemoveReplaced`, each roam check on a server), as does a unique's replaced body: it has no squad to go back to.
  One under a contract stays until that ends: bought from slavery, bailed or freed, it follows the player who did it (#4759).
- A shop squad with nobody left alive while its shop waits is kept to be made afresh, as a `regenerates` one (`KeptWiped`), but stays out of the
  world until the day is up (`ShopVendorRespawn.Holds`); then its template remakes it, the vendor with it. Once its dead have left it too (their
  bodies gone), or if a watched shop squad is emptied before `DeclareDead` runs (such as after `SplitCaptives` or corpse removal), it starts its
  wait, marks itself to be made afresh and goes on as a stand-in with its shop and home (`KeepsEmptied`, `KeepsEmptyShop`), where an emptied
  platoon is otherwise dropped with its record.
  A save keeps it while its shop waits (`meitou vendor gone`, option on, including an empty stored squad in `SaveCapture.WriteStoredSquads`): saved
  with only its dead it comes in held as a boss-respawn squad is
  (`HoldsAwaited`, `KeptForVendor`), saved with no characters it loads as a stand-in marked to be made afresh (`SaveLoader.AwaitsVendor`; else
  such a town platoon stays in the save unmade); either is made afresh once the day is up (the wait read from the save, `KeptShop`).
- Each roam check also checks one loaded, living, started town for standing NPC shop buildings whose shop squad is missing (ignoring surviving
  housemate squads in the same building), starting the town's `SitePools.MissingShopSince` clock (`meitou shop shortage`) and spawning the missing
  shop squads after `VendorRespawnHours` game hours, with their template's slaves. Slaves still in the building's cages go to the new squad instead, also those
  `freeOrphanedSlaves` freed there (`TakeOverSlaves`). A building needs stock containers only for a template that keeps a shop. A squad with nobody
  alive that nothing makes afresh does not hold its building (`GoneForGood`): in a town that never unloads it stays in the world. Nor does anybody
  split off the squad (a caged vendor, a replaced one): the lost squad's captives become the new squad's and its vendors are retired (`Restore`).
  Town recovery fills the living squad of a home before a wiped one.
- A squad with no shop has nowhere to keep a wait of its own, so the same town clock runs for one with someone alive but nobody on duty
  (`ShopVendorRespawn.Vacant`); its new vendor comes when the clock is due, also when it went later than the town's first loss. The old one is
  retired then, in the world or out of it (`RetireSplit`).
- [RCON `respawnvendor`](dedicated-server.md#rcon) advances each eligible shop's wait by `VendorRespawnHours`, starting it first for an off-duty vendor.
  With `--squads`, a missing shop uses the template the building is the home of now (`FixtureRegistry.HomeTemplate`). A pending request is keyed by town, building and template,
  rechecked after the town places its residents and discarded on a server restart.
- Saved: the wait on the platoon, the mark on the character ([save keys](formats/save.md#npc-platoons-meitou-mapping)).

### NPC shopping

Ordinary NPCs share a squad purse. Of these [server options](dedicated-server.md#server-config), only the unwaged allowance is enabled by default.
[Starting wages](game/economy.md#who-trades) normally apply once. Vendor cash follows [restocking](#daily-restock-meitou-only).

- `dailyNpcWages` restores a shopping squad's cash up to the last positive wage in roster order.
  `npcShoppingAllowance` independently sets the target for unwaged shopping squads (2,000 cats by default, 0 disables it).
  The first eligible shopping attempt with matching stock checks the purse once per game day. Surplus cash stays.
  Changing towns or reloading a save gives no second top-up. Player and vendor purses are excluded.
- `npcConsumePurchases` lets NPC shoppers consume a purchase immediately, including at a player counter.
  A full bag no longer blocks the purchase. The seller receives payment and loses one unit as usual.
  Existing inventory is untouched. Trade observers receive `Delivered = false`.
- `npcPriceCeiling` (default `0`, disabled; proposed `150`) rejects NPC purchases at player counters and their linked shop-stock storages priced
  above that percentage of the normal unit market price (`Market.StackPrice` with `Trader.None`), before any daily shopping top-up, payment or stock
  change. Human-to-human prices and single-player worlds are unaffected.

### Player market cleanup

Opt-in dedicated-server rules (all off by default; single-player worlds unchanged), configured in
[server config](dedicated-server.md#server-config). All cleanup leaves physical counter stock, sale prices and faction funds intact.

- `marketOrderExpiry` (default `0`, disabled; proposed `7` real days) expires inactive player shop buy orders and rejects trades against them.
  Activity timestamps (creation, edits and partial fills) persist per counter under `meitou shop order times`
  ([save keys](formats/save.md#house-market)). Legacy orders without a timestamp are stamped when first seen while the rule is enabled instead of
  expiring immediately. Filled orders are removed.
- `hideUnfundedBuyOrders` hides buy orders the owning faction cannot afford at least one unit of, caps advertised and matched quantities to whole
  affordable units (across merged counters in the same settlement), and invalidates `MarketListingCache` whenever a shop owner's balance changes.
- `suspendAbandonedShops` suspends player shops owned by dissolved factions or factions inactive for `abandonedHouseReclaim` real days
  (`PlayerRoster.IsInactive`), removing them from market listings, town notices, townsfolk sales and customer trade panels while preserving their
  `Enabled` flag, prices, orders, goods and funds. Shops resume automatically when a member reconnects or the owner reopens the counter. Invalid
  counters (destroyed, removed or transferred) are dropped and their open panels closed.

### Property upkeep

In **Properties**, faction leaders may confirm a return of an owned house, including its furniture and stored items.
Unlist it first and resolve any pending reclaim, house lease or active inn rental. The server rechecks ownership, recipient and price.

- **Sell back to city** returns a purchased NPC-town house to its city and makes it available for purchase again.
  `townHouseBuyback` defaults to 75% of the current city price, including the faction multiplier and the ruin discount (a ruin's, and one's that is not
  rebuilt yet), rounded down to whole cats. The city sells it on at its state then, the same before and after a save.
  Zero disables city buybacks. The ledger records a house sale and the Economy dashboard records a `city_buyback` inflow.
- **Return to owner** gives a house in another player's outpost back to its current owner for free, independently of the city setting.

Dedicated servers charge `townPropertyUpkeep` (default 2%, 0 disables) on the reference value of player-owned NPC-town real estate
once per game day. This includes registered purchases, takeovers and admin-placed town houses. A leased house bills its landlord.
Separately, `outpostUpkeep` charges a fixed daily price per active player-built outpost at its current tier. Clans defaults to
250, 500, 1000 and 2000 cats for tiers 0 through 3. Other modes default to zero. Hibernated outposts and placed towns are excluded.
Both fees apply only to factions with at least one online member at midnight, unless `offlineUpkeep` is enabled.
With `realDayBilling` (`--real-day-billing`), property upkeep, outpost upkeep, house leases and inn rentals bill per real UTC day (24 real hours) instead of per in-game day.
Sellers receive the full price for counter sales and filled purchase orders, including in player towns.

- `Construction/PropertyUpkeep` initializes without charging, then bills elapsed days at midnight. Fractional cats carry per faction.
  Payment is capped at available cash. A shortfall clears the fraction and incurs no debt. The last billed day and fractions persist
  in [the house market save](formats/save.md#house-market).
- **Properties** shows today's actual payments and shop receipts. Faction payments are divided in proportion to daily fees. The admin map groups
  the same figures per faction at each marker. The daily report survives saves and resets at game midnight.
- **Plots → Fee ledger** shows the tier schedule, each outpost's tier and daily fee, and the assessed value and percentage fee for
  each taxable house, including rented-out houses. The daily estimate precedes fractional carry and the cash cap.
  The history shows the last 64 settlements per faction across saves, including rent, refunds and house market transfers.
  Income, expenses and net cover the retained rows. Older receipts retain their original deductions.
- **Payment notices** combine upkeep and recurring rent by payment type between deliveries and report amounts actually paid or received.
- **Telemetry** records `property_upkeep` outflows and gross sales under `npc_shop_sale` or `player_shop_counter`.

### Daily restock (Meitou only)

A dedicated server's rule, off by default (`--daily-restock`, `dailyRestock` in [`meitou.server.json`](dedicated-server.md#server-config);
`ServerScaling.DailyRestock`). The original restocks a shop `vendors refresh time` game hours after each fill
([economy](game/economy.md)). With the rule (`Trading/DailyRestock`):

- NPC shops restock at midnight each game day regardless of trading or the template interval. A delayed refill still schedules
  the next midnight. Player faction shops keep their template interval.
- [Animal sellers](game/animals.md#buying-animals) replenish their own squad's non-unique animals up to a fresh template roll
  (`Population/AnimalRestock`). Living animals count even outside the sale range. Town replacements spawn at home, travelling ones
  at the seller. A squad returning after midnight catches up once when a seller is on duty. Old saves without a
  [stock date](formats/save.md#npc-platoons-meitou-mapping) get that check on first load. New squads keep their initial roll until midnight.
- The trader window shows the remaining in-game time (`(in-game)`) beside the money box (`TradeView.RestockHours`, protocol 30).
  Building shops restock even with players inside, waiting only while a container window in the building is open or a stock item is held
  (showing 0 once due).
- The [saved deadline](formats/save.md#npc-platoons-meitou-mapping) preserves an overdue midnight on load.
  Other deadlines align to the next midnight.

### Per-player vendor cats (Meitou only)

A dedicated server's rule, off by default (`--per-player-vendor-cats`, `perPlayerVendorCats` in
[`meitou.server.json`](dedicated-server.md#server-config); `ServerScaling.PerPlayerVendorCats`). The original has one player and one purse per
trader ([economy](game/economy.md)); with the rule one player's sales no longer empty a trader for everyone:

- Each player faction (a clan's members share it, as they share their cats) trades with its own share of an NPC trader's purse: the squad's money
  plus what that faction's trades put in or took out since the last fill, never below 0 (`Shop.PurseFor`, `TradeSystem.ShopMoney`, `PayShop`).
  Every trade path pays through it: drops and drags, buy and sell, learn in place; the trader window shows that faction's amount.
- A fill sets the squad's money and drops every share (`TradeSystem.SetPurse`), so each player starts from the fill's purse again.
- Wages, NPC trades and dialogue still move the squad's money, which every faction's amount follows.
- Shops of a human faction (a code mod's) keep one purse, that faction's money. Saved: the shares on the platoon
  ([save keys](formats/save.md#npc-platoons-meitou-mapping)); hashed with the shop.

### Boss respawn (Meitou only)

A dedicated server's rule, off by default (`--boss-respawn <hours>`, `bossRespawn` in [`meitou.server.json`](dedicated-server.md#server-config);
`ServerScaling.BossRespawnHours`, 0 to 2400 game hours, 0 = off). The original never brings a dead unique back
([unique characters](game/factions-squads-towns.md#unique-characters)). Engine rules (`Population/BossRespawn`, each population look, serial,
after the unique states are refreshed):

- The timer covers death, imprisonment and unconsciousness. Campaigns still count only death and imprisonment (`UniqueEntry.Away`). The clock
  (`UniqueEntry.AwaySince`) starts at the look that first finds any of these and ends when awake and free.
  An unloaded unconscious NPC keeps its clock but must still be unconscious after offscreen healing on load. Death while imprisoned does not
  restart an NPC's clock, while a player's imprisoned recruit starts its clock only once dead.
- Never timed while alive: a unique belonging to a human player (`PlayersOwn`: the body in the world is a played faction's) and the uniques
  of the templates' `prisoners` (imprisoned by the data); once dead, both are timed too (including recruited uniques). Never timed at all: a
  unique whose `unique replacement spawn` is itself. Both `CHARACTER` and `ANIMAL_CHARACTER` uniques (such as Great White Gorillo, King Gorillo
  and Southern Hive's King) return, with animal age rolled from the template's `animals` / `animals2` entry.
- Due (away for the option's hours), in this order:
  - a town's own NPC squad in the world whose template names it (`leader` as leader, `choosefrom` as leader when it names none, else as member,
    `squad`, `squad2`, `animals` as leader when nothing precedes them else as member, `animals2`; not a campaign's, a mod's guest or a captive's
    split-off squad). Prefer a living squad in a loaded town. A captive can keep a squad active elsewhere, so wait for its town to load.
    The unique returns to its home building, else a town guard node or town centre (`AdoptSaved`, `SpawnResident`), leading if its post is
    the leader's. A wiped squad returns as a whole with its boss.
  - else such a squad out of the world (an unloaded pinned platoon): it waits for the squad to come in, as a loose-item slot waits for its zone
    (a regenerating platoon releases its due uniques before rebuilding, `BeforeRegenerate`);
  - else a started non-player town whose current resident (including housemates) or bar templates name it (`TownHome`, covering solo recruit
    squads dropped after recruitment or a save): made in a fresh pinned squad there once that town is loaded (`SpawnTownUnique`), waiting while
    only unloaded started towns match;
  - else (roaming and campaign squads only, unvisited towns, or a town taken over): its entry is erased, so the next squad made from a template
    naming it makes it through the create gate.
- A boss left waiting (wiped home, home out of the world, or only unloaded started towns matching) is due again at the next look and walks the
  same order. The town scan reads which towns hold saved squads from one pass over the platoons per look (taken again after a return that makes
  or erases a unique) and builds a town's resident and bar tables only when its or its faction's lists, with their templates' housemates, name
  the boss at all.
- When a boss returns to a squad with a home building (`MakeAt`, `MakeInTown`, or a regenerating platoon via `BeforeRegenerate`), that building's
  placed loot (`ItemSlots.ResetBuilding`: existing slot items despawned and slots refilled) and stock containers (`TradeSystem.ResetBossHome`:
  every item including uniques cleared, any `HomeRefill` clock ended, regular stock and special items refilled, and missing town artifacts
  restored via `UniqueRespawn.RestoreForBoss`) are reset. This skips shops, player-owned, emptied or ruined buildings and buildings with an open container.
- World states, campaigns and dialogue count a dead or held unique as alive once it returns or its entry is erased.
  A town replaced meanwhile stays replaced, and a town's load checks its `override town`
  list before its residents come in, so a unique whose absence replaces its own town loses its home unless the server also runs
  [no takeovers](#no-takeovers-meitou-only).
- The old body, dead, held or unconscious, in the world or out of it, is a unique no more (`CharacterCold.FormerUnique`): it stays where it is (a captive in
  its cage, a corpse where it lies), the unique table neither binds nor releases it, and it never rejoins its squad; a living one still in the
  home squad is split off as a captive is (`SplitOffMember`). So a held unique exists twice from its return. A `unique replacement spawn`
  stand-in made meanwhile stays a member.
- While a unique of its template is away and timed, or held alive/imprisoned by a human player, a town squad with no one alive is kept to be made
  afresh as a `regenerates` one is (`KeptWiped`: the unload's drop, `declareDead`, a save's platoon of only dead, `HoldsAwaited`), so the unique
  has a squad to come back to; so is one whose unique is among its dead but died since the last look, not timed yet (`LostUnique`: the unique
  killed last). It leaves the world without its bodies that are still in the loaded zones or in view, each split off into a squad of its own
  (`SplitBodies`; a shop squad waiting for its vendor too), so a lone boss carried off does not hold its home in the world.
  If the boss becomes due while a wiped home squad is still loaded in its town (including with carried or caged corpses that never decay or
  unload, or before loose-corpse decay), `RemakeWipedHome` splits off its remaining bodies and converts the home into an unloaded regenerating
  stand-in at the town site so it rebuilds with the boss on the next activation.
  Once its dead are cleared away it stays a stand-in out of the world (`KeepsEmptied`, as a shop squad waiting for its vendor does, pulled back to
  its home town so a carried-off boss does not strand it in the wild) rather than being dropped, and is made afresh at its next activation, with the
  unique once due (`HomeOutOfWorld` clears `AwaitsLeave` and returns every matching regenerating stand-in to its town so duplicate or carried-off
  stand-ins cannot block the return). Saved, it is a town platoon with no
  characters; with the option on, a load makes such a platoon whose template names a returning unique that is timed, away or has no entry (the unique
  table is read before the platoons) a stand-in to be made afresh (`SaveLoader.AwaitsBoss`, as `AwaitsVendor`) instead of leaving it in the
  save, where the unique, once due, would find no home and its entry be erased with no squad left to make it (#2887).
- Saved: the clock and the player mark in CAMERA, the old body's mark on the character ([save keys](formats/save.md)), and non-`FormerUnique`
  player uniques are bound back to `world.Uniques` on load (`SaveLoader.LoadPlayerPlatoon`). A save without a clock starts an away unique's at
  the first look after the load.

### Boss pursuit (Meitou only)

**Observed** in `ResidentLeash`. Servers limit [bosses and guards](#boss-guards-meitou-only) to a horizontal pursuit radius around the boss's home
building (`--boss-leash <metres>`, `bossLeash`, default 500, range 0-500). Zero restores unrestricted pursuit. Guard boosts are independent.
A pursuing squad still in the world keeps its boundary when the town unloads. Roaming squads and player characters have no limit.

New fights and retargeting require both fighters inside the radius. If either leaves, the defender disengages and runs home. An idle defender
challenged from outside also returns. It ignores new fights until within 10 metres of home or half the configured radius, whichever is smaller.
The return uses ordinary movement and leaves injuries intact.

### Boss guards (Meitou only)

A dedicated server's rule, off by default (`--boss-guards <factor>`, 1 to 10, 1 = off, and `--boss-guard-respawn <hours>`, 0 to 2400 game
hours, 0 = never; `bossGuards`, `bossGuardRespawn` in [`meitou.server.json`](dedicated-server.md#server-config);
`ServerScaling.BossGuardFactor`, `BossGuardRespawnHours`). The original makes a town squad once, at its template's size
([population research](game/factions-squads-towns.md)). Engine rules (`Population/BossGuards`, each population look, serial, after the boss
respawn):

- A boss at home: a unique that is alive (`UniqueEntry.Away` false, so not dead, caged or carried off), no player's, standing in a town's own
  NPC squad (`BossRespawn.IsHome`) that has a home building and whose template names it, its town loaded. A bar squad has no home building,
  so a recruitable unique in a bar has no guards.
- Its guard squads: that squad, and the squads of its template's `housemates` in the same building. A housemate squad with no one alive
  counts as gone; while fewer than the entry's `v0` stand there and no platoon of the template is out of the world or coming in, each one
  gone is made again from its template in the building, in the host template's faction (`PopulationSystem.SpawnTownSquad`), when its
  `world state` conditions hold.
- A lone boss (`BossGuards.Lone`: its template has no housemates and plans nobody but uniques, and does not trade) also has every other
  resident squad of its town that is of its squad's faction, has a home building and does not trade; each building the town houses such a
  template in (`ResidentHomes.Assign`) that stands and holds no living squad of it gets its squad made again, when the town houses that
  template now (`PopulationData.ResidentAdmit`) and its `world state` conditions hold. A template trades when it says
  `is trader` or plans a vendor (`ShopVendorRespawn.KeepsTrader`, the vendor posts). **Verified** against the base data (every TOWN's
  resident templates and their housemates read with these rules, a trader told by `is trader` on the template or a member's record): only
  `cat lon` in Cat-Lon's Exile has such guards, the 120 Stormthralls of `ash dome mob`; the other lone unique templates trade (`Cornelius`,
  `Farmer Camp Suspicious`), are of another faction than their town's squads (`mourn hq`, `mega gorillo`) or are alone in their town
  (`teds tower`, `immortal king`).
- A guard squad's size: for each entry of its template's `squad`, `squad2`, `animals` and `animals2` that is no unique, the top of the
  entry's range under the squad size setting (`SquadFactory.Most`) times the factor, rounded; living members of the entry's record count
  towards it, entry by entry. The leader and the `choosefrom` picks stay as made.
- Short guards are made as a resident of the squad's home is (`SpawnResident`, after `AdoptSaved` so a save keeps them), at most 4 a look
  over all bosses (`BossGuards.PerLook`; a squad made again comes whole).
- Town pools (`PopulationSystem.GuardsMade`): a guard made within its template's most, and a squad made again, go back into the pool the
  squad's template is in, up to its desired max; a guard beyond the template at the first fill raises the desired and the current max by
  one, as a made resident does. So boosted guards neither use up what the town's other squads are made afresh from
  ([pools](#population)) nor drain it as they die.
- The first fill needs no wait (`UniqueEntry.GuardsBoosted`, set once the guards stood at size), on a world made before the rule too. After
  it the look that first finds them short starts the wait (`GuardsShortSince`); they are made again once it is the respawn hours old, and it
  ends when they stand at size or are short only of what cannot be made. With 0 hours they never are. While the boss is away nothing is made and the wait is dropped; a unique made
  again by the [boss respawn](#boss-respawn-meitou-only) has a new entry, so its guards are filled at once.
- Saved: both in CAMERA ([save keys](formats/save.md)); hashed while set.

### Nest respawn (Meitou only)

A dedicated server's rule, off by default (`--nest-respawn <hours>`, `nestRespawn` in [`meitou.server.json`](dedicated-server.md#server-config);
`ServerScaling.NestRespawnHours`, 0 to 2400 game hours, 0 = off). The original never makes it again at its place; a load gives the group another
nest instead ([save](formats/save.md#wiped-out-nests)), which a server with this rule on does not do: its `ded` nests stay through a restart and wait.
Engine rules (`Population/NestRespawn`, each roam check, serial, loaded or not):

- Its clock (`SitePools.WipedSince`, game hours) starts at the check that first finds the nest `ded` and ends when it stands again; `tod`
  restarts with each load, so it does not time the wait.
- Due: `ded` is cleared and the roaming pool set to a new nest's (0.7 × its desired max), whatever it grew to meanwhile. The nest's own rules
  then make its squads: its next load fills it, a loaded one makes a squad a turn, none with a player character within 1250.
- It waits while an outpost of a player's faction reaches the nest (centres within the outpost's radius plus the nest's `size radius`), and
  never comes for a nest with no `roaming squads` or whose new pool is below one member. A nest found wiped out again starts a new clock.
- With `--relocate-nests` (`relocateNests`, default off), freely placed nests wait for their zone to load, players and cameras to clear
  the old camp and a walkable spot in the same zone and biome at least 1250 units away. Each check tries up to 16 spots, avoiding players,
  cameras, towns, outposts and other nests. The outpost check applies at the destination. Fixed-marker and ungrouped nests respawn in place.
  Moving a camp resets discovery for every faction and moves its furniture without granting fresh loot.
  Whoever its cages held goes free, a prisoner out of the world meanwhile when it comes back (`PopulationSystem.CampGone`).
- Saved: the clock in the nest's state ([save keys](formats/save.md)). A save without it starts a `ded` nest's clock at the first check after
  the load.

### Loot respawn (Meitou only)

A dedicated server's rule, off by default (`--loot-respawn <hours>`, `lootRespawn` in [`meitou.server.json`](dedicated-server.md#server-config);
`ServerScaling.LootRespawnHours`, 0 to 2400 game hours, 0 = off). The original lays a camp's items once
([nest debris and loot](formats/zones.md#nest-debris-and-loot)) and fills a home once ([building shops](game/economy.md#building-shops-observed-decompile));
loose-item slots and trader shops respawn by themselves and are not touched.

- **Camp loot** (`Population/CampLootRespawn`, one standing camp a roam check, serial): a camp's items are the ground items it laid
  (`GroundItem.Camp`); a loaded save's, read with a `persist` handle and lying within 2 (X/Z) of a place the camp lays at (a `debris` item of
  that record), are its again. The site's clock (`SitePools.LootSince`) starts at the check that first counts fewer items than the camp lays and
  ends when none is missing; once the option's hours old, as many places as items are missing, each with none of its items at it, get a new
  item (the `loot spawn` rolls salted by the hour). A nest's clock waits while it is unloaded. The places of a home's nest go when a player buys
  the home; places in a zone the save has a file of (`NestDrop.Fresh` false) are laid by this rule only.
- **Homes** (`Trading/HomeRefill`, `TradeSystem.RefillHomes`, each trade check, serial): a player's window opening on a town building's
  container starts the building's clock unless one runs; the option's hours later the building is filled again and the clock ends.
  - Filled again: every stock container is emptied of all but its unique items, whatever a player left there, then the template the building
    is the home of (`FixtureRegistry.HomeTemplate`: the one it carries, or the home's own when it
    [carries a housemate's](game/factions-squads-towns.md#whose-template-a-home-carries)) rolls its vendor lists and spreads them as a home's first fill does, without its special
    items, for the faction owning the containers; the used containers holding something are locked again. No squad is needed: a home whose
    residents are dead fills too.
  - It waits while a container is open or a stock container is unregistered. Players can stay inside.
  - Never filled, the clock ending at the next check with nothing done: a building with no stock container, a human faction's, a bought or
    ruined one, a shop a trader's squad still keeps (it restocks itself) and a template that stocks nothing. A shop whose traders are all dead or
    gone is filled from their template (`LostShopTemplate`).
  - Each container of a building whose clock runs publishes the hour (`ContainerSpot.RefillDue`, protocol 31); the pointer over it shows
    "Refills in:" with the in-game time left (`(in-game)`) and "Items left inside are removed." (`PointerView.AddPointerRefill`).
  - **Guarded labs** (`--guard-lab-loot`, `guardLabLoot` in [`meitou.server.json`](dedicated-server.md#server-config), off by default;
    `Population/LabLootGuard`): while `--loot-respawn` is on, due container refills at Ancient Labs (`51398-rebirth.mod`, squad
    `51397-rebirth.mod`), Swamped Lab (`51383-rebirth.mod`, squad `51399-rebirth.mod`) and Infested Lab (`51400-rebirth.mod`, squad
    `51401-rebirth.mod`; **Verified** in `rebirth.mod`) wait until the site is loaded with no player character within the site radius or
    300 units of the building (keeping the refill clock running and saved across unloads and restarts), then restore any missing non-unique
    spider defenders (`Robot Guard Spider`, `Small Spider`, `Spider` races) from the original resident plan into the existing living squad
    (counting conscious and unconscious spiders) or one recreated squad after a wipe before refilling containers. If defenders cannot be
    restored (pending platoon, another household occupying the home, or spawn failure), the refill defers; ownership changes, destroyed
    buildings and world-state overrides are respected.
- A refill destroys the [lost blueprint recovery](game/loot-recovery.md#recovery)'s tracked copies in the cleared containers as a shop fill
  does, and its own blueprints are not tracked.
- Saved: the camp clock in the nest's or town's state, the home clock in the building's state ([save keys](formats/save.md)).

**Verified** (2026-12-13, `--server --no-gpu --new-game` runs with the option at 0.05 h, a seated character driven through the control channel).
A home, the three respawn options on: the container of the Hub house `20.32:24-Newwworld-INGAME`, picked and opened, kept its stock for the two
game hours its window stayed open, and within two more after it closed held a new roll, its five notes still there once each. A camp, loot
respawn alone: the three items laid at the Dust Bandit Camp by Tower Of Ninjas stayed three over three game hours; one picked up (an Empty Grog
Can) had another item (Hashish) at its place within two game hours, and the three stayed over the next three.

### Unique respawn (Meitou only)

A dedicated server's rule, off by default (`--unique-respawn <hours>`, `uniqueRespawn` in [`meitou.server.json`](dedicated-server.md#server-config);
`ServerScaling.UniqueRespawnHours`, 0 to 2400 game hours, 0 = off). The original gives a town's [artifacts](game/economy.md#artifacts) out once
and stocks a template's special items on a first fill only. Engine rules (`Trading/UniqueRespawn`, one town a trade check in turn, serial):

- Should hold: the artifacts a new game gives the town (`PopulationSystem.GivenArtifacts`; none while its own list is still to be given out),
  and the `special items` / `special map items` of the template each building is the home of (`FixtureRegistry.HomeTemplate`). Holds: the
  unique items in the stock containers of its buildings that no human faction owns (not a bought or ruined one's). Units are counted over the whole town by kind (the record; a weapon's
  model and maker too), the special items first, then the artifacts from the lowest level up; so a unit moved between the town's containers
  is not missing, and a kind short of units gets its lesser ones back.
- A town is looked at only while loaded with every stock container registered and no trade open on one of its building shops.
- The town's clock (`SitePools.UniquesSince`) starts at the look that first finds a unit missing and ends when none is. Once the option's
  hours old, the town waits for players to close all containers in those buildings. Each missing unit is then made and put back without
  clearing anything: an artifact for a building drawn among the first ones worth at least as much, by the template each is
  the home of now, into its first stock container that takes it, strongest lock first (`PutBackArtifact`); a special item into its home's containers, a
  shuffled one first. The containers holding something are locked. A unit no container takes is not made and is found missing again.
- A unit a player took and still holds is missing all the same, so uniques multiply under this rule, by one set each period at most.
- Saved: the clock in the town's state ([save keys](formats/save.md)).

**Verified** (2026-12-13, a `--server --no-gpu --new-game` run with unique and nest respawn at 0.05 h, the character outside the building): the
containers of Tower Of Ninjas' one building, three unique items among them (two Ancient Science Books, a Holed Sabre), stayed as they were over
five game hours; after one book was taken, one unique book was in another of its containers within four game hours, nothing else had changed,
and nothing did over the next four.

**Verified** for the saved clocks (2026-12-13, the same kind of run with the three options at 3 h): a book taken from that building's opened container
and an item picked up at the Dust Bandit Camp, saved an hour and a half later (the three keys were in the save's files) and loaded by a new server:
nothing differed after the load; within four game hours the building held a new roll, a unique book was back and the camp's place had an item.

### Bar recruit respawn (Meitou only)

A dedicated server's rule, 24 game hours by default, 0 to disable (`--bar-recruit-respawn <hours>`, `barRecruitRespawn` in [`meitou.server.json`](dedicated-server.md#server-config);
`ServerScaling.BarRecruitRespawnHours`). In the original, bar squads spawn once when a town is built and are not tracked in the resident pool, so on
a multi-clan server bars empty out permanently. Engine rules (`Population/BarRecruitRespawn`, on the roam check, serial):

- Only living, started, loaded non-player towns are checked, and only bar squad entries whose template includes characters (skipping animal-only
  squads such as Lost Town's Megacrab or farm animals) and names no `unique` character or animal across `leader`, `squad` or `animals` (unique
  recruits stay governed by `BossRespawn`).
- When a town has fewer living squads of a generic bar entry than `PopulationSystem.BarCount` rolled for it, `SitePools.BarRecruitsSince` starts
  (saved as `meitou bar recruits since`). Once `BarRecruitRespawnHours` game hours elapse, missing squads spawn at the town's guard nodes or centre
  (`PopulationSystem.SpawnBarSquad`) with fresh RNG keys and the clock clears.
- A squad whose template picks its recruit from `choosefrom list` counts as short once no living member is of a record on that list, and gets a new
  non-unique pick as its leader (`AddRecruit`). `Recruits list Empire` needs it: one recruit and 1 to 3 `UC Bar patron`, who stay
  when the recruit is hired and open no hire dialogue (**Verified**: the templates in the base data; **Observed**: every Talk with a drifter in a
  live server's dialogue log opened a hire dialogue or the surgeon's, none with a patron).
- **Bar recruit despawn** (`--bar-recruit-despawn <hours>`, `barRecruitDespawn`, default 48 game hours, 0 to disable; `ServerScaling.BarRecruitDespawnHours`):
  unhired non-unique bar recruits (characters in a town's generic bar squads whose dialogue can join the player's squad, excluding patrons, surgeons,
  mercenaries and uniques) stamp `meitou bar recruit since` on first sight and despawn once that many game hours elapse while conscious, free, out of
  combat and with no player's character within 300 units (`NpcRedress.NearRange`). Despawning removes the recruit (and empties/despawns the squad when no other living NPCs remain) so `BarRecruitRespawn` frees and refills the
  slot with a fresh town-appropriate recruit.

### Town recovery

Dedicated server rules in [server config](dedicated-server.md#server-config). Timers use game hours, with 0 disabling each rule.

- Each population sweep checks one loaded, living town. The original seeded home and housemate plans set the targets. Occupied player homes,
  destroyed buildings, missing shop squads, vendor posts and pending platoons are skipped (living shop squads still replenish missing non-vendor
  guards and civilians). Living squad members count even when unconscious or carried; one put in a cage
  has left the squad and counts as missing (a police chief replaced that way is a former one: he keeps no desk and does not go back). A squad at or over its planned size gets nobody, except for a
  post of its template (`leader`, `squad`, `squad2`) of which no one lives: a dead police chief returns to a station with as many guards as the plan or more.
  A police station (a template with a police post) is no shop, though its chief's talk trades (the wanted posters): all its posts are filled here.
- A town replaces missing guards after `townGuardRespawn` (72): residents of any `NPC class` but civilian, trader, slave and bandit, so also a
  thieves' guild's boss and thieves, slavers and Shek warriors (`TownReplenishment.ComesWithGuards`). A household that is made again comes with its template's `slaves`, or takes over those its cages still hold. Bounty and bail dialogue posts and law enforcement
  leaders use `policeRespawn` (48). Dead unique officers go through the unique respawn registry. Other uniques retain their own rules.
  Each eligible town restores one missing civilian every `civilianRespawn` hours (8 by default, up to three per game day).
  Each group times its first observed shortage independently.
- Each missing or permanently crushed NPC limb gets the cheapest compatible prosthetic by base price after `npcProsthetics` (72).
  No regrowth. Combat, captivity, being carried and being away from its squad (as for [NPC redress](#npc-redress-meitou-only)) delay fitting.
  Existing prosthetics stay equipped. The Holy Nation is skipped (its guards respawn through town recovery instead).
- Free, conscious town residents beyond twice their home radius, of the town's centre and of their squad's own building (Black Desert City's
  robotics shop stands far outside the town's circle), who stay within five metres while idle, wandering or trying to walk
  return to town after `npcReturnHome` (24). Combat, orders and other tasks interrupt the wait.
- `prisonerDecay` (12) expires dead NPC prisoners in their cages through normal corpse removal, including removal vetoes.
  `freeOrphanedSlaves` (true) frees NPC slaves and breaks their shackles when the last confirmed captor dies.
  Unconscious or unloaded captors alone do not trigger it. Cage locks remain separate.

### NPC redress (Meitou only)

A dedicated server's rule, 24 game hours by default for ordinary NPCs and 72 game hours (3 days) for unique bosses, 0 to disable either
(`--npc-redress <hours>`, `npcRedress`, and `--boss-regear <hours>`, `bossRegear` in [`meitou.server.json`](dedicated-server.md#server-config);
`ServerScaling.NpcRedressHours`, `ServerScaling.BossRegearHours`). In the original an NPC stripped by the player stays so, and on a shared
server towns fill with naked, unarmed people. Engine rules (`Population/NpcRedress`, on the roam check, serial):

- A player's character taking worn clothing, armour or a weapon off an NPC or unique boss (a right-click take or a drag, down or standing) notes
  the emptied section and the hour in `CharacterCold.Stripped`; each later take from it or gift to it by a player starts the hours again.
  Taking any single worn piece (partially looted) starts the timer. Backpacks, prosthetics and carried goods are not noted, nor what NPCs take.
- Once the hours are up, the noted sections that are still empty get gear rolled from its CHARACTER record as a new one's is
  (`CharacterAssembly.WearNewGear`, up to `MaxRolls` rolls, as one can leave a section empty), and bolts with a crossbow when it has none.
  Sections it never wore anything in stay empty.
- It waits while the character is dead, down, carried/kidnapped, imprisoned, enslaved or fighting, and while a player's character is within
  300 units (`NearRange`). Recruited characters never re-gear. The hours run on while the character is out of the world.
- It also waits while the character is away from its squad (`PopulationSystem.AwayFromSquad`): a captive let go that has not gone back to it, or
  one with most of its living squad mates in the world farther off than the rejoin distance (about 3226 units), so two taken together wait
  too, or one without any, or split off its squad, and outside its home town: the last of a wiped squad kept somewhere is not dressed there.
- Unique bosses (not `FormerUnique`) use `bossRegear`; ordinary NPCs use `npcRedress`.
- Saved as `meitou stripped` and `meitou stripped since` ([save keys](formats/save.md)).

### No takeovers (Meitou only)

A dedicated server's rule, off by default (`--no-takeovers`, `noTakeovers` in [`meitou.server.json`](dedicated-server.md#server-config);
`ServerScaling.NoTakeovers`): no `override town` entry ever wins (`PopulationSystem.Winner`, asked by the town's load, the off-screen pass and
a code mod's `CheckOverrides`), so no town changes version or owner through its world states. A town a save already replaced stays replaced,
and one replaced but not repopulated yet still gets its new residents. World states themselves are answered as ever (dialogue, campaigns).

### Fixed NPC relations (Meitou only)

A server's rule, on by default (`--npc-relations-change`, `npcRelationsChange` in [`meitou.server.json`](dedicated-server.md#server-config),
turns it off; `ServerScaling.NpcRelationsChange`, `World.FixedNpcRelations`). In the original a deed moves the victim's faction's relation
towards the doer's for any two factions ([deeds](game/factions-squads-towns.md)), so two NPC factions sharing a town drift into a war that
empties it. Engine rule (`PlayerRelations.Fixed`): while both factions are no human's (neither the player's nor a clan), nothing the game does
changes their relation or their war flag: deeds (`Event`), a witnessed crime and dialogue's `change relations` (`Add`), DECLARE_WAR and END_WAR.
They keep the values of the data or the save. Relations with a human faction change as ever, and the operator's own change (RCON `relation`,
the debug menu: cause `Debug`) still applies. A single player's world has no such rule.

### Resident NPCs stay out of town guard fights (Meitou only)

A Clans server rule, on by default (`--npc-ally-town-fights`, `npcAllyTownFights` in [`meitou.server.json`](dedicated-server.md#server-config),
turns it off; `ServerScaling.NpcAllyTownFights`, `World.NoNpcAllyTownFights`). In the original, when a player allied with a town-resident NPC
faction (such as Shinobi Thieves) commits a crime and town guards attack them, the residents' `Protect allies` goal (`15` / `288`) attacks the
guards, pulling both squads into a self-renewing `TEMP_ENEMY` and Assault-bounty brawl even when faction relations stay fixed at `0`. Engine rule
(`AiSystem.SuppressesAllyTownFight`): an NPC resident of a non-player town does not use `Protect allies` to attack a non-hostile NPC of the host
town's faction (or its allies) on behalf of a human-faction ally. Defending that ally from outside enemies (such as Fogmen) and defending the
resident's own faction still work as normal. Inactive in Co-op and single player.

### No boss assassination (Meitou only)

A dedicated server's rule, off by default (`--no-boss-assassination`, `noBossAssassination` in
[`meitou.server.json`](dedicated-server.md#server-config); `ServerScaling.NoBossAssassination`). In the original any character is knocked out
from behind or kidnapped by the same skill roll ([stealth knock-out](game/combat.md#stealth-knock-out),
[kidnapping](game/carry-loot.md#kidnapping)). With the rule (`CarrySystem.BossImmune`, the one place it is asked):

- A boss is a unique character in the world (`UniqueCharacters.IsBoss`: the unique table holds its handle, as the
  [boss loot claim](#boss-loot-claim) reads it; recruitable uniques and unique animals too) that is no player's character. A unique's old body
  after a [boss respawn](#boss-respawn-meitou-only) is none.
- The stealth knock-out's chance against it is 0 (`EvaluateChance`, read by the swing's roll and the published figure): the order still
  runs, the swing misses as any miss does (the victim's line, the alarm, the assault, the miss's XP).
- A kidnap of one that is not down (a sleeper) never takes (`KidnapChance(World, int, int)`, read by the arrival's roll and the published
  figure, shown as 0); a down boss is lifted as ever (the original's 100).
- The seat is told per shown character (`CharacterSnapshot.BossImmune`): the pointer's chance label over it shows its 0% (red, as any 0) and a
  second row, "Bosses cannot be assassinated on this server." ([pointer chance label](game/ui-input.md#pointer-chance-label)).

### Shopkeepers of the player's faction (Meitou only)

The original's squad factory fills a shop only for a faction that is not the player's (a faction test, `+0x250 == 0`, gates both fills,
[building shops](game/economy.md#building-shops-observed-decompile), **Observed**). Meitou gives one when a code mod asks (`SetSquadShop`; the
contract a mod relies on, the money rule included: [modding](modding.md#registration-surface)). Engine rules:

- The shop is always a squad shop (`Shop.Stock`), never a building shop, with the terms of the named template or of none (`TermsOf`); a player
  squad has no town (`Squad.Town` -1), so prices have no culture price or market factor.
- It is open while the squad is independent and keeps its own purse (`TradeSystem.FactionShopOpen`). A member publishes `IsTrader` while it is
  alive, uncaged, awake and not fighting (`TradeSystem.KeepsFactionShop`; a sleeper or fighter would refuse the trade, `CanOpen`): the
  own-character menu then offers the paid Trade (`OpenTrade`) before its other rows, and the quick right click on a standing one trades, as with a
  trader with no line to say.
- `Parties` lets a trader of the player's faction trade only while its squad's shop is open and the customer is not of its squad; `TradeWith`
  and `Sellers` leave the trader's squad out, so the shop never buys its own keeper's goods.
- A sale is never caught as fencing and nothing is illegal there (`FenceOdds` 1, `IsIllegal` false): the original's fence chance is 1 for a
  trader of the player's faction and its smuggling check reads only a trader of another faction
  ([fencing](game/economy.md#fencing-stealing-and-smuggling), both **Observed**).
- Fills and restocks (`StockFactionShop`, `Refill`): a template that is a trader's with vendor lists fills the stock when the shop is made and
  restocks it on the shop pass once its time is due and a member lives; `RefillSquad` leaves the purse alone and takes the fill's money stacks
  out of the stock.
- Ending (`SetSquadShop` off, `TradeSystem.DropUnownedShops` after a load without the owner mod, or `RemoveSquadCommand` on an emptied squad the
  player leads again): an item the player holds from the shop's window goes back into it, an open trade closes once the window is written back,
  and every stack goes into the living members' inventories in order (a live animal's shut grid takes none, `InventoryCommands.MainClosed`);
  what fits nowhere lies on the ground ahead of the first living member, or with none where the squad was made (`Squad.Position`), with a
  message saying how many stacks. A squad whose keeper died stays with its stock stored until the mod or one of those ends it.
- Saved on the player platoon ([save](formats/save.md#player-platoons-meitou-mapping); only for a squad of the player's faction), hashed with the
  squad (the shop, its owner and template).

## Dialogue

`DialogueSystem` (game facts: [dialogue](game/dialogue.md)). The context menu's Talk To (only when a dry run of the line pick, every chance above 0 held and dice and memo put back, finds something to say) sends `TalkOrder`: the
talker walks up (60 units, engine choice; 60 s to arrive), the NPC going on with what it does, then it is turned once to face the talker, event 1 fires and the NPC's dialogue set (record, squad
template, leader role; `DialogueDatabase`) is chosen from by score, line checks and a seeded pick. The NPC line is said (text, tokens and
word swaps, effects at once); passing replies become choices, an NPC-side child a single `[...]`. The host opens `Kenshi_ConversationPanel`
modal, which pauses the game; `DialogueChoice` and `EndConversation` apply between ticks at speed 0; effects that order fights are deferred
to the next tick. A free hostile target is attacked instead; a caged one (kept in its cage, #737), a diplomat (`Diplomat`), or a state-1 slave (`SlaveState == 1`), hostile or not, is talked to (#1899).

- **Effects built**: locks, interrupts, `change relations`, trade, relations, the three attacks, take and give money, faction rank (DA 35, read by DC 10), the surgeon's editor
  (paid by the line, `EditCharacter.Paid`), assign and clear bounty, lock this dialogue, DA 37 / 38 (a campaign's phase), `trigger campaign` (`PopulationSystem.TriggerFromDialogue`: the rules in
  [campaigns](game/factions-squads-towns.md#campaigns); `world state` conditions read the live states, whose `player ally` / `player enemy` a talk asks of its own player's faction and a campaign of the player whose town is its target, not the first player's), recruiting (DA 3 / 18, `DialogueSystem.Recruit`), crowd
  triggers, `give item`, `change AI` and `AI contract` (`Ai.ChangeAi`, `Ai.StartContract` with the target: `Blackboard.MissionTarget`, followed by goals aimed at the
  squad mission through `AiMind.FollowTarget`; on its end the leader's `contract end talk passive`), DA 25 / 53 (`FixtureRegistry.TagEscaped` / `FreeSlave`) and DA 29
  (`ArrestSystem.ArrestFromDialogue`), DA 43 (the bail list, [Arrest and jail](#arrest-and-jail)), DA 13, 14, 19-21, 23, 28, 54 (`DialogueSystem.Acts`); the rest is listed in [dialogue](game/dialogue.md#meitou-design).
- **Orders** (`DialogueSystem.Acts.Order`, `PlayerOrders.Give`, one-shot, the receiver's queue cleared unless noted; DA 6 / 7 / 34 / 55 / 57 stop the
  speaker first, `BodySystem.Stop`; rows and receivers in
  [dialogue](game/dialogue.md#effects)): DA 2 gives the speaker squad's leader 102, DA 16 / 17 the speaker 164 / 165 and DA 34 / 7 280 / 19 (`Dialogue.DialogueOrders`,
  `Ai.EngineOrders`); DA 6 / 57 101 and DA 55 248, none to a player-faction speaker holding an order (`PlayerOrders.Holds`); DA 33 67 to the target when the speaker's
  task is idle, DA 52 67 to the speaker for each other member, DA 56 29 to the target's position queued behind each member's orders. 102 and 165 act out as
  `CharacterTask.Talk` (`ApproachQueue`, `TownStalkers`: one task through the walk and the stand), 164 as the follow (`TalkFollowers`); a record goes once its order no longer runs, a
  talk act-out still on the character stood idle and the talk's follow target cleared (unless a later follow of the same character runs); 101 / 248 fight the member
  `AiSystem.AssaultTargetFor` picks (`CombatSystem.EngageOrder`) and repeat for the next until none is left. A building purchase gives each resident of the squads
  moving out 19 to the new home, or 22 without one (`AiSystem.Rehome`; the leader walks the patrol step's points, the others follow it).
  A conversation's or bubble's start turns its NPC or speaker once to face the other and stops no one.
- **Events from other systems**: `DialogueEvent` (deferred to the next tick) fires an event at an NPC as bubbles, or a given DIALOGUE (the contract end talk);
  first aid, shackles and the release rounds send them. The police's spotting fires 44 at once (`FireEvent`, which says whether a line was said).
- **Sight pass** (`Perception.SightSystem`, its own system after the dialogue, run while its event lines are on; [sight](game/dialogue.md#ambient-conversations)):
  one sensed character per update turn gets the sight events (3, 27, 34, 59, 66, 67) and the crime events (`SightCrimes`: 45, 36 / 40, 17, 9) in the
  original's order; the crime events cut into a running conversation (`DialogueSystem.CutIn`). Every event is refused by the starter test
  (`ConversationStarters`, [firing an event](game/dialogue.md#firing-an-event); event 1 skips ambient starters when `World.TalkOverStarterFix` is on). Crime and arrest test worlds have no dialogue, so no sight pass: their
  engine fallbacks stay (the escapee's arrest, slave catching's tag and 36, the witnesses' trespass).
- **Recruiting** ([facts](game/dialogue.md#recruiting)): at the `max faction size` cap the line "It looks like your squad is a little full." is
  posted and the conversation ends; otherwise the speaker leaves its squad (its leader passes to the first member left) and joins the player's
  active squad (the first selected player character's, else `Player.Squad`, else the talker's), or a new "blank squad" squad when that one has
  `max squad size` members: player faction, role Squad1, NPC class Adventurer (as every player-faction character, `CharacterAssembly`), player
  default orders, speed mode Free (2), no AI mind, stopped, its save link dropped (a save writes it as a new member of the player's platoon).
  Its dialogue becomes the player set (`DialogueDatabase.SetFor`). DA 3 ends the conversation and opens the editor in recruit mode
  (`EditKind.Recruit`: free, race and gender kept). Every piece a recruit carries loses its `uniform` faction (`ItemInstance.Uniform`, as the original: [recruiting](game/dialogue.md#recruiting)).
- **Conditions**: every DC is computed (slavery: 59, 61, 62, 64; faction trust 3; tech level 12; town levels 73, 74; strength 21 / 22
  `CombatSystem.Rating`; outnumbered 39 `BodySystem.Senses`; walls 49, 57, 58; training dummy 70); 6, 15, 34 and 51 always pass, as the original's; DC 69 HAS_ILLEGAL_ITEM (the gate guards' inspections) checks the culture's `illegal goods` ([dialogue](game/dialogue.md#conditions)), posting each find (not on the Talk menu's dry run, once per carrier and item per game hour: engine choice). IN_MY_BUILDING uses the squad's home building, falling back to the speaker's location building (`SightMap.LocationBuildingOf`, the original's `Character::isIndoors`), and compares it with the subject's location building; IS_INDOORS the sight map's building.
- **Squad memory** (`SquadMemory`, `DialogueSystem.Memory`; [facts](game/dialogue.md#squad-memory)): per squad and character a time and long / short tags, the player faction
  sharing one long-term entry; DC 18, 20, 23 and 52-55 and the aggro scan (TEMP ENEMY / ALLY) read it, the effects and event-1 ends write it; it stays with a squad's platoon while the squad is out of the world and is saved on the platoon (`MemorySave`) ([engine choices](game/dialogue.md#meitou-design)).
- **Speech bubbles**: `WorldSnapshot.Speech` lists the lines on show (`SpeechBubble`: speaker, text, large font); `PlayerInterface.AddSpeech` draws them over the head. Sources and engine choices: [dialogue](game/dialogue.md#meitou-design).
- **Personality**: the save's `personality` when above 0, else rolled as the original does from the character's (else its faction's) PERSONALITY record, with Meitou's own random draw (`Personality`, [facts](game/dialogue.md#enums)); a save writes it, rolled for the save (not kept) when nothing asked yet.
- **Engine choices**: a childless NPC line shows `[Leave]`; a reply leading to another reply offers it alone; number keys pick choices. A choice whose picked text is empty and that has no cost is not offered (**Verified**, `FUN_140680130` list loop); with none left the original ends the conversation, Meitou keeps `[Leave]` for the first offer.
- **State**: last use per line, permanent chance rolls, event counters, squad memory, interrupts and the open conversation are hashed, not
  saved (as the original, except the squad memory, which it saves on the platoon; the faction global trust and war flags it saves under `meitou` keys, [save](formats/save.md#faction-trust-war-flags-bed-rent-and-turrets)). Locks are on `CharacterCold.DialogueLocks`, hashed while set, saved as `lok*` (`DialogueSave`).

## AI

`AiSystem`, blackboards/minds, package/task data: slot/class/time/weight selection, homes/beds/nodes,
patrol/bar/shop/sleep/retreat/contracts, combat stances and off-screen roaming jobs. Data and
TaskData semantics: [ai.md](game/ai.md), [ai-tasks.md](game/ai-tasks.md). Wars and prisoners: [campaigns](#off-screen-tier),
[hostility](#hostility-and-relations), [kidnapping](#kidnapping), [captives](#captives) and [arrest and jail](#arrest-and-jail), each with its gaps; residents
off screen only come back where their schedule puts them ([off-screen tier](#off-screen-tier)). Hash blackboards/minds/jobs when present.

### Package classes

`PackageClasses.Of` maps the `signal func` ([ai.md](game/ai.md#package-classes)); `Blackboard` runs the original's slot walk with the class rules of `AiSystem`
(`IPackageRules`: start, finished, started, ended, may lead). Built: plain, retreat, patrol, bar, contracts, and
(`AiSystem.Packages.cs`) the wandering trader (16), passing-by assault (29), occupation (30) and refugee (22: a slave-led squad of fewer than 3 flees to the nearest other town of its faction, a broken one joins a healthy squad there, `SquadManagement.Merge`) as decoded, and the campaign classes
(war 19, 20, 32 and the defence 31; only a campaign gives them in the data) with their finished tests ([ai](game/ai.md#package-classes)); they start only as a
campaign's override (engine choice: the original's can-start is always true, so a template slot listing one would start it; none does in the data). The war
classes finish once their platoon is out of its campaign, and the war assault (20, 32) marks every member "ordered" on the package cadence whoever moves the squad, and the first step after it stops running clears the marks
(`AiSystem.StepWar`, so a blow at one books no Assault, [economy](game/economy.md)); the defence's start sets its mission and target town (the player town nearest
the leader), and the war classes' start (`AiSystem.WarStart`) the campaign's target as mission town, the lead platoon as a follower's mission target
(`Blackboard.WarLead`) and the off-screen jobs 5 / 6 (`PlatoonJobs.WarJob`); a war assault's squad roams its target town (engine choice).
- **Current town** (`Blackboard.InTown`, on the package cadence before the choice): nearest town by X/Z, placed towns by `TownSite.Radius`, player towns by their
  own (`PlayerTown.Radius`); entering one fires the leader's ENTER_TOWN; the town a squad starts in counts as entered (engine choice: no line for every squad a town makes).
- **Trader**: as the original (stay, chooser, states, leave rule); the leader's WANDERING_TRADER goal walks to the town by its plan's 53 (`TownTravel`: the
  squad's town, `SquadTown`, at the original's speed rule, with its detour and exits, docs/game/ai-tasks.md "Town goals"), members follow. Engine choices: a town's own squad never
  starts it (Meitou unloads a town's squads with it); a bar package of a squad that is not a town's own takes the bar of the placed town it is in, none in a player
  town. **Observed** (headless, Hub area, 150 000 ticks): a slaver squad reaches the Hub, waits 7.5 h until 06:00 and leaves for Skinne.
- **Assault and occupation**: the squad fights the town's faction (`Squad.War`) and roams the town (its wander centre; RUN_AROUND_TOWN_LOOKING_FOR_PEOPLE acts as
  patrolling); engine choice: the members' posts move into the town, so idle, node and bed goals stay there. The faction clocks (`AiSystem`, hashed once set) are
  not saved, as the original's. An occupier is persistent, as the original's: kept out of the world by every switch (site unload, sector move past its count, a save's
  platoon), saved `persistent`, and when it comes back in the player town it goes on occupying while the town has gates (`Blackboard.Resume`: mission town and enemy again, no line; the town is the one it is made in;
  its members' minds come after, so each takes its post round the town as its mind is made, not where it was saved);
  **Observed** (headless, an owner save with starving bandits occupying an outpost, Faithful switches): they occupy again on load, unload when the players leave
  and come back occupying;
  a save's wild platoon is AI-run like the wild sites' own squads. The occupation's intruder, cage and food goals: [Town duties](#town-duties); its bed goal (153, 1 to 9 h; not the leader's) takes a bed of the occupied town ([beds](game/locks.md#beds)); a member whose bed is taken rests beside it, one in a town without beds at its post. Campaigns read only the loaded occupiers (`AiSystem.Occupied`; they need a player within 1250 of the
  town, so it is loaded). **Observed** (headless, Stack area, a starving-bandit mob put into an outpost with 3 player characters): the assault starts, the
  occupation follows 0.1 h after the players are knocked out. No fight started in that run (the aggro's sight of sandbox characters there was not looked into).

### Autonomous player squads

Meitou only (the original's player platoon holds only its faction's `AI fallback`, none in the base data,
[ai](game/ai.md#other-records-that-touch-the-ai); asked for as the RE_Kenshi "Squad Autonomy" plugin's base). `Squad.Autonomous`
(`SetSquadAutonomy`) opens a player's squad to `ChangeAi` / `StartContract` (dialogue's `change AI` on it too); `SquadAutonomy` holds the rules.
- **Minds**: its members keep their player-faction minds (`AiMind.PlayerSide`, [decision step](#decision-step)) on the ordinary route
  (`AiSystem.ThinkPlayer`); only the role list is the package's (`AiSystem.PlayerSideRoles`) and the board the squad's (`PlayerSideBoard`). The
  switch, either way, drops the members' minds and the schedule step gives fresh ones; off also drops board and saved AI. An AI-started task ends
  (one in a bed lies on).
- **Precedence**: the one ladder's ([precedence](game/ai-tasks.md#precedence)): orders, a committed stop above priority 2, the second list,
  the urgent job pass, tier 3, a committed stop above 1, the full job pass, tier 2, a committed stop above 0, tier 1, the default task. A package goal is held while its task is the think's own (`PlayerSideHold.Holds`, `AiMind.Owns`) and ends at an order, an
  urgent job or a higher goal; a code mod's goal type in the package's role list is weighed too ([engine goals](#engine-goals)). Not reached this way: the goals whose
  looks take NPC minds only: 204 (`ArrestGoals`), the warden goals (`WardenGoals`), the kidnap goals (`KidnapGoals`), the loot goals
  (`LootGoals`), the cage escapes (`AiSystem.CagedMind`); the race goals off the chooser's rungs (`Ladder.OnRungs`).
- **Home** (`SetSquadHome`, `Squad.AssignedHome`): a town building (its town becomes `Blackboard.Town`, so town goals, turrets and workplaces are
  that town's) or a player-built building, stood in for by a `TownBuilding` with `RuntimeKey` = the site id and no spots. A player-built home that
  is not complete counts as none; one removed is forgotten. A purchase does not evict an autonomous squad. Beds: the home's layout beds, else the
  complete beds the player placed in it (`BuildSite.Parent`, one per member, `SquadAutonomy.HomeBed`), else the player bed search. A player-built
  home has no indoor volume: "inside" is within the home radius.
- **Outpost as town**: a complete player-built home in an outpost the squad's faction owns makes that outpost its town (`Blackboard.Outpost`, the
  player town's number, beside `Town` = -1; `Blackboard.HomeTown` is either kind; derived from the home on each settle, not hashed or saved).
  "At home town" is within its radius (`PlayerTown.Radius`) and going home with the home unreachable walks to its centre; a patrol package
  starts there after 8 hours in it, as in any town ([package classes](game/ai.md#package-classes)).
  The town goals' finders ask by `Blackboard.HomeTown` (`TownPlaceIndex.Of(CampaignTown)`); an outpost's
  places exist only while some squad has it as its town, and take only the outpost owner's buildings. **Engine choices** throughout:
  - **Locks**: on a walk the AI started for it (`AiMind.Owns`), a member keeps to the player's locks (`SquadAutonomy.KeepsPlayerLocks`): it has
    no way through a locked door or gate of a building the player owns (`LockSystem.WayThrough` gives none, so the planner finds the
    destination shut and a walk that meets one stops there, without "It's locked."), and nothing the AI does unlocks it. A closed, unlocked
    door it passes is opened as for any walker and left open. A player's order or job to the member goes through as for the player's
    characters.
  - **Wandering** (37): draws among the outpost's complete, standing, public player-built buildings with an interior that stand on their own
    (no wall or gate) and whose doors are not all locked, in the walker's zone, and walks to the drawn building's origin on any floor, ending
    within reach of it (a player-built building has no general nodes; an outpost's shop is walked to the same way). A walker whose building the
    player locks on its way draws again, so it does not walk on to the locked door.
  - **Gate guard** (180): with no gate home, the outpost's complete player-built wall gate (`is wall gate`) nearest the squad
    (`TownPlaceIndex.OutpostGates`); the guard stands 15 from its first door leaf on the outpost's side, facing out (`GatePost.Inside`), so it
    never passes through the player's gate, where a placed town's guard stands on its door's outer side. The lock rounds never open or lock a
    building the player owns. A player-built home is never the squad's gate home (its stand-in is no gate), so a squad living in the player's
    gate guards the nearest gate this way and its other members take none of its posts.
  - **Sitting** (275) and **reigning** (255), while the member stands within the outpost's radius (an outpost inside a placed town's radius
    offers none: the placed town is taken first): the complete chairs and thrones the player built there in a public building whose doors are
    not all locked, or standing on their own, each public itself too (`BuildSite.Public`, true unless set; the seat's Open to public toggle;
    `OutpostSeats`; owner the building each stands in, else its own; a chair facing its table as the player's chair does), never training
    dummies (the members are on the player's side). The town and owner gates are a placed town's (player side: a town of the player's faction).
    A character operating a piece by an order or job reserves it while walking there too. The player's characters come first: the player's Use
    order and Sit job do not count a member's sitting as using the chair (`SquadAutonomy.YieldsSeat`).
    `IdleSeatPolicy` checks these permissions at discovery, claim and act-out; the serial schedule drops invalid holds and cancels their AI walks or
    sitting tasks before movement, independent of the package cadence (`TownPlaceClaims.RevalidateSeats`, after the systems' schedules, and again
    in the AI's slow world on the package beat, on every tick in a server's world with `PackageSpread`). Every claim is checked on each pass:
    code mods' filters and furniture policies are asked each time, the operators are stamped again before it, and the member's life, squad and
    hold have no change counter. Code mods may also reserve chairs and thrones from any autonomous seating goal (including placed-town and
    bar/home furniture) with the `IIdleSeatFilter` ([modding](modding.md) "Autonomous seat reservations"); explicit mod seating reserves them
    while walking but is not blocked by the idle rules.
- **Outpost work**: the outpost's complete, standing buildings of the workers' functions (MINE, RESEARCH, REFINERY, CRAFTING) are its workplaces for
  goals 189 / 190, stand-ins known by their site id (`TownPlaceIndex.OutpostWorkplaces`), but a research bench while no research is current (the
  finder's `couldIOperate`, slot `0x500`, refuses it through `dontNeedWorkRightNow`, `FUN_1402995e0`, **Verified**), and `AiSystem.PickWork` / `HoldsWork` skip a growing watered farm in a town or outpost (`FarmBuilding::dontNeedWorkRightNow` `FUN_1400f6e00`, `ProductionSystem.FarmNeedsNoWork`, **Verified**); the player-flag gate lets the
  faction's members work there (`WorkAllowed`). A worker's research adds to the tick's bench contributions before the player's operators'
  (`ProductionSystem._townResearch`), and a queued craft is worked as by the player's smith. 189 takes and operates only a powered machine (state 93). A worker runs the player's own machine (`ProductionSystem.TownWorkOf` gives
  it for a stand-in; no `townwork:` machine is made) and empties and stores its output as a town worker does ([NPC town
  machines](game/buildings-production.md#npc-town-machines)). Operator
  slots are shared across placed-town and outpost workplaces: explicit operators fill the AI's (`ReserveWork`, refreshed every tick in
  `StampJobWork`), the AI's holders, active workers and pretending layout-workstation users count against orders and jobs (`OperatorsOf`), a
  member on a player job holds no AI slot, and `TownOperate` / `WorkMachine` enforce `max operators`.
- **Independent** (`SetSquadAutonomy(id, true, Independent: true)`, `Squad.Independent`; cleared by `SetSquadAutonomy(id, true)` and with
  autonomy; refused for the last squad the player leads): the player does not lead it. Its members stay the player's faction (counted by
  `max faction size`) but cannot be selected (`SelectCommand` skips them, the selection's upkeep drops them), so they take no orders from the
  interface, and a click on one inspects it as another faction's (the snapshot's `IndependentSquads`); its right-click menu keeps the own
  characters' Bodyguard, Follow and medic rows but offers Pick Up only while it is down and no inventory row (nor the free Trade, 26; a member of
  a squad keeping a [faction shop](#shopkeepers-of-the-players-faction-meitou-only) offers the paid Trade). Only the menu holds the
  inventory back: it is an own character's (`CarrySystem.CanBeOpened`), so an `OpenLootOrder` opens it beside the selection's and items move
  and are worn as between own characters, and a held item dropped on a member in the world is given to it (`HeldItems.Give`); it has
  no squad tab, is not on the squads screen or Tab, the squad commands (move, rename, reorder, remove) refuse it, and it does not count against `max squads`
  (`SquadManagement.LedSquads`). A squad that becomes independent leaves the orders it had, as by the stop key (`SquadAutonomy.DropOrders`;
  engine choice): nobody can select its members to end one, and Rest and Bodyguard never end by themselves. Jobs stay. Saved as `meitou independent`.
- **Owner** (`SetSquadAutonomy(..., Owner:)`, `Squad.AutonomyOwner`, saved as `meitou autonomy owner`): the manifest id of the last code mod that
  switched it on naming itself (a command naming none keeps it). After a load, before the first tick, a squad whose owner is not running (not
  installed, refused or failed to start) is switched off and loses its home, with a notice (`SquadAutonomy.DropUnowned`, from
  `GameMods.DropUnownedAutonomy`); one with no owner stays as saved.
- **Engine choices**: the sleeping desire and state 72 (fully rested) read an autonomous member as an NPC (with the player stand-in its sleep
  goals would never plan).
- **Not built**: the outpost's turrets as targets of the turret goals 149 and 222 (the player's turret job, `AddJob`, mans them with the player turret's power and
  research; the AI's town turret post applies neither), its guard posts (157), bars and relaxing (a player-built building has no nodes, bar
  designation or tables); a work building; the contract's mission target over a save (as NPC platoons).

### Planner

`TaskPlanner` runs the original's search ([ai-tasks](game/ai-tasks.md#planner)) over `TaskDataTable` (all 253 rows) for the
goals the engine acts out. The think orders each tier's goals by score, leaves out one whose list A holds, and takes the first
whose plan succeeds (`TierRungs`); `AiMind.Plan` holds it leaf first (hashed) and `AiMind.Step` its first step. A goal planned by
steps (`PlanContext.Stepped`: one whose row acts or has an effect, not acted out by an engine system) keeps its plan as the original does
([precedence](game/ai-tasks.md#precedence)): each think first runs the plan step (`PlanSteps.Run`: the running step ends by its class's finished
test and its list A, a walk once the next step can run, else by the goal's hours or its own list B; the next starts, a row that does not act
skipped while its list A holds; with none left the goal goes), and the current goal with a step left is kept without a new plan
(`AiSystem.Kept`). Engine choices: the original's per-frame test runs at the think, and a walk's end (followed or given up,
`MovementSystem.EndWalk`) asks the think at the next tick; a walk or stand step is planned again at each think to where the act-out walks
(`AiSystem.FollowsWalk`: the spots move with the package cadence's claims), but one that would turn a walk under way back home (19 Going
home after it, where the kept plan walks elsewhere) is dropped and the walk goes on, as the original never makes a running plan again
(`AiSystem.TurnsBackHome`; **Observed** headless on #2182's save: 43's walk round a ruin to its stool left the home's reach, 19 turned it
back, and it paced between the two); a task an engine
reaction or an NPC's engine start runs that is no step of the plan (`TaskFinished.EngineRow`, `AiSystem.Displaced`) ends the goal, gives it no
continuity and is the running task the finished tests read, as the original's own goal and job for it would be. The goal's
act-out does the walk and the goal's own action; steps of their own are getting out of bed, sheathing and drawing a weapon (one think each,
then dropped from the plan, so a plan a committed goal keeps goes on to its next step instead of repeating it), putting a carried body down (69
`Task_PutDownObject`, the only provider of `!47`: the serial step starts the put-down order's task, `AiSystem.PutDownForSteps`; the step ends by
its list A once the hands are empty), going home (19, the GoHome walk),
entering its home building (156, the same walk at the home's own height, so it ends on the ground floor's room and not on an upper level over the home's point that is no indoor volume, where 107 never held: engine choice, **Observed** on #1369's save), leaving it (200, to A + (A − B) × 1.1 of the home's first door,
the outer point taken as the side away from the building's origin, until outside), getting near a target (40, a walk to within 10) and the way
through a locked door the walk meets (80 / 78 unlock, 287 / 81 bash, 76 pick, 285 cut; `AiSystem.TakeDoorStep`, worked by the lock system, its list A
on the door, `RowStates` 52 / 54 / 56; [locks](game/locks.md#doors)). A plan
whose first step is neither the goal nor a step the engine carries out (`AiSystem.Carried`, or a row its [engine goal](#engine-goals) registered) fails. Engine choices:
- Each character plans with its `Repertoire.Of` category (4, 0x40 crippled or staying low, 0x10, 1, 0x20 animal; so a crippled NPC has no stand-up row and crawls away under threat). Restricted rows (lockpicking, cutting, opening gates) are open to every character whose faction is not the player's, as in the original ([planner](game/ai-tasks.md#planner); the orders-step flag is not planned here). With the held states below, none is ever needed on the way (their states 90, !54, !114 hold), so this changes no plan today; `IPlanWorld.Squadless` keeps its old name for it. A row without a finder wants its effect for its own target. At most 64 nodes per search.
- A node is made once per row and target (the original allows four copies), so the ancestor-repeat test never fires; a child already
  closed is skipped rather than accepted from the node.
- The kept plan's steps count as queued.
- Finders: the spots, beds, seats, turrets, towns and (rows 113 / 114 / 242) the ditch storage ([ditching](game/ai-tasks.md#ditching)) the act-outs already pick, at the floor point the walk ends on (`PlanContext.Find`), and an [engine goal](#engine-goals)'s rows' finders, desires and unevaluated states, asked of its system; other finders find nothing,
  so such goals do not plan. Rows on the way have their `TaskProfiles` desire, else 1. The exception is DEFEAT_SQUAD 101, whose plan is the goal alone: the finder's
  pick (`AiSystem.AssaultTargetFor`, [ai-tasks](game/ai-tasks.md#combat-goals)) is sent as an `AttackOrder` by the serial step and the combat system fights it.
  SELF_PRESERVATION 32 is the other exception: its plan is `[35, 32]` when `SelfPreservation.Runs` (a crippled NPC, or one with no working arm, under a threat), else `[13, 32]` on its own attacker (row 13 on itself, `AiSystem.SelfDefencePick`, started as the combat goals' fights below), else none;
  35 is acted out by `FleeSystem` on the AI's request as the goal's task, which ends with the goal ([ai-tasks](game/ai-tasks.md#combat-goals)). State 26 is wired (staying low, playing dead, in a bed; not crippled).
- States (`PlanContext.Holds`): location, distance, bed, sitting, home (18, inside `Home` or `OwnHome`, or within 20 units, or 60 when nest-camp furniture stands around a ruined home; `PlanStep` walks `GoHome` and stops pretend work on a `MoveOnFreeWill` step queued before `GoHomebuilding`), home town, town, weapon drawn, weapon carried
  (`hasWeapon`), carrying, a first aid kit carried (23), the immediate threat (39, `CombatSystem.ImmediateThreat`), deep water (139), a leg down that could be fixed (103, `MedicalState.LegsMessedUp`), inside the home building (107, `AI::iAmInsideTargetBuilding` for a non-building target) and strangers in a private home (141, so a resident does not
  go to bed with one inside; [stranger states](game/ai-tasks.md#stranger-states)) are evaluated; power (93) is the target machine's (`ProductionSystem.MachinePowered`: a town's machine by its level town's generators;
  true with no machine; a seat target, the claimed piece, by the claim: [town goals](game/ai-tasks.md#town-goals)); moving, getting up, arms, buildings, doors, gates, machine operator slots and readiness are held true (movement and the lock rounds deal with doors, gate guards' gates included; the bashers' `DoorPlan` evaluates them); the destination's accessibility (59, 168: [locks](game/locks.md#doors)) and the package target (131) are evaluated; 123 and 136 are false, as the original's evaluator; machine empty inputs, output full and jammed (62 to 64) are evaluated for a `Targets.Machine` target (a player's
  machine; no finder gives one yet, the town workers' buildings are level data, [Blocked output](game/buildings-production.md#blocked-output)); every other state is false.

Combat goals (`AiBehaviour.Fight`, `AiSystem.Fights.cs`; [combat goals](game/ai-tasks.md#combat-goals)): 16, 21, 144 and 34 attack whom their finder picks (`AggroSystem.FindFoe`:
the looker's entries seen or heard at its last look, a player squad's shared sightings among them (`SharedSightings`, [summary](game/perception.md#summary)); 34 `FindTroubleMaker`), 143, 15 and 288 the attacker row 13 finds
(`CombatSystem.BestAttackerOf`, within 150, a shooter within its gun's range) of the mate or ally with the highest fight threat (`CombatSystem.FightThreat`), and 32 Self preservation, when it does not run, its own attacker
(row 13 on itself, `AiSystem.SelfDefencePick`). They are chosen like every goal; the think writes only its own
mind's request (`AiMind.FightGoal`, `FightTarget`) and stands, or moves to a pick beyond 50 m first (`ClosesIn`), and `SendFights` (serial, slot order) defers the fight for the next tick (`AttackOrder`, the goal's provenance; a defence for
the protect goals and 32), logs it with the aggro system's fights (not 32's) and asks the starter's squad mates to think (not for a fight that ended without a target choice and starts again on the same target, [leaving a fight](game/combat.md#leaving-a-fight)); a later starter of the same pass picks again with the fights started so far counted
as attackers (the original's choosers run one after another). That fight is the AI's own (`AiMind.FightFrom`): `Holds` keeps its fighter, which thinks in it but acts nothing out
(`InFight`): the current combat goal or 32's fight keeps the fight, another of them chosen starts its plan's first task over the AI's own (`FightOver`: its fight, or the move to a pick beyond 50 m), Self preservation's run or a goal 35 asks the flee step, any other goal makes `LeaveFights` (serial) end the fight, and the next tick acts it out.
Every NPC with a mind runs the full ladder on whatever task (`AiSystem.ThinkNpc`): whatever it is on competes at its own rung (a duty or Medic goal
at its tier with its continuity, a job at its rung, the fight's 32). Over a task an engine system runs (`ActOverEngineTask`; the AI does not hold it): in a fight it did not
start (a dialogue's, an assault's, a duty's, aggro's) a combat goal or 32 becomes the fight's goal (`InFight`), any other winner leaves it to its starter; elsewhere a combat
goal's fight or a run replaces the task (a run's goal becoming the current one first, `Install`, so the flight goes on as its goal's; a treatment ends first for a fight on a pick beyond 50 m, `AskFightOverTask`), the goal whose act-out it is goes on, and a treatment (a medic job's or a Medic, splint or Fixing Legs goal's) ends for any other
winner (`LeaveTask`; on its own Fixing Legs treatment only for an urgent one, **Observed**); the engine's other tasks (a crime's, a lift, a dialogue's, an errand's walk)
stand for orders or goals not put on a rung, so they wait, and a job or second-list entry that wins starts nothing over them; a winner not taken up leaves the
current goal's plan as it was (`KeepPlan`). Think-again asks
(`AiMind.Replan`, engine stand-ins; the original's replan requests are the [decision step](#decision-step)'s): a sighting of the look (the looker, and its mates within 2 R once in a look's turn a squad: `Squad.SightingQuietUntil`), a new enemy sensed by a fighter in its own fight, an alert (the attacked NPC with its fight
off, the squad mates of the attacker and the attacked), a mate's fight start, the end of its own fight (`CombatSystem.EndFight`) and of its walk (`MovementSystem.EndWalk`); else
the 15-tick cadence. A new enemy is acted on one tick after the look that sensed it (look at T, think at T+1, fight from T+2); so is an attack (alert at T, the attacker a threat at once). Any
other character the AI does not hold (on an engine's flight, carried) starts no fight. Every non-player squad has full minds, one whose template lists no AI packages
included: its members weigh 14, 32 and their race's and faction's lists and stand idle otherwise ([squads without packages](game/factions-squads-towns.md#squads-without-packages)). An NPC without a mind (no squad, or between a dropped mind and the next schedule step) runs
only its orders and jobs and does not fight back (every character has goals in the original). An NPC whose order runs (`DecisionSystem.Ordered`) is left alone: its think acts
nothing, no goal pre-empts it and its fight requests are dropped; it thinks again as soon as the order no longer runs ([order queue](#order-queue)).

**Platoon blackboards** (**Verified**: every loaded platoon is visited by the faction slow step, whose Platoon slot 27 runs the blackboard `FUN_1402732b0` with the slot walk `FUN_140272570` and the war-manager check; wild, town-own, roaming, campaign and traveller platoons alike). `AiSystem.Runs` admits every non-player squad, so a roaming or campaign platoon's squad has a `Blackboard` (package choice on the package cadence, in-town tracking, saved `currentPackage` / contract / replacement applied through `Attach`); it claims no building of its own (`PlatoonOf`). Who moves the squad: a loaded platoon acts out its package's goals itself, as in the original, so its members get full minds (a member that joins the squad between two package cadences gets its mind at the next schedule step, `AiSystem.NewMinds`, as the original sets up every character's AI at its spawn, **Verified** `FUN_140581770` → `FUN_140621b70`) and the population orders no loaded leader (`PopulationRoaming.StepTrip`): a caravan stopped in a public outpost shops at its counters (**Observed** in Meitou: two loaded platoons under `hang out in a bar` bought out a stocked counter), a patrol walks its sectors round its own town, a town's guards out of their town go back to their posts (**Observed** against the original with the harness: a slaver caravan stays together and carries its captives within about 1.5 game hours). A platoon a code mod holds (`HoldPlatoon`) is held off screen only (no trips, its stand-in moved by the mod): loaded, its members run full minds as any platoon's (**Observed**, by reading `AiSystem.MindAndCrowd` and `PopulationRoaming.StepTrip`). A campaign's squad has full minds like any other (its phase package, below; a platoon a campaign drafts while loaded gets its blackboard on the next package cadence). A member obeying a master squad (slave state 1, `AiSystem.ObeyedRoles`) plans with its master's Slave list (as every character has goals in the original), so a squad's captives follow their slaver instead of standing where they were enslaved (#904). Off screen every stand-in follows its package's job (a held one the mod's travel); at unload the stand-in's target is a travelling package's mission town (`AiSystem.BoardMoves`: a `Travel` goal, or 192 Delivering slaves, the shipping package's leader goal, while a mission town, destination or refugee target is set). A patrol package lays no route: its leader's PATROL goal walks sector to sector ([patrol task](game/factions-squads-towns.md#off-screen-world)). A member with no home building has no node for the node goals (20, 47, 38, 268): their finder searches only the home's node list (`FUN_14099e920` → `FUN_14038c2f0`, **Verified**; the level data places no node outside a building, **Verified** by a survey of the merged load order's level buildings: 0 of 11708), so their plan cannot run and the next goal is chosen (`AiSystem.NodeGoalFindsNothing`). A platoon leaving the loaded box (`ZoneActivation.InLoadedBox`) is released after the grace period, and the blackboard goes with the squad (its saved state to `stored.Ai`).

**Campaign phase package** (**Verified**, `FUN_140272570`, `FUN_140272240`, `FUN_14026a110`): on each visit a loaded campaign platoon whose war-manager record gives a package (pt1, pt2 or retreat; the leader platoon's `... leader`, the others' `... others` falling back to it, `CampaignData.PackageOf`) holds that package as the blackboard's override when it has none or another (`AiSystem.InstallPhasePackage` = `Blackboard.StartContract` with the 24 h contract time, saved as `contractjob` / `jobhr` and the engine key `meitou phase package`). The override ends by the finished test of its class, as the original's walk asks it on every visit (`Blackboard.PhaseContract`): the contract classes and a signal-0 package (built as `Contract_Timed`) at the 24 h, a retreat (1, 25) once its leader is in a town of its own faction, Retreat and refresh (5) once the squad is intact, so for an intact squad it is installed and ended on every visit and the template's packages run. With the campaign removed or the platoon released, nothing installs it again and it stays until its test passes, so a retreat outlives its campaign. The war classes 19 / 20 / 32 end once the platoon is out of its campaign, and the defence 31 after the 24 h while no hostile campaign runs. A contract that dialogue or a code mod starts ends at its hours whatever its class (engine choice; the original asks its class too). A save without the key (the original's) loads an override of a class only campaigns run in the data (1, 25, 19, 20, 32, 31) as a phase package all the same, so a retreat that outlived its campaign there keeps going; any other override without the key loads as a timed contract until its campaign gives it again (a Retreat and refresh or a signal-0 package after its campaign's removal ends at its saved `jobhr`). The campaign sets the squad's war targets (`PopulationCampaigns.StepCampaignLoaded`), so `StepPackage` leaves a campaign squad's alone. The blackboard hash covers the war start's lead, pace and point.

Scoring follows the original (`TaskProfiles`: desire, commitment, crowding per goal type). Every desire is the row's registered one
(`TaskDesires`: 111 rows AI slot 19's 1.0, 33 other constants, 5 slot 48's roll, 104 functions of their own, [desires](game/ai-tasks.md#desire-and-commitment));
a goal whose desire is a function of its own has it built (`AiSystem.FinderFactor`, `AiSystem.FightDesire`, the engine goals' `IDutyGoal.Desire`; 253
Following (urgent escape): `AiSystem.EscapeDesire`). A row on the way of a plan takes its registered desire as well (`RowDesires`, for players and NPCs
alike, and in the lock system's door and gate plans): its constant, the roll, or its function; a row an engine goal's act-out carries out takes its
system's, which computes the same function. Each of the 42 function rows a planner can ask has its function (checked when the class loads); the
other 62 are goals only (list A empty, no provider, or nothing needs what they provide). A committed goal holds only within its hours
([goal end](game/ai-tasks.md#precedence)); one lying in its bed with only the default task left lies on with no goal, as the original's
(**Verified**, [goal end](game/ai-tasks.md#precedence): nothing in the default 14's plan needs it out of bed). Town goals ([ai-tasks.md](game/ai-tasks.md#town-goals)):
wandering in town walks to a general node of a public town building in the walker's zone
(public: the residents' template's `public day`, else the level state's `is public day`, else public; drawn
among those with a general node, engine choice), patrolling town from one random point round the town's centre to the next
(`AiSystem.Patrol`, as `Task_PatrolTown`; away from the squad's town its plan's 130 walks there first, `TownTravel`), shopping to a node of a
public shop that sells what the character's shopping list wants, else (not in a town of the player's faction) to a random public building, the desire being 1 for a shop and 0.4 for another building (as the original's finders, [ai-tasks](game/ai-tasks.md#town-goals); no faction test), then buys from its stock one unit a second ([NPC purchases](game/economy.md#npc-purchases)), relaxing under a bar package, sitting around (275) and staying home (43; the home is the bar under a bar package) sit on a seat claimed per
member on the package cadence, and the wanderer walks to the nearest town. A bar package (both kinds) reserves
one table per squad as the original (`AiSystem.PickTable`: public bars tried from a random one, first table no
other bar squad holds; the outdoors kind: a free table placed outdoors in the town; a town without bars gives
the normal kind none, as the original; none free: the squad keeps its home and does not relax); its members take the free seats nearest that table (engine choice; a member whose list only follows the leader joins it there under the Fixes setting, [optional fixes](optional-fixes.md#squads-stand-by-their-relaxing-leader-2203)),
at an outdoor table they never sit: 214 operates the piece (row 87, `Task_OperateMachine`), so they play its functionality's clip (`Campfire`:
`medic`, the crouch round the fire, `use range` 15; `Corpse disposal`: `stand 1`; **Verified**, gamedata.base) as a pretended workstation
(`TownPlaceClaims.OutdoorTableSpot`, `AiSystem.AtPiece`: within the use range of its nearest use node, facing it, with its operating XP), and
stand idle at the origin of one with none (`table`), where a walk that ends short of it counts as arrival (#1758: sitting there re-walked
every 15 ticks). **Observed** headless on #2196's save: the Empire Peasants of the `homeless town vagrants` package relax at their camp's
Campfires playing `medic`. A home node goal takes a
node of its kind, a guard post a general node next (as the original), then any node but a shopkeeper's
(engine; only the shopkeeper goal falls back onto the counter). Static town guard (157) holds a guard post of its town
instead (`AiMind.TownPost`, `TownPlaceClaims.ClaimTownPosts`, on the package cadence): the one it holds while its goal stays 157,
else, for a member living in a gate that is not a ruin, the gate post it holds (a member switching from 38 keeps its post, #1820), else one drawn
uniformly among the town's posts no other 157 member holds: the two made off each door of its standing
buildings other than gates, outdoors (`TownGuardNodes.Posts`, the bar squads' list; a layout's guard nodes inside
a building are never drawn, #2003), as the original ([ai-tasks](game/ai-tasks.md#town-goals)); none free, the goal finds nothing and another
takes over (`AiSystem.TownGuardFindsNothing`). The town
and gate posts are not saved: a load draws a town post again, as the original's 157 gate members walk across the town after a load. Gates have no nodes in their layouts; the original makes four guard posts per gate door at run time
([gate posts](game/ai-tasks.md#town-goals)). The gate guard (180, the home gate, else the town's gate nearest the squad) stands 15 out from
the gate's first door leaf on its outer marker's side (`DoorSpot.Outward`; away from the town centre when the door's box is not known),
facing out. A member living in the gate whose goal is 38 or 268 (or 157 holding no town post) holds one of the four posts
(`AiMind.GatePost`, claimed on the package cadence: kept while the goal is one of these, else drawn among the free ones) and stands there watching
as at any guard post; with all four held, by 38, 268 or 157 members, its goal finds nothing and another goal takes over (mostly 157), as the
original's home search skips nodes another character holds.
**Observed** (headless, a player report's save, 12,000 ticks): of the eight guards of each Sho-Battai gate squad 1 to 4 stand at its posts
at a time, the rest on 157. General node goals (47) find nothing at a gate.
A gate's residents are made at the gate guard's spot (engine choice), not the gate building's origin, which on
Defensive Gates is inside the wall about 110 along it from the opening; headless (no door gate, no leaf) they
are made at the origin and keep that post. Seats are the home's
interior furniture with a CHAIR functionality (`HomeSpotKind.Chair`; never a standing node), free
in that building this pass; relaxing falls back to a bar node, then a general node; staying home (43) draws a free chair, training dummy or work piece (mine, research, refinery, crafting) of the home, kept only while 43 is the member's current goal and drawn anew at each package cadence otherwise (a candidate that is not current has its finder's target cleared, `FUN_14050df10`, **Verified**), and is not wanted without one ([ai-tasks](game/ai-tasks.md#town-goals); a given-up seat is tried again when the goal is renewed). Sitting around (275)
claims on its own (`Blackboard.SitClaims`, `TownPlaceClaims.ClaimSitting`): the nearest free chair, throne (BF_THRONE, `HomeSpotKind.ThroneSeat`, sat on like a chair) or, for a character not on the
player's side, training dummy (BF_TRAINING, `HomeSpotKind.Training`, stood at) in a building of the town it stands in, when that is its squad's home town or owned by the squad's faction and the
building is owned by the character's faction or the squad's; the throne and dummy pieces, and free-standing chairs, are `TownBuilding.Furniture`. It is not wanted
without one (nor outside a town), so a homeless squad does not sit where it stands. A seated character
is put on the seat's origin with no offset, facing the seat's way ([ai-tasks](game/ai-tasks.md) "Sitting"), and plays the functionality's clip ("sitting chair", pillows
"sitting idle"). A town's bars and shops are
the buildings whose residents (the squads living there, else the level data's `residents template`)
have designation BAR or a shop (`TownPlaceIndex.Refresh`). Walks to nodes, beds and seats pass the
spot's height and count as arrived only on that floor, and end within `MovementSystem.SpotArrive` (2) of
it, not `ArriveRadius` (10), without separation over the last 10 (engine choice: the barman stands at his node). Furniture cuts holes in a floor's navmesh and
the ground below shows through them (Observed: the Storm House at the Hub, counter, tables, stools, 22..28
below), so a spot whose floor is not under it is walked to (and residents spawned) at the nearest floor
point within 12 (`IWalkability.FloorNear`), and no step goes down into such a hole (`StandDrop`,
[pathfinding](game/pathfinding.md)). A home with no node makes its squads at its origin; for a building with an
interior (not a gate, whose guards stay on the ground under its walkway) they go on its lowest floor more than 12 above the terrain within 40 of the
origin, one inside the house first (its steps and porch are lower: a Swamp Shack's shopkeeper stood outside the door, #4334), else the ground there
(raised Swamp Houses and Cannibal Shacks: floor 25..55 above the origin, the ground under it within 10). A node with no
floor near it puts them on the nearest meshed storey below (`PopulationSystem.HomeFloor`, engine choices). **Observed** (headless probe of every
town, 600 ticks): characters on the ground under a building floor went from 278 to 128 of 9060; ~80 of those are gate guards, the rest mostly
homeless squads placed under unmeshed platforms. The Storm House's upper storey (+66) is on the navmesh except under its beds, whose
spots therefore stand on the floor below (Observed, 2026-10-18 probe). Engine choices: shops stand customers at a general
node, else a guard post, else any node; a home or seat given up
after three failed walks is tried again when a new goal is taken up, and a member that gave its seat up
leaves it to the next; a member keeps its seat while it still relaxes or sits (every squad's kept seats are reserved before any claims), so a
patron coming or going does not move every later sitter to another chair. Headless Hub, Squin and Stack bars (2026-10-21): each patron sits once
and stays for 12000 ticks, with or without that rule (the reported sit/stand churn is not reproduced). `hub squatters` squads (package `Squatters`,
signal 17, goals Stay home and Patrol hometown, no Relaxing) reserve no table, as a bar package takes one only when a goal of it asks for the target
([hang-around-bar package](game/ai-tasks.md)); staying home takes the furniture of the squad's own home ([ai-tasks](game/ai-tasks.md), 43).

Turret goals (149, 222, 234, 146) man a turret of the squad's town: a placed BUILDING with a
`BUILDING_FUNCTIONALITY` function 12 (`TownBuilding.Turret`: its `use range` and `gun turret`
GUN_DATA). In member order each slot claims the nearest free turret and runs to its gunner spot within `use range` of its usage node
([gunner's place](game/combat.md#turrets)), facing its way (**Verified**: the move-task start `FUN_140332390` sets a non-player mover to mode 2 when its target building's
use task, vfunc `0x418`, is 146, which `TurretBuilding` returns, `FUN_140440550`; `AiSystem.ActTurret`, `SpeedMode.Free`); the home-building goal (222) takes only a turret mounted on its home (the
state's `mounted` handle). Claim order is an engine choice. The goals are done while
no enemy is sensed (list A `isNoEnemiesInVicinity`, [combat.md](game/combat.md#turrets)): false while the character's senses count an
enemy (`numEnemies`, `SenseBlock.Enemies`), so guards man the turrets only while enemies come. A guard at its turret fires it ([Ranged](#ranged)). Self preservation's turret (234 then 146 under 32, [ai-tasks](game/ai-tasks.md#combat-goals)) is held per character (`AiMind.Guard`), claimed in the AI's serial step after the fights, and manned by the character standing at its gun (`TurretManning.GuardPost`): a town's turret as a guard's, a placed one with its machine's power and its building's research.

### Engine goals

Goals of the NPCs' packages that an engine system acts out, chosen by the one chooser as the original's (docs/game/ai-tasks.md "Precedence"). `DutyGoals`
(one per world, built in `World`'s constructor by `AiSystem.BindGoals` from the `IDutyGoalOwner` systems and the code mods' goals; null when none registered) holds each
registered type: a code mod's (below), or a type of the original's that `TaskBehaviours` does not act out, registered by its own system with its `IDutyGoal` (desire, finder, states, start, end) and the rows of
its plan the act-out carries out besides the goal's own. Built: 135, 139, 282, 230, 232, 233, 237, 277, 278, 279, 259, 260, 183, 167, 168, 173, 245, 217,
188, 192, 194, 218, 172 and 276 (`CaptiveSystem` through `CaptiveGoals`, [captives](#captives)); 176 (`SmellSystem`, [blood smell](#blood-smell)); 177 and 42 (`CarrySystem` through `LootGoals`, [looting and arming](#carrying-rescue-and-looting)); 148 and 142 (`CarrySystem` through `RescueGoals`, [rescue](#carrying-rescue-and-looting)); 169 (`CarrySystem` through `PutDownGoals`, putting a woken body down, [carry-loot](game/carry-loot.md)); 211, 155, 197, 86 and 195 (`LockSystem` through `WardenGoals`,
[wardens' goals](#arrest-and-jail)); 180 (`LockSystem` through `GateGoals`, gates in [arrest and jail](#arrest-and-jail)); 270 (`LockSystem` through `AssaultGoals`, [bashing gates](#cages-beds-and-locks)); 204 (`ArrestSystem` through `ArrestGoals`, [arrest and jail](#arrest-and-jail)); 256, 207 and 202 (`LockSystem` through `EscapeGoals`, [escapes](#captives)); 254 (`KidnapSystem` through
`KidnapGoals`, [kidnapping](#kidnapping)); 208 (`BedSystem` through `WakeGoals`, getting out of bed in danger: [row 98's desire](game/ai-tasks.md#slave-work-shout-and-capture)); 273, 223, 138, 137, 112, 281, 224, 274, 106, 243, 131, 184, 212, 158, 283 and 216 (`TownDutySystem` through `TownGoals`, [town duties](#town-duties)).
- **Choosing**: a registered type has `AiBehaviour.Duty`. Its desire is the system's (`DutyGoals.Desire`: the desire times the finder's factor when the TaskData row has
  a finder and an effect; 0 for a type in back-off; a player-faction mind weighs those its tiers score, **Observed** in `AiSystem.DutyDesire`), scored by the package record's tier and weight with the continuity
  and no commitment (no duty goal commits). The plan is the planner's: its rows' desires and finders are asked of the system, a finder may give a character, a
  fixture or a place (`PlanTarget.OfCharacter`, `OfFixture`, `OfPlace`), every state of a finder's target and any state the planner does not evaluate are asked of
  the system first (the latter before the held-true default), the registered rows pass the carried-steps test and are the act-out's in the plan step, and a goal
  whose plan is its own row alone that neither acts nor has an effect is dropped, as the scorer drops it (`FUN_14050df10`, **Verified**; not for a row with
  TaskData `+0x14`). The kept plan runs by `PlanSteps` (list A, list B, the hours), whose end ends the goal; a goal whose row neither acts nor has an effect (42,
  202, 254) is not kept and is planned afresh at each think.
- **Caged**: an NPC in its cage with a mind of its own (`AiSystem.CagedMind`: not fighting, carried, down or ordered) runs the full ladder; what plans is
  the cage's repertoire (TaskData category bit 4), for the engine's own plans too (`PlanContext.InRepertoire`: 32's providers 13 and 35 are not registered for it, a mod's
  row-less goal plans nowhere from a cage); it acts the winner out only when it is an engine goal, else it stays held with no goal; a job or second-list entry that wins starts nothing (its start would
  bypass the repertoire). A plan step on a door way through the lock system is told from a goal's own door row by its target kind (`AiSystem.IsDoorWay`).
- **Start**: the think stands on the goal's row and asks (`AiMind.DutyAsk`); the serial step (`SendRequests`) calls `IDutyGoal.Start` in slot
  order for each asker the AI still holds, with the plan; a start makes the goal hold the character (`AiMind.Duty`, the record, and `DutyTick`, the start tick of the
  task it left running; hashed), a refusal backs the type off for four think periods.
- **Holding**: the goal holds the character. `AiSystem.Holds` is true while the provenance is the act-out (`AiSystem.OnDuty`: that task, or a goal's
  task started since; carrying included, not in a fight), so the think keeps choosing; another goal that wins sets `AiMind.DutyLeave`, the serial step ends the act-out
  and the next tick acts the winner out. An NPC carrying a body is held as anyone outside a fight (`Holds`; the original takes the chooser only from the carried one,
  [holds](game/ai-tasks.md#precedence)): it chooses with all its goals and acts the winner out (141 follows the leader with the body); a goal
  that needs empty hands (list B `!47`: the static guards, 36 patrolling town, 275 sitting around, the lift goals 223 / 273, the turret) puts the body
  down first, its plan's step 69 (**Verified**, the row table: 69 is the only provider of `!47`), as in the original; the sleep rows' `!47` never plans
  there, their desire being 0 while carrying (AI slot 30). The assaults 101 / 248 are plans of their own (the combat system's fight).
- **End** (`IDutyGoal.End` with `DutyEnd`, then the goal and plan leave the mind, which replans): displaced; an order's start (`IDutyRelease`, a faction change too); an
  order on the body (`AiSystem.ReplanDuty`), a knock-out, death or pick-up (the body's plan wiped), an ended plan, a new mind (replanned); anything else holding it,
  whatever goal a think over its task took up since (taken: fleeing, fighting, caged by another, a task another system started; a caged mind keeps the goal it
  acts out from the cage); gone (it left the table). A displaced act-out whose provenance is still its own is stopped after `End` (a walk
  stands, another task but idle ends through its handler), so the AI holds the character for the winner; the other ends leave the task to what ended the goal. The
  system's own end is `DutyGoals.Done` (no `End`; a task of the act-out still running stops as a displaced one's). A walk of the act-out that ends short is a lost walk
  (`DutyGoals.LostWalk`; the gate, warden and town act-outs): its target goes into `CharacterCold.Ignored` (hashed, character and named entries) for 20 s and the goal ends for a replan, with no back-off
  and no limit on tries (**Verified**, plan step `FUN_14050d970` → `notifyPathImpossible` `FUN_140796ed0`; only the finders that read `pathFailures` skip the
  target, not the warden ones `FUN_1408cf3c0`, `FUN_1408cb1c0`, `FUN_1408cb360`, `FUN_1408cc2a0`, nor 180, which has none). Records are hashed while any.
- **Code mods' goals** (engine API, not in the original; [modding](modding.md) "Chooser goals and jobs"; **Observed**, by reading the code named):
  a mod's `IModGoal` for a type from 1000 up that its mod claimed (`SimulationExtensions.GoalTypes`) is an entry of the same table (`DutyGoals`,
  built once with the world from what `ChooserRegistry` collected, read by the think's threads without a lock) through `ModGoal`, so every rule
  above holds but these. Its desire is the mod's alone (`IModGoal.Desire`, asked in the parallel think on the asker's partition through the
  read-only `ModGoalAsk`); the type has no TaskData row, so it is its own one-step plan (`PlanContext.OwnPlan`), is never stepped, plans nowhere
  from a cage, and no finder or state is asked of the mod. The think stands on row 14 Idleness (`AiSystem.StandOnIdleRow`), not on the goal's
  number, which the mod may use as its act-out's row and handler. `IModGoal.Start` (serial, slot order) finds its own target and starts the
  act-out; `End` hears the `DutyEnd` as a `ModGoalEnd`; `ModGoals.Holds` / `Done` are the mod's reads and end. A player-faction mind weighs a
  mod type of its own lists (`AiSystem.OnRungs`: the rungs or a registered mod type) and of its autonomous squad's package roles. Faults: a
  desire that throws or is not finite at tick T is still asked by T's other threads and not from T + 1, and no start of it is asked from T; a
  start's or end's throw stops it at once; the first is logged with the mod's id, gives the player a notice (`CodeModFaults.Tell`'s one per mod for a
  mod built for another version of the game) and the faulted goals are hashed (`DutyGoals.Hash`, "MGFL"). A faulted goal, or one whose registering
  system the world stopped, is dropped at the AI's next serial step: the mod is called no more, its holds end with no `End` and no handler (a
  walk on the act-out is stood still) and the character chooses again (`DutyGoals.LetGoDropped`). Task rows from 1000 up have one owning mod
  (`TaskHandlers.RegisterMod`, against `SimulationExtensions.TaskOwners`).

## New-game difficulty

`NewGameSettings` in the game host binds seven numeric options to each new world: body hunger/death/damage,
production/research, construction and nest density. Defaults (1), ranges and save keys follow
[the original](game/character-stats.md#new-game-advanced-options-that-change-these-mechanics).
The two new-game panels share one modal screen; expanding raises the start panel, and its Begin/Cancel remain usable.
Opening a fresh new-game dialog resets the draft; collapsing keeps it. Failed world replacement retains the running
world's options and body factory. Saves carry the original's CAMERA floats `ht cod gdm ps rs bs nnm`, so Meitou and
original saves are interchangeable; loading follows the original's rules exactly (the
[load rules](game/character-stats.md#new-game-advanced-options-that-change-these-mechanics), no clamping). `meitou difficulty <key>` floats of earlier Meitou saves are ignored and dropped on the next save.
Under the sliders are the original's two ticks, saved under its own CAMERA bools: Bandits loot the player (`bl`, default on,
`PlayerState.BanditsLoot`, set on a new world) and Easy prospecting (`ep`, default off, kept and saved only: the original never reads it).

## Saves

`Meitou.Data.Save` parses and writes folders and `Meitou.Simulation.Saving` maps world state. Capture
serially at a tick boundary, then finalize and write the detached save on a worker. Loads read on a worker.
`ReplaceWorld` publishes a successfully loaded world and preserves the running world on failure. [save.md](formats/save.md) owns file keys,
handles and original saved/derived/regenerated state.

Code map:
- **Capture.** **Observed** in `SaveCapture.PrepareBase`. The host worker clones the loaded save or builds a fresh one with `SaveBuilder`.
  The prepared clan sidecar keeps platoons, properties and links needed across captures. The frame rebuilds the remaining clan state and overlays
  live state and host fields. Characters from the loaded save keep their records and unmodelled keys. The write worker updates slot lists, record
  counters and other derived fields. Synchronous callers use `SaveCapture.Capture`, which updates those fields before returning.
  The capture first brings the character table's next state level with the last tick's (`CharacterTable.Settle`): between two ticks it is that of the
  tick before, in which people made in the last tick are missing and those removed in it are still there.
- **Threads and cost.** The world waits for the capture (frame thread, between ticks): `PrepareBase` is made ahead on a worker once the last
  save's write is done (a capture waits for one still being made rather than copying the save again), and `UpdateDerived` and the file write
  run on the write worker, so a save's pause is the capture alone. **Observed** in `SaveFileOutput` and `SaveClans.WriteJson`.
  Sequential FCS files share one output buffer. The clan writer flushes batches between records. The capture reads the live tables of every system it
  saves, so it stays on that thread: a mod's `CaptureModData` is called on it by contract, the weather, decals and level edits it adds are frame-thread
  stores, and the character writers hold live `CharacterCold`, `StoredMember` and `SavedMember` objects until the held-back writes (`ColdHandles` is
  keyed by their identity). `SaveCapture.CaptureState` is `BeginState` then `PendingCapture.Finish`. `BeginState` writes everything up to the last
  character and freezes what the rest reads of the world; `Finish` reads nothing of it (the squads' memories, carry links, slaves' owners, order and
  job targets, items' owners, the variables, the clans' sidecar), so a world with `WorldSettings.Server` set (`GameSaves.CaptureSave`) runs it on the
  write worker while the world ticks on; any other world finishes it at once, as before. Record numbers and handle serials follow write order, so
  only a tail of the capture can move; the stages before it read characters' stats, medical state, inventories and orders live and stay on the
  tick thread. Numbers: [Server scaling](#server-scaling), "Save capture".
- **Host hooks.** `GameSaves.CaptureOptions` supplies the strategy camera view. `GameSaves.SwapInSave` restores the camera and weather after
  `SaveLoader.Load`.
- **Load.** `SaveLoader.Load` makes characters before the first tick. The character table copies its previous state over the next one at
  `BeginTick`, so state that must reach a tick is not written into `Next` there. It goes through `World.Commands` like player input.

### Quicksave and quickload

F5/F9 and named save menus share mapping. Restore clock, player money/faction, relation/prosperity,
player squads, character transforms/names/roles, stats/medical parts, appearance, inventories,
bounties, bed/cage state and sentence, and registered buildings' locks and doors (into the zone files: every visited zone gets one, made from the level data when the
loaded save has none, [save.md](formats/save.md#zone-files)) and selection; the host restores and writes every region's season, weather, strength and wind ([BIOMES](formats/save.md#biomes-type-28-quicksave-weather-per-region)). NPC platoons whose `basetown` is a placed town load as their saved characters at their saved positions: town-bound ones (not travellers) are pinned to the town (no trips, AI-run, homed in the building their `homebuilding` handle names, else at the site) and a town holding any (other than never-made stand-ins) makes no squads of its own; travellers become roaming stand-ins made from the saved characters on activation. A town platoon the game never made (no file, `never been activated`) is made from its template on activation into the same platoon and saved back into its own record ([save.md](formats/save.md#npc-platoons-meitou-mapping)). A platoon that unloads keeps its members' state. Meitou saves write them back and the population's own squads as new platoons with their town and home building by handle ([save.md](formats/save.md#npc-platoons-meitou-mapping)). A save's nests are the wild layout's first, and its wild platoons load as themselves bound to their nest (`hometown`) or the sector they stand in, which make only the rest; Meitou saves write the nests made so far and the wild squads the original's way, the others rolled again from the saved seed ([save.md](formats/save.md#nests-town-list)); nest buildings and debris are not placed at all (`TownData.Debris` / `DebrisBuilding` are read, unused), so there are none to save. Shops, campaign phase clocks and whole-body ragdolls are saved (Trade, Campaigns, Ragdolls above). Orders/paths, animation,
combat engagement, wound-list/pain, base-game building state beyond locks and doors (interiors, inventories: a new zone file leaves them to the original's
generation), ground items and game speed are not fully restored. The camera view is ([saved camera](formats/camera.md#saved-camera)); the load window's Reset squad positions tick moves the player's squads to its pivot ([reset](formats/save.md#reset-squad-positions-fun_14036b370)). Loaded hashes need not match captured hashes: compare carried fields and agreement
between repeated loads. QuickSaveTests checks carried fields and repeatable loading.

**Crime and jail** (keys in [save.md](formats/save.md#locks-cages-and-sentences)). Saved: bounty ledger (`bountyexp` written with a minute and a tick of slack over the minute-floored
save clock, so an entry does not lose an hour per save and load; `BountySave`), held state and sentence, the escaped flag, the recently-wanted
and recognition timers (player platoon characters, written only while set), the locks of interior cages and containers (an imprisoned character stays locked in), and the homes a
lock-up round locked (without the flag a loaded night's locks would never be undone). **Restarted, not saved** (engine choice; the guard, releaser and warden of each job is a
town NPC the population makes again with a new id, so a saved link would dangle): arrests (a downed target lies where it fell and is spotted again there, the saved markers make
that quick), cagings (the carry link is not saved: give the cage's Put in again), the gate guards' and wardens'
act-outs (chosen again), the unreachable-cage memo (relearned by a failed walk), lock picking (an order), pending crimes
(seconds long, victim id unsaveable). Spawn bounties are not saved: they are rolled when the population makes an NPC, never for a loaded character.

## Sandbox

Headless simulation/debug harnesses use selected StandardParts and synchronous services for
repeatability. Sandbox omits Aggro when its scripted foe must remain idle; benchmarks must
separate simulation work, startup and rendering.
`--sandbox-races` adds one character of every person race (the first CHARACTER record whose `race` list holds only that race; base game and
mods alike) in rings round the pair, for looking at races side by side.
The panel's **animation** drop-down (top right) forces a clip on the hero: the list holds every ANIMATION and COMBAT_TECHNIQUE record
name, typed letters filter it, the wheel, Up / Down and PageUp / PageDown scroll it, a click or Enter picks, Esc closes. The pick loops by the wall clock
from the moment it was picked (a technique keeps only its root height, as in the game), drawn by the host in place of the simulation's layers;
"simulation" gives the hero back. Nothing is sent to the simulation.
The panel's corner button (^) folds it to a lone down-arrow button that opens it again; the state is `sandboxPanelCollapsed` in `meitou.user.json`.

## Duel

The deterministic duel harness locates a scripted knockout, runs the pre-lap fight headless,
then replays the last 40 seconds and 4 after KO with cinematic keys. Replacing the world/clock
and resetting camera evaluation is required for repeatable recording.

## Battle

`--battle n unit m unit [rows] [--battle-map plateau|mesa|fog|sandbox|x,z] [--battle-width a[,b]] [--battle-no-fear]` (`BattleScenario`): two blocks of NPCs, a squad each (each one CHARACTER or
ANIMAL_CHARACTER record, its own faction's looks, the first fighter leading; a record that names no faction, as CHARACTER records rarely do, takes the first faction, not the
player's, that is an enemy both ways of the other side's, or of the player's, so the two sides' senses tag each other enemies as hostile groups' do) 40 units apart in ranks of 25 (or `rows` ranks of n / rows, the back rank taking the rest; `--battle-width` sets
each side's rank length instead, one value for both), 6 units apart
(times the race's `pathfind footprint radius` / 4 when larger, the front rank at least that far from the middle), on a plateau (default, -74028, 13428), the duel's mesa, a Fog Islands spot (-71560, -39953), the sandbox floor or a map spot, from 15:00 (or `--time`), with no towns
and no Aggro. The host orders every standing fighter without a combat target at the nearest standing enemy, once per world tick, so
same-faction matchups fight too. Once a second a fighter left out of a target with more than 5 after it (circling) turns on the nearest standing
enemy with room, as the original's target score counts a candidate's engaged fighters against it ([combat](game/combat.md#attack-slots-and-circling)). `--battle-no-fear` leaves out the flee system; squads do not run for being broken anyway (`FleeSystem.SquadBreak` is off). The battle ends the first tick a side has nobody standing. Backspace rebuilds the world the same way.
A counter at the top middle (with the interface, stills too) gives each side's fighters standing (not incapacitated) and alive (not dead) of how many it started with.

## The game host

`Meitou.Game/GameHost.cs` and `Host/` adapts input to commands, drives WorldSession, navmesh upkeep,
interpolated CharacterDrawList, HUD, loading/transitions and saves. It does not duplicate system
order. Renderer state lives in Rendering; snapshots are the simulation-to-host boundary.

### Event log

**Engine** (a debugging aid; no original counterpart). `World.Events` (`EventLog`) collects lines in the serial phases; the host writes them to
log.txt between ticks. Each line is a category, the game day, hour and tick, then the text. Nothing reads them back: not saved or hashed.

- `fight`: a fight start (`CombatSystem.Engage`), with the attackers' faction, the target, the cause (`AttackOrder.Cause`, set where each order is
  made: an AI goal's row, self-defence, protecting an ally, a crime alarm, an arrest, a dialogue line, the player's order) and how the two factions
  stand. Fights started in one tick are one line per attacking faction, target and cause; a fight started again on the same target for the same
  cause within 60 game seconds is left out, as is a fight re-ordered while it runs.
- `relation`: a faction relation change (`PlayerRelations`, `DialogueSystem.ChangeRelation`), before and after, with its cause; a blow's or a
  bandage's (one per hit) only when it crosses the hostile or the ally line.
- `crime`, `arrest`, `kidnap`: the crime, arrest and abduction systems' events (pending, witnessed, booked, expired; the arrest steps; lifted,
  caged, dropped, gave up).
- `down`, `death`: a character knocked out, coming round or dying, found by comparing each tick boundary with the last (`DownLog`), with the
  death's cause and the last character that landed a blow on it (not a recorded killer: a bleed-out has none).
- `recruit`: a character joining the player (`DialogueSystem.JoinPlayer`) or dismissed.

### Action log

**Engine** (a debugging aid, `everyone` by default; `--action-log off|squad|everyone`, F10 "Action log"). `ActionLog` writes `log_actions.txt`
beside log.txt, so a log sent with a report has it at hand, kept like log.txt (`GameLog`, cut past its cap). At each tick boundary
(`World.RunTick`'s end and the orders given while paused), every followed awake character whose task or task provenance
(`CharacterCold.Running`) changed gets a line: the task left, why (`TaskStart.End`'s reason,
else replaced, or ended by its own system), the task taken up and the start's source, row, job, target and site. Squad follows the player's
characters and adds the decision step's trace of that tick (it turns `DecisionSystem.Tracing` on); everyone follows every character, NPCs and
animals too, without the traces, and adds for each character whose goal lists weigh 148 a line whenever where that goal stands changes at a rescue beat
(`AiMind.BedRescueNote`, set by `RescueGoals`' look, neither saved nor hashed): "rescue 148, not eligible: ..." (not able to lift, nobody is
down, no downed ally its finder takes, the ally found is one it would not lay in a bed, no bed for it), "wanted, not chosen: its goal is ..." or
"chosen, lifting". A character's line equal to its last one, or to the one before it (two lines by turns), within 300 ticks of its last line
is counted instead of written (`ActionLogRepeats`); the count is one line ("its last line 12 more times, last at tick 4810") when another line
breaks the run or 300 ticks after the run began, and the next line is then written in full. It only reads the world. Its lines, like
log_dialogue.txt's, only join a queue that a thread of its own writes to the file at most once a second (`QueuedLog`), so the tick never waits on
the disk; as the game ends on an exception, the queue is written at once (a crash .NET cannot catch loses up to that second).
**Verified** (headless probe, 9000 ticks, everyone): the log's step takes 10 to 20 µs of a 3.5 to 5.9 ms tick; a town scene with 346 awake
characters writes about 3 MB an hour of play at 1x and a base with 18 player characters and a fight about 5 MB (29 MB with every line and
the traces written), which gzip (the feedback upload) shrinks about 14 times.

## Town house purchases

`BuyBuilding` (the panel's `For sale:` price, then the original's confirmation; [original rules](game/ui-screens.md#selected-building))
rechecks the sale flag, town kind, owner and its hostility, the quoted price and the money, then takes the money once.
Sellable: function 19, or no function and interior meshes; no walls, gates or `is inside building` (the original's class and
parent tests are not fully decoded). Ruined houses register without fixtures. The bought house's doors, own lock and
indoor build permission become the player's, every door is opened (`FUN_140297040`, **Verified**), NPC lock rounds on it stop, and it turns private. As the original's purchase
([what it does](game/ui-screens.md#selected-building)) the house is emptied: its interior layout's fixtures (cages, containers with
their contents, beds, dummies) and seats go, occupants let out first; its loose-item slots go with the items lying in them; the
renderer, navmesh and lamps lay it out without its interior layout (`BuildingPlacement.WithoutInterior`: `FixtureRegistry.PublishedEmptied`,
or a bought ruin's site placement). The pieces of its residents' camp standing on it (as a Hub squatters' ruin's campfire and camp beds) and
the camp's debris round it go too, the camp's pieces beside it when the town unloads, and a town never lays one round the player's buildings
([nest debris](formats/zones.md#nest-debris-and-loot), #857). What an earlier owner built in or on a house and left there when it went back to
its city (sold back or reclaimed) becomes the buyer's with it, whoever owns it (`PropertyTransfers.GiveContents`; an admin-placed house too, and a house a code mod takes over;
furniture an admin placed there can be used but not dismantled, as before),
and so does the house's rebuild site. Every squad living in it (engine reading: the original takes the owner faction's, whose town
housed them) is left without a home and its members leave on a patrol at once: the original looks for another building of the town for sale,
but its finder never holds a house ([what it does](game/ui-screens.md#selected-building)). Only the code mods' takeover and ruin
([modding](modding.md)) give the squad another house of its town for sale. Their town never houses residents in a building the player owns (`ResidentHomes.Assign`, `AiSystem.AssignHome`), so nobody
lives there to call the buyer a trespasser. A squad that moved out (`Squad.MovedOut`, `Platoon.MovedOut`) takes no other building of the town, after a load
or an unload either: the original looks for a home only at the purchase, and `AI::findHome` (`FUN_14099f370`, **Verified** read) names a homeless platoon's
home town, no building. The purchase also clears the platoon's persistent flag (`FUN_1407ad6c0`, **Verified** read), so the squad no longer comes and goes
with its town and is gone for good once it is outside the loaded zones ([keep test](game/factions-squads-towns.md#1-object-model)); the Meitou switch
that keeps roaming squads does not hold it. Saved as `owner faction ID` with
`sell home` false; a loaded player owner that is not the level's counts as bought (saved again; not with `meitou taken over`, a code mod's
furnished takeover, [modding](modding.md) "Taking over buildings"), is applied before the fixtures are made and empties the house again
(a container's contents from an older save are dropped at its place); a squad of an older save living
in it, or one of the town's that had not come into the world yet when the house was bought, moves out when its AI attaches, its members leaving
on the same patrol (from a house a code mod took over: to another house for sale, as above).
Not built: the sound emitters of interior furniture (ovens; `WorldObjects.Emitters`, made once from
the level data) stay.

## Open questions and known gaps

**Engine gaps** are listed where they apply, not here: [unique characters](#unique-characters) and [campaigns](#off-screen-tier),
[locks](#cages-beds-and-locks),\n[slavery](#arrest-and-jail), [kidnapping](#kidnapping), [buildings](#buildings) and walls, [production](#production) (turrets),\n[prospecting](#prospecting), [AI](#ai) (planner finders).\nSmuggling and stealing: [trade](#trade). UI: [faithful-ui-parity](faithful-ui-parity.md).

- Navmesh: a running build is not stopped on unload (it finishes into the cache).
