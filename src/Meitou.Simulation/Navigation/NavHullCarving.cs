using System.Numerics;
using DotRecast.Recast;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Divides a building with an interior between its exterior and interior meshes: the exterior loses what its interior mask carvers hold, the
/// interior what lies outside its mask, both along the same cut under a convex mask shape (<see cref="NavHullCut"/>; docs/game/pathfinding.md,
/// "Carvers").
/// </summary>
internal static class NavHullCarving
{
    #region Exterior

    /// <summary>
    /// Removes the walkable spans over the carver's plan from its cut up to its top: what the interior mesh holds.
    /// </summary>
    internal static void RemoveOver(NavVolume carver, NavHullCut cut, RcCompactHeightfield chf)
    {
        var (lo, hi) = Bounds(carver.Polygon);
        ForCells(chf, lo, hi, (x, z, q) =>
        {
            if (!NavGeometry.InsideConvex(carver.Polygon, q, 0)) return;

            float from = cut.At(q.X, q.Y);
            var cell = chf.cells[x + z * chf.width];
            for (int i = cell.index, end = cell.index + cell.count; i < end; i++)
            {
                float y = SpanFloor(chf, i);
                if (y >= from && y <= carver.YMax) chf.areas[i] = NavArea.Null;
            }
        });
    }

    #endregion

    #region Interior

    /// <summary>
    /// Removes the walkable spans over the single-shape mask's plan that lie under its cut: the exterior's, such as a door stair under a flared
    /// tower's walls. What lies outside the plan the hull's outside carvers remove.
    /// </summary>
    internal static void RemoveUnder(NavVolume hull, NavHullCut cut, RcCompactHeightfield chf)
    {
        var (lo, hi) = Bounds(hull.Polygon);
        ForCells(chf, lo, hi, (x, z, q) =>
        {
            if (!NavGeometry.InsideConvex(hull.Polygon, q, 0)) return;

            float from = cut.At(q.X, q.Y);
            var cell = chf.cells[x + z * chf.width];
            for (int i = cell.index, end = cell.index + cell.count; i < end; i++)
                if (SpanFloor(chf, i) < from) chf.areas[i] = NavArea.Null;
        });
    }

    /// <summary>
    /// Removes the walkable spans held by none of <paramref name="pieces"/>: a piece holds a span whose cell centre lies in its plan polygon, at or
    /// over its cut (<paramref name="cuts"/>, any height for a null one). Clips a multi-shape interior mesh to the union of its trigger shapes so the
    /// inside and outside meshes meet at doorways on bent, L-shaped or courtyard buildings.
    /// </summary>
    internal static void RemoveOutside(IReadOnlyList<Vector2[]> pieces, IReadOnlyList<NavHullCut?> cuts, RcCompactHeightfield chf)
    {
        var bounds = PieceBounds(pieces);
        var holding = new List<int>(pieces.Count);
        ForCells(chf, new Vector2(float.MinValue), new Vector2(float.MaxValue), (x, z, q) =>
        {
            var cell = chf.cells[x + z * chf.width];
            if (!CellHasWalkable(chf, cell)) return;

            PiecesHolding(pieces, bounds, q, holding);
            for (int i = cell.index, end = cell.index + cell.count; i < end; i++)
                if (!HeldBy(holding, cuts, q, SpanFloor(chf, i))) chf.areas[i] = NavArea.Null;
        });
    }

    /// <summary>
    /// Whether one of the pieces in <paramref name="holding"/> holds a span at <paramref name="y"/>: it has no cut, or the span is at or over it.
    /// </summary>
    static bool HeldBy(List<int> holding, IReadOnlyList<NavHullCut?> cuts, Vector2 q, float y)
    {
        foreach (int p in holding)
            if (p >= cuts.Count || cuts[p] is not { } cut || y >= cut.At(q.X, q.Y)) return true;

        return false;
    }

    /// <summary>
    /// The pieces whose plan polygon holds <paramref name="q"/>, into <paramref name="holding"/>.
    /// </summary>
    static void PiecesHolding(IReadOnlyList<Vector2[]> pieces, (Vector2 Min, Vector2 Max)[] bounds, Vector2 q, List<int> holding)
    {
        holding.Clear();
        for (int p = 0; p < pieces.Count; p++)
        {
            var (lo, hi) = bounds[p];
            if (q.X < lo.X || q.X > hi.X || q.Y < lo.Y || q.Y > hi.Y) continue;
            if (NavGeometry.InsideConvex(pieces[p], q, 0)) holding.Add(p);
        }
    }

    /// <summary>
    /// Axis-aligned plan bounds for each polygon in <paramref name="pieces"/>.
    /// </summary>
    static (Vector2 Min, Vector2 Max)[] PieceBounds(IReadOnlyList<Vector2[]> pieces)
    {
        var bounds = new (Vector2 Min, Vector2 Max)[pieces.Count];
        for (int p = 0; p < pieces.Count; p++) bounds[p] = Bounds(pieces[p]);

        return bounds;
    }

    /// <summary>
    /// Whether <paramref name="cell"/> holds at least one non-null span.
    /// </summary>
    static bool CellHasWalkable(RcCompactHeightfield chf, RcCompactCell cell)
    {
        for (int i = cell.index, end = cell.index + cell.count; i < end; i++)
            if (chf.areas[i] != NavArea.Null) return true;
        return false;
    }

    #endregion

    #region Cells

    /// <summary>
    /// Calls <paramref name="visit"/> with each cell of the field whose centre lies within <paramref name="lo"/>..<paramref name="hi"/>, and that
    /// centre on (X, Z).
    /// </summary>
    static void ForCells(RcCompactHeightfield chf, Vector2 lo, Vector2 hi, Action<int, int, Vector2> visit)
    {
        float cs = chf.cs;
        int x0 = Math.Max(0, (int)MathF.Floor((lo.X - chf.bmin.X) / cs));
        int x1 = Math.Min(chf.width - 1, (int)MathF.Floor((hi.X - chf.bmin.X) / cs));
        int z0 = Math.Max(0, (int)MathF.Floor((lo.Y - chf.bmin.Z) / cs));
        int z1 = Math.Min(chf.height - 1, (int)MathF.Floor((hi.Y - chf.bmin.Z) / cs));
        for (int z = z0; z <= z1; z++)
        {
            float pz = chf.bmin.Z + (z + 0.5f) * cs;
            for (int x = x0; x <= x1; x++)
                visit(x, z, new Vector2(chf.bmin.X + (x + 0.5f) * cs, pz));
        }
    }

    /// <summary>
    /// The height of span <paramref name="i"/>'s floor.
    /// </summary>
    static float SpanFloor(RcCompactHeightfield chf, int i) => chf.bmin.Y + chf.spans[i].y * chf.ch;

    /// <summary>
    /// The polygon's axis-aligned plan bounds.
    /// </summary>
    static (Vector2 Min, Vector2 Max) Bounds(Vector2[] polygon)
    {
        Vector2 lo = polygon[0], hi = polygon[0];
        for (int k = 1; k < polygon.Length; k++)
        {
            lo = Vector2.Min(lo, polygon[k]);
            hi = Vector2.Max(hi, polygon[k]);
        }
        return (lo, hi);
    }

    #endregion
}
