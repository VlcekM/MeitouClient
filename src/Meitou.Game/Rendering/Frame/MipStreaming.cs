using System.Numerics;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// Which top mip levels of a texture the picture can never sample, from how near the texture is used (docs/renderer-native.md 8.12).
/// A sampled level is the footprint of a pixel in texels, log2, taken from its short axis under anisotropic filtering (the sampler divides the long
/// axis by a whole number of taps, which can take up to one level below the short axis). The footprint of one
/// pixel on a surface at distance <c>d</c> is at least <c>d cos^2(a) / f</c> (<c>f</c> the focal length in pixels, <c>a</c> the angle from the
/// view axis to the screen's corner; the surface may be tilted, which stretches only the long axis) in world units, and one texel of an
/// <c>N</c>-texel texture spans <c>k / N</c> of them (<c>k</c>: <see cref="MeshTexelScale"/>, times the instance's scale, over the material's
/// tiling). So the level is at least <c>log2(d cos^2(a) N / (f k)) + bias</c>: with <c>need = d / k</c> that is
/// <c>log2(need * <see cref="PixelsPerDistance"/> * N) + bias</c>, and a texture whose use never gets below that can lose that many top levels
/// (less <see cref="Margin"/>, two levels: one for the tap rounding, one for the 2x2 derivative estimate, the triangles stretched more than the
/// part's
/// <see cref="MeshTexelScale"/> and the time a finer image takes to arrive). The levels below
/// are sampled as before: the bottom levels of a mip chain do not depend on the top ones, so the picture is the same.
/// </summary>
public sealed class MipStreaming
{
    /// <summary>
    /// Levels held back against the bound: the anisotropic tap rounding (up to 1), derivative estimates that differ from the exact footprint, the
    /// few triangles more stretched than the part's texel scale, and an approaching object has to be refined before it needs to be.
    /// </summary>
    public const float Margin = 1.5f;

    /// <summary>
    /// Never drop to a top level whose larger side is smaller than this (also keeps the level the normal-map swizzle test reads, the first within
    /// 256, in the chain).
    /// </summary>
    public const int MinSize = 512;

    /// <summary>
    /// Off until the owner tells the camera (<see cref="SetView"/>): no level is dropped.
    /// </summary>
    public bool Enabled { get; private set; }

    /// <summary>
    /// Lower bound of a pixel's footprint per unit of distance (world units), over the whole screen.
    /// </summary>
    public float PixelsPerDistance { get; private set; }

    /// <summary>
    /// The sampler's LOD bias in effect (an upscaler lowers every level).
    /// </summary>
    public float Bias { get; private set; }

    /// <summary>
    /// Extra levels dropped (the memory guard under pressure).
    /// </summary>
    public int Extra { get; set; }

    /// <summary>
    /// Enables a smaller top mip and narrows the sampling margin on memory-constrained devices.
    /// </summary>
    internal bool Compact { get; set; }

    /// <summary>
    /// Takes the view the textures are seen through: the pixels per unit of distance at the picture's corner for <paramref name="fieldOfView"/>, and
    /// the sampler bias in effect.
    /// </summary>
    /// <param name="height">Height in pixels of the picture the scene is drawn into (the render size, before an upscaler).</param>
    /// <param name="lodBias">
    /// The sampler bias the upscaler adds (<c>GpuContext.LodBias</c>); with the display size instead of the render size, without the part from the
    /// render scale.
    /// </param>
    public void SetView(int width, int height, float fieldOfView, float lodBias)
    {
        float tanV = MathF.Tan(fieldOfView * 0.5f), tanH = tanV * width / Math.Max(height, 1);
        float focal = height / (2 * tanV);
        float cos2 = 1 / (1 + tanV * tanV + tanH * tanH);   // cos^2 of the angle to the corner: tan^2 = tanV^2 + tanH^2
        PixelsPerDistance = cos2 / focal;

        // The sampler adds -0.25 on NVIDIA with anisotropic filtering (Samplers.cs); counted everywhere.
        Bias = Math.Min(lodBias, 0) - 0.25f;
        Enabled = height > 0 && float.IsFinite(PixelsPerDistance);
    }

    /// <summary>
    /// How many top levels a texture of <paramref name="width"/> x <paramref name="height"/> texels (as in its file) can do without, at most.
    /// </summary>
    public int Drop(int width, int height, float need) => Drop(width, height, need, Enabled, PixelsPerDistance, Bias, Extra, Compact);

