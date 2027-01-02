# Buildings and production

Original building classes/function IDs, records, construction/producer/power/storage/farm/research
binary research; field/constants tables and expressions retained. Placement: [zones](../formats/zones.md),
prices/stock: [economy](economy.md). Meitou construction contract: [simulation](../simulation.md#buildings);
Meitou production: [simulation](../simulation.md#production).

## Construction

### Construction state

`Building+0x160` (returned by Building slot 69) holds the construction state (**Verified**, offsets read in the
initializer `FUN_14055ba20`, the tick `FUN_1405595a0` and the save writer/reader `FUN_1405547f0` / `FUN_140555650`):

| Offset | Meaning | Save key |
|---|---|---|
| +0x160 byte | complete | `is complete` |
| +0x161 byte | paused (auto-jobs skip it) | `pause` |
| +0x162 byte | dismantled (set when dismantling reaches 0) | - |
| +0x168 float | dismantle work held while `FUN_14025c6d0` blocks it  | - |
| +0x164 float | progress, in material units | `construction progress` |
| +0x178 / +0x180 | material entries `{item, required float, delivered float}` | `<i>construction mats` = delivered of entry i |
| +0x188 float | target = sum of required amounts | - |
| +0x18c float | rate = `build speed mult` / (1200/11), i.e. per game hour converted to per second | - |
| +0x190 int | builder counter of the 0.75 falloff | - |
| +0x194 float | visual threshold = clamp(`build threshold` / 100, 0, 0.95) | - |
| +0x1a0 byte | is a door (set by the DoorStuff constructor `FUN_14029fb40`): build work x3, never completes itself (neither by progress nor by the immediate finish; its parent building does, `FUN_1405595a0` lines 56-60 and 121-123, **Verified**), no refund | - |
| +0x1a1 byte | destroyed | `destroyed` |

Materials (**Verified**, `FUN_14055ba20`): one entry per BUILDING `construction` reference (item = the referenced
record, required = its first value); if that list is empty and int `build materials` > 0, one entry of item
`580-gamedata.base` (Building Materials) with required = `build materials`. Delivered starts at 0. Re-initialising keeps existing entries
(matched by item) and resets only their required amounts. A total of 0 completes at once. Data (**Verified**, probe of
the install): `gamedata.base` has `construction` lists on 2 buildings (House: Building Materials x15), the rest use
`build materials`; `rebirth.mod` adds lists to 174 buildings, all ITEM records (e.g. Harpoon Turret: Steel bars x3,
Iron Plates x7, Copper x3).

### Construction tick

**Verified** (`Task_Build` update `FUN_14034a440`, event dispatcher `FUN_1407b65b0` case 11, `FUN_1405595a0`):

1. Each update of a builder whose site is not stalled pushes a type-11 event `(building, amount)` with
   `amount = lerp(0.3, 2.0, clamp(engineering, 0, 100) / 100) * dt`, engineering the raw stored stat (CharStats +0xcc, no
   effective-stat multiplier; dismantle reads it the same way, **Verified** `FUN_14034a440`, `FUN_1403518c0`), `dt` = the character's update time
   (`Character+0xc4`, game-speed-scaled seconds). The builder gains engineering XP (`FUN_1408c6250`, [stats](character-stats.md)).
2. The dispatcher calls Building slot 70 with that amount. Slot 70 scales it by the *Building speed* option
   (`142133584`, 0.5..2) and CONSTANTS `build speed` (`g_Constants+0x168`, 6 in the base game), then by `0.75^k`
   where `k` = calls since the counter was last reset (k capped at 15; a counter above 100 restarts at 0), and by 3
   for a door (+0x1a0).
3. `progress += rate * scaled amount`; a rate <= 0 sets progress to the target at once.
4. When +0x1a0 and complete are both clear and `progress >= target`, Building slot 72 (`FUN_140562340`) completes it
   (progress = target, complete set, functionality/lights/interior switched on) and, for a player-faction building (**Observed**),
   posts "Building '{1}' construction complete [at '{2}']." and the `Building_Complete` sound.

The counter is zeroed by Building slot 28 (`FUN_1405626a0`).

Materials gate progress (**Verified**, `FUN_14054a3f0`): a site is stalled when it is not complete and
`sum(min(delivered, required)) <= progress`; `Task_Build` ends instead of pushing an event. One delivered unit thus
allows one unit of progress, and the last tick may overshoot by one event.

Resulting time for one builder (**Verified** algebra of the above): `hours = materials / (build speed mult x 6 x option
x lerp(0.3, 2, engineering/100))`. The build window's "Estimated build time" (`FUN_14055bf10`) is the same without the
engineering factor (it equals an engineering 41.2 builder). Meitou should run the tick above, not the UI hours.

Destroyed buildings (**Verified**, `FUN_1405595a0`): the first tick on a building with +0x1a1 set clears complete, sets
progress to 0.4 x target, sets each delivered amount to `floor(delivered x U[0.3, 0.5) + 0.5)` and calls slot 104
(`FUN_140557280`, destroyed off: navmesh/doors restored, **Observed**). That transition lives only in Building slot 70, whose callers are the
build event 11 (`FUN_1407b65b0`), the add-materials task with amount 0 (`FUN_140348870`), save import (amount FLT_MAX, which skips it),
placement, the wall forwarding and finish helpers; the per-frame refresh (slot 28 `FUN_1405626a0`) never calls it. So nothing ruins a building
by itself: it stays destroyed, complete, until a builder or a delivery touches it (**Verified**, decompile; Meitou `ConstructionSystem.Touch`).

Save import (**Verified**, slot 18 `FUN_140552b70`): when importing, a building whose faction is not the player's has
`destroyed` cleared, every delivered set to required and is completed at once (slot 70 with FLT_MAX).

### Construction look

**Verified** (`FUN_140559110`, `FUN_1405583e0`, `data/materials/deferred/objects.hlsl`): the shader constant
`constructionState` of every part entity = `(f, f, 0)` (`(0, f, 0)` while +0x1a0 is set), with
`f = (min(progress/target, 1) - threshold) / (1 - threshold)`. The vertex shader gives each vertex
`y = height / mesh top`; pixels above `1.2 f` keep only the scaffold grid (`construction.dds`, alpha > 0.7), and the
grid overlay fades out above `1 - 5 (f - 0.8)`. The shadow caster clips the same way.

### Material delivery

**Verified** (`Task_AddMaterialsToBuilding` `FUN_140348870` / `FUN_140351e20` / `FUN_140336e60`): animation `medic`,
sound `Character_Building_Materials`; a `ProgressBarTask` whose floating bar is captioned "Adding materials" (`FUN_140351e20`); the bar fills at `dt x 0.2` (5 s). When full, for every entry with
required > delivered it looks for one item of that record in the character's inventory, then its backpack; if found
the item is removed and delivered += 1 (`FUN_14054a3a0`). Materials are therefore consumed on delivery, one unit per
missing material type per action; progress later spends delivered units (stall rule above). The task is done when
nothing is outstanding and fails to the planner when something is outstanding but nothing is carried.

Fetching (**Verified**, TaskData rows of `FUN_140319a60`, finder `FUN_1405a2a60` -> `FUN_14059d000`, factory `FUN_14032ebd0`
case 247, `FUN_14033cd10`): the planner chain is 2 Building (needs 51) <- 71 Adding materials (needs 50) <- 115 "Finding
building mats" (effect 150, a target finder) <- 247 "Collecting resource". The 115 finder takes the site's materials with
`required - delivered > 0` (`FUN_14054a450`) in list order and returns the first one's source (factor 1; 0 when none):
1. a source remembered for that item (a per-item map in the AI, kept in the AI's per-update cache, which is emptied at the start and end of each update, so it changes no answer; Meitou keeps none);
2. a loose item within 1200 of the character with the same record, not blacklisted and passing the ownership test `FUN_140997d80`
   (**Verified**: an owned item must be of the character's faction, except while the character's status town is a player faction's and the
   item lies outdoors or in a player-faction building; Meitou `ItemOwnership.MayTake`); the first the world grid query meets;
3. a complete building of the character's town (its current town, else the nearest town within 3953, plus its home
   town; `FUN_1408cbea0`, query mask 0x4002436 = functions 1, 2, 4, 5, 10, 13, 26, one bit per function, **Verified** by the bed
   search's 0x40 = function 6 and the cage finders' 0x100 = function 8) whose
   owner it may use, that is not of the excluded building's record (vfunc `0x18`, the RootObject's record `+0x40`), holds the item (vfunc `0x548`:
   a storage's distinct records, a production building's output) and has items (vfunc `0x558`), each through the vfunc `0x2f8` cast (so never a function 13 store, a plain `UseableStuff`): storages (vfunc `0x3b0` null: `StorageBuilding`
   returns 0, `ProductionBuilding` itself) first, then production buildings; the nearest of each within the AI's range, the bound inclusive
   (**Verified**, `FUN_14059d000`). An item matches when it is the same record, or, when either is an ITEM (type 4), only the same record; else
   any record of the same type.
The town candidates are the buildings found by a spatial query round the town (`FUN_140a00690`: within the town's radius x 1.1 of its position, filtered by the Ownerships' `canIUseThisBuilding`), not the buildings registered to the town, so a player outpost's storages count by where they stand (**Verified**; Meitou `FixtureRegistry.TownCandidates`, shared with the cage finders). The range is the AI's mode `AI+0x2bc` (**Verified**, constructor `FUN_1406236d0` sets 2): mode 2 squared distance <= 4.246733e7 (about 6517)
from the character; mode 0 `(18 + 40 + 5)`, mode 1 `(18 + 200 + 5)` (AI+8 = 18, AI+0xc = 5), others 1000.
A worked rock's output is never a source (**Observed**, 1.0.68: a player outpost's builder owing copper took it from a copper storage
placed beside a rock its squad was mining and left the rock's own copper, going idle with copper still owed); Meitou's finder reads
the player's building registry only, never a [rock](#resources) (`ConstructionSystem.OwnSource`, #2236).
Task 247 is `Task_EmptyMachine_BuildMats` (+0x78 clear) for a building target, `Task_Pickup` for an item. At the building
the update lists its records (a storage: every record it holds; a production building: its output), takes the first
record whose count (slot 5, `FUN_1403411c0`: always 2) is above 0, i.e. the first listed record, and moves up to 2 units
while the character has room, then ends. Meitou takes the material instead of the first listed record (engine choice). Meitou fix (Fixes page
`Builders fetch all they need`, on by default; `World.FetchAllFix`, #1545): the builder takes the units of the material the site still owes
(required - delivered over its entries of that record, rounded up), less what it already carries, while it has room, so a farm upgrade or an
Iron Plates wall is one trip instead of one per 2 units. Active builders share demand: carried loads and fetches that fit their inventories
are deducted before another trip starts; pickup rechecks demand, with earlier character slots taking priority over other pending fetches.
Claims come from live tasks, so interrupted work releases them without saved reservation state. A builder that took something goes on
to the next source of what the site still owes beyond the builders' committed loads while a
unit of it fits, so stock spread over several storages is one trip (#2805; `ConstructionSystem.FetchOnward`). Under the same fix a full
delivery bar hands over every carried unit the site owes, not one per material (#1999): fed
one unit per 5 s, the load un-stalled the site for a moment after each unit, and the other Engineer-job characters, the storage emptied for them,
walked to it and back each time (`ConstructionSystem.Give`).
**No room** (**Verified**, the TaskData rows and `FUN_14059bd80`): 247's list B needs 82 `gotInventoryRoomForResources`, which no row provides
(no list A holds it). At a building target 82 asks room in the inventory, else the worn backpack, for the storage's record (vfunc `0x550`), or Raw
Stone (`1515-gamedata.base`) at a building that is no storage; at a loose item, for its record. So a builder that carries nothing for a stalled
site and has no room fails its plan before it walks: the engineer finder's pick is not changed (it asks only the 115 finder's value,
`FUN_14060f1d0`, a cached finder call), and the pick (`FUN_14050df10`) passes over the failed 125 to the next job, on every pass until there is
room; an order stays queued (**Observed**, the planner rules). Meitou (`ConstructionSystem.NoRoomToFetch`, `EngineerPlans`): room for a unit of
the material fetched (engine reading of the storage's record, as `AiSystem`'s 82); a running builder whose next fetch has no room ends its work.
Looting food (284, `Task_EmptyMachine` with flag +0x78 = 1, `FUN_14033cd10`, **Verified**) takes the first listed record (the storage's distinct records in inventory item order, `FUN_140299990`, no food filter) the same way but up to 10 units, one per pass, ending when the building no longer holds it or there is no room.

Missing-material speech: **Verified** text in the original `locale/zh_CN/LC_MESSAGES/main.po`, source annotation
`character.cpp:3412`: "I don't have any building materials." / "我没有建筑材料了。" The separate GOAP.cpp:490
line is "I don't have any materials". **Observed** (user report): repeating a manual build order without materials
shows a character speech bubble. Meitou says it once per explicit order when the site is stalled, the builder carries no
needed material and no fetch source exists. Meitou fix (Fixes page `Builders name missing materials`, on by default;
`World.MissingMaterialsFix`, #1548): the line names the materials the site still owes, by shown name in the site's order
("I don't have any Iron Plates."), since the original's names none, so a builder carrying Building Materials for a site
that wants Iron Plates seems to deny holding them.

### Builders and dismantle

Task ids and AI conditions: [ai-tasks](ai-tasks.md#build-tasks). Engineer job (**Verified**): row 125 "Engineer" has no
lists, effect 2 and the finder `FUN_140999060`, which ignores the job's target and runs `BuildingFinderForEngineers`
(`FUN_1409a6900`, `FUN_1409a6c10`) from the character's position. The list it visits (**Verified**, `FUN_1409fc540`): with a status
town (the finder caller's `+0x18` → `+0x88`), that town's slot 0x2c8 (`FUN_1408d10f0`, the same for `TownBase` vtable `0x141734f48` and `Town`
`0x141735ba8`): the zones the town lies in (`+0x1b0`, else the zone at its position); without one, the zones within one cell of the
character (`FUN_1409fc450`). In each zone `FUN_1409fb880` takes the buildings of the zone's map by building function (`+0x70`, key slot
0x2f0) with mask 0 (every function) whose town (`FUN_1400f6c20`) is the status town (any without one), and hands each to the collector.
`RootObjectFactory::createBuilding` (`FUN_14057cc70`) puts every building it makes into that map (`FUN_14057a6f0`), and
`Building::createPhysical` (`FUN_1405609e0`) makes each `doors` entry through it, for every building that is not destroyed, complete or not
(`+0x1a1` clear; no completion test), so each door is a candidate of its own. Candidates are
buildings of the character's owner (a door's is its building's: `setFaction`, `FUN_140557950`, passes it to the door list) that are not
blacklisted, dismantled, holding dismantle work (+0x168 > 0) or paused (each its own: the pause setter `FUN_140547ff0` does not touch the doors),
and not (slot 0x2f0 = 19 SHELL_WITH_INTERIOR and destroyed, slot 0x330 = +0x1a1: any other destroyed building stays a candidate and the
engineer's first touch ruins it, clearing the flag); one that needs work (slot 0x328, `FUN_1400f6b70`: progress below target) is put in, a
complete one that needs none puts in its doors that need work (its door list `+0x1c0`/`+0x1c8`), so a door of a complete building is listed
twice, which changes no score (**Verified**, `FUN_1409a6900`). A door's slot 0x2c8 is null (`FUN_1400f6b20`), so the x0.5 below never applies to
it. **Observed** (the #1652 feedback save loaded in the original: Meitou had written no door keys for the unfinished, stalled Small Shack,
so its door loaded at progress 0, [save keys](locks.md#save-keys)): both Engineer-job characters repaired that door to its 12 while the
shack stayed stalled. Meitou: `ConstructionSystem.EngineerWork` (sites in `BuildingRegistry.All`, and the town houses the faction owns,
`FixtureRegistry.OwnedPropertyKeys`): a site that needs work and passes the tests above, and every registered door of the faction's sites and
houses that needs work and is not ignored as unreachable, whatever its building's state. Doors are registered for standing buildings,
upgrades included, not for a plain unfinished one (**engine choice**; its saved door state applies once it is finished); a door's work is the door repair
([locks](locks.md#cutting-and-breaking-285--185-cut-286--186-break)). Score `max(2 (1 - d^2 / 9000^2),
0.0001)` (d 3D), x0.5 when slot 89 is set, / (n + 1) with n = characters already working it; a stalled site the
character has no material for (condition 50 false) is multiplied by the planner cost of the 115 finder (`FUN_14060f1d0`)
and skipped at 0, i.e. when no source exists. The highest score wins. No cap on builders per site (**Observed**: the
score and the 0.75 falloff spread them). Work distance: [below](#work-distance).

### Work distance

The AI's arrival condition `isAtLocation` (AI slot 11, `FUN_1405a2450`; names from KenshiLib 1ce4a16) at a Vector3 (handle type 0xb) is the
movement's "walk over" (`CharMovement` slot 12 `FUN_14065edb0`: no path object, or the path in state 1 with the mover stopped), or X/Z squared distance
below 144 (`DAT_1416ad830`) and |dy| below 20 (`DAT_141683188`) (**Verified**, decompile and `data_values.txt`). A failed path is slot 10
(`FUN_14065e830`: path state 3, after 16 retries when retrying); the plan step's lost walk (`FUN_14050d970`) is a failed, stopped mover not at the
location (**Verified**). At an object it is
`AI::isWithinChoppingRange(target, isMoving)` (`FUN_14059c6d0`). For a building (type 0) that is arrived when:
- the building `is foliage` (+0xc0, a rock) and the character is inside its bounds box scaled 1.2 (`getAABB`, slot 0x420), under a
  movement flag (+0x640 +8); or the character's movement reports touching the building's handle (+0x300 slot 1); or
- the X/Z distance to `getPositionMarker(charPos)` (slot 0x470: the nearest valid usage node, else the construction position
  +0x26c when fewer than 2; for a turret, which has one node, that position is the node's: its gunners stop within `use range` of the node, not
  of the gun, **Observed**, [Manning](combat.md#turrets)) is below `getReachRange()` (slot 0x350), **doubled when not moving**, and the character is on the
  same floor (slot 0x60, the [floor number](../formats/collision.md#floor-number): equal numbers pass whatever the height) or |dy| to that marker (`FUN_140596800`) below a limit: 130 when the door byte (+0x1a0) is set or the building has a door child (slot 0x3e0), else 45 when its containing-building handle (slot 0x1d8) is null (outside any building) or slot 0x428 is true (BUILDING `ceiling placement`, `FUN_1400f81b0`), else 15 (**Verified**, `AI::isWithinChoppingRange` `FUN_14059c6d0`, constants 130 / 45 / 15 in `data_values.txt`). Slot 0x1d8 (`FUN_140547530`, **Verified**) is null for a building with the door byte or without `is interior furniture` (+0xf8, `FUN_14029e0c0`); else its `isInsideBuilding` handle (+0x80), else the building of the interior it belongs to (+0x238), else, for a turret (function 8), its `mounted` handle (+0x478).
- So a turret (every vanilla one is `is interior furniture`, one usage node, `use range` 10) is manned from anywhere within 10 of its node on X/Z, 20 once stopped, by a character with its floor number, at any height: a town wall's turret storing floor 0 from the wall top under its embrasure or from the terrain at the wall's foot. On another floor the limit is 15 for one in a building or mounted on one, else 45 (**Verified**, the chain above; not watched in the original).
- Meitou: every cage test takes the level against the floor under the cage's use node nearest the character, not its origin (`FixtureRegistry.OnCageFloor`, [captives](../simulation.md#captives)): the player's cage orders and lock work (`LockSystem.AtWorkSpot`; doors and containers keep the flat reach), the captive jobs (`CaptiveSystem.Walk`), the cage goals (arrest, kidnap, town duty: `FixtureRegistry.AtCage`) and the wardens' cage rounds (211, 195: `LockSystem` rounds, `WardenGoals` states 1 and 57). The town errands' containers and beds use `FixtureRegistry.AtFixture`: |dy| from the origin. The limit of both is 15 in or on another building and 45 outside (a camp's pole can stand on a rock's navmesh, 20 over the walker at its foot). A town errand's container inside a building is reached only from that building's room in the sight map (the character's X/Z at the container's height, within 2 of the room's volume: a walker can stand on the ground under a raised floor the navmesh lacks), and the errand walks to its record's use node nearest the walker that stands on a floor in that room, else to its position (`TownDutySystem.InStoreRoom`, `ContainerSpot`; engine choice after #1180 below: the use range alone reached through a house's wall, and NPCs took food from a storage inside without walking to it, #2061). Both: flat distance to the fixture's position below its `use range` (doubled when not moving); no slack (a fixture's position marker, the floor number and the outdoor 45 are not modelled). The town errands' player machines use the operators' test (`ProductionSystem.AtMachine`), their disposals the corpse job's (`ProductionSystem.AtDisposal`).
- For a character (type 1): X/Z distance below 7 x 2 (x 3 when `FUN_1407d1440` is false), doubled when not moving, plus the target's
  radius (`FUN_1405c83b0`: its movement's `pathfind footprint radius` +0x364 x its size, slot 0x390; 0 without a movement), with |dy| < 10 or the same floor and |dy| < 35; else below 7 x 1.6 = 11.2 on the same floor or with
  |dy| < 35 (**Verified** `FUN_14059c6d0`; 7 is `DAT_141e3c5d0`, a writable global, its initial value). The isAtLocation state (AI slot 11
  `FUN_1405a2450`) takes this branch for every row's character target (**Verified**). Meitou: lifting and looting (`CarrySystem.ReachOf`, the step 7 x 2
  being `CarrySettings.Reach` 14, `CharacterFacts.Down` the ragdoll test, a caged body the cage's reach) and first aid ([Medic jobs](ai-tasks.md), Reach) count from the target's radius. A body in a bed lies over the hole the bed cuts in the floor, so the walk ends beside the bed at about 15 (#1706).
- For a town (type 13) X/Z distance below 100, a platoon (type 34) below 200. For a loose item (`typeIsAnItem`, slot 0x28, and not in an
  inventory, +0xd8): X/Z distance below 7 x 3 = 21 while moving, 7 x 6 = 42 once stopped, with **no height test**; an item in an inventory goes
  through its owner and then below 7 x 2 (**Verified**, `FUN_14059c6d0` decompile and disassembly, constants 3, 6, 100 and 200 read from the
  exe). **Observed** (original, an outpost's round storage room, a top-shelf item 22.7 over the floor and 20.3 under the floor above): Alt-click
  pick-ups of two such items were taken where the character stood, with no walk. Meitou keeps its pick-up reach and a height limit (`PickUps.InReach`,
  engine choice, [ground items](../simulation.md)) and walks to the floor under the item, in the item's own room when it lies in one (`MovementSystem.ItemApproach`); in reach on the way it takes the item from either side of a wall, as the original.
- Otherwise not; once the path has ended at the target it logs "Task impossible: X can't get to Y". There is no settle slack.
- That notice (**Verified**, `FUN_14059c6d0`, also the failure handlers `FUN_14033da80` / `FUN_140332150`) calls `FUN_140796ed0`: the target's handle goes into the AI's ignore map (AI +0x20 -> +0x218) with the timer 20.0, and the squad blackboard is told. Readers skip the handle: the loose-item source finder `FUN_14059d000` (before the ownership test), the engineer finder `FUN_1409a6900` (first condition), the turret finder `FUN_1405b0da0`, the corpse-machine finder ([ai-tasks](ai-tasks.md)). Meitou `ConstructionSystem.NoteUnreachable` (`CharacterCold.Ignored`, not saved): a builder whose path ended short ignores that site, repair door or loose item for 20 s; a fetcher of a loose item (or one whose source is gone) decides again where it stands, as the planner replans row 2: to its site when the site is no longer stalled or it carries a material for it, else to another source, else the work ends (`FetchFailed`; walking back empty-handed only sent it for the same item again, #1487); a builder of the site itself or a door repairer ends the work (the plan step ends a task whose target the movement cannot reach, [combat](combat.md#combat-stance)), so the engineer job picks another site.

`getReachRange`: `Building` 40 (construction), `WallBuilding` 60, `UseableStuff` (machines, storages, farms, mines, rocks) its
`maxUseRange` +0x420, read from the functionality's `use range` (`FUN_1402a0900`), `DoorStuff` 45 (kind 7) or 25. Vanilla `use range`
(**Verified** by a probe of the install): 10 to 25 for benches and storage (25 for every function-2 and function-13 storage, most of which carry 2 to 8 use nodes 5 to 28 from their origin, some none), 50 ore mines and iron rocks, 80 wind generators,
100 copper rocks, 140 hybrid stone mines. Which tasks reach their building through `isAtLocation` is **Observed** only through
the goal conditions (the call is virtual). Meitou applies the height limit above wherever it applies the reach range of the same function: builders, fetchers, machine operators, haulers and corpse carriers (`SiteReach.AtHeight`; rocks keep their own arrival test, and a turret has the original's with the floor number, [Manning](combat.md#turrets)). When a code mod registers a machine or training dummy for shared multi-user furniture ([modding](../modding.md#furniture-use)), operators claim distinct `NODE_USE` spots via `World.Furniture`, walk to and arrive at their own spot (`ProductionSystem.AtWork`), pause work when below `MinUsers` (or refused by `IFurniturePolicy.CrewReady`), and share a clip clock.

**Where the walk to a building goes** (**Verified**, `getPosWithinChoppingRange` `FUN_14059bf30`, called by the move helper `FUN_1405c68a0`
every update, and `FUN_140596800`, which gives the arrival test above its point): for a building that is not foliage and has no object at
slot 0x2c8 (a constant null for `UseableStuff` and `ProductionBuilding`, `FUN_1400f6b20`) both are `getPositionMarker(the character's
position)` (`FUN_14054b850`): with two or more use nodes the one nearest the character (squared 3D distance, the bad nodes skipped), else
the marker. For a foliage building (a rock, `+0xc0`) with no point given: 65 (`DAT_1416f0010`) from the rock's position toward the
character (the 3D direction), put on the navmesh by the closest-point query `FUN_1403a3ac0` with cube 150 (`_DAT_1416cf06c`) and extent 10
(`DAT_14167fad4`), the door and water filter ([refit snap](pathfinding.md#refit-snap)); with a point given, that point with cube 50
(`DAT_141683170`); when the query finds nothing, the rock's position (**Verified**, decompile; constants read from the 1.0.68 exe). That a
miner's walk gives no point is **Observed**: the planner `FUN_14026b530` makes its Task_Move steps with the point ZERO, which
`FUN_140354600` hands on, but the plan of row 87 was not traced to it. Data (**Verified**, merged base game): Quarry Mine A and B hold eight `Node Use` instances 120 to 140 units round the mine
(local radius 133 to 155, `scale` 0.9), a Well eight at 21 to 33; the Stone mine's `use range` is 40, the Well's 18.

Meitou's NPC town workers (189, 190, and a player slave's work, `AiSystem.AtWorkplace`, `WorkFunctionality.MarkerOf`): they walk to the
workplace's use node nearest them and have arrived within the functionality's `use range` (30 without one) of the node nearest where they
stand, twice that when not moving; a building with one node uses it, one with none its position. A node that cannot be stood on is passed
over, and with none left the building's position is taken (engine choice for the bad-node map). Not moving is a velocity of nearly 0, so a
worker held off by the rock short of the reach has arrived (standing in for the touching test). **Observed** (probe
`slaves 3000 70 200 --nav`, #1059 save, Rebirth): measured from the mine's position every worker walked to the same point of the rock, 57 to
71 from the mine's position, where the walk ended only once the mesh's edge refused its steps; one that came up behind a mate working there
was held by that body (Meitou's contact, [bodies in the way](pathfinding.md#bodies-in-the-way)), stepped on the spot and never arrived: 6 of
25 after 12 000 ticks, 13 still on a walk. With the nodes 23 to 24 of the 25 work at their clip from tick 8 300 until the night's cage hour,
none stepping on the spot, the workplaces' operators 20 at tick 9 000 (8 at tick 5 000 before); a Well's worker stands on its node.

Meitou (`SiteReach`): builders 40 (walls 60), operators and storage fetches the `use range`, doubled once stopped, measured
to the building's position or its footprint hull, whichever is nearer (the hull stands in for touching; a building without collision uses
its parts' bounds hull; unknown, the position alone). **Observed** (#1432 save, live game): a `Defensive Wall Ramp IV`'s hull lies 159..188
off its origin on the wall, so builders standing on the origin, 164 off the hull, never arrived and left every 20 s; four ramps kept 0 of 3
materials for four game hours. A player machine with two or more use nodes is measured instead from its position marker
(`ProductionSystem.UseNodeMarker`: the node nearest the worker that stands on the machine's floor within the height limit above, others
passed over), and its operator or hauler walks to that node; for a machine inside a building the worker must also stand on that building's
floor, as the node does (`IWalkability.InteriorNear`, engine choice). When the node has no interior tag, `ProductionSystem.InWorkRoom`
checks the worker against the building's room if known (#4605). **Observed** (original 1.0.68, #1180: a Copper Alloy Bench against a
Storm House's inner wall, a worker on its operate job standing against the wall outside, about 33 from the nearest node, within the reach
rule above once stopped): the worker walked round through the door and worked the bench from inside. The arrival rule is one for a bench and a
storage (**Verified**: every Building slot `FUN_14059c6d0` asks is the same function in the vtables of `CraftingBuilding`, `StorageBuilding` and
`UseableStuff`), so a machine inside a building with fewer than two use nodes is not worked through its wall either, nor is a site built
(`SiteReach.ThroughWall`, engine choice: the worker stands in the room, within 2 of it at the machine's height, or on a building's floor).
The same holds for townspeople, at a workplace (`AiSystem.AtWorkplace`) and at a workstation or training dummy of their home
(`AiSystem.ReachesPiece`): one outside the wall walks onto the spot inside rather than to within the reach of it.
A rock's operator walks to the original's point above (`ProductionSystem.RockGoal`: `RefitSnap` with cube 150 and extent 10 where the
walkability knows its faces, else the closest walkable point in X/Z) and faces the rock's bounds centre (a rock's origin can lie off its pile).
It has arrived within 10 (20 once stopped) of its mesh's footprint (the convex hull of its vertices as the instance places them, seen from
above: rocks lie tilted, even on their side, **Observed** #1643's Iron Resource at -29395,1904,7076 with its mesh's up axis 95° off the
vertical, whose hull in mesh space let a miner work it from 916 off) (its bounds circle without the mesh), or stopped within 75 of the rock's position in X/Z (the walk point's 65 plus 10 for the clearance
step: a small rock's walk point stands off its footprint, where the original's iron miner arrives by its `use range` 50, doubled once
stopped). Engine choice, nearer than the original: its rule above has a copper rock (`use range` 100) mined from 100 to 200 off its
position marker (#587), and the bounds box let miners work a scattered or long rock from 20 m off (#332). **Observed** (navmesh walks at
the two copper rocks by 52474,-95934, zone 43.11): a walker reaches the footprint itself. **Observed** (#1391 save, an Iron Resource at
-53422,881.7,2493, scale 2.5, flipped): its position and bounds centre lie inside the pile, 30 under the ground round it and off the
navmesh, and no path led there, so a miner sent from 100 off never set out; the original's walk point lies on the mesh at the footprint's
edge and is reached. Taking its ore
measures 40 to the footprint's edge. Height: Meitou knows no floor of a player building or of one standing in it, so `SiteReach.AtHeight` requires |dy| below the limit above (130 door, 15 inside a building, else 45; slot 0x428 not read) for every site goal, except that a builder, a fetcher or a machine's operator or hauler outdoors at an outdoor site (no parent, or snapped to a building's outside; floor 0) is on its floor whatever the height, as the original compares the worker's floor (0 outdoors) with the building's `floornum` (`+0xa4`, **Verified** by the state reader `FUN_140552b70`) (`SiteReach.SameFloorOutdoors`; **Observed**, #1255: `more building.mod`'s Outpost s-V big stands with its origin 219 under its own slab, 199 under the terrain, and its builders stood on the slab without ever arriving; #1246: a Spotlight snapped to a house's outside wall 56 over the ground had its builders stand under it for ever; #4289: a mod's Wind Pump has its origin 120 over the ground and its use nodes 159 under that, and its water haulers never got to it). A machine's height is measured from its position marker, and outdoors a node counts on the ground at it, whatever the height (`ProductionSystem.UseNodeMarker`; a town machine in a house is not outdoors, `SiteReach.OutdoorSite`); a builder measures a site inside a building, and a `ceiling placement` site anywhere, from the floor under it (`ConstructionSystem.FloorHeight`), as the same-floor test passes it (#592: lamps hang 26 to 48 over a swamp house floor; **Observed**: a banner-like piece placed on a bathhouse's inside wall 36 over the floor had its builders arrive with materials and never deliver). The room map's floor counts when it lies under the site or at most 1 over its origin (`SiteReach.RoomFloorTolerance`, engine choice); a piece can carry the number of the floor above it, whose slab is then skipped for the floor below (`SightMap.FloorHeightUnder`; **Observed**, #1811: a Longhouse table's origin lay 0.0023 under its room floor, where the navmesh showed only the terrain 17 under it). Where the room map has no floor under the site, the navmesh's height counts only when it lies at most 10 over the site (`SiteReach.FloorAt`, `FloorAbove`); higher, it is the storey above seen through a hole in the lower floor's mesh, and the site's own height stands in (**Observed**: a storage ghost on a two-storey building's lower floor 14 from a metal interior wall had navmesh over it only on the upper storey, 144 higher, and its builders walked upstairs past it; `SiteReachTests`). Walk: a builder, a storage fetcher, a player machine's operator or hauler and a corpse carrier to a player machine walk to the site's position on its floor when they can stand there within that limit, else to the point nearest them, on rings round the site out to the reach plus 40, that stands on the floor within the limit and within the reach (builders 40, machines the `use range`) of the hull (`SiteReach.WorkSpot`, engine choice standing in for the position marker; a turret's gunner and a rock's miner keep their own spots): furniture cuts holes in a floor's mesh, and a path to the position itself may end on any surface within its goal floor slack (`NavQuery.GoalFloorSlack` 40), such as a stair beside the site, where the height test above never passes. With no such point, a builder, fetcher, operator or hauler of an outdoor floor-0 site, on its floor at any height outdoors, searches the same way on the surface under the site (`SiteReach.SpotOrGround`, engine choice); **Observed** (#2200, a player outpost on a plateau): a Searchlight on a gate's top, 90 over the ground under it, with the gate's top 44 off it at the nearest, was walked to at its own height, which no path reaches, so the walk was impossible at once, the site ignored for 20 s and the Engineer put the fetched Iron Plates back into storage each time. Where the site's own floor is a walkable top no path leads to (#4352: three Mounted Crossbows on a Defensive Wall V, 110 to 145 over the terrain, with no ramp up), the walk to it ends short first and the builder then goes to the nearest spot in reach on the ground round the site, at whatever height that lies (`ConstructionSystem.GroundSpot`; the wall's foot carries a surface 17 over the terrain). For a builder or a machine's operator at a site inside a building the sight map holds a room for, the spot must lie in that room, and only a worker in the room measures to the hull (the stand-in for touching, which a wall prevents); one outside counts the position alone (`SightMap.InRoomOfSite`, engine choice: the terrain beside a house's wall lies within its ground floor's height limit, and builders built an indoor piece from outside the wall, #2038). For a site outside any building it is the other way round: a worker standing in a building's room measures to the position alone and its spot keeps out of the room, unless the site's own position lies in that room (a roof) (engine choice: a house's ground floor lies within an outdoor site's height limit, and a corpse carrier walked into a house and fed a Corpse Furnace, which has no use nodes and `use range` 25, standing outside its wall through the wall, #2156).

Repair (**Verified**, Building slot 0x328 `FUN_1400f6b70`, `Task_Build` `FUN_14034a440`): a building needs repair when
`progress < target`; building health is construction progress. Orders 2 and 95 are both `Task_Build`, which pushes the
same build work and ends once complete and `progress / target >= 1` (`FUN_140547200`). A complete building never stalls
(`FUN_14054a3f0` tests only incomplete ones), so repairing takes no materials.

Damage (**Verified**, slot 62 `hitByMeleeAttack`, KenshiLib 1ce4a16 names): only melee blows lower a complete building's
progress. The Building/`UseableStuff` body (`1402972c0`) returns 1 and changes nothing; only `WallBuilding` (`14029d560`; not gates:
GatewayBuilding's slot 62 is the no-op `1400d20b0`, vtable `1416eb2e8`, so a gate takes blows only on its door) and `DoorStuff` (`14029d690`) override it (formulas: [combat](combat.md#attack-zone)). No ranged slot exists beside
62 on RootObject. In play the destroyed setter (slot 104) is called with 1 only by the wall hit (the "Wall termites" drain
also calls it, but never runs, below); a destroyed wall takes the destroyed transition above (`WallBuilding` slot 70 calls the Building one first).

Purchased ruins: **Observed** in the user's original-game screenshot (Squin Longhouse, before and after purchase): Condition is 0
with an empty bar before repair starts; the destroyed-building transition's 40% is not its purchase-time condition.
**Observed** in the same user's original-game Squin Longhouse screenshot just after starting repair: Door Condition 16,
Building Condition 9, Building Material 9/24. This is consistent with progress 9.6 displayed as an integer and randomized
retained materials; one screenshot does not establish a fixed retained amount or the original RNG sequence.
**Observed** in the user's original-game comparison: right-clicking a purchased damaged house exposes
Repair, and selected characters supply building materials and work. This is reconstruction, distinct from the complete-house
repair above. Meitou uses the destroyed-building transition and material gate already described here, activated by the explicit
order. Implementation and regression coverage:
[town-house repairs](../simulation.md#buildings).

Dismantle (**Verified**, `Task_Dismantle` `FUN_1403518c0`, Building slot 73 `FUN_1402a2860`): refused by the builder itself when the task runs (a speech bark, then the task ends): "I have to
dismantle the furniture first." / "...unmount the buildings first." while those exist (Meitou: the order is accepted and the builder barks it, `OrderCheck.Blocked`); a door redirects to its
building. Animation `stonemine`, engineering XP as for building. Per update `amount = dt x lerp(0.05, 4, eng/100) x 4`;
slot 73 clears complete (a complete building first drops to `target - 1`), then `progress -= amount x rate` (no option
or CONSTANTS factor). At progress <= 0: every turret mounted on it (`BuildingFinderTurretsOnCertainBuilding`) is destroyed through `FUN_140799af0` with the reason "dismantled" (no refund, **Verified**; Meitou `DestroyMountedTurrets`: the turrets placed on it and the loaded ones whose saved `mounted` handle names it, `BuildSite.Container`), +0x162 set, sound `Thing_Complete`, refund, building
removed.
The menu offers it only when Building slot 79 (`FUN_14029c380`) holds (**Verified**): false unless the owner is a player faction, and false for a foliage building (flag `+0xc0`); true when the parent building is a player faction's; one more branch (a `creates player town` building whose related object has no player owner) can make it false and is not modelled. Meitou gates the verb and `DismantleOrder` on the player's faction.

Refund (**Verified**, `FUN_14029dc10`, called by slot 73 and by `FUN_14054c810` for mounted buildings that cannot
move): skipped for doors; for each entry with delivered > 0, spawns `max(1, trunc(U[m, 1) x delivered))` items at
random points in the building's bounds, `m` = CONSTANTS `min dismantle materials percentage` / 100 (60 -> 0.6,
`g_Constants+0x134`): one item per unit, x and z uniform within the bounding box (`+0x27c`) at the building's own height,
then moved to the nearest navmesh point within 100 units (for furniture only when its record's `path mode` > 0); with none, furniture keeps
its height (or the terrain's `FUN_1409b32f0`, if higher) and other buildings take the ground under the spot (a ray from 300 above). Meitou
(`ConstructionSystem.ItemSpot`): the walkable floor within 12 round the spot and 5 of the building's height (`FloorNear`), else the same
fallbacks; furniture cuts holes in the floor's mesh, so the ground under the spot lies below an indoor floor (#2662). Cancelling an unbuilt site is a dismantle and returns 60-100 % of what
was delivered. The panel's Dismantle refunds the same way (`confirmDismantle` runs slot 73 with `FLT_MAX`, **Verified** by code).

### Placement

Build-mode object `DAT_14212de48`; the ghost (class `PreviewBuilding`, subclasses `_Wall`, `_Resource`, `_Ceiling`,
`_Snapping`) at +0x18 recomputes its flags every frame in slot 25 `FUN_1404dba40`; the click handler `FUN_1404e27e0`
shows the first failing message in this order (**Verified** unless marked):

| Message | Check |
|---|---|
| "Can't build too close to another town." / "Can't place in a building you don't own." | a non-player town is within its block radius (below); second text when the ghost is inside/on a building |
| "No resources at this location, mining would be pointless." / "This crop will not grow in this environment." | resource value or crop yield < 0.01 (below) |
| "Cannot build inside incomplete buildings." | the building under the ghost is incomplete |
| "Must be placed outside or on a roof." / "Must be placed inside a building." | indoor/outdoor rule; the first for `BF_RAIN_COLLECTOR` (26) on a building's floor (a roof or wall top counts as outside). Meitou: `BuildingBuildData.IsRainCollector`, `PlacementCheck` refuses it only on a covered floor (`GhostFloor.Covered`), and one placed or moved onto an open roof floor is saved `Outside`, so it collects rain (#2669; test `PlacementCheckTests`) |
| "Can only be placed on certain locations (marked by blue nodes)." | `PreviewBuilding_Snapping` not on a snap node ([snapping](#snapping-to-a-building); Meitou never fails it) |
| "Too close to another building." / "No valid usage nodes." | a footprint box overlaps a physics shape or another queued ghost's footprint box; second text when every usage node is invalid. **Verified** (decompile and disassembly, Steam 1.0.68): the ghost has one box per BUILDING_PART with `affects footprint` among the building's parts and its doors' parts (`FUN_1407e6c30` lists both, `FUN_1407e5f80`, class `PreviewBuilding::Footprint`), the part's local mesh bounds times the building's `scale`, centred and turned with the part's scene node (`FUN_1404d1e60`, half extents = size × 0.5); a building with no such part has no box, so it is never too close. Slopeless (workshop 1740462542) turns `affects footprint` off on the gates' and Storm houses' own parts and on for their doors' parts, so only the door's box is tested. Each box runs a PhysX box overlap (group mask 0xfffde40, up to 32 shapes, `FUN_1404d2f40`): a shape of an object of type 69 (**Observed**: the editor's `MAP_FEATURES` number) never blocks; on a building's floor group 9 shapes and floor shapes thinner than 20 and than the box is wide and long are passed; the rest pass the ghost's own test (vtable +0xd8: the base ghost passes only its own object, a wall ghost the walls it links to at its joints, a snapping ghost its snap host or the same record) or fail. Then the box against every other queued ghost's boxes (`FUN_1404d48f0`, any meeting fails). A farm (`FarmBuilding`) none of whose parts, its doors' included, has an `xml collision` (`FUN_1400f66e0`) gets one static box among those shapes (slot 64 `FUN_1400e8ef0`, `FUN_1400dfb80`; group 23 + its floor): its plants' bounds in its own frame, grown 10 (`DAT_14167fad4`) sideways and upwards, not downwards (**Observed**, decompile). So a ghost is too close to a farm site or a farm, though neither has collision (**Verified** in the original 1.0.65 with the Kenshi harness, a player outpost on open desert: a Cactus Farm S ghost over a confirmed Cactus Farm S site and over the same farm completed, fully and partly over it, and over another queued one, is refused; beside them it stands). Meitou (`PlacementCheck.HullBlock`, `FootprintBoxes`, `FootprintBox`): on the terrain or snapped to a building's outside, those boxes (from the same parts as the vertical margins) against the collision triangles of the level buildings and sites round it and against each solid shape (box, capsule, convex) holding a box's centre, against the plant boxes of the sites and level buildings that are farms without collision (`FarmPlantBoxes`, the plants laid out as their crops are drawn, `PlacementCheck.PlantBlocks`) and against the queued ghosts' boxes, also for a ghost without collision of its own (a farm, #1732); a building under the ghost's centre there (`CentreBlock`, an engine stand-in for the cursor ray the original places the ghost with) is one whose collision the ghost's upright centre line meets, so a ghost on the ground inside a gate's hull but clear of its collision stands. On a building's floor Meitou tests the queued ghosts' boxes in 3D too, so a ceiling lamp and a bench below it may be queued in either order (#1809), but overlaps footprints in 2D against the sites, the level buildings and a queued ghost when either has no boxes (its part bounds not loaded yet), leaving out the sites and ghosts on another floor of the building the ghost stands in; there another building whose footprint overlaps blocks only when one of its collision triangles cuts the ghost's prism (`PlacementCheck.Reaches`, `BuildingFootprint.Triangles`; #1297: Forgotten Buildings' citadel ramp, a building of its own at the citadel's origin, has a convex hull over the whole floor its ramp runs round). Inside a building, the footprint must lie in its convex indoor hull, and its prism (2 over the floor, which on a sloping floor is its highest point under the footprint, at most 5 above the origin, to 2 under its top) must not reach more than 1 into that building's own collision (walls, floors, roofs; `FootprintPrism`): the hull takes in the walls, so a footprint inside it could stand in a Storm house's sloped wall; from 12 over the floor up, nor more than 1 into the building's drawn roofs and ceilings (its parts' render-mesh triangles within 40° of level, `RoofCover`), as some parts lack that collision (Swamp House upper storey: collision for its floor only, so a wind generator went up through the roof) |
| "There are characters in the way." | an object in a node box is rejected by `FUN_1407d1440` (**Observed**). Meitou (`PlacementCheck.CharacterBlock`): a living, uncarried character within 2.5 of the footprint in 2D whose height (feet to 19 over them) meets the ghost's, from its floor to its top, so one on the floor below or above is not in the way |
| "The building blocks another building use nodes." | the footprint covers another building's usage node |
| "The building has one or more parts on invalid ground." | a BUILDING_PART with `ground type` LAND has its node centre below y = 98 (water level, **Observed**) |
| "Invalid placing floor number. ..." | inside a building above floor 0 a node overlaps floor collision; or a ceiling ghost finds no ceiling |
| "Ground needs to be more level." | vertical margins or slope (below) |

- **Towns** (`FUN_140926d50`, `FUN_140926eb0`): radius = `town radius mult` x base (town 2500, village 937.5, ruins
  875, point of interest 437.5, others 1250; a player town its reassessed `override`, 2500 while that is at most 1).
  **Verified** (`FUN_1404dba40`, its call arguments from the disassembly; `FUN_140927f10`, `FUN_140928890`, `FUN_140926d50`,
  constants read from the binary): the ghost's town T is the nearest by centre of every town but type 8 `NEST_MARKER`
  (type filter 10, no faction filter), the player's outposts included. The ghost is near T when within 2.5 x its radius
  (1 x when T is ruins or a point of interest) or within 2000 of its centre. Then the nearest town by centre whose radius
  holds the ghost (`FUN_140928890` with its player filter on: not a nest marker, not a nest, no player faction owning it;
  none gives `NO_TOWN`) becomes T when the ghost lies within 0.9 x its radius (0.6 x when the first T was ruins or a
  point of interest). The ghost is blocked when it was near and T is not owned by a player faction; a building that does
  not create a player town only when it also stands within 1 x T's radius. So a ghost nearer an outpost's centre than any
  other town's is never blocked, however close a large town is (#1550: an outpost about 4900 from The Hub and Rebel Base,
  inside the Hub's 6250). Type 10 null towns have radius 0 (type 8 too), so they block only a `creates player town`
  building, within 2000.
  No town blocks an `is interior furniture` or `is node` ghost (ghost `+0x109`) whose footprint nodes all stand in one
  building it may be built in (ghost `+0x8b`): `FUN_1404dba40` clears the town, so furniture goes into a bought town house.
  Meitou (`PlacementRules.TownBlock`): the level's towns and the outposts made in play (an outpost of another faction counts
  as type 1, the template's); its containing-town lookup reads every town, the original's only those its zone grid lists in
  the 3 x 3 zones round the ghost.
- **Clans** (Meitou, `PlacementRules.ClanBlockRadius` and `Nearest`). New placements and building moves check active player-built
  outposts separately from level towns. Strictly inside one or more outposts, the nearest containing centre decides access
  (first in town order on ties). Own and [permitted allied](../simulation.md#coalitions-and-n-to-n-wars) territory takes precedence over exterior
  buffers. Outside all outposts, every other clan's outpost blocks a `creates player town` building within
  `max(2000, radius + 1.5 × min(radius, 1250))` of its centre. This keeps the initial 3125-unit limit and caps the extra clearance
  at 187.5 m. Other buildings stop at the actual radius. An inaccessible clan outpost cannot mask a level town. Placed town twins
  keep the level rules. Furniture and nodes in an allowed building keep their exemption.
- **Building in a building** (**Verified** by decompile, `FUN_1404d69c0`): every footprint node must stand in the same
  building, and that building's owner (Building slot `+0x58`; none means the FACTION `nofac`, "No Faction") is a player
  faction (`+0x250`), or the ghost is not `creates player town` and the building is destroyed (slot `+0x330`, `+0x1a1`,
  the save's `destroyed`) or its owner faction is `not real` (`+0x1d0`, set from the record in `FUN_1407fe270`; `nofac`
  is, so ownerless buildings qualify). Else the ghost is refused, with "Can't place in a building you don't own." when a
  town also blocks (Meitou shows the same). Meitou: `PlacementRules.MayBuildIn`. Multiplayer (Meitou): a building another player's faction owns
  (its site, or a town house it bought, was given or took over) refuses every other faction's ghost with the same text, ruin or not; the host
  refuses such a parent in `PlaceBuildings` and `MoveBuilding` too (`ConstructionSystem.ForeignParent`).
  Engine (Meitou): a house (a building with an `interior` list that is no piece of a wall line, `PlacementRules.IsHouse`) is refused on the floor,
  roof or snap node of any other building, "Can't build a house on another building." (`HouseOnBuilding`), so every house is a property of its
  own ([property transfer](../simulation.md#property-transfer)); furniture, nodes and other buildings keep the rules above.
  The building holding a node is the one whose interior trigger holds it (`FUN_1409b2ba0`), which a ruin keeps, so furniture goes into
  a ruin (**Verified** in the original: a Camp Bed on the floor of the ruined Y-House of the Ruined Holy Outpost is placed and the town's
  panel opens, where one on open ground by the town's centre is refused "Can't build too close to another town."; the quicksave then
  holds the bed with `is inside building` true and the Y-House's handle as its `isInsideBuilding`, and the Y-House, saved `destroyed`,
  names the bed in `internalbuildings-0`). Meitou: the ghost's building is the one whose floor it stands on (`IObjectSpace.FloorHit`),
  ruins included on their destroyed collision (`ZoneObjects.Ruins`, no room of the interior view).
- **Outposts** (**Verified**, `FUN_1404d6d90` per queued ghost on Confirm, then `FUN_1404db180`): a ghost in or on a
  building takes that building's town when it is within 5000 (X/Z) of the ghost, so furniture in a bought town house
  joins that town and never makes an outpost (Meitou: none, `BuildSite.Town` names player towns only; the parent instance id is unique only per
  zone ([zones](../formats/zones.md)), so the level building of that id nearest the ghost is meant; a level building
  of no town, such as a wilderness ruin, goes on to the rules below); else the nearest town of the player faction within 5000 (X/Z); else the town of
  the nearest player building within 2500 (the decompile adds an X/Z > 10000 test there that looks unreachable,
  **Observed**); else a `creates player town` building that is not a wall makes an outpost at its position
  (the ghost node's position plus `Aabb::getSize` of the ghost's bounds, the full X, Y and Z extent, **Verified** `FUN_1404d6d90`; Meitou: `PlannedBuilding.BoundsSize`, the merge of the ghost parts' mesh bounds in their own space, from `PlayerInterface.GhostBoundsSize`), and every player building whose town is a player town or none
  and whose nearest town of any faction within 8000 is the new one moves into it. Walls (`links together`, ghost class
  `PreviewBuilding_Wall`) never make one there; after the pass, queued walls still without a town take the last player
  town among the queue's ghosts, else the nearest town of any faction within 16000 of their mean position, else a new
  outpost there. A global flag (`DAT_142134690+0x298`) skips all of this.
- **The outpost** (**Verified**, `FUN_140934e10`): a `Town` made from the TOWN `player_town_template` (base data: name
  "Your Outpost", type 1, `town radius mult` 1, no faction), owned by the player faction, named "Your Outpost",
  `public` false, `plevel` 0, `discovered` and `explored` (+0x180/+0x181, KenshiLib 1ce4a16 `TownBase`), added to the player-town list (town manager +0x68) that the save writes
  ([player outposts](../formats/save.md#player-outposts)). On load (`FUN_14092ae80`) a player-faction town whose centre lies strictly inside the
  radius of its nearest other player-owned, non-nest town is removed (the one reached first in list order; its buildings keep their `town` handle,
  become unassigned if that handle no longer resolves) with "Player town '<a>' withing boundaries of <b>" ([rule](../formats/save.md#importing-a-game-savemanagerimportgame-fun_140378a30)).
  No residents: the template lists none, and the resident pick (`Town::chooseResidents` `FUN_1409370d0`, from the building
  `default resident` / `residents override`) runs from `ZoneManager::loadPhase2` (`FUN_140a0e760`) only for towns whose faction
  lacks the player flag (FACTION `+0x250`) (**Verified** by decompile and its only caller). The bar squads (`FUN_1409fcd20`, called from the
  zone load `FUN_1409fdbd0`) have no such test (**Verified**, decompile). Meitou: `PopulationData.ResidentAdmit` gives a town of the player's
  faction no residents and no default resident, for the squads and for every housing that lays its homes out; its bar squads are made.
- **Town at materialization** (**Verified**, Steam/GOG 1.0.68: placement commit `FUN_1404d72a0`, building creation
  `FUN_14057cc70`, zone load `FUN_1409ffad0`, containment lookup `FUN_140928890`): the 5000-unit ghost lookup
  and wall pass above propose a town (`param_4`). In `FUN_14057cc70`, the radius check that logs
  `"Import warning: Building ... outside range of town town ..."` and rejects a player town outside its current
  radius is gated on `ZoneMapContent+0xa8` (set when a zone has no saved `.zone` file yet, was imported, or was
  repopulated by a town override). When `+0xa8` is 0 (a loaded saved zone), a proposed town is kept regardless of
  its current radius so the subsequent reassessment expands the outpost; only when no town was proposed (`param_4`
  null, e.g. a non-`creates player town` building outside the 5000/2500 ranges) does creation fall back to
  `FUN_140928890`, choosing the nearest containing non-nest town of any owner or the live `NO_TOWN` object. Its
  fixed handle is `(TYPE=13, C=511, CS=-1064864767, I=0, S=0)` (**Verified**, GOG `TownNull` constructor
  `0x140934720`, decompile `FUN_140934fe0`, and the zero initial slot/serial from `RootObjectBase`; **Observed**
  in the original's saved Wind Generator II `1099-zone28.30-INGAME`). NO_TOWN contributes to no outpost radius or
  power frame.
  Meitou: `ConstructionSystem` keeps any proposed player town (allowing bases to extend without requiring a save
  and reload of a fresh zone); only a placement with no proposed town compares the placing faction's own outposts
  and non-nest `PopulationData.Sites` by distance within their radii (never joining another human faction's outpost).
  Level towns keep `Town = 0`, `ForeignTown = null`, `InNoTown = false`, using the existing nearest-town power
  fallback. Only no containing town records `Hand.NoTown` with `InNoTown`; furniture inherits its placed parent's
  town state. On refit (`TownRefit`), explicit town members (sold plots included) and same-owner dangling-handle
  sites count toward the outpost; another faction's townless site never expands it.
  Meitou saves (CAMERA `meitou seed`) from before the #1522 fix carry NO_TOWN for buildings placed beyond their outpost's radius of the time,
  so those walls and gates were in no gate set or radius and raids aimed inside them (#1589). Loading a Meitou save gives each player
  NO_TOWN building the town its placement proposes today (the existing-outpost steps above; a wall also the nearest town within 16000 when
  that is an own outpost; furniture its parent's) and refits each outpost that took one in once its centre's navmesh is live
  (`NoTownRepair`). The original refits only on a placement or a dismantle; its saves are not touched.
- **Later adoption** (**Verified**, GOG founding path `0x1404d6730`, decompile `FUN_1404d6d90`): founding an
  outpost explicitly moves existing player buildings into it when their town is a player town or NO_TOWN and their
  nearest town of any faction within 8000 is the new one. An NPC-town building is excluded. Meitou clears the old
  foreign handle and NO_TOWN flag when adopting. Merely extending a town's radius over a NO_TOWN building does
  not adopt it: refit finds members by their existing resolved town, not by containment (`FUN_1405488f0`,
  `FUN_1409fb880`, `FUN_1400f6c20`); its live NO_TOWN handle keeps resolving to NO_TOWN. Reassessment for a
  last-placed NO_TOWN building does nothing (`TownNull` slot 77 `FUN_1409510d0` returns null;
  `FUN_14054d080` requires a town).
- **Unresolved building towns** (**Verified**, `FUN_140555650`, `FUN_1402a14b0` / `FUN_1402a1750`,
  `FUN_1406bd000`, `FUN_1400f6c20`, `FUN_1409f9100`): a null or truly dangling handle (such as a removed
  outpost) resolves to the nearest non-nest town, any owner and no distance cap, for refit, emptiness,
  reassessment and power. A live level-town or NO_TOWN handle keeps that membership instead. Meitou preserves
  it through `BuildSite.ForeignTown`, with `InNoTown` for NO_TOWN; `TownLookup.KeyOf` excludes it from player
  refits and `ProductionSystem.PowerTown` excludes NO_TOWN from grids. The original writes a null handle for
  furniture in a player's house and for turrets mounted on a building (218 of the 362 pieces of one base,
  **Observed**); their town is their root building's, so a reader asks `TownLookup.MemberKey` (membership) or
  `KeyOf` (with the nearest-town fallback, from the root), never `BuildSite.Town` alone. `BuildingSave` recognizes the canonical
  NO_TOWN handle even in a new save with no faction-less building carrying it, and writes it back unchanged.
  A loaded null/dangling handle keeps `Town=0` and the nearest-town fallback; it remains distinct from a new
  townless placement. **Observed**, original save and dismantle result: excluding generator 1099 reproduces
  Goonrock's saved radius 2545.56 exactly; counting it gives 2758.76.

  **Research** (**Observed**, `FUN_14029be00` / `FUN_14029b8d0`; faction accessor `FUN_140594640` verified from executable bytes): bench level and operated progress require a player-owned bench, not a resolved town. Meitou likewise permits completed player benches in NPC houses and with missing town handles. No unresolved-town flag is needed.

  **Power** (**Verified**, `FUN_14092d850`): the power manager advances frames from the registered town list; `NO_TOWN` is not a frame. **Observed** (`FUN_140299370`, `FUN_140296940`): the sound-emitter power query answers powered when the machine's resolved power town is null. **Observed** (`FUN_140296940`, `FUN_1409f9180`, `FUN_140927f10`, `FUN_1402973f0`, `FUN_14092da80`, `FUN_140296e00`): the machine's power town is its building's town handle when that is a town; otherwise the NEAREST non-nest town by horizontal distance, whatever its owner and with no distance cap (so a machine of a bought NPC-town house uses that town's frame). Only with no town at all is it never registered: its stored power stays 0 and a machine that draws power has satisfaction 0 (one that draws nothing counts as 1). Meitou: a machine whose building has no town number resolves to the nearest player town or placed non-nest town of the level data (`PopulationData.Sites`, nest types excluded here; a tie goes to a player town) and shares that town's grid (`ProductionSystem.PowerTown`), a site the level editor placed as a level town's ([Town Owned](level-editor.md)) that town's; an NPC town gets a frame of its own among Meitou's grids, holding the machines that resolve to it (Meitou builds machines for player buildings, and for the generators, batteries and goods-less consumers the level editor placed as the town's, `ProductionSystem.GetsMachine`) plus the generation of the generators placed in that town's level data (`ProductionSystem.NpcGeneration`, [NPC generator state](#npc-generator-state): saved switch and construction health, unlimited NPC fuel output, wind scaled by its rotor), so a machine there with no running generator gets no power. **Observed** (`FUN_14092d850`, `vfunc 0x270` is the nest test): the original runs a frame for every non-nest town, NPC towns included, with the output of every generator registered to it (`FUN_1402973f0` registers by the building's town, whatever its owner); **Verified** (base data, scratch probe): 170 generator placements, all `power on`, all with a town handle, 123 wind generators and 47 fuel generators with an empty tank (`consumption amount-0` 0), no batteries, no rain collectors; 72 of 261 towns have a generator, 53 a wind generator. **Observed** (decompile): every object an interior or exterior layout places is a building of its own and joins its power town as any other: completion (slot 72 `FUN_140562340`) calls slot 99 (`FUN_1402973f0`, the only writer of the power-on byte +0x3b5), `Building::createPhysical` (`FUN_1405609e0`) completes a building whose target +0x188 is at most 0.01, save import completes a non-player one ([save import](#construction-tick)), and the power town climbs to the root object, so a house's furniture draws on the house's town. **Verified** (Kenshi harness, an unmodded save at day 9 19:04): Waystation's bar (an L-House) Ceiling Lamp, a layout object, reads Efficiency 68%, a share of a short frame (unregistered it would read 0%). Meitou: `TownBuilding.LayoutBuildings` lists them and `NpcDraws` counts each consumer among them (an interior's light all day, slot 164); a house's bed and seat spots (`<house>@bed<k>`, `@seat<i>`) read their record from the fixtures. A level building no town takes keeps no handle ([town membership](../formats/zones.md#town-membership)), so it draws on the nearest non-nest town's frame, a player town's included (`TownBuildings.Townless`, `ProductionSystem.TownlessGrid`; base data: 13 such placements draw power, 7 with a functionality: Spotlights and mounted turrets); each such pseudo consumer takes its place in the frame's order and, with `gets battery` (+0x3b4, which the UseableStuff constructor `FUN_1402a0900` sets to 1 and only a saved zone's or the player's building loads from its state, a missing key false), its share of the batteries when left short (**Observed** decompile; Meitou `ProductionSystem.Share`, a layout object keeping the constructor's 1); a panel reads the grant the last tick gave it, a house's bed or seat spot that of a layout object of its draw on the frame; base data: 3536 such consumers drawing 8068 in 141 towns, against 3042 for the level buildings themselves (scratch probe). **Observed** (round-4 parity, `FUN_1402a1750`, `FUN_14092cd60`): a level building registers through its saved state, so an NPC town's turrets, searchlights, spotlights, wells, mines and refineries (base data: draws 3 to 40 against a Wind Generator II's 100) are consumers of the same water-filling frame. Meitou: `ProductionSystem.NpcDraws` adds one pseudo consumer per standing level building of that town whose functionality has a negative `power output` (a light only outside daytime; houses and stalls have no functionality and are left out), so the player's machine gets what the NPC loads leave (wind 100, three turrets at 5 and a mine at 40: a machine drawing 50 gets 45); generator state follows the rules below. No town in the world gives satisfaction 0 for a power-drawing machine.
- **Centre, radius and placement-time merge** (**Verified**, `Town::reassessTownPosition` `FUN_1405488f0`, read from the disassembly of the Steam and the GOG 1.0.68 `kenshi_*x64.exe`: the instructions are identical
  and the constants agree; the Ghidra text is wrong at the division, so build nothing from it; via `TownList::reassessTownPositions` `FUN_14054d080`; called on placement commit `FUN_1404d72a0`, dismantle `FUN_1402a2860` /
  `FUN_14054fea0` and town merge `FUN_140931840`). Only for a town of the player faction. The buildings of a town are those whose root object's town handle resolves to it, else the NEAREST non-nest town by
  horizontal distance (`FUN_1400f6c20`; so a building left with a dangling handle by a load that removed an overlapping outpost belongs to the nearest town and is counted at the next refit). The building
  function keys are the constructors' ([function key](#classes-and-functions): house with an interior 19, wall gate 21, wall piece 20, others their functionality's `function`, plain 18). The centre (+0x48) is
  `(4 x sum of the marker positions of the houses (19) and gates (21) + 1 x sum of the top-level REFINERY (4) buildings that are not foliage) / (4 nA + nB)`, X and Z (the move, slot 32 `FUN_140933b90`, sets the town's Y to the terrain height; **Observed**, round-4 parity); with no such building
  nothing changes (no centre, no radius; the town is removed only when it has no building at all). It is then put on the closest navmesh point within a 500 box (doors and water excluded) and
  **keeps its old position when none is found**. The radius (+0x51c) is the farthest building's X/Z distance from the new position + 200 over every building that is not a wall piece (gates, doors, storage, turrets
  and children count; wall pieces never do), from 1250, clamped to [1000, 20000]. `Town::getRadius` (`FUN_140926eb0`) returns +0x51c for a player town (2500 while it is at most 1), and `type`-based radii
  (table above) otherwise; campaigns' arrival and in-town tests (`FUN_140926d50`) use it. So the first building's spot stops being the centre as the base grows. Not modelled: the marker position of a building
  with two or more entrances (nearest to the old centre; Meitou uses the site position), the ray down onto a wall piece that moves the centre to that wall (**Observed**, rare), and
  the zone set the finder searches. Meitou: `TownRefit` (`ConstructionSystem.ReassessTown`, `TownLookup`, `WalkableSpots.Closest`; the walkability is 2D, ring search with 8-unit spacing). Loading does not reassess at all
  (the saved centre and radius stay as saved; **Verified**: `loadGame` only normalises overlaps, `FUN_14092ae80`; Meitou also takes out an outpost that a save of its own left without a building, `TownRefit.RemoveEmpty`, engine choice, #4840). **Verified** (`FUN_14054d080`, `FUN_140931840`, `FUN_140927060`, `FUN_14092b3c0`): the touched town
  is refitted, then every other player-faction town (an empty one is removed; Meitou: with several human factions, only the touched town's or building's owner's), then the first overlapping player-faction town in list order is merged, using `distance² < (radiusA + radiusB)²`; there is no early exit
  when the touched town has no centre building (Meitou: the merge scan is skipped only when the touched town was removed). A building whose town is not a player
  outpost (a level town) still triggers the other-town refit. The larger-radius town survives (ties keep the reassessed town), the other town's buildings move to it, and the other town is removed. The survivor is reassessed again, allowing chained merges. Not modelled:
  the other-town refit covers only towns with a loaded zone in the original, and a batch placement scans for merges once, for the last building's town (Meitou `ConstructionSystem.PlaceAll` does the same); a placed town of the player's faction is refitted too, in Meitou its radius only ([player-faction towns](factions-squads-towns.md#player-faction-towns)).
  **Original's own result** (**Observed**, GOG 1.0.68, one of the owner's games, after it dismantled Goonrock's Animal Feeder and saved): both outposts were refitted (Drycoom too, untouched): Goonrock (-17121.15, -9089.42) radius 2545.56, Drycoom (82078.01, -77670.35) radius 2846.43; the radius rule reproduces both exactly at those centres (Goonrock only without the NO_TOWN generator 1099, see Unresolved building towns). Meitou on open ground gives the formula centres, Goonrock (-17103.31, -9099.17) radius 2529.42 and Drycoom (82069.34, -77698.09) radius 2869.47, so the centres differ by 20.3 and 29.1 units and the radii follow (-16.1, +23.0); with a real navmesh Goonrock's snap adds 80 units (63.5 off). **Tested and not the cause** (round 5): the weights and sets (no weighting of any building class reproduces either centre), the marker position (the 4 + 5 buildings have no use node or position-marker part; use nodes of a refinery move the centre 5 units the wrong way), null-handle refineries (the two near Drycoom stand inside the Snailhouse, so are no members), the cell window of the finder (all members lie within one cell of the old centre), the ray onto a wall (no wall piece lies at either centre; a wall's marker is its origin), a pure closest-point snap on the original's `navtiles` (Goonrock's nearest face is 74 units away at (-17153, -9045), the original's centre 54 units from any face; Drycoom's C0 is on a face). Drycoom's original centre lies 19.3 units off the line of the gate's connector and 8 units from C0, which stands 8 units from that wall line, so the original probably moved C0 out of a wider footprint cut than Meitou's thin wall carve (Meitou's mesh shows C0 walkable); Goonrock's C0 stands in a large unwalkable area of Meitou's walkability but 54 units from any face of the original's tiles. Test: `OriginalTownRefitTests` (Slow, needs the install and a saved game of the two outposts).
  **Round 6** (**Observed**, same GOG 1.0.68 save, the Drycoom Longhouse dismantled and saved; reproduced by `OriginalTownRefitTests`): the original refitted Drycoom to (82004.72, -77760.71) radius 2907.50, and the formula gives (82004.48, -77759.97) with the radius inside 1 unit, so the **sets, weights (4 for the Watchtower, Snailhouse and gate) and building origins are exact**; the earlier 20 to 30 unit gaps are therefore the navmesh snap, not the formula. That centre lies on the +x side of the gate (local 55, 43), outside the gate's footprint; with the Longhouse the formula centre (82069.34, -77698.09) is local (-33, 56) of the gate and the original's (82078.01, -77670.35) local (-61, 45), 27 units further out along the gate's -x side: the original moved the centre out of the gate's footprint, so its runtime navmesh carries a cut of about 60 units half width there that Meitou's thin carve lacks. A load and save alone does **not** refit: a game loaded and saved without a change keeps both old centres (Goonrock (-16713.25, -9280.78), Drycoom (82029.61, -77481.41)); only a dismantle (the original's refit of every town) moves them. **Verified** in the exe (`FUN_1405488f0`): after the weighted mean (houses and gates x4 plus top-level refinery-function buildings, divided by 4 times their count plus the refinery count) the centre goes through a ray straight down from 1000 units above it (mask 0x204) and, only when the ray hits a building, is replaced by that building's marker; then a Havok closest point on the navmesh with a box of 500 (second extent 20, the filter ignores doors and water) sets the town position. A wall or gate building's marker (`WallBuilding`, `FUN_140562260`) is its origin moved by (-90, 0, half its link length x scale) in its own frame, not the origin; it matters only for the ray hit, no wall lay under either formula centre. **Round 8** (**Verified** decode of the snap, `FUN_1403a2fa0` / `FUN_1403a2300`, parity round 7; **Observed** residuals on the original's own saved tiles): the snap has two steps. Step 1 is the 3D closest point from the centre, whose height is the weighted mean of the members' world Y with the same weights as X and Z (cube of half size 500, door and water faces skipped). Step 2 searches boxes of 20, 40 and 80 units horizontally, always +-20 vertically, for the point nearest step 1's that stays 20 units clear of the boundary of the faces in the box; the first box with a point wins, else step 1's point stays. Meitou: `RefitSnap` over `IWalkability.SurfaceFaces` (the navmesh's kept faces; a stand-in without faces falls back to the old 2D `WalkableSpots.Closest`). Engine choice: step 2 uses plain distance to the mesh's open edges on a 0.25-unit grid, not the original's convex hulls of boundary loops grown by 20 with 8 segments per corner. The town keeps the terrain height as its Y. On that game's saved tiles (`zone/tile49.15.hkt`, `tile28.30.hkt`, the tiles the original regenerated with the buildings in them; test `Refitting_on_the_originals_saved_tiles_snaps_the_centres_to_within_the_known_residuals`): Drycoom with 4 buildings is 1.39 off the original's centre (formula alone 29.06; step 2 moves it 22.5 inward), Drycoom with 3 buildings 2.01 off (formula alone 0.78: the 3D step slides it 2.2 down the slope because the members' mean height lies 15.6 above the face), Goonrock 9.90 off (formula alone 20.3; the face's slope direction differs from the original's shift by about 25 degrees at every height tried, so the residual is the tile under it or the centre height). Meitou's own game does not read the save's tiles: its mesh at a player town is built from the shipped terrain plus the placed buildings' collision (`NavRuntimeBuildings`) and, since round 10, without the `avoid towns` foliage the player's towns keep away ([foliage](../formats/foliage.md) "Towns"; the shipped Goonrock hole was three such boulders), which round 11 compared with the saved tile, see [pathfinding](pathfinding.md#refit-snap). **Round 11** (**Observed**, live on Meitou's own mesh after dismantling Goonrock's Animal Feeder, GOG data): the 3D step must follow each navmesh polygon's real surface, not the plane through its corners (a polygon spans slopes its corner heights do not follow; the live mesh was up to 30 units off the saved tile's heights, which slid Goonrock's step 1 by 15 units); the original's terrain mesh is cut from every second height sample (36 units). Goonrock (-17110.45, -9087.41) r 2534.68 is 10.89 off the original's (22.55 before; offline on the saved tile 9.90), Drycoom with 4 buildings (82077.94, -77669.04) r 2845.17 is 1.31 off (0.88 before), Drycoom with 3 buildings (Longhouse dismantled; 82004.88, -77760.00) r 2906.87 is 0.73 off (2.75 in round 8). The remaining Goonrock gap is what the offline run on the original's own tile leaves.
  **Saves lose buildings the clean data cannot build** (**Observed**, same save before and after the original's load and save, 2026-11-12): 474 player sites before, 380 after = the dismantled Feeder, 156 sites of mods the clean GOG data lacks (Mindoors, Short Wall Ramp, ...; Meitou skips an unknown record too) and 93 furniture items of known records standing inside two houses of the `Flipped Buildings` mod (an unknown record): the original builds no interior for a missing parent, so the children vanish. Meitou keeps those children as orphans; not changed (only a missing mod causes it).
  **Verified** (`FUN_14054d080`, `FUN_1402a2860`, `FUN_14054fea0`): the placement/dismantle reassessment removes a player town only when no eligible non-foliage buildings remain (`FUN_1405488f0`); load-time normalization does not apply this empty-town removal. Meitou checks every `BuildSite` of the town, including indoor/orphan sites; foliage resource nodes live outside that registry.
- **Ghost under the cursor** (**Verified**, `0x1404d5420`, `0x1404d3cd0`): the ghost's bounds centre, not its origin, follows the cursor. Its
  bounds are the merge of its entities' `getLocalAabb` times `scale`; their centre with Y cleared is kept (ghost `+0xc4`), and the position
  update puts the origin at cursor point - (yaw-only turn x centre), then calls slot 21. A ramp, whose mesh lies in its wall's space
  ([snapping](#snapping-to-a-building)), thus sits under the cursor rather than 100 units beside it. Meitou: `BuildMode.GhostCentre`; walls
  (`PreviewBuilding_Wall`) keep their own placement.
  The cursor ray (`FUN_1404e27e0`, **Verified**, decompile) uses mask `0x88c244` (groups 2, 6, 9, 14, 15, 19, 23) OR one mask per viewed
  upper floor from `DAT_141dd7390` (floor 1 `0x01110400`: groups 10, 16, 20, 24; floor 2 `0x02220800`: 11, 17, 21, 25). That 19-22 are the
  furniture's groups is **Observed** (#1742: in the original a ghost over a finished table stands on its top). Meitou: `BuildMode.FurnitureStand`
  (the nearest finished site standing in a building whose collision the ray meets before the floor; the ghost keeps the floor under the hit).
- **Slope** (slot 31 `FUN_1404daa20`): ground normal from four rays at the rotated bounding-box corners (outdoors) or
  one ray (indoors); slope = angle from vertical, compared with `max slope` in degrees. With `match slope` (forced for
  `is interior furniture` and `is node`, also when the item may stand outside: **Verified**, `FUN_1404debc0` sets ghost `+0x9d`;
  Meitou `BuildingBuildData.GhostMatchesSlope`, #2014: UWE's Survival Tent) the ghost tilts to the ground and a slope over the limit fails; without it the tilt is
  blended by the player tilt factor and clamped, never failing. Also fails (`FUN_1404d5420`) when the cursor's hit has an object (any game
  object, a building's own floor too) and the angle between a vector turned by that object's orientation and the hit's vector is more than 5
  deg (`DAT_141685340`), for a ghost with at least one footprint group (ghost `+0x38` is the count of its `lektor<PreviewBuilding::Footprint>`
  at `+0x30`, constructor `FUN_1404debc0`): **Verified**, decompile; that the two vectors are the object's up and the face normal is
  **Observed** (the decompile drops their loads). A hit without an object (the terrain) fails on normal.y < 0.2. Meitou: `PlacementCheck.LeansOffObject`, on furniture only.
  The slope block is wrapped in a call to vtable slot 3, which returns false for `PreviewBuilding`, `_Wall`, `_Resource` and `_Ceiling` (`FUN_14042de80`; only `_Snapping` overrides it with `FUN_1404fe140`, which returns 1, so a snapping ghost, every turret included, is never tilted to the ground nor failed by a slope: **Verified**, decompile), so it runs for an indoor ghost too (**Verified**, `vtables.txt`): one ray from 10 above the origin straight down against the viewed floors' collision, its hit normal (up if none) against `max slope`; the indoor ghost's forced `match slope` makes an over-steep floor (a stair) fail it (NotLevel). Meitou: `FloorSurfaces.NormalBelow` (a ray 10 above the origin straight down on the floors up to the viewed one, the nearest upward-facing triangle's normal) in `GhostFloor.Normal`, and `PlacementCheck` fails NotLevel when its angle from vertical exceeds `max slope` (> 0).
- **Vertical margins** (**Verified**, `FUN_1404d9c00`, `FUN_1404d21e0`, `FUN_1404d23c0`, `FUN_1404d9530`, `FUN_1404d2080`, `FUN_1404d1680`
  and the frame update `FUN_1404dba40`; Meitou: `PlacementCheck.Margins`, `Settle`):
  - **Groups and nodes.** One group per BUILDING_PART with `affects footprint` (`FUN_1407e5f80`); its `above ground` bool picks
    the side. Its nodes are the four corners (X, Z) of the part's mesh bounds box, times the building's `scale`, at height
    `footprint vertical` x scale. A node's world place = the ghost's turn x (node + the part's scene-node position) + the ghost's
    position (the ghost's tilt is in the turn). Wall ghosts (`PreviewBuilding_Wall`, own slots) add intermediate points along
    long LAND parts and are not measured here.
  - **Ground** under a node (`FUN_1404d2080`): the terrain height there, never below 100 (`FUN_1409b2a40`). A ray hit counts only
    when its object type is 0xe (the terrain, **Observed**: `FUN_1404d5420` resets the lift when the cursor hits any other type);
    anything else falls back to the terrain height, so buildings never count as ground.
  - **Margins.** Per node: ground - node height for a group not above ground, node height - ground for one that is; a group's
    value is the minimum over its nodes, and the ghost's `+0x84` ("up": how far it may still rise) is the minimum over the
    not-above groups, `+0x80` ("down": how far it may sink) over the above groups, both starting at 1e8.
  - **Tolerance.** `vertical position tolerance` T (BUILDING float) when |T| > 0: with no above-ground group, the first group is
    measured again with its nodes moved up by T x scale (the building's turn applied, **Observed**: the decompile computes
    the turned offset but its use is unclear) and node - ground, folded into "down"; with only above-ground groups, moved down
    by |T| x scale and ground - node, folded into "up".
  - **Frame nudge** (`FUN_1404d1680`, added to the lift and to the margins in `FUN_1404dba40`, before the validity test): outdoors
    with down + up < 0 the ghost centres, lift += (up - down) / 2; else a negative down raises it by -down, a negative up lowers it by |up|. `is interior furniture` / `is node` ghosts
    (that may also stand outside) are instead pulled to lift 0: step = min(-lift, up - 0.01), then clamped to -down. So the margin
    failure outdoors is "down + up < 0" ("Ground needs to be more level.", `FUN_1404d1640`), and buildings sink into slopes
    by themselves. The margins are skipped for interior-only furniture, inside a building (`FUN_14042def0`), and when
    `PreviewBuilding +0x48` is set (never seen set outside the build-mode object).
  - **Lift off the terrain** (`FUN_1404d5420`): the lift is zeroed each frame the cursor's ray meets anything but the terrain (0xe) or type 2,
    so the depth a ghost settled to on the ground never follows it onto a floor. Meitou (`BuildMode.PlaceGhost`): zeroed when the
    ghost comes onto a floor or a raised walkway from anything else; from there the height keys lift it (engine choice).
  - **Not modelled:** ghosts on a building's floor (Meitou takes the floor as level, the original measures against the terrain
    under them), parts nested under another part (the node position is the whole chain's, the
    original's the part's own scene node), and a mesh whose bounds file is missing (the part is left out).
  - **Observed** (base-game `data/buildings/windmill/windmill03.mesh`, fast versus full reader): the fast bounds walk fails for the
    windmill base although the structural mesh reader returns its bounds. `BuildingFootprints.PartBounds` falls back to that reader;
    omitting the base leaves only above-ground rotor groups and incorrectly sinks the ghost by roughly 300 units.
- **Indoors** (`FUN_1404d69c0`, flags read in `FUN_1404debc0`): an `is interior furniture` or `is node` building
  is valid with all node points in one player-owned building; otherwise only if it is `is exterior furniture` or
  `is node` (**Verified** by code). So interior-only furniture must be inside, while interior+exterior items (Campfire,
  Camp Bed, storage boxes, fish racks) go either way. Without `is interior furniture`
  the check passes. `ceiling placement` uses the ceiling ghost: `PreviewBuilding_Ceiling` (vtable `1416e1b68`) overrides slots 4 (`FUN_1404fe0b0`, returns 1), 21 and 27. Slot 21 `FUN_1404d28a0` (**Verified**) is the position update: a ray from 5 above the cursor point (`DAT_141685340`) pointing UP, collision mask `0x8071c00` (groups 10, 11, 12, 16, 17, 18, 27: upper floors, their stairs, unwalkable roofs), result initialised to -99; on a hit the ghost's y = hit y - 1 (`DAT_14167c308`) and the hit object is kept (+0x130); on a miss y += 20 (`DAT_141683188`) and the valid-surface byte (+0x8a) is cleared. Slot 27 `FUN_1404fe0a0` compares an object with the kept hit. The ghost's floor (+0x98, which the made building stores as `floornum`) is not changed by slot 21: when not snapped to a node it is the floor of the collision group the cursor ray met (slot 10 `FUN_1404d5420` keeps the hit's group at +0x128; `FUN_1404d5130` / `FUN_1404d4240` give groups 10, 16, 20, 29 floor 1, 11, 17, 21, 30 floor 2, 12, 18, 22, 31 floor 3, any other 0, and pass it to slot 30, `FUN_1404d2770`), so a ceiling lamp is on the floor of the room it lights, not of the slab it hangs from (**Verified**, decompile). Meitou hangs the ghost 1 below the ceiling the room model finds (`Room.CeilingAbove`, `CeilingHang`), which approximates the ray (it does not apply the collision mask).
- **Resources** (`FUN_1404d9ea0`): `world resource mining` STONE/WATER/GROUND from a noise field; IRON/COPPER/CARBON
  need the biome's `resources` and a resource node within 1500, falling off from the node radius (>= 25) to 1500.
  Farms: fertility `1 - (1 - v) x fertility effect` (0 at or below `minimum fertility`), yield = biome
  dry/green/swamp weights x the farm's factors x fertility.
- **Resource popup** (**Observed**, `FUN_1404d9ea0`, each frame for a ghost with a `world resource mining`): a
  DatapanelGUI on the `Popup` layer above the ghost (its bounding-box corners projected, the highest y, kept on the
  screen). Rows (key, value): `<name>:` (`FUN_140a0c300`: Iron, Stone, Copper, Carbon, Water, Fertility) and
  `{1,num}%` of int(v x 100), v the value clamped to 0..1 (a farm: its fertility factor); a farm adds `Crop yield:`
  and `Environment:`. Values are coloured (1 - c, c, 0), c clamped to 0..1. Environment: `-` when `fertility effect`
  is 0, else of the coverages Green, Arid, Swamp (keys 1, 2, 3) the first largest, `, ` and the next equal one, or
  `Dead` when the largest is below 0.1, in the crop yield's colour. The ghost is valid only while v and the crop yield
  are >= 0.01. The popup's crop yield (`FUN_1400e40a0`, **Verified**) is a fixed constant when the farm's own `fertility effect` is 0, else the weighted biome coverages: it keys on the record's flag, not on slot 59 as the running farm does (`FarmBuilding`), and `PlacementRules.Readout` matches that.
- **Controls** (bindings `FUN_1403636c0`, applied in `FUN_1404d5420` x frame time): rotate +-80 deg/s, move up/down
  +-60 units/s (6 with the slow modifier; offset reset above 1000), tilt factor +-1/s in 0..1, default 0.2. Each step is capped
  by the margins (**Verified**, `FUN_1404d5420`): the up key moves by min(step, up margin) while the up margin is above 0 and
  otherwise the down key tests the same against the down margin; the margins are those of the previous frame, after the nudge.
  Meitou's mouse controls reuse these limits: Ctrl + vertical movement changes the terrain tilt factor (0.005 per pixel), Alt changes height
  (0.25 units per pixel), upward increases, and Shift gives one-tenth speed. Alt wins when both are held. Both modifier keys work; the pointer
  stays anchored over the held ghost, and camera orbit and highlighting give way there. With no ghost held, Ctrl and the tilt keys turn the piece
  the gizmo has selected, one that stands on the ground (`BuildGizmo`). Placement-rotation and gizmo drags keep their input;
  Meitou's precision toggle also slows mouse adjustment ([input](ui-input.md)).
- **Commit** (`FUN_1404d5130`, `FUN_1404db5a0`, `FUN_1404d72a0`): a click queues the ghost (position relative to the
  parent building, or height above terrain, and floor) and spawns a new ghost. The floor is the collision group the cursor ray met (ghost
  `+0x128`, kept by the position update `FUN_1404d5420` from the hit): groups 10, 16, 20 and 29 (`0x20110400`) give floor 1, 11, 17, 21 and 30
  (`0x40220800`) floor 2, 12, 18, 22 and 31 (`0x80441000`) floor 3, any other floor 0; a ghost whose byte `+0x48` is set keeps its stored
  `+0x98` instead (**Verified**, decompile of `FUN_1404d5130`, which hands it to slot 30 `FUN_1404d2770`, the `+0x98` store). So furniture
  placed on a floor the view shows is never stored above that floor. Meitou: the floor of the floor part the ghost's ray met
  (`FloorSurfaces.FloorMoveHit`, read in `BuildingSync.GhostFloorAlong`), not the floor a character standing there takes, which looks 10
  units up past hidden floors and stairs tops (#2610, **Observed** in a multiplayer server's save of 2026-12-17: three chests at the
  ground-floor height of a player Stationhouse at an outpost, stored as floor 1, could not be picked from the ground floor's view, where they
  are hidden, nor from floor 1's, where the upper slab covers them). Confirm assigns towns, then the factory
  `FUN_14057cc70` creates each building with its town, the player faction, rotation, parent building and floor. No
  terrain is flattened; outdoor buildings with `path mode` and `build threshold` 0 trigger a navmesh rebuild of their
  area (`FUN_1404d2c80` -> `FUN_1403a66c0`, **Observed**). That a new building starts at progress 0 with nothing
  delivered is **Observed** (the factory's complete flag is false).
- **Builders sent on Confirm** (**Verified**, `FUN_1404d72a0`'s tail: `FUN_1407f9e20(player, 0, 2, last building)`; 2 = Build, `FUN_14079b2d0`): after the
  loop, when a non-node building (`is node` clear, created by `FUN_14057cc70`) was made, every selected character gets the plain Build
  order on the LAST such building queued (one order per Confirm, not per ghost; the shift argument is 0, so Shift never makes it a job, and the
  queue is replaced as by a right click, `FUN_1405d20d0`). Any such building, furniture (camp bed) or full building alike; no "free character" or
  distance test. Meitou: `ConstructionSystem.OrderBuild` at the end of `PlaceBuildings`, on the last placed site's root (unlocked or town-blocked
  plans create nothing and are skipped); the bark and material fetch are those of a right-click order.
- **Pause** (**Verified**): entering build mode sets the world's requested pause without touching the speed
  (`FUN_1404e65e0` -> `FUN_140787d40(world, 1)`; paused = request or speed 0). Every exit clears it, so the game runs on
  at the speed the player had: Confirm (`FUN_1404db180`), the Esc handler (`FUN_14082b010` -> `FUN_1404d4320`, when
  `FUN_1404d1860` says the mode is on) and the end of the commit (`FUN_1404e4120`) all end in `FUN_1404d1870` ->
  `FUN_140787d40(world, 0)`. Meitou pauses by speed and resumes only a game that build mode paused.

### Snapping to a building

- **Data** (**Verified**, fcs.def and a dump of the merged base-game data): `snaps to` (BUILDING list) "makes this building aggressively
  snap to others. Used for ramps and stairs." Its users: Wall Ramp and Wall Ramp (old) -> Concrete Wall, Defensive Wall Ramp II-V -> their
  Defensive Wall, Outpost Prison Ramp, Ancient Lab Ramp (Gate), HIVE Door A-C -> Hive Commune Hut, Spotlight and Searchlight -> Node Light
  Mount, GunPlank -> Node Turret, Ore Drill I-III -> Iron Resource (a foliage resource).
- **A ramp's mesh sits in its wall's own space** (**Verified**, mesh bounds): `basic_wall_ramp2.mesh` spans x -102..-20, z 0..24, just
  outside Concrete Wall's `wall_basic02.mesh` (x -19.5..3.9, z -2.7..118.7); Defensive Wall Ramp IV's staircase spans x -268..-49, z
  187..222 against Wall IV (x -59..27, z 0..305; both scale 0.85). At its wall's position and turn a ramp stands against the wall's -X side.
- **Turrets snap to `Node Turret`** (**Verified**, decompile of `PreviewBuilding_Snapping` and `FUN_1404e1660`, Steam 1.0.68): a building with
  `snaps to` or a `gun turret` gets the `_Snapping` ghost (factory `0x1404e1a97`-`0x1404e1e48`), unless its first `snaps to` record has
  `is foliage` set (e.g. Ore Drill I-III -> Iron Resource), which gets `PreviewBuilding_Resource` (`FUN_1404e0fe0`) instead and keeps
  `PreviewBuilding`'s slot 3 (`FUN_14042de80`: tilts to the ground and checks `max slope`) and position update; turrets have `_Snapping`
  although none lists `snaps to`. Its snap
  node type (`0x1404dd250`) is 3 for a `gun turret`, else the `node type` of the first `snaps to` record when that is an `is node` record, else
  none (it snaps to `snaps to` buildings). With a node type the update (`0x1404dd7a0`) takes the nearest node of that **node type** (any record,
  `0x14038aca0`) within 300 units 3D, 60 for a `gun turret`, and its position and full orientation (`FUN_1404d50e0` with the node's, so a
  turret on a wall pitched with the ground pitches with it); a turret then turns 180 degrees about its own up
  (`0x1404dda21` -> `0x1404d4f80`, `SceneNode::yaw` local) and its caller, the ghost's position update (`0x1404ddd50`), turns it a further
  90 (`0x1404dde0b`, constant `90.0` at `0x141689850`): 270 in all, so a turret on a wall faces off the wall's outer side. Each position update
  takes the node's turn again, so the rotate keys do nothing on a node. **Verified** too by the base game's level data: 621 of the 623 turrets
  standing on a `Node Turret` (walls, towers, houses) are at the node's turn - 90 about Y (within 5; two at its turn), and all 264 lights on a
  `Node Light Mount` at its turn (a scratch probe of the merged base data and the level placements). The `Node Turret` instances sit on wall
  parts' walkways (`Wall Level 02`: three at x -1.2, y 43.4 before scale, turned 180 degrees about Y; data) and on the Watchtower's roof
  (`Storm_House_09_Exterior03`, added by `Newwworld.mod`: ten at y 292 to 295, each rolled 40 to 45 degrees about its forward axis; data).
  **Observed** (original 1.0.65 through KenshiHarness, a Meitou-made save with a player Watchtower, viewed floor 2): a Mounted Crossbow snaps
  green to such a node, and the original saves it leaning 45 degrees. The placed building is then mounted on the building it snapped to (`FUN_1404ec160`, **Verified** by decompile): class 8 (BCTYPE_TURRET) through
  `TurretBuilding::setMountedBuilding` (`FUN_140298220`, the `mounted` handle `+0x478`); Meitou records it as the site's
  parent ([turret line of fire](combat.md#line-of-fire-and-the-hit-shape)). The snapped ghost takes the node's floor (`0x1404dd9f6`, `getFloor`), and
  a node has the `building floor` of the part that lists it, 0 when the building itself does (`0x140553dc0`, the node loop's `setFloor`; a node of a
  furniture building that building's own floor; a wall, a gateway and a building without an interior give theirs to every node; **Verified** by
  disassembly. Meitou asks the part there too: no such building of the base game has a node on a part over floor 0): all 14 `Node Light Mount`s of the Bughouse are on floor 0, 52 to 88 up its outside
  wall, so a builder on the ground passes the same-floor test. Meitou took the interior floor under the node instead, and a light there was never built (#4270).
  `PreviewBuilding_Snapping` slot 30 (`0x1404d2b00`, **Verified** by
  disassembly) forwards the floor to `PreviewBuilding` slot 30 (`+0x98`, stored as `floornum`) and, when snapped above floor 0, sets the ghost's
  parent (`+0xd8`) to the snapped host building so upper-floor turrets hide with their host's floor view.
- **Snap nodes and blue node markers** (**Verified**, `PreviewBuilding_Snapping` vtable `0x1416e1cb8`, `0x1404dd410`, `0x1404ddb43`, `0x1404d0ff0`,
  `0x1404fe160`, `0x14038cdf0`, `0x140388e10`):
  - A building's `is node` child instances (such as `Node Light Mount`, `node type` 5, or `Node Turret`, `node type` 3) are placed at
    `parent.pos + parent.rot * (instance.pos * scale)` and `parent.rot * instance.rot` (`0x140553fbd` scales the offset by the building's
    `scale`, `0x140388e10` turns and moves it): `Wall Level 02`'s turret nodes stand 10% further out on Defensive Wall II (scale 1.1), Walls
    III and IV and their towers (0.85) 15% further in.
  - Without a snap node type (`0x1404dda4e`) the ghost searches its `snaps to` buildings from origin + turn x centre (the cursor point): the
    building of a `snaps to` record under the pointer ray (mask `0x7879e00`) at any distance, else the nearest whose bounding box (Building
    slot `0xf0`) is within squared distance `32400` (`180` units, `0x1404ddb43`, 0 inside the box, `0x1404ec030`), queued ghosts by their
    bounds alike. Slot 5
    (`0x1404d0ff0`) refuses unsnapped placement with `NeedsSnapNode` ("Can only be placed on certain locations (marked by blue nodes).") unless
    slot `+0x108` (`0x1404fe160`) finds a `gun turret` reference.
  - Slot 7 (`0x1404deb80`) calls `showBlueNodes` (`0x14038cdf0`) with the snap node type: `unit_sphere.mesh` scaled `5.0` in cyan-blue
    `(0, 0.8, 1.0, 0.5)` at every node of that type on player-owned buildings (or all buildings in the level editor), a turret's `Node Turret`
    ones too.
- **Meitou** (`GhostSnap`, `BuildMode.SnapToTarget`, `MarkerRenderer.BlueNodes`): a snapping ghost with a snap node type takes the position and
  turn of the nearest node of that type on an owned building or player site (direct pointer ray hover preferred, else nearest within 300 3D, 60
  for a turret, which turns 270 degrees, ignores the rotate keys and is not blocked by walls), one without takes the building of a `snaps to`
  record whose bounding box (its parts' mesh bounds times `scale`, turned, axis aligned) is nearest the cursor within 180 (Meitou does not prefer the
  one under the pointer ray); no slope fails it (`PlacementCheck.SnappingGhost`, which leaves out `BuildingBuildData.SnapsToFoliage` buildings
  such as Ore Drills so they tilt to the slope and check `max slope`, and keeps an unsnapped snapping ghost upright, failed only by the margins
  and the steepness test outdoors), its host building does not block it, and an
  exterior snap attachment records its parent while staying outside (`Outside` / `flags` bit 0) so it remains visible and lit outdoors when the
  house's interior is closed. The original sets that flag from a ray straight up from the ghost: nothing over it, or a building under it that is a
  ruin (`FUN_1404d72a0`, **Verified** by decompile, mask `0x8079e00`). Meitou: `GhostFloor.Outside`, by `GhostFloor.Covered` and
  `GhostFloor.Destroyed` (a town ruin the player repaired is none). While a ghost with a snap node type is held, the nodes of that type on player sites and owned buildings (all
  non-destroyed buildings in the level editor) show blue node spheres (`unit_sphere.mesh` scaled 5), and unsnapped placement fails with
  `NeedsSnapNode` unless the building has a `gun turret`. Resources (`is foliage`, e.g. Ore Drill -> Iron Resource) are not searched. A ghost over
  a raised walkable surface outside the rooms (a wall top, `InteriorView.SurfaceMoveHit`) stands on it level, with that height as its ground, and
  walls do not block it.

### Usage node markers

**Verified** by decompile (Steam 1.0.68: the preview's setup `FUN_1404dde30`, `PreviewBuilding::resetUseageNodes` `FUN_1404d3bf0`,
`PreviewBuilding::validateUsageNodes` `FUN_1404d40c0`, the node box `FUN_1404d99b0` and its test `FUN_1404d45a0`, the queue's add, re-add, undo
and pick-up `FUN_1404d4240`, `FUN_1404d5130`, `FUN_1404e1f70`, `FUN_1404e27e0`); data from the base game:

- **Which nodes.** The preview walks the building and every record its `parts` lists name (recursively, whatever their chance); each instance
  whose target has `node type` 4 (`n-use node`, `1183-gamedata.base`) gets a marker. The instance itself is not tested for `is node`.
- **Look.** An entity of the `phs or mesh` of the node record's first `parts` entry (base: BUILDING_PART `nodemarker`, `1132-gamedata.base`,
  `nodemarker.mesh`), attached under the ghost's scene node at the instance's position and rotation (unscaled; a part's offset is not applied),
  render queue 0x53, no shadows, material `greenbuilding` (the valid ghost's).
- **Held ghost.** Shows every marker, green, whether it can stand or not (picking a queued ghost up resets its markers so).
- **Queued ghosts.** Each time the queue changes (a ghost queued, re-queued, undone or picked up), every queued ghost's nodes are judged; a node
  that fails is hidden. A node's box spans X and Z -2.5 to 2.5 and Y 0 to 10 round the node; it fails when it meets the physics shapes (the
  footprint test), when the ghost stands outdoors and the terrain under the node is more than 40 above or below it, or when it meets a footprint box
  of another queued ghost that does not pass through this one (`isNoCollideWithThisBuilding`).
- Meitou (`UseNodeMarkerLayout`, `UseNodeMarkers`): both held and queued previews hide blocked markers and draw the rest green. The held
  preview checks each pose, the queue each change. Indoors a marker needs supporting floor surface under it (`InteriorVolume.SurfaceUnder`, or
  terrain for `interior terrain` buildings) within `MovementSystem.FloorSlack`, and its box must clear the room structure above the placement floor
  clearance (exterior wall attachments without a supporting floor skip the indoor floor check). A node's box is tested in X/Z against the
  collision shapes of the player's sites (skipping the host building by site id or repaired town-house instance id, stowed sites, other floors of
  the same host, and pass-through records such as walls under a wall-top turret) and, outdoors, of the level's buildings, and against the other
  queued ghosts' footprints, each within its height span (engine stand-in for the physics shapes; indoors the level building the ghost stands in is
  not told apart, so level buildings are not tested there). A node whose record has no part with a mesh has no marker.

### Snap sockets

Meitou only (the original joins only `links together` walls and `snaps to` pieces): a building whose record lists snap sockets joins the edges of
others that take them, in build mode and under the gizmo's ground handle (`SocketSnap`, [modding](../modding.md#snap-sockets)). Distances and
tolerances are engine choices. A ghost joined this way is judged for level ground by its own lean and its margins at the joint's height, with no
settling step.

It runs once a frame while the held building has sockets, and not at all for any other. Measured on a Core i3-1115G4 in an outpost of 17 sites:
0.035 ms a frame with nothing in reach, 0.19 ms while joined; 0.38 ms with nothing in reach among 1,989 sites.

### Town range ring

Meitou only in play; the original circles its towns in the [level editor](level-editor.md) alone. When `Show town limits` is on (default,
Interface settings and Meitou UI build mode), each own or permitted allied outpost in build mode, every level town whose circle comes
within 5000 of the camera while the level editor is open, and the town shown by the hovered bottom-right town panel draw their radius
([centre and radius](#placement), "Centre, radius and placement-time merge") as a white circle on the ground with a 6-unit inward-fading
ground strip and a 20-unit tall vertical white gradient wall fading to transparent at the top. In Clans, placing or moving a building adds a red band
at each nearby foreign outpost's [placement limit](#placement) for that building, including the outer buffer of a permitted ally.
When `Show town limits` is off, build mode
keeps the red band (10 units wide inside the radius) while holding a building. Both are drawn fainter where the scene hides them
(`TownRangeRing`, rebuilt when the shown towns change).

### Upgrades

A building is upgraded or downgraded in place: same object, its record swapped (**Verified** unless marked: Building slots
75-78, `FUN_140027eda`/`StorageBuilding::vfunc_75`, `vfunc_76`, `FarmBuilding::vfunc_77`/`78`; the panel's buttons
dispatch to slots 75 / 76 through `FUN_140313d50` / `FUN_140313d90`).
- **Upgrade target** (slot 77): the record's first `upgrades to` reference, only when the building has a construction state
  and an owner, and the target is in the research manager's set at +0x130 (`FUN_14082ea60`; taken to be the unlocked
  buildings, **Observed**). **Downgrade target** (slot 78): the first BUILDING whose `upgrades to` names this record.
- **Upgrade** (slot 75): record := target, the name-dirty byte +0x19f set, complete and paused cleared (+0x160/+0x161),
  progress capped at 50 material units (`FUN_1402a49e0`), the new record's construction state applied (`FUN_14055ba20`: every entry's
  required amount set anew, 0 for an item the new record does not list, its delivered amount never touched, so materials beyond a lower record's
  need count again on the next upgrade and in the refund; a save holds the delivered amounts by entry index and a load fills only the entries of
  the current record, `FUN_140555650`), then each material
  still owed (`FUN_14054a450` lists the entries with required - delivered > 0) is taken from the building's own inventory, int(required - delivered)
  units each, one item destroyed per unit, doors given the new record's `doors` record,
  mesh, physics and window rebuilt, an outdoor building's navmesh area rebuilt. Nothing completes it there (slot 64 `FUN_1405609e0` completes only a
  target of 0): when nothing is owed, progress already covers the target and the site stalls unfinished
  ([optional fix](../optional-fixes.md#upgrades-that-owe-nothing-1786)).
- **Downgrade** (slot 76): record := the downgrade target, +0x19f set, progress capped at **80**; when the state's materials
  already cover it (+0x188 minus `FUN_140549260` <= 0, **Observed** reading) the building is completed at once (slot 0x230
  with FLT_MAX). Otherwise as the upgrade.
- Data (**Verified**, game data with mods): chains on production buildings (Stone Mine I-VII, Iron Refinery I-IV, Research
  Bench II-VI ...), farms (S-XL), turrets, training dummies, walls (Makeshift Wall -> Defensive Wall II ...) and gates
  (Makeshift Gate -> Defensive Gate II, III -> IV -> V); the targets are mostly also `enable buildings` of a research, so a
  higher tier can be placed directly too.
- **Walls** (`WallBuilding`, gates excluded: they are GatewayBuildings and take the generic slots; **Verified**, vtable `1416edfc8`):
  slot 77 (`FUN_1402a5270`): a record with a `wall master` (a subsection, `Makeshift Wall Short` -> `Defensive Wall II Short`)
  takes its own first `upgrades to` when the master's first `upgrades to` is unlocked, its own unchecked; otherwise the
  generic rule. Slot 75 (`FUN_1402a5e20`): with a target, each attached piece (the wall's child handles at +0x388, appended
  by `FUN_14029a890`, [walls](#walls)) runs its own slot 75 (reentry-guarded: one level), then the wall the generic body,
  then its bounds are queued for navmesh regeneration (`FUN_1404d2c80`). A piece without a target keeps its record. Slots
  76/78 are generic, but the panel offers no downgrade ([ui](ui-screens.md)).
- Meitou (`UpgradeSite` / `DowngradeSite`, `ConstructionSystem.CanUpgrade` / `CanDowngrade`, chain lookup
  `BuildingUpgrades`): the site's record, name, rate, target and materials swapped, delivered amounts carried over in full per
  item (`CarriedOver`), complete and paused cleared, progress capped at 50 / 80; a downgrade whose
  delivered materials cover the lower record finishes at once. An upgrade then pulls what is still owed from its own stock
  (`PullOwn`: the machine's storage, then input and output stock). A machine gets a new one for the new record that keeps the
  stock of the same items, storage items that fit, a farm's crop, a bench's queue and the power switches. The rest drops at the
  building (engine, `ProductionSystem.Rebuild`). While the crop grows, new plants start as seedlings. Once ripe, extra slots count as
  harvested until replanting (`TransferCrop`, #3367). An unfinished site's machine is saved and read. A wall
  (`ConstructionSystem.Upgrade`, `BuildingUpgrades.UnlockedUpgradeOf`) swaps its attached pieces first, then itself; an
  `UpgradeSite` naming a piece acts on its wall (the panel's binding). The doors stay registered while it is built (`BuildSite.Upgrading`, not
  saved: a reloaded unfinished upgrade gets its doors when finished) and keep their state by door index; the building
  leaves the navmesh until it is complete again (engine).

### Walls

Ghost class `PreviewBuilding_Wall` for `links together` buildings; **Verified** unless marked (slots 9/10/12/17/20/21/24/
25 at `FUN_140428920`, `FUN_140428100`, `FUN_140427780`, `FUN_140429510`, `FUN_14042b660`, `FUN_14042b390`,
`FUN_140428fe0`, `FUN_140428570`). Data: `link type` 0 normal, 1 connector, 2 lower wedge, 3 single (towers, gates), 4
short; a piece runs from its position along its own +Z for `link length` x `scale` (base footprints match: Makeshift Wall
155 x 1.1 reaches z 169.7). Subsections get a derived `wall master` ([loader](../formats/fcs-mod.md#game-loader)). The
"left side"/"right side" actors of fcs.def's help text do not occur in the exe (**Observed**, absence).

- **Controls**: click the start, move, click the end (no hold-drag). The first click starts a line for a normal wall, or
  for a single only when snapped (unsnapped singles and selected subsections place as one ordinary ghost). The second
  click queues every piece and, unless the end snapped or the wall is a single, a new line starts at the far end (clicks
  chain a polyline), snapped there with the old line's direction from its start (before bend pieces) to its end, negated when backwards
  (**Verified**, `FUN_140428fe0`). Right click drops the line; with no line, Meitou's right click on empty ground drops the chosen item (ghost and list highlight, queue stays; [level-editor](level-editor.md)). The first click posts "Blue arrows point outwards, towards enemy."
  (the game's own text). A global flag `DAT_1421337b8` can block the first click.
- **Facing arrow** (**Verified**, constructor `0x140429850`, update `0x140427f30` from slot 9 `0x140428920`, teardown slot 8; the ghost factory
  `0x1404e1660` makes `PreviewBuilding_Wall` for every `links together` building): every wall, gate and tower ghost, held, laid or queued,
  carries one `arrow.mesh` in `bluebuilding` (opaque blue, `Basic_Lit_VP` contrast 0.1, one depth-tested pass; `previewbuilding.material`),
  scaled 2, at the ghost's origin + turn x (0, 30, `link length` x `scale` / 2), turned the ghost's turn x half a turn about Y. The mesh
  runs from its origin to its tip at −X 10 (**Verified**, `arrow.mesh` vertices), so the arrow starts on the piece's centre line and points
  20 out of its +X side, the outside (as turrets face, "Snapping to a building"). Meitou: `WallFacingArrows`, drawn by `MarkerRenderer.GhostArrows`.
- **Pieces** (`FUN_14042b660`): the wall and its `wall subsections`; connector and lower wedge kept apart, the rest with a
  length sorted longest first. A single is used once per line.
- **Straight run** (`FUN_14042a4b0`): along the horizontal start->end, capped at 10000. Terrain profile every 0.5 x the
  longest length (10 if 0), each point re-placed at that 3D distance along the slope, interior points lowered to
  min(y, 0.25 prev + 0.5 y + 0.25 next). Height offsets so/eo = start/end y minus the profile there; piece end =
  profile point at cur + dir x len plus `eo + (rem - len) / L x (so - eo)`, at 3D distance len - stretch from cur. Piece
  = first unused with length < remaining + 10 (full pieces, then shorts); when none fits, the shortest is laid anyway (the
  search ends on the list's last entry, used unless it is a single already used: `0x14042a930`..`0x14042a94f`), so a run
  never leaves a leftover of 10 or more open and may overshoot by up to the shortest piece. A bend > 10 deg to the previous
  piece puts the shortest piece centred on the joint along the bisector (crest, not when the shortest is a single), < -10
  the wedge at the joint (valley). Stops when < 10 remains, past the end, or after 500 pieces. A rising piece (its end higher than the current point) whose pitch from level exceeds the wall's `max slope` (the wall object's +0x88, strictly greater;
  **Verified**, `FUN_14042a4b0`) is not placed: `FUN_14042a2b0` lays pieces of the LONGEST length along the previous piece's direction (3D), for as long as half a piece is less than the distance left (a
  single only once), where the distance is to the first profile point from the cursor on at which the ground stands `building height` (+0x8c) - 10 above the line (the constant `DAT_14167fad4` = 10), else to
  the point of greatest rise; then the run ends (Meitou `WallLine.Straight`). With a snapped end, the run's first frame stores
  the 3D distance from where it stopped to the end (short of it or past it, never negative) over the number of pieces it
  chose (crest and valley pieces not counted) at the line object's +0x24 when that is 0, and every later frame places each
  chosen piece at 3D distance len minus that from the current point, so the run closes on the point with the pieces
  overlapping (`0x14042aae5`, `0x14042aed4`..`0x14042af02`). Nothing clamps len minus that: a single's line (a gate, no
  other piece) whose end snaps more than two lengths away places its one piece at a negative distance, facing back
  towards the start (no test between `0x14042aae5` and the piece's placement). An unsnapped end clears it; the too-steep exit leaves it as it
  is. Meitou lays the run twice in one frame (`WallLine.Layout`), which matches while the snap point stays the same.
- **Orientation** (`FUN_1404278b0`): +Z towards the piece's end (pitching with the slope), +X level (Y x Z).
- **Snapping** (`FUN_1404289f0`, `FUN_140427950`): candidates are the queued wall ghosts and every loaded building with
  `links together` (**Verified**, `FUN_1409fe710` -> `FUN_1409fe1e0`: every object of type 0 in each zone of the loaded set,
  no owner or state test, so intact level town walls count; Building slot 4 filters). Meitou: the queued ghosts,
  the player's sites and the level's walls within 300 of the cursor (`BuildingFootprints.LinkedAround`; every zone counts as
  loaded, a level wall that is a site is the site). Link points: start =
  position, end = position + rot x (0, 0, len); direction = the wall's +Z, a connector's end direction turned 48 deg
  about Y. Points within sqrt(10) count as joined. Search in X/Z, radius 90 (25 inside a building): a free point scores
  d^2 - r^2, a joined one d^2, best below r^2, so free points snap within 127 and win. Codes 1 free end, 2 free start, 3
  joined. A line started on a start (code & 2) runs backwards: each piece is placed from the far point back towards the
  joint. Its end snaps only to ends; a forward line's only to starts (a non-matching best hit is dropped).
- **Snapped joints** (`FUN_140429cc0`): turn = angle from the snap direction to the line; trunc(turn / 60) shortest pieces
  (none for a single) each turned an equal share; connectors at the joint and after each piece only when the line leaves
  on one side (`dot(perp, b) > -0.01` xor backwards, perp = (D.z, 0, -D.x)). Straight runs get no connectors.
- **Validity**: every piece runs the ordinary checks (footprint, slope as its own pitch: `rot x Y` within `max slope` of
  up, `FUN_140429510`); one failure refuses the line, pieces are drawn by their own result.
- **What a wall ghost passes** (**Verified**, `FUN_140428290` for buildings, `FUN_1404283e0` for ghosts, `FUN_140427b00`; constants read from
  the exe): only walls ever pass. A ghost outside a line passes every wall when snapped; unsnapped, only queued connector and wedge ghosts
  (placed ones block it; Meitou: `PlacementQuery.QueuedPassThrough`). A piece of a line passes its line's other pieces, connectors and wedges, and a wall with a link point nearer (3D) to the line's snapped start or snapped end than 20, or than the
  shortest piece's length + 20 when that piece is a short (`link type` 4). At the start the pass holds for a piece whose run index is below the
  number of list entries, from the front, whose lengths (`link length` x `scale`) first sum to 120 or more; at the end for an index above the
  piece count - 1 minus the entries so taken from the back, or of 0. The list holds the start's bend pieces, the end's, then the run's; bend
  pieces and their connectors have index 0, every other piece the previous entry's + 1 (the first 0). Meitou: `WallJointPass`, for level town
  walls, sites and queued ghosts alike (`BuildMode.WallIgnore`, `PlacementCheck.Blocks`). #1447: a Defensive Wall III-V line turning 90
  degrees or more towards the walls' thick side (-X) overlaps, with its first short, the previous line's second-to-last short (end 40 from the
  joint), which only the short's reach passes.
- **Commit**: each piece is queued and becomes its own building and construction site from its own record (`is wall
  gate` -> gate building, else `WallBuilding`). On Confirm and zone load a short/connector/wedge without a parent
  attaches to a nearby wall (`FUN_14029ac50`, links not saved, **Observed**); a child forwards build work and deliveries
  to the parent (slot 69), whose progress sets the children's (slots 71-73), so an attached subsection costs nothing of
  its own (**Observed**). Meitou also makes the links again after the level editor moves a wall or a piece (`ConstructionSystem.Rejoin`,
  engine choice, see [level editor](level-editor.md)). A wall with `build threshold` 0 rebuilds the navmesh when queued (see Commit above).
- **Wall termites: disabled in 1.0.68** (**Verified**: no code adds to the list). The gate-code manager (singleton
  `DAT_14212e368`) drains a list of `TownBase*` (+0x78, count +0x80) after each gate-code pass (`FUN_1402ef1f0`, from
  `FUN_1402f03e0`): per town, the nearest building is destroyed (`destroyed navmesh`) or dismantled, with the message "Wall
  termites! - Your base became inaccessible.  You need at least 1 gate in your walls.". The only code that references the
  singleton is its constructor, getter, destructor, `FUN_1402eea40` and the drain itself, and none of them appends, so the
  list stays empty (KenshiLib 1ce4a16's `Town::notifyAccesibility` has no 1.0.68 body). Meitou does not build it.
- WallBuilding damage `clamp((hit1 x 2 + hit0 x 0.5) x 0.5, 10, 60) x 0.003` off health (slot 62, **Verified**).

### Build menu

**Verified** (Kenshi 1.0.68 executable, `FUN_1404e65e0`, `FUN_1404e5210`, `FUN_1404d2a10`, `FUN_1404d1870`): each entry creates a new build
window and exit destroys it. The constructor clears both lists and fills only the categories; the selected category starts empty. The building list
is filled after a category click (`FUN_1404d5ff0` -> `FUN_1404d5df0`). No previous category or list highlight is restored. Meitou clears its retained
list selections on entry and leaves the building list empty until a category is chosen.

**Verified** (`FUN_1406bff30`, `FUN_1404e4480`, `FUN_1404e4210`, `FUN_14082ea60`, `FUN_140830b40`): every BUILDING is a
candidate; category = `building category` (default "misc"), group = `building group` or the building's own name.
A building is offered when it is in the research manager's unlocked set, filled from each completed RESEARCH's
`enable buildings` (or the window's debug flag +0xa8 is set); a category shows when one member passes. In the base game
88 buildings are unlocked by research; categories DOORS, sign, nodes, moor, CANNIBAL, EXTERIOR, Furniture and misc have
none and never show. A new game starts with the research `_Default Start` (`5359-gamedata.base`) completed (**Verified**: the exe
string; **Observed**: `finished0` of the five sample saves); Meitou adds it to every new game (`ResearchGate`). Order (**Verified**, `FUN_1404e4480`, `FUN_1404e4210`, comparator `FUN_1404d6060`): categories by name in byte order (a `std::map` of names), groups by name in byte order within a category, and a group's offered members taken from the last in the building list to the first and sorted by `build materials` descending (equal ones keep that reversed order, an insertion sort); the default pick is the first of them (`BuildMenu.Groups`). Stats panel (`FUN_1404df450`): "Materials cost:" (each `construction` item and amount, or Building Materials x
`build materials`, or "Nothing"), "Estimated build time:" (formula above, whole hours), then power output/consumption,
`power capacity`, Num People (`max operators`), Produces (`produces`, `output rate`), Efficiency, Damage, Training max
and Turrets bonus.
Description box (`DescriptionText`): the BUILDING's `Description`, capitalised unlike an ITEM's `description` (**Verified**: every BUILDING of
`gamedata.base`, `Newwworld.mod` and `rebirth.mod` carries `Description`; 18 also a lowercase one, empty on all but one). 25 of the 228
research-unlocked base buildings leave it empty (walls and gates II-IV, indoor farms, medical desks, tables, storage barrels, Battery Bank, Wind
Generator II, Oil Silo, Rain Collector, Storm_House_07); Meitou shows its own translated text for those, and a mod that sets their `Description`
replaces it (`BuildingDescriptions`). Meitou ends the box with a blank line and the mods line when mods define or change the record
(`BuildingDescriptions.WithMods`, the item tooltip's last row, [ui-screens.md](ui-screens.md#tooltips)). Interface > Show mod information hides that line.
Opening the menu pauses the game (a normal pause, the speed buttons resume), hides `MainBarGUI` (`FUN_1406e1f60`) and closes all open gameplay
windows via `ForgottenGUI::closeAllWindows` (`FUN_1406e64f0`: inventory, stats, tutorials, overview and prospecting; **Verified**, 1.0.68 decompile).
While build mode is open, window hotkeys (`I`, `C`, `M`, `T`, `Y`, `F1`) still dispatch through `MainBarGUI::pressedKey` (`FUN_1407262b0`) and
`MainBarGUI::update` (`FUN_140728d50`), opening those windows on MyGUI layer `Window` above `BuildModeWindow` (`Middle`), and Escape
(`FUN_14082b010`) runs close-all (`FUN_140917120`) before cancelling build mode (`FUN_1404d4320`, **Verified**).

## Classes and functions

The factory `FUN_14057cc70` picks the class from the functionality's `function` (**Observed**): `Building` ->
`UseableStuff` -> `StorageBuilding` -> `ProductionBuilding` -> `FarmBuilding`, `CraftingBuilding`, `FurnaceBuilding`,
generators, `RainCollectorBuilding`; `ResearchBuilding` beside them. `BuildingFunction` (**Verified**, editor enum `BF_*`):
0 ANY, 1 MINE, 2 RESOURCE_STORAGE, 3 RESEARCH, 4 REFINERY, 5 GENERATOR, 6 BED, 7 TRAINING, 8 CAGE, 9 SHOP, 10 CRAFTING,
11 CORPSE_DISPOSAL, 12 TURRET, 13 GENERAL_STORAGE, 14 ITEM_FURNACE, 15 LIGHT, 16 TABLE, 17 CHAIR, 18 FLUFF,
19 SHELL_WITH_INTERIOR, 20 WALL, 21 GATE, 22 DOOR, 23 BATTERY, 24 THRONE, 25 SKELETON_BED, 26 RAIN_COLLECTOR,
27 MINE_NATURAL, 28 STEERING, 29 ENGINE, 30 LIQUID_TANK. `MiningResource` (**Verified**): 0 NONE, 1 IRON, 2 STONE,
3 COPPER, 4 CARBON, 5 WATER, 6 GROUND. A farm is function 1 with `world resource mining` 6 and a BUILDING `farm data`
reference (FARM_DATA); a well is function 1 with resource 5 (**Verified**, probe: `farming wheat`, `well`).

**Function key and the zone map's building lists** (**Verified**, decompile): a building's key is `+0x158`, read by slot 94 (`FUN_1400f6b30`, which gives 27
MINE_NATURAL for a factionless 1). The factory tests in order `is wall gate` (GatewayBuilding, 21), `links together` (WallBuilding, 20), `farm data`, then the
functionality's `function`: 0 or 18 or none make a plain Building, any other a machine class keyed by that function (`FUN_1402a0900`); given a parent object
(its ninth argument) it makes a DoorStuff instead (`FUN_14029fb40`, 22). The Building constructor (`FUN_14055ca90`) sets 18, then `FUN_140551b20` makes the interior object and sets 19 when the record has an
`interior` reference; the derived constructors run after it and set their own key, and later calls of `FUN_140551b20` find the interior made and leave the key,
so 19 means a plain building with an interior. `RootObjectFactory::createBuilding` (`FUN_14057cc70`) registers each new building in its zone's
`ZoneMapContent` `+0x70`, a `map<BuildingFunction, set<Building*>>` (its allocator type names it), under that key; the finders' masks (`FUN_1400db970`) select
keys by bit. A mine is moved to key 1 when it gains a faction (`FUN_140557950`).

**Corpse machine label** (**Verified**, `Task_FeedCorpseIntoMachine` slot 3 `FUN_1403567a0`, disassembly; floats read from the exe): each time a body is fed in
([job 136](ai-tasks.md)) and the task's target hand is a BUILDING (type 0) that resolves, the building's functionality (`UseableStuff` +0x400, KenshiLib 1ce4a16) `string`
field, when not empty, floats as a [damage floater](ui-screens.md#8-damage-floaters) label: colour (0.7, 0.7, 0.7, alpha 0.8), font index 0 (`Kenshi_FloaterFont_Small`),
rise index 1 (4 units/s, gone after 3 s), anchored at the building's position + (0, 5, 0). The text is the data field as loaded (`gamedata.pot` lists it for translation): vanilla
`Cooking pot` (`2678-gamedata.base`) "Cooking!", `Corpse disposal` (`4004-gamedata.base`) "Incinerating", `Corpse disposal- shredder` (`1531904-rebirth.mod`) "Shredding"; no other
BUILDING_FUNCTIONALITY in the install sets `string` (**Verified**, byte scan of `gamedata.base`, `Newwworld.mod`, `Dialogue.mod`, `rebirth.mod`).
Meitou: `ProductionSystem.Incinerate` queues it as a `FloaterKind.Label` floater, so it shows only while damage floaters are on (engine choice).

**Constants** (**Verified**, CONSTANTS loader `FUN_14086b2b0`): `production speed` P = 2, `research rate` 0.3,
`research level increase rate` 1.3. G = the day length at speed 1, 2618.18 s (`FUN_14066cd50`, the exe's float); per-day
data rates are divided by G, per-hour by G/24. dt = the scaled frame time. 1 below.

## Production

**Per operator and frame** (**Observed**, `ProductionBuilding::vfunc_150` `FUN_140298700`, called by
`Task_OperateMachine` `FUN_14035bc90` with the operator's skill factor s):
`amount = yield x outputRate x upgrade x dt x P x health x powerSat x s x option`. Several operators add up.
Neither it nor the output add (`vfunc_184` `FUN_1402984b0`) tests the owner. An operated building (the player's, an NPC town's or a
rock) makes output only while someone operates it.
- **Another faction's machine** (**Observed**, decompile): the player may operate it. The menu offers 87 / 152 on it unless it is `destroyed` (+0x1a1,
  KenshiLib 1ce4a16; [ui-input](ui-input.md#context-menu-verbs)); `Task_OperateMachine`'s start (`FUN_14035b430`) only asks `tryOperate` (slot `0x4f8`:
  `UseableStuff` `FUN_1400f8030`, `CraftingBuilding` `FUN_1402b5bf0`: refused when `dontNeedWorkRightNow` or every operator slot is taken), no owner test;
  for a foliage building (a rock) of no player owner it then makes the player's faction its owner. The output stays in the machine, so taking it is looting
  another faction's inventory (26). Meitou: [NPC town machines](#npc-town-machines).
- **Automatic machines** (**Verified**, decompile): +0x3ac (`numOperatorsMax`, KenshiLib 1ce4a16) is the BUILDING's `max operators`
  unless below 0, then the functionality's (`FUN_1402a3750`, `FUN_14029e460`); +0x3a9 "has operators" = that value is neither 0 nor from two negatives.
  With +0x3a9 clear (raw 0, or both records negative), `ProductionBuilding::vfunc_28` (`FUN_14029ad90`, each frame) calls slot 150 itself with no operator and s = 1, so the machine
  works unattended (`ResearchBuilding::vfunc_28` does the same). Meitou: `MachineData.Unattended` (no base-game pair is negative on both, **Verified** over the
  base records, so mods only). Only raw +0x3ac = 0 (not the both-negative case) gives the menu order 152 Auto-Haul instead of 87
  ([ui-input](ui-input.md#context-menu-verbs)). Base game (**Verified** data): Iron Refinery III / IV, Cotton and Hemp Auto-Loom,
  Automatic Grain Silo, Hybrid Stone Mine II (building 0); Campfire, Camp Fish Pile, Bread Oven, Small Generator, Generator II, wind generators, Rain Collector,
  Battery Bank, storages and lights (functionality 0).
- s = `lerp(stat/100, 0.5, 1.4)` of the effective stat `stat used` (`FUN_1408852a0`; 1 without an operator; the lerp
  helper `FUN_140015b63` is `a + (b - a) t`). **Verified**: no clamp, so a stat above 100 lifts s past 1.4 (`FUN_14035bc90` passes it
  unchanged to the work slot 0x4b0). A farm's own efficiency roll keeps its clamp to 0..1.
- outputRate = BUILDING `output rate` x functionality `production mult` (research benches too), with `output per day` / (2G)
  (production buildings only, `FUN_14029e7b0`; the crafting bench rebuilds the rate in `FUN_1402b9aa0` without it), then / the raw `max operators` (+0x3ac) when above 1, for every function
  (**Verified**, `FUN_14029e460`, `FUN_14029e7b0`, `FUN_1402b9aa0`). Each operator adds its share, so a full crew makes
  `output rate x production mult x P/2 x s` cycles per game day; a building whose own `max operators` is 0 is never divided.
- yield (slot 120 via offset `0x46c`): 1 without `world resource mining`; else the resource at the position
  ([resources](#resources)), at least 0.1 for a natural site; for any other building 0 becomes 0.5 when it is not the player's (**Verified**, `FUN_14029c670`: the natural branch takes `FUN_140a12ff0` and the 0.1 floor, the other `FUN_140a13540` and the 0.5 rule).
- health x powerSat (slot 109, `FUN_140296e00`, **Verified**): health the [construction state](#construction-state)'s progress / target capped at 1; powerSat
  the granted share of the demand, 1 with no demand. The demand (slot 163, `FUN_140299630`) does not ask the power switch; switching off (slot 99,
  `FUN_1402973f0`, **Verified**) zeroes the grant and leaves the town's frame, so a switched-off consumer works at 0, an unattended Well II
  included (#962). A farm has a demand of its own (`FarmBuilding` slot 163) but shares slots 99, 109 and 164 with every other machine (**Verified**, its
  vtable), so a switched-off hydroponic farm draws nothing and stops growing too (#4791). Meitou: `Machine.Health`, 1 for rocks and a target of 0; `ProductionSystem.Satisfaction`.
- upgrade = the research `production mult` of the building ([research](#research)), default 1. The upgrade lookup (`production mult`,
  `power increase`, `power capacity increase`) answers only for the player's buildings (owner with the player pointer +0x250, `FUN_140546dd0`);
  any other gets the default 1, 0, 0 (**Verified**, `FUN_14082ec70`).

**Recipes** (**Observed**, loader `FUN_14029e7b0`). Each `consumes` entry k (item, v0, v1) is an input: section `in<k + 1>`
(**Verified**, [section names](../formats/save.md#folder-and-state-mapping)) of the building's inventory limited to v0, a level float (starts 0) and a rate v1/100. Each cycle the inputs lose
`amount x rate` from their level, refilled by taking one item of the section (+1 level each, slot 180). The rate is then replaced
(**Verified**, decompile: after making the output section the loader calls slot 182, `ProductionBuilding`'s `FUN_1402a3c90`, with the first
`produces` item): when that item has `ingredients` and the functionality's `overrides ingredients` is false, every input's rate becomes 0 and each
ingredient (item, v0) sets the input holding its item, matched by item, to v0/100; otherwise the `consumes` v1/100 stays. The scale is the float
0.01 at `141682ad8`; slot 180 (`FUN_1400f6dd0`) returns 1.0 except for the furnace and generators; `FUN_14029a370` draws. So an output costs
`rate` items of each input. Base data with `rebirth.mod` (#2081, #3017): Iron Refinery (`Iron plates`, Raw Iron v1 200; Iron Plates
ingredients Raw Iron 100) takes 1 Raw Iron a plate, the Leather Tanning Bench (`leather fab`; Leather ingredients Animal Skin 50) half a skin a
Leather, the Grain Silo (`grain silo`; Strawflour ingredients Wheatstraw 1000) 10 Wheatstraw a Strawflour. The four functionalities with
`overrides ingredients` (`Textiles cotton`, `hemp to fuel`, `veg to fuel`, `wheat to fuel`) consume an item their output's ingredients do not
list, and keep `consumes`. Meitou: `MachineData.DrawIngredients`. The `produces`
first entry is the output: section `out` of the item's footprint, capacity v0 items, a progress float. `vfunc_185`
clamps amount to what the inputs hold and to `capacity - held - progress`; nothing left: status 1 (output full) or 0.
Else status 2, inputs drawn, progress += amount; each time progress >= 0.999 one output item is added and progress is 0
(`vfunc_184` `FUN_1402984b0`). Example: well (Water 10, production mult 48, `output rate` 0.75) at s 1: 36 water/day,
holding at most 10. Save (`vfunc_17`/`18` `FUN_1402a1fa0` / `FUN_1402a23a0`, **Observed**): floats `production amount`
(output progress), `resource mult` (yield), `mining resource level` (the yield again, written only for a building that is
not a natural site, has a functionality and passes the owner test of [resources](#resources); 0 occurrences in two saves),
`consumption amount-<k>` (input levels); the items are in the building's INVENTORY_STATE.

**Held tool** (**Observed**, `Task_OperateMachine` set-up `FUN_14035b430`): when the task starts, a functionality with a
`special tool` reference gets that item made and attached to the operator's `hands` point (`Bip01 Prop2`); the
`special tool` records are ITEMs with a `mesh` in Newwworld.mod: Pickaxe (mines, rocks) and Hoe (farms). The attach is
skipped when a virtual test on the character (`+0x30`) fails (Meitou skips animals); the task's end (slot 3 `FUN_140347350`) takes it off.
The walk to the machine is no part of it (**Verified**, TaskData: row 87 needs `isAtLocation`, which task 1 Moving provides), so the tool appears on
arrival (#969). Meitou holds it from arrival, not on the walk or a haul trip, and drops it when the task ends; AI workers and obedient slaves (189 / 190, whose
act-outs are `Task_OperateMachine` too, [slave work](ai-tasks.md#slave-work-shout-and-capture)) hold it while they stand at the work clip (#920);
a character whose mind is taken away or replaced (a freed slave split off from its squad, a recruit, a bought slave) stops that work and puts the tool down (#2772).
The attach comes before the set-up's chair and throne branches and tests no faction (**Verified**, 1.0.68 decompile of `FUN_14035b430`), so
anyone sat on a BF_CHAIR or BF_THRONE whose functionality names a `special tool` holds it too ([chairs](ai-tasks.md#town-goals), "Chairs").
**Observed** in 1.0.68 with a test mod giving the Hub bar's stool functionality a pickaxe: the drinkers seated there hold it. Meitou: an NPC
the AI seats holds its seat's tool while its own rest row runs (`AiMind.SitTool`, #2349).
Operator animation: the functionality's `animation` reference (**Verified**, probe of vanilla BUILDING_FUNCTIONALITY); its `animation events` (the pick hitting ore, stone, a plate)
sound on that clip ([audio](../audio.md#characters-footsteps-combat-voices) "Machine work"). No
farming clip exists: cactus, cotton, potato, rice and veg farms use `stonemine` (the mining swing, with the Hoe); `farming
wheat` and `farming hemp` have none (Meitou falls back to `stonemine`). Whether
the original plays it while the crop grows is moot (**Observed**): row 87 needs state 73 `machineHasFreeOperatorSlot`, whose evaluator `FUN_140598de0` is **Verified** false while the machine's
status `+0x468` is 3 (a growing farm; a bench with an empty queue too), so the planner finds no way to operate a growing farm. **Observed** (plain game, a long save's base with a growing Cotton Farm XL): a character whose jobs list that farm ahead of a mine sits around for two minutes and never works the farm. Meitou: a growing farm is work only while an input is empty (status 0, state 62), so a farmer fills it and goes on to his next job (#913); a bench with an empty queue, or the player's research bench with no research, ends its operator's work and keeps an operate order waiting, once the finished items are taken (`NoOperatorNeeded`, #3292).

| function | examples (production mult) |
|---|---|
| 1 MINE | Ore mine 64, Stone mine 128, copper mine 72, well 48 |
| 1 MINE (farm types) | farming wheat 64, veg 64, cactus / cotton / hemp / potatoes / rice 48 |
| 4 REFINERY | Campfire 192, grain silo 72, Iron / Steel / copper plates 48, Rum / Grog / Sake / bread / drugs 24, chainmail and plates 12, Textiles cotton 32 |
| 5 GENERATOR | Power 0.00125, wind power 1 |
| 10 CRAFTING | most benches 1, cooking general 2 |
| 14 ITEM_FURNACE | Furnace 0.25 |
| 23 BATTERY | battery 0.00125 |
| 26 RAIN_COLLECTOR | 48 |

### Blocked output

Status `+0x468` of a `ProductionBuilding` (production, furnace, generator, wind, rain, torture; benches and farms reuse the field with words of their own).
- **Values** (**Verified**, panel `FUN_140300090`): 2 ready or working, 1 output full, 0 nothing to work with (an empty input), 3 a bench with an empty queue or a growing farm.
- **Start / save** (**Verified**): the constructor `FUN_1402a3750` sets 2. Not saved (`FUN_1402a1fa0` / `FUN_1402a23a0` write only `production amount`, `resource mult`, `mining resource level`, `consumption amount-<k>`), so a load starts at 2.
- **Set** (`operate` `FUN_140298700`, **Verified**): when the clamp `vfunc_185` `FUN_14029a510` leaves amount above 0, status 2 and the inputs are drawn; else, with an output, status = 1 if the output section cannot take one more item, else 0.
- **Cleared** (**Verified**): `ProductionBuilding::vfunc_28` `FUN_14029ad90` each frame, only for a machine with operators (`+0x3a9`): 1 becomes 2 once the output has room (capacity below 1: the section takes one; else held below capacity), 0 becomes 2 once no input is empty (slot 149
  `FUN_140298b70`: a rated input with a recipe item, level at most 0.001 and, **Observed**, none of the item in the section: the section test's second argument is lost in the decompile). An automatic machine only runs `operate`, which recomputes it. `Task_EmptyMachine` (`FUN_14033cd10`) also sets 1 to 2 right after emptying, only when the building's function class (vslot `0x358`) is 4.
- **What stops** (**Verified**): progress and consumption (amount 0, no item made). Not the operator: `Task_OperateMachine`'s update (`FUN_14035bc90`) asks `tryOperate` (slot `0x4f8`, `FUN_1400f8030`), which refuses on slot `0x4e8` (`FUN_1402ab3c0`, a constant 0 for every production class but the farm, whose `FUN_1400f6e00` refuses a growing crop) and, for a character not yet among the operators (`+0x3d0`), once they number `max operators` (`+0x3ac`), else adds it; not on the status, so the task's own update goes on (animation, XP) while blocked; the power demand (`FUN_140299630`) does not read the status either. The plan step ends a running 87 once its list B fails (row 87 has no `+0x16`, [precedence](ai-tasks.md#precedence) (e)), so an emptied input (!62; slot 149 is `FUN_140298b70` for every production class, crafting benches included, **Verified** by the vtables; a farm's and a storage's are their own) stops the operator and pops an operate order (**Observed**, from the plan step, not run in the game). Meitou (#2084): `ProductionSystem.EmptyUnfilled`, an empty input the operator neither carries nor, with AutoHaul, can fetch (the engine reading of the 93 / 94 fill plan): the operating ends and the order leaves, a new operate order waits with the 62 line "It's empty.".
- **Readers**: the panel word ("Output full" 1; "Out of resource" 0 with slot 149 true; "Production queue empty" 3; then No power, No workers, Working); the rain collector's text; planner states 62 / 63 / 64 below; `FUN_14059ab90` (a building finder over status 0 or 1).
- **Planner states** (evaluators **Verified**, hand type 0 = building): 62 `FUN_1405974e0` = slot 149. 63 `FUN_1405a2ba0` = slot 175 (`+0x578`): production family `FUN_140296fb0` (output object `+0x448` and status 1), `StorageBuilding` false; the farm
  `FUN_1400deed0` also needs float `+0x51c` below `+0x54c`, the bench `FUN_1402b5320` a list test. 64 `FUN_1405a2e60` = 62 or 63 for a building hand (any other hand: 63 only). 65 `FUN_1405a2f00` = the 64 test over a hand list at `FUN_1407956a0(AI+0x2f8)+0x58`.
  105 slot 176 = output section empty; 106 slot 174 = an input at capacity. Rows asking 64 / 65: 91 (A !64), 90 (A !65, effect !64), 89 (B !65), all `Task_Blank` with no `AI_TASK` enum in the base data (`gamedata_base.txt`, **Observed**): no data starts that chain.
- **Operator plan** (**Observed**, TaskData table, providers by list A): row 87 needs !63 and !62. For an order, a job and a provider (Worker 189 / 190 need 123, which 87 achieves) alike, the search expands
  an unmet !63 into rows 92 Collecting resource (`Task_EmptyMachine`; A: 66, !63, !169) and 113 (A: !63, 105, !66, !89), which achieve it: the worker takes the output into its own inventory (B 82 room; 114 ditching makes it) before operating.
- **Full with no storage** (**Verified**, decompile of row 92's desire `FUN_1405a6860`, its take `FUN_14033cd10`, 82 `FUN_14059bd80` and the plan step
  `FUN_14050d970`): in a town 92's desire is 1.0 where the ditch finder has a building for the output; where it has none it is 0 at a production
  machine, so the plan fails (a job passes on, an order waits with 63's line "The machine is full."; out of a town it is 1.0 and the take moves
  nothing), but 0.1 at a crafting bench (class 6), whose take then hands over 1 unit nobody wants: the operator keeps the finished item in its
  inventory and works on until the item no longer fits. A running 87 ends once its !63 fails, and its order leaves with it.
  Meitou: `ProductionSystem.OutputStuck`, one test for jobs and orders, and the operating ends while the output stays full (#3292). Engine reading, as
  for an emptied input: an operator that can clear the output (Auto haul, or a bench's take) keeps its order and works on, where the original's order
  leaves each time the machine fills.
- **Crafting** (`FUN_1402bcac0`, **Observed**): after a finished item is stored, status 1 when the output has become full (not when it could not be stored).

Meitou: `Machine.Status` (hashed, not saved, a producer starts at 2), `HasEmptyInputs`, `OutputBlocked`, `Jammed`; `ProductionSystem.ClearBlocked` (its serial step) clears 1 / 0 for a producer that takes operators, an operator's or automatic machine's step sets them. The panel reads the word chain
(`ProductionStatus`). Planner: `Holds` evaluates 62 / 63 / 64 for a `Targets.Machine` target, which no finder gives yet; 65, 105, 106, the farm and bench variants and the 87 to 92 plan are not modelled there (`NoWork` / `OutputStuck` are the engine reading of the blocked start; its power test is [state 93](ai-tasks.md), `ProductionSystem.Powered`, since an unworked machine's demand is 0 and its granted share reads 1).

### Machines with no product

A functionality without `produces` still makes a machine characters work by hand when its `max operators` is not 0: a mod's fire or bench to sit at
(function 4, clip `sitting idle` or `sitting chair`, `hunger rate` below 1), a treadmill, a guard post (function 21). No base-game building is one
(**Verified**, probe of the merged base data).
- **Order** (**Verified**): 87 on a click and in the menu; slot 131 (`FUN_140546d90` for the production classes, the last case of `FUN_140299230`
  for `UseableStuff`) reads the function and `max operators` alone ([ui-input](ui-input.md#building-picking-and-selection)).
- **States of row 87** (**Verified**): 73 `FUN_140598de0` asks for a status other than 3 and a free operator place; 63 (`FUN_140296fb0`) is false
  without an output object (`+0x448`), so the machine is never full; 62 reads the inputs as at any machine.
- **Classes** (**Verified**, factory `FUN_14057cc70` and the vtables' slots 114, 131 and 150): functions 1, 4, 5, 23 and 26 are production
  buildings, the others here (15, 19 to 22, 27 to 30) `UseableStuff` or a light.
- **Work** (**Verified**): `Task_OperateMachine`'s start (`FUN_14035b430`) sets the operator's hunger rate from the functionality, its update
  (`FUN_14035bc90`) plays the clip and gives the XP, and neither reads what the work step (slot 150) makes. A production building's (`operate`
  `FUN_140298700`) returns at once with neither output nor inputs; with inputs alone the clamp (`FUN_14029a510`) leaves amount 0 unless the building
  has a `power output`, whose operator draws the inputs (`FUN_14029a370`). A `UseableStuff`'s (`FUN_140297530`) does nothing but at a training
  dummy.
- **Panel** (**Verified**): a function 1 or 4 building's status stays at the constructor's 2, so its word (slot 114 `FUN_140300090`) is No workers
  or Working. A `UseableStuff` such as a guard post reads Normal (`FUN_1402fe040`).
- Meitou: `MachineData.IsProductless` makes it `Operable`; `ProductionSystem.WorkStep` counts its operator as at work, and `NoRoom` never blocks the
  Operating machine job. With `max operators` below 0 on both records `tryOperate` (`FUN_1400f8030`, an unsigned compare) has no limit, where Meitou
  takes one operator, as at any machine. A generator with fuel and operators burns it in the power step whether or not anyone operates it, where the
  original's burns in its operators' step (engine choice: one place burns every generator's fuel; no base-game generator takes operators).
- **In a town** (`MachineData.IsProductlessInTown`): a production building takes the click whoever owns it, a `UseableStuff` or light only without
  an inventory, since slot 131 gives another faction's with one 26 (**Verified**). Neither that 26 nor the 87 on one with an inventory in a town of
  the player's is modelled. The machine is made when the town registers, so a job on it finds its site after a load.

### Item furnace

`FurnaceBuilding` (function 14; KenshiLib 1ce4a16 names, bodies checked in our exe). Base data (**Verified**, probe): Item Furnace (`3959-gamedata.base`, research Weapon
Melting), functionality Furnace: `max operators` 0 (so automatic: `ProductionBuilding::vfunc_28` runs it with s = 1), `production mult` 0.25, `produces` Raw Iron 2000, no `consumes`.
- **Grid** (**Verified**, `setupFromData` `FUN_14029f980`): with no `consumes` it adds one input, section `in1` (bytes at `141694a78`), 12 x 7, no slot limit, stacks at least 10
  (`stackingBonusMin` 10, mult 1), level 0, rate 1. Slots 183 / 184 / 185 (input and output updates, rate limit) are empty, so the producer's draw does not run.
- **Active** (`incinerate` `FUN_140299790`, `+0x490`, **Observed**): the panel's button. Off with an empty grid: nothing. Off otherwise: on, level 1, output progress 0. On: off,
  level and progress 0, the items stay. The grid's section is disabled while on (`InventorySection::setEnabled(!active)`), then slot `0x318(active)`.
- **Burn** (`operate` slot 150, `FUN_140299fa0`, **Observed**): only while on, with an output and an input; state 2; amount as [production](#production) (x slot 167 when `+0x3bc` > 0:
  `+0x3bc` is the BUILDING's `power output`, made positive when `power capacity` > 0, and slot 167 is the generator's load share `GeneratorBuilding::vfunc_167` but 1 for the
  furnace's class (`FUN_1400f6d60`), so the term changes nothing; **Verified**, decompile of `FUN_14029e460` and the vtables); level -= amount, progress += amount; at level <= 0.001 or progress >= 0.999 the output gets (int) the grid's metal of
  Raw Iron (one `addItem` of that quantity), the grid is emptied (`clearAllItems`) and the furnace turns off. So a whole load burns in 1 / (0.25 x P x option) seconds at full health, whatever it holds.
- **Metal** (`getInputValue` slot 180, `FUN_1402a5f40`; constants **Verified** by disassembly): ITEM with `ingredients`: iron x quantity x 0.5; ARMOUR of `material type` 2 or 3
  (chain, plate): total coverage x 0.01 x (1 - `fabrics amount`) x 2, other armour 0; WEAPON: `getItemWeightSingle` (`+0x120`) x 0.2, within 0.5..5; anything else 0.
  Iron (`getIronAmountInItem` `FUN_1402a5750`, **Verified** by disassembly): over the record's `ingredients`, Raw Iron (`1866-gamedata.base`, a literal) adds its v0 x 0.01, any other
  ingredient its own iron, recursively, not times its amount. Total coverage (`FUN_14082fd80`, **Observed**): the run-time int `total coverage` = the sum of the armour's
  `part coverage` v0, the entry `101-gamedata.quack` x 1.5 (truncated), 100 when 0.
- **Panel** (`getGUIData` slot 40, `FUN_14030b750`, **Observed**): section 0xf is its own, every other section the producer's. `Total Metals:` int(metal x 10) x 0.1, Good from 1,
  else Bad; `Active:` a `Kenshi_Button2` line `OFF` (Main) / `ON` (Good), tooltip "Warning:" "Switching on will incinerate the entire inventory!".
- **Hauling**: `canHaveSomeOfThese` (slot 148, `FUN_14029cbc0`) accepts only `item function` 17 (severed limbs), so the AI's haulers bring it nothing else. Default task 26 LOOT_TARGET.
- **Save**: no override of the producer's keys, so `active` is not saved (a loaded furnace is off); the level is `consumption amount-0`, the progress `production amount`.

Meitou (`ProductionSystem.Furnace.cs`): the grid is the machine's `Storage` (saved as section `in1`), `Machine.Burning` / `BurnLevel`, the `IncinerateFurnace` command and the panel rows
on the player's furnace. Its inventory window shows the metal total and the Active control below the output bar (`OutputDataPanel`, #1797; the button where the selected-building panel has it, `ProductionWindows.ButtonsAct`) and draws the grid in the `in1` slot (disabled while on). Engine choices: the window grows to fit the grid, the input label and bar are left empty, a weapon's weight is its inventory unit weight, a burning furnace whose output cannot take the load's iron holds with status 1 (output full) until there is room (the original's `operate` has no such test), the status returns to 0 when it stops, the button plays `General_Click`.

### Resources

(**Observed**, `uses_world_resource_mining` `FUN_14029c670`, `uses_resources` `FUN_140a13540`,
`FUN_140a12ff0`.) The BIOME_GROUP at the position (areas map) names an ENVIRONMENT_RESOURCES record (`resources`);
field prefixes by MiningResource: `iron`, `stone`, `copper`, `carbon`, `water`, `farming`.
- WATER and GROUND: band = 1 between `<p> altitude min` and `max` (height y), ramping to 0 over `<p> altitude fade`
  below the min and above the max, else 0; value = band x `<p> mult` + `<p> min`.
- STONE: the coverage noise of [foliage](../formats/foliage.md) (`Foliage_NoiseHashC`, five octaves) at scale `stone noise
  zoom` x 1000, cutoff `stone noise cutoff`, boost 3 and cap 1 (**Verified** bytes `141f12ce0`/`ce4`), x `stone mult`.
- IRON, COPPER, CARBON: the nearest rock of that resource within 1500 (3D, squared 2.25e6): its yield x (1 - f),
  f = clamp((d² - r²) / (1500² - r²)), r = the rock's mean horizontal half-size, at least 25 (Meitou always 25: the term
  moves the result under 0.5% for rocks up to 100). No `resources` record or no rock: 0.
- Rocks are BUILDINGs with `is foliage` placed by the foliage system as a FOLIAGE_MESH's `building type` ("Iron
  Resource", "Copper Resource", "Stone Resource"; functionality 1 with the resource, not 27). **Verified** (`FUN_1406d2410`, `FUN_1400b64b0`,
  `FUN_14057cc70`): each placed copy of a mesh whose `building type` list has an entry gets the BUILDING of entry 0, found where it stands or
  made, only when the mesh's `collision` file is set (else the log line "Foliage object '...' with associated building '...' has no physics
  file" and no building; **Observed** with `meitou-tools objects`: Genesis's skeleton "Salvage Gather Resource" meshes have none); the factory gets the flag that makes it natural (+0xc0) whether
  or not it has `is foliage`, and neither reads `world resource mining`. So a rock whose mine a mod sets to 0 (Godsend's Resources: `Ore mine`,
  `copper mine`, read with `meitou-tools record`, #852) is still a rock, and its yield is 1 (`FUN_14029c670` returns before the natural branch).
  What a right click does is the building's class ([ui-input](ui-input.md)): `mine` and Operate for a mine. Meitou (`FoliageResourceNodes`) lists
  those rocks; every rock BUILDING of the base game and Genesis is a mine (**Observed**, `meitou-tools record`), and one of another class would
  not be picked (engine choice). **Observed**: probe `mine` under Godsend's Resources, yield 1, output growing. Level data also places
  `is foliage` buildings (1241 "Iron Resource" entries in the merged building lists, **Observed**). A rock is a natural site
  (Building `+0xc0`): its yield is `FUN_140a12ff0` where it stands, at least 0.1 (`FarmBuilding::vfunc_92` returns it):
  WATER/GROUND as above, STONE the stone noise x `stone mult`, else the resources record's `<p> mult` (0 when missing).
- **Rocks are mined like mines** (**Verified** data, gamedata.base): the rock BUILDINGs reference the player mines'
  functionalities (Iron Resource → `Ore mine`: Raw Iron, output 5, `production mult` 64; Copper Resource → `copper mine`:
  Copper, output 5, 72; both `stat used` 3, `stonemine`, special tool Pickaxe, `output per day`) with their own `output rate`
  (1.2, 1, rebirth.mod over the base's 0.45, 0.4), `max operators` (3, 2) and `build materials` (2, 3). So hand mining is `Task_OperateMachine` on the rock (**Observed**); the ore waits in
  the rock's output until the player takes it (**Observed** by the owner in play; no rock-specific transfer in the operate update). No
  rock has a saved state in two saves (253 zone files, **Observed**). Meitou
  saves a worked rock's machine and claim ([rock machines](../formats/save.md)); a reload emptying it was a bug (#596). Owner: `nofac` until a player character starts working it, then the player's
  faction ([selected building](ui-screens.md#selected-building), Rocks).
- A building that is not the player's (`FUN_140546dd0`: its owner's `+0x250`, the test also used by research
  upgrades and generator fuel) and is no natural site yields 0.5 where it would get 0; the player's yields 0 (Meitou: `ProductionSystem.Create`).
- The farm efficiency also reads the record's `arid`, `green`, `swamp` coverages (crop types 2, 1, 3).
- The prospecting window lists water, fertility, stone, iron and copper from `uses_resources` ([ui-screens](ui-screens.md#prospecting)).
- **NPC mines** (**Observed**, two saves of one game): NPC towns' mines have production states; Quarry Mine A 14 of 16,
  Quarry Mine B 16 of 18 and Stone Mine 8 of 8 with `production amount` > 0 (at most 0.19), none holding output items; Ore
  Mine 0 of 8; Ore Drill III (Automated) `resource mult` 0.5 (the not-player fallback). So NPCs work them (the town goal 43
  Staying home leads to 221 operating, [ai-tasks](ai-tasks.md#town-goals)). What empties an NPC mine's output: [NPC town machines](#npc-town-machines).

- **Rain collector** (function 26, `RainCollectorBuilding`, vtable `1416eca48`; **Verified**, decompile): a ProductionBuilding that overrides slot 109 (health x power share, `FUN_140296e00`)
  with `FUN_140298470` = that times the rain strength `FUN_140298400`: the current weather's `wetness` at the building (when the building is outdoors), 0 when the weather's
  `affect type` is WA_ACID. So an automatic collector (`max operators` 0) makes its `produces` only in rain, in proportion to the wetness (Meitou: `Machine.Rain`). Its state text (`FUN_140301410`): "Rain is being collected." / "It is not raining. Nothing to collect."; stat row "Rain strength: {int(wetness x 100)}%" (`FUN_14030b460`); Meitou does not show them.

### Copper drills

The game has no copper drill: the Ore Drills (2096, 2097, 2098-gamedata.base) snap only to `Iron Resource`, and copper rocks are mined by hand
(**Verified**, gamedata.base and rebirth.mod with `meitou-tools record`). Erei's data mod "Copper Ore Drills" (workshop 893422439, `Copper drill.mod`,
2019-01-05 file) adds three, which Meitou builds in (`CopperDrills`, run by `GameDatabase.Load` after the code mods' data phase) under the mod's ids
56977, 56978 and 56979-Copper drill.mod. **Verified** against that file (field diff with the merged base data): each is its tier's Ore Drill with
`building group` Copper Mine, its own name and description, `functionality` `copper mine` (42251, values 0,0,0), `snaps to` `Copper Resource`
(42249) and `upgrades to` the next copper tier; Drill II also has `select sound` 7, Drill III construction Iron Plates 20, Electrical Components 15,
Building Material 10 (the Ore Drill III's 15 and 10 swapped). The mod lists them in the `enable buildings` of Ore Drill (2099), Semi-Automatic Ore
Drill (64563-rebirth.mod) and Fully Automatic Ore Drill (64562-rebirth.mod), repetition 0. The mod also renames the Ore Drills "Iron Ore Drill" and
rewords their descriptions; Meitou leaves them as they are.

- Meitou fills in only what the data files did not set, so with the mod loaded its records stand unchanged, and a translation of it loaded without
  it (which creates the drills from their names alone) gets the rest. A drill whose functionality came from Meitou is in `GameDatabase.BuiltInRecords`.
- Setting "Copper drills" (Advanced, on by default, `World.CopperDrills`): off, the build menu and placement leave out the drills in
  `BuiltInRecords` (`ResearchState.Offered`), and so do the research screen and blueprint tooltips; drills already built keep working, and drills
  a data mod defines are offered either way.
- Erei's mod and its seven translations are covered mods (`CoveredMods.CopperDrills`): enabling one turns the setting on, with a notice.

### Stock town buildings

379 base-game BUILDING records with a `building category` are listed in no research's `enable buildings` (**Verified**, the merged gamedata.base,
Newwworld.mod, Dialogue.mod and rebirth.mod read through `GameDatabase`): the swamp towns' huts, platforms and walkways, the Lagoon and old houses,
the Metal Wallhouse and Warehouse, the Hive Commune Hut, tier V walls, old storage boxes and shop counters, cages, torches, furniture, and also doors,
wall pieces, signs, ruins, wrecks, nodes and town landmarks. Many carry placeholder costs no player ever paid (50 Building Material on every swamp
building, 300 on a stool or a partition, 120 on a fence).

- `StockBuildings` (run by `GameDatabase.Load` after `CopperDrills`) lists the complete, usable ones in the `enable buildings` of the research that
  unlocks the player's buildings of that size or use (Small House, Medium or Large Building Shells, Makeshift, Defensive or Strong Defensive Walls,
  the storage, furniture, cooking, brewing, lighting, imprisonment and corpse disposal research, Building Materials, Advanced Stone Mining,
  Scrap Tent; never a start research, which a start with its own research list never finishes). Left out: deprecated "old" buildings (Old Storm
  House, Old Small Shack, Old House, Old Stool, Old Bed, the four `(old)` storage boxes, and the two old shop counters), the Saloon, and the Hive
  Commune Hut with its three doorway plugs (retired `.STOCK` copies from earlier releases stay in the database unlisted so existing saves keep them),
  records with no walkable way in (Moor
  houses, Tallhouse, Raised House, Double House, Outpost Prison and the Outpost s- buildings), machines whose data does not do what they look like
  (indoor farms that grow wheat, ore mines with no node, electric lights that draw no power, oil machines with no function), pieces that look usable
  but have no function, signs, landmarks, pieces of other buildings (the Outpost Heavy Gate among them: its posts stand 230 to 337 above its origin,
  117 to 222 beside it), and broken records.
- A record whose own price is in line with the player's buildings of its kind is listed itself, so upgrade chains keep working (Defensive Wall and
  Gate IV to V, Stone Mine VI to VII, Basic Wall to Concrete Wall). One whose price is a placeholder, or whose name is a file name, gets a copy
  instead, id `<town id>.STOCK`, with every field of the record and its instances (snap nodes, use nodes, lights), a new price and, where it
  referred to another copied building, that building's copy (the Hive doorway plugs' `snaps to` the hut). A house's price is set against the player's houses by walkable floor area (Small Shack 5 Building
  Material, Storm House 16, Longhouse 24, L-House 35, Snailhouse 40); furniture, cages and machines copy the price of the player's piece of the same
  use. Records are never changed, so towns and their sale prices stay as the game has them, except tier V defensive wall and gate scale and vertex colours:
  **Verified** (`gamedata.base` and all 701 vanilla `*.zone` files), `Defensive Wall V` (`2940-Walls2.mod`), its Short/Connector/Wedge subsections
  (`3017/3020/3021-walls.mod`), and `Defensive Gate V` (`2935-Walls2.mod`) keep the same `link length` as tiers III and IV (300, 47, 255;
  `Wall5.mesh` Z length 300.0, `Wall5_Section1.mesh` 47.5 vs `Wall4.mesh` 304.8, `Wall4_Section01.mesh` 47.6) and appear in 0 of 701 zone files, but
  leave `scale` at 1 instead of 0.85 (tiers III, IV and `Defensive Wall Ramp V` all use 0.85). Upgrading IV to V in place at scale 1 stretches each
  segment 45 units into the next and Z-fights (#4050). `StockBuildings` sets their `scale` to 0.85 when it lists them and leaves records claimed
  by a mod's research or given another scale untouched. Lines built as tier V before v0.54.0 have their pieces 300 apart, so each changed record keeps
  a copy at scale 1 (`<id>.FULLSIZE`, in no research or menu; ramps snap to it too) and `FullSizeWalls` loads those walls as it: a wall whose end meets the
  next one only at full size, the wall that continues it, and the short pieces, connectors and wedges at its joints (#4113). A save names the game's
  own record, with the size in a [Meitou key](../formats/save.md). The tier V meshes also have vertex colours nobody finished: each wall piece runs
  from black at one end to white at the other, and walkway, gate and ramp are mostly black (tiers III and IV have none of it). The original multiplies
  the texture by them ([materials](../formats/runtime-materials.md)), so a row of walls would show a dark end at every joint. Engine choice (#4188):
  `StockBuildings` marks the materials of the walls it lists with the bool `meitou no vertex colours`, and `BuildingMaterial` draws those without them.
- Two lamps are repaired in their copies (engine choice, #4640). The Lamp Indoor Gas' collision file (`Indoor_Gas-Lamp_COL.xml`) is a hundred times
  its model's size (962 across, 3,018 to 5,755 up, against 9.6 across, 30 to 58 up), so no room ever held it: its copy has its own copy of the part
  (`<part id>.STOCK`) without a collision file, as the ceiling fans and carpets have none. The Flourescent Light's model already hangs 38 to 55 over
  its origin, yet the record has `ceiling placement`, which hung it above the ceiling: its copy stands on the floor's height as the gas lamp does.
- A building some research already lists, from a data file or a code mod's data phase, is left to that mod: nothing more lists it, nor anything of the
  table that refers to it unless that is a mod's unlock too; its copy is still made, so a save holding one keeps it.
- Setting "Research town buildings" (Advanced, off by default, `World.StockBuildings`): off, the build menu, placement, wall pieces and upgrades leave
  out every building the pass listed (`ResearchState.Offered`), and so do the research screen and blueprint tooltips; ones already built stay. The
  level editor never lists the copies (it lists the town records). A built copy is a record the original game does not have, so a save with one loaded
  there loses it.
- `BuiltInBuildings.Withheld` is the one test of whether a switch holds back a copper drill or a stock town building (`HiddenUnlock` for a research's
  unlock lists); the pass puts each building it listed and each copy into `GameDatabase.BuiltInRecords`.

## Crafting

Function 10, `CraftingBuilding` (**Observed** unless noted).
- **Lists.** The functionality's `item crafts` (v0 = finished items the output holds), `armour crafts`, `weapon crafts`
  (MATERIAL_SPECS_WEAPON models), `crossbow crafts`, `backpack crafts`, `robotics crafts`. For weapon types and model selection see below.
  The model's level is the `PLAYER_WEAPONS` manufacturer's `weapon models` v0 (Rusted Junk 5 ... Edge Type 3 80). `tech level` does not cap what comes out: the
  finish (`FUN_1402bcac0`) hands the factory only the record, the quality and the model (**Verified**, disassembly; #1069). Nor does it limit
  the list or the queue: the list (`FUN_1402bbd20`) asks only for the research, and the bench's field (+0x490, set to 100 by the constructor `FUN_1402be8e0`,
  to `tech level` by `FUN_1402b9aa0`) is never read (**Verified**, disassembly), so a mod's bench makes researched models above it (#3956).
- **Output section** (**Verified**, `FUN_1402b9aa0` code read): `out` is max `inventory footprint width` x max `inventory
  footprint height` (each taken on its own, at least 1) over the records of the item, armour, crossbow, backpack and robotics
  lists; a bench with `weapon crafts` adds every WEAPON record of the database. Meitou: `CraftBench.OutputWidth` / `OutputHeight`.
- **Queue item** (`FUN_1402b5ca0`): seconds = hours x G/24, progress, critical state (2 not rolled, 1 critical, 0 none).
- **Tick** (`CraftingBuilding::vfunc_150` `FUN_1402b5a40`), state 2 with a queue: amount = `output rate x production
  mult` (/ `max operators` when above 1, `FUN_1402b9aa0`) `x health x s x option x P x dt / seconds`, with no `output per day`
  division ([outputRate](#production), **Verified**; #1829). The critical is rolled at the item's first work: random < chance.
  Inputs drawn `amount x per-item` as for [recipes](#production); progress 0.999 makes the item (`FUN_1402bcac0`).
- **Inputs** (**Verified**, decompile of `setProductionItem` `FUN_1402bb470`, vtable slot 182): section k takes ingredient k at `ingredients` v0/100
  per item; with `overrides ingredients` or no ingredients, the bench's `consumes` at v1/100; a section past the list takes nothing and list entries
  past the sections (at most 2) are never charged. Then, for armour only, every section's amount becomes `total coverage`/100 (`FUN_1402b7800`),
  whatever the list's value, and a section whose item is Fabrics (`584-gamedata.base`, hard-coded) on a bench of 2 sections takes that x `fabrics
  amount`: armour with `ingredients` draws its own items, not the bench's. The tick (`FUN_1402b5a40`) takes amount x the item's material cost (item
  vfunc 102: a weapon's `material cost`, else 1) x per-item; Meitou folds the material cost into the per-item amount (`CraftBench.Recipe`).
  That per-item amount uses the record's ingredients or the bench's raw `consumes`, not the widened physical sections: Meitou snapshots the raw list as
  `MachineData.CraftConsumes` before `AddBenchSections` appends sections, so one recipe's added section is never charged as another's ingredient.
- **Input sections** (**Verified**, constructor `FUN_1402b9aa0`): each made record draws its `ingredients`, or the bench's `consumes` when it has
  none or the bench overrides them; min(largest count, 2) sections (at least 1), stacking minimum 5. Only when every record draws that many and all
  the same items do the sections start with the first record's items at their footprints; otherwise they start empty, each as large as the largest
  footprint of all drawn items (**Observed**, harness: the cooking stove's two are 5 x 5, Water's). Meitou: `CraftBench.PresetInputs`, `InputWidth`.
- **Output full** (`FUN_1402bcac0`; **Observed**, harness, cooking stove making Dried Gristle Flaps, stackable 1): the finished item goes into `out`
  (stacking minimum 1, mult 1) only while it holds less than 1; one item there sets status 1, "Output full", nothing more is made until it is taken,
  and the cook leaves: the running operate ends (its !63 fails). A job, or a new order, may then take the item itself through row 92 when it has
  room for it ([Blocked output](#blocked-output), read in the code, not watched in the original).
  Meitou (`ProductionSystem.OutputFull`): full once the output holds an item and no stack of the craft's item with room, or the craft's store.
- **Unused sections** (**Verified**, `FUN_1402bb470`): a section past the bound craft's inputs gets no item and is disabled (`InventorySection::setEnabled`,
  which refuses items) while it is empty; the window shows it as `-` ([Selected building](ui-screens.md#selected-building)). Meitou: `InputSlot.Idle`.
- **Leftover ingredients** (**Verified**, decompile; #1631). A recipe switch (`setProductionItem` `FUN_1402bb470`) only changes each section's filter: items
  of another record stay in the section. With two or more sections, when neither of the first two holds its new ingredient as its first item, their first
  items trade sections if either is the other's new ingredient, or if section 2 gets none, is empty and section 1 holds something; an item its new section
  cannot take drops on the ground at the building (`FUN_14054e630`). A drawn section whose first item is not its ingredient
  (`isAnyInputsInvalidType` `FUN_1402b5560`) turns status 2 into 0 (`update` `FUN_1402b5680`), the window shows "Invalid item!", and state 169
  `isMachineInputInvalid` (`FUN_1405975d0`, bench class 6) holds, which row 87 needs false; row 92 (`Task_EmptyMachine`) gives it.
  - **List** (`getItemsWeWantRidOf` `FUN_1402b5450`): the `out` section's first item, then each section's first item of another record than its
    ingredient (any item of a section with none). `isProductionFull` (`FUN_1402b5320`, state 63) is the list non-empty, unless `out` is empty and every
    listed item lies in a section with no ingredient.
  - **Take** (row 92 at the bench, `FUN_14033cd10`): the first listed record the town wants (slot 5, [NPC town machines](#npc-town-machines)) up to that count, else 1 of
    the last the character has room for, a unit at a time into its inventory. Row 92's desire (`FUN_1405a6860`) needs room for the first listed record, its state 82 room for the item being made (slot `0x550`); with no storage for them the operator keeps them ([Blocked output](#blocked-output)).
    A wanted record it has no room for ends the take: the task fails (`+0x26d`) and is planned again the same way, so the operator stays at the full bench.
    Meitou passes such a record over (`TakeWanted`; Fixes setting "Workers skip leftovers that don't fit", [optional fixes](../optional-fixes.md)).
  - **Source** (`FUN_14059d000`): a bench is a fill source of a listed record only while `out` holds an item (slot `0x558` `FUN_1402b5140`, the
    `out` section's units), so leftovers alone are no source; storage haulers (124) and machine fills then take them there.
  - **Carried leftovers** are no output of the bench (state 89 asks for the craft's item, slot `0x550` `FUN_1402b5610`), so the operator keeps them
    until the Ditch option or a full inventory (row 114) puts them away.
  Meitou: `InputSlot.Strays` (saved in their `in<k>` section), `ProductionSystem.Bind` / `SwapCrossed`, `RidOf`, `TakeRidOf` / `TakeWanted` (with
  AutoHaul; while a drawn section has leftovers, or with the finished items), `TakeToPack` (a full bench no storage serves), `BenchOffers` (`NearestSource`, `Offers`, the hauler's take), and the
  player can take them from the section. A section's same-record items count as one stack.
- **Partial levels** (**Verified**, `FUN_1402bb470`, `FUN_1402b8440`): the bench keeps a map item -> level (+0x520). A recipe switch first stores every
  section's level under its item, then each section taking an ingredient gets `map[item]` (0 when absent), so a half-used ingredient comes back when
  the recipe does. A save stores the sections' levels in the map, then writes each entry above 0 (k counts written entries only); a load fills the map
  (sids not in the game are skipped). The sections' own levels load from `consumption amount-<k>`. Meitou: `CraftState.Partial`, `ProductionSystem.Bind`.
- **Hours:** ITEM `production time` (default 4); crossbow / robotic limb `craft time hrs` / P (defaults 20, 10); weapon
  (`FUN_1402b76f0`) clamp(q² x 100 x `value`/300 x 2/P, 2, 32), q = level/100; armour (`FUN_140898e90`) coverage/100
  x lerp(q, 1, 5), at least 1, then hat x0.6, legs x0.45, shirt x3, boots x0.5; a piece without `part coverage` (most clothes) a flat 3 instead,
  whatever its slot; chain (`material type` 2) x2 for both. Constants **Verified** by the bytes, the flat 3 also by the Craft tab's estimates of
  26 Clothing Bench items (16 without coverage). `total coverage` (`FUN_14082fd80`): sum of `part coverage` v0, chest `101-gamedata.quack`
  x1.5 truncated, 0 -> 100.
- **Quality.** Armour (`FUN_14082e6b0`): tier from the int skill (20, 40, 60, 80 -> 1..4), +1 on a critical, at most 5;
  quality by tier 5, 20, 40, 60, 80, 95 (**Verified**, jump table). A robotic limb (type 111) or crossbow takes the same roll as
  its `level` (`FUN_1402bcac0` passes it to the item factory, whose limb and crossbow branches hand it to the Gear constructor;
  **Verified**, decompile). Critical chance (`FUN_1402b5900`): (skill -
  threshold)/50, none below 0; threshold for stats 8 and 38 the floor of the skill's tier (80/60/40/20, else 5), else
  the item level. A weapon whose level is above the crafter's skill, with no critical, comes out as a lower model
  (`FUN_1402bcac0` -> `FUN_1402bb020`, **Verified**: the player-weapons maker's highest model level at or below the smith's level and the queued weapon's level whose model the bench lists
  in `weapon crafts` and research has enabled; Meitou: `ProductionSystem.WeaponModel`, the bench's lowest model when none qualifies where the original takes a default record). A critical on a
  weapon takes, of the `PLAYER_WEAPONS` `weapon models`, the lowest v0 above min(item level, int skill), the first listed of equal ones, with no
  bench-list or research test; none above gives `913-gamedata.base` (Rusted Junk), so an Edge Type 3 (80) critical comes out Rusted Junk
  (`FUN_1402bcac0` -> `FUN_1402bb2b0`, **Verified**, decompile; Mk II 55 -> Mk III 60; Meitou: `CraftBench.CriticalModel`, #1553).
- **Crafter.** A finished craft that is Gear (armour, weapon, crossbow, robotic limb; Item slot `0x2c0` returns itself only for the Gear
  classes) gets the smith's name as its `crafter` (`FUN_1402bcac0`, **Verified**, decompile and vtables); ITEMs and backpacks get none. The
  tooltip's `[Crafted by X]` reads it ([ui-screens](ui-screens.md)). Meitou: `ProductionSystem.Finish`, #2389.
- **Research** `enable item`, `enable armour`, `enable weapon type`, `enable weapon model`, `enable crossbow`,
  `enable backpack`, `enable robotics` unlock crafts, v0 = the repetition that does it; `repeats` and `repeat mult`
  ([Research](#research) repetitions).
- **A weapon bench's list** (`FUN_1402bbd20`, **Verified** decompile): the research-unlocked MATERIAL_SPECS_WEAPON records (type 50, `FUN_14082f1b0`
  over the research's unlocked map) the bench's `weapon crafts` holds, each with the research-unlocked WEAPON types (type 2). A weapon type or model
  no research enables is never listed, so in the base data Edge Type 2 and 3 (enabled by no research; Edge Type 1 by rebirth.mod's) and the Iron
  Stick (a PLAYER_WEAPONS type no research enables) are never made to order. Of the models it then keeps only the highest-scored one
  (`FUN_1402b82a0`: the model's `PLAYER_WEAPONS` `weapon models` v0 plus that maker's `overall level`, the same for every model) and those whose
  `craft list fixed` is set (Refitted Blade, Catun No.3, Mk III and Edge Type 3 in the base data), and lists each unlocked type with those models,
  best first (**Verified**, decompile; a model scored the same as the lowest kept so far is dropped, which Meitou does not model: no base-game models tie). So once Mk II (55) is the best unlocked model, the
  Old Refitted Blade, Catun No.1 / No.2 and Mk I rows are gone and Refitted Blade and Catun No.3 stay. Meitou: `ProductionSystem.CanCraft` needs the
  type and model both enabled by a finished research. A type unlocked by `enable weapon type` need not appear in `PLAYER_WEAPONS`'s `weapon types`
  (**Observed**, #2112: all seven Training Swords types). `CraftOptions` leaves out a weapon option no research could enable (#1227), and
  `ProductionSystem.ListedModels` marks the rows of other models unlisted (`CraftOptionView.Listed`; still published, so a queued craft keeps its
  description), the first in the maker's list of models tied for the highest (#1773). The other lists are filtered the same way (**Verified**, disassembly of `FUN_1402ca390`, called from
  `FUN_1402bbd20` for `item crafts` type 4, `armour crafts` 3, `crossbow crafts` 0x6b, `backpack crafts` 0x2e, `robotics crafts` 0x6f): each entry of
  the list, in its order, kept when the research manager's unlocked records of that type (`FUN_14082f1b0`) hold its string id. So a record no research enables is never
  made, such as the base data's Thief Arm and Stable Arm (#1338). Meitou: `CanCraft` needs every kind enabled by a finished research, `CraftOptions`
  leaves out what no research could enable. The ITEMS list shows a recipe once its item is researched, including the type of a weapon whose model is
  already unlocked. Hidden options still supply the descriptions of saved queue entries. **Observed** (#1828): Workbench II listed Building Material,
  Gears and Iron Plates in Kenshi while Meitou also showed six unresearched items.
- **Save** (GAMESTATE_BUILDING, `vfunc_17`/`18` `FUN_1402b8440` / `FUN_1402b8ab0`): float `num crafts`, bool `repeat`,
  per queued k strings `current<k>` (item) and `currentExtraData<k>` (a weapon's model; for an ITEM or ARMOUR the material spec its `material` list
  names, "" when it lists none: **Observed**, 8 foods and 11 clothes queued in 1.0.65; one saved with "" is still made with its material), float
  `current prog<k>`, int `crit<k>`; partly drawn items as strings `craft partial item sid <k>` (item id), floats `craft partial item val <k>` and
  int `craft partial item size` (**Verified**, `FUN_1402b8440` / `FUN_1402b8ab0`): see Partial levels.
- **UI:** overview CraftTab (`CraftingStationsList`, `QueueItemsPanel`, `CraftQueue`, `QueueRepeat` "Repeat Queue",
  `QueueDescriptionPanel1/2`); the building window's `CraftingPanel` (`CraftingName`, `QueueButton` "QUEUE..."); its rows and slot ghosts: [Selected building](ui-screens.md#selected-building); the description of a hovered queue entry (State, ETA, Current Smith, Predicted Result, Material Costs, Critical Success Chance): [Craft tab](ui-screens.md#craft-tab).
- Example: Weapon Smith 2033, functionality 2035 (stat 7, tech level 25, consumes Iron Plates 5/100).

### Meitou crafting bills

The Meitou Crafting overview queues one bill per recipe click. A fixed bill starts at one unit, decrements on successful production, and stays
in its queue position at zero. A stock bill pauses at its target and resumes below the target, or at or below its optional unpause threshold.
The bench works the first runnable row and shows its output and progress. When none can run, operators stop and haulers stop fetching inputs.
With **Repeat Queue** ticked under the queue (the bench's own `repeat` flag, shared with the Faithful tab and the save), a fixed bill whose count is
made goes to the end of the queue at its full count (`CraftBill.Amount`, the count last set; an arrow moves it with the count, and a count taken to
zero ends the bill); ticking it starts the finished bills again. Engine choice: the original repeats each item of its one-item entries, so a bill
repeats its whole count, and a stock bill is not moved.
Stock counts use the selected bench's settlement and owner, including machine inputs, storage and
finished output, indoors and out (a bench or storage in a building belongs to the building's outpost).
An isolated bench uses its own premises. What its people carry of the goods its stock bills make counts too (`CraftBillStocks.StockOf`, #4316):
on a trip to a storage or machine there, for the machine the character works at when that uses it up, and for the character's own bench while no
storage takes it. Other character inventories and items on the ground are excluded.

The quantity arrows in the queue and **Details** change the value by 1 per click, 10 with Shift, or 100 with Ctrl+Shift.
Quantities stop at zero and the unpause threshold stays below the stock target.

**Details** edits the bill and lists the output's unlocks, record source and ingredient quantities. Its output previews show armour on a compatible
body or other items in their ground pose, alongside the inventory icon. The scrollable per-item and bill-total ingredient lists share inventory icons.
Bill totals multiply recipe costs and craft hours by the remaining fixed quantity or the current deficit to the stock target.
**Copy** and **Paste** on the overview
duplicate the selected bill's settings to a compatible bench and assign a new GUID. Saves store the GUID, settings and stock latch in indexed
`meitou bill ...` fields beside the existing queue fields. Legacy entries and the Faithful crafting overview retain their original queue behavior.

## Farming

`FarmBuilding` (ctor `FUN_1400e8420`, tick `vfunc_28` `FUN_1400e5580`, harvest `vfunc_150` `FUN_1400e59e0`, save
`vfunc_17`/`18`; all **Observed** by decompile). FARM_DATA fields (**Verified**, probe; Wheat Farm 25): `amount` 25
plants, `growth time` 22 h, `harvest time` 48 h, `death time` 8 h, `drought death time` 48 h, `drought multiplier` 0,
`death threshold` 0.4, `consumption rate` 2 /day, `harvest rate` 256 /day, `clear rate` 500 /day, `output per plant` 1,
`fertility effect` 0.25, `minimum fertility` 0, crop weights `arid` 0.5 `green` 1 `swamp` 0, `inside`; layout `spacing`,
`jitter`, `aspect`, `layout`, `plants` (FARM_PART meshes, see [farm plants](#farm-plants)). The farm has
the [layout's plant count](#farm-plants), not `amount`.
- **Setup**: water rate w = `consumption rate`/G x the biome group's `farm water usage` (Desert 8, most 1, Floodlands 0.1);
  harvest and clear rates / G; harvest time at least 1e-6; indoor = `fertility effect` 0; every input's rate is 1.
  Fertility factor F = `1 - (1 - f) x fertility effect`, 0 when f <= `minimum fertility`, f the GROUND resource
  (`FUN_1400e4320`, `vfunc_91`; **Verified** by decompile of `FarmBuilding::setupResources` `FUN_1400e82a0`, which calls `ProductionBuilding::setupResources` `FUN_14029c670` first and passes `getMiningResourceLevel` (`+0x46c`) to `FUN_1400e4320`, so a non-player farm whose ground resource is 0 gets `f = 0.5` before `FertilityFactor`); F is also the yield. Both the water usage and F apply to indoor farms too, with no indoor branch
  (**Verified**, `FUN_1400e8420`): their effect 0 gives F = 1 unless the ground is at or below the minimum (the shipped indoor
  FARM_DATA have `minimum fertility` -1, so never). The biome crop terms of the crop match C (`FUN_1400dfe10`) and the rain top-up read where the farm stands instead (slot 59 `isIndoors`: interior furniture inside a building, **Verified**), not `fertility effect` 0, which is a separate byte. The crop match reads slot 59 alone, the rain also the outside byte `+0x240`, so a hydroponic farm on an open roof is rained on and keeps C = 1 (the Deadlands' `polluted` resources have arid, green and swamp 0, so an outdoor farm there has C = 0). **Verified** by decompile: a ghost of interior furniture (`+0x109`, set from `is interior furniture` or `is node` by `FUN_1404debc0`) is valid only with every usage node over one building (`FUN_1404d69c0`, else "Must be placed inside a building."), which becomes its parent (`+0xd8`, `FUN_1404dba40`); the outside byte `+0x9c` is an upward ray test (`FUN_1409b7430` along +Y) that a rain collector must pass; the placement commit (`FUN_1404d72a0`) hands the new building that parent's interior layout and the parent whatever the outside byte (passed on as `+0x240`), the constructor (`FUN_14055ca90`) keeps the layout at `+0x238` and the parent's hand at `+0x80`, and slot 59 (`FUN_140547530`) answers either. So every player-placed hydroponic farm has C = 1. Meitou: `ProductionSystem.InBuilding` for C (#2933), `Machine.Indoors` (also not `Outside`) for the rain, set at creation and by the power tick; where a code mod closes the farm in (`IShelterSource`, `Enclosed`), C is 1 too (engine choice: the original has no such places). The ghost's popup keeps the flag (the ghost's parent is not read there).
- **Plants**: each has a growth g. Replant (`FUN_1400e48e0`): every g = -0.2 x U[0,1), `plant start` = their minimum,
  `plants harvested` 0, death d 0, clear progress 0, harvest progress 0, farm growth = `plant start`.
- **Tick**h = dt/(G/24): while the farm is not inside a building (slot 59 `isIndoors` null, **Verified**; or the byte at `+0x240` is set, treated as unset; the farm's own indoor flag, fertility effect 0, is not read, so a hydroponic farm standing outside is rained on; Meitou `Machine.Indoors`), rain fills the FIRST input's level by
  `wetness x w x rate x dt x 3` (to 1 at most; **Verified**: `FUN_1400e5580`, the 3 at `14168a254`). `wetness` is the weather record's `wetness`
  (0..1; the def field `+0x94` of the region's current weather at the farm, loader `FUN_1409de7b0`), not `rain intensity` and not times the weather's strength;
  any weather counts, acid included. Meitou: `WeatherHere.Wetness`, `ProductionSystem.FarmTick`. Water draw
  (`FUN_1400df4c0`): an input whose level is below `w x dt` takes one item from its section, or fails (level 0); then
  level -= `w x dt`. The draw comes before the growth branch and tests no stage, so a ripe, rotting or dead crop draws water as a
  growing one does (**Verified**, `FUN_1400e5580` call order; no farm function but the setup `FUN_1400e8420` writes the rate `+0x534`). Growth step `inc = h x F / growth time`, x `drought multiplier` when the draw failed, x health x
  powerSat when the building uses power. Farm growth < 1: each plant with -1 <= g < 1 gains inc; farm growth = the
  lowest such g, capped at 1. 1 <= growth < 2: growth += h / `harvest time` (ripe; at 2 it rots). Growth >= 2:
  d += h / `death time`. While 0 < growth < 1 and `drought death time` > 0: a failed draw adds h / `drought death time`
  to d, a good one takes it off while 0 < d < 0.6 with no floor at 0 (**Verified**, `FUN_1400e5580`; one step can leave d below 0, nothing clamps it later). d >= 1 or every plant harvested: replant.
- **Harvest** (an operator, skill factor s): when growth >= 1, d < `death threshold`, not every plant harvested and the
  status is not 1, harvest progress += health x powerSat x P x dt x s x harvest rate (no room test yet). At 1 the output
  section is asked for room for the item (**Verified**, `FUN_1400e59e0`): none sets status 1 and keeps the progress (the tick keeps 1 while the output
  cannot take the item, else resets to 2; the work function does nothing at 1). With room, ceil(`output per plant`) rolls give one item each with probability e (a do-while: 1 to 2 rolls
  for an output of 1 or 2; 0.5 gives one e-roll), then the fraction `output - int(output)` is rolled once against itself; the progress resets to 0, the plant's g = -10, `plants
  harvested` += 1; the work point moves to the next plant. A plant of zero items floats "Failed" over its operator, any operator, only while the GUI's
  shown flag `DAT_142133ae0` is set, whatever the floaters option: font 0 (small), colour (0.9, 0.9, 0.9, 0.9), 15 units up (**Verified**,
  `FUN_1400e59e0`, the `FUN_14073faf0` call and its literals), at any distance from the camera. Meitou: `ProductionSystem.HarvestFailed`,
  `FloaterKind.HarvestFailed` (#1044); within 4000 units only by default ([optional fixes](../optional-fixes.md#floaters-across-the-map-2192)).
  e (`FUN_1400dfe10`) = `clamp01(lerp(farming/100, 0.5, 2))` x C x F, C = sum of the farm's crop weights x the biome
  coverages (1 when slot 59 names a building, see Setup), farming the operator's effective stat (**Verified**: the 0.01 at `141682ad8` and the call order).
- **Clearing**: d >= `death threshold`: clear progress += health x powerSat x P x dt x s x clear rate; at 1 one plant is
  cleared as if harvested.
- **No water while the crop is due** (**Verified**, the farm's slot 149 `FUN_1400df280`): the empty-input test (state 62) is asked only while
  growth < 1 and d <= `death threshold`, or no plant is left. A ripe or dead crop is harvested or cleared with the water spent, so its worker
  needs no way to a well first (#4650). Meitou: `Machine.CropDue`.
- **Status** (`+0x468`): 3 growing with water, 0 no water, 2 harvestable or dead, 1 output full.
- **Save** (GAMESTATE_BUILDING, after the [production keys](#production)): floats `plant growth` (farm growth), `plant death` (d),
  `plant start`, `save time` (game hours); int `plants harvested`. A load with more than an hour since `save time`
  simulates the gap (`FUN_1400df6e0`); with no farm keys, the farm growth is `rand() / 32768` (`FUN_1409b1c10`, **Verified**, `FUN_1400e3de0`).
  The building factory (`FUN_140581770`) loads (slot +0x90, `FUN_1400e3de0`) before the farm's setup (slot +0x200, `FUN_1400e8ef0`), which
  replants at farm growth 0 and otherwise gives each plant g = farm growth + 0.2 x U[0, 1) (the 0.2 at `14168a4a8`), then -10 to the first
  `plants harvested` ones (**Verified** by decompile). So a farm with no keys starts at a random growth below 1, its plants spread over
  0.2 above it; the first growing tick sets the farm growth to the lowest plant. The base game's level files carry no farm keys for town farms (**Verified**: none in `rebirth/zone.21.42.zone`, Shark). The live tick tests no owner (**Verified**, `FUN_1400e5580`): a town farm grows, draws water and is rained on as the player's; only the catch-up ignores water for it.

### Farm plants

**Observed** by decompile unless marked: layout `FUN_1400e6230`, part counts `FUN_1400e7a70`, plant look `FUN_1400df360`,
harvest look `FUN_1400e4800`, replant `FUN_1400e48e0`, geometry `FUN_1400e4a20`, material `FUN_1400e70a0`, upload `FUN_1400e4540`.
- **Data** (**Verified**, probe of all 27 vanilla farm buildings): every FARM_DATA has `layout` 0; `spacing` 5 to 13, `jitter`
  0.3 to 0.7, `aspect` 1 outdoors and 0.7 for indoor farms. `plants` entries have v0 0 and v1 20 to 100 (e.g. Wheat 25 / 100,
  Cotton 50 / 100 / 100). FARM_PART fields: `mesh`, `material` (Crops_material, hempfarm), `scale start` 0.1, `scale end` 1,
  `scale variance` 0, `offset start` / `end` 0, `delay` 0 in every vanilla part.
- **Part shares**: v0 is a group, v1 a weight; each part gets `floor(amount x v1 / group total + 0.5)` plants, the rounding rest
  going to the group's last part with more than one. So `plants` is a fixed mesh mix (Wheat: 20 % Wheat1, 80 % Wheat2), not
  growth stages: a plant never changes mesh.
- **Positions**, n = `amount`, s = `spacing`. Layout 0 grid: `across` = trunc(sqrt(n) x `aspect` + 0.5) (at least 1) along the
  building's x axis, n / `across` (integer) along its z, centred on the building (constants 0.5, **Verified** by the exe bytes);
  each cell moved by (U - 0.5) x `jitter` x s on both axes. The plant count is `across` x (n / `across`), fewer than `amount` for
  e.g. Wheat 50 (49), Wheat 75 (72), Hemp 40 (36), indoor 20 (18) (**Verified** by the formula on the data). Layout 1: one plant at
  the building, the others at angle U x 2pi, radius s + U x U x sqrt(n) x s, x times `aspect`, z divided by it (0 becomes 0.001).
  Layout 2: uniform in a box sqrt(n) x `aspect` x s by sqrt(n) / `aspect` x s. Not `inside`: each plant's y is the ground's.
- **Meshes**: each plant takes one part per group: a roll in [0, n) walks the parts cyclically from the first (at most
  2 x parts - 1 steps), subtracting their shares; the first group part reached below 0 that has plants left is used. A plant also
  rolls r = rand / 32767.
- **Look** while g >= -1: f = (clamp01(g) - `delay`) / (1 - `delay`); scale = lerp(`scale start`, `scale end`, f) x
  (1 + (r - 0.5) x `scale variance`); height offset = lerp(`offset start`, `offset end`, f), minus death² x the tallest part mesh's
  top for a non-static part (static: scale and offset start = end). Harvested (g = -10) and replanting zero a non-static part's
  scale. Vanilla: scale 0.1 + 0.9 x clamp01(g); a dying crop sinks by d² x mesh height.
- **Shader** (**Verified**, `data/materials/deferred/foliage.hlsl` `farm_vs`, `foliage.material` `FarmPlants : StaticObject`,
  cull none, `FarmShadowCaster`): `plantData[256]` = 128 plants x (position - building, offset | scale, ±0.1 r, sin 37r, cos 37r);
  yaw basis dx = (sin, 0, cos), dz = dx x up; colour = lerp(white, `death colour`, saturate(death)) + 0.1 r, `death` =
  d / `death threshold` x 0.8; a static part has -0.1 r (darker) and no death tint. The mesh merges every plant's part mesh with its
  slot index (`BLENDINDICES`); slots are cumulative per part, capped at 127.
- **Material**: one per farm, from the `material` of the first plant's first mesh's part (`FUN_1400e70a0`), through the `FarmPlants`
  template with flags 0, so whatever the spec's `material type` the plants are alpha-tested on the normal map's alpha at `alpha threshold`
  / 255, drawn from both sides, coloured by the shader's colour (not vertex colours), with no dust or tiling
  ([runtime materials](../formats/runtime-materials.md)). **Verified** (probe): every vanilla farm's parts share one spec,
  `Crops_material` (type 0 DEFAULT) or `hempfarm` (type 2 FOLIAGE); the crop meshes have one submesh, no vertex colours and two generated
  LOD levels (user values 4000, 8000).
- **Mesh and entity**: the farm batch (`FUN_1400e4a20`, one per building record, shared by its farms) copies submesh 0's vertices and base
  indices of each part mesh `count` times, so it has no LOD levels; its bounds merge the part meshes'. Each farm's entity
  (`FUN_1400df140`) is static, visibility flag 1, the farm's material, attached to the building's node and shown by the
  building's own visible test; it gets no rendering distance (the part distance is set per part entity at creation in `FUN_14055f6e0`),
  and casts shadows (Ogre's default) through `FarmShadowCaster`. Its bounds are the batch's merged with every plant position.

### Unloaded zones

**Verified** (decompile, `ZoneManager::updateRendertimeThread` / `ZoneMapContent::threadedUpdate`): buildings update only in active zones; an
unloaded zone has no building objects. Per zone pass (`FUN_1409fb2b0`): objects whose vfunc 0x3e8 (needs update) is true always enter the ready list (Building: any sub-part busy; ProductionBuilding: busy, or not (flag +0x3a9 and no current job); FarmBuilding: always), idle ones only while a budget of 10 per call lasts, from a rotation cursor that then advances (**Verified**). Meitou updates every machine of an active zone each tick, dt-scaled (a difference, idle battery charge unverified). No building but the farm reads a saved time, so mines, wells, refiners, generators, research and crafting stop unloaded and do not
catch up.

**Farm catch-up** (**Verified**, `FarmBuilding::loadFromSerialise` / `timeSkip`): the farm saves `save time` (game hours) when its zone unloads
and on every save. On load, h = now - save time; if h > 1 and the farm is built, `timeSkip(h, ignoreWater = owner is not the player)`:
- Cycle C = G (`growth time` / fertility, no power factor) + `harvest time` + `death time`; position p from `plant growth` (0..1 over G, 1..2 over harvest time,
  then `plant death` x death time).
- Water m = min over inputs of level + item count; watered hours w = m / (rate x h), rate the per-second water rate (+0x534, as the live
  tick uses it) and h in game hours (it mixes the units and divides by h too, as written; w = h with no rate).
- h <= w or an NPC farm: p += h, death 0 (not added to); when p > C the harvested count resets and p wraps (`p - floor(p / C) x C`). Nothing replants (`FUN_1400e48e0` is not
  called), and the plants' own growth values, harvest and clear progress are untouched.
- Else p = (p + w) wrapped on C, Gd = G / `drought multiplier` (1e8, `DAT_1416888b0`, when that is 0) and the drought cycle Cd = Gd + harvest + death; p += h - w with no multiplier
  (drought stretches only the growth phase). With a `drought death time` DDT > 0: death = saved death + (h - w) / DDT (the saved death is not zeroed here); above 1 the harvested count
  resets, death keeps its fraction and p = that fraction x DDT; no replant. p then wraps on Cd; phases use Gd (p < Gd: growth p / Gd; then 1 + (p - Gd) / harvest time; else 2) and a
  position in the death phase ADDS (p - Gd - harvest) / death time to the accumulated death.
  The plants are not touched (**Verified**, `FUN_1400df6e0` writes no plant): while the growth is below 1 the live tick (`FUN_1400e5580`) sets it to the lowest plant again, so a catch-up inside the growing phase is undone by the next tick, a vanilla quirk Meitou keeps.
- A player farm then uses its water, per input: need = w x rate x the input's amount - level, the level zeroed; need > 0 removes the whole
  stack when it holds no more than need, else floor(need) items with the level 1 - frac(need) (**Verified**, `FUN_1400df6e0`).

Meitou: the *Production far away* switch ([simulation](../simulation.md)); Faithful applies the above while running (a farm out of the active
zones keeps its stamp and catches up when its zone is active again; generators burn no fuel unloaded).

## Research

**Null-town bench** (**Verified**, research contribution `FUN_14029b8d0`): the original's research-building tick
requires the building's town pointer to resolve before it contributes to the global research manager. A complete
player research bench whose saved town resolves to `NO_TOWN` therefore does not raise the research bench level.
Meitou applies the same `Town != 0` gate; the research state itself remains global.

`ResearchBuilding::vfunc_150` (`FUN_14029b8d0`, **Observed**): an operator of a player-owned bench posts event 8 with
`outputRate x upgrade x health x powerSat x s` (s from `stat used` 4, science); the dispatcher `FUN_1407b65b0` passes it
to `FUN_140836b70`: contribution k of the frame is x 0.6^k (counter `+0x174`, cleared with the rate readout by
`FUN_14082e690`), the queue's first item gains contribution x dt seconds and completes past
`hours x G/24`, hours = `time x 0.3 x 1.3^(level - 1) / option` (`FUN_14082ed10`). Benches: `output rate` 0.85, 0.9,
0.95, 1.0, 1.05, 1.1 (I to VI); functionality `tech level` 1 to 6; power 0, 0, -10, -15, -25, -30 (**Verified**, probe).
- **Levels** (**Observed**): the manager's tech level starts 1; each finished `is level upgrade` research of `level` L
  raises it to L+1 (`FUN_140830880`). A complete player bench raises the bench level to its `tech level`
  (`FUN_14029be00` -> `FUN_140834390`); it only rises: losing the best bench does not lower it, only the manager's constructor and the
  research load zero it (**Verified**, `FUN_140834390`, `FUN_140836cb0`, `FUN_1408360f0`). Available (`FUN_1408333b0`): not `blueprint only`, not finished or queued,
  `level` <= tech level, requirements met leniently (`FUN_140832fa0` with its flag set, **Verified**: a RESEARCH finished, another record
  unlocked, or else that record's own `requirements` all met strictly, one level, an empty list passing; blueprint learning `FUN_1402b65d0`
  checks strictly), no unmet requirement `blueprint only` (`FUN_140830490` with its flag set, **Verified** by decompile: Nodachi stays hidden until Katanas
  is learned), grouped by `category`. Blueprint rows (`FUN_14049a4c0` at `14049a64f`) and the queue validation loop (`14049a560`, run right after a queue click `1404978d8`) call `Research::checkRequirements_andQueue` (`FUN_1408359e0`, **Verified**, disassembly of 1.0.68 `kenshi_x64.exe`), which checks both cost (paid or held in benches) and that every prerequisite is finished/unlocked or already in the queue (`isQueued` `14083609f`): rows with an unqueued, unfinished prerequisite stay red and cannot stay in the queue, and cancelling a prerequisite drops any queued dependents (#1804). **Verified** in the original (1.0.65 through the Kenshi harness, a save with only the default start
  research): Smithing lists Hats and Headgear, Basic Weapon Grades and Simple Clothing Types beside their unfinished Clothing Manufacture and Basic Weapon
  Smithing. Meitou does the same (`ProductionSystem.Available`, `ProductionSystem.MetForQueue`, `ProductionSystem.CancelQueuedResearch`).
- **Queue** (`FUN_1408348a0`): needs `level` <= bench level (`FUN_140830a30` names the missing level) and the cost
  paid (`FUN_1408343c0`): `cost` items (of the repetition, below) summed over the inventories of the
  player's research benches (**Verified**: `FUN_14082e750` runs a `BuildingFinderNearestAllies_Function` at the position of the camera focus node
  (`FUN_1407f2960`, the position the zone load centres on), `FUN_1409fc450` visits the building cells within +-1 of its cell (`floor(x / 4608)`, the zone grid), the finder keeps
  buildings of function 3 owned by the player (`FUN_1408ca830`, `FUN_1408ca5d0`); the finder's +0x40 = 3 is the function it requires; its +0x18 = 8 is read by neither the cell walk nor the tests) in those
  3 x 3 zones, counted by `FUN_14082e810` and removed by `FUN_14082e900`; a paid id is remembered and never charged again. Meitou: `ProductionSystem.Benches`, the zone
  of the last `FocusCommand` (including any pending due one queued while paused; sent when the camera moved 50 units; on a multiplayer server, the 3 x 3 zones round any present seat of that faction; derived, not saved; none, as in headless runs: every bench), so a camera in another zone sees no bench. Partial progress is kept when an item leaves the queue.
- **Repetitions** (**Verified**, loader `FUN_140834b70`, `FUN_1408320a0`; Meitou `ResearchData.CostAt` / `TimeAt`, `ResearchState`): a research
  with `repeats` R > 1 gets copies "name 2" .. "name R" (repetition j = 1 .. R-1) beside the base (j = 0), so it is finished max(1, R)
  times in all. Copy j is the base record copied with string id `<id>.<j+1>` and name `<name> <j+1>` (the exe's "." and " " separators),
  int `repetition number` j (the base 0), and the record before it (the base or copy j-1) added to its `requirements`, so it is offered once
  that one is finished; the save's `finished<k>`, `current<k>` and `paid<k>` hold the record's string id (`FUN_1408310b0`), so a copy's. Meitou counts
  repetitions on the base id in memory, maps `<id>.<j+1>` copy ids on load and writes them on save (`ResearchSave`), and shows repetition j's name, unlocks and that requirement (`ResearchData.NameAt` / `UnlocksAt`, #1680).
  Repetition j has factor f = max(1, `repeat mult`^(j-1)) (1 for j = 0 and 1); each `cost` count c becomes max(trunc(c x f), c + j) and
  `time` trunc(time x f), which the hours above read. Mult 2, c 10: 10, 11, 20, 40, 80.
- **Enable lists per repetition** (**Verified**, `FUN_140834b70` calls `FUN_1408320a0` for every research with `repeats` > 0, repeats 1 included, on the base as repetition 0
  and on each copy; `FUN_140831e60` runs it over `enable buildings`, `enable weapon type`, `enable weapon model`, `enable armour`, `enable item`, `enable robotics`,
  `enable crossbow`, `enable backpack`): an entry's v0 is the repetition that unlocks it and v1 a level floor. Repetition j keeps the entries with v0 = j (others are removed
  from that record, so v0 at or above `repeats`, or below 0, never applies) and raises its `level` to at least their v1. The record's `level` is what the
  queue test (bench level), availability (tech level, `FUN_1408333b0`) and the hours (`FUN_14082ed10`) read, so the next repetition can need a higher bench. With `repeats` 0
  nothing is filtered or raised: every entry applies when the single record completes, whatever v0 (base data: Advanced Medicine's "Advanced First Aid Kit" 1,4,4 and
  Heavy Generator Theory's "Generator II" 1,4,0). Meitou: `ResearchData.LevelAt`, `ResearchState.Refresh` (crafts), `ResearchGate.Unlocked` (buildings). The blueprint tooltip's tech level still reads the
  record's own `level` (the original's base record carries the repetition 0 floor; only matters for a repeating research with a blueprint).
- **Complete** (`FUN_140834550`): leaves the queue, joins the finished set, `improve buildings` applied
  (`FUN_140831a60`, the research's own fields for each listed building: `production mult` replaces the building's, so the
  last finished wins; `power increase` and `power capacity increase` add; lookup `FUN_14082ec70`, default 1, 0, 0), lists
  rebuilt, message "Research complete: {1}", sound `Thing_Complete`.
- **Tech levels** (**Verified**, probe): Tech Level 2 time 4 (6 Book, requires Small House), 3 time 10 (10 Book),
  4 time 16 (4 Ancient Science Book), 5 time 24 (8 Ancient Science Book), 6 time 32 (2 AI Core), each after the previous.
- **Save** (RESEARCH record, `FUN_1408310b0` / `FUN_1408360f0`): floats `num currents`, `num finished`; strings
  `current<k>` (queued id), floats `current prog<k>` (seconds), strings `finished<k>` and `paid<k>` (the paid ids; the prefix
  at `14171dd08` is "paid", **Verified** by the exe bytes).
- **UI**: the overview window's ResearchTab (`ResearchTypeList`, `ResearchQueueList`, `ResearchBenchMessage`, description
  panels); the bench's `Kenshi_InventoryResearchWindow` (`ResearchButton`); HUD `ResearchProgressBar`; header
  caption "RESEARCH - LEVEL {1} (CURRENT RATE: {2}x)" (`FUN_140494af0`); see [Research tab](ui-screens.md#research-tab).

### Blueprints

- **Item** (**Verified**, `BlueprintItem` constructor `FUN_1402b78a0`, item factory `FUN_140580750`; KenshiLib 1ce4a16 names): no BLUEPRINT (90) record
  exists in the data. A blueprint is an item made from a RESEARCH record: the factory turns a RESEARCH (as the record, or as the company or material) into a
  `BlueprintItem` whose look is the research's `blueprint item` ITEM, else `BLUEPRINT_ITEM` (weight 0, 1 x 1, no stack, function 11), and whose manufacturer slot
  (`+0xc0`) is the research. Its `value` (`+0x1e8`) is the research's `money`; prices in [economy](economy.md) section 5. Shops get them from VENDOR_LIST `blueprints`
  and the gear lists (economy Unknowns, list table); saves in [save](../formats/save.md).
- **Gear research** (**Verified**, `Research::_setup` `FUN_140834b70` -> `_createBlueprintsFor` `FUN_1408324f0`): at start every ARMOUR, CONTAINER and CROSSBOW
  gets a RESEARCH `<item id>.TECH.1`: a copy of `RESEARCH_TEMPLATE` (base data: level 1, time 12, Smithing, `blueprint only`), named as the item, `blueprint only`
  true, `money` = trunc(ItemValue(item, quality 40, no category row) x `blueprint price mult`), `enable armour` / `enable backpack` / `enable crossbow` = the item,
  `blueprint item` = `BLUEPRINT_ITEM_ARMOUR` (armour) or `BLUEPRINT_ITEM_GEAR`. Base data: 165 such records, `money` 0 only for the three shackles (**Verified**, test).
- **Learning** (**Verified**, `BlueprintItem::learnResearch` `FUN_1402b65d0`): right click in an own window ([ui-screens](ui-screens.md#6-inventory-trade-dialogue-build)).
  Requirements unmet (`checkRequirements` `FUN_140832fa0` with no level or cost test: each `requirements` RESEARCH finished, each BUILDING unlocked) posts
  "Failed to learn from blueprint: Technology requirements not met"; finished before (the finished set, any repetition) "Research already known"; both keep the
  item. Otherwise `completeResearch` (as above, message and sound included) and the item is used up. Tech and bench level play no part.
  "Known" is that one RESEARCH record (`FUN_14082f300`), so each gear record's blueprint is learned on its own, a recoloured twin too, and a
  finished research that enables the same gear does not count (**Verified**, harness 1.0.65, Re_Dev blueprints without a bench: Armoured Rag
  Skirt learned, then Armoured Rag Skirt (colored) still learns; with Plate Armour Crafting finished, which enables the skirt through rebirth.mod,
  the skirt's blueprint still learns; a second Armoured Rag Skirt blueprint says "Research already known" in its tooltip and on a right click).
  Meitou reads for the clicking character's faction. Multiplayer's Learn in place keeps shared blueprints and clears carried copies
  ([loot-recovery](loot-recovery.md#learn-in-place)).
- **Tooltip** (`FUN_1407ab430`, **Observed** by decompile): the research name and "Research Blueprint" (Title), the item rows, then the first match of: finished
  before, "Research already known" (Title); `level` above the player's bench level (`uses_level` `FUN_140830a30` answers the level, else 0), "Needs research bench level {1,num}"
  (BadBright); requirements met strictly (`uses_requirements` = `FUN_140832fa0` with the lenient flag clear, **Verified**: the check learning makes, not the research list's), "Right-click to learn tech" (Title), else "Cannot learn this yet" (BadBright). Then `Tech Level` (ink) with the `level` (Main),
  the prices, `Requirements:` with the `requirements` names (cyan `#14ffdc` when finished, else BadBright; the first in one row, the rest ", "-joined in a second), and a row per
  `enable buildings`, `enable weapon type`, `enable weapon model`, `enable armour` and `enable item` reference (`FUN_14079a890`): "New Building:", "New Weapon Class:",
  "New Weapons Grade:", "New Armour Type:", "New Items:", the name in Good. Meitou: `BlueprintRows`, `UnlockRows` (a row per requirement).
- **Starting blueprints** (**Verified**, `CharacterHuman::setupInventorySections` `FUN_14062c4e0`): after the weapons and before the `inventory` list, a
  new character gets one blueprint (quantity forced to 1) of each RESEARCH in its CHARACTER `blueprints` list whose v0 is above 0. Base data: the settler
  (Wheatstraw Farming) and Savant (Skeleton-Human Transformation Bible), both v0 1. Savant's blueprint unlocks the Peeler Machine with no
  prerequisites (**Verified** in the base load order, RESEARCH `1534079-rebirth.mod` lists the machine in `enable buildings` and no `requirements`).

## Power

**Observed** unless noted. Per building: `power output` (generator output, battery rate, consumer draw when negative)
and `power capacity` (battery store, "in seconds" per fcs.def), plus research ([improvements](#research)).
- **Power toggles** (`UseableStuff::getGUIPower` `FUN_140307bf0`, **Verified**): for a player-owned machine whose power figure is not 0, the selection panel's bottom part (section 6)
  gets, for a consumer, a "Battery" toggle (`_recievesBatteryPower`, tooltip "This machine will run off of battery power if the main generators should run low or break down."
  / "...will NOT run off..."), then for every such machine a "Power" toggle (`powerOn`; "This machine is switched On" / "This machine is switched {1}Off"). A click
  (vfunc 161 `FUN_140297a60`, shared by every machine class) flips `powerOn`, sets the Wwise switch `Generator` to `On` / `Off` and posts `UI_Generator` on the GUI object. Both toggles
  are switch lines (`Kenshi_TickButton2`, [ui-screens](ui-screens.md) "Switch lines"); the `{1}` of the Off tooltip is the Title colour tag. Meitou: `SetMachinePower`.
- **No outpost** (Meitou only): a consumer whose building is NO_TOWN (`Machine.NoTown`) shows `Outpost: None` (Bad) among its
  power lines, with a tooltip telling the player to rebuild it inside the town range ring. On no frame its demand stays 0, so the
  original draws no Power line and gives no hint.
- **Kinds** (registration `FUN_14092da80`, from switching on `vfunc_99`): capacity > 0 a battery, else output > 0 a
  generator; output < 0 a consumer. Function 5 without `consumes` is a wind generator, otherwise fuelled; batteries
  (23) share the generator class (factory `FUN_14057cc70`).
- **Generator output** (`GeneratorBuilding::getPowerOutput`): health x (output + increase) when switched on (`power on`) and
  fuelled for a player owner ("Out of fuel" otherwise; NPC output ignores empty inputs, [below](#npc-generator-state)); **Verified**
  `FUN_140297760`, health the construction fraction. A battery's output is the same health x rate while it holds charge,
  and its capacity health x (capacity + increase) (`FUN_140297650`). Meitou the same (`ProductionSystem.Output`, `Capacity`).
- **Wind generators** (**Verified**, decompiled): output = the share x the above, 0 when below 1 (`WindGeneratorBuilding::getPowerOutput`); the share
  (`PhysicsCollection::getWindRotationPower`) is the first ROTATION_WIND_SPEED part's wind share ([rotating parts](#rotating-parts)) among the parts the placement actually spawned (FUN_140848950 spawns only the chosen random-group parts, so the rotor depends on the position's seed; Meitou: `WorldObjectLayout.WindRotor`, per machine), 0 with none or without
  the building's physics collection (render entity) loaded. Meitou gives every built one its share from the scheduled wind of the weather region at the site.
  Sound intensity = the share. State (`getGUIState`): the production state, then "No Wind" ("There is currently not enough wind to drive the
  machine.") while the share is 0. Panel (`getGUIPower`), only with rated output (`getMaxPower`: `power output` + research) above 0: section 4 (the condition
  panel) rows `Wind`, `{int(share x 100)}%` with the share as the bar's first layer, tooltip "The current amount of wind." and, with a ROTATION_WIND_SPEED
  part, a new line "Operating wind speed is between {1,num=fix,p=2} mph and {2,num=fix,p=2} mph." (wind min, max x 0.22369362;
  Meitou follows the Speed units setting: km/h x 0.36, `WindUnits.Range`); `Power Output`, int(output),
  output / rated as the second layer, tooltip "Power is switched off." when off, else "Power output is at maximum." unless output <= rated − 1, then "Power output
  is running at reduced efficiency due to damage." when the share is above 0 (so also in light wind) or "Currently not enough wind to generate any power".
  Meitou names the cause instead of always blaming damage (`BuildingSelection.WindOutputTip`): with wind but a share below 1, "Power output is
  reduced by light wind." at full condition, "Power output is reduced by damage and light wind." when also damaged; the damage line only in full wind.
  Section 6 (stats): `Wind Speed` `{1,num=fix,p=1} mph` of the region's wind at the building, tooltip "The current wind speed". Meitou
  (`PlayerInterface`): the same for the player's built wind generators, in the Speed units setting's unit (`WindUnits.Building`: km/h x
  0.36 when km/h), `Wind` in the green layer and `Power Output` in the yellow one ([layers](ui-screens.md#selected-building)), the rows after
  the condition row (order **Verified**, below), the state words and tooltips per [ui-screens](ui-screens.md#selected-building) (slot 114).
- **Generator and battery panel rows** (**Verified**, decompile and disassembly: section 4 of slot 40 `FUN_1402ffeb0`, shared by the
  GeneratorBuilding and WindGeneratorBuilding vtables, calls slot 114, slot 115 (Condition and, while unfinished, the material rows), then slot 153
  `getGUIPower` with no completion or owner test; GeneratorBuilding's slot 153 is `UseableStuff::getGUIPower` `FUN_140307bf0`). Every row below is
  in the yellow layer; each value is `{1,num}` of an int; rated = `getMaxPower` (`FUN_1402976a0`, `power output` + research, no health).
  - Battery (raw `power capacity` +0x3c8 above 0): `Power In`, int(+0x3c0) over rated, tooltip "If the battery is charging this is the amount of
    power it is consuming."; `Power Out`, int(+0x3b8) over rated, "The power output when the battery is in use and being drained."; `Power Stored`,
    int(charge +0x3c4) over its capacity now (`FUN_140297650`), "The amount of power currently stored in the battery for use in emergencies.". The
    town frame (`FUN_14092cd60`) zeroes both flows each frame; charging adds the battery's grant to +0x3c0 (slot 165 `FUN_140297a30`); draining
    (`FUN_1402978d0`, its float the battery's output x drawn / all batteries' output, disassembly at 0x14092d33b) sets +0x3b8 to that drain and
    +0x3c0 to its negative, so `Power In` reads negative while the battery drains.
  - Fuel generator (capacity 0, rated above 0): `Power Output`, int(slot 166 output) over rated, tooltip "Power is switched off." while `power on`
    (+0x3b5) is clear, else "Power output is running at maximum." unless output <= rated − 1, then "Currently out of fuel, so power output is zero"
    when an input is empty (slot 149) or "Power output is running at reduced efficiency due to damage."; `Fuel Consumption`, int(load x 100) with
    no percent sign, the load (slot 167 `FUN_1402fdd80`) as the bar, tooltip "Fuel is being burned at {1,num}% speed. It will be used up more slowly
    when less power is being used" with the same number. The load divides by the raw `power output` (+0x3bc) and reads the frame of the
    building's town (`FUN_1400f6c20` → `FUN_1409f9100`: its root's town handle, else the town nearest its position, `FUN_140927f10`; the Town's
    slot 77 `FUN_140951fb0` returns itself); with no town it is 1, with no generation in the town 0.
  - `power on` (+0x3b5) is written only by slot 99 (`FUN_1402973f0`; the field-write scan finds no other writer; completion, the switch `FUN_140297a60` and the
    load `FUN_1402a1750` call it); the UseableStuff constructor
    (`FUN_1402a0900`) leaves it 0, so a site never completed reads switched off; completion (slot 72 `FUN_140562340`) calls slot 99 with 1.
  - Section 6 (slots 186, 155 Workers, 154 Efficiency, 153 the `Power` switch) has no completion test either. Efficiency's power factor is slot
    109 (`FUN_140296e00`, **Verified**): 0 when slot 164 is false (always true here), else the grant +0x3c0 over the demand (slot 163
    `FUN_140299630`) when that is above 0, else 1, times health. A fuel generator asks nothing, so it reads health x 100% (a finished one without
    fuel 100%, an unfinished one 0%); a battery below its capacity now asks its whole |output + increase|, so an empty idle one reads 0% (Bad), a
    charging one its grant's share and a draining one a negative share (its +0x3c0 is the drain's negative); a full one asks nothing.
  Meitou: `BuildingSelection.AddPowerRows` from `PowerView` (`Rated`, `Output`, `Granted`, `Charge`, `Store`, `Usage`) for the player's
  generators and batteries and a town's generators and battery banks, after the condition and material rows; a fuel generator or battery site
  gets its machine when placed, switched off until completion switches it on (`ProductionSystem.Unfinished`, `ConstructionSystem.Finish`), and
  shows its lines under the site's word unless the class has its own (`Out of fuel`); Efficiency's factor is `Machine.PowerShare`.
  **Observed** in the original and in Meitou on the same scene (a player outpost with all research done, a finished Generator II with no fuel,
  an empty Battery Bank in a shack, and an unfinished site of each): `Condition`, `Power Output` 0, `Fuel Consumption` 0; `Condition`,
  `Power In` 0, `Power Out` 0, `Power Stored` 0; the unfinished ones `Condition` 0 and the material rows before the same power rows, the
  status `Out of fuel` (generator) and `Under construction` (battery). Their stats panel carries no power, fuel or charge line: `Workers:` -,
  `Efficiency:` (100% the finished generator, 0% in Bad the battery and both unfinished sites), `Max efficiency:` 100% and the `Power` switch,
  off on both unfinished sites. The battery's info panel reads `Town:` the outpost, as its shack's.
- **Demand** (`vfunc_163`, `FUN_140299630`): a consumer's |output + increase|, x operators (+0x3e0; a bed's occupants, **Verified** `FUN_1400f7bf0`; Meitou `ProductionSystem.Users`) / raw `max operators` when that is above 0, only while slot 164 holds (a
  lamp outdoors by day wants nothing); a farm (`FUN_1400df330`, **Verified**) always its whole |output + increase|, no operator share and not
  asking `power on` (Meitou the same); a
  battery's rate while below its capacity health x (capacity + increase) (`FUN_140297650`).
- **Town frame** (`Town::vfunc_87`): consumers sorted by ascending demand (`FUN_140927350`); each takes
  min(demand, supply left / consumers left). Consumers left short with `gets battery` are counted; if batteries were in
  use the previous frame (town `+0x470`) they share the batteries' output the same way. With no supply left the
  batteries drain by what was drawn (`FUN_1402978d0`) and the town enters battery mode; with a surplus it leaves it and
  the batteries charge from it, each at most its rate: in stored order each battery takes min(surplus left / batteries still to come, its rate), the count falling by one for every battery, switched off or full ones included (**Verified**, `FUN_14092cd60`; the switch byte `vfunc 0x228` and "rate 0 when full" are engine readings, **Observed**). Factor = granted / demand (1 with no demand), x health
  (`vfunc_109`); production, crafting, research and farm growth are scaled by it.
- **One town per call** (**Verified**, `FUN_14092d850`): the world's per-frame update collects every eligible town (`vfunc 0x270` == 0) and calls `vfunc 0x2b8` (the frame above) on the one at a static cursor (`DAT_14213543c`, incremented first, wrapped to 0 at the count) per call; the other towns keep their last grants. The call rate is not decoded. Meitou `ProductionSystem.ShareTowns`: one grid town per production pass in ascending number, and with more than 30 of them as many as it takes for each to have its turn once in 30 ticks, so a lamp switched on in one of a server's hundreds of bases lights up within a second (an engine choice for the cadence); batteries of every town still integrate their last grant each pass. Its grids are the player towns, the NPC towns a player machine resolves to and the NPC towns whose houses' layouts hold a battery bank ([NPC town machines](#npc-town-machines)), each NPC frame with its town's generators and draws.
- **Fuel** (`vfunc_183` on generators): inputs drawn as a producer's, x the load (`GeneratorBuilding::vfunc_167`):
  output / rated x (battery charging + consumer demand) / all generators' output, at most 1 (the panel's `Fuel Consumption` row).
- **Battery store** (`vfunc_27`): += flow / rate x dt, clamped to 0..capacity. A new battery holds 0 (the GeneratorBuilding setup `FUN_14029e460`
  clears `+0x3c4`; **Verified**), so a generated interior's battery banks start empty. **Observed** (the owner's saves): NPC layout battery banks are
  saved at 0 or 60, e.g. one save's Stack Power Station at 60 and Holy Military Base's three at 0; Meitou's frames match both (Stack: generators 300
  with its houses' Small Generators, draws 154, the bank stays full; Holy Military Base: no standing generator, the banks stay empty).
- **Efficiency and "has power"** (the sound emitter's inputs, [audio](../audio.md#point-emitters)): slot 108 = operators / raw `max operators` x `vfunc_109` x `vfunc_119`, with
  `vfunc_119` = yield (`vfunc_92`) x the BUILDING's raw `output rate` (`+0x1a8`) x the research production mult; `FUN_140299370` is true for a generator (fuel and switch ignored), a building drawing nothing,
  else `power on` and the town's generator output (`Town::vfunc_87` `+0x474`) above 0 or battery mode with batteries' output (`+0x480`) above 0. Town `+0x47c` is the consumers' total demand. The town panel also reads +0x484 / +0x488 (taken to be the batteries' drain / charging this frame) and +0x48c / +0x490 (their charge / capacity) (**Observed**, `FUN_140727380`; [Town panel](ui-screens.md#town-panel)); Meitou sums them per town (`TownPower`).
- **Switch** (`FarmBuilding::vfunc_161`): flips `power on` (slot 99), then the `Generator` switch `On`/`Off` and `UI_Generator` on GUI object 110.
- **Save** (building `vfunc_17`/`18`): bools `power on`, `gets battery`, `broken`; float `batterycharge`.
- **Broken machines** (**Verified**, decompile and writer scan, 2026-10-26): `broken` is UseableStuff `+0x3b6` (`setBroken` `FUN_1400f6d10`, a no-op for plain buildings), set by every
  dismantle step (`Building::addDismantleProgress` `FUN_1402a2860`), cleared by a build step that leaves progress above 0 (`addConstructionProgress` `FUN_1405595a0`), by setting progress above 0
  (`FUN_140559ad0`) and by completion (`FUN_140562340`); also loaded (`FUN_1402a1750`). Every dismantle step also leaves the building incomplete (it drops to
  target − 1 and clears +0x160 first), so a machine is broken only while unfinished. Readers (**Verified**, scan of `+0x3b6` and its getters, slot 97 `FUN_1400f6d00`
  and slot 34 `FUN_1400f6d20` of the machine classes; plain, wall and gate buildings return 0):
  - Slot 114: every class's chain asks slot 97 before completion (`FUN_140300090`; Building / Storage / Useable / Light / Research `FUN_1402fe040`; Turret
    `FUN_1402fe430`; Crafting `FUN_1403016a0`; Farm `FUN_1400e0310`; RainCollector `FUN_140301410`): `Broken` (Bad) instead of Under construction; a
    generator's, battery's or wind generator's own word is set after the chain and still wins ([ui-screens](ui-screens.md#selected-building), slot 114).
  - `Task_UseTurret` (`FUN_1403474f0`): a broken turret cannot be manned ([combat](combat.md#turrets)); unfinished ones cannot be anyway.
  - Context menu (`FUN_1407a6bc0`) and hover (`FUN_1407fc6e0`): 95 REPAIR / `spanner` only for a complete broken building, which never occurs (above).
  - Locks (`FUN_140297d60`, `FUN_1402aa590`): a lock whose owner (+8) is broken counts as broken; for a cage or safe being dismantled.
  - Slot 34 (RootObject "disabled": dead or unconscious characters, broken machines): the world-query filter `FUN_1407865d0` drops them.
  - Not read by production (slot 150 `FUN_140298700`, slot 109 `FUN_140296e00`), power (slots 163, 166, `FUN_140299370`), `Task_OperateMachine`, or the
    engineers' finder (slot 101 `FUN_1400f6b70`: progress below target).
  Meitou: `Machine.Broken`, saved as `broken`, set and cleared by the dismantle, build, completion and ruin steps; the header (`BuildingSelection.SiteStatus`) and
  turret manning read it, and a town turret's saved `broken` (below). A player-built cage's or safe's lock is a fixture of its own ([locks](locks.md#lock-object)); a broken machine keeps its fixtures registered (doors, cage, bed) and its own lock counts as broken.
- **What damages a building** (**Verified**, decompile): hits go to slot 62, which is `FUN_1402972c0` (returns 1, no effect) for every UseableStuff class (machines,
  turrets, storages, lights) and `FUN_1400d20b0` (returns 0, no effect either) for plain and gate buildings; only WallBuilding (`FUN_14029d560`, [walls](#walls)) and doors (`FUN_14029d690`)
  lose health, a wall at 0 becoming destroyed (slot 104). Destroyed (+0x1a1) is otherwise set only by SQUAD_TEMPLATE `building ruined` (28 true; `FUN_14057f1f0` from `RootObjectFactory::createRandomUnloadedSquad`, **Verified**: the squad's
  building gets the template's `building designation` if it has none, its `public day`, and is destroyed when ruined and destructible: [ruined by residents](#ruined-by-residents)) and
  its own deferred replay: slot 104 (`FUN_140557280`) called while `FUN_14025c6d0(DAT_1421348a0)` holds queues message 0x10 (`FUN_140349be0` on
  `DAT_142134110`) instead, replayed by `FUN_1407b65b0` from the GameWorld update `FUN_140786e30` (**Observed**, decompile), so it adds no source; the first build step on it ruins the building ([construction tick](#construction-tick)). Dismantle (slot 73, its
  only damage path for machines) is offered only when slot 79 (`FUN_14029c380`) holds: the owner is a player faction. So raids and fights never break a
  machine, and a town's own turret (owned by the town's faction) breaks only through a loaded `broken` (none set in the owner's six saves, **Observed**: no
  `broken` true in their zone files). `Task_UseTurret` asks only slot 107, a free place (slot 159) and slot 97, not completion or destroyed. Meitou: an NPC gunner does not man a town turret whose saved state has `broken` (`CombatSystem.Manning`); the other town machines
  ([NPC town machines](#npc-town-machines)) are made complete and never broken, which no dismantle by their owner reaches.
- **Status strings** (`GeneratorBuilding::vfunc_114`): "Out of fuel", battery "Charging" / "Draining" / "Stored" / "Empty".
- Data (**Verified**, probe): Small Generator 40, Generator II 100, Wind Generator 50, Small Wind 25, Wind II 100,
  Battery Bank 40 / capacity 60; Weapon Smith -8, refineries -10 to -40, Research Bench III-VI -10 to -30. Power
  research: Upgraded Small Generators +15, Amplified Generators +15, Battery Power / Advanced +10 each, Battery
  Capacity / Advanced +60 each.

### NPC generator state

**Verified** (private decompile `FUN_140297760`, checked against GOG `kenshi_GOG_x64.exe` at `0x140297100` with `objdump`):
NPC fuel generators supply `construction fraction x power output` while `power on`. The empty-input test (slot 149,
`FUN_140298b70`) suppresses output **only for a player-faction owner** (faction slot 11, player marker `+0x250`;
`FUN_140546dd0`). An empty NPC tank therefore supplies power indefinitely. The base game's 47 empty fuel-generator
placements are not evidence of zero generation; this affects the base game as well as mods. Research increases apply
only to the player's buildings (`FUN_14082ec70`). No separate `broken` or `destroyed` check exists in this output getter;
construction damage scales the result rather than imposing a broken-flag cutoff.

**Verified** (private decompile `FUN_140297600`, `FUN_140298700`, `FUN_14029a510`, `FUN_14029a370`, `FUN_1402fdd80`):
the ordinary production path can consume stocked inputs, scaled by generator load, without an ownership exemption.
This does not make fuel a prerequisite for NPC grid output: exhausting that stock still leaves the NPC-output exemption.
Meitou's NPC grid does not simulate those generators' inventory production or drain; its output needs no fuel state.
A generator the level editor placed as a town's ([Town Owned](level-editor.md)) has a machine, which gives its output with an empty tank alike (`ProductionSystem.Output`).

**Verified** (private decompile `FUN_1409ffad0`, `FUN_14036d7e0`, `FUN_14036b140`, `FUN_140552b70`,
`FUN_1402a1750`): the loader context byte at `+0x10` is the zone's `newGameFirstTimeLoaded` flag. It is set
when no saved zone loads, when a town reset discards its old building list, or when `0-buildinglist` contains the
bool key `imported` (presence, regardless of value). Zone loading passes it through the container to building creation.
Only a non-fresh zone or a player-faction owner loads `batterycharge`, `gets battery`, `power on`, `broken` and
production/fuel state. A fresh NPC building instead completes construction and switches on. Thus a sparse NPC level
state without `construction progress` still has full health in a fresh zone; its level switch and partial progress are
ignored too. Meitou uses `World.SavedZones` for this guard, excluding imported zones; the saved owner takes precedence,
else the level player override or the town's faction applies.

**Verified** (`FUN_140555650`, `FUN_1400b0ab0`, `FUN_140559ad0`, fraction getter `FUN_140547200`): when the guard
allows loading, a present state's missing `power on` is false and missing progress is zero. Progress divided by the
material target, capped at 1, supplies health; positive infinity means the full target, and a zero target completes
immediately. The original's complete flag does not replace a partial progress value. Meitou's player-site import
currently differs: `BuildingSave.Read` substitutes the target when `is complete` is true. NPC generation follows the
original fraction. `FixtureRegistry.Saved` replaces the whole `TownBuilding.LevelState` when present, without inheriting
missing keys. No state gives a complete, switched-on building (`FUN_140562340`). `broken` is not a separate output cutoff;
the existing ruined-placement exclusion remains. Construction targets are cached with the database version.

**Verified** (`FUN_140297810`, GOG `0x1402971b0`, and [rotating parts](#rotating-parts)): wind multiplies that switched,
health-scaled output by the first spawned wind-speed rotor's share; a result below 1 gives zero. No rotor or no loaded
physics collection gives zero. Meitou uses the placement's rotor and local weather, retaining its existing choice to
model every placed rotor even when no render entity is loaded.

**Verified** (factory `FUN_14057cc70`, cases 5 and 23; RTTI vtable list): there is no separate solar generator class or
sunlight/daylight branch. Function 5 without `consumes` creates a wind generator, which still requires a wind rotor;
with `consumes` it creates a fuel generator. Naming a mod building "Solar" does not add a sunlight rule.

**Verified** (clean GOG base load order, installed-level check): all 170 placed generators have a level state and
`construction progress`; missing progress count is 0. The 47 fuel placements provide 3560 rated power in a fresh-zone
simulation using their real building records and level states, with fuel unused. This is an aggregate harness check,
not a runtime measurement or a per-town distribution; wind output still depends on local weather. Sparse mod states
are covered synthetically. No original-game runtime measurement is claimed.

### Rotating parts

**Verified** (decompiled `RotatingEnt` constructor `FUN_140556250`, `update` `140547ca0` with its disassembly, `weatherUpdated` `140549c60`,
`Building::update`, `getOutputBasedRotationSpeedMult`) unless noted. A BUILDING_PART without a collision file whose `rotation function` (or
its holder's) is set gets one; function 0 becomes 6 (still). Fields: `rotation speed min/max` (degrees/s), `wind speed rotation min/max`
(units/s), `rotation axis` (0 X, 1 Y, 2 Z, else none). Function 3 raises speed max and wind max to their mins; every other function rolls
speed max x U(0.95, 1.05). Then the node turns by U(0, 2π) about the axis (both rolls from the building's generator). `wind speed rotation danger`
is read and never used (no reader of its field among the rotor functions or the wind panel, the only caller of `getWindMillPart`). Each frame of a built building (`Building::update`, skipped while the game is paused, `DAT_1421349c9`, [game-loop](game-loop.md#speed-and-pause)) each part steps with
dt = `DAT_142133798` (game dt, 0 paused); functions 1 to 3 then set the orientation to angle x axis, the angle counting from 0 (the start roll
is lost once a part moves):
- **1 CONSTANT**: speed max (fan blades, six-barrel). **2 OUTPUT**: (max − min) x the building's mult each frame (spinners, drills, looms).
  The mult: 1 for a plain building; a generator (output > 0, no capacity) `power on` ? its power output x 0.01 : 0; any other machine
  operators / max operators (1 when 0) x efficiency (active ? granted / demand x health : 0) x yield x `output rate` x research mult.
- **3 WIND_SPEED**: at the wind speed w of the region: share = 0 below wind min, 1 at max or above, else (w − min) / (max − min); speed =
  lerp(speed min, speed max, share). The share is what wind generators multiply by.
- **4 WIND_DIRECTION** (heads): speed max is a turn rate. Told the weather, it starts a turn: from its orientation now to the one whose
  local X is the wind direction brought into the parent's frame (y = 0), turned −90° about Y (`quatSetDirection`), so its +Z, where the blades
  sit, faces against the wind vector (into the wind, the vector being the way it blows as Meitou's cloud drift reads it); elapsed 0, length |yaw now − yaw target| / speed (yaws in (−π, π], unwrapped). Each frame while elapsed < length:
  slerp(clamp(elapsed / length), from, to, short way), then elapsed += dt. Speed 0: never turns.
- **Weather**: functions 3 and 4 register with the region at the part and are told at once, on a weather change and every frame the region's
  wind is interpolating (`WeatherRegion::updateBT`), so a head stands still while the wind changes and turns after.
- Data (**Verified**, probe of the merged data): Wind Generator (I, II) head 25°/s, blades 90°/s, wind 10 to 50; Small Wind Generator body
  25°/s, blades 180°/s wind 4 to 25 (its share), dynamo wind 5 to 25; refinery spinners 16, drills 100, generator spinner 100, looms 90.

Meitou (`RotorSpec`, `RotatingParts.Advance`): the renderer turns the parts it draws by the game frame time and the scheduled
wind; a town machine's mult is its machine's, as a player building's is (`BuildingSync.PlaceOf`); any other level building's comes from its
data as its sound emitter's efficiency does (generator output x 0.01, batteries and machines needing neither operators nor power their
`output rate`, other machines 0; engine choice).

**Storage** (**Verified**, 603 buildings): 87 have `has inventory` (a grid section `backpack_content`, [section names](../formats/save.md#folder-and-state-mapping)); default 18 x 18, `itemtype limit` 4; `stackable bonus
mult` 1 to 100000; `limit inventory` restricts the items. Loader note (`FUN_14057cc70`:192-202, 555-567, **Verified**): when the functionality record's int `flags` has bit 4 set the loader only prints the log line 'Warning: Nest building loaded <name>' and goes on, no state changes. Grid (**Observed**, the `StorageBuilding` constructor `FUN_1402a30d0`): a function 2 building whose `limit inventory`
names exactly one item is that item's `inventory footprint` (Iron Plates 4 x 3, Building Materials 6 x 3, steel bars 6 x 1), else
`storage size`, for built and town-placed storages alike (`MachineData.StorageGrid`). Only function 2 BF_RESOURCE_STORAGE makes a `StorageBuilding`
(the factory `FUN_14057cc70`, **Verified**), the one class that reads `limit inventory`; any other building's inventory is `storage size` with no list
(`FUN_140554530`). Merged base data: 46 buildings have a list, all function 2 but the `Wooden Barrel` (function 13, list Cactus Rum, 10 x 10), which is
a plain 10 x 10 container taking anything (**Observed** in the original, #685's video; Meitou `MachineData.Limits`). Its window (**Observed**, screenshots) is
`Kenshi_InventoryGenericWindow`: caption STORAGE; a storage limited to one item has `Max Capacity: N` with N the `stackable bonus mult`, the line
red with "(Full)" once the first stack reaches it, in place of ARRANGE; every other storage has ARRANGE and no capacity. Any storage with a list
has a heading: the building's `inventory content name` (Animal Feeder "Food Items"), without one the single item's name
(`BuildingContainerInventoryLayout::setupSections` `FUN_14014fc00`, **Verified**; `MachineData.StorageWindow`). Locks and containers: [locks](locks.md).
Water Tower takes only Water and `Storage: Ore` only Raw Iron, both with mult 100 and functionality `Resource
storage` (function 2); Large Barrels also hold Water. Other `itemtype limit`s (**Verified**, merged game data): ARMOUR
(Armour Storage, Armour Stand), WEAPON (weapon stands, cabinets, display boards), CROSSBOW (Crossbow Locker); none takes
CONTAINER (backpacks). Shop counters (function 9) have no type limit in Meitou (`IsStorage` is functions 2 and 13 only).
Two acceptance rules (**Verified**, decompile): the AI's storage finder (`StorageBuilding` slot `0x4a0`, `FUN_1402988c0`) needs the item in
`limit inventory` when the storage has that list, whatever the item's type, else the item's record type to equal `itemtype limit`; the deposit
(`FUN_140344510`) then takes the listed records of any type into an ITEM storage (`FUN_140340f10`), but only items of the storage's own type into any
other (`FUN_140343780`). Every list of the base data names items of its storage's own type. None of the three asks what a backpack holds, so a mod's
storage for backpacks gets a carried one whole. Meitou's haulers start no trip with a listed item the deposit would leave (engine choice), and one
for a storage without a list leaves a filled backpack on the ground (engine choice, as fetching from the ground for it at all is); the player's hand
(drag or put, refusal "Invalid container type.", code 6 of `FUN_140713d20`) asks the inventory section (`FUN_14074bc30`), which the building gives
type 7 "any" unless `itemtype limit` is WEAPON
(Meitou reads it as the item being a weapon) and marks `armourOnly` (`+0x38`) when it is ARMOUR (`FUN_140554530`; the test then takes ARMOUR records alone), and a
`limit inventory` list restricts it to the listed items. So a General Storage Chest (ITEM) takes armour and weapons by hand while haulers never fill
it with them. A town's container of either function has the same section, so a ruin's copper alloy storage takes nothing but its plates, from the player or from the
[artifact](economy.md#artifacts) distribution (whose add is the section's, `FUN_14074c8b0`, **Verified**). Meitou: `MachineData.Accepts` (AI) and `TakesByHand` (player); for a container fixture `ContainerAccess.Takes`. 184 Ditching loot (`FUN_14059b040`) asks any `UseableStuff` (vfunc
`0x300`), so a function 13 store answers by its own slot `0x4a0` `FUN_140296ee0`, the inventory's section test and room (`FUN_14074afa0`): it takes
stolen goods of any type a player could put in (**Verified**, decompile; `MachineData.TakesLoot`, [184](ai-tasks.md)).

### NPC town machines

- **Power** (**Verified**, state 93 `FUN_140596ab0` and the building constructors' class stores): every machine class is 2 or more (only a plain
  building, 0, and a door, 1, pass at once), so a town's machine that draws power needs its town's frame to have generator output (or batteries in
  battery mode), as a player's: one in a town whose generators are off, unbuilt or gone is not operated (87 and 221 both need 93). Meitou:
  `ProductionSystem.MachinePowered` (`TownHasPower`: the level's generators there and in its houses' layouts, `NpcOutput`, with the player's machines
  resolved to that town, or its layout battery banks in battery mode).
- **Layout objects are buildings** (**Verified**, decompile): a house's interior is made from its layout through the factory's furniture callback
  (`BuildingInterior::FactoryCallbackForFurniture`, `FUN_14057cc70`), so every object is a building of its functionality's class with its own
  sections, progress, charge and saved state (its own building-list entry, [save](../formats/save.md#zone-files)); switching one on registers it with
  the power town of the building it stands in (`FUN_1402973f0` → `FUN_140296940`, which climbs from the object through its interior, `+0x238` →
  `+0x90`, to the house). **Observed** (headless survey of the base data as Meitou houses it, every town): 94 Battery Banks stand in the layouts of
  36 kinds of house per town (Power Station Small Shacks, Holy Military Base's Storm House, Metal Warehouse workshops, Swamp Domes, ...), 268 Small
  Generators and Generator IIs (5 to a Power Station shack), 45 Hydroponic Hemp and Vegetables (Secret Drug Farm, Spring, World's End) and 403
  refineries (campfires, stills, ovens, benches); no plain mine.
- **Layout objects in Meitou** (`ProductionSystem.PieceWork`): when a town registers, each layout object that is a farm, a producer or a battery
  bank gets a town machine `townwork:<object id>` (the object's id is the house's key, "/", its place in the layout) of the house's owner, inside the
  house; any other workstation gets one when a resident pretends at it, a player's order names it (Use, Loot,
  [ui-input](ui-input.md#building-picking-and-selection)) or a player character's loaded job does (`TownMachineSite`, `JobMachines`).
  A layout's generators add to `NpcOutput` (switch and progress from their own
  saved entry, else complete and on), its battery banks join the frame of the house's town (`TownBatteryGrid`), so the town's frame runs in the
  rotation (below, [power](#power)) and they charge from its surplus and drain on its shortfall. A ruin holds no layout objects
  ([ruins](#ruined-by-residents)): a house set destroyed after its town registered loses its objects' machines, their items destroyed with them
  and none dropped, as the original's ([ruins](#ruined-by-residents)), its generators and draws leave the frame, and when it stands again its
  objects get new machines (`DropGonePieces`; so does a house laid out anew or stood up again, or a home a town override furnishes anew under the
  same layout names (`DropRebuilt`, [town overrides](factions-squads-towns.md#town-overrides)), the first two of which move
  `PopulationData.BuildingsRevision`: **Observed** headless, an unmodded save, The Free City override on a registered Free Settlement: the stood-up Bar
  `44.39:2-rebirth-INGAME` gets its object's machine, the relaid Power Station `:10` its 3, the Hydroponic `:16` its 5). A save writes no entry inside a ruin, so a reloaded ruin's objects
  start new when it stands (`Saving/RuinSave`, [save](../formats/save.md#zone-files)); **Observed** (headless, the same save): the Stack's Power
  Station shack set destroyed, saved, reloaded and set standing in the registry's ruins gets a Battery Bank starting empty, where the save's old
  entry held 60 (and, without `RuinSave`, still loads 60). An interior
  hydroponic farm's plants are drawn as a town farm's ([farm plants](#farm-plants)), with the house's furniture. **Observed** (headless, the same save and
  the base data): setting the Stack's Power Station shack destroyed drops its Battery Bank's machine, standing it up again makes a new one; a Secret
  Drug Farm house's 7 object machines likewise.
- **Output add** (`FUN_1402984b0`, **Verified**): when a producer's accumulator reaches 1 and its output inventory cannot take the item, the accumulator resets to 0, so a full output loses
  the progress (and `isMachineOutputFull`, status 1, stops the operators: row 87 needs !63). Nothing else in the production building removes items.
- **Who empties it** (**Verified**, a scan of every AI package in the merged data): rows 87, 92, 93, 113, 114, 124, 152, 221, 242 and 247 are in no package; NPCs reach them only through
  the planner from goal 189 (effect IS_WORKING, provider 87: needs !63, !62, !89, !169) and the player's jobs. For a full output the provider of !63 is 92 (`Task_EmptyMachine`,
  `FUN_14033cd10`: needs 82 room for the machine's output item and isAtLocation); for no room the provider of 82 is 114 (a `Task_Blank` goal with effect !62; its finder `FUN_1405a70a0` = the nearest storage or machine that accepts a carried item type; the
  filler of 62 is 93 `Task_FillMachine`, `FUN_140344510`, which puts the carried items into a storage through `FUN_140340da0`). **Verified** (state 62 on a storage is not the question): state 62
  (`FUN_1405974e0`) is slot 149 of the building's StorageBuilding cast (virtual `0x2f8`: the building itself for StorageBuilding and the classes derived from it, ProductionBuilding included,
  null for a plain Building; **Verified**, `FUN_1400f6da0` / `FUN_1402adb10` in the vtables); whether or not the effect `!62` of rows 113 / 114 / 242 holds at a storage, the planner never tests an effect before following it: the node expansion `FUN_14051bae0` puts the effect first in the list of states
  it opens children for, B entries after it only when unmet, and the child maker `FUN_14051c240` asks nothing of the state; so the providers of `!62` (93 alone: the only row listing `!62` in A)
  are made whether or not it holds, with the effect target (the finder's storage) as their target. Row 242, 114 and 113 share the finder (`FUN_1405a59a0` through the stub `FUN_1405a70a0`:
  the nearest storage taking a carried item). "Can run" (`FUN_14060f940`) tests B first, then the effect on its target (false and the effect reported unmet when it does not hold); it only gates the accepting of a finder-less acting node. Row 93 then needs 67 (carries something the target
  takes), 2, `!169` and isAtLocation, and acts (`FUN_140344510`): a ditch into a storage is plan `[93, 114, ...]`, not blocked by 62. A workplace the plan cannot make runnable (inputs to fetch: 94 then 66 from another machine's output, 113) fails goal 189, and goal 190
  (pretend, row 221, which asks nothing of the machine) is what the NPC does.
- **Task_EmptyMachine** (`FUN_14033cd10`, **Verified**): at the building, takes one record of what it lists (flag 0, row 92: the first the
  town wants, up to that count, the take below; flag 1, row 284: the first listed, up to 10) a unit at a time while the character has room
  (backpack included); a production building at status 1 goes to 2 after a take; the task then ends, failed when nothing moved.
  It asks no owner, marks nothing as stolen and books no crime, whatever the machine holds and whoever made it (**Verified**, decompile: the unit
  leaves by `FUN_14074ab30` and enters by the character's slot `0x168` `FUN_1405cb400`; `isStealing`, `FUN_140711740`, is called by the
  inventory window alone), so an operator's take at another faction's machine is free where the same take from its window is a theft.
- **A weapon carried on the back** (**Verified**, decompile): the room test `FUN_14074afa0` and the give `FUN_1405cb400` (through `FUN_14074bd20`) go
  over the slots that take the item's type first, then the main grid, then the worn backpack, so a smith whose back is free takes a weapon too wide
  for the 8 x 10 main grid (a Polearm, 10 x 1) without a backpack. The put into a storage of weapons (`FUN_140343780`, type `+0x440` 2) moves the
  unworn weapons and the one on the back (`FUN_140747e00`), a character's own one too. Whether it carries a weapon for the storage (slot `0x2f8`
  `FUN_1405cc560`, asked by 67 and 89) counts the one on the back only with a worn backpack less than 10 cells wide (`FUN_1405cc4b0`; KenshiLib:
  `ifImASmithShouldIDitchMyBackWeapon`). Meitou (`ProductionSystem.CanCarry`, `IsBackLoad`, #4450): only a weapon wider than the main grid goes on
  the back, when the worn backpack has no room for it either, one at a time, and only a weapon taken that way (`CharacterCold.BackLoad`, the save
  key `meitou back load`) is put away from there, with or without a backpack (engine choice: a hauler keeps its own weapon).
- **State evaluators** (**Observed**, read from the decompile, meanings of the virtual calls inferred): 66 `FUN_140597530` the character carries the machine's output item (a building with no `StorageBuilding` cast: false; 68 has the same evaluator, **Verified** `FUN_140610250`); 67 `FUN_1405a45f0` it carries an item the machine (an input) or storage accepts;
  82 `FUN_14059bd80` inventory or worn backpack has room for the target's item (a machine: its output item); 105 `FUN_1405a2c40` machine output empty; 169 `FUN_1405975d0` input invalid
  (production type 6 flag). 89 `haveSomeResourcesFromThisMachineButWantThemGoneIfPossible` (`FUN_1405a2c90`, registered in `FUN_140610250`): for a target with a StorageBuilding cast
  whose type (`+0x440`) is 4 (ITEM), the character's vfunc `0x300` asked with the machine (it carries resources from it) and then its output item (vfunc `0x550`) passing the per-item storage
  finder `FUN_14059acd0` (the nearest building of the query mask `0x4002436` with a StorageBuilding cast, complete, of the character's faction or, for a character `FUN_140856bc0` holds for, a
  player-flagged one, whose slot `0x4a0` takes the item, within the range mode's bound; **Verified**); so it holds while the character carries the machine's output and a storage takes it, and
  row 87's `!89` is met by 113 (A `!89`, effect `!62` at the ditch finder's storage), then 93 into that storage: an operator puts the output away before operating again. Meitou: the planner
  evaluates 89 on the machine target (`ProductionSystem.CarriesOutputOf` and a storage of `TownDutySystem.OutputStore`, the ditch's search for the output's stacks), so a worker of 189,
  NPC or player-faction, plans 113 and the ditch step 93 (`AiSystem.RunsDitchStep`, the Ditch errand) before operating again. A player's operate job is not planned: its
  operator hauls through `ProductionSystem.StartHaul` (with Auto haul), which takes carried output to a storage only after it took a full output or while the output stays
  full (engine choice, #388), and from a target with too little room straight on to the next one that takes the rest (#4040), so the two are kept apart; on 152 and when a manual machine or bench is already full, a worker already carrying output that a storage or machine takes delivers what it carries before taking more from the machine (engine choice, #1812). Its job counts a full output as work only when the operator carries some of the output or has room for a unit (state 82, which the take 92 needs) and a storage takes it; else the job is skipped as the original skips a full machine, and the character goes down its list (#1484; room for a unit is enough at a crafting bench, whose operator keeps the finished item, [Blocked output](#blocked-output), and at any other machine with "Workers carry what no storage takes", [hauling](#hauling)). Fetching an empty input likewise needs room for a unit of it (or carried output a storage takes, which `StartHaul` unloads first to make room); without either, `StartHaul` skips the fetch and `Supplied` / `AutoWork` skip the job instead of looping empty-handed (`HaulSource` requires room for the offered output alike).
- **Made with the zone** (**Verified**, decompile: the building factory `FUN_14057cc70` switches on the functionality's `function`, 1 and 4 constructing through the ProductionBuilding
  constructor `FUN_1402a3750`, a farm through `FUN_1400e8420`): every building of a loaded zone is made as the class of its functionality, so every NPC mine, well, refinery and farm has its
  sections and progress from the start, loaded from its saved GAMESTATE_BUILDING and INVENTORY_STATE ([production](#production) save keys; **Observed** in two saves: NPC quarry mines with
  `production amount` > 0, [resources](#resources)).
- **Meitou** (`ProductionSystem.TownWork` / `TownMachines`, `AiSystem.WorkAtMachine`): a town building's machine is a virtual complete site `townwork:<building key>` of the town's
  faction (like a rock or a training dummy: no registry site, not drawn or built). Every standing farm and producer (`MachineData.IsProducer`: mine, well, refinery, rain collector) of a town
  gets it when the town registers (a ruin once it stands), as does a
  [machine with no product](#machines-with-no-product) the player can use there; any other building when the first worker
  arrives, the player selects it while the player's faction owns it (its window opens, [ui-input](ui-input.md#building-picking-and-selection)) or the player's first order names it (a turret's, [ui-input](ui-input.md#building-picking-and-selection)):
  a research bench counts for the player's research alone, a crafting bench has no queue of the town's, a town's generators are the power frame's ([NPC generator state](#npc-generator-state)) and its storages are container fixtures.
  Its state is the original's: the production keys of the building's GAMESTATE_BUILDING and its items in the INVENTORY_STATE the building lists ([town machines](../formats/save.md)), read when the machine is made, so an
  original save's NPC mines keep their progress and output. A worker whose plan starts with
  87 operates it every tick (skill factor, operating XP: the player's operator lines), with 92 takes from its output into its inventory (the take below). A worker of 190 (221) operates it alike, whatever it holds. At a bench the work step makes
  nothing: a research bench's counts only for a player-owned one (`FUN_14029b8d0`) and a crafting bench's only for a queued craft (`FUN_1402b5a40`); the operator still trains its `stat used`. Ditching: rows 113 / 114 / 93 (`TownDutySystem.DitchStore` and the Ditch errand, [ai-tasks](ai-tasks.md#ditching)). Row 94 (`WANT_TO_FILL_MACHINE`, effect 66) and its finder `FUN_14059d9b0` (**Verified**: for each input of the target machine in list order, its empty ones (slot `0x560`, `FUN_140299d00`: a rate and none of the item) or, with none empty, those with room (slot `0x568`, `FUN_140299b60`), the first input with a source deciding, `FUN_14059d000` looks for a cached earlier pick, then loose ground items, then the nearest building whose production component's output lists the item (identity for ITEM records, same record type otherwise) with some in it, the buildings split by the owner test of vfunc `0x3b0`, within the sight range of the AI's range mode) give the chain 92 at the source, 94, 93 at the machine, 87: Meitou plans it (`PlanContext.Find` row 94, states 66 / 67 on machine targets), the worker walks to the source (`AiSystem.StepBuilding`), `TownWorkers` empties it (92), fills the inputs (93, `FillInputs`) and operates. Meitou's finder is `FillSources.Find` (the source order above: a loose item through `LooseSource.Nearest`, the construction's ground search,
then the nearest function 2 storage of the mask, a container fixture or player storage the character may use, then the nearest workplace producer of the mask
and another record). The cached pick (AI `+0x288`) is cleared by `FUN_1405112b0` before and after every chooser run, so it only spares repeat searches
within one run; Meitou plans one 94 target per think and keeps none. Before its loop over the inputs (vfunc `0x560`, else `0x568`) the finder tests
the item in the AI task system's hand (AI `+0x20`, its `+0x10` / `+0x18`); `FUN_14050ca70` copies the current goal's hand there only for goals 45,
17, 87, 152 and 124, so for a worker of 189 it is empty and the pre-pass never fires (**Verified**, decompile). The row 92 factory (`FUN_14032ebd0`)
makes `Task_EmptyMachine` (flag 0) for a building source and `Task_Pickup` for an item: Meitou's plan step 92 at a loose item or storage sets
`AiMind.FetchRequest` and `TownDutySystem` runs a `Fetch` errand (the pick-up row 3, or a walk and the take below, `FillDemand.TakeStored`).
**Take** (**Verified**, `Task_EmptyMachine` flag 0, `FUN_14033cd10`; its slot 5 `FUN_140356db0`): the source lists its records (a storage its
distinct records in item order, `FUN_140299990`; a producer its output); the first whose count is above 0 is taken, a unit at a time up to the
count while the character has room (Character slot `0x170`), and the task ends; none wanted fails it. The machine the plan fills is not asked, so
a mixed storage can hand over another record than the one the finder looked for, and the trip repeats: row 92's done state 66 at a
storage is "carries its item" (`FUN_140597530`; `StorageBuilding` slot `0x550`, `FUN_14029ba60`: the record at `+0x448`, none for an ITEM
storage), so 93 at the machine still lacks 67 and the next plan runs 92 at the same source again. The count is computed at the take, nothing is kept: over the
buildings of mask `0x4002436` round the character's town (`FUN_1408cbea0`, a player outpost alike) that are complete (slot `0x228`, `+0x160`),
not the source and not of its record, each that the StorageBuilding cast (vfunc `0x2f8`) returns, so no function 13 store, and that takes the item (slot `0x4a0`) adds the room of its input of it (`max` - count; 1 for `max`
-1 with room) when that is its first input; a storage (its entry 0 is empty) or a machine whose input of it comes later makes the count 5 at
once (the inventory-room test `FUN_14074afa0` on the entry before). One more when the item is food (`item function` 3) and the character carries
none (slot `0x2f0`, `FUN_1405972d0`: functions 3 and 15). A crafting bench source (class 6) with nothing wanted gives 1 of the last record the
character has room for (no Meitou finder yields a bench). Meitou `FillDemand.Count` (no distance bound; town data absent: every machine; a storage the
[storage rules](../modding.md) forbid the character to put the item in is no candidate, engine choice) serves
the NPC fetch at a storage, a "Hauling to" job's fetch for a machine, automatic or worked by hand (`ProductionSystem.FetchTownWants`, a storage or
a producer's output; engine choice: for one worked by hand a storage gives only the record the trip is for, #1230), and a worker's 92 at a
producer (its own or a fetch source: `TakeOutput`, once per task, `AiSystem.CollectDone`) alike, so an NPC mine's worker takes 5 of a full output
when a storage of the town takes ore, and none when nothing in the town wants it (the output stays full). Meitou's player 92
(an operator's take of its machine's output or a full bench's first finished item, `StartHaul`; a "Hauling to" job's take at its source,
`TakeForHaul`) counts for the target it carries to (`ProductionSystem.TakeCount`): 5 for a storage, which is one of the count's candidates,
else the machine's input room or the town's count when more, so a player's miner carries 5 ore per trip to a storage, not a full load, and a
farmer 5 crops (#2085; each pass moves one unit, `FUN_14074ab30` splitting it off a stack, **Verified** by decompile). Meitou's "Haulers
carry full loads" (Advanced settings, `World.FullHaulLoads`, on; Faithful off) takes as many as the storage has room for instead
(`ProductionSystem.StorageLoad`, #2099), a loose stack included, beside the loads others are already bringing it (`HaulClaims`, read off their trips
and inventories, so nothing is saved and a trip that ends frees its room); at a machine target, no more than the reachable targets together have
room for (`RoomWithin`). So no worker is left holding units that did not fit. A
fetch that takes nothing asks a
replan (the failed flag `+0x26d`, handler `FUN_14050d080`); a walk that ended short also ignores the source for 20 s. The player's hauling fetch (`NearestSource`) walks the
finder's inputs in list order for a "Hauling to" job (an operator's only the empty ones), takes storages before producers and skips the machine's own record; a producer counts with any of the item in its output, the one the fetcher operates too. Power share: a town machine that draws power works at a share of 1 (its draw is the frame's pseudo consumer, `NpcDraws`); only a layout's battery bank is a member of the frame. A resident staying home at a workstation of its house (221) operates that layout object's machine as a worker of 190 does (`HomePretenders`, [town goals](ai-tasks.md#town-goals)).
  A town machine is no player machine for the hauling jobs (`ProductionSystem.Takes`).
  Town farms (#625) and unattended producers (#763: `Well II` / `Well III`, raw `max operators` 0, which `UnattendedStep` runs with no operator) start as a farm with no saved keys
  does ([farming](#farming)), so they grow and work whether a worker came; a worker of 87 at a farm harvests and clears it as a player's operator does (`HarvestStep`), its crop goes to the output, which row 92
  empties. Whether the planner sends town farmers to a ripe farm is the planner's ([farming](#farming): status 3 has no provider of 87). The player's Use and Loot on a town machine:
  [ui-input](ui-input.md#building-picking-and-selection). Crop eaters (232) still look only in player towns (`CaptiveSystem.CropsToEat`).
### Hauling

- **Tasks** (**Verified** classes, **Observed** meaning): `Task_EmptyMachine` (92 "Collecting resource", 284 "Looting")
  moves a building's output into the character's inventory while it has room (`FUN_14033cd10`). Rows 92 and 113 list "output not
  full" (!63) in list A, which row 87 needs, so a full output leads the planner from 87 to 92 ([Blocked output](#blocked-output), **Observed**, table). `Task_FillMachine`
  (93 "Filling machine", 124 "Hauling to") puts carried items, main grid and backpack, into a machine or a storage
  (`FUN_140344510`) (**Verified**, decompile and vtables): a target with no StorageBuilding cast (virtual `0x2f8` null: a plain building with an inventory) takes the character's items and its backpack's into that inventory (`FUN_140340da0`); a StorageBuilding (production buildings among them) takes them through `FUN_140340f10` when its type `+0x440` is 4 (ITEM), else `FUN_140343780`; the task ends the first update that moves nothing. GOAP rows: [ai-tasks](ai-tasks.md); states 62 machineHasEmptyInputs, 63 isMachineOutputFull,
  66 haveSomeResourcesFrom, 67 haveSomeResourcesFor, 82 gotInventoryRoomForResources, 169 isMachineInputInvalid.
- **What starts a put-away trip, what it puts away** (**Verified**, decompile; #3291): row 113 at a machine asks the ditch finder `FUN_1405a59a0`
  (its stub `FUN_1405a70a0` passes the collect flag 1) for the nearest storage that takes one of these: a carried ITEM of `item function` 0 or 15 or
  food but the first (`FUN_140749490`), unless an input of this machine or of the machine of one of the character's jobs takes it; what the machine
  wants rid of (slot `0x548`: the item its output holds; at a bench `FUN_1402b5450`, the first finished item and the first leftover of each section
  holding another record than its ingredient); or the machine's item while the character carries some (Character vfunc `0x300`, slot `0x550`: at a
  bench its bound craft's item, the next queued one from the update after an item is finished). A carried Skeleton Repair Kit (`item function` 12)
  therefore starts no trip while the bench makes another item. Once at a storage of type ITEM, row 93 (`FUN_140340f10`) moves every carried item of
  each record in its `limit inventory` (one entry per record, constructor `FUN_1402a30d0`) while there is room, whoever made it: a trip with a
  finished Motor to `Storage: Robotics`, whose list has the kit, puts the kit away too.
- **Option** (**Verified**, string): "If they have nothing else to do, characters will automatically put any excess
  materials they are carrying into storage."
- **Jobs** (**Verified**, [perma-jobs](ai-tasks.md#perma-jobs)): Shift with an order on a machine adds job 87 "Operating machine";
  on a function 2 storage 124 "Hauling to" (several targets allowed; a function 13 store gets neither the job nor order 124 Auto-Haul: the
  menu `FUN_1407a6bc0` adds 124 only with the vfunc `0x2f8` cast and no production part, vfunc `0x3b0`, giving 152 or 87 where there is one,
  **Verified**, decompile; Meitou `MachineSnapshot.IsStorageBuilding`); an automatic machine (152) adds 152 plus 124 on it (152 takes the output
  to a storage, 124 fills the inputs, [order pops](ai-tasks.md#finished-tests)). Shift on Inventory (26) gives 124 on every building with the
  cast, production buildings included (the dispatch `FUN_1407fa650`, **Verified**, decompile; Meitou `MachineSnapshot.IsProductionBuilding`), so
  a farm, refinery or bench can have a "Hauling to" job: row 124's list B needs 67 `haveSomeResourcesFor` its target (**Verified**, the row
  table), which the fetch 94 gives, and Task_FillMachine puts the carried items into its inputs; it works nothing and takes no output. Meitou:
  `ProductionSystem.FilledByHauler`, the fill as an automatic machine's (`AutoWork`, `StartHaul`), and such a hauler is no operator of the
  machine (`OperatesAt`). The first job in a
  character's list that can run wins; operating is passed over while the machine's output is full or its inputs are empty and no plan clears or fills them
  ([Blocked output](#blocked-output)), so a character moves down its list and returns when the machine can work again.
  **Observed** (the original 1.0.65 through the Kenshi harness, #2428's save: an Iron Resource at 5 of 5, the outpost's Storage: Ore at 100 of 100):
  three miners with room in their inventories stood Aimless at the rock for over an hour, the job picked and dropped each frame and row 92 moving
  nothing (its take count `FUN_140356db0` sums what the town's storages take, **Verified**), so a miner does not fill its own inventory from a full
  output; later they ran 92 at the rock, carried the ore to a storage at the outpost (93) and mined again. With no storage of the faction that
  takes the ore (**Observed**, harness, #2910's save: three miners at an Iron Resource in the wild, the faction's only storages two Armour
  Storages and General Storage Boxes in houses over 4 km away) the rock stayed at 5 of 5 for over four game hours, its miners Aimless and row 92
  moving nothing.
  Meitou's "Workers carry what no storage takes" (Advanced settings, `World.CarryUnstoredOutput`, on; Faithful off, the rule above) has a player's
  operator take such an output into its inventory and work on until no unit fits (`ProductionSystem.CarriesUnstored`, `NoRoom`, `TakeFullOutput`).
  Not at another faction's machine whose goods the Loot window would mark as stolen (`TheftMark`: one in a house somebody lives in): there the
  operator stands idle as in the game, since his take is no crime and the switch would empty the house for free (engine choice). A town's
  outdoor mine marks nothing, so the switch holds there.
  With the switch on, an operator with a 124 job, within the finder's range of the machine, for a storage or machine that takes the item but is
  full leaves the output where it is, at a crafting bench too, and its list passes on (`ProductionSystem.WaitsForStorage`,
  [optional fixes](../optional-fixes.md#workers-fill-up-while-their-storage-is-full)).
- **Fuel generators**: automatic with `consumes` (Small Generator, Generator II: Fuel 10, rate 100), so 152 Auto-Haul, with Shift 152 plus 124
  (Generator class slot 131, [ui-input](ui-input.md#building-picking-and-selection)). Meitou: `MachineData.IsFuelGenerator` makes them `Operable`
  and `IsHauledAutomatic`; wind generators and batteries get no verb. A generator has no output, so 152's finder finds nothing there (**Verified**,
  [order pops](ai-tasks.md#finished-tests)): the plain order leaves at once and the 152 job is always skipped; with Shift the 124 companion fetches
  Fuel from a storage into the tank.
- **Auto-Haul order** (152 without Shift, **Verified**, [order pops](ai-tasks.md#finished-tests)): leaves once the machine's output holds nothing
  a storage or machine takes ([storage pick](#hauling); Meitou's hauler carries it there first).
- **Storage pick** (**Verified**, `FUN_14059acd0`, also called by the 242 ditch finder `FUN_1405a59a0`): the candidates are the current town's
  buildings (the nearest-allies query, mask `0x4002436`) with a StorageBuilding cast (vfunc `0x2f8`: self, `FUN_1400f6da0`, for `StorageBuilding` and
  the production classes; null, `FUN_1402adb10`, for `Building`, `UseableStuff`, doors, turrets, lights, gates, walls and research benches;
  **Verified**, vtables), complete, of the character's faction (or, for a character `FUN_140856bc0` holds for, of a player's; storages and machines alike), other than the served
  machine (the third argument; the ditch finder passes its target's) and of another record (vfunc `0x18`), whose slot `0x4a0`
  takes the item; the nearest to the character by squared 3D distance wins, within the AI's range-mode bound (ROAM_FAR 4.246733e7). Slot `0x4a0`
  by class (**Verified**, decompile): a storage `FUN_1402988c0` (type limit and `limit inventory`, the AI rule under **Storage**); a plain `UseableStuff` (function 13, the factory `FUN_14057cc70`'s default class) `FUN_140296ee0`, its inventory's room for the record, which only
  184's finder reaches: the cast drops every function 13 store (Secure Wooden Chest, Wooden Barrel), so this finder, the ditch finder and the take's count
  `FUN_140356db0` (the same cast) never pick one; a production building
  `FUN_1402989b0` (`ProductionBuilding::canHaveSomeOfThese`): its first input entry (`+0x480` list, the one `FUN_140299d00` walks) of the item holds
  fewer than its max (`+0x8` above 0; else the input section's room test); a crafting bench `FUN_140298a80` the same, only while its vfunc `0x5d8`
  holds (KenshiLib name `hasCraftingQueued`, **Observed**). So refineries, generators and benches whose input takes the item are candidates as
  storages are, and a miner's output goes to the nearest of a storage and, say, a stone processor with room. Meitou: `ProductionSystem.StorageFor`
  (`TakesOutput`), the operator's haul, the 152 finder and the player's 242 (`DitchStore`, `TakesDitched`, `DitchesInto`) take function 2 storages
  and machines in the fill mask whose input has room (#1406, #3160); a machine target gets the carried items in its inputs; the forage pick
  (`CarrySystem.Storable`), the NPC finders (`TownDutySystem.DitchStore`, `OutputStore`) and `FillDemand` take only function 2 stores
  (`TownDutySystem.Takes`, `MachineData.IsStorageBuilding`).
  **Engine**: another human faction's storage marked for [public use](../simulation.md#public-use) is a candidate of the player's finders (the
  operator's output and fetch, 242 and its kept trip, a builder making room, a 124 job's machine source) only as the active job's `PermaJob.HaulReach`
  (or, when unset or outside a list job, the faction's Haul to storage) takes it (`PlayerRoster.StoreReachOf`).
- **Observed** (the original 1.0.65, live, no mods; 2 runs): an operator with a job 87 and no backpack at an empty Grog Machine, water in a Water
  Tank and Wheatstraw in its storage outside the house: he fetched 2 Water, put them in, fetched 2 Wheatstraw, put them in and worked. With the
  house door locked he stayed Aimless. Given one Water by hand he put it in, also a second one while the machine held one, and also with no
  Wheatstraw anywhere, then stood Aimless. Meitou: a carried item an input has room for counts as supplied (`ProductionSystem.Unsupplied`,
  `CarriesFill`): 2 Water leave no room for Wheatstraw, and a job blocked for that put the water back, trip after trip (#4436).
- **Observed** (the original 1.0.68, no mods, 2026-11-23): at a bench an operator's job 87 fetched nothing. A Copper Alloy Bench with
  its Copper input emptied by hand and a General Storage Chest in the same room holding Iron Plates (listed first) and 11 Copper: the operator,
  with jobs on and nothing else to do, stayed Aimless beside the bench for two game hours and never went to the chest.
- **Sources of 124** (**Verified**, decompile): 124 needs state 67 at its storage, which row 94 Try filling machine achieves (its list A), so the
  planner runs 94's finder `FUN_14059d9b0` on the storage, then 92 at the source found and 124 at the storage. The finder finds nothing for a target
  without the vfunc `0x2f8` cast (a function 13 store); else it asks the target's
  `StorageBuilding` slot `0x560` (`FUN_140299c30`) for the records it wants: its item entry (`+0x448`) while that has room, the entry's item list
  when it has one; with none, slot `0x568` (`FUN_14029bab0`). Per record it calls `FUN_14059d000`, whose first pass is the loose items within
  1200 of the character ([NPC town machines](#npc-town-machines)), then the buildings. Row 92 at a loose item is `Task_Pickup`. Meitou
  (`ProductionSystem.LooseFor`): the records of the storage's `limit inventory` it and the hauler's main grid have room for; a storage for one kind of
  gear (ARMOUR, WEAPON or CROSSBOW `itemtype limit`, no list: Armour Storage, weapon racks) takes the nearest loose item of its type, whatever section the loose item keeps (a spawned one has none, **Observed**), and carried
  ones (`MachineData.HaulsAnyOfType`, engine choice); never an item another faction owns (engine choice); then the player machines' outputs ([job lists](../simulation.md#job-lists)). The item taken is kept for the trip
  (`CharacterCold.HaulItem`): while it still lies there the job is not blocked, wherever the walk to it leads (`FetchesLoose`, engine choice).
- **124 at a machine** (**Verified**, decompile and vtables): the job pass `FUN_14050e5b0` keeps a 124 job whatever the machine holds (its
  desire, AI slot 19 `FUN_140641550`, is always 1; it has no finder of its own and an empty list A), and the plan's 94 asks the machine's
  slots `0x560` / `0x568`, which the farm, crafting bench, generator and rain collector classes share with `ProductionBuilding`: the inputs
  that rate and hold none of their item or, with none such, every input below its capacity. So the hauler tops an input up as soon as one unit
  is used, and an empty input with no source keeps him from topping up the others. **Observed** (the original 1.0.68, #3270's save: three Bread
  Ovens, one hauler with a 124 job on each): an oven at Strawflour 4 of 5 with none of its inputs empty was filled back to 5, and he stood
  Aimless only while every input held its 5. Meitou: `Machine.FillOrder`'s rule (`ProductionSystem.AutoWork`, `FetchInput`). The 92 before it takes
  what the town wants, not the machine's room ([take](#npc-town-machines), `ProductionSystem.FetchTownWants`), so a trip to a well for a farm one
  unit short takes up to what all the town's farms lack (5 when a storage takes water), and the hauler's other 124 jobs put in what is left over.
- **Builder above or below a haul**: row 124 has no done states (list A empty) and needs `2 67 1` (**Verified**, the transcribed TaskData rows),
  so a 124 job higher in the list than a builder job can run once the builder carries a material its storage takes, and it puts the material
  back. **Observed** (Meitou, a player outpost, headless replay with the player's code mods): a builder with nine 124 jobs above its 125 fetched
  a site's one Building Materials into its backpack, the 124 on that storage took over at the next think turn and put it back, the builder
  fetched it again, about every 15 ticks. Meitou fix (Fixes page `Builders keep what they fetch`, on by default; `World.KeepMaterialsFix`,
  #1675): a 124 job's carried-item test (`ProductionSystem.Blocked`) leaves out a material of the site the character's running build work (2,
  247, 71, not dismantling) is on while that site needs work, owed or not (`ConstructionSystem.BuildsWith`): the builder delivers it, or keeps
  it while it helps build when others brought the rest; once the work ends the 124 puts it away. A builder job whose fetch has no room
  ([no room](#material-delivery), the original's plan failing) runs anyway with its squad's Ditch items on and a storage the 242 finder finds
  within 1200 (`ProductionSystem.CanMakeRoom`, `MakeRoomRange`, the loose-item reach): it ditches as a step of that job
  (`ProductionSystem.MakeRoom`), then fetches. Off, as the original: the job is passed over until something makes room.
- Meitou's operator hauling (Auto haul, an engine option): [simulation](../simulation.md) "Hauling". With Auto haul the same test
  of a 124 job leaves out an item the character's running operate work takes
  while an input of that machine has room for it (`ProductionSystem.ForMachine`, engine choice, #3428): a hauling job higher in the list than
  the machine's put each fetch straight back into the storage, and the machine never got any.

## House sales

Rules of `For sale:` and the price: [selected building](ui-screens.md#selected-building). **Verified** on the base game
(`HousePurchaseTests.The_Hub_has_a_ruined_Storm_House_for_4800_in_the_original_data`): The Hub's ruined Storm Houses have
interior meshes but no functionality record, their level states lack `sell home` while their resident templates
(`44421-rebirth.mod`, `44426-rebirth.mod`) set it; target 16, owner's `building cost mult` 2: 0.375 × 16 × 2 × 400 = 4,800.
`sell home` is the flag of the template the building carries, and a building carrying none is for sale (`FixtureRegistry.SalePrice`).

## Ruined by residents

**Verified** (decompile): the squad setup `FUN_14057f1f0` calls slot 104 (set destroyed) on the squad's home with `building ruined` of its template and slot 105
(`FUN_14055b520`, can be destroyed): true when the building's class (+0x198) is 7, GatewayBuilding, the `is wall gate` building (**Verified**, [pathfinding](pathfinding.md)), or it, or a part reached through `parts` at any depth, has a
`destroyed mesh`. So a home whose template is not ruined is set intact, a ruin of the level file too: set destroyed with false (`FUN_140557280`) clears the flag
(+0x1a1) and builds the standing building, and `FUN_14057f4c0` runs the setup for every home, a template with no members too (**Verified**, decompile).
**Observed** (the original's save `bench-bases-2026-10-27`): Blister Hill's Small Shack `23.22:667-Newwworld-INGAME`, destroyed in the level file, is saved
standing under `Civilian solo holy -small`. **Observed** (data, base game and its mods): 26 SQUAD_TEMPLATEs set `building ruined`, among
them `_ruined empty building (DEFAULT)` (`44421-rebirth.mod`), the `default resident` of Old Village (Deadcat, `50243-rebirth.mod`), whose level states are
intact and name no template. Its houses are ruins in the original (issue #145).

**A level file's own `destroyed`.** **Verified** (decompile, the building state reader `FUN_140552b70`): a level file's `destroyed` is taken only for a
building of the player's faction; any other building starts standing, and only its residents ruin it. A save's `destroyed` is taken as it is.
**Observed** (one save of the original): the two Warehouse Roofs of zone 35.27 (`2-` and `4-rebirth-INGAME`), destroyed in the level file and
nobody's home, are saved standing; the other level ruins saved as ruins are all homes of a ruined template. Meitou: `ResidentRuins.ReadAsNotThePlayers`,
before the towns are housed.

**A ruin holds no furniture.** **Verified** (decompile): set destroyed (`FUN_140557280`) destroys the interior's internal buildings and furniture (`FUN_14054f4d0`,
`FUN_140548580`), after the squad setup has loaded the template's interior; the layout names stay, and housing names a ruin's layouts as any home's
([layouts](factions-squads-towns.md#town-residents)). **Observed** (five of the owner's games): no saved building lies inside any ruin
(0 of 56, 56, 23, 23, 62), while 283 of 284 standing buildings with an interior name hold furniture; every saved ruin names no interior layout (its template
names none). Meitou: no reader lays out a ruin's layouts (drawing, lamps, effects, emitters, navmesh, and `TownBuildings`: no beds, nodes,
fixtures or item slots). A ruin a later housing stands (a town override's, or `FixtureRegistry.SavedStanding`) is laid out standing from the
names it has then (`TownBuildings.Stand`), as the original's squad setup loads those names' layout before it sets the home standing
([layouts](factions-squads-towns.md#town-residents)).

**A ruin's objects take their items with them.** **Verified** (decompile): `FUN_140548580` hands each furniture object to the destroy routine
`FUN_140799af0`, whose building branch unregisters it (zone, power, doors, sound, physical parts) and queues it for deletion after 5 seconds,
moving none of its items; the deletion runs its destructor, whose chain (production, storage, farm, generator, research and crafting classes)
ends in the UseableStuff one (`FUN_140562fd0`), which deletes the inventory (`+0x430`, `getInventory` slot 44 `FUN_1400f6cf0`), whose destructor
`FUN_14074b660` destroys every item ("clearAllItems"). So the items are neither dropped nor kept. **Observed** (the saves above): no
building-list entry has a ruin as its `isInsideBuilding` (0 of 15089 inside a building in the first; furniture the player places in a ruin
does, [placement](#placement)); a ruin's state keeps `serialised interior` 1, and
some keep `internalbuildings-<k>` handles naming no saved building (10 of the first's 56 ruins, 6 of another's 22), whose slots stay in the zone's
slot list (58 of 58 in the first's 20.32). **Verified** (decompile): with `serialised interior` 1 the load makes no interior, and the saved
`destroyed` is set without `setDestroyed` (`FUN_140552b70`), so a loaded ruin holds no objects and the save keeps no state for any: objects it
gets when it stands again start new. Meitou (`FixtureRegistry.Ruin`): a registered house set destroyed loses its doors and own lock, every
fixture of its interior with what it holds (containers, cages, beds, training dummies), its seats, and its item slots with the items lying in
them; whoever lies or is held in one is let out first, as when a bought house is emptied. A ruin registers none (`FixturesOf`,
`ItemSlots.AddBuilding`; a dummy standing alone in the town is a building of its own); its machines: [layout objects](#npc-town-machines).
**Observed** (headless, an unmodded save, each town registered before its override): Stoat's half-destroyed override (Lord Inaba dead) leaves its new
ruins with no fixture and no item slot and lets a character held in a cage of `39.16:24-Newwworld-INGAME` out; after a save and a reload the
Yabuta one (Tengu dead, Yabuta alive) does the same to 5 more houses (`39.16:586` had 27 containers, 6 beds and 25 slots) and stands 3 of the
earlier ruins up with their new layouts' fixtures and slots (`39.16:24`: Barracks, 19 containers, 2 cages, 9 beds, 17 slots); Free
Settlement's The Free City override (Tengu and Longen dead) stands its zone's ruins, 5 of them furnished (`44.39:14`: Mechanical Shop, 21
containers, 4 beds, 19 slots). A reload of either save (its zone files written) has the same.

Meitou (`ResidentRuins`): before anything reads the level data's `destroyed`, every town is housed by the population's rule ([town residents](factions-squads-towns.md#town-residents))
and each home of a ruined template that has a destroyed mesh is set destroyed in its level state; 71 base-game buildings (Old Village 10 of 10, Abandoned Town 9 of 9,
the library ruins). Any other home the level file has destroyed is set standing (`WorldLevelData.ResidentRestored`, `TownBuilding.RestoredByResidents`); 34 base-game
buildings, e.g. the Snailhouse bar of the Waystation in The Hook (`17.53:4-rebirth-INGAME`, issue #630), the Lost Library, the Lost Armoury, Mourn's shop, and one or
two `Trashed building` homes each in Bast and Endin, whose other buildings are ruins by their default resident. A saved `destroyed` false does not undo a level ruin
unless the player's repair saved it (`meitou town construction`; engine choice: saves made before this pass wrote those buildings intact), or the state is saved standing with the player's
`owner faction ID` and no Meitou keys: the original's repair (**Observed**, an original save: The Hub's Old Storm House `20.32:34-Newwworld-INGAME` and the Waystation's Watchtower
`38.29:7-rebirth-INGAME`, level ruins saved `destroyed` false under the player faction with 18 and 11 player buildings inside; the original loads the saved `destroyed`,
`FUN_140552b70`; `FixtureRegistry.RepairedByPlayer`, **Verified** headless: both load standing, the Hub's as the player's complete construction site). A saved `destroyed` true
does not ruin a building the residents leave standing while the save has the same `residents template` in it (or none, as the building) and no `meitou town construction`
(engine choice: saves made before such buildings stood wrote the level file's ruin; `FixtureRegistry.SavedLevelRuin`), and the next save has it standing. A home housing ruins now stands when the save has it intact under another `residents template` that is not `building ruined` (engine choice, `FixtureRegistry.SavedStanding`: the save was housed differently, e.g. before a mod added residents; **Verified** headless on issue #673's save, where `Bounty hunting for minor factions.mod` adds a Hub resident and the squatters' ruined template lands on the bar's Storm House `20.32:4933-Newwworld-INGAME`). A town's baked distant mesh is a fixed file of the install, drawn as it is (as
in the original). Meitou: `ResidentRuins.CanBeDestroyed` tests `is wall gate` for the class.

Meitou (engine API, not in the original): code mods can damage a town building that can be ruined, wearing a condition 0 to 1 down to a ruin, ruin
it at once or stand it up again (`FixtureRegistry.DamageBuilding`, `SetRuined`; [modding](../modding.md) "Damaging town buildings"). Only mods
lower that condition; the selected building's Condition bar shows it.

A [town override](factions-squads-towns.md#town-overrides) reads its zone back from the level file and houses the replacement's residents, so Meitou
(`FixtureRegistry.ApplyTownRuins`) sets each of the town's buildings in its own zone that is not the player's: a home of a ruined template that can be destroyed is a
ruin, any other home stands, and a building with nobody stands (a ruin of the old town too). Its other zones keep their state,
but housing covers them too: a home of a ruined template there becomes a ruin, any other home stands, a level ruin among them as well. **Observed** (an original save
after Stack's takeover): in Stack's other zones 19.28, 20.28 and 20.29 every home holds its takeover template (`squad template`) and that template's
layout names, `20.29:1019-Newwworld-INGAME`, a ruin in the level file, stands as a Battery Station with 7 objects, and the homes of `_ruined empty building` there
(`20.29:1015`, `:1017`, `20.28:8878`) are saved destroyed. A loaded save takes its ruins of standing buildings back, then applies its replacements again, a home in
another zone the save has standing standing too; the building states it writes carry them. The host replaces those
buildings' level placements (drawing, navmesh, lamps) and drops a ruin's particle effects (a standing one's come back); doors, locks and indoor sight follow. **Observed** (data):
95 overrides change ruins, e.g. Stoat (override) half destroyed 8, Catun (override) fishman takeover 14; Free Settlement to The Free City stands 7 up again.
