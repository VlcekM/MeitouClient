# Factions, squads and towns

Original FACTION/Platoon/population/town research: binary functions, FCS and merged database/save
checks. Tables/expressions retain fields and event values. Runtime: [simulation](../simulation.md);
[AI](ai.md), [economy](economy.md), [save format](../formats/save.md).

## Relations and world states

**Verified** initial A→B: explicit A.relations v0, otherwise min(A.default,B.default); self100.
Hostile<=-30, ally>=50; directional flags/coexistence and event changes are distinct. Storage,
trust/known/player-faction branches and dialogue/reaction events remain scoped Observed where
not independently checked. Start-off relation overrides are not fully decoded.

WORLD_EVENT_STATE (`FUN_1409a7e00`, **Observed** by code): holds when every `NPC is` CHARACTER has unique state v0 (0 dead, 1 alive,
2 imprisoned), no `NPC is NOT` one has its v0, each `player ally` FACTION is (v0 1) or is not (v0 0) the player's ally and each `player
enemy` hostile to it. With `player involvement`, an `NPC is` other than alive or an `NPC is NOT` alive also needs the unique's player
flag. A unique with no entry counts as alive, so a new game answers by the data alone; nothing is stored. A `world state` list entry
(`FUN_1409a9a70`: spawn gates, weighted picks, campaigns) passes when the state's answer equals (v0 == 1); a missing record is skipped.
BFrizz's Extra Extensions ([variables](dialogue.md#variables)) ANDs three VARIABLE lists onto the answer (its `isTrue` hook): `variable equals`,
`variable less than`, `variable greater than`. For each list the record has, the first reference whose VARIABLE has an int `value` decides:
`value` ==, < or > its val0; the later references are not read. A list with no such reference (or none at all) fails the state. **Observed**
(disassembly of the workshop build's `BFrizz_Extra_Extensions.dll`: it compares `value` with val0, unlike the 'less' / 'greater' swap in
the published `WorldStates.cpp` and the repository's first commit). fcs.def also declares `variables equal`, which the plugin never reads.
Meitou (`WorldStates.VariablesHold`, the variables read live) as the plugin.
Meitou only: a code mod may set a state's answer, which then replaces the conditions ([modding](../modding.md), "World states").

## Squad factory

**Observed/Verified sentinel checks:** per entry count=v0 when v1=0 or100; otherwise inclusive
v0..v1, reversed range givesv0. Apply size multiplier/truncation/min1 unless dont-multiply.
Create leader role2, random choosefrom then squad role0/squad2 role1, animals/animals2, slaves
as recursive squads (**Verified** `FUN_140583a10`: after the recursive call every member of the slave squad from index 0, the leader included, gets member
type 4 through `FUN_1406215c0` (status `+0x25c`), whatever the slave template says, then its head is shaven, the owner set and `setChainedMode(true)` puts
locked shackles on it; the squad's leader pointer is not touched), prisoners into available home cages. First member can become leader.
**Prisoners** (`FUN_140583a10`, **Observed**): only with a home building; its cages (`BuildingFinder_CagesWithinBuilding`) are counted, then each `prisoners` entry makes a
platoon of the entry's `faction` (else the owner's) whose members each go into a random remaining cage (`FUN_140330600`, lock set) with a sentence length (`Character+0x190`) of 9999999 h, never served ([economy 11.5](economy.md#115-bail-and-sentence), **Verified**); with no cage left, that member is destroyed (`FUN_140799af0`, reason "createRandomSquad") and placing stops, the squad's later members staying free (**Verified**, `FUN_140583a10`). Each platoon is made whole at the owner squad's spawn spot before its members are placed, and the cage list is shared by the entries, so once it is empty every later entry is still made and loses only its first member (**Verified**, `FUN_140583a10`). A housed trader that made prisoner or slave squads still stocks its home containers ([economy](economy.md#building-shops-observed-decompile)).
Offsets `(3*(i%8),3*floor(i/8)+(i%2))`, animals2 spacing5 (spawn places). Followers' slots by FACTION `squad formation`: [squads travelling together](pathfinding.md#squads-travelling-together); Meitou's: [simulation](../simulation.md#movement-and-paths). Animal age=max(0,r*R-0.1+v2/100) (**Verified** `FUN_140583a10` animals and animals2 loops: r uniform 0..1 per animal, R = the squad TEMPLATE's float `animal age random`, read once, not the animal record's, which has none; 888 of 961 base templates 0.1, the rest 0 to 0.5).
Unique members go through one gate: [unique characters](#unique-characters).

Generic weighted refs: v0=0 means100; exclude nonpositive weights and false world states,
first cumulative weight exceeding uniform roll wins; single candidate no roll. SpawnInfoList
instead drops v0<=0 and budgets expected squad sizes using its separate sentinel/range rules.
Do not reuse one zero-weight convention for both.

### Squad leader

`ActivePlatoon` (KenshiLib 1ce4a16, **Observed**) keeps `squadleader` (`+0xa0`, set by `setSquadLeader`, which gives it member type 2) and `backupLeader`
(`+0xa8`). The effective leader (`getSquadLeader`, `FUN_140792b90`, **Verified**) is the leader while it is not down (`isDown`, `FUN_1405c9e10`: dead `+0x5bc`, `+0x5b9`, carried `+0x3d4` or a WHOLE or
CARRY_MODE ragdoll (`FUN_1407d1440`, [ragdolls](ragdolls.md)), or posture `+0xe0` of 3 PS_PLAYING_DEAD or 4 PS_KO; a limb-only ragdoll or a crawl is not down) and not `inSomething` (`+0x2f8`, bed or cage), else the backup under the same test, else the first member of the container list (animals included) that is not down and
stands in a loaded or requested zone, cached as the backup; else the leader itself, usable or not. That member scan tests the *leader's* `+0x2f8`, not the member's (so a leader in a
bed or cage is kept). The stored leader is never replaced there. Meitou (`PopulationSystem.EffectiveLeader`, `Squad.Backup`):
the same rule for a loaded platoon's place, the unload anchor and the owner character of a building's goods ([theft](carry-loot.md#theft-and-witnesses)); down is `CharacterFacts.Down`, the same `isDown`.
The AI reads it too (`PopulationSystem.ActingLeaderOf`, the same search without caching the backup, so the think's partitions may ask): the effective
leader takes the Leader list ([precedence](ai-tasks.md#precedence) step 4, `AiSystem.RoleOf`) and walks the patrol, and a member following its leader
(a LEADER goal, a patrol's followers, the default follow target) follows it. **Observed** (#1453 save, `probe watch`): a manhunter carrying his
knocked-out leader walked the patrol with him on his shoulder, as the issue's video of the original shows; before, he followed the leader he carried.
A campaign's announcement is task 129 in the leader's AI package, and animals get only
`dialog animal`, so an animal never announces. Meitou keeps one leader: a squad without one (leaving, a save or stand-in without a leader), and an NPC squad whose leader died while a member
lives, takes its first living member that is not an animal, else its first living one (`SquadRegistry.Successor`, engine choice), who then acts
the leader's goals (a patrol), so the squad does not stand by the corpse. A player squad edited on the squads screen still makes its index 0 the leader.

## Unique characters

**Data** (merged base files, throwaway survey): 155 of 639 CHARACTERs have `unique`; 13 of them have exactly one `unique replacement spawn`
(no record has more, no non-unique has one). Uniques are named by SQUAD_TEMPLATE `leader` 99, `squad` 54, `choosefrom list` 51, `squad2` 1,
FACTION_CAMPAIGN `special leader` 57, WORLD_EVENT_STATE `NPC is` 113 / `NPC is NOT` 60 and dialogue conditions; 34 by more than one template
(Dust King leads 3; recruits sit in several towns' recruit lists); 9 by none. Templates with a unique leader are listed by TOWN `residents` (99)
and `bar squads` (33). Two UNIQUE_SQUAD_TEMPLATEs exist (`General Epson Army`, `UNIQUE bandit test`), each in one FACTION's `special squads`.

**State** (`UniqueNPCManager`: one global map CHARACTER record → entry, `FUN_140354560`; **Verified** by code, meanings of `state` from `fcs.def`
`NPC is`; the 9 sample saves hold 302 entries, all state 1 / player false):

| Field | Meaning |
| --- | --- |
| claimed | the CHARACTER record once a squad created it; null or no entry = free to create (`FUN_1405921b0`) |
| handle | the live character, recorded when it gets its handle (`Character` slot 16, `FUN_140623920`) |
| state | 1 alive (also for a new or absent entry), 0 dead, 2 imprisoned/captured |
| player | the player was involved (killed, imprisoned, holds it) |

**Transitions** (**Verified** by code unless marked):
- Create (`FUN_1405836e0`, used by `FUN_140583a10` for `leader`, `choosefrom list`, `squad`, `squad2`, `animals` and `animals2` alike, **Verified**; the
  `unique` bool is read with no record-type test, so the six unique base ANIMAL_CHARACTERs are gated too): a claimed unique is replaced by
  its first `unique replacement spawn` (created without the gate, recorded by slot 16 like any unique if it is one; all 13 targets are
  non-unique except `Protector Of The Flame`, which names itself, so it can be duplicated), or by nobody; a free one is claimed (handle
  reset) and created.
  So a dead unique (claimed stays set) never comes back, a v0 > 1 entry yields one copy plus replacements, and a missing leader does not stop the
  squad (the first member made leads). The platoon's +0xac is set when a unique member is made. The new game's start (`FUN_140872e00` :661, :783) makes its template entries through `FUN_140583a10` with the player's faction, no exception, so those members are gated; its plain CHARACTER entries go to `FUN_140583400` ungated (**Verified** in the callee; which `squad` entry feeds which call is **Observed**). Meitou `StartPlayer` gates only what the templates made. Engine choice (the original has one player): the start of a player who joins the
  world (`StartClan`, `StartCoopJoiner`) leaves nobody out and replaces nobody; a unique made already is made again as a copy the table does not follow
  (`CharacterCold.FormerUnique`), or a start of one unique character gave every player after the first an empty squad and no character editor.
- Death (`FUN_1407a6200`): state 0; player set (never cleared here) when the killer's faction is the player's. The dead unique's faction's
  "prosperity" (`FactionUniqueSquadManager` +8, see Special squads below) drops by 100, floor 0; the record's `unique` bool gates it (**Verified**, `FUN_1407a6200`). Meitou: `UniqueCharacters.Died` queues the faction of each unique that dies (once, on the change to dead), `PopulationSystem.StepProsperity` applies it at the next look.
- Imprisoned in a cage or restraint (`FUN_140330600`): state ≠ 0 → 2, player set when the cage's owner is the player's. `DA_ENSLAVE_TARGETS_CARRIED_PERSON` / `DA_ARREST_TARGETS_CARRIED_PERSON` (0x28 / 0x1e), which
  take a carried unique off its carrier, do the same, player set when the carrier is the player's (`FUN_140680560`).
- Periodic refresh (`FUN_1405cf470`, from the character's slot-80 update `FUN_1405d00b0`): state 1 and carried by a non-ally → 2 (player = carrier
  is the player's); state 2, not carried, not imprisoned, and in the player's faction, or standing in a town (character `+0x1a0 -> +0x88`) whose faction is an ally of its faction (`FUN_1406b2630`), is its squad's home town, or is its own faction → 1, player cleared (**Verified**, `FUN_1405cf470` decompile: the town test, not the squad's faction; the parent-faction step of `FUN_140851fb0` is not modelled; Meitou `PopulationSystem.FreeAgain`); state 0, in
  the player's faction and not dead → 1 (**Observed**).
- Unload of an active platoon (`FUN_1407ef4b0` → `FUN_1409a8120`), for each unique member in state 2 or away from its ownership town: dead, down,
  carried by a non-friend or `+0x279 & 7` → state 0; free and well → entry erased (`FUN_1405067e0`, only if state ≠ 0 and the stored handle's container (C, CS) is
  this platoon: a unique registered to another squad is not released) and the platoon re-creates its members from the template on activation (+0x118 = 1), which claims the unique again;
  imprisoned away from friends → 2 (**Observed**).
- An activating platoon in spawn mode 3 (home no longer valid) whose template leader is unique releases the template's unique
  leader/squad/squad2 entries registered to it (`FUN_1404ffad0` → `FUN_1404ff760`) (**Observed**).
- New game and every load (`FUN_1409a8970`): map cleared, then the unique leader/squad/squad2 of each SQUAD_TEMPLATE's first `prisoners`
  template → state 2 unclaimed (base game: Cat of `Dust King Prisoner`, `Tengu's vault prisoners`, `agnu`). Import marks every imported unique
  claimed (`FUN_140378a30`).

**Queries**:
- WORLD_EVENT_STATE (`FUN_1409a7e00`): `NPC is` needs state = v0, `NPC is NOT` state ≠ v0; with `player involvement` the player flag must
  also be set (`NPC is` with v0 ≠ 1, `NPC is NOT` with v0 = 1) (**Verified** by code).
- Campaign check (`FUN_1409c4ed0`): passes with no `special leader` or one in state 1 (a never-made one counts). Gathering (`FUN_1409c5040`),
  leaders in list order, first usable wins: a registered handle → its platoon; else the SQUAD_TEMPLATEs naming it `leader` (more than one only
  logs "ERROR: unique NPC with more than 1 squad referencing it", the first is used) are spawned if the unique is free. Lord Mirage (a
  non-unique `special leader`) has no entry, so `UC town racists fort` (the template he leads) can be spawned for every campaign;
  Yayoi has no template. `specific target NPC`s count when state ≠ 0 and the handle
  has a non-zero position (`FUN_1409c5e80`, `FUN_1409a7d90`) (**Observed**).
- Towns have no extra rule: a `residents`/`bar squads` template with a unique leader passes the create gate above, so while the unique is
  claimed elsewhere or dead the squad comes with the replacement or without the leader (**Observed**).

**Special squads** (FACTION `special squads` → UNIQUE_SQUAD_TEMPLATE, v0 = number to keep per `fcs.def`): `FUN_1402ddc90` makes per entry
{template, v0, timer, live platoon handles}. The update `FUN_1402dd680` (each war-manager run, `FUN_1406b97c0`, with the faction's accumulated
time) adds 0.1·dt to prosperity while it is below the cap (no clamp in the add) and counts timers down; both start at the faction's `max prosperity` (`FUN_1402ddc90` → `FUN_1402e0ab0`, **Verified**; the constructor's 1000 is only a default; Meitou: `PopulationSystem.StepProsperity`, game seconds since the last look; the save's `prosperity` replaces the start; hashed while below the cap). When a timer is 0 and fewer than v0 live, it returns: **nothing spawns
them** (**Verified**: by code, the only spawn-near-own-town helper `FUN_1402dda60` has no callers; 0 of 3,502 PLATOON records in 9 saves are
`special`, every `sqtime` is 0). A `UniquePlatoon` (`FUN_14057c6f0`: UNIQUE_SQUAD_TEMPLATE, or a saved PLATOON with `special`) adds a
mission ticker (vtable `0x141742198`, constructor `FUN_1409a9b70` reads its template's `missions`, each one's `assaults` and `is aggressive`; its update
`FUN_1409a7a30` runs the platoon's own, then while no assault runs counts a timer down from 10 by real time times a global factor and at 0 asks
`FUN_1409a7650` for a target and `FUN_1409a7420` for an assault, which would install the assault's `AI contract` as the override aimed at the target for
the entry's hours; `FUN_1409a7650` returns no target unconditionally and `FUN_1409a7420` none for a null target, so the ticker never starts an
assault in 1.0.68 and only resets its timer; **Verified**, the target picker by disassembly), saves
`missionTimer` and `missionRepeatsCount` per mission (slot 23), and on destruction unless kept tells the manager, which drops its handle and
sets the timer to 2618.18 × `replacement time` / 24 (`FUN_1402de9b0`; 2618.18 is the seconds of a game day, so the unit is game hours, **Observed**). No UniquePlatoon is
ever made in vanilla (special squads are never spawned, no shipped save has a `special` PLATOON), and SINGLE_DIPLOMATIC_ASSAULT `repeat timer hours min/max`, `delivery AI
package`, `dialogue announce` are not strings in the exe (**Verified**): the whole mission path is dead, so Meitou only carries its records and save keys.

## Population and contents

