using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;
using static Meitou.Tests.Gameplay.EconomyTests;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The published theft containers (<see cref="WorldSnapshot.TheftContainers"/>, <see cref="CrimeSystem.TakeIsTheft"/>): the containers a take by
/// the player's faction would steal from, as the take's own gates decide it.
/// </summary>
public class TheftContainersTests
{
    /// <summary>
    /// A town house of the Traders' with an interior-furniture chest and a chest that is not interior furniture: with the Traders' residents
    /// living there only the interior-furniture chest is published as theft; with nobody living there, or the residents the player's, neither is;
    /// the house turned the player's own is no theft either.
    /// </summary>
    [Fact]
    public void Only_containers_whose_take_would_set_a_theft_are_published()
    {
        var data = TradeTests.Data(
            Rec("chest-t", FcsRecordType.Building, r => { r.Name = "Chest"; r.Bools["is interior furniture"] = true; }),
            Rec("crate-t", FcsRecordType.Building, r => r.Name = "Crate"));
        var house = new TownBuilding("house", "house", "House", Vector3.Zero, 0, false, false, [])
        {
            ResidentsTemplate = "res-t",
            Fixtures = [Box("a", "chest-t"), Box("b", "crate-t")],
        };
        using var world = new SimWorld(new WorldSettings { Seed = 1 }, new OpenGroundWalkability((_, _) => 0), [new ConstructionSystem(data)]);
        world.Player.Faction = data.PlayerFaction;
        var residents = Resident(world, data.FactionIndex("f-t"), house);
        world.Fixtures.RegisterSite(world, data, 0);
        world.Fixtures.RegisterAdded(world, data, 0, house);
        var chest = world.Fixtures.All.Single(f => f.Contents is not null && f.RecordId == "chest-t");
        var crate = world.Fixtures.All.Single(f => f.Contents is not null && f.RecordId == "crate-t");
        Assert.Equal(data.FactionIndex("f-t"), chest.Owner);

        world.RunTicks(1);
        Assert.Equal([chest.Id], world.Snapshot.TheftContainers.ToArray());
        Assert.True(CrimeSystem.TakeIsTheft(world, data.PlayerFaction, StealSource.Of(chest)));
        Assert.False(CrimeSystem.TakeIsTheft(world, data.PlayerFaction, StealSource.Of(crate)));

        // Nobody lives there: no owner character, so no theft.
        residents.HomeBuilding = null;
        world.RunTicks(1);
        Assert.Empty(world.Snapshot.TheftContainers);

        // The residents are the player's.
        residents.HomeBuilding = house;
        world.Characters.Cold(residents.Leader.Slot)!.Faction = data.PlayerFaction;
        world.RunTicks(1);
        Assert.Empty(world.Snapshot.TheftContainers);

        // The Traders' residents again, but the chest is the player's own.
        world.Characters.Cold(residents.Leader.Slot)!.Faction = data.FactionIndex("f-t");
        chest.Owner = data.PlayerFaction;
        world.RunTicks(1);
        Assert.Empty(world.Snapshot.TheftContainers);
    }

    /// <summary>
    /// A container of the house's interior layout with an inventory.
    /// </summary>
    static TownFixture Box(string id, string record) =>
        new(id, record, false, Vector3.Zero, 0) { Function = TownBuildings.GeneralStorageFunction, StorageWidth = 4, StorageHeight = 4 };

    /// <summary>
    /// A one-member resident squad of <paramref name="faction"/> living in <paramref name="home"/>, of its residents' template.
    /// </summary>
    static Squad Resident(SimWorld world, int faction, TownBuilding home)
    {
        var squad = new Squad { Id = world.Squads.NextId(), TemplateId = home.ResidentsTemplate, Faction = faction, Town = 0, HomeBuilding = home };
        world.Squads.Add(squad);
        var cold = new Combat.Combatant { Name = "resident" }.MakeCold();
        cold.Faction = faction;
        cold.Inventory = new Inventory();
        cold.SquadId = squad.Id;
        var id = world.Characters.Spawn(new CharacterHot { Position = Vector3.Zero, Health = 100, Task = (byte)CharacterTask.Idle }, cold, 0);
        squad.Members.Add(id);
        squad.Leader = id;
        return squad;
    }
}
