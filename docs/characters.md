# Characters and appearances

Original race/loadout/appearance/body/attachment/material research from FCS, .bod2/.phs assets,
binary functions and shaders. Assembly: CharacterGenerator/CharacterAppearance/CharacterShape;
rendering: [character-renderer](character-renderer.md), animation: [animation](animation.md).

## Assembly and generation

Resolve race, sex, body/head/hair/beard, body sliders and clothing/weapon/backpack from record
references and .bod2 overrides. Keep generated appearance/loadout seed separate from per-frame
live stats. Record lists' weighted chances, forced equipment, quality/manufacturer rolls and
race restrictions have distinct semantics; missing references do not imply a universal item.
Worn records' lanterns (and an animal's backpack lantern) become `CharacterAppearance.Lights` and parts held by a bone
([lights](formats/lights.md#carried-lanterns)).
**Original random sequence** (**Verified** by decompile 2026-10-21 unless marked): every draw is MSVCR100 `rand()` (unit `rand()/32768`,
`FUN_1409b1c10`; range `a + unit·(b−a)`, `FUN_1409b1c80`; integer `clamp(a + (int)(unit·(b−a+1)), a, b)`, `FUN_1409b3b40`; weighted pick: one draw, first
cumulative weight ≥ r, `FUN_14006e1a0`), seeded once with `srand(time())` at startup (`FUN_1409b1be0`) and reseeded by world streaming (buildings
`FUN_1405609e0`, foliage cells) and by a face-morph mesh's creation (`srand(FNV-1a-32(mesh name))`, `FUN_14007c070`, only when not cached). So the
original never gives the same people twice: only its algorithm, draw order and distributions can be matched. Draw order of a new character
(`FUN_140581770`): race (one draw unless one candidate) → gender (`female chance`, no draw for a single-gender race) → head (`FUN_14007c880`; a
cumulative pick draws nothing when the list is empty) → head again with the face sliders (`FUN_14007b310`; Face sliders only: no poses, no
colours) → beard (men; no draw for women), hair, hair colour (`FUN_14007adc0`) → body sliders, then body colours, then the skin re-roll
(`FUN_14007b940`, CHARACTERs) → morph index → money chance and amount → bounty, name, personality (`FUN_14062b210`). A list of ranges
(`FUN_14006fcf0`, colours `FUN_140070460`, poses `FUN_140070010`) draws its ungrouped ranges in list order, then once per `random_group` in the
order of a boost `unordered_map<short>` of 16 buckets (bucket mix64(group) & 15; a group in a new bucket goes first, one in a used bucket first in
that bucket's run): human bodies draw group 1 before group 0. Sliders and colours keep separate group maps. The skin re-roll is
`Int(max(min, mid − w), min(max, mid + w))` with w = round(max − min), so it covers the whole range. A morph face's poses come from `srand(FNV-1a-32
(mesh name))` when its mesh is made, so draws after the appearance (money, bounty, name) follow a reseeded or uncached sequence. Meitou (`CharacterGenerator`, `MsvcRandom`): the same generator and appearance order, one sequence per character from its
seed (scrambled, as neighbouring `srand` seeds start alike), equipment after the morph index (backpack, `robot limbs`, clothing, crossbows,
weapons: `setupInventorySections` order, **Verified**), the poses from FNV-1a of race/gender/index; money,
names and personality keep their own per-purpose seeds.

### Random appearance

**Observed** (`data/editor/editor_data_human.xml`): race/gender limits specify `min`, `max`, optional
`mid`, `random_variation` and `random_group`; male height, leg length and hands share group 0.
The generator rolls `round(mid + variation × (2r − 1))`, sharing `r` within each group/category.
Default variation uses the runtime deviation (raw CONSTANTS ×0.5; **Verified** constants-loader
evidence in [character-stats](game/character-stats.md#constants-used-by-this-subsystem)), not the raw field.
Base-game 0.4 therefore gives a ±20% range around the midpoint: human height 92–108, not 84–116.
Explicit XML `random_variation` remains a percentage of the full slider range. Rolls are not
clamped.

**Verified** (compared both gender configs in `data/editor/editor_data_human.xml` and `editor_data_sundemon.xml`):
Greenlanders have six `Skin Tone` stops, from RGB (255, 255, 255) to (67, 64, 69). Scorchlanders use
(47, 54, 59) and (43, 65, 82). Both genders of each race use the same stops. Shek (`editor_data_bone_people.xml`) have the Greenlanders' six.

**Verified** (decompilation: `FUN_1405ebd50` builds the slider, `FUN_1405ea870` → `FUN_14006e340` turns a position into the colour,
`FUN_14006e460` the stored colour back into a position; harness: a Shek's slider ends at 50): a `ColourRange` of n stops is a slider of
0..(n-1)×10; position p is stop ⌊p/10⌋ lerped towards the next by the remainder/10, written as the `Skin Tone` vec3. The shader then takes
1 − that colour (`FUN_140531430`) into the formula below. Meitou (`AppearanceColourRange.ColourAt`, `CharacterDraft.Nearest`) is the same.
**Observed** (#2746: female Shek at 50 in the original's editor and Meitou's Faithful stage): skin about 25 of 255 and darkened horns in
both. The Meitou looks (the bar, the `previewsun` studio) light the same albedo brighter, so the darkest tone reads dark grey-brown there.

**Observed** (Kenshi x64 disassembly: template initialization `@ 140073fb2`, randomizers'
final copies `@ 14007acc2`, `@ 14007bc2d`, `@ 14007bfda`): randomization restores `Posture`
from the appearance template, whose default is 20, rather than retaining the randomized value.
Generated NPCs use 20; authored body files retain their posture.

Parts can have different meshes/skeleton links for male/female/race and slot. Clothing layers,
vests/backpacks, hair-hidden/part-map flags, stumps and missing limbs are not ordinary visibility
checkboxes. Weapon inventory choice, equipped/drawn location and sheath/back/hip attach bone
are separate; .phs attachment points are data. Part scales/transforms must follow skeletal axes.

Worn ARMOUR is drawn from the inventory sections `head`, `shirt`, `armour`, `legs`, `boots` and `belt` (`SavedKit.Worn`); the section follows the
record's `slot` (3 hat, 8 shirt, 5 body, 6 legs, 9 boots, 14 belt). **Observed** (merged data of a modded install): mods put masks, goggles and
robes in slot 14 (845 ARMOUR records, 632 with a mesh), so a worn belt-slot ARMOUR must be drawn like any other (it was dropped until fixed: no goggles
or mask showed). A worn ITEM in `belt` (lanterns) shows its lantern: the light and the meshes of its physics attachment (`Loadout.Carried`,
[lights](formats/lights.md#carried-lanterns)).
A code mod's equipment slot ([modding](modding.md#registration-surface)) is drawn the same way: its ARMOUR as clothing, its ITEM as carried.
RACE `natural armour` (fcs.def "added on top of anything they are wearing") is not drawn: `kenshi_x64.exe` (1.0.65, 1.0.68) does not hold the name
(**Verified**, string search), while it looks the race's other lists up by names it holds (`combat anatomy`, `limb replacement`, `severed limbs`).
No base race fills the list; some mods' races do (#3613).

**Verified** against the merged Skeleton Arm records (`95747-Newwworld.mod`, `95748-Newwworld.mod`) and their Ogre vertex weights.
`ROBOT-ARM_LEFT_Male.mesh` and `ROBOT-ARM_RIGHT_Male.mesh` use the upper arm, forearm and hand on `male_skeleton.skeleton`.
Their ROBOT-LIMBS material uses `Skeleton_MarkII_Limb-Replacer_DIF_HI.dds`. The [Christmas snowman](game/ui-input.md#christmas-special)
poses these meshes once for both the title and the Hub. Its workshop arms remain the fallback.

**Verified** (decompilation, `AppearanceBase::setupItemMaterial` `FUN_140536210`): an attached item without a material record whose type is
LIMB_REPLACEMENT (111) gets the appearance's body material (its textures, skin tone and stat-driven normal blend). The races' stumps
(`Human Left Arm Stump` and the others in `Newwworld.mod`, mesh material `default`, no texture fields) are drawn so; prosthetics have a
material. Meitou: `CharacterContent.ItemMaterial` (they were untextured, white, before). Stumps also get the body blood layer ([blood-decals.md](game/blood-decals.md#on-the-body-and-on-severed-limbs)).

## Shading, poses and LOD

**Observed HLSL** body/head texture layering uses head UV+(0,1), border-black and body normal.wy.
**Verified** (`character.hlsl`, `skin.hlsl`; mesh probe 2026-10-21): the binormal is the mesh's own BINORMAL × the tangent's w (w = 1 for a
three-component tangent). Both human bodies store BINORMAL = cross(tangent, normal); `human_male` has four-component tangents (w ±1),
`human_female` three. Meitou (`Model.Build` `gameBinormals`, characters only): w is set so that cross(normal, tangent) × w is that binormal; worn
items flip their normal map's green (skin.hlsl), so their binormal is the opposite. Albedo is written darkened: × 0.7 for bodies, heads, hair and severed limbs (`character.hlsl`
`DARKEN`), × 0.8 for worn items (`skin.hlsl`); the icons' forward shader (`rtticons.hlsl`) has none. Meitou applies neither (both keyed on `PartMaterial.Worn`).
Worn items (template `Skinned`, `AppearanceBase::setupItemMaterial` `FUN_140536210`) write gloss = diffuse alpha × `glossMult`, metalness = colour
map blue; nothing sets `glossMult` there and `Skinned_FP` has no default, so it is 0: worn clothing is matte (**Observed**: no setter in the function,
no default in `skin.program`). The worn items' diffuse alpha is still a painted gloss map, cloth near 0 and metal bright (**Observed**, `Samurai_d_HI.dds`, `whites.dds`; 66 of 107 vanilla armour diffuses have a varied alpha, 24 are flat), unused by the game; `Advanced materials` uses it to tell plate from cloth. The diffuse alpha is the gloss everywhere else too (**Verified**, `objects.hlsl`, `skin.hlsl`, `character.hlsl` `writeGloss`). Character normal maps hold no hidden channel: X in alpha, Y in green, red a copy of green (**Verified**, channel correlation on 8 `character/skins` normals). No roughness, AO or height map is authored (**Observed**, shaders and channel scan by family). Surfaces cut out by the normal map's alpha (`FeatureAlpha`, `Building_Alpha`, farm plants) are translucent to the sun only: translucency = 1 - (normal alpha - threshold) / (1 - threshold), and a side facing away takes -N.L times it (**Verified**, `objects.hlsl` TRANSPARENCY, `lightingFunctions.hlsl` `CalcPunctualLight`, `deferred.hlsl`; lamps do not pass it); Meitou applies the same in `kenshiLight`. **Observed** (main menu scene, the value displayed): 0 on the bushes, non-zero on a few texels only, so the term changes almost nothing there. Foliage has no gloss or metal data: `foliage.hlsl` forces both to 0. Weapons (and their sheaths, which copy the item's material) read the model record's `metalness map`, red channel (**Verified**, decompile: `FUN_140844030` → `FUN_140446e60` → `FUN_140841a50` binds `metalnessMap` when the field is set; `objects.material` `StaticObject`, `objects.hlsl`); Meitou reads it too (`HasMetalMap`). The colour map is bound only with a `color map` and a dye record (`FUN_140536210`), and vanilla masks rarely fill blue (**Verified**, byte scan of `color map` in the four base files, blue channel of each item texture read: 0 in the samurai, barbarian, police, monk, helmet, coat and fancy-clothes masks; set in `robotmask_metal_hi`, `f_medplate_d5c`, `jacket-trader-01_color`, `cargo01_color`, `fancy-rug_colourmap`): vanilla armour is almost never metal. Items attached with their own mesh (`StaticObject`) keep `glossMult` 1. Lighting (**Verified**, `deferred.hlsl` / `rtt.hlsl`, `lightingFunctions.hlsl`): specular colour = lerp(0.04, albedo, metalness),
diffuse albedo x (1 - metalness), diffuse light x (1 - the specular colour's mean); the GGX Fresnel and Lazarov environment BRDF take that colour.
Meitou: `atmoMetalness` in `kenshiLight` / `stageLight`, set from a worn item's colour map blue; other surfaces stay dielectric
(objects' `metal_map` is not read; **Verified** by byte scan of the `metalness map` / `metalness map 2` values: `gamedata.base` sets none of its 298, `rebirth.mod` 5 and `Newwworld.mod` 7). Objects now read `metalness map` where set (`WorldObjectRenderer`, the game's value), and the optional `objmetal` switch treats 12 named sheet-metal textures (`MetalTextures`) as metal, at 0.3 at most, where they have no colour of their own, the reflections added over the texture's own light (`atmoMetalDiffuse`; **Observed** on 6 buildings at noon and dusk: replacing that light as the game's metalness does darkened them by 13 to 35 %; `metalness map 2` is not read).
Skin tone, body normals/muscle/starvation, hair/beard overlays, dye/cloth/cutout and wet/dust inputs
have separate parameters. Material runtime facts: [runtime-materials](formats/runtime-materials.md).
**Verified** (`character.hlsl`: diffuse × (1 − `skintone` × body mask red); `human_male`/`human_female_body_mask_HI.dds` red: 1 on skin, 0 on the
underwear, 0.75 on the feet islands, palms and hand outlines): a dark skin tone darkens the feet less, so they show lighter, with a sharp line at
the ankle's UV seam. The original shows it too (#1774: a Scorchlander in the harness, the reporter's save); not a Meitou fault.
A race with no body mask takes its skin tone all over: the character material's `maskMap` is `white.dds` until the race sets one (**Verified**,
`character.material`; **Observed**: a Greenlander with both masks emptied by a mod; #4929, a hive race of a mod with a skin tone). Its `headMask` is
too, so a head with no mask glows all over, as below (**Observed** the same way); `Alpha Fish Head`'s black one turns both off.
**Glowing eyes.** The head mask's green is the eyes' glow: `character.hlsl` ("Glowy eyes") writes G-buffer 1's alpha as 0.5 + green / 2 (0 where green
is under 1/255), and the lighting (`deferred.hlsl`, `rtt.hlsl`) adds albedo × (alpha − 0.5) × 6.4 after the light, so albedo × 3.2 × green at any
hour, brightest against a dark night; the inventory icons (`rtticons.hlsl`) have none. Only the Scorchlanders' masks fill green
(`skins/sun/human_male_head_mask_eyes_HI.dds` and the female one, set by `rebirth.mod`'s heads: the eye's island, up to 0.6); the human, cannibal and
bone masks have none (**Verified**, the shaders read and the masks' green decoded). Meitou: `eyeGlow` in `CharacterShaders.Fragment`, every lit view
but the icons (Vulkan and Metal share the shader). **Observed** (a Scorchlander at 23:05 in the rain on the open sand at 84987, -25482, frontal at 5
and 30 units): glowing yellow eyes as in the original's frame of the same scene, dull grey before.
**Emissive items.** A worn item or carried attachment (`CHARACTER_PHYSICS_ATTACHMENT` `material`) using a `MATERIAL_SPEC` with `material type` 4
(`EMISSIVE`) adds `albedo × (1 − normal map alpha) × 3.2` after lighting (matching buildings' `EMISSIVE` parts,
[lights](formats/lights.md#emissive-parts)) and disables worn `ClipOnNormalAlpha` so the glow mask is not discarded. Icons do not glow.
Flag bit 21 of `CharacterMaterialRecord.Flags` (`CharacterShaders.Emissive`, set only when the normal map is resident). Shared by Vulkan and Metal.
Bone/positional sizes and face morph deltas apply before skinning; meshes with their own LOD or
manual linked LOD need compatible remaps/bone weights. Skin/head/hair colour-space assumptions
remain scoped to tested shader/screenshots, not every asset.

Body/race generation, mesh-per-item and clothing/weapon choice source addresses below retain
traceability. Tests check our factories/readers; screenshots cover named appearances only.

## Body files (`.bod2`)

CHARACTER `body` names a body file ("Leave blank for random body", fcs.def). **Verified** (FcsReader on the
files, `CharacterAppearanceTests`): a `.bod2` is an ordinary FCS file (no header in type 15) holding one
record of type 66, CHARACTER_APPEARANCE, typically named `default` with id `1--INGAME`. Of the 80
CHARACTER records (merged load order) that name a body file, 60 point at type 15 and 4 at type 16 files; 14 at
legacy layouts (types 5, 8, 9, 10, 13: the `.body` files and three `.bod2`), and 2 at files that don't ship
(`Crow Face.bod2`, `Cat.bod2`). Observed fields (Ruka.bod2, Beep.bod2):

**Observed** in `rebirth.mod` (CHARACTER `51333-rebirth.mod`, read from the record fields): Bugmaster has an empty
`body` and `shaved` is false. His record supplies neither a fixed body file nor a requirement to be bald.

Legacy body files (**Verified**, decompile): the game's loader (`FUN_1406c0b50`) reads formats 8 to 17, a body load (`FUN_1406c3a70`) takes the
file's first record of type 66 and lays it over a default appearance (`FUN_140072c50`: `Hair Colour`, `Hair Saturation`, `Hair Brightness` 50,
`Age` 25, `head` empty), then `FUN_1400765e0` erases the old keys (floats `a`, `b`, `c`, `blue 1`, `green 1`, `brightness 1`, `contrast 1`,
`Breasts`, `Hair Color Red`/`Green`/`Blue`, `Hair Contrast`; files `face`, `hair`, `skintone`; ints `hair bright`, `hair contrast`,
`hair saturation`, `hair style`; string `Nickname`) and fills an empty `head` from the race. Old type numbers are kept as stored, so a legacy
file whose record is type 15 (the `.body` files, `humax`, `humin`) has no type 66 record and the character is generated. The seven legacy `.bod2`
with a type 66 record (format 13: `oldman` (Crumblejon), `Default`, `Ethal`, `Jaffar28`, `Mr Logan `, `Sing`, `Steyerfast`) keep their sliders,
beard and hair style; Crumblejon's saturation 0 and brightness 168 give white hair (#1436). Meitou: `AppearanceFile.Read` (`FcsLegacyReader`),
hair sliders missing from a body at 50 (`CharacterAppearance.HairColourOf`).
**Observed** in Crumblejon's `oldman.bod2` (format 13 fields, #3105): `Posture` 55.44, `Neck position` 64.05,
`Shoulder set` 87.3, `hair style` string `2628-clothes_v2.mod`, `beard` string `2614-clothes_v2.mod`.

| Kind | Fields |
| --- | --- |
| bool | `sex female` |
| float | body and face sliders (`Height`, `Waist`, `Head size`, `Posture`, `Neck position`, `Shoulder set`, `Hair Colour`, `Hair Brightness`, `Hair Saturation`, `Skin Tone`, `Age`...; mostly 0–200 with 100 neutral) and **pose weights keyed by the body mesh's pose names** (`bone_wide_jaw = 0.37`, `stick2_long_horns = -0.6`...) |
| int | `Age` |
| vec3 | `Skin Tone` (RGB, e.g. (0.99, 0.90, 0.90)) |
| string | `head` (HEAD id), `hair style`, `beard` (ATTACHMENT ids, may be empty), `idle stance` (an animation name, e.g. `idle_stand_relax`) |
| reference | `race` (RACE) |

FACTION `faces weirdness` (0.2-1, most 0.5; `AppearanceBase::buildBody` `FUN_140539020`, **Verified** read): for a race without a fixed body and a character not in a
player squad, floor(weirdness x 10) goes into the generated morph mesh's name (which seeds the face roll) and `AppearanceManager::randomPoses` draws the random morph offsets with it
(**Observed** meaning: the strength of the faction NPCs' random face and body morphs). Not modelled.

CHARACTER `race` overrides the body file's race (fcs.def "will override race in .body file"; the viewer
follows this, not traced). The candidates (`Faction::chooseARace` `FUN_1407ff1a0`, **Verified** in outline): the squad template's
`race override` (7 templates) when one is given (skipped for ANIMAL_CHARACTER type 76, **Verified** decompile `FUN_1407ff1a0`), else the CHARACTER's or ANIMAL_CHARACTER's `race`, else the faction's `races` (the faction the character is made for: a squad member's is its squad's, the template's `faction` else the town's, which `createRandomSquad` `FUN_140583a10` hands every member and a `slaves` squad its own template's, **Verified** decompile; so the `UC town racists` (template faction United Heroes League) draw from its Greenlander-only `races` in any town, #1050); a weighted draw by the reference value, where an entry of value 0 or less is never drawn (**Verified** for the faction list, `FUN_1407fe270`, and for the CHARACTER's and the override's lists, whose reader `FUN_1409b9400` adds only entries above 0 whose target it finds as a RACE record by id, `FUN_1406bfe60`: a record that only a change created counts, #2773). A CHARACTER whose `race` list is not empty but has no entry above 0 gets the list's first entry instead of the faction's races (**Verified**: `FUN_1407ff1a0` returns the list's first reference when the draw's map is empty and the list is not; Interesting Recruits' Katharciss `Cannibal` and Delend `Cannibal Skav`, both value 0, #2157; `CharacterGenerator.RaceCandidates`). The body file is not consulted for the race (**Verified**: `FUN_140581770` calls `chooseARace` with the CHARACTER and fills the chosen race's appearance from the body afterwards, `FUN_1406c3a70` has no race read); Meitou uses the body file's race only after
when all of those give none (engine fallback; the 19 base-game CHARACTERs with a body and no race list either have an old-format body without a type 66 record or are mod characters). Whenever a character loads a body file, `CharacterGenerator.Generate` stamps the chosen `race` and `sex female` onto the loaded body record so later look rebuilds and saves keep them. With no candidate the original logs "Missing race" and uses RACE `17-gamedata.quack` (Greenlander) **by id**
(`FUN_140074f00`, `FUN_140538360`, **Verified** read), so a translation mod that renames it changes nothing.

The body file's `head` is kept only when the race lists it. **Verified** (read, `AppearanceHuman::updateCharaterTexture` `FUN_140533b50`, a vtable slot): a `head` that names no HEAD record, or one missing from the
race's `heads male` / `heads female` for the gender (`FUN_14007c9e0`), is replaced by a weighted pick from that list (`FUN_14007c880`, written back to the appearance); an empty list picks nothing and the
head stays. So `Eyegore` (race `Hive Soldier Drone South Hive`, whose `Eyegore.bod2` names the Western `Hive Soldier Drone` and its head `StickPeopleHead02`) draws the South Hive head texture.
Meitou: `CharacterAppearance.HeadOf` (the list's first head; **Observed** on the base game's Eyegore, #692).

### Hidden body parts (Verified, `@ 140075600`, `@ 140071f90`, `@ 140531cc0`; HLSL `skin.hlsl`)

| Colour | RGB | Bit | PartMapColours |
  | --- | --- | --- | --- |
  | White | FFFFFF | 0x1 | White |
  | Red | FF0000 | 0x2 | Red |
  | Green | 00FF00 | 0x4 | Green |
  | Blue | 0000FF | 0x8 | Blue |
  | Yellow | FFFF00 | 0x10 | Yellow |
  | Magenta | FF00FF | 0x20 | Magenta |
  | Cyan | 00FFFF | 0x40 | Cyan |
  | Orange | FF8000 | 0x80 | Orange |
  | Purple | 8000FF | 0x100 | Purple |
  | Teal | 008080 | 0x200 | (not in the enum) |
  | Black | 000000 | none | |

The body's per-vertex `partData.y` holds the part-map bit and, from `@ 140071f90`, a limb bit 1 << (12 + k) (k: 0 L arm, 1 R arm,
2 L leg, 3 R leg) when the vertex's heaviest bone belongs to that limb and its bind-pose Y is below 13.83 (male) / 14.1 (female) for an
arm, 8.6 for a leg. Bones map to limbs through the race's `combat anatomy` LOCATIONAL_DAMAGE `bone name`/`bone name 2`/`bone name 3`
(an unnamed bone takes its nearest named ancestor's part); an arm (`body part type` 2) or leg (1) is the right one when `collapse part`
& 0x12. `hiddenMask` (`uses_hide_parts`) = OR of worn items' `hide parts`, 1 << (`slot` - 38) per worn LIMB_REPLACEMENT, and bit 12 + k
for every limb not in state 0 (`FUN_1400cd470`); `character.hlsl` clips where the interpolated flag is above 0. Meitou: the limb bits
ride in the body vertices' colour Y, the mask in the instance flags (`CharacterContent.MarkBody`, `CharacterAppearance.HiddenLimbs`);
an unnamed root-chain bone (pelvis) is no limb. The part-map bit (**Verified** read, `FUN_140075600` / `FUN_140071f90`): the race's `part map male` / `part map female`
image loaded by name through Ogre's resources; a DXT1-5 file is refused (logged "Convert this to png instead"), so no bits. Each body vertex samples the
texel (clamp(int(W x u)), clamp(int(H x v))) at its UV; with alpha > 0 an exact table colour sets its bit, any other colour is logged as invalid and sets
none. Meitou: `CharacterContent.MarkBody` (vertex colour Y: limb bits 0-3, the part bit's index + 1 in bits 4-7), `CharacterAppearance.HiddenParts` in
instance flags bits 18-27.
Meitou's decapitation (not the original's): vertex bit 14 marks every vertex of the Head part's bones, hidden by instance flag 28 (`CharacterAppearance.Headless`); flag 29 draws only them (a cut-off head, `HeadOnly`).
Which region each colour marks is the race's own choice (data, not engine). **Observed** (scratch survey of `human_male`/`human_female` with
`MaleMask_Default.png`/`FemaleMask_Default.png`): white the chest (Y 14-15), red shoulders and upper arms (13-15), green a hip band (11-13); robots' `robot_mask.png`
is all red. 19 base ARMOURs use `hide parts` (coats 0x3, robes 0x5, plate jackets and skin suits 0x7, ninja rags 0x4).
Boots (slot 9, not `is locked`) on a character with exactly one fitted leg prosthetic lose that leg's half (`AppearanceBase_SetupItemMaterial`,
**Observed**): left leg replaced collapses the x >= 0 half, right the x < 0 half. Meitou: `CharacterPart.HideSide`, instance flag bits 16-17.

### Hidden body regions

Engine extension, not in the original (which hides only by `hide parts`, `hide hair` and `hide beard`): a worn item, a code mod's look extras or a
code mod's live layer hides named regions of the body, so a closed helmet, gauntlets, boots, a one-sided prosthetic or an open-back plate do not show
the skin through them. A live layer can also show regions whatever hides them (an open visor, rolled-up sleeves;
[modding](modding.md#hidden-body-regions)). Display only: hits, coverage and armour are unchanged.

- **Data**: a worn ARMOUR's or WEAPON's string `hide body`, a list of names split by `,` or `;` (any case and spacing). Regions: `head`, `neck`,
  `chest front`, `chest back`, `belly front`, `lower back`, `pelvis`, and per side (`left`/`right`) `upper arm`, `forearm`, `hand`, `thigh`, `shin`,
  `foot`. Groups: `arms`, `legs`, `hands`, `feet`, `left arm`, `right arm`, `left leg`, `right leg`, `chest` (both chest regions), `trunk` (chest,
  belly front, lower back), `front`, `back`, `all`. A name that is no region is a note on the look and hides nothing. `hide hands` true is `hands`.
  The regions of every worn item add up (`CharacterAppearance.HiddenRegions`, `BodyRegionNames`). A costume swap (`WithCostume`) shows what the
  pieces it took off hid, then hides again what every worn armour, worn unarmed weapon and the look extras hide.
- **Head**: hiding it hides the body's head only, never a worn item, and leaves out the parts in the hair and beard slots. It keeps no hat-hidden
  hair (`HiddenHair`), so [dynamic hair fitting](character-renderer.md) has none to bring back. A costume swap that uncovers the head puts the
  body's hair and beard back as a look is built: under a hat that hides hair the hair is kept for fitting, and an item that hides the beard keeps it off.
- **Regions** (`BodyRegionMap`): a body vertex's heaviest bone decides. The race's head part's bones are the head; an arm's or leg's bones (the limb
  map above) are the hand or foot (`Hand`, `Finger`, `Foot`, `Toe` in the bone's or its nearest named ancestor's name), the forearm or shin
  (`Forearm`, `Calf`, `Shin`), else the upper arm or thigh; `Neck` the neck; `Pelvis` and the root the pelvis; the rest of the trunk (spine, clavicles,
  breasts) is the chest from the height of `Spine2`'s bind joint up and the belly below, each split into front and back by the spine (the line
  through the pelvis, spine and neck joints in the bind pose, at the vertex's height; +Z forward). **Verified** by `BodyRegionTests` on the base
  game's `human_male` and `human_female` with the Greenlander anatomy: every region marks vertices, the head's all carry the head bit, left (+X)
  and right lie apart, fronts ahead of backs, the limbs' regions stacked down the hanging arms and legs. The female body's trunk is nearly all
  `Spine2`'s (the spine bones hold 62 vertices), hence the split by height and not by bone.
- **Drawing**: each body vertex carries its region's index + 1 in bits 8-12 of its colour Y (`CharacterContent.RegionShift`); the body's draw row
  carries the hidden regions' mask (the look's and the live layers' hides, less the layers' shows) as a whole number, read back with
  `uint(w + 0.5)`, in the w of its last-frame matrix's fourth row (`CharInstance.PreviousModel.M44`, which the motion vectors do not read; a
  surface hook reads 0 there on body vertices), the traced characters' job in its matrix's M44. Every character pass binds all nine instance rows
  (`CharacterShaders.InstanceRows`) for it. The colour, depth, visibility and traced passes hide a vertex of a hidden region like a hidden limb;
  a traced body is built again when its mask changes, and a portrait drawn again when the live layers' change. A look's regions change with the
  look; a live layer's reach the next frame without building it again.
- **Armour fit**: female-worn armour pushed clear of the body (`ArmourClipFix`) is not pushed where the nearest skin is hidden, by the look's
  `hide parts` or its regions (not the live layers': the fitted mesh is kept with the look).

### Weapon parts and their material

#### A weapon's grade look

**Verified** (base-game data, 23 MATERIAL_SPECS_WEAPON records read with `GameDatabase`): the look of a weapon grade is its **model**, the item's `material sid`, a MATERIAL_SPECS_WEAPON, and nothing else. The record holds `texture map`, `normal map` (may be empty), `specular mult` (1, except `001` = 0), `attack mod` / `defence mod`, an empty `metalness map` and the scale fields `overall scale` / `scale length` / `scale thickness` / `scale width` (all 1 in the base game). No rust, wear or dirt amount exists as a number: a rusted blade is a rust texture. The manufacturer (`company sid`, WEAPON_MANUFACTURER) only decides which models exist (`weapon models`: model, level in value 0, pick weight in value 1); the level and the manufacturer change stats, name and weight, not the picture. Base textures, in `data/items/weapons/tex/`: Rusted Junk, Rusting blade-, Mk 0, Mk IV, Mk V, Mk VI and Industrial 007 share `01_HI` (no normal map); Rusting Blade `02`; Mid-Grade Salvage `03`; Old Refitted Blade `04`; Refitted Blade `05`; Catun No.1-3 `06`-`08`; Mk I `09`; Mk II `10`; Mk III `11`; Edge Type 1-3 `12`-`14` (each with a `_n_HI` normal map from `02` up); Merchants Blade `tech5r`; `001` `plain2`. The model's texture covers the whole mesh of the weapon (blade, handle, sheath).

**Observed** (decompile: `FUN_140840380`, called by `setupItemMaterial` `FUN_140536210` for every attachment of a WEAPON item and by the icon renderer `FUN_140846060`; base data): a weapon's meshes (`bare sword`, `sheath`, `mesh`) are drawn with a node scale of (`scale thickness`, `scale length`, `scale width`) times `overall scale`, the WEAPON record's times its model's. Weapons share meshes and differ by these: the Wakizashi is the Katana's `katana04F` meshes at `overall scale` 0.95 and `scale length` 0.9. Crossbows are not scaled. Meitou: `ItemIconStyle.WeaponScale`, set as the parts' `Local` in `CharacterAppearance.AddWeapon`.

**Verified** (decompile, `FUN_140844030` via `FUN_140446e60`, ground items and weapons): the material built for a weapon is the model's record with shader flags 0. **Observed** (no other input found there and none in the data): no per-level or per-manufacturer parameter. A lying weapon takes the same model as a held one (the item instance's `material sid`). Meitou draws it: held and sheathed (`CharacterPart.Material`), on the ground (`GroundItemSnapshot.Material` -> `BuildingPlacement.ItemMaterial` -> `PlacedMesh.Material`), and in icons (`ItemIcons.MaterialOf`). A weapon with no model keeps the resolver's pick.
**Observed** (machine code, 1.0.68: `0x14062e09d`-`0x14062e0d2` read the CHARACTER's `weapon level` list, `0x14062e437`-`0x14062e490` test it and look up the literal id as type 51): a CHARACTER's weapon takes its manufacturer from its `weapon level` list; with that list empty the game looks up the WEAPON_MANUFACTURER `917-gamedata.base`. Meitou `CharacterGenerator.MakeWeapon`.
**Observed** (decompile: `FUN_1405d24b0` sheath attach, `FUN_140535e50` attach, `FUN_1405358a0` attachment object, `FUN_140536210` `setupItemMaterial`; `data/materials/deferred/skin.hlsl`): a weapon's `sheath` mesh is attached like `bare sword` and `mesh`: the attachment copies the weapon item's material record (the saved `material sid` model, `FUN_140535e50` takes the item and the mesh name), so the scabbard wears the same MATERIAL_SPECS_WEAPON model (grade) as the blade. Meitou gave the sheath no model and resolved it as an unowned mesh (the first model of the weapon's manufacturer: a Rusted Junk look on every graded sword); fixed, and the crossbow's model reaches its `mesh`, `extra mesh` and `live ammo` parts the same way. A weapon with no saved model keeps the resolver's choice.

**Verified** (`skin.hlsl`): worn items always `clip(normal.a - 0.6)`, so a normal map whose alpha is low (BC1 punch-through, atlas islands) hides those texels.
A `normal map` naming a file no resource group has cuts nothing: **Verified** (decompile and the install's files) `setupItemMaterial` builds the
`Skinned` material through the background loader (`FUN_140841a50` with its loader flag set, `FUN_140845490` -> `ResourceLoader::loadTextureUnit`
`FUN_14044a2d0`), which logs "Texture '...' is missing." and leaves the unit as the template set it; `skin.material`'s `Skinned` has `normalMap`
`flat.dds`, opaque BC1. The item is drawn with a flat normal (Iron Will Faction's armour sets name `R-ArmorSet_Usual_NML.dds`, not shipped; #2923).

### Worn unarmed weapons

Engine extension, not in the original: a WEAPON of `skill category` 5 (Unarmed; a missing field reads as 5, as combat reads it,
`WeaponData.IsUnarmedRecord`) is worn, not hung and drawn.

- **Fighting**: in hand it fights as fists (`Fighter.Unarmed`: Martial Arts, the unarmed techniques and stance, never drawn, dodges instead of
  blocking, the fist damage with the weapon's kind and race multipliers, bleed and penetration; [combat](game/combat.md#weapons-and-damage)).
  The stats panel shows Martial Arts as with no weapon (`CombatSystem.StatsDisplayMode`), and an NPC's equip step or a captor keeps it
  instead of taking a packed weapon (`AiSystem.EquipStep`, `CaptiveSystem.DrawWeapon`).
- **Mixed loadouts**: with both arms, a worn unarmed weapon on the back yields to a real weapon on the hip, which is drawn (`Fighter.Weapon`);
  otherwise the [arms rule](game/combat.md#arms) holds (back first, the hip one with the right arm only).
- **Look**: its `mesh` (`mesh female` for a woman when set) is skinned to the body's skeleton like armour (`CharacterAppearance.IsWornWeapon`,
  `AttachMode.SharedSkeleton`), in its grade's model, whether the character fights or not, also beside a drawn weapon and, like an armour
  sleeve, on a lost arm. `bare sword` and `sheath` are not used. A mod's knuckles, claws or arm braces author `mesh` skinned to the `Bip01`
  forearm and hand bones.
- **Icon**: an instance carries a manufacturer's model as its material, which its look ignores, so the picture of the record's own first
  `material`, `<item>.<own material>.png`, comes before one of the model's name (`ItemIcons.WornWeaponPicture`): a mod ships one icon for
  every grade.
- **Hidden hands**: with `hide hands` true (a bool only mods set), the body's hands are not drawn while it is worn, so a weapon that
  encloses the fist shows no fingers through it: the `hands` [hidden body regions](#hidden-body-regions) (`CharacterAppearance.HiddenHands`
  remains). A worn weapon's `hide body` hides its regions too.
- **Base game**: no such item. **Observed** (records read from `gamedata.base`, `Newwworld.mod` and `rebirth.mod`, 2026-11-19): the only
  WEAPONs of category 5 are `FISTS` and `FISTS- robo`, the races' fists, which no one equips.

### Surveys

`dotnet run --project tools/Meitou.Tools -- characters` builds the look of every ANIMAL_CHARACTER and of one CHARACTER per race list and reports a missing body mesh, skeleton,
texture or part mesh; `items` resolves each worn ARMOUR/CONTAINER's material (7,370 of 13,107 mesh fields name no material list and take the mesh's own material: not a failure);
`specs` counts the paint factors of coloured materials; `record <name|id>[|...]` prints a record. **Observed** (owner's mods): the only people/animals failing were the 4 all-0-chance
animals (animals.md). Samurai Clothpants' `color samurai armour nopaint faction painted` has `dont colorise` false, so a worn pair takes the wearer's faction scheme (a
white second colour for Bounty Hunters), which paints the colour map's second region white over the light texture. **Verified** (decompile `FUN_140536210`): the original reads `paint factor 1/2` from the item's record (`+0x78`, 0 for every item) and the colour map from the material (`+0xb0`); the colours come from the colour record at `+0xb8`, so the inputs are ours. **Observed** (controlled scene at 13:00, four people side by side in Bloodraiders): the pants draw textured and tinted red, so the white pair of Trak is his stored white scheme, not a render fault.

A worn or carried item whose mesh file is not found is left out of the look, though its `hide parts` still hide the body under it, so the wearer seems
to have a hole there; the log names it once per item and mesh field with the mods that define or change it (`warning   '...' is not drawn: its mesh
female file ... is not found (from, in load order: ...)`). The usual cause is a mod with an old copy of another mod's items, which has renamed its files since.

### Characters that cannot be drawn

**Verified** (decompile of kenshi_x64.exe):
- A character whose race id names no RACE record (`FUN_140074f00`) logs "Warning: Missing race: <id>. Using fallback.", takes
  `17-gamedata.quack` (Greenlander) and rewrites its `race` reference to it; `FUN_140538360` (the appearance's race) falls back the same way.
- A RACE record that exists without a mesh for the gender is not that case: the loader creates a record a mod only changes even when its base is
  missing (fcs-mod.md "Merging"). `Appearance::chooseBodyMesh` (`FUN_14052cd20`) reads the race's mesh for the gender (`FUN_14006eaf0`) and, when it
  is empty, returns `human_male.mesh` whatever the gender; there is no fall back to the other gender's mesh. The body is then made by
  `createBody` (`FUN_140539ed0`), which only logs "Error: Character model for race '{1}' not found" when the entity cannot be made.
- The body mesh is only ever the race's: `createBody` names the entity by `chooseBodyMesh`, and no reader of the `mesh` key (the literal, or its
  constant `DAT_1416829f8`) takes a CHARACTER record; they read items, heads, foliage, birds and map features. CHARACTER `mesh` (fcs.def "The mesh
  of this character") is an editor field the game never uses, so a mod that fills it with its `.bod2` (`HatedMekkr's Workshop - Visors.mod`: Sam,
  Gail) still has the race's body. **Observed** (harness, the original with that mod: Sam spawned from squad `Visor Trader - MED`, and base
  `Experienced Man` (shown as Sir Testalot, `mesh` `male_skeleton.mesh`) from `!Experienced Man!`, both drawn with full human bodies).
