using System.Numerics;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// The off-camera pre-warm cone of texture streaming: what lies in the 201° in front of the camera (or within <see cref="CloseBubble"/> of it) keeps
/// its textures sharp, so a turn never shows a coarse level; what lies strictly behind may drop to a coarse need.
/// </summary>
static class PrewarmCone
{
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
    /// Cosine of the 15° yaw rotation threshold that triggers an immediate off-camera pre-warm rescan (leaves 40°+ invisible wing inside the 201°
    /// pre-warm cone while cutting turn-time rescan frequency 3×).
    /// </summary>
    internal const float TurnRescanCos = 0.966f;

    /// <summary>
    /// Whether <paramref name="forward"/> is a known facing (the renderers' <c>EyeForward</c> is zero until the camera has one).
    /// </summary>
    internal static bool HasForward(Vector2 forward) => forward.LengthSquared() >= 0.25f;

    /// <summary>
    /// Whether a bounding sphere at <paramref name="centre"/> with <paramref name="radius"/> overlaps the 201° off-camera pre-warm hemisphere
    /// around <paramref name="eye"/> facing <paramref name="forward"/> (normalized horizontal XZ), or lies within <see cref="CloseBubble"/>; true
    /// without a facing.
    /// </summary>
    internal static bool Contains(Vector3 centre, float radius, Vector3 eye, Vector2 forward)
    {
        if (!HasForward(forward)) return true;

        float dx = centre.X - eye.X;
        float dz = centre.Z - eye.Z;
        float distSq = dx * dx + dz * dz;
        float close = radius + CloseBubble;
        if (distSq <= close * close) return true;

        return dx * forward.X + dz * forward.Y >= PrewarmCos * MathF.Sqrt(distSq) - radius;
    }

    /// <summary>
    /// Whether <paramref name="current"/> rotated past <see cref="TurnRescanCos"/> relative to <paramref name="previous"/> (15°), signalling an
    /// immediate off-camera pre-warm rescan.
    /// </summary>
    internal static bool TurnedPastRescan(Vector2 current, Vector2 previous) =>
        HasForward(current) && (!HasForward(previous) || Vector2.Dot(current, previous) < TurnRescanCos);
}
