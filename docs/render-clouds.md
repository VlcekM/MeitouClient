# Volumetric clouds

Meitou `clouds`: `VolumetricClouds`, `VolumetricCloudShaders`, `VolumetricCloudRenderer`,
`SkyClouds`. Faithful retains [original planar clouds](formats/clouds.md);
`cloudshadows` is independent. Direct sky callers without a volume use the lit-layer fallback.

## Density and light

Slab base `Cloud height (Meitou)` slider (4000..40000, default 12000; `SkyRenderer.CloudHeight`, shader `uCloudSlab`), fixed 7000 thick;
changing it restarts the histories; shadows project to the same base.
**Verified tests:** slab12000..19000, intersections below/inside/above/parallel, distance cap;
periodic64³ noise packed8x8 padded66² slices, negative coordinates and borders. R shape/G erosion/
B weather noise; two atlas reads interpolate slices. The weather is only read at height 0.37: that slice is a ninth tile row (atlas 528x594,
`VolumetricClouds.WriteWeather`), its value split over R (whole 255ths) and G (the remainder), so one bilinear read gives what the two
slice reads gave (**Observed**: both lookups computed on the CPU at 2 M points differ by at most 6.2e-6). Weather density/sky colour/wind/transitions
are original inputs; engine coverage differs (overcast above0.75). Wind shift period120000,
frequencies divide it; wrapping cannot jump density, pause freezes motion.
No cover skips the shape, a height profile under the threshold skips it too (the shape is at most 1) and no body skips the erosion: the
same density with fewer reads. Over the last 0.08 of cover the shape's threshold rises by up to 0.2 (0.83 at none, above 99.9 % of
the shape). A cutoff at cover 0.01 let high shape values make a body just above it and cut it there, a straight edge along the
weather's slowly varying contour (**Observed**, the title scene; reproduced by a CPU port of the march).

Half resolution;96 samples (integrated64), step<=500, transmission early-out<1%, slab-distance
cap500000. Shallow rays only integrate first48000/32000 units. Beer-Lambert extinction,
four key-light samples, forward/back lobes and approximate multiple scattering. Sun/planet key
and sky ambient feed HDR; source ceiling8, haze scale65000. Premultiplied colour/opacity composites
over atmosphere/stars/planets before weather fog on sky pixels, and a depth-tested pass (`PostProcessShaders.CloudComposite`,
both Vulkan and Metal, run before light shafts and placed fog volumes) composites the in-front optical fraction of the slab over
opaque geometry that pierces or rises above it (such as `Ashland_Skylink.mesh`, which reaches world Y ~81,640 above the 12,000..19,000
slab) using the same `atmoCloudHorizon` + `atmoSkyVolume` transform so cloud pixels match adjacent sky without a seam.

## Temporal, fog and shadows

Independent main/reflection histories reproject opacity-weighted distance and wind;3x3 clips
history. Reset on coverage/camera/light/ambient/size/continuity changes. Mirrored-eye preparation
is required for reflection. Reprojection approximates a volume, not motion at every depth.
Upscaler motion: the velocity pass gives sky pixels the far plane's motion (the turn alone); a sky pixel with a cloud within about 4
render pixels (`UpscaleShaders.CloudMotion`, 3x3 taps two cloud texels apart) takes the cloud's motion: the opacity-weighted point's parallax
through the scene's reprojection (the distance re-encoded with `depthOf`) plus the wind's shift, weighted by the strongest opacity (full from 0.03), after the history resolve (Vulkan
chain only). Weighting by the pixel's own opacity left thin edges and pixels a cloud had just left with the sky's motion, so DLSS fetched
last frame's cloud in place: rows of streaks behind drifting edges with the camera still (DLSS only; TAA clamps its history). With the
neighbourhood the streaks fall to TAA's level (**Observed**, the live title scene, 2560x1440, DLSS, a streak count over sky blocks).
Round the sun (the velocity pass's sun term) only the pixel's own opacity counts, so the sun keeps its motion; stars and planets
within the reach move with the cloud.
Fog-hidden rays can skip marching; full-sky skip requires every direction conservatively hidden.
The reflection skips them too (`uFogSkip.w`): its fog pass lays the placed volumes along the reflected ray from the water plane, so the
test starts there. **Observed** (2026-12-17, M6, Metal, `shark-flyby` High full screen, a swamp town under placed fog): the mirrored march
1.9/1.5/0.9 -> 0.4/0.3/0.3 ms GPU in the benchmark's three moving segments, 52.8 -> 55.1 frames a second; six paused views there with the
skip on, off and on differ no more between on and off than between the two on (0.08-0.09 % of pixels over 3 %).
Clock rewind/weather changes must refresh sky/fog histories and not retain stale colour.

Cloud shadows:512² map over320000 units, texel-snapped, integrates density toward real sun.
World receivers project to cloud base and sample transmission. Coarse integration omits erosion;
outside map uses overcast approximation; above-base points/night receive no shadow. Strength
scales by the eye's distance outside the nearest placed fog block /2000 (0 inside; largest
plane distance, spheres/beams ignored; Meitou `cloudfog` switch), else the swamp/Deadlands get too dark. Prepare
map before world/reflection shading. GI hits and shaft samples read this map only with `gihybrid`'s `clouds` part
([GI](render-gi.md) "Hybrid GI"; `AtmosphereShaders.CloudShadow`, the same function).

