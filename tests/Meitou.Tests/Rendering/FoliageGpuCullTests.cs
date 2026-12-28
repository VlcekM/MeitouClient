using Meitou.Data.World;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;
using Silk.NET.Vulkan;

namespace Meitou.Tests.Rendering;

/// <summary>
/// The GPU foliage cull (step A2 of docs/renderer-native.md 5.6) against its CPU reference <see cref="FoliageCull"/> on synthetic data:
/// the same visible instances, in the same order, with the same fade bits, and the indirect arguments of each batch.
/// </summary>
public class FoliageGpuCullTests
{
    /// <summary>
    /// The plain batches of <see cref="Gpu_cull_matches_FoliageCull_on_synthetic_data"/> (batches 0..4).
    /// </summary>
    const int PlainBatches = 5;

    /// <summary>
    /// The split batches of <see cref="Gpu_cull_matches_FoliageCull_on_synthetic_data"/>: each culled into a mesh batch and an impostor batch.
    /// </summary>
    const int SplitBatches = 4;

    /// <summary>
    /// A Vulkan 1.3 device with validation, or null where there is none.
    /// </summary>
    static VulkanDevice? TryCreate()
    {
        try
        {
            return VulkanDevice.Create(new VulkanDeviceOptions { Validation = true, SyncValidation = true });
        }
        catch (Exception e)
            when (e is VulkanException or DllNotFoundException or EntryPointNotFoundException or Silk.NET.Core.Loader.SymbolLoadingException)
        {
            return null;
        }
    }

    /// <summary>
    /// Fails with the validation log when the device reported validation errors.
    /// </summary>
    static void ExpectClean(VulkanDevice d) =>

        Assert.True(d.ValidationErrors == 0, "Validation errors:\n" + string.Join("\n", d.ValidationLog));

    /// <summary>
    /// One synthetic group: its batch, its instances, its range and where the cull's arena holds it.
    /// </summary>
    sealed record SyntheticGroup(int Batch, FoliageInstanceRecord[] Records, FoliageGroupRange Range)
    {
        /// <summary>
        /// Where the group sits in the cull's arena.
        /// </summary>
        public ArenaRange Arena;

        /// <summary>
        /// The arena generation the group was placed in.
        /// </summary>
        public int Generation;
    }

    /// <summary>
    /// One synthetic batch: its groups, its chunk flags and the index count of each of its draws.
    /// </summary>
    sealed record SyntheticBatch(List<SyntheticGroup> Groups, uint Flags, uint[] IndexCounts);

    /// <summary>
    /// What the views of <see cref="Gpu_cull_matches_FoliageCull_on_synthetic_data"/> add up to.
    /// </summary>
    sealed class SyntheticTotals
    {
        /// <summary>
        /// The instances the CPU reference keeps in the plain batches.
        /// </summary>
        public long Visible;

        /// <summary>
        /// The instances of the plain groups.
        /// </summary>
        public long Candidates;

        /// <summary>
        /// The impostor instances in the crossfade band.
        /// </summary>
        public long InBand;
    }

