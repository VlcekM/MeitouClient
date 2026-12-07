using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Save;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Kidnap;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using Meitou.Simulation.Saving;
using Meitou.Tests.Combat;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// A loaded slave's owner and master from the save's <c>slaver</c> handle (docs/formats/save.md "Slave state").
/// </summary>
public class SlaveMasterLoadTests
{
    static readonly Vector3 Centre = new(2000, 150, 2000);

    /// <summary>
    /// An owner platoon and a slave platoon of one save, one character each; the slave's state record names the owner when
    /// <paramref name="named"/>.
    /// </summary>
    static (SaveCharacter Owner, SaveCharacter Slave) Pair(SaveBuilder builder, string tag, bool named = true)
    {
        var owners = builder.AddPlatoon($"Owners_{tag}", "city", "50-a", "t", Centre);
        var slaves = builder.AddPlatoon($"Slaves_{tag}", "city", "50-a", "t", Centre);
        var owner = builder.AddCharacter(owners, "1-c", "owner", "50-a", Centre, Quaternion.Identity, isLeader: true);
        var slave = builder.AddCharacter(slaves, "1-c", "slave", "50-a", Centre, Quaternion.Identity);
        slave.GameState!.Ints[SlaveSave.StateKey] = 1;
        (named ? owner.Handle : Hand.Null).Write(slave.GameState, SlaveSave.SlaverKey);
        return (owner, slave);
    }

    /// <summary>
    /// The character as loaded from <paramref name="source"/>: its save link and, read from its state record, its slave state.
    /// </summary>
    static CharacterCold Loaded(SaveCharacter source, PopulationData data)
    {
        var cold = new Combatant { Name = source.Name }.MakeCold();
        cold.Save = new SavedCharacterLink { Source = source, PlatoonName = source.Platoon.Record.StringId, Slot = source.Handle.I };
        SlaveSave.Read(source.GameState, cold, data);
        return cold;
    }

    static Squad NewSquad(SimWorld world, int faction)
    {
        var squad = new Squad { Id = world.Squads.NextId(), TemplateId = "t", Faction = faction };
        world.Squads.Add(squad);
        return squad;
    }

    static void Spawn(SimWorld world, CharacterCold cold, Squad squad)
    {
        cold.SquadId = squad.Id;
        cold.Faction = squad.Faction;
        var id = world.Characters.Spawn(new CharacterHot { Position = Centre, Health = 100, MaxSpeed = 60, WalkSpeed = 15 }, cold, world.Tick);
        squad.Members.Add(id);
        if (squad.Leader.IsNone) squad.Leader = id;
    }

    [Fact]
    public void A_loaded_slave_takes_the_faction_and_squad_of_its_owner_once_the_owner_is_in_the_world()
    {
        var data = ArrestTests.Town();
        int city = data.FactionIndex("50-a");
        int player = data.Relations.PlayerFaction;
        var builder = new SaveBuilder(1);
        var walk = new OpenGroundWalkability((_, _) => 150);
        using var world = new SimWorld(new WorldSettings { PublishSnapshots = false }, walk, [new CaptiveSystem(data, null)]);
        var slaveSquad = NewSquad(world, city);

        // The slave is loaded first: it waits for its owner, then takes the owner's faction and squad.
        var (owner, slave) = Pair(builder, "a");
        var slaveCold = Loaded(slave, data);
        Spawn(world, slaveCold, slaveSquad);
        world.RunTicks(41);

        Assert.Equal((-1, -1), (slaveCold.SlaveOwner, slaveCold.SlaveMaster));
        Assert.False(slaveCold.Save!.Slaver.IsNull);

        var ownerSquad = NewSquad(world, city);
        Spawn(world, Loaded(owner, data), ownerSquad);
        world.RunTicks(21);

        Assert.Equal((city, ownerSquad.Id), (slaveCold.SlaveOwner, slaveCold.SlaveMaster));
        Assert.True(slaveCold.Save.Slaver.IsNull);

        // Meitou's own owner key wins over the owner character's faction; the master is still the owner's squad.
        var (keyedOwner, keyed) = Pair(builder, "b");
        keyed.GameState!.Strings[SlaveSave.OwnerKey] = data.Factions[player].Id;
        var keyedCold = Loaded(keyed, data);
        Spawn(world, keyedCold, slaveSquad);
        var keyedSquad = NewSquad(world, city);
        Spawn(world, Loaded(keyedOwner, data), keyedSquad);
        world.RunTicks(21);

        Assert.Equal((player, keyedSquad.Id), (keyedCold.SlaveOwner, keyedCold.SlaveMaster));

        // A slave freed before its owner is found drops the handle.
        var (_, freed) = Pair(builder, "c");
        var freedCold = Loaded(freed, data);
        Spawn(world, freedCold, slaveSquad);
        freedCold.SlaveState = 0;
        world.RunTicks(21);

        Assert.True(freedCold.Save!.Slaver.IsNull);
        Assert.Equal(-1, freedCold.SlaveMaster);
    }

