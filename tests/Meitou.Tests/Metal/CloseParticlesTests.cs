using System.Numerics;
using Meitou.Data.Particles;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Shaders;
using Meitou.Game.Rendering.Metal;
using Meitou.Game.Rendering.Particles;
using Silk.NET.SPIRV;

namespace Meitou.Tests.Metal;

/// <summary>
/// Regression coverage for the close-range particle partition (<see cref="ParticleRenderer.FilterAndPartitionClose"/>) and the particle
/// shaders' Metal translation and fast-math compatibility. Runs on every platform.
/// </summary>
public class CloseParticlesTests
{
    /// <summary>
    /// Verifies that point billboards behind the close near plane (<c>min(0.5, nearPlane * 0.5)</c>) are dropped, those between the close near
    /// plane and <c>nearPlane</c> are partitioned to the front, and distant particles remain behind them across both axis-aligned and diagonal
    /// camera forward directions, as well as empty and all-dropped inputs.
    /// </summary>
    [Fact]
    public void FilterAndPartitionClose_PointBillboards_DropsBehindCloseNearAndPartitionsCloseSet()
    {
        Vector3[] forwards = [Vector3.UnitZ, Vector3.Normalize(new Vector3(1.0f, -0.5f, 2.0f))];

        foreach (var forward in forwards)
        {
            // Diagonal unit vectors can round 1 ULP under 1.0 in float dot products; test exact boundaries on UnitZ and 1e-3 inside on diagonal.
            float margin = forward == Vector3.UnitZ ? 0f : 1e-3f;

            // nearPlane = 2.0 -> closeNear = min(0.5, 1.0) = 0.5.
            ParticleInstance[] standard =
            [
                MakeParticle(forward * -1.0f, id: 1),
                MakeParticle(forward * 0.0f, id: 2),
                MakeParticle(forward * 0.49f, id: 3),
                MakeParticle(forward * (0.5f + margin), id: 4),
                MakeParticle(forward * 1.25f, id: 5),
                MakeParticle(forward * 1.99f, id: 6),
                MakeParticle(forward * (2.0f + margin), id: 7),
                MakeParticle(forward * 10.0f, id: 8),
            ];

            int kept = ParticleRenderer.FilterAndPartitionClose(standard, standard.Length, forward, nearPlane: 2.0f, pointBillboard: true,
                out int close);

            Assert.Equal(5, kept);
            Assert.Equal(3, close);
            AssertDepthsAndIds(standard.AsSpan(0, close), forward, minDepth: 0.5f, maxExclusiveDepth: 2.0f, expectedIds: [4, 5, 6]);
            AssertDepthsAndIds(standard.AsSpan(close, kept - close), forward, minDepth: 2.0f, maxExclusiveDepth: float.PositiveInfinity,
                expectedIds: [7, 8]);

            // nearPlane = 0.6 -> closeNear = min(0.5, 0.3) = 0.3.
            ParticleInstance[] smallNear =
            [
                MakeParticle(forward * 0.29f, id: 10),
                MakeParticle(forward * (0.3f + margin), id: 11),
                MakeParticle(forward * 0.55f, id: 12),
                MakeParticle(forward * (0.6f + margin), id: 13),
            ];

            int smallKept = ParticleRenderer.FilterAndPartitionClose(smallNear, smallNear.Length, forward, nearPlane: 0.6f, pointBillboard: true,
                out int smallClose);

            Assert.Equal(3, smallKept);
            Assert.Equal(2, smallClose);
            AssertDepthsAndIds(smallNear.AsSpan(0, smallClose), forward, minDepth: 0.3f, maxExclusiveDepth: 0.6f, expectedIds: [11, 12]);
            AssertDepthsAndIds(smallNear.AsSpan(smallClose, smallKept - smallClose), forward, minDepth: 0.6f,
                maxExclusiveDepth: float.PositiveInfinity, expectedIds: [13]);
        }

        // Empty input.
        int emptyKept = ParticleRenderer.FilterAndPartitionClose(Span<ParticleInstance>.Empty, 0, Vector3.UnitZ, nearPlane: 2.0f,
            pointBillboard: true, out int emptyClose);
        Assert.Equal(0, emptyKept);
        Assert.Equal(0, emptyClose);

        // All-dropped input.
        ParticleInstance[] behind =
        [
            MakeParticle(Vector3.UnitZ * -2.0f, id: 20),
            MakeParticle(Vector3.UnitZ * 0.1f, id: 21),
        ];
        int droppedKept = ParticleRenderer.FilterAndPartitionClose(behind, behind.Length, Vector3.UnitZ, nearPlane: 2.0f, pointBillboard: true,
            out int droppedClose);
        Assert.Equal(0, droppedKept);
        Assert.Equal(0, droppedClose);
    }

