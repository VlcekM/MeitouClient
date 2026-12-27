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
/// RCON's commands on who belongs to which clan and coalition (docs/dedicated-server.md "RCON"): the lists of clans and coalitions, renaming and
/// kicking, and the host's recovery actions (giving a faction, naming its owner), which a dedicated server without a host token has no other way to
/// do. Always called on the frame thread.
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
        ("clans", "clans [text] [--json]", "list player factions, or those whose id or name holds the text: money, characters, members, also offline"),
        ("givefaction", "givefaction <player|identity> <clan id|name|player>",
            "give a connected or seated player a faction no present player plays (a lost key's)"),
        ("rebind", "rebind <old-player|identity> <new-player|identity> [--drop-new]",
            "transfer a lost or offline account's faction membership, role, squad control and characters to a new identity"),
        ("recoverowner", "recoverowner <player|identity>", "make a connected player the owner of their faction; the old owner becomes a leader"),
        ("clan", "clan rename <clan id|name|player> <new name...> | clan add <player|identity> <clan id|name|player> | clan kick <player|identity>",
            "rename a player faction, add a player to a clan, or remove a member from theirs (the owner too, never the last member)"),
        ("coalitions", "coalitions [--json]", "list coalitions: id, name, member factions and leader"),
        ("coalition", "coalition kick <clan> | leader <clan> | disband <clan>",
            "take a faction out of its coalition, make it the leader, or end its coalition"),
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
        if (scope() is not var (world, data)) return "error: no world is loaded";

        return cmd switch
        {
            "clans" => Clans(world, data, args),
            "givefaction" => GiveFaction(hub, world, data, args),
            "rebind" => Rebind(hub, world, data, args),
            "recoverowner" => RecoverOwner(hub, world, data, args),
            "clan" => Clan(hub, world, data, args),
            "coalitions" => Coalitions(world, data, args),
            _ => Coalition(world, data, args),
        };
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

        // One pass over the characters for all clans: counting each clan alone walks every player character per clan.
        var censuses = FactionCensus.Of(world, players.Factions.Where(static f => f is { Exists: true, Dissolved: false }));

        foreach (var faction in players.Factions)
        {
            if (!censuses.TryGetValue(faction, out var census)) continue;

            var members = players.MembersOf(faction, hostPlays);
            if (faction.Ordinal == 0 && members.Count == 0) continue;

            string id = data.FactionRecord(faction.Index).Id;
            yield return new ClanRow(faction, id, ClanMembership.FactionLabel(data, faction), members, census.Capped);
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
    static PlayerSeat? SeatOf(World world, string key) => world.Players.Seats.FirstOrDefault(s => !s.Retired && s.MemberKey == key);

    /// <summary>
    /// Whether a player is there on <paramref name="seat"/>.
    /// </summary>
    static bool IsOnline(World world, PlayerSeat? seat) => seat is not null && ClanMembership.IsPlayed(world, seat);

    /// <summary>
    /// The member's role as the list prints it: <c>owner</c>, <c>leader</c> or <c>member</c>.
    /// </summary>
    static string RoleOf(PlayerFaction faction, string key) => faction.Roles.RoleOf(key).ToString().ToLowerInvariant();

    #endregion

    #region Renaming, kicking and coalitions

    /// <summary>
    /// The <c>clan</c> command.
    /// </summary>
    static string Clan(ReplicationHub hub, World world, PopulationData data, List<string> args) =>
        args.FirstOrDefault()?.ToLowerInvariant() switch
        {
            "rename" when args.Count >= 3 => Rename(world, data, args[1], string.Join(' ', args.Skip(2))),
            "add" when args.Count == 3 => Add(hub, world, data, args[1], args[2]),
            "kick" when args.Count == 2 => Kick(hub, world, data, args[1]),
            _ => Usage("clan"),
        };

    /// <summary>
    /// <c>clan add</c>: moves or binds a player into an existing clan even when other members of that clan are online.
    /// </summary>
    static string Add(ReplicationHub hub, World world, PopulationData data, string playerQuery, string clanQuery)
    {
        if (!RconCommands.ResolvePlayer(hub, playerQuery, out string playerId, out string error)) return $"error: {error}";
        if (!JoinProof.IsIdentity(playerId)) return $"error: '{playerId}' is not a valid identity";
        if (!RconTargets.Faction(world, data, clanQuery, out var target, out error)) return $"error: {error} (see 'clans')";

        var players = world.Players;
        string member = players.Logins.MemberOf(playerId);
        var seat = SeatOf(world, member);
        if (seat is { Id: 0 }) return "error: the host's seat keeps its faction";

        string name = ClanMembership.FactionLabel(data, target);
        if (seat?.Faction == target || players.FactionOfPlayer(member) == target) return $"error: {playerId} is already in {name}";

        Apply(world, new OperatorAddMemberCommand(member, data.FactionRecord(target.Index).Id) { Tick = world.Tick });
        bool added = players.FactionOfPlayer(member) == target;
        return added ? $"clan add: {seat?.Name ?? member} is now in {name}" : $"error: could not add {playerId} to {name}";
    }

    /// <summary>
    /// <c>clan rename</c>: refused as the faction tab's rename is (a taken name, one the server does not allow).
    /// </summary>
    static string Rename(World world, PopulationData data, string query, string name)
    {
        if (!RconTargets.Faction(world, data, query, out var faction, out string error)) return $"error: {error} (see 'clans')";

        if (name.Length > PlayerSystem.FactionNameLength) name = name[..PlayerSystem.FactionNameLength];
        string old = ClanMembership.FactionLabel(data, faction);
        if (name == old) return $"error: {old} is already its name";
        if (PlayerNames.FactionError(world, name) is { } refused) return $"error: {refused}";
        if (ClanMembership.NameTaken(world, data.Relations, name, faction)) return $"error: another faction is named {name}";

        Apply(world, new OperatorRenameCommand(data.FactionRecord(faction.Index).Id, name) { Tick = world.Tick });
        string now = ClanMembership.FactionLabel(data, faction);
        return now == name ? $"clan rename: {old} is now {name}" : $"error: {old} was not renamed";
    }

    /// <summary>
    /// <c>clan kick</c> (<see cref="ClanMembership.Expel"/>).
    /// </summary>
    static string Kick(ReplicationHub hub, World world, PopulationData data, string query)
    {
        if (!RconCommands.ResolvePlayer(hub, query, out string identity, out string error)) return $"error: {error}";

        var players = world.Players;
        string member = players.Logins.MemberOf(identity);
        var seat = SeatOf(world, member);
        if ((seat?.Faction ?? players.FactionOfPlayer(member)) is not { Dissolved: false } faction) return $"error: {identity} is in no clan";
        if (seat is { Id: 0 }) return "error: the host's seat keeps its faction";

        string name = ClanMembership.FactionLabel(data, faction);
        bool hostPlays = ClanMembership.IsPlayed(world, players.Seats[0]);
        if (players.MembersOf(faction, hostPlays).Count < 2) return $"error: they are the only member of {name}";

        Apply(world, new OperatorKickCommand(member) { Tick = world.Tick });
        bool gone = !players.MembersOf(faction, hostPlays).Contains(member);
        return gone ? $"clan kick: {seat?.Name ?? member} is out of {name}" : "error: the clan kick was refused (see the server log)";
    }

    /// <summary>
    /// The <c>coalitions</c> command.
    /// </summary>
    static string Coalitions(World world, PopulationData data, List<string> args)
    {
        bool json = RconTargets.TakeFlag(args, "--json");
        if (args.Count > 0) return Usage("coalitions");

        var coalitions = world.Players.Coalitions.All;
        if (json) return CoalitionsJson(world, data, coalitions);

        return coalitions.Count > 0 ? string.Join('\n', coalitions.Select(c => CoalitionLines(world, data, c))) : "no coalitions";
    }

    /// <summary>
    /// A coalition's line and one for each member faction.
    /// </summary>
    static string CoalitionLines(World world, PopulationData data, Simulation.Factions.Coalition coalition)
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"#{coalition.Id} {coalition.Name}");
        foreach (var (id, name, leads) in MembersOf(world, data, coalition))
            sb.Append(CultureInfo.InvariantCulture, $"\n  {id} {name}{(leads ? " (leader)" : "")}");

        return sb.ToString();
    }

    /// <summary>
    /// The factions of <paramref name="coalition"/>: record id, name and whether it leads.
    /// </summary>
    static IEnumerable<(string Id, string Name, bool Leads)> MembersOf(World world, PopulationData data, Simulation.Factions.Coalition coalition)
    {
        foreach (int index in coalition.Members)
        {
            if (world.Players.Of(index) is not { } faction) continue;

            yield return (data.FactionRecord(index).Id, ClanMembership.FactionLabel(data, faction), index == coalition.LeadFaction);
        }
    }

    /// <summary>
    /// JSON representation of <see cref="Coalitions"/>.
    /// </summary>
    static string CoalitionsJson(World world, PopulationData data, IReadOnlyList<Simulation.Factions.Coalition> coalitions) =>
        RconCommands.WriteJson(w =>
        {
            w.WriteStartArray();
            foreach (var coalition in coalitions)
            {
                w.WriteStartObject();
                w.WriteNumber("id", coalition.Id);
                w.WriteString("name", coalition.Name);
                w.WriteStartArray("members");
                foreach (var (id, name, leads) in MembersOf(world, data, coalition))
                {
                    w.WriteStartObject();
                    w.WriteString("id", id);
                    w.WriteString("name", name);
                    w.WriteBoolean("leader", leads);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteEndObject();
            }

            w.WriteEndArray();
        });

    /// <summary>
    /// The <c>coalition</c> command, on the coalition of the faction it names.
    /// </summary>
    static string Coalition(World world, PopulationData data, List<string> args)
    {
        OperatorCoalitionAction? picked = args.FirstOrDefault()?.ToLowerInvariant() switch
        {
            "kick" => OperatorCoalitionAction.Kick,
            "leader" => OperatorCoalitionAction.Lead,
            "disband" => OperatorCoalitionAction.Disband,
            _ => null,
        };
        if (picked is not { } action || args.Count != 2) return Usage("coalition");
        if (!RconTargets.Faction(world, data, args[1], out var faction, out string error)) return $"error: {error} (see 'clans')";

        var registry = world.Players.Coalitions;
        string name = ClanMembership.FactionLabel(data, faction);
        if (registry.OfFaction(faction.Index) is not { } coalition) return $"error: {name} is in no coalition";
        if (action == OperatorCoalitionAction.Lead && coalition.LeadFaction == faction.Index) return $"error: {name} already leads {coalition.Name}";

        Apply(world, new OperatorCoalitionCommand(action, faction.Index) { Tick = world.Tick });
        return action switch
        {
            OperatorCoalitionAction.Kick => $"coalition kick: {name} is out of {coalition.Name}",
            OperatorCoalitionAction.Lead => $"coalition leader: {name} now leads {coalition.Name}",
            _ => $"coalition disband: {coalition.Name} is disbanded",
        };
    }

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
    /// The <c>rebind</c> command: transfers an offline or lost account's faction membership, owner/leader role, squad control lists and character
    /// return-rights onto a new identity, working even when teammates are online. With <c>--drop-new</c>, also removes the new account's temporary
    /// solo clan and its characters.
    /// </summary>
    static string Rebind(ReplicationHub hub, World world, PopulationData data, List<string> args)
    {
        bool dropNew = RconTargets.TakeFlag(args, "--drop-new");
        if (args.Count != 2) return Usage("rebind");
        if (!RconCommands.ResolvePlayer(hub, args[0], out string oldId, out string error)) return $"error: {error}";
        if (!RconCommands.ResolvePlayer(hub, args[1], out string newId, out error)) return $"error: {error}";
        if (!JoinProof.IsIdentity(oldId)) return $"error: '{oldId}' is not a valid identity";
        if (!JoinProof.IsIdentity(newId)) return $"error: '{newId}' is not a valid identity";

        var players = world.Players;
        string oldMember = players.Logins.MemberOf(oldId);
        string newMember = players.Logins.MemberOf(newId);
        if (oldMember == newMember) return "error: both arguments resolve to the same account";

        var oldSeat = SeatOf(world, oldMember);
        if (oldSeat is { Id: 0 }) return "error: the host's seat cannot be rebound";
        if (oldSeat is { Away: false }
            || hub.Players.Any(p => p.Connected && (p.PlayerId == oldId || players.Logins.MemberOf(p.PlayerId) == oldMember)))
        {
            return $"error: {oldSeat?.Name ?? oldId} is currently connected; disconnect them first";
        }

        if ((oldSeat?.Faction ?? players.FactionOfPlayer(oldMember)) is not { Exists: true, Dissolved: false } target)
            return $"error: {oldId} is in no active clan";

        var newSeat = SeatOf(world, newMember);
        if (newSeat is { Id: 0 }) return "error: the host's seat keeps its faction";

        string name = ClanMembership.FactionLabel(data, target);
        if (newSeat?.Faction == target || players.FactionOfPlayer(newMember) == target) return $"error: {newId} is already in {name}";

        var previous = newSeat?.Faction ?? players.FactionOfPlayer(newMember);
        bool hostPlays = ClanMembership.IsPlayed(world, players.Seats[0]);
        if (dropNew && previous is not null && players.MembersOf(previous, hostPlays).Count > 1)
            return $"error: cannot use --drop-new because {newSeat?.Name ?? newId} shares {ClanMembership.FactionLabel(data, previous)} with other members";

        Apply(world, new OperatorRebindCommand(oldMember, newMember, dropNew) { Tick = world.Tick });
        bool moved = players.FactionOfPlayer(newMember) == target && players.FactionOfPlayer(oldMember) is null;
        return moved
            ? $"rebind: {oldMember} -> {newMember} in {name} (role: {RoleOf(target, newMember)})"
            : $"error: could not rebind {oldId} to {newId}";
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
    /// Applies the operator's <paramref name="command"/> at once, also while paused.
    /// </summary>
    static void Apply(World world, SimCommand command) => world.ApplyOperatorCommands([command]);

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
