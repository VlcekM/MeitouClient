using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Particles;
using InternalFormat = Meitou.Game.Rendering.Gpu.InternalFormat;
using Target2D = Meitou.Game.Rendering.Post.PostProcess.Target2D;

namespace Meitou.Game.Rendering.Post;

/// <summary>
/// The fire's light for the composite (docs/render-post.md "Colour, night and particles"): the frame's fire draws again
/// (<see cref="ParticleRenderer.DrawFireLight"/>) into a target of their own at the render size, so the composite knows how much of a pixel's
/// light is fire and keeps that share out of the Meitou tone curve. The fire itself stays in the scene, where the upscaler and the bloom read it.
/// </summary>
sealed class FireLight(PostProcess post)
{
    /// <summary>
    /// The fire's light: each flame's brightest channel as drawn, summed (red, 16-bit float, the render size); made with the first fire in view.
    /// </summary>
    Target2D? _light;

    /// <summary>
    /// Timestamp (<see cref="Environment.TickCount64"/>) of the last frame a fire was drawn.
    /// </summary>
    long _lastUsedMs;

    /// <summary>
    /// This frame's light, or null: no fire in view, or the game's clamp, which has no curve to keep the fire out of.
    /// </summary>
    public Target2D? Now { get; private set; }

    /// <summary>
    /// Draws this frame's fire into <see cref="Now"/>, tested against the scene's depth as its colour was. Before the upscaler, which leaves the
    /// scene's depth behind.
    /// </summary>
    public void Run()
    {
        Now = null;
        if (post.Options.ToneMapUsed == ToneMapOperator.Clamp || !post.HaveScene) return;
        if (post.Particles is not { HasFire: true } particles || post.SceneDepthTarget is not { } depth) return;

        _lastUsedMs = Environment.TickCount64;
        var light = EnsureTarget();
        post.CloseSegment();

        var targets = PassTargets.Of(light.Texture, depth.Texture);
        targets = targets with { Colour = targets.Colour with { Load = LoadOp.Clear, Clear = default } };
        var cmd = post.Gpu.BeginNative("fire light");
        cmd.BeginRendering(targets.Rendering);
        var state = DrawState.For(targets.Formats, post.Gpu.Device.DepthClamp, depthTest: true, depthWrite: false,
            compare: DepthConvention.SceneCompare, mask: ColorMask.R);
        post.Gpu.BeginHostPass((CommandList)cmd, targets, state);
        particles.DrawFireLight(post.SoftParticleDepth(1));
        cmd.EndRendering();
        post.Gpu.EndHostPass(cmd);
        post.Gpu.EndNative(cmd);

        post.Stamp("fire light");
        Now = light;
    }

    /// <summary>
    /// The target at the render size (made again when that changed). A storage image where the format can be one, for the rooms' gain
    /// (<see cref="MergedKernels.InteriorGain"/>).
    /// </summary>
    Target2D EnsureTarget()
    {
        if (_light is { } made && made.Width == post.RenderWidth && made.Height == post.RenderHeight) return made;

        _light?.Texture.Dispose();   // released after the frames in flight
        using var batch = post.Gpu.Uploads.Begin();
        return _light = post.Make(batch, post.RenderWidth, post.RenderHeight, InternalFormat.R16F, TextureMinFilter.Linear, "post fire light",
            storage: true);
    }

    /// <summary>
    /// Frees the target.
    /// </summary>
    public void Free()
    {
        _light?.Texture.Dispose();
        _light = null;
        Now = null;
    }

    /// <summary>
    /// Frees the target when no fire has been drawn for more than <paramref name="idleMs"/> milliseconds.
    /// </summary>
    public void ReleaseIfIdle(long now, long idleMs)
    {
        if (_light is not null && now - _lastUsedMs > idleMs) Free();
    }
}
