using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using SimWorld = Meitou.Simulation.World;
using static Meitou.Tests.Bodies.BodyFixtures;

namespace Meitou.Tests.Simulation;

/// <summary>
/// A bed a code mod registered (<see cref="FurnitureUse"/>) lies each sleeper at a use node of its own (Meitou, docs/game/locks.md "Beds"); any
/// other bed keeps the original's rule.
/// </summary>
public class SharedBedTests
{
    static readonly Vector3 Left = new(-12, 0, 0), Right = new(12, 0, 0);
    static readonly Vector3 BedAt = new(500, 150, 500);

    sealed record BedWorld(SimWorld World, Fixture Bed, PopulationData Data, BedSystem Beds, CarrySystem Carry) : IDisposable
    {
        public Vector3 At(CharacterId id) => World.Characters.Next[id.Slot].Position;

        public void Dispose() => World.Dispose();
    }

    static BedWorld Rig(int operators, int nodes = 2, bool registered = true, FurnitureUse? customUse = null)
    {
        var node = SyntheticTown.Rec("70-b", FcsRecordType.Building, "Use node");
        node.Bools["is node"] = true;
        node.Ints["node type"] = 4;
        var function = SyntheticTown.Rec("71-b", FcsRecordType.BuildingFunctionality, "Bed");
        function.Ints["function"] = TownBuildings.BedFunction;
        var bed = SyntheticTown.Rec("72-b", FcsRecordType.Building, "Double Bed");
        bed.Ints["max operators"] = operators;
        bed.References["functionality"] = [SyntheticTown.Ref("71-b")];
        bed.Instances.Add(new FcsInstance { Id = "a", Target = "70-b", Position = Left });
        bed.Instances.Add(new FcsInstance { Id = "b", Target = "70-b", Position = Right });

        for (int i = 2; i < nodes; i++)
            bed.Instances.Add(new FcsInstance { Id = $"a{i}", Target = "70-b", Position = new Vector3(100 + i, 0, 0) });

        var data = ArrestTests.Town([node, function, bed]);

        var production = new ProductionSystem(data)
        {
            Furniture = registered
                ? new Dictionary<string, FurnitureUse> { ["72-b"] = customUse ?? new("72-b", []) }
                : null,
        };
        var walk = new OpenGroundWalkability((_, _) => 150);
        var carry = new CarrySystem(BaseGame, BodyOptions.Default, 1);
        var beds = new BedSystem(data) { Carry = carry };
        var world = new SimWorld(new WorldSettings { Seed = 3, PublishSnapshots = false }, walk,
            [new PlayerSystem(), new MovementSystem(new PathService(walk, true)), production, carry, beds]);
        world.Player.Faction = data.PlayerFaction;
        var site = new BuildSite
        {
            Id = world.Buildings.NewId(WorldLayout.ZoneOf(BedAt.X, BedAt.Z)), Record = "72-b", Position = BedAt, Owner = data.PlayerFaction,
            Materials = [], Complete = true,
        };
        world.Buildings.Add(site);
        world.Fixtures.RegisterPlayerBuilding(world, data, site);
        return new BedWorld(world, world.Fixtures.OfBuilding(site.Id).Single(), data, beds, carry);
    }

    static CharacterId Spawn(SimWorld world, Vector3 at, int faction = 0, bool isPlayer = false)
    {
        var cold = new CharacterCold
        {
            Name = "S", Race = Human, Stats = new CharacterStats(), Medical = MedicalState.Create(Human, 50), Inventory = new(),
            Faction = faction, IsPlayer = isPlayer,
        };
        return world.Characters.Spawn(new CharacterHot { Position = at, MaxSpeed = 40, WalkSpeed = 15, Task = (byte)CharacterTask.Idle }, cold, 0);
    }

    [Fact]
    public void Two_sleepers_take_separate_nodes()
    {
        using var rig = Rig(operators: 2);
        var first = Spawn(rig.World, BedAt + new Vector3(-40, 0, 0));
        var second = Spawn(rig.World, BedAt + new Vector3(-30, 0, 0));

        Assert.True(rig.World.Fixtures.EnterBed(rig.World, first, rig.Bed));
        Assert.True(rig.World.Fixtures.EnterBed(rig.World, second, rig.Bed));

        Assert.Equal(BedAt + Left, rig.At(first));
        Assert.Equal(BedAt + Right, rig.At(second));
    }

    [Fact]
    public void A_lone_sleeper_takes_the_nearest_node()
    {
        using var rig = Rig(operators: 2);
        var first = Spawn(rig.World, BedAt + new Vector3(-40, 0, 0));
        var second = Spawn(rig.World, BedAt + new Vector3(-30, 0, 0));
        rig.World.Fixtures.EnterBed(rig.World, first, rig.Bed);
        rig.World.Fixtures.EnterBed(rig.World, second, rig.Bed);

        Assert.True(rig.World.Fixtures.LeaveBed(rig.World, first));
        var third = Spawn(rig.World, BedAt + new Vector3(30, 0, 0));
        Assert.True(rig.World.Fixtures.EnterBed(rig.World, third, rig.Bed));

        Assert.Equal(BedAt + Right, rig.At(second));
        Assert.Equal(BedAt + Left, rig.At(third));
    }

    /// <summary>
    /// Private bed nodes turn outsiders away in <see cref="FixtureRegistry.FindBed"/>, <see cref="FixtureRegistry.EnterBed"/>, and carrier
    /// <see cref="PutInBedOrder"/> (without dropping the carried body on the floor).
    /// </summary>
    [Fact]
    public void Private_bed_nodes_turn_outsiders_away_in_FindBed_EnterBed_and_LayIn()
    {
        FurnitureNode own = new() { Private = true };
        using var rig = Rig(operators: 2, customUse: new FurnitureUse("72-b", [own, own]));
        int ownerFaction = rig.Data.PlayerFaction;
        int outsiderFaction = ownerFaction + 1;

        var owner = Spawn(rig.World, BedAt + new Vector3(-20, 0, 0), faction: ownerFaction, isPlayer: true);
        var outsider = Spawn(rig.World, BedAt + new Vector3(20, 0, 0), faction: outsiderFaction, isPlayer: false);

        Assert.Null(rig.World.Fixtures.FindBed(rig.World, outsider.Slot, rig.Data.Relations));
        Assert.False(rig.World.Fixtures.EnterBed(rig.World, outsider, rig.Bed));
        Assert.Equal(HeldState.None, rig.World.Characters.Cold(outsider.Slot)!.InSomething);

        // Carrier carrying the outsider: FindForCarrier checks the carried body's eligibility (not the carrier's), and named PutInBed refuses before letting go.
        rig.World.Characters.Cold(outsider.Slot)!.Medical!.KnockOut(60);
        rig.World.Characters.Cold(owner.Slot)!.Carrying = outsider;
        rig.World.Characters.Cold(outsider.Slot)!.CarriedBy = owner;
        Assert.Null(rig.Beds.FindForCarrier(rig.World, owner.Slot));
        rig.World.Commands.Enqueue(new PutInBedOrder([owner], rig.Bed.Id) { Tick = rig.World.Tick });
        rig.World.RunTicks(60);

        Assert.Equal(outsider, rig.World.Characters.Cold(owner.Slot)!.Carrying);
        Assert.Equal(HeldState.None, rig.World.Characters.Cold(outsider.Slot)!.InSomething);

        // Owner still enters cleanly after letting go.
        rig.Carry.LetGo(rig.World, owner.Slot);
        Assert.True(rig.World.Fixtures.EnterBed(rig.World, owner, rig.Bed));
    }
}
