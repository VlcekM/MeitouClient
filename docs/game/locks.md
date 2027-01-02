# Locks, doors, cages, beds and shackles

Original-game rules for lockable objects and the tasks that use them. Task tables: [ai-tasks](ai-tasks.md);
carrying into beds/cages: [carry-loot](carry-loot.md); crime amounts and bounties: [economy](economy.md#crimes-bounties-and-prisoners);
lockpicking stat and XP core: [character-stats](character-stats.md). As built: [simulation](../simulation.md#cages-beds-and-locks). Function addresses are kenshi_x64.exe 1.0.68.

## Data

| Object | How it is recognised | Fields |
| --- | --- | --- |
| Cage | BUILDING `functionality` -> BUILDING_FUNCTIONALITY `function` 8 (BF_CAGE) | Base data: `Prisoner Cage` (hardness 50), `Spiked Cage` (25) use functionality `Cage`; `Prisoner Pole` (30) uses `Cage- prisoner post`; rebirth.mod `Peeler Machine` uses `skin peeler` (also 8) |
| Restraint (pole, peeler) | a cage whose functionality has `restrains movement` true | `Cage- prisoner post`, `skin peeler` |
| Bed | `function` 6 (BF_BED), 25 (BF_SKELETON_BED) | `Bed`, `Old Bed` (`sleeping`), `Camp Bed`, `Fish Bed` (`sleeping on floor`), `Skeleton Repair Bed` |
| Door | a BUILDING listed in another building's `doors` list (35 base records; [pathfinding](pathfinding.md) for `is door`) | `door type` (DoorMaterial: sound only), `always locks`, `lock level bonus`; motion fields `door axis/move dist/move speed/comes out` |
| Lockable container | BUILDING `has lock` true (all 10 also `has inventory`) | `Safe` (bonus 25, hardness 90), `Metal Chest` (10, 60), `Ancient Safe` (10, 60), `Secure Weapon Cabinet`, `Crossbow Locker` (15, 60), `Weapon Display` (10, 30), `Bandit Loot Store`, `Weapon Cabinet` (0, 30), `Secure Wooden Chest`, `Metal Box` (-15, 15) |
| Shackles | ARMOUR `is locked` true | `Prisoner Shackles` (`SHACKLES`), `Hive Prisoner Shackles` (`SHACKLES-BODY`): lock level 20, hardness 20; `Faulty Prisoner Shackles`: 5, 10 |

Probe over the merged base data (gamedata.base, Newwworld, Dialogue, rebirth): 603 BUILDING, 103 FACTION (**Verified**).

- BUILDING_FUNCTIONALITY `occupant selection` (beds, cages): selecting the building selects its occupant (editor text). Cage
  animations: `Cage` idle `stand 1` / `sitting idle`, dazed `sitting dazed`, KO `foetal`; the post uses `stand pole` for all slots
  including `animation lockpick`. Beds: `sleepinbed`. `use range` 25 cages, 15 beds (**Verified** data).
- FACTION `doors lock level` (default 40), `lock level random` (default 10): 78 factions at 40/10; others 20..80
  (Shinobi Thieves 80, Nameless 75, Traders Guild / Slave Traders / Skeleton Legion 55, Holy Nation 25) (**Verified** data).
- `cages lock level` and `containers lock level` exist in fcs.def and the data but are **never read**: the strings are absent
  from kenshi_x64.exe; only `doors lock level` and `lock level random` occur (**Verified**: byte search of the exe). Every
  building lock uses the doors value.
- SQUAD_TEMPLATE `initial door state` (DoorState CLOSED 0, OPEN 1, LOCKED 2, BROKEN 3): 959 templates, 935 CLOSED; LOCKED 18
  (labs, outposts, HQs, gate guards), BROKEN 4, OPEN 4 (**Verified** data). `public day` is read into the home building
  (`FUN_14057f1f0`, building +0xc8, saved as `is public day`); **`public night` is never read** (string absent from the exe,
  **Verified**).

## Lock object

One structure (0x28 bytes) serves doors, lockable buildings, cages and shackles (**Verified**: the same constructor
fields in the door constructor `FUN_14029fb40`, the functional-building constructor `FUN_1402a0900` and `FUN_14029a160`):

| Offset | Meaning |
| --- | --- |
| +0 | level, int, clamped to 0..100 |
| +4 | hardness, float (cut/break resistance) |
| +8 | owning object (building or item) |
| +0x10 / +0x14 | retry interval bounds, 5 and 20 s |
| +0x18 | pick time accumulator |
| +0x1c | time of the next pick roll, starts at 5 s |
| +0x20 | locked flag |
| +0x21 | broken flag |

**Effectively locked** = locked flag set, broken flag clear, owner not broken (owner virtual +0x308, slot 97: a machine's `broken` +0x3b6, a door's
+0x3ec, 0 for plain buildings) and level >= 1 (`FUN_140297d60` and every consumer; **Verified**). A broken or level-0 lock is open whatever its flag.
Meitou: `LockState.EffectivelyLocked` with `OwnerBroken` (a player cage or safe being dismantled, whose fixture stays registered while its machine is broken); doors test `DoorBroken` beside it.

Creation (**Verified**, `FUN_14029d860`): level = FACTION `doors lock level` + uniform int in [-r, r] (r = `lock level random`)
+ the BUILDING record's `lock level bonus`, then clamped (doors: values below 2 become 1; buildings: below 0 becomes 0) and
capped at 100. The faction is the building's owner faction at creation. A building gets a lock when its `function` is 8
(every cage and pole, regardless of `has lock`) or `has lock` is set; the lock starts unlocked. Hardness: containers and
cages use their own `hardness`; a door reads `hardness` from the **parent** building's record (the house, e.g. 40 for
houses, 20 swamp/old, 60 outposts), its bonus from the door's own record (**Observed**: argument traced to the parent in
`Zones_CreateDoor`). Shackles (`FUN_14089a440`): level = ARMOUR `lock level` clamped 0..100, hardness = ARMOUR `hardness`,
locked at creation (no faction term).

