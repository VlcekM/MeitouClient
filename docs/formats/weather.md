# Weather

Research for Kenshi 1.0.68; record/schema values and binary functions are scoped in the evidence
index. Record tables below retain the surveyed fields and base-game data. Meitou scheduler and
particle implementation: `WeatherWorld`, `WeatherScheduler`, `EffectGroups`, `ParticleSimulation`.
Rendering: [clouds](clouds.md), [particles](particle-universe.md), [fog](fogfeatures.md).

## Scheduling rules

**Verified (decompiled):** season/weather/wind scheduling uses game minutes/days. Frame clocks
are real dt, game-speed dt (0 paused), and game-speed dt with a 0.01 floor at zero speed for wetness/dust/haze.
Seasons sort by val0; length is rounded share/sum * days-per-year, last receives remainder,
share<1 uses equal division. Start/end/current season persist in saves; equal-order ties unknown.

Choose positive-weight weather inside its inclusive whole-hour window; the original reversed
window test (`hour<=start or hour>=end`) effectively accepts all hours when start>end. Base
windows are 7-22 and 5-23. Weighted pick uses rand()/32768; no candidate uses last fallback.
Duration is inclusive integer minutes val1..val2, cut at today's end-time for restricted weather, also when that is already past
(**Verified**, `FUN_1409dcf60`): one chosen in its window's last hour ends on the next update and is rolled again until another
eligible weather wins (in Venge's base season data, Venge's beams, 5-23, yield at 23:00 to `Desert-dust-swirls`). Meitou skips
past-cutoff weathers when another positive-weight weather is eligible, and otherwise ends such a pick at the next whole hour (engine choice: one change, not one a frame).
Strength is clamp(season random min/max * region random mult min/max,0,1). Effect strength reads
the minimum key twice, hence always minimum. Weather can follow itself.

