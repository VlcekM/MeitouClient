using System.Numerics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.World;
using Meitou.Modding;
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
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Furniture a code mod registered for use by several at once (docs/modding.md "Furniture use", docs/game/buildings-production.md "Work distance"):
/// own work spots, node priorities, clips, private nodes, instance-id targeting, composable <see cref="IFurniturePolicy"/> stacking and fault
/// isolation, minimum crew on machines and training dummies, failed-path safety, hauler exclusion, post-load node seeding, and synced clips locally
/// and through the server animation proxy; any unregistered furniture stays as the game.
/// </summary>
public class FurnitureUseTests
{
    const int PlayerFaction = 2;

    const string Water = "50-f", Mine = "62-f", Bench = "72-f", Dummy = "82-f", BedRec = "92-f", Fuel = "51-f";

    static readonly Vector3[] MineNodes = [new(-15, 0, 15), new(15, 0, 15), new(0, 0, -15)];
    static readonly Vector3[] BenchNodes = [Vector3.Zero, new(6, 0, 0), new(-6, 0, 0)];
    static readonly Vector3[] DummyNodes = [new(-10, 0, 10), new(10, 0, 10)];

    static readonly Vector3 MineAt = new(1000, 300, 2000), BenchAt = new(1300, 300, 2000), DummyAt = new(1600, 300, 2000);

    sealed class Rig : IDisposable
    {
        public SimWorld World { get; }
        public ProductionSystem Production { get; }
        public GameDatabase Db { get; }
        public string MineSite { get; }
        public string BenchSite { get; }
        public string DummySite { get; }
        readonly Squad _squad;

        public Rig(int operators = 2, IWalkability? ground = null, IReadOnlyDictionary<string, FurnitureUse>? furniture = null,
            ITickSystem[]? extraSystems = null, bool mineNeedsInput = false)
        {
            Db = Database(operators, mineNeedsInput);
            var walk = ground ?? new OpenGroundWalkability(SyntheticTown.Ground);
            Production = new ProductionSystem(Db, BaseGame, BodyOptions.Default, new ItemFactory(Db, BaseGame), null) { Furniture = furniture };
            List<ITickSystem> systems = [new PlayerSystem(), new MovementSystem(new PathService(walk, true)), Production];
            if (extraSystems is not null) systems.AddRange(extraSystems);
            World = new SimWorld(new WorldSettings { Seed = 5, PublishSnapshots = false }, walk, systems);
            World.Player.Faction = PlayerFaction;

            _squad = new Squad { Id = World.Squads.NextId(), TemplateId = "t", Faction = PlayerFaction };
            World.Squads.Add(_squad);
            MineSite = Place(Mine, MineAt);
            BenchSite = Place(Bench, BenchAt);
            DummySite = Place(Dummy, DummyAt);
        }

        string Place(string record, Vector3 at)
        {
            string id = World.Buildings.NewId(WorldLayout.ZoneOf(at.X, at.Z));
            World.Buildings.Add(new BuildSite { Id = id, Record = record, Position = at, Owner = PlayerFaction, Town = 1, Materials = [], Complete = true });
            return id;
        }

        internal static GameDatabase Database(int operators, bool mineNeedsInput = false)
        {
            var node = SyntheticTown.Rec("70-f", FcsRecordType.Building, "Use node");
            node.Bools["is node"] = true;
            node.Ints["node type"] = 4;

            var water = SyntheticTown.Rec(Water, FcsRecordType.Item, "Water");
            water.Floats["weight kg"] = 1;
            water.Ints["stackable"] = 100;

            var fuel = SyntheticTown.Rec(Fuel, FcsRecordType.Item, "Fuel");
            fuel.Floats["weight kg"] = 1;
            fuel.Ints["stackable"] = 100;

            var dig = SyntheticTown.Rec("61-f", FcsRecordType.BuildingFunctionality, "dig");
            dig.Ints["function"] = MachineData.MineFunction;
            dig.Ints["stat used"] = (int)StatsEnumerated.Labouring;
            dig.Floats["production mult"] = 0.05f;
            dig.References["produces"] = [new FcsReference(Water, 10, 0, 0)];
            if (mineNeedsInput) dig.References["consumes"] = [new FcsReference(Fuel, 1, 10, 0)];

            var mine = SyntheticTown.Rec(Mine, FcsRecordType.Building, "Mine");
            mine.Ints["max operators"] = operators;
            mine.References["functionality"] = [SyntheticTown.Ref("61-f")];
            for (int i = 0; i < MineNodes.Length; i++)
                mine.Instances.Add(new FcsInstance { Id = $"node_{i}", Target = "70-f", Position = MineNodes[i] });

            var sit = SyntheticTown.Rec("71-f", FcsRecordType.BuildingFunctionality, "chair-fixed");
            sit.Ints["function"] = TownBuildings.ChairFunction;
            var bench = SyntheticTown.Rec(Bench, FcsRecordType.Building, "Bench");
            bench.Ints["max operators"] = 3;
            bench.References["functionality"] = [SyntheticTown.Ref("71-f")];
            var quarter = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
            for (int i = 0; i < BenchNodes.Length; i++)
                bench.Instances.Add(new FcsInstance { Id = $"{i}", Target = "70-f", Position = BenchNodes[i], Rotation = quarter });

            var trainFn = SyntheticTown.Rec("81-f", FcsRecordType.BuildingFunctionality, "training");
            trainFn.Ints["function"] = MachineData.TrainingFunction;
            trainFn.Ints["stat used"] = (int)StatsEnumerated.MeleeAttack;
            trainFn.Strings["animation"] = "training dummy";
            var dummy = SyntheticTown.Rec(Dummy, FcsRecordType.Building, "Sparring Ring");
            dummy.Ints["max operators"] = 2;
            dummy.Floats["output rate"] = 40;
            dummy.References["functionality"] = [SyntheticTown.Ref("81-f")];
            for (int i = 0; i < DummyNodes.Length; i++)
                dummy.Instances.Add(new FcsInstance { Id = $"spar_{i}", Target = "70-f", Position = DummyNodes[i] });

            var bedFn = SyntheticTown.Rec("91-f", FcsRecordType.BuildingFunctionality, "Bed");
            bedFn.Ints["function"] = TownBuildings.BedFunction;
            var bed = SyntheticTown.Rec(BedRec, FcsRecordType.Building, "Double Bed");
            bed.Ints["max operators"] = 2;
            bed.References["functionality"] = [SyntheticTown.Ref("91-f")];
            bed.Instances.Add(new FcsInstance { Id = "left", Target = "70-f", Position = new(-12, 0, 0) });
            bed.Instances.Add(new FcsInstance { Id = "right", Target = "70-f", Position = new(12, 0, 0) });

            var file = new FcsFile();
            file.Records.AddRange([node, water, fuel, dig, mine, sit, bench, trainFn, dummy, bedFn, bed]);
            var db = new GameDatabase();
            db.Apply(file, "furniture.mod");
            return db;
        }

