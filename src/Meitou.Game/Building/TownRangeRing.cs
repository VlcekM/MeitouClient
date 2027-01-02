using System.Numerics;
using Meitou.Data.Gameplay.Construction;
using Meitou.Game.Host;
using Meitou.Game.Rendering.Overlays;

namespace Meitou.Game.Building;

/// <summary>
/// The town limits (docs/game/buildings-production.md "Town range ring"): with <see cref="PlayerInterface.ShowTownLimits"/> on, a white ground
/// circle with a 20-unit tall fading gradient wall round the player's towns in build mode, round the town of the hovered town panel, and round
/// every town near the camera while the level editor is open (as the original's editor circles its towns; the rest is Meitou's own). With it
/// off, the red band while holding a building. With limits on, nearby foreign clan build limits appear in red. Nearby roads
/// (with red clearance strips when <c>--no-road-building</c> is active) are
/// drawn whenever the player turns on the world-roads overlay (<see cref="PlayerInterface.ShowWorldRoads"/>), turns on build mode's Roads
/// toggle (<see cref="BuildMode.ShowRoads"/>) while in build mode, or holds an exterior building under <c>--no-road-building</c>. Drawn by
/// <see cref="Rendering.Overlays.NavmeshOverlayRenderer"/> (<c>WorldGpu.TownRangeOverlay</c>); rebuilt only when the shown towns, road rule or
/// coarse camera cell change.
/// </summary>
sealed class TownRangeRing(GameHost host)
{
    #region Ring

    /// <summary>
    /// The red band's width inward from the radius, and how far above the terrain it is drawn so the ground does not swallow it.
    /// </summary>
    const float BandWidth = 10, Lift = 3;

    /// <summary>
    /// The white town limit ground strip's inward width and its vertical fading wall height.
    /// </summary>
    const float LimitBandWidth = 6, LimitWallHeight = 20;

    /// <summary>
    /// Camera cell size for road ribbons and the view extent for nearby roads and foreign outpost limits.
    /// </summary>
    const float RoadCell = 500, ViewExtent = 5000;

    /// <summary>
    /// The longest segment of the circle.
    /// </summary>
    const float SegmentLength = 25;

    /// <summary>
    /// The fewest and most segments one ring has.
    /// </summary>
    const int MinSegments = 64, MaxSegments = 4096;

    /// <summary>
    /// The red build-limit band's fill and its edges' colour.
    /// </summary>
    static readonly Vector4 FillColour = new(1f, 0.12f, 0.08f, 0.45f), EdgeColour = new(1f, 0.2f, 0.12f, 0.95f);

    /// <summary>
    /// The white town-limit ground circle and vertical fading wall colours.
    /// </summary>
    static readonly Vector4 LimitEdgeColour = new(1f, 1f, 1f, 0.95f),
        LimitGroundOuter = new(1f, 1f, 1f, 0.65f),
        LimitGroundInner = new(1f, 1f, 1f, 0f),
        LimitWallBottom = new(1f, 1f, 1f, 0.40f),
        LimitWallTop = new(1f, 1f, 1f, 0f);

    /// <summary>
    /// The white-wall towns (number, centre, radius) the mesh was last built for; null while hidden.
    /// </summary>
    (int Number, Vector3 Position, float Radius)[]? _shownLimits;

    /// <summary>
    /// The red-band outposts (number, centre, radius) the mesh was last built for; null while hidden.
    /// </summary>
    (int Number, Vector3 Position, float Radius)[]? _shownRed;

    /// <summary>
    /// The level's towns with a radius (number, centre, radius), and the snapshot's list of towns they were read with.
    /// </summary>
    (int Number, Vector3 Position, float Radius)[] _levelTowns = [];

    /// <summary>
    /// See <see cref="_levelTowns"/>.
    /// </summary>
    IReadOnlyList<Simulation.Publishing.SiteView>? _levelTownsOf;

    /// <summary>
    /// The coarse road-corridor view state (enabled, clearance margin, cell X, cell Z) the mesh was last built for.
    /// </summary>
    (bool Active, float Margin, int CellX, int CellZ) _shownRoads;

