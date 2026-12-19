using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using static Meitou.Tests.Bodies.BodyFixtures;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// A seat a code mod registered (<see cref="FurnitureUse"/>) sits each character at a use node of its own, up to its <c>max operators</c> (Meitou,
/// docs/game/ai-tasks.md "Town goals"); any other seat keeps the original's one sitter at its origin.
/// </summary>
public class SharedSeatTests
{
    const int PlayerFaction = 2;

    static readonly Vector3[] Nodes = [Vector3.Zero, new(6, 0, 0), new(-6, 0, 0)];
    static readonly Vector3 BenchAt = new(1000, 300, 2000);

    sealed class Rig : IDisposable
    {
        public SimWorld World { get; }
        public string Bench { get; }
        readonly ProductionSystem _production;
        readonly Squad _squad;

        public Rig(int operators, int nodes = 3, float yaw = 0, bool registered = true, int chairFlags = 0, FurnitureUse? customUse = null,
            Vector3? tableAt = null)
        {
            var db = Database(operators, nodes, chairFlags);
            var walk = new OpenGroundWalkability(SyntheticTown.Ground);
            _production = new ProductionSystem(db, BaseGame, BodyOptions.Default, new ItemFactory(db, BaseGame), null)
            {
                Furniture = registered
                    ? new Dictionary<string, FurnitureUse> { ["72-s"] = customUse ?? new("72-s", []) }
                    : null,
            };
            World = new SimWorld(new WorldSettings { Seed = 5, PublishSnapshots = false }, walk,
                [new PlayerSystem(), new MovementSystem(new PathService(walk, true)), _production]);
            World.Player.Faction = PlayerFaction;

            _squad = new Squad { Id = World.Squads.NextId(), TemplateId = "t", Faction = PlayerFaction };
            World.Squads.Add(_squad);

            Bench = World.Buildings.NewId(WorldLayout.ZoneOf(BenchAt.X, BenchAt.Z));
            World.Buildings.Add(new BuildSite
            {
                Id = Bench, Record = "72-s", Position = BenchAt, Rotation = SimRotation.AroundAxis(Vector3.UnitY, yaw), Owner = PlayerFaction,
                Town = 1, Materials = [], Complete = true,
            });

            if (tableAt is { } tbl)
            {
                string tableId = World.Buildings.NewId(WorldLayout.ZoneOf(tbl.X, tbl.Z));
                World.Buildings.Add(new BuildSite
                {
                    Id = tableId, Record = "74-s", Position = tbl, Owner = PlayerFaction, Town = 1, Materials = [], Complete = true,
                });
            }
        }

        static GameDatabase Database(int operators, int nodes, int chairFlags)
        {
            var node = SyntheticTown.Rec("70-s", FcsRecordType.Building, "Use node");
            node.Bools["is node"] = true;
            node.Ints["node type"] = 4;
            var function = SyntheticTown.Rec("71-s", FcsRecordType.BuildingFunctionality, "chair");
            function.Ints["function"] = TownBuildings.ChairFunction;
            function.Ints["flags"] = chairFlags;
            var bench = SyntheticTown.Rec("72-s", FcsRecordType.Building, "Bench");
            bench.Ints["max operators"] = operators;
            bench.References["functionality"] = [SyntheticTown.Ref("71-s")];

            var quarter = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
            for (int i = 0; i < nodes; i++)
                bench.Instances.Add(new FcsInstance { Id = $"{i}", Target = "70-s", Position = Nodes[i], Rotation = quarter });

            var tableFn = SyntheticTown.Rec("73-s", FcsRecordType.BuildingFunctionality, "table");
            tableFn.Ints["function"] = TownBuildings.TableFunction;
            var table = SyntheticTown.Rec("74-s", FcsRecordType.Building, "Table");
            table.References["functionality"] = [SyntheticTown.Ref("73-s")];

            var file = new FcsFile();
            file.Records.AddRange([node, function, bench, tableFn, table]);
            var db = new GameDatabase();
            db.Apply(file, "seats.mod");
            return db;
        }

        public CharacterId Spawn(Vector3 offset)
        {
            var cold = new CharacterCold
            {
                Name = "S", Race = Human, Stats = new CharacterStats(), Medical = MedicalState.Create(Human, 50),
                Inventory = new(), IsPlayer = true, Faction = PlayerFaction, SquadId = _squad.Id,
            };
            var id = World.Characters.Spawn(new CharacterHot
            {
                Position = BenchAt + offset, MaxSpeed = 40, WalkSpeed = 15, Task = (byte)CharacterTask.Idle,
            }, cold, 0);
            _squad.Members.Add(id);
            if (_squad.Leader.IsNone) _squad.Leader = id;
            return id;
        }

        public ProductionSystem Production => _production;

        public SeatAnswer Sit(CharacterId id) =>
            _production.SitOn(World, id.Slot, Bench, (TaskType)SimulationExtensions.FirstModCode, TaskSource.Goal);

        public void Run(int ticks = 60)
        {
            for (int i = 0; i < ticks; i++) World.RunTick();
        }

        public Vector3 At(CharacterId id) => World.Characters.Next[id.Slot].Position - BenchAt;

        public void Dispose() => World.Dispose();
    }

    static void Near(Vector3 expected, Vector3 actual) => Assert.True(Vector3.Distance(expected, actual) < 0.05f, $"{actual}, not {expected}");

