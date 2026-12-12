using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Players joining a session and its modes (<see cref="SeatJoinCommand"/>, <see cref="PlayerMode"/>, docs/simulation.md "Players"): a coop seat
/// shares the player faction, a clan seat founds and starts its own, and only the host shapes the session.
/// </summary>
public class SeatJoinTests
{
    /// <summary>
    /// The joining clan's id.
    /// </summary>
    const string ClanId = "join-clan";

    /// <summary>
    /// A synthetic town with every standard system and a started game.
    /// </summary>
    static (SimWorld World, PopulationData Data, Squad Squad) Started()
    {
        var db = SyntheticTown.Database(anatomy: true, items: true);
        var data = SyntheticTown.Data(db);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var systems = SyntheticTown.Standard(data, walk, StandardParts.All, new PopulationSettings { CheckEveryTicks = 1 });
        var world = new SimWorld(new WorldSettings { Seed = 5, Threads = 1 }, walk, systems.Systems);
        var squad = systems.Population!.StartPlayer(world, NewGameStart.From(db.Find("40-t")!));
        world.RunTicks(2);
        return (world, systems.Population.Data, squad);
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
    /// In coop a joining seat plays the player faction itself: no faction is added.
    /// </summary>
    [Fact]
    public void A_coop_join_adds_a_seat_on_the_player_faction()
    {
        var (world, _, _) = Started();
        using var _ = world;

        Give(world, new SeatJoinCommand { Tick = world.Tick });

        Assert.Equal(2, world.Players.Seats.Count);
        Assert.Single(world.Players.Factions);
        Assert.Same(world.Players.Factions[0], world.Players.Seat(1)!.Faction);
    }

    /// <summary>
    /// In clans mode a join founds the clan and starts it from the game start: its squad of the clan's characters, the start's money, the squad
    /// active on the seat and its first member selected; the host's money, squad and selection and every faction's relation to the player faction
    /// stay as they were.
    /// </summary>
    [Fact]
    public void A_clan_join_founds_and_starts_a_clan_and_leaves_the_host_alone()
    {
        var (world, data, _) = Started();
        using var _ = world;
        var relations = data.Relations;
        var host = world.Players.Seat(0)!;
        long hostMoney = host.Faction.Money;
        int hostSquad = host.Squad;
        var hostSelection = host.Selection.ToList();
        var towardsPlayer = Enumerable.Range(0, relations.Count).Select(f => relations.Get(f, relations.PlayerFaction)).ToList();

        Give(world, new PlayerModeCommand(PlayerMode.FreeClans) { Tick = world.Tick });
        Give(world, new SeatJoinCommand(ClanId, "Joiners", "Test start") { Tick = world.Tick });

        var seat = world.Players.Seat(1)!;
        int clan = relations.IndexOf(ClanId);
        var squad = world.Squads.Find(seat.Squad)!;
        Assert.Equal(clan, seat.Faction.Index);
        Assert.Equal(500, seat.Faction.Money);
        Assert.Equal(clan, squad.Faction);
        Assert.NotEmpty(squad.Members);
        Assert.Equal([squad.Members[0]], seat.Selection);
        Assert.All(squad.Members, id => Assert.Equal(clan, world.Characters.Cold(id.Slot)!.Faction));

        Assert.Equal(hostMoney, host.Faction.Money);
        Assert.Equal(hostSquad, host.Squad);
        Assert.Equal(hostSelection, host.Selection);
        Assert.Equal(towardsPlayer, Enumerable.Range(0, relations.Count).Select(f => relations.Get(f, relations.PlayerFaction)));
    }

    /// <summary>
    /// Another seat's join, mode and treaty commands change nothing; the host's treaty applies.
    /// </summary>
    [Fact]
    public void Only_the_host_shapes_the_session()
    {
        var (world, data, _) = Started();
        using var _ = world;
        var relations = data.Relations;
        Give(world, new PlayerModeCommand(PlayerMode.FreeClans) { Tick = world.Tick });
        Give(world, new SeatJoinCommand(ClanId, "Joiners", "Test start") { Tick = world.Tick });
        string player = relations.Record(relations.PlayerFaction).Id;
        int clan = relations.IndexOf(ClanId);

        Give(world, new SeatJoinCommand("other-clan", "Others", "Test start") { Tick = world.Tick, Seat = 1 });
        Give(world, new PlayerModeCommand(PlayerMode.SharedCoop) { Tick = world.Tick, Seat = 1 });
        Give(world, new TreatyCommand(player, ClanId, FactionTreaty.Allied) { Tick = world.Tick, Seat = 1 });

        Assert.Equal(2, world.Players.Seats.Count);
        Assert.True(relations.IndexOf("other-clan") < 0);
        Assert.Equal(PlayerMode.FreeClans, world.Players.Mode);
        Assert.Equal(FactionTreaty.Neutral, relations.Treaty(relations.PlayerFaction, clan));

        Give(world, new TreatyCommand(player, ClanId, FactionTreaty.Allied) { Tick = world.Tick });
        Assert.Equal(FactionTreaty.Allied, relations.Treaty(relations.PlayerFaction, clan));
    }

    /// <summary>
    /// In coop a clan is never founded: the characters stay in the player faction.
    /// </summary>
    [Fact]
    public void Founding_a_clan_in_coop_does_nothing()
    {
        var (world, data, squad) = Started();
        using var _ = world;
        var moved = squad.Members.ToList();

        Give(world, new FoundClanCommand(ClanId, "Joiners", moved) { Tick = world.Tick });

        Assert.True(data.Relations.IndexOf(ClanId) < 0);
        Assert.Single(world.Players.Factions);
        Assert.All(moved, id => Assert.Equal(data.Relations.PlayerFaction, world.Characters.Cold(id.Slot)!.Faction));
    }
}
