using System.Diagnostics;
using System.Text.Json;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;

namespace Meitou.Game.DevTools.Agents;

/// <summary>
/// Agent-playtest control channel, seats moving between factions (docs/agent-playtest.md "Seats"): <c>clan-found</c>, <c>clan-invite</c>,
/// <c>clan-accept</c>, <c>clan-decline</c> and <c>clan-leave</c> send the simulation's <see cref="ClanCommand"/>s. In a world the first argument is
/// the seat that gives the command (stamped on it, so the gate is not between); on a replica (<c>--connect</c>) there is none: the commands are the
/// connection's own seat's, go to the server through the wire and its gate, and the reply waits for the snapshot to show the change.
/// </summary>
sealed class AgentClans(GameHost host, AgentSeats seats)
{
    #region Commands

    /// <summary>
    /// How long a reply on a replica waits for the snapshot to show the change, seconds.
    /// </summary>
    const int WaitSeconds = 15;

    /// <summary>
    /// The replies waiting on a replica: the control id, the condition that says the change is in the snapshot and a real-time deadline.
    /// </summary>
    readonly List<(string Id, Func<string?> Done, string Hint, long Deadline)> _waiting = [];

    /// <summary>
    /// Registers the clan commands with the control channel's command table.
    /// </summary>
    internal void Register(Action<string, string, string, Action<IReadOnlyList<string>, DevConsole>> add)
    {
        add("clan-found", "clan-found [<seat>] [<name>] [id...] | clan-found <seat> --split <clan id> <name> <id...>", "the seat founds a clan named <name> "
            + "(default: after its player) of the characters (default: its selection) and plays it (clans mode); on a replica the seat is its own and "
            + "no seat is given; --split is the host's: the characters leave for the clan and the seat stays", ControlFound);
        add("clan-invite", "clan-invite [<seat>] <seat number|player name>", "the seat invites another seat to play its faction", ControlInvite);
        add("clan-accept", "clan-accept [<seat>] [<from seat>] [id...]", "the seat takes the invitation of that seat (default: its oldest) and "
            + "plays the inviting faction, bringing the named characters (default: none)", ControlAccept);
        add("clan-decline", "clan-decline [<seat>] [<from seat>]", "the seat turns an invitation down", ControlDecline);
        add("clan-leave", "clan-leave [<seat>] [<name>] [id...]", "the seat leaves a faction it shares and founds a clan named <name> "
            + "(default: after its player) of the characters (default: delegated squads, else its selection)", ControlLeave);
    }

    /// <summary>
    /// The <c>clan-found</c> command.
    /// </summary>
    void ControlFound(IReadOnlyList<string> args, DevConsole con)
    {
        if (!host.AgentWorld.Loaded(con)) return;
        if (args.Contains("--split"))
        {
            seats.ControlClanSplit(args, con);
            return;
        }

        if (!TrySeat(args, con, out int seat, out int next)) return;

        string name = next < args.Count && !IsCharacter(args[next]) ? args[next++] : "";
        if (!AgentSeats.TryCharacters(args, next, con, out var ids)) return;

        int before = FactionOf(seat);
        Send(con, new ClanFoundCommand(name, ids) { Tick = seats.Tick, Seat = Math.Max(seat, 0) },
            () => FactionOf(seat) != before ? $"seat founded faction {FactionOf(seat)}" : null, "no clan founded (see the faction's messages)");
    }

    /// <summary>
    /// The <c>clan-invite</c> command.
    /// </summary>
    void ControlInvite(IReadOnlyList<string> args, DevConsole con)
    {
        if (!host.AgentWorld.Loaded(con)) return;
        if (!TrySeat(args, con, out int seat, out int next)) return;
        if (args.Count != next + 1)
        {
            con.Error("usage: clan-invite [<seat>] <seat number|player name>");
            return;
        }

        int invitee = int.TryParse(args[next], out int target) ? target : SeatOfPlayer(args[next]);
        if (invitee < 0)
        {
            con.Error($"no player is named {args[next]}");
            return;
        }

        var command = new ClanInviteCommand(invitee) { Tick = seats.Tick, Seat = Math.Max(seat, 0) };
        Send(con, command,
            () => InvitesOf(seat).Any(i => i.From == SeatNumber(seat) && i.To == invitee) ? $"invited seat {invitee}" : null, "no invitation made");
    }

