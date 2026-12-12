using Meitou.Data.Fcs;
using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// State that belongs to one human faction (docs/simulation.md "Players"): a clan's research, what squads remember of it and the messages about it
/// stay with the clan and never reach the first faction's, and the first faction's stay its own.
/// </summary>
public class FactionStateTests
{
    #region Setup

    /// <summary>
    /// The clan's id.
    /// </summary>
    const string ClanId = "state-clan";

    /// <summary>
    /// A research that needs a bench of level 1, which neither faction has.
    /// </summary>
    const string Study = "state-study";

    /// <summary>
    /// A research bench of tech level 1.
    /// </summary>
    const string Bench = "state-bench";

    /// <summary>
    /// What posting a queued research that no bench can work says.
    /// </summary>
    const string NeedsBench = "Research needs a research bench.";

    /// <summary>
    /// A started game in the free clans mode, with a clan seated at seat 1 (founded and started by its join), over a database that has
    /// <see cref="Study"/>.
    /// </summary>
    sealed record Game(SimWorld World, PopulationData Data, PlayerFaction Host, PlayerFaction Clan, Squad HostSquad);

    /// <summary>
    /// Starts the game and lets a clan join.
    /// </summary>
    static Game Started()
    {
        var study = SyntheticTown.Rec(Study, FcsRecordType.Research, "State Study");
        study.Ints["level"] = 1;
        var benchFunction = SyntheticTown.Rec("state-bench-fn", FcsRecordType.BuildingFunctionality, "Bench function");
        benchFunction.Ints["function"] = MachineData.ResearchFunction;
        benchFunction.Ints["tech level"] = 1;
        var bench = SyntheticTown.Rec(Bench, FcsRecordType.Building, "State Bench");
        bench.References["functionality"] = [SyntheticTown.Ref("state-bench-fn")];
        bench.Bools["has inventory"] = true;
        bench.Ints["storage size width"] = 4;
        bench.Ints["storage size height"] = 4;
        var db = SyntheticTown.Database(anatomy: true, items: true, extra: [study, benchFunction, bench]);
        var data = SyntheticTown.Data(db);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var systems = SyntheticTown.Standard(data, walk, StandardParts.All, new PopulationSettings { CheckEveryTicks = 1 });
        var world = new SimWorld(new WorldSettings { Seed = 5, Threads = 1 }, walk, systems.Systems);
        var hostSquad = systems.Population!.StartPlayer(world, NewGameStart.From(db.Find("40-t")!));
        world.RunTicks(2);

        Give(world, new PlayerModeCommand(PlayerMode.FreeClans) { Tick = world.Tick });
        Give(world, new SeatJoinCommand(ClanId, "State Clan", "Test start") { Tick = world.Tick });
        var clan = world.Players.Seat(1)!.Faction;
        world.RunTicks(2);
        return new Game(world, data, world.Players.Factions[0], clan, hostSquad);
    }

    /// <summary>
    /// Gives <paramref name="command"/> now and runs the tick that applies it.
    /// </summary>
    static void Give(SimWorld world, SimCommand command)
    {
        world.Commands.Enqueue(command);
        world.RunTicks(1);
    }

    /// <summary>
    /// A character of <paramref name="squad"/>.
    /// </summary>
    static CharacterId MemberOf(SimWorld world, int squad) => world.Squads.Find(squad)!.Members[0];

    #endregion

    #region Research

    /// <summary>
    /// A research command from the clan's seat is the clan's: the clan's research says why it was refused and the first faction's does not hear it,
    /// and the first faction's own command is answered to it alone. The clan's finished research is not the first faction's, which stays the world's
    /// public research view. Catches a command applied for the first faction whoever gave it, and one research shared by all.
    /// </summary>
    [Fact]
    public void A_seats_research_command_acts_for_its_own_faction()
    {
        var game = Started();
        using var world = game.World;

        Give(world, new QueueResearch(Study) { Tick = world.Tick, Seat = 1 });

        Assert.Contains(NeedsBench, world.TakeMessages(game.Clan));
        Assert.DoesNotContain(NeedsBench, world.TakeMessages());

        Give(world, new QueueResearch(Study) { Tick = world.Tick });

        Assert.Contains(NeedsBench, world.TakeMessages());
        Assert.DoesNotContain(NeedsBench, world.TakeMessages(game.Clan));

        game.Clan.Research.Set(game.Data.Db, [Study]);

        Assert.True(game.Clan.Research.IsDone(Study));
        Assert.False(world.Research.IsDone(Study));
        Assert.Same(game.Host.Research, world.Research);
    }

