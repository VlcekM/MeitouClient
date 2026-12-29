using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Post;
#if MEITOU_METAL
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Metal;
using Meitou.Game.Rendering.Overlays;
using SharpMetal.Metal;
using SharpMetal.ObjectiveCCore;
#endif

namespace Meitou.Tests.Metal;

/// <summary>
/// Regression tests for macOS Metal HDR / EDR tone clamping, half-float RGBA8 quantization, and headless <see cref="InternalFormat.Rgba16F"/> readback.
/// </summary>
public class MetalHdrEdrTests
{
    /// <summary>
    /// Verifies <see cref="PostOptions.EdrToneFor"/> keeps highlights within live EDR headroom across automatic/manual paper white and SDR fallback.
    /// </summary>
    [Fact]
    public void EdrToneForClampsHighlightsAndPaperWhiteToLiveHeadroom()
    {
        // Automatic paper white (below HdrPaperAuto) maps system SDR white to 1.0 and uses live headroom when below peak/200.
        var (autoPeak, autoScale) = PostOptions.EdrToneFor(headroom: 4f, peakNits: 1000f, paperNits: 0f);
        Assert.Equal(1f, autoScale, 4);
        Assert.Equal(MathF.Pow(4f, 1f / 2.2f), autoPeak, 4);
        Assert.Equal(4f, MathF.Pow(autoPeak, 2.2f) * autoScale, 3);

        // User peak lower than live headroom caps the highlight ratio to peak/200.
        var (cappedPeak, cappedScale) = PostOptions.EdrToneFor(headroom: 4f, peakNits: 500f, paperNits: 0f);
        Assert.Equal(1f, cappedScale, 4);
        Assert.Equal(MathF.Pow(2.5f, 1f / 2.2f), cappedPeak, 4);

        // Manual paper white scales SDR reference white relative to 200 nits while keeping peak * paperScale <= headroom.
        var (brightPeak, brightScale) = PostOptions.EdrToneFor(headroom: 4f, peakNits: 1000f, paperNits: 300f);
        Assert.Equal(1.5f, brightScale, 4);
        Assert.Equal(4f, MathF.Pow(brightPeak, 2.2f) * brightScale, 3);

        var (dimPeak, dimScale) = PostOptions.EdrToneFor(headroom: 4f, peakNits: 1000f, paperNits: 100f);
        Assert.Equal(0.5f, dimScale, 4);
        Assert.Equal(4f, MathF.Pow(dimPeak, 2.2f) * dimScale, 3);

        // Headroom of 1.0 (or below) disables the HDR shoulder cleanly.
        var (sdrPeak, sdrScale) = PostOptions.EdrToneFor(headroom: 1f, peakNits: 1000f, paperNits: 0f);
        Assert.Equal(0f, sdrPeak);
        Assert.Equal(1f, sdrScale, 4);

        // High manual paper white above live headroom clamps paperScale to headroom with zero HDR highlight headroom left.
        var (clampedPeak, clampedScale) = PostOptions.EdrToneFor(headroom: 2f, peakNits: 1000f, paperNits: 500f);
        Assert.Equal(2f, clampedScale, 4);
        Assert.Equal(0f, clampedPeak);
    }

