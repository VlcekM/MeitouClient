using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Replication.Hub;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Which characters rest when a faction's last player leaves a server (<see cref="AwayRest"/>).
/// </summary>
public class AwayRestTests
{
    /// <summary>
    /// The squad the player leads gets Rest, an independent one of the same faction does not, and nobody does while another seat plays the faction.
    /// </summary>
    [Fact]
    public void The_last_player_leaving_rests_the_led_squad_and_not_an_independent_one()
    {
        var db = AiTests.Database();
        var data = AiTests.WithHomes(db, out _, out _);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var systems = SyntheticTown.Standard(data, walk, (StandardParts)(-1), new PopulationSettings { CheckEveryTicks = 1 });
        using var world = new SimWorld(new WorldSettings { Seed = 11, PublishSnapshots = false, StartHours = 24 + 13 }, walk, systems.Systems);
        var led = systems.Population!.StartPlayer(world, NewGameStart.From(db.Find("40-t")!))!;
        world.RunTicks(2);
        Assert.True(led.Members.Count >= 2, $"start squad has {led.Members.Count}");
        var settler = led.Members[^1];
        world.Commands.Enqueue(new NewSquadCommand(SyntheticTown.Centre) { Tick = world.Tick });
        world.RunTicks(2);
        var own = world.Squads.All.Single(s => s.Faction == led.Faction && s != led && !s.Dead);
        world.Commands.Enqueue(new MoveToSquadCommand(settler, own.Id) { Tick = world.Tick });
        world.RunTicks(2);
        world.Commands.Enqueue(new SetSquadAutonomy(own.Id, true, true, "mod") { Tick = world.Tick });
        world.RunTicks(2);
        Assert.True(own.Independent);
        Assert.Contains(settler, own.Members);

        var first = world.Players.AddSeat(world.Players.Factions[0]);
        var second = world.Players.AddSeat(world.Players.Factions[0]);
        bool Rests(CharacterId id) => world.Characters.Cold(id.Slot)!.OrderQueue.Any(e => e.Row == TaskType.Rest);

        first.Away = true;
        AwayRest.Left(world, first);
        world.RunTicks(3);
        Assert.False(Rests(led.Members[0]));

        second.Away = true;
        AwayRest.Left(world, second);
        world.RunTicks(3);
        Assert.True(Rests(led.Members[0]));
        Assert.False(Rests(settler));

        // A led member carried by the independent one: the order would pass to the carrier.
        world.Characters.Cold(led.Members[0].Slot)!.CarriedBy = settler;
        AwayRest.Left(world, second);
        world.RunTicks(1);
        Assert.False(Rests(settler));
    }
}
