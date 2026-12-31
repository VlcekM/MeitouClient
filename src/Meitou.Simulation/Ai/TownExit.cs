using System.Numerics;
using Meitou.Data;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Ai;

/// <summary>
/// A town's waypoint (<c>TownBase::getPositionForWaypoint</c>, vfunc <c>0x38</c>, <c>FUN_140927120</c>, docs/game/factions-squads-towns.md). With
/// gates, the point outside them (<c>Town::getPositionOutsideTownGates(200)</c>, <c>FUN_140929560</c>): the first of the town's gate set (its
/// <c>is gateway</c> buildings, <see cref="TownBuilding.IsGateway"/>; Town <c>+0x390</c>; the last built first in a player town, list order in a
/// placed one) that is a gate outside the walls (its own gate code 0) or a wall with an interior, moved <see cref="Offset"/> outward
/// (<see cref="GatePoint"/>, <see cref="Away"/>); the town's position when none is. Without gates, the point past the door of the building at the
/// town's position (<see cref="PastCentreDoor"/>). It takes only the town, so every walker is given the same point (<b>Verified</b>; no
/// walkability test anywhere). Engine choice: the original keeps the point for 4 game hours, here it is worked out on each call. The patrols, the
/// throwing out of an intruder (274), the travel rows 53 / 130, the war point and the homeward walks use it. Also holds the status-town gate
/// reach (<see cref="NearGate"/>).
/// </summary>
public static class TownExit
{
    /// <summary>
    /// The distance the waypoint passes (<c>getPositionOutsideTownGates(200)</c>).
    /// </summary>
    public const float Offset = 200;

    /// <summary>
    /// Steps of <c>outer - inner</c> outward from the outer marker of the door a town without gates is walked to (<c>FUN_140927120</c>,
    /// <b>Verified</b> by disassembly: <c>DAT_14168a254</c>, 3).
    /// </summary>
    const float DoorWaypointSteps = 3;

    /// <summary>
    /// The reach of a town's nearest gate for the status town (<c>FUN_1405a51e0</c>, <b>Verified</b>: <c>90000.0</c> squared, 300 units).
    /// </summary>
    public const float GateStatusReach = 300;

    /// <summary>
    /// Steps of <c>outer - inner</c> outward from a gate door's outer marker (<c>GatewayBuilding</c> vfunc <c>0x38</c>, <c>FUN_140596990</c>,
    /// <b>Verified</b>).
    /// </summary>
    const float GateWaypointSteps = 6;

    /// <summary>
    /// Share of the farthest open/unlabelled gate's distance from the outpost centre below which another unsealed gate counts as an inner gate
    /// rather than a perimeter gate (when <see cref="World.RaidGateFix"/> is on).
    /// </summary>
    const float InnerGateShare = 0.55f;

    /// <summary>
    /// Candidate gate of a player outpost evaluated by <see cref="Of(World, GameDatabase, IGateRegions?, PlayerTown, Dictionary{string, GameRecord?}, Vector2?)"/>.
    /// </summary>
    readonly record struct PlayerGateCandidate(Vector2 Exit, float DistanceSquared, bool Sealed, bool Perimeter);

    /// <summary>
    /// Per-thread functionality cache for player-town gate checks (<see cref="NearPlayerGate"/>), of the records of <see cref="s_gatesOf"/>.
    /// </summary>
    [ThreadStatic] static Dictionary<string, GameRecord?>? s_gates;

    /// <summary>
    /// Whether each player building record asked about is a gate (<see cref="IsPlayerGate"/>), kept with <see cref="s_gates"/>.
    /// </summary>
    [ThreadStatic] static Dictionary<string, bool>? s_playerGates;

    /// <summary>
    /// Cached standing player gate buildings grouped by player town number for a world and <see cref="BuildingRegistry.Revision"/>.
    /// </summary>
    sealed record PlayerGateCache(World World, long Revision, Dictionary<int, BuildSite[]> ByTown);

    /// <summary>
    /// Last built <see cref="PlayerGateCache"/>, replaced atomically when the world or building revision changes.
    /// </summary>
    static volatile PlayerGateCache? s_playerGateCache;

    /// <summary>
    /// The database <see cref="s_gates"/> holds records of.
    /// </summary>
    [ThreadStatic] static GameDatabase? s_gatesOf;

