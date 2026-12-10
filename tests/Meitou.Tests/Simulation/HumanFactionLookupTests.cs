using System.Numerics;
using Meitou.Data;
using Meitou.Data.Gameplay;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The lookups a server keeps cheap with hundreds of human factions (docs/simulation.md "Server scaling", "Cores, status towns, ragdoll limbs"):
/// <see cref="PlayerRoster.Of"/>, which switches from a scan to a dictionary past eight factions, and <see cref="PopulationData.PlacedSitesOwnedBy"/>,
/// which keeps the towns of one side. Each is compared with the plain loop it replaces.
/// </summary>
public class HumanFactionLookupTests
{
    /// <summary>
    /// The faction index of the <paramref name="k"/>-th human faction: 1, 4, 7, ... so the indexes between are played by nobody.
    /// </summary>
    static int IndexOf(int k) => 3 * k + 1;

    /// <summary>
    /// A world whose roster holds <paramref name="count"/> human factions (the player's first), at the indexes of <see cref="IndexOf"/>.
    /// </summary>
    static SimWorld WorldOf(int count)
    {
        var world = SyntheticTown.World(1, 1);
        world.Player.Faction = IndexOf(0);
        for (int k = 1; k < count; k++) world.Players.AddFaction(IndexOf(k));

        return world;
    }

    /// <summary>
    /// The roster's answer by the plain scan <see cref="PlayerRoster.Of"/> replaced.
    /// </summary>
    static PlayerFaction? ByScan(PlayerRoster roster, int faction)
    {
        if (faction < 0) return null;

        return roster.Factions.FirstOrDefault(f => f.Index == faction);
    }

    /// <summary>
    /// Asserts <see cref="PlayerRoster.Of"/> equals the scan for every index from -2 to past the last faction.
    /// </summary>
    static void AssertMatchesScan(PlayerRoster roster, int count)
    {
        for (int faction = -2; faction <= IndexOf(count) + 2; faction++)
            Assert.Same(ByScan(roster, faction), roster.Of(faction));
    }

    /// <summary>
    /// With one to forty human factions, the ninth and later in the dictionary, <see cref="PlayerRoster.Of"/> finds each faction at its own index
    /// (the right object, not a neighbour), finds none at an index no one plays, at -1 or past the last, and still does after a faction moves to
    /// another index.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(12)]
    [InlineData(40)]
    public void A_human_faction_is_found_at_its_index_and_a_played_by_no_one_index_finds_none(int count)
    {
        using var world = WorldOf(count);
        var roster = world.Players;

        Assert.Equal(count, roster.Factions.Count);
        for (int k = 0; k < count; k++) Assert.Same(roster.Factions[k], roster.Of(IndexOf(k)));
        Assert.Null(roster.Of(-1));
        Assert.Null(roster.Of(0));
        Assert.Null(roster.Of(IndexOf(0) + 1));
        Assert.Null(roster.Of(IndexOf(count)));
        AssertMatchesScan(roster, count);

        var moved = roster.Factions[^1];
        int old = moved.Index;
        moved.Index = 1000;

        Assert.Same(moved, roster.Of(1000));
        Assert.Null(roster.Of(old));
        AssertMatchesScan(roster, count);
    }

    /// <summary>
    /// The factions of the towns <see cref="SiteFactions"/> placed: sites 0-11 in the order of the list, owned by humans (3: the player's, 5 and 7:
    /// clans), by NPC factions (0, 1, 2) and by none (-1).
    /// </summary>
    static readonly int[] SiteFactions = [0, 1, 2, 3, -1, 1, 5, 2, 0, 7, 3, 1];

    /// <summary>
    /// The data of the twelve towns, whose site indexes run backwards against their positions in <see cref="PopulationData.Sites"/>.
    /// </summary>
    static PopulationData TownsData()
    {
        var sites = SiteFactions.Select((_, position) => Site(SiteFactions.Length - 1 - position)).ToList();
        return new PopulationData { Db = new GameDatabase(), Sites = sites, Factions = [], SiteFactions = SiteFactions };
    }

    /// <summary>
    /// The placed town with site index <paramref name="index"/>.
    /// </summary>
    static TownSite Site(int index) =>
        new(index, new TownData { Id = $"town-{index}", Name = $"Town {index}", Type = TownType.Town }, new Vector3(index * 100, 300, 0),
            new ZoneCoordinate(index, 0));

    /// <summary>
    /// The positions of the towns of a side by the plain loop: owned by <paramref name="faction"/>, by the player, or by any human faction.
    /// </summary>
    static int[] ByFilter(PopulationData data, SimWorld world, int faction)
    {
        var positions = new List<int>();
        for (int position = 0; position < data.Sites.Count; position++)
        {
            int owner = SiteFactions[data.Sites[position].Index];
            bool human = owner == world.Player.Faction || world.Players.Factions.Any(f => f.Index == owner);
            if (owner == faction || human) positions.Add(position);
        }

        return [.. positions];
    }

    /// <summary>
    /// Asks for the towns of one side of several factions, in an order that makes the one-answer cache change its faction, and compares each answer
    /// with <see cref="ByFilter"/>.
    /// </summary>
    static void AssertTownsMatchFilter(PopulationData data, SimWorld world)
    {
        int[] factions = [1, 1, 2, 1, 0, 5, 7, 3, 4, 6, -1, 99, 2, 2];
        foreach (int faction in factions)
            Assert.Equal(ByFilter(data, world, faction), data.PlacedSitesOwnedBy(world, faction));
    }

    /// <summary>
    /// For several owners (NPC factions, a clan, the player's faction, one with no town, none, one out of range) the towns found are exactly the
    /// plain filter's: the owner's and every human faction's, as positions in the site list; and when another faction becomes human they are the
    /// filter's again, not the cached answer.
    /// </summary>
    [Fact]
    public void The_placed_towns_of_a_side_are_exactly_those_a_plain_filter_finds()
    {
        using var world = WorldOf(1);
        world.Player.Faction = 3;
        world.Players.AddFaction(5);
        world.Players.AddFaction(7);
        var data = TownsData();

        AssertTownsMatchFilter(data, world);

        world.Players.AddFaction(2);

        AssertTownsMatchFilter(data, world);
    }
}
