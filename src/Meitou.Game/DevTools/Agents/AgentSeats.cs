using System.Diagnostics;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;

namespace Meitou.Game.DevTools.Agents;

/// <summary>
/// Agent-playtest control channel, players' seats (docs/agent-playtest.md "Seats"): drives the seats of a session of several players headless, each
/// change through the simulation's own commands, stamped with the seat that would give it (docs/simulation.md "Players").
/// </summary>
sealed class AgentSeats(GameHost host)
{
    #region Commands

    /// <summary>
    /// The clan commands (<c>clan-found</c>, <c>clan-invite</c>, ...).
    /// </summary>
    AgentClans Clans => field ??= new AgentClans(host, this);

    /// <summary>
    /// The property gift commands (<c>property-offer</c>, ...).
    /// </summary>
    AgentProperty Property => field ??= new AgentProperty(host, this, Clans);

    /// <summary>
    /// The eminent domain commands (<c>house-reclaim</c>, <c>house-reclaim-cancel</c>).
    /// </summary>
    AgentReclaims Reclaims => field ??= new AgentReclaims(host, this, Clans);

    /// <summary>
    /// The renting commands (<c>house-rent-out</c>, <c>house-rent</c>, <c>house-lease-end</c>).
    /// </summary>
    AgentLeases Leases => field ??= new AgentLeases(host, this, Clans);

    /// <summary>
    /// The commands that join and leave a server (<c>join</c>, <c>leave</c>).
    /// </summary>
    AgentServers Servers => field ??= new AgentServers(host);

    /// <summary>
    /// The server operator's moderation commands (<c>server-ban</c>, ...).
    /// </summary>
    AgentModeration Moderation => field ??= new AgentModeration(host);

    /// <summary>
    /// Registers the seat commands with the control channel's command table.
    /// </summary>
    internal void RegisterControlSeatCommands(Action<string, string, string, Action<IReadOnlyList<string>, DevConsole>> add)
    {
        add("seats", "seats", "JSON of the session's players: mode, seats (seat, faction index, id, name, money, active squad, selected ids) and the "
            + "treaties between human factions", ControlSeats);

        add("seat-mode", "seat-mode coop|clans", "the host sets how seats share the world: coop (every seat plays the player faction) or clans "
            + "(a joining seat founds and starts a clan of its own; clans may be founded)", ControlSeatMode);

        add("seat-join", "seat-join [--clan <id> <name>] [--start <start name or id>]", "the host adds a seat, numbered after the last: in coop on "
            + "the player faction, in clans on a new clan started from the game start (default Wanderer) as a new game starts the player", ControlSeatJoin);

        add("seat-select", "seat-select <seat> <id...> | seat-select <seat> --none", "the seat selects characters (its own faction's only, as the "
            + "world checks)", ControlSeatSelect);

        add("seat-move", "seat-move <seat> <x> <z> <id...>", "the seat gives the characters a move order (the world moves only its own faction's)",
            ControlSeatMove);

        Clans.Register(add);
        Property.Register(add);
        Reclaims.Register(add);
        Leases.Register(add);
        Servers.Register(add);
        Moderation.Register(add);

        add("treaty", "treaty <faction id> <faction id> allied|neutral|war", "the host sets the treaty between two human factions (record ids, "
            + "seats lists them)", ControlTreaty);
    }

