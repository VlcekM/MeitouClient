using System.Globalization;
using System.Text;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Population;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// What a server rule's value is.
/// </summary>
enum ServerRuleKind
{
    /// <summary>
    /// Off or on.
    /// </summary>
    Switch,

    /// <summary>
    /// A number within the rule's range.
    /// </summary>
    Number,

    /// <summary>
    /// A text.
    /// </summary>
    Text,

    /// <summary>
    /// One of a fixed set of values (<see cref="ServerRule.Choices"/>).
    /// </summary>
    Choice,
}

/// <summary>
/// The players' modes a server rule does something in.
/// </summary>
enum ServerRuleScope
{
    /// <summary>
    /// Co-op and clans.
    /// </summary>
    Both,

    /// <summary>
    /// Clans only: the rule is about several human factions (or an offline one), and co-op has one, which the host plays.
    /// </summary>
    Clans,
}

/// <summary>
/// A server rule the Host game window sets (docs/replication.md "Server rules"): the dedicated server's launch option it passes, its kind and
/// range, the modes it does something in, and its caption and hint (English; translated where shown).
/// </summary>
/// <param name="Option">The server's launch option (<c>--vendor-respawn</c>).</param>
/// <param name="Kind">What its value is.</param>
/// <param name="Scope">The modes it does something in.</param>
/// <param name="Caption">Its name in the list.</param>
/// <param name="Hint">What it does, in a sentence.</param>
sealed record ServerRule(string Option, ServerRuleKind Kind, ServerRuleScope Scope, string Caption, string Hint)
{
    /// <summary>
    /// The least a number may be.
    /// </summary>
    public double Min { get; init; }

    /// <summary>
    /// The most a number may be.
    /// </summary>
    public double Max { get; init; }

    /// <summary>
    /// Whether a number must be whole (the server reads it as an integer).
    /// </summary>
    public bool Whole { get; init; }

    /// <summary>
    /// The numbers within the range the server refuses all the same (null: none).
    /// </summary>
    public Func<double, bool>? Refused { get; init; }

    /// <summary>
    /// The value the server plays by without the option, as the box shows it while empty (empty: nothing to show).
    /// </summary>
    public string Default { get; init; } = "";

    /// <summary>
    /// What a switch that is on adds to the server's command line; null: <see cref="Option"/> alone.
    /// </summary>
    public string[]? OnArguments { get; init; }

    /// <summary>
    /// For <see cref="ServerRuleKind.Choice"/>: the option values with their display labels (English; translated where shown).
    /// </summary>
    public IReadOnlyList<(string Value, string Label)>? Choices { get; init; }

    /// <summary>
    /// The rule's key in <see cref="MultiplayerSettings.Rules"/>, which is its key in <c>meitou.server.json</c>: the option in camelCase
    /// (<c>--vendor-respawn</c> is <c>vendorRespawn</c>).
    /// </summary>
    public string Key { get; } = KeyOf(Option);

    /// <summary>
    /// <paramref name="option"/> in camelCase, without its dashes.
    /// </summary>
    static string KeyOf(string option)
    {
        var key = new StringBuilder();
        foreach (string word in option.Split('-', StringSplitOptions.RemoveEmptyEntries))
            key.Append(key.Length == 0 ? word : char.ToUpperInvariant(word[0]) + word[1..]);

        return key.ToString();
    }
}

/// <summary>
/// The server rules of a game hosted from the title (docs/replication.md "Server rules", "Host and join"): the one list of what the Host game
/// window offers beside its own boxes, with which mode each rule belongs to, read by both UIs' Server rules page, the checks before hosting and
/// the server's command line. The rules are the dedicated server's gameplay options (<see cref="Host.ServerConfigFile"/>); left out are the
/// ones the window has boxes for (the port, the transport, the mode, the player limit, the character and squad limits, the admin password),
/// the ones a hosted server never meets (it stops with its host, so it is never empty, and never limits building moves) and the server's
/// plumbing (addresses, ports, send rate, navmesh pre-bake, the proxies).
/// </summary>
static class ServerRules
{
    #region The rules

    /// <summary>
    /// A switch's stored value when on (off is no value).
    /// </summary>
    public const string On = "true";

    /// <summary>
    /// The value column and the hint of a clans rule while the window hosts a co-op game (English; translated where shown).
    /// </summary>
    public static readonly string ClansOnlyText = Loc.Mark("Clans only");

