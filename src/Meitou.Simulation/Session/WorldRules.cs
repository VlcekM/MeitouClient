using Meitou.Data.Gameplay;
using Meitou.Simulation.Bodies;

namespace Meitou.Simulation.Session;

/// <summary>
/// The rules the world plays by that the interface and the mods read (<see cref="WorldSnapshot.Rules"/>): the seed, the switches of the settings'
/// Fixes and gameplay pages (<c>WorldSwitch</c>), the body options' limits and multipliers and the ground item limit. Made again each publish and
/// kept as the same object while nothing in it moves (<see cref="WorldSnapshot.RulesRevision"/> counts the changes).
/// </summary>
public sealed record WorldRules
{
    /// <summary>
    /// Keep each client camera but an admin's near its own squads (<see cref="ServerScaling.ForceCameraLeash"/>).
    /// </summary>
    public bool ForceCameraLeash { get; init; }

    /// <summary>
    /// Allow admins to use the pause shortcut (<see cref="ServerScaling.AdminPauseKey"/>).
    /// </summary>
    public bool AdminPauseKey { get; init; } = true;

    /// <summary>
    /// The build gizmo moves a building at most half its size whatever the client's setting (<see cref="ServerScaling.LimitBuildingMoves"/>).
    /// </summary>
    public bool LimitBuildingMoves { get; init; }

    /// <summary>
    /// Exterior buildings may not be placed or moved within <see cref="Data.Gameplay.Construction.PlacementRules.RoadBlockMargin"/> beyond any road's
    /// half-width (<see cref="ServerScaling.NoRoadBuilding"/>).
    /// </summary>
    public bool NoRoadBuilding { get; init; }

    /// <summary>
    /// Equipment slot visibility toggles only hide gear for the owning faction's own view (<see cref="ServerScaling.LocalHiddenSlots"/>).
    /// </summary>
    public bool LocalHiddenSlots { get; init; }

    /// <summary>
    /// Whether other factions see hidden gear in PvP (<see cref="World.PvpHiddenSlots"/>).
    /// </summary>
    public bool PvpHiddenSlots { get; init; }

    /// <summary>
    /// How player faction gear marked <c>dont colorise</c> handles dyes on this server (<see cref="ServerScaling.DyeAllGear"/>).
    /// </summary>
    public GearDyeMode DyeAllGear { get; init; }

    /// <summary>
    /// The server sends no feedback saves (<see cref="ServerScaling.NoFeedbackSaves"/>).
    /// </summary>
    public bool NoFeedbackSaves { get; init; }

    /// <summary>
    /// Proximity voice chat is enabled on this server (<see cref="ServerScaling.VoiceChat"/>).
    /// </summary>
    public bool VoiceChat { get; init; }

    /// <summary>
    /// How far proximity voice chat carries in world units (<see cref="ServerScaling.VoiceRadius"/>); 0 when voice chat is off.
    /// </summary>
    public float VoiceRadius { get; init; }

    /// <summary>
    /// Local text chat radius in world units, independent of voice settings.
    /// </summary>
    public float ChatLocalRadius { get; init; } = Data.World.KenshiCamera.LeashRadius;

    /// <summary>
    /// <see cref="Player.PlayerRoster.MutualWar"/>.
    /// </summary>
    public bool MutualWar { get; init; }

    /// <summary>
    /// The names of the server's PvP zone's biome groups, comma-separated (<see cref="World.PvpZone"/>); empty without one.
    /// </summary>
    public string PvpZone { get; init; } = "";

    /// <summary>
    /// The rules of a world before its first publish: every switch off, no body options.
    /// </summary>
    public static readonly WorldRules Default = new();

    /// <summary>
    /// The world's seed (<see cref="World.Seed"/>).
    /// </summary>
    public ulong Seed { get; init; }

    /// <summary>
    /// <see cref="World.BenchFacingFix"/>.
    /// </summary>
    public bool BenchFacingFix { get; init; }

    /// <summary>
    /// <see cref="World.SeatBedFix"/>.
    /// </summary>
    public bool SeatBedFix { get; init; }

    /// <summary>
    /// <see cref="World.BedNodeFix"/>.
    /// </summary>
    public bool BedNodeFix { get; init; }

    /// <summary>
    /// <see cref="World.WokenCarryFix"/>.
    /// </summary>
    public bool WokenCarryFix { get; init; }

