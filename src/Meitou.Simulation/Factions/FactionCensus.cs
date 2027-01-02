using Meitou.Simulation.Player;

namespace Meitou.Simulation.Factions;

/// <summary>
/// What a publish counts of the squads and characters for each human faction it publishes views of (<see cref="World.FactionViewsOf"/>): the player's
/// squads in order (<see cref="SquadManagement.PlayerSquads(World, PlayerFaction)"/>), the characters alive and those the faction size cap counts
/// (<see cref="SquadManagement.FactionHeads(World, PlayerFaction)"/>, <see cref="SquadManagement.CappedHeads(World, PlayerFaction)"/>). Made for any
/// number of factions from the squad registry's faction index and one pass over the player characters.
/// </summary>
internal sealed class FactionCensus
{
    /// <summary>
    /// The faction's own squads in order (<see cref="SquadManagement.PlayerSquads(World, PlayerFaction)"/>).
    /// </summary>
    public List<Squad> PlayerSquads { get; } = [];

    /// <summary>
    /// The faction's characters alive (<see cref="SquadManagement.FactionHeads(World, PlayerFaction)"/>).
    /// </summary>
    public int Heads { get; private set; }

    /// <summary>
    /// The faction's characters the size cap counts (<see cref="SquadManagement.CappedHeads(World, PlayerFaction)"/>).
    /// </summary>
    public int Capped { get; private set; }

    /// <summary>
    /// The faction's player slots present in either state when this batch groups them for map and tutorial views.
    /// </summary>
    internal IReadOnlyList<int>? Slots { get; private set; }

    /// <summary>
    /// The census of <paramref name="factions"/>, owned by the caller. When supplied, fills <paramref name="slots"/> for these factions and
    /// their allies. A send keeps its own <see cref="Batch"/> instead.
    /// </summary>
    public static Dictionary<PlayerFaction, FactionCensus> Of(
        World world, IEnumerable<PlayerFaction> factions, Dictionary<int, List<int>>? slots = null)
    {
        if (slots is not null) return new Batch(slots).Recount(world, factions);

        var counted = new Dictionary<PlayerFaction, FactionCensus>();
        Count(world, factions, counted, null);

        return counted;
    }

    /// <summary>
    /// Groups each distinct faction once, retaining the first request's order.
    /// </summary>
    static void Count(World world, IEnumerable<PlayerFaction> factions, Dictionary<PlayerFaction, FactionCensus> counted, Batch? batch)
    {
        if (factions.TryGetNonEnumeratedCount(out int count)) counted.EnsureCapacity(count);

        var squads = batch?.Squads ?? [];
        foreach (var faction in factions)
        {
            if (counted.ContainsKey(faction)) continue;

            var census = batch?.Next() ?? new FactionCensus();
            counted.Add(faction, census);
            if (faction.Exists) squads[faction.Index] = census.PlayerSquads;
        }

        SquadManagement.SortOut(world, squads);
        if (batch is null) CountHeads(world, counted);
        else batch.PrepareSlots(world);
    }

    /// <summary>
    /// Per-world scratch for the tick thread and its joined view workers. No published view retains a census or slot list. Membership follows the
    /// player slots in the current world, while the result rows follow the largest simultaneous batch.
    /// </summary>
    internal sealed class Batch(Dictionary<int, List<int>>? slots = null)
    {
        /// <summary>
        /// Counters with their squad lists in request order, reused across batches.
        /// </summary>
        readonly List<FactionCensus> _rows = [];

        /// <summary>
        /// One reusable slot list per distinct faction or ally requested together.
        /// </summary>
        readonly List<List<int>> _lists = [];

        /// <summary>
        /// The census by faction for this batch.
        /// </summary>
        readonly Dictionary<PlayerFaction, FactionCensus> _counted = [];

        /// <summary>
        /// All player slots in table order per faction. Suspended and dead characters stay indexed so they can be checked at read time.
        /// </summary>
        readonly Dictionary<PlayerFaction, List<int>> _players = [];

        /// <summary>
        /// NPC turnover, changing recipients and a different set of allies leave player membership intact.
        /// </summary>
        (long Epoch, long Players, int Roster) _membership;

        /// <summary>
        /// The squads to sort for each existing faction in this batch.
        /// </summary>
        internal Dictionary<int, List<Squad>> Squads { get; } = [];