        public CharacterId Spawn(Vector3 offset, int faction = PlayerFaction, Vector3? from = null)
        {
            var stats = new CharacterStats();
            stats[StatsEnumerated.Labouring] = 50;
            stats[StatsEnumerated.MeleeAttack] = 1;
            var cold = new CharacterCold
            {
                Name = "W", Race = Human, Stats = stats, Medical = MedicalState.Create(Human, 50), Inventory = new(),
                IsPlayer = faction == PlayerFaction, Faction = faction, SquadId = _squad.Id,
            };
            var id = World.Characters.Spawn(new CharacterHot
            {
                Position = (from ?? MineAt) + offset, MaxSpeed = 40, WalkSpeed = 15, Task = (byte)CharacterTask.Idle,
            }, cold, 0);
            _squad.Members.Add(id);
            if (_squad.Leader.IsNone) _squad.Leader = id;
            return id;
        }

        public void Order(params CharacterId[] workers) => World.Commands.Enqueue(new OperateOrder(workers, MineSite) { Tick = World.Tick });

        public void OrderSite(string site, params CharacterId[] workers) => World.Commands.Enqueue(new OperateOrder(workers, site) { Tick = World.Tick });

        public SeatAnswer Sit(CharacterId id) =>
            Production.SitOn(World, id.Slot, BenchSite, (TaskType)SimulationExtensions.FirstModCode, TaskSource.Goal);

        public void Run(int ticks = 400) => World.RunTicks(ticks);

        public CharacterCold Cold(CharacterId id) => World.Characters.Cold(id.Slot)!;

        public Vector2 Flat(CharacterId id, Vector3 origin)
        {
            var p = World.Characters.Next[id.Slot].Position - origin;
            return new Vector2(p.X, p.Z);
        }

        public Machine MineMachine => World.Machines.Find(MineSite)!;

        public void Dispose() => World.Dispose();
    }

    sealed class HoledGround(Func<float, float, float> ground, Vector2 centre, float radius) : IWalkability
    {
        public float GroundHeight(float x, float z) => ground(x, z);

        public bool IsWalkable(float x, float z) => Vector2.Distance(new(x, z), centre) >= radius;

        public PathResult FindPath(Vector3 from, Vector3 to)
        {
            var end = Flat(to);
            if (!IsWalkable(end.X, end.Y)) end = centre + Vector2.Normalize(Flat(from) - centre) * (radius + 0.1f);
            var start = new Vector3(from.X, ground(from.X, from.Z), from.Z);
            return new([start, new(end.X, ground(end.X, end.Y), end.Y)]);
        }
    }

    sealed class BlockedWalkability(float groundY) : IWalkability
    {
        public float GroundHeight(float x, float z) => groundY;
        public bool IsWalkable(float x, float z) => true;
        public PathResult FindPath(Vector3 from, Vector3 to) => new([]);
    }

    sealed class CustomPolicy : IFurniturePolicy
    {
        public Func<SimWorld, FurnitureNodeAsk, bool>? Allow { get; init; }
        public Func<SimWorld, FurnitureNodeAsk, int, int>? Priority { get; init; }
        public Func<SimWorld, FurnitureNodeAsk, string?, string?>? Clip { get; init; }
        public Func<SimWorld, FurnitureCrewAsk, bool>? Ready { get; init; }
        public Func<SimWorld, FurnitureCrewAsk, string?, string?>? Goal { get; init; }

        public bool AllowsNode(SimWorld world, in FurnitureNodeAsk ask) => Allow?.Invoke(world, ask) ?? ask.Allowed;
        public int PriorityOf(SimWorld world, in FurnitureNodeAsk ask, int current) => Priority?.Invoke(world, ask, current) ?? current;
        public string? ClipOf(SimWorld world, in FurnitureNodeAsk ask, string? current) => Clip?.Invoke(world, ask, current) ?? current;
        public bool CrewReady(SimWorld world, in FurnitureCrewAsk ask) => Ready?.Invoke(world, ask) ?? ask.Ready;
        public string? WaitGoal(SimWorld world, in FurnitureCrewAsk ask, string? current) => Goal?.Invoke(world, ask, current) ?? current;
    }

    static Dictionary<string, FurnitureUse> Uses(params FurnitureUse[] items) =>
        items.ToDictionary(u => u.Building, StringComparer.Ordinal);

    static Vector2 Flat(Vector3 v) => new(v.X, v.Z);

    static void On(Vector3 node, Vector2 at) => Assert.True(Vector2.Distance(Flat(node), at) < 0.05f, $"{at}, not on {node}");

    // ------------------------------------------------------------------ own work spots

    [Fact]
    public void Workers_at_a_machine_for_two_take_a_node_each()
    {
        using var rig = new Rig(furniture: Uses(new FurnitureUse(Mine, [])));
        var first = rig.Spawn(new(-15, 0, 40));
        var second = rig.Spawn(new(-14, 0, 42));
        rig.Order(first, second);

        rig.Run();

        On(MineNodes[0], rig.Flat(first, MineAt));
        On(MineNodes[1], rig.Flat(second, MineAt));
        Assert.True(rig.Cold(first).Operating && rig.Cold(second).Operating);
        Assert.NotNull(rig.Cold(first).OperateClipStart);
        Assert.Equal(rig.Cold(first).OperateClipStart, rig.Cold(second).OperateClipStart);
    }

    [Fact]
    public void An_unregistered_machine_for_two_keeps_the_games_rule()
    {
        using var rig = new Rig();
        var first = rig.Spawn(new(-15, 0, 40));
        var second = rig.Spawn(new(-14, 0, 42));
        rig.Order(first, second);

        rig.Run();

        foreach (var w in new[] { first, second })
        {
            var at = rig.Flat(w, MineAt);
            Assert.True(Vector2.Distance(at, Flat(MineNodes[0])) < Vector2.Distance(at, Flat(MineNodes[1])), $"{at}");
        }

        Assert.NotEqual(Flat(MineNodes[1]), rig.Flat(second, MineAt));
        Assert.True(rig.Cold(first).Operating && rig.Cold(second).Operating);
        Assert.Null(rig.Cold(first).OperateClipStart);
    }

