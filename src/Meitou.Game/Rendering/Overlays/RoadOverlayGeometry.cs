using System.Numerics;
using Meitou.Simulation.Towns;

namespace Meitou.Game.Rendering.Overlays;

/// <summary>
/// Builds terrain-draped road ribbon and optional no-build clearance geometry in <see cref="NavmeshOverlayRenderer"/> vertex layout (position
/// relative to an origin + RGBA), shared by Shift+F11 (<see cref="DevTools.DebugOverlays"/>) and build mode (<see cref="Building.TownRangeRing"/>).
/// </summary>
static class RoadOverlayGeometry
{
    /// <summary>
    /// Fallback half-width for roads whose record leaves <c>width</c> at 0 so they remain visible as ribbons.
    /// </summary>
    const float MinHalfWidth = 20;

    /// <summary>
    /// Maximum world-unit step between terrain samples along a road ribbon and along an outer no-build clearance band.
    /// </summary>
    const float RibbonStep = 40, MarginStep = 80;

    /// <summary>
    /// Inward width of the red boundary strip drawn along the outer edge of a no-build road corridor.
    /// </summary>
    const float MarginBandWidth = 18;

    /// <summary>
    /// Road ribbon fill, road edge/centreline, and no-build margin band colours.
    /// </summary>
    static readonly Vector4 RoadFill = new(1f, 0.72f, 0.14f, 0.32f),
        RoadEdge = new(1f, 0.85f, 0.28f, 0.92f),
        RoadCentre = new(1f, 0.96f, 0.6f, 0.95f),
        MarginFill = new(1f, 0.14f, 0.1f, 0.28f),
        MarginEdge = new(1f, 0.25f, 0.18f, 0.9f);

    /// <summary>
    /// Appends every road of <paramref name="roads"/> touching the X/Z box [<paramref name="minX"/>, <paramref name="maxX"/>] x
    /// [<paramref name="minZ"/>, <paramref name="maxZ"/>] into <paramref name="fill"/> and <paramref name="edges"/>, draped over
    /// <paramref name="terrainHeight"/> at <paramref name="lift"/>. When <paramref name="clearanceMargin"/> is positive, also draws the outer
    /// no-build boundary strip at <c>width * 0.5 + clearanceMargin</c> on both sides.
    /// </summary>
    public static void Append(
        RoadNetwork roads, Func<float, float, float> terrainHeight, float minX, float minZ, float maxX, float maxZ,
        float lift, float clearanceMargin, ref Vector3? origin, List<float> fill, List<float> edges)
    {
        float margin = MathF.Max(0, clearanceMargin);
        float expand = MathF.Max(roads.MaxWidth * 0.5f, MinHalfWidth) + margin;
        var indices = new List<int>();
        roads.RoadsInBounds(minX - expand, minZ - expand, maxX + expand, maxZ + expand, indices);
        if (indices.Count == 0) return;

        foreach (int road in indices)
        {
            var points = roads.PointsOf(road);
            if (points.Length < 2) continue;

            float roadHalf = roads.WidthOf(road) * 0.5f;
            float ribbonHalf = MathF.Max(roadHalf, MinHalfWidth);
            float clearHalf = margin > 0 ? roadHalf + margin : 0;
            float segExpand = MathF.Max(ribbonHalf, clearHalf);

            for (int i = 0; i + 1 < points.Length; i++)
            {
                var a = points[i];
                var b = points[i + 1];
                if (!TouchesBox(a, b, segExpand, minX, minZ, maxX, maxZ)) continue;

                var delta = b - a;
                float length = delta.Length();
                if (length <= 0.001f) continue;

                var perp = new Vector2(-delta.Y / length, delta.X / length);
                origin ??= Round(Sample(a, terrainHeight, lift));
                var o = origin.Value;

                AppendRibbon(a, b, perp, length, ribbonHalf, terrainHeight, lift, o, fill, edges);
                if (clearHalf > 0)
                    AppendClearance(a, b, perp, length, clearHalf, terrainHeight, lift, o, fill, edges);
            }
        }
    }

    /// <summary>
    /// Whether the bounding box of segment <paramref name="a"/>..<paramref name="b"/> expanded by <paramref name="expand"/> overlaps the box.
    /// </summary>
    static bool TouchesBox(Vector2 a, Vector2 b, float expand, float minX, float minZ, float maxX, float maxZ) =>
        MathF.Max(a.X, b.X) + expand >= minX
        && MathF.Min(a.X, b.X) - expand <= maxX
        && MathF.Max(a.Y, b.Y) + expand >= minZ
        && MathF.Min(a.Y, b.Y) - expand <= maxZ;

