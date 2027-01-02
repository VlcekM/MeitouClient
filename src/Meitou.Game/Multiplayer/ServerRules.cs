using System.Globalization;
using System.Text;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Population;
using Meitou.Simulation.Progression;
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
/// Grouping for <see cref="ServerRule"/> in the Host Server rules screen.
/// </summary>
enum ServerRuleCategory
{
    /// <summary>
    /// General server, camera, chat, voice and session rules.
    /// </summary>
    Server,

    /// <summary>
    /// World respawns, town maintenance, blueprints and takeovers.
    /// </summary>
    World,

    /// <summary>
    /// Bosses, raids and combat rules.
    /// </summary>
    Combat,

    /// <summary>
    /// Shops, property upkeep, landlords and house caps.
    /// </summary>
    Economy,

    /// <summary>
    /// Multi-clan diplomacy, offline protection and PvP rules.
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
    /// Category shown in the Host Server rules screen.
    /// </summary>
    public ServerRuleCategory Category { get; init; } = ServerRuleCategory.Server;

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
    /// Whether the server takes a text (null: any).
    /// </summary>
    public Func<string, bool>? TakesText { get; init; }

    /// <summary>
    /// The value the server plays by without the option, as the box shows it while empty (empty: nothing to show).
    /// </summary>
    public string Default { get; init; } = "";

    /// <summary>
    /// Optional default used in Co-op when it differs from <see cref="Default"/> (null: same as <see cref="Default"/>).
    /// </summary>
    public string? CoopDefault { get; init; }

    /// <summary>
    /// Optional value representing single-player base Kenshi behaviour (null for multiplayer-only rules with no single-player equivalent).
    /// </summary>
    public string? BaseGame { get; init; }

    /// <summary>
    /// Optional custom command-line builder for non-switch rules whose flag name varies with the value (for example <c>--no-camera-leash</c> vs
    /// <c>--force-camera-leash</c>).
    /// </summary>
    public Func<string, string[]>? ValueArguments { get; init; }

    /// <summary>
    /// Optional normalizer turning a stored or default value into its effective value for <see cref="BaseGame"/> comparison in a given mode.
    /// </summary>
    public Func<string, string, string>? EffectiveValue { get; init; }

    /// <summary>
    /// The server's default value for <paramref name="mode"/> (<c>coop</c> or <c>clans</c>).
    /// </summary>
    public string DefaultFor(string mode) => mode == "coop" && CoopDefault is not null ? CoopDefault : Default;

    /// <summary>
    /// What a switch that is on adds to the server's command line; null: <see cref="Option"/> alone.
    /// </summary>
    public string[]? OnArguments { get; init; }

    /// <summary>
    /// For <see cref="ServerRuleKind.Choice"/>: the option values with their display labels (English; translated where shown).
    /// </summary>
    public IReadOnlyList<(string Value, string Label)>? Choices { get; init; }

    /// <summary>
    /// Optional key of a switch rule that must be on for this rule to be active (null: always active in its mode).
    /// </summary>
    public string? RequiresSwitch { get; init; }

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
    /// Display caption of each <see cref="ServerRuleCategory"/> (English; translated where shown).
    /// </summary>
    public static string CategoryCaption(ServerRuleCategory category) => category switch
    {
        ServerRuleCategory.Server => Loc.Mark("Server"),
        ServerRuleCategory.World => Loc.Mark("World"),
        ServerRuleCategory.Combat => Loc.Mark("Combat"),
        ServerRuleCategory.Economy => Loc.Mark("Economy"),
        _ => Loc.Mark("Clans"),
    };

