using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// Commands of a seat (<see cref="SimCommand.Seat"/>, docs/simulation.md "Players"): a seat selects and orders only its own faction's characters,
/// and an order naming nobody orders the giving seat's selection.
/// </summary>
public class SeatCommandTests
{
    /// <summary>
    /// A started game (no town in reach) whose squad's last two members are moved to a second human faction played by seat 1; the first two stay
    /// the player's.
    /// </summary>
    sealed record Game(SimWorld World, IReadOnlyList<CharacterId> Members, PlayerSeat Second) : IDisposable
    {
        /// <summary>
        /// Ends the world.
        /// </summary>
        public void Dispose() => World.Dispose();

        /// <summary>
        /// Where the character stands.
        /// </summary>
        public Vector3 Where(CharacterId id) => World.Characters.Previous[id.Slot].Position;
    }

    /// <summary>
    /// The game of <see cref="Game"/>, one tick run.
    /// </summary>
    static Game Start()
    {
        var db = SyntheticTown.Database();
        var data = SyntheticTown.Data(db);
        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        var systems = SyntheticTown.Standard(data, walk, StandardParts.Population | StandardParts.Player | StandardParts.Movement,
            new PopulationSettings { CheckEveryTicks = 1, UnloadGraceSeconds = 5 });
        var world = new SimWorld(new WorldSettings { Seed = 4, Threads = 1, PublishSnapshots = false }, walk, systems.Systems);
        var squad = systems.Population!.StartPlayer(world, NewGameStart.From(db.Find("40-t")!));
        world.Commands.Enqueue(new FocusCommand(new Vector3(-90000, 0, -90000)) { Tick = 0 });
        world.RunTicks(1);

        var members = squad.Members.ToList();
        Assert.True(members.Count >= 4);
        int other = (world.Player.Faction + 1) % data.Factions.Count;
        foreach (var id in members.Skip(2))
        {
            world.Characters.Cold(id.Slot)!.Faction = other;
        }
        var second = world.Players.AddSeat(world.Players.AddFaction(other));
        return new Game(world, members, second);
    }

    /// <summary>
    /// How far the character has walked from <paramref name="from"/>.
    /// </summary>
    static float Walked(Game g, CharacterId id, Vector3 from) => Vector3.Distance(g.Where(id), from);

    /// <summary>
    /// Seat 1 selecting one of the player's characters and one of its own gets only its own, into its own selection; the player's stays.
    /// </summary>
    [Fact]
    public void A_seat_selects_only_its_factions_characters_into_its_own_selection()
    {
        using var g = Start();
        var m = g.Members;
        var before = g.World.Player.Selection.ToList();

        g.World.Commands.Enqueue(new SelectCommand([m[0], m[2]]) { Tick = g.World.Tick, Seat = 1 });
        g.World.RunTicks(1);

        Assert.Equal([m[2]], g.Second.Selection);
        Assert.Equal(before, g.World.Player.Selection);
    }

    /// <summary>
    /// A move of seat 1 naming a character of each faction moves only its own; one naming nobody moves its selection, not the player's.
    /// </summary>
    [Fact]
    public void A_seats_order_moves_only_its_factions_characters()
    {
        using var g = Start();
        var m = g.Members;
        var w = g.World;
        var start = m.Select(g.Where).ToList();
        var far = start[0] + new Vector3(300, 0, 0);

        w.Commands.Enqueue(new SelectCommand([m[0]]) { Tick = w.Tick });
        w.Commands.Enqueue(new MoveOrder([m[1], m[2]], far) { Tick = w.Tick, Seat = 1 });
        w.Commands.Enqueue(new SelectCommand([m[3]]) { Tick = w.Tick, Seat = 1 });
        w.Commands.Enqueue(new MoveOrder([], far) { Tick = w.Tick + 1, Seat = 1 });
        w.RunTicks(80);

        Assert.True(Walked(g, m[0], start[0]) < 1, "the player's selection was ordered by seat 1");
        Assert.True(Walked(g, m[1], start[1]) < 1, "the player's character was ordered by seat 1");
        Assert.True(Walked(g, m[2], start[2]) > 5, "seat 1's named character did not walk");
        Assert.True(Walked(g, m[3], start[3]) > 5, "seat 1's selection did not walk");
    }
}
