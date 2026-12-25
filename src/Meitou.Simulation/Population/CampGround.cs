using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Perception;

namespace Meitou.Simulation.Population;

/// <summary>
/// What a town's camp may be placed over: the buildings and the other camps' pieces whose collision can reach a spot round the town's homes, listed
/// once for all the placement rays of the camp instead of looked for in the whole world at each ray.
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
    /// A listed building and the X/Z box its collision lies in.
    /// </summary>
    readonly record struct Boxed<T>(T Building, Vector2 Min, Vector2 Max)
    {
        /// <summary>
        /// <paramref name="building"/> with its <paramref name="box"/>, everywhere when it is not known.
        /// </summary>
        public static Boxed<T> Of(T building, (Vector2 Min, Vector2 Max)? box) => box is { } b
            ? new(building, b.Min, b.Max)
            : new(building, new Vector2(float.MinValue), new Vector2(float.MaxValue));

        /// <summary>
        /// Whether the building may lie over <paramref name="spot"/>.
        /// </summary>
        public bool Over(Vector2 spot) => spot.X >= Min.X && spot.Y >= Min.Y && spot.X <= Max.X && spot.Y <= Max.Y;
    }

    /// <summary>
    /// The town's position (X/Z).
    /// </summary>
    readonly Vector2 _centre;

    /// <summary>
    /// How far from <see cref="_centre"/> the lists answer for.
    /// </summary>
    readonly float _reach;

    /// <summary>
    /// <see cref="TownBuildings"/> with their boxes (null: not asked for yet).
    /// </summary>
    List<Boxed<TownBuilding>>? _townBoxes;

    /// <summary>
    /// <see cref="Sites"/> with their boxes (null: not asked for yet).
    /// </summary>
    List<Boxed<BuildSite>>? _siteBoxes;

    /// <summary>
    /// Lists the buildings and pieces round <paramref name="site"/>.
    /// </summary>
    public CampGround(World world, PopulationData data, TownSite site)
    {
        _centre = Flat(site.Position);
        _reach = ScatterReach;
        foreach (var b in site.Buildings) _reach = MathF.Max(_reach, Vector2.Distance(Flat(b.Position), _centre) + ScatterReach);

        float listed = _reach + RayReach;
        TownBuildings = [.. AllOf(data).Where(b => Vector2.Distance(Flat(b.Position), _centre) <= listed)];
        Sites = [.. world.Buildings.All.Where(s => Vector2.Distance(Flat(s.Position), _centre) <= listed)];
        AllPieces = [.. world.NestBuildings.PiecesBesides(NestBuildings.TownCamp(site.Index))];
        Pieces = [.. AllPieces.Where(p => Vector2.Distance(Flat(p.Position), _centre) <= listed)];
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
    /// The pieces standing in the other camps, everywhere.
    /// </summary>
    public List<NestPiece> AllPieces { get; }

    /// <summary>
    /// Those of <see cref="AllPieces"/> near the town.
    /// </summary>
    public List<NestPiece> Pieces { get; }

    /// <summary>
    /// Those of <see cref="TownBuildings"/> that may lie over <paramref name="spot"/>.
    /// </summary>
    public IEnumerable<TownBuilding> TownUnder(World world, ISightSource sight, Vector2 spot)
    {
        _townBoxes ??= [.. TownBuildings.Select(b => Boxed<TownBuilding>.Of(b, sight.TopBox(b, world.Fixtures.IsDestroyed(b))))];
        foreach (var b in _townBoxes)
            if (b.Over(spot)) yield return b.Building;
    }

    /// <summary>
    /// Those of <see cref="Sites"/> that may lie over <paramref name="spot"/>.
    /// </summary>
    public IEnumerable<BuildSite> SitesUnder(ISightSource sight, Vector2 spot)
    {
        _siteBoxes ??= [.. Sites.Select(s => Boxed<BuildSite>.Of(s, sight.TopBox(s.Record, s.Id, s.Position, s.Rotation, s.Destroyed)))];
        foreach (var s in _siteBoxes)
            if (s.Over(spot)) yield return s.Building;
    }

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
