using System.Numerics;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Game.Building;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Progression;

/// <summary>
/// Furnishes the district roads and joins their gates to the terrain-following curtains.
/// </summary>
sealed class HubStreets(World world, TownSite site, TownSwaps swaps, List<TownBuilding> additions, int selected, HubFoundations pads)
{
    #region Street furniture

    /// <summary>
    /// Original Hub street fixtures and market stalls.
    /// </summary>
    internal const string Torch = "42309-Newwworld.mod", Bench = "3461-otto.mod", StallA = "5248-TwoStorey.mod", StallB = "5251-TwoStorey.mod";

    /// <summary>
    /// Clearance around the midpoint of each new wall panel.
    /// </summary>
    internal const float WallClearance = 105;

    /// <summary>
    /// One quarter turn along a street.
    /// </summary>
    const float Quarter = MathF.PI / 2;

    /// <summary>
    /// Four lit street corners per tier, also used to distribute the civilian population. Keep each corner's index stable.
    /// </summary>
    static readonly (int X, int Z)[][] Corners =
    [
        [(900, 450), (331, -1190), (1780, -750), (662, 1175)],
        [(-605, 2380), (-35, -1970), (1130, -1640), (1040, 1650)],
        [(-1800, -1145), (-1985, -315), (2080, 1930), (-575, 2960)],
        [(-2820, 418), (-2285, 375), (2540, -1165), (2940, -565)],
        [(-3060, 1300), (-3020, -1400), (-610, 3240), (1870, 264)],
    ];

    /// <summary>
    /// Tall road lamp.
    /// </summary>
    const string Lantern = "5332-gamedata.base";

    /// <summary>
    /// Planned cumulative civilian walker count at <paramref name="tier"/>.
    /// </summary>
    internal static int Walkers(int tier)
    {
        int count = 0;
        int limit = Math.Clamp(tier, 0, Corners.Length);
        for (int i = 0; i < limit; i++) count += Corners[i].Length;

        return count * HubPedestrians.WalkersPerCorner;
    }

    /// <summary>
    /// Keep a lane through the east gate at Z = -82 and run the cross streets between the shop fronts.
    /// </summary>
    void Furnish()
    {
        FurnishRoads();
        Place("west-light", Torch, 710, -30);
        Place("watch-light", Torch, 934, -375);
        Place("watch-seat", Bench, 710, -139, Quarter);
        Place("watch-tent", StallB, 584, 430, -1.2f);
        Place("watch-water", "12840-nodes_otto.mod", 620, 487);
        if (selected < 2) return;

        Place("yard-light", Torch, 1216, 79);
        Place("yard-dummy", "898-gamedata.base", 1212, 183, 0.3f);
        Place("yard-dummy-b", "898-gamedata.base", 1212, 226, -0.3f);
        Place("yard-bench", Bench, 1212, 325, Quarter);
        Place("yard-tank", "12840-nodes_otto.mod", 1263, -300);
        if (selected < 3) return;

        Place("market-light", Torch, 1300, -141);
        Place("market-a", StallA, 1330, 245, Quarter);
        Place("market-b", StallB, 1330, 312, Quarter);
        Place("market-c", "5253-TwoStorey.mod", 1330, 379, Quarter);
        Place("market-seat", Bench, 1360, 449, Quarter);
        if (selected < 4) return;

        Place("clinic-light", Torch, 1595, 125);
        Place("clinic-shade", "18026-small_changes_otto.mod", 1579, 60, Quarter);
        Place("clinic-bench", Bench, 1579, 60, -Quarter);
        Place("clinic-tank", "12840-nodes_otto.mod", 1578, -290);
        Place("clinic-light-b", Torch, 1600, 416);
        if (selected < 5) return;

        Place("east-light", Torch, 1905, 208);
        Place("east-tent", StallA, 1880, 5, -Quarter);
        Place("east-tent-b", StallB, 1870, -178, -Quarter);
        Place("east-light-b", Torch, 1895, -131);
        Place("wind", "40636-Newwworld.mod", 1930, 650, 0.5f);
    }

