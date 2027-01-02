using System.Globalization;
using System.Numerics;
using System.Text;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Game.DevTools;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// RCON's cheats on characters and player factions (docs/dedicated-server.md "RCON"): the F10 menu's and the dev console's, given explicit targets
/// (<see cref="RconTargets"/>) and applied at once as the target player's seat (<see cref="World.ApplyOperatorCommands"/>), also while the server is
/// paused. A faction cheat is refused without a player, never falling back to the first faction. Replies come from the checks made before applying;
/// what a cheat reports itself goes to the player's faction log. Always called on the frame thread.
/// </summary>
sealed class RconCheats(Func<(World World, PopulationData Data)?> scope)
{
    #region Dispatch

    /// <summary>
    /// Help lines for the cheats, in display order. <c>&lt;who&gt;</c> is <c>&lt;player&gt; [--char &lt;name&gt; | --all]</c> (their selection
    /// without either) or <c>--id &lt;c:slot.gen&gt;</c>.
    /// </summary>
    public static readonly (string Name, string Usage, string Summary)[] HelpEntries =
    [
        ("characters", "characters <player>", "list a player's characters: id (for --id), name, state, position"),
        ("npcs", "npcs <name...>", "find NPCs by part of their name: id (for --id), state, position, faction, town and task"),
        ("heal", "heal <who> [--limbs] | heal --radius <m> <place> [--limbs]",
            "heal characters, or everyone living within the radius (at most 2000 m); --limbs gives lost limbs back"),
        ("resuscitate", "resuscitate <who>", "bring dead characters back to life"),
        ("kill", "kill <who> | kill --radius <m> <place> [--animals]", "kill characters, or everyone within the radius (at most 2000 m) but "
            + "player characters and the dead; animals only with --animals"),
        ("remove", "remove <who>", "take characters out of the world at once, living or dead, with what they carry"),
        ("clearcorpses", "clearcorpses [radius <x> <z>]", "remove dead non-player corpses (not carried or held) and severed limbs on the ground"),
        ("clearitems", "clearitems [radius <place> | --radius <m> <place>]",
            "remove dropped items on the ground (keeps building item-slot and camp/nest items)"),
        ("ko", "ko <who> [seconds]", "knock characters out (default 30 s)"),
        ("wake", "wake <who>", "wake knocked-out characters"),
        ("maxstats", "maxstats <who>", "set every stat of characters to 100"),
        ("setstat", "setstat <who> <stat> <value>", "set one stat (e.g. strength, toughness, dexterity) of characters"),
        ("hunger", "hunger <who> <1-300>", "set characters' hunger"),
        ("damage", "damage <who> <cut>", "cut characters for the damage on a random part"),
        ("removelimb", "removelimb <who> [part id]", "sever characters' limbs (every limb without a part id); prosthetics are dropped"),
        ("strip", "strip <who> [--backpack]", "take characters' items away (--backpack: only the backpack's)"),
        ("tp", "tp <who> <x> <z> | <town> | @<player>", "teleport characters"),
        ("give", "give <who> \"<item>\" [qty] [quality] [--equip] [--maker <id or name>] [--model <id or name>] [--level <n>]",
            "give each character items (quality 0-100, or exact weapon grade flags; --equip wears them and fits a robotic limb onto its stump: "
            + "removelimb first)"),
        ("clear-bounties", "clear-bounties <who>", "clear characters' bounties"),
        ("recruit", "recruit <player> --id <c:slot.gen>", "the character joins the player's faction and squad"),
        ("money", "money <player> [delta]", "add (or with a minus take) cats; without a delta show the purse"),
        ("research", "research <player> all | reset | \"<tech>\" [--forget]", "finish or forget research for a player's faction"),
        ("cheat", "cheat <player> <switch> <on|off> [--radius <m>] [--animals]", "a faction/seat switch: stats1000, autoheal, gigachad, onepunch, "
            + "nostumble, guard, hidename, controlnpcs"),
    ];

