using System.Numerics;

namespace Meitou.Game.Host.Cameras;

/// <summary>
/// Limits on the strategy camera: its pivot within <paramref name="Radius"/> of <paramref name="Centre"/> (X, Z), its pitch at least
/// <paramref name="MinPitch"/> (radians above the horizon), its boom at most <paramref name="MaxDistance"/>.
/// </summary>
readonly record struct CameraBounds(Vector2 Centre, float Radius, float MinPitch, float MaxDistance)
{
    /// <summary><paramref name="pivot"/> pulled back within the radius.</summary>
    public Vector2 Clamp(Vector2 pivot)
    {
        var offset = pivot - Centre;
        float length = offset.Length();
        return length <= Radius ? pivot : Centre + offset * (Radius / length);
    }
}
