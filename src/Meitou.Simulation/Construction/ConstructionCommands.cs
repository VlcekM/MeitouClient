using System.Numerics;
using Meitou.Simulation.Player;

namespace Meitou.Simulation.Construction;

/// <summary>
/// One confirmed ghost: the BUILDING record, its absolute position, its rotation (tilt included), floor, parent building instance (null outdoors),
/// bounds size, and whether a parented attachment sits outside its parent (such as an exterior wall light snapped to a building's light node).
/// </summary>
public sealed record PlannedBuilding(string Record, Vector3 Position, Quaternion Rotation, int Floor = 0, string? Parent = null,
    Vector3 BoundsSize = default, bool Outside = false)
{
    /// <summary>
    /// Spawns the building as a destroyed ruin when placed through the level editor (<see cref="DebugPlacePlayerBuildings"/>).
    /// </summary>
    public bool Destroyed { get; init; }

    /// <summary>
    /// Assigns ownership to the nearest static town's faction and skips player outpost creation and refit (<see cref="DebugPlacePlayerBuildings"/>).
    /// </summary>
    public bool TownOwned { get; init; }

    /// <summary>
    /// The signature before <c>Outside</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public PlannedBuilding(string record, Vector3 position, Quaternion rotation, int floor, string? parent, Vector3 boundsSize)
        : this(record, position, rotation, floor, parent, boundsSize, false)
    {
    }

    /// <summary>
    /// The signature before <c>Outside</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public void Deconstruct(
        out string record, out Vector3 position, out Quaternion rotation, out int floor, out string? parent, out Vector3 boundsSize)
    {
        record = Record;
        position = Position;
        rotation = Rotation;
        floor = Floor;
        parent = Parent;
        boundsSize = BoundsSize;
    }
}

/// <summary>
/// Build mode's Confirm: creates a site per plan, in order, for the player faction (docs/simulation.md "Buildings"). A plan failing the data rules is
/// dropped with a message.
/// </summary>
public sealed record PlaceBuildings(IReadOnlyList<PlannedBuilding> Plans) : SimCommand
{
    /// <summary>
    /// Build mode's request number. Zero for direct orders, which authorize the current fee.
    /// </summary>
    public long QuoteRequest { get; init; }

    /// <summary>
    /// The cost accepted in build mode. The server prices the batch again before charging.
    /// </summary>
    public OutpostQuote? Accepted { get; init; }
}

/// <summary>
/// A private price for one build queue. Daily is the clan's resulting total for all active outposts.
/// </summary>
public sealed record OutpostQuote(long Request, int Added, long Fee, long Daily);

/// <summary>
/// Player orders 2 Build / 95 Repair: the characters (the selection when empty) deliver what they carry to <see cref="Site"/> and work it.
/// </summary>
public sealed record BuildOrder(IReadOnlyList<CharacterId> Characters, string Site, bool Repair = false) : OrderCommand;

/// <summary>
/// Player order 96 Dismantle: the characters work <see cref="Site"/> down to 0, then it is removed with the refund.
/// </summary>
public sealed record DismantleOrder(IReadOnlyList<CharacterId> Characters, string Site) : OrderCommand;

/// <summary>
/// The selection panel's Dismantle once confirmed (<c>Building::confirmDismantle</c>): the player's site is dismantled at once, its
/// furniture destroyed. For a piece of the camp round a home in the player's own town, that whole camp goes
/// (<see cref="Population.PopulationSystem.DismantleCamp"/>).
/// </summary>
public sealed record ConfirmDismantle(string Site) : SimCommand;

/// <summary>
/// Removes a site with nothing delivered at once (engine); a site with deliveries needs <see cref="DismantleOrder"/>.
/// </summary>
public sealed record CancelSite(string Site) : SimCommand;

/// <summary>
/// The site's <c>pause</c> flag: auto-jobs skip a paused site.
/// </summary>
public sealed record PauseSite(string Site, bool Paused) : SimCommand;

/// <summary>
/// The panel's Rename on a building the player built: its <see cref="BuildSite.CustomName"/> becomes <see cref="Name"/> (trimmed, at most
/// <see cref="MaxLength"/> characters, control characters dropped); a blank or null name gives back the record's name. Engine setting, not in the
/// original.
/// </summary>
public sealed record RenameSite(string Site, string? Name) : SimCommand
{
    /// <summary>
    /// The most characters a custom name keeps.
    /// </summary>
    public const int MaxLength = 40;

    /// <summary>
    /// <paramref name="name"/> as a building keeps it: control characters dropped, trimmed, cut to <see cref="MaxLength"/>; null when blank.
    /// </summary>
    public static string? Clean(string? name)
    {
        if (name is null) return null;

        string kept = new string([.. name.Where(c => !char.IsControl(c))]).Trim();
        if (kept.Length > MaxLength) kept = kept[..MaxLength].TrimEnd();

        return kept.Length > 0 ? kept : null;
    }
}

/// <summary>
/// The panel's [UPGRADE]: the site becomes its record's <c>upgrades to</c> BUILDING in place and is built up to it (<see cref="BuildingUpgrades"/>).
/// </summary>
public sealed record UpgradeSite(string Site) : SimCommand;

