# Save games

A save is a folder of FCS containers plus portrait PNG, not one blob. **Verified:** a sample base-game save
(70 files, Kenshi1.0.68) and three later base-game saves round-trip through FcsReader/Writer; (checked when written; the real-save tests were removed).
Early-sample absence does not establish absence in later/modded saves. Sources: SaveManager,
SaveFileSystem, GameDataContainer and named binary functions in the evidence/table references.

## File format

Usual header: int32 type15, nextId, recordCount, ordinary FCS records; no mod metadata/checksum.
The CAMERA `version` string is game version. Type17 editor-written platoon files also occur, and a `quick.save`
edited in an editor can carry a type 16/17 header (**Observed**, #1490: not type 15, yet Meitou's 15..17 reader loads it); every reader (the launcher's
`SaveModList` included) accepts 15..17 with their real header/sizes/flags rather than forcing type15. [FCS layout](fcs-mod.md).

**Verified/Observed in later saves:** preserve invalid UTF-8 bytes (every FCS string is lossless,
[fcs-mod](fcs-mod.md#strings)), and exact NaN/denormal float bits. TERRAIN_DECALS IDs can be binary int32
in a string slot. Record string IDs reflect quick/platoon/zone origin and `-INGAME-S<hex type>`;
do not infer numeric ID universally from StringId. Handles have C/CS/I/S/type components;
join by handle and instance slot, not row position. Slots can be sparse; char-count can lag.

`SaveGame.ChildCountSize`: byteSize=child count for instanced INVENTORY_STATE/INVENTORY_ITEM_STATE,
instanced ITEM_PLACEMENT_GROUP, quick.save INSTANCE_COLLECTION and zone1-itemlist; zero for
platoon collections, zone0-buildinglist, BIOMES, town/list and decals. Editor-written type17
uses actual byte sizes. Preserve trailers and unknown records/fields/instances losslessly.

**Rejected files.** A save's files go through the game-data loader, which fails only on a file that does not open or whose type is
outside 8..17 ([fcs-mod](fcs-mod.md#files-that-fail-to-load)); the load goes on (**Verified**, decompile 1.0.68):
- Platoon file: activation's slot 9 (`FUN_140795b30`) calls slot 6 (`FUN_14036d7e0`), which loads the file (slot 1 `FUN_14036b660` →
  `FUN_14036b5d0` → `FUN_1406c29a0`) and on a failure makes nothing from it: the squad is loaded with no characters, its loaded flag (+8) left clear.
  The members are made in that call, and a save writes the whole member list (`FUN_1404ff5a0`, **Verified**, decompile): a squad that just came in is saved with everyone.
- Zone file: `FUN_1409ffad0` stores the failure in ZoneMapContent +0xA8, as for a zone with no file, and makes the zone with that flag.

Both are read only when the platoon or zone is made in the session, and a save rewrites neither file otherwise (**Verified**, decompile 1.0.68):
an unloaded platoon's file is written only with its loaded flag set (`FUN_14036bad0`), an active one's only when it has members or +0xe8
(`FUN_1404ff410` → `FUN_14036bc90`); the PLATOON record is rewritten from the kept state either way (`FUN_140372ef0`). The save's copy step
(`FUN_140473720` queues, `FUN_140472ac0` → `FUN_1404726a0` → `CopyFileW`): into the loaded save's own folder, the working folder over it; into
another folder, the working folder, then the loaded save's folder without overwriting (fail-if-exists). So a file the session did not rewrite
reaches the new save byte for byte. An NPC platoon made with no members is declared dead on its next step, unless its template `regenerates`
and its town is not `ded` (then remade at its next activation, [declareDead](../game/factions-squads-towns.md)); a zone made fresh is written
from its state. Meitou: a save's platoon whose characters all left the world or joined other squads (recruited, split off) and that does
not regenerate is declared dead and left out of the next save (`PopulationRoaming.RemoveWiped`), so the load
after does not make it afresh from its template.

Meitou: `SaveGame.Load` keeps a platoon or zone file whose type is outside 8..17, that is under 4 bytes, or that does not parse
(`FcsFormatException`, such as types 8..14 or damage further in) in `RejectedFiles`, adds the `Problems` entry
"File rejected, loaded as none (...): <name>" and loads the platoon or zone as having no file: a zone as fresh, a platoon by
the no-file rules of [NPC platoons](#npc-platoons-meitou-mapping) (not made as an empty squad; a player one is not loaded). A write carries each
rejected file on unchanged (`SaveGame.CarriedRejects`) while a PLATOON record without a file still names it, or while its zone has no file
(a visited zone gets a fresh one, [Zone files](#zone-files)); a carried zone the CAMERA `zones` list named stays in it. The game logs the
`Problems` entries as `load      save: ...`.

**Observed** (one user save): 703 of 1362 `.platoon` and 287 of 407 `.zone` files are zero bytes for their whole
length (type 0) at an ordinary size; `quick.save` is whole, and 62 of them have a twin of the same size and write time, whole, in an
earlier save of the playthrough. **Verified** (headless `probe <save> wars resave <folder>`, then the folders compared): 942 files rejected
(655 platoon files named by a record, 287 zone files; the other 48 zero-filled platoon files no record names), all 942 written back byte for
byte, the 222 rejected zones the CAMERA list named still in it, the 655 PLATOON records with the same `content file` and `char count`.

## Folder and state mapping

User location `%LOCALAPPDATA%/kenshi/save/<name>` when User-save-location1, otherwise install/save.
`quick.save`: CAMERA/global clock/camera, factions/wars/relations, town state, research, biomes,
decals, platoon index and redirect records. `platoon/<faction>_<counter>.platoon`: squad and
character state, stats/medical/appearance/inventory, equipment and AI. `zone/zone.X.Y.zone`:
buildings/loose items layered over base placements by instance ID. `portraits_texture.png`:
2048² RGBA, 128px cells; exact serial/index selection remains unknown.

**Verified:** later CAMERA zone lists use hexadecimal keys in X-outer grid order; folders can
contain an extra zone not listed. Wars pair with factions by `faction`/gamedata StringId, not
position. Content-file `platoon/` alone means no platoon file, not an empty filename error.
Every GAMESTATE_BUILDING uses its zone container C, CS11111 and a listed slot. Overlay retains
base placements and saved targets for IDs present in both.

**Research** (RESEARCH record in `quick.save`, **Verified**: five sample saves): float `num finished`, strings `finished<k>` (RESEARCH ids in the
order finished; every sample holds only `finished0` = `5359-gamedata.base`), float `num currents` (0); in progress, strings `current<k>` and floats
`current prog<k>`, and `paid<k>` (**Observed**, [research](../game/buildings-production.md#research)). Meitou (`Saving/ResearchSave`) round-trips all of them,
mapping original-game repetition copy ids (`<id>.<j+1>`, j >= 1) on load and writing them on save;
progress of research taken off the queue is not saved (as the original).

<a id="variables"></a>**Variables** (BFrizz's Extra Extensions, [dialogue](../game/dialogue.md#variables); **Observed**: the plugin's source and
disassembly, `FUN_1406c0750` / `FUN_1406bf780` / `FUN_1406c0840` read by disassembly): its `FactionManager::saveGameState` hook (`FUN_140375210`)
copies every VARIABLE record (type 1000) of the game data into `quick.save` (`createNewData` with the record's own string id and name, then
`updateFrom`: all its fields, `value` as it now is). `saveGame` (`FUN_140375360`) empties its container first (`clearButDontDestroyPlatoons`),
so each save holds each variable once. Its `GameWorld::loadAllPlatoons` hook (`FUN_1409eee70`, called only by `loadGame`, not by an import)
merges each saved VARIABLE over the game data's record of the same type and id (`updateData`; a saved one the data lacks is dropped). Meitou
(`Saving/VariableSave`): the same; a capture drops the copied save's VARIABLE records and writes the data's last, each under the next number;
an import drops them, so the data's values apply (Better Banking's page: "Importing your save will reset all variables").

**Blueprint items** (**Verified**: 1954 INVENTORY_ITEM_STATEs in the owner's saves): `base data sid` is the look ITEM (`BLUEPRINT_ITEM`,
`BLUEPRINT_ITEM_ARMOUR`, ...), `company sid` = `material sid` = the RESEARCH id, `item function` 11. Meitou (`SavedKit`) rebuilds them from the research.

**Item material** (**Observed**: all 3101 ITEMs the characters carry in four saves the original 1.0.68 made, and Building Material in a storage;
ITEMs a Meitou save brought in keep the "" they were loaded with when the original saves them again): an ITEM's
`material sid` is the MATERIAL_SPECS_CLOTHING its record's `material` list names (`Item_Atlas_ottos` for first aid kits, ration packs and Building
Material); "" when the list is empty. No record of the base game lists more than one; for a mod's that does, Meitou takes the one the item's
icon is drawn with (`ItemIcons.MaterialOf`). Items of different material never share a stack (`Inventory.SameStack`; the original's likeness test
`FUN_14075d510`, [units, stacks and traders](../game/economy.md#units-stacks-and-traders)), so a Meitou ITEM takes its material when made
(`ItemFactory`). Engine choice: one loaded with "" (a Meitou save from before) takes it too (`SavedKit`), where the original keeps the "".

**Item function** saved is the constructed value, not the record's: a weapon 5, armour 6, container 4, food of one charge 0 ([item construction](../game/economy.md#units-stacks-and-traders), **Verified** in the constructors, not checked against a save).

**Terrain decals** (TERRAIN_DECALS in `quick.save`, **Verified**: two saves, writer `FUN_1408de5d0`): int `total`; one instance per cell copy of a decal
([blood decals](../game/blood-decals.md)), id = the 1-based counter as raw int32 bytes, target `-`, the 24-byte `DecalInfo` in the seven position/rotation
floats as raw bits: x = local X | local Z << 16 (shorts, 1/1000 of the 288-unit cell), y = half width | half height << 16 (size × texels × 10),
z = rotation (short, rad × 1000), qw = colour ABGR, qx = cell key, qy = type | variant << 8, qz = life (a real float); the upper 16 bits of z and qy are 0 in both.
Meitou (`SaveDecals`) reads it into the blood store on load and writes the store back on save, bit-identical for both saves (**Verified**, read → write → read in a
scratch harness; pinned by `SaveReadTests`); with `Blood` off the loaded record is kept as it was. Meitou-only keys on the same record hold the `bloodsurfaces` marks (`SaveSurfaceDecals`): per mark i from 0, vec3 `meitou sd<i>` (centre), vec4 `meitou sdS<i>` (angle, size, life left, 0), ints `meitou sdK<i>` (type | variant << 8 | floor << 16) and `meitou sdC<i>` (colour ABGR); read until a centre is missing; the original ignores them (keys are read by name).

**Player-built buildings** (Meitou `Saving/BuildingSave`): an instance in the zone's `0-buildinglist` with id `<n>-zone<X>.<Y>-INGAME` and a
GAMESTATE_BUILDING `<id>-S23` carrying `name`, `owner faction ID`, `floornum`, `destroyed`, `flags`, `is complete`, `pause`, `construction progress`,
`<i>construction mats`, `world Y pos`, `handle`, `isInsideBuilding` (key set from the original's writer `FUN_1405547f0`, **Verified** by code).
The list is not always the position's zone: the original lists a piece in its house's zone, also where the house reaches over the border, and
the piece's `handle` names that zone's container (**Observed** in two saves of the original: ten pieces of a house listed in 20.32 stand in
20.33, #493; 14 of a house listed in 20.32 stand in 21.32, #4756). Its state, inventory and items are in the file that lists it, so Meitou reads them
by that zone (`BuildSite.LoadedKey`). It lists a site in a building in that building's file, whichever zone the site stands in
(`TownLookup.FileZoneOf`), any other in the file that listed it, which keeps its handle and all that names it; a new site outdoors, or one moved to
another zone since the load, goes to its position's zone. A save lists a site once: entries in other files are dropped, and
on load a copy outside the position's zone loses to one inside it.
**Verified** live (1.0.65, a Longhouse across a zone border): furniture listed in the zone beside its house's shows at first, but the original saves it into the
house's file and leaves the old entry, so the next load has each piece and its contents twice. When the furniture's zone loads before its house's (the squad on that
side), the pieces are gone at once with their contents, and stay gone.
A site of a faction no player plays (what stands in a house sold back to its city) keeps the player's `owner faction ID` and names its owner in
the string `meitou site owner`; without the key it is the player's.
**Observed**, native 1.0.68 authored-fixture load/save: an outdoor player placement's raw instance Y is a terrain offset (0 places it on
the ground), while `world Y pos` is absolute; supplying the terrain height in both fields doubles its loaded height.
Indoors, `player furniture Y offset` is child world Y minus the parent's origin Y (**Verified**, native writer; **Observed**, 185 saved
interiors). Zero makes the loader use raw instance Y as the parent-relative offset instead (**Observed**, eight authored placements
crossing raw encodings and offsets on two floors). Nonzero offsets preserve placement independently of raw instance Y; zero with an
absolute raw Y raises furniture by that absolute value. Meitou writes both indoor height fields parent-relative, outdoor instance Y
relative to the building ground or the building it is mounted on, and reads absolute `world Y pos` back for its own buildings; the original never reads it ([placement height](zones.md#placement-height)). Native save output can have absolute indoor instance Y.
**Observed**, native 1.0.68 load/save of eight placements written by Meitou: offsets 0, -1.5, 8 and 32 all retained their exact parent-relative heights.
Its doors get the door keys of [locks](../game/locks.md#save-keys), each door's own `construction progress<i>` and `is complete<i>` among
them: the original writes every door of every building, unfinished ones too (**Verified**, `FUN_140552320`; its quicksave of an unfinished
Small Shack holds the door's keys), and loads a door whose `construction progress<i>` is missing at progress 0. Meitou writes a finished
building's registered doors, and an unfinished one's doors as whole (their target, complete). Meitou-only `meitou parent` (instance id) names a parent the handle cannot;
of several level buildings with that id (it is unique only within a zone) the nearest to the site (`TownLookup.HostKeyOf`).

**Machine inventory sections** (Meitou `Saving/MachineSave`). A building's items lie in one INVENTORY_STATE, in the sections its class makes when
it is set up from its data (vtable slot 139; **Verified** by decompile, the names from the literals "in" `1416b19dc`, "out" `14168a268`, "in1"
`141694a78` and "backpack_content"):
- `in1`, `in2`, ...: input k (from 0, one per `consumes` entry) is `in` + (k + 1), never `in0`: production, farm, generator, wind generator, rain
  collector and torture buildings (`FUN_14029e7b0`), a crafting bench's ingredient sections (`FUN_1402b9aa0`).
- `out`: the output (the same two functions).
- `in1`: a furnace's grid (`FUN_14029f980`).
- `backpack_content`: the `storage size` grid of every building with `has inventory`, made by the base constructor (`FUN_1402a0900` calls
  `FUN_140554530`) before a producer adds its sections; a storage building looks it up to apply `limit inventory` (`FUN_1402a30d0`). Storage,
  research, turret and light buildings make no other section (their slot 139 `FUN_14029e460`).

**Observed**, `section` values of all item records in the zone files of an original save (one with 68 mods): `backpack_content` 20186, empty (items on
the ground) 1893, `out` 93, `in1` 59, `in2` 12, `main` 3 (placed items, listed by no INVENTORY_STATE of the file), no `in0`. Meitou writes these names for player and town machines (its grid `main` saved as `backpack_content`). Migration: older Meitou wrote a player
building's INVENTORY_STATE `<site>-inventory` with inputs `in0`, `in1`, ... and the grid as `main`. Meitou now marks that record with the Meitou bool
`meitou original sections` (true); a `<site>-inventory` without it, or any building inventory holding an `in0` item, is read with inputs from `in0`,
every other one from `in1`; grid items load from `backpack_content` and from `main`. The next save rewrites the inventory with the original's names.
A machine writes into the INVENTORY_STATE its building lists, also the original's own whatever its id (**Observed**, the same save: a Shop
Counter's `425867-zone28.29-INGAME`), a new `<site>-inventory` only when it lists none; a machine whose items are those its saved inventory
loaded leaves that record as it was, with any items the load could not place. A saved item that no longer fits its cell goes to the next free
cells and what finds no room is lost, as in the original's loader ([loading a saved inventory](../game/ui-screens.md#6-inventory-trade-dialogue-build)).
A player storage's put and take priorities (Meitou's setting) are the GAMESTATE_BUILDING ints `meitou put priority` and `meitou take priority`
(`StoragePriority` numbers, Forbidden -3 to Critical 4), written only when not Normal (0); a missing or unknown value reads as Normal (`Saving/MachineSave`). A player storage marked as shop stock (`Machine.ShopStock`) has the GAMESTATE_BUILDING bool `meitou shop stock` (true), written only when set (`Saving/MachineSave`). A player building's own name (Meitou's
Rename) is the GAMESTATE_BUILDING string `meitou custom name`, written only when set; `name` keeps the record's name (`Saving/BuildingSave`).
A tier V defensive wall, wall piece or gate has the GAMESTATE_BUILDING bool `meitou full size`: whether it stands at the scale 1 of before v0.54.0.
Without the key its size is told by its joints ([stock buildings](../game/buildings-production.md), `Saving/FullSizeWalls`).
A player building marked for [public use](../simulation.md#public-use) has the GAMESTATE_BUILDING bool `meitou public use` (true), written only when
set; a missing key reads as private (`Saving/BuildingSave`). A town building kept intact across an override takeover by a code mod
(`ApplyTownBuildings`) has the GAMESTATE_BUILDING bool `meitou kept building` (true), written only while kept (`Locks/FixtureRegistry.Ruins`).
**Observed** (headless, that save under the install's load order, which lacks all 68 of its mods): saves 1, 2 and 3 of an unchanged load write
the same 183 zone files byte for byte; the first keeps every inventory and item record of the buildings it keeps and drops, with their inventories,
the 166 player buildings whose BUILDING the data lacks, as the original does ([placement](../game/buildings-production.md#placement)).

**Town machines** (Meitou `Saving/TownMachineSave`, [NPC town machines](../game/buildings-production.md#npc-town-machines)): as the original, a town building's machine writes `resource mult`, `production amount`, `consumption amount-<k>` and a farm's [farm keys](../game/buildings-production.md#farming) into the building's GAMESTATE_BUILDING of its zone file, and its items (machine inventory sections above) into the INVENTORY_STATE the building's instance lists, a new one `<n>-zone<X>.<Y>-INGAME` listed first ([production](../game/buildings-production.md#production) save keys); not the power keys (a town's generators are not its machines) nor the status (not saved, a load starts at 2). A machine reads them back when it is made (its town registering), so the original's NPC mine states load too. A layout object's machine (a house's battery bank, refinery or hydroponic farm, [layout objects](../game/buildings-production.md#npc-town-machines)) uses the original's own entry for that object: the building-list entry of its record within 1 unit of it (**Observed**: one game's Stack Battery Bank entry `10406-zone20.28-INGAME` stands at Meitou's placement of the house's Power Station layout), read only from a zone that loads (not `imported`), with `power on` and `batterycharge` for a battery bank (`FUN_1402a1750`), and written back into that entry with `batterycharge`; **Observed** (headless, that game): a capture with the bank's charge set writes only that float of the entry, and a load reads it back. A bench's queue is read back too. A machine with no entry (a house without `serialised interior`: the original makes that interior again from its layout) that is no longer as it was made has its house's interior written for it ([zone files](#zone-files), `MachineSave.Differs`: items, a started unit, a drawn input, a bench's queue, a farm's harvested plants; not a farm's growth or a bank's charge alone). Any other saves nothing and loads new, its banks empty, and so does a ruin's or a bought house's (a save removes their entries) and one of a house the player's faction owns; CAMERA keys naming a layout object are dropped. A machine whose building has no state record in the save keeps Meitou-only keys on CAMERA, which older Meitou saves wrote for every town machine and which are still read before the first tick: string `meitou tm<i>` (the building's run-time key), int `meitou tm<i> st` (status), float `meitou tm<i> out` (progress), int `meitou tm<i> outn` (output items), int `meitou tm<i> in<k>` and float `meitou tm<i> lv<k>` (items and level of input k); a farm's as float `meitou tm<i> pg` (`plant growth`), `pd` (`plant death`), `ps` (`plant start`), `pt` (`save time`) and int `ph` (`plants harvested`), the plants set as a player farm's load sets them (a save without them keeps the random start); a key naming no town building is dropped.

**Rock machines** (Meitou `Saving/RockMachineSave`, #596): a worked rock (a natural site, [rocks](../game/buildings-production.md#resources)) has no zone state, so its machine is Meitou-only keys on CAMERA: string `meitou rock<i>` (the natural site id), bool `meitou rock<i> own` (claimed by the player's faction), int `meitou rock<i> town` (player town number, absent: none), ints `meitou rock<i> outpost` and `meitou rock<i> outpost serial` (the container and serial of that town's handle, read before the number: a load numbers the towns anew), and the town machines' `st`, `out`, `outn`, `in<k>`, `lv<k>`. Read back before the first tick; the machine waits for the foliage to place its rock again. An id naming no rock BUILDING is dropped.

**Platoon mission town** (Meitou key `meitou mission town` on a roaming or stored platoon record: the TOWN id of the town its package was taking it to when it left the world, absent: none; read back as `Platoon.Target`, which a TRAVEL_TARGET stand-in heads for).

**Roaming mark** (Meitou key `meitou roams`, a bool on a platoon record, absent on a town's own platoon): the platoon roamed when Meitou saved it, and the load makes it a roaming platoon again whatever `currentPackage` says (`SaveLoader.Travels`). A loaded platoon's `currentPackage` is the package it runs, which for a caravan stopped in a town is a bar package whose off-screen job is to stay home; without the mark the load would take such a platoon for its base town's own squad. It is written for every platoon that is not a town's own when saved, a wild one and a captive squad split off its town's squad included. A save of the original has no mark and is classified by the engine rule as before; the original ignores the key.

**Split mark** (Meitou key `meitou split off`, a bool on a platoon record, absent: none): the platoon was split off another. The `separated` hand says so too, but is written null once the platoon it names is gone; with the mark such a platoon still counts as split off after a load (`PopulationSystem.SplitOff`), so a freed slave with no squad to go back to leaves with the area ([simulation](../simulation.md) "Knocked out stay"). A save from before the mark has only the hand. The original ignores the key.

**Guest mark** (Meitou key `meitou guest`, a bool on a platoon record, absent: none): a code mod moved the platoon to another town as a guest
(`PopulationSystem.RehomePlatoon`, [modding](../modding.md) "Town overrides"); its `basetown` and `hometown` name the host town (with `meitou basetown`
set) and it has no `homebuilding`. While unloaded its position is at the host and vec3 `meitou guest anchor` (x, 0, z) is the platoon place its
characters' saved places belong to (at the old town), read back as the anchor so they come to the host with it (a squad a code
mod drafted has the anchor out of the world too, `meitou mod spawn`). Read back as `Platoon.Guest`: never
refused as a replaced town's platoon and not counted as the host's own squads. **Town override pending** (Meitou bool `meitou override pending` on a
town's state, absent: none): the town changed version but its new residents are not made yet (`SiteState.Repopulate`, [simulation](../simulation.md)
"Town overrides"); written with Towns change far away on, or for a change made away from a zone's load, and read back as such a change. **Guest
residents** (Meitou strings on a town's state, absent: none; [modding](../modding.md) "Town overrides"): `meitou guest residents` is the manifest id of
the code mod that lets other factions' residents into the player's town, `meitou guest excluded` the faction string ids it keeps out, `|` between
them (`GuestResidents`); read back before any town is housed, and released at a load without that mod. The original ignores these keys.

**Town claims** (Meitou keys on a town's state, absent: none; [modding](../modding.md) "Town claims"): string `meitou claim` is the manifest id of
the code mod that claims the town; beside it, each only when claimed, strings `meitou claim faction` (a FACTION or clan id), `meitou claim
residents`, `meitou claim default resident`, `meitou claim bar squads` and `meitou claim roaming squads` (`v0,v1,v2,id` entries with `|` between
them, "" an empty list), bool `meitou claim residents override`, and bool `meitou claim furnished` when the homes were laid out for the claimed
squads, so a load does it again. `faction` is then the claimed owner, but a clan's town keeps the version's, as the original knows no clan, and the
town's buildings then name no `owner faction ID` (they are the town's owner's). Bool `meitou given apart from town` on a building's state: the human
owner of its town bought it, took it over or had it before the town (`Locks/GivenBuildings`), so it stays its when a claim takes the town away. Bool
`meitou superseded` on a platoon's: a claim made others in its place while it was in the world, away from its town, so it goes instead of coming
back. An import with "Dead NPCs" keeps the claim, as does one with "Buildings" of a town that is the player's by it; any other drops it and gives
`faction` back. The original ignores these keys.

**Cleared camps** (Meitou, absent: none; [simulation](../simulation.md) "Town claims"): string `meitou cleared camps` on a town's state, the
buildings (their instance keys, `centre` for the town's own) whose residents' camp the town's owner or the mod claiming it cleared, `|` between them
(`TownCamps`). An import with "Dead NPCs" keeps it. The original ignores the key.

**Building record** (Meitou keys on a registered town building's GAMESTATE_BUILDING, [locks](../game/locks.md#building-record)): int `meitou designation`, string `meitou template` (the last assigned SQUAD_TEMPLATE id, absent: none) and the stored public byte as `is public day`; a state without them is a building with no record yet.

**Town-house repair** (Meitou): the original zone instance's GAMESTATE_BUILDING stores `destroyed`, `is complete`,
`pause`, `construction progress`, `<i>construction mats` and ownership. Bool `meitou town construction` keeps it distinct
from a new player-built instance, including after completion; the loader registers its construction state when the town activates.
No extra instance or outpost is created. **Verified** by `HouseRepairTests` against The Hub's original ruined Storm House
and a save/read round trip. Persistent job targets use its zone-qualified identity; queued work orders are saved as the [order queue](#order-queue).
**Building condition** (Meitou float `meitou condition` on a town building's GAMESTATE_BUILDING, absent: whole): the condition 0 to 1 code mods'
damage left (`FixtureRegistry.Condition`, [modding](../modding.md) "Damaging town buildings"), written for every building with one below 1 and
dropped from the others; 0 with `destroyed` true is a ruin a mod made. Bool `meitou stood up` (absent: false) marks a ruin a mod stood up:
its saved `destroyed` false then holds, as a repair's does (`FixtureRegistry.SavedDestroyed`); dropped when it is ruined again. **Verified** by
`TownBuildingDamageTests` (save/read round trips). The original ignores both keys.
**Bought or taken over**: a level building a human faction bought or was given, in this session or an earlier one, is written with `destroyed` as it
is now, also once it is back with its city: a town override can have stood it up since its record was written. A rebuild site goes with the house to
its city (Meitou bool `meitou town construction`, with `construction progress`, `is complete` and `<i>construction mats`), and a load makes it again
for the city too, also in a replaced town (`FixtureRegistry.ChangedSince`). When a town override or a code mod sets the building's ruin state the site
ends, and the next save has a finished building: the bool dropped, progress and materials full (`FixtureRegistry.WriteEndedRebuilds`).

**Taken over** (Meitou bool `meitou taken over` on a GAMESTATE_BUILDING, absent: none): a code mod gave the player the building with its contents
(`FixtureRegistry.TakeOverBuilding`, [modding](../modding.md) "Taking over buildings"). Written with the owner, door owners, `sell home` false and a null
`residents` link as for a bought house; the loader registers it as the player's property (any building, not only a house) and keeps its interior, where a
player owner alone counts as a bought, emptied house. **Verified** by `BuildingTakeOverTests` (save/read round trip). The original ignores the key.
Some level buildings (lights, market stalls, fences) have instance ids of the placed pattern `<n>-zone<X>.<Y>-INGAME` (**Observed**, base game); the
key keeps a taken-over one from being read, or removed, as a placed building.
Its layout names are written as they are now (`interior layout name`, `exterior layout name`), and when a town change chose the faction whose building
swaps furnished it, that faction's id as `meitou furniture owner` (Meitou string, absent: the level's; dropped once no human faction has the building):
containers, locks and beds are keyed by each piece's running number after the swaps, and a human faction's building gets no residents to choose it
from again. A level ruin that was stood up and taken over loads standing. **Verified** by `TownOverrideSaveTests` (save/read
round trips, synthetic town).

Save runtime state, derive definitions/race/gear/material/terrain from merged base/mod data,
regenerate unsaved foliage/weather particles. Reused declared type IDs do not imply declared
field schema: ITEM, ITEM_PLACEMENT_GROUP, STATS, RESEARCH and BIOMES have saved-state keys.
Record tables below define the relationships and surveyed keys; use [character-stats](../game/character-stats.md),
[economy](../game/economy.md), [AI](../game/ai.md) for field semantics.

## Save/load contract

SaveFileSystem writes through working folders and queues file work; save completion and load
must synchronize with it. Save requests, autosave/quicksave/import and ordered global/platoon/zone
loading are scoped by the binary references. Meitou: `Meitou.Data.Save` folder readers/writers,
`SaveGame.ChildCountSize`, `SaveZone.Overlay`, `Meitou.Simulation.Saving` capture/load mapping.
Capture at a boundary; read/write on workers; replace the active world only after successful load.
[Simulation save coverage](../simulation.md#saves) lists un-restored state.

## Compatibility exceptions

Do not normalize string bytes, NaNs, zero/non-size byteSize, sparse slots or unknown key sets.
Optional character keys include shaved/psts/TI/dat/sentence/sheath/floor; optional platoon keys
include mission/owned/campaign/tags/inventory-refresh-time/slave. Optional town/nest and MEDICAL
limbs keys vary. Test record keys against surveyed saves, retain extension fields, and preserve
editor-authored files. Original acceptance of a save synthesized from scratch is unverified.

An item worn in a code mod's [equipment slot](../modding.md#registration-surface) is saved with the slot's name as its `section`. Loaded
without that mod, a character's item in a section it has no slot for is auto-added to its grids (`SavedKit.Fits`).

A code mod's [skill](../modding.md#registration-surface) level is a float `meitou skill <id>` in the character's STATS record, written only
once a level was set. Every such key is read back and saved again, so a save keeps the levels of mods not loaded now. **Observed**
(2026-11-15, a scratch `WriteSave` / `ReadSave` round trip).

A code mod's [status effect](../modding.md#registration-surface) on a character is a float `meitou effect <id>` in its STATS record, the ticks left
(-1: until removed), and `meitou effect stacks <id>` when it has more than one stack. A character that had any writes its record's `meitou effect`
keys afresh at each save (a record copied from the loaded save loses those of effects that ended), so the keys are there only while an effect
is on. Every such key is read back and saved again, so a save keeps the effects of mods not loaded now. **Observed** (2026-11-18, a scratch
`WriteSave` / `ReadSave` round trip: ticks, stacks and -1 kept; an effect that ended after the read left no key in the same record).

**STATS record keys** (the character's STATS record, `CharacterSaveRecord.Stats`): every STATS record of 27 vanilla saves (15,470
records, `%LOCALAPPDATA%\kenshi\save`, none with a `meitou` key) holds the same 44 floats, the game's own keys: `armour smith`, `arrow defence`,
`assassin`, `athletics`, `attack`, `bluff`, `blunt`, `bow`, `bow smith`, `climbing`, `cooking`, `defence`, `dexterity`, `doctor`, `dodge`,
`endurance`, `engineer`, `farming`, `ff`, `free attribute points`, `hackers`, `heavy weapons`, `katana`, `labouring`, `lockpicking`, `mass combat`,
`medic`, `perception`, `poles`, `robotics`, `sabres`, `science`, `stealth`, `strength`, `survival`, `swimming`, `thievery`, `toughness2`,
`tracking`, `turrets`, `unarmed`, `warrior spirit`, `weapon smith`, `xp`; no int, bool, string or other key. **Verified** (2026-11-24, a scratch
survey reading each save's `platoon/*.platoon`). Other floats come from plugins: `kills`, `kos`, `limbs` (KillCounter, in 10,054 records) and
`NIT_ambidexterity` (175). Meitou's writer covers the stat fields and [legacy keys](../game/character-stats.md#the-stat-list) and keeps the others of
a loaded record; `bluff`, `climbing`, `doctor` and `tracking` are not written for a new character (**Observed**, `CharacterStats.WriteSave`,
`LegacyStats.Keys`).

### Where saves live

| Setting / path | Meaning |
| --- | --- |
| `%LOCALAPPDATA%\kenshi\save\<name>\` | **Verified** (`save.log` paths, and the sample is there). Used when `settings.cfg` `User save location=1` (default 1) |
| `<steamapps>/compatdata/233860/pfx/drive_c/users/steamuser/AppData/Local/kenshi/save/<name>/` | The same per-user folder when the game runs through Proton on Linux (the prefix's `%LOCALAPPDATA%`). **Observed** (user report). `GameInstall.UserSaveDirectories` lists it for a Steam install |
| `<prefix>/drive_c/users/<user>/AppData/Local/kenshi/save/<name>/` | The same folder in another Wine prefix: Heroic's `winePrefix` for the GOG game (**Verified** on a Heroic prefix: the saves are under `users/steamuser`, `users/<login>` links to it; the install sits outside the prefix and the prefix's registry names it). `GameInstall.UserSaveDirectories` lists it for the prefixes that hold the install (`GameInstallSources.PrefixesOf`: inside its `drive_c`, or named by its registry) |
| `<install>\save\<name>\` | Legacy location, when the key is 0. **Observed** (`FUN_1403e84f0`): if the key is missing from `settings.cfg` and the install-relative save folder already holds saves (`FUN_14036b680` lists saves; presumably in the install-relative folder, since the setting is not applied yet) the game keeps using the install folder (sets 0); otherwise 1. The UI text: "Save games to user directory instead of the kenshi install path" |
| `settings.cfg` `continue=<name>` | The save the "Continue" button loads (`FUN_140914c40`; the name is read at start-up, `FUN_1403e84f0`, and emptied when its `quick.save` is missing, `FUN_14047af50`); written after every save request that succeeds (kind 1 in `FUN_14047c310`, whatever the silent flag in +0xA4): the Save window, the quicksave key (`FUN_140788100` case `0xe`, name "quicksave") and the autosave (`FUN_14047be70`, "autosave0".."autosave2") all set it, so it names the last save the game wrote. The dispatcher copies the name into the manager and writes `continue=` only for kind 1, so a load, import or new game request does not (**Verified**, `FUN_14047c310`); whether `loadGame` itself (`FUN_140373f00`) changes the manager's in-memory name is **Unknown**. In the sample it names that save itself |
| `settings.cfg` `autosaveindex` | Autosave slot counter (see [Autosave](#autosave-fun_14047be70)); absent in the sample (no autosave happened) |
| `<install>\save.log` | Log of the save file system (**Verified**: the sample's saves are all logged). In the install folder even when saves are in the user folder |

### Folder layout

| Item | Status |
| --- | --- |
| `.save`, `.platoon`, `.zone` all parse with `FcsReader` as file type 15 | **Verified** (70/70 files of the sample, to the exact end of records; `.zone` and `quick.save` have a trailer, below) |
| `portraits_texture.png` | **Verified** 2048 x 2048, 8-bit RGBA (PNG header). **Observed** (`FUN_140414380`): cells of 128 px, 16 x 16 portraits, class `PortraitImage`; written with the save. GAMESTATE_CHARACTER `portrait_serial` / `portrait_index` select the cell  |
| Platoon file name | **Verified** (56/56): `<faction name>_<n>.platoon` where `<n>` is a per-faction counter; the PLATOON record's `content file` is `platoon/<platoon stringID>.platoon`. **Verified** (`FUN_140372ef0` through `FUN_1409b4610`): of the name only the text after its last `/` or `\` is used, so a faction name with a slash (pt_BR's gender token, "Escolhid/OA3/ de Kral") names the file ` de Kral_<n>.platoon` and no folder, while `platoon stringID` keeps the whole name. Meitou: a new platoon's `<n>` skips every name a platoon already has with case ignored (`SaveBuilder.IsPlatoonNameTaken`), as names that differ only by case are one file on Windows and macOS (clans `Sand` and `sand`, #3872); `SaveFolder` finds a file as spelled, else with case ignored |
| Zone file name | **Verified** (13/13 and by `FUN_14036c070`): `zone.<X>.<Y>.zone`, X and Y the zone grid indices ([terrain.md](terrain.md#world-coordinates)) |

### Folder layout - layout/example

```
<name>/
  quick.save                 global state                      (1 file, 2.26 MB in the sample)
  portraits_texture.png      character portrait atlas          (2048 x 2048 RGBA)
  platoon/<faction>_<n>.platoon   one file per squad           (56 files, 6-120 KB)
  zone/zone.<X>.<Y>.zone     one file per loaded zone          (13 files, 2 KB - 1.4 MB)
  meitou-mods/<id>.dat       Meitou only: code-mod state       (see Mod data)
  meitou-mods/_kenshilua.dat  Meitou only: KenshiLua mods' data (see Mod data)
  meitou-mods/environment.json  Meitou only: code mods in use  (see Mod data)
  meitou-mods/character-ids.json  Meitou only: characters' lasting ids  (see Character ids)
  meitou-factions/           Meitou only: clans, squads, mode  (see Clans)
  meitou-terrain.dat         Meitou only: terrain patches      (see Terrain patches)
  meitou-maps.dat            Meitou only: map patches          (see Map patches)
  meitou-loot-recovery.json  Meitou only: lost blueprint recovery ([loot-recovery](../game/loot-recovery.md#recovery))
  meitou-house-market.json   Meitou only: house market, eminent domain, leases, shop counters  (see House market)
  meitou-screenshot.png      Meitou only: save preview (<=640x360 PNG, ignored by original)
```

Meitou's writable save root also supports real playthrough subfolders (directories without `quick.save`, scanned up to 4 levels deep by `SaveCatalog.Scan` / `SaveCatalog.ScanGroups`; temporary `_current*` and `*.old` folders are skipped).
Meitou writes a save into `_current<N>` beside its slot, with a `.meitou-claim` file in it until every file is written (`SaveWriter`). A game that stops in the middle of a write leaves that folder behind, as large as a save; the next write beside it deletes the ones whose claim is over an hour old (engine choice).

### Mod data

Meitou only ([modding](../modding.md)): each code mod with saveable systems gets `meitou-mods/<manifest id>.dat`, written with the
save's other files into the working folder and moved with them. Layout, little-endian: magic `MTMD` (uint32 `0x444D544D`), format
version (int32 1), entry count (int32), then per entry the system name (7-bit length-prefixed UTF-8, as .NET `BinaryWriter`), the data
length (int32) and the mod's bytes. A mod that claimed world states ([modding](../modding.md), "World states") also gets the file, with a last
entry `meitou world states`: format (int32 1), count (int32), then per value the WORLD_EVENT_STATE string id (as `BinaryWriter`) and the value
(byte 0 or 1), in string id order. The entries before it are what a mod without claims would get (the present systems'), except that
where such a mod would keep its file (no saveable system in the world, or a failed write) the file's entries of systems the mod still
registers are kept. A loaded save keeps the files of mods not loaded now, and a save made from it writes them again.
An import (`SaveImport.Filter`) builds a new save without them, so mods start fresh there.
The KenshiLua mods share one such file, `meitou-mods/_kenshilua.dat` (no code mod's name: a manifest id starts with a letter or digit), with an entry
a mod under its `mods.cfg` name, in name order: what its serialise handlers wrote ([Lua save data](../simulation.md#lua-save-data)) as a UTF-8 JSON
object of the maps `values`, `sdata`, `idata`, `fdata`, `bdata` and `vecdata`, empty ones left out, at most 256 KB. A mod that wrote nothing has no
entry, and without an entry there is no file, so a save made without Lua mods is what it was. The entries of Lua mods not enabled now are written
again; without any Lua mod the file is kept like the other mods' files.
`meitou-mods/environment.json` (not a sidecar: only `.dat` names are) records the code mods the save was made with: UTF-8 JSON
`{ "format": 1, "gameVersion": "<Meitou tag>", "mods": [{ "id", "version"?, "name" }] }`, mods in load order
([dependencies](../modding-dependencies.md#saves)).
**Observed** (2026-11-04, a scratch save written and read back, win-x64).

### Weapon blood

Meitou only (optional "Blood on weapons and gear", [blood-decals.md](../game/blood-decals.md#on-weapons-and-gear-meitou)): `meitou-weapon-blood.json` at the save folder's root, written with the other files (`SaveWeaponBlood`, `SaveGame.WeaponBlood`), kept by a clone, not a field of any original file. UTF-8 JSON `{ "format": 1, "weapons": [ { "hand": [type, C, CS, I, S], "amount", "wet", "colour": [r, g, b], "back", "worn": [8 levels] } ] }`: `hand` is the character's save handle (the identity that survives a load), `amount` 0..1, `wet` 0..1, `colour` the victim's blood (0..1), `worn` (optional) the stain the character's worn items keep on each of the body's first 8 parts (0..1). An entry with only worn stains has an amount of 0; an entry with neither is dropped. Older files have no `worn` and read as before, and older builds skip it. Missing, unreadable or another format reads as no entries. **Observed** (2026-11-12, a scratch save written and read back, win-x64).

### Terrain patches

Meitou only ([terrain patches](../game/terrain-patches.md)): `meitou-terrain.dat` at the save folder's root, written with the other files
(`SaveTerrainPatches`, `SaveGame.TerrainPatches`) only while a patch is in force; a clone keeps it. Little-endian: magic `MTRP`, format (int32 1),
patch count (int32, at most 4096), then each patch in force order: the id's UTF-8 byte count (int32, 1..1024) and bytes, first column, first row,
columns and rows (int32 each, sides 1..2049, inside the heightmap), whether every sample applies (byte 1 or 0), the raw samples (uint16 each,
row-major), and when not every one applies a bit per sample (row-major, lowest bit first) marking those that do. Missing reads as no
patches; unreadable or another format loads none, with a note.

### Map patches

Meitou only ([map patches](../game/map-patches.md)): `meitou-maps.dat` at the save folder's root, written with the other files
(`SaveMapPatches`, `SaveGame.MapPatches`) only while a map patch is in force; a clone keeps it. Little-endian: magic `MMAP`, format (int32 1),
patch count (int32, at most 4096 per map), then each map's patches in force order, paint, biome, area: the kind (byte, 0 paint, 1 biome, 2 area),
the id's UTF-8 byte count (int32, 1..1024) and bytes, a biome patch's BIOMES string id the same way, first column, first row, columns and rows
(int32 each, inside the map's grid), whether every sample applies (byte 1 or 0), the samples (uint32 each, row-major), and when not every one
applies a bit per sample (row-major, lowest bit first) marking those that do. Missing reads as no patches; unreadable or another format loads
none, with a note.

### Dead ends

Meitou only ([group travel](../game/group-travel.md#dead-ends)): `meitou-dead-ends.dat` at the save folder's root, written with the other files
(`SaveDeadEnds`, `SaveGame.DeadEnds`) only when there are any; a clone keeps it. Little-endian: magic `MTDE`, format (int32 1), the terrain grid's
cells per side, step count (at most 200000) and road count (at most 2000) (int32 each), then the steps: the grid cell times 4 plus the direction (int32) and the
smallest radius stopped (float32); then the roads: the end reached and the point it should lead to (3 float32 each) and the radius (float32).
Missing reads as none; unreadable, another format or another grid loads none.

### Character ids

Meitou only ([modding](../modding.md#registration-surface) "Character ids"): `meitou-mods/character-ids.json`, written with the other files
(`SaveLastingIds`, `SaveGame.LastingIds`) only once a code mod asked for a character's id, the server's [vendor respawn](../simulation.md#vendor-respawn-meitou-only)
noted a vanished vendor by one, or the loaded save had the file; not a field of any
original file. UTF-8 JSON `{ "format": 1, "prefix": p, "next": n, "characters": [ { "hand": [type, C, CS, I, S], "id", "record", "tags" } ] }`:
`hand` the character's handle in this save, `id` its lasting id, `record` the string id of the CHARACTER record it was made from, `tags` (only when
it has some) an object of the code mods' tags on it, mod id to tag in ordinal order ([modding](../modding.md#registration-surface) "Character
tags"; on read a tag that is not a non-empty string, or has an empty mod id, is dropped alone), `prefix` the high half of new ids and `next` the
counter their low half continues from. The capture writes each character with an id under the handle it just wrote it with (a
character that changed squads has a new handle), then the loaded file's entries whose characters the save keeps unchanged with the same record (an
NPC platoon never made); an entry whose handle the save no longer holds is dropped, an id or handle appears
once, and the prefix and counter are always written. On load an entry is taken only when its handle names a character of the save made from its
record, and the counter goes past every id in the file. A missing file reads as no ids; a file that is not JSON of this format reads as none with a
load note, and a malformed entry or one repeating a handle or id is dropped alone. **Observed** (2026-11-17, win-x64, a scratch program on
`Meitou.Data`): a save read, five entries added, written with `SaveGame.Write` and read back gives the same entries, prefix and counter, each handle
naming a character of the reloaded save; a hand-made file with a non-object entry, a text handle part, a repeated id, a repeated handle and an id of
0 keeps only its two good entries.

### Clans

**Engine**, Meitou only ([players](../simulation.md#players)): `meitou-factions/` at the save folder's root (`SaveFolder.ClansDirectory`, `SaveClans`,
`SaveGame.Clans`), written with the other files only while the game has a clan, a player id bound to a faction, is in the `FreeClans` mode, has mutual war on
or has a faction whose owner is not the host's seat or that has leaders
(otherwise the save is byte for byte what it was without clans); kept out of `meitou-mods/` (that is per code mod) and copied by a clone. The original's files (`quick.save`, `platoon/`,
`zone/`) never name a clan or hold a clan's character. Three parts:

- `factions.json`: UTF-8 JSON `{ "format": 1, "mode", "clans": [...], "treaties": [...], "playerKnown": [...] }`, everything keyed by faction id
  strings, never by the indexes of a mod list. `mode` is `PlayerMode` (0 shared coop, 1 free clans); `mutualWar: true` only when
  [mutual war](../simulation.md#mutual-war) is on (absent: off); `start`, the record id of the start the game was begun with, which a
  [clan restart](../simulation.md#players) takes (absent: the Wanderer start). Each clan, in the order founded (the order it
  is numbered in): `id`, `name`, optional `lastOnlineUtc` and `dissolvedUtc` (Unix seconds for server presence and the claim window),
  `factionName` (only when renamed), `dissolved` (`true` only for a [dissolved clan](../simulation.md#dissolved-clans)), `money`, `squadAi` (the `SquadAi` flags), `banditsLoot`, `known` (ids of the
  factions met, clans too), `towns` (`{ instance, flags }` by placed-town instance id, `TownKnowledge` flags) and `factions`: per game data faction
  `{ id, relation, war, trust, rank }` (that faction's relation towards the clan, the clan's war flag, global trust and rank; coexistence follows from
  the records). That is what the capture keeps of the player faction (money, name, squad AI, `bl`, towns, factions met, maps read), and the optional
  keys below;
  its home is found again at every load. A treaty is `{ a, b, treaty }`, ids of two human factions (the player faction's id, or a
  clan's), `treaty` the `FactionTreaty` number (1 allied, 2 war; neutral ones are not written). `playerKnown` lists the clans
  the player faction has met (its own `known` list in `quick.save` is the original's and names none).
  Optional keys (a reader that lacks one finds none; the format stays 1), each left out while empty. At the root: `bindings` (`{ player, faction, alias? }`):
  member id, faction id and optional alternate login ([Identity](../replication.md#identity)). **Observed** in `ClanStateJson` and `SaveClans.HideIdentities`:
  feedback saves omit aliases and anonymize member ids. `slaveOwners` (`{ slave, clan, slaver }`: a clan-owned slave's handle as five ints, the
  clan's id and the owner character's handle), `dialogueLocks` (`{ character, clan, dialogue, locked }`: a character handle, clan id, DIALOGUE string
  id and lock state set in `FreeClans`), `memory` (`{ platoon, clan, time?, long?, short?, tempAlly? }`: what the squad of the platoon
  record with that string id remembers of the clan, the keys of `SquadMemory`), `contracts` (`{ platoon, key, character }`: a contract's
  `mission target` or `mission employer`, by its key, that is a clan's character, by the platoon record's string id and the character's handle;
  [platoon blackboard](#platoon-blackboard)) and `roles` (`{ faction, owner?, leaders }`: a human faction's id, its owner's
  and its other leaders' member keys; [ownership and leadership](../simulation.md#ownership-and-leadership)), `haulReach` (`{ faction, reach }`: a
  human faction's id, the player faction's too, and its Haul to storage, `HaulReach` 1 ally, 2 public or 3 coalition; Private, the default and what a save without the
  row loads as, is not written; [public use](../simulation.md#public-use)), `coalitions` (`{ id, name, leader, members, formedAt }`: active coalitions by faction id strings), and `wars` (`{ id, name, sideALeader, sideBLeader, sideA, sideB, startedAt, casualties }`: active N-to-N wars; older saves without `wars` migrate pairwise `treaty == 2` edges on load). Per clan: `research` (`finished`, `queue` of `{ id, seconds }`,
  `paid`, the lists of the original's research record), `formation` (`SquadFormation`), `camps` (`{ site, town, flags, x?, z? }`: the wild site, its TOWN
  record, the `TownKnowledge` flags and the nest's place, by which a load finds the camp's nest again, the sites being numbered anew: one whose nest is gone is
  forgotten, one without a place, from an older save, is taken by its number in the layout that still counts the wiped-out nests and gets its nest's place), `outposts` (`{ instance, target, position, state }`), `sites` (`{ id, target, position, rotation, state, items? }`,
  the buildings the clan built; `items` what its machine holds, each `{ keys, contents? }`: the key bag of the INVENTORY_ITEM_STATE the original's
  writer makes of the player's item, in the "Machine inventory sections", a container item's contents nested), `properties` (`{ building, state }`,
  level buildings it owns, by building key), `rocks`, `mapsRead` (the MAP_ITEM ids the clan read under
  [Learn in place](../game/loot-recovery.md#learn-in-place)) and `lineUses` (map of dialogue node string id to last-used game hour for that clan in
  `FreeClans`). Every `state` and `rocks` is a key bag (`ints`, `floats`, `bools`, `strings`) holding
  the keys the original's writer gives the player's record of that kind (`GAMESTATE_TOWN` of an outpost, `GAMESTATE_BUILDING` of a site or house with
  `owner faction ID` the clan's, a site's machine keys, `meitou container` contents and `current shots`, `meitou taken over`, the rebuild site's keys
  and the doors' owners; the `meitou rock<i>` keys of `RockMachineSave`), read back by the same readers: a clan's buildings name their outpost by its
  instance id (`meitou clan town`, never a number), preserve `ForeignTown` / `NO_TOWN` in the `town` handle when in no outpost (legacy clan saves
  without it restore outdoor sites outside level towns as `NO_TOWN`, detach foreign outdoor camp items from other clans' outposts and clamp inflated
  outpost radii on load), its rocks the same, and a clan's level building is laid over the saved record of
  its key, which the original's files keep as the level's. The original's files hold none of them.
- `squads.save`: an FCS save file of the clans' PLATOON records, numbered from 1, whose `faction stringID` is the clan's id and whose
  `content file` is `platoon/<name>.platoon` under `meitou-factions/`.
- `platoon/<name>.platoon`: each squad's characters, written by the writer of the player's platoons (same records and keys). Handles come from the
  same allocator as the original's files', so no two characters of a save share one; a clan character's handle is also found by the lasting ids
  (`character-ids.json`), which hold them with the others.

A capture writes a clan's platoons among the others and files them out last (`SaveGame.ShelveClanPlatoons`); a capture of a loaded save gets them
back first (`SaveGame.AdoptClanPlatoons`), so the loaded records are updated, not remade. A handle in one side's records naming a character of the
other side (carry partner, slave owner, order and job target, memory, stolen item's owner, uniques) is written as for a character that is not
saved: the null handle, `carrying` cleared. **Engine** The sidecar's optional `carries` rows store each end separately
(`character`, `partner` full handles and a `carrier` bool). Loading applies them to empty links before the usual mutual check (#3166).
**Engine** Optional `joinedWith` rows pair a full `character` handle with the `player` id who brought it on joining. A row applies
only to a player character in the faction that id is bound to. The host's rows have the `player` `#0` and apply while a host plays; other
seat-only identities do not persist.
A clan-owned slave is written with its state in the original's file as every slave (the `meitou slave owner`
key is left out for it, as for an owner outside the game data); its owner and owner character are the sidecar's `slaveOwners` row, found by the
slave's handle and applied when the character is made. A contract's mission target or employer of the other side (an NPC squad a clan's
character hired, an autonomous squad's contract) is a `contracts` row, laid over the record's null handle when the save's contract is read; a
platoon the capture leaves as loaded gets its row again, with the character's handle of that capture.
A squad's memory of a clan (`memory` rows) and per-clan
dialogue locks (`dialogueLocks` rows) are read back when their squad or character is made; the rows of NPC squads, slaves and characters whose
platoon is not made are kept from save to save.
A handle naming a clan's outpost (which has none in the original's files) is written null, with the outpost's instance id beside it in the string
`meitou outpost <handle key>` (`ClanOutpostKeys`), which the load reads where the handle names no town: the war states' campaign towns
([WAR_SAVESTATE](#war_savestate-type-9-faction-campaigns)) and a platoon's `currenttown`, `mission town` and `target town`
([platoon blackboard](#platoon-blackboard)). `mission target` gets none: a base defender's is its `mission town`, which the load takes it from.
Saves written before these keys kept a `currenttown` the record held before (the squad loads in that town, or in none) and a contract's null
`mission town` and `target town` (its mission town is none, its target town the one its start chose).
Load (`ClanSave`): after the relation table dropped the previous game's clans and before any faction id is resolved, the mode and each clan are
restored in order through the entry founding uses (`Clans.Add`: the relation table and the roster together), then its options, rows, the
treaties, the factions met, town knowledge, research, camps and formation; the clans' squads are made as the player's are, of their clan, and
the saved population gets the slave, memory, dialogue lock and contract rows (`ClanSave.ReadExtras`). The clans' outposts, buildings and rocks
are made once the player's are read (`ClanBuildingSave`), their level buildings laid over the building states the fixtures take when their towns
register (`Overlay`), through the
same readers as the player's; a site's machine takes its keys and items as the player's (`MachineSave.Restore`, `PutItems`). A capture patches a site's
state over the one it was loaded with, as the player's zone record is: a key no writer sets now keeps its loaded value (a turret nobody manned, containers
whose fixtures have not registered yet). A level building a clan owns is a fixtures' property only once its town registers: one whose town has not since
the load keeps its loaded `properties` row. What it holds (furniture, containers, town machines, loose items) is written into the zone files by the
writers of any town building's (`SaveCapture.WriteLocks`, `TownMachineSave`, `FurnitureInventorySave`, `GroundItemSave`). A clan whose id a game data faction
now has is left out with a load note, and its squads with it; a faction or town the data lacks skips that row. A missing or unreadable file
loads as no clans (a note for the latter); nothing is restored when `ApplyRelations` is off. An import preserves the clans, their squads, bindings,
roles, options and town knowledge (`ResetPositions` moves their squads too; `Buildings` keeps their outposts, sites, properties, rocks and house
market; `Research` keeps their research; `Relations` keeps their faction rows, known factions, treaties, coalitions and wars; world-tied slaves,
dialogue locks, line uses, squad memory, contracts and wild camps always clear).
Seats are not saved, only the `bindings` (a seat that founds or joins another faction moves its player's binding): a restored clan is in the roster with no seat until a join with its bound player id seats it as it stands.
A property given between the player and a clan ([property transfer](../simulation.md#property-transfer), **Engine**, only built) changes side at the
next save: a site now a clan's leaves the zone files (`BuildingSave.Write` counts only sites of no other human faction as live, so the player's old
entry is removed as dismantled); an outpost drops its save instance and handle (`PlayerTown.GiveTo`), so its `quick.save` entry is pruned as gone and
the new side names it afresh; and a clan's house whose zone record a loaded save wrote as the player's gets its owner keys that name the player (the
house's and its doors') set back to its level owner, which the sidecar names the clan over at a load. A machine's items go with its site: a site now a
clan's leaves its zone inventory with its entry, and one now the player's is written into its zone entry even when unchanged since the load, as that
entry lists no inventory (`MachineSave.Write`).
**Verified** by `ClanSaveTests` (round trip over the same data, two generations, no sidecar, the original's files) and `ClanSaveExtrasTests`
(bindings, research, formation, camps, outposts, a research bench and a claimed rock, the home found again, a level building bought by a clan, slaves,
squad memory, no sidecar without clans or bindings, nothing named in the original's files). **Observed**: a headless round trip of a synthetic town in
which two clans and the player each own a storage holding items, saved through the two-step capture, loaded and saved again before a tick, then given
clan to player, player to clan and clan to clan and saved and loaded twice more, gives every storage its items and put priority, none doubled; a town
house a clan took over, saved, loaded and saved again before its town registered, is the clan's at the next load (before the kept row: the level
owner's). A headless
load of a started game with a clan founded from half the player squad and 3000 ticks run, saved and loaded twice, gives the clan with its characters
and one squad again, and the player's own characters in their own squads (16 of 27 characters; before the sidecar the clan's came back as the
player's, 27 in 3 squads).

### House market

**Engine**, Meitou only: `meitou-house-market.json` at the save folder's root (`SaveGame.HouseMarketName`, `HouseMarketFile`), written while it holds
anything, else removed. UTF-8 JSON `{ "format": 1, "listings": [...], "deeds": [...], "reclaims": [...], "plots": [...], "leases": [...],
"counters": [...] }`, every faction named by its string id; all but the listings are left out while empty. A listing is `{ building, sellerFactionId, price, rent? }` (a house on
the multiplayer market; `rent` true: listed for rent, `price` a day); a deed `{ building,
holder, paid }` (the last market price and buyer of a house, the basis of its [eminent domain](../simulation.md#eminent-domain) compensation); a
reclaim under notice `{ building, name, landlord, byAdmin?, holder, cost, due }` (`due` the game hour it completes at); a plot `{ building,
owner, x, z }` (a house of an outpost held by another faction than its owner, and the outpost's owner and centre: a load puts the site back into the
owner's outpost nearest that centre, as the player's files name no clan's outposts and the clans' sidecar none of the player's); a lease
`{ building, name, landlord, tenant, rent, due, warned?, endsAt?, site? }` (a house [rented out](../simulation.md#renting): `due` the game hour the
next rent is due, `warned` the tenant was told it is overdue, `endsAt` the hour the landlord's notice runs out, `site` a site rather than a level
town house). Optional arrays `innRates` (`{ site, rent }`), `innLinks` (`{ chest, bed }`) and `innLeases`
(`{ site, name, landlord, tenant, rent, due, warned?, endsAt? }`) persist per-bed, per-chest and bed+chest combo
[inn rentals](../simulation.md#inn-rentals). An optional array `counters` holds the terms of the player shop counters: `{ site, owner, open?, sellToTownsfolk?,
prices?, orders? }`, `open` its Trade switch (visiting players), `sellToTownsfolk` whether NPC townsfolk may buy from it (default false), a price `{ item, price, grade?, exact? }` (`grade` the quality 0 to 5, left out for any/default; `exact` only that grade), a buy order `{ item, price, count, grade?, exact?, permanent? }` (`grade` the quality
asked for, 0 to 5, left out for any; `exact` only that grade; `permanent` true: stays open without decrementing until storage is full or funds run out); one whose site is gone or no longer `owner`'s is dropped. Buy-order last-activity Unix
timestamps persist separately on each counter's `GAMESTATE_BUILDING` (or clan site state) under `meitou shop order times` as a JSON array of
`[record, grade, exact, utcSeconds]` entries; absent entries indicate legacy orders. An optional object `upkeep` (`{ lastDay, carries?, accounts?, ledger? }`) stores dedicated-server [property upkeep](../simulation.md#property-upkeep)
billing state: `lastDay` is the last initialized or billed in-game day index (`floor(gameHours / 24)`), and `carries` maps faction string ids to
fractional town property upkeep remainders in `(0, 1)`. Optional `accounts` rows store that day's payments and receipts by faction id and building key
or persistent outpost instance id. The optional `ledger` maps faction ids to recent transactions in reverse chronological order.
Each row stores game hours, transaction kind, display name, signed amount and any fee withheld. A malformed file loads as none, with a console warning; a reclaim or lease whose factions the game lacks
is dropped.

### Save requests (`FUN_14047c310`)

A queued request (kind at +0xA0 of the request object) is run on the next frame; **Verified** (`FUN_14047c310`): a countdown at +0xA8 (decremented
per call, request untouched) and a save/load thread still running (state +0x1E0 of the progress window object `DAT_14212ec18` above 0; 1 running, 2 done, 0 idle,
`FUN_1404742b0`) make the call return without consuming the request, which is reset to 0 only after handling. A request made during a save or load therefore
waits and runs when it ends (Meitou: `HandleNewGame` keeps `newGameRequested` while `Busy()`). **Observed**:

| Kind | Action |
| --- | --- |
| 1 | `SaveManager::saveGame` (`FUN_140375360`), then write `continue=<name>` to `settings.cfg` |
| 2 | `SaveManager::loadGame` (`FUN_140373f00`; +0xA4 bit 0: [reset squad positions](#reset-squad-positions-fun_14036b370)) |
| 3 | `SaveManager::importGame` (`FUN_140378a30`, flags in +0xA4): new world, keeps the player squads and parts of the chosen save ([import](#importing-a-game-savemanagerimportgame-fun_140378a30)) |
| 4 | New game: sets the version string to "1.0.68", reloads the game data and starts the chosen NEW_GAME_STARTOFF |

### Autosave (`FUN_14047be70`)

The save-file state machine's per-frame check (`FUN_1404742b0`:21-41, state +0x1e0 == 1, worker pending) is log-only: when the worker handle's held check returns 0 it logs 'Thread seems to have stopped running' and returns with the state unchanged (**Verified**; 'dead worker' is not established). Meitou's save is one `Task.Run` whose exceptions are reported, so it has no such case.

Every frame from `GameWorld::vfunc_0` (**Verified**, decompile): while `Auto save` is on, no zone is loading and `DAT_142134690+0x298`
is null, real dt adds to a timer (paused time not counted). Past `Auto save time (minutes)` x 60 it shows "Autosaving...", and the next
frame saves slot `(autosaveindex + 1) mod 3` as `autosave<N>` and stores `autosaveindex` in `settings.cfg`. Meitou (`GameHost.Autosave`):
the same, with the index in Meitou's user config and the slots beside its quicksave; the `+0x298` gate is not modelled.

### Importing a game (`SaveManager::importGame`, `FUN_140378a30`)

**Verified** (decompile of `FUN_140378a30`, `FUN_140377710` (zone files), `FUN_14047bad0` (the window's press) and the callees named below).
Import is a new game that brings part of an old save. The window's ticks are the flag bits ([window](../game/ui-screens.md#title-screen-and-its-windows)):
Reset squad positions 0x1, Buildings 0x4, Research 0x8, Dead NPCs 0x10, Relations 0x20; 0x2 is always added and nothing tests it. In order:

1. `<save>/quick.save` must exist, else the request fails. The version string becomes "1.0.68" and the whole world is reset as a new game does
   (`FUN_14036cb80`: factions, platoons, research, unique table, the dialogue's [line stamps](#camera-type-56-id-1051-the-world-record), player name = the `204-gamedata.base` faction's name or "Nameless"). Factions are made from the
   FACTION records with **no** saved faction states. While background loading is busy the request is retried next frame.
2. The old `quick.save` is read into the save container. The clock hour is set to 10, then step 8 overwrites the clock.
3. Towns come from the level data as in a new game. **Buildings**: the save's towns of the player faction that were `discovered` and are not nests are loaded
   (the outposts the player made are in `GAMESTATE_TOWN_INSTANCE_LIST`, `FUN_140935120`, `FUN_1403722d0`): every list entry makes its town, and
   only the applying of an undiscovered state of a player town is skipped. An outpost's sparse attached state (`Town` slot 114, `FUN_140371370`:
   only `instance`, `zone_x_<i>` / `zone_y_<i>`, `zones_count` and the `hand*` handle) has no `discovered`, so Meitou's import keeps a player-owned entry's first
   state whatever its discovery (#1550: dropping it lost the entry, its outpost and its buildings' town); a player town inside another player town's radius is removed
   (`FUN_14092ae80`, also run by `loadGame`, **Verified** by decompile: in town-list order, each town owned by a player faction is set to the player faction, then the nearest
   other town (XZ) that is not a NEST_MARKER (type 8) and is owned by the player faction is found).
4. Always (`FUN_140372560`): every non-nest town of the save gives its `discovered` and `explored` to the new town; player towns are set discovered and explored. **Dead NPCs**
   also applies the save's `replacementTown`. No town at all logs "No towns loaded." Then the towns get their [artifacts](../game/economy.md#artifacts) as in a new game: every town of the list, so one
   the save has no state of too (the list is the level data's towns, **Verified**, decompile). Meitou gives each placed town the save lacks a fresh state with its level
   state's handle first, as a new save's (`SaveImport.TownsLacking`, #1720).
5. **Buildings**, zone files (`FUN_140377710`; a save whose version is below 0x245 uses `FUN_140377d10`, not read): each `zone/*.zone` keeps only the building instances that are removal entries
   (empty target) or whose state is owned by the player faction. A kept instance is moved with everything it reaches (`FUN_140385ab0`, recursive): each state record and
   its target record when the save's container has it, then the same for every instance of each record moved; the instance's state or target string is set to the
   id the record has in the new container. So a player building keeps its INVENTORY_STATE, the INVENTORY_ITEM_STATEs it lists and the inventory of a container among
   them. The other instances, the zone's loose items and the records no kept instance reaches are not copied. A zone with a kept instance gets the
   root bool `imported` = true and its file in the new working folder; at load that bool sets `ZoneMapContent::newGameFirstTimeLoaded` (`+0xa8`, `FUN_1409ffad0`), so the zone
   counts as fresh despite its file and its towns make their residents ([zone files](#zone-files)). The owner test is on the state's owner string
   (`FUN_140387dd0`; the exact key **Observed** as `owner faction ID`).
6. **Dead NPCs**: the unique table is read again (`FUN_1409aa270`) keeping the entries that are not alive (state 0 dead, 2 imprisoned) with their player flag and handle; a
   non-player imprisoned entry whose handle test passes is unclaimed. Without the tick the table is empty at this point.
7. The player's squads: the save's PLATOON records whose `faction stringID` is the player faction and whose name is not `__DEAD_SQUAD__`. The `squad index` is erased; with
   **Reset** the platoon `position` is first (500, 0, 51000). The squads are loaded (`FUN_1407f88c0`; one that does not resolve shows "One of your squads has somehow loaded off
   the map, reload your game with [reset positions] selected..."), each squad's platoon file is copied whole from the save (only if absent), and every `unique` CHARACTER in it is
   entered in the unique table, claimed, with a null handle. Members, inventories, medical state and stats are therefore the old files'.
8. No player squad left: `platoon/Nameless_0.platoon` of the new working folder is loaded, "Load game error! Your squad has been salvaged. Awarded 10000 cats as compensation." and +10000.
9. **Research**: off, research is reset and `_Default Start` is completed; on, the first RESEARCH record is read (`FUN_1408360f0`). Then from CAMERA: `time day/hour/minute` and the sky
   transition (`FUN_14066db50`), money = max(0, `player money`) (+10000 when salvaged), the faction name = `pfaction name` (empty: as step 1), the camera pose
   (`FUN_1407ade60`) and the squad option bools (`FUN_1403ebf50`).
10. **Reset**: the camera goes to (-43500, 0, -6625) and the squads are [reset](#reset-squad-positions-fun_14036b370) to that point. **Observed** (#734: a 10-unit height grid of the original's zone 22.30 navmesh tile and of Meitou's, sampled by a scratch patch, and headless
    walks): the point is walkable ridge (y about 1433); about 90 units east a trench about 100 deep runs north-south (x about -43410..-43280, z at least
    -6380..-6780) with no navmesh in either, so nobody walks into it or out of it.
11. **Relations**: each GAMESTATE_FACTION of the save is loaded into its faction's relation object with the import flag set (`FUN_1409ef4e0`). Without the tick the factions keep their FACTION record values.
12. Last, `FUN_1406ba3a0` (per faction, activates one squad failing a 100-unit test) and a rescan of the save folder.

Not carried (**Verified** by absence): the NEW_GAME_STARTOFF (only request kind 4 applies one), every other faction's platoons and NPCs, nests, others' buildings and zone items, the
BIOMES weather, the war states. The difficulty is not read from the save: `importGame` never calls the reader (only `loadGame`
does), so the game runs with the nine difficulty globals as they stand, which are the save's values only if the Advanced options window was opened with that save selected
(`FUN_14047ab70` copies the row's block, `FUN_140912f80`) and whatever the sliders then hold.

Meitou (`SaveImport`, `GameHost.BeginImport`): the loaded save is cut down to the same parts in memory (`SaveImport.Filter`) and then loaded by `SaveLoader` as any save, so what the loader
makes is what a load of that smaller save makes. A kept building keeps the records it reaches under their old ids (`SaveImport.Reachable`); **Observed** by a scratch
harness importing #729's save and a modded game: every INVENTORY_ITEM_STATE under a player building stays (124 of 124, 566 of 566), and the imported world's player
machines hold as many items, of the same total quantity, as the saved world's. Engine choices: the squads' `squad index` is renumbered from 0 in their old order; with Reset the members stand on a line 2 units apart at
their squad's point, on the ground there (`PlaceOnGround`); a save without a player squad is refused instead of salvaged; imprisoned uniques not in the player's squads are dropped from the table
(their characters are not carried) instead of tested by handle; the finished research of "off" is `_Default Start` only; the weather and decals start fresh; war states are dropped with
the NPC platoons. A save older than 0.90.0 drops the reset, buildings, research and dead-NPC ticks (`SaveImport.AllowedFor`; the original's window disables and unticks them,
`FUN_14047cee0`, comparing the CAMERA `version` packed as a << 24 | b << 12 | c, unparsable = 0; Meitou's window does the same on row selection, `PlayerInterface.OldImportSave`). Done: the "too close" player-town removal (`SaveImport.TooCloseTowns`; the radius is the placed town's).
`SaveLoader` recognizes an original save's `imported` marker and excludes that zone from `World.SavedZones`, so NPC
generators use fresh construction and switch defaults while player-owned generators retain their state. Meitou's own
import filter does not yet write that marker (the NPC platoons are left out, so every town makes its residents anyway). The relation table is shared by the
data, so an import without Relations first sets it back to the FACTION values (`FactionRelations.Reset`), and every other load that applies the save's
relations starts its change count again (`FactionRelations.RestartChanges`): the state hash reads that count, so it would otherwise depend on the
games played before in the session. In `FreeClans` saves, `SaveImport.Filter` preserves all clans alongside the player faction according to the same
ticks ([Clans](#clans)); on a server (`--server`), an import keeps the save's own difficulty settings instead of overwriting them from local sliders.

### Reset squad positions (`FUN_14036b370`)

**Verified** (decompile of `FUN_14036b370` = `Faction::resetSquadPositions`, `FUN_140373f00`, `FUN_14047b210`, `FUN_14047aa80`, the Load button `FUN_14047d540` and
Continue `FUN_140914c40`; the two calls' third argument read in RE_Kenshi's Steam 1.0.65 exe, at 0x14047cf50 and 0x140913eea): the load window's tick is the
load request's +0xA4 (the button passes the ticks' OR, the reset tick being bit 0x1); Continue passes 0. Both the import and `loadGame` call
`FUN_14036b370(player faction, point)`: each entry i of the faction's active-platoon list gets point + (i, 0, i) as its pending position (`+0xd4`, flag `+0xe0`
set), then each inactive platoon is activated and put at the point. `loadGame` tests the bit after the platoons and the unique table are loaded and takes the
camera pivot's position, which the save's CAMERA has just set ([camera](camera.md#saved-camera): the saved `pos`, or the fallback when out of bounds).

Meitou (`SquadReset`; the load window's tick through `FrontendScreens.LoadResetsSquads`): the player's loaded squads but the squad of the dead, in the save's
order, are moved in the read save before the world is made from it, each member 2 units east of the last; the navmesh round the point is waited for and
they stand on its highest layer within reach of the point's height (else the lowest). A Meitou save without a camera view puts them at the first member's
place. These are engine choices.

### Object handles and slot lists

| Part | Meaning | Status |
| --- | --- | --- |
| `TYPE` | `FcsRecordType` of the object's class: 0 BUILDING, 1 CHARACTER, 13 TOWN, 34 PLATOON, 85 NEST; **11 (NULL_ITEM) = the null handle**. The null *object* the reader substitutes is `{type 11, 0, 0, 0, 0}`, but a written null handle may keep stale `CS` and/or `S` values (never `C` or `I`): 620 of the 7687 type-11 handles in the sample have a non-zero other part (always `CS` and/or `S`) (e.g. `TI town`, `residents`, `slaver`, `ownedby`) | **Verified**: object C++ class `hand` (RTTI); data at `141e3a600` holds ints 11,0,0,0,0 (read from the exe image); `hand::vfunc_0` (`140031b88`) is a validity test on `type != 11` only (decompile); the reader `FUN_1406bd000` returns that object when `<prefix>I` is absent. Value census over all 70 files: types 0, 1, 11, 13, 34, 85 only |
| `C` | the **container** id the object lives in | **Verified** for buildings: `handleC = Y * 64 + X + 1` for the zone file the building is in (1496 of 1496 GAMESTATE_BUILDING in 13 zone files); for characters `C` is the container id of the platoon: all characters of a `.platoon` file share the PLATOON record's `handleC` and `handleCS` (56 of 56) |
| `CS` | the container's **serial** | **Verified**: 11111 for all zone containers (1496 of 1496); for platoons a random 32-bit number shared by the platoon's characters |
| `I` | slot index of the object in its container | **Verified** within a zone: building `handleI` unique per file (0 duplicates in 1496) and always in that zone's slot list. Platoon members count 1, 2, 3... (**Verified**: the `I` values of the characters of each of the 56 files are exactly 1..n); the platoon's own handle has `I = 0`, `S = 0` (**Verified**, 56 of 56) |
| `S` | the object's random **serial** | **Observed** (`FUN_1400d1c20`, catalogued earlier as `Handle_NewRandomSerial`): set at allocation to `int(rand01 * 4e9)`, hence the negative values seen; used to detect a stale handle |

**Base buildings keep the level data's handle.** **Verified** (census of three base-game saves): every saved base-building state whose level-data
GAMESTATE_BUILDING (the zone files of `leveldata`) has a `handle` carries exactly that handle (3345, 2994 and 178 of as many; the rest of the saved
states are generated interiors and buildings without a level state), and every platoon `homebuilding` names one of them (339, 313, 20 and a fourth save's 22
of as many equal the level handle). So a building of a zone the save never wrote is named by its level state's handle. A handle allocated in play is
not predictable (**Verified** by code: `I` from a rotating free-slot cursor `FUN_1400cd210`, `S` from `rand()` before the zone's `srand`).

### CAMERA (type 56, id 1051): the world record

| Fields | Meaning |
| --- | --- |
| `version` (string) | "1.0.68", the game version that wrote the save (**Verified** equals `currentVersion.txt`); compared by `FUN_14047acf0` |
| `time day`, `time hour`, `time minute` (ints) | **Observed**: in-game clock (sample: day 1, 13:39); how the clock advances and wraps is in [game-loop.md](../game/game-loop.md#frame-clocks) (**Verified** there). Written by `FUN_14066d7d0` |
| `sky update current time`, `sky update total time`, `sky updating`, `sky ambient color mult`, `sky ambient color mult speed`, `sky clouds density`, `sky clouds density speed` | state of the camera's 30 s sky transition ([sky.md](sky.md)); **Observed**. The regions' weather is in [BIOMES](#biomes-type-28-quicksave-weather-per-region) |
| `player money` (int), `squads` (1), `members` (1), `floor num`, `formation` | player squad summary (`FUN_140375360` reads them from the player object) |
| float `<DIALOGUE, DIALOGUE_LINE or WORD_SWAPS id>` | the node's `repetition limit` clock, the game hour (day x 24 + hour + minute / 60) of its last use ([dialogue](../game/dialogue.md#memory-and-saves)): **Verified** by decompile (writer `FUN_140387b40`, called by the save `FUN_140375360`, writes every node whose cooldown is above 0 and stamp above -1; reader `FUN_140387c50`, called by the load `FUN_140373f00`, gives every node with a cooldown the value its key holds) and by an original save (61 keys, the largest 197.51 in a save at day 8 05:38, 197.63 h). A new game and an import reset every stamp to -99 (never used, `FUN_1403857d0`); the import never runs the reader. Meitou: `Saving/LineUseSave`, the old keys removed before writing and by the import filter |
| `pfaction name` ("Nameless") | the player's faction name; **Verified** it equals the name of the GAMESTATE_FACTION whose `gamedata stringID` is `204-gamedata.base` (record 670) |
| `pos` (vec3), `rot` (vec4 x y z w), `zoom`, `alt` | camera pivot position, rotation and zoom ([camera.md](camera.md)); **Observed** |
| `selected_gui_object*`, `selected_character*`, `selected_characters<k>*` (handles) | current selection; the sample selects the player's character (handle C 1, I 1, TYPE 1) |
| `tracking*` (handle) | the character the camera follows (null in the sample) |
| `area` (string), `biome_text_groud` (BIOME_GROUP id), `biome_text_timer` (float) | the region name banner state; **Verified** `biome_text_groud` resolves to a BIOME_GROUP, `area` is "Okran's Gulf". `biome_text_timer` is the banner's 30 s cooldown, `biome_text_groud` the group last tracked (`FUN_140728af0`, empty for none), `area` the name of the group under the camera pivot, empty for `NONE` (`FUN_140375360`); [Biome banner](../game/ui-screens.md#biome-banner). Meitou writes and reads all three |
| `usedUniques<k>` (CHARACTER id), `num usedUniques` (int), `usedUniques<k>handle{TYPE,C,CS,I,S}` (ints), `usedUniquesState<k>` (int), `usedUniquesPlayer<k>` (bool) | the unique-NPC table ([unique characters](../game/factions-squads-towns.md#unique-characters)): state 1 alive, 0 dead, 2 imprisoned; player = player involved; handle = the live character. Written for every entry except unclaimed state-2 ones (the `prisoners` uniques, re-derived at load); on load an entry whose id does not resolve is dropped. Import (`importGame`) skips state-1 entries and unclaims non-player state-2 ones by their handle test . **Verified** by code (`FUN_1409a8660`, `FUN_1409aa270`) and 9 saves (302 entries, all state 1, player false) |
| bools `bl ditch eject ep feed heal help rescue share shootfirst sit sleep stay`, floats `bs cod gdm ht nnm ps rs`, `formation` | squad behaviour toggles and short-key game toggles (`FUN_1403eb710`, `FUN_1403ee910`): **Observed**; the floats `bs cod gdm ht nnm ps rs` and bools `ep bl heal` are the new-game advanced options (**Verified**: saver `FUN_1403ee910`, loader `FUN_1403eef20`; keys, defaults and load rules in [character-stats](../game/character-stats.md#new-game-advanced-options-that-change-these-mechanics)); Meitou reads and writes them; the squad toggles' keys and the int `formation` (the player faction's squad formation) are in [squad AI options](../game/ai-tasks.md#squad-ai-options) |
| reference list `zones` | one entry per zone **that has a file**, written in grid order (X outer, Y inner; `FUN_140375360` loops 64 x 64): target = the list index in **hexadecimal** ("0".."9", "a", "b", "c" for 13 entries), values `(x, y, 1)` = (zone X, zone Y, has-file flag). **Verified**: the 13 entries equal the 13 files of `zone/` (probe), and the key spelling is seen in the sample |
| `meitou seed` (string) | Meitou-only: the world seed in decimal, written on every Meitou save and restored before the world's first tick on load (so the nests it did not write roll again where they were, [Nests](#nests-town-list)); a save without it keeps the launch seed. The original's keys are read by name, so it is ignored (as the other Meitou-only keys) |
| `meitou unique faction <k>` (string) | Meitou-only faction id of the player responsible for `usedUniques<k>`. Import keeps the id with its character. Missing or unresolved means unknown for [clan checks](../simulation.md#campaigns). |
| `meitou unique away <CHARACTER id>` (float), `meitou unique own <CHARACTER id>` (bool) | Meitou-only, for a written `usedUniques` entry, the server's [boss respawn](../simulation.md#boss-respawn-meitou-only) clock: the game hour the unique was first found timed away (written while timed), and that it was a human player's character while imprisoned (written while set; dead player uniques respawn). Keyed by the id, not the entry's index. A save without them starts an away unique's clock at the first look after the load. Ignored by the original, as `meitou seed` |
| `meitou unique guards <CHARACTER id>` (bool), `meitou unique guards short <CHARACTER id>` (float) | Meitou-only, for a written `usedUniques` entry, the server's [boss guards](../simulation.md#boss-guards-meitou-only): that the unique's guards stood at their boosted size once (written while set), and the game hour they were first found under it (written while short). Keyed by the id. A save without them fills the guards at the first look that finds the boss at home. Ignored by the original, as `meitou seed` |
| `meitou maps read` (string) | Meitou-only, written only when not empty: the MAP_ITEM ids the player faction read under [Learn in place](../game/loot-recovery.md#learn-in-place), joined by `|`. Ignored by the original, as `meitou seed` |
| `meitou version` (string) | Meitou-only: the Meitou build that wrote the save (its Git tag, as `environment.json`'s `gameVersion`), written on every Meitou save; the load window shows it in place of `version`. Ignored by the original, as `meitou seed` |
| `meitou play time` (string) | Meitou-only: whole real seconds played in the save's world, in decimal, written on every Meitou save. Counted while a world is up, paused or not (not on the title or main menu, nor under a loading screen), on from the loaded save's value (0 without one; a new game starts at 0). Ignored by the original, as `meitou seed` |
| reference list `mods` | one entry per loaded data file, target = the file's name without extension for the `.mod` files (`Newwworld`, `Dialogue`, `rebirth`) and `base` for `gamedata.base`, values `(-1, 0, 0)`; **Verified** (probe, `GameDatabase.Files`) that the four entries are in the load order of the base game (`gamedata.base`, `Newwworld.mod`, `Dialogue.mod`, `rebirth.mod`). **Unknown** whether `loadGame` compares it with the current mod list (no such string seen) |

### BIOMES (type 28, `quick.save`): weather per region

Written per region by `FUN_1408fad60` (region list walk `FUN_1408faf40`), read by `FUN_1408fae70` (walk `FUN_1408fafc0`); the weather part by
`FUN_1409ddfe0` / `FUN_1409de200`, the weather instance by `FUN_1409dd250` / `FUN_1409dd5e0`. **Verified** by code and by a census of the owner's six
saves (71 regions each, mods included):

| Key (`p` = prefix) | Meaning |
| --- | --- |
| string `<BIOME_GROUP id>` = `p` | the region's prefix: its index in the save's walk of the region table. The loader finds a region by its id and reads `p`'s keys; a region the record lacks keeps a fresh schedule. So `p` only pairs keys within one save |
| int `p_nestcount` | the BIOME_GROUP's `num nests` (equal in 71 of 71 regions, all saves) |
| string `p_w_s_id`, int `p_w_s_end` | current SEASON id and the day it ends (absolute day count). An id the region does not list: season 0 from now, a new weather |
| string `p_w_w_id` | current WEATHER id; one the season does not list: a new weather is chosen |
| int `p_w_wi_start`, `p_w_wi_end` | weather start / end in game minutes, `day × 1440 + hour × 60 + minute` (start ≤ now < end in 426 of 426) |
| float `p_w_wi_str`; int `p_w_wi_ef_str` | strength; the WEATHER's `effect strength min`, truncated to int (426 of 426) |
| float `p_w_wi_speed`, vec3 `p_w_wi_dir` | current wind speed and direction; direction = `(cos a, 0, −sin a)` of the angle below (rotation about Y of +X; every settled region) |
| int `p_w_wi_udp` | game minute of the next wind update |
| int `p_w_wi_bu_t_s` / `_t_e`, float `_bu_s_s` / `_s_e`, `_bu_a_s` / `_a_e` | the last wind change: start/end minute, speed and angle (radians) at each end, lerped linearly. On load one not running at the current minute is marked done and its times zeroed |
| float `p_w_wi_time` | game-speed seconds the weather has run (dt × speed, `FUN_1409dc0e0`); **Observed** = (now − start) × 20/11 in 57 of 71 regions of the later saves, larger for a new game's first weathers |
| float `p_w_fog_a` | written for the camera's region only (one per save, 0 in every sample): a fog value read from and restored into the fog manager; meaning **Unknown** |
| `<k>_<effect group id>_count` / `_start` (int), `_respawn` (float) | weather effect groups, not nests (**Verified** by code, `EffectGroup::vfunc_0/1` `FUN_140103700` / `FUN_140104290`): the id is the group's record (`40561-weather_otto1.mod` = `weather_rain1`), `_start` its first `E<n>` instance, `_count` how many follow, `_respawn` its timer; the writer puts `_respawn` in the float map and the loader reads the int map, so it always loads 0 |

Meitou (`Data/Save/SaveWeather`, the host's `WorldWeather.Restore`): reads every region's season, weather, strength and wind into `WeatherRegionSnapshot`
(heading = −angle; the fog fade is not saved, so a restored weather starts faded in) and writes them back at save time, with `_w_wi_time` as
(now − start) × 20/11 and a new region's `_nestcount` from its BIOME_GROUP. Effect-group keys, `_w_fog_a` and the `E<n>` effect instances are carried as read.
The CAMERA's sky transition is written as finished (`sky updating` false, both times 30, the current sky multiplier and cloud density); the loader snaps the sky.
**Meitou:** every load and new game starts the weather over (`WorldWeather.ForNewWorld`): a scheduler made afresh from day 0, the save's regions set
on top and the others replayed, so nothing of the world played before carries over. A region starts at the minute it is rolled, so start ≤ now < end;
saves written by builds that carried the last world's weather over can hold one starting after the save's time, and a region starting over a minute
after it is replayed as if the save lacked it (`WorldWeather.FilterFutureStartTimes`).

### Saved, derived and regenerated

| Content | Where | Status |
| --- | --- | --- |
| Game time, clock, sky transition, weather and season per region | `quick.save` CAMERA, BIOMES | **Verified** present |
| Factions: relations, trust, prosperity, rank, war campaigns | `quick.save` | **Verified** (present in the sample); Meitou-only `meitou global trust`, `meitou war<k>` ([trust and war](#faction-trust-war-flags-bed-rent-and-turrets)); int `rank` on each non-player faction ([faction rank](../game/factions-squads-towns.md#32-faction-rank)); campaigns: [WAR_SAVESTATE](#war_savestate-type-9-faction-campaigns). Special squads in GAMESTATE_FACTION: `sq<i>` (UNIQUE_SQUAD_TEMPLATE id), float `sqtime<i>` (replacement timer), handle list `<i>:sq list` (live UniquePlatoons) (`FUN_1402deea0` / `FUN_1402df0c0`; `sq`/`sqtime` **Verified** in 9 saves: United Cities and Dust Bandits, `sqtime0` 0; `:sq list` from code only, empty or absent in every sample); PLATOON bool `special` marks a UniquePlatoon, which adds `missionTimer` and `missionRepeatsCount` ([special squads](../game/factions-squads-towns.md#unique-characters)) |
| Town state (discovery, population, trade goods, [artifacts](../game/economy.md#artifacts), nests) | `quick.save` | **Verified** (present in the sample); town placements, names and shop lists come from `leveldata.level` |
| Squads and all character state (stats, wounds, inventory, appearance, AI) | `.platoon` | **Verified** (present in the sample) |
| Buildings' state, generated interiors, loose items, item placement groups ([keys](../game/factions-squads-towns.md#loose-items-in-buildings)) | `.zone` | **Verified** for visited zones |
| Locks and doors (`lock lvl`, `locked`, `state<i>`, `wants lock<i>`, ...), cage/bed occupancy (`in something`, `in what`) | `.zone`, `.platoon` | **Verified** keys: [locks](../game/locks.md#save-keys) |
| Research, unique characters, selection, camera | `quick.save` | **Verified** (present in the sample) |
| Terrain, heightmap, foliage, grass, roads, base building placements, map textures, building and character definitions | data files | **Not in the save** (**Verified**: no such record types; foliage and terrain are rebuilt from the world data, see [foliage.md](foliage.md)) |
| Zones never loaded | nothing | **Observed**: absent from the `zones` list; the game loads them from the data files and generates their interiors and populations when first visited (`FUN_1409ffad0`) |
| Population of unvisited areas | nothing | **Observed**: 56 platoons for the start area only |

### Character appearance (CHARACTER_APPEARANCE in `.platoon`)

**Verified** (dump of a base-game save's `Nameless_0.platoon`): the same key set as a `.bod2` body file ([characters](../characters.md#body-files-bod2)):
bools `sex female`, `in editor`; ints `Age`, `body version` (2); floats: every body/face slider of the race's editor limits (`Height`, `Waist`...), the template's
other sliders at 100 (`Brow height`, `Cheekbone`... not in the human XML), face pose weights by pose name (`wide_nose` 0.02, `close_eyes` -0.64...), `Hair Colour`,
`Hair Saturation`, `Hair Brightness` (HSB x 100), `Posture`, a float `Age` besides the int; vec3 `Skin Tone`; strings `head` (HEAD), `hair style`, `beard`
(ATTACHMENTs, mod records allowed), `idle stance`; reference `race`. Meitou (`Saving/SavedKit`) draws every loaded character (player and NPC) from it: the record
is the look's appearance, worn items its clothes; a character with no saved items keeps clothes rolled from its serial but the saved body and face. A record
with only race and flags (no head, no floats) is not a look and the look is rolled. The record is written back only for a new character (the generated look) or
one changed in the character editor (its keys replaced by the edited copy's, so the key set and order stay the original's).

### Limbs (MEDICAL_STATE `limbs`)

**Verified** (writer `FUN_1400cfb50`, reader `FUN_1400d0190`; two saves: 6 records): int `limbs` = state of limb slot k (0 L arm,
1 R arm, 2 L leg, 3 R leg) in bits 2k..2k+1, states 0 original, 1 stump, 2 replaced, 3 crushed (`160` both legs replaced, `16` L leg stump,
`4` R arm stump). Only when some slot is 2, a reference list `limbs`: per replaced slot, value 0 = the slot, target = an INVENTORY_ITEM_STATE in
the same file (`section` `left_arm_replace` / `right_arm_replace` / `left_leg_replace` / `right_leg_replace`, `base data sid` the
LIMB_REPLACEMENT, `level`, `quality`, `dam`, `wear`, `stun`). These items are in no INVENTORY_STATE. Reader: state 1, or 2 without a resolvable
item, becomes a stump; 2 with an item fits it; 3 is kept. Meitou: `SaveLimbs` (data), `Saving/SavedLimbs` (medical state both ways).
A fitted prosthetic's item keeps its code-mod marks (`meitou mod tag`, `meitou mod tag <mod id>`) as an inventory item does; one saved without them
loads unmarked. **Verified** by `ModHookTests` (a save and read round trip).
Meitou-only bool `meitou decapitated` on MEDICAL_STATE, written only when true ([decapitation](../game/character-stats.md#decapitation-meitou)); the original ignores it.
A race may list more than one part in a limb slot (a second left arm: an ARM part whose `collapse part` is 4 again; none in the base game). Meitou's
`limbs` bits then hold the slot's first part (in [part order](../game/character-stats.md#part-order)), the one a load applies them to. Each later part
of the slot, and each part whose `body part type` is not 0 to 3 (a tail, [other shapes](../game/character-stats.md#bodies-of-other-shapes-meitou)),
that is not original gets a Meitou-only int `meitou limb<k>` on MEDICAL_STATE (k the part's index, as in `sid<k>`; value the state, 1 stump or 3
crushed). A save first removes every `meitou limb<digits>` key of the record (a loaded record is written again, and an old key may name a position
that holds another part now) and then writes the current ones. A load keeps a key only when it is 1 or 3 and the part it names is, in the loaded
order, an extra part of a slot or of another type and not vital; any other key is ignored. A body with one part per slot and no other type, as every
base-game race (**Observed**: the 53 races of the base load order read through `GameDatabase.Load`, 2026-11-17), writes no such key, and its `limbs`
value holds each slot's state in that slot's two bits, as above. **Observed** (2026-11-17 and 2026-11-18, scratch `WriteSave` / `ReadSave` /
`ApplySavedLimbs` round trips on one reused set of record keys: a four-armed body's replaced upper and stumped lower left arm, and a cut-off tail,
load as they were; with the lower arms' records then gone, three save and load rounds leave the remaining arms whole and the record with no
`meitou limb` key; keys on the head and a malformed value load as nothing; the 256 limb-state combinations of a human body give the same `limbs` value
as OR-ing the parts and no key).
A removed prosthetic in an inventory keeps its `dam`, `wear`, `stun` floats (`SaveItem.Damage`/`Wear`/`Stun`).

### Player platoons (Meitou mapping)

**Observed** in `ChristmasOutfitSave`. Player and clan GAMESTATE_CHARACTER records store two Meitou integer masks.
`meitou christmas specified` selects explicit wardrobe choices and `meitou christmas enabled` selects those switched on.
Other parts follow role defaults. Loading binds the choices to the character's new id even outside the event.

One PLATOON per player squad, `squad index` its place in the squad order (**Observed**: 0 on the samples' one player platoon). Its `platoon stringID`
(also the record's string id and the file's name) stays the faction's name and counter (`Nameless_0`); a rename writes the record's name (the squad box
copies its text into the platoon's record name, `FUN_14048df00`, **Observed**; 962 PLATOON records of two saves all have name = `platoon stringID`, none
renamed). Meitou keeps each loaded squad on its own file (`Squad.SaveName`) and writes a squad made since as a new platoon, empty squads included; a
character that changed squads is written anew in its new platoon and leaves the old file; a removed squad's platoon is deleted.
A squad's member order is its platoon file's INSTANCE_COLLECTION order: Meitou reads the members in that order (the first leads) and, when saving,
rewrites the collection in the squad's current order, slots and handles unchanged, so a reorder on the squads screen survives a reload.
Meitou-only, for an [autonomous squad](../simulation.md#autonomous-player-squads) (`Saving/AutonomySave`): `meitou autonomous` (bool), its packages in the
NPC platoons' `replacementAI` / `contractjob` / `jobhr`, a contract's `mission target` and `mission employer` as an NPC platoon's;
`meitou independent` (bool) for one the player does not lead; `meitou home` (string: a town building key or a player building id) while a home is
assigned; `meitou work` (string: a workplace key) while a work building is assigned and `meitou conduct` (int: `SquadConduct` bits) while
set, on any player platoon; `meitou autonomy owner` (string: the manifest id of the code mod that switched it on) while it names one. Other player platoons' AI keys stay as read.
A squad a code mod keeps out of the faction size count (`Saving/ModSquadSave`, [modding](../modding.md#registration-surface)): `meitou uncounted` (bool) and
`meitou uncounted owner` (string: the mod's manifest id), each only while set; a squad a mod gave its own purse: `meitou purse` (string: its money
in cats) and `meitou purse owner` (string: the mod's manifest id), each only while set; a squad a mod put to sleep: `meitou dormant` (bool) and `meitou dormant owner`
(string: the mod's manifest id), each only while set; a squad a mod gave its own squad AI options: `meitou squad ai` (int: the `SquadAi` flags) and
`meitou squad ai owner` (string: the mod's manifest id), each only while set. A squad a mod gave a shop ([shopkeepers of the player's faction](../simulation.md#shopkeepers-of-the-players-faction-meitou-only),
`Saving/ShopSave.WritePlayer`): `meitou shop` (string: its stock, as an NPC squad shop's), `meitou shop fills` (int), `meitou shop restock`
(float: the next restock in absolute game hours), `meitou shop owner` and `meitou shop template` (string, each while named), all only while it
has one; its purse is `meitou purse`. Each code mod's tag on the squad (`Squad.ModTags`, `Saving/ModTagSave`):
`meitou mod tag <mod id>` (string), one key per mod, only while set.
A squad's [formation](../game/formations.md) (`Saving/FormationSave`): `meitou formation` (int: `FormationShape`, a value not known loads as a line),
`meitou formation ahead` (bool) and `meitou formation gap` (float: 0 to 32), each only while not the default (Line, false, none).
Who may control a human faction's squad ([ownership and leadership](../simulation.md#ownership-and-leadership), `Saving/SquadControlSave`): `meitou controlled`
(bool) and `meitou controllers` (string: the member keys on its list, one per line; empty: the owner alone), only while the squad has a list;
`meitou owner stepped back` (bool), only while the owner chose not to control the squad.

### Missing character records

A platoon file's character instance whose CHARACTER record the game data lacks (its mod removed; the file holds only the id, not the record) is made
from the Exile `136-gamedata.quack` with its saved states on top, when its id is longer than 2 characters and more than 4 of its state records
were found; the log says "missing character base data assumed to be deleted <id>". Otherwise it is skipped ("Possible problem- leveldata has
missing item from gamedata..."). **Verified** by decompile: ActivePlatoon vtable slot 7 `FUN_14036f6b0`, called by `FUN_14036d7e0` with the
found-states count. The character's record is then the Exile, so the next save writes that id. Meitou does the same (`SavedCharacters.RecordOf`,
player and NPC platoons; a load note instead of the log). **Observed** on #511's save (UWE removed): Rusty loads with the squad, his 6 items and
saved look.

### NPC platoons (Meitou mapping)

The optional [NPC shopping](../simulation.md#npc-shopping) budget stores the last purse check as the PLATOON integer
`meitou shopping day` alongside `money`. [Daily restock](../simulation.md#daily-restock-meitou-only) stores an animal seller's
last stock check in `meitou animal restock day`. Each key is absent until its first eligible check.

A load first gives each placed town the save has no state of a fresh one with its level state's handle, as the import does (`SaveLoader.AddLackingTowns`):
without one nothing of the town is saved (`started`, discovery, its residents' `hometown`), so it made its residents again at every load. **Observed** (#2047,
a reporter's save made under a mod that placed the towns under other instance ids, then loaded without it): 94 placed towns had no state, and a Waystation
had four sets of residents, one per load.

A platoon whose `squad template` the data lacks (a debug spawn's made-up `sandbox <record>`, a removed mod's) is made from the SQUAD_TEMPLATE `blank squad` with its saved
characters (**Verified**, `FUN_1407f85f0`; **Observed** in the original through the harness: two such squads were there after the load). Meitou: `SaveLoader.TemplateRecordOf`.

Every saved NPC platoon with a `basetown` naming a placed town is restored (a characterless town-bound one is skipped). Its town is the one its `hometown` handle
names when that town is the `basetown` (or was replaced by it), else the placed town of that TOWN nearest the platoon (engine choice): several placements share
one TOWN (the four Waystations of `44854-rebirth.mod`; #630 and #2047, where a first-match rule homed another Waystation's residents far away). A `basetown` that is a TOWN
no placed town is now (an older version of a town that changed since) leaves the platoon its `hometown` town's, whose activation then refuses it. An empty
`basetown` is the `hometown` town's own, as the activation reads it ([Keep test](../game/factions-squads-towns.md)). **Observed** (#1271, a reporter's
modded save): captives the original split off town squads have their town's `hometown` and no `basetown`. A platoon running `CAPTURED_NPC`, which the split
gives the split-off or reused platoon of a non-slave captive (**Verified**, `FUN_14079c1c0`), is made at its own place, its cage's, never pinned to its town
(**engine rule**; the original activates every platoon by its own zone). Town-bound ones (an `sqt` 1 platoon, or a template that does not travel) are pinned to their town, and a town holding any
is made of them alone: it makes no residents, default residents, housemates or bar squads (**engine rule**, after the original's: a zone with a save file makes no town
population, [Zone files](#zone-files) Load; Meitou keys it on the saved platoons). A town Meitou made and unloaded before saving keeps its squads as stored
platoons, which the save writes like the town's squads in the world, so a Meitou save holds the residents of every town it made a zone file for
(**Observed**, headless: a new game at The Hub and Squin, and a base-game save at Stack/Mongrel and Shark/Admag, each town left so it unloaded, then save → load → save → load:
the same characters by name, record and stats in each town). A count per
template would not do: housing spends a building on a slot whose rolled squad is empty (68 of 200 `hub squatters` plans), so a town's saved squads are fewer than its entries' `v0`, and the rest rolled
again at load makes new squads (**Observed**, headless new game with town buildings: The Hub 4 of 7 `hub squatters` slots, 36 NPCs; reloaded 42, three more). Each platoon is made with its town (when the town's zone is active, as the
town's fresh squads are). On save, a restored platoon is rewritten
only once loaded (its characters from the world), otherwise only its position/package; a squad the population made is written as a new PLATOON (a regenerated one into its own
platoon's record, its old characters removed, [regeneration](../game/factions-squads-towns.md#off-screen-world)) with the `SaveBuilder` key set plus `basetown` (town id), `hometown` (the town state's `hand`), `homebuilding` (below), `is resident`, `sqt`, `map area sid` / `map area name`
(the BIOME_GROUP of its cell) and `currentPackage` (the package its blackboard runs while its squad is in the world, else the one it unloaded with; the original writes the active platoon's, `FUN_140372ef0`). Dialogue-given AI (`AiSave`, every written or rewritten platoon, wild and homeless ones too, so a bought slave's contract outlives a load): `contractjob` (the contract
AI_PACKAGE id, "" none), `jobhr` (float, the game hours it ends at: the start time + its hours, 10 min under 1 h; `FUN_140272240`), `replacementAI` (the `change AI` package,
"" the template's), read and written by `FUN_140272c20` / `FUN_14026c2d0` (**Observed**). The running package writes and reads its own handles on the same record: `mission target` (whom the contract is aimed at, a bodyguard's employer), `mission town`, `mission employer` (`FUN_140269640` / `FUN_140269790`, package vfuncs +0x20 / +0x28, **Verified**); Meitou writes them for a running contract (`AiSave`; a record that held none keeps the other package's own as read, **Observed**: one game's 117
non-contract `mission target`s survive a headless load and save): `mission target` a character, or for a base defence the mission town's handle
(a headless capture of a bodyguard contract reads back to the employer, **Observed**); `mission town` the contract's mission town (`Blackboard.ContractTown`:
the player town nearest the squad when hired, both contracts' starts, `FUN_140289490` / `FUN_14028a170`, **Verified**; written while the contract runs,
cleared once a contract the record held has ended, else left as read); `mission employer` the hirer, once known. The blackboard's `target town`
(+0xf0, `FUN_14026c2d0` writes it, the null handle for none; `FUN_140272c20` reads it back when it names one, **Verified**) is written while a contract
runs: a base defender's outpost, the null handle for a bodyguard (its start clears it). A load puts the saved hands back after the package's start
([ai](../game/ai.md#package-classes)); a headless hire, save and load reads them back (**Observed**). Code-mod keys (engine keys, each written only when set; the original reads keys by name and ignores them, [modding](../modding.md#registration-surface)): `meitou mod spawn` (bool, `ModPlatoonSave`: a `SpawnPlatoon` platoon, written as a characterless stand-in also before it first loads and loaded as a roaming one whatever its template, its size kept as a campaign stand-in's) with `meitou mod key` (string, its member key in hex, so it is planned again as the same squad) and `meitou mod cap` (int, its member cap, `SpawnPlatoon`'s `maxMembers`, only when set), the mark and the key also on a homeless squad `DraftSquad` drafted, which loads as a homeless platoon (while its characters are out of the world it also has the vec3 `meitou guest anchor` of the [guest mark](#npc-platoons), the place its characters' saved places belong to, so they come along with one that travelled), `meitou mod tag` (string, `Platoon.ModTag`), one `meitou mod tag <mod id>` (string) per mod for `Platoon.ModTags`, a hold a mod took in its name (`Platoon.HoldOwner`): `meitou mod hold` (string, the mod id), `meitou mod goal` (vector3, its goal point with Y 0), `meitou mod follow` (string, the followed character's lasting id in hex) and `meitou mod arrived` (bool) (all these marks are read back for a wild platoon as for any other, `SaveLoader.ReadSavedState`) , `meitou any range` (bool, `AiSave`, with a contract: `StartContract.AnyRange`) and `meitou packages` (string, `AiSave`, with `replacementAI`: a `SetSquadPackages` board, `slot:package id` entries joined by `|` in the board's order; `replacementAI` names the first, which the original runs alone; an entry that does not read or a package the data lacks loads `replacementAI` alone). Campaign key (engine key, written only when set): `meitou phase package` (bool, `AiSave`, with a contract: it is a campaign's phase package, which ends by its class's finished test rather than `jobhr`, `Blackboard.PhaseContract`; a save without it loads the contract as a timed one until its campaign gives it again, except a contract of a class only campaigns run in the data, 1, 25, 19, 20, 32 and 31, which loads as a phase package regardless). A retreat's or a shipping's own mission town (`Blackboard.MissionTown`, which the original keeps in the package's one `mission town` hand) is written under `mission town` and read back over what its start chose when it names a placed town. **Observed** (headless load of three base-game
saves): NPCs within 5 units of their saved positions (one: 4 of 107 differ in Y only, flat test ground); a Meitou save → load restores them
exactly with no fresh squads for that save and a new game (with town buildings: 36 NPCs after two save → load cycles for a new game at The Hub; four base-game saves keep
86, 116, 18, 114). A pinned platoon is homed in the building its `homebuilding` handle names (state `<id>-S23`
of zone C-1, X = c % 64, Y = c / 64; ids repeat across zones; a zone without a file: the building whose level state has that handle); that building is taken
out of the town's free homes. **Unknown:** how the original reuses the saved package.

PLATOON keys (**Verified**):
- `sqt` is the town pool the platoon counts against (platoon +0xa8; by code: written by `FUN_140372ef0`, read by `FUN_1407ed0f0`, setter `FUN_1409c44b0` makes 0 into 1
  and 3+ into 2, default 2): 1 residents (and bar squads, and factory `slaves` squads unless `roaming military` sets 2, **Verified** `FUN_140583a10`), 2 roaming (and factory `prisoners`, **Verified** `FUN_140583a10`); every wild platoon of the samples has 2 (nests have only pool 2).
- `canref` (bool, platoon +0xd8, **Verified** by code): cleared on factory `slaves` and `prisoners` (`FUN_140583a10`) and separated captives (`FUN_14079c1c0`); pool regeneration checks it (`FUN_1408f6a40`). Meitou reads and writes it via `Platoon.CanRegenerate` (clearing it on slave-created platoons).
- `persistent` (platoon +0x115, [persistent platoons](../game/factions-squads-towns.md#1-object-model)) is true on every `sqt` 1 platoon (census of nine
  saves: residents, bar squads and the player's, 0 exceptions) and false on most `sqt` 2 ones (some `sqt` 2
  town platoons are persistent; an occupation sets it, [ai.md](../game/ai.md#package-classes)). Meitou writes true with `sqt` 1 and false
  with 2 but while the platoon's package is an occupation, or for a platoon persistent on its own (a dismissed character's), which stays so
  in every later save; written false, the original would delete a resident squad when it leaves the loaded area.
- `is resident` (platoon +0x116, written by `FUN_140372ef0` from the object) is set exactly on the platoons with a `homebuilding` in the census of four base-game saves
  (0 exceptions); whether those saves hold never-activated platoons was not checked, so the rule is known for made platoons only. Meitou writes both for a squad with a home.
  **Observed** exception on one save (a new game saved at once, unmodded; not a rule of fresh saves in general): `sqt` 1, `persistent` platoons with a `homebuilding`,
  `is resident` false, `never been activated` true and no platoon file. The two of them with a `char count` in the camera block's zones next to the player's
  appeared 4 to 6 simulated s after load (5 of 5 runs), one in the player's zone at once; their sizes varied by run.
- `never been activated` is platoon +0x114 (**Verified**, by code). Activation (`FUN_1404ffad0`) builds the platoon's squad from its template into the same platoon object
  (`FUN_140583a10`) when +0x114 is set (also when it has no characters and an empty string at its active object's +0x18, likely the file name), else loads its file; it then clears +0x114 (a `regenerates` remake, +0x118 = 1, sets it
  first, **Verified** `FUN_1404ffad0`). The saver (`FUN_140372ef0`) writes a loaded platoon with `never been activated` 0, `content file` `platoon/<name>.platoon` and
  `char count` its members, an unloaded one with +0x114 and its kept `char count`, so a made platoon is never written as never activated. A declared-dead one (`dead`
  +0x1f0, a platoon of a faction whose vfunc-0x58 object has +0x250 null, likely not the player's, **Observed**) is not written (dropped from the save) unless it is
  loaded and a member is alive (+0x5bc clear) or carried (+0x3d4), or a platoon of the list from `FUN_1407f2490` (that it is the player's: **Observed**, inferred) is within 500 on X/Z (250000 squared); then it
  is written as above with its dead (**Verified**, decompile). A wiped `regenerates` squad is not declared dead and is written as usual. Meitou applies the rule to
  every NPC squad it writes (`SaveCapture.KeepsDead`): a squad of no platoon (wild, stray, or a town's) is declared dead with no one left alive unless it is a
  town's or nest's whose template `regenerates` and whose site is not `ded`, and its place is then where its last member died; a save's platoon that loaded with
  only its dead (made as corpses with no squad) counts as declared dead at its saved place, its decayed corpses leaving the list; a declared-dead one not made
  yet since the load counts as loaded at its saved place with the living of the save (the original makes the loaded zones' platoons active at load); one
  unloaded since (a campaign's stand-in or stored squad) is dropped. The original does save living people in platoons with `dead` set: 126 such squads in
  38 of 142 of its saves, for example a slaver with a captive and ten Dust Bandits, still there in saves it wrote later (**Observed**).
  **Observed** (headless, #860, two save/load rounds each): 21 Holy Nation soldiers of a platoon and two wild squads of 13 and 7,
  killed beside the player, load back as corpses where they fell, also when the second save is made 5 ticks after the load; Squin's wiped `regenerates` gate guards, saved with
  the player 1400 away, are made afresh at the load; with the player over 500 away at the second save, the soldiers are
  dropped; knocked-out NPCs round-trip either way. Meitou (`SaveLoader.Unmade`, engine rule): only a file-less, never-activated town platoon with `char count` > 0 and a BUILDING
  `homebuilding` becomes a stand-in made from its template on activation (in the player's box at load, else after its 5 s dwell, `PopulationSystem.ActivatesAtLoad`);
  other file-less town platoons stay in the save as they are. Its pool counts `char count` until it is made, and a save then writes its squad into the same record
  (name, handle, `is resident`, `sqt`, homes kept) with `never been activated` false; making it clears the flag on its record at once. Wiped out before a save, it
  follows the rule above (a dead one dropped, else written with its dead), so it is never made again at a later load. A town that makes its own residents (pool not `started`, no other squad of the
  save) drops its unmade stand-ins instead, so they are not doubled.
- `hometown` (handle) puts the platoon into that town's or nest's pool at load (`FUN_1407ec8d0`; the platoon's faction and player status must match the town's);
  the pool counts living characters, `char count` while the platoon is not active (`FUN_1408f6a40`). `basetown` is only kept as a TOWN record pointer.
  Meitou rewrites `char count` from the platoon file when it saves, and keeps the save's value for a platoon with no file.
- `homebuilding` (handle) is bound through the game's per-frame system-message queue (`FUN_1407b65b0`): only if the building resolves that frame, else the message is
  dropped. Meitou writes the handle of the building's state in the save's zone file (a Meitou save writes a file for
  every visited zone, [Zone files](#zone-files)), else its level-data handle ([handles](#object-handles-and-slot-lists)).
- `slave count` and `slave<k>` (handles, `C` / `CS` / `I` / `S` / `TYPE`, 1 CHARACTER): the platoon's slave list, the Ownerships set the medic
  finder's pass 3 walks ([medic jobs](../game/ai-tasks.md#medic-jobs)). The original writes it (**Observed**: a save the original wrote of a long game with many
  towns visited: 77 entries over 538 platoon records) and does not rebuild it from the slaves' `slaver` handles at load: the character loader (`FUN_140627b30`, **Verified**) copies `slaver` into
  the owner handle `+0x328` only, while the insert into the owner's set is done by the owner setters (`FUN_14032e430`, `setChainedMode`
  `FUN_14032e590`, **Verified**). **Observed** in that save: entries in ascending `C`, then `I`; 74 of the 77 are slaves in state 1 whose `slaver`
  names a character of the listing platoon, none a member of it; 2 are free characters with a null `slaver` and 1 names no character of the save
  (stale entries); its 8 escaped slaves (state 2) still have a `slaver` but no list names them. Meitou (`SlaveListSave`) writes the list of each
  platoon whose squad it knows (player, world, stored, wild and touched saved platoons; others keep the list they were read with) from the state-1
  slaves obeying that squad (`SlaveMaster`), keeping read entries the save still holds whose master it does not know (a character it did not write,
  or a slave still waiting for its listed master); at load a listed slave takes the listing platoon's squad as master, and its faction as owner when it has none, over its `slaver`
  handle, which decides only for an unlisted slave or one whose listing platoon is gone.
- A platoon with a `homebuilding` of type 0 owns it: `owned stuff count` 1 and `owned0` the same handle; one without has 0 (**Observed**: 6563 and 3915
  platoons of saves the original wrote, no exception). The load (`FUN_140624640`) restores the list as it is saved and does not add the home. With the home
  missing from it (**Observed** live in Stack, 1.0.65, one save with only these keys changed, against an original save): residents on 43 Staying home
  stand in the middle of the house instead of operating its furniture, the church's staff do not stay home at all, and when the player buys the house the
  one at home stays in it, aimless, while the squad loses its home all the same. An entry naming another building does the same as none; the price and a
  shop's window do not change. Meitou adds the missing entry to every platoon it saves (`SaveCapture.WriteOwnedHomes`), an older Meitou save's too.
- A platoon moved out of a house the player bought, or a code mod took over or ruined: `homebuilding` its new home, else the null handle (C 0, TYPE 11); `owned stuff count` and
  `owned<k>` with that house's entry replaced by the new home, else dropped; `persistent` false when it got no home; `is resident`, `sqt` and
  `hometown` as they were (**Observed**: Squin's `Shek Kingdom_15`, the Longhouse's residents, has the Longhouse as `homebuilding` and `owned0`,
  `owned stuff count` 1 and `persistent` true in a new Rebirth game, and in the same game once it is bought, a null `homebuilding`, `owned stuff count`
  0 and no `owned0`, `persistent` false, `is resident` true, `sqt` 1 and the same `hometown`). Meitou writes a save's platoon so when its saved home
  is a house bought, taken over or ruined so since, or it moved out of it and the house stands again or is its city's again (`SaveCapture.WriteMovedOut`; it moves out
  again at each load, `AiSystem.Evict`), and a platoon it made itself with the
  home `Evict` gave it and not persistent when it got none (`Squad.MovedOut`). A platoon with `is resident`, `sqt` 1, `persistent` false, a null `homebuilding`
  and no `dead` loads as moved out (`Platoon.MovedOut`, [purchases](../simulation.md#town-house-purchases)). That an old `homebuilding` kept in the save made the original's
  former residents shoo the player out of a house bought in MeitouClient is an inference from the saves and the shoo goal's rules, not tested.
- `inventory refresh time` (float) is a trader platoon's next restock in absolute game hours (day x 24 + hour) (**Observed**: one game's 107 and its next save's 117
  trader platoons; the largest is 200.3 at clock 177.4 and 207.7 at 186.6, about the clock + a 24 h `vendors refresh time`; three or four are 0). Meitou writes it for every
  shop with Meitou's own `meitou shop` (string: a virtual squad shop's stock as JSON, `[]` when empty and for a building or bag-backed shop, whose goods its containers or members' worn backpacks keep; the container format of [locks](../game/locks.md)), `meitou shop fills` (int, the next
  fill's roll key) and `meitou shop bags` (bool, written only when set for a bag-backed homeless squad shop), and restores the shop from them when it makes the platoon (the next restock against the current clock, which is the save's from the start of the load, and at most one
  `vendors refresh time` away, an engine choice that repairs older Meitou saves; an older Meitou save's `meitou shop` stock for a bag-backed caravan moves into its worn backpacks on load); without `meitou shop` (a save of the original) a building shop or bag-backed caravan is loaded as filled with its containers' or backpacks' goods until that time, a bagless squad shop is filled anew ([economy](../game/economy.md#building-shops-observed-decompile)). Items' stolen marks are not kept. **Observed**
  (headless, real data): two squad shops (one with an item taken out) come back with the same items, cells, purse, fill count and restock tick (±1); a building shop
  (merged grid of its home's containers, wider than 18 when they are) is restored by code only, and loses the cells past 18 if its home does not resolve.
- PLATOON `meitou vendor gone` (float, absolute game hours), `meitou vendor` (string, the lasting id of the vendor that went, 16 hex digits; [character
  ids](#character-ids)) and `meitou vendor record` (string, its CHARACTER): a shop waiting for a new vendor under the server's
  [vendor respawn](../simulation.md#vendor-respawn-meitou-only), written only while it waits.
- PLATOON `inventory refresh time` stores the absolute midnight for [daily restock](../simulation.md#daily-restock-meitou-only).
  Legacy `meitou restock waits` schedules the next midnight on load and is removed on write.
- PLATOON `meitou player purses` (string, a JSON object of faction string id to cats): each player faction's share of the shop's purse under the
  server's [per-player vendor cats](../simulation.md#per-player-vendor-cats-meitou-only), written only while a faction has one.

### Wild and nest platoons (Meitou mapping)

A wild platoon is one whose `basetown` is no placed town: its `hometown` naming a nest of the [town list](#nests-town-list) makes it that nest's, no `hometown` and no
placed `basetown` makes it homeless (in the samples `basetown` is the nest's TOWN or empty), and so does a nest the save no longer holds ([wiped-out nests](#wiped-out-nests)). **Observed** census: one save holds 6 nest and 5 homeless platoons
(49 characters, 8 dead), a second 0 and 4 (10), a third 4 and 3 (67), all `sqt` 2. Meitou (`SaveLoader.LoadWildPlatoon`, `PopulationWild.cs`) loads each as a stand-in
at its saved place that travels only for a code mod and is made as its saved characters when its zone is active: a nest's counts its living members against the nest's pool (as the
original), a homeless one, but one a code mod drafted, counts as one of the squads of the sector it stands in (the original files a platoon in the sector of its position, **Verified** by code
`FUN_1408f6c80`, but a loaded one starts in the sector at the origin and is moved later, so for a while its real sector may spawn beside it; engine choice: bound at once).
Its handle is known to the load as a town platoon's is (`SaveLoader.AddPlatoon`, read through `SavedPopulation.PlatoonOf`), so a slave's `slaver` or a platoon's slave list naming it
waits for its squad while it is a stand-in instead of reading it as gone (a slave held by a homeless slaver caravan stays its slave across a load, #2895). A war's member or leader,
a split's parent and a slave squad's master never resolve to a wild one, as the live rules never let those be wild.
A nest squad is bound to its nest however far it stands (saves hold nest squads kilometres away), so its town goals walk it back, as the original's town hand (the nest, [town goals](../game/ai-tasks.md#town-goals)). On save the wild squads the
population made are written as new platoons: a nest's with `basetown` = its TOWN and `hometown` = the nest's handle, a homeless one with neither, `sqt` 2, `map area sid` / `map area name` its patrol's
BIOME_GROUP (else its cell's; [patrol task](../game/factions-squads-towns.md#off-screen-world)), which a load reads back as that group.
**Meitou** [local patrols](../dedicated-server.md#server-config) store the sector squad's spawn in PLATOON vector `meitou patrol origin`
(X, 0, Z), including when unloaded. Without the key the squad starts from its saved place after position repairs.
NPC squads of no town, platoon or wild site (a dismissed character's, a slave bought free or handed over, one separated by dialogue) are written the same way as homeless
platoons with `persistent` true (as the original's dismissed platoon; engine choice for the others), so they load as homeless wild platoons of the sector they stand in
(counted among its squads); a save's platoon with `persistent` set is never despawned off screen (`PopulationRoaming.Kept`, as the original keeps persistent platoons). A member made from a saved NPC platoon that left it for such a squad (a slave bought free, one split
off by dialogue: `SavedPopulation.Leave`) is written with it in a record of its own and drops out of its old platoon's file (`SaveCapture.OwnRecord`), as the original's
split moves it into the new platoon (`FUN_1405ce4e0`, **Verified**); the player platoon files take only player characters and the slots of loaded player platoons (#619).
**Observed** (headless, the same three saves, the player moved next to each wild platoon): 41 of 49, 10 of 10, 67 of 67 saved wild characters made (the rest dead in the
save), each at its saved position (0 units off); a held nest or sector made only its remainder; a Meitou save → load gives the same wild characters at the same places
(78, 10, 96) and no fresh wild squads. A wild platoon with no file, `never been activated` and a `char count` (`SaveLoader.UnmadeWild`) is a stand-in the same way, made
from its template into the platoon when it activates, at load wherever it is wanted (`FUN_1404ffad0`, above; `PopulationSystem.ActivatesAtLoad`).
Meitou keeps the generated characters in `Platoon.Stored` when unloaded and writes them into the original platoon with
`never been activated` false, retaining its nest or homeless metadata; later loads restore those characters instead of rolling the template.
**Observed** (a save at Sho-Battai): 12 such `sqt` 2 platoons in the desert round the town, which the original makes at their saved places.

### Nests (town list)

**Verified** by code (`FUN_140935120` from `loadGame`, factory `FUN_140581770`, `Nest` constructor `FUN_140934ab0`): each GAMESTATE_TOWN_INSTANCE_LIST entry whose target
TOWN has `type` 0 becomes a nest at the entry's position; its handle is the `hand` of the entry's state (a null one gets a new random handle); no other key of the
`Nest state` is read. Entries (**Observed**, three base-game saves: 13, 150, 150): id `<n>-quick.save-INGAME`, zero quaternion, state `<id>-S5e` named
`Nest state <TOWN name> <k>` (`k` a rising number with gaps), keys `hand` (type 85, a town container `C`), `started`, `explored`,
`recently discovered`, `discovered`, `ded`, `is nest` true, `faction`, `artifacts count`, floats `popd2` (= the TOWN's `nest resident population` in every sample) and
`pop2` (≤ it), `popd`, `pop`, `tod` (0). A [relocated nest](../simulation.md#nest-respawn-meitou-only) keeps its instance at the new
position and two floats `meitou nest origin x` and `meitou nest origin z` for matching the original layout roll.
Some have `zzX0` / `zzY0`; Meitou's `meitou wiped since` (float, the game hour the server's
[nest respawn](../simulation.md#nest-respawn-meitou-only) first found it `ded`, written only while it waits) and `meitou loot since` (float, the
game hour the server's [loot respawn](../simulation.md#loot-respawn-meitou-only) first found a camp item gone, written only while one is missing;
a level town's state has it too, and `meitou uniques since`, float, the game hour the server's
[unique respawn](../simulation.md#unique-respawn-meitou-only) first found one of its unique items gone). The states sit before the list. A save holds only the nests made so far (the first: 13; the original
adds them as areas tick). Meitou takes a save's nests first and rolls the rest of each group's count from the world seed (CAMERA `meitou seed`, restored on load).
A Meitou save likewise holds only the nests made so far: the save's own plus the rolled ones that have loaded (a squad made, or a saved one at it), at the spot they
loaded at, with its pool's `pop2` / `popd2` / `ded` / `tod` (a new nest: `popd2` = `nest resident population`, `pop2` 0.7 of it, grown since), `started` true and the player's knowledge as `discovered` / `explored`. On load the roll runs in its
fixed order and leaves out each roll whose spot (or marker) a saved nest holds, without counting it against the group's count, so whichever subset was saved the
unwritten nests come out at their old places and no nest is rolled twice (the saved one takes over that roll's key for its squads); a rolled nest's place uses a
random stream apart from its TOWN pick. **Observed** (headless, those three base saves and a new game, the player sent to 3-4 nests): saved nests = base (13, 150,
150, 0) + the started ones (3, 3, 4, 4); reloaded with another launch seed, all 325 nests (TOWN and position) and every nest squad's nest equal those before.
A rolled nest that loads but makes no squad is not written (rolled again). Older Meitou saves' `meitou-nest:` camp states are still read.

A saved nest is filed under the group of the cell it stands in, but any group's roll finds it: a spot pushed out of a town can land in another group's cell. Such a
nest moves to the rolling group and takes its place there; if its cell's group was laid out first, it stays there and that group rolls one nest fewer. A later entry
of the same TOWN within 1 of an earlier one is a twin: its platoons go to the earlier one's site, and it gets no site, camp or items of its own. Twins come from
older Meitou saves, whose load missed such a nest and wrote it again as a new entry (#2653). **Observed** (a multiplayer server's save after several restarts):
five `Nest of Beak Things` entries at one spot 3 × Mourn's radius out, in another group's cell, with 125 eggs on its 22 places.

#### A town's own nests

A placed town's state lists the nests it scatters as instances `nest<k>` (k from 0): the town itself at its centre when it has `spawn in town centre` (no state), then
each home whose resident template names a `nest`: target = that TOWN, position = the home's X and Z and its world height, rotation the identity, and one state, a record of type 39
(STATE, name `0`, id `nest<k>-S27` or `<n>-quick.save-INGAME`) whose only keys are the home building's handle under the prefix `B` (`BTYPE` 0, `BC`, `BCS`, `BI`, `BS`).
**Verified** against five original saves (Deadhive Overrun, The Hub, Bast, two Lost Libraries, a Ruined Holy Outpost): all 25 entries with a state name a home whose template has that nest.
Wild nests' states have no list.

The original stands the homes' campfires, seats, torches and poles from this list alone when it loads a town already housed. **Observed** (1.0.65 through KenshiHarness): Deadhive Overrun
without the list has the 6 poles of its centre, still 6 after the original saved and loaded it again, and 74 with it; The Hub has 7 camp beds without and 23 with it, as in the original's own save.

**Meitou** finds these nests from the housing and does not read the list; saving writes it for each placed town (`TownNestSave`), for homes the save has a building state of, none for a home the
player owns or a [cleared camp](#folder-and-state-mapping). A list that names the same nests and homes stays as loaded; a save of an earlier version gets its list at the next save.

#### Wiped-out nests

- The original writes no entry for a wiped-out nest: `Nest`'s state maker (`FUN_14036e8f0`, slot 17) returns an empty one when slot 81 (`FUN_140927470`: the
  `ded` byte +8 of the population manager at +0xe0) is set. **Verified** (1.0.65, disassembly; `Town` has another slot 17, so placed towns keep `ded`).
  So every load, in the same run or after a restart, replaces it by the area tick ([nests](../game/factions-squads-towns.md#off-screen-world)).
  **Observed** (1.0.65 through KenshiHarness, no gameplay mods): in 8 loads 11 wiped-out nests (Beak Things, Wolf Den, Dust Bandit Camp) gave 11 others of
  the same TOWN, none at an old place; in 4 loads a wiped `Fog Deathyard` at a fixed marker gave one at another free marker; without a load
  none came in 52 game hours.
- What it leaves (**Observed**, same runs): its meshes and buildings are gone, its loose items stay with their `persist` handle, which names nothing
  now. A squad it still had loads where it stood, without a home: the next save writes a null `hometown`, `basetown` kept.
- An entry with `ded` set, which only Meitou writes, loads as a dead nest and is missing from the original's next save (**Observed**).
- Meitou: the entry stays in the save with `ded`, as the mark of a spent roll, since the same seed would put the nest back at its place at every load.
  A load (`SaveLoader.ReadNests`) makes no nest of it, gives it no place in the group's count and leaves its roll out; its squads load homeless. A group with
  fixed markers takes wiped-out nests' markers last. The new nest comes from the group's next roll, so loading the same save again gives the
  same one (engine choice; the original draws anew each time). A server's [nest respawn](../simulation.md#nest-respawn-meitou-only) keeps the `ded` nests.

### Zone files

**When** (**Verified** by code): `ZoneMapContent::deactivate` (`FUN_1409fe980`) saves a zone (`FUN_14036dde0`) into the save file system's working folder when it
unloads (single-zone unload `FUN_140a0a4f0` passes its flag on; unloading every zone, `FUN_140a0a7b0`, does not save), and `saveGame` saves every loaded zone
(`FUN_14036e450`). The zone's container gets a `0-buildinglist` (type 30, name "0") from its buildings, then `1-itemlist` from its loose items (on an unload only those with a `persist` handle, [zone unload](../game/carry-loot.md#ground-items-and-zone-unload)); a list left empty is
deleted; a container with no record left deletes the zone file, else it is written, and the zone's has-file flag (the CAMERA `zones` value) follows. So a save holds a
file for every zone loaded in the playthrough that has a building or item (one base-game save: 11 files, 4 without a building). "Delaying saving zone" (`FUN_1403c8cb0`) is not this:
it writes the navmesh tile cache (`FUN_1403a6f40`, `data/newland/land/navtiles/`) and waits, retrying on a later call with no timer, while a game save runs or its lock is held (**Verified** by code). Platoon files are written only by `saveGame` (`FUN_140372ef0`), every platoon of both faction lists, active and unloaded, with no dirty filter (**Verified** by code), so a save holds the residents of every town ever loaded ([persistent platoons](../game/factions-squads-towns.md#1-object-model)).

**Load** (**Verified** by code, `FUN_1409ffad0`): the level layers' zone files are loaded into the zone's container, then the save's file into the same container
(by the layers' merge rules, not read in the code: a key the file lacks keeps the level value). No save file means a fresh zone, whose towns make their residents. A file makes it not fresh, unless a town of the zone
has an override world state (its lists are then replaced) or `0-buildinglist` holds `imported`.

**Content** (**Observed**, census of four base-game saves against the merged level files, 275 zone files):
- `0-buildinglist`: every placed building of the zone, the level ones (6688) with the level id, position and rotation (the target differs in 179, see [Unknowns](#unknowns)), the ones made
  in play with `<n>-zone<X>.<Y>-INGAME` ids; an empty-target, zero-position entry with no state for each level id a later layer clears (107 of 107; never for a layer's removal
  of an id no earlier layer places, 0 of 147); an entry whose building cannot be made (undefined target) is gone. Instance states: `[<inventory state>, <id>-S23]`, the inventory
  only when it holds items (a new `-zoneX.Y-INGAME` INVENTORY_STATE).
- A level building's GAMESTATE_BUILDING has the level state's keys with: `serialised interior` 1 added (all 36561 saved states); `is public night` and `is outside` never
  written; always `pause`, `destroyed`, `name`, `flags`, `residents template`, `squad template`; a lock's `hardness` and each door i's `hardness<i>` = the
  BUILDING's `hardness` (3093 of 3093, 614 of 614) and `pause<i>` false; `internalbuildings-<k>` naming the generated furniture (43010 of the level states' 43031 such handles
  name no level building); `town` the town the building belongs to (3726 of 6743 name another town than the level state; the town states keep the level `hand`, 304 of 304 in
  two of them). Record flags 0, name "0".
- Meitou: a replaced town's buildings are written with the targets its faction's swaps gave them ([town overrides](../game/factions-squads-towns.md#town-overrides)),
  "" for one not made, each changed one with a state made from its level state; the town's state then has `meitou building swaps` (bool). A load takes the
  targets of a town with it as they are. Without it the buildings that still have the first faction's target are swapped at the load: the own zone's in the
  original's save, every zone's in an older Meitou one (`meitou seed`), which kept the first faction's buildings everywhere. Zones without a file, and
  buildings whose target the data lacks (a removed mod's; their entries stay), are swapped from the level files' targets. A house a human faction owns has
  its file's target, in an imported game's file too.
- `serialised interior` = 1 stops the building factory (`FUN_14057cc70`) from generating the interior (**Verified** by code); absent or another value, it is generated.
- A serialised interior's entries (**Verified**, `meitou-tools probe <save> interiors` on one game: Meitou's written states against the save's, 14660 furniture
  entries and 5627 item groups of 283 houses, every key of each; only live state differs: lock rolls, `batterycharge`, a lit campfire, a farm's keys).
  One entry per object the house's interior and exterior layouts place, a record with `is node` excepted (none of 4485 saved); id
  `<n>-zone<X>.<Y>-INGAME`, world position and rotation, state `<id>-S23`. Every state: `is inside building` true, `isInsideBuilding` the house's
  handle (the factory skips an entry whose parent it cannot find, `FUN_14057cc70`), its own `handle` (slot in the zone's list), `floornum`,
  `flags`, `version`, `serialised interior` 1, null `residents`, `foliage` / `pause` / `destroyed` false, `is complete` and `is public day` true
  (whatever the house's), `world Y pos`, `player furniture Y offset` (its height less the house's `world Y pos`), `construction progress` (the
  build target) and `<i>construction mats` (each material in full), `name` (the record's), `owner faction ID` (the house's), empty
  `squad template` / `residents template`. By the record's `functionality`: any has `broken`, `power on`, `gets battery`, `batterycharge`;
  function 15 (light) a null `mounted` handle; function 8 (cage) or `has lock` has `locked`, `lock lvl`, `hardness`; functions 1, 4, 5, 10, 23
  have `resource mult` 1, `production amount` and one `consumption amount-<k>` per input section, a bench (10) also `num crafts`, `repeat`,
  `craft partial item size`; `usagenode_<k>` only while used. The house's state names each furniture entry by `internalbuildings-<k>`
  (`FUN_1405547f0`). An item slot's entry targets its ITEM_PLACEMENT_GROUP, with a state of that type under its own `<n>-zone<X>.<Y>-INGAME`
  id (`is inside building`, `isInsideBuilding`, `floornum`, `respawn time`, `base data sid`) and no handle; the item it holds is an ITEM record named by
  the state's one instance, "1" (no states), which has the item's world position and rotation (X and Z the slot's, **Observed**, 174 items); the ITEM has a loose
  item's keys, `insideBuilding` the house's handle and `ownedby` the residents' leader. Its height is above the
  [building ground](zones.md#placement-height) (**Verified**, 1.0.65: 1,462 groups the original saved in three towns, one of them over deep water,
  against their layout slots, all within 0.01), and a group made with no parent building adds its zone's ground height to its own
  (`FUN_1405534f0`, `FUN_1409b3710`, **Verified** by code). Over deep water the original loads its own saved groups lower, by the depth under the
  level 100 (**Verified** live: 202 of 202, 18 to 79 units).
  The original keeps a loaded entry as it is saved (**Observed**, harness: a Meitou-written interior of 242 objects and 36 groups loaded and saved
  again came back with the same ids, handles and values, `usagenode_<k>` added).
- Meitou (`Saving/InteriorSave`) writes a house's interior this way when one of its layout's cages holds a prisoner, one of its machines is
  no longer as it was made (Town machines, above) or one of its containers holds goods, and its state has no `serialised interior` 1 (a zone file Meitou
  made): a standing house that was neither bought nor furnished anew by an override, nor is the player's. The locks are
  the fixtures' (else the house's `meitou lock <i>`), an empty slot's `respawn time` its due hour, new handles take the slots after the
  zone's last, and the machine and furniture-inventory writers then fill the entries as they do the original's. A group's height is taken
  above Meitou's terrain height, at least the water level (**Observed**, one game: within 0.5 of the saved height for 4370 of 5627 groups,
  within 2 for 5276; under water the original's reference is 100.0). **Observed** (headless, feedback save of #1026): the slave shop's
  49 objects and 19 groups and the police station's are written, a reload registers the same fixtures, occupants and container items, and
  a second save writes the same file; (harness) the original loads it with the prisoner "Locked (lvl: 22)", still held an hour later, and
  the shop's chest holding the 3 stacks Meitou saved.
- An interior the original makes again has empty containers (**Observed**, 1.0.65 live, a new Meitou game saved in Stack with the goods only under
  `meitou container`: 330 containers, 1 with an item, the traders' purses as saved). Loading does not fill them: with only the platoons' `inventory
  refresh time` set to the past the traders' containers were filled at the load (109 with goods), the residents' stayed empty; left alone, the
  traders' came with the next restock a day later. With the interior written the original shows each container as saved (Stack and Squin, 536 of 537; a well fills itself, also in a save of the original).
  `FurnitureInventorySave.WriteLeft` moves the goods an older Meitou save holds for a town that is not registered now into the entries too.
- A ruin (`destroyed` true) has no entry inside it: no state names it as `isInsideBuilding` (**Observed**, five
  saves); its `internalbuildings-<k>` handles may name objects that are gone, their slots kept in the slot list
  ([ruins](../game/buildings-production.md#ruined-by-residents)). Meitou (`Saving/RuinSave`): a capture removes each entry inside a town building the
  world holds as a ruin, writes `destroyed` and is no human faction's, with its GAMESTATE_BUILDING and listed INVENTORY_STATE and items; the
  handles and slots stay. A piece the player placed in such a ruin is a site of the world, not the house's furniture, and stays (engine reading:
  the original lets one be placed there, and no original save with one was seen).
  **Observed** (headless): an unchanged capture of two original games or four Meitou-written saves removes none; the Stack's Power Station shack set destroyed removes its 7 entries,
  Battery Bank `10406-zone20.28-INGAME` among them, the Stationhouse its 170 with 46 inventory and item records. Every saved ruin state
  without `serialised interior` (a zone file Meitou made) gets it as 1, as the original's ruins all have it: without it the factory would
  make a ruin's interior from its layout name. A house a town override reset that stands with an interior layout placing objects, and has no
  saved entry inside it (a ruin stood up again: the original's override makes its objects anew), loses the key, so the original makes its
  interior from its names; with it the house would load empty. A standing home an override furnished anew, in any of its town's zones
  (`FixtureRegistry.IsRebuilt`, [town overrides](../game/factions-squads-towns.md#town-overrides)), loses its saved entries as a ruin does and
  then the key, and its state loses Meitou's container and lock keys of the old objects; with them the original would load the old layout's
  objects under the new names. **Observed** (headless, one game): an unchanged capture writes every zone file
  as it does without `RuinSave`; Free Settlement saved into a zone file Meitou made gives its 8 ruins the key and a second save keeps it;
  after Stoat's Yabuta override stands 3 of half destroyed's ruins up (`39.16:12`, `:24`, `:30-Newwworld-INGAME`) those 3 states lose it.
- Slot list: the last level layer's list (a layer without one empties it), plus slots allocated in play (the lists Meitou makes this way are within the saved ones in 181 of 183 files, the other two lack
  one slot each). `nextId` can be above the highest record id.
- **Observed** in Kenshi 1.0.65, a Fog Islands nest at 17:00, camera on a player prisoner being eaten. The occupied Prisoner Pole has a
  `0-buildinglist` entry at the prisoner's X/Z with Y 0. Its building state names the nest by a type-85 `town` handle and has `locked` true
  and `lock lvl` 27. The prisoner's `in what` resolves to that entry. Three live loads showed Locked (lvl: 27).
  **Observed** after Escape in the same scene. A new original save had no building entry for that pole. The character loaded free.
  Left until the nest unloaded and visited again (4 returns), none of its poles was locked.
- **Which scattered pieces a zone file holds** (**Verified** by code): a building whose `town` is a nest, or that `FUN_140930120` scattered (Building `+0x241`), is written
  only when it is a cage (function 8) with a user (`FUN_140550120`, asked by `FUN_14036c9e0`), whoever it is. A load gives the pole its saved `locked` and `lock lvl` and puts
  the prisoner back (`FUN_140627b30`, or each frame until the pole stands, `FUN_140797ec0`) without locking it. **Observed**, 1.0.65: a player's character that got onto a
  scattered pole and a Dust Bandit put on one, each saved and loaded: held, locked, same level. Keys: `flags` 4, `is inside building` false, Y 0 with the ground's height as `world Y pos`.
  **Observed**, 1.0.65, Deadhive Overrun, a player's character on a pole of the town's own scatter and on one that a home's nest scattered onto the home: 3 loads
  each held, locked, same level; with the lock opened first, 3 loads held and open. A pole on the ground has the keys above and names the town by its `town` handle
  (type 13). One on a home is saved as a building inside it: `is inside building` true, `isInsideBuilding` the home, its real Y, `player furniture Y offset` the
  height above the home's `world Y pos`, `flags` 5, no `town`, and its handle is among the home's `internalbuildings-<k>`.
  Meitou writes the same entries for the cages of wild nests and towns (`InteriorSave.WriteCampCages`), also while they are out of the world, and the
  prisoner's `in what` names them. A town's come back at their saved height (`FixtureRegistry.AddSavedTownCages`), and go when the town is replaced.
  Meitou restores saved cages at terrain height when that nest loads at its saved centre, retaining their zone keys and lock states.
  Each takes the place of the closest generated cage of the same record (**engine choice**, `NestFurniture.RestoreCage`). If there
  are too few, the remaining saved cages still stand. An imported pole retained in a Meitou save after escape loads empty and unlocked.
  A cage that holds somebody, or that came from the save, keeps its lock as it was left when its nest leaves the world, on return and in a save made
  meanwhile (`FixtureRegistry.RestoreCage`).
  Another base-game save had no such handles in 133 files. Nest debris are `1-itemlist` ITEMs whose `persist` handle is the nest (222 in that save).
  Meitou regenerates the remaining nest buildings and debris meshes each load ([nest furniture](../game/factions-squads-towns.md)), writing neither; a nest's
  real items are loose items of the zone's list (`GroundItem.Camp`, kept past the dropped-item limit), written with the nest's `persist` handle (type 85; a
  `spawn in town centre` town's: its type-13 state `hand`, as the original copies the town's own handle onto debris and loot alike, `FUN_140937510`, `FUN_140938440`). The item's `persist` is
  its `hand` at +0x198: written as `persist` unless it is the item's own (`persistant` true) or null (`FUN_1407609e0`, read by `FUN_140761550`; **Verified** by code).
  **Observed** (headless, two Beak Thing nests loaded, 1074 drops past the limit, then a capture): their 22 eggs and loot kept, 12 and 10 with their own nest's state handle.
- Shop stock (**Observed**, one game): 9025 of its 9038 `backpack_content` INVENTORY_ITEM_STATEs are in zone files (the shop buildings' containers), 13 in platoon
  files; no trader character carries its stock. A shop's purse, fill count and restock time are on its PLATOON ([NPC platoons](#npc-platoons-meitou-mapping));
  its goods are its containers'.
- Furniture inventories: a generated piece of furniture with an inventory keeps its items in the INVENTORY_STATE its entry lists first, each
  INVENTORY_ITEM_STATE with `section` `backpack_content` (**Observed**, a save the original wrote: The Hub's Residential Small `24-Newwworld-INGAME`
  has its Secure Wooden Chest as entry `111301-zone20.32-INGAME`, states `[111303-zone20.32-INGAME, 111301-zone20.32-INGAME-S23]`, the
  inventory holding 10 stacks, the house's `internalbuildings` naming the entry's slot). Meitou (`Saving/FurnitureInventorySave`): a town
  container takes the items of the nearest entry of its record within 1 unit of it that no other object took (`Saving/SavedPieces`, as a layout
  object's machine) when its house state has `serialised interior` 1 and its zone does not load fresh, unless the house state holds Meitou's
  `meitou container <i>` key ([containers](../game/locks.md#containers-meitou)); not in a bought house, not for an object a town machine owns (a
  farm, a producer such as the Rain Collector, a battery bank: its machine reads that inventory), and not for a building the level editor places
  (one placed again would take the save's items twice). A save writes the container's items into that entry's inventory (a new
  `<n>-zone<X>.<Y>-INGAME` listed first when it had none, the record removed when it holds nothing) and drops the key, leaving an inventory whose
  items are as they were read as it is. A bought house's generated entries (`<n>-zone<X>.<Y>-INGAME`: its furniture's GAMESTATE_BUILDINGs and its loose-item groups' ITEM_PLACEMENT_GROUPs) go with their inventories and states, its own state gets an empty `interior layout name` and keeps only the `internalbuildings` handles of what still stands inside it, numbered again from 0,
  the player's own buildings and level buildings inside it staying, and so do its Meitou container and interior lock keys, and its layout objects'
  town machines go at the purchase: the original's purchase destroys the interior's furniture with its items
  ([selected building](../game/ui-screens.md#selected-building)), and its save of a house bought there holds none of the old interior's objects
  (**Observed**: Squin's Longhouse `21-rebirth-INGAME` holds 55 objects of its `Residential` layout in a new game of the same start, among them 2 Ceiling Lamps,
  3 Electrical Torch Posts, a Bread Oven and a Water Tank; in the same game once it is bought, it holds only the player's own Shop Counter, its
  `interior layout name` is empty, one `internalbuildings` handle is left, and the 20 loose-item groups inside it are gone); a stale entry or key would be read back at every load and dropped
  on the ground by the bought-house emptying. **Observed** (headless, the same save, plain game): the chest loads its 10 stacks (none before), a capture
  with nothing changed writes the entry's inventory with the same records, one Damaged Book taken writes that stack's record with quantity 1, and
  the reloaded save shows it.
- A bought house's own state: a save writes its `residents` link empty (C 0, TYPE 11) and keeps its `residents template` and `squad template`
  (**Observed**: in a new Rebirth game the Longhouse's link names its Shek squad, C 26 TYPE 34; once bought there, it is empty and the
  templates are unchanged; none of the 1104 player-owned building states of that game and two others has a
  link). Meitou never reads the link back (residents come from the platoons' `homebuilding`). Each door i's `owner faction ID<i>` is written as
  the house's owner, the player's faction (**Observed**: in those three and two more original saves, all 466 door owner keys equal their building's `owner faction ID`, the bought Longhouse's door the
  player's); Meitou reads only the building's own `owner faction ID`. That the old link or door owner made the original's guards shoo the player
  out of a house bought in MeitouClient (a game check of a save without these two writes) is an inference, not tested.
- `1-itemlist` (**Observed**, one game: 285 items in its zone files): INSTANCE_COLLECTION, name "0", flags 0; entries numbered "1", "2", ... with no states, the item's position and a
  full (physics-settled) quaternion, target an ITEM record (type 4, name "0", flags 0) of the same file, id `<n>-zone<X>.<Y>-INGAME` of the zone it was made in (an item
  moved to another zone keeps it). A container's ITEM has one instance ("1") naming an INVENTORY_STATE (type 41, name "0") whose instances name an INVENTORY_ITEM_STATE per item in it (`section` `backpack_content`, `in inventory` true), all with ids of the same form, as a carried container's contents (**Observed**: a Small Backpack holding two first aid kits that the original 1.0.68 saved on the ground). Its keys are INVENTORY_ITEM_STATE's with `in inventory` false and `section` "": `base data sid`, `material sid`, `company sid`,
  `color sid`, `item function`, `level`, `quantity`, `charges`, `quality`, `inventory x/y` 0, `death` ([death item](../game/animals.md#death-items)), null-able `ownedby` and `insideBuilding` handles (Meitou adds string `meitou mod tag` when a code mod put the shared mark on the item and one string `meitou mod tag <mod id>` per mod that put its own, [modding](../modding.md#registration-surface); bool `meitou rotated`, written only when true, on an INVENTORY_ITEM_STATE in a grid: the item lies turned a quarter,
  [Rotating an item](../game/ui-screens.md#6-inventory-trade-dialogue-build); the GetRotatedIdiot mod's bool `GETROTATEDIDIOT_ROTATED_V1` is read
  as it and not written back; and string `meitou stolen from` on any INVENTORY_ITEM_STATE: the FACTION id a stolen item was stolen from, also
  for marks naming no character; absent: not stolen; strings `meitou crafter clan` and `meitou crafter players`, written only when set, on gear a
  multiplayer game's smith crafted: the smith's clan and its players' names, comma-joined, at that time); `uniform` on 49, a
  `persist` handle (type 85, a town container) on 284 (the nest debris). The one severed limb (`limbs.mod`, `item function` 17) has no `persist` and adds `skin` and `blood`
  ints, a `scale` vector and a `timeout` float (131.7).

**Meitou** (`Saving/ZoneSave`, `Data/Save/SaveZoneBuilder`): every zone the population had active, and every zone of a town it made but another town's centre zone (engine choice:
a town is made and saved whole; three such zones, e.g. Black Desert City's buildings in Scraphouse's 34.28), is visited (`World.VisitedZones`, not hashed). A save keeps the loaded save's zone files (locks, doors and player buildings are written into them), adds to a visited zone's file the level buildings its building list
does not name that have a level state and stand inside no building (`SaveZoneBuilder.Complete`: each with its level state; an entry the list names, a removal too, stays as it is; a building
inside another is not added, since a save takes those out of a ruin, a bought house and a home furnished anew; a level state whose handle slot a state of the file holds is written without its
handle) and makes
the missing ones from the level data as above, with `town` set to the save's town state `hand` and a new save's town states taking their level `hand`; it writes no
`serialised interior` but on a ruin's state and on a house whose interior it writes whole ([above](#zone-files)), no other furniture and no inventories but its town machines' (Town machines, above) and the furniture inventories of a save's entries (above), so the original makes every other interior as for a fresh zone from its `interior layout name` (only the residents differ: the
saved platoons). A load lays each town building whose saved state names an interior layout out with the saved interior and exterior names (the original generated
the saved furniture from them; **Observed** headless, one game: 972 such buildings, 117 named otherwise than Meitou's housing, all laid out with the saved names), and a
save writes them back. A file that lacks level buildings comes from an import (it keeps the removals and the player's buildings only, [Importing a game](#importing-a-game-savemanagerimportgame-fun_140378a30)), from a save made
before a mod placed them, or from a zone first written for loose items or the player's buildings alone; the town writers (owner, ruin and rebuild state, locks, residents) write only into a state
the file holds. **Observed** (#1046, headless, a save after an import: Blister Hill's 23.22 and 24.22 held 15 building states each, 266 and 141 after): a ruined shack bought and rebuilt there
had no state, so its reload stood it as the town's ruin for sale again; with the entries added the reload has it standing, the player's and not for sale, and two more saves with no time passed
write the same zone files. **Observed** (headless new game, the player moved to Squin and Stack): 8 visited zones, 8 files, every handle in its slot list, 300 of 300 `town` handles
name a town state; key set = the real saves' minus the runtime-only keys (`serialised interior`, `internalbuildings`, farm, craft and lock keys of buildings that have none
here) plus `meitou lock <i>`; doors and an interior chest locked before the save are locked after reload, and a second save made with no time passed writes the same zone
files. Once time passes a live farm's `save time` is the clock then, as the original's farm save (`FUN_1400e3b80`) writes it (**Observed** headless, one game with
the player moved to zone 21.25: after 300 ticks all 13 `save time` values of 21.25 and 22.26 are 197.7247, the capture's clock; a reload saved with no tick keeps every
zone file byte for byte). Four base-game
saves (one moved to Admag) keep every zone file byte for byte except door keys added to buildings whose saved state has none (3 files in the one moved, 1 in another).
Items in the slots of houses (`Saving/PlacedItemSave`, `Saving/SavedPlaces`): a house whose slots are registered (its town was loaded) gets its interior written whole too
([above](#zone-files)), and in a house with a saved interior each slot's item, or its due hour (0 once past), is written into
its ITEM_PLACEMENT_GROUP as the original keeps it, one that is as it was read left alone, and not into `1-itemlist`; a load lays it in its slot with its saved pose. The original
loads them once each, a taken one missing and a dropped one lying (**Observed**, 1.0.65 live: a shop of 24 groups, two rounds through both games). A slot without such a group (a house
furnished anew by an override, no saved interior) keeps its item in `1-itemlist`.
Loose items (`Saving/GroundItemSave`, `Data/Save/SaveGroundItems`): a load puts every `1-itemlist` item the data can make on the ground at its saved position and rotation
(a WEAPON, ARMOUR or CONTAINER turned about Y only is laid as a drop: [placement](../game/carry-loot.md#dropped-item-placement));
an item dropped in play is written where the host draws it (`SaveCaptureOptions.GroundPoses`), as the original saves the placed pose; a container's contents load into its bag; a save writes each zone's list from the items lying in it, a read item with its own record (unmodelled keys kept), a new one with the key set above minus `uniform`
and the limb keys (`persist` only on a camp's, above), id `<n>-zone<X>.<Y>-INGAME` above every such number of the file and of the read items written back (a reused id loads as the other item); entries whose item the data lacks are written back as read; a zone whose
list is unchanged (same records, each lying where its entry puts it, none retagged by a code mod, no container holding or read holding items) is left as it is, an empty list is not written, a file left empty goes. **Observed** (headless, that game with the install's load order): 285 of 285 items
loaded; a capture with nothing changed keeps all 142 zone files byte for byte; an item dropped, saved and reloaded lies where it was, and a second save writes the
same files.

### Locks, cages and sentences

Key types **Verified** by a census of the owner's five saves (every platoon and zone file): building `lock lvl` int, `locked` / `broken` bool, `hardness`
float; door i `state<i>` int (0/1), `doa<i>` float, `broken<i>` / `locked<i>` / `wants lock<i>` bool, `gatecode<i>` int (-1..6), `lock lvl<i>` int,
`hardness<i>` float; Meitou-only `meitou shut behind<i>` int, written only while a door still has to shut (1) or shut and lock (2) behind somebody
it was [opened for](../replication.md#server-rules); character `in something` int (0 8135, 1 1159, 2 218), `in what` handle (type 0 BUILDING when set, else 11; prisoners' point at
generated interior buildings, e.g. `19765-zone39.16-INGAME-S23`), `sentence` int and `psts` float (0 in every sample); platoon `imprisoned` bool (+0x1f1: whether a member was caged when the platoon last unloaded, read
back at load; **Verified**, `FUN_1407ef4b0`, `FUN_140372ef0`, `FUN_1407ed0f0`; so a platoon loaded when the game saved keeps it clear with its member caged, `in something` 2: **Observed**, the #1271 save's `Slave Traders_256` and `Southern Hive_458`; Meitou's loader keeps the flag as read and marks such a platoon captive, `Platoon.CagedAtLoad`, not saved, when every saved member's held state is a cage); platoon `dead` bool (+0x1f0, declared dead: all members dead, `FUN_140797090`) and `intact` bool (+0x100, the
squad-intact flag) are written by `FUN_140372ef0` and read by `FUN_1407ed0f0` (**Verified**). Meitou reads and writes both (`Platoon.Dead`, `Platoon.IntactFlag`).
Meanings: [locks](../game/locks.md#save-keys), [economy 11.5](../game/economy.md#115-bail-and-sentence) (`sentence` = start in game hours, `psts` = length).
Dialogue locks (**Observed**, `Character::serialise` writer `FUN_140679900`, reader `FUN_14067f780`): character pairs `lok0`, `lok1`, ..., string = DIALOGUE
string id, bool of the same key = locked ([dialogue](../game/dialogue.md#memory-and-saves)); Meitou reads and writes them (`Saving/DialogueSave`).
Personality (**Verified**, decompile: `StateBroadcastData::save` `FUN_140626580` writes the status int `+0xd8` that DC_PERSONALITY_TAG tests, always; its load `FUN_140626830`
copies it back raw when the key exists, no range check, and nothing on the load path rolls again, so a saved 0 stays PT_NONE): `personality` int. Meitou reads it when above 0
(0 rolls on first use, `Dialogue.Personality`) and writes it once known, rolling it at the save for a character in the world.
Corpse clock: `decay` float, the game hour of the death, 0 for the living and a corpse not yet updated
([corpses in saves](../game/character-stats.md)); Meitou `Saving/CorpseSave`.
Slave state (**Observed**, `FUN_140626580` writes, `FUN_140626830` reads, in the character's state record with `personality`): `slavestate` int (status `+0`: 0 free, 1 slave, 2 escaped, 3 ex-slave; the reader stores any int unchecked, **Verified** `FUN_140626830`; Meitou keeps 0 to 3; each rule tests the state as the original's function does (`== 0`, `!= 0`, `== 1`, `== 2`, `< 1`: the ex-slave 3 counts as a slave where the original tests non-zero, e.g. `FUN_1405a0f10`, `FUN_140852350`, `FUN_140680560`'s "Free!") and loads anything else as free), `ssct` float (`+0x8`, the game hours of the last change to state 2 or 3, [lie low](../game/carry-loot.md#escaped-slaves-lie-low)),
`escap` bool (`+0xe8`, the escaped-prisoner flag), `disguiseblown` float (`+0x110`, the [disguise](../game/perception.md#disguise) cooldown and recently-wanted marker; Meitou `CrimeSave`) and two short-keyed bools (`kidn` `+0xe9`; `tn` `+0xea`, the freed flag, names from `DAT_1416fa808` / `DAT_1416fa804`, **Verified**); the owner is the `slaver` handle, on an NPC slave a CHARACTER handle naming its owner (**Observed** on one
save of the Rebirth start, read with a scratch FCS reader: all 32 state-1 slaves name a saved Holy Sentinel of the owner faction; the two escaped player characters hold the null handle).
Meitou (`Saving/SlaveSave`) reads and writes `slavestate`, `ssct` and the `shaved` bool (`CharacterCold.Shaved`, the shaven head of
[processing](../game/ai-tasks.md#slave-work-shout-and-capture); all 32 NPC slaves of that save have it set), and the owner as `meitou slave owner` (FACTION string id). It reads a CHARACTER `slaver` handle: once that character is
in the world, its faction is the owner when the save has no owner key, its squad is the master (`CharacterCold.SlaveMaster`, `CaptiveSystem.RestoreSlavers`, every 20 ticks),
and it is the owner character (`CharacterCold.SlaveOwnerCharacter`) when it is a member of the master squad, a listed one included;
a squad handle is not mapped. The original writes the owner handle (character `+0x328`) under `slaver` for every character (**Verified**, `FUN_1406280a0`). Meitou writes the
owner character there, else the leader of the squad the slave obeys (`ObedientSlave.OwnerOf`, `SaveCapture`); a slave with no known master keeps the read keys until it is freed or handed to another master, then the null handle.
A state-1 NPC slave a DA 28 split took job 187 from (`CharacterCold.ObedienceLost`, [Obedient Slave](../game/ai-tasks.md#slave-work-shout-and-capture)) is saved with Meitou's `meitou slave disobeys` bool, written only while set.
A slave, escaped slave or ex-slave the player let out with the freed slaves fix on (`CharacterCold.SlaveLetOut`) is saved with `meitou slave let out`, written only while set.
A state-1 slave with Meitou's owner key and a null `slaver` (a Meitou save that wrote no owner) takes as its master the nearest squad of its owner faction whose
template lists the slave's squad template under `slaves` (engine choice, `CaptiveSystem.RestoreLostSlaver`), and is not made escaped for want of an owner meanwhile; one whose squad template no template lists under `slaves`
(a captured player character) has no such squad to wait for and escapes. `CrimeSave` reads and writes `tn` (`CharacterCold.Freed`, written always).

Carry links (**Observed**, decompile: `FUN_1406280a0` writes, `FUN_140627b30` reads): the character state record has a bool `carrying` (true on the carrier) and a handle `carrying`
(the partner, null when none), both always written. The reader links them when the partner resolves, else keeps the handle and links it later from the per-frame `FUN_140797ec0`
(deferred until the partner is loaded, with no give-up). The reader links from either side, the roles by the side's bool (**Verified** `FUN_140627b30`). An unloading
platoon's record is written before its members are destroyed (`FUN_1407ef4b0`: `FUN_1404ff410`, then `FUN_1404feed0`), and each destroy (`FUN_140799af0`) runs the
put-down unlink `FUN_1405ce1e0`, so the partner is let go where it is while the record keeps the link; when the platoon loads again the carry is made again if the
partner is free (**Verified**). Meitou (`SaveCapture`, `CarrySystem.RestoreLinks`): the same keys (writing `carrying` false when the partner is not in the save);
the link is matched on the full handle (`C`, `CS`, `I`, `S`) and made without a lift, from either side, checked every 20 ticks; it skips a carrier that is carried
or carries and a carried body, tests no incapacitation (the carry step drops an incapacitated carrier's body afterwards, **Verified** `FUN_1405cff90`), and lets
the body go from a bed or cage. A body that is awake leaves its fight and task first, as at a lift: the body's side of the link (`FUN_1405ced90`, `FUN_1405ce9c0`, `FUN_1405074a0`,
**Observed**) clears its orders and plan with no test of consciousness. Without it an enemy linked again in the middle of a fight went on hitting its carrier (#3588). Because neither a player squad nor a squad carrying a player character unloads (`FUN_1404febd0`, **Verified**), a link involving
a player-faction character must be mutual; a one-sided one is dropped (#1300). Both stored squads and unloaded saved platoons let their carries go on unload and
keep their detached cold state and unload links (`CarrySystem.DropForUnload`, `CharacterCold.CarryRelink`, `SavedMember.Cold`), written as these keys instead of
the loaded save's stale records and made again once both are in the world.

Meitou (`Saving/HeldSave`): reads building keys from the zones' GAMESTATE_BUILDING records when the town registers and writes them back into
them (the visited zones' files, [Zone files](#zone-files)); the save ids of generated interiors are not mapped, so interior cages and
beds keep rolled state. `in what` resolves to a placed building, or, for a prisoner, to a generated interior building: the zone building-list entry it names
(record, position) is matched to Meitou's interior cage fixture of the same record within 1 unit (`FixtureRegistry.SavedSpots`). **Observed**: a Rebirth Slave
Shop prisoner's cage (`1783-gamedata.base`, an `<n>-zoneX.Y-INGAME` entry of the shop's serialised interior) stands at distance 0 from Meitou's fixture made from
the shop's `interior layout name`, the next cage 27.8 away. A sleeper's generated interior bed is matched the same way
(**Observed**: the 24 saved sleepers of the Rebirth garrison, record `3460-otto.mod`, at distance 0 from Meitou's beds, the next bed
of the record 33 away). A building of the player's is known by its zone and instance in the zones' states but by its instance alone in Meitou, so an
`in what` naming one resolves to the cage or bed of that instance (`FixtureRegistry.PlayerBuildingFixture`, #1271). Two prisoners naming one cage
(only a Meitou save whose load left the original's prisoner out, its keys kept as read, while Meitou caged another there): the one held by Meitou's keys
takes it and the other is let go where it stands (**engine choice**, `FixtureRegistry.Claims`). A nest's generated buildings are numbered in the order
they were kept when it was laid, so after another load or visit a number can name another piece: the prisoners of a nest take the cages they stand at, then the others the one their
number names, where they are put; one for whom the standing nest has neither free goes free (**engine choice**, `FixtureRegistry.BindByPlace`, #3970), and so does one whose nest a server moved to another place meanwhile (`--relocate-nests`, `PopulationSystem.CampGone`, #4554). Meitou-only keys `meitou in something` (int) /
`meitou in what` (fixture id) carry the rest and win on load. A prisoner in a layout cage is written with `in what` naming the cage's
entry when the save holds it (the house's saved interior, else the one `InteriorSave` writes, [Zone files](#zone-files)), the entry's
`locked` and `lock lvl` as the cage's lock is now; a prisoner of a platoon the save leaves as read gets it too. The held characters are bound (`FixtureRegistry.Bind`) when a town registers
and again when a saved or stored platoon comes in, since a town's saved platoons are made after it registers. Unchanged held state keeps
the original keys as read while they name its building's handle; a changed one without a building handle writes `in something` 0 and the null handle.
Somebody in a bed, cage or pole the player built (people and animals, the player's own too) has `in something` 1 or 2 and that building's own handle, the
piece's and not the house's for one in a house, with the container of the zone that lists it ([Zone files](#zone-files)) (**Observed**, files 1.0.65 wrote: Camp Beds and a
Prisoner Cage outdoors, a Bed in a house). With `in something` 0 the original drops them to the ground beside it at the load (**Observed**, 1.0.65, loaded twice).
Meitou writes the same (`HeldSave.HandOf`; `OrderSave` for an order on such a building, `tjobT<i>`), and into a platoon the save leaves as read
when only Meitou's keys hold its member (`InteriorSave.NameHeld`). `sentence`/`psts` are written while a sentence is set or the save had them; Meitou's start equals `World.GameHours` (day x 24 + hour).

Job lists (`Saving/PermaJobSave`): the original's GAMESTATE_AI (`ai`) keys `jobs`, `pjob<i>`, `pjobT<i>`
([perma-jobs](../game/ai-tasks.md#perma-jobs)), plus Meitou's string `meitou pjob<i>` (the job's building id, which wins on load over the handle) and
int `meitou pjobReach<i>` (per-job `HaulReach` override on production/hauling jobs, written only when set), and bool `meitou jobs all off` (every job off,
the JOBS toggle's right click, which the original's save has no place for: written only while on, with `jobs` false).
A mod's own job type ([mod jobs](../modding.md#registration-surface)) is not in that list: int `meitou mjob<k>` (task type), int `meitou mjobAt<k>`
(its place: how many game jobs come before it) and string `meitou mjob<k>` (its building id) keep it, and the `pjob` numbers skip it. A job on a
character writes that character's handle once every character has one, as `pjobT<i>`, so one new to the save is named too. Every character's list
is read, an NPC's too (the original's records hold NPCs' 57 and 187), in its saved order (no companion is added on load, unlike the
original: [save](../game/ai-tasks.md#perma-jobs)); an NPC's is written while it has one. A rewrite clears only the list's
numbered keys (`pjob<i>`, the `pjobT<i>` handle parts), so other `ai` keys, an original plugin's among them (JobTabs' `jt_active` and
per-tab job keys, layout **Unknown**), stay as read; code mods' [character save fields](../modding.md#registration-surface) are written over them
last. The squad AI
options are CAMERA bools (**Verified**, writer `FUN_1403eb710`; the key of each option and new-game values in
[squad AI options](../game/ai-tasks.md#squad-ai-options)); Meitou reads and writes nine (not `stay`, `eject`), an absent one keeps its default.

### Order queue

A player character's order queue (the deque at `AITaskSytem` +0x40, [order queue](../simulation.md#order-queue)) is in its GAMESTATE_AI record `ai`, after the job list. Meitou: `Saving/OrderSave`.
- **Keys** (**Verified**, `AITaskSytem` vfuncs 1 / 2: writer `FUN_1405090b0`, loader `FUN_1405092d0`): per order i from 0, front first, int `tjob<i>` (the entry's TaskData task type), vec3 `tjobP<i>`
  (the entry's point) and the handle `tjobT<i>` (five ints `TYPE`, `C`, `CS`, `I`, `S`, the entry's target, as `pjobT<i>`; the null handle, `TYPE` 11, when it has none). Nothing else of an
  entry is saved: not whether it started, not its failure text. The writer and the loader act only for a character whose faction has the player-faction field (+0x250) set.
- **Observed** (60 of the owner's 511 saves, 191 characters, all original writes): queues of 1 order (186) or 2 (5), so the running front is saved; rows 29 move (163; null handle, point set),
  258 `USE_BED_ORDER` (11; a BUILDING handle, point set), 16 `ATTACK_ENEMIES` (11) and 5 (5) with a CHARACTER handle and a zero point (a queue of two is 5 then 16 on one target), 60 / 201 / 26 / 65 / 87
  once each. The rest order is 258 (a bed's default order, **Verified**, `FUN_140299230`); Meitou's Sleep order is the row 98 it starts, so it is written and read as 258.
- **Load** (**Verified**): the loader reads `tjob<i>` until one is missing and adds each through the add function `FUN_1405086d0` without the permanent flag (it lands in the second list +0x70,
  [precedence](../game/ai-tasks.md#precedence), not in the deque; a row with a job form is replaced by it; priority 3, weight 1.0; one the repertoire lacks is not made), then a replan
  is asked. The writer saves the deque alone, so orders loaded into the second list are not written by a later save. Meitou: a load reads the orders into `CharacterCold.SavedOrders`;
  the look puts them in the second list once every character and building exists (the job-form remap: 2 and 95 as 125, 4, 5 and 61 as 16, 25 as 58, 60 as 57, 249 as
  250, 26 as 238, 136 as 137 (no loaded 137 entry in Meitou yet: dropped); 146 is not remapped; 258 has none and stays a rest order on its bed, [second list](../game/ai-tasks.md#precedence)); a save writes the queue alone.
  The add makes the entry whatever its hand names (**Verified**: the maker `FUN_14032ebd0` copies the hand into the entry and tests only its type, after the repertoire
  test). The entry is never dropped for its hand: the second list loses entries only to the clears (`FUN_1405074a0`, `FUN_140507530`) and the remove-by-type `FUN_140507090`
  (**Verified**, every write of its count `+0x78` in `re/field_writes.txt` and the decrement in `FUN_140507090`), and its scorer weighs each entry alone ([second list](../game/ai-tasks.md#precedence)), so the entries
  around one whose hand names nothing are scored as usual; the hand is looked up in the handle registry each time it is read (`FUN_140284510`), so it names the character
  once that is made (**Observed**), a dead one too (**Verified**: a character hand is looked up in its platoon's list, then in the dead characters' map at `DAT_142134110`
  `+0x708`, which `FUN_140623920` fills for a character with the dead byte `+0x5bc`). Meitou: an order on a character of one of the save's NPC platoons not made yet (a
  dead member too, whose body comes back with its platoon), or on a fixture of a town whose fixtures are not registered
  yet (both come in on later ticks), waits in its place in the second list as no candidate (`OrderEntry.Awaits`) and is made on the first look that finds its target; one whose
  target will come no more stays there spent (`OrderEntry.Spent`: no candidate until the list is cleared). An order is dropped when no system owns its row, its target
  character or site is neither in the world nor still to come, or its handle names nothing the save holds; an entry of a finder row
  (125, 16, 58, 57, 250, 238) is kept whatever its hand names, as its finder picks the target. A building handle is the building's instance (a build site, or a fixture whose id is the building's own, a bed too); a CHARACTER handle finds the character by its saved handle.
- **Meitou keys**: string `meitou tjob<i>` (the order's site id: a build site, fixture or rock, which wins on load over a building handle, as `meitou pjob<i>`), int `meitou tjobK<i>` (the owner's
  detail code, `IOrderOwner.SaveKind`: a loot that opens the window, a bed named by a put-in order, a lock order done in place), float `meitou tjobR<i>` (the order's own
  reach, `OrderEntry.Reach`; a value not finite or below 0 reads as none), each written only when set. Ground-item
  pick-ups (a runtime item id) and the Medic / Rescue buttons' looks are not saved. A container order is 26 on its site and a walk only to it a 29; a row 3 on a
  site, as an older Meitou wrote them, loads as 26 (kind 0) or is dropped (a walk only).

Meitou-only crime keys (`Saving/CrimeSave`, `LockSystem`, `FixtureRegistry`), each written only while set and removed otherwise:
- GAMESTATE_CHARACTER int `floor`: the character's `getFloor` (0 to 3), read back on load (`FUN_140626f50`) and set again by its next movement
  step; **Verified** in vanilla saves (every character has it). Meitou writes `SightMap.FloorOf`, on top of a building too.
- GAMESTATE_CHARACTER handle `isindoors`: the building the character is in, on top of it too (`isIndoors`), null outdoors; read back with
  `floor` (`FUN_140626f50`). Meitou writes the building's save handle for `SightMap.LocationOf`, null when the save holds none.
- GAMESTATE_CHARACTER float `age`: the character's age (1 for people, an animal's growth, [animals](../game/animals.md#ageing)); **Verified** in vanilla saves.
- **Engine** (`BountySave`). GAMESTATE_CHARACTER string `meitou bounty paid to<k>` stores the multiplayer recipient's faction ID alongside `claim<k>`.
  An absent or unknown ID leaves the claim in force with an unknown recipient.
- GAMESTATE_CHARACTER `meitou kidnapped` (bool, held by a kidnapper: no sentence, no bail; not the original's `kidn`), `meitou recognition` (float 0..1, bounty recognition meter), `meitou access pass` (float, the game hour a released prisoner's [access pass](../game/economy.md#112-how-a-bounty-is-gained) runs out). The escaped and [kidnap victim](../game/carry-loot.md#the-kidnap-victim-flag) flags are the original's `escap` and `kidn` (above; `CrimeSave` writes them always). Older Meitou saves wrote `meitou escaped` and the recently-wanted seconds as `meitou recently wanted`; each is read when the original's key (`escap`, `disguiseblown`) is missing and dropped on save.
- GAMESTATE_CHARACTER `meitou former vendor` (bool, a vendor the server's [vendor respawn](../simulation.md#vendor-respawn-meitou-only) replaced: it trades
  no more), written only while set.
- GAMESTATE_CHARACTER `meitou former unique` (bool, a unique's old body after the server's [boss respawn](../simulation.md#boss-respawn-meitou-only)
  made the unique again: the unique table no longer follows it), written only while set.
- GAMESTATE_CHARACTER `meitou back load` (string, the weapon on the character's back that it carries to a storage: the row of the back it lies in,
  a space, its record id; [hauling](../game/buildings-production.md#hauling)), written only while there is one.
- GAMESTATE_CHARACTER `meitou stripped` (string, the worn sections players emptied, comma-separated) and `meitou stripped since` (float, absolute game
  hours), written only while the server's [NPC redress](../simulation.md#npc-redress-meitou-only) waits.
- [Town recovery](../simulation.md#town-recovery) saves active clocks as absolute game hours (float). GAMESTATE_CHARACTER uses
  `meitou missing la`, `meitou missing ra`, `meitou missing ll`, `meitou missing rl` and `meitou stranded` with anchor floats
  `meitou stranded x` and `meitou stranded z`. Town states use `meitou guard shortage`, `meitou police shortage`, `meitou civilian shortage` and
  `meitou shop shortage`.
- GAMESTATE_BUILDING `meitou house locked` (bool, a lock-up round locked this home and nothing unlocked it since; the residents' platoons also carry it
  as the original's `homelok`, [platoon blackboard](#platoon-blackboard)).
- GAMESTATE_BUILDING `meitou lock <layout index>` (int level x 4 + broken x 2 + locked) for each interior cage or container whose lock is locked or broken (their ids are not mapped, see above).

Meitou-only loose-item key (`Items/ItemSlots.WriteDue`, [ground items](../simulation.md#items-and-eating); the original keeps the same fact as each placement group's own `respawn time`, [loose items](../game/factions-squads-towns.md#loose-items-in-buildings), which Meitou writes too, and drops this key when it saves, **Observed**): GAMESTATE_BUILDING `meitou slot due item<n>` (float, the absolute game hour the empty slot n of the building's interior is next due), written for each empty slot of a building whose slots are registered and that has a state record in the save, removed when the slot holds an item again; a building whose slots were not registered keeps the loaded save's keys. A loaded hour is capped at now plus the group's longest respawn time.

Meitou-only refill key (`Trading/HomeRefill.Write`): GAMESTATE_BUILDING `meitou loot opened` (float, the game hour a player first opened one of
the building's containers since its last fill), written while the server's [loot respawn](../simulation.md#loot-respawn-meitou-only) times the
building (a state is made for a level building that has none yet) and removed otherwise.

### NPC goals across a load

**Verified** by decompile (the writers and readers named). What of a character's goal choice a save keeps:
- **AI object**: the character save writes of its AI only the `+0x2b0` object's `TI town` / `TI day` / `TI dat` entries (`FUN_1409a1280`, read back by
  `FUN_1409a1080`) and `squad mem type`; the order queue (`AITaskSytem`, [order queue](#order-queue)) only for a player-faction character. Not saved: the
  current goal and its plan (the task queue), the commitment, the chooser's path-failure map (`+0x218`, 20 s entries, `FUN_140796ed0`) and every task
  object, with a travel task's detour (`Task_TravelToTargetTown` `+0x90`) and a goal's act-out progress. A loaded NPC chooses with no current goal.
- **Platoon blackboard**: its keys are in [platoon blackboard](#platoon-blackboard). The running package's own keys (vfunc `+0x20`) are the base class's
  `mission target` / `mission town` / `mission employer` (`FUN_140269640`), plus `persist` for OccupyTown and `done`, `started`, `enemy` for
  PassingByTownAssault; the war classes add none. `persist` (bool, `FUN_140295f90` / `FUN_140296070`): the occupation's start (`FUN_140288fe0`) found
  the platoon not persistent and made it so, and its end (`FUN_140296150`) makes it not persistent again. `done` (bool): the assault is spent (its
  finished test `FUN_14028eca0` sets it while it is the current package; its start test `FUN_140290450` then refuses it); `started` (float, the game
  hour its start `FUN_1402900c0` stamped); `enemy` (string, the id of the town owner's faction it attacks, `FUN_1402963a0` / `FUN_1402965a0`, written
  only with one). Meitou (`Saving/PackageSave`) writes them for a squad in the world; the keys read wait on the squad (`Squad.SavedPackage`, hashed) until the AI applies them; a load resumes a saved running passing-by assault in the player
  town the squad stands in and puts the three over its start, else keeps only `done`. It writes `persist` true for a roaming platoon not persistent on its
  own, and a saved `persistent` beside a true `persist` is the occupation's, so it does not keep the platoon once the occupation ends; Meitou keeps
  an occupier while it occupies. The load activates the package (`FUN_1402721a0`, which calls its start, vfunc `+0x30`, at once) and then
  its load (vfunc `+0x28`) puts the saved hands over the start's. So the war start (`FUN_14028fc80`, [ai](../game/ai.md#package-classes)) runs again and
  its copies of the lead platoon, pace and point are made from the loaded state.
- **Announcement**: state 76 `isMessageDelivered` (`FUN_140792190`) reads the speaker's Dialogue per-event map (`+0xf8`, `FUN_140673830`); the character's
  dialogue save (`FUN_140679900`) writes only its `lok<i>` list, so after a load the announcement counts as not delivered until it is said again.
- Meitou saves no goal, plan, commitment, path failure, task, act-out, war-start copy or delivered announcement either: a load builds new minds and
  blackboards, starts each running package (`Blackboard.Start`) and puts the saved hands back (`AiSave`); a campaign platoon linked once the war states
  load (`PopulationSystem.EnsureWars`, after the squad's start) takes the war start's copies then (`AiSystem.WarLinked`).

### Platoon blackboard

The squad AI's Blackboard (constructor `FUN_14026bcf0`) is written on its PLATOON record by `FUN_14026c2d0` and read by `FUN_140272c20` (**Verified**,
decompile). Writer order: `runningAwayMode`, `currentPackage`, `target town`, `towntime`, the package's own keys (the contract's while one runs, else
the current package's; [NPC goals across a load](#npc-goals-across-a-load)), `mission data`, `currenttown`, `jobhr`, `contractjob`, `replacementAI`,
`homelok`, then `target <i>` / `target key <i>`. Reader order: `runningAwayMode`, `currentPackage`, `homelok`, `contractjob` (a contract found starts
at once, `FUN_140272240`), `jobhr`, `towntime`, `currenttown`, `target town` (only a non-null one), `mission data`, the targets, `replacementAI`;
then the current package is activated and started (`FUN_1402721a0`; with a `replacementAI`, `FUN_140272430`) and the package's load (vfunc `+0x28`)
reads its own keys. Keys are looked up by name: **Observed**, two saves hold each type's keys in the reverse of two others' order.

| Key | Type | Blackboard | Meaning | Meitou |
|---|---|---|---|---|
| `runningAwayMode` | bool | `+0x14c` | set by `FUN_140269320`; while set the update `FUN_1402732b0` makes no package choice or package update; the constructor clears it | not modelled; kept as read |
| `currentPackage` | string | `+0x48` | the running package's AI_PACKAGE id, "" none | written ([NPC platoons](#npc-platoons-meitou-mapping)) |
| `target town` | handle | `+0xf0` | the null handle for none | `AiSave`, with a contract; a clan's outpost: [clans](#clans) |
| `towntime` | float | `+0x140` | the game hour (day x 24 + hour) the squad came into `currenttown` (`FUN_1402688d0`) | `CurrentTownSave`, below |
| `mission town` | handle | the package's `+0x8` | the running package's mission town (`FUN_140269640`), the null handle for none; read over what the package's start chose (`FUN_140269790`) | `AiSave` with a contract; `CurrentTownSave` for a homeless squad's bar package, below |
| `mission data` | string | `+0x100` | a record id (looked up as type 71), "" none | kept as read |
| `currenttown` | handle | `+0x138` | the town the squad is in (`FUN_1402688d0`, [ai](../game/ai.md#package-classes)), the null handle for none | `CurrentTownSave`, below; a clan's outpost: [clans](#clans) |
| `jobhr` | float | `+0x218` | the contract's end hour | `AiSave` |
| `contractjob` | string | `+0x210` | the contract's AI_PACKAGE id, "" none | `AiSave` |
| `replacementAI` | string | `+0x58` | the `change AI` package id, "" none | `AiSave` |
| `homelok` | bool | `+0xe8` | the squad's "house locked" flag ([locks](../game/locks.md#doors)) | `HomeLockSave`, below |
| `target <i>`, `target key <i>` | handle, int | `+0xa8` | one pair per entry of a TaskType-to-handle map, i from 0 in the map's order | not modelled; kept as read |

- **Targets** (**Verified**): the map at `+0xa8` is a `boost::unordered_map<TaskType, hand>` (its allocator's type in `FUN_14026bcf0`). Its only insert,
  `FUN_140282240`, is called by the load alone; besides the writer only the debug panel `FUN_14026a520` reads it (its "TARGETS" list names each key by
  the task table `DAT_141ce90f0`). So nothing at run time fills or uses it, and a save holds the keys only when the save it was loaded from did. The
  load reads pairs until a `target <i>` is missing; the writer numbers them from 0 again. **Observed**: none in the 1933 platoons of seven original saves.
  Meitou writes the loaded record back, so the keys keep their values (**Observed**:
  one of them given a pair or two on each of its 538 platoons, loaded headless and saved: every platoon written back keeps them).
- **Mission town of a bar package**: a homeless caravan on its way to a town keeps it across a save (`Blackboard.BarMission`, `HeldMission`) and
  while its squad is out of the world (`TownStay.Mission`), so one saved in a nest on its way goes on to its town (#3673). A record with the null handle
  (Meitou's before it wrote the key) names none: a homeless squad in a nest then takes the nearest town of a faction not hostile to it
  (engine choice), elsewhere what its start finds. A platoon first read from an original save keeps the town the original wrote until Meitou
  writes the key, so its squad may set off once for a town it had already been to.
- **Current town**: the update `FUN_1402688d0` stamps `towntime` and says ENTER_TOWN only when `currenttown` was none, so a loaded squad still in its
  saved town keeps its saved hour. Meitou (`Saving/CurrentTownSave`, `Blackboard.InTown` / `InTownSince`) writes both for a squad in the world,
  the wild squads the population made too, and for a wild or travelling squad kept out of the world (`TownStay`).
  The faction's platoon load (`FUN_1407f88c0`) passes every saved PLATOON record,
  never activated or not, through `FUN_1407f85f0` and `FUN_14057c6f0` to the platoon constructor `FUN_1407ee2d0`, which reads the blackboard from
  it (`FUN_140272c20`; **Verified**, decompile), so a squad built from its template into the platoon (`FUN_1404ffad0`) has the saved town too. Meitou: every loaded platoon holds them (`Platoon.SavedTown`, hashed) until the first squad in it since the load gets its
  blackboard, made from the save's characters or from its template (never made, regenerated, a characterless stand-in): the null handle as no town,
  so its next in-town step stamps the hour and says ENTER_TOWN as the original's does; a handle naming no town or nest of the world leaves the town
  it starts in. Other squads start in the town they stand in at the current hour (engine choice). **Observed** (a game loaded headless, 300 ticks,
  saved, `QuickSaveTests`): every platoon written back has the `currenttown`, `towntime` and `mission target` it was read with. **Observed**
  (that game loaded headless, 1500 ticks, saved): with every `currenttown` made null first, the 38 loaded squads in a town are written with that town
  and the hour of the load.
- **Nest as current town** (**Verified**, decompile): `FUN_1402688d0` takes the nearest town of the town manager's list of any type but 8 (nest
  marker, `FUN_140927f10`) whose radius holds the squad, so a squad in a nest has the nest as `currenttown`; the load resolves a type-13 or type-85
  handle through the handle table (`FUN_1409f9100`), and `loadGame` (`FUN_140373f00`) loads the town list (`FUN_1403728c0`) before the platoons
  (`FUN_1409eee70`), so a saved nest handle names its nest. **Observed** (two saves): nest squads hold the nest state's type-85 `hand`
  and their arrival hour. Meitou writes the handle the nest is saved with (`PopulationSystem.NestSaveId`, after the nests are written; the
  null handle for a nest the save does not hold) and loads it as that nest (`CurrentTownSave.TownOf`). **Observed** (one of them loaded headless,
  300 ticks, saved): its four Wolves platoons are written back with the `currenttown` and `towntime` they were read with.
- **Player platoons**: the blackboard update `FUN_1402732b0` (town step `FUN_1402688d0` first) is slot 27 of `Platoon`'s vtable (`FUN_1407ebcc0`,
  on the platoon's `+0xf8` blackboard), the one class holding it (**Verified**, decompile and vtable list). The player's platoons run it too
  (**Observed**): one game's player platoon holds a town and 196.69; the same game saved 3 hours on and out of town, the null handle and 196.69
  kept; two other saves a town and 34.0; a platoon made since (the later save's second) the null handle and 0. Meitou: a squad the AI does not run
  holds the pair itself (`Squad.StayTown` / `StaySince`, hashed) and takes the same step on the package cadence, ENTER_TOWN included; it hands it
  to the board the AI attaches to an autonomous squad and takes it back when the board is dropped. A loaded player platoon's pair waits on its
  squad (`Squad.SavedTown`, hashed) until the AI first looks at it; until then the record keeps what it read.
- **House locked**: Meitou keeps the flag on the squad's home (`LockSystem.IsHouseLocked`, the building's `meitou house locked`). `Saving/HomeLockSave`
  writes `homelok` as the flag of the home the platoon's `homebuilding` names (`Squad.HomeBuilding`; a save's platoon out of the world, from the same
  building), and a save's platoon made for the first time since the load with `homelok` set sets its home's flag; a platoon without a home keeps the
  record's. **Observed** (a game loaded headless, 1500 ticks from 5:38, saved): of 32 platoons with it set, 28 keep it and 4 are written false (their
  homes' flags cleared since); one more is written true.
- **Observed** (four saves): `runningAwayMode` and `mission data` are false and "" on every platoon; `towntime` is 0 or
  between 34 (day 1, 10:00) and the save's clock.

### Player outposts

Towns made in play are saved in `quick.save` only, as entries of its one GAMESTATE_TOWN_INSTANCE_LIST (type 38, name "0",
id `<n>-quick.save-INGAME`), written from the town manager's player-town list (+0x68) and nest list (+0x80)
(`FUN_14092a6c0`). The level data's towns are not in it. Full runtime GAMESTATE_TOWN states are written separately for live towns, including dynamic outposts
(`FUN_14036b710`). **Observed** in a modded game's `quick.save`: the list has 127 entries, including two
`player_town_template` outposts and 125 nests; the outpost states are unnamed (`0`) and omit `faction`.

**Meitou:** saving removes obsolete player-outpost instances and their linked town states, including when no live outposts remain (a placed town that is no longer the player's leaves the list and keeps its state, with its new `faction`, its TOWN's `public` and none of a player town's keys); foreign towns, nests and player-faction states that were never imported (unknown level site, empty instance) are preserved: only instances loaded as a player town and now gone are removed. This reconciles the held save with the live player-town list that the original writer enumerates (**Observed**, `FUN_14036b710`, `FUN_14092b3c0`: the original writes states from its live towns, so a state that never became a live town is not rewritten there; keeping it is a Meitou choice so a save loses no data). Outpost numbers and handle containers of removed towns are never reused: `BuildingRegistry` keeps a monotonic number counter, and the highest container given is saved as the Meitou-only int `meitou town container` on the town instance list.

An outpost's entry (**Verified** by code, `Town::vfunc_17` `14036eb20` with `FUN_140386d20`): id = the town's stored
instance id, or a new `<n>-quick.save-INGAME` (kept on the town, so later saves reuse it); target = the town's TOWN
record (`player_town_template`); position = the town's, absolute; quaternion (0, 0, 0, 0); state `<id>-S5e`. Its
full runtime GAMESTATE_TOWN (`Town::vfunc_85` `140376b80` and the TownBase writer) is labeled `Town state <name>` and stores the display name in string `name` (restored by `FUN_14036fc30`, **Observed**). It has the base
towns' keys: `instance` = the entry id, `is nest` false, `building material`, `public` (Town +0x380, the [town panel](../game/ui-screens.md#town-panel)'s Open to public, false when made; **Verified**, `param_1[0x70]`; Meitou round-trips it as `PlayerTown.Public`), `plevel` (Town +0x388, the [town level](../game/factions-squads-towns.md#campaigns); every town's state has it, a level town's included, and a load reads it when present),
`replacementTown` (the string id of the TOWN in the town's place, "" none: [town overrides](../game/factions-squads-towns.md#town-overrides); one the data has no TOWN for, as a removed mod's, is kept in the save only: Meitou stands the town as its own record, lets no override switch it and writes the id back, `TownSite.UnknownReplacement`, engine choice, as for a saved faction the data lacks), `trade goods`, optionally `faction` = the player faction, `factions here<i>`, `discovered` / `explored` /
`recently discovered`, `artifacts count`, the handle `hand*` (type 13 TOWN) and the population floats; Meitou adds each code mod's tag on the outpost (`PlayerTown.ModTags`) as
`meitou mod tag <mod id>` (string, `Saving/ModTagSave`), only while set; plus float
`override` (Town+0x51c, the player town's [reassessed radius](../game/buildings-production.md#placement); 0 when made), written only for a town
whose resolved faction has the player flag. **Verified** (native float-map access in `FUN_140376b80` / `FUN_1403715c0` and an independently decoded modded save): Drycoom stores 2652.530029296875 and Goonrock 2186.80908203125, with no integer `override`. Meitou reads/writes that float and removes an obsolete integer shadow field; an integer `override` from earlier Meitou builds is read only when no float exists, and a name falls back to the record label untrimmed (the original reads the string `name` as is, **Observed**, `FUN_14036fc30`, `FUN_1403715c0`).
Buildings name it by their `town` handle. **Verified** (`FUN_140555650`, the building-state load path; `FUN_1402a14b0` / `FUN_1402a1750`, building state hooks; `FUN_1406bd000`, the handle reader): the town reference is resolved through the saved handle and an unresolved reference becomes the canonical null handle, not a nearest-town lookup. **Verified** (`FUN_14092ae80`): removing an overlapping town does not rewrite those handles. A later town reassessment is not part of `loadGame` after this removal, so a building whose handle no longer resolves remains without a player-town assignment; Meitou maps that unresolved handle to town 0, as it does valid NPC-house furniture. A town-0 machine joins the power grid of the nearest town (**Observed**, [buildings-production](../game/buildings-production.md)); town 0 does not gate player-owned research. A player building whose handle a non-player building or town state of the save carries (a level town's, or NO_TOWN's: **Observed**, the original's Wind Generator II 1099 built outside every radius) resolves in the original and stays in that town: Meitou reads it as `BuildSite.ForeignTown` (town 0, never given the nearest outpost, written back as read; see [buildings-production](../game/buildings-production.md)). The obsolete Meitou-only unresolved bool is removed when writing.

**Verified** against the same independently decoded `quick.save` (2026-11-12): Drycoom and Goonrock each have a sparse linked state named `0` with instance/handle metadata and no faction, plus a separate full runtime state with the same dynamic instance id, player faction, string `name`, public=true and float radius. These are two state roles for the same outpost, not evidence of a separate level-town placement.

**Observed** (native 1.0.68, `FUN_14036fc30`, `FUN_1409287d0`, `FUN_1403722d0`): each state's faction string is resolved; a missing or invalid faction falls back to the TOWN template's faction reference, otherwise `nofac`. The literal `player_town_template` id supplies no ownership. Attached states are applied during instantiation; the later full-state traversal skips nests and skips an undiscovered state when the town is already player-owned. Accepted states apply in traversal order; there is no global foreign-owner veto. Meitou uses these rules for import and obsolete-outpost pruning.

**Verified** (native 1.0.68, `FUN_140376b80`, `FUN_1403715c0`): `public` is a town-state bool. `override` uses the float map and is written for the resolved player faction, not for an arbitrary nonnull faction.

**Verified** (native 1.0.68, `FUN_140373f00`, `FUN_1403728c0`, `FUN_1403722d0`, `FUN_14036b710`): the GAMESTATE_TOWN pass is independent of GAMESTATE_TOWN_INSTANCE_LIST. Without a town list, a state still loads when its `instance` resolves to a level/runtime town and it passes the nest and discovery checks.

**Observed** (`FUN_14036b710`, `FUN_14092a6c0`, `FUN_14036c9e0`, `FUN_14036eb20`): the writer saves a full runtime state for every live town, and the instance writer walks the whole player-town list (and the nest list) with no test for a level placement, writing one entry per town with the town's stored instance id, its own TOWN record as target and its position. A player-owned level town is therefore saved as its state and as a list entry. Meitou writes both for a level town too (target = the placement's TOWN, `PlayerTown.SaveTemplate`) and reads the pair back as one outpost: the entry's town is imported from the list and the level pass skips an instance the list already names.

**Verified** (native 1.0.68, `FUN_1403728c0`, `FUN_1403722d0`): the loader considers every matching GAMESTATE_TOWN record associated with an instance, not only the instance's first state id. The original sparse instance-linked state carries the instance, handle and zone metadata; a separate full runtime state carries name, ownership, public flag, radius and level (**Observed**, `FUN_140371370` / `FUN_140376b80`). Meitou retains its all-state synchronization policy to avoid stale secondary-state values in existing saves: it writes these live properties, including string `name`, to every matching state. This is an engine-specific representation, not exact original writer-role parity.

**Verified** (`FUN_140373f00`, `FUN_1403728c0`, `FUN_140935120`, `FUN_1403722d0`, `FUN_14092ae80`, `FUN_1400f40e0`, `FUN_140581770`, `FUN_1403715c0`): the original's town list order is the towns of the level data first, then the save's list entries in file order, and overlaps are normalised in that order (so of a level town and a dynamic outpost each inside the other's radius the level town, the earlier, goes). Meitou reads the level towns in `PopulationData.Sites` order first (a level town that has a list entry is read from the entry at that place), then the other entries; the town numbers follow. An instance keeps its attached states in a map by record type, so only the LAST listed GAMESTATE_TOWN applies in the attached pass (Meitou applies only that one; the type-39 STATE preference is not read). `public` is assigned by every application (a missing key is false) and for a non-player owner replaced by the template's `is public`; `override` is read only while the owner is the player and only when the key is present (Meitou tracks the owner per applied state).

**Verified** (native 1.0.68, `FUN_14092ae80`, `FUN_140373f00`): overlap normalisation uses squared XZ distance and a strict `<` comparison against the radius squared of the nearest other non-nest town that is owned by the player faction (a candidate with another owner is skipped, so an NPC town never removes a player town). It removes the current town (the one iterated, which is the earlier of two in list order) and leaves the other; this function does not rewrite building `town` handles. `loadGame` calls this normalisation after the town-state passes and does not call the placement-time reassessment/merge path afterward. A building whose handle no longer resolves therefore remains unassigned; Meitou maps that unresolved handle to town 0, as it does valid NPC-house furniture. A town-0 machine joins the power grid of the nearest town (**Observed**, [buildings-production](../game/buildings-production.md)); town 0 does not gate player-owned research. The obsolete Meitou-only unresolved bool is removed when writing.

Meitou writes the level towns' pool keys (`pop`, `popd`, `pop2`, `popd2`, `tod`, `started`, `ded`) for every town it made or loaded pools for, and
reads them back ([off-screen tier](../simulation.md#off-screen-tier)). `tod` is Meitou's game hours since the world was started or loaded (a loaded save restarts at 0).

### WAR_SAVESTATE (type 9): faction campaigns

One per faction in `quick.save` (103 of 103 in every owner save), name "0", tied to its faction only by the string `faction` (FACTION
StringId). Writer `FUN_1409c6890`, reader `FUN_1409c9dc0`; meanings in [campaigns](../game/factions-squads-towns.md#campaigns).
Numbered keys append the index with no separator (`req sid3`, `p2`); handles as in [object handles](#object-handles-and-slot-lists).
**Verified** by code (both functions, same keys) and the saves' key sets.

| Key | Kind | Meaning |
| --- | --- | --- |
| `faction` | string | FACTION StringId |
| `fwc id` | int | next campaign id; on load raised to the largest `id c<i>` + 1 |
| `updatetime` | float | next roll, absolute game hours (day × 24 + hour); read only when present |
| `num actives`; `dat c<i>` string (FACTION_CAMPAIGN), `target c<i>` handle, `enemy c<i>` string (FACTION, may be ""), `leader c<i>` handle, `home c<i>` handle, `phase c<i>` int (0 travel, 1 at target, 2 ended), `id c<i>` int, `rd c<i>` bool (leader has been in the target town), `trig c<i>` bool (follow-up queued) | | running campaigns |
| `num requests`; `req sid<i>` string, `req enemysid<i>` string (FACTION), `req time<i>` float (absolute due hour), `req targ<i>` handle, `req home<i>` handle | | queued campaigns |
| `num poss`; `poss sid<i>` string, `poss time<i>` float | | every campaign the faction knows with its last start (the `repeat limit` clock) |
| `num plats`; `p<i>` handle, `forces<i>` int | | campaign platoons; `forces` = the campaign's `id c` |

Reader rules (**Verified** by code): a running campaign whose `dat c` does not resolve is skipped; an unknown campaign joins the faction's
list; phase 1 becomes 2 when the campaign has no `pt2 AI leader`; **phase timers are not saved** (the phase starts again at load, so the
4 / 12 / 1 / 3 h windows restart); men count, target position and speeds come from the data. A request whose `req sid` or `req enemysid`
does not resolve is skipped. All `poss time` are zeroed, then set by `poss sid`. `p<i>` is taken only for TYPE 1 or 34 and when it
resolves. Missing keys read as 0 / "" / false (**Observed**).

**Observed** (nine of the owner's saves; up to day 8): no running campaign, request or platoon in any;
every `fwc id` and all 77 `poss time` are 0 (no campaign ever started; no save has a player outpost, which rolls need). Each faction's
`poss` list is its merged FACTION `campaigns` list in order (103 of 103). `updatetime` lies in (clock, clock + 6], spread over about
0.6 h (all 40 in the two day-1 saves). Meitou's `SaveBuilder` writes `updatetime` 40 and zero counts, as a new game; a captured
world writes its war managers over the loaded state (unknown keys kept, numbered keys past the new counts removed), adding the record for a
faction the save has none for (an imported save has none: the import drops them). **Observed** (headless `probe wars`, #952's imported save):
without that, a running Bandit Demands raid was gone after a save and load and its squad came back as a plain roaming one. Meitou also writes floats
`meitou phase start c<i>`, `meitou fight start c<i>`, `meitou arrived c<i>`, `meitou announced c<i>` (absolute game hours; absent:
not started) and, per campaign platoon, `meitou carry start p<i>` (beside `p<i>`; a cannibal assault's carrier stamp), always, and reads them back
while the Fixes option **Raids keep their progress** (`PopulationSystem.KeepCampaignClocks`, on by default) is on (the older
campaign-wide `meitou carry start c<i>` is read onto each platoon and dropped on the next write). A missing key, or every key with the option off, is
the original's clock after a load (the bool `meitou made for p<i>`, a squad made for the campaign and not drafted, which asks the enemy clan's
[world states](../simulation.md), is no clock and always read): the phase starts at the load's hour, the fight clock is not started (**Verified**, decompile: the campaign load
`FUN_1409c5b80` sets both the phase start `+0x18` and the fight clock `+0x20` to the current time, and `FUN_1409c70f0` reads the two equal as no
fight yet); the arrival and announcement hours (Meitou's own, read by nothing but the state hash) and the carry stamps are not started, as a
new campaign's (**Observed**, decompile: the load reads no other clock, and the original's carry stamp lives in the assault package, which it
saves nothing of). **Observed** (headless, real data): the four campaign floats come back equal.

Clans (Meitou, [clans](#clans)): `enemy c<i>` and `req enemysid<i>` hold a clan's id like a faction's. A clan's outpost is written as the null
handle with its instance id beside it ([clans](#clans)): `meitou outpost target c<i>`, `meitou outpost home c<i>`, `meitou outpost req targ<i>` and
`meitou outpost req home<i>`.
Saves before #2637 wrote both as none: the load dropped the requests against a clan, and a running campaign's leader walked to the world's
origin and stood there (**Observed**, a clans server's autosave: a Western Hive and a Nomads campaign in phase 0 with no target and no enemy,
both platoons at x 0, z 0). The load ends such a campaign, one with neither a target nor a target faction (phase 2 from the load's hour), so
its platoons walk home for the ended phase's 3 h before they are released (engine choice).

Meitou keeps operator queue numbers in `meitou req id<i>` and `meitou next request` (integers per attacker). Older requests get numbers in list order.
A PLATOON float `meitou raid release` marks server raid reinforcements and stores the release hour (-1 before first release).
A PLATOON bool `meitou mod split` (true) marks an unloaded platoon created by a code mod's `SplitUnloadedPlatoon`, written only when set (`Saving/SavedPopulation`).

For campaign `poss sid<i>`, `poss time<i>` remains the first player's repeat clock. Additional clocks pair `meitou poss clan <i> <j>`
(faction id) with `meitou poss time <i> <j>` (float game hour), numbered from zero per campaign. Older saves start other clans without a cooldown.

Campaign platoons the game has not made yet: the original's saver (`FUN_140372ef0`) writes a platoon that was never active with no file (content
file `platoon/`), `never been activated` and its size as `char count`, and every platoon its faction's war manager holds with bool `campaign` true; its
platoon load (`FUN_1407f85f0`) files a `campaign` platoon as a kept one without its keep test (`FUN_1407ec570`: persistent, or held by a campaign
not ended) (**Verified** by code, and in an original 1.0.68 save with 10 running campaigns: all 11 campaign platoons have `campaign` true; the 6 never
active ones have no file, `never been activated` true, `char count` 5-26, `money` 0, `squad index` -1, `sqt` 2, `persistent` false and an empty
`currentPackage`). Meitou writes its campaign and code-mod stand-ins (squads not made yet) that way, with their planned size,
and reads the size back as the men the campaign counts; a stand-in an older Meitou save wrote with `char count` 0 is planned again from its template with
the live world states. Once made, the squad is written into that same record (its file given, `never been activated` false), as the original keeps
the platoon; one that has left the world unmade loses its record, as a despawned save platoon does. The squad is made by rolling its template again, as the original makes a never-activated
platoon: `FUN_1404ffad0` hands the platoon to the squad spawner `FUN_140583a10`, which rolls the template's `squad`, `squad2` and `choosefrom list`
entries and never reads `char count` (**Verified** by decompile), so the made squad's size can differ from the count (19 then 9 men in the probe). **Observed** (headless `probe wars`, the save above, #861): a Skin Bandits raid started off screen keeps its 19 men through a save and load,
where before it came back with 0 (its template's world-state gate was tested against no states), and once made and saved again it has one record.

Campaign platoons in a game save need not have a placed `basetown`: in the owner's modded day-397 save, a cannibal raid's platoon has a nest `hometown`
and no file, and a nomad trader's has an empty `basetown` and one character (**Observed**). Meitou loads every platoon a `p<i>` names as its campaign's travelling
stand-in, homed at the campaign's `home c<i>` town when its `basetown` is no placed town, never as a [wild platoon](#wild-and-nest-platoons-meitou-mapping); a
campaign left without platoons is defeated at once ([campaigns](../game/factions-squads-towns.md#campaigns)). **Observed** (headless, that save): all 5 resolving
campaigns keep their platoon after 600 ticks; before, the two on the wild path were defeated on the first update.

### Squad memory

A platoon's memory of characters (`SquadMemory`, [dialogue](../game/dialogue.md#squad-memory)). **Observed** (writer `FUN_1406789e0`, reader `FUN_140678cb0`; the key
prefix `tags` read from the exe bytes at `1416ffef4`): for entry `i` from 0, the key's handle `tags<i>*` (for an NPC its squad's key, [keys](../game/dialogue.md#squad-memory)), ints `taglong<i>` / `tagshort<i>` (tag bit sets), float
`tagtime<i>`; the reader stops at the first missing `taglong<i>`. Meitou (`Saving/MemorySave`) writes the same keys on the PLATOON (time in game hours), plus
`meitou tags player long` / `short` (int) / `time` (float) for the squad's shared player-faction entry and bool
`meitou temp ally` (the TEMP ALLY flag for the player, not written by the original). A character the capture wrote no handle for, or a handle that names nobody in the
save, is left out. The original never finds an NPC's entry under the NPC's own handle (**Observed**, 1.0.65 live, a fight of 8 against 8 saved that way by Meitou: it
added an entry per squad within the first second and left the others untouched, also in its next save). So Meitou writes one entry per NPC squad (every tag, the latest
time) and keeps its own per person under the same keys with `meitou ` before them (`meitou tags<i>*`, `meitou taglong<i>`, ...). The original leaves such keys on a PLATOON
as they were (**Observed**), so a load takes them only while a squad's persons still add up to its entry, else the squad's entry for everybody. An entry of someone in the save whose platoon is not
made yet waits with its squad (`SquadMemoryData.Absent`, also through an unload and the next save, with the same keys) and is theirs once the platoon is made (`SavedPopulation.ResolveMemories`); the original's squad key then gives each member an entry.

### Faction trust, war flags, bed rent and turrets

- **Global trust**: the original writes no `+0x18` (the float DC_REPUTATION reads and DA_AFFECT_REPUTATION raises). the relation table writes `relation`, `trust`, `trustNeg` and `relationSID` per entry and
  `rank` (`FUN_1406b37b0`, `FUN_1406b3300`, **Observed**). Meitou saves `+0x18` of every faction as `meitou global trust` (float on the GAMESTATE_FACTION, only while not 0).
- **Player faction**: the GAMESTATE_FACTION with a `known` list, else `204-gamedata.base` (`SaveGame.PlayerFaction`, `SaveFaction.IsPlayer`); a
  missing relation table does not mark it, since a Meitou import without relations writes every faction without one. Meitou writes `rank` and the
  relations the world changed for every other faction, adding an entry the saved table lacks (`SaveCapture.UpdateRelations`).
- **A faction added since the save** (a data or code mod enabled mid-playthrough): the original's `FactionManager::saveGameState` loops over every
  live faction, one per FACTION record, and writes each one without the player flag (`+0x250`) through `Faction::saveState`, whatever the loaded save
  held; the player's is written by `savePlayerGameState` (**Verified**, disassembly of the GOG 1.0.68 executable, `0x140374bb0`). So such a faction
  loads with its FACTION values, and from the first save on its own table is kept. Meitou does the same: a FACTION with no GAMESTATE_FACTION in the
  loaded save gets one, with its full live table, rank and global trust (`SaveCapture.AddMissingFactions`; **Verified**,
  `SaveWorldTests.A_faction_a_mod_added_since_the_save_keeps_its_own_relations_through_a_save_and_load` and the harness: a code mod's faction's relation
  to the Drifters set to -60, saved, restarted, reloaded). A saved faction the data lacks is kept in the save only.
- **War flag**: the entry's byte `+2` has no key in the original (**Observed**: the relation writer reads none), so a war declared by a dialogue is forgotten on load. Meitou
  writes bool `meitou war<k>` beside `relation<k>` of the faction's table, only while set.
- **Bed rent**: the global map of last payments (`FUN_1403576c0`, [locks](../game/locks.md#beds)) is referenced by no other function (**Verified**: references to its
  address are the payment function and the static constructor and destructor), so the original forgets it on load. Meitou writes the payments less than 24 game hours old on
  the CAMERA as `meitou rent bed<i>` (string, the bed's fixture id), `meitou rent hours<i>` (float, absolute game hour) and, for non-zero factions,
  `meitou rent faction<i>` (int, paying faction index; missing reads as 0) (`Saving/BedSave`).
- **Turrets**: a turret building saves the building base, the machine keys (`batterycharge`, `gets battery`, `power on`, `broken`; `FUN_1402a14b0` / `FUN_1402a1750`)
  and the `mounted` handle (the wall it stands on; `FUN_1402a1c80` / `FUN_1402a1e30`, vtable slots 17 / 18 of `TurretBuilding`), which then calls its gun's slot 20 / 21
  (`GunClass::serialise` `FUN_1404390a0` / `loadFromSerialise` `FUN_140439140`): int `current shots` (the gun's `+0x20` loaded harpoons) into the same state, read back as
  min(saved, `+0x1c` the gun's shots), a missing key as 0 (**Verified** by decompile). The reload timer (the gunner's controller), aim and rotation error are **not** saved,
  so a loaded turret keeps its harpoons, starts a fresh reload and re-acquires its target. Meitou writes `current shots` for each turret manned since loading (the others keep the
  loaded value; `CombatSystem.WriteTurretShots`) and a turret's first manning reads it (capped at max(`num shots`, 1)); it adds no key. The `mounted` handle is written for a turret on its parent's outside ([mounted buildings](zones.md#mounted-buildings)). It reads the handle of a player-built turret that has no other parent as the building it is mounted on (`BuildSite.MountedOn`, `BuildingSave`), for the turret finder's building filter ([ai-tasks](../game/ai-tasks.md#combat-goals)).

### Cross-checks against base data (the sample vs `GameDatabase` of the four base files)

| Check | Result |
| --- | --- |
| Every GAMESTATE_FACTION `gamedata stringID` is a FACTION | 103 of 103 base FACTION records have a GAMESTATE_FACTION (`gamedata stringID`); `relationSID` 10,506 of 10,506 resolve |
| `GAMESTATE_BUILDING.owner faction ID` | 1496 of 1496 resolve to FACTION (one value is `nofac`, which is itself a FACTION record id), plus 25 suffixed `owner faction ID<k>` keys, all resolving |
| INSTANCE_COLLECTION targets in zones | BUILDING 1496, ITEM_PLACEMENT_GROUP 526 (the 1496 equals the GAMESTATE_BUILDING count) |
| `INVENTORY_ITEM_STATE.base data sid` | all 2181 resolve: ARMOUR 891, ITEM 1018, WEAPON 230, CROSSBOW 14, CONTAINER 26, MAP_ITEM 2 |
| `INVENTORY_ITEM_STATE.color sid` | the instance's COLOR_DATA or ""; how it is set: [clothing colours](../characters.md#clothing-colours) |
| `MEDICAL_STATE.sid<k>` | 1610 of 1610 resolve to LOCATIONAL_DAMAGE |
| `TOWN` states | 304 of 304 instances match base town placements; `trade goods` are 75 ITEM records |
| Strings that do **not** resolve | `company sid` / `material sid` values with a `.TECH.<n>` suffix (17: research the engine makes at start, [blueprints](../game/buildings-production.md#blueprints)), `GAMESTATE_TOWN.instance` (instance ids, not records), BIOMES `E<n>` instance targets (numbers) |

### Functions

| Address | Role |
| --- | --- |
| `FUN_140375360` | `SaveManager::saveGame` |
| `FUN_140373f00` | `SaveManager::loadGame` |
| `FUN_140378a30` | `SaveManager::importGame` |
| `FUN_14047c310` | per-frame request dispatcher (save/load/import/new game) |
| `FUN_14047be70` | autosave timer and slot rotation |
| `FUN_14047acf0` | "major.minor.patch" -> `major<<24 | minor<<12 | patch` |
| `FUN_140471de0`, `FUN_1404711e0`, `FUN_140470fc0`, `FUN_140471d10`, `FUN_140473c30`, `FUN_140473720`, `FUN_140472ac0` | `SaveFileSystem` (construct, temp folder, read path, write path, scan, commit, copy) |
| `FUN_1406bd570` | `GameDataContainer::save` (writes type 15 files); load is `FUN_1406c0b50` ([fcs-mod.md](fcs-mod.md#game-loader)) |
| `FUN_1406bd000`, `FUN_1406bca80`, `FUN_1400d1c20`, `140031b88` | handle read, handle write, handle allocation, `hand::vfunc_0` (type != 11 test) |
| `FUN_14036dde0`, `FUN_14036c070`, `FUN_14036e450`, `FUN_1409ffad0`, `FUN_140a0bef0` | zone save, zone file write, save all zones, zone load, zone-file check |
| `FUN_140372a60` / `FUN_14036f2e0`, `FUN_1409c6890` / `FUN_1409c9dc0` | faction write / read, war state write / read |
| `FUN_140372ef0` / `FUN_1407ed0f0`, `FUN_1406280a0` / `FUN_140626f50` | platoon write / read, character write / read |
| `FUN_14092a6c0`, `FUN_14036b710`, `FUN_14092ae80` | town list write ([outposts](#player-outposts)), level town states write, player-town check on load |
| `FUN_140552320` / `FUN_140552b70`, `FUN_140555650` | building state write / read ([keys](zones.md#placement-keys)); `FUN_14057cc70` (catalogued as `Zones_CreateDoor`) is the building factory |

## Unknowns

- Whether `loadGame` rejects or adapts to a `mods` list that differs from the current load order (nothing in the sample: single base-game save).
- Prisoners, dead characters, bounties, trade and mission state, and player outposts: not present in an early-game sample. Player-built building and outpost keys are known from the code only ([zones](zones.md#placement-keys), [outposts](#player-outposts)).
- How relations, trust and `trustNeg` change during play (only the fresh-world values are explained), what the player faction (no relation table, but a `known` list (the [factions met](../game/factions-squads-towns.md#36-factions-met)) and `global trust`) uses instead, and how the player table's `global trust` (`+0x14`) relates to the `+0x18` dialogue reads ([trust](#faction-trust-war-flags-bed-rent-and-turrets)). Which key the squad memory's shared player entry is saved under ([squad memory](#squad-memory)).

### Implementation (as built, stage 10)

| Type | Role |
| --- | --- |
| `SaveFile` | One file: an FCS file (any type, strings lossless) and its slot lists; writes back the same bytes |
| `Hand` | `{Type, C, CS, I, S}` by key prefix; `Null` is type 11 and `IsNull` tests the type only; `Prefixes` finds the handles of a record |
| `SaveFolder` | The layered lookup (a later layer hides an earlier one), names with `/`, the `platoon/` and `zone/` listing, zone file names |
| `SaveGame` | `Load(folder)`: `quick.save`, the platoon files named by the PLATOON records, every zone file, the portrait atlas; typed views (`SaveCamera`, `SaveFaction` with its war record and relation table, `SaveTown`, `SavePlatoon` with its `SaveCharacter`s and their six state records, `SaveZone` with `Overlay`), the zone-file check as `Problems`, `BuildHandles()` (`SaveHandles`: platoon, character, town and building lookups), `Clone()`, `UpdateDerived()` and `Write(folder)` (`SaveWriter`) |
| `SaveBuilder` | Makes the records of a new save (CAMERA, factions with war state, towns, platoons, characters with their six states) with the key sets above, the id patterns and seeded random serials; can also add to an existing save; `RemoveCharacter` |
| `SavePortraits` | The blank 2048 x 2048 atlas of a new save |

## Evidence index

Evidence scopes below apply only to their named sources/checks.

- Save requests (`FUN_14047c310`)
- What `saveGame` writes (`FUN_140375360`)
- `loadGame` (`FUN_140373f00`)
