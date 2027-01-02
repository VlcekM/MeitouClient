using System.Globalization;
using System.Numerics;
using System.Text;
using Meitou.Data.Fcs;
using Meitou.Game.Host;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Session;
using Meitou.Simulation.Towns;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// RCON's edits of the world as a whole (docs/dedicated-server.md "RCON"): spawns, blasts, faction relations, the damage multiplier, the clock and
/// its speed, property ownership, player buildings and clan restarts. Applied at once (<see cref="RconCheats.Apply"/>), also while paused; the speed
/// holds until set back to <c>auto</c>. Always called on the frame thread.
/// </summary>
/// <param name="scope">The loaded world and its data; null while none is.</param>
/// <param name="clock">The session's game clock.</param>
/// <param name="clockPolicy">The server's clock policy (null: no speed override).</param>
/// <param name="ground">The terrain height at X Z, for buildings.</param>
/// <param name="weather">Forces the simulation's weather (<c>DevConsoleHost.ForceSimWeather</c>): null when done, else why not.</param>
sealed class RconWorldEdits(Func<(World World, PopulationData Data)?> scope, Func<GameClock> clock, ServerClockPolicy? clockPolicy,
    Func<float, float, float> ground, Func<string, string?> weather)
{
    #region Dispatch

    /// <summary>
    /// Help lines for the world edits, in display order.
    /// </summary>
    public static readonly (string Name, string Usage, string Summary)[] HelpEntries =
    [
        ("raids", "raids", "list active, withdrawing and queued raids with ids and server capacity"),
        ("raidcatalog", "raidcatalog [filter]", "list hostile campaigns and their issuing factions for raidqueue"),
        ("raidqueue", "raidqueue <faction-id> <campaign-id> <town-number> [hours]", "schedule a raid on an outpost from towns"),
        ("raidcancel", "raidcancel <id|all>", "recall active raids or remove waiting requests"),
        ("raidcleanup", "raidcleanup [--dry-run]", "remove safe released raid reinforcements or preview the counts"),
        ("spawn", "spawn \"<record>\" <place> [--count <n>] [--faction <id|name|hostile> | --player <p>]",
            "spawn a character, animal or squad template: in the record's own faction by default, hostile ones attack, --player's join that player"),
        ("drop", "drop \"<item>\" <place> [--qty <n>] [--quality <n>]", "lay items on the ground (quantity 1-1000, quality 0-100)"),
        ("containers", "containers <place> [--radius <m>]", "list up to 50 containers within the radius (default 50 m): id, name, owner, distance"),
        ("put", "put <container id> \"<item>\" [--qty <n>]", "put items into a container (ids from 'containers')"),
        ("explode", "explode <x> <z> | <town> | @<player> [--level <1-5|name>]", "a debug blast hitting everyone around the point"),
        ("relation", "relation <faction> <other|all> [value]", "show two factions' relation, or set it both ways (-100 to 100)"),
        ("calm", "calm <town> | calm <faction> <other>", "clear temporary hostility (TEMP_ENEMY), long-term grudge memory, mutual bounties and active brawls between non-hostile NPCs in a town or between two factions"),
        ("damagemult", "damagemult <0-100>", "the global damage multiplier"),
        ("weather-sim", "weather-sim <none|dust|acid|off>", "what the simulation reads as the weather everywhere; off: the schedule's"),
        ("time", "time <hh:mm> | +<hours>", "move the clock forward to the next hh:mm, or by hours"),
        ("speed", "speed <pause|0.25-10|auto>", "hold the game speed over every vote and the empty-server pause; auto gives it back"),
        ("towns", "towns [text]", "list towns and outposts (no nest markers), or those whose name holds the text: number, name, owner, position"),
        ("buildings",
            "buildings <place> [--radius <m>] [--children] [--filter <text>] | buildings --player <player|clan> [--children] [--filter <text>]",
            "list up to 50 buildings in a town/outpost, within --radius (default 50 m) of a place, or owned by a player/clan"),
        ("property", "property <outpost number|name|building id> <player>", "give an outpost, house or building to a player's faction"),
        ("reclaim", "reclaim <house id> | --player <player|clan> [town] [--list | --now]",
            "reclaim town houses for their towns by eminent domain: the town pays the holder after the server's notice, or at once with --now "
            + "(also finishes pending town reclaims); --list only lists them"),
        ("ruin", "ruin <house id>", "make a town house no player holds a ruin again (reclaim it first)"),
        ("respawnvendor", "respawnvendor <town>|--all [--squads]",
            "town shops without their vendor get the new one now instead of waiting (vendorRespawn); a wiped shop at the town's next load; "
            + "--all: every town; --squads: also rebuild missing NPC shop squads"),
        ("build", "build \"<building>\" <x> <z> --player <p> [--yaw <deg>]", "place a finished building owned by a player's faction"),
        ("dismantle", "dismantle <building id> | --all [--player <player|clan>] | <place> --radius <m> [--player <player|clan>]",
            "dismantle one building (refund to ground), or all / in-radius player buildings (ingredients go to a claimable faction stash)"),
        ("unbuild", "unbuild <building id>", "remove a player-built building and what is mounted in it, without refund"),
        ("restartclan", "restartclan <player>", "restart a player in a new clan; a clan they were alone in dies and is dissolved"),
    ];

    /// <summary>
    /// Runs <paramref name="cmd"/> when it is a world edit: false for any other command.
    /// </summary>
    public bool TryRun(string cmd, List<string> args, out string reply)
    {
        reply = "";
        if (!Array.Exists(HelpEntries, e => e.Name == cmd)) return false;

        reply = cmd switch
        {
            "time" => Time(args),
            "speed" => Speed(args),
            "weather-sim" => Weather(args),
            _ => scope() is { } s ? Run(s.World, s.Data, cmd, args) : "error: no world is loaded",
        };
        return true;
    }

    /// <summary>
    /// The world edit <paramref name="cmd"/> on the loaded world.
    /// </summary>
    string Run(World world, PopulationData data, string cmd, List<string> args) => cmd switch
    {
        "raids" or "raidcatalog" or "raidqueue" or "raidcancel" or "raidcleanup" => RconRaids.Run(world, cmd, args),
        "spawn" => Spawn(world, data, args),
        "drop" => Drop(world, data, args),
        "containers" => Containers(world, data, args),
        "put" => Put(world, data, args),
        "explode" => Explode(world, data, args),
        "relation" => Relation(world, data, args),
        "calm" => Calm(world, data, args),
        "damagemult" => DamageMultiplier(world, args),
        "towns" => Towns(world, data, args),
        "buildings" => Buildings(world, data, args),
        "property" => Property(world, data, args),
        "reclaim" => Reclaim(world, data, args),
        "ruin" => Ruin(world, args),
        "respawnvendor" => RespawnVendor(world, data, args),
        "build" => Build(world, data, args),
        "dismantle" => Dismantle(world, data, args),
        "unbuild" => Unbuild(world, args),
        "restartclan" => RestartClan(world, args),
        _ => $"unknown command '{cmd}'",
    };

    #endregion

    #region World

    /// <summary>
    /// The <c>spawn</c> command: one character, or <c>--count</c> of them (a squad template makes that many squads); with <c>--player</c> they join
    /// that player's squads, given as their seat with the <c>player</c> faction (<see cref="DebugSpawn.Faction"/>).
    /// </summary>
    static string Spawn(World world, PopulationData data, List<string> args)
    {
        if (!RconTargets.TakeOption(args, "--count", out string? countText, out string error)
            || !RconTargets.TakeOption(args, "--faction", out string? faction, out error)
            || !RconTargets.TakeOption(args, "--player", out string? player, out error))
            return $"error: {error}";

        int count = 1;
        if (countText is not null && (!int.TryParse(countText, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count < 1))
            return Usage("spawn");
        if (args.Count < 2 || (player is not null && faction is not null)) return Usage("spawn");

        PlayerSeat? seat = null;
        if (player is not null && !RconTargets.Seat(world, player, out seat, out error)) return $"error: {error}";
        if (seat is not null) faction = "player";
        if (DebugRecords.Find(data.Db, args[0], IsSpawnable) is not { } record) return $"error: no character or squad record matches '{args[0]}'";

        args.RemoveAt(0);
        if (!RconTargets.Position(world, data, args, out var at, out string place, out error)) return $"error: {error}";

        var point = new Vector2(at.X, at.Z);
        bool hostile = string.Equals(faction, DebugSpawn.HostileFaction, StringComparison.OrdinalIgnoreCase);
        SimCommand spawn = count == 1 && record.Type != FcsRecordType.SquadTemplate
            ? new DebugSpawn(record.StringId, point, faction) { Tick = world.Tick, Aggro = hostile }
            : new DebugSpawnSquad(record.StringId, point, faction, count) { Tick = world.Tick, Aggro = hostile };
        RconCheats.Apply(world, seat, spawn);
        string whose = seat is null ? "" : $" for {seat.Name}'s faction";
        return $"spawned {Math.Min(count, DebugSpawnSquad.MaxCount)} x {record.Name} at {place}{whose}";
    }

    /// <summary>
    /// The <c>drop</c> command (<see cref="DebugPlaceItem"/>): on the ground at the place, or on the floor a character stands on.
    /// </summary>
    string Drop(World world, PopulationData data, List<string> args)
    {
        if (!Counts(args, out int quantity, out int? quality, out string error)) return $"error: {error}";
        if (args.Count < 2) return Usage("drop");
        if (DebugRecords.Find(data.Db, args[0], character: false) is not { } item) return $"error: no item record matches '{args[0]}'";

        args.RemoveAt(0);
        if (!RconTargets.Position(world, data, args, out var at, out string place, out error)) return $"error: {error}";

        var spot = at with { Y = MathF.Max(at.Y, ground(at.X, at.Z)) };
        RconCheats.Apply(world, null, new DebugPlaceItem(item.StringId, quantity, spot, 0) { Tick = world.Tick, Quality = quality });
        return $"dropped {quantity} x {item.Name} at {place}";
    }

    /// <summary>
    /// Takes <c>--qty &lt;n&gt;</c> (1 without it, cut to 1-1000) and <c>--quality &lt;n&gt;</c> (null without it, cut to 0-100) out of
    /// <paramref name="args"/>.
    /// </summary>
    static bool Counts(List<string> args, out int quantity, out int? quality, out string error)
    {
        quantity = 1;
        quality = null;
        if (!RconTargets.TakeOption(args, "--qty", out string? qtyText, out error)
            || !RconTargets.TakeOption(args, "--quality", out string? qualityText, out error))
            return false;

        if (qtyText is not null && !int.TryParse(qtyText, NumberStyles.None, CultureInfo.InvariantCulture, out quantity))
        {
            error = "--qty needs a whole number";
            return false;
        }

        if (qualityText is not null)
        {
            if (!int.TryParse(qualityText, NumberStyles.None, CultureInfo.InvariantCulture, out int graded))
            {
                error = "--quality needs a whole number";
                return false;
            }

            quality = DebugGiveItem.ClampQuality(graded);
        }

        quantity = DebugGiveItem.ClampQuantity(quantity);
        return true;
    }

    /// <summary>
    /// The <c>containers</c> command: the container fixtures round a place, nearest first.
    /// </summary>
    static string Containers(World world, PopulationData data, List<string> args)
    {
        if (!RconTargets.TakeOption(args, "--radius", out string? radiusText, out string error)) return $"error: {error}";

        float radius = 50;
        if (radiusText is not null && (!RconTargets.Number(radiusText, out radius) || radius <= 0)) return Usage("containers");
        if (!RconTargets.Position(world, data, args, out var at, out string place, out error)) return $"error: {error}";

        var near = world.Fixtures.All
            .Where(f => f.Contents is not null)
            .Select(f => (Fixture: f, Distance: Vector2.Distance(new Vector2(f.Position.X, f.Position.Z), new Vector2(at.X, at.Z))))
            .Where(f => f.Distance <= radius)
            .OrderBy(f => f.Distance)
            .Take(50)
            .ToList();
        if (near.Count == 0) return string.Create(CultureInfo.InvariantCulture, $"no containers within {radius:0} m of {place}");

        var sb = new StringBuilder();
        foreach (var (fixture, distance) in near) sb.AppendLine(ContainerLine(world, data, fixture, distance));
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// One <c>containers</c> line: id, record name, owner and distance.
    /// </summary>
    static string ContainerLine(World world, PopulationData data, Simulation.Locks.Fixture fixture, float distance)
    {
        string name = data.Db.Find(fixture.RecordId)?.Name ?? fixture.RecordId;
        string owner = fixture.Owner >= 0 && fixture.Owner < data.Relations.Total ? data.Relations.Record(fixture.Owner).Name : "nobody";
        return string.Create(CultureInfo.InvariantCulture, $"{fixture.Id}  {name}  {owner}  {distance:0} m");
    }

    /// <summary>
    /// The <c>put</c> command (<see cref="DebugPutItem"/>): the reply counts the units that went in.
    /// </summary>
    static string Put(World world, PopulationData data, List<string> args)
    {
        if (!Counts(args, out int quantity, out _, out string error)) return $"error: {error}";
        if (args.Count != 2) return Usage("put");
        if (world.Fixtures.Find(args[0]) is not { Contents: { } box }) return $"error: no container '{args[0]}'";
        if (DebugRecords.Find(data.Db, args[1], character: false) is not { } item) return $"error: no item record matches '{args[1]}'";

        int before = box.Items.Where(i => i.Record == item.StringId).Sum(i => i.Quantity);
        RconCheats.Apply(world, null, new DebugPutItem(args[0], item.StringId, quantity) { Tick = world.Tick });

        int put = box.Items.Where(i => i.Record == item.StringId).Sum(i => i.Quantity) - before;
        return put > 0 ? $"put {put} x {item.Name} into {args[0]}" : $"error: no {item.Name} fit into {args[0]}";
    }

    /// <summary>
    /// The <c>explode</c> command: the blast spares nobody (no player's squad is the operator's own).
    /// </summary>
    static string Explode(World world, PopulationData data, List<string> args)
    {
        if (!RconTargets.TakeOption(args, "--level", out string? levelText, out string error)) return $"error: {error}";

        int level = ExplodeLevels.Normal;
        if (levelText is not null && !ExplodeLevels.TryParse(levelText, out level)) return Usage("explode");
        if (!RconTargets.Position(world, data, args, out var at, out string place, out error)) return $"error: {error}";

        var (radius, force, damage) = ExplodeLevels.Values(level, click: false);
        var blast = new DebugExplode(new Vector2(at.X, at.Z), radius, force, damage, Squad: true, Level: level) { Tick = world.Tick };
        RconCheats.Apply(world, null, blast);
        return $"{ExplodeLevels.Label(level)} blast at {place}";
    }

    /// <summary>
    /// The <c>relation</c> command: shows two factions' relation both ways, or sets it (every other faction's with <c>all</c>).
    /// </summary>
    static string Relation(World world, PopulationData data, List<string> args)
    {
        if (args.Count is < 2 or > 3) return Usage("relation");

        var relations = data.Relations;
        int a = relations.Find(args[0]);
        bool all = args[1].Equals("all", StringComparison.OrdinalIgnoreCase);
        int b = all ? -1 : relations.Find(args[1]);
        if (a < 0) return $"error: no faction '{args[0]}'";
        if (!all && b < 0) return $"error: no faction '{args[1]}'";

        var inv = CultureInfo.InvariantCulture;
        if (args.Count == 2)
        {
            if (all) return "error: all needs a value to set";
            return $"{relations.Record(a).Name} -> {relations.Record(b).Name}: {relations.Get(a, b).ToString("0.#", inv)}, "
                + $"back: {relations.Get(b, a).ToString("0.#", inv)}";
        }

        if (!RconTargets.Number(args[2], out float value) || value is < -100 or > 100) return "error: the value is a number from -100 to 100";

        RconCheats.Apply(world, null, new DebugSetRelation(a, all ? null : b, value) { Tick = world.Tick });
        return $"{relations.Record(a).Name} and {(all ? "every faction" : relations.Record(b).Name)}: {value.ToString("0.#", inv)}";
    }

    /// <summary>
    /// The <c>calm</c> command (<see cref="DialogueSystem.CalmTown"/>, <see cref="DialogueSystem.CalmFactions"/>): clears temporary hostility
    /// (<c>TEMP_ENEMY</c>), long-term grudge memory, mutual bounties and active brawls between non-hostile NPCs in a town or between two factions.
    /// </summary>
    static string Calm(World world, PopulationData data, List<string> args)
    {
        if (args.Count is < 1 or > 2) return Usage("calm");
        if (world.SystemOf<DialogueSystem>() is not { } talk) return "error: the world has no dialogue system";

        if (args.Count == 1)
        {
            if (PlacedTown(world, data, args, out string error) is not { } town) return $"error: {error}";

            int calmed = 0;
            world.RunOperatorStep(() => calmed = talk.CalmTown(world, town.Index));
            return $"calmed {town.Town.Name} ({calmed} squad memory pass(es))";
        }

        var relations = data.Relations;
        int a = relations.Find(args[0]), b = relations.Find(args[1]);
        if (a < 0) return $"error: no faction '{args[0]}'";
        if (b < 0) return $"error: no faction '{args[1]}'";
        if (a == b) return "error: the two factions must differ";

        int count = 0;
        world.RunOperatorStep(() => count = talk.CalmFactions(world, a, b));
        return $"calmed {relations.Record(a).Name} and {relations.Record(b).Name} ({count} squad(s))";
    }

    /// <summary>
    /// The <c>damagemult</c> command.
    /// </summary>
    static string DamageMultiplier(World world, List<string> args)
    {
        if (args.Count != 1 || !RconTargets.Number(args[0], out float multiplier) || multiplier is < 0 or > 100) return Usage("damagemult");

        RconCheats.Apply(world, null, new DebugDamageMultiplier(multiplier) { Tick = world.Tick });
        return string.Create(CultureInfo.InvariantCulture, $"damage x{multiplier:0.##} (crossbows when next equipped)");
    }

    /// <summary>
    /// The <c>weather-sim</c> command.
    /// </summary>
    string Weather(List<string> args)
    {
        if (args.Count != 1) return Usage("weather-sim");

        return weather(args[0]) is { } error ? $"error: {error}" : $"simulation weather: {args[0]}";
    }

    /// <summary>
    /// Whether records of <paramref name="type"/> are what <c>spawn</c> makes.
    /// </summary>
    static bool IsSpawnable(FcsRecordType type) =>
        type is FcsRecordType.Character or FcsRecordType.AnimalCharacter or FcsRecordType.SquadTemplate;

    #endregion

    #region Clock

    /// <summary>
    /// The <c>time</c> command: only forward, so nothing stamped with game hours sees time run back.
    /// </summary>
    string Time(List<string> args)
    {
        if (args.Count != 1 || Hours(clock(), args[0]) is not { } hours) return Usage("time");

        var c = clock();
        c.SetTotalHours(c.TotalHours + hours);
        return $"day {c.Day} {c.TimeText}";
    }

    /// <summary>
    /// The game hours <paramref name="text"/> moves the clock on by: <c>+&lt;hours&gt;</c>, or up to the next <c>hh:mm</c>; null when invalid.
    /// </summary>
    static double? Hours(GameClock clock, string text)
    {
        if (text.StartsWith('+')) return RconTargets.Number(text[1..], out float plus) && plus > 0 ? plus : null;

        string[] parts = text.Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int hour) || hour > 23
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minute) || minute > 59)
            return null;

        double target = hour + minute / 60.0;
        return ((target - clock.HourOfDay) % 24 + 24) % 24;
    }

    /// <summary>
    /// The <c>speed</c> command: sets or lets go of the operator's clock (<see cref="ServerClockPolicy.Operator"/>).
    /// </summary>
    string Speed(List<string> args)
    {
        if (clockPolicy is null) return "error: the server's clock is not running";
        if (args.Count != 1) return Usage("speed");

        string word = args[0].ToLowerInvariant();
        if (word == "auto")
        {
            clockPolicy.Operator = null;
            return "speed: back to the players' votes";
        }

        if (word == "pause")
        {
            clockPolicy.Operator = new PlayerSeat.ClockRequest(true, 1);
            return "speed: paused until 'speed auto'";
        }

        if (!RconTargets.Number(word, out float speed) || speed is < 0.25f or > 10) return Usage("speed");

        clockPolicy.Operator = new PlayerSeat.ClockRequest(false, speed);
        return string.Create(CultureInfo.InvariantCulture, $"speed: {speed:0.##}x until 'speed auto'");
    }

    #endregion

    #region Property

    /// <summary>
    /// The <c>towns</c> command (<see cref="TownReport.Entries"/>).
    /// </summary>
    static string Towns(World world, PopulationData data, List<string> args)
    {
        if (args.Count > 1) return Usage("towns");

        string text = args.Count == 1 ? args[0] : "";
        var towns = TownReport.Entries(world, data)
            .Where(TownReport.FindableByName)
            .Where(t => t.Name.Contains(text, StringComparison.OrdinalIgnoreCase));
        var sb = new StringBuilder();
        foreach (var town in towns)
        {
            string owner = town.Outpost is { } outpost ? FactionName(world, data, outpost.Owner) : "placed town";
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"{town.Number}  {town.Name}  {owner}  {town.Position.X:0}, {town.Position.Z:0}"));
        }

        return sb.Length > 0 ? sb.ToString().TrimEnd() : "no towns";
    }

    /// <summary>
    /// One row of the <c>buildings</c> listing.
    /// </summary>
    readonly record struct BuildingRow(string Id, string Name, int Owner, string State, string Town, Vector3 Position, float? Distance, string Extra);

    /// <summary>
    /// Filter settings parsed for <see cref="Buildings"/>.
    /// </summary>
    readonly record struct BuildingQuery(PlayerFaction? Owner, TownEntry? Town, Vector2? Centre, float Radius, bool Children, string Filter);

    /// <summary>
    /// The <c>buildings</c> command: up to 50 buildings in a town/outpost, within a radius of a place, or owned by a player/clan.
    /// </summary>
    static string Buildings(World world, PopulationData data, List<string> args)
    {
        const int limit = 50;
        if (!TryParseBuildingQuery(world, data, args, out var query, out string error)) return error;

        var rows = CollectBuildings(world, data, query);
        if (rows.Count == 0) return "no matching buildings";

        var sorted = query.Centre is not null
            ? rows.OrderBy(r => r.Distance ?? float.MaxValue).ThenBy(r => r.Id, StringComparer.Ordinal).ToList()
            : rows.OrderBy(r => r.Town, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.Id, StringComparer.Ordinal)
                .ToList();

        var sb = new StringBuilder();
        foreach (var row in sorted.Take(limit)) sb.AppendLine(BuildingLine(world, data, row));
        if (sorted.Count > limit)
            sb.AppendLine($"showing {limit} of {sorted.Count} buildings (narrow with --radius, --filter or omit --children)");

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Parses the options and target of the <c>buildings</c> command.
    /// </summary>
    static bool TryParseBuildingQuery(World world, PopulationData data, List<string> args, out BuildingQuery query, out string error)
    {
        query = default;
        if (!RconTargets.TakeOption(args, "--radius", out string? radiusText, out error)
            || !RconTargets.TakeOption(args, "--player", out string? player, out error)
            || !RconTargets.TakeOption(args, "--filter", out string? filter, out error))
        {
            error = $"error: {error}";
            return false;
        }

        bool children = RconTargets.TakeFlag(args, "--children");
        float radius = 50;
        if (radiusText is not null && (!RconTargets.Number(radiusText, out radius) || radius <= 0))
        {
            error = Usage("buildings");
            return false;
        }

        if (player is null && args.Count == 0)
        {
            error = Usage("buildings");
            return false;
        }

        PlayerFaction? owner = null;
        if (player is not null && !RconTargets.Faction(world, data, player, out owner, out error))
        {
            error = $"error: {error}";
            return false;
        }

        TownEntry? town = null;
        Vector2? centre = null;
        if (args.Count > 0)
        {
            bool isCoords = args.Count == 2 && RconTargets.Number(args[0], out _) && RconTargets.Number(args[1], out _);
            bool isAtPlayer = args.Count == 1 && args[0].StartsWith('@');
            if (!isCoords && !isAtPlayer && radiusText is null)
                town = TownReport.Find(world, data, string.Join(' ', args), out _);

            if (town is null)
            {
                if (!RconTargets.Position(world, data, args, out var at, out _, out error))
                {
                    error = $"error: {error}";
                    return false;
                }

                centre = new Vector2(at.X, at.Z);
            }
        }

        query = new BuildingQuery(owner, town, centre, radius, children, filter?.Trim() ?? "");
        return true;
    }

    /// <summary>
    /// Collects matching sites, owned town houses, and (for a placed town query) level buildings.
    /// </summary>
    static List<BuildingRow> CollectBuildings(World world, PopulationData data, BuildingQuery query)
    {
        var rows = new List<BuildingRow>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var childCounts = query.Children ? null : CountChildren(world.Buildings);

        foreach (var site in world.Buildings.All)
        {
            seen.Add(site.Id);
            if (!MatchesSite(world, site, query, out float? distance)) continue;

            string name = site.CustomName ?? (site.Name.Length > 0 ? site.Name : data.Db.Find(site.Record)?.Name ?? site.Record);
            if (!MatchesFilter(query.Filter, site.Id, site.Record, name)) continue;

            rows.Add(new BuildingRow(site.Id, name, site.Owner, SiteState(site), SiteTownName(world, data, site), site.Position, distance,
                SiteExtra(site, childCounts)));
        }

        AddTownHouses(world, data, query, seen, rows);
        if (query.Town?.Placed is { } placed) AddPlacedBuildings(world, data, placed, query, seen, rows);
        return rows;
    }

    /// <summary>
    /// Adds bought or owned town houses from <see cref="Simulation.Locks.FixtureRegistry.TownHouses"/> not already listed as sites.
    /// </summary>
    static void AddTownHouses(World world, PopulationData data, BuildingQuery query, HashSet<string> seen, List<BuildingRow> rows)
    {
        foreach (string key in world.Fixtures.TownHouses(world))
        {
            if (!seen.Add(key)) continue;

            int owner = world.Fixtures.PropertyOwner(key) ?? -1;
            if (query.Owner is not null && owner != query.Owner.Index) continue;
            if (world.Fixtures.PropertyPosition(key) is not { } pos) continue;

            int? siteIndex = world.Fixtures.TownSiteOf(world, key);
            if (query.Town is not null && (query.Town.Placed is not { } p || siteIndex != p.Index)) continue;
            if (!MatchesRadius(pos, query, out float? distance)) continue;

            string name = world.Fixtures.PropertyName(key) ?? key;
            if (!MatchesFilter(query.Filter, key, "", name)) continue;

            string town = siteIndex is { } idx && idx >= 0 && idx < data.Sites.Count ? data.Sites[idx].Town.Name : "";
            rows.Add(new BuildingRow(key, name, owner, "owned", town, pos, distance, "town-house"));
        }
    }

    /// <summary>
    /// Adds static level buildings when querying a placed town by name or number.
    /// </summary>
    static void AddPlacedBuildings(World world, PopulationData data, TownSite placed, BuildingQuery query, HashSet<string> seen,
        List<BuildingRow> rows)
    {
        int townFaction = data.FactionOfSite(placed.Index);
        foreach (var b in placed.Buildings)
        {
            if (!seen.Add(b.Key)) continue;

            int owner = world.Fixtures.OwnerNow(data, b, townFaction);
            if (query.Owner is not null && owner != query.Owner.Index) continue;
            if (!MatchesFilter(query.Filter, b.Key, b.BuildingId, b.Name)) continue;

            string state = world.Fixtures.IsDestroyed(b) ? "destroyed" : "level";
            rows.Add(new BuildingRow(b.Key, b.Name, owner, state, placed.Town.Name, b.Position, null, ""));
        }
    }

    /// <summary>
    /// Counts direct child sites (furniture, mounted turrets, wall subsections) per parent id.
    /// </summary>
    static Dictionary<string, int> CountChildren(BuildingRegistry reg)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var site in reg.All)
        {
            if (site.Container is { } container) counts[container] = counts.GetValueOrDefault(container) + 1;
            if (site.WallParent is { } wall && wall != site.Container) counts[wall] = counts.GetValueOrDefault(wall) + 1;
        }

        return counts;
    }

    /// <summary>
    /// Whether <paramref name="site"/> passes the owner, children, town and radius filters of <paramref name="query"/>.
    /// </summary>
    static bool MatchesSite(World world, BuildSite site, BuildingQuery query, out float? distance)
    {
        distance = null;
        if (query.Owner is not null && site.Owner != query.Owner.Index) return false;
        if (!query.Children && (site.Container is not null || site.WallParent is not null)) return false;

        if (query.Town is { Outpost: { } outpost } && TownLookup.MemberKey(world.Buildings, site) != outpost.Number) return false;
        if (query.Town is { Placed: { } placed })
        {
            bool inPlaced = site.TownSiteIndex == placed.Index
                || site.LevelTown == placed.Town
                || world.Fixtures.TownSiteOf(world, site.Id) == placed.Index;
            if (!inPlaced) return false;
        }

        return MatchesRadius(site.Position, query, out distance);
    }

    /// <summary>
    /// Whether <paramref name="pos"/> is within <see cref="BuildingQuery.Radius"/> of <see cref="BuildingQuery.Centre"/> when set.
    /// </summary>
    static bool MatchesRadius(Vector3 pos, BuildingQuery query, out float? distance)
    {
        distance = null;
        if (query.Centre is not { } centre) return true;

        float d = Vector2.Distance(new Vector2(pos.X, pos.Z), centre);
        if (d > query.Radius) return false;

        distance = d;
        return true;
    }

    /// <summary>
    /// Whether <paramref name="filter"/> is empty or appears in the building's id, record id or name (any case).
    /// </summary>
    static bool MatchesFilter(string filter, string id, string record, string name) =>
        filter.Length == 0
        || name.Contains(filter, StringComparison.OrdinalIgnoreCase)
        || id.Contains(filter, StringComparison.OrdinalIgnoreCase)
        || record.Contains(filter, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Short build state of <paramref name="site"/>.
    /// </summary>
    static string SiteState(BuildSite site)
    {
        string state = site.Ruined ? "ruined"
            : site.Destroyed ? "destroyed"
            : site.Complete ? "complete"
            : string.Create(CultureInfo.InvariantCulture, $"{(site.Target > 0 ? Math.Clamp((int)(site.Progress / site.Target * 100), 0, 99) : 0)}%");
        return site.Paused ? state + ",paused" : state;
    }

    /// <summary>
    /// The town or outpost name of <paramref name="site"/>, empty when in none.
    /// </summary>
    static string SiteTownName(World world, PopulationData data, BuildSite site)
    {
        if (TownLookup.MemberTown(world, site) is { } outpost) return outpost.Name;
        if (site.LevelTown is { } levelTown) return levelTown.Name;
        if (site.TownSiteIndex >= 0 && site.TownSiteIndex < data.Sites.Count) return data.Sites[site.TownSiteIndex].Town.Name;
        if (world.Fixtures.TownSiteOf(world, site.Id) is { } idx && idx >= 0 && idx < data.Sites.Count) return data.Sites[idx].Town.Name;
        return "";
    }

    /// <summary>
    /// Extra tags describing <paramref name="site"/>'s kind, parent or direct child count.
    /// </summary>
    static string SiteExtra(BuildSite site, Dictionary<string, int>? childCounts)
    {
        var tags = new List<string>(3);
        if (site.TownBuilt) tags.Add("town-built");
        else if (site.LevelPlacement is not null) tags.Add("level");

        if (site.WallParent is not null) tags.Add($"wall-part={site.WallParent}");
        if (site.Parent is not null) tags.Add($"in={site.Parent}");
        else if (site.MountedOn is not null) tags.Add($"mounted={site.MountedOn}");

        if (childCounts is not null && childCounts.TryGetValue(site.Id, out int count)) tags.Add($"children={count}");
        return string.Join(' ', tags);
    }

    /// <summary>
    /// Formats one <c>buildings</c> row.
    /// </summary>
    static string BuildingLine(World world, PopulationData data, BuildingRow row)
    {
        string owner = FactionName(world, data, row.Owner);
        string town = row.Town.Length > 0 ? $"  town={row.Town}" : "";
        string dist = row.Distance is { } d ? string.Create(CultureInfo.InvariantCulture, $"  {d:0} m") : "";
        string extra = row.Extra.Length > 0 ? $"  {row.Extra}" : "";
        return string.Create(CultureInfo.InvariantCulture,
            $"{row.Id}  {row.Name}  owner={owner}  {row.State}{town}  {row.Position.X:0}, {row.Position.Z:0}{dist}{extra}");
    }

    /// <summary>
    /// The <c>property</c> command (<see cref="PropertyTransfers.OperatorGive"/>).
    /// </summary>
    static string Property(World world, PopulationData data, List<string> args)
    {
        if (args.Count != 2) return Usage("property");
        if (!RconTargets.Seat(world, args[1], out var seat, out string error)) return $"error: {error}";
        if (PropertyTransfers.OperatorGive(world, data, args[0], seat.Faction.Index, out error) is not { } name) return $"error: {error}";

        return $"{name} now belongs to {seat.Name}'s faction";
    }

    /// <summary>
    /// The <c>reclaim</c> command (<see cref="HouseReclaims.OperatorReclaim"/>): one house by its building id, or every house a player's or clan's
    /// faction holds in towns no human faction owns, in one town when one is named.
    /// </summary>
    static string Reclaim(World world, PopulationData data, List<string> args)
    {
        if (!RconTargets.TakeOption(args, "--player", out string? player, out string error)) return $"error: {error}";

        bool list = RconTargets.TakeFlag(args, "--list");
        bool now = RconTargets.TakeFlag(args, "--now");
        if (list && now) return Usage("reclaim");
        if (player is null) return args.Count == 1 && !list ? ReclaimOne(world, data, args[0], now) : Usage("reclaim");
        if (!RconTargets.Faction(world, data, player, out var faction, out error)) return $"error: {error}";
        if (!HousesIn(world, data, faction, args, now, out var houses, out error)) return $"error: {error}";
        if (houses.Count == 0) return "no houses to reclaim";

        return list ? HouseLines(houses) : ReclaimAll(world, data, houses, now);
    }

    /// <summary>
    /// Reclaims the one house <paramref name="building"/>, immediately when <paramref name="now"/> is set.
    /// </summary>
    static string ReclaimOne(World world, PopulationData data, string building, bool now)
    {
        if (world.Players.Reclaims.OperatorReclaim(world, data, building, out string error, now) is not var (name, cost))
            return $"error: {error}";

        if (now) return string.Create(CultureInfo.InvariantCulture, $"reclaimed {name} now, paying c.{cost}");

        return string.Create(CultureInfo.InvariantCulture, $"reclaiming {name} in {world.ReclaimNoticeHours:0.#} game hours, paying c.{cost}");
    }

    /// <summary>
    /// The houses of <paramref name="faction"/> an operator may reclaim, only those of the town the rest of <paramref name="args"/> names when it
    /// names one.
    /// </summary>
    static bool HousesIn(World world, PopulationData data, PlayerFaction faction, List<string> args, bool includePending,
        out List<(string Building, string Name, long Cost)> houses, out string error)
    {
        houses = world.Players.Reclaims.OperatorReclaimable(world, data, faction.Index, includePending);
        error = "";
        if (args.Count == 0) return true;

        if (PlacedTown(world, data, args, out error) is not { } town) return false;

        houses.RemoveAll(h => world.Fixtures.TownSiteOf(world, h.Building) != town.Index);
        return true;
    }

    /// <summary>
    /// One line per house: its id, name and compensation.
    /// </summary>
    static string HouseLines(List<(string Building, string Name, long Cost)> houses)
    {
        var sb = new StringBuilder();
        foreach (var (building, name, cost) in houses) sb.AppendLine(CultureInfo.InvariantCulture, $"{building}  {name}  c.{cost}");

        sb.Append(CultureInfo.InvariantCulture, $"{houses.Count} houses, c.{houses.Sum(h => h.Cost)} in all");
        return sb.ToString();
    }

    /// <summary>
    /// Reclaims every house of <paramref name="houses"/>, one line each, immediately when <paramref name="now"/> is set.
    /// </summary>
    static string ReclaimAll(World world, PopulationData data, List<(string Building, string Name, long Cost)> houses, bool now)
    {
        var sb = new StringBuilder();
        foreach (var (building, _, _) in houses) sb.AppendLine(ReclaimOne(world, data, building, now));

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// The <c>ruin</c> command (<see cref="Simulation.Locks.FixtureRegistry.OperatorRuin"/>).
    /// </summary>
    static string Ruin(World world, List<string> args)
    {
        if (args.Count != 1) return Usage("ruin");

        string building = args[0];
        string? error = null;
        world.RunOperatorStep(() => error = world.Fixtures.OperatorRuin(world, building));
        return error is null ? $"{world.Fixtures.PropertyName(building) ?? building} is a ruin" : $"error: {error}";
    }

    /// <summary>
    /// The <c>respawnvendor</c> command (<see cref="PopulationSystem.HastenVendors"/>): one line per shop of the town that was without its vendor;
    /// with <c>--all</c> of every placed town (<see cref="RespawnAllVendors"/>).
    /// </summary>
    static string RespawnVendor(World world, PopulationData data, List<string> args)
    {
        bool all = RconTargets.TakeFlag(args, "--all");
        bool squads = RconTargets.TakeFlag(args, "--squads");
        if (all != (args.Count == 0)) return Usage("respawnvendor");
        if (!world.VendorRespawn) return "error: vendor respawn is off on this server (vendorRespawn)";
        if (world.SystemOf<PopulationSystem>() is not { } population) return "error: the world has no population";
        if (all) return RespawnAllVendors(world, data, population, squads);
        if (PlacedTown(world, data, args, out string error) is not { } town) return $"error: {error}";

        var sb = new StringBuilder();
        AppendRespawnedVendors(sb, world, data, population, town, squads, townNamed: false);
        return sb.Length == 0 ? $"no eligible vendor respawns in {town.Town.Name}" : sb.ToString().TrimEnd();
    }

    /// <summary>
    /// <c>respawnvendor --all</c>: every placed town the <c>towns</c> list names (<see cref="TownReport.Entries"/>), each shop's line led by its
    /// town's name.
    /// </summary>
    static string RespawnAllVendors(World world, PopulationData data, PopulationSystem population, bool squads)
    {
        var sb = new StringBuilder();
        foreach (var entry in TownReport.Entries(world, data))
        {
            if (entry.Placed is { } town) AppendRespawnedVendors(sb, world, data, population, town, squads, townNamed: true);
        }

        return sb.Length == 0 ? "no eligible vendor respawns in any town" : sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Cuts short the wait of each shop of <paramref name="town"/> without its vendor and adds its line: the shop squad's name and whether its
    /// vendor came now, after the town's name when <paramref name="townNamed"/>.
    /// </summary>
    static void AppendRespawnedVendors(StringBuilder sb, World world, PopulationData data, PopulationSystem population,
        TownSite town, bool squads, bool townNamed)
    {
        List<(string TemplateId, bool Now, bool Squad)> shops = [];
        world.RunOperatorStep(() => shops = population.HastenVendors(world, town.Index, squads));

        foreach (var (template, now, squad) in shops)
        {
            string name = data.Db.Find(template)?.Name ?? template;
            if (townNamed) name = $"{town.Town.Name}, {name}";
            string subject = squad ? "shop squad" : "vendor";
            sb.AppendLine(now ? $"{name}: new {subject} now" : $"{name}: {subject} queued for {town.Town.Name}'s next load");
        }
    }

    /// <summary>
    /// The placed town <paramref name="args"/> name (<see cref="TownReport.Find"/>); null, with the error, when none matches.
    /// </summary>
    static TownSite? PlacedTown(World world, PopulationData data, List<string> args, out string error)
    {
        string typed = string.Join(' ', args);
        var town = TownReport.Find(world, data, typed, out _)?.Placed;
        error = town is null ? $"no placed town matches '{typed}'" : "";
        return town;
    }

    /// <summary>
    /// The <c>build</c> command: a finished site owned by the player's faction, as the level editor places one
    /// (<see cref="DebugPlacePlayerBuildings"/>).
    /// </summary>
    string Build(World world, PopulationData data, List<string> args)
    {
        if (!RconTargets.TakeOption(args, "--player", out string? player, out string error)
            || !RconTargets.TakeOption(args, "--yaw", out string? yawText, out error))
            return $"error: {error}";

        float yaw = 0;
        if (player is null || args.Count != 3 || (yawText is not null && !RconTargets.Number(yawText, out yaw))) return Usage("build");
        if (!RconTargets.Number(args[1], out float x) || !RconTargets.Number(args[2], out float z)) return Usage("build");
        if (!RconTargets.Seat(world, player, out var seat, out error)) return $"error: {error}";
        if (DebugRecords.Find(data.Db, args[0], t => t == FcsRecordType.Building) is not { } record)
            return $"error: no building record matches '{args[0]}'";

        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw * MathF.PI / 180);
        var plan = new PlannedBuilding(record.StringId, new Vector3(x, ground(x, z), z), rotation);
        int sites = world.Buildings.Count;
        RconCheats.Apply(world, seat, new DebugPlacePlayerBuildings([plan]) { Tick = world.Tick });

        if (world.Buildings.Count <= sites) return $"error: {record.Name} was not placed";
        return string.Create(CultureInfo.InvariantCulture, $"built {record.Name} ({record.StringId}) at {x:0}, {z:0} for {seat.Name}'s faction");
    }

    /// <summary>
    /// The <c>dismantle</c> command: single player-built site (<see cref="ConstructionSystem.OperatorDismantle"/>, refund to ground), or bulk
    /// (<c>--all</c> or <c>--radius &lt;m&gt; &lt;place&gt;</c>, optional <c>--player</c>) via <see cref="ConstructionSystem.OperatorDismantleBulk"/>
    /// with refunded ingredients stored in each owner faction's claimable <see cref="DismantleStash"/>.
    /// </summary>
    static string Dismantle(World world, PopulationData data, List<string> args)
    {
        if (world.SystemOf<ConstructionSystem>() is not { } construction) return "error: construction system is not available";
        if (!RconTargets.TakeOption(args, "--radius", out string? radiusText, out string error)
            || !RconTargets.TakeOption(args, "--player", out string? player, out error))
            return $"error: {error}";

        bool all = RconTargets.TakeFlag(args, "--all");
        if (!all && radiusText is null && player is null)
        {
            if (args.Count != 1) return Usage("dismantle");
            if (construction.OperatorDismantle(world, args[0], out error) is not var (id, name, furniture)) return $"error: {error}";

            string extra = furniture > 0 ? $" ({furniture} furniture destroyed)" : "";
            return $"dismantled {name} ({id}){extra}";
        }

        if (all == (radiusText is not null)) return Usage("dismantle");

        PlayerFaction? owner = null;
        if (player is not null && !RconTargets.Faction(world, data, player, out owner, out error)) return $"error: {error}";

        Vector2? centre = null;
        float? radius = null;
        if (radiusText is not null)
        {
            if (!RconTargets.Number(radiusText, out float r) || r <= 0) return Usage("dismantle");
            if (!RconTargets.Position(world, data, args, out var at, out _, out error)) return $"error: {error}";

            centre = new Vector2(at.X, at.Z);
            radius = r;
        }
        else if (args.Count > 0) return Usage("dismantle");

        var result = construction.OperatorDismantleBulk(world, owner, centre, radius);
        if (result.Buildings == 0 && result.SkippedMounted == 0 && result.SkippedLeased == 0) return "no matching player buildings";

        var notes = new List<string>(4);
        if (result.FurnitureRemoved > 0) notes.Add($"{result.FurnitureRemoved} furniture destroyed");
        if (result.ItemsStashed > 0) notes.Add($"{result.ItemsStashed} ingredients stashed");
        if (result.SkippedLeased > 0) notes.Add($"{result.SkippedLeased} skipped (leased)");
        if (result.SkippedMounted > 0) notes.Add($"{result.SkippedMounted} skipped (mounted)");

        string detail = notes.Count > 0 ? $" ({string.Join(", ", notes)})" : "";
        return string.Create(CultureInfo.InvariantCulture,
            $"dismantled {result.Buildings} buildings across {result.FactionsAffected} factions{detail}");
    }

    /// <summary>
    /// The <c>unbuild</c> command (<see cref="DebugRemovePlayerBuilding"/>): only a player-built site, not a level building.
    /// </summary>
    static string Unbuild(World world, List<string> args)
    {
        if (args.Count != 1) return Usage("unbuild");
        if (world.Buildings.Find(args[0]) is not { LevelPlacement: null } site) return $"error: no player-built building '{args[0]}'";

        RconCheats.Apply(world, null, new DebugRemovePlayerBuilding(site.Id) { Tick = world.Tick });
        return world.Buildings.Find(site.Id) is null ? $"removed {site.Id}" : $"error: {site.Id} was not removed";
    }

    /// <summary>
    /// The <c>restartclan</c> command (<see cref="RestartClanCommand"/>, given as the player's seat): needs free clans and a player's seat.
    /// </summary>
    static string RestartClan(World world, List<string> args)
    {
        if (args.Count != 1) return Usage("restartclan");
        if (world.Players.Mode != PlayerMode.FreeClans) return "error: clans restart only in free clans mode";
        if (!RconTargets.Seat(world, args[0], out var seat, out string error)) return $"error: {error}";
        if (seat.Id == 0) return "error: the host's seat has no clan to restart";

        var old = seat.Faction;
        RconCheats.Apply(world, seat, new RestartClanCommand(old.Index, "") { Tick = world.Tick });
        return seat.Faction == old ? $"error: {seat.Name}'s clan did not restart" : $"{seat.Name} restarted in a new clan";
    }

    /// <summary>
    /// The name of faction <paramref name="index"/>: a human faction's label (<see cref="Simulation.Factions.ClanMembership.FactionLabel"/>), else
    /// the data's faction name; "nobody" for none.
    /// </summary>
    internal static string FactionName(World world, PopulationData data, int index)
    {
        if (world.Players.Of(index) is { } faction) return Simulation.Factions.ClanMembership.FactionLabel(data, faction);
        return index >= 0 && index < data.Relations.Total ? data.Relations.Record(index).Name : "nobody";
    }

    #endregion

    #region Helpers

    /// <summary>
    /// The usage line of the world edit <paramref name="name"/>.
    /// </summary>
    static string Usage(string name) => $"usage: {Array.Find(HelpEntries, e => e.Name == name).Usage}";

    #endregion
}