    /// <summary>
    /// Every rule, in the list's order: the ones of both modes, then the clans'.
    /// </summary>
    public static readonly IReadOnlyList<ServerRule> All =
    [
        new("--spawn-towns", ServerRuleKind.Text, ServerRuleScope.Both, Loc.Mark("Extra starting towns"),
            Loc.Mark("Separate town names or IDs with commas. Leave blank for the original start only.")),
        new("--motd", ServerRuleKind.Text, ServerRuleScope.Both, Loc.Mark("Message of the day"), Loc.Mark("Shown to every player who joins.")),
        Switch("--no-camera-leash", ServerRuleScope.Both, Loc.Mark("Free camera"),
            Loc.Mark("Every player's camera may leave their own characters. Off, only an admin's may.")),
        Number("--interaction-time", ServerRuleScope.Both, ServerScaling.MinInteractionTime, ServerScaling.MaxInteractionTime, "1",
            Loc.Mark("Lock picking time"), Loc.Mark("How long picking and cutting locks take, as a multiple of the game's time.")),
        Switch("--vendor-respawn", ServerRuleScope.Both, Loc.Mark("Vendor respawn"),
            Loc.Mark("A town shop whose vendor is dead, caged or carried off for a game day gets a new one.")),
        Switch("--daily-restock", ServerRuleScope.Both, Loc.Mark("Daily restock"),
            Loc.Mark("Traders restock at midnight each game day.")),
        Number("--boss-attack-slots", ServerRuleScope.Both, 1, Simulation.Combat.CombatSystem.MaxAttackSlots, "1", Loc.Mark("Attackers per boss"),
            Loc.Mark("Maximum number of melee attackers who can attack a boss at once.")) with { Whole = true },
        Hours("--boss-respawn", ServerRuleScope.Both, ServerScaling.MaxBossRespawnHours, "0", Loc.Mark("Boss respawn"),
            Loc.Mark("A unique character dead, imprisoned or unconscious for this many game hours is made again (0: never).")),
        Number("--boss-leash", ServerRuleScope.Both, 0, ServerScaling.MaxBossLeash, "500", Loc.Mark("Boss pursuit radius"),
            Loc.Mark("How far bosses and their guards chase enemies from home in metres (0 for unlimited).")),
        Number("--boss-guards", ServerRuleScope.Both, 1, ServerScaling.MaxBossGuardFactor, "1", Loc.Mark("Boss guards"),
            Loc.Mark("A living unique character's guards at home are made this many times as numerous (1: as in the game).")),
        Hours("--boss-guard-respawn", ServerRuleScope.Both, ServerScaling.MaxRespawnHours, "0", Loc.Mark("Boss guard respawn"),
            Loc.Mark("Boss guards under their number for this many game hours are made again (0: never).")),
        Hours("--nest-respawn", ServerRuleScope.Both, ServerScaling.MaxRespawnHours, "0", Loc.Mark("Nest respawn"),
            Loc.Mark("A wiped-out nest stands again after this many game hours (0: never).")),
        Switch("--relocate-nests", ServerRuleScope.Both, Loc.Mark("Relocate nests"),
            Loc.Mark("When nests respawn, try a new spot in the same zone.")),
        Hours("--loot-respawn", ServerRuleScope.Both, ServerScaling.MaxRespawnHours, "0", Loc.Mark("Loot respawn"),
            Loc.Mark("Camp loot is laid again and town containers are refilled after this many game hours (0: never).")),
        Hours("--unique-respawn", ServerRuleScope.Both, ServerScaling.MaxRespawnHours, "0", Loc.Mark("Unique item respawn"),
            Loc.Mark("A town's artifacts and special items are put back after this many game hours (0: never).")),
        Hours("--bar-recruit-respawn", ServerRuleScope.Both, ServerScaling.MaxRespawnHours,
            ServerScaling.Default.BarRecruitRespawnHours.ToString(CultureInfo.InvariantCulture), Loc.Mark("Bar recruit respawn"),
            Loc.Mark("Depleted generic bar recruit squads in living towns are replenished after this many game hours (0: never).")),
        Hours("--bar-recruit-despawn", ServerRuleScope.Both, ServerScaling.MaxRespawnHours,
            ServerScaling.Default.BarRecruitDespawnHours.ToString(CultureInfo.InvariantCulture), Loc.Mark("Bar recruit despawn"),
            Loc.Mark("Unhired generic bar recruits in living towns despawn after this many game hours to free their slot (0: never).")),
        Hours("--npc-redress", ServerRuleScope.Both, ServerScaling.MaxRespawnHours,
            ServerScaling.Default.NpcRedressHours.ToString(CultureInfo.InvariantCulture), Loc.Mark("NPC gear respawn"),
            Loc.Mark("An NPC whose worn gear a player took gets clothes, armour and weapons again after this many game hours (0: never).")),
        Hours("--boss-regear", ServerRuleScope.Both, ServerScaling.MaxRespawnHours,
            ServerScaling.Default.BossRegearHours.ToString(CultureInfo.InvariantCulture), Loc.Mark("Boss gear respawn"),
            Loc.Mark("A looted or partially looted unique boss re-gears emptied slots after this many game hours unless kidnapped (0: never).")),
        Number("--blueprint-recovery", ServerRuleScope.Both, 0, LootRecovery.MaxDelayDays, "0", Loc.Mark("Blueprint recovery"),
            Loc.Mark("A one-time blueprint whose last copy was destroyed comes back after this many game days, 1 to 60 (0: never).")) with
        {
            Refused = days => days is > 0 and < LootRecovery.MinDelayDays,
        },
        Switch("--no-takeovers", ServerRuleScope.Both, Loc.Mark("No town takeovers"),
            Loc.Mark("No town changes hands or falls, whatever happens to its leaders.")),
        Switch("--allow-non-latin-names", ServerRuleScope.Both, Loc.Mark("Allow non-Latin names"),
            Loc.Mark("Allow any script in faction and building names.")),
        Switch("--npc-relations-change", ServerRuleScope.Both, Loc.Mark("NPC faction relations change"),
            Loc.Mark("Fights and dialogue change the relations between NPC factions; off, they stay as they are.")),
        Switch("--no-boss-assassination", ServerRuleScope.Both, Loc.Mark("No boss assassination"),
            Loc.Mark("A unique character cannot be knocked out from behind or kidnapped in its sleep.")),
        Switch("--no-road-building", ServerRuleScope.Both, Loc.Mark("No road building"),
            Loc.Mark("Blocks placing exterior buildings within 25 m of a road.")),
        Switch("--release-normal-speed", ServerRuleScope.Both, Loc.Mark("Release idle 1x votes"),
            Loc.Mark("A player's vote for 1x speed is withdrawn after 30 seconds out of combat.")) with
        {
            OnArguments = ["--release-normal-speed", "on"],
        },
        Choice("--dye-all-gear", ServerRuleScope.Both, "per-item",
            [("off", Loc.Mark("Off")), ("per-item", Loc.Mark("Per item")), ("on", Loc.Mark("On"))],
            Loc.Mark("Dye all colourable player gear"),
            Loc.Mark("Off follows normal dye rules. Per item lets players enable dye on extra gear individually. On dyes it by default.")),
        Switch("--no-voice", ServerRuleScope.Both, Loc.Mark("No voice chat"), Loc.Mark("Turns proximity voice chat off.")),
        Number("--voice-radius", ServerRuleScope.Both, ServerScaling.MinVoiceRadius, ServerScaling.MaxVoiceRadius, "",
            Loc.Mark("Voice range"), Loc.Mark("How far voice chat carries, in world units; empty: as far as Local chat.")),
        Switch("--no-meitou-chat-highlight", ServerRuleScope.Both, Loc.Mark("No Meitou chat highlight"),
            Loc.Mark("Players carrying a Meitou weapon are not marked in chat.")),
        Switch("--no-feedback-saves", ServerRuleScope.Both, Loc.Mark("No feedback saves"),
            Loc.Mark("A player's feedback report never carries this game's save.")),
        Switch("--player-quicksaves", ServerRuleScope.Both, Loc.Mark("Player quicksaves and quickloads"),
            Loc.Mark("Any player may /quicksave and /quickload the players' own save slot, only an admin's in Clans, each at most once a minute.")),
        Switch("--player-chat-channels", ServerRuleScope.Both, Loc.Mark("Player-created chat channels"),
            Loc.Mark("Allow non-admin players to create, invite, kick, password-protect and delete their own custom chat channels.")),
        Switch("--global-chat-opt-out", ServerRuleScope.Both, Loc.Mark("Allow leaving Global chat"),
            Loc.Mark("Allow players to opt out of Global chat; server announcements still reach everyone.")),
        Choice("--local-raid-spawns", ServerRuleScope.Both, "",
            [("", ClansOnlyText), ("on", Loc.Mark("On")), ("off", Loc.Mark("Off"))], Loc.Mark("Spawn raids near outposts"),
            Loc.Mark("After the countdown, raiders appear outside the targeted outpost and approach on foot.")),
        Switch("--freeze-offline", ServerRuleScope.Clans, Loc.Mark("Freeze offline clans"),
            Loc.Mark("A clan with no player online is suspended, its characters and buildings protected.")),
        Switch("--no-offline-raids", ServerRuleScope.Clans, Loc.Mark("No raids on offline clans"),
            Loc.Mark("Hostile raids do not target a clan with no player online.")),
        Choice("--no-offline-break-ins", ServerRuleScope.Clans, "on",
            [("on", Loc.Mark("On")), ("off", Loc.Mark("Off"))], Loc.Mark("No NPC break-ins when offline"),
            Loc.Mark("NPCs do not bash doors, gates or walls, or pick locks, to enter an offline clan's base.")),
        Choice("--raid-scaling", ServerRuleScope.Clans, ServerScaling.Default.RaidScaling.ToString().ToLowerInvariant(),
            [("outposts", Loc.Mark("Outposts")), ("tier", Loc.Mark("Tier")), ("off", Loc.Mark("Off"))], Loc.Mark("Raid size"),
            Loc.Mark("Raids seek 50% more fighters per extra outpost the clan owns or per tier of the target, up to triple strength.")),
        Switch("--no-offline-war", ServerRuleScope.Clans, Loc.Mark("No war on offline clans"),
            Loc.Mark("Wars cannot be declared on a clan with no player online.")),
        Switch("--offline-cages-open", ServerRuleScope.Clans, Loc.Mark("Offline cages open"),
            Loc.Mark("An offline clan's locked cages do not hold other players' characters.")),
        Switch("--mutual-war", ServerRuleScope.Clans, Loc.Mark("Mutual war"),
            Loc.Mark("A war needs both factions to declare it; factions not at war cannot attack or rob each other.")),
        new("--pvp-zone", ServerRuleKind.Text, ServerRuleScope.Clans, Loc.Mark("PvP zone"),
            Loc.Mark("The biome groups where clans fight without a war, separated by commas; empty: Bast, off: none.")),
        Switch("--no-sparring", ServerRuleScope.Clans, Loc.Mark("Disable sparring"), Loc.Mark("Disable one-on-one sparring between clans.")),
        Number("--sparring-xp", ServerRuleScope.Clans, ServerScaling.MinSparringXp, ServerScaling.MaxSparringXp,
            ServerScaling.DefaultSparringXp.ToString(CultureInfo.InvariantCulture), Loc.Mark("Sparring XP"),
            Loc.Mark("Multiplier on combat XP gained while sparring (0: none, 1: normal).")),
        Switch("--war-open-reinforcements", ServerRuleScope.Clans, Loc.Mark("Open war reinforcements"),
            Loc.Mark("A clan joins a war under way with only its own side's war leader approving.")),
        Number("--max-coalition-factions", ServerRuleScope.Clans, 0, MostCoalitionFactions, "0", Loc.Mark("Coalition size"),
            Loc.Mark("The most clans in one coalition (0: no limit).")) with { Whole = true },
        Number("--boss-loot-claim-seconds", ServerRuleScope.Clans, 0, MostBossLootClaimSeconds,
            BossLootClaims.DefaultClaimSeconds.ToString(CultureInfo.InvariantCulture), Loc.Mark("Boss loot claim"),
            Loc.Mark("The seconds a boss's body is left to the side that dealt most of its damage (0: off).")),
        Switch("--per-player-vendor-cats", ServerRuleScope.Clans, Loc.Mark("Trader money per clan"),
            Loc.Mark("Each clan trades with its own share of a trader's money.")),
        Switch("--no-landlords", ServerRuleScope.Clans, Loc.Mark("No landlords"),
            Loc.Mark("Houses in outposts are not sold or rented out, and none is reclaimed.")),
        Hours("--reclaim-notice", ServerRuleScope.Clans, ServerScaling.MaxRespawnHours,
            HouseReclaims.DefaultNoticeHours.ToString(CultureInfo.InvariantCulture), Loc.Mark("Reclaim notice"),
            Loc.Mark("The game hours of notice before a house is reclaimed or a tenant has to leave.")),
        Number("--max-houses-per-town", ServerRuleScope.Clans, 0, ServerScaling.MaxHouseCap,
            ServerScaling.DefaultMaxHousesPerTown.ToString(CultureInfo.InvariantCulture), Loc.Mark("Houses per town"),
            Loc.Mark("The most houses one clan may own or rent in a town (0: no limit).")) with { Whole = true },
        Switch("--no-player-shops", ServerRuleScope.Clans, Loc.Mark("No player shops"),
            Loc.Mark("Turns off buying from other players' shop counters and their orders.")),
        Switch("--local-hidden-slots", ServerRuleScope.Clans, Loc.Mark("Hide gear for own clan only"),
            Loc.Mark("Other clans always see your gear. With both options off, they see it in PvP zones or when hostile.")),
        Switch("--shared-hidden-slots", ServerRuleScope.Clans, Loc.Mark("Hidden gear hides for all"),
            Loc.Mark("A hidden equipment slot is hidden for the other players too.")),
        Number("--chat-local-radius", ServerRuleScope.Clans, 1, HubSettings.MostChatLocalRadius,
            Data.World.KenshiCamera.LeashRadius.ToString(CultureInfo.InvariantCulture), Loc.Mark("Local chat range"),
            Loc.Mark("How far a Local chat message carries, in world units.")),
        Switch("--learn-in-place", ServerRuleScope.Clans, Loc.Mark("Learn in place"),
            Loc.Mark("Blueprints and maps are read where they lie and stay there for the next clan.")),
    ];