Meitou (`CharacterAppearance.Build`) draws `human_male.mesh` the same way and ignores CHARACTER `mesh`. **Observed** (a 664-mod save, `draw-state`): 6 of 760 characters were of race
`Hive Scout Drone` `16-HiverScoutmesh.mod`, a stub left by `Animation - Collection Pack.mod` changing a record of a mod that is not loaded; before
this rule they were never drawn (the look failed to build, cached, silently). A look that still fails to build prints one
`characters a look failed to build ...` line. Only Vulkan's Character boxes overlay marks undrawn characters with faction-coloured
squares (`CharacterFeed.DrawMarkers`). Reproduce with
`spawn-at <x> <z> --race "Hive Scout Drone"` and `draw-state`. The race's texture names (empty here) are copied as they are into the character
material's parameters (`FUN_140070790`, `diffuse` to `diffuseMap`), and `Character`'s `diffuseMap` in `character.material` names no default texture.

### Clothing colours

Each item instance carries a COLOR_DATA (save key `color sid`). **Observed** (decompile, KenshiLib 1ce4a16 names: `Item::Item`, `AppearanceBase::createAttachedObject`
`FUN_1405358a0`, `Character::getUniformColorScheme`, `Faction::getFactionColorScheme` from `Character::createComponents`):
- A new item takes its record's first `color` reference.
- Put on (attached) without a colour, it takes the wearer's scheme, CHARACTER `color`, else the faction's `color`, and keeps it. A looted uniform keeps its first wearer's colours.
- Drawn: an ARMOUR or CONTAINER (the types fcs.def gives the field) whose `dont colorise` is true (default; every base record stores it) shows no colour, but its colour is still stored. [Meitou dye settings](optional-fixes.md) can override this for player gear, including the 32 base `ARMOUR` and 3 base `CONTAINER` records with a material `color map`.