    /// <summary>
    /// Runs <paramref name="cmd"/> when it is a cheat: false for any other command.
    /// </summary>
    public bool TryRun(string cmd, List<string> args, out string reply)
    {
        reply = "";
        if (!Array.Exists(HelpEntries, e => e.Name == cmd)) return false;

        reply = scope() is { } s ? Run(s.World, s.Data, cmd, args) : "error: no world is loaded";
        return true;
    }

    /// <summary>
    /// The cheat <paramref name="cmd"/> on the loaded world.
    /// </summary>
    static string Run(World world, PopulationData data, string cmd, List<string> args) => cmd switch
    {
        "characters" => List(world, args),
        "npcs" => Npcs(world, data, args),
        "heal" => Heal(world, data, args),
        "resuscitate" => Resuscitate(world, args),
        "kill" => Kill(world, data, args),
        "remove" => Remove(world, args),
        "clearcorpses" => ClearCorpses(world, args),
        "clearitems" => ClearItems(world, data, args),
        "ko" => KnockOut(world, args),
        "wake" => Wake(world, args),
        "maxstats" => MaxStats(world, args),
        "setstat" => SetStat(world, args),
        "hunger" => Hunger(world, args),
        "damage" => Damage(world, args),
        "removelimb" => RemoveLimb(world, args),
        "strip" => Strip(world, args),
        "tp" => Teleport(world, data, args),
        "give" => Give(world, data, args),
        "clear-bounties" => Bounties(world, args),
        "recruit" => Recruit(world, data, args),
        "money" => Money(world, args),
        "research" => Research(world, data, args),
        "cheat" => Switch(world, args),
        _ => $"unknown command '{cmd}'",
    };

    #endregion

    #region Characters

    /// <summary>
    /// The <c>characters</c> command: every character of a player's faction, dead ones too.
    /// </summary>
    static string List(World world, List<string> args)
    {
        if (args.Count != 1) return Usage("characters");
        if (!RconTargets.Seat(world, args[0], out var seat, out string error)) return $"error: {error}";
        if (!RconTargets.Members(world, seat, null, all: true, living: null, out var ids, out error)) return $"error: {error}";

        return string.Join(Environment.NewLine, ids.Select(id => CharacterLine(world.Characters, id)));
    }

    /// <summary>
    /// The <c>npcs</c> command searches the last completed tick, including dormant NPCs and bodies still in the world.
    /// </summary>
    static string Npcs(World world, PopulationData data, List<string> args)
    {
        const int limit = 20;
        string search = string.Join(' ', args).Trim();
        if (search.Length == 0) return Usage("npcs");

        var table = world.Characters;
        var sb = new StringBuilder();
        int matches = 0;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            if (!table.Previous[slot].Alive || table.Cold(slot) is not { IsPlayer: false } cold) continue;
            if (!cold.Name.Contains(search, StringComparison.OrdinalIgnoreCase)) continue;

            matches++;
            if (matches <= limit) sb.AppendLine(NpcLine(world, data, table.IdOf(slot), cold));
        }

        if (matches == 0) return "no matching NPCs";
        if (matches > limit) sb.AppendLine($"showing {limit} of {matches} NPCs (narrow the name)");

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// The id, name, medical state and X/Z shared by <c>characters</c> and <c>npcs</c>.
    /// </summary>
    static string CharacterLine(CharacterTable table, CharacterId id)
    {
        var cold = table.Cold(id.Slot)!;
        var at = table.Previous[id.Slot].Position;
        string state = cold.Medical switch
        {
            { Dead: true } => "dead",
            { Unconscious: true } => "down",
            _ => "up",
        };

        return string.Create(CultureInfo.InvariantCulture, $"c:{id}  {cold.Name}  {state}  {at.X:0}, {at.Z:0}");
    }

