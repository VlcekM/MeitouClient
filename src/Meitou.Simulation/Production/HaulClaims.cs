using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;

namespace Meitou.Simulation.Production;

/// <summary>
/// Active haul reservations read off the characters' live trips, never stored mutably:
/// <list type="bullet">
/// <item>Outbound delivery loads on their way to a storage or machine (<see cref="World.FullHaulLoads"/>, Meitou;
/// docs/game/buildings-production.md "Hauling"), so a worker takes no more than what is left of the room once they arrive.</item>
/// <item>Inbound operator fetch claims on a storage or producer (<see cref="FetchClaimed"/>), so multiple operators do not race for the same
/// units at a source.</item>
/// </list>
/// Each reservation exists for the life of its living trip and disappears as soon as the trip ends, however it ends.
/// </summary>
internal sealed class HaulClaims
{
    /// <summary>
    /// Narrow repeated room checks in one read-only bill count to actual delivery trips. Keep load contents and the asking carrier live.
    /// </summary>
    internal sealed class Deliveries
    {
        /// <summary>
        /// Living carriers in slot order.
        /// </summary>
        readonly List<CharacterCold> _carriers = [];

        /// <summary>
        /// Build on the first storage with room when full loads are enabled.
        /// </summary>
        bool _ready;

        /// <summary>
        /// Begin another independent read.
        /// </summary>
        internal void Reset()
        {
            _ready = false;
            _carriers.Clear();
        }

        /// <summary>
        /// Resolve which trips still go to this site, excluding the asking worker.
        /// </summary>
        internal IReadOnlyList<ItemInstance> To(World world, Machine store, CharacterCold by)
        {
            if (!_ready)
            {
                var table = world.Characters;
                foreach (int i in table.Slots(ColdColumn.Operator))
                {
                    if (Delivering(table, i) is { } carrier) _carriers.Add(carrier);
                }

                _ready = true;
            }

            List<ItemInstance>? loads = null;
            foreach (var carrier in _carriers)
            {
                if (carrier.HaulSite != store.Site || ReferenceEquals(carrier, by)) continue;
                (loads ??= []).AddRange(ProductionSystem.HaulLoad(world, carrier, store));
            }

            return loads is null ? [] : loads;
        }
    }

    /// <summary>
    /// The delivery loads by the storage or machine they go to, tagged by carrier, made once for a round of job checks (null: none is open, so each
    /// ask reads the trips).
    /// </summary>
    Dictionary<string, List<(CharacterCold Carrier, ItemInstance Item)>>? _round;

    /// <summary>
    /// The operator fetch claims by source site and item record, tagged by fetcher, made once for a round of job checks (null: none is open, so each
    /// ask reads the live trips).
    /// </summary>
    Dictionary<(string Site, string Record), List<(CharacterCold Fetcher, int Units)>>? _fetchRound;

    /// <summary>
    /// Reads every trip's delivery load and fetch claim for the job checks that run on the workers, on the tick thread.
    /// </summary>
    public void BeginRound(World world)
    {
        _round = null;
        _fetchRound = null;

        bool fullLoads = world.FullHaulLoads;
        var loads = fullLoads ? new Dictionary<string, List<(CharacterCold, ItemInstance)>>(StringComparer.Ordinal) : null;
        Dictionary<(string Site, string Record), List<(CharacterCold, int)>>? fetches = null;
        var table = world.Characters;
        foreach (int i in table.Slots(ColdColumn.Operator))
        {
            if (loads is not null && Delivering(table, i) is { HaulSite: { } to } carrier && world.Machines.Find(to) is { } store)
            {
                if (!loads.TryGetValue(to, out var list)) loads[to] = list = [];
                foreach (var item in ProductionSystem.HaulLoad(world, carrier, store)) list.Add((carrier, item));
            }

            if (Fetching(table, i) is { HaulSite: { } from, HaulFetch: { } record } fetcher)
            {
                int units = ProductionSystem.FetchTripClaim(world, fetcher);
                if (units <= 0) continue;

                fetches ??= [];
                var key = (from, record);
                if (!fetches.TryGetValue(key, out var list)) fetches[key] = list = [];
                list.Add((fetcher, units));
            }
        }

        _round = loads;
        _fetchRound = fetches ?? [];
    }

    /// <summary>
    /// The round's checks are over.
    /// </summary>
    public void EndRound()
    {
        _round = null;
        _fetchRound = null;
    }

    /// <summary>
    /// The units of <paramref name="record"/> at <paramref name="site"/> that living operator fetches other than <paramref name="fetcher"/>'s own
    /// will take.
    /// </summary>
    public int FetchClaimed(World world, string site, string record, CharacterCold fetcher)
    {
        int total = 0;
        if (_fetchRound is { } round)
        {
            if (!round.TryGetValue((site, record), out var entries)) return 0;

            foreach (var (who, units) in entries)
                if (!ReferenceEquals(who, fetcher)) total += units;
            return total;
        }

        var table = world.Characters;
        foreach (int i in table.TaskSlots(CharacterTask.Operate))
        {
            if (Fetching(table, i) is { } cold && cold.HaulSite == site && cold.HaulFetch == record && !ReferenceEquals(cold, fetcher))
                total += ProductionSystem.FetchTripClaim(world, cold);
        }

        return total;
    }

    /// <summary>
    /// The loads others bring to <paramref name="store"/>, as <paramref name="by"/> sees them: none with the setting off, and never
    /// <paramref name="by"/>'s own load.
    /// </summary>
    public IReadOnlyList<ItemInstance> Loads(World world, Machine store, CharacterCold by, Deliveries? trips = null)
    {
        if (!world.FullHaulLoads) return [];
        if (_round is { } round)
        {
            if (!round.TryGetValue(store.Site, out var entries)) return [];

            var fromRound = new List<ItemInstance>(entries.Count);
            foreach (var (carrier, item) in entries)
            {
                if (!ReferenceEquals(carrier, by)) fromRound.Add(item);
            }

            return fromRound;
        }

        if (trips is not null) return trips.To(world, store, by);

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

    /// <summary>
    /// The character at <paramref name="slot"/> when it is a living operator currently fetching an input from its
    /// <see cref="CharacterCold.HaulSite"/>; else null.
    /// </summary>
    static CharacterCold? Fetching(CharacterTable table, int slot)
    {
        ref readonly var n = ref table.Next[slot];
        if (!n.Alive || (CharacterTask)n.Task != CharacterTask.Operate) return null;

        return table.Cold(slot) is { HaulSite: not null, HaulFetch: not null } cold ? cold : null;
    }
}
