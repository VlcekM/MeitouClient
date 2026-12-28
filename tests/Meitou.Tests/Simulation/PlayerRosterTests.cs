using Meitou.Simulation;
using Meitou.Simulation.Player;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Simulation;

/// <summary>
/// The human players' seats and factions (docs/simulation.md "Players"): <see cref="PlayerRoster"/> and <see cref="World.Player"/> as its seat 0.
/// </summary>
public class PlayerRosterTests
{
    /// <summary>
    /// A world of three characters with no tick run.
    /// </summary>
    static SimWorld Empty() => SyntheticTown.World(3, 1);

    /// <summary>
    /// A world whose single player has a faction, money, a squad, a rename, a home and a selection.
    /// </summary>
    static SimWorld SinglePlayer()
    {
        var world = Empty();
        var player = world.Player;
        player.Faction = 2;
        player.Money = 777;
        player.Squad = 3;
        player.FactionName = "Wanderers";
        player.Home = "home-1";
        player.SquadAi = SquadAi.Defaults ^ (SquadAi)1;
        player.Selection.Add(world.Characters.IdOf(0));
        player.Selection.Add(world.Characters.IdOf(1));
        return world;
    }

    /// <summary>
    /// The state hash's player part.
    /// </summary>
    static ulong PlayerPart(SimWorld world) => world.StatePartHash(SimWorld.StatePartNames.ToList().IndexOf("player"));

    /// <summary>
    /// <see cref="World.Player"/> reads and writes seat 0 and its faction: the same selection list, the same money.
    /// </summary>
    [Fact]
    public void The_player_is_seat_zero_and_the_faction_it_plays()
    {
        var world = SinglePlayer();

        var seat = Assert.Single(world.Players.Seats);
        var faction = Assert.Single(world.Players.Factions);
        Assert.Same(world.Player.Seat, seat);
        Assert.Same(faction, seat.Faction);
        Assert.Same(world.Player.Selection, seat.Selection);
        Assert.Equal(777, faction.Money);
        Assert.Equal(2, faction.Index);
    }

    /// <summary>
    /// A second human faction and its seat keep their own money and selection, apart from the player's, and both are in the state hash.
    /// </summary>
    [Fact]
    public void A_second_faction_and_seat_keep_their_own_state_and_are_hashed()
    {
        var world = SinglePlayer();
        ulong alone = PlayerPart(world);

        var second = world.Players.AddFaction(5);
        var seat = world.Players.AddSeat(second);
        ulong joined = PlayerPart(world);
        second.Money = 50;
        ulong paid = PlayerPart(world);
        seat.Selection.Add(world.Characters.IdOf(2));

        Assert.Equal(1, seat.Id);
        Assert.Same(seat, world.Players.Seat(1));
        Assert.Same(second, world.Players.Of(5));
        Assert.Equal(777, world.Player.Money);
        Assert.Equal(2, world.Player.Selection.Count);
        Assert.NotEqual(alone, joined);
        Assert.NotEqual(joined, paid);
        Assert.NotEqual(paid, PlayerPart(world));
    }
}
