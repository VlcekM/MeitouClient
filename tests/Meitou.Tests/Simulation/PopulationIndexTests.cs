using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Population work on the server keeps the same ordered membership through transfers, removals and parallel sight checks.
/// </summary>
public class PopulationIndexTests
{
    /// <summary>
    /// A transfer can temporarily leave a squad filed at two sites. Clearing a temporary list leaves both filings alone.
    /// </summary>
    [Fact]
    public void Wild_sites_follow_arrivals_transfers_and_the_last_departure()
    {
        var index = new WildSquadSites();
        var later = new SiteSquads(index, 9);
        var earlier = new SiteSquads(index, 2);
        var temporary = new SiteSquads(null, -1);

        later.Add(4);
        earlier.Add(4);
        earlier.Add(5);
        earlier.Add(4);
        temporary.Add(4);
        temporary.Clear();
        Assert.Equal(new[] { 2, 9 }, index.Of(4));

        earlier.Remove(4);
        Assert.Equal(new[] { 5, 4 }, earlier);
        Assert.Equal(new[] { 2, 9 }, index.Of(4));

        earlier.Clear();
        Assert.Equal(9, Assert.Single(index.Of(4)));
        Assert.Empty(index.Of(5));

        later.RemoveAt(0);
        Assert.Empty(index.Of(4));
    }

    /// <summary>
    /// The current slice stays stable through a mutation. The next selection sees same-id replacements, removals and arrivals.
    /// </summary>
    [Fact]
    public void Platoon_slices_preserve_registry_order_until_the_next_selection()
    {
        var registry = new PlatoonRegistry();
        var slices = new PlatoonSlices();
        int stride = TickPhases.ServerSquadSlices;
        var first = Patrol(0);
        var second = Patrol(stride);

        registry.Add(second);
        registry.Add(Patrol(1));
        registry.Add(first);
        var current = slices.Of(registry, 0);
        Assert.Equal(1, Assert.Single(slices.Of(registry, 1)).Id);

        var replacement = Patrol(0);
        registry.Add(replacement);
        Assert.Equal(new[] { first, second }, current);
        Assert.Same(replacement, slices.Of(registry, 0)[0]);

        registry.Remove(stride);
        Assert.Same(replacement, Assert.Single(slices.Of(registry, 0)));
    }

    /// <summary>
    /// A registry member with an explicit id.
    /// </summary>
    static Platoon Patrol(int id) => new() { Id = id, Origin = -1, TemplateId = "patrol", Key = 1 };

    /// <summary>
    /// Enough pairs to dispatch multiple jobs. Each player stands next to one other faction, well outside every other pair's range.
    /// </summary>
    [Fact]
    public void Parallel_meetings_apply_in_player_order_and_skip_already_known_neighbours()
    {
        var settings = new WorldSettings { Seed = 1, Threads = 4, PublishSnapshots = false };
        using var world = new SimWorld(settings, new OpenGroundWalkability((_, _) => 0), []);
        world.Player.Faction = 0;
        for (int i = 1; i <= 32; i++)
        {
            var hot = new CharacterHot { Position = new Vector3(4000 * i, 0, 0), Health = 100 };
            world.Characters.Spawn(hot, new CharacterCold { IsPlayer = true, Faction = 0 }, 0);
            world.Characters.Spawn(hot, new CharacterCold { Faction = i }, 0);
        }

        world.RunTicks(1);
        var pass = new FactionsMet();
        pass.Run(world, null, null, 1);
        var known = world.Player.KnownFactions;
        Assert.Equal(Enumerable.Range(1, 32), known.ToArray());

        pass.Run(world, null, null, 1);
        Assert.Same(known, world.Player.KnownFactions);
    }
}