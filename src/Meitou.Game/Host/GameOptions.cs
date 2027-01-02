using System.Globalization;
using System.Runtime.InteropServices;
using Meitou.Game.DevTools;
using Meitou.Game.Scenarios;
using Meitou.Join;
using Meitou.Online;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Game.Host;

/// <summary>
/// Game-only options; everything else is the world options shared with the viewer (<see cref="WorldOptions"/>).
/// </summary>
sealed class GameOptions
{
    #region Options

    /// <summary>
    /// Suspend offline factions and protect their characters and buildings.
    /// </summary>
    public bool FreezeOffline { get; set; }

    /// <summary>
    /// Prevent hostile campaigns against offline factions.
    /// </summary>
    public bool NoOfflineRaids { get; set; } = Simulation.ServerScaling.Default.NoOfflineRaids;

    /// <summary>
    /// Allow closer wild patrol spawns on crowded servers.
    /// </summary>
    public bool AdaptivePatrolSpawns { get; set; } = Simulation.ServerScaling.Default.AdaptivePatrolSpawns;

    /// <summary>
    /// Favour local destinations for wild patrols on a server.
    /// </summary>
    public bool LocalPatrols { get; set; } = Simulation.ServerScaling.Default.LocalPatrols;

    /// <summary>
    /// Server-wide hostile campaign limit.
    /// </summary>
    public int RaidBudget { get; set; } = Simulation.ServerScaling.Default.RaidBudget;

    /// <summary>
    /// Prevent NPCs from breaking into offline factions' buildings, gates or walls (<c>--no-offline-break-ins</c>, default on;
    /// <see cref="Simulation.ServerScaling.NoOfflineBreakIns"/>).
    /// </summary>
    public bool NoOfflineBreakIns { get; set; } = Simulation.ServerScaling.Default.NoOfflineBreakIns;

    /// <summary>
    /// Spawn hostile raids outside the target player outpost after the countdown. Null uses the mode of the running world.
    /// </summary>
    public bool? LocalRaidSpawns { get; set; }

    /// <summary>
    /// How Clans servers scale the number of raiders sent to a player outpost.
    /// </summary>
    public Simulation.RaidScaling RaidScaling { get; set; } = Simulation.ServerScaling.Default.RaidScaling;

    /// <summary>
    /// Optional shared construction and chat rentals.
    /// </summary>
    public Simulation.Progression.ProgressionRules Progression { get; set; } = new();

    /// <summary>
    /// Prevent declaring war on offline human factions (<c>--no-offline-war</c>, with <c>--server</c>;
    /// <see cref="Simulation.ServerScaling.NoOfflineWar"/>).
    /// </summary>
    public bool NoOfflineWar { get; set; }

    /// <summary>
    /// An offline clan's locked cages, poles and peelers do not hold other clans' player characters (<c>--offline-cages-open</c>, with
    /// <c>--server</c>; <see cref="Simulation.ServerScaling.OfflineCagesOpen"/>).
    /// </summary>
    public bool OfflineCagesOpen { get; set; }

    /// <summary>
    /// Keep each client camera but an admin's near its own squads: null follows the server mode (on in Clans, off in Co-op);
    /// <c>--no-camera-leash</c> turns it off, <c>--force-camera-leash</c> turns it on (<see cref="Simulation.ServerScaling.ForceCameraLeash"/>).
    /// </summary>
    public bool? ForceCameraLeash { get; set; }

    /// <summary>
    /// A dedicated server leaves its clients' build gizmos to their own Limit building move distance setting (<c>--free-building-moves</c>); without
    /// it every client's moves are limited (<see cref="Simulation.ServerScaling.LimitBuildingMoves"/>).
    /// </summary>
    public bool FreeBuildingMoves { get; set; }

    /// <summary>
    /// Keep hidden equipment private to its owner's faction (<c>--local-hidden-slots</c>).
    /// </summary>
    public bool LocalHiddenSlots { get; set; }

    /// <summary>
    /// Honour hidden equipment even in PvP (<c>--shared-hidden-slots</c>).
    /// </summary>
    public bool SharedHiddenSlots { get; set; }

    /// <summary>
    /// How player faction gear marked <c>dont colorise</c> handles dyes on this server (<c>--dye-all-gear</c>, with <c>--server</c>;
    /// <see cref="Simulation.ServerScaling.DyeAllGear"/>): null follows the server mode (<c>per-item</c> in Clans, <c>off</c> in Co-op).
    /// </summary>
    public Data.Gameplay.GearDyeMode? DyeAllGear { get; set; }

    /// <summary>
    /// Human factions harm each other only at a war both declared (<c>--mutual-war</c>, with --listen; docs/simulation.md "Mutual war").
    /// </summary>
    public bool MutualWar { get; set; }

    /// <summary>
    /// The PvP zone's biome groups, comma-separated names or ids (<c>--pvp-zone</c>, with --listen; <see cref="Simulation.ServerScaling.PvpZone"/>,
    /// docs/simulation.md "PvP zone"); null: the default, Bast.
    /// </summary>
    public string? PvpZone { get; set; }

    /// <summary>
    /// Disable player transactions at shop counters.
    /// </summary>
    public bool NoPlayerShops { get; set; }

    /// <summary>
    /// <c>--hide-speed-voters</c>: on a clans server only admins see who asks for which speed, everyone else how many do
    /// (docs/replication.md "Replica session").
    /// </summary>
    public bool HideSpeedVoters { get; set; }

    /// <summary>
    /// Refuse players' feedback saves: the server's world never goes with a feedback report (docs/feedback.md).
    /// </summary>
    public bool NoFeedbackSaves { get; set; }

    /// <summary>
    /// Any seated player may quicksave and quickload the server (in Clans: only an admin's) with the <c>/quicksave</c> and <c>/quickload</c> chat
    /// commands, in the players' own slot (<c>--player-quicksaves</c>, with <c>--listen</c>;
    /// <see cref="Simulation.ServerScaling.PlayerQuicksaves"/>).
    /// </summary>
    public bool PlayerQuicksaves { get; set; }

    /// <summary>
    /// Non-admin players may create and manage their own custom chat channels (<c>--player-chat-channels</c>, with <c>--listen</c>;
    /// <see cref="Simulation.Replication.Hub.HubSettings.PlayerChatChannels"/>).
    /// </summary>
    public bool PlayerChatChannels { get; set; }

    /// <summary>
    /// Players may opt out of built-in Global chat (<c>--global-chat-opt-out</c>, with <c>--listen</c>;
    /// <see cref="Simulation.Replication.Hub.HubSettings.GlobalChatOptOut"/>).
    /// </summary>
    public bool GlobalChatOptOut { get; set; }

    /// <summary>
    /// Blueprints and map items are read in place for the reader's faction and never move (docs/game/loot-recovery.md "Learn in place").
    /// </summary>
    public bool LearnInPlace { get; set; }

    /// <summary>
    /// Whether vendor respawn is enabled (<see cref="VendorRespawnHours"/> greater than 0). Setting <c>true</c> uses
    /// <see cref="Simulation.Population.ShopVendorRespawn.GoneHours"/>.
    /// </summary>
    public bool VendorRespawn
    {
        get => VendorRespawnHours > 0;
        set => VendorRespawnHours = value ? (float)Simulation.Population.ShopVendorRespawn.GoneHours : 0;
    }

    /// <summary>
    /// A town shop without its vendor for this many game hours gets a new one (<c>--vendor-respawn [hours]</c>, with <c>--server</c>;
    /// <see cref="Simulation.ServerScaling.VendorRespawnHours"/>); 0: off.
    /// </summary>
    public float VendorRespawnHours { get; set; }

    /// <summary>
    /// Traders restock at midnight, and the trader window shows when (<c>--daily-restock</c>,
    /// with <c>--server</c>; <see cref="Simulation.ServerScaling.DailyRestock"/>).
    /// </summary>
    public bool DailyRestock { get; set; }

    /// <summary>
    /// Top up an NPC customer squad to its last waged member's pay on the first shopping attempt of each game day.
    /// </summary>
    public bool DailyNpcWages { get; set; }

    /// <summary>
    /// Daily shopping budget in cats for NPC customer squads without wages (null follows mode: 2000 in Clans, 0 in Co-op; 0 disables).
    /// </summary>
    public int? NpcShoppingAllowance { get; set; }

    /// <summary>
    /// NPC shoppers consume purchases at the counter without occupying inventory space.
    /// </summary>
    public bool NpcConsumePurchases { get; set; }

    /// <summary>
    /// Maximum percentage of normal item price that NPC shoppers may pay at player counters (<c>--npc-price-ceiling</c>, with <c>--server</c>;
    /// 0 disables, proposed 150).
    /// </summary>
    public int NpcPriceCeiling { get; set; }

    /// <summary>
    /// Expire inactive player shop buy orders after this many real days (<c>--market-order-expiry</c>, with <c>--server</c>; 0 disables, proposed 7).
    /// </summary>
    public float MarketOrderExpiry { get; set; }

    /// <summary>
    /// Hide unfunded player shop buy orders and limit advertised quantities to affordable amounts (<c>--hide-unfunded-buy-orders</c>, with
    /// <c>--server</c>).
    /// </summary>
    public bool HideUnfundedBuyOrders { get; set; }

    /// <summary>
    /// Suspend player shops owned by inactive or dissolved factions using <see cref="AbandonedHouseReclaim"/> (<c>--suspend-abandoned-shops</c>,
    /// with <c>--server</c>).
    /// </summary>
    public bool SuspendAbandonedShops { get; set; }

    /// <summary>
    /// Daily percentage upkeep charged per in-game day on player-owned NPC-town real estate (<c>--town-property-upkeep</c>, with <c>--server</c>;
    /// null follows the server mode: 2 in Clans, 0 in Co-op; 0 disables).
    /// </summary>
    public float? TownPropertyUpkeep { get; set; }

    /// <summary>
    /// Daily cats per tier, or null to follow the server mode.
    /// </summary>
    public Simulation.OutpostPrices? OutpostUpkeep { get; set; }

    /// <summary>
    /// Charge property and outpost upkeep at midnight even when the faction has no online member (<c>--offline-upkeep</c>).
    /// </summary>
    public bool OfflineUpkeep { get; set; }

    /// <summary>
    /// Skip recurring house lease and inn rental charges when the tenant has no online member (<c>--no-offline-rent</c>).
    /// </summary>
    public bool NoOfflineRent { get; set; }

    /// <summary>
    /// Game hours an overdue house lease or inn rental rent is retried before ending (<c>--rent-grace-hours</c>); null: the default (24).
    /// </summary>
    public float? RentGraceHours { get; set; }

    /// <summary>
    /// Bill property upkeep, outpost upkeep, house leases and inn rentals per real UTC day instead of per in-game day (<c>--real-day-billing</c>).
    /// </summary>
    public bool RealDayBilling { get; set; }

    /// <summary>
    /// Share of the NPC town's house price paid to sellers, in percent (null follows mode: 75 in Clans, 0 in Co-op; 0 disables).
    /// </summary>
    public float? TownHouseBuyback { get; set; }

    /// <summary>
    /// Each player faction trades with its own share of an NPC trader's purse (<c>--per-player-vendor-cats</c>, with <c>--server</c>;
    /// <see cref="Simulation.ServerScaling.PerPlayerVendorCats"/>).
    /// </summary>
    public bool PerPlayerVendorCats { get; set; }

    /// <summary>
    /// Multiplier on the item count rolled when stocking or restocking NPC vendor shops (<c>--vendor-stock-mult</c>, with <c>--server</c>;
    /// <see cref="Simulation.ServerScaling.VendorStockMult"/>); 1: normal.
    /// </summary>
    public float VendorStockMult { get; set; } = 1;

    /// <summary>
    /// Maximum simultaneous melee attackers per NPC boss (null follows mode: 1 in Clans, 0 in Co-op; 0 uses normal game attack slots).
    /// </summary>
    public int? BossAttackSlots { get; set; }

    /// <summary>
    /// A unique character dead, imprisoned or unconscious for this many game hours is made again (<c>--boss-respawn</c>, with <c>--server</c>;
    /// <see cref="Simulation.ServerScaling.BossRespawnHours"/>); 0: never.
    /// </summary>
    public float BossRespawn { get; set; }

    /// <summary>
    /// Shop guard radius in metres, or null to follow the server mode.
    /// </summary>
    public float? VendorLeash { get; set; }

    /// <summary>
    /// Server pursuit radius in metres for bosses and guards at home, or null to follow the server mode (500 in Clans, 0 in Co-op). Zero disables.
    /// </summary>
    public float? BossLeash { get; set; }

    /// <summary>
    /// What a living boss's guards at home are multiplied by (<c>--boss-guards</c>, with <c>--server</c>;
    /// <see cref="Simulation.ServerScaling.BossGuardFactor"/>); 1: as in the game.
    /// </summary>
    public float BossGuards { get; set; } = 1;

    /// <summary>
    /// Boosted boss guards under their size for this many game hours are made again (<c>--boss-guard-respawn</c>, with <c>--server</c>;
    /// <see cref="Simulation.ServerScaling.BossGuardRespawnHours"/>); 0: never.
    /// </summary>
    public float BossGuardRespawn { get; set; }

    /// <summary>
    /// A nest wiped out for this many game hours stands again (<c>--nest-respawn</c>, with <c>--server</c>;
    /// <see cref="Simulation.ServerScaling.NestRespawnHours"/>); 0: never.
    /// </summary>
    public float NestRespawn { get; set; }

    /// <summary>
    /// Try a new location in the same zone when a nest respawns on the server.
    /// </summary>
    public bool RelocateNests { get; set; }

    /// <summary>
    /// Camp loot and home container stock come back after this many game hours (<c>--loot-respawn</c>, with <c>--server</c>;
    /// <see cref="Simulation.ServerScaling.LootRespawnHours"/>); 0: never.
    /// </summary>
    public float LootRespawn { get; set; }

    /// <summary>
    /// Wait for players to leave and restore missing lab spider defenders before refilling lab containers (<c>--guard-lab-loot</c>, with
    /// <c>--server --loot-respawn</c>; <see cref="Simulation.ServerScaling.GuardLabLoot"/>); off by default.
    /// </summary>
    public bool GuardLabLoot { get; set; }

    /// <summary>
    /// A town's artifacts and its homes' special items gone from its containers are put back after this many game hours
    /// (<c>--unique-respawn</c>, with <c>--server</c>; <see cref="Simulation.ServerScaling.UniqueRespawnHours"/>); 0: never.
    /// </summary>
    public float UniqueRespawn { get; set; }

    /// <summary>
    /// A living non-player town's depleted generic bar recruit squads are replenished after this many game hours
    /// (<c>--bar-recruit-respawn</c>, with <c>--server</c>; <see cref="Simulation.ServerScaling.BarRecruitRespawnHours"/>); null follows mode, 0: never.
    /// </summary>
    public float? BarRecruitRespawn { get; set; }

    /// <summary>
    /// Unhired generic bar recruits in living non-player towns despawn after this many game hours to free their slot
    /// (<c>--bar-recruit-despawn</c>, with <c>--server</c>; <see cref="Simulation.ServerScaling.BarRecruitDespawnHours"/>); null follows mode, 0: never.
    /// </summary>
    public float? BarRecruitDespawn { get; set; }

    /// <summary>
    /// An NPC whose worn gear a player took gets new gear in the emptied slots after this many game hours
    /// (<c>--npc-redress</c>, with <c>--server</c>; <see cref="Simulation.ServerScaling.NpcRedressHours"/>); null follows mode, 0: never.
    /// </summary>
    public float? NpcRedress { get; set; }

    /// <summary>
    /// A unique boss whose worn gear a player took (all or part of it) gets new gear in the emptied slots after this many game hours unless
    /// kidnapped (<c>--boss-regear</c>, with <c>--server</c>; <see cref="Simulation.ServerScaling.BossRegearHours"/>); null follows mode, 0: never.
    /// </summary>
    public float? BossRegear { get; set; }

    /// <summary>
    /// Replace missing town guards after this many game hours (null follows mode, 0 disables).
    /// </summary>
    public float? TownGuardRespawn { get; set; }

    /// <summary>
    /// Replace police chiefs and bounty collectors after this many game hours (null follows mode, 0 disables).
    /// </summary>
    public float? PoliceRespawn { get; set; }

    /// <summary>
    /// Replenish missing civilian residents after this many game hours (null follows mode, 0 disables).
    /// </summary>
    public float? CivilianRespawn { get; set; }

    /// <summary>
    /// Fit prosthetics to NPCs with missing limbs after this many game hours (null follows mode: 72 in Clans, 0 in Co-op; 0 disables).
    /// </summary>
    public float? NpcProsthetics { get; set; }

    /// <summary>
    /// Return stranded town residents after inactivity after this many game hours (null follows mode: 24 in Clans, 0 in Co-op; 0 disables).
    /// </summary>
    public float? NpcReturnHome { get; set; }

    /// <summary>
    /// Remove dead NPC prisoners from cages after this many game hours (null follows mode: 12 in Clans, 0 in Co-op; 0 disables).
    /// </summary>
    public float? PrisonerDecay { get; set; }

    /// <summary>
    /// Free NPC slaves when their entire captor squad dies (null follows mode: on in Clans, off in Co-op).
    /// </summary>
    public bool? FreeOrphanedSlaves { get; set; }

    /// <summary>
    /// Repair broken NPC town gates after this many game hours (<c>--npc-gate-repair</c>; null follows mode, 0 disables).
    /// </summary>
    public float? NpcGateRepair { get; set; }

    /// <summary>
    /// Repair destroyed or damaged NPC doors overnight (<c>--npc-door-repair</c>; null follows mode).
    /// </summary>
    public bool? NpcDoorRepair { get; set; }

    /// <summary>
    /// Gradually repair damaged NPC buildings while out of combat (<c>--npc-building-repair</c>; null follows mode, 0 disables).
    /// </summary>
    public float? NpcBuildingRepair { get; set; }

    /// <summary>
    /// Repair broken NPC turret sites after this many game hours (<c>--npc-turret-repair</c>; null follows mode, 0 disables).
    /// </summary>
    public float? NpcTurretRepair { get; set; }

    /// <summary>
    /// Reclaim abandoned player-owned city houses after this many real days of clan inactivity (<c>--abandoned-house-reclaim</c>; null follows mode,
    /// 0 disables).
    /// </summary>
    public float? AbandonedHouseReclaim { get; set; }

    /// <summary>
    /// Automatically dismantle player-built buildings of solo, unallied factions after this many real days of inactivity
    /// (<c>--abandoned-building-dismantle</c>; null follows mode, 0 disables). Ingredients go into the faction's claimable stash.
    /// </summary>
    public float? AbandonedBuildingDismantle { get; set; }

    /// <summary>
    /// Remove player outposts once no meaningful structures remain (<c>--remove-empty-outposts</c>; null follows mode: on in Clans, off in Co-op).
    /// </summary>
    public bool? RemoveEmptyOutposts { get; set; }

    /// <summary>
    /// The notice a reclaim by eminent domain gives a house's holder, in game hours (<c>--reclaim-notice</c>, with <c>--server</c>;
    /// <see cref="Simulation.ServerScaling.ReclaimNoticeHours"/>); null: the default.
    /// </summary>
    public float? ReclaimNotice { get; set; }

    /// <summary>
    /// A lost one-time-loot blueprint comes back once this many game days after its last copy went (<c>--blueprint-recovery</c>, with
    /// <c>--server</c>; <see cref="Simulation.ServerScaling.BlueprintRecoveryDays"/>); 0: never.
    /// </summary>
    public float BlueprintRecovery { get; set; }

