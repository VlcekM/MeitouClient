# Foliage rendering

Current engine contracts; original placement/material/range facts: [formats/foliage.md](formats/foliage.md).
Atlas format, transitions and residency: [impostors.md](impostors.md). GPU API: [native renderer](renderer-native.md).

## Rendering and streaming

`FoliageWorld`/`FoliageLayout` build deterministic zone layouts on workers with separate height,
overlay and random state. Fine/coarse tiers and velocity lookahead prepare zones before entry;
layouts, GPU resources and visibility are separate lifetimes. Keep ready data until replacements
publish.
Which zones are laid out and kept, and which grass pages made and kept, adds the eye's height above the ground beyond the game's highest camera
to the ground distance (`FoliageRenderer.Load`, [engine](engine.md#eye-height)). Drawing still measures across the ground.

`FoliageRenderer`/`FoliageShaders`: race-independent world instances, material modes, alpha test,
lighting/wind and shadows. Faithful uses layer ranges and full-detail rules. Meitou `range`
chooses size-class distances; `lod`/`screen-lod` choose generated geometry by projected size;
`impostors` draws atlases only when ready, otherwise meshes. Class range and billboard transition
are independent. Generated LOD/cache keys must track geometry changes; camera motion must not
cause fine/coarse levels to oscillate or evict a still-needed mesh.

`FoliageCull` supplies ordered zone/group/chunk work; `FoliageGpuCull` selects/compacts instances
and indirect draws separately for the scene, the reflection and each shadow cascade.
GPU grass uses selection/thinning kernels and indirect arguments. Two kernels a view (`FoliageGrassShaders`): the first decides each slot and appends the ones that draw to the view's list; the second ranks that list by (distance, tie) for the draw order. The ranking is all pairs, so it runs over the draws only: over every slot (22 000 to 69 000 at grass distance x16, a few hundred to a few thousand of them drawn) it cost 0.65 to 1.1 ms a view, two views a frame, whatever was in sight (**Observed**, per-kernel GPU timestamps, town at night and desert outpost: 1.56 -> 0.07 ms and 2.21 -> 0.21 ms a frame; **Verified**, `FoliageGrassGpuTests`: the draws and their order against the CPU's). A page's box is its square and the heights its blades span (lowest root to highest tip; the centre's ground height with 2000 units either way was no bound). In the main view a page whose box (grown by half the patch's widest quad and its sway) lay wholly behind the last frame's surfaces is left out, by the meshes' occlusion rule (`FoliageShaders` `HizOccluded`: the previous frame's depth pyramid, the eye's step allowed for; a box within 40 units of the eye's plane or leaving that picture is drawn): the cull is per page of 576 units, so every page inside the view's volume drew all its blades, hidden behind the near ground or not (**Observed**, paired in one session, 2560x1440: desert outpost close-up 2.66 M blades with none on screen -> 0.10 M, grass stage 1.95 -> 0.15 ms of GPU; grass biome 8.28 M -> 1.49 M, 5.94 -> 1.26 ms; a paused frame with it on and off differs as two frames with it off do). `MEITOU_GRASS_OCCLUSION=0` turns it off. The blades' cost is their triangles' setup: a vertex program that only rejects the vertex costs the same.
Stable selection and complementary
mesh/impostor splits are tested against CPU reference. Prepare resources/constants before parallel
recording; workers record immutable draw jobs, never upload/allocate or mutate render globals.

## Faithful zones

