using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Shaders;
using Meitou.Game.Rendering.Metal;
using Silk.NET.SPIRV;
#if MEITOU_METAL
using SharpMetal.Metal;
using SharpMetal.ObjectiveCCore;
#endif

namespace Meitou.Tests.Metal;

/// <summary>
/// Regression tests for the Metal GPU grass port (<see cref="FoliageGrassGpu"/> and <see cref="FoliageGrassShaders"/>): cross-platform MSL
/// translation and <c>firstVertex</c> bit-packing shader checks, plus a live Metal compute dispatch/readback test under <c>MEITOU_METAL</c>.
/// </summary>
public class MetalFoliageGrassGpuTests
{
    /// <summary>
    /// Compiler matching Metal's Reversed-Z and optional 16-bit <c>HALF</c> options without disk or memory caching.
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
    /// Verifies that Metal GPU grass shaders keep <c>firstVertex</c> bit-packing constants intact, omit <c>gl_DrawID</c> and GLSL 460 while
    /// preserving the Vulkan <c>gl_DrawID</c> path, and translate cleanly to MSL (colour, motion, and <see cref="FoliageGrassShaders.OrderComputeMetal"/>).
    /// </summary>
    [Fact]
    public void MetalGrassShaders_AvoidGlDrawIdAndTranslateToMslCleanly()
    {
        Assert.Equal(4, FoliageGrassShaders.RowShift);
        Assert.Equal(2047, FoliageGrassShaders.MetalRowMask);
        Assert.Equal(15, FoliageGrassShaders.MetalDrawShift);
        Assert.Equal(2048, FoliageGrassShaders.MetalMaxPatches);
        Assert.Equal(1 << 17, FoliageGrassShaders.MetalMaxDraws);

        string metalVertex = FoliageGrassShaders.GrassVertexGpu(drawId: false);
        string metalMotionVertex = FoliageGrassShaders.GrassMotionVertexGpu(drawId: false);
        AssertMetalVertexSource(metalVertex);
        AssertMetalVertexSource(metalMotionVertex);

        string vulkanVertex = FoliageGrassShaders.GrassVertexGpu(drawId: true);
        string vulkanMotionVertex = FoliageGrassShaders.GrassMotionVertexGpu(drawId: true);
        AssertVulkanVertexSource(vulkanVertex);
        AssertVulkanVertexSource(vulkanMotionVertex);

        AssertGraphicsPairTranslates(metalVertex, FoliageGrassShaders.GrassFragmentGpu(LightingMode.Full));
        AssertGraphicsPairTranslates(metalMotionVertex, FoliageGrassShaders.GrassMotionFragmentGpu());

        var order = MetalShaderLayout.TranslateCompute(MetalCompiler, FoliageGrassShaders.OrderComputeMetal, null, false);
        Assert.False(string.IsNullOrWhiteSpace(order.Msl));
        Assert.DoesNotContain("gl_DrawID", order.Msl, StringComparison.Ordinal);
    }

    /// <summary>
    /// Asserts that a Metal grass vertex shader stays on GLSL 450, uses <c>GRASS_DRAW</c>, and does not reference <c>gl_DrawID</c>.
    /// </summary>
    static void AssertMetalVertexSource(string glsl)
    {
        Assert.Contains("#version 450", glsl, StringComparison.Ordinal);
        Assert.Contains("GRASS_DRAW", glsl, StringComparison.Ordinal);
        Assert.DoesNotContain("#version 460", glsl, StringComparison.Ordinal);
        Assert.DoesNotContain("gl_DrawID", glsl, StringComparison.Ordinal);
    }

    /// <summary>
    /// Asserts that a Vulkan grass vertex shader preserves GLSL 460 and <c>gl_DrawID</c>.
    /// </summary>
    static void AssertVulkanVertexSource(string glsl)
    {
        Assert.Contains("#version 460", glsl, StringComparison.Ordinal);
        Assert.Contains("gl_DrawID", glsl, StringComparison.Ordinal);
    }

