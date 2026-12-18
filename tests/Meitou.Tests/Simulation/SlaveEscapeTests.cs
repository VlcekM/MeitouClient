using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Kidnap;
using Meitou.Simulation.Movement;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// A slave runs once its masters are beaten or gone (<see cref="SlaveEscape"/>), but not while its master squad is only held out of the world for
/// the tick: a joining player making their characters, a frozen offline clan.
/// </summary>
public sealed class SlaveEscapeTests
{
    [Fact]
    public void A_slave_waits_while_its_masters_are_held_out_of_the_world()
    {
        using var world = World(out var master, out var slave);
        world.Characters.TryResolveNext(master.Leader, out int owner);

        world.Characters.Suspend(owner);
        world.Characters.BeginTick();
        SlaveEscape.Step(world);

        Assert.Equal(1, world.Characters.Cold(slave.Slot)!.SlaveState);
    }

    [Fact]
    public void A_slave_whose_masters_are_gone_escapes()
    {
        using var world = World(out var master, out var slave);
        master.Members.Clear();
        master.Members.Add(new CharacterId(4000, 3));

        SlaveEscape.Step(world);

        Assert.Equal(2, world.Characters.Cold(slave.Slot)!.SlaveState);
    }

    /// <summary>
    /// A master squad of one and its slave, both standing.
    /// </summary>
    static SimWorld World(out Squad master, out CharacterId slave)
    {
        var world = new SimWorld(new WorldSettings { Seed = 3, PublishSnapshots = false }, new OpenGroundWalkability((_, _) => 0));
        master = new Squad { Id = world.Squads.NextId(), TemplateId = "m", Faction = 5 };
        world.Squads.Add(master);
        var owner = world.Characters.Spawn(new CharacterHot { Position = Vector3.Zero, Health = 100 },
            new CharacterCold { Name = "Owner", Faction = 5, SquadId = master.Id }, 0);
        master.Members.Add(owner);
        master.Leader = owner;
        slave = world.Characters.Spawn(new CharacterHot { Position = new Vector3(10, 0, 0), Health = 100 },
            new CharacterCold { Name = "Slave", Faction = 0, SlaveState = 1, SlaveOwner = 5, SlaveMaster = master.Id }, 0);
        world.RunTicks(1);
        return world;
    }
}