    /// <summary>
    /// The <c>clan-accept</c> command.
    /// </summary>
    void ControlAccept(IReadOnlyList<string> args, DevConsole con)
    {
        if (!host.AgentWorld.Loaded(con)) return;
        if (!TrySeat(args, con, out int seat, out int next)) return;

        int from = next < args.Count && int.TryParse(args[next], out int n) ? n : -1;
        if (from >= 0) next++;
        if (!AgentSeats.TryCharacters(args, next, con, out var ids)) return;

        var invite = InvitesOf(seat).Where(i => i.To == SeatNumber(seat) && (from < 0 || i.From == from)).Cast<ClanInvite?>().FirstOrDefault();
        Send(con, new ClanAcceptCommand(from, ids) { Tick = seats.Tick, Seat = Math.Max(seat, 0) },
            () => invite is { } held && FactionOf(seat) == held.Faction ? $"seat joined faction {held.Faction}" : null, "no invitation taken");
    }

    /// <summary>
    /// The <c>clan-decline</c> command.
    /// </summary>
    void ControlDecline(IReadOnlyList<string> args, DevConsole con)
    {
        if (!host.AgentWorld.Loaded(con)) return;
        if (!TrySeat(args, con, out int seat, out int next)) return;

        int from = next < args.Count && int.TryParse(args[next], out int n) ? n : -1;
        int held = InvitesOf(seat).Count(i => i.To == SeatNumber(seat));
        Send(con, new ClanDeclineCommand(from) { Tick = seats.Tick, Seat = Math.Max(seat, 0) },
            () => InvitesOf(seat).Count(i => i.To == SeatNumber(seat)) < held ? "invitation declined" : null, "no invitation to decline");
    }

    /// <summary>
    /// The <c>clan-leave</c> command.
    /// </summary>
    void ControlLeave(IReadOnlyList<string> args, DevConsole con)
    {
        if (!host.AgentWorld.Loaded(con)) return;
        if (!TrySeat(args, con, out int seat, out int next)) return;

        string name = next < args.Count && !IsCharacter(args[next]) ? args[next++] : "";
        if (!AgentSeats.TryCharacters(args, next, con, out var ids)) return;

        int before = FactionOf(seat);
        Send(con, new ClanLeaveCommand(ids) { Name = name, Tick = seats.Tick, Seat = Math.Max(seat, 0) },
            () => FactionOf(seat) != before ? $"seat left for faction {FactionOf(seat)}" : null, "nothing left (the seat must share its faction)");
    }

    /// <summary>
    /// Whether the session runs a world (the seat is the first argument) or is a replica's (the seat is its own).
    /// </summary>
    internal bool InWorld => host.Session is Host.WorldSession;

    /// <summary>
    /// The seat the command is given as and where its other arguments start: the first argument in a world, none (-1) on a replica.
    /// </summary>
    internal bool TrySeat(IReadOnlyList<string> args, DevConsole con, out int seat, out int next)
    {
        (seat, next) = (-1, 0);
        if (!InWorld) return true;
        if (args.Count > 0 && int.TryParse(args[0], out seat)) return (next = 1) == 1;

        con.Error("the first argument is the seat that gives the command (a number)");
        return false;
    }

    /// <summary>
    /// Whether <paramref name="text"/> is a character id (<c>c:slot.generation</c>) rather than a name.
    /// </summary>
    static bool IsCharacter(string text) => text.StartsWith("c:", StringComparison.Ordinal);

