using System.Globalization;
using System.Numerics;
using System.Text;
using Meitou.Data.Fcs;
using Meitou.Game.Host;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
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
        ("spawn", "spawn \"<record>\" <place> [--count <n>] [--faction <id|name|hostile> | --player <p>]",
            "spawn a character, animal or squad template: in the record's own faction by default, hostile ones attack, --player's join that player"),
        ("drop", "drop \"<item>\" <place> [--qty <n>] [--quality <n>]", "lay items on the ground (quantity 1-1000, quality 0-100)"),
        ("containers", "containers <place> [--radius <m>]", "list up to 50 containers within the radius (default 50 m): id, name, owner, distance"),
        ("put", "put <container id> \"<item>\" [--qty <n>]", "put items into a container (ids from 'containers')"),
        ("explode", "explode <x> <z> | <town> | @<player> [--level <1-5|name>]", "a debug blast hitting everyone around the point"),
        ("relation", "relation <faction> <other|all> [value]", "show two factions' relation, or set it both ways (-100 to 100)"),
        ("damagemult", "damagemult <0-100>", "the global damage multiplier"),
        ("weather-sim", "weather-sim <none|dust|acid|off>", "what the simulation reads as the weather everywhere; off: the schedule's"),
        ("time", "time <hh:mm> | +<hours>", "move the clock forward to the next hh:mm, or by hours"),
        ("speed", "speed <pause|0.25-10|auto>", "hold the game speed over every vote and the empty-server pause; auto gives it back"),
        ("towns", "towns [text]", "list towns and outposts (no nest markers), or those whose name holds the text: number, name, owner, position"),
        ("property", "property <outpost number|name|building id> <player>", "give an outpost, house or building to a player's faction"),
        ("reclaim", "reclaim <house id> | --player <player|clan> [town] [--list]",
            "reclaim town houses for their towns by eminent domain: the town pays the holder after the server's notice; --list only lists them"),
        ("ruin", "ruin <house id>", "make a town house no player holds a ruin again (reclaim it first)"),
        ("respawnvendor", "respawnvendor <town>|--all [--squads]",
            "town shops without their vendor get the new one now instead of after a day (vendorRespawn); a wiped shop at the town's next load; "
            + "--all: every town; --squads: also rebuild missing NPC shop squads"),
        ("build", "build \"<building>\" <x> <z> --player <p> [--yaw <deg>]", "place a finished building owned by a player's faction"),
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
        "spawn" => Spawn(world, data, args),
        "drop" => Drop(world, data, args),
        "containers" => Containers(world, data, args),
        "put" => Put(world, data, args),
        "explode" => Explode(world, data, args),
        "relation" => Relation(world, data, args),
        "damagemult" => DamageMultiplier(world, args),
        "towns" => Towns(world, data, args),
        "property" => Property(world, data, args),
        "reclaim" => Reclaim(world, data, args),
        "ruin" => Ruin(world, args),
        "respawnvendor" => RespawnVendor(world, data, args),
        "build" => Build(world, data, args),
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
            string owner = town.Outpost is { } outpost ? OwnerName(world, data, outpost.Owner) : "placed town";
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"{town.Number}  {town.Name}  {owner}  {town.Position.X:0}, {town.Position.Z:0}"));
        }

        return sb.Length > 0 ? sb.ToString().TrimEnd() : "no towns";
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
        if (player is null) return args.Count == 1 && !list ? ReclaimOne(world, data, args[0]) : Usage("reclaim");
        if (!RconTargets.Faction(world, data, player, out var faction, out error)) return $"error: {error}";
        if (!HousesIn(world, data, faction, args, out var houses, out error)) return $"error: {error}";
        if (houses.Count == 0) return "no houses to reclaim";

        return list ? HouseLines(houses) : ReclaimAll(world, data, houses);
    }

    /// <summary>
    /// Reclaims the one house <paramref name="building"/>.
    /// </summary>
    static string ReclaimOne(World world, PopulationData data, string building)
    {
        if (world.Players.Reclaims.OperatorReclaim(world, data, building, out string error) is not var (name, cost)) return $"error: {error}";

        return string.Create(CultureInfo.InvariantCulture, $"reclaiming {name} in {world.ReclaimNoticeHours:0.#} game hours, paying c.{cost}");
    }

    /// <summary>
    /// The houses of <paramref name="faction"/> an operator may reclaim, only those of the town the rest of <paramref name="args"/> names when it
    /// names one.
    /// </summary>
    static bool HousesIn(World world, PopulationData data, PlayerFaction faction, List<string> args,
        out List<(string Building, string Name, long Cost)> houses, out string error)
    {
        houses = world.Players.Reclaims.OperatorReclaimable(world, data, faction.Index);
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
    /// Reclaims every house of <paramref name="houses"/>, one line each.
    /// </summary>
    static string ReclaimAll(World world, PopulationData data, List<(string Building, string Name, long Cost)> houses)
    {
        var sb = new StringBuilder();
        foreach (var (building, _, _) in houses) sb.AppendLine(ReclaimOne(world, data, building));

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
    /// The name of the human faction at <paramref name="index"/>: its rename, else the data's; "nobody" for none.
    /// </summary>
    static string OwnerName(World world, PopulationData data, int index) =>
        world.Players.Of(index) is { } faction ? Simulation.Factions.ClanMembership.FactionLabel(data, faction) : "nobody";

    #endregion

    #region Helpers

    /// <summary>
    /// The usage line of the world edit <paramref name="name"/>.
    /// </summary>
    static string Usage(string name) => $"usage: {Array.Find(HelpEntries, e => e.Name == name).Usage}";

    #endregion
}
