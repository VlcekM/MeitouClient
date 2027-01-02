using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation.Construction;

/// <summary>
/// The two surface queries at fixed work markers. A change to the supporting mesh invalidates a marker even if the worker has not moved.
/// </summary>
static class WorkSurfaces
{
    /// <summary>
    /// A floor at an exact point and reference height. Keep only a stamp so a worker cannot pin an unloaded mesh.
    /// </summary>
    readonly record struct Entry(Vector3 Point, long Stamp, float Height, bool OnSurface);

    /// <summary>
    /// Direct mapped, bounded to 64 KiB per querying thread. A collision replaces one answer.
    /// </summary>
    const int Capacity = 2048;

    /// <summary>
    /// Parallel decisions and the serial operator pass have independent scratch. Mesh stamps are unique across worlds.
    /// </summary>
    [ThreadStatic]
    static Entry[]? s_entries;

    /// <summary>
    /// The height includes edges, but a worker needs a reachable layer directly under the point too. Such a layer also satisfies the
    /// edge-inclusive search, so the latter cannot need its neighbouring-zone fallback. A miss can still return a height from a neighbour.
    /// </summary>
    internal static bool At(IWalkability walk, float x, float z, float floor, out float y)
    {
        if (NavmeshWalkability.Of(walk) is not { } nav) return Read(walk, x, z, floor, out y);

        var world = nav.World;
        long mesh = world.StampOf(WorldLayout.ZoneOf(x, z), meshOnly: true);
        if (mesh == 0) return Read(walk, x, z, floor, out y);

        var entries = s_entries ??= new Entry[Capacity];
        var point = new Vector3(x, floor, z);
        ref var entry = ref entries[point.GetHashCode() & (Capacity - 1)];
        if (entry.Point == point && entry.Stamp == (entry.OnSurface ? mesh : world.Stamp))
        {
            y = entry.Height;
            return entry.OnSurface;
        }

        bool onSurface = Read(walk, x, z, floor, out y);

        // The fallback terrain provider can change independently. Do not retain a result across a concurrent mesh publication either.
        if (ReferenceEquals(world, nav.World) && world.TryTerrain(x, z, out _))
            entry = new Entry(point, onSurface ? mesh : world.Stamp, y, onSurface);

        return onSurface;
    }

    /// <summary>
    /// Read both answers in the original order, including for custom walkability providers.
    /// </summary>
    static bool Read(IWalkability walk, float x, float z, float floor, out float y)
    {
        y = walk.GroundHeight(x, z, floor);
        return walk.IsOnSurface(x, z, floor);
    }
}
