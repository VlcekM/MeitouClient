using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gi;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Terrain;
using Silk.NET.Vulkan;

namespace Meitou.Tests.Vulkan;

/// <summary>
/// GPU integration tests for <c>VK_KHR_pipeline_executable_properties</c>: RADV zero-spill portable invariants, disk pipeline-cache isolation,
/// NVIDIA raw-only isolation and <c>llvmpipe</c> fallback.
/// </summary>
public sealed class PipelineExecutableMetricsTests(ITestOutputHelper output)
{
    /// <summary>
    /// Set-0 descriptor bindings matching <c>GiCache.Trace</c> with <c>sunMap: true</c> and <c>clouds: false</c>.
    /// </summary>
    static readonly (uint, DescriptorType)[] GiCacheSet0 =
    [
        (0, DescriptorType.AccelerationStructureKhr), (1, DescriptorType.StorageBuffer), (2, DescriptorType.StorageBuffer),
        (3, DescriptorType.UniformBuffer),
        (4, DescriptorType.CombinedImageSampler), (5, DescriptorType.CombinedImageSampler), (6, DescriptorType.CombinedImageSampler),
        (7, DescriptorType.CombinedImageSampler), (8, DescriptorType.CombinedImageSampler), (9, DescriptorType.CombinedImageSampler),
        (10, DescriptorType.CombinedImageSampler), (11, DescriptorType.CombinedImageSampler), (12, DescriptorType.CombinedImageSampler),
        (13, DescriptorType.StorageBuffer), (14, DescriptorType.StorageBuffer), (17, DescriptorType.StorageBuffer),
        (18, DescriptorType.CombinedImageSampler),
        (19, DescriptorType.CombinedImageSampler),
    ];

    /// <summary>
    /// Set-0 descriptor bindings matching <c>GiProbes.MakeLightPrograms</c> (<c>CharacterLightShaders.GatherFor</c>).
    /// </summary>
    static readonly (uint, DescriptorType)[] CharGatherSet0 =
    [
        (0, DescriptorType.AccelerationStructureKhr), (1, DescriptorType.StorageBuffer), (3, DescriptorType.UniformBuffer),
        (4, DescriptorType.CombinedImageSampler), (5, DescriptorType.CombinedImageSampler), (6, DescriptorType.CombinedImageSampler),
        (7, DescriptorType.CombinedImageSampler), (8, DescriptorType.CombinedImageSampler), (9, DescriptorType.CombinedImageSampler),
        (10, DescriptorType.CombinedImageSampler), (11, DescriptorType.CombinedImageSampler), (12, DescriptorType.CombinedImageSampler),
        (18, DescriptorType.CombinedImageSampler),
        (19, DescriptorType.StorageBuffer), (20, DescriptorType.StorageBuffer), (21, DescriptorType.StorageBuffer),
        (22, DescriptorType.StorageBuffer),
    ];

    /// <summary>
    /// Set-0 descriptor bindings matching <c>LampShadowPass</c>.
    /// </summary>
    static readonly (uint, DescriptorType)[] LampShadowSet0 =
    [
        (0, DescriptorType.CombinedImageSampler), (1, DescriptorType.CombinedImageSampler), (2, DescriptorType.AccelerationStructureKhr),
        (3, DescriptorType.StorageBuffer), (4, DescriptorType.UniformBuffer), (5, DescriptorType.StorageImage),
        (6, DescriptorType.CombinedImageSampler), (7, DescriptorType.CombinedImageSampler), (8, DescriptorType.CombinedImageSampler),
        (9, DescriptorType.StorageImage), (10, DescriptorType.StorageImage), (11, DescriptorType.CombinedImageSampler),
    ];

    /// <summary>
    /// Vertex layout matching instanced mesh native shaders (objects and foliage).
    /// </summary>
    static readonly VertexLayout MeshVertexLayout = new(
        new VertexInput(0, InternalFormat.Rgb32F, 12, false),
        new VertexInput(1, InternalFormat.Rgb32F, 12, false),
        new VertexInput(2, InternalFormat.Rg32F, 8, false),
        new VertexInput(3, InternalFormat.Rgba32F, 16, false),
        new VertexInput(4, InternalFormat.Rgba8, 4, false),
        new VertexInput(7, InternalFormat.Rgba32F, 64, true),
        new VertexInput(8, InternalFormat.Rgba32F, 64, true),
        new VertexInput(9, InternalFormat.Rgba32F, 64, true),
        new VertexInput(10, InternalFormat.Rgba32F, 64, true));

    /// <summary>
    /// Vertex layout matching terrain patches.
    /// </summary>
    static readonly VertexLayout TerrainPatchLayout = new(new VertexInput(0, InternalFormat.Rg32F, 8, false));

