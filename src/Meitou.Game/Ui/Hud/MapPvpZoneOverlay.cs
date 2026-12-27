using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Data.World;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Builds, caches, and draws the red PvP zone overlay (merged fill spans and perimeter border segments) on the native Meitou world map.
/// </summary>
internal sealed class MapPvpZoneOverlay
{
    #region Cache

    /// <summary>
    /// One merged horizontal run of PvP zone cells (<c>[X0, X1)</c> in row <c>Z</c>) on the 64 × 64 weather areas grid.
    /// </summary>
    readonly record struct CellSpan(int X0, int X1, int Z);

    /// <summary>
    /// One merged horizontal or vertical perimeter edge along grid line <c>Fixed</c> spanning <c>[Start, End]</c>.
    /// </summary>
    readonly record struct GridEdge(int Fixed, int Start, int End);

    /// <summary>
    /// Last <c>WorldRules.PvpZone</c> spec baked into <see cref="_spans"/> and perimeter edge lists.
    /// </summary>
    string _cachedSpec = "";

    /// <summary>
    /// Last <see cref="WeatherAreas"/> instance (including area patches) baked into the cached geometry.
    /// </summary>
    WeatherAreas? _cachedAreas;

    /// <summary>
    /// Cached horizontal fill spans for the active PvP zone.
    /// </summary>
    readonly List<CellSpan> _spans = [];

    /// <summary>
    /// Cached horizontal perimeter edges (along constant grid Z lines).
    /// </summary>
    readonly List<GridEdge> _horizontalEdges = [];

    /// <summary>
    /// Cached vertical perimeter edges (along constant grid X lines).
    /// </summary>
    readonly List<GridEdge> _verticalEdges = [];

    #endregion

    #region Drawing

    /// <summary>
    /// Draws the translucent red fill and perimeter outline for <paramref name="spec"/> over <paramref name="imageBounds"/>, clipped to
    /// <paramref name="viewport"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, WeatherWorld? weather, string spec, UiRect imageBounds, UiRect viewport, float s)
    {
        if (weather is null || string.IsNullOrWhiteSpace(spec)) return;

        EnsureGeometry(spec, weather);
        if (_spans.Count == 0) return;

        float cellW = imageBounds.Width / WeatherAreas.Cells;
        float cellH = imageBounds.Height / WeatherAreas.Cells;

        DrawFillSpans(canvas, imageBounds, viewport, cellW, cellH);
        DrawPerimeterEdges(canvas, imageBounds, viewport, cellW, cellH, s);
    }

    /// <summary>
    /// Draws the merged horizontal fill rectangles that intersect <paramref name="viewport"/>.
    /// </summary>
    void DrawFillSpans(KitCanvas canvas, UiRect imageBounds, UiRect viewport, float cellW, float cellH)
    {
        float viewRight = viewport.X + viewport.Width;
        float viewBottom = viewport.Y + viewport.Height;

        for (int i = 0; i < _spans.Count; i++)
        {
            var span = _spans[i];
            float x0 = imageBounds.X + span.X0 * cellW;
            float x1 = imageBounds.X + span.X1 * cellW;
            float y0 = imageBounds.Y + span.Z * cellH;
            float y1 = imageBounds.Y + (span.Z + 1) * cellH;
            if (x1 < viewport.X || x0 > viewRight || y1 < viewport.Y || y0 > viewBottom) continue;

            canvas.Renderer.Rect(new UiRect(x0, y0, x1 - x0, y1 - y0), WorldMap.PvpZoneFillColour);
        }
    }

    /// <summary>
    /// Draws the merged horizontal and vertical perimeter border lines around the PvP zone cells.
    /// </summary>
    void DrawPerimeterEdges(KitCanvas canvas, UiRect imageBounds, UiRect viewport, float cellW, float cellH, float s)
    {
        float thickness = Math.Clamp(imageBounds.Width / 1400f, 1.5f, 2.8f) * s;
        float pad = thickness * 0.5f + 2f;

        for (int i = 0; i < _horizontalEdges.Count; i++)
        {
            var edge = _horizontalEdges[i];
            float y = imageBounds.Y + edge.Fixed * cellH;
            var a = new Vector2(imageBounds.X + edge.Start * cellW, y);
            var b = new Vector2(imageBounds.X + edge.End * cellW, y);
            if (WorldMap.SegmentTouchesViewport(a, b, viewport, pad))
                canvas.Renderer.Line(a, b, thickness, WorldMap.PvpZoneBorderColour);
        }

        for (int i = 0; i < _verticalEdges.Count; i++)
        {
            var edge = _verticalEdges[i];
            float x = imageBounds.X + edge.Fixed * cellW;
            var a = new Vector2(x, imageBounds.Y + edge.Start * cellH);
            var b = new Vector2(x, imageBounds.Y + edge.End * cellH);
            if (WorldMap.SegmentTouchesViewport(a, b, viewport, pad))
                canvas.Renderer.Line(a, b, thickness, WorldMap.PvpZoneBorderColour);
        }
    }

    #endregion

    #region Geometry

