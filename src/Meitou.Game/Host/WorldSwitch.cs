using Meitou.Simulation;

namespace Meitou.Game.Host;

/// <summary>
/// A switch of the world the player sets in the settings (the Fixes page's world fixes and a few gameplay switches): its meitou.user.json setting
/// (<see cref="UserConfig"/>) and the <see cref="World"/> property it sets. The host sets every switch on a new world from the config, carries
/// them over when a save replaces the world, and the settings menu sets one when its toggle or Restore defaults changes it.
/// </summary>
sealed class WorldSwitch(Func<UserConfig, bool> setting, Action<UserConfig, bool> store, Func<World, bool> value, Action<World, bool> set)
{
    /// <summary>
    /// "Bench facing" (<see cref="UserConfig.FixBenchFacing"/>, <see cref="World.BenchFacingFix"/>).
    /// </summary>
    internal static readonly WorldSwitch BenchFacing = new(c => c.FixBenchFacing, (c, on) => c.FixBenchFacing = on,
        w => w.BenchFacingFix, (w, on) => w.BenchFacingFix = on);

    /// <summary>
    /// "Beds used as seats" (<see cref="UserConfig.FixSeatBeds"/>, <see cref="World.SeatBedFix"/>).
    /// </summary>
    internal static readonly WorldSwitch SeatBeds = new(c => c.FixSeatBeds, (c, on) => c.FixSeatBeds = on,
        w => w.SeatBedFix, (w, on) => w.SeatBedFix = on);

    /// <summary>
    /// "Sleepers lie along mod beds" (<see cref="UserConfig.FixBedNodes"/>, <see cref="World.BedNodeFix"/>).
    /// </summary>
    internal static readonly WorldSwitch BedNodes = new(c => c.FixBedNodes, (c, on) => c.FixBedNodes = on,
        w => w.BedNodeFix, (w, on) => w.BedNodeFix = on);

    /// <summary>
    /// "Carried squad mates are put down" (<see cref="UserConfig.FixWokenCarry"/>, <see cref="World.WokenCarryFix"/>).
    /// </summary>
    internal static readonly WorldSwitch WokenCarry = new(c => c.FixWokenCarry, (c, on) => c.FixWokenCarry = on,
        w => w.WokenCarryFix, (w, on) => w.WokenCarryFix = on);

    /// <summary>
    /// "Kidnappers are fought" (<see cref="UserConfig.FixKidnapRescue"/>, <see cref="World.KidnapRescueFix"/>).
    /// </summary>
    internal static readonly WorldSwitch KidnapRescue = new(c => c.FixKidnapRescue, (c, on) => c.FixKidnapRescue = on,
        w => w.KidnapRescueFix, (w, on) => w.KidnapRescueFix = on);

    /// <summary>
    /// "Followers fight back" (<see cref="UserConfig.FixFollowerDefence"/>, <see cref="World.FollowerDefenceFix"/>).
    /// </summary>
    internal static readonly WorldSwitch FollowerDefence = new(c => c.FixFollowerDefence, (c, on) => c.FixFollowerDefence = on,
        w => w.FollowerDefenceFix, (w, on) => w.FollowerDefenceFix = on);

    /// <summary>
    /// "Prisoners hold still" (<see cref="UserConfig.FixPrisonPose"/>, <see cref="World.PrisonPoseFix"/>).
    /// </summary>
    internal static readonly WorldSwitch PrisonPose = new(c => c.FixPrisonPose, (c, on) => c.FixPrisonPose = on,
        w => w.PrisonPoseFix, (w, on) => w.PrisonPoseFix = on);

    /// <summary>
    /// "Caged animals idle" (<see cref="UserConfig.FixCagedAnimals"/>, <see cref="World.CagedAnimalFix"/>).
    /// </summary>
    internal static readonly WorldSwitch CagedAnimals = new(c => c.FixCagedAnimals, (c, on) => c.FixCagedAnimals = on,
        w => w.CagedAnimalFix, (w, on) => w.CagedAnimalFix = on);

    /// <summary>
    /// "Bags in the inventory" (<see cref="UserConfig.FixBagSearch"/>, <see cref="World.BagSearchFix"/>).
    /// </summary>
    internal static readonly WorldSwitch BagSearch = new(c => c.FixBagSearch, (c, on) => c.FixBagSearch = on,
        w => w.BagSearchFix, (w, on) => w.BagSearchFix = on);