    /// <summary>
    /// Every rule, in the list's order: the ones of both modes, then the clans'.
    /// </summary>
    public static readonly IReadOnlyList<ServerRule> All =
    [
        new("--spawn-towns", ServerRuleKind.Text, ServerRuleScope.Both, Loc.Mark("Extra starting towns"),
            Loc.Mark("Separate town names or IDs with commas. Leave blank for the original start only."))
            { Category = ServerRuleCategory.Server, BaseGame = "" },
        new("--motd", ServerRuleKind.Text, ServerRuleScope.Both, Loc.Mark("Message of the day"), Loc.Mark("Shown to every player who joins."))
            { Category = ServerRuleCategory.Server },
        Choice("--no-camera-leash", ServerRuleScope.Both, "off", [("off", Loc.Mark("Off")), ("on", Loc.Mark("On"))], Loc.Mark("Free camera"),
            Loc.Mark("Every player's camera may leave their own characters. Off, only an admin's may.")) with
        {
            CoopDefault = "on",
            BaseGame = "on",
            ValueArguments = static value => value == "on" ? ["--no-camera-leash"] : ["--force-camera-leash"],
            Category = ServerRuleCategory.Server,
        },
        Number("--interaction-time", ServerRuleScope.Both, ServerScaling.MinInteractionTime, ServerScaling.MaxInteractionTime, "1",
            Loc.Mark("Lock picking time"), Loc.Mark("How long picking and cutting locks take, as a multiple of the game's time."))
            with { Category = ServerRuleCategory.Server, BaseGame = "1" },
        Hours("--vendor-respawn", ServerRuleScope.Both, ServerScaling.MaxRespawnHours, "0", Loc.Mark("Vendor respawn"),
            Loc.Mark("A town shop whose vendor is dead, caged or carried off for this many game hours gets a new one (0: never)."))
            with { Category = ServerRuleCategory.World, BaseGame = "0" },
        Number("--vendor-leash", ServerRuleScope.Both, 0, ServerScaling.MaxVendorLeash,
            ServerScaling.DefaultVendorLeash.ToString(CultureInfo.InvariantCulture), Loc.Mark("Shop guard radius"),
            Loc.Mark("Combat and first aid range in metres. Vendors get 1/3, other staff 2/3. Always includes the shop. Set to 0 for unlimited range."))
            with { CoopDefault = "0", BaseGame = "0", Category = ServerRuleCategory.Combat },
        Switch("--daily-restock", ServerRuleScope.Both, Loc.Mark("Daily restock"),
            Loc.Mark("Traders restock at midnight each game day.")) with { Category = ServerRuleCategory.Economy, BaseGame = "" },
        Number("--boss-attack-slots", ServerRuleScope.Both, 0, Simulation.Combat.CombatSystem.MaxAttackSlots, "1", Loc.Mark("Attackers per boss"),
            Loc.Mark("Maximum number of melee attackers who can attack a boss at once (0: as in the game)."))
            with { Whole = true, CoopDefault = "0", BaseGame = "0", Category = ServerRuleCategory.Combat },
        Hours("--boss-respawn", ServerRuleScope.Both, ServerScaling.MaxBossRespawnHours, "0", Loc.Mark("Boss respawn"),
            Loc.Mark("A unique character dead, imprisoned or unconscious for this many game hours is made again (0: never)."))
            with { Category = ServerRuleCategory.Combat, BaseGame = "0" },
        Number("--boss-leash", ServerRuleScope.Both, 0, ServerScaling.MaxBossLeash, "500", Loc.Mark("Boss pursuit radius"),
            Loc.Mark("How far bosses and their guards chase enemies from home in metres (0 for unlimited)."))
            with { CoopDefault = "0", BaseGame = "0", Category = ServerRuleCategory.Combat },
        Number("--boss-guards", ServerRuleScope.Both, 1, ServerScaling.MaxBossGuardFactor, "1", Loc.Mark("Boss guards"),
            Loc.Mark("A living unique character's guards at home are made this many times as numerous (1: as in the game)."))
            with { Category = ServerRuleCategory.Combat, BaseGame = "1" },
        Hours("--boss-guard-respawn", ServerRuleScope.Both, ServerScaling.MaxRespawnHours, "0", Loc.Mark("Boss guard respawn"),
            Loc.Mark("Boss guards under their number for this many game hours are made again (0: never)."))
            with { Category = ServerRuleCategory.Combat, BaseGame = "0" },
        Hours("--nest-respawn", ServerRuleScope.Both, ServerScaling.MaxRespawnHours, "0", Loc.Mark("Nest respawn"),
            Loc.Mark("A wiped-out nest stands again after this many game hours (0: never)."))
            with { Category = ServerRuleCategory.World, BaseGame = "0" },
        Switch("--relocate-nests", ServerRuleScope.Both, Loc.Mark("Relocate nests"),
            Loc.Mark("When nests respawn, try a new spot in the same zone.")) with { Category = ServerRuleCategory.World, BaseGame = "" },
        Hours("--loot-respawn", ServerRuleScope.Both, ServerScaling.MaxRespawnHours, "0", Loc.Mark("Loot respawn"),
            Loc.Mark("Camp loot is laid again and town containers are refilled after this many game hours (0: never)."))
            with { Category = ServerRuleCategory.World, BaseGame = "0" },
        Switch("--guard-lab-loot", ServerRuleScope.Both, Loc.Mark("Guard lab loot"),
            Loc.Mark("Wait for players to leave and restore lab spider defenders before refilling lab containers."))
            with { Category = ServerRuleCategory.World, BaseGame = "" },
        Hours("--unique-respawn", ServerRuleScope.Both, ServerScaling.MaxRespawnHours, "0", Loc.Mark("Unique item respawn"),
            Loc.Mark("A town's artifacts and special items are put back after this many game hours (0: never)."))
            with { Category = ServerRuleCategory.World, BaseGame = "0" },
        Hours("--bar-recruit-respawn", ServerRuleScope.Both, ServerScaling.MaxRespawnHours,
            ServerScaling.Default.BarRecruitRespawnHours.ToString(CultureInfo.InvariantCulture), Loc.Mark("Bar recruit respawn"),
            Loc.Mark("Depleted generic bar recruit squads in living towns are replenished after this many game hours (0: never)."))
            with { CoopDefault = "0", BaseGame = "0", Category = ServerRuleCategory.World },
        Hours("--bar-recruit-despawn", ServerRuleScope.Both, ServerScaling.MaxRespawnHours,
            ServerScaling.Default.BarRecruitDespawnHours.ToString(CultureInfo.InvariantCulture), Loc.Mark("Bar recruit despawn"),
            Loc.Mark("Unhired generic bar recruits in living towns despawn after this many game hours to free their slot (0: never)."))
            with { CoopDefault = "0", BaseGame = "0", Category = ServerRuleCategory.World },
        Hours("--npc-redress", ServerRuleScope.Both, ServerScaling.MaxRespawnHours,
            ServerScaling.Default.NpcRedressHours.ToString(CultureInfo.InvariantCulture), Loc.Mark("NPC gear respawn"),
            Loc.Mark("An NPC whose worn gear a player took gets clothes, armour and weapons again after this many game hours (0: never)."))
            with { CoopDefault = "0", BaseGame = "0", Category = ServerRuleCategory.World },
        Hours("--boss-regear", ServerRuleScope.Both, ServerScaling.MaxRespawnHours,
            ServerScaling.Default.BossRegearHours.ToString(CultureInfo.InvariantCulture), Loc.Mark("Boss gear respawn"),
            Loc.Mark("A looted or partially looted unique boss re-gears emptied slots after this many game hours unless kidnapped (0: never)."))
            with { CoopDefault = "0", BaseGame = "0", Category = ServerRuleCategory.Combat },
        Hours("--town-guard-respawn", ServerRuleScope.Both, ServerScaling.MaxRespawnHours,
            ServerScaling.Default.TownGuardRespawnHours.ToString(CultureInfo.InvariantCulture), Loc.Mark("Town guard respawn"),
            Loc.Mark("Missing town guards are replaced after this many game hours (0: never)."))
            with { CoopDefault = "0", BaseGame = "0", Category = ServerRuleCategory.World },
        Hours("--police-respawn", ServerRuleScope.Both, ServerScaling.MaxRespawnHours,
            ServerScaling.Default.PoliceRespawnHours.ToString(CultureInfo.InvariantCulture), Loc.Mark("Police respawn"),
            Loc.Mark("Missing police chiefs and bounty collectors are replaced after this many game hours (0: never)."))
            with { CoopDefault = "0", BaseGame = "0", Category = ServerRuleCategory.World },
        Hours("--civilian-respawn", ServerRuleScope.Both, ServerScaling.MaxRespawnHours,
            ServerScaling.Default.CivilianRespawnHours.ToString(CultureInfo.InvariantCulture), Loc.Mark("Civilian respawn"),
            Loc.Mark("Missing civilian town residents are replenished after this many game hours (0: never)."))
            with { CoopDefault = "0", BaseGame = "0", Category = ServerRuleCategory.World },
        Hours("--npc-gate-repair", ServerRuleScope.Both, ServerScaling.MaxRespawnHours,
            ServerScaling.Default.NpcGateRepairHours.ToString(CultureInfo.InvariantCulture), Loc.Mark("NPC gate repair"),
            Loc.Mark("Broken NPC town gates are repaired after this many game hours (0: never)."))
            with { CoopDefault = "0", BaseGame = "0", Category = ServerRuleCategory.World },
        Choice("--npc-door-repair", ServerRuleScope.Both, "on", [("on", Loc.Mark("On")), ("off", Loc.Mark("Off"))],
            Loc.Mark("NPC door repair"), Loc.Mark("Repair destroyed or damaged NPC doors overnight."))
            with { CoopDefault = "off", BaseGame = "off", Category = ServerRuleCategory.World },
        Hours("--npc-building-repair", ServerRuleScope.Both, ServerScaling.MaxRespawnHours,
            ServerScaling.Default.NpcBuildingRepairHours.ToString(CultureInfo.InvariantCulture), Loc.Mark("NPC building repair"),
            Loc.Mark("Damaged NPC buildings gradually repair out of combat over this many game hours (0: never)."))
            with { CoopDefault = "0", BaseGame = "0", Category = ServerRuleCategory.World },
        Hours("--npc-turret-repair", ServerRuleScope.Both, ServerScaling.MaxRespawnHours,
            ServerScaling.Default.NpcTurretRepairHours.ToString(CultureInfo.InvariantCulture), Loc.Mark("NPC turret repair"),
            Loc.Mark("Broken NPC turret sites are repaired after this many game hours (0: never)."))
            with { CoopDefault = "0", BaseGame = "0", Category = ServerRuleCategory.World },
        Number("--town-property-upkeep", ServerRuleScope.Both, 0, ServerScaling.MaxTaxPercent,
            ServerScaling.DefaultTownPropertyUpkeepPercent.ToString(CultureInfo.InvariantCulture), Loc.Mark("Town property upkeep (%)"),
            Loc.Mark("Daily percentage upkeep charged on player-owned NPC-town houses (0: none)."))
            with { CoopDefault = "0", BaseGame = "0", Category = ServerRuleCategory.Economy },
        Number("--abandoned-house-reclaim", ServerRuleScope.Both, 0, ServerScaling.MaxAbandonedHouseReclaimDays,
            ServerScaling.Default.AbandonedHouseReclaimDays.ToString(CultureInfo.InvariantCulture), Loc.Mark("Abandoned house reclaim (days)"),
            Loc.Mark("Reclaim player-owned city houses after this many real days of inactivity (0: never)."))
            with { CoopDefault = "0", BaseGame = "0", Category = ServerRuleCategory.Economy },
        Number("--abandoned-building-dismantle", ServerRuleScope.Both, 0, ServerScaling.MaxAbandonedHouseReclaimDays,
            ServerScaling.Default.AbandonedBuildingDismantleDays.ToString(CultureInfo.InvariantCulture), Loc.Mark("Abandoned building dismantle (days)"),
            Loc.Mark("Dismantle buildings of inactive solo unallied factions after this many real days (0: never)."))
            with { CoopDefault = "0", BaseGame = "0", Category = ServerRuleCategory.Economy },
        Number("--blueprint-recovery", ServerRuleScope.Both, 0, LootRecovery.MaxDelayDays, "0", Loc.Mark("Blueprint recovery"),
            Loc.Mark("A one-time blueprint whose last copy was destroyed comes back after this many game days, 1 to 60 (0: never).")) with
        {
            Refused = days => days is > 0 and < LootRecovery.MinDelayDays,
            BaseGame = "0",
            Category = ServerRuleCategory.World,
        },
        Switch("--no-takeovers", ServerRuleScope.Both, Loc.Mark("No town takeovers"),
            Loc.Mark("No town changes hands or falls, whatever happens to its leaders.")) with { Category = ServerRuleCategory.World, BaseGame = "" },
        Switch("--no-boss-assassination", ServerRuleScope.Both, Loc.Mark("No boss assassination"),
            Loc.Mark("A unique character cannot be knocked out from behind or kidnapped in its sleep."))
            with { Category = ServerRuleCategory.Combat, BaseGame = "" },
        Switch("--no-road-building", ServerRuleScope.Both, Loc.Mark("No road building"),
            Loc.Mark("Blocks placing exterior buildings within 25 m of a road.")) with { Category = ServerRuleCategory.World, BaseGame = "" },
        Switch("--release-normal-speed", ServerRuleScope.Both, Loc.Mark("Release idle 1x votes"),
            Loc.Mark("A player's vote for 1x speed is withdrawn after 30 seconds out of combat.")) with
        {
            OnArguments = ["--release-normal-speed", "on"],
            Category = ServerRuleCategory.Server,
        },
        Number("--release-normal-seconds", ServerRuleScope.Both, Host.ServerClockPolicy.MinNormalSpeedTimeoutSeconds,
            Host.ServerClockPolicy.MaxNormalSpeedTimeoutSeconds,
            Host.ServerClockPolicy.NormalSpeedTimeoutSeconds.ToString(CultureInfo.InvariantCulture), Loc.Mark("Release idle seconds"),
            Loc.Mark("Unpaused seconds out of combat before a player's 1x vote is withdrawn (default 30).")) with
        {
            Category = ServerRuleCategory.Server,
        },
        Choice("--dye-all-gear", ServerRuleScope.Both, "per-item",
            [("off", Loc.Mark("Off")), ("per-item", Loc.Mark("Per item")), ("on", Loc.Mark("On"))],
            Loc.Mark("Dye all colourable player gear"),
            Loc.Mark("Off follows normal dye rules. Per item lets players enable dye on extra gear individually. On dyes it by default."))
            with { CoopDefault = "off", BaseGame = "off", Category = ServerRuleCategory.Server },
        Switch("--no-voice", ServerRuleScope.Both, Loc.Mark("No voice chat"), Loc.Mark("Turns proximity voice chat off."))
            with { Category = ServerRuleCategory.Server },
        Number("--voice-radius", ServerRuleScope.Both, ServerScaling.MinVoiceRadius, ServerScaling.MaxVoiceRadius, "",
            Loc.Mark("Voice range"), Loc.Mark("How far voice chat carries, in world units; empty: as far as Local chat."))
            with { Category = ServerRuleCategory.Server },
        Switch("--no-meitou-chat-highlight", ServerRuleScope.Both, Loc.Mark("No Meitou chat highlight"),
            Loc.Mark("Players carrying a Meitou weapon are not marked in chat.")) with { Category = ServerRuleCategory.Server },
        Switch("--no-feedback-saves", ServerRuleScope.Both, Loc.Mark("No feedback saves"),
            Loc.Mark("A player's feedback report never carries this game's save.")) with { Category = ServerRuleCategory.Server },
        Switch("--player-quicksaves", ServerRuleScope.Both, Loc.Mark("Player quicksaves and quickloads"),
            Loc.Mark("Any player may /quicksave and /quickload the players' own save slot, only an admin's in Clans, each at most once a minute."))
            with { Category = ServerRuleCategory.Server },
        Switch("--player-chat-channels", ServerRuleScope.Both, Loc.Mark("Player-created chat channels"),
            Loc.Mark("Allow non-admin players to create, invite, kick, password-protect and delete their own custom chat channels."))
            with { Category = ServerRuleCategory.Server },
        Switch("--global-chat-opt-out", ServerRuleScope.Both, Loc.Mark("Allow leaving Global chat"),
            Loc.Mark("Allow players to opt out of Global chat; server announcements still reach everyone."))
            with { Category = ServerRuleCategory.Server },
        Choice("--local-raid-spawns", ServerRuleScope.Both, "",
            [("", ClansOnlyText), ("on", Loc.Mark("On")), ("off", Loc.Mark("Off"))], Loc.Mark("Spawn raids near outposts"),
            Loc.Mark("After the countdown, raiders appear outside the targeted outpost and approach on foot.")) with
        {
            BaseGame = "off",
            EffectiveValue = static (value, mode) => value.Length > 0 ? value : mode == "clans" ? "on" : "off",
            Category = ServerRuleCategory.Combat,
        },
        Number("--logout-near-enemies", ServerRuleScope.Both, 0, ServerScaling.MaxLogoutNearEnemySeconds, "0", Loc.Mark("Logout near enemies (seconds)"),
            Loc.Mark("How many game seconds an enemy that only stands near keeps a character in the world after its player left (0: as long as it is near)."))
            with { Category = ServerRuleCategory.Server },
        Number("--max-ko-minutes", ServerRuleScope.Both, 0, ServerScaling.MaxKoMinutesLimit,
            ServerScaling.DefaultMaxKoMinutes.ToString(CultureInfo.InvariantCulture), Loc.Mark("Max KO duration (minutes)"),
            Loc.Mark("Maximum knockout timer in minutes at 1x speed (0: uncapped). Recovery coma and blood loss still apply."))
            with { CoopDefault = "0", BaseGame = "0", Category = ServerRuleCategory.Combat },
        Switch("--allow-non-latin-names", ServerRuleScope.Clans, Loc.Mark("Allow non-Latin names"),
            Loc.Mark("Allow any script in faction and building names.")) with { Category = ServerRuleCategory.Clans, BaseGame = On },
        Switch("--npc-relations-change", ServerRuleScope.Clans, Loc.Mark("NPC faction relations change"),
            Loc.Mark("Fights and dialogue change the relations between NPC factions; off, they stay as they are."))
            with { Category = ServerRuleCategory.World, BaseGame = On },
        Switch("--npc-ally-town-fights", ServerRuleScope.Clans, Loc.Mark("Resident NPCs fight town guards for allies"),
            Loc.Mark("Resident NPCs (such as Shinobi Thieves) defend allied players against the host town's guards; off by default so one player's crime in a city does not start a prolonged guard brawl."))
            with { Category = ServerRuleCategory.World, BaseGame = On },
        Switch("--freeze-offline", ServerRuleScope.Clans, Loc.Mark("Freeze offline factions"),
            Loc.Mark("A faction with no player online is suspended, its characters and buildings protected."))
            with { Category = ServerRuleCategory.Clans },
        Choice("--no-offline-raids", ServerRuleScope.Clans, "on",
            [("on", Loc.Mark("On")), ("off", Loc.Mark("Off"))], Loc.Mark("No raids on offline factions"),
            Loc.Mark("Hostile raids do not target a faction with no player online.")) with { Category = ServerRuleCategory.Clans },
        Choice("--no-offline-break-ins", ServerRuleScope.Clans, "on",
            [("on", Loc.Mark("On")), ("off", Loc.Mark("Off"))], Loc.Mark("No NPC break-ins when offline"),
            Loc.Mark("NPCs do not bash doors, gates or walls, or pick locks, to enter an offline faction's base."))
            with { Category = ServerRuleCategory.Clans },
        Choice("--raid-scaling", ServerRuleScope.Clans, ServerScaling.Default.RaidScaling.ToString().ToLowerInvariant(),
            [("outposts", Loc.Mark("Outposts")), ("tier", Loc.Mark("Tier")), ("off", Loc.Mark("Off"))], Loc.Mark("Raid size"),
            Loc.Mark("Raids seek 50% more fighters per extra outpost the faction owns or per tier of the target, up to triple strength."))
            with { Category = ServerRuleCategory.Combat, BaseGame = "off" },
        Switch("--no-offline-war", ServerRuleScope.Clans, Loc.Mark("No war on offline factions"),
            Loc.Mark("Wars cannot be declared on a faction with no player online.")) with { Category = ServerRuleCategory.Clans },
        Switch("--offline-cages-open", ServerRuleScope.Clans, Loc.Mark("Offline cages open"),
            Loc.Mark("An offline faction's locked cages do not hold other players' characters.")) with { Category = ServerRuleCategory.Clans },
        Switch("--mutual-war", ServerRuleScope.Clans, Loc.Mark("Mutual war"),
            Loc.Mark("A war needs both factions to declare it; factions not at war cannot attack or rob each other."))
            with { Category = ServerRuleCategory.Clans },
        new("--pvp-zone", ServerRuleKind.Text, ServerRuleScope.Clans, Loc.Mark("PvP zone"),
            Loc.Mark("The biome groups where factions fight without a war, separated by commas; empty: Bast, off: none."))
            { Category = ServerRuleCategory.Clans },
        Switch("--no-sparring", ServerRuleScope.Clans, Loc.Mark("Disable sparring"), Loc.Mark("Disable one-on-one sparring between factions."))
            with { Category = ServerRuleCategory.Combat },
        Number("--sparring-xp", ServerRuleScope.Clans, ServerScaling.MinSparringXp, ServerScaling.MaxSparringXp,
            ServerScaling.DefaultSparringXp.ToString(CultureInfo.InvariantCulture), Loc.Mark("Sparring XP"),
            Loc.Mark("Multiplier on combat XP gained while sparring (0: none, 1: normal).")) with { Category = ServerRuleCategory.Combat },
        Switch("--war-open-reinforcements", ServerRuleScope.Clans, Loc.Mark("Open war reinforcements"),
            Loc.Mark("A faction joins a war under way with only its own side's war leader approving.")) with { Category = ServerRuleCategory.Clans },
        Number("--max-coalition-factions", ServerRuleScope.Clans, 0, MostCoalitionFactions, "0", Loc.Mark("Coalition size"),
            Loc.Mark("The most factions in one coalition (0: no limit).")) with { Whole = true, Category = ServerRuleCategory.Clans },
        Number("--boss-loot-claim-seconds", ServerRuleScope.Clans, 0, MostBossLootClaimSeconds,
            BossLootClaims.DefaultClaimSeconds.ToString(CultureInfo.InvariantCulture), Loc.Mark("Boss loot claim"),
            Loc.Mark("The seconds a boss's body is left to the side that dealt most of its damage (0: off)."))
            with { Category = ServerRuleCategory.Combat },
        Switch("--per-player-vendor-cats", ServerRuleScope.Clans, Loc.Mark("Trader money per faction"),
            Loc.Mark("Each faction trades with its own share of a trader's money.")) with { Category = ServerRuleCategory.Economy, BaseGame = "" },
        Switch("--no-landlords", ServerRuleScope.Clans, Loc.Mark("No landlords"),
            Loc.Mark("Houses in outposts are not sold or rented out, and none is reclaimed."))
            with { Category = ServerRuleCategory.Economy, BaseGame = On },
        Hours("--reclaim-notice", ServerRuleScope.Clans, ServerScaling.MaxRespawnHours,
            HouseReclaims.DefaultNoticeHours.ToString(CultureInfo.InvariantCulture), Loc.Mark("Reclaim notice"),
            Loc.Mark("The game hours of notice before a house is reclaimed or a tenant has to leave."))
            with { Category = ServerRuleCategory.Economy },
        Number("--max-houses-per-town", ServerRuleScope.Clans, 0, ServerScaling.MaxHouseCap,
            ServerScaling.DefaultMaxHousesPerTown.ToString(CultureInfo.InvariantCulture), Loc.Mark("Houses per town"),
            Loc.Mark("The most houses one faction may own or rent in a town (0: no limit)."))
            with { Whole = true, Category = ServerRuleCategory.Economy, BaseGame = "0" },
        new("--outpost-upkeep", ServerRuleKind.Text, ServerRuleScope.Both, Loc.Mark("Outpost upkeep"),
            Loc.Mark("Daily tier prices (0-3), comma-separated. Clans adds expansion and founding fees. Enter 0 to disable all outpost fees."))
        {
            Default = OutpostPrices.Clans.Option,
            CoopDefault = "0",
            BaseGame = "0",
            TakesText = static value => Host.GameOptions.ReadOutpostUpkeep(value) is not null,
            EffectiveValue = static (value, _) => Host.GameOptions.ReadOutpostUpkeep(value) is { Tier0: 0, Tier1: 0, Tier2: 0, Tier3: 0 } ? "0" : value,
            Category = ServerRuleCategory.Economy,
        },
        Switch("--offline-upkeep", ServerRuleScope.Clans, Loc.Mark("Offline upkeep"),
            Loc.Mark("A faction with no player online pays the daily upkeep of its houses and outposts too."))
            with { Category = ServerRuleCategory.Economy },
        Switch("--no-player-shops", ServerRuleScope.Clans, Loc.Mark("No player shops"),
            Loc.Mark("Turns off buying from other players' shop counters and their orders.")) with { Category = ServerRuleCategory.Economy },
        Switch("--local-hidden-slots", ServerRuleScope.Clans, Loc.Mark("Hide gear for own faction only"),
            Loc.Mark("Other factions always see your gear. With both options off, they see it in PvP zones or when hostile."))
            with { Category = ServerRuleCategory.Clans },
        Switch("--shared-hidden-slots", ServerRuleScope.Clans, Loc.Mark("Hidden gear hides for all"),
            Loc.Mark("A hidden equipment slot is hidden for the other players too.")) with { Category = ServerRuleCategory.Clans },
        Switch("--hide-speed-voters", ServerRuleScope.Clans, Loc.Mark("Hide who votes for a speed"),
            Loc.Mark("Only admins see who votes for which game speed; the other players see how many do."))
            with { Category = ServerRuleCategory.Clans },
        Number("--chat-local-radius", ServerRuleScope.Clans, 1, HubSettings.MostChatLocalRadius,
            Data.World.KenshiCamera.LeashRadius.ToString(CultureInfo.InvariantCulture), Loc.Mark("Local chat range"),
            Loc.Mark("How far a Local chat message carries, in world units.")) with { Category = ServerRuleCategory.Clans },
        Switch("--learn-in-place", ServerRuleScope.Clans, Loc.Mark("Learn in place"),
            Loc.Mark("Blueprints and maps are read where they lie and stay there for the next faction."))
            with { Category = ServerRuleCategory.Clans, BaseGame = "" },
        Switch("--hub-restoration", ServerRuleScope.Clans, Loc.Mark("Hub restoration"),
            Loc.Mark("Shared Hub construction tiers, new shops, guards and housing."))
            with { Category = ServerRuleCategory.Clans },
        Switch("--admin-hub-tier", ServerRuleScope.Clans, Loc.Mark("Admin Hub tier control"),
            Loc.Mark("Allow administrators to change the active Hub restoration tier from F10.")) with
        {
            OnArguments = ["--admin-hub-tier", "on"],
            RequiresSwitch = "hubRestoration",
            Category = ServerRuleCategory.Clans,
        },
        new("--hub-costs", ServerRuleKind.Text, ServerRuleScope.Clans, Loc.Mark("Hub tier costs"),
            Loc.Mark("Customise Cats and item bills for restoration tiers 1 to 5."))
        {
            TakesText = ValidHubCosts,
            RequiresSwitch = "hubRestoration",
            Category = ServerRuleCategory.Clans,
        },
        Switch("--chat-titles", ServerRuleScope.Clans, Loc.Mark("Chat titles"),
            Loc.Mark("Faction chat badge rentals and proofs."))
            with { Category = ServerRuleCategory.Clans },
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

    /// <summary>
    /// Whether <paramref name="value"/> is a valid <c>--hub-costs</c> JSON object (<see cref="ProgressionRules.Parse"/>).
    /// </summary>
    static bool ValidHubCosts(string value)
    {
        try
        {
            ProgressionRules.Parse(value);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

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
    public static void Set(MultiplayerSettings settings, ServerRule rule, string value, string mode = "clans")
    {
        string kept = value.Trim();
        if (kept.Length == 0 || rule.Kind == ServerRuleKind.Choice && kept == rule.DefaultFor(mode)) settings.Rules.Remove(rule.Key);
        else
        {
            if (rule.Key == "sharedHiddenSlots") settings.Rules.Remove("localHiddenSlots");
            if (rule.Key == "localHiddenSlots") settings.Rules.Remove("sharedHiddenSlots");

            settings.Rules[rule.Key] = kept;
        }
    }

    /// <summary>
    /// Whether <paramref name="rule"/> applies to <paramref name="mode"/> and has a stored value differing from that mode's default.
    /// </summary>
    public static bool IsCustom(MultiplayerSettings settings, ServerRule rule, string mode) =>
        Applies(rule, mode) && Value(settings, rule) is { Length: > 0 } value
        && !(rule.Kind == ServerRuleKind.Choice && value == rule.DefaultFor(mode));

    /// <summary>
    /// How many rules applicable to <paramref name="mode"/> have a custom value in <paramref name="settings"/>.
    /// </summary>
    public static int CountSet(MultiplayerSettings settings, string mode)
    {
        int count = 0;
        foreach (var rule in All)
            if (IsCustom(settings, rule, mode)) count++;

        return count;
    }

    /// <summary>
    /// Clears all custom values for rules applicable to <paramref name="mode"/>.
    /// </summary>
    public static void Reset(MultiplayerSettings settings, string mode)
    {
        foreach (var rule in All)
            if (Applies(rule, mode)) settings.Rules.Remove(rule.Key);
    }

    /// <summary>
    /// Whether <paramref name="rule"/> does something in the players' mode <paramref name="mode"/> (<c>coop</c> or <c>clans</c>).
    /// </summary>
    public static bool Applies(ServerRule rule, string mode) => rule.Scope == ServerRuleScope.Both || mode == "clans";

    /// <summary>
    /// Whether <paramref name="rule"/> is active in <paramref name="mode"/> (its mode applies and any required parent switch is on).
    /// </summary>
    public static bool IsEnabled(MultiplayerSettings settings, ServerRule rule, string mode) =>
        Applies(rule, mode) && (rule.RequiresSwitch is null || settings.Rules.GetValueOrDefault(rule.RequiresSwitch, "") == On);

    /// <summary>
    /// Number of tiers customised in a <c>--hub-costs</c> JSON value (0 when blank or invalid).
    /// </summary>
    public static int CountCustomHubTiers(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return 0;

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return 0;

            int count = 0;
            foreach (var _ in doc.RootElement.EnumerateObject()) count++;
            return count;
        }
        catch (System.Text.Json.JsonException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Whether <paramref name="rule"/>'s effective value in <paramref name="mode"/> matches single-player base Kenshi behaviour, with a short
    /// localized badge label; null for multiplayer-only rules.
    /// </summary>
    public static (bool Matches, string Label)? BaseGameStatus(MultiplayerSettings settings, ServerRule rule, string mode)
    {
        if (rule.BaseGame is not { } baseValue) return null;

        string stored = Value(settings, rule);
        string current = rule.Kind == ServerRuleKind.Switch
            ? (stored == On ? On : "")
            : (stored.Length > 0 ? stored : rule.DefaultFor(mode));
        if (rule.EffectiveValue is { } normalize) current = normalize(current, mode);

        bool matches = rule.Kind == ServerRuleKind.Number
            && double.TryParse(current, NumberStyles.Float, CultureInfo.InvariantCulture, out double curNum)
            && double.TryParse(baseValue, NumberStyles.Float, CultureInfo.InvariantCulture, out double baseNum)
            ? curNum == baseNum
            : string.Equals(current, baseValue, StringComparison.Ordinal);

        if (matches) return (true, Loc.Tr("Base game"));

        string shown = FormatBaseValue(rule, baseValue);
        return (false, Loc.Tr("Base game: {1}", shown));
    }

    /// <summary>
    /// Formats a rule's <see cref="ServerRule.BaseGame"/> value for display beside its Host rules caption.
    /// </summary>
    static string FormatBaseValue(ServerRule rule, string baseValue)
    {
        if (rule.Kind == ServerRuleKind.Switch) return baseValue == On ? Loc.Tr("On") : Loc.Tr("Off");
        if (rule.Kind == ServerRuleKind.Choice && rule.Choices is { Count: > 0 } choices)
        {
            foreach (var choice in choices)
                if (choice.Value == baseValue) return Loc.Tr(choice.Label);
        }

        return baseValue.Length > 0 ? baseValue : Loc.Tr("Blank");
    }

    /// <summary>
    /// Moves the rules older files kept as settings of their own into <see cref="MultiplayerSettings.Rules"/>, once: a rule the list has no
    /// value for takes the old setting's, which then goes back to its default.
    /// </summary>
    public static void AdoptOlderSettings(MultiplayerSettings settings)
    {
        // Older switch files stored "true" for explicit opt-in.
        if (settings.Rules.GetValueOrDefault("localRaidSpawns") == On) settings.Rules["localRaidSpawns"] = "on";
        if (settings.Rules.GetValueOrDefault("noCameraLeash") == On) settings.Rules["noCameraLeash"] = "on";
        if (settings.Rules.GetValueOrDefault("vendorRespawn") == On)
            settings.Rules["vendorRespawn"] = Simulation.Population.ShopVendorRespawn.GoneHours.ToString(CultureInfo.InvariantCulture);

        // Migrate legacy master-switch Clans progression layout into independent Hub restoration and Chat titles switches.
        if (settings.Rules.Remove("clanProgression", out string? progression))
        {
            bool enabled = progression == On;
            string oldHub = settings.Rules.GetValueOrDefault("hubRestoration", "");
            string oldTitles = settings.Rules.GetValueOrDefault("chatTitles", "");
            SetMigratedSwitch(settings, "hubRestoration", enabled && oldHub != "off");
            SetMigratedSwitch(settings, "chatTitles", enabled && oldTitles != "off");
        }
        else
        {
            if (settings.Rules.GetValueOrDefault("hubRestoration") is "on" or "off") settings.Rules.Remove("hubRestoration");
            if (settings.Rules.GetValueOrDefault("chatTitles") is "on" or "off") settings.Rules.Remove("chatTitles");
        }

        Adopt(settings, "--freeze-offline", settings.FreezeOffline ? On : "");
        if (settings.Rules.GetValueOrDefault("noOfflineRaids") == On) settings.Rules["noOfflineRaids"] = "on";
        Adopt(settings, "--no-offline-raids", settings.NoOfflineRaids ? "on" : "");
        Adopt(settings, "--no-camera-leash", settings.FreeCamera ? "on" : "");
        Adopt(settings, "--mutual-war", settings.MutualWar ? On : "");
        Adopt(settings, "--learn-in-place", settings.LearnInPlace ? On : "");
        Adopt(settings, "--interaction-time", settings.InteractionTime == 1 ? "" : settings.InteractionTime.ToString(CultureInfo.InvariantCulture));
        Adopt(settings, "--motd", settings.Motd ?? "");

        (settings.FreezeOffline, settings.NoOfflineRaids, settings.FreeCamera, settings.MutualWar, settings.LearnInPlace) = (false, false, false, false, false);
        (settings.InteractionTime, settings.Motd) = (1, null);
    }

    /// <summary>
    /// Sets or removes a migrated switch key in <see cref="MultiplayerSettings.Rules"/>.
    /// </summary>
    static void SetMigratedSwitch(MultiplayerSettings settings, string key, bool on)
    {
        if (on) settings.Rules[key] = On;
        else settings.Rules.Remove(key);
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
    /// The first rule of <paramref name="mode"/> whose kept value the server would refuse (not a number, out of its range, a fraction where it
    /// takes none, a text it cannot read); null when every one is fine.
    /// </summary>
    public static ServerRule? Invalid(MultiplayerSettings settings, string mode) =>
        All.FirstOrDefault(rule => IsEnabled(settings, rule, mode) && !Accepts(rule, Value(settings, rule)));

    /// <summary>
    /// Whether the server takes <paramref name="value"/> for <paramref name="rule"/>: empty (its own), a text the rule takes, or for a number
    /// digits with at most a decimal point (what the server's parse and this one read alike) within the rule's range.
    /// </summary>
    static bool Accepts(ServerRule rule, string value)
    {
        if (value.Length == 0) return true;
        if (rule.Kind != ServerRuleKind.Number) return rule.TakesText?.Invoke(value) != false;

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
        bool hubOn = mode == "clans" && settings.Rules.GetValueOrDefault("hubRestoration", "") == On;
        bool titlesOn = mode == "clans" && settings.Rules.GetValueOrDefault("chatTitles", "") == On;

        foreach (var rule in All.Where(rule => IsEnabled(settings, rule, mode) && IsCustom(settings, rule, mode)))
        {
            if (rule.Option is "--hub-restoration" or "--chat-titles") continue;

            string value = Value(settings, rule);
            if (rule.ValueArguments is { } custom) args.AddRange(custom(value));
            else if (rule.Kind != ServerRuleKind.Switch) args.AddRange([rule.Option, value]);
            else if (value == On) args.AddRange(rule.OnArguments ?? [rule.Option]);
        }

        if (hubOn || titlesOn)
        {
            args.AddRange(["--clan-progression", "on"]);
            args.AddRange(["--hub-restoration", hubOn ? "on" : "off"]);
            args.AddRange(["--chat-titles", titlesOn ? "on" : "off"]);
        }

        return args;
    }

    #endregion
}