    /// <summary>
    /// Regularly spaced street lanterns mark the edges of the lanes, leaving the middle free for traffic.
    /// </summary>
    void FurnishRoads()
    {
        for (int tier = 1; tier <= selected; tier++)
        {
            var row = Corners[tier - 1];
            for (int i = 0; i < row.Length; i++)
                Place(HubPedestrians.StreetKey + tier + "-" + i, Lantern, row[i].X, row[i].Z);
        }

        Stop("approach", 482, -970);
        Lanterns("square", -280, -1102, 245, 0, 3);
        Lanterns("watch", 925, -148, 0, 215, 4);
        Lanterns("ridge", 662, 1030, -20, 220, selected == 1 ? 1 : 3);
        if (selected < 2) return;

        Stop("heights", -585, 2580);
        Lanterns("parade", 1020, -356, 265, 0, selected == 2 ? 1 : 2);
        if (selected < 3) return;

        Stop("valley", -1920, -630);
        Lanterns("valley", -1912, -1110, 0, 228, 3);
        Lanterns("arcade", -2100, -337, 177, 0, 3);
        if (selected < 4) return;

        Stop("crossing", -2610, 130);
        Lanterns("crossing", -3170, 432, 210, 0, 3);
        Lanterns("lower", -2235, -980, 0, 234, 2);
        if (selected < 5) return;

        Lanterns("basin", -2960, 1100, 0, 228, 4);
        Lanterns("west", -2860, -1650, -98, 260, 4);
        Place("basin-seat", Bench, -2980, 1410, -Quarter);
        Place("basin-water", "12840-nodes_otto.mod", -2950, 1510);
    }

    /// <summary>
    /// Each light keeps its key as the street grows.
    /// </summary>
    void Lanterns(string name, int x, int z, int dx, int dz, int count)
    {
        for (int i = 0; i < count; i++)
            Place(name + "-lantern-" + i, Lantern, x + i * dx, z + i * dz);
    }

    /// <summary>
    /// A bench and torch on the road.
    /// </summary>
    void Stop(string key, int x, int z)
    {
        Place(key + "-bench", Bench, x, z);
        Place(key + "-light", Torch, x + 40, z);
    }

    /// <summary>
    /// Keep a prop off the footprint of any pre-existing structure.
    /// </summary>
    void Place(string key, string model, int x, int z, float yaw = 0)
    {
        var at = site.Position + new Vector3(x, 0, z);
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
        if (Obstructed(at, 95) || pads.Blocked(model, at, rotation)) return;

        at.Y = HubGround.Height(world, swaps, at.X, at.Z, world.Terrain.Patches);
        Add(key, model, at, rotation);
    }

    #endregion

    #region Defences

    /// <summary>
    /// The long level IV panel, shared by the old wall and the district extensions.
    /// </summary>
    internal const string Wall = "2939-Walls2.mod";

    /// <summary>
    /// Each new stretch moves the east gate. The original curtain and the gates across the two existing roads remain.
    /// </summary>
    static readonly int[] Front = [0, 1060, 1430, 1645, 1960, 2255];

    /// <summary>
    /// Street furniture, gates and walls in the selected layout. Public halls have numeric keys and are managed separately.
    /// </summary>
    readonly HashSet<string> _wanted = new(StringComparer.Ordinal);

    /// <summary>
    /// Sections of the old hilltop wall and their stairs temporarily replaced by gates.
    /// </summary>
    readonly List<TownBuilding> _displaced = [];

    /// <summary>
    /// Only arena fixtures extend past the town boundary. Keep each court independent of obstructions on the other lots.
    /// </summary>
    void LayPit(int number)
    {
        var centre = HubArena.Centre(site.Position, number);
        float extent = HubArena.Shoulder(number);
        float reach = MathF.Max(site.Town.Radius, ConstructionSystem.DistanceXz(site.Position, centre) + extent);
        string prefix = number == 1 ? "" : "pit-" + number + "-";
        var court = new HubArena(world, swaps, centre, selected, number, (key, model, at, rotation) => Add(prefix + key, model, at, rotation, reach));
        bool blocked = number > HubArena.Count(selected) || number > 1 && !HubArena.Open(world)
            || Obstructed(centre, extent + 80, includeWalls: true);
        court.Lay(blocked);
    }

