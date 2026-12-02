using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Game.Host.Cameras;

/// <summary>
/// Limits on the strategy camera: its pivot within <paramref name="Radius"/> of <paramref name="Centre"/> (X, Z), its pitch at least
/// <paramref name="MinPitch"/> (radians above the horizon), its boom at most <paramref name="MaxDistance"/>.
/// </summary>
readonly record struct CameraBounds(Vector2 Centre, float Radius, float MinPitch, float MaxDistance)
{
    /// <summary>
    /// Whether every field is finite and the radius is non-negative.
    /// </summary>
    public bool Valid => float.IsFinite(Centre.X) && float.IsFinite(Centre.Y)
        && float.IsFinite(Radius) && Radius >= 0
        && float.IsFinite(MinPitch)
        && float.IsFinite(MaxDistance);

    /// <summary>
    /// <see cref="MinPitch"/> clamped to the strategy camera's pitch range.
    /// </summary>
    public float ClampedMinPitch => Math.Clamp(MinPitch, StrategyCamera.MinPitch, StrategyCamera.MaxPitch);

    /// <summary>
    /// <see cref="MaxDistance"/> clamped to the strategy camera's boom range.
    /// </summary>
    public float ClampedMaxDistance => Math.Clamp(MaxDistance, KenshiCamera.MinDistance, KenshiCamera.MaxDistance);

    /// <summary>
    /// <paramref name="pivot"/> pulled back within the radius.
    /// </summary>
    public Vector2 Clamp(Vector2 pivot)
    {
        var offset = pivot - Centre;
        float length = offset.Length();
        return length <= Radius || length <= 0 ? pivot : Centre + offset * (Radius / length);
    }
}
