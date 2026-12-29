using System.Numerics;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation.Construction;

/// <summary>
/// How near a worker must stand to a building to build, operate or mine it (docs/game/buildings-production.md "Work distance"): within the building's
/// reach of it, twice that once the worker has stopped (the original's <c>isMoving</c> doubling). The gap is to the building's position or its
/// footprint hull, whichever is nearer (the original measures to its position marker and also counts a worker touching its collision; the hull
/// stands in for touching).
/// </summary>
public static class SiteReach
{
    #region Arrival

    /// <summary>
    /// The construction reach of any building (<c>Building::getReachRange</c>, <b>Observed</b>).
    /// </summary>
    public const float Building = 40;

    /// <summary>
    /// The construction reach of a wall (<c>WallBuilding::getReachRange</c>, <b>Observed</b>).
    /// </summary>
    public const float Wall = 60;

    /// <summary>
    /// The X/Z gap from <paramref name="from"/> to the site: the nearer of its position and its footprint hull by <paramref name="edge"/> (0 inside),
    /// as the original arrives by its position marker or by touching its collision. A ramp's hull lies 159..188 off its origin on the wall, so a
    /// builder standing on the origin was 164 off the hull and never arrived (#1432).
    /// </summary>
    public static float Gap(Func<BuildSite, Vector2, float?>? edge, BuildSite site, Vector3 from)
    {
        var point = new Vector2(from.X, from.Z);
        float marker = Vector2.Distance(point, new Vector2(site.Position.X, site.Position.Z));
        return edge?.Invoke(site, point) is { } hull ? MathF.Min(hull, marker) : marker;
    }

    /// <summary>
    /// Within <paramref name="reach"/>, or twice it when the character has stopped (<see cref="MoveFlags.OnItsWay"/>).
    /// </summary>
    public static bool Within(in CharacterHot n, float gap, float reach) =>
        gap < reach || ((n.Flags & (ushort)MoveFlags.OnItsWay) == 0 && gap < 2 * reach);

    /// <summary>
    /// The height difference below which a worker has arrived at a building when it is not on the building's floor (<c>AI::isWithinChoppingRange</c>,
    /// <b>Verified</b> <c>FUN_14059c6d0</c>): 130 for a door or a building with a door, else 45 for a building standing outside any building, else 15
    /// (a BUILDING with <c>ceiling placement</c>, <c>vfunc 0x428</c> <c>FUN_1400f81b0</c>, also gets 45; it is not read).
    /// </summary>
    public static float HeightLimit(bool door, bool inBuilding) => door ? 130 : inBuilding ? 15 : 45;

    /// <summary>
    /// Whether the worker is at the site's height: a height difference below <see cref="HeightLimit"/> stands for "the same floor, or close enough"
    /// where Meitou knows no floor (the original passes the same floor whatever the difference: <see cref="SameFloorOutdoors"/>).
    /// </summary>
    public static bool AtHeight(in CharacterHot n, BuildSite site, bool door) => AtHeight(n, site, site.Position.Y, door);

    /// <summary>
    /// <see cref="AtHeight(in CharacterHot, BuildSite, bool)"/> measured from <paramref name="floorY"/>, the height of the floor the site belongs to
    /// (a ceiling light hangs up to about 50 over its floor, #592).
    /// </summary>
    public static bool AtHeight(in CharacterHot n, BuildSite site, float floorY, bool door) =>
        MathF.Abs(n.Position.Y - floorY) < HeightLimit(door, InBuilding(site));

    /// <summary>
    /// Whether the site stands inside a building (the original's containing-building handle, slot 0x1d8).
    /// </summary>
    public static bool InBuilding(BuildSite site) => site.Parent is not null && !site.Outside;

    /// <summary>
    /// A floor-0 site outside any building (no parent, or snapped to a building's outside): an outdoor worker is on its floor whatever the height.
    /// </summary>
    internal static bool OutdoorGround(BuildSite site) => (site.Parent is null || site.Outside) && site.Floor == 0;

    /// <summary>
    /// <see cref="OutdoorGround"/> for a site that may be a town's, which has no parent even in a house: the room at its place is looked up too (just
    /// over its origin, which can lie a hair under the floor).
    /// </summary>
    internal static bool OutdoorSite(World world, BuildSite site) =>
        OutdoorGround(site) && world.Sight.PlaceAt(site.Position with { Y = site.Position.Y + RoomFloorTolerance }) < 0;