    [Fact]
    public void A_worker_whose_walk_ends_short_of_its_node_works()
    {
        using var rig = new Rig(
            ground: new HoledGround(SyntheticTown.Ground, Flat(MineAt + MineNodes[0]), radius: 5),
            furniture: Uses(new FurnitureUse(Mine, [])));
        var worker = rig.Spawn(new(-15, 0, 40));
        rig.Order(worker);

        rig.Run();

        On(MineNodes[0], rig.Flat(worker, MineAt));
        Assert.True(rig.Cold(worker).Operating);
    }

    /// <summary>
    /// A failed path (for example behind a wall or locked gate) must never snap the worker onto a node inside <c>use range</c>: the walk marks the
    /// building unreachable and ends cleanly.
    /// </summary>
    [Fact]
    public void Failed_path_never_teleports_worker_onto_work_spot()
    {
        using var rig = new Rig(ground: new BlockedWalkability(300), furniture: Uses(new FurnitureUse(Mine, [])));
        rig.World.Player.SquadAi = SquadAi.None;
        // 8 units off node 0: well within Mine UseRange (50), outside DirectSpotReach (2).
        var worker = rig.Spawn(MineNodes[0] + new Vector3(0, 0, 8));
        var startPos = rig.World.Characters.Next[worker.Slot].Position;
        // Pre-seed a stale Goal matching node 0 (as if from a prior walk) to verify OperateWalkSent + PathFailed guard both cases.
        rig.World.Characters.Next[worker.Slot].Goal = Flat(MineAt + MineNodes[0]);
        rig.Order(worker);

        rig.Run(40);

        Assert.False(rig.Cold(worker).Operating);
        Assert.Null(rig.Cold(worker).OperateSite);
        Assert.True(rig.Cold(worker).IsUnreachable(rig.MineSite, rig.World.Tick));
        Assert.True(Vector3.Distance(startPos, rig.World.Characters.Next[worker.Slot].Position) < 0.1f);
    }

    [Theory]
    [InlineData(2, 5)]
    [InlineData(4, 0)]
    public void Workers_on_a_hillside_stand_on_the_ground(float rise, float hole)
    {
        float Slope(float x, float z) => MineAt.Y + (z - MineAt.Z) * rise;
        using var rig = new Rig(
            ground: new HoledGround(Slope, Flat(MineAt + MineNodes[0]), hole),
            furniture: Uses(new FurnitureUse(Mine, []) { MinUsers = 2 }));
        CharacterId[] workers = [rig.Spawn(new(-15, 40 * rise, 40)), rig.Spawn(new(15, 40 * rise, 40))];
        rig.Order(workers);

        rig.Run(800);

        for (int i = 0; i < workers.Length; i++)
        {
            On(MineNodes[i], rig.Flat(workers[i], MineAt));
            Assert.Equal(MineAt.Y + MineNodes[i].Z * rise, rig.World.Characters.Next[workers[i].Slot].Position.Y, 0.1f);
            Assert.True(rig.Cold(workers[i]).Operating);
        }
    }

    // ------------------------------------------------------------------ priority, clips, crew, privacy

    [Fact]
    public void Nodes_of_a_higher_priority_fill_last()
    {
        using var rig = new Rig(operators: 3,
            furniture: Uses(new FurnitureUse(Mine, [new FurnitureNode { Priority = 1 }, new FurnitureNode(), new FurnitureNode()])));
        var first = rig.Spawn(new(-15, 0, 40));
        var second = rig.Spawn(new(-14, 0, 42));
        rig.Order(first, second);
        rig.Run();

        On(MineNodes[1], rig.Flat(first, MineAt));
        On(MineNodes[2], rig.Flat(second, MineAt));

        var third = rig.Spawn(new(-13, 0, 44));
        rig.Order(third);
        rig.Run();

        On(MineNodes[0], rig.Flat(third, MineAt));
    }

    [Fact]
    public void An_operator_on_a_free_node_keeps_it()
    {
        using var rig = new Rig(operators: 3,
            furniture: Uses(new FurnitureUse(Mine, [new FurnitureNode { Priority = 1 }, new FurnitureNode(), new FurnitureNode()])));
        var worker = rig.Spawn(MineNodes[0] with { Y = 0 });
        rig.Order(worker);

        rig.Run(60);

        On(MineNodes[0], rig.Flat(worker, MineAt));
        Assert.True(rig.Cold(worker).Operating);
    }

    /// <summary>
    /// Simulates a save load where slot 1 is already standing on node 0 while slot 0 is still walking toward the mine: one-time post-load seeding
    /// must preserve slot 1's node instead of letting lower-slot slot 0 steal it.
    /// </summary>
    [Fact]
    public void Post_load_seeding_prevents_lower_slot_walker_from_stealing_occupied_node()
    {
        using var rig = new Rig(operators: 2, furniture: Uses(new FurnitureUse(Mine, [])));
        rig.World.Player.SquadAi = SquadAi.None;
        var walker = rig.Spawn(new(-15, 0, 40));   // slot 0, closer to node 0
        var stander = rig.Spawn(MineNodes[0]);     // slot 1, already standing on node 0
        rig.Order(stander);
        rig.Run(20);
        On(MineNodes[0], rig.Flat(stander, MineAt));

        // Simulate a save load where derived reservation state is empty while stander is already on node 0 and walker (lower slot) starts operating.
        rig.World.Furniture.Forget(rig.MineSite);
        rig.Order(walker);
        rig.Run(300);

        On(MineNodes[0], rig.Flat(stander, MineAt));
        On(MineNodes[1], rig.Flat(walker, MineAt));
        Assert.True(rig.Cold(stander).Operating && rig.Cold(walker).Operating);
    }

    [Fact]
    public void Each_node_plays_its_own_clip()
    {
        using var rig = new Rig(furniture: Uses(new FurnitureUse(Mine, [new FurnitureNode { Clip = "saw pull" }])));
        var first = rig.Spawn(new(-15, 0, 40));
        var second = rig.Spawn(new(15, 0, 40));
        rig.Order(first, second);

        rig.Run();

        Assert.Equal("saw pull", rig.Cold(first).OperateClip);
        Assert.Equal(rig.Production.Data(Mine)!.Animation, rig.Cold(second).OperateClip);
    }