A player-built cage or safe goes through the same constructor (`FUN_1402a0900`, faction from the building's owner slot), so its lock rolls from the player's faction
(`204-gamedata.base`, Nameless: `doors lock level` 75 ± its `lock level random`, plus e.g. the Safe's bonus 25) and starts unlocked (**Verified** by decompile: the constructor
has no player case). Meitou
(`FixtureRegistry.RegisterPlayerBuilding`): a fixture `<site>` with that roll once the building is finished (engine: doors likewise), a cage then working as a town one; a safe's
fixture has no grid (its items are the machine's storage), so it gets no container verbs. Saved with the building's own lock keys (below).

Save sample (one of the owner's games, 51 zone files): `lock lvl` values span 0..100 with most at 15..50 (**Observed**).

## Lockpicking (Task_PickLock 76, Task_PickLock_Shackles 201)

- **Chance** (`FUN_140297dc0`, **Verified** by disassembly): with `L` = lock level and `s` = effective lockpicking skill,
  `p = 0.9` if `s >= L`, else `p = 0.9 / 2^((L - s) / 10)`. A character imprisoned in a cage (`Character+0x2f8 == 2`) uses
  `s - 10` for the roll and the shown chance; the skill condition does not subtract it (**Verified**).
- **Allowed** (conditions 166 `iHaveSufficientLockSkill`, 167 `...ForShackles`; `FUN_1408ca230`, `FUN_1408ca120`):
  `p > minimum lockpick chance x 0.01` (CONSTANTS 5 -> 0.05; strict). Otherwise "I'm not skilled enough..." (**Verified**, `AI::_setupGOAPFuncs` `0x140610250`).
  At 0.05 the cutoff is `L - s > 41.7`. State 38 `hasOneWorkingArm` (`FUN_140998470`, **Verified**) checks conscious, alive and at least one usable arm (otherwise "My arms are messed up..."). Neither rows 76/201/185/285/186/286 nor their tasks test carrying (`!47`), so a character carrying someone can pick or cut a lock (**Verified**).
- **Rolls** (`FUN_140297e50`, **Verified**): each task update adds the character's update time (`Character+0xc4`, the
  game-speed-scaled seconds since its last full update, see [game-loop](game-loop.md#the-character-update-budget)) to the accumulator. When it passes the
  next-roll time it resets to 0 and rolls `rand() < p`: success clears the locked flag; failure draws the next interval uniform
  in [5, 20] s. The first roll comes after 5 s. Expected time to open is therefore about `5 + 12.5 x (1/p - 1)` s.
  Meitou rolls on every sim tick with `world.TickSeconds` (`Picking.Step`, engine simplification): the original calls the roll once per task update, i.e. at the character's update cadence
  with the time accumulated since its last full update (coarser for characters outside the every-frame tier). The accumulated total is the same, so the time to open is statistically equal; a roll
  can come up to one update interval earlier and the crime booking is per tick. Per-character update tiers are not modelled (negligible effect).
- **Animation** (**Verified** `FUN_140520bc0`, `FUN_140359160`:86-90): every update the picker plays the `animation lockpick` of the cage it is itself held in (`FUN_140520bc0` is asked with the picker's own held-in building, its `+0x300`, never the target's), else `medic` (`crawl use` when crawling): a free picker at a prisoner post kneels (#2532), at speed `0.55 + 1.45 x 0.01 x skill` (the lerp `FUN_140015b63`, lo 0.55, hi 2.0; not a clamp). The speed is cosmetic: it does not change the roll timing. Meitou: `CharacterCold.PickWork` (set by `LockSystem` each picking or cutting tick), `AnimationSystem.HeldClip`, `CharacterAnimation.HeldRate`; a prisoner picking its own cage plays it in place of the caged pose (the base `Cage` names no `animation lockpick`, so `medic`; only `Cage- prisoner post` names one, `stand pole`). Task_PickLock_Shackles' update (`FUN_140359d90`) runs Task_PickLock's `FUN_140359160` first, so a shackle picker plays the same clip at the same speed (`medic` outside a cage; #1363); Meitou: `LockSystem.PickShackles`.
- **Weapon away** (picking and cutting; **Verified**, row table and `FUN_14060e540`): list B of 76, 201, 185 and 285 ends in isAtLocation (1)
  and !157, in that order; state 157 `hasWeaponEquipped` holds for a weapon of either kind in hand (156 ranged `FUN_140596a70` or 5 melee `FUN_140596a30`),
  and only 7 Sheathing weapon gives !157 (list A !5 !157 !156). The planner follows a node's first unmet B entry ([planner](ai-tasks.md#planner)),
  so the worker walks to the lock, sheathes there, then works. Task_SheatheWeapon's update (`FUN_140336c00` -> Character vfunc 0x2d0
  `FUN_1405cc820`, **Observed**) puts the weapon away at once in that one update: it detaches the `hands` attachment, clears the animation's
  combat stance flags (`FUN_14051c9c0`) and empties the combat weapon (`FUN_140897f30` with null), with no clip. Breaking (186 / 286, list B
  `38 1`) and unlocking need no sheathing; bashing (81, 226, 287) needs a melee weapon in hand (5). Meitou (`Lockpicking.Sheathe`): `Step`,
  `StepShackles`, `CutLock` and `CutShackles` first put a weapon in hand away, which takes that update with no time, crime or clip, for every
  pick and cut, the way through a door included (its walk's task stays on, so a player's character would otherwise keep the weapon out); a
  shackle worker in a fight leaves the shackles alone while it fights.
- **XP** (`FUN_1408c62e0`, **Verified**): after each roll, stat 37 gains `k x map[37] x ((101 - stat) / 101)^2` with
  `k = 1.2` on success, 0.24 on failure. The lock level is passed but unused.
- **Bar** (**Verified**, Task_PickLock slot 2 `FUN_140359160`): each update sets the task's floating bar
  (`FloatingProgressBar::ProgressBarWidget`, `FUN_1406e8580`, layout `Kenshi_ProgressBarPanel`: `ProgressBar` fill, `Text`
  caption) to pick time / next-roll time and its caption to "Lockpicking (Chance {p}%)" with the cage penalty. Only a player-faction picker
  has the bar: `ProgressBarTask`'s start (`FUN_140331ca0`, **Verified**) makes it only when the character's faction (vfunc `0x58`) has
  `+0x250` set, and the update skips the caption with none, so an NPC picking a lock shows only the floaters below (#1313).
- **Messages/sounds** (**Verified** `FUN_140359160`): after every roll, success or failure, any picker (no player check) gets a
  floating label (`FUN_14073faf0`, font 0 small) 15 units over it: "Pick success!" (0.4, 0.8, 0.4, alpha 0.9) or "Pick failed"
  (0.7, 0.4, 0.4, alpha 0.7), the stealth KO's colours; no name, no log line. Success also plays `Character_Unlock_Success`.
  Meitou: `LockSystem.PickFloater`, shown whatever the floaters option. Wwise events: [audio](../audio.md#characters-footsteps-combat-voices).
- **At the door** (picking, cutting, breaking, locking, opening; **Verified**, `AI::isWithinChoppingRange`, [work distance](buildings-production.md#work-distance)):
  within the door's reach on the ground and within 130 of its height, so not from the floor under a door up a ramp. Meitou: the walk to
  `LockSystem.WorkSpot` aims at the leaf's foot, not the door's position (its host building's origin: 210 under the ramp door of `40579-Newwworld.mod`,
  **Observed** #1405), `AtWorkSpot` holds the 130 against that foot, and keeps a walker's work spot on the side its walk aims at (a ramp round the
  building passes nearer the inner side).
- **At a container** (picking, cutting, breaking; **Verified**, `AI::isWithinChoppingRange` `FUN_14059c6d0`: the flat reach and the same floor,
  else less than 15 apart inside a building): Meitou stands in for the floor number with the opening's test (`ContainerAccess.SameFloor`, within 20
  of the container's origin, its walk floor lying up to 17 under it, #292; one that stands
  on other furniture is worked from up to 45 under it on its floor number in its building, #4383, engine choice), so no container is worked from
  the level under it. The flat reach is measured from its use node nearest the character or its walk's goal, or from its position (#4416). **Observed** (#1729,
  Ancient Lab `28.43:2-rebirth-INGAME`, `probe force <name> strength 28.43:2-rebirth-INGAME/176 250 --nav`): a walker sent from floor 0 climbs
  to floor 2 and is at a Metal Box there at height 1195 (its origin 1198.6), where the strength test answers.
- **Target** (`Task_PickLock` slot 5): a building handle (a door resolves to its lock-owning object) or a **character**, meaning
  that character's cage (only when they are in a building prison). Shackles: the item handle, or a character, meaning their
  worn shackles. Self-targets are allowed: the caged character picks its own cage, a shackled one its own shackles (both
  task rows carry the -10 penalty when caged). A caged character picks another cage where it stands while row 76's `isAtLocation` holds for it
  (`AI::isWithinChoppingRange` `FUN_14059c6d0`, not moving): flat distance to that cage's use node nearest it below twice its `use range` (25 for
  cages, so 50), on its floor; the walks that give `isAtLocation` (1, 29, 67: category 0x63) are not in the imprisoned (4) or chained (0x10)
  repertoire, so a farther cage has no plan (**Verified**, decompile and the row table; #1594). Meitou: `LockSystem.PrisonerReaches`,
  also for Use Tools and Use Strength (below), measured from the floor under the prisoner's own cage (`HeldFloor`: it is held at that cage's
  origin, up to 19 over its floor, #1383).
  Another character's shackles (201, 185, 186) the same way: `isAtLocation` on a character, not moving, is its radius + 7 x 3 (7 x 2 when it
  is down) doubled, on the same floor ([work distance](buildings-production.md#work-distance)). **Verified** (#2889, the original 1.0.65
  through the harness): a character that got into a free cage on the upper floor of Heft's police station was offered Unlock Shackles on the
  prisoner in the next cage, about 18 away, picked them where it stood ("Pick success!", the freed prisoner's "Alright!"), and got no plan for
  those of a prisoner about 57 away (the order stayed queued, no task). Use Tools and Use Strength were offered in the same menu but not run;
  that they reach as the pick does rests on the row table (category 0x55, above). Meitou: `LockSystem.PrisonerReachesWearer`.
  Task list B also needs `hasOneWorkingArm` and no weapon equipped.
- **Crime** (**Observed**: `FUN_140852c80`, the pending-crime setter of [economy](economy.md#116-booking-factions-and-police-hits-observed),
  called on every update of the task, before the roll): a building owned by another faction -> code 2 (Burglary) against the
  owner faction, a cage or pole holding a prisoner too; code 7 against `+0x1a0 -> +0xe0` (the slave owner) only for a task target that resolves to a character (`FUN_140798090`), which a fixture never does. **Verified** (#2943, the original 1.0.65 through the harness): Pick Lock from the menu of a Shek police prisoner pole holding a jailed non-slave Berserker set the picker's pending crime to code 2 with Shek Kingdom as the victim faction (character `+0xf0` crime record, `+0x58` code, `+0x60` faction). Meitou: `Lockpicking.Crime`. Another character's shackles (`Task_PickLock_Shackles` `FUN_140359d90`, `Task_CutShackles` `FUN_140359f80`,
  `Task_BruteForceShackles` `FUN_140352c50`; **Verified**): code 7 against the same field, the wearer's slave owner faction, with the
  wearer's owner handle as the victim; cut and break book code 2 against faction 0 for a target that is no other character. economy.md lists code 7 as "Terrorism" (from the game's name table).
- **No opening** (**Observed**, decompile): a picked container's window does not open. The order is the one task 76 (another faction's locked UseableStuff answers 76 from
  slot 131 `FUN_140299230`, the order `FUN_1405d20d0` queues nothing after it), and Task_PickLock's update and end (slots 2, 3: `FUN_140359160`, `FUN_140337fe0`) open no window
  (the loot window `FUN_140791830` is Task_Loot_Order's); the player then opens it as an unlocked one. Meitou likewise (`LockSystem` picking).
- **Success side effects**: the picker's own squad's "house locked" flag is cleared when the door is of its own home (**Observed**, `FUN_140359160`: a stranger's pick leaves the owners' flag set, until a non-player's Task_OpenDoor on its way in clears it, [Doors](#doors) "Residents"); a freed character gets relation event 0xd from
  the picker (0xe on every failed roll, spoken by the captive or the shackle wearer, no player-only test; **Verified**, `FUN_140359160` event code defaults to 0xe, 0xd only on success). Event 13's memory side effect does not run for 14.

## Cutting and breaking (285 / 185 cut, 286 / 186 break)

On shackles the context-menu verbs are "Unlock Shackles" (201), "Use Tools" (185) and "Use Strength" (186) (`FUN_14079b2d0`, **Observed**).
A locked shackle cannot be unequipped: "This item is locked in place and cannot be removed. You can try to pick the lock, find a saw, or use brute strength."

Same targets as picking; Task_CutLock / Task_BruteForceLock share the shackle tasks' update (**Verified** vtables).

- **Cut** (`Task_CutShackles` slot 2, **Observed**): needs `hasTools` (state 122). Each update: hardness -=
  `clamp(0.01 x a x b, 0.05, 0.2) x dt x 2`, where `a` is `FUN_1406457e0(medical, 1, 1, 1, 0, 1, 0, 1)` (hunger, limbs, robotics and gear, same as
  `FUN_140338090`, **Verified** disassembly of `FUN_140359f80` at `0x14035a277..0x14035a29b`) and `b` is strength x scale; the break test below uses
  the same effective strength. Meitou: `Lockpicking.Strength`. At <= 0 the
  best tool is consumed (a tool: ITEM `item function` 9, e.g. Hacksaw; `hasTools` `FUN_1405989e0` tests item `+0x124 == 9`, **Verified**) (aborts if none), the lock's broken flag is set, "Shackles broken!" (also for locks).
  **Animation** (**Verified** `FUN_140359f80`): every update first plays the clip Task_PickLock picks (`FUN_140520bc0`: the `animation lockpick` of the cage the cutter is held in, else `medic`) at the same lockpicking-skill speed, through the record's own layer (`FUN_1405b7ac0`), so a cutter plays the picker's clip. Meitou: `LockSystem.StampCutWork` on all three cut paths (an order, shackles, a door on the way; #2090).
  The bar's caption is "Cutting: {1,num}" with the hardness x 10 as a whole number, set each update like the pick's (`FUN_1406e4910`, **Verified** `FUN_140359f80`; no fill is set there). Meitou: `World.CutBar`, the fill empty, for locks and shackles (#656: a safe of hardness 60 takes 270 s at strength 11 and showed nothing). Same crime rule as picking (2 for own-target / buildings, 7 for another character).
- **Interaction time** (Meitou, multiplayer only): a server's `--interaction-time` divides the time each update of a pick or a cut works the
  lock by ([server rules](../replication.md#server-rules)); 1 without a server.
- **Break** (`Task_BruteForceShackles` slot 2, **Observed**): instant; succeeds when effective strength x stat scale > 3 x hardness,
  else "I'm not strong enough to do that". Sets broken and the hardness to 0, plays Character_Unlock_Success, logs "Shackles broken!" and floats "*Crunck*" (both, **Verified** `FUN_140352c50`), and fires event 13 UNLOCK_MY_CAGE_OR_SHACKLES at the freed character (a cage's occupant, the shackles' wearer) from the breaker (`LockSystem.BruteForced`).
- **Taking off** (`Task_TakeOffCuffs` 219, **Verified**): its update (slot 2, `FUN_140349d00`) queues a world event (kind 5, the
  character's own hand, de-duplicated on the GameWorld list `+0x5c8`) that `FUN_1407b65b0` replays as `Character::setChainedMode(character, false)` (`FUN_14032e590`): the chained flag `+0x320` is cleared and the worn locked
  armour (`LockedArmour`, vfunc `0x2f0`; boots section 9, else section 5, `FUN_1405c8a10`) is removed and destroyed through the inventory (vfunc `0x30` `removeItemAutoDestroy`, `FUN_140745de0`, into the item destroyer `FUN_140799af0`), so nothing drops (#1716);
  a player faction's character is refreshed. The inventory's equip and unequip handlers (`FUN_1405dbd80`, `FUN_1405dc310`, **Verified**) also set and clear the flag when an ARMOUR piece with a lock (vfunc `0x2f0`) goes on or comes off, whatever its lock state: a picked, cut or broken lock leaves a wearer chained (none of the pick, cut or break paths calls `FUN_14032e590`). Meitou `LockSystem.Chained`: wears a piece with a lock.
  219 needs !114 (not wearing locked shackles) and gives !134 (`isChained`); 202 Escaping plans 201 / 185 / 186 for the first, then 219.
- **Sounds** (**Verified**, strings and callers). Slot 1 of Task_PickLock (also Task_PickLock_Shackles), Task_CutShackles (also Task_CutLock) and Task_UnlockDoor posts the `Character_Unlock` loop on the character; Task_BruteForceShackles has no slot-1 sound.
  `Character_Unlock_Success` comes from slot 2 when a roll, cut or break succeeds. Slot 3 (the task's end, success included) of Task_PickLock and Task_UnlockDoor posts `Character_Unlock_Fail`, which only stops the loop. Task_CuffTarget (putting shackles on: "Restraining" bar, `medic` animation) posts no event.
- **Bash door** (81/226/287, `Task_BashDoor`, update `FUN_140348c10`, **Observed**): needs a weapon (animals use their natural
  one; an unarmed person draws its fists, see "Weapon in hand"); humans play `stonemine` at speed 1 on every update in reach (Meitou: `CharacterCold.BashSwing`, `AnimationSystem.BashClip`), the blow lands when the clip's progress crosses 0.6 (**Verified** `FUN_140348c10`: it compares the named clip's progress with the previous update's, which the task start sets to 1, so the first blow is 0.6 into the first cycle, then one per cycle; an animal plays another clip: `FUN_140887420` returns the first attack technique in data order (loader `FUN_140888ca0`: not `disabled`, no block or dodge) whose per-category flag for the animal's weapon category is set, played at speed 1; the blow is at 0.6 of that clip's progress as for a human and the clip restarts once its progress reads past 0.98 (double `0x1416c0b90`) - **Verified**; Meitou `CombatSystem.AnimalBashSeconds`, the clip length over `anim speed mult` is **Observed** reading). Each update books Burglary (2) against the owner. A blow
  (door vfunc 62, `FUN_14029d690`): the attacker's damage packet, x0.25 for an animal (vfunc 0x248), then
  `f = clamp(2 x blunt + 0.5 x cut, 20, 60)`; 0.015 x f comes off the door's own construction progress (`getBuildState`, slot 69, returns
  the door's Building +0x160; `constructionProgress` +4 = the Building's progress `+0x164` in material units, see Repair); the lock's hardness is not touched
  (Meitou: `Fixture.DoorProgress`, `LockSystem.Damage`, a fraction of the door record's target (`Fixture.DoorTarget`, its materials) that a blow takes 0.015 f / target off, as Repair adds; saved as `construction progress<i>`, [save keys](#save-keys); a template's BROKEN door starts at 0, engine reading). At <= 0 the door is broken, its lock
  unlocked and the door opened, sound `Break`; the progress is not clamped, so the breaking blow's excess stays below 0 (Meitou too) and the
  panel's `Door Condition` row reads it ([selected building](ui-screens.md#selected-building)). The task ends once the door is broken, open or opening; no timer (**Verified**, `FUN_140348c10`: the door's vfunc `0x3e0`
  `FUN_1402adcc0` returns the door itself, so the "lock owner" tests are the door's own broken flag `+0x3ec` and state `+0x380` 1 or 2; the lock object's locked and broken flags are never read,
  so a closed unlocked door, or one whose lock was cut, is struck on). The Burglary booking comes on every update that passes the in-the-way test, before the blow test.
  **Weapon in hand** (**Verified**, row table): list B of 81, 226 and 287 holds 5 (a melee weapon in hand) ahead of 57 (at the door), so the
  planner's 6 Equipping weapon draws it first, at once in one update ([combat](combat.md#fight-lifecycle-and-orders)), then the basher walks to
  the door. An unarmed person bashes with its fists (**Verified**): state 5 (`FUN_140596a30`) holds when the character's held weapon (vfunc
  `0x3c0`, CharacterHuman `+0x6d8`) is set and not ranged (item vfunc `0x2d8`); 6's `Task_EquipBestWeapon` (`FUN_140346c30`) with no weapon
  to draw equips nothing, and the equip handler (vfunc `0x3d8`, `FUN_1405dbf80`) takes nothing as the fists item (`+0x6d0`, built by vfunc
  `0x428` `FUN_14062acf0`, "fists lv1") and holds that; unequipping (`FUN_1405cc820`) clears `+0x6d8`. So 6 is planned on its own list B
  (`!139 38`: not swimming, an arm that works) for anyone, and the blow is the fists' packet. Meitou: `DoorPlan.BasherHolds` (5 read as a weapon
  held or to be drawn, the fists counting through 6's 38 and !139), shared by `GatePlan`. Meitou (`LockSystem.DrawForBash`): a basher out of a fight (the Smash order, a ransacker's errand, a way through a door) draws its
  melee weapon before it walks, which takes that update, and a player's character keeps it out while it bashes; a fighter's weapon is its
  fight's.
  Meitou: every basher (the player's Smash order, a planner NPC, the pursuit's) books Burglary each update in reach against a door owner other than its own faction (**Verified**, `FUN_140348c10`, shared by rows 81/123/226/272/287/290); an NPC basher still drops its plan once the door is no longer locked (its planner replans).
  - **Who** (**Verified** scans): only the planner makes 81 and 287; 226 is the player's Smash order (not a provider, desire 1). Row 226's own list B is `!70 !128 5 57` (**Verified**, row table): the order is refused on a door of the smasher's faction or of an ally's (`LockSystem.SmashRefused`); the context menu already offers Smash only on doors not owned by the player's faction.
  - **When** (**Verified**, evaluator `FUN_140597030` is one function for state 59 on every goal: `FUN_1405499a0`, a door broken, open or opening): a row needing DESTINATION_IS_ACCESSIBLE (59; every walk to a target, attacks, entering) finds the target's building without an open
    door (`Building::hasAnOpenDoor`: none, broken, open or opening; a closed unlocked door counts as shut). 85 Open destination door (finder: that building)
    wants DOOR_IS_OPEN; its providers, in ascending type, are 72 Opening door, 81 and 287. Locked: 72 needs !54, which 78 (own door only) or 81 could give, and
    81 (B: not mine, not allied, a weapon, at the door) wins, walked to by 82. 287 is the break-out twin (LOCATION_IS_ACCESSIBLE 60 → 84 → 74 → !55).
  - **Desire** (`AI::scoreAggressiveAction` `FUN_14079d1a0`): 0 for a building in the basher's home town; 1.1 for a bandit (NPC type 8); a player character 1.1
    when aggressive, against an enemy or a not-real faction, else 0; an NPC 0 towards an ally (or in a war campaign), 1 towards a hostile faction (**Verified**, `FUN_1406b26d0`: another faction, relation at or below the hostile threshold; the coexistence flag is not read; Meitou `FactionRelations.IsHostile`), else 0
    for trader, civilian, diplomat or adventurer factions and 1 otherwise. Picking and breaking score 0.1, so a bash beats them. A bandit
    (1.1 > 72's 1) bashes even an unlocked closed door (81 reads no lock); Meitou `DoorPlan` uses the exact state for attackers and ransackers alike, and a planner basher drops its plan on an unlocked door unless it is aggressive (desire over 1).
  - **Door and place**: the building's one door (`getDoor`); at it within the door's reach of its marker (25, 45 for a gateway; x2 standing), height 130.
  - **Impossible**: no door, or a character ahead within a gap of 10 that a ray along the facing hits (any character).
  - Meitou ([simulation](../simulation.md#cages-beds-and-locks)): `DoorPlan` runs this search for NPC attackers whose target is shut in.
  - **Animals**: an animal's attack 227 (0x20) needs 59 too (**Verified**, row table), but the only provider of 59, row 85, is registered 0x41, so
    no plan of its attack bashes a house door, although 81 / 226 / 287 (0x21) are in its repertoire. Gates are another chain (90: 122, 121, 123, all with
    0x20). Not checked in the running original. Meitou (engine choice): an NPC animal bashes a locked house door as a person does. Played with the row table's
    rule, four Bonedogs stood at their place in the fight for as long as the door held. A closed unlocked door it neither opens nor bashes, as in the
    original (`DoorPlan.BashDesire`): it gives the target behind it up.
  - **Gates** (123/290 Bashing gate, [table](ai-tasks.md)). Every walk row (1, 29, 67, 82, 163, 199) needs
    `DESTINATION_NOT_BLOCKED_BY_FORTIFICATIONS` (90; **Verified**, registered by name in the condition table `FUN_140610250`, evaluator
    `FUN_140597160` via `FUN_1405a28a0`): true when the walker's gate code (`amInsideTownWalls`, slot 0x118) equals the destination's, or
    either is -1; otherwise true only when the gate state between the two codes (`FUN_1402eb070`) is 1 (open or broken), or the target is a
    building whose own code links to the walker's code with state 1 (**Verified**, `FUN_140597160`: only when the two codes differ and neither is -1; for a destination of type 0, a building: a gate building with a door tests the walker's code against the door's gate code, `+0x378`,
    through the state map and passes on state 1; any other building passes when its own object's gate code, at its position, equals the walker's; then the pair test above). Meitou: `LockSystem.NotBlocked` compares the codes of two positions;
    the planner's building destinations pass the door point (`DoorPlan`), which is that second test, and no gate building is a destination, so no overload is added. Providers of 90: 122 Open gate (needs !54 unlocked) and 270 Assaulting
    town; 123/290 give !54 and 56 at a gate (91, walked to by 121). So raiders breaking a locked gate is the planner's chain on gate codes
    (the chain itself is an inference from the table, as for 81; the user reports it in play). Codes and states: [gate codes](pathfinding.md#gate-codes).
    Meitou: an NPC whose walk finds no path because the first gate on its route is shut goes to that gate, unlocks it when it is its own and opens
    it (`LockSystem.GateOnTheWay`; 122, 78, 72); at another faction's locked gate, and on 36 Patrolling town, it stays where it is.
    Meitou: a fight's melee row and a combat goal's Moving step toward a pick 500 or more away share it (`LockSystem.BlockedForFight`, `AiSystem.Fortified`):
    a route the attacker would bash through starts the fight, whose gate check (`FindGateBasher`, `GatePlan`) bashes or gives the target up.
    122 and 270 are restricted rows, offered to every NPC plan (**Verified**, `FUN_14051bae0`: the acting character's faction is not the player's, [planner](ai-tasks.md#planner)), so raiders plan the gate chain. Meitou: [simulation](../simulation.md#cages-beds-and-locks) ("Bashing gates").
    270 (Assaulting town, desire AI slot 68 `FUN_140597a20`: 1.0 when non-destroyed player-owned non-allied status town, **Verified**; effect state 163 `isBuildingDestroyed`, provided by 272 Smashing, which shares 123's desire function `LAB_14000dc29`; its finder `LAB_14001bcca` is a `jmp` to `FUN_1405a3f60`, **Verified** by the exe bytes): with a current town (Character vfunc `0x78`, whose gate code `+0x118` comes from `FUN_1402f03e0` evaluating `NavMesh::getGateCode(town->Position)`, **Verified** decompile) it first returns the route gate as 122's finder `FUN_1405a28e0` does via `FUN_1402ebdd0` (the route to the hand's object, else to that town; picks any intact gate with door state != 1 regardless of lock; factor 1, 0 without a gate), so 270 -> 272 bashes the same gate door (`FUN_140348c10` resolves a hand to a building's door, else bashes the object itself); a target that is a building in the looker's gate region is kept; only when no gate is found does it scan the place's wall buildings (function mask `0x100000`, `BuildingFinder_WallsToSmash` `FUN_1405b0da0` skips short pieces `FUN_140297fd0` and connectors/wedges `FUN_140297fb0`, keeping only `link type` 0 and 3, sorted by distance) for the first whose gate code is the looker's (`FUN_1405b0eb0`). The gate codes are flooded from gates only ([gate codes](pathfinding.md#gate-codes)), so for two different known codes a gate route normally exists and the wall scan is **Observed** to be a rare fallback. Meitou: as a standalone goal (`AssaultGoals`), 270 plans `270 -> 272 -> 67 Running` (walking to the gate or wall, state 90 on 67 evaluated at the picked target outside, and on 270 at the hostile player town's gate code) while blocked and starts `BashErrand` on the gate door or wall line (`LockSystem.Smash`), its walk (67 Running) going to the gate leaf's stand spot on the walker's side or to the wall (#2026); under `GatePlan` (row 4 melee pursuit), state 46 is only planned once within reach (`SiteReach.Wall` 60) of the nearest wall (`LockSystem.NearestWall`), and `LockSystem.Smash` strikes with the attacker's packet (x0.25 for animals) through the wall formula shared with combat (`CombatSystem.StrikeWall`: clamp((2 blunt + 0.5 cut) / 2, 10, 60) x 0.003 of the wall line's progress, destroyed at 0). No crime is booked (only doors book Burglary). `CharacterCold.BashWall` marks that `Bashing` names a wall site.
    Desires (**Verified**, the registrations and `FUN_1405992f0`): 123 and 272 weigh slot 36's aggression shared by the squad mates on the same gate or
    wall (alone or with one: all of it; 2 to 8: divided by their number; 9 or more: 0); 290 weighs slot 19's 1.0 whatever the aggression. 91
    `AT_LOCATION_FORTIFICATION_GATE` (**Verified**, evaluator `FUN_1405a25b0` reached through two thunks from the registration in `FUN_140610250`)
    tests a building target's door (the building itself when it is one) with the chopping-range test `FUN_14059c6d0`, so on a house door it is
    "at the door" and 121 walks there. Meitou `GatePlan` and `DoorPlan` (`RowDesires.GateBashDesire`, `LockSystem.MatesBashing`) give 290 the
    aggression of 81 (engine choice: at 1.0 the chain 121 -> 290 would bash any locked door or gate in the way, not confirmed in play).
    An NPC person's melee attack (row 4, list B `!140 !139 27 60 90 59 37 !69 41`, **Verified** row table) needs 90 too, so with the route to
    its target locked its plan walks to the gate and bashes it (121, 123) before `Task_MeleeAttack` starts: no melee chase runs until the gate
    is through. A player's character (row 5) has no 90; an animal's row 227 has it (**Verified**, row table). Meitou (persons only: an animal keeps
    chasing until the check gives it a gate to bash): the pursuit does not chase such a target
    (`PursuitSystem.BashesFirst`, `LockSystem.LockedBetween`), `CombatSystem.BlockedMelee` keeps those fighters and active bashers (`CharacterCold.Bashing`) from engaging or swinging across the gate, the bash check gives the bash, a basher keeps its target, between two bashes too (`CombatSystem.CanRepick`; the in-fight choice runs in the melee task's update only, `FUN_14034ca40` to `FUN_14060d6a0`, **Verified**),
    and when the check plans none (refused, or no gate or wall) the plan fails: the target is given up as an unreachable one
    (`LockSystem.PlanFails`, `PursuitSystem.GiveUp`; engine reading of the failed plan) and the fight looks for another.
    123 / 290 also list `!158` (`iAmBeingMeleeAttacked immediate`, Character `+0x2b0`, **Verified**: thunk `140042866` returns that byte; [threats](combat.md#fight-lifecycle-and-orders)), so a basher with a melee threat in reach does not plan the gate bash: `GatePlan` reads `CombatSystem.ImmediateThreat`.
    272 lists it too. The plan step tests a running task's list B as well (`FUN_14050d970`, **Verified**, [planner](ai-tasks.md)), so an enemy coming
    near ends a running gate or wall bash: `LockSystem.ThreatStops`, for the bash of a fight.
- **Repair** (order 95, `Task_Build`; **Verified**: `FUN_1407fc6e0`, `FUN_1405595a0`, `FUN_14034a440`, `FUN_14029fb40`): a door is a Building of its own whose progress a builder raises. Slot 70 pushes the same work as for a site (`lerp(0.3, 2, engineering/100) x dt` x options, falloff), x3 for a door (`+0x1a0`, `DAT_14168a254`); `FUN_14029fb40` leaves the complete flag set on every door,
  so `FUN_14054a3f0` never stalls it and repair needs no materials. Progress above 0 calls slot 98 (`FUN_1402adca0`: only sets `+0x3ec`) with 0: the door is no longer broken (the lock is not touched; it stays open and unlocked from the bash). The task ends once progress / target (`FUN_140547200`, at most 1) reaches 1; the door never "completes" (no message). A right click on a complete, broken, own building (only doors report broken, slot 97) gives order 95 (Shift: job 125 Engineer, [table](ai-tasks.md)); the held menu offers 95 on a damaged one too (target above progress), before the
door's own rows, locked or not ([ui-input](ui-input.md) "Context menu verbs"). Meitou: `DoorVerbs` gives an own broken door Repair alone and a
damaged one (`DoorView.Damaged`: progress below 1, not broken) Repair before Unlock / Lock and the rest (#1571); `ConstructionSystem` (`BuildOrder` on a door fixture id, own doors; `DoorStep`): the character walks to the door's work spot (on its walkable floor at the leaf's foot height, `LockSystem.AtWorkSpot`), adds `Rate x work / Target` of the door's record to `DoorProgress` (a fraction), clears `DoorBroken` above 0 and stops at 1 (`RowStates` 71 `isBuildingDamaged` holds while `DoorProgress < 1`, so row 95 stays queued until whole); one falloff counter per door per tick. The Engineer job (125) picks such a door of a complete building
  as its work too ([builders](buildings-production.md#builders-and-dismantle)).

## Doors

- **Verified** against the intact base-game collision meshes with `BuildingFootprints.MeshDoors`. Door 0 faces local +X
  on the Bughouse and L-House. It faces +Z on the Storm House, Longhouse, Watchtower, Y-House, Stephouse, Snailhouse
  and Stationhouse. The Storm House and Snailhouse entrances are offset toward negative X.
- Door object fields (**Verified**: save writer `DoorStuff` slot 148 / reader 149): `state` (+0x380: 0 closed, 1 open,
  2 opening, 3 closing; this is not the DoorState enum), `doa` open amount (+0x37c, 0..1), `broken` (+0x3ec), `gatecode` (+0x378, written only:
  the reader sets the code to -1, [gate codes](pathfinding.md#gate-codes)), `wants lock` (+0x384), and the lock (`lock lvl`, `locked`, `broken`,
  `hardness`). `wants lock` starts from `always locks` (gates).
- **Destroyed buildings have no doors** ([pathfinding](pathfinding.md) "Destroyed interiors", `Building::createPhysical`) and no lock: **Verified** by census, the
  level data's states of destroyed buildings (both Hub `Defensive Gate IV`, `4400-`/`4617-Newwworld-INGAME`) and two original Hub saves carry no
  door or lock keys for them (those saves write them only for the Hub's intact Bar and Residential Small). Meitou registers no door or own lock
  for them; their interior fixtures stay.
- **Motion** (**Verified**, constructor `FUN_14029fb40`, update slot 28 `FUN_140299030`, pose `FUN_140298d10` by disassembly): doors
  slide, they never swing. Open (`FUN_140297040`) works only from state 0 -> 2 and tests no lock; close (`FUN_140298c50`) only from
  1 -> 3, not on a destroyed door. Each frame `doa` moves by frame time x `door move speed` (+0x388, default 0.5 before the record
  is read); at 1 the state is 1, below 0 it is 0 and, with `wants lock`, the lock is set (`FUN_1402969f0`). Sounds `Door_Open`,
  `Door_Close`; `Door_Shut` at both ends. Leaf offset from its closed pose, `d` = `door move dist`, `o` = `door comes out` (both signed):
  `o = 0`: `slide x d x doa`; else `t = |o| / (0.25 |d| + |o|)` and `doa < t`: `out x o x doa / t`, otherwise
  `slide x d x (doa - t) / (1 - t) + out x o`. `slide` is the door collision shape's local axis `door axis` (0 X, 1 Y, 2 Z); `out`
  is the shape box's thinnest other axis, sign-flipped by a dot test against the shape position (`FUN_14029cc90`; the reference
  point is not decoded, **Observed**: Meitou points it away from the part's origin, which matches the Storm House doors in game).
  The axes are the box's in the collision file's Z-up PhysX frame (actor and shape pose composed), so an unrotated box's axis 1 is
  the part's -Z and axis 2 is up (**Observed**: with this frame no door of the 35 slides along its thinnest box side, and
  Defensive Gate IV lowers from the top as in game; the mesh frame instead slid 5 Storm House doors through their own thickness).
  Data (35 door records): houses slide sideways (axis 0, 16..30 units, speed 1); defensive gates (65..100, speed 0.2..0.25), Saloon,
  Makeshift Gate Panel and Storm House B/D/F..I lift (axis 2); `Concrete Gate Door` (85) and Moor C doors slide sideways (axis 1);
  Outpost Door III/IV sink (-20, -27); 14 TwoStorey doors step out 0.6..13 units first.
- **Who opens and closes** (**Observed**, callers of the two functions): opening: Task_OpenDoor (its start and update; the update
  fails on a locked lock), the door panel button, a broken lock (bashing), dialogue effect 0x36 (the speaker's building's door).
  Closing: Task_CloseDoor, Task_LockDoor and the door panel. The planner opens doors for walks: Moving (1, 29, 67) lists states 59
  `DESTINATION_IS_ACCESSIBLE` and 60 `LOCATION_IS_ACCESSIBLE` in list B, which tasks 85 / 84 make true: they are `Task_Blank` goal-style rows (**Verified**, the factory list) whose finder picks the door and whose effect 52 / 53 is
  provided by `Task_OpenDoor` 72 / 74, the task that opens it ([ai-tasks](ai-tasks.md)). Nothing closes a door behind a walker: only the lock tasks list a closed door (`!52`), and no
  AI package lists tasks 73/75 (**Observed**: TaskData and package census).
- **Gate guards open their gate**: row 180 Man the gate (desire AI slot 19 `FUN_140641550`, constant 1; AI_TASK `targeting` 4 HOME_GATE)
  lists 91 and 52 DOOR_IS_OPEN in list B (**Verified**, `FUN_140319a60`); its registration also sets the never-finished byte +0x15 ([desire and commitment](ai-tasks.md#desire-and-commitment)). 52 (`FUN_1405a3ad0`, **Verified**) takes a building target's door
  (vfunc `0x3e0`) and holds when it is open (1), or opening (2) with `doa` above 0.8. So the planner gives the guard on that goal 72 Opening door
  and, for a locked gate, 78 Unlocking door first (B 70 isObjectMine, `FUN_1405a3c10`, whose last test is the object's faction against the
  character's) (**Observed**, the planner's chain as for 81): a gate the level data leaves closed and locked (29 town gates, e.g. Mud Town's
  `6475-Newwworld-INGAME` Makeshift Gate) stands open once its guard plans. The five `Gate guard` packages give the leader Man the gate 0-24 and
  hold no lock goal (**Verified**, data), and the door's state `+0x380` is set only by the open (`FUN_140297040`), close (`FUN_140298c50`) and
  update functions, a snap shut (`FUN_1402991c0`) and `FUN_140299000`, which the initial door state (`FUN_140553210`) calls (**Observed**, the
  field writers and callers): no relation to the player closes a gate. Meitou: `GateGoals` (goal 180's act-out)
  ([simulation](../simulation.md#arrest-and-jail) "Gates"; #816).
- **Door panel** (player's building, the HUD lines of a selected house: [ui-screens](ui-screens.md#selected-building)): open/close button `FUN_140546fb0`: an open door closes; otherwise an effectively locked
  one is unlocked first, then opened (**Verified**). Meitou: a door still moving counts by where it heads and turns back (an opening one closes, a
  closing one reopens); the original's open/close act only from closed / open, so a slow gate ignores the button for seconds.
- **Player lock toggle** (`FUN_140547060`, **Verified**): flips `wants lock` (sound `Lock_Building` / `Unlock_Building`); locking a
  closed door sets the lock at once, unlocking clears it; an open door locks when it next closes (the update above).
- **Navigation**: the navmesh treats a door as open once `doa >= 0.6` (`FUN_140298d10` -> `FUN_1403a6070`); closed faces are
  blocked for every filter ([pathfinding](pathfinding.md)). A locked lock makes `Task_OpenDoor` fail ("It's locked.") for anyone,
  owner included: the owner must unlock first (**Verified**).
  **Verified** (1.0.68, [task rows](ai-tasks.md) and repertoire selection `FUN_14060e840`): 84/85 and 74/72 register for 0x41, excluding
  the animal repertoire (0x20). Walking through a shut door cannot open it for an animal. Bash rows 81/226/287 include animals (0x21).
  Meitou checks row 72 in `LockSystem.ScanWalker` and `WayThrough`, including at gates and inn doors (#3372).
  Meitou's paths know locked doors only, so an animal's path may lead through a closed unlocked house door: `ScanWalker` stops it there as at a
  locked one, and a closed house counts as shut to it for its fights and orders (`LockSystem.IsShutTo`, #4207). At a gate it is only held by the leaf.
  Meitou's accessibility checks and navmesh share `FixtureRegistry.BlocksPaths`: a locked leaf already open to the threshold permits passage.
  **Observed** (#1512 save, headless): the player shop's door was fully open with its lock still set. Lord Nagata stayed inside before the fix
  and walked out toward his bed with the shared check.
- **Locked doors on the way** (**Verified**, row table `FUN_140319a60` and the evaluators named): every walk row (1, 29, 67) lists 59
  `DESTINATION_IS_ACCESSIBLE` and 60 `LOCATION_IS_ACCESSIBLE`. 60 (`FUN_1405a2710`) holds outdoors (location type 0xb), for a destination in
  the walker's own location (or a prisoner caged in that building), and otherwise only when the building the walker stands in has an open door
  (`FUN_1405499a0`: none, one open or opening, or broken). Its provider 84 Open current door wants 53, given by 74 Opening door here, whose list B
  needs !55 (that door not locked) and 58 (at it, walked to by 83). !55 comes only from 80 Unlocking door here (list B 70 `isObjectMine`, 58) or
  287 Bashing door (list B !70, !128, a weapon, 57; desire `scoreAggressiveAction` `FUN_14079d1a0`, the 81 bash's: 0 for a building of the
  basher's ownership town, [bash door](#cutting-and-breaking-285--185-cut-286--186-break)); lockpicking (76) gives !54, not !55, so it opens
  only the way in. The way in goes through 59, 85, 52 (72 Opening door, which needs !54, or 81 / 287) and !54 (76, 78, 81, 123, 140, 285, 290);
  the planner's best-first order (`takeBestNode` `FUN_140519730`, the highest g + h, ties to the first added, **Verified**) and the desires (78 / 140 1.0, 285
  1.0, 76 0.1, 81 `scoreAggressiveAction`; 81's list B has !70, so it never serves an own door) give: its own door unlocked; else bashed when the
  bash desire is above 0; else, where the restricted rows (76, 140, 185, 285, 202, 122, 270) are offered (every plan of a character not of the
  player's faction, and a player's character's only in an order's search, [planner](ai-tasks.md#planner), **Verified** `FUN_14051bae0`), cut (285: list B 122 `hasTools`, at the door, no weapon drawn) or picked (76: list B 166, the skill condition, at the door, no
  weapon drawn); else the plan fails, and a player's move order (B list !24, !83, 60, 90, 59: the leaving test first) shows 59's text "I can't get
  there." (`FUN_140610250`). 185 Cutting shackles has list A !114 (shackles), so it never serves a door (**Verified**, row table), and the context menu offers it only on locked shackles: a door's, container's or cage's Use Tools is 285 (**Verified**, `FUN_1407a6bc0`: 0xb9 only for a locked armour item and a character wearing one, 0x11d for the door, container and cage locks). `isObjectMine` (`FUN_1405a3c10`): the door's building has the walker's platoon among its
  resident squads, or the walker's faction owns it (faction `+0x80`), or the door's faction is the walker's (a player cage of the walker's own
  faction is excluded); no alliance term. So a walker whose door it is unlocks it (0.3 per second) and opens it, but 80's desire is 0 for the
  player's faction (`FUN_140599100`, **Verified**), so the player's people stay in a house the player has locked until its door is unlocked, by the
  player or by one of them who comes in from outside (78, 1.0). **Observed** (1.0.68, no mods, a base with two of its people in a locked house): both
  stayed there, one "Aimless" with an Engineer job, and its move order gave "I can't get out of here."; a third, ordered in from outside, walked to the door, unlocked
  it and went in, and then the first walked out and took up its job. Anyone else stays in, or out,
  unless the bash desire is above 0 (not in its home town: a bandit, a hostile, or a non-trader, non-civilian faction); a plan with no row of
  desire above 0 fails (**Verified**, [planner](ai-tasks.md#planner)). A player's move order (29) lists 60 too, and an order whose plan fails
  shows the failing state's text ([planner](ai-tasks.md#planner)): 60's is "I can't get out of here." (condition table `FUN_140610250`). Meitou
  (`LockSystem.WayThrough`: `WayOut` / `WayIn`, `CanLeave`, `CanEnter`, `StartDoorWay`): a walk out of a shut building without a way is not
  started (the AI stands; a player's move order waits with that text), nor a player's move into another shut building without a way in ("I can't
  get there."); a walker stopped at a locked door, or standing in a shut building with a walk leading out (`LeaveSweep`), walks to the
  building's door on its side (the paths stop at the shut doors), as does anyone on the way into a shut house of their own, or to a post on
  its roof, from wherever they are (`LockSystem.HouseOnTheWay`: the path ends at the reachable point nearest the goal, for a bed upstairs perhaps on
  the town wall beside the house; a shut gate in between comes first, `LockSystem.GateOnTheWay`; until they are at the lock, others may work it).
  The door comes before the path is searched (`LockSystem.DoorFirst`); the walk keeps its goal, only its path leads to the door first
  (`CharacterCold.DoorSpot`, `MovementSystem.LegGoal`), and a task that asks for its walk again meanwhile, a builder's or a medic's, waits for the
  door (`LockSystem.KeepsWay`). Someone held at a door is still on its way (`MoveFlags.OnItsWay`): the doubled reach of one that has stopped is not
  theirs, which would serve them through the wall. The walker unlocks its own (3.3 s), bashes another's (Burglary booked, the blows of the
  attackers' bash; never a gate, which its own rows bash, [gates](#doors)) or, on its way in where the restricted rows are offered (an NPC, a
  player's character on an order: `LockSystem.Restricted`), cuts (`Lockpicking.CutLock`) or picks it (`Lockpicking.Step`, the pick's clip and
  floaters), and walks on once it is open; anyone else stops at the door ("It's locked." for the player), except a lift's or a talk's own walk
  that no order runs, which fails there as one blocked past the limit does (`MovementSystem.FailOwnWalk`): its goal takes it as a lost walk (the body ignored 20 s,
  `FUN_14050d970` answers any failed mover so, **Verified**), and a fight's chase, whose path fails the same way (`MovementSystem.FailPath`): the
  target is given up for 20 s and the fight picks another. An NPC on 36
  Patrolling town stops at a locked gate, its own faction's too: the patrol's move goes straight to the movement (`FUN_1405c6b30`,
  **Verified**), and row 36's list B has 60 but not 90, whose provider 122 Open gate (after 78) is what opens a gate on the way (**Verified**,
  row table); Meitou `LockSystem.PatrolsPast`. Row 36's list B has no 59 either (**Verified**, row table), so the patroller has no way in
  through a locked door (no unlock, bash, pick or cut) and stops there; 60 still gives it the way out of a building it stands in.
  **Observed** (headless, vanilla Sho-Battai, 30,000 ticks): before, the UC town racists' boss on patrol worked the shut shop 43.11:16's lock
  from outside at night for 1,900 ticks, was booked for Burglary and the garrison fought his squad; after, no such booking or fight. **Observed** (headless, #885 save and a fresh Mourn): before, a Tech Hunter patroller unlocked Mourn's Ancient Lab gate, which then stood open, and the Great White Gorillo fought the guards and left; after, the gate
  stayed locked for 40,000 ticks. A locked door or gate of a player's that is open to the walker's faction (its `AccessTier`,
  [simulation](../simulation.md)) is a way in and out like an own one (engine choice: the original has one player's faction): the walker opens it
  and it locks again behind (`LockSystem.Admits`, `CloseBehindDoors`). Unlike the patroller, 157 Static town guard (and 38 / 268) has a way in: its `31` atNode comes from 31 Staying close, whose list B
  has 59 (**Verified**, row table), so a guard whose drawn post is inside a locked building works its way in like any NPC (#1313). A picker or cutter puts a weapon in
  hand away first ([weapon away](#lockpicking-task_picklock-76-task_picklock_shackles-201)). An NPC's planned goal whose destination is behind
  locked doors does not plan (59 in the main planner, `PlanContext.Accessible`: its own unlock, a bash, a cut or a pick, as `WayIn` gives; an
  animal a building keeps out gets 59's default), so its walk is not started; once under way it takes the same way in at the door. An engine
  walk (an arrest's, an errand's, `TaskStart.Walk`) is refused the same way when its row's plan has a walk (`DestinationAccess.WalkRefused`: list
  B or effect 1 / 46 / 59 / 168, directly or through a provider, the door chains not followed; 195 of the 253 rows): the original runs it as
  that plan's walk step, whose list B 59 fails (**Verified**, row table and `FUN_14051bae0`). A refused walk ends short (`WalkEnd.Failed`). A walk
  out of a shut building is refused the same way (the walk's 60, `LockSystem.CanLeave`, as the AI's own walks test it). The
  way through the door is a step of the NPC's plan (80 / 78 unlock, 287 / 81 bash, 76 pick, 285 cut, the providers of 59 / 60 the planner
  inserts; `AiSystem.TakeDoorStep`): ended by its list A on the door (52 open, 54 locked, 56 broken) or when the lock system's way ends, and
  replaced as any running step, which drops the way (**Verified**, the providers in the row table). Nothing but that plan holds the walker
  (**Verified**): the door rows come only from the planner, the plan step (`FUN_14050d970`) ends a step whose list B fails (no `+0x16`), the
  chooser keeps choosing, and the door opener (`FUN_140297040`) is called only by Task_OpenDoor (`FUN_140337000` / `FUN_1403370f0`), the
  door's break, its panel button (`FUN_140546fb0`), a dialogue action (`FUN_140680560`) and a building's purchase (`FUN_1407ad6c0`), never
  the mover. An order's walk (a player's 29, an NPC's) has the same rows, so the way is the order's step. Meitou (`LockSystem.StartDoorWay`, `DoorWayHolder`): the way is a step of the kept plan, else of the engine
  goal's act-out (`AiMind.Duty`), else of the task running the walk (an order's, a player's source's, an engine system's, a mod's, a held
  platoon's or a squadless character's), and ends with it (another task's start).
  **Observed** (headless, #807 save at 3 h): a Civilian solo UC woken in its locked Storm House and ordered
  out unlocked the door and walked out; with its way forced to the bash, it swung for 3.3 s, broke the door and walked out; with no way forced,
  its move order stayed queued and it did not move. #803's save at 8.00: the UC town racists' boss (United Heroes League, in the United Cities
  family's Longhouse 5565 of his own home town, so a bash desire of 0) stands until the family opens up, then walks out. #807's save, tick
  4017 after the load: a Samurai Gate Guard locked in (46.16:16928) takes 76 as the step of his guard-post goal, fails the level-38 lock (skill 0.6) and picks
  on until his hours give him the next goal, which drops the way. #803's save: an engine walk (203) of a player character into another's
  locked building is refused (`Inaccessible`), one into a closed unlocked building or by an untested row (35) is not; NPC walkers there
  always had a way in (pick, or an animal's bash).
- **Owner lock/unlock** (77/79/162/198, 78/80/140; B list `isObjectMine`): progress 0.3 per game second, so 3.3 s; ends with
  `Character_Lock` / `Character_Unlock_Success`. Locking closes the door first. No skill or level involved (**Verified**). Both are
  `ProgressBarTask`s: a player-faction worker gets the floating bar ([Bar](#lockpicking-task_picklock-76-task_picklock_shackles-201)), "Locking" filling from 0 (`FUN_140351fd0`) and
  "Unlocking" emptying from 1 (`FUN_140352140`; Task_UnlockDoor update `FUN_14033d420` takes 0.3 x dt off and hands the rest to the bar), also on
  the way through its own door and in a pursuit (Meitou: `CharacterCold.LockWork`, `WorldPublish.LockBar`). Task_LockDoor update `FUN_140337670` (**Verified**): work += dt x 0.3; on reaching 1 it starts the door closing (`FUN_140298c50`,
  only from open), sets the lock's locked byte at once (`wants lock` is not touched), plays `Character_Lock` and sets the squad's house flag. The context menu's own-door verbs are these two orders: Lock 77 on an unlocked own door, Unlock 140 (0x8c) on a locked own door (`FUN_1407a6bc0` door branch, **Verified**); an own cage gets Lock 77 / Unlock 78 (cage branch, **Verified**; the update has no door to close there; 78, unlike 140, is also in the imprisoned and crippled repertoires); the panel's buttons are the instant toggle below.
  Either given to a character carrying someone, on an own empty cage, puts the carried one in as Put in 108 does, and the cage ends locked after Unlock too
  (**Observed**, 1.0.68, a Prisoner Cage: a carried goat and a carried person; Task_PutInSomething `FUN_140358670` sets the lock byte after the entry,
  **Verified**), so a carried animal, which gets no Put in row, is caged this way. Meitou: `LockSystem.CagesCarried` gives the carrier the put-in order
  (`ArrestSystem.GiveCaging`) instead of the lock work.
  Row 77 (lock) lists `!DOOR_IS_BROKEN` in list B, so it is never planned on a smashed door (rows 79/162/198 have none; a lock on a broken door is not shown). The close acts only on an open, whole door (a closing, opening or smashed door is left as it is).
  Meitou: `DoorLockOrder` (nearest selected character walks to the door's work spot, `LockSystem.DoorLockJobs`); the job (`CharacterCold.DoorJob`) is hashed while set and not saved. The lock-up act-out ([wardens' goals](#wardens-goals)) does the same: `FixtureRegistry.CloseDoor` then the lock at once; rows 162 / 198 have no `!DOOR_IS_BROKEN`, so a smashed door is worked too: Meitou leaves it open and unlocked (engine choice) and still runs the house-flag test.
- **Residents** (`allDoorsLocked` 87, **Verified**, `FUN_140596bd0`): true in bed. A character inside its own home reads its squad's
  "house locked" flag (+0xe8, saved `homelok`). Everywhere else it checks whether the lock-up finder `FUN_1408cb1c0` finds no door.
  Meitou applies the same state to lock-up, opening up and secure bedtime (239).
  **Secure bedtime** (239, list B `!strangers in house, 87`): 87's only provider is 155 Locking up, whose finder (`FUN_1408cb1c0`, **Verified**) ignores
  the hand it is given and takes the first door of the building the character stands in (its faction's), else of its home, that needs locking; so a
  sleeper whose home is not locked plans `[163, 162, 155, 239]` and locks the door itself before it goes to bed, whatever its package lists
  (**Observed**: read from the row table and the planner's rules, not run in the original). Meitou
  (`PlanContext.LockUpBeforeBed`): such a 239 wins as the lock-up goal (`WardenGoals`' act-out) under 239's hours, tier and weight; once the house
  flag is set, 239 plans to the bed. **Observed** (#1992's save, Slave Mistress Grace's noble house, `noble house` package: 239 23-8 for Leader
  and Squad, no 155): before, nobody planned 239 and the house stood open all night; after, a member locked the door and Grace and her four
  bodyguards went to bed, the Squad2 guards stayed on `Static guard- building`.
  Dialogue condition 11 `BUILDING_IS_CLOSED_AND_SECURED` reads the flag directly (**Verified**, `FUN_140676950` case 0xb).
  Task_LockDoor sets the worker's own squad's flag after locking a door, and Task_CloseDoor after closing a door with a working lock, only when
  the door's building is the worker's home (its building hand against the ownerships' home `+0x38`, `hand::operator==`) and no door of the home is
  open or opening (**Verified**, `FUN_140337670`, `FUN_1403373d0`, `FUN_1407933a0`; one locked door is enough). A character locking up another
  squad's building of its faction that it stands in (the 155 finder) leaves those residents' flag alone (#2932; Meitou `LockSystem.LockDoor`).
  Unlocking or picking a door of the worker's own home clears the worker's squad's flag (**Verified**, `FUN_14033d420` and `FUN_140359160`; Meitou `LockSystem.UnlockAndOpen`). A non-player's
  Task_OpenDoor clears the door's home's flag when it starts, whatever the door's state, and on each update at an unlocked door (**Verified**,
  `FUN_140337000` / `FUN_1403370f0`, the opener's faction tested before `FUN_1407933a0(home, 0)`), so a non-player stranger's pick or cut on its way
  in, which 72 Opening door follows, ends with the flag cleared. Meitou `LockSystem.OpenBy` (the door way, the rounds) and the door walk (`DoorWalkStep`).
  Base AI_PACKAGE hours (**Verified** data):

| Package | Task | Hours |
| --- | --- | --- |
| Shop (leader and squad) | 155 Shop Lock all the doors | 0-6 |
| Civilian (leader) | 155 | 20-8 |
| addon- lockup and sleep at night | 155 | 22-6 |
| Shop catun | 155 | 23-7 (leader), 23-6 (squad) |
| Storage Guard, Slaver Storage Guard | 197 Lock all the doors - stay outside | 23-7 |
| Cage Warden (and copy) | 195 Lock all my cages | 22-24 (leader), 19-21 (squad) |

- **Lock all my cages** (195, **Verified**, finder `FUN_1408cc2a0`, desire slot 19 = 1): only with an empty target, the finder walks the cages (function 8 list
  `+0x1f0`) of the building the warden stands in, not its town's, and takes the first with an occupant whose lock is not effectively locked (factor 1, none 0); the
  effect 54 is planned through 77 Locking door. 155 and 197's desire is [slot 31](ai-tasks.md#desire-and-commitment).

- **Lock up from outside** (197; **Verified** rows, `FUN_140596e90`): list B is `!strangers in house` and `!107` (107 I_AM_INSIDE_TARGET_BUILDING), and the lock row 198 needs state 126 AT_LOCATION_BUILDING_DOOR_OUTSIDE
  (**Verified**, `FUN_140596e90`: true when the character's X/Z distance to the door's outer point is below its reach range, 45 for a door; the outer point is the door record's point `+0x3bc` pushed out
  by 1.1 times (`DAT_14169bb44`) its distance to the other point `+0x3c8`; the two points lie 15 either side of the leaf, so about 48 from the leaf).
  107 without a target is "inside the squad's home" (`FUN_14059a4b0`, **Verified**: the current building against the target's building, else against the
  home `FUN_1407956a0` `+0x38`). A member inside the home has no plan for 197 (**Verified**, `FUN_14051bae0`, `FUN_14050f800`, `FUN_14060fd80`): the
  node expansion gives a list-B entry's providers the node's own target, for the root the goal's hand, empty for 197 (`targeting` 0, SPECIFIC; the
  finder's door goes only to the effect's child), and skips a provider that needs a target (row 200) on an empty hand, so `!107` has no provider.
  Meitou plans the same ([wardens' goals](#wardens-goals)).
- **Opening up** (86 `OPEN_UP_SHOP_DOORS`, Task_Blank, finder `FUN_1408cb360`, **Verified** decompile): the building the character stands in when
  its owner matches the AI's (an owner test, **Observed**), else its home; the target is the first door that is closed and not opening (the plan unlocks, then opens it). With none left
  the finder clears the squad's "house locked" flag. A = !87, so it scores only while the home counts as locked. Only squads whose packages list
  86 open up (base data: Civilian, Shop, Shop-24hr, Slaver and Storage Guard leaders, among others); the rest stay locked.
  Meitou: [wardens' goals](#wardens-goals); the opener approaches the door from its nearer side, unlocks it and starts the opening motion. **Observed** (headless, #293): the three `stolen slave clothing shop` Swamp Shacks of Slave Markets (Newwworld level data) start `locked0` true with `initial door state` 0 (CLOSED) on the template; the level state wins, so with only round-locked homes opened the shopkeeper outside could not get in, its path ended 29 units from its node behind the back wall (within the goal snap 30) and it stood there all day.
- **Initial door state** (`FUN_140553210`, when the home building is assigned to a squad; **Verified**): CLOSED -> unlocked, not
  broken, closed; OPEN -> unlocked, open; LOCKED -> locked, closed; BROKEN -> unlocked, lock broken, door broken, pose 0 (closed). Saved buildings keep
  their saved values.
- **Level-data door state**: the level data's GAMESTATE_BUILDING of a placed building carries the [save keys](#save-keys), so a
  building no save has starts from them (**Verified** data, census of the merged `newland/leveldata` zones: 996 doored building
  states have `state0`: 547 closed, 442 open, 7 opening, `doa0` matching, `lock lvl0` 20..49; 265 have no door keys). Town gates
  (`Defensive Gate II-IV`, `Defensive Gate level 2`, `Makeshift Gate`) are mostly open (51 open, 22 closed, 29 closed and locked,
  2 opening; all `wants lock`). Rebirth's Prisoner Poles carry `lock lvl` 16..35 (five) and 75 (four, `9034`..`9040-rebirth-INGAME`).
  That the original applies them on a new game is **Observed** (the save format: base buildings keep their level state's handle,
  [save](../formats/save.md#object-handles-and-slot-lists)). The squad's `initial door state` is applied after them (**Verified**: `FUN_140583a10` calls
  `FUN_140553210` right after it makes the home building, a new game's platoon creation; a loaded save's platoons are not made again).
  **Observed** (saves the original wrote, with no "meitou" key: the clean `METARU` and its autosaves, hour 5): the five Settled Nomads
  huts (zone 28.36, level `10`, `12`, `16` closed and locked, `8`, `14` open; template `Nomad town resident`, initial state CLOSED, package
  with no lock goals) are all saved unlocked, `10` and `12` closed and `16` open, so the template's state replaced the level's. Meitou: lock and door
  state from the level state, the save's on top, then the squad's `initial door state` on every house door; a gate door with a `state`
  key keeps its level state (`FixtureRegistry.KeepsLevelDoorState`, **engine choice**: the same saves cannot tell, the gate guards open
  a gate either way).

### Wardens' goals

Goals 211, 155, 197, 86 and 195 (**Verified**, registration `FUN_140319a60`, its stubs read in the exe, and the state evaluators `FUN_140610250`):
- **Desires**: 1.0 for 211 and the rows 110, 162, 198, 72, 73, 77, 78 (AI slot 19 `FUN_140641550`), 1.0 for 82, 163, 199 (slot 57 `FUN_1405983f0`),
  1.0 for 86 and 195 (slot 19); 155 and 197 slot 31 `FUN_140795f80`: 1.0 while the squad's house flag is clear, else 1.0 only for a member standing outdoors
  whose home's first door is open or broken (`FUN_1402ea2f0`), else 0.
- **Finders** (each gives one target; factor 1.0, none 0): 211 the prisoner ([economy 11.5](economy.md#115-bail-and-sentence)). 155 and 197 share
  `FUN_1408cb1c0`: the building the character stands in when its owner is the character's faction (building vfunc `0x58` against the character's), else the
  platoon's home (`FUN_1407956a0` `+0x38`); its first door whose lock is not effectively locked (locked byte clear, broken `FUN_140297d60`, or level below 1), or
  that is open or broken. 86 `FUN_1408cb360`: the same building, its first door neither broken nor open (state not 1); with none in the home, clears the
  house flag. 195 `FUN_1408cc2a0` above.
- **States**: 73 machineHasFreeOperatorSlot is false for a target that is no building, so 110's list B `!73` holds on a prisoner (`FUN_140598de0`); 54 of a
  character is the lock of the cage it is held in (`FUN_1405a00c0`); 52 is false for a building without a door, a cage (`FUN_1405a3ad0`); 112 is the door
  locked with the character inside a building, false outdoors (`FUN_1405a02d0`); 127 the same outdoors (`FUN_1405a0470`); 111 the inner point's mirror of 126
  (`FUN_140596cf0`); 57 the chopping range of the door or the cage (`FUN_1405a25b0`).
- **Plans**: 211 `[1, 110, 211]`; 155 `[163, 162, 155]` with 82 and 73 first while the door stands open; 197 `[199, 198, 197]`; 86 `[82, 78, 72, 86]` (78 only
  while locked); 195 `[82, 77, 195]`.

Meitou (`WardenGoals`, [simulation](../simulation.md#arrest-and-jail)): the finders run in a serial look every 15 ticks for each member weighing the goal,
the act-out is a round on the one target, done once worked; a cage is reached and worked on its floor (states 1 and 57 too); 111's inner point
is `DoorPoints.Inner`, the outer point mirrored through the leaf (**Observed**).

## Cages and beds

- **Entering** (`FUN_140330600` with a building, from Task_UseCage / Task_PutInSomething; **Verified**): `Character+0x2f8 = 2`,
  the prison handle at +0x300 (handle type +0x308 = 0 for a building), the character is moved to the cage position and placed
  at its node; AI movement flags 0x10 when `restrains movement` (pole), else 4. The two tasks set the cage's lock **locked** when the
  cage has one (all cages do; `FUN_140358040`, `FUN_140358670`), so a prisoner put back by a load finds the lock as it was saved. A prisoner with an owner handle (`+0x330` not 11: a slave, escaped slave or ex-slave) becomes the cage owner's slave (owner
  `FUN_14032e430`, state 1) when the `residents` hand (`+0xd0`, the hand the building state saves under `residents`, `FUN_140552320`) of the cage's building (its parent's,
  `FUN_1400d5fa0`) names a character or squad (type 1 or 0x22) that resolves (`FUN_140792890`) and that building's designation `+0xc4` is not 7, the police
  station (**Verified** by decompile; Meitou `FixtureRegistry.TakesSlave`, the resident squad of the cage's building, `CageMaster`). A cage nobody lives at changes
  nothing: a nest's pieces get the nest's town from their factory, not a resident (`FUN_140930120` -> `FUN_14057cc70`). **Verified** (Kenshi harness, original 1.0.65, #2097): a
  player character, an obedient slave of The Holy Nation whose owner is not in the world, knocked out by Fogmen at a Fog Islands nest and locked on its Prisoner Pole,
  reads "Slave of: The Holy Nation" before and on the pole (its tag "[ESCAPED SLAVE]"). **Observed**: prisoners with a bounty for the cage owner get a sentence ([economy](economy.md#115-bail-and-sentence)).
  Unique characters are recorded separately. On the transition to state 2, `FUN_140330600` runs the [captive squad split](factions-squads-towns.md#captive-squad-split)
  before assigning the cage's owner (**Verified**, decompile). Meitou runs it from `FixtureRegistry.Imprison`.
- **Facing in a cage** (**Verified** by decompile, `kenshi_x64.exe` 1.0.68): entering sets no orientation. The character update (`FUN_1405cf130`, every frame while
  `Character+0x2f8 != 0`) resolves the prison handle (`FUN_1402676e0`) and, for state 2 (cage, pole, peeler: one path), places the character at the building's position
  (vfunc 0x40, `FUN_1400d1e00`: Building+0x48) with the building's own orientation quaternion (vfunc 0xc0, `FUN_1400d1f00`: Building+0xb0) through `FUN_1405b1a30`, which
  writes the animation object's position and orientation directly (no turn rate). So a prisoner faces the cage building's local +Z (Meitou: `Fixture.Yaw`, 0 along +Z), whatever
  it faced before, also after a load; there is no door, node or direction-marker lookup (state 1, a bed, takes the `getPositionMarker` / `getDirectionMarkerQuat` path of "Lie spot"
  below; no Building subclass overrides vfuncs 0x40 / 0xc0). The six `Node Use` nodes of the cage records play no part here. The same rule serves the pole and the Peeler Machine.
  Nothing else is written in that branch: no path or order queue (one virtual on the object at Character+0x648, vfunc 0x98, is not decoded; the movement physics body is synced after, `FUN_14065dc60`).
  A sleeper (state 1 with a resolvable bed) is re-placed every update at the use node nearest where it currently is (the markers are asked with the character's own position, `FUN_1405c8540` writes it).
  Meitou: `FixtureRegistry.HoldCaged` (from `LockSystem.SlowWorld`) places every caged character back at the cage's position and yaw (place only) and `HoldSleepers` every sleeper at its nearest lie spot, so a prisoner that came from a save or was turned stands as the original does.
  Axis chain (**Verified**): the character update stores the building's quaternion (Building+0xb0, plain orientation, no marker/-90 turn as for beds) into the animation object and its node; a character at the identity
  orientation faces +Z (the portrait stage, `FUN_14084b890`; `human_male.mesh` head and toes extend to +Z, measured), so a prisoner faces the cage's local +Z, as `TownBuildings.YawOf` (yaw of Q applied to +Z) and
  `CharacterRenderer` (`CreateRotationY(yaw)`) have it. The `cage1.mesh` (Prisoner Cage part `Cannibal Camp Cage`) lock box is a vertex cluster on its +Z wall (x ~ +4, z ~ +7, mid height; **Observed** from vertex positions),
  and the Spiked Cage's `Cage_LOCK-ext-Node001` (5.6, 0, 13) looks along -Z (node yaw -85 deg, minus 90) at it: the door is on local +Z, so a prisoner faces the door. The part's `offset Z` (12) belongs to a
  `is for position marker` part: it places the building's position marker (where characters use the cage), not the mesh. The mesh and the occupant both sit at the origin.
- **Own locked cage** (**Verified**, decompile and the row table; #3477): a selected prisoner in a cage of the player's gets Escape (207) whatever the lock (`FUN_1407a6bc0`), and 78 Unlocking door
  gives its `!isDoorLocked`: 78 is in the imprisoned repertoire (class 0x45), its update `FUN_14033d420` takes a character target for the cage that holds it (`+0x300`), and its `isObjectMine`
  (`FUN_1405a3c10`) holds for a cage of the prisoner's faction, but for the player's own not while the town has occupiers (Town `+0x118`). So the prisoner unlocks its own cage from inside and leaves; a pole's
  (chained, 0x10) does not. Its Escape still has 285 Cutting lock (desire 1.0, a tool) and 76 Lockpicking (0.1, the skill) for its `!isDoorLocked`: both are in every repertoire (0x55), and as restricted rows
  they are open to a player's character in an order's plan (`FUN_140510920` plans the order queue's front with the search flag). So it works the lock where it stands and then leaves; with neither it stays and says "It's locked."
  (#3631). The menu of the player's own locked cage has no Pick Lock, Use Tools or Use Strength (`FUN_1407a6bc0`). Meitou: `CageEscape` (`LockStep`), `LockSystem.UnlocksOwnCage`; the cage's Unlock given to its prisoner alike.
- **Locked cage**: the occupant cannot leave; `Get out of cage` (133, 207) needs `!isDoorLocked`; tooltip shows the lock level
  or "The cage you are in is UNLOCKED. Nobody knows this but you" (`FUN_1405d4260`).
- **Pose while held** (**Observed**, the original against Meitou): the fixture's own clips play, nothing else. A caged prisoner out cold or dead lies on its side in
  the cage's `animation KO` (the Prisoner Cage's `foetal`), an awake one stands in its `animation` (the Cage's stand) at once, and the Prisoner Pole keeps its stand
  pose whatever its occupant's state. No fall is played into the cage and no get-up out of it. An animal, which has no such clips, is left as a still frame: its
  animation does not advance. Meitou: `AnimationSystem` skips the ragdoll hold for a held character (the furniture refuses the ragdoll, so nobody posed it and it
  stayed flat in the knockout's pose) and leaves a held animal's layers alone, unless Fixes option **Caged animals idle** (`World.CagedAnimalFix`, on by
  default; #1008): then the animal plays its standing idles, or its lying clip at once while down, with no fall, move or technique. A prisoner loaded from a save takes its cage's clips when `FixtureRegistry.Bind` binds it,
  as one put in by `Imprison` does; before, it played the plain idle or lying clip.
- **The cage goes** (`FUN_1402a2860`, **Verified**): the end of a dismantle clears the hold of the character in the building (`FUN_140330600` for a cage, `FUN_14032e2f0` for a bed),
  so it stands free. Meitou: `FixtureRegistry.LetAllOut`, for any player's building that goes (#3631); a prisoner suspended with its offline player is let go too (#3645).
- **Leaving** (`Task_GetOutOfCage`, `FUN_1403554b0`, **Verified**): restores AI flags and pose. The task's constructor flag (`+0x80`; 1 for 207 and 256, 0 for 133, the task factory `FUN_14032ebd0` and `FUN_140335200`) is copied to the prisoner's
  `+0x1a0 -> +0xe8` (Meitou `Escaped`) only when the cage owner faction is real (`+0x1d0` clear); for a `not real` owner nothing is written. A nonzero flag also turns a slave in
  state 1 into state 2 and sets crime 0xc Escaping Prison against the cage owner (the setter refuses a `not real` or `fundamental type` 8 victim), after the hold is cleared (`FUN_140330600`), since the setter
  refuses an imprisoned culprit. The flag is set again when the task is given (slot 1 `FUN_140335250`, which `CharBody`'s set-task `FUN_1405c6ec0` calls; **Verified**): 0
  when the sentence is served (`FUN_1405c9f00`), then 1 when the cage owner's faction is `not real` or of `fundamental type` 8. So a prisoner whose sentence has run out
  leaves through 207 or 256 without escaping, and one leaving a bandit's or not-real faction's cage through 133 escapes. The leave (slots 2 and 3) acts only while the
  held building's handle `+0x300` is a building (`+0x308` = 0): the hold clear `FUN_140330600` sets it to none. 133 is given, with the order queue cleared
  (`FUN_1405d20d0` with its clear argument 1, **Verified** by disassembly), by `Task_ReleasePrisoner` (to a releaser that books bounties or is the player's), by the bail
  and by buying a slave free ([economy 11.5](economy.md#115-bail-and-sentence), [12](economy.md#12-slaves-prisoners-animals)); the release and the buy clear the hold
  themselves right after the give, so only a bailed prisoner leaves through it. Meitou: `FixtureRegistry.GetOut` (207, 256) and `GetOutLegit` (133, the act-out of
  the order `Locks.FreedPrisoner` owns, given by the bail, the release and the buy), both through `LeaveCage`; the AI's are the escape goals' act-outs ([simulation](../simulation.md#engine-goals)). Lifting a prisoner out of another faction's cage (`FUN_14034fbe0`; **Observed**, Kenshi harness, 1.0.65, a Slave Traders cage at Sho-Battai holding an awake chained Outlaw slave: the cage's menu offers Pick Up on the occupant while the cage is unlocked and the player's character lifts it out and carries it; with the cage locked the menu has Pick Lock / Use Tools / Use Strength and no Pick Up): the lifter gets code 7; the prisoner gets the escaped flag and a code 0xc call made while it is still
  held (`+0x2f8` = 2), which the setter refuses ([carry-loot](carry-loot.md)), so no pending crime (**Verified**). All three only when the lifter's
  faction is the player's (`+0x250`) and the cage's owner is a real faction (`+0x1d0` = 0): a fogman's pole leaves no escaped flag (**Verified**).
  **Observed** (player report #2670, the same save loaded in the original): that save's prisoners in cages and on prisoner poles, which
  Meitou 0.32.0 offered no Pick Up on, are offered it and lifted out there. Meitou: Pick Up out of an unlocked cage or the player's own cage,
  locked too, and lifting out of the lifter's own locked cage unlocks it (`FixtureRegistry.LiftOut`), as Set Free does.
- **Escaped flag** (`StateBroadcastData::isEscapedPrisoner` `+0xe8`, KenshiLib 1ce4a16; **Verified** by decompile: every write through `+0x1a0`). Set only by `FUN_14034fbe0`
  (lifted out) and `Task_GetOutOfCage` flag 1 (above). Cleared only by: being caged again (`FUN_140330600`'s put-in branch); `Task_GetOutOfCage`
  flag 0 (133, a release); `ActivePlatoon::periodicUpdate` (`FUN_1404ff060`, vtable slot +0x40): a squad split from another (`Platoon::isSeparatedSquad` `+0xb8`) whose parent
  has an active platoon within squared distance 1.0404e7 (~3226 units) moves each member that is in nothing (`+0x2f8` = 0), not slave state 1, not carried (`+0x3d4`) and not down (vfunc +0x30) into the parent, and
  clears its escaped and kidnapped (`+0xe9`) flags ([the merge](factions-squads-towns.md), Meitou `PopulationSystem.RejoinSeparated`); the status update `FUN_1405a4f50` (**Verified**; an array-form write, `param_1[0x3a]`, which `field_writes.txt` does not index):
  cleared on each update while the status town (`+0x88`, [rule](carry-loot.md#the-status-town)) is null, as the freed flag `+0xea` is. So "Leave town to clear this status"
  ([ui-screens](ui-screens.md)) is true; no timer clears it, the 99999 hrs is text only. Meitou: `ArrestSystem.DropTownStatusOutsideTowns`. (The other `+0xe8` writes in `FUN_1408cb360` / `FUN_1407933a0` are the Blackboard's `homeIsLockedUp`.)
- **Exit spot** (**Verified** by decompile and disassembly, `FUN_140330600` → `FUN_140661f90`): clearing the hold resets the character's movement body while `+0x2f8` and the
  handle are still set, so it looks up the held building's `Node Use` (type 4) node nearest the character's position (`FUN_14038ab50`, no test of the node's
  `usagenode_<k>` validity; the character stands at the cage origin), snaps that node onto the navmesh ([refit snap](pathfinding.md#refit-snap) `FUN_1403a2fa0`: cube
  30, extent the character's nav agent radius, door hit filter) and moves the body to the snapped point; no face within the cube leaves it at the cage. No node (Prisoner Pole): it stays.
  Data (base game probe): Prisoner Cage's nearest is `usenode008` at local (0.2, 9.4), the door side; Spiked Cage's `Cage_GuardNode003` at (-1.6, -13.4), behind it
  (its lock node is 14.1 away); Peeler Machine's one node at (0.1, 11.3). A cage turned to a wall has that node outside the building: the Squin jail (Watchtower
  `4104-D-TwoStorey.mod`, interior layout `Police` in the root `leveldata/interiors.level`) has its fourth Prisoner Cage (instance `67384-rebirth-INGAME`) turned 180 degrees
  against the other eight, and the original's own save writes it so (yaw 71.4 at -61477, 16359). **Verified** (Kenshi harness, original 1.0.65, #2935): that cage shows its back
  to the room, and a squad member who got in, picked its lock and escaped stood twice at the same point (-61487.0, 574.3, 16349.7) on the cage's floor inside, not at
  `usenode008` (-61467.9, 16361.9) behind the wall. Meitou: `FixtureRegistry.ExitSpot` (the node) and `StepOut` (the snap, `RefitSnap.TrySnap` over Meitou's navmesh, which
  also leaves out water faces; the node itself where the walkability knows no faces) for Get out, Release and the medic's release; lifting out leaves the body to the carrier, but a gatherer's take-out
  (173, 217, 245), which no one carries, puts it at the exit spot too (`LiftOut` with `stepOut`). **Observed** (Rebirth, 2026-11-09): the middle of an
  emptied Prisoner Cage is a pocket of the navmesh no path leaves, so a slave left there stood still all hour while the original's walked to the mines.
- **Medic's release**: an NPC medic finishing a friendly prisoner's first aid clears the hold, cage left locked ([first aid](character-stats.md#first-aid-update); `FixtureRegistry.LetOut`).
- **Release** (`Task_ReleasePrisoner` 110): clears the occupancy, "{1} has been released from prison." (**Observed**).
- **Beds**: `+0x2f8 = 1`, bed handle +0x300 ([carry-loot](carry-loot.md)); beds have no lock. Details below.
- Character save keys: `in something` (= +0x2f8) and `in what` (handle +0x300) (**Verified**, `FUN_1406280a0`); platoons
  save `imprisoned` (`FUN_140372ef0`).

### Beds

**Verified** (Stoat placements, zone 39.16): the outdoor Camp Beds are standalone buildings with BF_BED and `sleeponfloor`.
Meitou registers them as outdoor fixtures using their level placement and bed marker, alongside beds from interior layouts.

**Observed** (decompiled, kenshi_x64.exe 1.0.68) unless marked. Data: every bed has `max operators` 1 and `use range` 15; the clip is the functionality's
`animation` (`sleepinbed` for Bed, Old Bed and the Skeleton Repair Bed, `sleeponfloor` for Camp and Fish Bed) (**Verified**, data probe).
- **Enter / leave** (`FUN_14032e2f0(character, enter, bed)`): entering sets `+0x2f8 = 1` and the handle, and adds the character to the bed's occupant
  set (UseableStuff slot 159 `FUN_1400f8030`, refused once the set holds `max operators`); leaving (`FUN_140345620`) removes it and clears both.
  "Free for X" (slot 158 `FUN_1400f7bf0`): X is in the set or the set is below `max operators`.
  Meitou (shared beds): `Fixture.Occupants` is the set in entry order (`Occupant` its first; hashed; not saved: `Bind` rebuilds it from each
  sleeper's `in what`, in slot order), `Fixture.Capacity` the bed's `BedData.Operators`: the BUILDING's `max operators` unless below 0, else the bed
  functionality's (the machines' `+0x3ac` rule, `FUN_1402a3750`; every base bed has 1), below 1 read as 1 (engine choice).
  `FixtureRegistry.IsFree` is room for a newcomer, `IsFreeFor` slot 158 with X; every bed path (orders, put-in, the bed searches, the trips'
  reservations `BedSystem.Reserved`) tests them. For an unregistered bed each sleeper lies at the node nearest to itself ("Lie spot"), with no test
  of the other's node, so two may share one; when a code mod registers the bed record via `ModContext.SetFurnitureUse`
  ([modding](../modding.md#furniture-use)), `World.Furniture` reserves distinct allowed nodes per sleeper (enforcing priority, `Private`, per-node
  clips, `IFurniturePolicy`, and a shared clip clock) across `FindBed`, `BedSystem`, `EnterBed`, `Bind`, and `HoldSleepers`.
- **Task_UseBed** (98 USE_BED, 100 GET_PUT_IN_BED, 258 USE_BED_ORDER; slots 1 `FUN_140357d00`, 2 `FUN_140351770`, 5 `FUN_140347950`, 6 `FUN_140347ba0`):
  the character is put at the bed's position marker and plays its clip (below, "Lie spot"); with the task's flag +0xa0 the start first
  checks rent (`FUN_140357ad0`: a negative cost is passed on to the payment only when the bed has a parent building, slot 59) and power; with the flag clear
  the update (slot 2 `FUN_140351770`, gated by +0xa1 == 0) tests power once instead, so power is always tested (**Verified**). Power (`FUN_140299370`, the sound emitter's powered test, buildings-production.md):
  true for a building with no power figure (`power output` + research bonus 0) or without a grid, else the grid must supply it. Refused: the task ends and the character is told "This bed needs power to operate."
  The base Skeleton Repair Bed has `power output` -10, the other base beds 0 (**Verified**, probe of every BUILDING with a bed functionality). A town's placed
  ones (**Observed**, original game, a skeleton put in one): Black Desert City (Small Generators in its interiors), Burn's Tower (a Small Wind Generator) and Skinhouse HQ
  (Small Generators, Generator II) let it in; the Island Lab (two Battery Banks, no generator) and the Reprogramming Workshop (none) refuse; with every generator's
  `power output` set to 0 by a mod, Black Desert City's refuses too. Making the owner faction `not real` or not, or its `default relation` 0, changed none of
  these. Meitou: `BedSystem.HasPower`, shared by `LieIn` and `LayIn`, checks player-built machines and placed beds against the town's generators
  (`Unpowered`, `TownBuilding.Generators`). Refusal happens before payment or dropping a carried patient, so the carrier keeps it.
  Sound `Character_Bed` / `Get_In`; then enters. Row 258 has no done-list (it runs until replaced), row 98's is
  `isFullyRested`, `isInBed` ([ai-tasks](ai-tasks.md)).
- **Task_GetOutOfBed** (116, 208, 257; `FUN_140345760`, `FUN_140348480`): `Get_Out` sound; when the bed's clip is `gotobed` it is played backwards and
  the character leaves at 10 %, else at once.
- **Task_PutInSomething** for a bed (99; the body's task type 100; `FUN_140358170`, `FUN_140358670`): a player-faction carrier pays the rent first: its own
  cost, or the body's when that is non-negative and lower (a refusal fails the task). Once the put-down clip is below 0.2 and the bed is free for the
  body, both are unlinked and the body enters the bed, then is placed at the bed's nearest type-4 node (`FUN_14038ab50`). A bed that is not free for the body at that moment ends the task
  (**Verified**, `FUN_140358670`: no new bed search, the carrier keeps the body; nothing is tested while walking); Meitou: `BedSystem.Step` tests only on arrival (`LayIn`), put-in job 106 picks again. A relation event follows
  (faction vfunc 5 with the task's +0x7c).
- **Lie spot** (**Verified** by decompile: `FUN_140357d00` calls vfuncs 0x470 / 0x480, `Building::getPositionMarker` `FUN_14054b850` and
  `getDirectionMarkerQuat` `FUN_140549720`, names from KenshiLib 1ce4a16): with fewer than 2 usage nodes (Building+0x2f0) the position is the marker
  +0x26c and the orientation the building's; else the usage node nearest the
  character (squared 3D distance; nodes in the bad-node map +0x300 skipped), turned by Quaternion(w -0.707107, y 0.707107): the node's yaw - 90°, as for
  town nodes ([ai-tasks](ai-tasks.md#town-goals)). Data (**Verified**, base game probe): `Bed` and `Skeleton Repair Bed` hold two `Node Use` (node type 4)
  instances at local Z +11.18 / -11.05 (+12.18 / -12.05), the second turned 180°; Old, Camp and Fish Bed have none. A bed with exactly one node (Forgotten Buildings' `Bed with Pillow`, its node at Z -11.05 turned 180°; the mod also gives `Old Bed` one) faces that node's yaw - 90° (`FUN_140549720` reads any node; #718: Meitou faced the bed's own yaw, 90° off, and the sleeper lay across). A `Bed` copy in a mod with no `Node Use` instance at all gets the zero-node rule, so its sleeper lies across the mattress's foot (#2129, **Observed** by probe: Town Furniture Variety's 102 `Bed (lived-in, ...)` copies (workshop 3847396949) list `bed1_part` first like `Bed` but hold no instance, and `sleepinbed` offsets the pelvis 11.8 to the side as below; the original's rule is the decompile reading above, no harness run). Meitou's Fixes setting "Sleepers lie along mod beds" lends such a bed the nodes of the bed that lists the same first part and plays the same clip ([optional fixes](../optional-fixes.md#beds-without-use-nodes-2129)).
  **Marker +0x26c** (**Verified** by decompile): the constructor `FUN_14055ca90` and the setup `FUN_1405609e0` set it to the construction position, the part setup
  `FUN_14055f6e0` (called from the setup) to a flagged part's offset (below), and every change of the usage node list then sets it to node 0's position: the node add
  `FUN_14054fdd0`, the revalidation `FUN_14054f7c0` (after a navmesh change, logged "Updated interior usage nodes") and `FUN_14054fad0`, the removal `FUN_14054d9d0`, and the
  setup's own node pass. So a building with one node lies its sleeper on that node, as a two-node bed does (a body at the construction position lay beside the mattress,
  **Observed** in Meitou: `Bed with Pillow` mesh `old_bed2.mesh` spans Z -7.9..7.9). **Observed** in the original (KenshiHarness memory read, an awake sleeper in a `Bed with Pillow`,
  `scale` 1.1): `Character+0x48` and the animation's position (`AnimationClass+0x258`) are 12.15 from the bed's origin toward its node (11.05 x 1.1) at the bed's height + 0.47
  (0.43 x 1.1): a node is placed by the building's scale, and the sleeper is drawn at it with no lift; the body lies on the mattress. (The harness's `state` position, `getPosition`,
  reads the bed's origin. Sleepers out cold in a save the original loads lie as ragdolls, scattered: no reference.) `sleepinbed` holds `Bip01` at about
  (-11.8, 6.7, -1.5) in model space (`gotobed` moves it there from the origin), so from a node the pelvis lands on the mattress centre; Cuddling.mod's `newsleep`
  (which replaces the `sleeping` functionality's clip) holds it at the same side offset (-11.7 from the bind pose, **Verified**, `Male_Sleep_Anim.skeleton`). Meitou:
  `FixtureRegistry.LieSpot` and `PositionMarker` take the nearest node whenever there is one (`UseNodes` scales the instances), also applied to a sleeper bound on load (engine choice), which also takes the bed's clip again, at full weight (it is not saved; without it a loaded sleeper lay on the floor at the node, and a fade from the lying clip it showed until its bed registered, held while a load stays paused, twisted the body across the mattress).
  **Bad nodes** (**Verified**): with 2 or more use nodes `getPositionMarker` skips every node in the building's bad-node map (`+0x318` / `+0x338`) and returns node 0 when all are skipped. `FUN_14054d410(building, position)` marks the node
  nearest the position within 20 units (squared 400) with the world clock (`DAT_1421303d0 + 0xa0`, game hours, **Observed**: Task_TakeIntruderOutside's 5-minute rule reads its differences x 60); its only producer is `notifyPathImpossible`
  (`FUN_140796ed0`, from the path-failure paths `FUN_140332150`, `FUN_14033da80`, `FUN_14050d970`, `FUN_14060d6a0`, `FUN_1405c6840` when the failed goal is a building; the position is the movement object's vector `+0xdc`). It also
  records whether any node was still good before marking: only if none was, the goal goes on the AI's give-up list (20). `FUN_14054b790` drops an entry once stamp + 0.5 (`DAT_1416e8e10`) is past. Meitou: `FixtureRegistry.MarkBadNode` (from `BedSystem`'s failed walk, at the walker's position) and `LieSpot`; 0.5 game hours; not saved.
  The marker `+0x26c` is the building's position plus its orientation applied to the `offset X/Y/Z` x scale of a part flagged `is for position marker` (`FUN_14055f6e0`, **Verified**; the mesh is not
  offset), else the construction position. Of the 12 flagged base parts (`bed`, `camp_bed1_part`, two Cannibal cages, five `stone processor`s, three training dummies) only `camp_bed1_part`
  (offset Y 1) belongs to a bed with fewer than 2 nodes (`bed` has two), so a Camp Bed's lie spot is 1 x scale above its origin. Meitou: `WorldObjectLayout.PositionMarker` (from the laid-out parts, last flagged part with a mesh wins) stored on the bed fixture (`Fixture.Marker`) and used by `LieSpot`. The cages' marker (offset Z 12) is not their occupant's place, see "Facing in a cage".
  Heights (**Verified**, base game probe of the clips and of `new_furniture01/bed1.mesh` / `camp_bed1.mesh`): `sleepinbed` holds `Bip01` 6.7 above the spot;
  `Bed`'s mattress top is 6.2 (6.82 at its `scale` 1.1; 7.36 is a post); `Camp Bed` plays `sleeponfloor` (`Bip01` 1.46)
  on a mesh 1.73 high. **Observed** (KenshiHarness, the original on a Meitou-made save with Holy Nation sleepers in Newwworld `Bed`s): a paladin's `Character+0x48` is the lie spot
  Meitou computes (within 0.1) and its body lies on the mattress. `World.DrawnPosition` lifts no sleeper, and the renderer draws one in a bed without the body shape's ground offset
  (only less the feet's lift, `CharacterRenderer.Lowering`): with it, a short-legged paladin (offset 1.23) lay with its back through the mattress. **Tilt** (**Observed** by decompile, `FUN_1405cf130` state 1 and `FUN_140549720`; the listing drops the operands of the two quaternion products, read as marker = building x (building inverse x marker)): the sleeper is given the direction marker's whole quaternion, written straight to its node
  (`FUN_1405c8540` over `FUN_1405b1a30`), so on a bed placed on a slope the body leans with the bed. `FUN_140549720` returns the building's orientation (vfunc 0xc0) when the bed has no use node
  (count 0, not the position marker's "fewer than 2"), else the nearest node's orientation turned -90° about Y; the nearest-node search there skips no bad node. Meitou: display only, the simulation keeps a yaw:
  every bed keeps its whole rotation (`Fixture.Rotation`; an interior bed its placed one, the building's tilt included), its use nodes are placed by it (`FixtureRegistry.NodeTurn`), `FixtureRegistry.LeanOf` gives the snapshot's `Lean` (none for a level bed) and the host draws the body turned by its yaw, then
  the lean (#688: sleepers on Camp Beds built on a hillside lay level and cut through the mattress; #1420: Rebirth's slaver house stands tilted 10°, **Observed** by probe, and its sleepers lay level with their heads through the `Bed`s).
- **Getting out of bed** (`Task_GetOutOfBed`, **Verified**): the start `FUN_140345760` posts Get_Out / Character_Bed; when the bed's clip name (`FUN_140297330`) is `gotobed` the sleeper stays in bed, else it leaves at once (`FUN_140345620`). The update `FUN_140348480` plays `gotobed` at rate -1 and leaves once its progress is under 0.1. No base bed names `gotobed` (they use `sleepinbed`), so only modded beds animate the exit. Meitou: `FixtureRegistry.GetOutOfBed` (`CharacterCold.LeavingBed` / `BedExitDone`, `AnimationSystem.FinishBedExit`) for the AI's get-out step and the bed system's get-up; forced removals (carried off, kidnapped, an order) use `LeaveBed` at once. Meitou stands one getting out where it lay unless the bed's navmesh hole leaves no floor at its height there (a modded bunk's node lies 16 or more inside it); then it stands on the nearest floor point at that height within 40.
- **Out cold in a bed** (#1263): a knock-out only sets its time and no task or AI runs while down ([combat](combat.md), `FUN_14034cd80`, `FUN_1405d00b0`), so a sleeper knocked out lies on in its bed. Meitou: `BedSystem.GetUp` leaves a knocked-out occupant in, whatever its task (the debug `ko`'s task reset got it up). A body that leaves a bed while out cold (carried off) drops the bed's clips at once (`FixtureRegistry.DropBedPose`, engine choice): from `sleepinbed` its ragdoll started with the pelvis inside the Bed's collision (box top 8.1 over the lie spot, `meitou-tools navmesh --ragdoll --probe`) and fell through to the floor under the mattress, where the bed took every click; now it goes limp at the lie spot beside the bed (**Observed**, the reporter's save, United Cities house `Bed`s: 11.4 units to the mattress centre at floor height before, 0.2 after).
- **Rent cost** (UseableStuff slot 152 `FUN_140330ab0(bed, character)`): 0 in this order: no bed faction; the faction's `not real` flag
  (+0x1d0; the FACTION loader `FUN_1407fe270` reads `not real` into it, **Verified**); ally(bed faction, character's) ([factions](factions-squads-towns.md) 3.3); a
  `fundamental type` 8 (bandit) owner; no town for the building (`FUN_1400f6c20` takes the root building, `FUN_1409f9100` the town nearest its position); a town of type
  (+0xd8, **Observed**) 0 Nest, 4 Ruins or 9 PointOfInterest. Meitou uses the placed town of the bed's site (none for a player-built bed). -1 when `canIUseThisBuilding` (below; Meitou `BedSystem.MayUse`: hostile owner, or a
  building not public, without the squad-town clauses) fails or the house has no
  resident squad, or its template's `public beds` is false, unless the building's designation (+0xc4, set from the `building designation` of the
  first squad to take it as home: `FUN_140553210`, `FUN_14057f1f0`) is 3 BD_BAR (the house record below); else the template's `bed usage cost`,
  x4 for a BF_SKELETON_BED (25), negative read as 0. Data (**Verified**): 928 templates `public beds` false, 31 true (bars and shops, 0 to 750 cats);
  40 have designation 3, 20 of them with `public beds` false (Shop bar holy / old / black desert, Smugglers Bar, bakeries, bounty hunters, 100 cats).
- **Payment** (`FUN_1403576c0`, player faction only): -1 → the character says "This isn't mine", refused; > 0 → free when this bed was paid less than
  24 game hours ago (**Verified**: the GOG 1.0.68 build's copy, `FUN_140357060`, compares the game time less the stored one with a double constant 24.0) (a global map keyed by the name string at `+0x58` of the third argument, the empty string when null, storing the game time as a float; never saved, **Verified** by references, [save](../formats/save.md#faction-trust-war-flags-bed-rent-and-turrets)), else "Can't afford c.{1} for bed rental." and refused, or paid with
  "Paid c.{1} for bed rental.".
- **Bed search** (`FUN_1408cfe00`, target finder of 153 Going to bed (**Verified**: its registration in `FUN_140319a60` stores the thunk at row +0x160)
  and desire of 148): a character in a bed keeps it. For a player-faction character: the complete buildings of function mask 0x40 (BF_BED only; skeleton
  beds are not searched) in its town, else the nearest town within √1.5625e7 ≈ 3953, plus its home building's town (`FUN_1408cbea0`, the same gatherer as the cage finder and the kill/eat finder: [economy 11.7](economy.md#117-arrest)); each free one not in
  the squad's give-up list weighs 0.5 for the character's faction, 0.01 for a faction that counts it as an ally, else is skipped; x3 when its
  construction needs more than 1 material (Building+0x188), x2 with a parent building, x4 inside town walls (vfunc 0x118 `amInsideTownWalls` > 0,
  KenshiLib 1ce4a16; factor `DAT_14168bf24` = 4.0, **Verified**; Meitou: the gate code at the bed's position above 0, none where the codes are unknown). The heaviest wins (first on a tie, `FUN_1408daa90`). The town's beds are first filtered by the squad's
  `canIUseThisBuilding` (below; the gatherer `FUN_140a00690`). So an **allied** faction's bed (relation to the player >= 50, e.g. the Shinobi Thieves after
  joining, +100) is taken when no own bed is free; a merely neutral faction's never is (**Verified** by decompile, `FUN_1408cfe00`, `FUN_1406b2630`).
- **canIUseThisBuilding** (`Ownerships::canIUseThisBuilding` `FUN_140621230(ownerships, building, character)`, **Verified** by decompile, names KenshiLib
  1ce4a16): true with no squad faction, for the occupied town's buildings or the squad's own faction's; true for a cage (function 8) when the character passed in has a non-zero
  slave state (`FUN_1405c8aa0`, the status object's `slavestate`; the cage chooser `FUN_1408d0770` passes its carrier, the gatherer `FUN_140a00690` passes none, so a candidate list has dropped
  such cages before the clause counts); false when the building's faction counts the squad's as an enemy, or the building has an inventory; outdoors, true in
  the squad's home town; indoors, true when the parent building `isPublic`, the squad's faction is real and the building's is not the player's; else
  ally(building's faction → squad's, `FUN_1406b2630`; the enemy test is `FUN_1406b26d0`, both read the building faction's own table). Used by the cage finder ([economy 11.7](economy.md#117-arrest)) and the bed search. The gatherer `FUN_140a00690` runs it on each object of the zone grid, where interior furniture stands on its own: `Building::createPhysical` (`FUN_1405609e0`) adds every building to the grid, with no test for a parent (**Verified** by disassembly). So a cage in a neutral faction's public house passes, whatever the house itself would answer (**Observed**, [economy 11.7](economy.md#117-arrest)). Meitou: `FixtureRegistry.CanUse`, the occupied-town and home-town clauses read the carrier's squad (home town = the squad's town); the slave-state clause is not modelled. A cage "has a parent" (**Observed**) when it is an item of a building's interior layout or its placed building is flagged `is inside building`; the parent's own key is not kept, so that building's `is public day` (public when absent) stands in for the parent's `isPublic`.
- **Bed search, other characters** (**Verified** by decompile and disassembly, order of the steps and zone/town scope; what the building lists hold is **Observed**): a target already set is kept. The candidate list
  is built from the first step that yields a bed: (1) the beds (interior furniture of function 6, `FUN_14054d4f0`) of the home building (the squad's Ownerships +0x38 hand); (2) with the squad type
  (status +0xdc) not 4, those of the nearest "designated" building (`BuildingFinderNearestAllies_Designated`, kind 2; its per-building test `FUN_1408dac20` reads the building's designation record (vfunc 0x160), its faction, a shop test, a give-up test and an occupancy count `FUN_1403344c0`
  and is only partly read); (3) with the squad type not 1, 2, 5 or 6, those of the nearest designated building of kind 3;
  (4) else the buildings of function mask 0x40 (`BuildingFinderNearestAllies_Function`, whole list kept in the finder's order). Steps 2 to 4 all call `FUN_1409fc450` across the 3 x 3 zone cells around the character's current position, passing the character's current status town (status `+0x88`) so `FUN_1409fb880` keeps only buildings whose town (`FUN_1400f6c20`) equals that status town when set, or any building in those 3 x 3 zones when the character stands outside every town (**Verified** by disassembly). The first bed in
  the list that no squad mate has as its sub-target (`FUN_1402690e0` count below 1, `howManyGuysWorkingOnThisSubTarget`) and that `UseableStuff` vfunc
  0x4f0 (a place free) accepts is the target (`FUN_1400f7bf0`: false while vfunc 0x4e8 holds; else, when the user handle passed in is set (its type
  not 0xb, the null handle), true for a user already on it; else users below capacity; **Verified** by decompile. The player-faction branch of the bed
  search passes the searching character's own handle, so a bed it already uses passes; this branch, for other characters, passes the null handle, so
  only the capacity counts. Vfunc 0x4e8 returns 0 in the vtables of `UseableStuff` and every building class that derives from it but `FarmBuilding`
  and `ResearchBuilding`, **Observed** from the RTTI vtables. So the place test tests no power for any of those classes, **Observed**), passed over
  only when the squad's home is
  not the building the character is in (+0x128 hand compare) and the bed's field behind vfunc 0x228 +0x28 is above 1 (read as a price). The order inside a list is
  that of a set of pointers (steps 1 to 3), so it is not reproducible. Meitou: `FixtureRegistry.FindBedNpc` takes the first free bed of the squad's home building when it lies within the 3 x 3 zone cells around the character (matching the original's loaded-zone `getBuilding` handle lookup `FUN_14003d654`), else the nearest free bed in the 3 x 3 zone cells around the character, restricted to its current status town (`AiSystem.HeldStatusTown`) when set, that passes the finders' allies test below (engine choices for steps 2 to 4 and the order), so a town's homeless vagrants sleep in a bar's
  beds, not in a private house where the residents call them trespassers, and a hired mercenary defending a player outpost searches the outpost rather than walking back to the town it was hired in (#3251). The search is the target finder of 153 / 239 Go home go to bed: its factor is 0 when it finds no bed
  (**Verified**), so a character without a bed does not want the goal and the next one is chosen. Steps 2 to 4 run only while the list is empty (the
  list count gates them), so a home with BF_BED beds that are all taken or targeted gives no bed at all; the lister matches the function exactly, so
  skeleton beds (25) are not in step 1's list (**Verified** by decompile, `FUN_1408cfe00`, `FUN_14054d4f0`). Meitou: `HomeBedClaims` (serial, on the
  package cadence, member order) gives each member lying in bed, or going to bed or with going to bed open at this hour and a sleeping desire above
  0 for an NPC (row 98: a mate kept awake by danger runs no search, so it holds no bed), a BF_BED bed of its home when that home lies within the 3 x 3 zone cells around the character and is not an `AssignHome` bar fallback on a contract squad with no real `HomeBuilding` (#3251): the
  one it lies in, else the one it claimed while still free, else the first free one no one claimed (a shared bed with room included; the sub-target
  test above keeps mates out of one a mate claimed or lies in) (Meitou's thinks run in parallel, so the claims
  are made serially; which members get the beds is an engine choice). A think takes its claim, else the free unclaimed bed the next
  pass would give it, and with none the goal's desire is 0. Without such beds (homeless, or a home with none) `AiSystem.SpareBed` runs the search
  (a squad without a town: own or allied beds within the bed search range, engine choice). The serial pass claims those beds for NPCs too.
  The search skips squad mates' claims while they walk there. With no bed found the goal's desire is 0.
  Only 175 Sleep on floor rests without a bed.
  The finders' allies test (`FUN_1408ca5d0`, **Verified** by decompile) passes a building of the finder's faction or one `canIUseThisBuilding` accepts, which
  includes the town the squad occupies ([economy](economy.md)), so a homeless occupier sleeps in the occupied town's beds. Meitou: `AiSystem.OccupiedBed`, the
  member index's (round robin) complete BF_BED of the occupied town not held outside the squad (engine choice for the order).
- **UI**: a quick right click on a bed (function 6 or 25) gives 258 (UseableStuff slot 131 `FUN_140299230`), sent to every selected character (`FUN_1407f9e20`, **Verified**: no gate for 258); the first to arrive takes the bed, the others are refused at it (258's list B state 73, the bed's "free for X", fails for them: their plan fails and the
  order stays queued, [precedence](ai-tasks.md#precedence)); the held menu (`FUN_1407a6bc0`) offers
  99 "Put in Bed" when the last selected player character carries someone, else 258 "Sleep" (verb names `FUN_14079b2d0`).
- Meitou: [simulation](../simulation.md#cages-beds-and-locks).

### Building record

The house keeps, from the squads housed in it (**Verified**, decompile): designation `+0xc4`, public byte `+0xc8` and the squad template `+0xf0`. `FUN_14057f1f0` (house setup for a template) writes the template's `building designation` only while the house has none and its `public day` every time (the last setup wins); `FUN_14057f4c0` (a platoon made at the building) writes the designation over any value, a 0 included; `FUN_140553210` (a squad assigned) stores its template every time and the designation while none is set; `FUN_140792570` (a saved platoon's home handle at load) writes the designation while none is set. Readers: the bar, shop and public tests of the town places, `FUN_140330ab0` (bed cost: `public beds` and `bed usage cost` of the stored template, the stored designation for the bar exception). Meitou: `FixtureRegistry.RecordOf` (`BuildingRecord`), written by `PopulationSystem.Spawn` / `SpawnSquad` and `AiSystem.Attach` (a squad's given home only: a bar squad or roamer has none in the original, so the building Meitou picks for one leaves the record alone; a saved record holding a template no squad given that home has is such a squad's stamp from older Meitou saves and is repaired by the residents attaching, engine choice; #1567: a Mercenary guild squad's template on Blister Hill's bar, whose `Shop bar holy large` has `public beds` and BD_BAR, made its beds answer "This isn't mine"; **Observed**: the issue's save holds that record, UWE's record those fields; a housemate squad leaves an owning resident's template and designation in place, `AiSystem.Attach` repairs housemate stamps written before #3447's fix, and `BedSystem.Cost` resolves housemate templates via `FixtureRegistry.HostResidentOf`), hashed with the registry, saved into the building's state of a registered building as `meitou designation`, `meitou template` and `is public day` (the player's toggle wins). A building with no record (a town not made yet, a save from before) falls back to its level data's residents template.

## Torture racks

**Class** (**Verified**, factory `FUN_14057cc70`): a BUILDING whose functionality has `function` 8 (BF_CAGE) and a non-empty `produces` list or `flags` other than 0 is made a `TortureBuilding` (a
`ProductionBuilding`; every other cage is a plain `UseableStuff`). `gamedata.base` has none; rebirth.mod's `skin peeler` (Peeler Machine) and many mods do (the cooking pole, the hooks, the drill, executions: `produces` set, `flags` 0 in the whole install,
**Verified**, census of the merged load order). Meitou: `TownBuildings.IsRack` -> `Fixture.Rack`; a rack is still an ordinary cage fixture (use node, occupant, lock, `restrains movement`).

**Per frame** (**Verified**, slot 28 `FUN_14029af90`; the constants are the exe's): the user is the first occupant.
- No user: timer and busy flag clear, status 0. Otherwise the user's dialogue gets event 11 (`FUN_140684990`; Meitou fires it each tick, the dialogue's own speaking gate limits it).
- **Armour first**: a user with items in its `armour` section (`FUN_140748380`) only advances a timer by the frame (game seconds); when the first piece's cut + blunt resistance (Armour `+0x228` / `+0x22c`,
  the item's own values) is below timer x 0.04 (`0x1416b1630`) the piece is destroyed (`FUN_140799af0`) and the timer restarts. Output progress 0, status 0.
- **Stretch** (no such armour): each part with a side (`+0x20` non-zero: arms, legs) with flesh - 1.1 x stun above minus its maximum loses the frame in flesh (`FUN_140644a70` with only its first term: no stun, wound or blood);
  one past the limit is cut off (`FUN_14064edc0`) when the dismemberment global `DAT_142133504` is set. While any sided part still has flesh above 0 the frame is busy; when none has, the sideless parts (head, chest, stomach)
  are stretched the same way and the frame is busy while one still takes damage. Vital parts then kill as in any medical update.
- **Output**: progress = 0.5 - 0.25 x (best level of the sideless parts + best of the sided, level = (flesh - 1.1 stun) / maximum, -1 when none), so 0 for a whole body and 1 once every part is past its limit. The frame after the last busy one
  the rack adds to its output (`vfunc_184`, the argument is whatever the register held; Meitou 0): an item when the progress is at least 0.999, then progress 0, status 0; other frames status 1.
- The base class then runs with `+0x1a4` (output value) zeroed each frame, so the machine's own production adds nothing, and the "has operators" byte `+0x3a9` holds the busy flag. Not modelled: the user object's `+0xe8` virtual 7 call and the global byte
  `DAT_1421349c9` that blanks the frame.

Meitou: `CaptiveSystem.StepRacks` (every tick, `CaptiveSystem.Rack.cs`), `MedicalState.StretchLimbs`; the machine (status, output) exists for a player-built rack only. Not hashed unless a rack exists; not saved. **Engine addition**: a rack keeps `WantsLock` (default true, saved as `wants lock` when false) toggled from the owner's selected-building panel (`ToggleDoorLocksOrder`) or its Unlock/Lock order (`DoorLockOrder`); while false, entering the rack leaves it unlocked so occupants can leave voluntarily (or be freed or lifted out) without the escaped flag or prison-escape/terrorism crimes.

## Containers (Meitou)

Interior items with `has inventory` (grid as for a [storage](buildings-production.md), 18 x 18 by default) are container fixtures with their own grid, locked or not (`has lock`).
A resident squad with `vendors` has its home's stock containers filled by the building filler, trader or not, and those holding something locked (the others unlocked) ([building shops](economy.md#building-shops-observed-decompile));
re-locking a picked one is that filler's alone (**Observed**, decompile): each fill, and each trader's restock (`FUN_1404ff5e0`, every `vendors refresh time` hours, waiting while a player character is in or on the
home or within 10 game seconds of leaving: [restock](economy.md#building-shops-observed-decompile)) unlocks every stock container (`FUN_14095b210`) and locks
those the spread left holding something (`FUN_1409565e0`), so one a restock leaves empty stays unlocked. The other functions that lock through the lock getter (vfunc `0x400`) are the town's
[artifact](economy.md#artifacts) distribution (`FUN_140931a90`, at the town's setup), the initial door state (`FUN_140553210`), Task_LockDoor (`FUN_140337670`, the home's doors for
rows 77/79/162/198 and the 155/197 rounds) and the cage ones (the squad factory's prisoners `FUN_140583a10`, Task_UseCage `FUN_140358040`, Task_PutInSomething `FUN_140358670`):
no AI task locks a container. Meitou publishes each container's lock to the host's pointer and menu as it is after every change, a restock's too
(`FixtureRegistry.ContainerSpots`, #833);
the others start empty but for the town's [artifacts](economy.md#artifacts) (loaded from a save, with the items it holds for them, below). **Engine choices**, not Verified against the original: a right click with a selection walks the nearest
character to one (`OpenContainerOrder`; the walk ends at its use node nearest the walker that stands on its own floor in its room, as the town errands' and the walk to its lock (`FixtureRegistry.WalkSpot`), so not on a gallery nearer to one stacked on other furniture; with every node covered, on that floor beside the furniture, and without use nodes beside its position, going outward 5 at a time (engine choice, #4416); else at a node on any floor within 20 of its height, else its position; reach 20 from its position, or, from inside its room and within the trading range, its `use range` (25) from its use node nearest the character (its position without one), doubled once the character has stopped, whatever furniture stands on the node (#4406), as the original measures to its position marker, the nearest use node (`AI::isWithinChoppingRange`, [work distance](buildings-production.md#work-distance); **Observed**, the base game's `Storage: Steel Bars`: its use nodes lie 22 to 30 from its position, #2912); on the container's floor: `MovementSystem.GoToFloor` at its height; placements sit on their own floor, **Observed**: 3415 containers of the 14 busiest zones, the walk's floor at most 17 above the origin, none a storey off, #292) and opens a storage window at the left edge, vertically centred (as a machine's, [simulation](../simulation.md)), staying open until the player closes it (asking for the same container again reopens it, also while paused); a character already in reach opens it at once, also while paused (**Observed** in the original 1.0.65 with the Kenshi harness, #784: paused, a quick right click on a town storage about 17 from the character opened its window at once; from about 95 away the order was only taken, the walk and the window followed on unpausing); the character's inventory opens beside it for an order-driven container and not when a storage or rock is merely selected (the original has no walk-away test; an opener who is down or gone closes it); the player's own locked one refuses
("It's locked."). Pointer: `use` for the player's own, any other (an unowned one too) `lockpick` while locked, else `scavenge` (**Observed**, StorageBuilding and UseableStuff slot 130 `FUN_1405476c0` test only the player's ownership; containers are of class STORAGE or USABLE, so `FUN_1407fc6e0`'s `search` branch for function 18 and classes 7, 9, 12 is not theirs, [ui-input](ui-input.md) "Building hover and click"); a locked one not the player's, an unowned one too (the original tests only the player's ownership, `FUN_140546dd0`, **Observed**), with Alt sends every selected character to pick it (76 PICK_LOCK), without Alt "Hold down the ALT key to pick the lock." and a walk of them all to it, as the original's right-click path (`FUN_1407fc6e0`); what is taken from it is marked stolen from the resident of the building it stands in (unmarked when nobody lives there, [carry-loot](carry-loot.md#stolen-ownership)) after the pending crime and the steal roll (`CrimeSystem.Steal`, [simulation](../simulation.md#crimes-and-bounties); caught, the item stays). Every container shows its own contents; a building shop's stock containers hold the shop's goods ([economy](economy.md#building-shops-observed-decompile)): taking from a stock one is the theft of any other faction's container (the item is marked as out of any container); putting into any container, a stock one too, is allowed (**Observed**, decompile: the drag `FUN_140715560` and right click `FUN_140713d20` refuse only out of trading range, a bag holding items into a CONTAINER, a section that does not take the item, a slot it cannot be worn in and an item locked in place (their messages, `FUN_14070f7e0`; none tests the container's owner), and no crime is booked; an unmarked item put in from the player's window stays unmarked ([carry-loot](carry-loot.md#stolen-ownership)): it joins the shop's goods (the trader window copies them all, [economy](economy.md#building-shops-observed-decompile)), and taking it back is a theft (#851); without Alt another faction's container of function 9 BF_SHOP gets the original's "Hold down the ALT key to steal items" and a walk, the menu's Loot (and Alt) steals at once; its other containers, a shop's stock ones of functions 2 and 13 too, open without Alt (**Observed**, `FUN_1407fc6e0` tests the function, [ui-input](ui-input.md) "Building hover and click"; #784). Items move with
`PutInMachine` / `TakeFromMachine` addressed by the fixture id, within 60 of it ("Out of trading range.", [economy](economy.md#trading-range)). A town container the original saved as a furniture entry of its zone (its record within 1 unit of the layout object, `Saving/SavedPieces`) keeps its items in that entry's inventory, as the original does ([save](../formats/save.md#zone-files), `Saving/FurnitureInventorySave`): read when the container registers (not in a bought house, not when the level editor places the building), written back there, left as it was while unchanged. A house with goods and no saved interior gets its entries at the save (`Saving/InteriorSave`). The contents of a container still without an entry are saved in Meitou's own GAMESTATE_BUILDING string `meitou container <layout index>` (the index of the fixture id; JSON list of items with cell, quality, level,
material, maker, charge, colour, turn, unique flag, uniform faction, stolen-from faction and code-mod marks when set, and a bag's contents; absent while empty; `Locks/ContainerSave.cs`); a key present wins over the entry (an older Meitou save), and the next save moves it into the entry. Like the locks, only into building states the
save already holds (zones visited), and the original ignores the key (**Unverified**). A lock on a stored shackle and prosthetic wear are not kept.

## Player orders on locks

Engine orders built on the tasks above (`LockSystem.Force.cs`, `LockSystem.Cages.cs`; context-menu verbs in [ui-input](ui-input.md#context-menu-verbs)):
- **Who works a lock**: the order dispatch `FUN_1407fa650` hands every order but 45, 223 and 273 to `FUN_1407f9e20`, the whole selection (**Verified**, disassembly), so Pick Lock (76, 201), Use Tools (185, 285), Use Strength (186, 286) and Smash (226) go to every selected character who may, each adding its work to the one lock; at a door to smash, those with room before it strike and the rest wait behind them. Meitou the same, on doors, containers, cages and shackles (`PickLockOrder`, `ForceLockOrder`, `ShackleOrder`, `OpenContainerOrder` with Alt); the quick click on a prisoner (`FUN_1407fb410`) goes to the nearest alone. Engine choice: characters without a tool or weapon are left as they are, and only when nobody has one does one say so.
- **Use Tools / Use Strength** (285 / 286, `ForceLockOrder`) on a door's, container's or cage's lock (an occupied cage's in its own menu beside its occupant's, [context menu](ui-input.md#context-menu-verbs)): a prisoner works its own cage's lock, or another cage's in its [reach](#lockpicking-task_picklock-76-task_picklock_shackles-201), where it stands (#1618; **Observed**: slot 5 of Task_CutLock `FUN_140352af0` and Task_BruteForceLock `FUN_140353350` resolves a character target to the building it is held in, `+0x300`, and rows 285 / 286 have no imprisoned condition, as the pick; rows 76, 201, 185, 186, 285 and 286 carry category 0x55, which includes the chained repertoire 0x10, so a pole prisoner works its lock too, **Verified** row table), else each selected character walks to it (a door from the nearer side) and cuts it (hardness falls as the shackle cut, the best tool is used up, the lock is broken) or breaks it (one strength test, a broken door lock also breaks the door); the picking crime is booked each update (Burglary against another faction's owner, an occupied cage's too). **Verified** by vtables / **Observed**: the shackle tasks' update is shared (above); that doors and containers take the same formulas is an engine reading.
- **Smash** (226, a door only): the NPC basher (above) without an attack target; needs a weapon ("I need a weapon to smash that" otherwise), walks to the stand-off spot and swings once per `stonemine` cycle, the blow at 0.6 of it (`LockSystem.BashClipSeconds`: the clip length over its record play speed); Burglary is booked per update in reach.
- **Set Free** (110, `SetFreeOrder`): the nearest selected character walks to the prisoner's cage and lets the prisoner out as `FixtureRegistry.Release` does (a locked cage of its own faction too, the release unlocks it; another faction's only unlocked: "It's locked."; refused for a dead, unconscious or carried prisoner, state 125 `FUN_14099a480`, **Verified**) (cage unlocked and emptied; the sentence stays, [economy 11.5](economy.md#115-bail-and-sentence)). The release leaves the slave state (`FUN_1403570a0` never sets it, **Verified**): only bail (`FUN_1406ae170`) and buy-free (`FUN_1406add20`) clear it, and a releaser not of the player's faction takes a slave over (`FUN_14032e430`: new owner, same state). Out of another faction's cage a pending code 7 (Terrorism) is booked as for lifting a prisoner out. **Get in** (107, `GetInCageOrder`): the character walks into a free, unlocked cage and is imprisoned, its sentence as it was. **Put in** (108): `PutInCageOrder.Cage` names the cage; **Pick Lock** of an empty cage `PickLockOrder.Cage`. These orders and the cage's lock work walk onto the cage's floor and are at it only on its level (`LockSystem.AtWorkSpot`: the rows' `isAtLocation` is `AI::isWithinChoppingRange`, `FUN_14059c6d0`, **Verified**: flat distance and the same floor, [work distance](buildings-production.md#work-distance)); `Task_UseCage`'s start puts the character in wherever it stands, so a flat test let one under an upper-storey cage into it (#1397). Engine choices: the walks and reaches.

## Save keys

Building records in `zone/*.zone` (**Verified** keys by census of 51 zone files, **Observed** meanings): the building's own lock
as `lock lvl`, `locked`, `broken`, `hardness` (written for every functional building, lock or not); each door `i` with the
suffix `i`: `state<i>`, `doa<i>`, `broken<i>`, `gatecode<i>`, `wants lock<i>`, and its lock `lock lvl<i>`, `locked<i>`,
`hardness<i>`. `locked` is saved true only when the lock is effectively locked; on load, level and `locked` are taken only when the saved `lock lvl` is above 0.
A door is a Building of its own, so its writer (DoorStuff slot 0x4a0 `FUN_1402a0320`, called by `Building::serialise` `FUN_140552320` for
every door of the list, complete building or not) first runs the Building writer (slot 0x378 `FUN_1405547f0`) with the suffix: its
`construction progress<i>` (the door's progress `+0x164`, material units), `is complete<i>`, `pause<i>`, `is public day<i>`,
`<k>construction mats<i>`, `owner faction ID<i>`, `squad template<i>` (**Verified** by decompile and vtable `0x1416b1ab8`; all on 338 of 338
door buildings of the bench save `bench-bases-2026-10-27`). Loading (`FUN_14054c6b0` → slot 0x4a8 `FUN_1402a06a0`) runs the Building reader (slot 0x380
`FUN_140555650`) with the suffix unless the state's byte `+0x10` is set: `is complete` defaults to set, and `construction progress<i>` is
read through the map's `operator[]`, so a missing key sets the door's progress to 0 (slot 0x238 `FUN_140559ad0`), a door to repair
(**Verified**: the #1652 save, which Meitou wrote without the key, quicksaved by the original paused right after loading has
`construction progress0` 0; its lock level and hardness kept their own values). A door is complete from the start: the factory
(`FUN_14057cc70`) completes a building with the door byte `+0x1a0` (slot 0x240), so a new door is whole, its building finished or not.
Meitou writes `construction progress<i>` (`Fixture.DoorProgress` x `DoorTarget`) and `is complete<i>` with the door keys, and for a player
building whose doors are not registered (an unfinished one) whole doors' two keys, keeping keys the state already holds
(`FixtureRegistry.WriteWholeDoors`); it reads `construction progress<i>` back from a save, a missing key (older Meitou saves) leaving the
door whole (**Verified**: the #1652 save re-saved by Meitou loads in the original with that door at 12, still 12 a game minute on).
A machine (UseableStuff, e.g. a safe) writes its own `broken` after its base class's lock keys (`StorageBuilding::vfunc_17` `FUN_1402a14b0` calls `DoorStuff::vfunc_17` first,
**Observed** by decompile), so the machine's flag wins the shared key and is read back into both; Meitou writes in the same order (`BuildingSave`, then `MachineSave`).
Shackles: the item's INVENTORY_ITEM_STATE record carries the same four keys (`LockedArmour` vfunc 75 writes, 76 reads through
`uses_locked_hardness`, **Observed**), with the same load rule.

## Unknown

| Gap | Engine choice |
| --- | --- |
| Noise or witness alert from a failed pick (nothing traced besides the pending crime and sounds) | none beyond the pending crime |
| Which tool cutting consumes when several are carried | the highest-quality one |
| Exact strength terms of cut/break | settled (**Verified** `FUN_140338090`, `FUN_140641480`): multiplier flags hunger, limbs, limb items, gear (no light, no dust) x strength x CharStats scale `+0x34` (1 for people, the age for animals); Meitou `Lockpicking.Strength` |
| What else sets or clears the squad "house locked" flag | the rules above |
