# Native renderer

Current API: `src/Meitou.Game/Rendering/Gpu/` (Core/Shaders included), windowing in `Rendering/Display/`.
Vulkan only; engine contracts below are checked against the named source, not game-format facts.
Feature algorithms: render-* docs/[index](README.md).

## Device, frame and lifetime

GpuContext owns device/libraries/bindless/uploads/frame/globals. GpuFeatures.Require needs
bindless descriptor indexing, multiDrawIndirect/drawIndirectFirstInstance. VulkanDevice requires
Vulkan1.3/dynamic-rendering/synchronization2/timeline; check optional capabilities before use.
Instance extensions: **Verified** (`VulkanInstanceExtensions`, `InstanceExtensionTests`): caller and surface requirements are checked against
the loader and enabled validation layer, with missing names reported before instance creation. On macOS the portability extension and its
flag are enabled together only when advertised. Vulkan [rejects unavailable requested extensions](https://docs.vulkan.org/refpages/latest/refpages/source/vkCreateInstance.html);
the [portability opt-in](https://docs.vulkan.org/refpages/latest/refpages/source/VK_KHR_portability_enumeration.html) is a loader extension.
FrameLoop: two default slots, pre-frame primary (uploads/culls/bakes) then draw primary, full
barriers around pre-frame. Reuse/retire only after GPU completion. Updating uploads while
recording affects the whole submitted frame; never overwrite a used DeviceBuffer range.

Buffers/Textures/Samplers define owned/borrowed resource bindings. FrameScratch per-slot bump
allocation tracks120-frame maximum+25%headroom, shrinks at>2x need; Cap overflow fails and caller
handles it. Staging can shed unused chunks; descriptor-referenced constants retain storage.
GpuAllocator carves 64 MB blocks; a block goes back to the driver only when empty. A refused shared block is asked for again at half the size,
down to the smallest that holds the request (`CreateBlockOrSmaller`; #1477: at 99% of a 2 GB card's budget a 64 MB block was refused for a 19 MB image). Streamed textures (`TextureDesc.Streamed`: world
textures, impostor atlases) never share blocks with long-lived images: each is made on a worker (`CreateTextureOffThread`: the world texture
caches' decode, `ImpostorTextures.MakeOffThread`), so new memory costs no frame; one of 4 MB or more gets memory of its own, freed the moment it is unloaded; the rest take slots in pools of one size each
(rounded to 64 KB, blocks of about 16 MB, filled fullest first, given back once empty), so a freed slot fits the next texture of its size.
The supersampled target the item icons are drawn into (48 MB) is marked streamed too, so its memory goes back whole once no icon waits to be drawn: at once
under the memory guard's pressure, else after 60 s (`CharacterRenderer.IdleIconTargets`).
Texture sizes cluster (2026-11-01 town: 541 world textures in 15 sizes, 216 atlas maps in 8). **Observed** (VRAM dump, 2026-11-01, ~40 min
of play): with variable-size carving in shared 64 MB blocks, 1286 MB was free but scattered over 64 blocks that long-lived images pinned.
On an integrated GPU with a device-local budget of 512 MB or less and a separate system heap, textures that are only sampled and copied (streamed
ones too) and device-local buffers of 1 MB or more prefer that heap's host-only memory types, while its usage plus the request
(at least a block) stays within half its driver budget. Attachments and the rest stay local while a block held there or the heap has room for them (a tenth of its budget
is left to the driver and to images that accept nothing else) and go to the system heap after that, or when the driver refuses them. Both heaps are the same RAM there, so `VulkanDevice.VideoMemory` (the VRAM guard)
counts the local heap plus that half of the system heap, and the sizes chosen from the budget are told 4 GB of it at most
(`GpuContext.VideoMemoryBudget`: the least size of each, as the chip is a slow one); `LocalMemory` is the local heap alone. log.txt has a `gpu` line with
both. Regular blocks are then 8 MB and streamed slot blocks 2 MB, and resizable BAR is not used for uploads. (#3261: with the streamed textures local
and only the local heap counted, a 455 MB budget stood at 92 to 147 % for whole sessions, so the guard let no building or clothing near the camera load.)
**Observed** in #1805's save on Low, on an RTX 4090 Laptop with
`MEITOU_FORCE_INTEGRATED=1` and `MEITOU_VRAM_BUDGET_MB` giving a 455 MB effective budget: the character editor used 433 MB locally with
13 character textures, versus 889 MB and zero before.
PipelineLibrary caches explicit descriptions and records late creation (LatePipelines). Before it makes one it writes a `pipeline` line to
log.txt (name, program, model, target formats, samples, vertex inputs, topology, blend and raster state; `compute` for a compute one): a driver
that faults in the call ends the game with nothing thrown, so the last line names the pipeline (#2142). A renderer with a fallback guards its
program, or a pipeline by its name when its program is shared (`IGpuContext.GuardPipelines`, `PipelineFaultGuard`): while one is made,
`pipeline-making.txt` in the data folder holds a line (device, driver, name) per guarded pipeline in flight (they are made on several threads);
the next start that finds it logs each, records them as faulted for that device and driver in `pipeline-faults.txt` (a made one is recorded as
made, once) and the renderer does without them (`SkyRenderer` falls back to the simple sky; `WorldObjectRenderer` falls back to `objects lean` /
`objects solid lean`, dithers see-through items in the opaque pass, and turns off building mip feedback; `CharacterRenderer` dithers its
see-through items when `characters see-through` faulted, #2596). Foliage mesh colour variants and debris switch independently to
[lean lighting](render-objects.md#lean-lighting) after a fault, keeping geometry and cut-outs, a foliage program together with its feedback
variant; a fault making a feedback variant turns off foliage mip feedback (impostors keep theirs). The feedback variant draws only the frames that
sample, so it must be lit as the plain one: lit lean alone, those frames lost sun shadows and GI, a flicker on tree trunks and rocks
(**Verified**, #4881: a `faulted` line written for `foliage meshes solid feedback`, RX 9070 XT). Deleting `pipeline-faults.txt` tries again; a
new driver version starts clean. Only the game's device guards (tests' devices do not); Metal guards nothing (every program counts as
made). `Prepare` has no caller: the loading warm-up draws what makes them, with the reflection (water in view or not) and cloud passes forced on and the portraits requested though the interface is hidden; parts a view may not draw (the terrain resolve's, the see-through items', the build menu's icons) make theirs at the first frame ([bench](bench.md) "Play benchmark").
CommandList records bindings/draw/dispatch/transfer/dynamic rendering, preserving host pass order.

In-process pipeline metrics (`VK_KHR_pipeline_executable_properties`, `PipelineExecutableMetrics`) are strictly opt-in
(`VulkanDeviceOptions.PipelineExecutableProperties`, `--bench-shader-stats`, or `MEITOU_PIPELINE_STATS=1|<path.json>`); normal runs do not
enable the extension or change pipeline creation flags.
- **Cache isolation** (**Observed**, RADV Mesa 26.3.3, `MESA_SHADER_CACHE_DISABLE=true`, 4 CS + 2 GFX): `CreateCaptureStatisticsBitKhr` adds
  ~0.22% inside its own cache (405,752 -> 406,652 B) with unchanged generated code, but changes the `VkPipelineCache` key so mixing flagged
  and unflagged runs triggers full recompiles and ~2x cache bloat (812,368 B). `CreateCaptureInternalRepresentationsBitKhr` stays decoupled and
  off by default because it inflates cache size ~51x (20.9 MB for the same 6 pipelines). `VulkanDevice` alone owns the bypass policy
  (`ShouldBypassDiskPipelineCache`): whenever either flag is active it uses an in-memory cache only, never reading or writing
  `PipelineCachePath`.
- **Diagnostic I/O safety**: `VulkanDisplay.Dispose()` flushes `MEITOU_PIPELINE_STATS` output inside a guard before `finally`-protected GPU
  teardown so file-system failures log to stderr without skipping resource release or masking an unwinding exception.
- **Cross-vendor & CI**: typed `AcoExecutableStats` populates only on `DriverId.MesaRadv`. **Observed** (RTX 5070 Ti Laptop GPU, NVIDIA
  620.85.02): NVIDIA returns 5-6 different stats without occupancy/spills/ISA mix and adds a `0x10_0000_0000` upper-bit sentinel to
  `Local Memory Size`, so non-RADV stats remain verbatim raw strings. **Observed** (Mesa 26.3.3 `llvmpipe`): lacks the extension and falls
  back cleanly; Metal/MoltenVK do not expose it. Keep `ShaderComplexityTests` as the GPU-free cross-platform gate; GPU tests assert portable
  zero-spill/scratch invariants rather than architecture-specific VGPR/wave ceilings.
- **GPL invariant** (**Observed**, RADV Mesa 26.3.3): when using `VK_EXT_graphics_pipeline_library`, every `CreateLibraryBitKhr` sub-library
  linked into a flagged pipeline must also pass `PipelineFactory.PipelineExecutableFlags(device)`. Flagging only the link call returns
  `Result.Success` with `Instructions`, `Latency`, `VALU`, `Hash` and `Pre-Sched` silently zeroed; linked GPL handles report
  `Driver pipeline hash = 0` and differ in codegen from monolithic pipelines, so records tag `CompilationMode` (`monolithic`,
  `gpl-fast-link`, `gpl-lto`).

Lost device: submissions, fence waits, acquire and present go through `VulkanDevice.Check`, which writes `DeviceFault`'s report to the log once
before the call throws (`vulkan    device lost at ...`: frames, video memory, then VK_EXT_device_fault's description, fault addresses and vendor
codes where the device has the extension). `MEITOU_DIAG_FAULT=1` adds what the addresses need to be read: `GpuAddressLog` (the ranges the driver
reports bound and unbound, VK_EXT_device_address_binding_report, plus the allocator's placement of each image and buffer in its block; the last
65536 unbound of each are kept; when no range covers a fault address, it also reports the nearest bound and unbound ranges below and above it
with their edge placement; a freed image or buffer's line says when and on which thread its release was asked for and which frame's end was to
run it) and `PassMarkers` (a host-visible word filled when the pre-frame buffer and each native segment begins, another when it ends: per frame
slot, the pass the GPU began and finished last). A segment's parts can be told apart with `IGpuContext.MarkStep` (the terrain resolve marks its
relief pass and its shading; `GiScene` marks its compaction, terrain, object, foliage, grass, character, surfel and top-level steps). For the
pass the GPU is inside, the report lists the passes up to it and the images its renderings write, with their addresses. A segment begins after a
full barrier, so a segment begun and not finished holds the fault; the steps within one have no barrier between them, so the step named is where
the GPU had got to, not proof that the fault is in it.

## Which GPU

`GpuChoice` picks the Vulkan device: the one asked for (`--gpu`, else `MEITOU_GPU`, else the Display page's Graphics card, `UserConfig.Gpu`; by
its number in log.txt's list or a part of its name, an exact name first) when it is usable, else the best. Best: every hardware GPU before any
software renderer, then the preferred kind (discrete; `VulkanDeviceOptions.PreferDiscrete`), integrated, virtual/other, then the most
device-local memory. A software renderer is a CPU device or one named llvmpipe, lavapipe, softpipe, SwiftShader or Microsoft Basic Render
Driver. Ranking by kind first matters: llvmpipe reports one device-local heap the size of system memory (**Verified** Mesa 25 llvmpipe in a
16 GB container: CPU type, one 15.7 GB device-local heap), so memory alone would put it above an integrated GPU's shared heap. A device that
fails a requirement (above) is skipped with its reason; the Graphics card list shows it greyed out after the usable ones, not selectable, its
reason in the row's hint. A software renderer is still used when nothing else is (CI and cloud runs on llvmpipe).
log.txt names the device in use (`vulkan    <name>, driver <its name and info> (<version>), Vulkan <API version>`), lists
every device (`gpu       1: <name>, <kind>, <GB> (in use | skipped: <why>)`), why an asked-for card is not in use, and a
`warning` line on a software renderer; the game then shows the player a notice after every load and new game (`SoftwareRendererNotice`), and the
launcher's preset detection names it and recommends Potato. When there is no usable device, no driver or no Vulkan loader (`NoUsableGpuException`),
the game exits with code 1 instead of crashing: log.txt's `error` line names the requirement with the same `gpu` lines, and on Windows a run with
the splash tells the player in a message box to update the graphics driver, on a laptop with two chips also that of the processor's own (#4174: an
old AMD one left neither listed, with a new NVIDIA one installed). Metal (macOS) has one GPU and no such choice.
The driver's version is `driverVersion` unpacked the vendor's way (`PackedVersion.Driver`): NVIDIA 10, 8, 8 and 6 bits, Intel on Windows 18 and
14, else a Vulkan version. **Observed**: vulkan.gpuinfo.org's HD Graphics 620 report 50395 (plain unpacking 0.404.2140) gives Intel's
101.2140, and an RTX 4070 on Linux gives 620.85.2.0 beside the driver's own "620.85.02".

## Synchronization and shaders

The engine's words for the synchronization: `Access` says how a pass uses a resource, `PassUse` says
which resource, and `GpuDependency` says what must be ordered against what. The backend turns them
into its own barriers (Vulkan: merged synchronization2 dependencies; Metal: none - Apple silicon
tracks the hazards). The renderers that know nothing of each other's resources order everything
against everything (`cmd.Order()`); the ones that do declare their uses (`Sync.PassUse`/`ResourceStates`
track whole-resource identity, not independent subresource histories: read/read no barrier, write→access
requires visibility, read→write execution ordering; `GpuPass` applies the merged dependencies and the
label immediately, no pass reordering). `Uploader` tracks touched buffer and texture subresources per frame wave and inserts a transfer barrier
only on repeated writes to the same target or before image-to-image copies (`CopyTextureLayers` / `CopyTextureMips`) on the upload buffer;
draw-buffer blits/mips/readback follow command order.

A texture made while a frame is open gets its move from UNDEFINED to GENERAL on the frame's pre-frame buffer, submitted after any immediate
buffer: a texture cleared or filled on an immediate buffer passes that buffer to `GpuContext.CreateTexture(desc, cmd)`, so the move comes
first. **Verified** (validation layer, #1740's save, Extreme, 2026-11-30): `LampTiles` cleared its atlas in UNDEFINED that way (the move after
it lets a driver drop the clear); with the buffer passed the error is gone.

Own GLSL through bundled shaderc; GlslProgramCompiler legacy cache3/native4, stage interface
locations and SPIR-V binding shifts. LegacyProgram set0 named blocks/samplers pushed, set1 dynamic
loose uniforms; resolve handles ahead. Native program layouts come from reflection, not one
assumed global set scheme. FrameGlobals publishes render-thread getters, Version invalidates
resolution, ApplyCount permits within-application caching; jobs consume prepared values.

A fragment stage's `discard` is compiled as a demote on Vulkan (`ShaderCompileOptions.DemoteDiscard`, set where the device has
`shaderDemoteToHelperInvocation`, core in 1.3; `GlslProgramCompiler.OptionLines` adds the extension and `#define discard demote`): the
fragment is dropped and its invocation runs on as a helper, so derivatives and implicit-LOD lookups after it stay defined in the 2x2 quad.
Metal keeps `discard`.
- **Verified** (opcode scan of the shader cache, 2026-11-14): the bundled shaderc (Silk.NET.Shaderc.Native 2.23.0, Vulkan 1.3 target) turns a
  plain `discard` into `OpTerminateInvocation`, after which derivatives are undefined; with the option a Hub run's 241 new modules hold
  `OpDemoteToHelperInvocation` (44 of them) and neither `OpTerminateInvocation` nor `OpKill`.
- **Verified** (validation layer, `--headless --no-gi`): the modules need the device feature (VUID-VkShaderModuleCreateInfo-pCode-08740
  without it, 0 errors with it). The `StorageImageExtendedFormats` capability needs no enabled feature.
- **Verified** (`--screenshot --new-game --ticks 60`, RTX 4070): demote against terminate differs in 102 of 1228800 pixels (largest step
  32/255), at dithered objects' edges; two runs of one build are identical.
- **Observed** (RX 580, AMD driver 25.8.1, release 0.19.0, two screenshots): with terminate, dark pixels along the triangle edges of
  characters and cut-out cloth in both shadow modes, and of opaque objects (a barrel, a pole's straps) with the Meitou shadows, whose
  receiver plane (`cross(dFdx(world), dFdy(world))`) is taken after the `discard`; terrain, whose shaders have no `discard`, is clean.
  With FSR every edge kept its render-resolution steps; with TAA edges were smooth.
- **Observed** (#4114, #4123, #4142, releases 0.54.0–0.55.0, NVIDIA RTX 30/40/50 series on Windows, drivers 610.88–621.47): adding an early
  `return;` right after `discard` (`{ discard; return; }`) under `DemoteDiscard` in `TerrainShaders.ResolvePartTest` causes
  `VK_ERROR_DEVICE_LOST` in `'terrain resolve, shading'` (invalid read at `0x0`, NVIDIA Event 13 `Illegal Instruction Encoding` / `PC Overflow`)
  on zoom-out; plain `discard;` avoids it. Keep `{ discard; return; }` only where a helper lane cannot safely run on (e.g. visibility-buffer
  empty-id guards with no rasteriser derivatives).
- **Unknown**: whether that driver renders the demote build correctly (no AMD hardware to test on), and why FSR did not accumulate there.

### Unculled draws

`CommandList.SetRaster` sets back-face culling just before it sets "no culling". **Observed** (#2094, Radeon RX 7600, AMD driver 26.8.1,
two diagnostic builds reading targets back): with `vkCmdSetCullMode(NONE)` alone that driver went on culling back faces on some frames. The
interior mask's unculled draw lost its eye-facing faces every other frame, and the interface layer stayed empty for frames in which about 80
draws went into it (up to 359 of 599 frames in 10 seconds); with the culling set first, 0 empty frames in every 10 seconds measured, in the
same run. Culled draws were never affected.

### Vertex bindings

Each vertex attribute is a binding of its own: binding = location, the attribute at offset 0 of it, the stride the vertex's, and the buffer bound
at the attribute's offset in the vertex (`Pipelines.FillVertexInputs`, `LegacyProgram.Attribute`). A binding other than the first therefore
has less than a whole stride left for the buffer's last vertex. Every buffer with the vertex usage is made 256 bytes longer than asked
(`GpuAllocator.VertexTailBytes`, at least the largest stride, 64), so the last vertex has a whole stride in every binding.
- **Verified** (Vulkan spec, "Shader Out-of-Bounds Memory Access"): with robust buffer access a vertex input read "may instead be bounds
  checked against a range rounded down to the nearest multiple of the stride of its binding", and one read outside lets the binding's others
  behave as outside too. `VulkanDevice` enables `robustBufferAccess` and Vulkan 1.3's `robustImageAccess` where supported.
- **Verified** (`--screenshot` of #661's save and camera, RTX 4070, a scratch build zeroing bytes 12-43 of each object mesh's last vertex):
  the picture has the report's dark, texture-smeared triangles in the same places (the half of each `carpet1.mesh` quad that uses its last
  vertex). With the tail and without the zeroing the picture is pixel-identical to the one before, and the
  validation layer reports 0 errors.
- **Observed** (#661, GPU not reported, `f2601d8aa`): such triangles in almost every building; not reproduced on the RTX 4070 from the
  report's save, a new game or the low-end, Medium and Faithful settings.
- **Unknown**: whether the reporter's driver bounds the bindings that way, so whether the tail removes #661; whether the RX 580's dark edge
  pixels above are the same last-vertex reads (zero normal and colour).

The renderers state their draw state, their formats and their resources in the GL vocabulary, not
in Vulkan's: DepthFunction, BlendingFactor, FrontFaceDirection, CullMode, PolygonKind,
BlendOperation, ColorMask, PrimitiveType, PixelViewport, PixelRect, InternalFormat, LoadOp,
ClearColour, IndexKind, TextureMinFilter, TextureMagFilter, TextureWrapMode. GlConventions maps
them to Vulkan (the front face flips: GL's counter-clockwise is Vulkan's clockwise; GL's 24-bit
depth is a 32-bit float). A second backend maps them to itself.
Depth: clip depth is 0..1 on both backends (no `VK_EXT_depth_clip_control`, no vertex remap); the stored depth is z/w. The scene
targets (scene depth, reflection, hover mask, markers, the particle and water depth copies derived from the scene's) are one
reversed 32-bit float buffer on both Vulkan and Metal: cleared to 0, near plane 1, far plane (the view distance) 0, compared GREATER/GEQUAL.
`DepthConvention` is the one place for the clear, the compare, the projection (`Perspective`, `Apply`), the wireframe bias
(`TowardViewer`) and the GLSL helper (`Glsl`: `depthIsSky`, `depthViewZ`, `depthOf`, `depthStep`, `DEPTH_SKY`/`DEPTH_NEAREST`, selected
by the `MEITOU_DEPTH_REVERSED` define both backends' compilers add). Renderers keep stating GL compare semantics; `GlConventions` / `MetalConventions` map them
literally. Shadow maps, previews, icons and bakes stay conventional (clear 1, Less). View-depth step of one float ulp, derived: reversed `1.2e-7 z` at any distance; conventional `1.2e-7 z^2 / near`.
The scene's near clip plane is `WorldCamera.ClipNear` = `n f / (2 f - n)` (about half of `Near`) on both backends: **Verified** (swamp-low screenshot,
master against the branch, mean difference 4.0 -> 0.04) that the former -1..1 clip volume over a 0..1 depth matrix drew down to there, and a
near chimney vanished when the reversed scene clipped at `Near`. `Near` stays the rule for the shadows'
fit and the close particles.
The resources and the commands below them are the same question: [resource-layer](resource-layer.md).

BindlessTable has seven typed sampler arrays (BindlessKind bindings0..6). Per-slot descriptor
journal replays at begin/before submission; freed indices wait for consumers. Updating an index
changes every submitted draw using it, including already-recorded draws. Use new indices for
mid-frame binding changes. At a slot's next begin a freed 2D, 2D-array or cube index points at the
stand-in, so a reader holding a stale index samples (0,0,0,1) instead of a destroyed view (issue #319:
AMD lost the device on such a read). **Observed** in the three #319 fault reports (nightly 20261110): a character texture's
index freed in frame N (its image destroyed at frame N+2's begin) was read by a draw of frame N+1; the reader is not known yet.
With `MEITOU_DIAG_FAULT=1` the table keeps each freed index's frame (`FreedIndices`) and the character draws log records that name
one (`StaleMaterialCheck`). Tables/views/globals are render-thread state.
`ScalarOf` lists the integer `InternalFormat`s (unsigned or signed samplers); all others sample as
float. Verified by `BindlessTests.Integer_textures_read_back_exact_values_through_the_bindless_arrays`
(integer routing and texels).

### Shader overrides

Debug aid (`ShaderOverrides`): with `MEITOU_SHADER_DIR=<dir>` every GLSL source given to the compiler is written once to
`<dir>/<hash>.<stage>.glsl` (first 16 hex digits of its SHA-256; stages `vertex`, `fragment`, `compute`, `tess-control`, `tess-evaluation`),
and a file there whose text differs from the source is compiled instead, before the SPIR-V caches are keyed. Grep the folder for a
function, edit the file, start the game again: no rebuild. A changed C# source gets a new hash (a new file); delete the folder to start clean.

### Pipeline creation time

A pipeline missing from `pipeline-cache.bin` (the first start after an update or a driver change) is made on the main thread under the loading
screen's "the view". The NVIDIA driver's time to make one grows much faster than the number of inlined copies of the Meitou shadow receiver
(`kenshiShadowMeitou` and its cascade filter `msCascade`, 32 taps each) in it, so two groups of call sites were merged: `msCascades` reads a
cascade and the next one it blends into through one `msCascade` call, and `kenshiLight` takes the sun's and the traced sun's shadow through one
`kenshiShadow` call, a loop pass each. Other `kenshiShadow` calls are not merged: the character programs keep one more for the skin light
entry (`CharacterSurface`) and the water shader has four (`WaterRenderer`). **Observed** (RTX 5070 Ti, Linux driver 620.85.02, no pipeline
cache): the first start's "the view" took 248 s before and 73 s after, with the same pictures and 8-10 % less GPU time in the launcher benchmark.
The SPIR-V `DontInline` control on the receiver (one body, real calls) is no alternative: it made those pipelines fast but the drawn frames hit
GPU exceptions (Xid 13, warp PC overflow, device lost).

## Render origin

Every scene pass projects eye-relative positions: a vertex program forms `position - uEye` (exact near the eye) and multiplies it by a view-projection without
the eye's translation, `RelativeRotation * projection` (`WorldFrame.Draw`; the eye formed in double, see [character-renderer.md "Precision"](character-renderer.md)),
never by `CreateTranslation(eye) * worldViewProjection` or a world view-projection, whose float translation row cancels numbers of 50000 and leaves errors of a
float step (0.004 units at 50000). `RenderOrigin.Relative` rewrites a legacy program's `uViewProjection * vec4(p, 1.0)` that way (terrain, water, impostors);
foliage, grass, objects, characters, debris, particles and the overlays form it themselves. A pass without the precise matrix (shadow cascades, reflection,
bakes, previews) takes `RenderOrigin.ViewProjection(vp, eye)`, the same convention at float precision. Shading keeps world positions. `WorldCamera.View` is
built from the angles at the origin, then translated: a look-at from the float eye turned the view at each eye step, and one at `eye + forward` rounds that
point to the eye's float step (a turn of about 2 px at 50000).
**Verified** with the viewer (`--at -47700,47500 --distance 15 --orbit-step 0.002 --sequence 24`, swamp grass, no AA, frame-to-frame mean difference):
before, the picture stood still and jumped 0.4-0.7 every 7-9 frames; after, 0.39-0.41 every frame. At 0.02 degrees a frame the per-frame image shift's
jitter fell from 0.16 to 0.08 px near and from 0.06 to 0.02 px far.

## Parallel recording and validation

Recording.Mode0 inline,1 serial secondary,2 default worker secondary. ParallelPass executes
insertion order; workers require>1 job and>=32 draws. RecordJobs cannot allocate/upload or
access mutable render-thread state; InJob guards even inline. Prepare constants/bindings first.
GlConventions keeps bottom-up images; presentation flips once, shader clip/front-face/upscaler
matrices agree. QueryArena reads completed slot timestamps without waits; GPU frame time includes
pre-frame. Parallel CPU stage sums are work, not elapsed duration.
Parity scripts compare10 Faithful views; repeat baseline first, pixel identity for unchanged
output, temporal/FSR baseline noise for nondeterministic output. Synchronization validation checks
resource/barrier/descriptor changes. [Benchmarking](bench.md). Logs/screenshots stay outside repo.
