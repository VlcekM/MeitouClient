using System.Globalization;
using System.Text;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using Meitou.Simulation.Saving;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// RCON's commands on the server's Meitou limit (docs/dedicated-server.md "RCON", docs/simulation.md "Meitou limit"): the tracked copies and where
/// they are, and returning one to the pool (<see cref="MeitouReturns"/>). Always called on the frame thread.
/// </summary>
/// <param name="scope">The loaded world and its data; null while none is.</param>
sealed class RconMeitous(Func<(World World, PopulationData Data)?> scope)
{
    #region Dispatch

    /// <summary>
    /// Help lines for the Meitou limit's commands, in display order.
    /// </summary>
    public static readonly (string Name, string Usage, string Summary)[] HelpEntries =
    [
        ("meitous", "meitous", "list the tracked Meitou copies: copy id, weapon, where it is, and its players with online state when a player's"),
        ("returnmeitou", "returnmeitou <copy id>",
            "return a Meitou copy to the pool (ids from 'meitous'): its kind is free, the weapon an Edge Type 3 now or when found, its players told"),
    ];

    /// <summary>
    /// Runs <paramref name="cmd"/> when it is a Meitou limit command: false for any other command.
    /// </summary>
    public bool TryRun(string cmd, List<string> args, out string reply)
    {
        reply = "";
        if (!Array.Exists(HelpEntries, e => e.Name == cmd)) return false;

        if (scope() is not { } s) reply = "error: no world is loaded";
        else reply = cmd == "meitous" ? List(s.World, s.Data, args) : Return(s.World, s.Data, args);
        return true;
    }

    #endregion

    #region Commands

    /// <summary>
    /// The <c>meitous</c> command (<see cref="MeitouReturns.Find"/>): one line per tracked copy.
    /// </summary>
    static string List(World world, PopulationData data, List<string> args)
    {
        if (args.Count != 0) return Usage("meitous");

        var copies = MeitouReturns.Find(world);
        if (copies.Count == 0) return world.LimitsMeitou ? "no tracked Meitou copies" : "no tracked Meitou copies (the Meitou limit is off)";

        var sb = new StringBuilder();
        foreach (var copy in copies) sb.AppendLine(CopyLine(world, data, copy));
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// The <c>returnmeitou</c> command (<see cref="MeitouReturns.Return"/>), carried out in an operator step.
    /// </summary>
    static string Return(World world, PopulationData data, List<string> args)
    {
        if (args.Count != 1 || MeitouReturns.ParseId(args[0]) is not { } id) return Usage("returnmeitou");

        MeitouCopy? copy = null;
        string error = "";
        world.RunOperatorStep(() => copy = world.MeitouLimit.Returns.Return(world, data, id, out error));
        if (copy is null) return $"error: {error}";
        if (copy.Item is not { } item) return Deferred(world, data, copy);

        string model = data.Db.Find(item.MaterialId)?.Name ?? item.MaterialId;
        string told = MeitouReturns.OwnerOf(world, copy.Holder) is { } owner ? $"; {ClanMembership.FactionLabel(data, owner)} told" : "";
        return string.Create(CultureInfo.InvariantCulture, $"returned {id:x} ({item.Name}) to the pool: it is now {model}{told}");
    }

    /// <summary>
    /// The reply to a return whose weapon the world does not hold now.
    /// </summary>
    static string Deferred(World world, PopulationData data, MeitouCopy copy)
    {
        string weapon = data.Db.Find(copy.Kind.Record)?.Name ?? copy.Kind.Record;
        return string.Create(CultureInfo.InvariantCulture,
            $"returned {copy.Id:x} ({weapon}) to the pool: {Where(world, data, copy)}; it becomes an Edge Type 3 when found, its players told then");
    }

    #endregion

    #region Lines

    /// <summary>
    /// One <c>meitous</c> line: the copy's id, weapon and model, where it is, and the players of the human faction holding it.
    /// </summary>
    static string CopyLine(World world, PopulationData data, MeitouCopy copy)
    {
        string weapon = copy.Item?.Name ?? data.Db.Find(copy.Kind.Record)?.Name ?? copy.Kind.Record;
        string model = data.Db.Find(copy.Kind.Material)?.Name ?? copy.Kind.Material;
        string owner = MeitouReturns.OwnerOf(world, copy.Holder) is { } faction ? $" - {Players(world, data, faction)}" : "";
        return string.Create(CultureInfo.InvariantCulture, $"{copy.Id:x}  {weapon} ({model})  {Where(world, data, copy)}{owner}");
    }

    /// <summary>
    /// Where a copy is: its holder, or why it has none.
    /// </summary>
    static string Where(World world, PopulationData data, MeitouCopy copy) => copy.Holder switch
    {
        CharacterCold c => $"carried by {c.Name}{IdText(world, c)}{CharacterState(world, data, c)}",
        Fixture f => $"in container {f.Id} ({data.Db.Find(f.RecordId)?.Name ?? f.RecordId})",
        Machine m => $"in machine {m.Site}",
        GroundItem g => string.Create(CultureInfo.InvariantCulture, $"on the ground at {g.Position.X:0}, {g.Position.Z:0}"),
        Squad s => $"in the shop of {s.Name}",
        SavedMember m => $"carried by {m.Source.Name}, a saved character not in the world yet",
        _ => "not in the world now (a platoon kept in the save only, a town not loaded, or a player's mouse)",
    };

    /// <summary>
    /// A carrier's id for the other commands' <c>--id</c> (<c> (c:slot.gen)</c>); empty for a member of a squad stored out of the world.
    /// </summary>
    static string IdText(World world, CharacterCold c)
    {
        var table = world.Characters;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (!ReferenceEquals(table.Cold(slot), c)) continue;

            var id = table.IdOf(slot);
            return string.Create(CultureInfo.InvariantCulture, $" (c:{id.Slot}.{id.Generation})");
        }

        return "";
    }

