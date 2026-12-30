# DirectDraw Surface (`.dds`)

Sources:
- **Public documentation** (Microsoft): `DDS_HEADER`, `DDS_PIXELFORMAT`, `DDS_HEADER_DXT10`, and
  "Block Compression (Direct3D 10)" for BC1–BC5. `Meitou.Data.Textures.DdsReader` / `DdsDecoder` are written
  from these descriptions.
- **Verified 2026-10-04** (`DdsReaderTests.Reads_every_base_game_dds`): all 1,907 base-game `.dds` files parse,
  their computed surfaces fit the file exactly (two exceptions below), and 25 files of each format decode
  (every image, largest and smallest mip level).

## Layout

Little-endian throughout.

```
char[4]  magic "DDS "
DDS_HEADER (124 bytes)
  uint size              124
  uint flags             DDSD_*: CAPS 0x1, HEIGHT 0x2, WIDTH 0x4, PITCH 0x8, PIXELFORMAT 0x1000,
                         MIPMAPCOUNT 0x20000, LINEARSIZE 0x80000, DEPTH 0x800000
  uint height, width
  uint pitchOrLinearSize (ignored by the reader; sizes are computed)
  uint depth             volume textures only
  uint mipMapCount       only meaningful with DDSD_MIPMAPCOUNT
  uint reserved1[11]
  DDS_PIXELFORMAT (32 bytes)
    uint size            32
    uint flags           ALPHAPIXELS 0x1, ALPHA 0x2, FOURCC 0x4, RGB 0x40, YUV 0x200, LUMINANCE 0x20000
    char fourCC[4]       e.g. DXT1, DXT3, DXT5, DX10
    uint rgbBitCount
    uint rMask, gMask, bMask, aMask
  uint caps, caps2       caps2: CUBEMAP 0x200, faces +X..-Z 0x400..0x8000, VOLUME 0x200000
  uint caps3, caps4, reserved2
[fourCC == "DX10"] DDS_HEADER_DXT10 (20 bytes)
  uint dxgiFormat, resourceDimension (3 = 2D, 4 = 3D), miscFlag (0x4 = cube), arraySize, miscFlags2
surface data
```

Surface order: image by image (cube faces +X, -X, +Y, -Y, +Z, -Z, or array slices), each with its whole mip
chain from largest to smallest. Level *n* is `max(1, w >> n)` × `max(1, h >> n)`. Sizes:

| Format | FourCC / DXGI | Bytes |
| --- | --- | --- |
| BC1 | `DXT1`, DXGI 70–72 | 8 per 4×4 block, `ceil(w/4) × ceil(h/4)` blocks |
| BC2 | `DXT2`, `DXT3`, DXGI 73–75 | 16 per block |
| BC3 | `DXT4`, `DXT5`, DXGI 76–78 | 16 per block |
| BC4 / BC5 | `ATI1`/`BC4U`, `ATI2`/`BC5U`, DXGI 79–80 / 82–83 | 8 / 16 per block |
| BC7 | DXGI 97–99 (`BC7_TYPELESS` / `UNORM` / `UNORM_SRGB`, DX10 header) | 16 per block |
| RXGB | FourCC `RXGB` | 16 per block; BC3 layout, red stored in alpha |
| uncompressed | masks in the pixel format, or DXGI 27–29, 85–93, 115, 61, 65 | `w × h × bitCount / 8`, no row padding |

The mip count is 1 unless `DDSD_MIPMAPCOUNT` is set and the count is non-zero (the same rule as Ogre's
DDS codec, Observed (source)).