    /// <summary>
    /// "Pick-up thefts from the owner" (<see cref="UserConfig.FixPickUpTheft"/>, <see cref="World.PickUpTheftFix"/>).
    /// </summary>
    internal static readonly WorldSwitch PickUpTheft = new(c => c.FixPickUpTheft, (c, on) => c.FixPickUpTheft = on,
        w => w.PickUpTheftFix, (w, on) => w.PickUpTheftFix = on);

    /// <summary>
    /// "Builders name missing materials" (<see cref="UserConfig.FixMissingMaterials"/>, <see cref="World.MissingMaterialsFix"/>).
    /// </summary>
    internal static readonly WorldSwitch MissingMaterials = new(c => c.FixMissingMaterials, (c, on) => c.FixMissingMaterials = on,
        w => w.MissingMaterialsFix, (w, on) => w.MissingMaterialsFix = on);

    /// <summary>
    /// "Builders fetch all they need" (<see cref="UserConfig.FixFetchAll"/>, <see cref="World.FetchAllFix"/>).
    /// </summary>
    internal static readonly WorldSwitch FetchAll = new(c => c.FixFetchAll, (c, on) => c.FixFetchAll = on,
        w => w.FetchAllFix, (w, on) => w.FetchAllFix = on);

    /// <summary>
    /// "Builders keep what they fetch" (<see cref="UserConfig.FixKeepMaterials"/>, <see cref="World.KeepMaterialsFix"/>).
    /// </summary>
    internal static readonly WorldSwitch KeepMaterials = new(c => c.FixKeepMaterials, (c, on) => c.FixKeepMaterials = on,
        w => w.KeepMaterialsFix, (w, on) => w.KeepMaterialsFix = on);

    /// <summary>
    /// "Builders finish free upgrades" (<see cref="UserConfig.FixCoveredUpgrade"/>, <see cref="World.CoveredUpgradeFix"/>).
    /// </summary>
    internal static readonly WorldSwitch CoveredUpgrade = new(c => c.FixCoveredUpgrade, (c, on) => c.FixCoveredUpgrade = on,
        w => w.CoveredUpgradeFix, (w, on) => w.CoveredUpgradeFix = on);

    /// <summary>
    /// "Freed slaves stay free" (<see cref="UserConfig.FixFreedSlaves"/>, <see cref="World.FreedSlaveFix"/>).
    /// </summary>
    internal static readonly WorldSwitch FreedSlaves = new(c => c.FixFreedSlaves, (c, on) => c.FixFreedSlaves = on,
        w => w.FreedSlaveFix, (w, on) => w.FreedSlaveFix = on);

    /// <summary>
    /// "Medics share out patients" (<see cref="UserConfig.FixMedicsPerPatient"/>, <see cref="World.MedicsPerPatientFix"/>).
    /// </summary>
    internal static readonly WorldSwitch MedicsPerPatient = new(c => c.FixMedicsPerPatient, (c, on) => c.FixMedicsPerPatient = on,
        w => w.MedicsPerPatientFix, (w, on) => w.MedicsPerPatientFix = on);

    /// <summary>
    /// "Sleepers stay in bed" (<see cref="UserConfig.FixSleepersStay"/>, <see cref="World.SleepersStayFix"/>).
    /// </summary>
    internal static readonly WorldSwitch SleepersStay = new(c => c.FixSleepersStay, (c, on) => c.FixSleepersStay = on,
        w => w.SleepersStayFix, (w, on) => w.SleepersStayFix = on);

    /// <summary>
    /// Prefer repair beds for rescued robots.
    /// </summary>
    internal static readonly WorldSwitch RepairBeds = new(c => c.FixRepairBeds, (c, on) => c.FixRepairBeds = on,
        w => w.RepairBedsFix, (w, on) => w.RepairBedsFix = on);

    /// <summary>
    /// "Reorder research freely" (<see cref="UserConfig.FixResearchOrder"/>, <see cref="World.ResearchOrderFix"/>).
    /// </summary>
    internal static readonly WorldSwitch ResearchOrder = new(c => c.FixResearchOrder, (c, on) => c.FixResearchOrder = on,
        w => w.ResearchOrderFix, (w, on) => w.ResearchOrderFix = on);

    /// <summary>
    /// "Animal bodyguards keep following" (<see cref="UserConfig.FixAnimalStayClose"/>, <see cref="World.AnimalStayCloseFix"/>).
    /// </summary>
    internal static readonly WorldSwitch AnimalStayClose = new(c => c.FixAnimalStayClose, (c, on) => c.FixAnimalStayClose = on,
        w => w.AnimalStayCloseFix, (w, on) => w.AnimalStayCloseFix = on);

