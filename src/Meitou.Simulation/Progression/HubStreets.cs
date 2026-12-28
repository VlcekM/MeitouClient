using System.Numerics;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Game.Building;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Progression;

/// <summary>
/// Furnishes the eastern terrace and extends the two returns from the old wall to the new outer gate.
/// </summary>
sealed class HubStreets(World world, TownSite site, TownSwaps swaps, List<TownBuilding> additions, int selected)
{
    #region Street furniture

    /// <summary>
    /// Original Hub street fixtures and market stalls.
    /// </summary>
    const string Torch = "42309-Newwworld.mod", Bench = "3461-otto.mod", StallA = "5248-TwoStorey.mod", StallB = "5251-TwoStorey.mod";

    /// <summary>
    /// One cluster of street furniture per completed tier. Offsets leave the road and the shop approaches open.
    /// </summary>
    internal void Furnish()
    {
        Place("west-light", Torch, 713, -55);
        Place("watch-light", Torch, 995, -360);
        Place("watch-seat", Bench, 709, -137, 1.65f);
        Place("watch-tent", StallB, 779, 512, -1.2f);
        Place("watch-water", "12840-nodes_otto.mod", 801, 603);
        if (selected < 2) return;

        Place("yard-light", Torch, 1050, 332);
        Place("yard-dummy", "898-gamedata.base", 1135, 355, 0.3f);
        Place("yard-dummy-b", "898-gamedata.base", 1140, 305, -0.3f);
        Place("yard-bench", Bench, 1095, 335, 3.2f);
        Place("yard-tank", "12840-nodes_otto.mod", 1235, 170);
        if (selected < 3) return;

        Place("market-light", Torch, 1395, -5);
        Place("market-a", StallA, 1260, 76, 1.41f);
        Place("market-b", StallB, 1370, 79, 1.57f);
        Place("market-c", "5253-TwoStorey.mod", 1465, 77, 1.8f);
        Place("market-seat", Bench, 1530, -57, -1.3f);
        if (selected < 4) return;

        Place("clinic-light", Torch, 1595, 125);
        Place("clinic-shade", "18026-small_changes_otto.mod", 1637, 152, 1.7f);
        Place("clinic-bench", Bench, 1637, 155, -1.4f);
        Place("clinic-tank", "12840-nodes_otto.mod", 1554, 134);
        Place("clinic-light-b", Torch, 1580, -355);
        if (selected < 5) return;

        Place("east-light", Torch, 2060, 338);
        Place("east-tent", StallA, 1835, 366, -2.7f);
        Place("east-tent-b", StallB, 2033, 380, -2.5f);
        Place("east-light-b", Torch, 2050, 471);
        Place("wind", "40636-Newwworld.mod", 1805, 565, 0.5f);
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
    /// Each new stretch moves the east gate. The original curtain and the gates across the two existing roads remain.
    /// </summary>
    static readonly int[] Front = [0, 1040, 1320, 1580, 1850, 2150];

    /// <summary>
    /// Street furniture, gates and walls in the selected layout. Public halls have numeric keys and are managed separately.
    /// </summary>
    readonly HashSet<string> _wanted = new(StringComparer.Ordinal);

    /// <summary>
    /// Remove only project structures outside the selected tier, including the previous outer face.
    /// </summary>
    internal bool Retire(TownBuilding building)
    {
        if (!HubDistrict.IsPublic(building)) return false;

        string key = building.InstanceId;
        if (int.TryParse(key.AsSpan(HubDistrict.Prefix.Length), out int tier)) return tier > selected;

        return !_wanted.Contains(key);
    }

    /// <summary>
    /// Use the same level IV pieces and snapped terrain profiles as player construction. Extend each side in stable sections.
    /// </summary>
    internal void Enclose(ConstructionSystem construction)
    {
        if (construction.Data("2939-Walls2.mod") is not { } wall || construction.Data("2934-Walls2.mod") is not { } gate) return;

        int tier = selected;
        var south = Gate("south", gate, 455, -582, Vector3.UnitX);
        var north = Gate("north", gate, 772, 690, -Vector3.UnitX);
        Run("sw", wall, construction, Point(221, -318), south.Start);
        Run("nw", wall, construction, north.End, Point(343, 427));

        var lower = south.End;
        var upper = north.Start;
        for (int i = 1; i <= tier; i++)
        {
            var nextLower = Point(Front[i], -578);
            var nextUpper = Point(Front[i], i == 5 ? 525 : 745);
            Run("s-" + i, wall, construction, lower, nextLower);
            Run("n-" + i, wall, construction, nextUpper, upper);
            lower = nextLower;
            upper = nextUpper;
        }

        string face = "front-" + tier + "-";
        var east = Gate(face + "gate", gate, Front[tier], tier == 5 ? 19 : -104, Vector3.UnitZ);
        Run(face + "se", wall, construction, lower, east.Start);
        Run(face + "ne", wall, construction, east.End, upper);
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
    void Run(string key, BuildingBuildData wall, ConstructionSystem construction, Vector3 start, Vector3 end)
    {
        var snap = new WallSnap(end, end - start, 2);
        var pieces = WallLine.Layout(wall, construction.Data, swaps.GroundAt, start, null, end, snap, reversed: false);
        for (int i = 0; i < pieces.Count; i++)
        {
            var part = pieces[i];
            var ends = WallLine.Ends(part.Data, part.Position, part.Rotation);
            if (Obstructed((ends.Start + ends.End) / 2, 105)) continue;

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
    void Add(string key, string model, Vector3 at, Quaternion rotation)
    {
        string id = HubDistrict.Prefix + key;
        _wanted.Add(id);
        if (_existing.Contains(id)) return;

        var zone = WorldLayout.ZoneOf(at.X, at.Z);
        var placement = new BuildingPlacement(zone, id, model, new(at.X, 0, at.Z), rotation, null, at.Y);
        if (swaps.Addition(site.InstanceId, placement) is { } building)
            additions.Add(building with { CanHouse = false });
    }

    #endregion
}
