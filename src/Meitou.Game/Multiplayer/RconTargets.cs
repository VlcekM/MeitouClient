using System.Globalization;
using System.Numerics;
using Meitou.Game.DevTools.Agents;
using Meitou.Simulation;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Towns;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// What an RCON command acts on (docs/dedicated-server.md "RCON"): a player's seat by identity or name, characters (a player's selection, one of
/// their faction by name, all of it, or any character by id) and a point in the world (X Z, a town, or a player's lead character). Reads only the
/// world, so it runs without a host.
/// </summary>
static class RconTargets
{
    #region Arguments

    /// <summary>
    /// Takes the switch <paramref name="flag"/> (any case) out of <paramref name="args"/>; whether it was there.
    /// </summary>
    public static bool TakeFlag(List<string> args, string flag) => args.RemoveAll(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase)) > 0;

    /// <summary>
    /// Takes <paramref name="flag"/> and the value after it out of <paramref name="args"/>: the value, null when the flag is absent; false with
    /// <paramref name="error"/> when the flag has no value.
    /// </summary>
    public static bool TakeOption(List<string> args, string flag, out string? value, out string error)
    {
        value = null;
        error = "";
        int at = args.FindIndex(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));
        if (at < 0) return true;
        if (at + 1 >= args.Count)
        {
            error = $"{flag} needs a value";
            return false;
        }

        value = args[at + 1];
        args.RemoveRange(at, 2);
        return true;
    }

    /// <summary>
    /// <paramref name="text"/> as an invariant-culture number.
    /// </summary>
    public static bool Number(string text, out float value) => float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
        && float.IsFinite(value);

    #endregion

    #region Players

    /// <summary>
    /// The seat of the player <paramref name="query"/> names: an identity (<c>key_...</c>, <c>steam_...</c>) or a player's name in any case; the
    /// present seat when several share it. False with <paramref name="error"/> for none or an ambiguous name.
    /// </summary>
    public static bool Seat(World world, string query, out PlayerSeat seat, out string error)
    {
        seat = null!;
        error = "";
        var seats = world.Players.Seats;
        string member = world.Players.Logins.MemberOf(query);
        var byId = seats
            .Where(s => !s.Retired && string.Equals(s.PlayerId, member, StringComparison.Ordinal))
            .ToList();
        var matches = byId.Count > 0
            ? byId
            : [.. seats.Where(s => !s.Retired && string.Equals(s.Name, query, StringComparison.OrdinalIgnoreCase))];
        var picked = matches.Where(s => !s.Away).ToList() is { Count: > 0 } present ? present : matches;
        string[] players = [.. picked.Select(s => s.PlayerId ?? s.Name).Distinct(StringComparer.Ordinal)];

        if (players.Length == 1)
        {
            seat = picked[^1];
            return true;
        }

        error = players.Length > 0 ? $"ambiguous player '{query}'; use identity: {string.Join(", ", players)}" : Unseated(world, query);
        return false;
    }

    /// <summary>
    /// The human faction <paramref name="query"/> names: a seated player's (<see cref="Seat"/>), else a faction by its id (<c>clan_9</c>), record
    /// name or faction name, in any case; false with <paramref name="error"/> for none.
    /// </summary>
    public static bool Faction(World world, PopulationData data, string query, out PlayerFaction faction, out string error)
    {
        if (Seat(world, query, out var seat, out error))
        {
            faction = seat.Faction;
            return true;
        }

        faction = null!;
        foreach (var human in world.Players.Factions)
        {
            if (human is not { Exists: true, Dissolved: false } || !Names(data, human, query)) continue;

            faction = human;
            error = "";
            return true;
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="query"/> is the id, record name or faction name of <paramref name="faction"/>, in any case.
    /// </summary>
    static bool Names(PopulationData data, PlayerFaction faction, string query)
    {
        var record = data.FactionRecord(faction.Index);
        return string.Equals(record.Id, query, StringComparison.OrdinalIgnoreCase)
            || string.Equals(record.Name, query, StringComparison.OrdinalIgnoreCase)
            || string.Equals(faction.FactionName, query, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Why no seat matches <paramref name="query"/>: seats are not saved, so after a load a player's faction (kept in the roster's bindings) has no
    /// seat until they join again.
    /// </summary>
    static string Unseated(World world, string query) =>
        world.Players.FactionOfPlayer(world.Players.Logins.MemberOf(query)) is not null
            ? $"'{query}' has no seat since the game loaded; their faction can be targeted once they join"
            : $"no player matching '{query}'";

    /// <summary>
    /// The seat whose faction <paramref name="id"/> belongs to (the present one first), or null for a character of no human faction.
    /// </summary>
    public static PlayerSeat? SeatOf(World world, CharacterId id)
    {
        var table = world.Characters;
        if (!table.IsAlive(id) || world.Players.OfCharacter(table.Cold(id.Slot)) is not { } faction) return null;

        var seats = world.Players.Seats.Where(s => s.Faction == faction).ToList();
        return seats.FirstOrDefault(s => !s.Away) ?? seats.FirstOrDefault();
    }

    #endregion

    #region Characters

    /// <summary>
    /// Takes the characters an RCON command names out of <paramref name="args"/>: <c>--id &lt;c:slot.gen&gt;</c> (any character; its faction's
    /// seat when it has one), else the player in <c>args[0]</c> with <c>--char &lt;name&gt;</c>, <c>--all</c> or, with neither, their selection.
    /// <paramref name="living"/>: only living characters (true), only dead ones (false) or either (null).
    /// </summary>
    public static bool Characters(World world, List<string> args, bool? living, out PlayerSeat? seat, out List<CharacterId> targets,
        out string error)
    {
        seat = null;
        targets = [];
        if (!TakeOption(args, "--id", out string? idText, out error) || !TakeOption(args, "--char", out string? name, out error)) return false;

        bool all = TakeFlag(args, "--all");
        if (idText is not null) return ById(world, idText, living, out seat, out targets, out error);

        if (args.Count == 0)
        {
            error = "name a player (or --id <c:slot.gen>)";
            return false;
        }

        if (!Seat(world, args[0], out var owner, out error)) return false;

        args.RemoveAt(0);
        seat = owner;
        return Members(world, owner, name, all, living, out targets, out error);
    }

    /// <summary>
    /// The characters of <paramref name="seat"/>'s faction: the one named <paramref name="name"/> (any case), all of them (<paramref name="all"/>),
    /// else the seat's selection; filtered by <paramref name="living"/> as <see cref="Characters"/> says. False with <paramref name="error"/> for
    /// none.
    /// </summary>
    public static bool Members(World world, PlayerSeat seat, string? name, bool all, bool? living, out List<CharacterId> targets, out string error)
    {
        targets = [];
        error = "";
        var table = world.Characters;
        if (name is null && !all)
        {
            foreach (var id in seat.Selection)
            {
                if (seat.MayOrder(table, id) && Fits(world, id, living)) targets.Add(id);
            }

            if (targets.Count == 0) error = $"{seat.Name} has no fitting characters selected (name one, or all)";
            return targets.Count > 0;
        }

        for (int slot = 0; slot < table.HighWater; slot++)
        {
            var id = table.IdOf(slot);
            if (!table.IsAlive(id) || table.Cold(slot) is not { IsPlayer: true } cold || !seat.Faction.Includes(cold)) continue;
            if (!Fits(world, id, living)) continue;
            if (all || string.Equals(cold.Name, name, StringComparison.OrdinalIgnoreCase)) targets.Add(id);
        }

        if (targets.Count == 0)
            error = all ? $"no fitting characters in {seat.Name}'s faction" : $"no character '{name}' in {seat.Name}'s faction";
        return targets.Count > 0;
    }

    /// <summary>
    /// The one character <paramref name="text"/> names by id, with its faction's seat.
    /// </summary>
    static bool ById(World world, string text, bool? living, out PlayerSeat? seat, out List<CharacterId> targets, out string error)
    {
        seat = null;
        targets = [];
        error = "";
        if (!AgentOrders.TryParseCharacter(text, out var id) || !world.Characters.IsAlive(id))
        {
            error = $"no character '{text}' (ids are c:<slot>.<gen>; see 'characters' or 'npcs')";
            return false;
        }

        if (!Fits(world, id, living))
        {
            error = living == true ? $"{text} is dead" : $"{text} is not dead";
            return false;
        }

        seat = SeatOf(world, id);
        targets.Add(id);
        return true;
    }

    /// <summary>
    /// Whether <paramref name="id"/> is living (<paramref name="living"/> true), dead (false), or either (null).
    /// </summary>
    static bool Fits(World world, CharacterId id, bool? living) =>
        living is not { } wanted || (world.Characters.IsAlive(id) && world.Characters.Cold(id.Slot)?.Medical is { Dead: true }) != wanted;

    #endregion

    #region Positions

    /// <summary>
    /// The point the rest of <paramref name="args"/> names: <c>&lt;x&gt; &lt;z&gt;</c>, <c>@&lt;player&gt;</c> (their first selected, else first
    /// living, character), or a town's number or name (<see cref="TownReport.Find"/>); <paramref name="label"/> says which for the reply.
    /// </summary>
    public static bool Position(World world, PopulationData? data, List<string> args, out Vector3 at, out string label, out string error)
    {
        at = default;
        label = "";
        error = "";
        if (args.Count == 0)
        {
            error = "name a place: <x> <z>, @<player> or a town";
            return false;
        }

        if (args.Count == 2 && Number(args[0], out float x) && Number(args[1], out float z))
        {
            at = new Vector3(x, 0, z);
            label = string.Create(CultureInfo.InvariantCulture, $"{x:0}, {z:0}");
            return true;
        }

        if (args.Count == 1 && args[0].StartsWith('@')) return AtPlayer(world, args[0][1..], out at, out label, out error);

        string typed = string.Join(' ', args);
        if (TownReport.Find(world, data, typed, out _) is not { } town)
        {
            error = $"no town matches '{typed}'";
            return false;
        }

        at = town.Position;
        label = town.Name;
        return true;
    }

    /// <summary>
    /// Where the player <paramref name="query"/>'s lead character stands: the first selected living one, else the first living one of the faction.
    /// </summary>
    static bool AtPlayer(World world, string query, out Vector3 at, out string label, out string error)
    {
        at = default;
        label = "";
        if (!Seat(world, query, out var seat, out error)) return false;
        bool found = Members(world, seat, null, all: false, living: true, out var lead, out _)
            || Members(world, seat, null, all: true, living: true, out lead, out error);
        if (!found) return false;

        at = world.Characters.Previous[lead[0].Slot].Position;
        label = $"{seat.Name}'s {Name(world, lead[0])}";
        return true;
    }

    /// <summary>
    /// The name of <paramref name="id"/> as of the last tick, "" when it names nobody. Between ticks the table's next state is the one before the
    /// last (it is copied over at a tick's start), so RCON reads the last tick's.
    /// </summary>
    public static string Name(World world, CharacterId id) => world.Characters.IsAlive(id) ? world.Characters.Cold(id.Slot)?.Name ?? "" : "";

    #endregion
}
