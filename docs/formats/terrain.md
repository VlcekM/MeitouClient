# Terrain and land maps

Original-file research: TIFF tags, placement/road/town cross-checks, blend/overlay data, exe and
shipped terrain/water/sky shaders. Field tables/expressions retain evidence scopes. Engine LOD,
windows and water enhancements: [render-terrain](../render-terrain.md), [render-water](../render-water.md).

## Coordinates and height

**Verified** extent[-147456,+147456]XZ, Y up;64² zones4608, index=floor(coord/4608)+32.
Fullmap.tif is little-endian TIFF16385² uint16 BlackIsZero/uncompressed; read tags rather than
hard-code strip location. Sample(i,j)=(18i-147456,18j-147456); +X columns,+Z rows; height=raw*9800/65535.
Orientation verified by road residuals; scale by building/road/town fits and LevelFileTests.
Bilinear is our interpolation; exact original interpolation remains unknown. Downsample/window
reads stream rows/samples rather than allocating the entire537MB. Unit evidence: [pathfinding](../game/pathfinding.md).

### Holes and needles

**Observed** (the 1.0.68 fullmap.tif, read sample by sample): one patch of about 1,600 samples at 0 (a few at 1-2 on its edge) sits in
ground at 1,600-3,580 raw, about 720 units across at x 123,700 z 67,600; six patches of one or two samples at or near 0 sit beside higher
ground (four in raised ground at 1,900-2,700 raw, two on shores near 200 raw); and lone needles of 1-26 samples stand 7,800-22,200 raw above
smooth ground in the Crater (x 96,000-112,000, z 117,000-130,000), among many more spikes in rough ground there. Heightmap Fix (workshop
3426253797) lowers nine of the ten lone needles to within about 70 raw of the ground the rule below gives.

