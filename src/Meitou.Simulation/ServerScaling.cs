using Meitou.Data.Gameplay;
using Meitou.Simulation.Navigation;

namespace Meitou.Simulation;

/// <summary>
/// How Clans servers increase the size of hostile raids against player outposts.
/// </summary>
public enum RaidScaling
{
    /// <summary>
    /// Use the campaign's normal strength.
    /// </summary>
    Off,

    /// <summary>
    /// Each additional outpost owned by the defending clan increases the force sent to any of them.
    /// </summary>
    Outposts,

    /// <summary>
    /// Use the targeted settlement's town tier.
    /// </summary>
    Tier,
}

/// <summary>
/// How a dedicated server's world scales to many players (docs/simulation.md "Server scaling"; <b>Engine</b>, not in the original): set as
/// <see cref="WorldSettings.Server"/> by <c>--server</c>. A single player's world has none, and nothing here changes it.
/// </summary>
public sealed record ServerScaling
{
    /// <summary>
    /// Optional Clans progression rules.
    /// </summary>
    public Progression.ProgressionRules Progression { get; init; } = new();

    /// <summary>
    /// Suspend offline factions and protect their characters and buildings.
    /// </summary>
    public bool FreezeOffline { get; init; }

    /// <summary>
    /// Prevent hostile campaigns against offline factions.
    /// </summary>
    public bool NoOfflineRaids { get; init; } = true;

    /// <summary>
    /// Allow wild patrols to spawn closer to characters when the usual clearance is unavailable. Camera clearance stays fixed.
    /// </summary>
    public bool AdaptivePatrolSpawns { get; init; } = true;

    /// <summary>
    /// Encourage wild patrols to stay within two sectors of their spawn when many players keep adjacent zones loaded.
    /// </summary>
    public bool LocalPatrols { get; init; } = true;

    /// <summary>
    /// Maximum concurrent hostile campaigns against players across all factions. Zero holds new raids in the queue.
    /// </summary>
    public int RaidBudget { get; init; } = 20;

    /// <summary>
    /// Prevent NPCs from bashing doors, gates or walls, or picking/cutting locks, to break into an offline faction's buildings or outposts
    /// (<c>--no-offline-break-ins</c>, default on; docs/replication.md "Server rules").
    /// </summary>
    public bool NoOfflineBreakIns { get; init; } = true;

    /// <summary>
    /// Prevent declaring war on (or provoking war against) offline human factions (<c>--no-offline-war</c>; docs/simulation.md "War and peace").
    /// </summary>
    public bool NoOfflineWar { get; init; }

    /// <summary>
    /// A locked cage, pole or peeler of a clan no connected player plays does not hold another clan's player character: it may escape, be set free
    /// or lifted out as from an unlocked one (<c>--offline-cages-open</c>; docs/simulation.md "Offline cages").
    /// </summary>
    public bool OfflineCagesOpen { get; init; }

    /// <summary>
    /// Explicit camera leash policy, or null to follow the server mode.
    /// </summary>
    internal bool? ForceCameraLeashOverride { get; init; }

    /// <summary>
    /// Keep each client camera but an admin's near its own squads (on in Clans unless <c>--no-camera-leash</c>, off in Co-op unless
    /// <c>--force-camera-leash</c>; docs/replication.md "Server rules").
    /// </summary>
    public bool ForceCameraLeash
    {
        get => ForceCameraLeashOverride ?? false;
        init => ForceCameraLeashOverride = value;
    }

    /// <summary>
    /// Whether the server holds non-admin cameras near their own squads for <paramref name="mode"/> (false by default in Co-op, true in Clans).
    /// </summary>
    public bool ForceCameraLeashFor(Player.PlayerMode mode) =>
        ForceCameraLeashOverride ?? mode == Player.PlayerMode.FreeClans;

    /// <summary>
    /// Allow admins to toggle pause with the pause binding (<c>--admin-pause-key</c>).
    /// </summary>
    public bool AdminPauseKey { get; init; }

    /// <summary>
    /// Every client's build gizmo moves a building at most half its size, whatever its own Limit building move distance setting says: on for a
    /// dedicated server unless <c>--free-building-moves</c>, off for one the Host game window started (docs/replication.md "Server rules").
    /// </summary>
    public bool LimitBuildingMoves { get; init; }

    /// <summary>
    /// Equipment slot visibility toggles (<see cref="Items.SetSlotHidden"/>) hide gear only for the owning faction's own view, while other players
    /// see the worn gear normally (<c>--local-hidden-slots</c>).
    /// </summary>
    public bool LocalHiddenSlots { get; init; }

    /// <summary>
    /// Honour hidden slots even for hostile viewers and in PvP zones (<c>--shared-hidden-slots</c>).
    /// </summary>
    public bool SharedHiddenSlots { get; init; }

    /// <summary>
    /// Explicit equipment dye mode, or null to follow the server mode.
    /// </summary>
    internal GearDyeMode? DyeAllGearOverride { get; init; }

    /// <summary>
    /// How player faction gear marked <c>dont colorise</c> handles dyes on this server (<c>--dye-all-gear</c>):
    /// <see cref="GearDyeMode.PerItem"/> by default in Clans, <see cref="GearDyeMode.Off"/> in Co-op.
    /// </summary>
    public GearDyeMode DyeAllGear
    {
        get => DyeAllGearOverride ?? GearDyeMode.PerItem;
        init => DyeAllGearOverride = value;
    }

    /// <summary>
    /// Equipment dye mode for <paramref name="mode"/> (<see cref="GearDyeMode.Off"/> by default in Co-op,
    /// <see cref="GearDyeMode.PerItem"/> in Clans).
    /// </summary>
    public GearDyeMode DyeAllGearFor(Player.PlayerMode mode) =>
        DyeAllGearOverride ?? (mode == Player.PlayerMode.FreeClans ? GearDyeMode.PerItem : GearDyeMode.Off);

    /// <summary>
    /// Blueprints and map items are read in place for the reader's faction and never move (docs/game/loot-recovery.md "Learn in place").
    /// </summary>
    public bool LearnInPlace { get; init; }

    /// <summary>
    /// Maximum shop guard pursuit distance in metres.
    /// </summary>
    public const float MaxVendorLeash = 500;

    /// <summary>
    /// Shop guard radius in metres when Clans uses the server default.
    /// </summary>
    public const int DefaultVendorLeash = 30;

    /// <summary>
    /// Explicit shop guard radius in metres. Zero disables the shop limits for the whole squad.
    /// </summary>
    public float? VendorLeash { get; init; }

    /// <summary>
    /// Shop guard radius in metres. Co-op keeps unrestricted pursuit unless explicitly enabled.
    /// </summary>
    public float VendorLeashFor(Player.PlayerMode mode) =>
        VendorLeash ?? (mode == Player.PlayerMode.FreeClans ? DefaultVendorLeash : 0);

    /// <summary>
    /// Whether vendor respawn is enabled (<see cref="VendorRespawnHours"/> greater than 0). Setting <c>true</c> uses
    /// <see cref="Population.ShopVendorRespawn.GoneHours"/>.
    /// </summary>
    public bool VendorRespawn
    {
        get => VendorRespawnHours > 0;
        init => VendorRespawnHours = value ? (float)Population.ShopVendorRespawn.GoneHours : 0;
    }

    /// <summary>
    /// A town shop whose vendor has been dead, held captive or out of its squad for this many game hours gets a new one, and the old one trades no
    /// more (<c>--vendor-respawn</c>; docs/simulation.md "Vendor respawn"). From 0 (off) to <see cref="MaxRespawnHours"/>.
    /// </summary>
    public float VendorRespawnHours { get; init; }

    /// <summary>
    /// NPC traders restock at midnight and the trader window shows the time left (<c>--daily-restock</c>; docs/simulation.md "Daily restock").
    /// With the rule off, shops use the template's <c>vendors refresh time</c> from each fill, as in the game.
    /// </summary>
    public bool DailyRestock { get; init; }

    /// <summary>
    /// Top up an NPC customer squad to its last waged member's pay on the first shopping attempt of each game day.
    /// </summary>
    public bool DailyNpcWages { get; init; }

