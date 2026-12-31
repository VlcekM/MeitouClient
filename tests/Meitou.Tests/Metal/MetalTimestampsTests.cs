#if MEITOU_METAL
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Metal;
using SharpMetal.Metal;

namespace Meitou.Tests.Metal;

/// <summary>
/// Regression tests for <see cref="MetalTimestamps"/> counter-sample filtering, nanosecond conversion, and live Metal frame-ring collection.
/// </summary>
public class MetalTimestampsTests
{
    /// <summary>
    /// <see cref="MetalTimestamps.PickSample"/> discards stale samples below <c>minRaw</c>, picks the later of vertex/fragment end timestamps, and
    /// guards negative or out-of-bounds sample indices.
    /// </summary>
    [Fact]
    public void PickSample_rejects_stale_samples_picks_max_and_guards_bounds()
    {
        ulong[] raw = [1000, 5000, 5200, 0];
        const ulong minRaw = 4000;

        // Stale sample from an earlier frame in the reused counter buffer (< minRaw) is discarded.
        Assert.Equal(0ul, MetalTimestamps.PickSample(raw, minRaw, 0, -1));

        // Valid EndOfVertex survives when EndOfFragment stayed stale from an earlier frame.
        Assert.Equal(5000ul, MetalTimestamps.PickSample(raw, minRaw, 1, 0));

        // When both vertex and fragment ends ran, the later timestamp wins regardless of argument order.
        Assert.Equal(5200ul, MetalTimestamps.PickSample(raw, minRaw, 1, 2));
        Assert.Equal(5200ul, MetalTimestamps.PickSample(raw, minRaw, 2, 1));

        // Unwritten zero and out-of-bounds / negative indices safely return 0.
        Assert.Equal(0ul, MetalTimestamps.PickSample(raw, minRaw, 3, -1));
        Assert.Equal(0ul, MetalTimestamps.PickSample(raw, minRaw, -1, 99));
    }

    /// <summary>
    /// <see cref="MetalTimestamps.ConvertRawToNanoseconds"/> preserves Apple Silicon's exact 1:1 nanosecond counter domain and accurately scales
    /// calibrated non-1:1 GPU tick domains both above and below the baseline without unsigned underflow.
    /// </summary>
    [Fact]
    public void ConvertRawToNanoseconds_preserves_exact_apple_silicon_ns_and_scales_calibrated_ticks()
    {
        Assert.Equal(0ul, MetalTimestamps.ConvertRawToNanoseconds(0, 1000, 5000, 1.0));

        // Apple Silicon 1:1 nanosecond domain passes through with zero floating-point drift.
        const ulong appleNs = 30_064_468_193_208ul;
        Assert.Equal(appleNs, MetalTimestamps.ConvertRawToNanoseconds(appleNs, 30_000_000_000_000ul, 30_000_000_000_000ul, 1.0));

        // Non-1:1 calibrated clock (e.g. 24 MHz -> 1e9 / 24e6 ns/tick): +24,000 ticks == +1 ms, -24,000 ticks == -1 ms.
        const double nsPerTick24MHz = 1_000_000_000.0 / 24_000_000.0;
        const ulong gpuBase = 1_000_000ul, cpuBase = 5_000_000_000ul;
        ulong plus1Ms = MetalTimestamps.ConvertRawToNanoseconds(gpuBase + 24_000ul, gpuBase, cpuBase, nsPerTick24MHz);
        ulong minus1Ms = MetalTimestamps.ConvertRawToNanoseconds(gpuBase - 24_000ul, gpuBase, cpuBase, nsPerTick24MHz);

        Assert.InRange(plus1Ms, cpuBase + 999_999ul, cpuBase + 1_000_001ul);
        Assert.InRange(minus1Ms, cpuBase - 1_000_001ul, cpuBase - 999_999ul);

        // Extreme negative delta clamps to 1 ns rather than underflowing or returning 0 (unwritten).
        Assert.Equal(1ul, MetalTimestamps.ConvertRawToNanoseconds(1ul, 1_000_000_000ul, 100ul, 10.0));
    }

    /// <summary>
    /// Live Metal smoke test: runs <see cref="MetalContext.FrameRingDepth"/> + 1 headless frames with render and blit work, verifying stage-boundary
    /// timestamps resolve to monotonic nanoseconds once the ring wraps, mid-render-pass stamps stay cleanly unwritten, and disposal succeeds.
    /// </summary>
    [Fact, Slow]
    public void Headless_MetalContext_collects_monotonic_gpu_timestamps_across_frame_ring()
    {
        var device = MTLDevice.CreateSystemDefaultDevice();
        Assert.SkipWhen(device.NativePtr == IntPtr.Zero, "No Metal GPU device available");

        var queue = device.NewCommandQueue();
        using var ctx = new MetalContext(device, queue, MTLPixelFormat.BGRA8Unorm);
        Assert.SkipWhen(!ctx.Timestamps.Enabled, "Metal device does not support stage-boundary timestamp counters");

        using var target = ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba8, 64, 64,
            Use: TextureUse.ColourTarget | TextureUse.Sampled, Name: "ts-test-target"));
        var buffer = ctx.CreateBuffer(1 << 20, BufferUse.TransferDst, "ts-test-buf");

        try
        {
            QuerySlot s0, s1, s2, sMid;

            // Frame 1: record timestamps around a render pass and a blit pass, plus a mid-render-pass stamp.
            ctx.BeginHeadlessFrame();
            var cmd = ctx.Frame.Commands;
            var ts = ctx.Frame.Timestamps;

            s0 = ts.Allocate();
            cmd.Timestamp(ts, s0);

            cmd.BeginRendering(new RenderingDesc(
                new RenderTarget(target.Attachment(), LoadOp.Clear, new ClearColour(0, 0, 0, 1)),
                default,
                64,
                64));
            sMid = ts.Allocate();
            cmd.Timestamp(ts, sMid);
            cmd.EndRendering();

            s1 = ts.Allocate();
            cmd.Timestamp(ts, s1);

            cmd.FillBuffer(buffer, 0, 1 << 20, 0);
            cmd.Order();

            s2 = ts.Allocate();
            cmd.Timestamp(ts, s2);
            ctx.EndHeadlessFrame();

            // Advance the remaining ring slots so Frame 1's slot wraps and collects its counter buffer.
            for (int f = 0; f < MetalContext.FrameRingDepth; f++)
            {
                ctx.BeginHeadlessFrame();
                ctx.EndHeadlessFrame();
            }

            Assert.True(ctx.Timestamps.TryRead(s0, out ulong t0), "Start timestamp should resolve after frame ring wrap");
            Assert.True(ctx.Timestamps.TryRead(s1, out ulong t1), "Post-render timestamp should resolve after frame ring wrap");
            Assert.True(ctx.Timestamps.TryRead(s2, out ulong t2), "Post-blit timestamp should resolve after frame ring wrap");
            Assert.True(t0 > 0);
            Assert.True(t1 >= t0, $"Expected monotonic timestamps: t1 ({t1}) >= t0 ({t0})");
            Assert.True(t2 >= t1, $"Expected monotonic timestamps: t2 ({t2}) >= t1 ({t1})");
            Assert.True(t2 - t0 < 5_000_000_000ul, $"Unexpectedly huge span: {(t2 - t0) / 1e6:0.0} ms");

            // Mid-render-pass timestamps stay unwritten on Apple Silicon TBDR (AtStageBoundary only).
            Assert.False(ctx.Timestamps.TryRead(sMid, out _));
        }
        finally
        {
            ctx.ReleaseBuffer(buffer);
        }
    }
}
#endif
