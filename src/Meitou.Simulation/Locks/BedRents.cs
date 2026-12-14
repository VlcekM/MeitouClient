using System.Collections.Concurrent;

namespace Meitou.Simulation.Locks;

/// <summary>
/// The beds a faction would pay rent to sleep in, with the rent (<see cref="WorldSnapshot.RentableBeds"/>): every bed whose
/// <see cref="BedSystem.Cost"/> for the faction is above 0, a public inn's or bar's bed of a faction that is no ally. Worked out again for a faction
/// at most every <see cref="RefreshTicks"/>. Display only: not saved or hashed.
/// </summary>
public sealed class BedRents(BedSystem beds)
{
    /// <summary>
    /// How many ticks a faction's rentable beds are kept before they are worked out again (engine choice: the pass walks every bed, and what sets a
    /// rent, relations, homes and building records, changes seldom).
    /// </summary>
    public const int RefreshTicks = 30;

    /// <summary>
    /// The default of none.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, int> None = new Dictionary<string, int>(StringComparer.Ordinal);

    /// <summary>
    /// Each faction's rentable beds and the tick they were worked out at (factions' views publish in parallel).
    /// </summary>
    readonly ConcurrentDictionary<int, (long Tick, IReadOnlyDictionary<string, int> Beds)> _kept = new();

    /// <summary>
    /// The beds <paramref name="faction"/> would pay rent for, by bed fixture id, with the rent.
    /// </summary>
    public IReadOnlyDictionary<string, int> Of(World world, int faction)
    {
        if (faction < 0) return None;

        long tick = world.Tick;
        if (_kept.TryGetValue(faction, out var kept) && tick >= kept.Tick && tick - kept.Tick < RefreshTicks) return kept.Beds;

        var found = Find(world, faction);
        _kept[faction] = (tick, found);
        return found;
    }

    /// <summary>
    /// One pass over the beds: those of another faction that charge <paramref name="faction"/> a rent.
    /// </summary>
    IReadOnlyDictionary<string, int> Find(World world, int faction)
    {
        Dictionary<string, int>? found = null;
        foreach (var f in world.Fixtures.All)
        {
            if (f.Kind != FixtureKind.Bed || f.Owner < 0 || f.Owner == faction) continue;

            int rent = beds.Cost(world, f, faction);
            if (rent > 0) (found ??= new(StringComparer.Ordinal))[f.Id] = rent;
        }

        return found ?? None;
    }
}
