using System.Numerics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;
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
/// Furniture a code mod registered for use by several at once (docs/modding.md "Furniture use", docs/game/buildings-production.md "Work spots"):
/// own work spots, node priorities, clips, private nodes, minimum crew and clips in step, on machines, seats and beds; any other stays as the game.
/// </summary>
public class FurnitureUseTests
{
    const int PlayerFaction = 2;

    const string Water = "50-f", Mine = "62-f", Bench = "72-f";

    /// <summary>
    /// The mine's use nodes in its own space: two on the near side (+Z, where the workers start) and one behind it.
    /// </summary>
    static readonly Vector3[] MineNodes = [new(-15, 0, 15), new(15, 0, 15), new(0, 0, -15)];

    /// <summary>
    /// The bench's use nodes in its own space: the base Bench's three, rounded.
    /// </summary>
    static readonly Vector3[] BenchNodes = [Vector3.Zero, new(6, 0, 0), new(-6, 0, 0)];

    static readonly Vector3 MineAt = new(1000, 300, 2000), BenchAt = new(1300, 300, 2000);

    /// <summary>
    /// A finished mine for <paramref name="operators"/> with <see cref="MineNodes"/> and a bench for three with <see cref="BenchNodes"/>, both the
    /// player's, in a world whose production reads <see cref="Furniture"/>.
    /// </summary>
    sealed class Rig : IDisposable
    {
        public SimWorld World { get; }
        public ProductionSystem Production { get; }
        public Dictionary<string, FurnitureUse> Furniture { get; } = new(StringComparer.Ordinal);
        public string MineSite { get; }
        public string BenchSite { get; }
        readonly Squad _squad;

        public Rig(int operators = 2, IWalkability? ground = null)
        {
            var db = Database(operators);
            var walk = ground ?? new OpenGroundWalkability(SyntheticTown.Ground);
            Production = new ProductionSystem(db, BaseGame, BodyOptions.Default, new ItemFactory(db, BaseGame), null) { Furniture = Furniture };
            World = new SimWorld(new WorldSettings { Seed = 5, PublishSnapshots = false }, walk,
                [new PlayerSystem(), new MovementSystem(new PathService(walk, true)), Production]);
            World.Player.Faction = PlayerFaction;
            World.CarryUnstoredOutput = false;

            // A character with no squad runs no chooser, so it would take no order or job.
            _squad = new Squad { Id = World.Squads.NextId(), TemplateId = "t", Faction = PlayerFaction };
            World.Squads.Add(_squad);
            MineSite = Place(Mine, MineAt);
            BenchSite = Place(Bench, BenchAt);
        }

        string Place(string record, Vector3 at)
        {
            string id = World.Buildings.NewId(WorldLayout.ZoneOf(at.X, at.Z));
            World.Buildings.Add(new BuildSite { Id = id, Record = record, Position = at, Owner = PlayerFaction, Town = 1, Materials = [], Complete = true });
            return id;
        }

        internal static GameDatabase Database(int operators)
        {
            var node = SyntheticTown.Rec("70-f", FcsRecordType.Building, "Use node");
            node.Bools["is node"] = true;
            node.Ints["node type"] = 4;
            var water = SyntheticTown.Rec(Water, FcsRecordType.Item, "Water");
            water.Floats["weight kg"] = 1;
            water.Ints["stackable"] = 100;
            var dig = SyntheticTown.Rec("61-f", FcsRecordType.BuildingFunctionality, "dig");
            dig.Ints["function"] = MachineData.MineFunction;
            dig.Ints["stat used"] = (int)StatsEnumerated.Labouring;
            dig.Floats["production mult"] = 0.05f;
            dig.References["produces"] = [new FcsReference(Water, 10, 0, 0)];
            var mine = SyntheticTown.Rec(Mine, FcsRecordType.Building, "Mine");
            mine.Ints["max operators"] = operators;
            mine.References["functionality"] = [SyntheticTown.Ref("61-f")];
            for (int i = 0; i < MineNodes.Length; i++)
                mine.Instances.Add(new FcsInstance { Id = $"{i}", Target = "70-f", Position = MineNodes[i] });

            var sit = SyntheticTown.Rec("71-f", FcsRecordType.BuildingFunctionality, "chair-fixed");
            sit.Ints["function"] = TownBuildings.ChairFunction;
            var bench = SyntheticTown.Rec(Bench, FcsRecordType.Building, "Bench");
            bench.Ints["max operators"] = 3;
            bench.References["functionality"] = [SyntheticTown.Ref("71-f")];
            var quarter = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
            for (int i = 0; i < BenchNodes.Length; i++)
                bench.Instances.Add(new FcsInstance { Id = $"{i}", Target = "70-f", Position = BenchNodes[i], Rotation = quarter });

            var file = new FcsFile();
            file.Records.AddRange([node, water, dig, mine, sit, bench]);
            var db = new GameDatabase();
            db.Apply(file, "furniture.mod");
            return db;
        }

