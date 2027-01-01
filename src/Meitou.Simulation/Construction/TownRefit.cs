using System.Numerics;
using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation.Population;
using Meitou.Simulation.Towns;

namespace Meitou.Simulation.Construction;

/// <summary>
/// A player town's reassessment after a placement or a dismantle (<c>FUN_14054d080</c>, <c>FUN_1405488f0</c> <c>Town::reassessTownPosition</c>,
/// docs/game/buildings-production.md "Outposts"): the touched town is refitted, every other town of its human faction is refitted, then the first
/// overlapping town is merged into the larger. The other human factions' towns stay out of it (the original has one player faction): their
/// buildings did not change, and refitting every clan's held a server up at each building placed.
/// </summary>
static class TownRefit
{
    /// <summary>
    /// The building function keys the centre sets read (BF_REFINERY 4, BF_FLUFF 18, BF_SHELL_WITH_INTERIOR 19, WALL 20, GATE 21; the last four come
    /// from the building's constructor, <b>Verified</b>).
    /// </summary>
    public const int Refinery = 4, Fluff = 18, Shell = 19, Wall = 20, Gate = 21;
    /// <summary>
    /// The weight of a house or gate in the centre against one top-level refinery-function building (<b>Verified</b>, disassembly of
    /// <c>FUN_1405488f0</c>).
    /// </summary>
    const float HouseWeight = 4;
    /// <summary>
    /// The half size of the box the centre looks for the closest navmesh point in (<b>Verified</b>, <c>FUN_1403a3ac0</c>).
    /// </summary>
    public const float SnapReach = 500;

    /// <summary>
    /// Reassesses <paramref name="touched"/> (null: the town the building belongs to is not a player outpost, so only the others are refitted). A
    /// placed town's twin (<see cref="PlayerTown.Twin"/>) gets its radius only (<see cref="Resize"/>) and takes no part in a merge (engine choice: a
    /// placed town can neither go nor take in the larger outpost next to it). <paramref name="owner"/>: the faction whose other towns are refitted
    /// (one no human plays: every human faction's).
    /// </summary>
    public static void Reassess(World world, PlayerTown? touched, int owner, ConstructionSystem? kinds)
    {
        var members = new TownMembers(world);
        bool removed = touched is not null && Refit(world, touched, members, kinds);
        bool all = !world.Players.IsPlayed(owner);
        foreach (var other in Played(world).Where(t => t != touched && (all || t.Owner == owner)).ToList())
            Refit(world, other, members, kinds);

        if (touched is { Twin: false } && !removed) Merge(world, touched, kinds);
    }

    /// <summary>
    /// The human factions' towns in the world, the twins too.
    /// </summary>
    static IEnumerable<PlayerTown> Played(World world) =>
        world.Buildings.Towns.Where(t => world.Players.IsPlayed(t.Owner) && !world.Buildings.IsTownHibernated(t.Number));

    /// <summary>
    /// The human factions' outposts that can move, merge and go: all but the twins.
    /// </summary>
    static IEnumerable<PlayerTown> Refittable(World world) => Played(world).Where(t => !t.Twin);

    /// <summary>
    /// Shrinks any refittable outpost whose saved <see cref="PlayerTown.Override"/> exceeds the radius of its current members (without moving its
    /// centre, so no navmesh is needed at load time): repairs clan saves whose outposts were inflated by dropped <c>NO_TOWN</c> handles or foreign
    /// outdoor camps (#3234).
    /// </summary>
    public static void ClampInflatedOutposts(World world, ConstructionSystem? kinds)
    {
        var grouped = new TownMembers(world);
        foreach (var town in Refittable(world))
        {
            if (town.Override <= 0) continue;

            var members = grouped.Of(town);
            var (_, weight) = Weigh(members, kinds);
            if (weight == 0) continue;

            float expected = Math.Clamp(RadiusOf(town, members, kinds), ConstructionSystem.TownRadiusMin, ConstructionSystem.TownRadiusMax);
            if (town.Override > expected) town.Override = expected;
        }
    }

