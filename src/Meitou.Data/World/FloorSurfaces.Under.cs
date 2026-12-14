using System.Numerics;

namespace Meitou.Data.World;

/// <summary>
/// The part with the heights under and over a point.
/// </summary>
public sealed partial class FloorSurfaces
{
    /// <summary>
    /// The height of the highest floor or stairs triangle straight below (<paramref name="x"/>, <paramref name="z"/>) at or under
    /// <paramref name="top"/>, or null when there is none: what a ray cast down from <paramref name="top"/> hits on this building (docs/audio.md
    /// "Surface", the footstep surface).
    /// </summary>
    public float? HighestBelow(float x, float z, float top)
    {
        float best = float.NegativeInfinity;
        var q = new Vector2(x, z);

        foreach (var s in _surfaces)
        {
            if (q.X < s.Min.X || q.Y < s.Min.Y || q.X > s.Max.X || q.Y > s.Max.Y || s.YMin > top) continue;

            foreach (int i in s.Grid.At(q))
            {
                if (HeightAt(s.Corners[i], s.Corners[i + 1], s.Corners[i + 2], q) is { } y && y <= top && y > best)
                    best = y;
            }
        }

        return float.IsNegativeInfinity(best) ? null : best;
    }

    /// <summary>
    /// A floor surface built directly from world-space triangles (three corners per triangle), for staged meshes without a collision file (such as
    /// the title screen's plateau).
    /// </summary>
    public static FloorSurfaces FromTriangles(List<Vector3> corners)
    {
        var surfaces = new FloorSurfaces();
        if (Of(0, stairs: false, corners) is { } s) surfaces._surfaces.Add(s);
        return surfaces;
    }

    /// <summary>
    /// The height and upward unit normal of the highest walkable floor or stairs triangle straight below (<paramref name="x"/>,
    /// <paramref name="z"/>) at or under <paramref name="top"/>, or null when there is none (vertical wall faces are skipped). Thread-safe.
    /// </summary>
    public (float Height, Vector3 Normal)? SurfaceBelow(float x, float z, float top)
    {
        float best = float.NegativeInfinity;
        var bestNormal = Vector3.UnitY;
        var q = new Vector2(x, z);

        foreach (var s in _surfaces)
        {
            if (q.X < s.Min.X || q.Y < s.Min.Y || q.X > s.Max.X || q.Y > s.Max.Y || s.YMin > top) continue;

            foreach (int i in s.Grid.At(q))
            {
                var a = s.Corners[i];
                var b = s.Corners[i + 1];
                var c = s.Corners[i + 2];
                if (HeightAt(a, b, c, q) is not { } y || y > top || y <= best) continue;

                var n = Vector3.Cross(b - a, c - a);
                float lenSq = n.LengthSquared();
                if (lenSq < 1e-12f) continue;

                if (n.Y < 0) n = -n;
                n /= MathF.Sqrt(lenSq);
                if (n.Y < 0.35f) continue;

                best = y;
                bestNormal = n;
            }
        }

        return float.IsNegativeInfinity(best) ? null : (best, bestNormal);
    }

    /// <summary>
    /// The height of the highest ordinary part's triangle (no stairs) at (<paramref name="x"/>, <paramref name="z"/>) on floors up to
    /// <paramref name="floor"/>, or null: the building's ground for the strategy camera (docs/formats/camera.md "Height").
    /// </summary>
    public float? HighestUpTo(float x, float z, int floor) => HighestUpTo(x, z, floor, includeStairs: false);

    /// <summary>
    /// The height of the highest ordinary part's triangle (no stairs unless <paramref name="includeStairs"/>) at (<paramref name="x"/>,
    /// <paramref name="z"/>) on floors up to <paramref name="floor"/>, or null: the building's ground for the strategy camera
    /// (docs/formats/camera.md "Height").
    /// </summary>
    public float? HighestUpTo(float x, float z, int floor, bool includeStairs)
    {
        floor = Math.Max(floor, BottomFloor);

        float best = float.NegativeInfinity;
        var q = new Vector2(x, z);

        foreach (var s in _surfaces)
        {
            if (s.Floor > floor || (!includeStairs && s.Stairs) || q.X < s.Min.X || q.Y < s.Min.Y
                    || q.X > s.Max.X || q.Y > s.Max.Y || s.YMax <= best)
                continue;
            foreach (int i in s.Grid.At(q))
                if (HeightAt(s.Corners[i], s.Corners[i + 1], s.Corners[i + 2], q) is { } y && y > best) best = y;
        }

        return float.IsNegativeInfinity(best) ? null : best;
    }

    /// <summary>
    /// The height of the lowest floor, stairs or unwalkable roof triangle straight above (<paramref name="x"/>, <paramref name="z"/>) at or over
    /// <paramref name="bottom"/>, or null when there is none: what covers a point inside the building (<see cref="InteriorVolume.Covered"/>).
    /// </summary>
    public float? LowestAbove(float x, float z, float bottom, int maxFloor = int.MaxValue) => Lowest(x, z, bottom, [_surfaces, _roofs], maxFloor);

    /// <summary>
    /// <see cref="LowestAbove"/> with the solids' undersides: the ceiling straight above a point, the underside of the slab or roof over it rather
    /// than its top (a ceiling ghost hangs from it, docs/game/buildings-production.md "Placement").
    /// </summary>
    public float? CeilingAbove(float x, float z, float bottom) => Lowest(x, z, bottom, [_surfaces, _roofs, _undersides]);

    /// <summary>
    /// The lowest triangle height over (<paramref name="x"/>, <paramref name="z"/>) at or above <paramref name="bottom"/> among
    /// <paramref name="lists"/>, on floors up to <paramref name="maxFloor"/>; null when there is none.
    /// </summary>
    float? Lowest(float x, float z, float bottom, ReadOnlySpan<List<Surface>> lists, int maxFloor = int.MaxValue)
    {
        float best = float.PositiveInfinity;
        var q = new Vector2(x, z);

        foreach (var list in lists)
        {
            foreach (var s in list)
            {
                if (s.Floor > maxFloor) continue;
                if (q.X < s.Min.X || q.Y < s.Min.Y || q.X > s.Max.X || q.Y > s.Max.Y || s.YMax < bottom) continue;

                foreach (int i in s.Grid.At(q))
                {
                    if (HeightAt(s.Corners[i], s.Corners[i + 1], s.Corners[i + 2], q) is { } y && y >= bottom && y < best)
                        best = y;
                }
            }
        }

        return float.IsPositiveInfinity(best) ? null : best;
    }
}