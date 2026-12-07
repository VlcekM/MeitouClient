using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Movement.Formations;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

public class MovementTests
{
    static SimWorld Flat(int threads = 1, Func<float, float, float>? ground = null, bool synchronous = true, params ITickSystem[] extra)
    {
        var walk = new OpenGroundWalkability(ground ?? SyntheticTown.Ground);
        var movement = new MovementSystem(new PathService(walk, synchronous));
        return new SimWorld(new WorldSettings { Threads = threads, PublishSnapshots = false }, walk, [movement, .. extra]);
    }

    static CharacterId Add(SimWorld w, Vector3 at, CharacterTask task = CharacterTask.Idle, float max = 80, float walk = 15,
            byte mode = SpeedMode.Free)
    {
        var hot = new CharacterHot { Position = at, Health = 100, Task = (byte)task, MaxSpeed = max, WalkSpeed = walk, Mode = mode };
        var squad = new Squad { Id = w.Squads.NextId(), TemplateId = "t" };
        w.Squads.Add(squad);

        // A character with no squad runs no chooser, so it would start no order (OrderStep.Runs).
        var id = w.Characters.Spawn(hot, new CharacterCold { SquadId = squad.Id, RunSpeed = mode }, 0);   // an order walks in the mover's own mode
        squad.Members.Add(id);
        squad.Leader = id;
        return id;
    }

    static Vector3 Where(SimWorld w, CharacterId id) => w.Characters.Previous[id.Slot].Position;

    [Fact]
    public void A_move_order_walks_the_character_to_the_target_and_it_idles_there()
    {
        using var w = Flat();
        var id = Add(w, new(0, 300, 0));
        w.Commands.Enqueue(new MoveOrder([id], new Vector3(400, 0, 0)) { Tick = 0 });
        w.RunTicks(30 * 3);
        var mid = Where(w, id);

        Assert.InRange(mid.X, 50, 399);

        w.RunTicks(30 * 12);
        var end = Where(w, id);

        Assert.InRange(Vector2.Distance(new(end.X, end.Z), new(400, 0)), 0, MovementSystem.ArriveRadius + 1);
        Assert.Equal((byte)CharacterTask.Idle, w.Characters.Previous[id.Slot].Task);
        Assert.Equal(0, w.Characters.Previous[id.Slot].Velocity.Length());
        Assert.Equal(300, end.Y);
    }

    /// <summary>
    /// MoveOrder.Points (engine): the characters given points of their own walk to them instead of scattering around the order's target.
    /// </summary>
    [Fact]
    public void A_move_order_with_points_walks_each_listed_character_to_its_own_point()
    {
        using var w = Flat();
        var left = Add(w, new(0, 300, 0));
        var right = Add(w, new(20, 300, 0));
        var points = new Dictionary<CharacterId, Vector3> { [left] = new(300, 0, 100), [right] = new(300, 0, 160) };

        w.Commands.Enqueue(new MoveOrder([left, right], new Vector3(300, 0, 130)) { Tick = 0, Points = points });
        w.RunTicks(30 * 15);

        foreach (var (id, point) in points)
        {
            var end = Where(w, id);
            Assert.InRange(Vector2.Distance(new(end.X, end.Z), new(point.X, point.Z)), 0, MovementSystem.ArriveRadius + 1);
        }
    }

    /// <summary>
    /// Engine: a move order's facing turns the listed character to its yaw once its walk arrives, and keeps it standing; one not listed keeps the
    /// way it walked.
    /// </summary>
    [Fact]
    public void A_move_order_with_facings_turns_each_listed_character_on_arrival()
    {
        using var w = Flat();
        var turned = Add(w, new(0, 300, 0));
        var plain = Add(w, new(20, 300, 0));
        var points = new Dictionary<CharacterId, Vector3> { [turned] = new(0, 0, 200), [plain] = new(20, 0, 200) };
        float west = -MathF.PI / 2;

        w.Commands.Enqueue(new MoveOrder([turned, plain], new Vector3(10, 0, 200))
        {
            Tick = 0,
            Points = points,
            Facings = new Dictionary<CharacterId, float> { [turned] = west },
        });
        w.RunTicks(30 * 15);

        Assert.Equal(0, MathF.IEEERemainder(w.Characters.Previous[turned.Slot].Yaw - west, MathF.Tau), 0.01f);
        Assert.Equal(0, MathF.IEEERemainder(w.Characters.Previous[plain.Slot].Yaw, MathF.Tau), 0.2f);
    }

