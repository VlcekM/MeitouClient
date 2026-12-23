using System.Collections;
using System.Runtime.InteropServices;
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
    /// The machines of <paramref name="machines"/> at <paramref name="places"/>.
    /// </summary>
    MachinePicks(IReadOnlyList<MachineSnapshot> machines, int[] places) => (_machines, _places) = (machines, places);

    /// <summary>
    /// The machines of <paramref name="machines"/> at <paramref name="places"/> (copied, unless <paramref name="last"/> has the same).
    /// </summary>
    public static MachinePicks Of(IReadOnlyList<MachineSnapshot> machines, List<int> places, MachinePicks? last)
    {
        bool same = last is not null && CollectionsMarshal.AsSpan(places).SequenceEqual(last._places);
        return new MachinePicks(machines, same ? last!._places : [.. places]);
    }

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
