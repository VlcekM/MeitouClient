using Meitou.Simulation;
using Meitou.Simulation.Locks;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The cage list of the fixtures (<see cref="FixtureRegistry.Cages"/>, docs/simulation.md "Server scaling") and what is published from it
/// (<see cref="FixtureRegistry.CageSpots"/>): the cages a plain scan of every fixture finds, in registration order, as houses are added and taken
/// out and as cages fill and empty.
/// </summary>
public class CageIndexTests
{
    /// <summary>
    /// The spots a plain scan of every fixture publishes: each cage with its occupant when it is held there, none when it is free.
    /// </summary>
    static List<(string Id, string Record, int Owner, bool Locked, CharacterId Occupant, int Level)> PlainSpots(ScalingCages town) =>
    [
        .. town.PlainCages().Select(f => (f.Id, f.RecordId, f.Owner, f.Lock is { EffectivelyLocked: true },
                ScalingCages.IsHeld(town.World, f) ? f.Occupant : CharacterId.None, f.Lock?.Level ?? 0))
    ];

    /// <summary>
    /// The spots the registry publishes.
    /// </summary>
    static List<(string Id, string Record, int Owner, bool Locked, CharacterId Occupant, int Level)> PublishedSpots(ScalingCages town) =>
    [
        .. town.World.Fixtures.CageSpots(town.World.Characters).Select(s => (s.Id, s.Record, s.Owner, s.Locked, s.Occupant, s.Level))
    ];

    /// <summary>
    /// Asserts the cage list is the scan's cages (the same fixtures, in the same order) and the published spots are the scan's spots.
    /// </summary>
    static void AssertMatchesScan(ScalingCages town)
    {
        Assert.Equal(town.PlainCages(), town.World.Fixtures.Cages);
        Assert.Equal(PlainSpots(town), PublishedSpots(town));
    }

    /// <summary>
    /// Houses with cages and a chest are added, one is taken out and put back: after each step the cage list holds exactly the cages among the
    /// fixtures, the chest in none, in the order they were registered (the house put back last).
    /// </summary>
    [Fact]
    public void The_cage_list_follows_houses_added_and_taken_out()
    {
        using var town = new ScalingCages();
        Assert.Empty(town.World.Fixtures.Cages);

        var first = ScalingCages.House("house-a", 2, 0);
        town.Add(first);
        town.Add(ScalingCages.House("house-b", 3, 500));

        AssertMatchesScan(town);
        Assert.Equal(5, town.World.Fixtures.Cages.Count);
        Assert.True(town.World.Fixtures.All.Count > 5, "the chests are fixtures that are no cage");

        town.Remove(first);

        AssertMatchesScan(town);
        Assert.Equal(3, town.World.Fixtures.Cages.Count);

        town.Add(first);

        AssertMatchesScan(town);
        Assert.Equal(["house-b-cage0", "house-b-cage1", "house-b-cage2", "house-a-cage0", "house-a-cage1"], town.World.Fixtures.Cages.Select(f => f.Id));
    }

    /// <summary>
    /// Cages fill and empty: a prisoner put in, one let out (the cage still naming it, so it is free), a stale occupant that is no longer alive, a
    /// cage changing owner and an occupant put in another cage; the published spots follow the scan's after each, the occupied ones showing their
    /// prisoner and the free ones none.
    /// </summary>
    [Fact]
    public void The_published_spots_follow_cages_filling_and_emptying()
    {
        using var town = new ScalingCages();
        town.Add(ScalingCages.House("house-a", 2, 0));
        town.Add(ScalingCages.House("house-b", 3, 500));
        var cages = town.World.Fixtures.Cages;
        var prisoners = Enumerable.Range(0, 4).Select(k => ScalingCrowd.Spawn(town.World, k * 10, 0, faction: 1)).ToList();
        AssertMatchesScan(town);

        town.Imprison(cages[0], prisoners[0]);
        town.Imprison(cages[3], prisoners[1]);

        AssertMatchesScan(town);
        Assert.Equal([prisoners[0], CharacterId.None, CharacterId.None, prisoners[1], CharacterId.None], PublishedSpots(town).Select(s => s.Occupant));

        ScalingCages.Release(town.World, prisoners[0]);

        AssertMatchesScan(town);
        Assert.All(PublishedSpots(town).Take(1), spot => Assert.Equal(CharacterId.None, spot.Occupant));

        town.World.Characters.Remove(prisoners[1]);
        cages[4].Owner = 3;
        town.Imprison(cages[1], prisoners[2]);
        town.Imprison(cages[2], prisoners[3]);

        AssertMatchesScan(town);
        Assert.Equal([CharacterId.None, prisoners[2], prisoners[3], CharacterId.None, CharacterId.None], PublishedSpots(town).Select(s => s.Occupant));
    }
}
