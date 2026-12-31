using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Shaders;
using Meitou.Game.Rendering.Metal;
using Meitou.Game.Rendering.Terrain;
using Silk.NET.SPIRV;
#if MEITOU_METAL
using SharpMetal.Metal;
using SharpMetal.ObjectiveCCore;
#endif

namespace Meitou.Tests.Metal;

/// <summary>
/// Regression tests for Metal Reversed-Z (<see cref="DepthConvention.Reversed"/>), terrain prepass Early-Z/HSR
/// (<see cref="TerrainPrepassDepth"/>), and MSL translation of <see cref="TerrainShaders.ResolveFragmentNative"/> with covered-layer skipping and
/// 2-ULP depth matching.
/// </summary>
public class MetalReversedZAndTerrainTests
{
    /// <summary>
    /// Compiler matching Metal's Reversed-Z and, where the shaderc library has the optimizer, 16-bit <c>HALF</c> options.
    /// </summary>
    static readonly GlslProgramCompiler MetalCompiler = new(new ShaderCompileOptions
    {
        FragmentBindingBase = MetalShaderLayout.LegacyFragmentBase,
        UseDiskCache = false,
        UseMemoryCache = false,
        HalfPrecision = RelaxedToHalf.Available,
        DepthReversed = true,
    });

    /// <summary>
    /// Verifies that <see cref="TerrainPrepassDepth.Enabled"/> defaults to false so the terrain prepass keeps Early-Z and Apple Silicon HSR active
    /// without emitting <c>gl_FragDepth</c>.
    /// </summary>
    [Fact]
    public void TerrainPrepassDepthDefaultsToFalseWhenEnvVarUnset()
    {
        Assert.SkipWhen(!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MEITOU_TERRAIN_PREPASS_DEPTH")),
            "MEITOU_TERRAIN_PREPASS_DEPTH override is set in the environment.");

        Assert.False(TerrainPrepassDepth.Enabled);
        Assert.DoesNotContain("gl_FragDepth", TerrainShaders.PrepassResolveFragmentNative(interiorCut: false, depthOnly: true),
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Compiles and translates <see cref="TerrainShaders.ResolveFragmentNative"/> (both depth-only and shift variants) to MSL under Metal's
    /// Reversed-Z and <c>HALF</c> compile options, verifying covered-layer guards and 2-ULP <c>resolveDepthMatches</c> translate cleanly.
    /// </summary>
    [Fact]
    public void TerrainResolveFragmentTranslatesToMslUnderReversedZ()
    {
        const LightingMode lighting = LightingMode.NoProbes | LightingMode.MeitouShadows;

        foreach (bool depthOnly in new[] { true, false })
        {
            string vertex = TerrainShaders.ResolveVertexNative();
            string fragment = TerrainShaders.ResolveFragmentNative(march: true, normalMaps: null, reliefQuality: 1, trails: true,
                part: TerrainShaders.ResolvePart.Whole, simple: false, lighting: lighting, reliefRead: true, rowsDown: true,
                feedback: false, puddles: false, depthOnly: depthOnly);

            var (_, fs) = InterfaceLocations.Apply(vertex, fragment);
            fs = MetalShaderLayout.RewriteBindless(fs);

            byte[] spirv = SpirvPatch.RemapBindings(MetalCompiler.CompileNative(fs, fragment: true), 0, 0, MetalShaderLayout.SetStride);
            spirv = SpirvPatch.BindlessFetchImages(spirv, NativeShaders.BindlessSet, MetalShaderLayout.TableTotal);

            string msl = MslTranslator.Translate(spirv, "fragment_main", ExecutionModel.Fragment,
                argumentBufferSet: NativeShaders.BindlessSet);
            Assert.Contains("fragment_main", msl, StringComparison.Ordinal);
            Assert.Contains("as_type<uint>", msl, StringComparison.Ordinal);
        }
    }

#if MEITOU_METAL
#pragma warning disable CA1416
    /// <summary>
    /// Verifies that initialising and disposing a headless <see cref="MetalContext"/> preserves Reversed-Z (<see cref="DepthConvention.Reversed"/>).
    /// </summary>
    [Fact, Slow]
    public void HeadlessMetalContextPreservesReversedDepthConvention()
    {
        ObjectiveC.LinkMetal();
        var device = MTLDevice.CreateSystemDefaultDevice();
        Assert.SkipWhen(device.NativePtr == IntPtr.Zero, "No Metal GPU available on this host.");

        var queue = device.NewCommandQueue();
        Assert.True(DepthConvention.Reversed);

        using (var ctx = new MetalContext(device, queue, MTLPixelFormat.BGRA8Unorm))
        {
            Assert.NotNull(ctx.Shaders);
            Assert.True(DepthConvention.Reversed);
            Assert.Equal(0f, DepthConvention.Clear);
            Assert.Equal(DepthFunction.Gequal, DepthConvention.SceneCompare);
        }

        Assert.True(DepthConvention.Reversed);
    }
#pragma warning restore CA1416
#endif
}