    /// <summary>
    /// Explicit daily shopping budget in cats for unwaged NPC customer squads, or null to follow the server mode.
    /// </summary>
    internal int? NpcShoppingAllowanceOverride { get; init; }

    /// <summary>
    /// Daily shopping budget in cats for NPC customer squads without wages. Zero disables it.
    /// </summary>
    public int NpcShoppingAllowance
    {
        get => NpcShoppingAllowanceOverride ?? 2000;
        init => NpcShoppingAllowanceOverride = value;
    }

    /// <summary>
    /// Daily shopping allowance in cats for <paramref name="mode"/> (0 by default in Co-op, 2000 in Clans).
    /// </summary>
    public int NpcShoppingAllowanceFor(Player.PlayerMode mode) =>
        NpcShoppingAllowanceOverride ?? (mode == Player.PlayerMode.FreeClans ? 2000 : 0);

    /// <summary>
    /// NPC shoppers consume purchases at the counter without occupying inventory space.
    /// </summary>
    public bool NpcConsumePurchases { get; init; }

    /// <summary>
    /// Proposed percentage ceiling of normal item price that NPC shoppers will pay at player counters when enabled.
    /// </summary>
    public const int DefaultNpcPriceCeilingPercent = 150;

    /// <summary>
    /// Highest allowed value for <see cref="NpcPriceCeilingPercent"/>.
    /// </summary>
    public const int MaxNpcPriceCeilingPercent = 10000;

    /// <summary>
    /// Maximum percentage of normal item price that NPC shoppers may pay at player counters (<c>--npc-price-ceiling</c>; 0 disables, proposed 150).
    /// </summary>
    public int NpcPriceCeilingPercent { get; init; }

    /// <summary>
    /// Proposed inactive buy-order lifetime in real days when <see cref="MarketOrderExpiryDays"/> is enabled.
    /// </summary>
    public const float DefaultMarketOrderExpiryDays = 7;

    /// <summary>
    /// Highest allowed value for <see cref="MarketOrderExpiryDays"/> (10 real years).
    /// </summary>
    public const float MaxMarketOrderExpiryDays = 3650;

    /// <summary>
    /// Expire inactive player shop buy orders after this many real days (<c>--market-order-expiry</c>; 0 disables, proposed 7).
    /// </summary>
    public float MarketOrderExpiryDays { get; init; }

    /// <summary>
    /// Hide unfunded player shop buy orders and cap advertised quantities to what the owning faction can afford (<c>--hide-unfunded-buy-orders</c>).
    /// </summary>
    public bool HideUnfundedBuyOrders { get; init; }

    /// <summary>
    /// Suspend player shops owned by inactive or dissolved factions using <see cref="AbandonedHouseReclaimDays"/>, resuming on return
    /// (<c>--suspend-abandoned-shops</c>).
    /// </summary>
    public bool SuspendAbandonedShops { get; init; }

    /// <summary>
    /// Default daily upkeep rate in percent on player-owned NPC-town real estate (<see cref="TownPropertyUpkeepPercent"/>).
    /// </summary>
    public const float DefaultTownPropertyUpkeepPercent = 2;

    /// <summary>
    /// Explicit city town-house buyback percentage, or null to follow the server mode.
    /// </summary>
    internal float? TownHouseBuybackOverride { get; init; }

    /// <summary>
    /// Percentage of a town house's current city price refunded when the owner sells it back. Zero disables city purchases.
    /// </summary>
    public float TownHouseBuybackPercent
    {
        get => TownHouseBuybackOverride ?? 75;
        init => TownHouseBuybackOverride = value;
    }

    /// <summary>
    /// Town house city buyback percentage for <paramref name="mode"/> (0 by default in Co-op, 75 in Clans).
    /// </summary>
    public float TownHouseBuybackFor(Player.PlayerMode mode) =>
        TownHouseBuybackOverride ?? (mode == Player.PlayerMode.FreeClans ? 75 : 0);

    /// <summary>
    /// Maximum percentage of the city price for house returns or the assessed value for daily upkeep.
    /// </summary>
    public const float MaxTaxPercent = 100;

    /// <summary>
    /// Explicit daily upkeep rate in percent on player-owned NPC-town real estate, or null to follow the server mode.
    /// </summary>
    internal float? TownPropertyUpkeepOverride { get; init; }

    /// <summary>
    /// Daily percentage upkeep charged per in-game day on player-owned NPC-town real estate from its reference value
    /// (<c>--town-property-upkeep</c>; default 2 in Clans, 0 in Co-op, 0 disables).
    /// </summary>
    public float TownPropertyUpkeepPercent
    {
        get => TownPropertyUpkeepOverride ?? DefaultTownPropertyUpkeepPercent;
        init => TownPropertyUpkeepOverride = value;
    }

    /// <summary>
    /// Daily town property upkeep percentage for <paramref name="mode"/> (0 by default in Co-op, <see cref="DefaultTownPropertyUpkeepPercent"/> in Clans).
    /// </summary>
    public float TownPropertyUpkeepFor(Player.PlayerMode mode) =>
        TownPropertyUpkeepOverride ?? (mode == Player.PlayerMode.FreeClans ? DefaultTownPropertyUpkeepPercent : 0);

    /// <summary>
    /// Daily base price per outpost tier. Null selects the mode default. All zero disables Clans expansion and founding fees too.
    /// </summary>
    public OutpostPrices? OutpostUpkeep { get; init; }

    /// <summary>
    /// Charge property and outpost upkeep at midnight even when the faction has no online member (<c>--offline-upkeep</c>; default off).
    /// </summary>
    public bool OfflineUpkeep { get; init; }

    /// <summary>
    /// Skip recurring house lease and inn rental charges when the tenant has no online member (<c>--no-offline-rent</c>; default off).
    /// </summary>
    public bool NoOfflineRent { get; init; }

    /// <summary>
    /// Game hours an overdue house lease or inn rental rent is retried before ending (<c>--rent-grace-hours</c>; default 24, 0 ends immediately).
    /// </summary>
    public float RentGraceHours { get; init; } = (float)Construction.HouseLeases.GraceHours;

    /// <summary>
    /// Bill NPC-town property upkeep, outpost upkeep, house leases and inn rentals per real UTC day (24 real hours) instead of per in-game day
    /// (<c>--real-day-billing</c>; default off).
    /// </summary>
    public bool RealDayBilling { get; init; }

    /// <summary>
    /// Former trader time limit switch retained for mods built against 0.39.1. Shared traders ignore it.
    /// </summary>
    public bool TraderTimeLimit { get; init; }

    /// <summary>
    /// Former trading allowance in seconds, retained for mod compatibility and ignored by shared traders.
    /// </summary>
    public int TraderTimeSeconds { get; init; } = 60;

    /// <summary>
    /// Former trading window in seconds, retained for mod compatibility and ignored by shared traders.
    /// </summary>
    public int TraderWindowSeconds { get; init; } = 300;

    /// <summary>
    /// The game hours between world midnights with <see cref="DailyRestock"/>.
    /// </summary>
    public const float DailyRestockHours = 24;

    /// <summary>
    /// Each player faction trades with its own share of an NPC trader's purse, set anew for all at each fill, so one player's sales do not empty it
    /// for the rest (<c>--per-player-vendor-cats</c>; docs/simulation.md "Per-player vendor cats"); off: one purse, as in the game.
    /// </summary>
    public bool PerPlayerVendorCats { get; init; }

    /// <summary>
    /// Lowest multiplier accepted by <see cref="VendorStockMult"/>.
    /// </summary>
    public const float MinVendorStockMult = 0.1f;

    /// <summary>
    /// Highest multiplier accepted by <see cref="VendorStockMult"/>.
    /// </summary>
    public const float MaxVendorStockMult = 10;

    /// <summary>
    /// Multiplier on the item count rolled when stocking or restocking NPC vendor shops (<c>--vendor-stock-mult</c>; default 1, as in the game).
    /// </summary>
    public float VendorStockMult { get; init; } = 1;

