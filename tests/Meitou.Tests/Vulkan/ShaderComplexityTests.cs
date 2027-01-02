using System.Runtime.InteropServices;
using Meitou.Tests.Rendering;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gi;
using Meitou.Game.Rendering.Gpu.Shaders;
using Meitou.Game.Rendering.Impostors;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Terrain;
using Meitou.Game.Rendering.Water;

namespace Meitou.Tests.Vulkan;

/// <summary>
/// Compiles the hot world fragment shaders to SPIR-V (no GPU required) and checks two invariants:
/// 1) every compile-time specialization (<c>LIGHTING_NO_PROBES</c>, <c>CHAR_WORLD_ONLY</c>, <c>TERRAIN_NO_PUDDLES</c>, water feature defines)
///    actually shrinks the SPIR-V instruction and texture-sample counts compared to the unspecialized uber-shader;
/// 2) the active High-tier fragment shaders stay within explicit SPIR-V instruction and texture-sample ceilings so uber-shader bloat is caught
///    when added rather than discovered later as register spills on Metal.
/// </summary>
[Collection(LookExtrasRegistryCollection.Name)]
public class ShaderComplexityTests(ITestOutputHelper output)
{
    /// <summary>
    /// Compiler with disk cache disabled and Vulkan-style options (matches how native world fragment shaders compile).
    /// </summary>
    static readonly GlslProgramCompiler Compiler = new(new ShaderCompileOptions { UseDiskCache = false, UseMemoryCache = false });

    /// <summary>
    /// SPIR-V opcodes for entry points, function boundaries, calls and image sample/fetch/gather/read operations.
    /// </summary>
    const ushort OpEntryPoint = 15, OpFunction = 54, OpFunctionEnd = 56, OpFunctionCall = 57, OpImageSampleFirst = 87, OpImageReadLast = 98;

    /// <summary>
    /// Measured SPIR-V size reachable from the fragment entry point: instructions, texture/image reads, and live helper function count.
    /// </summary>
    readonly record struct SpirvStats(int Instructions, int TextureOps, int Functions);

