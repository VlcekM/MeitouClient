# Map patches

Meitou's (the original has no such layer): code mods paint the world's maps at run time with patches of raw samples, kept per save, the way
[terrain patches](terrain-patches.md) reshape the ground. Mod API: [modding](../modding.md#map-patches).

## Maps

Each map is a square grid over the whole world, column 0 at world X −147456 and row 0 at world Z −147456 (as the heightmap).

| Kind | Stands in for | Grid | A sample |
| --- | --- | --- | --- |
| `Paint` | `new_overlay.X.Y.png` ([terrain](../formats/terrain.md)) | 8192 a side, 36 units | the pixel's R, G, B, A little-endian in a `uint` (R the low byte): R and G grass, B dirt, A road |
| `Biome` | `biomemap.png`, `blendMap.png`, `blendinfo.dat` | 1024 a side, 288 units | the strength (0..255) the patch's BIOMES record is painted with |
| `Area` | `areasmap.tga` | 64 a side (one zone each), 4608 units | the BIOME_GROUP colour `0xRRGGBB`; 0 is the unpainted area |
| `Clear` | static content suppression | 64 a side (one zone each), 4608 units | bitmask: `ClearFeatures` (1), `ClearBuildings` (2), `ClearAll` (3) |

## Contract

- A patch (`MapPatch`) is a kind, an id, a rectangle of its map's grid (at most 2048 a side for paint, the whole map for the others) and a sample
  per point; a biome patch also names its BIOMES record. An optional mask says which samples apply; the others show what lies under the patch.
- Each map's patches in force (`MapPatches`) are ordered by when they were first set. Setting an id already in force over that map replaces that
  patch in its place; removing one shows what lies under it again. Over the paint and area maps, where two cover a sample, the later one's applies.
  Over the clear map, all active patches touching a zone compose by bitwise OR so separate mods never overwrite each other's flags.
- The ordered set is shared with terrain patches (`GridPatch`, one list type for both).

## State and timing

- The world holds them (`World.Maps`). `SetMapPatch`, `RemoveMapPatch` and `SetMapOrigin` are commands applied in the serial inputs of their tick,
  after the terrain patches, or between ticks while paused (interface commands). At most 4096 patches per map; a new patch past that is not set.
- The world's state hash adds them (each map's count and an FNV-1a of each patch in order, plus virtual zone origin when nonzero) only while any
  patch is in force or the origin is nonzero, so hashes without them are unchanged.
- The world in play publishes them to `TerrainEditLayer.Shared.Maps`; a map whose patches are the same (count and hash) keeps its published set,
  so reloading a save does not count as a change.
- A load publishes the save's map patches with its terrain patches, before its navmesh stage; a failed load publishes the old world's again.

## Followers

What reads a map follows its published patches; a change redoes only what it reaches. **Observed** in game: a paint patch and its removal
re-cut the ground, the foliage, the navmesh and the footsteps within a few ticks, and removal gives back the unpatched ground and foliage.

- Paint, ground: the terrain's ground colour window re-cuts the changed rectangles (its standby windows are cut again) and the baked material
  cache is redrawn there; footsteps and dust kick read the patched pixel (`GroundSurfaces.ChannelAt`).
- Paint, foliage: a zone's placement reads the paint over its overlay window, the zone plus `FoliageOverlay.Margin` pixels round it (one more
  on the high sides). Every keeper of placed foliage (the renderer, the navmesh's obstacles, whose zone is then built again, the resource rocks
  and the foliage sound emitters) drops the zones a change reaches (`FoliageMapReach`) and places them again; such a zone is neither read from nor
  saved to the layout cache, and its navmesh cache key mixes in the patches that reach it (unchanged where none does).
