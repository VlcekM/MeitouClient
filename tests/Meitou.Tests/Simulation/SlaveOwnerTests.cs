using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Tests.Combat;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// A slave's owner character (docs/modding.md "Slave owners", docs/simulation.md "Escape far from the owner"): the original's owner handle names a
/// character; Meitou's stand-in without one is the master squad's leader.
/// </summary>
public class SlaveOwnerTests
{
    /// <summary>
    /// A world with no systems and one master squad of a leader and a member, plus a slave obeying that squad.
    /// </summary>
    sealed class Scene : IDisposable
    {
        public SimWorld World { get; } = new(new WorldSettings { PublishSnapshots = false }, new OpenGroundWalkability((_, _) => 150), []);
        public Squad Masters { get; }
        public CharacterId Leader { get; }
        public CharacterId Overseer { get; }
        public CharacterId Slave { get; }

        public Scene()
        {
            Masters = NewSquad(1);
            Leader = Member(Masters, new Vector3(1000, 150, 1000));
            Overseer = Member(Masters, new Vector3(1100, 150, 1000));
            Slave = Member(NewSquad(2), new Vector3(1200, 150, 1000));
            World.RunTick();
            FixtureRegistry.Enslave(World, Cold(Slave), Masters.Faction, Masters.Id);
        }

        public CharacterCold Cold(CharacterId id) => World.Characters.Cold(id.Slot)!;

        public CharacterId Owner => FixtureRegistry.SlaveOwnerOf(World, Cold(Slave));

        public Squad NewSquad(int faction)
        {
            var squad = new Squad { Id = World.Squads.NextId(), TemplateId = "t", Faction = faction };
            World.Squads.Add(squad);
            return squad;
        }

        CharacterId Member(Squad squad, Vector3 at)
        {
            var cold = new Combatant { Name = "member" }.MakeCold();
            cold.SquadId = squad.Id;
            cold.Faction = squad.Faction;
            var id = World.Characters.Spawn(new CharacterHot { Position = at, Health = 100, MaxSpeed = 60, WalkSpeed = 15 }, cold, World.Tick);
            squad.Members.Add(id);
            if (squad.Leader.IsNone) squad.Leader = id;
            return id;
        }

        public void Dispose() => World.Dispose();
    }

    [Fact]
    public void Without_an_owner_character_the_master_squads_leader_stands_in()
    {
        using var scene = new Scene();

        Assert.Equal(scene.Leader, scene.Owner);
    }

    [Fact]
    public void A_set_owner_character_is_the_owner_and_none_gives_the_leader_back()
    {
        using var scene = new Scene();
        FixtureRegistry.SetSlaveOwner(scene.World, scene.Cold(scene.Slave), scene.Overseer);

        Assert.Equal(scene.Overseer, scene.Owner);

        FixtureRegistry.SetSlaveOwner(scene.World, scene.Cold(scene.Slave), CharacterId.None);

        Assert.Equal(scene.Leader, scene.Owner);
    }

    [Fact]
    public void Freeing_the_slave_or_handing_it_to_another_master_clears_its_owner_character()
    {
        using var scene = new Scene();
        var slave = scene.Cold(scene.Slave);
        FixtureRegistry.SetSlaveOwner(scene.World, slave, scene.Overseer);
        var others = scene.NewSquad(3);
        FixtureRegistry.Enslave(scene.World, slave, others.Faction, others.Id);

        Assert.True(slave.SlaveOwnerCharacter.IsNone);

        FixtureRegistry.Enslave(scene.World, slave, scene.Masters.Faction, scene.Masters.Id);
        FixtureRegistry.SetSlaveOwner(scene.World, slave, scene.Overseer);
        FixtureRegistry.ClearSlave(scene.World, slave);

        Assert.True(slave.SlaveOwnerCharacter.IsNone);
        Assert.Equal(CharacterId.None, scene.Owner);
    }

    [Fact]
    public void A_free_character_takes_no_owner_character()
    {
        using var scene = new Scene();
        var leader = scene.Cold(scene.Leader);
        FixtureRegistry.SetSlaveOwner(scene.World, leader, scene.Overseer);

        Assert.True(leader.SlaveOwnerCharacter.IsNone);
    }
}
