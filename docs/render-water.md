# Water rendering

`WaterRenderer`, `ReflectionPass`, ocean/shore/river bake and WaterShaders implement two modes.
Original water/material records: [formats/terrain.md](formats/terrain.md). Meitou motion is visual;
gameplay water stays Y100. Evolution follows the game clock and stops paused.

## Surface and waves

Faithful: flat surface and game shading/reflection rules. Its quad round the eye (1.5 times the view distance each way) is drawn as a lattice
whose lines lie at ±2^-k of the half side (k 0 to 20, `FaithfulLattice`), so no cell is wider than its distance from the eye. **Observed** (#2664, an
AMD integrated GPU at 1280x720, Faithful water, no reflection): drawn as four corners, the water's normal map showed in screen-aligned blocks about
16 pixels wide from the shore to the horizon. Meitou: camera-centred polar grid,
default 1024 segments (a vertex every 0.6 % of its distance from the eye, about 8 pixels at 1080p; 256 was 30); `--water-grid 256` reduces geometry with visible quality differences (Graphics > World > Water: "Water grid segments" and "Water wave resolution" (the FFT size), read at start-up). The waves a vertex carries are those its spacing can hold, so their shape at a world point depends on the eye's distance: **Observed** (an open beach, paused, the same moment with 256 and 1024 segments): at 256 the swell 150 to 300 units out was long smooth crests where 1024 draws the choppy waves, and breakers' crests changed shape as the camera moved (the user). The rings are spaced for the eye's height over
the highest the surface reaches (h, `GridHeight`; 0 within it): grid radius r lies r − h²/4r from the eye's foot (those within h/2 meet there), so
the spacing is the step times sqrt(radius² + h²), the distance to the eye h above (the vertex stage's `spacing`, which picks the waves a vertex
carries). The grid's triangles are drawn in 16 slices round the eye, in each from the outer rings in (the eye's fan last): the water writes no
depth, so a displaced crest in front of water further out must be drawn after it, else the water behind a wave showed through it. A ray of the
picture stays in one slice (the grid is round the eye), so the slices' order does not matter.
Three256² FFT cascades cover250/47/9m tiles with separate wave-number bands. JONSWAP wind spectrum,
mirror-conjugate coefficients and normalized directional spreading; zero/Nyquist/out-of-band
modes excluded. Evolve omega=sqrt(g*k), quantized to2pi/600s; modulo clock keeps phases precise.
Stockham row/column FFT packs displacement/slopes/derivatives into two mipmapped RGBA16F arrays.
Vertices choose mips by spacing; fragment slopes preserve fine shading. Jacobian<0.7 produces
crest foam. Wind change>10deg or12% rebuilds on a worker and blends10 game seconds.
**Verified** OceanTests single-mode transform and symmetry under synchronization validation.

Wave displacement fades in shallow/sheltered/shore water; surf uses baked distance/gradient and
exposure, with breaker/swash/foam envelopes, rather than bottom-slope distance approximation.
Game normal maps remain with reduced near strength. Shore-field bakes/publishing must not stall
frames; retain ready textures until replacements finish. RiverFlowBake derives channel flow from
heights because source flowmap RG does not follow channels; suppress ocean/surf in river channels.
### Shore waves