    /// <summary>
    /// The most <c>--max-coalition-factions</c> is given here (docs/launch-options.md's range; the server clamps a larger one).
    /// </summary>
    const int MostCoalitionFactions = 64;

    /// <summary>
    /// The most <c>--boss-loot-claim-seconds</c> is given here (docs/launch-options.md's range; the server clamps a larger one).
    /// </summary>
    const int MostBossLootClaimSeconds = 600;

    /// <summary>
    /// A switch rule.
    /// </summary>
    static ServerRule Switch(string option, ServerRuleScope scope, string caption, string hint) =>
        new(option, ServerRuleKind.Switch, scope, caption, hint);

    /// <summary>
    /// A number rule from <paramref name="min"/> to <paramref name="max"/>, the server's own value <paramref name="standard"/>.
    /// </summary>
    static ServerRule Number(string option, ServerRuleScope scope, double min, double max, string standard, string caption, string hint) =>
        new(option, ServerRuleKind.Number, scope, caption, hint) { Min = min, Max = max, Default = standard };

    /// <summary>
    /// A rule in game hours, from 0 to <paramref name="max"/>.
    /// </summary>
    static ServerRule Hours(string option, ServerRuleScope scope, double max, string standard, string caption, string hint) =>
        Number(option, scope, 0, max, standard, caption, hint);