    /// <summary>
    /// An NPC's current town or outpost and activity. Captivity and carrying are independent of medical state.
    /// </summary>
    static string NpcLine(World world, PopulationData data, CharacterId id, CharacterCold cold)
    {
        var hot = world.Characters.Previous[id.Slot];
        var town = AiSystem.TownAt(data, world, hot.Position);
        string? place = town.IsNone ? null : world.SystemOf<PopulationSystem>()?.NameOf(world, town);
        var line = new StringBuilder(CharacterLine(world.Characters, id));
        line.Append($"  faction={EventLog.FactionName(world, cold.Faction)}  task={(CharacterTask)hot.Task}");

        if (!string.IsNullOrEmpty(place)) line.Append($"  town={place}");
        if (hot.Dormant) line.Append("  dormant");
        if (cold.IsImprisoned)
        {
            line.Append($"  caged={cold.InWhat ?? "unknown"}  sentenceServed={FixtureRegistry.SentenceServed(cold, world.GameHours)}");
        }

        if (cold.CarriedBy is { IsNone: false } carrier)
            line.Append($"  carriedBy=c:{carrier} {RconTargets.Name(world, carrier)}");

        return line.ToString();
    }

    /// <summary>
    /// The <c>heal</c> command: the characters named, or with <c>--radius</c> every living character around a place (<see cref="HealArea"/>).
    /// </summary>
    static string Heal(World world, PopulationData data, List<string> args)
    {
        bool limbs = RconTargets.TakeFlag(args, "--limbs");
        if (!RconTargets.TakeOption(args, "--radius", out string? radius, out string error)) return $"error: {error}";
        if (radius is not null) return HealArea(world, data, args, radius, limbs);
        if (!RconTargets.Characters(world, args, living: true, out var seat, out var ids, out error)) return $"error: {error}";
        if (args.Count > 0) return Usage("heal");

        Apply(world, seat, new DebugHeal(ids, limbs) { Tick = world.Tick });
        return $"healed {Who(world, ids)}{(limbs ? ", limbs restored" : "")}";
    }

    /// <summary>
    /// The <c>heal --radius</c> command: every living character (players, NPCs and animals) within the radius of a place.
    /// </summary>
    static string HealArea(World world, PopulationData data, List<string> args, string radiusText, bool limbs)
    {
        if (!RconTargets.Number(radiusText, out float radius) || radius is <= 0 or > 2000) return Usage("heal");
        if (!RconTargets.Position(world, data, args, out var at, out string place, out string error)) return $"error: {error}";

        var centre = new Vector2(at.X, at.Z);
        int count = CountLivingInArea(world, centre, radius);
        if (count == 0) return string.Create(CultureInfo.InvariantCulture, $"nobody living to heal within {radius:0} m of {place}");

        Apply(world, null, new DebugHealArea(centre, radius, limbs, place) { Tick = world.Tick });
        return string.Create(CultureInfo.InvariantCulture,
            $"healed {count} within {radius:0} m of {place}{(limbs ? ", limbs restored" : "")}");
    }

    /// <summary>
    /// Counts living characters (players, NPCs and animals) within <paramref name="radius"/> of <paramref name="centre"/> on the ground plane.
    /// </summary>
    static int CountLivingInArea(World world, Vector2 centre, float radius)
    {
        var table = world.Characters;
        float radiusSq = radius * radius;
        int count = 0;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            var id = table.IdOf(slot);
            if (!table.IsAlive(id) || table.Cold(slot) is not { Medical: { Dead: false } }) continue;

            var at = table.Previous[slot].Position;
            float dx = at.X - centre.X, dz = at.Z - centre.Y;
            if (dx * dx + dz * dz <= radiusSq) count++;
        }

