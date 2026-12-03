# Terrain patches

Meitou's (the original has no such layer): code mods reshape the ground at run time with patches of raw heightmap samples, kept per save.
Mod API: [modding](../modding.md#terrain-patches). Heightmap units: [terrain](../formats/terrain.md).

## Contract

- A patch (`TerrainPatch`) is an id, a rectangle of `fullmap.tif` samples (18 units apart; at most 2049 a side) and a raw `uint16` per
  sample (height = raw × 9800 / 65535). An optional mask says which samples apply; the others show what lies under the patch.
- The patches in force (`TerrainPatches`) are ordered by when they were first set: where two cover a sample, the later one's applies.
  Setting an id already in force replaces that patch in its place; removing one shows what lies under it again, a later patch keeping its
  samples.
- Heightmap reads apply them after the holes and needles fix (`HeightmapRepair`), so every reader of the game's ground sees one surface:
  `TerrainHeightmap` opened with a layer (`TerrainEditLayer`), and the simulation's `GroundHeights` (bilinear over the patched samples near a
  patch).
- What stays on the ground as the world was made: the level data's buildings (placed at boot, not moved by a patch) and the foliage
  placement's rules and layout cache. Placed foliage, resource rocks included, then follows the patched ground: each instance over a patch
  is moved by the change of the ground under it.

## State and timing

- The world holds them (`World.Terrain`). `SetTerrainPatch` and `RemoveTerrainPatch` are commands applied in the serial inputs of their tick,
  or between ticks while paused (interface commands). At most 4096 patches; a new patch past that is not set.
- The world's state hash adds them (count and an FNV-1a of each patch in order) only while any is in force, so hashes without patches are
  unchanged.
- The world in play publishes them to `TerrainEditLayer.Shared`; a publish of the same patches (count and hash) is skipped, so reloading
  a save does not count as a change.
- A load publishes the save's patches before its navmesh stage, so the zones round the player are built on its ground; a failed load
  publishes the old world's again.

## Followers

Each compares the patch set by reference and redoes only what a changed patch's rectangle touches (`TerrainPatches.ChangedSince`).

| Follower | On a change |
| --- | --- |
| Navmesh | `NavSystem.FollowTerrain` (each frame, and before a load asks for zones) builds the loaded zones within 6 samples of a change again. A zone's cache key mixes in the patches over it (`TerrainPatches.Stamp`); a gather reads one snapshot for its hash and triangles |
| Long-range grid | The `CoarseRoute` cells round the change are flagged again from a window of the patched ground, in the background |
| Ragdoll ground | The cached blocks are dropped; physics ground tiles of an older ground generation are built again |
| Drawn terrain | The streamer reads the changed rectangles and the drawn window again; the whole-world grid gets the changed samples. Then the material cache bakes the rectangles again, and the GI grid, shore field and far terrain shadow are made again |
| Foliage | Laid-out zones a change touches are dropped and laid out again (from the layout cache), on the patched ground |
| Characters | In the same serial step as the change (`WorldTerrain.MoveStanding`): each one within 12 units (the navmesh's `StandRise`) of the ground under it, read from the heightmap file under the old patches, is moved up or down by as much as that ground moved; one further off (on a floor, in the air) stays. A character on the move walks the old navmesh until its zone is built again. Without the host's heightmap reader (`WorldTerrain.Ground`, unset in headless worlds) none moves. **Observed** (a code mod west of the Hub, a character standing still): raised by 250 and 100, the patches removed and a cut of 120, it stood at the ground's new height each time (1218.8, 1318.9, 968.8, 848.9); a change made while paused is drawn part of the way until the game runs, as every paused move is |

## Save

`meitou-terrain.dat` at the save folder's root, written only while a patch is in force ([save](../formats/save.md#terrain-patches)).