    /// <summary>
    /// <see cref="World.KidnapRescueFix"/>.
    /// </summary>
    public bool KidnapRescueFix { get; init; }

    /// <summary>
    /// <see cref="World.FollowerDefenceFix"/>.
    /// </summary>
    public bool FollowerDefenceFix { get; init; }

    /// <summary>
    /// <see cref="World.PrisonPoseFix"/>.
    /// </summary>
    public bool PrisonPoseFix { get; init; }

    /// <summary>
    /// <see cref="World.CagedAnimalFix"/>.
    /// </summary>
    public bool CagedAnimalFix { get; init; }

    /// <summary>
    /// <see cref="World.BagSearchFix"/>.
    /// </summary>
    public bool BagSearchFix { get; init; }

    /// <summary>
    /// <see cref="World.PickUpTheftFix"/>.
    /// </summary>
    public bool PickUpTheftFix { get; init; }

    /// <summary>
    /// <see cref="World.MissingMaterialsFix"/>.
    /// </summary>
    public bool MissingMaterialsFix { get; init; }

    /// <summary>
    /// <see cref="World.FetchAllFix"/>.
    /// </summary>
    public bool FetchAllFix { get; init; }

    /// <summary>
    /// <see cref="World.KeepMaterialsFix"/>.
    /// </summary>
    public bool KeepMaterialsFix { get; init; }

    /// <summary>
    /// <see cref="World.CoveredUpgradeFix"/>.
    /// </summary>
    public bool CoveredUpgradeFix { get; init; }

    /// <summary>
    /// <see cref="World.FreedSlaveFix"/>.
    /// </summary>
    public bool FreedSlaveFix { get; init; }

    /// <summary>
    /// <see cref="World.MedicsPerPatientFix"/>.
    /// </summary>
    public bool MedicsPerPatientFix { get; init; }

    /// <summary>
    /// <see cref="World.SleepersStayFix"/>.
    /// </summary>
    public bool SleepersStayFix { get; init; }

    /// <summary>
    /// <see cref="World.RepairBedsFix"/>.
    /// </summary>
    public bool RepairBedsFix { get; init; }

    /// <summary>
    /// <see cref="World.ResearchOrderFix"/>.
    /// </summary>
    public bool ResearchOrderFix { get; init; }

    /// <summary>
    /// <see cref="World.AnimalStayCloseFix"/>.
    /// </summary>
    public bool AnimalStayCloseFix { get; init; }

    /// <summary>
    /// <see cref="World.AnimalBedFix"/>.
    /// </summary>
    public bool AnimalBedFix { get; init; }

    /// <summary>
    /// <see cref="World.RelaxWithLeaderFix"/>.
    /// </summary>
    public bool RelaxWithLeaderFix { get; init; }

    /// <summary>
    /// <see cref="World.TalkOverStarterFix"/>.
    /// </summary>
    public bool TalkOverStarterFix { get; init; }

    /// <summary>
    /// <see cref="World.BuiltRocksFix"/>.
    /// </summary>
    public bool BuiltRocksFix { get; init; }

    /// <summary>
    /// <see cref="World.FreedThanksFix"/>.
    /// </summary>
    public bool FreedThanksFix { get; init; }

    /// <summary>
    /// <see cref="World.RegenerateMembersOnlyFix"/>.
    /// </summary>
    public bool RegenerateMembersOnlyFix { get; init; }

    /// <summary>
    /// <see cref="World.HungerFloorFix"/>.
    /// </summary>
    public bool HungerFloorFix { get; init; }

    /// <summary>
    /// <see cref="World.TownProtectsShopsFix"/>.
    /// </summary>
    public bool TownProtectsShopsFix { get; init; }

    /// <summary>
    /// <see cref="World.CounterTalk"/>.
    /// </summary>
    public bool CounterTalk { get; init; }

    /// <summary>
    /// <see cref="World.AnimalsEatLimbs"/>.
    /// </summary>
    public bool AnimalsEatLimbs { get; init; }

    /// <summary>
    /// <see cref="World.FullHaulLoads"/>.
    /// </summary>
    public bool FullHaulLoads { get; init; }

    /// <summary>
    /// <see cref="World.CarryUnstoredOutput"/>.
    /// </summary>
    public bool CarryUnstoredOutput { get; init; }

    /// <summary>
    /// <see cref="World.CopperDrills"/>.
    /// </summary>
    public bool CopperDrills { get; init; }

