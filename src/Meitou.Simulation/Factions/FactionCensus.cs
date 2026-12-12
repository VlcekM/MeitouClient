using Meitou.Simulation.Player;

namespace Meitou.Simulation.Factions;

/// <summary>
/// What a publish counts of the squads and characters for each human faction it publishes views of (<see cref="World.FactionViewsOf"/>): the player's
/// squads in order (<see cref="SquadManagement.PlayerSquads(World, PlayerFaction)"/>), the characters alive and those the faction size cap counts
/// (<see cref="SquadManagement.FactionHeads(World, PlayerFaction)"/>, <see cref="SquadManagement.CappedHeads(World, PlayerFaction)"/>). Made for any
/// number of factions in one pass over the squads and one over the characters, with the same predicates, where asking each faction alone scans both
/// for every faction and every figure.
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
    /// The census of <paramref name="factions"/>, by faction.
    /// </summary>
    public static Dictionary<PlayerFaction, FactionCensus> Of(World world, IEnumerable<PlayerFaction> factions)
    {
        var counted = factions.Distinct().ToDictionary(static f => f, static _ => new FactionCensus());

        CountSquads(world, counted);
        CountHeads(world, counted);

        return counted;
    }

    /// <summary>
    /// Sorts each faction's squads out of the world's.
    /// </summary>
    static void CountSquads(World world, Dictionary<PlayerFaction, FactionCensus> counted)
    {
        var byIndex = new Dictionary<int, (PlayerFaction Faction, FactionCensus Census)>();
        foreach (var (faction, census) in counted)
        {
            if (faction.Exists) byIndex[faction.Index] = (faction, census);
        }

        foreach (var squad in world.Squads.All)
        {
            if (byIndex.TryGetValue(squad.Faction, out var found) && SquadManagement.Mine(found.Faction, squad)) found.Census.PlayerSquads.Add(squad);
        }

        foreach (var census in counted.Values) SquadManagement.InOrder(census.PlayerSquads);
    }

    /// <summary>
    /// Counts each faction's characters.
    /// </summary>
    static void CountHeads(World world, Dictionary<PlayerFaction, FactionCensus> counted)
    {
        int length = world.Characters.Next.Length;

        for (int i = 0; i < length; i++)
        {
            if (SquadManagement.HeadOf(world, i, out var cold) is not { } faction || !counted.TryGetValue(faction, out var census)) continue;

            census.Heads++;
            if (SquadManagement.IsCapped(world, cold!)) census.Capped++;
        }
    }
}