    /// <summary>
    /// Restore the original wall when the gate closes, including on a direct return to tier zero.
    /// </summary>
    internal void Apply(PopulationData data)
    {
        // Revisit closed courts too, so downgrades remove their cuts and furniture.
        for (int pit = 1; pit <= HubArena.MaxPits; pit++) LayPit(pit);

        foreach (var (tier, road) in HubRoad.Streets)
        {
            if (selected >= tier) road.Open(world, swaps, site.Position);
            else road.Close(world);
        }

        foreach (var path in HubRoad.Descents)
            if (!_wanted.Contains(path.PatchId)) path.Close(world);

        foreach (var gate in site.Buildings.Concat(additions))
        {
            if (gate.IsGate && _wanted.Contains(gate.InstanceId) && gate.Resolved is { } part)
                pads.Include(gate.BuildingId, gate.Position, part.Placement.Rotation);
        }

        pads.Apply();
        if (selected > 0) Furnish();

        foreach (var path in HubRoad.Descents)
            if (_wanted.Contains(path.PatchId)) LightPath(path);

        additions.AddRange(site.UnderWorks.Except(_displaced));
        site.UnderWorks = _displaced;
        world.Fixtures.ExtendTown(world, data, site.Index, additions, Retire);
    }

    /// <summary>
    /// Remove only displaced sections and project structures outside the selected tier.
    /// </summary>
    bool Retire(TownBuilding building)
    {
        if (!HubDistrict.IsPublic(building)) return _displaced.Contains(building);

        if (HubDistrict.HallTier(building) is { } tier) return tier > selected;

        return !_wanted.Contains(building.InstanceId) || _replaced.Contains(building.InstanceId);
    }

    /// <summary>
    /// Use the same level IV pieces and snapped terrain profiles as player construction. Extend each side in stable sections.
    /// </summary>
    internal void Enclose(ConstructionSystem construction)
    {
        if (construction.Data(Wall) is not { } wall || construction.Data("2934-Walls2.mod") is not { } gate) return;

        Terrace(construction, wall, gate);
        Approach(construction, wall, gate);
        Crest(construction, wall, gate);
        if (selected >= 3) Valley(construction, wall, gate);
        if (selected >= 4) Basin(construction, wall, gate);
        if (selected < HubRoad.FirstTier) return;

        foreach (var path in HubRoad.Descents)
        {
            if (!ReplacePanel(construction, wall, gate, path.Key, path.Originals(site))) continue;

            path.Open(world, swaps, site.Position);
        }
    }

    /// <summary>
    /// Set a level gate in the existing wall line. The extra two short links at the basin put its stairs in the lane beside the longhouse.
    /// </summary>
    bool ReplacePanel(ConstructionSystem construction, BuildingBuildData wall, BuildingBuildData gate, string key, TownBuilding[] original)
    {
        if (original.Length == 0 || original[0].Resolved is not { } resolved) return false;

        var panel = original[0];
        var start = original[^1].Position with { Y = panel.Position.Y };
        var end = WallLine.Ends(wall, panel.Position, resolved.Placement.Rotation).End;
        var piece = WallLine.Facing(gate, start, end with { Y = start.Y });
        if (!Add(key, gate.Id, start, piece.Rotation)) return false;

        _displaced.AddRange(original);
        var far = WallLine.Ends(gate, start, piece.Rotation).End;
        Run(key + "-join", wall, construction, far, end, existingLine: true);
        return true;
    }

    /// <summary>
    /// Keep street torches on the shoulder. On load the new world's terrain can precede publication to the shared ground reader.
    /// </summary>
    void LightPath(HubRoad path)
    {
        for (int i = 1; i < 5; i++)
        {
            var p = path.Point(i / 5f);
            int x = (int)p.X, z = (int)p.Y + 54;
            Place(path.Key + "-torch-" + i, Torch, x, z);
        }
    }

