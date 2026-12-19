using System.Diagnostics;
using System.Net;

namespace Meitou.Simulation.Replication.Transport;

/// <summary>
/// How many server questions (<see cref="Meitou.Online.ServerQuery"/>) a listener answers: a few a second per asking address and a bound over all,
/// so a flood of questions costs the server no more than reading them.
/// </summary>
sealed class QueryBudget
{
    /// <summary>
    /// The most answers a second to one address.
    /// </summary>
    const int PerAddress = 8;

    /// <summary>
    /// The most answers a second over all addresses.
    /// </summary>
    const int Total = 256;

    /// <summary>
    /// Guards the counts: the library's IPv4 and IPv6 sockets have a thread each.
    /// </summary>
    readonly Lock _gate = new();

    /// <summary>
    /// The answers given to each address in the running second.
    /// </summary>
    readonly Dictionary<IPAddress, int> _answered = [];

    /// <summary>
    /// When the running second began.
    /// </summary>
    long _windowStart = Stopwatch.GetTimestamp();

    /// <summary>
    /// The answers given in the running second.
    /// </summary>
    int _total;

    /// <summary>
    /// Whether a question from <paramref name="address"/> is answered now; counts it when it is.
    /// </summary>
    public bool Take(IPAddress address)
    {
        lock (_gate)
        {
            if (Stopwatch.GetElapsedTime(_windowStart) >= TimeSpan.FromSeconds(1)) StartWindow();
            if (_total >= Total) return false;

            int answered = _answered.GetValueOrDefault(address);
            if (answered >= PerAddress) return false;

            _answered[address] = answered + 1;
            _total++;
            return true;
        }
    }

    /// <summary>
    /// A new second: nothing answered yet.
    /// </summary>
    void StartWindow()
    {
        _windowStart = Stopwatch.GetTimestamp();
        _answered.Clear();
        _total = 0;
    }
}
