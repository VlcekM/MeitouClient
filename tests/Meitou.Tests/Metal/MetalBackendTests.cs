using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Gi;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Shaders;
using Meitou.Game.Rendering.Metal;
using Meitou.Game.Rendering.Post;
using Silk.NET.SPIRV;

namespace Meitou.Tests.Metal;

/// <summary>
/// Regression tests for Metal shader compile options, legacy fragment binding remapping, pixel format byte sizes, and staging alignment.
/// Cross-platform shader translation tests run on every OS; Metal-API-specific tests compile under <c>MEITOU_METAL</c>.
/// </summary>
public class MetalBackendTests
{
    /// <summary>
    /// Compiler matching the Metal backend's legacy fragment binding base and options.
    /// </summary>
    static readonly GlslProgramCompiler Compiler = new(new ShaderCompileOptions
    {
        FragmentBindingBase = MetalShaderLayout.LegacyFragmentBase,
        UseDiskCache = false,
        HalfPrecision = true,
    });

    [Fact]
    public void NeedsStrictMathDetectsNoContractionAndFiniteChecksSelectively()
    {
        // GLSL `precise` emits OpDecorate ... NoContraction in SPIR-V (dropped by spirv-cross in MSL).
        var cull = MetalShaderLayout.TranslateCompute(Compiler, FoliageShaders.CullCompute, null, false);
        Assert.True(MetalShaderLayout.SpirvNeedsStrictMath(cull.Code));
        Assert.True(MetalShaderLayout.NeedsStrictMath(cull.Code, cull.Msl));

        // NaN/Inf guards emit OpIsNan/OpIsInf in SPIR-V and isnan(/isinf( in MSL.
        var velocity = MetalShaderLayout.TranslateCompute(Compiler, MergedShaders.Velocity, null, false);
        Assert.True(MetalShaderLayout.SpirvNeedsStrictMath(velocity.Code));
        Assert.True(MetalShaderLayout.MslUsesFiniteChecks(velocity.Msl));
        Assert.True(MetalShaderLayout.NeedsStrictMath(velocity.Code, velocity.Msl));

        var denoise = MetalShaderLayout.TranslateCompute(Compiler, GiResolveShaders.Denoise, null, false);
        Assert.True(MetalShaderLayout.SpirvNeedsStrictMath(denoise.Code));
        Assert.True(MetalShaderLayout.NeedsStrictMath(denoise.Code, denoise.Msl));

        // Hot world and plain compute shaders without precise or isnan/isinf keep fast-math enabled.
        var scan = MetalShaderLayout.TranslateCompute(Compiler, FoliageShaders.ScanCompute, null, false);
        Assert.False(MetalShaderLayout.NeedsStrictMath(scan.Code, scan.Msl));

        var grass = Compiler.Compile(FoliageShaders.GrassVertex, FoliageShaders.GrassFragment);
        string grassFragMsl = MslTranslator.Translate(
            SpirvPatch.RemapBindings(SpirvPatch.MoveDefaultBlock(grass.FragmentSpirv, 1), 0, 0, MetalShaderLayout.SetStride,
                MetalShaderLayout.LegacyFragmentBase),
            "fragment_main", ExecutionModel.Fragment);
        Assert.False(MetalShaderLayout.NeedsStrictMath(grass.FragmentSpirv, grassFragMsl));
    }