        /// <summary>
        /// A labourer of <paramref name="faction"/> at <paramref name="offset"/> from the mine.
        /// </summary>
        public CharacterId Spawn(Vector3 offset, int faction = PlayerFaction, Vector3? from = null)
        {
            var stats = new CharacterStats();
            stats[StatsEnumerated.Labouring] = 50;
            var cold = new CharacterCold { Name = "W", Race = Human, Stats = stats, Medical = MedicalState.Create(Human, 50), Inventory = new(),
                IsPlayer = faction == PlayerFaction, Faction = faction, SquadId = _squad.Id };
            var id = World.Characters.Spawn(new CharacterHot { Position = (from ?? MineAt) + offset, MaxSpeed = 40, WalkSpeed = 15,
                Task = (byte)CharacterTask.Idle }, cold, 0);
            _squad.Members.Add(id);
            if (_squad.Leader.IsNone) _squad.Leader = id;
            return id;
        }

        public void Order(params CharacterId[] workers) => World.Commands.Enqueue(new OperateOrder(workers, MineSite) { Tick = World.Tick });

        public SeatAnswer Sit(CharacterId id) =>
            Production.SitOn(World, id.Slot, BenchSite, (TaskType)SimulationExtensions.FirstModCode, TaskSource.Goal);

        public void Run(int ticks = 400) => World.RunTicks(ticks);

        public CharacterCold Cold(CharacterId id) => World.Characters.Cold(id.Slot)!;

        /// <summary>
        /// Where the character stands on X/Z, from <paramref name="origin"/>.
        /// </summary>
        public Vector2 Flat(CharacterId id, Vector3 origin)
        {
            var p = World.Characters.Next[id.Slot].Position - origin;
            return new Vector2(p.X, p.Z);
        }

        public Machine MineMachine => World.Machines.Find(MineSite)!;

        public void Dispose() => World.Dispose();
    }

    /// <summary>
    /// Ground of a given height with a hole of <paramref name="radius"/> in the walkable surface round <paramref name="centre"/>, as a machine cuts
    /// in the navmesh: a path to a spot in the hole ends at its rim.
    /// </summary>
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

    static Vector2 Flat(Vector3 v) => new(v.X, v.Z);

    static void On(Vector3 node, Vector2 at) => Assert.True(Vector2.Distance(Flat(node), at) < 0.05f, $"{at}, not on {node}");

    // ------------------------------------------------------------------ own work spots

    /// <summary>
    /// Two workers who start beside one node of a mod's mine for two each work from a node of their own (the game sends both to the nearest).
    /// </summary>
    [Fact]
    public void Workers_at_a_machine_for_two_take_a_node_each()
    {
        using var rig = new Rig();
        rig.Furniture[Mine] = new(Mine, []);
        var first = rig.Spawn(new(-15, 0, 40));
        var second = rig.Spawn(new(-14, 0, 42));
        rig.Order(first, second);

        rig.Run();

        On(MineNodes[0], rig.Flat(first, MineAt));
        On(MineNodes[1], rig.Flat(second, MineAt));
        Assert.True(rig.Cold(first).Operating && rig.Cold(second).Operating);

        // Their clips run from one clock, so they move in step.
        Assert.NotNull(rig.Cold(first).OperateClipStart);
        Assert.Equal(rig.Cold(first).OperateClipStart, rig.Cold(second).OperateClipStart);
    }

    /// <summary>
    /// A machine for two that no mod registered keeps the game's rule: both work by the node nearest them, nobody put on a node of its own.
    /// </summary>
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

