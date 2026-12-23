# Christmas meshes

**Observed** in `assets/christmas/bake.py`, `ChristmasModels` and the Vulkan [Christmas special](../game/ui-input.md#dev-console).
Edit `assets/christmas/Workshop.blend`. Each top-level collection has a same-named empty at its attachment pivot.
Mesh and curve children use material viewport colours. From the repository root with Blender 5.2 on PATH, run

```sh
blender -b --factory-startup assets/christmas/Workshop.blend --python-exit-code 1 --python assets/christmas/bake.py
```

Commit the source and `Christmas.mtx.gz` together. The game embeds the bake in its assembly. Both renderers read it
into the marker buffer once, independently of FCS, mods and the working directory. Ordinary builds need no Blender.

**Observed** in the writer and reader. Gzip wraps `MTX2`, a 256-square RGBA8 tile (dust, chips, grain, weave), then models to EOF.
`ChristmasMaterial` samples the tile on three local axes with mip filtering. Each model starts with a byte-length ASCII name
and a byte surface count. A surface has RGB8, a finish byte (paint, metal, wood, textile or light),
little-endian uint32 vertex count and unindexed triangles of six little-endian
floats per vertex (position, normal). The bake evaluates modifiers and transforms relative to the empty, converts
Blender (X, Y, Z) to game (X, Z, -Y) and reverses mirrored winding.