    /// <summary>
    /// "Animals get out of bed to fight" (<see cref="UserConfig.FixAnimalBed"/>, <see cref="World.AnimalBedFix"/>).
    /// </summary>
    internal static readonly WorldSwitch AnimalBed = new(c => c.FixAnimalBed, (c, on) => c.FixAnimalBed = on,
        w => w.AnimalBedFix, (w, on) => w.AnimalBedFix = on);

    /// <summary>
    /// "Squads relax with their leader" (<see cref="UserConfig.FixRelaxWithLeader"/>, <see cref="World.RelaxWithLeaderFix"/>).
    /// </summary>
    internal static readonly WorldSwitch RelaxWithLeader = new(c => c.FixRelaxWithLeader, (c, on) => c.FixRelaxWithLeader = on,
        w => w.RelaxWithLeaderFix, (w, on) => w.RelaxWithLeaderFix = on);

    /// <summary>
    /// "Talk past ambient speech" (<see cref="UserConfig.FixTalkOverStarter"/>, <see cref="World.TalkOverStarterFix"/>).
    /// </summary>
    internal static readonly WorldSwitch TalkOverStarter = new(c => c.FixTalkOverStarter, (c, on) => c.FixTalkOverStarter = on,
        w => w.TalkOverStarterFix, (w, on) => w.TalkOverStarterFix = on);

    /// <summary>
    /// "Hide robot replies from organics" (<see cref="UserConfig.FixRobotReply"/>, <see cref="World.RobotReplyFix"/>).
    /// </summary>
    internal static readonly WorldSwitch RobotReply = new(c => c.FixRobotReply, (c, on) => c.FixRobotReply = on,
        w => w.RobotReplyFix, (w, on) => w.RobotReplyFix = on);

    /// <summary>
    /// "Fogmen share prisoner poles" (<see cref="UserConfig.FixFogmenPoles"/>, <see cref="World.FogmenPolesFix"/>).
    /// </summary>
    internal static readonly WorldSwitch FogmenPoles = new(c => c.FixFogmenPoles, (c, on) => c.FixFogmenPoles = on,
        w => w.FogmenPolesFix, (w, on) => w.FogmenPolesFix = on);

    /// <summary>
    /// "Freed prisoners always thank you" (<see cref="UserConfig.FixFreedThanks"/>, <see cref="World.FreedThanksFix"/>).
    /// </summary>
    internal static readonly WorldSwitch FreedThanks = new(c => c.FixFreedThanks, (c, on) => c.FixFreedThanks = on,
        w => w.FreedThanksFix, (w, on) => w.FreedThanksFix = on);

    /// <summary>
    /// "Prisoners don't lead raids" (<see cref="UserConfig.FixCaptiveLeader"/>, <see cref="World.CaptiveLeaderFix"/>).
    /// </summary>
    internal static readonly WorldSwitch CaptiveLeader = new(c => c.FixCaptiveLeader, (c, on) => c.FixCaptiveLeader = on,
        w => w.CaptiveLeaderFix, (w, on) => w.CaptiveLeaderFix = on);

    /// <summary>
    /// "Regenerating squads keep survivors" (<see cref="UserConfig.FixRegenerateMembersOnly"/>, <see cref="World.RegenerateMembersOnlyFix"/>).
    /// </summary>
    internal static readonly WorldSwitch RegenerateMembersOnly = new(c => c.FixRegenerateMembersOnly, (c, on) => c.FixRegenerateMembersOnly = on,
        w => w.RegenerateMembersOnlyFix, (w, on) => w.RegenerateMembersOnlyFix = on);

    /// <summary>
    /// "Steady slave hunger" (<see cref="UserConfig.FixHungerFloor"/>, <see cref="World.HungerFloorFix"/>).
    /// </summary>
    internal static readonly WorldSwitch HungerFloor = new(c => c.FixHungerFloor, (c, on) => c.FixHungerFloor = on,
        w => w.HungerFloorFix, (w, on) => w.HungerFloorFix = on);

    /// <summary>
    /// "Shop restock clears all containers" (<see cref="UserConfig.FixShopRestockClear"/>, <see cref="World.ShopRestockClearFix"/>).
    /// </summary>
    internal static readonly WorldSwitch ShopRestockClear = new(c => c.FixShopRestockClear, (c, on) => c.FixShopRestockClear = on,
        w => w.ShopRestockClearFix, (w, on) => w.ShopRestockClearFix = on);