/// <summary>
/// The panel's [DOWNGRADE] on an unfinished upgrade: the site goes back to the BUILDING that upgrades to it (<see cref="BuildingUpgrades"/>).
/// </summary>
public sealed record DowngradeSite(string Site) : SimCommand;

/// <summary>
/// The panel's Open to public toggle on a building of the player's: a site's <see cref="BuildSite.Public"/>, else an owned town building's flag in
/// the fixtures.
/// </summary>
public sealed record SetBuildingPublic(string Building, bool Public) : SimCommand;

/// <summary>
/// The panel's Access toggle on a production building or storage of the player's: its <see cref="BuildSite.PublicUse"/> (Meitou's, not in the
/// original).
/// </summary>
public sealed record SetSitePublicUse(string Site, bool PublicUse) : SimCommand;

/// <summary>
/// Which access property on a building, storage, crafting station, or shop counter <see cref="SetSiteAccessTier"/> updates.
/// </summary>
public enum AccessTarget : byte
{
    /// <summary>
    /// Building entry privacy (<see cref="BuildSite.EntryAccess"/> or owned town building).
    /// </summary>
    Entry = 0,

    /// <summary>
    /// Storage / crafting station usage privacy (<see cref="BuildSite.UseAccess"/>).
    /// </summary>
    Use = 1,

    /// <summary>
    /// Shop counter trade privacy (<see cref="BuildSite.TradeAccess"/>).
    /// </summary>
    Trade = 2,
}

/// <summary>
/// Sets the four-tier privacy level (<see cref="Data.Gameplay.AccessTier"/>: Private, Ally, Coalition, Public) on a player-owned building, storage,
/// crafting station, or shop counter.
/// </summary>
public sealed record SetSiteAccessTier(string Site, AccessTarget Target, Data.Gameplay.AccessTier Tier) : SimCommand;

/// <summary>
/// Build mode closed (<c>FUN_1404d1870</c>: Confirm, Esc and the end of a commit): the town of the player's faction nearest the camera's focus has its
/// level recalculated (<see cref="Population.PopulationSystem"/>).
/// </summary>
public sealed record BuildModeClosed : SimCommand;

/// <summary>
/// The town panel's name box accepted (<c>FUN_140722d60</c>): the player's outpost <see cref="Town"/> is renamed (no uniqueness test; an empty name
/// is ignored, engine choice).
/// </summary>
public sealed record RenameTown(int Town, string Name) : SimCommand
{
    /// <summary>
    /// The most characters a town name keeps: the original's name box (<c>OutpostNameEditBox</c> in <c>Kenshi_MainPanel.layout</c>) sets no
    /// <c>MaxTextLength</c>, so MyGUI's default holds.
    /// </summary>
    public const int MaxLength = 2048;

    /// <summary>
    /// <paramref name="name"/> as a town keeps it, what the single-line box can type: control characters dropped, cut to <see cref="MaxLength"/>.
    /// </summary>
    public static string Clean(string name)
    {
        string kept = new([.. name.Where(c => !char.IsControl(c))]);
        return kept.Length > MaxLength ? kept[..MaxLength] : kept;
    }
}

/// <summary>
/// The town panel's Open to public tick on the player's outpost <see cref="Town"/> (<see cref="PlayerTown.Public"/>).
/// </summary>
public sealed record SetTownPublic(int Town, bool Public) : SimCommand;

/// <summary>
/// Sets whether everyone or only allied factions can see the player's outpost <see cref="Town"/> and its shop counter orders in multiplayer
/// trading (<see cref="PlayerTown.TradeVisibility"/>).
/// </summary>
public sealed record SetTownTradeVisibility(int Town, OutpostTradeVisibility Visibility) : SimCommand;

/// <summary>
/// Sets whether allied factions may build inside the player's outpost <see cref="Town"/> in multiplayer (<see cref="PlayerTown.AllyBuildAccess"/>).
/// </summary>
public sealed record SetTownAllyBuildAccess(int Town, OutpostBuildAccess Access) : SimCommand;


/// <summary>
/// Moves an already-placed player building or furniture piece in build mode (Meitou UI): updates its world transform, floor, parent and outside
/// flag in place while keeping its construction progress, machine inventory, locks and occupants intact.
/// </summary>
public sealed record MoveBuilding(string Site, Vector3 Position, Quaternion Rotation, int Floor = 0, string? Parent = null,
    bool Outside = false) : SimCommand;

/// <summary>
/// Level editor's move of any non-level site (including town-owned, other-faction or ruined sites placed in the editor, bypassing road-block and
/// ownership checks).
/// </summary>
public sealed record DebugMoveBuilding(string Site, Vector3 Position, Quaternion Rotation, int Floor = 0, string? Parent = null,
    bool Outside = false) : SimCommand;

/// <summary>
/// Level editor's Confirm inside a player outpost or player-owned building (docs/game/level-editor.md): creates each plan as an already-complete
/// player-owned site without research, material or town-block checks and without sending builders.
/// </summary>
public sealed record DebugPlacePlayerBuildings(IReadOnlyList<PlannedBuilding> Plans) : SimCommand;

/// <summary>
/// Level editor's right-click clear on a player-built site (docs/game/level-editor.md): removes the site and its mounted/interior children at once
/// without a material refund.
/// </summary>
public sealed record DebugRemovePlayerBuilding(string Site) : SimCommand;
