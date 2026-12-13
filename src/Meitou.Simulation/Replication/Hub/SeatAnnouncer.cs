using Meitou.Simulation.Player;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// Tells every player when a player joins the server or leaves it (<b>engine</b>, multiplayer; docs/replication.md "Host and join"): a message to
/// every human faction, which their message logs show, and a line in the server's log. On the tick thread, between ticks; a paused server's send
/// sweeps the messages up too. The clients' chats tell the same from the seat list (<c>SeatPresence</c>), in the same words.
/// </summary>
public static class SeatAnnouncer
{
    /// <summary>
    /// What every player is told when <paramref name="name"/> joins.
    /// </summary>
    public static string JoinedText(string name) => Loc.Tr("{1} joined the game.", name);

    /// <summary>
    /// What every player is told when <paramref name="name"/> leaves.
    /// </summary>
    public static string LeftText(string name) => Loc.Tr("{1} left the game.", name);

    /// <summary>
    /// The player of <paramref name="seat"/> joined: a new player, or one back after leaving.
    /// </summary>
    internal static void Joined(World world, PlayerSeat seat)
    {
        world.PostAll(JoinedText(seat.Name));
        world.Events.Line(world, "players", $"{seat.Name} joined (seat {seat.Id}, {Who(seat)})");
    }

    /// <summary>
    /// The player of <paramref name="seat"/> left: its connection closed, stalled, went quiet or was kicked.
    /// </summary>
    internal static void Left(World world, PlayerSeat seat)
    {
        world.PostAll(LeftText(seat.Name));
        world.Events.Line(world, "players", $"{seat.Name} left (seat {seat.Id}, {Who(seat)})");
    }

    /// <summary>
    /// The short form of the seat's identity for the server's log.
    /// </summary>
    static string Who(PlayerSeat seat) => seat.PlayerId is { } id ? Protocol.JoinProof.Short(id) : "no identity";
}