    /// <summary>
    /// "Slavers pay for slaves" (<see cref="UserConfig.FixSlaveSale"/>, <see cref="World.SlaveSaleFix"/>).
    /// </summary>
    internal static readonly WorldSwitch SlaveSale = new(c => c.FixSlaveSale, (c, on) => c.FixSlaveSale = on,
        w => w.SlaveSaleFix, (w, on) => w.SlaveSaleFix = on);

    /// <summary>
    /// "Failed stealth KO provokes retaliation" (<see cref="UserConfig.FixStealthKoRetaliation"/>, <see cref="World.StealthKoRetaliationFix"/>).
    /// </summary>
    internal static readonly WorldSwitch StealthKoRetaliation = new(c => c.FixStealthKoRetaliation, (c, on) => c.FixStealthKoRetaliation = on,
        w => w.StealthKoRetaliationFix, (w, on) => w.StealthKoRetaliationFix = on);

    /// <summary>
    /// "Hive Queens can eat" (<see cref="UserConfig.FixHungryRobotsEat"/>, <see cref="World.HungryRobotsEatFix"/>).
    /// </summary>
    internal static readonly WorldSwitch HungryRobotsEat = new(c => c.FixHungryRobotsEat, (c, on) => c.FixHungryRobotsEat = on,
        w => w.HungryRobotsEatFix, (w, on) => w.HungryRobotsEatFix = on);

    /// <summary>
    /// "Eat from a food store with a full bag" (<see cref="UserConfig.FixFullBagStoreEat"/>, <see cref="World.FullBagStoreEatFix"/>).
    /// </summary>
    internal static readonly WorldSwitch FullBagStoreEat = new(c => c.FixFullBagStoreEat, (c, on) => c.FixFullBagStoreEat = on,
        w => w.FullBagStoreEatFix, (w, on) => w.FullBagStoreEatFix = on);

    /// <summary>
    /// "Prosthetic unarmed damage bonus" (<see cref="UserConfig.FixLimbUnarmedDamage"/>, <see cref="World.LimbUnarmedDamageFix"/>).
    /// </summary>
    internal static readonly WorldSwitch LimbUnarmedDamage = new(c => c.FixLimbUnarmedDamage, (c, on) => c.FixLimbUnarmedDamage = on,
        w => w.LimbUnarmedDamageFix, (w, on) => w.LimbUnarmedDamageFix = on);

    /// <summary>
    /// "Removing a prosthetic leg doesn't knock you out" (<see cref="UserConfig.FixProstheticLegKo"/>, <see cref="World.ProstheticLegKoFix"/>).
    /// </summary>
    internal static readonly WorldSwitch ProstheticLegKo = new(c => c.FixProstheticLegKo, (c, on) => c.FixProstheticLegKo = on,
        w => w.ProstheticLegKoFix, (w, on) => w.ProstheticLegKoFix = on);

    /// <summary>
    /// "Player dogs play near their squad and obey Hold" (<see cref="UserConfig.FixDogPlayLeash"/>, <see cref="World.DogPlayLeashFix"/>).
    /// </summary>
    internal static readonly WorldSwitch DogPlayLeash = new(c => c.FixDogPlayLeash, (c, on) => c.FixDogPlayLeash = on,
        w => w.DogPlayLeashFix, (w, on) => w.DogPlayLeashFix = on);

    /// <summary>
    /// "Workers skip leftovers that don't fit" (<see cref="UserConfig.FixLeftoverSkip"/>, <see cref="World.LeftoverSkipFix"/>).
    /// </summary>
    internal static readonly WorldSwitch LeftoverSkip = new(c => c.FixLeftoverSkip, (c, on) => c.FixLeftoverSkip = on,
        w => w.LeftoverSkipFix, (w, on) => w.LeftoverSkipFix = on);

    /// <summary>
    /// "Town guards protect resident shops" (<see cref="UserConfig.FixTownProtectsShops"/>, <see cref="World.TownProtectsShopsFix"/>).
    /// </summary>
    internal static readonly WorldSwitch TownProtectsShops = new(c => c.FixTownProtectsShops, (c, on) => c.FixTownProtectsShops = on,
        w => w.TownProtectsShopsFix, (w, on) => w.TownProtectsShopsFix = on);

