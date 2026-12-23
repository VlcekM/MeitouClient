# Christmas meshes

**Observed** in `KenshmasOutfits` and `CharacterAppearance.WithCostume`. The client copies the custom Ogre meshes,
DDS diffuse and normal maps and coverage PNGs from `assets/christmas/kenshmas` to `Assets/Kenshmas` in build and publish.
Each costume replaces only its visible slot on a derived look. The gi hides 0x187 and trousers 0x210 using the supplied
male or female part map. The Santa hat hides hair. The wardrobe uses the shared character renderer without installing a mod.
The Blender bake skips the workshop clothing and beard.

**Observed** in `assets/christmas/bake.py`, `ChristmasModels` and the Vulkan [Christmas special](../game/ui-input.md#christmas-special).
Edit `assets/christmas/Workshop.blend`. Each top-level collection has a same-named empty at its attachment pivot.
Mesh and curve children use material viewport colours. From the repository root with Blender 5.2 on PATH, run

```sh
blender -b --factory-startup assets/christmas/Workshop.blend --python-exit-code 1 --python assets/christmas/bake.py
```

Commit the source and `Christmas.mtx.gz` together. The game embeds the bake in its assembly. Both renderers read it
into the marker buffer once, independently of FCS, mods and the working directory. Ordinary builds need no Blender.

**Observed** in the writer and reader. The Tree and Sleigh collections supply names only. Their geometry comes from
`Spruce.glb` and `Sleigh.glb`. The spruce is the [tevy decorated spruce](https://tevy.dev/models/christmas-tree)
v1 LOD1 (CC0), decoded from meshopt with the needle colour and opacity extracted to `Needles.png`. The bake adds
reverse faces for the two-sided cards, uses colour groups for ornaments and places the pilot on the front deck.

Gzip wraps `MTX4`, three RGBA8 squares (256 weathering, 1024 sleigh, 512 needles), then models to EOF.
Each model starts with a byte-length ASCII name and byte surface count. A surface has RGB8, a finish byte,
little-endian uint32 vertex count and unindexed triangles of six little-endian floats per vertex. After position
come either the normal (paint, metal, wood, textile, light) or UV and a 24-bit RGB normal stored as a float
(sleigh 5, cutout needles 6). Blender (X, Y, Z) maps to game (X, Z, -Y).