    /// <summary>
    /// The same-floor half of <c>AI::isWithinChoppingRange</c>, which passes whatever the height, as far as Meitou knows floors: a worker outdoors
    /// (floor 0) at an outdoor ground site (<see cref="OutdoorGround"/>). A building's origin can lie far under or over the ground it is worked from
    /// (#1255, #1246, #4289). A town's machine, seat or workplace has no parent even in a house: its caller tests the room too
    /// (<see cref="OutdoorSite"/>).
    /// <paramref name="slot"/> is negative where the caller knows none; the worker's place is then looked up.
    /// </summary>
    internal static bool SameFloorOutdoors(World world, int slot, in CharacterHot n, BuildSite site) =>
        OutdoorGround(site) && (slot < 0 ? world.Sight.PlaceAt(n.Position) < 0 : world.Sight.Outdoors(slot));

    /// <summary>
    /// How far from a point its walkable face is looked for (<see cref="IWalkability.InteriorNear"/>; engine choice: a worker or a use node stands
    /// on one).
    /// </summary>
    internal const float RoomFaceReach = 10;

    /// <summary>
    /// Whether a worker at <paramref name="at"/>, not in the room of the building holding <paramref name="site"/>
    /// (<see cref="Perception.SightMap.InRoomOfSite(BuildSite, int)"/>), has its wall between them: it stands on no building's floor (a roof is
    /// one) and outside the room also at the site's height, so the ground under a raised floor the navmesh lacks is not outside
    /// (<see cref="Perception.SightMap.NearRoomOfSite"/>). Never for a site outside any building. Engine choice: the original's worker, within
    /// reach of a bench through a house's wall, walked round to it by the door (docs/game/buildings-production.md "Work distance", #1180).
    /// </summary>
    internal static bool ThroughWall(World world, BuildSite site, Vector3 at) => InBuilding(site)
        && !world.Sight.NearRoomOfSite(site, at with { Y = site.Position.Y }, Locks.FixtureRegistry.StoreRoomMargin)
        && world.Walkability.InteriorNear(at, RoomFaceReach) is null;

    /// <summary>
    /// <see cref="ThroughWall(World, BuildSite, Vector3)"/> for a piece of a town house or camp, or a workplace, standing at
    /// <paramref name="piece"/>: the building is the one whose room holds it (<see cref="Perception.SightMap.PlaceAt"/>, looked for just over its
    /// origin, which can lie a hair under the floor); never for one outside any room, nor for a workplace whose own room that is
    /// (<paramref name="self"/>, its building key): its walls are not round it, and its use node can stand outside.
    /// </summary>
    internal static bool ThroughWall(World world, Vector3 piece, Vector3 at, string? self = null)
    {
        var over = piece with { Y = piece.Y + RoomFloorTolerance };
        return world.Sight.PlaceAt(over) is >= 0 and var room
            && (self is null || world.Sight.PlaceKey(room) != self)
            && !world.Sight.NearRoom(room, at with { Y = over.Y }, Locks.FixtureRegistry.StoreRoomMargin)
            && world.Walkability.InteriorNear(at, RoomFaceReach) is null;
    }

    #endregion

    #region Work spot

    /// <summary>
    /// The spacing (units) of the rings and the number of directions per ring <see cref="WorkSpot"/> searches (engine choice: finer than a
    /// worker's body, coarse enough to search a builder's ring in a few hundred stand tests).
    /// </summary>
    const float SpotStep = 4;

    /// <summary>
    /// The directions on each ring <see cref="WorkSpot"/> searches.
    /// </summary>
    const int SpotDirections = 16;

    /// <summary>
    /// How far past the reach from the site's position <see cref="WorkSpot"/> searches (engine choice: the reach is measured to the footprint's
    /// edge, so a spot within the reach of a wide storage chest or bench lies further than the reach from its middle).
    /// </summary>
    const float SpotMargin = 40;

    /// <summary>
    /// How far over a site's own height the surface found at its position may lie and still be its floor (engine choice: the navmesh follows a
    /// floor within a few units either way).
    /// </summary>
    public const float FloorAbove = 10;

    /// <summary>
    /// How far over a site's saved origin the room map's floor may lie and still be the floor it stands on (engine choice: a saved origin can sit
    /// just under its floor's collision, #1811: 0.0023 under a Longhouse table; a fixture hung from a slab lies far further under it).
    /// </summary>
    internal const float RoomFloorTolerance = 1;