    [Fact]
    public void Workers_wait_for_the_minimum_crew()
    {
        using var rig = new Rig(furniture: Uses(new FurnitureUse(Mine, []) { MinUsers = 2 }));
        var first = rig.Spawn(new(-15, 0, 40));
        rig.Order(first);
        rig.Run();

        var cold = rig.Cold(first);
        On(MineNodes[0], rig.Flat(first, MineAt));
        Assert.False(cold.Operating);
        Assert.NotNull(cold.CoworkersSince);
        Assert.Equal(ProductionSystem.WaitingForCoworkers, AiSystem.ActivityText(rig.World.Characters.Next[first.Slot], cold, rig.World.Tick, null));
        Assert.Equal(0, rig.MineMachine.Operators);

        var second = rig.Spawn(new(15, 0, 40));
        rig.Order(second);
        rig.Run();

        Assert.True(cold.Operating && rig.Cold(second).Operating);
        Assert.Null(cold.CoworkersSince);
        Assert.Equal(2, rig.MineMachine.Operators);
    }

    [Fact]
    public void A_job_worker_gives_up_after_the_wait()
    {
        using var rig = new Rig(furniture: Uses(new FurnitureUse(Mine, []) { MinUsers = 2, WaitSeconds = 5 }));
        var worker = rig.Spawn(new(-15, 0, 40));
        rig.World.Commands.Enqueue(new AddJob([worker], TaskType.OperateMachinery, rig.MineSite) { Tick = rig.World.Tick });
        var cold = rig.Cold(worker);
        long waited = -1;
        for (int t = 0; t < 2000 && waited < 0; t++)
        {
            rig.World.RunTick();
            if (cold.CoworkersSince is not null) waited = rig.World.Tick;
        }

        Assert.True(waited > 0, "the worker never waited");

        for (int t = 0; t < 2000 && cold.OperateSite is not null; t++) rig.World.RunTick();

        float seconds = (rig.World.Tick - waited) * rig.World.TickSeconds;
        Assert.Null(cold.OperateSite);
        Assert.InRange(seconds, 4.5f, 6);
        Assert.True(cold.IsUnreachable(rig.MineSite, rig.World.Tick));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Private_nodes_are_the_owners_alone(bool isPrivate)
    {
        FurnitureNode node = new() { Private = isPrivate };
        using var rig = new Rig(furniture: Uses(new FurnitureUse(Mine, [node, node, node])));
        var stranger = rig.Spawn(new(-15, 0, 40), faction: PlayerFaction + 1);
        var owner = rig.Spawn(new(15, 0, 40));
        rig.Order(stranger, owner);

        rig.Run();

        Assert.Equal(!isPrivate, rig.Cold(stranger).Operating);
        Assert.True(rig.Cold(owner).Operating);
    }

    /// <summary>
    /// A worker with a job on a private machine whose nodes are all restricted to another faction is blocked at the job gate instead of thrashing
    /// into and out of <see cref="CharacterTask.Operate"/> every tick.
    /// </summary>
    [Fact]
    public void Job_does_not_thrash_when_only_private_nodes_exist()
    {
        FurnitureNode own = new() { Private = true };
        using var rig = new Rig(furniture: Uses(new FurnitureUse(Mine, [own, own, own])));
        rig.World.Player.SquadAi = SquadAi.None;
        var stranger = rig.Spawn(new(-15, 0, 40), faction: PlayerFaction + 1);
        var cold = rig.Cold(stranger);
        cold.IsPlayer = true;
        cold.Orders |= CharacterOrders.Jobs;
        cold.Jobs.Add(new PermaJob(TaskType.OperateMachinery, rig.MineSite));

        int starts = 0;
        for (int t = 0; t < 30; t++)
        {
            rig.World.RunTick();
            if (rig.World.Characters.Next[stranger.Slot].Task == (byte)CharacterTask.Operate) starts++;
        }

        Assert.Equal(0, starts);
        Assert.Null(cold.OperateSite);
    }

    /// <summary>
    /// A "Hauling to" (124) input filler standing at a registered machine does not hold a work node or count toward <see cref="FurnitureUse.MinUsers"/>.
    /// </summary>
    [Fact]
    public void Hauler_filling_inputs_does_not_claim_node_or_count_as_crew()
    {
        using var rig = new Rig(operators: 2, furniture: Uses(new FurnitureUse(Mine, []) { MinUsers = 2 }), mineNeedsInput: true);
        rig.World.RunTick();
        var machine = rig.MineMachine;
        machine.Inputs[0].Count = 5;

        var operatorA = rig.Spawn(MineNodes[0]);
        var hauler = rig.Spawn(MineNodes[1]);
        rig.Order(operatorA);
        rig.Run(10);

        // Put hauler on OperateStorage (124) filling inputs at the mine.
        var hCold = rig.Cold(hauler);
        rig.World.Characters.Next[hauler.Slot].Task = (byte)CharacterTask.Operate;
        hCold.OperateSite = rig.MineSite;
        hCold.Running = new RunningTask(CharacterTask.Operate, TaskType.OperateStorage, TaskSource.Job, 0, CharacterId.None, rig.MineSite, 0);

        rig.Run(10);

        // Hauler must not count as the second crew member, so operatorA is still waiting.
        Assert.False(rig.Cold(operatorA).Operating);
        Assert.NotNull(rig.Cold(operatorA).CoworkersSince);

        var users = new List<FurnitureUser>();
        rig.Production.FurnitureUsers(rig.World, rig.MineSite, users);
        Assert.Single(users);
        Assert.Equal(operatorA, users[0].Character);
    }

    /// <summary>
    /// Training dummies support shared nodes, per-node clips, minimum crew waiting (pausing training XP until ready), and shared clip clocks.
    /// </summary>
    [Fact]
    public void Training_dummy_supports_shared_nodes_and_minimum_crew()
    {
        using var rig = new Rig(furniture: Uses(new FurnitureUse(Dummy,
            [new FurnitureNode { Clip = "spar left" }, new FurnitureNode { Clip = "spar right" }]) { MinUsers = 2 }));
        var first = rig.Spawn(new(-10, 0, 25), from: DummyAt);
        rig.OrderSite(rig.DummySite, first);
        rig.Run(200);

        var firstCold = rig.Cold(first);
        float xpBefore = firstCold.Stats![StatsEnumerated.MeleeAttack];
        On(DummyNodes[0], rig.Flat(first, DummyAt));
        Assert.False(firstCold.Operating);
        Assert.NotNull(firstCold.CoworkersSince);

        rig.Run(60);
        Assert.Equal(xpBefore, firstCold.Stats[StatsEnumerated.MeleeAttack]);

        var second = rig.Spawn(new(10, 0, 25), from: DummyAt);
        rig.OrderSite(rig.DummySite, second);
        rig.Run(200);

        On(DummyNodes[1], rig.Flat(second, DummyAt));
        Assert.True(firstCold.Operating && rig.Cold(second).Operating);
        Assert.Equal(("spar left", "spar right"), (firstCold.OperateClip, rig.Cold(second).OperateClip));
        Assert.NotNull(firstCold.OperateClipStart);
        Assert.Equal(firstCold.OperateClipStart, rig.Cold(second).OperateClipStart);
        Assert.True(firstCold.Stats[StatsEnumerated.MeleeAttack] > xpBefore);
    }

    /// <summary>
    /// Multiple <see cref="IFurniturePolicy"/> systems compose in order: any refusal wins in <see cref="IFurniturePolicy.AllowsNode"/> and
    /// <see cref="IFurniturePolicy.CrewReady"/>, priorities/clips/wait goals chain, and a throwing policy is disabled for that world (and enters the
    /// state hash) without disturbing other policies.
    /// </summary>
    [Fact]
    public void Furniture_policies_compose_across_mods_and_isolate_faults()
    {
        bool crewGateOpen = false;
        int throwCalls = 0;

        var policyA = new CustomPolicy
        {
            Allow = (_, ask) => ask.Node != 0,
            Priority = (_, ask, cur) => ask.Node == 2 ? -5 : cur,
            Clip = (_, ask, _) => ask.Node == 2 ? "policy clip" : null,
            Ready = (_, _) => crewGateOpen,
            Goal = (_, _, _) => "Waiting for foreman",
        };
        var policyB = new CustomPolicy
        {
            // Even though policyB tries to return true, policyA's refusal on node 0 and crewGateOpen=false must stand.
            Allow = (_, _) => true,
            Ready = (_, _) => true,
        };
        var faulty = new CustomPolicy
        {
            Allow = (_, _) =>
            {
                throwCalls++;
                throw new InvalidOperationException("boom");
            },
        };

        using var rig = new Rig(operators: 3,
            furniture: Uses(new FurnitureUse(Mine, [])),
            extraSystems: [policyA, faulty, policyB]);
        var worker = rig.Spawn(new(-15, 0, 40));
        rig.Order(worker);
        rig.World.RunTick();
        int callsOnFaultTick = throwCalls;
        Assert.True(callsOnFaultTick > 0);
        rig.Run(250);

        // Node 0 refused by policyA, node 2 boosted to priority -5 by policyA; crew held by policyA with custom goal text.
        On(MineNodes[2], rig.Flat(worker, MineAt));
        Assert.Equal("policy clip", rig.Cold(worker).OperateClip);
        Assert.False(rig.Cold(worker).Operating);
        Assert.Equal("Waiting for foreman", AiSystem.ActivityText(rig.World.Characters.Next[worker.Slot], rig.Cold(worker), rig.World.Tick, null));
        Assert.Equal(callsOnFaultTick, throwCalls);   // faulty policy was disabled from the next tick onward

        // Open the policy gate: worker starts immediately.
        crewGateOpen = true;
        rig.Run(20);
        Assert.True(rig.Cold(worker).Operating);
        Assert.Null(rig.Cold(worker).CoworkersSince);
        Assert.Equal(callsOnFaultTick, throwCalls);
    }

    /// <summary>
    /// A stale <see cref="CharacterCold.PathFailed"/> from an earlier walk must not cancel a worker who already stands on its node when ordered to
    /// operate a registered machine.
    /// </summary>
    [Fact]
    public void Stale_PathFailed_does_not_cancel_worker_already_on_node()
    {
        using var rig = new Rig(furniture: Uses(new FurnitureUse(Mine, [])));
        rig.World.Player.SquadAi = SquadAi.None;
        var worker = rig.Spawn(MineNodes[0]);
        rig.Cold(worker).PathFailed = true;
        rig.Order(worker);

        rig.Run(30);

        Assert.True(rig.Cold(worker).Operating);
        Assert.Equal(rig.MineSite, rig.Cold(worker).OperateSite);
    }

    /// <summary>
    /// On machines, <see cref="FurnitureNode.FaceNode"/> false (default) faces the building's origin from the node, while true faces the building's
    /// placement yaw plus the node's own yaw.
    /// </summary>
    [Fact]
    public void Machine_faces_building_by_default_and_node_yaw_with_FaceNode()
    {
        using var towardBuilding = new Rig(furniture: Uses(new FurnitureUse(Mine, [new FurnitureNode { FaceNode = false }])));
        using var towardNode = new Rig(furniture: Uses(new FurnitureUse(Mine, [new FurnitureNode { FaceNode = true }])));
        var w1 = towardBuilding.Spawn(MineNodes[0]);
        var w2 = towardNode.Spawn(MineNodes[0]);
        towardBuilding.Order(w1);
        towardNode.Order(w2);
        towardBuilding.Run(30);
        towardNode.Run(30);

        float expectedToOrigin = MathF.Atan2(-MineNodes[0].X, -MineNodes[0].Z);
        Assert.Equal(expectedToOrigin, towardBuilding.World.Characters.Next[w1.Slot].Yaw, 0.05f);
        // MineNodes[0] has identity rotation -> node yaw is -PI/2.
        Assert.Equal(-MathF.PI / 2, towardNode.World.Characters.Next[w2.Slot].Yaw, 0.05f);
    }

    /// <summary>
    /// A registered machine stowed inside a carrier's closed space waits for the deck to open instead of operating.
    /// </summary>
    [Fact]
    public void Stowed_registered_machine_does_not_operate_while_stowed()
    {
        using var rig = new Rig(furniture: Uses(new FurnitureUse(Mine, [])));
        rig.World.Player.SquadAi = SquadAi.None;
        rig.World.Buildings.Find(rig.MineSite)!.Stowed = true;
        var worker = rig.Spawn(MineNodes[0]);
        rig.Order(worker);

        rig.Run(30);

        Assert.False(rig.Cold(worker).Operating);
    }

    [Fact]
    public void Users_name_their_nodes()
    {
        using var rig = new Rig(furniture: Uses(new FurnitureUse(Mine, [])));
        var first = rig.Spawn(new(-15, 0, 40));
        var second = rig.Spawn(new(15, 0, 40));
        rig.Order(first, second);
        rig.Run();

        var users = new List<FurnitureUser>();
        rig.Production.FurnitureUsers(rig.World, rig.MineSite, users);

        Assert.Equal([new FurnitureUser(first, 0, true), new FurnitureUser(second, 1, true)], users.OrderBy(u => u.Node));
    }

    // ------------------------------------------------------------------ seats and beds

    [Fact]
    public void A_mod_seat_seats_one_per_node_by_priority()
    {
        using var rig = new Rig(furniture: Uses(new FurnitureUse(Bench,
            [new FurnitureNode { Priority = 2 }, new FurnitureNode { Clip = "chess left" }, new FurnitureNode { Priority = 1, Clip = "chess right" }])));
        var first = rig.Spawn(new(0, 0, 3), from: BenchAt);
        var second = rig.Spawn(new(0, 0, 4), from: BenchAt);
        Assert.Equal(SeatAnswer.Seated, rig.Sit(first));
        Assert.Equal(SeatAnswer.Seated, rig.Sit(second));

        rig.Run(60);

        On(BenchNodes[1], rig.Flat(first, BenchAt));
        On(BenchNodes[2], rig.Flat(second, BenchAt));
        Assert.Equal(("chess left", "chess right"), (rig.Cold(first).OperateClip, rig.Cold(second).OperateClip));
        Assert.NotNull(rig.Cold(first).OperateClipStart);
        Assert.Equal(rig.Cold(first).OperateClipStart, rig.Cold(second).OperateClipStart);
        Assert.Equal(SeatAnswer.Seated, rig.Sit(rig.Spawn(new(0, 0, 5), from: BenchAt)));
        Assert.Equal(SeatAnswer.Taken, rig.Sit(rig.Spawn(new(0, 0, 6), from: BenchAt)));
    }

    [Fact]
    public void A_private_seat_turns_strangers_away()
    {
        FurnitureNode own = new() { Private = true };
        using var rig = new Rig(furniture: Uses(new FurnitureUse(Bench, [own, own, own])));

        Assert.Equal(SeatAnswer.Taken, rig.Sit(rig.Spawn(new(0, 0, 3), faction: PlayerFaction + 1, from: BenchAt)));
        Assert.Equal(SeatAnswer.Seated, rig.Sit(rig.Spawn(new(0, 0, 4), from: BenchAt)));
    }

    [Fact]
    public void A_mod_bed_lies_sleepers_by_priority_with_their_clips()
    {
        var node = SyntheticTown.Rec("70-b", FcsRecordType.Building, "Use node");
        node.Bools["is node"] = true;
        node.Ints["node type"] = 4;
        var function = SyntheticTown.Rec("71-b", FcsRecordType.BuildingFunctionality, "Bed");
        function.Ints["function"] = TownBuildings.BedFunction;
        var bed = SyntheticTown.Rec("72-b", FcsRecordType.Building, "Double Bed");
        bed.Ints["max operators"] = 2;
        bed.References["functionality"] = [SyntheticTown.Ref("71-b")];
        Vector3 left = new(-12, 0, 0), right = new(12, 0, 0);
        bed.Instances.Add(new FcsInstance { Id = "a", Target = "70-b", Position = left });
        bed.Instances.Add(new FcsInstance { Id = "b", Target = "70-b", Position = right });
        var data = ArrestTests.Town([node, function, bed]);
        var production = new ProductionSystem(data)
        {
            Furniture = new Dictionary<string, FurnitureUse>
            {
                ["72-b"] = new("72-b", [new FurnitureNode { Priority = 1, Clip = "big spoon" }, new FurnitureNode { Clip = "little spoon" }]),
            },
        };
        using var world = new SimWorld(new WorldSettings { Seed = 3, PublishSnapshots = false }, new OpenGroundWalkability((_, _) => 150),
            [new PlayerSystem(), production]);
        var at = new Vector3(500, 150, 500);
        var site = new BuildSite
        {
            Id = world.Buildings.NewId(WorldLayout.ZoneOf(at.X, at.Z)), Record = "72-b", Position = at,
            Owner = data.PlayerFaction, Materials = [], Complete = true,
        };
        world.Buildings.Add(site);
        world.Fixtures.RegisterPlayerBuilding(world, data, site);
        var fixture = world.Fixtures.OfBuilding(site.Id).Single();
        CharacterId Sleeper(float x) => world.Characters.Spawn(new CharacterHot { Position = at + new Vector3(x, 0, 0), MaxSpeed = 40, WalkSpeed = 15 },
            new CharacterCold { Name = "S", Race = Human, Stats = new(), Medical = MedicalState.Create(Human, 50), Inventory = new() }, 0);
        var first = Sleeper(-40);
        var second = Sleeper(-30);

        Assert.True(world.Fixtures.EnterBed(world, first, fixture));
        Assert.True(world.Fixtures.EnterBed(world, second, fixture));

        Assert.Equal(at + right, world.Characters.Next[first.Slot].Position);
        Assert.Equal(at + left, world.Characters.Next[second.Slot].Position);
        Assert.Equal("little spoon", world.Characters.Cold(first.Slot)!.OperateClip);
        Assert.Equal("big spoon", world.Characters.Cold(second.Slot)!.OperateClip);
        Assert.Equal(world.Tick, world.Characters.Cold(first.Slot)!.OperateClipStart);
        Assert.Equal(world.Characters.Cold(first.Slot)!.OperateClipStart, world.Characters.Cold(second.Slot)!.OperateClipStart);

        var users = new List<FurnitureUser>();
        production.FurnitureUsers(world, fixture.Id, users);
        Assert.Equal([new FurnitureUser(second, 0, true), new FurnitureUser(first, 1, true)], users.OrderBy(u => u.Node));

        Assert.True(world.Fixtures.LeaveBed(world, first));
        world.Fixtures.HoldCaged(world);

        Assert.Equal(at + left, world.Characters.Next[second.Slot].Position);
    }

    // ------------------------------------------------------------------ clip sync (local, proxy, high ticks, 0-alloc)

    [Fact]
    public void Crew_clock_plays_operators_and_bed_sleepers_in_step_locally_and_on_server_proxy()
    {
        var defs = new AnimationDefinition[]
        {
            new() { Id = "work", Name = "work", Clip = "work_clip", Loop = true, PlaySpeed = 1.5f },
            new() { Id = "sleepinbed", Name = "sleepinbed", Clip = "bed_clip", Loop = true, PlaySpeed = 1.0f },
        };
        var lengths = new AnimationLengths().Add("work_clip", 4f).Add("bed_clip", 6f);
        var library = new AnimationLibrary(defs);
        var anim = new AnimationSystem(library, lengths);

        // Two operators with very different skills share OperateClipStart at a high tick (20 million): both must stay locked to the exact same frame.
        long startTick = 20_000_000L;
        long nowTick = startTick + 15;   // 0.5 s at 30 Hz -> 0.5 * 1.5 = 0.75 s
        var statsLow = new CharacterStats();
        statsLow[StatsEnumerated.Labouring] = 0;
        var statsHigh = new CharacterStats();
        statsHigh[StatsEnumerated.Labouring] = 100;

        var coldA = new CharacterCold
        {
            Name = "A", Race = Human, Stats = statsLow, Medical = MedicalState.Create(Human, 50),
            Operating = true, OperateClip = "work", OperateStat = (int)StatsEnumerated.Labouring, OperateClipStart = startTick,
        };
        var coldB = new CharacterCold
        {
            Name = "B", Race = Human, Stats = statsHigh, Medical = MedicalState.Create(Human, 50),
            Operating = true, OperateClip = "work", OperateStat = (int)StatsEnumerated.Labouring, OperateClipStart = startTick,
        };

        var animA = new CharacterAnimation();
        var animB = new CharacterAnimation();
        var scratchL = new List<(int, float)>();
        var scratchU = new List<(int, float)>();
        anim.Update(animA, coldA, 0, 1f / 30f, 1, 1, nowTick, scratchL, scratchU, task: CharacterTask.Operate);
        anim.Update(animB, coldB, 0, 1f / 30f, 1, 2, nowTick, scratchL, scratchU, task: CharacterTask.Operate);

        Assert.Equal(0.75f, animA.HeldTime, 0.001f);
        Assert.Equal(animA.HeldTime, animB.HeldTime, 0.0001f);

        // Zero allocation on steady-state Update with shared furniture clock.
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int k = 0; k < 200; k++)
            anim.Update(animA, coldA, 0, 1f / 30f, 1, 1, nowTick + k, scratchL, scratchU, task: CharacterTask.Operate);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);

