using System.Numerics;
using Meitou.Simulation;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The simulation's <see cref="IWalkability"/> over the navmesh (<see cref="NavSystem"/>): the only place the simulation knows the navigation types,
/// so the navmesh track can change its side without touching the simulation. Paths take the character's footprint radius (RACE <c>pathfind footprint
/// radius</c>); where a zone is not loaded yet the navmesh answers with its open-ground stand-in (<see cref="NavmeshWalkability"/>). Safe from any
/// thread. It is also the world's door gate: locked buildings close their doors in the navmesh's door table.
/// </summary>
sealed class NavAdapter(NavmeshWalkability nav) : IAgentWalkability, Locks.IDoorGate
{
    /// <summary>
    /// The navmesh walkability this adapts (read by <see cref="NavNear"/>).
    /// </summary>
    internal NavmeshWalkability Navmesh => nav;

    /// <summary>
    /// A building whose doors are all locked is closed for every path (docs/simulation.md "Cages, beds and locks").
    /// </summary>
    public void SetDoorsBlocked(string buildingInstance, bool blocked) => nav.Doors.Set(buildingInstance, blocked);

    /// <inheritdoc/>
    public void ResetDoors() => nav.Doors.Clear();

    /// <inheritdoc/>
    public Locks.DoorSpot? DoorSpotOf(string buildingRecordId, int doorIndex) => nav.DoorGeometry?.Spot(buildingRecordId, doorIndex);

    /// <inheritdoc/>
    public void TickStarts(long tick, float tickSeconds) => nav.TickStarts(tick, tickSeconds);

    /// <inheritdoc/>
    public float GroundHeight(float x, float z) => nav.GroundHeight(x, z);

    /// <inheritdoc/>
    public bool IsWalkable(float x, float z) => nav.IsWalkable(x, z);

    /// <inheritdoc/>
    public float TerrainHeight(float x, float z) => nav.TerrainHeight(x, z);

    /// <inheritdoc/>
    public float BuildingGround(float x, float z) => nav.BuildingGround(x, z);

    /// <inheritdoc/>
    public float WaterBed(float x, float z, float y) => nav.WaterBed(x, z, y);

    /// <inheritdoc/>
    public float GroundHeight(float x, float z, float nearY) => nav.GroundHeight(x, z, nearY);

    /// <inheritdoc/>
    public bool IsWalkable(float x, float z, float nearY) => nav.IsWalkable(x, z, nearY);

    /// <inheritdoc/>
    public bool IsOnSurface(float x, float z, float nearY) => nav.IsOnSurface(x, z, nearY);

    /// <inheritdoc/>
    public Vector3 SurfacePoint(Vector3 at, float inset) => nav.SurfacePoint(at, inset);

    /// <inheritdoc/>
    public bool TryStand(float x, float z, float nearY, out float y) => nav.TryStand(x, z, nearY, out y);

    /// <inheritdoc/>
    public bool AwaitsMesh(float x, float z) => nav.AwaitsMesh(x, z);

    /// <inheritdoc/>
    public float? SeatHeight(float x, float z, float y) => nav.SeatHeight(x, z, y);

    /// <inheritdoc/>
    public Vector2 Slide(Vector3 from, Vector2 step, float radius) => nav.Slide(from, step, radius);

    /// <inheritdoc/>
    public bool LineOfSight(Vector3 from, Vector3 to) => nav.LineOfSight(from, to);

    /// <inheritdoc/>
    public bool LineOfSight(Vector3 from, Vector3 to, float beside) => nav.LineOfSight(from, to, beside);

    /// <inheritdoc/>
    public string? InteriorNear(Vector3 at, float reach) => nav.InteriorNear(at, reach);

    /// <inheritdoc/>
    public Vector3? FloorNear(float x, float z, float y, float slack) => nav.FloorNear(x, z, y, slack);

    /// <inheritdoc/>
    public IReadOnlyList<SurfaceFace>? SurfaceFaces(Vector3 centre, float reach) => NavSurfaceFaces.Of(nav.World, centre, reach);

    /// <summary>
    /// A path for the default human agent (the navmesh's own default).
    /// </summary>
    public PathResult FindPath(Vector3 from, Vector3 to) => nav.FindPath(from, to);

