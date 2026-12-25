using System.Globalization;
using System.Text;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// RCON's commands on who may join and who belongs to which clan (docs/dedicated-server.md "RCON"): the allowlist, the list of clans, and the host's
/// recovery actions (giving a faction, naming its owner), which a dedicated server without a host token has no other way to do. Always called on the
/// frame thread.
/// </summary>
/// <param name="runningHub">The server's hub; null while none runs.</param>
/// <param name="scope">The loaded world and its data; null while none is.</param>
sealed class RconMembers(Func<ReplicationHub?> runningHub, Func<(World World, PopulationData Data)?> scope)
{
    #region Dispatch

    /// <summary>
    /// Help lines for these commands, in display order.
    /// </summary>
    public static readonly (string Name, string Usage, string Summary)[] HelpEntries =
    [
        ("allowlist", "allowlist [--json]", "list the identities that may join (without an allowlist everyone may)"),
        ("allow", "allow <player|identity> [name...] [--start]",
            "add a player to the allowlist; --start makes the list when there is none: from then on only listed players join"),
        ("disallow", "disallow <player|identity>", "take a player off the allowlist: refused at their next join, not disconnected now"),
        ("clans", "clans [text] [--json]", "list player factions, or those whose id or name holds the text: money, characters, members, also offline"),
        ("givefaction", "givefaction <player|identity> <clan id|name|player>",
            "give a connected or seated player a faction no present player plays (a lost key's)"),
        ("recoverowner", "recoverowner <player|identity>", "make a connected player the owner of their faction; the old owner becomes a leader"),
    ];

    /// <summary>
    /// Runs <paramref name="cmd"/> when it is one of these: false for any other command.
    /// </summary>
    public bool TryRun(string cmd, List<string> args, out string reply)
    {
        reply = "";
        if (!Array.Exists(HelpEntries, e => e.Name == cmd)) return false;

        reply = runningHub() is { } hub ? Run(hub, cmd, args) : "error: server hub is not running";
        return true;
    }

    /// <summary>
    /// The command <paramref name="cmd"/> on the running server.
    /// </summary>
    string Run(ReplicationHub hub, string cmd, List<string> args)
    {
        switch (cmd)
        {
            case "allowlist":
                return Listed(hub.Allowlist, args);
            case "allow":
                return Allow(hub, args);
            case "disallow":
                return Disallow(hub, args);
        }

        if (scope() is not var (world, data)) return "error: no world is loaded";

        return cmd switch
        {
            "clans" => Clans(world, data, args),
            "givefaction" => GiveFaction(hub, world, data, args),
            _ => RecoverOwner(hub, world, data, args),
        };
    }

    #endregion

    #region Allowlist

    /// <summary>
    /// The <c>allowlist</c> command.
    /// </summary>
    static string Listed(HubAllowlist allowlist, List<string> args)
    {
        bool json = RconTargets.TakeFlag(args, "--json");
        if (args.Count > 0) return Usage("allowlist");
        if (allowlist.Entries() is not { } entries) return "error: the allowlist cannot be read";

        if (json) return ListedJson(allowlist.Exists, entries);
        if (!allowlist.Exists) return "no allowlist: everyone may join";
        if (entries.Count == 0) return "the allowlist is empty: nobody may join";

        return string.Join('\n', entries.Select(e => e.Name.Length > 0 ? $"{e.Identity}  {e.Name}" : e.Identity));
    }