    /// <summary>
    /// No town changes to one of its <c>override town</c> versions (<c>--no-takeovers</c>, with <c>--server</c>;
    /// <see cref="Simulation.ServerScaling.NoTakeovers"/>).
    /// </summary>
    public bool NoTakeovers { get; set; }

    /// <summary>
    /// Relations between factions no human plays change as in the original (<c>--npc-relations-change</c>, with <c>--server</c>;
    /// <see cref="Simulation.ServerScaling.NpcRelationsChange"/>); without it a server keeps them as they are.
    /// </summary>
    public bool NpcRelationsChange { get; set; }

    /// <summary>
    /// Resident NPCs defend allied players against the host town's guards, as in the original (<c>--npc-ally-town-fights</c>, with <c>--server</c>;
    /// <see cref="Simulation.ServerScaling.NpcAllyTownFights"/>); without it a Clans server keeps resident NPCs out of host-town guard fights over
    /// allied players.
    /// </summary>
    public bool NpcAllyTownFights { get; set; }

    /// <summary>
    /// No boss is knocked out from behind or kidnapped in its sleep (<c>--no-boss-assassination</c>, with <c>--server</c>;
    /// <see cref="Simulation.ServerScaling.NoBossAssassination"/>).
    /// </summary>
    public bool NoBossAssassination { get; set; }

    /// <summary>
    /// Additional starting towns offered at character creation, by comma-separated name or record id.
    /// </summary>
    public string? SpawnTowns { get; set; }

    /// <summary>
    /// The stats of the players' start characters, one level or a range (<c>--start-stats</c>, with <c>--server</c>;
    /// <see cref="Simulation.ServerScaling.StartStats"/>); null keeps the game start's own.
    /// </summary>
    public Simulation.Population.StartStats? StartStats { get; set; }

    /// <summary>
    /// No landlords: houses of outposts are not sold or given on their own, nobody reclaims a house by eminent domain and nothing is rented out
    /// (<c>--no-landlords</c>, with <c>--server</c>; <see cref="Simulation.ServerScaling.NoLandlords"/>).
    /// </summary>
    public bool NoLandlords { get; set; }

    /// <summary>
    /// Blocks placing or moving exterior buildings within <see cref="Data.Gameplay.Construction.PlacementRules.RoadBlockMargin"/> beyond any road's
    /// half-width (<c>--no-road-building</c>, with <c>--server</c>; <see cref="Simulation.ServerScaling.NoRoadBuilding"/>).
    /// </summary>
    public bool NoRoadBuilding { get; set; }

    /// <summary>
    /// Turn off the yellow chat name highlight for players carrying a Meitou-grade weapon (<c>--no-meitou-chat-highlight</c>, with <c>--listen</c>;
    /// <see cref="Simulation.Replication.Hub.HubSettings.MeitouChatHighlight"/>).
    /// </summary>
    public bool NoMeitouChatHighlight { get; set; }

    /// <summary>
    /// The most houses one human faction may own or rent in one town (<c>--max-houses-per-town</c>, with <c>--server</c>;
    /// <see cref="Simulation.ServerScaling.MaxHousesPerTown"/>); default 1, 0: no cap.
    /// </summary>
    public int MaxHousesPerTown { get; set; } = Simulation.ServerScaling.DefaultMaxHousesPerTown;

    /// <summary>
    /// Characters each player in a faction adds to its character cap in Clans mode (<c>--characters-per-player</c>, with <c>--server</c>;
    /// <see cref="Simulation.ServerScaling.CharactersPerPlayer"/>); null: the default (10).
    /// </summary>
    public int? CharactersPerPlayer { get; set; }

    /// <summary>
    /// Total character limit of the shared faction in Co-op mode (<c>--coop-faction-size</c>, with <c>--server</c>;
    /// <see cref="Simulation.ServerScaling.CoopMaxFactionSize"/>); null: the default (30).
    /// </summary>
    public int? CoopFactionSize { get; set; }

    /// <summary>
    /// Maximum members in one squad in Clans and Co-op modes (<c>--coop-squad-size</c>, with <c>--server</c>;
    /// <see cref="Simulation.ServerScaling.CoopMaxSquadSize"/>); null: the default (20).
    /// </summary>
    public int? CoopSquadSize { get; set; }

    /// <summary>
    /// Maximum squads a human faction may create in Clans and Co-op modes (<c>--coop-max-squads</c>, with <c>--server</c>;
    /// <see cref="Simulation.ServerScaling.CoopMaxSquads"/>); null: the default (10).
    /// </summary>
    public int? CoopMaxSquads { get; set; }

    /// <summary>
    /// How far a Local chat message carries, in world units (<c>--chat-local-radius</c>, with <c>--listen</c>;
    /// <see cref="Simulation.Replication.Hub.HubSettings.ChatLocalRadius"/>).
    /// </summary>
    public float ChatLocalRadius { get; set; } = Data.World.KenshiCamera.LeashRadius;

    /// <summary>
    /// The service that machine-translates chat between the players' languages (<c>--chat-translation</c>, with <c>--listen</c>): off (the
    /// default), libretranslate, google or azure (docs/replication.md "Chat translation").
    /// </summary>
    public Meitou.Translation.TranslatorKind ChatTranslation { get; set; }

    /// <summary>
    /// The LibreTranslate server (<c>--chat-translation-url</c>; empty: http://localhost:5000) or the Azure endpoint (empty: the global one).
    /// </summary>
    public string ChatTranslationUrl { get; set; } = "";

    /// <summary>
    /// The Azure Translator resource's region (<c>--chat-translation-region</c>); empty for a global resource.
    /// </summary>
    public string ChatTranslationRegion { get; set; } = "";

    /// <summary>
    /// The most characters sent to the translation service a day (<c>--chat-translation-daily-chars</c>; 0: no limit).
    /// </summary>
    public long ChatTranslationDailyChars { get; set; } = Simulation.Replication.Hub.HubSettings.DefaultChatTranslationDailyChars;

    /// <summary>
    /// The chat channels whose lines are translated (<c>--chat-translation-channels</c>; Global and Local by default).
    /// </summary>
    public IReadOnlySet<Simulation.Replication.Protocol.ChatChannel> ChatTranslationChannels { get; set; } =
        ParseChatTranslationChannels("global,local");

    /// <summary>
    /// Disables proximity voice chat on this server (<c>--no-voice</c>, with <c>--listen</c>;
    /// <see cref="Simulation.ServerScaling.VoiceChat"/>).
    /// </summary>
    public bool NoVoice { get; set; }

    /// <summary>
    /// How far proximity voice chat carries from the speaker, in world units (<c>--voice-radius</c>, with <c>--listen</c>;
    /// null: same as <see cref="ChatLocalRadius"/>).
    /// </summary>
    public float? VoiceRadius { get; set; }

    /// <summary>
    /// Effective proximity voice radius: <see cref="VoiceRadius"/> when explicitly given, else <see cref="ChatLocalRadius"/>.
    /// </summary>
    public float EffectiveVoiceRadius => VoiceRadius ?? ChatLocalRadius;

    /// <summary>
    /// How long picking a lock and cutting a lock or shackles with a tool take, as a multiple of the game's time (<c>--interaction-time</c>, with
    /// <c>--server</c>; <see cref="Simulation.ServerScaling.InteractionTime"/>).
    /// </summary>
    public float InteractionTime { get; set; } = 1;

    /// <summary>
    /// The server greeting shown to each joining player in a message box.
    /// </summary>
    public string? Motd { get; set; }

    /// <summary>
    /// Optional Discord invite URL shown in the MOTD window (<c>--discord-url</c>).
    /// </summary>
    public string? DiscordUrl { get; set; }

    /// <summary>
    /// Optional Ko-fi page URL shown in the MOTD window (<c>--kofi-url</c>).
    /// </summary>
    public string? KofiUrl { get; set; }

    /// <summary>
    /// Optional staff-only webhook for a new ticket number.
    /// </summary>
    public string? TicketWebhook { get; set; }

    /// <summary>
    /// Optional staff-only webhook or local bot outbox for warnings and bans.
    /// </summary>
    public string? ModerationWebhook { get; set; }

    /// <summary>
    /// <c>--title-preview</c>: with <c>--screenshot</c>, a picture of the staged Meitou title scene.
    /// </summary>
    public bool TitlePreview;

    /// <summary>
    /// The run boots to the title (no save, new game, sandbox or picture named): set once the default view is placed (Program.PlaceDefaultView).
    /// </summary>
    public bool BootsToTitle;
    /// <summary>
    /// <c>--fps-limit</c>: the frame limit when vsync is off for this run (0 = unlimited); null keeps the saved one.
    /// </summary>
    public int? FpsLimit;
    /// <summary>
    /// <c>--seed</c>: the world seed (default 0).
    /// </summary>
    public ulong Seed;
    /// <summary>
    /// <c>--seed</c> was given: a new game from the menu keeps it instead of rolling a fresh one.
    /// </summary>
    public bool SeedGiven;
    /// <summary>
    /// <c>--vsync</c> / <c>--no-vsync</c> for this run; null keeps the saved setting.
    /// </summary>
    public bool? VSync;
    /// <summary>
    /// <c>--hdr</c> / <c>--no-hdr</c> for this run; null keeps the saved setting.
    /// </summary>
    public bool? Hdr;
    /// <summary>
    /// <c>--ui</c>: the UI mode for this run; null keeps the saved one.
    /// </summary>
    public Meitou.Data.Ui.UiMode? UiMode;
    /// <summary>
    /// The title screen for this run, over <see cref="UserConfig.MeitouMainMenu"/>: <c>--title-preview</c> on, <c>--low-end</c> off.
    /// </summary>
    public bool? MeitouMainMenu;
    /// <summary>
    /// <c>--low-end</c> (also passed on to WorldOptions): the Faithful UI for this run, whatever <c>--ui</c> or the saved mode says.
    /// </summary>
    public bool LowEnd;
    /// <summary>
    /// <c>--benchmark-baseline</c> (also passed on to WorldOptions): the benchmarks' settings for this run, the saved graphics neither applied nor
    /// overwritten.
    /// </summary>
    public bool BenchmarkBaseline;
    /// <summary>
    /// <c>--mods-cfg</c>: read the enabled mods from this file instead of <c>data/mods.cfg</c> (also <c>MEITOU_MODS_CFG</c>; the option wins).
    /// </summary>
    public string? ModsCfg;
    /// <summary>
    /// <c>--plugins-dir</c>: with <c>--server</c>, the folder holding server-only code plugins (default <c>&lt;data&gt;/plugins</c>; <c>off</c>
    /// disables the plugins folder).
    /// </summary>
    public string? PluginsDir;

    /// <summary>
    /// Comma-separated data mods the operator allows joining players to download. Empty by default.
    /// </summary>
    public string? ShareMods;
    /// <summary>
    /// <c>--utf8-names</c>: file and mod names as UTF-8 on Windows too (<see cref="Content.GameNameEncoding.UseUtf8"/>), so the names, and the record
    /// and instance ids made from them, are the same bytes on every system of a multiplayer session.
    /// </summary>
    public bool Utf8Names;
    /// <summary>
    /// <c>--server</c>: the world scales as a dedicated server's (<see cref="Simulation.ServerScaling"/>, docs/simulation.md "Server scaling").
    /// </summary>
    public bool Server;
    /// <summary>
    /// <c>--nav-prebake</c>: with <c>--server</c>, the zones whose navmesh is built or loaded at boot (<see cref="Simulation.ServerScaling.NavPrebake"/>);
    /// null: the server settings' default, and none on a server the Host game window started (<see cref="StopWithHost"/>), which shares its
    /// machine with the host's own game: its zones are made when a character first needs them, as in a single player's game.
    /// </summary>
    public Simulation.Navigation.NavPrebakeSet? NavPrebake;
    /// <summary>
    /// <c>--nav-prebake-radius</c>: with <c>--nav-prebake towns</c>, how many land zones round the towns' zones are pre-baked too
    /// (<see cref="Simulation.ServerScaling.NavPrebakeTownRadius"/>); null: the server settings' default.
    /// </summary>
    public int? NavPrebakeRadius;

    /// <summary>
    /// <c>--nav-zone-budget</c> sets the dedicated server's navmesh eviction threshold in zones. Null uses the runtime memory budget.
    /// </summary>
    public int? NavZoneBudget;

    /// <summary>
    /// Whether a dedicated server uses compatible meshes with stale stamps while it replaces them in the background.
    /// </summary>
    public bool NavBackgroundRebuild = true;

    /// <summary>
    /// <c>--ragdoll-proxy</c>: with <c>--server</c>, whether a whole-body ragdoll is a root proxy on the server (<see cref="Simulation.ServerScaling.RootProxy"/>);
    /// null: the server settings' default.
    /// </summary>
    public bool? RagdollProxy;
    /// <summary>
    /// <c>--animation-proxy</c>: with <c>--server</c>, whether the server runs the lightweight animation proxy (<see cref="Simulation.ServerScaling.AnimationProxy"/>);
    /// null: the server settings' default.
    /// </summary>
    public bool? AnimationProxy;
    /// <summary>
    /// <c>--sim-threads</c>: with <c>--server</c>, fixed simulation worker thread count (<see cref="Simulation.ServerScaling.Threads"/>); null: auto.
    /// </summary>
    public int? SimThreads;
    /// <summary>
    /// <c>--pin-cores</c>: with <c>--server</c>, whether Linux AMD or hybrid CPU pinning is enabled (<see cref="Simulation.ServerScaling.PinCores"/>);
    /// null: the default (on for dedicated servers).
    /// </summary>
    public bool? PinCores;
    /// <summary>
    /// <c>--huge-pages</c>: with <c>--server</c>, whether Linux background paced <c>MADV_COLLAPSE</c> huge-page promotion runs
    /// (<see cref="Simulation.ServerScaling.HugePages"/>); null: the default (on for dedicated servers).
    /// </summary>
    public bool? HugePages;
    /// <summary>
    /// <c>--listen</c>: with <c>--server</c>, the port the replication hub accepts clients on (docs/replication.md "Transport and fan-out"); null: none.
    /// </summary>
    public int? Listen;
    /// <summary>
    /// <c>--listen-bind</c>: with <c>--listen</c> over UDP or TCP, the IP address the hub's listener binds to; null: every address.
    /// </summary>
    public string? ListenBind;
    /// <summary>
    /// The kind of socket link a hub listens on and a client connects over (docs/launch-options.md <c>--transport</c>): TCP for <c>tcp</c>, else UDP (the
    /// default; <c>steam</c> has links of its own). A <c>--connect</c> address with a scheme names its own.
    /// </summary>
    public TransportKind EffectiveTransport =>
        Transport == "tcp" ? TransportKind.Tcp : TransportKind.Udp;
    /// <summary>
    /// <c>--send-rate</c>: with <c>--listen</c>, the hub's sends a second (<see cref="Simulation.ServerScaling.SendRate"/>); null: the default.
    /// </summary>
    public int? SendRate;

    /// <summary>
    /// <c>--adaptive-send-rate</c> controls the dedicated server's two sends per three ticks under pressure on the 15 TPS budget.
    /// </summary>
    public bool? AdaptiveSendRate;
    /// <summary>
    /// <c>--player-mode</c>: with <c>--listen</c>, the mode the roster is put in before the first remote seat joins; null: as it is.
    /// </summary>
    public Simulation.Player.PlayerMode? PlayerMode;
    /// <summary>
    /// <c>--stop-with-host</c>: with <c>--listen</c> and a host token (<c>MEITOU_HOST_TOKEN</c>), the server ends when its host's connection has been gone
    /// a few seconds, and when no host came in three minutes (the game's Host menu starts its server this way).
    /// </summary>
    public bool StopWithHost;
    /// <summary>
    /// <c>--max-players</c>: with <c>--listen</c>, the most players seated at once, the host among them (<see cref="Simulation.Replication.Hub.HubSettings.MaxPlayers"/>);
    /// 0: no limit.
    /// </summary>
    public int MaxPlayers;
    /// <summary>
    /// <c>--join-rate</c>: with <c>--listen</c>, max players admitted from the login queue per second (0: unlimited; null: dedicated server default).
    /// </summary>
    public double? JoinRate;
    /// <summary>
    /// <c>--max-queue</c>: with <c>--listen</c>, max proven clients waiting in the login queue (0: reject when full; null: dedicated server default).
    /// </summary>
    public int? MaxQueue;

    /// <summary>
    /// Proven logins that can wait for admission. Uncapped hosted games have no queue by default.
    /// </summary>
    internal int QueueSlots => MaxQueue ?? (!StopWithHost || MaxPlayers > 0 ? HubSettings.DefaultMaxQueue : 0);

    /// <summary>
    /// Connections reserved for queued players and new handshakes.
    /// </summary>
    internal int PendingSlots => QueueSlots + HubSettings.HandshakeSlots;

    /// <summary>
    /// All connections the hub accepts, including pending logins. Zero leaves the total unlimited.
    /// </summary>
    internal int ClientLimit => MaxPlayers > 0 ? MaxPlayers + PendingSlots : 0;

    /// <summary>
    /// Keep the usual UDP ceiling unless it would exclude a configured player, queue or handshake slot.
    /// </summary>
    internal int UdpLimit => ClientLimit > 0 ? Math.Max(HubSettings.ConnectionLimit, ClientLimit) : 0;

    /// <summary>
    /// <c>--public</c>: with <c>--listen</c> over UDP, the server asks Meitou's service to put it on the public server list
    /// (<see cref="ServerListing"/>, docs/replication.md "Server list").
    /// </summary>
    public bool Public;
    /// <summary>
    /// <c>--server-name</c>: with <c>--listen</c>, the name the server gives to anyone who asks (<see cref="ServerIdentity"/>); null: the default.
    /// </summary>
    public string? ServerName;
    /// <summary>
    /// <c>--public-port</c>: with <c>--public</c>, the UDP port the server is reached on from the internet when it is not the <c>--listen</c> one
    /// (a container's published port, a router's forwarded one); null: the <c>--listen</c> port.
    /// </summary>
    public int? PublicPort;

    /// <summary>
    /// Optional DNS name to advertise alongside the verified server address.
    /// </summary>
    public string? PublicHost;
    /// <summary>
    /// <c>--pause-when-empty</c>: with <c>--listen</c>, the server's clock stops while no player is connected and runs again when one joins.
    /// </summary>
    public bool PauseWhenEmpty;

    /// <summary>
    /// Whether admins can toggle pause with the pause binding. Defaults off on dedicated servers and on for hosted games.
    /// </summary>
    public bool? AdminPauseKey;

    /// <summary>
    /// <c>--release-normal-speed</c>: with <c>--listen</c>, withdraws a seat's non-forced 1x speed vote after 30 unpaused seconds out of combat;
    /// null: the default (off).
    /// </summary>
    public bool? ReleaseNormalSpeed;

    /// <summary>
    /// <c>--release-normal-seconds</c>: with <c>--listen</c> and <see cref="ReleaseNormalSpeed"/> on, the unpaused seconds out of combat before
    /// a seat's non-forced 1x speed vote is withdrawn; null: <see cref="ServerClockPolicy.NormalSpeedTimeoutSeconds"/> (30).
    /// </summary>
    public double? ReleaseNormalSeconds;

    /// <summary>
    /// When to reduce the simulation rate on a dedicated server. Omission selects automatic switching.
    /// </summary>
    public SlowshiftMode? Slowshift;

