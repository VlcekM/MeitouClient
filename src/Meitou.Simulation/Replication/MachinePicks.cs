using System.Collections;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The machines a faction is shown, as places in the publish's shared list (<see cref="ReplicationParts.PublicMachines"/>, never changed once
/// made): a machine changes at nearly every publish while the places stay, so a publish makes no copy of the list for each faction. Never changed
/// once made.
/// </summary>
internal sealed class MachinePicks : IReadOnlyList<MachineSnapshot>
{
    /// <summary>
    /// The publish's machines.
    /// </summary>
    readonly IReadOnlyList<MachineSnapshot> _machines;

    /// <summary>
    /// The places of the shown ones, ascending; shared by the picks of the publishes that show the same places.
    /// </summary>
    readonly int[] _places;

    /// <summary>
    /// The number the last picks made were given.
    /// </summary>
    static long s_lastId;

    /// <summary>
    /// The picks' own number: what names them in the picks made after them without holding them.
    /// </summary>
    readonly long _id = Interlocked.Increment(ref s_lastId);

    /// <summary>
    /// The number of the picks <see cref="Changed"/> compares with (0: none).
    /// </summary>
    readonly long _before;

    /// <summary>
    /// The indices, ascending, of the machines that are not the same views as in the picks these follow (<see cref="Follows"/>).
    /// </summary>
    public IReadOnlyList<int> Changed { get; } = [];

    /// <summary>
    /// The machines of <paramref name="machines"/> at <paramref name="places"/> (ascending, never changed).
    /// </summary>
    public MachinePicks(IReadOnlyList<MachineSnapshot> machines, int[] places) => (_machines, _places) = (machines, places);

    /// <summary>
    /// The machines of <paramref name="machines"/> at the places of <paramref name="before"/>, all the same views but those at the indices
    /// <paramref name="changed"/>.
    /// </summary>
    public MachinePicks(IReadOnlyList<MachineSnapshot> machines, MachinePicks before, IReadOnlyList<int> changed)
        : this(machines, before._places) => (_before, Changed) = (before._id, changed);

    /// <summary>
    /// Whether these are the machines of <paramref name="other"/> but for the views at <see cref="Changed"/>.
    /// </summary>
    public bool Follows(MachinePicks other) => _before == other._id;

    /// <summary>
    /// Whether these are the machines at <paramref name="places"/>, the array itself.
    /// </summary>
    public bool IsAt(int[] places) => ReferenceEquals(_places, places);

    /// <inheritdoc/>
    public int Count => _places.Length;

    /// <inheritdoc/>
    public MachineSnapshot this[int index] => _machines[_places[index]];

    /// <inheritdoc/>
    public IEnumerator<MachineSnapshot> GetEnumerator()
    {
        foreach (int place in _places) yield return _machines[place];
    }

    /// <inheritdoc/>
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