    /// <summary>
    /// "Raids wait outside outer gates" (<see cref="UserConfig.FixRaidGate"/>, <see cref="World.RaidGateFix"/>).
    /// </summary>
    internal static readonly WorldSwitch RaidGate = new(c => c.FixRaidGate, (c, on) => c.FixRaidGate = on,
        w => w.RaidGateFix, (w, on) => w.RaidGateFix = on);

    /// <summary>
    /// "Talk across shop counters" (<see cref="UserConfig.CounterTalk"/>, <see cref="World.CounterTalk"/>).
    /// </summary>
    internal static readonly WorldSwitch CounterTalk = new(c => c.CounterTalk, (c, on) => c.CounterTalk = on,
        w => w.CounterTalk, (w, on) => w.CounterTalk = on);

    /// <summary>
    /// "Animals eat severed limbs" (<see cref="UserConfig.AnimalsEatLimbs"/>, <see cref="World.AnimalsEatLimbs"/>).
    /// </summary>
    internal static readonly WorldSwitch AnimalsEatLimbs = new(c => c.AnimalsEatLimbs, (c, on) => c.AnimalsEatLimbs = on,
        w => w.AnimalsEatLimbs, (w, on) => w.AnimalsEatLimbs = on);

    /// <summary>
    /// "Friendly factions spare hired characters" (<see cref="UserConfig.FriendlyFactionsSpareHires"/>, <see cref="World.FriendlyFactionsSpareHires"/>).
    /// </summary>
    internal static readonly WorldSwitch FriendlyFactionsSpareHires = new(c => c.FriendlyFactionsSpareHires, (c, on) => c.FriendlyFactionsSpareHires = on,
        w => w.FriendlyFactionsSpareHires, (w, on) => w.FriendlyFactionsSpareHires = on);

    /// <summary>
    /// "Fuel generators only burn what wind can't cover" (<see cref="UserConfig.FuelGeneratorsCoverLoad"/>, <see cref="World.FuelGeneratorsCoverLoad"/>).
    /// </summary>
    internal static readonly WorldSwitch FuelGeneratorsCoverLoad = new(c => c.FuelGeneratorsCoverLoad, (c, on) => c.FuelGeneratorsCoverLoad = on,
        w => w.FuelGeneratorsCoverLoad, (w, on) => w.FuelGeneratorsCoverLoad = on);

    /// <summary>
    /// "Haulers carry full loads" (<see cref="UserConfig.FullHaulLoads"/>, <see cref="World.FullHaulLoads"/>).
    /// </summary>
    internal static readonly WorldSwitch FullHaulLoads = new(c => c.FullHaulLoads, (c, on) => c.FullHaulLoads = on,
        w => w.FullHaulLoads, (w, on) => w.FullHaulLoads = on);

    /// <summary>
    /// "Workers carry what no storage takes" (<see cref="UserConfig.CarryUnstoredOutput"/>, <see cref="World.CarryUnstoredOutput"/>).
    /// </summary>
    internal static readonly WorldSwitch CarryUnstoredOutput = new(c => c.CarryUnstoredOutput, (c, on) => c.CarryUnstoredOutput = on,
        w => w.CarryUnstoredOutput, (w, on) => w.CarryUnstoredOutput = on);

    /// <summary>
    /// "Copper drills" (<see cref="UserConfig.CopperDrills"/>, <see cref="World.CopperDrills"/>).
    /// </summary>
    internal static readonly WorldSwitch CopperDrills = new(c => c.CopperDrills, (c, on) => c.CopperDrills = on,
        w => w.CopperDrills, (w, on) => w.CopperDrills = on);

    /// <summary>
    /// "Stock town buildings" (<see cref="UserConfig.StockBuildings"/>, <see cref="World.StockBuildings"/>).
    /// </summary>
    internal static readonly WorldSwitch StockBuildings = new(c => c.StockBuildings, (c, on) => c.StockBuildings = on,
        w => w.StockBuildings, (w, on) => w.StockBuildings = on);

    /// <summary>
    /// "Trader backpacks in shops" (<see cref="UserConfig.TraderBackpacksInShops"/>, <see cref="World.TraderBackpacksInShops"/>).
    /// </summary>
    internal static readonly WorldSwitch TraderBackpacksInShops = new(c => c.TraderBackpacksInShops, (c, on) => c.TraderBackpacksInShops = on,
        w => w.TraderBackpacksInShops, (w, on) => w.TraderBackpacksInShops = on);

