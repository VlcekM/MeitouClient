using System.Numerics;
using Meitou.Data.Gameplay.Construction;
using Meitou.Game.Rendering.Overlays;

namespace Meitou.Game.Building;

/// <summary>
/// Meitou only (docs/game/buildings-production.md "Town range ring"): while build mode holds a building, each of the player's outposts draws its
/// current radius as a red band on the ground; nearby roads (with red clearance strips when <c>--no-road-building</c> is active) are drawn whenever
/// the player turns on the world-roads overlay (<see cref="PlayerInterface.ShowWorldRoads"/>), turns on build mode's Roads toggle
/// (<see cref="BuildMode.ShowRoads"/>) while in build mode, or holds an exterior building under <c>--no-road-building</c>. Drawn by
/// <see cref="Rendering.Overlays.NavmeshOverlayRenderer"/> (<c>WorldGpu.TownRangeOverlay</c>); rebuilt only when the player's outposts, road rule or
/// coarse camera cell change.
/// </summary>
sealed class TownRangeRing(GameHost host)
{
    #region Ring

    /// <summary>
    /// The band's width inward from the radius, and how far above the terrain it is drawn so the ground does not swallow it.
    /// </summary>
    const float BandWidth = 10, Lift = 3;

    /// <summary>
    /// Coarse camera-cell size and view half-extent (X/Z) used when drawing nearby road no-build corridors in build mode.
    /// </summary>
    const float RoadCell = 500, RoadViewExtent = 5000;

    /// <summary>
    /// The longest segment of the circle.
    /// </summary>
    const float SegmentLength = 25;

    /// <summary>
    /// The fewest and most segments one ring has.
    /// </summary>
    const int MinSegments = 64, MaxSegments = 4096;

    /// <summary>
    /// The band's fill and its edges' colour.
    /// </summary>
    static readonly Vector4 FillColour = new(1f, 0.12f, 0.08f, 0.45f), EdgeColour = new(1f, 0.2f, 0.12f, 0.95f);

    /// <summary>
    /// The outposts (number, centre, radius) the band was last built for; null while it is hidden.
    /// </summary>
    (int Number, Vector3 Position, float Radius)[]? _shown;

    /// <summary>
    /// The coarse road-corridor view state (enabled, clearance margin, cell X, cell Z) the mesh was last built for.
    /// </summary>
    (bool Active, float Margin, int CellX, int CellZ) _shownRoads;

    /// <summary>
    /// Once a frame: shows outpost rings in build mode and nearby road overlays when enabled in normal view, while build mode's Roads toggle is on
    /// inside build mode, or while placing under <c>--no-road-building</c>, rebuilding when outposts, margin or coarse camera cell changed, else
    /// hides them.
    /// </summary>
    internal void Update()
    {
        if (host.Gpu?.TownRangeOverlay is not { } overlay) return;
        if (host.Player.TitleOpen || host.Nav is null)
        {
            overlay.Visible = false;
            _shown = null;
            _shownRoads = default;
            return;
        }

        bool buildMode = host.Player.Build.BuildModeOn;
        var current = buildMode ? host.Player.Build.CurrentBuilding() : null;
        (int Number, Vector3 Position, float Radius)[] towns = current is not null ? PlayerTowns() : [];
        var roads = host.PopData?.Roads ?? host.Nav.Walkability.Roads;
        bool noRoadBuilding = host.Session.CurrentSnapshot.Rules.NoRoadBuilding;
        bool showRoads = roads is not null
            && (host.Player.ShowWorldRoads
                || (buildMode
                    && (host.Player.Build.ShowRoads
                        || (current is not null && noRoadBuilding && PlacementRules.BlocksRoad(current, inOwnedBuilding: false)))));
        if (towns.Length == 0 && !showRoads)
        {
            overlay.Visible = false;
            _shown = null;
            _shownRoads = default;
            return;
        }

        float margin = noRoadBuilding ? PlacementRules.RoadBlockMargin : 0f;
        var target = host.Session.Camera.Current.Target;
        var roadKey = showRoads
            ? (true, margin, (int)MathF.Floor(target.X / RoadCell), (int)MathF.Floor(target.Z / RoadCell))
            : default;

        overlay.Visible = true;
        if (_shown is not null && _shown.AsSpan().SequenceEqual(towns) && _shownRoads == roadKey) return;

        _shown = towns;
        _shownRoads = roadKey;
        var (origin, fill, edges) = Geometry(towns, showRoads ? roads : null, margin, target);
        overlay.SetMesh(origin, fill, edges);
    }

