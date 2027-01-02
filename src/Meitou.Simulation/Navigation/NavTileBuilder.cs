using System.Diagnostics;
using System.Numerics;
using DotRecast.Core;
using DotRecast.Recast;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// Builds one tile of a zone's navmesh with Recast (DotRecast): rasterise the tile's triangles with their areas, cut carvers and solids, paint
/// doors, partition, contour and triangulate, and sample each polygon's heights (docs/game/pathfinding.md, "Own builder").
/// </summary>
internal static class NavTileBuilder
{
    /// <summary>
    /// Stopwatch ticks the tiles of one build spent per phase; the tiles add to it from several threads.
    /// </summary>
    internal sealed class TileTicks
    {
        /// <summary>
        /// Ticks per phase.
        /// </summary>
        public long Raster, Compact, Regions, Contours, Mesh, Detail;
    }

    /// <summary>
    /// Cells of the neighbouring tiles rasterised round each tile (Recast's borderSize; engine choice: its usual walkable radius + 3, radius 0 here).
    /// </summary>
    internal const int TileBorderCells = 3;

    /// <summary>
    /// Height cells a tile may span (engine choice, far over any tile's span and under DotRecast's 2^20): past it the cells grow, and the climb and
    /// agent height counted in cells of <see cref="NavBuildSettings.CellHeight"/> no longer match them.
    /// </summary>
    const float MaxHeightCells = 60000;

    /// <summary>
    /// The finer simplification errors, as fractions of <see cref="NavBuildSettings.MaxSimplificationError"/>, a tile whose polygons leave contour
    /// area uncovered is outlined with again, in order (engine choice; docs/game/pathfinding.md, "Search cost", uncovered contours).
    /// </summary>
    static readonly float[] FinerOutlines = [0.9f, 0.8f, 0.7f, 0.6f, 0.5f, 0.4f];

    /// <summary>
    /// How many times the tile's polygons a finer outline may give (engine choice): the polygons grow fast as the error falls (a tile of 172 had
    /// 1,282 to cover 1.5 square cells), and a search expands each.
    /// </summary>
    const int FinerOutlineGrowth = 2;

    /// <summary>
    /// The tile's mesh (null when it has none) from the triangles <paramref name="tris"/> and the volumes that touch it, and its polygons' height
    /// samples in <paramref name="detail"/>.
    /// </summary>
    internal static RcPolyMesh? BuildTile(ZoneGeometry g, NavBuildSettings s, float[] verts, int[] indices, int[] areas, List<int> tris,
        List<int> carvers, List<int> painters, List<int> solids, List<int> meshSolids, TileTicks ticks, float x0, float z0, float tileWorld,
        bool retainSamples, HeightGrid? spare, out HeightGrid?[]? detail)
    {
        detail = null;
        var ctx = new RcContext();
        long t0 = Stopwatch.GetTimestamp();
        int walkableHeight = (int)MathF.Ceiling(s.AgentHeight / s.CellHeight);
        int walkableClimb = (int)MathF.Floor(s.MaxClimb / s.CellHeight);
        using var spans = Heightfield(s, verts, indices, areas, tris, x0, z0, tileWorld, walkableHeight, walkableClimb);
        long t1 = Stopwatch.GetTimestamp();

        // Recast connects two neighbouring spans only when the free space they share (above the higher floor, below the lower ceiling) is the agent
        // height, so a ramp climbing out from under a floor slab, a leaning wall or a roof edge loses a line of cells where its rise per cell eats
        // the margin, although every cell has the headroom on its own (the filter in Heightfield). The original connects faces by step height alone
        // and asks the clearance per face, so the shared space is asked the agent height less the climb (docs/game/pathfinding.md, "Own builder",
        // stairs under floors).
        using var compact = new NavCompactField(spans, Math.Max(1, walkableHeight - walkableClimb), walkableClimb);
        var chf = compact.Field;

        CutVolumes(ctx, g, s, chf, carvers, painters, solids, meshSolids);
        var steps = NavSideSteps.Find(chf, g.Ground);

        long t2 = Stopwatch.GetTimestamp();
        var result = Partition(ctx, chf, s, ticks, steps);
        long t5 = Stopwatch.GetTimestamp();
        detail = result is null ? null : NavPolygonHeights.Sample(result, chf, TileBorderCells, retainSamples, spare);
        long t6 = Stopwatch.GetTimestamp();

        Interlocked.Add(ref ticks.Raster, t1 - t0);
        Interlocked.Add(ref ticks.Compact, t2 - t1);
        Interlocked.Add(ref ticks.Detail, t6 - t5);
        return result;
    }