**Verified** `WeatherTests.Areas_map_places_known_towns_in_their_regions`: decode areasmap TGA
into top-to-bottom rows; cell `(floor(x/4608)+32,floor(z/4608)+32)` reads `(4cx+2,4cz+2)` and
RGB packed `R<<16|G<<8|B`. All 71 colours match BIOME_GROUP indices; no offset/flip. Match by
StringId/colour, never name (two NONE records). **Observed:** whether original sampling chooses
exactly the centre on mixed border blocks. The camera's region lookup (`FUN_1408f56b0`, `FUN_1409e8f70`:64,72; **Verified**, constants read from the exe) reads the camera's centre, the point it looks at (`getCameraCenter`), so turning the camera never changes the weather; Meitou reads the same point (`WorldCamera.Centre`; the free camera's is its eye, and taking or leaving it is no teleport). It uses cell `(int)((coord + 147465) / 4608)` truncated toward zero and clamped to 0..63 per axis (off-map positions take the edge cell); 147465 = 32 x 4608 + 9, so its boundaries sit 9 units from the `floor(x/4608)+32` cells above. Meitou applies it to the camera lookup only (`WeatherAreas.CameraCellOf`); other lookups keep the town-verified cells. Seasonless regions use Default.
The spawn-spot finder also reads single pixels (a black one refuses the spot; `WeatherAreas.IsPainted`, [spot finder](../game/factions-squads-towns.md#off-screen-world)).

## Wind and camera transitions

**Verified (decompiled):** initial speed lerp(min,max,strength); normalized random ground direction.
A later weather (`FUN_1409dcf60`) targets its full speed and a heading of random[-pi,pi] at once, whatever the limit: a storm after calm
weather blows at its own speed within the interpolation (an original save an hour into one: 30 to 100).
Then every wind-update-time minutes (`FUN_1409dc0e0`), target speed moves limit/360 toward weather speed; heading adds
random[-pi,pi]*limit/360. Interpolate over rounded 5% of update time. Unsigned angleBetween
folds headings (**Observed** consequence). Foliage sway uses object wind factors, not weather.
**Verified** (`FUN_1409dc0e0`, six saves' BIOMES): the game's wind angle `a` gives direction `(cos a, 0, −sin a)` (rotation of +X about Y)
and is lerped linearly, not the short way round. Meitou's heading `h` gives `(cos h, sin h)` in (x, z), so a save's angle is −h; but Meitou
reads the unsigned angle back as `h` at a retarget, so its retargeted wind is the game's mirrored in z (open). Saved state per region:
[save.md BIOMES](save.md#biomes-type-28-quicksave-weather-per-region).

Camera region changes 500 units beyond current cell; squared displacement>8000 is teleport.
Fog samples four ±1300 corners, weights `1-min(1,distanceToCell²/1300²)`, combines duplicates
and normalizes. **Observed Meitou interpretation:** distance/colour average only fog-enabled
regions; enable weight averages all. Fog distance lerps wind min/max; equal wind endpoints use
fog-distance min after loader clamps. Fade duration is 2.5% of new weather duration.
Sky/cloud colour-density transition is 30 game-speed seconds; teleports snap. Drift=wind*speed.
Clock rewinds snap current fog/sky in Meitou rather than retaining a previous-weather fade; one under 10 game minutes (a replica's clock after a server stall) holds the weather instead.

## Surface effects

**Verified** binary/shaders: rain=rain-intensity*strength, rainAmount=saturate(rain/50).
Ripple normal weights 2,2,0.8, grazing/distance fade `saturate(2*viewDir.y-dist*0.0001)`.
Wetness rises 0.01/s to target; dries 0.005/s only for target zero; lower nonzero target holds.
Wet shaders combine waterline and weather; waterline edges 0.5 objects/foliage, 2 terrain.
Absorbance derives from gloss/metalness or biome layers; foliage 0.9, interiors weather wetness 0.
**Verified** `common/wet.hlsl::makeWet` (called unconditionally by `foliage.hlsl`, `terrainfp4.hlsl`, `objects.hlsl`, `character.hlsl` and `skin.hlsl`, even dry): albedo darkening
`min((1-1/(wet+0.7))*absorbance+0.2*underwater,0.4)/2` — unclamped below 0, so at `wet=0` dry matte albedo is multiplied by `1+0.2143*absorbance` (×1.193 on grass at 0.9); gloss lerp toward 0.5 by
`saturate(2*max(0,wet-0.15*absorbance)^(1+4*absorbance))` (excluding underwater).
Object absorbance=(1-gloss)*(1-metalness); terrain=1-albedo.a plus blended BIOMES
`absorbance 0..road`. **Verified** objects.hlsl/triplanar.hlsl dust blend:
`saturate((saturate((N.y-0.7+z)*4)-6*gloss+2.2-6*noise)*2+x-1)*min(1,8*x)`,
noise sampled at world.xz*0.002, x=current dust (inside: x*dust-inside), z=slope.
Blend toward biome ground colour; normal flattening is half that blend for objects only.

Dust approaches `dust*strength` at 0.017*target/s upward, 0.001/s downward; slope changes 0.1/s.
Interior factor uses dust-inside. DUST materials blend biome ground colour and flatten normals;
triplanar features omit normal flattening. Haze target=heat-haze*strength*saturate(6*sunY),
step<=dt/3; animation uses gameTime and freezes paused even while strength settles.
Weather audio events: Rain_Start/End, Wind_Start/Stop; Rain_Intensity and Intensity RTPCs.

## Effect lifecycle

**Verified (decompiled):** replace region effect groups on weather change. Place units in random
same-region cells' central 80%, ground height, up to ten altitude/slope tries (normal step12).
Life is min/max; max0 immortal. POINT/lightning/wandering respawn while below count (count0 unlimited).
GLOBAL creates one unit whatever the list's count says, as CAMERA does (**Verified (decompiled)**: the caller `FUN_1409dcaf0` hands the count to
`FUN_140103210`, whose GLOBAL branch calls the constructor `FUN_1401030c0` without it; that one starts its base with count 1). The unit follows the
camera's centre (the point it looks at, CameraClass `+0x58`; `FUN_140101dc0`) in xz at ground+100, sphere wrap radius from
emitter size (restored units use1000). Out-of-radius particles move 1.5d toward camera travel,
then random-reset if still >=sqrt(1.5)d. CAMERA groups create one unit regardless of count.
GLOBAL_POINT R defaults1000, around the same centre (`FUN_1401014f0`, `FUN_140104610`): ground rings within R and R..2R, bounded at3*count, stop beyond4R.
Emitter wind factor=clamp((speed-min)/(max-min),0,1) when `max wind span rate` is above 0 and the effect is wind-affected; otherwise the rate is unchanged ([Wind on effects](#wind-on-effects)).
Particle fade comes from affectors, fog volumes from effect fade/lifecycle.
`sky colour multiplier` m above 0 (**Verified (decompiled)**, `FUN_1404079c0`, affector `FUN_1404085b0`): every particle's colour is multiplied by
lerp(white, the sun colour, m), limited to 0..1; alpha stays. The sun colour is the sky's own, `sunColour` in [lighting](lighting.md).

**Observed Meitou choices:** warm groups off-thread; camera-centric effects (`CAMERA*`, `GLOBAL`, `GLOBAL_POINT`, `POINT_LIGHTING`) follow the camera region with a 2 s region-change debounce and a 2.5 s alpha cross-fade on swaps, while spatial effects (`POINT`, `WANDERING*`) run per nearby region (entered within 9216 units, kept out to 12000) in each region's own cells; weather changes within a region immediate; static map-feature units immortal. The free camera, which looks at no point, gives its eye as the centre. Missing particle images/materials
fall back to white. Fog-volume ground movement and effect lights are not fully implemented.
**Verified** plugin constructor default quota500; ash techniques total1550. Denser original ash
remains unexplained. Gameplay effects: [Effects on characters](#effects-on-characters); a rain collector's rain strength and a farm's rain water are the weather's `wetness`
([selected building](../game/ui-screens.md#selected-building), [farming](../game/buildings-production.md#farming)); generator wind: [rotating parts](../game/buildings-production.md#rotating-parts).

## Effects on characters

**Verified (decompiled)**, the character's weather update `FUN_1405cf790` (CharacterHuman vtable +0x288, called from the
character update `FUN_1405d00b0` with the character's dt, seconds of character time). Meitou (engine choice, `WeatherSystem.EveryTicks`)
calls it every 5th tick per character, on its slot's turn, with 5 ticks of time. Animals have none: the CharacterAnimal vtable (installed
by its constructor `FUN_1405c8150`) puts an empty function (`FUN_1405c7f60`) at +0x288, so weather never harms or slows an ANIMAL_CHARACTER
(Iron Spider, goat...), whatever its race lists (**Verified (disassembled)**, both vtables' slot). Each call, in order:

1. Clear the character's weather (animation holder `+0x198` kind, `+0x1a0` strength, `+0x190` overlay flag), the short status string
   (Character `+0x548` / medical `+0xf0`), and the medical dust state (Character `+0x5a0` = medical `+0x148` and `+0x14c`, zeroed as one qword;
   embedded medical starts at Character `+0x458`). Skip all while `DAT_142134690+0x2f0` is set; stop (also skipping step 5's smoke) when the
   position has no BIOME_GROUP.
2. Acid, unless the RACE `weather immunity` lists WA_ACID: water state 3 (swimming, `FUN_1405c7fd0`; a bed/cage gives 0, a carried
   body its carrier's) → acid water with dose dt x `acidic water`; else outdoors (location 0xb, not on a roof), not down
   (slot 6), not carried, special state 0 (no bed/cage) and boots section (9) present and empty → acid ground, dose dt x `acidic ground`.
3. Local effects: each listed (kind, strength) pair not immune: BURNING → fire, GAS → gas, with dose dt x strength; the list
   is then emptied. Other kinds in it (dust units) do nothing.
4. Region weather: needs the weather's `affect type` ≠ NONE, the character outdoors or on top (perception slot 60), not
   immune. Sets the holder to (kind, region strength s, overlay on). DUST: unless vfunc +0x358, dust update with s;
   the overlay (shield-eyes animation) plays only without protection and when the view does not point along the wind
   (dot ≤ 0). ACID: a ray down from 1000 above; a hit more than 10 over the feet on a building with `is shelter` protects;
   else acid rain with dose dt (s is **not** used). RAIN/BURNING/GAS weathers only set the holder.
5. Toggle the smoke EFFECT `55638-Newwworld.mod` on the character while acid rain hurt it. Dialogue events (`FUN_140684990`):
   61 acid feet, 62 acid rain, 63 acid water, 65 poison gas, 69 burning.

Damage writes the part fields directly, as `FUN_140644a70` (no wound, blood loss, wear or hit multiplier). "Blunt d" means flesh −=
d x `blunt permanent organ damage` (0 in the base game, so stun only), stun += the rest. A part *burns* unless it is a limb whose
limb state is not original (stump, prosthetic, crushed). P = protection, below.

| Effect | Function | Rule |
|---|---|---|
| acid water | `FUN_140646c80` | every burning part blunt dose x 0.25 |
| acid ground | `FUN_140647010` | none for `is robot`; each original leg with flesh > 50: blunt dose x 0.2 |
| acid rain | `FUN_1406472c0` | every burning part blunt 0.08 dt (1 − P) |
| fire | `FUN_140648460` | every burning part flesh −= 10 dose (1 − P) |
| gas | `FUN_140647e30` | dose x 4, x 0.5 unconscious (medical +0x161), x (1 − P); first torso part without side (part-map order) blunt |
| dust | `FUN_140648ef0` | medical +0x14c = s; if s > 0: flag +0x148 = 1, value = clamp(s − sP, 0, 1) |

Dust consumers: attack and martial-arts skill getters (`FUN_1408844c0`, `FUN_140884580`; the stats panel's "Weather penalty") subtract
(int)(10 dust); `FUN_1406439f0` multiplies the perception and friendly-fire stat rows by lerp(dust, 1, 0.5). Both `+0x148` and `+0x14c` are
zeroed at the start of every `FUN_1405cf790` call (`Character +0x5a0`, **Verified (decompiled)**), so the penalty clears as soon as the storm
ends or the character goes indoors or leaves the region. Sight and hearing read the holder: [perception](../game/perception.md) (sight x lerp(s(1 − P), 1, 0.4 dust / 0.75
other); noise x lerp(s, 1, 0.25 dust / 0.75 rain or acid)). The status-bar notices ("Acid!", "Feet Burning!", "Dust Storm ({1}
protection)"...) go to player characters only.

**Protection** P (`FUN_140887030` on equip, CharStats map +0x58; the medical functions sum the same worn list): the sum of ARMOUR
`weather protection amount` over the worn pieces whose `weather protection<N>` lists the kind, unclamped (`FUN_140886d10` returns 1
for an immune race). The numbered lists (`weather protection<N>`, RACE `weather immunity<N>`) are read up to the first missing key,
0 skipped (`FUN_140898e90`, `FUN_14042efa0`). **Verified** probe of the merged data: only DUST (1) and ACID (2) weathers have an affect
type (acid strength irrelevant, see above); affecting EFFECTs are dust, burning (beams, fire twister) and gas (WANDERING_GAS);
robots and skeletons are immune to 1-4, Hive/cannibals/goats to acid, fishmen to acid and gas.

**Undefined kinds** (**Verified (decompiled)**, the WEATHER and EFFECT readers `FUN_1409de7b0`, `FUN_1400fa0c0`): `affect type` is copied as
the raw integer, with no range check, as are the armour and race lists above. **Observed** from the steps above: a kind outside 1-5 sets the
holder (step 4, sight x lerp(s(1 − P), 1, 0.75), noise unchanged, corpses lose their flies) and is ignored in the local list (step 3); the item
tooltip's kind name (`FUN_140796480`) takes its fallback string (Meitou: "None"). Meitou keeps the number too (`WeatherAffecting` cast), so a code mod reads its own kind from
`World.Weather.At(..).Affect`, `IWeatherSource.Zones` and `CharacterCold.Weather` / `WeatherStrength` / `WeatherProtection`.

**Local units** (`EffectHandler` slot 7 `FUN_1401020e0`, every frame, or once after a delay for one-shot handlers `FUN_140102310`):
characters within radius R of the unit and outdoors (location 0xb) get (affect type, strength) put in their list (`FUN_1405cbcc0`:
a later unit of the same kind replaces the strength). R = `effect radius`, else 0.375 x the particle bounds' xz diagonal.
Strength (`FUN_140100cb0`): the unit's +0x48 inside R (its falloff to 2R is unreachable, the query radius being R).

**Meitou** (`WeatherSystem`, `MedicalState.Weather.cs`, host `WeatherFeed`): runs every tick in the slow-world phase;
the host gives the scheduler's region at each place (the schedule, not a viewer-forced weather) and the live affecting units of the
particle groups. Engine choices: a race with `no shoes` has no boots slot; "down" is incapacitated or carried; units without
`effect radius` are left out; unit strength is `effect strength min`; dead characters are skipped. Not modelled: the
overlay animation, the smoke effect, the vfunc +0x358 and +0x2f0 gates.

**Notices and events** (**Verified (decompiled)**, `FUN_1405cf790`, the medical functions of the table above): each medical function returns whether it hurt. Then the
character fires the dialogue event (61 acid feet, 62 acid rain, 63 acid water, 65 gas, 69 burning; none for dust) and, for a player-faction character only, the function
writes two strings into the medical object: a short one (Character `+0x548`, cleared at the start of every weather update) and a long one (`+0x570`, kept). Short: "Acid!" (water),
"Feet Burning!" (ground, long text "The ground here is acidic and burns your feet, find some footwear!"), otherwise "<kind> ({1} protection)" with {1} = "{1,num}%" of 100 P, kind =
Acid Rain, Dust Storm, Burning, Poison Gas, in the Bad colour tag and the Good one added when P > 0.9; dust needs s(1 − P) > 0. Long, by P: below 0.02 the plain warning ("It is currently
raining acid, and you aren't wearing anything to protect your skin.  Best to find shelter soon."; dust "...it affects your accuracy in combat."; "You are currently on fire."; "...breathing
in poison gas."), below 0.99 "...your gear is providing you with {1} protection.", else the total-protection sentence. **Observed**: the short string is the information panel's State
line and the long one its tooltip (their reader was not traced). The event is refused by `FUN_140684990` while the owner talks ([dialogue](../game/dialogue.md#firing-an-event)).
Meitou (`WeatherSystem.Hurt`, `HudPanels.WeatherText`): the same texts and conditions; the State line shows the notice with the long text as tooltip, except while the ranged line (Aiming / Reloading) shows; the event goes to every hurt
character at most every 8 s per event (`WeatherSystem.EventPause`, **engine choice**: the original fires every hurt tick and relies on the refusals and the lines' repetition limits).

**Shelter** (`FUN_1405cf790`, **Verified (decompiled)**): a ray 1000 above the character straight down; a hit more than 10 over its feet on a building whose BUILDING record has
`is shelter` stops acid rain (the holder is still set). The ray's include mask is 0x7800000 (**Verified**): collision groups 23..26, the passable parts and every part of a
path-mode IGNORE building, not the ragdoll set. **Verified** (data): 3 buildings of the base game have the flag, the camping tents Mercenary Tent, Flat Shelter and Scrap Tent
(`18028`, `18026` and `18027-small_changes_otto.mod`; path mode IGNORE, no function, 2 parts, no interior mask). The player builds them, and the level data places them in the world.
Meitou (`WeatherSystem.Sheltered`): the player's and a camp's built shelters are tested against their own collision parts (`ISightSource.RoofAt`, `BuildingShape.RoofTriangles`),
the level's through the zones' geometry (`ZoneGeometryGatherer.RoofTriangles`, `IRagdollEnvironment.Roofs`: the shelters' parts alone). **Engine choice**: another building's passable
part over a shelter does not take the ray first, and nobody burns while a zone's shelters are still being read.

### WEATHER (type 80; Verified: fcs.def and the loader FUN_1409de7b0)

| Field | Use |
|---|---|
| `clouds density` | the cloud layer's density `c` ([clouds.md](clouds.md)) |
| `sky color mult` (RRGGBB) | the sky controller's colour multiplier: multiplies the two SkyX colours that light the clouds and `horizonClouds` (`zenithLight`, `nadirLight`; [sky.md](sky.md)) |
| `fog enabled`, `fog color`, `fog distance min/max`, `fog wind min/max` | the weather fog ([sky.md](sky.md#haze-and-weather)); see "Fog" below for the distance rule |
| `wind speed min/max` (units/s), `wind update time` (game minutes; 0 means 1,000,000), `wind update limit` (degrees, "0-360") | the wind, below |
| `rain intensity` (0..100) | rain sound level and the water's rain ripples |
| `wetness` (0..1) | target wetness of surfaces |
| `dust`, `dust inside`, `dust slope` | dust on objects outside, inside buildings, and the slope it sticks to |
| `heat haze` (0..1) | the heat-haze post effect's strength |
| `affect type` (`WeatherAffecting`: WA_NONE, WA_DUSTSTORM, WA_ACID, WA_BURNING, WA_GAS, WA_RAIN), `affect strength` | direct effect on characters ([below](#effects-on-characters); `affect strength` is not read there) |
| `effect strength min/max` | "Maximum effect strength"; the game reads `min` twice (below) |
| `start time`, `end time` (hours) | time-of-day window; equal values = any time |
| `effects` → EFFECT (val0 max count active at once, 0 = no limit; val1/val2 min/max respawn time in real seconds; 0/0 = all spawned at once) | the weather's particle effects |
| `wind intensity` (0..100) | wind sound level |

### Spawning (Verified (decompiled), FUN_1409dcaf0, FUN_140103210; behaviour from fcs.def where marked)

| `type` | Group | Behaviour (fcs.def, **Observed**) |
|---|---|---|
| CAMERA (1), CAMERA_RAIN (5), CAMERA_ACID_RAIN (6) | camera group | in front of the camera, moving with it; affects the whole region. The system sits at the camera node and the particles are kept in a cube centred `d` ahead of the camera along its view direction and wrapped modulo it (**Verified (decompiled)**, FUN_140101800 / FUN_140100dc0 / FUN_140101a20: edge `2d / 1.5`; `d` is the float at offset 0x7c of the effect data, the **size** the EFFECT loader computes: 0.75 × the largest Box extent (× scale), so the cube is the emitter box; details in [particle-universe.md](particle-universe.md#simulation-and-rendering)) |
| POINT (2), POINT_LIGHTING (7) | point group | spawned at random places in the area; POINT_LIGHTING "based on the amount of metal", hits once |
| WANDERING (3), WANDERING_STORM (8), WANDERING_GAS (9) | wandering group | random place, then moves at `wandering speed` (particles that get too far from their anchor are put back near it: **Observed**, FUN_140101be0, its group not confirmed) |
| GLOBAL (4) | global group | on the ground at the camera centre; whole region |
| GLOBAL_POINT (10) | global point group | points around the camera area; needs a max time to live |
| NONE (0) | none | not a weather effect (torches, blood, fire on objects) |

### SEASON (type 81; Verified: fcs.def, FUN_1409df240)

`weathers` → WEATHER with val0 = **weight** ("probability"), val1/val2 = **min/max duration in game minutes**; `weather strength
limit min/max` (0..1); `sunlight color`. A season without weathers gets the
"Default" weather (`5460-weather.mod`, clear) with limits 0..1 and logs "Warning: Season ... has no weather". If any of its
weathers has a time window (`start time` ≠ `end time`), the "Default" weather is appended with weight 0 as the fallback.
**Verified** against the merged records (`WeatherTests.Base_game_records_follow_the_loader_rules`): every
season of the base game without weathers becomes Default with limits 0..1; the only windowed weathers are "Desert Calm hot 0.6" and
"venge beams", and every season that lists one ends with Default at weight 0. The duration given to the Default of an empty season (and
to a region without seasons) is **Observed**: not read from the game, 120..720 minutes (the wind update time is 360).

### BIOME_GROUP (type 95; Verified: fcs.def, FUN_1409df8d0, FUN_1408fd6e0)

`index` (the colour in `areasmap.tga`), `seasons` → SEASON with val0 = **order**, val1 = **share of the year** (relative to the
other seasons), `weather strength multiplier min/max`, `acidic ground`, `acidic water` ([effects on characters](#effects-on-characters)). The world's BIOMES records
(terrain texturing, [terrain.md](terrain.md)) take no part in the weather.

### EFFECT (type 82; Verified: fcs.def, FUN_1400fa0c0) and EFFECT_FOG_VOLUME (type 96)

`type` (`EffectType`: NONE, CAMERA, POINT, WANDERING, GLOBAL, CAMERA_RAIN, CAMERA_ACID_RAIN, POINT_LIGHTING, WANDERING_STORM,
WANDERING_GAS, GLOBAL_POINT), `particle system` (a ParticleUniverse system name from `data/particles/scripts/*.pu`), `affect
type` / `effect radius` / `effect strength min/max` (damage area), `min/max altitude`, `min/max slope`, `min/max time to live`
(s), `wandering speed`, `wind affected`, `wind direction emission`, `wind speed mult`, `min/max wind span rate` (wind speeds for
none / all particles), `colour multiplier`, `sky colour multiplier`, `ground colour` ("multiply particle base colour by biome
ground colour"), `maximum view distance`, fade times for particles, lights and fog volumes, and the lists `fog volumes` →
EFFECT_FOG_VOLUME, `lights` → LIGHT, `sound` → AMBIENT_SOUND. The loader also measures the particle system's Box and Circle
emitters (largest extent × the system's scale × 0.5 × 1.5) as the effect's size. Only when `wind affected` is set, it remembers
each `LinearForce` whose name contains `Wind`, and it remembers emission-rate dynamics of emitters whose `getEmitsType` is 0
(fixed rates and the other rate dynamics separately) (**Verified**, `FUN_1400fa0c0`). EFFECT_FOG_VOLUME: `type` SPHERE / CYLINDER, `radius`, `distance` (density distance), `colour`, `alpha`, `additive
colour`, offsets, `ground movement`.

### Wind on effects

**Verified** (`FUN_1400fba70`, `FUN_1409ea060`, `FUN_1409dc4e0`, `FUN_1404077c0`, `FUN_140407610`, ParticleUniverse
`setParticleDirection` / `getOriginalParticleDirection`): a wind-affected effect registers with its weather region when it starts
and is pushed the current wind then. The weather pushes again on a new weather and on every frame while the wind is interpolating,
then stops. The push does not move live particles. It copies the unit wind direction, sets each remembered `LinearForce` to that
direction times the wind speed times `wind speed mult`, and when `max wind span rate` is above 0 scales the remembered fixed
emission rates by `clamp((speed − min) / (max − min), 0, 1)`. With `wind direction emission`, each emitter's original direction
keeps its Y and takes the unit wind's X and Z; that vector is normalised and stored as the emitter's direction and as the new
original, so a later push reads the rewritten direction. `Furnace_smoke` has `wind affected` and `wind direction emission`, direction `400 500 40`, span 0–0 and no `LinearForce`:
the first push leaves the plume nearly upright, and in the original repeated pushes during a wind change divide Y by
`sqrt(1 + Y²)` each frame (`setParticleDirection` overwrites `mOriginalParticleDirection` in `Plugin_ParticleUniverse_x64.dll`),
flattening the plume horizontally. Meitou applies the same push when the simulation starts and on those weather frames,
keeps the script's original Y instead of overwriting it (#3159), scales emission by the span factor while the effect is
wind-affected, and does not slide particles by the wind. Wandering units still add the wind to the node's step.

## Unknowns

- The areas map's own origin and size fields in the terrain object (the placement itself is **Verified**, see "Where"); whether a
  cell reads its centre pixel or another of its 16 (they differ on 1045 border blocks).
- The wandering units' exact walk and turn rules, and where the game places lightning (it snaps to metal objects).
- Gameplay: the switch `DAT_142134690+0x2f0`, character vfunc +0x358 (dust gate), a unit's strength between min and max,
  the gas part's map order, and whether WEATHER `affect strength` is read at all (the character update never reads it).

## Expression reference

- Where: regions from the areas map, FUN_1408fd6e0 and FUN_1408f4eb0): `(cx, cz) = (floor(x / 4608) + 32, floor(z / 4608) + 32)`
- Choosing a weather, FUN_1409dd980, FUN_1409dcf60, FUN_1409dc3e0): `s = clamp(random[limit min, limit max] × random[mult min, mult max], 0, 1)`
- Rain and wetness, FUN_1409e8f70, FUN_1409ea410, FUN_1409d6ae0, FUN_1409d6c40; Verified: shaders): `= rain intensity × s`; `wet = min(wetness + underwater, 1)`; `underwater = saturate((waterHeight − y + edge) / edge)`
- Heat haze, FUN_1409e8f70, FUN_1409ea410): `s = 1`; `HeatHaze=0`

## Evidence index

Evidence scopes below apply only to their named sources/checks.

- Time bases (Verified (decompiled), FUN_140788a00)
- WEATHER (type 80; Verified: fcs.def and the loader FUN_1409de7b0)
- SEASON (type 81; Verified: fcs.def, FUN_1409df240)
- BIOME_GROUP (type 95; Verified: fcs.def, FUN_1409df8d0, FUN_1408fd6e0)
- EFFECT (type 82; Verified: fcs.def, FUN_1400fa0c0) and EFFECT_FOG_VOLUME (type 96)
- Where: regions from the areas map (Verified (decompiled), FUN_1408fd6e0 and FUN_1408f4eb0)
- Seasons (Verified (decompiled), FUN_1409df8d0, FUN_1409dde50)
- Choosing a weather (Verified (decompiled), FUN_1409dd980, FUN_1409dcf60, FUN_1409dc3e0)
- Wind (Verified (decompiled), FUN_1409dcf60, FUN_1409dc0e0)
- Region at the camera (Verified (decompiled), FUN_1409e8f70)
- Fog: up to four regions (Verified (decompiled), FUN_1409e8f70, FUN_1409e8cc0, FUN_1409dc350)
- Sky and clouds (Verified (decompiled), FUN_1409dc4e0, FUN_14066cc80, FUN_14066f190)
- Rain and wetness (Verified (decompiled), FUN_1409e8f70, FUN_1409ea410, FUN_1409d6ae0, FUN_1409d6c40; Verified: shaders)
- Dust (Verified (decompiled), FUN_1409e8f70, FUN_1409ea2d0; Verified: `objects.hlsl`, `triplanar.hlsl`)
- Heat haze (Verified (decompiled), FUN_1409e8f70, FUN_1409ea410)
- Sounds (Verified (decompiled), FUN_1409e8f70; names only)
- Spawning (Verified (decompiled), FUN_1409dcaf0, FUN_140103210; behaviour from fcs.def where marked)
- The groups in detail (Verified (decompiled) where marked; the rest Observed)
- The particle scripts (Observed: `data/particles/scripts/*.pu`; the format, the survey and the implementation: [particle-universe.md](particle-universe.md))
- Effect placers on the map (Verified: records and `features.dat`); a hidden MAP_FEATURES record still makes its effects: [zones.md](zones.md#placement-files-and-assembly)
- Base-game data (Verified: merged base records, 2026-10-05)
- Effects on characters (Verified (decompiled), FUN_1405cf790 and the functions named there; Verified probe of the merged data, 2026-10-23)

## Wet world (Meitou)

**Verified** (install `data/materials`: `common/wet.hlsl`, grep `makeWet`): the original wets bodies (`character.hlsl`), creatures, worn items (`skin.hlsl`),
objects and buildings (`objects.hlsl`), foliage and the terrain (`terrainfp4.hlsl`) with the one `makeWet`: a darkening and a gloss towards 0.5. Nothing else.

The optional row "Rain drops and puddles" (`WeatherSurfaces.WetWorld`, `uWetWorld`, on; off: the original's look) adds, in `AtmosphereShaders`:
- `wetDrops` (shared by characters and objects): drops in cells of a position that stays with the surface, in world units; two sizes (cells 11 mm, radius
  1.1 to 3.7 mm; cells 3.5 mm, radius 0.4 to 1 mm, only where a pixel is under 0.6 mm), one at most per cell, placed anywhere in it by an integer hash (a
  float hash repeated over large surfaces); how many stand varies with two noises (7 cm, 40 cm). Shape: a wobbling outline, a tail up the slope, a flat cap
  (about 40 degrees at the rim), brighter away from the sun. Without rain they stand still. In the rain a drop grows from nothing over 72 % of its period (9
  to 32 s by `uWetClock`), then on a slope runs down up to two cells, thinning, leaving a narrow track, and is gone as the next starts; on the flat it spreads
  out. Gone where a pixel is over 2 mm of surface.
- `wetObject` (world objects, `BuildingLodShaders`; position = the vertex less the instance's origin, `vWetPos`): on walls, uneven darker and shinier tracks
  (the dust noise stretched down the wall, drifting in the rain); a film on what faces the sky (gloss to 0.8); the drops. Scaled by how little the surface
  absorbs (its dry gloss).
- **Observed** (hidden run of a test save on a shore, forced wetness 1 rain 40, a placed Small Shack): the wall darker with vertical variation at 70 units.
- `wetGround` (the terrain, above the water line): puddles where level ground (slope under about 4 degrees in full, none over 13) lies low. "Low" is three noises of the place (8 m, 1.5 m, and 30 cm for the outline), not the terrain's own hollows; the water's level rises with the wetness (none under 0.2; at 1 about a third of level ground, less where the layers' absorbance is high). In a puddle: the ground as dark at the water's edge as in the rim of soaked ground round it (x 0.8, gloss at least 0.6) and darker with the depth (to x 0.5), gloss 0.95, the normal smoothed to the ground's own normal (smooth before it shines), the water mirroring the sky the dome draws (`atmoSkySeen`: `atmoSky`, then the clouds the dome draws (`uAtmoCloudWind.w`: none, the layer or the volume): the layer from the sky pass's own source and values (`CloudLayerShaders`, `CloudPassValues`, published as the `uAtmoLayer*` frame globals: the game's or the Meitou lit colours, the fake-volume bend, the eye-following or world-anchored frame the dome uses), its lookups' gradients a main-view pixel's angle round the reflected direction; the volume as 1 - its sun-transmission map where the reflected ray meets the clouds' base (the density beyond it or with cloud shadows off) in horizonClouds' colour, then its horizon haze as the dome's; then the weather's fog over the sky; then the placed fog volumes between the puddle and the sky (`atmoSkyFogVolumes`: the fog volume pass's sum along the mirrored ray from the puddle to the far clip, without the light shafts' shadow; the terrain and the SSR apply define `ATMO_PUDDLE_FOG` and append `FogVolumeShaders`); no stars or planets; `atmoSkyReflection`) instead of the game's specular cube, which it gives way to from the outline's gloss 0.6 to 0.9 (the cube is a still of a green landscape under a blue sky, [lighting](lighting.md#the-irradiance-and-specular-cubes-verified-the-files-ddsreader), whose trees a gloss of 0.95 showed sharp in every region, #820); the edge at least a pixel and a half wide; in the rain `wetRings`, one impact per 16 cm cell 1 to 1.75 times a second, its ring widening to 11 cm (off where a pixel covers over 15 cm).
- **Observed** (hidden run of a test save on a shore, forced wetness 0.6 and 1 with rain 40, three camera distances; before the puddles took the dome's sky, #820): puddles with the characters reflected, rings in the rain, dark patches from afar; none dry.
- **Observed** (offscreen render of a reported save in the swamp, swamp rain, the sun above the horizon, the camera 260 units up looking down at 23 degrees, #1666): without the fog volumes the puddles mirrored the sunset-lit cloud layer as bright orange patches while the swamp's fog block hid that sky from the eye; the mirrored rays' transmittance through the block is 0, and with it the puddles show the fog's dim grey. Cost **Observed** (RTX 4070, the same view, the play benchmark's idle, the commit against its parent, the pair the machine's load left alone): the terrain pass's median 1.23 ms without, 1.29 ms with, the frame's 10.3 ms both; Metal not run.
- Feet in puddles (`GroundSplashes.PuddleSplash`, from the clips' ground events as the water's splashes, `GroundSplashes`): a foot bone's event on ground that `WetPuddles.Under` finds under water (the shader's rule on the CPU: same hash and noises, the terrain's normal from four heights, a fixed absorbance of 0.6 for the layers' the CPU does not have) bursts the biome's shallowest `water effects` system at the ground and adds a step to `uWetSplash[8]` (`WeatherSurfaces.AddSplash`: x, z, the wet clock, strength by speed); `wetSteps` draws a train of ripples running out from it at 0.5 m/s for 3 s. **Observed** (hidden run of a test save on a shore, wetness 1, the squad ordered across the puddle it stood in): droplets at a foot and rings round it.
- Real relief: `wetGround` takes `hollow`, how far the ground lies under what is round it (`TerrainShaders` `wetHollow`: the mean height of six points 1.2 m and six 4 m away less the height here; 12 cm and 40 cm count as full, 0.25 each), plus the depth of the relief's trough at the pixel (`reliefUnder`: the layers' height texture less its level at `BroadCut`, by the layers' weights, in world units / 1.5, within 0.3; read where the relief march ends, at the fragment's own place where the mesh is displaced). **Observed** (hidden run of a test save on a shore, wetness 1 rain 40): taken from the displaced mesh's height instead, linear over each triangle, the water's outline had straight edges and corners, and with a step of darkness at the edge the puddles read as flat sheets stacked down a slope; "low" is the noises less it, so dips fill first and rises stay dry. `WetPuddles.Hollow` is the same on the CPU (without the displaced relief). The hollow depends on the heights alone: `PuddleHollow` writes it with a compute pass (the same height functions, `TerrainShaders.HeightCode`) into a 2048² R16 table, in place in the frame's pre-frame commands, at 4.5 units a texel (a quarter of the height grid) round the eye while the puddles can show (the wet world on, wetness over 0.2), again when the eye has moved 1200 units from its centre or the heights changed, and the terrain's tessellation and fragment stages read one texel there (`puddleHollow`; outside it or before the first table, the thirteen heights as before). **Observed** (hidden Release runs, the Hub in forced rain, paused): the same puddle outlines and look from the compute pass, from the same table built on a worker (240 ms on half the cores of a Ryzen desktop, the reason it moved to the GPU) and without a table. **Observed** (same scene, RTX desktop capped at 10 fps, the pass forced every frame in a local build): about 0.4 ms of GPU time per table, in the `cull` stage that times the pre-frame commands. **Observed** cost (RTX 3060 Laptop, 1080p, default settings, Shark in rain at zoom 120, each switch flipped in one session): the terrain pass 5.06-5.19 ms on the commit before the puddles' tessellation, 5.26-5.27 with it reading the thirteen heights, 5.03-5.10 with the table, then built on a worker (three, two and three sessions; the shaders read it the same either way); the ground displacement's share 0.50-0.62, 0.75-0.79 and 0.63-0.69 ms. The shader reads the hollow's thirteen heights only where `wetGround` goes on to use them (`wetGroundShows`: level ground, wetness over 0.2, within the puddles' distance). **Observed** (M6, Metal, the `shark-flyby` benchmark at High in full screen, with the gather, 3 runs each way): 54.6 -> 55.7 fps, its low circle 47.7 -> 48.8; the picture's difference in five dry and six wet paused views within what two runs of one build differ by. **Observed** (same run): the sand ripples' crests stand out of the water as islands. When tessellated ground displacement is on, `TerrainShaders.PatchEvaluation` shares `AtmosphereShaders.wetPuddleBase` (with the blended biome absorbance from `reliefMove`, `wetHollow`, the 30 cm outline and the same ±0.3 relief hollow clamp) and raises displaced vertices under the water's level `clamp(baseOver * 1.5, -0.45, 0.45) * fade` to it strictly inside open water (`smoothstep(0.02, 0.08, over)`, faded by puddle distance and shoreline margin; a vertex above the level keeps its height), so the water fills the relief's troughs, crests stand out of it, and dry ground and soaked rims keep their full tessellated relief; `TerrainShaders` also fades `atmoSelfShadow` from `reliefShade` to `1` over open puddle water (`wetGround`'s returned `water`) so dry relief shadows do not stripe the water surface. **Observed** (hidden 5K run in Howler Maze, forced `swamp rain no wind`, parallax and displacement on, looking across a morning-lit puddle): warped raindrop rings, bumpy depth occlusion and dry relief shadow bands across the puddle are gone while dry troughs around the puddle stay untouched.
- Heights cut at a level (the puddles' outline, the water line) are blended in the shader from fetched texels, never by the sampler: its blend has 256 places across a texel, so the cut ran in steps a 256th of a texel wide. `terrainHeightExact` (`wetHollow`, the water line: the four grid points, one gather at the corner they share, which hands the texels over as stored); `reliefSmooth` (a quadratic B-spline over nine texels of one level: the broad level, and from close up, a pixel under a texel of level 2, the fine one at level 2, `reliefLevelled`; the plain read below that zoom). **Verified** (a save, wetness 1, the photo camera 1 to 4 units over the ground at -51130 2745, bands of the outline's level drawn in place of the colour): the terrain's part ran in teeth 0.047 units wide (18 pixels at 1080p) with the same outline repeated beside it, the relief's broad level the same; both are smooth curves now. The owner's report: a puddle's edge in saw teeth and in stacked layers, at night from very close. The sampler also adds a level bias, so a whole level asked through it is not the level read: a cubic over four bilinear taps came out in blocks a texel square.
- `wetObject` (buildings and objects; `BuildingLodShaders`): skipped for sheltered interior surfaces and indoor furniture (`inside || giInterior`, matching `Shaders.cs` `makeWet` while keeping exterior viewed walls via `atmoStreet` wet) so rain runs, wet film and water droplets never appear on sheltered indoor pipes, machines, walls or floors.
- `wetFoliage` (grass, foliage meshes): the game's wetness is left as it is (darkening, gloss to 0.3 on grass and 0.5 on leaves) and the leaf wears `wetDrops`, the characters' and objects' drops, at a place that stays with it as it sways (`vWetPos`: the vertex less its instance's origin, a blade's own offsets before the sway). `wetFoliage` perturbs the shading normal `n` by the droplet's curvature relative to the geometric face (`n + (bead - face) * 0.65 * cover`) rather than blending `n` toward `face`: grass blades use an upward shading normal `(0, 1, 0)` on vertical quads, so mixing toward `face` flipped backlit droplets away from the sky and light into black dots. In `kenshiLight`, grass (`atmoReceiver == 1`) skips `pbrspec`'s `LIGHT_SPECULAR_NORM` boost and modulates `sunGlint` and `envSpecular` by blade albedo detail (and `nv` for `envSpecular`) while Meitou lighting or wet world is active, and `GrassFragment` adds subtle near root contact grounding (`mix(1.0, 0.78, pow(depth, 3.0))`) plus Frostbite-style forward-scattered backlit transmission (`pow(saturate(dot(-v, normalize(lightDir + face * 0.25))), 2.2)` with `smoothstep(0.90, 0.12, depth)` dropping to 0 at the thick rooted base) through `diffuseNl` (multiplying albedo and shadowed by `tracedSunOut`), so backlit wet grass stays firmly rooted at the base while upper blades and tips glow luminously with full texture detail. **Observed** (open Swamp, forced `swamp rain no wind`, backlit low morning sun): backlit wet grass keeps its blade texture detail and drops no longer turn black. Round glints in cells of the texture coordinates before (**Observed**, owner: discs like coins on the stems). **Observed** (hidden runs, mean colour of a grass patch, dry 118 84 68): under rain the game's wetness alone 103 76 68 (a slight greying); an added film of gloss 0.62 looked frosted and one of 0.36 gave 104 79 74, both dropped on the user's report; the dry gloss kept instead gave 97 70 61, dropped too (the game's look is to stay).
- Footsteps: a character standing in a puddle (`GroundSplashes.InPuddle`, `CharacterSounds.Puddle`) walks on the Water surface (`Surface_Material`), as under the water line. **Unknown**: not listened to.
- Range: the puddles fade out from 1200 to 3000 units from the eye (the game's wetness stays everywhere, as the original's). **Observed** (same run, zoomed out to 1500 and more): grey patches over the whole view before, none now.
- Water line: the game's wet edge (`makeWet`, 2 units above the water) takes the ground's height from the relief's texture at the pixel where it is read (`reliefUnder`, within 6 units of the water), not the displaced mesh's. The water's shore field is read through a cubic B-spline (`WaterRenderer` `shoreField`): bilinear, the lines of equal distance turned at every 10-unit texel. Both for the owner's report of steps along a shore and on the waves; **not reproduced** (no sea shore in the saves at hand).
- **Unknown**: the look on metal buildings, at night, and on other biomes than sand.