    /// <summary>
    /// The ridge gate joins the old wall to the cliff. The other gate follows the end of the market street as the terrace grows.
    /// </summary>
    void Terrace(ConstructionSystem construction, BuildingBuildData wall, BuildingBuildData gate)
    {
        var ridge = Gate("north", gate, 767, 751, -Vector3.UnitX);
        Run("ridge-west", wall, construction, ridge.End, Point(343, 427));
        Run("ridge-east", wall, construction, Point(1060, 751), ridge.Start);

        int x = Front[selected];
        string face = "front-" + selected + "-";
        var east = Gate(face + "gate", gate, x, -190, Vector3.UnitZ);
        var edge = Point(x, selected == 5 ? 314 : 744);
        Run(face + "ne", wall, construction, east.End, edge);

        // Close only the open end. Beyond the Longhouse the northern bank falls into a ravine.
        if (selected == 2) Run(face + "return", wall, construction, edge, Point(1375, 689));

        var spur = Point(2140, -725);
        if (selected < 4)
        {
            var bend = Point(1810, -565);
            Run("spur", wall, construction, bend, spur);
            var corner = Point(x, -505);
            Run(face + "bend", wall, construction, corner, bend);
            Run(face + "se", wall, construction, corner, east.Start);
        }
        else
        {
            var corner = Point(x, -535);
            Curtain(face + "se", wall, construction, spur, corner, east.Start);
        }
    }

    /// <summary>
    /// Follow the saddle across the road to Rebel Base. The tower and the back of the Bughouse cover the crest beside the cliff.
    /// </summary>
    void Approach(ConstructionSystem construction, BuildingBuildData wall, BuildingBuildData gate)
    {
        var pass = Gate("pass", gate, 360, -1550, Vector3.Normalize(Vector3.UnitX + Vector3.UnitZ));
        Curtain("bluff", wall, construction, Point(-366, -907), Point(-570, -1250), Point(-421, -1435));
        Run("pass-west", wall, construction, Point(-96, -1500), pass.Start);
        Run("pass-east", wall, construction, pass.End, Point(650, -1420));
        Run("high-row", wall, construction, Point(855, -1470), Point(1080, -1500));

        var high = Gate("high", gate, 2080, -1440, Vector3.UnitZ);
        Run("high-foot", wall, construction, high.End, Point(2110, -944));
        if (selected == 1)
        {
            Curtain("high-arc", wall, construction, Point(1190, -1465), Point(1480, -1610), Point(1910, -1550), high.Start);
        }
        else Run("high-tower", wall, construction, Point(2000, -1560), high.Start);

        if (selected >= 4) HighRoad(construction, wall);
    }

    /// <summary>
    /// Wrap the exposed end of the high road, widening the perimeter in tier V.
    /// </summary>
    void HighRoad(ConstructionSystem construction, BuildingBuildData wall)
    {
        if (selected == 4)
        {
            Curtain("high-four", wall, construction, Point(3190, -1530), Point(3240, -1140), Point(3360, -750), Point(3290, -320));
            return;
        }

        Curtain("high-five", wall, construction, Point(3185, -1680), Point(3480, -1510), Point(3600, -1290),
            Point(3590, -1010), Point(3480, -610), Point(3360, -310));
    }