Meitou look, not in the game. One swell from a fixed direction (`ShoreTravel.Direction`, the same everywhere, so no weather or moved field moves a crest)
arrives as a plane wave over water deeper than 60 units and runs on at c = 22·sqrt(depth/60) units/s (depth clamped to 1..60; 14 over the beach, for the
run-up). Its arrival time is a first-arrival (Dijkstra, 8 neighbours) march over the shore field's grid, 250 units inland at most, softened by 16 binomial
passes so crests round where two arrivals meet; the walls and posts standing in the water (`BuildingFootprints.PlaneCut`: the level buildings' collision cut at
Y 100, rasterised every quarter texel) block it, so crests stop at a wall and bend round its ends. What is left of the swell (0..1) is the mean of the texels it
came from, thinned by land and walls beside its way (0.1 each, not those ahead), so narrow inlets and lees hold less. Both go in the shore field's B and A
(RGBA32F). The shader's phase is the wave count at (clock − arrival): a wave every 8 s on average, in sets of seven over which the period swings ±20%
(`waveCount`; the clock wraps at 4096 sets); the local wavelength is c times that period. Breakers break where the depth is 1/0.78 of their height (the
break distance from the local floor slope); past the break and in a film their height is held to 0.78 of the depth. Per-wave size noise rides with the
wave. The breaker front's slope is the height difference over 6% of a wavelength, at most 0.35 (over 2%
it made a thin steep strip that reflected as a bright greenish line ahead of every crest; found by cutting each term in turn). The breaker face's glow shows only within 80 units of the break (along the whole swell it drew a band ahead of every crest).
Surf foam lies where noise clumps and blotches in the wave's frame pass a narrow threshold
(rising with its age, holes even when fresh, frayed by the froth), with streaks of the blotch noise stretched 5:1 along the waves' way; its density
follows that texture linearly (0.3 to 1.2, capped at 1, so the filtered distant foam keeps its mean), never a flat white sheet, and the thickest whitewater is capped at 0.88 so holes remain; shaded by the froth at two turned fixed world scales. Every foam
pattern is world-space at fixed scales, so zooming never changes its size or shape: detail under a pixel is filtered by the texture's mips, and the
finest octave (the bubbles' walls) fades by the pixel's footprint (0.12 to 0.3 units), never by the eye's distance.
**Froth** (`WaterFoam`, the foam texture's A; every foam: surf, swash, rivers, open water, contact, wakes and splashes): not cellular. Five octaves of
domain-warped value noise less round holes of widely varying size (four scales, mostly small, about half the cells empty), so a rising threshold (more
age, less foam) leaves a sheet with holes, then irregular clusters, then dots; B holds bubble rings of 0.13 to 0.4 units for close views. The cellular lace
(R, a single-scale network of rims) read as a honeycomb of thin lines on aging foam and is left to the floor's caustics. Open-water foam drifts with the
current and, on still water, wanders half a unit over about a minute. The waterline: no still foam
ring (an exposed shore gets a little with each wave). On the swash the foam's lace rides the sheet: shifted by level / beach slope along the
waves' way, so it runs up with the uprush and back with the backwash; the sand behind dries in patches (two noises, 9 and 23 units) over the wave's cycle. Contact foam needs 2.5 to 4.5 units of standing (the ground relief made false lines). The water's
edge fades over 2 units along the ray and 0.6 of depth, whichever is longer (0.5 and 0.2 for the swash), smoothstepped. Ponds and sheltered water keep
the open sea's waves ×0.3 (by exposure) and the normal map's slopes whole (×0.08 and ×0.3 left a lagoon as flat as a mirror: rejected by the user); the far glitter keeps its mean only (its mask showed
the foam texture's cells, still, in a band of distance); the swash's sun glint ×0.25. **Observed** (offscreen sequences, Bark lake): crests come in from the open water, bend into the
bay and stop at the pier. Cost **Observed** (viewer bench, 2560x1440 with the default upscaler, RTX, Bark beach, 400 frames): the water stage 0.28 to 0.31 ms;
the bake 260 ms on its worker.

River coverage and biome scum are incomplete; object-contact foam and character wakes are the off-by-default [switch below](#contact-foam-wakes-and-ripples).

## Shading and reflection

Water combines Fresnel, normal distortion, depth absorption/refraction, sky/scene reflection,
caustics, crest light/glitter and persistent foam. Surface colour/clarity depend on biome/Tab
settings. Six live toggleable features (`WaterFeatures`, Settings > Water & reflections; Faithful turns all six off; packed in `WaterConstants.DepthPlanes.w` bits 0..4 plus `Underwater`):
- **Water surface shadows (`watershadows`)**: reuses the single `kenshiShadow(vWorld, up)` lookup (already evaluated for foam) together with `atmoCloudShadow` to shadow the sun glint, caustics, sunlit volume scattering and crest glow.
- **Physical water shading (`waterpbr`)**: flat-normal single-scattering volume in-scatter `(1 - exp(-sigma * l * k)) / (0.5k + 0.5)` (no wave-normal terminator on volume colour), downward sun attenuation `T_down = exp(-sigma * h / muL * 0.65)` on the dry-lit seabed copy, Snell-refracted view path `h / muV`, GGX sun glint (`F0 = 0.02`, `n = 1.333`) widened by screen-space normal variance (Tokuyoshi–Kaplanyan), and `uWaterShore` in `AtmosphereShaders.makeWet` capping the waterline sheen at `0.25` (never below rain's) and fading it over `1.5` units under water.
- **Clouds in water reflections (`waterclouds`)**: clamps below-horizon reflection rays to `y >= 0.002` and evaluates `atmoSkySeen` (volumetric clouds and weather fog) for the reflected sky fallback; when off, `ReflectionPass` also skips `SkyRenderer.PrepareClouds` and hides cloud layers in the mirrored sky draw.
- **Optical wave caustics (`watercaustics`)**: computes `1 / max(det(I + d * 0.25 * H), 0.28) - 1` from the centred-difference 2×2 height Hessian of FFT wave slope cascades 1 and 2 (`uOceanMaps` layers 4–5 at depth-blurred mips, kept active at reduced weight in sheltered ponds/lakes so caustics always animate smoothly with FFT gravity dispersion), gated by shadows and shared with the underwater pass.
- **Water algae and scum (`waterscum`)**: **Verified** (`data/materials/forward/water.hlsl`, `water.material` and the game's DDS textures): the scum opacity mask lives in `scumNormal.a` (`flowmap.b * scumNormal.a`), `scumAlbedo.a` holds gloss, and the diffuse textures are dark linear values read without sRGB decode. Loads every active biome's masked `(ScumMap, ScumNormal)` pair (skipping all-zero placeholders such as `Scum_NML.dds` and solid-alpha DXT1 terrain normals such as `EasySand_NML.dds` on Shem) into two 512² `Texture2DArray`s indexed by a nearest-filtered per-biome `ScumIndex` map (with scum repeats in `ParamsB.w`), lit and shadowed via `foamLight`.
- **Underwater view (`underwater`)**: when `eye.Y < WorldWater.Height`, forces `CaptureScene` and runs a fullscreen underwater pass (`WaterRenderer.DrawUnderwater`, 0 ms above water) with exact water-to-air Fresnel (`n = 1.333`, Snell's window inside 48.6°, shimmering underside total internal reflection outside), transmitted sun glitter, underwater optical caustics and Petzold double-HG forward-scattering light shafts; `ClientSession`/`CameraRig` let the free and photo cameras go down to the seabed while on.
**Observed** (hidden Vulkan 5K captures, afternoon sun with volumetric clouds, Howler Maze lake, Shem oasis and southern Swamp): all six toggles switch live with clean A/B differences (cliff/reed shadows on water, GGX glint and soft shoreline sheen, volumetric clouds appearing/disappearing in lake reflections, crisp optical caustic filaments on shallow Shem sand, subtle `SwampSCUM` algae patches in the Swamp without darkening clear Shem pools, and rippled Snell's window with underwater seabed caustics below Y 100); Metal untested.
**Observed** cost (RTX 3060 Laptop, 1080p, default settings, Shark in rain at zoom 120, each switch flipped in one session, two sessions): every
water switch within the runs' noise (0.15 ms of a 17.4 ms GPU frame); against the commit before them, the terrain pass 6.37-6.45 ms -> 6.70-6.79 ms in
that rain (the puddles' tessellation; with its hollow table, [weather](formats/weather.md), within the noise of it), the water pass 0.28 ms both.

Metal uses the same native bindless water programs (including the underwater pass) as
Vulkan; there is no Metal-only water fragment. The reflected scene remains mirrored around Y100
despite waves. Reflect level/range, frustum,
clip plane, water coverage and reuse age determine work; use original rules in Faithful.
The reflection is drawn with the engine's y-up clip space and looked up with `clip.xy / w * 0.5 + 0.5`: Vulkan's targets have row 0 at NDC -1, Metal's at NDC +1, so on Metal the lookup flips V (`uReflectFlip`, `WaterConstants.Clarity.w`, from `IGpuContext.RenderTargetsBottomUp`). **Observed** (owner, in play on Metal): without it the reflection was mirrored vertically, so it changed rapidly and showed nothing like what the water reflects as the camera turned; with it the reflection is right.
Meitou reflection skips unnecessary casters/shadows and shortens object/foliage reaches. Under the loading warm-up (`ReflectionPass.Warm`) it draws the whole mirrored view with none of those skips and without the water test, water in view or not, so its pipelines are made under the cover (#1857); the nearest water stays unknown then, so the water pass runs its full path too. Metal has no covered warm-up: there they are made when water first comes into view. The Low and Medium presets use half the scene's render
dimensions, High uses three quarters, and Ultra and Extreme use full size. Both backends use 4x MSAA by default (`--reflection-samples 1` disables it; the "Reflection samples" row, off to 8x, remakes the targets live); level 2 reflects
characters, level 3 placed objects and level 4 foliage. Fog in reflection must evaluate reflected world geometry
against the appropriate air/water bounds; ordinary camera fog cannot be applied indiscriminately.
The placed fog volumes are laid over the reflection by a pass that reads its depth (`ReflectionPass.RunFog`), the multisampled one with MSAA
on, so that target must outlive its pass: Metal stores it (`MetalContext.StoreActionFor`). **Observed** (2026-12-17, M6, Metal, the swamp
town of the `shark-flyby` benchmark paused, a low view over its water, 4x reflection MSAA): with the depth not stored the water mirrored
open sky and clouds under the fog; stored, it mirrors the fog as it does with MSAA off.

## Edges

Both waters measure their depth as the game does ([terrain](formats/terrain.md) "LOD, water and sun"): the distance
along the view ray from the surface to what is behind it, from the scene depth copied before the water
(`CaptureScene`: Vulkan's image copy, Metal's depth blit; Meitou without refraction keeps the slant path to the terrain's height). **Observed**
(a pond in the dunes, Metal against Vulkan): the same clear shallows, blue deeper water and wet band.
Faithful uses it as the game's alpha. Meitou absorbs along it and fades the last 2 units into the scene behind
(0.5 for the swash); both widen that fade to the two stored depths' precision (`2 * depthStep`, derived: 2.4e-7 z on
Vulkan's reversed float depth, 0.03 units at 120000; 2.4e-7 z^2 / near on Metal's conventional one), so distant shores
do not shimmer. Ground relief, rocks and legs meet the water without a line. The swash keeps its sheet's thickness:
its surface is raised over the beach and cut back to the run-up. Beside it, the raise above this moment's run-up is
subtracted (the breaker hump only where the vertices carry it, as in the vertex stage), else the water stood a few
units deep at a dry waterline (the stepped line along the heightmap contour). Wet sand blends over the full-size scene,
not the half-size copy. SSAO fades under the water plane the same way ([post](render-post.md) "SSAO").
The refracted colour is read depth-aware (`sceneUnder`): the half-size copy's four texels are weighed by how near the depths they average are to the pixel's own, and the surface's bend is dropped where it would cross a silhouette (3 to 10 % of depth). Plain filtering gave a leg or a blade in the water some of the bright floor beside it under its own thin water: a light rim along its edge (**Observed**, swimmers in the Flats Lagoon).
The depth copy is gated like the refraction: Meitou only with refraction on (`--no-water-refraction` pays neither),
Faithful only while the nearest water is nearer than 4000 units; with reflections off the nearest water is unknown, so it then runs
whether or not water is in view. **Observed** (2560x1440, DLSS, RTX 4090, Shark): about 0.03 ms with Meitou water (its
pass restart was there), 0.05 ms with Faithful (a pass restart plus a full-size depth copy).

## Contact foam, wakes and ripples

Meitou look, not in the game; the `contactfoam` switch (Tab "Water contact foam, wakes and ripples"), off by default, on both backends (Metal: the same programs and ripple kernel, the depth from `CaptureScene`; **Observed** at
the pond: the foam band at a wading character's waterline as on Vulkan). A second Meitou program pair
(`WATER_CONTACT`, made on first use), so off the water has none of it. Contact foam and the field's foam reach 1200 units, fading over the last 400, and join the foam
`amount`, so they take the lace, light and colour of the water's other foam.

- **Contact**: `sceneThickness` under a band of 1.5 to 4 units (wandering with the foam's noise), where the ray's end stands 1 to 3 units or more above the terrain under the point:
  rocks, posts, walls and legs; the shore keeps its own foam. Needs the scene depth: with `--no-water-refraction` the switch asks for the copy itself within its reach. The last 2 units'
  fade (Edges) lets the foam through.
- **Wave field** (`WaterRipples`): a damped wave equation on a 512² window of 0.5-unit texels round the camera's target, world-anchored and toroidal as the
  [ground trails](render-terrain.md#ground-trails) (snap 32 texels; gained strips wiped, all after a jump; a 24-texel sponge at the edge, so waves show within 104 units).
  State per texel (halves): height, its rate, foam, the water the bodies took. Symplectic Euler, isotropic nine-point Laplacian, fixed 1/90 s steps of game time (at most 6 a
  frame, none while paused). Speed sqrt(g d), g 98.1 units/s², d the water depth clamped to 0.4..3 units (6 to 17 units/s), from a 128² depth map baked on the CPU from the
  frame's terrain heights when the window moves; height and rate 0 on land, so waves stop at the shore and slow in the shallows. Damping 0.5/s on the rate, viscosity 0.12 units²/s.
- **Sources** (`WaterWakes.UpdateWakes`, `CharacterRenderer.WaterCapsules`): every character in the window with feet below Y 102, its posed body as one capsule per skinned
  bone (round the bone's pick boxes over all skinned parts, along their longest side; bones under 0.5 units skipped), those reaching the top 3 units of water. Each step that
  starts a frame, a texel takes the capsules' chord through the top of its column (`min(depth, 3)`, four samples, a texel's soft edge); 0.4 of the change since the last push
  goes into the height. So a moving leg raises a bow and leaves a hollow, stepping in or falling in raises a mound, a standing body makes only its idle motion's ripples, and the
  V of a wake is the waves' own: a Mach cone when faster than the waves (derived: asin(17/30), 35 degrees each side for a 30 units/s walk). **Observed** (sandbox floor 5
  units under water, 30 units/s walk): a bow wave, a V of ripples spreading behind and foam along the legs' path.
- **Shallow water**: a body's push is scaled by sqrt(3 / the column's depth) (0.5 to 3 units), so a step in ankle-deep water splashes and rings as
  visibly as in deep water; its churn foam fills the displaced water too, and the field's foam shows through the water's fade at the waterline.
- **Foot splashes** (`GroundSplashes`): each ground event of a foot (the game's footstep timing, [audio](audio.md#characters-footsteps-combat-voices) "Ground effect") whose bone
  is at most 6 units under the water, over ground under the water (not a floor), adds a splash to the next step: a crown 0.8 units high (rising at 10 units/s) on a ring of
  radius 1.6 to 1.9 units round a hollow, which runs out as a ring wave, and foam (0.75 to 0.98) over 2 radii, thickest at the crown; strength 0.5 to 1 by the
  character's speed (full at 50 units/s), less for a deeper bone. Where the water does not reach the ankle bone (no game splash there) the biome's shallowest
  `water effects` system is fired too. At most 32 splashes wait for a step. The field's foam (and the contact foam) is as thick on dark water as on clear
  (only its colour changes), unlike the water's own foam.
- **Foam**: renewed in a 1.2-unit ring where a moving body cuts the surface (by the rate it displaces water) and where the slope passes 0.45 (full at 0.9, at most 0.7);
  spreads a little and fades to a third in 2.5 s.
- **Shading**: written each frame into an RGBA16F storage image (height, slopes, foam; one level); the water's vertex stage adds the height where its vertices are under 3 texels apart, the
  fragment subtracts the slopes from its own (reflection, refraction, glint and the floor's bend follow) and adds the foam; all fade over the window's last 12 units.
  Where a pixel spans 1.5 to 4 texels the height and slopes fade out (the foam stays): the field has no mips.
- **Cost** **Observed** (NVIDIA RTX, offscreen 1280x720, sandbox walk, GPU timestamps round the compute, `water ripples:` line at exit): 5 to 10 us a step, about
  5 us for the write-out; 19 to 35 us for the 3 steps of a 1/30 s frame (about half that per frame at 60 fps). Nothing runs while the switch is off, no water lies in the window, the nearest water in view is past 1200
  units, or no body has been in the water for 20 game seconds (the field is then left as it is). The depth map is baked again every 120 frames (terrain streaming).
- **Faults**: a body capsule not finite, with a radius outside 0..30 units or far from the window is dropped (counted at exit, the first one logged);
  a depth not finite is land; every state value is bounded (height ±4 units, rate ±200, foam 0..1) and one not finite is reset to 0 when read and
  written, and the water reads a bad texel as calm, so no single fault spreads through the field or raises the water over the land (it once drew the
  whole window black).
- **Unknown**: capsules from axis-aligned pick boxes are rough for bones slanted in the binding pose; the foam does not drift with the water; objects and projectiles do not push the water;
  the fixed wave speed cap gives shallow-water (non-dispersive) wakes in deep water too, not the 19.5-degree Kelvin wedge.

## Safe work skips

Surf branches only for surf/swash contribution. Zero ocean strength skips displacement/slope
reads with explicit fragment gradients. Caustics skip beyond2500, at depth<=1.5 or sun below
horizon; bubble reads skip beyond600. Reuse depth/shore reads when compatible.
Refraction copy omitted when the nearest water (or the near plane) is >=max(1.5*clamped clarity distance,10000):
transmission is zero and swash faded. Higher clarity restores the copy. Do not infer absence
from terrain/reflection visibility. `--ab water-lean` isolates shader/copy skips; geometry quality
is independent. A scene with no nearby water can skip water work, with conservative bounds.

Grid in view (`WaterRenderer.DrawGrid`, switch `RingsInView`): each slice's indices run ring by ring from the farthest in, so one
index run per slice draws the rings between the nearest and the farthest ground distance at which the picture's rays (5 % wider) cross the slab the
surface stays in (water level ± the reach, `GridReach`: twice the sum of the shown ocean's significant height (`OceanSpectrum.SignificantHeight`:
4 √(2 Σ |h0|²), the larger of the two spectra while one blends in) times the choppiness, the breakers' largest hump (3.65 × `Shore.W`: 1.92 the largest
wave size, 1.9 the build-up; or the run-up, 1.92 × `Shore.Y`) and the ripples' clamp (4); at most 200, the fixed reach it replaced). The steepest ray
gives the nearest distance, the flattest the farthest (no cut when it does not go down). Sideways, a slice outside the rays' directions round the
eye by an angle g is drawn only out to the reach / sin g (the reach past a quarter turn), where the surface's sideways reach can bring it in. The
whole grid when the eye is within the reach above the level or under it. **Verified** (logged): the significant
height is 21.1 units at the strongest wind (20 m/s) and 6.5 at 5.7 m/s, where the reach came to 50.8 (breakers 14.9). **Verified** (M6, Metal, Bark, paused,
8 views from 8° to 70° pitch, 200 to 2000 zoom, the reach against a fixed 200): no difference on the water; 0.01 to 0.05 % of pixels differ, on object
and shadow edges, between the two launches. **Observed** (M6, 8 characters on open ground at (-11270, 24317), 11:00, 1080p High, the eye 67 units over the water level, no water in
sight): 61.2 -> 63.8 frames a second at zoom 31, 74.4 -> 78.5 at zoom 300; the Xcode trace gave the grid's vertex stage 11 % of the frame before.
**Observed** (the same view, the slices and the spacing by height against the rings alone): 26 % of the indices at zoom 31 (the eye 29 units over
the reach), 15 % at zoom 300; about 63 -> 65 to 67 frames a second at zoom 31, 79.5 -> 83 at zoom 300. **Verified** (M6, Metal, paused, against the
rings alone): Bark, 8 views from 10° to 80° pitch, 120 to 2000 zoom, the sea in 3: under 0.1 % of pixels differ, on object and shadow edges, none on
the water; the open sea east of Bark at the strongest wind, 8 views from 15° to 85° pitch, 60 to 2000 zoom: at most 0.13 % of pixels differ, the sun's
glint (its sparkles a pixel aside, the same to the eye). **Verified** (2026-11-16,
a test scene, paused, 5 views from 20° to 88° pitch with water in view, rings on against off: differences at the same-state noise floor).
**Observed** (RTX 4090, 2560x1440): the whole grid (1.46 M vertices) cost 0.33 ms whatever the view; a town view with no water in
sight draws 25 to 33 % of the indices, 0.14 to 0.16 ms; about 0.1 ms of the pass is not the grid.

**Residency** (`WaterRenderer.UpdateResidency`): the water maps, biome scum arrays, polar grid buffers, ocean FFT buffers and shore field
(`OceanWaves.ReleaseGpu`, `ShoreField.ReleaseGpu`) are made on the first frame that wants water (in view, the eye underwater, or reflections
off so it can't be told) and released after 60 s without (`WaterIdleMs`); pipelines and CPU sources stay. Remade ocean buffers hold old memory,
so the spectrum (one built for a wind change while released too) is written into both of its slots before the first pass: a blend from an unwritten
slot gives the waves whatever amplitudes that memory held, until the next wind change rewrites it. Water first seen beyond
`WaveFadeEnd` (5500 units, no wave displacement there) draws the flat quad while the polar grid is built off the render thread. **Observed**
(RTX 4090, 2560x1440): no water memory at The Hub, Sho-Battai and Squin, 189 MB at Shark.

## Verification and limitations

**Verified** MeitouWaterTests.Refraction_slice_keeps_transparent_floor_and_shore_runup checks
near water, high-clarity far water, short-clarity shore and the15000 default boundary. Grid tests
check both topology/winding. **Observed** close-shore screenshots show256/128 differences;
a still does not establish moving-wave quality. GPU savings on a shared card remain uncertain.
Use a fixed water clock, wind, clarity, resolution/upscaler and texture quality for comparisons.
**Unknown:** incomplete river and scum interactions, and behaviour over all winds/biomes. A
shutdown VkImageView leak was observed in validation;
zero rendering-time errors alone does not establish clean destruction.