The original builds one foliage object per loaded zone (zone loader `FUN_1409ffad0` at `+0x100`, set up by `FUN_1409f9560`; [audio](audio.md) "Foliage"),
and its loaded zones are the camera's 3 x 3 block and the boxes round the player's characters, each lingering 4 s
([loaded zones](game/character-stats.md#corpses), **Verified** decompile). No tree stands past them, whatever the layer's range (FAR: 8000 x the
setting). With the Meitou `range` switch off (`FoliageRenderer.OnlyLoadedZones`, `FoliageLoadedZones`) only those zones are laid out and the rest
are dropped: the block follows the eye (the original's focus) and recentres by the original's rule (more than 4147.2 from the centre zone's middle),
the kept points stand for the player's characters, a flight's destination has its own block. **Observed** (Howler Maze, day 2 09:35, clear, the
strategy camera at 84919,-25446 looking at the far shore of the lake, hidden render): before, ranges off still drew tall bleached dead trees on
the far shore 8000 to 16000 units away (gone at foliage range x1, partly at x2, drawn at the original's x4); after, bare hills as in the original.
With the switch on (Meitou, the default) large meshes are still drawn far by design. Metal: the same shared code (untested on a Mac).

## Fade in

Engine choice (the original shows a laid-out plant at once). In the game a tree, bush or rock fades in over 0.5 s (`FoliageRenderer.AppearFade`)
from the moment it is drawable (`AppearedAt`): its group first laid out (`FoliageGroup.LaidOut`; a zone laid out again at another tier gives
the groups it already had their first time, `FirstLaidOut`) or its mesh and textures come in (`FoliageMeshAsset.DrawableAt`), the later. The gain
(`AppearGain`, a smoothstep) multiplies the range fade in both culls (`FoliageGroupRange.Gain`, `FoliageCullChunk.Gain`), so the mesh's dither
shows it; a TERRAIN-mode rock, which has no dither, comes at the middle of it. In the cascades a group casts whole from the middle of the fade
(`CollectWork`). The traced sun takes each plant's share: [render-shadows](render-shadows.md#traced-sun). The offscreen pictures have no fade.
Until every texture of its materials is resident or known missing a mesh is not drawn, casts nothing and is not traced (`FoliageMeshAsset.Drawable`,
set by `FoliageRenderer.NoteDrawable`; the rule of [arriving buildings](render-objects.md#arriving-buildings)): with the stand-in texture and no
cut-out mask it was a solid white card (#3846). Grass waits for its sprite the same way.
**Observed** (a hidden session, a new game, a tree and rocks on open ground at 16:00 with the traced sun, every group marked as just laid out
and the fade stretched to 6 s to capture it): the tree and its ground shadow rise together, the rocks arrive halfway.

Grass rises instead: a page whose blades came in less than the fade ago (`GrassSlot.Born` on `FoliageGrassGpu.Clock`; `FoliageGrassPage.Born`
on the CPU path) is drawn lower by the rest of its patch's tallest blade (`OrderCompute` lowers the draw's page bounds, `GrassSunk` the push's),
in the colour, depth and motion passes alike, and its traced cards stand lower by the same (`RayGrassPatch.Sunk`, `TracedGrass.Emit`), so the
shadow grows with the blades. **Observed** (the same session on a grassy slope, every page marked as just come in): tufts and their shadows grow
out of the ground together. While terrain tessellation displacement (`GroundRelief.DisplaceActive`) runs on a tessellation-capable GPU, each
patch's page bounds and traced cards also sink by `min(GroundRelief.Depth, 0.5 * MaxDepth)` capped at 16 % of the patch's mean height
(`FoliageRenderer.ReliefDisplaceSink` / `ReliefRootSink`, passed via `view.appear.w` on the GPU path and `RayGrassPatch.BaseSink` to traced
grass; 0 when flat, Faithful or on Metal without tessellation), bridging negative relief troughs so bushes and grass do not hover or leak sun
underneath without burying short desert tufts (**Observed**, backlit Swamp bush and Hub rocky slope with displacement on/off).

## Grass

Worker-built 576-unit pages (8x8 per zone) use placement density and terrain rules from research. A page's blades are generated into pooled arrays
(`FoliageGrassField.RentBladesWithPrefixes`) that go back once its last upload step has run: fresh arrays per page were ~4 GB in 50 s of flight
(**Observed**, allocation trace).
**Observed** (`FoliageGrassStore`, `FoliageGrassGpu`, `FoliageGrassShaders`): pages generate at density 2 so the sequence and the packing
bounds stay fixed. Only the selected density's leading blades are uploaded (8 bytes each), halved for distant pages where the cull already
draws at most half (see **Far grass thinning**). The 65 checkpoints stay on the CPU. `FoliageGrassGpu`'s
cull (Vulkan and Metal; [metal-gpu-cull-plan](metal-gpu-cull-plan.md)) gets one count per slot, refreshed together on a density change. A decrease draws the shorter prefix immediately. For increases all
draws and traced shadows keep using the resident prefix while replacement pages stream nearest first. Each frame advances at least one upload step
even if the walk consumed the budget. The loading screen waits for grass jobs and uploads only inside the default reach. The CPU fallback path
(`MEITOU_METAL_GPU_GRASS=0`) uses the same prefix.

The arena starts at 16 MiB and 8192 slots. At density 2 its cap is 64 MiB at the default distance, scaling with distance squared and kept
area count up to 512 MiB. Lower density scales this cap in 16 MiB steps, preserving slots for sparse pages. Growth doubles on demand within
8% of the device budget including the tables. **Verified** (paired Vulkan VRAM dumps, vanilla noon duel, 1280×720, camera at 71808, −21493,
yaw 56°, pitch 22°, zoom 175, distance 80, density 1): 256 MiB of blades, 10 MiB of slots and 1 MiB of counts, down from 512, 10 and 65 MiB
respectively. **Observed** (same camera, paired captures): grass coverage followed density 1 → 0.1 → 2 → 1.
Pressure reduces capacity above the default range via `VramGuard.Yielder` and ignores kept areas. Otherwise a smaller cap or room to halve
the store must persist for 30 s. A resize allows for the old and new stores overlapping.
Refused growth waits at least 10 s and retries below the guard's recovery mark once the replacement fits.
`TakeOver` copies the arena, slots and counts on the GPU. A shrink leaves every live range and slot in place, waiting for the tail to clear.
Dropping all pages made grass disappear whenever a kept place came or went (**Observed**, 11 resizes in one play session).

A page that finds the store full keeps its blades and waits; the nearest waiting ones go first, and up to 16 farther pages a frame give way to them, so the store holds the grass nearest the eye (**Observed**, a test scene, x 2: 73,000 pages waiting with nearer ones behind far ones). With 64 of the eye's pages waiting, only pages nearer than the farthest of the 16 nearest waiting are made, and the loading screen stops waiting for grass. **Observed** (a second scene, x 2 in the 160 MB
store): retrying every waiting page each frame cost 15.8 ms of the render thread (trace: `BufferArena.Allocate` and the release of the
partial allocation), and the pages past the store were never drawn. Pages round kept points ([render-objects.md](render-objects.md#kept-points))
rank after the eye's; while an eye page waits for room the kept pages queue nothing and the one farthest from its point is freed each frame
(frees land after the frames in flight, so a few more may go than needed). The page walk (`UpdateGrass`) is skipped while its last walk left nothing in progress (no job,
no blades waiting, no page without buffers, none wanted), no zone, page or store changed since, and neither the eye nor a kept point moved a quarter page: it would
decide the same (**Observed**, a scene of about 1000 characters, paired play-bench runs: upd-foliage 1.1 -> 0.5 ms a frame). It is also skipped while the last walk changed nothing and had nothing in flight though something is still left over (a page without buffers, pages waiting in a full store): such a walk never counted as settled and every page of every zone was walked each frame (**Observed**, a third scene at grass distance x16, two minutes idle: upd-foliage 3.45 -> 0.5 ms a frame once the pages are in; a sample profile had 2.2 of the 3.4 ms in the walk's `KeepBest`).

**Observed** in `FoliageGrassWalk` and `WalkZonePages`, idle zones reuse their wanted pages and counts while other zones stream if the view distances,
density, reach, relevant kept points and local pages are unchanged. Jobs and uploads still advance in page order. A full store visits zones
holding blades to rank evictions. Job picks skip whole zones once their nearest wanted page cannot improve the picks, preserving ties in walk order.
The draw skips pages beyond their zone's longest grass range before sorting. Sway is held for deterministic
screenshots unless deliberately stepped. `grass-velocity` supplies sway motion only where screen
motion warrants it; camera reprojection handles the rest. Incorrect previous phase/camera/depth
causes temporal ghosting. Keep blade motion consistent between colour/depth/velocity views.

The traced sun builds pages near the eye into structures from the arena: [Traced sun](render-shadows.md#traced-sun).

**Far grass** (`AlphaCover`, the `Far grass cover` row, on by default; engine choice): a cut-out texture's mips average its alpha, so a thin mask falls under its cut a few levels down (`WiryThorns01-WHITEblue_DIF`, Gut: 7.7 % of the texels pass at the top level, under 1 % four levels down) and the drawn grass vanished a short way from the eye while its traced shadow stayed (**Observed** at Gut from 900 units: dark ground, no grass). Grass sprites (`cut: 0.6`) and cut-out foliage mesh/leaf normal maps (`cut: AlphaThreshold / 255`, matching KenshiNative's `cutouts.objects`) are loaded through `WorldTextureCache.Get(cut:)`: each BC2/BC3 level's stored alpha is scaled as it is read (BC3: the blocks' two alpha endpoints) by cut / t, t the threshold at which that level keeps the top level's share of texels, never above the cut; the top level is untouched (Castano, "Computing Alpha Mipmaps", as rewritten levels: the shadows read the same texture and stay with the drawn foliage). The table is worked out once per file from all its levels and logged (`textures  cover kept in ...`); a cut texture is cached and shared apart from the same file loaded plain. Off: the files' own mips, as the original. **Verified** by same-view pairs at Gut.

**Far grass shading** (grass fragment, `uGrassRayReach`, a frame uniform holding `GiScene.GrassRayParams.X`; engine choice): the traced sun's rays see grass only to their reach (the grass drawn, 1200 units at least), so past it no blade shaded another and the grass read flat and bright beside the near grass (**Observed** at Gut). From 0.7 to 1 of the reach the sun on a blade is scaled by exp(-0.55 d / max(sun height, 0.4)), d running from 0 at the tip to 1 at the root (Beer's law through the blades above, through `atmoSelfShadow`), and its albedo by 1 - 0.25 d for the sky. The reach is what is traced in fact (`TracedGrass.ReachTowards`): at the memory's limit it ends at the nearest patch without a structure, eased over frames. 0 (no traced grass) leaves the grass as it was. The numbers are a look, matched by eye to the ray-shaded grass at Gut.

**Traced grass memory** (`TracedGrass`, 2 GB, 8 % of the device budget): at the limit a patch nearer the eye takes the place of the farthest structure not asked for this frame (`MakeRoom`); refused instead, dense grass (Gut: 140 structures, 461 MB) left the patches walked up to without shadows until the ones left behind aged out (600 frames), **Observed** in play as flat chunks near the camera.

**Far grass thinning** (the grass cull and `GrassVertex`; engine choice): every blade draws within its layer's range at the original's longest grass range (the layer's range x 3, the options slider's end, [settings](formats/settings.md)), as the original draws every blade in its range. A page past it draws that distance / d of its blades (the first of its density order, one in eight at least) and each blade is drawn as many times as wide (by its own distance, eight times at most), so the cover stays. The draws without the GPU cull draw every blade. A fixed 1500 units thinned the grass under a gameplay camera (the character about 1650 units off): **Observed** (Howler maze at 09:36, the load camera, three sessions of the original with KenshiNative against Meitou, the share of pixels that are grass by screen band from the horizon down): original 0.76-0.77, 0.82-0.84, 0.42-0.47; 1500 units 0.73, 0.77, 0.37; every blade 0.75, 0.82, 0.42. The traced grass structures keep every blade.
With the GPU cull and no traced grass for the sun, new pages beyond twice the longest dense range and clear of local light rays
keep half the selected prefix, rounded up. Two pages of travel give replacements a head start as the eye approaches.
The cull clamps to the resident count after thinning.

**Grass under the upscalers**: grass sprites take the temporal upscalers' LOD bias as every texture does (log2(render / display) - 1, `PostProcess`). Without it they were sampled 1.6 levels coarser at render scale 0.67: the 1024-texel twig sprite (`GrassSpikey01_REDDER_DIF`) drew from its 8- and 16-texel levels, which `Far grass cover` keeps opaque, so the main menu's grass was solid dark blobs (**Observed**, no mods, DLSS at 0.67, bias 0 / -0.58 / -1.58 / -2.5 pairs: twigs from -1.58). Gut with the bias, mid-rotation at an uncapped frame rate: coverage and the moving grass as without it (**Observed**); at 20 to 45 ms a frame TAA and DLSS smeared Gut's moving strands into a grey veil (**Observed** before this change).

**Grass depth first** (`FoliageRenderer.GrassDepthFirst`, the GPU grass of a colour view without alpha to coverage): the indirect draw runs twice with the same program, first with the colour masked and the fragment stopping after its cut (`uGrassDepthOnly`, the view's `previousTime` at -1), then with the depth test EQUAL and no depth write, so a pixel is lit once. Blades cover each other many times and every layer the depth test had not yet hidden ran the lighting (**Verified** at Gut, paused A/B in one session at 2560x1440: grass 8.5 to 4.1 ms, frame GPU 18.1 to 13.7 ms, the picture equal within the upscaler's frame-to-frame noise; without any lighting the grass stage is 2.4 ms). The CPU-culled fallback keeps one draw. The blade vertex stage's position is `invariant`, as in the meshes' prepass pair: the two pipelines differ (colour masked, depth EQUAL) and must give the same depths.

**Interactive grass** (`GrassBend`, `FoliageGrassBend`, `GrassBenders`, the `grassbend` / `Interactive grass` row, off on Low and in Faithful; engine choice): a 256 x 256 toroidal `RGBA16F` vector field (`Texel` 2.5 units, `Reach` 260 units around `Camera.Target`) updated by one pre-frame compute dispatch (16 x 16 workgroups with shared-memory per-tile culling over up to 256 grounded characters and animals, radius scaled by race hull and scale, skipping carried/bedded/imprisoned bodies and those inside rooms or > 14 units above terrain). Each texel stores `(currBend.xy, prevBend.xy)` with fast engage and exponential spring-back; idle windows stop dispatching after 3 s and zero `uGrassBendParams.x`. `GrassVertex` and `GrassMotionVertex` sample `uGrassBendMap` once per top vertex inside `Reach` (zero fetches outside), arcing tips outward and downward while preserving exact depth-first parity and temporal upscaler motion vectors (widening the motion pass reach while blades are moving). Metal uses the same shared compute kernel and bindless vertex lookup (untested on a Mac).

## Visibility, depth and memory

Bounds/range/frustum, Hi-Z occlusion, fog culls and projected-size LOD are distinct filters.
`VramGuard` scales demand under device-local pressure; textures, meshes, scratch and atlases
must cooperate. Resident mip and mesh detail track projected demand; avoid refine/unload churn.
FrameScratch overflow must leave the affected view safely rather than writing past allocations.
Under its pressure zones within 3000 of the eye (`VramGuard.NearReach`) are still laid out, their meshes (the resource rocks and mines among them)
decoded again and grass pages made while the held use (the driver's figure less the room free in our blocks) stays under 94.5% (`StreamsNear`,
`FoliageRenderer.StreamsAt`), as for the objects, and the driver's figure stays under the budget less its reserve (mesh uploads ask nothing
else; textures and scratch check each allocation against the driver's figure). With the driver's figure past the budget (`LoadsNear`,
[objects](render-objects.md)) they still are, but a decoded mesh and its generated levels only into the room free in the blocks held
(`FoliageRenderer.HeldBuffers`, `LevelsFit`); a grass page goes into the store there is. **Observed** (a 1700 MB
budget, The Hub): with the buildings alone loading so, a figure that settled at 101% left the town without a plant. A reload leaves 300 to 380 MB of
holes in the blocks: gated by the driver's figure, the use sat at 94.6 to 96.1% with 88% held, nothing near was loaded to fill them and the swamp
stayed bare (#1440). **Observed** (#1440's save, `MEITOU_VRAM_BUDGET_MB=4800`, two quickloads a run): before, no trees after the reloads in the
4 of 5 runs left at 94.5% or more; after, trees after every reload of 2 runs at 94.3 to 95.2%. Before #1424's change, nothing
round the eye was laid out or reloaded while the use stayed over 80% (#1424: vegetation, Iron Resources and mines gone until a reload). **Observed**
(guard held in pressure, 3.6 GB budget, a teleport to Stack): before, no plant near the eye and 6 layouts waiting; after, plants near the eye, 2 waiting.
Mesh textures stream mips as the objects' do (`MipStreaming`): the once-a-second residency pass offers each group's nearest box distance over
the mesh's texel size (`MeshTexelScale` of its most stretched part over the material tile) at the group's largest scale, before reading the keys.
Triplanar and TERRAIN materials and grass sprites keep every mip. **Observed** (VRAM dump, 2026-11-01): 808 MB of foliage textures, all at full
resolution, before this.

`early-depth` uses discard-free shaders only for opaque non-fading geometry. Cut-out and fading
geometry retain tests. `foliage-prepass` draws cut-out/dither depth then colour at EQUAL;
`impostor-prepass` applies the same design to atlas quads. Identical coverage, shader inputs,
projection and fade seeds are required in both passes. Extra geometry work can outweigh shading
savings. `impostor-quad` tightens transparent borders using mesh extents; keep conservative bounds.

Card trimming (`FoliageCardMask`, `FoliageCardTrim`, renderer Trim) clips eligible coplanar
alpha-tested cards to a conservative opaque outline, including mip/filter widening. Do not
apply mesh-card assumptions to grass/impostor frames. Reflections obey water-reflection level,
range, mirrored frustum and water visibility; shadows use caster-specific LOD/range.

**Near fade** (`FoliageNearFade`, the `Near tree fade` row, on by default, and `Near tree fade distance (m)`, 10..500 m, default 150 m; engine choice: the original draws every tree whole). In the
gameplay camera (not the free camera, a cinema shot, the title or the viewer; off by default in photo mode, with a `Near tree fade` toggle on the Camera tab) large trees between the eye and the camera's pivot
(within `FoliageNearFade.Distance`, default 1500 units / 150 m, capped at `camera.Distance` in gameplay so trees behind the pivot/character stay whole; uncapped in photo mode)
are dithered out round the middle of the view. The main colour view's GPU cull marks an instance of a vegetation group
(`FoliageSizes.IsVegetation`, chunk flag 32) whose placed sphere has a radius of at least `FoliageSizes.LargeFrom` and reaches nearer the eye
than the reach: packed fade 1.25, drawn whole and laid out with the fading ones, so a trunk gets the program with the
`discard`, as the interior cut's 1.5 does. The full mesh fragment stages (prepass and colour) then keep a marked fragment where the static
fade pattern is under the larger of its depth share (whole from the reach on, faded nearer than 80 % of it) and its angle share off the view's
axis (`uFoliageNear`, a frame uniform: 0.14 rad in, whole outside 0.3), never under 20 % (`MinOpacity`). Shadows, reflections and the GI's rays keep the tree.
The CPU cull (Metal's default) marks the same instances (`FoliageCull.CullGroup`); Metal's own panel has both rows and its loop the camera gate.
**Observed** in the game with on/off screenshots, GPU and CPU cull alike (Vulkan; strategy camera at
-37700, -83560, FineTree pines): the middle tree is cut, its shadow and the trees round it stay.

## Validation and limitations

**Verified** split tests: CPU/GPU mesh/billboard selection complementary; screenshots checked
cypress grove/grass/materials in zone14.30. **Observed** RTX4070 views: subpixel triangles and
transparent leaf cards can dominate work, but trimming/prepasses are not universally faster.
Use [bench.md](bench.md), matching counts, resolution/upscaler and moving/still cameras.
Temporal still-to-still noise is a baseline; do not treat every differing pixel as a regression.
Late layout, unavailable atlases and range fade have separate pop-in causes. Grass prepass,
leaf-card LOD/density changes and other quality tradeoffs require separate validation.