    [Fact]
    public void LegacyFragmentRemapShiftsSet0BackToZeroAndPreservesSet1()
    {
        const string vertexGlsl = """
            #version 330 core
            uniform sampler2D uVertTex;
            uniform vec4 uVertParam;
            out vec2 vUv;
            void main()
            {
                vUv = uVertParam.xy;
                gl_Position = texture(uVertTex, vUv);
            }
            """;
        const string fragmentGlsl = """
            #version 330 core
            uniform sampler2D uFragTex0;
            uniform sampler2D uFragTex1;
            uniform vec4 uFragTint;
            in vec2 vUv;
            out vec4 fragColour;
            void main()
            {
                fragColour = texture(uFragTex0, vUv) * texture(uFragTex1, vUv) * uFragTint;
            }
            """;

        var compiled = Compiler.Compile(vertexGlsl, fragmentGlsl);

        // Reflection keeps vertex (0..) and fragment (32..) set-0 bindings disjoint for LegacyProgram.
        Assert.All(compiled.Vertex.Samplers, s => Assert.True(s.Binding < MetalShaderLayout.LegacyFragmentBase));
        Assert.All(compiled.Fragment.Samplers, s => Assert.True(s.Binding >= MetalShaderLayout.LegacyFragmentBase));

        byte[] remapped = SpirvPatch.RemapBindings(SpirvPatch.MoveDefaultBlock(compiled.FragmentSpirv, 1), 0, 0,
            MetalShaderLayout.SetStride, MetalShaderLayout.LegacyFragmentBase);
        var reflection = SpirvReflection.Parse(remapped);

        // Set-0 fragment samplers shift back to 0-based indices; set-1 default block stays at SetStride * 1 + 1 (9).
        Assert.Equal([0, 1], reflection.Samplers.Select(static s => s.Binding).Order().ToArray());
        var defaultBlock = Assert.Single(reflection.Blocks);
        Assert.Equal(1, defaultBlock.Set);
        Assert.Equal((int)(MetalShaderLayout.SetStride + 1), defaultBlock.Binding);

        string msl = MslTranslator.Translate(remapped, "fragment_main", ExecutionModel.Fragment);
        Assert.Contains("[[texture(0)]]", msl, StringComparison.Ordinal);
        Assert.Contains("[[texture(1)]]", msl, StringComparison.Ordinal);
        Assert.Contains("[[buffer(9)]]", msl, StringComparison.Ordinal);
    }

#if MEITOU_METAL
    [Fact]
    public void TexelBytesMatchesMetalPixelFormats()
    {
        Assert.Equal(8, MetalConventions.TexelBytes(InternalFormat.Rgba16));
        Assert.Equal(8, MetalConventions.TexelBytes(InternalFormat.Rgba16Ui));
        Assert.Equal(4, MetalConventions.TexelBytes(InternalFormat.Rg16));
        Assert.Equal(4, MetalConventions.TexelBytes(InternalFormat.Rg16F));
        Assert.Equal(4, MetalConventions.TexelBytes(InternalFormat.Rgba8Ui));
        Assert.Equal(8, MetalConventions.TexelBytes(InternalFormat.Rgba16F));
        Assert.Equal(16, MetalConventions.TexelBytes(InternalFormat.Rgba32F));
        Assert.Equal(8, MetalConventions.TexelBytes(InternalFormat.CompressedRgbaS3TcDxt1Ext));
        Assert.Equal(16, MetalConventions.TexelBytes(InternalFormat.CompressedRgbaS3TcDxt3Ext));
        Assert.Equal(16, MetalConventions.TexelBytes(InternalFormat.CompressedRgbaS3TcDxt5Ext));
        Assert.Equal(8, MetalConventions.TexelBytes(InternalFormat.CompressedRedRgtc1));
        Assert.Equal(16, MetalConventions.TexelBytes(InternalFormat.CompressedRgRgtc2));
        Assert.Equal(16, MetalConventions.TexelBytes(InternalFormat.CompressedRgbaBptcUnorm));

        // Every colour/data format mapped by MetalConventions.Pixel must have a power-of-two texel/block size within StagingAlign.
        foreach (var format in Enum.GetValues<InternalFormat>())
        {
            if (format == InternalFormat.None || MetalConventions.IsDepthFormat(format)) continue;

            try
            {
                _ = MetalConventions.Pixel(format);
            }
            catch (NotSupportedException)
            {
                continue;
            }

            int bytes = MetalConventions.TexelBytes(format);
            Assert.True(bytes > 0 && (bytes & (bytes - 1)) == 0, $"{format} texel size {bytes} must be a power of two");
            Assert.True((ulong)bytes <= MetalUploads.MetalUploadBatch.StagingAlign,
                $"{format} texel size {bytes} exceeds staging alignment {MetalUploads.MetalUploadBatch.StagingAlign}");
        }
    }

    [Fact]
    public void UploadBatchStagingAlignSatisfiesAllMetalBlockSizes()
    {
        Assert.Equal(16ul, MetalUploads.MetalUploadBatch.StagingAlign);

        // Mixed buffer, R8/R16, BC1 (8 B), and BC3/BC7/RGBA32F (16 B) writes, including the 8-mod-16 offset (3670056) that failed validation.
        ulong[] sizes = [1, 3, 4, 8, 12, 16, 24, 3670056, 8, 16, 64, 100];
        ulong used = 0;

        foreach (ulong size in sizes)
        {
            ulong offset = MetalUploads.MetalUploadBatch.AlignOffset(used);
            Assert.Equal(0ul, offset % 16ul);
            Assert.True(offset >= used && offset < used + 16ul);
            used = offset + size;
        }
    }
#endif
}
