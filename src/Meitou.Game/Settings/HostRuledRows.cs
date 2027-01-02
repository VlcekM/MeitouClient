namespace Meitou.Game.Settings;

/// <summary>
/// The settings rows a server decides for everyone who plays on it (docs/native-ui.md "Overridden by host"): the rows that set the world. While the
/// game plays on a server they show the server's own settings (<see cref="SettingsMenu.WorldConfig"/>). Its host and admins change them there and
/// then (<see cref="Multiplayer.ServerWorldSettings"/>), but for the few a running server cannot take; everyone else sees them greyed and tagged.
/// Rows are named by their labels, as the settings' other tables name them.
/// </summary>
static class HostRuledRows
{
    /// <summary>
    /// The tag of a row the server decides (English; translated where drawn).
    /// </summary>
    internal const string Tag = "Overridden by host";

    /// <summary>
    /// The host's tag of a row the server was given when it started (English; translated where drawn).
    /// </summary>
    const string SetAtStartTag = "Set when hosting starts";

    /// <summary>
    /// The dye choice's row, which shows the server's choice.
    /// </summary>
    const string DyeLabel = "Dye all colourable player gear";

    /// <summary>
    /// The rows a server is given when it starts: the faction's limits (it takes these from its character limits) and the dye choice
    /// (docs/replication.md "Server rules").
    /// </summary>
    static readonly HashSet<string> SetAtStart =
    [
        GamePages.MaxFactionSizeLabel, GamePages.MaxSquadSizeLabel, GamePages.MaxSquadsLabel, DyeLabel,
    ];

    /// <summary>
    /// The rows of the world settings the host changes while the server runs (<see cref="Host.WorldSettingAttribute"/>).
    /// </summary>
    static readonly HashSet<string> Live =
    [
        "Squad size multiplier", "Global population multiplier", "Town raid events: size", "Town raid events: frequency",
        "Town attacks frequency", "Dismemberment", "Auto save", "Auto save time (minutes)", "Fast zone hopping",
        "Raids as written", "Raids keep their progress", "Prisoners don't lead raids", "Guards stop passing bodies", "Guards give up lost suspects",
        "Release outside locked jails", "Turret gunners turn",
        "Weak punch reach", "Kick with an arm out", "Shots into buildings", "Gates stop shots", "Swamp turtle attacks", "Turret fire is a crime",
        "Bench facing", "Beds used as seats", "Sleepers lie along mod beds", "Carried squad mates are put down", "Kidnappers are fought",
        "Followers fight back", "Prisoners hold still", "Caged animals idle", "Bags in the inventory", "Pick-up thefts from the owner",
        "Builders name missing materials", "Builders fetch all they need", "Builders keep what they fetch", "Builders finish free upgrades",
        "Freed slaves stay free", "Medics share out patients", "Sleepers stay in bed", "Repair beds for skeletons", "Reorder research freely",
        "Animal bodyguards keep following", "Animals get out of bed to fight", "Squads relax with their leader", "Talk past ambient speech",
        "Hide robot replies from organics", "Fogmen share prisoner poles", "Rocks stay out of buildings",
        "Freed prisoners always thank you", "Regenerating squads keep survivors", "Steady slave hunger",
        "Shop restock clears all containers", "Slavers pay for slaves", "Failed stealth KO provokes retaliation", "Hive Queens can eat",
        "Eat from a food store with a full bag", "Prosthetic unarmed damage bonus", "Removing a prosthetic leg doesn't knock you out",
        "Player dogs play near their squad and obey Hold", "Workers skip leftovers that don't fit", "Raids wait outside outer gates",
        "Guards spare their own",
        "Attackers per target", "Harpoon limit", "Keep group speed in combat",
        "Squads keep their people", "Fights far away", "Healing far away", "Wild squads stay", "Knocked out stay", "Towns keep their schedule",
        "Towns change far away", "Production far away",
        "Decapitation", "Squad XP", "Others' XP", "Healing rate", GamePages.BedHealRateLabel, GamePages.BedrollHealRateLabel,
        "Animals pick up items", "Animals eat severed limbs",
        "Haulers carry full loads", "Workers carry what no storage takes", "Copper drills", "Research town buildings",
        "Talk across shop counters", "Drop from loot", "Item rotation", "Loot into backpack", "Dropped items kept", "luckyren Mode",
    ];

    /// <summary>
    /// Greys and tags the rows of <paramref name="rows"/> the server decides, while <paramref name="player"/>'s game plays on a server; else, and
    /// for its host the ones a running server takes, leaves them as they are. Called before a page's all switch is made, which then leaves the
    /// greyed rows alone.
    /// </summary>
    internal static void Apply(List<SettingsMenu.Entry> rows, PlayerInterface player)
    {
        if (!player.PlaysOnServer) return;

        for (int i = 0; i < rows.Count; i++) rows[i] = Ruled(rows[i], player);
    }

    /// <summary>
    /// <paramref name="row"/> greyed and tagged when the server decides it and <paramref name="player"/> may not change it now; else as it is.
    /// </summary>
    static SettingsMenu.Entry Ruled(SettingsMenu.Entry row, PlayerInterface player)
    {
        if (SetAtStart.Contains(row.Label))
        {
            var shown = Locked(row, StartTag(player));
            return row.Label == DyeLabel ? shown with { Choice = DyeChoice(shown.Choice!, player) } : shown;
        }

        bool live = Live.Contains(row.Label) || IsSkillXp(row);
        return live && player.ServerSettings?.MayChange != true ? Locked(row, Tag) : row;
    }

    /// <summary>
    /// The dye choice <paramref name="choice"/> showing the server's side.
    /// </summary>
    static SettingsMenu.Choice DyeChoice(SettingsMenu.Choice choice, PlayerInterface player) =>
        choice with { Current = () => (int)player.Session.CurrentSnapshot.Rules.DyeAllGear, Choose = _ => { } };

    /// <summary>
    /// Whether <paramref name="row"/> is a skill's own XP multiplier (named by the skill, so told by its key).
    /// </summary>
    static bool IsSkillXp(SettingsMenu.Entry row) => row.Raw is { } raw && SkillXp.Skills.Any(skill => SkillXp.Raw(skill.Stat) == raw);

    /// <summary>
    /// The tag of a row the server was given when it started, for its host or another player.
    /// </summary>
    internal static string StartTag(PlayerInterface player) => player.HostMenu.Connection?.IsHost == true ? SetAtStartTag : Tag;

    /// <summary>
    /// <paramref name="row"/> greyed and tagged with <paramref name="tag"/>: its switch and slider take no input, its drop-down offers nothing.
    /// </summary>
    internal static SettingsMenu.Entry Locked(SettingsMenu.Entry row, string tag) => row with
    {
        Locked = true,
        Tag = tag,
        TagHot = false,
        Choice = row.Choice is null ? null : row.Choice with { Disabled = _ => true },
    };
}