    /// <summary>
    /// Typical HDR colour + reversed depth formats.
    /// </summary>
    static readonly AttachmentFormats HdrTargets = new(InternalFormat.Rgba16F, InternalFormat.DepthComponent32F);

    /// <summary>
    /// Terrain set-2 layout for <c>TerrainConstants</c> and visibility feedback.
    /// </summary>
    static readonly GpuSetLayout TerrainConstantsLayout = GpuSetLayout.Fixed([
        new GpuSlot(0, GpuSlotKind.UniformBuffer, GpuStage.All, 1, OffsetAtBind: true),
        new GpuSlot(1, GpuSlotKind.StorageBuffer, GpuStage.Fragment, 1),
    ]);

    /// <summary>
    /// Probes whether the runner offers a device matching <paramref name="predicate"/> without enabling
    /// <see cref="VulkanDeviceOptions.PipelineExecutableProperties"/> so capture-init failures never turn into skips.
    /// </summary>
    static bool ProbeDevice(string gpu, bool rayTracing, Func<VulkanDevice, bool> predicate)
    {
        try
        {
            using var probe = VulkanDevice.Create(new VulkanDeviceOptions
            {
                Validation = null,
                Gpu = gpu,
                RayTracing = rayTracing,
                PipelineExecutableProperties = false,
            });
            return predicate(probe);
        }
        catch (Exception e) when (e is VulkanException or NoUsableGpuException or DllNotFoundException or EntryPointNotFoundException
            or Silk.NET.Core.Loader.SymbolLoadingException)
        {
            return false;
        }
    }

    /// <summary>
    /// Creates a headless device with <see cref="VulkanDeviceOptions.PipelineExecutableProperties"/> enabled; lets initialization failures fail
    /// the test directly.
    /// </summary>
    static VulkanDevice CreateCaptureDevice(string gpu, bool rayTracing = true, string? cachePath = null) =>
        VulkanDevice.Create(new VulkanDeviceOptions
        {
            Validation = null,
            Gpu = gpu,
            RayTracing = rayTracing,
            PipelineExecutableProperties = true,
            PipelineCachePath = cachePath,
        });

    /// <summary>
    /// Builds representative real compute and native graphics pipelines against <paramref name="ctx"/>.
    /// </summary>
    static void BuildRepresentativePipelines(GpuContext ctx, NativeFrame frame, bool includeRayQuery)
    {
        if (includeRayQuery)
        {
            uint req32 = ctx.Device.HasWave32Subgroups ? 32u : 0u;
            var giCacheSunMapSrc = GiCacheShaders.ForCapacity(
                GiCacheShaders.Trace(relocate: true, clouds: false, subgroup32: true, sunMap: true), GiCache.Capacity);
            var giCacheSunMap = ctx.Shaders.Compute(giCacheSunMapSrc, "gi cache trace", GiCacheSet0, req32,
                GiCache.TraceSpecialization(relocate: true, clouds: false, sunMap: true, GiCache.Capacity), GpuSetLayout.Bindless);
            ctx.Pipelines.Get(new ComputePipelineDesc(giCacheSunMap, "gi cache trace"));

            var giCachePlainSrc = GiCacheShaders.ForCapacity(
                GiCacheShaders.Trace(relocate: false, clouds: false, subgroup32: true, sunMap: false), GiCache.Capacity);
            var giCachePlain = ctx.Shaders.Compute(giCachePlainSrc, "gi cache trace", GiCacheSet0[..^1], req32,
                GiCache.TraceSpecialization(relocate: false, clouds: false, sunMap: false, GiCache.Capacity), GpuSetLayout.Bindless);
            ctx.Pipelines.Get(new ComputePipelineDesc(giCachePlain, "gi cache trace"));

            var charGather = ctx.Shaders.Compute(CharacterLightShaders.GatherFor(subgroup32: true), "gi character surfels", CharGatherSet0,
                req32, GpuSetLayout.Bindless);
            ctx.Pipelines.Get(new ComputePipelineDesc(charGather, "gi character surfels"));

            var lampShadow = ctx.Shaders.Compute(LampShadowShaders.Trace(LampShadowShaders.MaxLamps), "lamp shadow trace", LampShadowSet0, 0u,
                GpuSetLayout.Bindless);
            ctx.Pipelines.Get(new ComputePipelineDesc(lampShadow, "lamp shadow trace"));
        }

        var foliageCull = ctx.Shaders.Compute(FoliageShaders.CullCompute, "foliage cull");
        ctx.Pipelines.Get(new ComputePipelineDesc(foliageCull, "foliage cull"));

        var objects = frame.Program(BuildingLodShaders.VertexNative(), BuildingLodShaders.FragmentNative(), "objects");
        ctx.Pipelines.Get(new GraphicsPipelineDesc(objects, MeshVertexLayout, PrimitiveType.Triangles, HdrTargets,
            BlendState.Off, DrawState.Rgba, PolygonKind.Fill, AlphaToCoverage: false, DepthClamp: false, "objects"));

        var terrain = frame.Program(TerrainShaders.PatchVertexNative(), TerrainShaders.FragmentNative(), "terrain patch", TerrainConstantsLayout);
        ctx.Pipelines.Get(new GraphicsPipelineDesc(terrain, TerrainPatchLayout, PrimitiveType.Triangles, HdrTargets,
            BlendState.Off, DrawState.Rgba, PolygonKind.Fill, AlphaToCoverage: false, DepthClamp: false, "terrain patch"));

        var foliage = frame.Program(FoliageShaders.MeshVertexNative(), FoliageShaders.MeshFragmentNative(), "foliage mesh");
        ctx.Pipelines.Get(new GraphicsPipelineDesc(foliage, MeshVertexLayout, PrimitiveType.Triangles, HdrTargets,
            BlendState.Off, DrawState.Rgba, PolygonKind.Fill, AlphaToCoverage: false, DepthClamp: false, "foliage mesh"));
    }

