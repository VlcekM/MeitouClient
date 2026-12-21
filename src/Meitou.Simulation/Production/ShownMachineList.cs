using System.Collections;

namespace Meitou.Simulation.Production;

/// <summary>
/// Sparse overlay over the neutral <see cref="MachineSnapshot"/> list for a seat with open machine storages or an open container, avoiding
/// cloning the full world machine array per seat and letting replication write only the changed entries in O(overrides).
/// </summary>
internal sealed class ShownMachineList : IReadOnlyList<MachineSnapshot>
{
    /// <summary>
    /// Base neutral machines shared by every seat.
    /// </summary>
    public IReadOnlyList<MachineSnapshot> Neutral { get; }

    /// <summary>
    /// Replaced entries sorted by ascending index into <see cref="Neutral"/>.
    /// </summary>
    public (int Index, MachineSnapshot View)[] Replaced { get; }

    /// <summary>
    /// Optional open container machine appended after <see cref="Neutral"/>.
    /// </summary>
    public MachineSnapshot? Extra { get; }

    /// <summary>
    /// Creates an overlay over <paramref name="neutral"/> with sorted <paramref name="replaced"/> entries and an optional trailing
    /// <paramref name="extra"/> machine.
    /// </summary>
    public ShownMachineList(IReadOnlyList<MachineSnapshot> neutral, (int Index, MachineSnapshot View)[] replaced, MachineSnapshot? extra)
    {
        Neutral = neutral;
        Replaced = replaced;
        Extra = extra;
    }

    /// <summary>
    /// Appends <paramref name="extra"/> to <paramref name="machines"/> without copying the underlying neutral array.
    /// </summary>
    public static IReadOnlyList<MachineSnapshot> WithExtra(IReadOnlyList<MachineSnapshot> machines, MachineSnapshot extra) =>
        machines is ShownMachineList existing && existing.Extra is null
            ? new ShownMachineList(existing.Neutral, existing.Replaced, extra)
            : new ShownMachineList(machines, [], extra);

    /// <summary>
    /// Total entries visible to the seat.
    /// </summary>
    public int Count => Neutral.Count + (Extra is null ? 0 : 1);

    /// <summary>
    /// Entry at <paramref name="index"/>, returning an override or <see cref="Extra"/> where present.
    /// </summary>
    public MachineSnapshot this[int index]
    {
        get
        {
            if (index == Neutral.Count && Extra is not null) return Extra;

            for (int i = 0; i < Replaced.Length; i++)
                if (Replaced[i].Index == index) return Replaced[i].View;

            return Neutral[index];
        }
    }

    /// <summary>
    /// Enumerates entries in index order.
    /// </summary>
    public IEnumerator<MachineSnapshot> GetEnumerator()
    {
        int r = 0;
        for (int i = 0; i < Neutral.Count; i++)
        {
            if (r < Replaced.Length && Replaced[r].Index == i) yield return Replaced[r++].View;
            else yield return Neutral[i];
        }

        if (Extra is not null) yield return Extra;
    }

    /// <summary>
    /// Non-generic enumerator.
    /// </summary>
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
