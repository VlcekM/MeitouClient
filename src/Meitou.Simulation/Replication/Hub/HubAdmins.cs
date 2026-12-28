using System.Globalization;
using System.Net;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// The admin login (docs/replication.md "Host and join"), on the tick thread: a connection whose password equals the server's admin password becomes an
/// admin's (<see cref="HubClient.IsAdmin"/>), which may send the debug commands. Wrong passwords are counted by the connection's address, not by the
/// connection or the player id (both of which a client picks again freely): too many lock the address out
/// (<see cref="LoginLockout"/>).
/// </summary>
sealed class HubAdmins(HubSettings settings, HubReplies replies)
{
    /// <summary>
    /// The wrong passwords so far, by address.
    /// </summary>
    readonly LoginLockout _lockout = new();

    /// <summary>
    /// Custom chat channels notified on admin login and logout so channel visibility updates immediately.
    /// </summary>
    public HubChatChannels? ChatChannels { get; set; }

    /// <summary>
    /// Refreshes the private inbox when the connection's privileges change.
    /// </summary>
    public HubTickets? Tickets { get; init; }

    /// <summary>
    /// The key proof, moderation and join password checks have all succeeded. Never transfer access by seat, name or address.
    /// </summary>
    public void Restore(HubClient client, string identity)
    {
        if (!settings.RememberAdmins || settings.Store is null || client.IsHost || string.IsNullOrEmpty(settings.AdminPassword)) return;

        try
        {
            var saved = settings.Store.Admin(identity, client.KeyId);
            client.BlueAdminName = saved.Blue;
            if (!saved.Granted) return;

            client.IsAdmin = true;
            Console.WriteLine($"hub       restored admin login for {JoinProof.Short(identity)} from {client.Connection.Remote}");
            replies.AdminGrant(client, AdminAnswer.Granted);
        }
        catch (IOException)
        {
            Console.Error.WriteLine("hub       could not read remembered admin login");
        }
    }

    /// <summary>
    /// A storage failure leaves the current session usable and never confirms an uncommitted logout.
    /// </summary>
    bool Save(HubClient client, bool? granted = null, bool? blue = null)
    {
        if (!settings.RememberAdmins || settings.Store is null || client.IsHost) return true;
        if (client.PlayerId is null || client.KeyId.Length == 0) return false;

        try
        {
            settings.Store.SetAdmin(client.PlayerId, client.KeyId, granted, blue);
            return true;
        }
        catch (IOException)
        {
            Console.Error.WriteLine("hub       could not save admin login or chat colour");
            return false;
        }
    }

    /// <summary>
    /// The server confirms the change so F10 always displays the effective colour.
    /// </summary>
    public void ToggleColour(HubClient client)
    {
        if (!client.IsAdmin) return;

        bool blue = !client.BlueAdminName;
        if (Save(client, blue: blue)) client.BlueAdminName = blue;
        replies.AdminColour(client);
    }

    /// <summary>
    /// A login: the connection becomes an admin's when <paramref name="proof"/> proves the server's password for its challenge
    /// <paramref name="nonce"/>; the client is told how it ended. The server's log says who logged in or gave a wrong password; the refusals without
    /// a check (no password set, locked out) are not logged, so a client repeating them cannot flood it.
    /// </summary>
    public void Authenticate(HubClient client, byte[] nonce, byte[] proof, IReadOnlyList<HubClient> clients)
    {
        var answer = _lockout.Check(client, settings.AdminPassword, host: false, nonce, proof);
        if (answer == AdminAnswer.Granted)
        {
            client.IsAdmin = true;
            Save(client, granted: true);
        }

        if (answer is AdminAnswer.Granted or AdminAnswer.Wrong) Console.WriteLine($"hub       admin login by {client.LogName}: {answer}");
        replies.AdminGrant(client, answer);
        if (answer == AdminAnswer.Granted) RefreshRole(client, clients);
    }

    /// <summary>
    /// A logout: the connection is no admin's any more (the host's stays one, as it owns the server) and is told so; the seat's clock request is
    /// withdrawn when only an admin could make it. The server's log says who logged out; a connection that was no admin's is answered alone.
    /// </summary>
    public void LogOut(World world, HubClient client, IReadOnlyList<HubClient> clients)
    {
        bool changed = false;
        if (client.IsAdmin && !client.IsHost)
        {
            if (!Save(client, granted: false)) return;

            Console.WriteLine($"hub       admin logout by {client.LogName}");
            client.IsAdmin = false;
            changed = true;
            if (client.Seat is { } seat)
            {
                DropAdminClock(world, seat);
                seat.HideName = false;
                if (seat.ControlNpcs)
                {
                    seat.ControlNpcs = false;
                    DebugCheats.PruneNpcSelection(world, seat);
                }
            }
        }

        replies.AdminGrant(client, AdminAnswer.LoggedOut);
        if (changed) RefreshRole(client, clients);
    }

    /// <summary>
    /// Updates both views scoped to the client's current role.
    /// </summary>
    void RefreshRole(HubClient client, IReadOnlyList<HubClient> clients)
    {
        ChatChannels?.SendRoster(client, clients);
        Tickets?.Refresh(client);
    }

    /// <summary>
    /// Withdraws <paramref name="seat"/>'s clock request when it is one only an admin makes (<c>CommandGate.StripNonAdmin</c>): a forced speed, or a
    /// pause on a clans server.
    /// </summary>
    static void DropAdminClock(World world, PlayerSeat seat)
    {
        if (seat.TimeRequest is not { } request) return;

        bool clansPause = request.Paused && world.Players.Mode == PlayerMode.FreeClans;
        if (request.Forced || clansPause) seat.TimeRequest = null;
    }

    /// <summary>
    /// The address part of a connection's remote end (<c>1.2.3.4:5000</c>, <c>[::1]:5000</c>): the IP address without the port, so a new connection
    /// from the same machine counts against the same address. A remote that is no IP address and port (a Steam peer's <c>steam:&lt;id&gt;</c>, a
    /// loopback link) is its own address.
    /// </summary>
    internal static string AddressOf(string remote)
    {
        int colon = remote.LastIndexOf(':');
        if (colon <= 0) return remote;

        string host = remote[..colon].Trim('[', ']');
        bool hasPort = ushort.TryParse(remote.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out _);
        return hasPort && IPAddress.TryParse(host, out _) ? host : remote;
    }
}
