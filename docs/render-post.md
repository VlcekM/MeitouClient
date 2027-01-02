# Post-processing

`PostProcess*.cs`, `PostProcessShaders`, upscalers and `WorldFrame` own the HDR chain.
Original exposure/FXAA/haze rules: [formats/post-processing.md](formats/post-processing.md),
[sky](formats/sky.md), [weather](formats/weather.md). UI/CLI controls: [viewer.md](viewer.md).

## Frame contract

Scene shaders write unclamped HDR. Colour/depth/motion targets belong to PostProcess; scenes
must preserve requested attachments and the scene depth's history (one depth, [renderer-native](renderer-native.md) "Depth"). Scene rendering is at render
scale; reconstruction precedes display-sized composite/exposure/grading. Single sampling with
TAA/FSR/DLSS; jitter scene/sky, never shadow maps or reused reflections. Fade/dither/noise must
agree across colour/depth/velocity passes. Transparent layers do not overwrite opaque depth.

Faithful uses the game's FXAA, exposure, haze and flat ambient where selected. Meitou switches
independently select SSAO, TAA/upscalers, tone/colour/night grading, particle quality and GI.
Do not clamp before HDR lighting/composite. Texture mip bias log2(render/display)-1 with any temporal method, but not on the lighting cubes ([lighting](formats/lighting.md)).
Motion uses previous camera/depth plus moving-object/grass paths; near/far depth reconstruction
must use the corresponding projection. `sun-motion` adds clock-driven sky motion near the sun.
Reset temporal histories after cuts, target resize or incompatible setting changes.
DLSS (the default) where Streamline (Windows) or NGX (Linux) reports it unsupported runs FSR, then TAA. The game takes it out of the
setting there (`VendorUpscalers.TakeDlssOff`): once the device is made, before the world is built on it, and again after the saved
settings, a DLSS choice becomes FSR where its library loads, else TAA, so the setting shows and saves what draws (log:
`upscaler  DLSS cannot run on this GPU`). A choice of the command line (`--upscaler`, `--render-scale`, `--low-end`, a benchmark) stays
and falls back while it runs. Metal has its own upscaler setting and is not concerned. A failed DLSS call turns
DLSS off for the run and falls back to TAA. **Observed** (#2630): NGX can refuse every evaluation (0xbad00005) while
`slEvaluateFeature` returns ok, only logging "[sl.dlss] NGX evaluate feature failed", and the unwritten output showed a stale picture
under the interface; that log error counts as a failed call. TAA zeroes NaN/Inf
in its inputs and output: GLSL `max` need not drop NaN (AMD keeps it), and one in the history spreads.
For FSR/DLSS the merged velocity kernel zeroes them in the scene colour in place
(**Observed**: the FSR fallback on an RX 9070 XT still flickered without it).
Every motion writer (camera, meshes, characters, grass and clouds) uses `MotionCamera.Glsl` to zero vectors with no valid previous projection or outside the finite half-float range before storage.

Game/viewer builds and publishes copy the Streamline/DLSS DLLs and FSR's `amd_fidelityfx_vk.dll` that
are present in `MEITOU_DLSS_PATH` (else the older `MEITOU_STREAMLINE_PATH`) or the git-ignored root `dlss-runtime/`;
`-p:StreamlineRuntimePath=` overrides the source. Without them a dev build logs
"not found" and runs TAA (a release folder's DLLs can be copied there). Release packaging fetches its own.

TAA: 3x3 Gaussian exp(-2.29 d^2) with d in display pixels (upscaling doesn't widen it), Catmull-Rom history,
YCoCg variance clip, blend 0.1. Upscaler sharpness: FSR's RCAS; after TAA and DLSS (DLSS ignores it) the
composite pushes each pixel from its 4 neighbours' mean by 2 x sharpness, clamped to their range (no halos;
the history stays unsharpened). Measured (Hub, 1080p, mean |Laplacian|): no AA 16.6, TAA 12.5 before
and 23.1 after (bias -1, display-pixel kernel, sharpen), DLSS 26.6.

Linux runs DLSS through NGX (`Upscalers/Ngx.cs`): NVIDIA's NGX client library (the DLSS SDK's static `libnvsdk_ngx.a`,
built into `libmeitou_ngx.so` by `tools/scripts/build-ngx-shim.sh`) over the driver's `libnvidia-ngx.so.1`, with the DLSS
model `libnvidia-ngx-dlss.so.<version>`; each file is looked for in `MEITOU_DLSS_PATH`, then beside the executable, and
NGX gets the same two folders to find the model. The client library is linked on Ubuntu 22.04 for releases, so it
loads on glibc 2.35 and newer; on an older glibc the game logs the loader's error and runs without DLSS. FSR on Linux needs our build of the FidelityFX library ("Frame generation"); our patch changes no shader, and of the
upscaler logic only the history reprojection's kernel. FFX's Vulkan backend reports shader model 5.1, so the FSR 3 upscaler never forces wave64
there; its one choice by GPU is that kernel: AMD's code takes a Lanczos lookup table on cards with 32-64 lane subgroups (AMD, RADV) and the
computed kernel elsewhere (FFX 1.1.4 `ffx_fsr3upscaler.cpp`, `ffx_vk.cpp`); our patch takes the computed one everywhere. **Verified** (2026-11-25,
RTX 4070, issue #1423's save, 2560x1362, Quality, still camera, mean |Laplacian|): AMD's branch forced, the table smears the world (4.42, the
computed kernel 7.90); the patched branch forced, 7.90. The table read point-sampled or with `texelFetch` gives 7.16 and the computed weight in
its place 7.90, so its weights go wrong only between table entries, with linear filtering. At native scale the table path is as sharp (19.95
against 19.94, 2026-11-24). `MEITOU_NGX_LOG=1` prints NGX's whole log (its verbose level).
NGX is loaded only when the model and the client library are in one of those folders and `MEITOU_DLSS` is not `0`, and
handed only a device on NVIDIA's own driver (not NVK); without DLSS (other GPU, no NVIDIA driver, no libffi) it is shut
down at once and the game runs on. Builds copy both to the output folder, never into a publish; the Linux release zip
carries them with NVIDIA's licence (`package-release.ps1`). NGX's data folder is the [data folder](launcher.md#data-folder)'s `ngx`;
its log goes to the game's log, its own log file is off.
**Observed** (driver 615.78.08, DLSS SDK 310.9.16, RTX 4080 SUPER, headless `--screenshot --upscaler dlss`): called straight
from managed code, `NVSDK_NGX_VULKAN_Init_with_ProjectID` aborts (`std::logic_error`, "basic_string::_M_construct null not
valid"), and the same call through libffi (as from Python's ctypes) succeeds, so it goes through libffi; the other calls work directly. `NVSDK_NGX_VULKAN_RequiredExtensions`
asks for instance `VK_KHR_get_physical_device_properties2` and device `VK_NVX_binary_import`, `VK_NVX_image_view_handle`,
`VK_EXT_buffer_device_address`, `VK_KHR_push_descriptor`; the device enables buffer device address as the Vulkan 1.2
feature instead of that extension (no Vulkan validation errors from DLSS). Conventions as FSR: jitter in render pixels as is, motion
scaled by −render size; inputs need sampled use, the output storage use, all left in GENERAL.
**Observed** (Linux, DLSS 310.9.16, RTX 4080 SUPER): preset 0 (`MEITOU_DLSS_PRESET` unset) gives the guide's defaults,
K for Quality, M for Performance, L for Ultra Performance: each headless screenshot is byte-identical to the one with
that preset set and differs from K's (repeat runs are identical).
The Display page's "DLSS preset" (under Anti-aliasing/upscaling, shown only while that is DLSS) picks Default, J, K, L or M (Streamline/NGX 0, 10..13; `UpscaleOptions.DlssPresets`), applied at once
(Streamline: options set again; NGX: feature remade); `MEITOU_DLSS_PRESET` overrides it. DLSS measures its own exposure (`UseAutoExposure = 1`
on Streamline, `FlagAutoExposure` on NGX, matching FSR's `EnableAutoExposure`). **Verified** (2026-12-10, RTX 4090, title screen, 2560×1440,
DLSS 310 Preset K): passing Meitou's arithmetic-mean HDR exposure (`0.55 / adapted`, ~0.72 under a bright sky) under-exposed dark surfaces and
made Preset K/J accumulate static 1-pixel white dots over 15–60 s (lower scales worsened it monotonically), while DLSS auto-exposure stayed clean
over 60 s. **Observed** (RTX 4090, 1920×1080 DLAA, untextured smooth matte walls in `--graphics-studio cornell` / `dynamic`, both with GI on and `--faithful gi`): DLSS Preset K (and faintly Preset J) introduces an 8-pixel horizontal patch-boundary stripe pattern on low-contrast smooth gradients, while DLSS Presets L, M, E and F, TAA, FSR and native rendering show none.

## FSR 4

The FSR upscaler (`--upscaler fsr`) runs FSR 4 or FSR 3.1 by `UpscaleOptions.FsrVersion`: the Display page's "FSR version" (under
Anti-aliasing/upscaling, shown only while that is FSR; Auto, FSR 4 or FSR 3.1, `UpscaleOptions.FsrVersions`; Auto by default; Vulkan only),
applied at once. Which of FSR 4's networks runs is `UpscaleOptions.Fsr4Variant`: the Display page's "FSR 4 variant" (shown only while the
version is not FSR 3.1; Auto, FP8 (RX 9000), INT8 (RX 7000), INT8 (RX 6000), Lite; `UpscaleOptions.Fsr4Variants`; Auto by default; Vulkan
only), applied at once as the version is. Both are carried in each frame's `UpscaleInputs` as the DLSS preset is and read by
`Upscalers/FsrSelector.cs`, which makes the upscaler again when either changes. Auto is FSR 4 on an AMD GPU whose device has the features of
FSR 4's FP8 network or of every INT8 network enabled (`VulkanDevice.HasFsr4Fp8Features`, `HasFsr4Int8Features`), else FSR 3.1; other
vendors' GPUs get FSR 3.1 under Auto. An FSR 4 that cannot be had or fails (neither network's features enabled, library missing, no `4.`
provider listed for the device, the context not made, a failed dispatch) gives FSR 3.1 in the same frame, logged as
`upscaler  FSR 4 is not available (<reason>); using FSR 3.1`; without the features the library is not loaded. The FSR 4 is freed at the next
dispatch, as a failed dispatch may have left its commands in the frame. FSR 3.1 failing gives TAA, and FSR is not tried again until another
FSR version or variant is chosen (the chain remembers a failure by the version and variant chosen then, `PostProcess.UnavailableKey`). FSR is
Vulkan only: the Metal chain runs MetalFX and never reads the choice (Metal: nothing to implement).
**Verified** (`FsrVersionTests`): the Auto rule, the pick of the newest `4.` provider, the version kept by an options copy.
**Observed** (2026-12-18, RX 9070 XT, RADV Mesa 26.3.2, Linux): Auto ran FSR 4 on the FP8 network, FSR 3.1 ran when chosen, a render scale
change made the context again, and without FSR 4's library FSR 4 fell back to FSR 3.1 and without either library to TAA.
**Observed** (2026-12-18, the same GPU and driver, the win-x64 build under Wine 11.23 with AMD's SDK 2.4.0 DLLs): FSR 4 4.1.2 ran on the
RX 9070 XT; on an RDNA 2 integrated Radeon the loader listed no FSR 4, and Auto, like FSR 4 chosen, fell back to FSR 3.1. Under FSR 4, thin
alpha-tested leaves in front of a dark background shimmer in a still frame, under AMD's DLL as under the Linux library; native, TAA and
FSR 3.1 do not.

- **Library:** the Windows release includes AMD's; on Linux the player supplies it. FSR SDK 2.4.0's API (`ffxCreateContext`, `ffxDestroyContext`, `ffxDispatch`,
  `ffxQuery`, `ffxConfigure`). Windows: AMD's signed `amd_fidelityfx_loader_vk.dll`, which loads `amd_fidelityfx_upscaler_vk.dll` from the
  executable's folder when one is there, else from its own; Linux: a library with the same API named `libamd_fidelityfx_upscaler_vk.so` (the
  Linux observations here used fsr4up-vk, which names its provider `4.1.2 (fsr4up-vk)`). Looked for as FSR 3.1's (`MEITOU_FFX_PATH`, then the
  executable's folder; `FfxApi.Candidates`): a file value is the library its name says (FSR 4's by its name, any other FSR 3.1's) and the other
  one is looked for beside it, then in the executable's folder, so neither is loaded as the other. **Observed** (2026-12-18, RX 9070 XT, RADV
  Mesa 26.3.2 on Linux and Wine 11.23, by the libraries the process mapped): every lookup case loaded what the rule names; under Wine the
  loader took the upscaler DLL from the executable's folder over the one beside it. **Verified** (import tables of the SDK 2.4.0 and 1.1.4
  DLLs): AMD's FSR 3.1 DLL and both FSR 4 DLLs import the Visual C++ 2015-2022 runtime and the UCRT, as the bundled `glfw3.dll` does; FSR 4's
  add only `VERSION.dll`, part of Windows.
