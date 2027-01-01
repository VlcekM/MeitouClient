#if MEITOU_METAL
#pragma warning disable CA1416
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Metal;
using SharpMetal.Metal;
using SharpMetal.ObjectiveCCore;

namespace Meitou.Tests.Metal;

/// <summary>
/// Hardware regression tests for <see cref="MetalResidencySet"/> and <see cref="MetalBindlessTable"/> residency tracking across immediate
/// pre-frame release and three-frame-ring retirement on macOS 15+.
/// </summary>
public class MetalResidencySetTests
{
    /// <summary>
    /// Verifies on macOS 15+ that <see cref="MetalBindlessTable"/> attaches an <c>MTLResidencySet</c>, tracks both base textures and owned
    /// swizzled sub-mip views, removes them immediately on pre-frame release, and retains retired allocations until
    /// <see cref="MetalContext.FrameRingDepth"/> frames have completed before decrementing and disposing.
    /// </summary>
    [Fact, Slow]
    public void ResidencySetTracksBindlessTexturesAndOwnedViewsAcrossImmediateAndRingRetirement()
    {
        Assert.SkipWhen(!OperatingSystem.IsMacOSVersionAtLeast(15), "MTLResidencySet requires macOS 15+.");
        Assert.SkipWhen(Environment.GetEnvironmentVariable("MEITOU_METAL_RESIDENCY_SET") is "0" or "false",
            "MTLResidencySet explicitly disabled via MEITOU_METAL_RESIDENCY_SET.");

        ObjectiveC.LinkMetal();
        var device = MTLDevice.CreateSystemDefaultDevice();
        Assert.SkipWhen(device.NativePtr == IntPtr.Zero, "No Metal GPU available on this host.");

        var queue = device.NewCommandQueue();
        using var ctx = new MetalContext(device, queue, MTLPixelFormat.BGRA8Unorm);

        Assert.True(ctx.BindlessTable.UsesResidencySet);
        ulong baseCount = ctx.BindlessTable.ResidentAllocationCount;

        var sampler = ctx.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Linear, TextureMagFilter.Linear));
        var desc = new TextureDesc(InternalFormat.Rgba8, 32, 32, Levels: 2, Use: TextureUse.Sampled, Name: "residency test");
        var swizzle = new GpuSwizzle(GpuSwizzleComponent.R, GpuSwizzleComponent.R, GpuSwizzleComponent.R, GpuSwizzleComponent.One);

        // 1. Pre-frame (_slot < 0) registration + immediate release of both parent texture and owned swizzled sub-mip view.
        var immediateTex = ctx.CreateTexture(desc);
        var immediateView = ctx.View(immediateTex, baseLevel: 1, levels: 1, baseLayer: 0, layers: 1, GpuViewType.Texture2D, swizzle);
        uint immediateBaseIdx = ctx.BindlessTable.Register(BindlessKind.Texture2D, new SampledTexture(sampler, immediateTex.View()));
        uint immediateViewIdx = ctx.BindlessTable.Register(BindlessKind.Texture2D, new SampledTexture(sampler, immediateView));
        ctx.BindlessTable.CommitResidency();

        Assert.Equal(baseCount + 2, ctx.BindlessTable.ResidentAllocationCount);

        ctx.BindlessTable.Free(BindlessKind.Texture2D, immediateBaseIdx);
        ctx.BindlessTable.Free(BindlessKind.Texture2D, immediateViewIdx);
        ctx.ReleaseTexture(immediateTex);

        Assert.Equal(baseCount, ctx.BindlessTable.ResidentAllocationCount);

        // 2. Active-frame registration + 3-frame-ring deferred retirement: must stay resident while frames may still read it, then decrement once retired.
        ctx.BeginHeadlessFrame();
        var retiredTex = ctx.CreateTexture(desc);
        var retiredView = ctx.View(retiredTex, baseLevel: 1, levels: 1, baseLayer: 0, layers: 1, GpuViewType.Texture2D, swizzle);
        uint retiredBaseIdx = ctx.BindlessTable.Register(BindlessKind.Texture2D, new SampledTexture(sampler, retiredTex.View()));
        uint retiredViewIdx = ctx.BindlessTable.Register(BindlessKind.Texture2D, new SampledTexture(sampler, retiredView));
        ctx.EndHeadlessFrame();

        Assert.Equal(baseCount + 2, ctx.BindlessTable.ResidentAllocationCount);

        ctx.BindlessTable.Free(BindlessKind.Texture2D, retiredBaseIdx);
        ctx.BindlessTable.Free(BindlessKind.Texture2D, retiredViewIdx);
        ctx.ReleaseTexture(retiredTex);

        // Still in flight: residency set must retain both allocations until FrameRingDepth frames advance.
        Assert.Equal(baseCount + 2, ctx.BindlessTable.ResidentAllocationCount);

        for (int i = 0; i < MetalContext.FrameRingDepth; i++)
        {
            ctx.BeginHeadlessFrame();
            ctx.EndHeadlessFrame();
        }

        Assert.Equal(baseCount, ctx.BindlessTable.ResidentAllocationCount);
    }

    /// <summary>
    /// Verifies on macOS 15+ that <see cref="MetalBindlessTable"/> narrows per-encoder <see cref="MetalBindlessTable.EncoderResources"/> to
    /// GPU-written hazard-tracked targets (<c>ColourTarget | DepthTarget | Storage</c>), keeps both the parent allocation and owned swizzled view
    /// resident even when only the child view is registered, drops encoder pointers immediately on <see cref="MetalContext.ReleaseTexture"/>, and
    /// retains residency-set allocations until <see cref="MetalContext.FrameRingDepth"/> frames complete.
    /// </summary>
    [Fact, Slow]
    public void ResidencySetNarrowsEncoderUseResourcesToGpuWrittenTargetsAndKeepsViewParentResident()
    {
        Assert.SkipWhen(!OperatingSystem.IsMacOSVersionAtLeast(15), "MTLResidencySet requires macOS 15+.");
        Assert.SkipWhen(Environment.GetEnvironmentVariable("MEITOU_METAL_RESIDENCY_SET") is "0" or "false",
            "MTLResidencySet explicitly disabled via MEITOU_METAL_RESIDENCY_SET.");

        ObjectiveC.LinkMetal();
        var device = MTLDevice.CreateSystemDefaultDevice();
        Assert.SkipWhen(device.NativePtr == IntPtr.Zero, "No Metal GPU device available on this host.");

        var queue = device.NewCommandQueue();
        using var ctx = new MetalContext(device, queue, MTLPixelFormat.BGRA8Unorm);

        Assert.True(ctx.BindlessTable.UsesResidencySet);
        ulong baseAllocs = ctx.BindlessTable.ResidentAllocationCount;
        int baseHazards = ctx.BindlessTable.EncoderResources.Length;

        var sampler = ctx.Samplers.Get(SamplerDesc.Clamped(TextureMinFilter.Linear, TextureMagFilter.Linear));
        var swizzle = new GpuSwizzle(GpuSwizzleComponent.R, GpuSwizzleComponent.R, GpuSwizzleComponent.R, GpuSwizzleComponent.One);

        // Static sampled textures: first registered directly, second registered ONLY via an owned swizzled sub-mip view (parent never registered).
        var staticTex = ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba8, 32, 32, Levels: 1,
            Use: TextureUse.Sampled | TextureUse.TransferDst, Name: "residency static"));
        var parentOnlyViaView = ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba8, 32, 32, Levels: 2,
            Use: TextureUse.Sampled | TextureUse.TransferDst, Name: "residency static view-only"));
        var ownedSubView = ctx.View(parentOnlyViaView, baseLevel: 1, levels: 1, baseLayer: 0, layers: 1, GpuViewType.Texture2D, swizzle);

        uint staticIdx = ctx.BindlessTable.Register(BindlessKind.Texture2D, new SampledTexture(sampler, staticTex.View()));
        uint viewOnlyIdx = ctx.BindlessTable.Register(BindlessKind.Texture2D, new SampledTexture(sampler, ownedSubView));
        ctx.BindlessTable.CommitResidency();

        Assert.Equal(baseAllocs + 3, ctx.BindlessTable.ResidentAllocationCount);
        var encoderAfterStatic = ctx.BindlessTable.EncoderResources;
        Assert.Equal(baseHazards, encoderAfterStatic.Length);
        Assert.False(encoderAfterStatic.Contains(ctx.ViewTexture(staticTex.View()).NativePtr));
        Assert.False(encoderAfterStatic.Contains(ctx.ViewTexture(ownedSubView).NativePtr));

        // GPU-written bindless targets (colour, depth, storage) must appear in both the residency set and per-encoder EncoderResources.
        var colourTarget = ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba8, 32, 32, Levels: 1,
            Use: TextureUse.ColourTarget | TextureUse.Sampled, Name: "residency colour target"));
        var depthTarget = ctx.CreateTexture(new TextureDesc(InternalFormat.DepthComponent32F, 32, 32, Levels: 1,
            Use: TextureUse.DepthTarget | TextureUse.Sampled, Name: "residency depth target"));
        var storageTarget = ctx.CreateTexture(new TextureDesc(InternalFormat.Rgba8, 32, 32, Levels: 1,
            Use: TextureUse.Storage | TextureUse.Sampled, Name: "residency storage target"));

        uint colourIdx = ctx.BindlessTable.Register(BindlessKind.Texture2D, new SampledTexture(sampler, colourTarget.View()));
        uint depthIdx = ctx.BindlessTable.Register(BindlessKind.Texture2D, new SampledTexture(sampler, depthTarget.View()));
        uint storageIdx = ctx.BindlessTable.Register(BindlessKind.Texture2D, new SampledTexture(sampler, storageTarget.View()));
        ctx.BindlessTable.CommitResidency();

        Assert.Equal(baseAllocs + 6, ctx.BindlessTable.ResidentAllocationCount);
        var encoderAfterTargets = ctx.BindlessTable.EncoderResources;
        Assert.Equal(baseHazards + 3, encoderAfterTargets.Length);
        Assert.True(encoderAfterTargets.Contains(ctx.ViewTexture(colourTarget.View()).NativePtr));
        Assert.True(encoderAfterTargets.Contains(ctx.ViewTexture(depthTarget.View()).NativePtr));
        Assert.True(encoderAfterTargets.Contains(ctx.ViewTexture(storageTarget.View()).NativePtr));

        // Enter active-frame ring retirement, then free and release all 5 test textures.
        ctx.BeginHeadlessFrame();
        ctx.EndHeadlessFrame();

        ctx.BindlessTable.Free(BindlessKind.Texture2D, staticIdx);
        ctx.BindlessTable.Free(BindlessKind.Texture2D, viewOnlyIdx);
        ctx.BindlessTable.Free(BindlessKind.Texture2D, colourIdx);
        ctx.BindlessTable.Free(BindlessKind.Texture2D, depthIdx);
        ctx.BindlessTable.Free(BindlessKind.Texture2D, storageIdx);

        ctx.ReleaseTexture(staticTex);
        ctx.ReleaseTexture(parentOnlyViaView);
        ctx.ReleaseTexture(colourTarget);
        ctx.ReleaseTexture(depthTarget);
        ctx.ReleaseTexture(storageTarget);

        // Forget immediately drops released targets from per-encoder useResources while the residency set keeps them for in-flight frames.
        Assert.Equal(baseHazards, ctx.BindlessTable.EncoderResources.Length);
        Assert.Equal(baseAllocs + 6, ctx.BindlessTable.ResidentAllocationCount);

        for (int i = 0; i < MetalContext.FrameRingDepth; i++)
        {
            ctx.BeginHeadlessFrame();
            ctx.EndHeadlessFrame();
        }

        Assert.Equal(baseAllocs, ctx.BindlessTable.ResidentAllocationCount);
    }
}
#pragma warning restore CA1416
#endif
