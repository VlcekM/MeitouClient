using System.Collections.Concurrent;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Game.Host.Steamworks;

/// <summary>
/// Accepts the connections made to one listen socket of <see cref="SteamNetwork"/> (a peer-to-peer virtual port): each is a <see cref="SteamP2PConnection"/>
/// that waits for <see cref="TryAccept"/>.
/// </summary>
sealed class SteamP2PListener : IListener
{
    /// <summary>
    /// The network that owns the listen socket.
    /// </summary>
    readonly SteamNetwork _network;

    /// <summary>
    /// The accepted connections not yet taken.
    /// </summary>
    readonly ConcurrentQueue<SteamP2PConnection> _waiting = new();

    /// <summary>
    /// A listener on <paramref name="listenSocket"/>, which clients reach as <paramref name="endpoint"/>; <see cref="SteamNetwork"/> makes them.
    /// </summary>
    internal SteamP2PListener(SteamNetwork network, uint listenSocket, string endpoint)
    {
        (_network, ListenSocket, Endpoint) = (network, listenSocket, endpoint);
    }

    /// <summary>
    /// The library's handle of the listen socket.
    /// </summary>
    internal uint ListenSocket { get; }

    /// <inheritdoc />
    public string Endpoint { get; }

    /// <summary>
    /// Whether the hub limits only unfinished logins, leaving seated players uncapped.
    /// </summary>
    internal volatile bool UnlimitedPlayers;

    /// <summary>
    /// Whether a new connection can wait for the hub to take it.
    /// </summary>
    internal bool Full => _waiting.Count >= IListener.MaxPending;

    /// <summary>
    /// Queues a connection that was accepted (the Steam thread).
    /// </summary>
    internal void Enqueue(SteamP2PConnection connection) => _waiting.Enqueue(connection);

    /// <inheritdoc />
    public bool TryAccept(out IConnection connection)
    {
        bool taken = _waiting.TryDequeue(out var accepted);
        connection = accepted!;
        return taken;
    }

    /// <summary>
    /// Stops listening and closes the connections not yet taken.
    /// </summary>
    public void Dispose()
    {
        _network.StopListening(this);
        while (_waiting.TryDequeue(out var accepted)) accepted.Dispose();
    }
}
