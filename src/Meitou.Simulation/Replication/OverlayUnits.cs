using Meitou.Data.Characters;

namespace Meitou.Simulation.Replication;

/// <summary>
/// The units of the members a faction and a seat single a character out with (<see cref="SnapshotBucket.Faction"/> and
/// <see cref="SnapshotBucket.Seat"/>), written as absolute values: a replica starts the holder of a character's overlay from a snapshot with nothing and
/// gives it what the units say, and the composed character takes all of the table's members from it. The seat members that depend on the character and
/// the faction only, not on the seat (the panels of a selected or inspected character), are the faction's <see cref="Details"/>, sent once for all its
/// seats.
/// </summary>
internal static class OverlayUnits
{
    /// <summary>
    /// The faction's units: the flags and optional local hidden-slots appearance that only a faction's players differ in.
    /// </summary>
    public static readonly UnitTable Faction = new([FactionFlags(), OwnAppearanceUnit()]);

    /// <summary>
    /// The seat's units: the faction's (the seat's faction is its viewer's) and the seat members of the seat's own: selection, the shown character's
    /// shackle, kit and activity lines, its inventory window, and the talk, knock-out and kidnap facts.
    /// </summary>
    public static readonly UnitTable Seat = new([FactionFlags(), OwnAppearanceUnit(), SeatFlags(), .. SeatMembers()]);

    /// <summary>
    /// The details of a character a seat of the faction selects or inspects: the seat members the character and the faction decide (skills, HUD,
    /// health, bounties, disguise, status, path, the ranged line and the bed). A replica takes them for the characters its seat selected or inspected.
    /// </summary>
    public static readonly UnitTable Details = new([DetailFlags(), .. DetailMembers(), .. HudUnits.All()], Frequent);

    /// <summary>
    /// Keep path and live vitals apart from the selection's skill and tooltip lists.
    /// </summary>
    static bool Frequent(string name) => name is "Path" or "PathExact" or "Status" or "Meters" or "RangedLine" or "Hud" or "HudTips";

    /// <summary>
    /// The trader flag of a faction shop's human trader, the sleeper in the faction's building and the NPC fighting one of the faction's characters.
    /// </summary>
    static CharacterUnit FactionFlags() => CharacterUnit.Flags("FactionFlags",
    [
        new("IsTrader", static c => c.IsTrader, static (c, v) => c.IsTrader = v),
        new("InPlayerBuilding", static c => c.InPlayerBuilding, static (c, v) => c.InPlayerBuilding = v),
        new("FightsPlayer", static c => c.FightsPlayer, static (c, v) => c.FightsPlayer = v),
    ]);

    /// <summary>
    /// The viewer's hidden-slots look (<see cref="CharacterSnapshot.OwnAppearance"/>), sent only when visibility depends on the viewer.
    /// </summary>
    static CharacterUnit OwnAppearanceUnit() =>
        PublicUnits.AppearanceUnit("OwnAppearance", static c => c.OwnAppearance, static (c, v) => c.OwnAppearance = v);

    /// <summary>
    /// The boolean seat members of the seat's own as bits.
    /// </summary>
    static CharacterUnit SeatFlags() => CharacterUnit.Flags("SeatFlags",
    [
        new("Selected", static c => c.Selected, static (c, v) => c.Selected = v),
        new("FirstSelected", static c => c.FirstSelected, static (c, v) => c.FirstSelected = v),
        new("Inspected", static c => c.Inspected, static (c, v) => c.Inspected = v),
        new("ShacklesLocked", static c => c.ShacklesLocked, static (c, v) => c.ShacklesLocked = v),
        new("ShacklesOpen", static c => c.ShacklesOpen, static (c, v) => c.ShacklesOpen = v),
        new("CanBeShackled", static c => c.CanBeShackled, static (c, v) => c.CanBeShackled = v),
        new("CarriesShackles", static c => c.CarriesShackles, static (c, v) => c.CarriesShackles = v),
        new("HasMedkit", static c => c.HasMedkit, static (c, v) => c.HasMedkit = v),
        new("HasSplintKit", static c => c.HasSplintKit, static (c, v) => c.HasSplintKit = v),
        new("CanTalk", static c => c.CanTalk, static (c, v) => c.CanTalk = v),
        new("CanTalkAsCustomer", static c => c.CanTalkAsCustomer, static (c, v) => c.CanTalkAsCustomer = v),
        new("RegardsLeadFriendly", static c => c.RegardsLeadFriendly, static (c, v) => c.RegardsLeadFriendly = v),
        new("BossImmune", static c => c.BossImmune, static (c, v) => c.BossImmune = v),
    ]);

