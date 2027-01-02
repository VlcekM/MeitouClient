using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Shaders;
using Meitou.Game.Rendering.Metal;
using Meitou.Tests.Rendering;
using Silk.NET.SPIRV;
#if MEITOU_METAL
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Impostors;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Terrain;
using SharpMetal.Foundation;
using SharpMetal.Metal;
using SharpMetal.ObjectiveCCore;
#endif

namespace Meitou.Tests.Metal;

/// <summary>
/// Regression tests for <see cref="MetalLodBiasPatch"/> and <see cref="MslTranslator"/> discrete <c>[[buffer(29)]]</c> bindless LOD bias wiring.
/// Cross-platform SPIR-V/MSL tests run on every OS; Metal library compilation runs under <c>MEITOU_METAL</c>.
/// </summary>
[Collection(LookExtrasRegistryCollection.Name)]
public class MetalLodBiasPatchTests
{
    /// <summary>
    /// Native shader compiler matching Metal's half-precision options without disk caching.
    /// </summary>
    static readonly GlslProgramCompiler Compiler = new(new ShaderCompileOptions
    {
        UseDiskCache = false,
        UseMemoryCache = false,
        HalfPrecision = RelaxedToHalf.Available,
    });

    /// <summary>
    /// Compiles GLSL through Metal's bindless sizing, binding remap and image/sampler split.
    /// </summary>
    static byte[] CompileBindless(string glsl, bool fragment)
    {
        string sized = MetalShaderLayout.RewriteBindless(glsl);
        byte[] spv = Compiler.CompileNative(sized, fragment);
        uint blockBase = fragment ? 0u : MetalShaderLayout.VertexBlockBase;
        byte[] remapped = SpirvPatch.RemapBindings(spv, blockBase, 0, MetalShaderLayout.SetStride);
        return SpirvPatch.BindlessFetchImages(remapped, NativeShaders.BindlessSet, MetalShaderLayout.TableTotal);
    }