- **Create chain** (`Upscalers/FfxUpscaleContext.cs`): `ffxCreateContextDescUpscale` (`0x00010000`) → the Vulkan backend `0x01000003`
  (a `VkDeviceContext`; SDK 1.1.4's `0x3` is deprecated) → `ffxCreateContextDescUpscaleVersion` (`0x0001000b`, `FFX_UPSCALER_VERSION` =
  4.1.2, required by AMD's loader since SDK 2.1) → `ffxOverrideVersion` (`5`) with the id of the newest provider whose name starts with `4.`
  that GET_VERSIONS (`4`, given the device) lists (4.1.2: `0xf5a5ca1e01001002`). AMD's loader lists 4.1.2, 3.1.6 and 2.3.4, 4.1.2 only on a
  device that can run it (**Observed** under Wine, above). Flags (HDR, auto exposure), the dispatch descriptor (the same as SDK 1.1.4's) and the
  input conventions are FSR 3.1's; **Verified** (`FfxApiLayoutTests`): every descriptor's size and field offsets against the SDK 2.4.0 and
  1.1.4 headers. The name in the log and the overlay is GET_PROVIDER_VERSION's (`6`) with the render size.
- **Device:** the networks' shaders need their features enabled on the device, not only supported (a pipeline otherwise fails and create
  returns `3`). FP8 (RDNA 4): `VK_KHR_cooperative_matrix`, `VK_EXT_shader_float8` (`shaderFloat8`, `shaderFloat8CooperativeMatrix`),
  `shaderInt8`, `shaderInt16`, `shaderFloat16`, `storageBuffer16BitAccess`, `vulkanMemoryModel`, variable pointers, format-less and extended
  storage images, 32-wide compute subgroups; auto exposure adds compute shader derivatives (`computeDerivativeGroupLinear`). INT8 (the library
  picks `FSR4-i8`, `FSR4-i8-2` or `FSR4L-i8`, so `HasFsr4Int8Features` asks for what each needs): `shaderIntegerDotProduct`, `shaderFloat16`,
  format-less and extended storage images, 32-wide compute subgroups; `FSR4-i8` adds `shaderInt8`; `FSR4-i8` and `FSR4L-i8` need compute shader
  derivatives for their prepass, `FSR4-i8-2` for auto exposure only. **Verified** (the SPIR-V capabilities of each network's shaders as
  fsr4up-vk's build at commit `bef0104` reads them). Only on an AMD GPU with the FSR 4 library there at start (`FfxApi.Fsr4LibraryThere`; one added later runs after a restart) does `VulkanDevice` look for these, and it
  turns them on only where one of FSR 4's networks can run (`EnablesFsr4Features`)
  (`Gpu/Core/UpscalerFeatures.cs` for the three extensions); on any other its device gets exactly the extensions and features it would get
  without FSR 4, and both flags are false. **Observed** (2026-12-18, Mesa 26.3.2's lavapipe, a software device that offers these features):
  `vkCreateDevice` got the extensions and feature values of a master build, and FSR 4 chosen fell back without its library loaded.
  **Observed** (2026-12-18, RADV Mesa 26.3.2, Linux): on an RDNA 2 integrated Radeon (no FP8) Auto ran FSR 4 on `FSR4-i8`; on the RX 9070 XT
  each INT8 network ran when the library was made to pick it, and FP8 otherwise.
- **Network:** FSR 4.1.2's four networks, all reported as `4.1.2` with one version id: FP8 (`FSR4`, RDNA 4), INT8 `FSR4-i8` (RDNA 3, Strix
  Halo), INT8 `FSR4-i8-2` (RDNA 2, Navi 21-24) and INT8 `FSR4L-i8` (FSR 4 Lite: Steam Deck's Van Gogh, Strix Point). AMD's DLL picks one by
  the GPU's family and revision from its Windows kernel driver, so under Wine it offers no INT8 network on Linux; fsr4up-vk reads the same
  two numbers from the amdgpu driver and picks as AMD's DLL does, offering `FSR4-i8` where AMD's table gives none. The "FSR 4 variant"
  forces fsr4up-vk's pick through `FSR4UP_INT8`, set before the library is loaded and read when it makes a context and lists its versions:
  unset its own choice, `0` FP8 only, `i8`, `navi2`, `lite` that network even where FP8 runs; AMD's DLL ignores the variable. **Verified**
  (fsr4up-vk's README and `choose_net` in its `src/fsr4up.cpp`, commit `bef0104`).
- **Protected memory:** RADV lists device-local protected memory types after the plain ones on some APUs (Radeon 780M / PHOENIX: types 7-10),
  and FFX keeps the last match when it picks a memory type, so FSR's device-local allocations landed in protected memory, which an ordinary
  command buffer reads as garbage: the picture was full-screen noise. FFX resolves its device functions through the `VkDeviceContext`'s
  `vkGetDeviceProcAddr`; `FfxApi.GuardedDeviceProcAddr` returns the loader's, with `vkAllocateMemory` wrapped so a protected type index
  becomes a non-protected type of the same heap offering everything else it offered (`FfxApi.PlainTypeOf`); every other allocation passes
  through. **Observed** (2026-12-21, Radeon 780M, RADV Mesa 26.3.2, Linux): FSR's 22 device-local allocations were remapped from protected
  memory, and the scene screenshotted clean at FSR 3.1 and render scale 0.5, where without the remap the picture was full-screen noise.
- **Lifetime:** `ffxDestroyContext` does not wait for the GPU: the context is destroyed after the device is idle, as FSR 3.1's. A context is
  single-threaded; it is made again when the render or display size changes.
- **Frame generation** is independently selectable and takes the post chain's own depth and motion (`PostProcess.PrepareFrameGen`).

## Frame generation

The `FrameGeneration` setting (off by default; the launcher's hardware detection turns DLSS on for an RTX 40 or later and FSR 4 on for an AMD GPU with FSR 4 ML frame generation, [launcher](launcher.md))
selects a provider using `FrameGenerationVendor` (FSR 3, DLSS or FSR 4; saved values 0, 1, 2 respectively).
It is followed while the game runs (`GameLoop.FollowDisplayMode`, `VulkanDisplay.ApplyDisplayMode`):
both vendors are made ready at start-up where they can be (Streamline with DLSS-G, Reflex and PCL; AMD's library loaded and its queues
reserved after Streamline's), and a change of frame generation or HDR output, between two frames, drops the generator and the swapchain
(`VulkanPresenter.DropSwapchain`), updates HDR, makes or destroys AMD's layer, loads or unloads DLSS-G (`Streamline.SetFrameGenerationLoaded`, Reflex on
with it), and the next frame makes the swapchain anew through the right one. An unavailable FSR 4 provider falls back to FSR 3; an unavailable
FSR 3 or DLSS provider leaves the plain swapchain. **Verified** (2026-11-17, RTX 4090, a window, console `framegen`): off, FSR 3 and DLSS in every
order, each active at once (x2 shown); the picture with FSR 3 or DLSS against off at the same-state floor; FSR 3 for 96 s with the game running:
no memory growth, frame time stable. FSR 3 presents through AMD's frame-interpolation swapchain
(`Upscalers/FfxSwapchain.cs`) and interpolates one frame between each two rendered ones (`Upscalers/FrameGeneration.cs`), on top
of TAA, FSR or DLSS. Library: `amd_fidelityfx_vk.dll` (AMD's prebuilt, Windows/Proton) or `libamd_fidelityfx_vk.so` (Linux:
`tools/scripts/build-ffx-linux.sh`, AMD's SDK 1.1.4 source plus the Linux and external-frame-generation patches in `tools/patches/`; AMD's
swapchain code needs Vulkan headers 1.3.237+, so the script uses Khronos' 1.3.296). Struct layouts and type ids follow the SDK
1.1.4 headers (`ffx_api.h`, `ffx_api_vk.h`, `ffx_framegeneration.h`).

- **Interface:** overlays draw into their own transparent RGBA8 layer (`UiLayer`, premultiplied alpha). Without frame generation it is
  composited onto the world into a top-down final picture that the present copies as is. With it the present shows the world alone
  (flipped) and the layer is registered with AMD's swapchain every frame (it forgets it at each present), flipped top-down, so it is laid
  over generated frames too. Cost of the separate layer: about 0.1 ms GPU (**Observed**, Iris Xe, play bench, frame generation off).
- **Inputs:** depth (`upscaleDepth`, now also made with TAA) and motion are bottom-up, so they are blitted flipped; motion scale
  (-render width, +render height), jitter y negated, view-space-to-metres 0.1 as for the upscalers.
- **Frame id:** steps by 1 per rendered frame; any other step restarts the interpolation (`ffx_framegeneration.h`), so it skips one
  after a cut, after frames without frame generation and on a new context. Off under the loading screen and for screenshots.
- **Pacing:** AMD's swapchain spaces each rendered frame's two presents by half the running average of the last 10 frame intervals, and the
  game's present waits on them, so the rate holds itself; the average starts afresh only after a gap over 0.1 s or when frame generation is
  turned on (a new pacing thread; FFX 1.1.4 `FrameInterpolationSwapchainVK.cpp`, `interpolationThread`, **Verified** by reading the source).
  Slow frames while the window is in the background (10-60 fps) so kept the rate low after the return (**Observed**, #2762, Linux, RTX
  5060 Ti: about 15 fps after 10 s away, until frame generation was turned off and on). When the window gets the focus back, one frame goes
  out without it, which turns AMD's off and on (`GameLoop.PrepareTargets`).
- **FSR 3 generation rect:** left zero, which the SDK's provider turns into the whole display (**Verified**, SDK 1.1.4
  `ffx_provider_framegeneration.cpp`).
- **Layouts:** at the end of the present the replacement back buffer is left in shader-read layout, which AMD's UI composition
  samples (**Observed**: validation VUID-vkCmdDraw-None-09600 otherwise).
- **Teardown:** the frame-generation context is destroyed before the swapchain context, also when a failed swapchain remake falls
  back to the plain swapchain. SDK 2.4 Vulkan then destroys the replacement swapchain via its returned destroy function; SDK 1.1.4
  destroys it with the context.
- **Queues:** AMD's swapchain takes four roles (game, present, image acquire, async compute), each on its own queue: it rejects any two on one
  (FFX 1.1.4 `FrameInterpolationSwapchainVK.cpp`), and async compute may be left empty, as it is used only for asynchronous work, which we never
  allow. The game is the graphics queue; the others come from the graphics family's further queues, then from a compute family without graphics
  (`VulkanDevice.ComputeQueues`, made only for what the graphics family lacks); present takes the first whose family can present to the
  window. RADV has one graphics queue, and its compute family has several that can present (Mesa `radv_physical_device.c`, `wsi_common.c`: any
  family with graphics, compute or transfer). `MEITOU_GRAPHICS_QUEUES=<n>` caps the graphics family's queues. **Observed** (RTX 4070, Linux,
  gamescope, 2026-11-25): capped at 2, image acquire and async compute on compute family 2, frame generation active, no errors; capped at 1 it
  stays off with a log line, as NVIDIA's compute family cannot present. **Observed** (2026-12-24, RX 9070 XT, RADV 26.3.2): game on family 0 queue 0; present, image acquire and async compute on family 1 queues 0, 1, 2; FSR 3 and FSR 4 both presented continuously.
  **Observed** (Iris Xe, Windows, 2026-10-30, before compute queues were taken): one graphics queue, frame generation stayed off.
- **DLSS:** on Windows DLSS goes through Streamline whichever frame generation runs (NGX, `meitou_ngx.dll`, only where Streamline does not
  load). Under AMD's swapchain Streamline does not see the presents: it logs once "presentCommon() was not observed", and DLSS goes on
  working (**Observed**, 2026-11-17: the picture at the same-state floor, no growth over 96 s). Before the runtime switch, FSR 3 took NGX and
  left Streamline out.
- **AMD SDK bugs** the validation layer reports, fixed in the Linux patch only (AMD's Windows DLL keeps them): line width 0 in the
  swapchain's pipelines, a descriptor pool size list that drops `STORAGE_BUFFER` (**Observed**, PR #133). Also fixed there only: while no frame
  is generated, `queuePresent` (FFX 1.1.4 `FrameInterpolationSwapchainVK.cpp`) shadows its result, so a suboptimal or out-of-date swapchain is
  reported as success and never made again, and a frame whose real image cannot be acquired leaves the present semaphore behind, so
  `waitForPresents` (turning frame generation on, destroying the swapchain) waits forever (**Verified** by reading the source). **Observed**
  (#2777's logs, Linux, RTX 2080 Super, full screen): the plain swapchain was made a second time at the same size after the load, the layer's
  never, and the run hung at its first frame with frame generation on, the loading screen still shown.
- **Performance** (**Observed**, single runs, RTX 3070, PR #133): about 1.4 ms more per rendered frame (Proton, TAA),
  presented fps 1.5-1.75x that without it; for about 8 s after it starts the present is slow (31-60 fps).
- **Memory:** FSR 3's images are not the VRAM guard's to shed: at 1920x1080 the context about 63-72 MB (AMD's SDK 1.1.4
  `super-resolution-interpolation.md` table, DX12, without the swapchain), the layer's swapchain 7 more output-size images (as many replacement
  back buffers as the swapchain's minimum image count, here 3, two interpolation outputs, a composition output and the UI copy:
  `FrameInterpolationSwapchainVK.cpp`), about 58 MB. Once the use reaches the guard's budget (`VramGuard.Fraction` 1) while frame generation is on,
  it is off for the rest of the run (`GameLoop.HoldFrameGenerationOverBudget`, one log line; the setting is kept, the stats say unavailable).
  **Observed** (#1683's log, GTX 960 2 GB, 1080p, FSR at 0.59, FSR 3 frame generation): the guard in pressure from each load on; three
  sessions ended in `ErrorDeviceLost` and one in `ErrorOutOfHostMemory` from the layer's present, at 97-100% of the driver's budget,
  180-240 MB over the guard's ceiling.

### FSR 4 frame generation

- **Verified** against the SDK 2.4.0 headers and provider query: the ML provider is selected by the frame-generation create type and its
  4.x version id independently of upscaling. `PrepareV2` includes the camera position and three axes, explicit reset and the same depth,
  motion and timing as FSR 3. Its version descriptor is 4.0.2. The engine warms the selected ML context under the loading screen.
  ML must configure before PrepareV2, then generate, as required by the [AMD ML integration guide](https://gpuopen.com/manuals/fsr_sdk/techniques/frame-interpolation-ml/).
- **Verified** by the requirements in the pinned [fsr4fg-vk](https://github.com/auz466/fsr4fg-vk/tree/d61d9bb748bf7c9bcbe4cd8ddee15f11a9ba8ddc)
  provider and the device feature chain: AMD RX 9000 class GPU, cooperative matrices and FP8 cooperative matrices, 64-bit shader image
  atomics and shader integers, int8 and float16, Vulkan memory model, variable pointers, formatless storage image writes and 32-wide
  compute subgroups. The ML feature flag is independent of the upscaler capability.
- On Linux the player supplies `amd_fidelityfx_framegeneration_vk.so` (AMD ships none; the observations here used fsr4fg-vk). Its swapchain is
  the release's `libamd_fidelityfx_vk.so`, built by `tools/scripts/build-ffx-linux.sh` (the external-FG patch adds a callback configuration on the swapchain context, so ML does not
  allocate the FSR 3 context). The libraries are beside the executable; `MEITOU_FFX_PATH` overrides their locations.
  **Observed** (2026-12-24, RX 9070 XT, RADV 26.3.2): the standalone harness generated five 1920×1080 frames from 1280×720 inputs,
  returned success for each, and had zero provider objects after destroy. The provider's 65 RX 9070 XT regression cases (720p
  through 5K, camera motion, resets, depth and motion modes, formats, and API variants) matched AMD's reference DLL under Proton
  bit for bit; the suite's separate unsupported-iGPU case requires another GPU. In the game, a 45 s windowed Wanderer run, TAA at 0.67 scale,
  Potato tier and 1920×1080, activated 4.0.2 and exited cleanly. A separate 180 s run switched Off → FSR 3 → FSR 4 in the
  Display menu, used FSR 4.1.2 upscaling with 4.0.2 frame generation, toggled VSync, and recreated its window at 1920×1006.
  The compositor's window capture showed the HUD composed over the world; the run exited cleanly. Removing the ML provider
  selected FSR 3 and removing both generation runtimes left the plain swapchain working. HDR and headless runs kept
  generation off; a windowed screenshot run with FSR 4 active saved its real frame and exited.
- Windows releases include AMD's signed SDK 2.4.0 `amd_fidelityfx_loader_vk.dll` and `amd_fidelityfx_framegeneration_vk.dll`. The SDK 2.4
  replacement swapchain can use driver-assisted pacing on RX 9000 and later with Adrenalin 26.10.1 or later
  ([AMD swapchain manual](https://gpuopen.com/manuals/fsr_sdk/techniques/frame-interpolation-swap-chain/)).
- Shift+F9 shows the presented rate as `FPS: <n>` while frame generation is enabled. AMD's replacement swapchain supplies the
  cumulative presentation count (including generated frames) through `pOutGetLastPresentCountFFXAPI`; the play bench records its
  per-frame delta in `presented_frames`. These are presentations to the window system; the display refresh rate limits scanout.
- **Observed** (same RX 9070 XT, three 60-frame timed samples of the native harness with 0.67 render scale): median prepare +
  generate GPU time was 0.889 ms at 1080p and 1.354 ms at 1440p. Windowed Hub spin and Hub-to-Bad-Teeth play benches
  (seed 0, TAA 0.67, Potato graphics, no VSync) counted 1.99–2.00 presentations per rendered frame for FSR 4 at both resolutions.

### DLSS frame generation

NVIDIA's DLSS-G through Streamline 2.14.16 (Windows; `Upscalers/DlssFrameGeneration.cs`, guide: Streamline's `ProgrammingGuideDLSS_G.md`,
`ProgrammingGuideManualHooking.md`, `ProgrammingGuideReflex.md`). One generated frame per rendered one: multi-frame generation is D3D12 only.
- **Loading:** on Windows `slInit` always asks for DLSS, DLSS-G, Reflex and PCL (DLSS-G then unloaded until the setting asks for it, above) (`sl.dlss_g.dll`, `nvngx_dlssg.dll`, `sl.reflex.dll`, `sl.pcl.dll` beside
  the interposer; missing ones are logged and frame generation stays off). Each feature's `slGetFeatureRequirements` is unioned: extensions,
  1.2/1.3 features, graphics and compute queues (created after ours in the graphics family; `VulkanInfo` gets the first index after ours). Where
  `slIsFeatureSupported` fails for DLSS-G, Reflex or PCL, DLSS-G is unloaded (`slSetFeatureLoaded`): loaded, it makes the swapchain render off-screen
  even while off.
- **Hooks** (manual hooking, `sl_hooks.h`): swapchain create/destroy/images/acquire, present and `vkDeviceWaitIdle` go through the interposer's
  proxies; Streamline owns the real swapchain and presents from its own queue. Its `vkCreateWin32SurfaceKHR` hook records the window behind a
  surface and calls through an instance table only `slSetVulkanInfo` fills (**Verified**, 2.14.16 `sl.interposer/vulkan/wrapper.cpp`; headless
  probe: an access violation before, a surface after), so the window's surface is made again through it once the device is handed over and
  replaces the first one (`VulkanDevice.ReplaceSurface`).
- **Frame:** one frame token per rendered frame (`Streamline.BeginFrame` at the top of the game loop: `slReflexSleep`, then PCL markers simulation
  start/end, render submit start/end, present start/end); DLSS upscaling uses the same token. Reflex low latency is on while DLSS-G is loaded.
- **Viewports:** upscaling on viewport 0 with constants for the post chain's bottom-up images, DLSS-G on viewport 1 with top-down ones (no y
  flip, motion scale −1, +1, jitter y negated).
- **Inputs** (all `eValidUntilPresent`): depth and motion copied flipped at the render size; the backbuffer before the interface (hudless) and
  the interface layer (premultiplied RGBA8, `UIColorAndAlpha`) copied flipped at the display size. The window shows the finished picture.
  User interface recomposition on; `eRetainResourcesWhenOff`; mode off under the loading screen and for screenshots.
- **State:** `slDLSSGGetState` about once a second; status failures (resolution too low, Reflex not detected, constants invalid ...) are logged
  when they change. `numFramesActuallyPresented` is the frames presented for the last rendered one (1 = none generated, 2 = one), not a count
  since the previous call; the stats panel shows it as `x2 shown` beside the rendered rate.
- **Loaded with the mode off** (**Observed**, play bench idle/orbit/pan, 2560x1440 window at render scale 1.0, GPU-bound, RTX 4070, 3 interleaved pairs,
  2026-11-08): mean frame 11.2 / 12.7 / 11.6 ms not loaded against 11.4 / 13.0 / 10.8 loaded with the mode off: +0.2-0.3 ms at most, within noise;
  the render thread's `driver-wait` +0.14 ms (Reflex). Under CPU-bound frames (1920x1080 at 0.67) run-to-run noise (±50%) hid any difference.
- **Pointer:** with any frame generation the game's pointer is the window's cursor (each pointer's image cropped from its sheet at the drawn size,
  hot spot on the mouse, its GLFW cursor handle cached once; `FrameGenerationSetup.SystemPointer`), not drawn in the interface: there it reaches
  the screen a held-back frame late and is interpolated. While a locked camera orbit holds the pointer stationary, it is drawn in place on the
  interface layer and hover repicking pauses so no OS cursor updates run during rotation.
- **Observed** (headless device, RTX 4070, Streamline 2.14.16, 2026-11-08): DLSS-G, Reflex and PCL report supported; together with DLSS they ask
  for 1 graphics and 2 compute queues, 1.3 `synchronization2`, and device extensions including `VK_NV_optical_flow` and `VK_NV_low_latency2`.
  The list leaves out `VK_KHR_present_id`, which `VK_NV_low_latency2` requires (validation error): `VulkanDevice` adds it, with its feature, when
  the device has a surface.
- **Observed** (game window, same machine, 2026-11-08): "DLSS active" with no status failures; a one-off "Invalid backbuffer resource extent"
  warning (it falls back to the whole backbuffer) and recurring "flipMetering FC feedback: 1" warnings.

## SSAO, fog and layers

SSAO reads the scene depth; character mask controls character occlusion (default strength0.25).
`ssao-mask-skip` may omit a mask read only when no character was drawn. The taps read one half-size R16F map (`SsaoOccluders`: the view depth of one
depth texel, negative on a character's pixel), not the full-size depth and a mask. **Observed** (RTX 4070, Vulkan, Medium, 3840x2160 at scale 1,
`bench-bases-2026-10-27` paused, two views, 2-3 alternating runs a build): the gather with the map's pass 1.05-1.3 -> 0.4-0.5 ms, the picture as two
runs of one build differ. Metal: the same passes, untested. Sky/far-depth edges and
transparent water/particles require explicit exclusion/compositing rules. The water writes no depth, so a surface below the
water plane fades out of the occlusion over the water's last 2 units along the ray, as the water's edge does
([water](render-water.md) "Edges"). Passes rebuild view depth through `DepthConvention.Glsl` (`depthViewZ`, `depthIsSky`):
reversed on both Vulkan and Metal; no shader hand-writes the mapping.
SSAO: radius 6 units or 3 % of the distance, fade from 1600 to 6600 units, 8, 12 or 20 taps by the ambient occlusion quality (`PostOptions.SsaoTaps`,
the same row as GTAO's, 12 at the default; the taps are a loop over the `uSsaoTaps` uniform, so one program serves all three, on Vulkan and Metal).
Depth-rebuilt normals in SSAO and contact shadows orient toward the eye (`dot(n, -p) < 0`), not `+Z`: a wall parallel to the view axis has `n.z == 0`, so `n.z < 0` flipped the normal across Halton jitter phases and pulsed grazing wall creases every 8 render frames.
`layer-merge`, `fog-half`, `shafts-half`, `layers-lean` combine shafts apply, placed fog and SSAO,
using reduced targets plus depth-aware reconstruction/mask fallback. A texel that does not fit
must use the full-resolution path. Over water it must fit by both distances, the plane's (where the shafts end)
and that of what lies behind it (where the fog volumes end). [Fog volumes](formats/fogfeatures.md), [shafts](render-shafts.md).
`post-merge` fuses velocity/exposure compute groups while preserving ordering and dependencies.

**Metal** (`PostComposite`, region "Merged scene layers"): the same merge, always on, with no `layers-lean` split. `RunLightShafts` builds the atlases and
holds the apply back; `ApplyScene` then runs the SSAO gather (half size), and with fog volumes in view `LayersHalf` (fog and the shafts' apply at half size, one
texel per 2 x 2 pixels), then `SceneLayers` over the scene colour (upsample by depth, full size where no texel fits, times the occlusion). With GTAO on and
traced sun not kept out of the occlusion, `ApplyScene` runs the GTAO gather and blur first and merges its depth-upsampled visibility into `SceneLayersGtao`
alongside shafts and fog volumes, avoiding a second full-resolution `RGBA16F` read-modify-write pass. Without fog
volumes the shafts and the occlusion share the full-size pass; with neither, only the occlusion's multiply runs. The SSAO taps read `SsaoOccluders` as on Vulkan.
Row order: the Metal passes draw with `vUv` flipped (`flipY`), so a pass that rebuilds a ray from `vUv` or a pixel's row gets clip y negated; `PostComposite.UpAxis` gives
those passes (SSAO, the shafts' atlases, the merged layers) the negated up axis, which makes `-up * -y` the true ray. Before, the rays were mirrored about the horizontal:
sky pixels were pulled in to the water plane (`sceneDistance`) and the shafts' and fog's rays were wrong. **Observed** (owner, Metal, before: dark streaks and banded copies in the sky
that moved with the camera's pitch); after the change the streaks are gone (**Observed**, owner, in play). The blue fringes round far objects in fog were a different
bug ([metal-backend](metal-backend.md) "Encoders and program state").
**Observed** (2026-11-13, Mac mini M6, a test scene, no upscaler, 1920x1080 scene in 3840x2160, 3 runs after a warm-up, `--play-bench` idle / orbit): GPU 17.92 / 19.57 ms
-> 15.47 / 17.10 (-2.4 ms), fps 52.0 / 50.7 -> 60.3 / 58.1; 1920x1080 screenshots of both builds at one view differ by a mean of 0.06/255 (0.02 % of pixels over 12/255).

## Contact shadows

The `contact` switch (`PostOptions.ContactShadows`, Meitou, off by default: what the screen does not show casts nothing; never with the sun shadows Off or
traced, whose rays hold them; Vulkan only, Metal's chain has no such pass and its settings no row for it): short sun shadows from the scene depth at the
render size, for what the cascades' texels are too coarse for (armour plates, straps, a boot on the ground, the ground's own relief). One full-screen pass
(`PostProcessShaders.Contact`):

- The march (`contactHit`): the ray to the sun is walked on the screen a pixel at a time, at most 48 steps (two pixels a step past 48 pixels; cut short past
  96), over at most 8 units, its depth exact at each pixel (1 / depth is linear on the screen). No noise: the same picture every frame. What hides the ray
  stands above the point's own plane by two pixels' size (the normal rebuilt from the depth), so a surface never shadows itself at any view angle, and has the
  ray within 0.6 units (+1 % of the view depth) behind it, so a near object does not shadow all that lies far behind it on the screen. The shadow fades over
  the last 40 % of the reach, and from 1500 to 2500 units from the eye. Only where the rebuilt normal faces the sun.
- With the GI resolve (`PostProcess.ContactSun`): the lit fragments write their sun term, cascades included, apart (location 2, the traced sun's circuit;
  `uGiParams.z` bit 8, `GiProbes.SunApart`), and the pass, run over the opaque scene before the water (`RunContactSun`), adds it back times what the march
  leaves, through the haze. The contact shadows then take the sun alone: nothing of the ambient, the lamps or the bounced light, and nothing in cascade shadow.
  GTAO also asks for this sun apart, contact shadows on or off ([GTAO](#gtao), "Sun kept out"); with them off the pass's strength is 0 and it only puts
  the sun back.
- Without it: the pass multiplies the scene colour (`ApplyContactShadows`, after the occlusion) by `1 - hit x the sun's share of the surface's light`
  (`sun / (sun + ambient)`, with the cascades and cloud shadow in the sun term), with the occlusion's air and water visibility.

**Observed** (a character on dunes at noon and a Shek town at 15:10, off and on): armour plates and the boot gain their shadows, the dunes' ridges theirs; no
halo round the character against the far ground; the rest of the picture is the same to the eye.

## HDR output

The Display page's `HDR output` row (the launcher and the in-game menu), `--hdr` or `hdr` in `meitou.user.json` (followed while the game runs, off by default; Vulkan HDR10 and macOS Metal EDR). On Vulkan, `VK_EXT_swapchain_colorspace` is always enabled where offered so toggling HDR recreates the swapchain without restarting. `HDR white brightness` and `HDR peak brightness` (`hdrPaperNits` 80 to 500, below 80 automatic and the default: on Windows the white Windows shows SDR content at on its first display with HDR on, `WindowsHdr.SdrWhiteNits`, asked once a second, 200 where it cannot say; on macOS `1.0` matches the system's SDR white; `hdrPeakNits` 200 to 4000) are read every frame. On Vulkan the swapchain takes HDR10
(10-bit PQ, preferring `A2B10G10R10`) when the display lists it, else stays SDR (filtering SDR formats by `VK_COLOR_SPACE_SRGB_NONLINEAR_KHR` first). The backbuffer and LDR targets are then RGBA16F, the composite keeps the look's tone curve and lifts its highlights: the shoulder (and the game's clip) become `hdrShoulder` (the per-channel soft shoulder, matching SDR below 0.75, then rolling off to `PostOptions.HdrPeak`), ACES, Hybrid and AgX are multiplied by `hdrGain`, the HDR shoulder over the SDR one (1 below 0.75), and `UiLayer.CompositeHdr` decodes gamma 2.2, places white at
`hdrPaperNits`, converts to BT.2020 and encodes PQ; `hdrPeakNits` (1000) sets the ceiling. On macOS Metal, the layer switches to `RGBA16Float` with `wantsExtendedDynamicRangeContent` and `kCGColorSpaceExtendedLinearSRGB` when the window's screen reports EDR headroom above 1.0 (`MetalDisplay.ApplyHdr`), keeping UI blended directly on the `Rgba16F` backbuffer in gamma-2.2 space while `MetalContext.PresentMsl` decodes gamma 2.2 into Extended Linear sRGB scaled by `PostOptions.EdrToneFor` ([metal-backend](metal-backend.md#hdr-output-edr)). With frame generation active in HDR10, `UiLayer.EncodeHdrWorld` encodes the world alone to top-down `Rgb10A2` PQ and `UiLayer.EncodeHdrUi` encodes the premultiplied interface to top-down `Rgba16F` PQ (keeping full alpha precision): AMD FSR 3 / FSR 4 presents the PQ world alone with `FFX_API_SURFACE_FORMAT_R10G10B10A2_UNORM` (17, **Verified** against SDK 1.1.4 `ffx_api_types.h`), `FFX_FRAMEGENERATION_ENABLE_HIGH_DYNAMIC_RANGE` (`1 << 5`), `SetHdrMetadata` via `VK_EXT_hdr_metadata` where supported, and registers the `Rgba16F` PQ UI layer (`FrameInterpolationSwapChainVK` derives `FFX_BACKBUFFER_TRANSFER_FUNCTION_PQ` from `VK_COLOR_SPACE_HDR10_ST2084_EXT` and composites `Rgba16F` UI directly in swapchain space, **Verified** against SDK 1.1.4 source); DLSS-G tags the PQ world as `BufferHudlessColor`, the `Rgba16F` PQ UI as `BufferUiColorAndAlpha`, and presents `UiLayer.CompositeHdrPreencoded` so real and generated frames blend identically. Saved pictures use the SDR composite; save previews read the backbuffer directly, clamping RGBA16F values to RGBA8 (`FramebufferCapture.ConvertHalfRgba`).
Limits: no Vulkan HDR metadata; Vulkan pictures presented without the interface layer (the first loading screen) show gamma values as PQ. **Observed** (2026-11-12, AOC CQ27G2S over DisplayPort, Windows HDR on, RTX 4090): the swapchain takes `A2B10G10R10` HDR10 and the picture shows.
### GTAO

The `gtao` switch (`PostOptions.Gtao`, off by default, on from the High tier) replaces the SSAO gather while `ao` is on; with it off `Ssao` runs unchanged.
Port of KenshiNative's `fx_gtao_ps` (Jimenez et al. 2016), adapted to a forward scene. Own programs (`GtaoShaders`, `PostProcess.Gtao.cs`). Metal runs the same programs in the shared composite (`CompositeGtao`, from
`PostComposite.ApplyScene`): its camera up axis turned round for top-down rows, the surface target while the GI resolve writes it, the SSAO's
targets; the Metal panel's Ground-truth occlusion row. The Metal side of the blur, the reach and the apply below is untested.

- **Gather** (`Gather`): per pixel, slices through the view ray, each searching both ways along the screen for the horizon, with the closed-form integral.
  The result is divided by what the same slices see with nothing on the surface, so open ground stays near 1 at any slice count (**Observed**, a numeric run of the gather on an authored wall and floor: 0.98 to 1 before the blur; the taps snap to texels, so they leave the slice a little). Radius 20 units, 96 to 12 pixels of the gather's target at 1440 rows (`PostOptions.GtaoReach`): KenshiNative counts its bounds in its target's pixels
  (`knFrame`), so at half size (the preset compared, `gtao.half_res`) they span twice the render pixels. Six taps a side spread evenly over the radius,
  at least a pixel out. A tap fades over the radius to straight behind the eye (-1), where XeGTAO fades it to the surface's own horizon and left
  every faded tap some occlusion; horizons never fall below the surface's own and are kept after an occluder is passed (`GtaoThickness` 1, every
  occluder solid behind). All as KenshiNative's `fx_gtao_ps` and its Pipi preset (**Verified**, its shader and `OgreVulkanFxEffects.cpp`).
- **Normals**: the lit fragment's shading normal from the surface target when the GI resolve is on, for the fragments that wrote it (terrain, objects, buildings);
  straight up on a grass blade (it marks the surface target, the traced sun's receiver 1), the normal its lighting takes, as KenshiNative's occlusion
  reads the up vector the game's grass writes (**Verified**, its foliage and fx shaders: grass writes no geometric normal, the occlusion falls back to
  the G-buffer's); else from depth (foliage meshes, characters, impostors, or no GI resolve). A blade's face from the depth looked at the eye and the
  grass took almost no occlusion. A pixel of the terrain-object blend's band (the surface's fillet bit) takes its own fillet normal, the ground's at the
  contact, and a tap landing on the band raises no horizon: the band is sand drifted against the face, not the face's 90-degree crease. Taken
  as the face, the band and the ground beside it showed a dark line along the contact (**Observed**, a placed Concrete Wall in Sho Battai's square at 17:30,
  the column across the contact: 11 levels darker over 15 pixels before, flat within 3 levels after). The fillet flag is packed into bit 0 of the packed `R32F` depth
  mantissa in `Pack` (propagated by majority vote in `DepthLevel`), so the gather loop tests it without scattered 16-byte `uSurface` fetches (**Observed**, RTX 4090,
  `shark-flyby` Ultra/Extreme: `gpu_post` -0.32 to -0.33 ms; Metal compiles with `-p:MeitouMetal=true`, untested on a Mac).
- **Characters' gathered light** (`PostOptions.CharacterOcclusion`, **on**, the GI traced on characters switch; needs the GI resolve, a probe trace this frame and the characters in the traced scene; `PostProcess.RunCharacterOcclusion`, `Gi.CharacterOcclusionPass.Apply`): rays gather the indirect light each character pixel (surface bit 19, hair excluded) takes from the scene and from the character itself, and the apply replaces the ambient light `kenshiLight` gave it by that gather, the sky's gloss included. The method, the apply and the measurements are in [render-gi](render-gi.md#characters). The apply is full size over the scene colour, with the haze's transmittance and `CharacterOcclusionStrength` 1.
- **Same rules as SSAO**: character occluder share and mask, distance fade, air and water visibility, 1 on the sky.
- **Blur** (`BlurGuide`, `Blur`): KenshiNative's `fx_ao_guide_ps` and `fx_gtao_blur_ps` (**Verified**, its shaders and the Pipi preset): an `Rgba8` guide at the
  occlusion's size holds each texel's normal (encoded in `[0, 1]`, a blade's straight up) and validity flag in alpha (view depth comes from `uAo.g`); then two separable passes of 4 taps a side, one occlusion texel
  apart (two render pixels at full size), each tap weighted by `exp2(-i^2 / 16)` and by `1 - |depth difference| / (depth x 0.056)`, refused where the
  normals' dot is below 0.866, the sky left open. The character mask is taken off in the second pass, as the SSAO's.
- **Depth** (`Pack`): a pass at the render size writes each pixel's view depth, 0 on the sky, negative on a character's pixel (the scene's alpha), and the gather's taps read that alone: the character mask was a second, filtered lookup of the half-size mask at every tap (36 a pixel at 3 x 6). The occluder share is now by the tap's own pixel, not the mask's blur. **Observed** (desert close-up, 2560x1440, quality 2): the occlusion 0.945 -> 0.840 ms of GPU; the ground of a paused view unchanged.
- **Depth levels** (`DepthLevel`, XeGTAO's depth filter): four coarser levels of that depth, each texel the average of the four below weighted by how near they are to the farthest (none a radius nearer: a level holds the surface behind), the sky when one is the sky. A tap whose reach is r pixels reads level log2(r) - 3.3, rounded, so the far taps' texels lie together. **Observed** (2560x1440, quality 2, one session, paused, alternated): the occlusion 0.87 -> 0.70 ms on the desert close-up, 0.88 -> 0.80 in the town; the pictures differ as two frames of the same setting do (mean 0.25 to 0.67 / 255 against 0.36 to 0.47). `MEITOU_GTAO_LEVELS=0`: every tap reads the pixels.
- **Apply** (`Apply`): full size, after the merged layers: the merged pass's factor is grey, so `layer-merge` runs with its occlusion off and this pass multiplies over it,
  which is the old order (shafts, fog, occlusion). Four nearest occlusion texels by depth, none near: open. Then KenshiNative's curve (power 1.6, strength 0.55), multiplied as it is: KenshiNative scales the
  game's ambient by the visibility with no multi-bounce, which it gives its GI's bounce alone (**Verified**, its deferred shader `KN_AOVIS`). A caller
  without `ApplySsao` gets the grey blurred occlusion in the composite.
  **Observed** (Howler Maze reference view, 09:36, clear, blue grass colour map, 1080 rows, rows 300-1080 in four bands): the AO darkens the grass's
  median by 15 % (KenshiNative 12 %), its sunlit blades by 10 % (5 to 16 %); with the old blur, gather and multi-bounce 25 % and 20 %.
- **Sun kept out** (`KeepSunOutOfOcclusion`): the occlusion darkens the ambient, bounced and lamp light, not the sun, as KenshiNative's (**Verified**, its
  deferred lighting shader: the occlusion scales the environment's diffuse light and its specular occlusion, the bounce through `ao_on_bounce`; the sun and
  emissive terms are added untouched). With the GI resolve the sun is written apart for GTAO (`OcclusionWantsSunApart`, the contact shadows' circuit when
  the sun is not traced); the traced or contact sun pass is drawn subtracted before the multiply and added after it, so the scene ends as
  `(colour - sun) x occlusion + sun`. With the traced sun both backends draw that in one pass (`GtaoShaders.ApplyTracedSun`, blended
  `sun x (1 - occlusion) + colour x occlusion`). Without the GI resolve or with the sun shadows Off the sun stays in the colour and is occluded with it.
  **Observed** (Howler Maze, 09:36, clear, same build with and without, run noise 1 / 255): under bushes and grass the sunlit ground brightens by up to
  30 / 255; open sand, whose occlusion is near 1, does not change.
- **Quality** (`--gtao-quality`, the "Ambient occlusion quality" slider, also the SSAO's taps): 0 half size, 2 x 4; 1 half size, 3 x 6 (default); 2 render size, 3 x 6. Full size remakes the occlusion's targets at that size.
  With a temporal upscaler the noise moves per frame.

Shading normals may darken normal-mapped ground
at half size, where one texel stands for four (KenshiNative moved to smooth mesh normals for this; this target has none).

## Fog

The `fog` switch (`PostOptions.MeitouFog`) changes the particle sprites only; the haze and weather fog are [sky](formats/sky.md)'s,
the fog volumes [fogfeatures](formats/fogfeatures.md)'s (their half size is `fog-half`, above, whatever the switch).
The game's sprites: **Verified** (the install's `materials/forward/basic.hlsl` `basic_fp`, `particles.hlsl`, the particle
materials): its particle materials use `Basic_Texture_FP` / `Basic_Texture_Clipped_FP_HLSL`, texture times colour times vertex
colour, depth-tested with no fade, except `Kenshi_mist_cloud` (the `fogislands`, `islandfog`, `Kenshi_Mist_Cloud`,
`Kenshi_Rising_Steam(_slow)` and `SkyBeam` scripts), whose `Particle_Blend_Depth` scales alpha by `saturate(w / 10)` near the eye and by
`saturate((scene - 100 - w) / 100)` before a surface (gbuffer depth; 0 within 100 units, full from 200). Faithful draws every
sprite hard-edged, so those mist sprites are not the game's yet. The game draws fog volumes and particles
into the full-size HDR target (**Verified**, `materials/compositors/main.compositor` `Lighting_HDR`, queues 82 to 85).
Meitou fades each sprite over its last stretch before the surface behind it: a quarter of its larger
side, 2 to 300 units (0.2 to 30 m), on alpha (alpha sprites), colour (additive) or towards white (modulate); the reactive mask
fades the same. A draw cannot read the depth it tests against, so the fade reads a colour copy: an R32F copy of the scene depth
for full-size sprites (`PrepareSoftParticleDepth`, only when some are drawn) and, for the low-resolution ones, the depth pass's
nearest or farthest depth written to an R32F target beside it.
Fire (`ParticleRenderer`'s `Fire`, "Colour, night and particles") takes no fade and is cut hard at the surface, as the game's: a flame burns
inside its fuel, nearer to it than the fade's 2 units. **Observed** (the original through the harness against Meitou, the same save and
camera, 1280x720: the Campfire of the camp at (-44036, -23221), yaw -71, pitch 29, 14.5 units away at 12:20 and 26.6 units away at 01:47):
one log's inner end stands in the flame's middle, inside the flame emitter's sphere (radius 0.5). The original adds the whole flame over it:
from 12 units away at 12:52 the end face is (255, 175, 105) under the flame's core and (170, 119, 93) at the flame's edge. With the fade Meitou's flame was
taken off it and the lit end face showed as a flat (255, 220, 100) patch of 20 by 25 pixels, the same in every frame, by day and by night;
without it there is no patch, the `fog` switch on or off, and the flame's mean colour (the pixels with red 215 or over and 60 or more over
blue, six to eight frames) is (252, 208, 129) at noon and (245, 196, 103) at night against the original's (250, 203, 130) and
(245, 190, 95); with the fade it was (252, 203, 125) and (244, 199, 107).
Stack's Holy Sinner Torch and Holy Street Torch at 23:40 (the torch camera of [particle-universe](formats/particle-universe.md), eight
frames with the fade and eight without): the flames keep their size over the bowls, the mean colour of the street torch's surroundings is
(159, 131, 92) with and (157, 129, 92) without, the pot's (176, 145, 94) and (177, 146, 94).
**Observed** (the Eye's storm, quarter-size particles): the row of dark beads where the dust meets a dune ridge is fainter.
The game's sprites are flat (texture × colour × vertex colour × the material's ambient factor) and not fogged, so a dust cloud had one
brightness in sun and in shade, near and far, and showed through fog banks. With the same switch Meitou lights alpha sprites
(`ParticleRenderer.Lit`): the sun's visibility through each sprite's volume (eight bilinear compares at a cube half its size about its
centre, one value per sprite) takes the light shafts' darkening
(the sun's share of the light) where it is shadowed, a glow towards the sun (1 + 0.5 cos⁸) where it is not, then the haze and the
placed fog volumes in front of each corner (`atmoApplyCoefficients`, `fogVolumesAccumulate`) as `colour · mul + add`; additive
sprites take only the haze's and the volumes' `mul`. **Observed** (a desert view with dust): distant clouds fade into the haze like the land
behind them, dust over shaded slopes darker; Skinner's Roam in a fog bank: the dark dust that showed through it gone;
the Hub at 14:00 within 0.7/255 (99th percentile). Read per fragment instead, the shadow printed each tree's and rock's outline on
every flat sprite: **Observed** (2026-11-07, dust over a cliff and a canyon, shafts off) as blurred, offset tree silhouettes in the dust.
The Metal chain has no copy: its sprites stay hard-edged.

**Lit dust** (`PostOptions.LitDust`, the `dustlight` switch, on by default; engine choice): the dust a foot kicks up and the spray it throws
from water (`Dustkick01`, the biomes' `water effects`: bursts fired with `scatters`, `EffectUnit.Scatters`) are additive, unlit
(`lighting off`, `scene_blend add`: **Verified**, `particles/materials/Dustkick01.material`, `Dustkick_streak.material`), so they add the same
light by night as by day and the night exposure turned them into glowing patches (**Observed**, the user's image at night; a test scene at
23:00: a yellow-white blob beside the runner). Meitou multiplies such a sprite by the light at its centre against the noon's in the open
(`ParticleRenderer` `dustLight`): the sun's light through the volume's visibility (`particleSun`), the clouds' shadow and the glow towards
it, times pi; the sky's irradiance from above times the environment factor; the lamps from both sides of the plane facing the eye; both the
light and the noon's (`SkyRenderer.NoonLight`: the sun's light at the zenith, the noon environment factor with the ambient slider) times the
ambient map as the ground takes it, at most twice the noon's. Such a burst is no fire (its own reactive coverage, its size by the sprites'
rule). **Observed** (the same scene, open ground, paired runs): at 12:00 the kicks unchanged to the eye, at 23:00 a faint puff the colour of the
ground's light. A mod's translucent burst (`EffectUnit.Translucent`, the anchor's `LitTranslucent()`; mod-only, the game's
bursts never set it) keeps at least 0.6 of the sun through its shadows (`uDustLight.w`) and takes the light's luminance, not its hue: a shadow under spray
thrown off a body turned it near black, and a low or dusty sun's hue made it look like sand beside the water's white foam. **Observed** in the game with a mod's spray beside a floating body.

Fog shading rate (`FogShadingRate`): build tile rates from completed scene depth/fog; frame N's
R8_UINT rate image drives frame N+1 opaque scene shading. Requires device fragment-shading-rate
support; absent support uses normal shading. Excludes reflection, shadow, particles and post, and every
pipeline whose fragment stage can discard (`VulkanProgram.FragmentDiscards`: OpKill, OpTerminateInvocation or
OpDemoteToHelperInvocation in its SPIR-V), which keeps its own 1x1 rate: a coarse fragment takes one alpha test
for its block, so reeds, grass and ruins' windows were cut in steps of 2 and 4 pixels in a heavy fog
(**Observed**, a mod's green gas weather: blocky against the fogged sky with it, smooth without).

## Colour, night and particles

Game HDR exposure is the reference; tone mapping/grading are Meitou controls, not original facts.
**Fire under the Meitou curves** keeps the game's clip. Fire is an additive draw of an effect that is no weather's and does not scatter
(`ParticleRenderer`'s `Fire`): the buildings' flames, embers and sparks (torches, campfires, cooking pits, the droid street light's jet,
the generators' and stone processors' sparks), weapon sparks and a code mod's effect that the scene does not light. **Observed** (a scan of the
install's particle scripts and materials against `meitou-tools particles effects`: no other base-game building effect, map placer or
non-scattering burst uses a `scene_blend add` material). The weather's additive sprites (fire twisters, jets, lightning) and lit surfaces
keep the curve. The fire draws are recorded a second time into a one-channel target at the render size (`FireLight`; `MetalFireLight`, not run on
a Mac): each sprite's brightest channel as its colour draw output it, summed, against the scene's depth. The composite reads it with the frame's jitter added, takes a pixel's fire share
`s = fire / the scene's brightest channel` (0 to 1) and outputs `curve((1 - s) * c) + s * c`, clipped (HDR output: `s` times the HDR
shoulder): all fire is the game's pixel, no fire the curve's. The fire itself stays in the scene, where the upscaler and the bloom read
it. There is no setting: nothing runs with the clamp or without fire in view, and the target is freed after 60 s without fire.
**Observed** (the original through the harness against Meitou, the same save, hour and camera, 1280x720: Stack's Holy Sinner Torch and Holy
Street Torch at 23:40, one additive sprite a technique; the Campfire of the camp at (-44036, -23221), hundreds of sprites, 14.5 units away
at 00:10 and at noon; a Storm House's wall torches in Stack by day in the interior view): with the game's clamp Meitou's flames are the
original's, orange round a white core; under the hybrid curve they were pale (the street torch's flame: brightest pixel (250, 244, 227), no
pixel with every channel at 250 or over, where the clamp has 123 to 212 over six frames; the campfire at noon: mean flame colour
(214, 167, 118), the original's (226, 177, 111)). The curve alone does it: the grade without it (ACES share 0), `fog` and `nightgrade`
change nothing. With the fire share the street torch has 86 to 200 such pixels over six frames, the campfire at noon (234, 179, 113) and at
night (219, 165, 82) against the original's (217, 163, 79), and
the room's torches match the clamp; the picture outside the flames is unchanged (the torch's bowl and the lit ground keep the curve), the
same with anti-aliasing off, FXAA, SMAA, TAA and TAA upscaling from two thirds. A gain on the fire draws cannot do this: the pale pixels
are about (5.3, 3.4, 1.65) before the curve, which reaches white only from about 10 a channel, so a gain that whitens the core whitens the
orange round it too. A plain mix `(1 - s) * curve(c) + s * clip(c)` left a flame in front of its lit bowl pale (21 such pixels in a frame).
The default Meitou tone map is the hybrid curve (`ToneMapOperator.Hybrid`, choice 3, default ACES share 0.75; its ACES-share slider is shown only when Hybrid is selected): it blends Narkowicz ACES (`0.7 * c`) with the game's clamp over `smoothstep(0, 0.25, c)` so ACES's linear-light toe does not crush dark values while mid-tones (`0.5 -> 0.495`) and highlight roll-off stay unchanged, and the grade's contrast uses a `0 -> 0, 1 -> 1` Hermite S-curve (`mix(t, 3t^2 - 2t^3, 2 * (uContrast - 1))`) instead of subtracting `(uContrast - 1) * 0.5` from black (the earlier curve and linear contrast crushed dark night terrain decals such as `Pool05.dds` human blood pools (`0x800000`) from `[6..16]`/255 dark red in the original game to solid `[0, 0, 0]`; **Observed** against the original game via `KenshiHarness` on a `Pool05.dds` pool on Shem sand at `(-21388, 312, 16283)` at `03:14`). Both backends share `PostProcessShaders.Composite` (`PostComposite` on Metal, untested).
The per-channel soft shoulder option (`ToneMapOperator.Shoulder`, choice 1, `PostProcessShaders.SoftShoulder`, shared by the composite and portraits on both Vulkan and Metal, Metal untested) is identity up to `K = 0.75` on each channel, then `K + (1 - K) * (1 - exp(-(c - K) / (1 - K)))` above it, so mid-tones stay faithful to the game's clamp while sunlit highlights roll off without hard clipping. **Observed** (Great Desert open dunes at 14:21, 1920x1080, clean defaults against original D3D11 Kenshi): mean sand RGB `(215.5, 105.1, 59.8)`, `R - G = 110.3`, saturation `0.723`, `0.45%` red clipped, against original D3D11 `(219.5, 106.3, 62.6)`, `R - G = 113.1`, saturation `0.714`, `19.72%` red clipped, while Hybrid 0.75 pulled red down to `(187.5, 107.1, 62.0)`, `R - G = 80.4`.
The AgX tone map (tone map choice 4, `PostProcessShaders.AgX`, the composite and the portraits) is KenshiNative's `tonemap.operator = AgX`: the exposed scene decoded to light (gamma 2.2), scaled by 1.085, then Sobotka's AgX in its published polynomial fit (inset matrix, log2 clamped to -12.47..4.03 EV, the sixth-order sigmoid, outset) and clamped. KenshiNative exposes `lin = hdr^2.2 * 0.18 / adapted^2.2 * 2^exposure_ev` (its `knExposureEV`, grey target 0.18, `exposure_ev` 0.692 in the preset compared) over the same adapted luminance the game divides its key 0.55 by, so against the game's exposure its light is `0.18 * 2^0.692 / 0.55^2.2` = 1.085 times as bright (**Verified** against its source, `hdrfp4.knpatch` `knComposite` and `kn_grade.hlsl` `KN_TM_AgX`). The grade (saturation 1.06) stands in for its saturation 1.05. **Observed** (Howler Maze shore, day 1 09:35, the same eye as the original with KenshiNative, DLAA, traced sun and GTAO): red over blue of the sky 0.71 with the hybrid, 0.82 with AgX, 0.85 in the original; of the near sand 1.11, 1.22 and 1.27.
Both auto-exposure ping-pong targets are seeded before smoothing starts, and the adaptation reads
the previous frame's output rather than the target it is writing; either mistake flickers dark/bright.
**Rooms have no exposure of their own** (Meitou once measured and scaled the rooms in view apart, through a traced mask of their pixels): the
whole picture takes the game's rule, so a room is as bright as its light makes it. A pixel taken for a room's when it was the street's, or the
reverse, showed as a patch several times too bright or too dark (**Observed**: awnings and barrels on every roof in view of an open interior,
the outer walls of a viewed building, characters in an open ruin); a room too dark is a matter of its light ([render-gi](render-gi.md)).

Night grading weights scotopic luminance (Jensen2001 night-sky model evaluated at sRGB primaries)
using measured scene luminance/adaptation; daylight contribution must fade to zero. Night red
terrain can be original ambient-map colour rather than lamp/emissive input. Haze follows weather
and sun; Meitou default strength0.5, game1, slider0..3.

Weather particle resolution: off/quarter/half/auto/full; density multiplies emission and changes
appearance/population, not just shading cost. Auto sends a technique's draw to the half or quarter target by its sprites' mean
screen size (20 / 80 px), but only while each sprite keeps the pixels its texture needs (`ParticleTextureDetail`: the texture's side
over its largest reduction, up to 32, that changes its premultiplied brightness by at most 10 %). **Observed** (the install's
textures): soft dust and smoke (`Sand-Wisp`, `smoke_trans1`, `DustMite`) 16 px, `Snake-Wisps01` 128, ash flakes 128, the dust
swirls' twig debris (`Ticker01`-`03`, 5 to 20 units, dark) 256, so the debris stays full size: a few flying close had sent the whole
draw to quarter size, which blurred them into dark smudges (user report, Squin).
At full size a storm's sprites are drawn into the scene and again into the upscaler's reactive mask (TAA: the motion target's alpha), both
fill-bound; each pass discards a fragment whose blend leaves its target unchanged (alpha 0 for an alpha blend and the coverage, black for an
additive one), which is the same picture to the bit. **Observed** (#2624's dust storm in Skinner's Roam, ~16 700 `Sand-Wisp` sprites, 2560 x
1440, DLSS at 0.67, RTX 4070, alternated in one run): GPU 28.1 → 24.2 ms, the reactive-mask redraw (in `post`) 14.0 → 9.9 (with TAA before the change: 23.0 ms at full size, 10.2 at auto).
Metal runs the same shader, untested. Both chains draw the reduced-resolution particles twice, against each block's
nearest depth and against its farthest (`ParticleTargetsFar`), and the composite and the reactive mask take, from each of the four
nearest texels, both draws weighted bilinearly and by how close each draw's depth is to the pixel's (`ParticleUpsample`): on a
ridge the near draw's, on the land behind it the far draw's, which holds what lies between them. A farthest-only reduction let dust
behind thin characters bleed onto their silhouettes; one draw against a checkerboard of the two depths (with a joint bilateral 4x4
filter at depth edges) left the matching texels every other one along an edge, so the dust behind a dune ridge followed it in steps
(**Observed**, a dune ridge in front of far dust, Vulkan: the ridge's outline in front of the far dust stepped, then smooth; the Metal chain's is not run).
Where a block's two depths lie within 4 % (or it is all sky) its farthest is written as 0, so the second draw rejects every fragment there and
shades only along depth edges; likewise the filtered composite evaluates the four render pixels' surfaces only where they differ by
more than 4 %. **Observed** (the same view, 2560 x 1440, DLSS, 4090): the particle draws 0.05 → 0.04 ms (master 0.02, the rest the
lighting below), the picture within 1/255 (99th percentile); the particle passes together within the run-to-run noise of master's.
A draw's size follows its sprites' mean screen size (half from 20 px, quarter from 80), capped by its texture's detail
(`ParticleTextureDetail`, measured at decode: the fewest pixels across, halving from the texture's size, whose box-reduced copy brought back
up bilinearly stays within 0.04 mean premultiplied difference; a size is allowed from 2 or 4 times that), and a size is only used from 6 screens of
overdraw. **Observed** (the game's particle textures): soft ones need 4-64 px (dust mites 32, mist 32-64, smoke 8-32, sand wisps 4-32), sharp
ones 256-2048 (blood splats `Splatt0x` 256-1024, `BloodSplash` 2048, drifting leaves 256); the decapitation spurt (`HackBlood-system`, splats
scaled up to 54x) was drawn at quarter size, a blurred dark blotch, and stays full size now. Each size is left 15 % past its threshold and a size below half its overdraw, so dust near one does not flip between looks as the
view moves; with a vendor upscaler the overdraw rule is off (full-size dust would be in what DLSS upscales, and trail). With a vendor upscaler (DLSS, FSR) the low-resolution particles are
blended over its output instead of the scene it upscales (`PostProcess.ParticlesAfterUpscale`, half then quarter size, the composite reading
the render-size depth at `uScale` render pixels per output pixel), drawn with the unjittered projection, and left out of the reactive mask:
DLSS took drifting see-through dust as standing still (its default preset ignores the reactive mask) and trailed it in rows of streaks
(motion vectors for the dust left about half of them). Over the output both sizes go in one pass with their own temporal filter
(`LateParticles.CompositeFiltered`, `ParticleLate`): each display pixel takes the particles at the surfaces of the four render pixels round
it (the jitter undone), weighted bilinearly, then last frame's result (reprojected by the closest surface's motion, kept within the four
values, widened by the layer at the nearest and farthest surface of the 3 x 3 render pixels round them) blended in at 0.1. From the four
alone, a pixel beside an outline whose four all fell on one side (as the jitter decides) clamped its history to that side and the outline
kept a one-pixel staircase (**Observed**, ridges in front of dust, still camera: hard steps, then intermediate shades as the upscaler's own edge). One surface per pixel (the nearest of the 2 x 2, before) put a hard pixel edge back on the upscaler's smooth
outline wherever a ridge stood in front of the dust: a staircase. Off an outline the four agree, so drifting dust does not trail.
On an outline (`outlineLayer`) the upscaler's pixel C already mixes the near surface with the far one without its dust, so a plain mix of the
layers at the two surfaces let the bare far colour through: a line of sky colour round every ridge in front of dust (user report, 2026-11-08).
There the layer is chosen so that "over" C gives b (near layer over R) + (1 - b) (far layer over K): R and K the mean scene colours of the 3 x 3
render pixels on each side (depth split at the geometric mean), b C's share of R (C projected on K → R; the bilinear share where R and K look
alike). Its colour gains b (1 - b) (far alpha - near alpha) (R - K), floored so the result stays non-negative. **Observed** (user, DLSS, 2026-11-08): the outline gone.
**Observed** (a desert view with drifting dust, DLSS, 1600 x 900): flicker between frames in the dust (99.9th percentile of the second difference) still
camera 6.5 → 2.5/255, 0.25°-a-frame orbit 25 → 20.5; turning 1.5° and panning 30 units a frame, no trails. A vendor upscaler that fails
that frame gets them in the scene before the TAA. Effect units beyond 4000 units are stepped at 20 Hz, beyond 9000 at 10 Hz (the cost);
their particles are drawn ahead along their velocity by the time queued since the unit's last step (up to 0.1 s), so they move every
frame instead of in jumps (**Observed**, the same view: the far dust's change from frame to frame, its spread over its mean 0.45 → 0.26;
stepping every unit every frame gave 0.36). An effect is simulated only while the camera is within the active radius (6912) plus its view
distance of its bounds, and stopped past 1.15 times that: a unit coming into range appeared with its whole cloud (its age caught up at
once) and one leaving vanished. With the Meitou `fog` switch each unit is drawn faded by its distance, full to 85 % of that range and
gone at it (`EffectUnit.RangeFade`), so both happen out of sight (**Observed**, over the desert, the camera moving 40 units a frame: every
unit stopped was at fade 0, every one started with an age at fade 0.2 or less). **Observed** (a Hub
storm, DLSS): the dust the same as blended in the scene (mean difference 1.2/255, the dust's shapes only). TAA keeps them in the scene: its
output is its next history. Texture anisotropy caps mipmapped samplers, distinct from texture
resolution/LOD bias. [Particle simulation](formats/particle-universe.md).

Particle coverage (FSR's reactive mask, DLSS's bias hint, TAA's motion alpha): alpha, or brightness times alpha for additive
sprites, depth-tested. Rain (`CAMERA_RAIN`/`CAMERA_ACID_RAIN`) counts 30x, saturating; fire (placed effects' additive draws)
as it is, capped at 0.9 (AMD's guidance); the rest as it is. Rain and fire stay full size at every particle setting.
**Observed** (FSR and TAA at 1080p): 30x on every sprite leaves the scene behind dust grainy under TAA and blurred under FSR;
without its gain rain's streaks fade; a distant torch a few pixels high flickers at 30x.
Streaks: a fire draw whose particles travel their own larger side in under 0.1 s (`ParticleRenderer.StreakSeconds`;
`ParticleSimulation.CrossingTime`, the sum of the larger sides over the sum of the speeds) is sparks, each in a pixel for one frame, which
no temporal history holds. Under TAA it counts 30x as rain does. With a vendor upscaler (DLSS, FSR, MetalFX) sparks, rain and the bolts'
tracers (not the weapon trails) are left out of the scene
and the mask and drawn over the upscaler's output, at the display's size with the unjittered projection, at every particle setting
(`ParticleRenderer.DrawStreaks`, `PostProcess.DrawLateStreaks`; `MetalPostChain.DrawLateStreaks`, untested): no depth is attached there, so
each fragment is tested against the nearest of the four scene depths round it; such sparks are not in the fire's light (`FireLight`, the
scene's), so the curve applies to them. Rain's interior cut reads the same four depths for its open-building test, and rain and tracers
fade into the surface behind them only with the Meitou `fog`, as in the scene. Without a temporal upscaler (no anti-aliasing, FXAA, SMAA)
all three are drawn in the scene.
**Observed** (the base game alone; Stack at 23:40, the Holy Sinner Torch's `Sparks`, 0.15 x 0.75 units, about 0.6 x 3 pixels at
1280 x 720 from the camera of [particle-universe](formats/particle-universe.md)'s torch observation; Meitou's default look; the sparks of
a screenshot are its pixels at least 40/255 redder than the median of the six to ten taken in a row): crossing time at most 0.020 s for
the sparks, at least 0.26 s for the flame techniques of the pot and the street torch. The original through the harness: streaks 1 x 3 to 4
pixels, 8 a screenshot, adding (97, 55, 8)/255. Meitou with no anti-aliasing at render scale 1: 15 a screenshot, (109, 49, -3). At render
scale 0.67 before: DLSS 0.2 a screenshot, FSR 1.4, TAA 0.2, each about half as bright; after: DLSS 10 at (104, 60, 3), FSR 12 at
(100, 54, 4), TAA 7 at (115, 54, 2). Seen over a roof's edge (DLSS), 10 a screenshot above the edge and none on the roof; behind a wall,
none. FXAA and SMAA at scale 1 leave each spark about two thirds as bright ((65, 31, 0), (71, 37, 2)); with the `aa` switch off at render
scale 0.67 (FXAA over the scene at the render size) 7 a screenshot, two pixels wide, at (75, 36, 1).
**Observed** (the base game alone, headless at 30 fps, 1280 x 720, Meitou's default look; the Hub's square at 10:00, the camera 150 from
its pivot at pitch 30; a screenshot's streak pixels are those at least 10/255 brighter than the median of the ten taken in a row). Rain
(`Heavy_Rain` forced): no anti-aliasing at render scale 1 91000 to 96000 a screenshot, with the particles off about 1000 in every mode. At
render scale 0.67 in the scene: DLSS 20600, FSR 87500, TAA 87800. Over the upscaler's output: DLSS 106000, FSR 92500; at 20/255 DLSS
51000 and FSR 33600 against 32900 without anti-aliasing. From inside the Hub's bar (its
roof hidden), no anti-aliasing against DLSS: 45 and 32 of the open room's 56000 pixels, 14900 and 14300 of the 129000 of the street beside
it. Tracers: a scripted streak of a tracer's width, alpha and length rule (`Debris.AddTracers`) flown across the square at 450 units a
second (the Ranger's `shot speed` 400 to 500) through the tracers' draw, clear weather, 30 screenshots a mode; the measure is the
brightness over the median picture without the streak, each column's peak in the band along its line, the mean of the 200 brightest
columns over the ten screenshots where it is highest (with the `tracers` switch off: 5 without anti-aliasing, 3 to 5 DLSS, 7 FSR and
TAA). In the scene: no anti-aliasing 10.3/255, DLSS 4.3, FSR 9.9, TAA 10.4. Over the upscaler's output: DLSS 12.3, FSR 9.4 (no
anti-aliasing 8.9 and TAA 9.8 in that run).

### Adaptive exposure

`exposure` switch (Meitou, on; Graphics > Colour; `PostOptions.AdaptiveExposure`, `WorldFrame.ShadeExposure`). The game's daytime band
minimum 0.8 holds nearly every daytime view: the new game's open desert at 10:00 measures a mean of 0.567 (0.574 all Faithful), a save
of a cliff canyon at 12:02 0.276 (0.311 with Indirect light off), so the game shows both at one fixed exposure and the canyon is
near black (**Observed**, `ReadExposure` after offscreen shots). Meitou's adaptation target under the band's minimum is the mean times
`Exposure.Min / ShadeExposureReference` (0.8 / 0.57: a scene darker than that desert is shown as bright as it), no lower than the daytime
minimum over the **Adaptive exposure strength** slider (1 to 3x, default 1.2: 0.67) nor the night's minimum, the band's own at or above its
minimum. The adaptation is smoothed towards the target, not clamped after it, at `PostProcess.AdaptiveExposureRate` 2 / s (90 % of a change in
1.2 s; the game's 0.5 / s took 4.6 s) (`PostProcessShaders.Adapt` `uShade`, `MergedKernels` `ShadeScale`,
`PostComposite` on Metal). A held exposure keeps the game's rule. **Observed** (offscreen 1280x720, Meitou against `--faithful exposure`): new game at 10:00, 17:00 and 23:00 pixel-identical;
at 18:30 (mean 0.457, band still 0.8 until sunY 0.2) 1.25x; the canyon and a shaded save lifted 1.7x. The night minimum as the floor
(2.9x in the canyon) showed the canyon brighter than an open sunny view, the sunlit wall blown; a floor without the reference lifted the open
desert 1.4x too.

## Bloom

An optional effect (`PostOptions.Bloom`, Off | On), off in the Meitou look as in the game (magnitude 0), with its strength under it, 0..0.25 (0.13 by
default; KenshiNative's 0.04). `--bloom <s>` sets the strength and turns it on for one run. Vulkan only: Metal's chain has no bloom pass, and its
settings no row for it.
Port of KenshiNative's `docs/features/bloom-rewrite.md`, which has the derivation and its checks.
`Bloom.cs` runs after the upscaler on the picture the composite reads; no history.
The composite mixes, `lerp(scene, psf ⊗ scene, strength)`, in linear light before exposure, so a
uniform image is unchanged. The scene is gamma-encoded (no sRGB step), so the prefilter decodes
each texel (power 2.2) before a 4x4 box to 1/2, with a firefly ceiling of 64 linear units
(`c (1 + (L/F)^4)^-1/4`). Then Jimenez 13-tap downs to 1/128 (stops before a side drops under 4)
and 3x3 tent ups `U_i = w_i L_i + tent(U_i+1)` into the 1/4 level. Weights for levels 2..7:
0.41405, 0.21190, 0.10986, 0.10064, 0.04074, 0.12281 (sum 1; a missing level's weight goes to the
coarsest). They are KenshiNative's fit to the eye's photopic PSF (Spencer et al. 1995) at a 45°
fovY. The composite reads the 1/4 level through a 4-tap cubic B-spline (no square around small lights).
RGBA16F targets (10-bit mantissa prevents 5/6-bit R11G11B10F banding after gamma encoding and night exposure). **Observed** (Hub, 02:00, 1600x900, DLSS): a round halo centred on the lamp
at 0.25, frame mean linear luminance within 2.5% of off; GPU 0.07 ms on the run's average.

## Camera effects order

Upscaler, depth of field, the mods' scene passes, exposure, bloom, composite. A lens acts on the light before the sensor responds, so the depth of field runs on the
HDR picture and comes before the exposure's measure, which then reads the frame the player sees. Bloom is the glare of what reached the sensor, so
it comes after, and a defocused light keeps its glow.
Each writes its own target: the upscaler's output is the next frame's history. The world's overlays (UI, panels) draw later in their own layer.

It runs only in a whole view of a scene (`PostOptions.CameraEffectsHeld`, `ViewWindow`), in the free camera, on a camera the cinema holds, with its editor (F6) open
or recording, or where a mod's [camera modifier](modding.md#camera-modifiers) asks for it (`PostOptions.CinematicView`, set per frame by the game), never over
the title. "Camera effects in the strategy camera" (`CameraEffectsEverywhere`, off) adds that camera. Both backends (`GameLoop`, `MetalGameLoop`) set `CinematicView`
per frame and run the depth of field, the vignette, the grain and photo mode's filter.

## Letterbox

An optional effect (`PostOptions.Letterbox`, the `letterbox` switch, Off | On; off in both looks), ours, not the game's: black bars leave the
world's picture the shape of "Letterbox aspect" (`LetterboxAspect`, 1.33 to 2.76, 2.39 by default), above and below for a shape wider than
the picture, at the sides for a narrower one (`Letterbox.Bars`). It is the chain's last pass (`PostProcessShaders.Letterbox`: a full-screen
draw that discards the picture's pixels), after the anti-aliasing and the heat haze so the bars' edges stay straight, before the mods'
picture passes and under the interface; only in a whole view of a scene, in every camera. Photo mode's frame and the cinema's clean picture
keep their own bars. Both backends; Metal untested. **Observed** (2026-11-27, Windows, Vulkan, offscreen, 1600 x 900): bars of 115 rows,
the picture between them 2.388 to 1; off, the picture is unchanged.

## Mod passes

Code mods add full-screen passes at two places ([modding](modding.md), "Post passes"; `PostPassRunner`): `Scene` after the depth of field
and before the exposure's measure, so the exposure, bloom and tone map see what a pass wrote; `Picture` after the heat haze, the game's own
last pass then drawing into a display-size picture (RGBA8, RGBA16F in HDR output) instead of the frame's target, and the last mod pass into
the target. Each stage keeps at most two pictures, made when a pass first runs. A pass that reads the surfaces' normals gets a copy
(RG16 at the render size) taken before the particles' and the post chain's targets reuse the surface target's memory. `PostProcess.RunCompositeChain` keeps its name and
parameters: mods that patched it to get the same place still bind.

## Depth of field

Optional (`dof`, `PostOptions.DepthOfField`, off in every look). Port of KenshiNative's `docs/features/dof-rewrite.md`, without its sparkle, `DepthOfField.cs` (one implementation recorded through `IGpuContext`, run by both `PostProcess` and `MetalPostChain`):
at the picture's size after the upscaler, in linear light, no history. Half-size prepare (RGBA16F, CoC in alpha, the nearest depth of four), near CoC tiles and dilation, far
gather, near gather (premultiplied), full-size composite: far field by the full-size CoC with a CoC-weighted upsample, near field over it. Four rings at most.

The CoC is a thin lens's, not a slider's radius (KenshiNative's). A full-frame sensor, 24 mm high (`ThinLens`), and the camera's vertical field of view give the focal length f;
with f-number N and focus s, the disc's diameter on the sensor at depth z is `f^2 / (N (s - f)) * |z - s| / z`, the sky at infinity, in half-size pixels at most 1.5 % of the
height and 24 (times `PostOptions.PictureScale` in a photo-mode picture drawn larger than the window). 10 world units are a metre (see "Fog" above). Radius at infinity at 1080p and f/1, half-size pixels:

| lens | focus 5 m | focus 20 m |
|---|---|---|
| 45° (29.0 mm, the default lens) | 1.9 | 0.5 |
| 20° (68 mm) | 10.5 | 2.6 |

So at the default lens a far focus is nearly sharp, as a real lens would be: the blur asks for a long lens, a near focus or a wide aperture (`Depth of field aperture`, f/0.25 to
f/22, 1 by default; below about f/1 no real lens goes).

Focus and aperture come from the key the cinema holds (`Focus`, `Aperture`, [viewer](viewer.md#cinematic-camera)), else the autofocus and the slider. Autofocus
(`CameraEffectShaders.DofFocus`, `PostOptions.LensAutoFocus`): a one-texel target holds the focus distance, the nearest surface among 25 taps in a spot at the picture's centre
(3 % of its height each way), eased from the last frame's in log distance over 0.15 s (snapped after half a second without a frame); the prepare and composite passes
compute the lens from it. On sky alone it falls back to the camera target's distance. The target's distance alone focused behind a close face (the head's bone), **Observed**. A sharp zone (`PostOptions.LensSharpZone`, photo mode's Sharp zone, world units each side of the focus) is taken out of the distance from the focus before the CoC: what lies in it is wholly sharp. The far gather weighs each sample by one over its own disc's area (its light is spread over that disc); weighed alike, a blurred figure before a more blurred background kept a sharp outline (**Observed** in play). A 5 x 5 binomial (`DofFarFilter`, step a quarter texel in focus to one texel from a CoC of 4, taps weighed by their blur) then removes the grain the gather's few taps leave. Water writes no depth, so it takes the CoC of what lies under it. Particles take the surface's behind them.
The depth is jittered: the composite shifts its tap by the jitter, and an edge may still shimmer a render pixel.

**Backends.** Both run `DepthOfField` after the upscaler and before the exposure's measure (Metal: `MetalPostChain.End` after the temporal resolve or MetalFX), with the lens in `ThinLens`.
On top-down targets (Metal's: `RenderTargetsBottomUp` false) its passes draw with `PostProcessShaders.VertexRowsDown`, so `vUv` runs from row 0 as on Vulkan; the rows then run down with the
picture, so the jitter's y is negated (the jitter is along clip y, as MetalFX's `JitterOffsetY` takes it). The autofocus spot is given from the picture's top: it is the row on top-down targets and
one minus it on bottom-up ones (Vulkan's, whose row 0 is the bottom).
**Observed** (2026-11-20, photo mode, 1280x720, Wanderer start, f/0.5): with the focus at 15 m the figure stays sharp and the ground above and below it blurs, on Metal (MetalFX temporal) and on
Vulkan (MoltenVK, Apple M6; the same picture before and after `DepthOfField` replaced the Vulkan passes). With the autofocus point set by Ctrl click at 10 % from the top, both keep the far ground
sharp and blur the figure and the near ground; at 90 % Vulkan keeps the near ground sharp and blurs the far one. Before 2026-11-20 Vulkan used the spot as a row unchanged, so its point was
mirrored vertically (**Observed**: 10 % focused the near ground).

## Vignette and film grain

Optional Meitou switches `vignette` and `grain` (Post FX tab, off in every look; `PostOptions.Vignette`, `VignetteStrength` 0.35, `FilmGrain`, `GrainStrength` 0.3);
the game has neither. Photo mode's Look tab shows these same settings (no second copy: a change there is the setting's and is saved with it). In the composite, after the
grade and photo mode's filter, before the dither, in every camera of a whole scene view (not a tiled screenshot's tile, not over the title):

- **Vignette:** the colour times `1 - strength x smoothstep(0.2, 1, r)`, r the distance from the window's centre over the distance to its corner. The window is the
  picture, or photo mode's frame (`VignetteAspect`), so a cropped picture keeps its vignette.
- **Grain:** a value noise of the interleaved gradient noise, cells of 1.5 pixels (times `PictureScale` in a larger photo), a new offset each frame, added with amplitude
  `0.2 x strength x (0.3 + 2.8 l (1 - l))`, l the pixel's luminance: strongest in the mid-tones.

**Observed** (a test scene, photo mode): the corners darken at strength 0.8; the grain shows over sepia and noir pictures.

**Metal:** the same composite shader. `CompositeLook.Of` makes the filter, vignette and grain uniforms for both backends (`PostProcess.SetLook`, `PostComposite.SetLook`); the Metal chain
says whether a scene was drawn (`SceneInputs.HaveScene`), as Vulkan's `_haveScene`. **Observed** (2026-11-20, `--renderer metal`, photo mode, 1280x720 MetalFX temporal): sepia at 100 %, vignette 0.8 and
grain 0.6 together darken the corners, tint the picture and show the grain.

## SMAA

Meitou's non-temporal alternative to FXAA (`--smaa`, or anti-aliasing "SMAA" in settings): SMAA 1x as
reference SMAA computes it, ported from the Dust framework's D3D11 passes. It runs on the composite's LDR
picture instead of FXAA, before the heat haze, and only when no upscaler runs. Passes
(`PostProcessShaders.Smaa*`, lookup textures in `SmaaLookup`):
- edges: luma (Rec. 709 weights) steps to the left and top neighbour of at least the quality's threshold
  and at least half the largest step round the pixel (local contrast adaptation 2);
- weights: each edge searched both ways, 2 pixels per bilinear fetch, up to the quality's fetches; SearchTex
  (64×16 R8) corrects the last fetch to the edge's end, AreaTex (160×560 RG8, orthogonal part, subsample row 0)
  gives the coverage from the two ends' crossing edges and the square-rooted distances. No diagonal or corner
  patterns. The edges target is sampled bilinearly here;
- neighbourhood blend: the axis with the larger weight, two bilinear taps moved by the weights.
"SMAA quality" (`PostOptions.SmaaQuality`, shown only while SMAA is chosen) takes SMAA's presets' threshold
and search length: Low 0.15 / 4, Medium 0.1 / 8, High 0.1 / 16 (default), Ultra 0.05 / 32. Dust ships 0.05;
on The Hub it changed 9.1 % of the pixels against 6.4 % at 0.1, the extra ones ground-texture blur
(**Observed**, viewer at 2560×1440). With FXAA or SMAA chosen the picture renders at native size
(`UpscaleOptions.Spatial`): the render scale and sharpness rows show only with an upscaler (render scale also
with no anti-aliasing, as plain scaling).
The tables are the bytes of SMAA's `AreaTex.h` / `SearchTex.h` (MIT), embedded from `assets/smaa`; the
engine has no RG8 format, so AreaTex is widened to RGBA8 on upload.

## Tried: UI depth stamp (removed)

Writing depth 0 under fully opaque UI (22% of the HUD screen, `UiPainter.OpaqueCoverage`) so the
scene is not shaded there, with the exposure leaving those pixels out and the layers passes
discarding, gave **no measurable gain** (RTX 4070, 1594x896 DLSS, paused fixed view, gpu ms off
6.8/7.0 vs on 6.8-7.3, noise ~0.3 ms). The scene stage is probably not fragment-bound there;
**Unknown:** whether it helps at a higher render resolution, or whether early depth rejection
took effect (the full-screen stamp upper bound was not run). Scene targets hold the picture
upside down, so depth rectangles must be mirrored in Y.

## Validation

**Verified** merged-pass checks: Faithful/FXAA and TAA reference images byte-identical in the
named swamp screenshot test; DLSS/FSR outputs require baseline-noise comparison. Other layer,
mask, half-resolution and fog-rate changes are not blanket pixel-parity claims. Compare still
and moving views at matched time/weather/upscaler. [bench.md](bench.md).
**Limits:** screen-space information, temporal disocclusion, coarse fog shading,
and lost GI specular occlusion on resolved surfaces without `ssr`; see feature docs for uncertainty.