    [Fact]
    public void Active_high_tier_world_shaders_stay_within_spirv_budgets()
    {
        bool wasNoProbes = LeanLighting.NoProbes;
        LeanLighting.NoProbes = false;
        try
        {
            const LightingMode highMeitou = LightingMode.NoProbes | LightingMode.MeitouShadows;
            const LightingMode highFaithful = LightingMode.NoProbes | LightingMode.FaithfulShadows;
            const LightingMode highFaithfulNoWet = highFaithful | LightingMode.NoWetWorld;

            // Ceilings sit ~5% above the current reachable SPIR-V sizes so uber-shader regressions fail immediately.
            var cases = new (string Name, string Glsl, int MaxInstructions, int MaxTextureOps)[]
            {
                ("water high",
                    WaterRenderer.MeitouSources(contact: true, shadows: false, pbr: true, clouds: true, optCaustics: true, scum: true,
                        refract: true, lean: true).Fragment,
                    MaxInstructions: 10700, MaxTextureOps: 69),
                ("water medium",
                    WaterRenderer.MeitouSources(contact: true, shadows: false, pbr: true, clouds: false, optCaustics: false, scum: true,
                        refract: true, lean: true).Fragment,
                    MaxInstructions: 9550, MaxTextureOps: 63),
                ("terrain resolve high dry",
                    TerrainShaders.ResolveFragmentNative(march: true, normalMaps: null, reliefQuality: 2, trails: true,
                        part: TerrainShaders.ResolvePart.Whole, simple: false, lighting: highMeitou, reliefRead: true, rowsDown: true,
                        feedback: false, puddles: false),
                    MaxInstructions: 15300, MaxTextureOps: 77),
                ("characters world high",
                    GiResolveShaders.WithAlbedo(
                        LeanLighting.Define(CharacterShaders.Fragment(lateDepth: false, worldOnly: true), highMeitou),
                        inShader: true),
                    MaxInstructions: 13300, MaxTextureOps: 43),
                ("characters visibility high",
                    GiResolveShaders.WithAlbedo(CharacterVisibilityShaders.ResolveFragment(highMeitou), inShader: true),
                    MaxInstructions: 20850, MaxTextureOps: 45),
                ("objects no-blend high meitou",
                    BuildingLodShaders.FragmentNative(solid: false, lighting: highMeitou, feedback: false, groundBlend: false),
                    MaxInstructions: 9800, MaxTextureOps: 52),
                ("objects no-blend faithful",
                    BuildingLodShaders.FragmentNative(solid: false, lighting: highFaithfulNoWet, feedback: false, groundBlend: false),
                    MaxInstructions: 7500, MaxTextureOps: 45),
                ("objects stage",
                    BuildingLodShaders.StageFragmentNative(),
                    MaxInstructions: 8000, MaxTextureOps: 45),
                ("foliage no-blend high meitou",
                    FoliageShaders.MeshFragmentNative(solid: false, feedback: false, groundBlend: false, lighting: highMeitou),
                    MaxInstructions: 8950, MaxTextureOps: 48),
                ("foliage no-blend faithful",
                    FoliageShaders.MeshFragmentNative(solid: false, feedback: false, groundBlend: false, lighting: highFaithfulNoWet),
                    MaxInstructions: 6750, MaxTextureOps: 42),
                ("impostors high meitou",
                    ImpostorShaders.FragmentNative(highMeitou),
                    MaxInstructions: 8000, MaxTextureOps: 42),
                ("impostors high faithful",
                    ImpostorShaders.FragmentNative(highFaithful),
                    MaxInstructions: 7000, MaxTextureOps: 37),
            };

            var violations = new List<string>();
            foreach (var (name, glsl, maxInstr, maxTex) in cases)
            {
                var stats = Measure(glsl);
                output.WriteLine($"{name,-32} | instr={stats.Instructions,5} (cap {maxInstr}) | tex={stats.TextureOps,3} (cap {maxTex}) | fns={stats.Functions}");
                if (stats.Instructions > maxInstr)
                    violations.Add($"{name}: SPIR-V instructions {stats.Instructions} exceeded cap {maxInstr} (check for uber-shader bloat)");
                if (stats.TextureOps > maxTex)
                    violations.Add($"{name}: SPIR-V texture ops {stats.TextureOps} exceeded cap {maxTex} (check for uber-shader bloat)");
            }

            Assert.True(violations.Count == 0, string.Join("\n", violations));
        }
        finally
        {
            LeanLighting.NoProbes = wasNoProbes;
        }
    }

