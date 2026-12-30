# Level editor

The original's in-game editor for the level data (placed buildings, towns, roads, fog) and Meitou's version.
Level data: [zones](../formats/zones.md). Its Layout window: [interior editor](interior-editor.md).

## Original

- **Opening**: `editor_toggle`, Shift+F12 ([keys](ui-input.md); **Observed** in the install's `controls.cfg` and the changelog's "toggle the level editor with shift + F12"). Meitou opens and closes it from the F10 menu's Tools only (upstream moved the VRAM pie to Shift+F12, so the original key is not bound; the first Shift+F12 press in play shows a one-time notice pointing to F10 / Ctrl+F10 -> Tools -> Level editor and recommending the Meitou UI for player-built buildings, stored in `UserConfig.LevelEditorShortcutHintSeen` and closed with Enter or Ok). The game keeps
  running under it, the normal HUD shows while no tool panel is open (**Observed**, the user's screenshots
  `Meitou/docs/captures/original-level-editor/`).
- **Top bar** (`Kenshi_LevelEditor.layout`, **Verified** by reading the file; the screenshots show it centred at the top):
  `towns` Town Placement, `populate` Reset Population, `buildings` Buildings, `items` Items, `snaps` (layout caption
  "Update Snaps", shown as "Fix stuff": the exe sets the caption), `navmesh` Navmesh Tools, `features` Terrain Features,
  `fogfeatures` Terrain Fog, `mod` (combo box), `save` Save Mod, `exit` Exit.
- **Buildings tool** uses the build window (`Kenshi_BuildWindow.layout`: CATEGORIES, BUILDINGS, picture, description,
  CONFIRM, UNDO, the hammer, COMMANDS, the floor arrows). **Observed** (screenshot): categories are every BUILDING
  `building category` of the loaded data, mods' too, in ordinal order ("(DEBUG)", "AA[ID] Tables", ..., "CRAFTING", "Cheating").
- **Commands box** (exe strings next to `PlayerBuildMode`, shown in this order in the screenshot): "Place Building: Left-Click",
  "Clear Building: Right-Click", "Rotate: {1} or {2} keys" (< > or.), "Change Height: + and -", "Change Slope: [ and ]",
  "Undo: Backspace", "Cancel All: Esc", "Press [Confirm] when finished".
- **Fix stuff** (`FUN_140772c60`, **Verified** by decompile) works on the loaded zones, in this order:
  1. Snapping (`FUN_14076e8a0`): buildings of `function` 15 (light) onto the nearest node of `node type` 5, of function 12 (turret) onto one of
     type 3 (its orientation a quarter turn back round Y), when it is within 10 across the ground and 80 in height.
  2. Duplicates (`FUN_140772150`): of two buildings of one record in one zone, less than 0.1 apart across the ground and 1 in height, the later one
     goes, or the one inside a building when the other is not.
  3. States (`FUN_1407727b0`, `FUN_140771da0`): a building with a `mounted` handle gets the outside flag; interior furniture that names no building
     gets the one it stands in (`FUN_1409b2ba0`). One inside a building, layout furniture too, gets the floor a ray down from 10 above it meets (10
     below it with `ceiling placement`), its own when the ray meets none, and the outside flag when a ray up from it meets nothing. A ray meets floor
     and unwalkable roof parts, not from behind. A sign (`is sign`, slot 0x338) is cast from its height on the house's axis, gets one floor more than a
     floor over 0, and is always outside.

  It then says "Snapped N buildings.", "Deleted N duplicated buildings." and "Fixed N building states.", or "Nothing needed fixing. Yay!".
  **Observed** (harness, Sho-Battai): "Snapped 3 buildings." and "Fixed 19 building states.", on a second press nothing. The lights and turrets of
  the zone files there stand on their nodes within float rounding, and none of their states needs a repair (**Verified**, zone 43.11): the 19 are
  layout furniture, 12 signs with another floor and 7 pieces with another outside flag (**Verified**, the saves before and after).
- **Reset Population** (`FUN_14076c370`, `FUN_1409fdb00`) asks nothing. **Observed** (harness, saves before and after): every squad of every faction
  is gone, the player's too (538 platoons to 2, then 14 wild ones); the money stays; the towns keep `started` and their pools, and nobody comes back to
  them, also after the camera has been away.
- **List windows** (`GamedataSelectionList` `FUN_1407797f0`, **Verified** by decompile): Town Placement, Items and Terrain Features each list the records
  of their type (13, 83, 69) with a filter box; a record picked goes to build mode (`FUN_1404e1440`) as a placement object that follows the pointer.
  Opening one tool's window closes the others'.
