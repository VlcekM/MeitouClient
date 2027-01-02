# Object rendering

`WorldObjects`, `WorldObjectLayout`, `WorldObjectRenderer`, `ObjectStreamer`, `ObjectMeshCache`,
`BuildingLodMesh`, `BuildingLodShaders`, `ObjectRanges`. Placement rules: [zones](formats/zones.md);
materials: [runtime-materials](formats/runtime-materials.md); geometry: [Ogre mesh](formats/ogre-mesh.md).

## Assembly, LOD and streaming

Resolve building/part/feature instances from merged records, seeded part choice and placement
transforms. Preserve interior/exterior, materials, destroyed states, doors, offsets and scale.
**Part choice** (`FUN_140848950`, **Verified**; `WorldObjectLayout.ChooseParts`): a `parts` entry of group 0 is kept without a draw at chance 0 or 100, else when the int roll `FUN_1409b3b40(0, 100)` (0..100, 101 values; its scale is max - min + 1) is at most its chance. Non-zero groups sit in a std::map keyed by group and are visited in ascending key order after group 0; each draws exactly one float (`FUN_1409b1c80(0, total)`), the total adding every entry's chance with 0 counted as 100, missing targets included; the entries are walked in list order, an entry whose chance as written is below the roll takes it off and the walk goes on, else it is taken (a missing target yields no part); a roll past the sum takes nothing. The walk does not count 0 as 100 (**Verified**, disassembly of `kenshi_x64.exe` 1.0.68: the sum turns 0 into 100 with a `cmove` at `0x140848f5d`, the roll at `0x140849343` is `(0, the group node's sum)`, and the walk compares and subtracts the raw val1), so a chance-0 entry is taken only on a roll of exactly 0 and its 100 in the total is a share that takes nothing. No list in the base game's data has a chance-0 entry in a non-zero group; Lively Bars (workshop 2784991207) does: its Bar Stools list chair1 50, a floor mesh 0 and chair2 50 in group 1, so by this walk a quarter get each chair, half none and the floor mesh practically never (#2981; not checked in the running original). The 'Unable to find key in unordered_map' strings in that function belong to other record maps.
**Part nodes** (**Verified**, decompile): each part's node gets `offset × scale` and `setScale(scale)` (`FUN_14055e150`) as a child scene node, so it inherits its parent's scale. A `parts` child hangs under its parent part's node (`FUN_1405607f0`), but the children of an `interior` part hang under the building's node (`FUN_1405609e0` recurses with no parent). Issue #583: the Swamp House (scale 0.72) has its interior floor `RebelE_INTFLOOR.mesh` under the interior part; scaled twice, it sank under the black backing `RebelE_Black_Lower.mesh`.
Workers prepare resident mesh/texture content; render thread publishes GPU objects. Shared meshes
and per-instance state have separate lifetimes. A resident mesh can change finest LOD: refresh
all draw/ray-geometry references before retiring replaced buffers.

Mesh vertex buffers use `GpuVertex` layouts, packed at upload from the CPU's 84-byte `Vertex`: objects, foliage, debris and impostor
bakes 44 bytes (normal and tangent snorm16, colour half), characters 64 (colour stays float: its X carries the morph slot bits).
Object-layout buffers (`BuildingLodMesh`, `FoliageRenderer`, `DebrisRenderer`, `ImpostorPreview`, `ImpostorBaker`) allocate one trailing 44-byte
slack vertex (`GpuVertex.ObjectBufferSize`, excluded from ray-tracing vertex counts by `GpuVertex.ObjectVertexCount`, matching `CharacterContent`
and `TracedCharacters`), because each attribute binds at its own offset and AMD drivers read vertex N - 1 of an exact-sized buffer as zeros (#168, #197, #1911).
**Verified** (viewer, The Hub, two cameras): renders differ from the float layout less than two float-layout runs differ from each
other; resident object meshes 174 → 98 MB.

Switch `weld` (Meitou): objects, foliage, characters and debris weld their meshes as they load (`OgreMeshWeld`): vertices equal in
everything but the tangent frame (same handedness, bone assignments and pose offsets) become one with the normalized sum of their
tangents; indices, generated LOD levels, bone assignments and poses are renumbered. Faithful keeps the files' vertices. Read at
decode, so a change applies to meshes loaded after it; LOD caches key on it (`MeshWeld.CacheVariant`). **Verified** (viewer, The
Hub, TAA off): Faithful matches the build without the switch within run-to-run noise; Meitou changes buildings by 0.06/255 mean,
object meshes 98 → 50 MB. About 115 ns per vertex on the decode thread.

Faithful uses researched object/part distances; Meitou `reach` extends size-aware ranges and
distant landmarks/towns. With `reach` off landmarks stop at the object distance whatever the landmark slider was left at
(`WorldObjectRenderer.MeitouReach`). The Ashland Skylink, a landmark seen from half the map, has a switch of its own (`WorldFrame.SkylinkSlider`,
on by default): off, or with landmarks drawn no farther than other objects, it is drawn and traced only within the Faithful object distance of its
foot (engine choice). Distant town stand-ins fade separately from real parts. Source/manual
and generated levels use projected demand with stable transitions. Do not treat a shorter part
range as an accidental renderer limit: it can be original fidelity. Visibility/depth/shadow/
reflection and streaming residency need consistent bounds.

Part distance, **Verified** (decompile `FUN_140558b40`, constants read from the exe): a part still at the `objects view range` whose
entity's local box radius (`MovableObject::getLocalAabb().getRadius()`, half the mesh box's diagonal, unscaled) is above 100 gets the
largest float as rendering distance; `ObjectRanges.PartRenderingDistance` with `ObjectMeshCache`'s radius is the same measure.

**Part distance exemptions** (**Verified**, original decompile `FUN_14055f6e0`): the ordinary `objects view range` assignment runs only
when the building has no interior object (`Building +0x1f0 == 0`, i.e. empty `interior` list), is not a `WallBuilding` (`FUN_14057cc70`
creates one for `links together` after checking `is wall gate`; its virtual +0x2c8 returns itself, `FUN_140592760`), and is not a generator
(function 5); turrets (function 12) still get half `objects view range`. All parts of interior buildings and walls therefore bypass the
small-part cutoff, independently of `link type`, mesh size or LOD. **Observed**, clean meshes: `Wall3.mesh` has a local AABB radius of
182.78, `Wall3_Section01.mesh` 93.17, and `Storm_House_01_Exterior_ROOF.mesh` 83.03 (while the Storm House's base and walls exceed 100).
Applying only the size exemption clipped short walls while retaining full sections (#667) and dithered/dropped Storm House roofs from 2700
to 3000 units. Meitou uses the owner's `interior` list and wall flags for these exemptions; the whole-object reach still applies.

**Part distance with a raised slider** (Meitou `reach`, engine choice): the original's `objects view range` is a slider (1000 to 8000, default 3000);
Meitou has the object draw distance alone. Small parts reach `3000 * max(1, object distance / 20000)`, 20000 being the slider's start value
(`WorldObjectRenderer.PartReach`), so up to the start value nothing changes, the Ultra preset (40000) reaches 6000 and Faithful keeps 3000. `ObjectStreamer.SetPartReach` works the
instances' limits out again only when the reach changes.

Stand-in colour, **Verified** (mesh probe): a building's `distant mesh` carries its look in vertex colours alone, which need not match the
building (`hivehut-distant.mesh`: 13 triangles, mean colour 0.58 0.56 0.37, khaki, for the purple-brown Hive Commune Hut). The water
reflection draws real parts to its own shorter reach (`ReflectionPass.ObjectDistance`, 2000) but starts stand-ins and distant towns where
the scene does (`WorldObjectRenderer.StandInDistance`), so a hut the scene still shows as built never mirrors as its stand-in (#668);
between the two reaches a building mirrors nothing.

Generated object levels (`ObjectLodGen`, `MeshSimplifier.Chain` with the texture guard): a collapse re-points a corner at a vertex
of the new point, so the texture coordinate jumps unless that vertex is chosen by the triangle's own mapping. A guard that only
compared the jump with the part's mean UV density let tiled decks (Shield Bridge, tread squares) pick another UV island, showing
planks and diagonal patches from about 700 units. Now a corner takes the vertex whose UV best matches the triangle's mapping
extended to the new position, and the collapse is refused when none is within 0.01 UV. **Verified** (Shield Bridge at 34816,-112031,
offscreen at distance 700: the deck matches a build without generated levels). Cost: such meshes keep about half their triangles at most.
The simplifier also refuses collapses that crush a surviving triangle to zero area or break the manifold link condition (every common
neighbour of the edge's points must share a live triangle with that edge); `ObjectLodGen` passes `MinBoundaryCos = 0.99` (~8 degrees) so open
borders only collapse along nearly collinear edges and keep corners, rims and doorway borders pinned. `ObjectLodGen` (`Version` 6;
`FoliageLodBuilder.Version` 4) leaves meshes under `MinTriangles` 1500 un-simplified (modular shells such as `Storm-House_04_Exterior_BASE.mesh`,
595 triangles), caps generated levels at `MaxRelativeError` 0.03 and `MaxNormalAngle` 0.7 rad (reachable under `TwoSided = true`, where
dot-magnitude angles stay in 0..pi/2; before, 3.2 rad never triggered and 0.25 relative error accepted multi-unit tears), selects by
`Tolerance` 0.5 px (`TriPixels` 1, `Multiple` 1.5), and keys cached plans by pixel scale so resolution changes do not keep old distances.
**Observed** (desert outpost round target -11034, 318, 22005 with Storm-Houses, L-Houses, Watchtowers, a Snailhouse and Outpost walls, 1080p and
4K at zoom 1100 and 2200, plus The Hub `--view hub`): modular shells and `Wall3.mesh` keep intact seams (`aa0` static pixel diff max 0),
compared with 467 of 970 prior v5 object LODs across decoded game meshes over 1.0 unit and 580 over 0.8 rad (`Storm-House_04_Exterior_BASE.mesh`
1.384, `Wall3.mesh` 12.355, `Outpost_PRISON_AWNINGS.mesh` 114.681).
The levels are kept in memory and on disk by the mesh file's content alone (`ObjectLodGen.Load`), so a mesh a code mod writes again under
another name uses the levels already made; its first build runs on a streaming thread. **Observed** (17 cave pieces of the Excavation mod,
4,000 to 142,000 triangles, i5-9400F, one thread): 4.2 s for all, of which `MeshSimplifier.Chain` 2.0 s; without the triangle blocks of
`FoliageLodBuilder.Farthest` and with every step measured, 24.4 s for the same levels.

**A file's own levels under an "Object LOD distance x" below 1** (Low, Medium and Potato; `ObjectLodGen.Bias` above 1): Kenshi's reduced
levels are made for the distance the file gives and some lose whole pieces. **Verified** (the mesh files, `FoliageLodBuilder.Measure`):
`BENCH Robot Limbs.mesh` (Skeleton Limb Bench, 9370 triangles, radius 40) strays by 3.9 units at its 500 level (2798 triangles) and by 5.0 at its
1000 level (938), the hanging limbs gone; of 1027 building and land meshes with file levels and no generated ones 503 stray by over 2 pixels (1080p)
at a quarter of their distance. So a file level comes nearer than the file says only where it strays by at most `FileTolerance` (2) pixels per
unit of bias (`LodCurve.Near`, an engine choice), and never later than the file says. At a slider of 1 and above nothing changes. The deviations are
measured on a streaming thread when a mesh first loads under a bias above 1 and kept beside the generated levels (`.stray` files, by the mesh
file's content); a mesh loaded before the slider went below 1 is measured once it did (`ObjectMeshCache.Rebalance`), two at a time. The pixels are
those of an instance of scale 1. **Verified** (the levels picked for all 1262 of these meshes, one of each at the same distance, 1080p, a slider of
0.25): under 1.5 % more triangles out to 2000 units, 6 % at 3000, 5 % at 4000.

## Arrival prefetch

During a character flight or squad tour hop ([viewer.md](viewer.md#squad-tour)) the host sets `WorldFrame` `Ahead` to the landing
view's eye from the tap on. Object zones are laid out and kept by the nearer of the eye and that point (`ObjectStreamer.Near`), and what
is loaded near either stays. New object work (mesh requests, a resolving instance's LOD level and first texture need, mark-pass texture needs
and mesh LOD remakes) counts only that point and the kept points (`ObjectStreamer.LoadNear`): the flight path draws what is already
loaded and stand-ins, and asks for nothing finer. The mark pass's camera-speed margin is 0 during a flight and after any camera move of
more than 10000 units between passes (a cut), else a flight asked everything near the path, or round the landing, for full detail.
Terrain biome textures gather cells round both. Foliage zones within the near reach of
that point are laid out and kept as well. The load order puts the arrival first: zone layouts, mesh decodes, instance resolves, terrain
biome pairs and foliage layouts rank by distance from the arrival, and what is only near the eye (the flight path) ranks after all of it
(`ObjectStreamer.Rank`). Object textures the arrival view uses are touched first and decode ahead of the other streaming work
(`WorldTextureCache.Urgent`, `BackgroundWork.RunUrgent`). The terrain height window and the grass pages still follow only the eye.
The simulation focus moves to the landing character at once, so its towns populate during the flight. On budgets up to 4, 6 and 8 GiB the world keeps at most zero, one and two other areas respectively.

## Arriving buildings

**Verified** (decompile): a building part's entity is made through the resource loader with its mesh loading in the background
(`FUN_140449e60`, called from the part builder `FUN_14055e150`), hidden at once (`setVisible(false)`), and the building's count of loading
parts (+0x230) goes up. The loader (`FUN_14044bf40`, each update) initialises up to 20 entities whose mesh is in and calls their callback; a
part's (`FUN_140558b40`) counts it down, shows the part and sets its material (`Entity::setMaterial` → `SubEntity::setMaterial` →
`Material::load(false)` → `Technique::_load` → `Pass::_load` → `TextureUnitState::_load`, OgreMain): the textures load on the main thread before
the part is ever drawn. At 0 the building is marked loaded (+0x234) and its virtual +0x490 runs (`FUN_140559320`, navmesh/link upkeep). Each
part shows when its own mesh is in; furniture, items and characters are separate objects with no wait on the building.

Meitou (`LoadingBuildings`, `WorldObjectRenderer.Arriving`): an instance is not drawn (nor in shadows or the rays) until its textures are
resident or known missing, as the game's part never shows untextured. Engine choice: a building with a part in range still waiting for its mesh
or textures is held whole, with its layout's furniture, the items and contained buildings in its hull, the characters standing in it (not the
player's, `InteriorView.HideInArriving`) and its interior mask (`MaskUsed`, which cut the ground to an untextured hole). Meitou's streaming
orders meshes by distance and loads textures apart, so without this a town's small pieces and NPCs stood for seconds in the dark over bare,
cut-away ground before the walls. A building once shown is not held again while a shell of it (a part with no draw distance of its own) is
drawable (`LoadingBuildings.Stands`): its small parts lose their meshes past their draw distance (after 60 s, 2 s when video memory is short) and
load again on the way back, and each comes in by itself. Held whole for them, a house already on screen went and faded in again each time the
camera came closer. **Observed** (new game, Stack's bar, tp from Spring, interior view held): before, NPCs, mugs, furniture and a
grey hole for ~3 s; after, nothing of the bar until it appears whole. What hangs on a building apart from its parts (the Christmas lights on its
roof's rim, `ChristmasScene.Roofs`) asks `BuildingShown`, not whether its volume is loaded: that comes with the zone's layout, so the strings hung
in the air where the house was still to come (**Observed**, The Hub).

## Fade in

Engine choice (the original shows a streamed object at once). In the game an object fades in over 0.5 s (`WorldObjectRenderer.AppearFade`,
`InteractiveAppearFade`) from the moment it is drawable (`ObjectStreamer.Instance.Appeared`: its mesh resolved, or its textures came in); a
building held back until its last part was in ([Arriving buildings](#arriving-buildings)) counts from its release, with what stands in it. The
weight (`AppearWeight`, a smoothstep) multiplies the range edge's dither weight in `DrawReal`, so the colour pass, the prepass and the cascades
(which cast from half) take it. A mesh remade at other levels comes back within 300 ms (`RemadeWithin`) and does not fade again. A building's
mask does not cut the ground while its shell fades in (`BuildingFadingIn`): the hole would show through the half-drawn floor. The offscreen
pictures have no fade (they wait for what streams in and must repeat). The traced sun takes the same weight:
[render-shadows](render-shadows.md#traced-sun). **Observed** (a hidden session, a new game, a shack placed on open ground at 16:00 with the
traced sun and DLSS at full resolution, the fade stretched to 3.5 s to capture it): the walls and the ground shadow rise together, no hole in
the ground.

## Shared texture images

The object, foliage and character texture caches share images (`TextureShare`, per GPU context): a file one cache holds at the current quality
level is taken by another instead of loaded when it drops no more top levels than that cache's mip streaming would, and two loads of the same file
and levels that land together keep one. An image goes with its last user; each cache still counts its bytes. **Observed** (VRAM dump, 2026-11-01):
about 150 MB of the same files were resident twice before this.
Debris (severed limbs, bolts) takes its textures from the character cache rather than loading its own copies (~30 MB of skins were held twice, VRAM dump 2026-11-01).

The sharing caches compare their combined resident bytes against a high-water mark capped at 40% of the guard's budget.
Above it, textures unused for 8 s are unloaded, least recently used first, until the total is under three quarters of the mark. Below it,
a texture is unloaded after 20 s unused. The mark is three quarters while `VramGuard` is under pressure or clamps the ranges ([engine](engine.md)).
Under pressure a texture unused for 2 s is unloaded too (`GuardIdleSeconds`). After a gap of over 1 s between two pumps (`HitchMs`: a hitch, a GC
pause) the trim waits a second, so what is drawn is marked used again before anything is judged idle (#1439: frames of up to 2.4 s).

**Observed** (`WorldTextureCache`, `VramGuard`): a worker reads headers first. The guard reserves the selected [DDS](formats/dds.md)
mips or the generated RGBA8 chain across all sharing caches until allocation. The payload excludes driver padding. Arrival priority carries
through to the decode. Reusing an image needs no reservation.

Mip streaming holds back 1.5 levels by default, with a 512-texel minimum top side. On budgets up to 8 GiB or with the guard active, the margin is
one level and the minimum is 256 texels. Pressure permits up to 16 coarsenings in flight after 0.5 seconds and pauses new sharpening allocations.
**Observed** (`MipGovernor`): each cache first sharpens textures seen by GPU feedback or requested at full quality, largest mip deficit first.
If the target cannot fit under the [guard](engine.md), it tries progressively smaller upgrades while still drawing the old image.

**GPU mip feedback and the pre-warm cone**:
- Coarsening drops top levels GPU-to-GPU (`IGpuCommandList.CopyTextureMips`, `WorldTextureCache.TryCoarsenGpu`), with a worker reload only
  when a texture can't be copied on the GPU.
- Feedback (`TextureFeedback`, on devices with fragment stores and atomics): the main view's object and foliage colour passes raise each
  bindless slot's UV footprint demand with `atomicMax` (16 KiB, set 2 binding 0) on 1 pixel in 256, jittered so 16 frames cover a 4×4 grid;
  it is read back without blocking (`FeedbackReadback`) and kept as a 2 to 4 s peak (`FeedbackPeak`). After those 16 frames it is recorded
  at ~16 Hz (every 60 ms) and the other frames run the plain shaders. Solid feedback shaders keep early depth (`layout(early_fragment_tests)`).
  Only the view that samples binds a feedback program: the reflection and every other view run the plain shaders too. A fragment program
  that stores to a buffer is depth-tested after it ran unless it forces the early tests, which one with a `discard` cannot.
  **Observed** (2026-12-16, Apple M6, Metal, `shark-flyby` High): the foliage cut-out colour program with the feedback store, bound in
  every view and frame, cost 6.3 ms of GPU time a frame (median 26.7 against 20.4 ms) for the same video memory (median 3580 and 3600 MB).
- With feedback `MipGovernor` refines when the effective level falls under 0.35 and coarsens at 1.65 or more. A texture off screen but inside
  the pre-warm cone (`PrewarmCone`: 201° round the view's horizontal forward, plus 8 m all round; rescanned at once on a turn past 5°) drops
  no more than `MipStreaming.SpinSafeDrop` (0.75-level margin, 128-texel floor), so a turn shows no coarse level; one behind it, in a closed
  interior or on impostor-only foliage drops to 128 texels and is refined off screen before it comes into view. Under `VramGuard` pressure
  every unseen texture drops at once.
- **Observed** (RTX 4090, 2560×1440, The Hub, Sho-Battai, Squin): 1.00 to 1.22 GB less video memory (27 to 29 %; 2.26 GB with an 8K terrain
  pack), no measurable GPU cost, pictures unchanged (mean difference ≤ 0.004/255). Metal has the same path, untested.

Under `VramGuard` pressure a texture used in a draw may still load *lean*: top side at most 256 when the mip chain permits it
(`WorldTextureCache.LeanSize`), when it fits into the free slots our blocks have for images of that size, or while the driver's figure less the
room in those slots stays under 94.5% of the budget (`AllowsLean`; the room in the blocks of buffers and render targets does not count, no
streamed texture goes there). It is refined once the pressure ends (when that is: [engine](engine.md)). Without it a building's part never counts as loaded, so the whole
building stays out of the picture ([Arriving buildings](#arriving-buildings)), and gear is drawn white. Before lean loading, a 6 GB laptop
(3.5 GB budget, never back under 80%) drew characters with no texture at all (**Observed**, issue #135 log).
Zones within 3000 of the camera (`VramGuard.NearReach`) are still laid out and their object meshes decoded under pressure, also while the held use (less
the room free in our blocks) stays under 94.5% and the driver's figure under the budget (`StreamsNear`, [foliage](render-foliage.md), #1440); farther ones wait for the pressure to end. Before this, a 4 GB laptop (3.4 GB budget, never back under 80%) never loaded the town the
start put it in (**Observed**, issue #336 log).
With the driver's figure past the budget, once it has stopped falling for 4 s, the held use alone decides (`LoadsNear`): the near zones are
still laid out (a layout takes no video memory), and a decoded mesh is kept only when all its buffers fit into the blocks held already
(`ObjectMeshCache.ReserveHeld`, `FitsHeld`), so it takes nothing from the driver; one without room asks again after a second. The
vegetation does the same ([foliage](render-foliage.md)). While the figure falls the place left behind is still going, and loading into its
blocks would keep them from the driver (`VramGuard.NoteOver`). **Observed** (GTX 1660, a 1500 MB budget, The Hub
reached from a far base): the driver's figure settles at 107 to 111% with 60 to 88 MB free in the blocks of buffers, which no eviction brings
under 100%; before, only the town's wall was there after two minutes, now all its buildings and the plants round it are, their meshes in 25 MB of
the blocks held before the jump. Their small textures may still take a block of 16 MB for a size that has none (`AllowsLean`).
An allocation the driver refuses is retried after the spare blocks are freed, then (render thread only) after the submitted frames are waited for,
their deferred frees run and the empty blocks are given back (`GpuAllocator.Reclaim`). A refusal that survives puts the guard into pressure.
The post targets of a resize can't use that path (the old ones are released in the same frame), so when they can't be made the frame draws no world
and the next frame tries again (`PostProcess.Unallocated`). Before this, a 3840 → 1920 resize at 96% of a 3.5 GB budget crashed (**Observed**, #135 log).

## Kept points

Advanced "Keep textures at characters" (default on, `UserConfig.KeepTexturesAtCharacters`): the host sets `WorldFrame` `Kept` to
the drawn position of every squad bar member each frame; its sub-option "Keep textures at all squads" (default off, shown only while the
main one is on, `KeepTexturesAtAllSquads`) takes every player squad's members instead. `ObjectStreamer.Near` / zone layout count the nearest of eye, `Ahead` and `Kept`,
so object meshes and texture mips stay loaded round each character (a resolving instance's first texture need is measured the same way, else
its textures load coarse for the far eye and wait for refines). Detail (texture mips, mesh levels) counts a kept point from at least the camera's
distance to its target (`KeptViewDistance`), the view a jump there would have; residency counts from the point itself. **Observed** (VRAM dump
2026-11-01, squad member at a town gate): 189 MB of object textures at need 0. Terrain biome pairs gather cells round each (ranked after the
eye's); a pair within its near range of a point, measured from the point, takes a full-size near slot while the eye's leave one free.
Foliage zones within the near reach of a point are laid out and kept, ranked after the eye's, and their meshes and textures stay resident
(texture needs from at least `KeptViewDistance`); their waiting layouts do not hold up the loading screen. `Kept` ranks after the eye in the load order. The colour, overlay and fine height windows keep
standby copies round far points ([render-terrain.md](render-terrain.md#geometry-and-material) "Standby windows"). Grass pages are made round the points too,
after the eye's, sharing the one store: while an eye page waits for room, the kept page farthest from its point is freed (one a frame). The ground
relief needs nothing more (its heights come with the biome pairs' far tier). Built characters within `KeptReach` of a point but beyond the
eye's reach offer their textures from the point (at least `KeptViewDistance`) each budget pass; before, nothing read them and the 20 s idle
limit unloaded them whatever the mark. **Areas** (`WorldFrame` `Areas`): 1 + the merged points, held at its highest for 30 s. The shared texture
mark and the mesh mark are that many times larger, their shares of the memory budget at most 0.5 and 0.2 (`MaxAreaShare`; together under the budget), so the
character texture `Pivot` also comes in later; the grass store, standby counts and terrain near slots scale too (render-foliage.md, render-terrain.md).
Costs video memory
(the VRAM guard still applies). `WorldFrame` merges the points first (`ObjectStreamer.MergeKept`): one within 500 units of the eye or of an
earlier point is dropped, so a squad standing together is one point. Every distance test walks the kept points, and `ObjectStreamer.Scan`
tests each unresolved instance every frame. Out-of-range instances (stand-ins and unknown part distances included) are therefore parked per
zone and come back by one zone test against the current ranges. **Observed** (offscreen bench at Fog Islands, Release, 16.5k instances of which
2.4k resolved): upd-objects 3.1 ms → 0.17 ms with 10 points together, 9.3 ms → 2.0 ms with 30 points 600 units apart. The same instances and meshes resolve.

## Batching and depth

Batch compatible mesh/material/state instances; sort colour batches near-first when enabled.
Building parts cull back faces ("Back faces" below; **Observed** by a mesh probe too: Tower of Abuse's level-1 inner wall faces inward, so from outside its near side is not seen). Other open meshes are double-sided. A cut-out clips on the normal map's alpha whether or not the mesh has tangents (**Verified**: installed `objects.hlsl` runs `clip(normalTex.a - threshold)` under `TRANSPARENCY` alone, and `shadowcaster.hlsl` clips under `ALPHA` with no tangent condition either; the vertex declarations of `Carpet_RustyRug.mesh` and `Carpet_Fancy Rug.mesh` hold no tangents. **Observed** in the decoded normal maps: the mask cuts the Rusty Rug's holes and ends and the Fancy Rug's fringes and black margin), so Meitou loads and samples that map for its alpha, in colour and shadows, and leaves the lighting to check for tangents. Floor view: a part is drawn when its floor (clamped to 3 in the original) is at most the building's viewed floor, 4 (all) for a building not in the view (**Observed**, decompile `FUN_14092add0`, the clamp in `FUN_14055f6e0`; Meitou clamps parts to each building's own standable floor range, at least 0..3, and keeps unwalkable roofs one floor above the top walkable storey on buildings taller than 3 so the roof hides when viewing the top floor). Fade uses per-instance dither lo/hi windows; solid,
fading and distant-town batches have different coverage needs. `EarlyDepth.Enabled` selects
opaque, discard-free colour only for no-cutout/non-fading parts. Draw solids first; retain
cutout/dither shaders for other batches. Cache native state per program so solid/fading variants
do not evict one another. Depth/caster coverage must remain compatible with colour.

### Back faces

**Verified (decompiled, exe 1.0.68)**: `FUN_140841a50` (the material builder) is the only code that disables culling for these materials: with flag 0x10 it sets the pass to no hardware and no software culling (`Pass::setCullingMode` and `setManualCullingMode`, mode none); without it nothing touches the cull mode. `FUN_14057a920` sets 0x10 only for `material type` 2 (FOLIAGE), nothing else in the building-part path does (no per-mesh, per-record or alpha rule; INTERIOR 0x100 and CLIP_INTERIOR 0x200 do not affect culling). The `StaticObject` script (`data/materials/deferred/objects.material`) has no `cull_hardware` (Ogre default, clockwise) and names `standardShadowCaster` (`common/shadows.material`, `cull_hardware clockwise`); the shadow-variant builder `FUN_140840da0` does not test 0x10, so casters are culled too. So the game culls the back faces of every building part whose material is not FOLIAGE. Meitou culls them for building parts and `interior` parts in colour (`Batch.BackCull`, a double-sided material excepted); its shadow passes cast building parts with both sides by default (`WorldObjectRenderer.CastersBothSides`, docs/render-shadows.md), an engine choice. **Observed** (Ancient Lab with the Forgotten Buildings ceilings, `building floor` 0..2 parts without the `interior` list): drawn double-sided, the ceiling of the viewed floor covered it from above as a black disk; culled, it vanishes seen from above as in the game. Before this, only `interior` list parts were culled.

### Precision

The objects' vertex stage projects each vertex relative to the eye: `mat3(instance) × vertex + (instance origin − eye)`, with a
view-projection that has no translation (the scene's `RelativeRotation × jittered`, as the characters', [character-renderer.md](character-renderer.md#precision);
shadow cascades and the reflection take translation(eye) × theirs). The world position at tens of thousands of units steps by 0.004, and in a
whole-world transform the layers of one mesh a hair apart can fight for depth; the origin less the eye is one exact subtraction per instance.
Shading still uses the absolute world position. **Observed** (The Hub, offscreen, three views): the picture within 0.15/255 mean of the
whole-world transform.

## See-through items (Meitou, issue #562)

For mods and Meitou's glass bottles (below); no base-game record has the field. A `MATERIAL_SPECS_CLOTHING` record with the file field `opacity map` (`OpacityDither.MapField`) is partly
see-through: the map's red channel is the opacity (1 solid, 0 clear), on the item's own UVs. Without the field nothing changes.

- **The original** shows such an item solid: **Verified** `fcs.def` (1.0.68) has no `opacity` key and the 1.0.68 decompile no `opacity map` string.
  A separate map because the existing alphas are taken: diffuse alpha is gloss, and the original cuts worn items where normal alpha is under 0.6
  and drawn icons under 0.5 ([characters](characters.md), [ui-screens](game/ui-screens.md) "Item icons"), so opacity there would punch holes.
- **Main view: a blended pass** (`WorldFrame.DrawSeeThrough`, in `FinishScene` after the GI's resolve, the lamps' shadows, the characters'
  occlusion and the reflections, before the shafts and fog). The colour passes leave the see-through draws out and they are drawn afterwards
  over the scene by their opacity, into the scene's colour and depth alone (the GI's albedo and traced-sun targets keep the opaque scene),
  depth tested, writing neither depth nor the scene's alpha (the character mask). So occlusion, reflections, fog, motion vectors and the
  upscaler see what is behind them, as with the water and particles. Front faces only unless the material is double-sided: two layers of a
  closed shape would show nearly twice the opacity. Glass bottles (below) write depth and draw front faces only.
  - Ground items (`WorldObjectRenderer`, `AlphaSource.Opacity`, the map in the second diffuse slot: an item's material is never dual; it replaces
    the ALPHA type's cut-out): `HoldSeeThrough` takes their draws out of the main pass, `DrawSeeThrough` records them farthest first with the
    `objects see-through` program, which reads the GI's probes itself. Premultiplied (`One, SrcAlpha`): an item writes its colour times the
    opacity and one less the opacity, the same result as blending by alpha; glass bottles (below) use the same state.
  - Worn and held items (`CharacterShaders.SeeThrough`, the map in `SlotOpacity`): the colour program's push `seeThrough` is 1 in the main pass
    (the item's fragments dropped) and 2 in the blended pass, which draws again only the batches that have held such a part and drops everything
    else in them. The worn cut-out on normal alpha stays.
  - Not sorted within a mesh or between objects and characters (objects first). A see-through item under a water surface is drawn over it.
  - The two blended pipelines (objects, characters; one vertex layout each, the glass state differs only in dynamic state) are made with the first
    frame, item in view or not (#1857: made when the first item came into view, a frame held 4-7 s with a cold driver cache).
- **Elsewhere: a dither** (`opacityDither()`, the LOD cross-fade's interleaved gradient noise, never moving): the shadow casters (the shadow's
  filter blurs it into a lighter shadow), the water reflection, the objects' selection mask, icons (supersampled ones average 4 x 4 samples
  into alpha) and portraits. Hover and pick are solid. GI and traced sun rays take the item as solid (`RayMaps`).
- Drawn solid until the opacity map is resident.
- **Glass bottles** (`glass` switch, Meitou, on; `GlassBottles`): Sake (`Item_Alcohol1.mesh`) and Cactus Rum / Empty Rum Bottle (`rumjug.mesh`),
  on the ground or placed in buildings, get a map Meitou makes from the mesh at first use (its triangles drawn at their UVs by height share;
  `%LOCALAPPDATA%\Meitou\glass`, one file per mesh and fill). Red is the opacity the dithered views draw: Sake 45 % up to 55 % of its height,
  solid from 63 % (neck, stopper); rum 60 %, solid from 94 % (cork). Green is the drink, 1 under its level and 0 over a 3 % band (Sake 42 %,
  rum 70 %, the Empty Rum Bottle `44428-rebirth.mod` none; a bottle placed by another record is full); blue how solid it is. The drink's
  colour rides in the material's tint (unused without a grey channel). Only while the mesh's vertex count, the diffuse and the material are
  the game's and the material has no alpha or grey channel of its own: a mod's own `opacity map` wins and is not switched. Faithful draws
  them solid, at once (`Material` reads the switch per frame). Icons stay solid (drawn once and saved). Grog (a can) and the Water Jug stay
  solid. **Observed** (the user's save, hidden frames, no mods, the opacity-only version): see-through on, solid with `--faithful glass`; the
  rum map lies on the texture's body and base, the neck and cork solid. Cost of that version (play bench idle, Sake in view, 2 interleaved
  pairs, RTX 4070): GPU median 4.57 and 4.53 ms on, 4.56 and 4.51 off.
  - **The main view draws them as glass** (Vulkan; elsewhere ordinary see-through items): `MeshSurface.Glass` (bit 128 of the push spare)
    marks the draws, `PrepareSeeThrough` blits the scene's colour at the render size into `GlassScene` before the blended pass (only with a
    bottle held), and `DrawSeeThrough` records the bottles first in a job of their own: front faces only, writing depth (each fragment
    replaces the scene, so overlapping bottles and a neck over its shoulder keep their order whatever the triangles' order), the copy's
    bindless index in the second normal slot. A fragment: the copy seen through both walls (the texture's hue mostly washed out, darker
    towards the silhouette) and the drink (its surface a darker line), times one less Schlick's Fresnel, plus the near wall's and the far
    wall's reflection (the far wall's normal the near one's mirrored across the plane facing the eye, as in a round bottle; dimmed by the
    near wall and the drink), each the game lighting's specular of a smooth dielectric (`kenshiLight` with no albedo, gloss 0.96: sun, sky
    and lamps; at most 16), and 6 % of the lit texture; where the map is solid the lit texture. The copy's lookup is bent along the refracted
    view ray, at most 6 pixels. The other see-through items follow, writing no depth.
  - Limits: no depth copy, so the bend can pull in what stands just in front of the bottle; a bottle seen through another shows the scene
    behind both (the copy is taken once); what comes after the pass (fog volumes, particles, the upscaler) sees the bottle's depth, as an
    opaque object's.
- **Observed** (the user's game, a see-through bottle indoors, DLSS and frame generation): dithering the main view too, the pattern moved each
  frame by the jitter, showed a net pattern and ghosts, every pixel's depth flipping between the bottle and the wall; hence the blended pass.
  **Observed** (a hidden-window frame of that save, DLSS, a ground bottle whose map is 45 % on the body and solid on the neck and stopper):
  the body is evenly see-through with no pattern, the stopper solid.
- Cost without such a material: the solid (no-discard) object program is untouched; the others gain one constant or flag test. **Observed**
  (offscreen `--view hub`, 3 interleaved pairs of builds, RTX 4070, DLSS 0.667 at 720p, the dithered version): GPU total 2.62 against 2.63 ms,
  objects 0.205 against 0.205 ms, shadows 0.249 against 0.250 ms.

## Building sign highlight

`WorldObjectRenderer.HighlightSigns` splits real parts with owning BUILDING `is sign` into yellow-tinted
batches using `FlatColour`, retaining textures, cutouts, lighting, depth and LOD fades. Shadow batches,
distant stand-ins and placement ghosts keep their normal appearance. Input/evidence: [controls](game/ui-input.md#building-sign-highlight).

## Player buildings and the placement ghost

Sites and finished buildings of `WorldSnapshot.Buildings` are runtime placements (`WorldObjects.AddRuntime/RemoveRuntime`,
`BuildingPlacement` with `WorldY` absolute), merged into their zone's layout. Meitou adds one to an already loaded zone
incrementally (`ObjectStreamer.AddRuntime`, no zone reload, so nothing flickers; a pending zone job falls back to a
reload). Town-house repairs replace only the matching placement and its furniture/interior after the replacement layout
is ready; loaded neighbours retain their instances and GPU bindings, including while a zone is still being filled.
Host diff: [simulation.md](simulation.md#buildings).

**Scaffold.** The original clips each part at `1.2 f` of its mesh height and draws the scaffold grid (`construction.dds`)
above it ([construction look](game/buildings-production.md#construction-look)). Meitou: the part's instance matrix carries
`M44` = `ScaffoldBase` (10000) + `f`, and `M34` adds 4 x (the part's mesh top in decimetres + 4096 x round(16 x the building's
`scaffolding tex scale`)) over its two flag bits (`BuildingLodShaders.PackSite`). The vertex shader passes mesh y / top; the
fragment samples `construction.dds` (bindless index + 1 in the push spare's bits 8+) at the tiled mesh coordinates x the tiling,
discards above `1.2 f` unless grid alpha > 0.7, and blends the grid over the albedo below `1 - 5 (f - 0.8)`. The shadow pass
clips the same. A site takes no weather dust (the game's construction material has no DUST, [runtime materials](formats/runtime-materials.md)): the dust test skips `vScaffold > 2`. Until the texture is resident a procedural world-space grid stands in. Not done: the grid's gloss 0.4 and
normal blend. Sites always use the fading (discard-capable) batch.

**Ghost.** `WorldObjectRenderer.SetGhosts(GhostDraw[])` draws a building's parts (laid out at the origin, exterior
only; for buildings with position-dependent random part groups such as Electrical Torch Post, seeded from the ghost's
world X/Z via `BuildingState.SeedPosition` and deduplicated per chosen variant so the hologram matches what will be
built there; one held on the mouse or dragged keeps one variant until it is put down) at a transform, from the `ObjectStreamer.Loose` pseudo-zone (never streamed out, scanned each frame like the
landmarks), with 65 % dither coverage and a tint through the push `FlatColour` (`uTint` only reaches grey-channel
materials): green valid, red invalid, blue queued. Not drawn in shadow or landmarks-only passes. In Meitou's interface ghosts are masks blended over the
finished picture instead (`DrawGhostOutlineMasks`): what the scene's depth or the water's surface (which writes none, `HoverOutlineRenderer.WaterSurface`)
covers is only faintly filled and has no outline, so a ghost's depth reads. A ghost's usage node markers are ghosts of their own in the valid green
([usage node markers](game/buildings-production.md#usage-node-markers)).

**Farm plants.** The host lays out each farm machine of the snapshot once (`FarmLayout.Plant`, seeded by the building id) and
recomputes its plants' transforms (`FarmLayout.Transform`) when the farm's growth or death moves a 1/256 step (`FarmCrops.ShownSteps`) or its harvest count changes
([farm plants](game/buildings-production.md#farm-plants)). `FarmPlants.Set` keeps one `Loose` instance per
plant mesh (a `BuildingPart` of the farm building flagged `PlacedMesh.FarmPlant`, `Contained` in a player's building it was placed in)
and draws the shown ones through `DrawReal`, shadows included; an unresolved plant's centre is its spot, where the loose scan measures it. Every plant takes the farm's one material (the first plant's first part's),
built by `BuildingMaterial.FromFarmSpec` (normal-alpha cut-out, two-sided, no vertex colours, no dust), at LOD 0 (`Resolve` asks for the finest
levels, `DrawReal` picks level 0) and with no part distance (only the real-object range). The original draws one merged mesh per farm with
a `plantData` shader array; Meitou instances each plant (batched by mesh). Its back faces flip their normal (the DX11 game's do not). Each plant's colour (`FarmLayout.Tint`, the death tint and brightness of
[farm plants](game/buildings-production.md#farm-plants)) multiplies its albedo, packed into a negative spare `M44`
(`FarmPlants.PackTint`: 8 bits per channel over [0, 1.275]). A plant's material is cut out by its normal map's alpha (threshold `alpha threshold`, 128 when absent) and two-sided whatever its `material type` (`PlacedMesh.FarmPlant`, `BuildingMaterial.FromSpec`): **Verified** against the installed `foliage.material` `FarmPlants` (cull none, `Object_DoubleSided_Coloured_FP` = `TRANSPARENCY,COLOURING,DOUBLESIDED2`, `objects.hlsl` `clip(normalTex.a - threshold)`); with the spec's own type the Wheat's cards drew as solid quads (**Observed**, the scene of the Bughouse's interior). The shown loose instances (`InWorld = true`; harvested or unshown plants set `InWorld = false`) are in the traced scene (`WorldObjectRenderer.RayInstances`), so only standing crops cast traced sun and lamp shadows.

## Moving meshes

`MovingMeshes` (`WorldObjectRenderer.Moving`): sets of meshes the host moves every frame (the code mods' moving meshes,
[modding](modding.md#moving-meshes)), keyed by owner; one loose instance per mesh (`ObjectStreamer.MakeLoose`), drawn as real objects
in the colour and depth passes (`DrawMoving`, beside the farm plants), in the traced scene through `RayInstances` at the transform set
before the frame, with motion vectors (`PlacedMesh.Moving`).
A set drawn standing on a carrier a mod cuts away from view (`Slot.Carrier`, `MovingMeshes.CutAway`, `Instance.CutAway`) is left out of the
colour pass and the picks and kept in the depth passes and the traced scene, as a building's floor above the viewed one. A set whose owner
is gone is removed, not hidden. Each mesh's source and owner is a record no file holds (`GameRecord.Synthetic`, kind `Item`),
so its material is its sub-mesh's script material.

## Doors

Door parts carry `PlacedMesh.DoorIndex` (their entry in the building's `doors` list) and take the parent building's `scale`, not
their own, as the door collision does ([collision](formats/collision.md#placement-and-groups); **Observed**: Defensive Gate III/IV
are 0.85 with doors at 1, and the leaf drawn at 1 sat oversized and off-centre in the frame). The host hands the renderer the snapshot's
open amounts (`DoorPoses.Open`, by placement id and index); `DrawReal` poses a door part from its closed placement by
`DoorLeaf.LocalOffset` ([motion](game/locks.md#doors)) along the axes of the part's collision box (`DoorFrame`, the first box of its
`xml collision`, PhysX Z-up mapped to the part's Y-up), in world units, when its amount changed. Colour and shadow passes see the moved leaf; the GI acceleration structures take
the instance transform only when they gather instances (not checked for leaves in motion).
The holder and floor checks use the leaf's closed placement (`InteriorOf`) so a raised gate reaching another floor cannot hide itself before
`DrawReal` applies the closing pose.
The interior view's floor never hides a door part (`WorldObjectRenderer.InteriorHidden`). **Verified** (probe over the base game's BUILDING `doors`): 15 of
47 door entries have a leaf part with `building floor` 1 (Storm Houses A-H, the shacks, the swamp houses), so hiding by floor left their doorway empty at
floor 0 (issue #170). In the game a door is a building of its own (`Building::createPhysical` makes one per entry).

## Turrets

A turret's turning parts (BUILDING_PART `rotation function` ROTATION_TARGET) are joints: the layout (`WorldObjectLayout.PartJoints`) gives each part that is or hangs from one
`PlacedMesh.Joints` (the joints above it and its own, outermost first; `TurnJoint` = part record, pivot = its node's place, axis = its node's Y for a yaw part or X for the
gun's pitch, both as placed). The host (`GameHost.UpdateTurretPoses`) gives the renderer `JointPoses.Turrets` (placement id = turret key → `TurretPose`: the
simulation's `TurretRig` angles from `MannedTurret.Angles`, interpolated between the last two snapshots by the simulation's alpha, kept after the gunner leaves).
`DrawReal` poses a part (`JointPoses.Pose`) when the pose's version changed: its placement times, from the innermost joint out, a turn about the joint's pivot and axis by its
angle. **Verified** by a probe over every turret building of the install (random yaw, position and angles): the posed part's origin and its Z and Y directions equal the
simulation's `TurretRig.Derived` (30 of 30 parts). Only simulated turrets (the combat system) turn; the
viewer never does. Parts that are not joints (the six-barrel add-on, the lamp) ride on their joint.
A light on a turning part turns with it (`WorldLamps`, `PlacedLight.Joints`, [lights](formats/lights.md#lights-on-turning-parts)).

## Rotating parts

Parts with `rotation function` 1 to 4 ([facts](game/buildings-production.md#rotating-parts)) are joints too: `TurnJoint.Rotor` (`RotorSpec`: function, speeds, wind
range, start roll, parent X/Z) with pivot = the node's place and axis = its `rotation axis` in world, as placed (at the start roll). The six-barrel now spins on the
turret's joints; the wind generator's blades ride on its head. A part's state (`RotatingParts`, by placement, part and pivot) is made when one of
its meshes is first drawn and dropped 600 frames after the last; the host (`GameHost.UpdateRotors`) calls `RotatingParts.Advance` once a frame with real time x speed (0
paused), the scheduled wind (`WeatherWorld.WindAt`, a forced weather does not count) and the mult (`MachineSnapshot.Rotation`, level buildings by data); construction sites stand still (`RotatingParts.Unbuilt`). A head
hears the weather when the wind at it differs from the last frame (the original's notifications come while it interpolates). Joint meshes under a rotor are posed
every frame: angle less the start roll (functions 1 to 3 stay at the roll until they first move).

Motion vectors (temporal upscalers): an instance with a door, turret joint or rotor, or a moving mesh (`PlacedMesh.DoorIndex`, `Joints`, `Moving`) that is drawn in the scene view notes its transform of the last frame it was drawn (`Instance.LastDrawn`); when it differs from this frame's its meshes (the LOD level the colour draw picks, `PlainMesh`) go into `MotionMeshes` with both transforms, relative to the eye, in the post chain's object-motion pass (`WorldObjectRenderer.DrawMotion`, after the characters', with the debris). One not drawn the frame before has no motion from before. Cut-out holes are not tested (the pass writes only where the depth buffer shows the part's own surface). **Observed** in live DLSS captures of a wind generator and a door; no shadow or reflection pass writes motion. Movers left without their own vectors: none known in the objects; the scene's other movers are the characters, grass sway, loose pieces ([birds](game/birds.md)), clouds and water (own paths, [render-post](render-post.md)); the foliage docs describe sway for grass only.

## Closed interiors

**Original** (**Verified** by code, Ghidra, unless marked):
- A building with an `interior` list owns an interior object, open or closed.
- **Opening.** `FUN_1407f7230` runs every frame. Each player character whose location is a non-destroyed building sets that interior's keep-open timer to 10. The timer falls by the game-time step (`FUN_14054a790`) only while the building is complete (its vtable slot 69 returns the building's is-complete byte `+0x160`, **Verified**; Meitou: a construction site is held open), and the interior closes below 0 (`FUN_14054b690`). A building just left shows every floor (floor 4) until then. The same pass also opens, while build mode's ghost (`DAT_14212de48` `+0x18`) has `is interior furniture` (its slot 6, `FUN_14042df90`, which reads `is node` too), the buildings the player's faction owns in the town nearest the cursor's ground point (`FUN_140928890`, within each town's radius; the town's list `vfunc 0x2d8`), and an object at PlayerInterface `+0x298` whose flags `+0xa1` and `+0xa2` are set; this branch writes no keep-open timer, and while `+0x298` is set or a ghost without `is interior furniture` is held, the characters' buildings are emptied from the set (**Verified**, decompile of `FUN_1407f7230`).
- **Closing** (`FUN_14054b130`) hides the interior's contained objects in every pass, except those flagged outside (`RootObject+0x240`), and every member of its second set (`+0x128`, added by `FUN_14054f450`: the item slots, `FUN_1405534f0`, and a serialised interior's ITEM_PLACEMENT_GROUP entries, `FUN_140552320`). Their entities are destroyed and the lights go off.
- **Contained objects** are registered by `FUN_14054f3d0`. They are interior-layout furniture and buildings with a parent building: a saved `isInsideBuilding`, or player ghosts placed inside.
- **The outside flag:**
  - Loaded from a state's `flags` bit 0, or the older `is outside` (`FUN_140552b70`).
  - Exterior-layout objects get it from their layout (`+0xa0`, `FUN_1405765c0`).
  - Interior-layout objects spawn without it (`FUN_140583400`).
  - A player's building placed in or on another (a ghost with a parent) gets it when the ghost is made real (`FUN_1404d72a0`): set when a ray cast straight up from the ghost's position, without end, hits nothing in the collision groups `0x8079e00` (`FUN_1409b7430`, `FUN_1409b6a90`), or when the parent building is destroyed (Building slot `0x330`, `+0x1a1`); the object factory (`FUN_14057cc70`) takes it as its last argument. So furniture on a roof, with open sky over it, is outside and stays drawn while the building is closed.
- `is interior furniture` / `is exterior furniture` only pick collision groups and the build label (`FUN_14055f6e0`, `FUN_1404df450`).
- Ground items and characters have no closed-interior rule, only the floor sweep `FUN_1409fb540`, which shows an object on floor 1 or higher when its
  floor is at most its building's shown floor, and a building not in the view shows floor 4 (`FUN_14092bf70`; **Verified**, decompile; the items'
  building and floor: [ui-input](game/ui-input.md#building-picking-and-selection)). So a character inside a closed building stays drawn (**Observed**,
  decompile: the interior's lists are written by `FUN_14054f3d0`, from the object factory, and `FUN_14054f450`, whose direct callers add item slots
  and items, no character).
- **Unknown:** what makes the doorway black. There is no occluder object; the mask is destroyed on close.

**Meitou:**
- Characters are hidden only above the shown floor of a building in the view (`InteriorView.HiddenIndoors`; a character in a bed or cage is on that fixture's floor, [floor number](formats/collision.md#floor-number)); those inside a closed building as the `closedinteriors` switch says (below).
- Opening is `GameHost.UpdateInteriorView`, which holds a left building open with all floors for 10 s of simulation time, or until it is unloaded, removed or destroyed. While an interior-furniture or node ghost is out, `InteriorView.OpenForFurniture` adds, at the viewed floor and with no keep-open, the player's buildings in the town nearest the ghost within its radius (the level's towns by `TownData.Radius`, the player's outposts by theirs): its complete sites there and the town houses it owns (#1225). Not modelled: in the original, while `+0x298` is set or a ghost without `is interior furniture` is held, the buildings opened for the player's characters are left out of the set.
- Where one building's trigger lies within another's (a hut in the yard or on the roof of a larger house, as mods place them; of the base game's 1,292 rooms none holds the middle of another, **Verified**, a scan of them all), a character is in the one that takes less room (`InteriorVolume.Within`), in the view and in the simulation (`SightMap.RoomAt`), and the larger one stays closed unless someone is in it alone. The original keeps the last building its trigger callback reported in a frame (`FUN_1404cd6c0`, `FUN_1404cd850`, **Verified**), an order its physics engine decides, so the choice is Meitou's. What is inside the open one is pointed at through the closed one's hull (`WorldObjectRenderer.OpenWithin`).
- Which characters open a building is the viewer's own by default, as in the original; a code mod may let others open one or keep its own from it (`UiRegistration.AddInteriorOpenerFilter`, [modding](modding.md)). One of the viewer's own that does not open its building is hidden in it as anyone else is, by the `closedinteriors` switch and while the building streams in (`InteriorView.IsOpener`).
- An interior layout's object is hidden while its building is closed unless its `interiors.level` state has the outside flag (`LayoutItem.Outside`). The flag set at the editor is taken as the runtime setters' result (**Observed**).
  - In the install's interior layouts, 10 170 objects without the flag are `is exterior furniture` (barrels, cages, camp beds, Stack's rooftop awnings); these are now hidden while closed.
  - 1 820 objects with the flag (yard tents, torches) stay.
- A building inside another (`PlacedMesh.Contained`) is hidden while the building whose hull holds it is closed (`ClosedAround`); a player site takes its parent's hull over a neighbour's within the 2-unit margin (`PlacedMesh.ContainerId`). These are player sites with a parent (saved with `flags` 0), zone states with `is inside building` and no outside flag, and a residents' camp's pieces standing on their home (its parent; outside only on a destroyed home, [nest furniture](formats/zones.md)), which take no uncovered test and no stored floor. As a neighbour's parts they took the viewed home's mask cut, so a Bast ruin's camp beds and campfire were not drawn while it was open (#1790).
  - A player site is outside, and not hidden, when nothing of its holder's floor, stairs or roof collision stands straight over it (`PlacedMesh.OutsideWhenUncovered`, `InteriorVolume.Covered`), decided while drawing rather than stored. Engine choice: only the holder's collision is tested, where the original's ray meets any building. **Not done:** the parent being destroyed at placement, and the outside bit in the save (`flags` is still 0 for every site with a parent).
- A building of its own standing in the hull of a building in the view is hidden above the viewed floor (`WorldObjectRenderer.StandsAbove`), as the original tests its stored floor (`+0xa4`, `FUN_14054a8f0`, `FUN_140547140`): a player or level building placed in or on another by the floor it stores (`PlacedMesh.OwnFloor`, the site's `floornum`), so a ceiling lamp, on its room's floor ([build placement](game/buildings-production.md)) but hanging under the slab above, shows with its room (#1408), and against the viewed floor of the building it was placed in (`PlacedMesh.ContainerId`), for all its meshes alike, so a rooftop wind generator's blades and head, high above the hull, hide with its base; any other by the floor under where it stands (`InteriorVolume.FloorAt`). One that is `is interior furniture` (a level-editor piece) takes no cut of the viewed building's mask ([interior cut](render-interior-cut.md), #1964).
  - **Verified** in Newwworld's `zone.23.29.zone` by reading the building states. Holy Mines turrets 4148, 4150 and 4152
    store floor 1 and mount on handle C 1880, I 1. Their visibility follows that floor even beyond the hull (#3164).
- Shadow passes keep what the floor view hides above the viewed floor (parts, objects standing above it; `WorldObjectRenderer.DrawReal`), so a lower
  floor stays shaded under its ceiling (a watchtower's floor 0 was sunlit). The traced scene keeps them too (`WorldObjectRenderer.LeftOutOfRays`): the rays stand for the sun and the sky, so a roof the view hides still shades the room and blocks the sky. Faithful shadows keep them too, as the game does: **Observed** (Kenshi harness, original 1.0.65, its own save in Sho-Battai, a Y-House (Storm House 03) at 15:34 with a character on floor 0 and the roof hidden): floor 0 stays shaded throughout and the building's ground shadow is the same as with the roof shown. Storm House 03's floor-0 ceiling (`Storm_House_03_Interior-Floor&CEIL`, a child of its interior part) is open under the roof dome; the dome and the black upper ceiling closing it are floor-1 parts, so leaving them out let a disk of sun onto floor 0 (#1977).
- The `closedinteriors` switch (People in closed buildings, the Advanced page; on by default, off in the Faithful look as in the game, #1392): the characters other than the players' covered inside a closed building (`InteriorView.HideClosedIn`: the building's floor, stairs or roof collision over them, `InteriorVolume.CoveredWhenReady`; not a building in the view nor a construction site; on an open roof they stay) are left out (`InteriorView.HiddenIndoors`): not posed, drawn, shadowed or traced, while the simulation goes on; ground items there likewise (`GroundItemSync.HiddenGround`). Characters under the open-sided Metal Warehouse's canopy stay drawn and [pickable](game/ui-input.md#character-picking) (#3174). One seen through a house doorway or window in the game is missing until the building opens. The cover is asked without stalling the frame (a building's floor collision is built on a worker the first time, uncovered until then) and kept per character and item until it moves 0.5 units or changes building (`ClosedCover`).
- **Not done:** interior lamps still light a closed interior.

## Hidden surface

**Engine API** for code mods ([modding](modding.md#interior-view-and-camera)), the original has none: while a building held in
`ModFrame.HideSurfaceOutside` is open in the interior view (viewed, furnished or held open; `InteriorView.ShowHiddenSurface`), the main view draws
no terrain, foliage, sky, water, water reflection or weather particles, and skips objects outside the building's footprint or above its roof while
keeping the building's own parts and furniture (`WorldRenderOptions.SurfaceHiddenOutside`, `WorldRenderOptions.SurfaceHiddenBuilding`,
`WorldObjectRenderer.MirrorCull`, `WorldObjectRenderer.MirrorCullKeep`); it clears to black, and ground picks pass through the terrain
(`WorldPicking.GroundHidden`). Shadow passes are unchanged.

## Lean lighting

While a frame has no sun shadows (the shadow pass off: its receivers' term is 1) and no probe GI (no `GiProbes`: `uGiParams` stays the published zeros,
so no GI, traced sun or contact sun), the objects' colour and solid programs, the terrain's colour sets and resolve (`TerrainPrograms` keys them by it),
the foliage meshes' colour programs (`FoliageColourPrograms`), the impostors' colour programs (`ImpostorDraw.VariantOf`)
and the characters' world colour program (not a portrait's) are swapped for ones built with `LIGHTING_LEAN` (`LeanLighting`,
`AtmosphereShaders.kenshiLight`): the shadow lookup, the traced-sun share and the probe reads are compiled out; the lamps, sky, haze and reflections'
surface target stay. Decided each frame (`WorldFrame.PrepareTracedSun`), made the first frame it applies; A/B `lean-lighting`. Metal's probes
(`MetalProbeGi`, made wherever the GPU traces rays) count as none while they neither light, resolve nor trace: their `uGiParams` is then x 0 and
of z only the reflections' bit, what the lean programs keep. **Observed** (M6, Metal, 1080p, Low, a new game at 10.8 h, the terrain's resolve
alone built lean): terrain 2.05 -> 1.74 ms at a sea view, 2.36 -> 1.97 on a coast, 2.13 -> 1.73 at a lake, 2.41 -> 2.00 on desert ground.
**Observed** (2026-11-23, Iris Xe, `--low-end` 1920x1080 at scale 0.83, a test scene's spot, camera 800 units off, paired A/B): objects 6.79 -> 5.69 ms,
GPU frame 21.2 -> 19.7; 10 pixels differ, by 1 / 255. With the terrain too: terrain 4.97 -> 4.50 ms there, 9.43 -> 7.98 from the viewer's default
distance (GPU 16.0 -> 14.4; 193 scattered pixels differ, as the dust's from run to run). Play bench idle (one run each): GPU 18.1 -> 17.0 ms, 53 -> 56 fps. Stripping the paths one by one in separate runs: the shadow lookup and the probe and traced paths
about 1 ms together, the lamps about 0.4 more (kept: the night needs them); the ambient map and cloud shadow nothing. The lookups cost their registers
whether they ran or not.
The foliage meshes and impostors, **Observed** (2026-12-19, Iris Xe, viewer `--low-end --view swamp --size 1920x1080 --bench-motion still`, paired A/B
`lean-lighting`, two runs): foliage 3.72 -> 3.48 and 4.41 -> 3.99 ms (the second on a warmer machine); at most 31 pixels differ, by at most
4 / 255. Metal draws with the same programs: compiled with `-p:MeitouMetal=true`, untested on a Mac.

A world built without probe GI (`WorldGpuBuilder.ProbesWanted`: GI off or no ray queries, fixed for the world's life) defines `LIGHTING_NO_PROBES` in every
lit program (`LeanLighting.NoProbes`, `GiResolveShaders.WithAlbedo`): the traced-sun share and the probe reads are compiled out as under `LIGHTING_LEAN`,
the sun shadows stay, and `uGiParams.z` is read through `GI_BITS`, which keeps the two bits published without probes (2 the reflections' surface target,
32 the mods' normals). On probe-capable worlds, `LightingMode` (`[Flags]`) specializes the same five renderers (plus `CharacterVisibility`) strictly on
settings-time axes (never flipping on live gameplay state so pipeline creation never stalls gameplay): `LIGHTING_NO_PROBES` (probes/traced paths off),
`SHADOW_MEITOU` / `SHADOW_FAITHFUL` (active shadow receiver only), and `NO_WET_WORLD` (objects and foliage when the wet-world switch is off). World object
and foliage programs also define `OBJ_WORLD_ONLY`, leaving `studioShadow`/`studioSky`/`stageLight` in `BuildingLodShaders.StageFragmentNative` alone, and
`atmoSkyReflection` compiles its puddle sky-dome/cloud/fog-volume reflection only under `ATMO_PUDDLE_FOG` (wet terrain and SSR). **Observed** (M6, Metal,
the `shark-flyby` benchmark at High in full screen, 2 runs each way in turn, `LIGHTING_NO_PROBES`): 55.6 -> 56.1 fps; the picture's difference in five
paused views within what two runs of one build differ by. **Verified** (SPIR-V instruction/texture-op checks in `ShaderComplexityTests`): all
specializations strictly shrink reachable SPIR-V. Metal shares the same shaders (compiled with `-p:MeitouMetal=true`, untested on a Mac).

## Terrain-object blend

World-space contact blending (the Meitou switch `groundblend`, Ground blend: `GroundBandShaders.Enabled`, `uGroundBlend`; off in Faithful) grounds outdoor structures, props, opaque foliage trunks and rocks into the terrain out to 3600 units (faded from 2200; the terrain-side relief pass stays within 2400, faded from 1400). A port of KenshiNative's blend (`kn_terrain_blend.hlsl`, design C); the shared rules are `Frame/GroundBandShaders`.

- **The band.** Height `H` (`GroundBandShaders.Height`) is 2 units for buildings and walls (KenshiNative's `object_blend_height` is 4 by default and 1 in its author's preset; 4 read here as a haze up the wall, 1 left walls with too little sand, **Observed** on Sho Battai's wall feet at 17:30 against KenshiNative with that preset, same camera); non-TERRAIN opaque foliage (trunks, cacti) caps at `FoliageHeight = 0.65` so sand stays at the root; large natural rock formations (`MapFeature` and TERRAIN-mode rocks) scale up to `RockHeight = 7` units so massive desert boulders and cliffs gather proportionally wider sand drifts. Per object (`BandHeight`, packed per mesh in 1/16 units in `ObjectPush.FadeMode` bits 8..15, foliage `uSurface` bits 24..31, and TERRAIN-mode rock instance row 2 w in `FoliageShaders.CompactCompute` from the world radius): `0.12 * height`, capped at `Height`, `FoliageHeight` or `RockHeight`, faded out by a smoothstep from 10 units of height down to 3 (a bedroll, mat or small stone takes none, its draw is not marked), and at most `0.22 * thickness` (middle of the three extents: posts and lamp masts take little). The top is `H(1 + 0.9(2n - 1)) + 0.3H` (KN's spread is 0.68; wider for drifts heaped higher and lower) for world noise `n` (`tobNoise`: 96 and 12 unit 2D octaves, 4 and 2 unit 3D ones, contrast 2.4, period 3072, the position scaled by `max(1, round(4 / max(bandH, Height)))` so large rock formations take the broader drift octaves). On a face, `tobFade` holds 1 at the ground contact up to `tobStart` (`min(0.3 * top, max(0, top - min(0.6H, 3.5)))`, `FadeMax = 3.5`) and feathers out over `min(2.0H, 14)` (`FadeOverShare`, `FadeOverMax`) using `tobEase` (`(1 - smoothstep)^2`), so the sand thins gradually into walls and rock faces without a mid-height veil, visible top edge or climbing far up thin posts and stalks. `tobShape` uses the same eased tail over `min(1.0H, 6)` (`ShapeOverShare`, `ShapeOverMax`) to fade out the ground ripple bump detail and shadow lift; both direct and indirect normals track `tobIndirectShare(w, ...)` across `tobFade` (with `tobRise` turning shaded faces to the terminator past `tobTop`), keeping the lit transition strictly monotonic on sunlit walls at low sun where ending the direct normal earlier let the upper sand coat take the vertical wall's stronger `N·L` as a bright orange stripe above a darker foot (**Observed**, Sho Battai at 17:30). A flat top and the ground side keep the short fade, gone at the top (`tobBand`). `groundLeanShare` restricts its parallel-to-ground exclusion to mostly upward-facing surfaces (`n.y > 0.70`) so battered walls on steep slopes keep their blend while floors, roofs, steps and bedrolls stay clear (`LieHeight = 0.15`); large rock formations (`bandH > Height` and TERRAIN-mode rocks) also blend across gently sloped rock shoulders (`smoothstep(-0.25, 0.05, n.y)`). Heights are measured from the displaced ground. Loose items are never blended (`PlacedKind.Item`; **Verified** with `place-item` and a debug tint).
- **Material and normal.** The ground's colour is read as the ground going on under the face (`tobUnder`), along axes fixed in the world, `UnderStep` 1.4 units in per unit of height up it, and straight below on a flat top: it continues the ground's pattern at the contact, without the mirror image a fold out in front of the face drew. Which soil lies there and its tint (biome weights, overlay and colour maps) are read at the pixel's own place, not under the face: the soil hidden beneath a boulder differs from the one in front. One unit in per unit up stretched the texture in streaks on faces leaning over (**Observed**, a placed Concrete Wall and a rock at Shark). Read along the view ray it slid as the eye moved. The band's height is over the drawn ground: `groundDisplaceOffset` (`Frame/GroundDisplaceShaders`) adds the relief the terrain's mesh is moved by, so the band follows displaced steep ground. The texture footprint widens to the ground's beside it, its shape kept (`tobGroundWiden`); past the terrain's `uFarLod` it reads the far arrays, as the terrain does (`uGroundFarLod`). The facet normal from the world derivatives (the unweld below) is trusted only where a pixel's step is well above the world position's float precision (`tobFacetTrust`): at Squin (60 km out) close up it was noise and tipped the fold pixel by pixel, in grains (**Observed**). The height is the ground's exact bilinear one (`groundBlendHeightExact`, `terrainHeightExact` for rocks): the sampler's 8-bit filter weights climb in steps along a wall, which drew teeth along the contact (**Observed**). The object is wetted first, then the band's ground as the terrain beside it is (`wetGroundBand`: the layers' absorbance, the water line, a puddle's soaked soil). The dry term of the wet shading takes the ground layers' absorbance (`groundBlendAbsorb`): without it the band's raw albedo was 15 % darker than the ground (**Observed**). The sample lays the biome's cliff layer by its slope weight as the terrain does, even on level ground (`groundCliffLayer`, a tenth on Sho Battai's sand): without it the band was 7 % darker than the ground at the contact (**Observed**). The normal is KenshiNative's `knTobBandNormal`: the ground's shading normal carried onto the fillet frame (the ground's, turned toward the face only past the sun's terminator), taken from the object's by `sqrt(w)`. The ground's normal-map detail rides the whole band, the fold continuing its ripples up the face: faded out by half the band, it left a smooth strip whose top stood against the rippled ground as a seam (**Observed**, a placed Concrete Wall at 17:30, flat in N·L). The frame takes no drift slope toward the face: turned up to sand's angle of repose at the top, a lit wall's band brightened to a light strip along its top, 10 % over the ground (**Observed**, same wall). The direct normal's share is the drift shape's weighted by albedo (`tobIndirectShare` on `wShape`, squared), as the indirect's. The indirect light and soft sun take the fillet without detail (`atmoIndirectNormal`, KN's guide normal). The indirect normal turns from the face's to the ground's by `tobIndirectShare`, the material share weighted by each side's albedo, so the lit result runs from the face's to the ground's as the material does; turned by `sqrt(w)` the face's lighter albedo took the ground's skylight, a light band in the fade on a shaded wall (**Observed**, a placed Concrete Wall at 17:30). The ground's normal is the terrain's own, blended across the height cells (`groundBlendNormal`, `terrainNormal`): a cell's own normal steps at its edge and drew hard-edged light and dark blocks along a wall (**Observed**, a concrete wall at Mongrel, 12:00). On a sunlit face over a slope the sun only grazes, the frame turns toward the face up the drift, to half of level ground's sun (`groundFilletTurn`, none on level ground): with the slope's own light the whole way up the band was a black patch on a bright wall, turned all the way a pale rim (**Observed**, two town walls behind slopes at Mongrel, 12:00; level ground at Sho-Battai and Heft at 17:30 shows no light strip). On a face turned from the sun the frame's turn toward the terminator grows with the drift's height (`tobRise`, a smoothstep in the band coordinate), from none at the contact, so the band's foot shades as the ground in front (**Observed**). The band keeps the ground's sun only as far as the sun reaches the face (`tobSunFace`, on `atmoSelfShadow`, so the cascades and the rays alike): all of it where the face takes half the ground's N·L or more, down to none on a face turned away; a face leaning out over the ground takes its own share alone. A rock's band covers its outward lean too, but for undersides (`tobRockShare`), or a boulder's foot meets the ground in a hard line (**Observed**, a red boulder in Shem, 12:00). With the sun along a wall the face is near black but not in shadow, and the band stood lit at its foot (**Observed**, the Hub's Longhouse from 9:00 to 11:00; gone from 10:00, a faint fade left before it, and the Hub's walls at 16:00 and 17:30 unchanged to the eye). Direct lamps apply the matching face-normal gate (`LampShaders.lampBandFace`, via `atmoBandFace`/`atmoBandGround` in `kenshiLight` and `lampPlane` oriented toward the eye in `LampShadowShaders`), stopping lamps on the far side of a wall or boulder from leaking through the band's upward-tilted ground normal. The GI cache lights a band pixel as two: the ground's part at a point dropped down to within 0.4 units of the ground (`atmoFilletDrop`, surface target z bits 16-23, in eighths up to 31.875 units, set across the whole `w > 0.01` band; stepping out by `stepOff` on vertical walls/overhangs and along the slope on flared faces) along the ground's normal (`filletGround`, guarded toward `+Y` at low share or curved/beveled normals), and the face's part at the pixel along the face's, mixed by the share (`atmoFilletShare`, z bits 24-31; `GiCacheShaders.texelSurface`). Where either side lacks cache cells (e.g. ground hidden under grass, props or overhangs), `GiCacheShaders.Gather` lets the other side's local traced cache light carry the missing share instead of dropping alpha and leaking coarse probes. That point comes down to within 0.4 units of the smooth ground beside the face, by its slope (`tobDrop`): left up a rock's tall band it found no light in the cache and the band kept the open sky's, a pale patch (**Observed**, a red boulder in Shem, 12:00, the cache's confidence drawn). Gathered once at the mixed normal, the cache's axis bins stepped the light from the face's to the ground's at 45°, a light or dark band across the fade (**Observed**, a placed Concrete Wall in its shadow at 17:30; smooth with the cache off). The face share is the larger of the smooth normal's and the unwelded one's (`groundLeanShare`): pixel quads whose plane tipped toward level dropped the band in scattered pixels, dark grains up the drift (**Observed**, Sho Battai at 10:00, found with debug colours of each early exit). `atmoFillet` and the indirect normal run with the material (`w`), not the shape: ended with the shape, the GI turned to the face's where the sand was still whole, an orange rim lit by the bounce along the band's top on a shaded face (**Observed**, a placed Concrete Wall at 17:30). `atmoFillet` keeps the traced sun, GI cache and GTAO clear of the wall-ground wedge (GTAO: [render-post](render-post.md#gtao), the band raises no horizon where `atmoFilletShare >= 0.5` and uses the fillet normal without an extra AO brightness lift).
- **The ground side** (`Gi/GroundSidePass`, KenshiNative `fx_tob_weight_ps`): every terrain pixel's distance to the nearest object or large foliage rock (`TracedSunShaders.Objects | Foliage`), eight level rays from `0.1H` over the ground for each 4x4 block of pixels, one a direction, each pixel taking its own distance to the nearest of the eight hits (half a ray a pixel; two a pixel in pooled 2x2 quads cost 0.35 ms at the Hub on an RTX 3060 Laptop at 1080p, and the 4x4 blocks drew the same picture, **Observed** by a same-scene pixel comparison). The terrain's resolve (`resolveGroundSide`) fades the relief, its self-shadow and the trails by the band's profile over `0.5H` of that distance, so at the contact both sides are the same unmarched ground. Vulkan only (ray queries): on Metal the ground keeps its relief to the contact.
- **The band pass.** The scene draws every object with the program without the band (`NO_GROUND_BLEND`); the parts that take it are drawn again after (`WorldObjectRenderer.PrepareBand`, `BuildingLodShaders.BandNative`) with the full program, depth EQUAL without writing it (the objects' vertex stage is `invariant`), where a pixel out of every band's reach leaves at its first test and one the band leaves bare after the band. With the band's code in the scene's program, its register pressure cost a whole part +0.68 ms at the Hub without a band pixel (RTX 3060 Laptop, 1080p); the pass draws the same picture (**Observed**, same-scene pixel comparison of a placed Concrete Wall and the Hub's stalls).
- **Where.** `BuildingPart` (except `FarmPlant`), `MapFeature`, `BuildingDistant` and solid opaque foliage (not `MeshSurface.Foliage`, cut-outs, `Emissive`, `Opacity`; opaque ground-blended foliage resolves GI through `GiResolve`/`GiCache` so its blend matches the ground's local occlusion), street-facing shells of opened buildings outside `uInteriorMask`; not items, scaffolds, ghosts or rooms (`giInterior`). TERRAIN-mode rocks (`TerrainShaders.Fragment`) take the same band, scaled per rock up to `RockHeight` (CPU-culled fallback uses `RockHeight`).
- **Observed** (RTX 4090, 2560×1440 Release, DLSS 0.83, Sho-Battai by evening with an opened Storm House floor 0, parallax, tessellation, mesh welding, metal on buildings, traced sun, GTAO and hybrid GI on): `objects` GPU 0.95–1.58 ms across idle/orbit/pan/2× (total GPU 8.12–8.68 ms), `objects` CPU 0.30–0.42 ms. Switched in one session (RTX 3060 Laptop, 1080p, default settings): GPU +0.9 ms at the Hub (objects +0.67, terrain +0.2) and +0.5 ms in Heft's rocks (objects +0.15, terrain +0.23, foliage +0.08); the quality tiers turn it on from High. Both backends share the shaders; `-p:MeitouMetal=true` builds cleanly, Metal side untested on macOS.

## Validation

Main, reflection and shadow stages repeat object work; inspect all three. **Observed** swamp
probes: hidden fragment shading can dominate despite large triangle counts. Generated LOD,
early depth and sorting change different costs. Validate doors/interiors, town stand-in joins,
LOD fades, mirrored/reflected geometry and texture/memory pressure in still and moving views.
[bench.md](bench.md), [render-shadows.md](render-shadows.md), [render-water.md](render-water.md).