    /// <summary>
    /// Appends one subdivided road ribbon (translucent fill, outer borders and centreline).
    /// </summary>
    static void AppendRibbon(
        Vector2 a, Vector2 b, Vector2 perp, float length, float halfWidth, Func<float, float, float> terrainHeight, float lift, Vector3 origin,
        List<float> fill, List<float> edges)
    {
        int steps = Math.Max(1, (int)MathF.Ceiling(length / RibbonStep));
        var offset = perp * halfWidth;
        var prevL = Sample(a - offset, terrainHeight, lift) - origin;
        var prevR = Sample(a + offset, terrainHeight, lift) - origin;
        var prevC = Sample(a, terrainHeight, lift) - origin;

        for (int s = 1; s <= steps; s++)
        {
            var p = Vector2.Lerp(a, b, s / (float)steps);
            var curL = Sample(p - offset, terrainHeight, lift) - origin;
            var curR = Sample(p + offset, terrainHeight, lift) - origin;
            var curC = Sample(p, terrainHeight, lift) - origin;

            AddQuad(fill, prevL, curL, curR, prevR, RoadFill);
            AddLine(edges, prevL, curL, RoadEdge);
            AddLine(edges, prevR, curR, RoadEdge);
            AddLine(edges, prevC, curC, RoadCentre);

            (prevL, prevR, prevC) = (curL, curR, curC);
        }
    }

    /// <summary>
    /// Appends the red no-build boundary strips along both sides of a road segment at <paramref name="clearHalf"/> from the centreline.
    /// </summary>
    static void AppendClearance(
        Vector2 a, Vector2 b, Vector2 perp, float length, float clearHalf, Func<float, float, float> terrainHeight, float lift, Vector3 origin,
        List<float> fill, List<float> edges)
    {
        int steps = Math.Max(1, (int)MathF.Ceiling(length / MarginStep));
        float innerHalf = MathF.Max(0, clearHalf - MarginBandWidth);
        AppendBoundaryStrip(a, b, -perp, steps, clearHalf, innerHalf, terrainHeight, lift, origin, fill, edges);
        AppendBoundaryStrip(a, b, perp, steps, clearHalf, innerHalf, terrainHeight, lift, origin, fill, edges);
    }

    /// <summary>
    /// Appends one side's outer no-build boundary strip from <paramref name="outerDist"/> inward to <paramref name="innerDist"/> along
    /// <paramref name="side"/>.
    /// </summary>
    static void AppendBoundaryStrip(
        Vector2 a, Vector2 b, Vector2 side, int steps, float outerDist, float innerDist, Func<float, float, float> terrainHeight, float lift,
        Vector3 origin, List<float> fill, List<float> edges)
    {
        var outerOff = side * outerDist;
        var innerOff = side * innerDist;
        var prevO = Sample(a + outerOff, terrainHeight, lift) - origin;
        var prevI = Sample(a + innerOff, terrainHeight, lift) - origin;

        for (int s = 1; s <= steps; s++)
        {
            var p = Vector2.Lerp(a, b, s / (float)steps);
            var curO = Sample(p + outerOff, terrainHeight, lift) - origin;
            var curI = Sample(p + innerOff, terrainHeight, lift) - origin;

            AddQuad(fill, prevO, curO, curI, prevI, MarginFill);
            AddLine(edges, prevO, curO, MarginEdge);

            (prevO, prevI) = (curO, curI);
        }
    }

    /// <summary>
    /// Samples the terrain at <paramref name="p"/> (X/Z) and lifts it by <paramref name="lift"/>.
    /// </summary>
    static Vector3 Sample(Vector2 p, Func<float, float, float> terrainHeight, float lift) =>
        new(p.X, terrainHeight(p.X, p.Y) + lift, p.Y);

    /// <summary>
    /// Rounds each component of <paramref name="v"/> for a stable overlay origin.
    /// </summary>
    static Vector3 Round(Vector3 v) => new(MathF.Round(v.X), MathF.Round(v.Y), MathF.Round(v.Z));

    /// <summary>
    /// Adds quad <paramref name="a"/>-<paramref name="b"/>-<paramref name="c"/>-<paramref name="d"/> as two triangles.
    /// </summary>
    static void AddQuad(List<float> to, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector4 colour)
    {
        Add(to, a, colour);
        Add(to, b, colour);
        Add(to, c, colour);
        Add(to, a, colour);
        Add(to, c, colour);
        Add(to, d, colour);
    }

    /// <summary>
    /// Adds a line segment from <paramref name="a"/> to <paramref name="b"/>.
    /// </summary>
    static void AddLine(List<float> to, Vector3 a, Vector3 b, Vector4 colour)
    {
        Add(to, a, colour);
        Add(to, b, colour);
    }

    /// <summary>
    /// Adds one vertex in <see cref="NavmeshOverlayRenderer.Stride"/> layout.
    /// </summary>
    static void Add(List<float> to, Vector3 p, Vector4 c) => to.AddRange([p.X, p.Y, p.Z, c.X, c.Y, c.Z, c.W]);
}