    /// <summary>
    /// Once a frame, refresh the town and road overlays when the shown boundaries, margin or coarse road camera cell change.
    /// </summary>
    internal void Update()
    {
        if (host.Gpu?.TownRangeOverlay is not { } overlay) return;
        if (host.Player.TitleOpen || host.Nav is null)
        {
            Hide(overlay);
            return;
        }

        bool buildMode = host.Player.Build.BuildModeOn;
        var current = buildMode ? host.Player.Build.CurrentBuilding() : null;
        var target = host.Session.Camera.Current.Target;
        bool showLimits = host.Player.ShowTownLimits;
        var limitTowns = showLimits ? LimitTowns(buildMode, target) : [];
        var redTowns = RedTowns(current, target, buildMode);

        var roads = host.PopData?.Roads ?? host.Nav.Walkability.Roads;
        bool noRoadBuilding = host.Session.CurrentSnapshot.Rules.NoRoadBuilding;
        bool showRoads = roads is not null && ShowRoads(current, buildMode, noRoadBuilding);
        if (limitTowns.Length == 0 && redTowns.Length == 0 && !showRoads)
        {
            Hide(overlay);
            return;
        }

        float margin = noRoadBuilding ? PlacementRules.RoadBlockMargin : 0f;
        var roadKey = showRoads
            ? (true, margin, (int)MathF.Floor(target.X / RoadCell), (int)MathF.Floor(target.Z / RoadCell))
            : default;

        overlay.Visible = true;
        if (_shownLimits is not null
            && _shownRed is not null
            && _shownLimits.AsSpan().SequenceEqual(limitTowns)
            && _shownRed.AsSpan().SequenceEqual(redTowns)
            && _shownRoads == roadKey)
        {
            return;
        }

        _shownLimits = limitTowns;
        _shownRed = redTowns;
        _shownRoads = roadKey;
        var (origin, fill, edges) = Geometry(limitTowns, redTowns, showRoads ? roads : null, margin, target);
        overlay.SetMesh(origin, fill, edges);
    }

    /// <summary>
    /// Either road toggle can show roads. A building subject to road clearance also shows them while held.
    /// </summary>
    bool ShowRoads(BuildingBuildData? current, bool buildMode, bool noRoadBuilding) =>
        host.Player.ShowWorldRoads || buildMode && (host.Player.Build.ShowRoads
            || current is not null && noRoadBuilding && PlacementRules.BlocksRoad(current, inOwnedBuilding: false));

    /// <summary>
    /// Hides the overlay and clears cached state.
    /// </summary>
    void Hide(NavmeshOverlayRenderer overlay)
    {
        overlay.Visible = false;
        _shownLimits = null;
        _shownRed = null;
        _shownRoads = default;
    }

    /// <summary>
    /// The towns drawn with the white ground circle and fading vertical wall: buildable outposts in build mode, those and the level's towns near
    /// <paramref name="target"/> while the level editor is open, plus the hovered town-panel town when not already included.
    /// </summary>
    (int Number, Vector3 Position, float Radius)[] LimitTowns(bool buildMode, Vector3 target)
    {
        var hovered = host.Player.TownPanel.PanelHovered ? host.Player.TownPanel.ActiveTown() : null;
        bool editor = host.Player.LevelEditorPanel.LevelEditor;
        if (!buildMode && !editor)
        {
            return hovered is { Radius: > 0 }
                ? [(hovered.Number, hovered.Position, hovered.Radius)]
                : [];
        }

        // The editor's own town stands for its twin.
        var towns = editor ? [.. PlayerTowns(twins: false), .. LevelTowns(target)] : PlayerTowns();
        if (hovered is not { Radius: > 0 } || (editor && hovered.Twin) || towns.Any(t => t.Number == hovered.Number)) return towns;

        return [.. towns, (hovered.Number, hovered.Position, hovered.Radius)];
    }

    /// <summary>
    /// The level's towns whose circle comes within <see cref="ViewExtent"/> of <paramref name="target"/>. Nest markers and towns the editor
    /// deleted have no radius; a player faction's town has its twin's, which grows with its buildings.
    /// </summary>
    IEnumerable<(int Number, Vector3 Position, float Radius)> LevelTowns(Vector3 target)
    {
        var sites = host.Session.CurrentSnapshot.Sites;
        if (!ReferenceEquals(sites, _levelTownsOf))
        {
            _levelTownsOf = sites;
            _levelTowns = [.. ReadLevelTowns(sites).Where(t => t.Radius > 0)];
        }

        var at = new Vector2(target.X, target.Z);
        var twins = host.Session.CurrentSnapshot.Outposts.Where(o => o.Twin).ToList();
        var towns = _levelTowns.Select(t => twins.Find(o => o.Position == t.Position) is { } twin ? t with { Radius = twin.Radius } : t);
        return towns.Where(t => MathF.Abs(Vector2.Distance(at, new(t.Position.X, t.Position.Z)) - t.Radius) <= ViewExtent);
    }

