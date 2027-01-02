using System.Diagnostics;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// First request to queue a zone. Later callers waiting on the same task do not change its source.
/// </summary>
internal enum NavDemand
{
    /// <summary>
    /// Direct requests, including scene loads, pre-bakes and reloads after background cache refreshes.
    /// </summary>
    Direct,
    /// <summary>
    /// Active population.
    /// </summary>
    Active,
    /// <summary>
    /// Nest layout.
    /// </summary>
    Layout,
    /// <summary>
    /// Long routes and group path searches.
    /// </summary>
    Route,
    /// <summary>
    /// Zones the player's characters will reach soon.
    /// </summary>
    Ahead,
    /// <summary>
    /// Changed geometry or an explicit rebuild.
    /// </summary>
    Rebuild
}

/// <summary>
/// Outcome of a zone worker's disk lookup, before any gathering or building.
/// </summary>
internal enum NavCacheResult
{
    /// <summary>
    /// The mesh was read from disk.
    /// </summary>
    Hit,
    /// <summary>
    /// The file did not exist.
    /// </summary>
    Missing,
    /// <summary>
    /// Different zone geometry.
    /// </summary>
    Geometry,
    /// <summary>
    /// Different settings, game data or builder revision.
    /// </summary>
    Stamp,
    /// <summary>
    /// Incompatible or unreadable file.
    /// </summary>
    Invalid,
    /// <summary>
    /// Explicit request to skip the cache.
    /// </summary>
    Forced
}

/// <summary>
/// Counts disk hits and build starts by request source and cache outcome. The two workers update one interval under the same lock.
/// </summary>
internal sealed class NavLoadLog
{
    /// <summary>
    /// Disk outcomes indexed by <see cref="NavCacheResult"/>.
    /// </summary>
    readonly int[] _results = new int[Enum.GetValues<NavCacheResult>().Length];

    /// <summary>
    /// Builds started, indexed by <see cref="NavDemand"/>.
    /// </summary>
    readonly int[] _builds = new int[Enum.GetValues<NavDemand>().Length];

    /// <summary>
    /// Start of the current reporting interval on the host thread.
    /// </summary>
    long _since = Stopwatch.GetTimestamp();

    /// <summary>
    /// Records a single worker lookup. A cache hit needs no build.
    /// </summary>
    internal void Record(NavDemand demand, NavCacheResult result)
    {
        lock (_results)
        {
            _results[(int)result]++;
            if (result != NavCacheResult.Hit) _builds[(int)demand]++;
        }
    }

    /// <summary>
    /// Logs nonempty intervals every ten seconds on the server and flushes the last one on shutdown.
    /// </summary>
    internal void Report(bool flush = false)
    {
        long now = Stopwatch.GetTimestamp();
        if (!flush && Stopwatch.GetElapsedTime(_since, now).TotalSeconds < 10) return;

        _since = now;
        string line;
        lock (_results)
        {
            if (_results.Sum() == 0) return;

            line = $"navmesh   lookups {Counts<NavCacheResult>(_results)} builds {Counts<NavDemand>(_builds)}";
            Array.Clear(_results);
            Array.Clear(_builds);
        }

        Console.WriteLine(line);
    }

    /// <summary>
    /// Writes each nonzero count beside its category.
    /// </summary>
    static string Counts<T>(int[] counts) where T : struct, Enum =>
        string.Join(' ', Enum.GetValues<T>()
            .Select((name, i) => (name, count: counts[i]))
            .Where(item => item.count != 0)
            .Select(item => $"{item.name}={item.count}"));
}
