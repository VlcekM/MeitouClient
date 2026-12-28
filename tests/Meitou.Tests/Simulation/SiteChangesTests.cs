using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Structural consumers may skip revisions, overlap progress publishes and encounter a removed id registered to a new site.
/// </summary>
public class SiteChangesTests
{
    /// <summary>
    /// A standing house in the synthetic jail town, or another building from the same data.
    /// </summary>
    static BuildSite Site(string id, string record = "52-a") =>
        new() { Id = id, Record = record, Materials = [], Complete = true };

    /// <summary>
    /// Readers see only the final state of an id, in current site order, without consuming another reader's history.
    /// </summary>
    [Fact]
    public void Independent_reads_survive_publish_removal_and_id_reuse()
    {
        var reg = new BuildingRegistry();
        var slow = new SiteChanges();
        var fast = new SiteChanges();
        var house = Site("house");
        var shed = Site("shed");
        reg.Add(house);
        reg.Add(shed);

        // A sparse edit resolves and sorts only changed sites. The replacement id arrives before the older shed.
        for (int i = 0; i < 3; i++) reg.Add(Site($"untouched-{i}"));

        long order = reg.OrderOf(shed);
        Assert.False(slow.Read(reg));
        Assert.False(fast.Read(reg));

        reg.Remove(house);
        Assert.True(fast.Read(reg));
        Assert.Contains(house.Id, fast.Ids);
        Assert.Empty(fast.Sites);

        var replacement = Site("house");
        reg.Add(replacement);
        shed.Outside = true;
        reg.Move(shed, Vector3.One, Quaternion.Identity);
        reg.ForgetTouched();

        Assert.True(slow.Read(reg));
        Assert.Equal(new[] { shed, replacement }, slow.Sites);
        Assert.True(fast.Read(reg));
        Assert.Equal(slow.Sites, fast.Sites);
        Assert.False(reg.IsCurrent(house));
        Assert.True(reg.IsCurrent(replacement));
        Assert.Equal(order, reg.OrderOf(shed));

        reg.Touch(shed);
        Assert.True(fast.Read(reg));
        Assert.Empty(fast.Sites);
    }

    /// <summary>
    /// Missing history always requests a new baseline. A subsequent ordinary change is incremental again.
    /// </summary>
    [Fact]
    public void Overflow_bulk_edits_and_registry_replacement_require_a_full_read()
    {
        var reg = new BuildingRegistry();
        var changes = new SiteChanges();
        var house = Site("house");
        reg.Add(house);
        Assert.False(changes.Read(reg));

        for (int i = 0; i <= SiteJournal.Capacity; i++) house.Complete = !house.Complete;
        Assert.False(changes.Read(reg));

        house.Destroyed = true;
        Assert.True(changes.Read(reg));
        Assert.Same(house, Assert.Single(changes.Sites));

        reg.Changed();
        Assert.False(changes.Read(reg));
        Assert.False(changes.Read(new BuildingRegistry()));
    }

    /// <summary>
    /// Hibernation and an upgrade keep door state. A separate public fixture removal gets picked up at the next building revision.
    /// </summary>
    [Fact]
    public void Door_state_survives_incremental_reconciliation()
    {
        var upgrade = SyntheticTown.Rec("90-d", FcsRecordType.Building, "Larger house");
        upgrade.References["doors"] = [SyntheticTown.Ref("51-a")];
        var data = ArrestTests.Town([upgrade]);
        using var world = new SimWorld(new WorldSettings { Seed = 1 }, new OpenGroundWalkability(SyntheticTown.Ground), [new PopulationSystem(data)]);
        var sync = new PlayerBuildingFixtures();
        var reg = world.Buildings;
        var house = Site("home");
        reg.Add(house);
        sync.Sync(world);
        world.Fixtures.OfBuilding(house.Id)[0].Lock!.Locked = true;

        reg.SetHibernated(house, true);
        sync.Sync(world);
        Assert.Empty(world.Fixtures.OfBuilding(house.Id));

        reg.SetHibernated(house, false);
        sync.Sync(world);
        Assert.True(world.Fixtures.OfBuilding(house.Id)[0].Lock!.Locked);

        house.Record = upgrade.StringId;
        reg.ChangedSite(house);
        sync.Sync(world);
        Assert.True(Assert.Single(world.Fixtures.OfBuilding(house.Id)).Lock!.Locked);

        world.Fixtures.Unregister(house.Id);
        reg.Add(Site("other"));
        sync.Sync(world);
        Assert.Single(world.Fixtures.OfBuilding(house.Id));

        reg.Remove(house);
        sync.Sync(world);
        Assert.Empty(world.Fixtures.OfBuilding(house.Id));
    }

    /// <summary>
    /// Swaps, carrier moves and removal preserve the order and transform of posts a fresh full scan would find.
    /// </summary>
    [Fact]
    public void Patched_turrets_match_a_full_scan()
    {
        var fn = SyntheticTown.Rec("90-turret", FcsRecordType.BuildingFunctionality, "Turret");
        fn.Ints["function"] = ObjectRanges.TurretFunction;
        var tower = SyntheticTown.Rec("91-turret", FcsRecordType.Building, "Tower");
        tower.References["functionality"] = [SyntheticTown.Ref(fn.StringId)];
        var db = ArrestTests.Town([fn, tower]).Db;
        using var world = new SimWorld(new WorldSettings { Seed = 1 }, new OpenGroundWalkability(SyntheticTown.Ground), []);
        var reg = world.Buildings;
        var first = Site("first");
        var second = Site("second", tower.StringId);
        reg.Add(first);
        reg.Add(second);
        var posts = new PlacedTurrets();
        posts.Refresh(world, db);
        Assert.Same(second, Assert.Single(posts.All).Site);

        var unchanged = posts.All;
        reg.Add(Site("unrelated"));
        posts.Refresh(world, db);
        Assert.Same(unchanged, posts.All);

        first.Record = tower.StringId;
        reg.ChangedSite(first);
        posts.Refresh(world, db);
        Assert.Equal(new[] { first, second }, posts.All.Select(e => e.Site));

        reg.Move(first, Vector3.UnitX, Quaternion.Identity);
        reg.Remove(second);
        posts.Refresh(world, db);
        var clean = new PlacedTurrets();
        clean.Refresh(world, db);
        Assert.Equal(clean.All, posts.All);
        Assert.Equal(Vector3.UnitX, Assert.Single(posts.All).Post.Position);
    }
}
