# Third-party notices

MeitouClient is licensed under GPL-3.0-or-later (see [LICENSE](LICENSE)). Parts of it are derived
from the following projects, whose licenses require these notices.

## OGRE

`src/Meitou.Data/Ogre/` reads Ogre file formats following the structure of OGRE's serializers
(`OgreMeshSerializerImpl.cpp`, `OgreSkeletonSerializer.cpp`) and scripts following its script
lexer, parser and compiler (`OgreScriptLexer.cpp`, `OgreScriptParser.cpp`, `OgreScriptCompiler.cpp`),
ogre-next branch `v2-0`.

```
OGRE (www.ogre3d.org) is made available under the MIT License.

Copyright (c) 2000-2013 Torus Knot Software Ltd

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```

## AMD FidelityFX SDK

`src/Meitou.Game/Rendering/Upscalers/FfxApi.cs` declares the FidelityFX API's type constants, flags and
structures following SDK 1.1.4's public headers (`ffx_api.h`, `ffx_api_types.h`, `ffx_upscale.h`) and SDK 2.4.0's
(`ffx_api.h`, `ffx_api_vk.h`, `ffx_upscale.h`, `ffx_framegeneration.h`, `ffx_api_framegeneration_vk.h`).
The Windows release includes AMD's signed SDK 1.1.4 and 2.4.0 Vulkan DLLs. Linux includes an unofficial SDK 1.1.4
build from AMD's MIT-licensed source at tag v1.1.4, with the Linux and external-FG patches in `tools/patches/`,
built by `tools/scripts/build-ffx-linux.sh`. Both releases carry AMD's licenses in `licenses/AMD`.
The Linux FSR 4 providers are built by `tools/scripts/build-fsr4-linux.sh` from
[fsr4up-vk](https://github.com/auz466/fsr4up-vk/tree/bef010431d775de1d07e1145d387798ecf84c47b) and
[fsr4fg-vk](https://github.com/auz466/fsr4fg-vk/tree/d61d9bb748bf7c9bcbe4cd8ddee15f11a9ba8ddc)
(MIT), using the verified SDK 2.4.0 DLLs to extract shader/model data. Their licenses and notices travel in
`licenses/fsr4up-vk` and `licenses/fsr4fg-vk`. The libraries are downloaded or built during packaging and loaded at run time.

```
Copyright (C) 2024 Advanced Micro Devices, Inc.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files(the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and /or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions :

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```

## NVIDIA Streamline

`src/Meitou.Game/Rendering/Upscalers/Streamline.cs` and `DlssUpscaler.cs` declare Streamline's structures, enums and
entry points following its public headers (Streamline 2.14.16). The Streamline libraries and NVIDIA's DLSS runtime
(`nvngx_dlss.dll`) are not part of this repository; they are included in the Windows release zip under NVIDIA's
licences (`licenses/NVIDIA`), and a build from source loads them at run time when the user provides them (see
[LICENSE-EXCEPTION.md](LICENSE-EXCEPTION.md) for the DLSS runtime).

```
Copyright (c) 2023 NVIDIA CORPORATION. All rights reserved

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
THE SOFTWARE.
```

## NVIDIA DLSS (NGX)

`src/Meitou.Game/Rendering/Upscalers/Ngx.cs` and `NgxDlssUpscaler.cs` declare, in our own code, the interface needed to call
NGX's documented Vulkan API on Linux: entry point signatures, structure layouts and parameter names. The interface
identifiers (entry point and parameter names, constants such as the API version) are restated from NVIDIA's DLSS SDK
headers (NVIDIA RTX SDKs license); no other header text and no SDK file is part of this repository. That API comes from
NVIDIA's NGX client library, the DLSS SDK's static `libnvsdk_ngx.a`, which `tools/scripts/build-ngx-shim.sh` downloads
(SHA-256 checked) and links unchanged into `libmeitou_ngx.so`. It and the DLSS runtime (`libnvidia-ngx-dlss.so.*`), both
NVIDIA DLSS SDK 310.9.16, are included in the Linux release zip under NVIDIA's licence (`licenses/NVIDIA`); a build from
source loads them at run time when the user provides them (see [LICENSE-EXCEPTION.md](LICENSE-EXCEPTION.md)).
On Windows (and under Proton), with frame generation on, DLSS goes through the same client library instead of Streamline: its
static `nvsdk_ngx_s.lib` (`lib/Windows_x86_64/x64/`, same SDK version) is downloaded by `tools/scripts/build-ngx-shim-win.sh`
(SHA-256 checked) and linked unchanged into `meitou_ngx.dll`, under the same NVIDIA licence and conditions; the script links it
against the Microsoft C runtime and Windows SDK libraries fetched by `xwin` (Microsoft's licence; the static C runtime ends up inside the DLL, the
libraries themselves are not redistributed). The Windows release zip includes `meitou_ngx.dll`, linked the same way with Visual Studio's linker
by `tools/scripts/package-release.ps1`.

## NVIDIA WaveWorks

`src/Meitou.Game/Rendering/Water/WindWaves/` ports the wind waves simulation of NVIDIA WaveWorks 2.2 (its CPU backend: the
spectrum, the Gaussian noise, the FFT simulation, the displacement queries, and the constants of its GPU passes) from
`Source/Simulations/WindWavesSimulation.hpp`, `Source/Simulations/WindWavesSimulationCPU.hpp`, `Source/Internal.h`,
`Source/WaveWorksImpl.cpp`, `Include/WaveWorks_Settings.h` and `Source/Shaders/WaveWorks_ConstantBuffers.hlsl`,
https://github.com/NVIDIA-RTX/WaveWorks-Library at commit 1b2ea624758041c86ff15d2d0da172288aee9a56. The GPU passes after it in
`src/Meitou.Game/Rendering/Water/WindWaveMaps.cs` are ported from that commit's
`Source/Shaders/WindWaves_BlurFoamAndCalculateGradientsAndMoments.cs.hlsl` and `Source/Shaders/WindWaves_InjectAndBlurFoam.cs.hlsl`.

```
Copyright (c) 2026, NVIDIA CORPORATION. All rights reserved.

Permission is hereby granted, free of charge, to any person obtaining a
copy of this software and associated documentation files (the "Software"),
to deal in the Software without restriction, including without limitation
the rights to use, copy, modify, merge, publish, distribute, sublicense,
and/or sell copies of the Software, and to permit persons to whom the
Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT.  IN NO EVENT SHALL
THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING
FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
DEALINGS IN THE SOFTWARE.
```

## NuGet packages

Used as packages (not copied into this repository); each is distributed under its own license.

| Package | Used by | License |
| --- | --- | --- |
| AndanteSoft.CoreMathSharp 1.0.0 (a managed port of CORE-MATH, with parts of musl) | `Meitou.Data`, `Meitou.Simulation` (correctly rounded float math) | MIT. Copyright (c) 2026 Andante, (c) 2023–2025 Alexei Sibidanov, (c) 2005–2020 Rich Felker, et al. |
| StbImageSharp 2.30.16 | `Meitou.Data` (PNG/TGA/JPG/BMP textures) | Unlicense OR MIT |
| SharpGLTF.Core 1.0.7 | `Meitou.Game` (static GLB models) | MIT. Copyright (c) 2026 Vicente Penades |
| Silk.NET.Windowing, .Input 2.23.0 (and their Silk.NET dependencies: Core, Maths, GLFW, Input/Windowing Common and Glfw) | `src/Meitou.Game/Rendering/Display`, `src/Meitou.Game`, `tools/Meitou.ModelViewer` | MIT |
| Ultz.Native.GLFW 3.4.0 (ships `glfw3.dll`) | `tools/Meitou.ModelViewer`, via Silk.NET | Zlib |
| Silk.NET.Vulkan, .Vulkan.Extensions.KHR, .Vulkan.Extensions.EXT 2.23.0 | `src/Meitou.Game/Rendering` | MIT |
| Silk.NET.Shaderc 2.23.0 | `src/Meitou.Game/Rendering` (GLSL to SPIR-V at run time) | MIT |
| Silk.NET.Shaderc.Native 2.23.0 (ships `shaderc_shared.dll`: Google's shaderc with glslang and SPIRV-Tools) | `src/Meitou.Game/Rendering` | Apache-2.0 (shaderc, SPIRV-Tools); glslang under its own BSD-3-Clause / MIT-style terms |
| StbTrueTypeSharp 1.26.12 | `src/Meitou.Game/Rendering` (debug overlay text from a system monospace font, else the installed game's Exo2 SemiBold, kerning pairs of UI fonts; no font is shipped) | Public domain |
| FreeTypeSharp 3.1.0 (ships `freetype.dll`, `libfreetype.so`, `libfreetype.dylib`: FreeType 2.13.2) | `src/Meitou.Game/Rendering` (UI font rasterisation and hinting). Portions of this software are copyright The FreeType Project (www.freetype.org). All rights reserved. | MIT (FreeTypeSharp); FreeType License (FTL) or GPLv2, used here under the FTL |
| Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent 12.1.4 (with SkiaSharp and HarfBuzzSharp) | `launcher/Meitou.Launcher` (UI) | MIT |
| Velopack 1.2.161 | `launcher/Meitou.Launcher` (install and self-update) | MIT |
| Markdig 1.4.2 | `launcher/Meitou.Launcher` (news posts) | BSD-2-Clause |
| NVorbis 0.10.5 | `src/Meitou.Data`, `src/Meitou.Game/Audio`, `launcher/Meitou.Launcher` (news video sound) | MIT |
| Silk.NET.OpenAL.Soft.Native 1.23.1 (ships OpenAL Soft: `soft_oal.dll`, `libopenal.so`, `libopenal.dylib`) | `src/Meitou.Game/Audio`, `launcher/Meitou.Launcher` (news video sound; a separate library, loaded at run time) | LGPL-2.1-or-later (OpenAL Soft) |
| DiscordRichPresence 1.6.1.70 and Newtonsoft.Json 13.0.1 | `src/Meitou.Game/Host` (Discord desktop activity) | MIT |
| Concentus 2.2.3 (pure-managed C# Opus codec) | `src/Meitou.Game/Audio`, `src/Meitou.Game/Multiplayer` (multiplayer proximity voice chat) | BSD-3-Clause |
| Lib.Harmony 3.0.0-rc.7 (ships `0Harmony.dll` with MonoMod and Mono.Cecil merged in; notices under [Harmony](#harmony)) | `src/Meitou.Game` (Mods/; code mods patch the game through it) | MIT |
| ZstdNet 1.6.0 with Zstandard | `src/Meitou.Simulation/Replication` (segment compression) | BSD-3-Clause, see below |
| LiteNetLib 2.1.5 | `src/Meitou.Simulation/Replication/Transport` (the UDP replication transport: reliable-ordered channels, fragmentation, MTU discovery, keep-alive over UDP) | MIT. Copyright (c) 2025 Ruslan Pyrch |
| BepuPhysics, BepuUtilities 2.4.0 | `src/Meitou.Simulation` (ragdoll physics); also in the code-mod reference package `Meitou.References`, with the licence text in its `licenses/Apache-2.0.txt` | Apache-2.0 |
| Microsoft.Extensions.DependencyModel 9.0.9, Microsoft.DotNet.PlatformAbstractions 3.1.6 | `src/Meitou.Game`, via Silk.NET.Core | MIT |
| BepInEx.AssemblyPublicizer 0.4.3 (with AsmResolver, AsmResolver.DotNet, .PE, .PE.File 5.5.1) | `tools/Meitou.ReferencePack` (makes the publicized set of the code-mod reference package `Meitou.References` for each release; not shipped) | MIT |

The DDS reader and decoder (`src/Meitou.Data/Textures/`) are written from Microsoft's public DDS and
block-compression documentation; no code is taken from other implementations.

## SMAA

`assets/smaa/AreaTex.rg8` and `SearchTex.r8` are the lookup tables of SMAA's `AreaTex.h` and `SearchTex.h`
(https://github.com/iryoku/smaa), and the SMAA passes in `src/Meitou.Game/Rendering/Post/PostProcessShaders.cs`
follow SMAA's algorithm and constants.

```
Copyright (C) 2013 Jorge Jimenez (jorge@iryoku.com)
Copyright (C) 2013 Jose I. Echevarria (joseignacioechevarria@gmail.com)
Copyright (C) 2013 Belen Masia (bmasia@unizar.es)
Copyright (C) 2013 Fernando Navarro (fernandn@microsoft.com)
Copyright (C) 2013 Diego Gutierrez (diegog@unizar.es)

Permission is hereby granted, free of charge, to any person obtaining a copy
this software and associated documentation files (the "Software"), to deal in
the Software without restriction, including without limitation the rights to
use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies
of the Software, and to permit persons to whom the Software is furnished to
do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in
all copies or substantial portions of the Software. As clarification, there
is no requirement that the copyright notice and permission be included in
binary distributions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## Harmony

`0Harmony.dll` (NuGet `Lib.Harmony` 3.0.0-rc.7) ships with the game for code mods (docs/modding.md). It merges MonoMod and Mono.Cecil, whose
notices follow Harmony's.

```
MIT License

Copyright (c) 2017 Andreas Pardeike

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

```
The MIT License (MIT)

Copyright (c) 2015 - 2020 0x0ade

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

```
Copyright (c) 2008 - 2015 Jb Evain
Copyright (c) 2008 - 2011 Novell, Inc.

Permission is hereby granted, free of charge, to any person obtaining
a copy of this software and associated documentation files (the
"Software"), to deal in the Software without restriction, including
without limitation the rights to use, copy, modify, merge, publish,
distribute, sublicense, and/or sell copies of the Software, and to
permit persons to whom the Software is furnished to do so, subject to
the following conditions:

The above copyright notice and this permission notice shall be
included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND,
EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE
LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION
OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION
WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

## libvpx

libvpx 1.16.0, built from source by vcpkg and linked into the published launcher (news videos, `launcher/Meitou.Launcher/VpxDecoder.cs`).
BSD-3-Clause, with Google's patent grant (`PATENTS` in the libvpx source); the x86 builds also contain its `third_party/x86inc` macros (ISC).

```
Copyright (c) 2010, The WebM Project authors. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

  * Redistributions of source code must retain the above copyright
    notice, this list of conditions and the following disclaimer.

  * Redistributions in binary form must reproduce the above copyright
    notice, this list of conditions and the following disclaimer in
    the documentation and/or other materials provided with the
    distribution.

  * Neither the name of Google, nor the WebM Project, nor the names
    of its contributors may be used to endorse or promote products
    derived from this software without specific prior written
    permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
HOLDER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## DotRecast

`src/Meitou.Simulation/Navigation/` uses the DotRecast NuGet packages `DotRecast.Core` and `DotRecast.Recast`
(version 2026.3.1), a port of Recast Navigation. The tile heightfield stage (`NavTriangleRaster.cs`, `NavSpanField.cs`,
`NavTileSpans.cs`, `NavCompactField.cs`) is adapted from DotRecast's `RcRasterizations`, `RcFilters` and `RcCompacts`.
The region stage (`NavTileRegions.cs`, `NavRegionDistances.cs`, `NavWatershed.cs`, `NavMonotoneRegions.cs`, `NavRegionMerge.cs`)
is adapted from `RcRegions.cs` at commit `16976369bebab455b59bcb93c799c775a91d816d`. Both stages use reusable buffers.
The notice below carries those files' copyright lines.

```
Copyright (c) 2024 Choi Ikpil ikpil@naver.com
Copyright (c) 2009-2010 Mikko Mononen memon@inside.org
recast4j copyright (c) 2015-2019 Piotr Piastucki piotr@jtilia.org
recast4j copyright (c) 2021 Piotr Piastucki piotr@jtilia.org
DotRecast Copyright (c) 2023-2024 Choi Ikpil ikpil@naver.com

This software is provided 'as-is', without any express or implied
warranty. In no event will the authors be held liable for any damages
arising from the use of this software.
Permission is granted to anyone to use this software for any purpose,
including commercial applications, and to alter it and redistribute it
freely, subject to the following restrictions:
1. The origin of this software must not be misrepresented; you must not
   claim that you wrote the original software. If you use this software
   in a product, an acknowledgment in the product documentation would be
   appreciated but is not required.
2. Altered source versions must be plainly marked as such, and must not be
   misrepresented as being the original software.
3. This notice may not be removed or altered from any source distribution.
```

## Cirrus Texture

`assets/high-cirrus.png` (the high clouds' cirrus wisps: two cloud images in its red and green channels) is made from
FX_CloudAlpha08 and FX_CloudAlpha09 of "Clouds with Transparency" by wickedinsignia
(https://opengameart.org/content/clouds-with-transparency), licensed CC0 1.0.

## 2D Cloud Shader

The cloud pattern of the Meitou high clouds (`src/Meitou.Game/Rendering/Sky/HighClouds.cs`: the simplex noise, the octave
sums and their combination into cover and shading) is adapted from "2D Clouds" by drift on Shadertoy
(https://www.shadertoy.com/view/4tdSWr), used with the author's permission as mentioned on the page. Many modifications
and additions have been made for MeitouClient.

## Kenshi logo

`assets/branding/kenshi-logo.png` (shown on the Meitou title screen) is the Kenshi logo, artwork
and trademark of Lo-Fi Games. It is not covered by this project's GPL license and is included
only to identify the game this engine runs. MeitouClient is not affiliated with or endorsed by
Lo-Fi Games.

## MoonSharp

`src/Meitou.Lua/` hosts KenshiLua-compatible Lua scripts using the MoonSharp NuGet package (`MoonSharp`),
which is licensed under the BSD 3-Clause License.

```
Copyright (c) 2014-2016, Marco Mastropaolo
All rights reserved.

Parts of the string library are based on the KopiLua project (https://github.com/NLua/KopiLua)
Copyright (c) 2012 LoDC

Visual Studio Code debugger code is based on code from Microsoft vscode-mono-debug project (https://github.com/Microsoft/vscode-mono-debug).
Copyright (c) Microsoft Corporation - released under MIT license.

Remote Debugger icons are from the Eclipse project (https://www.eclipse.org/).
Copyright of The Eclipse Foundation

The MoonSharp icon is (c) Isaac, 2014-2015

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

* Redistributions of source code must retain the above copyright notice, this
  list of conditions and the following disclaimer.

* Redistributions in binary form must reproduce the above copyright notice,
  this list of conditions and the following disclaimer in the documentation
  and/or other materials provided with the distribution.

* Neither the name of the {organization} nor the names of its
  contributors may be used to endorse or promote products derived from
  this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## ZstdNet

```
BSD 3-Clause License

Copyright (c) 2016-2026, SKB Kontur

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

3. Neither the name of the copyright holder nor the names of its
   contributors may be used to endorse or promote products derived from
   this software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## Zstandard

```
BSD License

For Zstandard software

Copyright (c) Meta Platforms, Inc. and affiliates. All rights reserved.

Redistribution and use in source and binary forms, with or without modification,
are permitted provided that the following conditions are met:

 * Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.

 * Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

 * Neither the name Facebook, nor Meta, nor the names of its contributors may
   be used to endorse or promote products derived from this software without
   specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR
ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
(INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON
ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```
