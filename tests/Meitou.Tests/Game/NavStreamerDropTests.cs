using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using Meitou.Data.World;
using Meitou.Game;
using Meitou.Game.Host;
using Meitou.Game.Host.WorldSync;
using Meitou.Game.Rendering.Frame;
using Meitou.Simulation;
using Meitou.Simulation.Navigation;

namespace Meitou.Tests.Game;

/// <summary>
/// Which loaded navmesh zones the streamer drops (<c>NavStreamer.DropStaleZones</c>, docs/simulation.md "Server scaling"): a single player's game
/// lets a zone go once it is unwanted for 120 s or the cache holds more than 60; a dedicated server drops none.
/// </summary>
public class NavStreamerDropTests
{
    /// <summary>
    /// The seconds a left zone's mesh stays in a single player's game (the streamer's own limit).
    /// </summary>
    const double CacheSeconds = 120;

    /// <summary>
    /// The most left zones a single player's game keeps (the streamer's own limit).
    /// </summary>
    const int CacheZones = 60;

    /// <summary>
    /// The private method under test: it takes the loaded zones from <see cref="NavStreamer.NavZones"/> and starts the unload on the pool.
    /// </summary>
    static readonly MethodInfo DropStaleZones =
        typeof(NavStreamer).GetMethod("DropStaleZones", BindingFlags.Instance | BindingFlags.NonPublic)!;

    /// <summary>
    /// The batch being dropped on the pool, set by <c>DropStaleZones</c>.
    /// </summary>
    static readonly FieldInfo Unloading = typeof(NavStreamer).GetField("_navUnloading", BindingFlags.Instance | BindingFlags.NonPublic)!;

    /// <summary>
    /// A streamer over a host with a world of <paramref name="server"/>'s settings (null: a single player's game). The host has no install and no
    /// navmesh: the unload that follows a drop faults on the pool, which the tests do not look at.
    /// </summary>
    static NavStreamer Streamer(ServerScaling? server, out WorldSession session)
    {
        session = new WorldSession(Vector3.Zero, (-100, -100, 100, 100), (_, _) => 0, simulation: new WorldSettings { Server = server });
        var host = new GameHost(null!, null!, null!, new WorldOptions(), new GameOptions(), new UserConfig(), null) { Session = session };
        return new NavStreamer(host);
    }

    /// <summary>
    /// A time stamp <paramref name="seconds"/> before <paramref name="now"/>.
    /// </summary>
    static long Ago(long now, double seconds) => now - (long)(seconds * Stopwatch.Frequency);

    /// <summary>
    /// Runs the drop at <paramref name="now"/> and returns the zones handed to the unload.
    /// </summary>
    static HashSet<ZoneCoordinate> Drop(NavStreamer streamer, long now)
    {
        DropStaleZones.Invoke(streamer, [null, now]);
        return (HashSet<ZoneCoordinate>)Unloading.GetValue(streamer)!;
    }

    /// <summary>
    /// A zone of a row.
    /// </summary>
    static ZoneCoordinate Zone(int i) => new(i, 5);

    /// <summary>
    /// <paramref name="zones"/> in the order of the row.
    /// </summary>
    static List<ZoneCoordinate> InRow(IEnumerable<ZoneCoordinate> zones) => [.. zones.OrderBy(z => z.X)];

    /// <summary>
    /// In a single player's game a zone unwanted for more than 120 s is dropped, and the one wanted now and the one left a moment ago stay.
    /// </summary>
    [Fact]
    public void A_single_players_game_drops_a_zone_unwanted_for_two_minutes()
    {
        var streamer = Streamer(null, out var session);
        using var _ = session;
        long now = Stopwatch.GetTimestamp();
        streamer.NavZones[Zone(0)] = Ago(now, CacheSeconds + 30);
        streamer.NavZones[Zone(1)] = Ago(now, 10);
        streamer.NavZones[Zone(2)] = now;

        var dropped = Drop(streamer, now);

        Assert.Equal([Zone(0)], InRow(dropped));
        Assert.Equal([Zone(1), Zone(2)], InRow(streamer.NavZones.Keys));
    }

    /// <summary>
    /// In a single player's game the oldest left zones past 60 are dropped, a zone wanted now never is.
    /// </summary>
    [Fact]
    public void A_single_players_game_drops_the_oldest_zones_past_the_cache_size()
    {
        var streamer = Streamer(null, out var session);
        using var _ = session;
        long now = Stopwatch.GetTimestamp();
        for (int i = 0; i < CacheZones + 5; i++)
            streamer.NavZones[Zone(i)] = Ago(now, 100 - i * 0.5);

        streamer.NavZones[Zone(500)] = now;

        var dropped = Drop(streamer, now);

        Assert.Equal(Enumerable.Range(0, 5).Select(Zone), InRow(dropped));
        Assert.Contains(Zone(500), streamer.NavZones.Keys);
        Assert.Equal(CacheZones + 1, streamer.NavZones.Count);
    }

    /// <summary>
    /// On a server nothing is dropped, however long a zone has been unwanted and however many are loaded: the zones stay loaded.
    /// </summary>
    [Fact]
    public void A_server_drops_no_zone()
    {
        var streamer = Streamer(ServerScaling.Default, out var session);
        using var _ = session;
        long now = Stopwatch.GetTimestamp();
        for (int i = 0; i < CacheZones + 40; i++)
            streamer.NavZones[Zone(i)] = Ago(now, CacheSeconds + 600 + i);

        streamer.NavZones[Zone(500)] = now;

        var dropped = Drop(streamer, now);

        Assert.Empty(dropped);
        Assert.Equal(CacheZones + 41, streamer.NavZones.Count);
    }
}