    /// <summary>
    /// Explicit simultaneous melee attackers per NPC boss, or null to follow the server mode. Zero uses the game's normal attack slots.
    /// </summary>
    internal int? BossAttackSlotsOverride { get; init; }

    /// <summary>
    /// Maximum simultaneous melee attackers per NPC boss, independent of race and ordinary attack slots (0: use the game's normal slots).
    /// </summary>
    public int BossAttackSlots
    {
        get => BossAttackSlotsOverride ?? 1;
        init => BossAttackSlotsOverride = value;
    }

    /// <summary>
    /// Simultaneous melee attackers per NPC boss for <paramref name="mode"/> (0 by default in Co-op to use normal game slots, 1 in Clans).
    /// </summary>
    public int BossAttackSlotsFor(Player.PlayerMode mode) =>
        BossAttackSlotsOverride ?? (mode == Player.PlayerMode.FreeClans ? 1 : 0);

    /// <summary>
    /// A unique character dead, imprisoned or unconscious for this many game hours is made again, and its old body is a unique no more (<c>--boss-respawn</c>;
    /// docs/simulation.md "Boss respawn"); 0, the default: never, as in the game. From 0 to <see cref="MaxBossRespawnHours"/>.
    /// </summary>
    public float BossRespawnHours { get; init; }

    /// <summary>
    /// The most <see cref="BossRespawnHours"/> may be (engine choice: 100 game days).
    /// </summary>
    public const float MaxBossRespawnHours = 2400;

    /// <summary>
    /// Maximum pursuit distance from the boss's building in metres, also the server default.
    /// </summary>
    public const float MaxBossLeash = 500;

    /// <summary>
    /// Explicit pursuit radius in metres for resident bosses and their guards, or null to follow the server mode.
    /// </summary>
    internal float? BossLeashOverride { get; init; }

    /// <summary>
    /// Pursuit radius in metres for resident bosses and their guards. Zero allows unrestricted pursuit.
    /// </summary>
    public float BossLeash
    {
        get => BossLeashOverride ?? MaxBossLeash;
        init => BossLeashOverride = value;
    }

    /// <summary>
    /// Pursuit radius in metres for <paramref name="mode"/> (0 by default in Co-op, <see cref="MaxBossLeash"/> in Clans).
    /// </summary>
    public float BossLeashFor(Player.PlayerMode mode) =>
        BossLeashOverride ?? (mode == Player.PlayerMode.FreeClans ? MaxBossLeash : 0);

    /// <summary>
    /// What the guards of a living boss at home are multiplied by (<c>--boss-guards</c>; docs/simulation.md "Boss guards"): each guard squad is
    /// brought to its template's most members times this; 1, the default: as in the game. From 1 to <see cref="MaxBossGuardFactor"/>.
    /// </summary>
    public float BossGuardFactor { get; init; } = 1;

    /// <summary>
    /// The most <see cref="BossGuardFactor"/> may be (engine choice).
    /// </summary>
    public const float MaxBossGuardFactor = 10;

    /// <summary>
    /// Boosted guards under their size for this many game hours are made again up to it (<c>--boss-guard-respawn</c>; docs/simulation.md "Boss
    /// guards"); 0, the default: never, the boost is given once. From 0 to <see cref="MaxRespawnHours"/>.
    /// </summary>
    public float BossGuardRespawnHours { get; init; }

    /// <summary>
    /// A nest wiped out for this many game hours stands again as a new nest (<c>--nest-respawn</c>; docs/simulation.md "Nest respawn"); 0, the
    /// default: never, as in the game. From 0 to <see cref="MaxRespawnHours"/>.
    /// </summary>
    public float NestRespawnHours { get; init; }

    /// <summary>
    /// Try a new location in the same zone when a nest respawns on the server.
    /// </summary>
    public bool RelocateNests { get; init; }

    /// <summary>
    /// Loot comes back after this many game hours (<c>--loot-respawn</c>; docs/simulation.md "Loot respawn"): a camp's laid items after one was
    /// first found gone, a home's container stock after a player first opened one of its containers; 0, the default: never, as in the game. From
    /// 0 to <see cref="MaxRespawnHours"/>.
    /// </summary>
    public float LootRespawnHours { get; init; }

    /// <summary>
    /// Tie guarded lab container refills to restoring missing non-unique spider defenders once all players leave the site
    /// (<c>--guard-lab-loot</c>; docs/simulation.md "Loot respawn"). Off by default; inactive when <see cref="LootRespawnHours"/> is 0.
    /// </summary>
    public bool GuardLabLoot { get; init; }

    /// <summary>
    /// A town's artifacts and its homes' special items gone from its containers are put back after this many game hours
    /// (<c>--unique-respawn</c>; docs/simulation.md "Unique respawn"); 0, the default: never, as in the game. From 0 to
    /// <see cref="MaxRespawnHours"/>.
    /// </summary>
    public float UniqueRespawnHours { get; init; }

    /// <summary>
    /// Explicit bar recruit respawn interval in game hours, or null to follow the server mode.
    /// </summary>
    internal float? BarRecruitRespawnOverride { get; init; }

    /// <summary>
    /// A living non-player town's depleted non-unique bar recruit squads are replenished after this many game hours
    /// (<c>--bar-recruit-respawn</c>; docs/simulation.md "Bar recruit respawn"). Set to 0 to disable. From 0 to
    /// <see cref="MaxRespawnHours"/>.
    /// </summary>
    public float BarRecruitRespawnHours
    {
        get => BarRecruitRespawnOverride ?? 24;
        init => BarRecruitRespawnOverride = value;
    }

    /// <summary>
    /// Bar recruit respawn interval in game hours for <paramref name="mode"/> (0 by default in Co-op, 24 in Clans).
    /// </summary>
    public float BarRecruitRespawnFor(Player.PlayerMode mode) =>
        BarRecruitRespawnOverride ?? (mode == Player.PlayerMode.FreeClans ? 24 : 0);

    /// <summary>
    /// Explicit bar recruit despawn interval in game hours, or null to follow the server mode.
    /// </summary>
    internal float? BarRecruitDespawnOverride { get; init; }

    /// <summary>
    /// Unhired non-unique bar recruits in living non-player towns despawn after this many game hours to free their slot for replenishment
    /// (<c>--bar-recruit-despawn</c>; docs/simulation.md "Bar recruit respawn"). Set to 0 to disable. From 0 to
    /// <see cref="MaxRespawnHours"/>.
    /// </summary>
    public float BarRecruitDespawnHours
    {
        get => BarRecruitDespawnOverride ?? 48;
        init => BarRecruitDespawnOverride = value;
    }

    /// <summary>
    /// Bar recruit despawn interval in game hours for <paramref name="mode"/> (0 by default in Co-op, 48 in Clans).
    /// </summary>
    public float BarRecruitDespawnFor(Player.PlayerMode mode) =>
        BarRecruitDespawnOverride ?? (mode == Player.PlayerMode.FreeClans ? 48 : 0);

    /// <summary>
    /// Explicit NPC redress interval in game hours, or null to follow the server mode.
    /// </summary>
    internal float? NpcRedressOverride { get; init; }

    /// <summary>
    /// An NPC whose worn gear a player took gets its record's clothes, armour and weapons again in the emptied slots after this many game hours
    /// (<c>--npc-redress</c>; docs/simulation.md "NPC redress"). Set to 0 to disable. From 0 to <see cref="MaxRespawnHours"/>.
    /// </summary>
    public float NpcRedressHours
    {
        get => NpcRedressOverride ?? 24;
        init => NpcRedressOverride = value;
    }

    /// <summary>
    /// NPC redress interval in game hours for <paramref name="mode"/> (0 by default in Co-op, 24 in Clans).
    /// </summary>
    public float NpcRedressFor(Player.PlayerMode mode) =>
        NpcRedressOverride ?? (mode == Player.PlayerMode.FreeClans ? 24 : 0);

    /// <summary>
    /// Explicit boss re-gear interval in game hours, or null to follow the server mode.
    /// </summary>
    internal float? BossRegearOverride { get; init; }