    /// <summary>
    /// The spans of the tile's heightfield over the tile and its border, filtered for low obstacles and headroom.
    /// </summary>
    static NavTileSpans Heightfield(NavBuildSettings s, float[] verts, int[] indices, int[] areas, List<int> tris, float x0, float z0,
        float tileWorld, int walkableHeight, int walkableClimb)
    {
        // Tile bounds in Y from the triangles that touch it.
        float yMin = float.MaxValue;
        float yMax = float.MinValue;
        foreach (int t in tris)
        {
            for (int k = 0; k < 3; k++)
            {
                float y = verts[indices[t * 3 + k] * 3 + 1];
                yMin = Math.Min(yMin, y);
                yMax = Math.Max(yMax, y);
            }
        }

        float ch = s.CellHeight;
        if ((yMax - yMin) / ch > MaxHeightCells) ch = (yMax - yMin) / MaxHeightCells;

        // A border of cells from the neighbouring tiles: Recast then keeps the contour vertices on the tile's edge and marks those edges as portals,
        // so a narrow strip along the edge is not simplified away from it (docs/game/pathfinding.md, "Own builder", tile seams).
        int border = TileBorderCells;
        float pad = border * s.CellSize;
        var min = new Vector3(x0 - pad, yMin - 1, z0 - pad);
        var max = new Vector3(x0 + tileWorld + pad, yMax + 1, z0 + tileWorld + pad);
        int cells = s.TileCells + 2 * border;
        var grid = new NavTileGrid(cells, cells, min, max, s.CellSize, ch, border);
        var spans = NavTileRaster.Rasterize(grid, verts, indices, areas, tris, walkableClimb);

        // Recast walks the top of a cutting span within the climb over a walkable one; the original has no face there. Only a top under the climb is
        // lifted: one cell at it was the steep riser beside a roof cap, a stair of riser cells up to the cap (docs/game/pathfinding.md, "Own
        // builder", low obstacles).
        spans.LiftLowObstacles(walkableClimb - 1);
        spans.DropLowHeadroom(walkableHeight);
        return spans;
    }

    /// <summary>
    /// Cuts the carvers (from their cut up, <see cref="NavHullCut"/>), what lies outside an interior's mask or under its cut, the solids, the mesh
    /// solids and the ground under the terrain out of the tile's spans, then paints its doors.
    /// </summary>
    static void CutVolumes(RcContext ctx, ZoneGeometry g, NavBuildSettings s, RcCompactHeightfield chf, List<int> carvers, List<int> painters,
        List<int> solids, List<int> meshSolids)
    {
        foreach (int c in carvers)
        {
            var carver = g.Carvers[c];
            if (carver.Cut is { } cut) NavHullCarving.RemoveOver(carver, cut, chf);
            else Mark(ctx, carver, NavArea.Null, chf);
        }

        if (g.InteriorPieces.Count > 0) NavHullCarving.RemoveOutside(g.InteriorPieces, g.InteriorPieceCuts, chf);
        else if (g.InteriorHull?.Cut is { } hullCut) NavHullCarving.RemoveUnder(g.InteriorHull, hullCut, chf);

        foreach (int c in solids)
            NavSolidCarving.RemoveInside(g.Solids[c], chf);

        foreach (int c in meshSolids)
            NavSolidCarving.RemoveInside(g.MeshSolids[c], chf);

        if (g.Ground is { } ground) NavSolidCarving.RemoveUnderground(ground, s.AgentHeight, chf);

        foreach (int c in painters)
            Mark(ctx, g.Painters[c], NavArea.Door, chf, s.CellSize * s.DoorInflateCells);
    }

