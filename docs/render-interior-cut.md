# Interior cut

What lies inside a building's interior mask is not drawn, so a room dug into a hillside shows its floor and no grass
grows through a bar's floorboards. `InteriorMaskRenderer`; consumers: terrain, foliage, map features, particles.

## Original

- **Verified** (installed `interiormask.material`/`.hlsl`, `workspace.compositor`): node `InteriorMask` draws render queues
  16-17 into `rt_depth_range` (RG16F, cleared 0, no depth buffer) twice: culling clockwise writing G, culling anticlockwise
  writing R, each value view depth + 1. Readers sample it as `rt_interiormask`: `if (w < G) clip(R - w)`, i.e. a fragment
  more than 1 unit beyond R and before G is cut. The water reflection binds a 1x1 dummy; the terrain shadow caster does
  not sample it.
- **Verified** readers (installed `data/materials`): `terrain.material`/`terrainfp4.hlsl` (patches, always);
  `foliage.material` `Grass` (`grass_fs`, always; the `Foliage` material there is commented out); `objects.hlsl` and
  `triplanar.hlsl` under `CLIP_INTERIOR` (0x200); `mapfeature.material` `Feature_Terrain_DX11` (`interiorClip` unit);
  `forward/basic.hlsl` under `CLIP_INTERIOR` (`Basic_Texture_Clipped_FP_HLSL` in `basic.program`, the same rule), the fragment program of 41
  of the installed particle materials (the rain streaks `Kenshi_rain_basic`, `kenshi_rain1`, `Kenshi_black_rain` and the red ones, and dust,
  ash, drifting-foliage and wisp sprites; listed by `ParticleMaterial.ClipInterior` over the vanilla install). Not the rain splash.
- **Verified (decompiled)**: map features always get CLIP_INTERIOR ([runtime-materials](formats/runtime-materials.md)),
  and so do foliage leaves (FUN_1406d1380 copies the `leaves *` fields and calls FUN_140843920 with mode 4, FOLIAGE).
  Building parts and items do not. **Observed**: the foliage meshes' own materials also come from FUN_140843920
  (FUN_1406cf140 / FUN_1406cf640 read `material type` and call it; not traced further), so Meitou cuts them too.