    /// <summary>
    /// Verifies RADV captures exact ACO metrics on real RT compute and native graphics pipelines using only portable zero-spill invariants.
    /// </summary>
    [Fact]
    [Slow]
    public void Radv_captures_exact_aco_metrics_with_zero_spills_on_hot_shaders()
    {
        bool available = ProbeDevice("RADV", rayTracing: true, d => d.IsRadv && d.OffersPipelineExecutableProperties);
        Assert.SkipWhen(!available, "No RADV device offering VK_KHR_pipeline_executable_properties available");

        using var device = CreateCaptureDevice("RADV", rayTracing: true);
        Assert.True(device.IsRadv && device.HasPipelineExecutableProperties);

        using (var ctx = new GpuContext(device))
        using (var frame = new NativeFrame(ctx))
        {
            BuildRepresentativePipelines(ctx, frame, includeRayQuery: device.HasRayQuery);
            var metrics = ctx.Pipelines.ExecutableMetrics;
            Assert.NotNull(metrics);

            var report = metrics.Snapshot();
            using var summary = new StringWriter();
            PipelineExecutableMetrics.PrintSummary(report, summary);
            output.WriteLine($"ValidationEnabled={device.ValidationEnabled} HasRayQuery={device.HasRayQuery}");
            output.WriteLine(summary.ToString());

            Assert.Equal(device.HasRayQuery ? 8 : 4, report.Pipelines.Count);
            if (device.HasRayQuery)
            {
                uint req32 = ctx.Device.HasWave32Subgroups ? 32u : 0u;
                var traces = report.Pipelines.Where(p => p.Name == "gi cache trace").ToList();
                Assert.Equal(2, traces.Count);
                Assert.Equal(
                    PipelineExecutableMetrics.ComputeVariantKey(req32,
                        GiCache.TraceSpecialization(relocate: false, clouds: false, sunMap: false, GiCache.Capacity)),
                    traces[0].Variant);
                Assert.Equal(
                    PipelineExecutableMetrics.ComputeVariantKey(req32,
                        GiCache.TraceSpecialization(relocate: true, clouds: false, sunMap: true, GiCache.Capacity)),
                    traces[1].Variant);
            }
            foreach (var pipeline in report.Pipelines)
            {
                Assert.False(string.IsNullOrEmpty(pipeline.Variant));
                Assert.Equal(PipelineExecutableMetrics.MonolithicMode, pipeline.CompilationMode);
                Assert.NotEmpty(pipeline.Executables);
                foreach (var exec in pipeline.Executables)
                {
                    Assert.NotNull(exec.Aco);
                    Assert.Equal(0UL, exec.Aco.SpilledSgprs);
                    Assert.Equal(0UL, exec.Aco.SpilledVgprs);
                    Assert.Equal(0UL, exec.Aco.ScratchSize);
                    Assert.True((exec.Aco.SubgroupsPerSimd ?? 0) > 0, $"{pipeline.Name}/{exec.Stages}: expected SubgroupsPerSimd > 0");
                    Assert.True((exec.Aco.CodeSize ?? 0) > 0, $"{pipeline.Name}/{exec.Stages}: expected CodeSize > 0");
                    Assert.True((exec.Aco.Instructions ?? 0) > 0, $"{pipeline.Name}/{exec.Stages}: expected Instructions > 0");
                    Assert.True((exec.Aco.Sgprs ?? 0) > 0, $"{pipeline.Name}/{exec.Stages}: expected Sgprs > 0");
                    Assert.True((exec.Aco.Vgprs ?? 0) > 0, $"{pipeline.Name}/{exec.Stages}: expected Vgprs > 0");
                }
            }
        }

        Assert.True(device.ValidationErrors == 0, "Validation errors:\n" + string.Join("\n", device.ValidationLog));
    }

