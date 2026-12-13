namespace Meitou.Simulation.Replication.Transport;

/// <summary>
/// Accepts connections from several <see cref="IListener"/>s as one (for example, a Steam P2P listener for friends and a loopback TCP listener for the
/// host's own client).
/// </summary>
public sealed class CompositeListener : IListener
{
    /// <summary>
    /// The underlying listeners, polled in order.
    /// </summary>
    readonly IListener[] _listeners;

    /// <summary>
    /// Wraps <paramref name="listeners"/> as one listener; disposing this disposes every one of them.
    /// </summary>
    public CompositeListener(params IListener[] listeners)
    {
        _listeners = listeners;
        Endpoint = string.Join(", ", listeners.Select(l => l.Endpoint));
    }

    /// <summary>
    /// Each underlying listener's endpoint, comma-separated.
    /// </summary>
    public string Endpoint { get; }

    /// <summary>
    /// Takes the next waiting connection from any underlying listener.
    /// </summary>
    public bool TryAccept(out IConnection connection)
    {
        foreach (var listener in _listeners)
        {
            if (listener.TryAccept(out connection)) return true;
        }

        connection = null!;
        return false;
    }

    /// <summary>
    /// Disposes every underlying listener.
    /// </summary>
    public void Dispose()
    {
        foreach (var listener in _listeners) listener.Dispose();
    }
}
