# Foliage placement and materials

Original-game research from placer binary/disassembly, FCS records, overlays and shipped assets.
Rendering/streaming choices: [render-foliage](../render-foliage.md), [impostors](../impostors.md).
The game does not save foliage: meshes are placed again by the rules below on each zone load; grass blades differ every session ([Grass blades](#grass-blades)).
Algorithm verification does not establish screenshot parity for complete generated layouts.

## Records

- **BIOMES** `foliage` → FOLIAGE_LAYER list (in list order). A biome is keyed by its `index` colour
  (RGB, the colour the blend file and `biomemap.png` use). **Verified (decompiled)**.
- **FOLIAGE_LAYER**:
  - `meshes` → FOLIAGE_MESH, where the reference's value 0 is the number placed per zone.
  - `grass` → GRASS, where value 0 is the coverage channel: 0 reads overlay R, anything else overlay G.
  - `visibility range`: FoliageVisibilityRange, 0 CLOSE, 1 MEDIUM, 2 FAR, 3 FEATURE.
  - `wind`: a wind page, see below.
  - `lod range`: × 10, stored per mesh (FUN_1406ce160). **Observed**: no instruction in the foliage system
    (0x1406c0000–0x1406e8000) or the PagedGeometry code (0x140a28000–0x140a50000) reads that slot back, so it
    probably has no effect; a reader elsewhere is not ruled out.
  - `uses foliage system`, `lod levels`, `page size` (on some layers, e.g. SageBrush: lod range 150, page size 50;
    LandTrumpets: lod range 50, page size 50, lod levels 1): **Verified (string search of kenshi_x64.exe)**: none
    of the three names occurs in the exe, while every field it reads is there as a literal (`lod range` once).
    The game never looks them up; they are editor-only. The viewer ignores them.
  - **Verified (decompiled)** for the record reads.
- **FOLIAGE_MESH**: every field in `fcs.def`, read in FUN_1406ce160.
  - Scale range: `min height`/`max height` × 2, each clamped to [0.01, 10].
  - `meshes` are child meshes that cluster around the parent.
  - `building type` makes the rock a production building: Iron/Copper Resource, mines (**Verified**).
- **GRASS**: sprite, colour map, size, density, slope, altitude, wind, and the coverage noise (`noise scale`,
  `zero cutoff`, `brightness boost`, `cap`, `blackout*`), which only the overlay rebuild reads (see Overlay).
- **TOWN** `no-foliage range` (default 2000): meshes with `avoid towns` are rejected within it, measured to the
  nearest town that is not a nest marker (type 8). **Verified (decompiled)**.
  Exception (**Verified**, `FUN_1406d2410` at the town test, `FUN_140927f10` the nearest town): a mesh with a non-empty `building type` list (the resource rocks) is **not**
  rejected when the nearest town's owner faction is the player's (faction `+0x250`, see factions-squads-towns.md); every other mesh, and rocks near any other town, are rejected on
  distance alone. The town list is the live one, so it includes towns the player founded or took, and the test runs when the zone is paged.
  **Player outposts** (**Verified** for the rule, parity round 9: Goonrock's three `avoid towns` boulders, 235-630 from its centre, are absent from the original's runtime tile; **Observed** in
  Meitou, round 10): the navmesh's foliage (`FoliageObstacles`) places with the level's towns plus the player's outposts at their current centre, each with the template's range
  (`player_town_template`, 1000; `FoliageWorld.ExtraTowns`, fed by `NavSystem.SetPlayerTowns` from the snapshot's outposts).
  **Engine**: all player outposts keep resource rocks for every clan, matching `SaveNavSeed` and the shared mining sites. A town founded, moved or gone drops the
  kept obstacles of the zones it can change (within the larger of its range and the level's largest range, since it can become the nearest town for points a level town covered)
  and builds the loaded zones again, and the navmesh cache key (`BuildingHash`) carries the towns near the zone. Timing differs from the original, which re-places a zone's foliage only when
  it pages in: Meitou builds again at once, the nearest approximation.
  The drawn foliage uses the same list (round 11, **Observed**: the three Goonrock boulder spots draw empty ground): `FoliageRenderer.SetPlayerTowns`, fed from `BuildingSync` with
  `NavRuntimeBuildings.FoliageTowns`, sets `FoliageWorld.ExtraTowns` on each worker's layout and drops the laid-out zones a changed town can reach (a layout already running keeps what it started
  with). A zone a town reaches is neither read from nor saved to the layout cache (`FoliageWorld.ExtraTownsReach`: the cache key knows only the level's towns).
  **Rocks buildings stand in** ([optional fix](../optional-fixes.md#rocks-over-buildings-4311)): the same list carries each one as a `FoliageTown` with
  `BuiltOver`, which rejects only the copies at its place and is never a point's nearest town.
  A town with range 0 keeps nothing away (**Observed**: Newwworld's The Hub `18919-Newwworld.mod`, so its trees grow among the buildings, issue #522).
- **No building test** (**Verified (decompiled)**, `FUN_1406d2410`): the mesh placer rejects by slope, zone, town range, altitude and the overlay's road
  channel only (the grid test there is the overlay A byte, `FUN_1406d82d0`); nothing checks buildings, so a tree can stand in a building's yard or room.
- **Meitou** clears vegetation rooted under the floors and stairs of level buildings with interior masks, using the intact footprint even for ruins.
  Rendering and collision filter after placement or cache read, preserving other placements and resource nodes.
  **Observed** (base game, The Hub, zone 20.32): four ThinTree01 roots under the Stationhouse room and two under its entrance platform
  outside the room trigger disappear. The nearby tree at X −50891, Z 4248 stays.

## Randomness, noise and ground

**Verified** MT19937 reference sequence (5489 first3499211612); float=min+u/(2^32-1)*(max-min),
double then float; integer inclusive rejection under smallest all-ones mask. Reseed each mesh
layer using leading numeric StringId minus zone-noise transform; layers are independent.
**Verified disassembly** FUN_1406cbba0/FUN_1406cbf20/FUN_1406cc0e0 hash n=x+57z, n^=n<<13, then
(n*(n²*60493+19990303)+1376312589)&0x7fffffff. These differ from textbook multipliers.
Value1-h/2^30; smoothing sides/8,corners/16,centre/4, cosine interpolation pi3.1415927.
Grass five octaves scale=noise-scale*72, amplitudes0.5^o; remap0.5+0.5sum, cutoff/rescale,
times `brightness boost` (global DAT_141f12ce0, set per GRASS record in FUN_1406cd970), clamped to [0, DAT_141f12ce4];
blackout multiplies shifted(50007,50007) noise. **Verified (disassembly, 1.0.65 and 1.0.68)**: FUN_1406cd970 stores the GRASS float
`cap` (the 3-character name at 0x141702a70) into DAT_141f12ce4 (0x1406cda8a; 1.0.65 0x1406cd711), so while the rebuild runs coverage
reaches `cap` (Grass_Spikey01: 4); the global starts at 1.0 and nothing else writes it, so other users of the noise clamp to 1 in play.
The coverage byte is the low byte of a 64-bit truncation (`cvttss2si r13`, compared as `r13b`) of noise × 255 × dirt × altitude fade
(DAT_141683b84 = 255.0), so values past 255 wrap.

**Verified decompiled** ground129² float grid,36-unit spacing, bilinear clamped height. Slope
is height difference per36, not degrees. Overlay RGBA: R coverage,G grass spots,B dirt,A road. Channels0→R, nonzero→G;
biome list comes from blend masks.

**Overlay** (**Verified**, decompile of the FoliageSystem constructor FUN_1406d3e30, its callers and FUN_1406d2410, and the running
1.0.65 game's memory): the grass density maps and `limit to grass areas` read the `new_overlay` tile's R and G as the file has them.
The constructor's `buildOverlay` flag (byte +1) gates the rebuild: clear the zone's 128² of R and G, regenerate R from the noise above
(every GRASS of the zone's biomes, larger value kept, only the biome's own pixels when the zone has two or more, altitude fade over 300,
B>70 gives 0, A>10 skips) and stamp the meshes' grass spots into G (≤96). Zone loading (FUN_1409ffad0) passes 0; only the reload of all
active zones' foliage (FUN_140a0a1f0, from input action 900 of FUN_140788100) passes 1. Howler Maze zone (50,26) in play: flag 0, and
the live `new_overlay.6.3` R/G equal the shipped file's pixel for pixel, while the rebuilt R is sparser there.

## Mesh placement

**Verified decompiled** grass before meshes, biome/list order; layer reseed. Uniform X then Z;
limit-to-grass redraw<=21 while R+G<=149. Wrong biome ends cluster. Cluster first member centre;
count inclusive min/max, radius min/max, subsequent direction draws reversed into normalized
XZ, distance5..radius. Slope/altitude failures end cluster; out-of-zone skips.

Per member: slope → zone → town rejection (still consume later draws) → altitude → floating
Y=max(Y,100) → random scale → vertical-offset*scale → road perimeter rejection → yaw0..360 →
add if accepted. Scale and yaw are kept in 8 bits (TreeLoader3D), as in Meitou. Spawn children even
for rejected parents, recursively, then (rebuild only, see Overlay) stamp grass-spot disc into G (<=96). Slope-align rotates
up after yaw; otherwise keep-upright yaw only, or CRT random axis seeded by positional noise.
Resource rocks create/find their building after ordinary placement, only with a `collision` file ([resources](../game/buildings-production.md#resources)).
Position snap (**Verified**, decompile and disassembly): the instance's point goes through TreeLoader3D's add (`FUN_140a46970`) before
its transform: per axis, 16 bits across a page of half a zone (2304, `FUN_1406d3e30` 0x1406d4bae) from the zone's edge, then floored. The
orientation hash reads the snapped point, so a fraction just above a whole unit moves the seed: Tower of Abuse's boulder cluster at
23862.03,18520.018 snaps to 23862,18519 and turns (issue #406; unsnapped, it blocked the ramp foot the shipped tile and the game keep open).

## Grass blades

**Verified** (decompile and disassembly of 1.0.68: `FUN_1406d3e30`, `FUN_1406d0340`, GrassLoader `FUN_140a3ac30` and its page load `FUN_140a3b6b0`,
`FUN_140a41690`, density read `FUN_140a6bd10`, random table `FUN_140a447b0`/`FUN_140a44850`/`FUN_140a44b30`; constants read from the exe):
- Each zone gets a PagedGeometry and GrassLoader per visibility range (capped at FAR), bounded by the zone. A GRASS layer's density map is the
  zone's 129² of overlay R (channel 0) or G, row = Z, its map bounds the zone; it is made bilinear (`FUN_140a6b0d0` sets filter 1).
- Per page and layer: `(uint)(density × 0.005 × grass density setting × page area)` candidates. Each: x = left + width × r, then
  z = top + depth × r; slope above `max slope` skips it; `density ≤ r` rejects it; with either altitude limit set (0 = none) a height outside
  rejects it; a reject draws two more numbers. A kept blade gets scale r, then yaw 2π r.
- Density read: 0 outside [left, right) × [top, bottom); u = (float)((double)(127 × (x − left) / width − 0.5f) + 1.0), v likewise;
  i = trunc(u), j = trunc(v), 0 when either reaches 128; texels × 1/255, blended along X, then Z. The zone's edge samples half a texel in.
- Random numbers: the GrassLoader's constructor fills a 60000-float table from the mesh placer's MT19937 (`FUN_1406cb5b0`/`FUN_1406cb8e0`,
  u × 2⁻³²) seeded with `GetTickCount()`, once per zone load. Draws walk the table with a stride of 1 to 23 that changes at each wrap, shared
  by the zone's pages in load order. Blade positions therefore change every session and depend on which pages loaded first.
  **Observed**: four original sessions (vanilla, KenshiNative, two debug-output runs) on a save standing in Howler Maze, same camera, put the grass
  tufts and twig bushes in different places; the foliage meshes within 700 units there are boulders, cypresses and sage brush only
  (`meitou-tools objects 84919 -25446 700`), so every bush in that view is GRASS.

Meitou (`FoliageGrassField`) keeps the count, tests and density read, with one MT19937 per page and patch seeded from the page corner and
grass id: deterministic, so its blades cannot match any one session of the original.

## Materials, sizes and grass

FOLIAGE_LAYER/MESH/GRASS schema fields govern density/clusters, ranges, wind, scale, material mode,
road/town/altitude/slope, children and textures. Keep field semantics separate from renderer LOD.
TERRAIN mode uses biome triplanar material; emissive and double-sided leaf cutouts differ.
Grass blades use ground coverage/orientation noise, dimensions and material parameters.
Original layers/ranges/page transitions have no discovered impostor level. Mesh-radius classes
and ordinary-tree exceptions used by Meitou are engine rules, not original range facts.

Meitou layout cache hashes relevant source/placement inputs and is bypassed by --no-load-cache;
generated LOD, Hi-Z/fog culls and atlas residency live in the renderer references.

## Expression reference

  **Verified** (`FUN_1406d2410` l.146-156): a mesh with a `building type` (a resource rock) is not rejected inside the range of a town whose owner faction is the player's; every other mesh, and rocks near other towns, are. Meitou: `FoliageTown.Owned` from `FoliageWorld.PlayerTowns`, a snapshot of the player's towns taken when a world is made or loaded (`GameHost.SnapshotPlayerTowns`); a town founded or captured later changes resource-rock placement only when its zone is placed again. The layout cache key includes the owned flags and the cache is bypassed when the snapshot differs from the one it was keyed with. No placement test (needs a full zone input).
- Noise: `n = x + 57 z`; `n ^= n << 13`
- Materials: `windFactorX/Z = wind factor × 0.25`
- TERRAIN-mode meshes: `slope = min(1, 1 − normal.y)`
- TERRAIN-mode rock normals (**Observed**, 40 meshes of `foliage/rocks` and `newland/Assets/Rocks` read with `OgreMeshReader`): most
  store unindexed triangles (vertices = 3 × triangles). The `newland` rocks give every copy of a position the same normal
  (authored smooth); `formation03x`, `rockformation`, `rockformation02`, `rock_M_round`, `roborock`, `hatrock`, `rock03`,
  `AirRock01`, `AshlandRibTEST` have hard edges (a position's copies differ by 19° to 102° on average). `Barkworm_Pillar01` has zero-length
  normals.

## Not verifiable

- The 1,335 stored Iron/Copper Resource buildings sit in 10 zones, in tight groups of 2–5 within about 80 units.
  The current records cluster children 450+ units out, and give 5–23 rocks a zone where the store has 174–470.
  The stored placements therefore come from older data and cannot check the placement sequence; there are no
  saves to compare with.
- Treat the mesh placement as the decompiled rules, **not** as compared against the game.
- **Observed:** user screenshot near the Hub, 2026-10-04, supports the executable noise hash and relative JunkSat01/JunkBall01/arch layout. Exact camera position was unavailable; this is not a measured placement-parity test.