        // Server AnimationProxy emits HeldTime for both operating and down-in-bed sleepers, and remote Update consumes it.
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var proxyAnim = new AnimationSystem(library, lengths);
        using var server = new SimWorld(new WorldSettings { Seed = 1, PublishSnapshots = true, Server = new ServerScaling { AnimationProxy = true } },
            walk, [proxyAnim]);
        var workerId = server.Characters.Spawn(new CharacterHot { Position = new(0, 300, 0), Health = 100, Task = (byte)CharacterTask.Operate },
            new CharacterCold
            {
                Name = "P", Race = Human, Stats = statsHigh, Medical = MedicalState.Create(Human, 50), IsPlayer = true,
                Operating = true, OperateClip = "work", OperateClipStart = 0,
            }, 0);
        var sleeperMed = MedicalState.Create(Human, 50);
        sleeperMed.KnockOut(60);
        var sleeperId = server.Characters.Spawn(new CharacterHot { Position = new(10, 300, 0), Health = 100, Task = (byte)CharacterTask.Sleep },
            new CharacterCold
            {
                Name = "S", Race = Human, Stats = statsLow, Medical = sleeperMed, IsPlayer = true,
                InSomething = HeldState.Bed, InWhat = "bed1", OperateClip = "sleepinbed", OperateClipStart = 0,
            }, 0);

