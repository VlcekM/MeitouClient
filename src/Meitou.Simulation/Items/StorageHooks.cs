namespace Meitou.Simulation.Items;

/// <summary>
/// The world's systems asked about a storage the game picks for a character: the filters (<see cref="IStorageFilter"/>), then the priority
/// systems (<see cref="IStoragePriority"/>). Asked from worker threads too: one that throws is answered as allowing, or as
/// <see cref="StoragePriority.Normal"/>, for the rest of the tick it threw in, so every partition of that tick sees the same answers at any
/// thread count, and is not asked from the next tick on.
/// </summary>
sealed class StorageHooks : IHookHolder
{
    /// <summary>
    /// The filters, each with the first tick it failed in.
    /// </summary>
    readonly ParallelHooks<IStorageFilter> _filters = new(0x53544F52, "storage filter");

    /// <summary>
    /// The priority systems, each with the first tick it failed in.
    /// </summary>
    readonly ParallelHooks<IStoragePriority> _priorities = new(0x53505249, "storage priority");

    /// <summary>
    /// Whether any filter or priority system is registered; a search asks nothing without one.
    /// </summary>
    internal bool Active => _filters.Active || _priorities.Active;

    /// <summary>
    /// Whether a priority system is registered, so an allowed storage may rank above another.
    /// </summary>
    internal bool Ranks => _priorities.Active;

    /// <summary>
    /// Registers <paramref name="system"/> when it is a filter, a priority system or both.
    /// </summary>
    public void Register(ITickSystem system, int systemIndex)
    {
        _filters.Register(system, systemIndex);
        _priorities.Register(system, systemIndex);
    }

    /// <summary>
    /// Adds the filters and the priority systems that threw to the world's state hash. Working ones add nothing.
    /// </summary>
    public void HashFaults(ref StateHasher hash)
    {
        _filters.HashFaults(ref hash);
        _priorities.HashFaults(ref hash);
    }

    /// <summary>
    /// Whether every filter still asked allows the use (<see cref="IStorageFilter.Allows"/>), in system order until one refuses; true without
    /// one. Thread-safe.
    /// </summary>
    internal bool Allows(World world, CharacterId who, string storage, StorageUse use, string? record)
    {
        for (int i = 0; i < _filters.Count; i++)
        {
            if (!_filters.Asked(i, world.Tick)) continue;

            try
            {
                if (!_filters[i].Allows(world, who, storage, use, record)) return false;
            }
            catch (Exception e)
            {
                _filters.Threw(i, world.Tick, e);
            }
        }

        return true;
    }

    /// <summary>
    /// The storage's priority: <see cref="StoragePriority.Forbidden"/> when any priority system still asked answers it, else the first answer
    /// other than <see cref="StoragePriority.Normal"/> in system order; Normal without one. An answer outside the levels counts as Normal.
    /// Thread-safe.
    /// </summary>
    internal StoragePriority Of(World world, CharacterId who, string storage, StorageUse use, string? record)
    {
        var first = StoragePriority.Normal;
        for (int i = 0; i < _priorities.Count; i++)
        {
            if (!_priorities.Asked(i, world.Tick)) continue;

            var answer = Priority(world, i, who, storage, use, record);
            if (answer == StoragePriority.Forbidden) return answer;
            if (first == StoragePriority.Normal) first = answer;
        }

        return first;
    }

    /// <summary>
    /// The record every item of <paramref name="items"/> shares, the one a search is asked for; null when they differ or there are none.
    /// </summary>
    internal static string? OneRecord(IEnumerable<ItemInstance> items)
    {
        string? record = null;
        foreach (var item in items)
        {
            if (record is null) record = item.Record;
            else if (item.Record != record) return null;
        }

        return record;
    }

    /// <summary>
    /// Priority system <paramref name="i"/>'s answer: Normal when it throws or answers outside the levels.
    /// </summary>
    StoragePriority Priority(World world, int i, CharacterId who, string storage, StorageUse use, string? record)
    {
        try
        {
            var answer = _priorities[i].Priority(world, who, storage, use, record);
            return Enum.IsDefined(answer) ? answer : StoragePriority.Normal;
        }
        catch (Exception e)
        {
            _priorities.Threw(i, world.Tick, e);
            return StoragePriority.Normal;
        }
    }
}