    /// <summary>
    /// JSON representation of <see cref="Listed"/>.
    /// </summary>
    static string ListedJson(bool active, IReadOnlyList<(string Identity, string Name)> entries) =>
        RconCommands.WriteJson(w =>
        {
            w.WriteStartObject();
            w.WriteBoolean("active", active);
            w.WriteStartArray("players");
            foreach (var (identity, name) in entries)
            {
                w.WriteStartObject();
                w.WriteString("identity", identity);
                w.WriteString("name", name);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        });

    /// <summary>
    /// The <c>allow</c> command: a seated player by name, or any identity (a refused player is told theirs). Making the list shuts everyone else out,
    /// so that takes <c>--start</c>.
    /// </summary>
    static string Allow(ReplicationHub hub, List<string> args)
    {
        bool start = RconTargets.TakeFlag(args, "--start");
        if (args.Count == 0) return Usage("allow");
        if (!RconCommands.ResolvePlayer(hub, args[0], out string identity, out string error)) return $"error: {error}";
        if (!JoinProof.IsIdentity(identity)) return $"error: '{identity}' is not a complete identity";

        var allowlist = hub.Allowlist;
        if (!allowlist.Exists && !start) return "error: no allowlist, everyone may join; add --start to make one: then only listed players join";

        string typed = string.Join(' ', args.Skip(1));
        string name = typed.Length > 0 ? typed : hub.Players.FirstOrDefault(p => p.PlayerId == identity)?.Name ?? "";
        return allowlist.Add(identity, name) ? $"allow: done ({identity})" : "error: the allowlist cannot be written";
    }

    /// <summary>
    /// The <c>disallow</c> command: an identity, or a name as the list has it or of a seated player.
    /// </summary>
    static string Disallow(ReplicationHub hub, List<string> args)
    {
        if (args.Count != 1) return Usage("disallow");

        var allowlist = hub.Allowlist;
        if (!allowlist.Exists) return "error: no allowlist, everyone may join";
        if (allowlist.Entries() is not { } entries) return "error: the allowlist cannot be read";

        var seated = hub.Players.Where(p => Same(p.Name, args[0])).Select(p => p.PlayerId);
        var matches = entries.Where(e => e.Identity == args[0] || Same(e.Name, args[0]) || seated.Contains(e.Identity));
        if (!RconCommands.PickSingle(args[0], "allowlist entry", [.. matches.Select(e => e.Identity)], out string identity, out string error))
            return $"error: {error}";

        if (!allowlist.Remove(identity)) return "error: the allowlist cannot be written";

        bool last = entries.All(e => e.Identity == identity);
        return $"disallow: done ({identity}){(last ? "; the allowlist is now empty: nobody may join" : "")}";
    }

    #endregion

    #region Clans

    /// <summary>
    /// One player faction as <c>clans</c> lists it.
    /// </summary>
    readonly record struct ClanRow(PlayerFaction Faction, string Id, string Name, List<string> Members, int Characters);

    /// <summary>
    /// The <c>clans</c> command: the human factions with their members, those not seated since the load too (their binding is saved, their name not).
    /// </summary>
    static string Clans(World world, PopulationData data, List<string> args)
    {
        bool json = RconTargets.TakeFlag(args, "--json");
        string text = string.Join(' ', args);
        ClanRow[] rows =
        [
            .. Rows(world, data).Where(r => r.Id.Contains(text, StringComparison.OrdinalIgnoreCase)
                || r.Name.Contains(text, StringComparison.OrdinalIgnoreCase)),
        ];
        if (json) return ClansJson(world, rows);

        return rows.Length > 0 ? string.Join('\n', rows.Select(r => ClanLines(world, r))) : "no clans";
    }

    /// <summary>
    /// The human factions still there; the first, the host's, is left out while nobody belongs to it, as in a server's clans game.
    /// </summary>
    static IEnumerable<ClanRow> Rows(World world, PopulationData data)
    {
        var players = world.Players;
        bool hostPlays = ClanMembership.IsPlayed(world, players.Seats[0]);
        foreach (var faction in players.Factions)
        {
            if (faction is not { Exists: true, Dissolved: false }) continue;

            var members = players.MembersOf(faction, hostPlays);
            if (faction.Ordinal == 0 && members.Count == 0) continue;

            string id = data.FactionRecord(faction.Index).Id;
            int characters = SquadManagement.CappedHeads(world, faction);
            yield return new ClanRow(faction, id, ClanMembership.FactionLabel(data, faction), members, characters);
        }
    }

    /// <summary>
    /// A clan's line and one for each member.
    /// </summary>
    static string ClanLines(World world, ClanRow row)
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{row.Id} {row.Name}: {row.Faction.Money} cats, {row.Characters} characters");
        if (row.Members.Count == 0) sb.Append(", no members");

        foreach (string key in row.Members)
        {
            var seat = SeatOf(world, key);
            string state = IsOnline(world, seat) ? "online" : "offline";
            sb.Append(CultureInfo.InvariantCulture, $"\n  {seat?.Name ?? "(name unknown)"} ({key}) {RoleOf(row.Faction, key)}, {state}");
        }

        return sb.ToString();
    }

