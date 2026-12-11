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
    /// The members that lose elements when this zone leaves or a keyframe replaces it.
    /// </summary>
    public ulong PopulatedMask
    {
        get
        {
            ulong mask = 0;
            for (int k = 0; k < Held.Length; k++)
            {
                if (Held[k] is { Count: > 0 }) mask |= 1UL << k;
            }

            return mask;
        }
    }

    /// <summary>
    /// Applies the lists section of a zone payload (a mask of the members that follow, then each one's places) and returns the mask of changed lists.
    /// </summary>
    public ulong Read(WireReader r)
    {
        ulong mask = r.ReadVarUInt();
        ulong changed = 0;

        for (int k = 0; k < Held.Length; k++)
        {
            if ((mask & (1UL << k)) == 0) continue;

            var shape = SpatialMembers.All[k].Member.Shape!;
            var applied = ElementList.Apply(r, shape, Held[k]);
            if (!ReferenceEquals(applied, Held[k])) changed |= 1UL << k;

            Held[k] = applied;
        }

        return changed;
    }
}