**Engine choice** (Fixes page "Holes and needles in the ground", on by default, read at start; `HeightmapRepair`, Meitou.Data): only the
install's own file is repaired, never a mod's rebind ([RE_Kenshi data entries](rekenshi-data.md); the row is then greyed and names the
mod). Holes: 4-connected patches at or below 64 raw, at most 2,000 samples, clear of the map's edge, with more than half their rim above 200
raw, relaxed to a smooth surface spanning the rim. Needles: samples more than 4,000 above their 9 x 9 median (the map's edge repeated outward),
grouped within 2 samples. The samples within 2 of any needle's tip are its flanks, and those more than 2,000 above their median are needle. A
group is lowered only when, within 8 samples of the box around its tips, every sample that is not needle lies at least 2,000 below its lowest
tip (cliff corners and blocks of high ground stay) and every sample outside the flanks lies within 300 of its own median (rock and ridges in
rough ground stay; a lone wall at most 4 samples wide counts as needle). Other needles nearby count as needle, so a line of them is lowered
whole. Each needle sample within 2 of the group's tips takes its 9 x 9 median without the needle samples. Found once per file version,
streamed, and kept in the load caches (`HeightmapRepairCache`, its rules' version in the header); the navigation and foliage cache keys stamp
the result. The 1.0.68 file gives 7 holes and 10 needles.

## Material maps

Blendinfo slot masks/quadtrees select biome layers per cell, distinct from biomemap and region
areasmap. Preserve row/axis layout, slot ordering and mask intersections across zone/window edges.
Overlay RGBA=grass/grass-spots/dirt/road; texture coordinates use world scale, not chunk-local
indices. The terrain's `overlayMap` is the `new_overlay` tile loaded by file name, as the foliage reads it in play ([foliage](foliage.md), "Overlay").
**Verified (decompiled)**: `ZoneMapOverlay` enable
(`FUN_140a11d70`) sets the texture unit's name from the tile name (`FUN_1404c0c80`); the edited image is never uploaded. Colour maps and blend/overlay maps have different scales/meanings. BIOMES loader
converts field units into shader parameters; table retains scales, heights, normals, colours,
absorbance and road/layer weights. Blend source diffuse/normal/alpha correctly, including
triplanar material modes and far-map tint. Do not infer biome/weather region from one shared map.

### Which biomes apply where (Verified)

- **`biomemap.png`**: each of its 57 colours is the `index` colour of exactly one BIOMES record (all 57 match).
- **`blendinfo.dat`**: `char[4] "KBI1"`, `int32 cells` (32), `int32 resolution` (32, see the quadtrees below;
  earlier read as cellsZ), then `cells × cells × 5`
  `uint32` slot values, row-major with the row along +Z (cell `(x, z)` at index `z × 32 + x`). A cell is
  294912 / 32 = 9216 units, 2 × 2 zones, 32 × 32 pixels of the 1024² maps. A slot value holds a biome colour in
  its low 24 bits (0 = unused); cells use 1 to 4 of the 5 slots (355, 386, 227, 56 cells).
- **Slot-mask quadtrees** after the table (byte 20,492; **Verified** by `TerrainBiomeTests` and the reader at exe
  `0x140a09d20`): `int32 nodeCount` (2048 = 2 × resolution²), then per cell (table order) a root byte. A node
  byte holds a mask of the cell's slots (bit i = slot i) in bits 0–4 and the number of set bits in bits 5–7
  (`0x21` = slot 0 only, `0x43` = slots 0 and 1). If the root's count is 1 the cell stores only that byte
  (368 cells); otherwise `nodeCount − 1` more bytes follow (656 cells). The file ends exactly after the last
  cell. The bytes form a complete quadtree in heap order: node 1 is the root (byte 0), node i's children are
  4i .. 4i+3, and the resolution² = 1024 leaves (nodes 1024 .. 2047) are the cell's 32 × 32 blend-map pixels at
  `1024 + morton(x, z)`, with x in the even bits and z in the odd bits. Every parent is the OR of its children.
  Every leaf holds exactly the cell's slots whose biome colour has weight at any pixel of its 3 × 3 neighbourhood,
  pixels of the neighbouring cells included (matched by colour) and clamped at the map's edge: it is dilated by one
  pixel, for bilinear filtering (**Verified**: recomputed this way from `blendmap.png` and the slot table, all
  671,744 leaves and the 368 single-byte roots of the base game's file come out the same). The game uses it to find the biomes a box inside one
  cell needs (a terrain page, a zone's water). It maps the box corners to leaves, walks both up until they
  meet, and takes that node's mask (`BlendInfoFile.SlotMask`). 13 single-byte cells list 2 table slots, but
  their mask and the blend map use only one.
- **`blendmap.png`** (same 1024² grid): R, G, B, A are the weights (0–255) of slots 0–3 of the pixel's cell and
  the remainder `255 − (R + G + B + A)` is the weight of slot 4. The largest weight names the biome
  `biomemap.png` shows at that pixel on all 1,048,576 pixels; the channel sums are 240–255, or 0 where slot 4
  alone applies (67,292 pixels). Tested in `TerrainBiomeTests.Base_game_slot_masks_and_channels_describe_the_blend_map`.
  Weights are mostly 0 or 255: biome borders are hard, 288 units wide (Observed, debug view).

## LOD, water and sun

Original terrain LOD/chunk/detail settings are not Meitou CDLOD. Preserve game settings research,
while renderer documents own screen-error/morph/streaming policy. Legacy data/land tiles are a
separate layout, not current fullmap indexing.

**Verified** water rootY100; biome material/scum/normal/turbulence/scale rules in tables. Original
water is flat and reflection/opacity/glitter/shader depth rules are separate from Meitou FFT/surf.
**Verified** (shipped `forward/water.hlsl`, `water.material`): the alpha's depth is the G-buffer distance at the pixel
(`depthMap` = compositor `global_gbuffer` 2, `length(world - camera) / farClip`) minus the fragment's own distance: the
distance through the water to whatever is behind it, objects included; then `a *= saturate(depth * invOpacity)` (by Fresnel) and `saturate(depth / 2)`.
**Observed** flowmap RG fails channel directions; B is scum input. RiverFlowBake is an engine
height-derived alternative, not a decoded meaning of the source RG. Shore/rain/wetness unknowns
stay explicit. Sun trajectory derives latitude/sunrise/sunset and sky controller; [sky](sky.md),
[lighting](lighting.md), [weather](weather.md) own shared atmospheric/time inputs.

### World coordinates

| Fact | Value | Status |
| --- | --- | --- |
| World extent | X and Z in [-147456, +147456], 294912 units per side, centred on the origin | **Verified** (below) |
| Zone grid | 64 × 64 zones of 4608 units; zone index = `floor(coord / 4608) + 32` on each axis | **Verified**: all 11,714 placed buildings lie in the zone of the file that places them (`LevelFileTests.Base_game_world_placements_are_consistent`), and all 224 towns whose state lists zones list the zone their position falls in |
| Heightmap | 16385 × 16385 samples, 18 units apart (256 per zone, plus the far edge) | **Verified**: file size and tags, and heights below |
| Height scale | `height = raw × 9800 / 65535`; raw 0 = height 0 | **Verified** (below) |
| Unit size | If 1 unit = 1 dm, the world is 29.5 km across (870 km², the size usually quoted by players); 1 cm would make it 2.9 km | **Unknown**; decimetres fit best (**Observed**: `human_left_arm.mesh` is 6.5 units long, 65 cm at 1 dm) |

### Other maps in `data/newland/land/`

| File | Size | What it is |
| --- | --- | --- |
| `biomemap.png` | 1024², RGBA | Biome regions as flat colours, one BIOMES `index` colour per pixel (288 units). Same orientation as the heightmap (**Verified**, below) |
| `blendmap.png` | 1024², RGBA | Per-pixel weights of the biomes listed in `blendinfo.dat` (**Verified**, below) |
| `areasmap.tga` | 256², 24-bit uncompressed (18-byte header + 196,608) | BIOME_GROUP colour per zone: 4 × 4 pixels per zone over the whole world, no flip (**Verified**, [weather.md](weather.md#scheduling-rules)). Same size as `data/land/areasmap.tga` |
| `blendinfo.dat` | 1,364,352 | Magic `KBI1`: the biomes of each 2 × 2-zone cell, then a quadtree of slot masks per cell (**Verified**, below) |
| `fogfeatures.dat`, `features.dat` | | See [zones.md](zones.md#placement-files-and-assembly) |
| `overlaymaps/colour.X.Y.png` | 64 files, 2048² each, X, Y = 0..7 | 8 × 8 tiles = 16384² ground tint, 18 units per pixel (below) |
| `overlaymaps/new_overlay.X.Y.png` | 64 files, 1024² each | 8 × 8 tiles = 8192² layer map (grass, dirt, road), 36 units per pixel (below) |
| `overlaymaps/` others | | `biomemap.png`, `ambientmap.png`, `flowmap.png`, `watercolourmap.png`, `distant.png`, `debug.png`, `prosp.tga`, and tool leftovers `DevIL.dll`, `joiner.exe` |
| `textures/` | 364 `.dds` | Terrain layer textures (`*_DIF`, `*_NML`), named by BIOMES records |
| `navtiles/` | 3,995 `tileX.Y.hkt` + `seeds.def` | Havok navmesh tiles (see overview) |

### BIOMES fields and shader parameters (Verified, kenshi_x64.exe)

| Shader constant | From | Notes |
| --- | --- | --- |
| `scalesA` | `tiling X/Y 1`, `tiling X/Y 2` | slope, cliff |
| `scalesB` | `tiling X/Y 0`, `tiling X/Y grass` | base, grass |
| `scalesC` | `tiling X/Y dirt`, `tiling X/Y road` | dirt, road |
| `slopeMin`, `slopeMax`, `slopeBlend` | `slope min/max/fade` `1`, `2`, `3`, `grass`, each **× 0.01** | compared with `1 − normal.y`, so `19` means 0.19 (about 36°), not 19° as fcs.def says; `... 3` is not in fcs.def |
| `overlayMult` | `overlay mult vertical`, `grass`, `dirt`, `road` | |
| `textureFade` | `ground colour` (RGB), `1 / fade distance` | |
| `absorbance[2]` | `absorbance 0`, `1`, `2`, `grass`, then `dirt`, `road` | rain wetness |
| `brightnessFix` | `brightness fix` per blended biome | 0 becomes 1 |
| `distortion0`, `distortion1` | per biome `1 / distort wavelength` (0 if ≤ 0), `distort amplitude × 0.01` | two biomes per vector |

### Material parameters (Verified, the per-biome material builder)

| Shader parameter | From BIOMES fields |
| --- | --- |
| `scale` | (`water scale X`, `water scale Y`, `scum scale X`, `scum scale Y`) / 5000 |
| `invStrength` | 1 / max(`water strength`, 0.0001) |
| `invOpacity` | 1 / max(`water visibility` × 10, 1) |
| `gloss`, `glow` | `water gloss`, `water glow` |
| `distortion` | (`water distortion`, `scum distortion` / ((scum X + scum Y) / 2)) |
| textures | `water normal`, `texture scum`, `texture scum normal`, `turbulence map` |

## Expression reference

- World coordinates: `height = raw × 9800 / 65535`; `zone = floor(x / S) + 32`
- Layer model: `slope = 1 − normal.y`; a slope range's weight = `smoothstep(min − fade, min, slope) × smoothstep(max + fade, max, slope)`, so it is half drawn at `min − fade / 2`; the
  layers lie over each other in the order base, grass, slope, dirt, road, cliff; `uv = p.xz / 5000 × tiling`; `v = 1 − p.y / 5000`; `binormal = normalize(n × (−1, 0, 0))`; `tangent = binormal × n`
- Placement: `waterHeightRel = waterHeight − origin.y`
- Sun path: `a = phase × π`
- Atmosphere: `pFogParams = (D, 0.06 D, min(D, 0.6 D), 0)`

## Evidence index

Evidence scopes below apply only to their named sources/checks.

- Which biomes apply where (Verified)
- BIOMES fields and shader parameters (Verified, kenshi_x64.exe)
- Layer model (Observed, terrainfp4.hlsl)
- Why some sea areas in the north-east have other tones (Observed)
- Placement (Verified, kenshi_x64.exe)
- Material parameters (Verified, the per-biome material builder)
- Shading (Observed, water.hlsl)
- Sun path (Verified, kenshi_x64.exe sky controller and the CONSTANTS record)
- Atmosphere (Verified constants, Observed shader)
- Legacy terrain: `data/land/` (Observed)
