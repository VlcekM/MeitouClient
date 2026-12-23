using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using static Meitou.Tests.Bodies.BodyFixtures;
using static Meitou.Tests.Gameplay.EconomyTests;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Autonomous town sitting (<see cref="TaskType.RelaxInTownPackage"/>, <see cref="TaskType.StayInHome"/>, <see cref="TaskType.SitAround"/>,
/// <see cref="TaskType.SitOnThrone"/>) on seats registered in <see cref="World.Furniture"/> (<see cref="FurnitureUse"/>, <see cref="IFurniturePolicy"/>):
/// multi-user spot sharing, coexistence with explicit <see cref="ProductionSystem.SitOn"/>, yielding outpost squadmates, live policy revocation,
/// synchronized clip clocks, <see cref="ProductionSystem.FurnitureUsers"/>, post-load node preservation, vanilla parity, and zero steady-state allocations.
/// </summary>
public sealed class TownSharedSeatTests
{
    static readonly Vector3[] ThreeNodes = [new(-4, 0, 0), Vector3.Zero, new(4, 0, 0)];
    static readonly Vector3 BenchAt = new(20, 300, 20);
    static readonly Vector3 StoolAt = new(50, 300, 20);

    static GameDatabase SeatDatabase(int maxOperators = 3, int nodeCount = 3)
    {
        var node = Rec("n-use", FcsRecordType.Building, r =>
        {
            r.Bools["is node"] = true;
            r.Ints["node type"] = 4;
        });
        var sitAnim = Rec("a-sit", FcsRecordType.Animation, r =>
        {
            r.Name = "sitting chair";
            r.Strings["animation"] = "sitting chair";
            r.Bools["loop"] = true;
            r.Floats["play speed"] = 1;
        });
        var fnChair = Rec("f-chair", FcsRecordType.BuildingFunctionality, r =>
        {
            r.Ints["function"] = TownBuildings.ChairFunction;
            r.Floats["use range"] = 10;
            r.References["animation"] = [new("a-sit", 0, 0, 0)];
        });
        var quarter = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        var bench = Rec("b-bench", FcsRecordType.Building, r =>
        {
            r.Ints["max operators"] = maxOperators;
            r.References["functionality"] = [new("f-chair", 0, 0, 0)];
            for (int i = 0; i < nodeCount; i++)
                r.Instances.Add(new FcsInstance { Id = $"node{i}", Target = "n-use", Position = ThreeNodes[i], Rotation = quarter });
        });
        var stool = Rec("b-stool", FcsRecordType.Building, r =>
        {
            r.Ints["max operators"] = 1;
            r.References["functionality"] = [new("f-chair", 0, 0, 0)];
        });
        var faction = Rec("f-town", FcsRecordType.Faction);
        var town = Rec("town-0", FcsRecordType.Town, r =>
        {
            r.Floats["radius"] = 300;
            r.References["faction"] = [new("f-town", 0, 0, 0)];
        });
        var house = Rec("b-house", FcsRecordType.Building);
        return Db(node, sitAnim, fnChair, bench, stool, faction, town, house);
    }

    static (SimWorld World, PopulationData Data, ProductionSystem Prod, int TownNumber, int TownFaction) MakeWorld(
        GameDatabase db,
        FurnitureUse? benchUse = null,
        TownBuilding? townBuilding = null,
        params ITickSystem[] extra)
    {
        var placements = townBuilding is null ? Array.Empty<TownPlacement>() : [new TownPlacement("tp-0", "town-0", BenchAt, null)];
        var buildings = townBuilding is null ? null : new Dictionary<string, List<TownBuilding>> { ["tp-0"] = [townBuilding] };
        var data = PopulationData.Create(db, placements, buildings: buildings);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var prod = new ProductionSystem(db, BaseGame, BodyOptions.Default, new ItemFactory(db, BaseGame), null)
        {
            Furniture = benchUse is null ? null : new Dictionary<string, FurnitureUse> { [benchUse.Building] = benchUse },
        };
        var ai = new AiSystem(data);
        var world = new SimWorld(new WorldSettings { Seed = 7, PublishSnapshots = false }, walk,
            [new PlayerSystem(), new MovementSystem(new PathService(walk, true)), ai, prod, .. extra]);
        if (townBuilding is not null) world.Fixtures.RegisterSite(world, data, 0);
        var town = world.Buildings.AddTown(new Vector3(0, 300, 0), 0);
        int townFaction = data.FactionIndex("f-town");
        return (world, data, prod, town.Number, townFaction);
    }

    static TownBuilding BarBuilding(float benchYaw = 0, float benchPlacementYaw = 0)
    {
        var benchSpot = new HomeSpot(HomeSpotKind.Chair, BenchAt, benchYaw)
        {
            Record = "b-bench", PlacementYaw = benchPlacementYaw, FaithfulYaw = benchYaw, SitClip = "sitting chair",
        };
        var stoolSpot = new HomeSpot(HomeSpotKind.Chair, StoolAt, 0)
        {
            Record = "b-stool", SitClip = "sitting chair",
        };
        return new TownBuilding("bar1", "b-house", "Bar", BenchAt, 0, IsShop: false, IsBar: true,
            [new HomeSpot(HomeSpotKind.General, new Vector3(0, 300, 0), 0), benchSpot, stoolSpot])
        {
            Tables = [BenchAt + new Vector3(0, 0, 4)],
        };
    }

    static (Squad Squad, CharacterId[] Members) MakeSquad(SimWorld world, int count, TaskType goalType, int faction = 0,
        TownBuilding? home = null, int outpost = 0, bool autonomousPlayer = false, Vector3? spawnNear = null)
    {
        var goal = new AiGoal(new AiTask("t", "seat", goalType, TaskPriority.Fluff, TaskTargetType.Specific, TaskEndEvent.Nothing), 0, 100, 1);
        var board = new Blackboard([new(0, new AiPackage { Id = "p", Name = "seat", Roles = [[goal], [goal], [goal], [], []] })])
        {
            Outpost = outpost,
        };
        board.Update();
        board.Home = home;
        board.OwnHome = home;
        board.BarTable = goalType == TaskType.RelaxInTownPackage ? 0 : -1;
        var squad = new Squad
        {
            Id = world.Squads.NextId(), TemplateId = "t", Faction = faction, Ai = board, Autonomous = autonomousPlayer,
        };
        world.Squads.Add(squad);

        var origin = spawnNear ?? BenchAt + new Vector3(0, 0, 6);
        var members = new CharacterId[count];
        for (int i = 0; i < count; i++)
        {
            var cold = new CharacterCold
            {
                Name = $"M{i}", Race = Human, Stats = new CharacterStats(), Medical = MedicalState.Create(Human, 50),
                Inventory = new(), IsPlayer = autonomousPlayer, Faction = faction, SquadId = squad.Id,
            };
            cold.Ai = new AiMind { Squad = squad, Player = autonomousPlayer };
            var id = world.Characters.Spawn(new CharacterHot
            {
                Position = origin + new Vector3(i * 2 - count, 0, 0), Health = 100, WalkSpeed = 15, MaxSpeed = 40,
                Task = (byte)CharacterTask.Idle,
            }, cold, 0);
            squad.Members.Add(id);
            if (squad.Leader.IsNone) squad.Leader = id;
            members[i] = id;
        }

        return (squad, members);
    }

    sealed class SeatPolicy : ITickSystem, IFurniturePolicy
    {
        public Func<FurnitureNodeAsk, bool>? Allow { get; set; }
        public Func<FurnitureNodeAsk, int, int>? Priority { get; set; }
        public Func<FurnitureNodeAsk, string?, string?>? Clip { get; set; }

        public bool AllowsNode(SimWorld world, in FurnitureNodeAsk ask) => Allow?.Invoke(ask) ?? ask.Allowed;
        public int PriorityOf(SimWorld world, in FurnitureNodeAsk ask, int current) => Priority?.Invoke(ask, current) ?? current;
        public string? ClipOf(SimWorld world, in FurnitureNodeAsk ask, string? current) => Clip?.Invoke(ask, current) ?? current;
    }

    sealed class ReserveSeatFilter(string? seat) : IIdleSeatFilter
    {
        public string? Seat { get; set; } = seat;
        public bool Allows(SimWorld world, in IdleSeatAsk ask) => Seat is null || ask.Seat != Seat;
    }

    [Fact]
    public void Bar_patrons_share_a_registered_bench_and_overflow_to_stool()
    {
        var db = SeatDatabase(maxOperators: 3, nodeCount: 3);
        var bar = BarBuilding();
        var (owned, _, _, _, townFaction) = MakeWorld(db, new FurnitureUse("b-bench", []), bar);
        using var disposeWorld = owned;
        var (_, members) = MakeSquad(owned, 4, TaskType.RelaxInTownPackage, faction: townFaction, home: bar);

        // Run simulation so patrons claim spots, walk to them (stool is 30 units away), and sit down.
        for (int t = 0; t < 260; t++) owned.RunTick();

        var benchKey = $"{bar.Key}@seat0";
        var benchNodes = new HashSet<int>();
        int onStool = 0;
        for (int i = 0; i < members.Length; i++)
        {
            var id = members[i];
            var mind = owned.Characters.Cold(id.Slot)!.Ai!;
            Assert.Equal(CharacterTask.Rest, (CharacterTask)owned.Characters.Previous[id.Slot].Task);
            if (mind.SeatHold is { } hold && hold.Key == benchKey)
            {
                Assert.True(benchNodes.Add(hold.Node), $"Duplicate bench node {hold.Node}");
                Assert.True(Vector3.Distance(owned.Characters.Previous[id.Slot].Position, BenchAt + ThreeNodes[hold.Node]) < 0.1f);
            }
            else
            {
                Assert.True(Vector3.Distance(owned.Characters.Previous[id.Slot].Position, StoolAt) < 0.1f);
                onStool++;
            }
        }

        Assert.Equal(3, benchNodes.Count);
        Assert.Equal(1, onStool);
    }

    [Fact]
    public void Explicit_order_shares_free_spot_with_yielding_outpost_sitter_and_evicts_one_when_full()
    {
        var db = SeatDatabase(maxOperators: 2, nodeCount: 2);
        var (world, data, prod, number, _) = MakeWorld(db, new FurnitureUse("b-bench", []));
        using var owned = world;
        world.Player.Faction = 0;
        var bench = new BuildSite
        {
            Id = "outpost-bench", Record = "b-bench", Position = BenchAt, Owner = 0, Town = number, Materials = [], Complete = true,
        };
        world.Buildings.Add(bench);

        // One autonomous player-outpost sitter (YieldsSeat == true) claims a spot on the 2-node outpost bench.
        var (squad, members) = MakeSquad(world, 1, TaskType.SitAround, faction: 0, outpost: number, autonomousPlayer: true);
        var places = new TownPlaceIndex(data);
        places.Refresh(world, world.SystemOf<AiSystem>()!);
        var claims = new TownPlaceClaims(data);
        claims.Reserve(world);
        claims.ClaimSitting(world, squad.Ai!, squad, places);
        Assert.NotNull(world.Characters.Cold(members[0].Slot)!.Ai!.SitHold);
        int m0Node = world.Characters.Cold(members[0].Slot)!.Ai!.SitHold!.Value.Node;
        Assert.True(SquadAutonomy.YieldsSeat(world.Characters.Cold(members[0].Slot)!.Ai!));

        // Explicit player 1 takes the free spot (other node) WITHOUT evicting member 0!
        var p1 = world.Characters.Spawn(new CharacterHot { Position = BenchAt + new Vector3(4, 0, 2), Health = 100, WalkSpeed = 15, MaxSpeed = 40 },
            new CharacterCold { Name = "P1", Race = Human, Stats = new(), Medical = MedicalState.Create(Human, 50), Inventory = new(), IsPlayer = true, Faction = 0 }, 0);
        Assert.Equal(SeatAnswer.Seated, prod.SitOn(world, p1.Slot, bench.Id, (TaskType)SimulationExtensions.FirstModCode, TaskSource.Goal));
        Assert.Equal(m0Node, world.Characters.Cold(members[0].Slot)!.Ai!.SitHold?.Node);
        int p1Node = world.Furniture.HeldNodeOf(bench.Id, p1);
        Assert.True(p1Node >= 0 && p1Node != m0Node);

        // Now seat a second explicit player when bench is full (1 explicit + 1 yielding autonomous = 2/2):
        // CanSit succeeds and displaces the yielding autonomous sitter, leaving p1 untouched.
        var p2 = world.Characters.Spawn(new CharacterHot { Position = BenchAt + new Vector3(-4, 0, 2), Health = 100, WalkSpeed = 15, MaxSpeed = 40 },
            new CharacterCold { Name = "P2", Race = Human, Stats = new(), Medical = MedicalState.Create(Human, 50), Inventory = new(), IsPlayer = true, Faction = 0 }, 0);
        Assert.Equal(SeatAnswer.Seated, prod.CanSit(world, p2.Slot, bench.Id));
        Assert.Equal(SeatAnswer.Seated, prod.SitOn(world, p2.Slot, bench.Id, (TaskType)SimulationExtensions.FirstModCode, TaskSource.Goal));

        Assert.Null(world.Characters.Cold(members[0].Slot)!.Ai!.SitHold);
        Assert.Equal(p1Node, world.Furniture.HeldNodeOf(bench.Id, p1));
        Assert.Equal(m0Node, world.Furniture.HeldNodeOf(bench.Id, p2));
    }

    [Fact]
    public void Unregistered_bench_keeps_vanilla_one_sitter_rule()
    {
        var db = SeatDatabase(maxOperators: 3, nodeCount: 3);
        var bar = BarBuilding();
        var (world, data, _, _, townFaction) = MakeWorld(db, benchUse: null, bar);
        using var owned = world;
        var (squad, members) = MakeSquad(world, 3, TaskType.RelaxInTownPackage, faction: townFaction, home: bar);

        var claims = new TownPlaceClaims(data);
        claims.Reserve(world);
        claims.ClaimSeats(world, squad.Ai!, squad);

        int onBench = squad.Ai!.SeatClaims.Values.Count(s => s.Record == "b-bench");
        int onStool = squad.Ai!.SeatClaims.Values.Count(s => s.Record == "b-stool");
        Assert.Equal(1, onBench);
        Assert.Equal(1, onStool);
        Assert.All(members, id => Assert.Null(world.Characters.Cold(id.Slot)!.Ai!.SeatHold));
    }
}