    /// <summary>
    /// The Advanced setting for retaining group speed in combat.
    /// </summary>
    internal static readonly WorldSwitch KeepGroupSpeedInCombat = new(c => c.KeepGroupSpeedInCombat, (c, on) => c.KeepGroupSpeedInCombat = on,
        w => w.KeepGroupSpeedInCombat, (w, on) => w.KeepGroupSpeedInCombat = on);

    /// <summary>
    /// "Loot into backpack" (<see cref="UserConfig.TakeIntoBackpack"/>, <see cref="World.TakeIntoBackpack"/>).
    /// </summary>
    internal static readonly WorldSwitch TakeIntoBackpack = new(c => c.TakeIntoBackpack, (c, on) => c.TakeIntoBackpack = on,
        w => w.TakeIntoBackpack, (w, on) => w.TakeIntoBackpack = on);

    /// <summary>
    /// "Drop from loot" (<see cref="UserConfig.DropFromLoot"/>, <see cref="World.DropFromLoot"/>).
    /// </summary>
    internal static readonly WorldSwitch DropFromLoot = new(c => c.DropFromLoot, (c, on) => c.DropFromLoot = on,
        w => w.DropFromLoot, (w, on) => w.DropFromLoot = on);

    /// <summary>
    /// "Item rotation" (<see cref="UserConfig.RotateItems"/>, <see cref="World.RotateItems"/>).
    /// </summary>
    internal static readonly WorldSwitch RotateItems = new(c => c.RotateItems, (c, on) => c.RotateItems = on,
        w => w.RotateItems, (w, on) => w.RotateItems = on);

    /// <summary>
    /// "luckyren Mode" (<see cref="UserConfig.LuckyrenMode"/>, <see cref="World.Luckyren"/>).
    /// </summary>
    internal static readonly WorldSwitch Luckyren = new(c => c.LuckyrenMode, (c, on) => c.LuckyrenMode = on,
        w => w.Luckyren, (w, on) => w.Luckyren = on);

    /// <summary>
    /// Every switch.
    /// </summary>
    internal static readonly WorldSwitch[] All =
    [
        BenchFacing, SeatBeds, BedNodes, WokenCarry, KidnapRescue, FollowerDefence, PrisonPose, CagedAnimals, BagSearch, CaptiveLeader,
        PickUpTheft, MissingMaterials, FetchAll, KeepMaterials, CoveredUpgrade, FreedSlaves, MedicsPerPatient,
        SleepersStay, RepairBeds, ResearchOrder, AnimalStayClose, AnimalBed, RelaxWithLeader, TalkOverStarter, RobotReply, FogmenPoles,
        FreedThanks, RegenerateMembersOnly, HungerFloor, ShopRestockClear,
        SlaveSale, StealthKoRetaliation, HungryRobotsEat, FullBagStoreEat, LimbUnarmedDamage, ProstheticLegKo, DogPlayLeash, LeftoverSkip, TownProtectsShops,
        RaidGate,
        CounterTalk,
        AnimalsEatLimbs, FriendlyFactionsSpareHires, FuelGeneratorsCoverLoad, KeepGroupSpeedInCombat,
        TakeIntoBackpack, DropFromLoot, RotateItems, FullHaulLoads,
        CarryUnstoredOutput, CopperDrills, StockBuildings, TraderBackpacksInShops, Luckyren,
    ];

    /// <summary>
    /// The switch's setting in <paramref name="config"/>.
    /// </summary>
    internal bool Setting(UserConfig config) => setting(config);

    /// <summary>
    /// Stores <paramref name="on"/> as the switch's setting in <paramref name="config"/>.
    /// </summary>
    internal void Store(UserConfig config, bool on) => store(config, on);

    /// <summary>
    /// The switch's value on <paramref name="world"/>.
    /// </summary>
    internal bool Value(World world) => value(world);

    /// <summary>
    /// Sets the switch on <paramref name="world"/>.
    /// </summary>
    internal void Set(World world, bool on) => set(world, on);

    /// <summary>
    /// Sets every switch on <paramref name="world"/> from <paramref name="config"/> (a new world).
    /// </summary>
    internal static void ApplyAll(UserConfig config, World world)
    {
        foreach (var s in All) s.Set(world, s.Setting(config));
    }

    /// <summary>
    /// Sets every switch on <paramref name="to"/> as it is on <paramref name="from"/> (the world a loaded save replaces).
    /// </summary>
    internal static void CopyAll(World from, World to)
    {
        foreach (var s in All) s.Set(to, s.Value(from));
    }
}