    /// <summary>
    /// Verifies enabling <see cref="VulkanDeviceOptions.PipelineExecutableProperties"/> neither creates nor modifies <c>PipelineCachePath</c>.
    /// </summary>
    [Fact]
    [Slow]
    public void Pipeline_cache_path_is_isolated_when_executable_properties_enabled()
    {
        bool available = ProbeDevice("RADV", rayTracing: false, d => d.IsRadv && d.OffersPipelineExecutableProperties);
        Assert.SkipWhen(!available, "No RADV device offering VK_KHR_pipeline_executable_properties available");

        string dir = Path.Combine(Path.GetTempPath(), $"meitou-exec-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string missingPath = Path.Combine(dir, "missing-cache.bin");
            using (var d = CreateCaptureDevice("RADV", rayTracing: false, cachePath: missingPath))
            {
                Assert.True(d.IsRadv && d.HasPipelineExecutableProperties);
                using var ctx = new GpuContext(d);
                var cull = ctx.Shaders.Compute(FoliageShaders.CullCompute, "foliage cull");
                ctx.Pipelines.Get(new ComputePipelineDesc(cull, "foliage cull"));
            }

            Assert.False(File.Exists(missingPath));

            string existingPath = Path.Combine(dir, "existing-cache.bin");
            byte[] sentinel = [.. Enumerable.Range(0, 64).Select(i => (byte)(i ^ 0x5A))];
            File.WriteAllBytes(existingPath, sentinel);
            using (var d = CreateCaptureDevice("RADV", rayTracing: false, cachePath: existingPath))
            {
                Assert.True(d.IsRadv && d.HasPipelineExecutableProperties);
                using var ctx = new GpuContext(d);
                var cull = ctx.Shaders.Compute(FoliageShaders.CullCompute, "foliage cull");
                ctx.Pipelines.Get(new ComputePipelineDesc(cull, "foliage cull"));
            }

            Assert.Equal(sentinel, File.ReadAllBytes(existingPath));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// Verifies NVIDIA preserves raw vendor statistics without populating typed RADV/ACO metrics.
    /// </summary>
    [Fact]
    [Slow]
    public void Nvidia_preserves_raw_stats_without_populating_aco_metrics()
    {
        bool available = ProbeDevice("NVIDIA", rayTracing: false, d => d.IsNvidiaDriver && d.OffersPipelineExecutableProperties);
        Assert.SkipWhen(!available, "No NVIDIA device offering VK_KHR_pipeline_executable_properties available");

        using var device = CreateCaptureDevice("NVIDIA", rayTracing: false);
        Assert.True(device.IsNvidiaDriver && device.HasPipelineExecutableProperties);

        using var ctx = new GpuContext(device);
        var cull = ctx.Shaders.Compute(FoliageShaders.CullCompute, "foliage cull");
        ctx.Pipelines.Get(new ComputePipelineDesc(cull, "foliage cull"));
        var report = ctx.Pipelines.ExecutableMetrics!.Snapshot();
        Assert.False(report.IsRadv);
        Assert.True(report.IsNvidia);
        Assert.Single(report.Pipelines);
        var exec = Assert.Single(report.Pipelines[0].Executables);
        Assert.Null(exec.Aco);
        Assert.NotEmpty(exec.RawStats);

        using var summary = new StringWriter();
        PipelineExecutableMetrics.PrintSummary(report, summary);
        output.WriteLine(summary.ToString());
    }

    /// <summary>
    /// Verifies <c>llvmpipe</c> cleanly reports unsupported executable properties and builds pipelines without throwing.
    /// </summary>
    [Fact]
    [Slow]
    public void Llvmpipe_falls_back_cleanly_without_executable_properties()
    {
        bool available = ProbeDevice("llvmpipe", rayTracing: false, d => d.IsSoftware && !d.OffersPipelineExecutableProperties);
        Assert.SkipWhen(!available, "No llvmpipe software device lacking VK_KHR_pipeline_executable_properties available");

        using var device = CreateCaptureDevice("llvmpipe", rayTracing: false);
        Assert.False(device.HasPipelineExecutableProperties);

        using var ctx = new GpuContext(device);
        Assert.Null(ctx.Pipelines.ExecutableMetrics);
        var cull = ctx.Shaders.Compute(FoliageShaders.CullCompute, "foliage cull");
        var pipe = ctx.Pipelines.Get(new ComputePipelineDesc(cull, "foliage cull"));
        Assert.True(pipe.Native != 0);
    }
}
