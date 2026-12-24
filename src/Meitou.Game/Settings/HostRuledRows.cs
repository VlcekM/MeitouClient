using Meitou.Simulation.Session;

namespace Meitou.Game.Settings;

/// <summary>
/// The settings rows a server decides for everyone who plays on it (docs/native-ui.md "Overridden by host"): the rows that set the world, which
/// on a server's client is the server's own (it was made from the host's settings when the server started, and no client's settings reach it).
/// While the game plays on a server each is greyed and tagged "Overridden by host"; a switch the world rules carry (<see cref="WorldRules"/>)
/// shows the server's side, the others keep showing the player's own, which other games use. Rows are named by their labels, as the settings'
/// other tables name them.
/// </summary>
static class HostRuledRows
{
    /// <summary>
    /// The tag of a row the server decides (English; translated where drawn).
    /// </summary>
    internal const string Tag = "Overridden by host";

    /// <summary>
    /// The switches the world rules carry, with the server's side of each.
    /// </summary>
    static readonly Dictionary<string, Func<WorldRules, bool>> Carried = new()
    {
        ["Bench facing"] = r => r.BenchFacingFix,
        ["Beds used as seats"] = r => r.SeatBedFix,
        ["Sleepers lie along mod beds"] = r => r.BedNodeFix,
        ["Carried squad mates are put down"] = r => r.WokenCarryFix,
        ["Kidnappers are fought"] = r => r.KidnapRescueFix,
        ["Followers fight back"] = r => r.FollowerDefenceFix,
        ["Prisoners hold still"] = r => r.PrisonPoseFix,
        ["Caged animals idle"] = r => r.CagedAnimalFix,
        ["Bags in the inventory"] = r => r.BagSearchFix,
        ["Pick-up thefts from the owner"] = r => r.PickUpTheftFix,
        ["Builders name missing materials"] = r => r.MissingMaterialsFix,
        ["Builders fetch all they need"] = r => r.FetchAllFix,
        ["Builders keep what they fetch"] = r => r.KeepMaterialsFix,
        ["Builders finish free upgrades"] = r => r.CoveredUpgradeFix,
        ["Freed slaves stay free"] = r => r.FreedSlaveFix,
        ["Sleepers stay in bed"] = r => r.SleepersStayFix,
        ["Repair beds for skeletons"] = r => r.RepairBedsFix,
        ["Reorder research freely"] = r => r.ResearchOrderFix,
        ["Animal bodyguards keep following"] = r => r.AnimalStayCloseFix,
        ["Animals get out of bed to fight"] = r => r.AnimalBedFix,
        ["Squads relax with their leader"] = r => r.RelaxWithLeaderFix,
        ["Talk past ambient speech"] = r => r.TalkOverStarterFix,
        ["Freed prisoners always thank you"] = r => r.FreedThanksFix,
        ["Steady slave hunger"] = r => r.HungerFloorFix,
        ["Animals eat severed limbs"] = r => r.AnimalsEatLimbs,
        ["Haulers carry full loads"] = r => r.FullHaulLoads,
        ["Workers carry what no storage takes"] = r => r.CarryUnstoredOutput,
        ["Copper drills"] = r => r.CopperDrills,
        ["Research town buildings"] = r => r.StockBuildings,
        ["Talk across shop counters"] = r => r.CounterTalk,
        ["Keep group speed in combat"] = r => r.KeepGroupSpeedInCombat,
        ["Drop from loot"] = r => r.DropFromLoot,
        ["Item rotation"] = r => r.RotateItems,
        ["Loot into backpack"] = r => r.TakeIntoBackpack,
        ["luckyren Mode"] = r => r.Luckyren,
    };

    /// <summary>
    /// The choices the world rules carry, with the server's selected index for each.
    /// </summary>
    static readonly Dictionary<string, Func<WorldRules, int>> CarriedChoices = new()
    {
        ["Dye all colourable player gear"] = r => (int)r.DyeAllGear,
    };

    /// <summary>
    /// The rows of the server's world whose value no client is told: the Gameplay page's multipliers, attacks, dismemberment, autosave and zone
    /// hopping; the fixes and changes inside the simulation's systems; the offscreen world; the body rates and the faction's limits (a server
    /// takes these from its character limits, docs/replication.md "Server rules").
    /// </summary>
    static readonly HashSet<string> Kept =
    [
        "Squad size multiplier", "Global population multiplier", "Town raid events: size", "Town raid events: frequency",
        "Town attacks frequency", "Dismemberment", "Auto save", "Auto save time (minutes)", "Fast zone hopping",
        "Raids as written", "Raids keep their progress", "Guards stop passing bodies", "Guards give up lost suspects",
        "Release outside locked jails", "Turret gunners turn",
        "Weak punch reach", "Kick with an arm out", "Shots into buildings", "Gates stop shots", "Swamp turtle attacks", "Turret fire is a crime",
        "Shop restock clears all containers", "Slavers pay for slaves", "Failed stealth KO provokes retaliation", "Hive Queens can eat",
        "Eat from a food store with a full bag",
        "Guards spare their own",
        "Attackers per target", "Harpoon limit",
        "Squads keep their people", "Fights far away", "Healing far away", "Wild squads stay", "Knocked out stay", "Towns keep their schedule",
        "Towns change far away", "Production far away",
        "Decapitation", "Squad XP", "Others' XP", "Healing rate", "Max faction size", "Max squad size", "Max squads", "Animals pick up items",
        "Dropped items kept",
    ];

    /// <summary>
    /// Greys and tags the rows of <paramref name="rows"/> the server decides, while <paramref name="player"/>'s game plays on a server; else
    /// leaves them as they are. Called before a page's all switch is made, which then leaves these rows alone.
    /// </summary>
    internal static void Apply(List<SettingsMenu.Entry> rows, PlayerInterface player)
    {
        if (!player.PlaysOnServer) return;

        var rules = player.Session.CurrentSnapshot.Rules;
        for (int i = 0; i < rows.Count; i++) rows[i] = Ruled(rows[i], rules);
    }

    /// <summary>
    /// <paramref name="row"/> greyed and tagged when the server decides it (a carried switch showing the server's side); else as it is.
    /// </summary>
    static SettingsMenu.Entry Ruled(SettingsMenu.Entry row, WorldRules rules)
    {
        if (row.Toggle is { } carried && Carried.TryGetValue(row.Label, out var side))
            return Locked(row) with { Toggle = carried with { Get = () => side(rules), Set = _ => { } } };

        if (row.Choice is { } choice && CarriedChoices.TryGetValue(row.Label, out var pick))
            return Locked(row) with { Choice = choice with { Current = () => pick(rules), Choose = _ => { }, Disabled = _ => true } };

        return Kept.Contains(row.Label) || IsSkillXp(row) ? Locked(row) : row;
    }

    /// <summary>
    /// Whether <paramref name="row"/> is a skill's own XP multiplier (named by the skill, so told by its key).
    /// </summary>
    static bool IsSkillXp(SettingsMenu.Entry row) => row.Raw is { } raw && SkillXp.Skills.Any(skill => SkillXp.Raw(skill.Stat) == raw);

    /// <summary>
    /// <paramref name="row"/> greyed and tagged: its switch and slider take no input, its drop-down offers nothing.
    /// </summary>
    internal static SettingsMenu.Entry Locked(SettingsMenu.Entry row) => row with
    {
        Locked = true,
        Tag = Tag,
        TagHot = false,
        Choice = row.Choice is null ? null : row.Choice with { Disabled = _ => true },
    };
}
