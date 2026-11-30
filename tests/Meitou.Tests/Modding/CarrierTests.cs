using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Carriers;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Tests.Simulation;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Modding;

/// <summary>
/// The engine's carrier hooks for code mods (docs/modding.md "Carriers", "Order takers", "Snapshot extras"): nothing in the engine uses them, so
/// these stand in for a mod.
/// </summary>
public class CarrierTests
{
    /// <summary>
    /// The owner value of the tests' mod.
    /// </summary>
    static readonly uint Owner = CarrierId.OwnerOf("test-carriers");

    /// <summary>
    /// A flat world with movement and <paramref name="extra"/>.
    /// </summary>
    static SimWorld Flat(bool snapshots = false, params ITickSystem[] extra)
    {
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var movement = new MovementSystem(new PathService(walk, synchronous: true));
        return new SimWorld(new WorldSettings { Threads = 1, PublishSnapshots = snapshots }, walk, [movement, .. extra]);
    }

    /// <summary>
    /// A character in a squad of its own at <paramref name="at"/>.
    /// </summary>
    static CharacterId Add(SimWorld w, Vector3 at)
    {
        var hot = new CharacterHot { Position = at, Health = 100, Task = (byte)CharacterTask.Idle, MaxSpeed = 80, WalkSpeed = 15, Mode = SpeedMode.Free };
        var squad = new Squad { Id = w.Squads.NextId(), TemplateId = "t" };
        w.Squads.Add(squad);

        var id = w.Characters.Spawn(hot, new CharacterCold { SquadId = squad.Id }, 0);
        squad.Members.Add(id);
        squad.Leader = id;
        return id;
    }

    /// <summary>
    /// Where the character stands.
    /// </summary>
    static Vector3 Where(SimWorld w, CharacterId id) => w.Characters.Previous[id.Slot].Position;

    /// <summary>
    /// A floor 100 square at height 10 of a carrier at <paramref name="at"/>.
    /// </summary>
    static CarrierFloor Floor(Vector3 at, bool closed, int number = 1, Quaternion? turn = null) =>
        new(new CarrierId(Owner, number), at, turn ?? Quaternion.Identity, 10, [new FloorArea(new(-50, -50), new(50, 50))]) { Closed = closed };

    #region Ids

    [Fact]
    public void Two_mods_carriers_of_the_same_number_have_different_ids()
    {
        var mine = CarrierId.Of("mod-a", 1);
        var theirs = CarrierId.Of("mod-b", 1);

        Assert.NotEqual(mine, theirs);
        Assert.False(mine.IsNone);
        Assert.Equal(mine, CarrierId.Of("mod-a", 1));
        Assert.True(CarrierId.None.IsNone);
    }

    #endregion

    #region Spaces

    [Fact]
    public void A_closed_floor_holds_the_ground_points_under_it_at_any_height()
    {
        var spaces = new CarrierSpaces();
        spaces.SetFloors(Owner, [Floor(new(1000, 500, 0), closed: true)]);

        Assert.True(spaces.ClosedAt(new(1040, 40)));
        Assert.False(spaces.ClosedAt(new(1060, 0)));
        Assert.Null(spaces.OpenAt(new(1000, 510, 0)));
    }

    [Fact]
    public void An_open_floor_is_ground_within_reach_of_its_height_and_closes_nothing()
    {
        var spaces = new CarrierSpaces();
        spaces.SetFloors(Owner, [Floor(new(1000, 500, 0), closed: false)]);

        Assert.False(spaces.ClosedAt(new(1000, 0)));
        Assert.NotNull(spaces.OpenAt(new(1000, 512, 0)));
        Assert.Null(spaces.OpenAt(new(1000, 540, 0)));
        Assert.True(spaces.Over(new(1000, 525, 0)));
        Assert.False(spaces.Over(new(1000, 560, 0)));
    }

    [Fact]
    public void A_floor_turns_with_its_carrier()
    {
        // A floor 200 long and 20 wide, turned a quarter about up: its length lies along x.
        var long_ = new CarrierFloor(new CarrierId(Owner, 1), Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2), 0,
            [new FloorArea(new(-10, -100), new(10, 100))]);

