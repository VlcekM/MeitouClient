using Meitou.Simulation;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Squad-local ageing and cleanup, including crossing the crowding threshold, clan flags and removal history gaps.
/// </summary>
public class SquadMemoryDeadlineTests
{
    /// <summary>
    /// A world with an explicit player faction and no simulation systems.
    /// </summary>
    static SimWorld Create()
    {
        var world = new SimWorld(new WorldSettings { Seed = 1, Threads = 1, PublishSnapshots = false }, new OpenGroundWalkability((_, _) => 0));
        world.Player.Faction = 7;
        world.GameHours = 0;
        return world;
    }

    /// <summary>
    /// A later write on a split squad only delays its own expiry. Another member's tag can keep TEMP_ENEMY active.
    /// </summary>
    [Fact]
    public void SplitAndRefreshKeepIndependentFadeTimes()
    {
        using var world = Create();
        var memory = new SquadMemory();
        var a = world.Characters.Spawn(default, new CharacterCold { Faction = 2 }, 0);
        var b = world.Characters.Spawn(default, new CharacterCold { Faction = 2 }, 0);
        memory.Flag(world, 1, a, MemoryTag.TempEnemy);
        memory.Flag(world, 1, b, MemoryTag.TempEnemy);
        memory.Copy(1, 2);

        world.GameHours = 6.99;
        memory.Age(world);
        Assert.True(memory.AnyTempEnemy(1));
        memory.Remember(world, 2, b, MemoryTag.Friendly);

        world.GameHours = 7;
        memory.Age(world);
        Assert.False(memory.AnyTempEnemy(1));
        Assert.False(memory.HasShort(world, 2, a, MemoryTag.TempEnemy));
        Assert.True(memory.AnyTempEnemy(2));

        world.GameHours = 14;
        memory.Age(world);
        Assert.False(memory.AnyTempEnemy(2));
        Assert.Equal(1u << MemoryTag.Friendly, memory.Find(world, 2, b)!.Long);
    }

    /// <summary>
    /// Age all overdue entries against the count at the start of the pass, even when removing one would uncrowd the squad.
    /// </summary>
    [Fact]
    public void NewlyCrowdedSquadForgetsEveryOverdueEntryTogether()
    {
        using var world = Create();
        var memory = new SquadMemory();
        var data = new SquadMemoryData();
        for (int i = 39; i >= 0; i--) data.Entries.Add(new(new CharacterId(i, 1), 0, 1, 0));
        memory.Restore(1, data);

        world.GameHours = 49;
        memory.Age(world);
        Assert.Equal(40, memory.Snapshot(1)!.Entries.Count);

        var recent = new SquadMemoryData.Item(new CharacterId(40, 1), 48, 1, 0);
        memory.Restore(1, new SquadMemoryData { Entries = { recent } });
        memory.Age(world);
        Assert.Equal(recent, Assert.Single(memory.Snapshot(1)!.Entries));
    }

    /// <summary>
    /// One earlier player entry and forty NPC entries all expiring together.
    /// </summary>
    static CharacterCold RestoreCrowded(SimWorld world, SquadMemory memory, double time)
    {
        var cold = new CharacterCold { Faction = world.Player.Faction };
        var hero = world.Characters.Spawn(default, cold, 0);
        var data = new SquadMemoryData { Entries = { new(hero, 0, 1, 0) } };
        for (int i = 1; i <= 40; i++) data.Entries.Add(new(new CharacterId(i, 1), time, 1, 0));
        memory.Restore(1, data);

        return cold;
    }

    /// <summary>
    /// An expired but protected entry must survive a clock rewind, then expire when the player leaves the faction.
    /// </summary>
    [Fact]
    public void ProtectedEntryRemainsScheduledThroughClockRewind()
    {
        using var world = Create();
        var memory = new SquadMemory();
        var cold = RestoreCrowded(world, memory, 48);

        world.GameHours = 49;
        memory.Age(world);
        Assert.Equal(41, memory.Snapshot(1)!.Entries.Count);

        world.GameHours = 48.99;
        cold.Faction = 2;
        memory.Age(world);
        Assert.Equal(41, memory.Snapshot(1)!.Entries.Count);

        world.GameHours = 49;
        memory.Age(world);
        Assert.Equal(40, memory.Snapshot(1)!.Entries.Count);
    }

    /// <summary>
    /// A character losing protection on the same pass that its squad's other entries expire is removed once, alongside the full batch.
    /// </summary>
    [Fact]
    public void ProtectionEndsWithAnotherExpiryInTheSameSquad()
    {
        using var world = Create();
        var memory = new SquadMemory();
        var cold = RestoreCrowded(world, memory, 1);

        world.GameHours = 49;
        memory.Age(world);
        Assert.Equal(41, memory.Snapshot(1)!.Entries.Count);

        cold.Faction = 2;
        world.GameHours = 50;
        memory.Age(world);
        Assert.True(memory.IsEmpty);
    }

    /// <summary>
    /// A removed squad and its queued work disappear together. A gap in the removal ring still cleans faction-only memories.
    /// </summary>
    [Fact]
    public void RemovalPrunesCharactersAndFactionOnlyFlags()
    {
        using var world = Create();
        var memory = new SquadMemory();
        var data = new SquadMemoryData { TempAlly = true };
        data.Others.Add(new(3, new SquadMemoryData.Item(CharacterId.None, 0, 1, 1), true));
        data.Others.Add(new(1, null, true));
        world.Squads.Add(new Squad { Id = 1, TemplateId = "a" });
        world.Squads.Add(new Squad { Id = 2, TemplateId = "b" });
        memory.Restore(1, data);
        memory.Copy(1, 2);
        memory.PruneRemovedSquads(world);

        world.Squads.Remove(1);
        memory.PruneRemovedSquads(world);
        world.GameHours = 7;
        memory.Age(world);
        Assert.Null(memory.Snapshot(1));
        var held = memory.Take(2)!;
        Assert.True(held.TempAlly);
        Assert.Equal(1, held.Others[0].Faction);
        Assert.Equal(0u, held.Others[1].Entry!.Value.Short);
        Assert.True(memory.IsEmpty);

        memory.Restore(2, held);
        memory.PruneRemovedSquads(world);
        world.Squads.Remove(2);
        for (int i = 3; i < 303; i++)
        {
            world.Squads.Add(new Squad { Id = i, TemplateId = "other" });
            world.Squads.Remove(i);
        }

        memory.PruneRemovedSquads(world);
        Assert.True(memory.IsEmpty);
    }
}