    /// <summary>
    /// A node off the walkable surface: the worker's walk ends short of it, and it is put on the node and works rather than stand idle beside it.
    /// </summary>
    [Fact]
    public void A_worker_whose_walk_ends_short_of_its_node_works()
    {
        using var rig = new Rig(ground: new HoledGround(SyntheticTown.Ground, Flat(MineAt + MineNodes[0]), radius: 5));
        rig.Furniture[Mine] = new(Mine, []);
        var worker = rig.Spawn(new(-15, 0, 40));
        rig.Order(worker);

        rig.Run();

        On(MineNodes[0], rig.Flat(worker, MineAt));
        Assert.True(rig.Cold(worker).Operating);
    }

    /// <summary>
    /// On a hillside each worker stands on the ground at its node, not at the machine's height: at one whose node lies in a hole of the walkable
    /// surface, and at one whose node is further up the slope than the machine's own height limit (45).
    /// </summary>
    [Theory]
    [InlineData(2, 5)]
    [InlineData(4, 0)]
    public void Workers_on_a_hillside_stand_on_the_ground(float rise, float hole)
    {
        float Slope(float x, float z) => MineAt.Y + (z - MineAt.Z) * rise;
        using var rig = new Rig(ground: new HoledGround(Slope, Flat(MineAt + MineNodes[0]), hole));
        rig.Furniture[Mine] = new(Mine, []) { MinUsers = 2 };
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

    // ------------------------------------------------------------------ a mod's machine

    /// <summary>
    /// A node of a higher priority level is left alone while one of a lower level is free, though it is the nearest.
    /// </summary>
    [Fact]
    public void Nodes_of_a_higher_priority_fill_last()
    {
        using var rig = new Rig(operators: 3);
        rig.Furniture[Mine] = new FurnitureUse(Mine, [new FurnitureNode { Priority = 1 }, new FurnitureNode(), new FurnitureNode()]);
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

    /// <summary>
    /// An operator standing on a free node takes it, though a lower level is free: after a load one who held a higher node while the lower was
    /// busy keeps the node it stood at.
    /// </summary>
    [Fact]
    public void An_operator_on_a_free_node_keeps_it()
    {
        using var rig = new Rig(operators: 3);
        rig.Furniture[Mine] = new FurnitureUse(Mine, [new FurnitureNode { Priority = 1 }, new FurnitureNode(), new FurnitureNode()]);
        var worker = rig.Spawn(MineNodes[0] with { Y = 0 });
        rig.Order(worker);

        rig.Run(60);

        On(MineNodes[0], rig.Flat(worker, MineAt));
        Assert.True(rig.Cold(worker).Operating);
    }

    /// <summary>
    /// Each worker plays its node's clip; a node without one plays the machine's.
    /// </summary>
    [Fact]
    public void Each_node_plays_its_own_clip()
    {
        using var rig = new Rig();
        rig.Furniture[Mine] = new FurnitureUse(Mine, [new FurnitureNode { Clip = "saw pull" }]);
        var first = rig.Spawn(new(-15, 0, 40));
        var second = rig.Spawn(new(15, 0, 40));
        rig.Order(first, second);

        rig.Run();

        Assert.Equal("saw pull", rig.Cold(first).OperateClip);
        Assert.Equal(rig.Production.Data(Mine)!.Animation, rig.Cold(second).OperateClip);
    }

    /// <summary>
    /// The first worker waits idle at its node for the second ("Waiting for coworkers"), and both work once the minimum stands at the machine.
    /// </summary>
    [Fact]
    public void Workers_wait_for_the_minimum_crew()
    {
        using var rig = new Rig();
        rig.Furniture[Mine] = new FurnitureUse(Mine, []) { MinUsers = 2 };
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

    /// <summary>
    /// A worker sent by its job list gives up after the furniture's wait and leaves the machine out for a while.
    /// </summary>
    [Fact]
    public void A_job_worker_gives_up_after_the_wait()
    {
        using var rig = new Rig();
        rig.Furniture[Mine] = new FurnitureUse(Mine, []) { MinUsers = 2, WaitSeconds = 5 };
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

    /// <summary>
    /// A worker of another faction finds no node it may use on a machine whose nodes are all private, and lets it go; public nodes take it.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Private_nodes_are_the_owners_alone(bool isPrivate)
    {
        using var rig = new Rig();
        FurnitureNode node = new() { Private = isPrivate };
        rig.Furniture[Mine] = new FurnitureUse(Mine, [node, node, node]);
        var stranger = rig.Spawn(new(-15, 0, 40), faction: PlayerFaction + 1);
        var owner = rig.Spawn(new(15, 0, 40));
        rig.Order(stranger, owner);

        rig.Run();

        Assert.Equal(!isPrivate, rig.Cold(stranger).Operating);
        Assert.True(rig.Cold(owner).Operating);
    }

    /// <summary>
    /// The users list names each worker with its node and whether it stands there.
    /// </summary>
    [Fact]
    public void Users_name_their_nodes()
    {
        using var rig = new Rig();
        rig.Furniture[Mine] = new FurnitureUse(Mine, []);
        var first = rig.Spawn(new(-15, 0, 40));
        var second = rig.Spawn(new(15, 0, 40));
        rig.Order(first, second);
        rig.Run();

        var users = new List<FurnitureUser>();
        rig.Production.FurnitureUsers(rig.World, rig.MineSite, users);

        Assert.Equal([new FurnitureUser(first, 0, true), new FurnitureUser(second, 1, true)], users.OrderBy(u => u.Node));
    }

    // ------------------------------------------------------------------ a mod's seat

    /// <summary>
    /// A mod's seat holds one sitter per node up to its <c>max operators</c>, by priority, each playing its node's clip.
    /// </summary>
    [Fact]
    public void A_mod_seat_seats_one_per_node_by_priority()
    {
        using var rig = new Rig();
        rig.Furniture[Bench] = new FurnitureUse(Bench,
            [new FurnitureNode { Priority = 2 }, new FurnitureNode { Clip = "chess left" }, new FurnitureNode { Priority = 1, Clip = "chess right" }]);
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

    /// <summary>
    /// A seat whose nodes are all private takes its owner's faction only.
    /// </summary>
    [Fact]
    public void A_private_seat_turns_strangers_away()
    {
        using var rig = new Rig();
        FurnitureNode own = new() { Private = true };
        rig.Furniture[Bench] = new FurnitureUse(Bench, [own, own, own]);

        Assert.Equal(SeatAnswer.Taken, rig.Sit(rig.Spawn(new(0, 0, 3), faction: PlayerFaction + 1, from: BenchAt)));
        Assert.Equal(SeatAnswer.Seated, rig.Sit(rig.Spawn(new(0, 0, 4), from: BenchAt)));
    }

    // ------------------------------------------------------------------ a mod's bed

    /// <summary>
    /// In a mod's bed the sleepers take nodes by priority and play their node's clip, and a sleeper keeps its node when a lower one frees.
    /// </summary>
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
        var site = new BuildSite { Id = world.Buildings.NewId(WorldLayout.ZoneOf(at.X, at.Z)), Record = "72-b", Position = at,
            Owner = data.PlayerFaction, Materials = [], Complete = true };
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

        Assert.True(world.Fixtures.LeaveBed(world, first));
        world.Fixtures.HoldCaged(world);

        Assert.Equal(at + left, world.Characters.Next[second.Slot].Position);
    }

    // ------------------------------------------------------------------ registration

    /// <summary>
    /// A furniture use names its building, a minimum of at least 1 and a wait within bounds; a node past the list takes the defaults.
    /// </summary>
    [Fact]
    public void A_furniture_use_refuses_what_cannot_be_used()
    {
        Assert.Null(new FurnitureUse("b", []).Refusal());
        Assert.NotNull(new FurnitureUse(" ", []).Refusal());
        Assert.NotNull(new FurnitureUse("b", []) { MinUsers = 0 }.Refusal());
        Assert.NotNull(new FurnitureUse("b", []) { WaitSeconds = -1 }.Refusal());
        Assert.NotNull(new FurnitureUse("b", []) { WaitSeconds = float.NaN }.Refusal());
        Assert.NotNull(new FurnitureUse("b", [null!]).Refusal());
        Assert.Equal(new FurnitureNode(), new FurnitureUse("b", [new FurnitureNode { Priority = 3 }]).Node(1));
    }

    /// <summary>
    /// A minimum crew above the building's <c>max operators</c> is refused at registration: nobody would ever work the machine.
    /// </summary>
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

    /// <summary>
    /// A minimum crew above the record's use nodes is refused too: each operator of a crew holds a node, so the crew could never gather. A bench
    /// with no use node of its own still takes the default minimum of 1.
    /// </summary>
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

    /// <summary>
    /// A mod that registers furniture and nothing else still reaches the worlds: its furniture counts as something added, and the production system
    /// built with it holds the use.
    /// </summary>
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
        Assert.Equal(2, systems.Systems.OfType<ProductionSystem>().Single().FurnitureOf(Mine)?.MinUsers);
    }
}