    /// <summary>
    /// A placed town's point outside its gates, its position without one. Engine choice: an unknown gate code (no labelling listed the gate, or no
    /// gate regions) counts as outside the walls.
    /// </summary>
    public static Vector2 Of(TownSite town, IGateRegions? regions, Func<TownBuilding, bool>? destroyed = null) =>
        PastGate(town, regions, destroyed, out _) ?? Flat(town.Position);

    /// <summary>
    /// A placed town's waypoint in <paramref name="world"/>: outside its gates, destroyed ones left out, or past the door at its centre
    /// (<see cref="PastCentreDoor"/>) when none of its buildings is in the gate set.
    /// </summary>
    internal static Vector2 Of(World world, TownSite town, IGateRegions? regions)
    {
        if (PastGate(town, regions, world.Fixtures.IsDestroyed, out bool gates) is { } point) return point;

        var centre = Flat(town.Position);
        return gates ? centre : PastCentreDoor(world, centre);
    }

    /// <summary>
    /// The point outside the first building of a placed town's gate set that gives one (<see cref="Qualifies"/>), null when none does;
    /// <paramref name="gates"/> says whether the set holds any building.
    /// </summary>
    static Vector2? PastGate(TownSite town, IGateRegions? regions, Func<TownBuilding, bool>? destroyed, out bool gates)
    {
        gates = false;
        foreach (var b in town.Buildings)
        {
            if (!b.IsGateway) continue;

            gates = true;
            if (!Qualifies(b, regions, destroyed)) continue;

            Vector2 centre = Flat(town.Position), at = Flat(b.Position);
            return b.IsGate ? GatePoint(centre, at, b.Key, regions) : Away(centre, at);
        }

        return null;
    }

    /// <summary>
    /// The waypoint of a town without gates at <paramref name="centre"/> (<c>FUN_140927120</c>, <b>Verified</b> by disassembly): A + (A - B) x
    /// <see cref="DoorWaypointSteps"/> of the first door (<see cref="LockSystem.FirstDoor"/>) of the building a ray down over the centre meets
    /// (<see cref="Perception.SightMap.BuildingUnder"/>), locked or not; the centre without such a building or door. The side out is the one away
    /// from the building's origin, where every door record but two gates has its outer marker (<b>Verified</b>, the merged records). A placed
    /// town's rooms and doors are known once it registered (<see cref="FixtureRegistry.RegisterSite"/>), so before that its centre stands, as in
    /// the original while the zone is not loaded; a player building's once it is complete. Pure reads, any thread.
    /// </summary>
    static Vector2 PastCentreDoor(World world, Vector2 centre)
    {
        if (world.Sight.BuildingUnder(centre.X, centre.Y) is not { } building) return centre;
        if (LockSystem.FirstDoor(world, building) is not { } door || world.Fixtures.DoorSpotOf(door) is not { } leaf) return centre;

        return AiSystem.DoorExit(Flat(leaf.Centre), Flat(leaf.Normal), Flat(door.Position), DoorWaypointSteps);
    }

    /// <summary>
    /// Whether a building of the gate set gives the point (<c>FUN_140929560</c>, <b>Verified</b>): a gate (a GatewayBuilding, Building slot 123) only
    /// outside the walls (<see cref="OwnCode"/>) and with a door (a ruin has none), never as a wall; any other building when it is a wall with an
    /// interior.
    /// </summary>
    static bool Qualifies(TownBuilding b, IGateRegions? regions, Func<TownBuilding, bool>? destroyed)
    {
        if (b.IsGate) return !(destroyed?.Invoke(b) ?? b.Destroyed) && !(OwnCode(regions, b.Key) > 0);

        return b.IsWall && b.HasInterior;
    }

    /// <summary>
    /// A gate's own <c>amInsideTownWalls</c> (RootObject <c>+0xA0</c>): the second code the last labelling gave it, its outer side's
    /// (<c>FUN_1402f03e0</c>, <b>Verified</b>), not the code under its origin, which can lie in the walled region (the Hub's two gates stood up
    /// by its residents: codes [1, 0], origin code 1, <b>Observed</b>). Null when no labelling listed it (no door, or its zone not loaded).
    /// </summary>
    static int? OwnCode(IGateRegions? regions, string building)
    {
        if (regions is null) return null;

        foreach (var gate in regions.Gates)
            if (gate.Building == building && gate.Codes.Length > 0) return gate.Codes[^1];
        return null;
    }

