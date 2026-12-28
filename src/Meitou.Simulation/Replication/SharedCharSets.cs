using System.Collections.Concurrent;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The character sets of one send that are made of a list several streams are given (<see cref="CosmeticWearers.ToStrangers"/>): encoded once, for
/// the first stream that asks. A set depends on its characters alone, whatever set it was made after (<see cref="CharSetEncoder.Encode"/>).
/// </summary>
internal sealed class SharedCharSets(UnitTable table, WireTables tables)
{
    /// <summary>
    /// The sets by the list they are of.
    /// </summary>
    readonly ConcurrentDictionary<IReadOnlyList<CharacterSnapshot>, Lazy<CharSet>> _sets = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Encoded per-character blobs shared across faction lists in this send that differ in membership while sharing most snapshot objects.
    /// </summary>
    readonly ConcurrentDictionary<CharacterSnapshot, byte[]> _blobs = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The set of <paramref name="characters"/>; <paramref name="previous"/> is the asking stream's of the send before. Any thread.
    /// </summary>
    public CharSet Of(IReadOnlyList<CharacterSnapshot> characters, CharSet? previous)
    {
        if (characters.Count == 0) return CharSet.Empty(table);

        return _sets.GetOrAdd(characters, list => new Lazy<CharSet>(() =>
            CharSetEncoder.Encode(table, tables, list, previous, sharedBlobs: _blobs))).Value;
    }
}
