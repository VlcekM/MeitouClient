using System.Globalization;
using System.Numerics;
using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Player;

namespace Meitou.Game.Building;

/// <summary>
/// Shared display rules and formatting for expiring multiplayer sites across the build window, building inspector and container inventory screens.
/// </summary>
static class SiteExpiry
{
    #region Constants

    /// <summary>
    /// Control name of the decay warning banner added to container windows in Faithful UI.
    /// </summary>
    internal const string ContainerBannerName = "DecayWarningBanner";

    /// <summary>
    /// Hours threshold shown for standalone camp items, one-off furniture and empty build plans.
    /// </summary>
    internal static int DecayHours => (int)SiteLifetime.DecayGameHours;

    #endregion

    #region Queries

    /// <summary>
    /// Whether expiry applies in this session (multiplayer server outside co-op).
    /// </summary>
    static bool Active(PlayerInterface player) =>
        player.Chat.OnServer && player.Session.CurrentSnapshot.Viewer.Mode != PlayerMode.SharedCoop;

    /// <summary>
    /// Whether <paramref name="building"/> is the kind of blueprint that decays after <see cref="DecayHours"/> in-game hours when placed
    /// standalone outside any building and outside any outpost on a multiplayer server.
    /// </summary>
    internal static bool ShowsBuildWarning(PlayerInterface player, BuildingBuildData building) =>
        Active(player) && SiteLifetime.IsExpiringKind(building, building.Id);

    /// <summary>
    /// The warning text shown above the build actions plate while holding a ghost that will decay standalone at <paramref name="position"/>,
    /// or null when it is inside a building, inside a player outpost, or not an expiring kind.
    /// </summary>
    internal static string? GhostWarning(PlayerInterface player, BuildingBuildData? building, Vector3 position, string? parent)
    {
        if (building is null || parent is not null || !ShowsBuildWarning(player, building)) return null;
        if (NearPlayerOutpost(player.Session.CurrentSnapshot, position, player.Viewer.Faction)) return null;

        return Loc.Tr("Will decay in {1,num} game hrs (outside building/outpost)", DecayHours);
    }

    /// <summary>
    /// Tooltip explaining the build-window decay warning row.
    /// </summary>
    internal static string BuildTooltip() =>
        Loc.Tr("Decays after {1,num} in-game hours if placed outside a building or outpost.", DecayHours);

    /// <summary>
    /// The inspector countdown line for <paramref name="site"/> on a multiplayer server, or null when the site has no active deadline.
    /// </summary>
    internal static PlayerInterface.HudLine? InspectorLine(PlayerInterface player, BuildingSnapshot? site)
    {
        if (!Active(player) || site is null) return null;

        var snapshot = player.Session.CurrentSnapshot;
        if (site.ExpiryGameHours > 0)
        {
            string left = FormatGameHours(site.ExpiryGameHours - snapshot.Clock.GameHours);
            string tip = site.Complete
                ? Loc.Tr("Decays in {1} of in-game time unless inside a building or outpost.", left)
                : Loc.Tr("Empty build plan expires in {1} of in-game time unless materials are delivered or building starts.", left);
            return new(Loc.Tr("Expires in:"), left, ValueColour: PlayerInterface.BadBrightColour, Tooltip: tip);
        }

        if (site.ExpiryUnixSeconds > 0)
        {
            long seconds = Math.Max(0, site.ExpiryUnixSeconds - DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            string left = FormatUnixSeconds(seconds);
            return new(Loc.Tr("Expires in:"), left, ValueColour: PlayerInterface.BadBrightColour,
                Tooltip: Loc.Tr("Removed when the timer reaches zero."));
        }

        return null;
    }

    /// <summary>
    /// The warning text and tooltip shown on a container's inventory screen when <paramref name="siteId"/> is decaying on a multiplayer server,
    /// or null when it has no active deadline.
    /// </summary>
    internal static (string Text, string Tooltip)? ContainerWarning(PlayerInterface player, string? siteId)
    {
        if (!Active(player) || string.IsNullOrEmpty(siteId)) return null;

        var snapshot = player.Session.CurrentSnapshot;
        var site = snapshot.Buildings.FirstOrDefault(s => s.Id == siteId);
        if (site is null) return null;

        if (site.ExpiryGameHours > 0)
        {
            string left = FormatGameHours(site.ExpiryGameHours - snapshot.Clock.GameHours);
            return (
                Loc.Tr("Decay warning: {1} left (in-game)", left),
                Loc.Tr("This container will decay in {1} of in-game time, along with anything inside.", left));
        }

        if (site.ExpiryUnixSeconds > 0)
        {
            long seconds = Math.Max(0, site.ExpiryUnixSeconds - DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            string left = FormatUnixSeconds(seconds);
            return (
                Loc.Tr("Decay warning: {1} left", left),
                Loc.Tr("Removed when the timer reaches zero."));
        }

        return null;
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Whether <paramref name="position"/> lies within outpost-join distance of <paramref name="faction"/>'s existing outposts or outpost buildings.
    /// </summary>
    static bool NearPlayerOutpost(WorldSnapshot snapshot, Vector3 position, int faction)
    {
        foreach (var outpost in snapshot.Outposts)
        {
            if (outpost.Owner != faction || outpost.Twin) continue;

            float dx = outpost.Position.X - position.X;
            float dz = outpost.Position.Z - position.Z;
            if (dx * dx + dz * dz <= ConstructionSystem.JoinTownRange * ConstructionSystem.JoinTownRange) return true;
        }

        foreach (var site in snapshot.Buildings)
        {
            if (site.Owner != faction || site.Town <= 0 || site.Carrier is not null || site.Hibernated) continue;
            if (Vector3.DistanceSquared(site.Position, position) < ConstructionSystem.JoinBuildingRange * ConstructionSystem.JoinBuildingRange)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Formats a remaining in-game hour countdown compactly (<c>71h 42m</c> or <c>42m</c>).
    /// </summary>
    static string FormatGameHours(double hoursLeft)
    {
        int totalMinutes = Math.Max(0, (int)Math.Ceiling(hoursLeft * 60.0));
        int hours = totalMinutes / 60;
        int minutes = totalMinutes % 60;
        return hours > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{hours}h {minutes:00}m")
            : string.Create(CultureInfo.InvariantCulture, $"{minutes}m");
    }

    /// <summary>
    /// Formats a remaining real-time countdown as <c>HH:MM:SS</c>.
    /// </summary>
    static string FormatUnixSeconds(long seconds) =>
        string.Create(CultureInfo.InvariantCulture, $"{seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}");

    #endregion
}