    /// <summary>
    /// Verifies <see cref="MslTranslator.Translate"/> on a bindless fragment shader emits <c>[[buffer(29)]]</c>, <c>bias(...)</c> on
    /// <c>texture()</c>, additive bias on <c>texture(..., existingBias)</c>, and scaled <c>gradient2d(...)</c> on <c>textureGrad()</c>, while
    /// leaving <c>textureLod()</c>, <c>texelFetch()</c>, shadows, cubes, and vertex/compute stages untouched.
    /// </summary>
    [Fact]
    public void PatchesImplicitAdditiveAndGradBindlessFragmentSamplesOnly()
    {
        string fragmentGlsl = "#version 450\n"
            + BindlessTable.Declarations(NativeShaders.BindlessSet)
            + """
            layout(push_constant) uniform Push
            {
                uint texA;
                uint texArr;
                uint shadowArr;
                uint cubeTex;
                float hairBias;
            } pc;
            layout(location = 0) in vec2 vUv;
            layout(location = 0) out vec4 fragColour;
            void main()
            {
                vec2 dx = dFdx(vUv);
                vec2 dy = dFdy(vUv);
                vec4 a = texture(textures2D[pc.texA], vUv);
                vec4 hair = texture(textures2D[pc.texA], vUv, pc.hairBias);
                vec4 grad = textureGrad(textures2DArray[pc.texArr], vec3(vUv, 1.0), dx, dy);
                vec4 explicitLod = textureLod(textures2D[pc.texA], vUv, 2.0);
                vec4 fetched = texelFetch(textures2D[pc.texA], ivec2(gl_FragCoord.xy), 0);
                float shadow = texture(shadowArrays[pc.shadowArr], vec4(vUv, 0.0, 0.5));
                vec4 env = texture(texturesCube[pc.cubeTex], vec3(vUv, 1.0));
                fragColour = a + hair + grad + explicitLod + fetched + vec4(shadow) + env;
            }
            """;

        byte[] fragSpv = CompileBindless(fragmentGlsl, fragment: true);
        string fragMsl = MslTranslator.Translate(fragSpv, "fragment_main", ExecutionModel.Fragment,
            argumentBufferSet: NativeShaders.BindlessSet);

        Assert.Contains($"[[buffer({MslTranslator.LodBiasBinding})]]", fragMsl, StringComparison.Ordinal);
        Assert.Contains("bias(", fragMsl, StringComparison.Ordinal);
        Assert.Contains("pc.hairBias +", fragMsl, StringComparison.Ordinal);
        Assert.Contains("gradient2d(", fragMsl, StringComparison.Ordinal);
        Assert.Contains("level(2.0)", fragMsl, StringComparison.Ordinal);
        Assert.Contains(".read(", fragMsl, StringComparison.Ordinal);
        Assert.Contains(".sample_compare(", fragMsl, StringComparison.Ordinal);

        // Cube map sample must stay unbiased (no bias(...) on cube sample line).
        string[] cubeLines = [.. fragMsl.Split('\n').Where(static l => l.Contains("texturesCube[", StringComparison.Ordinal))];
        Assert.NotEmpty(cubeLines);
        Assert.All(cubeLines, static l => Assert.DoesNotContain("bias(", l, StringComparison.Ordinal));

        // Vertex and compute stages never receive fragment LOD bias.
        string vertexGlsl = "#version 450\n"
            + BindlessTable.Declarations(NativeShaders.BindlessSet)
            + """
            layout(push_constant) uniform Push { uint texA; } pc;
            void main()
            {
                float h = textureLod(textures2D[pc.texA], vec2(0.5), 0.0).r;
                gl_Position = vec4(0.0, h, 0.0, 1.0);
            }
            """;
        byte[] vertSpv = CompileBindless(vertexGlsl, fragment: false);
        string vertMsl = MslTranslator.Translate(vertSpv, "vertex_main", ExecutionModel.Vertex,
            argumentBufferSet: NativeShaders.BindlessSet);
        Assert.DoesNotContain($"[[buffer({MslTranslator.LodBiasBinding})]]", vertMsl, StringComparison.Ordinal);

        string computeGlsl = "#version 450\n"
            + "layout(local_size_x = 1) in;\n"
            + BindlessTable.Declarations(NativeShaders.BindlessSet)
            + """
            layout(std430, set = 0, binding = 0) buffer Out { float v[]; } dst;
            layout(push_constant) uniform Push { uint texA; } pc;
            void main()
            {
                dst.v[0] = textureLod(textures2D[pc.texA], vec2(0.5), 0.0).r;
            }
            """;
        var compute = MetalShaderLayout.TranslateCompute(Compiler, computeGlsl, discreteSet: 0, bindless: true);
        Assert.DoesNotContain($"[[buffer({MslTranslator.LodBiasBinding})]]", compute.Msl, StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies a bindless fragment shader with no eligible implicit/gradient 2D samples (only <c>texelFetch</c> and <c>textureLod</c>)
    /// returns <c>Patched = false</c> and emits no <c>[[buffer(29)]]</c>.
    /// </summary>
    [Fact]
    public void LeavesFragmentWithoutEligibleBindlessSamplesUnpatched()
    {
        string fragmentGlsl = "#version 450\n"
            + BindlessTable.Declarations(NativeShaders.BindlessSet)
            + """
            layout(push_constant) uniform Push { uint texA; } pc;
            layout(location = 0) out vec4 fragColour;
            void main()
            {
                vec4 a = texelFetch(textures2D[pc.texA], ivec2(gl_FragCoord.xy), 0);
                vec4 b = textureLod(textures2D[pc.texA], vec2(0.5), 0.0);
                fragColour = a + b;
            }
            """;

        byte[] spv = CompileBindless(fragmentGlsl, fragment: true);
        var (_, patched) = MetalLodBiasPatch.Apply(spv, MslTranslator.LodBiasSet, MslTranslator.LodBiasBinding);
        Assert.False(patched);

        string msl = MslTranslator.Translate(spv, "fragment_main", ExecutionModel.Fragment,
            argumentBufferSet: NativeShaders.BindlessSet);
        Assert.DoesNotContain($"[[buffer({MslTranslator.LodBiasBinding})]]", msl, StringComparison.Ordinal);
    }

#if MEITOU_METAL
    /// <summary>
    /// Verifies patched real world fragment shaders (<see cref="BuildingLodShaders"/>, <see cref="CharacterShaders"/> including
    /// <c>hairTex</c>, <see cref="TerrainShaders"/>, and <see cref="ImpostorShaders"/>) compile cleanly via <c>MTLDevice.NewLibrary</c>.
    /// </summary>
    [Fact]
    [Slow]
    public void PatchedWorldFragmentShadersCompileOnMetalDevice()
    {
        ObjectiveC.LinkMetal();
        var device = MTLDevice.CreateSystemDefaultDevice();
        Assert.SkipWhen(device.NativePtr == IntPtr.Zero, "No Metal GPU device available.");

        const LightingMode highMeitou = LightingMode.NoProbes | LightingMode.MeitouShadows;
        var cases = new (string Name, string Glsl, bool ExpectBias, bool ExpectGrad)[]
        {
            ("objects", BuildingLodShaders.FragmentNative(solid: false, lighting: highMeitou, feedback: false, groundBlend: false),
                ExpectBias: true, ExpectGrad: false),
            ("characters", CharacterShaders.Fragment(lateDepth: false, worldOnly: true),
                ExpectBias: true, ExpectGrad: false),
            ("terrain", TerrainShaders.ResolveFragmentNative(march: true, normalMaps: null, reliefQuality: 2, trails: true,
                part: TerrainShaders.ResolvePart.Whole, simple: false, lighting: highMeitou, reliefRead: true, rowsDown: true,
                feedback: false, puddles: false),
                ExpectBias: false, ExpectGrad: true),
            ("impostors", ImpostorShaders.FragmentNative(highMeitou),
                ExpectBias: false, ExpectGrad: true),
            ("impostor bake", ImpostorShaders.BakeFragmentNative(),
                ExpectBias: true, ExpectGrad: false),
        };

        foreach (var (name, glsl, expectBias, expectGrad) in cases)
        {
            byte[] spv = CompileBindless(glsl, fragment: true);
            string msl = MslTranslator.Translate(spv, "fragment_main", ExecutionModel.Fragment,
                argumentBufferSet: NativeShaders.BindlessSet);

            Assert.Contains($"[[buffer({MslTranslator.LodBiasBinding})]]", msl, StringComparison.Ordinal);
            if (expectBias) Assert.Contains("bias(", msl, StringComparison.Ordinal);
            if (expectGrad) Assert.Contains("gradient2d(", msl, StringComparison.Ordinal);

            NSError error = default;
            var library = device.NewLibrary((NSString)msl, new MTLCompileOptions(), ref error);
            Assert.True(error.NativePtr == IntPtr.Zero && library.NativePtr != IntPtr.Zero,
                $"{name} failed Metal compilation: {(error.NativePtr != IntPtr.Zero ? error.LocalizedDescription : "null library")}");
            library.Dispose();
        }
    }
#endif
}
