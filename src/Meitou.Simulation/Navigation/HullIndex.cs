using System.Numerics;
using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Convex footprints (world X/Z polygons) by the cells of a square grid their bounds touch, so that a line is tested against the few near it: a
/// server's clans have tens of thousands of buildings, and a road route asks about each of its stretches. Never changed once made; any thread.
/// </summary>
internal sealed class HullIndex
{
    /// <summary>
    /// The cell edge in units (engine choice: a building touches one to four cells, a stretch of road a few).
    /// </summary>
    const float Cell = 512;

    /// <summary>
    /// A footprint with its bounds.
    /// </summary>
    readonly record struct Hull(Vector2 Min, Vector2 Max, Vector2[] Outline);

    /// <summary>
    /// The footprints whose bounds touch each cell; a cell with none is absent.
    /// </summary>
    readonly Dictionary<(int X, int Z), List<Hull>> _cells = [];

    /// <summary>
    /// The index of <paramref name="outlines"/>; one of fewer than three points is no footprint and left out.
    /// </summary>
    public HullIndex(IReadOnlyList<Vector2[]> outlines)
    {
        foreach (var outline in outlines)
        {
            if (outline.Length >= 3) Add(outline);
        }
    }

    /// <summary>
    /// Whether the segment from <paramref name="a"/> to <paramref name="b"/> meets one of the footprints.
    /// </summary>
    public bool Meets(Vector2 a, Vector2 b)
    {
        if (_cells.Count == 0) return false;

        var min = Vector2.Min(a, b);
        var max = Vector2.Max(a, b);
        var (first, last) = (CellAt(min), CellAt(max));

        for (int z = first.Z; z <= last.Z; z++)
        {
            for (int x = first.X; x <= last.X; x++)
            {
                if (!_cells.TryGetValue((x, z), out var hulls)) continue;

                foreach (var hull in hulls)
                    if (Overlaps(hull, min, max) && CoarseRoute.Meets(a, b, hull.Outline)) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Files <paramref name="outline"/> under every cell its bounds touch.
    /// </summary>
    void Add(Vector2[] outline)
    {
        var hull = new Hull(outline[0], outline[0], outline);
        foreach (var p in outline) hull = hull with { Min = Vector2.Min(hull.Min, p), Max = Vector2.Max(hull.Max, p) };

        var (first, last) = (CellAt(hull.Min), CellAt(hull.Max));
        for (int z = first.Z; z <= last.Z; z++)
        {
            for (int x = first.X; x <= last.X; x++)
            {
                if (!_cells.TryGetValue((x, z), out var hulls)) _cells[(x, z)] = hulls = [];

                hulls.Add(hull);
            }
        }
    }

    /// <summary>
    /// Whether the footprint's bounds overlap the box from <paramref name="min"/> to <paramref name="max"/>.
    /// </summary>
    static bool Overlaps(in Hull hull, Vector2 min, Vector2 max) =>
        hull.Min.X <= max.X && hull.Max.X >= min.X && hull.Min.Y <= max.Y && hull.Max.Y >= min.Y;

    /// <summary>
    /// The cell <paramref name="p"/> lies in; a point off the world belongs to the cells of its edge.
    /// </summary>
    static (int X, int Z) CellAt(Vector2 p) => (CellAt(p.X), CellAt(p.Y));

    /// <summary>
    /// The cell column or row of world coordinate <paramref name="v"/>.
    /// </summary>
    static int CellAt(float v)
    {
        const float edge = WorldLayout.HalfWorldSize / Cell;
        return (int)Math.Clamp(MathF.Floor(v / Cell), -edge, edge);
    }
}
