# Collision shapes

Clean-room PhysX/NxuStream facts; never link SDKs. **Verified** reader/probe checks1136 XML and
1711 cooked meshes for finite vertices/valid indices; AABB comparison checks placement axes.
`Meitou.Data.Physics`; [navmesh](../game/pathfinding.md), [zones](zones.md).

## XML, cooked data and cache

NXUSTREAM2/NxuPhysicsCollection sdk285/nxu103; Max .PxProj is exporter project, not loaded.
NxSceneDesc actors/globalPose/shapes/localPose/materials/groups; poses row-major3x3 then
translation. Cooked mesh descriptions also carry an `NxSimpleTriangleMesh` with empty points/triangles (**Verified**: vanilla `data/buildings`, `CollisionInstallTests`). A description with empty cookedData is read from those plain lists instead (Building Collision Fix: the Longhouse base and stairs; **Observed**: without it the Longhouse had no ground floor in its interior navmesh). Box dimensions half extents,
capsule radius/height, plane/sphere and mesh IDs retained. Exporter Z-up/gravity(0,0,-981).
A value field (pose, group, cookedData, points...) is looked up as an attribute of that exact case, else as a child element ignoring case
(**Verified**: NXU readers such as the pose's `FUN_140246070`, `"fff fff fff fff"`, use `FUN_140245120` then `FUN_14023f6e0`, a `_stricmp`
child search). Less Buggy Bughouse (`BughouseFix.mod`) writes `<globalpose>` on all its boxes; read case-sensitively they all keep the identity pose
and pile up at the building's origin, burying its ground floor (**Observed**, #766: the World's End Bughouse interior kept only an upper slab, no door).

Triangle blob `NXS 01 MESH`: version1,flags,convex-edge threshold,heightfield-axis0xff,
heightfield extent,vertex-count,triangle-count, floatXYZ vertices,3indices/triangle.
Flags0x08→u8,0x10→u16; u32 fallback inferred, not seen. Convex `NXS 01 CVXM` v3 contains
ICE01 blocks; CVHLv5 hasversion,vertex-count,five count ints, then hull floatXYZ. Build hull;
remaining collision tree/material indices not needed for navigation. Unknown blocks must not
be interpreted as another layout.