**Observed** (`TextureQuality.StreamedMips`, `WorldTextureCache.Load`): Meitou streams the stored mips of complete single-image 2D
chains, including DX10 and ATI1/ATI2. Only legacy DXT files follow the [quality setting](settings.md#graphics-textures) and can also
stream incomplete chains. Other incomplete chains use GPU-generated levels from the original top image.

### Block decoding (from the public spec; pinned by `DdsReaderTests`)

- **Colour block** (BC1, and the second half of BC2/BC3): two RGB565 endpoints, then 16 two-bit indices,
  pixel 0 in the low bits, row by row. 565 expands by bit replication. If `color0 > color1`, colours 2 and 3
  are 2/3–1/3 and 1/3–2/3 mixes; otherwise colour 2 is the midpoint and colour 3 is **transparent black**
  (BC1 only; BC2/BC3 always use four colours).
- **BC2 alpha**: 64 bits, 4 bits per pixel, scaled ×17.
- **BC3 alpha / BC4 / BC5 channel**: two 8-bit endpoints and 16 three-bit indices (48 bits). `a0 > a1` gives 6
  interpolated values (8 total); otherwise 4 interpolated values plus 0 and 255.
- Interpolated values are rounded to nearest (the spec allows small hardware differences).
- BC4 decodes to grey (R = G = B); BC5 to (R, G, 0) with alpha 255.
- **RXGB**: decoded as BC3, then red = the alpha channel and alpha = 255 (the xGBR normal-map swizzle undone). CPU decode only (no GPU pass-through).
- **BC7** (`Bc7.cs`, Verified): all 8 modes. GPU: passed through as `CompressedRgbaBptcUnorm` (Vulkan `BC7UnormBlock`, Metal `BC7RGBAUnorm`); sRGB variants are sampled as stored, like BC1–BC3.
  Verified bit-exact against Pillow 12.1 on 385 workshop BC7 files and 4x4096 random blocks per mode. Partition/anchor tables were extracted from that decoder.
  Observed: the installed workshop mods hold 385 BC7 and 2 RXGB files; the base game has none.

## Base game survey (Verified, `DdsReaderTests.Reads_every_base_game_dds`)

| Format | Files |
| --- | ---: |
| DXT5 (BC3) | 1,157 |
| DXT1 (BC1) | 698 |
| DXT3 (BC2) | 47 |
| DXT5 cubemap | 3 |
| DXT1 cubemap | 1 |
| uncompressed 16-bit X1R5G5B5 (`meshes/sky0026.dds`) | 1 |
| **total** | **1,907** |

- BC3 alpha is almost always used (**Observed** 2026-10-31, scratch survey of level 0 of every 2D BC3 file): only 23 of
  1,157 files (63 of 5,842 MB) are alpha 255 throughout, none are 250–254. So re-encoding "opaque" BC3 as BC1 would save
  about 1 % of BC3 memory; the rest carries gloss (diffuse) or cut-out/emissive (normal maps).
- No DX10 headers, no volume textures, no BC4/BC5, no 24/32-bit uncompressed files.
- 64 files have a single level (no mip chain); 64 have a non-power-of-two side. All sides are multiples of 4
  (Observed in a scratch survey, not in the test).
- Every file is exactly header + computed surfaces, except `land/textures/randomredrock.dds` and
  `randomredrock_N.dds` (512×512 DXT1, 10 levels): 16 extra bytes at the end, i.e. two more 8-byte blocks
  than a full chain. Readers ignore them.
- Outside `data/icons/` the base game has 507 `.png`, 11 `.tga` and 1 `.jpg` (**Observed** in the Steam base data).
  Kenshi saves [item and building pictures](../game/ui-screens.md#6-inventory-trade-dialogue-build) under `data/icons/`, so the total varies.
  **Verified** by `TextureLoaderTests.Loads_base_game_png_tga_and_jpg` for the PNG and TGA counts. It decodes all TGA and JPG files
  and every 20th PNG in each of the two groups with StbImageSharp.

## Terrain layer textures (Verified 2026-10-05, `data/newland/land/textures` by header survey)

The 193 files the biomes use: 188 diffuse BC3 + 2 BC1 at 2048² with 12 mips, 2 diffuse at 1024² BC3, 1 at 512² BC1; normal maps 153 BC1 + 12 BC3 at 2048² with 12 mips and 1 at 512². (`data/land/textures` has 16 older ones: 2048² and one 2048x1532, also one 1024² BC1 without mips.) Normal maps' alpha is unused by the terrain shader (**Observed**: only `.rgb` of the blended normal is read), so the viewer keeps them as BC1. BC1 to BC3 and back is a block rewrite: BC3 always has four colours, BC1 falls back to three colours plus transparent when the first endpoint is not above the second (Verified by `BlockCompressionTests`).

How the game loads them (**Verified**, decompiled): the biome material (FUN_140a14c90) builds `diffuseMaps` and `normalMaps` as
texture arrays of a biome's six layers in resource group `Landscape` (**Observed**: the string is built at the call, the
decompile drops the argument); the array loader (FUN_140448990,
`TextureArrayLoadData::loadImage`) opens each name with `openResource` (a missing one becomes `flat.dds`) and rejects the array,
logging "sizes mismatch", when a slice's width, height or format differs from slice 0. Opening goes through the texture-quality
listener (FUN_14082ddc0), so every layer loses `level` top mips (`Landscape` gets no `_HI.` exemption): 2048² becomes 1024² at
High. **Observed** (not run): a biome mixing the 1024²/512² files above with 2048² ones would fail that check in the game; Meitou
rescales every layer to one size instead.

## Dead references

**Verified** (1.0.68 gamedata dump vs `data/newland/land/textures`): six `Newwworld.mod` FOLIAGE_MESH records (four
`Foliage_1K_RockStack02` variants, two using `BoulderCluster_DualTex01.mesh`) name `Geobased_Rockloop_{DIF,NML}_HI.dds` /
`Rockloop09_{DIF,NML}_HI.dds` as `texture map` / `normal map`; only the names without `_HI` exist. **Verified** (decompiled): the
`_HI.` literal's only user is the quality listener above, so the game has no `_HI` → base-name fallback; Ogre fails the lookup.
Meitou does not warn about these four names.

## Channel conventions in Kenshi's textures

Not part of the DDS format, but needed to use the files (details in [../viewer.md](../viewer.md)):

- Diffuse alpha is **gloss** ("Shininess is encoded in the alpha channel", `fcs.def`), not transparency.
- Building / object / foliage normal maps are plain RGB tangent-space normals; their **alpha** is the
  cut-out mask (BuildingShader ALPHA, FOLIAGE) or emissive amount (EMISSIVE). Verified for `Trees&VegAtlas02`
  and `Arc-Leaves` by looking at the decoded channels; consistent with `objects.hlsl` (`clip(normalTex.a - threshold)`).
- Character body normal maps are **swizzled**: R = G = B hold Y, alpha holds X (`human_male_body_normal.dds`:
  mean R, G, B all ≈ 126; Kenshi's `character.hlsl` reads `.wy`). Observed on the human body maps.

## Compressed Textures Project (replacement mod)

- **Observed 2026-10-11 (published description, not an asset comparison)**:
  [Compressed Textures Project](https://www.nexusmods.com/kenshi/mods/715) distributes replacement
  textures described as DXT5, with landscape textures reduced from 2048 to 1024 and some other
  textures from 4096 to 2048. This is preprocessing of replacement assets; the description does
  not describe a runtime encoder. The author claims reduced loading time, stuttering and VRAM use;
  those performance claims have not been measured here.
- **Unknown**: exact file coverage, original-to-replacement format changes, mip generation and
  resampling filters. The base-game DDS survey above already contains mostly BC1/BC3 textures,
  so the name alone does not establish additional compression at unchanged resolution.

## Open questions

- Whether Kenshi's Ogre build loads textures with gamma correction (sRGB) or treats diffuse as linear.
