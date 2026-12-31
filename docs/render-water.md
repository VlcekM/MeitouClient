# Water rendering

`WaterRenderer`, `ReflectionPass`, ocean/shore/river bake and WaterShaders implement two modes.
Original water/material records: [formats/terrain.md](formats/terrain.md). Meitou motion is visual;
gameplay water stays Y100. Evolution follows the game clock and stops paused.

## Surface and waves

Faithful: flat surface and game shading/reflection rules. Its quad round the eye (1.5 times the view distance each way) is drawn as a lattice
whose lines lie at ±2^-k of the half side (k 0 to 20, `FaithfulLattice`), so no cell is wider than its distance from the eye. **Observed** (#2664, an
AMD integrated GPU at 1280x720, Faithful water, no reflection): drawn as four corners, the water's normal map showed in screen-aligned blocks about
16 pixels wide from the shore to the horizon. Meitou: camera-centred polar grid,
default 512 segments, the High tier's (Medium 256, Ultra and Extreme 1024: a vertex every 0.6 % of its distance from the eye, about 8 pixels at 1080p; 256 was 30. **Observed**, M6, Metal, 1080p, High, frame ms at open sea / coast / lake against 1024: 512 saved 2.0 / 1.5 / 0.8, each wave shifting about a pixel in paused frames with no faceting seen); `--water-grid 256` reduces geometry with visible quality differences (Graphics > Water: "Water grid segments" and "Water wave resolution", 128 or 256, read at start-up; like the wave scale, shown only while the water is Meitou). The waves a vertex carries are those its spacing can hold, so their shape at a world point depends on the eye's distance: **Observed** (an open beach, paused, the same moment with 256 and 1024 segments): at 256 the swell 150 to 300 units out was long smooth crests where 1024 draws the choppy waves, and breakers' crests changed shape as the camera moved (the user). The rings are spaced for the eye's height over
the highest the surface reaches (h, `GridHeight`; 0 within it): grid radius r lies r − h²/4r from the eye's foot (those within h/2 meet there), so
the spacing is the step times sqrt(radius² + h²), the distance to the eye h above (the vertex stage's `spacing`, which picks the waves a vertex
carries). The grid's triangles are drawn in bands of 8 ring pairs (5 % of their distance deep) from the outer rings in, in a band its 16 slices
round the eye one after the other, the eye's fan last: the water writes no depth, so a displaced crest in front of water further out must be
drawn after it, else the water behind a wave showed through it. A slice cannot be drawn whole before the next: the waves move the surface
sideways across the slices' borders, and the far water of one slice then covered the near crests of the other (**Observed**, M6, Metal, a
12.3 m/s sea seen from low over the water: light patches in columns at the borders towards the horizon). **Observed** (four paused views
there): bands of 8 pairs and of 1 differ by 9 to 41 pixels of 2 million, two runs of one build by 6 to 38; slice by slice differed from
them by 180 to 760.
### Open waves

`WindWaveMaps`: the wind waves of NVIDIA WaveWorks 2.2, its CPU backend ported to C# (`Water/WindWaves/`, bit-identical to the
original's ARM64 build in the port's own harness; [THIRD_PARTY_NOTICES](../THIRD_PARTY_NOTICES.md)).
- Four cascades over tiles of 1000, 191, 36.6 and 6.99 m (each 5.23 times the next), each keeping its own band of wave numbers; 256²
  (WaveWorks' High) at the wave resolution 256, else 128² (Normal; `--water-waves`). JONSWAP spectrum of the weather's
  wind (1.5 m/s at least, capped below), fetch 30 km, peaking 3.3, full wind dependency, no swell, lateral multiplier
  `Choppiness` (1), no UV warping.
- The spectrum is given the wind reversed: WaveWorks moves each wave as H0(k) e^(iωt) under a transform with a positive exponent, so against
  its k, and keeps the k along its wind; given the weather's wind (the way it blows: [wind generators](game/buildings-production.md#rotating-parts)
  face against it) the sea ran upwind. **Observed** (the open sea, heights along the wind 0.3 s apart cross-correlated): the crests moved at
  3.3 m/s against the weather's wind before, with it after.
