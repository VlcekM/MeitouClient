# Game loop and time

Original Kenshi1.0.68 GameWorld/frame callbacks, timing globals, RTTI, logs and save evidence.
Engine fixed-tick choices: [simulation](../simulation.md), [engine](../engine.md); do not copy
original thread races. Tables preserve callback/time/control/constants mappings.

## Frame clocks

**Verified** (`FUN_14082ac70`, constants `DAT_141696c74` = 0.05 and `DAT_14167e8d8` = 0.5 from `re/data_values.txt`): the real frame time is
replaced by 0.05 s when above it (the `min(dt, 0.5)` in the other branch never binds), so a frame longer than 0.05 s contributes at most 0.05 x speed and the game slows
below 20 fps at every speed; the cap comes before the speed multiplier. The capped value is then pushed into a 20-entry history (`FUN_1402b2640`, the 0.5 is its
weight base) that writes back the weighted average of the entries so far (weights 0.5^i), and that smoothed value is what
`FUN_14082b6e0` passes to `FUN_140788a00`. Meitou applies the same 0.05 s cap before the speed (`SimulationClock.MaxFrameSeconds`) and no smoothing (**engine choice**, [simulation](../simulation.md#time-model)).
Twenty-entry zero-initialized history exponentially weights0.5^i. **Verified** callee/history
layout. **Verified** FUN_140788a00 clocks: real smoothed dt; dt*speed zeroed by paused flag;
dt*speed floored0.01 only when speed<=0, not universally when a menu sets requested-pause.
The last global also changes during callbacks; AI thread can read different values mid-frame.
Real time drives autosave/zone-unload/physics kick; speed time drives weather/characters/world.

**Verified** speed literals0,1,2,5; no3x. Pause remembers nonzero speed; requested pause and
speed0 combine into paused state (GameWorld `+0x8b9`, `DAT_1421349c9`, set only by `FUN_140787d40`; **Verified** writer scan). Creation resumes1x. Paused clock/physics stop; factions get dt 0, but the faction step `FUN_1402e74f0` still runs each frame (both branches of `FUN_140788a00`), so the war manager cursor moves on;
presentation refresh can continue. Wwise labels5x as x4 (**Observed**). **Verified** clock
1200/11 real/game-speed seconds per game hour;24 hours/day, date/daylight from CONSTANTS.
Save clock/camera values are records, not an inferred wall-time timestamp.

## Update, threads and budget

Frame callbacks drive presentation/render and then world work; original order of world systems,
queued jobs and visibility updates matters. Helpers lock/copy pause/speed state; AI back thread
has its own budgets and races. Characters near/far/unloaded follow different update cadences;
round-robin fairness and dt accumulation differ from updating every entity each rendered frame.

Loaded zones (3x3 round the camera's zone, and the +-340 box round the player's characters; [corpses](character-stats.md#corpses)) drive squad membership. **Observed** active platoon margin170,
countdown held4s while relevant,5s without zone; release members outside zone or within600 of
an outside-zone leader when irrelevant. Unloaded squads update abstract travel/AI, not detailed
character rendering. Zone timers, player focus and hibernation are separate concepts.
CONSTANTS max squads10/max squad size20/max faction size30 are data facts, enforced by the squads screen and recruiting ([ui-screens](ui-screens.md#squads-tab)).
Autosave/control timing is real, not the same as game-hour simulation.

### Frame callbacks

The game's one frame listener is `MainListener` (RTTI; vtable `14171c4f0` has the `Ogre::FrameListener` layout of this fork:
slots 0 to 3 = `frameStarted`, `frameRenderingQueued`, `framePostAnimationUpdates`, `frameEnded`, slot 4 is the destructor).
**Verified**: the slot order matches `Ogre::FrameListener` in the Ogre dump and slot 4's function is the destructor shape.

| Order in a frame | Slot, function | What it does (**Observed**, one reading each) |
|---|---|---|
| 1. `frameStarted` | `FUN_14082b370` | Polls keyboard and mouse (two calls on objects at +0x78/+0x80, presumably OIS `capture`); title-screen update when the menu is up; **advances the sky clock** (`FUN_14066ff60`); kicks the AI back thread (below) when the settings byte at +0x70 is non-zero (threaded mode); a few UI/singleton updates. During start-up (a loading object at +0x70) it runs the loading steps instead (initialises Ogre resource groups once, then "Starting Title Screen"). |
| (render) | | updateSceneGraph, compositor update; during it `framePostAnimationUpdates` (`FUN_140829df0`, sets a byte at +0x88 that `frameEnded` consumes and clears) |
| 2. `frameRenderingQueued` | `FUN_14082ac70` | **Measures the frame time** (below). |
| 4. `frameEnded` | `FUN_14082b6e0` | Cursor visibility; in menu/title state (`DAT_142133320` set) it only calls the new-game/import handler `FUN_14047c310` and returns; otherwise calls **`GameWorld::vfunc_0` = `FUN_140788a00(&GameWorld, dt)`**, the whole world update; then a **floating-origin rebase**: when the camera is more than 10000 units (squared distance 1e8, x/z) from the scene's relative origin, the origin is moved and zone-manager/terrain data re-based (calls `FUN_140409c70`, `FUN_140a08d10`, `FUN_1406083b0`); then hotkey state handling. |

**The `DAT_142133308` object in `frameStarted`** (**Verified**, decompile): the global is field `+8` of the engine singleton at `0x142133300` (the world object whose `+0x20` is the title screen, `DAT_142133320`); `FUN_14086cf90` (start-up, log lines "Renderer Created" / "Root Initialised") writes it with a new `Renderer` (`FUN_140815ab0`, base `RendererT` with a list of `RenderEntityT`; fields `+0x58` camera, `+0x60` scene manager, `+0x68` root). Its vfunc 8 (`FUN_14082e580`) refreshes the camera's parent node transform and calls vfunc 1 of each registered render entity: Ogre scene-side visual updates with no simulation state. Meitou's renderers update their own scenes from the published snapshot, so there is no counterpart to compare (not a difference).

### The three time values

`FUN_140788a00` (which `docs/formats/weather.md` already lists as "Time bases", **Verified**) sets three globals every frame, with
`dt` its argument and `speed` the float at GameWorld `+0x700` (the singleton is `DAT_142134110`, so `speed` is the global `DAT_142134810`):

| Global | Value | Used for |
|---|---|---|
| `DAT_142133790` | `dt` (real, capped, smoothed) | SkyX's own update, autosave timer, zone unload timers, pending-order timers, the physics kick, the second helper thread |
| `DAT_142133798` | `dt × speed`, **0 when the paused flag is set** | sky colour/cloud transitions, effect timers, weather updates |
| `DAT_142133794` | `dt × speed`, replaced by **0.01 when that is ≤ 0** (speed 0), not zeroed by the paused flag | characters, factions, squads, zone/area ticks, wetness/dust/haze |

### Speed and pause

**Verified** (two independent places for each value):

| Control | Where | Effect |
|---|---|---|
| Pause (`pause`, default Space) | action `0x12` (`FUN_1403636c0` maps names to ids, [ui-input.md](ui-input.md#4-action-table); handled in `FUN_140788100` → `FUN_140787fb0`) | One remembered speed (`DAT_142132ed8`, written only by `FUN_140787fb0`; **Verified**: writer scan, `FUN_140787fb0`, `FUN_140788100` case `0x12`). The key passes "pause" when the paused flag is clear. Every call first refreshes the remembered speed from the current speed when that is above 0 (the first call of the process also takes a speed of 0). Pause: speed 0. Resume: speed = the remembered value. So the key resumes at the speed it last saw running, whatever the speed buttons did since. **Observed** in a fresh process: pause button then Space resumes at 1x though the speed before was 5x; Space at 2x pauses, Space again resumes at 2x, and so does Space after a pause button press. So by the time a game can be played the first call has been made at speed 1, presumably by the world unload that the load or new game runs (below; inferred, not traced). Other screens call it to pause (argument 1: `FUN_1405f03c0`, `FUN_140727820`, `FUN_140770a60`) or resume (argument 0: `FUN_140721f20`, `FUN_1405e9f40`; also `FUN_14036cb80`, the world unload that every menu load and new game runs). `FUN_1405f5d10` is the CharacterEditWindow destructor, not a load step. **Unknown**: the speed a load leaves; Meitou does not model the unload call. Meitou: `SimulationClock.PauseKey` / `Pause` (the Build panel and Pause after loading use `Pause`, so the key resumes them), the remembered speed starting at 1 as the unload's first call leaves it |
| `speed_1` (F2) / `speed_2` (F3) / `speed_3` (F4) | actions `0x13` / `0x14` / `0x15` → `FUN_140787e40` | speed **1.0 / 2.0 / 5.0** |
| Time buttons in the main bar (`Kenshi_MainPanel.layout`: `TimeSpeedButton1` to `4`) | `FUN_14072d3b0` gives their float user data **0, 1, 2, 5**; click handler `FUN_140724920` calls `FUN_140787e40` | pause, 1x, 2x, 5x. A click only sets that speed (the pause button sets 0 again, never resumes) and leaves the remembered speed alone, as do the F-key speeds. The exe holds the strings "Pause Game", "Normal game speed", "Faster game speed", "Fastest game speed" next to the key binding names in `FUN_1403f0260` (**Observed**: they name the controls, not tooltips; the HUD builder sets no tooltip on these buttons, [Tooltips](ui-screens.md#tooltips)) |

### Threads

| Thread | Class (RTTI) | Kicked | Time given | Work |
|---|---|---|---|---|
| main | | | | Ogre loop, all of the above |
| "AI Rendertime Backthread" | `RenderTimeBackthread` (derived from `ThreadWannabe_HavokCompatible`), `world +0x790` | `frameStarted` (`FUN_1403beeb0(thread, dt)`) | the global `DAT_142133794` | `FUN_140787940`, below |
| physics | `PhysicsActual`, `world +0x18` | `GameWorld::vfunc_0` | real `dt` | `FUN_1407dd060`: dt = 0 if paused, capped at **0.04 s**, a virtual call on the scene object with `dt` , a flush, then a blocking `fetchResults`-like call with an error log "Failed to fetch results" |
| helper | `world +0x8c0` | `GameWorld::vfunc_0` | real `dt` | **Unknown** |
| worker | `DAT_1421349d0` (started at start-up with the lowest priority) | its `+0x20` virtual is called every `frameEnded` | | **Unknown** role |
| navmesh zone queue | `FUN_1403af0f0` (a loop with `Sleep`, calls `FUN_1403ae490`) | message queue | | zone load/unload requests for the AI navmesh (below); the function is `NavMesh` slot 1 and registers the thread name "NavMeshMain" with the Havok thread layer before looping, so a separate thread is **Observed** (the `_beginthreadex` call that starts it was not traced) |

### The character update budget

`FUN_140786e30` runs on the main thread every unpaused frame over the world's active character list (**Verified**, decompile). The lists it fills belong to
the AI back thread object `DAT_1421348a0` (kicked by `frameStarted`, or run inline through its slot 0x18 at the loop's end); its work `FUN_140787940` runs list
`+0x1a8` with slot 0xd8 `threadedUpdate`, `+0x1c0` with slot 0x278 `threadedUpdate4` (the medical update), `+0x1d8` with slot 0x280 `threadedUpdatePeriodic`
(KenshiLib names; **Observed**: the job's object is taken as that thread object by its list offsets, the call was not traced):

| Tier | Which characters | Turns a frame | Work |
|---|---|---|---|
| all | every character | all | `FUN_1405c7ae0`: `+0xc8` and `+0xcc` += `dt_scaled` |
| A | any character | **8** | slot 0xe8 `periodicUpdate` (`FUN_1405ccd90`); list `+0x1d8` |
| B | flag `+0xe4` clear | **6** | `FUN_1405cfd90` (`+0xc8` += `dt_scaled` again); slot 0xe0 `update` (`FUN_1405cf130`, with `+0xc0` + `dt_scaled`); lists `+0x1c0`, `+0x1a8`. Without a turn only `+0xc0` += `dt_scaled` |
| C | flag `+0xe4` set | `k = 4` when `⌊m/4⌋ < 5`, else `⌊m/4⌋` (m = last frame's flagged count) | every frame: slot 0xe0 and list `+0x1a8`; with a turn: `FUN_1405cfd90` and list `+0x1c0` |

Each budget continues after the list position (counting every character) of last frame's last turn; a character at or before it gets a turn while the turns
taken are under that position - list length + 1 + turns (the head takes what the tail left of a full round); a budget that runs out of characters starts the next
frame at the head. Shares of frames with a turn (**Observed**, a simulation of this rule): a flagged character gets one in every frame with fewer than 4 flagged;
with many unflagged characters in the list, 1/P with P = ⌈m/k⌉ (+1 when k divides m), so 1/2 for 4 to 7 flagged, 1/3 for 8 to 11; in an all-flagged list
characters near the head get more (m = 5: three every frame, two every other). An unflagged one gets about 6/b of b. The medical time uses it
([character-stats](character-stats.md#time)).

The flag (KenshiLib `isVisibleUpdateMode`; **Verified** decompile of the visibility pass `FUN_1405c9f60`): each pass first sets the in-view flag
`+0x1a9` and clears `+0xe4`. A character immune to off-screen mode (`isImmuneToOffscreenMode`, `FUN_1405c79c0`) gets `+0xe4` and `+0xe5` set
and keeps `+0x1a9`; so does a player character while the global `0x142133970` is set. For the others `+0xe4` is set when it stays in view.
Only the range and camera tests, run for those, clear
`+0x1a9`: a character is in view when its feet are within `npc range` (`DAT_1421334c8`) of the camera (skipped for a race with
`RaceData::gigantic`, race `+0x78`) and one of these passes:
- `CameraClass::isVisible` (`FUN_1406ae7b0`) with radius r at its feet or at the point 18 above them: the point is no further than r outside any of
  the frustum's six planes. r = 1.5 x Appearance `+0xec`, the largest half extent of the body mesh's stored bounds box (`FUN_140539020`; 1 until
  the body is built), without the character's size: 12 to 15.5 for people and robots of their shape, 56 for a Beak Thing, 164 for a Leviathan.
- its predicted next position is inside the frustum, or its distance to the edge planes it is outside of is under its largest possible move: both
  within r of the planes at walking and running speeds at 1x, so they add next to nothing there.

**Verified** (disassembly of 1.0.68; the flag, positions, half extents and camera read from the running, paused 1.0.65): the first test alone gives the flag in
21145 of 21150 readings of 47 people in a hive village at 450 camera places (four zooms from 98 to 490, pitches 2 to 54 degrees) and in all
1000 readings of Beak Things and Leviathans at 400 places; each half extent equals its mesh file's.

The pass has no platoon test. Immune (`FUN_1405c79c0`):
- the character's faction is the player's (Faction `+0x250` `isPlayer`);
- Character `+0x250` (`_isEngagedWithAPlayer`) is set: written 1 by the combat AI's update (`CombatClassAI::update`, `FUN_14060d6a0`) while
  its current target (`CombatClass +0x290`) is of the player's faction, and 0 by each periodic update (`FUN_1405ccd90`); being attacked does not
  set it, and nothing else writes it;
- inside a loaded zone (`ZoneMap::isLoadedMT`, within its bounds less unloaded edges), it leads a war campaign
  (`Character::isLeadingAWarCampaign`, `FUN_1409c4b10`): its squad's effective leader (`Character::getSquadLeader`, `FUN_140793210`, the search
  of `FUN_140792b90`) is itself, it is not destroyed, and its platoon's current campaign (`FactionWarMgr::getCurrentCampaign`) names it as
  leader (slot `+0x28`, `FUN_140285820`: the lead platoon's effective leader), so a stand-in for a downed leader counts and the leader does not.

A turn also runs the character's sight pass on one sensed character ([dialogue](dialogue.md#ambient-conversations)). Meitou: one in-view test,
`MedicalClock.InView` (the immunity is `MedicalClock.Immune`, the campaign test `MissionFormation.LeadsCampaign`; a character's zone is loaded
while it is not dormant and, for the immunity, inside the zone's box trimmed on its unloaded sides, `PopulationSystem.OutOfZone`; a gigantic race
skips the range test and is in view in the frustum up to the drawn camera's far plane, `CameraViewCommand.FarClip`; the size is
`CharacterRigs.BodyExtent`; the predicted position and the largest move are not modelled), for both flags: `MedicalTimeBudget`, [character-stats](character-stats.md#time).

### Update time off screen

**Verified** (decompile, 1.0.68) and **Observed** (Frida on 1.0.65, a save at Rebirth, speed 1):
- The mover update (`CharMovement` slot 0x58) is called only by Character slot 0xd8 `threadedUpdate` (`FUN_1405c7c30`, the runner's list `+0x1a8`), with the
  character's `+0xc4` as its time. Slot 0xe0 `update` (`FUN_1405cf130`) writes `+0xc4` = `DAT_142133794` + `+0xc0` (0.01 when not above 0). `+0xc0` is the time
  gathered since the character's last turn.
- `+0xc0` gets the frame time in the character loop on a frame without a turn (budget B above), and **again** in the visibility pass `FUN_1405c9f60`
  (called each frame by the job runner `FUN_140787940`) while the character is not in view (`+0x1a9` clear), unless the global `DAT_1421349c9` is set.
- So a character out of view moves, and runs every consumer of `+0xc4`, on twice the time.
  - Observed: over 7.5 real seconds, the sum of `+0xc4` was 2.00 x the real time for the 121 characters out of view and 1.00 x for the 7 in view.
  - The game clock ran 33 game seconds a real second, as above.
  - Ground speed in clock time: walkers 0.9 instead of 0.45, joggers about 3.4 instead of 1.65.
- The other consumers of `+0xc4` (`FUN_14050d920`, `FUN_1405b4770`, `FUN_14043aee0`, `FUN_140685090`, the sensing `FUN_140853de0`) are not read.
- Meitou: `MovementSystem.Move` steps a character out of view (`MedicalClock.InView`, so never one immune to off-screen mode) on twice the tick
  time; with no camera
  (headless worlds, tests) on the tick time. `AnimationSystem.Act` takes the same factor (`FUN_1405b4770` is a consumer), so the legs keep the body's pace (#1535); the other consumers keep the tick time (**gap**). `World.View` is the drawn camera as the frame leaves it
  (`CameraSync.SendView`, after the follow camera's target on the character and the eye's ground clearance). **Observed** (#1384, Black Desert City
  bridge, live client): the rig's camera, its pivot on the terrain about 220 below the deck, left the player's character outside its frustum while
  it was drawn mid-screen, so it ran at twice its speed.
- Meitou on a server (**Engine**): a place within a remote seat's near radius of its view (`PlayerSeat.ViewPosition` and `Reach`, read once a tick:
  `SeatEyes`, the far cadence's views; a gigantic race within the seat's gigantic radius) is in view too (`MedicalClock.CameraSees`): the seats' clients send the world no camera, and `World.View` is
  the server's own (`--no-gpu` sends it every frame), which no player looks through. **Observed** (multiplayer playtest, 2026-12-11): some NPCs
  walked at about twice their speed on the joiners' screens.

### Inactive characters

`FUN_1405c9410` (a virtual of the logic tick, **Verified**): the zone record at the character's X/Z (vfunc `0xc8`; none, off the grid: nothing happens); a character that is not active (vfunc `0xf8`, flag `+0x608`) in a zone whose loaded flag holds (`FUN_140a090b0`) is activated (vfunc `0x200`, `FUN_1405cc310`: scene node, physics, lists), an active one in a zone that is not loaded is deactivated (vfunc `0x208`, `FUN_1405c9490`: clears the flag and releases the scene and physics objects). An inactive character is out of the active set the update walks, so it neither thinks, moves nor ages while its zone is unloaded, even when its platoon stays loaded (the platoon keeps relevance by its effective leader's place). Meitou: `World.MarkDormant` sets `CharacterHot.Dormant` from `World.LoadedZones` once a tick (none: everyone active); the AI think, movement, body, combat, first-aid, aggro scan and animation loops skip a dormant slot. Serial duties (carrying, captives, production) still look at it but act on tasks the frozen movement no longer advances.

### Loaded zones and the world hold

A zone's loaded flags are set only when the zone manager goes from state 4 to 5, after every zone of the load list is accepted (`FUN_140a0f820`:66-96, `FUN_1403ac950`); a request (`FUN_140a0f080`) is ignored in state 3 unless the zone is already requested and loaded. While the zones round the camera load, the game is held paused ([loading pause](#loading-pause)). Meitou: `PopulationSystem.RefreshLoaded` publishes `World.LoadedZones` / `ActiveZones` as the requested zones that `ZoneGate` (the host's navmesh for the zone exists) also passes and whose buildings' collision is read
([below](#zone-loading-and-collision)); `PopulationSystem.ActiveZones`, which the host builds navmeshes for, stays the requested set.

### Loading pause

**Verified** (decompile and disassembly of `FUN_140a0f820`, the zone manager's frame update; `FUN_140a0f590`, `FUN_140a0f080`, `FUN_140787d40`, `FUN_14072d3b0`, `FUN_140724880`):

- **The cycle.** State `+0x1681d8` is 0 when idle. A move of the camera's block (focus more than 4147.2 from the centre zone's middle, [loaded zones](character-stats.md#corpses)) sets state 1 and shows the HUD's `LoadingPanel`; any request that adds a zone (`FUN_140a0f080`, the player's box too) also leaves 0, without the panel. The list is every zone asked for since; states 1 to 4 run in turn (`FUN_140a0f590`, `FUN_140a0e760`, `FUN_140a0eab0`, then the navmesh check: state 3 to 4 waits for physics idle, 4 to 5 for every zone's navmesh, [below](#zone-loading-and-collision)), 4 to 5 flags all of them loaded at once, and 5 to 0 ends the cycle. A recentre that adds nothing goes straight back to 0 (`FUN_140a0f590`).
- **The test.** Every frame while the state is not 0 and the paused byte (`+0x8b9`, `DAT_1421349c9`) is clear, four points are tested: the camera focus (the camera object's node, `FUN_1407f2960`) minus 600 on each axis, plus 0 or 1200 on x and on z (constants 600.0 `DAT_1416abf08` and 1200.0 `DAT_1416f0110`), so the corners of a square of ±600 round it. A point off the 64 x 64 grid or in a zone whose loaded byte `+0xb1` is 0 sets `DAT_142135de8` and calls `FUN_140787d40(world, 1)`.
- **What stops.** That function writes only the paused byte; the speed is left as it was. Paused, the world update (`FUN_1407869e0`) is skipped and the speed clock is 0, so characters, factions, physics and game time stop as under the player's pause. It posts `Pause_Game`, shows `PausedPanel` ("PAUSED"), and the time buttons light the pause button (`FUN_140724880` shows speed 0 while the byte is set).
- **The end.** `FUN_140787d40(world, 0)` at state 3 to 4 and at 5 to 0 clears the byte unless the speed is 0 (it ORs in speed 0), so a player's pause stays. The test runs again in the same frame, and since the list's zones are flagged only at 4 to 5, the game stays held until the cycle ends. At 5 to 0 `LoadingPanel` is hidden; while the loading screen (`LoadingWindow`) is visible, that step also waits until the terrain plugin's `getDebugInfo` entry `+0x28` is null and four lists of the object `DAT_142127c00` are empty (`FUN_140447730`). `Resume_Game` is posted.
- **Loading panel.** `LoadingPanel` is a TextBox of `Kenshi_MainPanel.layout`; the exe replaces its caption "Loading ..." with the catalog's "Loading..." when it builds the HUD. It shows from the recentre until the cycle ends, held or not.
- **Keys and buttons while held.** The pause key sees the paused byte and resumes at the speed it remembers, which it has just refreshed from the running speed, so nothing changes and the next test holds the game again. A speed button sets its speed and the hold stays; the pause button's 0 outlasts the hold.

**Observed** (harness, 1.0.65, the Re_Dev Teleport after each `kh camera` jump of 5000 east or west, which outruns the zone load):
- **During the hold:** `paused` true with speed 1, the game hours frozen, "PAUSED" and "Loading..." on screen, the pause button lit and the main bar's speed label still 1x. Camera moves and the Re_Dev window worked; it let go after 2-3 s.
- **Keys:** Space during the hold left it held and it resumed at 1x; the 5x button set 5x, the hold stayed, and it resumed at 5x.
- **A pan within the leash:** no hold (pans of 2250 either side of the character, the leash's reach).

Meitou, a Faithful / Meitou switch (Advanced settings "Pause while loading", `UserConfig.LoadingPause`; Meitou, off, is the default: the game runs on while zones load, by the project goal of better performance). Faithful (`WorldSession.LoadingPause`, `Population.LoadingPause`, the clock's `LoadingHold`):
- **Pause and release.** It holds while a load is under way (a requested zone not yet in `World.LoadedZones`, or the focus about to move the block) and a corner of the ±600 square round the last sent camera focus is off the grid or not loaded. It lets go once every requested zone is loaded. A world paused otherwise is not held, but takes the same zone step while a load is under way, as the original's zone manager runs under any pause, so a far jump made while paused is loaded by the time play resumes.
- **While held.** No tick runs; each frame takes the zone step instead (`PopulationSystem.StepZones`: the focus, the requests, the published zones), so the navmeshes and collision keep loading. The speed, the pause key and the buttons behave as above. The HUD shows `PausedPanel`, the lit pause button and, while `PopulationSystem.CameraLoading`, `LoadingPanel`; the pause sounds follow `IsPaused`.
- **Engine readings.** Meitou loads zones one by one, so its "under way" is a requested zone not yet ready, not a state machine, and a hold lasts until the slowest requested zone (its navmesh and collision) is ready. Towns and squads in the new zones come in at the first look after the hold, not during it. A menu pause is a separate flag here, so a load ending under a menu does not clear it as `FUN_140787d40(world, 0)` would.

### Zone loading and collision

**Verified** (decompile, 1.0.68):
- A building gets its collision when made: `RootObjectFactory::createBuilding` (`FUN_14057cc70`) calls the physical-state slot `0x220`, which for a
  top-level building (`FUN_140547270` → `FUN_140594350`) runs `Building::createPhysical` (slot `0x200`, `FUN_1405609e0`) while its zone is
  requested or loaded (`+0xb0` / `+0xb1`) and releases it (slot `0x208`) once the zone is neither. Each part with an `xml collision` queues a
  `SimplePhysXEntity` (`FUN_14055f6e0`, `FUN_1404cde30`) on the physics object's creation chain (`PhysicsActual +0x1a0`, `FUN_1400f1670`).
- The main thread's physics sync (`PhysicsActual` slot 4, `FUN_1404cdad0`) hands that chain to the physics thread (`FUN_1407def50`), whose step
  (`PhysicsActual::backThreadUpdate`, `FUN_1407dd060`) first reads each entity's collision file and adds its actors to the scene
  (`FUN_1404cc620` → `SimplePhysXEntity::createBT`, `FUN_1404cd4f0`; a missing file is logged and gives no shapes), then simulates. The
  creation runs while paused too: the pause only zeroes the simulated time.
- Physics is idle (`FUN_140173fb0`) when the creation and removal chains are empty and the sync found nothing left on the physics thread (flag
  `+0x320`). The zone manager's state 3 step (`FUN_140a0eab0`), which moves it to state 4, runs only while physics is idle, and a zone's navmesh
  is asked for only while physics is idle (otherwise `+0xcc` marks it and the per-frame zone update `FUN_140a0f2d0` asks once idle); state 4 to 5
  needs every zone's navmesh (`FUN_1403ab630`). So the buildings made while a zone loads have their collision in the scene before the zone is
  flagged loaded and its characters are activated ([inactive characters](#inactive-characters)).
- An unloaded zone has no building objects ([buildings](buildings-production.md)), so a bolt or ray into it meets none of its buildings. A
  building made in a loaded zone (construction, a swap) gets its shapes at the physics step after the next sync, so for that frame or so a bolt
  passes it: the flight ray (`FUN_1404380e0`) tests only what the scene holds.

Meitou: a requested zone loads only once its buildings', map features' and foliage's collision is gathered (`PopulationSystem.Accepted`, `IRagdollEnvironment.ZoneRead`;
the gather starts at the request, beside the navmesh build), and a loaded zone stays loaded whatever its collision does. The requested and
loaded zones' collision is never evicted (`HoldZones`), as the original keeps it while the zone is either. A run-time building change gathers the zone again and keeps its old triangles until the new ones
are in (`RagdollGeometry.Regather`, about 0.1-0.2 s), where the original lacks only the new building's shapes for a step. Engine choice: a
gathered zone that is not loaded still stops bolts and rays.

Meitou's stall log (`ZoneStallLog`, engine choice, log only): a zone of the player's boxes (where the player's characters and platoons stand
and are about to walk) still not loaded after 60 s of ticks or loading hold, over four times the slowest uncached navmesh build measured (13 s,
[pathfinding](pathfinding.md)), gets one line in `log.txt`: `zones     zone X.Z of the player's characters not loaded after N s: navmesh
<step>, collision <step>` (N the wait counted, 60 or just over). The navmesh step is `live`, `queued`, the builder's `reading` (hash, cache
file), `gathering`, `building`, `saving` or `publishing` (`NavBuildStep`), `not asked for until its old mesh is dropped`, `not pending (its
build failed or was cancelled)` (a failed zone is not asked for again while wanted) or `not asked for`; the collision step is `read`, the
gathers still running (`gathering buildings, features, foliage`), `not waited for` (no collision geometry) or `not known` (another
geometry than `RagdollGeometry`). Each player character dormant in such a zone ([inactive characters](#inactive-characters)) gets
`zones     <name> skipped by the simulation: zone X.Z, where it stands, is not loaded`. A zone is logged again only after it loaded or stopped
being wanted and stalled anew, a character only after it woke or left the zone; a new world starts afresh.

### Settings and constants

Values from the install through the repo's readers (**Verified**, `GameDatabase.Load(LoadOrder.FromInstall)`, one `GLOBAL CONSTANTS` record, `110-gamedata.quack`, modified by `Newwworld.mod` and `rebirth.mod`; `LoadOrder.BaseGame` gives the same numbers, but note that it still includes those two mods, which are part of the core file list; the `fcs.def` defaults differ, e.g. `max faction size` 100, `starvation time` 24, `build speed` 1):

| Field | Value | Meaning (`fcs.def` text) |
|---|---|---|
| `days per year` | 100 | days in a year (season lengths, weather.md) |
| `sunrise` / `sunset` / `latitude` | 5 / 23 / 54 | the sun path and day/night |
| `night darkness` | 0.35 | exposure factor at night (lighting.md) |
| `build speed` | 6 | "multiplier for overall construction rate" |
| `production speed` | 2 | "multiplier for overall production speeds" |
| `research rate` | 0.3 | "multiplier for overall research TIMES, so < 1 is faster" |
| `research level increase rate` | 1.3 | research time growth per tech level |
| `prison time` | 1 | multiplier for imprisonment time |
| `starvation time` | 60 | in-game hours per 100 hunger points |
| `knockout time base` | 20 | base KO time added to the damage-based time |
| `animation blend rate` | 4 | speed of blending between animations |
| `bed hunger rate` / `encumbrance hunger rate` / `fed recovery rate mult` | 0.33 / 0.7 / 3 | hunger |
| `bleed rate` / `bleeding clot rate` / `blood recovery rate` | 0.01 / 0.0085 / 0.4 | blood (rate per game time) |
| `heal rate mult` / `resting heal rate mult` | 0.25 / 2 | healing |
| `bodypart degeneration rate` / `robot wear rate` / `stun recovery rate` | 1.5 / 1 / 1 | |
| `max squads` / `max squad size` / `max faction size` | 10 / 20 / 30 | |

### World per-frame helpers (a3-krest, decompile)
- `FUN_1403beeb0(thread, dt)` is the generic worker-thread kick used by the world's helper threads (`+0x18`, `+0x8c0`) and several managers: with the thread running it stores `dt`, sets a flag and signals; without one (`+0x45` set) it stores `dt` and runs the work (vfunc 1) inline.
- Deferred removal list (world `+0x890`, filled when a character is destroyed): flushed by `FUN_1405429a0`, a hash-set erase of the character handle in the set at `+0x750`. Meitou's registry is live, so it has no counterpart (no behavioural effect).
- `FUN_1403ac3f0` drains one queued building per call and, for each of its door parts with a non-empty box, calls `FUN_1403a6070`: it logs "Door <name> open|closed at <pos>" and registers a pathfinder obstacle record (type 3 open, 4 closed) holding the door box (its size, the base lowered by a constant) in the list at `+0x138`. The open test is the door's open state (`vfunc 0x308`) or state field 1. Meitou's navmesh door areas follow the same open/closed rule ([locks](locks.md)); the obstacle box and the one-building-per-call latency are not modelled (**Observed**: no gameplay rule depends on them).
- Character `+0x88`..`+0x98` is a handle (type, four ints); `FUN_140792310` (virtual, only a type 0 building or the null type is accepted) copies it in (`FUN_140594290`) and sets the byte at `+0x69c` to 4; `FUN_1405c7bf0` (from `FUN_1407869e0`, once per update while unpaused) counts that byte down and resets the handle to null at 0. The reader of `+0x88` was not found.
- `FUN_1407875c0` pops one record (type, four ints) from the queue at `+0x190` per call, finds the object in the thing registry (type 1: `DAT_142133f98`/`DAT_142133f90`; type 0x5b: `FUN_140791600`), takes it out of the pending list at `DAT_1421348a0+0x1d8`, and calls its virtual `+0x280` (**Verified**); it is the main-thread hand-over of objects a loader made.

## Unknowns

- The start-of-new-game time of day. The saves in the install are empty; the sample save of [../formats/save.md](../formats/save.md#camera-type-56-id-1051-the-world-record) (a new game, saved at in-game day 1, 13:39) holds the `time day` / `time hour` / `time minute` and sky keys described above (**Observed** there), but the starting time itself is not traced.
- Whether physics substeps or fixed-step settings are used (the PhysX scene desc has `timeStepMethod`/`maxTimestep` fields; where the game sets them was not found).
- Whether character movement compensates for the non-scaled physics step at 2x and 5x.

## Expression reference

- Summary: `VSync=No`
- Measuring the frame time: `dt_smooth = Σ w_i · d_i / Σ w_i`; `w_i = 0.5^i`
- The clock: `total game hours = day × 24 + time of day`; `Δhours = dt_real × speed × 11/1200`
- The character update budget: `k = 4`; `k = ⌊m/4⌋`; share `1/P`, `P = ⌈m/k⌉`
- Settings and constants: `VSync Interval=1`