Area-sector grid uses the4608-zone coordinate system with9-unit offset; biome populations,
homeless/roaming pools, nests, town residents/bar/roam squads and campaigns have separate caps,
spawn distances/timers/owner rules. Nest debris and regenerating squads are stateful. Towns
resolve faction, homes/parts/material replacement, residents, interiors, contents and culture.
World-state replacement towns and faction ownership affect both population and building data ([town overrides](#town-overrides)).

### Town overrides

**Verified** by decompile (`ZoneManager::checkForRepopulateTown` `FUN_1409ff5a0`, KenshiLib 1ce4a16 tier B; the setter `FUN_1409fe7a0`; zone load `FUN_1409ffad0`;
`Town::getGameData` `140951f70`); Meitou: [simulation](../simulation.md#off-screen-tier).
- A town reads everything from `getGameData`: its replacement (Town +0x338, saved `replacementTown`) when set, else its own TOWN. So a replacement's own
  `override town` list chains on (Shark: Grayflayer, then "all ded").
- Checked only when the town's zone loads, for each placed town of the zone (nothing runs at the death). Skipped for a town of the player's faction and while a
  ZoneManager byte (+8) is set: cleared when the loading screen finishes (`FUN_140a0f820`), so towns loaded behind it keep their TOWN (**Observed**; setter not found).
- Candidates: the current TOWN's `override town` entries. One qualifies when each distinct `world state` entry (WORLD_EVENT_STATE) equals its v0; its weight is
  how many there are, so an entry with none never qualifies. The replacement in place is skipped. The heaviest wins; equals keep the first in list order.
- Applying: replacement = the winner; the town re-reads `no-foliage range`, `type`, `is public`, and takes the winner's `faction` when it names one and it differs;
  resident data is set up again; the town goes into the ZoneManager set `updatedTownOverrides` (+0x168148). The zone file is then trimmed (`FUN_1409fe340`): of the
  `0-buildinglist` entries (only those with a field at +0x88 of -1), the first GAMESTATE_BUILDING state decides: not the player's and naming
  this town (`townC` / `townCS`) drops the entry; an ITEM_PLACEMENT_GROUP state drops it whatever the town. Every `1-itemlist` item goes, and the zone counts as
  fresh, so the residents are made again ([their ruins](buildings-production.md#ruined-by-residents)). Only the town's own zone is trimmed. Existing platoons are untouched.
- Buildings (**Verified** by decompile): the zone load merges the level layers' zone files and the save's into one container, an entry of both keeping the
  save's target (`FUN_1406cae60`), and the trim drops only entries the save alone made, so a level building keeps the target the zone was saved with. The
  zone counts as fresh, so the building factory puts that target through the swaps of the town's new faction ([building swaps](#building-swaps)): a town
  taken over changes its buildings, from what its last faction had made. A zone of the town never loaded so far has the level files' target and is
  swapped by the faction of its first load; one loaded before, other than the town's own, keeps its buildings. Meitou (`TownSwaps`, applied by
  `FixtureRegistry.TownReplaced` before the residents are housed, once per version): the changed buildings take their old ones' places in the town's list and
  are published with the residents' ruins (`WorldSnapshot.Ruins`: `Swapped`, `Gone`), so the host draws, paths, lights and picks them so. A building no
  faction had made so far is swapped from the level files' target, and a zone first loaded no earlier than the town's own was asked for counts as never
  loaded (`ZoneVisits`), since the block round the player loads at once (engine choices). A save names them ([zone files](../formats/save.md#zone-files)).
  The furniture of the buildings made afresh and of the replacement's homes takes the swaps of its new owner, the residents' faction in a home, else the
  town's (`BuildingPlacement.FurnitureOwner`). The long-range route grid and the plants cleared from floors stay the first faction's.
- Housing (`FUN_1409370d0`, **Verified** by decompile) runs over a list of the town's buildings: it re-owns them (Building slot 0xa0,
  `FUN_140557950`), then houses each template's home through `FUN_14092e4b0`, which destroys the interior's item groups and part of its internal
  buildings (`FUN_14054f4d0` with 1), clears the interior and exterior layout lists and sets the template's names (`FUN_140552140`); then each
  building's interior is loaded (`FUN_14057f820`). The list covers all the town's zones (**Observed**, an original save after
  Stack's and Okran's Shield's overrides): every home of the replacement, in each of Stack's 4 zones, holds its template's layout names and that
  layout's objects (105 of 107 entries in `19.29:10`, 7 of 7 in `20.29:1021`), those of the trimmed zone numbered 109394 to 111201, also where
  the name stayed (`19.29:10` Bar); `19.29:14` 'Old Storm House', which the replacement does not house and Stack's own TOWN houses as a General
  Shop, holds 46 entries numbered 74360 to 74807, 30 of them that layout's, with interior layout name and `squad template` saved empty. Meitou
  (`FixtureRegistry.TownReplaced`, `IsRebuilt`): each such home is laid out with its template's names, its objects' fixtures, item slots and
  machines take none of the save's state, and a save drops the saved objects inside it and its `serialised interior`,
  so the original lays it out from the names ([save](../formats/save.md#zone-files)); a standing furnished building no template takes keeps its layout
  and its saved objects, with the level's naming (Stack's `19.29:14`: `squad template` empty as the original's, the interior layout name written).
  **Observed** (headless, an unmodded save, the same load order, Stack registered and its takeover applied): the save gives each of Stack's homes in the 4
  zones that original save's `destroyed`, interior layout name and `squad template`, with no saved object inside and no `serialised interior`;
  `19.29:14` keeps its 46 entries; a reload stands `20.29:1019` with its 11 layout objects, and a second save writes the same zone files. A
  second override of the registered town (the takeover's other variant) gives the same-named homes (`20.28:97` Faction HQ, `19.29:22` Bar,
  `19.29:8` Weapon Shop) new machines for their objects, one each as before.
- Name: the original keeps the town's own name. KenshiExtensionPlugin (RE_Kenshi plugin, workshop 3638161797; GPL source
  `Lucius64/KenshiExtensionPlugin` `bugfix/MiscFix.cpp`, its "Fix town override" setting, on by default) adds the TOWN bool `town name override`
  (its `fcs.def`): a replacement with it set renames the town to the replacement's name, at the override and when the town state loads
  (**Verified** against that source). Meitou (`TownSite.Replace`) applies the field whenever the data sets it; the `unexplored name` stays the town's own.
- `updatedTownOverrides`: while a town is in it, the check answers "repopulate" at once (no new choice), so each load trims the zone again. The pass that places
  residents after zones load (`FUN_140a0e760`, ZoneManager state 2) places them for the collected towns not of the player's faction and erases them (`FUN_140a22ef0`).
  Nothing else touches it, and it is not saved.
- Data (merged base files, throwaway census): 117 TOWNs have `override town`, 234 entries; the replacements are TOWNs named `... (override) ...`.
  With every unique alive and no player ally, one qualifies: Fort Simion becomes Fort Yabuta ("Yabuta is alive" 1, "Player is ally of Rebel Farmers" 0) at its
  first load after the loading screen (**Observed**, census through Meitou's `WorldStates`).

**Sector and nest counts** (**Verified** by code): a platoon is filed in the area sector of its position (`FUN_1408f6c80`, from the platoon constructor and
`Platoon::vfunc_28`): persistent platoons (`+0x115`, or in a live campaign: `FUN_1407ec570`) and squads of a nest object (`FUN_1408f68a0`: its `vfunc 0x270` non-null) into a set (+0x38) that is not
counted, the rest into the counted set (+0x60, size +0x70). The sector tick (`FUN_1408f6d20`, once per sector per tick) moves one platoon of the counted set to a third set (+0x88, size +0x98) when
the platoon's intact flag is 0 (`FUN_1407ac7b0` → `FUN_1407a5be0`: the squad-intact rule of [perception](perception.md), which a squad with no able member fails, so a wiped or hurt one counts), and drops from the third
set one whose squad object is gone (+0x1d8 null, unloaded); nothing moves back. A sector's load is +0x70 + 0.5 x +0x98 against its group's cap (**Verified**); the homeless draw's "below its share" test reads +0x70 alone.
A wiped platoon is destroyed only at its next unload (`declareDead`), so it keeps counting until then (**Observed**). Meitou (`PopulationHomeless.RefillSectors`): the same by the current intact test (no one-per-tick
drip; a squad intact again counts 1), for a sector's squads but a save's persistent ones and occupiers, plus every other non-persistent, non-campaign platoon (town residents, roamers and stand-ins too) in the zone of its place (`AddPlatoonLoad`), but an unloaded one that only a Meitou keep switch (`KeepWild`, `KeepRoamers`) holds, which the original would have destroyed. The patrol weight uses the same load n (intact 1, not intact 0.5) as 10 for 0, a flat 5 below 2, 1 at 2, 1 / n above (**Verified**: `FUN_1408f5ad0` disassembly constants). A nest's or town's pool is the set
of platoons whose `hometown` is it, by `sqt` (1 residents, 2 roaming), counted in living characters ([save keys](../formats/save.md#npc-platoons-meitou-mapping)).

Loot/building inventories, artifacts, shop stock, prisoners/slaves and placed debris derive
from different reference lists. Preserve slot/count/quality/owner fields and forbidden-item
rules rather than treating every list as uniform random loot. Story NPCs: [unique characters](#unique-characters);
campaigns: [campaigns](#campaigns).

### 1. Object model

| Game class (RTTI) | Role | Notes |
| --- | --- | --- |
| `Faction` | one per FACTION record (103 in the base game, the player's included); owns its record (+0x240), a `FactionRelations` (+0x78), the platoon lists, `FactionUniqueSquadManager` | `FUN_1407fe270` is the loader from the record (**Observed**). Player flag: the field at +0x250 is non-null only for the player's faction (**Observed**, also in [game-loop.md](game-loop.md)) |
| `FactionRelations` / `PlayerFactionRelations` | the relation table of one faction towards all others | section 3 |
| `Platoon` -> `ActivePlatoon` (characters exist) / `UnloadedPlatoon` (abstract) / `UniquePlatoon` | a squad; `UniquePlatoon` only from an UNIQUE_SQUAD_TEMPLATE ([special squads](#unique-characters)) | per-frame stepping is in [game-loop.md](game-loop.md#update-threads-and-budget); creation is section 5 |
| `TownBase` -> `Town`, `Nest` | a TOWN record placed in the world; nests are TOWN records of `type` 0 spawned by the game | section 7; `Town`/`Nest` share almost all virtuals, the nest overrides slot 103 (wiped out) |
| `BasePopulationManager` -> `TownPopulationManager`, `NestPopulationManager` | per town: two pools (residents, roaming) with a population budget and a `SpawnInfoList` | section 6.4 |
| `SpawnInfoList` | the weighted list of squad templates a pool or biome group may spawn | section 6.1 |
| `AreaSector`, `AreaBiomeGroup` | one cell of a 64 x 64 grid of 4608-unit cells, and the BIOME_GROUP data it belongs to | section 6.2 |
| `BuildingItemGroup` | an ITEM_PLACEMENT_GROUP placed in a building: one item slot with a respawn timer | [loose items](#loose-items-in-buildings) |
| `FactionWarMgr`, `CampaignData` (always `StartInvasionData`) / `CampaignInstance` (always `GatherAndMove`) | faction campaigns (FACTION_CAMPAIGN) | [campaigns](#campaigns); DIPLOMATIC_ASSAULTS: [unique characters](#unique-characters) (inert) |

**Keep test** (`FUN_1407ec570`, **Verified**): kept when `persistent` (+0x115); else when spawn mode (+0x118) is not 3, the squad (if any) has members, and the faction's war manager holds a record for the platoon (`FUN_140283500`, a find in its forces map) whose state (+0xc0) is not 2. A campaign force is thus kept until its campaign enters phase 2 (victory, retreat, cannibal carriers, `FUN_14028fdf0`); then it is destroyed on leaving the loaded zones like any unkept platoon. Spawn mode 3 is set by the activation (`FUN_1404ffad0`) when the platoon's `basetown` TOWN (unset counts as the town's own) does not fit its home town now (own TOWN only while the town has no replacement, else the replacement): activation is refused, a unique template leader releases the template's uniques, any other leaves the persistent flag cleared (`FUN_1407ebdd0`); the platoon then ends by the 60 s orphan timer. Meitou `PopulationSystem.Kept` / `CampaignKept` / `RefuseReplacedHome`; the Meitou keep switches still keep the rest (not mode 3); saves write `basetown` as the town's current TOWN. Platoons of older Meitou saves (CAMERA has the seed key, record lacks the `meitou basetown` marker) wrote the placement's own id, so they are taken to fit and keep their residents; vanilla saves get the original's test.

**Persistent platoons** (**Verified** by code): a zone's unload (`ZoneMapContent::deactivate`, `FUN_1409fe980`) touches no platoon; each platoon checks
itself (`FUN_1404febd0`) and after 4 s outside every loaded zone (`FUN_1406bab60`, `FUN_1407ec570`) becomes an `UnloadedPlatoon` (`FUN_1407ef4b0`, its characters
copied into an in-memory record container, no file written) when its `persistent` flag (+0x115) is set or it is in a live campaign, else it is destroyed
(`FUN_1406ba9d0`). A carry a member is in is let go at the unload and its link kept in the record ([save](../formats/save.md), carry links). Town residents are made persistent (`FUN_14057f820`, with `sqt` 1); pool refills, homeless squads and `FUN_1409c4150` are not. A
non-persistent unloaded platoon is activated after 60 s (`FUN_1407ee790`) and then destroyed, so it lasts about 64 s out of range. An unloaded platoon
becomes active through a dwell timer (+0x78, **Verified** `FUN_1407ebf30`, `FUN_1407ef040`): 5 s when it becomes unloaded; while the zone at its
position is ready, outside the zone's box the timer is set to 2 s, inside it counts down, and the platoon activates below 0. The box
(`FUN_140a09770`) is the zone's bounds widened by 10, each side facing one of the four neighbours that exists and is neither loaded nor requested
moved in by 170 (about 178.5 for the stand-in stop test). Its characters are rebuilt from the kept records (Meitou: not at game load, which
activates at once behind the loading screen); at game load each PLATOON is made active or
unloaded by its zone (`FUN_1407f85f0`). `declareDead` (`FUN_140797090`, **Verified**) runs once from the platoon's position function (`FUN_1404fed50`, every step of a platoon of a non-player
faction) when no member is a character that is not dead: with the template's `regenerates` (+0xd9) and a town that is not `ded` it only marks the platoon to be remade at its next activation
(and may run again); else it logs "Platoon::declareDead: <name>" to death.log, takes the platoon out of its town's pool set (lowering the pool by its living count, 0 here), sets the saved
`dead` flag (+0x1f0) and clears `persistent` (destroyed at its next unload, its PLATOON record deleted by `FUN_1407ec5e0`; a campaign's platoon stays with its campaign, `FUN_1407ec570`); a save before then leaves it out unless the player is near ([save.md](../formats/save.md#npc-platoons-meitou-mapping)).
Meitou: `Platoon.Dead` (saved as `dead`, read at load), set in `StepLoaded`; the platoon leaves the pool counts at once, is not kept and is despawned when it unloads (its dead lie where they fell).
Meitou (g-008): a town unloads with its coverage zones only; a town squad with a living member in the loaded box of an active zone, or one carrying a player character (the carry test of `FUN_1404febd0`), or one with a member on screen (`+0x1a9` below; #1085: a guard carried off and put down in view vanished with Blister Hill), or one with no one alive that is not to be made afresh, with a body of it in the loaded zones ("Active platoon out of zone" below), then stays in the world as a loaded pinned platoon (`PopulationSystem.KeepLoaded`) that unloads by its own place after `TownUnloadGraceSeconds` (0), as each original platoon checks itself (the old "town stays loaded while a member is active" engine choice is gone; wild sites keep it).
A pinned platoon is otherwise wanted and made with its town's zone (engine choice), except one under a contract (hired bodyguards, a base defence;
`PopulationSystem.TownBound`): that one is wanted, gated and activated by its own place like any original platoon, at game load too, and
unloads after the original's 4 s outside the loaded zones (#858).
No distance, age or emptiness rule removes a persistent platoon. A wiped-out town refills only through its pools, with non-persistent squads;
no path re-running the initial resident placement was found.

**Active platoon out of zone** (**Verified** `FUN_14079c600`, called by the platoon step `FUN_1405003c0` each frame once `FUN_1404febd0`'s timer has run out): a platoon that is
kept (`FUN_1407ec570`) is unloaded as above (it stays active only while a member has `Character+0x1a9`, "in view"). One that is not kept is not destroyed whole: each member is tested
with `FUN_1407c06f0`, **out of zone** when its zone is neither loaded nor requested or it lies outside that zone's box trimmed by 170 (`FUN_140a09770`, as the activation box above; a
member with `+0x1a9` never is); neither the loop nor that test asks whether the member is dead.
An out-of-zone member is destroyed (`FUN_140799af0`, reason "wandered out of zone"); when the anchor (`FUN_140792b90`: the leader, else a member
that is up in a loaded or requested zone) is out of zone, so is every in-zone member not in view within 600 of it (squared 360000, `DAT_141714bd4`; 3D distance; reason "leader wandered out of zone").
The platoon stays active while any member is left, and the test repeats every frame; with none left it is destroyed as above. Before that, a platoon with 2 or more members whose members include one carried (`+0x3d4`), imprisoned
(`+0x2f8` = 2) or flagged `+0x320` runs the split pass `FUN_14079c1c0` (see below). Meitou (`PopulationSystem.ThinOutOfZone`, Faithful
unload of a non-kept roaming squad, after its grace): the same per-member rule, dead members too, with the effective leader as anchor and the
in-view exemption (`MedicalClock.InView` against the host's camera, none headless), after the split;
a kept or pinned platoon whose timer ran out stays active while any member, dead or alive, is in view (`PopulationSystem.StaysActive`, `MemberInView`);
a pinned one declared dead (`WipedForGood`) follows the per-member rule, unless a code mod's `PlatoonDespawned` veto keeps it, and a town
squad so wiped is not stored with its town while a body of it is in the loaded zones. When no member would stay the squad is despawned whole.
So a corpse the player carries stays on the shoulder wherever its squad's place is: that place no longer moves once no one is alive, while the
corpse is tested where the carrier is. Engine choices: a wiped town squad that only the server's vendor or boss respawn keeps to be made afresh
splits off its bodies that are in the loaded zones or in view, a lone one too, and leaves without them (`SplitBodies`), so a body kept on a
shoulder or in a cage does not hold up the respawn; and a body split off a town squad whose template `regenerates` follows the per-member rule
(the original only marks its persistent platoon, and so unloads it with the body once no member is in view).

### Captive squad split

**Verified** (decompile of `FUN_14079c1c0` and its callers `FUN_140330600` and `FUN_14079c600`): the split runs on entering a cage and during platoon unload, when the platoon has no pointer at +0xe8. It skips a member whose chain-owner handle (+0x330, type 1 or 0x22) resolves to an
active owner (a chained slave whose owner exists); else it is split off when imprisoned (`+0x2f8` = 2) or carried (+0x3d4) by a resolvable character (hand +0x388) that it does not regard as friendly (vfunc `0x3f0`, member asks about carrier) or whose faction has the player flag (+0x250); a friendly NPC carrier keeps it in the squad. The split makes a new
squad of the same faction and template record at the member's place through the squad factory `FUN_1407f4420`, moves the member into it, marks it persistent when the old platoon is persistent or the member is unique, and
copies the old squad's mode fields; when the old platoon is persistent and has just this one member left it is reused instead. The new squad's blackboard gets the AI package `CAPTURED_NPC` ("captured NPC": goals
self-preservation, not unarmed, flee home, attack, "get out of cage - opportunistic escape"; `unloaded func` 4), or `5344-gamedata.base` ("Slave only squad") when the member's slave state is 1 (`FUN_1405c8aa0`); with no
blackboard the member is destroyed ("_putTheSpecialCharactersInNewSquads"). So a prisoner stays in the world as a squad of its own when its captors unload. **Observed** (1.0.65, live and in the saves it then wrote): a knocked-out member of a wandering squad, read from a save or made in play, carried on by the player until his squad was outside the loaded zones, is a PLATOON of one at the carrier's place with `persistent` true, although his squad had it false, and is on the shoulder after a load; put down and left, he was still in a save 1.5 game hours later. Saved while his squad, some 12,000 behind, is still in the loaded zones he is filed with it, and gone after a load. Meitou (`PopulationSystem.SplitCaptives`, called where a platoon with 2+ members has been out of the loaded zones for its grace, before its members are thinned, for each town squad of 2+ when its town unloads, before it is kept or stored, for a homeless squad of 2+ filed under a sector that is not loaded, `Refile`, and for a wild squad of 2+ still in the world with its site, once its own place has been outside the loaded zones for the original's 4 s, `SplitCarriedAway`, as the member carried beside the player keeps its site loaded, #4873): each imprisoned or carried-off member (`CarriedAway`: friendly = same faction or allied) gets a squad and platoon of its own (same origin town, template and faction; loaded at its place, so it keeps or loses its zone by its own test; `Platoon.Persistent` when the old one is persistent or the member unique; the package ids as above, applied as the squad's saved `change AI`). On caging, `SplitOnImprisonment` runs the same pass immediately for multi-member NPC squads, keeping slaves whose master squad has a loaded leader.
Town templates that spawn prisoners or slaves directly in cages initialize their captive squads together. The split before the thinning checks the chain
owner. The later unload passes leave a slave in its squad when it sits caged in the squad's own town and its owner is in the world, stored or not yet
made from the save (`InOwnPen`; engine choice: a town's squads leave one after another here, and saves of the original hold the pens whole after
their town was left, **Observed**); they split off one carried away or caged elsewhere. A slave alone in the squad it was split off into, or in its pen's
while others split off it live, as in the saves of versions that took the pens apart, is given a squad of its own when it is freed (`OfSplitPen`,
engine choice).

**The way back** (**Verified**, `FUN_14079c1c0`, `FUN_1404ff060`, `FUN_140372ef0`): the split writes the old platoon's own hand, or the hand that one was itself split from, into the new platoon's `+0xb8` (saved as the PLATOON hand `separated`). The new platoon's periodic update, while that platoon is active within squared distance 1.0404496e7 (`DAT_1416e3210`), moves each member that is in nothing, not carried, not down and not slave state 1 into it, clearing its escaped and kidnap victim flags, and drops its own persistence once empty (`FUN_1407ebdd0`). Meitou keeps the parent squad id until the town's first unload gives it a platoon id. `SaveCapture` writes the parent's `separated` link by handle
in either case. For a lone `CAPTURED_NPC` missing that link in a Meitou save, `SaveLoader` accepts only a single town-bound match by placed town,
faction and template with a home building. `PopulationSystem.RejoinSeparated` keeps the returning member in subsequent saves and removes the empty platoon.

A platoon split off a squad of no town (a wild or homeless one) is saved townless (`sqt` 2, no `basetown`, `SaveCapture` `TownlessCaptive`) and loads as a homeless wild platoon; its member's new record gets the held keys (`in what`) written afresh. The prisoner counts against its origin town's roaming pool; a platoon left with a caged member only stays put as a stand-in (`Platoon.Imprisoned`).

**The player's dead** (**Verified** by decompile; Meitou `SquadManagement.BuryDead`): the death handler (`FUN_1407a6200`, the "{1} is dead." strings) moves a
character whose faction is the player's (+0x250) out of its platoon (vfunc 0x18) into the faction's `__DEAD_SQUAD__` platoon (vfunc 0x10); NPC platoons keep their
dead. `FUN_1407f4960` makes that platoon the first time through the squad factory `FUN_1407f4420` with no template, sets its record name to `__DEAD_SQUAD__` and keeps its
handle in the game state (+0x2d0); the CAMERA loader (`FUN_1407f3fb0`) finds it again by that name. It is no squad tab, and import skips it ([save](../formats/save.md)).
A save writes it whole like any platoon of the faction and a load makes its dead as corpses where they lay (**Verified**, decompile: `Faction::saveState` has no name
filter, `ActivePlatoon::loadInstance` no dead test); Meitou `SaveLoader.LoadPlayerPlatoon`, no leader. A Meitou save from before the squad of the dead
holds a dead member in its ordinary squad: the load moves it there unannounced, its death having been posted when it happened.
For the same characters only, it posts one message, picked by the body as it died (**Verified** by disassembly of `FUN_1407a6200`): blood at or below minus
its capacity "{1} has died from blood loss.", else hunger at or below 0 "{1} has died from starvation.", else "{1} is dead.". **Observed** (1.0.68): "Alpha is
dead." showed in the lower-centre message strip above the squad bar, as other world messages do, and the dead character left the squad bar at once.
Meitou: `SquadManagement.DeathMessage`, posted as `BuryDead` moves the character.
The handler's `FUN_140797090` call when the dead is the
platoon's `+0xa0` member does not fit the `declareDead` reading above; unresolved.

### 3.1 Storage (**Observed**)

| Offset | Type | Meaning |
| ---: | --- | --- |
| +0 | byte | "allied" flag: forces `isAlly` true (set for the faction itself; other setters not found) |
| +2 | byte | at-war flag (set by declare-war, cleared by end-war; nothing found reads it, and the save has no key for it, **Observed**) |
| +3 | byte | coexistence flag (set from the FACTION `coexistence` list) |
| +4 | float | **relation**, -100 .. +100 |
| +8 | float | accumulated positive trust |
| +0xc | float | accumulated negative trust |

On the faction's FactionRelations object itself: +0x10 int rank, +0x18 float **global trust** (starts 0; slot 9 adds, DC_REPUTATION reads it as an int; not saved, **Observed**; the player table's saved `global trust` is read and written at +0x14). Meitou: `FactionRelations.GlobalTrust` / `AddGlobalTrust`; a new game and an import without Relations start it at 0 again (`FactionRelations.Reset`, `SaveImport.FilterFactions`).

### 3.2 Faction rank

- The player's rank in a faction is an int at `FactionRelations` +0x10 (the faction's +0x78), 0 by default. **Verified** by code: saved as
  GAMESTATE_FACTION int `rank` (writer `FUN_1406b37b0`, reader `FUN_14003c2ea` / `FUN_1406b4dc0`; key string at 0x141700eb8), present on
  every non-player faction (102 per save in two saves).
- Read by DC_FACTION_RANK (10) and raised by DA_INCREASE_FACTION_RANK (35) of the **speaker's** faction ([dialogue](dialogue.md#effects)).
- **Verified** (probe of the merged data): only the Shinobi Thieves use it. Joining (`*You clasp hands* Welcome /BROTHER/...`) pays 10,000
  (DA 8), raises the rank to at most 1 (DA 35 val0 1) and relations +100 (DA 4); rank 0 lines turn the player away ("Talk to the boss",
  "I don't know you"), rank 1 lines open the shop and smuggling talk, and rank > 0 the free plastic surgeon.
- The FACTION loader (`Faction::setup` `FUN_1407fe270`) reads strings `rank0`, `rank1`, ... while the key exists into `Faction::ranks` (+0x18), **Verified**: United Cities 8
  (Foreigner .. General), Holy Nation 6, Shinobi Thieves 4; no reader of the titles exists (display data, **Observed**). `num ranks`, `num negative ranks` and `negative rank0`..`5`
  are not strings in the exe: never read.
- The Shinobi Thieves are FACTION `14491-rebirth.mod` (**Verified**, `meitou-tools record "Shinobi Thieves"`: defined by gamedata.base, ranks `rank0` Nobody,
  `rank1` Genin, `rank2` Chunin, `rank3` Jonin).
- Meitou: `FactionRelations.Rank` / `RaiseRank`, loaded from and written to `rank`. In a world of clans each clan has its own rank (`RankOf` /
  `RaiseRankOf`, saved with the clan): DC_FACTION_RANK and DA_INCREASE_FACTION_RANK use the conversation's human faction's (`PlayerSide`; **Engine**).
  The Meitou Faction tab's Information shows "Thieves Guild: Member" while the viewer's faction's rank there is above 0
  (`PopulationData.ThievesGuildMember`; a replica gets it with the `FactionInfo` answer).

### 3.3 Thresholds (**Verified**: -30 and 50 appear in the predicate functions, in the threshold-message function `FUN_1406b28f0` and in the declare-war gate `FUN_1406b3000`; re-read independently)

| Predicate | Rule | Where |
| --- | --- | --- |
| hostile(A -> B) | B != A and relation(A -> B) <= -30 (default value when no entry) | `FUN_1406b25d0`, `FUN_1406b26d0` (identical bodies); called by `FUN_14092c5e0` (town choice) and `FUN_1409a7e00` (world state) |
| "default-hostile faction" | the faction's own table default (+0x60) is **strictly below** -30 (**Observed**) | inline in `FUN_1404374d0` (target choice, together with fundamental type 0 or 8) and in `FUN_14092c5e0` (combined with `ally()`); this is not the pair relation |
| ally(A -> B) | B == A, or allied flag, or relation >= 50 | `FUN_1406b2630` |
| coexists(A -> B) | B == A or coexistence flag; reads only A's own table, so it is directional (**Verified**, body). Read by the attack-on-sight finder `FUN_14059f3a0` (looker -> target) and ATTACK_ENEMIES_AND_NEUTRALS `FUN_14059f720`; Meitou `AggroSystem.AttacksOnSight` / `IsNeutral`. Systems with no looker use the symmetric `AggroSystem.IsEnemy` (engine choice) | `FUN_1406b23c0` |
| value as a fraction | relation x 0.01 (and its negative) | `FUN_1406b2460`, `FUN_1406b24c0` |

### 3.4 Changing relations (**Observed**; the event table cross-checked with the dialogue action numbers)

Vtables: `FactionRelations::vftable` 0x14171a958, `PlayerFactionRelations::vftable` 0x14171aa18 (slots 0/1 save/load, 10 the entry lookup).
The player's table has **empty** slots 2 to 5 (`FUN_140812e40`..`e70` return at once): no event or direct add ever changes the player's own
row; slots 6 to 9 are shared. Each slot works on the calling faction's entry about faction B; when B is the player's faction, slots 5, 7 and 8
post the threshold message of `FUN_1406b28f0` (section 3.3) with the calling faction's name.

| Slot | Function | Effect |
| ---: | --- | --- |
| 3 | `FUN_1406b3190` | relation -= 35 (if > -100), clamp |
| 4 | `FUN_1406b2ea0` | relation += a x b, clamp to [-100, 100] (direct add; `DA_AFFECT_RELATIONS`, slave trading +/-4, missions, the witness's -20 of 3.5) |
| 5 | `FUN_1406b2d20` | event of kind k and amount x, see below; does nothing when B is null or the owning faction has `not real` |
| 6 | `FUN_1406b2560` | a > 0: trust += a x b, else negative trust += a x b |
| 7 | `FUN_1406b2f90` | end war: clear war flag; if relation <= -25 set it to -25 (just above hostile) |
| 8 | `FUN_1406b3000` | declare war: only if relation >= -30 (not hostile yet): log "War breaks out between {1} and {2}" (owner, B) if the flag was clear, set the flag, set relation to -35 when it is -35 or more |
| 9 | `FUN_1406b2530` | global trust (+0x18) += a, no clamp (`DA_AFFECT_REPUTATION`, called on the **speaker's** faction) |

Kind rows (the move `FUN_1406b2730`: a fall applies only while relation > floor, a rise only while relation < ceiling, then clamp to [-100, 100]):

| Kind | delta | floor | ceiling | Fired by (3.5) |
| ---: | --- | ---: | ---: | --- |
| 1 | -0.05 x | -20 | 100 | a landed blow |
| 2 | -2.5 x | -50 | 100 | a downing blow by a low-rated striker |
| 3 | -10 x | -50 | 100 | a downing blow |
| 4 | -20 x | -100 | 100 | a killing blow (with 2 or 3) |
| 5 | -20 x | -75 | 100 | a death with a known killer |
| 8 | +0.15 x x dt | -100 | +5 | first aid to an unconscious or leg-collapsed (crawling) member (dt = `DAT_142133794`, scaled frame time) |
| 12 | -10 x | -60 | 100 | put in a cage |
| others | none | | | the bed put-in passes 9 |

### 3.5 What fires relation changes (**Observed**, decompile)

Found by a scan of every `CALL [reg+0x28]` preceded by a constant kind, and of the vcalls through `Faction+0x78`; only these call slot 5.
Every event is the **victim's** faction's table about the **doer's** faction, for any two factions (NPC fights included), with amount
**x = w x victim `faction importance`** (`FUN_140796020`; `Character+0x41c`, CHARACTER float read by `FUN_14062b210`; **Verified** by probe:
all 639 merged base CHARACTER records have it, 102 are 0, 371 are 1, uniques up to 100). w = 1 when the town the victim stands in
(status `+0x88`) is its own one (ownership object `+0x30`), 0.6 when that town's faction is `ally()` of the victim's (same faction
included), else 0.025 (outside every town too). The town may be a nest or a player outpost: `FUN_140796020` tests no type, and
`FUN_1405a51e0` writes either there ([status town](carry-loot.md#the-status-town)). Meitou: `FactionDeeds.Weight`.

| Deed | Where | Events |
| --- | --- | --- |
| melee blow lands | `FUN_1404394f0` (Character slot 62) via `FUN_140999f00` | kind 1 when the striker's status float `+0xac` (its current goal's intended aggression, below) > 0.1 (and the victim's combat byte `+0x130` clear); after the damage, if the victim is unconscious or dead (`+0x5b9`/`+0x5bc`): kind 2 if striker `+0xac` <= 0.15 else 3, plus kind 4 if dead. Every later blow on a downed body repeats it |
| bolt lands | `FUN_140439c90` via `FUN_140999d50` | as melee, thresholds 0.1; with no shooter nothing; a bolt whose flag (param 4, read as "aimed") is clear gives no kind 1 and kind 2 |
| death | `FUN_1407a6200` (sets `+0x5bc`; called by the medical update `FUN_140652000` for bleeding out, a head or body part gone and hunger, and by the butchering) | kind 5 against the character recorded in the dead one's handle at `+0x2c0`, the last whose melee blow left it down, whatever it died of (**Verified**), and squad tag 9. Meitou: `FactionDeeds.Blow` for a killing blow (its striker), `CombatSystem.Died` for any other death |
| caging | `Task_PutInSomething` `FUN_140358670`, after the bounty claim | kind = task `+0x7c`: 12 for the cage task, 9 (no row) for the bed (factory `FUN_14032ebd0`) against the putter's faction |
| first aid | `FUN_140649a00`, `FUN_14064d800` | kind 8 to the medic's faction when the patient's medical `+0x161` (unconscious) or `+0x160` (a leg-collapse part down, `FUN_140649320`; **Verified**) is set; by `FUN_14064d800` on every update with no wound record open and the bleeding (`+0x78`) under its limit, by `FUN_140649a00` only on an update that leaves no part of the kit's kind short of full. Meitou: `Unconscious` or `Crawling`, not dead |
| ally witness | `FUN_140854d10` | a witness that regards the suspect as friendly (vfunc `0x3f0`) and sees it wrong its own faction: slot 4, -20 (skipped when the witness platoon's `+0x210` object has `+0xa8`); for every crime code but 2, 10, 11, 14, 16; repeats on each witness pass |
| missions | `MissionClass` vfuncs `FUN_14039f580` / `FUN_14039f660` | trust (slot 6) and a direct add (slot 4) of the mission giver's faction about the player. **Dead in 1.0.68** (**Verified**): the only maker `FUN_14039f4b0` is reached only by an uncalled thunk, so the mission list is always empty and these never apply |
| dialogue | `FUN_140680560` | DA 4 slot 4, DA 5 slot 9, DA 13 slot 8, DA 14 slot 7, always the **speaker's** faction about the target's ([dialogue](dialogue.md#effects)) |

- No other caller of slot 7 or 8 was found: wars start and end only by dialogue (`FactionWarMgr` campaigns do not call them).
- A campaign changes how others treat its members only through its phase: attack on sight (16) skips a member of a campaign in phase 0, and the leave-alone test of every
  target score spares a non-hostile one ([ai-tasks](ai-tasks.md#combat-goals)); they are sensed like anyone. Diplomats (NPC class 5) are sensed NEUTRAL by enemies inside their faction's
  `biomes` (by the player's side anywhere) and assaulting them there is code 9 ([perception](perception.md#sense-tags-who-is-an-enemy), [economy](economy.md)); **Verified** by disassembly of `FUN_140796240`.
- Kind 8 is not a drift: nothing moves relations back over time.
- Status `+0xac` (Character slot 61 `FUN_140598b90` returns it) is the intended aggression of the striker's current goal (**Verified**: the state broadcast `FUN_14050ed60` copies TaskData `+0x24` of the AI's goal `+0x1c0`,
  0 without one or while the status byte `+0x41` is set; the rows hold only 1, 0.5, 0 and negatives, [ai-tasks](ai-tasks.md#combat-goals)). So a striker on an attack goal (16, 21, 144, an order's 61) costs kind 1 per blow and kind 3 per downing; one on 34, a protect goal
  (15, 143, 288), Self preservation (32) or Attack Target (5) costs no kind 1 and kind 2 per downing. Meitou: `FactionDeeds.Rating` (the mind's goal in a fight its AI started, else the fight's row; a defence, row 13, rates 0 as the
  32 or protect goal the original plans it under).
- `FUN_140673a20(self, other, tag)` (not a witness function) sets a long-term tag (`CharacterPerceptionTags_LongTerm`, read by DC 23) in
  `self`'s squad memory (`platoon+0x98`, `FUN_140673930`, time-stamped): 1 MY_INTRUDER (trespass), 5 MY_CAPTOR (cage), 7 / 8 (see the squad
  defeat below), 9 KILLED_MY_FRIEND (death). Meitou keeps the memory ([dialogue](dialogue.md#squad-memory)) and writes 5 for cagings and
  arrests, 9 for killing blows (`FactionDeeds.Remember`) and 7 / 8 at a squad defeat; trespass (1) is not written.
- **Squad defeat** (**Verified**, 1.0.68 decompile of the melee hit `FUN_1404394f0`): after a landed blow (with a striker) that leaves the
  victim KO'd (`+0x5b9`) or dead (`+0x5bc`), when `FUN_140793160(victim's platoon, 0)` finds no member both not down and upright
  ([carry-loot](carry-loot.md), slave escape), in order: tag 7 DEFEATED_MY_SQUAD_ONCE in the victim's squad on the striker, tag 8
  SQUAD_LOST_TO_ME_ONCE in the striker's squad on the victim, event 15 I_DEFEATED_SQUAD from the striker at the victim (`FUN_140685070` ->
  `FUN_140684990`, the only call with a literal 15), and an animal striker (vfunc `0x248`) posts `VO_Creature_Victory` (the string's only use). No test
  compares the two squads (nor does the tag write `FUN_140671840`, nor `FUN_140684990`), so a squadmate's blow counts; no latch, so a blow
  on one already down fires again. The bolt hit `FUN_140439c90` has none of it. Meitou: `Combat.SquadDefeat` (the event deferred a tick like
  the other combat events, `SoundKind.Victory`).

Meitou: `FactionDeeds` (blows, cagings, first aid), `CrimeSystem` (the ally witness), `PlayerRelations.DeclareWar` / `EndWar` / `Add`
(the messages); [simulation](../simulation.md#hostility-and-relations).

### 3.6 Factions met

**Observed** (decompile). The player faction's relation object (`PlayerFactionRelations`, RTTI) keeps a set of factions at +0x68; the faction tab
lists only those ([ui-screens](ui-screens.md#faction-tab)). `FUN_1407f7e90` adds one (none for null):
- When the factions are set up (`FUN_1406b40d0`, the player faction only): each faction its FACTION `relations` list names (base data: Dust Bandits
  alone, **Observed** by a probe of the merged data).
- On a new game (`FUN_140872e00`): each faction of the start-off's `faction relations`.
- A town or nest explored (`FUN_14092f6b0`, [map](ui-screens.md#map)): its owner.
- A player-faction character's sense update (`FUN_14085a8d0` → `FUN_14085a070` → `FUN_1408593d0`): the faction of everyone
  [gathered](perception.md#summary) but itself and of those its squad saw or noticed lately (`FUN_140860900`), seen or not. Characters sensed before
  are reassessed too, at any distance, with the faction they had when last seen or heard (`FUN_1408580d0`). Noticing someone (`FUN_140858f40`) makes
  it sensed: whom the character attacks (`FUN_1405cb0a0`); whoever shoots at it, at each shot (`FUN_14043a730` → `FUN_140999d50`; aiming alone does
  not, `FUN_1404371f0`), and on a hit by a bolt meant for it (`FUN_1404380e0`) while it is not fighting (`FUN_140439c90`); a melee attacker as it
  starts an attack on it (`FUN_1402b4570`), or as it makes it its target if, for a player-faction character, the two are on one floor, in the same
  building or both outside, with a line of sight (`FUN_140665580`, `FUN_140665650`; both `FUN_140999f00` via `FUN_1405c9290`); the attacker it picks
  to fight for itself or someone it senses (`FUN_14099c3b0`, below); the target of some of its dialogue actions (`FUN_140680560`); a failed
  knocker-out or kidnapper (`FUN_14034cd80`, `FUN_14034ffa0`, `FUN_1403552d0`), or a kidnapper, not its ally, that puts it down while it is
  conscious (`FUN_1405ce1e0`). That pick is the target finder of the GOAP task 13 "Attacking attackers of" (`FUN_140319a60`). The planner tries the
  task (`FUN_14051bae0`) when the character's self-preservation goal, which every character has (`FUN_140621b70`), needs the aggression towards it
  to end, when a protect goal finds an ally or squadmate in need (`FUN_14099ca10`, `FUN_14099d510`), and for goals that require it, such as
  following or guarding someone; player characters plan it without an order (`FUN_14061d350`, `FUN_1405e59b0`). The finder runs in full
  (`FUN_14060f460` → `FUN_14060f1d0`), its answer kept per task and subject until the caches are emptied at the start and end of each AI update
  (`FUN_1405112b0`). The update runs for 8 characters a frame in turn ([game loop](game-loop.md#the-character-update-budget)), never in the
  character editor; a carried or unconscious one only lets its senses fade (`FUN_140859220`; the get-up test `FUN_140598c20` fails for both), a dead
  one has no update.
- Selecting an object (`FUN_1407f7f20`, which inserts it itself, none for no owner; only when it was not selected, a building with a door as that
  door): its owner, at any distance.
- A reset (`FUN_14036cb80` → `FUN_1407fa4e0`, before every new game, load and import) empties it. A new game and a load then set the factions up and
  replace the set with the `known` list of the player's GAMESTATE_FACTION (`FUN_1409ef230` → `FUN_14036f2e0` → `FUN_1406b5190`; an id no faction has
  is dropped): on a new game the level data's, before the start-off's factions are added (none in the base game's level files, **Observed**), on a
  load the save's. Without one the setup's stay. An import replaces it only with Relations (`FUN_1409ef4e0`). Saved as that record's reference list
  `known` (`FUN_1406b3c80`, values 0).

Meitou: `PlayerState.KnownFactions`, saved as `known` in faction order after the ids the game data lacks (kept, where a load drops them: **engine
choice**). A new game starts from the `known` list of the level data's player faction state when there is one, the only field of it read
(`PopulationData.KnownAtNewGame`). `FactionsMet` (run by `PopulationSystem.MeetFactions`) runs each player character's update every 15 ticks by slot and counts a
character's current faction and the fight target while there is one; a shot at one that senses meets the shooter's at once (`CombatSystem.ShotAt`,
crossbows and turrets); inside town walls is Meitou's gate code above 0 at the character's position now, not a kept value (all **engine choice**). The sight range is
perception's R ([perception](perception.md#summary)): 500 inside town walls, else 1500 x race `vision range mult`, both x lerp(daylight, 0.5, 1) and x weather.
Not modelled: reassessing those sensed before (other than the fight target), the squad's shared list, and a shot
at one that is down (the original keeps the shooter sensed while it fades, `FUN_140859220`, and meets it if the character gets up first); the other
ways to notice someone are taken to act within the sight range the pass covers (**engine reading**). Selecting meets a faction too: `SelectCommand`
the player's, `InspectCommand` the character's, `InspectBuildingCommand` the owner of the building's first door, else of its first fixture (a
building with no fixtures is left out). A save whose `known` list is empty (older Meitou saves wrote one) loads the setup's and the owners of the towns and
camps it has explored (**engine choice**).

### 4. Squad templates

| Field | Meaning in the exe |
| --- | --- |
| `leader` (CHARACTER) | **Only the first entry**, one character (**Observed**, `FUN_140583a10`) |
| `squad` / `squad2` (CHARACTER, v0, v1) | the two member groups, see 5.1 for the counts (`squad2` is the "second half": member role 1) |
| `choosefrom list` + `num random chars` / `num random chars max` | N random characters from the list, weighted by v0 (chance, 0 counts as 100) |
| `animals` / `animals2` (ANIMAL_CHARACTER, v0, v1, v2 = age 0..100) | animal members, 5.1 |
| `slaves`, `prisoners` (SQUAD_TEMPLATE) | whole squads created recursively, 5.2 |
| `housemates` (SQUAD_TEMPLATE, min, max) | further squads spawned with this one (`FUN_14057f820`) |
| `faction` | owner faction; if absent the spawn code asks the owning town's faction, else with no town takes the first faction in load order whose `squads` or `squad default` lists the template (`FUN_1402e7d10`); when that gives nothing, or a named faction does not resolve, the faction `Wildlife` (`3943-gamedata.base`) (**Verified**, `SpawnInfoList::vfunc_0` = `FUN_1408fe6b0`; Meitou `PopulationData.SpawnFactionOf`). FACTION `squads` spawns nothing: besides that lookup only the level editor's list box (`FUN_140775340`) and the squad generator (`FUN_1402e3430`) read it, so `Medic squad`, listed only by the Medics Guild's `squads`, never appears in base data (**Verified**, the readers of the string and `gamedata_base.txt`) |
| `world state` | AND gate for the spawn: tested by the spawn-list picker `FUN_1408f7e80` and the choosefrom picker `FUN_14057fd40`, never by the squad creator `FUN_140583a10` itself (**Verified**: no `world state` read in it, so a `slaves` template's own gate is not tested; Meitou tests it at every top-level plan, not for slave squads) |
| `roaming military` | forces squad mode 2 ("roaming") even with a home town (**Verified**, `FUN_140583a10` before `FUN_1409c44b0`). The mode (1 residents, 2 roaming) only picks the town pool set the platoon is registered in (`FUN_1407ec8d0`); it still gets its home and stands in the town (67 base templates; 15 of them are in `residents`, `default resident` or `bar squads` lists, e.g. Holy Guards, Holy Army Patrol). Meitou: the town wipe reads it (no resident there, counted with the roaming living) and a save writes `sqt` 2 for such a housing squad (`SaveCapture`; nothing reads `sqt` back); the pool budgets and the regeneration pass are unchanged  |
| `dont multiply` | exempts the template from the *Squad size multiplier* setting |
| `AI packages`, `blood smell mult`, `patrol approaches towns`, `force speed` ([speed modes](pathfinding.md#force-speed)), `personality`, `dialog *`, `nest`, ... | copied onto the platoon / its characters (`FUN_14057f4c0`, `read_AI_packages_n4`; the package system is in [ai.md](ai.md#other-records-that-touch-the-ai)) |
| `building`, `building dislike`, `building designation`, `layout interior/exterior`, `public day/night`, `public beds`, `bed usage cost`, `sell home`, `building ruined`, `initial door state` | how the squad's home building is chosen and set up (resident squads) |
| `vendors`, `is trader`, `vendor money`, `vendors fill total amount`, `vendors refresh time`, `buy mult`, `buys stolen`, `buys illegal`, `special items`, `special map items`, `*artifacts base value`, `regenerates` | shop and contents (section 8 for loot; the trading economy is in [economy.md](economy.md#shops-and-transactions)) |

### Building swaps

FACTION `buildings replacements` (BUILDINGS_SWAP, type 103, 40 records): `Faction::setup` builds one swap per record (`FUN_1407fd120`): a set of `to replace` BUILDINGs and
a weighted choice of `replace with` (weight v0). `RootObjectFactory::createBuilding` asks `Faction::getBuildingReplacement` `FUN_1407f4770` (**Verified**) for buildings whose
flag `+0xa8` wants it: the first set holding the building answers nothing when `replace with` is empty (the building is not made, e.g. "no carpets"), its one entry, or a weighted pick
(a C `rand()` roll in [0, total weight], the first cumulative key above it; not seeded by anything the game saves); no set: the building itself. The flag is not a placement field:
`createBuilding` `FUN_14057cc70` reads it from the zone's content object (the zone slot `FUN_140a08ae0`, 0x168 bytes each), where `+0xa8` is `ZoneMapContent::newGameFirstTimeLoaded`
([save.md](../formats/save.md); **Observed**, the identity rests on that one offset; the decompile's `Vector3 *` here is one byte wide, as the position floats read at `+0` / `+4` / `+8` show, so `[0xa8]` is the byte at `+0xa8`), so swaps happen only while a zone's buildings are made fresh: at its first load, and in a replaced town's own zone ([town overrides](#town-overrides)). The faction asked is the town's, not the placement's (**Verified**, `FUN_14057cc70`): in a fresh zone a building that is no layout's furniture takes the faction of the town it stands in
(the nearest whose radius holds it, `FUN_140928890`) whatever `owner faction ID` its state names, unless that is a player's faction. Furniture keeps the owner of the building it furnishes, which by then is
the housed template's `faction`, else the town's (**Observed**, the furniture in two saves of the original, where Bed or Camp Bed, Stool or Sitting Box and torch posts follow that faction). Outside every
town the original asks its default town, or for a building with an `interior` the nearest town of no player; Meitou keeps the state's owner there. Meitou (`BuildingSwaps`, `BuildingSwapPass.ApplyBuildingSwaps`, run once on the level data right after it is read, `WorldObjects.Load`): the placement's owner is the faction of the town whose radius holds it (the player's faction when its state names that; outside every town the state's `owner faction ID`), read from the town's own record (a replaced town's buildings are swapped again, [town overrides](#town-overrides)); a replaced placement takes the new building's id and a skipped one is cleared, so the drawn world, the town buildings, the fixtures and the navmesh share the result. Engine choices: every placement is treated as made in a fresh zone (a zone the player has saved keeps what it was made as, which the same rolls reproduce), and the weighted pick's roll is fixed by the placement (a hash of its zone and id) instead of an unseeded `rand()` kept in the saved zone file, so a game and its reloads agree. A per-game roll kept in the save (the seed would ride CAMERA `meitou seed`, already written and restored) is not done: the swaps are applied once when the world scene loads, and the town building lists, `PopulationData` and the navmesh footprints derived from them are built once per process (`GameBoot.BootSimulation`), before any new game or save names its seed, so a per-game result needs those rebuilt per game. **Measured** (base game plus the load-order mods, 30,481 placements): 339 change or go with today's rolls, 214 of them to `2887-gamedata.base`; the placements with a weighted (several-entry) answer for some faction number about 2,500 by owner-agnostic count, so the per-game part is a few hundred placements. The derived state copies the placements at construction: `TownBuildings.Build`, `BuildingEffects`, `WorldLights`, `WorldObjects` (drawn objects per zone), `BuildingFootprints` (route obstacles), `ZoneGeometryGatherer` and `NavSystem`'s id map, `BuildingSight`, the fixtures, and the nav mesh cache's zones; a refresh in place has to patch every one and rebuild the nav zones whose buildings changed while the game runs (**Unverified plan, not done**). The furniture of a building's layouts (made by other `createBuilding` callers, with the owner of the building they furnish) goes through that owner's swaps too (`ResidentRuins.Apply` gives a home its residents' faction): `BuildingLayouts.Items(layout, placement)`, the roll fixed by the placement and the piece. The levels keep the swaps and owners (`WorldLevelData.FurnitureSwaps`) and every `BuildingLayouts` read from them calls `UseSwaps(levels)` (drawn objects, lamps, navmesh gatherer, `GameHost` fallbacks), so a piece the owner skips is neither drawn nor walled off in the navmesh (**Observed**, #345/#346: the rebirth Outpost's 10 Beds go for its robot owner).

### Loose items in buildings

**Verified** by code (`BuildingItemGroup`: constructor `FUN_1405534f0`, timer `vfunc_28` `FUN_140549e60`, spawn `FUN_140547ed0`, pick `FUN_1409540d0`, grade
`FUN_14063cea0` / `FUN_140952320`, save `vfunc_17` `FUN_1405567b0`) and a census of the merged install data and `interiors.level`:

- Interior layouts (`interiors.level` INSTANCE_COLLECTIONs) place ITEM_PLACEMENT_GROUP records like furniture: 4987 objects in the layouts of 31 associated buildings
  (15307 slots over 129 towns once the level buildings take their layouts), each with its own state (`floornum`, `respawn time`, `is inside building`, `isInsideBuilding`
  handle). The 21 groups have a vendor list's lists: `items`, `weapons`, `clothing`, `weapon manufacturers` (v0 the weight, 5..500), plus `random yaw` (true in all),
  `min respawn time` / `max respawn time` (24 / 48 in 19, 72 / 72 in 2) and `placeholder` "".
- A placed group is one item slot at its object's position and rotation, with a handle to its item and a respawn deadline in game hours (0 at start). Each update with no
  item: once the clock reaches the deadline (and the owner test below) it makes one. With an item whose handle is still a WEAPON, ARMOUR,
  ITEM, CONTAINER, NEST_ITEM, MAP_ITEM, CROSSBOW or LIMB_REPLACEMENT that is not taken: nothing. Otherwise the handle clears and the deadline becomes now + an int in
  [min, max] hours. The slot's state is the spawned object's handle type (`FUN_140547ed0`), so a BLUEPRINT (0x5a) is let go on the next update and the slot fills again at
  the deadline though the blueprint still lies there (Meitou `ItemSlots.Kept`: it lies as a loose item from the start).
- **Owner test** (`FUN_140549e60`, **Verified**): the slot spawns unless its building's owner hand (Building `+0xd0`, type at `+0xd8`) resolves to a loaded character that belongs to no squad
  (`+0x1d8` null); an unresolved owner (not loaded, none) or one with a squad spawns. The hand is written by the owner setter `FUN_140553210(building, character)` (the character's own hand,
  then its squad's leader hand when it has a squad), called when a squad is given its home building (`FUN_1407ec9e0`), when a building is created for a character (`FUN_140583a10`) and by the
  resident spawn (`FUN_1407b65b0`: the character's own owner hand, else the character); nothing else sets it. So in play the owner is a squad leader or a creating character, always in a squad, and
  the test never withholds a slot: Meitou's `ItemSlots.Step` is the same without the owner (a squadless owner needs a squad removed while its building stays, which no found path does).
- Making one: a weighted pick over the group's lists (a roll in [0, total weight) against running sums); a WEAPON pick takes a manufacturer from `weapon manufacturers`
  and the weapon is made by it (**Verified**, `FUN_1409540d0` / `FUN_140580750`): with no manufacturer no item is made and the slot stays empty (tried again next update); a model from its `weapon models` (v1 weight) whose v0 is the level, and a manufacturer with no model or a level-0 model is replaced by manufacturer `1057-gamedata.base` with model `1058-gamedata.base` (level from the 1057 entry for 1058, plus the 1057 `overall level`; shops use the same factory). Every item gets the quality of a weighted grade (0..5 -> 5, 20, 40, 60, 80, 95); the grade weights come from the item list's faction (**Verified**, `FUN_140954c80` builds, `FUN_14063cea0` draws: its `armors 0..5` chances above 0 only, a faction with none gives grade 0, no faction 50 / 80 / 25 / 5 for 0..3; one grade is taken with no draw, one list entry too; Meitou `ShopFiller.Grade`, `ItemSlots.Roll`). Handle-serial draws of the item factory are not reproduced (item rolls use Meitou's own stream).
  The item is put at the slot (`vfunc 0x2d0`), and `FUN_140547ed0` (`0x140547f46..0x140547fa6`, **Verified** by disassembly and vanilla saves)
  resolves the building (`+0xc8`), checks its residents handle (`+0xd0`) for type 1 (`CHARACTER`) or `0x22` (`PLATOON`), resolves its squad
  leader (`0x14000afd8`) and sets the item's owner (`vfunc 0x2b0`) to the leader's handle; when nobody lives in the building
  (a null residents handle or an empty platoon, e.g. unoccupied for-sale houses in The Hub), `setOwner` is skipped and the loose item stays ownerless
  (matching containers' `Item::notifyTheftFrom`). Meitou (`ItemSlots.ItemOwner`) mirrors this via `CrimeSystem.ResidentMark`. A picked BLUEPRINT or MAP_ITEM record is also taken out of the group's pool (`FUN_140969100` from `FUN_1409540d0`), the session's shared table for the group and owner faction, which the slot keeps ([list cache](economy.md#building-shops-observed-decompile); Meitou `ItemSlots`, `VendorTables`).
- The faction's weighted grade (5/20/40/60/80/95, `FUN_140952320`) is the 6th argument of the item factory for every pick but a WEAPON (**Verified**): it becomes the level of ARMOUR, CROSSBOW and LIMB_REPLACEMENT.
- Saved per group (in its generated interior): `base data sid`, `floornum`, `isInsideBuilding` handle, `is inside building`, `respawn time`, then its item
  ([layout](../formats/save.md#zone-files)). **Observed** (1.0.65 live, a town loaded, its houses entered, saved and loaded again):
  - A group fills when a player's character is inside its house: 0 of 431 after the load, all 24 of a shop within 3 s of entering it. An unfilled one is saved with
    `respawn time` 0 and no item.
  - A filled one keeps its item in its own record; the item is in no `1-itemlist`, and lies in the same place after a load, once.
  - An item taken leaves `respawn time` at the absolute hour the next one comes (34.78 taken, 77.77 saved), and the place stays empty after a load. An item a character
    drops in the house is an entry of `1-itemlist`.
  - Items listed in `1-itemlist` at a group's place do not count as its item: the group fills beside them.

Meitou: [ground items](../simulation.md#items-and-eating).

### Town residents

**Placement order** (**Verified**, `FUN_14057f820`:86-103, `FUN_140583a10`:413-420, `FUN_1409fcd20`:197-205): the platoon point of a resident squad is a random free node of its building tried in the order type 0 shopkeeper, 2 guard post, 1 general, else the building origin (Meitou `PopulationHomes.SpotIn`); each member is placed apart at a random general node, else a shopkeeper node, else the platoon point (Meitou `MemberSpot`, one draw per member). A platoon made again or for the first time from a save (`FUN_1404ffad0`, platoon +0x114 set or +0x118 = 1) goes through the same factory with the platoon's own position and its home building (the Ownerships' home hand, `+0x38`), so with a home it stands at such a node, else at that position (**Verified**, both decompiled; Meitou `PopulationHomes.AtHome`). A bar squad asks the town's node map for a random node and, when none comes back, uses the town's own position with no offset (Meitou: a node of one of its bars, else the town's position).

**Building owner after populate** (**Verified**, `FUN_1409370d0`:35-75, `FUN_140557950` owner setter, `FUN_14092e4b0` → `FUN_140552140`:23; and against a save of the original, `meitou-tools probe <save> owners`: the rule gives the saved owner of all its 3244 town buildings): the town resident driver gives the town's faction (Town slot 0x58) to every building of the town whose current owner is not the player's (faction +0x250 == 0); housing then gives each home the faction its residents template's `faction` names, the town's when it names none ([layouts](#town-residents)), and the setter hands it to the building's doors and interior furniture. So whatever faction the level data names, a home of another faction's residents is theirs and every other non-player building the town's: Sho-Battai's Slave Shop, whose level state names the Tech Hunters, is the Slave Traders', its General Shop the Traders Guild's. The player's own keep theirs, a saved owner still overrides afterwards, and a save holds the live owner. Meitou: `PopulationData.LevelOwnerOf` (fixtures, seats and item slots, the table finder), saved by `FixtureRegistry.WriteOwners`; a saved owner that is the level state's own string and not the player's is not believed (`FixtureRegistry.SavedOwner`: Meitou's saves up to 0.22.2 kept the level's string, and the rule then gives what the original would have saved). A table of a building whose faction is hostile to the squad's (relation at most -30, `FUN_1408ca670` / `FUN_1406b26d0`) is skipped by the bar table finder (`AiSystem.PickTable`; **Verified**, the filter's other parts are not decoded).

**Observed** (kenshi-named dump) unless marked; Meitou: `PopulationHomes.cs`.

- **Table** (`FUN_140935d10`, `FUN_140936e60`): the faction's `residents` then the town's; with `residents override` the
  town's only. A template already listed is skipped (first wins). Per entry: v0 = count, v1 = priority (100 counts as 0,
  outside 0..5 an error box). `default resident`: the town's, else (no override) the faction's. `bar squads`: the
  faction's (TownType 2 only, no override) then the town's; with override the town's only. **Verified**: a town whose
  faction object is null (no `faction` reference, or one that matches no FACTION: `FUN_1409fe7a0` sets it only when it
  resolves, the base constructor leaves it null) builds nothing: `FUN_140936e60` returns before the table, the default
  resident and the built flag (`residents override` is read only after that). The bar squads come from the same table
  (`FUN_1409fcd20` calls it first and loops over its entry count), so they are empty too. Base data: 4 of the 22 faction-less TOWN
  records have residents (housecamp raider variants, Skinhouse overrides); they get none. Meitou: the helpers in `PopulationSystem.Build.cs`.
- **When**: at zone populate (`FUN_140a0e760`) per non-player town, the zone's buildings sorted by handle serial, a signed int, lowest first
  (**Verified**, comparator `0x140a089d0`: hand +0x18, the field `FUN_1400d1c20` fills from `rand()`).
- **Candidates**: buildings of the town ([membership](../formats/zones.md#town-membership)) with an `interior` reference, not player-owned, holding no residents template
  or the default one (**Verified**, `FUN_14092e870`: so a home of an entry whose template is also the default resident is taken again by a
  later entry, and the first entry's squad is lost: Holy Farm's `farm village residential`, priority 1, loses its L-House to the priority 0
  `holy materials storage`); walls (`links together`, a vfunc override) never, gates (`is wall gate`) only for entries naming
  `building`s. Level data agrees: 1946 walls, none with a resident. Player-owned is ownership now: a house the player bought
  houses nobody, and its squads moved out when it was bought ([purchase](ui-screens.md#selected-building)).
- **Driver** (`FUN_1409370d0`): re-owns the buildings to the town's faction; priority 5 down to 0, each entry with count
  left gets one building per pass, passes repeat while one placed and has more. An entry with no building left makes
  no more squads (Stack: civilians v0 9, 2 made), so a camp in the open has none of its faction's `residents`, only its bar squads (**Observed** in an
  original save: `Exile Camp`, whose faction lists 7 `Band of bones squad`, has none of them; Meitou houses none there either, `PopulationData.HasTownBuildings`). A squad counts only when the housing succeeds (**Verified**): a chosen building that refuses
  (a gate not offering the template's `layout interior`, which the chooser does not test for gates) stays free, is chosen again, and the entry
  houses nobody more. Then every free building whose interiors take the default resident's
  `layout interior` gets it (`FUN_14092e4b0`).
  **Verified** (base data under these rules; the original 1.0.65 in a new game, KenshiHarness): the Grid's Workshop Complex (rebirth) has three
  Metal Warehouses, `workshop empty` v0 2 and no default resident, so the highest-serial one, `15.47:4-rebirth-INGAME` at the map marker, keeps
  its level state's empty interior and stands bare while `15.47:2` is furnished (#730).
  **Verified** (the original 1.0.65, a new game's first visit, KenshiHarness; Meitou's boot housing gives the same): the east Fishing Village
  (zone 55.31) houses only two `deadcat fish shop` Small Shacks and the `Deadcat big bar` Old Storm House; none of its buildings offers
  `Residential`, so `deadcat civilian` (v0 7, also its default resident) houses nobody and the village has no civilians or guards (#1992).
- **Layouts** (**Verified**, decompile): housing (`FUN_14092e4b0`, called only by the driver, → `FUN_140552140`, called only by it) re-owns the home
  to the template's `faction` (else the town's), clears its interior and exterior objects, sets the interior layout name (LayoutInterior vfunc 12
  `FUN_14054c420`, a name only) to the template's `layout interior` and the exterior one to `layout exterior`, empty ones included, whatever the level
  state said, and reloads the exterior; ruins are not exempt. The interior loads its layout when the squad is made (`FUN_14057f820` → `FUN_1405621e0`)
  or when it is next loaded; an empty name loads nothing (`Layout::loadLayout` `FUN_1405512a0`; **Observed**, rebirth: template `lost armoury` names none, so the Lost Armoury's Outpost s-II at
  -57215, -136537 stands bare, without containers for its gear artifacts, #346), nor does a name the building has no layout for
  (logged), nor any layout of a player-owned building that is not a wall (the name is cleared). With `layout interior` set, a building that does not
  offer it is not housed (`FUN_14055ad40`, before anything changes). A non-empty interior name also becomes the building's display name, then the
  template's `building name` when it has one. Each home has one template (the chooser skips buildings holding another), so the last housing wins:
  the default resident pass only takes buildings with none. A building housed by nobody keeps the level state's names, except that a candidate whose
  level state names a `squad template` is vacated: no template, both layout names empty, nothing furnished, and its building record's name (**Observed**,
  two unmodded saves: World's End's L-House `26.13:748-`, Mud Town's Swamp Dome `22.40:2-` and Trader's Edge's Bughouse `42.22:3119-`,
  level-named bars and a noble house; Black Scratch's Y-House `50.32:7-`, level-named Ranger Shop, stands empty as `Y-House` in a reporter's video of the original, #922;
  base data has 16 such buildings). **Observed**, five saves (level buildings of the saved zones): the saved interior name equals the saved `squad template`'s
  `layout interior` for 318 of 324 standing homes in one of them, and the level
  state's for 590 of 592 buildings with no template (the other 2 are that save's vacated L-House and Swamp Dome). The 6 that differ are [homes saved under a housemate's template](#whose-template-a-home-carries). Meitou's housing (base data) changes 223 homes' interior name, clears 21, names 156 the level state
  leaves empty (among them every Ash Dome, Cat-Lon's Exile and Ashland Domes I..IV, and the Ancient Tech Lab at zone 2.46: templates `Throne`, `lab`,
  `Lab no.2`); exteriors: 86 replaced, 50 cleared, 67 named.
- **Chooser** (`FUN_14092e870`, **Verified**): a template with `layout interior` needs a building offering it (own layouts or
  `shares interiors with`; gates exempt); without one, an entry naming buildings takes only those. Weight 1, x 0.4 when
  `layout exterior` is not offered, x 10 named in `building`, x 0.05 in `building dislike`; highest wins, first on a tie.
  Offered, names compared exactly (case matters: Barracks UC's exterior `banners` matches no `Banners` layout): an interior by an interior layout
  record of that name whose `associated building` is the building or one it shares interiors with (`FUN_14055ad40`); an exterior by an
  `interiors.level` record with the string id `EXT-<building id>-<name>` for one of those buildings (`FUN_14055b330`, which reads neither the
  record's name nor `is exterior`). The loader finds a layout by string id too (`Layout::loadLayout` `FUN_1405512a0`, the id from vfunc 14:
  exterior `FUN_14054c080` `EXT-<building id>-<name>`, interior `FUN_14054bda0` `<building id>-<name>`, each falling back to the buildings in
  `shares interiors with`, vfunc 15), so the interior test (by name) and the loader (by id) can disagree; base data: they agree for all 907
  named level-data interiors after housing, while 26 of 336 named exteriors find no record and show nothing: Outpost s-III `Banners` x12
  (`banners`), Watchtower `Barracks` x4, Longhouse `Banners` x3 and `banners`, Outpost s-IV `Banners` x2 and `banners`, Y-House `banners`,
  L-House `Trade Sign`, Bughouse `Barracks` (`EXT-3793-TwoStorey.mod-Barracks` is the Old Storm House's by id). A found exterior can hold no
  sign: Old Storm House `Slave Sign` (x7, Bark's slave shop among them) has only shopkeeper and guard nodes (**Verified**: the record's 10
  objects, base data; the original shows no sign on that slave shop from any side nor under Alt, harness on #1701's save). Meitou:
  `BuildingLayouts.Names` for housing, `BuildingLayouts.Find` for loading (exteriors by id; interiors by name and `associated building`).
- **Verified** by counting `Bar` furnishings in the base game's `interiors.level` with `BuildingLayouts`. The L-House, Stephouse and
  Snailhouse have 24, 24 and 28 stools and 7, 6 and 11 benches respectively. The Storm House has 9 stools and 2 benches.
  The three larger models' `Bar Sign` exteriors read 0 for `is bar`. The bar squads (e.g. `40560-rebirth.mod` and
  `44856-rebirth.mod`) carry building designation 3.
- <a id="whose-template-a-home-carries"></a>**Whose template a home carries**: a building keeps one residents handle (+0xd0) and one squad
  template (+0xf0), and `FUN_140553210(building, platoon)` overwrites both with the platoon's (the building designation only while the building
  has none). A home whose template has `housemates` is the home of several platoons, so it carries the template of whichever called last.
  - **When** (**Verified**): housing makes each platoon unloaded and sets its home (`FUN_14057f4c0` -> home setter `FUN_1407ec9e0`), housemates
    first, so the home's own template is on the building. A platoon's members are made later, at its activation (`FUN_1404ffad0`, flag +0x114)
    and again whenever it is remade (the [remake mark](#off-screen-world), `regenerates`), by the squad factory `FUN_140583a10`, which calls
    `FUN_140553210` each time: the last platoon of the home to be made or remade leaves its template on the building. A load restores the pair:
    the state reader takes the `residents` handle, and the system message queue binds platoons to their buildings again (`FUN_1407b65b0`, case 1,
    which also calls `FUN_140553210`).
  - **Observed**unmodded saves: `squad template` equals `residents template` in every building state and is set exactly on the states with a
    `residents` handle (one 18518 states, 381 set; another 21320, 421). Of the first's 32 homes with platoons of several templates, 26 carry their own
    template and 6 a housemate's (`ninja guards` in two World's End `Adventurer Waystation Bar`s, `lost armoury security` x2, `hive soldiers`,
    `Tech Hunter Guards small`): all guard squads.
  - **Read by** (**Verified**): the squads made for a building (`FUN_14057f820`), the chooser's free test, and
    [For sale](ui-screens.md#selected-building) (`FUN_14029c500`: the template's `sell home`).
  - Meitou: `FixtureRegistry.ResidentsTemplate`: the boot's housing (`ResidentRuins.Apply` writes it into the level state as `residents template`
    and `squad template`, and empties both for a town building nobody is housed in, since the original drops the level state's; `Vacate` clears a vacated candidate's layouts and name), a loaded save's
    state, a town override's housing, then the template of each squad made from its template with that home (`StampResidents`: a remade squad
    `PopulationSystem.Regenerate`, a save's never-made one `MakeUnmade`). A save writes it under both keys and names the platoon of that template as
    `residents` (`WriteResidents`, `SaveCapture.NameResidents`). A new game's squads are all made at once, housemates first, so every home starts
    with its own template. What fills a home's containers (the loot and unique respawn, a boss's return, the vendor respawn; all Meitou only)
    asks for the home's own template instead, `FixtureRegistry.HomeTemplate`: the carried one, or for a housemate's the resident template of the
    town that lists it in `housemates` (engine rule). Dust King Tower is such a home: `dust bandit HQ` holds its vendor lists, its housemates
    `Dust Tower Guards` none.
- **Squads** (`FUN_14057f820`): `housemates` (v0, or Rand(v0, v1) when v1 > 0) first, then the squad. All of them are made in one faction: the
  home template's `faction`, else the building's owner (the town's), so a housemate's own `faction` is never read (**Observed**, decompile: the
  faction is resolved once and every platoon is made by that faction's `FUN_1407f42f0`). UWE's faction-less `Theives Guild Plastic Surgeon` and
  `Theives Guild recruit` housemates of the `Thieves Guild` are therefore Shinobi Thieves (#1433; Meitou `PopulationSystem.HouseResidents`). Platoon point: a
  random free node of NodeType 0 (SHOPKEEPER), else 2 (GUARD_POST), else 1 (GENERAL), else the building. Characters
  (`FUN_140583a10`): a GENERAL node, else SHOPKEEPER, at node + (0, 10, 0), else the platoon point. The squad's home is the building.
- **Bar squads** (`FUN_1409fcd20`, **Verified** by decompile and constants): n = v0 > 2 ? (int)(v1 x 0.5 x 0.0099999998 x v0): 0 (the second factor is the double nearest the
  float 0.01, so v1 100, v0 4 gives 1, not 2), then +1 per Rand(0, 100) <= v1, stopping
  at the first failure, at most v0. Each at a random node of the town's node map (`FUN_14038b000`), else the town
  position; no home. That map (NodeList +0x50) is filled by `FUN_14038b650` with nodes the game creates itself next to objects
  (record `1186-gamedata.base`, "Node Guardpost", node type 2). **Verified** (`FUN_14038b650`, called from the door's point update `FUN_14029cc90`): the objects are door buildings; the node is put just outside the door (the door point `+0x3bc` pushed out along `+0x3bc - +0x3c8`, as state 126, [locks](locks.md)), and skipped when an existing node of that list lies within a small distance (`DAT_14167c308`). `FUN_14038b000` picks uniformly among the town's nodes. **Node pair per door** (**Verified**, `FUN_14038b650` disassembly and its constants): the outer point (door point `+0x3bc` + 1.1 x (`+0x3bc` - `+0x3c8`), 48 from the leaf) is shifted 19 along cross(way through, up) and 19 the other way, one node each (the second, opposite node is made unconditionally), each on the first hit of its own ray down from 10,100 above (`FUN_1409b3e10`, mask `0x204`; the point's Y - 10 the function sets first is overwritten); nothing is made when a node of the list lies within 1.0 (3D) of the first position. A gate's door makes four posts in the gate's own list instead, not in this map ([gate posts](ai-tasks.md#town-goals)). The sign of the side axis (the `DAT_142248210` constant read as up) is **Observed**. Meitou (`TownGuardNodes`, door spots from `IDoorGate`, gates left out): the nodes in building order, doors by index; the original's order is that of the doors' first point update, not reproducible. A bar squad always takes a node of that map (**Verified**: `FUN_1409fcd20` never reads a bar's own nodes), else the town's position; Meitou does the same.
- **New game vs level data**: level-data building states carry `residents template` / `squad template`, but the state reader `FUN_140552b70`
  looks the `residents template` up only when the string is empty (**Verified**, disassembly `0x14055312d`: `cmp [node+0x38], 0; jne` past the
  lookup), so a level building starts with none and every town is housed afresh from its table. The outcome is the same in every new game: a
  level building's handle serial is its level state's `handleS` (**Verified**: all 412 / 473 level buildings of two saves carry
  it), and the rules here over the buildings in that order give the saved `residents template` of every home of the unmodded saves: 380
  of 380, 420 of 420, 360 of 360 and 38 of 38 (a home saved under its housemate's template counted as its own, see
  Layouts); the level data's own names match 232 / 248 / 221 / 38. Destroyed buildings stay candidates (the Hub's ruins house squatters).
- **Meitou**: `ResidentHomes.Assign` takes the buildings in that serial order (ties and stateless buildings by key), so the boot can lay out the
  [ruins the homes make](buildings-production.md#ruined-by-residents) and name the homes' layouts, display `name` and `squad template` as above (`ResidentRuins.Apply`, before anything reads the
  levels: renderer, lamps, effects, navmesh and `NavmeshTool`, homes). Later changes lay a
  building out afresh (`TownBuildings.Relay`, `FixtureRegistry.Layouts.cs`): its beds, nodes, fixtures and item slots come from the new names, which its
  placement carries to the renderer, navmesh overlay, lamps, effects and indoor sight, and a save writes into the state of a building with an interior
  (**Verified**, decompile: the original's state save `FUN_1405547f0` writes them from the interior object, ruin or not; a building without one has none). A ruin that
  stands again is laid out standing from the names it has then (`TownBuildings.Stand`, [ruins](buildings-production.md#ruined-by-residents)). A town override's own zone
  (not the player's buildings) takes the replacement's housing: a home its template's layouts, `name` and `squad template`, any other building its level files' (as the original reads
  the zone back from them); its other zones keep theirs (**Observed** headless: Stoat's half-destroyed override relays 15 of its zone's 219
  buildings, whose fixtures and item slots then match a fresh registration). A loaded save's building states name the layouts the original furnished them with, so they win
  ([zone files](../formats/save.md#zone-files)), as do their `name` and `squad template` for the selected-building panel. Not followed: sound emitters (laid out once from the boot's names); bar squads
  stand in the town's bars and take the nearest bar as home (their templates, e.g. `Bar thugs`, have designation 0, **Verified** in the data), an engine-chosen home that is no assignment: it leaves the bar's [building record](locks.md#building-record) alone; a loaded town keeps its saved squads, homes and bar squads and rolls no new bar squads.
- **Squad factory sections** (`FUN_140583a10` = `RootObjectFactory::createRandomSquad`, **Verified**, whole function read 2026-11; the platoon itself is made by `FUN_14057f4c0` / `FUN_1407f4420`):
  1. No lists at all (`leader`, `squad`, `squad2`, `animals`, `animals2`, `choosefrom list` all empty): no platoon content; with a home building and `vendors` (or the building designation's lists) or `special items` / `special map items`
     the building filler `FUN_14095b210` stocks the home once (specials on) and the home's template is stored, then it returns null. Meitou `TradeSystem.StockEmptyHome` (26 base templates: lost libraries, ghost bar, Flotsam safehouse).
  2. `roaming military` forces mode 2; `dont multiply` makes the size multiplier 1; the platoon gets its home and, with a home building, the member origin moves to a GENERAL else SHOPKEEPER node + (0, 10, 0).
  3. `leader` (first entry only; a missing record is logged, no member and the index stays 0), then `num random chars` (between min and max when min < max) picks through `FUN_14057fd40`; the first member made with no leader yet is role 2, later ones 0.
  4. `squad` (role 0), `squad2` (role 1), `animals` (age = roll x `animal age random` - 0.1 + v2 / 100, at least 0; the first with no leader yet is role 2, else 0), `animals2` (role 1, spacing 5); counts: v0, or a roll in [v0, v1] when 0 < v1 != 100, times the multiplier, at least 1 when above 0.
     **Leader** (**Observed**): the platoon's leader is its first member made, whatever these role writes say: `ActivePlatoon::addActiveObject` (`FUN_140797240`) calls the leader setter `FUN_1407917a0` when the member count becomes 1, and the save's `is leader` is that leader slot (`Character::serialise` `FUN_1406280a0`, platoon `+0xa0`). Four vanilla saves, templates with no `leader` or `choosefrom list` but `squad2` or `animals`: a `squad` member leads in all 43 platoons that still have one (`farm shop UC`: the Shop Guard, not its Garru; the 44th has only its Bonedog left), an animal in the 61 animal-only ones. Meitou `SquadFactory.Plan`: the first animal leads only as the first member; otherwise a squad with no leader-role member takes its first non-animal (`SquadRegistry.Successor`).
  5. `slaves`: runs on every template spawn, each a platoon of its own (the slave template's `faction`, else the owner's), inheriting the owner's `persistent` (`+0x115`) with `canref` (`+0xd8`) cleared and `sqt` 1 (unless the slave template's `roaming military` sets `sqt` 2), its squad made recursively, every member role 4, owned by the squad; `prisoners`: only with a home, into free cages, `canref` cleared and `sqt` 2 (**Verified** `FUN_140583a10`).
  6. Tail: a non-player owner with vendor lists or specials and a home but no member made stocks the home like section 1; with members (or no home) `FUN_1404ff5e0(squad, 1)` fills the squad's own or home stock ([shops](economy.md#building-shops-observed-decompile)).
  Meitou: `SquadFactory.Plan` (3, 4), `PopulationSystem.MakePrisoners` / `MakeSlaves` / `MakeSlavesForPlatoon` / `MakeSlavesWild` (5), `TradeSystem` (1, 6).
- **Squad factory callers** (the template is its seventh argument; **Verified** unless marked): `FUN_1409c5040` (a campaign's unique leader: a typed
  SQUAD_TEMPLATE lookup, `FUN_1406c0120`, for a template whose `leader` lists it); `FUN_1409fcd20` (town spawns: the Town +0x318 table, filled only by
  `FUN_140935d10` from `bar squads` through the typed lookup `FUN_1406bfe60(…, 0x34)`); `FUN_140586510` (a weighted pick from a record's `spawns`,
  `FUN_14057fd40`, resolved untyped by `FUN_1406bee10`; in the base data 7 BUILDINGs and 3 ROADs list them, all 17 targets SQUAD_TEMPLATEs);
  `FUN_140872e00` (the new game: NEW_GAME_STARTOFF `squad`, read with type 0x34 by `FUN_1400b6330`, which filters only uncached references, a cached
  one passing unchecked; four base start entries are CHARACTERs, none with `AI Goals`; an empty list falls back to `45550-gamedata.base`'s
  "startoff- Wanderer squad"); `FUN_1404ffad0` (the platoon's own template +0x108, from its constructor's argument or, at load, a typed 0x34
  `squad template` lookup in `FUN_1407ed0f0`). Three early returns of `FUN_14095b210` (**Observed**, constructors `FUN_14055ca90`, `FUN_14029fb40`, factory `FUN_14057cc70`): the building's location hand `+0x88` must be null (type 0xb; the base constructor copies it from a parent object or a door's parent building), its parent `+0x238` null (a turret mounted on a building has one) and its byte `+0x1a0` clear (set only by `DoorStuff`); so only a child object is refused, never a level-data home. Meitou: `TradeSystem.StockHome` refuses a turret post, for the squad path and `StockEmptyHome` alike. `FUN_14057f4c0` stamps its template's designation on the building even when the template makes no squad (`NoteMade` for every home).

### The player's home

**Verified** (decompile). An `Ownerships` holds money (`+0x88`), a home town (`+0x30`), a home building hand (`+0x38`), an occupied town (`+0x80`), a
slave list (`+0x8`) and an owned list (`+0x58`). Each platoon has one inline (`+0x148`, Platoon vfunc `0x98` `FUN_1407f2320`), saved in its record
(`money`, `hometown`, `homebuilding`, `occupied`, `slave<i>`, `owned<i>`; writer `FUN_140624120`, reader `FUN_140624640`, called only by the platoon
writer `FUN_140372ef0` and loader `FUN_1407ed0f0`). Each faction has one more (`+0x80`, made with the faction, `FUN_1407fe270`), never saved but for
the player's money (`player money`, `FUN_140375360`). `Character::getOwnerships` (`FUN_1407956a0`) returns the player faction's for a character of a
player faction (faction `+0x250`), else its platoon's, else an empty static one. So every reader of a character's Ownerships home (the turret
finder's filter, [combat goals](ai-tasks.md#combat-goals); the medic's and the cage finders' home tests) reads one building for all the player's
characters, whatever their squad.

That home is taken by `Ownerships::addOwned` (`FUN_1407ecb00`: a BUILDING hand, type 0, while the home hand is null, type 11, goes to `setHome`;
then the hand joins the owned list unless there). `setHome` (`FUN_1407ec9e0`) does nothing when the home already is that hand (**Observed**: the home hand's vfunc 8, the equality `addOwned` calls with the hand, shown without its argument), and for a building
takes it only when it is a gateway (Building slot 123 non-null: the factory's GatewayBuilding, record `is wall gate`) or has an interior object
(`+0x1f0`) and is no wall (slot 89: WallBuilding, `links together`). The player faction's Ownerships is given a building in two places: the building
factory (`FUN_14057cc70`, placed or loaded) gives it every building whose faction is a player faction and that is no door (`+0x1a0`; a loaded one's faction is its state's `owner faction ID`, which the factory resolves before it makes the building), unless the
player object's `+0x298` is set (**Observed**: an object with a road list that `FUN_1407f3720` makes and frees, taken as the in-game editor); and the purchase of a town house (`FUN_1407ad6c0`) takes the house out of its old faction's
(`FUN_1407ec0f0`, which nulls a home that was it) and gives it to the player's. Nothing takes a dismantled or destroyed building out, so a home that
is gone stays as a hand that resolves to nothing, and a filter on it passes no building, until the next load makes the factions and their
Ownerships again. The character factory (`FUN_140581770`) also calls `setHome` with a spawn's home building on the character's Ownerships;
**Observed**: no player character is made with one.

Meitou: `PlayerState.Home` (a building key; hashed, not saved), taken while null by `PlayerHome.Find` at the construction step's start from the first
building of the player's faction that `PlayerHome.Accepts`. The original's order is the order its zones make their buildings; Meitou's is its town
houses by key, then the placed buildings in the registry's order (**engine choice**). `AiSystem.OwnershipsHome` is the getter; of the readers only the
turret finder uses it so far (the others read the squad's home, which a player squad has none of). Check on a save: `meitou-tools probe <save> home`.

### Player-faction towns

A level town whose faction is the player's (given by a takeover mod, a replacement or a save) is one Town, read by the same rules as an outpost
wherever they test the town's faction (Faction +0x250) rather than its kind. **Verified** by disassembly (GOG 1.0.68):
- **Open to public** (Town +0x380, `Town::isPublic`): set from the TOWN's `is public` by the town's setup (`FUN_1409353c0`) and by a replacement
  (`FUN_1409fe7a0`), and from the state's `public` by a load ([player outposts](../formats/save.md#player-outposts)); the town panel's tick
  flips it ([ui-screens](ui-screens.md#town-panel)). A wandering trader in such a town that is not public leaves at once (`FUN_1402868c0`).
- A new player building joins the nearest town of the player's faction within 5000 (`FUN_1404d6d90`, [placement](buildings-production.md)), so
  the town's power and research take it in.

Meitou (`TownTwins`): the town's own state lives on an outpost at its centre, its twin (`PlayerTown` with the placed town's TOWN and instance,
its radius, name and `is public`), made for each placed town of the player's faction when the world starts, at the population check after a
replacement gives one to the player, and given back by a load (the save holds it as the town's own entry and state). Everything an outpost has
(the panel's name and tick, power, research, joining buildings) the town has through it; the rules that take towns by kind take the placed town
and skip its twin, and the world map draws only the town's own marker.

**Radius.** The original refits such a town as any town of the player's faction: the refit's one test is the town's faction (Faction +0x250), and
`Town::getRadius` answers the refitted radius (+0x51c) on the same test, never the type's (**Verified**, disassembly of `FUN_1405488f0` and
`FUN_140926eb0`; [centre and radius](buildings-production.md)). Meitou (`TownRefit`) sizes the twin by the same rules from the level's buildings, an
admin's added houses and the player's, and the placed town has that radius too (`TownSite.Radius`) while a human faction owns it. The Hub board's
hand-in range stays the TOWN's. Engine choices:
- The centre stays the placed town's; the original moves it to the mean of the buildings. The radius is measured from the centre kept, so it holds
  every building either way.
- Until its first refit the town keeps its TOWN's radius; the original's unset +0x51c reads as 2500.
- A load sizes the town again when it has a radius saved or a building of the player's in it (`TownRefit.SizeTwins`): the original keeps the radius
  saved, with the centre saved beside it, which Meitou does not take.
- A town that takes in an outpost of its new owner as it changes hands is sized at once.
- A twin takes no part in a merge, in play or as a save loads, so an outpost beside it stays an outpost. The original merges the two into the
  larger, which can take a level town out of the world.

### Squads without packages

**Verified** (decompile) unless marked.

- **Where a platoon's packages come from**: the Platoon constructor `FUN_1407ee2d0` adds its FACTION's `AI fallback` packages at slot 0 (`FUN_140271fd0`, its
  only caller); the template reader `FUN_140271620` (run by the factory on the creation template, Platoon +0x108, or the blackboard's unique mission +0x100)
  has no record-type test: a record with `Leader AI Goals` or `AI Goals` is itself added as a slot-0 package, then each `AI packages` entry at its slot. The
  adder `FUN_14026c160` appends to the slot's list and skips a record the slot already holds. Nothing else fills the role lists (package activation,
  `FUN_1402721a0`), so a template that lists no package (and no own goals) leaves them empty.
- **A CHARACTER's `AI Goals` reach no character**: `setupAI` reads only the FACTION and RACE lists (campaign-goals confirmation: the string's five references
  are in `setupAI`, the template reader and the goal loader). The template reader takes a CHARACTER only as a creation template, which the untyped `spawns`
  lists (`FUN_140586510`) and the factory's `prisoners` recursion can give (each entry, looked up with no type, becomes a platoon of its own with that
  record by `FUN_1407f4420`, then the factory runs on it as the template); but the factory draws members only from the template's `leader`, `squad`,
  `animals`, `slaves` and `prisoners` lists, which no CHARACTER has, so such a platoon is made empty. A new game's CHARACTER entries are made as single
  characters (`FUN_140583400`, the record-type-1 test in `FUN_140872e00`). Base data: every `spawns` and `prisoners` target is a SQUAD_TEMPLATE.
- **Loaded**: every member runs the chooser (it needs only a platoon, `FUN_1405112b0`) over 14, 32, its race's and its faction's lists ([goals of a
  character](ai-tasks.md#precedence)) and the blackboard's requests, which only `Task_FirstAid` / `Task_FirstAidRig` post (62 for their patient). The
  generic goal adder `FUN_1405c9020` has no caller (no call, jump, pointer or RIP-relative reference to it or its thunk in the exe); the combat-event
  adder gives 16 only. No base RACE or FACTION list holds a travel or follow goal (data: 32, 269, 143, 15, the eating and dog-limb goals), so such a squad
  neither travels nor follows: each member stands (14: the weapon sheathe, else the mover reset), fights back (32) and acts out its race's goals.
- **Off screen** (`FUN_1407ee790`): with no package the job is 0, which becomes 2 for a non-persistent platoon (a goto with no speed: the step resets
  the mover's speed to 0 first) and 4 or the idle hook for a persistent one, so it does not move.
- Meitou: `AiSystem.Runs` gives every non-player squad a blackboard, so these members get full minds (`AiDatabase.OwnGoals`) and stand; the population
  orders no loaded leader (`PopulationRoaming.StepTrip`). Off screen a persistent one stands; a non-persistent one, which the original destroys at
  unload, lives on only where Meitou keeps roamers (`KeepRoamers`) and then takes the engine's travel ([off-screen world](#off-screen-world)).

### Off-screen world

**Verified** by code (kenshi-named dump) unless marked. Who is kept off screen: [persistent platoons](#1-object-model).

- **No world pass**: work is spread over round robins. Each faction steps one platoon of its list per frame (`FUN_1406b9970`, unloaded
  ones only; a per-faction cursor at +0x23c, wrapped past the end, advances one per frame; Meitou steps all of them per look, [off-screen tier](../simulation.md#off-screen-tier)); one faction per frame runs its war manager (`FUN_1406b97c0` → `FUN_1409cb310`; the caller `FUN_1402e74f0` adds the frame time to every faction, then runs the one at the global cursor `DAT_14212e314` and wraps it, **Verified**; Meitou: `PopulationSystem.StepWarManager`, one per tick); one town and one nest per frame get growth /
  spawn / wipe (`TownList::vfunc_4`); the area tick every 2 s (new nests, homeless squads), sector housekeeping every 10 s. Each unloaded
  step measures its own elapsed game time, and growth and campaign timers read the game clock, so no rate depends on these periods.
- **Unloaded step** (`UnloadedPlatoon::vfunc_2`, `0x1407ee790`): activation test, the 60 s orphan timer, then the mover is stopped and nothing more happens (**Verified**) for a platoon of the
  player's faction, one with no zone record at its place (off the grid), one in a loaded or requested zone and inside that zone's box trimmed by 178.5 (`FUN_140a09880`, `DAT_141718a0c`: it waits to be
  activated), and one that is imprisoned (the platoon flag +0x1f1, set at each unload to whether a member is in state 2 and saved as `imprisoned`, **Verified**
  `FUN_1407ef4b0`); otherwise the job: a campaign's if the war manager holds the platoon, else the package's `unloaded func`
  ([ai.md](ai.md)); job 0 becomes 2 for a non-persistent platoon and, for a persistent one with no "separated" hand (+0xb8, null in Meitou), 4 (GOHOME) when its home town (vfunc 0x98 -> +0x30) is over 9216 away (`DAT_141700514`, plain distance), else the idle hook `FUN_1409a7730` runs (job stays 0). Both stand still (GOHOME sets no speed): Meitou's persistent job-0 stand-in does not travel; its non-persistent one keeps the engine's travel. No character data is read or changed:
  no healing, needs or fights (**Observed**).
  - GOHOME: the mover's speed (+0xbc) is reset to 0 every step and only the branch for a platoon handle (+0xb8) sets 55, going to that object; the goto to the home (only once within 2000) sets no speed. So a GOHOME stand-in without a resolving handle stands still (**Verified**, `FUN_1407ee790`, `FUN_14065ef80` takes its speed from +0xbc). Meitou has no such handle: it stands still.
  - Under a contract (**Verified**, `FUN_1402721a0`, `FUN_140272240`): the contract (+0x210) becomes the current package (+0x48), so its
    `unloaded func` is the job: Bodyguard and its Dialogue.mod variants 6 (Black Dog's 5), `contract Mercenary outpost guard` 6 (base data dump).
    The job's target is first `FUN_140269b60`: with a contract, its slot 1; `Contract_HiredAlly`'s (`FUN_1402859e0`) is the package's `mission
    target` hand (+0x28), which its start (`FUN_140289490`) copies from the employer (+0x48, the dialogue partner); the resolver
    (`FUN_140284510`) finds a character (type 1) anywhere, so a hired squad that fell behind travels to its employer at 60 / 90 and comes back
    into the world where it meets the loaded zones. Unresolved, it falls to `FUN_140269cd0`: the contract's `mission town` hand (+0x8), which
    the starts of `Contract_HiredAlly` and `Contract_DefendPlayerBase` (`FUN_14028a170`) set to the town of the player's faction
    (`DAT_142134690`+0x2a0) nearest the squad (`FUN_140927f10`), none without one. `Contract_DefendPlayerBase`'s slot 1 (`FUN_14028fa10`) gives
    the mission town itself (outside a campaign), so a base defender's stand-in travels to its outpost. Meitou: `PlatoonContracts.EmployerGoal`, a
    town's own hired squad included (with the employer gone from the world, or for a base defence, to `Blackboard.ContractTown` and stopping
    inside its radius; with none it stands);
    **Observed** (headless, `probe hire`, the Hub's Mercenary guild hired, the player put 20000 away): its stand-in reached the
    loaded zones after about 480 s and rejoined the player.
  - TRAVEL_TARGET / _FAST: to the mission target: the blackboard's override package's, else the campaign's target, else the current
    package's saved `mission target`, else a fallback (`FUN_140269cd0`); no move when it is the town the squad is in (**Observed**); a campaign's `travel speed unloaded` WALK / JOG / RUN gives 25 / 55 / 90;
    otherwise (GROUPED, NO_SPEED_CHANGE, no campaign) FAST 60 (90 beyond 25000), TRAVEL_TARGET 25. The mover caps speed at 70 (**Observed**: no other writer of the cap). `FUN_140269cd0` (**Verified**): `+0x210` the override target; else the war manager's campaign target when it is a town (hand type 0xd) or nest (0x55); else the running package's (`+0x48`) mission town, set or not; only with no running package (caller flag) the platoon's Ownerships home town `+0x30`; Meitou `PopulationSystem.MissionGoal` for every TRAVEL job outside a campaign: `Platoon.Target` (set to the package's mission town where the squad unloads, saved as `meitou mission town`), a shipping squad with slaves and none chosen the nearest camp, else the origin; it stays once inside that town's radius.
  - PATROL_SHORTRANGE: picks a point in a neighbouring 4608 sector of the same biome group (sometimes a town, `patrol approaches towns`)
    with the loaded patrol's picker and range (**Verified**, `FUN_1407ee790`: the range (1, 2), or (0, 1) with a home town, `FUN_1407ee130`, then
    `FUN_1408fe0d0` on the platoon's `PatrolInfo` +0x1e8, as [Task_Patrol](#off-screen-world)'s start), but sets no speed: the update zeroes the
    mover's speed (+0xbc) at its top and only the travel branches (5, 6) and the home branch's object case set one, so it does not move (**Observed**). PATROL_TOWN, PATROL_LONGRANGE: no branch, no movement.
  - Movement is a straight line, no navmesh. Roads (`AbstractMovementBase::setDestination` `0x14065fbf0` calls `setRoadDestination` `0x14065f940`
    over 10000; loaded walkers use `CharMovement::setDestination` `0x140661270` over 1000; **Verified** unless marked): with
    w = max(0, 1 - `road preference`) < 1, the entry and exit are the nearest projected points on any road within 20000 (X/Z; roads with
    the +8 flag skipped), scored by distance minus a pull towards the travel direction (reversed for the exit) of clamp(w, 0.2, 0.9), and must not
    fall on the same road and segment (`FUN_14045a8b0`). The road is
    taken when the two access legs together, and the legs plus w × the A* road length (`FUN_14045da60`), are each no longer
    than the straight line; the mover then heads for the first waypoint, keeping the final destination. No route outlives a stay in the loaded
    zones: a load deletes the off-screen part (`FUN_1407ebdf0`), and an unload makes a new one where the squad stands, with the road its leader
    walks and his destination (`FUN_1407ef4b0`, `FUN_14065ff00`, **Verified**). Road data: ROAD records (`start`, `end`,
    `length`, `width`, `weight`, `hidden`), their instances the polyline points ([by number](../formats/zones.md), not file order); `start`/`end` are junction numbers, each road one edge costing its
    `length` (not its polyline; `weight` unread), the A* heuristic the straight distance to the goal, and `hidden` never read by routing (**Verified**).
    The junctions are one map by number for the whole level (the road list loader `FUN_14045eb80` makes it, the road loader `FUN_14045e760` looks
    each number up or adds it, **Verified**), but the base level gives some numbers to two places far apart (5: by Rot and at 11486, -47327; 238,
    229, 525, 526, 217: 9 of its 1767 roads end away from their numbered junction, **Observed** by `RoadNetwork` over the base files with map mods
    loaded), so a route
    through one hops across the world on a road's short `length`. Ours (engine choice): roads naming one number meet only where their ends lie
    within `RoadNetwork.JunctionReach` (100); every other road end lies exactly on its junction, the far ones 1600 or more off.
- **Meetings**: nothing looks at other platoons; there is no off-screen combat. Off-screen outcomes are campaign phases and despawning.
- **Pool growth** (`FUN_1408f4c20`): each pool's current max (`pop`) grows `+0.21818` per game hour (5.24 a day) up to its desired max
  (`popd`), for every town whether loaded or not; roaming grows only once residents are within 1 of full, and
  keeps its time stamp meanwhile, so the waiting time is credited when it next grows (**Verified**, `FUN_1408f6760`, `FUN_1408f4c20`). Towns never spawn squads over
  time by themselves (only nests call the pool spawner). Once per town or nest load (`0x14092a020`, slot 5 of the Base, Town and Nest population managers, run by
  `TownBase`'s activation `FUN_14092dbb0`, which `Nest` shares, while the site is not `ded` and not already active, **Verified**) a squad that lost ≥ 0.6 × its size
  (`+0xa4`, double compare; lost = `+0xa4` less its count `FUN_140792f90`), if the losses so far fit the pool's current max less its living, is marked to be made afresh from its template on its next activation
  (+0x118 = 1; `FUN_1404ffad0` then deletes the old characters and builds the template into the same platoon). The pass looks only at a pool member whose `separated`
  hand (`+0xb8`) is null and whose `canref` (`+0xd8`) is set (cleared on factory `slaves`/`prisoners` by `FUN_140583a10` and separated captives by `FUN_14079c1c0`); it runs over the residents' pool, where the template's `regenerates` (`+0xd9`) forces the mark at any loss,
  then over the roaming pool (its own budget, the running total shared), which has no such override. A nest's squads are all roaming-pool ones. The running count starts as the count of
  every member of both pools, whatever its state (`FUN_1408f6a40`). A platoon's `+0xa4` is its template's expected size (at least 1), set by `FUN_1407ed0f0` for a new
  platoon and a save's alike from `FUN_1408fe0f0` (no other writer); its count is its living while active, else the count it kept (`+0xa0`): a save's platoon its
  `char count` (dead included), so a squad saved with its dead lying has lost only the members no longer in its list (**Verified**, `FUN_1407ed0f0`, `FUN_140792f90`). Pool membership has no faction test (**Verified**, `FUN_1407ec8d0`): a platoon joins the pool (its
  `+0xa8`) of its home town (a save's platoon: its `hometown`, `FUN_140624640`) when its faction and the town's owner are both the player's or both not (faction
  `+0x250`), and the town's spawn puts a `roaming military` template's platoon in pool 2 (`FUN_14057f4c0`). Meitou (`CheckRegeneration`, `CheckNestRegeneration`):
  `PoolSize`, `PoolCount`; both of a town's passes, each over its pool's platoons outside a campaign (`PoolOf`: a save's `sqt`; one the population made is in pool 1 when town-bound and not
  `roaming military`, as it is saved; residents and bar squads alike, so the Hub's `Mercenary guild` counts), a town-bound one remade at its home and a roamer by
  `RenewRoamer`, and a nest's (`RegenerateWild`), in platoon id order and of any faction on the town's side; a declared-dead platoon is out of its pool and not looked at. A marked
  platoon is remade into itself (`TakeRemade`): its old characters leave, and a save writes the new squad into its record, name and handle kept (**Observed** headless:
  bench-bases Squin, a marked `Shek Town Guard` came back as 5 in `Shek Kingdom_289` and kept that name and the 5 through a second save and load). **Observed** headless
  with the counts above: bench-bases Squin, `Shek Town Guard` saved with 3 of 4 dead, and another game's Hub, `Mercenary guild` saved with 4 of 6 dead, are not marked at the
  load (their `char count` holds the dead).
  The remake waits while the HUD's `Loading...` panel shows (**Verified**, `FUN_1404ffad0`: a mark of 1 is cleared for that activation when `FUN_140785e50`, `getVisible` of the MainBarGUI's `+0x2d0`, the `LoadingPanel` `FUN_14072d3b0` builds, is true, and set back to 1 once the
  squad is in). `SaveManager::loadGame` (`FUN_140373f00`) shows that panel; the zone cycle's end that hides it waits for the load queues while the loading screen is up ([loading pause](game-loop.md#loading-pause)). Meitou: no remake behind its loading screen (`PrepareLoading`); the mark stays, so the squad comes in with its saved characters and is remade at its next activation. **Observed** headless (#1744's save): Black Dog HQ's `Black Dog HQ housemates` (`regenerates`, expected size 7) saved with 6 comes in with its saved six.
- **Despawn cost** (**Verified**, `FUN_1406bab60`, `FUN_140796b30`): a non-kept platoon that leaves while not intact (the platoon flag, below)
  is taken out of its pool (platoon +0xa8: 1 residents, 2 roaming) and, while that pool is above 0, lowers it by its living members (no floor);
  a `regenerates` platoon (+0xd9) is charged nothing and only marked to be remade. The platoon's faction's prosperity also drops by 10, floor 0, when its +0xa4 is above 0, pool or not (`FUN_1406bab60`, **Verified**; +0xa4 is the template's expected size above, which `FUN_14079acf0` compares with 4). Meitou: roamers and a save's wild platoons that despawn Faithful (`PayRoamerDespawn`, both costs) and nests
  (`PayNestDespawn`). Not intact is the squad-intact rule for all of them (`SquadIntact`); the pool is only charged while above 0, no floor; the prosperity drop applies to every wild site's squad that leaves not intact (nest or sector).
- **Death cost** (**Verified**, the death function `FUN_1407a6200` -> `FUN_140796a50`): when a character of a faction that is not the player's dies
  and its platoon has a town or nest, each of that site's pools (1, then 2) that lists the platoon loses 1 from its current max while it is
  above 0. So a killed squad costs its pool its whole size (its dead here, its survivors when it leaves damaged, above), a nest's pool falls
  with every kill, and once nothing fits the nest is wiped out. Meitou: `PopulationSystem.Died` (a death observer; loaded characters only, an
  off-screen fight's dead are not charged), a nest's squad from its roaming pool, a town's platoon from the pool it is in (`InTownPool`); a
  save's nest platoon in the world counts its living now for the nest's budget (`HoldOf`). **Observed** headless (#1033's save, `probe nests`):
  the 8 members in the world of a `Nest of Beak Things` (15) killed, its pool goes 15 to 7 and it makes one squad of 1 once the pool passes
  the 6 living elsewhere; a `Boneyard Wolf Den` (10) with all 10 killed goes to 0 and is wiped out.
- **Town pools in saves** (**Observed**, three of the owner's saves): every town has `pop` = `popd`, `started` true when populated, `popd2` 0 (none of
  304), while `read_roaming_population_n4` (`0x1408f98d0`) would set pool 2 to the faction's `roaming population`. `pop` is near the living members of the town's resident platoons (`is resident`) of the town's own faction:
  save 2 Squin 36 = 36, the Hub 12 vs 10, Stack 93 vs 95 (Squin without a Tech Hunters resident shop of 4).
- **Places without residents** are made too: `started` is set once the resident set holds any platoon (**Verified**, `FUN_1408f7a80`), and a home whose template
  makes nobody still gets its empty one. **Observed** in two original saves: `Empty Ruin`, `Lost Library Outpost`, `Lost Armour Store`, `Farm Ruin`, `Shek Ruins` and
  eight more have `started` true with `pop` and `popd` 0, and `ded` true (nobody intact, the wipe below). Meitou (`PopulationSystem.MadeTown`): a town
  that housed any template is made, so its [homes are stocked once](economy.md#building-shops), not again at each load of the place.
- **Town wipe** (**Verified**, `TownPopulationManager::vfunc_4` `FUN_1408f7a80`): once started, roaming `pop` <= 3, <= 25 roaming living and no intact resident platoon
  (more than 200 unresolvable handles in the set, or any at all, also keep it) sets `ded`, saved, never cleared. `setDead` is empty for towns (only nests remove themselves), so
  nothing is shown; a dead town skips the remake pass at activation and its `regenerates` squads die. The loop over the resident set (**Verified**): a platoon that resolves and is intact
  (`isIntact` `FUN_1407ac7b0`: false once `dead`, else the flag +0x100, which a loaded platoon recomputes with the squad-intact rule `FUN_1407a5be0`: a member held in a cage or carried by a
  non-ally keeps it intact, and a platoon of the player's faction is always intact, `FUN_14079acf0`) keeps the town at once; one that resolves and is not intact is skipped; a handle that does not resolve to a
  platoon counts, and with any counted (or over 200) the town is kept. The flag is saved as `intact`. Meitou (`CheckTownWipes`, each roam check): resident = any town squad or pinned platoon, its bar squads too (they are in pool 1: an
  original save has `Exile Camp` started, not `ded`, with `pop` 0 and two `Band of bones base`, `sqt` 1 and no `homebuilding`, **Observed**), that is
  intact (a loaded squad's AI flag, an unloaded platoon's flag; for the unloaded Meitou also wants someone alive, as its off-screen fights kill members the flag never saw), except a `roaming military` template's squads and a template's `prisoners` (`sqt` 2; Meitou knows them by the sentence of 9999999 h), which are roaming-pool members (counted with the roaming living); a town still loading is not judged; a resident platoon (one with a BUILDING `homebuilding`) of the save that stays in the save only, its base town no TOWN of the data (a removed mod's), keeps the town as the original's unresolved handle does (`SavedPopulation.UnplacedResidents`).
  The check runs only while the zone at the town's position is loaded (zone byte +0xb1, **Verified** `FUN_1408f6760`). There is no faction test anywhere on the path (**Verified**: the town list's tick `FUN_14092d850`
  -> each town `FUN_14092cd20` -> `FUN_1408f6760` runs the check for every town whose zone is loaded), so Meitou judges the player's towns too.
- **`regenerates`** (SQUAD_TEMPLATE, 18 true; `Platoon::declareDead`, **Verified**): when the last member dies and the home town is not `ded`, the platoon is not declared
  dead but set to CM_REFRESH (remade on next activation); the home is the platoon's town or nest. A `regenerates` platoon leaving the world damaged is not charged to its
  pool, only marked (`FUN_140796b30`, **Verified**). Meitou: a loaded pinned platoon whose members are all dead (`DeclareDead`), a town squad that unloads with no one alive,
  or a resident platoon with any loss at the town's load, is marked to regenerate (whatever the budget); a nest's squad of such a template is written with its dead and not
  charged to the nest's pool when it leaves (`PayNestDespawn`). A save's platoon that comes in with only its dead is declared dead then (`HoldsDead`): one that regenerates
  is marked and stays, its dead lying and its record written not `dead`, until it comes in again after leaving the world (`Platoon.AwaitsLeave`), when it is made afresh
  (**Observed** headless, bench-bases: Squin's `Shek Gate Guards`, all 5 killed, and a Wolf Den pack of 2 with `regenerates` forced on, saved and loaded twice, lie dead
  with their platoon kept each time).
- **Nests** (`NestPopulationManager::vfunc_4`): pool 2 starts at 0.7 × `nest resident population` and grows as above. While the nest's
  zone is loaded it spawns one squad per visit, and it is visited once every N frames, N = every nest in the list, loaded or not (`TownList::vfunc_4`'s nest cursor, **Verified**) (weight `max(0, v0 − existing) × faction wealth`; an entry passes when its size fits the free budget `floor(pop2)` − living, or
  the pool is empty and more than 4 are free, so a squad bigger than the budget can open a nest: `FUN_1408f7e80`, **Verified** by code) unless a
  player-faction unit is within 1250, and before any candidate is drawn nothing is made while the squared 3D distance from the nest centre to the camera focus node is under 1250 (35.4 units; `FUN_1408f8740`:154-170, **Verified**; Meitou `PopulationSystem.FocusBlocksNest`, the focus being the `FocusCommand` position).
  **Verified** in Kenshi 1.0.68 (`FUN_1408f9210`, `FUN_1408f8740`, `FUN_1407ac7b0`). With no candidate, even at a full pool, only an unresolved handle or an intact platoon keeps the nest. A declared-dead platoon fails, a loaded
  one refreshes its intact flag from its squad, and an unloaded one uses its stored flag. If no platoon keeps the nest, it is `ded` ("wiped out", game hour stored as `tod`,
  **Observed**) and never spawns again. A wiped nest is not removed while the session lasts: its debris, buildings and map marker stay and it
  keeps its place in the group's count (**Verified**, decompile: the wipe `FUN_140927440` / `FUN_14092f010` only sets the flag, posts the message and
  stores the time; the nest removal `FUN_14092b3c0` ("Town destroyed") is reached in play only from `FUN_1408f5fd0`, which drops an area's nests
  whose spot has no navmesh, the rest being editor and player-town paths). A save leaves it out, so any load replaces it: the area tick makes a new nest
  elsewhere in the group ([save](../formats/save.md#wiped-out-nests)). Meitou does both the same way. New nests come only from the area tick, up to `num nests` per biome group. A group with `nests at fixed markers only` picks among its NEST_MARKER towns, leaving out every marker whose
  nearest town (by XZ, markers skipped) is within 2500 (3D) (**Verified**, `FUN_1408f6350`, 6,250,000 squared).
- **Spot finder** (**Verified** by decompile; nests and homeless squads): a new nest (`FUN_1408f6350`) draws up to 10 random sectors of its group,
  skipping the one in view, town-flagged ones (+0x30, below: every sector of a town's zone list) and ones with a town of their own (`FUN_1408f62e0`: the town nearest the sector's position, with no distance limit `DAT_14169bc38` = FLT_MAX, stands in it; a nest made before counts as such a town, **Observed**, the Wolf Pack Den hold below), and takes the first where `FUN_1408f50d0` places a spot (multipliers 1.4 and 3, `DAT_14169bb48`, `DAT_14168a254`; the last inside-town test × 1, `DAT_14167c308`); failing that, a random sector and whatever
  the finder left, unchecked (the sector's own position, +0x18, when nothing passed: the finder writes the out point only on a pass). `FUN_1408f50d0`:
  4 rounds of a uniform point in the sector, each pushed up to 10 times out of a town's radius × 1.4 (another faction's × 3; the nest call's
  arguments) and from within 1382.4 of the camera focus; a point passes when `FUN_1408f4d70` does: terrain height (`Terrain::getHeight`) not under
  95 (`DAT_141685034`; -99, no terrain, passes) and a pixel of `areasmap.tga` with any of its three bytes non-zero. The image is the area manager's
  `RealWorldEditableImage` (`FUN_1408fb580` loads "areasmap" from Overlaymaps over (-147456, -147456)..(147456, 147456)); the pixel is
  `(int)((coordinate + 147456) / (294912 / 256))` per axis, clamped. Then the point is dropped inside a non-Ruins town or when its gate code
  (`NavMesh::getGateCode` `FUN_1403a30f0`, [gate codes](pathfinding.md#gate-codes)) is above 0: inside town walls. So no spot is deeper than 5 in
  the water (surface 100). **Data** (vanilla `areasmap.tga`, 256 × 256): 33 % black; black cells are the base `NONE` group, which has no nests or
  homeless spawns; 917 black pixels (2 %) lie inside other groups' cells, at region edges. Meitou (`PopulationWild.cs` `SpotRefused`): the same three
  tests for a homeless spot; a nest's candidate spots are pushed as the original's (1.4 x the nearest town's radius, 3 x every town with a faction's: `PushFromTowns`), refused inside their nearest town (`InsideNearestTown`), take the height and pixel tests at layout and the gate code (where the navmesh is loaded)
  when it picks its centre; a nest roll whose cell a town stands in (`TownZones`) or has its own town (a placed one or a nest rolled before, `CellTakesNest`), or has no passing spot, passes to the next
  roll key (up to 10 a nest). A group still short of its count then rolls in any of its cells, the fallback, its spots tested all the same (engine choice).
  **Observed** (`probe nests`, #1041's save under Rebirth): 331 nests with the fallback, 326 without, none rolled in a town's zone; that save's `River Nest` stands inside Blister Hill's walls (zone 23,22 of the town's list, gate code 1, 915 from a centre of radius 350), which
  the 2 × radius test does not refuse (#496: before, navmesh water counted as walkable and camps stood in lakes).
- **Nest furniture** (**Verified** by code unless marked): when an area loads (`FUN_1409fdbd0` → `FUN_1408f5e70`; "area load" **Observed**), each of its nests runs `Nest` slot 64
  (`FUN_1409278a0`), which queues its TOWN record at its position, owner none; the queue (`FUN_140928410`, "delayedSpawningChecks") runs `TownBase` slot 113
  (`FUN_140938440`) once the zone is loaded. That seeds `srand` from the nest's X/Z and places: `debris` (ITEM / NEST_ITEM, `FUN_140937510`, within
  `size radius`); `debris building` round `num centrepoints` centres (none when 0); `loot spawn` ITEM lists. Nest buildings come back from the seed each load
  except for [saved cages](../formats/save.md#zone-files) such as an occupied Prisoner Pole, a town's too (**Observed**).
  The fog nests' Prisoner Poles come from here (`Fog Deathyard`
  6, `ruin- fogman resident` 4, `Cannibals` 5; `Nest of Beak Things` has `Beak Thing Egg` debris). Towns with `spawn in town centre` (`Cannibal Village`,
  `Deadhive Overrun` and overrides) queue the same at their own position from `Town::setup` (`FUN_1409353c0` → `FUN_140929340`), run on load (`FUN_14092f260`).
  - Centres (disassembly): each a random direction (X, Z uniform in [-1, 1], normalised) × uniform [0, `size radius`] from the nest, put
    on the navmesh (`FUN_140927600`, **Verified**): kept where any navmesh face lies over the point, the water's too (`FUN_1403a2930`), else moved to the
    closest point in a cube of half size 60, else 600 (extent 5, water and door faces skipped: [refit snap](pathfinding.md#refit-snap)). Height: with a home the first hit
    of a ray from 1000 over it, else the terrain's (the bed under water). One within 140 of an earlier centre is put 190 from it at that one's
    height, along the line between them.
  - Per centre, per `debris building` entry: count from v0 (0: one on a coin flip; 1: one; more: v0 + an int in [-v0/2, v0/2]); each piece (`FUN_140930120`)
    a random direction × uniform [v1, v2] from the centre, put 25 from a piece of the same entry within 17 (the list is cleared per entry), then moved to
    the closest navmesh point (**Verified**, `FUN_1403a3ac0`: cube of half size 60 round the point at the centre's height, extent 5, water and door faces skipped, so
    a piece keeps to the banks, in the water only where the ground dips under it within a dry face, its triangles being 36 wide), dropped when there is none or a piece of the entry is within 12 of the moved point; ground and
    normal from a ray down from 10000; facing a random yaw, tilted to the normal, a tilt over the BUILDING's `max slope` (degrees) slerped back to it
    (t = max slope / tilt); owned by the nest's faction (the nest's vtable +0x58, **Observed**).
  - `debris` (`spawnDebris` `FUN_140937510`, disassembly for the arguments): per entry v0 to v1 clusters (`Rand_IntInRange`: lo + a uniform step over
    [lo, hi], clamped, so lo when lo > hi), scale v2 × 0.01 (v2 0: 1). A NEST_ITEM without `physics file`: a point within `size radius`, then `cluster min`
    to `cluster max` meshes, each within `cluster range` × scale of the one before, yaw random, scale ± 0.1, its `ground mesh` (else `mesh`); with
    `number of meshes` n > 1 the bare name less its last character plus an int in [1, n] (`FUN_14092bdc0`: `bone1.mesh`, 6 → `bone1`..`bone6`); the
    first mesh at the cluster's point, each step taken after a mesh is placed. Drawn
    only (a static batch); every variant takes the item's own `material`, as the named mesh does (engine reading: the data names only the first).
    Height of every point (cluster point, mesh, physics item; **Verified**, disassembly of `FUN_140937510` 1.0.68): with a home (`_nestUpThisSpot`
    passes its `Building*` on) a ray from the point before (the spot for the first, the home's position) plus 1000 up, cast along -Y with mask
    0x204 (the terrain and group 9), lies on its first hit; with no home, or a miss (y -99), `getTerrainHeightFast`. Never the navmesh: a
    two-storey home's debris lies on its floor-0 parts, not its upper floor (#1090). With a `physics file` (`Beak Thing Egg`): as many real items within `cluster range` of the entry's point, each persisted to
    the nest. Then the item's own `cluster` list from the last one placed (v0 to v1 clusters within v2; the egg's `Bone Fragment=15,0,0` is 15).
  - `loot spawn` (VENDOR_LIST): the list for the nest's faction (`FUN_1409592a0`), v0 to v1 items rolled as an item slot's (`FUN_1409540d0`), each at
    a point within `size radius` placed as a centre is, none below height 1; persisted to the nest.
  - The real items (physics debris, loot) are made only when the zone's `ZoneMapContent::newGameFirstTimeLoaded` (+0xa8, read through
    `getZoneMapLocation`) is set: a zone with no save file. The meshes and buildings come every load.
  - Meitou (`NestFurniture`, `PopulationCamps.cs`): all of it when a nest's zone activates, removed when it unloads (NPCs in its cages let out); a
    `spawn in town centre` town's when it is made, kept (again when its TOWN record changed), with its residents' nests round their homes
    ([zones](../formats/zones.md#nest-debris-and-loot)). Its own rolls keyed by the camp's place; centres, pieces and loot are put on the navmesh
    as above (#3510: camp beds stood on a lake), a homeless nest's pieces at the navmesh's
    height, or on the terrain where a shore's navmesh reaches out over the water, a home's centre and loot at the height of the surface nearest
    the home's (engine choice). A nest waits until the navmesh of every zone its layout looks at is ready, those beside its own loaded for it
    without becoming active (engine choice, `NestFurniture.NavZones`: laid with only its own zone loaded, 124 of 649 rolled nests came out different,
    and the pieces are numbered in order, so a save's cage could name another piece). From the moment its own zone is ready it waits at most 60 game
    seconds (engine choice, `PopulationSystem.LayoutWaitSeconds`): zones are built one at a time, those with a player's characters in them first, so
    with squads all over the map and no cached meshes a neighbour can take many minutes. It is then laid on what is loaded, as the original does,
    which waits for the nest's own zone only. The items are loose ground items, laid once per camp in this world and only in a zone the
    loaded save has no file of. Its pieces are fixtures: cages, locked containers, beds (a bandit camp's Camp Beds, #362), seats and training dummies, and its turrets are manned as a town's (`FixtureRegistry.RegisterCampPiece`, `TurretManning`, #4535). A standing nest is a town for the cage finders (the status town `+0x88` of a character in it, radius 625 x 1.1:
    [economy 11.7](economy.md#117-arrest)) and for the fogman worship finder (nest markers skipped). Not modelled: the dedupe of a town's saved pieces (Meitou makes them again, not saving them).
- **Homeless squads** (area tick `FUN_1408f9240`, every 2 s, per island: the loaded zones joined by their four sides,
  `ZoneManager::_calculateIslands` `FUN_140a0a3f0`, **Verified**): the island's load (sum over its loaded sectors of intact +
  0.5 × not-intact squads, [counts](#off-screen-world) above; clamped to [0, 2] for a sector with its own town or the town flag `FUN_1408f62e0` / +0x30) is compared with `FUN_1408f5ca0`, the sum of P × `homeless spawn
  amount` over the loaded zones of the island; while below, one sector is picked by weight max(0, P × amount + 1 − load), halved when its own town stands in it (`FUN_1408f62e0`; only a
  sector the flag leaves free, e.g. Ruins), (w + 1) × 2 when its load is 0 (**Verified**, `FUN_1408f9240`), and one squad is made there (`FUN_1408f8060`) if its intact count is below P × amount, retrying other sectors when that
  fails: the draw takes each sector out of the tree and loops while `FUN_1408f8060` returns 0 (no template left, no spot `FUN_1408f50d0`, or the spot inside a town, `FUN_140926d50`; 1
  only after the squad is created; **Verified**), so one 2 s tick ends with a squad or an empty tree. Meitou: the sectors in weighted draw order without replacement, built in turn by one job until one makes a squad. The load counts a save's homeless platoons like the squads made since (`AddPlatoonLoad`; **Observed**, a local probe's hold of a save at Sho-Battai: beside its 12 saved desert squads the original made 6 in an hour, 18 in all). Sectors a town stands in never enter the pick: `Town::setup` (`FUN_1409353c0`) sets sector byte +0x30 for every sector of the
  town's zone list (or of its position), +0x31 when the Town int at +0xd8 is 1 (its type, **Observed**), unless the type (+0xd8) is 4 (Ruins) or 9 (point of interest), so a
  Ruins town does not block its sectors and a nest marker (type 8, which `setup` handles itself) does; the pick, the spot fallbacks `FUN_1408f6350` / `FUN_1408fc1a0` and
  the patrol's town branch (below) read it (**Verified**, decompile). A player town is flagged the same way: its maker `FUN_140934e10` calls
  `setup` (vtable 0x238, `TownBase::setup` in KenshiLib's headers, not overridden by `Town`) with `player_town_template` (type 1) and the
  position, so the sector it stands in is flagged (**Verified**, decompile). Meitou gives a sector
  in such a town's zone list (else its position's zone) weight 0, re-read each refill so town overrides apply (the patrol's town draw does not read the flag: it
  lists a sector's towns but nest markers, points of interest and Null, Ruins included). The sector in view is never drawn either: the draw loop redraws a sector equal to
  `DAT_142135230`, which `FUN_1408f6940` (every frame, from the zone update `FUN_140a12c70`) sets to the sector at the GameWorld +0x580 object's position (`FUN_140785f90` → `FUN_1407f2960`: its scene node;
  **Verified**). +0x580 is `DAT_142134690`, the camera focus object of [corpses](character-stats.md#corpses) (same address, **Verified**; its constructor `FUN_1407f6b30` is `PlayerInterface`).
  Meitou: weight 0 for the zone of the focus the zone loader uses (`FocusCommand`, else the first player character); a sector's load-time fill is not subject to it (engine choice), but a sector a town stands in makes none at load either (`BuildSector`, as the area tick never draws it; #1311). A squad counts in the zone it stood in last tick, one made this tick where it was made (`StandingZone`). The load-time fill (a sector's ceil(P × amount) at once, engine choice) makes no more than the island's room: the sum of P × amount over its loaded sectors less their squads, those asked for and not spawned yet and the save's homeless squads standing in them (`PopulationSystem.IslandRoom`), so a save whose homeless squads fill the island adds none (**Observed**, a save at Sho-Battai: the original made 1 squad beside its 12 saved desert squads). So a loaded sector is refilled as its squads die or walk out (**Verified** by code). The squad is given a home town: the
  sector's own town when its faction is the squad's, else the faction's nearest town, or its nearest nest when that is 9216 nearer, none
  beyond 50000 (`createRandomUnloadedSquad` → `Ownerships::setHomeTown`, KenshiLib 1ce4a16 names; **Verified** by code). It tethers the
  patrol (below). Saved homeless platoons have no `basetown`/`hometown` ([save.md](../formats/save.md)), so after a load their patrol has no home and no tether and they wander off the loaded sectors (**Observed**, KH 2026-12-04, #1969's save at Sho-Battai: the save's desert squads left the 3 x 3 block within hours and about 8 new ones were made in 6 hours). Meitou: the squads the population makes take their home at their first patrol, from where they stand (engine choice); a save's homeless platoon gets none (`SavedHomeless`).
  The maker's template source (`FUN_1408f8060`, **Verified** by disassembly of 1.0.68): `rsi` is the sector's own town (`FUN_1408f62e0`), else
  `TownList::getNearestTown` (type 10). When `rsi` is within squared 3D distance `133,772,080` (~11,566 units) of the sector and its faction is not
  the player's (`[faction+0x250] == 0`), `rsi`'s pool-2 list is offered within its free budget (`FUN_1408f7e80`). Unless `rsi` is a nest object
  (vfunc `0x270`) with a non-empty pool-2 list, the biome group's `homeless spawns` are always offered too, so a player town never disables
  `homeless spawns` in neighbouring sectors; it only blocks its own sector via `Town::setup` flag `+0x30` and pushes spots out of its radius.
  **Observed** (an hour's hold of a Rebirth save, native hooks on the tick and the maker): every pass drew the Wolf Pack Den's
  cell (the only active one with a non-zero amount; target 1, load 0) and the maker returned 0, so no homeless squad appeared. Meitou
  (`BuildSector`, load-time fill and refill): a sector whose own town is a nest with roaming squads (`OwnNest`: the nearest nest site,
  or a level-data nest town, standing in the sector and nearer than any other town) makes none of the group's squads; the nest's pool
  stays its own site's (engine choice: the sector route to it is not modelled).
- **Homeless spot and template weights** (`FUN_1408f50d0`, `FUN_1408f4d70`, `FUN_1408f7e80`, `FUN_1406b9d10`, **Verified** by decompile). The spot (also the patrol's point, same function): up to 4 x 10 tries of a random point of the
  sector, pushed out of towns (the nearest's radius x argument 5, another faction's x argument 6; no push when argument 5 is at most 0.01, `DAT_14167c310`; the radius is `getRadius`, vfunc 0x2a0, [towns](buildings-production.md#placement), not `size radius`) and, if within 1382.4 of the camera focus, away from it; accepted only when `FUN_1408f4d70` passes:
  the terrain height there (`FUN_1409b32f0`) is **not below 95** (-99, "no terrain", passes), so nothing spawns more than 5 units under the water level (100), and the
  `areasmap.tga` pixel there (1152 units a pixel, `trunc((coord + 147456) / 1152)`, the map object being built from -147456 to 147456 by `FUN_1408fb580`) is not black (black is the NONE group); then, for a loaded sector, the point is
  set to the terrain height, snapped to the navmesh from there (`FUN_1403a3ac0`, box half-extent 600, a door-and-water hit filter; the query being
  nearest-point is **Observed**, from the call shape) and refused inside a non-Ruins town or where the face data's high nibble is above 0. The navmesh covers the water, so walkability alone is not this test.
  So a spot starts on the surface nearest the terrain, not the highest. The camera push and the inside-town refusal (the nearest town by `FUN_140927f10`,
  nest markers skipped) are made only when argument 3 is set. Call sites (**Verified**, constants read from the exe): the homeless maker `FUN_1408f8060`
  passes 1, the squad's faction, 2 (`DAT_141682ad0`) and 1; the patrol point `FUN_1408fc730` 0, no faction, 1 and 1, so every town with a faction pushes
  it 1 x radius. Meitou: `PopulationWild.PlaceInSector`, `PushOut`, `InsideNearestTown` (#1311: pushed by `size radius`, 700 for a UC town of radius
  2500, Outlaw Farmers and Skimmers spawned in its streets). The town list `FUN_140927f10` walks holds the players' outposts too (the maker
  `FUN_140934e10` adds each; **Verified**, decompile), at a player town's radius ([towns](buildings-production.md#placement)). Meitou hands the
  towns the players built (`PopulationSystem.PlayerSide`, made once a tick on the main thread; a placed town's twin left out, its placed town
  standing for it) to every rule that reads that list: the push and the inside-town refusal, a sector's own town (`OwnTown`, `OwnNest`), the
  town flag (`TownZones`), a homeless squad's home (`HomeOf`), the patrol's town pick (`TownInSector`, below) and the nest layout's spots, flag
  and own-town tests (with the towns of the first look; the layout is rolled once per loaded world). So no homeless squad is made in a
  player's base or its own sector, while neighbouring sectors still spawn homeless squads as in the original, and a nest rolled then keeps out of it as the original's new nest does. Meitou (`PopulationWild.SpotGround`, sector and
  nest spots): `SpawnFloor` 95,
  `BiomeMap.IsPainted`, and a walkable surface within the stand range of the terrain (`GroundLevel`), the gate code read there; a spot with only raised
  floors over it (a ruin's storeys, a rock's top) is refused and drawn again rather than moved (engine choice), and each member is made on the ground
  surface at its own offset (`BuiltSquad.Grounded`). **Observed** headless (#731 save, `Nest of Beak Things` beside the Crater's Ancient Citadel): a
  spot under the citadel has navmesh only at 1910 and 1969 over terrain 1606.
  **Observed** in `rebirth.mod` (read from the BIOME_GROUP record and its squad reference): Venge (`55678-rebirth.mod`)
  lists Beak Squad Small (`4012-gamedata.base`) in `homeless spawns` at weight 10. A local spawn there does not require a patrol crossing a biome boundary.

  Weight of a `homeless spawns` entry: `max(0, v0 - k x n)` (times `FUN_1402dd530`, a constant 1), n = the platoons in that faction's list of that template with a squad object
  (`+0x1d8`, so loaded: an unloaded one, a nest's kept squad included, does not count) that `FUN_140793160(squad, 0)` does not pass (`FUN_1406b9d10`;
  the keep-test argument is 0, the town argument null), k = (sum of the list's v0) / (loaded zones x P x `homeless spawn amount`), the zone count being the size of the zone manager's loaded-zone map
  (`+0x168128`, read by the zone loops; Meitou divides by ceil(P x amount) instead of P x amount, since a sector makes that many at once: engine choice). So a template is held to its share v0 / sum of the loaded world's squads. Meitou: `WorldShareOf` (the squads in the world with someone alive, town residents of the same template and faction included as in the original; the zones are the active ones).
  Frequency of a kind is therefore its share of the list: on the Leviathan Coast with the user's mods the five leviathan templates are 11 of 138 (**Observed**, data).
- **Patrol task** (`Task_Patrol`, loaded; **Verified** by code and disassembly unless marked): the platoon's `PatrolInfo` (+0x1e8: biome
  group, has-home flag and home town position, sector range near/far, `patrol approaches towns`, a smell factor) is made once; the
  start sets the range to (1, 2), or (0, 1) when the platoon has a home town, then orders a move whose destination (`CharMovement`
  slot 20, mode 3) is drawn by `FUN_1408fc730` from the leader's position. So the leader walks from the first frame of its patrol (**Observed**, 1.0.65, harness `track --motion`: a
  freshly loaded Southern Hive patrol, 4 loads, already walking at 14.75 in the first frame that moved). Meitou: `PopulationSystem.PatrolWaiting`.
  The biome group is set once (**Verified**, decompile): at the spawn from the caller's group (`FUN_14057f4c0`, `FUN_140583a10` → `FUN_1407ecdc0`, which
  also writes it as the record's `map area sid` / `map area name`), at a save's load from `map area sid` (`FUN_1407ed0f0`; an empty id gives none, an
  unknown one is looked up as `1357-gamedata.base`, no record of the base data), else at the first patrol from the platoon's place (`FUN_1407ee130`); nothing sets it again, and the neighbour filter below compares with it
  (`FUN_1408fc730`), as does the fallback, which gets the same group (`FUN_1408fe0d0`), not the group the leader stands in. So a squad that chased or strayed across a region border has no neighbour of its group
  and takes the fallback (step 3), a point of its own group, and walks back. Meitou (`Squad.PatrolGroup`, `PopulationSystem.PatrolGroupOf`): a save's
  platoon's `map area sid` (an unknown id as an empty one), else the group of its wild site or of the sector it stands in at its first patrol pass
  (any loaded squad's, patrolling or not), kept with a kept wild squad and written as a new wild platoon's map area; with no neighbour of its group where it stands, `GroupSpot` (#2655: a Shem beak squad patrolled the Deadlands).
  **Observed** in the base game's `areasmap.tga` and BIOME_GROUP records (`BiomeMap`, counting sectors connected by sides or corners):
  the Great Desert has 182 connected sectors, with a maximum Chebyshev distance of 18 sectors between them. The group alone allows long patrols.
  The picker is reached only through `CharMovement::setPatrolInput` (`FUN_14065eaa0`) in mode 3, which `FUN_1405c6b30` sets when the caller passes the platoon's `PatrolInfo` (+0x1e8); the only callers that do are `Task_Patrol`'s start, update and resume (`FUN_140335fd0`, `FUN_140336120`, `FUN_140336210`, its vtable at `Task_Patrol::vftable`), while the three that pass none (`FUN_140336370`, `FUN_1403364b0`, `FUN_1403365b0`) are the town patrols; off screen uses `FUN_1407ee790` (**Verified**, Ghidra references). So every loaded character acting goal 22 PATROL walks sector to sector, homeless or not, in any package (a town guard included, bound by its home's tether below), and goals 36 Patrolling town and 216 Ransacking (`Task_PatrolTownViolent`) never do. Meitou tests the squad leader's goal (members follow; engine reading). Meitou: `PopulationSystem.PatrolStep` for the homeless sectors' squads and `PatrolLoadedSquads` for all others (a town's, a platoon's).
  1. A coin flip takes the four diagonal or the four straight neighbouring sectors; those of the same biome group with sector flag
     +0x32 clear and weight > 0 enter a cumulative pick.
  2. Weight (`FUN_1408f5ad0`): 1 for a sector whose zone is not active. Active: n = its counted platoons + 0.5 × the others (the area
     tick's sets: non-persistent platoons not homed to a nest are counted); 10 when n = 0, a flat 5 when n < 2, 1 at n = 2, 1 / n above
     (**Verified**: constants and branches of the `FUN_1408f5ad0` disassembly). Plus the zone's smell × the smell factor, but that factor
     is `blood smell mult` read from the template's bool fields, where the data never has it (it is a number), so it is always 0
     (**Verified**, [blood smell](perception.md#blood-smell)). With a home town, × 5 when the
     sector's Chebyshev distance d from the home's sector equals near or far, × 10 between, × 0 outside: a homed patrol stays within one
     sector of its home's sector, and homeless squads have one (above).
  3. With `patrol approaches towns` and the drawn sector's town flag +0x30 (above), the towns in it (`TownList::getTownsInArea`): each
     player town enters at even odds with weight 1 and each other town at 1 in 4 with weight 0.2, hostility unchecked; a drawn town's
     `getPositionForWaypoint` (`TownBase`, `FUN_140927120`, vtable +0x38) is the target. Else a placed spot in that sector
     (`FUN_1408f50d0`). With no neighbour, with no spot in the drawn sector, or with the leader off the map, `FUN_1408fc1a0` takes the
     first sector of the group's active set (in sector order, x then z: the sectors are one array, index x × 64 + z) that is not the one in
     view (the sector at the camera focus, `FUN_1407f2960`), has no town flag (+0x30) and fewer than 2 uncounted platoons (the size +0x48 of the set +0x38, "Sector and nest counts" above)
     where a spot is placed, else a spot of a random sector of the group; it ignores the tether. The caller uses the point whether or not
     the last spot was placed.
  **The town waypoint is outside the town gates** (**Verified**, decompile): `getPositionForWaypoint` (Town vtable +0x38, `FUN_140927120`) caches its point
  for 4 game hours (`TownPositionCacher`, Town +0xc0, interval +0xc8 = 4.0, `FUN_140926b30`) and, for a town with gates (vtable +0x2f0 `hasGates`: its gate set Town +0x390 is not empty), takes
  `Town::getPositionOutsideTownGates(200)` (vtable +0x290, `FUN_140929560`): one pass over the gate set (the `is gateway` buildings only,
  [dialogue](dialogue.md#conditions) DC 49), returning at the first entry that is either a gateway (`isGate`, Building slot 123) with
  `amInsideTownWalls` 0 and a door (`getDoor`), whose outer marker `doorClosedPositionOut` +0x3bc is moved 200 along the flattened, normalised
  +0x3bc − +0x3c8 (outer minus inner marker, [door markers](pathfinding.md#gate-codes)), so through the gate whatever the town's position, or another
  building that is a wall (`isAWall`) whose BUILDING record has `interior` references (`myInterior` +0x1f0, created only then by `Building::setup`
  `FUN_140551b20`), whose position is moved 200 along its position minus the town's (**Verified**, disassembly of `FUN_140929560`); the point's height
  is the ground's (`FUN_1409b3710`); a gateway inside the walls or without a door (a ruin, [locks](locks.md#doors)) is passed over, never taken as a wall; the pass has no completion test, and an unfinished building has its doors ([locks](locks.md#save-keys)), so a gate still being built gives the point; neither: the town position. A town without gates: A + (A − B) × 3 (`DAT_14168a254`; A = +0x3bc, B = +0x3c8, so 105 from the leaf)
  of the first door (`Building::getDoor`, slot 124) of the building `UtilityT::isIndoors_forWaypoint` (`FUN_1409b2ab0`) finds under the town position: the closest hit of a ray straight down from 1000 above it against
  collision group 13 alone (mask 0x2000, the `interior mask` hulls, whatever their height); the door's lock is not read; no such building or no door: the position (**Verified**, disassembly of `FUN_140927120`). So the Hub, whose gate set holds only its two `Defensive Gate IV`, gets a point beyond one of
  them while it has a door, else its town position, and Skinhouse HQ, which has no gateway building (its first wall with an interior, a `Defensive Wall IV` 3700 from its centre, is none), takes the gateless branch
  (**Verified**, the data).
  The set is a boost `unordered_set` of building handles walked from the head of its one chain (**Verified**, decompile): a new entry goes to the head unless its hash bucket
  is in use, then in front of that bucket's entries (`FUN_140293bd0`, hash `FUN_1400d2fa0` over the handle's five numbers), so the gate added last is asked first apart from such a
  collision, never the nearest. A building enters it from its set-up (slot 138: `FUN_140551b20`, a gate's `FUN_1405531d0`), and a loaded zone makes its buildings in the string order of their
  instance ids (`FUN_14036d7e0`, an ordered map), so the last built gate comes first until a load and the last id of the list after it (`240-...` comes after `1300-...`).
  Meitou loads a zone's player sites in that order too (`BuildingSave.ReadSitesAndTowns`).
  A gate's `amInsideTownWalls` is its own code, the gate-code pass's second code, its outer side's (**Verified**: `FUN_1402f03e0` gives the building the second code,
  [gate codes](pathfinding.md#gate-codes) "Applying"; `FUN_140929560` tests that, not the code under the gate's origin). **Observed** (Meitou's pass, a Meitou save of
  #1399 with the Hub's two gates stood up by The Hub Re-Established's residents, `gatecode0` 1 on both): they label [1, 0] with both origins in region 1, so the
  point is beyond the first, not the town position inside the walls (where 273 would lift the intruders 274 drops).
  274 and a doorless home's 224 ask +0x38 too, not +0x290 (**Verified**, `FUN_140335480`).
  Of the base game's 304 placed towns two take a door point: Cactus Den (its Watchtower) and Lost Armoury (its Outpost s-IV), 124 and 282 from their positions; four others stand on a building without a door (**Verified**, the merged data as Meitou lays it out).
  Meitou: `TownExit` (the patrols, the intruder errand 274, the travel rows 53 / 130, the war point and the homeward walks; placed towns by
  their level buildings in list order, a player town by its sites built or not, ruins left out (one being rebuilt too: engine choice); a gate's own code and door markers from the last labelling that listed it (`IGateRegions.SidesOf`), unknown counting as outside; with Fixes "Raids wait outside outer gates" (`World.RaidGateFix`, on by default, [optional-fixes](../optional-fixes.md#raids-activate-and-announce-inside-bases)), a player outpost prefers perimeter gates outside walls — accepting outward-facing reversed gates, skipping unsealed inner partition gates inside 0.55 × the farthest perimeter gate's distance, orienting unsealed/unlabelled gates outward, falling back to the outermost gate rather than the centre, and picking the qualifying outer gate nearest an approaching campaign's position; engine
  readings: list order for a placed town's set, a player town's sites from the last to the first, and an unlisted gate's point 200 beyond its origin away from the town position; the point is worked out on each call, not kept for 4 hours).
  A gateless town's building is `SightMap.BuildingUnder`: a placed town's from when it registers, so until its zone was loaded once the position stands; a player building once it is complete.
  The move: `CharMovement::setPatrolInput` (`FUN_14065eaa0`, vtable +0xa0) in mode 3 (a `PatrolInfo` with a biome group) draws the point
  above and sends the character to it exactly; it redraws (up to 10 times) only a point whose ground is present and below 95 when the
  byte at +0x79 of the object at Character +0x2e0 is set (a race flag, water below 95: **Observed**), else accepts it (**Verified**). The
  1250 in `FUN_1405c6b30` is the order's scatter radius, used only by the other modes (the town patrol, goal 36). **Patrol draws** there
  (**Verified**, decompile of `FUN_14065eaa0`): the destination is the order's position jittered ±radius/2 in X/Z (its Y kept), then moved to
  the closest navmesh point within 300 (`DAT_14168dc94`), the query's filter leaving out face data 3 (water) and 5 (closed door); a face of a
  building's own navmesh section (`FUN_1403a43c0` to the building) stands only when the building has an open door (`Building::hasAnOpenDoor`
  `FUN_1405499a0`: none, or one open, opening or broken) and is public (vfunc `0x290`), or its faction (`+0x10`) is the mover's own or an
  ally (`FUN_1406b2630`), or the player's (`+0x250`). A person passes the last term (Character and CharacterHuman slot 73, `0x248`, return
  null); a CharacterAnimal returns itself there and also needs its slot 101 (`FUN_1405c81d0`: its race may enter buildings, race `+0x9c`, the
  inverse of `cant enter buildings`, and its movement's `pathfind footprint radius` (`+0x364`, read from the race by `FUN_140661f90`) x its
  size (vfunc `0x390`) is under 4.5 (`DAT_1416e2bc4`), or the building is `cavernous` (`+0xc2`)) and `FUN_140547500` (the building has an
  interior object, `+0x1f0`, made only for a record with an `interior` list, whose `+0xe0` is the record's `allow animals`, `FUN_140551660`).
  So an animal strolls only into the 10 base records with `allow animals` (Ancient Citadel, Ancient Lab, Ash Dome, Black Market, Metal
  Warehouse among them; **Verified**, gamedata dump), and only a small one unless the building is cavernous. A face outside any building stands; a standing face then takes the water test above. A rejected face, or no face, draws again; no face on
  the tenth draw still sends the unmoved point; ten rejections send no move. Meitou (`AiSystem.PatrolPoint`, `MayPatrolInto`): the first of
  10 draws on walkable ground whose nearest navmesh polygon within 300 (X/Z first, the area centre's height as the tie-break; water and
  closed doors left out, `IWalkability.InteriorNear`) is outdoors or in a building passing the person's terms (`FixtureRegistry.HasOpenDoor`,
  `IsPublic`, `OwnerOf`) and, for an animal, the animal terms (`AdmitsAnimal`: both `Locks.AnimalEntry.MayEnter` and `AnimalEntry.Allows`); the walk
  goes to the drawn point. **Observed** (headless, #803 save, Sho-Battai): before, a Merchant Nomad on
  goal 36 walked into Lord Nagata's private Bughouse, the noble's guards shooed it and the noble house fought it as a trespasser; after, no
  patroller enters it. The player's term is the building's faction (vfunc `0x58`) having `+0x250` set, an alternative to `isPublic`, so
  a building of the player's faction with an open door takes anyone's patrol draws whatever its Open to public toggle; only a closed door keeps
  patrols out (**Verified**, `FUN_14065eaa0`). **Observed** (#1400 save, the Hub's bought Old Storm House `20.32:34-Newwworld-INGAME`, Private,
  its door opened by the purchase; headless, 18,000 ticks): a Vagrants Bar Thug Drunk on goal 36 walked in.
  A loaded patrol draws again when the task's update finds the move ended (`FUN_1405c6b30` mode 1 returns unless the mover reports
  idle, reached or failed), so the squad walks up to 200 outside the gate, stops, and turns to the next sector or town. Off screen a new
  point is picked within 500 of the last (`FUN_1407ee790`).
  Meitou (`PopulationHomeless.PatrolPoint`): the weights above with n the homeless squads standing in the zone and 10 for an empty active
  one (engine choice), the tether (to the squad's own town when it has one, else to the homeless home town above: `HomeCell`), the leader walking to the exact point and the next drawn within 100 of it for a loaded squad (100, looked at every 2 s: engine reading of an arrival; 500 only off screen), or once the leader's walk to it is over short of it, arrived, given up or stopped (`AiSystem.PatrolMoveOver`; meanwhile it stands), so a leader whose point has no way to it turns to the next (**Observed**, headless: with a water band between sectors, leaders that draw a point across it draw again and patrol on); with no neighbour, a point of the home's sector, else of its own (engine choice); a squad with a town of its own that no neighbour ties to draws among the neighbours with no tether, and with none takes a point of its own sector, so one that came into the world far from home patrols where it is (engine choice too: both keep such a squad round the loaded sectors). Where the sector drawn (or taken so) has no spot, `GroupSpot` is the original's fallback above; with none there either, no point is drawn that pass (the original walks to an unset one). **Observed** (#2161, headless `probe crowd` on the report's save, a Tech Hunters patrol in the open sea of zone 16.3): without the fallback the leader drew the sea sector 15.3, which has no spot, at every pass and the squad stood in deep water; with it, the first active sector of the group (15.2) gives the point and the squad swims on. That the tether's home town is the town the platoon was made out of is Meitou's reading of the home town field.
  A drawn town's point is the outside point above (`OutsideTown`: the first non-ruined `is wall gate` building with gate code 0 or unknown (unknown = outside, engine choice) or `links together` building with `interior` references, moved as [the town waypoint](#off-screen-world)); the leader walks to it and the next is drawn within 100 (the radius: engine choice).
  `patrol approaches towns` is set on 933 of 961 squad templates of the merged load order, the Starving Bandit and Dust Bandit roamers
  among them, so their patrols target NPC towns as above; no other town check was found (**Verified**, record dump).
  A Starving Bandit mob spawned just west of the Hub leaves in any direction and sometimes walks straight through the town on its first
  patrol: 1 of 9 complete original runs from one save (closest 211 to the town centre; 2026-11-15), Meitou 6 of 20 probe seeds, within chance
  (**Observed**). For an east sector point whose straight line misses the town by ~1100, both cut through it: a player ordered on the world map
  from (-47560, 1640) to the mob's spawn (-55251, 2070) passed 265 from the centre, Meitou's navmesh path ~200 on the same corners (**Observed**,
  KH 2026-11-15; the camera clamps to ~2000 from the squad, so long walks need the map: ~36 units a pixel after 12 zoom-ins).
- **Traders**: restocked only while active, when the clock passes the platoon's `inventory refresh time`; an unloaded one catches up at
  its first active tick.
- **Prisoners** (**Observed**): frozen with their platoon; sentences are absolute timestamps and release is a loaded AI task.
- **Campaigns**: [below](#campaigns); they run whether loaded or not.

### Campaigns

Raids, assaults, tax/tribute and trader visits, ally reinforcements: one `FactionWarMgr` per faction (Faction +0x88), stepped in the round
robin above. **Verified** by code (kenshi-named dump; disassembly where noted) unless marked. Save layout: [WAR_SAVESTATE](../formats/save.md#war_savestate-type-9-faction-campaigns).

**Data** (**Verified**: merged base files, 179 FACTION_CAMPAIGN records). Content is aimed at the player: raids and assaults on player
towns, hunts after story kills, visits, ally help; chains via victory/loss triggers. No NPC-town-against-NPC-town campaign exists.
- Rolled ones: a FACTION's `campaigns` list (77 links, 24 factions; ref values ignored) with `territorial triggers` (60 of them).
  `chance per day` 0.05-2 (mostly 0.1-0.5); `range near`/`range far` in tenths of a unit (e.g. 2500/9000; 50000/90000 = the whole map).
- **Observed** in the merged base records (campaign `world state` references and their NPC lists). Eyegore Assault for Tengu
  (`60456-Dialogue.mod`) requires the player-involved `NPC is NOT` alive state `60098-Dialogue.mod`, also used in dialogue.
  The Longen assault (`66527-Dialogue.mod`) and Retribution of God for Seta or Valtena (`61820-Dialogue.mod`, `1532744-Dialogue.mod`,
  `1532745-Dialogue.mod`) require an `NPC is` alive state to be false. The UC Tax Man Visit (`61061-Dialogue.mod`) requires Tengu alive
  without `player involvement`.
- `key` = the editor's `WarCampaignEnum`: 0 ASSAULT_TOWN (159), 1 CONQUER_TOWN (none), 2 DEFEND_TOWN (13: "Ally ... (trigger)"),
  3 TRADER_VISIT (7: merchant visits, crab champion).
- `travel speed loaded/unloaded` = `MoveSpeed`: WALK 0, JOG 1, RUN 2, GROUPED 3, NO_SPEED_CHANGE 4 (data mostly 4/1).
- `num forces` 2-80 (characters); `repeat limit` days (4 typical, 9999+ = once); `target population min` 0 (163) or 1-6.
- `repetition limit` (33 records) belongs to dialogue and is unread here; `lock campaign` (one DIALOGUE_LINE) is unread by the exe
  (**Observed**: no such string). `victory AI leader/others` (13) are unread: the loader builds only `pt1 AI`, `pt2 AI`, `retreat AI`.
- `inherits from` (144 records, up to 2 parents; AI packages live on BASE parents): every ancestor is applied twice, by the loader
  and again by the record reader (**Observed**). Appended lists (`squads to use`, `special leader`, victory/loss triggers) thus count an
  ancestor's entries twice (double weight); AI packages and `trigger player ally` are inherited (the child wins where set); `world state`
  merges by query. Own-record only: scalars and bools, ranges, chance, `key`, `num forces`, `faction override`, speeds, `dialog announcement`.
- `display name` names the campaign: {1} of every campaign message below and its Upcoming Events line read it through CampaignInstance slot 8
  (`FUN_1409d4af0`, called by `FUN_1409c9830` and `FUN_1409c70f0`); unset, it is "" (the string map's lookup inserts an empty value), never the record
  name (**Verified** by decompile).

**Roll** (`FUN_1409cb310`): each run updates every active campaign, then the requests, then, when the clock passes `updatetime`, sets it
to now + 6 h and, only if the faction has no active campaign and no pending request, rolls (**Verified** +6; gate **Observed**).
- Each `territorial triggers` campaign of the list with a target gets chance c; it passes when c > uniform[0,1); one passer is drawn,
  weighted by c (**Verified** by disassembly).
- c (`CampaignData::vfunc_1`), 0 on any failure: against a player-faction target, the player's living characters ≥ `target population min` and a Town
  target's level (+0x388, the save's `plevel`, below) ≥ `target tech level >=` ("-below town level"); now > last start + `repeat limit` × 24 h; world states and special leader (below); d = XZ
  distance from the faction's nearest own town to the target: f = 1 when `range far` ≤ 0 or d ≤ near × 10, 0 beyond far × 10, else
  linear from 1 to 0 between; f × `raidFrequencyMult` unless `ignores chance mults`; c = `chance per day` × 0.25 × f (**Verified**).
- Target (`CampaignData::vfunc_0`): only towns of the player faction (the faction's own town list, else `FUN_140928d60`: every town of the
  town list whose faction is the player's; by faction, not kind, so a level town whose faction is the player's is one; **Verified** by
  disassembly, GOG 1.0.68), those in the faction's `biomes` (BIOME_GROUP), else any player town;
  dropped when Town slot 70 is false, when the town has hostile occupiers (+0x128) and the campaign is not hostile, or in the faction's `no-go zones`
  unless `ignores nogo zones`. Slot 70 (`FUN_140929eb0`, **Verified**; the zone flag `FUN_140a09360` is read as loaded, **Observed**): the town's zone list has a loaded zone (else the zone at
  the town's cell), and, for a town whose faction is the player's, some member of the faction's loaded platoons has this town as its current town (Character slot 15 `FUN_1405c89b0`: the
  `+0x88` of the object at Character `+0x1a0`, the field the AI's current-town rule `FUN_1402688d0` writes from the leader, [ai](ai.md#package-classes)); a town of another faction is active when the zone test
  passes. So rolls (and redirects) only aim at a player town the player is at. Meitou: `TownActive`, the AI's `TownAt` (nearest town whose radius holds the character) for each
  player character, no zone test for a player town (its zone list is not modelled; the character keeps its own zone loaded). +0x128 is the count of the town's
  occupier set (+0x118, filled by [Package_OccupyTown](ai.md#package-classes); **Verified**: the town panel's "Hostile Occupiers:" line, `FUN_140922e60`).
- Meitou (`PopulationSystem`: `EnemyTowns`, `OfPlayerFaction`, `LevelOf`, `TownLevels`): the player's outposts and the placed towns whose faction is
  the player's are its towns in the target, gone, redirect and level tests and the dialogue target. An outpost's level is worked out live; a
  placed town's is its saved `plevel`, recalculated at the close of build mode (`BuildModeClosed`) over its level buildings the player's faction
  owns and the player's buildings within its radius. Its twin ([player-faction towns](#player-faction-towns)) is the same
  town: it has the placed town's level, and the town lists take the placed one.
- Player town level (+0x388, `FUN_14048c200`, **Verified** by code; 0 for a new outpost; recomputed when towns merge, `FUN_140931840`, and at
  the close of build mode, `FUN_1404d1870`: for the town nearest the camera focus (GameWorld +0x580) at any distance whose faction is the
  player's or whose purchase flag +0x3d0 is set, `FUN_140927e40` with 1e8; **Verified** by disassembly). Every town's state saves it as `plevel`
  and a load reads it when present (`FUN_140376b80`, `FUN_1403715c0`), so a level town keeps its level until the next recalculation. Placement-time reassessment merges overlapping same-owner towns: the larger-radius town survives (ties keep the reassessed one) and receives the other town's buildings (`FUN_14054d080`, `FUN_140931840`, `FUN_140927060`):
  over the town's buildings of the player's faction (a `BuildingFinderNearestAllies` through Town slot 89 `FUN_1408d10f0`: every key in the
  town's zones whose town is this one, kept on the faction alone (the finder's test, `FUN_1408ca5d0`, reads only the owner); the town is
  that of the object's root (`FUN_1409fb880` tests `FUN_1400f6c20`, which climbs to the root object, furniture through its interior,
  +0x238 → +0x90, to the building it stands in, and resolves the root's +0x1d0 handle), so furniture counts in its house's town whatever its
  own handle; no construction, damage or ruin test, so foundations (a placed, unbuilt site) and wrecks count; **Verified** by code) H = with
  an interior (Building +0x1f0) that are neither walls (slot 89 non-null: WallBuilding only) nor gates (slot 123: GatewayBuilding), T =
  turrets (key 12), G = gates (key 21), R = the highest research `tech level` (key 3; gamedata's Small Research Bench and Research Bench II
  to VI have 1 to 6, so any bench of 4 or more meets R > 3). The key is slot 94's
  ([classes](buildings-production.md#classes-and-functions)): `is wall gate` is 21 and `links together` 20 whatever the functionality, so
  Defensive Gate II, with no functionality, is a gate (**Verified**, vtables and gamedata). 1 when R > 1, H > 1, G > 0 or T > 3; with G > 0,
  2 when R > 3, H > 4 or T > 4, 3 when R > 3, H > 4 and T > 6. Meitou: `TownLevels.Count`, an outpost over the sites the player's faction owns whose town, else the town of the
  building they stand in (`TownLookup.MemberKey`), is the outpost, so furniture loaded with a null town handle counts in its house's outpost
  (#3043). Sources: own towns except nests (and, for
  factions with `fundamental type` 1 or `offers bounties`, villages, points of interest, prisons, slave camps); the first source in list
  order with one of its 5 nearest candidates within `range far` is the home (**Observed**).
- World states (`vfunc_2`): every `world state` query equals its val0, and no `special leader` or one with unique state 1 (**Observed**).

**Start** (`FUN_1409c9830`): home missing or disabled → the nearest own town to the target. Required men = int(`num forces` ×
`raidSizeMult`) (**Verified** by disassembly). Gathering stops once men > required (each platoon adds its living members):
1. the `special leader`'s platoon, taken as leader without any eligibility test (**Verified**, `FUN_1409c5040` / join `FUN_1409c4720`: it only returns when the platoon is already in this campaign; the free-platoon passes below do test); if not spawned, the squad template naming it `leader`, made 700 outward through the first gate or wall with an interior of its gate set (Town vfunc 0x290 with 700, `TownExit`'s rule) of the first of the faction's 4 own towns nearest the campaign's start (`FUN_140943880`), or by the sector spawn helper `FUN_1408f50d0` when the faction has no town (**Verified**).
   Of several leaders the first in list order with a registered handle leads (`FUN_1409b0b70`), whatever his unique state, a prisoner too (**Observed**). Meitou passes a prisoner over (Fixes setting "Prisoners don't lead raids", [optional fixes](../optional-fixes.md));
2. the faction's loaded platoons with no home town (its active list, Faction `+0x208`; a save's homeless platoon among them), in that list's
   order, with no distance limit;
3. for each of the 4 own towns nearest the target: the free entries of the war manager's `forces` map homed there or nowhere, then new squads drawn from `squads to use` by val0, made 700
   outward through the first gate or wall with an interior of the town's gate set (the town's position without one), or at the leader platoon's position once the campaign has a
   leader, the spot without a leader snapped by the sector spawn helper `FUN_1408f50d0` (`FUN_1409c4150`, **Verified**); up to 100 tries per town; none when the
   list is empty. No rally point or phase: the travel packages start at once and the followers converge on the leader (`GatherAndMove`'s update `FUN_1409d66d0`).

The free-platoon tests (`FactionWarMgr::getAllTheForces` `FUN_1409c5040`, **Verified**): intact (`isIntact` `FUN_1407ac7b0`), not split off
(`separated` hand empty), and the template in `squads to use` when that list is not empty (no squad-type or other test, and none when it is
empty); no idle test; step 2 does not check the platoon is free of another campaign. `forces` holds every platoon of the faction made this
session (the constructor writes squad type 2 before `setFaction` adds it, and a later change to type 1 leaves it there; `FUN_1409c44b0`), so
residents and bar squads made since the load included, plus a save's platoons saved with `sqt` 2; `FactionWarMgr::save` (`FUN_1409c6890`)
writes only entries in a campaign and `load` (`FUN_1409c9dc0`) restores only those (**Verified**). The homeless maker (`FUN_1408f8060`) gives
most homeless squads a home town, so they are drafted in step 3. The join (`FUN_1409c4720`) refuses nothing: it writes the campaign into the
platoon's `forces` entry, makes it leader when there is none, and adds its characters to the men. The end (`endCampaign` `FUN_1409d2660`,
**Verified**) sets every entry of the campaign free again and changes no platoon's home town, squad type or persistence; a start too weak to go
ends the same way, so the new squads it made stay.

A raid's squads are destroyed as they leave the world after it, so the original makes new ones for the next. With Meitou's `KeepRoamers` they live on
and are drafted again, healed for the time away but never given a limb back, so a squad out of the world that only a keep switch holds and that has a
living member with a limb lost (no prosthetic) is despawned in step 3 and a new one made in its place (`KeptMaimed`, #4912). A `special leader` is
the same person each time, as in the original, wounds and lost limbs included.

Meitou: step 2 takes the loaded sectors' homeless squads with no home town (`HomeOf`; homed at the campaign's home, engine stand-in) and step 3
the town's free roaming platoons (platoon id order), then its loaded homeless squads (squad id order; a squad's home is worked out once, at
its first patrol or draft); each joins only once the start goes
(`EnlistDrafted`), and released while loaded is a homeless squad of its sector again. Not drafted: a town's own squads and a save's homeless
platoons. `DraftNewSquad`, `NewSquad`: a walkable point within 700 of the town's centre, or of the leader platoon, outside walled regions and player outposts (engine stand-in); local server raid spawns (`DeployRaid`) also keep rally, platoon and member spots outside walled regions.

Too few: "Assault to {1} canceled due to faction weakness" (when the target is the player's), nothing else. Success: "{1} on the way to
{2}" (not hostile) or "Warning: {1} moving towards {2}", last start = now, and each `trigger player ally` campaign (needs a `faction
override`) whose faction is the player's ally (allied flag or relation ≥ 50) is requested there with no delay. No relation, war or world
state change. Drafted and new platoons stay kept while the campaign is not ended (`FUN_1407ec570`).

**Requests** (`FUN_1409c9410`): victory/loss trigger rolls, retries, ally help and DIALOGUE_LINE `trigger campaign` (to the speaker's
faction; target: talking to the player's side, the player-faction town nearest the speaker (XZ, nests excluded, `FUN_140927bb0`; any kind of town, **Verified**),
and nothing is queued when the player owns none, so a homeless player gets no dialogue campaign, e.g. no crab tournament; another party:
its platoon's ownerships' town (`FUN_1407956a0` +0x30, none included: it wins); a line with no or an unresolvable target: the speaker's current town, speaker +0x1a0 → +0x88 (**Verified** that it is the default, set first and replaced only when the target resolves as a character or squad;
that +0x88 is the current town **Observed**, as `FUN_14028a3f0` reads it); Meitou `TriggerFromDialogue`) queue a campaign with a due time, target, home and
target faction. A weighted list [v0, v1, v2] fires one entry when uniform[0,100) < Σ v2 (v2 = percent), due after uniform[v0, v1) hours
(**Verified** for dialogue by disassembly, **Observed** for the rest). `faction override` hands the request to that faction; a duplicate
(same campaign and target) pending is dropped, and an active one too unless the caller's flag is set, which a handed-over request always loses (**Verified**, `FUN_1409c9410`). A request the faction queued itself walks that faction's active campaigns in order, dropped at the first whose `trig` byte is already set, each before it having got it set meanwhile. Due requests check only world states and the leader (no chance, range, cooldown
or population); a failed start retries each run; a gone target is redirected or delayed 5-10 h; delays and starts share one counter (+0x58, **Verified**, `FUN_1409cb310`): a delay drops the request when the counter is then above 10, a start when it is then above 100 (101 start tries when never delayed)
(the 5-10 h delay is **Observed**). Gone (**Verified**, `FUN_1409cb310`): the town does not resolve, or its faction is the player's (Faction +0x250, any kind of town) and it has
occupiers while the campaign is not hostile, or it is not active (slot 70); a redirected request does nothing more that run and starts at the next. Requests can aim at NPC towns. A requested campaign joins the receiving faction's list for good.

**Phases** (`CampaignInstance::vfunc_10`, every war-manager run, loaded or not; times are game hours since the phase began):
- Any phase but ended: the leader platoon loaded with every member down → defeat.
- 0 travel: arrived strictly within 0.8 × town radius (XZ; `Town::getRadius` `FUN_140926eb0`, **Verified**: a placed town's `town radius mult` × its type base ([towns](buildings-production.md#placement), not `size radius`, which only the nest debris scatter `FUN_140938440` reads), a player town's [reassessed radius](buildings-production.md#placement), at least 1250; a nest marker is never inside, `FUN_140926d50`) or 400 of a non-town target; then the `dialog announcement` waits ([below](#campaigns)), "{1} has arrived at
  {2}", and phase 1, or straight to ended without victory or defeat when there is no `pt2 AI leader`. A loaded, non-hostile, non-DEFEND
  campaign within 1.8 × radius of a town with hostile occupiers (+0x128) is defeated at once (a trader or ally does not walk into an occupied town).
- 1 at target: victory when the leader is back in its home town (two null towns compare equal); else by `key`: ASSAULT_TOWN wins after
  4 h, earlier 0.2 h after its first fight once the fight or the standing player characters are gone and the target town has every house door open (Town slot 92 `FUN_1408cc930`:
  no building with an interior has a closed first door, state `+0x380` 0, the building's first door being its slot 124) and its walls are not locked up (slot 96 `FUN_140929820`, the rule of DC 58, [dialogue](dialogue.md#conditions); Meitou `LockSystem.GatesLockedUp`)
  (**Verified**, `FUN_1409c70f0`);
  while A > 2 and B > A / 2, nothing else is checked, over the player's characters whose current town is the target: A = those not sneaking (stealth mode and not in combat mode, `FUN_1405c9750`), B = all of them that stand (posture `+0xe0` 0, i.e. not staying low, crippled, playing dead or KO) or lie in a bed (`+0x2f8` 1), stealthed ones included (**Verified**, `FUN_1409c70f0`; Meitou `PlayersHold`, the town by radius); DEFEND_TOWN after 12 h when no hostile campaign
  against the player runs; TRADER_VISIT after 1 h unless trading (**Observed**; no base-game TRADER_VISIT record or its parent
  has a `pt2 AI`, so they go from arrival straight to phase 2, **Verified** by record dump). Then any key: defeat when < 20 % of its platoons are
  intact (the platoon flag +0x100, `FUN_1407ac7b0`: the squad-intact rule of [perception](perception.md) `FUN_1407a5be0`, recomputed only
  while loaded and kept from unload; false once `dead` +0x1f0; both saved, `intact` and `dead`, **Verified** `FUN_1407ed0f0`; a platoon with no save starts true in Meitou).
- 2 ended: removed after 3 h (platoons unmapped).
- Unloaded no fight starts, so an unloaded assault always wins at 4 h: a message and its follow-up, nothing happens to the town (the
  earlier "an empty outpost falls" reading was this).
- Redirect (`FUN_1409d62f0`, **Verified** by decompile): when the target town no longer resolves, or its faction is the player's and slot 70 is false (the player has left it),
  a timer (+0xf0, started the first time this is found, restarted after each look) lets the war manager look for a new target every 0.2 h with the campaign's target rule
  (`CampaignData::vfunc_0`, [above](#campaigns)); a different town found replaces the target ("{1} has redirected to {2}", {1} the campaign's `display name`, {2} the town) and the home stays. None found keeps the old one. Meitou:
  `PopulationCampaigns.Redirect` (no look for a campaign with no target faction, an engine choice).
- Packages: phase 0 `pt1 AI`, 1 `pt2 AI`, 2 `retreat AI`; the leader platoon uses `... leader`, others `... others` (else the leader's).
  Installed (`FUN_140272570`, **Verified**) at the platoon's next AI update: when the phase's package differs from the blackboard's override
  (+0x210) the old one is torn down (dialogue event 30 on the leader) and the new one built by its `signal func` (0 → 33 Contract_Timed),
  timed for 24 h and run ahead of the template's packages until its finished test passes (WarBase: the platoon is out of the campaign). Of the finished
  tests, the contract classes' read the 24 h (+0x218) (`Contract_Timed` `FUN_140286e10`, `Contract_DefendPlayerBase` `FUN_140289720`,
  `Campaign_DefendPlayerBase` `FUN_14028a760`); no war or retreat class's finished test reads it, so once the campaign no longer gives the package (removed, or the
  platoon unmapped) the override stays until its own test passes and a retreat outlives the campaign (**Verified**, `FUN_140272570` and each war,
  retreat and defence class's finished test; the Faction tab's "Expires in" reads the same time). Retreat and refresh
  (5) is finished once the platoon is intact (`FUN_1402871e0`, **Verified**), so an intact platoon in phase 2 has it installed and ended in the same
  walk on every visit, each time with event 30, and runs its template's packages (as the walk above runs it).
  Classes by `signal func` (**Verified**): 19 Package_WarBase (pt1 "Military Assemble leader/forces"; activate sets job 5 TRAVEL_TARGET
  for the leader, 6 TRAVEL_TARGET_FAST for the others, and the target and mission target from the campaign), 20 Package_WarAssault (pt2
  assault, slave raid, loot food; speed mode 2, the base's 4), 32 Package_WarAssault_Cannibal; retreat packages use 1 or 5 with
  `clears existing jobs` (the leader's `retreat AI`: Retreat and refresh (5) in 115 records, Casual (19), Cannibal (13) and Normal (11) Raid Retreat (1),
  parents counted; the 13 ally defences also set `retreat AI others`; the `pt2` "Loot food then run away (non violent)" is signal 0, so a 24 h
  `Contract_Timed`; **Verified** by record dump, base files merged with inheritance). Goals (**Observed**, data): pt1 leader 215 TRAVEL_TO_TARGET_PACKAGE, 143, 129 MAKE_ANNOUNCEMENT_FAST; pt1
  others 215, 15; the leader package's Squad list is 141 follow leader, 45, 58, and its Leader list is the effective leader's, the stored leader's or
  not (**Verified**: the original's role lists and scores read with the Kenshi harness's `plans` on a squad given the package); pt2 16 (attack enemies), 15, 216, 270, 276 or 131; cannibal 216, 254, 270.
  - Phase 1 has no approach of its own: the members stand where the package change finds them (the leader within 0.8 × radius) and only their goals
    take them in: 216 to a house of the target town, an outpost's too ([216](ai-tasks.md#town-goals)), 270 to a gate or wall, 276 to a cage, 131 to a
    store, 254 to a downed one, 16 and 15 at what they sense (1500 × the race's `vision range mult`, [perception](perception.md)). With none of them a
    member has only 14 and 32, and an NPC's default task is empty, so it stands (**Observed**, from the rows and [precedence](ai-tasks.md#precedence)).
    A reassessed outpost's radius is max(1250, farthest building + 200), so its stop line is at least 1000 from the centre.
    Members standing in deep water plan none of them. **Verified** in the original 1.0.65 with the [Kenshi harness](../../tools/KenshiHarness/README.md)
    (`plans --plan`, `track`) on #1682's feedback save, which Meitou wrote: a Fishmen Coast Raid on an outpost whose only gate stands on the shoreline,
    its point outside the gates in the sea. At about 55 under the water there (state 3), the leader's 216, 270, 16, 15 and 276 got plan 0, and none of the 76
    members moved during the run. Meitou does the same headless. **Observed**: two causes from the rows. Rows 4, 262 and 6 need `!me swim`, which no row
    provides, and these Fishmen carry no weapon, so 216's list B (state 5) does not hold.
  - Kidnapping (**Verified**, data query of the install's AI_PACKAGE records for task enum 254 "Find and kidnap (with cages) urgent"; 132 and 246 are in no
    base package): the leader goal list of `Cannibal Raid Retreat` (the `retreat AI leader` of "BASE Basic Invasion", "slave raider silent", its
    "non slave trade" copy and "BASE- standard cannibal raid"), `Cannibal raid assault town` (the pt2 leader of the cannibal raid), `Cannibals at home`, the squad
    goals of `Cannibal patrol map (short range)` and `Assault and kidnap` (a DIALOGUE_LINE's `delivery AI package`, a field the exe never reads, so that
    package never runs: [carry-loot](carry-loot.md#32-goals-and-their-target-finders)). So raiders (bandit invasions, slave raiders,
    cannibals) kidnap when their leader retreats from a raid, cannibals also during their assault, on patrol and at home. The task (254, final state 153 got a
    victim, then 154 put the carried one in a cage) needs a free squad member to lift a downed one and a cage of its faction. The target is the nearest
    down, uncarried, uncaged, non-animal character of the sensed classes (and, unlike rescue, a sleeper in a bed). Not every raid kidnaps: the Dust Bandit "Invasion with demands" and the Hive, Ninja and Crab
    raids retreat with other packages (**Verified**, same query). The retreat package's mission town is the platoon's home town, else the nearest town of its
    faction ([ai, prisoner packages](ai.md#prisoner-and-slaver-packages)); what the captors then do: [ai-tasks](ai-tasks.md#prisoner-fate-and-slave-rows). Meitou:
    [kidnapping](../simulation.md#kidnapping), [captives](../simulation.md#captives).
  - Enemies: the base package, in a hostile campaign's phase 1, tags each seen target-faction character with squad memory 4 (TEMP_ENEMY,
    as DA 21); WarAssault tags every seen character except animals (Character vfunc 0x248), those of another town (the town hands differ; none passes) and those of factions with
    `not real` (+0x1d0) set or `fundamental type` (+0x34) 8, Bandit (**Verified**, `FUN_14028a3f0`; [sensing hooks](ai.md#package-classes)). Meitou `AggroSystem.WarEnemy`.
  - Cannibal (`FUN_14028fdf0`, the package's update, **Verified**): per platoon running the package, not per campaign. It counts its own squad's members with `+0x348` set (carrying) and
    keeps its own start stamp (package `+0xb0`): set at the first carrier, zeroed again when nobody carries or the platoon has no squad. With a carrier, the campaign record of that platoon
    goes to phase 2 (time stamped, `+0xc0` = 2) at 3 carriers or when the stamp's age in clock hours x 60 is above 15 (strictly; hours **Observed**). Meitou `PopulationCampaigns.CannibalsLoaded`.
  - Dialogue (`FUN_140680560`, **Verified**): DA 37 sets phase 1 (2 without a pt2 leader package), DA 38 phase 2, DA 39 phase 3, which no
    phase handles (only a leader wipe ends it; the data never uses DA 39).
  - Attacked on the march (`FUN_140999c30`, from `AI::underMeleeAttack` with the victim's fight off and the shot handler with its fight off and
    not getting up, [being targeted](combat.md#fight-lifecycle-and-orders); **Verified**, decompile): when the victim's platoon's campaign is in
    phase 0, its target is a town, the attacker's [status town](carry-loot.md#the-status-town) is that town and the attacker is of the town's
    faction, the campaign goes to phase 1 (2 without a pt2 leader package) as DA 37 does. So a target town's turrets, archers or fighters start
    a gathering raid early. Meitou `PopulationSystem.MarcherAttacked`.
- Moving: unloaded, the leader (TRAVEL_TARGET) and the others (TRAVEL_TARGET_FAST) travel to the package's target hand (`FUN_140269b60`, as
  under a contract above); only when that hand does not resolve do they read `FUN_140269cd0`, which with an override returns its mission town, and
  the war classes' start sets that to the campaign's target for every platoon (**Verified**, `FUN_1407ee790` jobs 5 and 6 try `FUN_140269b60`
  first); speeds as the unloaded step above.
  Loaded (`GatherAndMove`, **Verified**): each run the leader's trail gains its position when over 150 from the newest point (seeded with slots + 1
  points within ±100; slots 5, or N + 1 past N platoons) and drops its oldest while longer than N; follower i's point is i × slots × 150 / N back
  along it, measured from the leader platoon's own position, the last segment extended past the oldest point (`FUN_1409d5990`, `FUN_1409d6070`).
  Task 215 TRAVEL_TO_TARGET_PACKAGE ("Mission formation", `Task_TravelToMissionTarget_ArmyFormation`, vtable `0x1416be120`; **Verified** by disassembly of
  its TaskData registration and of `FUN_140349e70`): desire a constant 1.0 (AI slot 57), no target finder, flags 0x61, list A 131 `atPackageTarget`,
  list B !26. Only the Leader roles of the pt1 packages list it, so in each platoon its squad leader runs it and the members follow their squad
  leader. Its update: the destination is the platoon's package target turned into a position (`FUN_14079d390`): a hand that resolves gives the resolved
  object's position, only an unset or unresolved one the point stored beside it; the character is ordered there. Outside a campaign the speed mode is the
  package's (+0x18), else the task's own. In a campaign without a leader character: speed mode 1. With one: 100 or more from the destination JOG
  (mode 1); nearer, a straight move at it at the campaign leader's current speed (× 0.9 under 70). The campaign leader (CampaignInstance slot 5 `FUN_140285820`, **Verified**: the leader platoon's
  effective leader `FUN_140792b90`, its squad leader while not down and out of bed and cage, else the cached backup, else its first member not down in a
  loaded zone) uses `travel speed loaded` while every intact platoon (loaded,
  or unloaded on job 5/6) is within 6000 of the leader platoon (`FUN_1409c3910`; a loaded platoon whose members are all down, Platoon vfunc 0x30
  `FUN_140998b00` on the `Platoon` vtable `0x141718808` (its RTTI in the exe; `0x1416e2e08` is `ActivePlatoon`, the +0x1d8 part), does not count; off screen the job is the campaign's slot 12 `FUN_1409d4cc0`, which
  `FUN_1407ee790` asks first, so 5 for the lead platoon and 6 for the others, and loading drops the off-screen part, +0x1e0, `FUN_1407ebdf0`;
  **Verified**, decompile; Meitou `MissionFormation.ColumnTogether`), else stops within 8294.4 of its destination (plain distance), else
  walks; its task is done when its movement arrives, and it is finished at once for the campaign leader (`FUN_140349de0`), so the scorer drops it once
  131 holds; a follower's never finishes on its own. Speed modes: WALK default, JOG 55, RUN and GROUPED 999 (no cap), NO_SPEED_CHANGE unchanged
  (the mode setter writes nothing for 4): each update first gives every member, the campaign leader too, the pace above (mode 1 at 100 or more), then the leader's own, so its NO_SPEED_CHANGE is a
  jog at 55 whatever its speed was before (**Verified**, disassembly of `FUN_140349e70` and `FUN_140665150`).
  The campaign leader's package target is the campaign's town, so it walks to the town's waypoint point (Town vfunc 0x38, `FUN_140927120`, cached
  on a timer, [the town waypoint](#off-screen-world)): for a town with gates 200 outward through the first entry of its gate set that is a gate outside the walls or a
  wall with an interior (vfunc 0x290 with 200, `TownExit`), else 3 × (A − B) beyond the first door of the building under the town's position, else that position. 131 reads the same point and holds within 250 of it, so coming from inside the town the leader stops at the gate and announces there.
  **Verified** in the original 1.0.65 with the [Kenshi harness](../../tools/KenshiHarness/README.md) on #1735's feedback save (a Western Hive "Merchant Hive visit
  (materials)" at the player's outpost, its only gateway an unfinished Defensive Gate II at about -41610,54947, the caravan in the town south of it): the Hive
  Caravan Boss walked under goal 129 with act 215 to about -41601,54932 and announced there; Meitou headless, -41606,54928. A follower platoon's mission target is
  the leader platoon's own hand with a zero point (`FUN_1409d5020`), which the war class's mission-target slot pairs with its trail point
  (`FUN_14028fb10`); the hand resolver (`FUN_140284510`) finds a kind-0x22 hand through the platoon list and refuses a platoon for kind 1
  (**Verified**). The war start copies that hand once, and the platoon is not saved with it: a load runs the start again (`FUN_140272c20` installs the
  saved `contractjob` through `FUN_140272240`). A follower's 131 (`FUN_140506d30`) always holds: the target's character flag (+0x2c, set by
  `FUN_14028fb10` only for kind 1) is clear, so the hand is looked up as a town (`FUN_140792980`, the towns' list) and none is found; with its finished
  test false its 215 is never dropped. Where a hand no longer resolves, campaign slot 21 (`FUN_1409d5990`) gives the point: without a current lead
  the asker's own position, for the lead the campaign target's point (`FUN_1409b65d0`), else its trail point (its own position on an empty trail)
  (**Verified**). Meitou (`AiSystem.ActFormation`, `MissionFormation`; the campaign leader is `MissionFormation.LeaderOf`, and 215's finished test
  `MissionFormation.LeadsCampaign`, #1702, which asks inline the question of `Character::isLeadingAWarCampaign`): the lead platoon's members walk to the target town's own point (a nest's centre),
  the others to the lead platoon's position (`Platoon.Position`, one look old), the fallback as above (`PopulationSystem.TrailAim`); a member's pace
  inside 100 is capped by `CharacterCold.PaceCap` = the campaign leader's last velocity, × 0.9 under 70, only while 215 runs (reading the speed value as
  the velocity is an engine reading). Off screen the leader travels to the target (for a gated player outpost, its outer gate) and the followers to their trail points (`MoveCampaigns`; the
  trail point is measured from the trail's newest point and stops at its oldest). With `World.RaidGateFix` on, `AtPackageTarget` tests the leader's `WarPoint` and refuses characters inside sealed walls, and `Arrived` also accepts standing within 250 of a gated player outpost's outer gate.
- Announcement (task 129 `Task_MakeAnnouncement` in the pt1 leader package, update `FUN_140355770`, **Verified**): 129 needs the leader not down (!101:
  the platoon's stored leader +0xa0 is unset, carried or ragdolled (`FUN_1407d1440`), unconscious, dead or crippled, `FUN_140997c70`, **Verified**; so
  one standing in for it never announces; **Verified** in the original with the Kenshi harness: the stand-in's 129 scores 1.0 with no plan while
  the leader rides awake on a squad mate, so the raid waits; Meitou's fix puts him down, [carry](carry-loot.md), #1702)
  and at the package target (131 `atPackageTarget`, [TaskData](ai-tasks.md)); list A is 76 `isMessageDelivered` ([StateType ids](ai-tasks.md#statetype-ids)).
  Each run's first update posts "{1} has arrived at {2}" for a town target (its +0x7a; a new run is a new task, so a repeat posts it again). With the
  leader within 2500 of the camera and a target-faction member within 2500 of it (`FUN_140354990`), `dialog announcement` fires as event 2
  ANNOUNCEMENT with no target (`FUN_140685750`; its start cuts the camera to the leader, [dialogue](dialogue.md#ambient-conversations)) and sets +0x78. While +0x78 is set the update waits for the conversation's end (+0x79,
  `FUN_140671c60`); then with `FUN_140673830(dialogue, 2)` true the run is finished (slot 4 `FUN_140333f60`) and the plan step ends it, else +0x78
  is cleared and it announces again. A fresh 129 never passes the scorer's done test (slot 4 false), so it can be planned again.
  **Observed** (Kenshi harness, 1.0.65, issue #1735's save: a Western Hive materials caravan at the player's outpost, camera on its leader; three
  talks ending in the trade reply, one run left alone): once delivered the leader did not announce again; its goal turned 128 Retreating
  (phase 2, the retreat package) 9 to 44 frames after the reply, and left alone after "Why are you ignoring us, no-hives?", the chain's last
  lines ("We hope you don't starve...", none with an effect) going on while it retreated; the war manager's cursor lapped 103 factions there (one
  a frame). What keeps a fresh 129 from announcing first is not worked out. Meitou, whose think takes 129 up anew within ticks, keeps that
  outcome: an announcement asked while the campaign has left phase 0
  for a phase with a package of its own, or waits in phase 0 with its lead platoon arrived and the leader's message delivered, is not said, so
  the war manager's next turn ends the wait (`PopulationSystem.AnnouncementOver`).
  Meitou, on a server: a campaign whose enemy is a played faction with no player connected does not wait for the announcement (no camera of that
  faction can hear it, and the wait kept its faction's war manager from starting anything against the other clans, #2522); it goes on as one
  whose announcement was delivered (`PopulationSystem.NobodyToHear`).
  The announcement is for every clan on that faction's side (itself, permanent allies, coalition mates; `PopulationSystem.IsAnnouncedTo`, engine
  choice): the camera and the character near the leader may be any of theirs. It waited for the owner alone, so a raid stood at the gate of a
  base whose owner was elsewhere while allies had come to defend it (#3965).
- **The phase-0 wait** (`FUN_1409c70f0`, **Verified**): with a `dialog announcement` (`FUN_1409c6fc0`) the campaign stays in phase 0 until the lead
  platoon's effective leader (`FUN_14079aea0`) exists and `FUN_140673830(its dialogue, 2)` is true, with no time limit and no "has arrived" line of its
  own; an unloaded leader platoon resolves no leader character (**Observed**), so it waits. So a talk with the leader holds phase 0 until it ends.
  A target town that no longer resolves counts as reached (**Verified**, the same function: the radius test is skipped and no arrival line is
  said). In Meitou its leader platoon stays where it is until the redirect has looked for another town, and the campaign ends (phase 2, outcome
  `NoAssault`) when there is none (`PopulationSystem.Redirect`, engine choice: the original waits for the announcement or assaults no town).
  Platoon slot 25 (`FUN_1409c4570`) sets a phase-0 campaign of the platoon to phase 2, its phase start now; the conversation end's call
  (`FUN_140674830`, events 1 and 2) goes through slot 22 of the object at the speaker's ActivePlatoon `+0x78`, which is `FUN_1407f22f0`
  (returns null) in 1.0.68's `Platoon` vtable (**Observed**: that object is a `Platoon` by RTTI in 1.0.65 with `kh peek`; `FUN_140791b10`'s
  return is not in the decompile).
  Without an announcement the war manager posts the line itself and moves on, unless `FUN_140672a30(the leader's dialogue, 2)` (its +0x1a0 entry
  for event 2) is set. Meitou: `AiSystem.ActAnnounce` / `SendAnnouncements` -> `PopulationSystem.Announce`, `TaskFinished.AnnouncementOver`,
  `PopulationSystem.LeaderDelivered`; the no-announcement branch's +0x1a0 test is not built. A campaign member is talked to
  (event 1) like any NPC; without a pending `interrupt` only a talker in a campaign is refused ([firing an event](dialogue.md#firing-an-event)).
  "Invasion with demands" (data): the announcement sets the negotiation as `interrupt`; paying 2000 (DA 8 + DA 38) retreats and requests it
  again in 42-56 h; refusing is DA 37 (attack); stabbing the speaker is DA 21 + DA 38 and the "EXTRA ANGRY" campaign in 20-50 h.

**End effects** (the only callees): victory: "{1} against {2} has ended" (hostile) and one `victory trigger` roll. Defeat: "{1} was defeated
on their way to {2}" (not hostile), "{1} against {2} has been defeated" (its leader fought a player squad) or "{1} to {2} has failed"; a
`loss trigger` roll when it reached the town or fought the player, else a hostile one is requested again in uniform[40, 96) h. No relation,
world state, ownership, building or town state changes; looting or occupation are only what the loaded `pt2` packages do. In
every message {1} is the campaign's name and {2} the target town's (the cancel message has only {1}; **Observed**).

### 9. Settings and constants that matter

| Name | Value | Effect |
| --- | --- | --- |
| `Squad size multiplier` (`settings.cfg`) | 1 | M in 5.1 |
| `Global population multiplier` | 1 | P in 6.2 |
| `npc range` | settings.cfg value | relevance range, see [game-loop.md](game-loop.md) |
| `raidFrequencyMult` / `raidSizeMult` (`settings.cfg`; options "Town raid events: frequency" 0.25-3, "size" 0.25-4) | 1 | campaign roll chance; required men = int(`num forces` × size) ([campaigns](#campaigns)) |
| CONSTANTS `max squads` / `max squad size` / `max faction size` | 10 / 20 / 30 | stored by the constants loader (`FUN_14086b2b0`; the squad screen reads them as `DAT_142133f4c` / `DAT_142133f48`); enforced by the squads screen (ADD SQUAD, portrait drops, [ui-screens.md](ui-screens.md#squads-tab)) and recruiting ([dialogue.md](dialogue.md)) (**Observed**). Meitou: Advanced settings sliders (`Max squads`, `Max squad size`, `Max faction size`, 1-2048 with a hairline at the 256 Squad Limit mods' 256, `BodyOptions`) override them live when set |
| area tick | 2 s scaled | 6.2 |
| min distance of a homeless spawn from the player | 1382.4 | 6.2 |

- **Member placement does not snap to the ground** (**Verified**, `FUN_1405ca680`, `FUN_14065e940`, `FUN_14065e870`, `FUN_140145e50`): placing a squad member stores the position in `+0x48` and calls the movement's vfunc `0xb8`, which rejects a non-finite position and otherwise stores it as given and hands it to the nav agent (it finds the nearest nav polygon for it and does not move the character). No walkable snap; walls are handled only by `FUN_1404ffad0`'s "tried to spawn inside walls!" log and the player-town re-placement. Meitou places members on the walkable ground of the spot it picked (engine choice).

## Unknowns

- Nest respawn delay after "wiped out", the default of `DAT_142133588` (the Number of nests multiplier option; **Unknown**, the exe image holds zeros there), the rule that makes `TownPopulationManager::vfunc_4`
  declare a town wiped out (**Observed** gates: roaming pool cap <= 3 and <= 25 roaming members).
- Campaigns: TownBase slots 92 / 96, the disabled-town flag, what besides the two calls recomputes the town level,
  the "fought a player squad" test, the A* road cost, whether spawned campaign squads are `persistent`.
- Unique characters: the `Character +0x279 & 7` gate and the 0.1 roll against a town list at platoon unload, platoon +0xac, the unit of
  `replacement time` (constant 2618.18 from `FUN_14066cd50`), UNIQUE_SQUAD_TEMPLATE `persistent` use,
  the polarity of the import handle test; other readers of `unique` (`FUN_14067b070` dialogue conditions, `FUN_1407609e0` / `FUN_140761550`) not opened.

## Expression reference

- Changing relations: `value += delta`

## Evidence index

Evidence scopes below apply only to their named sources/checks.

- 3.1 Storage (**Observed**)
- 3.2 Initial values (**Verified**)
- 3.3 Thresholds (**Verified**: -30 and 50 appear in the predicate functions, in the threshold-message function `FUN_1406b28f0` and in the declare-war gate `FUN_1406b3000`; re-read independently)
- 3.4 Changing relations (**Observed**; the event table cross-checked with the dialogue action numbers)
- 3.5 Relation event sources (**Observed**: decompile of every slot-5 call site found; `faction importance` **Verified** by probe)
- 5.1 Counts and layout (**Observed**; two functions share the count rules, see the sentinel note)
- 5.2 Procedural squads from a FACTION_TEMPLATE (**Observed**)
- Campaigns: `FUN_1409cb310` (roll), `CampaignData::vfunc_0/1/2` (`1409c5e80`, `1409c5740`, `1409c4ed0`), loaders `read_chance_per_day_n9`
  `1409c8bd0` / `read_is_hostile_n11` `1409c7e40` / `read_campaigns_n3` `1409cabd0`, start `FUN_1409c9830` with `uses_leader` `1409c5040` and
  `FUN_1409c4150`, requests `FUN_1409c9410` / `FUN_1409d27a0`, instance update `CampaignInstance::vfunc_10` `1409c70f0`, end `vfunc_2` / `vfunc_3`,
  redirect `FUN_1409d62f0`, town gates `FUN_140929eb0` (slot 70), `FUN_14048c200` (level), `FUN_140922e60` (occupiers), Town constructor `FUN_140934ae0`; enum names
  from the editor (`WarCampaignEnum`, `MoveSpeed`); data census with a throwaway tool over the merged base files
- Unique characters: manager `FUN_140354560` / `FUN_140349950`, gate `FUN_1405836e0`, transitions `FUN_1407a6200`, `FUN_140330600`, `FUN_140680560`,
  `FUN_1405cf470`, `FUN_1409a8120`, `FUN_1404ff760`, `FUN_1409a8970`, queries `FUN_1409a7e00`, `FUN_1409c4ed0`, `FUN_1409c5040`; special squads
  `FUN_1402ddc90`, `FUN_1402dd680`, `FUN_1402de9b0`, `FUN_14057c6f0`; save `FUN_1409a8660` / `FUN_1409aa270`, `FUN_1402deea0` / `FUN_1402df0c0`;
  `fcs.def` texts; throwaway survey of the merged base files and census of 9 saves (302 usedUniques entries, 3,502 PLATOON records)
