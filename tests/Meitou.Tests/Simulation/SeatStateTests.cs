using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// What one seat holds stays its own (docs/simulation.md "Players"): a second seat's held item and inspected character, kept apart from the
/// player's, and a seat reaching only into its own faction's windows.
/// </summary>
public class SeatStateTests
{
    /// <summary>
    /// A started game (no town in reach) whose squad's last two members found a clan played by seat 1, each member with a
    /// ration in its inventory; the first two stay the player's.
    /// </summary>
    sealed record Game(SimWorld World, IReadOnlyList<CharacterId> Members, PlayerSeat Second) : IDisposable
    {
        /// <summary>
        /// Ends the world.
        /// </summary>
        public void Dispose() => World.Dispose();

        /// <summary>
        /// The character's cold state.
        /// </summary>
        public CharacterCold Cold(CharacterId id) => World.Characters.Cold(id.Slot)!;

        /// <summary>
        /// Gives <paramref name="command"/> now and runs a tick.
        /// </summary>
        public void Say(SimCommand command)
        {
            World.Commands.Enqueue(command);
            World.RunTicks(1);
        }

        /// <summary>
        /// Seat <paramref name="seat"/>'s lift of the character's ration out of its own window.
        /// </summary>
        public LiftItem LiftRation(CharacterId who, CharacterId actor, int seat)
        {
            var grid = Cold(who).Inventory!;
            var item = grid.All().First(i => i.Record == "ration");
            var token = new InventoryItemToken(grid.All().ToList().IndexOf(item), item.Record, item.Section, item.X, item.Y, item.Quantity,
                item.Quality);
            return new LiftItem(actor, ItemOwner.Of(who), token, 1) { Tick = World.Tick, Seat = seat };
        }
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
        foreach (var id in members)
        {
            var inventory = world.Characters.Cold(id.Slot)!.Inventory;
            Assert.NotNull(inventory);
            Assert.True(inventory.Add(new ItemInstance { Record = "ration", Name = "ration", Width = 1, Height = 1, Quantity = 1, StackLimit = 1 }));
        }

        world.Players.Mode = PlayerMode.FreeClans;

        world.Commands.Enqueue(new FoundClanCommand("seat-clan", "Seat Clan", [.. members.Skip(2)]) { Tick = world.Tick });
        world.RunTicks(1);
        var second = world.Players.AddSeat(world.Players.Factions[1]);
        return new Game(world, members, second);
    }

    /// <summary>
    /// Seat 1 lifting out of one of the player's characters' windows gets nothing; out of its own character's it holds the item, and the player's
    /// mouse stays empty.
    /// </summary>
    [Fact]
    public void A_seat_holds_its_own_item_and_reaches_only_its_factions_windows()
    {
        using var g = Start();
        var m = g.Members;

        g.Say(g.LiftRation(m[0], m[2], seat: 1));
        Assert.Null(g.Second.Held);

        g.Say(g.LiftRation(m[2], m[2], seat: 1));
        Assert.Equal("ration", g.Second.Held?.Item.Record);
        Assert.Null(g.World.Player.Held);
    }

    /// <summary>
    /// Seat 1 inspecting a character sets its own inspected character, not the player's.
    /// </summary>
    [Fact]
    public void A_seat_inspects_for_itself()
    {
        using var g = Start();
        var stranger = g.Members[0];

        g.Say(new InspectCommand(stranger) { Tick = g.World.Tick, Seat = 1 });

        Assert.Equal(stranger, g.Second.Inspected);
        Assert.True(g.World.Player.Inspected.IsNone);
    }
}