    /// <summary>
    /// A unique boss whose worn gear a player took (all or part of it) gets its record's clothes, armour and weapons again in the emptied slots
    /// after this many game hours unless kidnapped (<c>--boss-regear</c>; docs/simulation.md "NPC redress"). Set to 0 to disable. From 0 to
    /// <see cref="MaxRespawnHours"/>.
    /// </summary>
    public float BossRegearHours
    {
        get => BossRegearOverride ?? 72;
        init => BossRegearOverride = value;
    }

    /// <summary>
    /// Boss re-gear interval in game hours for <paramref name="mode"/> (0 by default in Co-op, 72 in Clans).
    /// </summary>
    public float BossRegearFor(Player.PlayerMode mode) =>
        BossRegearOverride ?? (mode == Player.PlayerMode.FreeClans ? 72 : 0);

    /// <summary>
    /// Explicit town guard respawn interval in game hours, or null to follow the server mode.
    /// </summary>
    internal float? TownGuardRespawnOverride { get; init; }

    /// <summary>
    /// Replace missing town guards after this many game hours (0 disables).
    /// </summary>
    public float TownGuardRespawnHours
    {
        get => TownGuardRespawnOverride ?? 72;
        init => TownGuardRespawnOverride = value;
    }

    /// <summary>
    /// Town guard respawn interval in game hours for <paramref name="mode"/> (0 by default in Co-op, 72 in Clans).
    /// </summary>
    public float TownGuardRespawnFor(Player.PlayerMode mode) =>
        TownGuardRespawnOverride ?? (mode == Player.PlayerMode.FreeClans ? 72 : 0);

    /// <summary>
    /// Explicit police respawn interval in game hours, or null to follow the server mode.
    /// </summary>
    internal float? PoliceRespawnOverride { get; init; }

    /// <summary>
    /// Replace police chiefs and bounty collectors after this many game hours (0 disables).
    /// </summary>
    public float PoliceRespawnHours
    {
        get => PoliceRespawnOverride ?? 48;
        init => PoliceRespawnOverride = value;
    }

    /// <summary>
    /// Police respawn interval in game hours for <paramref name="mode"/> (0 by default in Co-op, 48 in Clans).
    /// </summary>
    public float PoliceRespawnFor(Player.PlayerMode mode) =>
        PoliceRespawnOverride ?? (mode == Player.PlayerMode.FreeClans ? 48 : 0);

    /// <summary>
    /// Explicit civilian respawn interval in game hours, or null to follow the server mode.
    /// </summary>
    internal float? CivilianRespawnOverride { get; init; }

    /// <summary>
    /// Replenish missing civilian residents after this many game hours (0 disables).
    /// </summary>
    public float CivilianRespawnHours
    {
        get => CivilianRespawnOverride ?? 8;
        init => CivilianRespawnOverride = value;
    }

    /// <summary>
    /// Civilian respawn interval in game hours for <paramref name="mode"/> (0 by default in Co-op, 8 in Clans).
    /// </summary>
    public float CivilianRespawnFor(Player.PlayerMode mode) =>
        CivilianRespawnOverride ?? (mode == Player.PlayerMode.FreeClans ? 8 : 0);

    /// <summary>
    /// Explicit NPC prosthetics interval in game hours, or null to follow the server mode.
    /// </summary>
    internal float? NpcProstheticsOverride { get; init; }

    /// <summary>
    /// Fit prosthetics to NPCs with missing limbs after this many game hours (0 disables).
    /// </summary>
    public float NpcProstheticsHours
    {
        get => NpcProstheticsOverride ?? 72;
        init => NpcProstheticsOverride = value;
    }

    /// <summary>
    /// NPC prosthetics interval in game hours for <paramref name="mode"/> (0 by default in Co-op, 72 in Clans).
    /// </summary>
    public float NpcProstheticsFor(Player.PlayerMode mode) =>
        NpcProstheticsOverride ?? (mode == Player.PlayerMode.FreeClans ? 72 : 0);

    /// <summary>
    /// Explicit stranded NPC return-home interval in game hours, or null to follow the server mode.
    /// </summary>
    internal float? NpcReturnHomeOverride { get; init; }

    /// <summary>
    /// Return stranded town residents after inactivity after this many game hours (0 disables).
    /// </summary>
    public float NpcReturnHomeHours
    {
        get => NpcReturnHomeOverride ?? 24;
        init => NpcReturnHomeOverride = value;
    }

    /// <summary>
    /// Stranded NPC return-home interval in game hours for <paramref name="mode"/> (0 by default in Co-op, 24 in Clans).
    /// </summary>
    public float NpcReturnHomeFor(Player.PlayerMode mode) =>
        NpcReturnHomeOverride ?? (mode == Player.PlayerMode.FreeClans ? 24 : 0);

    /// <summary>
    /// Explicit dead NPC prisoner decay interval in game hours, or null to follow the server mode.
    /// </summary>
    internal float? PrisonerDecayOverride { get; init; }

    /// <summary>
    /// Remove dead NPC prisoners from cages after this many game hours (0 disables).
    /// </summary>
    public float PrisonerDecayHours
    {
        get => PrisonerDecayOverride ?? 12;
        init => PrisonerDecayOverride = value;
    }

    /// <summary>
    /// Dead NPC prisoner decay interval in game hours for <paramref name="mode"/> (0 by default in Co-op, 12 in Clans).
    /// </summary>
    public float PrisonerDecayFor(Player.PlayerMode mode) =>
        PrisonerDecayOverride ?? (mode == Player.PlayerMode.FreeClans ? 12 : 0);

    /// <summary>
    /// Explicit orphaned NPC slave release toggle, or null to follow the server mode.
    /// </summary>
    internal bool? FreeOrphanedSlavesOverride { get; init; }

    /// <summary>
    /// Free NPC slaves when their entire captor squad dies.
    /// </summary>
    public bool FreeOrphanedSlaves
    {
        get => FreeOrphanedSlavesOverride ?? true;
        init => FreeOrphanedSlavesOverride = value;
    }

    /// <summary>
    /// Whether orphaned NPC slaves are automatically freed for <paramref name="mode"/> (false by default in Co-op, true in Clans).
    /// </summary>
    public bool FreeOrphanedSlavesFor(Player.PlayerMode mode) =>
        FreeOrphanedSlavesOverride ?? mode == Player.PlayerMode.FreeClans;

    /// <summary>
    /// Explicit NPC gate repair interval in game hours, or null to follow the server mode.
    /// </summary>
    internal float? NpcGateRepairOverride { get; init; }

    /// <summary>
    /// Repair broken NPC town gates after this many game hours (<c>--npc-gate-repair</c>; 0 disables).
    /// </summary>
    public float NpcGateRepairHours
    {
        get => NpcGateRepairOverride ?? 24;
        init => NpcGateRepairOverride = value;
    }

    /// <summary>
    /// NPC gate repair interval in game hours for <paramref name="mode"/> (0 by default in Co-op, 24 in Clans).
    /// </summary>
    public float NpcGateRepairFor(Player.PlayerMode mode) =>
        NpcGateRepairOverride ?? (mode == Player.PlayerMode.FreeClans ? 24 : 0);

    /// <summary>
    /// Explicit overnight NPC door repair toggle, or null to follow the server mode.
    /// </summary>
    internal bool? NpcDoorRepairOverride { get; init; }

    /// <summary>
    /// Repair destroyed or damaged NPC doors overnight (<c>--npc-door-repair</c>).
    /// </summary>
    public bool NpcDoorRepair
    {
        get => NpcDoorRepairOverride ?? true;
        init => NpcDoorRepairOverride = value;
    }

    /// <summary>
    /// Whether overnight NPC door repair is active for <paramref name="mode"/> (false by default in Co-op, true in Clans).
    /// </summary>
    public bool NpcDoorRepairFor(Player.PlayerMode mode) =>
        NpcDoorRepairOverride ?? mode == Player.PlayerMode.FreeClans;

    /// <summary>
    /// Explicit NPC building repair interval in game hours, or null to follow the server mode.
    /// </summary>
    internal float? NpcBuildingRepairOverride { get; init; }