    /// <summary>
    /// Rebuilds the cached spans and perimeter edges whenever <paramref name="spec"/> or <see cref="WeatherWorld.Areas"/> changes.
    /// </summary>
    void EnsureGeometry(string spec, WeatherWorld weather)
    {
        if (string.Equals(_cachedSpec, spec, StringComparison.Ordinal) && ReferenceEquals(_cachedAreas, weather.Areas)) return;

        _cachedSpec = spec;
        _cachedAreas = weather.Areas;
        _spans.Clear();
        _horizontalEdges.Clear();
        _verticalEdges.Clear();

        var names = ParseZoneNames(spec);
        if (names.Count == 0) return;

        var mask = BuildMask(weather, names);
        BuildFillSpans(mask);
        BuildHorizontalEdges(mask);
        BuildVerticalEdges(mask);
    }

    /// <summary>
    /// Parses a comma-separated PvP zone spec into a case-insensitive set of biome group names or ids.
    /// </summary>
    static HashSet<string> ParseZoneNames(string spec)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string entry in spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            names.Add(entry);

        return names;
    }

    /// <summary>
    /// Builds the 64 × 64 cell membership mask for <paramref name="names"/> against <paramref name="weather"/>.
    /// </summary>
    static bool[] BuildMask(WeatherWorld weather, HashSet<string> names)
    {
        int n = WeatherAreas.Cells;
        var mask = new bool[n * n];
        var areas = weather.Areas;
        var data = weather.Data;

        for (int cz = 0; cz < n; cz++)
        {
            int row = cz * n;
            for (int cx = 0; cx < n; cx++)
            {
                var region = areas.RegionOf(data, cx, cz);
                mask[row + cx] = names.Contains(region.Name) || names.Contains(region.StringId);
            }
        }

        return mask;
    }

    /// <summary>
    /// Merges horizontally contiguous active cells in each row into <see cref="_spans"/>.
    /// </summary>
    void BuildFillSpans(bool[] mask)
    {
        int n = WeatherAreas.Cells;
        for (int cz = 0; cz < n; cz++)
        {
            int row = cz * n;
            int cx = 0;
            while (cx < n)
            {
                if (!mask[row + cx])
                {
                    cx++;
                    continue;
                }

                int start = cx;
                while (cx < n && mask[row + cx]) cx++;
                _spans.Add(new CellSpan(start, cx, cz));
            }
        }
    }

    /// <summary>
    /// Collects and merges horizontal perimeter edges where an active cell borders an inactive cell above or below.
    /// </summary>
    void BuildHorizontalEdges(bool[] mask)
    {
        int n = WeatherAreas.Cells;
        for (int cz = 0; cz < n; cz++)
        {
            CollectHorizontalRowEdges(mask, cz, cz - 1, cz);
            CollectHorizontalRowEdges(mask, cz, cz + 1, cz + 1);
        }
    }

    /// <summary>
    /// Merges horizontal boundary segments on row <paramref name="cz"/> against neighbor row <paramref name="neighborZ"/> at line
    /// <paramref name="lineZ"/>.
    /// </summary>
    void CollectHorizontalRowEdges(bool[] mask, int cz, int neighborZ, int lineZ)
    {
        int n = WeatherAreas.Cells;
        int row = cz * n;
        int neighborRow = neighborZ * n;
        bool hasNeighbor = (uint)neighborZ < (uint)n;
        int cx = 0;

        while (cx < n)
        {
            bool isEdge = mask[row + cx] && (!hasNeighbor || !mask[neighborRow + cx]);
            if (!isEdge)
            {
                cx++;
                continue;
            }

            int start = cx;
            while (cx < n && mask[row + cx] && (!hasNeighbor || !mask[neighborRow + cx])) cx++;
            _horizontalEdges.Add(new GridEdge(lineZ, start, cx));
        }
    }

    /// <summary>
    /// Collects and merges vertical perimeter edges where an active cell borders an inactive cell to the left or right.
    /// </summary>
    void BuildVerticalEdges(bool[] mask)
    {
        int n = WeatherAreas.Cells;
        for (int cx = 0; cx < n; cx++)
        {
            CollectVerticalColEdges(mask, cx, cx - 1, cx);
            CollectVerticalColEdges(mask, cx, cx + 1, cx + 1);
        }
    }

    /// <summary>
    /// Merges vertical boundary segments on column <paramref name="cx"/> against neighbor column <paramref name="neighborX"/> at line
    /// <paramref name="lineX"/>.
    /// </summary>
    void CollectVerticalColEdges(bool[] mask, int cx, int neighborX, int lineX)
    {
        int n = WeatherAreas.Cells;
        bool hasNeighbor = (uint)neighborX < (uint)n;
        int cz = 0;

        while (cz < n)
        {
            bool isEdge = mask[cz * n + cx] && (!hasNeighbor || !mask[cz * n + neighborX]);
            if (!isEdge)
            {
                cz++;
                continue;
            }

            int start = cz;
            while (cz < n && mask[cz * n + cx] && (!hasNeighbor || !mask[cz * n + neighborX])) cz++;
            _verticalEdges.Add(new GridEdge(lineX, start, cz));
        }
    }

    #endregion
}