    /// <summary>
    /// A choice rule picking one of <paramref name="choices"/>, defaulting to <paramref name="standard"/>.
    /// </summary>
    static ServerRule Choice(string option, ServerRuleScope scope, string standard, IReadOnlyList<(string Value, string Label)> choices,
        string caption, string hint) =>
        new(option, ServerRuleKind.Choice, scope, caption, hint) { Default = standard, Choices = choices };

    #endregion

    #region Values

    /// <summary>
    /// The value <paramref name="settings"/> keep for <paramref name="rule"/>: <see cref="On"/> for a switch that is on, a number or a text as
    /// typed; empty when the server plays by its own.
    /// </summary>
    public static string Value(MultiplayerSettings settings, ServerRule rule) => settings.Rules.GetValueOrDefault(rule.Key, "");

    /// <summary>
    /// Keeps <paramref name="value"/> for <paramref name="rule"/> (trimmed; empty: the server's own).
    /// </summary>
    public static void Set(MultiplayerSettings settings, ServerRule rule, string value)
    {
        string kept = value.Trim();
        if (kept.Length == 0 || rule.Kind == ServerRuleKind.Choice && kept == rule.Default) settings.Rules.Remove(rule.Key);
        else
        {
            if (rule.Key == "sharedHiddenSlots") settings.Rules.Remove("localHiddenSlots");
            if (rule.Key == "localHiddenSlots") settings.Rules.Remove("sharedHiddenSlots");

            settings.Rules[rule.Key] = kept;
        }
    }