        /// <summary>
        /// The player slots for map and tutorial views, including allies without a seat in the send.
        /// </summary>
        internal Dictionary<int, List<int>> Slots { get; } = slots ?? [];

        /// <summary>
        /// Releases the previous batch's faction and squad references before assigning its rows again.
        /// </summary>
        internal Dictionary<PlayerFaction, FactionCensus> Recount(World world, IEnumerable<PlayerFaction> factions)
        {
            foreach (var census in _counted.Values)
            {
                census.PlayerSquads.Clear();
                census.Heads = 0;
                census.Capped = 0;
                census.Slots = null;
            }

            _counted.Clear();
            Squads.Clear();
            Slots.Clear();
            Count(world, factions, _counted, this);

            return _counted;
        }

        /// <summary>
        /// The next empty census row.
        /// </summary>
        internal FactionCensus Next()
        {
            if (_counted.Count == _rows.Count) _rows.Add(new FactionCensus());

            return _rows[_counted.Count];
        }

        /// <summary>
        /// Only factions in this send need their tutorial slots. The map also reads their allies' slots.
        /// </summary>
        internal void PrepareSlots(World world)
        {
            Slots.EnsureCapacity(_counted.Count);
            var relations = world.SystemOf<Population.PopulationSystem>()?.Data?.Relations;
            foreach (var (faction, census) in _counted)
            {
                census.Slots = SlotsFor(faction.Index);
                if (relations is null) continue;

                foreach (int ally in relations.TacticalAlliesOf(faction.Index)) SlotsFor(ally);
            }

            var table = world.Characters;
            var membership = (world.Epoch, table.PlayerVersion, world.Players.Version);
            if (_membership != membership)
            {
                GroupPlayers(world);
                _membership = membership;
            }

            foreach (var (faction, members) in _players)
            {
                if (!Slots.TryGetValue(faction.Index, out var slots)) continue;

                var census = _counted.GetValueOrDefault(faction);
                foreach (int i in members)
                {
                    bool alive = table.Next[i].Alive;
                    if (alive || table.Previous[i].Alive) slots.Add(i);
                    census?.CountHead(world, alive, table.Cold(i)!);
                }
            }
        }

        /// <summary>
        /// Rebuild after a player joins, leaves, changes sides or the roster remaps a faction.
        /// </summary>
        void GroupPlayers(World world)
        {
            foreach (var list in _players.Values) list.Clear();

            var table = world.Characters;
            var factions = table.FactionColumn;
            foreach (int i in table.Slots(ColdColumn.Player))
            {
                var faction = world.Players.OfOrFirst(factions[i]);
                if (!_players.TryGetValue(faction, out var list)) _players.Add(faction, list = []);
                list.Add(i);
            }

            foreach (var (faction, list) in _players)
            {
                if (list.Count == 0) _players.Remove(faction);
            }
        }

        /// <summary>
        /// Assigns a cleared slot list on first request, including when an ally precedes its own faction.
        /// </summary>
        List<int> SlotsFor(int index)
        {
            if (Slots.TryGetValue(index, out var existing)) return existing;

            if (Slots.Count == _lists.Count) _lists.Add([]);
            var list = _lists[Slots.Count];
            list.Clear();
            Slots.Add(index, list);

            return list;
        }
    }

    /// <summary>
    /// A one-off count outside a replication batch needs no persistent membership or ally lists.
    /// </summary>
    static void CountHeads(World world, Dictionary<PlayerFaction, FactionCensus> counted)
    {
        var table = world.Characters;
        foreach (int i in table.Slots(ColdColumn.Player))
        {
            if (!table.Next[i].Alive || table.Cold(i) is not { IsPlayer: true } cold) continue;
            if (counted.TryGetValue(world.Players.OfOrFirst(cold), out var census)) census.CountHead(world, true, cold);
        }
    }

    /// <summary>
    /// Life and a mod's exemption for the current squad can change without a membership change.
    /// </summary>
    void CountHead(World world, bool alive, CharacterCold cold)
    {
        if (!SquadManagement.IsHead(alive, cold)) return;

        Heads++;
        if (SquadManagement.IsCapped(world, cold)) Capped++;
    }
}