    /// <summary>
    /// A path for an agent of the footprint radius; a walker wider than <see cref="NavAgent.SqueezeRadius"/> that finds no way to the goal is asked
    /// again at that radius (<see cref="AsksNarrower"/>, engine choice).
    /// </summary>
    public PathResult FindPath(Vector3 from, Vector3 to, float footprintRadius, WaterCost water, float roadPreference = 0)
    {
        var agent = AgentFor(footprintRadius, water, roadPreference);
        var path = nav.FindPath(from, to, agent);
        if (!AsksNarrower(path, agent)) return path;

        return WayOn(path, nav.FindPath(from, to, agent with { Radius = NavAgent.SqueezeRadius }));
    }

    /// <summary>
    /// Whether <paramref name="path"/>, found for <paramref name="agent"/>'s own radius, leaves it to be asked again at
    /// <see cref="NavAgent.SqueezeRadius"/>: no path, or one that ends at the nearest point its loaded ground reaches
    /// (<see cref="PathResult.IsDeadEnd"/>).
    /// </summary>
    static bool AsksNarrower(PathResult path, NavAgent agent) =>
        agent.Radius > NavAgent.SqueezeRadius && (!path.Found || path.IsDeadEnd);

    /// <summary>
    /// The answer for a wide walker asked twice: <paramref name="narrow"/>'s where it leads on to the goal or <paramref name="own"/> has none. Where
    /// both end short of the goal it is <paramref name="own"/>'s, from every place the same: the nearest points of the two radii differ, and a
    /// walker given now the one and now the other went to and fro between them.
    /// </summary>
    static PathResult WayOn(PathResult own, PathResult narrow) => own.Found && (!narrow.Found || narrow.IsDeadEnd) ? own : narrow;

    /// <summary>
    /// Continues a committed road route on the navmesh behind <paramref name="walk"/> from <paramref name="startIndex"/>, retrying at
    /// <see cref="NavAgent.SqueezeRadius"/> when a wider walker finds none (as <see cref="FindPath(Vector3, Vector3, float, WaterCost, float)"/>
    /// does) and returning null when <paramref name="walk"/> has no navmesh.
    /// </summary>
    internal static PathResult? ContinueRoad(IWalkability walk, Vector3 from, Vector3 to, RoadWaypoint[] waypoints, int startIndex,
        RoadExitProof exitChecked, float footprintRadius, WaterCost water, float roadPreference)
    {
        if (NavmeshWalkability.Of(walk) is not { } nav) return null;

        var agent = AgentFor(footprintRadius, water, roadPreference);
        var path = nav.ContinueRoad(from, to, waypoints, startIndex, exitChecked, agent);
        if (!AsksNarrower(path, agent)) return path;

        return WayOn(path, nav.ContinueRoad(from, to, waypoints, startIndex, exitChecked, agent with { Radius = NavAgent.SqueezeRadius }));
    }

    /// <summary>
    /// Runs <see cref="NavmeshWalkability.FindPath(Vector3, Vector3, NavAgent, List{ValueTuple{Vector2, float}}?)"/> using a road route already found
    /// during <see cref="ClientCorridor.Validate"/> so the road network is searched only once, retrying at <see cref="NavAgent.SqueezeRadius"/> on
    /// failure for wider walkers.
    /// </summary>
    internal static PathResult? FindPathWithRoad(IWalkability walk, Vector3 from, Vector3 to, float footprintRadius, WaterCost water,
        float roadPreference, List<(Vector2 Point, float Width)> roadVia)
    {
        if (NavmeshWalkability.Of(walk) is not { } nav) return null;

        var agent = AgentFor(footprintRadius, water, roadPreference);
        var path = nav.FindPath(from, to, agent, roadVia);
        if (!AsksNarrower(path, agent)) return path;

        return WayOn(path, nav.FindPath(from, to, agent with { Radius = NavAgent.SqueezeRadius }));
    }

    /// <summary>
    /// The same footprint and costs for an ordinary path query and for checking a proposed corridor.
    /// </summary>
    internal static NavAgent AgentFor(float radius, WaterCost water, float roadPreference) => new()
    {
        Radius = radius > 0 ? radius : NavAgent.Human.Radius,
        Water = water.IsSet ? water : NavAgent.Human.Water,
        RoadPreference = roadPreference,
    };
}