    /// <summary>
    /// The floor under a site placed at <paramref name="at"/> as the navmesh shows it: the surface at its position nearest its height, unless that
    /// lies more than <see cref="FloorAbove"/> over it; then the site's own height. Furniture against a wall can stand where the floor's mesh is cut
    /// (the wall's collision takes the floor round it), so the only surface at its position is the storey above: taken as the floor, the builders'
    /// work spot went upstairs and they walked past the piece to stand over it. Observed (a player save, a Bughouse's storage ghost 14 from a metal
    /// interior wall: navmesh only at 335 over its 191).
    /// </summary>
    public static float FloorAt(IWalkability walk, Vector3 at) => FloorAt(walk, at, null);

    /// <summary>
    /// The room map's floor at the site (<paramref name="roomFloor"/>) when it lies at most <see cref="RoomFloorTolerance"/> over the site, else
    /// <see cref="FloorAt(IWalkability, Vector3)"/>: the navmesh can show only the terrain under a house where furniture cuts the floor's mesh (#1811).
    /// </summary>
    internal static float FloorAt(IWalkability walk, Vector3 at, float? roomFloor)
    {
        if (roomFloor is { } floor && floor <= at.Y + RoomFloorTolerance) return floor;

        float ground = walk.GroundHeight(at.X, at.Z, at.Y);
        return ground <= at.Y + FloorAbove ? ground : at.Y;
    }

    /// <summary>
    /// The point a worker walks to for a site it works from <paramref name="reach"/> (the original walks to the site's position marker,
    /// docs/game/buildings-production.md "Where the walk to a building goes"): the site's own position on its floor (<paramref name="floorY"/>) when a
    /// worker can stand there within <paramref name="heightLimit"/> of the floor; else, of the points on rings round it out to the reach plus
    /// <see cref="SpotMargin"/> that lie on that floor and within the reach (<see cref="Gap"/>), the one nearest <paramref name="from"/>; else the
    /// site's position. Engine choice: furniture cuts holes in a floor's mesh (<see cref="IWalkability.FloorNear"/>), so a walk to the position
    /// itself can end on any surface within the path's goal floor slack (<see cref="Navigation.NavQuery.GoalFloorSlack"/>, 40), such as a stair
    /// beside it, where the arrival's height limit (<see cref="HeightLimit"/>, 15 inside a building) is never met.
    /// </summary>
    public static Vector3 WorkSpot(IWalkability walk, Func<BuildSite, Vector2, float?>? edge, BuildSite site, float floorY, float heightLimit,
        float reach, Vector3 from) =>
        WorkSpot(walk, edge, site, floorY, heightLimit, reach, from, null);

    /// <summary>
    /// <see cref="WorkSpot(IWalkability, Func{BuildSite, Vector2, float?}?, BuildSite, float, float, float, Vector3)"/> taking only spots that
    /// <paramref name="inRoom"/> passes (all when null): for a site inside a building, its room's. The terrain outside a house's wall lies within a
    /// few units of its ground floor, so the ring search sent builders to the outside of the wall, and they built the piece through it (#2038).
    /// </summary>
    public static Vector3 WorkSpot(IWalkability walk, Func<BuildSite, Vector2, float?>? edge, BuildSite site, float floorY, float heightLimit,
        float reach, Vector3 from, Func<Vector3, bool>? inRoom) =>
        SpotOnFloor(walk, edge, site, floorY, heightLimit, reach, from, inRoom) ?? site.Position;

    /// <summary>
    /// <see cref="WorkSpot(IWalkability, Func{BuildSite, Vector2, float?}?, BuildSite, float, float, float, Vector3, Func{Vector3, bool}?)"/>
    /// without its last fallback: null when no spot lies on the floor.
    /// </summary>
    internal static Vector3? SpotOnFloor(IWalkability walk, Func<BuildSite, Vector2, float?>? edge, BuildSite site, float floorY,
        float heightLimit, float reach, Vector3 from, Func<Vector3, bool>? inRoom)
    {
        var at = site.Position;
        if (OnFloor(walk, at.X, at.Z, floorY, heightLimit, out float y) && inRoom?.Invoke(new Vector3(at.X, y, at.Z)) != false)
            return new Vector3(at.X, y, at.Z);

        return NearestOnFloor(walk, edge, site, floorY, heightLimit, reach, from, inRoom);
    }

