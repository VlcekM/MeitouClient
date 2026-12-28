using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation.Production;

/// <summary>
/// The loads on their way to a storage or machine (<see cref="World.FullHaulLoads"/>, Meitou; docs/game/buildings-production.md "Hauling"), so a
/// worker takes no more than what is left of the room once they arrive. A load is read off its carrier's trip and inventory, never stored: it is
/// there from the take to the delivery, and gone when the trip ends, however it ends.
/// </summary>
internal sealed class HaulClaims
{
    /// <summary>
    /// The loads by the storage or machine they go to, made once for a round of job checks (null: none is open, so each ask reads the trips).
    /// </summary>
    Dictionary<string, List<ItemInstance>>? _round;

    /// <summary>
    /// Reads every trip's load for the job checks that run on the workers, on the tick thread.
    /// </summary>
    public void BeginRound(World world)
    {
        _round = null;
        if (!world.FullHaulLoads) return;

        var loads = new Dictionary<string, List<ItemInstance>>(StringComparer.Ordinal);
        var table = world.Characters;
        foreach (int i in table.Slots(ColdColumn.Operator))
        {
            if (Delivering(table, i) is not { HaulSite: { } to } cold || world.Machines.Find(to) is not { } store) continue;

            if (!loads.TryGetValue(to, out var list)) loads[to] = list = [];
            list.AddRange(ProductionSystem.HaulLoad(world, cold, store));
        }

        _round = loads;
    }

    /// <summary>
    /// The round's checks are over.
    /// </summary>
    public void EndRound() => _round = null;

    /// <summary>
    /// The loads others bring to <paramref name="store"/>, as <paramref name="by"/> sees them: none with the setting off, and none for a character
    /// that delivers a load itself, whose room was set aside when it took the load.
    /// </summary>
    public List<ItemInstance> Loads(World world, Machine store, CharacterCold by)
    {
        if (!world.FullHaulLoads || by is { HaulSite: not null, HaulFetch: null } && (by.HaulTo is null || by.HaulTo == by.HaulSite)) return [];
        if (_round is { } round) return round.GetValueOrDefault(store.Site) ?? [];

        var loads = new List<ItemInstance>();
        var table = world.Characters;
        foreach (int i in table.Slots(ColdColumn.Operator))
        {
            if (Delivering(table, i) is { } cold && cold.HaulSite == store.Site && !ReferenceEquals(cold, by))
                loads.AddRange(ProductionSystem.HaulLoad(world, cold, store));
        }

        return loads;
    }

    /// <summary>
    /// The character at <paramref name="slot"/> when it is on the leg of a trip that brings a load to its <see cref="CharacterCold.HaulSite"/>: an
    /// operator that fetches nothing, or a hauler past its source; else null.
    /// </summary>
    static CharacterCold? Delivering(CharacterTable table, int slot)
    {
        ref readonly var n = ref table.Next[slot];
        if (!n.Alive || table.Cold(slot) is not { HaulSite: { } to, HaulFetch: null, HaulItem: null } cold) return null;

        return (CharacterTask)n.Task switch
        {
            CharacterTask.Operate => cold,
            CharacterTask.Haul when cold.HaulTo == to => cold,
            _ => null,
        };
    }
}