    [Fact]
    public void Sitters_share_a_bench_side_by_side()
    {
        using var rig = new Rig(operators: 3);
        CharacterId[] sitters = [rig.Spawn(new(3, 0, 4)), rig.Spawn(new(3, 0, 5)), rig.Spawn(new(3, 0, 6))];
        foreach (var id in sitters) Assert.Equal(SeatAnswer.Seated, rig.Sit(id));

        rig.Run();
        Vector3[] places = [.. sitters.Select(rig.At)];
        rig.Run();

        Assert.All(Nodes, n => Assert.Single(places, p => Vector3.Distance(p, n) < 0.05f));
        for (int i = 0; i < sitters.Length; i++) Near(places[i], rig.At(sitters[i]));
    }

    [Fact]
    public void Places_turn_with_the_bench()
    {
        using var rig = new Rig(operators: 2, yaw: MathF.PI / 2);
        var first = rig.Spawn(new(1, 0, 1));
        var second = rig.Spawn(new(0, 0, 8));
        rig.Sit(first);
        rig.Sit(second);

        rig.Run();

        Near(Vector3.Zero, rig.At(first));
        Assert.Equal(6, MathF.Abs(rig.At(second).Z), 0.05f);
        Assert.Equal(MathF.PI / 2, rig.World.Characters.Next[second.Slot].Yaw, 0.01f);
    }

    /// <summary>
    /// <see cref="FurnitureNode.FaceNode"/> faces the building's placement yaw plus node yaw directly, ignoring nearby table attraction (for example
    /// two players facing each other across a game table placed beside another table).
    /// </summary>
    [Fact]
    public void FaceNode_ignores_nearby_table_attraction()
    {
        // Table to +X (yaw +PI/2 from bench). With chairFlags=1, default facing turns toward the table; FaceNode=true stays at building yaw (0).
        var tableAt = BenchAt + new Vector3(30, 0, 0);
        using var attracted = new Rig(operators: 2, chairFlags: 1, tableAt: tableAt,
            customUse: new FurnitureUse("72-s", [new FurnitureNode { FaceNode = false }]));
        using var direct = new Rig(operators: 2, chairFlags: 1, tableAt: tableAt,
            customUse: new FurnitureUse("72-s", [new FurnitureNode { FaceNode = true }]));

        var s1 = attracted.Spawn(new(0, 0, 2));
        var s2 = direct.Spawn(new(0, 0, 2));
        attracted.Sit(s1);
        direct.Sit(s2);
        attracted.Run();
        direct.Run();

        Assert.Equal(MathF.PI / 2, attracted.World.Characters.Next[s1.Slot].Yaw, 0.05f);
        Assert.Equal(0, direct.World.Characters.Next[s2.Slot].Yaw, 0.05f);
    }

    [Theory]
    [InlineData(2, 3, 2)]
    [InlineData(3, 2, 2)]
    [InlineData(1, 3, 1)]
    [InlineData(3, 1, 1)]
    [InlineData(3, 0, 1)]
    public void A_mod_seats_as_many_as_there_are_places(int operators, int nodes, int places)
    {
        using var rig = new Rig(operators, nodes);

        for (int i = 0; i < places; i++) Assert.Equal(SeatAnswer.Seated, rig.Sit(rig.Spawn(new(i, 0, 5))));

        Assert.Equal(SeatAnswer.Taken, rig.Sit(rig.Spawn(new(0, 0, 6))));
    }

    [Fact]
    public void An_unregistered_seat_seats_one_at_its_origin()
    {
        using var rig = new Rig(operators: 3, registered: false);
        var sitter = rig.Spawn(new(8, 0, 2));
        Assert.Equal(SeatAnswer.Seated, rig.Sit(sitter));

        rig.Run();

        Near(Vector3.Zero, rig.At(sitter));
        Assert.Equal(SeatAnswer.Taken, rig.Sit(rig.Spawn(new(0, 0, 6))));
    }

    [Fact]
    public void A_place_left_is_free_again()
    {
        using var rig = new Rig(operators: 2, nodes: 2);
        var first = rig.Spawn(new(0, 0, 4));
        var second = rig.Spawn(new(6, 0, 4));
        rig.Sit(first);
        rig.Sit(second);
        rig.Run();

        rig.World.Characters.Remove(first);
        var third = rig.Spawn(new(6, 0, 6));
        Assert.Equal(SeatAnswer.Seated, rig.Sit(third));
        rig.Run();

        Near(Nodes[1], rig.At(second));
        Near(Nodes[0], rig.At(third));
    }

    [Fact]
    public void Claims_look_only_as_far_as_the_registered_seats()
    {
        using var shared = new Rig(operators: 2);
        using var plain = new Rig(operators: 2, registered: false);

        Assert.Equal(7, shared.World.Furniture.SharedSeatReach, 3);
        Assert.Equal(0, plain.World.Furniture.SharedSeatReach);
    }

    [Fact]
    public void Townspeople_leave_a_shared_bench_in_use_alone()
    {
        using var rig = new Rig(operators: 2);
        Assert.False(TownPlaceClaims.Operated(rig.World, BenchAt));
        var sitter = rig.Spawn(new(8, 0, 1));
        rig.Sit(sitter);

        rig.Run();

        Near(Nodes[1], rig.At(sitter));
        Assert.True(TownPlaceClaims.Operated(rig.World, BenchAt));
        Assert.False(TownPlaceClaims.Operated(rig.World, BenchAt + new Vector3(20, 0, 0)));
    }
}
