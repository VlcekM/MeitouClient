using Meitou.Data.Gameplay.Construction;

namespace Meitou.Simulation.Construction;

/// <summary>
/// Deadlines for expiring player sites on multiplayer servers (disabled in co-op). Claims, work and material deliveries are evaluated against the
/// current owner and site before removal.
/// </summary>
static class SiteLifetime
{
    /// <summary>
    /// BUILDING record id of the Campfire.
    /// </summary>
    internal const string CampfireRecord = "16848-nodes_otto1.mod";

    /// <summary>
    /// BUILDING record id of the Camp Bed.
    /// </summary>
    internal const string CampBedRecord = "16845-nodes_otto1.mod";

    /// <summary>
    /// The <c>building category</c> value for camping structures.
    /// </summary>
    internal const string CampingCategory = "CAMPING";

    /// <summary>
    /// In-game hours before standalone camp items, one-off furniture and unstarted build plans expire on multiplayer servers.
    /// </summary>
    internal const double DecayGameHours = 72;

    /// <summary>
    /// Real days a dissolved clan's ruined buildings remain claimable before removal begins.
    /// </summary>
    internal const int RuinGraceDays = 3;

    /// <summary>
    /// Both deadline channels returned by <see cref="Evaluate"/>; zero means none.
    /// </summary>
    internal readonly record struct Deadlines(long UnixSeconds, double GameHours, bool Abandoned);

    /// <summary>
    /// Whether <paramref name="record"/> is a temporary camp structure (Campfire or Camp Bed).
    /// </summary>
    internal static bool IsTemporaryCamp(string record) => record is CampfireRecord or CampBedRecord;

    /// <summary>
    /// Whether a building blueprint is the kind that decays after <see cref="DecayGameHours"/> in-game hours when placed standalone outside any
    /// building and outside any outpost.
    /// </summary>
    internal static bool IsExpiringKind(BuildingBuildData? data, string record) =>
        IsTemporaryCamp(record)
        || data is { CreatesPlayerTown: false, LinksTogether: false }
            && (data.Category == CampingCategory || data.IsInteriorFurniture || data.IsExteriorFurniture);

    /// <summary>
    /// Whether <paramref name="site"/> is a standalone camp item or one-off furniture piece outside any building and outside any outpost.
    /// </summary>
    internal static bool IsOneOffFurniture(BuildSite site, BuildingBuildData? data) =>
        site.Container is null
        && site.WallParent is null
        && site.Town == 0
        && IsExpiringKind(data, site.Record);

    /// <summary>
    /// Whether <paramref name="site"/> is a meaningful structure that keeps its outpost alive. Partially built structures, active
    /// upgrades/dismantles, ruins, level/town-built placements, completed non-camp buildings and unexpired non-camp plans all count.
    /// </summary>
    internal static bool IsMeaningful(BuildSite site, long now, double gameHours)
    {
        if (site.LevelPlacement is not null || site.TownBuilt) return true;
        if (site.Destroyed || site.Upgrading || site.Dismantling) return true;
        if (IsTemporaryCamp(site.Record)) return false;
        if (site.Complete || site.Progress > 0 || site.Deliverable > 0) return true;

        bool unixAlive = site.ExpiryUnixSeconds == 0 || site.ExpiryUnixSeconds > now;
        bool hoursAlive = site.ExpiryGameHours <= 0 || site.ExpiryGameHours > gameHours;
        return unixAlive && hoursAlive;
    }

    /// <summary>
    /// Evaluates the site's expiry deadlines. Standalone camp items, one-off furniture and empty plans expire after <see cref="DecayGameHours"/>
    /// in-game hours; dissolved clan ruins keep a real-time claim grace period of <see cref="RuinGraceDays"/> days.
    /// </summary>
    internal static Deadlines Evaluate(World world, BuildSite site, BuildingBuildData? data, long now, double gameHours)
    {
        if (world.Players.Mode == Player.PlayerMode.SharedCoop) return default;
        if (site.LevelPlacement is not null || site.TownBuilt || site.WallParent is not null) return default;
        if (site.Carried is not null || site.Hibernated) return new(site.ExpiryUnixSeconds, site.ExpiryGameHours, false);

        bool oneOff = IsOneOffFurniture(site, data);
        if (!oneOff && !site.Complete && (site.Progress > 0 || site.Deliverable > 0)) return default;
        if (world.Players.Of(site.Owner) is not { } faction) return default;

        if (faction.Dissolved && site.Destroyed)
        {
            if (faction.DissolvedUtc == 0) faction.DissolvedUtc = now;

            return new(faction.DissolvedUtc + RuinGraceDays * TimeSpan.SecondsPerDay, 0, true);
        }

        if (site.Destroyed) return default;
        if (oneOff) return new(0, ExistingOrNewHours(site, gameHours, DecayGameHours), false);
        if (site.Complete || site.Upgrading || site.Dismantling) return default;

        return new(0, ExistingOrNewHours(site, gameHours, DecayGameHours), false);
    }

    /// <summary>
    /// Initialize the in-game hour deadline only on first observation, including sites migrated from older saves.
    /// </summary>
    static double ExistingOrNewHours(BuildSite site, double gameHours, double hours) =>
        site.ExpiryGameHours > 0 ? site.ExpiryGameHours : gameHours + hours;
}
