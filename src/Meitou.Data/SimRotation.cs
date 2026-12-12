using System.Numerics;

namespace Meitou.Data;

/// <summary>
/// Rotations used by the simulation. Constructing these through System.Numerics would evaluate the angle with platform-dependent trigonometry.
/// </summary>
public static class SimRotation
{
    /// <summary>
    /// A quaternion turning about a unit axis by the given angle in radians.
    /// </summary>
    public static Quaternion AroundAxis(Vector3 axis, float radians)
    {
        var (sin, cos) = StrictMathF.SinCos(radians * 0.5f);
        return new Quaternion(axis * sin, cos);
    }

    /// <summary>
    /// The one shortest rotation taking direction <paramref name="from"/> onto <paramref name="to"/> (Ogre's getRotationTo; opposite directions turn
    /// half way round X); never hand-write the cross-product quaternion.
    /// </summary>
    public static Quaternion RotationTo(Vector3 from, Vector3 to)
    {
        from = Vector3.Normalize(from);
        to = Vector3.Normalize(to);
        float d = Vector3.Dot(from, to);
        if (d >= 1 - 1e-6f) return Quaternion.Identity;
        if (d < 1e-6f - 1) return AroundAxis(Vector3.UnitX, MathF.PI);
        float s = MathF.Sqrt((1 + d) * 2);
        var axis = Vector3.Cross(from, to) / s;
        return Quaternion.Normalize(new Quaternion(axis, s * 0.5f));
    }

    /// <summary>
    /// A row-vector rotation matrix about the Y axis.
    /// </summary>
    public static Matrix4x4 AroundY(float radians)
    {
        var (sin, cos) = StrictMathF.SinCos(radians);
        return new Matrix4x4(cos, 0, -sin, 0, 0, 1, 0, 0, sin, 0, cos, 0, 0, 0, 0, 1);
    }

    /// <summary>
    /// A row-vector rotation matrix about the X axis.
    /// </summary>
    public static Matrix4x4 AroundX(float radians)
    {
        var (sin, cos) = StrictMathF.SinCos(radians);
        return new Matrix4x4(1, 0, 0, 0, 0, cos, sin, 0, 0, -sin, cos, 0, 0, 0, 0, 1);
    }

    /// <summary>
    /// A row-vector rotation matrix about the Z axis.
    /// </summary>
    public static Matrix4x4 AroundZ(float radians)
    {
        var (sin, cos) = StrictMathF.SinCos(radians);
        return new Matrix4x4(cos, sin, 0, 0, -sin, cos, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1);
    }
}