    /// <summary>
    /// Engine: a character on Hold turns to its move's facing on arrival too (its hold point follows the move, Task_Move FUN_140354600).
    /// </summary>
    [Fact]
    public void A_character_on_hold_turns_to_its_facing_on_arrival()
    {
        using var w = Flat();
        var id = Add(w, new(0, 300, 0));
        var cold = w.Characters.Cold(id.Slot)!;
        cold.Orders |= Meitou.Simulation.Player.CharacterOrders.Hold;
        float back = MathF.PI;

        w.Commands.Enqueue(new MoveOrder([id], new Vector3(0, 0, 200))
        {
            Tick = 0,
            Points = new Dictionary<CharacterId, Vector3> { [id] = new(0, 0, 200) },
            Facings = new Dictionary<CharacterId, float> { [id] = back },
        });
        w.RunTicks(30 * 15);

        Assert.True(Meitou.Simulation.Player.Orders.Holding(cold));
        Assert.InRange(Vector2.Distance(new(Where(w, id).X, Where(w, id).Z), new(0, 200)), 0, MovementSystem.ArriveRadius + 1);
        Assert.Equal(0, MathF.IEEERemainder(w.Characters.Previous[id.Slot].Yaw - back, MathF.Tau), 0.01f);
    }

    /// <summary>
    /// Engine: a player character's order step pops its move once the walker is within 12 of the point (PlayerOrders.PopDone) while the walk goes
    /// on; the move's facing is still applied when the walk really ends, with Hold on or off.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_player_move_popped_short_of_its_point_still_turns_to_its_facing_at_the_walks_end(bool hold)
    {
        using var w = Flat();
        var id = Add(w, new(0, 300, 160), max: 8, walk: 4);   // slow: the order step's look comes within 12 of the point
        var cold = w.Characters.Cold(id.Slot)!;
        cold.IsPlayer = true;
        if (hold) cold.Orders |= Meitou.Simulation.Player.CharacterOrders.Hold;
        float back = MathF.PI;

        w.Commands.Enqueue(new MoveOrder([id], new Vector3(0, 300, 200))
        {
            Tick = 0,
            Points = new Dictionary<CharacterId, Vector3> { [id] = new(0, 300, 200) },
            Facings = new Dictionary<CharacterId, float> { [id] = back },
        });
        w.RunTicks(30 * 15);

        Assert.Null(cold.OrderQueue.Front);
        Assert.Null(cold.ArrivalFacing);
        Assert.InRange(Vector2.Distance(new(Where(w, id).X, Where(w, id).Z), new(0, 200)), 0, MovementSystem.ArriveRadius + 1);
        Assert.Equal(0, MathF.IEEERemainder(w.Characters.Previous[id.Slot].Yaw - back, MathF.Tau), 0.01f);
    }