- One step per change of the game clock (none while paused), its time the game clock in seconds; the tasks run on the thread pool
  (`WindWaveSteps`) and the render thread does not wait for them: it starts a step, shows it in the frame after it has finished and then
  starts the next, so the maps are a frame or so behind the clock. The upload and the height query (`HeightAt`) read a copy of the shown
  step's texels, never the arrays the running step writes. Only the first step after the maps are made is waited for. Nothing is allocated
  per step. **Observed** (M6, Metal, 1080p, the sea off Bark: the render thread's stage that holds the step, waited for against not): 0.50 ->
  0.16 ms at Medium, 0.97 -> 0.50 at High, 1.17 -> 0.61 at Ultra, the values of the commit before the waves. The sea's wind follows the weather's (which moves in steps: a region's
  wind update, the camera entering another region) by at most 0.25 m/s and 0.03 rad a game second, and the spectrum is computed again
  whenever the sea's wind has moved 0.1 m/s or 0.01 rad: steps too small to see, so there is no blend. **Observed** (M6, Metal, the open sea
  east of Bark, the weather's wind forced from 2 to 20 m/s and turned 120°): the sea's wind arrived after 72 s, the significant height rose
  from 2.7 to 58.6 units without a jump between shots 5 s apart; at 20 m/s the Bark coast's sheltered bay stayed calm and no wave cut
  through the land.
- Each step's displacements (RGBA16F, metres; the simulation's x, y are the world's x, z, its z the height) go through the frame's constant ring
  into a four-layer array with mips, read by the vertex stage only. Two compute kernels ported from WaveWorks' HLSL
  (`WindWaves_BlurFoamAndCalculateGradientsAndMoments` without the moments, `WindWaves_InjectAndBlurFoam`), each one dispatch over the four
  cascades, keep the foam energy in a float buffer from step to step and write a second four-layer array with mips: per texel the gradient
  along x and z (the slopes negated), the foam energy and the fold J. So the fragment reads one texel per cascade (four). The wind is given as a Beaufort force (its fraction by the speeds of WaveWorks' table), so the fetch, the spectrum's
  peaking and amplitude, the choppiness and the five foam settings are that table's for the force.
- Shaders: the units (×10) and axes (`xzy`) are converted in the shader; a cascade's UV is the position over its tile plus half a texel
  (WaveWorks' offset). Vertices choose mips by their spacing. The fragment adds the gradients to its normal's slopes; its foam is the larger
  of the whitecaps, (Σ (1 − J) · 0.5^c − the whitecaps threshold) × 10 (WaveWorks' threshold over the period, 0.50 from 9.3 m/s up), and 0.75 of
  the foam energy as WaveWorks' sample combines it (100 times the product over the cascades, the finer ones easing to 0.7 / √5.23 from 30
  tiles away); both times the open-water scale, and both fading out over the last of the depth (none in 0.5 units of water, all from 6). No crest glow: the swell passes its fixed heights over whole stretches of sea (**Observed**: pale blotches from above).
- The sea's wind is capped at 12.3 m/s (`WindWaveMaps.MaxSeaWind`, Beaufort force 6, a significant height of about 3 m): the weather's
  wind goes to 20 m/s, which over this period is a storm's 6 m sea.
- Wave scale (k, the Graphics > Water setting `Water wave scale x (Meitou)`, 0 to 10 in tenths, 1 by default and at every preset, the look's;
  `WaveSet.SeaScale`): a sea k times as high as the weather's, from still water (0) to storms the game's weather never blows. It applies live: the
  sea's wind follows the new value at its usual rate (k^(1/1.46) times faster above 1, never slower). The shore waves' calm-day size is
  scaled by k below 1 (eased over about ten seconds), so at 0 there are no breakers, run-up or wet band, only the normal maps' ripples.
  The sea's wind (cap included) is scaled by k^(1/1.46), the wind that makes the waves k times higher, so their lengths, periods and foam
  are the table's for that force; past force 12 (40 m/s) and below 1.5 m/s the amplitude makes up the rest. A sea made higher (k over 1) grows to
  its height away from the coast (`WaterRenderer.SeaGrowth`): k^0.3 of the weather's height up to 600 units off the shore
  (`CoastSeaShare`), its own from 4000.
  **Observed** (the port on the CPU, one step a half force): the significant height grows as
  the wind's power 1.46, 3.0 m at force 6 (peak wavelength 57 m), 7.1 m at 9 (118 m), 16.9 m at 12 (281 m).
- Further from the coast the wind waves are higher (`seaScales`, `WaterRenderer.OffshoreGrowth`): by up to 30 %, from 600 units off the
  shore to the shore field's farthest distance, 4000; the grid's reach allows for it.
- The sea at the coast (`seaScales`, mirrored by `WaterRenderer.LongWaveScale` for bodies): the cascades are two bands, the long waves
  (the first two, `WindWaveMaps.SwellCascades`) and the chop, each with its measured significant height (`BandHeights`). Each band is
  held to what the sea can stand at the place (`seaRoom`): 0.6 of the water's depth and 0.15 of the distance to the waterline, so off a
  steep shore it comes down over a stretch; the sea's flat floor says nothing of the depth, so from there the room grows with the
  distance. On an exposed shore the long waves hand over to the shore waves (`shoreTrain`: all the sea's at 460 units off the
  waterline, all the shore's from 160), so the two never stand in one place; a sheltered shore has no shore waves and keeps the sea's,
  held to the depth, up to the beach. The chop stays on both.
- The world maps that set the game's normal map's scale (`uParamsA`) and scroll direction (`uFlowMap`) are read between their four texels
  with the full fraction (`mapExact`: each component's four texels in one `textureGather`, blended in the shader; the Meitou water only). The sampler's filter places a lookup to 1/256 of
  a texel, so scale and direction change in steps, and a step times the world position (some 1e5 units) shifts the normal pattern by a
  visible part of its tile. **Observed** (M6, Metal, a low view over calm shallows by a beach, the normal-map term drawn alone): hard,
  world-aligned blocks a few units across in it, and so in the reflection, wherever the biomes' values differ; with the exact read the owner
  saw none in play. A cubic read of the normal map and a depth averaged over the terrain's 0.15-unit height steps were tried against them:
  neither changed the blocks, nor anything else in paused frames (the same moments with and without) at 1 and 10 times the sea.
- The surface is pinned at the waterline (the vertex stage): the open waves lift and lower it no further than 0.8 of the depths and
  distances `seaRoom` takes (eased, so no crest is cut flat), and move it sideways no further than half the way to the shore, so no
  vertex carries its height over the shallows or the land.
- The shore waves are sized by the open sea (`WaveSet.Step` with `WaterRenderer.CoastSea`, the sea's significant height as it stands at
  the coast): a calm day's swell at no sea, the height the strongest wind gave them at the wind cap's sea (30 units), and on with a sea
  made higher.
  **Observed** (M6, Metal, the Bark coast at 12.3 m/s, k 1 and 10): no wall of water or raised edge along the beaches or in the coves;
  at k 10 the sea is white with foam from some 500 units out.
- Bodies ride the waves (drawing only; the simulation's water is flat): a body as deep in the water as a swimmer is drawn
  (`CharacterFeed.WaveLift`: none down to waist-deep, 6 units, all from 15; a downed body or a ragdoll, which is not lowered into the water
  and floats by its bones, by the depth of the water under it instead) is drawn higher by the surface's height over its place
  (`WaterRenderer.WaveLift`): the wind waves' height from the last step on the CPU (`WindWaveMaps.HeightAt`, band-scaled damped fixed-point
  query matching `MeitouVertex`'s swell/chop scales and shoreline lateral clamp, with open-sea fallback beyond the shore field) using the shore
  field's distance and exposure (`ShoreField.TrySample`, every fourth texel) and the river map's weight. **Observed** (M6, Metal, six swimmers
  in a 12.3 m/s sea east of Bark): each at the surface, on crests and in troughs; unconscious bodies followed there by the camera stayed in the
  surface. The contact waves' water level does not follow.
  A mod's `WaterAt` (`WaterRenderer.WaveSample`, `WindWaveMaps.SampleAt`) uses the same band-scaled damped query and adds the surface point's
  scaled sideways displacement, its fold (1 − the Jacobian of that displacement at the converged undisplaced point, central differences over
  ±0.25 m), and the way the waves travel (`WindWaveMaps.Heading`, the sea's wind; the waves' axes are the world's x and z).
  The body has its inertia: its lift follows the surface as a near-critically-damped substepped spring on the waves' clock (6.5 rad/s, damping
  ratio 0.9, lag bounded within ±2.5 units of the surface so large waves do not overshoot into mid-air or sink swimmers deep underwater); a gap
  of over 0.5 s of that clock puts it on the surface at once.
- A mod's carrier drawn off its simulated pose (`ModContext.SetCarrierMotion`, [modding](modding.md#carriers)) takes those it holds and those
  on its floors with it instead of the lift (`CarrierMotions`, `CharacterFeed.Afloat`): each is drawn turned about the carrier's pivot and
  moved by its offset. **Observed** (M6, Metal, a 12.3 m/s sea east of Bark): a character held in a small hull and one standing in a larger
  hull's wheelhouse stayed in place on the heaving, leaning hulls, at rest and under way.
- The period is WaveWorks' own 1000 m: the table's foam settings are for its texel sizes. **Observed** (the port and both kernels run on the
  CPU, 20 s of steps, the fragment's foam amount at 40 000 points with every cascade at full weight): at 1000 m the foamed share of the sea
  is 0.01 % at 4.3 m/s, 0.07 % at 6.7, 0.9 % at 9.3, 2.9 % at 12.3, 12 % at 15.5 and 16 % at 20; at 250 m it was 50 %, 31 %, 5.7 %, 13 %,
  38 % and 36 %. In the game (M6, Metal, the open sea east of Bark from above): no foam at 4.3 and 6.7 m/s, single patches at 9.3, more at
  each of 12.3, 15.5 and 20.
- **Observed** (M6, Metal, 1080p, a new game with no mods, the default weather, 60 s a view; frames a second with the game's former ocean,
  commit `cb71b19a7`, then with these waves): the open sea east of Bark 82.6 -> 91.4 at Medium, 63.1 -> 68.1 at High, 42.4 -> 44.5 at Ultra,
  35.8 -> 37.0 at Extreme; the Bark coast 90.0 -> 95.1, 65.8 -> 68.5, 37.0 -> 37.8, 28.2 -> 28.5; an inland lake 119.9 -> 125.3,
  92.1 -> 95.3, 50.7 -> 51.3, 36.9 -> 37.1. The profiler's water stage at High: 6.5 -> 5.3 ms at sea. The CPU step takes 0.7 to 1.1 ms
  off the frame at 256² (0.34 at 128²; about 29 steps a game second; the exit log's `wind waves:` line); the wave resolution at 128 gave
  92.5 frames a second at Medium at sea against 91.4.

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
wave; along its crest each wave dies out to nothing over stretches of a hundred or two units, because near the break the depth limit gives every
wave on a beach the same height and only a gap breaks the wall. A breaker under about a unit high is none. The front steepens towards the break only as
far as the wave is high (full from 6 units), and the face's glow and the trough's shade grow with its height in units (full at 8), so a low wave in
calm weather is a swell line. The size noise is read in the wave's own frame, which runs at the water's speed over the beach too: with the run-up's 14 units/s
there, the size jumped at the waterline. The swash's raise goes by the larger of the size and the wet sand's (`sizeLift`), and the wet
sand's steps from one wave to the next at the crest, so the raise eases through the larger of the two over a tenth of a cycle there.
**Observed** (M6, Metal, exposed beaches, paused, the surface's steepness drawn, each change with and against without at the same
moment): each step stood as a wall along the waterline or the crest, drawn as a staircase of the grid's triangles (at 10 times the sea a
row of teeth along the beach) with the foam smeared down it; without the steps, none.
**Observed** (Bark's exposed beaches, low views, wind forced to 1.5, 6 and 12.3 m/s): at 12.3 m/s the crests come in
segments rather than one wall; at 1.5 m/s the crest is a gentle line. The breaker front's slope is the height difference over 6% of a wavelength, at most 0.35 (over 2%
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

Open water (`shoreAt`, both stages): further than 1600 units from every shore (the field's distance, one plain lookup) and outside every river,
the distance, exposure, arrival time and swell come from that lookup alone; the five cubic lookups (20 reads) for the shore's and the swell's
directions and the breakers' noise are left out, as nothing there uses them. **Observed** (M6, Metal, 1080p, the open sea east of Bark, 60 s):
the water stage 8.25 ms with them, 6.4 without; paused frames of the open sea, the Bark coast and an inland lake differ by no more pixels
(under 130 of 2 million) than two runs of one build do. The sun shadow is looked up once for every water pixel within 8000 units (its plane
from the position's derivatives, taken before the discard) while the surface shadows switch is on. Off (the tiers below Ultra), the water draws
a specialized program compiled without the lookup (`WATER_NO_SUN_SHADOW`): the foam and the scum take the terrain's far
shadow alone (no building/cliff cascade shadows on them either), and the cascade lookup's cost goes with it (**Observed**, M6, Metal, 1080p, frame
ms at open sea / coast / lake: 1.7 / 1.2 / 0.9 at High; a branch on the switch in one program saved 0.1). All global Meitou water switches
(`WaterContact`, `WaterFeatures.SurfaceShadows`/`PhysicalShading`/`CloudReflections`/`OpticalCaustics`/`Scum`, `Refraction`, `Lean`) are
specialized via compile-time `#define` variants (`WaterRenderer.MeitouSources`), with the active startup variant precompiled at load.

River coverage and biome scum are incomplete; object-contact foam and character wakes are the off-by-default [switch below](#contact-foam-wakes-and-ripples).

## Shading and reflection

Water combines Fresnel, normal distortion, depth absorption/refraction, sky/scene reflection,
caustics, crest light/glitter and persistent foam. Surface colour/clarity depend on biome/Tab
settings. Six live toggleable features (`WaterFeatures`, Settings > Water & reflections; Faithful turns all six off; packed in `WaterConstants.DepthPlanes.w` bits 0..4 plus `Underwater`):
- **Water surface shadows (`watershadows`)**: the single `kenshiShadow(vWorld, up)` lookup (for the surface, the foam and the scum; compiled out with the switch off) together with `atmoCloudShadow` to shadow the sun glint, caustics, sunlit volume scattering and crest glow.
- **Physical water shading (`waterpbr`)**: flat-normal single-scattering volume in-scatter `(1 - exp(-sigma * l * k)) / (0.5k + 0.5)` (no wave-normal terminator on volume colour), downward sun attenuation `T_down = exp(-sigma * h / muL * 0.65)` on the dry-lit seabed copy, Snell-refracted view path `h / muV`, GGX sun glint (`F0 = 0.02`, `n = 1.333`) widened by screen-space normal variance (Tokuyoshi–Kaplanyan) with night planetshine (`uGlintSun = 1 - Planetshine.Weight(sun.Y)`) scaling down the 10× sun boost to `0.25` with a soft-knee roll-off (`x / (1 + x / 6)`) so wave crests stay crisp and sparkling without clipping to white or flat grey, attenuating glint by `atmoSkyFogVis()` under dense weather fog, and `uWaterShore` in `AtmosphereShaders.makeWet` capping the waterline sheen at `0.25` (never below rain's) and fading it over `1.5` units under water.
- **Clouds in water reflections (`waterclouds`)**: clamps below-horizon reflection rays to `y >= 0.002` and evaluates `atmoSkySeen` (volumetric clouds and weather fog) for the reflected sky fallback; when off, `ReflectionPass` also skips `SkyRenderer.PrepareClouds` and hides cloud layers in the mirrored sky draw.
- **Optical wave caustics (`watercaustics`)**: computes `1 / max(det(I + d * 0.25 * H), 0.28) - 1` from the centred-difference 2×2 height Hessian of `WindWaveMaps` surface gradient cascades 2 and 3 (`uOceanSurface` layers 2–3, tiles ~366 and ~70 units, at depth-blurred mips; kept active at reduced weight in sheltered ponds/lakes so caustics always animate smoothly with wind-wave dispersion), evaluated at the depth-reconstructed seabed point `end` (falling back to flat-plane parallax only without scene depth) and attenuated on near-vertical banks (`smoothstep(0.15, 0.65, |bedN.y|)`) so steep shores do not stretch with camera angle, gated by shadows and shared with the underwater pass.
- **Water algae and scum (`waterscum`)**: **Verified** (`data/materials/forward/water.hlsl`, `water.material` and the game's DDS textures): the scum opacity mask lives in `scumNormal.a` (`flowmap.b * scumNormal.a`), `scumAlbedo.a` holds gloss, and the diffuse textures are dark linear values read without sRGB decode. Loads every active biome's masked `(ScumMap, ScumNormal)` pair (skipping all-zero placeholders such as `Scum_NML.dds` and solid-alpha DXT1 terrain normals such as `EasySand_NML.dds` on Shem) into two 512² `Texture2DArray`s indexed by a nearest-filtered per-biome `ScumIndex` map (layer, weight, distortion, scale in quarters), lit and shadowed via `foamLight`. The scale is one biome's own, never a blend: it multiplies the world position, so a scale blended across a border (12 to 0 over a blend-map pixel of 288 units near the Holy Nation's rivers) squeezed about 95 tiles into it, seen as dark stripes with a straight edge. The weight is read between the map's texels, as the game's blend map is.
- **Underwater view (`underwater`)**: compiled at startup with `_meitou` and PSO-warmed on the first draw (no stall on first dive); activates
  when `eye.Y < SurfaceHeightAt(eye.X, eye.Z)`, forces `CaptureScene` and runs a fullscreen underwater pass (`WaterRenderer.DrawUnderwater`,
  0 ms above water) that raymarches the displaced WaveWorks + breaker height field (`waveSurfaceY`, 24 steps + 5 bisections), samples all four
  `uOceanSurface` gradient cascades weighted by `seaScales`, and shades exact water-to-air Fresnel (`n = 1.333`, Snell's window inside 48.6°,
  shimmering underside total internal reflection outside), transmitted sun glitter, underwater optical caustics and Petzold double-HG
  forward-scattering light shafts; `ClientSession`/`CameraRig` let the free and photo cameras go down to the seabed while on.
**Observed** (hidden Vulkan 5K captures, afternoon sun with volumetric clouds, Howler Maze lake, Shem oasis and southern Swamp): all six toggles switch live with clean A/B differences (cliff/reed shadows on water, GGX glint and soft shoreline sheen, volumetric clouds appearing/disappearing in lake reflections, crisp optical caustic filaments on shallow Shem sand, subtle `SwampSCUM` algae patches in the Swamp without darkening clear Shem pools, and rippled Snell's window with underwater seabed caustics below Y 100); Metal untested.
**Observed** cost (RTX 3060 Laptop, 1080p, default settings, Shark in rain at zoom 120, each switch flipped in one session, two sessions): every
water switch within the runs' noise (0.15 ms of a 17.4 ms GPU frame); against the commit before them, the terrain pass 6.37-6.45 ms -> 6.70-6.79 ms in
that rain (the puddles' tessellation; with its hollow table, [weather](formats/weather.md), within the noise of it), the water pass 0.28 ms both.

Metal uses the same native bindless water programs (including the underwater pass) as
Vulkan; there is no Metal-only water fragment. The reflected scene remains mirrored around Y100
despite waves. Reflect level/range, frustum,
clip plane, water coverage and reuse age determine work; use original rules in Faithful.
The image is drawn only inside the rectangle the visible water looks up (`ReflectionPass.WaterRect`, padded): the culling to the water within the
reflection range, the sky and the fog volumes to the water up to full haze. Outside it the image keeps the fog color it was cleared with, which is
what water smaller than the rectangle's samples (about 20 pixels apart) mirrors when no other water is beside it. The clouds are still marched for
the whole image, since their history needs it.
The game pushes the reflection's lookup sideways by the normal times 60 units over the depth, cut at 4% of the screen (Faithful keeps that). Meitou's
push is by at most the distance to the waterline (what the water mirrors stands at least that far off) and eases towards 3% instead of being cut.
**Observed** (Bark's beaches, low views along the shore, the debug run with the mirror switched off removing the marks): with the game's rule the
shore's edge showed twice beside itself and the beach's mirror image lay on the water in hard, blocky specks.
The reflection is drawn with the engine's y-up clip space and looked up with `clip.xy / w * 0.5 + 0.5`: Vulkan's targets have row 0 at NDC -1, Metal's at NDC +1, so on Metal the lookup flips V (`uReflectFlip`, `WaterConstants.Clarity.w`, from `IGpuContext.RenderTargetsBottomUp`). **Observed** (owner, in play on Metal): without it the reflection was mirrored vertically, so it changed rapidly and showed nothing like what the water reflects as the camera turned; with it the reflection is right.
Meitou reflection skips shadow cascades and landmarks while keeping the 1-tap whole-world terrain shadow map (`msTerrain`, depth fade bypassed via `ShadowPass.TryGetReflectionTerrainBlocks` and a uniform fast path in `kenshiShadowMeitou`) so shadowed canyon walls and mountain valleys match the main view instead of glowing in direct low sun, and shortens object/foliage reaches. Under the loading warm-up (`ReflectionPass.Warm`) it draws the whole mirrored view with none of those skips and without the water test, water in view or not, so its pipelines are made under the cover (#1857); the nearest water stays unknown then, so the water pass runs its full path too. Metal has no covered warm-up: there they are made when water first comes into view. The Low and Medium presets use half the scene's render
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
do not shimmer. Ground relief, rocks and legs meet the water without a line. Near an exposed shore the surface is
raised to the swash's highest reach; the vertex stage passes that lift and the breaker hump on, and the raise above the
higher of the hump and this moment's run-up is no water. Beside the beach it is subtracted from the depth, else the water
stood a few units deep at a dry waterline (the stepped line along the heightmap contour). On the beach the swash and the
wet sand lie on what the view ray meets (its height from the depth copy), not on the ground under the undisplaced point:
that is off it by the raise's parallax, and the swash hovered over the sand as a sheet cut along the grid's triangles; a
ray that meets the ground under the still water is the sea's and shaded as the water beside it; the other way round, where the
surface is raised, a ray from over the water that meets ground above the water under the raise is the swash's (its wet sand), and
the sea's last faded units there lie over the wet sand, not the dry. **Observed** (Bark's
beaches, low views, the sea at 1 and 10 times its height): no lip or hovering sheet at the waterline. **Observed** (M6, Metal, a gently
sloping beach seen low, paused, the pixels drawn by their kind): with those pixels left the sea's, they had no water to show, so a strip
of dry sand lay between the water and the wet band, which then read as a thin line of water on the dry sand, coming and going with the
waves; with them the swash's, the wet sand runs down to the water (the same moments, 1 and 10 times the sea). Wet sand blends over
the full-size scene, not the half-size copy. SSAO fades under the water plane the same way ([post](render-post.md) "SSAO").
The refracted colour is read depth-aware (`sceneUnder`): the half-size copy's four texels are weighed by how near the depths they average are to the pixel's own, and the surface's bend is dropped where it would cross a silhouette (3 to 10 % of depth). Plain filtering gave a leg or a blade in the water some of the bright floor beside it under its own thin water: a light rim along its edge (**Observed**, swimmers in the Flats Lagoon).
The depth copy is gated like the refraction: Meitou only with refraction on (`WaterRenderer.Refraction`, which no game option turns off; off pays neither),
Faithful only while the nearest water is nearer than 4000 units; with reflections off the nearest water is unknown, so it then runs
whether or not water is in view. **Observed** (2560x1440, DLSS, RTX 4090, Shark): about 0.03 ms with Meitou water (its
pass restart was there), 0.05 ms with Faithful (a pass restart plus a full-size depth copy).

## Contact foam, wakes and ripples

Meitou look, not in the game; the `contactfoam` switch (Tab "Water contact foam, wakes and ripples"), off at the Potato and Low quality tiers and on from Medium, on both backends (Metal: the same programs and ripple kernel, the depth from `CaptureScene`; **Observed** at
the pond: the foam band at a wading character's waterline as on Vulkan). A second Meitou program pair
(`WATER_CONTACT`, made on first use), so off the water has none of it. Contact foam and the field's foam reach 1200 units, fading over the last 400, and join the foam
`amount`, so they take the lace, light and colour of the water's other foam.

- **Contact**: `sceneThickness` under a band of 1.5 to 4 units (wandering with the foam's noise), where the ray's end stands 2.5 to 4.5 units or more above the terrain under it:
  rocks, posts, walls and legs; the shore keeps its own foam. Measured against the terrain under the surface's point instead, a beach seen
  through the raised surface near the shore stood in the water and drew a pale band of foam along it. Needs the scene depth: with refraction off (`WaterRenderer.Refraction`) the switch asks for the copy itself within its reach. The last 2 units'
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

## Laid foam

Meitou look, not in the game: foam a mod lays on the water (`ModContext.LayWaterFoam`, [modding](modding.md#water-surface)), for what its moving
bodies churn up. `WakeField`, made at the first stamp, so without such a mod nothing of it exists and the water's shader skips it on a zero
in its constants (`wakeShape.w`).

- **Field**: a 1024² window of 2-unit texels round the camera's target, world-anchored and toroidal as the ripples' (snap 64 texels; what the
  window gains is wiped, all of it after a jump). A stamp is a capsule (two points, a radius, a strength 0 to 1), soft over the outer half of
  its radius (at least 3 units); a texel keeps the larger of its value and the stamp's. At most 64 stamps a frame.
- **Fading costs nothing**: a texel holds its foam times e^(t / 8 s), t the waves' clock since an epoch, so the foam of now is that value
  times e^(-t / 8 s), one factor for the whole field, in the water's constants. A frame runs one small compute dispatch per stamp, over the
  stamp's box only; a pass over the whole field runs only when the window moves, and every 48 s of stamping to bring the values back to a new
  epoch (they are written out as half floats). 80 s without a stamp empties the field. The clock stands while paused.
- **Shading**: read at the surface point's displaced place (so the foam lies under the body that laid it), it joins the churned foam's
  `amount` (as thick on dark water as on clear) and so takes the lace, light and colour of the water's other foam: under 0.5 it is lace,
  which a fading trail turns into by itself. It fades over the window's last 60 units and where a pixel covers 3 to 8 texels (no mips).
- **Observed** (M6, Metal, a mod's 1.8 m wide body at 8 m/s through a 12.3 m/s sea east of Bark, a stamp of 0.7 behind it each frame):
  churned foam at its end, lace behind, gone within about 25 m. Not run on Vulkan.

## Safe work skips

Surf branches only for surf/swash contribution. Zero ocean strength skips displacement/slope
reads with explicit fragment gradients. Caustics skip beyond2500, at depth<=1.5 or sun below
horizon; bubble reads skip beyond600. Reuse depth/shore reads when compatible.
`shoreAt` reads the shore field's four neighbours (the directions to the shore and of the swell) only where the shore is exposed (`open` over 0):
only the surf reads them. The run-up's and the wet sand's noise is read only on the swash or under the vertices' lift, the only places their levels
count. **Observed** (M6, Metal, 1080p High, a new game, frame ms, each against the same build without it): the neighbours sea 19.0 -> 19.0, coast 18.8
-> 18.7, a lake 13.8 -> 13.4; the noise 19.0 -> 18.8, 18.8 -> 18.7, 13.8 -> 13.7.
Water that lets under a thousandth of the floor's light through skips the refracted scene's lookups (two depth reads, the four depth
gathers and four colour reads of the depth-weighted filter, the caustics). **Observed** (an M6, Metal, 1080p, High, a new game, the sea
off Bark, 60 s): GPU water stage 5.55 to 4.90 ms, frame 15.30 to 15.10 ms; with the copy taken but not read (colour only, depth only or
neither) the frame was 14.13 to 14.19 ms, so the scene copy and its pass restart cost nothing measurable there and the refracted
lookups about 1.1 ms. The sea, coast and lake stills matched the ones from before.
Refraction copy omitted when the nearest water (or the near plane) is >=max(1.5*clamped clarity distance,10000):
transmission is zero and swash faded. Higher clarity restores the copy. Do not infer absence
from terrain/reflection visibility. `WaterRenderer.Lean` (on; only the model viewer's `--ab water-lean` turns it off) isolates
shader/copy skips; geometry quality is independent. A scene with no nearby water can skip water work, with conservative bounds.

Grid in view (`WaterRenderer.DrawGrid`, switch `RingsInView`): the indices run band by band from the farthest in (`PolarGrid`), and in each band a slice's
run (joined with its neighbour's where they follow one another) draws the rings between the nearest and the farthest ground distance at which the picture's rays (5 % wider) cross the slab the
surface stays in (water level ± the reach, `GridReach`: twice the sum of the shown ocean's significant height (`WindWaveMaps.SignificantHeight`:
4 √ of the heights' variance summed over the cascades' tiles, measured on the CPU after each spectrum change, raised by `OffshoreGrowth`) times the choppiness, the breakers' largest hump (3.65 × `Shore.W`: 1.92 the largest
wave size, 1.9 the build-up; or the run-up, 1.92 × `Shore.Y`) and the ripples' clamp (4); at most 200, the fixed reach it replaced). The steepest ray
gives the nearest distance, the flattest the farthest (no cut when it does not go down). Sideways, a slice outside the rays' directions round the
eye by an angle g is drawn only out to the reach / sin g (the reach past a quarter turn), where the surface's sideways reach can bring it in. With
the eye within the reach above the level a crest can rise to it: no nearest distance, the slices and the farthest distance still cut. The whole grid
with the eye at or under the level. **Observed** (M6, Metal, 1080p High, a new game, the open sea east of Bark at pitch 12° and zoom 120, the eye 30
units over the level, the reach 52.5): 65 % of the indices against all of them, frame 19.0 -> 18.6 ms; three paused views (sea, coast, a lake) within
the noise floor of two launches of one build. **Verified** (M6, Metal, Bark, paused,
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

**Residency** (`WaterRenderer.UpdateResidency`): the water maps, biome scum arrays, polar grid buffers, the waves' buffers and arrays and the shore field
(`WindWaveMaps.ReleaseGpu`, `ShoreField.ReleaseGpu`) are made on the first frame that wants water (in view, the eye underwater, or reflections
off so it can't be told) and released after 60 s without (`WaterIdleMs`); pipelines and CPU sources stay. Remade wind waves step at once, paused or not,
before the shaders read them, and their foam starts from none. **Observed** (M6, Metal, the open sea east of Bark, 75 s over an inland town, then back):
the sea's first frame back shows waves, no garbage. Water first seen beyond
`WaveFadeEnd` (5500 units, no wave displacement there) draws the flat quad while the polar grid is built off the render thread. **Observed**
(RTX 4090, 2560x1440): no water memory at The Hub, Sho-Battai and Squin, 189 MB at Shark.

## Register pressure

The Meitou water's fragment program runs at the register ceiling of Apple GPUs (252 registers and 512 bytes spilled in an Xcode capture at High), so a
heavy lookup costs by how many of the program's own values are alive around it, not only by its own work. The order in `main` follows that, with the
same values and operations: the haze's medium lookup (`atmoHazeVolume`) runs first and is handed to `atmoApplyHaze` at the end (`given`); the foam,
the breaker's lip and trough, the edge fade and the wet sand are worked out right after the normal, so the shore's and the foam's inputs are dead
before the sun shadow and the reflected sky; their colours are applied where they were. **Observed** (M6, Metal, 1080p, a new game, the
sweep's sea, coast and lake views, against the haze at the end and the foam after the colour): at High the frame 19.06 to 16.53 ms at sea, 18.83 to
17.20 on the coast, 13.74 to 12.67 at the lake (water stage 9.09 to 6.67, 7.82 to 6.21, 5.67 to 4.58), the foam's move alone 1.15, 0.76 and
0.48 ms of it; in one run switching Medium, Ultra and Low: Medium 15.42 to 12.98 at sea, 10.86 to 9.69 at the lake, Ultra 30.37 to 27.82
and 23.12 to 21.91, Low (the flat water) unchanged. Paused frames (the same tick)
of the three views differ by no more pixels than two runs of one build do. **Observed**, the same views at High: with the haze first and the foam
after the colour, the sun shadow after the reflected sky was 0.5 to 1.0 ms slower at sea, the reflected sky before the shadow and the glint about
0.9, the haze's and the sky's medium lookups through one call site (a loop) 0.3 to 0.7; with the order above, the shadow right after the discard
0.8 (sea) and the foam's lighting next to the shadow 0.2 to 0.4 ms slower; the normal map's samples after the foam, the sky after the refraction
and the water depths before the shadow within 0.15 ms.

## Verification and limitations

**Verified** MeitouWaterTests.Refraction_slice_keeps_transparent_floor_and_shore_runup checks
near water, high-clarity far water, short-clarity shore and the15000 default boundary. Grid tests
check both topology/winding. **Observed** close-shore screenshots show256/128 differences;
a still does not establish moving-wave quality. GPU savings on a shared card remain uncertain.
Use a fixed water clock, wind, clarity, resolution/upscaler and texture quality for comparisons.
**Unknown:** incomplete river and scum interactions, and behaviour over all winds/biomes. A
shutdown VkImageView leak was observed in validation;
zero rendering-time errors alone does not establish clean destruction.
