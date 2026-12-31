using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Movement.GroupTravel;

/// <summary>
/// The members of one move order who share a route, and how far along it they are. Read and changed on the serial steps of a tick only.
/// </summary>
sealed class RouteGroup(Vector3 goal, List<RouteGroup> squad, WayMemory memory)
{
    /// <summary>
    /// Something went wrong in its work: its members travel by themselves (<see cref="GroupRoutes.GiveUp"/>).
    /// </summary>
    public bool GivenUp;

    /// <summary>
    /// The key of the running pace its members share when they come from a save, which keeps none; -1: their order's.
    /// </summary>
    public int RestoredPace = -1;

    #region Members

    /// <summary>
    /// The goal of the first member; the others' lie near it.
    /// </summary>
    public readonly Vector3 Goal = goal;

    /// <summary>
    /// Everyone who set off with the group, those no longer on the trip included.
    /// </summary>
    public readonly List<RouteMember> Members = [];

    /// <summary>
    /// The size of the largest active member, found together with <see cref="Front"/>.
    /// </summary>
    public float Largest;

    /// <summary>
    /// The buildings that keep the group's animals out, for these doors and these kinds of animals.
    /// </summary>
    public (ILookup<string, Locks.Fixture> Doors, bool Common, bool Cavernous, IReadOnlySet<string> Buildings)? Barred;

    /// <summary>
    /// Every group of the same move order.
    /// </summary>
    public readonly List<RouteGroup> Squad = squad;

    /// <summary>
    /// The member of this character; null: it is not in the group.
    /// </summary>
    public RouteMember? Of(CharacterId id) => Members.Find(m => m.Id == id);

    #endregion

    #region Route

    /// <summary>
    /// The shared route; null until the first search has answered.
    /// </summary>
    public SharedWay? Way;

    /// <summary>
    /// Counts every change of <see cref="Way"/>, a new stretch of the same route too.
    /// </summary>
    public int Version;

    /// <summary>
    /// Counts the routes: a new stretch of the same one is no new one.
    /// </summary>
    public int Route;

    /// <summary>
    /// Who searched the route last.
    /// </summary>
    public RouteMember? Leader;

    /// <summary>
    /// The leader's request under way; 0: none.
    /// </summary>
    public long LeadRequest;

    /// <summary>
    /// Whether the way being looked for only goes on from the present one, not a new route.
    /// </summary>
    public bool Extends;

    /// <summary>
    /// Until this tick no blocked member turns the whole group again.
    /// </summary>
    public long RerouteTick;

    /// <summary>
    /// The leader's road, for another leader to go on along.
    /// </summary>
    public RoadWaypoint[]? Road;

    /// <summary>
    /// The stretch of <see cref="Road"/> the leader was on.
    /// </summary>
    public int RoadIndex;

    #endregion

    #region What the route has to suit

    /// <summary>
    /// The spots found that stop a member though the map has a way there.
    /// </summary>
    public readonly List<Snag> Snags = [];

    /// <summary>
    /// The dead ends known on this trip.
    /// </summary>
    public readonly WayMemory Memory = memory;

    /// <summary>
    /// The water costs the route was planned with.
    /// </summary>
    public WaterCost Water;

    /// <summary>
    /// When the water costs are looked at next.
    /// </summary>
    public long WaterTick;

    #endregion

    #region The check ahead

    /// <summary>
    /// The member in front, for the rest of the group's step of this tick; null: not worked out.
    /// </summary>
    public (RouteMember? Member, long Tick)? Front;

    /// <summary>
    /// The map the snags were looked up on last, held weakly so replaced snapshots are not kept alive.
    /// </summary>
    public WeakReference<NavWorld>? SnagsWorld;

    /// <summary>
    /// The spot on the way last looked at from near by (<see cref="BlockedWay"/>); null: none.
    /// </summary>
    public Vector3? SnagNear;

    /// <summary>
    /// The front's path the ghosts walk; null: none yet.
    /// </summary>
    public Vector3[]? Checked;

