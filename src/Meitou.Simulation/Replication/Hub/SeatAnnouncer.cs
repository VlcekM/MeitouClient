using Meitou.Simulation.Player;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// Tells every player when a player joins the server or leaves it (<b>engine</b>, multiplayer; docs/replication.md "Host and join"): a message to
/// every human faction, which their message logs show, and a line in the server's log. On the tick thread, between ticks; a paused server's send
/// sweeps the messages up too.
/// </summary>
static class SeatAnnouncer
{
    /// <summary>
    /// The player of <paramref name="seat"/> joined: a new player, or one back after leaving.
    /// </summary>
    public static void Joined(World world, PlayerSeat seat)
    {
        world.PostAll(Loc.Tr("{1} joined the game.", seat.Name));
        world.Events.Line(world, "players", $"{seat.Name} joined (seat {seat.Id}, {Who(seat)})");
    }

    /// <summary>
    /// The player of <paramref name="seat"/> left: its connection closed, stalled, went quiet or was kicked.
    /// </summary>
    public static void Left(World world, PlayerSeat seat)
    {
        world.PostAll(Loc.Tr("{1} left the game.", seat.Name));
        world.Events.Line(world, "players", $"{seat.Name} left (seat {seat.Id}, {Who(seat)})");
    }

    /// <summary>
    /// The short form of the seat's identity for the server's log.
    /// </summary>
    static string Who(PlayerSeat seat) => seat.PlayerId is { } id ? Protocol.JoinProof.Short(id) : "no identity";
}
