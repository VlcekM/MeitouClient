using System.Runtime.CompilerServices;
using Meitou.Game.Host;
using Meitou.Game.Rendering.Post;
#if MEITOU_METAL
using System.Numerics;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Metal;
using SharpMetal.Metal;
using SharpMetal.ObjectiveCCore;
#endif

namespace Meitou.Tests.Metal;

/// <summary>
/// Regression tests for shared tiled screenshot stitching (<see cref="GameScreenshots.TileGuard"/> / <see cref="GameScreenshots.BlitTile"/>),
/// GPU-pinned exposure holding (<see cref="PostComposite.HoldExposure"/>), and non-permanent MetalFX resolution rejection.
/// </summary>
public class MetalHighResShotsTests
{
    /// <summary>
    /// Verifies <see cref="GameScreenshots.TileGuard"/> clamps small dimensions to 16 px and uses an eighth of the shorter side above that.
    /// </summary>
    [Fact]
    public void TileGuardClampsMinimumAndUsesEighthOfShorterSide()
    {
        Assert.Equal(16, GameScreenshots.TileGuard(64, 64));
        Assert.Equal(16, GameScreenshots.TileGuard(128, 256));
        Assert.Equal(135, GameScreenshots.TileGuard(1920, 1080));
        Assert.Equal(135, GameScreenshots.TileGuard(1080, 1920));
    }

    /// <summary>
    /// Verifies <see cref="GameScreenshots.BlitTile"/> crops guard bands cleanly into a 2×2 stitched RGBA8 image with zero stride bleed.
    /// </summary>
    [Fact]
    public void BlitTileStitchesTwoByTwoGridWithoutGuardBleed()
    {
        const int tileW = 4, tileH = 3, guard = 2;
        int paddedW = tileW + 2 * guard;
        int paddedH = tileH + 2 * guard;
        int fullW = tileW * 2;
        int fullH = tileH * 2;
        var picture = new byte[fullW * fullH * 4];

        for (int row = 0; row < 2; row++)
        {
            for (int col = 0; col < 2; col++)
            {
                var tile = new byte[paddedW * paddedH * 4];
                byte tileTag = (byte)(10 + row * 2 + col);

                for (int y = 0; y < paddedH; y++)
                {
                    for (int x = 0; x < paddedW; x++)
                    {
                        bool inGuard = x < guard || x >= guard + tileW || y < guard || y >= guard + tileH;
                        int idx = (y * paddedW + x) * 4;
                        tile[idx] = inGuard ? (byte)255 : tileTag;
                        tile[idx + 1] = inGuard ? (byte)0 : (byte)(x - guard);
                        tile[idx + 2] = inGuard ? (byte)255 : (byte)(y - guard);
                        tile[idx + 3] = 255;
                    }
                }

                GameScreenshots.BlitTile(tile, paddedW, guard, picture, fullW, col * tileW, row * tileH, tileW, tileH);
            }
        }

        for (int y = 0; y < fullH; y++)
        {
            for (int x = 0; x < fullW; x++)
            {
                int col = x / tileW;
                int row = y / tileH;
                byte expectedTag = (byte)(10 + row * 2 + col);
                int idx = (y * fullW + x) * 4;
                Assert.Equal(expectedTag, picture[idx]);
                Assert.Equal((byte)(x % tileW), picture[idx + 1]);
                Assert.Equal((byte)(y % tileH), picture[idx + 2]);
                Assert.Equal(255, picture[idx + 3]);
            }
        }
    }

    /// <summary>
    /// Verifies <see cref="PostComposite.HoldExposure"/> holds exposure for the exact frame count and resumes adaptation once exhausted.
    /// </summary>
    [Fact]
    public void PostCompositeHoldExposurePinsExactFrameCount()
    {
        var composite = (PostComposite)RuntimeHelpers.GetUninitializedObject(typeof(PostComposite));
        Assert.False(composite.ConsumeExposureHold());

        composite.HoldExposure(3);
        Assert.True(composite.ConsumeExposureHold());
        Assert.True(composite.ConsumeExposureHold());
        Assert.True(composite.ConsumeExposureHold());
        Assert.False(composite.ConsumeExposureHold());

        composite.HoldExposure(-4);
        Assert.False(composite.ConsumeExposureHold());
    }

#if MEITOU_METAL
    /// <summary>
    /// Verifies <see cref="MetalFxUpscaler.ExceedsScaleRatio"/> rejects ratios above 2.6× while permitting all valid presets (0.40–1.0).
    /// </summary>
    [Fact]
    public void MetalFxUpscalerExceedsScaleRatioRejectsBelowFortyPercent()
    {
        Assert.False(MetalFxUpscaler.ExceedsScaleRatio(1920, 1080, 1920, 1080));
        Assert.False(MetalFxUpscaler.ExceedsScaleRatio(1286, 724, 1920, 1080));
        Assert.False(MetalFxUpscaler.ExceedsScaleRatio(768, 432, 1920, 1080));
        Assert.True(MetalFxUpscaler.ExceedsScaleRatio(640, 360, 1920, 1080));
        Assert.True(MetalFxUpscaler.ExceedsScaleRatio(1000, 1000, 2601, 1000));
        Assert.True(MetalFxUpscaler.ExceedsScaleRatio(1000, 1000, 1000, 2601));
    }