    /// <summary>
    /// The frustum planes of a 16:9 camera at the eye looking along the yaw and pitch.
    /// </summary>
    static Vector4[] Frustum(Vector3 eye, float yaw, float pitch)
    {
        var forward = new Vector3(MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), MathF.Cos(yaw) * MathF.Cos(pitch));
        var view = Matrix4x4.CreateLookAt(eye, eye + forward, Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.0f, 16 / 9f, 1, 40000);
        return WorldCamera.FrustumPlanes(view * projection);
    }

    /// <summary>
    /// Groups of instances spread around the eye, a third of them within a few ulps of their range (where the range test and the fade's root are
    /// decided in the last bit) and a fifth of the spheres moved onto a frustum plane's limit.
    /// </summary>
    static List<SyntheticGroup> Synthetic(Random random, Vector3 eye, Vector4[] planes, int groups, int batches)
    {
        var view = new FoliageCullView().Set(planes);
        var list = new List<SyntheticGroup>();
        var centre = new Vector3(0.25f, 3.5f, -0.75f);
        for (int g = 0; g < groups; g++)
        {
            int count = random.Next(1, 900);
            float range = (float)(random.NextDouble() * 20000 + 300), band = MathF.Max(10, range * 0.1f);
            if (g % 5 == 4) band = MathF.Min(band, range * 0.25f);
            var records = new FoliageInstanceRecord[count];
            for (int i = 0; i < count; i++)
            {
                float angle = (float)(random.NextDouble() * Math.PI * 2);
                float dist = i % 3 == 0 ? range * (1 + (float)(random.NextDouble() - 0.5) * 4e-7f) : range * (float)random.NextDouble() * 1.1f;
                var p = new Vector3(eye.X + MathF.Cos(angle) * dist, (float)(random.NextDouble() * 300), eye.Z + MathF.Sin(angle) * dist);
                float scale = (float)(0.5 + random.NextDouble() * 1.5);
                var t = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromYawPitchRoll((float)random.NextDouble() * 6.28f, 0.05f,
                        0) * Matrix4x4.CreateTranslation(p);
                records[i] = new FoliageInstanceRecord { Transform = t, Ground = new Vector4(p.X, p.Z, scale, g) };
            }
            FoliageCull.FillSpheres(records, centre, 4);
            for (int i = 1; i < count; i += 5)
            {
                // Onto plane k's limit: nÂ·c + w = -r |n| (up to rounding), so the test is decided in the last bits.
                int k = random.Next(planes.Length);
                var n = new Vector3(planes[k].X, planes[k].Y, planes[k].Z);
                ref var s = ref records[i].Sphere;
                var c = new Vector3(s.X, s.Y, s.Z);
                float side = Vector3.Dot(n, c) + planes[k].W, target = -s.W * view.NormalLengths[k];
                c -= n * ((side - target) / n.LengthSquared());
                s = new Vector4(c, s.W);
            }
            list.Add(new SyntheticGroup(random.Next(batches), records, FoliageGroupRange.Of(range, band)));
        }
        return list;
    }

    /// <summary>
    /// One dispatch over plain batches (two draws each) and the impostor split (docs/impostors.md "Drawing"): every split group is culled
    /// twice, its mesh chunks (flag <see cref="FoliageCullChunk.ImpostorMesh"/>) in one batch and its impostor chunks
    /// (<see cref="FoliageCullChunk.Impostor"/>, the same instances) in another. Each batch's list against <see cref="FoliageCull.CullGroup"/>'s
    /// mesh and impostor outputs, bit for bit, and each draw's indirect arguments. A third of the split instances sit within a few ulps of the
    /// transition or of the band's start.
    /// </summary>
    [Fact]
    [Slow]
    public unsafe void Gpu_cull_matches_FoliageCull_on_synthetic_data()
    {
        using var d = TryCreate();

        Assert.SkipWhen(d is null, "No Vulkan 1.3 device");

        var random = new Random(21);
        using (var ctx = new GpuContext(d!))
        {
            using var cull = new FoliageGpuCull(ctx, arenaBytes: 1 << 20);   // small: the views below make it grow
            var totals = new SyntheticTotals();
            for (int viewNumber = 0; viewNumber < 6; viewNumber++)
                CullOneSyntheticView(d!, ctx, cull, random, viewNumber, totals);

            Assert.True(cull.Grows > 0, "the arena should have grown");
            Assert.True(totals.Visible > 1000 && totals.Visible < totals.Candidates / 2,
                    $"{totals.Visible} of {totals.Candidates} visible: the views should cut the sets");
            Assert.True(totals.InBand > 100, $"{totals.InBand} instances in the crossfade band: the band should be exercised");
        }
        ExpectClean(d!);
    }

    /// <summary>
    /// One random view: synthetic groups culled on the GPU and checked against the CPU reference.
    /// </summary>
    static void CullOneSyntheticView(VulkanDevice d, GpuContext ctx, FoliageGpuCull cull, Random random, int viewNumber, SyntheticTotals totals)
    {
        var eye = new Vector3(random.Next(-200000, 200000), 300 + random.Next(0, 2000), random.Next(-200000, 200000));
        var planes = Frustum(eye, (float)(random.NextDouble() * 6.28), (float)(random.NextDouble() * 0.8 - 0.6));
        if (viewNumber == 5) planes = planes[..4];   // a shadow cascade's frustum may have fewer planes
        var groups = Synthetic(random, eye, planes, 40, PlainBatches);
        var splitGroups = Synthetic(random, eye, planes, 30, SplitBatches);
        MoveNearTheirTransition(random, eye, splitGroups);
        var view = new FoliageCullView().Set(planes);
        var eyeXz = new Vector2(eye.X, eye.Z);

        ctx.BeginFrame();

        PlaceAll(cull, groups, splitGroups);
        var batches = Batches(groups, splitGroups);
        var chunks = new List<FoliageCullChunk>();
        var draws = new List<FoliageCullDraw>();
        var starts = ChunksAndDraws(batches, chunks, draws);
        var work = cull.Prepare(chunks.ToArray(), draws.ToArray());
        var result = cull.Dispatch(work, view, eyeXz);
        using var readback = ReadbackBuffer.Create(ctx, FoliageGpuCull.ReadbackBytes(result), "cull readback");
        cull.CopyForReadback(result, readback);
        ctx.EndFrame();
        d.Frames.WaitAll();

        var expected = CpuReference(batches, view, eyeXz, totals);
        AssertGpuMatches(readback, chunks.Count, draws.Count, batches, starts, expected, viewNumber);
        totals.Visible += expected.Take(PlainBatches).Sum(e => e.Count);
        totals.Candidates += groups.Sum(g => g.Records.Length);
    }

    /// <summary>
    /// Moves every third instance of each split group to within a few ulps of a random transition or of the transition band's start, and gives
    /// the group that transition.
    /// </summary>
    static void MoveNearTheirTransition(Random random, Vector3 eye, List<SyntheticGroup> splitGroups)
    {
        var centre = new Vector3(0.25f, 3.5f, -0.75f);
        for (int k = 0; k < splitGroups.Count; k++)
        {
            var g = splitGroups[k];
            float band = 1 / g.Range.InverseBand, t = (g.Range.Range - band) * (0.3f + 0.6f * (float)random.NextDouble()), b = t * 0.1f;
            for (int i = 1; i < g.Records.Length; i += 3)
            {
                float at = (i % 2 == 0 ? t : t - b) * (1 + (float)(random.NextDouble() - 0.5) * 4e-7f),
                        angle = (float)(random.NextDouble() * Math.PI * 2);
                ref var r = ref g.Records[i];
                var p = new Vector3(eye.X + MathF.Cos(angle) * at, r.Transform.M42, eye.Z + MathF.Sin(angle) * at);
                r.Transform.Translation = p;
                r.Ground = r.Ground with { X = p.X, Y = p.Z };
            }
            FoliageCull.FillSpheres(g.Records, centre, 4);
            splitGroups[k] = g with { Range = g.Range.WithTransition(t, b) };
        }
    }

    /// <summary>
    /// Places every group (a grown arena moves them all: place again).
    /// </summary>
    static void PlaceAll(FoliageGpuCull cull, List<SyntheticGroup> groups, List<SyntheticGroup> splitGroups)
    {
        bool placed;
        do
        {
            placed = true;
            foreach (var g in groups.Concat(splitGroups))
                if (!cull.Place(ref g.Arena, ref g.Generation, g.Records))
                {
                    placed = false;
                    break;
                }
        } while (!placed);
    }

    /// <summary>
    /// Batches 0..4 the plain ones, then the split groups' meshes and then their impostors.
    /// </summary>
    static List<SyntheticBatch> Batches(List<SyntheticGroup> groups, List<SyntheticGroup> splitGroups)
    {
        var batches = new List<SyntheticBatch>();
        for (int b = 0; b < PlainBatches; b++)
            batches.Add(new([.. groups.Where(g => g.Batch == b)], 0, [(uint)(100 * b + 3), (uint)(100 * b + 4)]));   // a mesh and its leaves
        for (int b = 0; b < SplitBatches; b++)
            batches.Add(new([.. splitGroups.Where(g => g.Batch == b)], FoliageCullChunk.ImpostorMesh, [(uint)(30 + b)]));
        for (int b = 0; b < SplitBatches; b++)
            batches.Add(new([.. splitGroups.Where(g => g.Batch == b)], FoliageCullChunk.Impostor, [6]));
        return batches;
    }

    /// <summary>
    /// Adds the chunks grouped by batch (groups in order) and each batch's draws; returns each batch's first chunk and, last, the chunk count.
    /// </summary>
    static int[] ChunksAndDraws(List<SyntheticBatch> batches, List<FoliageCullChunk> chunks, List<FoliageCullDraw> draws)
    {
        var starts = new int[batches.Count + 1];
        for (int b = 0; b < batches.Count; b++)
        {
            starts[b] = chunks.Count;
            foreach (var g in batches[b].Groups)
                for (int at = 0; at < g.Records.Length; at += FoliageShaders.CullChunk)
                    chunks.Add(new FoliageCullChunk
                    {
                        First = FoliageGpuCull.FirstOf(g.Arena) + (uint)at,
                        Count = (uint)Math.Min(FoliageShaders.CullChunk, g.Records.Length - at),
                        Range = g.Range.Range, RangeSquared = g.Range.RangeSquared, InverseBand = g.Range.InverseBand,
                        Gain = g.Range.Gain,
                        Flags = batches[b].Flags,
                        Transition = batches[b].Flags == 0 ? 0 : g.Range.Transition,
                        InverseTransitionBand = batches[b].Flags == 0 ? 0 : g.Range.InverseTransitionBand,
                    });
            foreach (var indexCount in batches[b].IndexCounts)
                draws.Add(new FoliageCullDraw { IndexCount = indexCount, ChunkStart = (uint)starts[b], ChunkEnd = (uint)chunks.Count });
        }
        starts[batches.Count] = chunks.Count;
        return starts;
    }

    /// <summary>
    /// The CPU reference, batch by batch, group by group; counts the impostor instances in the crossfade band.
    /// </summary>
    static List<Matrix4x4>[] CpuReference(List<SyntheticBatch> batches, FoliageCullView view, Vector2 eyeXz, SyntheticTotals totals)
    {
        var expected = new List<Matrix4x4>[batches.Count];
        for (int b = 0; b < batches.Count; b++) expected[b] = [];
        var output = new FoliageCullOutput();
        for (int b = 0; b < PlainBatches; b++)
            foreach (var g in batches[b].Groups)
            {
                FoliageCull.CullGroup(g.Records, g.Range, eyeXz, view, record: false, output);
                expected[b].AddRange(output.Visible.AsSpan(0, output.Count));
            }
        for (int b = 0; b < SplitBatches; b++)
            foreach (var g in batches[PlainBatches + b].Groups)
            {
                FoliageCull.CullGroup(g.Records, g.Range, eyeXz, view, record: false, output,
                        FoliageCull.MeshPart | FoliageCull.ImpostorPart);
                expected[PlainBatches + b].AddRange(output.Visible.AsSpan(0, output.Count));
                expected[PlainBatches + SplitBatches + b].AddRange(output.ImpostorVisible.AsSpan(0, output.ImpostorCount));
                foreach (var m in output.ImpostorVisible.AsSpan(0, output.ImpostorCount)) if (m.M14 < 0) totals.InBand++;
            }
        return expected;
    }

    /// <summary>
    /// Each batch's list read back against the CPU reference, bit for bit, and each draw's indirect arguments.
    /// </summary>
    static void AssertGpuMatches(ReadbackBuffer readback, int n, int drawCount, List<SyntheticBatch> batches, int[] starts,
            List<Matrix4x4>[] expected, int viewNumber)
    {
        var offsets = MemoryMarshal.Cast<byte, uint>(readback.Read(0, (ulong)(n + 1) * 4)).ToArray();
        ulong argsAt = FoliageGpuCull.Align16((ulong)(n + 1) * 4);
        var args = MemoryMarshal.Cast<byte, uint>(readback.Read(argsAt, (ulong)drawCount * 20)).ToArray();
        ulong rowsAt = argsAt + FoliageGpuCull.Align16((ulong)drawCount * 20);
        var rows = MemoryMarshal.Cast<byte, Matrix4x4>(readback.Read(rowsAt, (ulong)offsets[n] * 64)).ToArray();

        Assert.Equal(expected.Sum(e => e.Count), (int)offsets[n]);

        int draw = 0;
        for (int b = 0; b < batches.Count; b++)
        {
            uint first = offsets[starts[b]], count = offsets[starts[b + 1]] - first;

            Assert.Equal(expected[b].Count, (int)count);

            for (int j = 0; j < count; j++)
            {
                var e = expected[b][j];
                var got = rows[first + j];

                // Bit for bit, the fade (row 0 w) included.
                Assert.True(MemoryMarshal.AsBytes(new ReadOnlySpan<Matrix4x4>(in e))
                        .SequenceEqual(MemoryMarshal.AsBytes(new ReadOnlySpan<Matrix4x4>(in got))),

                    $"view {viewNumber}, batch {b}, instance {j}: GPU fade {got.M14:R}, CPU {e.M14:R}; "
                    + $"translation {got.Translation} against {e.Translation}");
            }
            foreach (var indexCount in batches[b].IndexCounts)
            {
                Assert.Equal([indexCount, count, 0u, 0u, first], args[(draw * 5)..(draw * 5 + 5)]);

                draw++;
            }
        }
    }
}