    /// <summary>
    /// Both gate codes of <paramref name="building"/> from the last labelling (<c>First</c> inner, <c>Second</c> outer); null when unlisted.
    /// </summary>
    static (int First, int Second)? GateCodes(IGateRegions? regions, string building)
    {
        if (regions is null) return null;

        foreach (var gate in regions.Gates)
            if (gate.Building == building && gate.Codes.Length > 0) return (gate.Codes[0], gate.Codes[^1]);
        return null;
    }

    /// <summary>
    /// A player town's point, over its sites <paramref name="sites"/> (position, gate or wall with an interior) in list order.
    /// </summary>
    public static Vector2 Of(Vector2 centre, IEnumerable<(Vector2 At, bool Qualifies)> sites)
    {
        foreach (var (at, qualifies) in sites) if (qualifies) return Away(centre, at);
        return centre;
    }

    /// <summary>
    /// A player town's waypoint: outside its gates, over the buildings of its gate set (<c>is gateway</c>), the last built first: the set is a hash
    /// table whose new entries go to the front of its one chain, and a zone's buildings are made in the order of its list (<b>Verified</b>,
    /// <c>FUN_140293bd0</c>, <c>FUN_14036d7e0</c>; two gates in one hash bucket can swap, not modelled). It gives the first gate outside the walls
    /// (<see cref="GatePoint"/>) or other linking building with an interior (<see cref="Away"/>); the town's centre with neither; past the door at
    /// its centre (<see cref="PastCentreDoor"/>) with no building in the set (as <see cref="HasGates"/> counts them). A building still
    /// under construction counts (<c>FUN_140929560</c> has no completion test, and an unfinished building has its doors); a ruin has no doors,
    /// and one being rebuilt is left out too (engine choice). <paramref name="cache"/> is the caller's functionality cache (not shared between
    /// threads).
    /// </summary>
    public static Vector2 Of(World world, GameDatabase db, IGateRegions? regions, PlayerTown town, Dictionary<string, GameRecord?> cache) =>
        Of(world, db, regions, town, cache, near: null);

    /// <summary>
    /// <see cref="Of(World, GameDatabase, IGateRegions?, PlayerTown, Dictionary{string, GameRecord?})"/>; when <see cref="World.RaidGateFix"/> is
    /// enabled, classifies outer vs inner partition gates (handling reversed outer gates, orienting unsealed gates outward, and preferring the
    /// qualifying perimeter gate nearest <paramref name="near"/> when given). When off, follows the original's last-built-first walk.
    /// </summary>
    internal static Vector2 Of(World world, GameDatabase db, IGateRegions? regions, PlayerTown town, Dictionary<string, GameRecord?> cache,
        Vector2? near)
    {
        var centre = Flat(town.Position);
        if (!world.RaidGateFix) return FaithfulPlayerExit(world, db, regions, town, cache, centre);

        bool hasGateway = false;
        var sites = world.Buildings.All;
        List<PlayerGateCandidate>? gates = null;
        Vector2? wallFallback = null;
        float maxPerimeterDistSq = 0;

        for (int i = sites.Count - 1; i >= 0; i--)
        {
            var site = sites[i];
            if (site.Town != town.Number || db.Find(site.Record) is not { } r || !r.GetBool("is gateway")) continue;

            hasGateway = true;
            if (site.Destroyed || site.Hibernated || site.Ruined) continue;

            var at = Flat(site.Position);
            bool gate = TownBuildings.IsGate(db, r, cache);
            if (!gate)
            {
                if (wallFallback is null && r.GetBool("links together") && r.GetReferences("interior").Count > 0)
                    wallFallback = Away(centre, at);
                continue;
            }

            var candidate = ClassifyPlayerGate(world, centre, at, site.Id, regions);
            gates ??= [];
            gates.Add(candidate);
            if (candidate.Perimeter && candidate.DistanceSquared > maxPerimeterDistSq) maxPerimeterDistSq = candidate.DistanceSquared;
        }

        if (gates is null) return wallFallback ?? (hasGateway ? centre : PastCentreDoor(world, centre));

        return PickPlayerGate(gates, maxPerimeterDistSq, near, wallFallback);
    }