    /// <summary>
    /// <see cref="World.StockBuildings"/>.
    /// </summary>
    public bool StockBuildings { get; init; }

    /// <summary>
    /// <see cref="World.KeepGroupSpeedInCombat"/>.
    /// </summary>
    public bool KeepGroupSpeedInCombat { get; init; }

    /// <summary>
    /// <see cref="World.TakeIntoBackpack"/>.
    /// </summary>
    public bool TakeIntoBackpack { get; init; }

    /// <summary>
    /// <see cref="World.DropFromLoot"/>.
    /// </summary>
    public bool DropFromLoot { get; init; }

    /// <summary>
    /// <see cref="World.RotateItems"/>.
    /// </summary>
    public bool RotateItems { get; init; }

    /// <summary>
    /// <see cref="World.Luckyren"/>.
    /// </summary>
    public bool Luckyren { get; init; }

    /// <summary>
    /// Seasonal switches and rider, shared by all viewers.
    /// </summary>
    public ChristmasState Christmas { get; init; } = new();

    /// <summary>
    /// <see cref="World.StorageLevelsApply"/>.
    /// </summary>
    public bool StorageLevelsApply { get; init; }

    /// <summary>
    /// <see cref="World.LearnInPlace"/>: a right click on a blueprint or a map item in any window reads it where it lies.
    /// </summary>
    public bool LearnInPlace { get; init; }

    /// <summary>
    /// The most loose items kept in the world (<see cref="Items.GroundItems.Limit"/>).
    /// </summary>
    public int GroundItemLimit { get; init; }

    /// <summary>
    /// <see cref="World.Landlords"/>: houses may be sold out of outposts, rented out and reclaimed by eminent domain.
    /// </summary>
    public bool Landlords { get; init; }

    /// <summary>
    /// Daily upkeep as a percentage of the assessed value of houses in NPC towns.
    /// </summary>
    public float TownPropertyUpkeepPercent { get; init; }

    /// <summary>
    /// Active daily fees by outpost tier, null when disabled.
    /// </summary>
    public OutpostPrices? OutpostUpkeep { get; init; }

    /// <summary>
    /// Share of the current city price paid for a voluntary house return, in percent.
    /// </summary>
    public float TownHouseBuybackPercent { get; init; }

    /// <summary>
    /// Which multiplier Plots shows for the clan's outposts. Null outside a Clans server.
    /// </summary>
    public RaidScaling? RaidScaling { get; init; }

    /// <summary>
    /// How long after a fight a character stays in the world without its player, in game seconds (<see cref="ServerScaling.LogoutSeconds"/>); 0 when
    /// not on a server.
    /// </summary>
    public float LogoutSeconds { get; init; }

    /// <summary>
    /// Server character cap per human player in a faction in Clans mode (<see cref="ServerScaling.CharactersPerPlayer"/>); 0 when not on a server.
    /// </summary>
    public int CharactersPerPlayer { get; init; }

    /// <summary>
    /// Server total character limit for the shared faction in Co-op mode (<see cref="ServerScaling.CoopMaxFactionSize"/>); 0 when not on a server.
    /// </summary>
    public int CoopMaxFactionSize { get; init; }

    /// <summary>
    /// Server squad member limit in both Clans and Co-op modes (<see cref="ServerScaling.CoopMaxSquadSize"/>); 0 when not on a server.
    /// </summary>
    public int CoopMaxSquadSize { get; init; }

    /// <summary>
    /// Server squad count limit in both Clans and Co-op modes (<see cref="ServerScaling.CoopMaxSquads"/>); 0 when not on a server.
    /// </summary>
    public int CoopMaxSquads { get; init; }

    /// <summary>
    /// The population's body options (<see cref="Population.PopulationData.BodyOptions"/>): the faction and squad size limits, the damage multiplier,
    /// the experience rates; a copy, null without a population.
    /// </summary>
    public BodyOptions? Body { get; init; }