    /// <summary>
    /// <c>--rcon-port</c>: with <c>--listen</c> and <c>MEITOU_RCON_PASSWORD</c>, the TCP port the Source RCON listener accepts on; null: disabled.
    /// </summary>
    public int? RconPort;
    /// <summary>
    /// <c>--rcon-bind</c>: with <c>--rcon-port</c>, the IP address the Source RCON listener binds to (default <c>127.0.0.1</c>).
    /// </summary>
    public string? RconBind;

    /// <summary>
    /// <c>--max-coalition-factions</c>: optional server cap on factions per coalition (0 = unlimited, the default).
    /// </summary>
    public int MaxCoalitionFactions;
    /// <summary>
    /// <c>--boss-loot-claim-seconds</c>: anti-ninja boss loot claim window in seconds (default 120; 0 disables).
    /// </summary>
    public float? BossLootClaimSeconds;
    /// <summary>
    /// <c>--logout-near-enemies</c>: how many game seconds an enemy that only stands near keeps a character in the world after its player left
    /// (default 0: as long as it is near).
    /// </summary>
    public float LogoutNearEnemySeconds;
    /// <summary>
    /// <c>--max-ko-minutes</c>: cap on knock-out timer duration in minutes at 1x speed (null follows mode: 15 in Clans, 0 in Co-op; 0: uncapped).
    /// </summary>
    public float? MaxKoMinutes;
    /// <summary>
    /// <c>--war-open-reinforcements</c>: allow factions to join ongoing wars without both war leaders approving under <c>--mutual-war</c>.
    /// </summary>
    public bool WarOpenReinforcements;

    /// <summary>
    /// Disable consensual sparring between clans.
    /// </summary>
    public bool NoSparring;

    /// <summary>
    /// Multiplier on combat XP gained while sparring (<c>--sparring-xp</c>; default 0.5).
    /// </summary>
    public float SparringXp = Simulation.ServerScaling.DefaultSparringXp;

    /// <summary>
    /// Allows new faction and building names in any script.
    /// </summary>
    public bool AllowNonLatinNames;

    /// <summary>
    /// Records anonymous fights, knockouts, deaths and goods taken between players (<c>--combat-data</c>; <see cref="Host.CombatData"/>).
    /// </summary>
    public bool CombatData;

    /// <summary>
    /// Optional dedicated administration HTTP port.
    /// </summary>
    public int? AdminPort;

    /// <summary>
    /// Administration listener address, loopback by default.
    /// </summary>
    public string? AdminBind;

    /// <summary>
    /// Admin password from <c>meitou.server.json</c> (<c>adminPassword</c>), never from the command line; null when unset.
    /// <see cref="ServerHubHost.AdminPasswordVariable"/> overrides it.
    /// </summary>
    public string? AdminPassword;

    /// <summary>
    /// Server join password from <c>meitou.server.json</c> (<c>serverPassword</c>), never from the command line; null when unset.
    /// <see cref="ServerHubHost.ServerPasswordVariable"/> overrides it.
    /// </summary>
    public string? ServerPassword;

    /// <summary>
    /// Join password supplied by a client connecting to a password-protected server; null when none.
    /// </summary>
    public string? JoinPassword;

    /// <summary>
    /// Source RCON password from <c>meitou.server.json</c> (<c>rconPassword</c>), never from the command line; null when unset.
    /// <see cref="Multiplayer.RconServer.PasswordVariable"/> overrides it.
    /// </summary>
    public string? RconPassword;

    /// <summary>
    /// Host token from <c>meitou.server.json</c> (<c>hostToken</c>), never from the command line; null when unset.
    /// <see cref="ServerHubHost.HostTokenVariable"/> overrides it.
    /// </summary>
    public string? HostToken;

    /// <summary>
    /// The chat translation service's key from <c>meitou.server.json</c> (<c>chatTranslationKey</c>), never from the command line; null when unset.
    /// <see cref="ServerHubHost.ChatTranslationKeyVariable"/> overrides it.
    /// </summary>
    public string? ChatTranslationKey;
    /// <summary>
    /// <c>--title-notice</c>: a text the title shows in a message box when it opens (a connection that failed explains itself there).
    /// </summary>
    public string? TitleNotice;
    /// <summary>
    /// A startup join waiting for the player to choose a name at the title.
    /// </summary>
    internal Multiplayer.JoinRequest? PendingJoin;
    /// <summary>
    /// The title is open on a server's mods only for the join this run was started with (the restart of a mod switch): when that join ends without
    /// the server entered, the title starts again on the player's own (<see cref="Multiplayer.ServerSessions.LeavesServerMods"/>).
    /// </summary>
    internal bool TitleOnServerMods;

    /// <summary>
    /// <c>--connect</c>: the address of a replication hub to connect to: <c>host:port</c> (over <see cref="EffectiveTransport"/>), <c>udp://host:port</c> or <c>tcp://host:port</c>.
    /// </summary>
    public string? Connect;
    /// <summary>
    /// <c>--transport</c>: the links the hub and the replica use, <c>udp</c> (null: the default), <c>tcp</c> or <c>steam</c> (peer-to-peer over Steam Datagram Relay,
    /// docs/replication.md "## Steam"); the value is kept as written and checked by <see cref="CheckTransport"/>.
    /// </summary>
    public string? Transport;
    /// <summary>
    /// The join a <c>+connect</c> argument, <c>+connect_lobby</c> or a <c>meitou://join/</c> link gave (docs/replication.md "## Steam"): an address is already
    /// in <see cref="Connect"/>; a lobby is read in <see cref="Connect"/> as <c>lobby:&lt;id&gt;</c> until Steam says who hosts it.
    /// </summary>
    public JoinTarget? Join;
    /// <summary>
    /// Whether the run is a multiplayer one that uses the Steam client's networking: a hub (<c>--listen</c>), a replica (<c>--connect</c>, a join) or the
    /// Steam transport.
    /// </summary>
    public bool WantsSteamNetwork => Listen is not null || Connect is not null || Transport == Steamworks.SteamTransports.Name;
    /// <summary>
    /// <c>--no-steam-online</c>: do not connect to the Steam client for multiplayer (lobbies, Rich Presence, join requests, the Steam transport).
    /// </summary>
    public bool NoSteamOnline;
    /// <summary>
    /// <c>--player-id</c>: with <c>--connect</c>, the display name to use instead of the saved multiplayer name.
    /// </summary>
    public string? PlayerId;
    /// <summary>
    /// <c>--net-delay</c>, <c>--net-jitter</c>, <c>--net-loss</c>: with <c>--connect</c>, the latency, jitter and loss the replica's link is made to have
    /// (a test aid, <see cref="Simulation.Replication.Transport.DelayedConnection"/>); null: the link as it is.
    /// </summary>
    public Simulation.Replication.Transport.NetImpairment? NetImpairment;
    /// <summary>
    /// <c>--bots</c>: with <c>--connect</c>, how many headless bot clients to run in this process instead of the game (0: none).
    /// </summary>
    public int Bots;
    /// <summary>
    /// <c>--bot-order</c>: with <c>--bots</c>, the mean seconds between a bot's orders.
    /// </summary>
    public double BotOrderSeconds = 6;
    /// <summary>
    /// <c>--world-setting key=value</c>: with <c>--new-game</c>, per-world advanced difficulty settings (<see cref="Title.NewGameSettings"/>).
    /// </summary>
    public List<string> WorldSettings { get; } = [];
    /// <summary>
    /// <c>--ui-showcase</c>: with <c>--screenshot</c>, pictures of the HUD, inventory, stats, map, menus, a trade and a conversation.
    /// </summary>
    public bool UiShowcase;
    /// <summary>
    /// With <c>--screenshot</c>: one HUD/panel to open for the picture (null: the HUD only).
    /// </summary>
    public string? UiPanel;
    /// <summary>
    /// With <c>--screenshot</c>: the settings menu's Graphics page in a set of states (docs/native-ui.md "Settings"), one picture each.
    /// </summary>
    public bool SettingsShowcase;
    /// <summary>
    /// With <c>--screenshot</c>: control ticks (and their real time of simulation, at speed 1) run before the picture, with no input.
    /// </summary>
    public int Ticks;
    /// <summary>
    /// <c>--no-population</c> (an empty world), <c>--new-game</c> (a new game at a start), <c>--list-starts</c> (print the starts and exit) and
    /// <c>--data-check</c> (print the load order's data problems and exit).
    /// </summary>
    public bool NoPopulation, NewGame, ListStarts, DataCheck;
    /// <summary>
    /// <c>--wiki-export &lt;dir&gt;</c>: write the agent wiki's generated JSON files from the game data and exit (<see cref="WikiExport"/>).
    /// </summary>
    public string? WikiExport;

    /// <summary>
    /// <c>--facts-only</c> with <c>--wiki-export</c>: leave out every description text taken from the game data.
    /// </summary>
    public bool WikiFactsOnly;
    /// <summary>
    /// The animation sandbox (<c>--sandbox [n]</c>): 0 off, else the number of characters (1 or 2) on a flat wireframe floor.
    /// </summary>
    public int Sandbox;
    /// <summary>
    /// The CHARACTER record (name or id) the sandbox spawns (null: the default new-game start's first squad member).
    /// </summary>
    public string? SandboxCharacter;
    /// <summary>
    /// The sandbox hero's start state, comma-separated: walk, run or free; a fixed speed in units/s; patrol (a 400-unit line), for pictures.
    /// </summary>
    public string? SandboxMode;
    /// <summary>
    /// <c>--sandbox-races</c>: one character of every person race (a CHARACTER record listing only that race) in rings round the pair, whatever n is.
    /// </summary>
    public bool SandboxRaces;
    /// <summary>
    /// <c>--sandbox-animals</c>: one animal of every race the ANIMAL_CHARACTER records use, in the rings.
    /// </summary>
    public bool SandboxAnimals;
    /// <summary>
    /// <c>--pbr-masks</c>: opt every loaded material into the 4-channel RGBA PBR mask layout (<see cref="Rendering.Frame.PbrMaterialMode"/>).
    /// </summary>
    public bool PbrMasks;
    /// <summary>
    /// <c>--graphics-studio [cornell|pbr|asset|dynamic|stress]</c>: launches the isolated Cornell Box GI, PBR and dynamic GI test studio.
    /// </summary>
    public string? GraphicsStudio;
    /// <summary>
    /// <c>--studio-time &lt;seconds&gt;</c>: locks or targets a specific animation time in <c>--graphics-studio dynamic</c> or <c>stress</c>
    /// (null: live clock, or multi-phase capture under <c>--screenshot</c>).
    /// </summary>
    public double? StudioTime;
    /// <summary>
    /// <c>--studio-mesh &lt;path&gt;</c>: external <c>.mesh</c> file(s) loaded into the graphics studio's asset inspector.
    /// </summary>
    public List<string> StudioMeshes = [];
    /// <summary>
    /// <c>--studio-diffuse &lt;path&gt;</c>: external diffuse+gloss texture for the graphics studio's asset inspector.
    /// </summary>
    public string? StudioDiffuse;
    /// <summary>
    /// <c>--studio-normal &lt;path&gt;</c>: external normal+opacity texture for the graphics studio's asset inspector.
    /// </summary>
    public string? StudioNormal;
    /// <summary>
    /// <c>--studio-mask &lt;path&gt;</c>: external PBR mask texture (MEWA, ORM or RMA according to <see cref="StudioLayout"/>) for the asset inspector.
    /// </summary>
    public string? StudioMask;
    /// <summary>
    /// <c>--studio-orm &lt;path&gt;</c>: external standard ORM texture (R AO, G roughness, B metallic) for the asset inspector (implies layout <c>orm</c>).
    /// </summary>
    public string? StudioOrm;
    /// <summary>
    /// <c>--studio-emissive &lt;path&gt;</c>: external RGB emissive texture for the asset inspector.
    /// </summary>
    public string? StudioEmissive;
    /// <summary>
    /// <c>--studio-layout &lt;orm|mewa|rma&gt;</c>: explicit PBR channel packing for the asset inspector.
    /// </summary>
    public string? StudioLayout;
    /// <summary>
    /// <c>--studio-compare</c>: places the studio asset side-by-side (left Vanilla, right PBR).
    /// </summary>
    public bool StudioCompare;
    /// <summary>
    /// <c>--studio-spin</c>: rotates the studio asset smoothly on a circular turntable platform (6 s per full revolution; captures 60 FPS frames under <c>--screenshot</c>).
    /// </summary>
    public bool StudioSpin;
    /// <summary>
    /// <c>--look-preset &lt;name|path&gt;</c>: applies a saved look preset (from the presets folder or a JSON file path) in headless screenshots and studio runs.
    /// </summary>
    public string? LookPreset;
    /// <summary>
    /// <c>--terrain-sandbox [x,z]</c>: the empty world round a flat spot whose ground is a field of tiles, one per ground texture
    /// (GroundRelief.FieldCentre).
    /// </summary>
    public (float X, float Z)? TerrainSandbox;
    /// <summary>
    /// The terrain sandbox's default spot: the flattest 2000-unit square of the heightmap found (16 cm of relief, 0.25% slope; docs/render-terrain.md
    /// "Ground relief").
    /// </summary>
    public static readonly (float X, float Z) TerrainSandboxSpot = (38376, -8280);
    /// <summary>
    /// <c>--terrain-sandbox cliffs</c>: the field of cliff textures on a steep face instead.
    /// </summary>
    public bool TerrainSandboxCliffs;
    /// <summary>
    /// The cliff field's default spot: an even 45-degree face about 1 km across facing −Z, the steadiest found (plane-fit residual 2.7 units over
    /// 800).
    /// </summary>
    public static readonly (float X, float Z) CliffSandboxSpot = (92164, 123124);
    /// <summary>
    /// The looping duel for trailers (<c>--duel [x,z]</c>, docs/simulation.md "Duel"): two Samurai Heavy fight on rails at sunset, the same fight
    /// every lap.
    /// </summary>
    public bool Duel;
    /// <summary>
    /// Where the duel is fought (null: the built-in dune crest).
    /// </summary>
    public (float X, float Z)? DuelAt;
    /// <summary>
    /// The battle (<c>--battle n unit m unit</c>, docs/simulation.md "Battle"): two groups of NPCs, each a count of one CHARACTER or ANIMAL_CHARACTER
    /// record (name or id).
    /// </summary>
    public (int Count, string Unit)[]? Battle;
    /// <summary>
    /// The optional fifth <c>--battle</c> value: each block in this many rows (the back row takes the rest), or null for rows of 25.
    /// </summary>
    public int? BattleRows;
    /// <summary>
    /// <c>--battle-width a[,b]</c>: fighters per row of each side (one value: both), over <see cref="BattleRows"/>; null for a side that keeps its
    /// rows.
    /// </summary>
    public int?[] BattleWidth = [null, null];
    /// <summary>
    /// <c>--battle-map sandbox</c>: the battle is fought on the sandbox's flat floor instead of the map.
    /// </summary>
    public bool BattleFlat;
    /// <summary>
    /// <c>--battle-map x,z</c>: where on the map the battle is fought (null: the plateau, <see cref="BattleScenario.BattleSpot"/>).
    /// </summary>
    public (float X, float Z)? BattleAt;
    /// <summary>
    /// <c>--battle-no-fear</c>: nobody runs away, every fighter fights until it is down (no flee system).
    /// </summary>
    public bool BattleNoFear;
    /// <summary>
    /// The start to play (null = the default); with <c>--move-to</c> the picture shows a selected squad walking.
    /// </summary>
    public string? NewGameName;
    /// <summary>
    /// <c>--move-to</c>: with <c>--new-game</c>, the squad is selected and ordered to walk to this X/Z.
    /// </summary>
    public (float X, float Z)? MoveTo;
    /// <summary>
    /// Interactive run that closes itself after this many seconds and prints the frame rate (an unattended smoke test).
    /// </summary>
    public double? QuitAfter;
    /// <summary>
    /// A save folder (Meitou's or the original game's) started in instead of a new world, loaded as the game menu's Load does (<c>--load</c>).
    /// </summary>
    public string? Load;
    /// <summary>
    /// <c>--continue</c>: start in the newest save (<see cref="Meitou.Content.SaveModList.Scan"/>), resolved into <see cref="Load"/> once the install
    /// is found.
    /// </summary>
    public bool Continue;
    /// <summary>
    /// <c>--replay &lt;file.mrep&gt;</c>: launch directly into standalone playback of a saved replay file.
    /// </summary>
    public string? Replay;
    /// <summary>
    /// Optional local TCP port for agent commands.
    /// </summary>
    public int? ControlPort;
    /// <summary>
    /// <c>--exec "a; b"</c> (alias <c>--setup</c>): console commands run once, in order, after the world has loaded and settled (AgentChannel); the
    /// first failing command stops the list and fails the run (exit code 3).
    /// </summary>
    public string? Exec;
    /// <summary>
    /// <c>--screenshot-after &lt;s&gt;</c>: once the setup is done, wait this many real seconds, save one frame (<see cref="ShotOut"/>) and quit.
    /// </summary>
    public double? ShotAfter;
    /// <summary>
    /// <c>--screenshot-out &lt;png&gt;</c>: where <see cref="ShotAfter"/> saves (default ./meitou-shot.png).
    /// </summary>
    public string? ShotOut;
    /// <summary>
    /// <c>--play-bench &lt;dir&gt;</c>: the interactive game driven by a script, every frame measured, the results written there (PlayBench).
    /// </summary>
    public string? PlayBench;
    /// <summary>
    /// <c>--play-sweep &lt;file&gt;</c>: the play bench runs this sweep file's tiers, views and switches instead of its script (PlaySweep); read and
    /// checked while the options are parsed.
    /// </summary>
    internal DevTools.SweepFile? Sweep;
    /// <summary>
    /// <c>--benchmark &lt;tier&gt;</c>: the launcher benchmark at this QualityTiers preset (docs/bench.md "Launcher benchmark"); null: not one.
    /// </summary>
    public int? Benchmark;
    /// <summary>
    /// <c>--benchmark-out &lt;dir&gt;</c>: where the launcher benchmark writes frames.csv, summary.md and result.json.
    /// </summary>
    public string? BenchmarkOut;
    /// <summary>
    /// <c>--benchmark-scenario &lt;id&gt;</c>: the launcher benchmark's scenario (BenchmarkSpec.Scenarios; Program exits 7 for an unknown one).
    /// </summary>
    public string BenchmarkScenario = DevTools.Benchmark.BenchmarkSpec.DefaultScenario;
    /// <summary>
    /// <c>--no-precompile</c>: the methods are compiled on their first call only, not ahead on a background thread (JitWarmup).
    /// </summary>
    public bool NoPrecompile;
    /// <summary>
    /// The renderer for the whole frame: <c>vulkan</c> or <c>metal</c> (macOS only); <see cref="DefaultRenderer"/> unless <c>--renderer</c> names one.
    /// </summary>
    public string Renderer = DefaultRenderer();
    /// <summary>
    /// <c>--metal-gpu-budget &lt;MB&gt;</c>: the Metal memory guard's ceiling for this run, over <c>MEITOU_METAL_GPU_BUDGET_MB</c> (the launcher's
    /// setting); null: that, else the default.
    /// </summary>
    public ulong? MetalGpuBudgetMb;
    /// <summary>
    /// With <c>--screenshot</c>: a staged scene to check behaviour offscreen (<c>--scene</c>: fight, turret, bed, acid, menu; ScreenshotScenes).
    /// </summary>
    public string? Scene;
    /// <summary>
    /// The scene's frames and the control ticks between them (<c>--scene-frames</c>, <c>--scene-every</c>).
    /// </summary>
    public int SceneFrames = 8, SceneEvery = 30;
    /// <summary>
    /// The CHARACTER record (name or id) the fight and turret scenes spawn as enemies (<c>--scene-npc</c>).
    /// </summary>
    public string SceneNpc = DefaultSceneNpc;
    /// <summary>
    /// <see cref="SceneNpc"/>'s default (the launcher benchmark keeps it).
    /// </summary>
    public const string DefaultSceneNpc = "Bandit";
    /// <summary>
    /// The town (name, part of it) the turret scene moves the squad to first (<c>--scene-town</c>; null: the nearest turret to where the save is).
    /// </summary>
    public string? SceneTown;

