using System.Diagnostics;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Ends a server the game started for its host (<c>--stop-with-host</c>, docs/replication.md "Host and join"): the server stops at once when the host
/// left in order, when the host's connection has been gone for <see cref="GoneGrace"/>, and when no host came within <see cref="ArrivalGrace"/> of the
/// start. The connection is the watch, so a host that is killed, crashes or quits all end the server, on every system and whichever process started it.
/// </summary>
sealed class HostWatchdog
{
    /// <summary>
    /// How long a server waits for its host to connect after it starts listening (the host's game restarts and loads its data meanwhile).
    /// </summary>
    static readonly TimeSpan ArrivalGrace = TimeSpan.FromMinutes(3);

    /// <summary>
    /// How long the host's connection may be gone before the server stops (a moment's reconnect is fine).
    /// </summary>
    static readonly TimeSpan GoneGrace = TimeSpan.FromSeconds(8);

    /// <summary>
    /// The clock when the watch started, or when the host was last seen after it came.
    /// </summary>
    long _since = Stopwatch.GetTimestamp();

    /// <summary>
    /// Whether the host's connection was seen at all.
    /// </summary>
    bool _arrived;

    /// <summary>
    /// Whether the server has to stop now.
    /// </summary>
    public bool Expired { get; private set; }

    /// <summary>
    /// Takes this frame's observation: whether the host's connection is open, and whether the host left in order (no reconnect is coming).
    /// </summary>
    public void Observe(bool hostConnected, bool hostLeft)
    {
        if (hostLeft) Expired = true;
        if (hostConnected)
        {
            (_arrived, _since) = (true, Stopwatch.GetTimestamp());
            return;
        }

        var limit = _arrived ? GoneGrace : ArrivalGrace;
        if (Stopwatch.GetElapsedTime(_since) > limit) Expired = true;
    }
}