        return count;
    }

    /// <summary>
    /// The <c>resuscitate</c> command.
    /// </summary>
    static string Resuscitate(World world, List<string> args)
    {
        if (!RconTargets.Characters(world, args, living: false, out var seat, out var ids, out string error)) return $"error: {error}";
        if (args.Count > 0) return Usage("resuscitate");

        Apply(world, seat, new DebugResuscitate(ids) { Tick = world.Tick });
        return $"resuscitated {Who(world, ids)}";
    }

    /// <summary>
    /// The <c>kill</c> command: the characters named, or with <c>--radius</c> everyone around a place (<see cref="KillArea"/>).
    /// </summary>
    static string Kill(World world, PopulationData data, List<string> args)
    {
        if (!RconTargets.TakeOption(args, "--radius", out string? radius, out string error)) return $"error: {error}";
        if (radius is not null) return KillArea(world, data, args, radius);
        if (!RconTargets.Characters(world, args, living: true, out var seat, out var ids, out error)) return $"error: {error}";
        if (args.Count > 0) return Usage("kill");

        string who = Who(world, ids);
        Apply(world, seat, new DebugKill(ids) { Tick = world.Tick });
        return $"killed {who}";
    }

    /// <summary>
    /// The <c>kill --radius</c> command: every living character within the radius that <see cref="DebugKillArea.Hits"/> takes, sparing every
    /// player character (the operator has no squad of their own), as the dev console's <c>kill --radius</c> does.
    /// </summary>
    static string KillArea(World world, PopulationData data, List<string> args, string radiusText)
    {
        bool animals = RconTargets.TakeFlag(args, "--animals");
        if (!RconTargets.Number(radiusText, out float radius) || radius is <= 0 or > 2000) return Usage("kill");
        if (!RconTargets.Position(world, data, args, out var at, out string place, out string error)) return $"error: {error}";

        var ids = InArea(world, new Vector2(at.X, at.Z), radius, animals);
        if (ids.Count == 0) return string.Create(CultureInfo.InvariantCulture, $"nobody to kill within {radius:0} m of {place}");

        Apply(world, null, new DebugKill(ids) { Tick = world.Tick });
        return string.Create(CultureInfo.InvariantCulture, $"killed {ids.Count} within {radius:0} m of {place}");
    }

    /// <summary>
    /// The characters within <paramref name="radius"/> of <paramref name="centre"/> (on the ground plane) that a radius kill hits.
    /// </summary>
    static List<CharacterId> InArea(World world, Vector2 centre, float radius, bool animals)
    {
        var table = world.Characters;
        var ids = new List<CharacterId>();
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            var id = table.IdOf(slot);
            if (!table.IsAlive(id) || table.Cold(slot) is not { } cold) continue;

            bool dead = cold.Medical is { Dead: true };
            if (!DebugKillArea.Hits(cold.IsPlayer, cold.Faction, -1, cold.Animal is not null, dead, animals)) continue;

            var at = table.Previous[slot].Position;
            if (Vector2.Distance(new Vector2(at.X, at.Z), centre) <= radius) ids.Add(id);
        }

        return ids;
    }

    /// <summary>
    /// The <c>remove</c> command (<see cref="Simulation.Bodies.Deaths.Remove"/>).
    /// </summary>
    static string Remove(World world, List<string> args)
    {
        if (!RconTargets.Characters(world, args, living: null, out _, out var ids, out string error)) return $"error: {error}";
        if (args.Count > 0) return Usage("remove");

        string who = Who(world, ids);
        int removed = Simulation.Bodies.Deaths.Remove(world, ids);
        return removed == ids.Count ? $"removed {who}" : $"removed {removed} of {ids.Count}";
    }

    /// <summary>
    /// The <c>ko</c> command.
    /// </summary>
    static string KnockOut(World world, List<string> args)
    {
        if (!RconTargets.Characters(world, args, living: true, out var seat, out var ids, out string error)) return $"error: {error}";

        float seconds = 30;
        if (args.Count > 1 || (args.Count == 1 && (!RconTargets.Number(args[0], out seconds) || seconds <= 0))) return Usage("ko");

        Apply(world, seat, new DebugKnockOut(ids, seconds) { Tick = world.Tick });
        return string.Create(CultureInfo.InvariantCulture, $"knocked out {Who(world, ids)} for {seconds:0.#} s");
    }

    /// <summary>
    /// The <c>wake</c> command.
    /// </summary>
    static string Wake(World world, List<string> args)
    {
        if (!RconTargets.Characters(world, args, living: true, out var seat, out var ids, out string error)) return $"error: {error}";
        if (args.Count > 0) return Usage("wake");

        Apply(world, seat, new DebugWake(ids) { Tick = world.Tick });
        return $"woke {Who(world, ids)}";
    }

    /// <summary>
    /// The <c>maxstats</c> command.
    /// </summary>
    static string MaxStats(World world, List<string> args)
    {
        if (!RconTargets.Characters(world, args, living: true, out var seat, out var ids, out string error)) return $"error: {error}";
        if (args.Count > 0) return Usage("maxstats");

        Apply(world, seat, new DebugMaxSkills(ids) { Tick = world.Tick });
        return $"every stat 100 for {Who(world, ids)}";
    }

    /// <summary>
    /// The <c>setstat</c> command: a stat by its name (<see cref="StatsEnumerated"/>, any case).
    /// </summary>
    static string SetStat(World world, List<string> args)
    {
        if (!RconTargets.Characters(world, args, living: true, out var seat, out var ids, out string error)) return $"error: {error}";
        if (args.Count != 2 || !Enum.TryParse(args[0], ignoreCase: true, out StatsEnumerated stat) || stat == StatsEnumerated.None
            || !RconTargets.Number(args[1], out float value) || value < 0)
            return Usage("setstat");

        Apply(world, seat, new DebugSetStats(ids, [stat], value) { Tick = world.Tick });
        return string.Create(CultureInfo.InvariantCulture, $"{stat} {value:0.#} for {Who(world, ids)}");
    }

    /// <summary>
    /// The <c>hunger</c> command.
    /// </summary>
    static string Hunger(World world, List<string> args)
    {
        if (!RconTargets.Characters(world, args, living: true, out var seat, out var ids, out string error)) return $"error: {error}";
        if (args.Count != 1 || !int.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out int hunger) || hunger is < 1 or > 300)
            return Usage("hunger");

        Apply(world, seat, new DebugSetHunger(ids, hunger) { Tick = world.Tick });
        return $"hunger {hunger} for {Who(world, ids)}";
    }

    /// <summary>
    /// The <c>damage</c> command.
    /// </summary>
    static string Damage(World world, List<string> args)
    {
        if (!RconTargets.Characters(world, args, living: true, out var seat, out var ids, out string error)) return $"error: {error}";
        if (args.Count != 1 || !RconTargets.Number(args[0], out float cut) || cut <= 0) return Usage("damage");

        Apply(world, seat, new DebugDamage(ids, cut) { Tick = world.Tick });
        return string.Create(CultureInfo.InvariantCulture, $"{cut:0.#} cut damage to {Who(world, ids)}");
    }

    /// <summary>
    /// The <c>removelimb</c> command.
    /// </summary>
    static string RemoveLimb(World world, List<string> args)
    {
        if (!RconTargets.Characters(world, args, living: null, out var seat, out var ids, out string error)) return $"error: {error}";
        if (args.Count > 1) return Usage("removelimb");

        string? part = args.Count == 1 ? args[0] : null;
        Apply(world, seat, new DebugRemoveLimb(ids, part) { Tick = world.Tick });
        return $"removed {part ?? "every limb"} on {Who(world, ids)}";
    }

    /// <summary>
    /// The <c>strip</c> command.
    /// </summary>
    static string Strip(World world, List<string> args)
    {
        bool backpack = RconTargets.TakeFlag(args, "--backpack");
        if (!RconTargets.Characters(world, args, living: null, out var seat, out var ids, out string error)) return $"error: {error}";
        if (args.Count > 0) return Usage("strip");

        Apply(world, seat, [.. ids.Select(id => new DebugStripItems(id, backpack) { Tick = world.Tick })]);
        return $"stripped {Who(world, ids)}{(backpack ? " (backpacks)" : "")}";
    }

    /// <summary>
    /// The <c>tp</c> command.
    /// </summary>
    static string Teleport(World world, PopulationData data, List<string> args)
    {
        if (!RconTargets.Characters(world, args, living: null, out var seat, out var ids, out string error)) return $"error: {error}";
        if (!RconTargets.Position(world, data, args, out var at, out string place, out error)) return $"error: {error}";

        Apply(world, seat, new DebugTeleport(ids, at) { Tick = world.Tick });

        // The teleport lines them up 10 apart along x from the point, skipping a character the seat may not order.
        float reach = 10 * ids.Count + 1;
        int moved = ids.Count(id => world.Characters.IsAlive(id) && Flat(world.Characters.Previous[id.Slot].Position, at) <= reach);
        if (moved == 0) return $"error: nobody was moved to {place}";

        return moved == ids.Count ? $"teleported {Who(world, ids)} to {place}" : $"teleported {moved} of {ids.Count} to {place}";
    }

    /// <summary>
    /// The <c>give</c> command: each target gets the items.
    /// </summary>
    static string Give(World world, PopulationData data, List<string> args)
    {
        bool equip = RconTargets.TakeFlag(args, "--equip");
        IReadOnlyList<string> rest = args;
        var exact = DebugMenu.TakeGrade(ref rest);
        args = [.. rest];
        if (!RconTargets.Characters(world, args, living: null, out var seat, out var ids, out string error)) return $"error: {error}";

        int quantity = 1, quality = 0;
        if (args.Count is < 1 or > 3
            || (args.Count > 1 && !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out quantity))
            || (args.Count > 2 && !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out quality)))
            return Usage("give");
        if (DebugRecords.Find(data.Db, args[0], character: false) is not { } item) return $"error: no item record matches '{args[0]}'";

        quantity = DebugGiveItem.ClampQuantity(quantity);
        quality = DebugGiveItem.ClampQuality(quality);
        int before = Units(world, ids, item.StringId);
        Apply(world, seat, [.. ids.Select(id => new DebugGiveItem(id, item.StringId, quantity, quality)
        {
            Tick = world.Tick,
            Equip = equip,
            Exact = exact,
        })]);

        int given = Units(world, ids, item.StringId) - before;
        if (given <= 0) return $"error: no {item.Name} went into the inventory (the faction log says why: dropped, or no room)";

        return $"gave {given} x {item.Name} to {Who(world, ids)}";
    }

    /// <summary>
    /// The <c>bounties</c> command.
    /// </summary>
    static string Bounties(World world, List<string> args)
    {
        if (!RconTargets.Characters(world, args, living: null, out var seat, out var ids, out string error)) return $"error: {error}";
        if (args.Count > 0) return Usage("clear-bounties");

        Apply(world, seat, new DebugClearBounties(ids) { Tick = world.Tick });
        return $"bounties cleared on {Who(world, ids)}";
    }

    #endregion

    #region Factions

    /// <summary>
    /// The <c>recruit</c> command: refused with the game's own reason when the character can't join.
    /// </summary>
    static string Recruit(World world, PopulationData data, List<string> args)
    {
        if (!RconTargets.TakeOption(args, "--id", out string? idText, out string error)) return $"error: {error}";
        if (args.Count != 1 || idText is null) return Usage("recruit");
        if (!RconTargets.Seat(world, args[0], out var seat, out error)) return $"error: {error}";

        var lookup = new List<string> { "--id", idText };
        if (!RconTargets.Characters(world, lookup, living: true, out _, out var ids, out error)) return $"error: {error}";
        if (DialogueSystem.RecruitRefusal(world, data, ids[0], seat) is { } refusal) return $"error: {refusal}";

        string name = RconTargets.Name(world, ids[0]);
        Apply(world, seat, new DebugRecruit(ids[0]) { Tick = world.Tick });
        return $"{name} joined {seat.Name}'s faction";
    }

    /// <summary>
    /// The <c>money</c> command: the purse after the change.
    /// </summary>
    static string Money(World world, List<string> args)
    {
        if (args.Count is < 1 or > 2) return Usage("money");
        if (!RconTargets.Seat(world, args[0], out var seat, out string error)) return $"error: {error}";

        var faction = seat.Faction;
        if (args.Count == 1) return $"{seat.Name}'s faction has {faction.Money} cats";
        if (!long.TryParse(args[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long delta)) return Usage("money");

        Apply(world, seat, new DebugMoney(delta) { Tick = world.Tick });
        return $"{seat.Name}'s faction now has {faction.Money} cats";
    }

    /// <summary>
    /// The <c>research</c> command, aimed at the player's faction by index (<see cref="DebugResearch.Faction"/>).
    /// </summary>
    static string Research(World world, PopulationData data, List<string> args)
    {
        bool forget = RconTargets.TakeFlag(args, "--forget");
        if (args.Count != 2) return Usage("research");
        if (!RconTargets.Seat(world, args[0], out var seat, out string error)) return $"error: {error}";

        int faction = seat.Faction.Index;
        string what = args[1].ToLowerInvariant();
        if (what is "all" or "reset")
        {
            var action = what == "all" ? DebugResearchAction.UnlockAll : DebugResearchAction.ResetAll;
            Apply(world, seat, new DebugResearch(action, null, faction) { Tick = world.Tick });
            return what == "all" ? $"every research finished for {seat.Name}'s faction" : $"research reset for {seat.Name}'s faction";
        }

        if (DebugRecords.Find(data.Db, args[1], t => t == FcsRecordType.Research) is not { } tech) return $"error: no research matches '{args[1]}'";

        var single = forget ? DebugResearchAction.Forget : DebugResearchAction.Unlock;
        Apply(world, seat, new DebugResearch(single, tech.StringId, faction) { Tick = world.Tick });
        return $"{(forget ? "forgot" : "unlocked")} {tech.Name} for {seat.Name}'s faction";
    }

    /// <summary>
    /// The <c>clearcorpses</c> command (<see cref="DebugCheats.ClearCorpsesOperator"/>).
    /// </summary>
    static string ClearCorpses(World world, List<string> args)
    {
        Vector2? at = null;
        float radius = 0;
        if (args.Count == 3)
        {
            if (!RconTargets.Number(args[0], out radius) || radius <= 0
                || !RconTargets.Number(args[1], out float x) || !RconTargets.Number(args[2], out float z))
                return Usage("clearcorpses");

            at = new Vector2(x, z);
        }
        else if (args.Count != 0)
        {
            return Usage("clearcorpses");
        }

        var (corpses, limbs) = DebugCheats.ClearCorpsesOperator(world, new DebugClearCorpses(at, radius) { Tick = world.Tick });
        return $"cleared {corpses} corpse(s) and {limbs} severed limb(s)";
    }

    /// <summary>
    /// The <c>clearitems</c> command (<see cref="DebugCheats.ClearItemsOperator"/>).
    /// </summary>
    static string ClearItems(World world, PopulationData data, List<string> args)
    {
        if (!RconTargets.TakeOption(args, "--radius", out string? radiusText, out string error)) return $"error: {error}";

        if (radiusText is null && args.Count == 0)
        {
            int all = DebugCheats.ClearItemsOperator(world, new DebugClearItems { Tick = world.Tick });
            return $"cleared {all} dropped item(s)";
        }

        if (radiusText is null)
        {
            if (args.Count < 2) return Usage("clearitems");

            radiusText = args[0];
            args.RemoveAt(0);
        }

        if (!RconTargets.Number(radiusText, out float radius) || radius <= 0) return Usage("clearitems");
        if (!RconTargets.Position(world, data, args, out var pos, out string label, out error)) return $"error: {error}";

        int items = DebugCheats.ClearItemsOperator(world, new DebugClearItems(new Vector2(pos.X, pos.Z), radius) { Tick = world.Tick });
        return string.Create(CultureInfo.InvariantCulture, $"cleared {items} dropped item(s) within {radius:0.#} m of {label}");
    }

    /// <summary>
    /// The <c>cheat</c> command: one of the F10 menu's faction switches for the player's faction. Not Move instantly: a client takes it only from an
    /// admin's session (<c>PlayerInterface.InstantMove</c>), so for anyone else it would do nothing.
    /// </summary>
    static string Switch(World world, List<string> args)
    {
        bool animals = RconTargets.TakeFlag(args, "--animals");
        if (!RconTargets.TakeOption(args, "--radius", out string? radiusText, out string error)) return $"error: {error}";

        float radius = 30;
        if (radiusText is not null && (!RconTargets.Number(radiusText, out radius) || radius <= 0)) return Usage("cheat");
        if (args.Count != 3 || args[2].ToLowerInvariant() is not ("on" or "off")) return Usage("cheat");
        if (!RconTargets.Seat(world, args[0], out var seat, out error)) return $"error: {error}";

        bool on = args[2].Equals("on", StringComparison.OrdinalIgnoreCase);
        string name = args[1].ToLowerInvariant();
        DebugCommand? command = name switch
        {
            "stats1000" => new DebugStats1000(on) { Tick = world.Tick },
            "autoheal" => new DebugAutoHeal(on) { Tick = world.Tick },
            "gigachad" => new DebugGigachadmode(on) { Tick = world.Tick },
            "onepunch" => new DebugOnePunch(on) { Tick = world.Tick },
            "nostumble" => new DebugNoStumble(on) { Tick = world.Tick },
            "guard" => new DebugGuard(on, radius, animals) { Tick = world.Tick },
            "hidename" => new DebugHideName(on) { Tick = world.Tick },
            "controlnpcs" => new DebugControlNpcs(on) { Tick = world.Tick },
            _ => null,
        };
        if (command is null) return Usage("cheat");

        Apply(world, seat, command);
        return $"{name} {(on ? "on" : "off")} for {seat.Name}'s faction";
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Applies <paramref name="commands"/> at once as <paramref name="seat"/>'s (seat 0, the world's own, for a character of no human faction).
    /// </summary>
    internal static void Apply(World world, PlayerSeat? seat, params SimCommand[] commands) =>
        world.ApplyOperatorCommands([.. commands.Select(c => c with { Seat = seat?.Id ?? 0 })]);

    /// <summary>
    /// How many units of item record <paramref name="record"/> the characters carry.
    /// </summary>
    static int Units(World world, List<CharacterId> ids, string record) =>
        ids.Sum(id => world.Characters.Cold(id.Slot)?.Inventory?.Items.Where(i => i.Record == record).Sum(i => i.Quantity) ?? 0);

    /// <summary>
    /// The distance of <paramref name="a"/> and <paramref name="b"/> on the ground plane.
    /// </summary>
    static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z));

    /// <summary>
    /// The characters for a reply: one by name, more by count.
    /// </summary>
    static string Who(World world, List<CharacterId> ids) => ids.Count == 1 ? RconTargets.Name(world, ids[0]) : $"{ids.Count} characters";

    /// <summary>
    /// The usage line of the cheat <paramref name="name"/>.
    /// </summary>
    static string Usage(string name) => $"usage: {Array.Find(HelpEntries, e => e.Name == name).Usage}";

    #endregion
}
