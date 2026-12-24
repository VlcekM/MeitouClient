using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Perception;

namespace Meitou.Simulation.Population;

/// <summary>
/// The buildings a town's camp may be placed over: those whose collision can reach a spot round the town's homes, listed once for all the placement
/// rays of the camp instead of looked for in the whole world at each ray.
/// </summary>
sealed class CampGround
{
    /// <summary>
    /// How far from its placement a building's collision can reach (2003 in the base game, Large Dock Wreck02; docs/formats/camera.md): buildings
    /// placed further from a spot cannot lie over it.
    /// </summary>
    const float RayReach = 2100;

    /// <summary>
    /// How far from a home its nest's pieces are expected at most: a spot further out looks through every building (<see cref="Covers"/>).
    /// </summary>
    const float ScatterReach = 1000;

    /// <summary>
    /// The town's position (X/Z).
    /// </summary>
    readonly Vector2 _centre;

    /// <summary>
    /// How far from <see cref="_centre"/> the lists answer for.
    /// </summary>
    readonly float _reach;

    /// <summary>
    /// Lists the buildings round <paramref name="site"/>.
    /// </summary>
    public CampGround(World world, PopulationData data, TownSite site)
    {
        _centre = Flat(site.Position);
        _reach = ScatterReach;
        foreach (var b in site.Buildings) _reach = MathF.Max(_reach, Vector2.Distance(Flat(b.Position), _centre) + ScatterReach);

        float listed = _reach + RayReach;
        TownBuildings = [.. AllOf(data).Where(b => Vector2.Distance(Flat(b.Position), _centre) <= listed)];
        Sites = [.. world.Buildings.All.Where(s => Vector2.Distance(Flat(s.Position), _centre) <= listed)];
    }

    /// <summary>
    /// The placed towns' buildings near the town, in the towns' order.
    /// </summary>
    public List<TownBuilding> TownBuildings { get; }

    /// <summary>
    /// The players' buildings near the town, in the registry's order.
    /// </summary>
    public List<BuildSite> Sites { get; }

    /// <summary>
    /// Every placed town's buildings, in the towns' order.
    /// </summary>
    public static IEnumerable<TownBuilding> AllOf(PopulationData data) => data.Sites.SelectMany(s => s.Buildings);

    /// <summary>
    /// Whether the lists hold every building that may lie over <paramref name="spot"/>.
    /// </summary>
    public bool Covers(Vector2 spot) => Vector2.Distance(spot, _centre) <= _reach;

    /// <summary>
    /// Whether a building placed at <paramref name="position"/> may lie over <paramref name="spot"/> (within <see cref="RayReach"/>, X/Z).
    /// </summary>
    public static bool Near(Vector3 position, Vector2 spot) => Vector2.DistanceSquared(Flat(position), spot) < RayReach * RayReach;

    /// <summary>
    /// What reads the shapes of the listed buildings, as they stand now, into the cache of <paramref name="sight"/>: hundreds of them take a few
    /// hundred milliseconds the first time, so the build thread runs it before the town's camp is placed on the tick's. The world is read here, not
    /// by the returned action.
    /// </summary>
    public Action ShapeReader(World world, ISightSource sight)
    {
        var towns = TownBuildings.Select(b => (Building: b, Destroyed: world.Fixtures.IsDestroyed(b))).ToList();
        var sites = Sites.Where(s => s.LevelPlacement is null).Select(s => (s.Record, s.Id, s.Position, s.Rotation, s.Destroyed)).ToList();

        return () =>
        {
            foreach (var (building, destroyed) in towns) sight.TopAt(building, destroyed, _centre);
            foreach (var s in sites) sight.TopAt(s.Record, s.Id, s.Position, s.Rotation, s.Destroyed, _centre);
        };
    }

    /// <summary>
    /// A position's X/Z.
    /// </summary>
    static Vector2 Flat(Vector3 at) => new(at.X, at.Z);
}