- Biome, derivation: one shared, memoised `BiomeLand` per patch set (`BiomeLand.Of`, off the tick and render threads) paints the cells a patch
  covers in whole-number `255²` weights (keeping the 5 heaviest biomes per cell, leaving untouched cells' bytes as the files hold them) and
  rebuilds the slot-mask quadtrees of those cells and their neighbours by the files' 3 × 3 leaf rule ([terrain](../formats/terrain.md)). An
  unknown BIOMES id paints nothing and is reported through `BiomeLand.UnknownBiomes` (logged once per id).
- Biome, terrain and lighting: `TerrainTextures` uploads changed cells' blend and ground colour rectangles (regenerating ground mips), marks the
  cell table dirty, rebakes the material cache over each changed cell plus one blend pixel (288 units) of margin, and rotates its feature biome
  source so TERRAIN-mode rocks and features recompute their biome rows. `SkyTextures` uploads changed cells of the ambient map; `WaterRenderer`
  rebakes and uploads changed cells of the water parameter A and B maps.
- Biome, foliage and footsteps: `FoliageWorld.Place` reads `BiomeLand` where a patch reaches a zone (`FoliageMapReach.ReachesBiomes`), so foliage
  placement, navmesh obstacles, resource rocks and foliage sound emitters follow biome changes as they do paint; `GroundSurfaces` derives the
  biome land on a worker without blocking and serves the previous land until ready.
- Area, simulation: the world in play puts its area patches in force over the BIOME_GROUP map at the start of every tick (as it publishes its
  terrain), so every later lookup reads them: faction home territory and no-go zones, campaign targets, resource fields, homeless patrols, spawn
  spot refusal (a cell a patch owns is painted where its colour is not 0) and a new platoon's saved map area. The wild layout is made from the
  areas file; a change retires the sectors of the cells whose group it changed (they load no more and refill nothing; their squads in the world
  stay, patrol and count where they stand until the zone unloads) and adds the new group's sector at the end of the sites, cell by cell. Nests never move: they are rolled from the file's map.
  A load meets its save's patches as one such change, so a game reloaded after several separate changes can order its new sectors otherwise than
  the game played on.
- Area, presentation: the weather region under the camera, its fog, wind and the weather the simulation is given, ambience, music and the area
  banner read the published patches; the weather particles' areas and the bird flocks' amounts per cell are made again on a change.
- Clear, static content: `ClearFeatures` (1) suppresses `features.dat` map features (visuals, floors, navmesh geometry, ragdoll collision) in the
  marked zones. `ClearBuildings` (2) suppresses boot-time `leveldata` buildings, distant town impostors, fixed building footprints, navmesh and
  ragdoll building geometry, town resident spawns (unloading loaded towns into stored platoons without wiping them), and unloaded saved platoons
  standing in cleared zones while keeping player runtime buildings and `World.Saved` intact. Removing the patch restores what lies underneath.
  `ZoneGeometryGatherer.HashOf` mixes in `Clear.Stamp` over the 3 x 3 ring only when nonzero, keeping unmodded navmesh cache keys unchanged.
- Virtual zone origin: `GroundMaps.OriginZoneX` and `OriginZoneZ` (set by `SetMapOrigin`, default `(0, 0)`) shift procedural foliage seeds,
  grass placement, ground/cliff shader coordinates and puddle noise (`uWorldOrigin`) by whole zones so terrain wraps stay visually continuous.
  Overlapping foliage and grass GPU slots shift in place without clearing and rebuilding. Optional `CameraShiftX` and `CameraShiftZ` arguments
  hold back `WorldSession.BeginTickAhead` until the frame lands and shift the active camera atomically inside `ClientSession.Advance`.
- Cost: with no patch in force each reader checks one empty set; a change costs a re-placement and navmesh build of the zones it reaches, as a
  terrain patch of that size does.

## Save

`meitou-maps.dat` at the save folder's root, written only while a map patch is in force or the virtual zone origin is nonzero
([save](../formats/save.md#map-patches)). Saves with only paint, biome, or area patches keep format 1; saves with `Clear` patches or a nonzero
virtual zone origin write format 2 (adding the `Clear` kind and the two int32 zone origin offsets). Both formats are read back.