    /// <summary>
    /// Join the old wall to the spur above the west slope. Pick up the line again below the rock face where the ridge becomes walkable.
    /// </summary>
    void Crest(ConstructionSystem construction, BuildingBuildData wall, BuildingBuildData gate)
    {
        var opening = HubRoad.Originals(site, ("4428-Newwworld-INGAME", Wall), ("4862-Newwworld-INGAME", "2992-gamedata.base"));
        if (ReplacePanel(construction, wall, gate, "crest-lane", opening))
            Curtain("crest", wall, construction, Point(-761, 815), Point(-1050, 835), Point(-1340, 940), Point(-1575, 1130), Point(-1680, 1300));

        if (selected == 5)
        {
            var outer = Gate("crest-outer", gate, -2010, 2760, -Vector3.UnitZ);
            Curtain("crest-spur", wall, construction, outer.End, Point(-2010, 2360), Point(-1790, 2250), Point(-1740, 1870));
            Curtain("crest-rim", wall, construction, outer.Start, Point(-1990, 3170), Point(-1690, 3360),
                Point(-1110, 3530), Point(-705, 3710), Point(-520, 3680));
            return;
        }

        var west = Gate("crest-inner", gate, -1750, 2260, -Vector3.UnitZ);
        Run("crest-bank", wall, construction, west.End, Point(-1700, 1800));
        var corners = selected switch
        {
            1 => new[] { west.Start, Point(-1330, 2350), Point(-1020, 2330), Point(-820, 2060) },
            2 => [west.Start, Point(-1630, 2650), Point(-1330, 2695), Point(-1120, 2760)],
            3 => [west.Start, Point(-1660, 2780), Point(-1450, 3060), Point(-902, 3290), Point(-690, 3300), Point(-460, 3200)],
            _ => [west.Start, Point(-1750, 2920), Point(-1530, 3260), Point(-1070, 3530), Point(-705, 3710), Point(-520, 3680)],
        };
        Curtain("crest-turn-" + selected, wall, construction, corners);
    }

    /// <summary>
    /// The market sits between cliffs. Fortify its mouth and move the exposed western entrance out to the basin when it opens.
    /// </summary>
    void Valley(ConstructionSystem construction, BuildingBuildData wall, BuildingBuildData gate)
    {
        var upper = Gate("upper", gate, -1860, -1558, Vector3.UnitX);
        Run("valley-mouth", wall, construction, upper.End, Point(-1180, -1505));
        Curtain("valley-head", wall, construction, upper.Start, Point(-2170, -1500), Point(-2420, -1380));
        if (selected >= 4) return;

        var west = Gate("valley-west", gate, -2600, 257, -Vector3.UnitZ);
        Curtain("market-foot", wall, construction, west.End, Point(-2630, -480), Point(-2520, -840));
        Run("market-turn", wall, construction, Point(-2390, 375), west.Start);
    }

    /// <summary>
    /// The western entrance lies on the cross street. Replace the short outer wall as a whole when the basin grows around it.
    /// </summary>
    void Basin(ConstructionSystem construction, BuildingBuildData wall, BuildingBuildData gate)
    {
        if (selected == 4)
        {
            var west = Gate("basin-four", gate, -3500, 510, -Vector3.UnitZ);
            Curtain("basin-turn", wall, construction, Point(-2490, 990), Point(-3290, 1000), Point(-3510, 780), west.Start);
            Curtain("basin-entry", wall, construction, west.End, Point(-3445, -540), Point(-3340, -800), Point(-2880, -880));
            return;
        }

        var outer = Gate("basin-west", gate, -3790, 655, -Vector3.UnitZ);
        Curtain("basin-south", wall, construction, Point(-2240, 2060), Point(-2570, 2220), Point(-3040, 2260), Point(-3420, 2070),
            Point(-3630, 1610), Point(-3720, 930), outer.Start);

        // The western Watchtower fills the break in the wall and faces into the street.
        var pass = Gate("west-pass", gate, -2580, -1970, Vector3.UnitZ);
        Curtain("station-south", wall, construction, outer.End, Point(-3760, -270), Point(-3650, -392));
        Curtain("station-north", wall, construction, Point(-3650, -705), Point(-3450, -1590), Point(-3035, -2250),
            Point(-2620, -2245), pass.Start);
        Run("station-road", wall, construction, pass.End, Point(-2510, -1470));
    }
    /// <summary>
    /// Stable segment keys let an inner curtain keep its door states when another district opens.
    /// </summary>
    void Curtain(string key, BuildingBuildData wall, ConstructionSystem construction, params ReadOnlySpan<Vector3> corners)
    {
        for (int i = 1; i < corners.Length; i++)
            Run(key + "-" + i, wall, construction, corners[i - 1], corners[i]);
    }

