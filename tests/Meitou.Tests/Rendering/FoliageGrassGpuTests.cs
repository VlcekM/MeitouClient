using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Data.World;
using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;

namespace Meitou.Tests.Rendering;

/// <summary>
/// The GPU grass cull (docs/renderer-native.md 5.6.2) against the CPU's decisions of <c>FoliageRenderer.PrepareGrass</c> on synthetic data: the
/// draws that exist, their blade counts (the density's prefix), their vertex counts and first blades, in nearest-first order.
/// </summary>
public class FoliageGrassGpuTests
{
    /// <summary>
    /// The side of a grass page, in world units.
    /// </summary>
    const float PageSize = 576;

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
    /// BoxDistance of <c>FoliageRenderer</c> (static, private there).
    /// </summary>
    static float BoxDistance(float x0, float z0, float size, float ex, float ez)
    {
        float dx = Math.Max(Math.Max(x0 - ex, ex - (x0 + size)), 0);
        float dz = Math.Max(Math.Max(z0 - ez, ez - (z0 + size)), 0);
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    /// <summary>
    /// One synthetic page: its slot, its density prefix, its range, whether it is active and its vertex count.
    /// </summary>
    sealed record Page(GrassSlot Slot, int[] Prefix, float Range, bool Active, uint Vertices);

    /// <summary>
    /// Random pages round the eye, a third of their ranges on the page's distance or a step beside it.
    /// </summary>
    static Page[] MakePages(int count, Random random, float ex, float ez)
    {
        var pages = new Page[count];
        for (int i = 0; i < count; i++)
        {
            float x0 = (float)(ex + (random.NextDouble() - 0.5) * 30000), z0 = (float)(ez + (random.NextDouble() - 0.5) * 30000);
            float y = (float)(random.NextDouble() * 3000 - 500);
            var prefix = new int[FoliageGrassField.PrefixSteps + 1];
            int total = random.Next(1, 4000);
            for (int s = 1; s < prefix.Length; s++) prefix[s] = prefix[s - 1] + random.Next(0, total / 40 + 2);
            float d = BoxDistance(x0, z0, PageSize, ex, ez);

            // A third of the ranges sit on the page's distance or a step beside it.
            float range = (i % 3) switch { 0 => d, 1 => MathF.BitIncrement(d), _ => d + (float)(random.NextDouble() * 4000 - 2000) };
            pages[i] = new Page(new GrassSlot { X0 = x0, Z0 = z0, YMin = y - 2000, YMax = y + 2000, FirstBlade = (uint)(i * 7),
                    Count = (uint)prefix[^1] + (i % 11 == 0 ? 0u : 1u), Zone = (uint)i, Local = 0, Tie = (uint)(random.Next(1 << 20) << 8) },
                prefix, range, i % 13 != 0, i % 5 == 0 ? 12u : 6u);
        }
        return pages;
    }

    /// <summary>
    /// The CPU's decisions for the pages: the draws that exist, nearest first (ties by the slot's tie key).
    /// </summary>
    static (uint First, uint Shown, uint Vertices, uint Row, float Distance, uint Tie)[] Reference(Page[] pages, Vector4[] planes, float ex, float ez,
            float fraction)
    {
        var (index, frac) = FoliageGrassGpu.DensityStep(fraction);
        var list = new List<(uint, uint, uint, uint, float, uint)>();
        for (int i = 0; i < pages.Length; i++)
        {
            var p = pages[i];
            var s = p.Slot;
            if (s.Count == 0 || !p.Active) continue;
            float d = BoxDistance(s.X0, s.Z0, PageSize, ex, ez);
            if (!WorldCamera.Intersects(planes, new Vector3(s.X0, s.YMin, s.Z0), new Vector3(s.X0 + PageSize, s.YMax, s.Z0 + PageSize)))
                continue;
            if (d >= p.Range) continue;
            int shown = FoliageGrassField.PrefixCount(p.Prefix, fraction);
            if (shown == 0) continue;

            // The cull's far thinning (FoliageGrassShaders): past 1500 units fewer blades, one in eight at least.
            shown = Math.Max((int)(shown * Math.Clamp(1500f / Math.Max(d, 1f), 0.125f, 1f)), 1);
            list.Add((s.FirstBlade, (uint)shown, p.Vertices, (uint)i, d, s.Tie));
        }
        _ = (index, frac);
        return [.. list.OrderBy(e => e.Item5).ThenBy(e => e.Item6)];
    }

    /// <summary>
    /// The GPU cull's draws for random views at several densities against the CPU's, field by field.
    /// </summary>
    [Fact]
    [Slow]
    public unsafe void Gpu_grass_cull_matches_the_CPU_decisions_on_synthetic_data()
    {
        using var d = TryCreate();

        Assert.SkipWhen(d is null, "No Vulkan 1.3 device");

        var random = new Random(5);
        const float ex = -37000, ez = -80000;
        int views = 0, draws = 0;
        using var ctx = new GpuContext(d!);

        Assert.SkipUnless(FoliageGrassGpu.Supported(ctx), "no indirect count or push descriptors");

        using var store = new FoliageGrassGpu(ctx, 1 << 20, 2048);
        var pages = MakePages(1500, random, ex, ez);
        var densities = new[] { 0f, 0.0001f, 0.25f, 0.5f, 0.5078125f, 0.73f, 1f };
        var planeSets = RandomPlaneSets(random, ex, ez);
        ctx.BeginFrame();
        var zoneRows = new GrassZoneRow[pages.Length];
        var patchRows = new GrassPatchRow[pages.Length];
        WriteSlots(store, pages, zoneRows, patchRows);
        ctx.EndFrame();
        d!.Frames.WaitAll();
        foreach (var fraction in densities)
            foreach (var planes in planeSets)
            {
                draws += CullOneView(d, ctx, store, pages, zoneRows, patchRows, planes, ex, ez, fraction, views);
                views++;
            }
        TestContext.Current.TestOutputHelper?.WriteLine($"{views} views, {draws} draws equal");

        Assert.True(draws > 100, "the synthetic views draw something");
        Assert.True(d.ValidationErrors == 0, "Validation errors:\n" + string.Join("\n", d.ValidationLog));
    }

    /// <summary>
    /// A store grown from a full one (a kept place came in) culls as the old one did: its slot table and prefixes are copied where they were, so
    /// the pages keep drawing instead of being made again (docs/render-foliage.md, "Grass").
    /// </summary>
    [Fact]
    [Slow]
    public void Grown_store_culls_the_old_stores_pages_as_they_were()
    {
        using var d = TryCreate();

        Assert.SkipWhen(d is null, "No Vulkan 1.3 device");

        var random = new Random(9);
        const float ex = -37000, ez = -80000;
        using var ctx = new GpuContext(d!);

        Assert.SkipUnless(FoliageGrassGpu.Supported(ctx), "no indirect count or push descriptors");

        var pages = MakePages(600, random, ex, ez);
        var zoneRows = new GrassZoneRow[pages.Length];
        var patchRows = new GrassPatchRow[pages.Length];
        var old = new FoliageGrassGpu(ctx, 1 << 20, 600);
        ctx.BeginFrame();
        WriteSlots(old, pages, zoneRows, patchRows);
        using var grown = new FoliageGrassGpu(ctx, 2 << 20, 1200, old);
        ctx.DeferDelete(old.Dispose);
        ctx.EndFrame();
        d!.Frames.WaitAll();
        int draws = 0, views = 0;
        foreach (var fraction in new[] { 0.25f, 1f })
            foreach (var planes in RandomPlaneSets(random, ex, ez))
                draws += CullOneView(d, ctx, grown, pages, zoneRows, patchRows, planes, ex, ez, fraction, views++);

        Assert.True(draws > 20, "the synthetic views draw something");
        Assert.Same(grown, old.Current);
        Assert.True(d.ValidationErrors == 0, "Validation errors:\n" + string.Join("\n", d.ValidationLog));
    }

    /// <summary>
    /// A store that takes another's over keeps its blade bytes and ranges, its slots and counts, and gets the ranges and slots the old one freed in
    /// the frames still in flight; it fits a smaller size only while everything in use lies below it.
    /// </summary>
    [Fact]
    public void Taken_over_store_keeps_blades_and_slots_and_gets_late_frees()
    {
        using var d = TryCreate();

        Assert.SkipWhen(d is null, "No Vulkan 1.3 device");

        using var ctx = new GpuContext(d!);
        var old = new FoliageGrassGpu(ctx, 64 << 10, 16);
        byte[] first = Pattern(800, 1), third = Pattern(1200, 3);
        ctx.BeginFrame();
        var ranges = new[] { old.AllocateBlades(100), old.AllocateBlades(50), old.AllocateBlades(150) };
        int[] slots = [.. Enumerable.Range(0, 5).Select(_ => old.AllocateSlot())];
        old.WriteBlades(ranges[0], 0, first);
        old.WriteBlades(ranges[2], 0, third);
        old.FreeBlades(ranges[1]);
        old.FreeSlot(slots[3]);
        using var grown = new FoliageGrassGpu(ctx, 128 << 10, 32, old);
        ctx.DeferDelete(old.Dispose);
        ctx.EndFrame();
        d!.Frames.WaitAll();
        var bytes = ReadBlades(d, ctx, grown, ranges[2].Offset + ranges[2].Size);

        Assert.Same(grown, old.Current);
        Assert.Equal(first, bytes[(int)ranges[0].Offset..(int)(ranges[0].Offset + ranges[0].Size)]);
        Assert.Equal(third, bytes[(int)ranges[2].Offset..(int)(ranges[2].Offset + ranges[2].Size)]);
        Assert.Equal(4, grown.SlotsUsed);
        Assert.Equal(5, grown.SlotHigh);
        Assert.Equal(slots[3], grown.AllocateSlot());
        Assert.Equal(ranges[1], grown.AllocateBlades(50));
        Assert.True(grown.Fits(ranges[2].Offset + ranges[2].Size, 5));
        Assert.False(grown.Fits(ranges[2].Offset + ranges[2].Size - 8, 5));
        Assert.False(grown.Fits(64 << 10, 4));
        Assert.True(d.ValidationErrors == 0, "Validation errors:\n" + string.Join("\n", d.ValidationLog));
    }

    /// <summary>
    /// <paramref name="length"/> bytes counting up from <paramref name="seed"/>.
    /// </summary>
    static byte[] Pattern(int length, int seed) => [.. Enumerable.Range(0, length).Select(i => (byte)(i * 7 + seed))];

    /// <summary>
    /// The first <paramref name="length"/> bytes of a store's blade arena, read back after a frame.
    /// </summary>
    static byte[] ReadBlades(VulkanDevice d, GpuContext ctx, FoliageGrassGpu store, ulong length)
    {
        using var readback = ReadbackBuffer.Create(ctx, length, "grass test blades");
        ctx.BeginFrame();
        using (var batch = ctx.Uploads.Begin()) batch.Commands.CopyBuffer(store.BladeBuffer, readback.Handle, new GpuBufferCopy(0, 0, length));
        ctx.EndFrame();
        d.Frames.WaitAll();
        return readback.Read(0, length).ToArray();
    }

    /// <summary>
    /// Six random frustums round the eye (the last of four planes), each further out than the one before.
    /// </summary>
    static List<Vector4[]> RandomPlaneSets(Random random, float ex, float ez)
    {
        var planeSets = new List<Vector4[]>();
        for (int v = 0; v < 6; v++)
        {
            var planes = new Vector4[v == 5 ? 4 : 6];
            for (int i = 0; i < planes.Length; i++)
            {
                var n = Vector3.Normalize(new Vector3((float)random.NextDouble() - 0.5f, (float)random.NextDouble() * 0.2f - 0.1f,
                        (float)random.NextDouble() - 0.5f));
                var through = new Vector3(ex + (float)(random.NextDouble() - 0.5) * 20000 * (v + 1) / 3, 0,
                        ez + (float)(random.NextDouble() - 0.5) * 20000 * (v + 1) / 3);
                planes[i] = new Vector4(n, -Vector3.Dot(n, through) - 3000);
            }
            planeSets.Add(planes);
        }
        return planeSets;
    }

    /// <summary>
    /// Writes every page into its own slot (the slots come in order) and fills one zone row and one patch row per page.
    /// </summary>
    static void WriteSlots(FoliageGrassGpu store, Page[] pages, GrassZoneRow[] zoneRows, GrassPatchRow[] patchRows)
    {
        for (int i = 0; i < pages.Length; i++)
        {
            int slot = store.AllocateSlot();

            Assert.Equal(i, slot);

            store.WriteSlot(slot, pages[i].Slot, pages[i].Prefix);
            zoneRows[i] = new GrassZoneRow { PatchBase = (uint)i, PatchCount = 1 };
            patchRows[i] = new GrassPatchRow { Range = pages[i].Range, VertexCount = pages[i].Vertices,
                    Flags = pages[i].Active ? FoliageGrassShaders.FlagActive : 0 };
        }
    }

    /// <summary>
    /// One view at one density culled on the GPU, its draws against the CPU's; returns how many draws there are.
    /// </summary>
    static int CullOneView(VulkanDevice d, GpuContext ctx, FoliageGrassGpu store, Page[] pages, GrassZoneRow[] zoneRows,
            GrassPatchRow[] patchRows, Vector4[] planes, float ex, float ez, float fraction, int views)
    {
        ctx.BeginFrame();
        var tables = store.Prepare(zoneRows, patchRows);
        var (index, frac) = FoliageGrassGpu.DensityStep(fraction);
        var result = store.Dispatch(planes, new Vector2(ex, ez), PageSize, index, frac, in tables);
        using var readback = ReadbackBuffer.Create(ctx, FoliageGrassGpu.ReadbackBytes(result), "grass test");
        store.CopyForReadback(result, readback);
        ctx.EndFrame();
        d.Frames.WaitAll();
        var all = MemoryMarshal.Cast<byte, uint>(readback.Read(0, FoliageGrassGpu.ReadbackBytes(result)));
        var expected = Reference(pages, planes, ex, ez, fraction);

        Assert.True(expected.Length == all[0], $"fraction {fraction}, view {views}: {all[0]} draws on the GPU, {expected.Length} on the CPU");

        for (int k = 0; k < expected.Length; k++)
        {
            var e = expected[k];
            uint[] got = [all[4 + k * 4], all[4 + k * 4 + 1], all[4 + k * 4 + 2], all[4 + k * 4 + 3]];

            Assert.True(got[0] == e.Vertices && got[1] == e.Shown && got[2] == e.Row * 16 && got[3] == e.First,

                $"fraction {fraction}, view {views}, draw {k}: GPU ({got[0]}, {got[1]}, {got[2]}, {got[3]}), "
                + $"CPU ({e.Vertices}, {e.Shown}, {e.Row * 16}, {e.First})");
        }
        return expected.Length;
    }
}