    /// <summary>
    /// How far along each point of <see cref="Checked"/> is.
    /// </summary>
    public float[] CheckLengths = [];

    /// <summary>
    /// The point of <see cref="Checked"/> the front walked to last tick.
    /// </summary>
    public int CheckFront;

    /// <summary>
    /// The size the way is tested for: the largest member's.
    /// </summary>
    public float CheckRadius;

    /// <summary>
    /// The farthest first, then the others back to the front.
    /// </summary>
    public readonly List<Ghost> Ghosts = [];

    /// <summary>
    /// This tick's check; null: none.
    /// </summary>
    public RouteCheck.Check? Look;

    /// <summary>
    /// The spot the farthest ghost ran into this tick; null: none.
    /// </summary>
    public Vector3? Spot;

    /// <summary>
    /// The second look at the way the farthest ghost has passed, after something on it changed; null: none under way.
    /// </summary>
    public Ghost? Retest;

    /// <summary>
    /// Start of the stretch of the way to look at again, in units along it.
    /// </summary>
    public float LookAgainFrom;

    /// <summary>
    /// End of the stretch of the way to look at again, in units along it; equal to <see cref="LookAgainFrom"/> when none.
    /// </summary>
    public float LookAgainTo;

    /// <summary>
    /// The maps (held weakly) and closed doors of the zones along the tested way.
    /// </summary>
    public Dictionary<ZoneCoordinate, (WeakReference<ZoneNavMesh>? Mesh, bool[]? Shut, float From, float To)> Tested = [];

    /// <summary>
    /// The world snapshot <see cref="Tested"/> was last compared against, held weakly.
    /// </summary>
    public WeakReference<NavWorld>? TestedWorld;

    /// <summary>
    /// The door version <see cref="Tested"/> was last compared against.
    /// </summary>
    public int TestedDoors;

    /// <summary>
    /// The farthest ghost's zone when <see cref="Tested"/> was last compared.
    /// </summary>
    public ZoneCoordinate TestedZone;

    /// <summary>
    /// Whether the front member is not on the group's new route yet; the ghosts then start again from it on every new path.
    /// </summary>
    public bool NewRoute;

    /// <summary>
    /// Until this tick the next stretch is not asked for again because a ghost waits for it.
    /// </summary>
    public long ExtendTick;

    #endregion

    #region The shortcut

    /// <summary>
    /// The search for a shorter way to a later part of the route (<see cref="Shortcut"/>); null: none is under way.
    /// </summary>
    public ShortcutPlan? Cut;

    /// <summary>
    /// The tick <see cref="Cut"/> was submitted.
    /// </summary>
    public long CutTick;

    /// <summary>
    /// Where the front was at the last shortcut search.
    /// </summary>
    public Vector3 CutAt;

    /// <summary>
    /// How far the front walks on before the next shortcut search.
    /// </summary>
    public float CutWait;

    #endregion

    /// <summary>
    /// This tick's order along the route for the pace (<see cref="GroupPace"/>), last first.
    /// </summary>
    public readonly List<(float Along, int Slot, float Top, RouteMember Member)> Line = [];
}

/// <summary>
/// One character's part in a <see cref="RouteGroup"/>.
/// </summary>
sealed class RouteMember(CharacterId id, OrderEntry order, Vector3 start)
{
    #region Who

    /// <summary>
    /// The character.
    /// </summary>
    public readonly CharacterId Id = id;

    /// <summary>
    /// The move order it is on; once another is in front, it has left the trip.
    /// </summary>
    public readonly OrderEntry Order = order;

    /// <summary>
    /// Where it stood when it set off.
    /// </summary>
    public readonly Vector3 Start = start;

    /// <summary>
    /// Its top speed when it was last on land.
    /// </summary>
    public float LandSpeed;

    #endregion

    #region Its request

    /// <summary>
    /// The work of its request under way; null: none.
    /// </summary>
    public RoutePlan? Plan;