    /// <summary>
    /// Verifies <see cref="FramebufferCapture.ConvertHalfRgba"/> clamps out-of-range, negative, and NaN half-floats and rounds mid-tones to RGBA8.
    /// </summary>
    [Fact]
    public void ConvertHalfRgbaClampsOutOfRangeAndQuantizesMidTones()
    {
        Half[] input =
        [
            (Half)2.5f, (Half)0.5f, (Half)(-0.25f), (Half)1.0f,
            (Half)0.0f, Half.NaN, (Half)0.25f, (Half)0.75f,
            Half.PositiveInfinity, Half.NegativeInfinity, (Half)(-0.0f), (Half)(1f / 255f),
        ];

        byte[] rgba8 = FramebufferCapture.ConvertHalfRgba(input);
        Assert.Equal([255, 128, 0, 255, 0, 0, 64, 191, 255, 0, 0, 1], rgba8);
    }

#if MEITOU_METAL
    /// <summary>
    /// Verifies <see cref="MetalContext.Readback(GpuTexture)"/> reads an <see cref="InternalFormat.Rgba16F"/> texture at 8 bytes per texel
    /// and quantizes it to clamped RGBA8 bytes on a headless Metal device.
    /// </summary>
    [Fact]
    [Slow]
    public void ReadbackQuantizesRgba16FHalfFloatTextureOnHeadlessMetal()
    {
        ObjectiveC.LinkMetal();
        var device = MTLDevice.CreateSystemDefaultDevice();
        Assert.SkipWhen(device.NativePtr == IntPtr.Zero, "No Metal GPU device available.");

        var queue = device.NewCommandQueue();
        using var ctx = new MetalContext(device, queue, MTLPixelFormat.RGBA16Float);

        Half[] texels =
        [
            (Half)2.5f, (Half)0.5f, (Half)(-0.25f), (Half)1.0f,
            (Half)0.0f, Half.NaN, (Half)0.25f, (Half)0.75f,
        ];
        GpuTexture texture;
        using (var upload = ctx.Uploads.Begin())
        {
            texture = upload.Create(new TextureDesc(InternalFormat.Rgba16F, 2, 1,
                Use: TextureUse.Sampled | TextureUse.TransferSrc | TextureUse.TransferDst, Name: "hdr readback test"));
            upload.Write(texture, 0, 0, new PixelRect(0, 0, 2, 1), MemoryMarshal.AsBytes(texels.AsSpan()));
        }

        try
        {
            ctx.WaitForGpu();
            byte[] rgba8 = ctx.Readback(texture);
            Assert.Equal([255, 128, 0, 255, 0, 0, 64, 191], rgba8);
        }
        finally
        {
            texture.Dispose();
        }
    }

    /// <summary>
    /// Verifies <see cref="MetalContext.ClearTarget"/> clears a newly allocated lossless-compressed 64×64 <see cref="InternalFormat.Rgba16F"/>
    /// target before an alpha-blended <see cref="LoadOp.Load"/> <see cref="DebugOverlay"/> draw (without the clear, Apple Silicon compressed
    /// private <c>RGBA16Float</c> textures start as <c>(NaN, 0, NaN, NaN)</c> and leave only the green channel).
    /// </summary>
    [Fact]
    [Slow]
    public void ClearTargetPreventsCompressedRgba16FNaNPoisonDuringOverlayBlend()
    {
        ObjectiveC.LinkMetal();
        var device = MTLDevice.CreateSystemDefaultDevice();
        Assert.SkipWhen(device.NativePtr == IntPtr.Zero, "No Metal GPU device available.");

        var queue = device.NewCommandQueue();
        using var ctx = new MetalContext(device, queue, MTLPixelFormat.RGBA16Float);
        using var overlay = DebugOverlay.TryCreate(ctx);
        Assert.SkipWhen(overlay is null, "No system monospace font available for DebugOverlay.");

        using var target = ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba16F, 64, 64,
            Use: TextureUse.ColourTarget | TextureUse.Sampled, Name: "hdr clear target test"));

        ctx.BeginHeadlessFrame();
        ctx.ClearTarget(target);
        overlay.Target = target;
        overlay.Rect(0, 0, 64, 64, new Vector4(0.8f, 0.4f, 0.2f, 1f));
        overlay.Flush(64, 64);
        ctx.EndHeadlessFrame();

        byte[] rgba8 = ctx.Readback(target);
        int center = (32 * 64 + 32) * 4;
        Assert.True(rgba8[center] > 190, $"Expected R > 190, got {rgba8[center]}");
        Assert.True(rgba8[center + 1] > 90, $"Expected G > 90, got {rgba8[center + 1]}");
        Assert.True(rgba8[center + 2] > 40, $"Expected B > 40, got {rgba8[center + 2]}");
        Assert.Equal(255, rgba8[center + 3]);
    }
#endif
}