    [Fact]
    public void Compile_time_specializations_shrink_spirv_compared_to_full_ubershaders()
    {
        bool wasNoProbes = LeanLighting.NoProbes;
        LeanLighting.NoProbes = false;
        try
        {
            const LightingMode highMeitou = LightingMode.NoProbes | LightingMode.MeitouShadows;
            const LightingMode highFaithful = LightingMode.NoProbes | LightingMode.FaithfulShadows;
            const LightingMode highFaithfulNoWet = highFaithful | LightingMode.NoWetWorld;

            AssertShrinks("water high vs shadowed+unspecialized",
                WaterRenderer.MeitouSources(contact: true, shadows: false, pbr: true, clouds: false, optCaustics: false, scum: false,
                    refract: true, lean: true).Fragment,
                WaterRenderer.MeitouSources(contact: true, shadows: true, pbr: true, clouds: true, optCaustics: true, scum: true,
                    refract: true, lean: false).Fragment);

            AssertShrinks("terrain resolve high dry vs full wet",
                TerrainShaders.ResolveFragmentNative(march: true, normalMaps: null, reliefQuality: 2, trails: true,
                    part: TerrainShaders.ResolvePart.Whole, simple: false, lighting: highMeitou, reliefRead: true, rowsDown: true,
                    feedback: false, puddles: false),
                TerrainShaders.ResolveFragmentNative(march: true, normalMaps: null, reliefQuality: 2, trails: true,
                    part: TerrainShaders.ResolvePart.Whole, simple: false, lighting: LightingMode.Full, reliefRead: true, rowsDown: true,
                    feedback: false, puddles: true));

            AssertShrinks("characters world high vs studio+full",
                GiResolveShaders.WithAlbedo(
                    LeanLighting.Define(CharacterShaders.Fragment(lateDepth: false, worldOnly: true), highMeitou),
                    inShader: true),
                GiResolveShaders.WithAlbedo(CharacterShaders.Fragment(lateDepth: false, worldOnly: false), inShader: true));

            AssertShrinks("characters visibility high vs full",
                GiResolveShaders.WithAlbedo(CharacterVisibilityShaders.ResolveFragment(highMeitou), inShader: true),
                GiResolveShaders.WithAlbedo(CharacterVisibilityShaders.ResolveFragment(LightingMode.Full), inShader: true));

            AssertShrinks("objects no-blend high vs full",
                BuildingLodShaders.FragmentNative(solid: false, lighting: highMeitou, feedback: false, groundBlend: false),
                BuildingLodShaders.FragmentNative(solid: false, lighting: LightingMode.Full, feedback: false, groundBlend: false));

            AssertShrinks("objects no-blend faithful vs high",
                BuildingLodShaders.FragmentNative(solid: false, lighting: highFaithfulNoWet, feedback: false, groundBlend: false),
                BuildingLodShaders.FragmentNative(solid: false, lighting: highMeitou, feedback: false, groundBlend: false));

            AssertShrinks("objects band high vs full",
                BuildingLodShaders.BandNative(highMeitou),
                BuildingLodShaders.BandNative(LightingMode.Full));

            AssertShrinks("foliage no-blend high vs full",
                FoliageShaders.MeshFragmentNative(solid: false, feedback: false, groundBlend: false, lighting: highMeitou),
                FoliageShaders.MeshFragmentNative(solid: false, feedback: false, groundBlend: false, lighting: LightingMode.Full));

            string foliageNoBlendResolved = FoliageShaders.MeshFragmentNative(solid: true, feedback: false, groundBlend: false,
                lighting: LightingMode.MeitouShadows, leafCard: false);
            Assert.DoesNotContain("#define GI_IN_SHADER", foliageNoBlendResolved);
            Assert.DoesNotContain("#define GI_NO_VISIBILITY", foliageNoBlendResolved);
            Assert.DoesNotContain("atmoReceiver = 2", foliageNoBlendResolved);
            Assert.Contains("#define NO_GROUND_BLEND", foliageNoBlendResolved);
            AssertShrinks("foliage resolved no-blend vs ground-blend",
                foliageNoBlendResolved,
                FoliageShaders.MeshFragmentNative(solid: true, feedback: false, groundBlend: true, lighting: LightingMode.MeitouShadows,
                    leafCard: false));

            AssertShrinks("foliage traced-sun vs meitou cascades",
                FoliageShaders.MeshFragmentNative(solid: true, feedback: false, groundBlend: false,
                    lighting: LightingMode.MeitouShadows | LightingMode.TracedSun, leafCard: false),
                foliageNoBlendResolved);

            AssertShrinks("foliage prepass leaf vs full prepass",
                FoliageShaders.MeshPrepassLeafNative(),
                FoliageShaders.MeshPrepassNative());

            // Compile-verify all four foliage vertex variants and confirm lean prepass/depth drop instructions vs full MeshVertex.
            var fullVs = MeasureStage(FoliageShaders.MeshVertexNative(), fragment: false);
            var prepassVs = MeasureStage(FoliageShaders.MeshPrepassVertexNative(lean: false), fragment: false);
            var prepassLeafVs = MeasureStage(FoliageShaders.MeshPrepassVertexNative(lean: true), fragment: false);
            var depthVs = MeasureStage(FoliageShaders.MeshDepthVertexNative(), fragment: false);
            Assert.True(prepassVs.Instructions < fullVs.Instructions, $"Expected prepass VS ({prepassVs.Instructions}) < full VS ({fullVs.Instructions})");
            Assert.True(prepassLeafVs.Instructions < prepassVs.Instructions, $"Expected lean prepass VS ({prepassLeafVs.Instructions}) < prepass VS ({prepassVs.Instructions})");
            Assert.True(depthVs.Instructions < fullVs.Instructions, $"Expected depth VS ({depthVs.Instructions}) < full VS ({fullVs.Instructions})");

            AssertShrinks("impostors faithful vs full",
                ImpostorShaders.FragmentNative(highFaithful),
                ImpostorShaders.FragmentNative(LightingMode.Full));
        }
        finally
        {
            LeanLighting.NoProbes = wasNoProbes;
        }
    }