    /// <summary>
    /// The <c>seats</c> command (usage and help at its registration in <see cref="RegisterControlSeatCommands"/>).
    /// </summary>
    void ControlSeats(IReadOnlyList<string> args, DevConsole con)
    {
        if (!host.AgentWorld.Loaded(con)) return;
        if (host.Session is not Host.WorldSession)
        {
            ControlSeatsOfReplica(con);
            return;
        }

        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("mode", host.LocalSession.World.Players.Mode.ToString());
            WriteSeats(w);
            WriteRoster(w, host.LocalSession.World);
            WriteTreaties(w);
            w.WriteEndObject();
        }
        host.AgentChannel.PrintData(con, Encoding.UTF8.GetString(stream.ToArray()));
    }

    /// <summary>
    /// <c>seats</c> on a replica, which has no world: the snapshot's own seat, the human factions and the treaties (no mode: the world holds it). The
    /// snapshot is the server's own, without the selection the replica shows ahead of it (docs/replication.md "Responsiveness").
    /// </summary>
    void ControlSeatsOfReplica(DevConsole con)
    {
        var snap = host.Session.ServerSnapshot;
        var viewer = snap.Viewer;
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteBoolean("replica", true);
            w.WriteString("mode", viewer.Mode.ToString());
            AgentClans.WriteInvites(w, "invites", viewer.Invites, snap.Tick);
            AgentProperty.WriteOffers(w, "propertyOffers", viewer.PropertyOffers, snap.Tick);
            WritePlayers(w, snap);
            w.WriteStartArray("seats");
            w.WriteStartObject();
            w.WriteNumber("seat", viewer.SeatId);
            w.WriteNumber("faction", viewer.Faction);
            w.WriteString("id", viewer.FactionId);
            w.WriteString("name", viewer.FactionName ?? NameOfFaction(snap, viewer.Faction));
            w.WriteNumber("money", viewer.Money);
            w.WriteStartArray("selected");
            foreach (var c in snap.Characters.Where(c => c.IsPlayer && c.Selected)) w.WriteStringValue($"c:{c.Id.Slot}.{c.Id.Generation}");
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteEndArray();
            WriteHumanFactions(w, snap);
            w.WriteEndObject();
        }

        host.AgentChannel.PrintData(con, Encoding.UTF8.GetString(stream.ToArray()));
    }

    /// <summary>
    /// The snapshot's listing of the session's seats: seat, faction index, player name and whether nobody holds it.
    /// </summary>
    static void WritePlayers(Utf8JsonWriter w, WorldSnapshot snap)
    {
        w.WriteStartArray("players");
        foreach (var p in snap.Players)
        {
            w.WriteStartObject();
            w.WriteNumber("seat", p.Seat);
            w.WriteNumber("faction", p.Faction);
            w.WriteString("player", p.PlayerName);
            w.WriteBoolean("away", p.Away);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    /// <summary>
    /// The world's open invitations and the player ids bound to factions (kept in a save).
    /// </summary>
    void WriteRoster(Utf8JsonWriter w, World world)
    {
        var players = world.Players;
        AgentClans.WriteInvites(w, "invites", players.Invites.Pending, world.Tick);
        AgentProperty.WriteOffers(w, "propertyOffers", players.Offers.Pending, world.Tick);
        w.WriteStartArray("bindings");
        foreach (var (playerId, faction) in players.Bindings)
        {
            w.WriteStartObject();
            w.WriteString("player", playerId);
            w.WriteNumber("faction", faction.Index);
            w.WriteString("id", FactionRecord(faction.Index)?.Id);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    /// <summary>
    /// The snapshot's human factions and the treaties between factions, in the shape of the world's reply.
    /// </summary>
    static void WriteHumanFactions(Utf8JsonWriter w, WorldSnapshot snap)
    {
        w.WriteStartArray("humanFactions");
        foreach (var f in snap.HumanFactions)
        {
            w.WriteStartObject();
            w.WriteNumber("faction", f.Index);
            w.WriteString("id", f.Id);
            w.WriteString("name", f.Name ?? NameOfFaction(snap, f.Index));
            w.WriteBoolean("clan", f.Clan);
            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WriteStartArray("treaties");
        foreach (var t in snap.Treaties)
        {
            w.WriteStartObject();
            w.WriteString("a", IdOfFaction(snap, t.First));
            w.WriteString("b", IdOfFaction(snap, t.Second));
            w.WriteString("treaty", t.Treaty.ToString());
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    /// <summary>
    /// The record name of faction <paramref name="index"/> in the snapshot's directory; null when it is not listed.
    /// </summary>
    static string? NameOfFaction(WorldSnapshot snap, int index) =>
        index >= 0 && index < snap.FactionDirectory.Count ? snap.FactionDirectory[index].Name : null;

    /// <summary>
    /// The record id of faction <paramref name="index"/> in the snapshot's directory; null when it is not listed.
    /// </summary>
    static string? IdOfFaction(WorldSnapshot snap, int index) =>
        index >= 0 && index < snap.FactionDirectory.Count ? snap.FactionDirectory[index].Id : null;

    /// <summary>
    /// The <c>seats</c> reply's seats.
    /// </summary>
    void WriteSeats(Utf8JsonWriter w)
    {
        w.WriteStartArray("seats");
        foreach (var seat in host.LocalSession.World.Players.Seats)
        {
            var faction = seat.Faction;
            w.WriteStartObject();
            w.WriteNumber("seat", seat.Id);
            w.WriteNumber("faction", faction.Index);
            w.WriteString("id", FactionRecord(faction.Index)?.Id);
            w.WriteString("name", FactionRecord(faction.Index)?.Name);
            w.WriteNumber("money", faction.Money);
            w.WriteNumber("squad", seat.Squad);
            w.WriteString("player", seat.PlayerName);
            w.WriteString("identity", seat.PlayerId);
            w.WriteBoolean("away", seat.Away);
            w.WriteStartArray("selected");
            foreach (var id in seat.Selection.ToArray()) w.WriteStringValue($"c:{id.Slot}.{id.Generation}");
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// The <c>seats</c> reply's treaties.
    /// </summary>
    void WriteTreaties(Utf8JsonWriter w)
    {
        w.WriteStartArray("treaties");
        if (host.PopData is { } data)
        {
            foreach (var ((a, b), treaty) in data.Relations.Treaties)
            {
                w.WriteStartObject();
                w.WriteString("a", FactionRecord(a)?.Id);
                w.WriteString("b", FactionRecord(b)?.Id);
                w.WriteString("treaty", treaty.ToString());
                w.WriteEndObject();
            }
        }
        w.WriteEndArray();
    }

    /// <summary>
    /// The record of faction <paramref name="faction"/> (a clan's too), or null without game data or for none.
    /// </summary>
    FactionData? FactionRecord(int faction) =>
        host.PopData is { } data && data.Relations.Knows(faction) ? data.FactionRecord(faction) : null;

    /// <summary>
    /// The <c>seat-mode</c> command (usage and help at its registration in <see cref="RegisterControlSeatCommands"/>).
    /// </summary>
    void ControlSeatMode(IReadOnlyList<string> args, DevConsole con)
    {
        if (!host.AgentWorld.Loaded(con)) return;

        PlayerMode? mode = args.Count == 1 ? args[0].ToLowerInvariant() switch
        {
            "coop" => PlayerMode.SharedCoop,
            "clans" => PlayerMode.FreeClans,
            _ => null,
        } : null;
        if (mode is null)
        {
            con.Error("usage: seat-mode coop|clans");
            return;
        }

        var players = host.LocalSession.World.Players;
        Give(con, new PlayerModeCommand(mode.Value) { Tick = Tick }, () => players.Mode == mode
            ? (true, $"mode {mode}")
            : (false, $"refused: mode stays {players.Mode}"));
    }

    /// <summary>
    /// The <c>seat-join</c> command (usage and help at its registration in <see cref="RegisterControlSeatCommands"/>).
    /// </summary>
    void ControlSeatJoin(IReadOnlyList<string> args, DevConsole con)
    {
        if (!host.AgentWorld.Loaded(con)) return;

        string? clanId = null, clanName = null, start = null;
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i] == "--clan" && i + 2 < args.Count)
            {
                clanId = args[++i];
                clanName = args[++i];
            }
            else if (args[i] == "--start" && i + 1 < args.Count) start = args[++i];
            else
            {
                con.Error("usage: seat-join [--clan <id> <name>] [--start <start name or id>]");
                return;
            }
        }

        var players = host.LocalSession.World.Players;
        int seat = players.Seats.Count;
        Give(con, new SeatJoinCommand(clanId, clanName, start) { Tick = Tick }, () => players.Seat(seat) is { } joined
            ? (true, $"seat {seat} joined on faction {joined.Faction.Index} ({FactionRecord(joined.Faction.Index)?.Id})")
            : (false, "refused: no seat joined (coop needs no clan; clans needs a free clan id and a known start)"));
    }

    /// <summary>
    /// The <c>seat-select</c> command (usage and help at its registration in <see cref="RegisterControlSeatCommands"/>).
    /// </summary>
    void ControlSeatSelect(IReadOnlyList<string> args, DevConsole con)
    {
        if (!host.AgentWorld.Loaded(con)) return;
        if (args.Count < 2 || !int.TryParse(args[0], out int seat))
        {
            con.Error("usage: seat-select <seat> <id...> | seat-select <seat> --none");
            return;
        }

        var ids = new List<CharacterId>();
        bool none = args.Count == 2 && args[1] == "--none";
        if (!none && !TryCharacters(args, 1, con, out ids)) return;

        var select = new SelectCommand(ids) { Tick = Tick, Seat = seat };
        var players = host.LocalSession.World.Players;
        Give(con, select, () => players.Seat(seat) is { } chosen
            ? Outcome($"seat {seat} selected", ids, chosen.Selection.ToArray())
            : (false, $"refused: no seat {seat}"));
    }

    /// <summary>
    /// The <c>seat-move</c> command (usage and help at its registration in <see cref="RegisterControlSeatCommands"/>).
    /// </summary>
    void ControlSeatMove(IReadOnlyList<string> args, DevConsole con)
    {
        if (!host.AgentWorld.Loaded(con)) return;
        if (args.Count < 4 || !int.TryParse(args[0], out int seat) || !float.TryParse(args[1], out float x) || !float.TryParse(args[2], out float z))
        {
            con.Error("usage: seat-move <seat> <x> <z> <id...>");
            return;
        }
        if (!TryCharacters(args, 3, con, out var ids)) return;

        var move = new MoveOrder(ids, new Vector3(x, 0, z)) { Tick = Tick, Seat = seat };
        var world = host.LocalSession.World;
        Give(con, move, () => Outcome($"seat {seat} moved to {x:0.#} {z:0.#}", ids, world.Ordered(move, ids)));
    }

    /// <summary>
    /// The <c>--split</c> form of <c>clan-found</c> (registered by <see cref="AgentClans"/>): the host's <see cref="FoundClanCommand"/>, which
    /// moves the characters into a clan and leaves the seat where it is.
    /// </summary>
    internal void ControlClanSplit(IReadOnlyList<string> args, DevConsole con)
    {
        if (args.Count < 5 || !int.TryParse(args[0], out int seat) || args[1] != "--split")
        {
            con.Error("usage: clan-found <seat> --split <clan id> <clan name> <id...>");
            return;
        }
        if (!TryCharacters(args, 4, con, out var ids)) return;

        var found = new FoundClanCommand(args[2], args[3], ids) { Tick = Tick, Seat = seat };
        Give(con, found, () => host.PopData?.Relations.IndexOf(args[2]) is >= 0 and var clan
            ? Outcome($"clan {args[2]} founded as faction {clan}", ids, InFaction(ids, clan))
            : (false, "refused: no clan founded (clans mode, a free id and at least one of the seat's own living characters)"));
    }

    /// <summary>
    /// The <c>treaty</c> command (usage and help at its registration in <see cref="RegisterControlSeatCommands"/>).
    /// </summary>
    void ControlTreaty(IReadOnlyList<string> args, DevConsole con)
    {
        if (!host.AgentWorld.Loaded(con)) return;
        if (args.Count != 3 || !Enum.TryParse<FactionTreaty>(args[2], ignoreCase: true, out var treaty))
        {
            con.Error("usage: treaty <faction id> <faction id> allied|neutral|war");
            return;
        }

        Give(con, new TreatyCommand(args[0], args[1], treaty) { Tick = Tick }, () => TreatyOf(args[0], args[1]) == treaty
            ? (true, $"treaty {treaty}")
            : (false, $"refused: the treaty stays {TreatyOf(args[0], args[1])} (both must be human factions, the host's command)"));
    }

    /// <summary>
    /// The character ids in <paramref name="args"/> from <paramref name="from"/> on; false (with the error printed) for one that is not an id.
    /// </summary>
    internal static bool TryCharacters(IReadOnlyList<string> args, int from, DevConsole con, out List<CharacterId> ids)
    {
        ids = [];
        for (int i = from; i < args.Count; i++)
        {
            if (!AgentOrders.TryParseCharacter(args[i], out var id))
            {
                con.Error($"'{args[i]}' is not a character id (c:<slot>.<gen>)");
                return false;
            }
            ids.Add(id);
        }
        return true;
    }

    /// <summary>
    /// The world's current tick, the one a command given now applies at.
    /// </summary>
    internal long Tick => host.Session.CommandTick;

    /// <summary>
    /// The treaty between the factions of record ids <paramref name="a"/> and <paramref name="b"/>.
    /// </summary>
    FactionTreaty? TreatyOf(string a, string b) =>
        host.PopData?.Relations is { } relations ? relations.Treaty(relations.IndexOf(a), relations.IndexOf(b)) : null;

    /// <summary>
    /// Those of <paramref name="ids"/> now of faction <paramref name="faction"/>.
    /// </summary>
    List<CharacterId> InFaction(IReadOnlyList<CharacterId> ids, int faction) =>
        [.. ids.Where(id => host.LocalSession.World.Characters.Cold(id.Slot)?.Faction == faction)];

    /// <summary>
    /// The reply for a command that named <paramref name="named"/> and took <paramref name="taken"/>: done with the count, the ones the world refused
    /// listed; refused when it took none.
    /// </summary>
    static (bool Ok, string Text) Outcome(string done, IReadOnlyList<CharacterId> named, IReadOnlyCollection<CharacterId> taken)
    {
        var refused = named.Where(id => !taken.Contains(id)).Select(id => $"c:{id.Slot}.{id.Generation}").ToList();
        if (named.Count > 0 && refused.Count == named.Count) return (false, "refused: none of them is the seat's to order");

        return (true, refused.Count == 0 ? $"{done}: {taken.Count}" : $"{done}: {taken.Count}; refused {string.Join(' ', refused)}");
    }

    #endregion

    #region Replies

    /// <summary>
    /// The replies waiting for the tick that applies their command: the control id, the tick it was given at, its outcome and a real-time deadline.
    /// </summary>
    readonly List<(string Id, long Tick, Func<(bool Ok, string Text)> Outcome, long Deadline)> _pending = [];

    /// <summary>
    /// Queues <paramref name="command"/> and replies with <paramref name="outcome"/> read once the world has applied it: at once in a paused game,
    /// which steps that one tick (as <c>order move --wait</c> does), else when the running world has ticked past it.
    /// </summary>
    internal void Give(DevConsole con, SimCommand command, Func<(bool Ok, string Text)> outcome)
    {
        var session = host.Session;
        session.Enqueue(command);
        if (session.Simulation.IsPaused)
        {
            session.Step(1);
            Reply(con, outcome());
            return;
        }

        long deadline = Stopwatch.GetTimestamp() + 30 * Stopwatch.Frequency;
        _pending.Add((host.AgentChannel.CurrentControlId ?? "0", command.Tick, outcome, deadline));
        host.AgentChannel.ControlReplyDeferred = true;
        con.Print("pending");
    }

    /// <summary>
    /// Every poll: answers the replies whose command the world has applied, or gives up on one past its deadline.
    /// </summary>
    internal void ControlSeatPoll()
    {
        Clans.Poll();
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            var (id, tick, outcome, deadline) = _pending[i];
            if (host.Session.CommandTick > tick)
            {
                _pending.RemoveAt(i);
                var (ok, text) = outcome();
                host.AgentChannel.ControlWrite(id, ok, text);
            }
            else if (Stopwatch.GetTimestamp() >= deadline)
            {
                _pending.RemoveAt(i);
                host.AgentChannel.ControlWrite(id, false, "the world did not tick (gave up)");
            }
        }
    }

    /// <summary>
    /// Prints <paramref name="outcome"/> as the reply: its text, or its error.
    /// </summary>
    static void Reply(DevConsole con, (bool Ok, string Text) outcome)
    {
        if (outcome.Ok) con.Print(outcome.Text);
        else con.Error(outcome.Text);
    }

    #endregion
}
