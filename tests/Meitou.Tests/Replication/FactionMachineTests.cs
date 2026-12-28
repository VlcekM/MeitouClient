using Meitou.Data.Gameplay;
using Meitou.Simulation.Production;
using Meitou.Simulation.Replication;

namespace Meitou.Tests.Replication;

/// <summary>
/// Incremental machine picks respect both ownership and access tier.
/// </summary>
public class FactionMachineTests
{
    /// <summary>
    /// A coalition grants access to one machine of a foreign owner. Its private neighbour must stay hidden even when both change.
    /// </summary>
    [Fact]
    public void Sparse_changes_preserve_public_and_coalition_access_until_departure()
    {
        using var scene = new ReplicaScene();
        var world = scene.World;
        var production = world.SystemOf<ProductionSystem>()!;
        var faction = scene.First.Faction;
        int other = scene.Second.Faction.Index;
        var relations = world.Players.Relations!;

        // War overrides coalition standings, so only explicit coalition access applies.
        relations.SetTreaty(faction.Index, other, FactionTreaty.War);
        relations.SetCoalitions(new Dictionary<int, int> { [faction.Index] = 1, [other] = 1 });

        // Enough unchanged machines to exercise the sparse update path.
        int[] byOwner = [other, other, other, .. Enumerable.Repeat(faction.Index, 40)];
        var tiers = new AccessTier[byOwner.Length];
        tiers[0] = AccessTier.Public;
        tiers[1] = AccessTier.Coalition;
        var owners = MachineOwnership.Of(byOwner, tiers);
        var before = new MachineSnapshot[byOwner.Length];
        for (int i = 0; i < before.Length; i++) before[i] = new MachineSnapshot(i.ToString(), "machine", [], null, null, null, 0, 0, 1);

        var cache = new FactionPartCache();
        cache.NoteMachines(before, owners);
        var first = cache.KeepMachines(faction.Index, cache.FriendlyMachines(world, faction, production, owners));
        Assert.Equal(before.Length - 1, first.Count);

        var changed = before.ToArray();
        for (int i = 0; i < 3; i++) changed[i] = before[i] with { Operators = 1 };

        cache.NoteMachines(changed, owners);
        var next = cache.KeepMachines(faction.Index, cache.FriendlyMachines(world, faction, production, owners));
        Assert.Same(changed[0], next[0]);
        Assert.Same(changed[1], next[1]);
        Assert.Same(before[3], next[2]);
        Assert.Same(before[1], first[1]);
        Assert.Same(next, cache.FriendlyMachines(world, faction, production, owners));

        relations.ClearCoalitions();
        var after = cache.FriendlyMachines(world, faction, production, owners);
        Assert.Equal(before.Length - 2, after.Count);
        Assert.Same(changed[0], after[0]);
        Assert.Same(before[3], after[1]);
    }
}
