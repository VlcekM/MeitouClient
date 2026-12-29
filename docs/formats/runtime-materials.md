# Runtime materials

Original getObjectMaterial140841a50, shadow-variant140840da0, script templates and FCS callers.
Flag/caller/parameter tables retained. [Scripts](ogre-material.md), [characters](../characters.md),
[weather](weather.md). Names/flags are format facts, not copied original implementation.

## Builder contract

**Verified decompiled** strip texture field directories (below); empty diffuse→white.dds, normal→flat.dds;
DUAL normal2→flat.dds/metal2→black.dds, diffuse2 no default. Clone/cache template with textures,
flags/extra integer/biome identity (exact name separators Observed, not pinned). Technique0/pass0
sets texture UNIT names diffuseMap/normalMap/metalnessMap, not texture_alias; missing units log,
not auto-create. Explicit flag-driven scaffold/dual/interior/dust units append as in table.

**Verified** (decompiled `FUN_140845490`, `ResourceLoader::loadTextureUnit` `FUN_14044a2d0`; `StaticObject` in `deferred/objects.material`;
the original 1.0.65 in the harness): a `texture map` naming a file no resource group has is logged ("Texture '...' is missing.") and the unit
keeps the template's texture: `StaticObject` (and `FarmPlants`, which inherits it) has `black.dds` (opaque black, so gloss 1 × `specular mult`)
as `diffuseMap`. Example: `Newwworld.mod`'s `Door- heavy metal_RESKIN` (`Door_RESKIN_Texture.dds`, never shipped), on Black Desert
City's tech tower doors: the original draws them glossy black, normal-mapped by `door_n.dds`, as Meitou does
(`BuildingMaterial.MissingDiffuse`). `FarmPlants` follows from the inheritance, not from a harness frame.