    /// <summary>
    /// Original player-outpost waypoint walk (<c>FUN_140929560</c>), used when <see cref="World.RaidGateFix"/> is off.
    /// </summary>
    static Vector2 FaithfulPlayerExit(World world, GameDatabase db, IGateRegions? regions, PlayerTown town,
        Dictionary<string, GameRecord?> cache, Vector2 centre)
    {
        bool gates = false;
        var sites = world.Buildings.All;
        for (int i = sites.Count - 1; i >= 0; i--)
        {
            var site = sites[i];
            if (site.Town != town.Number || db.Find(site.Record) is not { } r || !r.GetBool("is gateway")) continue;

            gates = true;
            if (site.Destroyed || site.Hibernated || site.Ruined) continue;

            var at = Flat(site.Position);
            bool gate = TownBuildings.IsGate(db, r, cache);
            if (gate && !(OwnCode(regions, site.Id) > 0)) return GatePoint(centre, at, site.Id, regions);
            if (!gate && r.GetBool("links together") && r.GetReferences("interior").Count > 0) return Away(centre, at);
        }

        return gates ? centre : PastCentreDoor(world, centre);
    }

    /// <summary>
    /// Classifies a player outpost gate building into a sealed outer gate, an unsealed/unlabelled perimeter gate, or an interior gate, computing its
    /// outward exit point so backwards-placed outer gates push outward instead of into the base.
    /// </summary>
    static PlayerGateCandidate ClassifyPlayerGate(World world, Vector2 centre, Vector2 at, string building, IGateRegions? regions)
    {
        float distSq = Vector2.DistanceSquared(at, centre);
        var codes = GateCodes(regions, building);
        var sides = regions?.SidesOf(building);
        if (codes is { First: > 0, Second: 0 })
        {
            var exit = GatePoint(centre, at, building, regions);
            bool outside = !InsideWalls(world, regions, exit);
            return new(exit, distSq, Sealed: outside, Perimeter: outside);
        }

        if (codes is { First: 0, Second: > 0 })
        {
            if (sides is { } rev && Vector2.Dot(Flat(rev.First - rev.Second), at - centre) > 0)
            {
                var exit = GatePointFrom(rev.First, rev.Second, centre, at);
                bool outside = !InsideWalls(world, regions, exit);
                return new(exit, distSq, Sealed: outside, Perimeter: outside);
            }

            return new(OutwardGatePoint(centre, at, sides), distSq, Sealed: false, Perimeter: false);
        }

        var outward = OutwardGatePoint(centre, at, sides);
        bool open = (codes is null || codes is { First: 0, Second: 0 }) && !InsideWalls(world, regions, outward);
        return new(outward, distSq, Sealed: false, Perimeter: open);
    }

    /// <summary>
    /// Selects the winning exit point from <paramref name="gates"/> (listed last-built first): excludes unsealed inner partition gates that lie far
    /// inside the outermost perimeter gate; when <paramref name="near"/> is set picks the qualifying perimeter gate nearest it, otherwise prefers
    /// sealed outer gates then perimeter open gates in last-built order; falls back to <paramref name="wallFallback"/> or the outermost gate.
    /// </summary>
    static Vector2 PickPlayerGate(List<PlayerGateCandidate> gates, float maxPerimeterDistSq, Vector2? near, Vector2? wallFallback)
    {
        float innerCutSq = maxPerimeterDistSq * InnerGateShare * InnerGateShare;
        PlayerGateCandidate? best = null;
        float bestNearSq = float.MaxValue;

        for (int i = 0; i < gates.Count; i++)
        {
            var g = gates[i];
            if (!g.Perimeter) continue;
            if (!g.Sealed && maxPerimeterDistSq > 0 && g.DistanceSquared < innerCutSq) continue;

            if (near is { } from)
            {
                float d = Vector2.DistanceSquared(g.Exit, from);
                if (best is null || d < bestNearSq) (best, bestNearSq) = (g, d);
            }
            else if (best is null || g.Sealed && !best.Value.Sealed)
            {
                best = g;
            }
        }

        if (best is { } picked) return picked.Exit;
        if (wallFallback is { } wall) return wall;

        // Every gate was marked interior (e.g. an unmeshed marker or nested walls): still stand outside the outermost gate instead of the centre.
        var outermost = gates[0];
        for (int i = 1; i < gates.Count; i++)
            if (gates[i].DistanceSquared > outermost.DistanceSquared) outermost = gates[i];
        return outermost.Exit;
    }

