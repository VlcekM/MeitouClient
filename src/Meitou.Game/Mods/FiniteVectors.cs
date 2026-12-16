using System.Numerics;

namespace Meitou.Modding;

/// <summary>
/// Whether a mod's vector has only finite components (no NaN or infinity), as the display-only requests check what they are given.
/// </summary>
static class FiniteVectors
{
    /// <summary>
    /// Whether both components of <paramref name="v"/> are finite.
    /// </summary>
    public static bool Finite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);

    /// <summary>
    /// Whether all three components of <paramref name="v"/> are finite.
    /// </summary>
    public static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    /// <summary>
    /// Whether all four components of <paramref name="v"/> are finite.
    /// </summary>
    public static bool Finite(Vector4 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) && float.IsFinite(v.W);
}