    /// <summary>
    /// Takes out every outpost a save of Meitou left without a single building (#4840; engine choice: the original removes an outpost only as it
    /// refits one, so an empty one stands until the next placement or dismantle). One whose buildings are all of a mod no longer loaded goes too:
    /// they are not read. Asked once a save's buildings are all read and in their outposts.
    /// </summary>
    public static void RemoveEmpty(World world)
    {
        if (world.Buildings.Towns.Count == 0) return;

        var members = new TownMembers(world);
        foreach (var town in Refittable(world).Where(t => members.Of(t).Count == 0).ToList()) world.Buildings.RemoveTown(town);
    }

    /// <summary>
    /// Moves the town's centre to its buildings (<see cref="TownMembers.Of"/>) and sizes its radius to them: the centre is the mean of the houses and wall gates (weight 4) and the
    /// top-level refinery-function buildings (weight 1), put on the navmesh by the two-step 3D snap (<see cref="RefitSnap"/>, box <see cref="SnapReach"/>) at the terrain height (slot 32
    /// <c>FUN_140933b90</c>; the town keeps its old position when there is none); the radius is <see cref="ConstructionSystem.TownRadiusMargin"/> beyond the farthest building that is not a wall
    /// piece, at least <see cref="ConstructionSystem.TownRadiusStart"/>, within [<see cref="ConstructionSystem.TownRadiusMin"/>,
    /// <see cref="ConstructionSystem.TownRadiusMax"/>]. A town with no such building keeps its centre and radius, and is removed when it has no
    /// building at all. Returns true when the town was removed. A twin is only resized (<see cref="Resize"/>).
    /// </summary>
    static bool Refit(World world, PlayerTown town, TownMembers grouped, ConstructionSystem? kinds)
    {
        if (town.Twin)
        {
            if (world.SystemOf<PopulationSystem>()?.Data is { } data) Resize(data, town, grouped, kinds);
            return false;
        }

        var members = grouped.Of(town);
        var (sum, weight) = Weigh(members, kinds);
        if (weight == 0)
        {
            if (members.Count > 0) return false;

            world.Buildings.RemoveTown(town);
            return true;
        }

        if (town.LastSnap.Snap(world.Walkability, sum / weight) is { } spot)
            town.Position = new Vector3(spot.X, world.Walkability.GroundHeight(spot.X, spot.Y), spot.Y);

        town.Override = Math.Clamp(RadiusOf(town, members, kinds), ConstructionSystem.TownRadiusMin, ConstructionSystem.TownRadiusMax);
        return false;
    }

    /// <summary>
    /// Sizes the human factions' placed towns once a save's buildings are all read, those with a radius saved or a building of the player's in them
    /// (engine choice: the original keeps the radius saved, which goes with the centre saved beside it, and Meitou keeps the placed town's centre).
    /// </summary>
    public static void SizeTwins(World world, PopulationData data)
    {
        if (!world.Buildings.Towns.Any(t => t.Twin)) return;

        var members = new TownMembers(world);
        foreach (var twin in Played(world).Where(t => t.Twin && (t.Override > 1 || members.Of(t).Count > 0)))
            Resize(data, twin, members, world.SystemOf<ConstructionSystem>());
    }

    /// <summary>
    /// Sizes one placed town's twin that took in an outpost's buildings (<see cref="TownTwins"/>), as a merge reassesses the survivor.
    /// </summary>
    public static void SizeTwin(World world, PopulationData data, PlayerTown twin) =>
        Resize(data, twin, new TownMembers(world), world.SystemOf<ConstructionSystem>());

