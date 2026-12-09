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

        add("clan-found", "clan-found <seat> <clan id> <clan name> <id...>", "the seat founds a clan (clans mode only) with the named characters of "
            + "its faction", ControlClanFound);

        add("treaty", "treaty <faction id> <faction id> allied|neutral|war", "the host sets the treaty between two human factions (record ids, "
            + "seats lists them)", ControlTreaty);
    }

    /// <summary>
    /// The <c>seats</c> command (usage and help at its registration in <see cref="RegisterControlSeatCommands"/>).
    /// </summary>
    void ControlSeats(IReadOnlyList<string> args, DevConsole con)
    {
        if (!host.AgentWorld.Loaded(con)) return;

        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("mode", host.Session.World.Players.Mode.ToString());
            WriteSeats(w);
            WriteTreaties(w);
            w.WriteEndObject();
        }
        host.AgentChannel.PrintData(con, Encoding.UTF8.GetString(stream.ToArray()));
    }

    /// <summary>
    /// The <c>seats</c> reply's seats.
    /// </summary>
    void WriteSeats(Utf8JsonWriter w)
    {
        w.WriteStartArray("seats");
        foreach (var seat in host.Session.World.Players.Seats)
        {
            var faction = seat.Faction;
            w.WriteStartObject();
            w.WriteNumber("seat", seat.Id);
            w.WriteNumber("faction", faction.Index);
            w.WriteString("id", FactionRecord(faction.Index)?.Id);
            w.WriteString("name", FactionRecord(faction.Index)?.Name);
            w.WriteNumber("money", faction.Money);
            w.WriteNumber("squad", seat.Squad);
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

        Give(con, new PlayerModeCommand(mode.Value) { Tick = Tick }, $"mode {mode} issued");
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

        int seat = host.Session.World.Players.Seats.Count;
        Give(con, new SeatJoinCommand(clanId, clanName, start) { Tick = Tick }, $"join of seat {seat} issued");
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
        Give(con, select, $"select for seat {seat} issued");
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
        Give(con, move, $"move for seat {seat} issued to {ids.Count} at {x:0.#} {z:0.#}");
    }

    /// <summary>
    /// The <c>clan-found</c> command (usage and help at its registration in <see cref="RegisterControlSeatCommands"/>).
    /// </summary>
    void ControlClanFound(IReadOnlyList<string> args, DevConsole con)
    {
        if (!host.AgentWorld.Loaded(con)) return;
        if (args.Count < 4 || !int.TryParse(args[0], out int seat))
        {
            con.Error("usage: clan-found <seat> <clan id> <clan name> <id...>");
            return;
        }
        if (!TryCharacters(args, 3, con, out var ids)) return;

        var found = new FoundClanCommand(args[1], args[2], ids) { Tick = Tick, Seat = seat };
        Give(con, found, $"clan {args[1]} for seat {seat} issued with {ids.Count}");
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

        Give(con, new TreatyCommand(args[0], args[1], treaty) { Tick = Tick }, $"treaty {treaty} issued");
    }

    /// <summary>
    /// The character ids in <paramref name="args"/> from <paramref name="from"/> on; false (with the error printed) for one that is not an id.
    /// </summary>
    static bool TryCharacters(IReadOnlyList<string> args, int from, DevConsole con, out List<CharacterId> ids)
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
    long Tick => host.Session.World.Tick;

    /// <summary>
    /// Queues <paramref name="command"/> and prints <paramref name="text"/>.
    /// </summary>
    void Give(DevConsole con, SimCommand command, string text)
    {
        host.Session.World.Commands.Enqueue(command);
        con.Print(text);
    }
}