    /// <summary>
    /// Metal in the Mac's ARM build, which then needs nothing installed; Vulkan in every other, the Mac's Intel build included.
    /// </summary>
    static string DefaultRenderer()
    {
#if MEITOU_METAL
        if (OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64) return "metal";
#endif
        return "vulkan";
    }

    #endregion

    #region Command line

    /// <summary>
    /// The command line's help text (its Keys part is also logged when play starts).
    /// </summary>
    public const string Usage = """
        meitou [where] [options]     boots into the world with the Kenshi camera (default --town "The Hub")
          --fps-limit <n>            frame limit when vsync is off (default 150 from meitou.user.json; 0 = unlimited)
          --vsync / --no-vsync       vsync (default off)
          --seed <n>                 the world seed (default 0)
          --mods-cfg <file>          read the enabled mods from this file instead of data/mods.cfg (also MEITOU_MODS_CFG); the launcher still writes the real one
          --plugins-dir <dir|off>    with --server: folder of server-only code plugins (default <data>/plugins; off disables it)
          --utf8-names               file and mod names as UTF-8 on Windows too, as on Linux and macOS (multiplayer sessions across systems)
          --server                   the world scales as a dedicated server's for many players (with --no-gpu; docs/simulation.md "Server scaling")
          --listen <port>            with --server --no-gpu: accept replica clients on this port, over UDP unless --transport says otherwise (docs/replication.md "Transport and fan-out")
          --slowshift <on|off|always> dedicated server: automatic 30/15/10 Hz (on, default), fixed 30 Hz (off) or fixed 15 Hz (always)
          --send-rate <n>            with --listen: target sends to clients per second (default 15)
          --adaptive-send-rate <on|off>  dedicated server: send twice per three ticks under pressure on the 15 TPS budget (default on)
          --combat-data              dedicated server: record anonymous fights, knockouts, deaths and goods taken between players (docs/dedicated-server.md "Combat data")
          --freeze-offline           Suspend offline factions and protect their characters and buildings.
          --local-raid-spawns [on|off]  Spawn raids outside player outposts after the countdown (default on in clans only).
          --clan-progression <on|off>  Enable Clans progression (default off).
          --hub-restoration <on|off>  Enable Hub projects under Clans progression (default on).
          --admin-hub-tier <on|off>  Allow admins to change the Hub tier in F10 (default off).
          --chat-titles <on|off>  Enable rented chat badges under Clans progression (default on).
          --hub-costs <json>  Replacement tier bills keyed by tier number then item ID or cats.
          --raid-scaling <outposts|tier|off>  Clans: scale raid size by outpost count (default), by target tier or leave it unchanged.
          --adaptive-patrol-spawns <on|off>  Allow closer wild patrol spawns away from cameras when crowded (default on).
          --local-patrols <on|off>  Encourage wild patrols to stay within two sectors of their spawn (default on).
          --raid-budget <n>          Maximum concurrent raids across the server (default 20, 0 queues all).
          --no-offline-raids [on|off]  Prevent hostile campaigns against offline factions (default on).
          --no-offline-break-ins [on|off]  Clans: stop NPCs breaking into offline clans' bases (default on).
          --no-offline-war           with --server: prevent declaring war on offline human factions
          --offline-cages-open       with --server: an offline clan's locked cages, poles and peelers do not hold other clans' player characters
          --no-camera-leash          Let clients' cameras leave their squads (by default only admins' may).
          --force-camera-leash       Keep each client camera but an admin's near its own squads (the default).
          --free-building-moves      with --server: clients may move buildings with the build gizmo past half their size, as their setting says
          --local-hidden-slots       only your faction sees slots as hidden (default: reveal gear to enemies and in PvP zones)
          --shared-hidden-slots      hide slots for everyone even in PvP
          --dye-all-gear <mode>      player gear dye mode: off, per-item or on (default per-item)
          --no-player-shops          disable multiplayer shop counters
          --hide-speed-voters        with --listen: in Clans only admins see who votes for which speed, the others how many do
          --no-feedback-saves        with --listen: players' feedback reports never carry the server's save
          --player-quicksaves        with --listen: any player may quicksave and quickload the server's players' slot with the /quicksave and
                                     /quickload chat commands, in Clans only an admin's; each at most once a minute
          --player-chat-channels     with --listen: allow non-admin players to create and manage custom chat channels
          --global-chat-opt-out      with --listen: allow players to opt out of built-in Global chat (announcements still reach everyone)
          --mutual-war               with --listen: a war needs both factions to declare it; factions not at war cannot attack or rob each other
          --learn-in-place           Blueprints and maps are read where they lie, for the reader's faction, and never move (docs/game/loot-recovery.md).
          --vendor-respawn [hours]   with --server: a town shop whose vendor is dead, held or gone for that many game hours gets a new one (0-2400, bare flag: 12, default 0)
          --daily-restock            with --server: traders restock at midnight each game day (docs/simulation.md)
          --daily-npc-wages          with --server: top up NPC shopping squads to their wage once per game day
          --npc-shopping-allowance <cats>  with --server: daily budget for unwaged NPC shopping squads (default 2000, 0 disables)
          --npc-consume-purchases    with --server: NPC shoppers consume purchases immediately
          --npc-price-ceiling <pct>  with --server: max % of normal price NPCs pay at player counters, 0-10000 (default 0: off, proposed 150)
          --market-order-expiry <d>  with --server: expire inactive player shop buy orders after d real days, 0-3650 (default 0: off, proposed 7)
          --hide-unfunded-buy-orders with --server: hide unfunded buy orders and cap advertised counts to affordable units
          --suspend-abandoned-shops  with --server: suspend shops of inactive or dissolved factions using --abandoned-house-reclaim days
          --outpost-upkeep <a,b,c,d> with --server: base daily cats by tier (Clans 500,1000,2000,4000 + expansion and founding fees, 0 disables all)
          --town-property-upkeep <pct> with --server: daily % upkeep on player-owned NPC-town real estate, 0-100 (default 2, 0 disables)
          --offline-upkeep           with --server: charge property and outpost upkeep even when the faction is offline
          --no-offline-rent          with --server: skip recurring house and inn rent while the tenant is offline
          --rent-grace-hours <hours> with --server: game hours an overdue rent is retried before ending, 0-2400 (default 24, 0 immediate)
          --real-day-billing         with --server: bill property upkeep, outpost upkeep and player rent per real UTC day instead of per game day
          --town-house-buyback <pct> with --server: NPC town buyback percentage of house price, 0-100 (default 75, 0 disables)
          --per-player-vendor-cats   with --server: each player faction trades with its own share of a trader's purse (docs/simulation.md)
          --vendor-stock-mult <x>    with --server: multiplier on NPC vendor shop stock amounts, 0.1-10 (default 1)
          --boss-attack-slots <n>   with --server: simultaneous melee attackers per NPC boss, 1-5 (default 1)
          --boss-respawn <hours>     with --server: a unique character dead, held or unconscious for that many game hours is made again (default 0: never)
          --boss-regear <hours>      with --server: a looted or partially looted unique boss re-gears emptied slots after that many game hours unless kidnapped (default 72, 0: never)
          --vendor-leash <metres>   with --server: shop squad radius, 0-500 (Clans 30, Co-op 0, 0 disables)
          --boss-leash <metres>     with --server: pursuit radius for bosses and guards at home, 0-500 (default 500, 0 disables)
          --boss-guards <factor>     with --server: a living unique character's guard squads at home are made this many times as large, 1-10 (default 1)
          --boss-guard-respawn <hours> with --server: boss guards under that size for that many game hours are made again (default 0: never)
          --relocate-nests           with --server: try a new location in the same zone on nest respawn (default off)
          --nest-respawn <hours>     with --server: a nest wiped out for that many game hours stands again as a new one (default 0: never)
          --loot-respawn <hours>     with --server: nest loot and town container stock come back that many game hours after being taken or opened (default 0: never)
          --guard-lab-loot           with --server --loot-respawn: wait for players to leave and restore missing lab spider defenders before refilling lab containers (default off)
          --unique-respawn <hours>   with --server: a town's artifacts and special items gone from its containers are put back after that many game hours (default 0: never)
          --reclaim-notice <hours>   with --server: the notice a reclaim by eminent domain gives a house's holder, 0-2400 game hours (default 24)
          --blueprint-recovery <days> with --server: a lost one-time-loot blueprint comes back once, 1-60 game days after its last copy went (default 0: never)
          --no-takeovers             with --server: no town changes to its override version, whatever the world states say (docs/simulation.md)
          --npc-relations-change     with --server: fights and dialogue change the relations between NPC factions, as in the original (default: they stay fixed)
          --npc-ally-town-fights     with --server: resident NPCs defend allied players against the host town's guards, as in the original (default: off in Clans)
          --no-boss-assassination    with --server: a unique character is never knocked out from behind or kidnapped in its sleep (docs/simulation.md)
          --spawn-towns <list>       with --server: extra starting towns by comma-separated name or record id (default none)
          --start-stats <n|n-n>      with --server: every stat of a new player's characters starts at that level, 1-100, or is rolled in that range (default: the game start's)
          --no-landlords             with --server: no selling houses of outposts on their own, no eminent domain, no renting (docs/simulation.md)
          --no-road-building         with --server: blocks placing or moving exterior buildings within 25 m of a road (docs/replication.md)
          --no-meitou-chat-highlight with --listen: do not highlight chat names of players carrying a Meitou weapon in yellow (default: on)
          --max-houses-per-town <n>  with --server: the most houses one clan may own or rent in one town, 0-1000 (default 1, 0: no cap)
          --characters-per-player <n> with --server: characters per player in a faction in Clans mode, 1-2048 (default 10)
          --coop-faction-size <n>    with --server: total character limit of the shared faction in Co-op mode, 1-2048 (default 30)
          --coop-squad-size <n>      with --server: maximum members in one squad in Clans and Co-op modes, 1-2048 (default 20)
          --coop-max-squads <n>      with --server: maximum squads a human faction may create in Clans and Co-op modes, 1-2048 (default 10)
          --chat-local-radius <units> with --listen: how far Local chat carries from the speaker, 1-100000 world units (default 2250, the camera leash)
          --chat-translation <service> with --listen: machine-translate chat between players' languages: off, libretranslate, google or azure
                                     (default off; the key goes in meitou.server.json chatTranslationKey or MEITOU_CHAT_TRANSLATION_KEY)
          --chat-translation-url <url> with --listen: the LibreTranslate server (default http://localhost:5000) or the Azure endpoint
          --chat-translation-region <r> with --listen: the Azure Translator resource's region (default: none, a global resource)
          --chat-translation-daily-chars <n> with --listen: the most characters sent to the service a day, 0 no limit (default 16000)
          --chat-translation-channels <names> with --listen: channels translated, comma-separated: global, local, faction, coalition, custom
                                     (default global,local)
          --no-voice                 with --listen: disable proximity voice chat on this server (default: on)
          --voice-radius <units>     with --listen: how far proximity voice chat carries from the speaker, 1-100000 world units (default: same as --chat-local-radius, 2250)
          --pvp-zone <names>         with --listen: biome groups (comma-separated names or ids) where factions fight without a war (default Bast; off: none)
          --logout-near-enemies <s>  with --server: how long an enemy that only stands near keeps a character in the world after its player left, 0-3600 game seconds (default 0: as long as it is near)
          --max-ko-minutes <m>       with --server: maximum knockout timer in minutes at 1x speed for all characters, 0-1440 (default 15 in Clans, 0 in Co-op; 0: uncapped)
          --sparring-xp <x>          with --server: multiplier on combat XP gained while sparring, 0-10 (default 0.5; 0: none, 1: normal)
          --interaction-time <x>     with --server: picking a lock and cutting one or shackles with a tool take x times as long (default 1; 0.5: half)
          --motd <text>              The greeting each joining player gets in a message box.
          --discord-url <url>        Optional Discord invite link shown in the MOTD window.
          --kofi-url <url>           Optional Ko-fi link shown in the MOTD window.
          --ticket-webhook <url>     Private Discord notifications for new tickets.
          --moderation-webhook <url|outbox>  Send bans and warnings to Discord or a local bot.
          --player-mode <coop|clans> with --listen: the seats' mode before the first client joins (default: as the world is)
          --stop-with-host           with --listen: end the server when its host (MEITOU_HOST_TOKEN) has gone (the Host game dialog starts servers so)
          --max-players <n>          with --listen: up to 500 on dedicated UDP/TCP, 200 on Steam or hosted games (default 0: no limit)
          --join-rate <n>            with --listen: max players admitted from the login queue per second (default 2 on dedicated, 0: unlimited)
          --max-queue <n>            with --listen: max players waiting in the login queue (default 500 on dedicated, 0: reject when full)
          --public                   with --listen over UDP: put the server on the public server list (its address becomes public)
          --server-name <text>       with --listen: the server's name in the server browser, up to 48 characters (default "Meitou server")
          --public-host <name>       with --public: DNS name resolving to this server's public IPv4 address
          --public-port <port>       with --public: the UDP port players reach the server on, when it is not the --listen one
          --pause-when-empty         with --listen: stop the clock while no player is connected
          --admin-pause-key <on|off> with --listen: allow admins to toggle pause by keyboard (default off on dedicated servers)
          --release-normal-speed <on|off> with --listen: drop a seat's 1x speed vote after 30 s out of combat (default off)
          --release-normal-seconds <s> with --listen: seconds out of combat before a dropped 1x vote (1-3600, default 30)
          --title-notice <text>      show this text in a message box when the title opens
          --connect <address>        (host:port, udp://host:port or tcp://host:port) play on a replication hub's world as a replica client (a server run with --server --no-gpu --listen); with --bots: bots instead
          --transport <udp|tcp|steam> the links of --listen and --connect: udp (default), tcp or steam (peer to peer over Steam Datagram Relay: --listen <virtual port>, --connect <steamid64>[:<port>])
          --no-steam-online          do not connect to the Steam client for multiplayer (lobbies, Rich Presence, Join Game, --transport steam)
          +connect <target>          join a game: lobby:<id> (a Steam lobby) or ip:<host:port>; also +connect_lobby <id> and a meitou://join/... link
          --player-id <id>           with --connect: your multiplayer name (required without a saved name when running headless)
          --net-delay <ms>           with --connect: test aid, adds ms to the link's round trip (half each way)
          --net-jitter <ms>          with --connect: test aid, moves each message's delay by up to ms either way
          --net-loss <percent>       with --connect: test aid, holds that share of the messages back by a retransmission timeout
          --bots <n>                 with --connect: run n bot clients in this process, no world, no window (they move and select their characters)
          --bot-order <seconds>      with --bots: mean seconds between a bot's orders (default 6)
          --nav-prebake <set>        with --server: build or load the navmesh of none, towns (the towns' zones) or all zones with land at boot (default towns, none under --stop-with-host)
          --nav-background-rebuild <on|off>  dedicated server: use older compatible meshes during gradual rebuilds (default on)
          --nav-prebake-radius <n>   with --nav-prebake towns: also the land zones within n zones of a town's (default 0)
          --nav-zone-budget <n>      dedicated server: start reclaiming unused navmesh zones above n loaded zones (default based on memory)
          --ragdoll-proxy <on|off>   with --server: a whole-body ragdoll is one root body on the server, limbs and carried bodies are the replicas' own (default on)
          --animation-proxy <on|off> with --server: lightweight animation proxy on the server, multi-layer blending on replicas (default on)
          --sim-threads <n>          with --server: fixed simulation thread count (default: P-core count on pinned hybrid CPUs, else cores - 2, max 16)
          --pin-cores <on|off>       with --server: reserve a tick core on Linux AMD and hybrid CPUs (default on)
          --huge-pages <on|off>      with --server: paced background MADV_COLLAPSE huge-page promotion on Linux (default on)
          --ui <faithful|meitou>      UI mode, independent of graphics; also available in the settings (default meitou; --low-end: faithful)
          --ui-showcase              with --screenshot: capture HUD, inventory, stats, map, menus, a trade with the nearest trader and a conversation in either UI mode
          --ui-panel <name>          with --screenshot: open one HUD/panel for the picture (hud, hud-expanded, inventory, stats, overview, menu, title, ...)
          --settings-showcase        with --screenshot: capture the settings menu's Graphics page (every tab, a preset with changes, the preset list, Save as, Low quality, Faithful)
          --title-preview            with --screenshot: capture the staged Meitou title scene
          --no-population            no town residents or movement (an empty world)
          --new-game [start]         a new game as the NEW_GAME_STARTOFF start (default Wanderer): the player squad at its town, camera on it
          --world-setting <k>=<v>    with --new-game: set a world difficulty option by its key (ht, cod, gdm, ps, rs, bs, nnm, bl, ep); repeatable
          --list-starts              print the available starts and exit
          --data-check               print every game data and level file problem of the load order (missing mod, changed record type...) and exit: 0 none, 1 some
          --facts-only               with --wiki-export: drop all description text from the game data (names, ids, numbers, positions, conditions, relations only)
          --wiki-export <dir>        write the agent wiki's generated files (zones, towns, factions, squads, npcs, items, buildings, shops, overrides, characters, research, animals, spawns as JSON) from your game data, mods included, into <dir> and exit (docs/agent-playtest.md)
          --sandbox [n]              animation sandbox: no world, a flat 1000x1000 wireframe floor (lines every 10, bold every 100) with 1 character (n = 2: two facing each other 30 units apart; more: the rest idle in rings round them, up to 1000); Z/X/C walk/run/free, [ ] fixed speed, P patrol, G fight, Y follow; works with --screenshot --ticks
          --sandbox-character <name> the CHARACTER or ANIMAL_CHARACTER record the sandbox spawns (default: the first member of the default new-game start)
          --sandbox-mode <list>      the sandbox hero's start, comma-separated: walk, run or free, a fixed speed in u/s, patrol (the 400-unit patrol), fight (the G key, with --sandbox 2), e.g. run,patrol (with --move-to or --screenshot)
          --sandbox-animals          the sandbox adds one animal of every race the ANIMAL_CHARACTER records use (the first record of each), in the rings; the log lists them
          --sandbox-races            the sandbox adds one character of every person race (the first CHARACTER record listing only that race) in rings round the pair, whatever n is; the log lists them
          --pbr-masks                enable 4-channel PBR mask mode globally (R metal, G emissive, B wildcard, A AO)
          --graphics-studio [mode]   isolated Cornell Box GI and PBR graphics test studio: cornell (default), dynamic, stress (12 duplicated rooms),
                                     pbr (calibration spheres), or asset (with --studio-mesh, --studio-diffuse, --studio-normal, --studio-mask, --studio-compare)
          --terrain-sandbox [cliffs] [x,z]  the empty world round a flat spot (default the flattest found) whose ground is a field of 200-unit tiles, one per ground texture
                                     (cliffs: 100-unit tiles of every cliff texture on a 45-degree face),
                                     drawn with the whole ground relief (Tab sliders live); the tile under the camera is named at the top left
          --duel [x,z]               trailer scene: two helmeted Samurai duel at sunset in the desert dunes (or at x,z), on rails: every lap is the same fight, the clock, weather and clouds start again with it,
                                     and it restarts when a cinema flight is played or recorded (Backspace restarts it); the time of day is held (22:00, or --time) and the weather clear (or --weather)
          --battle <n> <unit> <m> <unit> [rows]  n NPCs of one CHARACTER or ANIMAL_CHARACTER record (name or id) fight m of another (at least 1 each), in two blocks facing each other
                                     (rows of 25, or each block in that many rows, the back row taking the rest; bigger races stand further apart);
                                     no towns, no aggro: a standing fighter without a target goes for the nearest standing enemy; Backspace starts the same fight again
          --battle-map <map>         where the battle is fought: plateau (default), mesa (the --duel spot in the dunes), fog (a plateau in the Fog Islands), sandbox (the flat floor) or x,z on the map (no building collision there)
          --battle-width <a>[,<b>]   fighters per row of the first side and of the second (one value: both), instead of the rows
          --battle-no-fear           nobody in the battle runs away: every fighter fights until it is down
          --move-to <x> <z>        with --new-game: select the squad and order it to walk (for screenshots; the picture is taken where the leader got to)
          --ticks <n>                with --screenshot: run n control ticks (and the same real time of the simulation, at speed 1) before the picture
          --quit-after <s>           close after s seconds and print the frame rate (smoke test)
          --scene <name>             with --screenshot (and --load): stage a scene and save a frame every --scene-every ticks (default 30), --scene-frames of them (default 8):
                                     fight (enemies of --scene-npc spawned beside the leader and attacked), turret (the nearest town turret, enemies spawned in its range),
                                     bed (the leader sleeps in the nearest bed), acid (acid rain forced on the characters), menu (the context menus of the nearest character,
                                     door, container and cage, one frame each); the log prints the leader's state each frame; --scene-town <name> moves the squad to that town first (turret)
          --no-precompile            compile methods on their first call only (by default a background thread compiles the game's methods ahead)
          --play-bench <dir>         with --load (or a new game): the game driven by a script (idle, camera orbit, zoom, pan, a long travel, time x2 and x5, talk, trade,
                                     a container, doors, a pick-up, path requests, a walk, a fight, loot, the panels, a horizon view, the overview), every frame measured
                                     (frame, update, world tick steps and systems, render stages, GPU stages, collections); writes frames.csv and summary.md there and
                                     quits; frame limit and vsync off (a later --vsync turns vsync on); MEITOU_BENCH_ONLY=a,b keeps those segments;
                                     works with --renderer metal too (GPU time per frame, no GPU stages); the saved settings are read, not written
          --play-sweep <file>        with --play-bench: instead of the script, the sweep file's tiers at its views, each settled then measured, and its
                                     switches flipped from the tier's value and back; writes sweep.csv and attribution.csv too
          --metal-gpu-budget <MB>    Metal: the memory guard's GPU allocation ceiling for this run (over MEITOU_METAL_GPU_BUDGET_MB, the launcher's setting;
                                     default a third of the Mac's memory, 5120 to 10240)
          --benchmark <tier> --benchmark-out <dir> [--benchmark-scenario <id>] [--load <save>]
                                     the launcher benchmark (tier potato, low, medium, high, ultra, extreme; bases (default) and stress-base need --load,
                                     shark-flyby, hub-spin, and hub-to-bad-teeth start a new game): its script at that tier from the
                                     default settings (meitou.user.json neither read nor written, no autosave), a 1920x1080 window, the Meitou look, frame limit
                                     and vsync off, on Vulkan or with --renderer metal (a window of 1920x1080 pixels, Retina or not, no upscaler); writes
                                     frames.csv, summary.md and result.json there. Exit 7: unknown scenario; 6: the save is not the scenario's; 5: the tier
                                     needs ray queries the GPU lacks (on Metal: before the M3)
          --benchmark-list <file>    the only arguments: writes the benchmark's version and scenarios as JSON and exits
          --benchmark-probe <file> [--renderer metal]
                                     the only arguments: writes the benchmark's hardware record (CPU, memory, GPU, driver, ray queries, OS) as JSON and exits;
                                     with --renderer metal the Mac's Metal GPU, else the Vulkan one
          --benchmark-baseline       the benchmarks' fixed graphics: a 1920x1080 window, the Medium tier, no GI, ground parallax or tessellation, no upscaler, SMAA;
                                     like --low-end, the saved graphics are neither applied nor overwritten
          --control-port <port>      agent TCP channel on 127.0.0.1 (debug): "<id> <console command>" lines, JSON replies; also MEITOU_CONTROL_PORT
          --exec "<cmd; cmd>"        console commands run once, in order, after the world has loaded and settled (state.screen world, a selected character, the simulation has ticked; same as wait-ready --world); also --setup.
                                     The first failing command is printed ("setup failed: ...") and skips the rest; the run then exits with code 3 (with --screenshot-after at once, no picture).
          --screenshot-after <s>     after the setup: wait s real seconds (the game keeps rendering), save one frame and quit; exit 0, 3 setup command failed (no picture), 4 picture not written
          --screenshot-out <png>     where --screenshot-after saves (default ./meitou-shot.png)
          --load <save folder>       start in a save, Meitou's or the original game's (%LOCALAPPDATA%\kenshi\save\<name>), loaded as the game menu's Load does; works with --screenshot
          --continue                 start in the newest save of Meitou's and the original game's save folders, as --load would
          --replay <file.mrep>       open a saved Meitou replay file directly in the standalone replay viewer
          --renderer <vulkan|metal>  the renderer for the whole frame: metal (macOS only, the default on Apple silicon) or vulkan (the default elsewhere)
          --yaw/--pitch/--distance   start view: heading, pitch above the horizon and boom (Kenshi: 30 degrees, boom 150; clamped to 10..2000)
          world options as meitou-viewer --world: --at, --zone, --town, --radius, --time, --screenshot, --size, --no-foliage, ...
        Keys: W/A/S/D or arrows move (or the pointer at a screen edge), Q/E rotate, Comma/Period tilt, wheel or Home/End zoom, PageUp/PageDown floor up/down (lens in the free camera), middle drag or Ctrl orbit, left click or drag selects, right click moves (shift queues), 1..9, 0 / ` select, [ / ] previous / next squad member, R stops,
          numpad 0..8 Block, Hold, Passive, Ranged, Sneak, Taunt, run speed, Medic (also H), Rescue (also J), L rest, K put down, I/C/M/T/Y windows, Tab next squad (all rebindable),
          ; free camera (R/F up/down), Space pause, F2/F3/F4 speed 1x/2x/5x, F8 or PrintScreen screenshot, Ctrl+/ Metal GPU capture (MTL_CAPTURE_ENABLED=1),
          F5 quicksave, F9 quickload (Meitou's own slot in the data folder's save), Shift+F9 fps counter, F10 debug menu (teleport, spawn, give and drop items, money, heal, edit characters, damage, bounties; the debug tools; Metal: F10 is the settings panel and Ctrl+F10 the debug menu), F11 statistics, F12 profiler (gpu, cpu, off), Shift+F12 level editor, Ctrl+F12 VRAM pie, Esc game menu (save, load, exit). Shift+F1 Meitou on / off, Shift+F2 skin scattering on / off, Alt+Enter full screen,
          F6 cinematic camera editor (game-shots.json), free camera only for numpad camera shortcuts, Home resets the free camera lens, F7 hide the interface,
          Backspace restarts the --duel lap or the --battle, PageUp/PageDown narrow/widen its lens, Home resets it.
        Settings (frame limit, vsync, full screen (--windowed for one run), tick rate (tickRate), simulation threads (simThreads), the settings sliders, key bindings) are kept in meitou.user.json.
        """;

