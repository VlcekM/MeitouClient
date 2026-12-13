using System.Diagnostics;
using Meitou.Game.Host.Replica;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The other clans' characters on the host's and the admins' world map (docs/replication.md "Host and join"): while this game's connection is the
/// host's or an admin's and the map is drawn, it asks the server where they stand once every <see cref="AskEvery"/>.
/// </summary>
sealed class HostPlayerMap(PlayerInterface player)
{
    /// <summary>
    /// How often the map asks again while it is drawn.
    /// </summary>
    static readonly TimeSpan AskEvery = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The <see cref="Stopwatch"/> timestamp of the last ask (0: none yet).
    /// </summary>
    long _askedAt;

    /// <summary>
    /// The server this game plays on (null in a single player's game).
    /// </summary>
    ReplicaConnection? Connection => player.HostMenu.Connection;

    /// <summary>
    /// The other clans as the server last answered, asking again when due; empty unless this game's connection is the host's or an
    /// admin's.
    /// </summary>
    internal IReadOnlyList<HostMapClan> Clans()
    {
        if (Connection is not { IsAdmin: true } connection) return [];

        Ask(connection);
        return connection.HostMap ?? [];
    }

    /// <summary>
    /// Asks the server for the map once every <see cref="AskEvery"/>.
    /// </summary>
    void Ask(ReplicaConnection connection)
    {
        if (_askedAt != 0 && Stopwatch.GetElapsedTime(_askedAt) < AskEvery) return;

        _askedAt = Stopwatch.GetTimestamp();
        connection.AskHostMap();
    }
}
