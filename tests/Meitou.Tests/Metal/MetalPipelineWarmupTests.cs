using Meitou.Data.World;
using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Gi;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Shaders;
using Meitou.Game.Rendering.Metal;
using Meitou.Game.Rendering.Post;
#if MEITOU_METAL
using SharpMetal.Metal;
using SharpMetal.ObjectiveCCore;
#endif

namespace Meitou.Tests.Metal;

/// <summary>
/// Regression tests for Metal shader disk-cache key isolation, <see cref="LoadCaches.Disabled"/> handling, parallel
/// <see cref="MetalShaders.PrecompileBatch"/> + <see cref="MetalShaders.DrainPrewarmedStages"/> error tolerance, M3+ discrete-compute GI shader
/// translation, and thread-safe <see cref="MetalPipelines.Prepare"/>.
/// </summary>
public class MetalPipelineWarmupTests
{
    /// <summary>
    /// Verifies that <see cref="ShaderCache.Key"/> produces distinct cache keys across Metal (<c>HalfPrecision = true</c>) vs Vulkan
    /// (<c>HalfPrecision = false</c>), <c>DepthReversed</c>, and <c>FragmentBindingBase</c>, preventing cross-backend SPIR-V cache collisions.
    /// </summary>
    [Fact]
    public void ShaderCacheKeyIsolatesMetalAndVulkanOptions()
    {
        const string vs = "#version 330 core\nvoid main() { gl_Position = vec4(0.0); }";
        const string fs = "#version 330 core\nout vec4 fragColour;\nvoid main() { fragColour = vec4(1.0); }";

        var vulkan = new ShaderCompileOptions { HalfPrecision = false, DepthReversed = true, FragmentBindingBase = 32 };
        var metal = new ShaderCompileOptions { HalfPrecision = true, DepthReversed = true, FragmentBindingBase = 32 };
        var conventional = new ShaderCompileOptions { HalfPrecision = true, DepthReversed = false, FragmentBindingBase = 32 };
        var baseZero = new ShaderCompileOptions { HalfPrecision = true, DepthReversed = true, FragmentBindingBase = 0 };

        string vulkanKey = ShaderCache.Key(vs, fs, vulkan, GlslProgramCompiler.CacheVersion);
        string metalKey = ShaderCache.Key(vs, fs, metal, GlslProgramCompiler.CacheVersion);
        string conventionalKey = ShaderCache.Key(vs, fs, conventional, GlslProgramCompiler.CacheVersion);
        string baseZeroKey = ShaderCache.Key(vs, fs, baseZero, GlslProgramCompiler.CacheVersion);

        Assert.Equal(metalKey, ShaderCache.Key(vs, fs, metal, GlslProgramCompiler.CacheVersion));
        Assert.NotEqual(vulkanKey, metalKey);
        Assert.NotEqual(metalKey, conventionalKey);
        Assert.NotEqual(metalKey, baseZeroKey);
    }

    /// <summary>
    /// Verifies that the M3+ Metal GI/RT discrete-compute kernels precompiled for Ultra/Extreme translate cleanly with
    /// <c>discreteSet = 0, bindless = true</c> (matching <c>MetalShaders.ComputeDiscrete</c>).
    /// </summary>
    [Fact]
    public void MetalDiscreteGiComputeKernelsTranslateCleanly()
    {
        var compiler = new GlslProgramCompiler(new ShaderCompileOptions
        {
            UseDiskCache = false,
            HalfPrecision = RelaxedToHalf.Available,
            DepthReversed = true,
        });
        int cap = GiCache.CapacityFor(8UL << 30, pressure: false);
        string[] kernels =
        [
            GiShaders.ProbeInvalidate,
            GiShaders.ProbeOffsetPublish,
            GiShaders.ProbeTrace(GiProbes.MaxRays, relocate: true, clouds: true),
            GiShaders.ProbeBlend(GiProbes.MaxRays),
            GiShaders.ProbeRelocate(GiProbes.MaxRays),
            GiResolveShaders.Denoise,
            GiCacheShaders.ForCapacity(GiCacheShaders.Evict, cap),
            GiCacheShaders.ForCapacity(GiCacheShaders.Touch, cap),
            GiCacheShaders.ForCapacity(GiCacheShaders.Arguments, cap),
            GiCacheShaders.ForCapacity(GiCacheShaders.Trace(relocate: true, clouds: true, subgroup32: false, sunMap: true), cap),
            GiCacheShaders.ForCapacity(GiCacheShaders.Smooth, cap),
            GiCacheShaders.ForCapacity(GiCacheShaders.Gather, cap),
            TracedSunShaders.Reset,
            TracedSunShaders.Arguments,
            TracedSunShaders.Quarter,
            TracedSunShaders.FillClassify,
            TracedSunShaders.Fill,
            TracedSunShaders.FillGrass,
            PenumbraFilter.PlanesSource,
            PenumbraFilter.Source,
            TracedSunVolume.Source,
            TracedGrass.Expand,
            LampShadowShaders.Trace(LampShadowShaders.MaxLamps),
            CharacterLightShaders.SurfelList,
            CharacterLightShaders.SurfelWeights,
            CharacterLightShaders.Gather,
            CharacterLightShaders.Expand,
            CharacterLightShaders.Pixels,
            GiShaders.Reflect,
            TracedCharacters.Skin.Replace("uniform Count {", "uniform Push {", StringComparison.Ordinal),
        ];

        foreach (string glsl in kernels)
        {
            var translated = MetalShaderLayout.TranslateCompute(compiler, glsl, discreteSet: 0u, bindless: true);
            Assert.False(string.IsNullOrEmpty(translated.Msl));
            Assert.True(translated.PlainBindings);
        }
    }

#if MEITOU_METAL
#pragma warning disable CA1416
    /// <summary>
    /// Verifies that <see cref="MetalShaders"/> enables the SPIR-V disk cache by default and respects <see cref="LoadCaches.Disabled"/>.
    /// </summary>
    [Fact, Slow]
    public void MetalShadersEnablesDiskCacheUnlessLoadCachesDisabled()
    {
        ObjectiveC.LinkMetal();
        var device = MTLDevice.CreateSystemDefaultDevice();
        Assert.SkipWhen(device.NativePtr == IntPtr.Zero, "No Metal GPU available on this host.");

        bool previous = LoadCaches.Disabled;
        try
        {
            LoadCaches.Disabled = false;
            var withCache = new MetalShaders(device);
            Assert.True(withCache.Compiler.DefaultOptions.UseDiskCache);

            LoadCaches.Disabled = true;
            var withoutCache = new MetalShaders(device);
            Assert.False(withoutCache.Compiler.DefaultOptions.UseDiskCache);
        }
        finally
        {
            LoadCaches.Disabled = previous;
        }
    }

