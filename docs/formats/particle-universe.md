# ParticleUniverse

Original93 script/material survey, plugin dynamic-attribute/particle constructors and shaders.
Grammar/attribute/material tables and binary scopes retained. Runtime: ParticleSimulation,
ParticleRenderer/WeatherGroups; [weather](weather.md) owns effect grouping/strength/wind.

## Grammar and attributes

**Verified** line-based // comments; system/technique/renderer/emitter/affector/observer/handler
blocks, optional technique/emitter names, property values and nested dynamic attributes.
No quoted/import/variable syntax observed in shipped scripts. Random attributes sample on use;
life-fraction versus system-age input depends on the consumer. Emitter velocity/lifetime/dimensions
use system age times scale_time; Scale uses life fraction unless since_start_system.
**Verified plugin** `createParticleSystemTemplate`: a system name defined again replaces the earlier
template (logged "already exists; old template deleted"); scripts come from every registered location,
mods included ([overview](overview.md#resource-lookup-and-mod-overrides)).

**Verified plugin** control points sort byX. Linear extrapolates first segment below firstX,
holds lastY beyond last. Spline uses u=min(x/(lastX-firstX),1), WITHOUT subtracting firstX;
even parameter spacing, Hermite/Catmull-Rom y tangents, not interpolation at control-point X.
**Verified plugin** (`DynamicAttributeOscillate::getValue`, disassembly): `base + amplitude * sin(frequency * x * 2pi + phase)`, the phase
in radians outside the 2pi factor (`Ogre::Math::TWO_PI`, `Math::Sin`); `square` takes `Math::Sign` of that sine. So the whole-number
phases the scripts use are not whole turns: Fly-particle's Vortex `rotation_speed` (frequency 0, phase 1, base 1, amplitude -3) is a
constant -1.52, and FlameStarter's `duration` (phase 10) starts at -8.9. `PuDynamic.Evaluate`.
all_particle_dimensions takes precedence; xyz_scale excludes per-axis rates. Default visual
quota500 is Verified from constructor, not inferred from current ash density.

## Simulation and rendering

CPU emission/ages/forces/curves/size/rotation/colour/observers mirror decoded inputs; unsupported
plugin behaviour remains a limit.
**Verified plugin** (`ParticleEmitter::_calculateRequestedParticles`, `_notifyStart`, decompile): an emitter with `force_emission true`
throws the value of its `emission_rate` as a particle count once, at its first step after the system starts, then nothing (a
`duration` or `repeat_delay` that enables it again does not repeat the burst; the quota still caps it). Used by Dustkick01, WadingFoam,
kenshi_sparks and the lightning beams; `ParticleSimulation.Requested` does this.
**Verified plugin** (`ParticleEmitter::_calculateRequestedParticles`, `_initTimeBased`, `setEnabled`, `ParticleTechnique::_emitParticles`,
`_executeEmitParticles`, disassembly), the time-driven emitter: the rate is read at the system's age; `remainder += rate * dt` in single
precision, the request is the remainder truncated towards zero and cut to its low 16 bits as an unsigned number, and that number is taken
off the remainder. A negative rate (the FlameStarter flames' `14 + 30 sin`, the Sinner pot's sparks' `7 + 70 sin`) therefore asks for 65535
particles each time the remainder passes a whole number downwards, which the quota caps: such an emitter does not rest while its rate is
negative. `duration` and `repeat_delay` are read at the system's age when the emitter is switched on or off; the duration is taken off
every enabled step after the request, and at 0 or below the emitter is switched off before the technique emits, so that step's request is
lost and an emitter enabled with a duration of 0 or less emits nothing until the delay enables it with a positive one. Nothing resets the
remainder on a switch. `ParticleSimulation.Emit`, `Requested`, `Whole`, `Working` and `Expired` follow this.
**Observed** (the original through the harness: Stack at 23:40, the Holy Sinner Torch and the Holy Street Torch beside the statue, camera
target -56038, 1055, -13251 from -56214, 1159, -13188; eight screenshots in a row, against Meitou at the same camera): the flames have the
same place and size in both; the street torch's tall flame is in four consecutive frames and in none of the other four, the pot's largest
flames in the same four, as one `duration` shared by the three flame techniques gives; sparks rise in a column over the pot (kept through
the upscalers: [render-post](../render-post.md), "Streaks").
**Observed** (the original through the harness: the Campfire of the camp at (-44036, -23221), system `kenshi_fire1_small`, camera yaw -71,
pitch 29, 14 units away at 12:20 and 26 units away at 01:47, ten screenshots, against Meitou at the same camera): the flame is a narrow
column over the logs' crossing, about 0.15 of the logs' span wide and 0.55 high in a night frame (Meitou 0.155 and 0.52), a few sparks drift up, no
smoke (the third technique is `enabled false`). The sprites are tested against the scene's depth and cut hard: the log end that stands in
the flame shows through it with the whole flame added over it, never as a patch of its own
([Meitou's soft fade leaves fire out](../render-post.md#fog)).
Billboards/material alpha/additive/cutout/depth and weather
wrapping differ from opaque world shading. Original particles are not fogged like opaque meshes.
A material whose fragment program defines `CLIP_INTERIOR` is cut inside open buildings (**Verified**, installed `basic.hlsl`;
[interior cut](../render-interior-cut.md)).
A material whose vertex program defines `AMBIENT` (`Basic_Coloured_Ambient_VP`: the rain, `Kenshi_rain_basic`) scales its colour by
`clamp(5 sunDirection.y + 0.2, 0.1, 1)`, `sunDirection` being SharedSkyParams' light direction, whose height the game sets to 0 (then
normalises) while the sun is below the horizon (**Verified**, installed `basic.hlsl`; `FUN_14066f190` sets `sunDirectionReal` first, then
the clamped `sunDirection`): at night the factor is 0.2, not the 0.1 the real sun would give (#1591).
CAMERA effects use one unit, camera-ahead cube and respawn/wrap geometry; GLOBAL sphere and
GLOBAL_POINT rings are different. Coordinate basis and previous camera movement must match wraps.

Meitou pools simulations/content and warms new weather groups on workers. Region swaps debounce2s;
in-region weather changes warm without that wait. Publish prepared groups between frames;
old particles can remain while new content loads. Missing textures fall back to white, not proof
of original appearance. Reduced-resolution particles use depth-aware composition and spare detailed textures; density
changes emission/population. [Post](../render-post.md), [weather](weather.md).
The draws are recorded far to near in their order (blending needs it); a draw records only the state, uniforms and textures that differ from
the previous one's, and reaches its instance rows by first instance from one vertex-buffer binding of the frame's constants.
Particles nearer than the main camera's near plane (`Camera.Near`) are partitioned to a depth-unchecked close pass using the close projection
(`min(0.5, nearPlane * 0.5)`). `ParticleRenderer.FilterAndPartitionClose` drops instances behind that close near plane (accounting for
oriented/tracer/ribbon extent), `ParticleRenderer.Vertex` guards `length(world) > 1e-4` against zero-length `normalize(world)`, and
`ParticleRenderer.Fragment` guards `1.0 / max(gl_FragCoord.w, 1e-5)` without `isnan`/`isinf` (preserving Metal fast-math). The close pass is
enabled on both Vulkan and Metal (`MEITOU_METAL_CLOSE_PARTICLES=0` disables it on Metal; **Verified** on Apple M1 Pro under `MTL_DEBUG_LAYER=1`
and Release).

### Grammar (Verified)

| Dynamic attribute | Block | Uses |
|---|---|---|
| `dyn_random` | `min`, `max` | 745 |
| `dyn_curved_linear` | `control_point x y` (repeated) | 146 |
| `dyn_curved_spline` | `control_point x y` (repeated) | 73 |
| `dyn_oscillate` | `oscillate_type` (`sine`, `square`), `oscillate_frequency`, `oscillate_phase`, `oscillate_base`, `oscillate_amplitude` | 29 |

### Grammar (Verified) — layout/example

```
system <name>                      // top level; <name> is one word
{
    <property> <value>...
    technique <name?>              // the name may be missing
    {
        renderer Billboard { ... } // type, then a block
        emitter Box <name?> { ... }
        affector Colour <name?> { ... }
        observer OnPosition { handler DoExpire { } ... position_y less_than -5.85 }
    }
}
```

### Survey of the 93 scripts (Verified: `meitou-tools particles`)

| Part | Types and counts |
|---|---|
| Renderer | Billboard 199, Sphere 1 |
| Billboard type | `point` 179 (the default), `oriented_self` 10, `oriented_shape` 4, `oriented_common` 3, `perpendicular_common` 3 |
| Billboard origin | `center` 160 (default), `bottom_center` 31, `center_left` 6, `top_center` 2 |
| Rotation type | `texcoord` 153 (default), `vertex` 46; `sorting true` on 13 |
| Emitter | Circle 60, Point 59, Box 53, SphereSurface 49, Line 6, Slave 1 |
| Affector | Colour 194, Scale 149, TextureRotator 109, Vortex 53, LinearForce 45, Randomiser 36, Gravity 14, SineForce 9, FlockCentering 8, ForceField 7, Jet 6, Align 5, GeometryRotator 3, ScaleVelocity 1 |
| Observer | OnPosition 5, OnTime 3, OnEmission 1, OnClear 1 |
| Event handler | DoPlacementParticle 10, DoExpire 5, DoStopSystem 1 |
| `emits` (an emitter that makes other things) | `technique_particle` 1, `emitter_particle` 1 |

### What a weather gives (Verified: `meitou-tools particles effects`, merged base records)

| Weather | Camera effects → system (extent) |
|---|---|
| `Heavy_Rain`, `Kenshi_Wet_Forest`, `misty rain`, ... | `Kenshi_Heavy_Rain` (CAMERA_RAIN) → `Kenshi_Heavy_Rain` (120; colour white; sky multiplier 0.6) |
| `Kenshi_red_rain` | `Kenshi_red_Rain` → `Kenshi_Heavy_Rain_red` (120; colour `F56568`; 0.25) |
| `Kenshi_black_rain AND ground steam vents` | `Kenshi_black_rain` → `Kenshi_black_rain` (320; colour `9A6B65`; 0.2) |
| `light rain`, `swamp rain no wind` | `rain_light` → `kenshi_rain1` (150; sky multiplier 0) |
| `Kenshi_Ash-Flakes` | `Kenshi_Ash-Flakes_Light` (CAMERA) → `Ash-Flakes_Light` (120; wind affected; 0.25); `poison gas [White]` (WANDERING_GAS, 70) → `Poison_Gas_White` (extent 580, wind affected): not yet |
| `Kenshi_Ash-Flakes_BLACK_and_Rising Steam` | `Kenshi_Ash-Flakes_BLACK` (CAMERA) → `Ash_Flakez_Black` (100); `Kenshi_Rising_Steam` (POINT) |

### Affectors with a plugin rule (Verified: `Plugin_ParticleUniverse_x64.dll` 1.4, decompile of the `_affect`, `_preProcessParticles`, `ParticleTechnique::_processMotion` and constructors)

- **Wind.** A wind-affected effect does not add the wind to live particles. The weather rewrites emitter direction and `Wind` linear forces when it pushes the wind ([weather](weather.md#wind-on-effects)).
- **Direction and scale velocity.** A particle's `direction` holds the emitted velocity unscaled. The motion step moves it by `scale_velocity x direction x dt` (`_processMotion`); the affectors below add to the direction. Meitou stores the moved velocity (emission already x `scale_velocity`), so a direction change takes the factor too.
- **Gravity**: with `d` the vector from the particle to the affector's place (position x system scale), the direction gains `d x (scale_velocity x gravity x particle mass x mass_affector / |d|^2) x dt`, nothing at `d` = 0. The particle mass is the emitter's `mass` (default 1), `mass_affector` defaults to 1. The pull as a velocity is `scale_velocity^2 x gravity x mass x mass_affector / |d|` a second: bounded orbits (the fly system's flies stay within a few units: median 6, 90th percentile 17 of a corpse, probe of `Fly-particle` over 10 s).
- **Randomiser**: an update with the time since the last kick above `time_step` (every update at 0) adds, per particle, a uniform value of up to `max_deviation` per axis to the DIRECTION (`random_direction`, default true; no script sets it), not scaled by anything but the scale velocity. With `random_direction` false the position moves by it x the system scale instead. One kick per update, so the walk depends on the update rate; Meitou keeps the variance of a 60 Hz run (engine choice: x sqrt(dt x 60)).
- **TextureRotator** - **Verified** against the constructor, `_initParticleForEmission` and `_affect` in `Plugin_ParticleUniverse_x64.dll`.
  Rotation starts in radians at system age (default 0) and wraps at Ogre's `TWO_PI`. Speed is radians per second (default 10),
  sampled at particle life fraction on emission and again each update unless `use_own_rotation` keeps the initial sample.
- **Vortex**: once per update the angle is `rotation_speed` (radians a second, read at the system's age, a `dyn_random` drawn anew each update) x dt about `rotation_axis`; every particle's place about the affector's position, and its velocity, turn by it. **Verified** (`Plugin_ParticleUniverse_x64.dll` `VortexAffector::setRotationVector` / `_preProcessParticles` + `OgreMain_x64.dll` `Quaternion::FromAngleAxis` / `operator*(Vector3)`): neither stores nor normalises `rotation_axis`, so `q.xyz = sin(angle/2) * axis` and `q * v` rotates at an effective angular rate scaled by `|axis|` (`Permanent-dust-storm` and `DesertCloudStorm` set `rotation_axis 0 0.004 0` with `rotation_speed` up to `2.99`, giving ~`0.012 rad/s` instead of `2.99 rad/s`). `ParticleSimulation.AffectVortex` multiplies `omega` by `|axis|` on the unit axis so the rate matches while keeping rigid norm-preserving steps across catch-up intervals.

## Expression reference

- Curves: `range = last x − first x`; `u = min(x / range, 1)`
- Simulation as implemented: `size += value · dt · system scale`

## Evidence index

Evidence scopes below apply only to their named sources/checks.

- Files (Verified)
- Grammar (Verified)
- Curves (Verified: Plugin_ParticleUniverse_x64.dll `DynamicAttributeCurved::getValue` / `processControlPoints`, disassembly; OgreMain `SimpleSpline::interpolate`, `recalcTangents`)
- Oscillation and the time-driven emitter (Verified: Plugin_ParticleUniverse_x64.dll, the exports named above, disassembly)
- Survey of the 93 scripts (Verified: `meitou-tools particles`)
- Materials (Verified: `data/particles/materials`, `materials/forward/basic.program`, `basic.hlsl`)
- Affector rules (Verified: the plugin's Gravity, Randomiser, Vortex and the motion step, decompiled)
- Weather changes (`WeatherGroups`, Observed: a viewer choice)
- What a weather gives (Verified: `meitou-tools particles effects`, merged base records)

## Unknown

- The plugin's defaults other than the Verified quota500 (assumed: size100, box100, velocity100, rate10, life3); Circle (ring or disc), the SineForce rules; `oriented_shape`; mass.