    static AiGoal CageGoal(int start, int end)
    {
        var task = new AiTask("t", "cage", TaskType.SlaveGetInMyMastersCage, TaskPriority.NonUrgent, TaskTargetType.Specific, TaskEndEvent.Nothing);
        return new AiGoal(task, start, end, 1);
    }

    /// <summary>
    /// A slave outside town escapes a distant unloaded owner instead of waiting forever for its saved handle to spawn. Covers the character
    /// handle, Obedient Slave job and authoritative platoon slave list; a nearby owner and an in-town slave still wait.
    /// </summary>
    [Fact]
    public void A_saved_slave_escapes_a_distant_owner_whose_platoon_stays_unloaded()
    {
        var data = ArrestTests.Town();
        int city = data.FactionIndex("50-a");
        var crimes = new CrimeSystem(data.Relations);
        var arrest = new ArrestSystem(crimes, Meitou.Data.Gameplay.GameConstants.Default, new ArrestSettings { SpotEveryTicks = 1 })
            { Towns = data };
        using var world = new SimWorld(new WorldSettings { PublishSnapshots = false }, new OpenGroundWalkability((_, _) => 150), [crimes, arrest]);
        var builder = new SaveBuilder(1);
        var pairs = Enumerable.Range(0, 3).Select(k => Pair(builder, "far" + k)).ToArray();
        world.Saved = new SavedPopulation { Handles = builder.Game.BuildHandles(), InstanceOf = new Dictionary<FcsRecord, string>() };
        var slaves = new List<CharacterCold>();
        var masters = new List<Platoon>();
        for (int kind = 0; kind < 3; kind++)
        {
            var (owner, slave) = pairs[kind];
            var cold = Loaded(slave, data);
            Spawn(world, cold, NewSquad(world, city));
            var master = new Platoon { Id = world.Platoons.NextId(), Origin = -1, TemplateId = "t", Key = (ulong)kind,
                Faction = city, Position = new Vector2(20000, 20000), State = PlatoonState.Unloaded };
            world.Platoons.Add(master);
            world.Saved.PlatoonIds[(owner.Handle.C, owner.Handle.Cs)] = master.Id;
            if (kind == 1)
            {
                cold.Save!.Slaver = Hand.Null;
                cold.Jobs.Add(PermaJob.Untargeted(TaskType.SlaveObedience) with { Saved = owner.Handle });
            }
            if (kind == 2)
            {
                cold.Save!.Slaver = Hand.Null;
                world.Saved.ListedSlaves[(slave.Handle.C, slave.Handle.I)] = (owner.Handle.C, owner.Handle.Cs);
            }
            slaves.Add(cold);
            masters.Add(master);
        }
        world.RunTicks(3);
        Assert.All(slaves, c => Assert.Equal(1, c.SlaveState));   // still in the town

        for (int i = 0; i < slaves.Count; i++)
        {
            var member = world.Squads.Find(slaves[i].SquadId)!.Leader;
            world.Characters.Place(member.Slot, new Vector3(10000, 150, 10000), 0);
            masters[i].Position = new Vector2(12000, 10000);
        }
        world.RunTicks(3);
        Assert.All(slaves, c => Assert.Equal(1, c.SlaveState));   // outside town, but only 2000 from the owner

        foreach (var master in masters) master.Position = new Vector2(14000, 10000);
        world.RunTicks(3);

        Assert.All(slaves, c => Assert.Equal(2, c.SlaveState));
        Assert.All(masters, p => Assert.Equal(PlatoonState.Unloaded, p.State));
    }

    static Blackboard Board(List<AiGoal>[] roles)
    {
        var board = new Blackboard([new(0, new AiPackage { Id = "p", Name = "p", Roles = roles })]);
        board.Update();
        return board;
    }

    /// <summary>
    /// A slave of <paramref name="faction"/> by <paramref name="cage"/>, its own squad running <paramref name="own"/>, obeying
    /// <paramref name="master"/> (-1: none).
    /// </summary>
    static CharacterId Slave(SimWorld world, int faction, Blackboard own, Fixture cage, int master)
    {
        var squad = NewSquad(world, faction);
        squad.Ai = own;
        var cold = new Combatant { Name = "slave" }.MakeCold();
        (cold.SlaveState, cold.SlaveOwner, cold.SlaveMaster) = (1, faction, master);
        cold.Ai = new AiMind { Squad = squad };
        cold.SquadId = squad.Id;
        cold.Faction = faction;
        var at = new CharacterHot { Position = cage.Position + new Vector3(30, 0, 0), Health = 100, MaxSpeed = 60, WalkSpeed = 15 };
        var id = world.Characters.Spawn(at, cold, world.Tick);
        squad.Members.Add(id);
        squad.Leader = id;
        return id;
    }

