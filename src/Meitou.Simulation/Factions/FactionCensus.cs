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
    /// The squads the faction leads, in order (<see cref="SquadManagement.LedSquads(World, PlayerFaction)"/>).
    /// </summary>
    public IEnumerable<Squad> LedSquads => PlayerSquads.Where(static s => !s.Independent);

    /// <summary>
    /// The squads the faction does not lead, in order.
    /// </summary>
    public IEnumerable<Squad> IndependentSquads => PlayerSquads.Where(static s => s.Independent);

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
    /// The census of <paramref name="factions"/>, by faction. When supplied, fills <paramref name="slots"/> for these factions and their
    /// tactical allies, including allies without a seat in this send.
    /// </summary>
    public static Dictionary<PlayerFaction, FactionCensus> Of(
        World world, IEnumerable<PlayerFaction> factions, Dictionary<int, List<int>>? slots = null)
    {
        var counted = factions.Distinct().ToDictionary(static f => f, static _ => new FactionCensus());

        CountSquads(world, counted);
        if (slots is not null)
        {
            PrepareSlots(world, counted.Keys, slots);
            foreach (var (faction, census) in counted) census.Slots = slots[faction.Index];
        }

        CountHeads(world, counted, slots);

        return counted;
    }

    /// <summary>
    /// Only factions in this send need their tutorial slots. The map also reads their allies' slots.
    /// </summary>
    static void PrepareSlots(World world, IReadOnlyCollection<PlayerFaction> factions, Dictionary<int, List<int>> slots)
    {
        slots.Clear();
        slots.EnsureCapacity(factions.Count);

        var relations = world.SystemOf<Population.PopulationSystem>()?.Data?.Relations;
        foreach (var faction in factions)
        {
            slots.TryAdd(faction.Index, []);
            if (relations is null) continue;

            foreach (int ally in relations.TacticalAlliesOf(faction.Index))
            {
                if (!slots.ContainsKey(ally)) slots.Add(ally, []);
            }
        }
    }

    /// <summary>
    /// Sorts each faction's squads out of the world's.
    /// </summary>
    static void CountSquads(World world, Dictionary<PlayerFaction, FactionCensus> counted)
    {
        var byIndex = new Dictionary<int, List<Squad>>();
        foreach (var (faction, census) in counted)
        {
            if (faction.Exists) byIndex[faction.Index] = census.PlayerSquads;
        }

        SquadManagement.SortOut(world, byIndex);
    }

    /// <summary>
    /// Groups slots present in either state for the map and tutorial. Only living players in the current state count toward the census.
    /// </summary>
    static void CountHeads(World world, Dictionary<PlayerFaction, FactionCensus> counted, Dictionary<int, List<int>>? slots)
    {
        var table = world.Characters;
        foreach (int i in table.Slots(ColdColumn.Player))
        {
            bool alive = table.Next[i].Alive;
            if (!alive && (slots is null || !table.Previous[i].Alive)) continue;
            if (table.Cold(i) is not { IsPlayer: true } cold) continue;

            var faction = world.Players.OfOrFirst(cold);
            if (slots is not null && slots.TryGetValue(faction.Index, out var list)) list.Add(i);

            if (!SquadManagement.IsHead(alive, cold) || !counted.TryGetValue(faction, out var census)) continue;

            census.Heads++;
            if (SquadManagement.IsCapped(world, cold)) census.Capped++;
        }
    }
}