    /// <summary>
    /// Engine: a mod's formation slots (<see cref="SquadFormationSlots"/>) replace the faction formation's for the listed followers, so following
    /// the leader they keep station at the mod's places, turned with the leader's heading; empty slots give the faction formation back.
    /// </summary>
    [Fact]
    public void A_mods_formation_slots_set_where_followers_keep_station_behind_their_leader()
    {
        using var w = Flat(extra: new Meitou.Simulation.Player.PlayerSystem());
        var leader = Add(w, new(0, 300, 0));
        var left = Add(w, new(-10, 300, -10));
        var right = Add(w, new(10, 300, -10));
        var squad = w.Squads.Find(w.Characters.Cold(leader.Slot)!.SquadId)!;
        foreach (var id in new[] { left, right }) Join(w, squad, id);
        foreach (var id in new[] { leader, left, right })
        {
            var cold = w.Characters.Cold(id.Slot)!;
            cold.IsPlayer = true;   // the order step runs their follow
            cold.Medical = new Meitou.Simulation.Bodies.MedicalState([]);   // awake: a follow needs a free character
        }
        var slots = new Dictionary<CharacterId, Vector2> { [left] = new(0, -30), [right] = new(0, 30) };

        w.Commands.Enqueue(new SquadFormationSlots(squad.Id, slots) { Tick = 0 });
        w.Commands.Enqueue(new FollowOrder([left, right], leader) { Tick = 0 });
        w.Commands.Enqueue(new MoveOrder([leader], new Vector3(0, 300, 600)) { Tick = 1 });
        w.RunTicks(30 * 25);

        Assert.Equal(new Vector2(0, -30), squad.FormationSlots[left]);
        Assert.Equal(new Vector2(0, 30), squad.FormationSlots[right]);
        var lead = new Vector2(Where(w, leader).X, Where(w, leader).Z);
        foreach (var (id, slot) in slots)
        {
            var expected = lead + Formation.ToWorld(slot, new Vector2(0, 1));
            var at = new Vector2(Where(w, id).X, Where(w, id).Z);
            Assert.InRange(at.X - expected.X, -2, 2);   // across: exactly the mod's slot
            Assert.InRange(at.Y - expected.Y, -MovementSystem.ModSlotSettle - 1, 2);  // along: at its place, no stand-off short of it

        }

        w.Commands.Enqueue(new SquadFormationSlots(squad.Id, null) { Tick = w.Tick });
        w.RunTicks(2);

        Assert.Null(squad.ModFormationSlots);
        Assert.NotEqual(new Vector2(0, -30), squad.FormationSlots[left]);
    }

    /// <summary>
    /// Engine: a mod's formation slot that is not finite leaves the squad's formation as it was.
    /// </summary>
    [Fact]
    public void A_mods_formation_with_a_slot_not_finite_is_refused()
    {
        using var w = Flat();
        var leader = Add(w, new(0, 300, 0));
        var squad = w.Squads.Find(w.Characters.Cold(leader.Slot)!.SquadId)!;

        w.Commands.Enqueue(new SquadFormationSlots(squad.Id, new Dictionary<CharacterId, Vector2> { [leader] = new(float.NaN, 0) }) { Tick = 0 });
        w.RunTicks(2);

        Assert.Null(squad.ModFormationSlots);
    }

    /// <summary>
    /// Engine (docs/game/formations.md "Following"): with Formation drag and Advanced squad formations on, a player squad's own shape lays its
    /// followers' slots (<see cref="FollowSlots"/>: here a line behind a leader walking ahead, at the drag's gap); with Formation drag off they
    /// keep the faction formation's again.
    /// </summary>
    [Fact]
    public void A_player_squads_own_shape_sets_where_its_followers_keep_station()
    {
        using var w = Flat(extra: new Meitou.Simulation.Player.PlayerSystem());
        var (squad, leader, left, right) = FollowingTrio(w);
        w.Player.Faction = squad.Faction;
        (w.FormationDrag, w.SquadFormations) = (true, true);
        (squad.Shape, squad.LeaderAhead, squad.FormationGap) = (FormationShape.Line, true, 10);
        w.RunTicks(30);

        float[] radii = [.. new[] { leader, left, right }.Select(id => Meitou.Simulation.Combat.CombatSteering.Radius(w.Characters.Cold(id.Slot)))];
        var expected = FollowSlots.Of(FormationShape.Line, radii, 0, true, 10);
        Assert.Equal(expected[1], squad.FormationSlots[left]);
        Assert.Equal(expected[2], squad.FormationSlots[right]);
        Assert.True(squad.HasOwnSlot(left) && squad.HasOwnSlot(right));

        w.FormationDrag = false;
        w.RunTicks(2);

        Assert.Null(squad.ShapeSlots);
        Assert.NotEqual(expected[1], squad.FormationSlots[left]);
    }