        Assert.True(long_.Holds(new(90, 0, 0), 1));
        Assert.False(long_.Holds(new(0, 0, 90), 1));
    }

    [Fact]
    public void A_mod_publishing_again_replaces_its_own_floors_only()
    {
        var spaces = new CarrierSpaces();
        uint other = CarrierId.OwnerOf("another-mod");
        spaces.SetFloors(Owner, [Floor(new(0, 0, 0), closed: true)]);
        spaces.SetFloors(other, [Floor(new(5000, 0, 0), closed: true)]);
        spaces.SetFloors(Owner, []);

        Assert.False(spaces.ClosedAt(new(0, 0)));
        Assert.True(spaces.ClosedAt(new(5000, 0)));
        Assert.Single(spaces.Floors);
    }

    [Fact]
    public void A_lane_sends_those_ahead_of_the_body_out_to_their_own_side()
    {
        var spaces = new CarrierSpaces();
        // A body 40 wide and 60 long at the origin going along +z, its lane 200 ahead.
        spaces.SetLanes(Owner, [new CarrierLane(Vector3.Zero, Quaternion.Identity, new(20, 10, 30), 1, 200)]);

        Assert.Equal(new Vector2(-1, 0), spaces.Away(new(-5, 0, 100), 2));
        Assert.Equal(new Vector2(1, 0), spaces.Away(new(5, 0, 100), 2));
        Assert.Null(spaces.Away(new(5, 0, -100), 2));    // behind it
        Assert.Null(spaces.Away(new(5, 0, 300), 2));     // past the lane's reach
        Assert.Null(spaces.Away(new(60, 0, 100), 2));    // beside it
        Assert.Null(spaces.Away(new(5, 100, 100), 2));   // on a roof over it
    }

    #endregion

    #region Characters

    [Fact]
    public void A_held_character_takes_no_step_until_it_is_let_go()
    {
        using var w = Flat();
        var id = Add(w, new(0, 300, 0));
        w.Characters.Cold(id.Slot)!.ModHold = new CharacterHold(new CarrierId(Owner, 1));
        w.Commands.Enqueue(new MoveOrder([id], new Vector3(400, 0, 0)) { Tick = 0 });
        w.RunTicks(60);

        Assert.Equal(new Vector3(0, 300, 0), Where(w, id));

        w.Characters.Cold(id.Slot)!.ModHold = null;
        w.Commands.Enqueue(new MoveOrder([id], new Vector3(400, 0, 0)) { Tick = w.Tick });
        w.RunTicks(60);

        Assert.True(Where(w, id).X > 20);
    }

    [Fact]
    public void A_walk_to_a_closed_floor_fails_and_one_to_an_open_floor_goes()
    {
        using var w = Flat();
        var id = Add(w, new(0, 300, 0));
        w.CarrierSpaces.SetFloors(Owner, [Floor(new(400, 300, 0), closed: true)]);
        w.Commands.Enqueue(new MoveOrder([id], new Vector3(400, 0, 0)) { Tick = 0 });
        w.RunTicks(90);

        Assert.Equal(0, Where(w, id).X);

        w.CarrierSpaces.SetFloors(Owner, [Floor(new(400, 300, 0), closed: false)]);
        w.Commands.Enqueue(new MoveOrder([id], new Vector3(400, 0, 0)) { Tick = w.Tick });
        w.RunTicks(90);

        Assert.True(Where(w, id).X > 20);
    }

    [Fact]
    public void A_character_standing_in_a_lane_steps_out_sideways()
    {
        using var w = Flat();
        var id = Add(w, new(5, 300, 0));
        w.CarrierSpaces.SetLanes(Owner, [new CarrierLane(new(0, 300, -100), Quaternion.Identity, new(20, 10, 30), 1, 200)]);
        w.RunTicks(30);
        var moved = Where(w, id);

        Assert.True(moved.X > 15, $"stepped to x {moved.X}");
        Assert.InRange(moved.Z, -1, 1);
    }

    [Fact]
    public void A_mods_state_of_a_character_is_kept_by_its_type()
    {
        var cold = new CharacterCold();

        Assert.Null(cold.Mod<Note>());

        var note = new Note("a");
        cold.SetMod(note);
        cold.SetMod(new Other());

        Assert.Same(note, cold.Mod<Note>());

        cold.SetMod<Note>(null);

        Assert.Null(cold.Mod<Note>());
        Assert.NotNull(cold.Mod<Other>());
    }

    /// <summary>
    /// A mod's state of a character.
    /// </summary>
    sealed record Note(string Text);

    /// <summary>
    /// Another mod's state.
    /// </summary>
    sealed class Other;

    #endregion

    #region Systems

    /// <summary>
    /// A mod's system that takes every move order and publishes a view of its own.
    /// </summary>
    sealed class Taker : IOrderTaker, ISnapshotSource
    {
        /// <summary>
        /// The move orders taken.
        /// </summary>
        public int Taken { get; private set; }

        /// <summary>
        /// The other commands left to the engine.
        /// </summary>
        public int Left { get; private set; }

        public IReadOnlyList<SimCommand> Take(SimWorld world, IReadOnlyList<SimCommand> commands)
        {
            var kept = commands.Where(c => c is not MoveOrder).ToList();
            Taken += commands.Count - kept.Count;
            Left += kept.Count;
            return kept;
        }

        public object? Publish(SimWorld world) => new View(world.Tick);
    }

    /// <summary>
    /// The taker's snapshot view.
    /// </summary>
    sealed record View(long Tick);

    [Fact]
    public void An_order_taker_gets_the_orders_before_the_engine_and_keeps_what_it_takes()
    {
        var taker = new Taker();
        using var w = Flat(extra: taker);
        var id = Add(w, new(0, 300, 0));
        w.Commands.Enqueue(new MoveOrder([id], new Vector3(400, 0, 0)) { Tick = 0 });
        w.Commands.Enqueue(new StopCommand([id]) { Tick = 0 });
        w.RunTicks(60);

        Assert.Equal(1, taker.Taken);
        Assert.Equal(1, taker.Left);
        Assert.Equal(new Vector3(0, 300, 0), Where(w, id));
    }

    [Fact]
    public void A_snapshot_source_publishes_its_view_with_each_snapshot()
    {
        using var w = Flat(snapshots: true, extra: new Taker());
        Add(w, new(0, 300, 0));
        w.CarrierSpaces.SetFloors(Owner, [Floor(new(400, 300, 0), closed: false)]);
        w.RunTicks(3);

        Assert.NotNull(w.Snapshot.Extra<View>());
        Assert.Null(w.Snapshot.Extra<Note>());
        Assert.Single(w.Snapshot.CarrierFloors);
    }

    #endregion
}