    /// <summary>
    /// The rules of <paramref name="world"/> now, its population's body options <paramref name="body"/> (null: none).
    /// </summary>
    internal static WorldRules Of(World world, BodyOptions? body) => new()
    {
        Seed = world.Seed,
        ForceCameraLeash = world.Settings.Server?.ForceCameraLeashFor(world.Players.Mode) == true,
        AdminPauseKey = world.Settings.Server?.AdminPauseKey != false,
        LimitBuildingMoves = world.Settings.Server?.LimitBuildingMoves == true,
        NoRoadBuilding = world.Settings.Server?.NoRoadBuilding == true,
        LocalHiddenSlots = world.LocalHiddenSlots,
        PvpHiddenSlots = world.PvpHiddenSlots,
        DyeAllGear = world.ServerDyeAllGear ?? GearDyeMode.Off,
        NoFeedbackSaves = world.Settings.Server?.NoFeedbackSaves == true,
        VoiceChat = world.Settings.Server?.VoiceChat == true,
        VoiceRadius = world.Settings.Server is { VoiceChat: true } srv ? srv.VoiceRadius : 0,
        MutualWar = world.Players.MutualWar,
        PvpZone = world.PvpZone?.Names ?? "",
        BenchFacingFix = world.BenchFacingFix,
        SeatBedFix = world.SeatBedFix,
        BedNodeFix = world.BedNodeFix,
        WokenCarryFix = world.WokenCarryFix,
        KidnapRescueFix = world.KidnapRescueFix,
        FollowerDefenceFix = world.FollowerDefenceFix,
        PrisonPoseFix = world.PrisonPoseFix,
        CagedAnimalFix = world.CagedAnimalFix,
        BagSearchFix = world.BagSearchFix,
        PickUpTheftFix = world.PickUpTheftFix,
        MissingMaterialsFix = world.MissingMaterialsFix,
        FetchAllFix = world.FetchAllFix,
        KeepMaterialsFix = world.KeepMaterialsFix,
        CoveredUpgradeFix = world.CoveredUpgradeFix,
        FreedSlaveFix = world.FreedSlaveFix,
        MedicsPerPatientFix = world.MedicsPerPatientFix,
        SleepersStayFix = world.SleepersStayFix,
        RepairBedsFix = world.RepairBedsFix,
        ResearchOrderFix = world.ResearchOrderFix,
        AnimalStayCloseFix = world.AnimalStayCloseFix,
        AnimalBedFix = world.AnimalBedFix,
        RelaxWithLeaderFix = world.RelaxWithLeaderFix,
        TalkOverStarterFix = world.TalkOverStarterFix,
        BuiltRocksFix = world.BuiltRocksFix,
        FreedThanksFix = world.FreedThanksFix,
        RegenerateMembersOnlyFix = world.RegenerateMembersOnlyFix,
        HungerFloorFix = world.HungerFloorFix,
        TownProtectsShopsFix = world.TownProtectsShopsFix,
        CounterTalk = world.CounterTalk,
        AnimalsEatLimbs = world.AnimalsEatLimbs,
        FullHaulLoads = world.FullHaulLoads,
        CarryUnstoredOutput = world.CarryUnstoredOutput,
        CopperDrills = world.CopperDrills,
        StockBuildings = world.StockBuildings,
        KeepGroupSpeedInCombat = world.KeepGroupSpeedInCombat,
        TakeIntoBackpack = world.TakeIntoBackpack,
        DropFromLoot = world.DropFromLoot,
        RotateItems = world.RotateItems,
        Luckyren = world.Luckyren,
        ChatLocalRadius = world.Settings.ChatLocalRadius,
        Christmas = world.Christmas,
        StorageLevelsApply = world.StorageLevelsApply,
        LearnInPlace = world.LearnInPlace,
        GroundItemLimit = world.GroundItems.Limit,
        Landlords = world.Landlords,
        TownPropertyUpkeepPercent = world.Settings.Server?.TownPropertyUpkeepFor(world.Players.Mode) ?? 0,
        OutpostUpkeep = OutpostPrices.For(world),
        TownHouseBuybackPercent = world.Settings.Server?.TownHouseBuybackFor(world.Players.Mode) ?? 0,
        RaidScaling = Population.RaidStrength.Rule(world),
        LogoutSeconds = world.Settings.Server?.LogoutSeconds ?? 0,
        CharactersPerPlayer = world.Settings.Server?.CharactersPerPlayer ?? 0,
        CoopMaxFactionSize = world.Settings.Server?.CoopMaxFactionSize ?? 0,
        CoopMaxSquadSize = world.Settings.Server?.CoopMaxSquadSize ?? 0,
        CoopMaxSquads = world.Settings.Server?.CoopMaxSquads ?? 0,
        Body = body is null ? null : body with { },
    };
}
