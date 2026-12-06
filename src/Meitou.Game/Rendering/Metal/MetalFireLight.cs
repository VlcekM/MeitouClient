#if MEITOU_METAL
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Particles;
using Meitou.Game.Rendering.Post;

namespace Meitou.Game.Rendering.Metal;

/// <summary>
/// The fire's light for the composite on Metal, as <see cref="FireLight"/> on Vulkan (docs/render-post.md "Colour, night and particles"): the
/// frame's fire draws again (<see cref="ParticleRenderer.DrawFireLight"/>) into a target of their own at the scene's size. Not run on a Mac yet.
/// </summary>
sealed class MetalFireLight(MetalContext ctx) : IDisposable
{
    /// <summary>
    /// The fire's light: each flame's brightest channel as drawn, summed (red, 16-bit float, the scene's size); made with the first fire in view.
    /// </summary>
    GpuTexture? _light;

    /// <summary>
    /// Draws this frame's fire into the target, tested against the scene's depth as its colour was, and returns it; null with no fire in view, or
    /// with the game's clamp, which has no curve to keep the fire out of.
    /// </summary>
    public GpuTexture? Run(ParticleRenderer? particles, PostOptions options, bool haveScene, int width, int height)
    {
        if (options.ToneMapUsed == ToneMapOperator.Clamp || !haveScene || particles is not { HasFire: true }) return null;

        var light = EnsureTarget(width, height);
        var targets = PassTargets.Of(light, ctx.Depth);
        targets = targets with { Colour = targets.Colour with { Load = LoadOp.Clear, Clear = default } };
        var cmd = (MetalCommandList)ctx.BeginNative("fire light");
        cmd.BeginRendering(targets.Rendering);
        var state = DrawState.For(targets.Formats, ctx.DepthClamp, depthTest: true, depthWrite: false, compare: DepthConvention.SceneCompare,
            mask: ColorMask.R);
        ctx.BeginHostPass(cmd, targets, state);
        particles.DrawFireLight();
        cmd.EndRendering();
        ctx.EndHostPass(cmd);
        ctx.EndNative(cmd);

        return light;
    }

    /// <summary>
    /// The target at the scene's size (made again when that changed).
    /// </summary>
    GpuTexture EnsureTarget(int width, int height)
    {
        if (_light is { } made && made.Desc.Width == width && made.Desc.Height == height) return made;

        _light?.Dispose();
        return _light = ctx.CreateTexture(new TextureDesc(InternalFormat.R16F, width, height, Use: TextureUse.ColourTarget | TextureUse.Sampled,
            Name: "fire light"));
    }

    /// <summary>
    /// Releases the target.
    /// </summary>
    public void Dispose() => _light?.Dispose();
}
#endif
