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
}