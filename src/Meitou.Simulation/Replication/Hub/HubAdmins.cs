using System.Diagnostics;
using System.Globalization;
using System.Net;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// The admin login (docs/replication.md "Host and join"), on the tick thread: a connection whose password equals the server's admin password becomes an
/// admin's (<see cref="HubClient.IsAdmin"/>), which may send the debug commands. Wrong passwords are counted by the connection's address, not by the
/// connection or the player id (both of which a client picks again freely): <see cref="MaxFailures"/> of them lock the address out for
/// <see cref="LockFor"/>.
/// </summary>
sealed class HubAdmins(HubSettings settings, HubReplies replies)
{
    /// <summary>
    /// How many wrong passwords from one address lock it out.
    /// </summary>
    const int MaxFailures = 5;

    /// <summary>
    /// How long a locked-out address is refused.
    /// </summary>
    static readonly TimeSpan LockFor = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How many addresses with wrong passwords are kept before the ones no longer locked out are forgotten.
    /// </summary>
    const int PruneAbove = 1024;

    /// <summary>
    /// The wrong passwords so far by address, and the clock until which the address is locked out (0: not locked).
    /// </summary>
    readonly Dictionary<string, (int Failures, long LockedUntil)> _failures = [];

    /// <summary>
    /// Custom chat channels notified on admin login and logout so channel visibility updates immediately.
    /// </summary>
    public HubChatChannels? ChatChannels { get; set; }

    /// <summary>
    /// A login: the connection becomes an admin's when <paramref name="proof"/> proves the server's password for its challenge
    /// <paramref name="nonce"/>; the client is told how it ended. The server's log says who logged in or gave a wrong password; the refusals without
    /// a check (no password set, locked out) are not logged, so a client repeating them cannot flood it.
    /// </summary>
    public void Authenticate(HubClient client, byte[] nonce, byte[] proof, IReadOnlyList<HubClient> clients)
    {
        var answer = Check(client, nonce, proof);
        if (answer == AdminAnswer.Granted) client.IsAdmin = true;

        if (answer is AdminAnswer.Granted or AdminAnswer.Wrong) Console.WriteLine($"hub       admin login by {client.LogName}: {answer}");
        replies.AdminGrant(client, answer);
        if (answer == AdminAnswer.Granted) ChatChannels?.SendRoster(client, clients);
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
        if (changed) ChatChannels?.SendRoster(client, clients);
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
    /// Whether <paramref name="proof"/> proves the password for the challenge <paramref name="nonce"/>, counting a wrong one against the client's
    /// address.
    /// </summary>
    AdminAnswer Check(HubClient client, byte[] nonce, byte[] proof)
    {
        if (settings.AdminPassword is not { Length: > 0 } expected) return AdminAnswer.NoPassword;

        string address = AddressOf(client.Connection.Remote);
        if (IsLockedOut(address)) return AdminAnswer.LockedOut;

        if (JoinProof.Proves(expected, host: false, nonce, proof))
        {
            _failures.Remove(address);
            return AdminAnswer.Granted;
        }

        CountFailure(address);
        return AdminAnswer.Wrong;
    }

    /// <summary>
    /// Whether <paramref name="address"/> is locked out now; a lock that ran out is forgotten with its count.
    /// </summary>
    bool IsLockedOut(string address)
    {
        if (!_failures.TryGetValue(address, out var entry) || entry.LockedUntil == 0) return false;
        if (Stopwatch.GetTimestamp() < entry.LockedUntil) return true;

        _failures.Remove(address);
        return false;
    }

    /// <summary>
    /// Counts a wrong password from <paramref name="address"/>, locking it out at the <see cref="MaxFailures"/>th.
    /// </summary>
    void CountFailure(string address)
    {
        if (_failures.Count > PruneAbove) Prune();

        int failures = (_failures.TryGetValue(address, out var entry) ? entry.Failures : 0) + 1;
        long lockedUntil = failures >= MaxFailures ? Stopwatch.GetTimestamp() + (long)(LockFor.TotalSeconds * Stopwatch.Frequency) : 0;
        _failures[address] = (failures, lockedUntil);
    }

    /// <summary>
    /// Forgets the addresses that are not locked out now.
    /// </summary>
    void Prune()
    {
        long now = Stopwatch.GetTimestamp();
        foreach (var (address, entry) in _failures.ToList())
        {
            if (entry.LockedUntil <= now) _failures.Remove(address);
        }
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
