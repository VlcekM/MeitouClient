# Game data overview

## Install layout

**Observed:** Steam Kenshi install, 2026-10-04. `data/` contains records, art and world data;
`mods/` contains local mods. `fcs.def`, `fcs_enums.def`, `fcs_layout.def`, `fcs_theme.def`
define editor schemas. `resources.cfg` supplies Ogre search folders; `Plugins_x64.cfg` loads
D3D11, ParticleUniverse and Terrain. Engine stack: Ogre, MyGUI, PhysX 2.x, Havok, Wwise, OIS,
Steamworks. Saves use `%LOCALAPPDATA%\kenshi\save\` unless `User save location=0` selects legacy
`save/`; see [save.md](save.md).

## Load order

**Verified:** headers and decompiled Kenshi loader (`FUN_14086ab20`, `FUN_1408693a0`,
`FUN_140870ae0`), except observations explicitly marked below.

1. Core files, exactly `data/gamedata.base`, `data/Newwworld.mod`, `data/Dialogue.mod`,
   `data/rebirth.mod`. Types 16,16,17,17; record counts 9,399/2,511/39,077/8,571. Each header
   depends on preceding files; base references Newwworld, Dialogue references rebirth.
   No scan; failed core logs an error and continues. Core list is initialized only if
   `data/mods.cfg` exists or can be created (missing file is created empty).
2. Core language `.translation` (`locale/<code>/<code>.translation`, same record format) for the language chosen from `settings.cfg` ([localisation](localisation.md)).
3. Mods in `data/mods.cfg` order, then the translation of the first mod that has one (`<folder>/locale/X/X.translation`; that mod also sets the language). Header
   dependencies do not affect runtime order. Unopenable/invalid mods are skipped and collected
   in one ignored-files dialog ([failed files](fcs-mod.md#files-that-fail-to-load)).

`mods.cfg`: text-mode lines up to 999 characters, CRLF accepted, empty lines skipped, **no
trimming**. First character `#`, `/`, `;` means comment. Suffix after last dot must equal
case-sensitive `mod`; preceding text is the name. Ignore Newwworld/Dialogue/rebirth; `.base`
fails extension check. Names resolve case-sensitively; missing names log and skip, duplicates
load once at their first position. Merge rules: [fcs-mod.md](fcs-mod.md#merging).

Discovery (`FUN_14086f7a0`, launcher `FUN_140127890`) uses one name-keyed table:

- Steam running: subscribed items via `ISteamUGC` install info; first sorted file ending exactly
  `.mod` supplies its filename stem as name. **Observed** location:
  `steamapps/workshop/content/233860/<item id>/`; item folder name is irrelevant.
- Local sorted subfolders D containing `mods/D/D.mod`, replacing workshop entries of the same
  name. Other `.mod` files in `data/` are not discovered.

**Meitou difference:** `LoadOrder` cannot query subscriptions; it scans every downloaded item
in `GameInstall.WorkshopDirectory`, in folder-name order. Each loaded mod retains its folder
for art, translations and its world layer ([zones](zones.md#mods)). A record path `.\mods\<name>\x` resolves into that mod's folder (Workshop or
local; `CollisionPaths.Resolve`), used for collision, interiors, body files and attachment points (#93). A path found
nowhere as written falls back to its bare file name in the resource index (`GameResources`). Collision files go by bare name first, as the
original opens them ([collision](collision.md#file-lookup), `CollisionPaths.ResolveCollision`), and race `editor limits` too (below).

**Verified** launcher (`FUN_140125df0`, save `FUN_140120bd0`): active entries first in cfg order,
remaining mods dependency-sorted; unknown dependency names dropped, cycles omitted (saving
therefore drops them). Headers of a type above 15 are read for display (`FUN_1406be050`: four strings cut at 2048 bytes and a
NUL; dependencies and references split at `,`, empty parts dropped, untrimmed, each cut before its last dot unless that is the first
character, `gamedata.base` skipped); missing references/dependencies warn without blocking. `data/__mods.list` remembers names without
extensions; newly found names start enabled. Rewritten with visible names; without Steam old
missing names remain. **Observed:** beyond 1000 entries it restarts. Save writes enabled
`<name>.mod` in displayed order.

### Name encoding

**Verified** (kenshi_x64's boost::filesystem `windows_file_codecvt`: `MultiByteToWideChar` / `WideCharToMultiByte` with the ANSI code page,
the OEM one if file APIs are set to OEM, no best fit, default character `?`; narrow `std::ifstream` + `getline` for `mods.cfg` and
`__mods.list` (`FUN_14013d680`); discovery `FUN_14086f7a0` lists folders and files wide (`FUN_1409b8070`, `FUN_1409b7c50`), converts the
names to narrow and builds a Workshop mod's path from its narrow file name; the loader converts its path to
wide): file and mod names are bytes in the system's ANSI code page. A name with a character the code page lacks gets `?` there and then names
no file: a local mod folder is not found, a Workshop mod is listed under the `?` name and fails to load. `mods.cfg` and `__mods.list` lines
are taken as bytes (a byte-order mark stays part of the first line) and written in that code page. Header dependency strings are compared
byte for byte with those names, so an FCS-written (UTF-8) dependency on a mod whose name is not ASCII only matches under a UTF-8 code page.

Meitou (`GameNameEncoding`, `ModList`, `ModHeader`, `GameDatabase`): on Windows the code page of `GetACP` for the name lists, header
dependencies and references, and the names the loader uses; a references string over 2048 bytes keeps 2048 (the launcher leaves its last
byte unset there and reads on past the buffer). Elsewhere UTF-8 (Meitou choice: no such code page exists there).

`--utf8-names` (`GameNameEncoding.UseUtf8`, Meitou choice) takes UTF-8 on Windows too, so systems with different code pages in one
multiplayer session read the same names and make the same ids from them (the loader's `<number>-<mod name>` instance ids and `-INGAME` ids
embed the name's bytes); a `mods.cfg` written in a non-UTF-8 code page then misreads its non-ASCII names, so it goes with a mod list written
for the session.

FCS differs: `InheritFiles` fixes gamedata.base, Newwworld.mod, Dialogue.mod, coltontown.mod,
Nizu.mod, Mohamad.mod, rebirth.mod and also searches cfg entries under `data/`.

**Observed:** `.info` XML `ModData` stores id/name/tags/visibility/lastUpdate; no defined `.info`
string in the engine. Its `id` is the mod's Steam workshop item: a downloaded item's `_<name>.info` holds its folder's number (Forgotten
Buildings, 1679230269), and a local mod uploaded from its own folder keeps one with its item's id; a mod never uploaded has none. Resource scan skips `_`-prefixed files.

## Resource lookup and mod overrides

`resources.cfg` lists about 100 FileSystem folders in General. Ogre resolves bare filenames
across folders. `mods/readme.txt` describes art replacement under `mods/<name>/<same relative path>`.
**Verified** (`FUN_140449e60` and about 50 other callers of `FUN_1409b4610`): record file fields are cut to
the bare name before Ogre is asked, so the relative path does not matter; within a group the location
registered last wins ([runtime-materials](runtime-materials.md)), i.e. the last enabled mod holding the name.
**Observed** with a 1,174-mod list: 2,710 base files replaced this way by 95 mods (textures, meshes).
Letter case of paths is not reliable in the original data: `resources.cfg` and the particle renderer say `data/particles/textures`, the folder is `Textures`; a mesh links `mammal_beak.skeleton`, the file is `Mammal_beak.skeleton`; a record names `automine.xml`, the file is `automine.XML`. `GameFiles.Resolve` finds the real path on a case-sensitive file system (**Verified** on Linux with an LD_PRELOAD check of failed lookups over load plus a minute of play on a large save: these three, all found afterwards; area switches, menus and the editor were not covered).

How the game opens its other files decides whether a mod can replace them (**Verified**, decompiled):

| File | Opened by | Mod copy applies |
|---|---|---|
| `.material`, `.program`, `*.pu` scripts | Ogre script parse of every location, mods' too | material: first definition wins (mods cannot redefine); PU system: last wins (`createParticleSystemTemplate` deletes the old template) |
| race `editor limits` XML | `AppearanceManager::loadEditorXMLData` (`FUN_140077090`): `StringUtil::splitFilename`, then `openResource(bare name, "Editor", search other groups)` and `Document::open(IDataStream*)` | yes (**Verified**, disassembly and imports): the last enabled mod's `editor/` copy replaces the base game's, as More Character Making Sliders (Workshop 2361361299) ships them; Meitou: `CollisionPaths.ResolveEditorData` |
| `names*.txt`, `tips.txt` | `resourceExists`/`openResource`, group General (`FUN_140641d80`, `FUN_14091a280`) | yes |
| `areasmap.tga` | `Image::load`, group Overlaymaps (`FUN_140408fa0`, `FUN_140408970`) | yes; mods may ship it RLE-compressed (TGA type 10) |
| `biomemap.png`, `blendMap.png`, `new_overlay.X.Y.png`, `watercolourmap.png` | the same image loader, group Overlaymaps (biome and blend maps `FUN_140408fa0`; overlay tiles `FUN_140a145b0`; water colour map `FUN_1409d70f0`) | yes (**Observed**: a mod's `newland/land/overlaymaps/watercolourmap.png` recolours the water); Meitou reads all four through the same lookup (`TerrainMaps.Overlaymap`), the install's files when no mod ships one |
| `fogfeatures.dat`, `features.dat` | `openResource`, group Landscape only (fog volumes `FUN_14010f060`; map features `FUN_14039a4d0`, after `resourceExists`) | only from a folder mapped to Landscape (**Observed**: a mod's `newland/land/textures` copies add their fog sphere and map features; copies in `newland/land`, a folder of Overlaymaps, change nothing); Meitou reads both through the same lookup (`GameResources.Resolve`), the install's files when no mod ships one |
| `newland/land/fullmap.tif` | terrain plugin `fopen` of a fixed path (`FUN_140874930`) | no |
| `newland/land/blendinfo.dat` | `fopen` of a fixed path in the zone map loader (`FUN_140a12220`) | no |
| `newland/land/navtiles/seeds.def` | a fixed path (string at `0x1416cc610`) | no |
| `*.bnk` | Wwise low-level IO, base path `data/audio/` (`FUN_140259620`) | no |

**Observed:** mods that need the fixed-path files and the banks ship an `RE_Kenshi.json` for the third-party RE_Kenshi loader
(`FileRebinds` path map, `SoundBanks` list; most such files list native `Plugins`); vanilla ignores it. Meitou applies `FileRebinds`
([RE_Kenshi data entries](rekenshi-data.md)).

**Verified** `FUN_140816d90`: after base folders, walk active mods in cfg order; add subfolders
holding files to matching base resource group, default General. Skip `leveldata`,
`newland/leveldata`, `locale`, translation folders. Add mod root only for files other than
`.mod`, `.translation`, `_`-prefixed metadata/images.
**Observed** (original in the harness on a cp1252 Windows, Party Heels, workshop 3404434978): a subfolder named outside ASCII is registered
by its UTF-8 bytes (`kenshi.log`: `items\armour\meshes\备份`), yet the top-level `HighHeels03_F.mesh` (legs and heels) is drawn worn and in the
icon, not the later-registered `备份` copy (heels only). Meitou leaves every mod subfolder whose path below the mod folder is not ASCII out of
the index (`OgreScriptResources.AddModFolder`, `Skipped`); a mod folder named outside ASCII is indexed as before.

## MyGUI XML

**Verified** (`AppearanceManager::loadEditorXMLData`, `FUN_140077090`, imports): the game reads XML such as a race's `editor limits` with
`MyGUI::xml::Document::open` and reads attributes with `Element::findAttribute`. A tag may repeat an attribute; the first is used.
AnimeRace Face+'s `asd*_EditorData.xml` (Workshop 3660471163) repeat `mid` on `Neck width`, which a strict XML parser rejects.
**Verified** (MyGUI 3.2 source, `Document::parseTag`, `checkPair`): after a quoted value the next attribute starts at once, so attributes need
no white space between them; More Character Making Sliders' `editor_data_*.xml` write `max="100"mid="0"name="..."` (Meitou: `MyGuiXml`).

## Format inventory

**Observed** counts under `data/`; confidence and detailed verification live in each reference.

| Files | Reference / known boundary |
|---|---|
| 4 `.base`/`.mod` | [FCS records](fcs-mod.md) |
| 3277 `.mesh`, 365 `.skeleton` (one empty) | [Mesh](ogre-mesh.md), [skeleton](ogre-skeleton.md) |
| 3995 `.hkt` | [Havok tagfile](havok-tagfile.md) (SDK `hk_2014.2.0-r1`); animations and [navtiles](../game/pathfinding.md) |
| 181 `.material`/`.program`, ~90 shader/compositor files | [Materials](ogre-material.md), [runtime](runtime-materials.md), [post](post-processing.md) |
| ~3900 `.dds`/`.png`/`.tga` | [DDS](dds.md); standard images |
| 701 `.zone`, 14 `.level` | [Zones](zones.md); `.level` type15/headerless; native level paths `newland/leveldata/[<core file>/]leveldata.level` (**Verified** FUN_140870ae0) |
| 1 `globalPathing.path` | Unknown layout |
| 256 `.raw`, 1 `fullmap.tif` | [Terrain](terrain.md); legacy257² uint16/4097² world; current16385², height=raw*9800/65535 |
| 3 `.dat` | [Features](zones.md), [fogfeatures](fogfeatures.md), [blendinfo](terrain.md) |
| 1158 `.xml` (1125 collisions), 862 `.bin` | [Collision](collision.md), [MyGUI](mygui.md) |
| 53 `.layout`, 93 `.pu`, 24 `.bnk` | [MyGUI](mygui.md), [particles](particle-universe.md), [Wwise banks](wwise-bnk.md) (**Verified** v112 hierarchy; Vorbis decoded) |
| ~200 `.phs`/`.bod2`/`.body`/`.PxProj` | [PHS](phs.md), [bodies](../characters.md); `.PxProj` are Max projects, not loaded |

## World data (Observed, folder names only)

`newland/land/`: fullmap.tif, biomemap.png, blendmap.png, areasmap.tga, blendinfo.dat,
features.dat, fogfeatures.dat, navtiles/, overlaymaps/, textures/. Also newland/leveldata.level,
newland/Assets/, data/leveldata/*.zone and platoon/. `data/land/` grasssplits/navtiles/overlaymaps/
textures hold older or shared world data.
