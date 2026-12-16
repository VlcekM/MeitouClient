using Meitou.Simulation.Production;

namespace Meitou.Simulation.Replication;

/// <summary>
/// What the faction parts of one publish keep for the next (<see cref="ReplicationParts.PrepareFactions"/>, docs/replication.md "Snapshot
/// members"): the friendly machines last handed to each faction. A publish that finds the same views in the same order hands that list out
/// again, so a send sees the object it encoded before and skips it (<see cref="ElementList"/>). Read and written on the thread that ticks the
/// world.
/// </summary>
internal sealed class FactionPartCache
{
    /// <summary>
    /// The friendly machines last handed to each faction, by faction index. A list is never changed once handed out.
    /// </summary>
    readonly Dictionary<int, IReadOnlyList<MachineSnapshot>> _machines = [];

    /// <summary>
    /// The friendly machines to hand to <paramref name="faction"/>: the list it was handed last when <paramref name="fresh"/> holds the same
    /// views in the same order, else <paramref name="fresh"/>, which is kept for the next publish.
    /// </summary>
    public IReadOnlyList<MachineSnapshot> Machines(int faction, List<MachineSnapshot> fresh)
    {
        if (_machines.TryGetValue(faction, out var last) && SameViews(last, fresh)) return last;

        return _machines[faction] = fresh;
    }

    /// <summary>
    /// Whether <paramref name="last"/> holds the objects of <paramref name="fresh"/>, in its order.
    /// </summary>
    static bool SameViews(IReadOnlyList<MachineSnapshot> last, List<MachineSnapshot> fresh)
    {
        if (last.Count != fresh.Count) return false;

        for (int i = 0; i < fresh.Count; i++)
        {
            if (!ReferenceEquals(last[i], fresh[i])) return false;
        }

        return true;
    }
}