- <a id="town-placement"></a>**Town Placement** (`TownPlacement`: `FUN_1404db5f0`, `FUN_1404e3720`, `FUN_1404d1140`; **Verified** by decompile). The list
  (`FUN_140771a20`) leaves out nests, null towns and every TOWN with a `world state`; one that stands nowhere is red (`#ff6060`), one of type 2 shows its
  name, any other `Name  [count]`. The marker is `athene.mesh`, 80 over the ground. A town of type 2 stands once, so a click moves it; of the others
  one within 10000 of the camera and in the picture (with a fifth of it to spare on each side) is moved, else a new one is made. A click ends the
  tool, a right click drops the town, Delete deletes it (`FUN_14092b3c0`), a right button on its line sends the camera there (`FUN_14076c4b0`).
  After a click each building of the loaded zones round it goes to the nearest town that holds it, with its faction, unless Shift is held
  (`FUN_140793040`); nobody is made for the town until a zone loads.
- **Town markers** (`FUN_14077be90` → `FUN_1409281f0` → each town's slot 0x100, `FUN_140933b90`; **Verified** by decompile): from the editor's opening
  to its closing, with any tool or none, every town has the marker mesh, a label with its name (the record's in brackets when it is another) and a flat
  circle of its radius (slot 0x2a0) at its own height: 33 line segments, colour `0xb0b0b0`. There is no switch for them.
- **Terrain Features** (`FUN_1404e3910`, `FUN_1404d5940`, **Verified** by decompile): a click places the feature on the ground, unturned and at unit
  scale, and selects it; with a modifier key held the tool stays on, and a drag begun with it leaves a copy. Outside the map: "Oi, You can't place that
  there."; dragged into another zone: "Feature changed zones: A -> B". Delete deletes the selected one. The changed list is written to the game's own
  `data/newland/land/features.dat` when a zone is saved or unloaded (`FUN_14039bf90`, `FUN_14039bc10`), not into the mod.
- **Terrain Fog** (`FogEditor`, `Fog_Editor.layout`; **Verified** by decompile and the harness): the window "Fog Volumes" lists the volumes of
  [fogfeatures.dat](../formats/fogfeatures.md) in the file's order. Add (`FUN_14010eb90`) makes a white volume of the type box's type at the camera's
  target, named `<type>  (x, z)`: Block, faces +X +Y +Z -X -Z 1000 away and two slanted ones (X and Z alike) 800 away, distance 1000, edge 60; Sphere,
  radius and distance 1000; Cylinder, 1000 up, radius and distance 500, edge 300. Del removes the chosen one. Its lines (`FUN_14010d8d0`): Name,
  Distance 0..50000, Red, Green, Blue 0..255, a sphere's and cylinder's Radius 10..10000, a cylinder's and block's Edge 0..1000. The
  [Transform window](#moving) moves the sphere, one end of the cylinder ("Fog Cylinder B" the start, "A" the end; "Select other end") or one face of
  the block ("Fog - Plane0".., at the mean of the face's corners; its up axis is the face's outside; "Select next face"), and the volume follows at
  once (`FUN_14010a760`, `FUN_14010c5d0`). A chosen block's edges are drawn white, without depth (material `debuglines`).
- **Navmesh Tools** (`FUN_140773480`, `FUN_140770a60`, `FUN_14076fac0`, `FUN_14076cd20`, `FUN_14076c5d0`, `FUN_14045f2d0`; **Verified** by
  decompile, click behaviour **Observed** in the harness): opens "Navigation" (384×367 at 1920×1080, top centre) with two tabs:
  - **NavMesh**: "Regenerate sector" rebuilds the navmesh zone under the camera (ignored while a build is running). Seed-point modes
    (`FUN_14076f2b0`) have no button in 1.0.68 and are unreachable.
  - **Roads**: buttons "Foliage removal" (toggle), "Render all", "Render selection", "Erase selection", "Project roads", "Validate road network",
    tick "Hidden", slider and box "Road width" (10..200; Hidden and Road width enable only with a selection and mark selected roads changed).
  - **Road editing**: roads draw as translucent ribbons of their width (`0x603020` locked by a later mod, `0x00cc50` owned, `0x4040ff` modified or
    changed in this session, `0xc0c0c0` base; darker tints when hidden; `0xf0a040` selected; white hover circle of radius `width / 2`). A press
    selects the hovered road alone ("Select road `<fraction>`", plus " Junction `<n>`" at an end); dragging on empty ground box-selects; dragging a
    pressed road past ~3.2 px moves the nearest vertex within 60 units (or inserts one; moving an end moves all roads at that junction; right click
    while dragging an inner point removes it, erasing roads of under 2 points or length ≤ 1); a plain click starts a new road ("Start road", width of
    the selected road or 80, splitting an inner hit), subsequent clicks add points ("Place road marker") or join a hovered road, right click ends
    ("Stop road", dropping the trailing point or erasing if under 3 points). Delete erases selected roads; junctions left with two distinct roads of
    equal width and weight merge.
  - **Foliage removal** (`5-roadfoliage`): green discs; press inside picks it, outside makes one of radius 1; holding sets radius to pointer distance
    (Shift moves centre); right click deletes (radius 0).
  - **Overlay rendering**: centripetal Catmull-Rom curve per segment (10 steps) through the antialiased line brush (`width / 36`, fade
    `min(width * 0.6, 80) / 36`, value 255 or 2 for hidden roads, max mode when rendering, set 0 across `-span..+span` when erasing) and disc brush
    (value 2 or 0). "Render all" runs across all 8×8 overlay tiles for all roads and discs; "Render selection" / "Erase selection" run on loaded tiles
    for the selected disc (when chosen) or selected roads.
  - **Project roads** sets road points in loaded zones to terrain height (marking changed when any height changes over 1). **Validate road network**
    ("Validate Roads") strips consecutive duplicate points in roads of over 2 points, erases exact duplicate roads, checks connectivity from road 0
    (moving camera to the bad section's middle) and partial 4-point duplicates (moving camera to fraction 0.1), or says "Roads are fine".
- **Mod list and saving** (Save Mod `FUN_140777ce0`, **Observed** by disassembly over the function): asks "Are you sure you want to
  save the mod?" (with a warning that saving player-built towns into a mod can cause weird issues), writes
  `fogfeatures.dat`, `leveldata.level` and `zone.<x>.<y>.zone` files (with the zone's `0-buildinglist`; "Moved building...
  to a zone ..." when one changed zones), stores the mod name as `editor` in [settings.cfg](../formats/settings.md) and
  reports "Saved mod <name>". The list holds the active mods; with none: "No mods are active. To save level changes to a
  mod, you must create a mod with the Forgotten Construction Set and activate it in the game launcher." The folder is the
  mod's level data folder of the [layer list](../formats/zones.md) (**Observed**: the save calls into the game-data list at
  `0x142134110`).
- **What a mod's zone file holds** (**Observed**, `mods/*/leveldata/` of the sample install, e.g. True_chaos_raids
  `zone.27.22.zone`): type 15, GAMESTATE_BUILDING states (`-S23`), then the `0-buildinglist` INSTANCE_COLLECTION (type 30, name
  "0") with only some of the zone's buildings, each with its state; instance ids keep the base game's
  (`1821-Newwworld-INGAME`).

## Meitou

F10 → Tools → "Level editor..." (`LevelEditorHost`, `LevelEditorPanel`, `Building/LevelEdits.cs`).

- The top bar is the original layout, centred at the top. TOWN PLACEMENT, BUILDINGS, ITEMS, FIX STUFF, RESET POPULATION, NAVMESH TOOLS, TERRAIN
  FEATURES, TERRAIN FOG, SAVE MOD and EXIT all work. On a server TOWN PLACEMENT, ITEMS, FIX STUFF and NAVMESH TOOLS say that they work only in
  singleplayer, to the host too: they work on level data a client does not hold. A client shows the towns where a loaded save's edits put them. Two small buttons under RESET POPULATION are Meitou's own: `Town` (placed buildings are the
  town's) and `Ruin`.
  The mod box lists the active mods and `Meitou Level Editor`; the choice is kept (`UserConfig.LevelEditorMod`). Esc or EXIT closes the bar.
- BUILDINGS opens build mode's window in editor mode: every BUILDING, categories in ordinal order, no placement checks.
  Left click places a ghost, `,` `.` rotate, `-` `=` height, `[` `]` slope (tilt), Backspace undo, Esc closes the window and drops the
  ghosts, CONFIRM places them as level buildings (complete, no construction). Right click drops a queued ghost under the
  cursor, else clears the building the ray meets first: one placed in this session is removed, a level-data one is cleared.
- **FIX STUFF** (`LevelEditorFixes`, rules in `LevelFixes`) follows the original's three steps, on the zone files' buildings; a light or turret within
  0.05 of its node counts as on it. A repair is an edit: the game save and SAVE MOD hold it as a state record of the repaired fields (`FixedState`),
  the furniture's new house with its height counted from it. A repair of layout furniture goes into the building's
  [working layout](interior-editor.md#meitou). **Verified** (Sho-Battai): the original's 19 pieces, with the same floors and flags. **Observed** (`--no-gpu`, Sho-Battai, a generator placed in a house and an outhouse placed
  twice): one duplicate deleted and one state fixed, nothing on a second press nor after a save and load.
- **RESET POPULATION** (`DebugResetPopulation`, `PopulationSystem.ResetPopulation`) asks first (Meitou's choice), then does what the original does; in a
  paused game once it runs again. On a server it takes the debug access, like the other debug commands. **Observed** (`--no-gpu`, Sho-Battai): 290
  characters to 66, all of wild squads; the town stays empty after a save and load.
- **TOWN PLACEMENT** (`LevelRecordWindow`, `LevelEditorTowns`, `LevelTownEdits`) is the original's. The town changes in the level data and by command in
  the running world (`DebugPutTown`, `DebugRemoveTown`): `PopulationData.Sites` is swapped for a changed copy, in which a new town comes last and a
  deleted one stays as a null town marked `Removed`, which nothing counts as a town (a null town of the game data still keeps a new outpost at its
  distance), so no other town's number changes; then the buildings round the old and the new place whose town is another now
  follow (`DebugPlaceBuilding`). The town's state gets the zones its buildings stand in, 6 at most. The edits are kept in the game save
  (`meitou-level-edits/leveldata.level`), whose towns the next world's data has before its systems are built (`LevelEditorTowns.ForNextWorld`), and
  SAVE MOD writes them over the mod's own `leveldata/leveldata.level`. Buildings already drawn keep their town's material, and trees stay as they
  grew, until the game is started again. **Observed** (headless, Sho-Battai): a Barrier Tower placed, moved, saved, loaded, and there after a restart
  with the mod; 83 of the town's 169 buildings went to it; Admag moved there from its own place; Sho-Battai deleted by a save.
- The limits of every town near the camera are drawn while the editor is open, as the [town range ring](buildings-production.md#town-range-ring), with
  its switch (`Show town limits`, the build window's LIMITS button). The markers' meshes and names are not drawn.
- **TERRAIN FEATURES** (`LevelRecordWindow`, `LevelEditorFeatures`, `WorldMapFeatures`): the list, the filter and the clicks are the original's; Ctrl is the modifier. A
  right click, Esc or a click on the picked row lets go of the record. A click on a feature (by its collision, unless a building is nearer) opens the
  [Transform window](#moving) on it, Delete removes it. Edits commit via `DebugSetMapFeatureZones` into `World.MapFeatures`, replicate across
  multiplayer to every client and dedicated server (`WorldSnapshot.MapFeatureEdits`, synchronized into `MapFeatureFile.Shared` by
  `BuildingSync.UpdateMapFeatures`), and lay out the zone and rebuild the navmesh around it on both backends. Meitou keeps them in the game save
  (`meitou-level-edits/features.dat`, the changed zones, loaded by `SaveLoader` in singleplayer and multiplayer alike) and SAVE MOD writes the whole
  file to `<mod>/newland/land/textures/features.dat`, where the game reads a mod's, the edits over the features the mod has there (`MapFeatureFile.WriteOver`);
  `data/` stays as it is. The game reads one such file, the last
  mod's. **Observed** (headless, Sho-Battai): a rock placed, moved 80 along X, saved, loaded and picked again; saved into an active mod and there
  after a restart.
- **TERRAIN FOG** (`LevelFogWindow`, `LevelEditorFog`, `WorldFogVolumes`) is the original's; edits commit via `DebugSetFogVolumes` into
  `World.FogVolumes`, replicate across multiplayer to every client (`WorldSnapshot.FogVolumeEdits`, synchronized by `BuildingSync.UpdateFogVolumes`),
  and show at once on both backends (`FogVolumes.SetFeatures`). Handle drags preview live locally and commit once on release. The whole file is kept in
  the game save (`meitou-level-edits/fogfeatures.dat`, loaded by `SaveLoader` in singleplayer and multiplayer alike) and SAVE MOD writes it beside the
  mod's `features.dat`. **Verified**: the base game's file written back is the same byte for byte. **Observed** (headless, Sho-Battai): a volume of
  each type added, changed, deleted, and back after a save and load. The Metal side is untested.
- **NAVMESH TOOLS** (`LevelNavigationWindow`, `LevelRoadTool`, `LevelEditorRoads`, `LevelRoadEdits`, `RoadDraft`, `RoadBrush`) follows the original's
  NavMesh and Roads tabs; unreachable seed-point modes are omitted. "Regenerate sector" calls `NavSystem.RebuildZoneFresh` for the zone under the
  camera. Road edits commit live to `WorldLevelData.Level`, `NavmeshWalkability.Roads` and the simulation (`DebugSetRoads`), are stored with town
  edits in `meitou-level-edits/leveldata.level` for saves and written over `<mod>/leveldata/leveldata.level` by SAVE MOD (ids `<n>-<mod>`,
  `4-roadlist` with empty target for deleted roads, `5-roadfoliage` discs with radius in `Rotation.W`). Render all / Render selection / Erase
  selection rasterise on a background task into 256×256 `MapKind.Paint` patches (`level-editor/road/<bx>.<bz>` via `SetMapPatch`), so terrain,
  foliage, navmesh, footsteps and `meitou-maps.dat` follow live on both backends; SAVE MOD composites touched tiles into
  `<mod>/newland/land/overlaymaps/new_overlay.<x>.<z>.png` without touching `data/`. **Observed** (headless and `--no-gpu`, Sho-Battai): sector
  43.11 rebuilt in 917 ms, a 3-point road drawn, projected, validated, rendered to overlay patches and a foliage disc placed, preserved across
  quicksave/quickload, written by SAVE MOD into `leveldata/leveldata.level` (preserving town records) and `newland/land/overlaymaps/new_overlay.5.1.png`,
  and loaded back cleanly on restart. The Metal side is untested.
- **Dropping the placement choice** (the user's rule for Meitou): a right click on nothing (no queued ghost, building or item under the cursor) drops the
  chosen row: no ghost follows the cursor and the list shows no choice; queued ghosts stay. Meitou also drops it with Esc (a further Esc
  closes the window as above, then the bar) and with a click on the chosen row; any row or category click chooses again.
  The player's build mode (Build button, same list and ghost) drops it with a right click on empty ground only; a click on the chosen row keeps it (as the original, a player report, #663; not read from the exe)
  (queued ghosts stay; a laid wall line is dropped first); its Esc is unchanged (the original's Esc cancels all and leaves build mode, [buildings-production](buildings-production.md)).
- **Edits are level data at once**: each placement and each clearing is merged into the running world's level data as a layer
  (`WorldLevelData.ApplyEdit`, the same records the saved mod holds; `EditRevision` counts them). Every consumer that keeps an index of
  the level data's buildings checks the revision and makes it again: the picking footprints, the navmesh's zone gatherer and its
  building-by-key map, the interior editor and the clear lookup. A placed building is therefore a level building for picking (click
  selects it), the building panel and the interior editor, a cleared one is gone from them. The renderer (runtime placements named by
  the placement key, hidden keys), the navmesh (zones built again), the lamps and the building effects (the world's were read from
  the level files at load, so the host adds a placed building's own, keyed by its instance id, and silences a cleared building's) are
  told as well. **Observed** in play: not yet; read from the code.
- Placed buildings get ids `<n>-zone<x>.<z>-INGAME` (n from the zone's `nextId`) and state ids `<id>-S23`. The numbers
  `Meitou Level Editor`'s file gave out in earlier sessions count as used while that mod is not active too (`LevelEditorMod.CountUsedIds`): the level data does not know them, and a second building of an id would take the first one's place in the mod.
- **SAVE MOD** asks first, naming the mod, then writes `<mod folder>/leveldata/zone.<x>.<y>.zone` for each edited zone, merged over
  what the mod held there before the session's first save (`LevelModFiles`: an edit saved and then taken back, a building placed and cleared or a move reverted, leaves the file again;
  a file someone else wrote since is merged over as it is) and without a backup, as the original (any active mod, a Workshop one too): placed buildings as building-list entries with a state (`is complete`, `destroyed`, `world Y pos`,
  `version` 270, `floornum` 0, `flags` 1, `name`; a finished building's `construction progress` and `<i>construction mats`, and with a
  functionality `broken` false, `power on`, `gets battery` true and `batterycharge` 0, as the original's live building has once completion
  switched it on), cleared ones as entries of the same id with no target. The zone's slot
  list is written as the trailer. `Meitou Level Editor` is made when it is saved into: `<Kenshi>/mods/Meitou Level Editor` with `meitou-level-editor.txt`
  and an empty `Meitou Level Editor.mod`, so the launcher can activate it; a folder of that name without the marker is left alone. Meitou writes neither
  `data/` nor `settings.cfg`. Player outposts are never among the edits, so the original's warning about them has nothing to warn of.
- Meitou reads each active mod's `leveldata/` as a layer in load order ([zones](../formats/zones.md#mods)), so after a
  restart with the mod active the saved buildings are level buildings read at load, as the session's were.
- **Simulation side**: a building placed or cleared in the session is a town building at once, as one the level data holds at load. The host makes the placed building's `TownBuilding` with
  `TownBuildingBuilder`, the code the boot pass (`TownBuildings.Build`) runs for every level building (town by radius, owner from the state or the town, doors, beds, seats, containers, item slots, interior layouts),
  and queues `DebugPlaceBuilding` (cleared: `DebugClearBuilding`) with the current tick. The simulation applies it in the serial phase (`TownEdits`): the town's list in `PopulationData.Sites[].Buildings` is replaced by
  a changed copy (copy on write, `PopulationData.BuildingsRevision` counts it for the host's caches), and a town the registries already hold gets the building registered (`FixtureRegistry.RegisterAdded`: doors with their
  locks, own lock, cages, containers, beds, seats, property, `SightMap` room and lamps; `ItemSlots.AddBuilding`); any other town takes it from the list when it is first registered. Clearing (placed or loaded building) takes it out of the
  list and the registries (`RemoveBuilding`: sleepers leave their beds, caged ones are let out, fixtures, property, public flag, room and lamps go; item-slot items stay lying). The doors table follows through `SyncDoors`.
  A building no town takes (`MemberOf`: no town radius holds it and it has no interior near a town, **Observed**, docs/formats/zones.md "Town membership") is in no list, as a loaded one outside every town is: no doors, beds or owner in Meitou.
  A placed building has the state `LevelEdits` writes (no owner, no interior layout name, no residents template): it belongs to its town's faction and takes the default layout, as a loaded building with such a state does.
  Its power keys make a placed generator give its full output on its town's frame also where the save holds the zone, which reads the state's switch and progress ([NPC generator state](buildings-production.md#npc-generator-state)).
  **Town Owned** (the TOWNS button, `Town: ON`; on by default on a server replica): ghosts outside a player outpost become complete sites of the nearest non-nest level town's faction (`BuildSite.TownBuilt`, `TownSiteIndex`), kept out of player outposts as NO_TOWN; their generators, batteries and consumers join that town's power frame, as the original's editor gives the building the containing town's handle (`ProductionSystem.PowerTown`) and its power switch registers a building whatever its owner (`FUN_1402973f0`, **Verified**). A consumer that holds goods (a powered mine or bench) gets no machine and draws nothing (engine choice, `ProductionSystem.GetsMachine`).
  **Player outposts** (**Verified** in 1.0.68: `BuildModeWindow::confirm` `FUN_1404db5a0` -> `FUN_1404d72a0` -> `BuildingFactory::createBuilding` `FUN_14057cc70` looks up the containing town across all towns including player outposts and assigns the building to that town's faction): when a ghost confirmed in the editor's BUILDINGS tool is parented inside a player-owned building or stands inside a player outpost whose centre is closer than any containing non-nest static town, Meitou places it as an already-complete player `BuildSite` (`DebugPlacePlayerBuildings`, skipping research, material and town-block checks) instead of a level-data edit. It joins the outpost's faction, power grid, doors/fixtures and save-game buildings, and right-clicking a player-built site in the editor's BUILDINGS tool removes it (`DebugRemovePlayerBuilding`). A purchased or player-repaired level building cleared in the session keeps its construction site.
- **In the game save** (Meitou's own, `meitou-level-edits/zone.<x>.<y>.zone` in the save folder, `SaveGame.LevelEdits`; the original ignores the folder, a save without it loads as before): a game save (F5, autosave, the menu) holds the session's placed,
  cleared and moved buildings in the form of the saved mod's zone files (`LevelEdits.Snapshot`: placed buildings with their state, cleared ones as entries with no
  target, moved ones without a state record; a load moves them again, [Moving](#moving)), so SAVE MOD is only the way to export edits as a mod. A load puts them back
  through the live path (`ReplayLevelEdits`, run by `UpdateBuildings` when it meets the new world, after the renderer's runtime placements were dropped): placements go through `ApplyPlaced` (level data, renderer, navmesh, lights,
  `DebugPlaceBuilding`), cleared level buildings through the clear a click makes; both are among the session's edits again, so the next save and SAVE MOD keep them. The same step takes the previous world's edits back out first
  (level data, navmesh, renderer and the shared town lists outlive a world), also for a new game. A building the level data has already (the mod written by SAVE MOD is active) is not placed twice: it is a level building
  like any other, moved when the save has it elsewhere and cleared in the mod when it is cleared.
  **Saved into an active mod**: the edits SAVE MOD wrote since the game started come back in every new world of the run, before the loaded save's own (`LevelEditorMod.SavedZones`, `SavedLevelFile` for towns and roads,
  `MapFeatureFile.Rebase` for map features), as a restart reads them from the mod. Edits not saved into an active mod go with their world.
  Why a placed building vanished before: the save's zone file is made from the level data but nothing read it back as level data, and the loaded world dropped the edits (**Verified** by code); the mod's files are read only while the
  launcher has the mod active (Meitou never edits `mods.cfg`), so SAVE MOD alone does not bring the building back on a plain reload. **Observed** in play: not yet.
- Level data is shared with worker threads: an edit is merged on the main thread while zones may be read elsewhere (editor only).
- **Moving and rotating with the build gizmo** (Meitou UI's `BuildGizmo` in the editor's BUILDINGS tool): the Actions plate splits the gizmo control
  into `Move` (X/Y/Z arrows, XZ centre dot, horizontal yaw ring) and `Rotate` (Pitch X, Yaw Y and Roll Z rings), paired with a `Global` / `Local`
  axis selector that aligns both translation arrows and rotation rings to world/grid axes or the selected object's own orientation. A placed player
  building (houses, towers, walls, gates, half-built sites, furniture), a session-placed level building, or (for admins in the level editor, including
  multiplayer) any town-owned, other-faction or ruined non-level site is selected with a click, dragged with the handles or nudged with `+`/`-`
  (height), `<`/`>` (yaw) and `[`/`]` (pitch), and undone / redone with Ctrl+Z / Ctrl+Y. A player building carries its parented furniture and turrets
  and updates its room, doors, fixtures and turret mounts (`ConstructionSystem.RelocateSite` via `MoveBuilding`, or `DebugMoveBuilding` for
  level-editor admins); a level building moves through the Transform window's path ([Moving](#moving)). A wall's short piece, connector or wedge is
  selected and moved by itself, and a wall moves without its pieces, as in the original (**Verified** in 1.0.68 on a Defensive Wall IV line of a wall
  and three shorts: a click on a short opened the Transform window on that short, a short dragged away left the wall and the other shorts standing,
  and the wall dragged away left its shorts). The gizmo's delete button and a right-click clear a piece by itself too; a wall still goes with the
  pieces attached to it. After a move the wall links round it are made again by the rule a load uses (`ConstructionSystem.Rejoin`, engine choice),
  so a piece moved away no longer takes its old wall's work, orders or removal.
- Edits of a world are dropped when another loads (a loaded save brings its own back, see above). Not done: undo after CONFIRM, floors, residents
  for a building placed in a running town (see Simulation side).

## Moving

### Original

**Verified** in the original (Kenshi harness, a loaded game in Sho-Battai: a Residential house and the General Shop, camera from above) and by the
decompile (1.0.68 `TransformWindow` `FUN_14096f5c0`, its update `FUN_14096e060`, its state line `FUN_14096d7d0`):

- With the editor open and no tool on, a left click on a building opens the Transform window, captioned with the building's name (the Layout
  window of the [interior editor](interior-editor.md) opens with it). A click on another building switches to it; a click on the ground or Esc keeps it.
- Lines: `state`; POSITION / ORIENTATION (the values relabel X Y Z / Yaw Pitch Roll, the orientation in degrees); GLOBAL / LOCAL (LOCAL turns the
  gizmo with the building; a parented object has a third, parent, mode); the three values as edit boxes (typing applies; Ogre's text, six
  significant digits: `53729.1`); RESET ("Reset the current transform to default values.\nSnaps to the ground if in movement mode."); REVERT
  ("Clean any changes the active mod made to this object"), shown only when the layer that made the object is before the active mod and the object has
  local changes or the active mod is the last to change it.
- State, against the active mod's index: NEW `#80ff80` "New object that has been created this session"; LOCKED `#ff8000` "This object is modified by
  a later mod. Your changes will be overridden" (a later layer changes it); OWNED `#00ff00` "This object was created by the current mod"; MODIFIED
  `#0000ff` "This object has been changed by the current mod"; CHANGED `#0080ff` "This object has local changes"; else empty.
- Gizmo: red, green and blue arrows in POSITION mode, three rings in ORIENTATION mode; a drag moves the building as it goes (a drag moved X by 48).
  RESET in POSITION mode dropped the house onto the ground (Y 1040.05 to 1002.92, X and Z kept). The furniture inside does not follow (the shop's
  barrels stayed at Y 1044).
- A building dragged into another zone (the editor's update `FUN_140778980`, at the drag's end): it leaves the old zone's list for the new zone's, with
  a new id, and the editor says "Moved building <name> [<id>] to a zone <zone>" in yellow.

### Meitou

`LevelTransformWindow` (window, gizmo, ghost) and `LevelEditorMoves` (the edits). The gizmo is photo mode's (`TransformGizmo`).

- The window follows the original: a click on a level building, a building placed in the session, or a movable non-level site (houses, towers,
  walls and individual wall pieces, gates, half-built sites, furniture; plus town-owned, other-faction and ruined sites for admins, including in
  multiplayer) with no tool on opens it; the state line, the buttons, the tooltips and the precision are the original's. Parented objects (interior
  layout pieces, furniture/turrets inside or mounted on a building, parented level buildings) cycle `GLOBAL` -> `LOCAL` -> `PARENT` (aligning the
  gizmo to the parent building's rotation). Map features also add a `SCALE` mode (`POSITION` -> `ORIENTATION` -> `SCALE`, drawn with box end caps
  and a centre square to distinguish it from position arrows, clamping XYZ scale to `0.05..100`, with Shift uniform-scaling on arrow drag and RESET
  returning to `1, 1, 1`, beyond vanilla), a warm gold selection outline on the selected feature (including `TERRAIN`-mode features, on both backends;
  Metal untested), `NEW` / `CHANGED` state and `REVERT` back to the base `features.dat` pose. Drag and placement ghost previews in Meitou UI bypass
  the scene depth/GI pass and composite via `DrawGhostOutlineMasks` + `HoverOutlineRenderer` with smooth true alpha blending (`58%` visible, `22%`
  softly tinted where geometry or the water's surface covers them, plus silhouette outline round what is not covered, on both backends; no Bayer dithering or GI/AO artifacts) and include building
  interiors, layout furniture, child furniture/turrets, and ruined meshes when destroyed. Meitou's orientation values are yaw, pitch
  and roll in degrees, applied roll first, then pitch, then yaw; RESET in ORIENTATION mode turns the building to no rotation. `Ctrl+Z` / `Ctrl+Y` /
  `Ctrl+Shift+Z` (`LevelEditorHistory`) undo and redo Terrain Features (place, duplicate, move/rotate/scale, delete), Transform window moves/reverts
  and Terrain Fog edits. A non-level site moves through `MoveBuilding` (or `DebugMoveBuilding` for level-editor admins:
  `ConstructionSystem.RelocateSite`, carrying its parented furniture and turrets and rejoining wall links, with no mod-layer state or REVERT button)
  and stays synced with live snapshots in both Faithful and Meitou UIs.
- A drag shows the building's ghost where it goes; the building moves on the release (the user's choice over moving it live), as does Enter in a box,
  RESET and REVERT.
- **Within a zone** the building keeps its id and state: a building-list entry of the same id at the new transform over the level data
  (`LevelEdits.MovedFile`; SAVE MOD and the game save write it so, without a state record), stood at its new height (`WorldLevelData.StandAt`). Its stored
  height counts from the ground at the new place when it stood on the ground (within 20 of it), else from the same reference (a parent). The renderer
  draws it from a runtime placement of its key, the navmesh builds the old and new zones again, its lamps and effects are made again there, and the
  town simulation replaces it with itself (`DebugPlaceBuilding` naming its key before in `MovedFrom`; `DebugClearBuilding` with `TakeSlotItems` when no
  town takes it now): sleepers leave its beds, caged ones are let out, each container keeps its contents (matched by its id after the building's key,
  `FixtureRegistry.ContentsOf` / `RestoreContents`), the goods lying in its item slots go and the slots fill afresh.
- **Into another zone**: cleared in the old zone and placed in the new one as a session building (new id, the same record and layouts), with the
  original's message; its town simulation is replaced the same way, so its containers keep their contents under the new key.
- **REVERT** stands the building where the last layer before the editor's mod had it: a session move is forgotten; a move the saved mod holds becomes
  an entry at the earlier transform (the mod keeps an entry for it).
- State lines: NEW for a session building, CHANGED for one moved in the session, else from the layers (`WorldLevelData.LayerEntries`) against
  the chosen mod's place in the load order (after every layer while it is not active).
- **File lines** (Meitou's own, in both UIs): "Placed by" names the file of the first layer that lists the placement and, as "also in", the later
  ones that list it, changed or not (`WorldLevelData.LayerEntries`); "Defined in" the file that makes its record and those that change it (`LevelFileOrigin`). Two buildings on one
  spot are told apart by "Placed by". The tooltip holds the whole line. "Placed by" is hidden where no level file places the object: placed or moved
  into another zone in this session, a layout's piece, a map feature, a non-level site.
- Clearing a moved building clears it where the level data had it. A world replaced takes the moves back out of the level data, as the other edits.
- The window is a panel: Esc passes it by and closes the bar (and the window with it); its X closes it, and the next click on a building opens it.
- Unlike the original, the furniture of the building's layouts moves with it (the renderer lays them out with the building), and moving a level
  building in `TownEdits.Place` also carries its resident nest camp (`NestBuildings.MoveHome`: camp pieces, debris meshes, loot drops, home
  furniture spots and re-registered camp fixtures) and any player-built sites parented to or mounted on it
  (`ConstructionSystem.RelocateLevelChildren`), with all of them included in the drag ghost (`LevelEditorMoves.PreviewParts`). **Observed** in the
  run below: a building whose parts have variants is laid out from its position, so the moved stall showed another variant (awning and barrels).
- **Observed** (headless run, a new game's start in The Hub, camera over a market stall): a drag on the X arrow moved it 25 along X with its ghost
  shown during the drag, state CHANGED and REVERT shown; RESET twice stood it on the ground (Y 1536.8 to 1536.3) both times; REVERT put it back with
  the state empty; a drag on the green ring turned it (yaw 137.7 to 72.5); a save and load put the move back. The Bar there (1 door, 3 beds, 14
  containers, 30 item slots) moved 42 along X: its door, beds and containers were registered at the new place, the navmesh's door areas followed,
  its item slots held 30 items before and after, and all 14 containers held the same items after the move and after REVERT (3 Sake put into the
  empty one included).