    /// <summary>
    /// Gradually repair damaged NPC buildings while out of combat, in game hours from empty to full (<c>--npc-building-repair</c>; 0 disables).
    /// </summary>
    public float NpcBuildingRepairHours
    {
        get => NpcBuildingRepairOverride ?? 24;
        init => NpcBuildingRepairOverride = value;
    }

    /// <summary>
    /// NPC building repair interval in game hours for <paramref name="mode"/> (0 by default in Co-op, 24 in Clans).
    /// </summary>
    public float NpcBuildingRepairFor(Player.PlayerMode mode) =>
        NpcBuildingRepairOverride ?? (mode == Player.PlayerMode.FreeClans ? 24 : 0);

    /// <summary>
    /// Explicit NPC turret repair interval in game hours, or null to follow the server mode.
    /// </summary>
    internal float? NpcTurretRepairOverride { get; init; }

    /// <summary>
    /// Repair broken NPC turret sites after this many game hours (<c>--npc-turret-repair</c>; 0 disables).
    /// </summary>
    public float NpcTurretRepairHours
    {
        get => NpcTurretRepairOverride ?? 48;
        init => NpcTurretRepairOverride = value;
    }

    /// <summary>
    /// NPC turret repair interval in game hours for <paramref name="mode"/> (0 by default in Co-op, 48 in Clans).
    /// </summary>
    public float NpcTurretRepairFor(Player.PlayerMode mode) =>
        NpcTurretRepairOverride ?? (mode == Player.PlayerMode.FreeClans ? 48 : 0);

    /// <summary>
    /// Explicit abandoned house reclaim threshold in real days, or null to follow the server mode.
    /// </summary>
    internal float? AbandonedHouseReclaimOverride { get; init; }

    /// <summary>
    /// Reclaim abandoned player-owned city houses after this many real days of clan inactivity (<c>--abandoned-house-reclaim</c>; 0 disables).
    /// </summary>
    public float AbandonedHouseReclaimDays
    {
        get => AbandonedHouseReclaimOverride ?? 14;
        init => AbandonedHouseReclaimOverride = value;
    }

    /// <summary>
    /// Abandoned house reclaim threshold in real days for <paramref name="mode"/> (0 by default in Co-op, 14 in Clans).
    /// </summary>
    public float AbandonedHouseReclaimFor(Player.PlayerMode mode) =>
        AbandonedHouseReclaimOverride ?? (mode == Player.PlayerMode.FreeClans ? 14 : 0);

    /// <summary>
    /// Explicit abandoned building dismantle threshold in real days, or null to follow the server mode.
    /// </summary>
    internal float? AbandonedBuildingDismantleOverride { get; init; }

    /// <summary>
    /// Automatically dismantle player-built buildings of solo, unallied factions after this many real days of inactivity
    /// (<c>--abandoned-building-dismantle</c>; default 7 in Clans, 0 in Co-op, 0 disables). Refunded ingredients move to the faction's claimable
    /// <see cref="Construction.DismantleStash"/>.
    /// </summary>
    public float AbandonedBuildingDismantleDays
    {
        get => AbandonedBuildingDismantleOverride ?? 7;
        init => AbandonedBuildingDismantleOverride = value;
    }

    /// <summary>
    /// Abandoned building dismantle threshold in real days for <paramref name="mode"/> (0 by default in Co-op, 7 in Clans).
    /// </summary>
    public float AbandonedBuildingDismantleFor(Player.PlayerMode mode) =>
        AbandonedBuildingDismantleOverride ?? (mode == Player.PlayerMode.FreeClans ? 7 : 0);

    /// <summary>
    /// The most <see cref="AbandonedHouseReclaimDays"/> may be (engine choice: 10 real years).
    /// </summary>
    public const float MaxAbandonedHouseReclaimDays = 3650;

    /// <summary>
    /// Explicit empty player outpost removal toggle, or null to follow the server mode.
    /// </summary>
    internal bool? RemoveEmptyOutpostsOverride { get; init; }

    /// <summary>
    /// Remove player outposts once no meaningful structures remain (<c>--remove-empty-outposts</c>).
    /// </summary>
    public bool RemoveEmptyOutposts
    {
        get => RemoveEmptyOutpostsOverride ?? true;
        init => RemoveEmptyOutpostsOverride = value;
    }

    /// <summary>
    /// Whether empty player outposts are removed automatically for <paramref name="mode"/> (false by default in Co-op, true in Clans).
    /// </summary>
    public bool RemoveEmptyOutpostsFor(Player.PlayerMode mode) =>
        RemoveEmptyOutpostsOverride ?? mode == Player.PlayerMode.FreeClans;

    /// <summary>
    /// The notice a reclaim by eminent domain gives the house's holder, in game hours (<c>--reclaim-notice</c>; docs/simulation.md "Eminent
    /// domain"); <see cref="Construction.HouseReclaims.DefaultNoticeHours"/> by default. From 0 (at once) to <see cref="MaxRespawnHours"/>.
    /// </summary>
    public float ReclaimNoticeHours { get; init; } = Construction.HouseReclaims.DefaultNoticeHours;

    /// <summary>
    /// The most the nest, loot and unique respawn hours may be (engine choice: 100 game days, as <see cref="MaxBossRespawnHours"/>).
    /// </summary>
    public const float MaxRespawnHours = 2400;

    /// <summary>
    /// Lost blueprint recovery's delay in game days (<c>--blueprint-recovery</c>; docs/game/loot-recovery.md): an ordinary blueprint a one-time loot
    /// site placed comes back once in its container this long after its last copy anywhere was destroyed; 0, the default: never, as in the game.
    /// 0 or from <see cref="Trading.LootRecovery.MinDelayDays"/> to <see cref="Trading.LootRecovery.MaxDelayDays"/>.
    /// </summary>
    public float BlueprintRecoveryDays { get; init; }

    /// <summary>
    /// No town changes to one of its <c>override town</c> versions, whatever the world states say (<c>--no-takeovers</c>; docs/simulation.md "No
    /// takeovers"): a boss's death leaves its town as it is.
    /// </summary>
    public bool NoTakeovers { get; init; }

    /// <summary>
    /// Deeds, witnessed crimes and dialogue change the relations between two factions no human plays, as in the original
    /// (<c>--npc-relations-change</c>; docs/simulation.md "Fixed NPC relations"). Off by default: on a server those relations stay as they are.
    /// </summary>
    public bool NpcRelationsChange { get; init; }

    /// <summary>
    /// Resident NPCs (such as Shinobi Thieves) defend allied players against the host town's guards, as in the original
    /// (<c>--npc-ally-town-fights</c>; docs/simulation.md "Fixed NPC relations"). Off by default on a Clans server so one player's crime in a city
    /// does not pull resident NPCs and town guards into a prolonged brawl.
    /// </summary>
    public bool NpcAllyTownFights { get; init; }

    /// <summary>
    /// No boss is knocked out from behind or kidnapped in its sleep (<c>--no-boss-assassination</c>; docs/simulation.md "No boss assassination"):
    /// the chance against a unique character no player plays is 0, and the pointer says why.
    /// </summary>
    public bool NoBossAssassination { get; init; }

    /// <summary>
    /// The server sends no feedback saves (<c>--no-feedback-saves</c>; docs/feedback.md "Multiplayer"): a player's feedback report goes without the
    /// world, and the form says so before sending.
    /// </summary>
    public bool NoFeedbackSaves { get; init; }

    /// <summary>
    /// Any seated player may quicksave and quickload the server with the <c>/quicksave</c> and <c>/quickload</c> chat commands, in the players' own
    /// slot and in Clans only an admin's (<c>--player-quicksaves</c>; docs/replication.md "Chat"): a load rewinds the world for everyone and a save
    /// overwrites what it would return to, so the hub carries one of each kind at most once per <see cref="Replication.Hub.HubHost.QuickGap"/>.
    /// </summary>
    public bool PlayerQuicksaves { get; init; }

    /// <summary>
    /// Proximity voice chat is enabled on this server (on by default, off with <c>--no-voice</c>; docs/replication.md "Proximity voice chat").
    /// </summary>
    public bool VoiceChat { get; init; } = true;