Limbs (**Verified**, decompile: `FUN_1400cfdd0` → `FUN_140535d50` → `FUN_1405358a0`; `FUN_140536210`): a fitted limb's item is attached like clothing, so a
prosthetic takes and keeps its own colour, else the wearer's scheme. The `dont colorise` reset runs only for types 3, 46 and 6 (ARMOUR, CONTAINER, ATTACHMENT), so a
LIMB_REPLACEMENT always shows its colour; `setupItemMaterial` dyes any skinned attached item but an ATTACHMENT that has a colour and whose material has a `color map`.
**Observed** (scratch probe, base data): 20 of 28 LIMB_REPLACEMENTs have a material, none with a `color map`, so vanilla prosthetics look undyed; a mod material with
one shows the scheme (issue #279). In the owner's distinct saves 5 of 35 saved prosthetic items carry a `color sid` (4 the Player Faction Color mod's scheme, 1 `orange robes`).
Meitou: `LoadoutLimb.Colour` (the fitted item's `ColourId`, `SavedKit.SetLimbs`), `CharacterAppearance.AddLimb`.

Paint factor (**Observed**, decompile `FUN_140536210`): `paint factor 1` / `2` (the colour's alpha in the shader) are read from the float table of the attached item's own
record (the object `slot` and `is locked` come from), not its material. The read is a map `operator[]` (`FUN_1400b0ab0`) that inserts a zero for a missing key, so the
default is 0 (the dye multiplies into the texture). fcs.def defines them only on MATERIAL_SPECS_CLOTHING (11 of 150 set one) and no item record stores them, so the original
always passes 0. Meitou reads them from the item record (`CharacterContent.ItemMaterial`, clothing, armour and prosthetics alike), default 0, and ignores the materials' values;
the look of those 11 materials is not checked against the game. The icon path already passes 0.

**Observed** in the owner's 9 saves (scratch probe of platoon files, worn ARMOUR): of 27,230 coloured pieces, 17,866 have the
platoon faction's scheme, 7,634 the `color` of some CHARACTER (the wearer's record was not matched), 1,632 their record's own, 98 other (looted, mod colours). No uncoloured worn piece is in a faction with
a scheme. 31 of 103 base FACTIONs have one; 42 of 142 ARMOUR records have `dont colorise` false.
Meitou: `ItemColours`, `ItemInstance.ColourId` (factory: the record's; `CharacterAssembly.Dye`: the scheme, for any item outside the main grid), `LoadoutItem.Colour`,
`CharacterPart.Colour`. Meitou uses the current faction. The faction tab's colour picker (Meitou only; `SetFactionColourCommand`, any seat of a
human faction or clan, applied in a paused world too) sets that faction's scheme (`PlayerFaction.FactionColour`, a `meitou-color-` id) and re-dyes its
members' items outside the main grid whose colour is empty, the previous scheme or set by the item's drop button (`DyeEnabled`); others (a record's own
`color`, looted) keep theirs, and their drop button reads as off (`InventoryLayout.DyeState`). A vest texture (body layer) takes
its item's colour like the meshes (the shader has one shirt colour: the first dyed vest's).
Vest slot (**Observed**, decompile `FUN_140533b50`): the body's `vestDiffuse` / `vestNormal` / `colorMap` come only from the attachment in the `shirt` slot; an
ARMOUR in another slot draws its mesh alone, its vest fields unread. All 15 base ARMOURs with a vest texture are shirts (slot 8); the Re Final Fantasy - Viera mod
sets one on body armour (slot 5) and a collar (slot 14), whose atlas would cover the whole body (#533). Meitou: `CharacterAppearance.AddWorn`, shirt slot only.

### Crossbows

**Observed** (decompile: `FUN_1405dbd80`, `FUN_1405dbf80`, `FUN_140535d50`, `FUN_14043d120`, `FUN_140436080`, `FUN_1405cc820`):
carried, the whole `mesh` hangs at its section's point (`back`, `back2` past the first, or `hip`), pushed out along the point's z by
the CROSSBOW's `equip offset` (fcs.def default 1.2). Drawn to shoot (task 264 "Equipping crossbow"), the same item moves to `hands`
(`Bip01 Prop2`) with no offset; the melee weapon in hand goes back to its own section first (one item in the hands), and the empty
`sheath` leaves the back bare. `extra mesh loaded` / `extra mesh unloaded` and one `live ammo` bolt per shot sit in child nodes of the
crossbow (at all points): loaded shows with shots > 0, unloaded with 0, bolt i with i < shots; bolts at (`barrel pos Y`, `barrel pos Z`,
0) turned X -90°, Z -90° (bolt +z along the crossbow's +y). Firing hides the loaded string and bolt[shots - 1]; the end of a reload shows them
(`FUN_14043a730`, `FUN_140436fb0`). Meitou: carried and in-hand crossbow with the loaded or unloaded string and its bolts by the combat slot's loaded
bolts (`CharacterCold.CrossbowShots`); the snapshot's
`RangedDrawn` selects them (#36: a staff was shown firing while the crossbow stayed on the back). Every other crossbow
worn at the hip or the back hangs there too, unloaded (`Loadout.SpareCrossbows`, #4503): the one a fight uses is the only one drawn or loaded. A generated character's crossbow takes row 0 of `back`
(10 x 2); a two-row crossbow fills it, so a rolled back weapon goes to `hip` when free, else is left out, and the inventory never puts two weapons
on the same cells (taken cells: `hip`, then the pockets).

**Verified** (decompile: `CharacterHuman::setupInventorySections`, `FUN_140955210`, `FUN_14063cea0`; the field name read from the executable): a crossbow
picked from the CHARACTER's `crossbows` list is made at a grade drawn right after the pick, from the same sequence: the weights of the squad template's
`crossbow levels` (Platoon `+0x108`), as a shop's crossbows ([economy](game/economy.md)), one float draw in [0, total) against the running sums (no draw for
grade 5); the grade's 5 / 20 / 40 / 60 / 80 / 95 is the crossbow's `level`. A crossbow from the `inventory` list is made at level 0. Meitou:
`CharacterGenerator.CrossbowGrade`, the template's value through `CharacterOptions.CrossbowLevels`. The original reads the platoon's template with no
test for none; **engine choice**: a character Meitou makes with no squad template (the player's start, debug spawns, a mod's addition to the player's
squad) takes 1, the field's default.

### LOD of character meshes

Bodies, hair and armour use their meshes' own generated LOD levels (no separate LOD meshes); each entity picks
its level on its own with the `distance_sphere` rule ([formats/ogre-mesh.md](formats/ogre-mesh.md#stream-and-compatibility)). The rule now lives in `Meitou.Data.Ogre.MeshLod`; `CharacterLod` forwards to it.
**Verified** (scratch survey with `OgreMeshReader` of the meshes the base game's records name; `CharacterLodTests`
checks `human_male.mesh`):

| Records' meshes | LOD |
| --- | --- |
| RACE `male mesh` / `female mesh` | counted per record field: 2 levels at 200 for 18 male / 11 female (`human_male`, `bone_male`, `robot`, the three `Stick_person`), 2 at 400 for 32 (animals), none for the rest (`human_female`, `bone_female`, ...) |
| ATTACHMENT hair (`haircut_*`) | 2 levels at 200 (81 references); animal fur 400 or none |
| ARMOUR `mesh` / `mesh female` | 2 levels at 400 for 193 references (masks, hats, coats... meshes with no skeleton link), none for the 51 to meshes with a skeleton link (`samurai pants` ...) |
| CONTAINER backpacks | 2 levels at 400 |
| LIMB_REPLACEMENT, WEAPON (`mesh`, `bare sword`, `sheath`) | none |

Meitou: the `charlod` switch (Character levels). Faithful draws the files' own levels by the rule above with the stored bounding radius (unclamped) and
bias 1, the shadow passes as the picture; Meitou draws its generated levels ([character-renderer](character-renderer.md)). Both sets are prepared at
load (`CharacterContent.PrepareMesh`), so the switch needs no rebuild. 400-character crowd at The Hub, Release: Faithful 2.07M character triangles
a frame against 0.75M, +0.9 ms GPU in the picture and +0.9 ms in the shadows.

## Names

**Observed** (character setup `FUN_14062b210`, pool loader `@ 140641d80`): CHARACTER `named` false → the record's name; true → a uniform pick
from the look's sex's list (appearance `sex female`): `data/namesM.txt` (men) or `data/namesF.txt` (women), with `data/namesMF.txt` appended to
both. Lines are trimmed, blank ones skipped; each file is optional. An empty list gives a fixed fallback string (Meitou: the record
name). 135 of 639 merged CHARACTERs are `named`, among them most start-squad members (Wanderer, Nobody, start slave; not Citizen, Exile).
Meitou: `NamePool`, rolled at spawn (`PopulationSystem.SpawnName`, `RngPurpose.Name`) from the world seed, which a new game from the menu rolls afresh
(`--seed` keeps one), so the start squad's names differ from game to game as the original's; each file as the game opens it from resource group `General` (an enabled mod's copy, else the language's, else the install's `data/`).
**Verified** (`FUN_14062b210` end): once the character is set up, a name holding a `/` goes through the dialogue text expansion and censorship
(`FUN_14067e8b0`, [dialogue tokens](game/dialogue.md#tokens)) with the character's own dialogue and no target, so a word swap's line replaces the token
(UWE names CHARACTERs "Trader /GENNAME/" with a GENNAME WORD_SWAPS of first names). Meitou: `DialogueSystem.ExpandName` at spawn.

## Character editor

`CharacterEditWindow` (constructor `FUN_1405f4dd0(chars, mode, forceRaces)`, layout `Kenshi_CharacterEditor`). Facts **Observed** from the
exe decompile unless marked; Meitou: `CharacterDraft` (data), `EditCharacter` / `FinishCreation` commands (`Simulation/Editing`), `CharacterEditorPanel`.

- **Modes**: 0 new game (`FUN_140872e00`: every player character after the start's `squad` spawns, with the start's `force race`), 1 in play
  (dialogue `DA_CHARACTER_EDITOR` on the talking player character; `DA_JOIN_SQUAD_WITH_EDIT` and slave purchases on the recruits). Mode 1
  hides the race, subrace and gender arrows; they are also hidden when there is no choice. Everything else works in both modes.
- **Whose look** (Meitou): an edit applies to a player character only, except one from the F10 Edit characters window
  ([ui-input](game/ui-input.md#edit-characters-window)), which opens mode 1 with `anyCharacter` and sends `EditCharacter.AnyCharacter`: any faction's.
- **Race missing from the data** (Meitou, engine choice; #1344): a saved look whose `race` names a record no loaded mod has (a race mod removed
  since the save) is drawn with the race the world falls back to (`CharacterAppearance.Race`: its CHARACTER's race), and the editor's draft
  takes that race too (`CharacterDraft`'s `shown` race, written into the draft's `race`), not the data's first RACE (Garru, `3998-gamedata.base`).
- **Animals** (**Verified**, decompile): the window lists every character it is given, animals too (`FUN_1405f4dd0` copies the list unfiltered), so
  rebirth's "Guy with a dog" start (`47924-rebirth.mod`, squad `47925-rebirth.mod`; its man and Bonedog **Observed** in a player save) shows both. An
  animal's page (`FUN_1405efd60`, no humanoid appearance): body view, IMPORT and EXPORT hidden; `FUN_1405ee0c0` then hides the tab buttons, the
  rows (`TabsPanelContent`), RANDOMISE, RANDOMISE ALL, RESET and every race/subrace/gender arrow, shows the RACE name as race and subrace, gender
  "-", and the race's description and stats. NameText renames whichever character is shown (`FUN_1405e9410`), animals included. CLOTHES,
  CONFIRM and CHANGE CHARACTER stay. Meitou:
  `EditorSession.Animals`, `BindAnimalEditor`; an animal's rename is an `EditCharacter` with no look, accepted in every kind (a bought animal's
  goes through `EditKind.Recruit`; [animals](game/animals.md#buying-animals)); in the Meitou bar an animal not shown is not
  drawn (no seat). The shown animal moves while the world stands paused (**Verified**, decompile): showing a character without humanoid
  stats (`FUN_1405efd60`, vtable 0x250 null) draws an idle with its animation's idle pick (AnimationClass slot 25 `FUN_14051f320`, the draw
  `FUN_14051ec80`) into the window (`+0x2c8`); each frame the window (`FUN_1405f16a0`) asserts that idle (`FUN_1405b7ac0`: the record's
  `play speed` `+0x74` as the rate, weight 1) and steps the layers (`FUN_1405b6d00`, no idle pick) by the real frame time (`DAT_142133790`).
  Asserting (`FUN_1405b5270`) keeps a layer already playing the clip, brings one fading out of it back with its time, else starts one at its
  first frame; a one-shot holds its last frame. Before the draw, the character shown before and the new one each get their whole update
  once (Character slot 28 `FUN_1405cf130` -> AnimationClass slot 6, layers stepped) by the paused frame time, 0.01 s (`FUN_140788a00`,
  `DAT_141682ad8`), plus the time it put by: each frame `FUN_1405c9f60` adds the frame time to `+0xc0` only while the character fails its
  view test (beyond the camera's range or outside its view), and slot 28 spends it. A player's character puts none by, whatever the tab
  (**Verified**, decompile): `FUN_1405c79c0` holds for the player's faction, so the pass skips the range and frustum tests and the character
  stays in view ([game-loop](game/game-loop.md#the-character-update-budget)). The pass also adds only while the paused flag `DAT_1421349c9`
  (GameWorld `+0x8b9`, [speed and pause](game/game-loop.md#speed-and-pause)) is clear, and the editor pauses right after its first show
  (`FUN_1405f03c0` -> `FUN_140787fb0` with 1). The idle's rate has no size factor (the world's idle update `FUN_14051d3b0` passes `+0x74`
  alike; only movement clips take F, `FUN_14051de70`). **Verified** (Kenshi harness, 1.0.65, Guy with a dog, game clock unchanged, frame
  diffs over 32 CHANGE CHARACTER shows of the Bonedog): a show left it looping (40 s and more), moving about 2.5 s and then still (its
  one-shot `idle noloop`, 2.53 s), or still; in a run of 20 a still show came only after a held one-shot (6 of 6), and a held one-shot never
  played again (0 of 10). Meitou: `EditorAnimalIdles` (the draw by `idle chance`, an animal not shown keeping its layers) and
  `EditorAnimalLayers` (the assert and the step, by the simulation's layer rules), the 0.01 s update on each show.
- **Races**: RACE_GROUP name on RACE, RACE name on SUBRACE; a race is listed if not an animal, in a group, has its editor limits XML, `playable`
  (mode 0) and, with a `force race` list, in it (none left: "Game start has no valid races", the list is unrestricted). Showing a character in
  mode 0 (`FUN_1405efd60`) whose race isn't listed switches it to the first group's first race (a race missing from its group: that group's
  first), so The Hive Exile's raceless `Exile` becomes a hive race. The original keeps the arrows' place, a group index and a race index in that
  group, set when a character is shown; RACE steps the group (wrapping) and takes its first race, SUBRACE steps the race within the group, and
  a step landing on the race already shown changes nothing but the place (**Verified**, `FUN_1405efb40` / `FUN_1405efbc0` /
  `FUN_1405efc40` / `FUN_1405efcd0`). The RACE caption is the kept group's name and the SUBRACE arrows hide when it holds one race
  (`FUN_1405ee0c0`). So a race that several groups list (mods) never traps the arrows. Meitou: `EditorSession.RaceSlot`. Base data: Human
  {Greenlander, Scorchlander}, Shek, Hive {Prince, Soldier Drone, Worker Drone}, Skeleton (**Verified** by probe). Gender "-" when the race's gender list has fewer than two entries (**Verified**, `FUN_1405ee0c0`; Meitou: `single gender`); the
  subrace box always shows the RACE name. Description = RACE `description`. Stats panel (`FUN_1405ee0c0`, **Observed**):
  "Hit Points:" and the character's first medical part's maximum as an integer (Meitou, while the draft shows another race: that race's new medical state's), "No bleeding" below `bleed rate` 0.1, then the stat multipliers
  above 1, then those below 1, each as the stat's name (no colon) and (m-1)x100 %. Within each group the order is the race stat map's iteration order
  ([boost-unordered](formats/boost-unordered.md); `RaceData.StatMapOrder`), which gives vanilla's Greenlander Farming, Cooking, Science (**Observed**).
  **Verified** (decompile): the lines go into a DatapanelGUI (`FUN_1406fe9f0`), whose ScrollView grows its canvas and shows its vertical bar when a line
  passes the bottom (`FUN_1406fd4e0`); labels `#afa68b`, values above 1 `#a8b774` with "+", below 1 `#bf4834` (BadBright). The names are the editor's own
  table (`FUN_140888440`), not the stats window's: 1 Strength, 2 Attack, 3 Labouring, 4 Science, 5 Engineering, 6 Robotics, 7 Weapon Smithing, 8 Armour
  Smithing, 9 First Aid, 10 Thievery, 11 Turrets, 12 Farming, 13 Cooking, 14-15 Vet, 16 Stealth, 17 Athletics, 18 Dexterity, 19 Defence, 20 Weaponry,
  21 Toughness, 22 Assassination, 23 Swimming, 24 Perception, 25 Katanas, 26 Sabres, 27 Hackers, 28 Heavy weapons, 29 Blunt, 30 Martial arts, 32 Dodging,
  35 Crossbows, 36 Precision Shooting, 37 Lockpicking, 38 Crossbow Smithing, others empty. Row pitch 25.55 px at 1440 lines (**Observed**, a Hive Prince's
  twelve lines; Meitou: 19.2 at 1080, text top-aligned). The rows are 355 px wide at 1440 lines with or without the bar; with it (20 px) they start at the
  panel's left, without it 13 px right and 13 px down (**Observed**, a Hive Prince's and a skeleton's panels; Meitou: a canvas the bar's width narrower than the
  panel, inset 13 px when it fits, text 6 px above the panel's top).
- **Captions** (`FUN_1405f1a40`, **Observed**): the code sets every button and header from the catalog, upper case: Randomise, Reset (not the
  layout's RESET ALL), Randomise All, Body, Face, Hair, Import, Export, Clothes, Confirm, Race, Subrace, Gender, Change Character, Race
  Description, Race Stats. With one character CHANGE CHARACTER, its arrows and "1/1" stay on screen (vanilla screenshot), arrows inactive.
- **Rows** (`FUN_1405f1a40`, `FUN_1405ebd50`, **Observed**): `TabsPanelContent` holds a `Kenshi_ScrollViewEmptyLight` ScrollView (vertical bar
  only); each control is a template widget stacked at its template's height (`kenshi_templates.xml`): a list is `Kenshi_ListSlider` (name box,
  arrows, value name, "n/count"; captions "Face", "Hair", "Beard"), a slider `Kenshi_Slider` (name box, `Kenshi_ScrollBar` with arrows, value
  box), the hair colour one `Kenshi_MultiSlider` "Hair colour" with "Colour", "Saturation", "Brightness". Captions are catalog messages, not
  upper-cased. The rows scale with the screen (55 layout px = 73 px at 1440p in the vanilla screenshot). Meitou: a code mod's rows follow the
  game's on their tab, in those templates and the window's own skins ([modding](modding.md), "Character editor rows"). Meitou: the wheel over
  an enabled list row steps its choice as its arrows do (wheel down: the next); over a slider's bar it moves the bar, elsewhere on the rows it
  scrolls them.
- **Tabs** (`FUN_1405ebd50`, Body first): FACE = head list (**Verified**: the row is skipped with no head and gets `setEnabled(count > 1)`, the
  heads being the race's of the gender with a `texture map` (`FUN_140074680`) that are `playable` (`FUN_140079bb0`); **Observed**: a
  Scorchlander of either gender shows its one head with "1/1" and dimmed arrows; every head of the playable base races is `playable`; Meitou: the look
  of a character who already wears another of the race's heads keeps it, and the list holds it while it is worn) + XML Face ranges + colours; BODY = "Idle stance" slider, then `Skin Tone`
  (vec3 interpolated; only with more than one colour), then XML Body ranges, then other colours (order also seen in the original's
  screen); Meitou adds `Metal shine` (0..100) last on BODY for a race with `is robot` (skeletons; `LookMetalShine`): the float
  `meitou metal shine` on the look record (the original ignores it; RESET and a new race's look drop it), 65 without it, the metal share of the
  body's bare parts, seen only with the Advanced materials metal part on, so not in the Faithful look ([character
  renderer](character-renderer.md), "Metal"); HAIR = a Hair (attach slot 2) and a Beard (13) list, each made when the race lists a `playable` hair of
  that slot and enabled, as the head list is, only with more than one entry (**Verified**; **Observed**, 1.0.68: 40 hairs from "Bald" and 32 beards
  with "No beard" among them for a Greenlander, a Shek's one hair "Bald" as "1/1" and dimmed), then the hair colour multi-slider `Hair Colour` /
  `Hair Saturation` / `Hair Brightness` 0..100. A race with no hair (Skeletons, hives) has neither list nor colours, and its HAIR button is disabled
  (`FUN_1405ee0c0`), an open HAIR tab going back to BODY (**Observed**). Meitou: a hair or beard worn that is not `playable`, or none at all, is kept and
  listed while it is worn, as a head is, and the tab stays open for a race without hair when a code mod has rows on it. No Personality tab, no Age. Plain ranges store the integer as the float key; target ranges store value x 0.01 in `target`,
  a negative value x -0.01 in `target_opposite` (the editor shows the reverse). Meitou: women get no beard list (generator rule).
- **Idle stance**: slider 1..n over a list built once (`FUN_14007d480`, from the idle list of `FUN_1405bbd40`): ANIMATION records in the
  original's list order (`FUN_1406c0420`: the per-type map by string id, [boost-unordered](formats/boost-unordered.md)), not data order, that
  are `idle`, not `disabled`, `weather type` < 1, `layer` not `overlay`, `has weapon L` and `R` both 0, not `crouched`. Writes
  the record name to `idle stance` (`FUN_1405eaa30`); a stance not in the list shows as 1. On base data that is 8 stances: `squat`,
  `idle_stand_stiff`, `idle_stand_normal`, `idle_stand_confident`, `idle_stand_timid`, `idle_stand_guard`, `stand 1`, `idle_stand_relax`
  (the reverse of data order), so the default `idle_stand_normal` is 3. **Observed**: the original's editor (new-game Wanderer, BODY tab,
  stepped 1 to 8) shows the squat first and the foot-forward guard pose sixth. RANDOMISE never rolls it (**Verified**: no randomiser writes it).
  The stance clips are 1-frame poses (0.033 s, two keys) with `play speed` 0 (`squat` 0.01), **Verified** by probe on base data; looped at
  real time they flicker between the keys. The preview plays the chosen stance at its `play speed`, cross-faded at `animation blend rate`
  (Meitou: `PlayerInterface.EditorIdle`, `EditorStances.EditorStancePoses`; the original's fade is **Observed** smooth). In the
  world a character stands in its stance whenever it fits ([animation.md](animation.md#idle-stance)).
- **Buttons** (randomisers **Verified** by decompilation, `FUN_1405efa50`, `FUN_1405ef930`): RANDOMISE rolls the current tab: FACE = head and face
  sliders, then face poses; BODY = body sliders and colours, no skin re-roll; HAIR = hair, no faction limits. RANDOMISE ALL = hair, face, body
  (`FUN_14007f040`), then face poses; the rest stays. Draws as in [Original random sequence](#assembly-and-generation). RESET = the appearance template's defaults (first head,
  colours, `Posture`, idle stance `idle_stand_normal`; Meitou: XML mid, poses 0, Posture 20), the hair, beard and hair colour kept on every tab
  (**Observed**, 1.0.68); CLOTHES toggles worn
  clothing in the preview; IMPORT/EXPORT: see [below](#import-and-export). CONFIRM asks first when some
  characters were never shown, closes, unpauses and sets the speed to Normal (`FUN_1405e9f40`, **Verified**; the generic editor confirm, so surgery too); it charges nothing. No cancel widget; Esc opens the game menu over the editor
  (**Observed**, vanilla play; Meitou does so in both modes).
- **Race and gender switches** (`FUN_1405ef390`, `FUN_1405eadc0`, **Observed**): each character keeps a look per (race, gender); a switch stores
  the current look under the old pair and loads the new pair's, keeping the idle stance. **Verified** (decompilation, `FUN_1405f03c0`): when the
  editor opens, every pair's look is the template reset (`FUN_14007a490` with 1: first head, no hair or beard, the race's first `hair colors`,
  face sliders at mid) and then a hair roll, nothing else. Meitou (`CharacterDraft.SwitchedLook`): the same when a pair is first shown (sliders at mid).
- **Preview**: a separate scene. **Verified** (install's compositor files): workspace `Kenshi_Character_Editor` = `GBuffer_Minimal` (characters only,
  render queues 50-70) then a `Character_Editor` node, then the GUI. Its G-buffer uses output dimensions (`target_width target_height`) and `no_fsaa`
  (`workspace.compositor`, verified against vanilla 1.0.68): no supersampling or multisampling. The background is a full-screen `render_quad` of
  `data/gui/gfx/SandyGround.dds` (1920x1080 DXT1, no depth). Lighting (`charedit.compositor`, `rtt.hlsl`, `lightingFunctions.hlsl`): world
  direction (-3, 2, -3) towards the light, colour 0.6: `CalcPunctualLight` (diffuse π·N.L·(1-0.04), GGX for roughness 1-0.99·gloss, specular
  colour 0.04) plus `CalcEnvironmentLight` (`mp_irradiance` mip 3 ·a·4, `mp_specularity` mip (1-gloss)·7 ·a·10, Lazarov BRDF), times exposure
  0.5, written to the 8-bit target untonemapped; no fog, sky or shadows. **Verified** (exe disassembly, `FUN_1405f03c0`, `FUN_1405e9ca0`,
  `FUN_1405e9490` and their static data): the rig's pivot sits at y -3000; `charedit_root_node` 12 below it holds the platform, BUILDING_PART
  `5370-platform_otto.mod` (base: `character_editor_platform_part`, mesh `data/buildings/furniture/new_furniture01/character_editor_platform.mesh`,
  first `material`), at its origin, and the characters on it turned half round (quaternion w 0, y 1). Camera: the pivot takes yaw (about Y)
  and pitch (about X); the camera is its child at (-3, 0, -30) + normalize(-3, 0, -30) x zoom. Mode flag 1 = body (pivot 12 above the feet,
  pitch 0.15π, yaw 0, zoom 0, pitch clamp 0.025π..0.2π, zoom clamp -9..7), 0 = head (pivot at the head bone, pitch 0, yaw 0, zoom -21, pitch
  clamp -0.1π..0.25π, zoom clamp -23..-17); every reset (mode or character change) restores these. Any of three mouse buttons drags (yaw/pitch +=
  delta x sens x dt x -0.1); the wheel zooms (zoom -= wheel x sens x dt x 0.6, clamped). **Observed**: FACE and HAIR give head mode, BODY body.
  Meitou (`EditorOrbit`, `CharacterRenderer.Editor`, `WorldObjectRenderer.Stage`, `PlayerInterface.EditorBackdrop`): while the editor is open the
  world is not drawn (objects keep streaming); the edited character and the platform (a loose instance, its stage frame the character's turned
  half round; the character upright on it, without the lean of a bed it lies in or of its carrier) are drawn into a UNORM stage texture with that
  lighting (`AtmosphereShaders.stageLight`, fog distance -2), which the interface puts
  over `SandyGround.dds`, centred between the panels by a projection shift instead of the -3 offset. Orbit starts, limits and zooms are the
  exe's; drag and wheel speeds are engine choices. Its looks are close-ups: meshes without generated LOD levels, which were 99 % of a mesh's
  preparation (a hair 1-2 s; measured 2026-10-21), and the looks the next click can give (next RANDOMISE ALL roll, other gender, neighbouring
  races) are prepared ahead for the selected character only. Its head, hair and beard options warm one per frame.
  **Blend**: a slider moves the character along: when a new preview look is ready it is drawn
  as the mix of the old and new values over 0.12 s, the interval of the throttled rebuild (`CharacterRenderer.Blend`): body shape, posture
  layers, face/body pose weights (morph set recomputed per frame in a scratch ring of `MorphArena`) and skin/hair colours; a look with another
  head, hair or clothes swaps at once.
- **Meitou bar** (the `editorbar` switch, Meitou, on by default, else the platform; both hosts; `EditorBar`, `EditorBarScene`, `CharacterEditorHost`): instead of the stage, the world's whole pipeline, with the player's graphics settings, draws the base data's
  Storm House (`3384-TwoStorey.mod`) with interior layout `Bar`, from records alone (parts, furniture, lamps; a runtime placement keyed `meitou:editor-bar`, `BuildingPlacement.Standalone`: no town's material, the part variants of a fixed place; barman from residents `44856-rebirth.mod`, patrons from The Hub's `bar squads`), the frame holding nothing of the world (`WorldObjectRenderer.Isolated`, `GiScene.SkipWorld`), 3000 above the highest ground round the edited character, in the interior view with every floor, at
  23:00 under a clear sky without weather particles, the water and its reflection off and the frame cut at 2500 (`WorldGpu.ViewCap`: far plane and
  shadow cascades), short of the world 3000 below; headless 1280x960 Release: 4.0-4.2 ms a frame capped, 5-29 ms uncapped (**Observed**, noisy machine). The shown character stands at a fixed spot of the building's frame facing the counter; up to 5 other
  characters of the editor's list sit on the seats nearest the far tables behind it, each over 41 across from it (beyond the orbit's reach; the source's chair spots and sitting clips). Night shows
  in the dark windows. The bar's own people stand and sit in it: its residents' leader (Barman) at a shopkeeper node and first squad member (Ninja Guard) at a guard
  node, 3 patrons of the town's `bar squads` on the next seats and 3 at general nodes, all beyond the same 41, rolled with fixed seeds. A standing person (barman, guard, patron) keeps 9 across from the 5 seats reserved for the editor's characters (taken or not), from the seated patrons and from every person placed before it, a node that would crowd one being passed over (so a standing figure never stands on a sitter's feet; #1856; Meitou's own rule, 9 chosen as a body's width plus outstretched legs). Their clips run at the
  record's `play speed`, a seat's at the sitter's 0.55 of it ([animation](animation.md#at-a-machine-or-on-a-seat)); one without `loop` holds its last frame, as the simulation holds a one-shot clip, so a mod's sit-down seat clip is not replayed (#242);
  the edited character's stance preview follows the same rule.
  Base data has none: its seat clips loop (`sitting chair` a 0.033 s pose at speed 0.01, `sitting idle` 10.9 s at 1; **Verified** by probe on base data).
  The original seats a sitter with the functionality's first `animation` reference (**Verified**, decompilation, `FUN_1402a0900`). The bar stands on
  `FLatTop_Pillar01.mesh` scaled to 1500 each way with its top at the bar's ground, with 14 shrubs round it. A point light under the roof in the lamps' own colour (a quarter of
  their mean power, radius 220) fills the room; the characters take no fill of their own (**Observed**, a bare Greenlander: white, at half the lamps' power and
  with a grey fill of 0.04 on the characters alone, the skin shone and seemed to glow in the warm, dim room). The camera is the stage's
  orbit, moved across instead of shifting the projection. The stage covers the bar until its parts, the streaming and the characters are in, or at most 3 s
  after its room is laid out (the counts are global and can stay up under memory pressure). With the switch off, the stage. Metal: compiled, not yet seen on a Mac.
- **Keys**: `in editor` true while open; a mode 0 character without a body file is randomised on open (Meitou's start characters are already
  rolled). Closing in mode 0 also sets health from the CHARACTER's `starting health` (Meitou: a new race at creation gets a new body, which
  applies it; the edited look keeps stumps and prosthetics), then validates each human's inventory sections for its race (**Verified**, `FUN_1405f5d10`:
  worn hats, shirts and shoes of a race that closes them are removed, [disabled slots](game/ui-screens.md); Meitou: `CharacterEditing.EndCreation`).
- **Meitou validation** (`CharacterEditing.Apply`, `CharacterDraft.Sanitize`): player character with a person's look; creation only while
  `PlayerState.InCreation` (new game until CONFIRM) and within the start's force races; surgery needs the same race and gender, and, when the
  dialogue has not taken the money yet, the surgeon alive within 60 units (engine choice) and money > price, which it takes.
  Head/hair/beard must be the race's, sliders and poses are clamped to the limits, the name to 30
  characters. **Verified** by a scratch round trip on a test save: edit, capture, load gives the edited values with the original key set.

### Import and export

Folder `./data/character/bodies/export/` under the install, extension `.bod2` (`FUN_141539ad0`/`b10`). **Observed**: EXPORT (`FUN_1405ea410`)
needs no dialog: it writes the edited appearance record to the folder as `<NameText>.bod2` and shows "Character '{1}' exported to file {2}".
IMPORT opens `Kenshi_OpenSaveFileDialog` titled "Import character" on the folder (`FUN_1405f4dd0`); the chosen file must hold a type 66 record,
else "Error loading appearance file '{1}'. The file is in an old format or invalid." (`FUN_1405f4280`), and its look replaces the editor's. **Verified** (FcsReader + FcsWriter on the install's 12 exports): all are
type 15, one record, id 1, `1--INGAME`, name `default` or `0`, and round-trip byte-exact. Meitou (`CharacterDraft.Import`/`Export`,
`CharacterEditorPanel`): export writes that layout, overwriting a file of the same name; import sanitizes the file for its race and refuses a
race the editor doesn't offer (creation) or another race or sex (surgeon).
**Observed** (native 1.0.68 editor import/export): an imported appearance with head `99184-Newwworld.mod` exports with a different head id and explicit neutral face-slider defaults.
For rendering comparisons, use the native editor's exported result on both sides; importing the same input alone does not establish identical appearance data. Dialog (`FUN_1401a0b10`, refresh `FUN_14019fd70`, **Observed**): `CurrentFolder` shows the folder as kept (no trailing separator; "./data"
when empty); `ListFiles` gets "[..]" and the subfolders as "[name]", then (open mode) the matching files by file name with extension, item data
folder + "/" + name; ButtonUp cuts the folder at its last `\` or `/`; ButtonCancel is `Tr("Cancel")`, ButtonOpenSave `Tr("Import")` here, both
upper-cased. Order: case-sensitive (vanilla screenshot: "Yumi" before "yoshim"). Meitou: a double click (or IMPORT) on a folder opens it.

### Plastic surgeons

**Verified** by probe of the merged data: 9 dialogue lines carry `DA_CHARACTER_EDITOR` (11); the price is a `DA_TAKE_MONEY` (8) effect on the
same line (val0), gated by `DC_PLAYERMONEY` (2) strictly greater. "plastic surgeon" (CHARACTER 2132 Plastic Surgeon, leader of the bar squads
"bar plastic surgeon" / "plastic surgeon": Holy Nation, Empire Peasants, United Cities, Deadcat, Waystation, Bark, Sho-Battai...) 200;
"doctor shop" (hospital squads' `dialog leader` package) 500; Doctor Chung (Mud Town) 200, no money check; Thieves Guild surgeon free
behind `DC_FACTION_RANK`; Grey free for escaped slaves. Meitou: the surgeon is talked to; its line's DA 8 pays and DA 11 opens the editor in
mode 1, already paid ([dialogue](game/dialogue.md#meitou-design)). Opening it in mode 1 grows back a shaven head
([ai-tasks](game/ai-tasks.md), "Processing a slave shaves its head"). An unpaid `EditCharacter` (no UI sends one) is checked against `SurgeonDialogues`:
a line gated only by money or `DC_IS_RECRUITABLE`.
**Observed** (the user, base game): the surgeon's editor (its `NameText`) is the only way to rename a squad member; the portrait's `NameText`
EditBox takes no typing. Meitou matches.

## Expression reference

- Random appearance: `gender="Female"`
- Colour space: `hdr_to_gamma = false`

## Evidence index

Evidence scopes below apply only to their named sources/checks.

- Meshes per item (Verified, `@ 140537690`, `@ 1405358a0`)
- Order (Verified, `@ 140581770`)
- Body shading (Observed, HLSL `character.hlsl` main_fs; parameters Verified where noted)
- Hidden body parts (Verified, `@ 140075600`, `@ 140071f90`, `@ 140531cc0`; HLSL `skin.hlsl`)
- Hidden body regions (Meitou's; regions Verified by `BodyRegionTests` on the base game's human bodies)
- Hair meshes (Observed, HLSL; parameters Verified `@ 140532600`)
- Worn clothing (Observed, HLSL `skin.hlsl`; parameters in runtime-materials.md)
- Colour space (Observed)