    /// <summary>
    /// Engine: with only Formation drag on, a squad a drag spaced follows as a line at that gap, whatever shape it holds; one no drag spaced keeps
    /// the faction formation.
    /// </summary>
    [Fact]
    public void With_only_formation_drag_a_spaced_squad_follows_as_a_line_at_its_gap()
    {
        using var w = Flat(extra: new Meitou.Simulation.Player.PlayerSystem());
        var (squad, leader, left, right) = FollowingTrio(w);
        w.Player.Faction = squad.Faction;
        w.FormationDrag = true;
        squad.Shape = FormationShape.Circle;
        w.RunTicks(30);

        Assert.Null(squad.ShapeSlots);

        squad.FormationGap = 6;
        w.RunTicks(2);

        float[] radii = [.. new[] { leader, left, right }.Select(id => Meitou.Simulation.Combat.CombatSteering.Radius(w.Characters.Cold(id.Slot)))];
        var expected = FollowSlots.Of(FormationShape.Line, radii, 0, false, 6);
        Assert.Equal(expected[1], squad.FormationSlots[left]);
        Assert.Equal(expected[2], squad.FormationSlots[right]);
    }

    /// <summary>
    /// Outdoor height differences must not collapse a caravan's slots onto its leader (#2125): the same spacing holds up and down a hill.
    /// </summary>
    [Theory]
    [InlineData(-0.5f)]
    [InlineData(0)]
    [InlineData(0.5f)]
    public void A_caravan_keeps_its_slots_on_sloping_ground(float slope)
    {
        using var w = Flat(ground: (x, _) => 300 + slope * x);
        var leader = Add(w, new(0, 300, 0));
        var squad = w.Squads.Find(w.Characters.Cold(leader.Slot)!.SquadId)!;
        squad.SetFaction(0);
        w.FactionFormations = [(int)SquadFormation.Caravan];
        var followers = new List<CharacterId>();
        for (int i = 0; i < 4; i++)
        {
            var follower = Add(w, new(0, 300, 100 + i * 30), CharacterTask.Follow);
            Join(w, squad, follower);
            followers.Add(follower);
        }

        w.RunTicks(30 * 30);

        foreach (var follower in followers)
        {
            var expected = squad.FormationSlots[follower];   // a standing head's formation faces -X
            var at = Where(w, follower);
            Assert.Equal(expected, w.Characters.Previous[follower.Slot].Goal);
            Assert.InRange(Vector2.Distance(new(at.X, at.Z), expected), 0, 21);
            Assert.Equal(300 + slope * at.X, at.Y, 0.01f);
        }
    }

    /// <summary>
    /// A formation slot on a different building floor still sends its follower to the leader, rather than into the shaft beside a ramp (#2051).
    /// </summary>
    [Theory]
    [InlineData(-40)]
    [InlineData(40)]
    public void A_follower_does_not_take_a_slot_on_another_building_floor(float difference)
    {
        var walk = new SplitFloor(difference);
        using var w = new SimWorld(new WorldSettings { Threads = 1, PublishSnapshots = false }, walk,
            [new MovementSystem(new PathService(walk, synchronous: true))]);
        var leader = Add(w, new(0, 300, 0));
        var follower = Add(w, new(0, 300, 100), CharacterTask.Follow);
        var squad = w.Squads.Find(w.Characters.Cold(leader.Slot)!.SquadId)!;
        Join(w, squad, follower);
        w.Commands.Enqueue(new SquadFormationSlots(squad.Id, new Dictionary<CharacterId, Vector2> { [follower] = new(80, 0) }) { Tick = 0 });

        w.RunTicks(5);

        Assert.Equal(new Vector2(80, 0), squad.FormationSlots[follower]);
        Assert.Equal(Vector2.Zero, w.Characters.Previous[follower.Slot].Goal);
        Assert.Equal(300, w.Characters.Cold(follower.Slot)!.GoalHeight);
    }

    /// <summary>
    /// Two building floors beside each other, with the formation slot across the edge and the leader on the first floor.
    /// </summary>
    sealed class SplitFloor(float difference) : IWalkability
    {
        /// <summary>
        /// The surface under the requested point.
        /// </summary>
        public float GroundHeight(float x, float z) => 300 + (x >= 40 ? difference : 0);

