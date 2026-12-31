using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Shaders;
using Meitou.Game.Rendering.Metal;
using Meitou.Game.Rendering.Post;
using Silk.NET.SPIRV;

namespace Meitou.Tests.Metal;

/// <summary>
/// Cross-platform regression tests verifying that the modified GTAO and post-processing fragment shaders compile cleanly both with <c>HALF</c>
/// disabled (Vulkan) and enabled (Metal), translate to valid MSL through spirv-cross, and preserve expected precision and strict-math contracts.
/// </summary>
public class PostGtaoShaderTests
{
    /// <summary>
    /// Compiler with <c>HALF</c> disabled, matching the Vulkan backend's full-precision path.
    /// </summary>
    static readonly GlslProgramCompiler VulkanCompiler = new(new ShaderCompileOptions
    {
        UseDiskCache = false,
        UseMemoryCache = false,
        HalfPrecision = false,
        DepthReversed = true,
    });

    /// <summary>
    /// Compiler with Metal legacy fragment binding offsets and, where the shaderc library has the optimizer, <c>HALF</c> as 16-bit arithmetic.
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
    /// Every GTAO and post-processing fragment shader modified for merged scene layers, <c>Rgba8</c> guide encoding, and 16-bit <c>HALF</c> math.
    /// </summary>
    static IEnumerable<(string Name, string FragmentGlsl)> Shaders()
    {
        yield return ("PostProcessShaders.SceneLayersGtao", PostProcessShaders.SceneLayersGtao);
        yield return ("GtaoShaders.Gather(false)", GtaoShaders.Gather(false));
        yield return ("GtaoShaders.Gather(true)", GtaoShaders.Gather(true));
        yield return ("GtaoShaders.Blur", GtaoShaders.Blur);
        yield return ("GtaoShaders.Apply", GtaoShaders.Apply);
        yield return ("GtaoShaders.ApplyTracedSun", GtaoShaders.ApplyTracedSun);
        yield return ("PostProcessShaders.Composite", PostProcessShaders.Composite);
        yield return ("PostProcessShaders.Fxaa", PostProcessShaders.Fxaa);
        yield return ("PostProcessShaders.SmaaEdges", PostProcessShaders.SmaaEdges);
        yield return ("PostProcessShaders.SmaaWeights", PostProcessShaders.SmaaWeights);
        yield return ("PostProcessShaders.SmaaBlend", PostProcessShaders.SmaaBlend);
        yield return ("PostProcessShaders.HeatHaze", PostProcessShaders.HeatHaze);
    }

    /// <summary>
    /// Compiles and translates every modified GTAO and post shader with both <c>HalfPrecision = false</c> and <c>HalfPrecision = true</c>.
    /// </summary>
    [Fact]
    public void ModifiedPostAndGtaoShadersCompileAndTranslateWithHalfDisabledAndEnabled()
    {
        foreach (var (name, fragmentGlsl) in Shaders())
        {
            var vulkan = VulkanCompiler.Compile(PostProcessShaders.Vertex, fragmentGlsl);
            Assert.NotEmpty(vulkan.FragmentSpirv);

            var metal = MetalCompiler.Compile(PostProcessShaders.Vertex, fragmentGlsl);
            Assert.NotEmpty(metal.FragmentSpirv);

            string msl = TranslateLegacyFragment(metal);
            Assert.True(msl.Contains("fragment_main", StringComparison.Ordinal), $"{name}: translated MSL missing fragment_main");
            if (RelaxedToHalf.Available)
                Assert.True(msl.Contains("half", StringComparison.Ordinal), $"{name}: expected 16-bit half precision types in Metal MSL");
        }
    }

    /// <summary>
    /// Verifies that <see cref="PostProcessShaders.SceneLayersGtao"/> exposes its GTAO and layer uniforms and that
    /// <see cref="PostProcessShaders.Composite"/> retains strict-math detection for its finite checks.
    /// </summary>
    [Fact]
    public void SceneLayersGtaoBindingsAndCompositeStrictMathArePreserved()
    {
        var merged = MetalCompiler.Compile(PostProcessShaders.Vertex, PostProcessShaders.SceneLayersGtao);
        var samplers = merged.Fragment.Samplers.Select(static s => s.Name).ToHashSet(StringComparer.Ordinal);
        var uniforms = merged.Fragment.Blocks.SelectMany(static b => b.Members).Select(static m => m.Name).ToHashSet(StringComparer.Ordinal);

        Assert.Contains("uAo", samplers);
        Assert.Contains("uNearDepth", samplers);
        Assert.Contains("uLayerHalf", samplers);
        Assert.Contains("uAoSize", uniforms);
        Assert.Contains("uCurve", uniforms);
        Assert.Contains("uLayers", uniforms);
        Assert.Contains("uHalf", uniforms);

        var composite = MetalCompiler.Compile(PostProcessShaders.Vertex, PostProcessShaders.Composite);
        string compositeMsl = TranslateLegacyFragment(composite);
        Assert.True(MetalShaderLayout.NeedsStrictMath(composite.FragmentSpirv, compositeMsl));
    }

    /// <summary>
    /// Applies Metal's legacy fragment binding remap and translates the SPIR-V fragment stage into MSL.
    /// </summary>
    static string TranslateLegacyFragment(CompiledProgram compiled)
    {
        byte[] moved = compiled.Fragment.DefaultBlock is not null
            ? SpirvPatch.MoveDefaultBlock(compiled.FragmentSpirv, 1)
            : compiled.FragmentSpirv;
        byte[] remapped = SpirvPatch.RemapBindings(moved, 0, 0, MetalShaderLayout.SetStride, MetalShaderLayout.LegacyFragmentBase);
        return MslTranslator.Translate(remapped, "fragment_main", ExecutionModel.Fragment);
    }
}