    /// <summary>
    /// An obeying slave takes its captive jobs from its master's Slave AI Goals, not its own lists (job 187, docs/simulation.md
    /// "Obedient Slave"): at noon the one whose master gets it into its cage only at night stays out, the one with no master goes by
    /// its own package's all-day goal. Catches the captive goals' look reading the own lists of an obeying slave, which sent saved slaves to
    /// their cages by day once they had owners.
    /// </summary>
    [Fact]
    public void An_obeying_slave_takes_its_captive_jobs_from_its_masters_slave_goals_not_its_own()
    {
        var data = ArrestTests.Town();
        int city = data.FactionIndex("50-a");
        var captive = new CaptiveSystem(data, null, new CaptiveSettings { RecordLog = true });
        var walk = new OpenGroundWalkability((_, _) => 150);
        using var world = new SimWorld(new WorldSettings { PublishSnapshots = false, StartHours = 24 + 12 }, walk, [new AiSystem(data), captive]);
        world.Fixtures.RegisterSite(world, data, 0);
        var cage = world.Fixtures.Find("0.0:cageA")!;

        var master = NewSquad(world, city);
        master.Ai = Board([[], [], [], [], [CageGoal(22, 5)]]);
        List<AiGoal>[] Own() => [[CageGoal(0, 24)], [CageGoal(0, 24)], [CageGoal(0, 24)], [], []];
        var obeying = Slave(world, city, Board(Own()), cage, master.Id);
        var masterless = Slave(world, city, Board(Own()), cage, -1);
        world.RunTicks(61);

        Assert.DoesNotContain(captive.Log, e => e.Worker == obeying);
        Assert.Contains(captive.Log, e => e.Worker == masterless && e.Kind == CaptiveEventKind.Started && e.Job == CaptiveJobKind.CageSelf);
    }

    /// <summary>
    /// An obeying slave runs the captive goals of its master's Slave AI Goals (job 187, the urgent job pass <c>FUN_14050e5b0</c> scores the owner
    /// platoon's Slave list; docs/simulation.md "Obedient Slave"): with no goal of its own, it starts 172's cage job at noon because its master
    /// lists Slave get in Cage all day. Catches a slave whose captive goals' look reads only its own lists, so it stood idle under its master.
    /// </summary>
    [Fact]
    public void An_obeying_slave_runs_the_captive_goals_of_its_masters_slave_list()
    {
        var data = ArrestTests.Town();
        int city = data.FactionIndex("50-a");
        var captive = new CaptiveSystem(data, null, new CaptiveSettings { RecordLog = true });
        var walk = new OpenGroundWalkability((_, _) => 150);
        using var world = new SimWorld(new WorldSettings { PublishSnapshots = false, StartHours = 24 + 12 }, walk, [new AiSystem(data), captive]);
        world.Fixtures.RegisterSite(world, data, 0);
        var cage = world.Fixtures.Find("0.0:cageA")!;

        var master = NewSquad(world, city);
        master.Ai = Board([[], [], [], [], [CageGoal(0, 24)]]);
        var obeying = Slave(world, city, Board([[], [], [], [], []]), cage, master.Id);
        world.RunTicks(61);

        Assert.Contains(captive.Log, e => e.Worker == obeying && e.Kind == CaptiveEventKind.Started && e.Job == CaptiveJobKind.CageSelf);
    }

    /// <summary>
    /// A slave the player set free whose own squad's package lists 172 Slave get in Cage all day (a slaver shop's <c>Slave only squad</c>,
    /// 5344-gamedata.base) stays out of the cage with <see cref="SimWorld.FreedSlaveFix"/> on, and walks back in with it off, as the original does
    /// (docs/optional-fixes.md #1575). Catches the fix dropping only its master's Slave list, which left a freed Slave Traders' slave to climb back
    /// into its cage from its own package before its "I'm free" line changed its AI.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_slave_set_free_stays_out_of_cages_its_own_package_sends_it_to(bool fix)
    {
        var data = ArrestTests.Town();
        int city = data.FactionIndex("50-a");
        var captive = new CaptiveSystem(data, null, new CaptiveSettings { RecordLog = true });
        var walk = new OpenGroundWalkability((_, _) => 150);
        using var world = new SimWorld(new WorldSettings { PublishSnapshots = false, StartHours = 24 + 12 }, walk, [new AiSystem(data), captive]);
        world.FreedSlaveFix = fix;
        world.Fixtures.RegisterSite(world, data, 0);
        var cage = world.Fixtures.Find("0.0:cageA")!;

        var master = NewSquad(world, city);
        master.Ai = Board([[], [], [], [], []]);
        var freed = Slave(world, city, Board([[CageGoal(0, 24)], [CageGoal(0, 24)], [CageGoal(0, 24)], [], [CageGoal(0, 24)]]), cage, master.Id);
        Assert.True(world.Characters.TryResolveNext(freed, out int slot));
        var cold = world.Characters.Cold(slot)!;
        cold.Freed = true;
        if (fix) ObedientSlave.Disobey(world, cold);   // what LockSystem.FreeBy does with the fix on
        world.RunTicks(61);

        bool caged = captive.Log.Any(e => e.Worker == freed && e.Kind == CaptiveEventKind.Started && e.Job == CaptiveJobKind.CageSelf);
        Assert.Equal(!fix, caged);
    }
}
