# Global illumination

Meitou DDGI implementation: `Gi/GiScene.cs`, `AccelerationStructure.cs`, `GiProbes.cs`,
`GiFogHide.cs`, `GiResolveShaders.cs`, `GiShaders`; PostProcess resolve/apply. Engine choices,
not original-game lighting rules. Original ambient: [formats/lighting.md](formats/lighting.md).

## Device and switch

Ray-query setup is requested by default unless `--no-gi`; unsupported hardware prints GI off.
The `gi` Enhancement/`--faithful gi` selects probe lighting versus unchanged flat ambient.
Graphics > Lighting > **Indoor GI** (`interiorgi`, default on) switches room surfaces, indoor
furniture and characters between GI and the original ambient; it requires **Indirect light**.
The preference is saved with the other graphics toggles and applies immediately. Bypassing
indoor GI leaves outdoor sampling, probe updates and direct sun/lamps unchanged.
Require acceleration_structure/ray_query/deferred_host_operations and core buffer-device-address.
RayInput buffers carry address/build-input usage; no copied geometry required. Compile GLSL460
ray-query shaders with explicit descriptor bindings. The feature is optional for device support.

## Scene and lifetime

Fine terrain: 1024² quads 8 apart (8192 wide) through a Catmull-Rom surface over the heightmap's 18-unit samples (`HeightSnapshot.SmoothHeightAt`; the drawn ground curves its edges); coarse: 512² quads 80 apart (40960 wide; [render-shadows](render-shadows.md#traced-sun)), bilinear. Heights sampled on workers.
Object range6000; resident finest mesh parts build bottom levels, max32/frame; unused600 frames
can retire. Foliage radius>=150 (plus small casters radius>=6 by screen angle when sun/lamp casters are traced), range4000 (or shadow range when traced), cached block invalidates only on anchor movement (camera target clamped within `KenshiCamera.MaxDistance` of the eye; 512–2048 units by `gatherRange`), disposal of a GPU buffer referenced by the block (`FoliageRayMesh.IsAlive`), a missing bottom level the block still names, or a residency change within the block's range (`FoliageRenderer.RayStamp`); structures the block still names stay through `KeepFrames` even while the editor bar skips the world (`GiScene.SkipWorld`); BLAS compactions refresh `InstanceRecord.Reference` in place without re-gathering, and `FoliageRayScene.Instances` pre-filters zones and group bounds before sphere setup and quickselects the top budget (`MetalGiScene` shares the focus anchor, stamp, disposal check and top-k gather; untested on macOS). **Observed** (RTX 4090, 2560×1440 hidden: character editor open past 600 frames, then Confirm): 0.36.0 `gi scene` read freed `gi foliage` structures; this tree returned to the world. **Observed** (RTX 4090, 2560×1440 Release, DLSS 0.83, Sho-Battai play bench with 75 km large-foliage streaming and 15 km traced sun): `pan` p99 frame time dropped from 57.2 ms (max 60.7 ms, `gi` CPU spikes 43–51 ms) to 18.9 ms (max 26.4 ms, `gi` CPU mean 2.28 ms, max 3.6 ms). Probes see no grass, characters or water (rays mask `0x0F`; the grass and small foliage the traced sun and the lamp shadows add sit under masks of their own: [Traced sun](render-shadows.md#traced-sun)).
Origin tracks eye in64-unit steps with1024-unit hysteresis; lazy scene epochs coordinate commits.
Shared top level fits 40960 instances, prefers fast trace, reuses identical instance data; with characters or swaying grass in it it is refitted each frame, also when up to 256 instances differ from its last build (a walking character's place, a turning object; a Vulkan update may change the instances' definitions and transforms, not their count or active/inactive state), built again every 30 (`GiScene.TopRefitChanges`). Instances are never padded with inactive zero-reference slots: transitioning slots between active and inactive during a Vulkan TLAS `UPDATE` is invalid and faults at `0x0` on AMD Windows LLPC/GPURT (**Observed** on RX 9070 XT, drivers 26.5.2 and 26.10.44, #3713 and #3715). **Observed** (2026-12-03, RTX 3060 Laptop, 1920x1080, the Hub by day and Stack at night, paused and running, alternated in one session): 4 to 31 instances differed each frame, all of them characters or moving objects, so the top level was built again every frame; with the refit, the scene's GPU stage 0.74-0.86 to 0.42-0.52 ms, the traced sun, lamp shadows and GI resolve unchanged.
Terrain grids (fine, middle, coarse: [render-shadows](render-shadows.md)) are world-anchored tiles of 128 quads (`TerrainTiles`): a static, compacted structure per tile over one shared index buffer, the window of tiles recentred on the tile corner nearest the eye once past per-grid slack (0.5 tiles fine/coarse, 1.0 tile middle so full-zoom orbits stay inside without ping-ponging mid/coarse hole rebuilds); a tile is built when it enters, or again when its sampled heights or hole overlap change, never refitted. Leaving tiles stay in a bounded per-grid LRU cache (64 fine / 24 middle / 16 coarse), and incremental builds stage before committing atomically so `Square` stays rectangular. After frame 2, bottom-level builds across terrain (`TerrainTiles.TileBuildCost = 36_768`, capped at 1 live tile/frame), objects/foliage (`MeshBuildBudget = 4`, weighted `2 * triangles + 2500 * geometries`), `TracedGrass` (`BuildCostFor`), and prior-frame character skinning/BLAS cost (`_lastCharacterBlasCost`) share a single `FrameBlasCostBudget = 65_000` weighted triangle-equivalent budget (guaranteeing at least 1 urgent build per frame via `_blasBuiltAny` so nothing starves). Structures retire after GPU consumers. **Observed** (2026-12-02, the hills west of the Hub, traced, x3 pictures): fine grid 162.5 to 63 MB, coarse 40.6 to 15.8 MB (plus 0.4 MB of indices); the still picture the same but a moving object; after a walk away and back 7,356 pixels off by more than 20 levels against 2,257 between two runs of one build, specks on far cliffs at the fine window's edge, which now sits on tile corners; GPU time the same within the runs' spread. **Observed** (RX 9070 XT, RADV, 1080p Extreme `hub-spin` full-zoom orbit): `TerrainTiles` slack/cache/budget + `TracedGrass` (decoupled rising animation, `O(N log N)` `MakeRoom` with orphaned-buffer reaping, batched expand-to-build barrier) + focus-anchored foliage block reduced `spin` `frame_ms` p50 `20.88 → 10.37 ms`, p99 `46.93 → 15.24 ms`, `gpu_total_ms` p99 `32.32 → 12.77 ms`, and `cpu_gi` p99 `33.85 → 6.64 ms`.
The scene is updated only while something reads it (`WorldGpu.GiActive`: the probes, the traced sun or lamps, the debug view; both
backends): with the indirect light off (the tiers below Ultra) the reflections march alone, as on a device without ray queries. **Observed** (Radeon 8060S, 1080p, High, before): kept for nothing, it cost 0.9-1.3 ms of GPU
and 0.2-0.3 ms of render thread a frame.

**Observed** in Vulkan `AccelerationStructure.CreateTop`: storage and scratch cover both build preferences with and without updates.
[Vulkan size guarantees](https://docs.vulkan.org/refpages/latest/refpages/source/vkGetAccelerationStructureBuildSizesKHR.html) require matching flags.
Builds and refits share one aligned scratch buffer ordered on the graphics queue. It grows on demand and is released after 60
seconds without a build. Static meshes and non-swaying grass patches request compacted sizes in their build frame, then copy into smaller storage
after that frame's slot fence. Grass checks that the queried structure still belongs to the patch and refreshes cached instance addresses on a copy.
The next top level uses the new addresses and the old structures retire after their last consumers. Per-slot mapped uploads start at 8192 instances
and 32768 geometry records and double as needed. Traced grass structures use up to 8% of the device budget (2 GB maximum), given back first under memory pressure ([engine](engine.md) "Yielders").

**Observed** (RX 9070 XT, RADV, 2560×1440, 240-frame viewer flights over Heng and Blister Hill with traced sun, hybrid GI, SSR and lamp shadows):
terrain builds peaked at 49 and 59 ms, top-level builds below 0.4 ms. RADV uses `PreferFastBuild` for terrain tiles and static grass.
Terrain peaks fell to 17 and 34 ms. Compaction saved 102 and 250 MiB of resident grass structures at the end of the flights.

Terrain rays cull back faces; objects/foliage are double-sided. **Verified** RayQueryTests winding.
Structure geometry records and hit-fetch addresses must refresh when mesh buffers are replaced;
source geometry lifetime and built acceleration-structure lifetime differ. Hit records carry
vertex/index addresses/stride/kind plus texture indices/cutout threshold. Alpha-tested foliage
uses candidate-hit coverage, and so does an object's part its material cuts (`WorldObjectRenderer.RayCut`, the record's `SunMap`, with or without
the traced sun; `GiShaders.HitCutout` `solid`): taken whole, a web over a Southern Hive hut kept the sky from the doorway under it, near black
(**Observed** 2026-12-15, 14:00, paused, before and after builds: mean luminance of the doorway's half of the view 32 before, 41 after, 43 with
Indirect light off). Null/unresident textures need valid fallback. Lamps add diffuse
light at hits, enabling bounce lighting.

## Probes

Two toroidal cascades round the eye,32x32 columns of8 probes: horizontal/vertical spacing128/96 and512/384,
ray lengths4000/16000. With the camera target in/beside a viewed interior, a third grid of the same size, the room grid
(`GiProbes.RoomGrid`, `uGiRoom`), stands round it at32/24 spacing (1024 across, rays4000) and follows its height in96-unit steps.
Only interior points and the trace's interior hits read it; every other point reads the two cascades, which stay where they are.
Dropped, its tiles keep their light: placed again where it was, its probes go on from it.
Only under the building's cover (`InteriorVolume.Covered`: a floor, stairs or unwalkable-roof triangle
straight above, from 5 units up) and never on a construction site (ruins being rebuilt included): the
hull's height range holds walkable roofs (Hub bar terrace at +71, **Verified** by a probe: contained,
not covered; the bar room covered). The GI traces no construction-site instances (drawn clipped).
A grid fades out above its top layer (the near cascade to the far one, the room grid to the rooms' fill), rather than extending that layer's light upwards.
Ground bases use five height samples, updated incrementally on scroll and resampled on density/height
changes. Invalidate relocated tiles before sampling; reset history for changed positions.
Irradiance:8² octahedral texels plus border RGBA16F (alpha valid); distance moments:16² plus
border RG16F. Seam borders copy opposite edges.

32 spherical-Fibonacci rays/probe with rotated directions; 64 with the "GI 64 probe rays" row (Graphics > Lighting > Indirect light,
off at start). A miss sees the sky's light from its
direction; hits combine albedo (terrain hits sample `uGiGround`, the biome ground map baked with `WorldColour * 1.2` to match far terrain albedo, rather than untinted `uWeatherGround`), shadowed sun, lamp light and previous probe irradiance.
**Bounce intensity and saturation** (`GiShaders.HitShadeAt(bounce: true)`: the probes', the cache's and the characters' rays, not reflections): Graphics > Lighting > Indirect light > **GI bounce intensity** scales the sun and lamps at a hit (`SunLight.w`, 1 at start: physical) and **GI bounce saturation** the hit's colour away from or towards its Rec. 709 grey (`extra.z`, 1 at start: the surface's own colour). Both are look rows outside the quality tiers. The ambient and the probes' light at the hit are not scaled, so the bounces past the first are not multiplied again. Metal uses the same shader and constants (untested on macOS).
**Summed as light** (`giDecode`, `giEncode`, `GiProbes.LightPower`, `extra.w`; the probe trace and blend, the cache, the characters' gather): the game adds its lights in the values it shows, which the display raises to 2.2, so two equal lights show 4.6 times one. Each ray's light (`colour * (sun + ambient + lamps)`, the sky's at a miss) is decoded by 2.2, the rays are summed, and the sum is encoded again before it is stored; every reader takes it as the game's ambient, unchanged. The bounce intensity scales the sun's and the lamps' part of the decoded light. The characters' ratio to their open ambient is taken decoded and stored encoded. Summed encoded, a strong bounce beside the sky's light was exaggerated and a weak one lost: people in shade over red ground glowed orange. **Observed** (the Hub, 15:00, clear, a character 20 units from a placed Storm House's wall, both in its shade; hybrid tone map, linear R/B before and after): shoulder 5.6 and 3.4, lower back 8.8 and 5.5, skirt 3.0 and 1.7, wall 1.7 and 1.3; mean brightness of eight views in three towns and two bars, day and night, up 1 to 4 %. Metal uses the same shaders and constant (untested on macOS).
**Light from irradiance** (`radianceFrom`, `skyLight`): the sky's cube and the probes hold irradiance (a cosine sum over a hemisphere); a ray
that takes the irradiance towards its direction as the light from it sums the cosine twice and mixes in the far half (the ground, under a ray
just above the horizon). In the first two spherical-harmonic bands E(d) = a0 + 2/3 a1.d, so the light is 1.25 E(d) - 0.25 E(-d) (clamped at 0)
and its cosine sum gives E back. Used by every miss: the probe trace, the characters' gather and the radiance cache (there the probes' irradiance
at the ray's end, the sky's where they do not reach). **Observed** (Howler Maze, 09:36, clear, the user's look with the adaptive exposure off,
laptop 1920x1080, mean of the rows below the horizon): the cache took the open sand's blue from 113.9 (GI off) to 104.4, now 112.3; red 131.7,
126.3, 126.3 (the bushes' and the ground's shade within the cache's reach).
Interior lamps with loaded owner masks cast visibility rays at bounce hits; furniture/walls
between a hit and the lamp block that source, while openings can let light outside. [Lamps](render-lights.md).
Negative backface distances mark solid occupancy; >=25% backface rays lowers probe validity.
Blend validity with the irradiance's hysteresis: noisy occupancy cannot toggle a probe's full
contribution each update. A moved/new probe starts without history; persistently invalid probes
fade to zero (snap below0.001). Cosine-weight irradiance, cosine^50 distance moments; hysteresis
adjusts with cadence and is the 32-ray memory at either count, so 64 rays halve the noise variance at the same response.
Four-phase round robin; far probes every second round, fog-hidden probes slower. Preserve the
same effective history when updates slow; a newly invalid tile cannot contribute stale light.
`GiProbes.AdaptiveHysteresis` (shared with `MetalProbeGi`, untested on macOS) holds steady `0.97` at rest/1x, eases to `0.88` under time acceleration, and drops to `0.55` for three full probe rounds on sudden sun/hour jumps (`LightingFast`), while `GiCache` / `MetalGiCache` force stride 1 so visible radiance-cache cells converge together without patchwork.

Eight neighbouring probes use trilinear, facing and Chebyshev visibility weights. Near cascade
wins, far fills outside near, the sky outside both, scaled by `giFarHemisphere` (`1` on level ground, `0.59` on a wall, so distant cliffs do not jump brighter past the
probe edge), plus the sun's light off the ground in view, `giFarBounce` (the ground colour map at mip 2 x the sun on level ground x the ground's share
of the hemisphere). Used in `GiResolveShaders.Resolve`, `GI_IN_SHADER` and for the cache rays that end below the horizon with no probe there.
Without the bounce the undersides of far boulders over a sunlit plain were near-black blotches (**Observed**, Okran's Pride from its north end looking
south, 13:00). **Verified** against the cache on the same rocks (the resolve forced to the fallback, two massifs in Okran's Pride and west of it, 13:00,
1600x900): the darkest tenth of the rock pixels 26.0 against 24.3 and 30.7 against 29.3 of 255, the mean within 4 %. A point whose near probes are all invalid looks
up again one cell along its normal before falling back to the far cascade.
A room's point (lit as an interior) takes the room grid's probes alone (`giRoomIrradiance`), by the share of the grid's window and height it is
in; the rest, and the whole with no room grid placed, is the rooms' fill alone. The outer cascades' probes stand outside in the sky's light or in
the walls and the ground round the room: the foot of a tower's wall read a pale band of the far cascade at night (**Observed**, a tall tower room
at night), and taken by their trust (`giTrust`) the few a room's point barely sees of the 128-unit grid left black blotches that changed with every
probe update (**Observed**, the Hub's south bar at 14:20 with Leaf inside, probes only, 1920x1080, paused, the camera target 200 to 600 units off
the bar: up to 670 pixels a frame on the bar changing by over 30 levels before, none after). The hybrid cache gives such points their own light.
The room grid is a grid of its own, not the near cascade moved into the room. As the near cascade's other layout, each placing or dropping
started every near probe over: the town round the building changed its light in large patches (**Observed**, the Hub with Leaf in its bar,
probes only, 1920x1080, the room grid placed with the camera 200 units off the bar: 6.6 levels mean difference on the ground, 95th percentile
21, against 0.5 with the camera 730 units off), and until the probes' first blend (up to 4 frames) the street's shaded points took the far
cascade's probes standing in the buildings. **Observed** (a town bar with its interior in view, the camera target at 62234, 6022 by its front
steps, 08:57, the camera 571 off at pitch 38, probes only, 1920x1080, paused; the target panned 240 units along the bar's front, where the cover
test placed and dropped the room grid 8 times): the feet of the neighbouring building's shaded walls black for 1 to 3 frames after each, the
pixels under 14 of 255 42,900, 46,100, 65,500, 42,600 over four frames; with the room grid apart 43,900, 43,500, 43,200, 42,800, the camera's
own glide. GPU `gi` stage (RTX 4070, same view): 0.37-0.38 ms with no room grid placed, 0.37-0.42 ms with it.
**Observed** (Hub bar, debug colouring): at the 32-unit room grid every probe round wall/corner/floor
points can sit in walls, the raised floor or furniture; the far cascade then painted them near black. GI replaces envDiffuse; per-fragment path also
scales specular ambient by luminance ratio clamped0..1. Reflection probe use is a separate switch.

**Observed** (#3210, rooftop stalls and barrels darker than the open roof). The raster and ray paths use the holder?s roof cover for exterior layout furniture, separately placed furniture and loose items. An uncovered roof takes outdoor light even inside the hull. Inside-only parts retain room lighting.

Also the doors of a building in the interior view, whatever floor they name (15 base-game door leaves are floor-1 parts, shown on every floor: as outside parts they took the outdoor probes, dark inside the walls, a black door from inside, **Observed** in the Bane of Okran bar at night). Also a part of a building in the interior view at or below the viewed floor (floor 0 too: the top of a wall the view cuts open sits under the hidden wall above it, and the hybrid cache flickered there, **Observed** in a test scene: frame-to-frame range along the rim 1.24 mean / 6.3 p99, paused, against 0.53 / 3.3 with this): its slab is seen from inside the cut-away room. **Observed** (Ancient Lab with the Forgotten Buildings ceiling planes, views 1 and 2): such a slab took the raw GI, which the hidden floors above and a one-sided ceiling plane over it blackened (mean luminance 11 against 31 with Indirect light off, the game's flat ambient; **Verified**, decompiled: the game has one ambient, no indoor lighting mode, and its sun and shadow maps light a viewed floor as outdoors). Taking the indoor floor (`WorldObjectRenderer.IndoorFurniture`) brings it to 43, as with GI off; other buildings' floors are unchanged (+-1).

Interior meshes, furniture inside building masks (layout furniture, and player-placed furniture/stations
standing in another building's hull), loose items in a hull (shelves: the hybrid cache gave them nothing, **Observed** black in that scene with hybrid GI only), and indoor characters take the GI plus
what it lacks of a floor, in the ambient's hue (luminance max(GI, floor); `giFill`, shared by the resolve and the characters' gather), the floor being a share of the original ambient: `uGiParams.w - 1`, from `GiProbes.InteriorGain` (1.25, so 25 %; 2 and above the whole ambient, 1 or less none; the character editor's bar draws at 1.5, `EditorBarScene`). It is a fill light under what the probes leave dark: the game's lamps reach 7 to 12 m and were set for rooms its ambient lights, and at 5 % the corners past them were black (**Observed**, the Hub's thieves' tower by day at 5, 25, 50 and 100 %: black corners, readable with the lamps' pools distinct, flatter, flat). A floor that took the GI's hue whole once the GI reached a quarter of it turned a faint bounce into the floor's strength
in the bounce's colour: **Observed** (a tall tower room at night under four ceiling spots, the upper walls' linear RGB): spots off 0.0035 / 0.0037 / 0.0042,
spots on 0.0081 / 0.0032 / 0.0013 (the same luminance, saturated orange in probe-cell blotches, worse with probes only), added in the ambient's hue 0.0045 / 0.0036 / 0.0033.
The floor is capped at luminance 0.6 (`InteriorFloorCap`), its hue fading to grey as the cap bites: by day the sky's ambient lit shut rooms evenly, in the sky's colour (**Observed**, a Hub building at 11:30 with its roof hidden: mean 42/255 uncapped, 20 capped). Direct sun/lamps and the probe feedback remain unscaled.
- **Probe weight** (`giWeight(probes, interior)`, `GiShaders`; `kenshiLight`, the resolve and the characters' gather apply): outdoors the valid probes' share (times `uGiParams.y`), the rest the sky's ambient. An interior fragment takes its valid probes in full: its invalid probes lie in the walls, floor and furniture, and the sky lights no room. With none valid it gets the floor alone.
- **A viewed building's own shell** (`WorldObjectRenderer.ViewedShell`, the instance's half in its fourth value) is split by its triangles' planes
(`atmoStreet`, `BuildingLodShaders`; not the shading normal: a smooth bevel and a rough stone's normal map left lines and speckles): a steep face
that does not face the upright through the building's origin (an outer wall) and every face turned up (a plinth, a ledge, the top of a wall the
view cuts) are the street's, lit as the outside (no bit 9, surface bit 30: the traced sun's rays pass what the view hides, `TracedSunShaders`).
A building whose rooms are its shell (`InteriorVolume.ShellHoldsRooms`: an interior mask and an `interior` list that draws nothing, the list in
its doc, **Verified** by a scan of the merged records), or a floor missing from `InteriorVolume.InteriorMeshFloors` whose shell part stays within
the interior footprint and has a higher floor or roof above its centre (`InteriorVolume.ShellHoldsFloor`, skipping `is unwalkable roof`,
`FloorSurfaces.LowestAboveFloor`: e.g. Ancient Lab `5312-TwoStorey.mod`, where `LIST interior` draws floor 0 only and floors 1 and 2 sit in
`LIST parts` while exterior wall rings and ledges extend outside the trigger footprint, **Verified** against the game's records and mesh bounds),
keeps its faces turned up in the room (the instance's three quarters): **Observed** (issue #1027, the Ash Dome at floor 0; Mourn's Ancient Lab
`34.46:103564-Newwworld-INGAME` at 15:00, floors 1 and 2, hybrid and probe GI) as the street's, floor 1 bypassed the hidden upper floors' sun
shadows and took outdoor probes, and floor 2 leaked outdoor sky in hybrid GI and had a black centre with a bright outdoor-probe rim in probe GI.
- **Interior hits** (`GeometryRecord.Interior` bit 0, set from `WorldObjectRenderer.RayInterior` = `IndoorFurniture`; bit 1 marks what the floor view hides, which the radiance cache's and the traced sun's rays may pass; traced characters carry their `Live.Interior`; `HIT_INTERIOR` in `HitShadeAt`): a ray's hit on such an object takes its probes' light in full, none of the sky's ambient. The probe trace also treats every hit of the room grid's probes (`GI_ROOM`) as interior; the characters' gather every hit of a ray leaving an indoor character.
**Observed** (character editor's bar at night, 4 lamps, a hooded character; against a path-traced reference of the same scene, Blender Cycles fed the engine's own geometry, lights and per-pixel materials, local tooling not in the repo; this scene only): before, indoor characters took about 70 % of their ambient from the game's raw sky ambient (the in-shader probe lookup weighed 0.27-0.32 there) and the 4x floor reached them unoccluded. Engine / reference luminance on the room after the weight, the floor and the interior hits: wall 1.0, table 0.9 (2.2 and 1.3 before). Characters: [Characters](#characters). Corners/upper walls read under a quarter of the ambient under the former 4x gain (dark probe-cell blotches).

## Fog and resolve

`GiFogHide` chooses slower updates for probes hidden by placed fog without removing bounce
geometry or blindly shortening rays. Visible indirect light may depend on hidden surfaces.
Resolve divisor2: scene writes flagged normal/albedo into an extra RGBA16UI target; low-res
resolve reconstructs position from the scene depth; full-res apply depth-weights four neighbours.
The resolve runs once a frame: after the scene, or, when the water copies the scene (`WaterRenderer.NeedsCapture`), over the opaque scene before that copy (`RunGiResolve(early)`): the water writes no surface, so the floor seen through it kept the sky's ambient while the ground beside it took the probes' (**Verified**, a pond at night, GI off, probes, hybrid, before and after: a pale band in the shallows with the resolve's texels as its edge with the resolve after the water, none before it).
Unflagged/background surfaces must remain unchanged. Every program drawing into the scene pass
must write that target (`WithAlbedo`, `none` for unlit ones), including the GPU-indirect variants:
an unwritten output is undefined (in practice the surface behind, whose GI then lands on the
front fragment; seen on grass and on crossbow bolts, i.e. `DebrisRenderer`, until it used `WithAlbedo`). Without [Reflections](#reflections) a resolved surface that is an interior's or a metal's still takes the
per-fragment specular occlusion (`giSkyOcclusion`: its probes' light, the indoor floor included, over the sky's ambient, weighed as `giWeight`): without it a room's metal mirrored the whole sky, bright beads on a bed's studs and the stair treads of a closed room (**Observed**, the Storm House, probe GI, before and after). Other resolved surfaces lose it. A viewed building's face lit as the street (surface bit 30) takes the probes' share by their trust (`giTrust`), the sky's ambient the rest: by the cut-away room its probes stand in the walls and the hidden storey, and the Storm House's plinth read their dark, black with a speckled edge (**Observed**, probe GI; with the hybrid cache it keeps the cache's own light). Other outdoor points keep the probes' share: applied to all, nooks between a town's buildings lost their shade (**Observed**, a town at noon). Strong depth/normal discontinuities need rejection.
Surface bit9 marks interiors; bits 10-15 the gloss (for the reflections and the [lamps' shadows](render-lights.md#traced-lamp-shadows)), bit 16 traced and 17-18 the receiver are the traced sun's, bit 20 (with the reflections on) a puddle's water on a surface without bit 19 (the target is RGBA32UI); signed low-resolution depth preserves that class (0 empty, negative
interior). Upsampling rejects the other class so the gain cannot bleed onto outdoor surfaces.
A metal's specular colour (sqrt, 8 bits a channel) goes beside its gloss on a resolved surface: red and green in the third word's bits 16-31 (readers of the albedo's green mask 8 bits), blue in the fourth word's bits 20-27, bit 28 says it is there. A character's pixel (bit 19) uses `w` bits 20-31 for skin curvature and share when `skinBits > 0`, or when `w >> 28 == 0` (non-skin) packs worn in bit 20, 5-bit gloss (`z[28..31]` + `w[27]`), and 6-bit/channel sqrt metal specular colour (`z[16..21]`, `z[22..27]`, `w[21..26]`; 0 dielectric) for traced lamp shadows (`LampShadowShaders.BodySurface`).
**Two parts.** The resolve draws two low targets (`uPart`): the probes' light x share x haze, and minus the share x haze. Apply adds `albedo x (light + sky(pixel) x part 2)`, the sky's ambient read with this pixel's own normal as its fragment did. One texel's `probes - sky` taken from every pixel of its block left `sky(pixel) - sky(texel)` on a bumped surface: speckles in the sky's colour, bright in a room the probes leave dark (**Observed**, the Hub's thieves' tower by day, 1920 x 1080: the dark concrete wall mottled blue before, even after; outdoors the same view differs by 1 % of the mean).

## Hybrid GI

`gihybrid` (Meitou switch, **off by default**, Graphics > Lighting > Hybrid GI). `--gi-hybrid <relocate,clouds,cache>` turns it on with
the listed parts only. Each part is also a plain on / off row under Graphics > Lighting > Indirect light ("GI probes out of walls", "GI cloud shadows", "GI radiance cache"), read each frame. All three also on Metal ([Metal](#metal)).

**Probe relocation** (`relocate`; RTXGI's rule, `GiShaders.ProbeRelocate`, needs the resolve; runs whenever probes resolve, in both probe-only and hybrid GI while "GI probes out of walls" is on — **Observed**, Sho-Battai at 14:21: without relocation, probe-only GI left 4,204 pitch-black leak pixels on the Noble House's shaded lower balcony and wall corners, reduced to 0 with relocation on, at no measurable GPU cost). Offsets stay in world units per atlas
tile, in `offsets`; relocation reads the frame's rays before the blend. Over a quarter back faces: through the closest back face, half the
clearance past it. A front face nearer than the clearance (0.2 of the smaller spacing): towards the farthest hit, half the clearance, when
that lies across from the closest one. Clear: back towards the grid place by at most a quarter of the clearance an update
(RTXGI goes all the way; single random-rotation rays make that jitter), never past the closest hit. A move past 0.45 of a cell is dropped, and that
probe stays invalid through the blend's own count; a sleeping probe keeps its place. History is kept across a move, and a scrolled tile drops its offset.
`GiShaders.ProbeOffsetPublish` writes three bytes (half a cell, 127 none) as one exact integer into the frame slot's `uGiBase`, in the rows below
the column bases, and `uGiGrid[2c+1].w` says they are valid: no new binding or frame constant. `GiShaders.Relocating` patches the reads into the
trace, the resolve and the programs that keep reading the probes themselves (`WithAlbedo(inShader: true)`), so the other world
shaders and `ProbeSampling` keep their text; the patched programs carry one uniform test per probe while off.
The per-fragment path (`--gi-resolve 0`) and the gi-reflection bench do not read offsets, so relocation runs only with the resolve.

**Cloud shadows** (`clouds`). The sun at a probe's hit takes `atmoCloudShadow`, the lit fragments' own function, so shaded land stops bouncing sunlight
and probe light follows the clouds at the hysteresis' pace. The sky seen by a miss is not dimmed. Shafts: [render-shafts](render-shafts.md).

**Radiance cache** (`cache`; `GiCache`, `GiCacheShaders`, needs the resolve). World-space cells in a hash table, with eight candidate slots per key
and 152 bytes per slot. Both backends allocate 2^18 slots (38 MiB), or 2^17 under pressure or with a budget up to 8 GiB, and releases the cache when disabled.
Keys contain the cell position, level and nearest normal axis (six, interiors apart). Rays skip floor-view-hidden parts for up to
six passes (`GeometryRecord.Interior` bit 1), preventing cut-away exterior shells and hidden upper-floor beams from casting ghost
shadows or flickering wall cells. When an interior cell's ray skips a hidden part and misses all drawn geometry (escaping out a cut-away roof),
it reads the room probes at the cell's origin (`cachedRoom`, no sky fallback) instead of sampling outdoor sky/probes. **Observed** (the Bughouse's interior, cache toggled): the hidden wall's floor band shrank from
54,000 pixels to 22,400. Upright terrain-blend fillets (`atmoFillet`, `|nFace.xz| > 0.5`) gather from the surrounding `+Y` ground cells without
touching them (so dropped fillet points do not pull ground cell centres into flared foundations or below displaced terrain), always populate their own face cell (`pFace`, `nFace`), and let whichever side has cache coverage carry the other's missing confidence instead of leaking coarse probes.
Size `FinestCell` 4 units, doubled per level so a cell keeps about 1/`CellsPerHeight` (96) of the view's height at its eye distance (the whole view's angle, so screenshot
tiles agree); the next coarser level blends in over the top 40 % of each level's distances, the second-nearest axis within 0.2 of the diagonal. Out to `Range` 14000, about where the traced coarse terrain may end; the cells keep their size on the screen, so the distance adds only the part of the picture it covers.
Per frame (`gi cache`): **evict** slots no texel touched for 600 frames (120 past half full, 30 past 5/8); **touch**: each low texel of the resolve (same pixel; the flat
normal from the depth, but where it turns over 45 degrees from the stored shading normal (a silhouette, a crest, a pixel-thin part) the plane through one neighbour
per axis nearest that normal, else the shading normal: no texel takes a plane it is not on) makes its cells (two levels x two axes at most) and adds its position and normal into their sums (12-bit fixed point within the cell),
listing each cell due a trace once (`cellDue`; the others are only stamped as seen); a plane the eye sees a cell through from behind (one-sided, within `OverlayReach` 12 units over it: `overlayOver`) is not drawn, but its front stopped every ray of the cell, so the rays pass fronts turned from the eye up to twice that height (**Verified** on a placed ruined Outpost S-IV at 22:00 from four sides: black patches on the deck before, none after); **trace**: one workgroup per listed cell, `RaysPerCell` 32 cosine rays from its surface point (the texels' mean, but along the cell's axis the texel farthest out: a cell holds every surface facing its axis, and the mean of two stair treads lies under the upper one, where every ray ends at once; **Verified** on the user's save at -51509, 2820, 15.18 h: black smudges on a stair's treads with the mean, none with the farthest; averaged over up to 64 frames, but along its normal never behind this frame's mean: the average alone lagged behind a surface that moves, inside it, and the cell went black while it moved (**Verified** on a town gate opening, pictures back to back before and after: black blocks on the leaf before, none after; the Hub bar's door closing at 14:00, 2560x1440 DLSS, the same with this rule as with the frame's farthest texel; a rotor's blades not checked); the frame's farthest texel alone moved with the upscaler's jitter, a retraced subset's light changed by over `ChangeShare` and the cell dropped its others, dark spots of a cell's size blinking on a still wall (**Observed**, a player's half-buried hall at night lit by lamps, 2560x1440 DLSS, paused, connected spots of 8+ pixels changing by over 4 of 255 between frames on the back wall: 1.15 a frame before, 0 after, 1.06 and 0.04 after an orbit, 1.44 and 0 with the game running; `gi` 2.90 ms both)),
`Reach` 150 or 16 cells (`ReachCells`), the longer: 256 units from about 1900 of the eye, 2048 at the range's end, so distant ground takes the shade of the hills, ruins and rocks between the far probes (**Observed**, rocky coast near 9505, 85226, 06:55, paused, one session: against 4000 and 150, gullies, wreck undersides and the ground under trees past 4000 units up to 14 / 255 darker, the hillside 2 on average, frame-to-frame 0.59 against 0.63 / 255; 48 cells the same mean; Metal untested) (a ray that meets a smoothed rock's back face within `RockSmoothing.RayDeviation` over its cosine, at least 0.2, goes on from there: the rock is drawn that far under the flat mesh the rays see, as for the [traced sun](render-shadows.md#traced-sun); **Observed** 2026-12-16, a boulder in shade in the Southern Hive: black patches on its face with the traced sun on or off, gone with this), shaded as a probe ray's (`GiShaders.HitShade`; a miss reads the probes at the ray's end, turned into the light from its direction (`radianceFrom`, [Probes](#probes)); a back face is shaded as a surface, since drawn-one-sided canvas is hit from below and reading the probes at the ray's start there varied per frame, **Observed** probe-leak2 deck under the tents, paused frame-to-frame luma range 1.8 -> 0.6, 0.56 with GI off; clamp 16
a channel). Each frame traces one of `Ring` 16 direction subsets (a Fibonacci lattice shifted by the subset's R2 point and a per-cell random shift); its mean replaces
that subset's slot (E5B9G9R9 word) and the cell's light is the mean of the subsets it holds. Past a frame rate where the ring would take under 1 s (`GiCachePace`, 0.5 s on Metal; a subset a frame is 0.53 s at 30 frames a second, 0.1 s at 165) the cells take turns, each every 3 or 5 frames by its seed (new cells and a fast change of the sun every frame), each turn the subset after its last. The waits are odd so a cell sees every phase of the upscaler's jitter (at 4 or 8 frames its averaged point kept to a few of them). **Settled cells back off**: every four traces running that give what the subset held, within `SteadyShare` 2 % of the cell's light, double the wait, up to 8 turns (33 frames); any other result, 16 frames unseen or a surface moved out past the cell's point ends it, and a cell within its rays' reach of one of the 16 nearest moving objects (Vulkan; Metal's scene holds none) keeps the plain turns. All of a cell's texels get the same answer: summed from some of them its point moved and its light with it. **Observed** (2026-12-25, RTX 4070, 1080p native, `hub-spin`): the pass 2.30 -> 0.77 ms in the still view and 2.29 -> 1.70 spinning at Ultra, 2.36 -> 0.82 and 2.46 -> 1.74 at Extreme; the Hub paused at 22:00, seven lamps switched off and on: followed as fast as with every cell on plain turns, a settled picture as steady. Metal untested. Plain turns alone: **Observed** (RTX 4070, Ultra, 1920x1080 at scale 1, `bench-bases-2026-10-27` from zoom 600) the pass 3.1 ms with every cell traced each frame, 1.6 with a turn every 4, 0.45 without the trace; **Observed** (a town at night, 2560 x 1440 native, 75 frames a second) the pass 1.57 -> 1.20 ms, a still picture at the noise floor (4 pixels over 8 levels of 255 against 2). A still scene's cell therefore holds a fixed set of 512 rays and does not
change; a change of light is followed linearly over 16 frames, except that a subset traced again whose light moved by over `ChangeShare` 50 % + 0.015 linear from both its previous trace and the cell's mean drops the cell's other subsets (skipped while warming), and settled cells (`kept >= 32`, within `0.05 * s`) freeze sub-cell DLSS jitter drift on their ray origin so dark interior walls do not blink on a settled camera. A cell holding fewer than `FirstSubsets` 4 traces 4 at once (2 when over 4096 cells are listed: fast zoom/orbit bursts converge in 2 frames). **gather**: per low texel, per level and axis, the 8
cells whose centres surround it, weighted trilinearly x exp(-|tangent-plane distance of the cell's point| / half a cell) x facing^8 x subsets held; alpha = the
subsets' share x 4 (full from `FirstSubsets` 4), x the found weight over `MatchFloor` 0.25 of the found cells' trilinear weight (cells only on another plane or facing away leave the
texel to the probes; at 0.05 the cache took the cloth and stalls' edges and a still picture changed more, 0.052), fading over the last quarter of `Range`. The resolve takes it over the probes' light by alpha (indoor gain, haze unchanged); the probes' share is first capped at the cache's own light in proportion to `cached.a` (fading to
the probes alone over the last quarter of `Range`): the probes do not see contact shade, so where the cache is unsure they may darken a texel without freshly created low-confidence cells clamping probes to black.
No screen-space history: a surface uncovered by a character or turned back into view finds its cells as they were (kept while untouched); only never-seen surfaces start
new cells. The cache does not trace characters (`GiMask`), so they leave no trail in it; characters and grass keep their in-shader probes.
**Observed** (8-bit mean |difference| with 99th percentile; 1280x720, no upscaler; probes only / the former screen-space near field / the cache).
Hub (new game, 14:00, still camera after 600 frames, 15 frame pairs): frame-to-frame 0.059 / 0.093 / 0.044, the cache with its trace frozen 0.044 (the rest is the
scene's own motion); pixels changing where the probes-only picture does not: 11.2 % for the near field, 1.0 % for the cache. Orbit 1.5 deg/frame, frame 24 against the
settled picture: 0.96 / 3.3, 0.96 / 4.0 (a bright band trailing the character), 0.95 / 3.0 (none). A character running past: 2.45, 2.49, 2.51 (rows below the horizon;
the character's own pose dominates). Other scenes: a close-up on sand by day, orbit 0.5 deg/frame 1.09 / 3.0, 0.77 / 2.0, 0.78 / 2.0; a night scene with lamps, still 0.025, 0.012,
0.012 (the probes alone drift in the dark); a night scene with water: the isolated bright pixels are the same count with all three (and with the GI off: not the GI's).
Sun jump 14:00 to 17:30: within 0.2 of the near field's error each frame (most of the lag is the probes'). With DLSS (1600x900) the orbit error is the upscaler's (2.3-2.5 for
all three). About 20,000 cells listed a frame and 47,000 held after an orbit (Hub). Cost at 2560x1440, DLSS Quality (low target 854x480), quiet GPU: `gi cache`
0.36-0.37 ms, `gi near` 0.55-0.57 ms. An interior (17:14, rain): the room's surfaces read the game's ambient (the GI is below it, Indoor GI's floor at the former gain of 4), the same with all
three; another scene: still 0.115 / 0.132 / 0.104, pixels changing beyond the probes' 7.0 % / 0.9 %.
**Unknown:** an interior lit above the ambient floor (a test interior renders black offscreen at night); dune crests (thin lines there keep alpha 0.3-1: the cells' facing weight; with the probes capped at the cache's light they can only darken there); thin surfaces sharing a coarse cell with the floor
beside them (the plane weight keeps other cells off, not the cell's own mean point).
## Reflections

`ssr` Enhancement, off by default; `Gi/SsrShaders.cs`, `GiShaders.Reflect`, `PostProcess.Reflections.cs` (Metal: [below](#metal)). Replaces the sky cubemap's
reflection (`uAtmoSpecular`) on surfaces that write the surface target; water writes 0 and keeps `ReflectionPass`; characters, foliage and grass write 0 too (they
read the probes in shader), so they mirror nothing but appear in what others mirror. Runs after the resolve, before shafts, fog volumes and SSAO.
With the switch on, `uGiParams.z` gains bit 2 (bits: 1 resolve, 2 reflections, 4 traced sun, 8 the sun written apart, 16 the traced lamps, 32 the normals
stored for a code mod's post pass, which changes no light): every lit fragment writes the target, `1 + gloss * 62` in bits 10-15 and bit 8 only if it takes the probes (so
without probes, and on interiors with **Indoor GI** off, reflections run with no resolve). Off, the words written are those of before.

- **March** (resolve size, 1/2 without it): gloss above 0.25, reflected from the stored normal, 40 screen steps with inverse depth linear, 5 halvings, up to 3000 units.
  A hit counts up to 6 units behind the depth or 1.5 march steps. A rejected hit: from behind (stored normal), or within 4-12 units (a normal-mapped ray under its own surface). Fades at screen edges (6%) and the last quarter.
- **Rays** (needs a probe trace this frame and storage on RGBA16F): the same ray for every glossy texel, against the traced scene and its characters, up to 4000 units,
  lit as a probe ray (no specular, no haze). A character hit takes its part's diffuse and head maps (mip 1 here, 4 for the probes), the darkening the colour pass applies and the hair's tint; skin tone, dyes and vests are left out. A hit replaces the march (world space first); a miss keeps what the march found (grass, water, particles are not traced) and
  proves the sky open past it. No rays: the march, then the sky, occluded.
- **Bands.** On a [ground band](render-objects.md#terrain-object-blend) pixel (the fillet bit) the shading normal is the ground's, so the reflected ray can head into the wall: march and rays bounce it off the real face, taken from the depth (`ssrFace`, `ssrOutward`). **Observed** (a Concrete Wall across a swamp's shore, 12:00): dark blots and glints along the wet wall's foot before, none of the blots after.
- **Shade** (same size), two low targets (`uPart`), hazed as the fragment was, per unit of BRDF: the light the rays found, and the share of the sky's reflection kept, less one.
  The kept share mixes the occluded share to what the hits leave by gloss 0.25-0.45. Every surface passes here: **specular occlusion** is recovered from the resolve's two texels
  (`1 + lum((probes - sky) * share) / lum(sky)`, clamped: `kenshiLight`'s ratio) and needs no extra read of the probes.
- **Cone** (in Shade): the hits within the disc a rough surface's cone covers at their distance (radius = distance x half the roughness squared, at most 16 texels; 16 samples find the distance, 32 average) are averaged on a fixed spiral, over texels of this surface only.
- **Apply** (full size): depth-weighted upsample of both targets as the resolve's: `BRDF(pixel) x (light + sky(pixel) x kept share less one)`. `sky(pixel)` is `kenshiLight`'s read of the cube (a puddle's, bit 29 of a surface that is no lamp receiver: the dome's sky, `atmoSkyReflection`) with this pixel's normal and gloss, so what the fragment took is taken back exactly; the BRDF is this pixel's Lazarov BRDF with its own specular colour (the surface target's, 0.04 without one).
  With one texel's `seen - sky` and a specular colour of 0.04 for all, a metal kept nearly its whole reflection of the sky in a shut room (its BRDF is many times a dielectric's) and bumped glossy surfaces kept `sky(pixel) - sky(texel)` as speckles (**Observed**, the Hub's thieves' tower by day: iron bands and trims glowing gold in the dark with Metal on buildings on or off, the game's own metalness; dark after).

A wet surface goes to gloss about 0.45 (`makeWet`). The ray is the lobe's dominant direction (`kenshiLight`'s sky lookup: towards the normal as the surface roughens), the
same every frame and from the march's fixed step offsets: a lobe sampled anew each frame (as before) left the upscaler noise it could not average out.
GI per fragment (`--gi-resolve 0`) leaves the reflections off: its fragments already occlude a term the shade cannot recover.
Rays and march per block use one surface; `sky` is that pixel's, so a noisy normal inside a block leaves a small error at grazing angles.
**Observed** (the close-up on sand by day, the user's settings: DLSS at 0.67, paused, hidden HUD, live frames through the control channel; mean |frame - previous| over 7 frames, 8-bit):
the stochastic lobe 0.214 with the reflections, 0.155 without (noise on the crate's metal and the machine); the fixed direction 0.181, 0.174 without. The night scene
with water: 0.052 against 0.044. No pixel brighter than both the frames around it and its 5x5 median by 24 levels, still or orbiting, in either scene, with
any switch off (no fireflies on dry ground found; the bright points on that scene's water are there with the GI off and with the game's water). Cost at 2560x1440
DLSS: `ssr` 0.11-0.12 ms either way.

## Characters

A character's light from the probes alone is the probes' at its place, metres apart and blind to its own hood, arms and clothes. Meitou gathers it on points fixed to each character's surface instead. Needs a probe trace this frame, the surface target and the characters in the traced scene (`GiScene.TraceCharacters` / `MetalGiScene.Characters` keep them in the traced scene even without traced sun or lamp shadows); not GTAO. Graphics > Lighting > Indirect light > **GI traced on characters** (`PostOptions.CharacterOcclusion`, on at start; shown while the indirect light is on): its own switch, where turning ambient occlusion off was the only way to its cost.

- **Surfels** (`CharacterLightShaders.SurfelList`, `SurfelWeights`; `CharacterSurfels`, Metal `MetalCharacterSurfels`): a part's surfels are the vertices its level with the fewest indices uses (the generated reductions and the file's own levels; the full mesh without either). Up to four new maps are allocated and built per frame, always from that frame's resident meshes. Remaining visible parts retry on later frames. Each map stays for 600 frames after its last use and stores the surfel list, then for every vertex (including surfel vertices themselves, avoiding point spikes and letting covered surfels yield cleanly to open neighbours) its 4 nearest surfels in the bind pose facing its way (normals within dot 0.25), weighted (1 - d / d5)² to nothing at the fifth's distance; each vertex also joins its nearest surfel's members (32 slots a surfel, the slot picked by a hash of the vertex, the highest vertex kept where two meet: the same members whatever order the GPU runs in). The surfel count is read back once the frame is done, so the gather dispatches the surfels, not their bound. 36 characters: 50 k surfels for 335 k traced vertices.
- **Gather** (`CharacterLightShaders.Gather`, wrapped in `GiShaders.Relocating` so bounce hits read relocated probes when probe relocation is on, `GiProbes.TraceCharacterLight`, `PostProcess.RunCharacterOcclusion`, shared with Metal `MetalScreenRays`, untested on macOS): a workgroup a surfel, skinned with the frame's palettes as drawn, `Rays` 32 rays leaving from its members in turn, each in a fixed cosine-weighted direction about its member's normal (one spiral in a basis whose singular direction is straight down), from 0.03 units off the surface, against the traced scene and its characters (`GiMask | Characters`, back faces culled), up to the near cascade's ray length. Nothing is random: a still character gathers the same light every time, and the light moves with the surface, so the screen-anchored patterns (4 rays a pixel over 8 x 8 blocks, shifting with the camera, the DLSS jitter and the pose) are gone. Hair parts gather nothing. A surfel stores its rays' light over the smooth sky basis (`ratioBasis = sky + BasisFloor`, `BasisFloor` 0.05, ratio capped at `MaxRatio` 16), and the apply multiplies the pixel's own `sky + BasisFloor` by it: the light follows the pixel's normal across a fold and its normal map without probe-bias discontinuities near walls and doorways (a probe lookup biased 28.8 units along `normal` pushed `q` through nearby walls into closed rooms, collapsing the denominator to ~0 and blowing up sunlit parts to white / crushing wall-facing faces to black). **Observed** (a running character's trousers in a wall's shade, zoom 60, GTAO on, the on/off luminance ratio at one paused pose): storing the light itself, which the apply put in place of the pixel's ambient, left bright and dark patches the size of several surfels; the same with surfels 4 times as dense, with 128 rays, with the rays leaving from the members and with the covered rule off; one surfel a vertex or the light over its ambient left only the folds' creases. A surfel whose rays meet a character round 0.5 units (`CoverDistance`, smooth band ±30%) ramps its share log-linearly down to 1/32 (`CoveredShare`) across 45–75% covered (`CoverShare` ± `CoverShareBand`), and smoothly blends the contact-filtered vs unfiltered mean (`kept.a` 2–6) and buried fade (`seen.a` 1–6), so moving limbs and garments never snap across a 32× weight cliff (**Observed**, a character running along a shaded wall near sunlight, 1920x1080 clear, zoom 25 and 50, back and front views: before, 17 k–27 k pixels flipped across the hard covered cutoff each stride with up to 10 k-pixel frame swings, plus 200–3.7 k pixels flipping across the contact cutoff, popping bright/dark patches across skirt, belt, arm and back; smooth transitions plus temporal blending remove the pops while keeping contact shade). Each gather temporally blends the surfel's ratio and share with its previous value via a frame-rate-independent exponential decay (`CharacterLightShaders.BlendFactor`, `TemporalTau` 0.14 s steady, `FastMoveTau` 0.04 s past 4 units moved, 1 on first gather or teleport > 16 units; still scenes converge to the exact deterministic value; shared with `MetalTracedCharacters`, untested on macOS). `Expand` spreads the surfels' light over the traced vertices (half4 at byte 12 of the traced vertex, a = the share known), `Pixels` traces from the eye to each character pixel's depth (Characters mask, within 0.05 + 3 pixels) and reads the light at the triangle hit, barycentric. **When** (`Period`, `Due`, `CharacterLightShaders.ShouldGather`, shared with `MetalTracedCharacters`): by the character's size, its sphere's radius over the distance to its centre: every frame above 0.35, then every 2, 4, 8 frames as it halves, four times as rarely while its pose is held and it has not moved (distance² ≤ 0.25); moving past 4 units from its last gathered anchor (`GatheredAnchor`) triggers an immediate re-gather so stale shadow light is never carried into sunlight; turns spread by a hash of the key (the keys' low bits put a crowd on the same frames).
- **What a hit is lit by** (`HitShadeAt`, as a probe ray's): the sun through a shadow ray, shadowed by the characters too (`SUN_MOVER_SHADOW`); the lamps, likewise, through one ray a hit (`gatherLampSeen`, `gatherMoverLamps`: the lamp tiles hold the still world only; of the lamps lighting the hit one is picked with the chance of its light there over the light met so far, and what the characters let through of it scales the lamps' light together; a lamp within 1.5 units of the hit is not asked). **Verified** (the bar's reference zones, gathered light over the reference's indirect, face to hood's inside: every lamp asked 0.96 1.24 1.15 1.04 1.36 0.52 0.78, one picked 0.97 1.24 1.15 1.04 1.37 0.52 0.77, none asked 1.00 1.25 1.21 1.06 1.52 0.52 1.24). The dome scene (2560x1440): the gather 11.7 to 8.4 ms; the probes' light there ([Interior hits](#probes) rule). A miss is the sky's ambient. A hit on the back of a body's or a garment's face (not hair cards) left from inside that piece: it is left out of the surfel's mean and counts as covering, and a surfel with fewer than 4 rays left (`MinSeenRays`) keeps no light. While GTAO is on (`GatherPush.Contact`), a character met within contact range weighs part of the ray only in the mean, nothing below 0.1 units, in full from 0.25 (`ContactStart`, `ContactEnd`); without GTAO such rays weigh in full and the gather keeps that contact: a scabbard on the back, a garment's own folds and a belt on the trousers are finer than the surfels, which spread them as dark patches moving with the gait (**Observed**, same scene, the same paused pose with the switch on and off: on/off luminance showed swirls on the trousers and a patch round the scabbard, gone with the rule); the screen's occlusion draws them per pixel. A surfel whose rays nearly all meet such contact (weight under 4 rays) takes the mean of every ray that left it. Shaded, such rays read the lit side's light through the skin (**Observed**, the bar: 18 % of an armpit fold's rays, a glowing streak where the path-traced reference has a dark fold); counted as black, they darkened every surfel near a part sunk into another, an animal's leg in its body, in patches that moved with the gait (**Observed**, Sho Battai at 8:30, a garru in a building's shade, the ratio of gathered to probe light at one pose with the rule switched in the session: pixels under 2/3 of it 14 k-23 k before, 5 k-9 k after, at the legs' joints). A hit on a character takes its ambient times the share stored at its traced triangle (its surfels' last gather, spread to its vertices); where none is known yet, the ambient alone.
- **Ray colour** (`CharacterRenderer.RayTint`): a body's hit multiplies its maps by 0.7 and by 1 - skin tone (masks taken as 1; without the tone a dark skin returned several times its light), worn items by 0.8, hair by its colour x 0.7.
- **Apply** (`CharacterOcclusionPass.Apply`, shared with Metal `MetalPostChain`, untested on macOS): the pixel's light, or where it has none the mean of its 3 x 3 neighbours on the same surface (`uAlbedo` bit 19, depth within 0.004 z + 0.05), else the probes' light kept; the scene's ambient (as `kenshiLight` took it, view-biased `v = normalize(uGiEye - p)` with `giWeight` and the floor) is swapped for `mix(sky, (sky + BasisFloor) * share, uGiParams.y)` matching `Gather`'s smooth sky ratio basis. The scene loses albedo x (ambient - gathered), times the haze's transmittance, and gains where the rays found more. What the fragment took of the sky beside its diffuse (the ambient's specular, skin's sheen; luminance packed in the sun term's alpha, [Traced sun](render-shadows.md#traced-sun)) becomes the same share of that difference, in the gathered hue: left alone the sky shone on a forehead under a fringe. For a character whose light is gathered `kenshiLight` gives that reflection its ambient's hue (no blue veil indoors; not where the probes do not light the fragment, as nothing is gathered there), but for its metal share (`atmoMetalness`), which keeps the sky's reflection and is left out of the gather: the hemisphere's share dulled metal plates in surfel-sized patches (**Observed**, samurai leg plates in the open by day, front and back, char GI on and off). The earlier visibility trace (`CharacterOcclusionPass.Trace`) is not called.
- **Observed** with the per-pixel gather this replaced (editor's bar at night, 2560 x 1440, a hooded Greenlander, and a close-up on sand by day; against the path-traced reference as above, same albedo, same display chain; two scenes only, one frame each): engine / reference luminance in the bar, before all character work / now: face under the hood 3.85 / 1.0, shadowed shoulder 4.35 / 0.93, clavicle - / 0.98, lit chest 1.49 / 1.0, armpit 5.64 / 1.14, hood's lit top - / 0.65, inside of the hood's fold 0.008 absolute (0.024 before the [worn rule](render-lights.md#traced-lamp-shadows)), the reference's 0.015 with its cloth sheen, 0.006 without. Outdoors 0.84-1.12 by zone. The armpit's gathered light is 1.14 x the reference's indirect light. The reference's cloth sheen weight is an unsourced choice, so the hood's top is not a settled gap.
- **Cost** (**Observed**, 2560 x 1440 DLSS 0.83, uncapped, `gpu-times` over 300 frames, the stage with the gather on minus off; 36 player-faction characters in a 6 x 6 block outside the Hub's thieves' tower, 14:00; one session per build): crowd at zoom 75 1.48 ms with the per-pixel gather, 0.67 now; close-up at zoom 14 3.26 ms, 0.91 now. The pixels' lookup is 0.1 ms of it.
- **Indoors** (`job.anchor.w`, a character inside a building's hull and under its cover, `InteriorVolume.CoveredWhenReady`, so walkable roofs and uncovered exterior stairs take outdoor GI): a ray's light takes the rooms' fill as the room's pixels do (`giFill`, `CharacterLightShaders.FillFor`); with Indoor GI off the fill is below 0, the character gathers nothing and the apply leaves its pixels alone, so it keeps the game's ambient and sky reflection like the room round it (its rays would bring the probes' light off the walls, without that ambient: **Observed**, a bar at 6:46, people at 1 to 2 of 255 on a floor at about 100). When a character crosses an indoor/outdoor boundary (`GatheredInterior != c.Interior`, Vulkan `TracedCharacters` and Metal `MetalTracedCharacters`, Metal untested on macOS), `ShouldGather` triggers an immediate re-gather and `BlendFactor` snaps to 1 so stale indoor or outdoor surfel light does not linger across a doorway.

## Metal

`Metal/Gi/MetalProbeGi.cs`, `MetalGiScene.cs`, `MetalTerrainGrid.cs`, `MetalBuilds.cs`, `MetalGiResolve.cs`: Vulkan's probes, resolve and relocation over
a Metal traced scene, running the **same shaders** (`GiShaders.ProbeTrace`/`ProbeBlend`/`ProbeInvalidate`/`ProbeRelocate`/`ProbeOffsetPublish`,
`GiResolveShaders`); only the host code is Metal's.

- **Gate.** Hardware ray tracing only: Metal's Apple9 family, M3 and later (`MetalContext.TracesInHardware`, its `HasRayQuery`, the
  benchmark record's `rayQueries`). An M1 or M2 reports ray tracing in software; a save load with the probes on froze an M1 Pro
  (**Observed**), so they count as having none: no probes, no Indirect light switches, Ultra and Extreme refused (exit 5). On by default
  elsewhere; `--no-gi` turns it off.
- **Shaders.** `MetalShaders.ComputeDiscrete`: set 0 as plain bindings (MSL buffer, texture and acceleration-structure indices = binding numbers;
  spirv-cross fails on a combined sampler inside a compute argument buffer), the bindless table as the argument buffer at 28. Metal's sampler
  table ends at 15, so sampler indices are made dense in binding order (`MslTranslator.DenseSamplers`, `MetalProgram.SamplerSlot`). spirv-cross's
  bare `ray(...)` is qualified `raytracing::ray(`: the trace's GLSL local `ray` hid the type. Ray queries, buffer references and
  `get_committed_user_instance_id` translate as they are. The distance atlas is RGBA16F (Vulkan RG16F): the blend reads and writes it, and Metal has
  no read-write access to two-channel formats. A bindless compute program's table takes the graphics stages' flattened ids (set x `SetStride` +
  binding, `SpirvPatch.RemapBindings`): without them `MetalTableLayout` found no arrays and every colour and cut-out map a trace read was empty
  (**Verified**, the traced sun's debug view on a test scene: no leaf or bush cast before, both after). A scalar buffer reference to one vector
  (`Position`, `TexCoord`, `Triangle`) becomes a packed MSL vector (`MslTranslator.ReferenceVector`): spirv-cross's aligned `uint3`/`float2` were read
  at 12-byte and 44-byte-stride offsets.
- **Scene** (`MetalGiScene`, as `GiScene`): terrain 512² quads 8 apart along `SmoothHeightAt` and 256² 160 apart, sampled on a worker, rebuilt when
  the eye leaves the middle eighth; objects within `GiScene.ProbeRange` (eye snapped to 128), 32 bottom levels built a frame, dropped after 600
  unused unless the cached foliage block still names them; the foliage block (radius >= 150, range 4000, rebuilt every 120 updates or 250 units); records with this frame's textures, emitters and
  interior bits; `TracedSunShaders` masks; instances relative to an origin following the eye in 64-unit steps past 1024. Top level per frame slot,
  user-ID instances (user ID = first record), built again when its instance bytes change or every 300 updates; bottom levels and records' buffers
  made resident on the dispatch. Winding: with no winding option Metal takes a mesh's outward side and the grid's top as the front, as Vulkan; with
  the counter-clockwise option (the earlier Metal path) the grid was culled from above and every object's outside was a back face (**Verified**, the
  trace's ray results on `bench-bases-2026-10-27`: hits 2,400 -> 31,000 of 65,500, back faces 2,660 -> 40). Indirect instances (bottom levels by
  resource ID) missed the terrain; not used.
- **Zero-area triangles.** Metal's rays hit them (simplified meshes have them); the hit shader (`HitShadeAt`) takes the ray's own direction as
  their normal. **Observed** (a save loaded from the main menu at Low, plain probes): `normalize(0)` gave one hit a NaN normal, the lamp loop
  (`nl <= 0` false for NaN) a NaN light, and the probes' bounces carried it through the whole atlas within 120 updates: every lit surface black.
- **Probes and resolve.** Constants, list (`GiFogHide`, `ProbeFogCache` shared with Vulkan), sleep, far period, room grid, hysteresis and
  defaults (strength 1, indoor gain 1.25) as `GiProbes`. The resolve (`MetalPostChain.RunGiResolve`) draws `GiResolveShaders`' two passes; the
  surface target is RGBA32UI, stored only while the resolve runs (`MetalContext.StoreSurface`); Metal's targets keep row 0 at the top, so the
  reconstruction's NDC y is turned round. Relocation runs with the resolve and the Hybrid GI's relocation row, as on Vulkan.
- **Hybrid GI's cache** (`MetalGiCache`): `GiCache`'s passes and shaders, its trace taking the probe update's constants and hit inputs, run by
  `MetalPostChain.RunGiResolve` before the resolve; its positions turn y round as the resolve's. The presets turn it and the 64 probe rays on
  at Extreme only on Metal (**Observed**, M6 at Ultra on the bench save, 1280x960: the cache 7 ms of a 23.5 ms GPU frame, nearly all its trace,
  as each cell traces every frame below about 40 fps; the 64 rays 1.2 ms).
- **Traced sun** (`MetalTracedSun`, `MetalPostChain.RunTracedSun`): the mask kernel, the penumbra planes and filter, the sun map
  (`TracedSunVolume.Source`) and the add pass; the scene target gets the RGBA32F term as its third attachment (Metal's `RenderingDesc.Extra2`). The
  kernels compute NDC with row 0 at the bottom, so the inverse they take has y turned round first. While traced the scene holds the casters
  (`MetalGiScene.Casters`): objects to the shadows' range, the small foliage by size on screen, cut parts as candidates, and the characters
  (`MetalTracedCharacters`: `TracedCharacters.Skin`, its push block renamed `Push`; a refittable bottom level each, the skinned buffers declared
  written so their builds wait for the kernel).
- **Lamp shadows** (`MetalLampShadows`, `MetalPostChain.RunLampShadows`, after the resolve): Vulkan's full-screen trace (every lamp of a pixel's
  cell; no tile cache on Metal, so the per-lamp passes do not run), the shared penumbra filter (`named`), the apply (reverse subtract) and floor (max)
  passes. While on, the scene holds the casters and the characters draw as the lamps' receivers (`uGiParams.z` bit 16).
- **Traced grass** (`MetalTracedGrass`, with the traced sun and `PostOptions.TracedGrass`): `TracedGrass`'s async `PrepareRayGrass`/`RunRayGrass` gather, interior cuts, sway, and shared `FrameBlasCostBudget = 65_000` budget (`MetalGiScene` mirrors Vulkan's `LiveBuildsPerFrame = 4`, `2 * triangles + 2500 * geometries` object/foliage cost, terrain/character cost accounting, and `>= 1` urgent build progress; its `Expand` kernel, then a bottom level a patch built or refitted after it), cut-out instances under the grass mask; the mask kernel takes
  their ray constants. No blades map: Metal's lamp shadows trace every pixel, not by tiles. **Observed** (new game, 16:00, a scrub plain near
  (-53050, 2245), Extreme): 108 patches, 14 MB; the clumps' shadows on the ground, 3 % of the pixels changed.
- **Characters' gathered light** (`MetalScreenRays`, `MetalPostChain.RunCharacterOcclusion`, after the lamp shadows): Vulkan's
  [kernels](#characters) (`CharacterLightShaders`) with the probe update's constants and hit inputs, the camera's up axis turned round (the
  pixels' kernel rebuilds rays from a pixel's row); the traced vertices are corners (three a triangle, 32 bytes), each holding the vertex it stands
  for at byte 28 for the spread (`CornerSource`); maps by `MetalCharacterSurfels`, the buffers reached by address made resident; then
  `CharacterOcclusionPass.Apply` and the lamp shadows' floor. Untested on a Mac: the build and the kernels' MSL translation pass. The scene holds
  the characters for it alone too (`MetalGiScene.Characters`).
- **Settings.** The Metal panel has the switches under the Vulkan panel's names (Hybrid GI and its four parts, Traced sun shadows and their grass, Lamp
  shadows, GI traced on characters),
  so the saved values and the quality tiers reach them, and the technique choices over them (`WorldFrame.AddChoiceSliders`: Sun shadows,
  Ambient occlusion type, Global illumination), loaded after the switches and saved as Vulkan does, so the launcher's choice reaches Metal.
- **Reflections** (`MetalReflections`, from `MetalPostChain.ApplySsao` before the shafts, fog volumes and occlusion): the march, shade and apply as
  resolve programs, the march's projection to a pixel turned round (`ssrPixel`); the rays by `MetalScreenRays.Reflect` (`GiShaders.Reflect`, the
  camera's up turned round). The probes add `uGiParams.z` bit 2 and, while the water's reflection draws, keep the flat ambient
  (`IProbeGi.InReflection`, as Vulkan's). **Observed** (a town at night, the same camera): the change from the switch 1.8 mean against Vulkan's 2.1,
  the lit ground 0.9 darker against 0.4; a pond by day: the water's pixels keep no gloss (it writes 0), so the pond is left to its own reflection.
  The Metal panel has no rows for the Hybrid GI, traced sun or lamp shadows switches: `--meitou gihybrid,traced,lampshadows` and `--gi-hybrid`
  turn them on.
- **Observed** (Apple M6, macOS 27.2, play bench settle and orbit on `bench-bases-2026-10-27`, 1920x1080 scene, probes + resolve + relocation, one run
  each): orbit 58 fps, frame p50 15.1 ms, GPU 15.5 ms against 70, 12.7 and 13.4 with `--no-gi`. Against the same branch on Vulkan (Windows, Radeon
  8060S, 21:33 in game) the cut-away buildings' insides are dark on both and the walls' and ground's tones match.

## Performance and verification

`gi-top-reuse`, `gi-far`, `gi-top-trace`, `gi-lazy-scene`,
`gi-top-shared`, `gi-resolve` are A/B probes. Different schedules/ray counts may converge
differently; compare both settled and cold lighting. GPU GI cost includes scene builds,
trace/blend and barriers; resolve/apply may be accounted in post. Fixed camera results do not
predict moving-camera rebuilds. **Observed checks:** zero GI-off mean screenshot
change in Hub/swamp; moving-scene synchronization validation checks structure/address lifetime.
**Observed indoor check:** Hub bar (`4933-Newwworld-INGAME`),32/24 grid:47 of63 probes within
the mask valid (irradiance-atlas alpha readback), nonzero bounced light. Settled gain1/4 captures
show brighter walls/stairs/furniture at gain4; resolve2 and per-fragment paths retain shadows and
lamp colour. These are manual checks, not image regressions.
Indoor GI off/on captures through the live switch confirm ambient bypass in both resolve2 and
per-fragment paths while the main GI switch stays enabled.
**Observed temporal check:** same fixed Hub bar camera,256 warmup then96 frames: blending
validity reduced the worst count of pixels changing by >16/255 per frame from2447 to187.
Random-ray occupancy previously replaced alpha with0/1 each update, causing visible flashing.

## Open

- **Resolve:** specular occlusion for the resolved surfaces with [Reflections](#reflections) off; foliage in the resolve (its pixels' normals are
  noisy; it reads without the visibility test now).

- **Terrain resolution.** The fine grid matches the drawn terrain only roughly (16 against the fine window's spacing). Building it from
  the streamed fine window directly would remove the culling workaround.
- **Compaction** of the object structures, if the memory grows with longer ranges.
- **Probe update cost.** The fixed part (full barriers; the update could run on an async compute queue beside the shadow pass) and
  a cheaper bounce lookup in the trace (no visibility test at hits).