    /// <summary>
    /// Default proximity voice falloff radius in world units (<c>--voice-radius</c>): matches Local chat (<see cref="Data.World.KenshiCamera.LeashRadius"/>).
    /// </summary>
    public const float DefaultVoiceRadius = Data.World.KenshiCamera.LeashRadius;

    /// <summary>
    /// Bounds of <see cref="VoiceRadius"/> in world units (matching <c>--chat-local-radius</c>).
    /// </summary>
    public const float MinVoiceRadius = 1, MaxVoiceRadius = Replication.Hub.HubSettings.MostChatLocalRadius;

    /// <summary>
    /// How far proximity voice chat carries from the speaker, in world units (<c>--voice-radius</c>; default <see cref="DefaultVoiceRadius"/>).
    /// </summary>
    public float VoiceRadius { get; init; } = DefaultVoiceRadius;

    /// <summary>
    /// Additional starting towns offered at character creation, by comma-separated name or record id.
    /// </summary>
    public string? SpawnTowns { get; init; }

    /// <summary>
    /// The stats of the players' start characters, one level or a range (<c>--start-stats</c>); null keeps the game start's own.
    /// </summary>
    public Population.StartStats? StartStats { get; init; }

    /// <summary>
    /// No landlords (<c>--no-landlords</c>; docs/simulation.md "Eminent domain"): no house of an outpost is a property of its own (sold, given or
    /// traded apart from its outpost, holding its gates), nobody reclaims a house by eminent domain and nothing is rented out ("Renting"). Off by
    /// default.
    /// </summary>
    public bool NoLandlords { get; init; }

    /// <summary>
    /// Blocks placing or moving exterior buildings within <see cref="Data.Gameplay.Construction.PlacementRules.RoadBlockMargin"/> beyond any road's
    /// half-width (<c>--no-road-building</c>; docs/replication.md "Server rules"). Off by default.
    /// </summary>
    public bool NoRoadBuilding { get; init; }

    /// <summary>
    /// Default house cap per town (<see cref="MaxHousesPerTown"/>).
    /// </summary>
    public const int DefaultMaxHousesPerTown = 1;

    /// <summary>
    /// The most houses one human faction may own or rent in one town (<c>--max-houses-per-town</c>; docs/simulation.md "House cap"); default 1,
    /// 0: no cap. From 0 to <see cref="MaxHouseCap"/>.
    /// </summary>
    public int MaxHousesPerTown { get; init; } = DefaultMaxHousesPerTown;

    /// <summary>
    /// The highest house cap a server may set.
    /// </summary>
    public const int MaxHouseCap = 1000;

    /// <summary>
    /// How long picking a lock and cutting a lock or shackles with a tool take, as a multiple of the game's time (<c>--interaction-time</c>; 0.5: half
    /// as long, 2: twice). From <see cref="MinInteractionTime"/> to <see cref="MaxInteractionTime"/>.
    /// </summary>
    public float InteractionTime { get; init; } = 1;

    /// <summary>
    /// The PvP zone (<c>--pvp-zone</c>): comma-separated BIOME_GROUP names or string ids inside which human factions may harm each other without a
    /// war and start none by it (<see cref="Factions.PvpZone"/>); null: <see cref="Factions.PvpZone.Default"/>, <c>off</c>: none.
    /// </summary>
    public string? PvpZone { get; init; }

    /// <summary>
    /// The range <see cref="InteractionTime"/> is taken from (engine choice).
    /// </summary>
    public const float MinInteractionTime = 0.01f, MaxInteractionTime = 100;

    /// <summary>
    /// Unused by the simulation (bed healing moved to <see cref="Bodies.BodyOptions.BedHealRate"/>); kept for API compatibility.
    /// </summary>
    public float BedHealRate { get; init; } = 2;

    /// <summary>
    /// Unused by the simulation (bedroll healing moved to <see cref="Bodies.BodyOptions.BedrollHealRate"/>); kept for API compatibility.
    /// </summary>
    public float BedrollHealRate { get; init; } = 2;

    /// <summary>
    /// The range <see cref="Bodies.BodyOptions.BedHealRate"/> and <see cref="Bodies.BodyOptions.BedrollHealRate"/> are taken from (engine choice, as
    /// the Healing rate setting's).
    /// </summary>
    public const float MinBedHealRate = 0.25f, MaxBedHealRate = 10;

    /// <summary>
    /// The settings a <c>--server</c> run takes.
    /// </summary>
    public static ServerScaling Default { get; } = new();

    #region Outpost raids

    /// <summary>
    /// Explicit local raid spawn policy, or null to follow the world's current player mode.
    /// </summary>
    internal bool? LocalRaidSpawnsOverride { get; init; }

    /// <summary>
    /// Enable local raid spawns in both modes. Use <see cref="LocalRaidSpawnsFor"/> to include the default for a specific mode.
    /// </summary>
    public bool LocalRaidSpawns
    {
        get => LocalRaidSpawnsOverride == true;
        init => LocalRaidSpawnsOverride = value;
    }

    /// <summary>
    /// What increases the number of raiders sent against a player outpost in Clans.
    /// </summary>
    public RaidScaling RaidScaling { get; init; } = RaidScaling.Outposts;

    /// <summary>
    /// Spawn hostile raids outside the target player outpost after the countdown. A saved world can select Clans without a launch flag.
    /// </summary>
    public bool LocalRaidSpawnsFor(Player.PlayerMode mode) => LocalRaidSpawnsOverride ?? mode == Player.PlayerMode.FreeClans;

    #endregion

    #region Far cadence tiers

    /// <summary>
    /// Within this distance of a human player's led character a character is at least middle tier for the far cadence (the near tier is
    /// <see cref="World.PlayerNearRadius"/> of one, or <see cref="World.NearRadius"/> of a seat's view); so is one inside a loaded town's radius.
    /// </summary>
    public float MidRadius { get; init; } = 4000;

    /// <summary>
    /// A middle tier character steps once in this many ticks (3: 10 Hz at the 30 Hz tick). 1 or less with <see cref="FarTicks"/> 1 or less turns the
    /// tiers off: everyone steps every tick. At most 255.
    /// </summary>
    public int MidTicks { get; init; } = 3;

    /// <summary>
    /// A far tier character steps once in this many ticks (8: 3.75 Hz at the 30 Hz tick). At most 255.
    /// </summary>
    public int FarTicks { get; init; } = 8;

    #endregion

    #region Looks

    /// <summary>
    /// A human player's character looks for its own clan's characters (<see cref="Aggro.AggroSystem"/>'s kin pass: sensed at every look outside the
    /// gather's quota, ahead of strangers) and not for every human player's character in the world, as a single player's look does for its one
    /// side; a clan's characters beyond the reach of any of its senses are not visited. Other clans' characters are sensed as strangers are, under
    /// the gather's caps. Off: every human player's character is kin, in the whole world.
    /// </summary>
    public bool ClanKinLooks { get; init; } = true;

    /// <summary>
    /// The most characters a look of a player's squad takes in from the squad's shared sightings (the characters any member saw lately,
    /// <see cref="Aggro.SharedSightings"/>) that it holds no entry for, in slot order from a start that moves with the tick and the looker; the rest are not sensed at that look. A clan's squad in a
    /// crowded town shares over a hundred sightings, and a look's block holds <see cref="Perception.SenseBlock.Cap"/>. A single player's look takes them all.
    /// </summary>
    public int SharedPerLook { get; init; } = 20;

    #endregion

    #region AI packages

    /// <summary>
    /// The AI's package cadence (<see cref="Ai.AiSettings.PackageEveryTicks"/>, every 30 ticks) is spread over its period instead of landing on one
    /// tick: the claims are reserved on the beat, the towns' places found again a slice of the towns a tick, and each squad updated on the tick of its own
    /// offset (its id modulo the period), so a squad is still updated once a period (<see cref="Ai.PackageCadence"/>).
    /// </summary>
    public bool PackageSpread { get; init; } = true;

    #endregion

    #region Navmesh