    /// <summary>
    /// The level's towns, numbered as the town panel does (<see cref="Simulation.Production.OutpostSnapshot.Number"/>: below 0, so none is taken for
    /// an outpost): the running world's, or on a client those of the snapshot with the radius of their TOWN record.
    /// </summary>
    IEnumerable<(int Number, Vector3 Position, float Radius)> ReadLevelTowns(IReadOnlyList<Simulation.Publishing.SiteView> sites)
    {
        if (host.Session is WorldSession && host.PopData is { } data)
            return data.Sites.Select(s => (-(s.Index + 1), s.Position, s.Town.Radius));

        return host.BuildingSync.ReplicaTowns(sites).Select(t => (-(t.Index + 1), t.Site.Position, t.Site.Name.Length > 0 ? t.Town.Radius : 0));
    }

    /// <summary>
    /// With limits enabled, show the selected building's clearance from nearby clan outposts. An ally's white ring already marks the inner
    /// boundary of its buffer. With limits disabled keep the original band around usable towns.
    /// </summary>
    (int Number, Vector3 Position, float Radius)[] RedTowns(BuildingBuildData? building, Vector3 target, bool buildMode)
    {
        if (!buildMode) return [];
        if (!host.Player.ShowTownLimits) return building is null ? [] : PlayerTowns();

        var snapshot = host.Session.CurrentSnapshot;
        if (snapshot.Viewer.Mode != Simulation.Player.PlayerMode.FreeClans) return [];

        var build = host.Player.Build;
        building ??= build.Gizmo.TargetInfo(build)?.Data;
        if (building is null) return [];

        List<(int, Vector3, float)> rings = [];
        foreach (var town in snapshot.Outposts)
        {
            if (town.Twin || town.Owner == snapshot.Viewer.Faction || town.Radius <= 0) continue;

            float radius = PlacementRules.ClanBlockRadius(town.Radius, building.CreatesPlayerTown);
            float distance = Vector2.Distance(new(target.X, target.Z), new(town.Position.X, town.Position.Z));
            if (MathF.Abs(distance - radius) > ViewExtent) continue;
            if (radius == town.Radius && Ui.DiplomacySection.CanBuildInOutpost(snapshot, town)) continue;

            rings.Add((town.Number, town.Position, radius));
        }

        return [.. rings];
    }

    /// <summary>
    /// The player faction's outposts and any allied outposts permitting the viewer to build in the latest snapshot.
    /// </summary>
    (int Number, Vector3 Position, float Radius)[] PlayerTowns(bool twins = true)
    {
        var snapshot = host.Session.CurrentSnapshot;
        return
        [
            .. snapshot.Outposts
                .Where(o => o.Radius > 0 && (twins || !o.Twin) && Ui.DiplomacySection.CanBuildInOutpost(snapshot, o))
                .Select(o => (o.Number, o.Position, o.Radius))
        ];
    }

    /// <summary>
    /// White town-limit walls, red build-limit bands, and nearby road ribbons with optional no-build clearance strips when <paramref name="roads"/>
    /// is set.
    /// </summary>
    (Vector3 Origin, float[] Fill, float[] Edges) Geometry(
        (int Number, Vector3 Position, float Radius)[] limitTowns, (int Number, Vector3 Position, float Radius)[] redTowns,
        Simulation.Towns.RoadNetwork? roads, float clearanceMargin, Vector3 cameraTarget)
    {
        Vector3? origin = limitTowns.Length > 0
            ? limitTowns[0].Position
            : redTowns.Length > 0
                ? redTowns[0].Position
                : null;
        var fill = new List<float>();
        var edges = new List<float>();
        if (origin is { } o)
        {
            foreach (var town in limitTowns) AddLimitRing(town.Position, town.Radius, o, fill, edges);
            foreach (var town in redTowns) AddRing(town.Position, town.Radius, o, fill, edges);
        }

        if (roads is not null)
        {
            RoadOverlayGeometry.Append(roads, host.Nav!.Walkability.TerrainHeight,
                cameraTarget.X - ViewExtent, cameraTarget.Z - ViewExtent,
                cameraTarget.X + ViewExtent, cameraTarget.Z + ViewExtent,
                Lift, clearanceMargin, ref origin, fill, edges);
        }

        return (origin ?? Vector3.Zero, [.. fill], [.. edges]);
    }

