using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using static Meitou.Tests.Bodies.BodyFixtures;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Carried squad mates staying on their carrier's shoulder across offline departure and return (<see cref="OfflineDepartures"/>, #4017).
/// </summary>
public class OfflineDeparturesTests
{
    /// <summary>
    /// A carried player character of the same faction and squad leaves and returns on its carrier's shoulder, while one from another squad or
    /// faction is dropped and left behind on departure.
    /// </summary>
    [Fact]
    public void Same_squad_carried_player_departs_and_returns_on_shoulder_while_others_are_dropped()
    {
        var db = AiTests.Database();
        var data = AiTests.WithHomes(db, out _, out _);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var carry = new CarrySystem(BaseGame, BodyOptions.Default, 1) { Relations = data.Relations };
        using var world = new SimWorld(new WorldSettings { Seed = 17, PublishSnapshots = false, Server = new ServerScaling() }, walk,
            [new PlayerSystem(), carry]);
        var table = world.Characters;
        int playerFaction = world.Players.Factions[0].Index;
        var squadA = new Squad { Id = world.Squads.NextId(), TemplateId = "a", Faction = playerFaction };
        var squadB = new Squad { Id = world.Squads.NextId(), TemplateId = "b", Faction = playerFaction };
        world.Squads.Add(squadA);
        world.Squads.Add(squadB);

        var carrierCold = new CharacterCold { Name = "carrier", IsPlayer = true, Faction = playerFaction, SquadId = squadA.Id };
        var garruCold = new CharacterCold { Name = "garru", IsPlayer = true, Faction = playerFaction, SquadId = squadA.Id };
        var otherSquadCold = new CharacterCold { Name = "other_squad", IsPlayer = true, Faction = playerFaction, SquadId = squadB.Id };
        var otherCarrierCold = new CharacterCold { Name = "other_carrier", IsPlayer = true, Faction = playerFaction, SquadId = squadA.Id };
        var pos = new Vector3(1000, 150, 1000);
        var carrier = table.Spawn(new CharacterHot { Position = pos, Health = 100 }, carrierCold, 0);
        var garru = table.Spawn(new CharacterHot { Position = pos, Health = 100 }, garruCold, 0);
        var otherSquad = table.Spawn(new CharacterHot { Position = pos, Health = 100 }, otherSquadCold, 0);
        var otherCarrier = table.Spawn(new CharacterHot { Position = pos, Health = 100 }, otherCarrierCold, 0);
        squadA.Members.AddRange([carrier, garru, otherCarrier]);
        squadB.Members.Add(otherSquad);
        carrierCold.Carrying = garru;
        garruCold.CarriedBy = carrier;
        otherCarrierCold.Carrying = otherSquad;
        otherSquadCold.CarriedBy = otherCarrier;
        world.RunTick();
        table.SyncPrevious(carrier.Slot);
        table.SyncPrevious(garru.Slot);
        table.SyncPrevious(otherCarrier.Slot);
        table.SyncPrevious(otherSquad.Slot);
        carrierCold.Carrying = garru;
        garruCold.CarriedBy = carrier;
        otherCarrierCold.Carrying = otherSquad;
        otherSquadCold.CarriedBy = otherCarrier;

        Assert.Same(carrierCold, OfflineDepartures.CarrierOf(table, garruCold));
        Assert.Null(OfflineDepartures.CarrierOf(table, otherSquadCold));

        var seat = world.Players.AddSeat(world.Players.Factions[0]);
        foreach (var existing in world.Players.Seats) existing.Away = true;

        var departures = new OfflineDepartures();
        departures.DepartOnLoad(world);

        Assert.True(carrierCold.Departed);
        Assert.True(garruCold.Departed);
        Assert.Equal(garru, carrierCold.Carrying);
        Assert.Equal(carrier, garruCold.CarriedBy);

        Assert.True(otherCarrierCold.Departed);
        Assert.True(otherCarrierCold.Carrying.IsNone);
        Assert.True(otherSquadCold.CarriedBy.IsNone);

        seat.Away = false;
        Assert.True(departures.Return(world));
        Assert.False(carrierCold.Departed);
        Assert.False(garruCold.Departed);
        Assert.Equal(garru, carrierCold.Carrying);
        Assert.Equal(carrier, garruCold.CarriedBy);
    }
}