    /// <summary>
    /// The zones whose navmesh the server builds or loads in the background from boot, behind the zones the players need (<c>--nav-prebake</c>;
    /// <see cref="NavPrebakeSet"/>). The pre-bake ends where the loaded zones reach the low-water mark of <see cref="NavZoneBudget"/>. A server
    /// the Host game window started is given <see cref="NavPrebakeSet.None"/> unless the option says otherwise.
    /// </summary>
    public NavPrebakeSet NavPrebake { get; init; } = NavPrebakeSet.Towns;

    /// <summary>
    /// The most zones whose navmesh a server keeps loaded (docs/simulation.md "Navmesh on a server"): past it the zones unwanted the longest are
    /// dropped. Null, the default: <see cref="NavZoneBudgetFor"/> of the memory the process may use. <see cref="NoNavZoneBudget"/>: a zone loaded
    /// stays, as on a server the Host game window started.
    /// </summary>
    public int? NavZoneBudget { get; init; }

    /// <summary>
    /// The <see cref="NavZoneBudget"/> under which no zone is ever dropped.
    /// </summary>
    public const int NoNavZoneBudget = int.MaxValue;

    /// <summary>
    /// The managed heap one loaded zone's navmesh is counted as (engine choice: 2.5 MB measured, docs/simulation.md "Navmesh on a
    /// server", rounded up to 3 MiB).
    /// </summary>
    public const long NavZoneBytes = 3L << 20;

    /// <summary>
    /// The loaded navmesh may take one part in this many of the memory the process may use (engine choice: a third, with which the navmesh and
    /// the rest of the profiled server's heap come to about half its limit, docs/simulation.md "Navmesh on a server").
    /// </summary>
    public const int NavMemoryParts = 3;

    /// <summary>
    /// The zone budget of a process that may use <paramref name="availableBytes"/> (<c>GCMemoryInfo.TotalAvailableMemoryBytes</c>: the GC's
    /// heap hard limit where one is in force, as in a container, else the machine's memory): that many
    /// bytes over <see cref="NavMemoryParts"/>, in zones of <see cref="NavZoneBytes"/>; <see cref="NoNavZoneBudget"/> when the runtime gives no
    /// figure.
    /// </summary>
    public static int NavZoneBudgetFor(long availableBytes) =>
        availableBytes <= 0 ? NoNavZoneBudget : (int)Math.Min(NoNavZoneBudget, availableBytes / NavMemoryParts / NavZoneBytes);

    /// <summary>
    /// With <see cref="NavPrebakeSet.Towns"/> (and for the order of <see cref="NavPrebakeSet.All"/>): how many land zones round a town's zones are
    /// pre-baked too (0: the towns' own zones, 388 in the base game; 1: the 3 x 3 block round each, 1,926).
    /// </summary>
    public int NavPrebakeTownRadius { get; init; } = 0;

    /// <summary>
    /// How many zones keep their tiles' meshes after a rebuild, so that the next change to the buildings round one builds only the tiles it reaches
    /// (<see cref="Navigation.NavSystem.TileReuseZones"/>; 0: every rebuild builds every tile). A kept zone costs about 12 MB
    /// (a zone of 7,600 polygons; its own mesh 6 to 8), so only the zones that change are kept, the most recent ones.
    /// </summary>
    public int NavTileReuseZones { get; init; } = 16;

    #endregion

    #region Path requests

    /// <summary>
    /// The path threads that take any request (engine choice: half the cores, 4 to 12, never more than the cores; a quarter of them again, at
    /// least one, take only short requests). A single player's world has <see cref="Movement.PathService.Threads"/>.
    /// </summary>
    public int PathThreads { get; init; } = Math.Min(Environment.ProcessorCount, Math.Clamp(Environment.ProcessorCount / 2, 4, 12));

    /// <summary>
    /// The most path requests a seat's characters have taken up per tick; the rest wait in the seat's own queue, in order, and are not dropped
    /// (engine choice: a squad of 30 repathing twice a second asks for 2 a tick, so only a flood of orders reaches it).
    /// </summary>
    public int PathRequestsPerSeatPerTick { get; init; } = 16;

    #endregion

    #region Simulation threads

    /// <summary>
    /// The most simulation threads <see cref="ThreadsFor"/> picks by itself: the pool and the partitions take more, nothing past this was measured.
    /// </summary>
    public const int MaxAutoThreads = 16;

    /// <summary>
    /// How many cores the server leaves to everything but the simulation (the network, the saves, the navmesh builds, the OS).
    /// </summary>
    public const int ReservedCores = 2;

    /// <summary>
    /// The simulation threads, or null (the default) to take the P-core count on pinned hybrid CPUs, else all cores but
    /// <see cref="ReservedCores"/>, at most <see cref="MaxAutoThreads"/>.
    /// </summary>
    public int? Threads { get; init; }

    /// <summary>
    /// Reserves a tick core on Linux AMD and hybrid CPUs (default true on dedicated servers). Hybrid CPUs also separate background work onto E-cores.
    /// </summary>
    public bool PinCores { get; init; } = true;

    /// <summary>
    /// Runs a paced background <c>MADV_COLLAPSE</c> promoter on Linux to move the managed heap onto 2 MiB transparent huge pages (default true on
    /// dedicated servers).
    /// </summary>
    public bool HugePages { get; init; } = true;

    /// <summary>
    /// The simulation threads of a server on <paramref name="cores"/> cores (<see cref="Threads"/>, else <see cref="Platform.LinuxAffinity.RecommendedSimThreads"/>
    /// on pinned hybrid CPUs, else all but <see cref="ReservedCores"/>), at least 1.
    /// </summary>
    public int ThreadsFor(int cores) =>
        Math.Max(1, Threads ?? Platform.LinuxAffinity.RecommendedSimThreads ?? Math.Min(cores - ReservedCores, MaxAutoThreads));

    #endregion

    #region Ragdolls

    /// <summary>
    /// A whole-body ragdoll is a single root body on the server (<see cref="Ragdolls.RootProxies"/>: gravity, the terrain, building floors and
    /// walls, water and a carrier's deck, settling when the articulated ragdoll does), and the limbs' and the carried bodies' ragdolls are not
    /// simulated at all: a replica runs the articulated ones itself from the knockdown (docs/replication.md "Ragdolls on a replica"). Off: the server
    /// simulates every ragdoll as a single player's game does.
    /// </summary>
    public bool RootProxy { get; init; } = true;

    #endregion

    #region Animation

    /// <summary>
    /// The server runs a lightweight animation proxy (facing, strafing, stumbles, get-up, posture timers, root motion and compact
    /// <see cref="Movement.AnimationIntent"/>), leaving multi-layer blending to replicas (<see cref="Replication.ReplicaAnimations"/>). Off: the server
    /// runs the full animation system as a single player's game does.
    /// </summary>
    public bool AnimationProxy { get; init; } = true;

    #endregion

    #region Replication

    /// <summary>
    /// The sends a second of a server that sets no <see cref="SendRate"/>.
    /// </summary>
    public const int DefaultSendRate = 15;

    /// <summary>
    /// The replication target per real second before <see cref="AdaptiveSendRate"/>. Faster game speeds pack more ticks into a send
    /// (docs/replication.md "Transport and fan-out"). At least 1.
    /// </summary>
    public int SendRate { get; init; } = DefaultSendRate;

    /// <summary>
    /// Keep a dedicated server at 15 ticks per game second independently of measured work.
    /// </summary>
    internal bool FixedSlowshift { get; init; }

    /// <summary>
    /// Under pressure on the 15 TPS budget, allow two replication sends per three simulation ticks.
    /// </summary>
    public bool AdaptiveSendRate { get; init; } = true;

    #endregion

    #region Anchors, caps and sleepers

    /// <summary>
    /// How far (XZ) a seat's camera may be from the nearest character of that seat's own faction and still count: within it the camera's 3 x 3 block
    /// of zones is loaded and its sector is not refilled; beyond it the camera loads and spawns nothing. 2250 is the original's own reach
    /// (<c>FUN_1406ae990</c> pulls the camera back to 2250 of the nearest player character).
    /// </summary>
    public float CameraLeash { get; init; } = 2250;

