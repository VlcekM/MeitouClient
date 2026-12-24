using System.Numerics;

namespace Meitou.Game.Building;

/// <summary>
/// Grid Snap choices in Actions plate order.
/// </summary>
internal enum GridMode
{
    /// <summary>
    /// Free placement.
    /// </summary>
    Off,

    /// <summary>
    /// World origin and axes.
    /// </summary>
    Global,

    /// <summary>
    /// Supporting building where available.
    /// </summary>
    Local,
}

/// <summary>
/// Horizontal grid in world units. Y always stays in world space.
/// </summary>
internal readonly record struct BuildGrid(Vector3 Origin, Vector3 X, Vector3 Z)
{
    /// <summary>
    /// World axes also drive free translation when snapping is off.
    /// </summary>
    public static readonly BuildGrid World = new(Vector3.Zero, Vector3.UnitX, Vector3.UnitZ);

    /// <summary>
    /// Project +X as in PlacementCheck.YawOf, discarding tilt and scale. A collapsed axis gives no usable heading.
    /// </summary>
    public static BuildGrid FromNode(Matrix4x4 node)
    {
        var x = new Vector3(node.M11, 0, node.M13);
        var origin = node.Translation with { Y = 0 };
        if (!float.IsFinite(origin.X) || !float.IsFinite(origin.Z) || x.LengthSquared() < 1e-12f) return World;

        x = Vector3.Normalize(x);
        if (!float.IsFinite(x.X) || !float.IsFinite(x.Z) || x == Vector3.Zero) return World;

        return new(origin, x, Vector3.Cross(x, Vector3.UnitY));
    }

    /// <summary>
    /// Grid coordinates in world units.
    /// </summary>
    public Vector3 Coordinates(Vector3 point)
    {
        var offset = point - Origin;
        return new(Vector3.Dot(offset, X), point.Y, Vector3.Dot(offset, Z));
    }

    /// <summary>
    /// World point at the given grid coordinates.
    /// </summary>
    public Vector3 Point(float x, float y, float z) => (Origin + X * x + Z * z) with { Y = y };

    /// <summary>
    /// Round only the coordinates controlled by the active handle.
    /// </summary>
    public Vector3 Snap(Vector3 point, float step, GizmoAxis axis = GizmoAxis.XZ)
    {
        if (axis == GizmoAxis.Y) return point with { Y = SnapAxis(point.Y, step) };

        var local = Coordinates(point);
        if (axis == GizmoAxis.X) return point + X * (SnapAxis(local.X, step) - local.X);
        if (axis == GizmoAxis.Z) return point + Z * (SnapAxis(local.Z, step) - local.Z);

        return Point(SnapAxis(local.X, step), point.Y, SnapAxis(local.Z, step));
    }

    /// <summary>
    /// Nearest grid line along one axis.
    /// </summary>
    public static float SnapAxis(float value, float step) => MathF.Round(value / step) * step;
}