    /// <summary>
    /// That request's id.
    /// </summary>
    public long Request;

    /// <summary>
    /// The version of the shared route asked for, and the one it is on (<see cref="RouteGroup.Version"/>).
    /// </summary>
    public int Asked, Version;

    #endregion

    #region Off the shared route

    /// <summary>
    /// Nothing leads it to the goal: it goes as near as it can and is no longer counted in the group.
    /// </summary>
    public bool Alone;

    /// <summary>
    /// On a way of its own for now, though still of the group: it goes back onto the shared route as soon as it can.
    /// </summary>
    public bool Astray;

    /// <summary>
    /// When it tries again to get back onto the shared route.
    /// </summary>
    public long RejoinTick;

    /// <summary>
    /// When it looks whether anything has changed that makes an earlier try worthwhile.
    /// </summary>
    public long LookTick;

    /// <summary>
    /// When it got back last.
    /// </summary>
    public long BackTick = long.MinValue / 2;

    /// <summary>
    /// Tries that failed in a row.
    /// </summary>
    public int Failed;

    /// <summary>
    /// How many searches in a row found no way at all, and the tick up to which it does not ask again (<see cref="RouteRequests.NoWay"/>).
    /// </summary>
    public int NoWays;
    public long NoWayUntil;

    /// <summary>
    /// How many times it was still held up off the navmesh past the ordinary tries: each asks for another place on the route to climb down to.
    /// </summary>
    public int Climbs;

    /// <summary>
    /// Where the last one failed, what was there, and the route it was for.
    /// </summary>
    public (Vector3 At, Surroundings Then, int Route) FailedAt;

    /// <summary>
    /// Whether the route led through a spot that stopped it when the last try failed.
    /// </summary>
    public bool Kept;

    /// <summary>
    /// Spots that stopped it, with what was there then: it takes no way through one until something there changes.
    /// </summary>
    public readonly List<(Vector3 At, Surroundings Then)> Stops = [];

    #endregion

    /// <summary>
    /// The map and doors <see cref="Stops"/> and <see cref="FailedAt"/> were compared with last; the map held weakly, since it may be long gone
    /// before the member looks again.
    /// </summary>
    public (WeakReference<NavWorld>? World, int Doors) StopsSeen, FailedSeen;

    #region Pace

    /// <summary>
    /// How far along the shared route of <see cref="AlongVersion"/> it was last tick.
    /// </summary>
    public float Along;

    /// <summary>
    /// The version of the route <see cref="Along"/> was measured on.
    /// </summary>
    public int AlongVersion = -1;

    /// <summary>
    /// Whether it keeps to the slowest member's speed; else it lets the one behind it catch up.
    /// </summary>
    public bool Together;

    #endregion
}

/// <summary>
/// What a way may depend on at a place: the zone's map and the closed doors near.
/// </summary>
readonly record struct Surroundings(ZoneNavMesh? Mesh, int Doors)
{
    /// <summary>
    /// How near a closed door has to be to count.
    /// </summary>
    const float Near = 150;

    /// <summary>
    /// What is at <paramref name="at"/> now; the default when no map is loaded there.
    /// </summary>
    public static Surroundings Of(NavmeshWalkability nav, Vector3 at)
    {
        var world = nav.World;
        if (!world.TryFindPolygon(at, 100, out var face, out _)) return default;

        var mesh = world.Mesh(face.Zone);
        if (mesh.DoorOf is not { } of || mesh.DoorIds is not { } ids) return new(mesh, 0);

        int doors = 0;
        for (int d = 0; d < ids.Length; d++)
            if (nav.Doors.IsClosed(ids[d]) && IsNear(d)) doors = HashCode.Combine(doors, d + 1);

        return new(mesh, doors);

        bool IsNear(int door)
        {
            for (int p = 0; p < of.Length; p++)
                if (of[p] == door && mesh.DistanceXz(p, at.X, at.Z) < Near) return true;

            return false;
        }
    }
}