    /// <summary>
    /// Verifies an unsupported ratio in <see cref="MetalFxUpscaler.Dispatch"/> falls back via <c>_rejectedSize</c> without latching permanent
    /// failure, so a subsequent valid 640×360 → 960×540 dispatch succeeds on the same upscaler instance.
    /// </summary>
    [Fact]
    [Slow]
    public void MetalFxUpscalerOversizedDispatchFallsBackWithoutPermanentFailure()
    {
        ObjectiveC.LinkMetal();
        var device = MTLDevice.CreateSystemDefaultDevice();
        Assert.SkipWhen(device.NativePtr == IntPtr.Zero, "No Metal GPU device available.");

        var queue = device.NewCommandQueue();
        using var ctx = new MetalContext(device, queue, MTLPixelFormat.BGRA8Unorm);
        using var upscaler = MetalFxUpscaler.TryCreate(ctx);
        Assert.SkipWhen(upscaler is null, "MetalFX framework unavailable.");

        using var colour = ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba16F, 640, 360,
            Use: TextureUse.ColourTarget | TextureUse.Sampled, Name: "mfx test colour"));
        using var depth = ctx.CreateTexture(new TextureDesc(InternalFormat.DepthComponent24, 640, 360,
            Use: TextureUse.DepthTarget | TextureUse.Sampled, Name: "mfx test depth"));
        using var motion = ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba16F, 640, 360,
            Use: TextureUse.ColourTarget | TextureUse.Sampled, Name: "mfx test motion"));
        using var reactive = ctx.CreateTexture(new TextureDesc(InternalFormat.R32F, 640, 360,
            Use: TextureUse.ColourTarget | TextureUse.Sampled, Name: "mfx test reactive"));
        using var output = ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba16F, 960, 540,
            Use: TextureUse.ColourTarget | TextureUse.Sampled | TextureUse.Storage, Name: "mfx test output", Private: true));

        ctx.BeginHeadlessFrame();
        try
        {
            var rejected = new UpscaleInputs
            {
                Colour = colour,
                Depth = depth,
                Motion = motion,
                Reactive = reactive,
                Output = output,
                RenderWidth = 200,
                RenderHeight = 200,
                DisplayWidth = 960,
                DisplayHeight = 540,
                JitterPixels = Vector2.Zero,
                Near = 0.5f,
                Far = 1000f,
                FieldOfView = 1f,
                DeltaSeconds = 1f / 60f,
                Sharpness = 0f,
                Reset = true,
            };
            Assert.False(upscaler.Dispatch(rejected));
            Assert.False(upscaler.Dispatch(rejected));

            var valid = rejected with { RenderWidth = 640, RenderHeight = 360 };
            Assert.True(upscaler.Dispatch(valid));
        }
        finally
        {
            ctx.EndHeadlessFrame();
        }
    }

    /// <summary>
    /// Verifies <see cref="MetalUpscaling.BeginOffscreenCapture"/> forces full target resolution (<c>RenderScale = 1</c>,
    /// <c>StretchPicture = false</c>, <c>FixedSceneSize = null</c>) when no upscaler is active under half-scale Retina stretching, restores the
    /// prior context state on disposal, and preserves the active render scale when an upscaler (TAA) is enabled.
    /// </summary>
    [Fact]
    [Slow]
    public void DisabledUpscalerHalfScaleForcesFullResolutionDuringOffscreenCaptureAndRestoresAfterwards()
    {
        ObjectiveC.LinkMetal();
        var device = MTLDevice.CreateSystemDefaultDevice();
        Assert.SkipWhen(device.NativePtr == IntPtr.Zero, "No Metal GPU device available.");

        var queue = device.NewCommandQueue();
        using var ctx = new MetalContext(device, queue, MTLPixelFormat.BGRA8Unorm);
        using var taa = new PostTaa(ctx);
        var config = new UserConfig { MetalUseUpscaling = false, MetalRetinaResolution = false, MetalRenderDivisor = 2 };
        var upscaling = new MetalUpscaling(config, ctx, taa, metalFx: null, metalFxSpatial: null,
            fullScreen: () => false, backingScale: () => 2f, screenPixels: () => (2560, 1440));

        upscaling.Start(MetalUpscalerMode.Disabled);
        Assert.True(ctx.StretchPicture);
        Assert.Equal(0.5f, ctx.RenderScale);

        using (upscaling.BeginOffscreenCapture())
        {
            Assert.False(ctx.StretchPicture);
            Assert.Null(ctx.FixedSceneSize);
            Assert.Equal(1f, ctx.RenderScale);

            ctx.BeginOffscreenFrame(2560, 1440);
            ctx.EndHeadlessFrame();
            Assert.Equal(2560, ctx.SceneWidth);
            Assert.Equal(1440, ctx.SceneHeight);
        }

        Assert.True(ctx.StretchPicture);
        Assert.Equal(0.5f, ctx.RenderScale);

        upscaling.SetPreset(7);
        Assert.Equal(MetalUpscalerMode.Taa, upscaling.Mode);
        Assert.Equal(0.5f, ctx.RenderScale);

        using (upscaling.BeginOffscreenCapture())
        {
            Assert.False(ctx.StretchPicture);
            Assert.Null(ctx.FixedSceneSize);
            Assert.Equal(0.5f, ctx.RenderScale);

            ctx.BeginOffscreenFrame(2560, 1440);
            ctx.EndHeadlessFrame();
            Assert.Equal(1280, ctx.SceneWidth);
            Assert.Equal(720, ctx.SceneHeight);
        }

        Assert.Equal(0.5f, ctx.RenderScale);
        Assert.False(ctx.StretchPicture);
    }
#endif
}