        /// <summary>
        /// Both floors are walkable, so following must choose the right destination before asking for a path.
        /// </summary>
        public bool IsWalkable(float x, float z) => true;

        /// <summary>
        /// A direct route on the requested surface, sufficient for the approach to the leader on its own floor.
        /// </summary>
        public PathResult FindPath(Vector3 from, Vector3 to) => new([from, new(to.X, GroundHeight(to.X, to.Z), to.Z)]);

        /// <summary>
        /// These surfaces belong to the same building.
        /// </summary>
        public string? InteriorNear(Vector3 at, float reach) => "lab";
    }

    /// <summary>
    /// A squad of three awake player characters, the two behind following the leader.
    /// </summary>
    static (Squad Squad, CharacterId Leader, CharacterId Left, CharacterId Right) FollowingTrio(SimWorld w)
    {
        var leader = Add(w, new(0, 300, 0));
        var left = Add(w, new(-10, 300, -10));
        var right = Add(w, new(10, 300, -10));
        var squad = w.Squads.Find(w.Characters.Cold(leader.Slot)!.SquadId)!;
        foreach (var id in new[] { left, right }) Join(w, squad, id);
        foreach (var id in new[] { leader, left, right })
        {
            var cold = w.Characters.Cold(id.Slot)!;
            cold.IsPlayer = true;
            cold.Medical = new Meitou.Simulation.Bodies.MedicalState([]);
        }

        if (squad.Faction < 0) squad.SetFaction(0);
        w.Commands.Enqueue(new FollowOrder([left, right], leader) { Tick = 0 });
        return (squad, leader, left, right);
    }

    /// <summary>
    /// Moves a character into another squad.
    /// </summary>
    static void Join(SimWorld w, Squad squad, CharacterId id)
    {
        var cold = w.Characters.Cold(id.Slot)!;
        w.Squads.Find(cold.SquadId)!.Members.Remove(id);
        cold.SquadId = squad.Id;
        squad.Members.Add(id);
    }

    /// <summary>
    /// FUN_1405c9410: a character whose zone is not loaded is deactivated and takes no step; one in a loaded zone does.
    /// </summary>
    [Fact]
    public void A_character_in_an_unloaded_zone_is_deactivated_until_its_zone_loads()
    {
        using var w = Flat();
        var here = Add(w, new(0, 300, 0));
        var there = Add(w, new(9000, 300, 0));
        w.LoadedZones = new HashSet<Meitou.Data.World.ZoneCoordinate> { Data.World.WorldLayout.ZoneOf(0, 0) };
        w.Commands.Enqueue(new MoveOrder([here], new Vector3(0, 0, 400)) { Tick = 0 });
        w.Commands.Enqueue(new MoveOrder([there], new Vector3(9000, 0, 400)) { Tick = 0 });
        w.RunTicks(60);

        Assert.True(Where(w, here).Z > 50);
        Assert.Equal(0, Where(w, there).Z);

        w.LoadedZones = null;   // everything loaded again
        w.RunTicks(60);

        Assert.True(Where(w, there).Z > 50);
    }

    [Fact]
    public void Characters_do_not_walk_into_the_water_and_unreachable_goals_give_up()
    {
        // A lake between x = 200 and 300.
        float Lake(float x, float z) => x is > 200 and < 300 ? 50 : 300;
        using var w = Flat(ground: Lake);
        var id = Add(w, new(0, 300, 0));
        w.Commands.Enqueue(new MoveOrder([id], new Vector3(500, 0, 0)) { Tick = 0 });
        w.RunTicks(300);

        Assert.True(Where(w, id).X < 200);
        Assert.Equal((byte)CharacterTask.Idle, w.Characters.Previous[id.Slot].Task);
    }