    /// <summary>
    /// Asserts that <paramref name="specializedGlsl"/> compiles to strictly fewer SPIR-V instructions than <paramref name="fullGlsl"/>.
    /// </summary>
    void AssertShrinks(string label, string specializedGlsl, string fullGlsl)
    {
        var slim = Measure(specializedGlsl);
        var full = Measure(fullGlsl);
        output.WriteLine($"{label,-42} | instr {full.Instructions} -> {slim.Instructions} ({slim.Instructions - full.Instructions}) | tex {full.TextureOps} -> {slim.TextureOps}");
        Assert.True(slim.Instructions < full.Instructions,
            $"{label}: specialized ({slim.Instructions} instr) did not shrink vs full ({full.Instructions} instr)");
    }

    /// <summary>
    /// Compiles a native fragment GLSL stage to SPIR-V and sums instructions and texture operations across functions reachable from its entry point.
    /// </summary>
    static SpirvStats Measure(string fragmentGlsl) => MeasureStage(fragmentGlsl, fragment: true);

    /// <summary>
    /// Compiles a native GLSL stage to SPIR-V and sums instructions and texture operations across functions reachable from its entry point.
    /// </summary>
    static SpirvStats MeasureStage(string glsl, bool fragment)
    {
        byte[] spirv = Compiler.CompileNative(glsl, fragment);
        var words = MemoryMarshal.Cast<byte, uint>(spirv.AsSpan());
        uint entry = 0;
        var functions = new Dictionary<uint, (int Instructions, int TextureOps, List<uint> Callees)>();
        uint current = 0;
        int curInstr = 0, curTex = 0;
        List<uint>? curCallees = null;

        for (int i = 5; i < words.Length;)
        {
            int count = (int)(words[i] >> 16);
            if (count == 0) break;

            ushort op = (ushort)(words[i] & 0xFFFF);
            if (op == OpEntryPoint && count >= 3) entry = words[i + 2];
            else if (op == OpFunction && count >= 3)
            {
                current = words[i + 2];
                curInstr = 0;
                curTex = 0;
                curCallees = [];
            }
            else if (op == OpFunctionEnd && current != 0)
            {
                functions[current] = (curInstr, curTex, curCallees!);
                current = 0;
                curCallees = null;
            }
            else if (current != 0)
            {
                curInstr++;
                if (op is >= OpImageSampleFirst and <= OpImageReadLast) curTex++;
                else if (op == OpFunctionCall && count >= 4) curCallees!.Add(words[i + 3]);
            }

            i += count;
        }

        int instructions = 0, textureOps = 0;
        var visited = new HashSet<uint>();
        var queue = new Queue<uint>();
        if (entry != 0) queue.Enqueue(entry);
        while (queue.Count > 0)
        {
            uint fn = queue.Dequeue();
            if (!visited.Add(fn) || !functions.TryGetValue(fn, out var info)) continue;

            instructions += info.Instructions;
            textureOps += info.TextureOps;
            foreach (uint callee in info.Callees) queue.Enqueue(callee);
        }

        return new SpirvStats(instructions, textureOps, visited.Count);
    }
}
