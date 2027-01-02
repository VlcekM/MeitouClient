# Pathfinding and movement

Kenshi NavMesh/Havok/CharMovement research, scoped binary/log/file evidence below. Runtime uses
our DotRecast builder (`Meitou.Simulation.Navigation`), not proprietary Havok SDK. [Collision](../formats/collision.md),
[terrain](../formats/terrain.md), [stats](character-stats.md), [simulation](../simulation.md#navmesh).

## Space and tile layout

**Verified** Havok coordinates=Kenshi*0.1;1 game unit=dm, speed*mph factor0.22369362.
Zone4608,64² grid; exterior UID=(Z<<8)|X, interiors>=0x10000 with unknown composition.
**Observed** face key upper10 bits instance, lower22 face. Floating origin keeps Havok small.
NavMeshMain owns mutation/messages, sleeps10ms idle; generator sleeps100ms and dispatches queued
full/partial/interior/stitch jobs. The NavMeshMain thread (`FUN_1403af0f0`, **Verified**) steps `FUN_1403ae490` in a loop with the flush-to-zero bit set and calls Sleep(10) only when a step found nothing to do. Meitou's `NavMeshService` / `PathService` block on a `BlockingCollection` and wake at once: an engine choice (up to ~10 ms less latency), not copied. 3x3 active-zone loads and runtime stitching observed in logs.

**Verified** navtiles:3995 Havok tagfiles, magic1E0DB0CA CEFA11D0, SDK hk_2014.2.0-r1,
hkRootLevelContainer; hkaiNavMesh faces16bytes/edges20, graph/streaming/mediator/static-tree objects.
Named variants NavMesh,Graph,Mediator,Hash then interior groups with Info=`uidhex;x;y;z`.
294 tiles contain1249 interiors; Info positions are absolute world units, possibly outside tile.
**Observed** (tile20.32, Storm House `600815`): an interior group is NavMesh,Graph,Mediator,Info,Hash; its vertices are
0.1-scale offsets from the Info point, which lies below and outside the min corner of the building's interior hull (~55 in X/Z, 66 in Y).
Tile vertices zone-local at0.1 scale (tile0.0 waterY10, width460.8). Seeds.def is4585 float3,
55020 bytes/no header; Y=-99 unspecified height. Hash mismatch/missing tile triggers generation.
**Observed** hash_combine over building positions/rotation/filter fields, zone value last;
empty tile hash9e3779b9. Mods override through zone resource path.

## Geometry and queries

Original generator gathers terrain, waterY100 material3, collision-group mask0x809de40,
placed building/foliage/interior geometry, seeds and material/face flags. Relative-origin input
scales0.1. Walkability/slope, clearance, floors/doors and stitch transitions differ; do not infer
navigation geometry from render meshes alone. Source collision decoding: [collision](../formats/collision.md).
Runtime face/edge filters include doors/base walls, water-avoidance and interior restrictions.
Havok paths, local steering and unloaded-platoon movement are distinct code paths.

**The goal face** (**Verified**, decompile): a walk's goal goes to the path thread unchanged in height (the set-destination step `FUN_140661270` passes the goal point to the agent's request `FUN_140145cf0`, which scales it by 0.1 into Havok units). The thread (`FUN_1403ae490`) finds the goal face with `FUN_1403a46b0`: the navmesh query mediator's closest point (`FUN_1403b5010`, mediator slot `0x20`) in a box of half size 30 Havok units (300 world units) round the goal, else a ray from the goal 500 Havok units straight up (`FUN_1403a1df0`), which gives a face and no point. The closest point is the Havok query's, by distance in 3D (inferred from Havok's API, not decoded). So where a goal's own floor is cut away under it (a row of prisoner cages cuts the ground floor's mesh) and an upper floor lies straight over it, the ground beside it, nearer in 3D, is taken. Meitou: `NavWorld.TryFindGoalPolygon` keeps its XZ-first snap within `NavQuery.GoalSnap` (30), else the nearest polygon within `NavQuery.GoalFloorReach` (300 each way, the original's box), so a goal on ground the mesh leaves out (a steep slope, a rock) ends at its edge (#1421: a map move to such a hilltop was dropped; `NavmeshWalkability.Arrives` takes the snapped point as the goal for it), and, when that lands more than `NavQuery.GoalFloorSlack` (40, engine choice) off the goal's height, takes a polygon on the goal's floor that is nearer the goal in 3D, within `NavQuery.GoalFloorReach` (300). A goal given with its floor (an order's height, a building site's; `MovementSystem.GoalHeight`) is asked at that floor's height when no surface there is within reach of it, where it was asked at the floor above's: the height the goal polygon is sought from, not the path's end. A walk to a character (a talk, an approach, a stalker's follow, a shackle job) and each queued move order after the first carry the target's height (`MovementSystem.AimAt` / `GoToAt`), as the original passes its goal; a walk given only X/Z takes the walker's own height, so one to a character upstairs, or in a cage that cuts its floor's mesh, ended on the walker's storey under it.

**The path's end** (**Verified**, decompile): the thread hands the face search the request's goal as both the point sought and its out point, which the closest-point query sets to the point on the face (and the search's later steps, `FUN_1403a3eb0` and `FUN_1403a3730`, write again), and on every exit writes it back into the request (`+0x50`); the agent takes its goal from there with the path (`FUN_140144cd0`, agent `+0x40`, the point [arrival](#speed-and-orders) is tested against, `FUN_140144440`). So the walker heads for the point on the face, at the face's height, not the point asked. The straight line tried first (`FUN_1403aaa90`, [water costs](#water-costs)) skips the face search: a line that ends within 1 Havok unit of the goal (3D) keeps the goal as asked; else a ray 500 Havok units up from the goal that hits the line's last face makes the line the path and lifts the goal onto that face. Meitou ends its path on the goal polygon's point too (`NavQuery.FindPath`: the corridor's goal is `NavWorld.TryFindGoalPolygon`'s snapped point, on the polygon's surface; `Pull` and `NavmeshWalkability.FromWalker` keep it there). **Observed** (`navmesh --base --zone 20,32 --path -52150,4360,-52122,4385 --from-y 1826 --verbose`, the Hub's wall embrasure at 1846): asked with `--to-y 1900`, 54 over the embrasure with no surface there, the path ends at -52122, 1846, 4385; with `--to-y 1790` at -52108, 1830, 4386 on the wall top.

### Refit snap

**Verified** (`FUN_1403a2fa0`, `FUN_1403a2300`, `FUN_140cf5710`, `FUN_140d95b80`): a player town's centre (docs/game/buildings-production.md "Outposts") is put on the navmesh in two steps. Step 1: the 3D closest point in a cube of half size 500, door and water faces skipped. Step 2: from that point, boxes of 20, 40 then 80 units (always +-20 vertically); the faces in the box give boundary loops, each loop's 2D convex hull is grown by 20 units (8 segments per corner), and the point nearest the start that clears those shapes, projected back onto the mesh, wins (first box with a point; else step 1's). So the centre ends about 20 units inside the mesh boundary. The cube and the extent are the call's arguments, which the wrapper scales by 0.1 into Havok space (**Verified**, `FUN_1403a2300`); that the extent sets the clearance, the first box and the vertical reach together is **Observed** (`FUN_1403a2300` builds all three from it; the boxes in `FUN_140cf5710` were established for the refit's 20 only). A rock's walk point takes cube 150 and extent 10 ([work distance](buildings-production.md)), a cage's exit node cube 30 and the leaving character's agent radius ([exit spot](locks.md#cages-and-beds)). **Observed**: the player towns' tiles are regenerated at run time with the buildings' collision boxes as geometry (no margin, no erosion) and saved as `zone/tileX.Y.hkt` in the save. Meitou: `RefitSnap` (`Simulation/Construction`) over `IWalkability.SurfaceFaces` (`NavSurfaceFaces`); step 2 uses plain distance to open edges instead of the grown hulls (engine choice). A face carries `SurfaceHeight` (the polygon's own height, `ZoneNavMesh.HeightAt`: terrain samples or a stacked surface's grid) and the snap cuts it into triangles of at most 36 units (the original's terrain mesh resolution, every second 18-unit height sample) with those heights; the corner plane alone lets a large polygon on a slope shift step 1 by tens of units (**Observed**, Goonrock live: 22.55 off with corner heights, 10.89 with the surface). Meitou's navmesh at a player town carries the placed buildings through `NavRuntimeBuildings` (zone hash and rebuild); it does not read the save's tiles. Reading them would mean converting an `OriginalNavMesh` (faces, edge kinds, no area data) into a `ZoneNavMesh` (kept flags, neighbours, heights, doors, interiors) and keeping it until the next placement rebuilds the zone: not small, not done. The Slow refit test reads them directly (`OriginalNavTiles.Exterior`).

## Speed and orders

**Observed** S=max(11,(V-11)*leg*hunger*replacement*encumbrance*statScale+11),
V=lerp(speedMin,speedMax,athletics/100)*(0.5+0.5*slot115). In stealth mode (`Character::isStealthMode` `FUN_1405c9750`: the stealth flag and not `isInCombatMode(1, 1)`, melee or ranged; **Verified**, disassembly) the product X is capped before the +11: X=min(X,lerp(12,X,max((s-0.1)/0.8,0))), s the stealth term (**Verified**, `FUN_140886460` and its constants 0.1, 0.9, 12); in 1.0.68 a stealth-1 character's Run speed went from 16 to "5 (-11) mph" with Sneak on, and a squad mate not sneaking kept beside it in Group speed, **Observed**). The walk mode's cap and the water states start from that S, and a fighter sneaks at full speed. The mover's top speed (CharMovement `+0xb4` `maxSpeed`, which `SpeedGroup::getSpeed` reads) gets S through the animation (**Verified**, decompile; names KenshiLib): `Character::threadedUpdatePeriodic` (`FUN_1405d00b0`) runs the medical periodic update, whose `FUN_140646860` sets the animation's max speed (`+0x19c`, `FUN_14051c960`) to CharStats `+0x17c`; then CharStats `periodicUpdate` (`FUN_140883b70`, skipped while unconscious or dead) recomputes S (`FUN_1408866b0` → `FUN_140886460`); then `CharMovement::periodicUpdate` (`FUN_140660dc0`) copies the animation's value to `+0xb4`. S is also recomputed on each medical turn of a character in view (`+0x1a9`, `FUN_1405c7d40`). So a sneaker slows its speed group, and any change of S (injuries, hunger, encumbrance, gear, sneaking, crawling, the water state) reaches the mover on the second periodic update after it (tier A, 8 characters a frame round the list, [game loop](game-loop.md#the-character-update-budget)), or on the first when a medical turn in view came between; the panel's run speed (S) changes at the first recompute. Only the stats' init (`FUN_14064cb30`) and a load (`Character::loadFromSerialise` `FUN_140626f50` → `CharStats::updateStats` `FUN_14064b6a0`) recompute S at once; a race change (`setRace` `FUN_1405c93d0`, from the character editor `FUN_140538360`) or a stat's growth waits for the chain. A new mover's top speed is 70 until its first periodic update (CharMovement constructor `FUN_140664ec0`). Meitou: the body step works out S as a recompute would now (`BodySystem.TopSpeedNow`: `Speed.Run`, `Orders.TopSpeed` with `Speed.SneakCap`, `Speed.InWater` at the last movement step's water state, the crawl speeds over all); `MedicalTimeBudget` runs the periodic round beside the medical ones (once a `World.FrameTick`, every tick at 1x) and `TopSpeedDelay` keeps the stats' S and the mover's; `CharacterHot.MaxSpeed` is the mover's (70 before its first periodic turn, again for a character coming back into the world), which the walk modes and speed groups read, and the panel and its tooltips read the stats'. The crawl speeds reach the mover the same way: movement adds no crawl override of its own. A knockout's end recomputes S at once, so a crawler gets up with the crawl's ([staying low](ragdolls.md#staying-low)). After the water states `FUN_140886460` overrides S: 7 while
the posture is 1 (staying low), then 5 when medical `+0x160` (a leg down) is set (**Observed** literals; Meitou `Speed.Run`).
**Verified** (nav agent `FUN_140147ca0` / `FUN_140147fd0`, `FUN_140144440`): the agent's velocity moves toward the wanted one by at most
a × dt, a = RACE `pathfind acceleration` (Havok units, ×10 in world units; 24 for people, so about 0.2 s to full speed; 3 Murloc, 200 wasps),
lerp(age, 3a, a); it brakes before corners and its last point to sqrt(2 a d) and snaps onto the goal, arriving within 1 unit; a goal another
body covers ends the walk short. Arrival also needs the goal's floor (**Verified**, decompile `FUN_140144440`, the constant from the exe): within
0.1 Havok units on X/Z, the agent arrives only on the goal's own face or within 1 Havok unit (10 units) of its height. Meitou
(`MovementSystem.OnEndFloor`, `FinalRise`): within 10 in height, or on the layer the goal is on there (the same surface found from either height;
Meitou's path keeps no faces). One at its goal on X/Z but on another floor stands and asks for its whole path again, at most every 2 s
(`LeftUnderEnd`, engine choice; **Observed**, #2051's save: counted as arrived, a follower that had walked off the Ancient Lab's ramp stood on the
level below, under its leader, for good). Each asking counts as a [blocked step's](#own-builder), so a walk whose new path ends over the walker
again is given up after 3 (**Observed**, a new game under #2202's load order, Sho-Battai: a turret guard at 53629, 1187, -93487, under its
turret's embrasure at 1208, which the mesh then lacked ([portal runs](#portal-runs)), was given a 2-point path that began on the embrasure over it
every 2 s and stood there in its walk for more than 2,200 ticks). **Observed** (original 1.0.65 through the harness, a run order of ~310 units, position polled ~25 Hz): the walker
follows sqrt(2 a d) to a stop, 61 u/s with 8.9 left, 42 at 3.9, 22 at 0.9, 6 just before stopping, about 1.1 s from 230 u/s. Meitou
(`MovementSystem.StopSpeed`) takes sqrt(2 a d) for the distance left after the tick's step, -a dt + sqrt((a dt)² + 2 a d): taken at the tick's start
the 30 Hz step lagged the curve and a walker reached its goal at ~36 u/s and stopped dead (#742). A re-issued order within 2 units of the last goal is ignored. Facing is instantaneous (**Verified**, `FUN_14065ffa0`'s path branch after the agent step: CharMovement `+0xd0` takes the way the agent moved, agent `+0x60`, when that is faster than 4 u/s (`DAT_14168bf24`) and no body pushes it (agent `+0xc0` left at 11 by `FUN_1401476f0`); else the funnel's steering direction, agent `+0x50`, which is zero once the agent's state `+0x88` leaves 2, and then the facing stays); the drawn node turns after it at a limited rate ([animation](../animation.md):
20 rad/s, 4 in the combat stance), animals `turn rate` × 0.1. Meitou: `MovementSystem.PathAcceleration`,
`FinalArrive`, `GoalOccupied`. A walker out of combat keeps the agent's velocity vector (previous tick's `Velocity`), moving it toward path direction x wanted speed by at most a x dt, so a turn costs the speed the change of direction takes (no cos cut, no turning on the spot); its facing is its velocity's direction (the path direction while it starts; engine reading: facing the path direction while the velocity lags makes it slide sideways through turns) and the drawn body follows it ([animation](../animation.md), drawn facing), and a corner the velocity has carried past (within 10 units, behind it) counts as reached while the velocity heads on toward the next point and the corner passes the cut test below (engine choice, #1671: a stair's foot and first step behind a walker that reached the foot moving the other way were passed, and it ran along the ground under the stair). Fighters keep the older turn cut (engine choice). Corner braking (**Verified**, `FUN_140147fd0`, the corner from the funnel `FUN_140146a60`, constants 0.1 and 2.0 from the decompile's data table): in the walking state, once the distance to the corner along the velocity's direction, less 0.1 Havok units, is under the stopping distance v²/2a, the wanted speed drops to √(2a·|sin θ|) (Havok units), θ between the velocity and the funnel's steering direction (`FUN_140146a60`'s first output; the corner, its third, gives the distance); when the wanted speed already fits under it, the agent steers square across its velocity toward the corner's side at the wanted speed. Meitou: `MovementSystem.CornerBrake` on each waypoint but the last (in world units: 1 unit margin, √(2a·10·|sin θ|)). Meitou tests the point past it (engine reading, #429: tested against the corner, θ is about 0 on every head-on approach, so a walker over ~44 u/s braked toward a stop short of each waypoint, Observed in Meitou). The original's corner is never behind the agent: the funnel starts at the first portal it has not crossed, and each path tick `FUN_140144330` moves that cursor past every portal whose line its X/Z position has crossed (**Verified**, decompile). Meitou's past point has no such advance, so a past point nearer than the corner or within 10 units is not tested (engine choice, #1387: a path [a point 19 away, the walker's own spot] made it steer square across toward its own spot every tick and circle it at full speed), and a waypoint whose successor lies within 2 units of the walker (4 in height) is passed. A walker near a corner whose next point is as near and on its floor passes both when it can cut straight to the point after them on that floor too, so a short leg square to the way (5 units along the side of an L-House's door, a wall's end between the two) is not walked (`MovementSystem.ShortLegPassed`, engine choice, #3663: a runner passed that corner at 60 u/s, could not cut back round the wall's end and ran back and forth over the corner eight times). One that must still come right up to a corner it has run past brakes into it. On open ground (the walker, the corner and the next point all within 2 of the terrain's height) a corner is also passed once the walker, within 10 of it or, with a clear way of up to 200 units toward the next point, within the way it needs to stop past that (`OvershootReach`), stands beyond the line through it square to the path's mean heading there, which stands in for the portal's line (`MovementSystem.PastOnGround`, engine choice; not beside a stair, where one past that line is not through the portal, #1671). A corner whose cut is refused is otherwise passed only within 0.5 to 2 units of it, which walkers held 8 apart by their footprints cannot all do, and on hills nearly every leg climbs or drops more than 4, so its cut is tested along the whole leg and refused wherever that line meets a wall. The leg from a long route's last navmesh point to its first coarse point is such a leg. **Observed** (#2874's save, headless, the camera following: its squad of 11 sent from (-109300, -500) to (-109165, 10170), 10,700 units north over the hills): at the joint (-109152, 5664), whose next point is the coarse cell centre (-108960, 5856), 92 higher, the cut was refused and three of them circled the joint 2.9 to 7.5 from it at about 35 u/s, still circling when the run ended 150 ticks later with the others up to 350 units on; with the rule all 11 pass it together. Where the past point lies more than a right angle from the corner as seen from the walker (the path doubling back there), the corner itself is tested, as the original's is (engine choice, #1570: steered square across toward the past point behind it, a walker zigzagged short of a ramp's top landing at Waystation until the carried-past rule skipped the landing, then walked down the ramp under its goal, Observed in Meitou on #1570's save). A waypoint but the last is passed within 5 units, or within its stopping distance + 1 when longer (up to 30), where the cut to the next point is walkable for twice that (the whole leg when it climbs or drops more than 4: from beside a stair's foot the first 17 units toward the top ran beside the stair, #1671) and stays on the leg's own layer: no step more than 4 off the straight rise to that point where a surface lies at that rise (`CornerPass`, `CanCut`, `LeavesLeg`, engine choice; the layer test, #1414: a stair's foot cut across the ground beside it led town guards under the stair and into the storey below their upstairs goal), so a fast walker rounds such corners without braking. A corner whose next leg climbs or drops more than 4 is passed within 5 only, and a walker brakes so that it takes a turn of more than 30 degrees onto such a leg (its own leg, or one starting within 40 along the path) at 30 at most (`StairEntrySpeed`, engine choice, #1671: at the level-corner speed a fast walker turned too wide and ran off the stair's side). Not yet: animal `turn rate`. A reached waypoint is passed in the same tick.
Combat steering ramps 15/s, with turning/backward/arrival caps. Combat-move-speed multiplier
and water factors 0.75/0.5/0.4 apply separately (`FUN_14065dba0`, by water state 1/2/3; Meitou scales the fight steering by the water factors, `MovementSystem`). No independent slope-speed term was found.

A speed order (standing orders 0-2 and 16, `FUN_1405caa50`) writes the mover's own mode (CharMovement `+0x20`) and Task_Move's update applies
that mode every frame (`FUN_1405c68a0`), so a change takes effect during the walk (**Verified**, decompile). Meitou: `Orders.SetRunSpeed` gives
the new mode to a walk under way in the old one (#691); a walk a task started in another mode keeps it (engine choice).

### Force speed

The squad template's `force speed` is copied onto its platoon (`+0xb0`, `FUN_1407ee2d0`; **Verified**): 3 (grouped, the value of 848 of 961 base templates) becomes 4 = no change; 0 walk, 1 jog (cap 55), 2 run (cap 999) are
used by 17 templates (mostly rebirth.mod: wolf, beak and landbat packs, borderguards). Two readers, both **Verified**: the speed selector `FUN_140342a30` of the patrol, go-somewhere, travel-to-town and go-home tasks replaces
the requested mode outright with it (after the AI package's mode and the carrier rule, before the slave rule `FUN_1405c8aa0` = 2 that forces run), and the move-task start `FUN_140332390` replaces only the package's mode, then
takes the larger of the result and an explicit task mode when both are not 4 (so it never lowers an explicit mode); the carrier rule raises walk to jog (mode 0 to 1) in both. The move-task start (slot 6 of `Task_Move` and the `Task_MoveToDoor*` tasks)
does all of this only for a character whose faction has no player flag (`+0x250` null), so a player's carrier keeps the mode it was ordered at
(**Verified**, decompile). **Observed** (static reading): 243 Getting food's walk to the store is such a move (244 `Task_grabOneFood` sets no mode; its need of
state 1 is met by row 1 Moving), so a player character fetches food at the mode of its speed selector (Meitou: `TownDutySystem.ErrandMode`, #1042). Meitou (`MovementSystem`, `Squad.ForceSpeed`): the raise every NPC member's walk or jog mode gets (the rule both
readers share), and the carrier raise for NPCs only (#995); lowering by the selector is not applied. The slave rule is not modelled here.
The carry-out tasks 224 / 274 go through neither reader. 224's update (`Task_TakeIntruderOutside` vtable `0x10`, `FUN_1403355e0`, **Verified**) writes mode 0 into the mover of a character whose faction has no player flag and drives it with `FUN_1405c68a0`, which applies the mover's own mode, so an NPC carries a body out at its race's walk speed and a player's carrier at the mode it has. 274's class has an update of its own (`Task_TakeIntruderOutsideTown` vtable `0x10`, `FUN_140335830`, **Verified**: the vtables holding each function, by their RTTI names in the exe), which writes mode 2 for any faction, the player's too, before the same helper on every call: the carry out of town is at a run, a speed order given on the way is overwritten, and the mover keeps mode 2 afterwards. The rest of 274's vtable is 224's (`0x28` `FUN_14033da80`, `0x30` `FUN_140335480`, `0x38` `FUN_1403356e0`; `0x08` and `0x18` are empty in both), **Verified** the same way.
**Observed** for 224 (original 1.0.65 through the harness, the #1024 save, the carrier's mover read every 0.7 s from the lift to the drop): mode 0, cap `+0xbc` 15 = the race's `walk speed`, speed `+0xb8` about 15, top speed `+0xb4` 82.9 (Meitou's S for it: 80.7 to 83); mode 2 before the task started. Meitou: 224 walks (`TownDutySystem.CarryOutMode`, kept from the carrier raise by `MovementSystem.CarriesOutAtWalk`; a player's carrier at its own mode); 274 writes `CharacterCold.RunSpeed` 2 and runs, for an NPC's duty and a player character's job alike (`MoveStart.ThrowOut`; the player's job writes it again on each of its steps).

### Running after a moving target

Task_Move's update (`FUN_140354600`, Task_Move vtable `0x10`, **Verified**) runs every frame. It re-aims at its target (the move helper `FUN_1405c68a0`, which applies the mover's own mode
and then sets mode 2 while the mover's AI senses aggression, AI `+0xb8`, its own goal intends some, status `+0xac`, or its faction is threatened, AI `+0xb4`:
[senses](perception.md#senses); for every faction, the player's too),
then, when the target is a character (vfunc `0x20` = 1) whose current speed (Character vfunc `0x48` `FUN_1405c83d0`: the mover's `+0xb8`) is above 20 (`DAT_141683188`),
sets the mover to mode 2, run. The mode setter (`FUN_140665150`, CharMovement vfunc `0xa8`) gives `+0xbc` the race walk speed for 0, 55 for 1, 999 for 2 and 3.
**Observed** (Frida on 1.0.65, Rebirth): workmasters run after a jogging slave and walk again once it stops. Meitou: `SpeedMode.Chasing`, used by the Shout job's
walk to its slave (188, `move_on_free_will` toward it). Meitou's other walks aim at positions.
**Observed** for the threat test (original 1.0.65 through the harness: Rebirth on day 10 around 20:50, a player squad of escaped slaves, a Dust Bandits squad
spawned 700 east of one of them, that one in walk mode on a move order to a point, another member ordered to attack the bandit leader; the walker's mover and AI read
every 2 s): the mover's mode `+0x20` stays 0 throughout; while AI `+0xb8` or `+0xb4` is above 0 (each alone too) the cap `+0xbc` is 999 and the speed `+0xb8` the top
speed 31.4, and with both at 0 the cap is 15 = the race's `walk speed` again. Its goal's status `+0xac` was 0 (a move order).

The mover's own mode (`+0x20`) is 0, walk, from its constructor (`FUN_140664ec0`, **Verified**), then whatever wrote it last. Its writers (**Verified** each; **Observed** that
there are no others: a search of the decompile for writes through the character's mover, Character `+0x640` and a task body's `+0x58`):

- a speed order (`FUN_1405caa50`, player faction only) and a recruitment (`FUN_1407ff8b0`: 2 for each recruit) and dialogue action 23 (`FUN_140680560`: 2);
- a load, with the record's `speed mode` when it holds one other than 4 (`FUN_140626f50`). The save writes the key only for a character whose faction has the player
  flag (`FUN_1406280a0`), so an NPC's mode is 0 again after a load;
- the move-task start `FUN_140332390` ([Force speed](#force-speed)), for an NPC: the task's own mode when it has one, then the mode worked out from it (the running package's
  speed mode in its place, even its 4; the platoon's force speed in that one's place; 1 for a carrier with either at 0; never below the task's own), unless that is 4;
- `Task_EnterBuilding`'s update (`FUN_1403359a0`): the running package's speed mode when not 4; `Task_HuntingSmell`'s (`FUN_140333bd0`): 2; the carry-outs' above.

Only the movement tasks drive the mover (**Verified**: the vtables holding the callers of the move helper `FUN_1405c68a0`, by RTTI name: `Task_Move`, the `Task_MoveToDoor*`
tasks, `Task_Follow`, `Task_FollowLeader`, `Task_EnterBuilding`, `Task_LeaveBuilding`, `Task_GoHomeTown`, `Task_GoHomeTownFast`, `Tasker_GoSomewhere`, `Task_TravelToTargetTown`,
`Task_TravelToMissionTarget_ArmyFormation`, `Task_MoveBowRange`, `Task_StealthKO`, `Task_HuntingSmell`, `Task_WorshipTarget` and the two carry-outs). An action is reached by
the move its plan puts in front ([planner](ai-tasks.md#planner)): state 1 (at the location) has one provider, row 1 Moving, and state 46 one, row 67 Running (**Verified**, the
TaskData lists, `TaskDataTable.Providers`). The task factory `FUN_14032ebd0` builds `Task_Move` with no mode of its own (4) for rows 1, 29 and 40 and with 2 for row 67
(**Verified**, decompile). So an NPC runs to what needs 46 (first aid 25, splinting 249, lifting 68 / 213 / 225 / 246, capture 240, restraining 166, 181, 182, the robot repair 60,
smashing 272) and its mover stays at 2 afterwards; to what needs 1 (operating, hauling, filling, building, lockpicking, looting, collecting an item, talking, a bed, a cage) it
moves at its package's speed mode, else its squad's force speed, a carrier's walk raised to a jog, else in the mover's own mode. A player character moves in its own mode in
both. Either runs while the helper's threat test holds (an attack goal 16, 21 or 144 intends aggression, so its mover always runs) or the target moves faster than 20; so does the
Moving step a goal's plan puts in front of a fight on a target beyond 50 m ([leaving a fight](combat.md#leaving-a-fight)).

Who the helper's run under threat shows on (**Verified**: the update slot of each `Task_*` vtable, by RTTI name, read for what it calls after the helper). It is the last
to set the cap in `Task_Move`, the `Task_MoveToDoor*` tasks, `Task_EnterBuilding`, `Task_LeaveBuilding`, `Task_MoveBowRange`, `Task_StealthKO`, `Task_HuntingSmell`,
`Task_WorshipTarget` and the carry-outs. Three callers set the speed after it: `Task_Follow` and `Task_FollowLeader` write their own cap (`FUN_14033b350`; toward a
target hand of type 0x22 the update sets mode 1 and ends in the helper instead), the travels and the walks home (`Task_TravelToTargetTown` `FUN_14033ae40`;
`Task_GoHomeTown`, `Task_GoHomeTownFast` and `Tasker_GoSomewhere` `FUN_140338970`) write the speed functor's cap ([force speed](#force-speed)), and the formation a mode
or a cap of its own on every path (`FUN_140349e70`). The other moving tasks do not call it: `Task_Patrol` and `Task_PatrolTown` move through `FUN_1405c6b30`, which
sets mode 0 and asks no test; `Task_InvestigateAlarms` (209, 210, `FUN_140354260`) moves the mover itself and sets mode 2, and `Task_PatrolTownViolent`'s update
(`FUN_14033bbc0`) sets mode 2; `Task_Runaway` (35, 280, and 278's class, which shares its update) moves the mover itself and writes the cap 999 (`FUN_14034b440`,
`FUN_140336820`); `Task_TownStalker` and `Task_FollowAndTalk` move by the follow update (`FUN_14034c430`, `FUN_14034c240`); a fight's movement is the combat class's.

Meitou: the mover's own mode is `CharacterCold.RunSpeed`: 0 for an NPC until written, 2 for a player character (engine), written by `Orders.SetRunSpeed`, a player character's
load, `DialogueSystem.Recruit`, action 23, `MoveStart.Start` (the move-task start; a dismissed character keeps its mode), `MoveStart.ThrowOut` (274's update),
`MoveStart.EnterBuilding` (156's: the AI's walk into the home building and 216's run into the building it ransacks) and `MoveStart.HuntSmell` (176's). The
walks that take the move start: one with no mode of its own (`TaskStart.StartOwn`, `MovementSystem`'s walk start: the AI's and the orders' walks), the order 67
(`EngineOrders`), and the approaches of first aid, lifting and smashing (row 67), production, construction, looting, the lock, cage, shackle and bed tasks, a gate's
bashing, an item's pick-up, the arrest's walk to a cage (`ArrestSystem.ToCage`), and a food, loot, stash, fetch or ditch run and a carrier's walk to a cage under 112 / 281 (`TownDutySystem.ErrandMode`; row 1).
**Observed** for 112 (original 1.0.65 through the harness, Fogmen carrying a captive at a Fog Islands nest): after a stretch of 36 Patrolling town (`+0xbc` 15) the carrier's
cap is 55 and its speed `+0xb8` 55 to 57, its top speed `+0xb4` 87.4.
A lift writes the mode only when it walks to the body (`CarrySystem.Schedule`): **Observed** (original 1.0.65 through the harness, Stack's guards arresting a player
character, orders 240 then 112, 8 runs): a guard that ran up to the body (act 67) carries it in mode 2 at its top speed, 77 to 82; one that lifts where it stood (act 240
straight after 4) stays in mode 0, and 112's walk raises it to mode 1, cap 55, speed 55 (top speeds 78 to 85). A stealth knock-out's
approach reads `RunSpeed` itself (`Task_StealthKO` drives the mover). `MovementSystem.PathSpeed` raises an NPC carrier's walk, applies the force speed and asks the
helper's threat test on every tick of a walk, for a player character too (`MoveThreat`): a walk or a jog runs while it holds, the walker's own mode is not written and a
group walker keeps its group's cap. The test is not asked of a fight's movement, a follower, the engine's wander, a travel (the functor's cap is its pace,
`CharacterCold.PaceCap`) or a walk on a row whose task sets its own speed (22, 36, 53, 130, 127, 128, 215, 209, 210, 35, 280, 165, 278). An alarm's
investigator runs (mode 2, `AiSystem`'s walk to it).

### Bodies in the way

Which character states block or push a living character's movement (path walking, the animation-driven root-motion step, the fight repulsion). Soft avoidance only: the nav agent holds a list of the
characters round its owner and tests each as a circle (its footprint radius plus the agent's); the same loop ends a walk short when another body covers the goal.

- **Verified** (decompile; chain read function by function): the agent `FUN_1401476f0` (called from the velocity setter `FUN_140147ca0`, and from `FUN_140147fd0` when the agent is in
  external-velocity mode 3, which `FUN_14065ffa0` sets for the animation-driven move and for the fight steering; ordinary path walking goes through `FUN_140146a60`, not read) walks the vector at its `+0x100` +0x68 / +0x70 (0x28-byte hands);
  `FUN_1401468a0` stores that owner object from `FUN_140661f90`, which takes it from Character vfunc `0x68` (`FUN_1405c8700`, the object `FUN_1402e9740` reads as the fight's flocking list). The
  list is filled by `FUN_14085a070` ([combat](combat.md), "Deciding"): every other character except one for which `FUN_1407d1440` holds (**ragdolled** by a WHOLE/CARRY_MODE request, or
  **carried** `+0x3d4`, [ragdolls](ragdolls.md#ragdollpart-and-requests)), in a **bed or cage** (`+0x2f8` != 0), or **sitting** (status `+0xb8`, `isSitting`), within the two radii + 40 horizontally and 20 up.
  Each entry is then re-tested by `FUN_1401476f0`: status `+0xb8` clear again, Character `+0x1a9` set (the character is near the camera or an active zone: a level-of-detail flag from `FUN_1405c9f60`) and not carried. Its circle is the
  other's `getRadius` (`FUN_1405c83b0`: footprint × size) plus the agent's own radius (`+0x70`); the agent works in a tenth of world units (positions and the
  other's radius × 0.1). Each overlapping body's push-out is the overlap × (0.5 + (other's radius − own) / the two radii), at most 1 agent unit (10 world
  units, a startup constant read from the exe), so two humans each take half and a smaller body takes most of it; exactly on top of each other (within
  0.001 per axis) it is the other's radius, in a random direction. It keeps the deepest push-out and the way out of it; under 0.001 nothing is pushed,
  and a prone agent (`getProneState`, vfunc `0x368`, not 0) takes × 0.02 of it. The push-out is added to the agent's own position: in mode 3 by
  `FUN_140147fd0` itself, else by the velocity setter `FUN_140147ca0` it calls. The velocity setter also turns the wanted velocity: one heading into the
  body with a cosine to the way out under −0.8 gains ±0.5 of its own perpendicular, on the side away from the body, and every pushed one gains
  max(push-out, 0.01 agent units) along the way out. In the same loop, while the agent's `+0x88` is 2, a goal (`+0x40`) within another's radius sets it to 1: the walk ends short. The
  movement update `FUN_14065ffa0` calls `FUN_140147fd0` in each of its movement branches (the path one only for a character near the camera, `+0x1a9`, else
  `FUN_140148ac0`, not read), so each agent puts itself out of the bodies it overlaps by the overlap, and one walking into another puts itself back out.
  **Observed** (#1585, the original): a Bonedog run to one spot with its owner stops behind or beside her and neither drifts.
  **Observed** (#2115 save, two skeletons with backpacks; the original 1.0.65 through the harness, `kh track --motion`): saved 7.1 apart, both
  part to 8.0 (two radii of 4) standing. A move of the two sends the last one selected to the click and the other to the scatter point 5 away
  (`Formation.Scatter`): the order loop (`FUN_1407f9e20`) walks PlayerInterface's `selectedCharacters` set (+0x208) from its head, where a new one
  goes; Meitou orders the selection last selected first (`MovementSystem.GiveMove`). Of two walkers in contact mostly one is pushed out in a
  frame (its agent's `+0xc0` holds the other, the other's stays 11), and the pushed one draws ahead: walking abreast, the pair fall into single file
  about 8.5 apart before the end, and stop one behind the other facing their way (end facings within 5 degrees of the heading going east and
  south-east, 20-40 south-west). They end 7.98-8.02 apart, 11.97 when they walk north, with their backpacks overlapping at 8.
  The characters step one after another, each agent testing the others where they stand at that moment. One of the pair was
  pushed in the frames that began with the two agents under 8.0 apart (three walks, 1214 frames, 1 off): it tests the other where the last frame
  left it. The other was pushed in fewer: going east and south-west those fit the gap from its place to the first one's after that frame's step
  and push-out (6% and 20% of the frames off, against 66% for the gap the frame began with), going south-east neither fits better (9%, 7%).
  So abreast the first gives way each frame and the second, testing it after it has, mostly keeps its line.
  Meitou steps all characters at once from the last tick's state, so a character tests a neighbour of a higher slot where that one's velocity and
  its own push-out out of the character put it this tick (`MovementSystem.SteppedAway`; the slots' order is an engine choice, the order this
  pair stepped in). **Observed** (the same save, headless, the four moves of the harness runs): the two end within 2.3 units of the original's
  places, facing within 8 degrees of them but for one going south-east (163 against 142-146), with either of the two on the click. Each tested against the last tick alone,
  both gave way every tick, were turned off their lines and stopped facing 27 to 53 degrees apart, toward each other.
- **Observed**: a living character is a `PhysicsHullT` box ("hull size X/Y/Z" of the race, `FUN_140661a70` -> `FUN_1404ccb50`), a kinematic PhysX actor in group 0 that rays hit
  ([combat](combat.md#line-of-fire-and-the-hit-shape)); a ragdoll's
  shapes are group 3/4, which skip groups 0 and 1 ([ragdolls](ragdolls.md#collision-groups)). Nothing found makes a body physically stop a walker, and the root-motion step goes through the same agent.

| State | In the avoidance list (blocks, pushes, covers a goal) | Meitou |
|---|---|---|
| Standing, walking, fighting | yes | yes; two walkers on their own paths, out of a fight, are not solid to each other and only push apart (`MovementSystem.InTheWay`). **Observed** (#1024 save, headless): solid to each other, some 20 thralls walking both ways on the dome's stair stood still and a carrier among them made about a unit a second |
| Crawling / staying low (not ragdolled) | yes (`FUN_1407d1440` is false) | yes |
| Knocked out or dead (ragdolled) | no | no: separation, contact, covered goal, fight steering (`MovementSystem`, `AnimationSystem.Relocate`, `CombatSteering.OutOfFlock`) |
| Carried | no | no |
| In a bed or cage | no | no for the fight steering; engine choice: still solid to a walker's contact (a bedded body is never moved) |
| Sitting (resting on a seat) | no | no for the fight steering; engine choice: a walker steers past a sitter (separation) but is not blocked |
| Beyond the LOD range (`+0x1a9` clear) | no | not modelled (depends on the camera) |

Height: the list holds only bodies within 20 in height (`FUN_14085a070`, [combat](combat.md)); Meitou's separation, contact and covered goal test the same (`MovementSystem.AddSeparation`, `CoversGoal`), so a body on another floor does not push a walker. The separation query looks no farther than a body can be touched
this step (the largest footprint and the fastest speed of the last tick, `MovementSystem.SeparationReach`), which finds the same bodies as the list's 40.

Not modelled: a conscious ragdolled character (a stagger that ragdolls a limb or the whole body) is left out in the original; Meitou keeps it solid unless it is incapacitated.

### Made on the mesh

**Verified** (decompile): the movement's init `FUN_140661f90` makes the nav agent (`FUN_1401468a0`) at the character's position and takes the agent's position back as its own (not for a character getting up, `+0x278`, whose agent is within 20 squared of it on X/Z). The agent's setter `FUN_140145e50` scales the position by 0.1 and asks
`FUN_1403a20b0` with a reach of 500, which changes only the height (it logs "Position mismatch" when X or Z moved); with no face found the constructor snaps within 30 (`FUN_1403a2fa0`, the agent's radius).
**Observed** (original 1.0.65 through the harness: the #1024 save with its knocked-out leader's saved position edited, his height read at load; floors are Meitou's mesh heights there): the face nearest in height in the column wins, up or down. Where the floors
are 3682, 3705, 3765 and 3851, a saved 3720 loaded on 3705 and 3750 and 3762 on 3765 (the body lying 8 to 9 over the floor); where the only floor is 3855, saved heights 3500 (under the terrain), 3632 and 3700 loaded on it.
Meitou (`SavedCharacters.Make`, `IWalkability.SeatHeight`): a character made from a save that stands on no surface (`StandRise` / `StandDrop`; a polygon within `EdgeTolerance` counts, engine choice: Meitou's walkers stand that far off an edge and would change floors at a load)
is put on the column's surface nearest in height (from a hill hidden inside a building on its lowest floor, `HiddenHillFloor`, "Heights" below; engine choice) and its saved ragdoll is dropped; a column with no face keeps the saved position (no 30-unit snap), and so does a character over every face of its column
(engine choice: the floors of a building the save or the world's state adds enter the mesh after its characters are made, and the ground under them would take it).
A load seeds `NavSystem.Runtime` and `TerrainEditLayer.Shared` from the save (`SaveNavSeed`, `GameSaves.PrepareSaveNavmesh`) and waits for the mesh round the save's first player character before it makes the world, so the initial zone load hits the on-disk cache with the final building hash and the player's squad there is made on it; a character made where no mesh is loaded keeps its saved position.

### Walls

Every move of the nav agent, the animation-driven one (root motion, mode 3) included, is a circle swept against the walls round it.

- **Verified** (decompile): after the velocity is chosen, `FUN_140147fd0` moves the agent by velocity x dt through `FUN_1401445d0`, which sweeps a circle against a list of
  wall segments (0x20 bytes each, gathered by `FUN_1403a4fd0` within the agent radius `+0x70` + 6 Havok units, re-gathered when the target leaves 0.8 of that range) and returns
  the first contact's fraction and normal. Only segments the move closes on count (dot below -1e-5), and only those within 1 Havok unit (10) of the agent's height. The agent moves to
  the contact, the rest of the step is turned along the wall and swept again; with nothing gained it logs "stuck at". A step longer than 3 Havok units (30) is cut into several sweeps (their count: Observed).
- <a id="blocked-walkers"></a>**Verified** (decompile, `FUN_140147fd0`): the stuck branch only posts the red (`0xff0000`, `FUN_1406e1e00`) " stuck at <pos>" message and sweeps a scaled
  step again. In path mode (`+0x88` 2) the agent's polygon (`+0x14`, -1 off the mesh) is looked for among the path's, from the corner before the cursor to 4 past it; time
  outside them adds up (`+0x84`, the step's dt; 0 again on one of them) and past 5 s (`DAT_141685340`) state 1 turns 6, so the next step asks for the whole way again from where
  it stands (`FUN_140145cf0`). Nothing counts these asks; a walker blocked on its path's own polygons never asks.
- **Verified** (decompile): agent state `+0x90`: 4/5 asked (`FUN_140145cf0`), 1 following and 3 no path (the answer, `FUN_140144cd0`), 6 ask again, 0 none (`FUN_140144400`).
  CharMovement vslot `0x48` (`FUN_14065e800`) is false and `0x50` (`FUN_14065e830`) true only in state 3; `0x50` stays false during the destination setter's goal-offset retries
  (`FUN_140661270`: `+0x370` set, `+0x368` under 16; at the 17th a player-faction walker logs "Edge target to high - Completely stuck!", an NPC tries the road network).
  `Task_Move`'s check (vslot 5 `FUN_140332150`; rows 1, 29, 40, 67) ends the task only on `0x50` (with `notifyPathImpossible`) or on its chase addon (`+0x78`, `FUN_14033a800`,
  NPCs with a target only); `AITaskSystem::update` `FUN_14050d970` sets its replan flag `+0x26d` on `0x50` away from the target, and `FUN_14050d920` -> `FUN_14050d080` then deletes
  the order deque's front when it is the running task (**Observed**).
- **Observed** (the readers above; no other found): the original gives a move up only when a path request finds no way; a walker blocked with a path keeps its task and order
  for good. Which per-tick caller runs `Task_Move`'s vslot 5 was not traced. Meitou: a player's move order (`CharacterCold.OrderMove`, the original's Task_Move `+0x95`) blocked
  past `BlockedRepathLimit` / `ProvisionalBlockedLimit` ([own builder](#own-builder)) keeps its path, stands and asks again every 5 s (`BlockedRetrySeconds`); a no-path answer
  drops it as the original's state 3 does. Other walks still give up there (engine choice: an AI errand would otherwise stand at a wall for good).
  An NPC trying to walk a `GoTo` path outside combat for 5 simulation seconds within one unit of its starting point counts as blocked too.
  This catches steps cancelled by contact or sliding. Holds and pending path searches add no time.
- **Observed**: the segments are the navmesh's boundary edges (the swept radius is passed in a register the decompile drops; taken as the agent radius).
- **Verified** (disassembly of `FUN_140147fd0`): the sweep's radius is the agent's `+0x70` (passed in XMM3 to `FUN_1401445d0`; the gather range is `+0x70` + 6). `FUN_1401476f0`, the only body test in this
  step, yields a push-out direction and strength from characters overlapping the agent (nothing when none do); it does not cut the move short, and the original has no separate "end point must have a surface" test:
  the sweep alone keeps the agent on the mesh.
- **Verified** (disassembly of `FUN_140661f90`, `FUN_1401468a0`, `FUN_140145cf0`): the agent's `+0x70` is the character's `pathfind footprint radius`
  (copied to `+0x364`) x its size (vfunc 0x390, as in the animal building test) x 0.1 (Havok units), set when its movement is made; a path request
  copies it as its radius. So a small animal (a Bonedog pup: footprint 10 x its size, 0.35..0.85 by age) passes stairs and doorways an adult of its race does not.
  Meitou: path requests (`MovementSystem`, `Fighting`) and the sweep take `CombatSteering.Radius` (footprint x `ScaleK`); **Observed** (#1006, `probe walk`):
  a Bonedog pup ordered to a shack's floor 1 stopped on floor 0 with the unscaled radius and climbs the stair with it.
- <a id="measured-portals"></a>**Measured portals** (engine choice, `NavPortalMeasure`, `NavPortalWidths`): a triangle marks every cell it touches, so a
  collision shape's hole in the mesh stands outside the shape by up to a cell x (|nx| + |nz|) of its face (2.8 at 45°) and a passage between two shapes
  comes out narrower than it is; the original's generator cuts the triangles, and its search asks a diameter of 8 ("Gate codes"). For every exterior
  portal shorter than 12 whose two ends are wall vertices within 1.5 cells of two different convex shapes (`NavSolid`; each shape's outline is that of
  its part from 1 to the agent height over the vertex), the distance between the shapes is the portal's width when it is more than the edge's length (at
  most the length + 3 cells). The widths are cached with the mesh; the search and the gate flood (`NavQuery.Clears`) read one where the edge's length is
  too short for two wall ends. Measuring takes 13..25 ms of a zone's build (the six zones of #2039's save, 540..2100 ms each). **Observed** (#2039, the issue's save with its mods, zone 52.40, `meitou-tools probe --nav` and the gathered shapes): at
  the west end of a player's wall line the box of wall piece `436-zone52.40-INGAME` and the box of a placed `Rock_MenhirType_01` (`446-`, a mod building
  whose part takes `booze_barrels_three.xml` as its collision) stand 9.1 apart, and the portal between them, (93798,38278) to (93802,38284), is 7.2
  long. No radius-4 walker passed, so the walled base read as sealed with no gate route (town centre code 7, outside 0) and raiders took goal 270 on
  the nearest wall: 724 wall blows in 12 000 ticks. With the width 9.1 the flood joins inside and outside (code 0), raiders run goal 216 and no wall is
  struck. In the original (harness, same save and mods) no raider took goal 270, and a Skeleton Bandit on its way in was tracked at (93947,38153)
  outside the wall, (93801,38284) in that gap, then (93839,38329) inside.
- <a id="wide-walkers"></a>**Wide walkers** (engine choice, `NavAgent.SqueezeRadius`, `NavAdapter.FindPath`): Meitou's portal test reads the edge's
  length, which the triangulation sets, not the passage's width (but for the [measured portals](#measured-portals)). A walker wider than 4.5 (half `SeedPruner.MinPortalWidth`) that gets no path, or
  only the way to the [nearest point](#unreachable-goals) its loaded ground reaches, is asked again at 4.5, so it takes a route that fits it where there is one and
  every passage the kept mesh holds otherwise. Where 4.5 does not reach the goal either, it keeps the nearest point of its own radius: the two radii end at different points, and a
  walker that got the 4.5 answer only where it stood at its own nearest point went to and fro between them (**Observed**, `Vanilla729Plain`, 25.33 with zones beside it not loaded:
  wide walkers between (-28404,8964) and (-28152,8892)). **Observed** (#1367 save, zone 18.35, `probe path --nav`): the neck at the foot of the ramp up to Squin
  beside Bughouse `18.35:11-rebirth-INGAME` (-62208,16555) is 9.2 across from the steep hole's corner to the roof's edge in Meitou's mesh, 9.0 in the
  original's tile. Its edge there is 10.2 in Meitou's mesh (radius 5.0 at most), 13 in the original's. The player's Bonedog (radius 5.9) got no path to
  any goal on the hill above the ramp while radius 4 did.
- Meitou root motion (`AnimationSystem.Relocate`): after the slide, an end point with no stand-on surface (`IsWalkable(x, z, y)`: off the mesh, a drop or step beyond `StandRise`/`StandDrop`) keeps the
  farthest walkable part of the step (bisection) instead of dropping all of it; when no part has one but the ground is within `StandRise`, the step is made (the sweep saw no wall, and the original has no such test), and a body already standing where no surface is (pushed onto a mesh edge or into a hole) is not refused at all
  (**Observed**, a save: characters stood for 10+ ticks with every root step refused; `root-log`: 21 refusals over three fights fell to 1). Standing bodies no longer cut a root step short: the original only pushes
  overlapping characters apart, which `MovementSystem` separation does. The step ends on the surface there, else on the ground within `StandRise`,
  else at its own height (`StepHeight`, engine choice, as a walker leaving a hole keeps its height): a hole furniture cuts in a raised floor has the
  terrain far under it, and a step following the ground there put the character under the floor (#2024).
- Meitou fight footwork (`MovementSystem.SlideStep`): a steering fighter's step (with the separation push, else alone) whose end cannot be stood on is
  turned 30° and then 60° either way, shortened by the turn's cosine, and the first that can be stood on is made; on the mesh and in its
  `EdgeTolerance` band alike (engine choice: the footwork step is not swept against the mesh's edges). Before, such a fighter stood still, every tick:
  in #923's save (a Reaver 5.5 above the terrain off the mesh, nothing under it, `--nav`) the circling guards stood in the edge band nearest it,
  backed off into the rise beyond and stayed piled up under 1 unit apart, so none had the
  room to ask for a swing (`CombatSystem.BodyRoom`) and the Reaver took no hit in 1,000 ticks; with the turn none stood for the whole run and it was
  knocked out at tick ~1,260 (**Observed**).
- Meitou: `IWalkability.Slide` (`NavmeshWalkability.Slide`) for root motion (`AnimationSystem.Relocate`) and the combat approach step (`CombatSystem`): the walls are the edges that lead
  nowhere (no neighbour or tile link, not a zone-border edge the next zone links or that borders an unloaded zone, not into a closed door), within `SnapRange` (16) of the walker's height (engine choice: the mesh's own error on stairs);
  the radius is the agent's (footprint x size, above). Before, only the end point was tested, and with the 2-unit edge tolerance a step could cross a thin wall (Observed: on the Hub's
  navmesh about 3% of 1-unit random moves crossed a wall edge, none with the sweep). As the original's, a wall whose line the move does not close on is skipped, its ends too, also
  for a body already touching it (**Verified**, decompile `FUN_1401445d0`: the end-point test is nested in the closing test). **Observed** (#2151, headless probe, Stack's Storm House `19.29:16-Newwworld-INGAME`, four player characters ordered up and down its stair):
  tested by the nearest point instead, a walker pushed by one coming up onto a bend of the stair's side edge at -55451,1199,-12582 touched both edges there; its step
  down closed on the one, its slide along that one closed on the bend's corner of the other, every step came out zero and it stood on the stair for good; with the rule it walks on.
- <a id="walking-through-walls"></a>Meitou path walking and combat footwork (`MovementSystem.CrossesWall`, `OffTheWall`, `SteerOffTheWall`): a step that crosses one of those walls (swept with a circle of
  `CutClearance` 0.05, engine choice: at the agent's radius Meitou's paths, which run nearer the walls than that, left 21 of 58 squad orders short) keeps to its side as the
  original's agent does: a path walker pushed through a wall takes its own step alone, and when its own step crosses a wall that its path's current leg (from
  `CharacterCold.PathStart` or the point before, the `LegReach` 4 beside the walker) does not, it slides along it or stands and asks for its path again where the slide gains
  nothing toward the point. A leg that crosses the wall too (the walls within `SnapRange` take in the ground beside a stair) keeps the step as before. A steering fighter keeps
  the step only when it walks across a connected surface (`IsOnSurface` and `LineOfSight`, e.g. a stair over a lower ground edge); otherwise it slides along the wall (falling
  back to its unpushed step if pinned dead-on) or holds, so footwork and separation cannot push fighters through thin walls, closed doors, or into the edge band behind a wall
  where subsequent steps and root motion no longer see the wall. **Observed** (#1602; zone 33.29, the Metal
  Wallhouses west of Black Desert City, whose thin walls have the floor inside and the ground outside 1 to 2 apart in both meshes, e.g. 581.5 outside and 583.7 inside at
  7935,-13389 by Wallhouse `1395-Newwworld-INGAME`; headless, a new game's save there): in eight fights of 8 Dust Bandits a side against the walls and stairs (four spots, two seeds,
  3,000 ticks each), characters knocked or pushed off their path's leg, onto a floor beside it, walked straight at the next point through the wall onto ground 117 to 267
  round or with no way round: 16 times, once with the rule (a fighter's footwork); the ticks characters stood on a path rose from 89 to 185 in all. Over 251 orders to a squad
  of 10 between random points there, at Stoat, the neck up to Squin (#1367), the #1554 slope and The Hub, moves crossing a wall onto ground over 15 round fell from 140 to 1,
  every order reached before and after.

### Water states

**Verified** (`FUN_1405c7fd0`, `FUN_140886460`, `FUN_140885eb0`; Meitou `Speed.WaterState/InWater/Swim`, `MovementSystem.WaterStateAt`; the water state enters S, [speed](#speed-and-orders)):
- State of a character at height Y with body size g (`vtable 0x390`, 1 for humans): 0 when Y+2 is above 100 (the water level). Else 3 (deep) when 15g+Y <= 100,
  2 (waist) when 6g+Y <= 100, else 1 (shallow) only for a race with `swims` (race +0x79), otherwise 0. A carried character uses its carrier's.
- Top speed S replaces the run speed: state 1 caps it at 45; in 2/3 a race that does **not** swim (skeletons, fishmen, robots) walks the bottom at 2 x race `walk speed`; a swimmer's
  state-2 speed is its `walk speed`, its state-3 speed the swim speed.
- Swim speed = lerp(`swim speed mult` x swimming x 0.02, 6, 25) (`FUN_140015b63` is (c - b) x a + b: 6 + 19 x, not clamped; 25 at swimming 50, 44 at 100) x leg x hunger x limb-item (all four limbs, stat 23) x encumbrance factors x 0.6 per unusable arm, at least 4; 1 with no usable
  arm.
- Training: in state 3 swimming gains 5 XP (10 carrying) per second instead of athletics.
- Animation: category 4 (SWIMMING) records (`swim`, `swim carry`, `swim carry left`, `swim idle`) are the swimming clips; getting up in deep water plays `swim idle`.

**Observed/engine choice:** the original's Y is the height it stands at, in water the seabed; Meitou keeps a character on the navmesh's flat water surface (Y about 100), so the depth is read from
what it stands on while Y is within 2 of the water level (a deck above that is dry): a walkable collision surface within 5 under it (`WaterBed`; a building floor under the water level, Observed 97.7 at the Lost Armory, #345, wades in state 1 as the original's stand height gives), else the terrain, and size is taken as 1. Only the drawn height follows the original's idea (`World.DrawnPosition`,
`Speed.WadingHeight`): the seabed, and for a swimmer never below 100 - 15g = 85, exactly where the deep state begins, so wading and swimming join without a jump. A carried body is lowered by its carrier's drop.
**Swimming node height** (**Verified**, decompile and RTTI on Kenshi 1.0.68): `AnimationClassHuman` slot `0x38` (`FUN_1405b5590`) overrides the body node's Y (replacing `GroundOffset` and `FeetLift`) whenever the character is not in a bed or cage (`+0x2f8 == 0`) and is in deep water (state 3): starting from the seabed (`+0x698`), for a visible character of a swimming race with `Bip01 Head` it computes `floatY = 100 - headY` (the bone's derived Y), blends `(1 - w) * seabed + w * floatY` by the summed weight `w` of category 4 layers on the upper manager (`FUN_1405b29e0`), and clamps `y >= floatY` so `Bip01 Head` never drops under 100 (then lerps toward `y` while ragdolled). `AnimationClassAnimal` slot `0x38` (`FUN_1405b57d0`) runs for water state >= 2, sums ancestor local X positions to `Bip01 Head` times node scale Y, and raises `y` so that plus `y` is at least `100 +` race `swim offset` (`+0x68`). **Verified** (`male_skeleton` / `female_skeleton` `swim`, `swim2`, `swim idle`, `swim carry`, `swim carry left`): at movement scale 1.5, the standing ground offset and scaled clip root pushed `Bip01 Head` to 104.8-108.7 (above 100); `FUN_1405b5590` keeps `Bip01 Head` at 100.0 regardless of height, leg length or footwear lift. Meitou: `CharacterFeed.SwimOf`, `CharacterInstance.Swim`, `CharacterRenderer.ApplySwimHeight` (with the drawn wave surface in place of flat 100). A deck within 2 of the water level counts as shallow water, as the original's stand height would.
**Unknown:** what `+0x2f8` (nonzero returns 0) and `+0x3d4` (carried) of the character are exactly; the HUD/AI `me swim` gating
([ai-tasks.md](ai-tasks.md)) and animals' swimming.

Disabled legs,
body states and stealth modify distinct branches. Movement modes0 walk,1 cap55,2/3 cap999;
mode3 follows group's slowest. The HUD sets them as character orders 2/1/0/0x10 → modes 0/1/2/3
(Walk/Jog/Run/Group; **Verified**, character vtable slot 0x308 FUN_1405caa50, [ui-screens.md](ui-screens.md)). "Group"
is the selection, not the squad: [speed groups](#squads-travelling-together). Meitou keys the group to the
selection given the order (`CharacterCold.SpeedGroup`); NPCs in mode3 take their squad's slowest walker. FCS force-speed3 means NO_SPEED_CHANGE and remaps to4, not runtime
mode3. FCS `MoveSpeed` (editor enum, **Verified**): WALK 0, JOG 1, RUN 2, GROUPED 3, NO_SPEED_CHANGE 4. Follow/avoidance/formation use character footprint and previous neighbour state.
Squad formations: [squads travelling together](#squads-travelling-together). Off-screen arrival remains unknown. sitting characters are never pushed (**Observed** in play) (Meitou adds solid body contact: [simulation](../simulation.md#movement-and-paths)).

### Water costs

**Verified** (decompile): the path request (`FUN_1403aad30`) sets one factor on its `WaterCostModifier`, whose cost (`FUN_1403b57e0`) multiplies a water face's
(material 3) cost by it at any depth, with no speed term; the factor is RACE `water avoidance` a + 1, or 1 / (1 − a) below 0, halved for the player faction.
**Verified** (decompile): the factor is +0x74 of the movement's agent (`CharMovement` +0x320), 1.0 when made (`FUN_1401468a0`), set by `FUN_140661f90` and
copied into each request (`FUN_140145cf0`); a factor of exactly 1 sets no modifier. Before its A*, the request (`FUN_1403ae490`) tries the straight line to
the goal over the navmesh (`FUN_1403aaa90`) with `WaterEdgeFilter`, which rejects face data 3 and 5; a line ending within 1 of the goal is the path.
**Verified** (harness, `kh peek <character>+640*+320*+74`, game 1.0.65): a player Greenlander 3.5, a player Fogman (`Deadhive Worker`, a = 0) 0.5.

**Observed** (harness, the bridge to Fishman Isle in zone 31.55, that Fogman, run 84 and swim 15): ordered along the bridge from either end and from the
deck at its sagging middle, it walks the deck. From the water 110 west of the deck near the south end, ordered to the north shore, it swims 130 back to the
south end and walks 2,930 of deck, also with the factor set to 1.0 (`kh poke`); at 0.05 it swims 1,230 north and climbs onto the deck at the sag. None of
the three takes the swim to the north shore, 2,450 of water and 470 of land, though at 0.5 it is the cheapest by factor × length (1,700 against 2,990):
the original's choices are not that product over the straight lengths.
**Verified** (tile 31.55): the open water west of the bridge is a few faces as long as the zone, fanning from the zone's west corners to the bridge's west
side; the deck's edges round its holes, 5.3 over the water, are mesh ends; deck and water join at the south end and at the sag only.

**Engine choice** (`WaterCost.Of(CharacterCold)`, #2104): a unit of water costs the factor, or where that is more, the time it takes: the character's top
speed out of the water over its top speed in that water state (`CharacterCold.WaterTime`, kept by `BodySystem` from `Speed.InWater`; 1 in the shallows for
a race that does not `swim`, and the factor alone before the first body step). So a path never swims where walking round is faster. **Observed**
(`meitou-tools probe <save> move`, a save of that scene): on the factor alone the Fogman ordered along the bridge swims beside the deck; with the time
(its deep water 5.8) it goes as the original does in each of the four runs above. The own builder bands terrain water triangles by their shallowest
corner's depth (`Speed.WetStateOfDepth`, size 1) into areas shallow 2, waist 4, deep 5 (`NavArea`), and `CoarseRoute` its cells by centre depth (never
below 1).

## Squads travelling together

Source: kenshi_x64.exe 1.0.68; names from KenshiLib 1ce4a16. Constants are **Verified** (bytes at the loads in the cited functions);
the control flow is read from decompiles (**Observed**). The leader is never slowed for its squad; cohesion comes from the followers
aiming ahead of it.

**Slots** (`Blackboard::buildFormation` `14026db30`). Each platoon's blackboard keeps a map character → slot offset (+0x268) and a
rebuild flag (+0x260). `getFormationPositionOffset` (`1402703f0`) rebuilds when the flag is set; a character missing from the map gets
(0,0,0) and sets the flag. `Character::checkPlayerOrderForProblems` sets it when a follow order targets a squad mate. The head is the
squad leader, or, when the leader is on task 31 (player Follow) behind a member of the same platoon, that member. Every member except
role SQUAD_SLAVE (`AITaskSystem` +0x25c, enum SQUAD_1 0, SQUAD_2 1, SQUAD_LEADER 2, SIGNALS 3, SLAVE 4) gets a record: radius
r = 1.5 × movement radius, animal flag, and the slaves whose `slaveOwner` is that member. Offsets are in a frame where the head
faces −X, so +X is behind. The layout is FACTION `squad formation` (`fcs_enums.def`: RANDOM 0, CARAVAN 1, MILITARY 2; the file
literally reads `CARAVAN. MILITARY`). Random draws are uniform (`rand()`).

- MILITARY: humans and animals are split; per row c = ceil(n / round(√n)) with n = max(2, humans). Blocks in order: all slaves,
  animals with r < 10, animals with r ≥ 10, humans. Each block is rows of c, centred across, column and row step 2R + 10
  (R = largest r in the block), short last row centred; the first block's first row at x = 25 + R, each next block's at its R + the
  previous block's last row + 20 (`FUN_140269960`).
- CARAVAN: a single file behind the head. Each entry sits at x = previous edge + gap + r (edge = x + r): the head's slaves, then each
  SQUAD_1 member (gap 10..20, also after the head) followed by its own slaves (gap 5..10). If any member is SQUAD_2, the other
  non-animals take a random x near the front (head r + 5..10 up to 20..40) and step out to one random side by 10..50 until they
  touch nobody; the other animals start diagonally beside column entry i (± the radius sum) and step 2..5 outward until free.
- RANDOM: a circle at the origin of the head's plain movement radius (no 1.5) goes first; then everyone (the head too) at angle 2πu, distance u × 10√n (n = records), then pushed out of earlier circles with a 5 gap (`FUN_140268b70`);
  slaves (k) the same within √(50k) around (front-most x + √(50k), 0); then up to ceil(n/5) non-animals from the end of the list
  move to x = front-most x + 25 + r as a rear guard.

**Following** (`Task_Follow` update `14033b350`, shared by 141 Task_FollowLeader, 31 and the other follow tasks). Task 141 follows
(slot 6 `14034bac0`, **Verified**) the slave owner (handle `+0x330`): a character handle resolving in any of the character registries gives that character; a squad handle (0x5b) gives what
`140791600` returns, a fixed object (`+0xc0` of a global holder) whatever the handle (**Verified**, disassembly); a handle that resolves to nothing, or none, gives the own platoon's leader
(`140792b90`). Meitou: the leader of its master squad (`ObedientSlave.OwnerOf`), else its squad leader. Formation mode applies when the target is the follower's slave
owner or in its platoon (`14033b160`); the slot (slot 5 `14033b220`, **Verified**) is the owner's platoon's blackboard's when the owner handle resolves to one, else the own platoon's, and the owner's
formation holds its members' slaves whatever their platoon (Meitou: `MovementSystem.FormationOf`, the master squad's formation laying out the slaves of other squads that obey it, `OwnedSlaves`); otherwise the aim is target + normalise(me − target) × D, D = 20..40 drawn when the task is made
(`14032ebd0`). Formation aim (`1403335c0`): heading H (task +0xa0) starts at zero and eases toward the leader's horizontal movement vector (+0xd0/+0xd8, −X if zero) while the leader
moves, H += (dir − H) × 0.5 × dt (`GameLoop_DtScaled`), aim = leader position + H × leader speed + slot rotated from −X onto H, so
followers aim one second ahead of the leader. When the leader is inside a building the follower cannot enter, aim = A + (A − B) × 1.1 +
rotated slot × 0.2 (A, B: the door's two points, its leaf centre ± 15, [ai-tasks](ai-tasks.md) gate guards; 200 LEAVE_BUILDING walks to the same A + (A − B) × 1.1, so A is
the outer one, **Observed**: the aim is 33 past the doorway outside). The door is the building's first (`Building::getDoor`, vfunc 0x3e0 `FUN_1400f7080`; A from its `doorClosedPositionOut` +0x3bc), and the branch runs only while `FUN_140547500` is false: byte `+0xe0` of the building's `BuildingInterior` (`+0x1f0`), which the interior's setup `FUN_140551660` copies from the BUILDING's `allow animals` (**Verified**, decompile; a building without `interior` references gets no interior, `FUN_140551b20`, and reads false). "Cannot enter" is the follower's Character slot 101 (`0x328`): 1 for every person (`FUN_1405e5960`, Character and CharacterHuman), so the branch is an animal's; `CharacterAnimal`'s `FUN_1405c81d0` allows a building when its race lacks `cant enter buildings` (RACE `+0x9c`) and its radius (footprint `+0x364` × scale) is under 4.5 or the BUILDING is `cavernous` (`+0xc2`) (**Verified**, decompile; names KenshiLib 1ce4a16). The other readers of `FUN_140547500` (**Verified**, decompile): `FUN_140597030` keeps an animal out the same way (slot 101 and the byte both false) and then answers its default instead of `hasAnOpenDoor`: false for state 59 DESTINATION_IS_ACCESSIBLE (`FUN_1405a2820`), true for 168 DESTINATION_IS_ACCESSIBLE_ANIMAL (`FUN_1405a2860`, row 289's); the patrol draw (`FUN_14065eaa0`, [off-screen world](factions-squads-towns.md#off-screen-world)) lets an animal in only when both hold; the player's Move order (type `0x1d` in `FUN_1407f9e20`) on a building keeping a selected animal out, while the animal is not inside it (`isIndoors`, vfunc `0x1d8`, not equal), sends it to the point past the first door (its factor hidden in the decompile, read as the formation's 1.1: **Observed**; none: the navmesh point nearest the click, `FUN_1403a2300`, box 100), skipping the scatter, which draws no rand for it and gives the exact point only to the selection's first. Meitou (`Locks.AnimalEntry`, shared by all of them): the formation branch as above (`MovementSystem.AnimalDoorAim`), the first door the gates' (`LockSystem.FirstDoor`, door index 0), A by `DoorPoints.Outer` (`DoorPoints.PastFirstDoor`), the hold point taking the aim at the door's height; 59 and 168 in the door planner (`DoorPlan`; the main planner holds door states true, the doors being the movement's, [simulation](../simulation.md#planner)); the Move order in `MovementSystem.MovePoints` (`Formation.Scatter` skips the animal), its building the one whose navmesh lies nearest the order's point within 10 (the order carries the point, not the clicked object), a doorless one keeping the point itself (**Observed**, headless: a Bull ordered with two people onto a Stack house goes 48 past its door's leaf, the second person takes the first scatter draw); **Observed** (headless, the base data's Stack houses): Garru and Bulls (`cant enter buildings`) and Bonedogs of radius 4.5 or more aim 48 past the door's leaf, smaller Bonedogs, Goats and Small Spiders get no door aim. Meitou's `ShutOutAim` (people too, nearest door, every door locked and whole) is an engine choice.

Each update, with d the XZ distance to the aim: under 1 the desired speed (movement +0xbc) is 0. While the leader moves it is
d × max(0.1, 0.5 + 0.5 × dot(leader direction, own direction)): a follower that lags runs to catch up, one facing away slows. With the
leader standing: under 20 → 0, 20-50 → 10-20, 50-200 → 20-30, 200-500 → 30-999 (each linear in d², clamped). Speed 0 stops. Under 50
it steers straight (**Observed**, 1.0.68 `FUN_14065ffa0` mode 2: the nav agent accelerates toward the aim direction via `FUN_140147ca0`, then shortens its integration time if the step would exceed √d); from 50 to 100 it keeps that only
while it moved more than its speed² since the last update; otherwise it paths to the aim. Followers copy an allied leader's sneaking. (**Verified**: the two directions are the movement vectors +0xd0/+0xd8 normalised, not the facings; the 100 limit is the squared constant 10000 read as such, **Observed**.) Meitou: `MovementSystem.FollowDirect` (`CharacterCold.FollowDirect` / `FollowLast`) and `Direction(velocity)`; a follower without the flag and without a path yet stands until its path comes (**Observed**, #1980: it steered at its last path's goal or its saved spot, and two squad mates whose spots lay together jammed there, walking on the spot). The update hands the mover the aim on every call and keeps no timer (**Verified**, `14033b350`), so a follower at its path's end asks for the next at once (`MovementSystem.FinishPath`); given the wanderer's 3-10 s wait, squad mates stood while their leader walked on and fell up to 1,000 behind (**Observed**, #2166's save in the game host).
Engine choice: a follower whose own floor under the leader is over 20 off the leader's height paths to
the leader on its floor, d plus the height gap (**Observed**: Dust Bandits squad under its boss on the Hub Storm
House roof storey, stood "Following leader" on the floors below). Engine choice: otherwise a follower's path to its aim is asked at the aim's height (the leader's, or the door point's; `MovementSystem.AskFollowPath`), so it
ends on the surface there within reach of that height, else on the surface nearest it, never on the follower's own level (**Observed**, #1951,
#1981: resolved from the follower's height, guards' slots in or beside Slave Master Haga's sunken house, one over no navmesh, were taken on the
ground above it, and the guards ran up and down the ramp outside, the 20 test flipping at its top). Engine choice: a slot whose surface there
(`GroundHeight` from the leader's height) is over 20 off the leader's height is replaced by the leader's position only when the leader stands on an
interior navmesh (`InteriorNear`, reach 20; `MovementSystem.OffLeadersFloor`)
(**Observed**, #2051's save, the Ancient Lab's ramp beside its shaft: a slot over the shaft had its path end on the level 31 below, within the goal's
40 slack; followers walked down until the 20 test sent them back up, and the squad jostled on the ramp for good; one steering straight at the slot
walked off the ramp's edge and stood on the level below, under its leader).
Outdoor slopes keep their formation slots: **Verified** (`MovementTests`), rising and falling terrain preserve caravan spacing while another
building floor still redirects to the leader. **Observed** (#2125's save, real-navmesh headless replay, 1161 ticks): four Merchant Nomads followers
clustered 12..19 units from the leader with the unqualified height test; with the interior check they keep their places 271..382 behind it.
A squad shut against a wall presses at it until its patrol leads away: **Observed** (harness, #2155's save, a Land Bat pack in a canyon a player's
`Defensive Wall II` closes, its leader down inside the walls): the stand-in leader on PATROL (22) and its followers stood at the wall's foot for
about 20 s, each a few units off its spot with speed 3..7 and the moving flag flipping, then the patrol went off along the canyon and the pack
with it; none crossed the wall. Two whose saved spots lay in the wall's footprint were put on its walkway (height 1111) by the load. Meitou
(headless probe of the same save, 6000 ticks): the same stand at the wall, longer (the leader's patrol points there are all unreachable,
`PathResult.ShutOff`, until one lies in the canyon), and no crossing.

**Squad ground clicks** (Meitou, engine choice, **Observed** in `SquadRoute`). On a move of at least 200 units without
formation points, walkers starting within 200 of the first qualifying walker and aiming within 80 of its goal share its initial route.
The search uses the widest footprint and highest water cost at each depth. Each walker reaches the first turn and leaves the last on its own
navmesh paths, or follows the same road stops with its own exit check. A failed join or changed mesh or doors lets it search independently.
A client route proposal still goes through server validation. The route is all they share: on Walk, Jog and Run everyone keeps their own speed.
**Observed** (original 1.0.65 through the harness, four people of one squad in open ground, top speeds 70.5, 64.2, 47.8 and 46.4, one click about
1000 units away): on Run each ran at their own top speed, on Jog at 55 or their own when lower; only Group speed held them to the slowest.

**Speed groups** (Group speed, mode 3). `PlayerInterface::assignSpeedGroup` / `useSpeedGroup` give the selected characters one shared
`SpeedGroup`; nothing else creates one (**Observed**: no other callers), so NPC squads never use it. `SpeedGroup::getSpeed` (`1407f5740`),
once per frame: speed = the lowest max speed of members not down and not carried, whatever their own speed mode (**Verified**, decompile), centre = their mean position, direction = the sum
of their velocities. A member ahead of the centre (positive dot with the direction) gets speed × max(0.8, 1 − 0.001 × XZ distance to
the centre); others the plain group speed. `CharMovement::update` (`14065ffa0`:85-88) and `AbstractMovementBase::update` (`14065ef80`:18-21)
read `SpeedGroup::getSpeed` only when `speedMode == 3` and `speedGroup != null`; when `speedGroup == null` (after a load, after leaving a group,
or when ordered alone with no prior group), desired speed stays `999` (`140665150`), so the character moves at its own max speed, never
capped at its squad's slowest (**Verified**, decompile). `assignSpeedGroup` (`1407f97c0`) also runs, with 0, at the start of the order giver
`1407f9e20` (**Verified**, disassembly: `xor edx, edx` before the call), so on every right-click order it gives (Bodyguard 45 and Shift jobs go
through the job giver `1407f5a90` and regroup nobody). When the selected already share one group and the selection holds all its members, they
keep it; otherwise, when someone selected is in mode 3 or in a group, each selected character leaves its group and the selection gets one new
group, so a character ordered alone that was in a group gets a group of its own and, its group's slowest being itself, moves at its own max
speed. With nobody in a group, nobody in mode 3 or fewer than two selected with none in a group get no group (**Verified** against the
original's `assignSpeedGroup` and `SpeedGroup::getSpeed`, Steam 1.0.68 and 1.0.65 alike, names KenshiLib). In 1.0.65 a squad
leader set to Group speed with a slower mate and then ordered alone ran at its own speed (~120 units/s against the pair's ~45), with that mate
following it or not: Group speed never holds a leader to the followers' pace (**Observed**, Kenshi harness, two members of a player squad in
their base's open yard, the slower 44% encumbered; #729, #2036). Furthermore,
`CharBody::setCurrentAction` (`1405c6ec0`:48-50, **Verified** by decompile) calls `AbstractMovementBase::leaveSpeedGroup` (`140662b90`) whenever
any task other than row 29 (`0x1d`, `MoveCusOrdered`) becomes the current action: a character starting Follow (31), combat, a job, or any other
non-move-order walk leaves its speed group and moves at its own speed, and a follower is never in the group of the leader it was ordered to
follow (#1236). Meitou regroups the ordered characters on each right-click order through `OrderGiver.AssignSpeedGroup` (run from
`PlayerSystem.Inputs`, or from `MovementSystem` when `PlayerSystem` is absent), leaves the speed group in `TaskStart.Start` on any task other
than `MoveCusOrdered`, and in `TaskStart.End` unless a move ended with another move queued (the original's `leaveSpeedGroup` has no other
caller, so queued moves keep their group's speed), and gives a player character with no group (`SpeedGroup < 0`) no group cap
(`GroupSpeeds.Of` returns `float.MaxValue`). All seats of a server take their group keys from one counter (`PlayerSeat.TakeSpeedGroup`); a key
below 0 means no group.
**Meitou** (Advanced, **Keep group speed in combat**, on by default, #2733) retains Group speed for attacks. Retaliation and the individual attacks
at the end of Attack Move keep the existing selection. Pursuit respects the group cap alongside combat footwork. A new player order still regroups
its selection. Turning the option off restores the original rule.

## Own builder

DotRecast: cells2,height0.5,tile 288 cells (576 units),edges 24 cells,watershed regions,agent18/climb5,ground/water/door areas (interiors: one tile,
monotone regions, edges 24 cells; [Search cost](#search-cost)). Build asynchronously,
cache tiles and gate population on readiness. Query A* through portal clearance (radius per wall end; tile-border, seam
and area-change ends are open) and water/door costs. **Observed** (zone 18.39, `meitou-tools navmesh`): a Swamp Village
shack's stair straddles the tile line x−62208 and its foot came out as 6..8-unit portals, so a 2*radius rule kept radius-4
agents under the house; the west half's foot meets the walkboard in a near-miss T, joined as an inner seam.
A start polygon with no exit that clears the radius is left through its narrow exits (engine choice: the walker already stands
in it). **Observed** (zone 39.16, Stoat, scratch probe from ground-level points round its 25 doors): slivers beside door steps
(Y-House `16-` 35046..35064,−71590..−71582, 4..6 wide, one 6-unit wall-ended exit; Y-House `18-`; Old Storm House `20-`) held
8 of 1999 starts with no path at all, so a walker stopped or pushed there stayed stuck at the door; with the rule all 1999 path.
The same holds for a dead end of up to 32 polygons round the start (`NavQuery.SqueezeCluster`, `SqueezeOut`), opened again for each dead end the
way out leads into while the count holds. A polygon opened again is not entered from one reached through it (`NavQuery.Descends`): the two would be
each other's parent and the corridor's walk back to the start would not end (**Observed**, #1065 save, `probe walk --stream`: in one run of four a
path search grew its corridor list until memory ran out; the rule comes from the code, the run was not repeated with it). **Observed** (#1025 save, Cat-Lon's Exile `54.59:4-`, `probe path --nav`): a ledge of the interior mesh
beside a stair foot, a 6-wide strip (105560..105610) and two thin triangles (105608..105634, 124992..125000), is tied to the stair only by a
4.5-wide wall-ended edge at (105634,125000); fighters the crowd pushed onto it found no path (42 failed searches closing 2 polygons each in one
fight; a walker really shut out closed 143 and 2012), now every start on its three polygons and on the collision beside them paths out.
**Observed** (#1032 save, Outpost s-V `49.49:3-` with the interior Skinhouse HQ, `probe path --nav` and `crowd`): the 4 polygons between its two Generator II leave by a
7.2-wide wall-ended edge into one polygon and from that by a 6-wide one, so a search from there runs dry at 4 and at 5 polygons; with the limit at 4
four residents saved there (80917..80927, 82690..82699) stood for 28,000 ticks, at 8 they are out by tick 300 and up at their node by tick 800.
**Observed** (#1554 save, zone 21.31, `probe path --nav` and `squads`): a Black Dragon raid's leader stood at -46288,1491,-784 on a slope band of 19 polygons
left only through 4..5.5-wide wall-ended edges at x -46080 (-46067..-46091, -644..-650), each leading into one more dead end (searches ran dry at 19, 20, 22);
with the limit at 8 he and the squad following him stood for good, at 32 he is through by tick 300 and the squad travels on. The original's tile has
no ground polygon within 130 of the pinch (`navmesh --zone 21,31 --probe`): there the slope is off the mesh.
A search that starts on a closed door's polygon may cross that door's other polygons (`NavQuery.OfStartDoor`; engine choice: Meitou cuts a door's
area into polygons of at most 6 corners). **Observed** (#1691 save, a player's gate on a raised floor at -27112,1827,5640, closed, `probe path --nav`): its
door area is a wide polygon and a sliver along its west side; a marauder standing in the wide one found no path west (only along the
strip), now it paths out on both sides, and paths across the closed gate still fail both ways.
A walker off the mesh (engine choices): its path starts at its own position, then the nearest mesh point, which it walks to; if the nearest start polygon gives no path, or
one whose first 10 units it cannot stand along, up to 4 next-nearest starts are tried, then the nearest start within `StandRise`/`StandDrop` of its height,
which it walks out of the hole to (start polygons score 4 × plan distance + height gap). **Observed** (#780, the issue's save, a Scrawny Cannibal at
-96855,138,-52580 inside the base of Hive Village's Hive Commune Hut, carver y 95..219, no ground in our mesh or the original's tile, `meitou-tools probe --nav`):
the nearest starts were all on the hut's ramp and floor 32 above (score 52 against the ground edge's ~80, 20 away); it stood for good and its attackers on the floor
over it never reached it. Now it walks out to the ground and the fight goes on. The original (**Observed**, Kenshi 1.0.65 through `kh`, the issue's save,
2026-11-15): loaded, the cannibal already stood at -96838,138,-52567, on the ground at its own height 21 from its saved spot (not on the ramp), fought and was
knocked out within 30 game seconds; the spot is inside the hut's rock (the camera's centre snaps to its top at 193), so a live teleport there could not be tried.
Off the mesh means no layer over the spot within `StandRise`/`StandDrop` of the walker's height (`NavmeshWalkability.IsOnMesh`); a layer only beyond them does
not count. **Observed** (Holy Nation patrol followers on the ground at -56098,1079,-12942 under a ramp whose slope polygon lies 12.4 above,
`meitou-tools probe watch --nav`): counted on the mesh, every path started on the slope and ran into the ramp, so they stood for good while their squad left;
now the next start, the ground 5 east, takes them round the ramp's foot. Movement turns early for the next waypoint (within 5) only where it can stand along
the first 10 units of the straight line to it and that line crosses no wall ([walls](#walking-through-walls)), else it walks to within 2 of the corner
(`CornerReach`), or, where the next leg climbs or drops more than 4, to within half its step, 0.5 at least (`CornerReachOf`, `StairCornerReach`,
engine choice: the corner at a stair's foot lies on the edge the stair is entered by, and a walker turning from beside it crosses that edge's line
past its end. While a wall crosses the first 10 units toward the next waypoint, only within 0.1, `WallAhead`, `WallCornerReach`, engine choice.
**Observed**, zone 18.20, a Fogman nest's slope: the corner -61130,-51700 lies 2 before a wall's end, the next one 6 past it; Fogmen passed the corner from
beside it, slid along the wall's wrong side and never left, each new path starting with that corner; 5 of 120 placed there stood for good, none of
120 with the rule. **Observed**, the same new game, the Storm House at 53591, -93643: its stair's first step is 4 past the corner at 53623, 1054, -93603;
turning 1.8 before the corner, a walker met the stair's side 0.04 past the foot, slid along it on the floor and stood under its goal on the roof). While a step of it is held (`CharacterCold.BlockedRepaths` above 0) the straight line is tested every 0.25 units over its first 10 (`HeldProbeStep`)
instead of every unit, engine choice. **Observed** (#4577, a follower at -53129.2, 3628.9): a gap in the mesh under half a unit wide lay before its feet; each new path led round
the gap, the test missed it and passed the path's first two points, and the first step, a quarter of a unit, landed in the gap, so it stood for good. A step blocked on the navmesh part asks for the path again from where the walker
stands, up to 3 times since its last waypoint more than a stride (`ArriveRadius` 10) from where the count began (`CharacterCold.BlockedAt`) or order (`BlockedRepathLimit`), before the path and an engine GoTo are dropped (a player's move order is kept and
asks again every 5 s, [walls](#blocked-walkers)); a GoTo sent again to the goal of a walk given up (blocked past the limits, or no path) asks for its path only 5 s after
(`BlockedRetrySeconds`, `MovementSystem.WaitsAfterGivingUp`; a player's move order at once). **Observed** (#1054, a pack beast herd blocked on a slope at -91300, -118900, `probe cost`): the waypoint a new path starts
with is passed without a step, which began the count again, so a blocked follower asked for a path every tick; its leader's patrol walk, given up and sent again by the next
think, asked for its 4,800-unit path every other tick; a block while a request is in flight is not counted (the walker stands until the answer comes; counted per tick, 4 blocks took 0.3 s and dropped orders, **Observed** zone 21.29,
scratch sim). **Observed** (zone 22.10, scratch sim): a walker on the terrain at
Y392 beside the Old Storm House's (`6-rebirth-INGAME`) door stair snapped to the stair's corner (Recast corner vertices take the highest neighbouring cell, 408 over
ground at 395); that polygon's only exits were narrower than the radius, the next start's path was cut up the stair's side, and the walker stood still. With the three rules it enters in 3 s.
<a id="shoved-into-furniture"></a>A walker whose next step finds no surface at its height, itself on none (shoved into something that cuts a hole in the mesh; a floor below the
hole is not a surface at its height) or only within `EdgeTolerance` of one once a step there was refused and its path asked again (at the hole's edge; one pushed to the side
of a table first gets a path round it), may step only nearer its path's current point, and only when it can stand there (engine choice, `MovementSystem.EscapesToward`,
`IWalkability.IsOnSurface`); back on the mesh the normal rule holds. A layer out of the walker's reach that has its surface only from a floor's
edge beside the spot is none it stands on (`NavmeshWalkability.OnlyBeside`, engine choice; **Observed**, #4420's save: a character at the rim of a
stair opening, the stair 15 below it, was held there). One in a hole whose step was
refused comes right up to its path's first point, on the mesh beside the hole, before it heads for the next (`MovementSystem.BackOntoMesh`, engine
choice; **Observed**, #4464's save: a character 1.7 off the side of a stair passed that point where it stood and never moved).
**Observed** (#460, the issue's save, a
chest on the upper floor of a Storm House at Stack, -55386,1220,-12848, scratch probe): the walker stood within 2 of a floor polygon, the first 1.25 units of its path
crossed the chest's hole (the ground floor 66 below), every step was refused and it stood for good; with the rule it walks out and arrives. **Observed** (Hub market stall
-51119,2797, scratch sim, PR #230): its path was found, every step was refused, the GoTo dropped after 3 asks and it stood for good; with the rule it walks out and arrives.
Furniture indoors removes the floor inside its volume as outdoors (Solids, below), so a walker shoved into a piece stands in its hole and walks out by this rule; while a floor of its own height lies nearby (`IWalkability.FloorNear`), the stale-height fallback does not drop it to a floor below or lift it to terrain above. The original lets such a walker out (**Observed**, Kenshi 1.0.68, #460's save: the walker inside the chest walked out to its saved goal, -55397,-12831,
read from a save made about ten game minutes after the load).
A walker standing on the bare terrain where it is steeper than the mesh's 40° terrain limit follows the terrain toward its path's current point, when that point is
a surface at the point's own height, however far below or above the walker it lies (engine choice, `MovementSystem.DescendsToward`). **Observed** (Kenshi 1.0.68, #894's
save, a cliff face at -69242,1074.6,-41946 where the pointer shows no walkable ground nearby, the path's next point 31 below): ordered to the cliff's foot, the walker
walked down it and arrived within 6 s. The rule also holds where the walker's own spot counts as a surface (the terrain at its height, a mesh slope far
above) but no step off it does. **Observed** (#886's save, `meitou-tools probe walk --nav`): Gorefiend on a shore rock face at -34421,94,-59855, the mesh 30 above,
every step refused; with the rule he climbs off into the water and swims to his goal 1,900 away.
A walker with no polygon within `NavQuery.StartSnap` (60) starts on the nearest within `NavQuery.StrandedNearReach` (600, X/Z), else within
`NavQuery.StrandedStartReach` (5000, more than a zone), and follows the bare terrain straight to it at any slope (engine choices, `MovementSystem.LeavesStranding`).
A start beyond 600 needs no first step it can stand on, and is never taken for lying at the walker's own height (`NavmeshWalkability.StartsFar`): such a one
can lie behind the mountain, and the walker went through the rock to it. **Observed** (#1995, the issue's save, Kenshi 1.0.65 through `kh`): a Dust Bandits
raid's 11 members saved on a ridge at -34289,1505,329, 300 from the nearest ground in our mesh and with none in the original's tile within 400; the original's
leader walked straight down the north slope (-34250,1186,559 three game minutes after the load) and on to the target outpost. Meitou's had no start polygon,
no path and stood for good; now it takes the same line (-34240,1190,551) and travels on. **Observed** (#4858's save, Okran's Pride): a Dust Bandits raid from
the Dust King Tower on an outpost at -42588,-27185 comes into the world on a mountain at -40469,1248,-18620, just inside the loaded zones, where its straight
off-screen line crosses their edge; the nearest ground is 812 from the reported spot beside it (-40338,-18627), in our mesh and in the original's `tile23.27` alike.
With a reach of 600 all 14 stood there for good; now they cross the mountain on the terrain and assault the outpost.
A polygon within `EdgeTolerance` counts across a zone border too (`NavWorld.TryEdgePoint` looks in the next zone's mesh when its own has none; engine
choice). **Observed** (#774, the issue's save, Iron Valley zone 33.24 at 4614,-36197, `meitou-tools probe --nav`): a hole in the mesh east of the
zone line x 4608, about 36 square, which the original's `tile33.24` lacks too; a character in it got a path whose first point lay on the line, the
stand test there looked only in zone 33 and found nothing, and it stood for good, its attackers stalled at the hole's edge. Now it walks out and the fight goes on.
How it got in (**Observed**, scratch probe on that save: 1-unit `Slide` steps east from 4600): `Slide` counted every edge on the zone line as open, also where
the next zone was loaded with nothing across, and root motion (`AnimationSystem.Relocate`) makes a step with the ground at hand though its end has no mesh; the
walk and the combat approach test the end point and stopped at the edge (the ninjas' ring round the hole). Now such an unlinked edge is a wall (engine choice;
the original's check below): the same steps stop 2.5 short of the line, and cross it where zone 32 and 33 link (z -36230).
A wall never stops a body behind it (off the mesh across it), so one in a hole or beyond the line moves back onto the mesh freely (engine reading of the
original's "closes on" rule above; with two-sided walls the change trapped a body west of an unlinked line, z -36150).
The original (**Observed**, Kenshi 1.0.65 through `kh`, #774's save, 2026-11-15): loaded, Carp walked out of the hole on its move order; teleported (Re_Dev) to
its middle (4626,-36197) the ninjas circled its edge and left without reaching it; ordered west from there it walked out by the hole's north side (24 away)
and round to the goal, not over the line 18 away; from 1.5 inside the line it walked straight west over it. A move order into the hole is refused (the
cursor's no-entry sign, goal Aimless). In 3 fights with Carp teleported to 4606,-36197 a standing ninja stood up to 3 past the line inside the hole for
about 1 s, so the line held no fighter at its radius there: whether an unlinked zone-line edge is a wall is still **Unknown** (a 3-unit overshoot fits
neither a wall at the line nor a free step). Nobody stayed in the hole.
**No path at all** (not [shut off](#unreachable-goals): no start or goal polygon, or nothing to walk to nearer the goal than where the walker
stands): a player's move order is kept instead of being dropped when its goal is within 64 units (`StraightOrderReach`) and walkable at the
walker's height: the walker heads straight at the goal, the step test still refusing what cannot be walked (**engine choice**,
`MovementSystem.ApplyAnswers`); a goal further off or off the mesh still drops the order. A walker on a closed piece of the mesh is answered
shut off as a rule, so nothing walks it out: the pruning must leave no such piece ([zone borders](#zone-borders)).
A goal that cannot be reached is replaced by the reachable point nearest it in 3D (engine choice). **Observed** (Hub north wall, zone 20.32, scratch probe, issue #59):
the walkway keeps corner pockets of 8..64 square units whose only exits are 3..8 wide between wall ends; nearest on the X/Z plane, a click there
sent the walker to the ground beside the wall, 115..138 below; in 3D all such goals end on the walkway within 10. Cache key and unload rules: [simulation](../simulation.md#navmesh). Original Havok tiles are
reference evidence, not a runtime dependency or proof of DotRecast polygon parity.
**Terrain** as the original: every second heightmap sample (36 units), slope 40° per triangle. The cell diagonal runs (i, j) to (i+1, j+1), in our grid's column/row order. **Observed** (`meitou-tools navmesh --compare`, zones 42.22, 20.32, 18.39): against the original tiles, the other diagonal left 7003 / 7052 / 5638 area units that only the original walks, this one 1991 / 4720 / 5387 (a per-parity checkerboard was worse in all three). The wrong diagonal cut the 40° steep-slope test into ragged one-triangle strips, with 2..7-wide portals between wall ends along slope bands and tile seams. **Observed** (zone 42.22, 200 goals within 700 of 49217,-42879, radius-4 `NavQuery.FindPath`): 72 reachable before, 162 after (radius 0: 178); starts 49700,-42500 and 49400,-43100 (150 goals each): 76 and 75 before, 140 and 102 after. The original tile edges carry no blocked flags (all `flags` 4, `edgeData` 0), and A* on the original mesh with the same clearance rule loses nothing at radius 4 (same goals reached at 0 and 4). The query's clearance rule is unchanged. The original's width limit is the build's `minCharacterWidth` 9 (table above). **Observed** (zone 20.32, `meitou-tools navmesh`):
at 18 units each right triangle (legs 18) near 40° was walkable or not on its own, and 2-unit cells kept every one, so cliff fringes were saw teeth
and spikes; at 36 the outline matches `tile20.32.hkt`, terrain triangles drop 139k → 35k, polygons 15250 → 13602.
**Observed** (#2729, Border Zone hills, zone 19.32): a move from -59273,4035 to -59773,4035 (500 straight, a ridge's steep flank between) goes
about 1000 north, west and back south in both: the original
1.0.65 walked 2182 (harness, `kh track --motion`, the save attached to #2776 with the character moved there), Meitou 2273.

**Banks** as the original. **Verified** (disassembly of the exterior job, up to `FUN_1403c1a16`, 1.0.68): its terrain vertices keep the heightmap's
heights under the water too, all triangles of one material (−1, slope 40°); when the lowest vertex lies under the water, `FUN_1403c0250` adds one flat
quad at 100 over the job's box (material 3). So a bank steeper than 40° has no face above the water level, and the water no way out there, however little
of it is dry. Meitou cuts each triangle the water level crosses along it: the dry part by the slope of the real ground, the wet part water.
**Observed** (the original's tiles, 37 zones, 627,000 units of waterline, each piece of it on a 36-unit triangle; joined: faces connect a point 8 on
the dry side to one 8 on the wet side within 24 of the piece): the original joins 98 % of the banks under 40° and 9 % of the steeper ones, ours 98 %
and 10 %. With the corners raised to the water before the slope test, as before, ours joined 57 % of the steep ones, and the faces of a bank reached up to
36 out over deep water as ground, at no water cost: soldiers of a Hive village swam a river there that the original's walk round.
`CoarseRoute.TooSteep` tests a bank the same way.

**Furniture** comes from building layouts (`BuildingLayouts`), none when destroyed. **Verified**
(Hub, `meitou-tools navmesh`): parts with collision 189→309.
**Stairs under floors** (engine choice): the builder connects two neighbouring cells over a shared free space (over the higher floor, under the lower
ceiling) of the agent height less the climb (13), with the per-cell headroom 18, as the original connects faces by step height and asks the clearance per
face. Recast's default, the full agent height for the shared space, drops a line of cells where a ramp climbing out from under a floor slab, a roof edge or a
leaning wall rises per cell by more than the margin, although each cell has the headroom on its own. **Observed** (`meitou-tools navmesh --interior`):
Sho-Battai's Longhouse `43.11:5565-Newwworld-INGAME` ramp under its upper floor, Black Scratch's bar `50.33:324-` and Squin's Watchtower
`18.35:29-rebirth-INGAME` (placed rolled 12°, as the original's tile `18.35` has it too, its walls leaning over the spiral ramp) keep their upper storeys
with the rule and lose them with Recast's default (issues #139, #142, #147).
<a id="side-steps"></a>**Side steps** (engine choice, `NavSideSteps.Find`): Recast joins any two neighbouring cells within the climb, so a flat ledge
beside a stair ramp joined the ramp where the ramp rose to within 5 of it. Before the regions are built a link is cut when it is a step (the height jumps 3+
beyond what both surfaces' own slopes explain), the two surfaces rise along its edge at more than ~37° to each other (each slope over 3+ cells of its own
surface) and neither cell is within 4 of the terrain; a cut whose two cells still end in one region is linked again (a slit inside a region made Recast's
triangulation drop it). An unseeded surface reached only over such a step is then pruned. **Observed** (zone 42.22, Storm House `3251-rebirth-INGAME`,
`--probe`): the top of its foundation (1429) beside the door stair joined the 45° ramp at one cell pair (1429/1425) and was walkable; `tile42.22.hkt`
has no faces there (its stair faces end at x 49395). Over 10 zones (`--compare`, `--compare-interiors`) area against the original is unchanged within
0.1 % and kept polygons grow 0..0.4 %; with a 26° limit Ancient Lab `28.60`'s spiral stair top (28°) was cut from its floor. The same alignment test cuts links with no step, where two surfaces cross at one height (a ramp rising past a ledge's side). **Observed** (zone 23.22,
Stephouse `560-Newwworld-INGAME`, `--survey-interiors 23,22 --border`): its outer steps (`Steps02`, 781..836) rose along the south wall past the wall top
(792..797) and joined it, so the walls' tops were walkable; ours-only area there 7724 → 728, 15 zones' `--compare` unchanged within 0.1 %.
<a id="steps-inside-a-region"></a>**Steps inside a region** (engine choice, `NavWatershed.BesideOwn`, `NavRegionMerge`): a watershed region does not grow onto a span
that lies beside one of its own spans across an unconnected edge (a step), and two regions beside each other at a step are not merged; a span no
region may take stays without one, as Recast leaves spans no expansion reaches. Recast's flood went round a stair's foot, so the ramp and the ground
along its side made one region whose contour had a slit at the step, and one polygon spanned the ramp and the ground 15 below it. **Observed** (#1387
save, zone 43.11, Y-House `16-Newwworld-INGAME`'s `Steps`, `--probe 53497.6,-94770.3` and `probe --nav`): the original's tile has polygons 2207 (ramp, y
1022.6) and 766 (ground, y 1009) there, ours had one; a guard on the ramp got a path pulled off its side (a 13-unit drop, refused), then the next start's
path doubled back to its feet and it circled that point for good. Now its path goes down the ramp to the foot. `--compare` over 8 zones (43.11, 42.22,
20.32, 18.39, 23.22, 28.60, 18.35, 39.16): area against the original unchanged within 0.03 %, kept polygons up 0.3..2.2 %.
**Cell height 0.5** (engine choice): a span's top is its surface rounded up to a cell, so at height 1 a 5.9 step could come out as the 5-cell climb.
**Observed** (zone 23.22, Y-House `554-Newwworld-INGAME`): its walkable wall top, 5.9 above the upper floor, joined it; ours-only area 22840 → 1540. A
climb of 4 cells instead cut Squin's rock top (18.35, RockOut_Rock at 1709) from the hillside it meets (orig-only 1115 → 7369); build time unchanged (zones 18.35, 42.22).
<a id="interior-overhang"></a>**Interior overhang**: **Observed** (scratch comparison of the base game's intact Storm Houses with an original interior
tile, 107, sampled at 0.25 along one line through the roof terrace's edge in building space): the original's terrace faces end on the `Exterior_ROOF`
collision's edge in 72, one step off in 24, further in 4, and 7 have no face on the line. Ours, from the [interior cells](#interior-cells), reach past it:
in the #1595 save (the player's Storm House `2-zone39.28-INGAME`, terrace at 839) 0.73..0.90 perpendicular to the edge, and `EdgeTolerance` stands 2.0
further, 2.9 in all; the original drops a character saved there to the ground. Meitou (engine choice, `NavmeshWalkability.OverAir`): off the mesh,
`EdgeTolerance` does not stand an interior's polygon edge over air (no walkable collision under the point near the edge's or the walker's height, a
collision edge beside it, the mesh ending within 2.5, no other polygon beyond within `StandRise` of either height, the terrain not within `StandDrop`
of either), so the #1595 terrace stands to its polygon's edge, 0.9 past the collision. The polygon's own overhang stays walkable: `NavSurfaces` lacks
floors walkers stand on (stair treads clipped by solids), and refusing it there refused real paths' steps in 10 of 13 zones and moved 125 standing
path samples at a load. **Observed** (headless A/B, 1,356 floor-to-floor paths through the interiors of zones 14.23, 18.35, 19.29, 20.32, 23.22,
26.13, 27.22, 30.49, 43.11, 46.16, 47.16, 48.45, 50.33, stepped at 0.5 with the walker's height carried): the same 31 refused samples as before;
no standing sample moves at a load (`SeatHeight`).
**Interiors are one tile** (engine choice): in the zone's 48-cell tiles a stair across a tile line inside a building comes out cut (Stack's Longhouse
`19.29:6-`; the two tiles' contours put their vertices at different heights along the ramp). <a id="interior-cells"></a>**Interior cells** (engine
choice, `NavMeshPipeline.InteriorSettings`): interiors are built at half the zone's cell size (1 unit), the settings counted in cells scaled to keep their size
in units (region areas, edge length, door inflation; the simplification error stays 1.3 cells, now 1.3 units). A triangle marks every cell it touches, so at 2 units furniture grew by up to 2 on each side (2.8 across a face at 45°); the original's generator works on the triangles and
does not shrink its mesh (`characterWidthUsage` BLOCK_EDGES, Generator table). **Observed** (#1340, the issue's save, Squin Watchtower `18.35:27-rebirth-INGAME`
with the General Shop layout, `meitou-tools probe path --nav` and the gathered geometry): on floor 2 a safe and a chest stand 10.4 apart, but the portal
between them came out 7.2 wide, under a radius-4 walker's 8; it and a wall-side strip cut floor 2 into pockets, so moves across the floor and from the
stair into its far pocket found no path (the order was dropped where the walker stood), and one near a hole ended on the stair 21 short. At 1 unit every walk of the report's log finds its path and
arrives. `--compare-interiors` coverage before → after: 18.35 96.5 → 98.1 %, 19.29 85.9 → 87.4 %, 20.32 98.5 → 99.0 %, 26.13 97.4 → 98.7 %, 43.11 96.0 →
98.2 %, 47.16 97.3 → 99.1 %, 48.45 91.6 % both, 50.33 95.4 → 98.1 %, every door join kept; interior build time per zone ~0.2 → ~0.4..0.55 s (18.35,
20.32, 43.11). **Winding**: Recast's clockwise polygons are flipped by the sign of all polygons' summed area (`NavTileStitcher.ClockwiseOverall`); the first polygon's float area alone came out wrong for Snailhouse Lagoon's interior (zone 35.42, `36-Newwworld-INGAME`), which stayed clockwise, so no point was inside it and walkers stood only within edge tolerance (**Observed**, headless probe of a save: stuck at its door before, out to the street after). **Interior coverage**: `meitou-tools navmesh --compare-interiors`
counts an original tile's interior face covered when a kept polygon within 12 of its centre's height lies over the centre or within 3 units of it
(`OriginalNavTiles.CoverInteriors`; the original's slivers along a mesh end sit a unit or two past ours). **Observed** over the centre only: 18.35 68→86 %,
19.29 62→68 %, 50.33 69→71 %, 47.16 77→81 %, 20.32 88→90 % with the two rules; within 3: see [interior cells](#interior-cells) (`InteriorCoverageTests` holds each a point under). The rest is not lost storeys (**Observed**, `--compare-interiors`):
furniture: without it (`--own-only` in every interior) 99.3..99.8 % but 19.29 (89.5 %) and 47.16 (83.4 %: own-only also drops the buildings placed inside a hull). Per building the tile either has holes under our layout furniture
(Squin: 0..1 of 23..63 pieces per interior stand on an original face) or floor under it (Black Scratch `50.33:324-`: 13 of 26), so those tiles were built with another or no interior layout (`--verbose` lists it; World's End's
L-House `26.13:748-`, 34 of 34, is one the original [vacates](factions-squads-towns.md#town-residents) and stands empty in ours too). 19.29: its Bughouse `8-` and Longhouses `4-`,
`3324-` reach their upper storey by stairs in 19.28/20.29, so alone (the border rule keeps ground-level regions only) it is pruned; with its neighbours
(`--around 1`), as loaded in play, 19.29 is 91.2 %.
**Cages on a roof** (**Observed**, #1383's save, rebirth's Storm House `43.11:73173-rebirth-INGAME`, tilted ~8°; `--survey-interiors 43,11 --png` and
`probe` at 06228a518): its upper level is the walkable roof, reached by the interior stairs: inside the mask's hull (floor 1) but not covered, so a
walker there is on top. The original's tile leaves a hole round each of its 11 roof cages as ours does (no face under a cage's origin, nearest roof
vertex 7..10 away on both), and its only original-only samples there are single ones along polygon edges. On ours every roof cage has a floor within
2 of its origin's height 4..10 away and a path from the door ends within 1 of its floor marker.
**Shells and open structures**: as the original (**Verified** rule, "Generator" below: class, `interior` list), a building is a shell with an interior (its
mask carves the exterior, its inside is an interior job) when its `interior` list is real, it is a plain building (class 12) and it has an interior mask
with collision (`ZoneGeometryGatherer.IsShellWithInterior`, `InteriorOf`). A building with a blank interior has all its WALKABLE shapes walkable and its
upper-floor contents (groups 17, 18, 20..22) gathered, unless it is a wall or wall gate; one without an `interior` list has all its WALKABLE shapes walkable
only. **Verified** against the original tiles (probe of every placed building with an `interior` list or a mask, base game: a tile interior group over the
building, and for 47.16 / 26.13 / 34.28 the exterior polygons inside its hull): every placement of a shell by this rule has an interior group (Ancient Lab
17/17, Ancient Citadel 6/7, Ash Dome 6/6, houses all but 1..3 per type), none of a blank-interior one (Ancient Factory, Metal Warehouse, Ash Dome Ruin,
Cannibal Shack, Swamp Platform Round; walls and gates only where a neighbour's group overlaps, under 4 %); the original's exterior has 0 polygons inside the Ancient Lab's hull at 47.16 and 499 inside the
Ancient Factory's at 34.28. `cavernous` (Building +0xc2, read only outside the generator), `interior terrain` and `is gateway` play no part. Heft's Ancient
Lab Ramp is an `is wall gate` (class 7) whose mask is the gate's trigger box; as a shell would carve its own ramp out of the exterior and cut the lab off (#140). The Ancient Lab sites (28.60, 42.22, 47.16, 41.35; reports #117, #129, #153) path from the street to every storey under this rule (**Observed**, `--path`).
**Observed**: Heft's Shield Bridge (47.16 `2134-Newwworld-INGAME`, WALKABLE, one `is stairs` part) is walkable only by this rule (#141). Its deck is where the
original's is (**Verified**, probe: of the original exterior's 211 polygons over the walkboard's footprint, 30 have their centre at local `y` 145.9, the
walkboard mesh's deck height, to 0.1; 142 lie on the terrain under the bridge, 1040..1180, the rest on the end ramps), and paths run along it at
`y` 1292..1305 as the original's deck polygons do.
**Observed** (zone 13.12, `--probe`): the Metal Warehouse `14-rebirth-INGAME` has a blank interior, so it is open; the ground of its aisle under the
roof is kept and the original's tile has it too (issue #157, filed before the shell rule).
**Observed** (issue #222, the Ash Dome Ruins, open: blank interior; `--probe`, and `--compare` per placement over the footprint, 320 round the origin): Ash
Dome Ruin `54.58:9-rebirth-INGAME` lies under the terrain, which rises above its floors (3755 over 3632..3705). Its level-0 wall, the only outer wall with
collision (`AshDome_Level_00_EXT_COL`, local y −77..181), lies 30+ under that hillside, and the upper exterior and ruin walls (`AshDomeWalls_EXT_01/02`,
`AshDome-RUIN-WallS-*`) have no collision, so the original's tile walks the terrain through the walls as ours does (2,022 samples both, 0 either only;
`--probe` radius 200: 1647 both, 11 original only, 6 ours only). 8 of the 12 ruins match within 30 samples; at 54.58 `15-`, 54.57 `2-`, 54.59 `9-` and `18-`
the tile has 290..1,000 fewer samples inside the ring on bare terrain with no geometry at the mesh end, as a tile built with the dome carved; the tiles hold
no interior group there. **Verified** (issue #1023, `--probe` at 317 points, every 30 units within 300 of `55.59:4-rebirth-INGAME`, origin 250 under
the terrain): the original's tile has polygons within 27 of the terrain and on floors 21..181 over it (3644..3865) only, as ours; none on the
ruin's walkable floors 31..303 under the terrain (3479..3734, 338 samples). Meitou (**Observed**, probe `walk`): a walk ordered to a buried floor ends on the terrain over it.
**Interior parts**: the `interior` list (laid out like `parts` after the same position-seeded reseed, as drawn) is collision too,
none when destroyed; it holds interior stairs and upper floors. **Verified** (tile20.32 interior `600815`, the Hub Storm House
`4933-Newwworld-INGAME`): the original mesh ramps +4→+68 over (+30..+65, −45..−5) from the origin to the roof storey at +69..+72,
inside the bounds of `Storm_House_01_Interior-stairs` (`is stairs`, only in `interior`). **Observed** (scratch NavSystem probe):
without the list that storey and the Watchtower `2-Newwworld-INGAME` floors +130/+190/+290 were unkept; with it paths from the door seed reach them.
**Destroyed interiors**: a part with a `destroyed mesh` but no `destroyed collision` keeps its intact `xml collision` (**Verified**,
`FUN_14055f6e0`; with no `phs or mesh` its `xml collision` is cleared instead, see below). The original rebuilds a ruin's interior at load or when it is destroyed
and stitches it to the tile's exterior (**Verified**, Generator, "Destroyed at run time"); Meitou builds it the same way. A ruin has no doors, so its seed
is a node, else the original's ray from above its origin onto its floor-0 part (`ZoneGeometryGatherer.OriginRaySeed`). **Observed** (original tiles
20.32, 18.35, 19.29, 20.29, built with these buildings destroyed; interior groups matched to ours by box): the original keeps a mesh on the ground floor
only (e.g. Storm House `32-Newwworld-INGAME` 6 faces at Y1571..1578, Bughouse `4937-` 32 faces at Y1608..1619). Engine choice: also keep every region
whose lowest point is within `SeedPruner.DestroyedFloorBand` (40) of the interior's lowest polygon (upper storeys are 60+ higher): our mesh can split a
floor the original keeps whole (Hub L-House `4645-`: the seed's region covers 20 of the tile's 24 faces, with the band 24).
**Destroyed boundary** (**Observed**, data): a ruin's walls (`Exterior_UPPER_Destroyed`) have no collision and its roof part, which holds the
walls' collision, is not laid out; its `destroyed boundary` is a ring of vertical faces (L-House `Storm_House_04_interior_destroyed_COL`: 40 faces,
local Y −47..86) round the floor, the doorway and the steps outside it; the original adds it as cutting triangles (Generator, interiors). Rasterised as
faces it only drew thin cuts, so the floor under the walls stayed meshed and walkers crossed the walls. Engine choice: the ring cut halfway up outlines
the floor; polygons with less than half of their area inside it are dropped from the interior (so neither the border closure nor a join keeps them). The
centre alone misjudged long thin polygons (#3634): the Snailhouse ruin `30.58:388-Dialogue-INGAME` stands across x = -9216, and a triangle 138 long and
1 wide along that border, 86 % inside, has its centre in a notch of the ring. Without it the two zones' halves shared no border edge and the floor piece
east of the border had no way out. The original builds that house as one mesh in tile 30.58 (**Observed**, 37 faces), so it has no seam there. Over the
base game's 335 ruins with a ring the two rules differ on 10 of 16,678 polygons.
**Open boundaries** (**Verified**, slice of the base game's 13 `destroyed boundary` meshes): three are open, each a chain with two ends 2..26 from any other
cut, at the doorway or a fallen wall: `bravo-base_Damaged_COOKIECUTTER` (Outposts s-II, s-IV), `hpg-CookieCutter` (s-I, s-III, s-V),
`OneStory_Watchtower_interior_destroyed_COL` (Broken Watchtower); the Storm House and Shack ones are closed rings. The even-odd outline test then dropped the
doorway and sill. Engine choice (`OpenOutlineCloser`): each open end is carried radially out from the hull's centre to a circle 4 hull radii out
(at least 400) and the gaps are bridged along it, so the open chains make one closed outline; closed rings are unchanged. **Observed**
(`--compare-interiors`, #1633): Outpost s-IV `35.30:2-rebirth-INGAME`, s-II in 14.5 and s-IV in 50.24 went from sealed to reached (35.30's
interior faces of the original's tiles 47/55 to 55/55).
**Ruin joins** (engine choice after the original's stitch, which joins open edges within 2 apart and 10 in height, Generator): every ruin's open edges
link to the exterior's along its hull within `NavInteriors.RuinHullJoinDistance` (5; both are cut on the hull, ours each up to a cell and the 1.3-cell
contour error off it). A doorless interior's hull join also links exterior ground the zone's own seeds did not keep (not another building's
door polygons), and that link does not keep it (`NavInteriors.CarryKeep`): the street's seeds or the closure from the next zone decide, so ground
only the interior touches stays pruned. A ruin has no door seed, and where the street round it is kept only by the closure (Venge, zone 37.34) a
join to kept polygons alone found none and the ruin stayed sealed. **Observed** (#1474's save, `probe path`): from the street the Waystation ruin
`37.34:3-rebirth-INGAME`'s floor is reached up its steps; before, no path. **Observed** (`--compare-interiors`, 24 ruins whose tiles were built
intact, before: none reached): reached now 6 (Old Storm
House `9.56:12-`, Outpost s-I `14.5:6-`, Ancient Lab `18.15:130-`, Longhouse `18.35:23-`, Old Storm House `29.28:52-`, Outpost s-III `50.24:66-`:
their floor meets the exterior on the hull, our edges 2.6..4.3 apart, height 0.1..1); the other 18 stay unjoined: within 10 in height their nearest
exterior edge is 9.0..135 away or none (Outposts s-II/s-IV and Watchtowers, before their open outlines were closed, above: the boundary ring stood 9..11
inside the hull and the exterior ends ~4 outside it, `14.5:2-` probe: neither mesh at 2 outside the hull, both at 4), so the original's stitch cannot join them either (**Observed**: our build of
the original's inputs; its run-time mesh is not in the tiles). Hub: all 19 ruins have a boundary; floor points inside each outline are reached from the
street (L-House `4645-Newwworld-INGAME` 39/39), as walkers enter it in the original (user report).
**Doors**: every part of a `doors`-list building is group 5. **Observed** (35 door records): only
`Defensive Gate level 4/5 Door` lack `is door`, yet open in game; without the rule Squin was sealed. **Verified** (decompile, s17-f13): the original reads no `is door` string anywhere; a building is a door by being made from a `doors` list (`FUN_140557280` factory `FUN_14057cc70`; DoorStuff constructor `FUN_14029fb40` sets the byte +0x1a0). Probe over the merged base and mod data: no BUILDING record has `is door`; 36 BUILDING_PART records have it, and two of them (`moor27-door2` of `Shop Door B`, `Storm_House_03_Door02` of `Storm House Door C II`) belong to buildings in no `doors` list, so Meitou keeps the flag test as well (the part flag, kept on purpose; no change).
**Entrance seeds**: the markers sit across the door's width axis (engine choice: `DoorSeedOffset` past its faces). **Verified** (`FUN_14029cc90`):
the original drops each marker from the door shape's centre height with a ray straight down, the outer one against the terrain and floor-0 building
parts (mask 0x204), the inner one against floor-0 parts only (0x200), and seeds no door whose outer marker lies below the water level (generator,
below). Meitou drops its exterior markers the same way, the nearest such surface at or below the centre (`TerrainOrFloor0Below`, shared with the
gate sides), and adds no seed below the water level; an interior seed stands on the lowest collision floor with agent-height headroom (engine choice).
**Observed** (#1582, `meitou-tools navmesh --zone 24,18 --verbose --probe`): the Armour King's Outpost s-II `24.18:15-rebirth-INGAME` at Drowned Ruins
sits on a floor-0 walkway at 119..121 over water, its door box spanning 102..156; seeded only from surfaces within 5 of the box's base, the seed fell
to the water (100), the walkway was pruned, the door joined nothing and no path led in. Dropped from the centre, the seed lands on the walkway (120,
as the outer marker the building codes use), the door joins and a path from the walkway reaches the shop's floor (doors closed, none). `--compare-interiors`
over 24.18 and the 17 zones this section names: only 24.18 changes, `15-` no longer sealed and `19-` (its marker under water) no longer reached, as in
the original, which connects the one and not the other. Seeds claim polygons within 18 of their height (`SeedHeightSlack`, engine choice for authored heights); these
seeds, which stand on a surface (`ZoneGeometry.SurfaceSeeds`), only within the original's seed distance (4) below them (engine choice: what lies
further under the surface the seed was dropped onto is another layer, while our top surfaces can read higher than the floor). **Observed** (#1582,
`--probe` -35539,-63588): with 18 below, the walkway's seed (120) also kept the water layer under its door end (its lowest deck surface 119.8 leaves 19.8
headroom over 100), a pocket enclosed by the walkway's base and joined to nothing that `tile24.18.hkt` has not; with 4 above as well, the Old Storm
House `45.33:606-rebirth-INGAME` was sealed: its seed on the stair foot (907) keeps the stair's top beside the door, 6 higher there and behind an
8.9 portal, only by claiming it (`--compare-interiors towns`). An earlier
fallback to the terrain under a door seeded the ground inside a walkable foundation (Defensive Gate IV `2934-Walls2.mod`, zone 24.27: foundation
Y 65..157 over ground at 138); that ground is now removed as inside a solid (below).
**Solids** (engine choice): Recast rasterises surfaces, so ground inside a closed solid survives as floor. Every box and convex hull, walkable
or obstacle, becomes a `NavSolid`; a walkable span whose floor, at its cell's middle, is inside every face plane (1 below the upward ones) is removed.
A capsule is not one: it is the original's open tube, which keeps the ground inside it (#2769 under "Map features").
In an interior the building's own obstacle shapes (unwalkable roofs) do not; its furniture's do (`InteriorGatherer.AddInteriorShape`). **Verified**
(#2240, Tengu's Vault, Ancient Citadel `38.22:11-rebirth-INGAME`, its `Prison` layout's 49 `Prisoner Cage`s on floor 2; the original's interior
group in `tile38.22` read with `OriginalNavTiles.LoadInteriors`, five points inside each cage's box and in the aisles): the original has no face
inside any cage and has faces in the aisles. Ours had floor inside every cage, an island walled in by the box's sides; seeds pruned most, but the four
cages beside the 37.22/38.22 border (x 27648, `/212`..`/215`) lie within 4 of it, where a claim by distance ([zone borders](#zone-borders)) kept
their islands and a guard standing in one had a path of one point to the cage wall and stood there for good (`probe`, a scratch mode). With the furniture carving no cage has
floor inside, and a path from a cage's centre leaves it.
Non-convex triangle meshes of open walkable buildings and their layout objects (buildings without a real interior, such as `Ancient Lab Ramp`,
`Ancient Lab Ramp Gate` and `Outpost Prison Ramp`, whose `Outpost01_Concrete_Base_B_RAMP_COL.xml` is **Observed** to be a bottom-open hollow
triangle mesh with 41 upward, 0 downward and 61 side triangles) become `NavMeshSolid`s under the same enclosure test used for map features and
walkable foliage below (with vertical wall triangles retained for the horizontal enclosure rays while `Crossings` skips them). **Observed**
(`meitou-tools navmesh --compare`, before → after): `29.23` (`Ancient Lab Ramp Gate`) ours-only `3,164 → 3,119`, floors under floors `2,214 → 2,128`,
`42.22` (`Ancient Lab Ramp`) original-only `604 → 603`, floors under floors `237 → 235`, and `22.19` (Rebirth's trestle bridge) unchanged at `457`
original-only (#1651).
A prism over an obstacle's footprint would cut the ground under a leaning shape whose volume is in the air: **Observed** Shark's `Giant_BigWood`, one
tilted box 2,000 units tall, as a prism cuts a 1,500-unit hexagon over a hemp farm that `tile21.42.hkt` covers (issue #155), as a solid leaves it; 21.42's
points the original covers and we do not fall 6.9 → 1.8 %, ours-only 3.0 → 3.6 % (18.35: 5.1 → 6.1 %, a hillside by its Wind Generator II that joins the
town as a solid; the original has no mesh there). The height surfaces (`NavSurfaces`) drop the same insides: **Observed** (that gate) its stair is a tilted box
whose top face runs on inside the foundation, from 151 down to ~124 under the slab, and a walker's height followed it under the floor. **Observed** (`meitou-tools navmesh`, zones 24.27, 20.32, 21.32, 18.35, 19.29, 21.42, 21.31, 10.31, 18.39, 20.29, 23.22):
unpruned polygons drop 1..24 %, kept area sampled against the original tiles changes under 0.3 %; the gate's under-floor layer is gone; interior area
drops only in ruins (Hub Stationhouse `4-`, Bughouse `4937-`: floor strips inside the thick walls and fallen slabs). The door and stair paths listed
in this section still resolve. **Observed** (zone 34.46, `--probe`): Mourn's Swamp Platforms (Large `1251-`, Round `115588-`, Small `8882-`) have a
solid body box from the deck down into the ground, and the original's tile has no ground under them, only the deck (issue #154: as the original).
**Underground** (engine choice): the terrain is solid below its surface, so an exterior walkable span more than the agent height (18) under the
heightmap at its cell's middle is removed. **Observed** (zone 24.27 by the Bad Teeth gate): a buried part's top face at 120 under ground at 159.
**Map features** (`features.dat`, MAP_FEATURES `collision`: rocks, cliff blocks, Rebirth's statue, gravel piles, trestle bridges) are gathered from the zone
and its eight neighbours, placed by their position, rotation and scale, walkable up to the terrain's 40°. A placement whose position, scale or
rotation is not a finite number is left out ([zones](../formats/zones.md), engine choice), so it cuts no tile (#3236).
**Verified** (`FUN_140399ac0`, the `MapFeature` collision creator, RTTI of its vtable): a
feature with a `collision` file gets one physics loader object (`FUN_1400f3ce0`, as building parts) at its position, rotation and scale, group
**14**, handle of the feature itself (type 69 MAP_FEATURES, `FUN_140594300`); the zone load (`FUN_140a0e570` → `FUN_14039c4a0`) creates it for
every feature of the zone, with no `hidden` test (only the render entity, `FUN_14039c7e0`, skips `hidden` outside the editor). So the gather
pass (`FUN_1403c8660`) takes features as owner-less group 14 (a non-BUILDING handle resolves no owner): material −1, the walkable-foliage path,
not the building one (groups 9, 10, 13, 19 and `path mode` play no part). **Observed** (`meitou-tools navmesh --probe`, zone 21.19): the
original's tile walks the top of `Huge_Stone_Emperor_Statue`'s foundation (y 755.8, terrain 735) and has no ground inside the gravel piles, also those placed
scaled (1.41/1.88); without features Meitou walked the terrain through both (issue #161). **Observed** (scratch probe, zones 14.22, 14.23, 15.22):
the fog camps' `Mafic_HugeRockSlabs` by the nest markers south of Mongrel have no walkable span inside them in either navmesh (issue #132's walk-through
was before features were gathered). Their collision is a triangle mesh, mostly open at the bottom
(gravel piles: 24 open edges; Hub cliff blocks closed). Engine choice: a feature's triangle mesh is a `NavMeshSolid`; a walkable span is removed when the
nearest of its triangles above the span's floor (more than 1 over it, at the cell's middle) faces up, so the span sees its back; an overhang's underside faces
down and keeps the ground under it. A span standing on a walkable upward triangle of the mesh itself (one crossing its cell's middle from 1 over its floor down to half a cell's diagonal up that triangle's slope plus one height cell under it, Recast rounding a span's top up to its surface's highest point over the cell) is on the mesh, not in it, and stays whatever lies above (engine choice: a closed mesh is open air over each of its upward faces; a stair ramp's lower landings and flights lie under its upper ones and are walled in by them). **Observed** (#2362, the issue's save, Kenshi 1.0.68 with its mods): the original's builders climb End Poem's wall tower `3级防御墙墙塔 II` (stairs `Wall3 Tower Stairs.xml`, flat landings and 52° flights) and stand on its landings and roof. A single-sided top (Rebirth's `Trestle_Bridge001`, a deck with no underside) also keeps the ground under it unless the mesh walls the span in: at least 4 of 8 horizontal rays, 1 over the span's floor, hit the mesh (engine choice).
For meshes of 64+ triangles, `NavMeshSolid.AtHeight` shares candidates across tiles in 16-unit height bands with 1 unit of overlap on each side.
**Observed** (base game, zone 50.57, `meitou-tools navmesh --fingerprint` with triangle checks counted): 1.01 billion ray-triangle checks
against the two wrecks, down from 14.05 billion with the same mesh bytes.
**Observed** (`--compare 22,19`, the bridge's zone): original-only 921 → 446 samples, ours-only 8,587 → 8,594; 21.19, 23.22, 34.46, 13.12, 21.32, 20.32, 18.35, 19.29, 14.22 unchanged. Before it the deck's ground was cut, so Rebirth's east and west halves joined only round the north (a path of 12,149 for 603 across at z -56,150, where the original's slaves cross; now 603). `hidden` features keep their collision (above), as in Meitou. **Observed** (`--compare`,
before → after): ours-only area 21.19 19.1 → 10.7 %, 23.22 10.6 → 6.6 %, 34.46 3.7 → 2.6 %, 13.12 3.6 → 1.9 %, 21.32 5.8 → 4.8 %, 20.32 3.8 → 3.4 %;
original-only 20.32 1.6 → 0.6 %, 18.35 1.1 → 0.3 %, 21.19 1.4 → 0.3 %; 19.29, 21.42, 21.31, 10.31, 20.29 unchanged. **Observed**
(`--feature-tops`: samples every 8 units where a feature's top face is walkable and 12+ over the terrain, with a polygon within 8): the original walks
feature tops reached from the ground (statue 3,281 of 4,026; Gravel-Pile02 2,144 of 2,551 and 1,912 of 2,132), but on Mourn's `Vast_Land Tube 01` (34.46)
its 1,278 of 42,908 all lie where the defensive walls' walkway (y ~1,049, kept in its tile) coincides with the tube; Meitou kept 5,958, the flat band at
z 66,200..66,500 reached where the tube's 24° top rises out of the wall walkway (`Defensive Wall IV 34.46:20-`); now Meitou keeps 1,349 there with no
rule of its own. A feature's surface joins a building's walkable top where the two meet, as in the original. **Observed** (`--probe`, zone 42.22,
2694-Newwworld.mod): the Watchtower `42.22:151-Newwworld-INGAME`'s porch ramp (`Storm_House_09_Exterior[Steps]`) runs into the top of
`Canyonland_Zone_Cliffblock_02`, the street, at x ~47376; the original's tile has polygons across it at 1569, 1565, 1563. A rule that cut the feature's
surface within 2 cells of where it runs inside a building's solid left a 4-unit gap there, so no path led from the street up the ramp; without it,
original-only area falls in 42.22 (738 → 592 samples), 34.46, 21.19, 22.19, 23.22 and 18.35, 34.46's floors under floors go 404 → 405, and the
other zones' original-only area is unchanged. Features are obstacles of the long routes too (below) and ragdolls land
on them ([simulation](../simulation.md)).
**Observed** (issue #214, Black Desert 33.30 at 6791,-5404; `--feature-tops` over the neighbours' features, `--probe`): the original walks the tops of the
pipeline `Tarsand_Pipeline01` (a 1,436-unit triangle mesh placed in 33.31; 380 of 1,085 top samples, ours 384) and of the fallen
`FloodedForest_Rotten-Stem02` (three convex boxes; 1,567 of 1,766 within 8, the rest under the original's faces 8..10 lower) as Meitou does
(`--probe 6791,-5404,200,8`, ground samples: 1,975 both, 1 original only, 255 ours only).
**Observed** (#2769, `Vast_Centipede_Wreckage`, two capsules, its four placements in `tile37.16.hkt`, `tile37.15.hkt` (two) and `tile38.16.hkt`; the
tiles' faces read as `OriginalNavTiles` does and compared with the gathered geometry, end fans left out, every 8 units): the input is the open tube
([collision](../formats/collision.md#shape-to-triangles-observed-fun_1403c1cf0)). Inside it the tiles keep the sand wherever the tube lies 25 or more
over it (96..100 % of the samples; 18..25: 71..93 %) and have none where a side lies less than 18 over it (0..1 %); under a walkable top less than
18 over the sand they have one layer, under one 18 or more over it two (89..100 %). The inside joins the outside sand under the open end that stands
over the sand. Meitou's navmesh takes the same tube with no solid (Solids, above), so its 18 of headroom decides the same. In 37.16 the tile's faces
over the walkable top have their vertices only on the prism's edges at the end rim and where the walkable strips' outer edges (45° round the axis) go into the sand, about 50..100 along the tail from the capsule's centre; faces span
between them, so over the hump's lower half they lie up to ~110 under the prism (median 33..71), and past the line joining those two points the top's
faces lie at the sand, where Meitou's prism top stands 80..21 over it and Meitou's walkers stand on it ("Heights", below). **Observed** (harness, the original 1.0.65, a character placed by the
wreckage and given move orders, its height read every frame): inside the tube it walked 12..21 over the sand, 0..6 under 20 over the tile's face
under it, and from there to the open sand it went out under the open end; up the hump 2..11 under 20 over the face until that lies above the capsule,
from there on the capsule's rounded top (204..208 over the sand where the prism stands 252..267).

**Foliage meshes** use the same inside test for walkable foliage (FOLIAGE_MESH `walkable`). Obstacle foliage cuts ground only when each edge
has exactly one reverse and each connected shell encloses nonzero volume (engine choice). A two-sided sheet has paired edges but no interior.
`CollisionCache.FixClosedWinding` turns each shell outward, so an upward-facing first crossing suffices without horizontal rays.
**Observed** (grouping triangles by shared edges): the map feature `First Nation Full_Wreck_COL.xml` has a 4,398-face shell and a separate
triangle with its reverse in the same mesh. Its total volume alone would hide the sheet.

**Observed** (`--compare`) in 18.39 (Swamp Village, 371 of 383 foliage shapes are meshes, open below)
the test under walkable domes (-60348,34444, water 100 under a face at 205) cuts ours-only from 6.6 to 5.0 % and floors under floors from
395 to 286, original-only unchanged. In 21.42 the difference is within 0.1 %. Applying it to open obstacle canopies in 18.35 (Squin)
removed ground the tile keeps (original-only 0.3 → 1.2 %, e.g. -60300,15908, terrain 421 under a face at 472).

**Observed** (#3525, vanilla 1.0.65, Stack copper at -55364,-15143). From (-55849,-14790) the [miner's aim](buildings-production.md#work-distance)
snapped to (-55426,1185,-15104) in a visible hollow of `CinderBall01.mesh` but inside its closed collision mesh (`CinderBall01_COL.xml`,
vertical crossings at 944 and 1620). Kenshi's `tile19.28.hkt` has no face there. The closest point on the four shipped tiles (19..20,28..29)
is (-55296,1243,-15107), connected to the start across 83 face edges including `streamingSets` links. Two `seeds.def` points on an isolated
11-face island in `tile20.28.hkt` kept 100 disconnected polygons inside the rock when Meitou cut only its shell.

**Observed** (19.28 and 20.28, exterior sampled every 8 units). Of the samples removed by cutting the solid, 5,998 are absent from the
shipped tiles and 253 lie on that island. The other five retain their walkable cells (two outside simplified contours, three behind
pruned openings). With all four zones loaded, all 606,349 shared samples reachable both ways at radius 4 remain so after goal snapping.
The miner reaches the deposit and produces copper (`A_mining_job_reaches_the_copper_inside_Stack`).

**No path** (`meitou-tools navmesh --path ... --verbose`): with no path the tool lists the chain of polygons a search without clearance takes to the goal, each step with whether a radius-4 agent passes it under the query's rule and the widest radius that does, so the narrow portal shows.
**Compare** (`meitou-tools navmesh --compare x,z ...`): samples each zone every 8 units against `tileX.Y.hkt`: points on both, only ours, only the
original's, ours-only points in a building footprint, and points where ours has more layers than the original with one 10+ under our top (floors under
floors). Interiors are not read from the tiles, so our interior floors count as ours-only; the original's big polygons float up to ~20 over hollows, so
heights are not compared. **Observed** (the 11 zones above): ours-only 1.7..10.9 % and original-only 0.9..7.5 % of the original's area; the underground
rule takes extra-layer points from 221 to 65 (24.27) and 507 to 194 (20.32); what is left is mostly walls and walkways the original prunes.
**Interior seeds**: without a door seed the building's first shopkeeper or general node of its interior layout is the seed (the original's rule, below);
Meitou also uses it when the door seeds find no polygon (engine choice). **Observed** (`meitou-tools navmesh`): doorless Hive Commune Huts (10.31
`50-Newwworld-INGAME`, clipped at the zone border) kept nothing before and 75 of 102 polygons with it; Stack's Old Storm House `14-` (19.29), whose
door seed misses its floor, 0 → 73 of 113 (its door still has no join).
**Observed** (35 base door records and their box collision extents): `door navmesh axis` 0 selects exporter X width, 1 exporter Y width;
using that width as the crossing direction leaves Shark's Swamp House `321-Newwworld-INGAME` room unseeded.
Its platform has overlapping upward faces near Y122/133; the lower face lacks headroom. A zone21.42 route from
(-47010,133,48970) to (-46960,133,49005) crosses its doorway with the corrected markers/floor selection (`meitou-tools navmesh`).
**Door joins** (engine choice): the exterior search includes polygons whose plan bounds overlap the doorway box. A landing edge
can span the opening with both endpoints outside the box. An interior's door polygons link to the exterior's door polygons of the same door; when none face them,
to any kept exterior polygon facing their open edges. **Observed** (zone18.35): the L-House `13-rebirth-INGAME` and `15-rebirth-INGAME`
door leaves sit 5..14 inside the interior hull, so the hull-carved exterior got no door polygons and the rooms were sealed.
When the door's exterior polygons are all pruned yet touch a kept polygon, the interior's door polygons link to those and the carry keeps them. **Observed**
(zone 38.29, `meitou-tools navmesh --verbose`, issue #436): the Waystation bar, L-House `3-rebirth-INGAME`, has a 14.4 doorway whose kept landing meets
the door polygons over edges of 8.9 and 5.7, under the narrow-portal 9, so the bar was an island; now a path from the street reaches its floor.
After such a join the doorway's open edges also join the kept exterior polygons they face (the next case), since the pruned door polygons can be a
sliver. **Observed** (issue #998, `meitou-tools probe path` with the save's buildings): a player's Storm House (`3384-TwoStorey.mod`) tilted ~8° on a
slope; its doorway's 14-long outer edge met the door's exterior triangle over 2.8 (widest walker radius 1.25) and the stair's top polygon beside it was
left unjoined, so the house was sealed both ways while the original walks in and out (Kenshi harness, the same save). Of the 29 zones this doc names only
21.42 `805-rebirth-INGAME` gains such joins (3); the Waystation's are unchanged.
The kept exterior door polygons end the search only when the links to them overlap the doorway by a portal (9) in all; else the steps after run too.
**Observed** (#1974, `meitou-tools probe path --nav` with the save's buildings): a player's Storm House on flat ground (Forgotten Buildings'
Weathered Storm House, and the base game's swapped into its place) had a tile seam across its doorway, which split the exterior strip before the door
into door polygons 8 and 6 wide; each met the street over less than a portal, so the pruning dropped both, and the kept door triangle beside them met
the doorway over 0.7. No walker got in or out; now the strip joins behind its narrow edges and paths lead in and out.
The doorway edge step joins the door polygons' open edges and those of the strip outside them: interior polygons that lie wholly within the door
polygons' bounds grown by `JoinDistance` and border only door polygons and each other (`InteriorJoin.Doorway`; so no floor past the door joins round
a closed door). A door painter that stops short of the hull leaves such a strip of plain ground between the door polygons and the exterior.
**Observed** (#1685, zone 13.23, `meitou-tools navmesh --path` and `probe path --nav` from each floor): the Shinobi Thieves' Watchtower in Mongrel
(`13.23:973-zone13.23-INGAME`, Storm_House_09) has a 13-long strip between its door polygon and the outer step, which met the door polygon itself
over only 2.2 and 5.1, so no walker got in or out; now paths from all four floors reach the street, and none with the doors closed. In 9 zones this
doc names (13.23, 14.23, 18.35, 18.39, 19.29, 20.32, 21.42, 38.29, 47.16) that is the only new link; `--compare-interiors towns` is unchanged.
When the kept exterior polygons the doorway edge joins overlap it by less than a portal (9) in all, the exterior polygons in the same box that the
pruning cut off beside kept ground (not kept, with a kept neighbour) join it too, and the carry keeps them, as the door's own cut-off polygons do
above (`InteriorJoin.JoinDoor`). **Observed** (#2884, `meitou-tools navmesh --zone 18,35 --path`, and the reporter's save in the game): the
Squin bar, L-House `18.35:13-rebirth-INGAME`, whose door leaf is set back, has a 16.6-long doorway edge; the triangulation before the convex merge
cut the ground outside it into a kept piece meeting it over 7.2 and two pieces behind edges of 8.2 and 4.5, so no walker of radius 4 got out of
the bar and paths from its floor to the street found none; now the path from the floor to the street is 238 long (straight 209), as before that
triangulation. Over the 282 zones of `--compare-interiors towns` it is the only door that gains such links.
When neither joins, the interior polygons connected to the door polygons within 32 units of them join the exterior polygons their open
edges face: a raised sill reached by steps that cross the hull, the lower part the exterior's and the upper part the interior's. A
Watchtower's door stair (18.35 `27-`/`29-`, 47.16 `2425-`) lies under its mask's underside, so it is the exterior's up to the doorway
(Carvers) and the door joins door polygons directly, as every door in 18.35 and 47.16 does (**Observed**, `navmesh --verbose`). **Observed**
(18.35 `29-`, `--probe` up the stair): the original's exterior stair reaches 375 at the doorway; ours hands over to the interior's door polygons
about two steps lower (373).
<a id="welded-joins"></a>**Welded joins** (engine choice, `InteriorSeamWeld`): each corner of an interior edge linked to an exterior polygon
moves onto that polygon's facing edge (its nearer end within `HullJoinDistance` in plan, else the nearest point of it), when within the climb in
height and every interior polygon at the corner stays convex; exterior corners never move (tiles and zones share them), and an interior corner on a
border line of the zone never leaves that line: moved off it, its edge is no border edge any more and the next zone's part of the floor does not link
to it. **Observed** (#4859, Universal Wasteland Expansion, Watchtower `26.29:635-Bandits Expansion-INGAME`, whose doorway lies on the border of 26.29 and
27.29): the corner at the doorway moved 0.9 off the border and no path led in or out. The two meshes are
cut at one surface but outlined apart: on that stair the exterior's last edge and the interior's first stood 1..2 apart in plan and 3.9 apart in
height at one end. The original cuts both with the same planes. **Observed** (`navmesh --base`, 18.35, 20.32, 47.16): 132 of 136 corners
offered moved, by 4.2 at most.
A step ends the search only when it links one of the door's polygons that the interior's own seed pruning kept (any of them when it kept none of that
door's, for example in an interior no seed reaches); links from the others are still made. An obstacle across a doorway can cut a piece of the door's
polygons off the rest: that piece is pruned, can face the ground while the kept door polygons face only the obstacle's cut, and its link alone left
the rooms sealed both ways. **Observed** (zone 47.16, `meitou-tools navmesh --verbose`, with Universal Wasteland Expansion, which gives the banners'
`banner_support_part` a collision box): at Heft's Outpost s-IV `243-Newwworld-INGAME` the banners hang flat on the wall beside the door, and one
support's collision box reaches into the outer half of the doorway; the doorway edge linked only a pruned 2-polygon piece, and no path led from the
street into the rooms or out; now the approach joins the floor between the two supports' boxes (an edge overlap of 12.5, walkers up to radius 6.25)
and both paths are found, while a doors-closed path still finds none. A door that reaches the approach only because its earlier links all start from
cut-off door polygons joins there only where the edges overlap by at least a portal (`SeedPruner.MinPortalWidth`, 9), so a sliver no walker fits
through does not make the rooms look reachable. **Observed** (zone 39.7, the same mod): the Storm House `518-Minor Factions Expansion-INGAME`, whose
stair top meets the street over 1.4, would otherwise be entered by paths and never left; it keeps only its pruned door polygon's link. Without mods, a
build logging each door's stopping step under both rules found none of the 815 doors (262 with door polygons on both sides of the pruning) in the 315
zones holding a building with an interior stopping at a different step.
When no step links and the zone's own seeds keep none of the door's exterior polygons, the door joins those pruned polygons (`JoinFromNextZone`): its
approach can be kept only from the next zone ([zone borders](#zone-borders)), whose closure spreads from its seeds over links to the rooms; the
build's carry does not cross the link (as a doorless join's), and it needs a portal's overlap where the approach step does. **Observed** (#2744, a
player's Small Shack in 25.34 whose doorway lies on the border with 25.35, its porch ramp reaching the ground only in 25.35): with this step paths
lead in, out and to the back room with the door open, and none with it locked; without it the door joins nothing and no path leads in or out. The step links no door in
the 18 zones this section names (`meitou-tools navmesh --verbose`, plain install).
When still nothing links, or the door's links together met the ground under a portal's width, the passage before the door joins the exterior along the
hull as a doorless part does (`InteriorJoin.JoinPassage`, within `HullJoinDistance` and over a portal's width): the original's stitch asks for no
door, only for edges that meet (Generator, "Stitch"). The passage (`DoorPassages`) is the floor on the door's outer side (the side of its outer marker,
"Gate codes") reached without crossing a door. Floor that also touches the inner side of any door is a room and never joins this way (engine choice:
a room's floor can lie within 2.5 of the ground behind a thin wall, and the join would lead round the shut door). **Observed** (#4004, Project
Kathun, zone 16.29): the Small House Style I has
its door 70 in from the hull's edge, behind an open passage, past the 32 of the approach; without the step the door joins nothing and no path leads in.
**Door painters** (engine choice): in an interior a door painter that does not reach `DoorHullDepth` (4) into the hull is swept toward the door's inner
marker, at most `DoorHullReach` (12), until it does (`ZoneGeometryGatherer.ReachIntoHull`; the original shifts its painters 5 along one local axis, Generator below). **Observed** (`meitou-tools navmesh`): Heft's bar, the Outpost s-III `47.16:241-Newwworld-INGAME`, has its
leaf 2..3 outside the hull; its interior had no door polygons and no join, an island (issue #130), and now paths from the street reach its ramp and
upper floor.
When the way of the markers never gets there, it is swept across the leaf instead (its footprint's thinnest side): a mod's door whose `door navmesh
axis` names the leaf's thickness has its markers beside the leaf, not before and behind it. The original's stitch asks for no
door faces (Generator, "Stitch"). **Observed** (#4099, `meitou-tools navmesh`, zone 26.9 with Genesis): the Headquarters 2 `11312-Genesis-INGAME`, its leaf 3 outside the
hull, had no door polygons and no way out; now paths lead out to the street.
Polygon winding (`NavGeometry.SignedArea`) is summed in double from the first vertex: in float at world coordinates the products round by
more than a painter's area, so a painter's winding came out at random and its own door polygons fell 16..19 "outside" it, without a door, hence no join
(Sho-Battai Longhouses `43.11:12-`, `5563-`, `5565-`; Storm House Lagoon `48.45:9-`). Left unjoined in 18.35, 19.29, 20.32, 23.22, 26.13, 43.11,
47.16, 48.13, 48.45, 50.33 (`door ... joins nothing` in `--verbose`): the pitched Small Shack `48.13:12-rebirth-INGAME`, as in the original;
interiors over a zone border join in the zone holding the door. That shack stands sunk into the slope: at its door the floor is at 992..995 and the
terrain outside at 1004..1010 (`--probe`: terrain 1007, the base's outer face 989 under it), so the door line itself steps 12..15, not a misplaced
painter (it spans 981..1028) or a centre-to-centre test. **Verified** (`tile48.13.hkt`, the interior groups' `streamingSets`, format doc): the original
has the same two edges there (interior 992..995, exterior 1004..1010, 2..6 apart) and no connection: its group `150371` has no streaming set, while every
other interior in 18.35, 19.29, 20.32, 26.13, 43.11, 47.16, 48.45, 50.33 has one (paired edges mostly within 2 in height). **Observed**: the
original leaves Small Shack `48.13:8-` (`110371`) unconnected too; Meitou joins it.
**Rasterization** (engine choice over a Recast fact): DotRecast's `rcAddSpan` (as Recast's) raises a new span to the top of an existing one it overlaps and
only then compares the two tops for the walkable flag, so a floor rasterized into a taller cutting span walks that span's top, and a chain of merges carries the flag
up further. **Observed** (Bughouse `18.35:11-`, heightfield column -62402,16498): the roof terrace (485) merged with the steep wall under the roof slope gave a
walkable span to 492, so the wall became a walkable stair (485, 488, 492, 496) onto the slope (58°, walkable at the 60° building limit) and its wall-top ring;
the original has neither. Walkable and cutting triangles are now rasterized into two fields and merged per column; a merged span is walkable only when a
walkable surface in it reaches within the climb (5 cells) of its top, and then stands at that walkable top, not on the cutting part over it (cutting material
removes the original's faces, it never makes walkable ones). **Observed** (`--survey-interiors`): lifted to the cutting top, the cells at the foot of a steep
collar became a stair onto the dome it carries (Y-House `39.16:16-`: roof 1069, collar tops 1074, dome 1079..1096; the original has no dome); a stricter
threshold (1..3 cells) instead drops floor cells along tilted walls, whose faces enter them (Outpost s-I `9.51:2-`: its upper storey was lost at 3). The merged span's area is that of the walkable surfaces whose own top is within the climb of its walkable top, as Recast's
merge flags; a surface lower in the same merged span gives none. **Observed** (#854, Swamp Store `21.42:323-Newwworld-INGAME`, `--path`, `--probe`, scratch polygon
dump): a deck's steep side reaching down to the water joined the water's span (area deep water) to the deck's edge cells, which took that area, split from
the deck as regions of their own and left a 2-unit wedge between the north and west decks: their only portal was 6 wide between wall ends, so radius-4
walkers stopped at the corner and never reached the door; the original's tile joins the two decks over a 16-unit edge. Now the corner is one surface and
(-47158,48455) → (-47300,48410) `--from-y 100 --to-y 125` walks in (423). `--compare` over the 16 zones of "Narrow portals": unchanged but 21.42 (kept
4791 → 4582, both +6, ours only −11, original only −6), 10.31 (original only −1) and 18.39 (Swamp Village: both +65, original only −65, decks the original
has; ours only +19 and extra layers +13, single samples along those decks' edges and the water under them); `--compare-interiors` 18.35, 19.29, 50.33,
47.16, 20.32, 43.11, 26.13, 48.45, 21.42 unchanged.
**Interior survey**: `meitou-tools navmesh --survey-interiors zones|towns|x,z ... [--name text] [--png dir] [--section x,z]` samples over each intact interior's
hull every 2 units the zone's kept polygons against the original's interior faces plus its exterior polygons (the original carves its exterior with the hull's
convex volume, so a ledge round the walls is its exterior's and our interior's) and sums, per building type, the area both have, only ours (and how much 20+
over the hull's base), only the original. Hulls over the zone border are left out (their other part is the neighbour's). `--name` lists each matching placement
with its hull centre and layout; `--png` writes both meshes from above, a difference image, both as OBJ and two vertical sections.
**Tiles hold one furniture layout** (**Observed**, survey, 5 town zones): within one placement the original's interior either has a hole under nearly every
collision shape of a layout's furniture or under almost none (39.16 `18-`: 8 % of shapes covered by a face; `16-`: 77 %; Ash Dome `54.59:4-`: upper-storey
furniture 91 %), because homes reroll their layouts per game ([factions-squads-towns.md](factions-squads-towns.md), new game vs level data) and the tile was
built with one of them. The survey therefore builds each interior with the layout whose shapes stand over holes most often (at least half, else none): in
39.16 it finds a full match for 19 of 21 placements (e.g. `10-` Residential 40/40, `18-` General Shop 65/65), and ours-only there falls under 3 % for 8 of 10 types.
**Join sweep**: `meitou-tools navmesh --compare-interiors x,z ... | towns` (`towns`: every zone holding a town placement) reports per original
interior group whether the original connects it (mesh connections in its streaming set) and whether ours, the interior whose hull holds most of its
faces, is reached from the street (over kept polygons, joins and links from the exterior's kept polygons once the zone's kept set is resolved alone or,
with `--around n`, with its neighbours; a polygon its own pruning kept must be reached; in its zone or a neighbour's); SEALED marks connected
in the original but not reached in ours. **Observed** (`towns`, 282 zones, 1073 groups, 1049 connected): 5 sealed: 4 ruins and the intact `24.18:8-` below (cut in plan instead of under the mask's underside, Carvers, L-House `14.56:12-` (Drifter's Last's shop; #1776's save, `probe path`: no path in or out before, both found after),
Watchtower `35.2:2-` and Snailhouse `47.32:2-` are sealed too), 3 reached in ours only; **Verified** (`InteriorJoinSweepTests`): none intact sealed in the interior coverage zones, 28.43, 37.35 and 54.59 (87 connected intact matched);
`--compare` 20.32, 18.35, 21.42 unchanged by the rules below. The ruins' original groups mostly hold the intact interior (14.5 Outposts: our ruins covered
13 % of their faces), so those tiles were built with the building standing; the original rebuilds them as ruins at load ("Ruin joins" above; coverage
rises in 14.5 13→40 %, 16.3 8→23 %, 18.45 0→89 %, 19.41 74→78 %, 53.26 62→74 %). The intact ones, by cause (**Observed**, `--interior`, `--probe`, the original's connection edges): unseeded doorless
interiors (Ancient Labs `28.43:2-`, `37.35:2-`, Ash Domes `54.59:2-`, `4-`: no door, no node, so nothing of theirs was kept and a join took only kept
polygons) are joined by the rule below (coverage 54.59 51→98 %, 28.43 0→48 %, 37.35 35→77 %); Hive Commune Huts `39.54:44..54-` stood in a village whose ground was pruned: 6 of its 9 `seeds.def`
points were dropped by the seed ray rule, which tested every building triangle, though their hits were roofs and domes 17..68 above them (the slope
outside the huts is 22..40° in the original's polygons and ours, not too steep); the rule now tests floor-0/1 parts (groups 9 and 10) only, as the
original (Generator, seeds), 4 are dropped, the zone keeps 6609 of 8122 polygons (778 before) and all six huts are reached; Storm House `27.22:1821-`'s steps (a 43.7° ramp to 524, continuous as in the original's faces 511..525) met its door landing on an edge
whose west end took the height of the raised cheek block beside the steps (525 against the ramp's 519), so the seam was not joined (rule below); Outpost s-II `24.18:15-`, whose door seed fell to the water under its walkway ("Entrance seeds"). Tile interiors that differ from our build: **Verified** (interior hash, Generator; ours computed from our
placement equals the tile group's `Hash`): Old Storm House `18.9:13-`, Small Shack `27-`, Stephouse `29-`, Outpost s-I `24.18:8-`, Outpost s-II
`43.49:2-` match, so the original uses the shipped interior and its connections unchanged at run time (no rebuild, the stitch does not apply).
`24.18:8-` is placed rotated ~174° about a near-horizontal axis, origin y −56 under the water at 100, its door painting at −84..−62 inside the hull,
while the original's group (`50499`) lies at 100..153 like our pruned floors and holds 14 water faces (face data 3) flat at 100 whose 6
connections meet the sea along the hull (z −62335 and −62162), so walkers swim in. **Verified** (`FUN_1403cbfa0`): an interior job adds the water quad
(`FUN_1403c0250`) over the building's box when the box reaches below the water level; Meitou's interiors gather no water. That alone does not seed
`8-`'s floors: its door's inner marker drops to its lowest floor (−118..−115), 200 under them; `43.49:2-`'s exterior polygon at 52305,82100
lies ~23 inside our hull. **Observed**: `22.11:2-`'s group lies ~65 higher against our hull than the other houses' (Info − hull minimum y +22, others −24..−67; x/z as theirs),
i.e. its connected edge at 783 above our hull's top 773, our door at 696: a different height, which the hash would not notice.
**Observed** (tile 50.24, Lost Town; hashes computed from the level placements): of its 19 buildings the tile has `29-`, `33-` and `47-` standing and
`17-` ruined, the reverse of their level states; Y-House `17-Newwworld-INGAME`, the town's only intact building (level `destroyed` false, residents
`_totally empty`, not `building ruined`), has only a ruin's ground-floor group (`180633`, 41 faces), so the original rebuilds its interior intact at
load (no group has its intact hash); against the tile its upper floors counted as ours only (86,396 units²), not a fault of our mesh. So
`--survey-interiors` skips a standing placement whose tile group is filed under its ruin hash (`OriginalNavTiles.InteriorHash`; it leaves out the
contents, which a ruin has none of).
**Observed** (zone 45.9, Y-House `3-Dialogue-INGAME`, tilted ~7°, `--survey-interiors`): its wall top joined the upper floor through a near-seam
whose ends were 5.5 apart (the slack was still the half of a 1-unit cell); with half of 0.5 the band is cut off and pruned, ours only 29,548 → 8,068.
The rest was its central roof cap (walkable top 1177.7, sides ~25°, a cutting riser of ~64° below them): Recast's low-obstacle filter walked
the riser's cells, whose cutting tops stood exactly the climb over the floor beside them, so they climbed floor 1157.4 → 1162.4 → the cap's slope
at 1166.4; the original has no faces on the riser and a hole over the cap, the ground floor beneath. **Low obstacles** (engine choice,
`FilterLowHangingWalkableObstacles`): a cutting top is walked only under the climb (9 cells, 4.5), not at it: 45.9's ours only 8,068 → 1,860;
over 15 zones (`--compare`) ours only −371, original only +139 (0.5 %); towns' interiors ours only −19.3k, original only +1.75k. Without the
filter the towns' ours only falls 70.6k but original only rises 9.1k, so some low obstacle the original walks over (which) needs it.
**Unseeded interiors** (engine choice): an interior is joined whatever its own pruning kept, to exterior polygons the exterior's pruning kept
(a doorless interior's hull join also to ground it did not keep, "Ruin joins"; a door's last step to its own pruned exterior polygons, "Door joins"), and
every region joined to a kept polygon is kept (`NavInteriors.CarryKeep`, not over narrow exterior edges: "Narrow portals"); exterior polygons stay
limited to kept ones, else a door joined to a pruned landing satisfied the door and skipped the doorway's kept ground (Storm House Lagoon `40.41:10-`,
Metal Wallhouse `51.43:1281-Dialogue-INGAME`).
**Doorless interiors** (engine choice): an intact building with an interior mask and no `doors` (an open doorway) links its interior's open edges
to the exterior's that run along them within `NavInteriors.HullJoinDistance` (2.5; both are cut on the hull's line); ruins likewise ("Ruin joins").
A building with doors also hull-joins any walkable interior component unreachable from its door polygons over edges at least `SeedPruner.MinPortalWidth` (9) wide (engine choice: supports buildings that combine a doored room with a separate doorless room or open porch inside one trigger hull while leaving the rooms behind doors and narrow pockets untouched; of a component with a door only the passage before it can join, "Door joins"; `--compare-interiors` across 20.32, 14.5, 47.16, 50.24, 21.42, 38.29, 7.30 and 33.29 unchanged).
**Observed** (zone 7.30, Hive Village, `meitou-tools navmesh`, issue #71): the Hive Commune Huts had no door join, so no path from the street
reached their floors; with it all five in 7.30 (and `48-` with 7.31 loaded) are reached and left through the hut's doorway; no join in 20.32, 21.32,
18.35, 19.29, 24.27, 9 in 10.31 (Hive Commune Huts). Joined edges may lie up to 6 apart (`NavInteriors.JoinDistance`), so an A* portal across a link takes the overlap with that gap. **Observed** (zone 21.31,
`meitou-tools navmesh`): the Rebel Base Storm House `3384-TwoStorey`'s exterior door edge slants 2.0..2.3 off the interior's (z −1156.3); with a
2.0 gap the portal was 0.2 wide and radius-4 agents never got in; with 6, (-50620,-1080) → (-50617,-1232) `--to-y 1080` walks in, and back out.
**Inner seams** (engine choice): Recast welds polygon vertices only within 2 height cells, and a step's corner height can come out
differently on each side, so a stair foot and the ground beside it can share an X/Z edge without being neighbours. The stitcher
joins open edges of one tile that coincide reversed and are within the climb at both ends. **Observed** (zone 21.42, `meitou-tools navmesh`):
Swamp House `48-Newwworld-INGAME`'s stair foot met the ground at Y124 vs 127 and kept only a 4-unit tile-border link, so radius-4
agents had no way up; with the seam, ground (-47000,125,48100) reaches the room (-47229,178,47969) (the dome `805-rebirth-INGAME`,
`6-` and `4-` were already reachable). Its deck (Y~178) was never pruned: the red there in `--png` is roofs, beams under the deck and interior fragments.
An edge pair also joins when the stretch of it within the climb is at least `SeamClimbCells` (2 cells) long, the other end being higher (a corner takes
its highest neighbouring cell's height; engine choice; Storm House `27.22:1821-`, above). Such a pair also needs the two polygons' own surfaces (`OwnHeightAt`, interpolated from each one's own-region height samples) within the climb at every sampled cell along the edge, since both a raised corner artifact and a stair's side edge rising away from a touching ground foot meet at one end only (engine choice). **Observed** (zone 28.60, `--path`, Ancient Lab with TwoStorey): its upper floor (553) and its spiral stair share a 40-unit edge along the stairwell with the stair 8..17 below, joined because the stair's corner took the floor's height; paths dropped off the floor's edge (552→537). Now (-16649,131186) → (-16740,131120) `--from-y 553 --to-y 492` goes round to the stair's top (437 for 371). Storm House `27.22:1821-` and `--compare-interiors` 27.22, 28.60, 28.43, 21.42, 18.39 are unchanged; `--compare` over 10 zones changes one kept polygon (47.16). The original's cached interior has a floor face and a stair face 1 apart in X/Z and 18 in height there. **Observed** (#1892, rotated `Defensive Gate IV` `20.32:4617-Newwworld-INGAME` with `CATO V4.mod`, `meitou-tools probe` from The Hub terrace south to Rebel Base): the lower stair edge met the ground at `(-50692,1516,2610)` and rose 35 above it at `(-50716,1546,2632)` against ground `1511`, so checking only `SeamClimbCells` joined them and pulled walkers off the stair's side into `-50710,1535,2623`; checking the whole edge drops that cliff seam so walkers descend the stair cleanly (`-50691.9,1517.0,2614.0` onto terrain). Base `--compare-interiors` across 18.35, 20.32, 21.42, 27.22, 28.60, 43.11 and 47.16 keeps every interior reached (82/82); Hub wall-stair side seams in 20.32 jumping 20..21 to ground also separate (`6141 → 6134` kept). Where the samples round a point on the edge lie further apart in height than the climb, only the nearest one on the polygon's own side of the edge counts (`OwnHeightBeside`; engine choice): one Recast region can go round a stair's foot and hold the ground and the stair, so both polygons' own samples held both, and between them each came out halfway up the flank. **Observed** (#3514, zone 23.29, Defensive Gate III `16-Newwworld-INGAME`, `navmesh --base --path " -40920,-12390,-40800,-12360" --to-y 1160`): the stair's side edge (-40934,1130,-12446) → (-40916,1153,-12428) was linked to the ground's edge under it (1130 → 1129), both read as 1139..1142 at the far end, and the path went up the vertical flank from 1128 to 1154 within 7 units; the original's tile has no such join. Now that link is gone and the path goes round to the stair's foot. Contour simplification also leaves near-miss T seams (one edge against two whose middle vertex is off its line). Open edges of one tile left
unjoined are linked (`Links`, not `Neighbours`) when they run opposite, share one end in X/Z (so floors either side of a thin wall stay apart),
lie within 1.5 of each other's line at both ends of the overlap, and are within the climb and half a height cell there (stitched vertices stand half a cell under their span's top; 5.25 since cells are 0.5), by the edges' own heights or else by both polygons' surfaces (own-region samples, interpolated) at every cell along the overlap: Recast simplifies contours in X/Z only, so a long edge from flat ground up a stair runs straight in height and misses the stair beside it by a step (engine choice). **Observed** (zone 14.23, Longhouse `14.23:78-`, west door stair): the stair's lower polygon (an 88-unit edge along z -37652, 1506 to 1536) against the upper stair's edge from (-82306,1515) was 12 off by the edge, 4 at most by the surfaces; unjoined, radius-4 walkers could not reach the door (the town's residents searched 300-600 ms for its cabinet again and again), now (-82140,-37692) → (-82157,-37664) goes round to it (818). Near-miss joins in 14.23, 27.22, 21.42, 20.32, 42.22, 18.39 grew 10-20 % (28.60 none); hub path pins unchanged. A* portals for such links take the overlap
with the door joins' 6 gap when no facing edge is within 0.2. **Observed** (zone 18.39, `meitou-tools navmesh`): the Swamp Village stair foot's edge
(-62220,108,34088 → -62208,105,34086) against two edges meeting at (-62216,106,34086) joins both; the path (-62218,34080) → (-62216,34148)
`--to-y 140` climbs through that vertex (length 83) instead of detouring to the tile line x−62208 (97). **Observed** (after the terrain diagonal change, the same path from z 34080 exactly on a polygon edge): 153, the funnel from a start on its first portal's line swung out to that portal's end; `NavQuery.Pull` drops a first portal the start lies on, 82. **Observed** (576-unit tiles, watershed regions): 101, by the tile line again (x−62208 is still one). The portal also takes in the facing edges either side of the chosen one that go on along the edge within 1.5 and lead back (`WidenOverSplitEdges`), its wall ends from the outer ones: at a T split the edge on the line can be the short part. **Observed** (#1031, zone 30.49, `meitou-tools probe ... path --nav`, Catun L-House `30.49:2191-` door): the floor's 18-unit door edge faced the step's 2-unit edge (0.2 off) and 14-unit edge (0.4 off); the 2-wide portal let radius 1.75 by, so the building could be entered but not left (paths went to the upper floor's corner); now (-6563,849,81593) → (-7387,832,81842) goes out the door. The pins above are unchanged.
**Tile seams** (engine choice): tiles are rasterised with a 3-cell border from their neighbours (Recast `borderSize`), so contour
vertices on a tile's edge are kept and those edges come out as portals. Without it Recast treats the edge as a wall and simplifies across
it (error 1.3 cells): a strip one cell deep along the edge loses its edge vertex and the stitcher finds no edge on the line. **Observed**
(zone 19.29, scratch probe): the Longhouse `4-Newwworld-INGAME`'s outside ramp ends on the tile line z−13152 one row short of its
doorstep, which was cut off from the street and its door never joined; with the border the path from the street reaches the room.
Kept area grows by 0.04..1.1% (zones 20.32, 21.32, 20.29, 18.35) while polygons drop 20..45%.
Facing border edges of two tiles (`NavTileStitcher.Link`) and of two zones (`NavWorld.LinkZones`) are linked when their own heights at the
middle of their overlap are within the climb, or (surfaces) when the two polygons' surfaces are within it at every cell of the overlap
(`BorderSurfacesMeet`: the tiles' own height samples, on at least one side; `NavWorld.SurfacesMeet`: `ZoneNavMesh.HeightAt`). Contours are
simplified in X/Z only, so a border edge up to a tile long runs straight in height over a dune's dip or from a stair's top to the floor past
its foot, 10..30 off the ground in its middle; by the middle alone such a seam stayed shut for its whole length, and in the debug view its two
edges stood apart in height as a thin wedge. **Observed** (`--path`, length before → after for the straight length): Squin's west gate, 18.35
at x -63936, -63990,17000 → -63900,17000: 577 → 90 (#392, #585: -63923,17015 → -64200,17200, 547 → 334); 35.57 at x 17280, 17230,115450 →
17330,115450: 676 → 100 (#415); 41.58 at z 120384: 659 → 90 (#416); 51.55 at x 90432: 841 → 74 (#419); 51.56 at z 114048: 1019 → 85 (#420);
Flats Lagoon's deck stair on the border of 35.42 and 36.42, 18445,48200 → 18380,48160 at y 401: 414 → 76 (#408). There the stair's strip in
35.42 now also joins the stair in 36.42 along its side.
<a id="tile-seams"></a>**Tile seams** (engine choices): a tile's border edge keeps the raw outline points where its height leaves the straight
edge by more than the climb, farthest first (`NavContourJoints.KeepBorderHeights`), and every tile keeps the corners Recast drops on its edge
(RC_BORDER_VERTEX, `NavContourJoints.KeepBorderVertices`). The original builds a zone as one mesh, so it has no seams inside a zone (its
border simplification also bounds height, `maxBorderHeightError`, "Generator"). **Observed** (Squin's Watchtower `18.35:29-rebirth-INGAME`,
tile line x -61632, z 16128..16340, `navmesh --path`): the west edge ran straight from 341.6 to 345.1 over ground dipping to 324, and the east
tile dropped its corner at the dip, so the surfaces parted by over 5 at the stair foot, `BorderSurfacesMeet` refused the whole 124-unit edge
pair and a walker from the west went round (-61700,16300 → -61580,16300: path 203 → 112; to the Watchtower's ground floor 351 → 160).
Recast's ear-clipper (`BuildPolyMesh`) fans collinear vertices along a tile edge to a notch a few cells in, which leaves long near-vertical
slivers on curved ground. So each tile is triangulated (`nvp = 3`), its internal diagonals within one region and area are flipped to
constrained 2D Delaunay (exact integer in-circle test in cell x/z) and adjacent triangles of one region are merged back greedily into convex
polygons of up to 6 vertices (`NavDelaunayMesh.Build`). **Observed** (`meitou-tools navmesh`, zones 18.35, 20.32, 14.23, 21.42): long
near-vertical polygons (normal.y < 0.34, an edge of 30 or more) 34 → 14, 52 → 20, 47 → 8 and 40 → 11, polygons 2.6 to 3.2 % fewer;
`--base --compare-interiors` over 7 zones still reaches 82 of 82 interiors.
<a id="zone-borders"></a>**Zone borders** (engine choice): each zone is pruned by its own seeds and cached that way; when the loaded set changes, every loaded zone's kept set is
resolved again (`ZoneKeptClosure.Resolve`): its own, plus every region with an open edge on the zone's border line at ground level (edge middle within
`SeedPruner.BorderGroundSlack` 30 of the terrain, or the water height over it; roofs and walkways crossing the border stay pruned) toward a side whose
neighbour is not loaded, plus what the loaded neighbours' kept border edges are linked to (`ZoneKeptClosure.GrowAcross`, the linker's own test
`NavWorld.EdgesMeet`, [tile seams](#tile-seams)), with what that reaches, until nothing grows; interiors cut by a border need it. The original seeds
a new zone from already built neighbours' border midpoints (order dependent; minDistanceToSeedPoints 0.4 Havok) and ships every tile built. Meitou
takes only what a link joins: a claim by distance to a border point kept polygons a wall or a step parted from the edge, joined to nothing, and a
walker on one got no path. **Observed** (#3437, `--no-gpu`, one `Stone Processor II` on open ground at -13800,24980, 24 units past the zone line
x -13824): four polygons of its floor, 2 units past the line, were claimed by a point of 28.37's edge 3.4 away beyond its wall, and every move from
them was dropped. A claim by distance also kept a strip of the Ancient Lab Ramp behind the base's wall, which the original's tile lacks (#1971's
save, Heft, border 46.16/47.16); a slanted parapet of a player's L-House straddling 25.34/25.35, 86 polygons (#3279), and the balustrade top of a
Stationhouse straddling 25.33/26.33, 8 polygons (#1871). A polygon beside a seed is measured at its edge nearest the seed, at the edge's own
height (`NavWorld.OutlinePoint`): its height samples cover its box and hold what lies beside it (#3279's parapet read the roof's height).
Meitou loads zones alone (only the loaded zones are active: the camera's
3 x 3 block and the 340 box of the player's characters, [corpses](character-stats.md#corpses)), so it cannot wait for the neighbours. **Observed** (scratch probe, original tile
polygons vs Meitou's unpruned polygons sampled every 25 units, with neighbours claimed by distance): with own seeds alone Meitou kept 3.1 % of the shared area in 14.26
(1 seed), 15.5 % in 25.13, 42 % in 26.14, 94..100 % elsewhere; with the border rule 98.9..99.9 % in all of 14.26, 13.26, 18.35, 19.29,
20.32, 21.32, 25.13, 26.14, while area kept where the original has none rises to 3..5 % of the zone. Once the neighbour is loaded the border rule no longer
applies on that side, so ground enclosed by a building straddling the line is kept only if either zone's seeds reach it: **Observed** (World's End, issue
#144) the terrain inside the Ancient Citadel's hollow concrete base (zones 26.13/26.12, 124 polygons, nothing in the original's tile) was such an island
and NPCs spawned there could not leave. A path that fails from a pruned polygon keeps the region the walker stands on (`NavMeshService.KeepAt`, kept while
the zone is loaded, not cached) and asks again, only within `SeedDistance` 4 in plan and in height (`SeedPruner.ExtendAcross`) and only when the
newly-kept region reaches an open border edge facing an unloaded zone (`ZoneKeptClosure.ReachesUnloadedBorder`): a closed pruned island (a roof
parapet, wall top or rock) stays pruned so a walker on it snaps back onto the connected mesh instead of being trapped on the island. **Observed**
(#1891, a player's Bughouse in zone 17.38): its roof parapet top (y 666.1..666.6, 9..10 over the roof floor 656.6..659.1) is a pruned interior
ring; before the border check, a failed path from a walker on the parapet kept that ring and every subsequent move off it returned `ShutOff`,
whereas with the ring kept pruned the walker snaps 3.6 units to the roof floor and walks down off it.
**Observed** (a player save): a character in 14.26, 2,300 from its borders, stood on a pruned polygon and could not path; the original
`tile14.26.hkt` has a polygon under it (y 702). **Observed** (World's End, zones 25..27 × 12..14, `meitou-tools navmesh --around 1`): with neighbour seeds
zone 26.14 kept 7,943 polygons in raster order and 3,790 in reverse; with the closure every order gives the same kept sets and paths.
An interior whose mask crosses a zone border is built in each zone it reaches, its box ending on the border line; a part without a
seed keeps nothing (no largest-region fallback) and is kept through the closure from the part with the door. **Observed** (zones
19.29/20.29, scratch NavSystem probe): the Y-House `2-Newwworld-INGAME` (x−55338, border x−55296) and Old Storm House `14-` have their
doors in 20.29; built only in 19.29 they had no door join and their 20.29 half was invisible to point queries. Now a path from the
street reaches the door and the far end of the Y-House. Doorless interiors on a border (20.32/21.32 `20-`, `26-Newwworld`) lose their
fallback island. Such a part, like every tile ([tile seams](#tile-seams)), keeps the contour vertices Recast drops on the tile's edge (RC_BORDER_VERTEX; `NavContourJoints.KeepBorderVertices`):
where two regions met on the border line, the dropped vertex ran the neighbouring region's edge off the line to its next vertex, so the two parts
touched at one point, which the border links, and so the closure, do not take. **Observed** (#1720, Ancient Lab `28.43:2-rebirth-INGAME`
over 28.43/28.42, `meitou-tools navmesh --compare-interiors 28,43 --around 1`): its stair rises in 28.42 and its top met floor 1 in 28.43 at a
vertex only, so floors 1 and 2 were pruned: 248 of the original's 524 faces covered (47.3 %) before, 523 (99.8 %) after; on a save with the squad
on floor 2 of that lab, `probe path --nav` from floor 0 to the Ancient Safe on floor 2 and from floor 2 out to the ground both arrive;
on #1729's save (the squad on floor 1) the paths from floors 0 and 1 to floor 2 do too.
**Shared boundaries** (engine choice): Recast runs the boundary two regions of a tile share straight between the points where a contour's
neighbour changes, per contour. An obstacle touching that boundary with a corner only (a tree's cutter cell) is a change for the region it lies
in and none for the other, so one contour bends at the corner and the other passes it: the triangle between belongs to no polygon, a hole a few
units wide and up to a tile long with open edges on all sides. `NavContourJoints` (before the polygons are made) gives each contour, along its
edges toward other regions, the raw outline points that another contour has as vertices (same cell corner, heights within 2 cells).
**Observed** (zone 35.57, `--obj`, open edges off the tile seams): the hole 17458,116320 / 17458,116352 / 17482,116132 (32 by 220) and four
shorter ones are gone, 514 → 516 polygons; zones 18.35, 17.35, 35.42, 51.55, 51.56 lose 5, 14, 6, 4 and 1 open edges of 40+ units, none added.
The lines of #392, #408, #415, #416, #419 and #420 were not these but unlinked seams ("Tile seams", surfaces).
**Narrow portals** (engine choice): between exterior polygons the kept set does not spread over an edge shorter than `SeedPruner.MinPortalWidth` 9 (in
plan): not in the seed flood (`SeedPruner.Spread`: own seeds, `KeepAt`, the border rule, the neighbours' kept edges), not in the largest-region
fallback's regions and not in the interiors' carry (`NavInteriors.CarryKeep`). Links (tile seams, inner seams, door and hull joins) and interior edges
(`ZoneNavMesh.InteriorStart` on) are not tested, so interior doorways and stairs stay whole. What it stands in for is Havok's join by shared edges:
the original's faces join only over an edge both have, so two walkable terrain triangles touching at a corner stay apart; Recast's cells join them by
a neck a cell or two wide, and the ground behind it stayed kept though no walker fits through (the query refuses portals narrower than the radius at
each wall end). The 9 is ours: the original's `minCharacterWidth` 9 drives BLOCK_EDGES (Generator table), and the tiles' edges carry no blocked flags
("Terrain" above).
**Observed** (scratch measure before the rule, zones 33.30, 54.58, 20.32, 21.19, 18.39: walkable 36-unit terrain triangles away from any building,
feature or foliage, by how many of their three edge-neighbours are walkable): the original's tile covers none of the 120 with no walkable neighbour,
57 % of the 658 with one, 86 % of the 3,183 with two and 98 % of the 27,433 with three; Meitou covered 38 %, 74 %, 90 % and 99 %.
**Observed** (`--compare`, width 0 → 9, the same with and without `--base`, this install's mods changing none of these zones; zones 24.27, 20.32,
21.32, 18.35, 19.29, 21.42, 21.31, 10.31, 18.39, 20.29, 23.22, 33.30, 54.58, 21.19, 13.12, 42.22): ours-only area 4.32 → 3.49 % of the original's,
original-only 0.91 → 0.99 %; 33.30 3.3 → 1.3 % (`--regions`: its main region's uncovered area 346,000 → 35,000 sq units; scratch measure: the largest
pieces cut, 96,000 at 7139,-8543 and 32,000 at 7682,-7702, meet the rest only over edges under 9), 21.19 10.6 → 5.9 %, 21.32 4.8 → 2.8 %, 42.22 8.0 →
6.3 %. Width 4 gives 3.64 / 0.92 %, 12 gives 3.43 / 1.08 %: most of the cut comes at any width, and a wider one trades ours-only for original-only.
<a id="portal-runs"></a>**Portal runs** (engine choice, `NavPortalRun`): a contour takes the corners its neighbours kept on the boundary they share
(`NavContourJoints`), so one opening can be several edges in a line. An edge shorter than 9 is narrow only when the opening is: the edge and, past
each end, the portal edges on its line (within 0.05), as far as they go on on both of its sides; an end at a wall on either side adds nothing.
**Observed** (`navmesh --base --zone 20,32 --probe "-52122,4385;-52130,4378"` against the game's tile): on Defensive Wall IV a 47° ramp (its
collision 11 wide) climbs from the wall top to each turret embrasure, 21 above, and the original's tile has faces on both (the Hub's
`4438-Newwworld-INGAME`: 1844.1 on the ramp, 1847.5 in the embrasure): the way up to the turret is on its mesh. A turret adds nothing to the mesh
(`path mode` 0, [Generator](#generator-runtime-and-tool-time-navmesh-building)).
**Observed** (a new game under #2202's load order, zone 43.11, Sho-Battai; `navmesh --load-order --probe`, headless run): the foot of the ramp at
x 53632..53646, z -93502 on `162-Newwworld-INGAME` meets two wall-top polygons and is two edges, 8 and 6 long, so the ramp and its embrasure were
pruned, and the guard of the turret there (`75229-NPC Town Tweaks-INGAME`) stood on the wall top under it, its walk given up and asked again for
good; the next ramp's foot (x 53696..53710) is one edge and was kept. With the rule both are kept and the guard stands in its embrasure.
`--compare --base`, the 16 zones above and 43.11: original-only area 12,229 → 12,209, ours-only 111,812 → 111,843, kept polygons 81,078 → 81,385:
such ramps (the Hub's above, two more in 43.11) and slivers beside kept ground (18.39: 85 pieces of 157 polygons, 1,342 square units in all;
21.19: 21 pieces, 738, the largest two on Gravel-Pile features where the original's tile has no face). Lines within 0.5 or 1 instead took ground
the original lacks through bent rows of short edges (ours-only 21.19 8,098 → 8,437 at 0.5; at 1 also 18.39 2,878 → 3,201 and 54.58 12,442 →
12,525).
**Portal rows on building floors** (engine choice, `NavPortalRun.RowWidth`): an opening whose corners stand on or beside a
building's floor (collision groups 9 and 10, within the climb) passes from 8 wide, a radius-4 walker's width, and a bent row of portals counts as one
opening, as wide as its two ends lie apart. The rule above stands in for terrain triangles that touch at a corner; a building's triangles share their
edges, and a flight of stairs at an angle to the cells meets its landing over a bent row of short edges. These openings are found once, when the zone is built
(`ZoneNavMesh.FloorRows`, cached), and pass every spread: the zone's own pruning, the growth across borders and that round joined interiors.
**Observed** (four zones built anew, closed with their neighbours with and without the openings in the later spreads): 18.51, 21.32, 23.22 and 47.16
keep 76 polygons more, 10,674 square units the original's tiles have and 330 they lack. **Observed** (#3524, `navmesh` with Forgotten
Buildings' Defensive Wall III Tower `4999860-` placed as in the report, turned 215 degrees): the third flight's foot met its landing over 4.5, 5.7 and
2.8, so the seeds on the top floor kept the upper two flights and the lower two were pruned; now the walkway's path climbs all four, and at
0, 30, 100, 145, 200, 250 and 300 degrees too. The same row rule on any ground took what the original lacks on terrain and map features (ours-only
18.39 2,890 -> 3,220, 21.19 8,104 -> 8,505), and floors at any width took 278 more in 20.32. Over the 17 zones of "Narrow portals": kept 81,504 -> 81,859, original-only 11,545 -> 11,263, ours-only 112,499 -> 112,551.
**Observed** (the original-only ground the rule cuts; `--probe`, `--near`, scratch measure of the necks): the tile joins it over a whole
terrain-triangle edge where ours, cut by an obstacle, keeps a neck of 2..4 units; both polygons of every neck inspected share the same edge (no
edge-matching gap). 21.31 (original-only 0.81 → 1.36 %): a 76,000 sq unit hillside at -48900,-950 whose one shared terrain edge to the kept ground
runs under a convex solid (-49027..-48995, -1029..-996) with its underside 7 over the terrain, where the tile has ground; 33.30: pockets at 8340,-6508
and 8600,-7036 under foliage or feature triangles; 42.22: terrain beside Defensive Gate IV `2893-` (50300,-42404); 13.12: the Metal Warehouse `14-`
upper walkways (y 1271..1301), which ours narrows to 4-unit strips between sections. The original's 36-grid heights are the heightmap's (4,914 of
4,924 vertices on 36-unit nodes within 1.5 of the sample) and its 40° cut is ours (0 of 7,000 samples over 40° covered in either), so the
corner-touching triangles are a join question, not a slope one.
**Polygon heights** (engine choice): a polygon's plane can be ~25 off its surface (Recast polygons span ramps and terrain folds), so each tile samples
its walkable spans every 2 cells (`HeightGrid`, bilinear); a polygon keeps the grid only when a sample leaves its plane by more than 2, and one whose
samples all lie within 3 of the heightmap (or the water) keeps just a marker and reads the heightmap; else one whose samples all lie within 3 of the
terrain triangles the mesh is built from (`NavTerrainTriangles`: every second sample, the a-d diagonal, the flat water over them) keeps another
marker and reads those (swapped in after the build's seed pruning, which reads the samples). The spans come from those triangles, which the 18-unit
bilinear heightmap leaves by more than 3 on curved ground: **Observed** (233 zones' cache files of format 9, before this marker, every fifth file of a
local cache, read with the install's `fullmap.tif` by a scratch script; samples inside the polygon): of 244,154 exterior polygons with a grid, 174,233
lie within 3 of the triangles, holding 84 % of the 1,121 MB of grid floats (interiors' grids included); over all of them the median worst sample is
1.2 off the triangles and 5.3 off the heightmap. The grids kept are packed into one array of 16-bit codes per built mesh (a zone's exterior, each
interior; one per zone once loaded from the cache), each grid's codes spread from its lowest to its highest height (NaN its own code): a height comes
back within its grid's range / 131,068 (0.0035 for the largest range seen, 451) plus float rounding. **Observed** (headless probe, 20000 random points
against the nearest walkable collision or terrain): mesh heights more than 5 off went from 14.4 to 2.1 % (24.27), 11 to 0.7 % (20.32) and
9.3 to 0.5 % (18.35), at 1.5..3.3 MB of samples per zone. DotRecast leaves the region 0 on polygons merged across regions (most of the large
watershed ones); their regions are taken from the spans at their corners, and each sample takes the span of those nearest the plane, however far.
**Observed** (`HubNavigationTests`, Hub to Squin): sampled only within 25 of the plane, a large slope polygon west of the Hub had no heights and the
walker gave its order up at (-52057,1399,3131). Other spans are taken within 25 of the plane; a sample left without one takes the walkable span
within a climb a cell (10) of a sampled neighbour's height, spreading until none is added (`FillFromNeighbours`). **Observed** (zone 20.32,
scratch probe): a polygon over a hollow north of the Hub, corners on the ground, had no samples where the ground lay ~40 under its
plane in a region none of its corners touched; its plane was read there (1284 at -50695,807, original 1246), and a walker at -50695,805 was blocked
on every step north and dropped each order. With the fill it reads 1248 and the walker goes.
**Heights**: **Observed** polygons are up to ~15 off over stairs/ramps (Hub gate), so standing
heights snap to walkable collision (`NavSurfaces`, also its edge within `EdgeReach`: the mesh overhangs raised floors, e.g. the Hub bar landing) or zone terrain (water-surface polygons keep their height); the layer is picked by mesh or real height within
`StandRise` of the character wins. A layer more than `StandDrop` (12) below the character is not stepped onto (engine choice: the
ground 22..28 under the Storm House floor, Observed, showed through furniture holes and walkers fell to it). A snap more than `StandRise` off the
character takes the collision surface at the character's own height instead when that lies nearer the mesh than the snap, or at or over the mesh within `TerrainSnapRange` (30) of it (engine choice;
**Observed** at the rock by the Hub's gate, -51686, 2740: our polygon spans its top (1595) and slope, sags to ~1580 and lies nearer a face inside the
rock (~1567), stranding a walker on the top; the original's cached tile has a polygon flat at 1594.8 there). Not a floor under the mesh: **Observed** (Lost Armoury, a large storage box under the interior stair ramp), the ramp's polygon lies 29 over the floor, which has no polygon under the ramp, and a walk to the box stood its goal there and ended on the ramp (#2912). A snap that took only a surface's
edge beside the spot, more than `StandRise` off a character within `StandRise` of the terrain, takes the terrain when the mesh is within `TerrainSnapRange`
of it (engine choice; **Observed**, zone 33.28, scratch probe: by the foot of a walkable top at ~560 west of Black Desert City, ground 537, polygons
at ~550, walkers at 7245, -13968 stopped and dropped their order). A polygon under the terrain, more than `StandRise` off a character standing on the terrain with no
collision surface near it, takes the terrain however far it sags (engine choice; **Observed**, zone 19.34, `--probe -56752,9502`: a planar polygon spanning a
hillside lies 31 under the ground, its height samples empty there, and the original's polygon 28 under it; the Hub-to-Squin walker stalled). None of this takes the
terrain over an interior's polygon more than `StandRise` under it (`HiddenGround`): an interior's mesh holds no terrain, so that polygon is a floor and the terrain a hill
hidden in the room (**Observed**, #4187, Bark's bar `51.8:154-`: floor at 174, terrain from 165 in the middle to 250 in the west; whoever stood on it before the mesh was
there walked up and down through the air, and a squad from off screen would have been put on it). Whoever is up there is set on the
lowest floor (`WalkableSpots.HiddenHillFloor`, engine choice: nobody gets there in the original) as it is made from a save, as the zone's mesh arrives (`RepathCommand`), also one
standing still, and as it asks for a path (`SeatOnFloor`), so the search starts in the room and not outside at the hill's height. One knocked out or dead stays with its ragdoll. With no layer in range, a
polygon within `EdgeTolerance` counts, its height put on the real surface as a layer's is (`SurfaceNear`), so a top beside the walker's floor more than `StandRise` over it
is not taken (engine choice; **Observed**, #1587's save, `meitou-tools probe --nav`: over the sand along the outer side of a stair down a United Cities town wall, a walker
at 1185 found only the stair polygon's edge, at 1195.7, and its plain snap took the parapet top at 1203.3; a patrolling policeman was lifted onto it and stood there for
good, 18 over the steps; now that spot gives the steps, 1183). A character already off every layer near its height still steps down, unless it walks out of a hole along its
path ([shoved into furniture](#shoved-into-furniture)).
A path walker whose step finds no layer in reach of its height, more than 4 off its path's height there (the leg to its next point), looks for one at the path's height (engine choice, `MovementSystem.CorridorHeight`; **Observed** before the seam check below, Ancient Lab `28.60:2-`: walkers stood at the edge of its stairwell both ways).
A path point takes the height of the corridor polygon under it; of stacked ones the corridor crosses, the one nearest the point's own height (`NavQuery.OnSurface`;
**Observed** with `meitou-tools navmesh --town Squin --path`: a route into a Bughouse and up onto its roof beds ended on the floor below, y 372 for 482).
**Long routes** (engine choice): goals in unloaded zones, or farther than `NavmeshWalkability.LongRouteReach` (8000, about two zones) even when both ends lie on loaded zones (on a server, which keeps hundreds of zones loaded, one `NavQuery` across many zones runs to `MaxIterations` and drops the order as unreachable), use `CoarseRoute` (192-unit terrain grid, slope and
water costs; a step whose centre line crosses a building's footprint hull costs `BuildingCost` 40×, so routes go round
walls and towns where open ground allows (a 5.5k-unit wall is walked round; 8× crossed it); the player's buildings are a second layer,
redrawn on the pool when one is added or removed; IGNORE `path mode`, gateways, destroyed buildings and WALKABLE ones that are features or
under the agent height, i.e. bridges, walkboards, pontoons, platforms, are left out; WALKABLE covers walls and houses too, **Verified**
against the placed records). In the player's layer a step that meets one of the player's gateways' footprints (`BuildingFootprints.Gateways`)
crosses none of the player's buildings (engine choice): a cell is wider than a gate, so a step through it can meet a wall piece beside or on
it, and such a gate cost as much as its wall. **Observed** (#2776's save of a multiplayer server, The Shrub, a player outpost walled in two
rings with six open Defensive Gate II, `path-check` and walks): from its centre (-54370, 7062) a move to Stack (-56046, -13188), past
`LongRouteReach`, left by the south-west gate straight out and round the west wall (length 28,923), where the north gate of the inner ring
and the north-east gate of the outer one give about 24,000 by the same query's lengths; goals within the reach went by the north gates. The
south-west gate is the only one with no wall piece within 60 of its placement; each north gate has a Defensive Wall Connector placed on it.
The level data's gates are not opened (its towns are walked round, its roads run through their gates). Map features cost the same: a feature is no convex block (Mourn's tube arches over the town), so it is sampled every 48 units
(`BuildingFootprints.FeatureObstacles`), a sample solid where the navmesh's inside rule holds (the nearest face over the terrain faces up) and the top is more
than the agent height over it; each row's run of samples is one rectangle. **Observed** (`meitou-tools navmesh --route`, base game and the three mods: 7,255
building footprints, 17,085 feature rectangles, sampled in 1.2 s): across Rebirth west to east (-49500,-56080 → -45500,-56080) the samples of the route
inside a feature fell 25 → 3 of ~360 (length 5,817 → 5,594), north to south past the statue (-47500,-58500 → -47500,-53500) 89 → 0 (5,318 → 6,054); at the
Hub, past its cliff blocks (-52800,3000 → -51700,4800) 18 → 0 (3,764 → 3,775), (-53200,4500 → -51200,3400) 3 → 0. The navmesh part ends inside loaded zones at most `LongHandover` (4000, as `Lookahead` and `SpliceReach`) along the route, the rest is provisional and
re-asked, once with half of a navmesh part of 1000 or more left (`MovementSystem.AskAheadFrom`) and at its end; its zones within `Lookahead` (4000) times the game speed (`GameSpeed`, the same real time of walking at 1x, 2x and 5x) load early. So do the zones a player's character enters along its whole path within that distance, farther by as much as its top speed is over 100 units/s, up to 20,000 (`NavBuildQueue.Soon`): the search only sees the part it was asked for. **Observed** (`probe --stream`, one character at 220 units/s, The Oasis to (3500, -14000), 38,130 straight, every zone's navmesh in the cache): without this, the point on the leg for a splice and the wider pass of a corner on open ground it ran back to a corner 6 times, stopped 7 times, stood 29 ticks and had 8,580 left after 5,500 ticks; with them it never ran back, stopped twice, stood 8 ticks and arrived after 6,388. The builder (`NavBuildQueue`) takes missing meshes under player characters first, even when they have no path, and with them the ones a walker past its navmesh part waits at the edge of (`WaitReach`), then the other missing ones of a town a player character stands in (its people and containers come when all its zones are ready, `PopulationSystem.WaitingTowns`), then rebuilds of live meshes under player characters so newly built buildings do not wait behind distant route lookaheads (#3919). Next come zones along paths within 20,000 units, nearest along the path first, then the rest by distance from player characters. Ties keep request order.
On a server a second worker takes only the missing meshes players stand in or wait for and those of the towns they stand in while the first is busy. Each zone stays claimed through publication,
including when unloaded and requested again mid-build. A character in a zone whose mesh is not live is frozen ([inactive characters](game-loop.md#inactive-characters)), which the original's loading hold hides and Meitou leaves out. A zone whose build throws stays without a mesh and is not asked for again while wanted, so its characters stay frozen; the log gets `nav       zone X.Z failed to build:` with the exception (**Observed**, #1493: 0.23.2's failing 14.35 froze a squad mid-stride at Admag's border, nothing logged). A player's zone that stays unloaded for a minute is logged with the step it is held at ([zone loading](game-loop.md#zone-loading-and-collision)). **Observed** (#824 save, `probe --stream --speed 5`, the streamed zones uncached, builds on the play share of the cores): its saved order (two borders) stood 8.1 s at 49.8 in request order, which waited behind 48.9, 48.10 and 43.11, where the dog Bonedoga stands, and not at all in reach order; a move to (110000, -104000), eight zones east, stood 2.0 s at 48.9 and 6.0 s at 49.9 in request order and not at all in reach order on 12 cores. On 8 (`DOTNET_PROCESSOR_COUNT`) reach order with the 1x lookahead stood 1.1 s and 3.9 s, each route zone asked for only as the one before went live (that run's request order, on another walk, did not stand); with the lookahead times the speed four zones were asked for ahead and it did not stand. Uncached zones took 3-13 s and a cached one goes live in milliseconds; the probe ran about 80 ticks a second (5x is 150), so in the game a walker reaches each border sooner. When meshes go live the host sends one `RepathCommand` with those zones at most every second (`RepathCoalesceSeconds`), and only GoTo walkers whose path still to walk crosses one of them (or whose answer is pending) ask again: re-asking every walker at each zone turned long walks about again and again (issue #50). A walker following a path does not ask for the whole way: it splices (engine choice, `MovementSystem.Splice.cs`), asking only for a path to its own path's point `SpliceReach` (4000) ahead (on the provisional part a point on the leg, not the terrain grid's corner before it, which can stand in a pocket of the navmesh), or past the last changed zone its navmesh part crosses, and replacing its path up to that point while it walks on along the old one; reaching the provisional part splices the same way. A splice that finds nothing asks for the whole way; a blocked walker asks for the whole way from where it stands. **Observed** (scratch sim, Hub west to the plateau at -28667,6399): with whole-way repaths the path was asked for again at every zone batch, about every second; with splices one path lasted from 10 s to 95 s (~10,000 units) and the walk took 248 s (247 before). A splice that only leads to the point nearest its target (`PathResult.IsDeadEnd`) asks for the whole way too. The navmesh part ends at a point the walker can reach: where the search shows the farthest one along the route out of reach, the terrain route is looked for again with the loaded cells off the ground it reached at `ShutCost` (40×), and the part goes to the farthest point of that route on this ground (`NavmeshWalkability.RoundShutGround`), also for a walker that stands at the reachable point nearest the shut one already. A walker at the edge of the loaded zones whose new route leaves them at once takes that route without a navmesh part: sent to the nearest reachable point instead, it went back to the cliff it had come from, and round again; a road route cut off at the walker's feet gives way to the terrain route. A goal the slope test cuts off is routed to over the barred steps at `SteepCost` (40×; the dearest of a step's factors counts, not their product, which had a search take 4.5 s). Ground closed inside the loaded zones that a door shut for paths alone keeps from the route gives no path, as for [unreachable goals](#unreachable-goals). **Observed** (headless game, an 80-character save, 16 to 19 long trips at once across the map, two rounds, side by side with the same build without this): walkers walked to the end of a navmesh part short of a cliff and back, 23 turn-backs in 670,000 units; with it 10 in 619,000, the path searches together no dearer. In a hill fort with its gate locked four walkers sent out turned back 17 times in 1,800 ticks; now their orders are dropped at once. A path asked for on the move starts where the walker stood then; it is entered at the end of the leg nearest the walker (within `JoinSlack` 10 of it, among the legs as long as the way the walker came, and steppable toward), not at its first point, which would turn the walker back in a loop (engine choice, `MovementSystem.Join`). A goal in a loaded zone with no navmesh path is a long route too when its zone is
in another block of side-by-side loaded zones than the walker's (two groups of walkers far apart); within one block, no path (below; the
terrain search, under one lock for every path thread, is not run there; a way round through an unloaded zone within one block is not found). **Observed**: Hub→(-36000,-6000) and Hub→Squin arrive; a player save,
scratch harness with the host's zone loading: Fog Islands (-80620,-24171) → the squad at (-31620,11420), 60.5k units, arrives
(17,506 ticks); before, it walked to the nearest reachable point and stopped on a cliff 10.6k short.
**Observed** (#755 save, `probe move --stream`, zone 20.32's cache removed): a walker reaching the Hub's ruined `Defensive Gate IV` (`4617-Newwworld-INGAME`), which straddles the 21.32/20.32
border with its floor 42 above the terrain, before 20.32 was built stood 1 unit past the border at the terrain height (under the gate floor) for the
11.6 s the build took, then went on at the floor height. With 20.32 cached it went live 1.6 to 6.5 s after it was asked for.
<a id="unreachable-goals"></a>**Unreachable goals.** A goal on the loaded ground of the walker's block that its ground cannot reach (shut in or out,
a door shut for paths at run time, `NavDoors`, on the only way) gets no path (`PathResult.ShutOff`), unless the nearest point reached is within the
goal's snap: nothing walks at it. Only proven unreachable ground counts: where both the walker's ground and the goal polygon's (within its zone) have
an unlinked edge on a border to a zone not loaded, the walker gets the path to the nearest point and the goal after it provisionally, those zones are
asked for and the walker asks again once they are live (`NavFrontier`, `NavmeshWalkability.StreamsZones`; engine choice: the original has every tile).
A walker that stands at the nearest point already gets the same answer from where it stands; without it, a player's order was dropped there (**Observed**, `Vanilla729Plain`,
(-28153,8890), 1,400 short of the goal). Such an answer is not remembered, so each asking (every 5 s for one stopped there) searches all of the walker's
ground, on a path thread: 3 to 6 ms at radius 4, 6 to 12 ms for a wider walker, whose two radii are both asked (**Observed** there, about half a minute until
the zones were live).
**Observed** (#1421 save, Meitou's mesh): a hilltop at (-15074, 69100) in 28.46 joins the ground below only through 28.47; with 28.47 not loaded a move
order to it was dropped at once, or on asking again when 28.46 went live mid-walk. The original's tiles join it to the ground round it in one
component (scratch probe over `tile26..30.43..48.hkt`, faces joined by shared edges). **Observed** (original 1.0.68, issue #560's save with Universal Wasteland Expansion, a move order to the ramp
past the Tower of Mist's locked Ancient Lab Ramp Gate): the original does not move the walker at all. A task's walk that ends so is "Task
impossible: X can't get to Y" (**Verified**, `FUN_14059c6d0`, [arrival](buildings-production.md)): the target is ignored for 20 s and the task
ends (Meitou: `ProductionSystem.Impossible` for the operators' and haulers' walks; a player's move order is dropped and its straight hop out of a
hollow, `MovementSystem.StraightOrderReach`, is not taken).
**Roads** (original, **Verified** in decompile of `0x140661270`, `0x14065fbf0`, `0x14065f940`, `0x140661f90`, `0x140664530`, `0x14065ffa0`,
`0x14045b850`, `0x14045b4c0`, `0x14045bbb0`, `0x14045e760`, `0x140148ac0`): `CharMovement::setDestination` (`FUN_140661270`, slot 18) tries the road
route (`FUN_14065f940`, the off-screen mover's [rule](factions-squads-towns.md#off-screen-world), which has no distance gate of its own; the 10000
gate lives in `AbstractMovementBase::setDestination` `0x14065fbf0`) for non-animals and player-owned animals on any trip over 1000 units (3D) when no
road follower is active, whether or not the destination zone is loaded, with w = max(0, 1 - `road preference`) (CharMovement +0x100, clamped in
`AbstractMovementBase::setRoadPreference` `0x140664530`, called from `CharMovement::init` `0x140661f90`). While the follower (`CharMovement +0xf8`) is active, each frame `CharMovement::update` (`0x14065ffa0`) tests arrival
(`FUN_14045b850`: X/Z distance to the current node below the current road's ROAD `width` at road `+0x30`, loaded in `FUN_14045e760`; advances via
`FUN_14045b4c0`, setting state 3 when nodes run out), `near` (walk ended at `HavokCharacter +0x88 == 1`, set by `moveAlongPath` `0x140148ac0`, or
X/Z distance squared to the final goal below `300000.0`, sqrt = 547.7 units, `_UNK_1416fc984`), and `nopath` (`HavokCharacter +0x90 == 3`). On
state 3 or `near`, it resets the follower and calls `setDestination` again with the final goal (nudging the stored goal by 1000 so the same-goal
early-out does not swallow it), which re-runs the full road try (entry, exit, cost test) from where the walker stands. Otherwise, on `nopath`,
`FUN_14045bbb0` skips the node (`" Skip road node"`, no count or limit) and heads for the next node. The follower does not read collisions, blocks,
or detour length.
After 16 navmesh edge failures it falls back to the road route with w = 0.2 ("trying road network"). Nameless has 0.3, so player squads take roads
too.
The rule does not look at the ground past the exit, so a road whose exit lies near the walker can be walked to its end and back. **Observed**
(original 1.0.65 through the harness, #2814's save, its saved move order from -26465, 215 to -12596, 3591): the walker's agent goals were the
road's points -26237, 540 and -25794, 759, its end -25622, 1104, then a point toward the goal; it walked the road ~1200 north-east, came back
to within about 50 of its start (-26434, 256), then turned south-east round the ridge. Meitou's route there has the same road points.
Roads meet at a junction only where their ends touch ([junctions](factions-squads-towns.md#off-screen-world), engine choice). **Observed** (a player
save, the squad on the road through Rot bound north-east across the map): the route took junction 5 by Rot as the one far south, so it went to
the junction, then south for the far road; each new navmesh part (`RoadHandover`) asked from the way back joined the road to junction 5 again,
and the squad walked to and fro through Rot for game hours. Now it walks the road north-east (`RoadJunctionTests`).
**Observed** (base level ROAD instances): `791-Newwworld-INGAME` and `814-Newwworld-INGAME` share the stretch from junction 3818
(3642, 36027) to (5138, 35936) in opposite orders. A route joining one at (4200, 36010) and leaving on the other toward (15500, 36000)
went back to 3818 first. `RoadNetwork.RemoveRetracing` folds adjoining legs that double back over the same ground before applying road widths.

Ours: loaded trips over `RoadNetwork.LoadedMinTrip` (1000, 3D distance, matching `0x140661270`) try zero-allocating `RoadNetwork.RouteWithWidths`
for non-animals and player-owned animals (`NavAgent.RoadPreference`, `CharacterCold.EffectiveRoadPreference`, kept on recruit/dismiss, 0 for NPC
animals); client corridor proposals (`ClientCorridor`) defer to the server when roads apply (`Validate` passes the single road route through so
`PathService` searches the road network only once). Within loaded zones and `LongRouteReach` (8000), both `FindPath` and `ContinueRoad` check
`Remembered` first, then try the road route before running a full start-to-goal `Exact` search: when a loaded road trip extends beyond `RoadHandover`
(or stops provisional before the final goal), `NavQuery.TryCanReach` checks reachability from the road exit to the goal (`VerifyExitOrGoal`, falling
back to checking from `from` if the exit sits off the mesh or in an unloaded zone so a reachable road is never abandoned) and caches the proof on
`(NavWorld.Stamp, Doors.Version)` (`RoadExitProof`) so continuations on an unchanged world skip re-checking. The stamp identifies the whole
snapshot without keeping its meshes alive when the walker or an unrelated zone unloads. Reachable roads stay committed across skips,
obstacle-blocked partial steps, combat stagger restarts (`CombatSystem.Restart` snapshots `CharacterCold.RoadIndex`), and older same-goal path
answers (`TakeOlderAnswer`), while unreachable goals fall back to `Exact` and `UnreachableOrSnap` (shared with final-leg road failures) so locked
doors and unreachable goals answer and remember `ShutOff` immediately (`RoadRouteTests`; engine choice: a mid-road gap beyond 1500 units whose exit
sits on the goal's side is detected once continuation reaches it rather than upfront, as the engine has no door-aware world connectivity index).
Engine choices: instead of retargeting one node every frame, `NavmeshWalkability.WalkRoadWaypoints` chains exact navmesh legs waypoint by waypoint up
to `RoadHandover` (1500) along the road (stopping the head once at least half of `RoadHandover` is planned instead of adding a partial step, and
appending a bounded provisional tail covering `Lookahead * GameSpeed` plus the final goal so continuations stay O(1) in trip length), trimming each
intermediate leg at its road's `RoadPath.Width` (X/Z) and keeping the immutable waypoints and current `RoadIndex` on `CharacterCold` for continuation
(`NavAdapter.ContinueRoad`). `MovementSystem.Repath` re-asks a road walker only when its current exact head (or active provisional walk) crosses the
newly live zone, avoiding bursts from zone loads 4000 ahead. It leaves the road for the final goal within `sqrt(300000)` (547.7 units X/Z,
`RoadLeaveDistanceSq`), skips an intermediate node (no limit) immediately when it sits off the navmesh or when `Toward` advances <= 1 unit (engine
choice), accepts player-building terrain-grid detour points (`Width == 0`) within `GoalSnap` (engine choice), and when a partial leg advances toward a
road node and ends short of its `width` circle, walks there, drops the road, and re-runs the full road try from that spot; blocked walkers use the
existing `BlockedRepathLimit` / `ProvisionalBlockedLimit` rules without road-specific block overrides. Access legs use the navmesh directly when local
and unobstructed within `LongRouteReach` and the terrain grid otherwise (engine choice); a road stretch crossing a player building
(`CoarseRoute.CrossesPlayerBuildings`: a town walled over the road) becomes a terrain-grid leg round by the gate (engine choice, `RoadRouteTests`).
**Observed** in `HullIndex`. Path workers share a grid of player footprints with 512-unit cells. They test the road segment against
the polygons whose bounds overlap it in the cells covered by its bounding box.
Not built: the road fallback after 16 navmesh edge failures (Meitou: no path, [unreachable goals](#unreachable-goals)).
**Observed** (Windows Release, three alternating runs each way): `RouteWithWidths` answers a loaded query over 1000 in 3-11 us without
allocating; 200 loaded trips over 1000 across Stack cost about what master's `Exact` does (mean +1 to +8%), the road-taken ones about 16% more
at the median; Stack to Heng (about 80000 units) went from about 5.9 ms to 0.7 ms; the `paths` segment of the play bench with 163 player
characters stays within the runs' spread on a desktop and on an integrated-GPU laptop.
**Observed** (`HubNavigationTests`, road points in number order): Hub→Stack walks 23748 for 16898 straight at 0.3, 92 % within 400 of a road; at 0 it
goes over the terrain.
Destroyed-part rules (**Verified**, `FUN_14055f6e0` l.144-176): a stairs part with no `destroyed mesh` is dropped. A non-stairs part with `building floor` != 0 and no `destroyed mesh` keeps its
normal mesh in mode 2: not drawn, but its collision is made (`destroyed collision`, else `xml collision`). A stairs or upper-floor part whose `destroyed mesh` replaces a blank own `phs or mesh` has
its `xml collision` cleared, so only `destroyed collision` applies; a ground-floor non-stairs part is never cleared. (The original clears the shared part record, so intact buildings using the part
lose the collision too once a destroyed one was made; Meitou clears it per placement only.) Meitou: `WorldObjectLayout.AddPart`, `AddCollisionOnlyPart` (`PlacedMesh.RenderHidden`, `BlankXmlCollision`,
`PlacedMesh.CollisionPath`); the renderer skips hidden parts, the navmesh gatherers use them.

### Generator (runtime and tool-time navmesh building)

- Thread "NavMeshGenerator" (FUN_1403ce430): sleeps 100 ms when idle, works only when the manager's queues are empty
  (**Verified**: the thread reads the manager's counters and only then calls the job dispatcher). Jobs are dispatched by
  FUN_1403ce170 on a type in `job+0x58 & 7` (**Observed**): 0 gather inputs (FUN_1403cbfa0, "Starting generation task") then
  stitch (FUN_1403cb840); 1 gather inputs, build the mesh (FUN_1403ca3d0, logs vertices/faces/edges and "Stitched N
  additional edges") then stitch; 2 interior (FUN_1403c7560, FUN_1403c9cb0) then stitch; 3 an interior with a given AABB:
  gather inputs and stitch with FUN_1403cbbf0; 4 stitch only (FUN_1403cb840 for exterior uids < 0xffff, FUN_1403cbbf0
  otherwise; FUN_1403cb280 stitches with completed tasks and existing or unloaded zones). Job adders: FUN_1403c6820 "Full",
  1403c6a20 "Partial", 1403c6fd0 "Interior", 1403c71c0 "Stitch", 1403c6b60; the log prints "Job added: ...". "Interior" makes type 3
  (**Verified**: it writes 3 to `job+0x58`). The interior jobs of a zone (FUN_1403ab840, **Verified**) go to every
  building in it with an interior object (+0x1f0) whose +0x2c flag is clear, that is neither a wall (virtual slot 0x2c8, non-null only for `WallBuilding`)
  nor a gateway or door (slot 0x3d8, non-null only for `GatewayBuilding` and `DoorStuff`); the class is not checked there.
- **Inputs** (the gather pass FUN_1403cbfa0, **Observed** unless marked; collision files, placement and groups in
  [../formats/collision.md](../formats/collision.md)). The job carries a zone (or, for interiors, a building), an AABB in
  Kenshi units and an origin; everything is put into one `hkGeometry` (triangles with a material int each) relative to
  the origin and multiplied by 0.1. The job type (`job+0x58 & 7`) chooses the branch: 3 builds an interior, 0 and 1 an
  exterior box.
  - **Terrain** (FUN_1403c16c0): the zone's height grid (FUN_140a08a20) as an N × N vertex grid over the zone, two
    triangles per cell, material −1. FUN_140a08a20 was not traced, but **Observed** (`tile20.32.hkt`): the cliff outlines step on every second
    heightmap sample, a 36-unit grid (N 128) from the zone origin, cut diagonally from (i, j) to (i+1, j+1) (see **Terrain** under "Own builder"); of the tile's 8642
    mesh-end vertices 2739 lie on a 36-unit line and 2740 on an 18-unit one (chance ~1600), so the odd samples are not used. Faces join over shared
    edges only: a walkable triangle whose three neighbours are steep is never in a tile (**Observed**, "Narrow portals" under "Own builder").
  - **Water** (FUN_1403c0250): one quad over the zone at the water level (from the node DAT_142135c48, 100 in the base game,
    [../formats/terrain.md](../formats/terrain.md)), material 3, only when the water level is above the lowest terrain
    vertex of the zone.
  - **Building and foliage shapes** (FUN_1403c8660): every collision shape in the AABB whose PhysX group is in the mask
    0x809de40 = groups 6, 9, 10, 11, 12, 14, 15, 16, 19, 27 (**Verified**: mask bits counted). So floor 0..3 parts,
    stairs on floors 0 and 1, floor-0 furniture, unwalkable roofs, both kinds of foliage collision; not doors (5),
    interior hulls (13), upper stairs and furniture (17, 18, 20..22), passable / IGNORE / unfinished parts (23..26 and
    above). Per shape, with the owner found through the shape's handle (only handles of type BUILDING resolve):
    - no owner: group 14 (walkable foliage) → material −1; group 6 (other foliage collision) with an empty handle →
      material 0; anything else is skipped.
    - owner a building with `path mode` IGNORE (0): skipped (and dropped from the list).
    - `path mode` WALKABLE (3): material 1, except 0 for an `is unwalkable roof` shape (group 27), and 0 for shapes outside
      groups 9 and 19 when the building has an interior object with a real interior (+0x1f0 set, its +0x2c clear). When the
      interior is blank (+0x2c set) and the building is neither a wall nor a gateway or door, its upper-floor contents are
      added too: shapes in groups 17, 18, 20, 21, 22 (mask 0x760000) through the interior collector below. Without an
      interior object every WALKABLE shape is material 1 and no upper-floor contents are added (**Verified**, FUN_1403c8660).
    - **Roofs** (**Observed**, records and `tileX.Y.hkt`, scratch scan of every placement with a tile: interior groups within 60 of its
      origin, exterior polygons within 60; issue #143): Small Shack has no stair part and its roof collision (`Storm_Shack_Exterior`,
      `Storm_Shack_INTERIOR_ROOF_COL`) is `is unwalkable roof`, so material 0. In all 139 intact placements (61 zones) the original's
      interior group spans at most 25 units (the floor) and no exterior polygon lies on the roof, so the roof is never walked; Meitou
      neither (48.13 `8-`: `--path` from the street ends on the floor, y 969, roof 1024). Old Storm House reaches its roof storey by
      `Storm_House_01_Interior-stairs` (`is stairs`, `interior` list); 53 of 82 intact placements (45 zones) have interior faces 30+
      over the floor, the other 29 (all but one from rebirth.mod, e.g. 48.13 `6-`, 9 faces) floor only. Meitou reaches it
      (48.13 `6-`: street to y 1066).
      Stationhouse (issue #156): its one stair, `Storm_House_08_Interior-stairs` (`is stairs`), leads to the upper storey, which is the
      open roof terrace (`Storm_House_08_UPSTAIRS+ROOF_COL`, no collision over it, `--probe`); round it only the parapet ring, 8..16
      higher. The original's groups in the 4 intact placements with a tile (12.35, 20.28, 23.22, 24.22) have faces at the floor and
      +75..95 (the terrace) only. Meitou keeps the terrace (23.22 `854782-`: street to y 860) and prunes the ring there; in 24.22
      `409471-` the ring joins the terrace by a slope too narrow for a radius-4 path. The balustrade along the hall (`Storm_House_08_base`,
      a walkable slope 8..15 over the floor) has no face in the original and is pruned in Meitou, over a zone border too ([zone borders](#own-builder), #1871).
    - **Interior object and class** (**Verified**, `FUN_140551b20`, run by the Building constructor `FUN_14055ca90`): a BUILDING
      whose `interior` reference list is not empty gets the interior object (+0x1f0, 0x168 bytes, filled by `FUN_140551660`),
      and its class (+0x198, read by virtual slot 0x358) becomes 12 BCTYPE_SHELL_WITH_INTERIOR when it is still 0. The base
      constructor writes 0; subclass constructors then write their own (DoorStuff 1, UseableStuff 2, StorageBuilding 3,
      GatewayBuilding 7, WallBuilding 9, LightBuilding 11, ...), so class 12 means a plain `Building`. The factory
      (`FUN_14057cc70`) makes a plain `Building` unless the building is made as a door, is `is wall gate` (GatewayBuilding),
      `links together` (WallBuilding), has `farm data`, or its `functionality` record's `function` is other than BF_ANY (0)
      or BF_FLUFF (18) (switch table at 0x14057f174; BF_SHELL_WITH_INTERIOR 19 makes a UseableStuff). +0x2c is set when the
      `interior` list's first BUILDING_PART has no `phs or mesh` and no `parts` (the "blank interior" / "interior blank"
      parts): a blank interior. `is gateway` is read there only for an unrelated call; `cavernous` (+0xc2) and
      `interior terrain` (+0xc1, set by `FUN_14029e0c0`) are not read by the generator (their readers: character
      indoors and ray code at 0x1405ca260 and 0x140800481).
    - PROJECTED (1) and OBSTACLE (2): material 0. None of the nine functions that read `path mode` compares it with 1
      (**Verified** by reading each comparison), so **PROJECTED behaves exactly like OBSTACLE**; the tooltip's "2d
      projection" has no counterpart in the code.
    - other owners (not buildings, not doors, not the building's own interior parts) are skipped by flags of the owner
      (+0x1a0 door flag, +0x1f0 sub-object), not decoded further.
    - shapes become triangles as in [collision.md](../formats/collision.md#shape-to-triangles-observed-fun_1403c1cf0)
      (box, capsule as a 16-sided prism, convex hull, triangle mesh; planes and spheres give nothing).
  - **Carvers** (FUN_1403c4390, "N building carvers"): shapes of group 13 (the `interior mask` trigger hull) whose building
    has `BuildingClassType` 12 = BCTYPE_SHELL_WITH_INTERIOR (the class at +0x198, virtual slot 0x358; enum order from the
    FCS) and a real interior (+0x1f0 → +0x2c clear; both above, building shapes); each becomes a carver (FUN_1403c1ae0 builds the volume, FUN_140dd9e80 wraps it as an `hkaiCarver`
    with flags 0, i.e. without CARVER_ERODE_EDGES, the only flag). A carver removes the navmesh inside it, so the exterior navmesh has a hole where a house's interior is; the interior is built separately.
    **Observed** (original tiles 23.22, 24.22, point-in-polygon on a 5-unit grid within 40 of the origin): no exterior polygon under Old Storm
    House `407-`, Stephouse `560-`, Storm House `403-`/`671-`, Bughouse `433-` (0 of 289 points each), although their terrain lies 14..26 below
    the hull's floor. The volume is the shape points' 3D convex hull, not a plan prism (**Observed**, decompile: `FUN_1403c1ae0`, the door
    painters and the interior job below all pass the points to `FUN_140d35440`, which fills the volume's planes (+0x10) and geometry (+0x20)
    through `FUN_140fb5260`, a hull build in Havok's convex-hull utility's call shape, then its box from that geometry; the tiles below agree). **Observed** (original tiles, `--survey-interiors`, 119 intact
    interiors in 11 town zones): no interior face lies under its hull's lowest point (lowest +0.3). The Watchtower's mask flares out: in 18.35
    `29-rebirth-INGAME` its underside over the door stair lies at 446..647 (lowest point 351, floor 375), and the original's exterior holds that stair inside the
    hull's plan from the ground up to ~370, where its interior begins (Watchtowers' lowest interior faces: +18.7..19.8). Meitou: a shell is a
    building `IsShellWithInterior` ("Own builder", shells). Under a convex mask shape the exterior and interior meshes divide at one surface,
    the shape's underside lowered by `CarverDrop` (60, engine choice; `NavHullCut`): the carver removes what lies over it up to the shape's top
    (`NavHullCarving.RemoveOver`), the interior what lies under it (`RemoveUnder`; per piece for a multi-shape mask), so no strip is left to
    neither; a shape that is not convex is cut straight down from its lowest point less `CarverDrop`. Cut from the hull's bottom only, the
    ground under raised floors stayed as a crawlspace joined to the street and Blister Hill's residents walked under its houses. **Observed**
    (#1755, End Poem's Watchtower at the Hub, `20.32:146641-End Poem-INGAME`, scratch install with the mod, `navmesh --path`): placed low, its
    stair runs ~30 under the terrain at the edge of the hull's plan; carved in plan, the terrain over it was gone and the interior held the
    buried stair, so the door joined nothing and a walker on it stood 14 under the ground. With the cut, terrain and stair are the exterior's
    up to the doorway, and paths reach the ground floor from the street and back (with the doors closed, none). **Observed** (18.35 `29-`,
    72 points 80..105 from the hull's centre): the terrain under the flare is the original's exterior exactly where Meitou keeps it, at all
    but one point. At Ancient Citadel `14.48:2-` the cut keeps a ring of ground under the overhanging rim, which the original's tile lacks;
    it also lacks most of the ground round that Citadel that Meitou keeps (`--probe -82613,76950,280,8`, samples within 12 of the terrain:
    both 292, ours only 2811).
  - **Door painters** (FUN_1403c4520): door shapes (group 5) of door buildings, searched in the AABB grown by 20 units on
    every side (the 20 is a search margin, not a painter size); the door shape's hull, its pose shifted by 5 units along
    one local axis, becomes a convex painter volume with material 4 (open door), so faces under a door get face data 4.
    Doors are therefore **painted, not obstacles**: group 5 is absent from the shape mask, and material 4 is the face data
    the door toggle and the cost modifier use (**Verified** as a consistent pair: mask bits, painter material and the
    toggle's 4/5 test).
  - **Foliage cutters** (FUN_1403bfa10): every foliage instance with a FOLIAGE_MESH `navmesh cutter` radius r (168 of 748
    meshes, **Verified** count; 37 of them also have a `collision` file, and fcs.def says the radius is then unused, which
    was not traced) becomes an axis-aligned box carver, centre ± r × the instance's scale horizontally and
    ± 100 units (10 Havok) vertically (FUN_1406cd7f0 collects them as (x, y, z, r × scale), the scale read from the TreeLoader3D
    entry, `FUN_140a48c00`). Square, not round. **Observed** (issue #1657, zone 18.39, `--probe -61573,32572,250,25`): Newwworld's
    `Foliage_GungeTree` (cutter 20) at scale 5.3 leaves the original's tile without ground over ±106 round the trunk; with the scale, `--compare` ours-only falls 3.5 → 1.0 % (18.39), 4.4 → 4.3 % (18.35), 2.3 → 2.2 % (21.42), original-only 0.5 → 0.4 % or unchanged.
    The box's half extents, (r × 0.1, 10, r × 0.1) Havok, are **Verified** (disassembly of `kenshi_x64.exe`: FUN_1403bfa10 builds each box
    from the collected point and radius with the constants 0.1 and 10.0). Meitou keeps its foot and width but ends it at the higher of the
    object's top (its mesh's bounds as placed) and the open ground under the square (terrain at its centre and corners, or the water over
    it), plus 18 (a walker's height) and r × √2 × tan 40° (the most walkable ground rises between those samples), never over the 100
    (`ZoneGeometryGatherer.CarverTop`, engine choice): the original's exterior tiles ship prebuilt with the base game's foliage and are rebuilt
    only at player towns (above), so a mod's foliage never cuts them, where Meitou builds from the installed foliage; a mod's low object under a
    raised walkway took the walkway out. The cutter meshes are in the cache's content hash. **Observed** (`meitou-tools navmesh`, old box against new): the same polygons in 16 zones of the base game (20.32, 18.39, 42.22,
    21.42, 27.22, 28.60, 47.16, 35.42, 43.11, 18.35, 37.35, 54.59, 28.43, 14.48, 49.9, 34.30); with `FASTR.mod`, whose rocks and robot bird
    wrecks lie in the Deadland Workshop's yard, zone 34.30 keeps the Metal Warehouse's walkway (5,714 kept polygons for 5,679; #2791).
  - **Seeds** (`regionSeedPoints`, Havok space). Exterior jobs:
    - doors (exterior jobs of both types): for each building in the zone with a door whose outer marker point (door
      building +0x3bc) is inside the box and not below the water level, that point. `door navmesh axis` (FUN_14029cc90) selects a local axis used to
      place two markers on either side of the door, dropped to the ground with a ray: the
      outer one is this exterior seed, the inner one (+0x3c8) the interior seed (10 BUILDING records use axis 1, the
      rest 0, **Verified** count).
    - job type 0 (whole zone): the zone's `seeds.def` points (bucketed per zone when loaded, FUN_1403c5050; 4,585 points
      in 563 zones, 31 with Y = −99, the rest at Y ≥ 100, **Verified**); each is first tested with a ray down from
      Y 9000 against floor-0/1 building parts (FUN_1403d4dd0, groups 9 and 10): a point with no height that hits a
      building is moved onto it; a point with a height that hits a building is dropped; others are kept as stored, so a Y = −99 point
      that hits nothing goes in at Y −9.9 Havok. A
      zone with no `seeds.def` points gets a 3 × 3 grid of ground seeds over its box instead (Meitou: at 1/6, 3/6 and 5/6 of the zone;
      **Observed**, 3,432 such zones' tiles: of the 15,098 grid points on open walkable terrain 14,802 have a polygon under them, and 56 of the tiles'
      329 enclosed regions (25 of their 28 million sq units) hold one). Then the midpoints of the
      open border edges of each already built neighbour zone (FUN_1403c9820, the four neighbours) so regions connect
      across zone borders; points of a global list (DAT_14212f470, not identified) inside the box; and linked wall
      sections (class 9 WALL with `link length` > 0): three seeds on top of WALKABLE walls the player owns (ray hits) and, for walls that
      leave the zone, three ground seeds clamped into the zone box. **Verified** (FUN_1403cbfa0's wall loop): the top seeds need
      FUN_140546dd0 (the owner faction, slot 0x58, has the player field +0x250) as well as `path mode` 3, so a town's walls get none;
      **Observed** (`meitou-tools navmesh --town Admag --probe`, #798): the original's 12.35 tile has no polygon on Admag's WALKABLE
      `Defensive Wall IV` tops, where seeding them kept a 200-polygon island with no way down that patrols walked onto and stood on. Meitou:
      `BuildingPlacement.PlayerOwned` (the host's sites whose owner is the player's faction).
      **Verified** (disassembly of the same loop, 0x1403cd7d9..0x1403cde86; constants read from the exe): with L = `link length` x `scale`
      (vslot 0x440, `FUN_1400f8270`) and the wall's turn q, the top seeds' rays start at position + q(-30, 200, 0) + q(0, 0, t) for t = 4,
      L - 4 and L / 2 and run along q(0, -1, 0) without limit against groups 9, 10, 15, 16 (mask 0x18600); a hit inside the zone box is the seed.
      So they land 30 to the wall's -X side (its walkway; ramps stand there too), not on its centre line. A wall is taken as leaving the zone when
      its position or position + q(0, 0, L) lies outside the box; its ground seeds are position + q(0, 0, L / 2) + q(x, 0, 0) for x = 10, -30, -90,
      clamped into the box, through the ground seed rule below. Meitou: `ZoneGeometryGatherer.AddLinkedWallSeeds`, a vertical ray standing in
      for the turned one. **Observed** (#1570's save with the reporter's mods, Caer Herwell, `probe path --nav` and a scratch probe of its
      collision): Defensive Wall II Short's collision has a 5-wide crest along its centre line 9 over its walkway (x -27116..-27111 at 1867
      beside the walkway at 1858);
      Meitou's own seed points (along the footprint's longest diagonal) hit the crest and kept it as a 3-polygon island, a walker rounding the
      wall's corner stepped up onto it (within `StandRise`) and one that asked for a path there got none; with these points it is pruned.
      Two wall lines that meet share one walkway surface: **Verified** (harness, Kenshi 1.0.65, #1566's save, Caer Herwell's Y junction at
      -28888,6743): a character sent from outside the inner ring onto the outer ring's east walkway went in through both gates, up the inner ring's
      ramp, along its wall top and over the junction onto the east walkway, as Meitou's path does. **Observed** (the walls' collision placed as saved):
      the walls stand on a slope, so the inner ring's parapet (`Wall Level 02`, 9.1 over its own walkway) is only ~2.5 over the east walkway's end and
      ~4.5 over the inner walkway beside it, both within the 5-unit step. Raiders on an outer wall top so reach an inner ring's ramp
      ([optional fixes](../optional-fixes.md#wall-tops-joined-across-a-parapet-1566)).
    - job type 1: two ground seeds on each edge of the job's box (corner table DAT_1416ccd30).
    - ground seeds (FUN_1403d8ac0): terrain height at (x, z), raised to the water level, then a ray down against
      groups 2, 6, 9, 14, 19 (mask 0x84244) from 100 over it; the seed is added only when the ray finds nothing or the terrain
      (group 2) first (**Verified**), so none lands inside furniture on floor 0, a floor-0 part, a tree or a map feature. Meitou:
      `ZoneGeometryGatherer.AddGroundSeed`, the grid's and the walls' ground seeds. A grid seed inside a player's Iron Refinery IV kept the
      closed ground in its shell, so workers were taken in there and had no way out (**Observed**, #4464's save).
    - interior jobs (**Verified**, FUN_1403cbfa0 from 0x1403cc57c): the door's inner marker point, else the first node of the building
      with type 0 or 1, else a PhysX ray from 1000 units above the building's origin along its own down axis (orientation ×
      NEGATIVE_UNIT_Y), unlimited length, against group 9 only (mask 0x200): the nearest hit, raised to the water level, is the seed;
      only a miss logs "Warning: building interior has no seed point".
  - **Interiors** (FUN_1403c79b0, job type 3): shapes in the building's AABB with mask 0x87fbe00 (groups 9..13, 15..22,
    27) or 0x82600 (groups 9, 10, 13, 19) when the building is destroyed. The building's own shapes: the points of
    its group-13 shapes (the `interior mask` hull) become one convex volume with `isInverted` set (hkaiConvexVolume
    +0x50, **Verified** against the reflection table), added as a carver, so everything **outside** the hull is
    removed, under it too (Carvers above: the same 3D hull builder). Meitou clips a multi-shape mask to the union of its shapes' plan polygons
    instead, matching the per-shape exterior carvers so non-convex buildings' interiors and exteriors meet at doorways, and drops what lies
    under each shape's cut (Carvers above); its other shapes give material 1, or 0 for group 27. Shapes of other buildings that belong to it give material
    1 for WALKABLE and 0 otherwise; IGNORE ones are skipped. Belonging is by parent, not position (**Verified**, decompile): its layout's
    building (+0x238's +0x90), else the building its `isInsideBuilding` hand names, else its indoors building (slot 59: only for `is interior
    furniture`, adds a turret's mount). Meitou `ZoneGeometryGatherer.StandsIn` (a player's site by its parent); a town wall whose end lies in
    a tower's hull stays out (#2033: Clownsteady's Watchtower `18.52:74-Newwworld-INGAME`, cut off above floor 0 by the position rule; now
    556/556 of the original's interior faces in 18.52, `--compare-interiors`). Vertices closer than 0.05 (squared, Havok) are merged. A
    destroyed building (virtual slot 0x330, below) adds the triangle meshes of its `destroyed boundary` XML to the geometry (fcs.def calls it the
    "Navmesh cutter for destroyed interior") with material 0, cutting (**Verified**: the triangle adder FUN_1403c0e80 writes its fifth argument
    as each triangle's material; the boundary call at 0x1403c84a8 passes 0). 23 of the 68 buildings with `interior` parts have collision on them; `interior terrain` is set on 3
    (**Verified** counts; Metal Warehouse, Ancient Factory, Ash Dome Ruin). The generator never reads `interior terrain` ("building interior includes
    terrain for generating navmesh", **Verified**: its only reader `FUN_14029e0c0` stores it at Building +0xc1, whose readers are character and ray code);
    the three are built as exterior because their first `interior` part is blank (above, building shapes; **Observed** tile 34.28: no interior group).
  - **Destroyed at run time** (**Verified**). Virtual slot 0x330 of `Building` (vtable 0x1416ea4a8) returns +0x1a1, the flag `Building::setDestroyed`
    (FUN_140557280) writes. Destroying removes the doors ("door in setDestroyed"; rebuilding makes them again from `doors`); with `destroyed navmesh`
    it also rebuilds the navmesh in the building's box, its max corner raised by 5 (FUN_1403a66c0); then a building with an interior object that is no gateway or door
    gets an Interior job (FUN_1403abf20 → 1403c6fd0) when its zone's navmesh is present (FUN_1403ac950). The interior hash (FUN_1403ab140) is the
    building's hash (FUN_1403a1a80: hash_combine `h ^= v + 0x9e3779b9 + (h << 6) + (h >> 2)` over world x and z, each truncated to an integer and
    xored with 0xdeadbeef, then the orientation's x, y, z, w truncated the same way, so 0 unless ±1; then 1 if a door or gateway is destroyed; no height,
    no record), then each item of the interior object's contents (FUN_140016185) by the same hash while the building's own `path mode` field is
    present, and +0x100 when destroyed (**Verified**: computed from our placements it equals the tile group's `Hash` for all 19 Hub ruins in 20.32 and
    14 unfurnished rebirth placements in 18.9, 24.18 and 43.49; furnished ones miss, our contents list or order differs); the
    zone hash (FUN_1403a1cb0) uses FUN_1403a1a80, so destroying a plain building leaves the exterior tile valid. At zone load FUN_1403ad940 looks up each
    building's interior hash among the tile's interior groups (`Hash`) and queues an Interior job ("No valid interior navmesh for ...") when none matches:
    a ruin whose tile was built intact gets its interior rebuilt as a ruin (the job above: groups 9, 10, 13, 19, the inverted hull, the boundary cutting,
    the seed rules) and stitched to the tile's exterior, still carved by its hull (the carver tests class and +0x2c; setDestroyed's interior calls
    FUN_14054f4d0 and FUN_140548580 do not write +0x2c).
  - **Stitch** (FUN_1403c5830, **Verified**; every stitch goes through it: FUN_1403cb280 "Stitching with completed task / existing zone / unloaded
    zone", interiors' FUN_1403cbbf0 for each zone their box overlaps): edges of two meshes are matched with their own `EdgeMatchingParameters`, not the
    generation settings': maxStepHeight **1.0** (10 units), maxSeparation **0.2** (2 units), maxOverhang 0.05, cosPlanarAlignmentAngle 0.9,
    minEdgeOverlap 0.02, up (0, 1, 0) (member offsets 0, 4, 8, 0x10, 0x18 from the reflection table); the stitch input's +0x38 is 3.0 (Havok default
    0.01; member not named). Doors play no part: an interior joins wherever its open edges meet the exterior's within these.
  - BUILDING `path mode` counts 92/84/304/123 for 0/1/2/3 (**Verified**, 603 records). Enum names (FCS `PathMode`, the
    editor's enum): 0 NAVMESH_IGNORE, 1 NAVMESH_PROJECTED, 2 NAVMESH_OBSTACLE (default), 3 NAVMESH_WALKABLE (**Verified**).
    Other fields: `destroyed navmesh` (6 buildings, walls; read by `Building::setDestroyed` `FUN_140557280`, which rebuilds the navmesh in the building's bounds when set,
    **Verified**, and by the dead "Wall termites" check FUN_1402ef1f0: [buildings-production](buildings-production.md#walls)), `allow animals` (10 true; the interior's byte `+0xe0`, read by `FUN_140547500`: [following](#squads-travelling-together)),
    `enforce ceiling` ([perception](perception.md#sight)), `inventory content name` (the title of its storage section in `BuildingContainerInventoryLayout::setupSections`, **Verified**),
    `build threshold` (19 buildings: below it a part is in a +14 group and drops out of the shape mask), `is gateway`
    (13), `max slope` (placement only, [buildings-production.md](buildings-production.md)).
- **Generation settings** (FUN_1403c4a10 on an `hkaiNavMeshGenerationSettings`, 0x220 bytes, built by Havok's constructor
  FUN_140dda8a0). Offsets **Verified** against the Havok reflection tables in the executable (hkClassMember arrays: name,
  type and offset per member, read with a probe; class `hkaiNavMeshGenerationSettings` and its `EdgeMatchingParameters`,
  `RegionPruningSettings`, `hkaiNavMeshSimplificationUtils::Settings` and `OverrideSettings`); values re-read from the
  constants (**Verified**). Havok units (Kenshi units × 0.1):

| Offset | Field | Kenshi | Havok default | Meaning / Recast counterpart |
  |---|---|---|---|---|
  | +0x10 | characterHeight | **1.8** (18 units) | 1.75 | clearance above a walkable face; `walkableHeight` |
  | +0x20 | up | (0, 1, 0) | (0, 0, 1) | Y up |
  | +0x34 | maxWalkableSlope | **40°** (0.6981 rad) | 60° | `walkableSlopeAngle` (per-material overrides below) |
  | +0x4c | edgeMatchingParams.maxStepHeight | **0.5** (5 units) | | step between faces that still connects; ~`walkableClimb` |
  | +0x50 | edgeMatchingParams.maxSeparation | **0.2** | | max gap between matched edges |
  | +0x68 | edgeMatchingParams.edgeTraversibilityHorizontalEpsilon | **0.02** | | |
  | +0x90 | regionPruningSettings.minRegionArea | **1e8** | | every region is "too small", so only seeded regions survive |
  | +0x94 | regionPruningSettings.minDistanceToSeedPoints | **0.4** (4 units) | | a region is kept if a seed is within 0.4 of it |
  | +0x98 | regionPruningSettings.borderPreservationTolerance | 0 | | |
  | +0xa0 | regionPruningSettings.regionSeedPoints | cleared, then filled per job | | the seeds above |
  | +0xd0 | boundsAabb | the job's box | | |
  | +0x118 | defaultConstructionProperties | 3 (default kept) | 3 | MATERIAL_WALKABLE_AND_CUTTING for unmapped materials (−1, 3, 4) |
  | +0x120 | materialMap | 0 → CUTTING (2); 1 → WALKABLE_AND_CUTTING (3); 2 → WALKABLE_AND_CUTTING (3) | empty | material 0 shapes cut holes and are never walkable; material 1 shapes are walkable |
  | +0x140 | weldInputVertices | true | true | (weldThreshold default 0.01) |
  | +0x148 | minCharacterWidth | **0.9** (9 units) | 0 | narrowest passage kept |
  | +0x14c | characterWidthUsage | 1 BLOCK_EDGES | 1 | narrow passages are marked blocked; the mesh is not shrunk (2 = SHRINK_NAV_MESH not used) |
  | +0x14d | enableSimplification | true | true | |
  | +0x150 | simplification.maxBorderSimplifyArea | 1.0 | | |
  | +0x16c | simplification.maxBorderHeightError | 1.5 (15 units); 0.1 in job type 1 | 1.5 | the constructor `FUN_140de2fa0` sets 1.5 (**Verified**, decompile) |
  | +0x170 | simplification.maxBorderDistanceError | 1.0 | | ~`maxSimplificationError` |
  | +0x178 | simplification.useHeightPartitioning | false | | |
  | +0x17c | simplification.maxPartitionHeightError | 4.0 | | |
  | +0x190 | simplification.boundaryEdgeFilterThreshold | 0.1 | | |
  | +0x208 | overrideSettings | 4 entries, below | | per-material or per-volume overrides |

`overrideSettings` (**Verified**, `FUN_1403c4a10` and the constants it reads): materials 1 and 2 at maxWalkableSlope 60° (`DAT_1416cc844`, 1.047 rad), material 3
at 90° (`DAT_1416cc840`) with one more field set from `DAT_14167fad0`, material 4 at 60° with no volume; the first three share a volume made
from the settings (`FUN_140dda150`, not traced). Meitou: building shapes walkable to `BuildingSlopeDegrees` 60, terrain and features 40; water's 90° is not used.

### Face data (per-face material, **Observed** except where marked)

| value | meaning |
|---|---|
| low nibble 1 | gate region marker used by `Gates` and `GateFilter` |
| 3 | water surface |
| 4 | open door (cost +5 in WaterCostModifier) |
| 5 | closed door (blocked by every filter) |

### Meitou debug view

Shift+F11 in the game (`DebugOverlays`, `NavmeshOverlayRenderer`) steps off, Meitou's mesh + roads, the original's cached exterior tiles
(`OriginalNavTiles`, [tagfile](../formats/havok-tagfile.md#navmesh-tiles)), both + roads, roads alone; for the zones the walkers use now (`NavmeshWalkability.World`), 3 (original 4, roads 5) units
above the mesh, over the finished picture and fainter where the scene hides it. Meitou: polygons cyan (door polygons blue, seed-pruned red), mesh ends
yellow; roads amber ribbons with gold centrelines (plus red clearance strips when `noRoadBuilding` is active). Original: polygons magenta, ends orange, edges joined to the next tile violet. Rebuilt on a worker when the world or view changes.
**Observed** (Hub, zone 20.32): the original's polygons are large and simplified, building footprints are holes (interiors separate), and rock and cliff
cuts follow the blocky 36-unit terrain grid (generator inputs, terrain). The original has no such view (`rebuild_navmesh` Ctrl+Shift+F11 only rebuilds).
Each step is named on screen. Meitou has no rebuild key and takes Ctrl+Shift+F11 without doing anything, so that the habit does not open the view (on macOS it still does).

F11's `[ ] paths` checkbox (`DebugOverlays`) draws, over everything and still with F11 closed, the path of each selected or inspected character
(`CharacterSnapshot.Path`, from its feet): navmesh legs green, the provisional long-range part (`PathExact`) orange, the next waypoint white, the end red.
F10's Overlays row "Group route checks" draws where the player's groups test their way ([group travel](group-travel.md#checking-ahead)).

### Dropped orders

A player's move order dropped by the movement system is logged (`order` lines in `log.txt`, `MovementSystem.LogDropped`): no path found (first request or
asking again), with the position, goal and waypoint. One blocked past `ProvisionalBlockedLimit` / `BlockedRepathLimit` is kept ([walls](#blocked-walkers)) and logged
once when it starts holding (`MovementSystem.LogHeld`).

### Search cost

Engine facts (our A*, not the original's Havok query). Each expanded polygon relaxes its neighbours; a relaxation places the crossing on the shared edge
that makes the detour to the goal shortest (`BestCrossing`, solved in closed form in 3D by projecting `prev` and `goal` onto the portal edge and
weighting their parameters by the opposite perpendicular distances, clamped to `[0, 1]`). The game's exit log prints the searches, the polygons each
expanded on average and how many ran to `NavQuery.MaxIterations`. **Observed** (save with five player characters apart, ~1,400 characters loaded, 75 s of
flights between them): ~12,000 searches of ~11,000 polygons each, under 1 % at the limit; the search was 77 % of the simulation's busy CPU.

**Observed** (`NavQuery.Relax`, `Portal`): closed destinations skip geometry until reopened. A mesh remembers direct neighbour edges whose
overlap spans the whole edge. Split and cross-zone links still resolve their own overlaps. Door and clearance checks remain per search.

**Observed** (`NavQuery.FindPathToward`, `PartialCorridor`). A failed exact search on the same thread can supply the nearest reachable point
while its tree, query, agent, snapped endpoints and door state still match. Only expanded polygons compete. First expansion breaks distance ties.

A polygon keeps one entry point (engine choice). Of two entries the one kept has the lower cost so far plus the straight way on to the goal at
the polygon's own cost factor, not the lower cost so far: across a large water polygon the cheaper entry can lie much farther from the goal, and
the heuristic (the lowest factor, 1 with land about) does not show it. **Observed** (#607, zones 24.18/24.19, `meitou-tools navmesh --path`
-34608,-60194 to -35446,-62230 down an open channel, water cost 7): the route swam to the west bank and back, 2511 for 2202 straight; with the
rule 2217. Over 400 random pairs (scratch run) weighted cost fell 5.9 % there and 1.5 % in 18.39, and rose 0.01 % in the dry 18.35 and 20.32;
polygons expanded within 1 % (18.39: 5 % fewer).

Unreachable goals were most of the rest. **Observed** (same run): a town's residents in zone 14.23 kept asking for goals in a building they cannot
enter (radius 4 found no way in, radius 0 did: an unjoined seam on its door stair, "Inner seams"), 300-600 ms each: the exact search, up to four
off-mesh start retries, then the nearest-point search, each exploring all the ground they reach. Engine choices since: a goal found unreachable
is remembered (goal polygon, radius, door rule; same navmesh; `NavmeshWalkability.UnreachableSeconds`, 10 s of game time counted in world ticks) with the polygons its failed nearest-point
search covered (`NavQuery.LastSearchReached`), and a walker whose start polygon is one of them gets the provisional route to the remembered nearest
point at once. Reaching that point is no proof of the same ground: **Observed** (#1025 save, Cat-Lon's Exile, `probe crowd --nav`): fighters shoved
onto a two-polygon ledge at a stair foot (105634,125000, [the dead end](#own-builder) radius 4 could not leave then) marked their target's polygon unreachable, and of
the 50 Stormthralls on the open mesh, who reach that corner too, about 25 stood 200 away and several were turned back to it from 115 short of the
target; by the start polygon all 50 stand within 100. A goal whose nearest reachable point lies within its snap (`NavQuery.GoalSnap` 30, the
path ends there) is remembered too, and that end reused only for a goal within the snap of it: **Observed** (same save, walkway to a goal on that
ledge 4 off the mesh's reach, `NavQuery.Stats`): each ask ran the exact and the nearest-point search over the whole ground, 21,206 polygons; the
asks after the first now run one search of 8 to 16. The memory holds while no door was locked or unlocked since (`NavDoors.Version`: through a door unlocked since,
walkers outside reached the corner of a locked L-House that one shut in it had found, and stood there; **Observed**, 39.16); retries skip start
polygons a failed search reached (same region, same failure). GoTo answers went from ~95 to ~17 ms on average, polygons per search ~11,000 to ~5,800.

Polygon count (engine choice): 96-unit tiles with 48-unit edges cut open ground into a grid, and monotone regions into strips; 576-unit tiles and
watershed regions keep it in few polygons. Edges stay capped at 24 cells: unlimited, polygons merged across a canyon floor and its slopes took heights 30..43
above the terrain, and walkers stood on them in the air and were blocked where the step up exceeded `StandRise` (**Observed**, zone 22.31 at -42171,-4335;
a cap of 48 cells left -42187,-4379 31 above). With the cap 22.31 has 6,930 polygons, without 5,665, before the change 9,865.
The figures below were measured without the cap. **Observed** (`meitou-tools navmesh --compare`, 13 town zones): kept polygons fell 39..56 %
(Hub 20.32 10,183 to about 6,200; the original's tile has 5,857 faces); a zone builds in about twice the time. Over 2,352 random pairs in 20.32
(radius 4) polygons expanded per search fell 965 to 560 and search time 20..30 %, paths 1 % longer. The original's ground ours lacks stayed within 0.1
point of its area (`orig%`) but in 18.39, 1.4 to 1.7 %: a walkable AshlandsRibs top (y ~293, -61200,35000) has no link to the ground and is pruned. Interiors cover the original's interior faces as before. DotRecast refuses some watershed contours Recast
only warns about (two outlines round a hole; "Bad outline", in a town zone of `--survey-interiors towns`), and some polygon steps it throws on
(a vertex removal whose hole has fewer than three corners: `RcMeshs.Triangulate` indexes a third one, **Verified** against DotRecast 2026.3.1's
source): such a tile is built monotone, and one refused monotone too is left without polygons rather than failing the zone. **Observed**
(`navmesh --zone 14,35 --base`): one watershed tile there (from -82944, 14400) threw so and failed the whole zone; built monotone, the zone builds.
<a id="uncovered-contours"></a>**Uncovered contours** (engine choice, `NavUncoveredArea`): Recast's polygon step ear-clips each contour in plan and, finding no ear left,
keeps the triangles made so far and only warns ("Bad triangulation"), so the rest of the region gets no polygon. A watershed tile whose polygons
cover less area in plan than its contours is built monotone too, and the monotone mesh kept when it leaves less uncovered. **Observed** (#1393, zone
23.22, Stephouse `560-Newwworld-INGAME`, Blister Hill's Weapon Shop, `navmesh --probe`/`--path`): the ground region climbing its west door stair took a
2..4-unit strip of the wall top beside the stair's head (712, original face 921), which folds back over the stair's side in plan; the outline
crossed itself and the upper stair (x -37170..-37157, original face 2694 at 699..708) had no polygon, so no path led in or out. Over 10 zones
(23.22, 20.32, 14.23, 18.35, 19.29, 27.22, 42.22, 21.42, 18.39, 28.60) three tiles change (23.22 two, 21.42 one), each then covered whole; three
others leave the same area uncovered either way (4.5..296 square cells) and stay watershed. `--compare`: 23.22's
original-only area 985 → 718, ours-only unchanged; 21.42 within 7; the Hub pins unchanged. A polygon that is not convex (a corner turning against
the winding) counts as uncovered whole, since the mesh's point test (`ZoneNavMesh.Contains`) takes every polygon as convex. **Observed** (#1430, zone
19.33, `navmesh --base --probe -57694,8085,60,6`, the reporter's save in `probe --nav walk`): a watershed region's outline touched itself at
two points on the tile line x -57600; the triangle across the pinch came out inverted and merged into a 6-corner polygon with one reflex corner,
whose signed area summed whole. Its half-plane test left a band of ground (z 8062..8108, 143 samples the original's tile has) off the mesh. The
path search still crossed it and every step into it was refused, so the player's squad walked back and forth below the band. Built monotone, the tile
covers the band (417 samples both) and the walk goes on up the slope. Over the 10 zones above and 19.33 (base data), 4 watershed tiles held a non-convex
polygon (19.33 one, 27.22 one, 18.39 two) and their monotone builds none, so each is built monotone. A tile still left with area uncovered
has its regions outlined again with the simplification error at 0.9, 0.8 … 0.4 of 1.3 cells, keeping the first mesh that covers its contours whole
(else the one leaving least), while it has at most twice the tile's polygons; the polygons grow fast as the error falls (a tile of 172 had 1,282 at
0.5 to cover 1.5 square cells). **Observed** (#1495, zone 12.35 with UWE's Longhouse `104116-Universal Wasteland Expansion-INGAME`, `navmesh --probe`):
the ground region rising up its steps' 44° ramp wraps round the ramp's side, and the 1.3-cell outline of that slit crossed itself; both partitionings
left 56 square cells uncovered, a strip of ground and ramp beside the tile line x -88704 (z 14290..14350) that showed as a wedge of no mesh from the
stair foot. At 0.9 the tile is covered whole (337 → 353 polygons). Over the 10 zones above, 19.33 and base 12.35, five watershed tiles are left
uncovered: 18.35 (296 square cells, 216 → 345 polygons at 0.7) and 19.33 (74, 78 → 135 at 0.6) are covered whole; 23.22 (16), 18.39 (1.5) and
19.33 (26.5) need more than twice their polygons and stay. `--compare`: 18.35 ours-only 8,977 → 9,027, original-only 1,022 → 1,021; 19.33
original-only 1,557 → 1,555; 18.35's new ground (x -64440..-64360, z 14348..14392, terrain on a ~29° slope) adjoins ground already ours
only, the original's tile having none within 48 of it. Building interiors too, no interior polygon changed in the 12 zones. A walker shut out of its goal whose own polygon is the reachable one
nearest the goal walks across it to the point nearest the goal; before, it got no path (`NavigationTests`: a gate's closed door, the polygon up to the wall).

## Gate codes

The original labels the walkable ground by the gates (**Verified** structure, decompile of 1.0.68):
- **Pass**: a background job (`FUN_1402ef4a0`, applied by `FUN_1402f03e0`) numbers the gates (GateData, 0x48 bytes: side points +0x20 and +0x2c,
  codes +0x38 and +0x3c, state +0x40), floods regions from their sides (`FUN_1402ed460`) and writes each region's code into its faces (face data
  `code << 4 | material nibble`). Code 0 is the open world (**Observed**: the fight-or-flee rule measures the route to code 0, and the pass logs
  "Multiple gatecode 0 regions"). `NavMesh::getGateCode` (`FUN_1403a30f0`) reads a position's code, -1 while a pass runs. Objects keep a code of their
  own (`setInsideTownWalls`, slot 0x120 / `amInsideTownWalls`, slot 0x118, RootObject +0xA0, KenshiLib 1ce4a16 names).
- **Gate list** (**Verified**, `FUN_1402eab70`): every loaded building of class 7 (GatewayBuilding: the factory `FUN_14057cc70` makes one for
  `is wall gate`) with a first door. Its sides are the door's inner marker `doorClosedPositionIn` (+0x3c8) and outer `doorClosedPositionOut` (+0x3bc),
  each pushed away from the other by half their distance: first = in + (in - out) / 2, second = out + (out - in) / 2.
- **Door markers** (**Verified**, disassembly of `FUN_14029cc90`, run when the door's physics is set up): A = the door's shape 0's global orientation
  column `door navmesh axis` (the door record's), c = that shape's global position (+0x3b0). W = A x UNIT_Y; in = c - 15 W, out = c + 15 W. Each is
  dropped by a PhysX ray straight down (closest hit, unlimited length; in against group 9 only, mask 0x200; out against groups 2 and 9, mask 0x204)
  and stays where it was on a miss. Then N = A x (the door's own Y axis): when (in - c).N > -5, in moves along -N to -10; when (out - c).N < 5, out
  moves along N to +10. So the box's local axis direction decides which side is first.
- **Faces** (**Verified**): the face at a point (`FUN_1403a2750`) is what the navmesh mediator's slot 0x40 returns for the point and the point 500
  Havok units (5000) above it; none gives -1. `getGateCode` takes that face, else the closest within a box of half extent 4 Havok units (40) whose data is not 5
  (`InteriorFilter`); face data -1 or an unlabelled face reads 0 in the exterior, an unlabelled door face (data 4 or 5) -1; in a section whose
  +0x1a0 is 0x10000 or more an unlabelled face reads -1. Under the `GateFilter` (`FUN_1402f4730`) a search never enters a face whose data is 4 or 5:
  every unlabelled door face.
- **Connection** (**Verified**, `FUN_1402ec580`, its input set up in `FUN_1402ef4a0`): a Havok path search between two points under the gate
  filter; false when either point has no face (`FUN_1402ea530`) or the search fails. The search input (`FUN_140ce5230`) allows 100 000 iterations
  and carries an agent diameter of RACE `17-gamedata.quack`'s (Greenlander) `pathfind footprint radius` x 0.2 Havok units (4 → 0.8, a width of 8),
  read once and kept at pass +0x90, so a passage narrower than the footprint does not connect.
- **Flood** (**Verified**, `FUN_1402ed460`, `FUN_140ce5e60`): per code, ascending, from the side point of the last gate holding it (first codes 0xffff
  are left out; codes 0 and below are not flooded). A start point without a face logs "Floodfill has no starting polygon"; a start face that has a
  code already is skipped. The flood runs under the gate filter with the connection search's agent diameter (its input +0x2c; `FUN_140ce5e60`
  takes half of it as the radius), crosses only edges whose nearest point lies within 900 Havok units (9000) of the
  start seen from above, and stops after 100 000 iterations or when its open set or search state (0x20000 / 0x90200 bytes) is full. Its callback
  (`GateFillCallback`, `FUN_1402ea7a0`) refuses an exterior face whose streaming edge leads to an unloaded section or, with no streaming edges, that
  has a boundary edge of 2 Havok units (20) or more along its section's border; a refused face aborts the flood. A stopped or aborted flood logs
  "LIMIT REACHED", writes nothing and its code fails; otherwise every face reached but those with data 4 or 5 gets the code.
- **Numbering** (**Verified**, `FUN_1402ef4a0`): (1) "Enabled test": a gate whose two sides connect gets first code -1, any other the next number
  from 1; (2) "Interior region test": a numbered gate whose first side connects to an earlier numbered gate's takes its number; (3) the face codes are
  cleared (data above 0xf keeps its low nibble) and the first codes flooded from the first sides; (4) the second code is `getGateCode` at the second
  side, 0 when below 1, and a first code -1 takes it; (5) "Update codes": gates with second code 0 are grouped by whether their second sides
  connect, each group numbered from the gate count + 1, and the first group's number becomes 0 in both codes (more than one group logs "Multiple
  gatecode 0 regions"); (6) a first code 0xffff takes the second ("External code fix"); (7) the second codes are flooded from the second sides.
  Failures of both floods are counted together: exactly one logs "Single gatecode fail - Attempting to swap with code 0": codes 0 become the next
  free number, the failed code 0, and the first gate holding the new number floods it from that side (failures recounted); every failed code then
  becomes 0 ("Failed to write n codes").
- **Applying** (**Verified**, `FUN_1402f03e0`): the first door's `gateCode` (+0x378) gets the first code, the door's and the building's own code
  (slot 0x120) the second. The later loop over the loaded buildings skips class 7 and runs `FUN_140555fd0`: a door (`imADoor`, +0x1a0) takes
  `getGateCode` at its outer marker, a building with a door its first door's code.
- **Before a pass** (**Verified**): a new door's `gateCode` is 0 (`FUN_14029fb40`); a door restored from a building state gets -1
  (`DoorStuff::_loadFromSerialise` `FUN_1402a06a0` sets it and never reads the saved `gatecode`, which `FUN_1402a0320` writes). A building's own code
  is -1 (constructor) until `FUN_140555fd0` runs on it (placement and moves: slots 16, 146 and `FUN_1407727b0`), then the code at its first door's
  outer marker, -1 where no face is found. Town slot 96 reads `gateCode` as a word, so a restored door (0xffff) always differs from its building
  ([dialogue](dialogue.md#conditions), DC 58).
- **Gate states** (`FUN_1402eebb0`, `FUN_1402eb070`): a map keyed by the pair (smaller code | larger << 8); several gates between one pair keep the lowest
  state (**Verified**); routes through several gates are as bad as their worst gate, best route kept (**Observed**). Same code → 0, either -1 → -1.
  Gate state 1 open or broken, 2 closed, 3 locked (**Observed**). `FUN_1402ebdd0` finds the gate to deal with on a route between two codes
  (**Verified**, decompile): with the codes linked directly, the nearest intact gate between them whose door is not open; else it searches back from
  the target's code and recurses from the first code the walker reaches through open gates (state 1), so the gate it gives is the first one on the
  route that is not open. Behind an open outer gate it gives the shut inner one (#2059: raiders stood outside an outpost whose outer gate was open
  and inner gate locked). Meitou: `LockSystem.RouteState`'s `first` (on an open route, the gate it leaves by).
- **Readers in play**: the spawn-inside-walls repair of a squad's activation (`FUN_1404ffad0`, **Verified**, [factions](factions-squads-towns.md#town-residents)); DESTINATION_NOT_BLOCKED_BY_FORTIFICATIONS ([gates](locks.md#cutting-and-breaking-285--185-cut-286--186-break)), the run-away score
  ([combat](combat.md)). Wall termites reads the pass's town list but is disabled ([walls](buildings-production.md#walls)).

Meitou (engine reading; `NavGateRegions`, `GateCodePass`, `GateCodeFlood`, `GateFaces`): the gatherer computes each zone's gates' side points by
the rules above from the door's first collision box (`ZoneGeometryGatherer.AddGateSides`, `GateDoorMarkers`; rays against the gathered group-9
triangles and the terrain) and the zone mesh keeps them (`ZoneNavMesh.GateSides`, cached). Faces are kept polygons, door faces `NavArea.Door`
polygons, interior sections the interior polygons. Differences: the face at a point is the lowest polygon above it, which meets a polygon up to 5 under the point (Meitou's surfaces follow the
ground within a few units either way); the connection test is `NavQuery`'s A* (100 000 iterations) for a `NavAgent` of the footprint radius with door polygons
closed, and the flood crosses only portals that pass the same clearance rule (`NavQuery.Fits`, with the [measured portals](#measured-portals)); the flood applies the 100 000-step cap and fails past `FloodRadius` (9000) from its seed (so an open-world flood inside a large multi-zone server cluster does not paint open ground non-zero) but not
the byte caps; when `UpdateCodes` finds multiple disconnected second-side regions (`next > n + 2`), `GateCodePass` floods every second-side group and clears failed or unmeshable provisional second-side codes back to 0 instead of assuming the first group is the open world; an unjoined border edge is open only toward a zone with no mesh loaded (Meitou's stitching leaves short gaps across loaded borders: Stack's
yard on the 19.29 / 20.29 border); gates are listed by zone (X, then Z), then as gathered. `IGateRegions.CodeAt` reads an object's code at a
position: `getGateCode`, except that every interior polygon takes its building's own code, as a character inside a building does (**Verified**,
Character slot 35 `FUN_140792200`: the location building's slot 0x118, a gateway's by the side; else the position's code). A building's own code
is `getGateCode` at its first door's outer marker, or at its position when it has no door, e.g. a ruin (**Verified**, `FUN_140555fd0`; a building
with a parent takes the parent's). Each interior polygon carries its building's placement key (`ZoneNavMesh.BuildingIds` / `BuildingOf`) and
each zone the point its buildings read their code at (`ZoneNavMesh.CodePoints`: the outer marker by `GateDoorMarkers.Outer`, else the
placement), so an interior split by a zone border takes one code (`GateInteriorCodes`). `NavSystem.LabelGates` runs on the pool whenever zone meshes go live or unload, and takes a connection test's answer from the labelling before
while the zones that search read are unchanged (`GateConnectionMemo`, [simulation](../simulation.md#server-scaling) "Navmesh on a server": the same codes);
`LockSystem` applies the result
(`GateRegionsCommand`, not hashed or saved): door 0's `Fixture.GateCode` takes the first code, the building the second, and Town slot 96 reads both
from the last labelling that listed the gate. Before the first labelling a
building's code is -1 (the lock system knows no navmesh face). **Observed** (`NavGateRegions.Label` over Meitou's meshes, 3 x 3 zones around each
town, 5 to 45 ms): Stack, Squin, Heng, Admag, Bad Teeth and Mongrel each have one walled region (code 1) and every gate [1, 0], the first side
inside; Shark's Makeshift Gate has both sides connected, so [0, 0]; the Hub has no gate with a door. No flood failed there. Mongrel's two sides
connect without the footprint, kilometres around through the terrain past passages narrower than 8; with it they don't. Positions on the
surface reading -1 are exterior door polygons (as the original's unlabelled door faces) and the interiors of buildings whose code point reads
-1: the Hub's ruins (no doors, their origin on the ruin floor, an unlabelled interior face; 309 polygons). Interiors over a zone border (Stack's
Stationhouse, Storm Houses and Y-House) take their building's code. **Observed**
(saved `gatecode0` in the original's saves, written after a pass): the gates of Stack, Squin, Heng, Admag, Bad Teeth and Mongrel hold 1 to 3,
Shark's Makeshift Gate 0, every other door -1, so the first side is the inside.

## Unknowns

- The full avoidance parameters (the repulsion's absolute magnitude); how movement caps a follower's desired speed by its speed mode.
- Whether face data values other than 3, 4, 5 and the gate nibble exist; how building construction and destruction
  update faces (path mode switches at runtime).

### Builder constants (engine choices)

Current Recast parameters are authoritative in `NavBuildSettings`, `ZoneGeometryGatherer`,
`SeedPruner`, `NavInteriors`, `NavQuery`, `NavmeshWalkability` and `CollisionCache`; see
[simulation.md](../simulation.md). They are Meitou choices, not original-game constants.
The original has no start search round the walker: the agent's face, or the one a ray 500 Havok units straight up from it meets (**Verified**, disassembly of
`FUN_1403ae490`, `FUN_1403a1df0`). Meitou looks 60 Kenshi units round the start ([farther for a stranded walker](#own-builder)) and 30 round the goal. Original height/climb1.8/0.5 Havok correspond to18/5 Kenshi, width 0.9 to 9 (Meitou radius 4); its stitch
step/separation 1.0/0.2 to 10/2 (**Verified**, Generator); Meitou's interior joins use height 12 and gaps 6 (doors), 2.5 (doorless hulls, passages before doors), 5 (ruins);
its kept set stops at exterior edges under 9 (`SeedPruner.MinPortalWidth`, an engine choice, not the original's `minCharacterWidth` BLOCK_EDGES; "Narrow
portals").
## Expression reference

- Tile files: `h ^= v + 0x9e3779b9 + (h<<6) + (h>>2)`

## Evidence index

Evidence scopes below apply only to their named sources/checks.

- Face data (per-face material, **Observed** except where marked)