    /// <summary>
    /// Compiles and translates a native bindless Metal grass vertex/fragment pair to MSL, verifying both stages produce non-empty MSL without
    /// <c>gl_DrawID</c>.
    /// </summary>
    static void AssertGraphicsPairTranslates(string vertexGlsl, string fragmentGlsl)
    {
        var (vs, fs) = InterfaceLocations.Apply(vertexGlsl, fragmentGlsl);
        vs = MetalShaderLayout.RewriteBindless(vs);
        fs = MetalShaderLayout.RewriteBindless(fs);

        byte[] vertSpirv = SpirvPatch.RemapBindings(MetalCompiler.CompileNative(vs, fragment: false), 0, 0, MetalShaderLayout.SetStride);
        vertSpirv = SpirvPatch.BindlessFetchImages(vertSpirv, NativeShaders.BindlessSet, MetalShaderLayout.TableTotal);
        string vertMsl = MslTranslator.Translate(vertSpirv, "vertex_main", ExecutionModel.Vertex,
            argumentBufferSet: NativeShaders.BindlessSet);

        byte[] fragSpirv = SpirvPatch.RemapBindings(MetalCompiler.CompileNative(fs, fragment: true), 0, 0, MetalShaderLayout.SetStride);
        fragSpirv = SpirvPatch.BindlessFetchImages(fragSpirv, NativeShaders.BindlessSet, MetalShaderLayout.TableTotal);
        string fragMsl = MslTranslator.Translate(fragSpirv, "fragment_main", ExecutionModel.Fragment,
            argumentBufferSet: NativeShaders.BindlessSet);

        Assert.Contains("vertex_main", vertMsl, StringComparison.Ordinal);
        Assert.Contains("fragment_main", fragMsl, StringComparison.Ordinal);
        Assert.DoesNotContain("gl_DrawID", vertMsl, StringComparison.Ordinal);
        Assert.DoesNotContain("gl_DrawID", fragMsl, StringComparison.Ordinal);
    }

#if MEITOU_METAL
#pragma warning disable CA1416
    /// <summary>
    /// Live Metal compute test: uploads 4 grass slots on the first frame, dispatches <see cref="FoliageGrassGpu"/> with a capped indirect list,
    /// and verifies nearest-first ordering, <c>firstVertex</c> bit-packing, culled slots, first-frame <c>Initialise</c> upload ordering, and
    /// zeroed unused indirect tail slots.
    /// </summary>
    [Fact, Slow]
    public void MetalGrassGpu_OrdersNearestFirstPacksFirstVertexAndZeroesIndirectTail()
    {
        ObjectiveC.LinkMetal();
        var device = MTLDevice.CreateSystemDefaultDevice();
        Assert.SkipWhen(device.NativePtr == IntPtr.Zero, "No Metal GPU device available on this host.");

        var queue = device.NewCommandQueue();
        using var ctx = new MetalContext(device, queue, MTLPixelFormat.BGRA8Unorm);
        Assert.SkipWhen(!FoliageGrassGpu.Supported(ctx), "Metal GPU grass is disabled via environment.");

        using var store = new FoliageGrassGpu(ctx, arenaBytes: 1 << 20, slotCapacity: 64);

        const int maxDrawsCap = 5;
        uint b0, b1;
        GrassResult result;
        IGpuReadback? readback = null;

        ctx.BeginHeadlessFrame();
        try
        {
            b0 = FoliageGrassGpu.FirstBlade(store.AllocateBlades(30));
            b1 = FoliageGrassGpu.FirstBlade(store.AllocateBlades(20));
            uint b2 = FoliageGrassGpu.FirstBlade(store.AllocateBlades(40));
            uint b3 = FoliageGrassGpu.FirstBlade(store.AllocateBlades(25));

            WriteConstantSlot(store, x0: 200f, z0: 0f, firstBlade: b0, count: 30, localPatch: 1, tie: 1);
            WriteConstantSlot(store, x0: 40f, z0: 0f, firstBlade: b1, count: 20, localPatch: 0, tie: 2);
            WriteConstantSlot(store, x0: 2500f, z0: 0f, firstBlade: b2, count: 40, localPatch: 0, tie: 3);
            WriteConstantSlot(store, x0: -300f, z0: 0f, firstBlade: b3, count: 25, localPatch: 1, tie: 4);

            // Fifth allocated slot stays unwritten so SlotHigh reaches 5 and verifies Initialise() zeroed unwritten slots without wiping slots 0..3.
            Assert.True(store.AllocateSlot() >= 0);

            GrassZoneRow[] zones = [new GrassZoneRow { PatchBase = 0, PatchCount = 2 }];
            GrassPatchRow[] patches =
            [
                new GrassPatchRow
                {
                    Size = new Vector4(1f, 2f, 1f, 2f), Range = 1000f, Dense = 1000f,
                    Flags = FoliageGrassShaders.FlagActive, VertexCount = 6u,
                },
                new GrassPatchRow
                {
                    Size = new Vector4(1f, 2f, 1f, 2f), Range = 1000f, Dense = 1000f,
                    Flags = FoliageGrassShaders.FlagCross | FoliageGrassShaders.FlagActive, VertexCount = 12u,
                },
            ];

            var tables = store.Prepare(zones, patches);
            var (prefixIndex, fraction) = FoliageGrassGpu.DensityStep(1f);
            Vector4[] planes = [new Vector4(1f, 0f, 0f, 0f)];

            result = store.Dispatch(planes, Vector2.Zero, pageSize: 64f, prefixIndex, fraction, in tables, 0f, default, 0f, 0f, 0f, maxDrawsCap);
            Assert.False(result.IsEmpty);
            Assert.Equal(maxDrawsCap, result.MaxDraws);

            readback = ctx.CreateReadback(FoliageGrassGpu.ReadbackBytes(in result), "grass test readback");
            store.CopyForReadback(in result, readback);
        }
        finally
        {
            ctx.EndHeadlessFrame();
        }

        Assert.NotNull(readback);
        using (readback)
        {
            var words = MemoryMarshal.Cast<byte, uint>(readback.Read(0, FoliageGrassGpu.ReadbackBytes(in result)));

            Assert.Equal(2u, words[0]);
            Assert.Equal(50u, words[1]);

            // Rank 0: nearer slot (X0 = 40, patch 0, 6 vertices, 20 blades).
            Assert.Equal(6u, words[4]);
            Assert.Equal(20u, words[5]);
            Assert.Equal((0u << FoliageGrassShaders.MetalDrawShift) | (0u << FoliageGrassShaders.RowShift), words[6]);
            Assert.Equal(b1, words[7]);

            // Rank 1: farther slot (X0 = 200, patch 1, 12 vertices, 30 blades).
            Assert.Equal(12u, words[8]);
            Assert.Equal(30u, words[9]);
            Assert.Equal((1u << FoliageGrassShaders.MetalDrawShift) | (1u << FoliageGrassShaders.RowShift), words[10]);
            Assert.Equal(b0, words[11]);

            // Unused indirect tail slots [2..maxDrawsCap) must be completely zeroed.
            for (int slot = 2; slot < result.MaxDraws; slot++)
            {
                int offset = 4 + slot * 4;
                Assert.Equal(0u, words[offset]);
                Assert.Equal(0u, words[offset + 1]);
                Assert.Equal(0u, words[offset + 2]);
                Assert.Equal(0u, words[offset + 3]);
            }
        }
    }

    /// <summary>
    /// Allocates and uploads one grass slot with constant full-density prefix checkpoints across all <see cref="FoliageGrassGpu.PrefixStride"/> steps.
    /// </summary>
    static void WriteConstantSlot(FoliageGrassGpu store, float x0, float z0, uint firstBlade, int count, uint localPatch, uint tie)
    {
        int slot = store.AllocateSlot();
        Assert.True(slot >= 0);

        int[] prefix = new int[FoliageGrassGpu.PrefixStride];
        Array.Fill(prefix, count);

        var record = new GrassSlot
        {
            X0 = x0, Z0 = z0, YMin = 0f, YMax = 10f, FirstBlade = firstBlade,
            Count = (uint)count, Zone = 0u, Local = localPatch, Tie = tie, Born = 0f,
        };
        store.WriteSlot(slot, in record, prefix);
    }
#pragma warning restore CA1416
#endif
}