    /// <summary>
    /// Takes the game's own options out of <paramref name="args"/> and returns the rest.
    /// </summary>
    public static (GameOptions, string[]) Split(string[] args)
    {
        var g = new GameOptions();
        var rest = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (ParseScreenOption(g, a, args, ref i) || ParseStartOption(g, a, args, ref i) || ParseRunOption(g, a, args, ref i)
                || ParseAgentOption(g, a, args, ref i) || ParseSandboxOption(g, a, args, ref i) || ParseBattleOption(g, a, args, ref i)
                || ParseSceneOption(g, a, args, ref i) || ParseNetworkOption(g, a, args, ref i))
                continue;

            switch (a)
            {
                case "--low-end":
                    g.LowEnd = true;
                    rest.Add(a);
                    break;
                case "--benchmark-baseline":
                    g.BenchmarkBaseline = true;
                    rest.Add(a);
                    break;
                default:
                    rest.Add(a);
                    break;
            }
        }
        if (g.LowEnd)
        {
            g.UiMode = Data.Ui.UiMode.Faithful;
            g.MeitouMainMenu = false;
        }
        g.ControlPort = AgentPort(g);
        CheckBenchmark(g);
        if (g.Sweep is not null && (g.PlayBench is null || g.Benchmark is not null))
            throw new ArgumentException("--play-sweep needs --play-bench <dir> and no --benchmark");
        if (g.WorldSettings.Count > 0)
        {
            if (!g.NewGame) throw new ArgumentException("--world-setting needs --new-game");
            Title.NewGameSettings.FromArguments(g.WorldSettings);
        }
        CheckNetwork(g);
        return (g, rest.ToArray());
    }

    /// <summary>
    /// <c>--benchmark</c>'s needs (an output folder, its scenario's save or none, no other bench), then what it fixes for the run whatever
    /// came after it: the play bench into its folder, frame limit, vsync and HDR off, the default fight NPC; a scenario without a save is a new
    /// game at the default start and seed. An unknown scenario is left to Program (exit 7).
    /// </summary>
    static void CheckBenchmark(GameOptions g)
    {
        if (g.Benchmark is null)
        {
            if (g.BenchmarkOut is not null) throw new ArgumentException("--benchmark-out needs --benchmark <tier>");
            return;
        }

        if (DevTools.Benchmark.BenchmarkSpec.Find(g.BenchmarkScenario) is not { } scenario) return;
        if (g.BenchmarkOut is null) throw new ArgumentException("--benchmark needs --benchmark-out <dir>");
        if (scenario.Save is not null && g.Load is null)
            throw new ArgumentException($"--benchmark-scenario {scenario.Id} needs --load <save folder> ({scenario.Save})");
        if (scenario.Save is null && (g.Load is not null || g.Continue || g.NewGame))
            throw new ArgumentException($"--benchmark-scenario {scenario.Id} makes its own new game: drop --load, --continue and --new-game");

        if (g.PlayBench is not null || g.BenchmarkBaseline)
            throw new ArgumentException("--benchmark runs its own play bench: drop --play-bench and --benchmark-baseline");

        (g.PlayBench, g.FpsLimit, g.VSync, g.Hdr) = (g.BenchmarkOut, 0, false, false);
        g.SceneNpc = DefaultSceneNpc;
        if (scenario.Save is null) (g.NewGame, g.NewGameName, g.Seed, g.SeedGiven) = (true, null, 0, true);
    }

    /// <summary>
    /// The public server list's options: <c>--public</c> and <c>--server-name</c> need <c>--listen</c>, <c>--public</c> the UDP transport (the list
    /// service asks the server on its UDP port) and both <c>--public-port</c> and <c>--public-host</c> need <c>--public</c>.
    /// </summary>
    static void CheckListing(GameOptions g)
    {
        bool lists = g.Public || g.ServerName is not null;
        if (lists && g.Listen is null) throw new ArgumentException("--public and --server-name need --listen <port>");
        if (g.Public && g.Transport is "tcp" or "steam") throw new ArgumentException("--public needs the UDP transport (--transport udp)");
        if (g.PublicHost is not null && !g.Public) throw new ArgumentException("--public-host needs --public");
        if (g.PublicHost is not null && ServerAddresses.DnsName(g.PublicHost) is null)
            throw new ArgumentException("--public-host needs a fully qualified DNS name without a port");

        if (g.PublicPort is not null && !g.Public) throw new ArgumentException("--public-port needs --public");
        if (g.PublicPort is <= 0 or >= 65536) throw new ArgumentException("--public-port must be 1-65535");
    }

    /// <summary>
    /// The server plugins folder to scan for this run, or null when not running <c>--server</c>, when running a benchmark, or when
    /// <see cref="PluginsDir"/> is <c>off</c>.
    /// </summary>
    internal string? EffectivePluginsDir()
    {
        if (!Server || Benchmark is not null) return null;
        if (string.Equals(PluginsDir, "off", StringComparison.OrdinalIgnoreCase)) return null;

        return string.IsNullOrWhiteSpace(PluginsDir)
            ? Content.ModList.DefaultPluginsDirectory
            : Path.GetFullPath(PluginsDir);
    }

    /// <summary>
    /// The network options: <c>--listen</c> needs <c>--server</c>, <c>--bots</c> needs <c>--connect</c>, and the options that tune either need it.
    /// </summary>
    static void CheckNetwork(GameOptions g)
    {
        // The transport and host flags can follow --max-players.
        int limit = g.StopWithHost || Steamworks.SteamTransports.Wanted(g) ? HubSettings.MostPlayers : HubSettings.MostDedicatedPlayers;
        g.MaxPlayers = Math.Clamp(g.MaxPlayers, 0, limit);

        if (g.Listen is not null && !g.Server) throw new ArgumentException("--listen needs --server");

        if (g.NavZoneBudget is not null && (!g.Server || g.StopWithHost))
            throw new ArgumentException("--nav-zone-budget requires a dedicated server");

        if (g.CombatData && (g.Listen is null || g.StopWithHost))
            throw new ArgumentException("--combat-data requires a dedicated server with --listen");

        if (g.ShareMods is not null && !g.Server) throw new ArgumentException("--share-mods needs --server");
        if (g.PluginsDir is not null && !g.Server) throw new ArgumentException("--plugins-dir needs --server");
        if (g.PluginsDir is not null && string.IsNullOrWhiteSpace(g.PluginsDir))
            throw new ArgumentException("--plugins-dir needs a directory path or 'off'");
        if (g.Listen is null && (g.SendRate is not null || g.PlayerMode is not null))
            throw new ArgumentException("--send-rate and --player-mode need --listen <port>");
        if (g.Slowshift is not null && (g.Listen is null || g.StopWithHost))
            throw new ArgumentException("--slowshift requires a dedicated server with --listen");
        if (g.AdaptiveSendRate is not null && (g.Listen is null || g.StopWithHost))
            throw new ArgumentException("--adaptive-send-rate requires a dedicated server with --listen");

        if (g.StopWithHost && g.Listen is null) throw new ArgumentException("--stop-with-host needs --listen <port>");
        if (g.MutualWar && g.Listen is null) throw new ArgumentException("--mutual-war needs --listen <port>");
        if (g.HideSpeedVoters && g.Listen is null) throw new ArgumentException("--hide-speed-voters needs --listen <port>");
        if (g.AdminPauseKey is not null && g.Listen is null) throw new ArgumentException("--admin-pause-key needs --listen <port>");
        if (g.PvpZone is not null && g.Listen is null) throw new ArgumentException("--pvp-zone needs --listen <port>");
        if ((g.MaxPlayers > 0 || g.JoinRate is not null || g.MaxQueue is not null || g.PauseWhenEmpty
            || g.ReleaseNormalSpeed is not null || g.ReleaseNormalSeconds is not null) && g.Listen is null)
        {
            throw new ArgumentException("--max-players, --join-rate, --max-queue, --pause-when-empty, --release-normal-speed and "
                + "--release-normal-seconds need --listen <port>");
        }

        CheckListing(g);
        CheckListeners(g);
        if (g.Bots > 0 && g.Connect is null) throw new ArgumentException("--bots needs --connect <host:port>");
        if (g.PlayerId is not null && g.Connect is null) throw new ArgumentException("--player-id needs --connect <host:port>");
        CheckTransport(g);
        if (g.NetImpairment is not null && (g.Connect is null || g.Bots > 0))
            throw new ArgumentException("--net-delay, --net-jitter and --net-loss need --connect <host:port> without --bots");
        if (g.Connect is not null && g.Bots == 0 && (g.Server || g.NewGame || g.Load is not null || g.Continue || g.Sandbox > 0 || g.Duel || g.Battle is not null))
            throw new ArgumentException("--connect plays on the server's world: drop --server, --new-game, --load, --continue, --sandbox, --duel and --battle");
    }

    /// <summary>
    /// RCON and web administration need <c>--listen</c>, a valid TCP port (1-65535) and a parseable bind IP address.
    /// </summary>
    static void CheckListeners(GameOptions g)
    {
        CheckListenBind(g);
        CheckListener(g, "rcon", g.RconPort, g.RconBind);
        CheckListener(g, "admin", g.AdminPort, g.AdminBind);

        if (g.AdminPort is not null && g.StopWithHost) throw new ArgumentException("--admin-port requires a dedicated server");
    }

    /// <summary>
    /// <c>--listen-bind</c> needs <c>--listen</c> over a socket (Steam's links have no address) and an IP address; over UDP an IPv4 one, or
    /// <c>::</c> for every address (the UDP library binds IPv4 only when bound).
    /// </summary>
    static void CheckListenBind(GameOptions g)
    {
        if (g.ListenBind is not { } text) return;

        if (g.Listen is null) throw new ArgumentException("--listen-bind needs --listen <port>");
        if (Steamworks.SteamTransports.Wanted(g)) throw new ArgumentException("--listen-bind binds a udp or tcp listener: drop --transport steam");

        var bind = Transports.SpecificBind(BindAddress("--listen-bind", text));
        if (bind is { AddressFamily: System.Net.Sockets.AddressFamily.InterNetworkV6 } && g.EffectiveTransport == TransportKind.Udp)
            throw new ArgumentException($"--listen-bind over udp takes an IPv4 address: {text}");
    }

    /// <summary>
    /// The address a <paramref name="option"/> bind value names; an <see cref="ArgumentException"/> unless it is a full IPv4 address (four numbers)
    /// or an IPv6 one, so a port typed in its place ("27015", which IPAddress would read as 0.0.105.143) is refused.
    /// </summary>
    static System.Net.IPAddress BindAddress(string option, string text)
    {
        bool full = text.Contains(':') || text.Count(c => c == '.') == 3;
        if (full && System.Net.IPAddress.TryParse(text, out var address)) return address;

        throw new ArgumentException($"{option} must be an IP address: {text}");
    }

    /// <summary>
    /// Both operator listeners require a running hub and a valid TCP endpoint.
    /// </summary>
    static void CheckListener(GameOptions g, string name, int? port, string? bind)
    {
        if (port is null && bind is null) return;
        if (port is null) throw new ArgumentException($"--{name}-bind needs --{name}-port <port>");
        if (g.Listen is null) throw new ArgumentException($"--{name}-port needs --listen <port>");
        if (port is < 1 or > 65535) throw new ArgumentException($"--{name}-port must be 1 to 65535");
        if (bind is not null) BindAddress($"--{name}-bind", bind);
    }

    /// <summary>
    /// The transports <c>--transport</c> names; <c>udp</c> is the default.
    /// </summary>
    static readonly string[] TransportNames = ["udp", "tcp", Steamworks.SteamTransports.Name];

    /// <summary>
    /// <c>--transport</c>: a known name, with <c>--listen</c> or <c>--connect</c> to use it on, not contradicting the scheme of a <c>--connect</c> address, and not
    /// <c>steam</c> with the bots (which connect over a socket).
    /// </summary>
    static void CheckTransport(GameOptions g)
    {
        if (g.Transport is null) return;

        if (!TransportNames.Contains(g.Transport)) throw new ArgumentException($"--transport must be {string.Join(" or ", TransportNames)}");
        if (g.Listen is null && g.Connect is null) throw new ArgumentException("--transport needs --listen <port> or --connect <address>");
        if (g.Transport == Steamworks.SteamTransports.Name && g.Bots > 0) throw new ArgumentException("--bots connect over udp or tcp: drop --transport steam");
        if (g.Connect is { } address && TransportConflicts(g.Transport, address)) throw new ArgumentException($"--transport {g.Transport} contradicts the scheme of --connect {address}");
    }

    /// <summary>
    /// <c>+connect &lt;target&gt;</c>, <c>+connect_lobby &lt;id&gt;</c> and a <c>meitou://join/</c> argument (the forms Steam's Join Game, the launcher and the
    /// invite links start the game with): the join is kept, and <see cref="Connect"/> is set to what it names (an address, or the lobby until it is
    /// resolved). False when <paramref name="a"/> is none of them; an <see cref="ArgumentException"/> for a malformed or doubled one.
    /// </summary>
    static bool ParseJoinOption(GameOptions g, string a, string[] args, ref int index)
    {
        bool link = JoinParser.IsLink(a);
        if (!link && a is not (JoinParser.ConnectSwitch or JoinParser.ConnectLobbySwitch)) return false;

        int count = link ? 1 : 2;
        var target = JoinParser.FromCommandLine(args.Skip(index).Take(count).ToArray(), out _, out string? problem);
        if (target is not { } join) throw new ArgumentException(problem ?? $"{a} needs a value");
        if (g.Join is not null || g.Connect is not null) throw new ArgumentException("give one join: +connect, +connect_lobby, a meitou:// link or --connect");

        g.Join = join;
        g.Connect = join.IsLobby ? join.ConnectValue : join.HostAndPort;
        index += count - 1;
        return true;
    }

    /// <summary>
    /// The replication options (<c>--listen</c>, <c>--send-rate</c>, <c>--player-mode</c>, <c>--connect</c>, <c>--bots</c>, <c>--bot-order</c>); false
    /// when <paramref name="a"/> is none of them.
    /// </summary>
    static bool ParseNetworkOption(GameOptions g, string a, string[] args, ref int index)
    {
        int i = index;
        string Next() => NextValue(args, ref i, a);
        switch (a)
        {
            case "--freeze-offline":
                g.FreezeOffline = true;
                break;
            case "--local-raid-spawns":
                // The original bare flag also overrides an explicit off in the server file.
                g.LocalRaidSpawns = !HasOptionalValue(args, i) || ParseOnOff(Next(), a);
                break;
            case "--clan-progression":
                g.Progression = g.Progression with { Enabled = ParseOnOff(Next(), a) };
                break;
            case "--hub-restoration":
                g.Progression = g.Progression with { Hub = ParseOnOff(Next(), a) };
                break;
            case "--admin-hub-tier":
                g.Progression = g.Progression with { AdminHubTier = ParseOnOff(Next(), a) };
                break;
            case "--chat-titles":
                g.Progression = g.Progression with { Titles = ParseOnOff(Next(), a) };
                break;
            case "--hub-costs":
                g.Progression = g.Progression with { Costs = Simulation.Progression.ProgressionRules.Parse(Next()) };
                break;
            case "--raid-scaling":
                g.RaidScaling = ParseRaidScaling(Next());
                break;
            case "--adaptive-patrol-spawns":
                g.AdaptivePatrolSpawns = ParseOnOff(Next(), a);
                break;
            case "--local-patrols":
                g.LocalPatrols = ParseOnOff(Next(), a);
                break;
            case "--raid-budget":
                if (!int.TryParse(Next(), out int budget) || budget < 0)
                    throw new ArgumentException("--raid-budget must be a nonnegative integer");

                g.RaidBudget = budget;
                break;
            case "--no-offline-raids":
                g.NoOfflineRaids = !HasOptionalValue(args, i) || ParseOnOff(Next(), a);
                break;
            case "--no-offline-break-ins":
                g.NoOfflineBreakIns = !HasOptionalValue(args, i) || ParseOnOff(Next(), a);
                break;
            case "--no-offline-war":
                g.NoOfflineWar = true;
                break;
            case "--offline-cages-open":
                g.OfflineCagesOpen = true;
                break;
            case "--force-camera-leash":
                g.ForceCameraLeash = true;
                break;
            case "--no-camera-leash":
                g.ForceCameraLeash = false;
                break;
            case "--free-building-moves":
                g.FreeBuildingMoves = true;
                break;
            case "--local-hidden-slots":
                g.LocalHiddenSlots = true;
                g.SharedHiddenSlots = false;
                break;
            case "--shared-hidden-slots":
                g.LocalHiddenSlots = false;
                g.SharedHiddenSlots = true;
                break;
            case "--dye-all-gear":
                g.DyeAllGear = ParseGearDyeMode(Next());
                break;
            case "--no-player-shops":
                g.NoPlayerShops = true;
                break;
            case "--hide-speed-voters":
                g.HideSpeedVoters = true;
                break;
            case "--no-feedback-saves":
                g.NoFeedbackSaves = true;
                break;
            case "--player-quicksaves":
                g.PlayerQuicksaves = true;
                break;
            case "--player-chat-channels":
                g.PlayerChatChannels = true;
                break;
            case "--global-chat-opt-out":
                g.GlobalChatOptOut = true;
                break;
            case "--mutual-war":
                g.MutualWar = true;
                break;
            case "--learn-in-place":
                g.LearnInPlace = true;
                break;
            case "--vendor-respawn":
                g.VendorRespawnHours = HasOptionalValue(args, i)
                    ? ParseRespawnHours(Next(), a)
                    : (float)Simulation.Population.ShopVendorRespawn.GoneHours;
                break;
            case "--daily-restock":
                g.DailyRestock = true;
                break;
            case "--daily-npc-wages":
                g.DailyNpcWages = true;
                break;
            case "--npc-shopping-allowance":
                g.NpcShoppingAllowance = int.Parse(Next(), CultureInfo.InvariantCulture);
                if (g.NpcShoppingAllowance >= 0) break;

                throw new ArgumentException("--npc-shopping-allowance must be nonnegative");
            case "--npc-consume-purchases":
                g.NpcConsumePurchases = true;
                break;
            case "--npc-price-ceiling":
                g.NpcPriceCeiling = int.Parse(Next(), CultureInfo.InvariantCulture);
                if (g.NpcPriceCeiling is >= 0 and <= Simulation.ServerScaling.MaxNpcPriceCeilingPercent) break;

                throw new ArgumentException("--npc-price-ceiling must be from 0 to 10000");
            case "--market-order-expiry":
                g.MarketOrderExpiry = ParseReclaimDays(Next(), a);
                break;
            case "--hide-unfunded-buy-orders":
                g.HideUnfundedBuyOrders = true;
                break;
            case "--suspend-abandoned-shops":
                g.SuspendAbandonedShops = true;
                break;
            case "--outpost-upkeep":
                g.OutpostUpkeep = ParseOutpostUpkeep(Next());
                break;
            case "--town-property-upkeep":
                g.TownPropertyUpkeep = ParseTaxPercent(Next(), a);
                break;
            case "--offline-upkeep":
                g.OfflineUpkeep = true;
                break;
            case "--no-offline-rent":
                g.NoOfflineRent = true;
                break;
            case "--rent-grace-hours":
                g.RentGraceHours = ParseRespawnHours(Next(), a);
                break;
            case "--real-day-billing":
                g.RealDayBilling = true;
                break;
            case "--town-house-buyback":
                g.TownHouseBuyback = ParseTaxPercent(Next(), a);
                break;
            case "--per-player-vendor-cats":
                g.PerPlayerVendorCats = true;
                break;
            case "--vendor-stock-mult":
                g.VendorStockMult = ParseVendorStockMult(Next());
                break;
            case "--boss-attack-slots":
                g.BossAttackSlots = int.Parse(Next(), CultureInfo.InvariantCulture);
                if (g.BossAttackSlots is >= 0 and <= Simulation.Combat.CombatSystem.MaxAttackSlots) break;

                throw new ArgumentException("--boss-attack-slots must be from 0 to 5");
            case "--boss-respawn":
                g.BossRespawn = ParseBossRespawn(Next());
                break;
            case "--vendor-leash":
                g.VendorLeash = float.Parse(Next(), CultureInfo.InvariantCulture);
                if (g.VendorLeash is >= 0 and <= Simulation.ServerScaling.MaxVendorLeash) break;

                throw new ArgumentException("--vendor-leash must be from 0 to 500");

            case "--boss-leash":
                g.BossLeash = float.Parse(Next(), CultureInfo.InvariantCulture);
                if (g.BossLeash is >= 0 and <= Simulation.ServerScaling.MaxBossLeash) break;

                throw new ArgumentException("--boss-leash must be from 0 to 500");
            case "--boss-guards":
                g.BossGuards = ParseBossGuards(Next());
                break;
            case "--boss-guard-respawn":
                g.BossGuardRespawn = ParseRespawnHours(Next(), a);
                break;
            case "--relocate-nests":
                g.RelocateNests = true;
                break;
            case "--nest-respawn":
                g.NestRespawn = ParseRespawnHours(Next(), a);
                break;
            case "--loot-respawn":
                g.LootRespawn = ParseRespawnHours(Next(), a);
                break;
            case "--guard-lab-loot":
                g.GuardLabLoot = true;
                break;
            case "--unique-respawn":
                g.UniqueRespawn = ParseRespawnHours(Next(), a);
                break;
            case "--bar-recruit-respawn":
                g.BarRecruitRespawn = ParseRespawnHours(Next(), a);
                break;
            case "--bar-recruit-despawn":
                g.BarRecruitDespawn = ParseRespawnHours(Next(), a);
                break;
            case "--npc-redress":
                g.NpcRedress = ParseRespawnHours(Next(), a);
                break;
            case "--boss-regear":
                g.BossRegear = ParseRespawnHours(Next(), a);
                break;
            case "--town-guard-respawn":
                g.TownGuardRespawn = ParseRespawnHours(Next(), a);
                break;
            case "--police-respawn":
                g.PoliceRespawn = ParseRespawnHours(Next(), a);
                break;
            case "--civilian-respawn":
                g.CivilianRespawn = ParseRespawnHours(Next(), a);
                break;
            case "--npc-prosthetics":
                g.NpcProsthetics = ParseRespawnHours(Next(), a);
                break;
            case "--npc-return-home":
                g.NpcReturnHome = ParseRespawnHours(Next(), a);
                break;
            case "--prisoner-decay":
                g.PrisonerDecay = ParseRespawnHours(Next(), a);
                break;
            case "--free-orphaned-slaves":
                g.FreeOrphanedSlaves = ParseOnOff(Next(), a);
                break;
            case "--npc-gate-repair":
                g.NpcGateRepair = ParseRespawnHours(Next(), a);
                break;
            case "--npc-door-repair":
                g.NpcDoorRepair = ParseOnOff(Next(), a);
                break;
            case "--npc-building-repair":
                g.NpcBuildingRepair = ParseRespawnHours(Next(), a);
                break;
            case "--npc-turret-repair":
                g.NpcTurretRepair = ParseRespawnHours(Next(), a);
                break;
            case "--abandoned-house-reclaim":
                g.AbandonedHouseReclaim = ParseReclaimDays(Next(), a);
                break;
            case "--abandoned-building-dismantle":
                g.AbandonedBuildingDismantle = ParseReclaimDays(Next(), a);
                break;
            case "--remove-empty-outposts":
                g.RemoveEmptyOutposts = ParseOnOff(Next(), a);
                break;
            case "--reclaim-notice":
                g.ReclaimNotice = ParseRespawnHours(Next(), a);
                break;
            case "--blueprint-recovery":
                g.BlueprintRecovery = ParseBlueprintRecovery(Next());
                break;
            case "--spawn-towns":
                g.SpawnTowns = Next();
                break;
            case "--start-stats":
                g.StartStats = ParseStartStats(Next());
                break;
            case "--no-landlords":
                g.NoLandlords = true;
                break;
            case "--no-road-building":
                g.NoRoadBuilding = true;
                break;
            case "--no-meitou-chat-highlight":
                g.NoMeitouChatHighlight = true;
                break;
            case "--max-houses-per-town":
                g.MaxHousesPerTown = ParseHouseCap(Next());
                break;
            case "--characters-per-player":
                g.CharactersPerPlayer = ParseCharacterCap("--characters-per-player", Next());
                break;
            case "--coop-faction-size":
                g.CoopFactionSize = ParseCharacterCap("--coop-faction-size", Next());
                break;
            case "--coop-squad-size":
                g.CoopSquadSize = ParseCharacterCap("--coop-squad-size", Next());
                break;
            case "--coop-max-squads":
                g.CoopMaxSquads = ParseCharacterCap("--coop-max-squads", Next());
                break;
            case "--max-coalition-factions":
                g.MaxCoalitionFactions = Math.Clamp(int.Parse(Next(), CultureInfo.InvariantCulture), 0, 128);
                break;
            case "--boss-loot-claim-seconds":
                g.BossLootClaimSeconds = Math.Clamp(float.Parse(Next(), CultureInfo.InvariantCulture), 0f, 3600f);
                break;
            case "--logout-near-enemies":
                g.LogoutNearEnemySeconds = ParseLogoutNearEnemies(Next());
                break;
            case "--max-ko-minutes":
                g.MaxKoMinutes = ParseMaxKoMinutes(Next());
                break;
            case "--allow-non-latin-names":
                g.AllowNonLatinNames = true;
                break;
            case "--no-sparring":
                g.NoSparring = true;
                break;
            case "--sparring-xp":
                g.SparringXp = ParseSparringXp(Next());
                break;
            case "--war-open-reinforcements":
                g.WarOpenReinforcements = true;
                break;
            case "--chat-local-radius":
                g.ChatLocalRadius = ParseChatLocalRadius(Next());
                break;
            case "--chat-translation":
                g.ChatTranslation = ParseChatTranslation(Next());
                break;
            case "--chat-translation-url":
                g.ChatTranslationUrl = ParseChatTranslationUrl(Next());
                break;
            case "--chat-translation-region":
                g.ChatTranslationRegion = Next().Trim();
                break;
            case "--chat-translation-daily-chars":
                g.ChatTranslationDailyChars = ParseChatTranslationDailyChars(Next());
                break;
            case "--chat-translation-channels":
                g.ChatTranslationChannels = ParseChatTranslationChannels(Next());
                break;
            case "--no-voice":
                g.NoVoice = true;
                break;
            case "--voice-radius":
                g.VoiceRadius = ParseVoiceRadius(Next());
                break;
            case "--no-takeovers":
                g.NoTakeovers = true;
                break;
            case "--npc-relations-change":
                g.NpcRelationsChange = true;
                break;
            case "--npc-ally-town-fights":
                g.NpcAllyTownFights = true;
                break;
            case "--no-boss-assassination":
                g.NoBossAssassination = true;
                break;
            case "--pvp-zone":
                g.PvpZone = Next();
                break;
            case "--interaction-time":
                g.InteractionTime = ParseInteractionTime(Next());
                break;
            case "--ticket-webhook":
                g.TicketWebhook = DiscordAlerts.Destination(Next(), false);
                break;
            case "--moderation-webhook":
                g.ModerationWebhook = DiscordAlerts.Destination(Next(), true);
                break;
            case "--motd":
                g.Motd = Next();
                break;
            case "--discord-url":
                g.DiscordUrl = Simulation.Replication.Protocol.MotdLinks.ParseDiscord(Next());
                break;
            case "--kofi-url":
                g.KofiUrl = Simulation.Replication.Protocol.MotdLinks.ParseKofi(Next());
                break;
            default:
                return ParseConnectionOption(g, a, args, ref index);
        }

        index = i;
        return true;
    }

    /// <summary>
    /// Listener, admission, transport and client options, including the join links accepted in place of a flag.
    /// </summary>
    static bool ParseConnectionOption(GameOptions g, string a, string[] args, ref int index)
    {
        int i = index;
        string Next() => NextValue(args, ref i, a);

        switch (a)
        {
            case "--listen":
                g.Listen = int.Parse(Next(), CultureInfo.InvariantCulture);
                break;
            case "--listen-bind":
                g.ListenBind = Next();
                break;
            case "--adaptive-send-rate":
                g.AdaptiveSendRate = ParseOnOff(Next(), "--adaptive-send-rate");
                break;
            case "--send-rate":
                g.SendRate = Math.Max(1, int.Parse(Next(), CultureInfo.InvariantCulture));
                break;
            case "--player-mode":
                g.PlayerMode = ParsePlayerMode(Next());
                break;
            case "--stop-with-host":
                g.StopWithHost = true;
                break;
            case "--max-players":
                g.MaxPlayers = int.Parse(Next(), CultureInfo.InvariantCulture);
                break;
            case "--join-rate":
                g.JoinRate = ParseJoinRate(Next());
                break;
            case "--max-queue":
                g.MaxQueue = Math.Clamp(int.Parse(Next(), CultureInfo.InvariantCulture), 0, Simulation.Replication.Hub.HubSettings.MostQueue);
                break;
            case "--public":
                g.Public = true;
                break;
            case "--server-name":
                g.ServerName = Next();
                break;
            case "--public-host":
                g.PublicHost = Next();
                break;
            case "--public-port":
                g.PublicPort = int.Parse(Next(), CultureInfo.InvariantCulture);
                break;
            case "--pause-when-empty":
                g.PauseWhenEmpty = true;
                break;
            case "--admin-pause-key":
                g.AdminPauseKey = ParseOnOff(Next(), "--admin-pause-key");
                break;
            case "--slowshift":
                g.Slowshift = Next() switch
                {
                    "on" => SlowshiftMode.Auto,
                    "off" => SlowshiftMode.Off,
                    "always" => SlowshiftMode.Always,
                    _ => throw new ArgumentException("--slowshift must be on, off or always"),
                };
                break;
            case "--release-normal-speed":
                g.ReleaseNormalSpeed = ParseOnOff(Next(), "--release-normal-speed");
                break;
            case "--release-normal-seconds":
                g.ReleaseNormalSeconds = ParseReleaseNormalSeconds(Next());
                break;
            case "--combat-data":
                g.CombatData = true;
                break;
            case "--admin-port":
                g.AdminPort = int.Parse(Next(), CultureInfo.InvariantCulture);
                break;
            case "--admin-bind":
                g.AdminBind = Next();
                break;
            case "--rcon-port":
                g.RconPort = int.Parse(Next(), CultureInfo.InvariantCulture);
                break;
            case "--rcon-bind":
                g.RconBind = Next();
                break;
            case "--title-notice":
                g.TitleNotice = Next();
                break;
            case "--connect":
                if (g.Join is not null) throw new ArgumentException("give one join: +connect, +connect_lobby, a meitou:// link or --connect");
                g.Connect = Next();
                break;
            case "--transport":
                g.Transport = Next();
                break;
            case "--no-steam-online":
                g.NoSteamOnline = true;
                break;
            case "--player-id":
                g.PlayerId = Next();
                break;
            case "--net-delay":
                g.NetImpairment = (g.NetImpairment ?? new(0)) with { RoundTripMs = Math.Max(0, double.Parse(Next(), CultureInfo.InvariantCulture)) };
                break;
            case "--net-jitter":
                g.NetImpairment = (g.NetImpairment ?? new(0)) with { JitterMs = Math.Max(0, double.Parse(Next(), CultureInfo.InvariantCulture)) };
                break;
            case "--net-loss":
                g.NetImpairment = (g.NetImpairment ?? new(0)) with { LossPercent = Math.Clamp(double.Parse(Next(), CultureInfo.InvariantCulture), 0, 90) };
                break;
            case "--bots":
                g.Bots = Math.Max(0, int.Parse(Next(), CultureInfo.InvariantCulture));
                break;
            case "--bot-order":
                g.BotOrderSeconds = Math.Max(0.5, double.Parse(Next(), CultureInfo.InvariantCulture));
                break;
            default:
                if (!ParseJoinOption(g, a, args, ref i)) return false;
                break;
        }

        index = i;
        return true;
    }

    /// <summary>
    /// Whether the <c>--connect</c> <paramref name="address"/> has a scheme other than the socket transport <paramref name="transport"/> (<c>udp</c> or
    /// <c>tcp</c>; <c>steam</c> has none to contradict).
    /// </summary>
    static bool TransportConflicts(string transport, string address) =>
        TransportAddress.TryParseKind(transport, out var kind) && TransportAddress.NamesOther(address, kind);

    /// <summary>
    /// The multiplier of <c>--vendor-stock-mult</c> <paramref name="value"/>, within <see cref="Simulation.ServerScaling.MinVendorStockMult"/> to
    /// <see cref="Simulation.ServerScaling.MaxVendorStockMult"/>.
    /// </summary>
    static float ParseVendorStockMult(string value)
    {
        float mult = float.Parse(value, CultureInfo.InvariantCulture);
        if (mult is >= Simulation.ServerScaling.MinVendorStockMult and <= Simulation.ServerScaling.MaxVendorStockMult) return mult;

        throw new ArgumentException("--vendor-stock-mult must be from 0.1 to 10");
    }

    /// <summary>
    /// The multiplier of <c>--sparring-xp</c> <paramref name="value"/>, within <see cref="Simulation.ServerScaling.MinSparringXp"/> to
    /// <see cref="Simulation.ServerScaling.MaxSparringXp"/>.
    /// </summary>
    static float ParseSparringXp(string value)
    {
        float mult = float.Parse(value, CultureInfo.InvariantCulture);
        if (mult is >= Simulation.ServerScaling.MinSparringXp and <= Simulation.ServerScaling.MaxSparringXp) return mult;

        throw new ArgumentException("--sparring-xp must be from 0 to 10");
    }

    /// <summary>
    /// The unpaused seconds of <c>--release-normal-seconds</c> <paramref name="value"/>, from
    /// <see cref="ServerClockPolicy.MinNormalSpeedTimeoutSeconds"/> to <see cref="ServerClockPolicy.MaxNormalSpeedTimeoutSeconds"/>.
    /// </summary>
    static double ParseReleaseNormalSeconds(string value)
    {
        double seconds = double.Parse(value, CultureInfo.InvariantCulture);
        if (seconds is >= ServerClockPolicy.MinNormalSpeedTimeoutSeconds and <= ServerClockPolicy.MaxNormalSpeedTimeoutSeconds)
            return seconds;

        throw new ArgumentException("--release-normal-seconds must be from 1 to 3600");
    }

    /// <summary>
    /// The seconds of <c>--logout-near-enemies</c> <paramref name="value"/>, 0 to <see cref="Simulation.ServerScaling.MaxLogoutNearEnemySeconds"/>.
    /// </summary>
    static float ParseLogoutNearEnemies(string value)
    {
        float seconds = float.Parse(value, CultureInfo.InvariantCulture);
        if (seconds is >= 0 and <= Simulation.ServerScaling.MaxLogoutNearEnemySeconds) return seconds;

        throw new ArgumentException("--logout-near-enemies must be from 0 to 3600");
    }

    /// <summary>
    /// The minutes of <c>--max-ko-minutes</c> <paramref name="value"/>, 0 to <see cref="Simulation.ServerScaling.MaxKoMinutesLimit"/>.
    /// </summary>
    static float ParseMaxKoMinutes(string value)
    {
        float minutes = float.Parse(value, CultureInfo.InvariantCulture);
        if (minutes is >= 0 and <= Simulation.ServerScaling.MaxKoMinutesLimit) return minutes;

        throw new ArgumentException("--max-ko-minutes must be from 0 to 1440");
    }

    /// <summary>
    /// The multiple of <c>--interaction-time</c> <paramref name="value"/>, within <see cref="Simulation.ServerScaling.MinInteractionTime"/> to
    /// <see cref="Simulation.ServerScaling.MaxInteractionTime"/>.
    /// </summary>
    static float ParseInteractionTime(string value)
    {
        float time = float.Parse(value, CultureInfo.InvariantCulture);
        if (time is >= Simulation.ServerScaling.MinInteractionTime and <= Simulation.ServerScaling.MaxInteractionTime) return time;

        throw new ArgumentException("--interaction-time must be from 0.01 to 100");
    }

    /// <summary>
    /// The game hours of <c>--boss-respawn</c> <paramref name="value"/>, from 0 (never) to
    /// <see cref="Simulation.ServerScaling.MaxBossRespawnHours"/>.
    /// </summary>
    static float ParseBossRespawn(string value)
    {
        float hours = float.Parse(value, CultureInfo.InvariantCulture);
        if (hours is >= 0 and <= Simulation.ServerScaling.MaxBossRespawnHours) return hours;

        throw new ArgumentException("--boss-respawn must be from 0 to 2400");
    }

    /// <summary>
    /// The factor of <c>--boss-guards</c> <paramref name="value"/>, from 1 (as in the game) to
    /// <see cref="Simulation.ServerScaling.MaxBossGuardFactor"/>.
    /// </summary>
    static float ParseBossGuards(string value)
    {
        float factor = float.Parse(value, CultureInfo.InvariantCulture);
        if (factor is >= 1 and <= Simulation.ServerScaling.MaxBossGuardFactor) return factor;

        throw new ArgumentException("--boss-guards must be from 1 to 10");
    }

    /// <summary>
    /// The game hours of the respawn <paramref name="option"/>'s <paramref name="value"/>, from 0 (never) to
    /// <see cref="Simulation.ServerScaling.MaxRespawnHours"/>.
    /// </summary>
    static float ParseRespawnHours(string value, string option)
    {
        float hours = float.Parse(value, CultureInfo.InvariantCulture);
        if (hours is >= 0 and <= Simulation.ServerScaling.MaxRespawnHours) return hours;

        throw new ArgumentException(option + " must be from 0 to 2400");
    }

    /// <summary>
    /// The real days of <paramref name="option"/>'s <paramref name="value"/>, from 0 (never) to
    /// <see cref="Simulation.ServerScaling.MaxAbandonedHouseReclaimDays"/>.
    /// </summary>
    static float ParseReclaimDays(string value, string option)
    {
        float days = float.Parse(value, CultureInfo.InvariantCulture);
        if (days is >= 0 and <= Simulation.ServerScaling.MaxAbandonedHouseReclaimDays) return days;

        throw new ArgumentException(option + " must be from 0 to 3650");
    }

    /// <summary>
    /// The prices of <c>--outpost-upkeep</c>'s <paramref name="value"/>; throws for one that is none.
    /// </summary>
    static Simulation.OutpostPrices ParseOutpostUpkeep(string value) => ReadOutpostUpkeep(value)
        ?? throw new ArgumentException("--outpost-upkeep expects four non-negative whole numbers separated by commas, or 0");

    /// <summary>
    /// Four whole-cat prices in ascending tier order, or a single zero to disable all tiers; null for any other text.
    /// </summary>
    internal static Simulation.OutpostPrices? ReadOutpostUpkeep(string value)
    {
        if (value == "0") return new(0, 0, 0, 0);

        string[] fields = value.Split(',', StringSplitOptions.TrimEntries);
        Span<int> prices = stackalloc int[4];
        if (fields.Length != prices.Length) return null;

        for (int i = 0; i < fields.Length; i++)
            if (!int.TryParse(fields[i], NumberStyles.None, CultureInfo.InvariantCulture, out prices[i])) return null;

        return new(prices[0], prices[1], prices[2], prices[3]);
    }

    /// <summary>
    /// A percentage rate for <paramref name="option"/>'s <paramref name="value"/>, from 0 (disabled) to
    /// <see cref="Simulation.ServerScaling.MaxTaxPercent"/>.
    /// </summary>
    static float ParseTaxPercent(string value, string option)
    {
        float percent = float.Parse(value, CultureInfo.InvariantCulture);
        if (float.IsFinite(percent) && percent is >= 0 and <= Simulation.ServerScaling.MaxTaxPercent) return percent;

        throw new ArgumentException(option + " must be from 0 to 100");
    }

    /// <summary>
    /// The house cap of <c>--max-houses-per-town</c> <paramref name="value"/>: from 0 (none) to <see cref="Simulation.ServerScaling.MaxHouseCap"/>.
    /// </summary>
    static int ParseHouseCap(string value)
    {
        int cap = int.Parse(value, CultureInfo.InvariantCulture);
        if (cap is >= 0 and <= Simulation.ServerScaling.MaxHouseCap) return cap;

        throw new ArgumentException("--max-houses-per-town must be from 0 to 1000");
    }

    /// <summary>
    /// A server character or squad cap (<paramref name="option"/>): from <see cref="Simulation.ServerScaling.MinCharacterCap"/> to
    /// <see cref="Simulation.ServerScaling.MaxCharacterCap"/>.
    /// </summary>
    static int ParseCharacterCap(string option, string value)
    {
        int cap = int.Parse(value, CultureInfo.InvariantCulture);
        if (cap is >= Simulation.ServerScaling.MinCharacterCap and <= Simulation.ServerScaling.MaxCharacterCap) return cap;

        throw new ArgumentException($"{option} must be from {Simulation.ServerScaling.MinCharacterCap} to {Simulation.ServerScaling.MaxCharacterCap}");
    }

    /// <summary>
    /// <c>--chat-translation</c>: off, libretranslate, google or azure.
    /// </summary>
    internal static Meitou.Translation.TranslatorKind ParseChatTranslation(string value)
    {
        var kind = Meitou.Translation.TranslatorSettings.KindOf(value.Trim());
        if (kind != Meitou.Translation.TranslatorKind.Off || value.Trim().Equals("off", StringComparison.OrdinalIgnoreCase)) return kind;

        throw new ArgumentException("--chat-translation must be off, libretranslate, google or azure");
    }

    /// <summary>
    /// <c>--chat-translation-url</c>: an http or https address, or empty for the service's default.
    /// </summary>
    internal static string ParseChatTranslationUrl(string value)
    {
        string url = value.Trim();
        if (url.Length == 0) return url;
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") return url;

        throw new ArgumentException("--chat-translation-url must be an http or https address");
    }

    /// <summary>
    /// <c>--chat-translation-daily-chars</c>: 0 (no limit) up to 100 million.
    /// </summary>
    internal static long ParseChatTranslationDailyChars(string value)
    {
        long chars = long.Parse(value, CultureInfo.InvariantCulture);
        if (chars is >= 0 and <= 100_000_000) return chars;

        throw new ArgumentException("--chat-translation-daily-chars must be from 0 to 100000000");
    }

    /// <summary>
    /// <c>--chat-translation-channels</c>: comma-separated channel names (global, local, faction, coalition, custom).
    /// </summary>
    internal static IReadOnlySet<Simulation.Replication.Protocol.ChatChannel> ParseChatTranslationChannels(string value)
    {
        var channels = new HashSet<Simulation.Replication.Protocol.ChatChannel>();
        foreach (string name in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Enum.TryParse(name, ignoreCase: true, out Simulation.Replication.Protocol.ChatChannel channel) || !Enum.IsDefined(channel)
                || int.TryParse(name, out _))
                throw new ArgumentException($"--chat-translation-channels: unknown channel {name}");
            channels.Add(channel);
        }
        return channels;
    }

    /// <summary>
    /// The radius of <c>--chat-local-radius</c> <paramref name="value"/>: from 1 to
    /// <see cref="Simulation.Replication.Hub.HubSettings.MostChatLocalRadius"/>.
    /// </summary>
    static float ParseChatLocalRadius(string value)
    {
        float radius = float.Parse(value, CultureInfo.InvariantCulture);
        if (radius is >= 1 and <= Simulation.Replication.Hub.HubSettings.MostChatLocalRadius) return radius;

        throw new ArgumentException("--chat-local-radius must be from 1 to 100000");
    }

    /// <summary>
    /// The radius of <c>--voice-radius</c> <paramref name="value"/>: from <see cref="Simulation.ServerScaling.MinVoiceRadius"/> to
    /// <see cref="Simulation.ServerScaling.MaxVoiceRadius"/>.
    /// </summary>
    static float ParseVoiceRadius(string value)
    {
        float radius = float.Parse(value, CultureInfo.InvariantCulture);
        if (radius is >= Simulation.ServerScaling.MinVoiceRadius and <= Simulation.ServerScaling.MaxVoiceRadius) return radius;

        throw new ArgumentException("--voice-radius must be from 1 to 100000");
    }

    /// <summary>
    /// The game days of <c>--blueprint-recovery</c> <paramref name="value"/>: 0 (never) or from
    /// <see cref="Simulation.Trading.LootRecovery.MinDelayDays"/> to <see cref="Simulation.Trading.LootRecovery.MaxDelayDays"/>.
    /// </summary>
    static float ParseBlueprintRecovery(string value)
    {
        float days = float.Parse(value, CultureInfo.InvariantCulture);
        if (days is 0 or (>= Simulation.Trading.LootRecovery.MinDelayDays and <= Simulation.Trading.LootRecovery.MaxDelayDays)) return days;

        throw new ArgumentException("--blueprint-recovery must be 0 or from 1 to 60");
    }

    /// <summary>
    /// The level or range of <c>--start-stats</c> <paramref name="value"/> (<see cref="Simulation.Population.StartStats.Parse"/>).
    /// </summary>
    static Simulation.Population.StartStats ParseStartStats(string value) =>
        Simulation.Population.StartStats.Parse(value)
        ?? throw new ArgumentException("--start-stats must be a level from 1 to 100 or a range of them, e.g. 15 or 10-20");

    /// <summary>
    /// The rate of <c>--join-rate</c> <paramref name="value"/>: 0 (unlimited) or up to <see cref="Simulation.Replication.Hub.HubSettings.MostJoinRate"/>.
    /// </summary>
    static double ParseJoinRate(string value)
    {
        double rate = double.Parse(value, CultureInfo.InvariantCulture);
        if (double.IsFinite(rate) && rate >= 0 && rate <= Simulation.Replication.Hub.HubSettings.MostJoinRate) return rate;

        throw new ArgumentException($"--join-rate must be from 0 to {Simulation.Replication.Hub.HubSettings.MostJoinRate}");
    }

    /// <summary>
    /// The mode of <c>--player-mode</c> <paramref name="value"/>.
    /// </summary>
    static Simulation.Player.PlayerMode ParsePlayerMode(string value) => value switch
    {
        "coop" => Simulation.Player.PlayerMode.SharedCoop,
        "clans" => Simulation.Player.PlayerMode.FreeClans,
        _ => throw new ArgumentException("--player-mode must be coop or clans"),
    };

    /// <summary>
    /// The server settings of a <c>--server</c> run with its options applied; null without <c>--server</c>.
    /// </summary>
    public Simulation.ServerScaling? ServerSettings()
    {
        if (!Server) return null;

        var defaults = Simulation.ServerScaling.Default;
        return defaults with
        {
            FreezeOffline = FreezeOffline,
            NoOfflineRaids = NoOfflineRaids,
            AdaptivePatrolSpawns = AdaptivePatrolSpawns,
            LocalPatrols = LocalPatrols,
            RaidBudget = RaidBudget,
            NoOfflineBreakIns = NoOfflineBreakIns,
            LocalRaidSpawnsOverride = LocalRaidSpawns,
            Progression = Progression,
            RaidScaling = RaidScaling,
            NoOfflineWar = NoOfflineWar,
            OfflineCagesOpen = OfflineCagesOpen,
            ForceCameraLeashOverride = ForceCameraLeash,
            AdminPauseKey = AdminPauseKey ?? StopWithHost,
            LimitBuildingMoves = !FreeBuildingMoves && !StopWithHost,
            LocalHiddenSlots = LocalHiddenSlots,
            SharedHiddenSlots = SharedHiddenSlots,
            DyeAllGearOverride = DyeAllGear,
            LearnInPlace = LearnInPlace,
            VendorRespawnHours = VendorRespawnHours,
            DailyRestock = DailyRestock,
            DailyNpcWages = DailyNpcWages,
            NpcShoppingAllowanceOverride = NpcShoppingAllowance,
            NpcConsumePurchases = NpcConsumePurchases,
            NpcPriceCeilingPercent = NpcPriceCeiling,
            MarketOrderExpiryDays = MarketOrderExpiry,
            HideUnfundedBuyOrders = HideUnfundedBuyOrders,
            SuspendAbandonedShops = SuspendAbandonedShops,
            TownPropertyUpkeepOverride = TownPropertyUpkeep,
            OutpostUpkeep = OutpostUpkeep,
            OfflineUpkeep = OfflineUpkeep,
            NoOfflineRent = NoOfflineRent,
            RentGraceHours = RentGraceHours ?? defaults.RentGraceHours,
            RealDayBilling = RealDayBilling,
            TownHouseBuybackOverride = TownHouseBuyback,
            PerPlayerVendorCats = PerPlayerVendorCats,
            VendorStockMult = VendorStockMult,
            BossAttackSlotsOverride = BossAttackSlots,
            BossRespawnHours = BossRespawn,
            NestRespawnHours = NestRespawn,
            RelocateNests = RelocateNests,
            LootRespawnHours = LootRespawn,
            GuardLabLoot = GuardLabLoot,
            UniqueRespawnHours = UniqueRespawn,
            BarRecruitRespawnOverride = BarRecruitRespawn,
            BarRecruitDespawnOverride = BarRecruitDespawn,
            NpcRedressOverride = NpcRedress,
            BossRegearOverride = BossRegear,
            TownGuardRespawnOverride = TownGuardRespawn,
            PoliceRespawnOverride = PoliceRespawn,
            CivilianRespawnOverride = CivilianRespawn,
            NpcProstheticsOverride = NpcProsthetics,
            NpcReturnHomeOverride = NpcReturnHome,
            PrisonerDecayOverride = PrisonerDecay,
            FreeOrphanedSlavesOverride = FreeOrphanedSlaves,
            NpcGateRepairOverride = NpcGateRepair,
            NpcDoorRepairOverride = NpcDoorRepair,
            NpcBuildingRepairOverride = NpcBuildingRepair,
            NpcTurretRepairOverride = NpcTurretRepair,
            AbandonedHouseReclaimOverride = AbandonedHouseReclaim,
            AbandonedBuildingDismantleOverride = AbandonedBuildingDismantle,
            RemoveEmptyOutpostsOverride = RemoveEmptyOutposts,
            ReclaimNoticeHours = ReclaimNotice ?? defaults.ReclaimNoticeHours,
            BlueprintRecoveryDays = BlueprintRecovery,
            NoTakeovers = NoTakeovers,
            NpcRelationsChange = NpcRelationsChange,
            NpcAllyTownFights = NpcAllyTownFights,
            NoBossAssassination = NoBossAssassination,
            VendorLeash = VendorLeash,
            BossLeashOverride = BossLeash,
            BossGuardFactor = BossGuards,
            BossGuardRespawnHours = BossGuardRespawn,
            NoFeedbackSaves = NoFeedbackSaves,
            PlayerQuicksaves = PlayerQuicksaves,
            VoiceChat = !NoVoice,
            VoiceRadius = EffectiveVoiceRadius,
            SpawnTowns = SpawnTowns,
            StartStats = StartStats,
            NoLandlords = NoLandlords,
            NoRoadBuilding = NoRoadBuilding,
            MaxHousesPerTown = MaxHousesPerTown,
            CharactersPerPlayer = CharactersPerPlayer ?? defaults.CharactersPerPlayer,
            CoopMaxFactionSize = CoopFactionSize ?? defaults.CoopMaxFactionSize,
            CoopMaxSquadSize = CoopSquadSize ?? defaults.CoopMaxSquadSize,
            CoopMaxSquads = CoopMaxSquads ?? defaults.CoopMaxSquads,
            MaxCoalitionFactions = MaxCoalitionFactions,
            BossLootClaimSeconds = BossLootClaimSeconds ?? defaults.BossLootClaimSeconds,
            LogoutNearEnemySeconds = LogoutNearEnemySeconds,
            MaxKoMinutesOverride = MaxKoMinutes,
            AllowNonLatinNames = AllowNonLatinNames,
            NoSparring = NoSparring,
            SparringXp = SparringXp,
            WarOpenReinforcements = WarOpenReinforcements,
            PvpZone = PvpZone,
            InteractionTime = InteractionTime,
            NavPrebake = NavPrebake ?? (StopWithHost ? Simulation.Navigation.NavPrebakeSet.None : defaults.NavPrebake),
            NavPrebakeTownRadius = NavPrebakeRadius ?? defaults.NavPrebakeTownRadius,
            NavZoneBudget = StopWithHost ? Simulation.ServerScaling.NoNavZoneBudget : NavZoneBudget ?? defaults.NavZoneBudget,
            SendRate = SendRate ?? defaults.SendRate,
            FixedSlowshift = Slowshift == SlowshiftMode.Always,
            AdaptiveSendRate = !StopWithHost && (AdaptiveSendRate ?? defaults.AdaptiveSendRate),
            RootProxy = RagdollProxy ?? defaults.RootProxy,
            AnimationProxy = AnimationProxy ?? defaults.AnimationProxy,
            Threads = SimThreads ?? defaults.Threads,
            PinCores = !StopWithHost && (PinCores ?? defaults.PinCores),
            HugePages = !StopWithHost && (HugePages ?? defaults.HugePages),
        };
    }

    /// <summary>
    /// The raid size rule for a Clans server.
    /// </summary>
    static Simulation.RaidScaling ParseRaidScaling(string value) => value switch
    {
        "outposts" => Simulation.RaidScaling.Outposts,
        "tier" => Simulation.RaidScaling.Tier,
        "off" => Simulation.RaidScaling.Off,
        _ => throw new ArgumentException("--raid-scaling must be outposts, tier or off"),
    };

    /// <summary>
    /// The switch of <paramref name="option"/> <paramref name="value"/>: <c>on</c> or <c>off</c>.
    /// </summary>
    static bool ParseOnOff(string value, string option) => value switch
    {
        "on" => true,
        "off" => false,
        _ => throw new ArgumentException($"{option} must be on or off"),
    };

    /// <summary>
    /// The set of <c>--nav-prebake</c> <paramref name="value"/>.
    /// </summary>
    static Simulation.Navigation.NavPrebakeSet ParseNavPrebake(string value) => value switch
    {
        "none" => Simulation.Navigation.NavPrebakeSet.None,
        "towns" => Simulation.Navigation.NavPrebakeSet.Towns,
        "all" => Simulation.Navigation.NavPrebakeSet.All,
        _ => throw new ArgumentException("--nav-prebake must be none, towns or all"),
    };

    /// <summary>
    /// Parses <c>--dye-all-gear</c>'s value: <c>off</c>, <c>per-item</c> or <c>on</c>.
    /// </summary>
    static Data.Gameplay.GearDyeMode ParseGearDyeMode(string value) => value switch
    {
        "off" => Data.Gameplay.GearDyeMode.Off,
        "per-item" => Data.Gameplay.GearDyeMode.PerItem,
        "on" => Data.Gameplay.GearDyeMode.On,
        _ => throw new ArgumentException("--dye-all-gear must be off, per-item or on"),
    };

    /// <summary>
    /// The value after option <paramref name="a"/> (at <paramref name="i"/>), which steps past it; an error when the command line ends.
    /// </summary>
    static string NextValue(string[] args, ref int i, string a) => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value");

    /// <summary>
    /// An optional argument follows this flag when the next word is not another flag.
    /// </summary>
    internal static bool HasOptionalValue(string[] args, int i) => i + 1 < args.Length && !args[i + 1].StartsWith('-');

    /// <summary>
    /// The UI and picture options (<c>--ui</c>, the showcases, <c>--title-preview</c>); false when <paramref name="a"/> is none of them.
    /// </summary>
    static bool ParseScreenOption(GameOptions g, string a, string[] args, ref int index)
    {
        int i = index;
        string Next() => NextValue(args, ref i, a);
        switch (a)
        {
            case "--ui-showcase":
                g.UiShowcase = true;
                break;
            case "--ui-panel":
                g.UiPanel = Next();
                break;
            case "--settings-showcase":
                g.SettingsShowcase = true;
                break;
            case "--ui":
                g.UiMode = Next().ToLowerInvariant() switch
                {
                    "faithful" => Data.Ui.UiMode.Faithful,
                    "meitou" => Data.Ui.UiMode.Meitou,
                    _ => throw new ArgumentException("--ui must be faithful or meitou"),
                };
                break;
            case "--title-preview":
                g.TitlePreview = true;
                g.UiMode = Data.Ui.UiMode.Meitou;
                g.MeitouMainMenu = true;
                break;
            default:
                return false;
        }
        index = i;
        return true;
    }

    /// <summary>
    /// The options of what the game starts in (a new game, a save, the seed, the mods, the listings and exports); false when
    /// <paramref name="a"/> is none of them.
    /// </summary>
    static bool ParseStartOption(GameOptions g, string a, string[] args, ref int index)
    {
        int i = index;
        string Next() => NextValue(args, ref i, a);
        switch (a)
        {
            case "--seed":
                g.Seed = ulong.Parse(Next(), CultureInfo.InvariantCulture);
                g.SeedGiven = true;
                break;
            case "--no-population":
                g.NoPopulation = true;
                break;
            case "--new-game":
                g.NewGame = true;
                if (HasOptionalValue(args, i)) g.NewGameName = args[++i];
                break;
            case "--world-setting":
                g.WorldSettings.Add(Next());
                break;
            case "--list-starts":
                g.ListStarts = true;
                break;
            case "--data-check":
                g.DataCheck = true;
                break;
            case "--wiki-export":
                g.WikiExport = Next();
                break;
            case "--facts-only":
                g.WikiFactsOnly = true;
                break;
            case "--load":
                g.Load = Next();
                break;
            case "--continue":
                g.Continue = true;
                break;
            case "--replay":
                g.Replay = Next();
                break;
            case "--mods-cfg":
                g.ModsCfg = Next();
                break;
            case "--share-mods":
                g.ShareMods = Next();
                break;
            case "--plugins-dir":
                g.PluginsDir = Next();
                break;
            case "--utf8-names":
                g.Utf8Names = true;
                break;
            default:
                return ParseServerStartOption(g, a, args, ref index);
        }

        index = i;
        return true;
    }

    /// <summary>
    /// Server startup, navigation and worker options. Returns false for other arguments.
    /// </summary>
    static bool ParseServerStartOption(GameOptions g, string a, string[] args, ref int index)
    {
        int i = index;
        string Next() => NextValue(args, ref i, a);

        switch (a)
        {
            case "--server":
                g.Server = true;
                break;
            case "--nav-prebake":
                g.NavPrebake = ParseNavPrebake(Next());
                break;
            case "--nav-background-rebuild":
                g.NavBackgroundRebuild = ParseOnOff(Next(), "--nav-background-rebuild");
                break;
            case "--nav-prebake-radius":
                g.NavPrebakeRadius = Math.Max(0, int.Parse(Next(), CultureInfo.InvariantCulture));
                break;
            case "--nav-zone-budget":
                if (!int.TryParse(Next(), NumberStyles.None, CultureInfo.InvariantCulture, out int zones)
                    || zones is <= 0 or Simulation.ServerScaling.NoNavZoneBudget)
                    throw new ArgumentException($"--nav-zone-budget must be from 1 to {Simulation.ServerScaling.NoNavZoneBudget - 1}");

                g.NavZoneBudget = zones;
                break;
            case "--ragdoll-proxy":
                g.RagdollProxy = ParseOnOff(Next(), "--ragdoll-proxy");
                break;
            case "--animation-proxy":
                g.AnimationProxy = ParseOnOff(Next(), "--animation-proxy");
                break;
            case "--sim-threads":
                g.SimThreads = Math.Max(1, int.Parse(Next(), CultureInfo.InvariantCulture));
                break;
            case "--pin-cores":
                g.PinCores = ParseOnOff(Next(), "--pin-cores");
                break;
            case "--huge-pages":
                g.HugePages = ParseOnOff(Next(), "--huge-pages");
                break;
            default:
                return false;
        }
        index = i;
        return true;
    }

    /// <summary>
    /// The options of how the game runs (frame limit, vsync, renderer, the bench, the timed runs); false when <paramref name="a"/> is none of
    /// them.
    /// </summary>
    static bool ParseRunOption(GameOptions g, string a, string[] args, ref int index)
    {
        int i = index;
        string Next() => NextValue(args, ref i, a);
        switch (a)
        {
            case "--fps-limit":
                g.FpsLimit = int.Parse(Next(), CultureInfo.InvariantCulture);
                break;
            case "--vsync":
                g.VSync = true;
                break;
            case "--no-vsync":
                g.VSync = false;
                break;
            case "--hdr":
                g.Hdr = true;
                break;
            case "--no-hdr":
                g.Hdr = false;
                break;
            case "--ticks":
                g.Ticks = int.Parse(Next(), CultureInfo.InvariantCulture);
                break;
            case "--move-to":
                g.MoveTo = (float.Parse(Next(), CultureInfo.InvariantCulture), float.Parse(Next(), CultureInfo.InvariantCulture));
                break;
            case "--quit-after":
                g.QuitAfter = double.Parse(Next(), CultureInfo.InvariantCulture);
                break;
            case "--renderer":
                {
                    string renderer = Next().ToLowerInvariant();
                    if (renderer is not ("vulkan" or "metal")) throw new ArgumentException("--renderer must be vulkan or metal");
                    g.Renderer = renderer;
                    break;
                }
            case "--play-bench":
                (g.PlayBench, g.FpsLimit, g.VSync) = (Next(), 0, false);
                break;
            case "--play-sweep":
                g.Sweep = DevTools.SweepFile.Load(Next());
                break;
            case "--benchmark":
                {
                    string tier = Next();
                    g.Benchmark = DevTools.Benchmark.BenchmarkSpec.TierOf(tier)
                        ?? throw new ArgumentException($"--benchmark {tier}: the tier must be potato, low, medium, high, ultra or extreme");
                    break;
                }
            case "--benchmark-out":
                g.BenchmarkOut = Next();
                break;
            case "--benchmark-scenario":
                g.BenchmarkScenario = Next();
                break;
            case DevTools.Benchmark.BenchmarkSpec.ListFlag:
            case DevTools.Benchmark.HardwareRecord.ProbeFlag:
                throw new ArgumentException($"{a} <file> must be the only arguments");
            case "--metal-gpu-budget":
                g.MetalGpuBudgetMb = ulong.Parse(Next(), CultureInfo.InvariantCulture);
                if (g.MetalGpuBudgetMb == 0) throw new ArgumentException("--metal-gpu-budget must be a size in MB above 0");
                break;
            case "--no-precompile":
                g.NoPrecompile = true;
                break;
            default:
                return false;
        }
        index = i;
        return true;
    }

    /// <summary>
    /// Resolves the local debug port, ignoring inherited playtest settings on dedicated servers.
    /// </summary>
    static int? AgentPort(GameOptions g)
    {
        if (g.Server && !g.StopWithHost) return null;

        int? port = g.ControlPort;
        if (port is null && Environment.GetEnvironmentVariable("MEITOU_CONTROL_PORT") is { Length: > 0 } value)
            port = int.Parse(value, CultureInfo.InvariantCulture);

        if (port is < 0 or > 65535) throw new ArgumentException("--control-port must be 0-65535");

        return port;
    }

    /// <summary>
    /// The agent channel's options (<c>--control-port</c>, <c>--exec</c>, the timed screenshot); false when <paramref name="a"/> is none of them.
    /// </summary>
    static bool ParseAgentOption(GameOptions g, string a, string[] args, ref int index)
    {
        int i = index;
        string Next() => NextValue(args, ref i, a);
        switch (a)
        {
            case "--control-port":
                g.ControlPort = int.Parse(Next(), CultureInfo.InvariantCulture);
                break;
            case "--screenshot-after":
                g.ShotAfter = double.Parse(Next(), CultureInfo.InvariantCulture);
                break;
            case "--screenshot-out":
                g.ShotOut = Next();
                break;
            case "--exec":
            case "--setup":
                g.Exec = Next();
                break;
            default:
                return false;
        }
        index = i;
        return true;
    }

    /// <summary>
    /// The animation sandbox, terrain sandbox and duel options; false when <paramref name="a"/> is none of them.
    /// </summary>
    static bool ParseSandboxOption(GameOptions g, string a, string[] args, ref int index)
    {
        int i = index;
        string Next() => NextValue(args, ref i, a);
        switch (a)
        {
            case "--sandbox":
                g.Sandbox = i + 1 < args.Length && int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int count)
                    ? Math.Clamp(count, 1, 1000) : 1;
                if (i + 1 < args.Length && int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out _)) i++;
                break;
            case "--sandbox-character":
                g.SandboxCharacter = Next();
                break;
            case "--sandbox-mode":
                g.SandboxMode = Next();
                break;
            case "--sandbox-races":
                g.SandboxRaces = true;
                break;
            case "--sandbox-animals":
                g.SandboxAnimals = true;
                break;
            case "--pbr-masks":
                g.PbrMasks = true;
                break;
            case "--graphics-studio":
                g.GraphicsStudio = "cornell";
                if (i + 1 < args.Length && args[i + 1] is "cornell" or "pbr" or "asset" or "dynamic" or "stress")
                    g.GraphicsStudio = args[++i];
                break;
            case "--studio-time":
                if (double.TryParse(Next(), NumberStyles.Float, CultureInfo.InvariantCulture, out double studioSec))
                    g.StudioTime = studioSec;
                break;
            case "--studio-mesh":
                foreach (var p in Next().Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    g.StudioMeshes.Add(p);
                g.GraphicsStudio ??= "asset";
                break;
            case "--studio-diffuse":
                g.StudioDiffuse = Next();
                break;
            case "--studio-normal":
                g.StudioNormal = Next();
                break;
            case "--studio-mask":
                g.StudioMask = Next();
                break;
            case "--studio-orm":
                g.StudioOrm = Next();
                g.StudioLayout ??= "orm";
                break;
            case "--studio-emissive":
                g.StudioEmissive = Next();
                break;
            case "--studio-layout":
                g.StudioLayout = Next();
                break;
            case "--studio-compare":
                g.StudioCompare = true;
                break;
            case "--studio-spin":
                g.StudioSpin = true;
                break;
            case "--look-preset":
                g.LookPreset = Next();
                break;
            case "--terrain-sandbox":
                g.TerrainSandbox = TerrainSandboxSpot;
                if (i + 1 < args.Length && args[i + 1] == "cliffs")
                    (g.TerrainSandbox, g.TerrainSandboxCliffs, i) = (CliffSandboxSpot, true, i + 1);
                if (i + 1 < args.Length && args[i + 1].Split(',') is [var tx, var tz]
                        && float.TryParse(tx, NumberStyles.Float, CultureInfo.InvariantCulture, out float fx)
                        && float.TryParse(tz, NumberStyles.Float, CultureInfo.InvariantCulture, out float fz))
                {
                    g.TerrainSandbox = (fx, fz);
                    i++;
                }
                break;
            case "--duel":
                g.Duel = true;
                if (i + 1 < args.Length && args[i + 1].Split(',') is [var dx, var dz]
                        && float.TryParse(dx, NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                        && float.TryParse(dz, NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                {
                    g.DuelAt = (x, z);
                    i++;
                }
                break;
            default:
                return false;
        }
        index = i;
        return true;
    }

    /// <summary>
    /// The <c>--battle</c> options; false when <paramref name="a"/> is none of them.
    /// </summary>
    static bool ParseBattleOption(GameOptions g, string a, string[] args, ref int index)
    {
        int i = index;
        string Next() => NextValue(args, ref i, a);
        switch (a)
        {
            case "--battle":
                g.Battle = [.. Enumerable.Range(0, 2).Select(_ => (Math.Max(int.Parse(Next(), CultureInfo.InvariantCulture), 1), Next()))];
                if (i + 1 < args.Length && int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int rows))
                {
                    g.BattleRows = Math.Max(rows, 1);
                    i++;
                }
                break;
            case "--battle-map":
                switch (Next())
                {
                    case "plateau":
                        (g.BattleFlat, g.BattleAt) = (false, null);
                        break;
                    case "mesa":
                        (g.BattleFlat, g.BattleAt) = (false, (DuelScenario.DuelSpot.X, DuelScenario.DuelSpot.Y));
                        break;
                    case "fog":
                        (g.BattleFlat, g.BattleAt) = (false, (BattleScenario.FogBattleSpot.X, BattleScenario.FogBattleSpot.Y));
                        break;
                    case "sandbox":
                        (g.BattleFlat, g.BattleAt) = (true, null);
                        break;
                    case var map when map.Split(',') is [var mx, var mz]
                            && float.TryParse(mx, NumberStyles.Float, CultureInfo.InvariantCulture, out float bx)
                            && float.TryParse(mz, NumberStyles.Float, CultureInfo.InvariantCulture, out float bz):
                        (g.BattleFlat, g.BattleAt) = (false, (bx, bz));
                        break;
                    default:
                        throw new ArgumentException("--battle-map must be plateau, mesa, fog, sandbox or x,z");
                }
                break;
            case "--battle-no-fear":
                g.BattleNoFear = true;
                break;
            case "--battle-width":
                var widths = Next().Split(',').Select(w => (int?)Math.Max(int.Parse(w, CultureInfo.InvariantCulture), 1)).ToArray();
                g.BattleWidth = widths switch
                {
                    [var both] => [both, both],
                    [var first, var second] => [first, second],
                    _ => throw new ArgumentException("--battle-width takes one or two counts, a,b"),
                };
                break;
            default:
                return false;
        }
        index = i;
        return true;
    }

    /// <summary>
    /// The staged <c>--scene</c> options; false when <paramref name="a"/> is none of them.
    /// </summary>
    static bool ParseSceneOption(GameOptions g, string a, string[] args, ref int index)
    {
        int i = index;
        string Next() => NextValue(args, ref i, a);
        switch (a)
        {
            case "--scene":
                g.Scene = Next().ToLowerInvariant();
                break;
            case "--scene-frames":
                g.SceneFrames = Math.Clamp(int.Parse(Next(), CultureInfo.InvariantCulture), 1, 720);
                break;
            case "--scene-every":
                g.SceneEvery = Math.Max(int.Parse(Next(), CultureInfo.InvariantCulture), 1);
                break;
            case "--scene-npc":
                g.SceneNpc = Next();
                break;
            case "--scene-town":
                g.SceneTown = Next();
                break;
            default:
                return false;
        }
        index = i;
        return true;
    }

    #endregion
}