862 bin files startNXUSTREAM; converted XML cache (scale suffix/baked shape scale), which the original's loader prefers to the XML
([file lookup](#file-lookup)). Nonuniform Ogre scale maps(sx,sz,sy) to exporter.

### Cooked files

Layout of a `.bin` (**Observed**, from the bytes of the base game's 867 and the 278 of Project Kathun, Workshop 2840444811): `NXUSTREAM\0`, then
nested blocks, little-endian: u32 type, u32 size (from the type on), u32 mark `0x01234567`, the block's own fields and its child blocks. A text is a
u32 length, then unless that is 0 its bytes and a zero byte. A pose is twelve floats, each rotation row followed by the translation's number of that axis.

| Block | Holds |
|---|---|
| 0 > 106 | the file and its collection, whose children are the meshes and the scene |
| 5, 9 | convex and triangle mesh: text id, plain lists, then the cooked mesh (`NXS 01 ...`) with its u32 size before it, missing where the cooking failed |
| 102 > 42 | scene and actor: text id, text user properties, u32 has a body, text name, global pose, then a block per shape (25 is the body) |
| 33, 34, 35, 36 | box (half extents), plane (four floats), sphere (radius), capsule (radius, height) |
| 38, 39 | convex and triangle mesh shape: text id of the mesh |
| 32, in each shape | text user properties, text name, local pose |

**Verified** (every pair of `.bin` and XML of the base game compared): of 867, 851 hold the XML's shapes, each number within 0.01 (a scaled file's,
against the XML's times its scale, within 0.05); 13 hold a mesh without data
(the `destroyed boundary` files of the storm buildings and two tech towers); `RuinBlock01_COL.bin` has no XML; `chest1.bin` and `chest1_1.1.bin` hold another box
than `chest1.xml` (half extents 7.209, 5.136, 3.715 against 5.067, 3.496, 3.293) and a ground plane. A mod's pair can differ more: Project Kathun's
`SmallHouse1InteriorTrigger.bin` holds a box half the size of its XML's, and with the XML's the interior mask cuts the ground round the house and
nobody gets in (#4004).

Meitou (`CollisionFile.ReadFile`, `CookedCollisionReader`): the cooked file beside the XML gives the shapes where they differ from the XML's by more than
0.01 (engine choice: within it the XML's decimals are kept). The XML is read where the cooked file has a mesh without data (engine choice: what the
original does with one was not read) or cannot be read (said once in the log): a block that runs past the one it stands in, or no file, collection or
scene block, as in a file cut short. A file with all of them and no shape is an honest empty one (`Ghostown_House05_COL.bin`, like its XML). The closing
block of every file (type 108) is not read: its size runs 4 bytes past the file's end.

### File lookup

**Observed** (machine code: `SimplePhysXEntity::createBT` at `0x1404cd4f0`, the cooking step `0x1407e5ba0`, the XML opener `0x1407e53f0`;
each cuts the record path to its bare file name with `FUN_1409b4610`): the folders a record writes never matter. The game first asks whether
any resource group holds the name (none: the part gets no collision and the log says `Missing collision file`). It then looks in every group
for a cooked file, the stem plus `.bin` (a scaled part: the stem, `_`, its scale's x, `.bin`), and uses that without reading the XML; only
without one does it open the XML by bare name through Ogre (`openResource`, every group searched) and cook it beside that file. So a mod's
file of the same name replaces the base game's, the last enabled mod holding it winning ([overview](overview.md#resource-lookup-and-mod-overrides)),
except where a cooked file of the name exists: the base game ships cooked files beside many XMLs, and those win over a mod's XML unless the
mod ships its own cooked file. Meitou (`CollisionPaths.ResolveCollision`, for every file the collision cache reads and for door frames) reads
the XML beside the unscaled cooked file of the name (and that [cooked file](#cooked-files)), else the XML found by bare name (General first, then
the other groups; an enabled mod's `RE_Kenshi.json` rebind of that file applies, [rekenshi](rekenshi-data.md)), else the path as written. It checks the unscaled cooked name for every part: a scaled part whose own cooked file is missing, where the base game has the
unscaled one and a mod replaces the XML, keeps the base files in Meitou but uses the mod's XML in the original. **Verified** (every BUILDING record of
the base game and of Project Kathun laid out, intact and ruined): each scaled part whose cooked file differs from its XML has a cooked file of its own
scale too, holding the unscaled one's shapes times the scale, so the unscaled one gives them the original's shapes. A cooked file with no XML
beside it is passed over. A mod may ship only scaled cooked files:
sideways wall ramp (Workshop 2861093986) has `Wall2 Side Staircase L_col_0.6.bin` / `_1.1` / `_1.7` / `_2.2` and no `_col.bin` beside its XML, so its
scale-1.1 ramps use `_1.1.bin` in the original and the XML in Meitou; that file's convex hull is the XML's cooked hull times 1.1 (**Verified**,
bytes compared: its first vertex -53.24, -107.64, 48.07 is the XML's -48.4, -97.85, 43.70 × 1.1), so both give the same shape. Its XML's
`cookedData` runs over several lines and its convex `points` are empty; the reader joins the lines and decodes the CVXM hull (8 vertices).

## Placement and groups

**Verified** C(x,y,z)=(x,z,-y) wins398-part AABB comparison. World point=building.position+
building.rotation*(scale*C(globalPose*(localPose*p))). **Verified** for a shape with both poses translated (`ShieldBridge_COL.xml`: walkboard triangle
mesh with localPose translation (845, 124, 0), boxes with globalPose translations; placed tilted at 47.16): the original tile's deck polygons lie at the
walkboard's deck height to 0.1 ([pathfinding](../game/pathfinding.md), shells). Collision uses BUILDING node, not render
part offset (**Observed** loader); door uses its own node and parent's scale. File groups are
not final game groups: loaders assign per part/building/foliage, nav mask0x809de40. Group table
and shape-to-triangle branches retain floors/stairs/doors/ground/obstacle distinctions. Do not
use every rendered triangle as collision or infer PhysX actor dynamics from appearance.

### Which file a building part uses

| Field (`fcs.def`) | Record | Meaning |
|---|---|---|
| `xml collision` | BUILDING_PART | the part's static collision, a PhysX NxuStream XML file |
| `destroyed collision` | BUILDING_PART | replaces `xml collision` while the building is destroyed (and the part has a `destroyed mesh`) |
| `phs or mesh` | BUILDING_PART | the **render** mesh; collision never comes from it |
| `interior mask` | BUILDING | a part whose `xml collision` is the indoor trigger hull; its `phs or mesh` is the render mask that cuts terrain, foliage and map features ([render-interior-cut](../render-interior-cut.md)) |
| `destroyed boundary` | BUILDING | navmesh cutter for a destroyed interior (PhysX XML) |
| `collision` | FOLIAGE_MESH | the foliage piece's collision (XML; `.phs` allowed by the schema, none used) |
| `physics file` | items | dropped-item physics (not used by the navmesh) |

- **Verified** (probe over the base game's 603 BUILDING records and the 1,019 distinct parts they reach through `parts`
  and `interior`, recursively): 546 parts name an `xml collision` (2 of them name a file that is not in the install, `moorhouse01-upper.xml` and `moorhouse01-upper2.xml`, with no `.bin` either; an earlier scan counted 12 parts and 3 files, probably a case-sensitive lookup, see "Reader" below:
  the two Moor house upper floors), 7 a
  `destroyed collision`; 1,012 parts name a `.mesh` in `phs or mesh` and 1 a `.phs`. All 59 `interior mask` parts have an
  `xml collision`. FOLIAGE_MESH: 354 of 748 have a `collision` file, all `.xml`.
- **Verified** (`Zones_PlacePartMesh`, FUN_14055f6e0): only `xml collision` / `destroyed collision` create collision
  (a physics loader object, FUN_1400f3ce0). A part without one gets only a `PhysicsCollection::StaticEnt` or
  `RotatingEnt` for its render entity, and none of their virtual functions calls PhysX (checked: they only touch Ogre
  nodes and materials), so **parts without `xml collision` are invisible to the navmesh**, whatever the building's
  `path mode`. The `phs or mesh` file must contain
  `.mesh` or nothing is created (as [zones.md](zones.md#placement-files-and-assembly) says), so the one `.phs` part draws nothing.
  Example (**Verified**, record and install): `Shelves` (664-gamedata.base, OBSTACLE interior furniture) has one part, `shelves01`, with no
  `xml collision` (a `shelves01.phs` lies beside its mesh, named by nothing): nothing collides with it, so by the rule above the original walks through it too (issue #597).
- Buildings by `path mode` and whether any exterior part has an `xml collision` (**Verified**, probe):

| path mode | with collision | parts but no collision | no parts |
  |---|---:|---:|---:|
  | 0 IGNORE | 61 | 29 (tents, farms, carpets) | 2 |
  | 1 PROJECTED | 83 | 0 | 1 |
  | 2 OBSTACLE | 259 | 29 (signs, banners) | 16 |
  | 3 WALKABLE | 122 | 1 | 0 |

- Farms (**Verified**, probe of the loaded BUILDING records named "Farm"): every outdoor farm (all crops, S to XL) has one
  part, `farm posts` (`farm_poles1.mesh`, bounds about 103 x 150, the same for every size), with no `xml collision`; the indoor
  farms (`indoor_farm1_part`) have collision. An outdoor farm has a static box round its plants instead ([placement](../game/buildings-production.md), "Too close to another building").

### Collision groups (Observed, FUN_14055f6e0 and the loaders)

| Group | What |
|---|---|
| 5 | door parts (a building with the door flag; Meitou: any `doors`-list building) |
| 6 | foliage collision, FOLIAGE_MESH `walkable` false (Foliage_PlaceOne FUN_1406d2410) |
| 9, 10, 11, 12 | ordinary building parts, `building floor` 0, 1, 2, 3 (4 and up use 9, Observed in code: the switch only knows 1..3) |
| 13 | the `interior mask` part's collision (indoor trigger hull, FUN_140553870) |
| 14 | walkable foliage (`walkable` true), foliage-placed objects with an owner, and map features (`MapFeature`, FUN_140399ac0, **Verified**) |
| 15, 16, 17, 18 | `is stairs` parts, floor 0..3 |
| 19, 20, 21, 22 | parts of `is exterior furniture` / `is interior furniture` buildings, by the building's floor |
| 23, 24, 25, 26 | `passable` parts and every part of a `path mode` IGNORE building, by the building's floor (also FUN_1400dfb80: floor + 23) |
| 27 | `is unwalkable roof` parts |
| + 14 | added while the building is under construction and its progress is below `build threshold` × the total (so floor-0 parts become 23, like passable ones) |
| 2 | the terrain (Observed: the ground-height rays' masks `0x204` and `0x4004` pair it with floors 9 or foliage 14; the interior-ambience ray `0x2004` is 2 + 13, [audio.md](../audio.md#interiors)) |
| 3, 4 | other physics objects (items, FUN_1407626e0, FUN_1407e7460); not used by the navmesh |

Assignment order (`FUN_14055f6e0`:183-330, **Verified**; later tests win): 9 + floor for floors 0..3, else 9; `is unwalkable roof` 27; `is stairs` 15 + floor for floors 0..3, else unchanged; then `passable` or path mode IGNORE: 23 + object floor, else an owner that is `is exterior furniture` / `is interior furniture`: 19 + object floor (object floor 0..3, else 0). The floor is the part's own `building floor` (raw, not clamped), except that a furniture owner's base and stairs groups, and the passable / IGNORE and furniture groups always, use the placed object's floor (int +0xa4, loaded from `floornum` of the placed building's state, 0 without one; `FUN_140552b70`:48-57). Meitou: `BuildingShape.CollisionGroup` (the navmesh gatherer's, and the nest pieces' ground ray, [nest debris](zones.md#nest-debris-and-loot)).

The character's ground ray (`FUN_14065f160`, **Verified**: from 20 units above the position of the movement's nav agent, or of the feet when
it has none, straight down; the hit's height becomes the feet's) uses mask `0x7de04` (groups 2, 9..12, 14, 15..18) outdoors and `0x7f9e00` (groups 9..12, 15..22) when the
character is in a building; the hit's group and BUILDING decide the footstep surface (`interior material` / `exterior material`, [audio](../audio.md#characters-footsteps-combat-voices)). No per-shape physics material is
consulted (`FUN_14065df80` reads only the group and the hit object).

<a id="floor-number"></a>**Floor number** (`getFloor`, vtable slot `0x60`, **Verified**: decompile, the exe's vtables read by RTTI name): `RootObject::getFloor`
(`FUN_1400d1f80`) returns the int `+0xa4`; `Character`, `CharacterHuman`, `CharacterAnimal`, `Building`, `UseableStuff`, `TurretBuilding` and `WallBuilding` are
among the 46 classes whose slot is that function (`RootObjectBase`, the platoons and the zone map's dummy handle return 0, `FUN_1405957a0`); slot
`0x128` (`FUN_1400d1f90`) writes it.
- A character's is set every update (`FUN_1405c7c30`) from `CharMovement::getCurrentFloor` (`FUN_1406610e0`): a carried one takes its carrier's; one in a
  bed or cage (`+0x2f8` set, the building's handle at `+0x300`) that building's; else the floor of the group its ground ray last hit (movement `+0x334`,
  `FUN_1409b1850`): groups 10, 16, 20, 24, 29 give 1; 11, 17, 21, 25, 30 give 2; 12, 18, 22, 26, 31 give 3; 27 gives 4; every other 0 (the terrain, floor-0
  parts and stairs, walkable foliage). A movement without a nav agent (`+0x320`) keeps the last.
  Meitou: a carried one is placed at its carrier; one in a bed or cage takes that fixture's floor (`SightMap.FloorOfFixture`: the floor its
  object stores, `Fixture.Floor`, an interior layout object's layout floor or a player's piece's site floor in the building it was placed in,
  else the floor at its position; a piece placed in a house is in the house, `SightMap.BuildingOfFixture`), and the interior view hides it
  with its bed or cage (`InteriorView.CharacterAboveViewed`), so a sleeper whose body lies past its bed's floor over a lower one stays hidden
  with the bed (#2305); any other the floor of the highest upward-facing floor surface under its feet (`InteriorVolume.FloorAt`).
- A building's is its state's `floornum` (above). The factory (`createBuilding` `FUN_14057cc70`) writes the floor only when handed one of 0 or more: the
  level and save loader (`FUN_140583400`) and its four other callers that load or place data pass -1, a player's placement the build ghost's floor
  (`FUN_1404d72a0`).
- So a character on the terrain or anywhere on a town wall (its part's `building floor` is 0: `meitou-tools record "Wall Level 04"`) has floor 0, as has
  a turret whose state stores 0: of the base game's 695 level turrets 584 store 0, 84 store 1 and 27 store 3 (`meitou-tools objects 0 0 1000000`, the
  `floornum` of each turret line). What the floor decides: [work distance](../game/buildings-production.md#work-distance),
  [sight and light](../game/perception.md). Meitou: `SightMap.FloorOf` / `FloorAt` (a building's storey in or on it, 0 outdoors; a wall has no room).

### Shape to triangles (Observed, FUN_1403c1cf0)

| PhysX type | Triangles |
|---|---|
| 2 box | its 8 corners and 12 triangles (PhysX utility functions) |
| 3 capsule | a 16-sided tube around the capsule's axis: radius r, half length h/2 + r, no caps rounding; 32 vertices and 32 triangles, the sides only (both ends open) |
| 5 convex | the hull (FUN_1403c0c00) |
| 6 triangle mesh | the mesh's triangles (FUN_1403c0e80) |
| 0 plane, 1 sphere, 7 height field | nothing |

**Verified** for the capsule (`tile37.16.hkt` against `Vast_Centipede_Wreckage_COL.xml`, two capsules placed at scale 1 with a tilted rotation,
probed every 20 units; `CollisionTriangulator`): one face of the original's tile lies on a side face of Meitou's prism to 0.1 over 94 samples, and
beyond the upper capsule's end the tile holds the flat end's full-radius top (1546 against Meitou's 1549; a rounded cap would stand ~1386 there).
So the ring, its phase, the half length h/2 + r and the placement order above are the original's. The `.bin` beside it holds the XML's numbers.
The ends are open: the capsule branch grows the vertex and triangle arrays by 32 each and writes two triangles per side, sixteen times (**Verified**,
`FUN_1403c1cf0`). The tile agrees (**Observed**, `tile37.16.hkt` against the gathered geometry, sampled every 8 units): where a closed prism's
end disc would lie less than 18 over the sand the tile has faces on the sand, where a side does it has none. Meitou's navmesh takes the same open
tube (`ZoneGeometryGatherer.AddShape`, `CollisionTriangulator.CapsuleTubeIndices`); `CollisionTriangulator` closes the ends with flat fans after the
tube for its other users (ragdolls, picking, interior volumes). What the original builds from the tube: [pathfinding](../game/pathfinding.md), #2769 under "Map features".

### Rays and back faces

A ray meets a triangle mesh only on the front of a triangle, the side the normal (b - a) x (c - a) of its winding points to; one met from behind lets
the ray through. PhysX answers back faces only for a shape flagged `NX_MESH_DOUBLE_SIDED`, and the game's rays pass no flag for it. **Verified**
(the game's own `PhysXCore64.dll` and `PhysXCooking64.dll` called from a scratch program with the cursor ray's arguments, below: a quad answers from
its front and not from behind, and from both sides with the flag; a box answers no ray from inside it). **Verified**: all 1686 triangle mesh shapes in
the install's collision XMLs have the flag false, and the loader's callbacks (`FUN_1407e9860`, `FUN_1407e9bc0`) change no mesh flag. A mod's file that
names no `meshFlags` gets the loader's default, 1, smooth sphere collisions alone (**Observed**: the value its writer `FUN_14021ef20` leaves out; the
reader `FUN_140217250` changes it only when the element is there). The cursor's ray is `raycastAllShapes` with the hints shape and distance
(`FUN_1409b37a0`), one hit a shape, so a mesh answers with its nearest front face. The axis map to world space is a rotation and keeps the winding.

Meitou: `FloorSurfaces.RayFront`, for the rays of the pointer, the build ghost and the strategy camera on a building with rooms
([building picking](../game/ui-input.md#building-picking-and-selection)), and `FloorSurfaces.FacesUp`, for the looks straight down: the
[floor number](#floor-number), the footstep surface, the ground under the feet and the support under a use marker. So the underside of the slab
overhead gives a point close under it no floor number. Traditional Japanese Buildings closes its rooms with a ceiling that
belongs to floor 0 and faces down: the ray from above goes through it to the furniture and the floor (#3328). Not modelled: a file that sets the
flag. Counted from either side: the looks straight up (`FloorSurfaces.LowestAbove`, what covers a point; `CeilingAbove`, what a ceiling ghost hangs
from) and the pick of a building as a whole (`WorldPicking.RayMesh`), whose triangles have the navmesh's winding. A part placed with a mirroring
scale keeps its front outside (engine choice, the original's handling was not read; one map feature of the base game, `4470-Newwworld.mod` in
zone 11.6, is mirrored).

## Item physics

Items with `has collision` true get a PhysX object in `FUN_1407626e0` (entity callback) at the item's pose: position `+0x48`, orientation `+0xb0` (**Verified**, decompile). A WEAPON or a severed item (`+0x1da`, below) whose `physics file` contains `.xml` (`FUN_140132570` on `DAT_14170f424`) gets a `SimplePhysXEntity` from that file; any other a static box the size of its mesh's bounds, centred on them (the mesh: `ground mesh`, else `mesh`, else `steel1.mesh`, `FUN_140760300`; a weapon that exists bare takes its `bare sword` for `mesh`, not modelled: Meitou uses `mesh`) (`StaticBoxEntity`, built by `FUN_1404ccf40` through `FUN_1407e38c0`). Without `has collision` none, so the mouse ray cannot hit it. Base data (**Verified**, probe over the merged records): all but 10 items have collision (2 rugs, 8 limb stumps and legs); 29 of 48 weapons name an `.xml`. Meitou picks a ground item by these shapes where it draws it (`GameHost.GroundShape`; engine choice: a collision file missing from the install falls back to the box); a severed limb by its file only while its fall is known, one loaded from a save by its box, as in the original (**Verified**: only `FUN_14075d9b0` sets `+0x1da`, the item save and load leave it, and `FUN_14036f950` activates loaded items with it false).
- Placed items (`+0x1d9` 0): raised, then a ray down (`FUN_1409b6a90`, mask `0xf07f9e04`, or `0x7f9e04` when `+0x13c` is 2) turns the up axis to the ground normal (**Verified**; a WEAPON ignores the normal and is planted, the types differ: [dropped item placement](../game/carry-loot.md#dropped-item-placement)). Groups 28–31 (**Observed**).
- Severed items (`+0x1d9` and `+0x1da` set by the sever, `FUN_14075d660` and `FUN_14075d9b0`): no ground snap, so they keep the bone's pose; group 3, or 4 when the item type is not 0xb (**Verified** the value written to the descriptor's `+0x70`; **Observed** that it is the group). The object is dynamic: the 4th argument of `FUN_1407e30d0` is `+0x1da == 0`, false here, and `FUN_1404cde30` sets its `+0x10` flag from it (**Observed**).
- No velocity is written on this path (**Observed**: none in `FUN_1407626e0`, `FUN_1404cde30`, `FUN_14075e5d0`, `FUN_140763fa0`).
- The 28 `Severed …` ITEM records of rebirth.mod (`item function` 17, `persistent` 0, `weight kg` 1, `has collision` true; **Verified**) all name `data/character/meshes/human/arm_mesh_collision.xml` (**Verified**): one `NxActorDesc` "Capsule" with a body, capsule radius 0.691524 and height 5.464595, local pose rows `0 -1 0`, `0 0 -1`, `1 0 0` with translation `2 0 0`, body `mass` 1 and `angularDamping` 0.1. Values used as the file gives them (**Observed**: no unit conversion, as in the ragdoll files).
- `persistent` 0 returns from `FUN_14075e5d0` before the parameter toggle (`FUN_140336d10`); 1 to 3 select a toggle or a position copy (control flow **Verified**).
- Scene gravity 98.1 and the sleep thresholds are those of the ragdoll scene ([ragdolls](../game/ragdolls.md)); item material index 0 (**Observed** as the default material).

## Expression reference

- File format: NxuStream2 XML: `sdkVersion="285"`; `nxuVersion="103"`; `PhysicsExport SDK="2.8.5"`; `LengthUnit Type="centimeters"`

## Evidence index

Evidence scopes below apply only to their named sources/checks.

- File format: NxuStream2 XML (Verified)
- Collision groups (Observed, FUN_14055f6e0 and the loaders)
- Shape to triangles (Observed, FUN_1403c1cf0)
