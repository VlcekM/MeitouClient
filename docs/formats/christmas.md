# Christmas meshes

**Observed** in `KenshmasOutfits` and `CharacterAppearance.WithCostume`. The client copies the custom Ogre meshes,
DDS diffuse and normal maps and coverage PNGs from `assets/christmas/kenshmas` to `Assets/Kenshmas` in build and publish.
Each costume replaces only its visible slot on a derived look. The gi hides 0x187 and trousers 0x210 using the supplied
male or female part map. The Santa hat hides hair. The wardrobe uses the shared character renderer without installing a mod.
The Blender bake skips the workshop clothing and beard.

**Verified** in a published Vulkan client at The Hub. Build and publish copy `Sleigh.glb`, `Tree.glb`, `Workshop.glb`
and `Weathering.png` from `assets/christmas` to `Assets/Christmas` beside the client. Replace the sleigh or tree there
and restart to see a compatible model. No Blender step is needed for either.

**Observed** in `GlbReader` and `ChristmasModels`. Both graphics backends load the default GLB scenes once per marker
renderer. Static triangles need positions and normals. The sleigh and tree each use one embedded base colour atlas on
`TEXCOORD_0`. Keep their scale and pivots. The reader applies node transforms, then offsets and scales in Y-up space.
The shader receives position, UV and an RGB24 normal packed into a float. Workshop props use position and normal,
with colour and finish from their materials.

**Observed** in `assets/christmas/bake.py`. Edit the Garland, Present, Reins, Snowman, Spark and Traces collections in
`Workshop.blend`. Each uses a same-named empty as its pivot and material viewport colours. Export with Blender 5.2
from the repository root and commit the source with `Workshop.glb` and `Weathering.png`.

```sh
blender -b --factory-startup assets/christmas/Workshop.blend --python-exit-code 1 --python assets/christmas/bake.py
```