    /// <summary>
    /// The player faction's outposts and any allied outposts permitting the viewer to build in the latest snapshot.
    /// </summary>
    (int Number, Vector3 Position, float Radius)[] PlayerTowns()
    {
        var snapshot = host.Session.CurrentSnapshot;
        return
        [
            .. snapshot.Outposts
                .Where(o => o.Radius > 0 && Ui.DiplomacySection.CanBuildInOutpost(snapshot, o))
                .Select(o => (o.Number, o.Position, o.Radius))
        ];
    }

    /// <summary>
    /// Every ring's band (triangles) and its inner and outer edges (lines), plus nearby road ribbons and optional no-build clearance strips when
    /// <paramref name="roads"/> is set.
    /// </summary>
    (Vector3 Origin, float[] Fill, float[] Edges) Geometry(
        (int Number, Vector3 Position, float Radius)[] towns, Simulation.Towns.RoadNetwork? roads, float clearanceMargin, Vector3 cameraTarget)
    {
        Vector3? origin = towns.Length > 0 ? towns[0].Position : null;
        var fill = new List<float>();
        var edges = new List<float>();
        if (origin is { } o)
        {
            foreach (var town in towns) AddRing(town.Position, town.Radius, o, fill, edges);
        }

        if (roads is not null)
        {
            RoadOverlayGeometry.Append(roads, host.Nav!.Walkability.TerrainHeight,
                cameraTarget.X - RoadViewExtent, cameraTarget.Z - RoadViewExtent,
                cameraTarget.X + RoadViewExtent, cameraTarget.Z + RoadViewExtent,
                Lift, clearanceMargin, ref origin, fill, edges);
        }

        return (origin ?? Vector3.Zero, [.. fill], [.. edges]);
    }

    /// <summary>
    /// Adds one ring: a band from <paramref name="radius"/> inward by <see cref="BandWidth"/>, following the terrain.
    /// </summary>
    void AddRing(Vector3 centre, float radius, Vector3 origin, List<float> fill, List<float> edges)
    {
        int segments = Math.Clamp((int)MathF.Ceiling(2 * MathF.PI * radius / SegmentLength), MinSegments, MaxSegments);
        var (outerA, innerA) = Pair(centre, radius, 0, origin);
        for (int k = 1; k <= segments; k++)
        {
            var (outerB, innerB) = Pair(centre, radius, 2 * MathF.PI * k / segments, origin);
            AddQuad(fill, outerA, outerB, innerB, innerA);
            AddLine(edges, outerA, outerB);
            AddLine(edges, innerA, innerB);
            (outerA, innerA) = (outerB, innerB);
        }
    }

    /// <summary>
    /// The band's outer and inner points at <paramref name="angle"/>, on the terrain, relative to <paramref name="origin"/>.
    /// </summary>
    (Vector3 Outer, Vector3 Inner) Pair(Vector3 centre, float radius, float angle, Vector3 origin)
    {
        var direction = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
        return (OnGround(centre, direction * radius, origin), OnGround(centre, direction * (radius - BandWidth), origin));
    }

    /// <summary>
    /// The terrain point at <paramref name="offset"/> (X/Z) from <paramref name="centre"/>, lifted, relative to <paramref name="origin"/>.
    /// </summary>
    Vector3 OnGround(Vector3 centre, Vector2 offset, Vector3 origin)
    {
        float x = centre.X + offset.X;
        float z = centre.Z + offset.Y;
        float y = host.Nav!.Walkability.TerrainHeight(x, z) + Lift;
        return new Vector3(x, y, z) - origin;
    }

    /// <summary>
    /// Adds the quad a-b-c-d as two triangles.
    /// </summary>
    static void AddQuad(List<float> to, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        Add(to, a, FillColour);
        Add(to, b, FillColour);
        Add(to, c, FillColour);
        Add(to, a, FillColour);
        Add(to, c, FillColour);
        Add(to, d, FillColour);
    }

    /// <summary>
    /// Adds an edge line from <paramref name="a"/> to <paramref name="b"/>.
    /// </summary>
    static void AddLine(List<float> to, Vector3 a, Vector3 b)
    {
        Add(to, a, EdgeColour);
        Add(to, b, EdgeColour);
    }

    /// <summary>
    /// Adds one vertex: position and colour (<see cref="Rendering.Overlays.NavmeshOverlayRenderer.Stride"/> floats).
    /// </summary>
    static void Add(List<float> to, Vector3 p, Vector4 c) => to.AddRange([p.X, p.Y, p.Z, c.X, c.Y, c.Z, c.W]);

    #endregion
}