    /// <summary>
    /// Sizes a placed town's twin to the buildings the town has, the level's, those an admin added and the player's, by an outpost's rules
    /// (the original tells the two apart nowhere: its one test is the town's faction, <b>Verified</b>, <c>FUN_1405488f0</c>). Engine choice: the
    /// centre stays the placed town's, where the original moves it to the buildings' mean, as the residents, the camps and the map's marker stand
    /// by it; the radius is measured from there, so it still holds every building.
    /// </summary>
    static void Resize(PopulationData data, PlayerTown twin, TownMembers grouped, ConstructionSystem? kinds)
    {
        if (TownTwins.SiteOf(data, twin) is not (>= 0 and var index)) return;

        var site = data.Sites[index];
        List<BuildSite> members = [.. grouped.Of(twin), .. grouped.AddedTo(index)];
        bool centred = Weigh(members, kinds).Weight > 0;
        float radius = RadiusOf(twin, members, kinds);
        foreach (var b in site.Buildings)
        {
            centred |= (kinds?.FunctionKey(b.BuildingId) ?? Fluff) is Shell or Gate or Refinery;
            if (kinds?.IsWallPiece(b.BuildingId) == true) continue;

            radius = MathF.Max(radius, ConstructionSystem.DistanceXz(b.Position, twin.Position) + ConstructionSystem.TownRadiusMargin);
        }

        if (!centred) return;

        twin.Override = Math.Clamp(radius, ConstructionSystem.TownRadiusMin, ConstructionSystem.TownRadiusMax);
        TownTwins.Measure(site, twin);
    }

    /// <summary>
    /// Where the centre (X, Y and Z the weighted means of the members' world positions) lands on the navmesh: the two-step 3D snap
    /// (<see cref="RefitSnap"/>) where the walkability knows its faces, else the 2D closest walkable point (<see cref="WalkableSpots.Closest"/>);
    /// null when there is none (the town keeps its position).
    /// </summary>
    internal static Vector2? Snap(IWalkability walk, Vector3 centre)
    {
        if (Navigation.NavSurfaceFaces.ForSnap(walk, centre, SnapReach) is { } faces)
            return RefitSnap.Snap(faces, centre) is { } snapped ? new Vector2(snapped.X, snapped.Z) : null;

        return WalkableSpots.Closest(walk, new Vector2(centre.X, centre.Z), SnapReach, out var spot) ? spot : null;
    }

    /// <summary>
    /// The weighted sum of the building positions and the total weight (0: no house, gate or top-level refinery-function building).
    /// </summary>
    static (Vector3 Sum, float Weight) Weigh(List<BuildSite> members, ConstructionSystem? kinds)
    {
        var sum = Vector3.Zero;
        float weight = 0;
        foreach (var s in members)
        {
            int key = kinds?.FunctionKey(s.Record) ?? Fluff;
            float w = key is Shell or Gate ? HouseWeight : key == Refinery && s.Parent is null ? 1 : 0;
            sum += s.Position * w;
            weight += w;
        }

        return (sum, weight);
    }

    /// <summary>
    /// The radius round the town's centre: the farthest building that is not a wall piece (a gate is none) plus the margin, from the start radius.
    /// </summary>
    static float RadiusOf(PlayerTown town, List<BuildSite> members, ConstructionSystem? kinds)
    {
        float radius = ConstructionSystem.TownRadiusStart;
        foreach (var s in members)
        {
            if (kinds?.IsWallPiece(s.Record) == true) continue;

            radius = MathF.Max(radius, ConstructionSystem.DistanceXz(s.Position, town.Position) + ConstructionSystem.TownRadiusMargin);
        }

        return radius;
    }

    /// <summary>
    /// Merges the first overlapping outpost of the same human faction into the larger town, retaining this town on ties and reassessing the survivor.
    /// </summary>
    static void Merge(World world, PlayerTown town, ConstructionSystem? kinds)
    {
        var other = Refittable(world)
            .FirstOrDefault(t => t != town && (t.Owner == town.Owner || !world.Players.IsPlayed(town.Owner)) &&
                ConstructionSystem.DistanceXzSquared(t.Position, town.Position) < (t.Radius + town.Radius) * (t.Radius + town.Radius));
        if (other is null) return;

        var survivor = town.Radius >= other.Radius ? town : other;
        var removed = survivor == town ? other : town;
        world.Buildings.MoveTownBuildings(removed, survivor);
        world.Buildings.RemoveTown(removed);
        Reassess(world, survivor, survivor.Owner, kinds);
    }
}
