using Meitou.Simulation.Player;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// Logs to the server's event log when a player joins or leaves (<b>engine</b>, multiplayer; docs/replication.md "Host and join"), and holds the
/// localised join/leave strings shown in clients' chats from the seat list (<c>SeatPresence</c>). Does not post a top-center HUD notice banner,
/// since join/leave lines are already shown in chat.
/// </summary>
public static class SeatAnnouncer
{
    /// <summary>
    /// What chat shows when <paramref name="name"/> joins.
    /// </summary>
    public static string JoinedText(string name) => Loc.Tr("{1} joined the game.", name);

    /// <summary>
    /// What chat shows when <paramref name="name"/> leaves.
    /// </summary>
    public static string LeftText(string name) => Loc.Tr("{1} left the game.", name);

    /// <summary>
    /// The player of <paramref name="seat"/> joined: a new player, or one back after leaving.
    /// </summary>
    internal static void Joined(World world, PlayerSeat seat) =>
        world.Events.Line(world, "players", $"{seat.Name} joined (seat {seat.Id}, {Who(seat)})");

    /// <summary>
    /// The player of <paramref name="seat"/> left: its connection closed, stalled, went quiet or was kicked.
    /// </summary>
    internal static void Left(World world, PlayerSeat seat) =>
        world.Events.Line(world, "players", $"{seat.Name} left (seat {seat.Id}, {Who(seat)})");

    /// <summary>
    /// The short form of the seat's identity for the server's log.
    /// </summary>
    static string Who(PlayerSeat seat) => seat.PlayerId is { } id ? Protocol.JoinProof.Short(id) : "no identity";
}
