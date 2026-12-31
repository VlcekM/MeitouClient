using System.Numerics;
using Meitou.Simulation;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// What a search knows beyond the map and its walker, carried by <see cref="NavAgent.Guide"/>: places to keep out of, and what earlier searches of
/// the trip found out. The base knows nothing, which is the ordinary search. Used on the path threads.
/// </summary>
abstract class RouteGuide
{
    /// <summary>
    /// How far (units) along a road the route is planned on the navmesh at once.
    /// </summary>
    public virtual float RoadStretch => NavmeshWalkability.RoadHandover;

    /// <summary>
    /// Whether the search may go into <paramref name="to"/> by the portal between <paramref name="left"/> and <paramref name="right"/>.
    /// </summary>
    public virtual bool Allows(NavQuery query, NavRef to, Vector3 left, Vector3 right) => true;

    /// <summary>
    /// Told of each walk toward <paramref name="to"/>, right after its search (whose ground <see cref="NavQuery"/> still holds).
    /// </summary>
    public virtual void Walked(NavmeshWalkability nav, NavWorld world, Vector3 to, PathResult path)
    {
    }

    /// <summary>
    /// Told that the way along a road goes far round, so the road is shut there. Whether to leave it; false: the way goes on along it.
    /// </summary>
    public virtual bool LeavesRoad() => false;

    /// <summary>
    /// The route over the terrain grid (<see cref="CoarseRoute"/>), round the cells <paramref name="shut"/> tells.
    /// </summary>
    public virtual List<Vector3> Rough(NavmeshWalkability nav, Vector3 from, Vector3 to, WaterCost water, Func<Vector3, bool>? shut) =>
        nav.Coarse.Find(from, to, water, shut);
}