    /// <summary>
    /// <see cref="Drop(int, int, float)"/> with the view's state passed in: 0 when off, when <paramref name="need"/> is not a positive number or the
    /// texture is at most <see cref="MinSize"/>; never more levels than leave <see cref="MinSize"/>.
    /// </summary>
    public static int Drop(int width, int height, float need, bool enabled, float pixelsPerDistance, float bias, int extra)
        => Drop(width, height, need, enabled, pixelsPerDistance, bias, extra, compact: false);

    /// <summary>
    /// Computes the mip target with the memory tier captured when the load was queued.
    /// </summary>
    internal static int Drop(int width, int height, float need, bool enabled, float pixelsPerDistance, float bias, int extra, bool compact)
    {
        if (!enabled || !float.IsFinite(need) || need <= 0) return 0;

        int n = Math.Min(width, height);
        int minSize = compact ? WorldTextureCache.LeanSize : MinSize;
        if (n <= minSize) return 0;

        double level = Math.Log2((double)pixelsPerDistance * need * n) + Math.Min(bias, 0) - (compact ? 1f : Margin);
        int drop = (int)Math.Floor(level) + extra;
        int most = (int)Math.Log2(Math.Max(Math.Max(width, height), 1)) - (int)Math.Log2(minSize);
        return Math.Clamp(drop, 0, Math.Max(most, 0));
    }

    /// <summary>
    /// Maximum top mip levels an off-screen texture at omnidirectional distance <paramref name="need"/> can drop while remaining sharp on the very
    /// first frame of an instant 180° camera turn (uses a tighter 0.75-mip safety margin and 128-texel floor for far-away textures).
    /// </summary>
    internal int SpinSafeDrop(int width, int height, float need)
    {
        if (!Enabled || !float.IsFinite(need) || need <= 0) return 0;

        const int spinMinSize = 128;
        int n = Math.Min(width, height);
        if (n <= spinMinSize) return 0;

        double level = Math.Log2((double)PixelsPerDistance * need * n) + Math.Min(Bias, 0) - (Compact ? 0.5f : 0.75f);
        int drop = (int)Math.Floor(level) + Extra;
        int most = (int)Math.Log2(Math.Max(Math.Max(width, height), 1)) - (int)Math.Log2(spinMinSize);
        return Math.Clamp(drop, 0, Math.Max(most, 0));
    }

    /// <summary>
    /// Cosine of the 100.4° half-angle (201° total front hemisphere) used for off-camera texture pre-warming, leaving a ~55–60° invisible safety
    /// wing past both screen edges so textures finish refining off-camera before entering view.
    /// </summary>
    const float PrewarmCos = -0.18f;

    /// <summary>
    /// Radius in world units (8 m) around the camera kept sharp in all 360° regardless of facing direction.
    /// </summary>
    internal const float CloseBubble = 80f;

    /// <summary>
    /// Cosine of the 5° yaw rotation threshold that triggers an immediate off-camera pre-warm rescan.
    /// </summary>
    internal const float TurnRescanCos = 0.996f;

    /// <summary>
    /// Whether a bounding sphere at <paramref name="centre"/> with <paramref name="radius"/> overlaps the 201° off-camera pre-warm hemisphere
    /// around <paramref name="eye"/> facing <paramref name="forward"/> (normalized horizontal XZ), or lies within <see cref="CloseBubble"/>.
    /// </summary>
    internal static bool InPrewarmHemisphere(Vector3 centre, float radius, Vector3 eye, Vector2 forward)
    {
        if (forward.LengthSquared() < 0.25f) return true;

        float dx = centre.X - eye.X, dz = centre.Z - eye.Z;
        float distSq = dx * dx + dz * dz;
        float close = radius + CloseBubble;
        if (distSq <= close * close) return true;

        return dx * forward.X + dz * forward.Y >= PrewarmCos * MathF.Sqrt(distSq) - radius;
    }

    /// <summary>
    /// Whether <paramref name="current"/> rotated past <see cref="TurnRescanCos"/> relative to <paramref name="previous"/> (5°), signalling an
    /// immediate off-camera pre-warm rescan.
    /// </summary>
    internal static bool TurnedPastRescan(Vector2 current, Vector2 previous) =>
        current.LengthSquared() >= 0.25f && (previous.LengthSquared() < 0.25f || Vector2.Dot(current, previous) < TurnRescanCos);
}