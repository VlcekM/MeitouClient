using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Navigation;

namespace Meitou.Tests.Navigation;

/// <summary>
/// Serialises the install-backed zone navmesh test classes so they do not compete over all CPU cores and peak memory at once while building zones,
/// and releases the cached zone meshes once the collection finishes.
/// </summary>
[CollectionDefinition(Name)]
public sealed class InstallNavmeshCollection : ICollectionFixture<InstallNavmeshFixture>
{
    /// <summary>
    /// Collection name shared by the install-backed zone navmesh test classes.
    /// </summary>
    public const string Name = "InstallNavmesh";
}

/// <summary>
/// Releases the shared zone navmesh cache once <see cref="InstallNavmeshCollection"/> finishes so built meshes do not stay pinned for the rest of
/// the test run.
/// </summary>
public sealed class InstallNavmeshFixture : IDisposable
{
    /// <summary>
    /// Drops cached zone meshes and collision data.
    /// </summary>
    public void Dispose() => InstallNavmesh.Clear();
}

/// <summary>
/// One zone's navmesh built with default settings and interiors, shared read-only across the install-backed navigation tests.
/// </summary>
sealed record BuiltZoneNav(
    ZoneNavMesh Full,
    IReadOnlyList<InteriorMesh> Inner,
    Vector2 ZoneMin,
    Vector2 ZoneMax)
{
    /// <summary>
    /// <see cref="Alone"/>, resolved on first use.
    /// </summary>
    ZoneNavMesh? _alone;

    /// <summary>
    /// The zone with its kept set resolved as the game publishes a zone loaded alone.
    /// </summary>
    public ZoneNavMesh Alone => _alone ??= ZoneKeptClosure.ResolveAlone(Full, InstallNavmesh.Settings);
}

/// <summary>
/// Shared collision cache, build settings and per-zone navmesh cache for the install-backed navigation tests so zones read by multiple test classes
/// (Squin, The Hub, Sho-Battai, Heft, Stack, Black Scratch, World's End, Snailhouse lagoon) are built once per test run instead of once per class.
/// Nothing returned here may be mutated by a test.
/// </summary>
static class InstallNavmesh
{
    /// <summary>
    /// Guards <see cref="Cache"/> and <see cref="s_collisions"/>, and serialises zone builds.
    /// </summary>
    static readonly Lock Gate = new();

    /// <summary>
    /// The built zones of <see cref="SharedZones"/>.
    /// </summary>
    static readonly Dictionary<ZoneCoordinate, BuiltZoneNav> Cache = [];

    /// <summary>
    /// Zones read by more than one test class in <see cref="InstallNavmeshCollection"/>; one-off zones are built on demand and left to the GC.
    /// </summary>
    static readonly HashSet<ZoneCoordinate> SharedZones =
    [
        new(18, 35), new(19, 29), new(20, 32), new(26, 13),
        new(43, 11), new(47, 16), new(48, 45), new(50, 33),
    ];

    /// <summary>
    /// The install's collision cache, made on first use.
    /// </summary>
    static CollisionCache? s_collisions;

    /// <summary>
    /// Default navmesh build settings with a bounded worker count so tile and interior builds do not oversubscribe the machine alongside other xUnit
    /// collections.
    /// </summary>
    public static NavBuildSettings Settings { get; } = new()
    {
        Threads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4),
    };

    /// <summary>
    /// Shared read-only collision cache for the install.
    /// </summary>
    public static CollisionCache Collisions
    {
        get
        {
            lock (Gate) return s_collisions ??= new CollisionCache(InstallData.Install!);
        }
    }

    /// <summary>
    /// Opens a gatherer against the install's shared load order, interior level data and collision cache.
    /// </summary>
    public static ZoneGeometryGatherer Gatherer() =>
        new(InstallData.Install!, InstallData.FullLoadOrder!, InstallData.LevelsWithInteriors!, Collisions);

    /// <summary>
    /// Returns the full navmesh (with interiors) for <paramref name="zone"/>, caching zones shared by multiple test classes.
    /// </summary>
    public static BuiltZoneNav Zone(ZoneCoordinate zone)
    {
        lock (Gate)
        {
            if (Cache.TryGetValue(zone, out var cached)) return cached;

            using var gatherer = Gatherer();
            var g = gatherer.Gather(zone);
            var full = NavMeshPipeline.BuildZone(gatherer, g, Settings, out _, out var inner, interiors: true);
            var built = new BuiltZoneNav(full, inner, g.ZoneMin, g.ZoneMax);

            if (SharedZones.Contains(zone)) Cache[zone] = built;

            return built;
        }
    }

    /// <summary>
    /// Clears cached zone meshes and collision shapes once the navmesh collection finishes.
    /// </summary>
    public static void Clear()
    {
        lock (Gate)
        {
            Cache.Clear();
            s_collisions = null;
        }
    }
}