    /// <summary>
    /// Adds one white town-limit ring: a ground line, an inward-fading ground strip, and a <see cref="LimitWallHeight"/>-tall vertical gradient
    /// wall fading to transparent at the top.
    /// </summary>
    void AddLimitRing(Vector3 centre, float radius, Vector3 origin, List<float> fill, List<float> edges)
    {
        int segments = Math.Clamp((int)MathF.Ceiling(2 * MathF.PI * radius / SegmentLength), MinSegments, MaxSegments);
        float innerRadius = MathF.Max(0, radius - LimitBandWidth);
        var (outerA, innerA) = Pair(centre, radius, innerRadius, 0, origin);
        var topA = outerA + new Vector3(0, LimitWallHeight, 0);
        for (int k = 1; k <= segments; k++)
        {
            var (outerB, innerB) = Pair(centre, radius, innerRadius, 2 * MathF.PI * k / segments, origin);
            var topB = outerB + new Vector3(0, LimitWallHeight, 0);
            AddGradientQuad(fill, outerA, outerB, innerB, innerA, LimitGroundOuter, LimitGroundInner);
            AddGradientQuad(fill, outerA, outerB, topB, topA, LimitWallBottom, LimitWallTop);
            AddLine(edges, outerA, outerB, LimitEdgeColour);
            (outerA, innerA, topA) = (outerB, innerB, topB);
        }
    }

    /// <summary>
    /// Adds one red ring: a band from <paramref name="radius"/> inward by <see cref="BandWidth"/>, following the terrain.
    /// </summary>
    void AddRing(Vector3 centre, float radius, Vector3 origin, List<float> fill, List<float> edges)
    {
        int segments = Math.Clamp((int)MathF.Ceiling(2 * MathF.PI * radius / SegmentLength), MinSegments, MaxSegments);
        float innerRadius = radius - BandWidth;
        var (outerA, innerA) = Pair(centre, radius, innerRadius, 0, origin);
        for (int k = 1; k <= segments; k++)
        {
            var (outerB, innerB) = Pair(centre, radius, innerRadius, 2 * MathF.PI * k / segments, origin);
            AddGradientQuad(fill, outerA, outerB, innerB, innerA, FillColour, FillColour);
            AddLine(edges, outerA, outerB, EdgeColour);
            AddLine(edges, innerA, innerB, EdgeColour);
            (outerA, innerA) = (outerB, innerB);
        }
    }

    /// <summary>
    /// The outer and inner points at <paramref name="angle"/>, on the terrain, relative to <paramref name="origin"/>.
    /// </summary>
    (Vector3 Outer, Vector3 Inner) Pair(Vector3 centre, float outerRadius, float innerRadius, float angle, Vector3 origin)
    {
        var direction = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
        return (OnGround(centre, direction * outerRadius, origin), OnGround(centre, direction * innerRadius, origin));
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
    /// Adds the quad a-b-c-d as two triangles with <paramref name="edgeAB"/> on vertices a and b and <paramref name="edgeCD"/> on c and d.
    /// </summary>
    static void AddGradientQuad(List<float> to, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector4 edgeAB, Vector4 edgeCD)
    {
        Add(to, a, edgeAB);
        Add(to, b, edgeAB);
        Add(to, c, edgeCD);
        Add(to, a, edgeAB);
        Add(to, c, edgeCD);
        Add(to, d, edgeCD);
    }

    /// <summary>
    /// Adds an edge line from <paramref name="a"/> to <paramref name="b"/>.
    /// </summary>
    static void AddLine(List<float> to, Vector3 a, Vector3 b, Vector4 colour)
    {
        Add(to, a, colour);
        Add(to, b, colour);
    }

    /// <summary>
    /// Adds one vertex: position and colour (<see cref="Rendering.Overlays.NavmeshOverlayRenderer.Stride"/> floats).
    /// </summary>
    static void Add(List<float> to, Vector3 p, Vector4 c) => to.AddRange([p.X, p.Y, p.Z, c.X, c.Y, c.Z, c.W]);

    #endregion
}
