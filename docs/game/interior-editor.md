# Interior editor

The level editor's Layout window: building layouts (furniture inside, signs and NPCs outside). Layout data: [zones](../formats/zones.md)
(`interiors.level`, `serialised interior`), `BuildingLayouts` (`Meitou.Data.World`). The rest of the editor: [level editor](level-editor.md).

## Original

**Verified** by decompile of 1.0.68 (`InteriorModeButtonWindow`, `FUN_14077a1f0`), except where noted.

- **Window** (`Kenshi_InteriorMode.layout`, caption "Layout"), at 0.7, 0.1 of the screen, 0.125 x 0.625 of it. It opens beside the
  [Transform window](level-editor.md#moving) for a clicked building that can have an interior; a click on furniture takes its house. A list, a name
  box, Save and Del for each side ("[INTERIOR] (furniture)", "[EXTERIOR] (signs and NPCs)"), the building's name ("None selected") with "->" (centres
  the camera on it), and Interior edit mode, Show Interior, CLEAR and Clear Nodes. A layout belongs to the building type, not to one building.
- **Lists**: a click puts the name in the box and gives the building that layout at once; with Shift only the name. Colours: a later mod changes it
  `#ff8000`, made by the active mod `#20ff20`, changed by it `#2020ff`.
- **Buttons**: Save needs a building, edit mode, a name and a mod; Del a building, a name and a mod. CLEAR sets both layouts to none and destroys the
  nodes, Clear Nodes the nodes alone.
- **Interior edit mode** opens the interior: what the BUILDINGS and Items tools place goes into it, and its objects are moved and deleted like
  buildings. A record that is no furniture is refused ("Nope - You are in interior edit mode"). In a town whose record has `buildings replacements` the
  box "Interior editor" warns: "Automatic building replacements are active. You may lose data editing existing interiors in this town".
- **Save** writes at once into the mod's `leveldata/interiors.level`, without Save Mod. The interior takes every object but the signs, the exterior the
  signs. An object within a squared distance of 0.01 of an earlier building, or 10 of an earlier node, is left out (box "Save Layout": "Skipped N
  duplicated buildings and M duplicated nodes saving this layout").
  - Record ids are `<building>-<name>` and `EXT-<building>-<name>`. An object the layout had keeps its id, another gets `<n>-<mod>-INGAME`; its state is
    `<id>-S23` (an item group's, type 83, `<id>-S53`).
  - Only what differs from the earlier layers is written; an object that is gone becomes an entry without a target.
- **Del** asks "This will remove this interior (exterior) for all buildings of this type that reference it. Are you sure you want to delete it?" and
  writes the record with `REMOVED`.
- **Items tool**: a picked ITEM_PLACEMENT_GROUP follows the pointer in the open interior, on the viewed floor. The `<` `>` keys turn it at 80 degrees/s;
  a group with `random yaw` gets a random one when placed. The tool stays on until a right click. A group without items: "Item placement group '{1}'
  has no valid items."
- **Signs** are always outside: one whose state has `flags` 0 is written with bit 0 set by the next save (**Verified**, harness, zone 43.11, three signs).

## Meitou

`LevelLayoutWindow` (window, markers), `LevelEditorLayouts` (the edits in the running world), `Building/LevelLayoutEdits.cs` (the layouts and the mod's
file), `LevelRecordWindow` (Items tool). The windows, texts, colours, ids and the file are the original's.

- **Working layouts**: the first edit gives the building a layout of its own, `~<building key>~<name>`, laid over the level data
  (`WorldLevelData.LayoutEdits`, an `EditedLayouts`); the game's records stay as they are. A game save keeps it in
  `meitou-level-edits/interiors.level` and names the layout it came from in the building's state, so the original finds the layout the building had.
- **Saving** turns the working layout into the saved one, and every other building that uses it is laid out again at once; Del leaves the chosen
  building's furniture standing as a working layout. A saved or deleted layout holds for the rest of the run, whatever world is loaded; after a restart
  it comes from the mod's file, when the mod is active. Each side saves its own layout.
- **Laying out again** (`TownBuildings.LayAgain`): the renderer, navmesh, fixtures and item slots follow; a container keeps its contents by its object's
  id.
- **Markers** (engine choice) stand on the objects in edit mode, since a node has no mesh: orange furniture, blue nodes, green item groups. A click on
  one opens the Transform window, a right click with BUILDINGS on deletes the object.
- **Observed** (headless, Sho-Battai, a Watchtower with the layout "Thieves"): a chest moved, an item group and a table placed, saved, there after a
  restart with the mod, whose file held the one moved object; the containers' contents the same before and after; Clear Nodes, CLEAR and a load bringing
  the furniture back; the layout deleted (`REMOVED`) and saved again (103 new objects, 104 entries without a target).