    /// <summary>
    /// Verifies that non-point particles (oriented billboards, tracers, ribbons) account for their half-size reach (<c>0.75 * max(W, H)</c>)
    /// across the close near plane so sprites centred behind the eye whose front still crosses into view stay in the close partition, while
    /// sprites wholly behind the close near plane are dropped.
    /// </summary>
    [Fact]
    public void FilterAndPartitionClose_OrientedAndExtendedSprites_PreservesReachAcrossCloseNear()
    {
        var forward = Vector3.UnitZ;
        ParticleInstance[] sprites =
        [
            // depth = -1.0, reach = 0.75 * 4.0 = 3.0 -> depth + reach = 2.0 >= 0.5 -> kept in close partition.
            MakeParticle(forward * -1.0f, id: 1, width: 4.0f, height: 1.0f),
            // depth = -3.0, reach = 0.75 * 2.0 = 1.5 -> depth + reach = -1.5 < 0.5 -> dropped.
            MakeParticle(forward * -3.0f, id: 2, width: 2.0f, height: 2.0f),
            // depth = 5.0 -> kept in normal partition.
            MakeParticle(forward * 5.0f, id: 3, width: 1.0f, height: 1.0f),
        ];

        int kept = ParticleRenderer.FilterAndPartitionClose(sprites, sprites.Length, forward, nearPlane: 2.0f, pointBillboard: false,
            out int close);

        Assert.Equal(2, kept);
        Assert.Equal(1, close);
        Assert.Equal(1f, sprites[0].Rotation);
        Assert.Equal(3f, sprites[1].Rotation);
    }

    /// <summary>
    /// Verifies that <see cref="ParticleRenderer.Vertex"/> and <see cref="ParticleRenderer.Fragment"/> compile through the Metal legacy
    /// translation pipeline to non-empty MSL and do not trigger <see cref="MetalShaderLayout.NeedsStrictMath"/> (confirming the zero-length and
    /// <c>gl_FragCoord.w</c> guards preserve Metal fast-math without introducing <c>isnan</c>/<c>isinf</c>).
    /// </summary>
    [Fact]
    public void ParticleShaders_TranslateToMslAndPreserveFastMath()
    {
        var compiler = new GlslProgramCompiler(new ShaderCompileOptions
        {
            FragmentBindingBase = MetalShaderLayout.LegacyFragmentBase,
            UseDiskCache = false,
            HalfPrecision = true,
            DepthReversed = true,
        });

        var compiled = compiler.Compile(ParticleRenderer.Vertex, ParticleRenderer.Fragment);
        byte[] vertexSpirv = SpirvPatch.RemapBindings(
            compiled.Vertex.DefaultBlock is null ? compiled.VertexSpirv : SpirvPatch.MoveDefaultBlock(compiled.VertexSpirv, 0),
            MetalShaderLayout.VertexBlockBase, 0, MetalShaderLayout.SetStride);
        byte[] fragmentSpirv = SpirvPatch.RemapBindings(
            compiled.Fragment.DefaultBlock is null ? compiled.FragmentSpirv : SpirvPatch.MoveDefaultBlock(compiled.FragmentSpirv, 1),
            0, 0, MetalShaderLayout.SetStride, MetalShaderLayout.LegacyFragmentBase);

        string vertexMsl = MslTranslator.Translate(vertexSpirv, "vertex_main", ExecutionModel.Vertex);
        string fragmentMsl = MslTranslator.Translate(fragmentSpirv, "fragment_main", ExecutionModel.Fragment);

        Assert.False(string.IsNullOrWhiteSpace(vertexMsl));
        Assert.False(string.IsNullOrWhiteSpace(fragmentMsl));
        Assert.False(MetalShaderLayout.NeedsStrictMath(vertexSpirv, vertexMsl));
        Assert.False(MetalShaderLayout.NeedsStrictMath(fragmentSpirv, fragmentMsl));
    }

    /// <summary>
    /// Creates a <see cref="ParticleInstance"/> at <paramref name="position"/> tagged with <paramref name="id"/> in its rotation slot.
    /// </summary>
    static ParticleInstance MakeParticle(Vector3 position, int id, float width = 1.0f, float height = 1.0f) =>
        new() { Position = position, Rotation = id, Width = width, Height = height };

    /// <summary>
    /// Asserts that every particle in <paramref name="slice"/> has depth in [<paramref name="minDepth"/>, <paramref name="maxExclusiveDepth"/>)
    /// along <paramref name="forward"/> and that the tagged ids match <paramref name="expectedIds"/> regardless of partition permutation.
    /// </summary>
    static void AssertDepthsAndIds(ReadOnlySpan<ParticleInstance> slice, Vector3 forward, float minDepth, float maxExclusiveDepth,
        int[] expectedIds)
    {
        var ids = new List<int>(slice.Length);

        foreach (ref readonly var p in slice)
        {
            float depth = Vector3.Dot(p.Position, forward);
            Assert.True(depth >= minDepth - 1e-4f && depth < maxExclusiveDepth,
                $"expected depth in [{minDepth}, {maxExclusiveDepth}), got {depth}");
            ids.Add((int)p.Rotation);
        }

        ids.Sort();
        Assert.Equal(expectedIds, ids);
    }
}
