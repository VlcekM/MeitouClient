namespace Meitou.Simulation.Replication;

/// <summary>
/// The spatial members' elements a replica holds of one zone (the lists section of a zone payload, <see cref="ZoneStream"/>): for each member by
/// <see cref="SpatialMember.Ordinal"/> the elements held, in the order the server sent them.
/// </summary>
internal sealed class ZoneItems
{
    /// <summary>
    /// The elements of each spatial member (null: none).
    /// </summary>
    public IReadOnlyList<object>?[] Held { get; } = new IReadOnlyList<object>?[SpatialMembers.All.Count];

    /// <summary>
    /// Reads the lists section of a zone payload (a count of the members that follow as a mask, then each one's places) and applies it; returns
    /// whether any member changed.
    /// </summary>
    public bool Read(WireReader r)
    {
        ulong mask = r.ReadVarUInt();
        bool changed = false;

        for (int k = 0; k < Held.Length; k++)
        {
            if ((mask & (1UL << k)) == 0) continue;

            var shape = SpatialMembers.All[k].Member.Shape!;
            var applied = ElementList.Apply(r, shape, Held[k]);
            changed |= !ReferenceEquals(applied, Held[k]);
            Held[k] = applied;
        }

        return changed;
    }
}