    [Fact]
    public void A_reversal_slows_through_a_stop_at_the_agents_acceleration_and_faces_the_motion()
    {
        using var w = Flat();
        var id = Add(w, new(0, 300, 0));
        w.Commands.Enqueue(new MoveOrder([id], new Vector3(0, 0, 400)) { Tick = 0 });
        w.RunTicks(30);

        Assert.Equal(0, w.Characters.Previous[id.Slot].Yaw, 0.01f);

        // Straight back: the velocity changes by at most the agent's acceleration per tick, and the facing follows the motion.
        w.Commands.Enqueue(new MoveOrder([id], new Vector3(0, 0, -400)) { Tick = w.Tick });
        var v = w.Characters.Previous[id.Slot].Velocity;
        float maxStep = MovementSystem.PathAcceleration(new CharacterCold()) * w.TickSeconds + 0.5f;
        int ticks = 0;
        do
        {
            w.RunTick();
            var now = w.Characters.Previous[id.Slot];

            Assert.InRange(Vector3.Distance(now.Velocity, v), 0, maxStep);

            if (now.Velocity.Length() > 1)

                Assert.InRange(MathF.Abs(MathF.IEEERemainder(now.Yaw - MathF.Atan2(now.Velocity.X, now.Velocity.Z), MathF.Tau)), 0, 0.01f);

            v = now.Velocity;

            Assert.True(++ticks < 60, $"never ran off: velocity {v}");
        }
        while (!(v.Z < -79));

        // 80 units/s round to 80 the other way at 240 units/s per second: two thirds of a second.
        Assert.InRange(ticks, 18, 24);
    }

    [Fact]
    public void Sharp_queued_corners_are_reached_without_circling_a_waypoint()
    {
        using var w = Flat();
        var id = Add(w, new(0, 300, 0), max: 120);
        Vector3[] corners = [new(100, 0, 0), new(0, 0, 30), new(100, 0, 60), new(0, 0, 90)];
        w.Commands.Enqueue(new MoveOrder([id], corners[0]) { Tick = 0 });
        foreach (var c in corners.Skip(1)) w.Commands.Enqueue(new MoveOrder([id], c) { Tick = 0, Queued = true });
        w.RunTicks(30 * 8);
        var end = Where(w, id);

        Assert.InRange(Vector2.Distance(new(end.X, end.Z), new(0, 90)), 0, MovementSystem.ArriveRadius + 1);
        Assert.Equal((byte)CharacterTask.Idle, w.Characters.Previous[id.Slot].Task);
    }

    [Fact]
    public void Spawning_or_removing_in_a_parallel_phase_fails_loudly()
    {
        using var w = Flat(extra: new Misbehaving());
        Add(w, new(0, 300, 0));

        Assert.Throws<InvalidOperationException>(() => w.RunTick());

        using var w2 = Flat(extra: new RemovesInInputs());
        var id = Add(w2, new(0, 300, 0));

        Assert.Throws<InvalidOperationException>(() => w2.RunTick());
        Assert.True(w2.Characters.IsAlive(id));
    }

    /// <summary>
    /// A fighter's footwork step into ground it cannot stand on is turned along the edge rather than dropped (#923: guards backing off into a cliff
    /// stood piled up for good); one straight into a dead end gets no turn either.
    /// </summary>
    [Fact]
    public void A_refused_footwork_step_is_turned_along_the_edge()
    {
        var walk = new OpenGroundWalkability((x, _) => x < 0 ? -1000 : 300);
        var from = new Vector3(0.2f, 300, 0);
        var slid = MovementSystem.SlideStep(walk, from, new Vector2(-1, 0.6f));

        Assert.NotNull(slid);
        Assert.True(walk.IsWalkable(from.X + slid.Value.X, from.Z + slid.Value.Y), "it ends on ground it can stand on");
        Assert.True(slid.Value.Y > 0, "it keeps the step's way along the edge");
        Assert.Null(MovementSystem.SlideStep(walk, from, new Vector2(-1, 0)));
    }

    sealed class Misbehaving : ITickSystem
    {
        public void Think(SimWorld world, Partition partition) =>
            world.Characters.Spawn(new CharacterHot(), new CharacterCold(), world.Tick);
    }

    sealed class RemovesInInputs : ITickSystem
    {
        public void Inputs(SimWorld world, IReadOnlyList<SimCommand> commands) => world.Characters.Remove(new CharacterId(0, 0));
    }
}