    /// <summary>
    /// The tile's polygons (<see cref="PartitionRegions"/>); when they still leave part of its contours uncovered, the regions are outlined again
    /// more finely (<see cref="OutlineAgain"/>).
    /// </summary>
    static RcPolyMesh? Partition(RcContext ctx, RcCompactHeightfield chf, NavBuildSettings s, TileTicks ticks, List<NavSideSteps.StepLink> steps)
    {
        var mesh = PartitionRegions(ctx, chf, s, ticks, steps, out long uncovered);
        return uncovered > 0 ? OutlineAgain(ctx, chf, s, ticks, mesh!, uncovered) : mesh;
    }

    /// <summary>
    /// The tile's polygons over watershed regions: chunky polygons, where monotone partitioning cuts open ground into long strips (a fifth more
    /// polygons for a search to expand; docs/game/pathfinding.md "Search cost"). DotRecast refuses some watershed contours that Recast only warns
    /// about (a region winding round a hole with two outlines, an outline simplified into a bad one), and throws on some polygon steps (a vertex
    /// removal whose hole has fewer than three corners: its triangulation indexes a third one): such a tile is partitioned monotone. So is a
    /// tile whose watershed polygons leave part of its contours uncovered, when the monotone ones leave less (docs/game/pathfinding.md, "Search
    /// cost", uncovered contours). A tile refused monotone too is left without polygons rather than failing the zone's build. The field keeps
    /// the regions of the mesh answered; <paramref name="uncovered"/> is what that mesh leaves uncovered.
    /// </summary>
    static RcPolyMesh? PartitionRegions(RcContext ctx, RcCompactHeightfield chf, NavBuildSettings s, TileTicks ticks,
        List<NavSideSteps.StepLink> steps, out long uncovered)
    {
        if (s.Watershed && TryPartition(ctx, chf, s, ticks, steps, watershed: true, out var mesh, out uncovered))
        {
            if (uncovered <= 0) return mesh;

            bool built = TryPartition(ctx, chf, s, ticks, steps, watershed: false, out var monotone, out long monotoneUncovered);
            if (built && monotoneUncovered < uncovered)
            {
                uncovered = monotoneUncovered;
                return monotone;
            }

            // The heights are sampled by the field's regions, so the watershed ones are built again.
            TryPartition(ctx, chf, s, ticks, steps, watershed: true, out mesh, out uncovered);
            return mesh;
        }

        // Refused monotone too: the tile is left without polygons rather than failing the zone's build.
        return TryPartition(ctx, chf, s, ticks, steps, watershed: false, out mesh, out uncovered) ? mesh : null;
    }

    /// <summary>
    /// Builds the regions (watershed or monotone), the contours and the polygons, and twice the area in square cells of the contours the polygons
    /// leave uncovered (<see cref="NavUncoveredArea"/>); false when DotRecast refused the contours or the polygons.
    /// </summary>
    static bool TryPartition(RcContext ctx, RcCompactHeightfield chf, NavBuildSettings s, TileTicks ticks, List<NavSideSteps.StepLink> steps,
        bool watershed, out RcPolyMesh? mesh, out long uncovered)
    {
        long t0 = Stopwatch.GetTimestamp();
        NavSideSteps.Cut(chf, steps);
        NavTileRegions.Build(ctx, chf, s.MinRegionArea, s.MergeRegionArea, watershed);

        NavSideSteps.Relink(chf, steps);
        Interlocked.Add(ref ticks.Regions, Stopwatch.GetTimestamp() - t0);

        return TryOutline(ctx, chf, s, ticks, s.MaxSimplificationError, out mesh, out uncovered);
    }

    /// <summary>
    /// The field's regions outlined with each of <see cref="FinerOutlines"/> until a mesh covers its contours whole: the finer mesh leaving least
    /// uncovered, of at most <see cref="FinerOutlineGrowth"/> times <paramref name="mesh"/>'s polygons, or <paramref name="mesh"/> when none leaves
    /// less than <paramref name="uncovered"/>. A simplified outline of a slit between two arms of one region (a ramp's side beside the ground it
    /// rises from) can cross itself, and its triangulation then stops short.
    /// </summary>
    static RcPolyMesh OutlineAgain(RcContext ctx, RcCompactHeightfield chf, NavBuildSettings s, TileTicks ticks, RcPolyMesh mesh, long uncovered)
    {
        int most = mesh.npolys * FinerOutlineGrowth;
        var best = mesh;
        foreach (float fraction in FinerOutlines)
        {
            if (!TryOutline(ctx, chf, s, ticks, s.MaxSimplificationError * fraction, out var finer, out long finerUncovered)) continue;

            // The polygons grow as the error falls (Observed in the six tiles of the doc), so no finer outline is within the bound either.
            if (finer is null || finer.npolys > most) break;

            if (finerUncovered >= uncovered) continue;

            best = finer;
            uncovered = finerUncovered;
            if (uncovered <= 0) break;
        }

        return best;
    }