    /// <summary>
    /// Whether <paramref name="point"/> lies on a navmesh polygon inside a walled region (<c>code &gt; 0</c>).
    /// </summary>
    internal static bool InsideWalls(World world, IGateRegions? regions, Vector2 point)
    {
        if (regions is null) return false;

        float y = world.Walkability.GroundHeight(point.X, point.Y);
        return regions.CodeAt(new Vector3(point.X, y, point.Y)) > 0;
    }

    /// <summary>
    /// A town's waypoint by its handle: a placed town's (destroyed buildings left out), a player town's over its sites built or not, ruins left out
    /// (a gate outside the walls, or a building that links together with an interior), a nest's centre (it has no gates, and its camp's buildings
    /// register no doors: engine choice). <paramref name="cache"/> is the caller's functionality cache (not shared between threads).
    /// </summary>
    public static Vector2 Of(World world, PopulationData data, IGateRegions? regions, CampaignTown town, Dictionary<string, GameRecord?> cache) =>
        Of(world, data, regions, town, cache, near: null);

    /// <summary>
    /// <see cref="Of(World, PopulationData, IGateRegions?, CampaignTown, Dictionary{string, GameRecord?})"/>, preferring the qualifying perimeter
    /// gate nearest <paramref name="near"/> for a player outpost when <see cref="World.RaidGateFix"/> is enabled.
    /// </summary>
    internal static Vector2 Of(World world, PopulationData data, IGateRegions? regions, CampaignTown town, Dictionary<string, GameRecord?> cache,
        Vector2? near)
    {
        if (town.Site >= 0) return Of(world, data.Sites[town.Site], regions);
        if (town.Nest > 0) return Centre(world, data, town);

        return world.Buildings.FindTown(town.PlayerTown) is { } player ? Of(world, data.Db, regions, player, cache, near) : default;
    }

    /// <summary>
    /// <c>Town::hasGates</c> (slot 94: the gate set Town <c>+0x390</c> is not empty; false for a nest's TownBase), <b>Verified</b>: the set is filled
    /// only by Building slot 138 (<c>FUN_140551b20</c>, run from the Building constructor), which adds a building whose record has
    /// <c>is gateway</c>, built or not: gates and the gateway walls alike (docs/game/dialogue.md, conditions 49 and 58). An in-place upgrade
    /// into a wall gate without <c>is gateway</c> is not tracked; the base data has none. Nothing leaves the original's set before a reload; here a
    /// dismantled gate no longer counts (engine choice).
    /// </summary>
    public static bool HasGates(World world, PopulationData data, CampaignTown town)
    {
        if (town.Site >= 0) return PlacedGates(data, town);

        foreach (var site in world.Buildings.All)
            if (site.Town == town.PlayerTown && IsGateway(data, site.Record)) return true;
        return false;
    }

    /// <summary>
    /// <see cref="HasGates"/> for a placed town: an <c>is gateway</c> building; a nest (a TownBase) has none.
    /// </summary>
    static bool PlacedGates(PopulationData data, CampaignTown town)
    {
        var placed = data.Sites[town.Site];
        if (placed.Town.Type == Meitou.Data.Gameplay.TownType.Nest) return false;

        foreach (var b in placed.Buildings)
            if (IsGateway(data, b.BuildingId)) return true;
        return false;
    }

    /// <summary>
    /// Whether the BUILDING record <paramref name="id"/> has <c>is gateway</c>.
    /// </summary>
    static bool IsGateway(PopulationData data, string id) => data.Db.Find(id)?.GetBool("is gateway") == true;

    /// <summary>
    /// The centre of a town (a placed one's site, a nest's, a player town's); the map's origin for one that is not there.
    /// </summary>
    public static Vector2 Centre(World world, PopulationData data, CampaignTown town) => AiSystem.TownCircle(data, world, town)?.Centre ?? default;

    /// <summary>
    /// A gate's point (<c>FUN_140929560</c>, <b>Verified</b> by disassembly): its first door's outer marker (<c>doorClosedPositionOut</c>
    /// <c>+0x3bc</c>) moved <see cref="Offset"/> along the horizontal way from its inner marker (<c>+0x3c8</c>) to it, so outward through the gate
    /// whatever the town's position. Engine choice: a gate the labelling did not list (its zone's navmesh not built) uses <see cref="Away"/> from the
    /// gate's origin.
    /// </summary>
    static Vector2 GatePoint(Vector2 centre, Vector2 origin, string building, IGateRegions? regions)
    {
        if (regions?.SidesOf(building) is not { } sides) return Away(centre, origin);

        return GatePointFrom(sides.Second, sides.First, centre, origin);
    }

