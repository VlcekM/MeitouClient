# Shadows

`ShadowPass`, `ShadowLod`, `ShadowFogCap`, `ShadowZoneBox`; original cascade/settings/shader
rules: [formats/shadows.md](formats/shadows.md). Engine API: [renderer-native](renderer-native.md).

## Modes and resources

Faithful reproduces researched cascade fits/splits/casters/receiver. Meitou fits useful camera
ranges, stable grids and soft filtering, plus terrain-horizon shadow beyond local caster range.
Landmark maps use 2048² at shadow quality 0 or 1 and 4096² at quality 2 on both backends.
`TerrainShadowMap` holds three persistent 2049² RG16F targets (48 MB total; occluder distance stored at `DistanceScale = 0.01`, outside sentinel
`-60000`): one published map while the other two ping-pong incremental sun-turn rebuilds (`PassesPerFrame = 2`, atomic publish, 3-frame reuse
cooldown; the initial build still finishes in one frame). Doubling passes stop early once the sun's drop exceeds the coarse heightmap's world span.

Shadow-quality default2 uses4096²; Tab supports1024/2048/4096. The Meitou cascade count is the "Shadow cascades" row, 3 to 6, five
by default (`ShadowPass.MeitouCascades`; the game's CSM keeps four); consumers must use current layer count/splits, not assume four tiles
everywhere. Past four, `MeitouShadowFit.Subdivided` puts the extra cascades into the second slice. The traced sun's map takes receiver slots 5 to 7
(`SunMapSlot`); the traced sun draws no cascade.
Depth-array views, samplers, receiver blocks and frame-global publication must agree.
Shadow maps keep conventional depth (cleared to 1, compared Less), unlike the scene's reversed one; casters write the
cascade matrix's 0..1 depth as `gl_FragCoord.z` on both backends (no depth scale; `uShadowBias.w` is written 1, unused).

Meitou bias and stability (`MeitouShadowFit`, `ShadowPass.Meitou`, `msCascade`): the casters are drawn
with no bias and the receiver carries it all: a normal offset of 0.25-0.5 texel, its plane's depth
change over one texel each way and a quarter texel. Building parts cast with both sides
(`WorldObjectRenderer.CastersBothSides`; the faithful CSM keeps the colour pass's culling).
**Observed** (a Shek town at 15:10, cascades against the traced sun, pixels lit by more than 25/255
where the traced sun is dark): 0.182 % with the caster bias of before (in fact 2 texels fixed plus
2 x the slope capped at 8, with a normal offset of 0.5-2 texels: lit bands under stair treads and cart
sides), 0.058 % with both sides cast, 0.013 % with both. No acne seen on a face close-up,
dunes, a town from afar under a low sun. Texel grids are anchored at the
camera's focus point, moved only while the sun turns and the point is 200+ units away (anchored at
the eye, the first cascade's grid slid boom x sun turn under the squad). Least filter radius 1.5
texels: a 0.06° sun turn changed 0.36 % of a Hub view by more than 8 levels, 0.56 % at 1 texel.
With no caster bias the casters' `gl_FragDepth` write is the clamped rasterised depth the depth clamp gives anyway, so the Meitou
cascades' pass is `DrawState.CasterBiasFree` and Metal binds each caster program's fragment stage without the write
(`MetalProgram.BiasFreeFragment`; landmarks and the faithful atlas keep it): a shader depth write turns Apple's early depth test and
hidden-surface removal off. **Verified** (a test scene offscreen, M6): bit-identical picture; **Observed** (Metal System Trace, orbit):
the cascade encoder 1.88 -> 1.23 ms. Vulkan still writes it.

Receiver plane (`msTileV`; **Code reading**, not compared on a GPU): the filter's taps and the blocker search shift their reference depth by the receiver plane's tilt along
the offset, `dot(o, slope)` in tile UV. `ReceiverTile` flips v on Metal, so light-space y runs against v there and the plane's y tilt flips with it; `msTileV` takes the sign from the
tile's v axis against the light's y axis (-1 on Metal, +1 on Vulkan, whose slope is unchanged). Without it, taps on one side of a lit slope on Metal compared against a reference
up to 2 x radius x tilt too deep, beyond the bias.

### Simple filter

Not in the game: "Simple shadow filter" (`ShadowPass.SimpleFilter`, on at the Low preset in either look) replaces the game's receiver filter, 12
jittered point compares, with 4 bilinear ones on a fixed ring of the same radius. Edges come out smooth instead of grainy. A lighting variant of
the lit programs (`LightingMode.SimpleShadows`, `SHADOW_SIMPLE`) and of the grass (`LeanLighting.FilterMode`), so the others pay nothing for it;
debris and water keep the 12. The Meitou cascades have their own filter. **Observed** (Low, 1080p, switched in one session): GPU frame -0.5 to
-0.7 ms on an M6 (Metal, a town), 0 to -0.2 ms on a Radeon 8060S (Vulkan, three views).

## Scheduling and casters

Near cascades refresh rapidly; far cascades cache/stagger according to camera/sun changes (`ShadowPass.Cadence`: 1, 4, 16, 32 frames with
four cascades; 1, 2, 4, 16, 32 with five; three have 1, 4, 32, the second capped at 4 frames because with three it is the mid-range
cascade the characters stand in).
`shadow-spread` budgets one due far cascade per frame; invalidation must not reuse an incompatible
matrix. GPU culls and CPU zone/group work lists are per cascade. `shadow-zone-box` excludes
nonintersecting zone bounds before building lists. Record secondaries in stable caster order.
Object casters keep only what the colour pass draws: the dither range at its middle (one of two
blending levels; a distant town only beyond the camera's fade). Ignoring it, the Hub's baked distant
mesh (the intact town) cast roof shadows into its ruins and platforms at every distance (**Observed**,
Hub 14:00: matches `--distant-range 0` after the fix, not before).

**Flights** (Meitou, engine choice): while the host flies the camera (a character flight or a squad tour hop under way, `WorldFrame.CameraFlying`, not the hold between hops, nor a cut or a pan) the far cascades are not drawn, a map drawn now covering the wrong ground the next frame; the near cascade (and cascade 1 of five) is. A far cascade drawn before the flight is stale: the published cascades stop before the first stale one, so the receivers shadow only within the near cascade's depth (plus the terrain and landmark maps) until the camera lands and the far cascades are drawn again as uncovered, over the budget's frames (one a frame, forced after three). The log's shadow line and the play bench's summary count the frames skipped (**Observed**: the flight phases of the flights segment, 0 on the settle, idle, orbit, zoom, pan, travel and overview segments). An eye-speed rule was tried first (15,000 units a second on two frames running) and fired on eased camera cuts.

`shadow-coarse` / generated object levels select geometry against cascade texel size, not colour
pixel size. Preserve silhouette and alpha coverage; impostor casters have their own fade/plane.
`shadow-fogcap` can shorten reach only when placed fog conservatively hides every relevant
receiver. Shadow-map rendering and shadow receiving are distinct costs; omit receiver work only
where lighting cannot contribute. Minimum-radius impostor filter omits blocker search.

Receiver cost (`kenshiShadowMeitou`, **Observed** play bench, user settings, RTX 4090): the cascade
term is about 0.45 ms of the terrain's 2.3 ms. The blocker search pays for itself: it returns lit
when nothing is nearer the sun, and without it the terrain took 0.2 ms more. The cascade blend band,
terrain term and landmark term each cost under 0.05 ms. The full-tier filter takes the disk's even
points first and returns when all 8 agree, adding the odd 8 only in a penumbra (same sum there):
terrain -0.1 ms, screenshots within 7 levels.

Metal receiver cost (**Observed** 2026-11-13, Mac mini M6, a test scene, 1920x1080 no upscaler, shadow map 2048, filter 1, 4 cascades; dev switches cutting
`kenshiShadowMeitou` at one point each, play bench idle / orbit GPU 15.5 / 17.0 ms): the whole receiver 1.4 / 1.0 ms (returning 1 at once); the plane from derivatives
and the noise 0; the cascades 1.1 / 0.7; the terrain and landmark terms 0.3 (far pixels); the blocker search 0.2 / 0.14 of the cascades. Cascade casting 0.5 ms, blockers and
terrain sweep under 0.1, shafts 0.6 (a Metal System Trace with named encoders). Tried, no gain (within 0.1 ms): the coarse cascades' and the landmark's 8 taps as 4 + 4 with an early
return; skipping the lookup where the sun is under 0.5 % of the surface's light; compiling out the probe GI branch of `kenshiLight`. Kept: no lookup where the sun's terms
are 0 (`kenshiLight`: no diffuse N.L and no glint, no sun, or a self shadow of 0), the plane's derivatives taken before that branch (`msPlane`): about 0.2 ms in orbit, 0 idle.

## Movers

The `movers` switch ("Moving shadows", `ShadowPass.MoverPatch`; on from the Medium tier, in the Meitou look). A kept cascade is up to its
cadence old, so a moving caster stood in the shadow it cast frames before and flickered dark. **Observed** (cascades, Metal): a squad
walking away from the sun in open desert, seen from high above, flickers visibly without the switch and not at all with it. With the traced
sun no cascade is drawn and the switch does nothing.

- **Base and copy.** Cascades 1 and up draw what stands still (terrain, static objects, foliage: `DepthCasters.Still`) into a second depth array
  of the cascade array's size (`shadow still base`, 81 MB with five 2048 x 2048 layers), which is copied to the cascade's layer, and the
  movers (characters, moved meshes and animated building parts — rotors, doors and turrets: `ShadowPass.MoverCasters`) are drawn over the copy. Cascade 0 is drawn whole every frame.
- **Between redraws** (`ShadowPass.PlanMoverPatches`, `ShadowMovers.MovedArea`): a mover that went over half the cascade's texel since it
  was last drawn there (`ShadowMovers.MoverStep`; a moved mesh also when it turned that far at its rim) has the rectangle round its old and
  new place restored from the base (`CopyTextureRegion`), and the movers in it are drawn again, cut and culled to it (`AreaPlanes`); the
  blocker map is rebuilt in that rectangle only. A mover that came or went redraws every mover's place.
- **Seen only.** A cascade is not drawn again for a mover whose shadow no receiver reads from it (`ShadowMovers.Seen`): the receivers take
  a cascade by view depth, so the mover's depth, widened by its shadow's run along the ground (its height and its height above the terrain times
  the sun's cotangent), must meet the cascade's `NearDepth` to `FarDepth`. **Observed**: without the rule every kept cascade was drawn
  again on every frame it was not redrawn (a squad of twenty walking near the camera lies inside all of them).
- **Cost. Observed** (an Apple M-series, Metal, 2560 x 1920 at half render scale, High; three runs of 900 frames a setting, off to on):
  a town with about 390 characters within 2 km, GPU shadows 4.04 to 4.28 ms, the render thread's 2.00 to 2.20; twenty walking away from
  the sun on open ground, the camera low behind them, 0.93 to 1.17 and 0.73 to 0.88. At Medium 1.81 to 2.08 and 1.41 to 1.65 in the town,
  0.71 to 0.95 and 0.61 to 0.73 with the twenty.

## Traced sun

Enhancement `traced`, off by default (on from the Ultra tier); what a character wears casts as cloth (`CasterCutout`: its cut-out read at mip 4, kept from a quarter of the threshold: hole by hole a hood's weave let single rays through, a stipple of sun on the face under it, **Observed**); its grass shadows have their own switch (`PostOptions.TracedGrass`, "Traced grass shadows", on at Extreme only: **Observed**, RTX 4090 1440p native, a grass plain, the scene's traced pass 4.4-6.5 ms with them and 1.7-1.8 ms without; a limit on their range down to 600 units and a larger least caster size measured no gain); the sun-shadow setting's `Traced` (`SunShadowMode` Off | Cascades | Traced, `SunShadows.Get/Set`). Off draws no maps and traces
nothing: every receiver reads lit (surfaces, impostors, the reflection, foam, the lit dust), the light shafts and the contact shadows do not run, the clouds' shadow and the
ground's relief self-shadow stay, and the probes' sun term keeps its own rays (the GI is not a shadow setting). From KenshiNative's traced sun (`knSunShadowRay`, `kn_grass_card.hlsl`).
`TracedSunPass`, `TracedSunShaders`, `TracedGrass`, `TracedCharacters`, `PostProcess.TracedSun`, `kenshiLight`.

Runs when the `gi` scene runs, with or without the indirect light (without it the scene targets are made for the sun alone, the fragments keep the sky's ambient, the probes are not updated and the GI resolve does not run: `WorldFrame.TracedWithoutProbes`, `GiShade`), on the Meitou shadows, with ray queries and storage for RGBA16F (`WorldFrame.BeginFrame`); else the frame is the cascades'.
Metal: the same passes ([render-gi](render-gi.md#metal)). `--debug-shadows 4` draws over the scene: blue where the cascades light the sun, green where the rays let it through, red where they block it, dim where no sun
falls; with it the log prints every 120th frame whether the frame traces and why (`LogTraced`). **Observed** (a close-up on sand, 08:40): traced over every lit surface of the view; against the cascades its mean change is 0.17/255 there, a close-up whose first cascade is already fine.

**Frame.** `kenshiLight` leaves the sun out of the colour of every lit surface but impostors (`atmoReceiver` -1: the quad is not the surface), at every depth
(`ShadowPass.TracedWhole`), and writes it, shadowless but for clouds, relief, the terrain map and the landmark map (the cascades left out, `msTraced`), to a third scene
attachment (RGBA32F, location 2, `WithAlbedo`), before the haze. Its alpha is not the sun's: it packs three log levels in 24 exact bits and the sign, `log2(1 + 256 x L) / 12` as whole numbers (`GiResolveShaders.giPackTerm`, read by `TermLuminances`), plus 1 (0: nothing written): the lamps' diffuse light the fragment took (1023 levels, steps of 0.8 %, the channels' mean; `lampDiffuseOut`), their specular's luminance (8 bits, the eighth the sign, rounded up so it is never read back short; `lampSpecularOut`) and what it took of the sky beside its diffuse light (7; `ambientGlossOut`). The [lamp shadows](render-lights.md#traced-lamp-shadows) and the [characters' gather](render-gi.md#characters) read them back. Bit 16 of the surface target (RGBA32UI) marks such a pixel, bits 17-18 its receiver (0 solid, 1 grass,
A receiver that is no interior's and no character is not shaded by what the floor view hides when its ray starts in or right under such a part (`solidBlocks` `open`: asked only of a ray a hidden part blocks, a second ray of 12 units against the hidden parts, then the ray again without them). **Observed**: no visible change on the band it was made for (the Bughouse's interior); kept as the cache's rule, unmeasured cost.
2 foliage, 3 character). After the characters, before `CaptureScene` (refraction sees the sun), two compute passes trace the mask (visibility,
penumbra radius; [which pixels](#traced-sun-pixels)), the penumbra filter softens it, and a fullscreen pass adds term x mask x the haze's multiplier (`atmoApplyCoefficients`).

**Reach.** The rays run over the whole view (`ShadowPass.TracedRange`: the camera's view distance, capped by the weather fog and the fog block's hide distance as the shadow distance is, and shortened by the memory guard); the shadow distance setting sizes only the sun map below. KenshiNative traces the sun at every pixel with rays 20,000 units long (**Verified**, its source: `fx_tshadow_ps` and the sun ray's length in `OgreVulkanFxEffects.cpp`). The traced scene's objects come as far (`WorldFrame.GiCasterRange`). **Observed** (laptop RTX 3060, the Howler maze at 16:48 from a high camera, shadow distance 15,000): the far dunes and trees gain their shadows; nearer than the shadow distance nothing changes.

**No cascades.** Traced, the shadow pass draws no cascade (`ShadowPass.RenderTraced`): it keeps the terrain and landmark maps (fading them over the sun map's reach `EffectiveRange` rather than `TracedRange`, and handing off immediately to `msTerrain`/`msLandmark` outside the sun map's squares via `msVolumeLookup < 0`) and publishes the receiver blocks with no cascade.
What draws no traced pixel reads the **sun map** instead (`Gi.TracedSunVolume`, after the traced scene's update, before the reflection): rays down the sun's direction from a plane (`SunMapHeight` 16000, `SunMapRayLength` 28000, catching low-angle distant ridges), one per texel of three nested squares of 1024 x 1024 (half sides 256, 1536 and 0.6 of the shadow distance, at least 4096 units: over the whole view its texels grew to hundreds of units and the shafts and lit dust lost the sun near the eye, **Observed**), each snapped to its texels in world space, R32F, the distance to the first caster (solids, characters, both terrain grids; no grass). Each texel takes the terrain's first hit, then traces the solids only as far as that ground (a caster past it is not the first). What stands still is kept from frame to frame (`Gi.TracedSunCache`, an RG32F array of the map's size, 24 MB): the ground and the still solids (`TracedSunShaders.VolumeStill`: objects, foliage, small foliage; an object that moved in the last second has the `Moving` mask), whose first hit is stored with the start its ray left from, nothing between the two; characters and moving objects (`VolumeMovers`) are traced every frame, only as far as that hit, and only on the 16 x 16 tiles their spheres' rays may cross (`GiScene.CollectMovers`, marked as the changes below, on this frame's square). A texel's cell is a world cell, stored at its index modulo 1024, so a square that moved finds the cells it shares with the last one where they were and traces only the cells it moved onto. Each update the traced scene compares its still solids with the last update's (`Gi.TracedSunChanges`: a key per instance from its structure, transform, mask, flags and what its records give the sun's rays: geometry, kind, cut-out maps and thresholds; place by place while few places differ, as sets otherwise; the foliage block's keys are worked out again only when the block is rebuilt, the origin moves or its records change: **Observed** 2026-12-03, RTX 3060 Laptop's CPU, the scene's update 2.1-2.2 to 1.7-1.8 ms a frame at the Hub and Stack, Vulkan; Metal still works them out every update), and the spheres of those that came, went or changed (an object's bounds, a plant's laid-out sphere) mark the 16 x 16 texel tiles their rays may cross on every layer (a texel wider all round); a layer traces its marked tiles again when it is next traced. Rocks and plants change level of detail as the camera moves, so a whole-scene hash began the cache again on every move; the marks keep it to the swapped instances (**Observed**: 0.5 to 6 tiles of 4,096 per trace over the Hub, still or walking). More than 4,096 changed spheres since a layer's last trace, a terrain change (`GiScene.GroundHash`, the tiles' instances and records: a tile built, dropped or compacted), a moved origin, a new basis or side, or a plane moved more than `TracedSunCache.Margin` (2,000 units) along the sun from where the cache began, begin the layer again. The cached rays start that far above that plane and run that much further at both ends, placed from the cache's first centre cell (its ray start worked out once in double precision), so a cell's ray is the same whichever frame traces it. A frame reads a texel whose start-to-hit span holds its own start; else the texel is traced from the margin before that start, and from the start itself when that hit lies above it (a low sun meeting the hills), and both values are kept: a hit above the plane is traced once, not every frame. `MEITOU_SUN_MAP_CACHE=0` traces every texel every time. **Verified** (2026-12-03, RTX 4090, a new game paused at 15:00 over the Hub, the map's three layers read back with the cache on and again after every tile was traced anew from the same start, after camera moves of 150 and 1,500 units, of 330 units on the hills west of it, a walk of 120 steps over 640 units, and the same walk back with the game running at speed 5): equal to the bit, on an RTX 4090 and an RTX 3060 Laptop. **Verified** frame by frame (2026-12-03, RTX 3060 Laptop, same game: every frame the shader traced each texel it read from the cache again and counted those whose result differed in any bit; 17,209 frames: still, walks paused and running at speed 1 and 5, a street torch of the Hub moved 6 units over 30 frames, put back at once, removed and returned in the traced scene alone): none differed; again with the start kept (the Hub from 15:00 to 6:00, walks) and with the movers' tiles (the Hub and Stack, day and night, running at speed 1 and 5: every skipped texel's mover ray traced as well, none hit before the still scene). **Observed** (1920x1080, a first run's settings, sun map stage alone, mean of 300 frames): RTX 3060 Laptop 2.3 to 2.5 ms without the cache, 0.35 to 0.38 with it, still or walking, paused or running at speed 1 or 5 (the ground alone cached was 0.8 to 1.05); at 23:00 and 5:00 over the Hub 2.07 and 1.49 ms when only the hit was kept (about 1.1 million texels a frame traced again for a hit above the plane), 0.50 and 0.49 with its start kept; the movers on their tiles alone 0.16 to 0.20 against 0.40 to 0.58 on every texel (the Hub at 15:00 and 18:00, Stack at 15:00 and 23:00, 18 to 69 mover spheres, paused and running); RTX 4090 0.48 to 0.71 against 0.06 to 0.10 paused and 0.13 to 0.26 running (the ground alone 0.19 to 0.33). The whole frame on the 3060, traced against the Meitou cascades: +0.25 ms on the hills west of the Hub, -0.2 at the Hub, -0.65 at Stack, -0.03 on Stack's rocks. Before the cache, tracing the terrain first and the solids only as far as it took the 3060 from 2.6 to 2.1-2.3 ms, the RTX 4090 within noise; of that the terrain's two rays were about 1 ms, the solids' 0.8, their cut-out tests under 0.1 (each switched off in turn). The nearest square is traced every frame, the second every other frame, the widest every fourth (`ShadowPass.SunMapMask`); a square not traced keeps the basis, the place and the plane it was traced with in its tile matrix, so what it holds stays where it was taken as the eye and the sun move. A square is traced again in the basis it was last traced in until the sun has turned past its tolerance (`ShadowPass.SunMapTolerance`: 0.05° for the nearest and the second, about every 0.55 s at the game's sun speed by day, 0.2° for the widest, and no sooner after its last turn than `SunMapTurnEvery`: 0.5 s of real time, 1 s for the second, 4 s for the widest, one square a frame, unless the sun is past 3°: a turn traces its whole square anew, so a fast game speed must not multiply them. **Observed** (RTX 4060, 1920x1080, Extreme, a swamp base, play bench, the sun map's mean GPU ms at speed 1 and 5): 0.15 and 0.32 with the coarse tolerances of before, 0.38 and 1.28 with these alone, 0.33 and 0.34 with the wait; `SunMapBases`, one basis per square in the tracer's constants): the texels are snapped along axes that turn with the sun, so a basis turned every frame slid the whole grid, by about 2 units a frame 50,000 units from the world's origin at the game's sun speed, and the widest square's rays (17.6 units apart at a 15,000 shadow range) caught distant crowns at other points every frame. A cascade's tolerance (0.25° to 2° by the texel) is too coarse here: the shafts show the shadows of crowns hundreds of units up the ray, and stood still, then jumped. **Observed** (Mesa 26.3.3 lavapipe, 960x540, no anti-aliasing, shadow range 15,000, a still camera low in the Swamp at 15:22, a picture each game second): with a cascade's tolerance the beams stood still for one or two seconds, then moved 4.5 to 7.7 pixels at once (90th percentile over the haze); with this one 1.8 to 2.8 every second (the Meitou cascades: 2.0 to 3.9). A turn traces the square whole. **Observed** (2026-12-02, 1920x1080, DLSS at 0.83, shadow range 15,000, a new game: the hills west of the Hub at 16:00, joshua trees 2,500 to 3,000 units off drawn as impostors, a still camera with the game running, twelve frames, traced at every depth, a basis a frame against a basis held to a cascade's tolerance): pixels of the hills changing by more than 8 levels from one frame to the next, 850 before against 5 after (177 with the cascades past the rays); paused, nothing changed either way (**Observed**, one session, paused frame, alternated: 0.15 ms of GPU, the pictures differ as two frames of the same setting do; `MEITOU_SUN_MAP_SPREAD=0` traces all three every frame). It has its own binding (`uShadowSunMap`), its matrices and parameters in the top tiles and slices, past any cascade (`ShadowPass.SunMapSlot`, 5 to 7; on while `uMsLandmark.z` is 1: `msVolumeOn`, `msVolumeAt`: four texels compared, bilinear; a surface reads it 2 units towards the sun, `msVolumeSurface`). **Observed** (the user, DLSS): a volume of one ray per view froxel, 64 slices exponential in depth, stamped one copy of a caster per slice in the shafts and swam with the camera. Readers: the light shafts (`shaftShadow`), the lit dust (`particleSun`), and through
`kenshiShadowMeitou` the water's foam, the skin's light entry, impostors and the reflection (outside the view's volume: lit, but for the terrain and landmark maps).

<a id="traced-sun-pixels"></a>**Pixels.** `TracedSunShaders.Quarter` traces one pixel of each 2 x 2 block in direct 8 x 4 (32-wide, zero-LDS) waves, at a corner that moves from block to block so that no row or column of pixels goes
unsampled; `FillClassify` precomputes 3 x 3 block agreement once per 2 x 2 block (all lit, or all blocked with penumbrae within 1.5 times of each other), copies the quarter corner and non-receivers directly, and reuses the agreed answer for outdoor solids on one plane with their neighbours (`flatAround`) and outdoor foliage cards within 2 % nearness of their block's corner. Unsettled pixels are compacted per 8 x 8 tile to the front of a shared worklist for `Fill` (32-wide indirect dispatch, zero shared memory), and settled lit solids within grass reach are compacted to the back of the same buffer for the grass-only `FillGrass` kernel (compiling out solids and terrain traversal). **Observed** (2026-12-27, RX 9070 XT, RADV Mesa 26.3.2, 2560 x 1440 native TAA, 240-frame A/B and 60-frame pass stats): isolated `post traced sun` dropped 3.87 -> 3.17 ms (-18.1 %) in `swamp`, 2.72 -> 2.26 ms (-16.9 %) in `swamp-low` (40 chars), 1.77 -> 1.45 ms (-18.1 %) at The Hub 15:00, and 1.39 -> 1.26 ms (-9.4 %) at Heng 15:00; total GPU frame time dropped -0.77 ms (-5.9 % *) in `swamp`, -1.25 ms (-7.7 % *) in `swamp` orbit, -0.47 ms (-3.8 % *) in `swamp-low`, -0.22 ms (-2.9 % *) at The Hub, and -0.09 ms (-1.3 % *) at Heng, with 0 to 1 pixels >40/255 across all four normal screenshots. Metal build and `MetalComputeKernelTests` pass; Metal runtime untested.

**Rays** go to the sun's centre, the same every frame (no noise for the upscaler to average, no history to trail). There is no receiver identity as in KenshiNative's
G-buffer, so what it skips by name is skipped along the ray. Solids leave the plane the depth shows by half a pixel's footprint, slope-scaled; cards leave from the sun's face
and skip 3 footprints plus 0.5. Queries, each after the last missed:
- objects (as far as the shadows' range, at least the probes' 6000; solid ray length 20,000, matching KenshiNative), foliage, small foliage (`0x10`: radius 0.5 and up; see "Casters by size on screen"), characters (`0x40`), alpha-tested in
  candidates; a part an object's material cuts reports candidates through `ForceNoOpaque`;
- the fine terrain grid (1024 quads 8 apart, 4096 round the eye in 8 x 8 tiles ([render-gi](render-gi.md)), `TracedSunShaders.FineTerrainCells`; with 512, a hill 3,000 units off cast its
  shadow from the coarse grid's facets, a triangle with straight edges: **Observed** 2026-12-02 on the hills west of the Hub, x3 pictures; RTX
  4090, 1080p: +0.07 ms of GPU, about +190 MB of video memory) along the whole ray from the grid's own height under the point (a ray down within the relief's 12-unit amplitude; a point farther from the grid, a
  roof, leaves from where it is), lifted 3 units (+0.05 % of the distance; at 0.2 % a far hill's or rock's shadow came loose from its foot in pieces with lit gaps,
  **Observed** 2026-12-02 on the hills west of the Hub 3,000 to 4,000 units off, and no ground shadowed itself at 0.05 % there or over Stack): the grid holds no relief and not the curved outline, so a crest the relief raised must not see
  over a ridge its trough is shadowed by (**Observed** in play: lit ripple crests inside a dune's shadow), and the 24-unit blind range it had let the ground at a cliff's
  foot see the sun through the cliff; the middle grid (`0x08` too, no mask bit being free: 768 quads 32 apart, 24576 across, `TracedSunShaders.MidTerrainCells`) and past it the coarse
  grid (512 quads 80 apart, 40960 across, `CoarseTerrainCells`; its vertices inside the middle grid's square less one quad sunk to
  `SunkTerrainHeight`, so they overlap by up to two quads and leave no gap), both taking the heights straight between the samples as the far ground
  is drawn, both from where the ray leaves the fine grid's square (`coarseStart`, the squares in the mask's `fine` and `mid`), or from one quad of
  the grid that shades a point past the square. **Verified** (2026-12-02, hills west of the Hub at 15:00, a cliff notch about 9,600 units off, the
  heights there the world grid's): the pixels the coarse grid left lit decoded to points on the heightfield (within 5 units but one), and a march
  towards the sun over the heights from each meets them rising 30 to 100 units above the ray 75 to 160 units on: the ground shades itself there, as
  the middle grid has it; the coarse grid asked from one quad on left it lit, from two (160) also a far hill's shadow loose from its dark slope with
  a lit band between them; the cascades miss it too. The point positions came from the traced debug view written bit by bit (a local probe). **Observed** (2026-12-02, x3 pictures of the hills west of the Hub at 15:00, the canyon 3,000 to 5,000 units off,
  against the cascades past 2000): pixels lighter than the cascades by more than 25 levels (ridge and dune shadows lost) 6,761 at 160 apart from
  320, 4,569 at 80 from 160, 3,104 at 40 from 80; but at 40 from 80 the heightmap's slope stood in front of the cliffs' rocks and shadowed their
  faces in wedges (679 pixels darker than the cascades by more than 40 in a cliff's box, against 270 to 272 for the others). 40 apart cost +0.02 to
  0.03 ms of GPU on an RTX 4090 at 1080p. Back faces are skipped as the probes skip them, but not from interiors (bit 9);
- grass (`0x20`), only as far as the ray can stay under the tallest blade, fading out by amount (not noise) over the last quarter of its reach. Its
  reach is all the grass drawn (`FoliageRenderer.GrassDrawnRange`) within the rays' view depth taken to the frame's corners (`WorldFrame.TracedReach`),
  as KenshiNative traces every live grass page (**Verified**, KenshiNative `OgreKnCasterWorld.cpp` `grassTlasCut`: a reach only in its A/B test arms).

**Rocks at a generated level**: a TERRAIN-mode rock is drawn at a generated level ([render-foliage](render-foliage.md), `FoliageLod`) that may lie up to
the level tolerance's pixels off the full mesh the rays see (the tolerance times `ScreenLodMultiple`, growing past `LodFarDistance` as the cull
grows it; `FoliageRenderer.RayLodParams`, the mask's `lod`). A ray from a drawn point inside the full rock left it by a back face and shadowed
its own surface: dark caps and patches on far rocks that the cascades, which draw the level, never had. A solid ray whose first blocker is a
rock's back face (record kind Terrain under a foliage mask) within that deviation times the slope is traced again from there; a rock met by its
front, as from the ground at its foot, still shadows. **Observed** (2026-12-02, 1920x1080, DLSS at 0.83, the balanced rock on the hills west of the
Hub about 3,000 units off, traced at every depth): the cap and the patches gone, as with `Foliage levels` off; the hybrid's cascades had
neither. A smoothed rock ([render-terrain](render-terrain.md#rocks)) is drawn up to its relief's limit (`ReliefDepth`) plus the Phong
curve's (`RockSmoothing.PhongDeviation`, 4) under the flat mesh: that sum (`RockSmoothing.RayDeviation`, the mask's `lod.z`, 0 while the rocks
are drawn flat) times the slope is the least deviation passed. **Observed** (2026-12-15, the Southern Hive's rock spires at 14:00, the user's
settings, new game, paused, before and after builds): dark islands the relief's shape over the sunlit rocks, darkened further by the radiance cache,
gone; pixels under 40 of 255 in the view 26.1 % before, 12.1 % after (the overhangs' own shadows), 2 % with `Rock smoothing` off.

**Rocks at the drawn level**: a TERRAIN-mode rock is in the scene at the generated level the main view draws it at, chosen when the foliage block is
gathered by the cull kernel's rule (`FoliageRenderer.RayLevel`: the coarsest level whose deviation in pixels stays within the tolerance, grown past
`LodFarDistance`), a structure per level used built from the mesh's vertices and that level's range of its levels buffer (`FoliageRayScene.LevelMesh`;
Vulkan: Metal has no generated levels). **Observed** (2026-12-02, the hills west of the Hub): 171 foliage structures against 135, the picture the same.

**Foliage as drawn**: a foliage group is in the scene no further than it is drawn (`FoliageRenderer.RangeOf`, its size class's range or its layer's
at the range setting; `FoliageRayScene.Instances`). The casters by size reached the shadow range whatever the frame drew, so plants past their
range cast shadows with nothing above them: squares and streaks on far hills (**Observed**, 2026-12-02, x3 pictures of the hills west of the Hub
at 15:00: pixels darker than the cascades past 2000 by more than 30 levels, 29,503 before against 18,722 after, the rest under rocks and trees
the frame shows).

**Casters by size on screen** (`GiScene.CasterPixels`, 3): small foliage and characters cast while their bounds are at least 3 pixels across at the frame's lens (`PixelsPerRadian`), as far as the rays reach (**Reach** above); small foliage takes the largest on screen first within what the big foliage leaves of the foliage's places, and always at least `SmallFoliageInstances` (10,000; `GiScene.MaxInstances` 65,536, `MaxRecords` 196,608, with `ObjectReserve` 8,192 kept for objects past `ProbeRange` sorted by surface distance over radius so distant foliage cannot starve cliffblocks or landmarks, and `FoliageMinSize` aligned with `FoliageSizes.LargeFrom` 125). At 16384 a stand of bushes overflowed it and the bushes left out, the smallest on screen, changed as the eye moved: their shadows came and went (**Observed**, a scene of bushes and trees, traced sun, the camera turned round its target: 12200 to 15200 small casters in reach for about 11300 places, 1600 to 1900 trees; now all of them, GI stage 1.56 to 1.58 ms at 2560x1440). The gathering itself picks no more than those places hold (`FoliageRayScene.RunGatherPair`): it hands its picks over unordered, so a surplus cut later is any of them, a palm beside the camera as well (**Observed**, 2027-01-02, desert hills at 15:28: 39,024 big and 49,024 small picks for 49,024 places, and no shadow under the nearest palms and bushes). Fixed ranges (3000 for small foliage, 4000 for characters) left a tree or a character plainly in view without a shadow, further off or through a long lens (**Verified**, t_flats_shore, the same tree and character from 2500, 5000 and 9000 units at a matching lens: shadows at 2500 only before, at all three after). Through a lens longer than the game's the object range grows by the lens's factor, to 24000 at most. Cost at Gut (13184 foliage instances against 4326 with no small foliage): 0.02 ms of GPU (**Verified**, paused pair).
Small foliage is gathered from radius 0.5 (`GiScene.TracedFoliageMinSize`; the size on screen culls it further off) and as seen from anywhere within the eye's travel before the next gathering (`SmallFoliageSlack`: the move limit, plus the commit cell's diagonal with the lazy scene). At radius 6 most rocks of a desert rock field had no traced shadow beside rocks of the same meshes scaled a little larger, which had one (**Observed**, 2026-12-15, RTX 4090, the viewer at `--at 14450,-15750 --distance 140 --pitch 55`, 15:00 and 17:00: 1,785 foliage instances before, 3,417 after; at 17:00 the traced picture differs from the cascades' only along shadow edges). A dense bush plain stays at the instance cap (30,592) either way.

**Characters** (receiver class 3): a low-poly body's facet can face away from the sun while its smooth shading (and skin's band past the terminator) is still lit; a
ray from it stopped inside the body, a dark triangle (**Observed** on a face: eye corners, nostrils, the temple). There the ray starts under the facet, the nearest back of a
face within 0.8 units (`BodyChord`) is where it leaves the body, and blockers count from that point on. Its sun-facing facets skip blockers within 0.03 units (`BodyContact`: a crease between two facets drew hair-thin dark lines and notches). A shadow edge on a character is at least 0.025 units wide each way
(`BodyPenumbra`): the body's own shadows are polygons, and skin spreads light that far. What a character wears (surface bit 20 with no skin share, bits 28-31 0) has no body to cross: a cloth turned from the sun is in its own shadow (`TracedSunShaders.visibility`, `worn`), as for the lamps. The measurement is under [Traced lamp shadows](render-lights.md#traced-lamp-shadows); the sun's own is **Unknown**.

**Penumbra** (`PenumbraFilter`, shared with the lamps and `MetalTracedSun`, no history): the rays write, where blocked, the penumbra's radius at the receiver (the sun's tangent, the real
0.267 degrees (0.00465) times the `Sun size x` row (1 to 8, 1 by default), times the blocker's distance). KenshiNative's `shadows.sun_size` is the disc's
diameter in radians, 0.03 by default: about 3.2 real suns (**Verified** against its source, `OgreVulkanFxEffects.cpp`, the default and its comment). A pixel the light does not reach (turned away from it: its term is 0, or no traced
pixel) is no receiver: the filter keeps it and no neighbour reads it. Read as lit (no ray is asked there), a ripple's far slopes lit their sunward neighbours inside a
shadow and a caster's dark side lit the ground at its foot (**Observed** in play: lit crests in a building's shadow on displaced dunes, a lit band along the building's
foot, a lit rim round a character's boots). Each separable pass (rows, then columns) gathers along its axis out to `MaxRadius` (16 pixels) the distance-weighted (`1 / (1 + 0.5 k)`) mean world-space spread of blockers on the pixel's own surface (within the plane the depth shows and normal dot >= 0.35) whose own radius reaches the pixel, scaling each pass's tap count and plane tolerance by the active axis's world-space footprint (`axisFootprint`, clamped to 1–8× the pixel footprint) so grazing views do not stretch the vertical blur wider across dunes than horizontally; it then averages along the axis with a smooth cubic bell (`t²(3 - 2t)` to 0 at `radius + 0.5`, radius 1 to 16 pixels) whose value and slope both reach zero at the support edge. The former 16-tap 12-pixel sunflower search in the row pass clipped wide/diagonal penumbrae past 12 pixels (skipping the column pass where `c.a == 0`), and the flat box kernel left a C⁰ Mach-band halo along the outer silhouette (**Observed**, a character's shadow on flat sand at 2560×1440, `Sun size x` 3.2, zoom 42: sharp outer rim along both sides of the shadow before, completely smooth feathering after; `post` 3.30 → 3.31 ms, `lamp-shadows` 0.24 → 0.22 ms; Metal shares the shader, untested on macOS). The one-pixel least radius anti-aliases contact edges (the rays alone stair-stepped them under DLSS, **Observed** in play); the
rays leave from the jittered pixel's own depth, so the upscaler sees the edge move with its jitter. A still view gives the same mask every frame; under motion nothing
trails. Contact hardening follows from the blocker distance.
Each strip marks positive spreads in a 32-bit mask (**Observed** in `PenumbraFilter.SourceFor`). Each pixel searches marked distances nearest first.
The ends of a 40-pixel strip share bits, so both taps still check their own spread. The cubic blur uses every tap in reach, including lit ones.

**Characters** are in the rays (`TracedCharacters`, [render-lights](render-lights.md#traced-lamp-shadows)): the nearest 128 whose shadow can be in view, within 4000 and past it by their size on screen ("Casters by size on screen"), at the level the
colour pass draws, skinned with the frame's palettes, so a surface's ray leaves the same triangles it drew and a body shadows itself only where it does (armour layers, hair over
a face). No character layers are drawn.

**Grass.** `TracedGrass`: patches of pages within the reach across the ground are snapshotted on the render thread (`FoliageRenderer.PrepareRayGrass`) and filtered/sorted nearest-first on a background worker (`FoliageRenderer.RunRayGrass`, `StampCooldownFrames = 12`, waiting synchronously only on the initial frame), built at most `MaxBuilds = 8` and `MaxBuildTriangles = 65_000` weighted cost (`BuildCostFor`: `3 * tris + 5000` swaying, `2 * tris + 4000` static) within `GiScene`'s remaining `FrameBlasCostBudget`, 2 GB (8 % of the device budget, times the memory guard's yield share: [engine](engine.md) "Yielders"), 8192 instances (on top of the scene's other 32768), unused for 600 frames dropped. Pending incremental patches stage and commit to `_shown` every 8 frames (`StagedCommitInterval`) or on completion, and compactions or in-place sway rebuilds patch `_cachedInstances`/`_cachedRecords` via `Entry.ShownIndex` without re-sorting `_shown`. `TracedGrass.Map` (read by both `TracedSunPass` and `LampShadowPass`) keeps conservative height envelopes across dropped or exiting patches, re-centering only when the eye leaves an inner hysteresis box (`mapSlack` up to 2048 units) or stale marks reach `MapFullRebuildStaleThreshold = 2048`. The reach is `WorldFrame.TracedReach`'s, 1200 at least; the rays test the same reach
by distance from the eye. **Observed** (zone 14,30, 16:00, before this rule): a fixed 1200 by distance from the eye, faded from 900, left everything past 900 without grass
shadows: at boom 1400 the whole view; at boom 900 the far half. Now 152 patches, 90 MB at boom 900. A kernel expands the arena's blades at rest into a vertex buffer (65536
blades a patch at most), one rigid instance each. Blades whose foot or top is in a drawn interior mask's box collapse to a point (KenshiNative's fix, by box: over-cuts a
non-convex mask's concavity). A changed mask set or density rebuilds the page. Within `SwayReach` (800 units, where traced cards sway with the drawn blades using a frame-latched phase), a blade's ray starts right past its pixel footprint (`tMin`) and fades grass-on-grass cards in over tuft scale (`max(8.0, 3 * pixel)`) by `min(t, perp)` and `smoothstep(0.04, 0.20, |dir · N|)`, keeping layered multi-tuft meadow depth and full occlusion at shadowed bases while preventing perpendicular cross-quads from slicing a bright vertical seam down the middle of their own tuft (grass-on-ground and solid-on-grass stay untouched); past `SwayReach` (where traced cards hold still) it skips the 4-unit sway blind range (`BlindRange`). Patches within 800 units of the eye across the ground (`SwayReach`, up to `MaxSwayTriangles = 350_000` scaled down by frame build cost, nearest first) sway with the drawn blades (same phase and length as the blade program, top edge): the kernel writes their vertices again and their structures are refitted, the top level refitted over them. Past that the cards hold still.

**Observed** in `TracedGrass.ShowPatches` and `MetalTracedGrass.ShowPatches`: once no build can fit, the scan stops beyond the farthest resident
page in range, measured from the gather's snapped cell. Buffers never traced can skip the entry and cut checks. Vulkan defers the remaining
range by index after any nearer gaps. Deferred builds recheck buffer lifetime and resolve cuts when consumed.

**Scene fill.** Objects within the probes' 6000 go in first, then the foliage, then the objects out to the shadows' range while room is left past the reserve for grass and
characters (a longer range filled the instances and cut the trees). A foliage group's spheres and bounds are filled when the traced scene asks for them (the culls filled them
only for groups they drew): **Observed** (Obedience, 08:00, offscreen) the block held no foliage until its 120-frame rebuild, so the trees cast neither shadows nor beams in the
fog. The fine terrain grid's ray origin is taken down to the grid under displaced ground, never up onto it (a wall's foot against a cliff the grid passes above).

**Casters not wholly shown.** An object fading in or at its range's edge ([render-objects](render-objects.md#fade-in)) blocks its drawn share
of the sun: `GiScene.AddObject` writes `WorldObjectRenderer.RayWeight` (the range edge's weight from the eye times the fade in) into bits 8 to 15
of its records' `Interior` (`GeometryRecord.Fade`, 0: whole) and makes the instance report candidates; the mask's ray (`casterBlocks`) passes
such a caster, keeps the largest share met with its distance, and a ray nothing whole blocks returns 1 less that share. No noise: the share is
the same on every pixel of the shadow. The records are not in the top level or the sun map's keys, so a fade rebuilds nothing; the instance's
flag changes when the fade starts and ends. The sun map, the lamps and the GI take such a caster whole. A tree, bush or rock fading in
([render-foliage](render-foliage.md#fade-in)) does the same: the foliage block is gathered again within 6 updates of a new group or mesh
(`FoliageRenderer.AppearGeneration`, `AppearRebuildFrames`), so the plant is in the scene as it starts to show, and `FadeFoliage` writes each
fading instance's share into the frame's copy of its records.

**Not traced** (they cast no sun shadow while traced): construction sites (drawn clipped by their progress; the whole mesh would cast the finished building), debris
(bolts, dropped items) and birds (no caster in any mode; the mods' moving meshes are world objects and cast, [modding](modding.md#moving-meshes)), particles, objects past the range or their own part distance (`ObjectStreamer.Instance.Limit`, which the frame does not draw either) or drawn only as impostors, foliage past the shadows' range (nearest first within the instance budget; small foliage and characters under 3 pixels across), grass
past the reach, characters past the 128 nearest. Landmarks keep their map.

**Limits.** Blood on surfaces (`RecordSurfaces`) blends before the sun is added. Objects are traced at each instance's drawn LOD level (`WorldObjectRenderer.RayLevel`, keyed per `(source, level)` in `GiScene` and `MetalGiScene` so manual and generated LODs such as `Bones_Town_Ribs_Lo01.mesh` do not self-shadow against LOD 0); animated parts (rotors, turrets and doors) are posed to this frame's transform when `RayInstances` gathers them, and an object's texture tile is not read in the alpha test. The penumbra filter works on what the screen shows: a blocker's shadow whose taps fall on another
surface keeps its hard edge there. **Observed** costs: see Measured.

**Observed** (RTX 4090, 1920 x 1080 with DLSS, the median GPU frame time of 36, a still camera, shafts on). Cascades / traced / Off: the Hub at 17:12
2.47 / 2.08 / 1.71 ms, the close-up on sand 2.34 / 2.37 / 1.94, dunes at 06:24 2.04 / 1.62 / 1.34. Traced passes (an earlier run): rays and penumbra 0.07-0.10 ms,
the volume 0.09-0.11 ms, a close-up character 0.06 ms. With a still camera the frame-to-frame change is DLSS's own (0.09-0.16/255 mean), traced or cascades alike.

## Grass coverage

`grasslight` (Meitou, on; `Gi.GrassTransmission`, `TracedSunShaders.grassBlocks`, from KenshiNative's sun ray, `KN_GRASS_SOFT_MIPS`). With traced
grass shadows a sun ray reads each grass card it meets as the share of the ray's footprint its sprite covers, not all or nothing at the
threshold: the light left is multiplied by `1 − coverage` card after card, and once less than 0.05 is left the card blocks as a solid one. The
footprint is the receiver pixel's width plus the sun's diameter read as degrees times the distance along the ray: KenshiNative's
`knSunConeSpread` takes `shadows.sun_size` (radians) as degrees unless its `KN_AB=suncone` arm 2 is set, which is off by default (**Verified**,
its shader and `OgreVulkanFxEffects.cpp`; no suncone arm in its log on the Howler Maze run); the sprite is read at `log2` of the texels
that width spans (the card's texels per unit from the hit triangle and the sprite's size), clamped to 0.5-5, plus one level for the sway. A
card whose sprite is no binary mask keeps the cut: `Frame.AlphaBinary`, at least half the texels of the first level no larger than 1024 at
alpha ≤ 13 or ≥ 242 of 255 (KenshiNative's census rule), measured once per file on a worker thread; such a card's record carries the plain
sprite in its `Texture` (the far-cover sprite's levels are rescaled and would overstate it, `FoliageRenderer.GrassCoverage`). A pixel only
thinned by coverage, or any value strictly between none and all of the sun, is its footprint's answer already: it holds `PenumbraFilter.Kept`
and the filter keeps it as it is while its neighbours still read it, as KenshiNative keeps its coverage pixels (**Verified** against its source,
`kn_fx.hlsl` `fx_gtao_blur_ps`'s coverage mode and `OgreVulkanFxEffects.cpp`, on unless its `KN_AB=coverblur` arm 1). **Observed** (Howler Maze
reference view, 09:36, `Sun size x` 3.2, 2560x1440, traced-sun debug view): filtered, the grass's shadows on the sand were grey blurs; kept,
they are the thin dark streaks KenshiNative draws.

Cut-out leaves and object parts in the sun's rays, and everything cut out in the lamps' rays, take the light the same way
(`TracedSunShaders.casterShare`): the map is read at the level the pixel's footprint spans (a half-size lamp ray stands for two pixels and its
footprint narrows towards the lamp), as a ramp round the cut, `alpha / cut - 0.5`. Read at one fixed level, gaps under a pixel wide flipped
between lit and dark with the frame's jitter. Unlike grass, a pixel only leaves thinned is filtered: a crown is high over its shadow. What a
character wears keeps the cut. Metal runs the same kernel; untested there.

## Soft grazing sun

`grazesun` (Meitou, optional, off; `GrazingSun`, `atmoSunNormal` in `AtmosphereShaders`, `uAtmoParams.w`). The game lights a normal map's bumps with N·L times the cast shadow and nothing else
(**Verified**, `deferred.hlsl`, `lightingFunctions.hlsl` `CalcPunctualLight`), so a surface the sun grazes breaks into lit and black patches, and bumps stay lit on a surface facing away.
With the switch the sun's diffuse and specular terms take `mix(surface normal, mapped normal, smoothstep(0.1, 0.4, N·L of the surface))`: the map fades out of the sun's light below
24 degrees and is gone at 6; the sky's light, the lamps and the probes keep the mapped normal. Terrain (its height-field normal) and objects (the vertex normal) set the surface normal
(`atmoSurfaceNormal`); characters, foliage cards and impostors do not, so they are unchanged. **Observed** (save of a cracked plain, the sun 19.6 degrees up and 11.6 over the ground, whose
horizon towards the sun is 8.6 degrees: no cast shadow): the bright and black plates become evenly lit ground with the cast shadows left; at 13 h the same view changes by 4.0/255 mean
(the sun never passes 36 degrees at latitude 54). Not a model of the bumps' shadows: no bump shadows another, the map only weighs less.

## Validation and limits

Check low sun, cutout trees, interiors, cascade boundaries, camera/clock cuts, reflection and
far terrain. Compare redraw spikes/p99 as well as mean; cached passes can hide costs in averages.
**Observed** moving swamp views: far-cascade redraws cause spikes; scheduling/coarser casters can
reduce tails without a significant mean gain. Fog-cap and extra-cascade rules must preserve
clear views and Faithful behaviour. Source formulas/unknowns remain in the format reference.