    /// <summary>
    /// A carrier's state: dead, logged off (out of the world), and an NPC's faction.
    /// </summary>
    static string CharacterState(World world, PopulationData data, CharacterCold c)
    {
        string dead = c.Medical is { Dead: true } ? ", dead" : "";
        string away = c.Departed ? ", logged off" : "";
        string npc = world.Players.OfCharacter(c) is null ? $", {data.FactionRecord(c.Faction).Name}" : "";
        return $"{dead}{away}{npc}";
    }

    /// <summary>
    /// A human faction's name and its players, each online or offline: the players bound to it, else its seats.
    /// </summary>
    static string Players(World world, PopulationData data, PlayerFaction faction)
    {
        var seats = world.Players.Seats;
        var bound = world.Players.Bindings
            .Where(b => b.Faction == faction)
            .Select(b => PlayerState(seats.FirstOrDefault(s => s.PlayerId == b.PlayerId), b.PlayerId))
            .ToList();
        var players = bound.Count > 0 ? bound : [.. seats.Where(s => s.Id > 0 && s.Faction == faction).Select(s => PlayerState(s, s.Name))];
        string label = ClanMembership.FactionLabel(data, faction);
        return players.Count > 0 ? $"{label}: {string.Join(", ", players)}" : label;
    }

    /// <summary>
    /// A player's name (their identity when they hold no seat since the load) and whether they are online.
    /// </summary>
    static string PlayerState(PlayerSeat? seat, string identity) =>
        seat is null ? $"{identity} offline" : $"{seat.Name} {(seat.Away ? "offline" : "online")}";

    /// <summary>
    /// The usage line of the command <paramref name="name"/>.
    /// </summary>
    static string Usage(string name) => $"usage: {Array.Find(HelpEntries, e => e.Name == name).Usage}";

    #endregion
}
