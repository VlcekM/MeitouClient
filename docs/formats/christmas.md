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

**Observed** in the writer and reader. Gzip wraps `MTX3`, two RGBA8 tiles, then models to EOF. The 256-square tile packs dust,
chips, grain and weave. The 512-square tile packs painted planks in RGB and bare deck grain in alpha.
`ChristmasMaterial` samples the selected tile on three local axes with mip filtering. Each model starts with a byte-length ASCII name
and a byte surface count. A surface has RGB8, a finish byte (paint, metal, wood, textile, light, sleigh panels, deck or brass),
little-endian uint32 vertex count and unindexed triangles of six little-endian
floats per vertex (position, normal). The bake evaluates modifiers and transforms relative to the empty, converts
Blender (X, Y, Z) to game (X, Z, -Y) and reverses mirrored winding.