    /// <summary>
    /// Like <see cref="GatePoint"/>, oriented away from <paramref name="centre"/> when the gate's own door direction points inward (a reversed gate
    /// in an unsealed or unlabelled base).
    /// </summary>
    static Vector2 OutwardGatePoint(Vector2 centre, Vector2 origin, GateSide? sides)
    {
        if (sides is not { } s) return Away(centre, origin);

        bool flip = Vector2.Dot(Flat(s.Second - s.First), origin - centre) < 0;
        return flip ? GatePointFrom(s.First, s.Second, centre, origin) : GatePointFrom(s.Second, s.First, centre, origin);
    }

    /// <summary>
    /// Moves <see cref="Offset"/> outward from the marker on <paramref name="outside"/>'s side along the horizontal vector from
    /// <paramref name="inside"/> to <paramref name="outside"/>; falls back to <see cref="Away"/> when degenerate.
    /// </summary>
    static Vector2 GatePointFrom(Vector3 outside, Vector3 inside, Vector2 centre, Vector2 origin)
    {
        // The side points are the markers pushed apart by half their distance, so the outer marker lies a quarter of the way back from outside.
        var through = outside - inside;
        var marker = outside - through / 4;
        var way = new Vector2(through.X, through.Z);
        if (way.LengthSquared() == 0) return Away(centre, origin);

        return Flat(marker) + Vector2.Normalize(way) * Offset;
    }

    /// <summary>
    /// A point on the ground plane (X, Z).
    /// </summary>
    static Vector2 Flat(Vector3 p) => new(p.X, p.Z);

    /// <summary>
    /// Step 3 of the status-town lookup (<c>FUN_1405a51e0</c>, <b>Verified</b> by disassembly; docs/game/carry-loot.md "The status town"): for a
    /// town with gates (<c>Town</c> vfunc <c>0x2f0</c>), whether <paramref name="at"/> is within <see cref="GateStatusReach"/> (300, 3D) of the
    /// nearest <c>GatewayBuilding</c> (<c>Town</c> vfunc <c>0x308</c>, <c>FUN_140929910</c>)'s waypoint (<c>GatewayBuilding</c> vfunc <c>0x38</c>,
    /// <c>FUN_140596990</c>: <c>outer + (outer - inner) * 6</c> with a door, else its position). Lets travellers stopping at
    /// <see cref="Of(World, PopulationData, IGateRegions?, CampaignTown, Dictionary{string, GameRecord?})"/> arrive even when the gate lies beyond
    /// the town's radius (e.g. Stone Camp, issue #1932).
    /// </summary>
    public static bool NearGate(World world, PopulationData data, IGateRegions? regions, CampaignTown town, Vector3 at)
    {
        if (town.IsNone || town.Nest > 0) return false;
        if (town.Site >= 0) return NearPlacedGate(world, data, regions, town.Site, at);

        return NearPlayerGate(world, data, regions, town.PlayerTown, at);
    }

    /// <summary>
    /// <see cref="NearGate"/> for a placed town.
    /// </summary>
    static bool NearPlacedGate(World world, PopulationData data, IGateRegions? regions, int siteIndex, Vector3 at)
    {
        if (siteIndex >= data.Sites.Count) return false;

        var site = data.Sites[siteIndex];
        if (site.Town.Type == TownType.Nest) return false;

        TownBuilding? best = null;
        float bestD = float.MaxValue;
        var buildings = site.Buildings;
        for (int i = 0; i < buildings.Count; i++)
        {
            var b = buildings[i];
            if (!b.IsGateway || !b.IsGate) continue;

            float d = Vector3.DistanceSquared(b.Position, at);
            if (d < bestD) (best, bestD) = (b, d);
        }

        if (best is null) return false;

        var point = !world.Fixtures.IsDestroyed(best) && regions?.SidesOf(best.Key) is { } sides
            ? GateWaypoint(sides)
            : best.Position;
        return Vector3.DistanceSquared(point, at) < GateStatusReach * GateStatusReach;
    }

    /// <summary>
    /// Ensures the player-gate cache for <paramref name="world"/> is built on the tick thread before parallel status-town jobs read it.
    /// </summary>
    internal static void WarmPlayerGates(World world, PopulationData data) => PlayerGatesOf(world, data);