    /// <summary>
    /// The seat's own members that are not flags, each through the generic codec of its type.
    /// </summary>
    static CharacterUnit[] SeatMembers() =>
    [
        CharacterUnit.Value("ShackleLevel", static c => c.ShackleLevel, static (c, v) => c.ShackleLevel = v, static c => c.ShackleLevel == 0),
        CharacterUnit.Value("ClosedSlots", static c => c.ClosedSlots, static (c, v) => c.ClosedSlots = v, static c => c.ClosedSlots.Count == 0,
            static (a, b) => ReferenceEquals(a.ClosedSlots, b.ClosedSlots)),
        CharacterUnit.Value("HiddenSlots", static c => c.HiddenSlots, static (c, v) => c.HiddenSlots = v, static c => c.HiddenSlots.Count == 0,
            static (a, b) => ReferenceEquals(a.HiddenSlots, b.HiddenSlots)),
        CharacterUnit.Value("HeadgearHair", static c => c.HeadgearHair, static (c, v) => c.HeadgearHair = v,
            static c => c.HeadgearHair == HeadgearHairMode.Default),
        CharacterUnit.Reference("ItemGrid", static c => c.ItemGrid, static (c, v) => c.ItemGrid = v),
        CharacterUnit.Value("StealthKoChance", static c => c.StealthKoChance, static (c, v) => c.StealthKoChance = v,
            static c => c.StealthKoChance is null),
        CharacterUnit.Value("KidnapChance", static c => c.KidnapChance, static (c, v) => c.KidnapChance = v, static c => c.KidnapChance is null),
        CharacterUnit.Value("Activity", static c => c.Activity, static (c, v) => c.Activity = v, static c => c.Activity is null,
            static (a, b) => ReferenceEquals(a.Activity, b.Activity)),
    ];

    /// <summary>
    /// The boolean detail members as bits.
    /// </summary>
    static CharacterUnit DetailFlags() => CharacterUnit.Flags("DetailFlags",
    [
        new("KidnapVictim", static c => c.KidnapVictim, static (c, v) => c.KidnapVictim = v),
    ]);

    /// <summary>
    /// The detail members that are not flags and not the HUD (<see cref="HudUnits"/>), each through the generic codec of its type.
    /// </summary>
    static CharacterUnit[] DetailMembers() =>
    [
        CharacterUnit.Value("Path", static c => c.Path, static (c, v) => c.Path = v, static c => c.Path.Count == 0,
            static (a, b) => ReferenceEquals(a.Path, b.Path)),
        CharacterUnit.Value("PathExact", static c => c.PathExact, static (c, v) => c.PathExact = v, static c => c.PathExact == int.MaxValue),
        ElementUnits.Of("Bounties", static c => c.Bounties, static (c, v) => c.Bounties = v),
        CharacterUnit.Value("Disguise", static c => c.Disguise, static (c, v) => c.Disguise = v, static c => c.Disguise is null, SameDisguise),
        CharacterUnit.Value("Status", static c => c.Status, static (c, v) => c.Status = v, static c => c.Status is null,
            static (a, b) => a.Status == b.Status),
        ElementUnits.Of("AllSkills", static c => c.AllSkills, static (c, v) => c.AllSkills = v),
        ElementUnits.Of("StoredSkills", static c => c.StoredSkills, static (c, v) => c.StoredSkills = v),
        CharacterUnit.Value("SkillXpMultipliers", static c => c.SkillXpMultipliers, static (c, v) => c.SkillXpMultipliers = v,
            static c => c.SkillXpMultipliers.Count == 0, static (a, b) => ReferenceEquals(a.SkillXpMultipliers, b.SkillXpMultipliers)),
        ElementUnits.Of("HealthParts", static c => c.HealthParts, static (c, v) => c.HealthParts = v, patchRows: true),
        CharacterUnit.Value("Meters", static c => c.Meters, static (c, v) => c.Meters = v, static c => c.Meters.Count == 0,
            static (a, b) => ReferenceEquals(a.Meters, b.Meters)),
        CharacterUnit.Value("ModSkills", static c => c.ModSkills, static (c, v) => c.ModSkills = v, static c => c.ModSkills.Count == 0,
            static (a, b) => ReferenceEquals(a.ModSkills, b.ModSkills)),
        CharacterUnit.Value("Effects", static c => c.Effects, static (c, v) => c.Effects = v, static c => c.Effects.Count == 0,
            static (a, b) => ReferenceEquals(a.Effects, b.Effects)),
        CharacterUnit.Value("RangedLine", static c => c.RangedLine, static (c, v) => c.RangedLine = v, static c => c.RangedLine is null,
            SameRangedLine),
        CharacterUnit.Value("BedRecoveryRate", static c => c.BedRecoveryRate, static (c, v) => c.BedRecoveryRate = v,
            static c => c.BedRecoveryRate is null),
    ];

    /// <summary>
    /// Bit-exact equality for <see cref="CharacterSnapshot.Disguise"/> (distinguishing -0f from +0f).
    /// </summary>
    static bool SameDisguise(CharacterSnapshot a, CharacterSnapshot b) =>
        a.Disguise == b.Disguise
        && (a.Disguise is not { } da
            || BitConverter.SingleToInt32Bits(da.Level) == BitConverter.SingleToInt32Bits(b.Disguise!.Value.Level)
            && BitConverter.SingleToInt32Bits(da.Blown) == BitConverter.SingleToInt32Bits(b.Disguise.Value.Blown));

    /// <summary>
    /// Bit-exact equality for <see cref="CharacterSnapshot.RangedLine"/> (distinguishing -0f from +0f).
    /// </summary>
    static bool SameRangedLine(CharacterSnapshot a, CharacterSnapshot b) =>
        a.RangedLine == b.RangedLine
        && (a.RangedLine is not { } ra
            || BitConverter.SingleToInt32Bits(ra.ReloadLeft) == BitConverter.SingleToInt32Bits(b.RangedLine!.Value.ReloadLeft));
}
