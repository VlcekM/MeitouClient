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
    /// Street furniture shared with the arena.
    /// </summary>
    internal const string Torch = "42309-Newwworld.mod", Bench = "3461-otto.mod";

    /// <summary>
    /// Clearance around the midpoint of each new wall panel.
    /// </summary>
    internal const float WallClearance = 105;

    /// <summary>
    /// Include panels on the far side of the last row of houses, up to the reserved wall line.
    /// </summary>
    internal const float Perimeter = 4000;

    /// <summary>
    /// Residents of a market corner stay closer to its stalls than those patrolling an entire neighbourhood.
    /// </summary>
    readonly record struct Corner(int X, int Z, float? Scatter = null);

    /// <summary>
    /// Four lit street corners per tier, also used to distribute the civilian population. Keep each corner's index stable.
    /// </summary>
    static readonly Corner[][] Corners =
    [
        [new(900, 450, 730), new(346, -1215), new(1780, -750), new(662, 1175)],
        [new(-605, 2380), new(-35, -1970), new(1130, -1640), new(1572, 1765, 590)],
        [new(-1800, -1145), new(-1985, -315, 660), new(1558, 297, 400), new(-575, 2960)],
        [new(-2820, 418), new(-2285, 375), new(3380, -721, 690), new(-3124, 341, 660)],
        [new(-3060, 1300), new(-3020, -1400), new(-1657, 3161, 675), new(1812, 185, 460)],
    ];

    /// <summary>
    /// Tall road lamp.
    /// </summary>
    internal const string Lantern = "14441-gamedata.base";

    /// <summary>
    /// City lamp posts at the crossroads.
    /// </summary>
    internal const string CityLamp = "5348-lights_otto.mod";

    /// <summary>
    /// Street furniture already installed, so a roadside lamp can yield to the market and its lights.
    /// </summary>
    readonly List<(Vector3 Position, float Clearance)> _furniture = [];

    /// <summary>
    /// Directional lamps over doors and on the upper tower galleries.
    /// </summary>
    internal const string Spotlight = "5431-lights_otto.mod", Searchlight = "5363-gamedata.base";

    /// <summary>
    /// Street patrols draw their walking targets within the neighbourhood that opened with their lamp.
    /// </summary>
    internal static float? Scatter(int tier, int index)
    {
        if (tier < 1 || tier > Corners.Length) return null;

        var row = Corners[tier - 1];
        return index >= 0 && index < row.Length ? row[index].Scatter : null;
    }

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
    /// Regularly spaced street lanterns mark the edges of the lanes, leaving the middle free for traffic.
    /// </summary>
    void FurnishRoads()
    {
        for (int tier = 1; tier <= selected; tier++)
        {
            var row = Corners[tier - 1];
            for (int i = 0; i < row.Length; i++)
                Place(HubPedestrians.StreetKey + tier + "-" + i, CityLamp, row[i].X, row[i].Z);
        }

        OldTown();
        Stop("approach", 482, -970);
        Lanterns("square", -280, -1102, 245, 0, 3);
        Lanterns("watch", 925, -148, 0, 215, 2);
        Place("court-door", Lantern, 987, 388);
        Place("court-end", Torch, 998, 538);
        Lanterns("ridge", 662, 1030, -20, 220, selected == 1 ? 1 : 3);
        if (selected < 2) return;

        Stop("heights", -585, 2580);
        Lanterns("parade", 1198, -157, 288, 0, Math.Min(selected - 1, 4));
        if (selected < 3) return;

        Stop("valley", -1940, -606);
        Lanterns("valley", -1912, -1110, 0, 228, 3);
        Lanterns("arcade", -1980, -503, 0, 392, 2);
        if (selected < 4) return;

        Stop("crossing", -2610, 130);
        Lanterns("crossing", -2912, 335, 218, -48, 2);
        Lanterns("lower", -2235, -980, 0, 234, 2);
        if (selected < 5) return;

        Lanterns("basin", -2960, 1100, 0, 228, 4);
        Lanterns("west", -2860, -1650, -98, 260, 4);
    }

    /// <summary>
    /// Follow the lanes inside the original walls. Keep the existing stalls, statue, torches and road surface.
    /// </summary>
    void OldTown()
    {
        Place("old-east", CityLamp, 180, -20);
        Place("old-west", CityLamp, -240, -85);
        Place("old-crossing", Lantern, -111, -14);
        Lanterns("old-stalls", 70, 200, 6, 167, selected == 1 ? 2 : 4);
        if (selected < 2) return;

        Place("old-bar", Lantern, -350, -215);
        Place("old-shed", CityLamp, 80, -280);
        Place("old-bend", Lantern, -140, 850);
        Place("old-station", CityLamp, -270, 940);
        if (selected < 3) return;

        Place("old-yard", CityLamp, -390, 490);
        Place("old-steps", Lantern, -310, 725);
        Place("old-watch", Lantern, -535, 1065);
        if (selected < 4) return;

        Place("old-descent", Lantern, -475, 310);
        Place("old-pass", Lantern, -730, 90);
        Place("old-upper", Lantern, -775, -630);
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
    /// Give the hand-placed lights and stalls priority. Fall back to the other shoulder on a narrow street.
    /// </summary>
    void LightStreets(HubPaving paving)
    {
        foreach (var (first, second) in paving.Verges)
            if (!Roadside(first, Lantern)) Roadside(second, Lantern);

        foreach (var (first, second) in HubDistrict.Frontages(selected))
            if (!Roadside(first, Torch)) Roadside(second, Torch);
    }

    /// <summary>
    /// Address a post by its location so that opening a different street leaves this light in place.
    /// </summary>
    bool Roadside(Vector2 point, string model)
    {
        int x = (int)MathF.Round(point.X), z = (int)MathF.Round(point.Y);
        var at = site.Position + new Vector3(x, 0, z);
        foreach (var (other, gap) in _furniture)
            if (ConstructionSystem.DistanceXz(other, at) < gap) return false;

        return Place("verge-" + x + "-" + z, model, x, z);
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
    /// Place street furniture and its occupants on the finished ground, even before a loaded world is published.
    /// </summary>
    internal Vector3 Pavement(int x, int z)
    {
        var at = site.Position + new Vector3(x, 0, z);
        at.Y = HubGround.Height(world, swaps, at.X, at.Z, world.Terrain.Patches);

        return at;
    }

    /// <summary>
    /// Keep a prop off the footprint of any pre-existing structure.
    /// </summary>
    internal bool Place(string key, string model, int x, int z, float yaw = 0)
    {
        var at = Pavement(x, z);
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
        if (Obstructed(at, 95) || pads.Blocked(model, at, rotation)) return false;

        // Outer streets and their lamps follow the curtain past the last lots.
        bool light = model is Lantern or CityLamp or Torch;
        if (!Add(key, model, at, rotation, light ? Perimeter : null)) return false;

        _furniture.Add((at, light ? 122 : 48));
        return true;
    }

    #endregion

    #region Defences

    /// <summary>
    /// The long level IV panel, shared by the old wall and the district extensions.
    /// </summary>
    internal const string Wall = "2939-Walls2.mod";

    /// <summary>
    /// Gate models and the adjoining level IV tower.
    /// </summary>
    const string GateModel = "2934-Walls2.mod", TowerModel = "3097-walls.mod";

    /// <summary>
    /// Banners mark the market entrance and shop fronts.
    /// </summary>
    const string TradeBanner = "54552-Newwworld.mod";

    /// <summary>
    /// Each new stretch moves the east gate. The original curtain and the gates across the two existing roads remain.
    /// </summary>
    static readonly int[] Front = [0, 1270, 1550, 1830, 2255, 2255];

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
        var paving = GradeStreets();
        world.Projects.Counters = null;
        if (selected > 0) Furnish(paving);

        additions.AddRange(site.UnderWorks.Except(_displaced));
        site.UnderWorks = _displaced;
        world.Fixtures.ExtendTown(world, data, site.Index, additions, Retire);
    }

    /// <summary>
    /// Revisit closed districts on downgrades. Apply the pads last so every building clears the finished streets.
    /// </summary>
    HubPaving GradeStreets()
    {
        for (int pit = 1; pit <= HubArena.MaxPits; pit++) LayPit(pit);

        foreach (var (tier, road) in HubRoad.Streets)
        {
            if (selected >= tier) road.Open(world, swaps, site.Position);
            else road.Close(world);
        }

        foreach (var path in HubRoad.Descents)
            if (!_wanted.Contains(path.PatchId)) path.Close(world);

        foreach (var gate in AtTier())
        {
            if (gate.IsGate && _wanted.Contains(gate.InstanceId) && gate.Resolved is { } part)
                pads.Include(gate.BuildingId, gate.Position, part.Placement.Rotation);
        }

        var paving = new HubPaving(world, swaps, site, pads.Terraces);
        paving.Lay(selected, Front[selected]);
        pads.Apply();
        return paving;
    }

    /// <summary>
    /// Place the fixed street corners before the neighbourhoods and use the remaining gaps for lighting.
    /// </summary>
    void Furnish(HubPaving paving)
    {
        FurnishExisting();
        FurnishRoads();
        world.Projects.Counters = new HubSquares(this, selected).Furnish();
        LightStreets(paving);

        foreach (var path in HubRoad.Descents)
            if (_wanted.Contains(path.PatchId)) LightPath(path);
    }

    /// <summary>
    /// Current buildings after the tier change. A gate on a new grade must have only its new foundation.
    /// </summary>
    IEnumerable<TownBuilding> AtTier() => site.Buildings
        .Where(b => !Retire(b))
        .Concat(site.UnderWorks.Except(_displaced))
        .Concat(additions);

    /// <summary>
    /// Once the terrain is final, include the walls and the original town in street clearance without grading the original buildings.
    /// Light both original gates, and aim a lamp above each shop door at the street.
    /// </summary>
    void FurnishExisting()
    {
        foreach (var building in AtTier().ToArray())
        {
            if (building.Resolved is not { } part) continue;

            var turn = part.Placement.Rotation;
            if (building.IsWall || !HubDistrict.IsPublic(building))
                pads.Include(building.BuildingId, building.Position, turn);

            if (building.IsGate && !HubDistrict.IsPublic(building) && building.BuildingId == GateModel)
                GateLights("old-" + building.InstanceId, building.Position, turn);

            if (HubDistrict.ShopFront(building)) DressShop(building, turn);
        }
    }

    /// <summary>
    /// The Storm House steps are left of centre. Hang a lamp over the door and the trading banner between the door and the window.
    /// </summary>
    void DressShop(TownBuilding building, Quaternion turn)
    {
        string number = building.InstanceId[HubDistrict.Prefix.Length..];
        var door = building.Position + Vector3.Transform(new Vector3(-32, 43, 74), turn);
        var banner = building.Position + Vector3.Transform(new Vector3(3, 40, 78), turn);
        var quarter = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        Add("door-" + number, Spotlight, door, turn * quarter);
        Add("banner-" + number, TradeBanner, banner, turn * Quaternion.Conjugate(quarter));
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
        if (construction.Data(Wall) is not { } wall || construction.Data(GateModel) is not { } gate) return;

        Terrace(construction, wall, gate);
        Approach(construction, wall, gate);
        Crest(construction, wall, gate);
        if (selected >= 3) Valley(construction, wall, gate);
        if (selected >= 4)
        {
            Basin(construction, wall, gate);
            Hilltop(construction, wall, gate);
        }

        if (selected == 5) Spur(construction, wall);
        if (selected < HubRoad.FirstTier) return;

        foreach (var path in HubRoad.Descents)
        {
            var panels = path.Originals(site);
            if (!ReplacePanel(construction, wall, gate, path.Key, panels)) continue;

            path.Open(world, swaps, site.Position, HubFoundations.Landing(panels[0].Position.Y));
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
        if (!AddGate(key, gate, start, piece.Rotation)) return false;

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
        string face = "front-" + Math.Min(selected, 4) + "-";
        var east = Gate(face + "gate", gate, x, -190, Vector3.UnitZ);
        if (_wanted.Contains(HubDistrict.Prefix + face + "gate"))
        {
            Add(face + "banner-a", TradeBanner, east.Start + new Vector3(34, 73, 43), Quaternion.Identity);
            Add(face + "banner-b", TradeBanner, east.Start + new Vector3(34, 73, 177), Quaternion.Identity);
        }

        if (selected >= 4) east = Flank(face + "gate", construction, east);
        var edge = Point(x, selected >= 4 ? 380 : 612);
        Run(face + "ne", wall, construction, east.End, edge);

        // Tiers I to III turn back to the ridge gate. The final corner rests on the cliff behind the Snailhouse.
        if (selected < 4) Curtain(face + "return", wall, construction, edge, Point(1080, 612), Point(1060, 751));

        var corner = Point(x, -510);
        Run(face + "se", wall, construction, corner, east.Start);
        Run(face + "shops", wall, construction, Point(966, -502), corner);
        var spur = Point(2140, -725);
        if (selected < 4) Curtain(face + "bend", wall, construction, corner, Point(1920, -563), spur);
        else Run(face + "bend", wall, construction, corner, spur);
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
            Curtain("high-four", wall, construction, Point(3190, -1530), Point(3240, -1100), Point(3560, -810), Point(3610, -330));
            return;
        }

        Curtain("high-five", wall, construction, Point(3185, -1680), Point(3480, -1510), Point(3600, -1290),
            Point(3590, -1010), Point(3865, -876), Point(3934, -716), Point(3974, -433),
            Point(3991, 202), Point(3958, 553), Point(3880, 747), Point(3800, 872));
    }

    /// <summary>
    /// The ridge above the arena carries the road towards Rebel Base. Leave the path to the rings inside the new gate.
    /// </summary>
    void Hilltop(ConstructionSystem construction, BuildingBuildData wall, BuildingBuildData gate)
    {
        var pass = Gate("summit", gate, 385, -2812, Vector3.UnitX);
        if (selected == 5) pass = Flank("summit", construction, pass);

        string key = "summit-" + selected;
        Curtain(key + "-west", wall, construction, Point(-515, -2350), Point(-330, -2380), Point(-180, -2550),
            Point(-18, -2745), pass.Start);
        Curtain(key + "-east", wall, construction, pass.End, Point(752, -2640), Point(842, -2340), Point(1180, -2210),
            Point(1485, -2160), Point(1830, -2140));
        if (selected < 5) return;

        Curtain("summit-road", wall, construction, Point(1830, -2140), Point(2290, -2100), Point(2600, -2050),
            Point(3130, -2060), Point(3225, -1860), Point(3185, -1680));
    }

    /// <summary>
    /// Two short curtains finish the rows either side of the cleft. A tower guards the lower street.
    /// </summary>
    void Spur(ConstructionSystem construction, BuildingBuildData wall)
    {
        Curtain("crest-tip", wall, construction, Point(-520, 3680), Point(-380, 3770), Point(-100, 3845), Point(98, 3845));
        var start = Point(572, 3912);
        var end = Tower("ridge-end", construction.Data(TowerModel), start, -Vector3.UnitX);
        Run("ridge-end-east", wall, construction, Point(795, 3890), start);
        Run("ridge-end-west", wall, construction, end, Point(264, 3912));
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
            1 => new[] { west.Start, Point(-1330, 2350), Point(-950, 2425), Point(-520, 2440) },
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
        outer = Flank("basin-west", construction, outer);
        Curtain("basin-south", wall, construction, Point(-2240, 2060), Point(-2570, 2220), Point(-3040, 2260), Point(-3420, 2070),
            Point(-3630, 1610), Point(-3720, 930), outer.Start);

        // The western Watchtower fills the break in the wall and faces into the street.
        var pass = Gate("west-pass", gate, -2580, -1970, Vector3.UnitZ);
        Curtain("station-south", wall, construction, outer.End, Point(-3760, -270), Point(-3650, -392));
        Curtain("station-north", wall, construction, Point(-3650, -705), Point(-3520, -1550), Point(-3300, -2150),
            Point(-3035, -2250),
            Point(-2620, -2245), pass.Start);
        Curtain("station-road", wall, construction, pass.End, Point(-2518, -1508), Point(-2420, -1380));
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
        if (!Obstructed((ends.Start + ends.End) / 2, 128)) AddGate(key, gate, start, piece.Rotation);

        return ends;
    }

    /// <summary>
    /// The gate's two upper decks face one another over the opening.
    /// </summary>
    bool AddGate(string key, BuildingBuildData gate, Vector3 start, Quaternion rotation)
    {
        if (!Add(key, gate.Id, start, rotation, Perimeter)) return false;

        GateLights(key, start, rotation);
        return true;
    }

    /// <summary>
    /// Watch fires on the upper decks and a directional lamp over each approach.
    /// </summary>
    void GateLights(string key, Vector3 start, Quaternion rotation)
    {
        Mount(key + "-beacon-a", Torch, start, rotation, new(6, 112, 54));
        Mount(key + "-beacon-b", Torch, start, rotation, new(6, 112, 166));
        var inside = start + Vector3.Transform(new Vector3(-53, 109, 46), rotation);
        var outside = start + Vector3.Transform(new Vector3(28, 98, 43), rotation);
        Add(key + "-inner", Spotlight, inside, rotation, Perimeter);
        Add(key + "-outer", Spotlight, outside, rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI), Perimeter);
    }

    /// <summary>
    /// Follow the panel's tilt to its walkway, then stand the lamp upright.
    /// </summary>
    void Mount(string key, string model, Vector3 start, Quaternion rotation, Vector3 local)
    {
        var at = start + Vector3.Transform(local, rotation);
        if (pads.Ground(at.X, at.Z) >= at.Y) return;

        Add(key, model, at, Quaternion.Identity, Perimeter);
    }

    /// <summary>
    /// The main gates gain level flanking towers. Start the curtain at the far link of each tower, not inside it.
    /// </summary>
    (Vector3 Start, Vector3 End) Flank(string key, ConstructionSystem construction, (Vector3 Start, Vector3 End) gate)
    {
        if (construction.Data(TowerModel) is not { } tower) return gate;

        var direction = Vector3.Normalize(gate.End - gate.Start);
        var left = gate.Start - direction * tower.LinkLength;
        if (Tower(key + "-left", tower, left, direction) != left) gate.Start = left;
        gate.End = Tower(key + "-right", tower, gate.End, direction);

        return gate;
    }

    /// <summary>
    /// A tower facing out over the wall line. Return the next link point, leaving the wall continuous if the lot is occupied.
    /// </summary>
    Vector3 Tower(string key, BuildingBuildData? tower, Vector3 start, Vector3 direction)
    {
        if (tower is null) return start;

        var offset = direction * tower.LinkLength;
        var turn = WallLine.LookRotation(offset);
        if (Obstructed(start + offset / 2, WallClearance) || pads.Blocked(tower.Id, start, turn)) return start;
        if (!Add(key, tower.Id, start, turn, Perimeter)) return start;

        var outpost = start + Vector3.Transform(new Vector3(35, 326, 38), turn);
        var beam = turn * Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        Add(key + "-watch", Searchlight, outpost, beam, Perimeter);

        return start + offset;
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

            string panel = key + "-" + i;
            if (!Add(panel, part.Data.Id, part.Position, part.Rotation, Perimeter)) continue;
            if (part.Data.Id == Wall) Mount(panel + "-lamp", Lantern, part.Position, part.Rotation, new(-11, 80, 128));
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
        float radius = reach ?? site.Town.Radius;
        if (ConstructionSystem.DistanceXz(site.Position, at) > radius) return false;

        if (_existing.TryGetValue(id, out var old) && old.BuildingId == model && old.Position == at && old.Resolved?.Placement.Rotation == rotation)
        {
            _wanted.Add(id);
            return true;
        }

        var zone = WorldLayout.ZoneOf(at.X, at.Z);
        var placement = new BuildingPlacement(zone, id, model, new(at.X, 0, at.Z), rotation, null, at.Y);
        if (swaps.Addition(site.InstanceId, placement, radius) is not { } building) return false;
        if (old is not null) _replaced.Add(id);
        _wanted.Add(id);
        additions.Add(building with { CanHouse = false });
        return true;
    }

    #endregion
}
