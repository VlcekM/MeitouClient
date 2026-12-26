using System.Numerics;

namespace Meitou.Data.World;

/// <summary>
/// The part with the heights under and over a point.
/// </summary>
public sealed partial class FloorSurfaces
{
    /// <summary>
    /// The height of the highest upward-facing floor or stairs triangle straight below (<paramref name="x"/>, <paramref name="z"/>) at or under
    /// <paramref name="top"/>, or null when there is none: what a ray cast down from <paramref name="top"/> hits on this building (docs/audio.md
    /// "Surface", the footstep surface).
    /// </summary>
    public float? HighestBelow(float x, float z, float top) => Below(x, z, top, walkable: false)?.Height;

    /// <summary>
    /// The height and unit normal of the highest upward-facing walkable floor or stairs triangle straight below (<paramref name="x"/>,
    /// <paramref name="z"/>) at or under <paramref name="top"/>, or null when there is none (vertical wall faces are skipped). Thread-safe.
    /// </summary>
    public (float Height, Vector3 Normal)? SurfaceBelow(float x, float z, float top) => Below(x, z, top, walkable: true);

    /// <summary>
    /// The highest upward-facing (<see cref="FacesUp"/>) floor or stairs triangle straight below (<paramref name="x"/>, <paramref name="z"/>) at or
    /// under <paramref name="top"/>, and its unit normal when <paramref name="walkable"/> (which skips triangles steeper than
    /// <see cref="WalkableNormal"/> allows; else the normal is up); null when there is none.
    /// </summary>
    (float Height, Vector3 Normal)? Below(float x, float z, float top, bool walkable)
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
                if (!FacesUp(a, b, c) || HeightAt(a, b, c, q) is not { } y || y > top || y <= best) continue;

                var n = Vector3.UnitY;
                if (walkable)
                {
                    if (WalkableNormal(a, b, c) is not { } up) continue;
                    n = up;
                }

                best = y;
                bestNormal = n;
            }
        }

        return float.IsNegativeInfinity(best) ? null : (best, bestNormal);
    }

    /// <summary>
    /// The unit normal of the upward-facing triangle <paramref name="a"/>, <paramref name="b"/>, <paramref name="c"/>, or null when it is degenerate
    /// or a near-vertical wall face (normal Y under 0.35).
    /// </summary>
    static Vector3? WalkableNormal(Vector3 a, Vector3 b, Vector3 c)
    {
        var n = Vector3.Cross(b - a, c - a);
        float lenSq = n.LengthSquared();
        if (lenSq < 1e-12f) return null;

        n /= MathF.Sqrt(lenSq);
        return n.Y < 0.35f ? null : n;
    }

    /// <summary>
    /// The height of the highest ordinary part's upward-facing triangle (no stairs) at (<paramref name="x"/>, <paramref name="z"/>) on floors up to
    /// <paramref name="floor"/>, or null: the building's ground for the strategy camera (docs/formats/camera.md "Height").
    /// </summary>
    public float? HighestUpTo(float x, float z, int floor) => HighestUpTo(x, z, floor, includeStairs: false);

    /// <summary>
    /// The height of the highest ordinary part's upward-facing triangle (no stairs unless <paramref name="includeStairs"/>) at
    /// (<paramref name="x"/>, <paramref name="z"/>) on floors up to <paramref name="floor"/>, or null: the building's ground for the strategy camera
    /// (docs/formats/camera.md "Height"). The game's ray straight down meets a face turned down (a ceiling's) from behind and goes through it.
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
            {
                var a = s.Corners[i];
                var b = s.Corners[i + 1];
                var c = s.Corners[i + 2];
                if (FacesUp(a, b, c) && HeightAt(a, b, c, q) is { } y && y > best) best = y;
            }
        }

        return float.IsNegativeInfinity(best) ? null : best;
    }

    /// <summary>
    /// Whether the triangle's front (<see cref="RayFront"/>) is turned up: what a ray straight down meets.
    /// </summary>
    static bool FacesUp(Vector3 a, Vector3 b, Vector3 c) => (b.Z - a.Z) * (c.X - a.X) - (b.X - a.X) * (c.Z - a.Z) > 0;

    /// <summary>
    /// The height of the lowest floor, stairs or unwalkable roof triangle straight above (<paramref name="x"/>, <paramref name="z"/>) at or over
    /// <paramref name="bottom"/>, or null when there is none: what covers a point inside the building (<see cref="InteriorVolume.Covered"/>).
    /// </summary>
    public float? LowestAbove(float x, float z, float bottom, int maxFloor = int.MaxValue) =>
        Lowest(x, z, bottom, [_surfaces, _roofs], int.MinValue, maxFloor);

    /// <summary>
    /// <see cref="LowestAbove"/> restricted to parts on floors strictly above <paramref name="afterFloor"/>, so a part's own curved ceiling or dome
    /// does not count as covering itself.
    /// </summary>
    public float? LowestAboveFloor(float x, float z, float bottom, int afterFloor) =>
        Lowest(x, z, bottom, [_surfaces, _roofs], afterFloor + 1, int.MaxValue);

    /// <summary>
    /// <see cref="LowestAbove"/> with the solids' undersides: the ceiling straight above a point, the underside of the slab or roof over it rather
    /// than its top (a ceiling ghost hangs from it, docs/game/buildings-production.md "Placement").
    /// </summary>
    public float? CeilingAbove(float x, float z, float bottom) => Lowest(x, z, bottom, [_surfaces, _roofs, _undersides]);

    /// <summary>
    /// The height of the lowest face turned down straight above a point: what a ray straight up from it meets; null when it meets none.
    /// </summary>
    public float? UndersideAbove(float x, float z, float bottom) => Lowest(x, z, bottom, [_surfaces, _roofs, _undersides], turnedDown: true);

    /// <summary>
    /// The lowest triangle height over (<paramref name="x"/>, <paramref name="z"/>) at or above <paramref name="bottom"/> among
    /// <paramref name="lists"/>, on floors from <paramref name="minFloor"/> up to <paramref name="maxFloor"/>, of the faces
    /// <paramref name="turnedDown"/> alone when asked; null when there is none.
    /// </summary>
    float? Lowest(float x, float z, float bottom, ReadOnlySpan<List<Surface>> lists, int minFloor = int.MinValue, int maxFloor = int.MaxValue,
        bool turnedDown = false)
    {
        float best = float.PositiveInfinity;
        var q = new Vector2(x, z);

        foreach (var list in lists)
        {
            foreach (var s in list)
            {
                if (s.Floor < minFloor || s.Floor > maxFloor) continue;
                if (q.X < s.Min.X || q.Y < s.Min.Y || q.X > s.Max.X || q.Y > s.Max.Y || s.YMax < bottom) continue;

                foreach (int i in s.Grid.At(q))
                {
                    var a = s.Corners[i];
                    var b = s.Corners[i + 1];
                    var c = s.Corners[i + 2];
                    if (turnedDown && FacesUp(a, b, c)) continue;
                    if (HeightAt(a, b, c, q) is { } y && y >= bottom && y < best) best = y;
                }
            }
        }

        return float.IsPositiveInfinity(best) ? null : best;
    }
}