**Verified** (`FUN_1409b4610`, used by the item mesh, material texture and colour map paths `FUN_140537690`, `FUN_140841a50`, `FUN_140536210`, `FUN_14044a0d0`): FCS file fields are cut to the text after the last `/` or `\`, so lookups are by bare name. **Verified** (OgreMain `ResourceGroup::addToIndex` `FUN_1802869a0`, `openResource` `0x18027f160`): a group keeps an exact-case index (a later registration overwrites) and, for case-insensitive archives, a lower-case one; `openResource` tries the exact-case name first. So `Boots.dds` (Expanded Vanilla Armor's Police boots) is not hidden by the `boots.dds` of vanilla and other mods, whichever mod registers later; Meitou's `OgreScriptResources.Find` follows this. **Observed** (the original, same mod list, compared by the user): the female "Mercenary Plated Chausses" draw Expanded Vanilla Armor's identically named, later-registered `Police/PlatePantsF.mesh` with the item's texture, as these rules predict and as Meitou does; the Police boots draw right.

DOUBLESIDED disables hardware/software culling. Flags select shader defines and caster variant;
not every material supports every flag. Parameters: tiling default(1,1,1) if either tile axis0;
threshold=alpha-threshold/255, default128; gloss=specular-mult; scaffold scale; emissive custom0;
interior viewport; dust BIOMES ground colour/noise only in supporting shader branches.
Caller template/flags and dye colour-mask texture rules must be preserved per item/body/hair/
building/feature. Script defaults remain when a field is absent; a guessed shader input is not
proof the game supplies it. Unknown paths and custom-parameter interpretation remain scoped.

### Hair and beards

**Verified**, native 1.0.68 `FUN_140532600`: the attachment's float `mipmap bias` is passed to
`TextureUnitState::setTextureMipmapBias`; float `specular` is passed to the hair shader's `specularMult`.
`character.hlsl` `hair_fs` writes gloss = selected diffuse-channel brightness × `specularMult`, clips the selected alpha channel
against `threshold`, and writes the normalized interpolated normal without a back-face sign change. `Hair` disables culling (`character.material`).
**Verified** (vanilla records and a native 1.0.68 D3D11 editor frame), `Haircut08-hobo` and `ark_beard09`: both use diffuse blue, alpha A, trilinear filtering,
mipmap bias -2 and specular 0; their shader alpha thresholds are 120/255 and 70/255.
Vanilla attachment census (slots 2 and 13): 102 records, all specular 0; mip bias -2 in 86, -1 in one, 0 in 15.
Meitou carries these fields per attachment: hair gloss uses the material multiplier; the fragment texture bias adds to the upscaler sampler bias
in colour, shadow and motion cut-outs; mip streaming reserves the corresponding finer levels. Hair keeps its interpolated normal on both sides; other shading modes retain their back-face handling.
The Metal colour pass also needs the [discard/depth workaround](../metal-backend.md#the-shader-chain).

### The builder: `getObjectMaterial` (FUN_140841a50)

| Flag | Unit name | Texture |
   | --- | --- | --- |
   | CONSTRUCTION (0x4) | `scaffold` | `construction.dds` |
   | DUAL_TEXTURE (0x2) | `diffuseMap2`, `normalMap2`, `metalnessMap2` | `texture map 2`, `normal map 2`, `metalness map 2` |
   | CLIP_INTERIOR (0x200) | `interiorMask` | content type compositor, texture `rt_interiormask`, index 0 |
   | DUST (0x40) | `dust` | `Turbulent.dds` |

| Program | Parameter | Value |
   | --- | --- | --- |
   | vertex | `tiling` | (`tile X`, `tile Y`, 0); (1, 1, 1) if either is 0 |
   | fragment | `scaffoldTiling` | `scaffolding tex scale` (float) |
   | fragment | `threshold` | `alpha threshold` / 255 (int field, default 128 when absent) |
   | fragment | `glossMult` | `specular mult` |
   | fragment, EMISSIVE | `brightness` | auto constant, type 87 = `ACT_CUSTOM` index 0 (per-renderable custom parameter; **Observed (source)** for the enum value) |
   | fragment, CLIP_INTERIOR | `viewport` | auto constant, type 110 = `ACT_VIEWPORT_SIZE` (**Observed (source)**) |
   | fragment, DUST | `dustColour` | `ground colour` (ARGB int) of the `BIOMES` record at the object's position (**Observed**: biome lookup through the terrain object). The shader reads the dust noise from the `dust` unit (`Turbulent.dds`) and uses the colour as the dust's albedo ([weather.md](weather.md)); only `objects.hlsl` and `triplanar.hlsl` have a DUST branch (**Verified** by searching `data/materials`), so a material built without the DUST flag never gets dust: by the caller table below that is every map feature (nothing in the scripts does), item and character |

### Flag word

Bit meanings from the define names the code adds (FUN_140841a50, **Verified (decompiled)**):

| Bit | Name (define) | Vertex program | Fragment program |
| --- | --- | --- | --- |
| 0x1 | `COLOURING` | yes (0x1 or 0x2 give `COLOURING`) | yes |
| 0x2 | `DUAL_TEXTURE` | (as COLOURING) | yes |
| 0x4 | `CONSTRUCTION` | yes | yes |
| 0x8 | `TRANSPARENCY` | | yes |
| 0x10 | `DOUBLESIDED` | | yes |
| 0x20 | `EMISSIVE` | | yes |
| 0x40 | `DUST` | | yes |
| 0x80 | `INSTANCED` | yes | |
| 0x100 | `INTERIOR` | | yes |
| 0x200 | `CLIP_INTERIOR` | | yes |

### Which MATERIAL_SPEC a building part uses

**Verified (decompiled)** `FUN_14054cd30`: the part's first `material`; else the building's base material (the BUILDING's first `material`,
else its town's TOWN `material`, default `742-gamedata.base`); else `360-gamedata.base`. A MATERIAL_SPEC with its own `material` list is a
collection and one entry is picked by val0 weight. Meitou: `WorldObjectLayout.FallbackPartMaterial`, `DefaultTownMaterial`.

### Callers: which template and which flags

"Has vertex colours" below means the mesh's first submesh's vertex declaration (or the shared one) has a
`VES_DIFFUSE` element (FUN_14083ff20, **Verified (decompiled)**).

| Use | Function | Template | Flags (**Verified (decompiled)**) |
| --- | --- | --- | --- |
| Building parts in the world | FUN_14057a920 | `StaticObject` | COLOURING if vertex colours; `material type` (BuildingShader): ALPHA (1) -> 0x8, FOLIAGE (2) -> 0x18, DUAL (3) -> 0x2 only with vertex colours, EMISSIVE (4) -> 0x20; always DUST (0x40); INSTANCED (0x80) and INTERIOR (0x100) from caller arguments |
| Buildings under construction | FUN_140557be0 | `StaticObject` | 0xC (CONSTRUCTION, TRANSPARENCY), 0xF if DUAL; INTERIOR unless the building is of one particular kind (type 0xb) or a flag on the object is set; also sets `upperPos` and `scaffoldTiling` (from `building height`, `scaffolding tex scale`) on the pass and shadow caster |
| Building preview / icon | FUN_140848950 | `StaticObject` | as building parts without DUST/INSTANCED/INTERIOR; part material chosen from `material match` / `material` / the base building's material, falling back to a record in `742-gamedata.base` |
| Map features | FUN_140843920 | by `texture mode` (MapFeatureMode): UV_MAPPED, DUAL_TEXTURE, FOLIAGE, EMISSIVE -> `StaticObject`; TRIPLANAR, DUAL_TRIPLANAR -> `Triplanar`; TERRAIN -> `Feature_Terrain_DX11` through the terrain material builder (FUN_140a14c90) with the one biome of `biomemap.png` at a given point; see [foliage.md](foliage.md#materials-sizes-and-grass) | COLOURING if vertex colours; DUAL_TEXTURE / DUAL_TRIPLANAR -> 0x2 only with vertex colours (else a warning "is dual texture but the mesh does not have vertex colours"); FOLIAGE -> 0x18; EMISSIVE -> exactly 0x20 (then `brightness` set to the constant 1.0 instead of the auto constant); always CLIP_INTERIOR (0x200) |
| Foliage leaves | FUN_1406d1380 (copies the FOLIAGE_MESH `leaves *` fields into `texture map` etc.) | FUN_140843920 with mode 4 (FOLIAGE) | 0x18, always CLIP_INTERIOR (0x200) |
| Items on the ground, weapons | FUN_140844030 (via FUN_140446e60) | `StaticObject` | `MATERIAL_SPECS_CLOTHING`: 0x18 if `material type` (ItemShader) > 0, plus COLOURING (0x1) when the mesh has vertex colours (the ground item, FUN_1407626e0, passes FUN_14083ff20; e.g. Building Material's `Item_Building_Materials.mesh` is tinted by them); `MATERIAL_SPECS_WEAPON`: 0; `ARMOUR`: a temporary record whose `texture map` / `normal map` are the armour's `vest texture` / `vest normalmap`, flags 0 |
| Items worn on a character | FUN_140536210 (`AppearanceBase::setupItemMaterial`) | `Skinned` | 0x10 if ItemShader is DOUBLE_SIDED (2), else 0 (ALPHA gives no flag here) |
| Clothing attachments with their own mesh | FUN_140535f20 | `StaticObject` | 0, record from the item's `material` reference |
| Farm plants | FUN_1400e70a0 | `FarmPlants` | 0, plus shared parameters `FarmParams<n>` (`plantData`); the template's own fragment program stays (flags 0 replace nothing): `Object_DoubleSided_Coloured_FP`, TRANSPARENCY and COLOURING (DX11 `DOUBLESIDED2`, which `objects.hlsl` never tests; GLSL `DOUBLESIDED`), so any `material type` is cut out and two-sided; `threshold` is still set from `alpha threshold` (**Verified**, `foliage.material`, `objects.program`, FUN_140841a50) |
| Inventory icons (render to texture) | FUN_140846060 | `RTTIcons_Base`, `RTTIcons_Coloured` (mesh with vertex colours) or `RTTIcons_DXT5N` (one item kind, 0x11) | 0x10 if ItemShader is DOUBLE_SIDED |

### Unified PBR materials (zero-config sidecars and generic channel manifests)

Meitou supports both zero-config standard PBR sidecar textures and custom packed FCS masks through a 20-bit channel
descriptor (`PbrChannels` / `PbrMaterialMode`) without altering vanilla Kenshi materials or vanilla shader SPIR-V budgets.

1. **Zero-config PBR sidecars (auto-detected per asset, freely mixable inside any mod):**
   - For any diffuse `<stem>.<ext>` (falling back to stripping `_diffuse`, `_basecolor`, `_albedo`, `_diff`, `_dif` or `_d`), `AssetLocator.FindPbrSidecars`
     checks `AssetLocator.Configured` in memory (requiring `sidecarRank >= diffuseRank` so an earlier mod's sidecar never attaches to a later mod's
     vanilla override):
     - **Packed sidecars**: `*_orm` / `*_arm` (`R` AO, `G` roughness, `B` metallic), `*_rma` / `*_rmao` (`R` roughness, `G` metallic, `B` AO),
       `*_mra` / `*_mrao` (`R` metallic, `G` roughness, `B` AO), `*_mewa` (`R` metallic, `G` emissive, `B` wildcard, `A` AO; diffuse alpha gloss).
     - **Separate unpacked maps**: `*_ao` / `*_occlusion`, `*_roughness` (or `*_gloss`), and `*_metallic` (plus `*_metalness` only when paired with
       another PBR map so vanilla Kenshi's standalone `*_metalness` files never trigger PBR) — packed asynchronously into one ORM texture on load by
       `PbrTexturePack`. The cache budgets the generated RGBA8 mip chain and applies quality, streaming and memory-pressure limits.
       Unreadable companion maps are reported as missing textures.
     - **Emissive (`*_emissive`, when paired with a PBR layout)**: full RGB emissive (`emissive.rgb * emissiveMult`,
       default `3.2`).
   - DUAL surfaces and character body/head UVs select their layouts independently. A wildcard mask supplies dye or skin tone.
     Other layouts keep the vanilla `color map` for dyeing. A separate RGB map takes precedence over scalar emission.
     EMISSIVE materials use normal alpha only if neither source is specified. Zero scalar emission stays dark.

2. **Generic `meitou.materials.json` channel manifests (arbitrary custom packings for FCS slots):**
   - Optional file beside a `.mod` file:
     `{ "scope": "mod" | "all", "layout": "orm"|"arm"|"rma"|"mra"|"mewa"|"unity"|"vanilla", "channels": { "ao": "a", "metallic": "r", "roughness": "1-diffuse.a", "emissive": "g", "wildcard": "b" }, "normalSpace": "directx"|"opengl", "emissiveMult": 4.8 }`
     (also accepts legacy `"pbrMasks": "mod" | "all" | true` as an alias for `layout: "mewa"`).
   - `"channels"` accepts `r`, `g`, `b`, `a`, `1-r`..`1-a`, `diffuse.a`, `1-diffuse.a`, `0`, `1`, `none` for `ao`, `metallic`, `roughness` / `gloss`,
     `emissive`, and `wildcard`. Roughness is inverted to gloss. Omitted selectors and `none` use full AO, diffuse alpha gloss and zero
     metallic, emission and wildcard. Invalid or duplicate selectors reject the manifest with a warning.
   - Per-record FCS fields `pbr layout`, `pbr mask` (bool/int, alias for `mewa`), `normal space` (`"directx"` | `"opengl"` | `"auto"`), and
     `emissive mult` (float) ([FCS fields](fcs-mod.md#fields-meitou-adds)).
   - **Normal-map polarity (Verified** from vertex binormal buffers on `box.mesh`, `bone_female.mesh`, `skin.hlsl`, `character.hlsl`, `objects.hlsl`
     and normal maps `ATLAS1_NRM.dds`): Meitou's world objects (`Shaders.cs`) and worn skinned armour (`CharacterShaders` worn flag / `skin.hlsl`)
     decode OpenGL green-up natively, whereas vanilla character bodies/heads (`character.hlsl`, downward `+V` mesh binormals without `1 - g`) decode
     DirectX green-down. Omitting `normalSpace` keeps Kenshi's per-shader polarity (plus flips unswizzled MEWA bodies/heads to OpenGL green-up,
     matching Kindrad's `character.hlsl`); setting `"normalSpace": "directx"` or `"opengl"` applies that convention uniformly across objects,
     bodies and worn armour (`PbrMaterialSpec.ShouldFlipNormalGreen`).
   - Precedence: per-record FCS > explicit per-asset PBR sidecar > last-loaded active mod manifest on the material record (stat-only `ARMOUR` edits
     do not flip untouched vanilla `MATERIAL_SPECS_CLOTHING`) > `scope: "all"` / `--pbr-masks` > vanilla.
     Explicit vanilla disables discovery. An explicit layout keeps its mask or fills an empty slot from matching sidecars
     (RMA also accepts the older `*_orm` name). Explicit normal space and intensity survive layout changes.
   - All PBR modes skip Meitou's heuristic metal estimator, skip vanilla's `0.7`/`0.8` character darken, keep worn gloss active, and apply rough-metal
     GI irradiance fallback indoors/at night. `OBJ_PBR_MASKS` and `CHAR_PBR_MASKS` stay undefined when no PBR assets are loaded.

## Evidence index

Evidence scopes below apply only to their named sources/checks.

- The builder: `getObjectMaterial` (FUN_140841a50)
- Shadow caster variant (FUN_140840da0, Verified (decompiled))
- Colour masks (clothing, Verified (decompiled))