- **Verified (decompiled)**: the mask entity exists only while the building's interior is open. It is made in the open path
  (render queue 0x10, visibility 0x800, no shadows; skipped with `skip stencil tricks`) and destroyed on close, so a closed
  building cuts nothing ([closed interiors](render-objects.md#closed-interiors)). Meitou cuts with every loaded mask (engine
  difference).
- **Verified (decompiled)**: the open path (`FUN_140561d10`) makes the mask for any complete building whose `interior mask` part has a
  `phs or mesh`; it does not read `interior terrain` (Building +0xc1, "building interior includes terrain"). That flag has two readers: the
  pick walk, where a ground hit inside a building ends the walk only in a building with it
  ([building picking](game/ui-input.md#building-picking-and-selection)), and the character visibility pass `FUN_1405c9f60`, which keeps a
  character on floor 0 of such a building drawn while its interior is closed.
- **Verified** (mask mesh files, every placement): of the three `interior terrain` buildings, the Metal Warehouse's mask part has no mesh; the
  Ancient Factory's mesh spans local Y 337..693, 238+ over the terrain at its 3 placements; the Ash Dome Ruin reuses the Ash Dome's
  (Y -74..496) and its 12 placements lie 60..621 under the terrain, so its mask holds the terrain the ruin is walked on
  ([pathfinding](game/pathfinding.md), #222, #1023).
- **Observed**: the queue-16 geometry is the `interior mask` parts' `phs or mesh` (`Storm_House_01_Interior_MASK.mesh` etc.;
  [settings](formats/settings.md) `skip stencil tricks`), placed with the building node. **Verified** (probe, merged
  records): 31 mask parts have such a mesh (gate triggers have none), none has an offset; the meshes are not the
  `xml collision` hulls (Outpost mesh Y 214..401, hull -155..748) and 30 of 31 are not convex.

## Meitou

- The mask: masks of loaded buildings within 3000 of the eye, drawn before the scene with the scene's camera into
  RGBA16F; a face writes depth + 1 by its facing, in two culled passes as the game's: the R pass's faces (the mesh's back
  side, front faces culled) min into R, the others (back faces culled) max into A; both passes min the floor and open-roof
  depths into G and B. Never one unculled draw split by `gl_FrontFacing`: **Observed** (#2094, Radeon RX 7600, driver
  26.8.1, a diagnostic build's readback of the target) that driver dropped the eye-facing faces of the unculled draw every
  other frame, so R kept its clear and rocks in front of a building were cut from the eye, while culled draws of the same
  meshes in the same frames were whole. Where only A's faces are seen (the eye inside the mask, or looking
  in through an open side of one) R keeps its clear (65000), which the readers take as the game's 0: cut from the eye. That holds only for
  the masks of buildings in the interior view or holding the eye (the masks the game has): a closed building's A pass writes 64000 to R,
  which the readers take as no cut where no near face is. **Observed** (#2114 save, red rain by Hive Village): the Hive Commune Hut's mask,
  seen through its doorway, cut hut-shaped holes in the leaves and rain in front; gone with this rule.
  **Observed** (Y-House, in and outside its room): the terrain cut holds from outside, and the eye inside clears rain over
  furniture; the collision hull Meitou tested before disagreed with the mask mesh near its sides. `Boxes` are the drawn mask
  meshes' X/Z bounds. While the eye is inside a building (in its trigger's shapes with the interior view's 2-unit margin, and in a
  mask mesh's bounds, building space; the trigger only says where the eye is, the mask meshes still decide what is cut), only the
  masks holding it are drawn and cut from the eye through an open side: another building's mask behind the room's wall would put its
  near face into R and start the cut there, not at the eye, so the room's storm dust showed in that building's outline. **Observed**
  (#1449, Heft's Armory, dust storm, boom 79): blobs over the walls, gone with weather particles at 0 and with this rule. The original
  has only the open building's mask there, so its R is empty. The bounds alone are no test: **Observed** (#2343, Mongrel, the bar's
  Storm House beside a Y-House, eye about 130 from the bar and 60-110 over its floor): the Y-House's mask box (about 400 by 340) takes
  in the street between its arms, so an eye there dropped the bar's mask and the terrain and grass under the bar came through its
  floor. Nor is the mask mesh itself: **Verified** (the installed mask meshes, edges shared by one triangle) most are open (Storm House
  01's 3 edges, the moor houses' 25 to 131), so counting its faces above the eye cannot tell inside from outside; the 49 installed
  trigger and mask collision files hold boxes and convex shapes only.
- Readers: `InteriorMaskRenderer.WithCut` puts the test first in a fragment program. A `discard` costs the early depth
- **Eye inside a bent mask** (engine choice, `InteriorMaskRenderer.KeepMasksHoldingEye`, `interiorFromEye`): from inside a mask that is not convex a ray can
  leave it and enter it again (a Storm House 06 built into a slope, #4467). The nearest entry face is then that second one, and the game's rule keeps
  all before it, the hillside filling the near part of the room too. So while the eye is in a mask, B holds the nearest exit face (depth + 1, positive) in
  place of the open roof's, and what lies before that face is cut as well; the ground between the two parts of the mask stays. Where no face is entered
  again R keeps its clear and the rule changes nothing.
- **Under the floor** (Meitou, `InteriorMaskRenderer.CutUnderFloor`, on; no setting yet): the mask pass also writes G = -(depth + 1) of the farthest face that lies flat below the eye (min blend), and where that face is the farthest of all (the mask's floor) the cut reaches 24 units further along the view; a pixel without such a face (G = 0, also where no mask face is) gets no reach. **Observed** (#1411 save, boom 14 by a Storm House): taking G = 0 as a floor cut all terrain within 24 of the eye on the patches over a mask's box. **Observed** (the Bughouse's interior): a hump of terrain between the floor's boards and the mask's bottom (more than 1 unit behind the mask's back face, so the game's rule keeps it) came through the floor with its grass; cut with the reach, 19,300 -> 150 dark pixels. **Unknown**: whether the original shows the same hump there (its shader rule says it would; not run).
  test, so programs without one stay without it and only work over a box takes the cut:
  - terrain: patches overlapping a box use cut variants of the colour and prepass programs;
  - map features: instances whose sphere overlaps a box form their own batches, drawn with the full (dithered) program
    with the cut on (`ViewConstants.interiorCut` and push `fadeMode` bit 2), never the solid one;
  - foliage meshes: the full colour and prepass programs (already discarding) cut while the view has it on; the GPU cull
    gives a fully visible instance over a box the fade 1.5 (drawn whole), which lays it out with the dithered ones;
  - grass: always cut in the main near view (its cut-out already discards);
  - particles: materials whose fragment program defines `CLIP_INTERIOR` (`ParticleMaterial.ClipInterior`), the game's rule alone (no
    under-floor reach), in the colour, low-resolution and reactive-mask draws (`ParticleRenderer.SetInteriorCut`);
    **Rain in open buildings** (Fixes settings, on; off: the game's rule alone): the mask pass also writes B = -(depth + 1) of the farthest face
    of a building in the interior view (min blend), and full-size camera-box `CLIP_INTERIOR` particles (`EffectType.Camera`, `CameraRain`,
    `CameraAcidRain`: rain and ash flakes) are cut anywhere nearer than it (`uInterior.w`), so rain in front of a room with its roof hidden no
    longer streaks over it. The game's camera rain lies 30..190 ahead of the eye (`Kenshi_Heavy_Rain`'s 120 cube), so from a camera pulled back
    further than that its rule cuts none of it (issue #945). World-space duststorms and placed smoke/beams keep the game's rule alone (cutting
    them in front of an open building punches a hole through dust between the camera and the building with low-resolution block edges). When
    `uSoftDepth` is bound, the front cut also requires the scene depth behind the pixel to lie within the open building's mask span
    (`r - (2 + 0.002 r)` to `-b + 24`), keeping streaks over foreground occluders and over sky or distant terrain seen through a hidden roof.
    Rain off the building's screen footprint is unchanged;
  - TERRAIN-mode features and rocks (the terrain's mesh path): placements over a box are drawn with the meshes' full
    colour program with `TerrainConstants.interiorCut` on (features and CPU-culled rocks in their own list; GPU-culled
    rocks get the fade 1.5 too and are drawn by the fading draw).
  - other buildings' parts (Fixes settings, `Walls inside buildings`, on; off draws them, as the game): a part whose sphere overlaps the mask box of a
    building in the interior view takes the map features' cut batch (`WorldObjectRenderer.CutsIntoViewed`), so the Hub's wall stays out of the Shinobi
    Thieves tower ([data](formats/zones.md#interior-masks), issue #111). Not cut: parts of a building whose mask is drawn (the viewed one's own), doors,
    layout objects, contained buildings, interior furniture (`is interior furniture`; it casts its shadow there too), stand-ins. **Observed** (#1964,
    a two-storey Storm House of a player outpost, floor 0 in view): grog machines and barrels the level editor had put on its floor were not drawn;
    the save holds them as level buildings of their own, no parent, inside the house's mask, which the rule then cut. Their shadows: in the shadow
    passes the same parts (sphere over a viewed building's hull) cast
    nothing inside the hull (convex footprint and height range of up to 4 viewed buildings, 32 edges in all, in `ViewConstants.cutPlanes`; the
    objects' depth program discards). Limits: the mask is shared, so such a part between two masks along a ray, or in a non-convex mask's concavity, is
    cut too; a far cascade cached before the view opened keeps the shadow until it is redrawn.
- **Interior terrain** (Fixes settings, `Ground in buried ruins`, on; off: the game's rule; `InteriorVolume.MaskHoldsGround`,
  `WorldObjectRenderer.KeepHeldGround`): the mask of an `interior terrain` building with a mask mesh reaching under the terrain at the building's
  origin is not used, so nothing is cut in it and a move pick stops on its terrain ([movement marker](game/ui-input.md#movement-marker)).
  **Verified** (scratch check, every placed building with a mask): the 12 Ash Dome Ruins are such; the 3 Ancient Factories, the 6 Ash Domes and the
  other 39 building types are not. The original's rule (above) cuts the terrain in a ruin while a player character is in it, showing buried
  floors no navmesh reaches under a character walking unseen ground (#1023; the game was not run). Up to four nearest held-ground hulls
  (32 edges in all, in `ViewConstants.cutRanges`/`cutPlanes`) mark terrain inside them as `giInterior` (`TerrainShaders`), so it takes the indoor
  GI fill and room exposure instead of falling black under the ruin's roof (#1886). An `interior terrain` building without a mask mesh (the Metal
  Warehouse) is left out: its hull is a box round the shell, so the ground marked in it was a dark rectangle reaching past the walls (#4221).
- Only the main view; not the sun's shadows or the water reflection. The lamps' tiles have the same rule for the lamps in a room
  ([lamp tiles](render-lights.md#lamp-tiles), "Rooms").
- Engine limits: "inside" is decided by the hull, not per ray; foliage impostors and the grass motion pass (TAA velocity)
  are not cut.