    /// <summary>
    /// Whether <paramref name="rule"/> does something in the players' mode <paramref name="mode"/> (<c>coop</c> or <c>clans</c>).
    /// </summary>
    public static bool Applies(ServerRule rule, string mode) => rule.Scope == ServerRuleScope.Both || mode == "clans";

    /// <summary>
    /// Moves the rules older files kept as settings of their own into <see cref="MultiplayerSettings.Rules"/>, once: a rule the list has no
    /// value for takes the old setting's, which then goes back to its default.
    /// </summary>
    public static void AdoptOlderSettings(MultiplayerSettings settings)
    {
        // The old switch stored "true" for explicit opt-in, including co-op.
        if (settings.Rules.GetValueOrDefault("localRaidSpawns") == On) settings.Rules["localRaidSpawns"] = "on";

        Adopt(settings, "--freeze-offline", settings.FreezeOffline ? On : "");
        Adopt(settings, "--no-offline-raids", settings.NoOfflineRaids ? On : "");
        Adopt(settings, "--no-camera-leash", settings.FreeCamera ? On : "");
        Adopt(settings, "--mutual-war", settings.MutualWar ? On : "");
        Adopt(settings, "--learn-in-place", settings.LearnInPlace ? On : "");
        Adopt(settings, "--interaction-time", settings.InteractionTime == 1 ? "" : settings.InteractionTime.ToString(CultureInfo.InvariantCulture));
        Adopt(settings, "--motd", settings.Motd ?? "");

        (settings.FreezeOffline, settings.NoOfflineRaids, settings.FreeCamera, settings.MutualWar, settings.LearnInPlace) = (false, false, false, false, false);
        (settings.InteractionTime, settings.Motd) = (1, null);
    }