Row order: the march image, the history and the shadow map are looked up by clip position (`vNdc * 0.5 + 0.5`, the history's reprojection) and by world
position (`(hit - origin) / span`), so their rows must run with `vUv`. Vulkan's targets do (row 0 at NDC -1); Metal's row 0 is NDC +1, so on Metal the
three passes draw with `PostProcessShaders.VertexRowsDown` (clip y negated, `vUv` unchanged). **Observed** (owner, in play on Metal: the clouds look right
with it): without it the shadow map was mirrored in z about the eye, and the history resolve paired each pixel's ray with the distance of the mirrored one
(by code reading; the cloud shadows and the history's ghosting were not compared separately).

## Limits and verification

Over-geometry cloud compositing (`PostProcessShaders.CloudComposite`) splits the resolved slab opacity by the depth fraction along
`[tEnter, tExit]` rather than re-marching per pixel depth. Short shallow
march interval can omit distant clouds. Fog/haze/overcast tuning is Meitou appearance, not proven
original parity. Test horizon, sunset/night, rainy colour, clock/region cuts, reflection and
above-cloud views; compare temporal baseline noise. [Weather](formats/weather.md), [bench](bench.md).

## High clouds

Meitou `highclouds` ("High Altitude Clouds"; optional, off; `HighClouds`): an altocumulus
layer 10 km up and a cirrus layer 26 km up, drawn in the sky pass after the stars and planets and before the game's cloud layer or the
volume, so the clouds below cover them. Metal draws it through the same sky pass; its switch and sliders are in the Metal
settings too.
Puddle reflections (`CloudLayerShaders.Reflected`) do not show it.
`Altocumulus amount` slider (0..100, step 5, default 50; `HighClouds.Amount`, `uHighClouds.y`): 0 is clear, 25 and below fades
the layer out, 50 is the tuned look, and from 60 up the weather patches even out until 100 is a solid overcast sheet.
`Altocumulus density` slider (0..100, step 5, default 100; `HighClouds.Density`, `uHighClouds.x`): scales the altocumulus's opacity,
0 invisible (not drawn), 100 the full look.
`Cirrus amount` and `density` sliders (0..100, step 5, defaults 50 and 50; `HighClouds.CirrusAmount` and
`CirrusDensity`, `uHighClouds.w` and `.z`): the same for the cirrus; the amount is the share of cells with a wisp, none at 0, 60 % at 50,
every cell at 100. The other tuning values are constants.

- Geometry: the layer is a shell round a 6371 km Earth (`hcShellDist`), so it bends down to a horizon about 360 km away; 1 pattern unit
  is 8 km, stretched 1/0.6 along a fixed wind axis.
- Pattern: the "2D Clouds" Shadertoy's ([notices](../THIRD_PARTY_NOTICES.md)): simplex-noise octave sums (ridges, body, two detail sums)
  warped by an fbm, moved by the layer's clock (`uHighCloudSeconds`: 0.1 s per second of the clouds' frame clock, so it follows the game
  speed and a pause freezes it).
  The clock restarts every 3600 s, 10 hours at 1x (sent modulo 3600, so float precision holds in long sessions); over its last 120 s the layer
  crossfades from the old pattern to the restarted one.
  Octaves finer than the pixel footprint fade out (no horizon speckle). Two slow noises make 10-25 km weather patches, thick or clear.
- Shape: a wide opacity ramp (soft edges), the thin outer part eroded by the ridged detail; towards the horizon a 1 km fake thickness
  (the tops' and bases' outlines offset by parallax) lights the upper edges and shades the lower ones.
- Light: the cloud pass's key and ambient (`uCloudKey`, `uCloudAmbient`; the sun's light when the key is zero) through an ice-like forward
  phase, faint rims on thin edges, slightly darker cores, a bright silver lining near the sun, and shaded parts tinted by the open
  sky. Around sunset each point takes the
  sunlight at its own height, reddened by the air the ray grazes. Far clouds fade into the sky over 150 km.
- Night: no haze fade and the thin parts filled in, so the clouds hide the stars and planets; thin parts about the open sky's brightness,
  thick cores 65 % of it, plus the planet's light, at 1.2x.
- Cirrus: behind the main layer, a 26 km layer of soft wisps from `assets/high-cirrus.png` (two shapes in R and G; `uHighCirrus`): at the
  default amount one wisp in 60 % of 21 x 7 km cells (stretched along an upper wind veered 0.32 rad), sized, tilted and
  timed by the cell's hash, each forming and dissolving over minutes; opacity 0.19, faded over 250 km, drifting at half the main layer's
  apparent speed, lit with the sunset light of ~23 km. The main layer takes its colour from the sky without the cirrus, so the cirrus
  does not show through it. The switch turns both layers on; each has its own sliders.
- Cost (by code count, not measured on a GPU): 45 simplex-noise calls and up to 9 texture reads per sky pixel above the horizon, twice
  that during the 20-minute crossfade every 10 hours at 1x; none below the horizon or with the switch off.
