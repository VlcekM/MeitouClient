using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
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
    /// <summary>
    /// The bed's two use nodes, in its own space: left and right of its middle.
    /// </summary>
    static readonly Vector3 Left = new(-12, 0, 0), Right = new(12, 0, 0);

    /// <summary>
    /// Where the bed stands.
    /// </summary>
    static readonly Vector3 BedAt = new(500, 150, 500);

    sealed record BedWorld(SimWorld World, Fixture Bed) : IDisposable
    {
        public Vector3 At(CharacterId id) => World.Characters.Next[id.Slot].Position;

        public void Dispose() => World.Dispose();
    }

    /// <summary>
    /// A finished player bed with <paramref name="operators"/> <c>max operators</c> and use nodes at <see cref="Left"/> and <see cref="Right"/>, a
    /// code mod's furniture when <paramref name="registered"/>.
    /// </summary>
    static BedWorld Rig(int operators, int nodes = 2, bool registered = true)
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

        // In instance id order the two nearby nodes come first and last, with distant nodes between.
        for (int i = 2; i < nodes; i++)
            bed.Instances.Add(new FcsInstance { Id = $"a{i}", Target = "70-b", Position = new Vector3(100 + i, 0, 0) });

        var data = ArrestTests.Town([node, function, bed]);

        var production = new ProductionSystem(data)
        {
            Furniture = registered ? new Dictionary<string, FurnitureUse> { ["72-b"] = new("72-b", []) } : null,
        };
        var world = new SimWorld(new WorldSettings { Seed = 3, PublishSnapshots = false }, new OpenGroundWalkability((_, _) => 150),
            [new PlayerSystem(), production]);
        var site = new BuildSite
        {
            Id = world.Buildings.NewId(WorldLayout.ZoneOf(BedAt.X, BedAt.Z)), Record = "72-b", Position = BedAt, Owner = data.PlayerFaction,
            Materials = [], Complete = true,
        };
        world.Buildings.Add(site);
        world.Fixtures.RegisterPlayerBuilding(world, data, site);
        return new BedWorld(world, world.Fixtures.OfBuilding(site.Id).Single());
    }

    /// <summary>
    /// A player character standing at <paramref name="at"/>.
    /// </summary>
    static CharacterId Spawn(SimWorld world, Vector3 at)
    {
        var cold = new CharacterCold { Name = "S", Race = Human, Stats = new CharacterStats(), Medical = MedicalStateOf(), Inventory = new(), Faction = 0 };
        return world.Characters.Spawn(new CharacterHot { Position = at, MaxSpeed = 40, WalkSpeed = 15, Task = (byte)CharacterTask.Idle }, cold, 0);
    }

    static MedicalState MedicalStateOf() => MedicalState.Create(Human, 50);

    /// <summary>
    /// Two sleepers who both stand nearer the left node lie side by side: the first on the left, the second on the right.
    /// </summary>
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

    /// <summary>
    /// A bed for two that no mod registered keeps the original's rule: both sleepers lie at the node nearest them.
    /// </summary>
    [Fact]
    public void An_unregistered_bed_for_two_keeps_the_nearest_node()
    {
        using var rig = Rig(operators: 2, registered: false);
        var first = Spawn(rig.World, BedAt + new Vector3(-40, 0, 0));
        var second = Spawn(rig.World, BedAt + new Vector3(-30, 0, 0));

        Assert.True(rig.World.Fixtures.EnterBed(rig.World, first, rig.Bed));
        Assert.True(rig.World.Fixtures.EnterBed(rig.World, second, rig.Bed));

        Assert.Equal(BedAt + Left, rig.At(first));
        Assert.Equal(BedAt + Left, rig.At(second));
        Assert.Null(rig.World.Characters.Cold(second.Slot)!.OperateClipStart);
    }

    /// <summary>
    /// The update that holds sleepers on their nodes keeps them apart, and the second stays on its node.
    /// </summary>
    [Fact]
    public void Held_sleepers_stay_apart()
    {
        using var rig = Rig(operators: 2);
        var first = Spawn(rig.World, BedAt + new Vector3(-40, 0, 0));
        var second = Spawn(rig.World, BedAt + new Vector3(-30, 0, 0));
        rig.World.Fixtures.EnterBed(rig.World, first, rig.Bed);
        rig.World.Fixtures.EnterBed(rig.World, second, rig.Bed);

        rig.World.Fixtures.HoldCaged(rig.World);
        rig.World.Fixtures.HoldCaged(rig.World);

        Assert.Equal(BedAt + Left, rig.At(first));
        Assert.Equal(BedAt + Right, rig.At(second));
    }

    /// <summary>
    /// Once the first sleeper gets up, the one left in the bed may take whichever node is nearest it again.
    /// </summary>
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
    /// A one-sleeper bed keeps the original's rule: the sleeper lies at the node nearest itself.
    /// </summary>
    [Fact]
    public void A_one_person_bed_keeps_the_nearest_node()
    {
        using var rig = Rig(operators: 1);
        var sleeper = Spawn(rig.World, BedAt + new Vector3(30, 0, 0));

        Assert.True(rig.World.Fixtures.EnterBed(rig.World, sleeper, rig.Bed));

        Assert.Equal(BedAt + Right, rig.At(sleeper));
    }

    /// <summary>
    /// The last node must not mask the first across a word boundary, including beds too large for the stack buffer.
    /// </summary>
    [Theory]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(1025)]
    public void A_high_node_does_not_hide_a_low_node(int nodes)
    {
        using var rig = Rig(2, nodes);
        var first = Spawn(rig.World, BedAt + Right);
        var second = Spawn(rig.World, BedAt + Right);

        Assert.True(rig.World.Fixtures.EnterBed(rig.World, first, rig.Bed));
        Assert.True(rig.World.Fixtures.EnterBed(rig.World, second, rig.Bed));
        rig.World.Fixtures.HoldCaged(rig.World);

        Assert.Equal(BedAt + Right, rig.At(first));
        Assert.Equal(BedAt + Left, rig.At(second));
    }

    /// <summary>
    /// A free bad node beats an occupied good node. With both occupied the third sleeper falls back to the ordinary rule.
    /// </summary>
    [Fact]
    public void Free_bad_nodes_come_before_sharing()
    {
        using var rig = Rig(3);
        FixtureRegistry.MarkBadNode(rig.World, rig.Bed, BedAt + Right);
        var first = Spawn(rig.World, BedAt + Left);
        var second = Spawn(rig.World, BedAt + Left);
        var third = Spawn(rig.World, BedAt + Right);

        Assert.True(rig.World.Fixtures.EnterBed(rig.World, first, rig.Bed));
        Assert.True(rig.World.Fixtures.EnterBed(rig.World, second, rig.Bed));
        Assert.True(rig.World.Fixtures.EnterBed(rig.World, third, rig.Bed));
        rig.World.Fixtures.HoldCaged(rig.World);

        Assert.Equal(BedAt + Left, rig.At(first));
        Assert.Equal(BedAt + Right, rig.At(second));
        Assert.Equal(BedAt + Left, rig.At(third));
    }

    /// <summary>
    /// Holding a double bed's sleepers each tick creates neither temporary sets nor delegates, even with a marked node (the bed path alone, so
    /// nothing else the update holds is measured).
    /// </summary>
    [Fact]
    public void Holding_a_shared_bed_does_not_allocate()
    {
        using var rig = Rig(2);
        var world = rig.World;
        FixtureRegistry.MarkBadNode(world, rig.Bed, BedAt + Right);
        Assert.True(world.Fixtures.EnterBed(world, Spawn(world, BedAt + Left), rig.Bed));
        Assert.True(world.Fixtures.EnterBed(world, Spawn(world, BedAt + Left), rig.Bed));
        world.Fixtures.HoldSleepers(world);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) world.Fixtures.HoldSleepers(world);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
    }
}