    /// <summary>
    /// A research bench works for the faction that owns it: a clan's bench raises the clan's bench level and not the first faction's, and only the
    /// clan can queue a research that needs it. Catches a bench credited to the first faction whoever owns it.
    /// </summary>
    [Fact]
    public void A_bench_researches_for_the_faction_that_owns_it()
    {
        var game = Started();
        using var world = game.World;
        var at = new Vector3(1200, 300, 2100);
        string id = world.Buildings.NewId(WorldLayout.ZoneOf(at.X, at.Z));
        world.Buildings.Add(new BuildSite { Id = id, Record = Bench, Name = "State Bench", Position = at, Owner = game.Clan.Index, Complete = true,
            Materials = [] });
        world.RunTicks(3);

        Assert.Equal(1, game.Clan.Research.BenchLevel);
        Assert.Equal(0, game.Host.Research.BenchLevel);

        Give(world, new QueueResearch(Study) { Tick = world.Tick });
        Give(world, new QueueResearch(Study) { Tick = world.Tick, Seat = 1 });

        Assert.Empty(game.Host.Research.Queue);
        Assert.Equal(Study, Assert.Single(game.Clan.Research.Queue).Id);
    }

    #endregion

    #region Squad memory

    /// <summary>
    /// A squad's memory of a clan's character is the clan's entry and flag, apart from its memory of the first faction's: each holds only its own
    /// tags, and a snapshot of the squad names the first faction's as the original's and the clan's as an extra. Catches one entry shared by every
    /// human faction, which would make a squad that loves the host love every clan too.
    /// </summary>
    [Fact]
    public void A_squads_memory_of_each_human_faction_is_kept_apart()
    {
        var game = Started();
        using var world = game.World;
        var memory = world.SystemOf<DialogueSystem>()!.Memory;
        int squad = game.HostSquad.Id;
        var host = MemberOf(world, game.HostSquad.Id);
        var clan = MemberOf(world, world.Players.Seat(1)!.Squad);

        memory.Remember(world, squad, host, MemoryTag.Friendly);
        memory.Remember(world, squad, clan, MemoryTag.Captor);
        memory.Flag(world, squad, clan, MemoryTag.TempAlly);

        Assert.Equal(1u << MemoryTag.Friendly, memory.Find(world, squad, host)!.Long);
        Assert.Equal(1u << MemoryTag.Captor, memory.Find(world, squad, clan)!.Long);
        Assert.True(memory.HasShort(world, squad, clan, MemoryTag.TempAlly));
        Assert.False(memory.HasShort(world, squad, host, MemoryTag.TempAlly));

        var snapshot = memory.Snapshot(squad)!;
        Assert.Equal(1u << MemoryTag.Friendly, snapshot.Player!.Value.Long);
        Assert.False(snapshot.TempAlly);
        var other = Assert.Single(snapshot.Others);
        Assert.Equal(game.Clan.Ordinal, other.Faction);
        Assert.Equal(1u << MemoryTag.Captor, other.Entry!.Value.Long);
        Assert.True(other.TempAlly);
    }

    #endregion

    #region Messages

    /// <summary>
    /// A message about a human faction's character goes to that faction, one posted for the first faction or to it by name goes to it alone, and a
    /// world event goes to every human faction; the first faction's list is the one <see cref="SimWorld.TakeMessages()"/> hands the UI. Catches
    /// every message landing in one shared list, or a clan's character's notice shown to the host.
    /// </summary>
    [Fact]
    public void Messages_go_to_the_faction_they_are_about_and_events_to_all()
    {
        var game = Started();
        using var world = game.World;
        var hostCold = world.Characters.Cold(MemberOf(world, game.HostSquad.Id).Slot)!;
        var clanCold = world.Characters.Cold(MemberOf(world, world.Players.Seat(1)!.Squad).Slot)!;
        world.TakeMessages();
        world.TakeMessages(game.Clan);

        world.PostAbout(clanCold, "about the clan");
        world.PostAbout(hostCold, "about the host");
        world.Post("for the first");
        world.Post(game.Clan, "for the clan");
        world.PostAll("an event");

        Assert.Equal(["about the host", "for the first", "an event"], world.TakeMessages());
        Assert.Equal(["about the clan", "for the clan", "an event"], world.TakeMessages(game.Clan));
    }

    #endregion
}
