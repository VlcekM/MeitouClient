using Meitou.Simulation;
using Meitou.Simulation.Replication;
using Meitou.Tests.Simulation;

namespace Meitou.Tests.Replication;

/// <summary>
/// The server's wait between two restarts of one player's clan (<see cref="CommandGate"/>).
/// </summary>
public class RestartLimitTests
{
    /// <summary>
    /// A second restart at once is refused, from another seat of the same player too, and that player alone is told; another player's is taken.
    /// </summary>
    [Fact]
    public void A_player_restarts_once_and_others_are_not_held_up()
    {
        using var world = SyntheticTown.World(3, 1);
        var gate = new CommandGate(new CommandWire());
        var clan = world.Players.AddFaction(5);
        var otherClan = world.Players.AddFaction(6);
        int seat = world.Players.AddSeat(clan, "player-a").Id;
        int again = world.Players.AddSeat(clan, "player-a").Id;
        int other = world.Players.AddSeat(otherClan, "player-b").Id;

        CommandVerdict Restart(int from, int faction) =>
            gate.Admit(world, new RestartClanCommand(faction, "") { Tick = world.Tick, Seat = from }, out _);

        Assert.Equal(CommandVerdict.Accepted, Restart(seat, 5));
        Assert.Empty(world.TakeMessages(clan));

        Assert.Equal(CommandVerdict.Refused, Restart(seat, 5));
        Assert.Single(world.TakeMessages(clan));
        Assert.Empty(world.TakeMessages(otherClan));

        Assert.Equal(CommandVerdict.Refused, Restart(again, 5));
        Assert.Equal(CommandVerdict.Accepted, Restart(other, 6));
    }
}