    /// <summary>
    /// Builds the contours of the field's regions with <paramref name="maxError"/> and their polygons, and twice the area in square cells of the
    /// contours the polygons leave uncovered (<see cref="NavUncoveredArea"/>); false when DotRecast refused the contours or the polygons.
    /// </summary>
    static bool TryOutline(RcContext ctx, RcCompactHeightfield chf, NavBuildSettings s, TileTicks ticks, float maxError, out RcPolyMesh? mesh,
        out long uncovered)
    {
        mesh = null;
        uncovered = 0;
        long t1 = Stopwatch.GetTimestamp();
        RcContourSet contours;
        using var outlines = new NavTileContours(chf);
        try
        {
            contours = outlines.Build(ctx, maxError, s.MaxEdgeLength);
        }
        catch (Exception)
        {
            return false;
        }

        // A contour takes the corners its neighbours kept on the boundary they share, or the polygons leave a thin hole between them; first, an
        // edge on the tile's edge keeps the points where its outline leaves it in height by more than the climb. The polygons keep every corner on
        // the tile's edge.
        NavContourJoints.KeepBorderHeights(contours, (int)(s.MaxClimb / s.CellHeight));
        NavContourJoints.Add(contours);
        NavContourJoints.KeepBorderVertices(contours);

        long t2 = Stopwatch.GetTimestamp();
        try
        {
            mesh = contours.conts.Count == 0 ? null : NavDelaunayMesh.Build(ctx, contours, ZoneNavMesh.MaxVerticesPerPolygon);
        }
        catch (Exception)
        {
            return false;
        }

        Interlocked.Add(ref ticks.Contours, t2 - t1);
        Interlocked.Add(ref ticks.Mesh, Stopwatch.GetTimestamp() - t2);
        if (mesh is not null) uncovered = NavUncoveredArea.Doubled(contours, mesh);

        return true;
    }

    /// <summary>
    /// Gives the spans inside a volume (its outline grown by <paramref name="inflate"/>) the area <paramref name="area"/>.
    /// </summary>
    static void Mark(RcContext ctx, NavVolume v, byte area, RcCompactHeightfield chf, float inflate = 0)
    {
        var outline = inflate > 0 ? Inflate(v.Polygon, inflate) : v.Polygon;
        var poly = new float[outline.Length * 3];
        for (int i = 0; i < outline.Length; i++)
        {
            poly[i * 3] = outline[i].X;
            poly[i * 3 + 1] = 0;
            poly[i * 3 + 2] = outline[i].Y;
        }

        RcAreas.MarkConvexPolyArea(ctx, poly, v.YMin, v.YMax, new RcAreaModification(area), chf);
    }

    /// <summary>
    /// A convex counter-clockwise polygon with every edge moved outward by <paramref name="d"/> (corners mitred). A thin door leaf must paint a
    /// closed band of cells, or a path slips diagonally between them.
    /// </summary>
    static Vector2[] Inflate(Vector2[] p, float d)
    {
        int n = p.Length;
        var result = new Vector2[n];
        float sign = NavGeometry.SignedArea(p) >= 0 ? 1 : -1;
        for (int i = 0; i < n; i++)
        {
            var a = p[(i + n - 1) % n];
            var b = p[i];
            var c = p[(i + 1) % n];
            var e0 = Vector2.Normalize(b - a);
            var e1 = Vector2.Normalize(c - b);
            var n0 = new Vector2(e0.Y, -e0.X) * sign;
            var n1 = new Vector2(e1.Y, -e1.X) * sign;
            var m = n0 + n1;
            float k = 1 + Vector2.Dot(n0, n1);
            result[i] = k < 1e-3f ? b + n0 * d : b + m * (d / k);
        }

        return result;
    }
}