    /// <summary>
    /// Keeps <paramref name="value"/> for the rule of <paramref name="option"/> unless it has one or <paramref name="value"/> is empty.
    /// </summary>
    static void Adopt(MultiplayerSettings settings, string option, string value)
    {
        var rule = All.First(r => r.Option == option);
        if (value.Length > 0 && Value(settings, rule).Length == 0) Set(settings, rule, value);
    }

    #endregion

    #region Hosting

    /// <summary>
    /// The first rule of <paramref name="mode"/> whose kept number the server would refuse (not a number, out of its range, a fraction where it
    /// takes none); null when every one is fine.
    /// </summary>
    public static ServerRule? Invalid(MultiplayerSettings settings, string mode) =>
        All.FirstOrDefault(rule => Applies(rule, mode) && rule.Kind == ServerRuleKind.Number && !Accepts(rule, Value(settings, rule)));

    /// <summary>
    /// Whether the server takes <paramref name="value"/> for the number <paramref name="rule"/>: empty (its own), or digits with at most a decimal
    /// point (what the server's parse and this one read alike) within the rule's range.
    /// </summary>
    static bool Accepts(ServerRule rule, string value)
    {
        if (value.Length == 0) return true;
        // A whole number is digits only: the server's integer parse refuses "5.0".
        var style = rule.Whole ? NumberStyles.None : NumberStyles.AllowDecimalPoint;
        if (!double.TryParse(value, style, CultureInfo.InvariantCulture, out double number)) return false;

        return number >= rule.Min && number <= rule.Max && rule.Refused?.Invoke(number) != true;
    }

    /// <summary>
    /// The server's command line for the rules <paramref name="settings"/> keep, in the list's order: the rules of <paramref name="mode"/> only,
    /// so a clans rule left set does nothing to a co-op game.
    /// </summary>
    public static List<string> Arguments(MultiplayerSettings settings, string mode)
    {
        var args = new List<string>();
        foreach (var rule in All.Where(rule => Applies(rule, mode)))
        {
            string value = Value(settings, rule);
            if (value.Length == 0) continue;

            if (rule.Kind != ServerRuleKind.Switch) args.AddRange([rule.Option, value]);
            else if (value == On) args.AddRange(rule.OnArguments ?? [rule.Option]);
        }

        return args;
    }

    #endregion
}
