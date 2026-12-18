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
    public void StayInHome_residents_share_a_registered_home_bench()
    {
        var db = SeatDatabase(maxOperators: 3, nodeCount: 3);
        var benchSpot = new HomeSpot(HomeSpotKind.Chair, BenchAt, 0) { Record = "b-bench", SitClip = "sitting chair" };
        var house = new TownBuilding("home1", "b-house", "Home", BenchAt, 0, false, false, [benchSpot]);
        var (world, data, _, _, townFaction) = MakeWorld(db, new FurnitureUse("b-bench", []), house);
        using var owned = world;

        var (squad, members) = MakeSquad(world, 3, TaskType.StayInHome, faction: townFaction, home: house);
        var claims = new TownPlaceClaims(data);
        claims.Reserve(world);
        claims.ClaimSeats(world, squad.Ai!, squad);

        var nodes = new HashSet<int>();
        foreach (var id in members)
        {
            Assert.True(squad.Ai!.SeatClaims.ContainsKey(id.Slot));
            var hold = world.Characters.Cold(id.Slot)!.Ai!.SeatHold;
            Assert.NotNull(hold);
            Assert.True(nodes.Add(hold!.Value.Node));
        }

        Assert.Equal(3, nodes.Count);
    }

    [Fact]
    public void SitAround_townspeople_share_a_registered_outpost_bench()
    {
        var db = SeatDatabase(maxOperators: 3, nodeCount: 3);
        var (world, data, _, number, _) = MakeWorld(db, new FurnitureUse("b-bench", []));
        using var owned = world;
        var bench = new BuildSite
        {
            Id = "outpost-bench", Record = "b-bench", Position = BenchAt, Owner = 0, Town = number, Materials = [], Complete = true,
        };
        world.Buildings.Add(bench);

        var (squad, members) = MakeSquad(world, 4, TaskType.SitAround, outpost: number);
        var places = new TownPlaceIndex(data);
        places.Refresh(world, world.SystemOf<AiSystem>()!);
        var claims = new TownPlaceClaims(data);
        claims.Reserve(world);
        claims.ClaimSitting(world, squad.Ai!, squad, places);

        var nodes = new HashSet<int>();
        int claimed = 0;
        foreach (var id in members)
        {
            if (squad.Ai!.SitClaims.ContainsKey(id.Slot))
            {
                claimed++;
                var hold = world.Characters.Cold(id.Slot)!.Ai!.SitHold;
                Assert.NotNull(hold);
                Assert.Equal(bench.Id, hold!.Value.Key);
                Assert.True(nodes.Add(hold.Value.Node));
            }
            else
            {
                Assert.Null(world.Characters.Cold(id.Slot)!.Ai!.SitHold);
            }
        }

        Assert.Equal(3, claimed);
        Assert.Equal(3, nodes.Count);
    }

    [Fact]
    public void Autonomous_townspeople_and_explicit_SitOn_share_the_same_bench()
    {
        var db = SeatDatabase(maxOperators: 3, nodeCount: 3);
        var (world, data, prod, number, _) = MakeWorld(db, new FurnitureUse("b-bench", []));
        using var owned = world;
        var bench = new BuildSite
        {
            Id = "shared-bench", Record = "b-bench", Position = BenchAt, Owner = 0, Town = number, Materials = [], Complete = true,
        };
        world.Buildings.Add(bench);

        // One explicit SitOn sitter reserves a spot FIRST (before AI cadence runs).
        var guest1 = world.Characters.Spawn(new CharacterHot { Position = BenchAt + new Vector3(-4, 0, 2), Health = 100, WalkSpeed = 15, MaxSpeed = 40 },
            new CharacterCold { Name = "G1", Race = Human, Stats = new(), Medical = MedicalState.Create(Human, 50), Inventory = new(), Faction = 0 }, 0);
        Assert.Equal(SeatAnswer.Seated, prod.SitOn(world, guest1.Slot, bench.Id, (TaskType)SimulationExtensions.FirstModCode, TaskSource.Goal));

        // StampOperators reserves guest1's node immediately before AI claims run.
        world.IdleSeats.StampOperators(world);
        var (squad, members) = MakeSquad(world, 3, TaskType.SitAround, outpost: number);
        var places = new TownPlaceIndex(data);
        places.Refresh(world, world.SystemOf<AiSystem>()!);
        var claims = new TownPlaceClaims(data);
        claims.Reserve(world);
        claims.ClaimSitting(world, squad.Ai!, squad, places);

        // Exactly 2 of the 3 townspeople get the remaining 2 spots; none collides with guest1's node.
        int guestNode = world.Furniture.HeldNodeOf(bench.Id, guest1);
        Assert.True(guestNode >= 0);
        var aiNodes = new HashSet<int>();
        foreach (var id in members)
        {
            if (world.Characters.Cold(id.Slot)!.Ai!.SitHold is { } hold)
            {
                Assert.NotEqual(guestNode, hold.Node);
                Assert.True(aiNodes.Add(hold.Node));
            }
        }
        Assert.Equal(2, aiNodes.Count);

        // Bench is now full (1 explicit + 2 autonomous = 3/3): a 4th explicit sitter is refused.
        var guest2 = world.Characters.Spawn(new CharacterHot { Position = BenchAt + new Vector3(0, 0, 4), Health = 100, WalkSpeed = 15, MaxSpeed = 40 },
            new CharacterCold { Name = "G2", Race = Human, Stats = new(), Medical = MedicalState.Create(Human, 50), Inventory = new(), Faction = 0 }, 0);
        Assert.Equal(SeatAnswer.Taken, prod.CanSit(world, guest2.Slot, bench.Id));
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
    public void FurniturePolicy_priority_private_clip_faceNode_and_live_revocation_apply_to_town_sitters()
    {
        var db = SeatDatabase(maxOperators: 3, nodeCount: 3);
        bool allowNode1 = true;
        var policy = new SeatPolicy
        {
            Allow = ask => ask.Node != 1 || allowNode1,
            Clip = (ask, cur) => ask.Node == 1 ? "custom_sit" : cur,
        };
        var use = new FurnitureUse("b-bench",
        [
            new FurnitureNode { InstanceId = "node0", Private = true, Priority = 0, FaceNode = true },
            new FurnitureNode { InstanceId = "node1", Private = false, Priority = 0, FaceNode = true },
            new FurnitureNode { InstanceId = "node2", Private = false, Priority = 1, FaceNode = false },
        ]);
        // Bar owned by townFaction; bench table-facing yaw is PI/2 while placement yaw is 0.
        var bar = BarBuilding(benchYaw: MathF.PI / 2, benchPlacementYaw: 0);
        var (world, _, _, _, townFaction) = MakeWorld(db, use, bar, policy);
        using var owned = world;

        // Non-owner faction patron cannot take Private node0; priority 0 picks node1 before priority 1 node2.
        int visitorFaction = townFaction + 5;
        var (_, members) = MakeSquad(world, 1, TaskType.RelaxInTownPackage, faction: visitorFaction, home: bar);
        for (int t = 0; t < 120; t++) world.RunTick();

        var m0 = members[0];
        var mind = world.Characters.Cold(m0.Slot)!.Ai!;
        Assert.Equal(1, mind.SeatHold?.Node);
        Assert.Equal("custom_sit", mind.SitClip);
        Assert.Equal(0f, world.Characters.Next[m0.Slot].Yaw, 0.05f);   // FaceNode = true -> PlacementYaw (0), not table Yaw (PI/2)

        // Live policy revocation kicks the patron off node1 before the next package cadence!
        allowNode1 = false;
        world.RunTicks(1);
        Assert.Null(mind.SeatHold);
        Assert.NotEqual(CharacterTask.Rest, (CharacterTask)world.Characters.Previous[m0.Slot].Task);
    }

    [Fact]
    public void IdleSeatFilter_still_blocks_autonomous_claims_on_registered_shared_bench()
    {
        var db = SeatDatabase(maxOperators: 3, nodeCount: 3);
        var filter = new ReserveSeatFilter("outpost-bench");
        var (world, data, prod, number, _) = MakeWorld(db, new FurnitureUse("b-bench", []), townBuilding: null, filter);
        using var owned = world;
        var bench = new BuildSite
        {
            Id = "outpost-bench", Record = "b-bench", Position = BenchAt, Owner = 0, Town = number, Materials = [], Complete = true,
        };
        world.Buildings.Add(bench);

        var (squad, _) = MakeSquad(world, 2, TaskType.SitAround, outpost: number);
        var places = new TownPlaceIndex(data);
        places.Refresh(world, world.SystemOf<AiSystem>()!);
        var claims = new TownPlaceClaims(data);
        claims.Reserve(world);
        claims.ClaimSitting(world, squad.Ai!, squad, places);
        Assert.Empty(squad.Ai!.SitClaims);

        // Explicit SitOn is unaffected by IIdleSeatFilter.
        var guest = world.Characters.Spawn(new CharacterHot { Position = BenchAt, Health = 100, WalkSpeed = 15, MaxSpeed = 40 },
            new CharacterCold { Name = "G", Race = Human, Stats = new(), Medical = MedicalState.Create(Human, 50), Inventory = new(), Faction = 0 }, 0);
        Assert.Equal(SeatAnswer.Seated, prod.CanSit(world, guest.Slot, bench.Id));
    }

    [Fact]
    public void Autonomous_and_explicit_sitters_share_clip_clock_and_FurnitureUsers_lists_both()
    {
        var db = SeatDatabase(maxOperators: 3, nodeCount: 3);
        var bar = BarBuilding();
        var (world, _, prod, _, townFaction) = MakeWorld(db, new FurnitureUse("b-bench", []), bar);
        using var owned = world;
        string seatKey = $"{bar.Key}@seat0";

        // Seat 2 autonomous bar patrons; no Machine exists for seatKey yet!
        var (_, patrons) = MakeSquad(world, 2, TaskType.RelaxInTownPackage, faction: townFaction, home: bar);
        for (int t = 0; t < 150; t++) world.RunTick();

        var p0Cold = world.Characters.Cold(patrons[0].Slot)!;
        var p1Cold = world.Characters.Cold(patrons[1].Slot)!;
        Assert.NotNull(p0Cold.OperateClipStart);
        Assert.Equal(p0Cold.OperateClipStart, p1Cold.OperateClipStart);

        // FurnitureUsers lists both autonomous patrons even with zero Machine created!
        Assert.Null(world.Machines.Find(seatKey));
        var users = new List<FurnitureUser>();
        prod.FurnitureUsers(world, seatKey, users);
        Assert.Equal(2, users.Count);
        Assert.All(users, u => Assert.True(u.Arrived && u.Node >= 0));

        // Now seat a 3rd character explicitly via SitOn during a serial phase (just as a code mod does): it joins the SAME clip clock!
        var guest = world.Characters.Spawn(new CharacterHot { Position = BenchAt + new Vector3(4, 0, 2), Health = 100, WalkSpeed = 15, MaxSpeed = 40 },
            new CharacterCold { Name = "G", Race = Human, Stats = new(), Medical = MedicalState.Create(Human, 50), Inventory = new(), Faction = townFaction }, 0);
        SeatAnswer? sitAnswer = null;
        world.AfterPhase = (w, phase) =>
        {
            if (phase == "inputs" && sitAnswer is null)
                sitAnswer = prod.SitOn(w, guest.Slot, seatKey, (TaskType)SimulationExtensions.FirstModCode, TaskSource.Goal);
        };
        for (int t = 0; t < 90; t++) world.RunTick();
        world.AfterPhase = null;
        Assert.Equal(SeatAnswer.Seated, sitAnswer);

        var guestCold = world.Characters.Cold(guest.Slot)!;
        Assert.True(guestCold.Operating);
        Assert.Equal(p0Cold.OperateClipStart, guestCold.OperateClipStart);

        // AnimationSystem produces identical HeldTime for resting autonomous and operating explicit sitters.
        var defs = new AnimationDefinition[]
        {
            new() { Id = "sit", Name = "sitting chair", Clip = "sitting chair", Loop = true, PlaySpeed = 1f },
        };
        var lengths = new AnimationLengths().Add("sitting chair", 4f);
        var anim = new AnimationSystem(new AnimationLibrary(defs), lengths);
        var aAuto = new CharacterAnimation();
        var aExpl = new CharacterAnimation();
        var scratchL = new List<(int, float)>();
        var scratchU = new List<(int, float)>();
        long tick = p0Cold.OperateClipStart!.Value + 30;
        anim.Update(aAuto, p0Cold, 0, 1f / 30f, 1, 1, tick, scratchL, scratchU, task: CharacterTask.Rest);
        anim.Update(aExpl, guestCold, 0, 1f / 30f, 1, 2, tick, scratchL, scratchU, task: CharacterTask.Operate);
        Assert.Equal(1.0f, aAuto.HeldTime, 0.01f);
        Assert.Equal(aAuto.HeldTime, aExpl.HeldTime, 0.001f);

        // FurnitureUsers now lists all 3 users (2 autonomous + 1 explicit) on distinct nodes.
        prod.FurnitureUsers(world, seatKey, users);
        Assert.Equal(3, users.Count);
        Assert.Equal(3, users.Select(u => u.Node).Distinct().Count());
    }

    [Fact]
    public void Save_load_preserves_resting_townspeople_on_their_exact_nodes()
    {
        var db = SeatDatabase(maxOperators: 3, nodeCount: 3);
        var bar = BarBuilding();
        var (world, data, _, _, townFaction) = MakeWorld(db, new FurnitureUse("b-bench", []), bar);
        using var owned = world;

        // Slot 0 is a walker standing near node 1; slots 1 and 2 are ALREADY resting physically on nodes 1 and 2 (post-load state).
        var (squad, members) = MakeSquad(world, 3, TaskType.RelaxInTownPackage, faction: townFaction, home: bar);
        world.Characters.Next[members[0].Slot].Position = BenchAt + ThreeNodes[1] + new Vector3(0, 0, 2);
        world.Characters.Next[members[0].Slot].Task = (byte)CharacterTask.Idle;
        world.Characters.Next[members[1].Slot].Position = BenchAt + ThreeNodes[1];
        world.Characters.Next[members[1].Slot].Task = (byte)CharacterTask.Rest;
        world.Characters.Next[members[2].Slot].Position = BenchAt + ThreeNodes[2];
        world.Characters.Next[members[2].Slot].Task = (byte)CharacterTask.Rest;

        var claims = new TownPlaceClaims(data);
        claims.Reserve(world);
        claims.ClaimSeats(world, squad.Ai!, squad);

        Assert.Equal(0, world.Characters.Cold(members[0].Slot)!.Ai!.SeatHold?.Node);
        Assert.Equal(1, world.Characters.Cold(members[1].Slot)!.Ai!.SeatHold?.Node);
        Assert.Equal(2, world.Characters.Cold(members[2].Slot)!.Ai!.SeatHold?.Node);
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

    [Fact]
    public void Steady_state_shared_seat_claims_and_revalidation_allocate_zero_bytes()
    {
        var db = SeatDatabase(maxOperators: 3, nodeCount: 3);
        var policy = new SeatPolicy();
        var bar = BarBuilding();
        var (world, data, _, _, townFaction) = MakeWorld(db, new FurnitureUse("b-bench", []), bar, policy);
        using var owned = world;
        var (squad, _) = MakeSquad(world, 3, TaskType.RelaxInTownPackage, faction: townFaction, home: bar);
        var claims = new TownPlaceClaims(data);
        var places = new TownPlaceIndex(data);
        places.Refresh(world, world.SystemOf<AiSystem>()!);

        // Warm up caches and holder arrays.
        for (int i = 0; i < 4; i++)
        {
            claims.Reserve(world);
            claims.ClaimSeats(world, squad.Ai!, squad);
            claims.ClaimSitting(world, squad.Ai!, squad, places);
            claims.RevalidateSeats(world);
        }

        // Direct shared-seat validation (StillHoldsSharedSeat + SeatKeyOf + IFurniturePolicy) allocates zero bytes,
        // and Reserve/ClaimSeats/ClaimSitting/RevalidateSeats add zero allocations over unregistered vanilla claims.
        var m0 = squad.Members[0];
        var hold = world.Characters.Cold(m0.Slot)!.Ai!.SeatHold!.Value;
        long beforeDirect = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            Assert.True(TownPlaceClaims.StillHoldsSharedSeat(world, m0.Slot, m0, in hold));
            Assert.NotNull(FixtureRegistry.SeatKeyOf(bar, bar.Spots[1]));
        }
        long directAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeDirect;
        Assert.Equal(0, directAlloc);

        long beforeShared = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++)
        {
            claims.Reserve(world);
            claims.ClaimSeats(world, squad.Ai!, squad);
            claims.ClaimSitting(world, squad.Ai!, squad, places);
            claims.RevalidateSeats(world);
        }
        long sharedAlloc = GC.GetAllocatedBytesForCurrentThread() - beforeShared;

        // Compare against identical unregistered world: shared furniture adds <= 0 bytes!
        var barPlain = BarBuilding();
        var (worldPlain, dataPlain, _, _, townFactionPlain) = MakeWorld(db, benchUse: null, barPlain);
        using var ownedPlain = worldPlain;
        var (squadPlain, _) = MakeSquad(worldPlain, 3, TaskType.RelaxInTownPackage, faction: townFactionPlain, home: barPlain);
        var claimsPlain = new TownPlaceClaims(dataPlain);
        var placesPlain = new TownPlaceIndex(dataPlain);
        placesPlain.Refresh(worldPlain, worldPlain.SystemOf<AiSystem>()!);
        for (int i = 0; i < 4; i++)
        {
            claimsPlain.Reserve(worldPlain);
            claimsPlain.ClaimSeats(worldPlain, squadPlain.Ai!, squadPlain);
            claimsPlain.ClaimSitting(worldPlain, squadPlain.Ai!, squadPlain, placesPlain);
            claimsPlain.RevalidateSeats(worldPlain);
        }
        long beforePlain = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++)
        {
            claimsPlain.Reserve(worldPlain);
            claimsPlain.ClaimSeats(worldPlain, squadPlain.Ai!, squadPlain);
            claimsPlain.ClaimSitting(worldPlain, squadPlain.Ai!, squadPlain, placesPlain);
            claimsPlain.RevalidateSeats(worldPlain);
        }
        long plainAlloc = GC.GetAllocatedBytesForCurrentThread() - beforePlain;
        Assert.True(sharedAlloc <= plainAlloc, $"sharedAlloc={sharedAlloc} > plainAlloc={plainAlloc}");
    }

    [Fact]
    public void Multi_threaded_parallel_think_matches_single_thread_hash_and_clip_clocks()
    {
        static (ulong Hash, long?[] Starts, string?[] Clips) RunParallel(int threads, int minPartition)
        {
            var db = SeatDatabase(maxOperators: 3, nodeCount: 3);
            bool revokeNode1 = false;
            string activeClip = "sitting chair";
            var policy = new SeatPolicy
            {
                Allow = ask => !revokeNode1 || ask.Node != 1,
                Clip = (_, _) => activeClip,
            };
            var bench1 = new HomeSpot(HomeSpotKind.Chair, BenchAt, 0) { Record = "b-bench", SitClip = "sitting chair" };
            var bench2 = new HomeSpot(HomeSpotKind.Chair, BenchAt + new Vector3(0, 0, 14), 0) { Record = "b-bench", SitClip = "sitting chair" };
            var bar = new TownBuilding("bar1", "b-house", "Bar", BenchAt, 0, IsShop: false, IsBar: true,
                [new HomeSpot(HomeSpotKind.General, new Vector3(0, 300, 0), 0), bench1, bench2])
            {
                Tables = [BenchAt + new Vector3(0, 0, 4)],
            };
            var placements = new[] { new TownPlacement("tp-0", "town-0", BenchAt, null) };
            var buildings = new Dictionary<string, List<TownBuilding>> { ["tp-0"] = [bar] };
            var data = PopulationData.Create(db, placements, buildings: buildings);
            var walk = new OpenGroundWalkability(SyntheticTown.Ground);
            var prod = new ProductionSystem(db, BaseGame, BodyOptions.Default, new ItemFactory(db, BaseGame), null)
            {
                Furniture = new Dictionary<string, FurnitureUse> { ["b-bench"] = new("b-bench", []) },
            };
            var ai = new AiSystem(data);
            using var world = new SimWorld(new WorldSettings { Seed = 11, PublishSnapshots = false, Threads = threads, MinPartitionSize = minPartition },
                walk, [new PlayerSystem(), new MovementSystem(new PathService(walk, true)), ai, prod, policy]);
            world.Fixtures.RegisterSite(world, data, 0);
            int townFaction = data.FactionIndex("f-town");

            var (_, patrons) = MakeSquad(world, 6, TaskType.RelaxInTownPackage, faction: townFaction, home: bar);
            for (int t = 0; t < 180; t++)
            {
                if (t == 120) activeClip = "tavern_toast";
                if (t == 145) revokeNode1 = true;
                world.RunTick();
            }

            return (
                world.StateHash(),
                patrons.Select(p => world.Characters.Cold(p.Slot)!.OperateClipStart).ToArray(),
                patrons.Select(p => world.Characters.Cold(p.Slot)!.Ai!.SitClip).ToArray()
            );
        }

        var single = RunParallel(threads: 1, minPartition: 64);
        var multi = RunParallel(threads: 4, minPartition: 1);

        Assert.Equal(single.Hash, multi.Hash);
        Assert.Equal(single.Starts, multi.Starts);
        Assert.Equal(single.Clips, multi.Clips);
        Assert.Contains("tavern_toast", multi.Clips);
    }

    [Fact]
    public void Unseeded_post_load_CanSit_respects_physically_resting_townspeople_on_shared_bench()
    {
        var db = SeatDatabase(maxOperators: 3, nodeCount: 3);
        var bar = BarBuilding();
        var (world, _, prod, _, townFaction) = MakeWorld(db, new FurnitureUse("b-bench", []), bar);
        using var owned = world;
        string seatKey = $"{bar.Key}@seat0";

        // Simulate post-load: 3 non-yielding patrons physically resting on all 3 nodes BEFORE HoldNode or AiSystem has run.
        var (_, patrons) = MakeSquad(world, 3, TaskType.RelaxInTownPackage, faction: townFaction, home: bar);
        for (int i = 0; i < 3; i++)
        {
            world.Characters.Place(patrons[i].Slot, BenchAt + ThreeNodes[i], 0, CharacterTask.Rest);
            world.Characters.Cold(patrons[i].Slot)!.Ai!.SitClip = "sitting chair";
        }

        // Unseeded CanSit and SitOn must refuse cleanly because all 3 nodes are physically occupied!
        var guest = world.Characters.Spawn(new CharacterHot { Position = BenchAt + new Vector3(0, 0, 2), Health = 100, WalkSpeed = 15, MaxSpeed = 40 },
            new CharacterCold { Name = "Guest", Race = Human, Stats = new(), Medical = MedicalState.Create(Human, 50), Inventory = new(), Faction = townFaction }, 0);
        Assert.Equal(SeatAnswer.Taken, prod.CanSit(world, guest.Slot, seatKey));
        Assert.Equal(SeatAnswer.Taken, prod.SitOn(world, guest.Slot, seatKey, (TaskType)SimulationExtensions.FirstModCode, TaskSource.Goal));
    }

    [Fact]
    public void Yielding_eviction_succeeds_when_maxUsers_below_nodeCount_and_yielding_node_is_disallowed()
    {
        var db = SeatDatabase(maxOperators: 2, nodeCount: 3);
        var policy = new SeatPolicy
        {
            // Explicit player P1 is disallowed from node 1, while yielding outpost sitter occupies node 1.
            Allow = ask => !(ask.Node == 1 && ask.Character.Slot == 2),
        };
        var (world, data, prod, number, _) = MakeWorld(db, new FurnitureUse("b-bench", []), townBuilding: null, policy);
        using var owned = world;
        world.Player.Faction = 0;

        var bench = new BuildSite
        {
            Id = world.Buildings.NewId(WorldLayout.ZoneOf(BenchAt.X, BenchAt.Z)),
            Record = "b-bench", Name = "Bench", Position = BenchAt, Owner = 0, Town = number, Materials = [], Complete = true, Public = true,
        };
        world.Buildings.Add(bench);

        // Slot 0: non-yielding explicit sitter on node 0.
        var p0 = world.Characters.Spawn(new CharacterHot { Position = BenchAt + ThreeNodes[0], Health = 100, WalkSpeed = 15, MaxSpeed = 40 },
            new CharacterCold { Name = "P0", Race = Human, Stats = new(), Medical = MedicalState.Create(Human, 50), Inventory = new(), IsPlayer = true, Faction = 0 }, 0);
        Assert.Equal(SeatAnswer.Seated, prod.SitOn(world, p0.Slot, bench.Id, (TaskType)SimulationExtensions.FirstModCode, TaskSource.Goal));

        // Slot 1: yielding autonomous outpost sitter takes node 1 (nearest).
        var (squad, members) = MakeSquad(world, 1, TaskType.SitAround, faction: 0, outpost: number, autonomousPlayer: true, spawnNear: BenchAt + ThreeNodes[1]);
        var places = new TownPlaceIndex(data);
        places.Refresh(world, world.SystemOf<AiSystem>()!);
        var claims = new TownPlaceClaims(data);
        claims.Reserve(world);
        claims.ClaimSitting(world, squad.Ai!, squad, places);
        Assert.Equal(1, world.Characters.Cold(members[0].Slot)!.Ai!.SitHold?.Node);

        // Slot 2: explicit sitter P1 (disallowed from node 1!) wants to sit. Capacity is 2/2 (node 2 is free and allowed).
        // CanSit must agree with HoldNode: evict yielding sitter on node 1 and seat P1 on free allowed node 2!
        var p1 = world.Characters.Spawn(new CharacterHot { Position = BenchAt + ThreeNodes[2] + new Vector3(0, 0, 1), Health = 100, WalkSpeed = 15, MaxSpeed = 40 },
            new CharacterCold { Name = "P1", Race = Human, Stats = new(), Medical = MedicalState.Create(Human, 50), Inventory = new(), IsPlayer = true, Faction = 0 }, 0);
        Assert.Equal(2, p1.Slot);
        Assert.Equal(SeatAnswer.Seated, prod.CanSit(world, p1.Slot, bench.Id));
        Assert.Equal(SeatAnswer.Seated, prod.SitOn(world, p1.Slot, bench.Id, (TaskType)SimulationExtensions.FirstModCode, TaskSource.Goal));
        Assert.Null(world.Characters.Cold(members[0].Slot)!.Ai!.SitHold);
        Assert.Equal(2, world.Furniture.HeldNodeOf(bench.Id, p1));
        Assert.Equal(0, world.Furniture.HeldNodeOf(bench.Id, p0));
    }

    [Fact]
    public void Reused_slot_and_incapacitated_sitter_never_corrupt_shared_seat_holds_or_FurnitureUsers()
    {
        var db = SeatDatabase(maxOperators: 3, nodeCount: 3);
        var bar = BarBuilding();
        var (world, data, prod, _, townFaction) = MakeWorld(db, new FurnitureUse("b-bench", []), bar);
        using var owned = world;
        string seatKey = $"{bar.Key}@seat0";

        // Squad 1 claims a spot for slot 0; slot 0 dies/despawns and is reused by Squad 2 on the same bench.
        var (sq1, m1) = MakeSquad(world, 1, TaskType.RelaxInTownPackage, faction: townFaction, home: bar);
        var claims = new TownPlaceClaims(data);
        claims.Reserve(world);
        claims.ClaimSeats(world, sq1.Ai!, sq1);
        int reusedSlot = m1[0].Slot;
        Assert.NotNull(world.Characters.Cold(reusedSlot)!.Ai!.SeatHold);

        world.Characters.Remove(m1[0]);
        var (sq2, m2) = MakeSquad(world, 1, TaskType.RelaxInTownPackage, faction: townFaction, home: bar);
        Assert.Equal(reusedSlot, m2[0].Slot);
        claims.Reserve(world);
        claims.ClaimSeats(world, sq2.Ai!, sq2);
        var sq2Hold = world.Characters.Cold(reusedSlot)!.Ai!.SeatHold;
        Assert.NotNull(sq2Hold);

        // Squad 1's RevalidateSeats and ClaimSeats must drop its stale slot claim without clobbering Squad 2's live hold!
        claims.RevalidateSeats(world);
        Assert.Equal(sq2Hold, world.Characters.Cold(reusedSlot)!.Ai!.SeatHold);
        Assert.Equal(sq2Hold!.Value.Node, world.Furniture.HeldNodeOf(seatKey, m2[0]));
        claims.ClaimSeats(world, sq1.Ai!, sq1);
        Assert.Equal(sq2Hold, world.Characters.Cold(reusedSlot)!.Ai!.SeatHold);

        // Incapacitating Squad 2's member prunes its hold and excludes it from FurnitureUsers.
        var m2Cold = world.Characters.Cold(reusedSlot)!;
        m2Cold.Medical!.KnockOut(30);
        Assert.True(m2Cold.Medical.Incapacitated);
        var users = new List<FurnitureUser>();
        prod.FurnitureUsers(world, seatKey, users);
        Assert.Empty(users);

        claims.RevalidateSeats(world);
        Assert.Null(m2Cold.Ai!.SeatHold);
        Assert.Equal(-1, world.Furniture.HeldNodeOf(seatKey, m2[0]));
    }

    [Fact]
    public void Dual_goal_release_keeps_remaining_hold_and_clip_clock_intact()
    {
        var db = SeatDatabase(maxOperators: 3, nodeCount: 3);
        var bar = BarBuilding();
        var (world, data, _, _, townFaction) = MakeWorld(db, new FurnitureUse("b-bench", []), bar);
        using var owned = world;
        string seatKey = $"{bar.Key}@seat0";

        var (squad, members) = MakeSquad(world, 1, TaskType.RelaxInTownPackage, faction: townFaction, home: bar);
        var claims = new TownPlaceClaims(data);
        claims.Reserve(world);
        claims.ClaimSeats(world, squad.Ai!, squad);
        var cold = world.Characters.Cold(members[0].Slot)!;
        var hold = cold.Ai!.SeatHold!.Value;
        cold.Ai.SitHold = hold;
        cold.OperateClipStart = 42;

        // Releasing SeatHold while SitHold still holds the same bench keeps both Furniture reservation and OperateClipStart.
        TownPlaceClaims.ReleaseAiHold(world, members[0].Slot, sitting: false);
        Assert.Null(cold.Ai.SeatHold);
        Assert.Equal(hold, cold.Ai.SitHold);
        Assert.Equal(hold.Node, world.Furniture.HeldNodeOf(seatKey, members[0]));
        Assert.Equal(42, cold.OperateClipStart);

        // Releasing the last hold frees both Furniture reservation and OperateClipStart.
        TownPlaceClaims.ReleaseAiHold(world, members[0].Slot, sitting: true);
        Assert.Null(cold.Ai.SitHold);
        Assert.Equal(-1, world.Furniture.HeldNodeOf(seatKey, members[0]));
        Assert.Null(cold.OperateClipStart);
    }
}