    /// <summary>
    /// JSON representation of <see cref="Clans"/>.
    /// </summary>
    static string ClansJson(World world, ClanRow[] rows) =>
        RconCommands.WriteJson(w =>
        {
            w.WriteStartArray();
            foreach (var row in rows)
            {
                w.WriteStartObject();
                w.WriteString("id", row.Id);
                w.WriteString("name", row.Name);
                w.WriteNumber("money", row.Faction.Money);
                w.WriteNumber("characters", row.Characters);
                w.WriteStartArray("members");
                foreach (string key in row.Members)
                {
                    var seat = SeatOf(world, key);
                    w.WriteStartObject();
                    w.WriteString("identity", key);
                    w.WriteString("name", seat?.Name);
                    w.WriteString("role", RoleOf(row.Faction, key));
                    w.WriteBoolean("online", IsOnline(world, seat));
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteEndObject();
            }

            w.WriteEndArray();
        });

    /// <summary>
    /// The seat the member <paramref name="key"/> holds, or null for one not seated since the load.
    /// </summary>
    static PlayerSeat? SeatOf(World world, string key) => world.Players.Seats.FirstOrDefault(s => s.MemberKey == key);

    /// <summary>
    /// Whether a player is there on <paramref name="seat"/>.
    /// </summary>
    static bool IsOnline(World world, PlayerSeat? seat) => seat is not null && ClanMembership.IsPlayed(world, seat);

    /// <summary>
    /// The member's role as the list prints it: <c>owner</c>, <c>leader</c> or <c>member</c>.
    /// </summary>
    static string RoleOf(PlayerFaction faction, string key) => faction.Roles.RoleOf(key).ToString().ToLowerInvariant();

    #endregion

    #region Recovery

    /// <summary>
    /// The <c>givefaction</c> command: the host window's Give (<see cref="HostRequestKind.GiveFaction"/>).
    /// </summary>
    static string GiveFaction(ReplicationHub hub, World world, PopulationData data, List<string> args)
    {
        if (args.Count != 2) return Usage("givefaction");
        if (!RconCommands.ResolvePlayer(hub, args[0], out string identity, out string error)) return $"error: {error}";
        if (!RconTargets.Faction(world, data, args[1], out var faction, out error)) return $"error: {error} (see 'clans')";

        string name = ClanMembership.FactionLabel(data, faction);
        var result = hub.Operate(HostRequestKind.GiveFaction, identity + "\n" + data.FactionRecord(faction.Index).Id);
        return result switch
        {
            HostResult.Ok => $"givefaction: {identity} now has {name}",
            HostResult.NoSuchPlayer => $"error: {identity} has no seat: they must join first",
            HostResult.BadText => $"error: a present player plays {name}",
            _ => $"error: {result}",
        };
    }

    /// <summary>
    /// The <c>recoverowner</c> command: the host window's Make owner (<see cref="HostRequestKind.RecoverOwnership"/>) on the player's own faction.
    /// </summary>
    static string RecoverOwner(ReplicationHub hub, World world, PopulationData data, List<string> args)
    {
        if (args.Count != 1) return Usage("recoverowner");
        if (!RconCommands.ResolvePlayer(hub, args[0], out string identity, out string error)) return $"error: {error}";
        if (!RconTargets.Seat(world, identity, out var seat, out error)) return $"error: {error}";

        var faction = seat.Faction;
        string name = ClanMembership.FactionLabel(data, faction);
        if (faction.Roles.RoleOf(seat.MemberKey) == FactionRole.Owner) return $"error: {seat.Name} already owns {name}";

        var result = hub.Operate(HostRequestKind.RecoverOwnership, identity + "\n" + data.FactionRecord(faction.Index).Id);
        return result switch
        {
            HostResult.Ok => $"recoverowner: {seat.Name} now owns {name}",
            HostResult.NoSuchPlayer => $"error: {seat.Name} is not connected",
            _ => $"error: {result}",
        };
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Whether two names are the same in any case.
    /// </summary>
    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The usage line of the command <paramref name="name"/>.
    /// </summary>
    static string Usage(string name) => $"usage: {Array.Find(HelpEntries, e => e.Name == name).Usage}";

    #endregion
}
