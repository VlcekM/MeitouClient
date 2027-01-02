# Character renderer

`Meitou.Game.Rendering.Characters.CharacterRenderer` partials: core content/material/lifetime; Draw cull/LOD/batches;
Motion previous state; Portraits offscreen portraits; Stats diagnostic rings. Inputs are
interpolated simulation snapshots and data appearances, not simulation-owned GPU resources.
Game assembly rules: [characters](characters.md), [animation](animation.md).

Unreferenced character meshes retire oldest first after 60 seconds idle, or five seconds under VRAM pressure. A live appearance or icon retains its
mesh; submitted draws keep their buffers until the GPU finishes them.

## GPU layout and shading

Instance bones/material offsets index shared storage buffers; group compatible mesh parts.
The update places every in-range part once (model and previous matrix relative to the eye, LOD distance at bias 1) inside the
parallel pose loop; the colour, motion and shadow views from that eye reuse it, cull and pick levels in parallel chunks of 16
characters, and keep the serial order within each batch. Portraits, icons, hover masks and other eyes place their own.
The first view that gathers a character completes its parts' draw rows (`Dress`: only then are the material slots and the gear's blood known);
the views pass indices to them around and copy the rows once, into their instance rows. Placing and gathering read a look's parts from
`CharacterAsset.Rows` (`PartRow`, side by side; copied when the look is built), as `AssetPart` and `PartMaterial` cost two or three cache misses a part
and view.
A crowd's update runs on the render jobs from the draw list on: the list filled (`CharacterFeed.ListCrowd`, from 256 characters; those whose look
is made on the way, the carried and the hand-posed are left to the render thread, `Alone`), its entries looked up (`Find`), then each character,
its place given on the render thread (`Enlist`), brought up to date, posed and placed (`PoseChunk`). `LiveMarks` hold the few a later step
on the render thread needs (changed parts, loose meshes, lights). `RenderJobs` wakes up to a third of the logical processors, capped at four helpers
for short loops and rising by one per eight chunks up to ten for large loops. The render thread takes chunks too.
**Observed** (2500 against 2500 with `--battle`, Ryzen 5 5600X, one run each): `upd-chars` 17-23 to 8-14 ms, the views' CPU time 1.5-4.4 to 0.9-2.7 ms.
The shadow cascades drawn in a frame are gathered together before the first (`PrepareDepth`, from `ShadowPass`'s `CasterPrepare`): one
parallel walk over the chunks tests each character and part against every cascade, then each cascade's batches and instance rows are
filled in parallel; each cascade's draw only records. Every view has its own batches, named by an id per (mesh part, level, sidedness).
Whether a character is indoors (the GI's interior flag) is asked again only once it has moved farther
than the nearest interior box was when last asked (at most 50 units) or the loaded interiors changed (`WorldObjectRenderer.InteriorMemo`).
Each `PartMaterial` keeps its record until its fields (blend, body build), a texture binding or the material epoch
(LOD bias, stand-in, sampler generation, visibility buffer, skin and colour settings) change. The records live
in `CharacterMaterialTable`, a persistent storage buffer (binding 7) with a slot per material: a record that came out different goes to a
new slot (frames in flight still read the old one), uploaded in one copy; a slot comes back FramesInFlight + 1 frames after its material
changed or went 600 updates undrawn. A body with code mod tints or images ([modding](modding.md), "Look extras") places a companion
record of them with it (`CharacterLookTints`), named in the body record's `alphaChannel.x` with material flag bit 31; an image's texture
streams as the body's own and is drawn once resident. An update lists the parts it draws (`CollectSlotParts`): those shown in the world and, for a
character with a portrait request, the stowed weapon its portrait shows while the weapon is in the hands; a part drawn unlisted would read
a stale record or slot -1. A new epoch or 150 updates trigger a whole walk. Marking one material stale (`CharacterAsset.MarkStale`)
changes the version each character sharing that look checks in `CharState.MaterialParts`, even after an absence. Between whole walks the
renderer checks changed parts and materials and, when the texture cache version changes, characters whose
shown textures may have changed. A bit per texture number modulo 256 filters the latter. Collisions only add checks. Each material
compares its textures' `ImageVersion` against its last check, including after an absence. Unloaded textures retry on a cache change.
Render jobs offer texture needs and mark textures used every 500 ms, within the cache's 2 s idle limit. `CharacterTextureBudget`
commits only on a frame that offered because `Due` and `Commit` read one clock. **Observed** (#1439 log, 4 GB card under pressure): with a second clock
for the commit, runs of commits without offers let the drawn textures pass 2 s idle, and characters drew untextured grey (10555 unloads of 381
textures).
CharacterShaders set0 bindings: bones6, materials7 (persistent), morphs8, previous bones9, bulgeDeltas10; material20 texture
slots. CharacterLayoutTests pins CPU/GLSL layouts. Push depthIndex is near-depth bindless index
for motion,0 otherwise. Camera-relative transforms preserve precision; previous bone/transform
state must match motion history. Skin/body/head/hair/item modes share world lighting/haze.
The colour and motion views use the scene's rotation-only view-projection (`WorldFrame` passes it, jittered and unjittered; the
previous frame's is moved by the eye difference in double), not the world one with the eye's position cancelled afterwards
(`FromOrigin`, still used by the other views): the world matrix's translation already holds the eye's rounding.
**Observed** (sandbox hero spawned at x = -50874, `--upscaler off`, camera locked on the leader at the minimum boom 10, CPU replay of the
renderer's matrix path): the look-at point projected 0.2 px (range -0.07 to +0.32) off the screen centre, a different error each
frame, against 0.000 near the origin; the world matrix applied to world positions steps by 0.25 px. Its previous-frame twin put the same
noise into the characters' velocity (median of a walker's vectors, second difference 0.39 to 0.25 px in x with the rotation-only
matrix). The error scales with 1/boom and with the distance from the origin; terrain and objects still use world matrices.
Head uses UV+(0,1); dye/vest/overlays and cutout rules come from research. Same-instance caster
pass preserves alpha coverage. Face morphs and body shape precede skinning.

### Skin (Meitou `skin` switch)

Faithful lights skin as every surface (`kenshiLight`, the game's deferred pass: clamped N·L). Meitou: Penner's pre-integrated skin
diffuse replaces the sun's N·L on bare skin (`SkinScattering`: a 64² RGBA16F table baked at start-up from the six-Gaussian skin
profile of GPU Gems 3 ch. 14, each layer normalised along the ring; u = N·L, v = √(1/r ÷ 1 mm⁻¹)). Curvature 1/r (read at most 2: **Observed**, the bake saturates on eyelids and creases, whose shadow the table turned red) is baked per vertex at load
(`CharacterContent.MarkCurvature`, vertex colour Z, not on icon meshes, whose vertex colours tint them: mean |Δnormal| / |Δposition| over the vertex's edges, averaged over vertices sharing a position) and
interpolated; a screen-space fwidth estimate was constant per triangle and drew the low-poly facets and outlines in red. At 1 unit = 100 mm (an **Observed** scale, [terrain](formats/terrain.md)), times 30 (`SkinScatterScale`, a look: at true size the
profile barely reaches a face's 5-8 cm radius, terminator red 0.016 → 0.019; ×30 gives about 0.16 and a tail past N·L −0.2). Red, green and blue read the table with the
normal map mixed 0.6 / 0.3 / 0 towards the smooth normal. Only what the table adds over plain N·L is kept (its strongest channel): its loss of red
on the lit side (energy moved into the shadow) turned sunlit skin cyan-grey. That extra light takes the skin's own hue, saturated (albedo ÷ its
brightest channel, squared): red-orange on human skin, amber on hive chitin, teal on fishmen, any modded race its own. Skin share: body-shaded
parts of people (`CharacterShaders.Skin`; not animals; stumps included) whose race has it on, times what vest layers and hair/beard overlays leave
bare. Per race (`CharacterRenderer.SkinRaces`, settings Graphics > Skin, `meitou.user.json` `skinRaces`: only races changed from the default): every
person race of the loaded data (RACE records no ANIMAL_CHARACTER uses, mods included) is on unless RACE `is robot`. World and Meitou
stage (fog distance -3) and portraits (key light, -6); the game's stage and icons keep N·L. Lamps too: the character shader defines `LAMP_SKIN`, and
`LampShaders.lampLight` takes each lamp's diffuse from `lampSkinDiffuse` (the same term, per-fragment inputs set in `main`, one normal for the three channels so the lamp shadows' pass can rebuild it, [render-lights](render-lights.md#traced-lamp-shadows)); the specular keeps
N·L (the `chars2` skin lobe below replaces it). Faithful: push `skinLut` 0, unchanged.
Limits: the sun shadow is not scattered, so the band past the terminator ends at the shadow edge; no back-lit
translucency (ears). The `chars2` switch lifts both (below).

### Hair, cloth, skin and eyes (Meitou `chars2` switch, off by default)

Compared on and off in the studio on 6 race and sex pairs and in the world in one scene (**Observed**; cost not measured). `pc.fill.a` carries the switch; `CharacterSurface` holds the GLSL and adds to `kenshiLight` and `lampLight`, for the
character fragment only, what each light gains (`surfaceSun`, `surfaceSpecular`): the sun's after its shadow, a lamp's as is, the same function for both. World, Meitou stage
and portraits; never the game's stage or the icons.

**Hair**: two Kajiya-Kay lobes over the game's GGX, a sharp near-white one, tighter on dark hair, and a wide one tinted by √albedo (standing in for Marschner's R and TRT; tinted by the normalised hue, black hair turned grey, **Observed**), shifted along the strand only by the texture's brightness: a fixed shift cut the highlight at the mesh's islands, where the tangent's sign changes (**Observed**). The strand is the mesh's bitangent averaged with its up axis (`vColour` outside icons): the screen derivatives of the UVs gave a woven pattern and the bitangent alone showed facets (**Observed**). A hair-mode fragment takes its normal on the side the camera sees (port of KenshiNative's "Hair on the side the camera sees": cards and inward-facing meshes went dark under GI and AO), unless the sun is on the face it would leave: that face is what the game lights, and turning it away put the lock in its own shadow, the black tips against the sun (**Observed**). Such a card keeps 0.35 of the highlight. Animals keep the game's lobe (`CharacterShaders.Strands`).

**Metal** (`surfaceMetal`): a worn item says it in its colour map's blue; nothing marks a robot's body (RACE `is robot`) or a held item without a `metalness map` (scabbards excepted: the `sheath` mesh and the sheathed `mesh` of a record with one), so there metal is what has no colour of its own (saturation 0.35 to 0.7 fades it out: rust and paint are saturated), at 0.65 at most (a robot body: its character's `Metal shine` / 100, 0.65 without one; [characters](characters.md#character-editor)); a held item with a `metalness map` takes the same amount only where the map marks metal, and a worn CHAIN or METAL_PLATE item (ARMOUR `material type`) as much as its diffuse alpha, a painted gloss, says: none below 0.1, all from 0.5 (a wholly opaque alpha counts as none painted). The artists paint a dull plate low: the vanilla plate items' median alpha is 0.07 to 0.37 (Tin Can 0.16, Mercenary Plate 0.09, Masked Helmet 0.31; **Verified**, the diffuse alpha over each item's mesh UVs), so a rough painted helmet is mostly not bare metal. The Advanced materials part `Polished armour` (bit 64, off at start; engine choice) takes that alpha as where only: all from 0.22. An ARMOUR's own `metalness` (a float Meitou reads, 0 to 1; no vanilla record has one; [FCS fields](formats/fcs-mod.md#fields-meitou-adds)) takes the place of the 0.65 on that item, wherever the alpha is above 0.08 to 0.22 or everywhere when it is wholly opaque, and makes an armour of any material type metal; 0 leaves it matte whatever the part; -1 or none leaves it to the estimate. A held item without a map or a prosthetic with its own material (LIMB_REPLACEMENT) is metal only where its diffuse alpha is above about 0.04 to 0.14, an opaque prosthetic alpha counting as none painted; a worn plate's gloss follows the same painted alpha, with the game's own metalness (specular colour from the albedo, diffuse removed); only buildings keep their diffuse (`atmoMetalDiffuse`). Its gloss is raised to 0.45 to 0.9. In the world that goes through the game's own metalness and reflections (`atmoMetalness`); the studio, which has neither, gets a tinted GGX and a mirror of a bright sky over dark ground with a horizon as sharp as the gloss. **Observed** in the studio and at noon and dusk in the world; not under lamps or rain.

**Cloth**: a Charlie sheen (roughness 0.6, Neubelt's visibility), in the diffuse's units, tinted √albedo, at 0.5 × the amount; its visibility is capped at 1, as uncapped and at 0.5 it reached 2 × a dark cloth's diffuse (computed over a sweep of angles); now at most 0.46, 0.27, 0.19 × the diffuse at albedo 0.1, 0.3, 0.6. Data holds no cloth mask, and worn items are matte (`glossMult` 0), so the texture's alpha says nothing. What separates them is the item: ARMOUR
`material type` (CLOTH 1, LEATHER 0.35, CHAIN and METAL_PLATE 0, not ARMOUR 0), per worn mesh and per vest layer (`CharacterContent.ClothSheen`), mods included; `1 - metal`
(the colour map's blue, dyed items) takes out the metal fittings of a cloth item. Sun and lamps only, no sky term.

**Skin** (where the skin switch and the race have it, so robots and races turned off take none of this; severed limbs keep the plain skin; colours are the skin's own saturated
hue, as above). With the cascades: the table's band and the light through a part ask the sun's shadow a second time, where the light went in (`skinSunExtra`: the point moved
towards the sun by the chord 2 r cos θ of a sphere of the curvature's radius, at most 1 unit, plus 0.1), so a body's own shadow no longer ends them and a real caster still does;
a cast shadow's penumbra warms by (√v − v) / 2. With the traced sun (`surfaceSunTraced`): the highlights and the light through a part go into the term the rays shadow; the band
is in that term already and the rays pass a body's own turned facets ([render-shadows](render-shadows.md) "Traced sun"), so no second lookup. Before, the forward pass saw no
sun at all there (the highlights were missing) and the band, asked at the entry point's coarse shadow, filled the shadows of hair strands with red (**Observed**, close-up). Thin parts: the bake's thickness (`MarkThickness`, vertex colour W: a ray straight in, to where it leaves by the back of a surface; **Observed**: curvature is as high on a nose and eyelids as on an ear, which glowed red with the sun behind) under 0.35 units, facing away from the light, passing exp(-thickness / 0.05) (red light reaches some 5 mm in skin; at 0.25 a nose and the eye sockets glowed, **Observed**). The fragment holds the thickness to the bake's 0 to 2: a multisampled target (the water's reflection) shades a pixel at its centre, outside a thin triangle covering only some of its samples, where the interpolated thickness falls below 0 and the term has no bound. **Observed** (#1704's save: Shark at 23:00 in swamp rain, the camera 730 units back at 23 degrees over the pond, people walking on its far side; consecutive ticks): before, white and orange flashes of a few pixels in the water in 14 to 24 of 40 frames, more with more reflection samples (2x fewer, 8x every frame), none with the reflection's characters, Skin or Skin sheen and glow off, or the term zeroed; after, none in 100 frames at 4x and 8x. Before: curvature 3 to 9, facing away from the light, thickness 2 / curvature, passing exp(-thickness / 0.25) (a look,
the idea from KenshiNative's skin3; it measures thickness with a ray, which has no characters here), 0.8 at most. Lamps: the same term through `lampSkinDiffuse`; they have no shadow, so no second lookup and the penumbra does not apply.

**Water beads** (`wetBeads`, the Advanced materials part `Water beads`, bit 32; engine choice, the game has a wet film only): where the weather or the water's mark leaves a surface wet, drops stand on it. The drops are the wet world's ([weather.md "Wet world"](formats/weather.md), `wetDrops`): the character hands it the mesh's own space (`vBind`, the modelled position; the mesh's X and Y axes in the world come as `vAxisX` and `vColour`) times the mesh's scale (`vAxisX`'s length), so the drops stay on the body as it moves and have one size on any mesh. The share of cells holding a drop follows the wetness, less on what absorbs (cloth: the game's absorbance); rain wets what faces up. Not on hair or eyes, not under the water. **Verified** by pictures, t_flats_shore: after a swim (blades, leather, human and Shek skin, the part on and off) and in forced rain (a face at three times 2 s apart: drops grow, run down with a track, none vanishes at once).

**Skin reflection** (`CharacterSurface.skinLight` and `skinMicro`, the `skin sheen and glow` part, 4): one GGX lobe with the height-correlated Smith visibility, F0 0.028 (IOR 1.4), roughness `CharacterShaders.SkinRoughness` 0.5 (physicallybased.info's measured skin; Epic's skin guide starts at 0.4), plus a thin water-film clearcoat glint (`skinWetCoat`, IOR 1.33 / F0 0.02, roughness 0.24, weight 0.12 to 0.38 modulated by moisture noise) when wet. `skinMicro` runs in bind space (`vBind * scale`, 1 unit = 10 cm) after `wetSurface` and before `wetBeads`: multi-scale moisture noise (8.5 cm, 2.8 cm and pixel-faded 1 cm) keeps wet skin's sky-reflection gloss low (~0.14 to 0.21, preventing both `mp_specularity` horizon blotches and a glossy plastic coat on wet limbs) and adds subtle roughness variation (`skinRoughnessBias`); gentle Nyquist-faded bind-space normal gradients add fine micro-grain (0.9 mm) and pores (0.3 mm), relaxing the analytical Kaplanyan pore variance (`0.035` to `0.012`) as pores resolve; and a soft grazing vellus sheen (`skinFuzz`, stronger dry and damped when soaked) adds a subtle rim term in `skinLight` and `surfaceAmbient`. In a light's units: pi squared times the term in the world, pi in the studio. The hooks take the game's lobe off the skin share (`surfaceSkin()`, in `SunHook` and `LampHook`): on skin it is a chalk's width (gloss map 0.08 to 0.23) with an eighth of this lobe's energy, so skin had no highlight. The sky's reflection keeps the game's gloss (at 0.5 it doubled against the reference and drew the sky's shapes on a cheek). A character whose light is gathered gives its sky reflection its ambient's hue ([Characters](render-gi.md#characters)). **Observed** (against a path-traced reference of the same scenes, Blender Cycles with the engine's geometry, lights and per-pixel materials, local tooling not in the repo; the editor's bar at night and an outdoor close-up by day, two scenes only): lamp specular on a lit chest 0.0207 against 0.0187 (0.0056 before), sun specular on lit skin 0.022 against 0.029 (luminance). In the reference the cloth's sheen does not flatten a face in a hood (sheen off: the same face) and the skin's scattering is under a pixel at these sizes (Cycles' Burley radius 4.82 mm is a diffusion length of about 0.2 mm, shadow edges on skin equally wide in both, 23 px), so no screen-space scattering is needed. **Observed** (headless renders in The Hub in forced `swamp rain no wind`, GI off and on, Advanced materials off and on, bare skin, underwear, `Trader's Leathers`, `Samurai Clothpants` and `Samurai Armour`): wet cloth darkens without a plastic/oily sheen, leather takes a modest damp sheen, plate stays glossy, and wet skin reads naturally damp with crisp direct-light highlights and no plastic wrap or horizon blotches.

**Eyes**: the game's eyeball is head texture at gloss about 0.93, a mirror of the specular cube (**Observed** by KenshiNative on its
game data, `docs/features/characters.md` "Eyes"), which `makeWet` pulls towards 0.5 even dry (`absorbance = 1 - 2 gloss < 0`). `eyeOf` identifies humanoid eyeballs
by data (head UV, no skin tone `1 - smoothstep(0.02, 0.12, tone)`, gloss `0.35` to `0.50` — covering `human_male_head_variant5_diffuse_HI.dds` whose eyeball alpha
sits at 135/255 ≈ 0.53 — and curvature `2.5` to `4.0`; **Verified** against all 18 base human/Shek/cannibal head diffuse+mask textures and `human_male.mesh` min 4.02,
`human_female.mesh` min 4.96, `bone_male.mesh` min 4.00, `bone_female.mesh` min 5.57 vs `Stick_person.mesh` max 2.25, keeping hive shells out). Eyeballs always drop
`skin` and `bodyBare` (so skin scattering, pores and wet darkening stay off them regardless of switches). With `Eye catchlights` (part 8) on, `SunHook`,
`surfaceLampSpecular`, studio and `rttLight` cancel the game's low-gloss `sunGlint`, `tracedSun` glint, `lampGlint` and blurred `mp_specularity` `envSpecular`
(which washed pure-black pupils into milky grey under PBR highlights and linear lamps, and `ambientGlossOut` drops the removed `glossTaken`), replacing them with a
bounded tear-film GGX catchlight (`eyeLight`: cornea roughness 0.038 widened by 0.12 × pixel normal variance, F0 0.025, cap 3.5) and a subtle F0 0.025 upper-hemisphere cornea Fresnel sheen in `surfaceAmbient` (`r.y` 0.25..0.65) that leaves the pupil centre clear and dark; `giAlbedoOut` packs
gloss 0.95 for `LampShadowShaders`. Not ported: eyes2's refracted iris and eyes3's drawn iris (needs a per-head-mesh table, against the modded-race rule). **Observed**
(headless native-res close-ups in The Hub by day, facing a street torch at night, and in the character editor bar): pupils stay dark and clear with crisp catchlights
across Greenlander, Scorchlander and Shek faces. Metal shares the shader (untested on macOS).
**Parts.** The `chars2` switch (Advanced materials) has five parts, each a plain on / off row under it on the Characters tab (`CharacterRenderer.SurfaceParts`, saved as `Meitou: <label>`, all on by default; the colour pass's `fill.a` carries them, `surfaceParts` in the shader): hair highlights (1), cloth sheen (2), skin sheen and glow (4), eye catchlights (8), metal on characters (16). **Observed** (offscreen, a plate-armoured arm): metal alone gives the picture of all five there, and all but metal the picture of the switch off.
**Wetness** (the game's, in both looks; `CharacterSurface.wetSurface`, `CharacterRenderer.Soaked`). The original (**Verified**: `deferred/skin.hlsl`, `deferred/character.hlsl`,
`common/wet.hlsl`; the exe's per-frame character renderer update, `FUN_14052c450`): a vertex is wet by `max(z, saturate(x - y of the vertex on the mesh as modelled) * y)`
of a per-character vector (Ogre custom parameter 1, on the body and on every attached item): **z** follows the weather's `wetness` at 0.1 a game second (0 indoors; a roof
counts as outdoors), **x** is 1.1 times the water's depth over the character's place and **y** the mark's strength: while the depth is at least x, x takes it, y is 1 and a
timer is 300 s; else the timer runs down, under 40 s y falls by 1/40 a second, and once y is under 0.9 in shallower water x falls by 1 a second. The fragment then calls
`makeWet` with absorbance `1 - 2 gloss` (a body's times `0.2 + 0.8 clothing`, where `clothing = saturate(vestN.a + 1 - skinToneMask)` treats painted body underwear as clothing,
and painted hair/beard overlays scale wet gloss by `0.4`; `hair_fs` does not call `makeWet`; not held at 0, so where a body's gloss map passes 0.5 the absorbance is negative and
`makeWet` takes the gloss towards 0.5 even bone dry: a skin texture without an alpha channel, gloss 1, ends at about 0.5) and the water's height less the fragment's (edge 0.5): under the water darker, no shine.
Here: the mark is kept per character (`CharState`, the game clock) and rides in the instance flags (height in half units up to 31.5, strength in 32 steps); the weather's share
is the frame's `uWeatherWet.x`, off indoors at once (not over 10 s); the water's height is `uWeatherWet.w`. A character not listed for 60 updates starts again from the water it
stands in. Painted body underwear (`body_mask` red == 0) is also excluded from bare `skin` so it takes clothing absorbance rather than skin shading, and hair cards skip `wetSurface`.
In Meitou (wet world, PBR highlights or Advanced materials), `wetSurface` keeps `makeWet`'s darkening (plus up to 10 % extra damp darkening on bare skin) while capping wet-added gloss by material so PBR highlights and `mp_specularity`
do not turn wet fabric and limbs oily/plastic: cloth and underwear cap at `0.06`, bare skin at `0.18`, leather at `0.20`, metal/plate/weapons keep `0.50`; `clothSheen` also damps by
`1 - 0.7 * wet` when soaked. With Advanced materials the absorbance is also times (1 - metal) and the eye keeps its colour. **Observed** (offscreen, Flats Lagoon, a swim then the shore):
the clothes darker and glossier up to the chest, the shoulders dry. Not ported: KenshiNative's drops and film (a baked drop map, a G-buffer path).
An animal's body takes the whole absorbance (`deferred/creature.hlsl`: `1 - 2 gloss`, no clothing share; `CharacterShaders.Animal`).
The original draws the character editor and the portraits with the same materials, so `makeWet` runs there too, never wet but by the water's height. **Verified** (the exe): the
shared parameter `waterHeightRel` is -1e8 while the character editor is open (`FUN_14082cc10`, the flag of `PlayerInterface::setCharacterEditMode`, 0x1407F4740), so there nothing
is wet: a gloss over 0.5 comes down and a matte body gets up to a fifth brighter; a portrait's node stands at the origin of a scene of its own (`RenderToTextureotron::renderCharacter`, 0x14084B890), under the water's 100, so it is darker (up to
a fifth) and keeps its gloss. Here: `wetSurface`'s branch for the previews; Meitou's studio light takes the gloss only, its brightness is its own. **Measured** (seven portraits of
one save against the `portraits_texture.png` the original wrote, the key light): 0.88 to 1.08 of the original's brightness, 1.05 to 1.26 without the water. **Observed**
(1.0.68, a body texture without an alpha channel): a soft shine in its editor, sharp highlights in its squad bar portraits, as here.
**Face shadows**: nothing to port: KenshiNative's fault was the traced hair's alpha channel, and here the shadow caster cuts by the hair's own `alphaChannel`
(`CharacterShaders.DepthFragment`) and no ray sees characters.

### Precision

Far from the world's origin a float steps by about 0.004 units at 50000 (0.016 at 200000); a character 4 units from the eye moves 1.5 px for one step.
**Observed** in a paused close-up at x 57000 (offscreen frames of the live loop, no upscaler and TAA alike): the character jumped ±2 px every few
frames while the background moved under 0.05 px. Cause: the frame's camera and characters are drawn between two ticks with `Vector3.Lerp`, which computes
a (1 - t) + b t; with both ticks' states equal to the bit the result still landed a step off for some alphas, so a still camera (and a still character) moved
a step as the frame's alpha changed. Everything drawn between ticks now uses `Interp.Lerp` (a + (b - a) t, exact for equal ends): the camera state, the
characters' drawn places and ragdoll bones, trails, wakes, bolts, the characters' sounds and the squad tour. Also: `WorldCamera` forms the eye in double, `Eye` being
its float rounding (every system's origin) and `EyeResidual` the rest, which the characters' colour and motion views take as a translation (`RelativeRotation`),
so an orbit or zoom round a fixed target moves the eye smoothly instead of by steps; the strategy camera's eye clearance lifts the target only for a shortfall
over 0.001 (the ground read under the eye wavers by a few ten-thousandths frame to frame). Every other scene pass follows the same convention: [renderer-native.md "Render origin"](renderer-native.md#render-origin).

The camera reprojection (`Reprojection.ClipToPrevious`: the velocity pass, the upscaler's and frame generation's `ClipToPrevClip`) takes the eye's step with the residuals (`PostProcess.EyeStep`). By the float eyes alone it was off by up to a float step each frame, a pixel or more for what is within 10 units.

### Visibility buffer (Meitou, for crowds)

`CharacterVisibility`, `CharacterVisibilityShaders`; `CharacterRenderer.VisibilityMode`: by the main view's triangles (on past 400 thousand, off again
under 250 thousand: a change of way builds the materials' table anew), or `MEITOU_CHARACTER_VISIBILITY=0` / `1` for never / always. **Observed**
(same measure as the cost below): 1.6 million triangles in a town street 1.75 -> 1.43 ms; 69 thousand in a close-up 0.53 -> 0.65 ms, 53 thousand in the
desert 0.10 -> 0.17 ms. The main view's colour pass split in
two so each character pixel is shaded once (Burns and Hunt 2013, JCGT 2(2)), and the upscalers' motion vectors are read from it; every other view (shadows,
reflection, icons, portraits, stage, hover masks) draws forward. Needs Vulkan with ray query (meshes read by device address), `VK_KHR_fragment_shader_barycentric` and the geometry shader feature
(`gl_PrimitiveID` in a fragment program), and no late-depth discard workaround.
- **Intel**: off unless `MEITOU_CHARACTER_VISIBILITY=1` (`CharacterVisibility.LosesDevice`). **Observed** (VlcekM/MeitouClient#1973, Arc B580, driver
  101.9175): `ErrorDeviceLost` in the id pass or the resolve (the pass markers of `MEITOU_DIAG_FAULT=1` name `characters resolve`) once a crowd turned
  the buffer on, none with `MEITOU_CHARACTER_VISIBILITY=0`. On an RTX 4070 the same crowd with the buffer forced on passes core and synchronisation
  validation with 0 errors.
- **Id pass**: outside the scene's pass, the colour pass's vertex program (plus the instance row) over the scene's depth and its shading rate attachment, with
  the colour pass's discards at the same lookups. Per pixel: row + 1 (0: none), primitive, `gl_ShadingRateEXT` and facing (RG32UI: 8 bytes a pixel, 29 MB at
  2560x1440, held until the post chain's motion pass).
- **Resolve**: one triangle over the scene's colour targets (set 0 adds storage 10 `bulgeDeltas`, 11 the instance rows, and 12 each row's vertex and index addresses). Per
  pixel the triangle's corners by address (`GpuVertex` character layout), the vertex program's
  text on each, its outputs interpolated, then the colour pass's `main` text: its lookups and derivatives are macros (`TEXG`, `DFDX`, `FWIDTH`, ...) that the
  colour pass expands to its original text (the preprocessed program is unchanged) and the resolve to gradients from the triangle: implicit lookups the
  coarse ones, `dFdx`/`fwidth` the fine ones. A hair card's mipmap bias widens the lookup's derivatives (`hairTexGrad`, by 2^bias): a gradient lookup takes no bias. **Observed**: a second texture entry with the bias in its sampler was freed under the records that held it (the cache keeps two entries a texture), and hair drew black whenever the buffer came on.
  Where the colour pass takes a derivative inside a branch the resolve applies the quad rule below: the worn items' blood splatter lookup, and the blood film's
  edge and slope, whose neighbour values come from probes (the colour pass's `main` run up to the film at the quad's three other lanes).
- **Motion** (`CharacterVisibility.DrawMotion`, `CharacterVisibilityShaders.MotionFragment`): in the post chain's object-motion pass one triangle over the motion
  target runs the motion vertex program's text for each pixel's three corners (this frame's and last frame's palettes; the id pass's rows carry last frame's
  matrices) and writes the interpolated motion where the pixel still shows the character (`MotionCamera.ShownGlsl`). Without this frame's ids (the buffer off,
  Metal, Intel) the characters are drawn again with the motion program (`CharacterRenderer.RasterMotion`). **Observed** (RTX 4070, both written into one target
  in the same frame, 2500 against 2500, 11 frames): the drawn motion limited to the visible surface differs by more than 0.1 px on at most 22 of 655,000
  character pixels; as it is drawn (within 0.002 of the depth + 0.05 units) a hidden layer drawn later overwrites 1 to 2 % of them. Cost there at
  1286x712: 7 to 16 ms of GPU time and 4 ms of the render thread for drawing them again, about 1 ms from the ids.
- **Observed** (RTX 4090, same-frame captures of both paths): an implicit lookup's level of detail is the coarse derivatives' (gradients from
  `dFdxCoarse` matched the implicit lookups bit for bit on 99.1 % of a close-up's character pixels, from `dFdx` on 91 %); `dFdx` is `dFdxFine` and `fwidth`
  the fine one (replacing them changed no pixel); inside divergent control flow a derivative is 0 for every lane of a quad unless all four lanes took the
  branch (the blood film's: 0 on all 578 lanes of partly active quads, non-zero on 2068 of 2360 in whole ones); a text edit that leaves a program's meaning
  moves about 11 % of character pixels by rounding.
- **Observed** cost (2560x1440, paused, alternated in one session): a dome lit by lamps, characters stage 6.2 -> 2.1 ms, frame 32.4 -> 28.4 ms (about one
  triangle a pixel: the colour pass shaded quads of tiny triangles and hidden surfaces); the studio close-ups (`studio view 5 2 11` and `5 0 5`,
  large triangles) 0.55 -> 0.61 and 0.80 -> 0.85 ms: the id pass and three corners a pixel cost more than the quads saved.
- **Observed** picture: not bit-identical. The resolve interpolates its inputs itself, so most differences are a float's last bits (median 0.07 % of a
  pixel's value: the close-ups 1 % of character pixels a level of 255 off after a tone map, a handful more, none over 15; screenshots within the
  temporal floor). Steep functions of them (the blood film's edge, its slope's normal) make about 300 pixels of the dome scene's 830000 differ by more than
  8 levels. Not emulated (gaps): derivatives after a cut-out's discard, in the skin's light-through shadow, at the traced sun's boundary and in the wet
  beads (all where part of a quad left early).

- **World vs studio/portrait/icon split:** world character colour programs and `CharacterVisibilityShaders.ResolveFragment` define
  `CHAR_WORLD_ONLY`, compiling out the studio (`studioShadow`/`studioSky`/`studioOcclusion`/`studioAmbient`), portrait/editor (`rttLight`) and
  inventory-icon (`rtticons`) lighting paths; `_portraitProg` compiles without `CHAR_WORLD_ONLY` on first portrait/icon/editor draw. Both paths
  also select `LightingMode` (`Full` / `NoProbes` / `Lean`).

### Depth prepass (Meitou, forward draws)

`CharacterPrepass` (`MEITOU_CHARACTER_PREPASS=0` draws without it), `CharacterRenderer.PrepassWanted`. Because `CharacterShaders.Fragment` contains
`discard` (and on Metal writes depth itself via `IGpuServices.DiscardNeedsLateDepth`, [metal-backend](metal-backend.md)), hardware Early-Z cannot reject
occluded character layers during forward rendering, so every overlapping layer (a body under its armour, a tight squad behind the front character) was shaded
in full whenever the visibility buffer was off. The main view's forward colour pass (not the depth, motion, id, hover or portrait passes) draws first the
characters' depth (`CharacterShaders.PrepassFragment`: the colour program's discards mirrored, no shading, the rasterizer's depth), then the colour program
without the late depth, no depth written, and on Vulkan `layout(early_fragment_tests) in;` with depth `Equal` (`SceneCompare` on Metal): only what lies at
the prepass's depth is shaded. The two pipelines' depths must be the same: the vertex program's position is `invariant` (MSL `[[position, invariant]]`, its library compiled with
`preserveInvariance`). **Observed** (M6, Metal, 1080p High, paused): a depth bias of 4 units with slope 4 instead let heads through their helmets;
without invariance a near-clipped plate dithered away, and with the prepass's depth written by its fragment program (`gl_FragCoord.z`) a skin-and-chain
pair did. With both in place, prepass on against off in one launch (20 characters in open desert at (36282, -50663), 10:18, 7 views from zoom 15 to 689): at most 64 of 8.3 M pixels differ.
The chain mail's clip cut-outs show the skin under them as without it (the discards reject before the rasterizer's depth is written).
- **Cost** (**Observed**, same session, on against off in one launch; two launches, the squad's idle poses differ between them): the squad at zoom 689
  116-118 -> 123 frames a second, zoom 100 68-80 -> 84-104, zoom 40 44-51 -> 68-86; 8 characters on open ground at (-11270, 24317), 11:00, zoom 31: 99 -> 106. The characters' colour pass
  at zoom 40 was about 11 ms (a flat-colour program instead: 44 -> 90 frames a second), 4 ms of it the late depth alone.

### Look bulges (code mods, GPU delta arena)

`CharacterBulgeArena` (`src/Meitou.Game/Rendering/Characters/CharacterBulgeArena.cs`) bakes code-mod look bulges (`LookExtras.Bulges` from editor rows and `ModLookBulges` simulation layers, [modding](modding.md#look-bulges)) on the GPU into 16-byte per-vertex deltas (`uvec4`: 3 float bits of bind-space position offset plus octahedral-packed deformed normal with `0x80008000u` untouched sentinel) instead of duplicating whole meshes on the CPU. Unbulged characters keep the exact legacy path: 0 bytes allocated in `CharacterBulgeArena`, 0 compute dispatches, `BakeBulges` returns immediately while `!AnyBulgedAssetBuilt && Bulges.Entries == 0`, and shaders execute one bit test (`(morphBase & 0x80000000u) != 0u`, `CharacterShaders.BulgeDeltaBit`).

- **Order and shared math (engine choice):** `CharacterBulgeArena.Kernel` applies face morph deltas from `MorphArena` before stepping sequentially through the placed bulges (`BulgeSequence`), using the exact analytic Jacobian (Sherman-Morrison rank-1 inverse transpose) for deformed normals. Applying face morphs before bulges ensures cheek, jaw and chin bulges follow the sculpted face cleanly and lets every downstream pass read one combined delta slot in O(1); torso and limb vertices carry no face morphs, so both orders are identical there. `ArmourClipFix` still runs on the base mesh during preparation before GPU bulges. CPU preparation and pick-box displacement share `OgreMeshBulge.PreparedBulge` (`OgreMeshBulge.Prepare` / `Displace`); the GLSL kernel is a deliberate GPU mirror pinned against CPU `OgreMeshBulge` on real meshes by `CharacterBulgeGpuTests`.
- **Pass coverage and pick-box approximation:** Every character vertex reader consumes `MorphBase` bit 31 and binding 10 (`bulgeDeltas`): main colour pass, Metal depth prepass, five sun shadow cascades, see-through pass, motion vectors, visibility ID and visibility resolve (one O(1) delta lookup per corner instead of evaluating bulges 3x per pixel), ray-traced shadows and GI surfels (`TracedCharacters.SkinIndexed` on Vulkan, `MetalTracedCharacters.Skin` on Metal, and `CharacterLightShaders.Gather` binding 22), squad/conversation/trade/record portraits, editor stage, hover masks, and item icons (fallback binding). On the CPU, `CharacterBulgeArena.ExpandPickBoxes` approximates bulged bind-space pick boxes by sampling a 5x5 grid per box face plus bulge centres and forward points (pre-filtered by per-box AABB overlap) before `AddSwayColliders`, keeping mouse picking, `CharacterIk.LowestFootVertexY`, gear sway colliders, water capsules and culling radii conservative without reading moved vertices back from the GPU; peaks between surface samples can be missed slightly (engine choice). Part reach tests expand bind bounds by the morph set's actual maximum delta length (`CharacterAsset.MorphMaxDelta`) rather than a fixed guess, and `NeckCap` is marked `Shared` so it bakes with the body.
- **Memory bounds and editor drag (engine choices):** Lazy-allocated `BufferArena` starting at 4 MB (fits a small squad or editor scratch ring without an immediate grow), doubling up to 64 MB on discrete GPUs (~110 unique clothed humans) and 32 MB on integrated GPUs (~55 unique clothed humans, keeping low-memory 8 GB systems safe). Steady-state bulged entries share slots across identical `(PartGpu, MorphBase, BulgeSequence)` keys and refresh in O(parts) via `BulgeBinding`. Idle entries sweep every 30 frames (amortising dictionary scans) and evict after 180 frames (past `TracedCharacters.KeepFrames = 120`, so ray-traced skins never outlive their delta slot), tightening to 16 frames above 75 % capacity (leaving 25 % headroom before hitting hard LRU eviction). Deferred frees track `_pendingFreeBytes` so LRU skips extra eviction while earlier frees are still awaiting in-flight frames. Live editor slider glides (`CharacterRenderer.ApplyBlend` / `CharacterBulgeArena.BlendBulges`) write into a rotating `max(FramesInFlight + 1, 3)` scratch ring (minimum 4096 vertices per slot, matching a head or garment without churning on first resize) with zero arena growth.
- **Parity (`Verified`, `CharacterBulgeGpuTests`):** GPU compute output matches CPU `OgreMeshBulge.Apply` on real Kenshi meshes (`human_male.mesh`, `human_female.mesh`, `Drifter_Coat.mesh`) across outward, inward, directional, all-round, stretched, bone-aligned, and folded face-morph-plus-bulge head cases (max position difference < 1e-4, min normal dot > 0.995, 0 Vulkan validation errors). All Vulkan shaders and MSL translations are pinned by `AllBulgeShadersCompileForVulkanAndTranslateToMetal`. **Metal:** MSL translation and `-p:MeitouMetal=true` build verified; runtime rendering untested on a Mac.
- **Measured performance (`Observed`):**
  - *Micro-benchmark* (clothed human: `human_male.mesh` + `Drifter_Coat.mesh` + `Drifter2_pants.mesh`, 35,706 verts, 28 bulges across 14 zones): RTX 4060 CPU `OgreMeshBulge.Apply` 20.97 ms median vs GPU drag 0.031 ms GPU / 0.038 ms CPU submit (120-frame drag arena flat at 4.00 MB; 150 clothed chars sharing 20 profiles 12.58 MB used in 16 MB alloc, 24.0 us steady-state CPU; 150 unique chars capped cleanly at 64 MB, 342 entries, 0 steady-state re-bakes). Intel UHD Graphics (Core i3-1115G4) CPU 22.24 ms median vs GPU drag 0.511 ms GPU / 0.024 ms CPU submit (4.00 MB flat; 150 unique capped at 32 MB, 166 entries, 0 steady-state re-bakes). Unbulged 150 chars allocate 0 B and 0 dispatches.
  - *3x interleaved `PlayBench` (`settle,idle,orbit`, Intel UHD Graphics `--low-end`, 1080p):* vanilla mid-game save (no mods) flat within run-to-run noise (medians before -> after: settle p50 45.0 -> 43.6 ms, p95 58.3 -> 59.1, p99 631.3 -> 275.8, stutters 5 -> 4; idle p50 42.9 -> 42.6 ms, p95 47.2 -> 46.4, p99 53.0 -> 48.4, stutters 0 -> 0; orbit p50 44.3 -> 44.7 ms, p95 52.3 -> 53.4, p99 79.4 -> 103.1, stutters 1 -> 3; total 631 -> 633 frames, 7 -> 7 stutters). Populated town save with a test mod shaping 213 humanoids across 18 profile buckets: settle p50 46.7 -> 47.8 ms, p95 142.1 -> 89.7, p99 808.1 -> 330.9, stutters 7 -> 5; idle p50 44.9 -> 44.2 ms, p95 50.3 -> 49.9, p99 53.5 -> 53.1, stutters 0 -> 0; orbit p50 43.0 -> 43.5 ms, p95 50.5 -> 51.4, p99 60.2 -> 67.0, stutters 1 -> 2; total frames 584 -> 624, total stutters 8 -> 7, managed allocations 1,667 MB -> 939 MB (-44 %, settle 107 -> 27 MB/s).
  - *3x interleaved `PlayBench` (RTX 4060 `--headless`, 1080p, visibility buffer on for crowd):* ran with unrelated concurrent host load that inflated CPU frame tails on both sides; GPU stage times stayed flat (vanilla idle GPU 7.1 -> 7.0 ms, total 1,004 -> 1,007 frames; crowd idle GPU 8.4 -> 8.4 ms, total stutters 59 -> 50) while shaped-crowd managed allocations dropped 60 % (2,275 -> 901 MB, settle 129 -> 34 MB/s) and character mesh count dropped from 486 (91.6 MB) to 146 (22.5 MB).

## Content, LOD and memory

`CharacterContent` owns buffers/textures/morph arena; worker fetching/preparation precedes render
uploads. While a look waits for upload budget, a weak entry per appearance keeps its worker or the result that all its meshes were ready.
A mesh eviction, changed fitting settings, a different close-up mode or a new requirement for fitted hair forces a fresh check.
Building the look consumes the entry. Retire uploaded content after GPU consumers.
`CharacterTextureBudget` shares mip/VRAM pressure policy and the GPU mip feedback ([render-objects](render-objects.md#shared-texture-images);
recorded in `CharacterVisibility.Resolve` and on the forward colour frames that sample it); unavailable content uses a stand-in. Characters
behind the pre-warm cone or in a closed interior beyond 8 m keep their textures at a coarse need (`1e6f`) and refine off screen before they
come into view (**Observed** RTX 4090, The Hub `--crowd 50`: 264 MB, no pop-in). A portrait and the character editor's stage ask for the levels
their own picture samples (`RequestPortraitTextures`, `RequestStageTextures`, `MipStreaming.OffscreenNeed`), whatever the world's feedback says;
a drawn portrait keeps its picture, so the world drops them again. Over 90% of the cache's mark it coarsens from
the far end (engine choice): a part used farther than the `Pivot` distance offers its need (distance over texel size) times distance / pivot (a
level per doubling past it, at most x512); the pivot starts at the farthest user, comes in by 1.6 every 500 ms but never nearer than the nearest, holds
between half and 90% of the mark and goes out by 1.2 under half, off once past the farthest. In distance, not need, so every part of the nearest
character keeps its levels whatever its texel size. One factor on every need would take as many levels
from the nearest characters as from the far ones, whose textures sit at the 512 floor already (#1698). The statistics line shows `texture pivot`.
Loading readiness includes used textures deferred by memory pressure, not just queued decodes/uploads, but not the governor's coarser
replacements (`WorldTextureCache.AwaitedCount`: the finer image is drawn until one lands). Under the loading screen (`CharacterRenderer.Covered`)
textures upload and appearances build for up to 16 ms a frame instead of the play budgets.
A game's loading screen waits for requested portraits and every look within `LoadingReach` (3000) of the camera's focus, so those are built whatever the eye's draw reach
and tiny-cull; building only the eye's reach left looks waited for but never built (the screen stayed up).
Content the VRAM guard holds back is waited for until its pressure has lasted 5 s in all (`SceneTransitions.GuardWait`, engine choice), breaks
left out: a pressure may end after 4 s and begin again with the next refused texture, so counted without a break the wait could go on for good.
The character editor's cover then waits for the looks alone (`CharacterRenderer.LooksPending`) and, up to 15 s of pressure (`BarWait`, engine
choice), for the bar behind it, whose ground may never be laid out past the budget: the editor then opens on its stage.
Each level's triangles are put in `TriangleOrder`'s order when a mesh is prepared (after the disk cache; a permutation, so the picture is the same). A GPU shares a
vertex only within a batch of neighbouring triangles (32 vertices and 96 indices are assumed). **Observed** (RTX 4070, 2500 against 2500, 22 million triangles in view):
the lists as they came ran 1.46 vertices a triangle by that measure, ordered 1.10; the characters' GPU time went from 9.3 to 7.6 ms. The id pass there is bound by its
triangles and vertices: 6.4 ms with nothing rasterised, the same with a pixel program without discards or a vertex program without the outputs it does not read.
Worn items on the body's skeleton start their levels twice as far as the body (`WornLodScale`), so the body does not show through cloth at range (#1524; **Observed** report, not tested in game). Generated four-level reductions are always enabled; their index lists are cached on disk (`%LOCALAPPDATA%\Meitou\charlods`, keyed by the parts'
vertices and indices, radius and settings; `--no-load-cache` bypasses it), as building them is most of a mesh's preparation; with 100+ characters drawn in the world, pose rates fall with the character's size on screen
(its diameter in pixels at the view's projection, so resolution and field of view count and big animals keep their rate farther): 100 px and more every
frame, then at most 30/15/7.5 poses/s below 100/50/25 px (in time, the game's animation clock, each on its own phase); at most 48 characters, the largest first,
take the full rate by size, the next ones at least 30/s (`CharacterRenderer.PosePixelSteps`, `FullRateBudget`; engine choices). `CharacterInstance.FullRateAnimation` bypasses
the throttling for presentation actors, the first 10 of the player's characters (squad bar, then the
other squads in order) and the first selected one (`PlayerInterface.FullRateCharacters`). Shadow LOD doubles choice with cascade floors.
A character that cannot show (`CharacterRenderer.Shown`: its sphere, its shadow swept from the light, its water mirror image all outside the view; no portrait) is not
posed at all, its held palette still drawn (far cascades are reused for up to 32 frames), and is posed without motion the frame it returns; its parts are placed only when a view draws it after all (`CharacterRenderer.Place`); the host fills no poses or
ragdoll beyond the draw distance + 2000 (`InReach`): it lists those in `CharacterDrawList.Distant`, once a tick, which the renderer scans only when it changes (looks to build, kept-point textures). Engine choices. **Observed** (a scene of ~1000 characters, ~400 in reach, ~280 of them off screen).
F11's characters line counts what the last colour view culled in (frustum and fog only: those behind terrain or buildings and sub-pixel ones count too);
its `[ ] boxes` checkbox outlines those over everything (`CountedBoxes`).
Clamp stored bounds to real mesh extent. Animation rendering does not independently integrate
walk-loop root movement; simulation owns relocation. Quads/morph and motion buffers retain
correct previous-frame data across skipped poses and content changes.

### Tiny characters (Meitou engine choice)

The original draws every character within its distance, a gigantic race out to 7x it, however small it shows. Meitou does not draw, pose or build one whose
projected height (`asset.Height x scale`, over the distance to the eye, in render pixels: `LodPixelsPerRadian` follows the render size, so before the upscaler) is under 1.5 px,
and draws it again from 2.0 px (`CharacterRenderer.IsTiny`; the hysteresis keeps one at the edge from flickering). A look not built yet is judged by the tallest asset built
for its body mesh, so the first of a body mesh is still built. Never the player's characters, a portrait's, a hidden one, nor a look wanted by a kept point. It leaves the live list, so
no shadow, motion or reflection pass sees it either; the simulation, the host's lists, sight, sounds and selection are untouched (picking reads the live list: a speck is not clickable).
**Observed**: far giants of a mod-heavy install cost 0.6-1.2 ms a frame in a camera flight before this.

### Bone anchors (Meitou engine choice)

`CharacterInstance.Anchor` (`CharacterAnchor`: carrier key, bone name, offset and rotation in the bone's frame) places a character's node on another character's bone as that one is drawn in the same frame: node position = the bone's world position + (carrier rotation x bone model-space rotation) x offset x carrier size, node rotation = carrier rotation x bone rotation x the anchor's rotation. The anchored character keeps its own size, pose, gear and bounds. `PoseLive` poses every character first, then `PlaceAnchored` moves the anchored ones (world matrix, bounding sphere, motion vectors) and places their parts; a carrier whose pose is held by the thinning anchors on its held palette, and an anchored carrier is placed before what it carries (4 deep). While the carrier is not drawn in the world that update (out of reach, hidden, look not built) or lacks the bone, the instance's own `Position` / `Rotation` draw it; they always feed the gather's culling. A carrier with swaying gear has a doubled palette (`CharacterAsset.SwayPalette`), the rig's bones first; the anchor reads those (#1617). Used by the shoulder carry ([carry-loot](game/carry-loot.md)); code mods set it through `CharacterCold.DrawAnchor` ([modding](modding.md#registration-surface), issue #602). **Verified** (throwaway check, male skeleton, 40 clips): the anchor's node equals the simulation's `CarryPose` placement within 0.01 units; not seen in game.

`CharacterInstance.BoneMeshes` (a code mod's `BoneMesh`, issue #740) uses the same placement for a rigid mesh: `CollectBolts` puts the mesh's origin at the node the bone, offset and rotation give on the character's drawn palette (after `PlaceAnchored`, so a rider's mesh follows the rider) and sizes the mesh with the character. It is a loose debris mesh like a stuck bolt or a held limb: the mesh's own material, a stable debris id for motion vectors, no shadow, no hover outline or picking. Left out while the character is not posed in the world or lacks the bone.

### Gear sway (Meitou `sway` switch, optional, off by default)

The original's hanging gear is rigid (**Verified**, decompile: the three callers of `Entity::attachObjectToBone`, `FUN_14052bfa0`, `FUN_14052d480`, `FUN_1400f8e10`, attach at
the `.phs` point's fixed offset and discard the returned TagPoint; the exe has no other TagPoint import; **Observed**: no sway, jiggle or dangle strings, and the rigs have no gear
bones), and a backpack is a worn mesh skinned to the spine (**Verified**, the CONTAINER meshes of `data/items`: 83 to 100 % of their weight on `Bip01 Spine1` / `Spine2`, the
rest on the clavicles, upper arms and neck along the straps).

Meitou (`GearSway`, `CharacterRenderer.Sway`), common to both: a hanging mass is a point on a damped spring toward where the pose holds it (damped against a low-pass filtered
and angular-rate-capped copy of the posed tip's velocity, `State.RestSpeed`, so steady walks leave no lag while single-frame pose seams, IK adjustments or small `dt` jitter do not
whip the spring), kept at its lever's length and within a largest angle of the posed direction (removing outward cone velocity without substep-dependent halving, and orthogonalizing
the body-side wall tangent to the lever sphere), stepped at 120 Hz or finer in game time (`MotionClock`:
the game clock plus the tick fraction). The lever stepped is the equivalent pendulum's, `(k² + l²) / l` capped at `20 × radius` with `l` from the pivot to the mass's centre and `k` 0.58 of its radius
(`GearSway.Pendulum`): a long thing held near its middle hardly swings without losing float precision. At rest again after a first pose, a snap back on screen, a gap over 0.25 s or a pivot jump over 6 lever
lengths (capped at 80 world units); off for animals, portraits, ragdolls and characters under 40 px tall.

- **Weapons** (1.6 Hz, damping ratio 0.3, 22° at most along the body, never past the posed place towards the wearer and 6° at most away from it; towards the wearer is from the pivot to the bone, across the lever, so it follows the trunk's lean without lever-length float cancellation; swinging both ways a long weapon on the back went through the back and the legs, **Observed** by the user): each weapon point other than `hands` (`hip`, `back`, `back2`) is a sway group (`CharacterAsset.Sways`). Its pivot is where
  the gear lies against the wearer (`HangSways`, in the binding pose): the place on the gear's long axis (through the point and the centre of the group's largest part, over that
  part's length) nearest the bone the point is on (the belt, for a hip point) or, for gear that passes a shoulder joint within 2.5 units (a weapon across the back), nearest that
  shoulder: hung from the middle of the back, a blade the hips pushed out turned its upper end into the shoulder (**Observed** by the user).
  Before the swing the gear is turned out of the wearer (`GearSway.PushAngle`, smoothed and slew-rate-limited by `GearSway.SmoothPush`): the pelvis, thighs and calves are capsules from the body's own boxes by bone
  (`AddSwayColliders`, `SwayCollider`), the gear its span along its axis with half its box's least side; it turns about its pivot, away from the bone it hangs from, by the
  least angle up to 40° minimizing penetration plus an angle penalty (`0.6` model units/rad, including staying at `0°` so a shallow graze against a folded sitting/kneeling leg never
  snaps out to 40° for negligible gain) that gives it the clearance it has in the binding pose (at most 0: gear placed touching a limb stays so), and the swing hangs from there. The pose
  fixes the gear to one bone and the others move into it: a long blade on the back went through the hips and the legs in a stance that pushes them back, in the original
  too (**Observed**, a user's save, four views, sway off against on: through the trousers off, along the buttock and thigh on, the guard in place at the
  shoulder). The point itself is the weapon's grip, which a hip point holds out in front of the hip: turned about it the sheath left the belt. The swing turns every part of
  the group about the pivot. **Observed** (sandbox, a staff at the hip, run and turn, sway on against off on the same paused frames): the difference is a wedge with its tip at
  the hip.
- **Backpacks** (2.2 Hz, damping ratio 0.45, 7° at most, never past the posed place towards the wearer's back): a person's worn mesh in the backpack slot is baked when it is
  read (`GearSway.BakeMesh`, a mesh cache key of its own). Each vertex gets a hanging share from its place in the binding pose: 0 in front of the shoulders' line (the clavicles' Z
  plus 0.2 units), 1 behind the back (that line minus 0.9; the human bodies' backs are 0.75 to 1.2 behind it at the shoulder blades, **Verified** on `human_male.mesh` and
  `human_female.mesh`), smooth between, and 1 above the neck's base plus 1.2 (a frame's canopy). Its bones are split by that share between the rig's and their copies (the same
  handles plus the bone count; a vertex on three bones or more takes all or nothing: it has four slots). The asset's palette then holds every bone twice
  (`CharacterAsset.SwayPalette`, `PaletteCount`), the copies being the bones after a turn of the mesh about the pack's pivot (on the back plane, at the height the straps go
  over the shoulders), so at rest, in a portrait, a ragdoll or with the switch off the copies equal the bones and the mesh is skinned as the file has it. The straps on the chest
  stay; over the shoulders they stretch. Not baked: a mesh with under half its vertices hanging or whose hanging weight is not 75 % on two bones (a coat in the backpack slot),
  a lever under 1 unit, a rig over 128 bones or without the clavicle and neck bones, animals' bags. **Observed** (sandbox, Wooden Backpack, same method): the frame shifts a few
  pixels on a turn and a stop, whole; sway on and off at rest differ by no more than two captures of one frame do.

Not built: cloth, hair, shields on the back as separate groups.

### Dynamic hair fitting (Meitou `hairfit` switch, on in Meitou look, off in Faithful)

In the original (`fcs.def`), hat-slot `ARMOUR` defaults `hide hair` to true and removes the character's hair mesh and scalp overlay completely. `CharacterAppearance` keeps `Hair` null as in vanilla while storing `HiddenHair` and `HiddenHairPart` when a hat hid it. Headgear made with `hide hair` set to `false` (by the base game, such as the Bandana, or by the mod that defines it, such as a helmet with ear slots for a mod's race) is skipped by `HairFit.IsCandidate` without building an SDF, leaving its visible `Hair` untouched across all headgear shapes. Headgear made to hide the hair, which another mod changed to show it, was not shaped for hair, so it is fitted like any other (`GameRecord.GetMadeBool` keeps the value a record was made with). With `HairFit.Enabled` (Graphics → Characters "Dynamic hair fitting": `Vanilla Hair Culling` vs. `Dynamic Hair Fitting`; toggling evicts the entries it fits from `CharacterRenderer._assets` and redraws portraits live), worker threads classify each such hat in `Head`-bone local space (`HeadgearSdfBuilder`, cached per headgear/body/head origin):

- **Full enclosures** (`FullEnclosure`, covering all three anatomical zones around the skull centre — upper cranium, lower face/mouth/chin below goggles and brims, and rear/lower occiput — or carrying optional FCS bool `force hide hair`): fall back to hiding hair completely under `HeadgearHairMode.Default` (keeping `Hair` untouched if force-shown via `HeadgearHairMode.Show`). Hats with eye goggles (Ashland Hat), bare-chin wraps (Ninja Mask), and open-back face masks (Skeleton Mask) stay in `CrownOrHood` / `FaceAccessory`.
- **Crowns, hats and hoods** (`CrownOrHood`): build a `40×40×40` head-local SDF inset by 0.10 model units (1.0 cm at 1 unit = 10 cm) with analytic radial exterior extension beyond the voxel box (so tall mohawks, spikes and large pigtails compress cleanly while hanging ponytails below open rims stay untouched) and retain the headgear's triangle grid and compact shell bone skinning for exact shell checks and weight conformity. `HairDeformer` projects intersecting hair vertices inside the exact shell and SDF cavity, clamps them outside the wearer's exact morphed head skin (`HeadSurface.FromBody`, 5 mm clearance, preserving embedded scalp roots; tucking to `2.2 mm` inside the shell and down to `-8 mm` beneath occluded skin only where a broad flush `CrownOrHood` shell covers at least 3 of 4 tangent probes within +8 mm at ±1.4 cm, so thin goggle straps and overhanging cap visors never push forehead/temple hair into the head), runs a 3-ring post-clamp edge-length-weighted harmonic transition (re-clamping feathered exterior strands outside `HeadSurface`), lifts bowing hair cards over visible foreheads, tucks hair ribbons bridging across curved lower rims, conforms skinning weights of covered and rim-adjacent hair vertices (`<= 2.2 cm` from the shell, fading out by `6.0 cm` plus 4 harmonic edge-weighted rings) to the closest headgear shell triangle's interpolated bone weights so multi-bone long hair deforms in lockstep with helmets and draping coifs across animations and posture sliders while distant hanging tips keep their original skinning, smoothly blends compressed normals, leaves disconnected exterior hair and all UVs untouched, and writes per-vertex interior shadowing AO (`0.62..1.0`) into vertex colour W (`CharacterShaders.HairAo`, sharing bit 19 on `ShadeHair`).
- **Face/eye accessories** (`FaceAccessory`): keep full hair visible with a lighter 0.08-unit clearance margin and capped push.

Deformed hair buffers are cached in `CharacterContent._fittedHairMeshes` by `(hair path, bone count, close-up, headgear path, body path, quantized head origin, quantized head-morph hash)` and retired by `TrimMeshes()`, building reduced levels in memory (without writing per-morph `.mlod` files to `charlods`), with zero per-frame deformation work. `HairFit` keeps headgear SDFs (`MaxCachedSdfs = 128`), neutral base heads (`MaxCachedNeutralHeads = 32`), and morphed head surfaces (`MaxCachedMorphedHeads = 64`) in bounded deduplicated LRU caches cleared on `CharacterContent.Dispose()` (morphed heads also cleared on `ReleaseCloseUps()`). Toggling `HairFit.Enabled` evicts built hatted looks and invalidates pending fetches by version. A look in the world never waits for its fitting: it is drawn with the original's hair (shown or hat-hidden) as soon as its other meshes are ready (`CharacterAsset.HairPending`), its hair is fitted on at most a third of the background workers (engine choice), and the look is then built again with it. Close-ups, the title's and the editor bar's people and unbudgeted renders (stills) wait for it; a loading screen does not. Shared across Vulkan (forward and visibility buffer) and Metal (Metal compiles the same `CharacterContent`/`CharacterShaders` path; Metal runtime untested on macOS).

### Full-body IK and terrain alignment (Meitou `ik` switch, on by default)

Visual only: the simulation never reads it. `CharacterRenderer.Repose` runs it (`CharacterIk`, `CharacterIkRig`, `IkGround`) between
`PoseScratch.PoseDerived` and `PoseScratch.WriteSkin`, so gear, weapons, lamps, carried bodies, gear sway, shadows and trails follow the adjusted pose.
An instance gets it only when its producer asks (`CharacterInstance.Ik`, default off): the world's characters (`CharacterFeed`) and the title's fighters.
One playing a sitting clip of the chair and throne functionalities gets none, in the world as in the editor's bar and on the title: the seat holds the
body, whatever ground is found under its feet (**Observed**: over the step in front of Stack's throne the feet found ground 3.2 lower and High
Inquisitor Seta sat 1.9 inside it, #3511). The pose for resting on the ground (`sitting idle`, which pillows use too) and a clip a code mod sets keep it.
A replacement pose (`BonePose`: a ragdoll, or a code mod's pose modifier) that places the root or the pelvis takes the whole body from the IK by its
weight. One of other bones leaves the hips and legs to the animation and keeps the IK, except in a leg it poses: a bent spine still stands on
the ground (**Verified**, `CharacterIkTests`).

- **Ground** (`IkGround`): captured once a frame on the render thread (`CharacterRenderer.PrepareGround`, used by that frame's update only): the terrain's
  `HeightSnapshot` plus the ready building floors, stairs and map-feature `FloorSurfaces` near the camera target, in a 32 x 32 grid when more than 4
  overlap; the parallel pose workers only read it. Floor triangles facing down or steeper than normal Y 0.35 (walls) are
  skipped. Because Kenshi's building collision
  slabs often sit 0.09–0.54 units above the drawn floor planks (**Verified** against base game `Longhouse`, `Small Shack`, `Snailhouse`, `Storm House`
  and `Stationhouse` meshes), `BuildingFloor` also builds `FloorSurfaces.ForVisual` lazily from upward-facing render-mesh triangles, and `IkGround`
  refines a collision floor hit onto the visual floor when one lies within 1.5 units below or 0.5 above it.
  Where a floor and the terrain or a rock both lie within a probe's reach the higher one is the ground (a ramp's foot runs on under the terrain),
  but not in a room whose interior mask cuts (`WorldObjectRenderer.CutsItsGround`): there the [interior cut](render-interior-cut.md) leaves the
  terrain and the map features out of the picture, and a house sunk into a slope has them over its floor (**Observed**, a headless probe of the base
  game's placements: 3 to 22 units over the Squin bar's floor, and within a standing person's reach of 7.5 over floors in 205 of the 931 standing
  buildings whose mask cuts; the mask meshes take in 87 % of that terrain, seen from above). A character in such a room
  (`CharacterRenderer.Live.InCutRoom`) with a building's floor at least as near its own height as the terrain and the map features there stands on
  that floor (`IkGround.OnRoomFloor`: the simulation stands it on one of them), and its feet, or its body lying down, take building floors and
  stairs alone; a probe past the floor's edge finds no ground. One standing on the terrain or a rock in such a room (**Observed**: the navmesh
  stands people on a rock 30 over the floor in the volume of an Outpost s-IV), on a porch or ramp outside or in the open keeps to the higher
  surface. So does everyone in a room that keeps its terrain in the picture: one without a mask mesh (Metal Warehouse, Dome Ruin, Cannibal Shack,
  Ancient Lab Ramp) or whose mask holds the ground walked on (the Ash Dome Ruins, "Interior terrain" in
  [render-interior-cut](render-interior-cut.md#meitou)).
- **Rigs** (`CharacterIkRig`, cached per `SkeletonRig`): upright `Bip01` humanoids (quadrupeds on a `Bip01` skeleton, whose `Foot` is a raised hock,
  are not), else 2 to 8 legs of 2 or 3 segments found from the bind pose's leaf tips (dropping short non-walking appendages under 30 % of the
  longest leg, such as a Blood Spider's hanging front claws `Hand2..FingerTip2Nub`, and intersecting all legs' ancestors for the common trunk).
  **Verified** against the base game's humanoid and all 32 animal skeletons. Lost limbs are read from the posed segment lengths.
- **Bipeds**: a probe under each foot (35 % toward the toe). Each leg's bind-pose sole clearance below the foot bone is measured once per appearance
  and shape from the asset's skinned part boxes (body, boots, sandals and leg replacements, respecting `HiddenLimbs` and `HideSide`), compensating for
  the 0.23–0.57 unit hover of the original `-(H - 1) x Bip01` ground offset on tall/barefoot bodies (due to `Thigh` Y scale `0.95 x H` and `Foot` Y
  scale `Leg length`) and lifting thick-soled sandals (`minY -0.70`) out of the ground. The height both feet share (smoothed at 6 per second, also
  absorbing small 1–2.5 cm standing-idle hovers common to both planted feet) moves the whole body; a foot's
  own difference is left out under 1 % of the leg's length and followed in full from 3 %, so flat ground keeps the animation's pose bone for bone
  (**Verified**, `CharacterIkTests`). Steps up are followed at once, steps down at about 35 per second. The hips roll with the slope and the spine
  rolls back so the shoulders stay level; the pelvis drops only as much as the supporting leg needs (a leg is never held shorter than the
  animation holds it: the standing idles are at 99.99 % of the leg, where 0.8 % less bends the knee 15 degrees). Legs: 2-bone analytic IK, or
  the 3-bone fold below for digitigrade legs, with a soft knee near full extension and airborne targets blended against the post-body-transform foot; ankles
  tilt with the slope up to 40 degrees only while the solved sole is within 0.8–5 % of leg length of the ground (so feet swinging in mid-air or
  dangling over side slopes keep their animated orientation).
  **Observed** (the Hub, a new game's character idling, the same instant without and with the IK): knees 1.8 degrees without; with it 1.8 on the
  bar's, the Longhouse's and a shack's floors (1.6-3 degrees off level) and 6 on a Storm House's (3.9). Jogging on slopes up to 24 degrees, the
  soles are at most 2 cm lower and 4 cm higher over the ground than over level ground. The female idle holds the soles about 3 degrees heel-up
  (male 0-1), which the IK keeps.
- **Many legs**: a least-squares plane through the feet's ground points (at most 35 degrees) tilts the body, by 0.18 to 1 from the footprint's
  width over the body's height, so tall creatures (Beak Things, Leviathans) stay upright, their neck and head turned back toward level.
  A 3-segment leg is solved by folding the animated pose: one factor scales every segment's angle from the hip-to-foot line until the leg has the
  asked length, then the leg swings onto the target. The length falls steadily with the factor, so the one answer moves with the target, and bend
  planes and spider arches stay the animation's; the bind pose's joints give a straight leg its bend when it shortens. A leg takes up ground it finds
  and lets go of ground it loses over 1/8 s. **Observed** (the base game's skeletons, six clips, slopes 0-30 degrees in 12 directions, 60 steps a
  second, each segment's turn in a step over the animation's): FABRIK, which has several answers, turned a Beak Thing's leg up to 173 degrees in one
  step (56 of 288 cases over 15 degrees); the fold 24 at most (4 cases, legs straightening on a 30 degree slope at a run).
- **Off or faded**: in beds, cages, carried, held or anchored, portraits, the Faithful editor stage (active for standing characters in the Meitou
  editor bar), under 18 px on screen (faded 18-32 px); terrain normals,
  ankle tilt and spine balance fade in over 36-56 px; faded out by a whole-body ragdoll's weight (partial-limb ragdolls such as a crippled leg while
  crawling or a crippled arm while standing leave trunk alignment and non-ragdolled leg IK active) and in water 0.45-0.65 of the body's height deep.
  Crawling, lying and sleeping characters without a whole-body ragdoll tilt up to 45 degrees to the 5-point least-squares ground plane fitted across
  their posed horizontal footprint, seat vertically onto the higher of center ground and the fitted plane, preserve any partial-ragdoll limbs'
  world-space terrain contact (shifting only by their animated socket), and gently flex propped-up crawling spines into uphill slopes (**Verified**
  on flat ground, 17.5° and 31.8° slopes across idle, uphill, downhill and sideways crawling).
- **Metal**: the same code (the shared world frame calls `PrepareGround`); untested on a Mac.

## Animals and portraits

Animal race/body/mesh/fur/clips/size use shared assembly with animal inputs, not human fallback.
Portraits use the same content/shading with a dedicated camera/render target; avoid mutating
world draw state. Asset/appearance failure must not corrupt another instance or portrait.
Portrait cells redraw only when their character, appearance, size, camera serial, swizzle or a *sharper* streamed
texture image (another file, an image where there was none, more pixels) changes, or the look below does; animation and frame counts do not.
The texture cache swaps a character texture for a smaller image of the same file while the characters are far from the camera and back when they
are near (`WorldTextureCache` replacing/refining), so a travelling camera swapped the images of all 15-20 squad portraits together: they all redrew in one
frame, 4-5 ms of GPU each (studio shadow, sky, depth, occlusion, the 1024 px portrait, resolve), a 50-90 ms frame every 0.4-1.5 s (**Observed**, play
bench `settle,idle,pan,travel`, a test scene, Mac mini M6, Medium tier, 1080p native, a Metal System Trace; the log of which `Due` condition fired named the
swapped textures, 182 smaller and 131 bigger swaps in a run). A cell already showing the larger image is not stale (`CharacterRenderer.Sharper`), and
texture refreshes wait their turn like any other draw. **Observed** (same run, refreshes all in one frame -> one a frame): travel frames over 30 ms of GPU
23 -> 0, over 33 ms of frame time 31 -> 8, p99 55.7 -> 29.9 ms, 66 -> 72 fps (one pair; the simulation's own spikes differ from run to run).
The live cells (the squads', trade rows', conversation's: `LivePortraitCells`) are drawn one a frame, as the original's (`PortraitsPerFrame`,
`CharacterRenderer.SelectPortraits`), all at once only under a loading screen (`Covered`, which only the Vulkan loop sets): at about 4 ms of GPU each
enhanced, the squads screen's 256 fill over 256 frames rather than in one. Engine choices: no 1 s delay, and the turn (`PortraitTurn`) takes a new or
changed picture of a character in view in the world (`Shown`) first, then one out of view, then texture refreshes, each in the host's order (the squad
bar first, then the squads in order). A requested cell holding another character's or record's picture (given to another) is transparent, as a never
drawn cell, until its own is drawn (`ClearOtherCharactersCells`); one holding its own character's older picture keeps it. A look change of the
portraits' size (faithful 128 px, enhanced 256 px) clears the whole atlas. The record cells past the live ones (code mods, the editor's grid) draw a new
or changed picture at once. **Metal**: the same code; untested on a Mac.
**Unknown:** a normal map that goes from none to loaded 53 times in the run (the cache unloading and reloading it for the far squad) still redraws its
cells, one a frame. The original is event-driven too, with no periodic redraw (**Verified**, decompile): `FUN_140787550` sets a 1 s countdown on the character (a new request restarts it), `FUN_140788a00` counts it down by the frame time and, walking its waiting characters (a hash map keyed by the character's handle, `FUN_1402b27c0`) in the map's order, draws at most one portrait a frame (`FUN_140414b40`; one
that does not draw stays and the next is tried). Requests come from registering a portrait (`FUN_1404139b0`), the whole world's list on a load (`FUN_1405f5d10` -> `FUN_140412870`), an appearance rebuild (`FUN_140539020`), and attaching or removing an item of some kinds only (`FUN_14052e0f0`, `FUN_14052e290`, filter `FUN_14052dff0`), plus `FUN_14052bba0`, `FUN_140538360`, `FUN_1405334d0`. Meitou has the one-a-frame limit, not the delay (above).
Under the loading warm-up the portraits are requested though the interface is hidden (`CharacterFeed.FillPortraits`): drawn under the cover (one a frame once the warm-up's content is ready, `GameLoop.DrawWorldOrSky`), their pipelines
(the studio's 3 + 10 s with a cold NVIDIA cache, #1857) are not made when the screen lifts, and the bar has its pictures. Metal requests them from the first frame.

### Meitou stage and portraits

`PreviewLook` (set from the world's options every frame): enhanced when Meitou's tone map, grade or
temporal AA is on. The editor stage (stage light unclamped, fog distance -3, platform included) is
drawn into RGBA16F at 2x each way with Meitou AA (1x past 16.6 Mpx); each portrait is drawn alone
into an RGBA16F square scaled with AA up to 2x its cell (512 px with AA, 256 px without). `PreviewResolve` tone maps each sample, averages by
coverage (anti-aliased edges on the transparent background), grades and dithers into the 8-bit
picture. Atlas cells are 256 px apart; enhanced portraits fill them (the original's 128 px were stretched to the
squad bar's 120-230 px from 1080 to 4K lines and looked soft), faithful ones keep 128 px in the corner. Portraits keep the
original key light when `previewsun` is off. **Verified** in Kenshi's `rtt.compositor`, `deferred.material` and `rtt.hlsl`: `RTT_Portrait` resolves through `Deferred_RTT` with its defaults, a key of RGB (0.7, 0.7, 0.7) towards (1, 1, 2), the irradiance and specular cubes, and exposure 0.5; and in the exe's portrait routine: the character's node sits at the origin unrotated and the camera turns round it.
Meitou places it so under the key light and the studio alike, whatever turns the live body (a leaning bed, a carrier's shoulder). Faithful
keeps the original's direct 8-bit stage and 128 px key-lit portraits. Hide hats (Meitou, optional, `HiddenHatLooks`): a look is built again without its hat ARMOUR (`CharacterAppearance.WithoutHat`: hair, beard and the hat's `hide parts` show); On draws it in the world, Portraits only lists it hidden under draw key bit 53 and the portrait requests name that key (both loops).
Studio (`previewsun`, Meitou, on by default; `CharacterRenderer.Studio`): enhanced previews are lit by a fixed sun instead of the key light, the same
whatever the hour. Per view: the character's depth from the sun into a 2048 px map (1024 px for portraits; an orthographic box round its sphere, the
matrix relative to the sphere's centre), its sky visibility from 32 directions of 384 px tiles (12 directions of 192 px tiles for portraits), its depth from the camera, a horizon-based occlusion from that depth (8 directions of 6 steps out to an eighth of the sphere, a fixed
4 x 4 turn the supersampling averages), then its colour in the shader's studio model (fog distance -4): a warm sun (shadowed, 4 x 4 compare, a
normal and light offset of a texel or two), a cool sky over warm sand (the ground's bounce, `studioAmbient`: x2.75, 40 % of it staying however closed the point is, so a side the sun does not reach is dark, not black), the sky's visibility and the occlusion on the sky and bounce only.
The sky's visibility is the large-scale occlusion the hybrid GI gives in the world (a hood over the face): the character's depth from 32 directions of a
Fibonacci spiral over the whole sphere (384 px tiles of one atlas, the matrices rebuilt in the shader), each point taking the share of directions,
weighted by its normal, from which nothing of the character hides it (2 x 2 compare a direction); the screen's occlusion adds the folds at 0.6. The depth draws
are the colour shader at fog distance -5, returning after its cut-outs. The map and occlusion indices and the map's matrix ride the view block's
interior-cut fields (`cutPad`, `cutVolumes`, `cutRanges[0]`, `cutPlanes[0..3]`), which characters never read. The sun: portraits from the camera's
right and front, 35 degrees above the level (the camera is at the head's height: the way to it already climbs); the stage fixed to the character (the shadows stay while the editor's camera turns round it): from the right of its first
view (yaw 0, its front), to the side and about 55 up.
When the driver has no memory for the shadow and sky maps (made on first use), the previews are drawn without the studio and the maps tried
again 5 s later (`StudioMapsReady`); before, a 2 GB GTX 965M at 99% of its budget stopped on the sky atlas (**Observed**, #1477 log).
The stage's platform (`WorldObjectRenderer.DrawStageProp`, the objects' shader, `StudioShaders`) takes the same view: lit by the studio's sun, it
receives the character's shadow and the sky's occlusion round the feet (its `cutVolumes` left 0: the objects read it as their shadow cut; the
centre made eye-relative like its positions). The platform casts too: the host's `StageCasters` draws it
(`WorldObjectRenderer.RecordStagePropDepth`, the objects' shader returning after its cut-outs at fog distance -5) into each studio map's pass
(the sun's, the sky's spiral, the camera's depth), so its planks and pole shade it and the character, and its bulk closes the sky below the feet.
The map is drawn with the camera's levels of detail. Its lookup takes clip y -1 as the first row (the viewport is not flipped). `MEITOU_STUDIO_DEBUG=1`
draws the terms instead (red the sun's share, green the sky's visibility, blue the screen's occlusion). **Observed** (sandbox, `editor` console command, overhead and camera
suns): the hood shades the eyes, the mantle the shoulders under its edges, a held staff the skirt. Not there: bounced light (the sky and the ground's bounce stand in).
Atlas layout (Meitou, 16 x 19 cells): the player's characters take cells 0-269, at least the original's 256 ([ui-screens](game/ui-screens.md#portrait-cells),
"Atlas"; a character past them shows an empty frame) (`PortraitCellTable`: a character keeps its cell after it stops being shown,
and a newly shown one takes a never used cell, else the one shown longest ago, so switching the active squad or reopening the squads screen
finds its portraits already drawn); the conversation window's speaker and player character take 270 and 271 while a conversation is open.
Trade rows and code mods' live portraits draw into the cells no shown character holds (`PortraitBar.SpareCells`). Cells 272-303 (rows 18 and 19)
show
CHARACTER and ANIMAL_CHARACTER records for code mods (`UiNode.Portrait`, [native UI](native-ui.md#layout-input-and-lifetime)) and the debug Spawn
window: `RecordPortraits` gives each record on the interface a cell, kept until another record needs it; `RecordPortraitLooks` rolls the record's
look once on a worker (seed from a hash of its string id, no faction; camera serial from that hash, an animal's a fixed front view, as the race's
`portrait offset` is placed for it; **Observed** in Meitou, whose camera is the original's: at a wide yaw an animal's head lies beside the cell or
outside it) and lists it as a hidden instance at the eye under key bit 52, drawn as any portrait. A record
cell asked for another record whose look is not posed yet is cleared, not left showing the last one. Item icons (`CharacterRenderer.Icons.cs`) are the same: an item's mesh drawn through the item shader into a texture of its own, as a pseudo-instance that the world and shadow views skip;
the camera, lighting and sizes are in [game/ui-screens.md](game/ui-screens.md) "Item icons".
Harness `--crowd` exercises instance scaling; compare pose/upload/draw/shadow separately.
**Observed** human_male:23 poses, no normal offsets,2986/15504 vertices affected, max offset0.18.
**Verified** (`FUN_140071ac0`, `skin.program`; survey 2026-10-21): the game bakes a look's poses on the CPU once (`Ogre::Mesh::softwareVertexPoseBlend`
per non-zero weight into a clone `<mesh>_morph_<n>`, then `removeAllPoses`) and never rebuilds normals or tangents; its vertex programs take no
pose input. No pose in base data (13 posed meshes, 292 poses), installed mods or the Workshop folder carries normals, so the bind normals stay,
as in Meitou (offsets only).

## Remaining limits

Far shadow casters: in Meitou's coarse cascades (`ShadowLod`) a part whose diameter is under one texel
(`ShadowPass.MinCharacterCasterTexels`) casts nothing (hair, beards, weapons, hats); A/B `char-casters`. Release, 400-character
crowd at The Hub: render-thread shadows -0.28 ms (-15 %), 11k of 921k pixels differ by 4/255 or more.
Texture stand-ins: a part whose cut-out texture is still streaming in is not drawn (shadow and motion passes too); the head's
region shows the skin constant and a flat normal until the head maps are resident; vest layers are drawn per ready layer
(`AlphaPending`, `HeadPending`, `HeadNormalPending`, the vest mask).
GPU culling, merged far shadow casters (one skinning per frame for every cascade), tail-mip texture stand-ins and
original animation-update budgets remain incomplete. The `charlod` switch picks the files' own levels instead (Faithful; [characters](characters.md#lod-of-character-meshes)). Tests pin layouts/data; visual parity requires named screenshots across
races, bodies, gear, animals, attachments, motion and shadow views. [bench](bench.md).

**See-through items** (Meitou, a mod's `opacity map`): [render-objects](render-objects.md#see-through-items-meitou-issue-562).

**Gear blood** (Meitou, optional `gearblood`): material flag `GearBloody` (1 << 29) rides in the item's hair fields (colour, scales, blade axis); instance flag bit 30 `WeaponBlood` puts a weapon's colour and amounts in the w of matrix rows 0 and 1, worn items' body amounts in all four as for the body. See [blood-decals.md](game/blood-decals.md#on-weapons-and-gear-meitou).