    /// <summary>
    /// The lowest and highest value a player faction, squad size or squad count limit may hold (1 to 2048), on a server and in the game's Advanced
    /// sliders alike.
    /// </summary>
    public const int MinCharacterCap = 1, MaxCharacterCap = 2048;

    /// <summary>
    /// Default characters per player in a faction in Clans mode (<see cref="CharactersPerPlayer"/>).
    /// </summary>
    public const int DefaultCharactersPerPlayer = 10;

    /// <summary>
    /// Default total faction character limit in Co-op mode (<see cref="CoopMaxFactionSize"/>), matching Kenshi's base <c>max faction size</c>.
    /// </summary>
    public const int DefaultCoopMaxFactionSize = 30;

    /// <summary>
    /// Default squad member limit on a server in both Clans and Co-op modes (<see cref="CoopMaxSquadSize"/>), matching Kenshi's base
    /// <c>max squad size</c>.
    /// </summary>
    public const int DefaultCoopMaxSquadSize = 20;

    /// <summary>
    /// Default squad count limit on a server in both Clans and Co-op modes (<see cref="CoopMaxSquads"/>), matching Kenshi's base <c>max squads</c>.
    /// </summary>
    public const int DefaultCoopMaxSquads = 10;

    /// <summary>
    /// Characters each player in a faction adds to that faction's character cap in Clans mode (<c>--characters-per-player</c>; default 10).
    /// </summary>
    public int CharactersPerPlayer { get; init; } = DefaultCharactersPerPlayer;

    /// <summary>
    /// Total character limit of the shared faction in Co-op mode (<c>--coop-faction-size</c>; default 30).
    /// </summary>
    public int CoopMaxFactionSize { get; init; } = DefaultCoopMaxFactionSize;

    /// <summary>
    /// Maximum members in one squad on a server in both Clans and Co-op modes (<c>--coop-squad-size</c>; default 20); the name is kept for API and
    /// protocol compatibility.
    /// </summary>
    public int CoopMaxSquadSize { get; init; } = DefaultCoopMaxSquadSize;

    /// <summary>
    /// Maximum squads a human faction may create on a server in both Clans and Co-op modes (<c>--coop-max-squads</c>; default 10); the name is kept
    /// for API and protocol compatibility.
    /// </summary>
    public int CoopMaxSquads { get; init; } = DefaultCoopMaxSquads;

    /// <summary>
    /// Legacy solo character cap kept for binary compatibility; Clans mode uses <see cref="CharactersPerPlayer"/> and Co-op uses
    /// <see cref="CoopMaxFactionSize"/>.
    /// </summary>
    public int SoloCharacterCap { get; init; } = 12;

    /// <summary>
    /// Legacy clan character cap kept for binary compatibility; Clans mode uses <see cref="CharactersPerPlayer"/> and Co-op uses
    /// <see cref="CoopMaxFactionSize"/>.
    /// </summary>
    public int ClanCharacterCap { get; init; } = 40;

    /// <summary>
    /// How long, in game seconds, a human faction no seat plays goes before its squads are put to sleep (<see cref="Factions.Squad.Dormant"/>); 0 or
    /// less turns it off.
    /// </summary>
    public float OfflineSleepSeconds { get; init; } = 300;

    /// <summary>
    /// How long, in game seconds, a character stays in the world after combat ends before leaving when no player who commands its squad is
    /// connected (<see cref="Population.OfflineDepartures"/>); characters out of combat and not threatened leave at once.
    /// </summary>
    public float LogoutSeconds { get; init; } = 60;

    /// <summary>
    /// How long, in game seconds, an enemy that only stands near keeps such a character in the world (<c>--logout-near-enemies</c>), from when the
    /// character was left free to leave or was last fought or aimed at; 0 (default) means as long as the enemy is near.
    /// </summary>
    public float LogoutNearEnemySeconds { get; init; }

    /// <summary>
    /// The most <see cref="LogoutNearEnemySeconds"/> may be (engine choice: an hour).
    /// </summary>
    public const float MaxLogoutNearEnemySeconds = 3600;

    /// <summary>
    /// Maximum number of factions permitted in a single temporary coalition (<c>--max-coalition-factions</c>); 0 (default) means unlimited.
    /// </summary>
    public int MaxCoalitionFactions { get; init; }

    /// <summary>
    /// Duration in simulation seconds of the anti-ninja boss loot claim shield granted to a group dealing more than 50% of a unique boss's
    /// received damage (<c>--boss-loot-claim-seconds</c>; default 120, 0 disables).
    /// </summary>
    public float BossLootClaimSeconds { get; init; } = Population.BossLootClaims.DefaultClaimSeconds;

    /// <summary>
    /// Allows factions to join ongoing wars without requiring both war leaders to approve under <c>--mutual-war</c>
    /// (<c>--war-open-reinforcements</c>; default false).
    /// </summary>
    public bool WarOpenReinforcements { get; init; }

    /// <summary>
    /// Disable consensual sparring between clans.
    /// </summary>
    public bool NoSparring { get; init; }

    /// <summary>
    /// Default multiplier on combat XP gained while sparring (<c>--sparring-xp</c>).
    /// </summary>
    public const float DefaultSparringXp = 0.5f;

    /// <summary>
    /// Allowed range for <see cref="SparringXp"/>.
    /// </summary>
    public const float MinSparringXp = 0, MaxSparringXp = 10;

    /// <summary>
    /// Multiplier on combat XP gained while sparring (<c>--sparring-xp</c>; default 0.5; 0 disables sparring XP, 1 matches normal combat XP).
    /// </summary>
    public float SparringXp { get; init; } = DefaultSparringXp;

    /// <summary>
    /// Default knock-out timer cap in minutes at 1x speed in Clans mode (<see cref="MaxKoMinutes"/>).
    /// </summary>
    public const float DefaultMaxKoMinutes = 15;

    /// <summary>
    /// Highest allowed value for <see cref="MaxKoMinutes"/> (24 hours at 1x speed).
    /// </summary>
    public const float MaxKoMinutesLimit = 1440;

    /// <summary>
    /// Explicit knock-out timer cap in minutes at 1x speed, or null to follow the server mode.
    /// </summary>
    internal float? MaxKoMinutesOverride { get; init; }

    /// <summary>
    /// Maximum knock-out timer in minutes at 1x speed (<c>--max-ko-minutes</c>; default 15 in Clans, 0 in Co-op, 0 disables).
    /// </summary>
    public float MaxKoMinutes
    {
        get => MaxKoMinutesOverride ?? DefaultMaxKoMinutes;
        init => MaxKoMinutesOverride = value;
    }

    /// <summary>
    /// Knock-out timer cap in minutes at 1x speed for <paramref name="mode"/> (0 by default in Co-op, <see cref="DefaultMaxKoMinutes"/> in Clans).
    /// </summary>
    public float MaxKoMinutesFor(Player.PlayerMode mode) =>
        MaxKoMinutesOverride ?? (mode == Player.PlayerMode.FreeClans ? DefaultMaxKoMinutes : 0);

    /// <summary>
    /// Allows new faction and building names in any script.
    /// </summary>
    public bool AllowNonLatinNames { get; init; }

    /// <summary>
    /// The character cap of a human faction played by <paramref name="seats"/> human seats in Clans mode (<see cref="CharactersPerPlayer"/> each,
    /// at least one seat).
    /// </summary>
    public int CharacterCap(int seats) => Math.Max(1, seats) * CharactersPerPlayer;

    /// <summary>
    /// The character cap of a human faction under <paramref name="mode"/> with <paramref name="humanSeats"/> human players:
    /// <see cref="CoopMaxFactionSize"/> in Co-op, or <paramref name="humanSeats"/> (at least 1) times <see cref="CharactersPerPlayer"/> in Clans.
    /// </summary>
    public int CharacterCap(Player.PlayerMode mode, int humanSeats) =>
        mode == Player.PlayerMode.SharedCoop ? CoopMaxFactionSize : Math.Max(1, humanSeats) * CharactersPerPlayer;

    #endregion
}