    /// <summary>
    /// <see cref="SpotOnFloor"/> on the site's floor (<paramref name="floorY"/>). With none, an <paramref name="outdoors"/> ground site's
    /// (<see cref="OutdoorGround"/>, <see cref="OutdoorSite"/>) on the surface under it, whose outdoor worker is on its floor at any height; else the site's position. A
    /// Searchlight on a gate's top, 90 over the ground, was walked to at its own height, which no path reaches, so the walk was impossible at once
    /// and the Engineer put its fetched materials back, again and again (#2200, docs/game/buildings-production.md "Work distance").
    /// </summary>
    internal static Vector3 SpotOrGround(IWalkability walk, Func<BuildSite, Vector2, float?>? edge, BuildSite site, float floorY,
        float heightLimit, float reach, Vector3 from, Func<Vector3, bool>? inRoom, bool outdoors)
    {
        var at = site.Position;
        if (SpotOnFloor(walk, edge, site, floorY, heightLimit, reach, from, inRoom) is { } onFloor) return onFloor;
        if (!outdoors) return at;

        return SpotOnFloor(walk, edge, site, walk.GroundHeight(at.X, at.Z, at.Y), heightLimit, reach, from, inRoom) ?? at;
    }

    /// <summary>
    /// The ring search of <see cref="WorkSpot"/> on the ground round the site, whatever its height against the site's: each spot on the surface
    /// nearest the terrain there (<see cref="GroundAt"/>), within <paramref name="heightLimit"/> of that terrain and passing <paramref name="inRoom"/> (any when null), so that
    /// none lies in a house at a wall's foot. Null when none is within the reach.
    /// </summary>
    internal static Vector3? SpotOnGround(IWalkability walk, Func<BuildSite, Vector2, float?>? edge, BuildSite site, float heightLimit, float reach,
        Vector3 from, Func<Vector3, bool>? inRoom) =>
        NearestOnFloor(walk, edge, site, null, heightLimit, reach, from, inRoom);

    /// <summary>
    /// The height of the surface at X/Z nearest the terrain: the ground under a wall's walkable top, or that top where the wall stands
    /// on the ground.
    /// </summary>
    static float GroundAt(IWalkability walk, float x, float z) => walk.GroundHeight(x, z, walk.TerrainHeight(x, z));

    /// <summary>
    /// <see cref="WorkSpot"/>'s ring search: the point on its rings nearest <paramref name="from"/> that lies on the floor (the ground at each point
    /// when <paramref name="floorY"/> is null), within the reach and in the room (<paramref name="inRoom"/>, any when null); null when none does.
    /// </summary>
    static Vector3? NearestOnFloor(IWalkability walk, Func<BuildSite, Vector2, float?>? edge, BuildSite site, float? floorY, float heightLimit,
        float reach, Vector3 from, Func<Vector3, bool>? inRoom)
    {
        var at = site.Position;
        Vector3? best = null;
        float bestDistance = float.MaxValue;
        for (float r = SpotStep; r <= reach + SpotMargin; r += SpotStep)
        {
            for (int k = 0; k < SpotDirections; k++)
            {
                float angle = k * 2 * MathF.PI / SpotDirections;
                float x = at.X + r * StrictMathF.Cos(angle), z = at.Z + r * StrictMathF.Sin(angle);
                float y;
                if (floorY is { } floor ? !OnFloor(walk, x, z, floor, heightLimit, out y) : !OnGround(walk, x, z, heightLimit, out y)) continue;

                var spot = new Vector3(x, y, z);
                if (Gap(edge, site, spot) >= reach) continue;
                if (inRoom?.Invoke(spot) == false) continue;

                float d = Vector3.DistanceSquared(spot, from);
                if (d >= bestDistance) continue;
                best = spot;
                bestDistance = d;
            }
        }

        return best;
    }

    /// <summary>
    /// Whether a worker can stand at X/Z on the surface itself (not grazing the edge of a hole beside it) within <paramref name="heightLimit"/> of
    /// the floor at <paramref name="floorY"/>; <paramref name="y"/> is that surface's height.
    /// </summary>
    internal static bool OnFloor(IWalkability walk, float x, float z, float floorY, float heightLimit, out float y)
    {
        y = walk.GroundHeight(x, z, floorY);
        return walk.IsOnSurface(x, z, floorY) && MathF.Abs(y - floorY) < heightLimit;
    }

    /// <summary>
    /// Whether a worker can stand at X/Z on the ground there (<see cref="GroundAt"/>, <paramref name="y"/>), itself within
    /// <paramref name="heightLimit"/> of the terrain: a wall's foot can carry a surface some way over it (17 at a Defensive Wall V's, #4352).
    /// </summary>
    internal static bool OnGround(IWalkability walk, float x, float z, float heightLimit, out float y)
    {
        y = GroundAt(walk, x, z);
        return walk.IsOnSurface(x, z, y) && MathF.Abs(y - walk.TerrainHeight(x, z)) < heightLimit;
    }

    #endregion
}
