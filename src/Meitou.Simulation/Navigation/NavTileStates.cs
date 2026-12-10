using Meitou.Data.World;

namespace Meitou.Simulation.Navigation;

/// <summary>
/// The <see cref="NavTileState"/> of the zones rebuilt lately, the most recently kept <see cref="Capacity"/> of them (a state holds the tiles' meshes
/// and height samples, about as much as the zone's own mesh, so only the zones that change are kept). Callable from any thread.
/// </summary>
internal sealed class NavTileStates
{
    /// <summary>
    /// Guards the two collections.
    /// </summary>
    readonly object _gate = new();

    /// <summary>
    /// The state of each zone with its place in <see cref="_order"/>.
    /// </summary>
    readonly Dictionary<ZoneCoordinate, (NavTileState State, LinkedListNode<ZoneCoordinate> Node)> _states = [];

    /// <summary>
    /// The kept zones, the least recently kept first.
    /// </summary>
    readonly LinkedList<ZoneCoordinate> _order = [];

    /// <summary>
    /// <see cref="Capacity"/>.
    /// </summary>
    int _capacity;

    /// <summary>
    /// How many zones' states are kept; 0: none (the default).
    /// </summary>
    public int Capacity
    {
        get { lock (_gate) return _capacity; }
        set
        {
            lock (_gate)
            {
                _capacity = Math.Max(0, value);
                Trim();
            }
        }
    }

    /// <summary>
    /// The state kept of <paramref name="zone"/>; null when none.
    /// </summary>
    public NavTileState? Get(ZoneCoordinate zone)
    {
        lock (_gate)
            return _states.TryGetValue(zone, out var entry) ? entry.State : null;
    }

    /// <summary>
    /// Keeps <paramref name="state"/> as the zone's, as the most recent one; the oldest go past <see cref="Capacity"/>.
    /// </summary>
    public void Put(ZoneCoordinate zone, NavTileState state)
    {
        lock (_gate)
        {
            if (_capacity == 0) return;

            Forget(zone);
            _states[zone] = (state, _order.AddLast(zone));
            Trim();
        }
    }

    /// <summary>
    /// Drops the zone's state.
    /// </summary>
    public void Remove(ZoneCoordinate zone)
    {
        lock (_gate)
            Forget(zone);
    }

    /// <summary>
    /// Drops the oldest states past <see cref="Capacity"/>. Under the gate.
    /// </summary>
    void Trim()
    {
        while (_order.Count > _capacity)
            Forget(_order.First!.Value);
    }

    /// <summary>
    /// Drops the zone's state if there is one. Under the gate.
    /// </summary>
    void Forget(ZoneCoordinate zone)
    {
        if (!_states.Remove(zone, out var entry)) return;

        _order.Remove(entry.Node);
    }
}
