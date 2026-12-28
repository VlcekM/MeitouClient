namespace Meitou.Simulation.Replication;

/// <summary>
/// A faction's private copies and the common list of cosmetic wearers as strangers see them, both in slot order. Only the copies need live
/// faction facts. A sender can merge them after capture without touching the wearers' original snapshots.
/// </summary>
/// <param name="Specific">The private copies, omitting any identical to the shared view.</param>
/// <param name="Shared">The wearers, or null when the publish has none.</param>
/// <param name="Additions">The number of private copies absent from the shared list.</param>
internal readonly record struct FactionCharacters(IReadOnlyList<CharacterSnapshot> Specific, IReadOnlyList<CharacterSnapshot>? Shared, int Additions)
{
    /// <summary>
    /// Factions that see every wearer alike can share the entire list. Otherwise merge once on first use, preferring private copies on ties.
    /// </summary>
    public IReadOnlyList<CharacterSnapshot> Resolve(ref IReadOnlyList<CharacterSnapshot>? cached)
    {
        if (Shared is null) return Specific;
        if (Specific.Count == 0) return Shared;

        return cached ?? LazyInitializer.EnsureInitialized(ref cached, Merge);
    }

    /// <summary>
    /// Merge the two sorted lists without allocating a temporary buffer.
    /// </summary>
    IReadOnlyList<CharacterSnapshot> Merge()
    {
        var shared = Shared!;
        var merged = new CharacterSnapshot[shared.Count + Additions];
        int next = 0, written = 0;
        foreach (var wearer in shared)
        {
            int slot = wearer.Id.Slot;
            while (next < Specific.Count && Specific[next].Id.Slot < slot) merged[written++] = Specific[next++];

            merged[written++] = next < Specific.Count && Specific[next].Id.Slot == slot ? Specific[next++] : wearer;
        }

        while (next < Specific.Count) merged[written++] = Specific[next++];

        return merged;
    }
}
