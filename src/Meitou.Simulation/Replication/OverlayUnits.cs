namespace Meitou.Simulation.Replication;

/// <summary>
/// The units of the members a faction and a seat single a character out with (<see cref="SnapshotBucket.Faction"/> and
/// <see cref="SnapshotBucket.Seat"/>), written as absolute values: a replica starts the holder of a character's overlay from a snapshot with nothing and
/// gives it what the units say, and the composed character takes all of the table's members from it.
/// </summary>
internal static class OverlayUnits
{
    /// <summary>
    /// The faction's units: the two members only a faction's players differ in.
    /// </summary>
    public static readonly UnitTable Faction = new([FactionFlags()]);

    /// <summary>
    /// The seat's units: the faction's (the seat's faction is its viewer's) and the 31 seat members.
    /// </summary>
    public static readonly UnitTable Seat = new([FactionFlags(), SeatFlags(), .. Generic()]);

    /// <summary>
    /// The trader flag of a faction shop's human trader and the sleeper in the faction's building.
    /// </summary>
    static CharacterUnit FactionFlags() => CharacterUnit.Flags("FactionFlags",
    [
        new("IsTrader", static c => c.IsTrader, static (c, v) => c.IsTrader = v),
        new("InPlayerBuilding", static c => c.InPlayerBuilding, static (c, v) => c.InPlayerBuilding = v),
    ]);

    /// <summary>
    /// The boolean seat members as bits.
    /// </summary>
    static CharacterUnit SeatFlags() => CharacterUnit.Flags("SeatFlags",
    [
        new("Selected", static c => c.Selected, static (c, v) => c.Selected = v),
        new("FirstSelected", static c => c.FirstSelected, static (c, v) => c.FirstSelected = v),
        new("Inspected", static c => c.Inspected, static (c, v) => c.Inspected = v),
        new("KidnapVictim", static c => c.KidnapVictim, static (c, v) => c.KidnapVictim = v),
        new("ShacklesLocked", static c => c.ShacklesLocked, static (c, v) => c.ShacklesLocked = v),
        new("ShacklesOpen", static c => c.ShacklesOpen, static (c, v) => c.ShacklesOpen = v),
        new("CanBeShackled", static c => c.CanBeShackled, static (c, v) => c.CanBeShackled = v),
        new("CarriesShackles", static c => c.CarriesShackles, static (c, v) => c.CarriesShackles = v),
        new("HasMedkit", static c => c.HasMedkit, static (c, v) => c.HasMedkit = v),
        new("HasSplintKit", static c => c.HasSplintKit, static (c, v) => c.HasSplintKit = v),
        new("CanTalk", static c => c.CanTalk, static (c, v) => c.CanTalk = v),
        new("CanTalkAsCustomer", static c => c.CanTalkAsCustomer, static (c, v) => c.CanTalkAsCustomer = v),
        new("RegardsLeadFriendly", static c => c.RegardsLeadFriendly, static (c, v) => c.RegardsLeadFriendly = v),
    ]);

    /// <summary>
    /// The other seat members, each through the generic codec of its type.
    /// </summary>
    static CharacterUnit[] Generic() =>
    [
        CharacterUnit.Value("ShackleLevel", static c => c.ShackleLevel, static (c, v) => c.ShackleLevel = v),
        CharacterUnit.Value("Path", static c => c.Path, static (c, v) => c.Path = v),
        CharacterUnit.Value("PathExact", static c => c.PathExact, static (c, v) => c.PathExact = v),
        CharacterUnit.Value("Bounties", static c => c.Bounties, static (c, v) => c.Bounties = v),
        CharacterUnit.Value("Disguise", static c => c.Disguise, static (c, v) => c.Disguise = v),
        CharacterUnit.Value("Status", static c => c.Status, static (c, v) => c.Status = v),
        CharacterUnit.Value("Skills", static c => c.Skills, static (c, v) => c.Skills = v),
        CharacterUnit.Value("AllSkills", static c => c.AllSkills, static (c, v) => c.AllSkills = v),
        CharacterUnit.Value("SkillXpMultipliers", static c => c.SkillXpMultipliers, static (c, v) => c.SkillXpMultipliers = v),
        CharacterUnit.Value("HealthParts", static c => c.HealthParts, static (c, v) => c.HealthParts = v),
        CharacterUnit.Value("ClosedSlots", static c => c.ClosedSlots, static (c, v) => c.ClosedSlots = v),
        CharacterUnit.Reference("Hud", static c => c.Hud, static (c, v) => c.Hud = v),
        CharacterUnit.Value("Meters", static c => c.Meters, static (c, v) => c.Meters = v),
        CharacterUnit.Value("ModSkills", static c => c.ModSkills, static (c, v) => c.ModSkills = v),
        CharacterUnit.Value("Effects", static c => c.Effects, static (c, v) => c.Effects = v),
        CharacterUnit.Reference("ItemGrid", static c => c.ItemGrid, static (c, v) => c.ItemGrid = v),
        CharacterUnit.Value("StealthKoChance", static c => c.StealthKoChance, static (c, v) => c.StealthKoChance = v),
        CharacterUnit.Value("KidnapChance", static c => c.KidnapChance, static (c, v) => c.KidnapChance = v),
        CharacterUnit.Value("RangedLine", static c => c.RangedLine, static (c, v) => c.RangedLine = v),
        CharacterUnit.Value("BedRecoveryRate", static c => c.BedRecoveryRate, static (c, v) => c.BedRecoveryRate = v),
        CharacterUnit.Value("Activity", static c => c.Activity, static (c, v) => c.Activity = v),
    ];
}