    /// <summary>
    /// The standing player gate sites of <paramref name="world"/> by town number, rebuilt when <see cref="BuildingRegistry.Revision"/> changes.
    /// </summary>
    static Dictionary<int, BuildSite[]> PlayerGatesOf(World world, PopulationData data)
    {
        long revision = world.Buildings.Revision;
        var cached = s_playerGateCache;
        if (cached is not null && ReferenceEquals(cached.World, world) && cached.Revision == revision) return cached.ByTown;

        Dictionary<int, List<BuildSite>>? lists = null;
        var sites = world.Buildings.All;
        for (int i = 0; i < sites.Count; i++)
        {
            var site = sites[i];
            if (site.Town == 0 || site.Destroyed || site.Hibernated || !IsPlayerGate(data.Db, site.Record)) continue;

            lists ??= [];
            if (!lists.TryGetValue(site.Town, out var list)) lists[site.Town] = list = [];
            list.Add(site);
        }

        var byTown = lists is null ? new Dictionary<int, BuildSite[]>() : new Dictionary<int, BuildSite[]>(lists.Count);
        if (lists is not null)
        {
            foreach (var (town, list) in lists) byTown[town] = [.. list];
        }

        s_playerGateCache = new PlayerGateCache(world, revision, byTown);
        return byTown;
    }

    /// <summary>
    /// <see cref="NearGate"/> for a player town.
    /// </summary>
    static bool NearPlayerGate(World world, PopulationData data, IGateRegions? regions, int playerTown, Vector3 at)
    {
        if (!PlayerGatesOf(world, data).TryGetValue(playerTown, out var gates)) return false;

        BuildSite? best = null;
        float bestD = float.MaxValue;
        for (int i = 0; i < gates.Length; i++)
        {
            var site = gates[i];
            if (site.Destroyed || site.Hibernated) continue;

            float d = Vector3.DistanceSquared(site.Position, at);
            if (d < bestD) (best, bestD) = (site, d);
        }

        if (best is null) return false;

        var point = !best.Ruined && regions?.SidesOf(best.Id) is { } sides
            ? GateWaypoint(sides)
            : best.Position;
        return Vector3.DistanceSquared(point, at) < GateStatusReach * GateStatusReach;
    }

    /// <summary>
    /// Whether the player building record <paramref name="record"/> is a gateway with a gate, as this thread worked it out the first time.
    /// </summary>
    static bool IsPlayerGate(GameDatabase db, string record)
    {
        var cache = GatesCache(db);
        if (s_playerGates!.TryGetValue(record, out bool gate)) return gate;

        gate = db.Find(record) is { } r && r.GetBool("is gateway") && TownBuildings.IsGate(db, r, cache);
        return s_playerGates[record] = gate;
    }

    /// <summary>
    /// <c>GatewayBuilding</c> vfunc <c>0x38</c> (<c>FUN_140596990</c>, <b>Verified</b>): <c>outer + (outer - inner) * 6</c>.
    /// </summary>
    static Vector3 GateWaypoint(GateSide sides)
    {
        // The side points are pushed apart by half the marker span, so (Second - First) / 2 is outer - inner and Second - step / 2 is outer.
        var step = (sides.Second - sides.First) * 0.5f;
        var outer = sides.Second - step * 0.5f;
        return outer + step * GateWaypointSteps;
    }

    /// <summary>
    /// This thread's functionality cache for <paramref name="db"/>.
    /// </summary>
    static Dictionary<string, GameRecord?> GatesCache(GameDatabase db)
    {
        if (s_gates is not null && ReferenceEquals(s_gatesOf, db)) return s_gates;

        s_gates = new(StringComparer.Ordinal);
        s_playerGates = new(StringComparer.Ordinal);
        s_gatesOf = db;
        return s_gates;
    }

    /// <summary>
    /// The point <see cref="Offset"/> beyond <paramref name="at"/> on the way out from <paramref name="centre"/>; the centre when the two are
    /// the same. A wall's point (<c>FUN_140929560</c>, <b>Verified</b>: its position moved along its position minus the town's).
    /// </summary>
    static Vector2 Away(Vector2 centre, Vector2 at)
    {
        var d = at - centre;
        return d.LengthSquared() > 0 ? at + Vector2.Normalize(d) * Offset : centre;
    }
}