using Meitou.Game.Rendering.Gpu;
#if MEITOU_METAL
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Metal;
using SharpMetal.Metal;
#endif

namespace Meitou.Tests.Metal;

/// <summary>
/// Regression tests for inline MSAA colour resolve (<see cref="RenderTarget.Resolve"/>) and Metal tile-memoryless MSAA colour targets.
/// </summary>
public class InlineMsaaResolveTests
{
    /// <summary>
    /// <see cref="RenderTarget.Resolve"/> defaults to the null view and survives <c>with</c> record expressions such as
    /// <c>MetalCommandList.ResumeRendering</c>.
    /// </summary>
    [Fact]
    public void RenderTarget_Resolve_defaults_null_and_survives_with_expressions()
    {
        var plain = new RenderTarget(new GpuView(7), LoadOp.Clear, new ClearColour(0.1f, 0.2f, 0.3f, 1f));
        Assert.True(plain.Resolve.IsNull);

        var resolving = plain with { Resolve = new GpuView(11) };
        Assert.False(resolving.Resolve.IsNull);
        Assert.Equal(11, resolving.Resolve.Index);

        var loaded = resolving with { Load = LoadOp.Load };
        Assert.Equal(LoadOp.Load, loaded.Load);
        Assert.Equal(resolving.View, loaded.View);
        Assert.Equal(resolving.Resolve, loaded.Resolve);
    }

#if MEITOU_METAL
    /// <summary>
    /// Live Metal smoke test: clears a 4x MSAA tile-memoryless <see cref="InternalFormat.Rgba16F"/> colour target with inline
    /// <see cref="RenderTarget.Resolve"/> under both normal and <see cref="MetalContext.StoreAll"/> modes, verifying the resolved pixels via
    /// <see cref="MetalContext.Readback(GpuTexture, int, int, int)"/>.
    /// </summary>
    [Fact, Slow]
    public void Headless_MetalContext_resolves_memoryless_msaa_colour_inline()
    {
        var device = MTLDevice.CreateSystemDefaultDevice();
        Assert.SkipWhen(device.NativePtr == IntPtr.Zero, "No Metal GPU device available");

        var queue = device.NewCommandQueue();
        using var ctx = new MetalContext(device, queue, MTLPixelFormat.BGRA8Unorm);
        int samples = Math.Min(4, ctx.MaxSampleCount);
        Assert.SkipWhen(samples <= 1, "Metal device does not support multisampled render targets");

        using var msColour = ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba16F, 16, 16, Samples: samples,
            Use: TextureUse.ColourTarget, Name: "inline-msaa-src", Private: true));
        using var resolved = ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba16F, 16, 16,
            Use: TextureUse.Sampled | TextureUse.ColourTarget, Name: "inline-msaa-dst"));

        Assert.True(ctx.IsMemoryless(msColour.Attachment()), "Unresolved MSAA ColourTarget without Sampled/TransferSrc should be Memoryless");
        Assert.Equal(0ul, ctx.TextureAt(msColour).AllocatedSize);

        VerifyInlineClear(ctx, msColour, resolved, storeAll: false, new ClearColour(0.25f, 0.50f, 0.75f, 1.0f));
        VerifyInlineClear(ctx, msColour, resolved, storeAll: true, new ClearColour(0.75f, 0.25f, 0.50f, 1.0f));
    }

    /// <summary>
    /// Clears <paramref name="msColour"/> to <paramref name="clear"/> with inline resolve into <paramref name="resolved"/> and verifies the readback
    /// pixels match <paramref name="clear"/>.
    /// </summary>
    static void VerifyInlineClear(MetalContext ctx, GpuTexture msColour, GpuTexture resolved, bool storeAll, ClearColour clear)
    {
        ctx.StoreAll = storeAll;
        ctx.BeginHeadlessFrame();
        ctx.Frame.Commands.BeginRendering(new RenderingDesc(
            new RenderTarget(msColour.Attachment(), LoadOp.Clear, clear) { Resolve = resolved.Attachment() },
            default,
            16,
            16));
        ctx.Frame.Commands.EndRendering();
        ctx.EndHeadlessFrame();

        byte[] bytes = ctx.Readback(resolved, texelBytes: 8);
        var halves = MemoryMarshal.Cast<byte, Half>(bytes);
        Assert.Equal(16 * 16 * 4, halves.Length);
        Assert.InRange((float)halves[0], clear.R - 0.01f, clear.R + 0.01f);
        Assert.InRange((float)halves[1], clear.G - 0.01f, clear.G + 0.01f);
        Assert.InRange((float)halves[2], clear.B - 0.01f, clear.B + 0.01f);
        Assert.InRange((float)halves[3], clear.A - 0.01f, clear.A + 0.01f);
    }
#endif
}
