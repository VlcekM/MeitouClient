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
sealed class HubStreets(World world, TownSite site, TownSwaps swaps, List<TownBuilding> additions, int selected)
{
    #region Street furniture

    /// <summary>
    /// Original Hub street fixtures and market stalls.
    /// </summary>
    const string Torch = "42309-Newwworld.mod", Bench = "3461-otto.mod", StallA = "5248-TwoStorey.mod", StallB = "5251-TwoStorey.mod";

    /// <summary>
    /// One quarter turn along a street.
    /// </summary>
    const float Quarter = MathF.PI / 2;

    /// <summary>
    /// Keep a lane through the east gate at Z = -82 and run the cross streets between the shop fronts.
    /// </summary>
    internal void Furnish()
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
            Place(name + "-lantern-" + i, "5332-gamedata.base", x + i * dx, z + i * dz);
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
        var at = Point(x, z);
        if (Obstructed(at, 95)) return;

        Add(key, model, at, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw));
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
    static readonly int[] Front = [0, 1060, 1330, 1645, 1970, 2290];

    /// <summary>
    /// Street furniture, gates and walls in the selected layout. Public halls have numeric keys and are managed separately.
    /// </summary>
    readonly HashSet<string> _wanted = new(StringComparer.Ordinal);

    /// <summary>
    /// Sections of the old hilltop wall and their stairs temporarily replaced by downhill gates.
    /// </summary>
    readonly List<TownBuilding> _displaced = [];

    /// <summary>
    /// Restore the original wall when the gate closes, including on a direct return to tier zero.
    /// </summary>
    internal void Apply(PopulationData data)
    {
        foreach (var path in HubDescent.Paths)
            if (!_wanted.Contains(path.PatchId)) path.Close(world);

        additions.AddRange(site.UnderWorks.Except(_displaced));
        site.UnderWorks = _displaced;
        world.Fixtures.ExtendTown(world, data, site.Index, additions, Retire);
    }

    /// <summary>
    /// Remove only the two displaced sections and project structures outside the selected tier.
    /// </summary>
    bool Retire(TownBuilding building)
    {
        if (!HubDistrict.IsPublic(building)) return _displaced.Contains(building);

        string key = building.InstanceId;
        if (int.TryParse(key.AsSpan(HubDistrict.Prefix.Length), out int tier)) return tier > selected;

        return !_wanted.Contains(key);
    }

    /// <summary>
    /// Use the same level IV pieces and snapped terrain profiles as player construction. Extend each side in stable sections.
    /// </summary>
    internal void Enclose(ConstructionSystem construction)
    {
        if (construction.Data(Wall) is not { } wall || construction.Data("2934-Walls2.mod") is not { } gate) return;

        Terrace(construction, wall, gate);
        Approach(construction, wall, gate);
        if (selected >= 3) Valley(construction, wall, gate);
        if (selected >= 4) Basin(construction, wall, gate);
        if (selected < HubDescent.FirstTier) return;

        foreach (var path in HubDescent.Paths) Descent(construction, wall, gate, path);
    }

    /// <summary>
    /// Set a level gate in the existing wall line. The extra two short links at the basin put its stairs in the lane beside the longhouse.
    /// </summary>
    void Descent(ConstructionSystem construction, BuildingBuildData wall, BuildingBuildData gate, HubDescent path)
    {
        var original = path.Originals(site);
        if (original.Length == 0 || original[0].Resolved is not { } resolved) return;

        var panel = original[0];
        var start = original[^1].Position with { Y = panel.Position.Y };
        var end = WallLine.Ends(wall, panel.Position, resolved.Placement.Rotation).End;
        var piece = WallLine.Facing(gate, start, end with { Y = start.Y });
        if (!Add(path.Key, gate.Id, start, piece.Rotation)) return;

        _displaced.AddRange(original);
        var far = WallLine.Ends(gate, start, piece.Rotation).End;
        Run(path.Key + "-join", wall, construction, far, end, existingLine: true);
        path.Open(world, swaps, site.Position);
        LightPath(path);
    }

    /// <summary>
    /// Keep street torches on the shoulder. On load the new world's terrain can precede publication to the shared ground reader.
    /// </summary>
    void LightPath(HubDescent path)
    {
        for (int i = 1; i < 5; i++)
        {
            var p = path.Point(i / 5f);
            int x = (int)p.X, z = (int)p.Y + 54;
            var at = Point(x, z);
            if (Obstructed(at, 95)) continue;
            if (world.Terrain.Ground is { } ground) at.Y = ground(at.X, at.Z, world.Terrain.Patches);

            Add(path.Key + "-torch-" + i, Torch, at, Quaternion.Identity);
        }
    }

    /// <summary>
    /// The east wall progressively moves outward. Its side gates become the entrances to the ridge and northern approach.
    /// </summary>
    void Terrace(ConstructionSystem construction, BuildingBuildData wall, BuildingBuildData gate)
    {
        int tier = selected;
        var south = Gate("south", gate, 455, -582, Vector3.UnitX);
        var north = Gate("north", gate, 767, 751, -Vector3.UnitX);
        Run("sw", wall, construction, Point(221, -318), south.Start);
        Run("nw", wall, construction, north.End, Point(343, 427));

        var lower = south.End;
        var upper = north.Start;
        for (int i = 1; i <= tier; i++)
        {
            var nextLower = Point(Front[i], -620);
            var nextUpper = Point(Front[i], 751);
            Run("s-" + i, wall, construction, lower, nextLower);
            Run("n-" + i, wall, construction, nextUpper, upper);
            lower = nextLower;
            upper = nextUpper;
        }

        string face = "front-" + tier + "-";
        var east = Gate(face + "gate", gate, Front[tier], -190, Vector3.UnitZ);
        Run(face + "se", wall, construction, lower, east.Start);
        Run(face + "ne", wall, construction, east.End, upper);
    }

    /// <summary>
    /// Keep the road clear between the old east gate and the road down to Rebel Base.
    /// </summary>
    void Approach(ConstructionSystem construction, BuildingBuildData wall, BuildingBuildData gate)
    {
        var pass = Gate("pass", gate, 410, -1170, Vector3.UnitX);
        Curtain("bluff", wall, construction, Point(-366, -907), Point(-580, -1320), Point(-220, -1440), pass.Start);
        Curtain("return", wall, construction, pass.End, Point(1240, -1210), Point(1360, -740), Point(1040, -620));
    }

    /// <summary>
    /// Stop at the cliff beside the market. The watchtower at the foot of the descent caps the western wall from tier IV.
    /// </summary>
    void Valley(ConstructionSystem construction, BuildingBuildData wall, BuildingBuildData gate)
    {
        var upper = Gate("upper", gate, -1860, -1558, Vector3.UnitX);
        Run("valley-mouth", wall, construction, upper.End, Point(-1090, -1490));
        Curtain("valley-west", wall, construction, Point(-2504, 317), Point(-2710, -515), Point(-2510, -1490), upper.Start);
    }

    /// <summary>
    /// A gate through the dividing wall remains between the market road and the final southern block.
    /// </summary>
    void Basin(ConstructionSystem construction, BuildingBuildData wall, BuildingBuildData gate)
    {
        var middle = Gate("basin-inner", gate, -3010, 985, -Vector3.UnitX);
        var west = Gate("basin-west", gate, -3690, 820, -Vector3.UnitZ);
        var left = Point(-3560, 985);
        var right = Point(-2530, 985);
        Curtain("divide", wall, construction, right, middle.Start);
        Curtain("divide-west", wall, construction, middle.End, left);
        Curtain("basin-rim", wall, construction, left, west.Start);

        if (selected == 4)
        {
            Curtain("basin-entry", wall, construction, west.End, Point(-3700, -210), Point(-2960, 32), Point(-2632, 75));
        }
        else WesternApproach(construction, wall, gate, west.End);

        if (selected < 5) return;

        // Turn the far end into the rock spur, leaving the foot of the hill open all the way to the lower gate.
        Curtain("basin-south", wall, construction, Point(-2220, 2130), Point(-2900, 2180), Point(-3510, 1730), left);
    }

    /// <summary>
    /// The Stationhouse's rear wall closes the break between the two runs. Keep its entrance on the lantern side.
    /// </summary>
    void WesternApproach(ConstructionSystem construction, BuildingBuildData wall, BuildingBuildData gate, Vector3 start)
    {
        var pass = Gate("west-pass", gate, -2580, -1970, Vector3.UnitZ);
        Curtain("station-south", wall, construction, start, Point(-3735, -232), Point(-3650, -392));
        Curtain("station-north", wall, construction, Point(-3650, -705), Point(-3450, -1590), Point(-3035, -2250),
            Point(-2620, -2245), pass.Start);
        Run("station-road", wall, construction, pass.End, Point(-2510, -1490));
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
        start.Y = swaps.GroundAt(centre.X, centre.Z);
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
        var snap = new WallSnap(end, end - start, 2);
        var pieces = WallLine.Layout(wall, construction.Data, swaps.GroundAt, start, null, end, snap, reversed: false);
        for (int i = 0; i < pieces.Count; i++)
        {
            var part = pieces[i];
            var ends = WallLine.Ends(part.Data, part.Position, part.Rotation);

            // A replacement occupies the old wall's own footprint, right up to its adjoining stair.
            if (!existingLine && Obstructed((ends.Start + ends.End) / 2, 105)) continue;

            Add(key + "-" + i, part.Data.Id, part.Position, part.Rotation);
        }
    }

    #endregion

    #region Placement

    /// <summary>
    /// Existing placements indexed before the tier transition.
    /// </summary>
    readonly HashSet<string> _existing = site.Buildings.Select(b => b.InstanceId).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Terrain height relative to the town's marker.
    /// </summary>
    Vector3 Point(int x, int z)
    {
        float a = site.Position.X + x, b = site.Position.Z + z;
        return new(a, swaps.GroundAt(a, b), b);
    }

    /// <summary>
    /// Ignore only municipal additions and the original wall to which the new one joins.
    /// </summary>
    bool Obstructed(Vector3 at, float radius) =>
        world.Buildings.All.Any(b => b.Parent is null && ConstructionSystem.DistanceXz(b.Position, at) < radius)
        || site.Buildings.Any(b => !HubDistrict.IsPublic(b) && !b.IsWall && !b.IsGate && ConstructionSystem.DistanceXz(b.Position, at) < radius);

    /// <summary>
    /// Resolve a new public placement for the shared town overlay. The resident allocator must leave it alone.
    /// </summary>
    bool Add(string key, string model, Vector3 at, Quaternion rotation)
    {
        string id = HubDistrict.Prefix + key;
        if (_existing.Contains(id))
        {
            _wanted.Add(id);
            return true;
        }

        var zone = WorldLayout.ZoneOf(at.X, at.Z);
        var placement = new BuildingPlacement(zone, id, model, new(at.X, 0, at.Z), rotation, null, at.Y);
        if (swaps.Addition(site.InstanceId, placement) is not { } building) return false;
        _wanted.Add(id);
        additions.Add(building with { CanHouse = false });
        return true;
    }

    #endregion
}