    #endregion

    #region State

    /// <summary>
    /// The faction index <paramref name="seat"/> plays now: the world's roster, or on a replica the snapshot's viewer.
    /// </summary>
    internal int FactionOf(int seat) => InWorld
        ? host.LocalSession.World.Players.Seat(seat)?.Faction.Index ?? -1
        : host.Session.CurrentSnapshot.Viewer.Faction;

    /// <summary>
    /// The seat's own number: its argument in a world, the snapshot's viewer's on a replica.
    /// </summary>
    int SeatNumber(int seat) => InWorld ? seat : host.Session.CurrentSnapshot.Viewer.SeatId;

    /// <summary>
    /// The invitations <paramref name="seat"/> gave or holds.
    /// </summary>
    IReadOnlyList<ClanInvite> InvitesOf(int seat) => InWorld
        ? host.LocalSession.World.Players.Invites.Involving(seat)
        : host.Session.CurrentSnapshot.Viewer.Invites;

    /// <summary>
    /// The number of the first seat whose player is named <paramref name="name"/> (-1 when none): from the world's roster, or the snapshot's listing.
    /// </summary>
    int SeatOfPlayer(string name) => InWorld
        ? host.LocalSession.World.Players.Seats.FirstOrDefault(s => s.PlayerName == name)?.Id ?? -1
        : host.Session.CurrentSnapshot.Players
            .Where(p => p.PlayerName == name)
            .Select(p => p.Seat)
            .DefaultIfEmpty(-1)
            .First();

    #endregion

    #region Replies

    /// <summary>
    /// Sends <paramref name="command"/> (a clan or property command); the reply is <paramref name="done"/>'s text once it says the change happened
    /// (<c>null</c>: not yet), or an error with <paramref name="hint"/>. A world replies when it applied the command (<see cref="AgentSeats.Give"/>); a
    /// replica waits up to <see cref="WaitSeconds"/> for the snapshot.
    /// </summary>
    internal void Send(DevConsole con, SimCommand command, Func<string?> done, string hint)
    {
        if (InWorld)
        {
            seats.Give(con, command, () => done() is { } text ? (true, text) : (false, "refused: " + hint));
            return;
        }

        host.Session.Enqueue(command);
        long deadline = Stopwatch.GetTimestamp() + WaitSeconds * Stopwatch.Frequency;
        _waiting.Add((host.AgentChannel.CurrentControlId ?? "0", done, hint, deadline));
        host.AgentChannel.ControlReplyDeferred = true;
        con.Print("pending");
    }

    /// <summary>
    /// Every poll: answers the replica replies whose change the snapshot shows, or gives up on one past its deadline.
    /// </summary>
    internal void Poll()
    {
        for (int i = _waiting.Count - 1; i >= 0; i--)
        {
            var (id, done, hint, deadline) = _waiting[i];
            if (done() is { } text)
            {
                _waiting.RemoveAt(i);
                host.AgentChannel.ControlWrite(id, true, text);
            }
            else if (Stopwatch.GetTimestamp() >= deadline)
            {
                _waiting.RemoveAt(i);
                host.AgentChannel.ControlWrite(id, false, "the snapshot shows no change: " + hint);
            }
        }
    }

    #endregion

    #region Reply parts of the seats command

    /// <summary>
    /// Writes <paramref name="invites"/> as the array <paramref name="name"/> (from, to, faction, ticks left).
    /// </summary>
    internal static void WriteInvites(Utf8JsonWriter w, string name, IEnumerable<ClanInvite> invites, long tick)
    {
        w.WriteStartArray(name);
        foreach (var invite in invites)
        {
            w.WriteStartObject();
            w.WriteNumber("from", invite.From);
            w.WriteNumber("to", invite.To);
            w.WriteNumber("faction", invite.Faction);
            w.WriteNumber("ticksLeft", invite.Expires - tick);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    #endregion
}