        server.RunTicks(10);

        var workerSnap = server.Snapshot.Characters.Single(c => c.Id == workerId);
        var sleeperSnap = server.Snapshot.Characters.Single(c => c.Id == sleeperId);
        var workerIntent = workerSnap.AnimationIntent;
        var sleeperIntent = sleeperSnap.AnimationIntent;
        Assert.NotNull(workerIntent);
        Assert.NotNull(sleeperIntent);
        Assert.True(workerIntent!.HeldTime > 0, $"expected synced proxy HeldTime for operator, got {workerIntent.HeldTime}");
        Assert.True(sleeperIntent!.HeldTime > 0, $"expected synced proxy HeldTime for down-in-bed sleeper, got {sleeperIntent.HeldTime}");

        // Remote client applies the proxy's HeldTime for a down-in-bed sleeper too.
        var remoteAnim = new CharacterAnimation();
        var remoteCold = new CharacterCold();
        anim.StepRemote(remoteAnim, remoteCold, sleeperSnap, sleeperIntent, 0, 1f / 30f, 1, 9, server.Tick, true, true);
        Assert.Equal(sleeperIntent.HeldTime, remoteAnim.HeldTime, 0.001f);
    }

    // ------------------------------------------------------------------ registration

    [Fact]
    public void A_furniture_use_refuses_what_cannot_be_used()
    {
        Assert.Null(new FurnitureUse("b", []).Refusal());
        Assert.NotNull(new FurnitureUse(" ", []).Refusal());
        Assert.NotNull(new FurnitureUse("b", []) { MinUsers = 0 }.Refusal());
        Assert.NotNull(new FurnitureUse("b", []) { WaitSeconds = -1 }.Refusal());
        Assert.NotNull(new FurnitureUse("b", []) { WaitSeconds = float.NaN }.Refusal());
        Assert.NotNull(new FurnitureUse("b", [null!]).Refusal());
        Assert.NotNull(new FurnitureUse("b", [new FurnitureNode { InstanceId = "   " }]).Refusal());
        Assert.Equal(new FurnitureNode(), new FurnitureUse("b", [new FurnitureNode { Priority = 3 }]).Node(1));
    }

    [Fact]
    public void A_minimum_crew_above_max_operators_is_refused()
    {
        var context = new ModContext(new LoadedMod(new ModInfo("Saws", "mods/Saws/Saws.mod", ModSource.Local),
                new CodeModManifest("saws", ModApi.Version, ["Saws.dll"], "Saws.Mod")),
            new ModRegistry(), Rig.Database(operators: 2), null!, () => null, null);

        var refused = Assert.Throws<ArgumentException>(() => context.SetFurnitureUse(new FurnitureUse(Mine, []) { MinUsers = 3 }));

        Assert.Contains("max operators 2", refused.Message);
        context.SetFurnitureUse(new FurnitureUse(Mine, []) { MinUsers = 2 });
    }

    [Fact]
    public void A_minimum_crew_above_the_nodes_is_refused()
    {
        var context = new ModContext(new LoadedMod(new ModInfo("Saws", "mods/Saws/Saws.mod", ModSource.Local),
                new CodeModManifest("saws", ModApi.Version, ["Saws.dll"], "Saws.Mod")),
            new ModRegistry(), Rig.Database(operators: 5), null!, () => null, null);

        var refused = Assert.Throws<ArgumentException>(() => context.SetFurnitureUse(new FurnitureUse(Mine, []) { MinUsers = 4 }));

        Assert.Contains("3 use nodes", refused.Message);
        context.SetFurnitureUse(new FurnitureUse(Mine, []) { MinUsers = 3 });
    }

    [Fact]
    public void MinUsers_above_one_is_refused_on_seats_and_beds()
    {
        var context = new ModContext(new LoadedMod(new ModInfo("Saws", "mods/Saws/Saws.mod", ModSource.Local),
                new CodeModManifest("saws", ModApi.Version, ["Saws.dll"], "Saws.Mod")),
            new ModRegistry(), Rig.Database(operators: 3), null!, () => null, null);

        Assert.Throws<ArgumentException>(() => context.SetFurnitureUse(new FurnitureUse(Bench, []) { MinUsers = 2 }));
        Assert.Throws<ArgumentException>(() => context.SetFurnitureUse(new FurnitureUse(BedRec, []) { MinUsers = 2 }));
        // Training dummies DO support MinUsers > 1.
        context.SetFurnitureUse(new FurnitureUse(Dummy, []) { MinUsers = 2 });
    }

    [Fact]
    public void InstanceId_targets_specific_nodes_and_rejects_unknown_or_duplicate()
    {
        var registry = new ModRegistry();
        var context = new ModContext(new LoadedMod(new ModInfo("Saws", "mods/Saws/Saws.mod", ModSource.Local),
                new CodeModManifest("saws", ModApi.Version, ["Saws.dll"], "Saws.Mod")),
            registry, Rig.Database(operators: 3), null!, () => null, null);

        Assert.Throws<ArgumentException>(() => context.SetFurnitureUse(
            new FurnitureUse(Mine, [new FurnitureNode { InstanceId = "missing_node" }])));
        Assert.Throws<ArgumentException>(() => context.SetFurnitureUse(
            new FurnitureUse(Mine, [new FurnitureNode { InstanceId = "node_1" }, new FurnitureNode { InstanceId = "node_1" }])));

        context.SetFurnitureUse(new FurnitureUse(Mine,
            [new FurnitureNode { InstanceId = "node_2", Priority = -1, Clip = "back side" }, new FurnitureNode { InstanceId = "node_0", Private = true }]));

        var resolved = context.Pending.Furniture[Mine];
        Assert.True(resolved.Node(0).Private);
        Assert.Equal(new FurnitureNode(), resolved.Node(1));
        Assert.Equal(-1, resolved.Node(2).Priority);
        Assert.Equal("back side", resolved.Node(2).Clip);
    }

    [Fact]
    public void A_mod_with_furniture_alone_reaches_the_world()
    {
        var registry = new ModRegistry();
        var registrations = new ModRegistrations();
        registrations.Furniture[Mine] = new FurnitureUse(Mine, []) { MinUsers = 2 };

        registry.Commit("saws", registrations);

        Assert.False(registry.Simulation.IsEmpty);

        var options = new StandardSystemOptions { SynchronousPaths = true, Extensions = registry.Simulation };
        var systems = StandardSystems.Build(SyntheticTown.Data(SyntheticTown.Database()), new OpenGroundWalkability(SyntheticTown.Ground), options);
        using var world = new SimWorld(new WorldSettings { Seed = 1, PublishSnapshots = false },
            new OpenGroundWalkability(SyntheticTown.Ground), systems.Systems);
        Assert.Equal(2, world.Furniture.UseOf(Mine)?.MinUsers);
    }

    /// <summary>
    /// Steady-state node holding on a registered multi-user machine allocates 0 bytes per tick (both with and without an
    /// <see cref="IFurniturePolicy"/>).
    /// </summary>
    [Fact]
    public void Steady_state_furniture_hold_allocates_zero_bytes()
    {
        var policy = new CustomPolicy { Allow = (_, ask) => ask.Allowed, Priority = (_, _, cur) => cur, Clip = (_, _, cur) => cur };
        using var rig = new Rig(operators: 2, furniture: Uses(new FurnitureUse(Mine, []) { MinUsers = 2 }), extraSystems: [policy]);
        rig.World.Player.SquadAi = SquadAi.None;
        var first = rig.Spawn(MineNodes[0]);
        var second = rig.Spawn(MineNodes[1]);
        rig.Order(first, second);
        rig.Run(30);

        Assert.True(rig.Cold(first).Operating && rig.Cold(second).Operating);
        var site = rig.World.Buildings.Find(rig.MineSite)!;
        var nodes = rig.World.Furniture.NodesOf(rig.Db, site.Record);
        var use = rig.World.Furniture.UseOf(site.Record)!;
        var machine = rig.MineMachine;

        // Warm up, then assert zero allocations across 500 steady-state HoldNode + ClipOf + CrewReady calls.
        for (int i = 0; i < 10; i++)
        {
            rig.World.Furniture.HoldNode(rig.World, first.Slot, site.Id, site.Record, FurnitureKind.Machine, site.Owner, site.Position,
                site.Rotation, nodes, use, machine.Data.MaxOperators, flatOnNode: true, claim: true, machine: machine);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; i++)
        {
            int n0 = rig.World.Furniture.HoldNode(rig.World, first.Slot, site.Id, site.Record, FurnitureKind.Machine, site.Owner, site.Position,
                site.Rotation, nodes, use, machine.Data.MaxOperators, flatOnNode: true, claim: true, machine: machine);
            int n1 = rig.World.Furniture.HoldNode(rig.World, second.Slot, site.Id, site.Record, FurnitureKind.Machine, site.Owner, site.Position,
                site.Rotation, nodes, use, machine.Data.MaxOperators, flatOnNode: true, claim: true, machine: machine);
            _ = rig.World.Furniture.ClipOf(rig.World, first, site.Id, site.Record, FurnitureKind.Machine, site.Owner, use, n0, machine.Data.Animation);
            _ = rig.World.Furniture.ClipOf(rig.World, second, site.Id, site.Record, FurnitureKind.Machine, site.Owner, use, n1, machine.Data.Animation);
            _ = rig.World.Furniture.CrewReady(rig.World, site.Id, site.Record, FurnitureKind.Machine, site.Owner, 2, use.MinUsers);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
    }
}
