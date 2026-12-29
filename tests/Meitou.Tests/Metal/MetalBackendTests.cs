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

    /// <summary>
    /// <see cref="MetalShaderLayout.TableCapacity"/> reserves 8192 slots for <see cref="BindlessKind.Texture2D"/> and keeps every bindless kind's
    /// texture and sampler argument-buffer ids consistent with the prefix sum.
    /// </summary>
    [Fact]
    public void BindlessTableCapacityMatchesMetal8192Layout()
    {
        Assert.Equal(8192u, MetalShaderLayout.TableCapacity[0]);
        Assert.Equal(8192u, MetalShaderLayout.TableCapacity[(int)BindlessKind.Texture2D]);
        Assert.Equal(0u, MetalShaderLayout.TableTextureId((int)BindlessKind.Texture2D));
        Assert.Equal(8192u, MetalShaderLayout.TableTextureId((int)BindlessKind.Texture2DArray));

        for (int k = 0; k < MetalShaderLayout.TableCapacity.Length; k++)
        {
            Assert.Equal((k, false), MetalShaderLayout.TableKindOf(MetalShaderLayout.TableTextureBinding(k)));
            Assert.Equal((k, true), MetalShaderLayout.TableKindOf(MetalShaderLayout.TableSamplerBinding(k)));
        }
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

    /// <summary>
    /// <see cref="MetalTableLayout"/> implements value equality so shaders with identical bindless argument-buffer structs share one dictionary key
    /// per frame slot, while stages with distinct layouts remain distinct and empty MSL matches <see cref="MetalTableLayout.Empty"/>.
    /// </summary>
    [Fact]
    public void MetalTableLayoutValueEqualityDeduplicatesIdenticalStages()
    {
        uint tex2DId = MetalShaderLayout.TableTextureBinding((int)BindlessKind.Texture2D);
        uint smp2DId = MetalShaderLayout.TableSamplerBinding((int)BindlessKind.Texture2D);
        uint texArrId = MetalShaderLayout.TableTextureBinding((int)BindlessKind.Texture2DArray);
        uint cap2D = MetalShaderLayout.TableCapacity[(int)BindlessKind.Texture2D];
        uint capArr = MetalShaderLayout.TableCapacity[(int)BindlessKind.Texture2DArray];

        var emptyParsed = MetalTableLayout.Parse("fragment void fragment_main() {}");
        Assert.True(emptyParsed.IsEmpty);
        Assert.Equal(0, emptyParsed.Entries);
        Assert.Equal(MetalTableLayout.Empty, emptyParsed);
        Assert.Equal(MetalTableLayout.Empty.GetHashCode(), emptyParsed.GetHashCode());

        string stageA = $$"""
            struct spvDescriptorSetBuffer2
            {
                array<texture2d<float>, {{cap2D}}> texA [[id({{tex2DId}})]];
                array<sampler, {{cap2D}}> smpA [[id({{smp2DId}})]];
            };
            fragment void shader_a(constant spvDescriptorSetBuffer2& set2 [[buffer({{MslTranslator.TableBinding}})]]) {}
            """;
        string stageB = $$"""
            struct spvDescriptorSetBuffer0
            {
                texture2d<float> other [[id(0)]];
            };
            struct spvDescriptorSetBuffer2
            {
                array<texture2d<float>, {{cap2D}}> texB [[id({{tex2DId}})]];
                array<sampler, {{cap2D}}> smpB [[id({{smp2DId}})]];
            };
            fragment void shader_b(constant spvDescriptorSetBuffer2& tbl [[buffer({{MslTranslator.TableBinding}})]]) {}
            """;
        string stageDifferent = $$"""
            struct spvDescriptorSetBuffer2
            {
                array<texture2d<float>, {{cap2D}}> texC [[id({{tex2DId}})]];
                array<texture2d_array<float>, {{capArr}}> arrC [[id({{texArrId}})]];
                array<sampler, {{cap2D}}> smpC [[id({{smp2DId}})]];
            };
            fragment void shader_c(constant spvDescriptorSetBuffer2& tbl [[buffer({{MslTranslator.TableBinding}})]]) {}
            """;

        var layoutA = MetalTableLayout.Parse(stageA);
        var layoutB = MetalTableLayout.Parse(stageB);
        var layoutDifferent = MetalTableLayout.Parse(stageDifferent);

        Assert.Equal((int)(cap2D * 2), layoutA.Entries);
        Assert.Equal(0, layoutA.TextureAt((int)BindlessKind.Texture2D));
        Assert.Equal((int)cap2D, layoutA.SamplerAt((int)BindlessKind.Texture2D));

        Assert.True(layoutA.Equals(layoutB));
        Assert.True(layoutA.Equals((object)layoutB));
        Assert.Equal(layoutA.GetHashCode(), layoutB.GetHashCode());
        Assert.False(layoutA.Equals(layoutDifferent));
        Assert.False(layoutA.Equals(MetalTableLayout.Empty));

        var slots = new Dictionary<(MetalTableLayout Layout, int Slot), string>
        {
            [(layoutA, 0)] = "shared-buffer",
        };
        Assert.True(slots.TryGetValue((layoutB, 0), out string? found));
        Assert.Equal("shared-buffer", found);
        Assert.False(slots.ContainsKey((layoutDifferent, 0)));
    }
#endif
}