    /// <summary>
    /// Runs <see cref="MetalShaders.PrecompileBatch"/>, <see cref="MetalShaders.DrainPrewarmedStages"/>, and parallel
    /// <see cref="MetalPipelines.Prepare"/> on a headless <see cref="MetalContext"/>, verifying zero late pipelines on subsequent lookup,
    /// graceful handling of a broken shader in the batch, and clean disposal with no double-dispose.
    /// </summary>
    [Fact, Slow]
    public void PrecompileBatchDrainAndParallelPipelinePrepareRunCleanlyOnHeadlessMetal()
    {
        ObjectiveC.LinkMetal();
        var device = MTLDevice.CreateSystemDefaultDevice();
        Assert.SkipWhen(device.NativePtr == IntPtr.Zero, "No Metal GPU available on this host.");

        bool previousDisabled = LoadCaches.Disabled;
        LoadCaches.Disabled = true;
        try
        {
            var queue = device.NewCommandQueue();
            using var ctx = new MetalContext(device, queue, MTLPixelFormat.BGRA8Unorm);

            const string brokenCompute = "#version 450\nvoid main() { this_does_not_compile(); }";
            int maxDone = 0, lastTotal = 0;
            object progressGate = new();
            ctx.Shaders.PrecompileBatch(
                native: [],
                tessellated: [],
                compute: [FoliageShaders.ScanCompute, brokenCompute],
                legacy: [(PostProcessShaders.Vertex, PostProcessShaders.SsaoApply)],
                progress: (done, total) =>
                {
                    lock (progressGate)
                    {
                        if (done > maxDone) maxDone = done;
                        if (total > lastTotal) lastTotal = total;
                    }
                });

            Assert.True(lastTotal > 0);
            Assert.Equal(lastTotal, maxDone);

            // Broken shader must be caught and logged without aborting precompile or preventing valid shaders from warming.
            ctx.Shaders.DrainPrewarmedStages();

            var computeProgram = ctx.Shaders.Compute(FoliageShaders.ScanCompute, "precompile test scan");
            var legacyProgram = ctx.Shaders.Legacy(PostProcessShaders.Vertex, PostProcessShaders.SsaoApply, "precompile test apply");

            var formats = new AttachmentFormats(InternalFormat.Rgba16F, InternalFormat.None);
            var graphicsDesc = DrawState.For(formats, false).Pipeline(legacyProgram, new VertexLayout([]), PrimitiveType.Triangles, formats,
                "precompile test apply");
            var computeDesc = new ComputePipelineDesc(computeProgram, "precompile test scan");

            ctx.Pipelines.Prepare([graphicsDesc], [computeDesc]);
            Assert.Equal(0, ctx.Pipelines.LatePipelines);

            // Subsequent Get calls must hit the prepared pipelines without incrementing LatePipelines.
            _ = ctx.Pipelines.Get(graphicsDesc);
            _ = ctx.Pipelines.Get(computeDesc);
            Assert.Equal(0, ctx.Pipelines.LatePipelines);

            ctx.Pipelines.Forget(legacyProgram);
            ctx.Pipelines.Forget(computeProgram);
            ctx.Shaders.Dispose(legacyProgram);
            ctx.Shaders.Dispose(computeProgram);
            ctx.Shaders.DisposePrewarmedStages();
        }
        finally
        {
            LoadCaches.Disabled = previousDisabled;
        }
    }
#pragma warning restore CA1416
#endif
}
