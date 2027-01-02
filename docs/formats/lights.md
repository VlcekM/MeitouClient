# Placed lights

Original LIGHT schema, building assembly, deferred light shader and on-state binary research.
Record table/formulas below. Engine WorldLights/WorldLamps: [render-lights](../render-lights.md).

## Instances and lighting

LIGHT records instantiate through building/part/layout transforms with colour/radius/power/spot/
effect parameters and rolled power. Per-instance node/state/power ownership matters; mesh emissive
material is not the same as a lamp. Visible positive-power sphere/cone volumes add diffuse/GGX
in sun-light units; radius clips, NdotL<0.01 skips. Attenuation/spot equation block retained.
PULSE=0.5+0.5sin4t, SHIMMER=0.95+0.05sin30t*sin17t; clock t units unknown. No flicker case found
in the decoded pass, factor1 there; another writer may affect it.

Original pass has no discovered hard count cap; engine spatial selection/budgets are separate. When lights are on: below.

### The LIGHT record (Verified: fcs.def, the merged base game, the exe's light builder FUN_140815420)

| Field | List | Meaning |
|---|---|---|
| `type` | int | `LightType`: 0 POINT, 1 SPOT. The game makes an Ogre point light (0) or spotlight (2) of it |
| `diffuse` | int 0xRRGGBB | Light colour. Unpacked as bytes / 255 (Ogre `ColourValue::setAsARGB`), used as is in the linear HDR light pass (no sRGB decode) |
| `specular` | int 0xRRGGBB | Not in fcs.def, read by the exe as the specular colour; set only on `Streetlight-Droidtype-OmniLIGHT` (FFFFFF). The light shader declares `specularColour` but does not use it (it uses `diffuseColour` for both terms) |
| `brightness` | float | Base power (Ogre `setPowerScale`); 0.2 to 1 in the base game, 8 and 15 on two effect lights |
| `variance` | float | Each instance's power is `brightness + U(−variance/2, +variance/2)` (below) |
| `radius` | float | The light's reach, Ogre `setAttenuation(radius, 1, 0, 0)`; the shader uses only the range. 25 to 750 (3000 on lightning) |
| `inner`, `outer` | float, degrees | Spot cone full angles (`setSpotlightRange` after degree→radian; the light volume's cone uses tan(outer/2)). Set on point lights too, unused there |
| `falloff` | float | Spot falloff exponent between the cones ("1 linear, >1 soft, <1 hard", fcs.def) |
| `effect` | int | `LightEffect`: 0 NONE, 1 PULSE, 2 FLICKER, 3 SHIMMER (below) |
| `landscape`, `buildings`, `characters` | bool | "Cast shadows" switches. **Dead data**: the light builder always calls `setCastShadows(false)` and no code references the strings (FCS sets all three from the scene's `castShadows`) |

| LIGHT | Type | diffuse | brightness ± variance/2 | radius | inner/outer | effect | Used by |
|---|---|---|---|---|---|---|---|
| `torch_light` | point | FFCE5E | 0.4 | 70 | — | FLICKER | Torch Post, Large Torch Post |
| `HolyStreetTorch` | point | FFCE5E | 0.7 ± 0.05 | 150 | — | FLICKER | Holy Street / Sinner Torch |
| `campfire light` | point | FFCE5E | 0.6 | 140 | — | SHIMMER | Campfire, Cooking Pit |
| `strip_light_blue` | point | 9DEBF9 | 0.8 ± 0.2 | 60 | — | — | Electrical Torch Post |
| `street_light_for lampposts` | spot | A8FFE2 | 0.6 ± 0.125 | 170 | 75/120 | — | City Lamp Post, Light Posts I–III |
| `streetlight point yellow` | point | F1FFA6 | 0.6 ± 0.2 | 140 | — | — | City Lamp Post, Light Post II |
| `LIGHT` (14380-Newwworld) | spot | CEFDF0 | 0.35 | 100 | 74.7/120 | — | Quad Streetlamp (4 per lamp) |
| `indoor_lamp_light` | spot | E9FF9B | 0.7 ± 0.1 | 120 | 90/100 | — | Ceiling Lamp, Ceiling Fan Lamp |
| `street_light_yellow` | spot | F1E8B4 | 0.6 ± 0.15 | 300 | 40/90 | — | Spotlight, Wall Spotlight |
| `spotlight powerful` | spot | F1FFC4 | 1 ± 0.1 | 750 | 60/80 | — | Searchlight |

**Verified** by resolving each building at 200 positions with `WorldObjectLayout.Building` and `WorldLights.FromPlaced` against the merged base game.
Street Lantern (`5332-gamedata.base`) has no parts or lights. Light Post I has two spots and III has three. Light Post II
(`14441-gamedata.base`) uses the same mesh with either two spots or a single yellow point. City Lamp Post
(`5348-lights_otto.mod`) varies between all three post meshes and their lights.

### Shading (Verified: `deferred.hlsl` `light_fs`, `CalcPunctualLight`, the light pass FUN_1402d8540) — layout/example

```
x      = saturate(d / radius)
atten  = x < 0.649 ? 0.2 + 0.8 (1 − x)³
       : x < 0.8   ? 0.242 − 3 (x − 0.6)²
       :             3 (x − 1)²                       1 at the light, 0.30 at R/2, 0.235 at 0.649 R, 0.12 at 0.8 R, 0 at R
spot   = saturate(((L·dir − spot.y) / (spot.x − spot.y))^spot.z)    spot lights only
colour = (π · N·L · diffuse · Fresnel-diffuse · albedo + GGX specular(diffuse)) · atten · spot · power
power  = powerScale · global (1.0) · effect
```

### When a light is on

**Verified** (decompiled) unless marked:

- **Function.** `function` is on the BUILDING_FUNCTIONALITY a BUILDING references (`functionality`), not on the BUILDING.
  Probe of the merged data (Observed, 2026-10-20): every lamp building with a LIGHT is BF_LIGHT 15 (Light Post I-III,
  City Lamp Post, Torch Posts, wall lights, Spotlight, Searchlight, Ceiling Lamp) except Campfire (4), Cooking Pit (11),
  turrets (12) and the hydroponic farms (1). Draws: Light Post I/II/III 4/3/2, Spotlight 4, Searchlight 8, Ceiling Lamp 2.
- **Night flag, per light** (parts recursion `140553dc0`, builder `FUN_140815420`): `custom.y` is the light's floor ([perception](../game/perception.md) "Light level"), `custom.z` its `effect`; `custom.x` = 1 when Building slot 59
  returns the null handle (type 0xb) or byte +0x240 is set. The light pass (`FUN_1402d8540`) draws a flagged light only
  while the daylight factor (`FUN_14066cb50`) is at most 0.1. +0x240 is `isOutsideFurniture` (KenshiLib 1ce4a16, **Observed**;
  the factory `FUN_14057cc70` stores its last argument there). So every building's outdoor lights (campfires, turret lamps, houses) are night-only.
  Meitou (`WorldLights.FromPlaced`): every light is flagged unless its building is indoors (`WorldLights.IsIndoors`; exterior layout items never are).
- **Slot 59** (`isIndoors`, KenshiLib 1ce4a16; Building override `FUN_140547530`): the null handle for a door (+0x1a0) or a building whose
  +0xf8 is clear; +0xf8 is the BUILDING's `is interior furniture` (`FUN_14029e0c0`). Else the building it stands in: the RootObject
  `isInsideBuilding` hand (+0x80, set by the constructor `FUN_14055ca90` from its interior layout's building or the indoors building
  it was made in), else its layout's building, else for class 8 (BCTYPE_TURRET) its mounted building. Probe of the merged data: Ceiling Lamp, Ceiling
  Fan Lamp, Lamp Indoor Gas, Flourescent Light, wall lights, Spotlight, Searchlight and the torch posts are interior furniture; Light
  Posts, City Lamp Post, Quad Streetlamp and street torches are not. Meitou (`WorldLights.IsIndoors`, `Machine.Indoors`): interior
  furniture in an interior layout or on a site with a parent.
- **Daylight factor** (`FUN_14066cb50`): 0 outside sunrise..sunset, ramps over 1/12 of a day (2 hours) after sunrise and
  before sunset, 1 between. `GameClock_IsDaytime` (`FUN_14066cb20`): strictly between them.
- **Lights switch** (Building slot 140, offset 0x460): stores +0x26a, shows each light while on and +0x19d (the building's
  visibility, set by slot 32 from the floor shown). Called on with completion (slot 72), off by dismantling (slot 73),
  with the power switch (slot 99).
- **Each update** (slot 28, `UseableStuff::vfunc_28`) of a complete building: every light's power = its rolled power x
  slot 109; visibility flips (slot 140) when slot 109 crosses 0. Slot 109 = 0 when slot 164 is false, else
  granted / demand (1 with no demand) x health; plain Building and doors return 1.
- **Slot 164** (consumer active): 1 for every functional class; `LightBuilding` (`FUN_140297890`): 1 when slot 59 is a valid handle, else
  "not daytime". A light building outdoors thus draws power (slot 163 asks slot 164) and lights only at night. Its `mounted` handle is +0x440.
  Meitou: `Machine.Active`, daytime from `World.Daytime` (the host's clock).
- **Switched off** (slot 99): the grant is zeroed while the draw (slot 163) is left, so slot 109 is 0 and the lights go off (switch slot 140). Meitou: the lamp's
  factor is the machine's `Power` x `Health` when active (not granted / the snapshot's demand, which is 0 for a switched-off machine and would read 1).
-  Meitou applies only the night flag to them when drawing. The sight light sampler (`FUN_140a08da0`) reads the power scale instead, so it
  counts a light by this power, not by the night flag ([perception](../game/perception.md#sight) "Light level"; `SightMap.Powered`).

### Open fires

**Verified** (merged base game, every BUILDING and BUILDING_PART holding a LIGHT): the lights with `effect` FLICKER or SHIMMER on a building that
also carries an EFFECT are the Campfire's, the Cooking Pit's, the Torch Posts' and the Holy Street and Sinner Torches' (whose light is on the
BUILDING and flame on its part). No electric lamp is one: the Droid streetlight has an EFFECT (a jet) but a steady light. Meitou:
`PlacedLight.OpenFire`, for the `dayfires` switch ([render-lights](../render-lights.md#what-is-drawn)). In the game they follow the night flag like
every outdoor light, while the flame burns all day ([effects](#effects-on-buildings)).

### Spot direction

**Verified** (decompilation and disassembly): the instance walk (`FUN_140553dc0`, call at `0x14055427f`) places a LIGHT instance's node at the instance
position and calls `Light::setDirection(instance rotation × Vector3::NEGATIVE_UNIT_Y)`. OgreMain's `Light::setDirection` turns the light's node so its local +Z
points that way in the parent's space, and `getDerivedDirection` is the derived orientation × +Z. So a spot points along the instance rotation applied to −Y,
turned by the holder's node. The walk's other branch (no holder node) instead sets the node's orientation outright, so +Z of that orientation. Meitou: `WorldObjectLayout.PlaceLight` (−Y for every light).

### Lights on turning parts

**Verified** (`FUN_140553dc0`): a light made for a holder that has an entity hangs under that entity's scene node (`getParentSceneNode`), so it turns with a
part that turns; the sight sampler (`FUN_140a08da0`) reads the node's derived position and the light's derived direction. In the base game (probe of the
records) these are the lamps of the `[light]` turrets: Mounted Crossbow mkII, Harpoon Turret MkII and Double-Barrel Harpoon Turret, whose `Turret Light` part
hangs from the gun. Meitou: `PlacedLight.Joints` / `WorldLight.Joints`, turned by `TurnJoint.TurnBy`; drawn where the part is drawn (`WorldLamps.TurnLamps`,
rotating parts included), and sampled where the simulation's turret points (`CombatSystem.TurretTurn`; the simulation does not turn rotating parts).

A lamp on a gun shines along the barrel. The lamp's part has no `rotation function` of its own but hangs from one that has (5), so it is a `RotatingEnt` too and
rolls a random start angle about its axis like every other ([rotating parts](../game/buildings-production.md)). **Verified** (`TurretBuilding::createPhysical`
`14043b690`): the turret then looks through its part list for the turning parts, keeps the first as its hinge (`+0x498`) and the last as its gun (`+0x4a0`), and sets
both nodes back to the identity. On a `[light]` turret the last one is the lamp, so the lamp loses its random angle and the gun keeps its own until the turret first
aims. **Observed** (original, the wall turrets of the Waystation in the Grey Desert at night): right after loading a lamp shone back onto the walkway, and once the
guns had turned to their lookout every lamp shone out over the wall, along its gun. Meitou draws the guns level from the start and leaves every part that hangs from
a turning turret part as it was modelled (**engine choice**: the original straightens only the last one, so a second lamp of a mod's turret would keep its random
angle).

### Emissive parts

**Verified** (decompilation; constants read from the binary): a building part whose material has `material type` 4 (EMISSIVE) takes its shader `brightness`
(custom parameter 0) from the building's lights. At creation (`FUN_140558b40`) it is 1, or 0 when the building has lights and is not on (slot 100) or its
power factor (slot 109) is at most 0. The lights switch (slot 140, `FUN_14029aa10`) then sets every emissive part to 1 when switching on and 0 when
switching off. So a lamp's glowing glass is dark whenever its lights are off (a night lamp by day), and a building with no lights always glows. What glows: **Verified** (`objects.hlsl` EMISSIVE, `deferred.hlsl`): light added = albedo x brightness x (1 - the normal map's alpha) x 3.2, so an opaque alpha does not glow (the lens has a low alpha, the housing 1).
Meitou: `WorldLamps.EmissiveDark`, passed per instance to the object shader (`WorldObjectRenderer.Emit`, `BuildingLodShaders`); a night lamp counts as
on while the daylight factor is 0 (the switch follows slot 164's "not daytime"). EMISSIVE parts sample the normal map even when the mesh has no vertex
tangents (`wall_light1.mesh` Spotlight and `Indoor_Gas-Lamp.mesh`, **Verified** against the game's meshes) so the alpha mask still glows while normal
mapping stays gated on tangents. In Hub and Stack at noon no lamp building has an EMISSIVE material
(**Observed**: the switch changes no pixel there).

### Ceiling fixtures

**Verified** (merged base records via `meitou-tools record`, string ID search across `gamedata.base` and the base mods):
Ceiling Lamp uses `indoor_lamp2_part` (DEFAULT). Ceiling Fan Lamp uses `indoor_lamp3_part` and `indoor_lamp3_fan_part` (both DUAL).
Each fixed part places `indoor_lamp_light` at (0, −6, 0). The separate Ceiling Fan (867-gamedata.base) places it on
`fan ceiling blades` at the origin. The EMISSIVE part `Ceiling Fan Lamp_BULB` (64226-Newwworld.mod) occurs only at its definition.
The LIGHT builder (`FUN_140815420`, decompiled) creates an Ogre light without attaching a mesh.

**Observed** (KenshiHarness, 1.0.65, both fixtures side by side in a powered Small Shack at 00:08 and 05:28): both light the room.
From below, neither the socket under the shade nor the fan hub shows a glowing bulb. Switching the Ceiling Lamp off and on
darkens and brightens the top of the shade while its underside stays dark.

### Carried lanterns

**Verified** (merged data, probe 2026-10-20; decompiled where an address is given) unless marked:

- **Records.** A worn record's `physics attachment` names a CHARACTER_PHYSICS_ATTACHMENT (`bone name`, `file male` /
  `file female` .phs, `light data` -> LIGHT). With a light: ITEM Lantern and Lantern of Radiance (`lantern hip`,
  `Bip01 Pelvis`), CONTAINER Garru Backpack (`Packbeast lantern`, `Bip01`; the Pack Beast's `backpack`), and two mod
  attachments on `Bip01 Spine2` that nothing references. All name `pack beast light`: point, F5F59C, 0.2 ± 0.05, r 300.
- **Belt slot.** The two lanterns are the only records with `slot` 14 (ATTACH_BELT), so the inventory's belt slot holds
  lanterns (**Observed**: Meitou lets an ITEM with slot 14 into `belt`; **Verified** in `FUN_14075faf0`:99-101 / `FUN_14074bc30` that every item type stores its `slot` and a section takes an item whose slot is its type, so an ITEM of any worn slot (shirt, hat, boots, body, legs, belt) goes to that section, and slot 7 or an unmapped one to none; base data: 307 ITEMs slot 7, the 2 lanterns slot 14). A CONTAINER's `encumbrance effect` is clamped to 0 or more (`FUN_140763810`:127-134, **Verified**); a missing field stays 1 in Meitou.
- **Lights** (`ScythePhysicsT`, ctor `1407e71f0` reads `light data`; `vfunc_15`): one light per entry of a map, made by the
  building light builder with the night flag set, so the light pass draws them only at daylight <= 0.1. Each frame
  (`vfunc_2`) a light's node takes a physics body's position and orientation.
- **Files.** The .phs bodies are in the character's binding-pose model space (a human pelvis is at y 10.4): the belt
  lantern hangs from a spherical joint at the hip, the pack beast's at the top of a pole (y 31).
- **Meitou** (engine choice): the bodies are held at their rest under gravity with the bone in its binding pose, rigidly
  relative to the bone; no swing (`PhysicsRestPose`). From the `root` body outwards, a hinge turns its far side the way gravity
  pulls until the bodies balance or its limit stops it, and a ball joint lets its far side hang plumb. The files pose them
  elsewhere: the Garru Backpack's pole rests at its hinge's -25 degree limit, so the lamp hangs beside the hump over the saddle,
  and the belt lantern, posed about 57 degrees forward of straight down, hangs plumb at the front of the left hip (**Observed**:
  both match the original 1.0.68 seen from the front and the side, with the limits read as actor 0's turn relative to actor 1).
  The light sits at the body hanging from the last spherical joint (not `root`), at its rest. The lantern's meshes are the .phs
  actors' points (mesh, scale, placement in the binding pose: the Garru Backpack's `lantern_pole.mesh` and
  `lantern_eletrical.mesh`, the belt lantern's `lantern_eletrical.mesh` at scale 0.505), drawn held by the attachment's `bone
  name` with their body's rest, in the attachment's `material` (both lanterns: `Item_Atlas_ottos`, the props atlas; the meshes'
  own material `StaticObject` has a black texture); an animal's lantern comes from the bag it wears.

## Effects on buildings

- **Damage** (**Verified**, 1.0.68 decompile): the building walk (`FUN_140553dc0`) attaches a pooled `Effect` directly
  (`FUN_14040a3a0`, `FUN_14040a100`, `FUN_1400f9300`). Its on/off update (`FUN_1405626a0`) starts or stops that particle effect.
  There is no [local weather handler](weather.md#effects-on-characters) (`EffectHandler` slot 7, `FUN_1401020e0`) applying
  gas or burning to nearby characters, even when the same EFFECT record deals damage as a weather unit.
- **Data** (**Verified**, merged base game, `meitou-tools particles effects` "building effect" lines): EFFECT instances sit on
  BUILDING Campfire and Cooking Pit (`small- fire1_small`) and on BUILDING_PARTs: torches (`small- fire2_torch`, Holy torches),
  furnace smoke, generator smoke/sparks, stone processor and windmill sparks, Peeler blood, Droid streetlight jet. None has a `sound`.
- **Placement** (**Observed**, 1.0.68 instance walk `140553dc0`, `FUN_1400f8db0`): the effect's node is a child of the holder's
  node at the instance position, **not** scaled by the building `scale` (unlike a LIGHT), turned by the instance rotation. It draws
  no roll from the building generator.
- **When on** (**Observed**, KenshiLib `Building::effects` 0x250, `effectsVisible` 0x268, `effectsActive` 0x269; update
  `1405626a0`): effects run while the building is visible, `effectsVisible` and complete. After the walk the exe calls
  `switchEffects(isComplete)` and `switchLights(isComplete)`; `switchPowerOn` switches lights and effects together. No night rule.
  A loaded state's `power on` false does not put them out (**Observed**, #1688, the original 1.0.65 through the harness: Heft's outer
  camp campfire at 68207, -72039, an NPC building whose state in a saved zone says `power on` false and `is complete` true, burns at noon).
- **Interior layouts** (**Verified**, merged base game and load-order mods, a scan of every placed building's interior layout): 209
  buildings' furniture carries effects, about 1,000 instances (Torch Post 877, Campfire 74, Large Torch Post 16, Generator II 36, Cooking
  Pit 6, Peeler Machine 10), on floors 0 to 2; the Hive Commune Hut's (Newwworld.mod) campfire is one (#1639).
- **Meitou**: world buildings (not destroyed, whatever their state's `power on`), their exterior layout objects and, unless bought (furniture
  gone), their interior layout objects get their effects. A layout object's effects show, simulated and drawn, while the floor view
  shows its meshes (`WorldObjectRenderer.FloorViewHides`): an interior one only in the interior view, none above the viewed floor.
  A building's own effects follow its meshes too (`WorldObjectRenderer.EffectHidden`, where it stands as `StandingView` gives it): a
  player's campfire or a placed torch post above the viewed floor, closed in a building seen from outside or on a carrier cut away is out.
  A bought house's or a re-laid ruin's effects are replaced by its building key, whichever layout laid them: the world's read lays the
  level state's layout, a loaded save's residents can name another (**Observed**, #2175: a Blister Hill house bought under CATO V4,
  level layout Weapon Shop, saved with no layout names: taking only its saved layout's objects left that layout's four torch flames
  floating on its emptied ground floor).
  Another world (a load, a new game) gives those buildings the level's effects back (`TownChanges.RestoreLevelEffects`): **Observed** (a save
  with Southern Hive ruined, then one with it standing, in one session): the huts' campfires lit the floor without a flame.
  Player buildings get them once complete. The effects' sounds are not played: the buildings' own emitters play the fire.
  The world's effects are read on a worker and go to the world's particle renderer (`WorldGpu.MakeParticles`), not the one the frame
  draws with: the title draws with its own. **Observed** (`meitou-tools objects` at the title's focus, radius 2,500, base game): no building
  stands in its scene. **Observed** (#1988, a night save at Stack's statue plaza loaded from the title menu): handed to the frame's
  renderer, the read's 1,831 groups went to the title's and the Holy torches lit the ground without a flame.

## Expression reference

- Shading: ` x = saturate(d / radius) atten = x < 0.649 ? 0.2 + 0.8 (1 − x)³ : x < 0.8 ? 0.242 − 3 (x − 0.6)² : 3 (x − 1)² 1 at the light, 0.30 at R/2, 0.235 at 0.649 R, 0.12 at 0.8 R, 0 at R spot = saturate(((L·dir − spot.y) / (spot.x − spot.y))^spot.z) spot lights only colour = (π · N·L · diffuse · Fresnel-diffuse · albedo + GGX specular(diffuse)) · atten · spot · power power = powerScale · global (1.0) · effect `

## Evidence index

Evidence scopes below apply only to their named sources/checks.

- The LIGHT record (Verified: fcs.def, the merged base game, the exe's light builder FUN_140815420)
- Counts (Observed, `WorldLights.ForWorld`, 2026-10-09)
- Shading (Verified: `deferred.hlsl` `light_fs`, `CalcPunctualLight`, the light pass FUN_1402d8540)
- When a light is on (Verified (decompiled) unless marked)