    /// <summary>
    /// A level gate's origin is the first link point. Its two doors and the walkway come from the normal building registration.
    /// </summary>
    (Vector3 Start, Vector3 End) Gate(string key, BuildingBuildData gate, int x, int z, Vector3 direction)
    {
        var start = Point(x, z);
        var end = start + direction * gate.LinkLength;
        var centre = (start + end) / 2;
        start.Y = pads.Ground(centre.X, centre.Z);
        var piece = WallLine.Facing(gate, start, start + direction);
        var ends = WallLine.Ends(gate, start, piece.Rotation);
        if (!Obstructed((ends.Start + ends.End) / 2, 128)) Add(key, gate.Id, start, piece.Rotation);

        return ends;
    }

    /// <summary>
    /// Snap the last piece to its adjoining gate or corner. Leave clearance around buildings on a modified map.
    /// </summary>
    void Run(string key, BuildingBuildData wall, ConstructionSystem construction, Vector3 start, Vector3 end, bool existingLine = false)
    {
        // The construction tool stops at a steep rise. Lay each downhill section from the high joint, keeping its outward face.
        bool reverse = !existingLine && start.Y < end.Y;
        if (reverse) (start, end) = (end, start);
        var snap = new WallSnap(end, reverse ? start - end : end - start, 2);
        var pieces = WallLine.Layout(wall, construction.Data, pads.Ground, start, null, end, snap, reversed: reverse);
        for (int i = 0; i < pieces.Count; i++)
        {
            var part = pieces[i];
            var ends = WallLine.Ends(part.Data, part.Position, part.Rotation);

            // A replacement occupies the old wall's own footprint, right up to its adjoining stair.
            if (!existingLine && Obstructed((ends.Start + ends.End) / 2, WallClearance)) continue;

            Add(key + "-" + i, part.Data.Id, part.Position, part.Rotation);
        }
    }

    #endregion

    #region Placement

    /// <summary>
    /// Existing placements indexed before the tier transition.
    /// </summary>
    readonly Dictionary<string, TownBuilding> _existing = site.Buildings
        .Where(HubDistrict.IsPublic)
        .ToDictionary(b => b.InstanceId, StringComparer.Ordinal);

    /// <summary>
    /// Street furniture that must follow a change of ground height without losing its key.
    /// </summary>
    readonly HashSet<string> _replaced = new(StringComparer.Ordinal);

    /// <summary>
    /// Terrain height relative to the town's marker.
    /// </summary>
    Vector3 Point(int x, int z)
    {
        float a = site.Position.X + x, b = site.Position.Z + z;
        return new(a, pads.Ground(a, b), b);
    }

    /// <summary>
    /// Ignore only municipal additions and the original wall to which the new one joins.
    /// </summary>
    bool Obstructed(Vector3 at, float radius, bool includeWalls = false) =>
        world.Buildings.All.Any(b => b.Parent is null && ConstructionSystem.DistanceXz(b.Position, at) < radius)
        || site.Buildings.Any(b => !HubDistrict.IsPublic(b) && (includeWalls || !b.IsWall && !b.IsGate)
            && ConstructionSystem.DistanceXz(b.Position, at) < radius);

    /// <summary>
    /// Resolve a new public placement for the shared town overlay. The resident allocator must leave it alone.
    /// </summary>
    bool Add(string key, string model, Vector3 at, Quaternion rotation, float? reach = null)
    {
        string id = HubDistrict.Prefix + key;
        if (_existing.TryGetValue(id, out var old) && Math.Abs(old.Position.Y - at.Y) < 0.1f)
        {
            _wanted.Add(id);
            return true;
        }

        var zone = WorldLayout.ZoneOf(at.X, at.Z);
        var placement = new BuildingPlacement(zone, id, model, new(at.X, 0, at.Z), rotation, null, at.Y);
        if (swaps.Addition(site.InstanceId, placement, reach ?? site.Town.Radius) is not { } building) return false;
        if (old is not null) _replaced.Add(id);
        _wanted.Add(id);
        additions.Add(building with { CanHouse = false });
        return true;
    }

    #endregion
}
