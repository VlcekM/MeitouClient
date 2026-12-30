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
    /// Last-seen signing key id for each proven non-host identity this run, so offline grants still know a Steam player's signing key.
    /// </summary>
    readonly Dictionary<string, string> _knownKeys = new(StringComparer.Ordinal);

    /// <summary>
    /// Logins with remembered admin grants in <see cref="HubSettings.Store"/> (loaded lazily once).
    /// </summary>
    HashSet<string>? _remembered;

    /// <summary>
    /// Whether this server remembers admin logins in its database for future reconnects and restarts.
    /// </summary>
    bool CanRemember => settings.RememberAdmins && settings.Store is not null && !string.IsNullOrEmpty(settings.AdminPassword);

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
        if (!client.IsHost && client.KeyId.Length > 0) _knownKeys[identity] = client.KeyId;
        if (!CanRemember || client.IsHost) return;

        try
        {
            var saved = settings.Store!.Admin(identity, client.KeyId);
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
    /// Whether <paramref name="login"/> currently has a remembered admin grant in the server store.
    /// </summary>
    public bool IsRemembered(string login) => login.Length > 0 && Remembered().Contains(login);

    /// <summary>
    /// Grants admin access to <paramref name="playerId"/> without requiring the admin password. Connected clients receive access immediately; on
    /// dedicated servers with an admin password, the grant is remembered across reconnects and restarts.
    /// </summary>
    public HostResult Grant(World world, IReadOnlyList<HubClient> clients, ModerationActor actor, string playerId)
    {
        if (!JoinProof.IsIdentity(playerId)) return HostResult.BadText;

        var connected = clients.Where(c => c.PlayerId == playerId).ToList();
        bool isHost = connected.Any(c => c.IsHost);
        string? keyId = connected.Select(c => c.KeyId).FirstOrDefault(k => k.Length > 0)
            ?? (_knownKeys.TryGetValue(playerId, out string? seen) ? seen : null)
            ?? (playerId.StartsWith("key_", StringComparison.Ordinal) ? playerId : null);

        bool persist = CanRemember && !isHost && keyId is not null;
        if (connected.Count == 0 && !persist) return HostResult.NoSuchPlayer;

        if (persist)
        {
            try
            {
                settings.Store!.SetAdmin(playerId, keyId!, granted: true, blue: null);
                Remembered().Add(playerId);
            }
            catch (IOException)
            {
                Console.Error.WriteLine("hub       could not save admin grant");
                return HostResult.Failed;
            }
        }

        foreach (var client in connected)
        {
            if (client.IsAdmin) continue;

            client.IsAdmin = true;
            replies.AdminGrant(client, AdminAnswer.Granted);
            RefreshRole(client, clients);
        }

        Console.WriteLine($"hub       {actor.Name} granted admin to {HubModeration.NameOf(world, clients, playerId)} ({JoinProof.Short(playerId)})");
        return HostResult.Ok;
    }

    /// <summary>
    /// Revokes admin access from <paramref name="playerId"/>, clearing remembered grants first so a failed write never confirms an uncommitted revoke.
    /// </summary>
    public HostResult Revoke(World world, IReadOnlyList<HubClient> clients, ModerationActor actor, string playerId)
    {
        var connected = clients.Where(c => c.PlayerId == playerId && c.IsAdmin && !c.IsHost).ToList();
        bool remembered = IsRemembered(playerId);
        if (connected.Count == 0 && !remembered) return HostResult.NoSuchPlayer;

        if (settings.RememberAdmins && settings.Store is not null)
        {
            try
            {
                settings.Store.RevokeAdmin(playerId);
            }
            catch (IOException)
            {
                Console.Error.WriteLine("hub       could not revoke admin grant");
                return HostResult.Failed;
            }
        }

        _remembered?.Remove(playerId);
        foreach (var client in connected) DropAdmin(world, client, clients);

        Console.WriteLine($"hub       {actor.Name} revoked admin from {HubModeration.NameOf(world, clients, playerId)} ({JoinProof.Short(playerId)})");
        return HostResult.Ok;
    }

    /// <summary>
    /// Loads the remembered admin logins once from the server store.
    /// </summary>
    HashSet<string> Remembered()
    {
        if (_remembered is not null) return _remembered;

        _remembered = new(StringComparer.Ordinal);
        if (!CanRemember) return _remembered;

        try
        {
            _remembered = settings.Store!.AdminLogins();
        }
        catch (IOException)
        {
            Console.Error.WriteLine("hub       could not read remembered admin logins");
        }

        return _remembered;
    }

    /// <summary>
    /// Re-reads the remembered admin logins after revoking a single signing key, since the login may hold another granted key.
    /// </summary>
    void RefreshRemembered()
    {
        if (!CanRemember) return;

        try
        {
            _remembered = settings.Store!.AdminLogins();
        }
        catch (IOException)
        {
            Console.Error.WriteLine("hub       could not read remembered admin logins");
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
            if (granted == true && CanRemember) Remembered().Add(client.PlayerId);
            else if (granted == false) RefreshRemembered();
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
        if (!client.IsAdmin || client.IsHost)
        {
            replies.AdminGrant(client, AdminAnswer.LoggedOut);
            return;
        }

        if (!Save(client, granted: false)) return;

        Console.WriteLine($"hub       admin logout by {client.LogName}");
        DropAdmin(world, client, clients);
    }

    /// <summary>
    /// Drops admin state and admin-only seat flags from <paramref name="client"/>, notifies it, and refreshes role-scoped views.
    /// </summary>
    void DropAdmin(World world, HubClient client, IReadOnlyList<HubClient> clients)
    {
        client.IsAdmin = false;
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

        replies.AdminGrant(client, AdminAnswer.LoggedOut);
        RefreshRole(client, clients);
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
