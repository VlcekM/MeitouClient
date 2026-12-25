namespace Meitou.Simulation.Construction;

/// <summary>
/// Real-time multiplayer deadlines. Claims, work and material deliveries are evaluated against the current owner and site before removal.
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
    /// Whether <paramref name="record"/> is a temporary camp structure (Campfire or Camp Bed).
    /// </summary>
    internal static bool IsTemporaryCamp(string record) => record is CampfireRecord or CampBedRecord;

    /// <summary>
    /// Whether <paramref name="site"/> is a meaningful structure that keeps its outpost alive. Partially built structures, active
    /// upgrades/dismantles, ruins, level/town-built placements, completed non-camp buildings and unexpired non-camp plans all count.
    /// </summary>
    internal static bool IsMeaningful(BuildSite site, long now)
    {
        if (site.LevelPlacement is not null || site.TownBuilt) return true;
        if (site.Destroyed || site.Upgrading || site.Dismantling) return true;
        if (IsTemporaryCamp(site.Record)) return false;
        if (site.Complete || site.Progress > 0 || site.Deliverable > 0) return true;

        return site.ExpiryUnixSeconds == 0 || site.ExpiryUnixSeconds > now;
    }

    /// <summary>
    /// The deadline in Unix seconds, or zero to keep the building. A dissolved clan gets one claim period for its whole estate.
    /// </summary>
    internal static long Deadline(World world, BuildSite site, long now, out bool abandoned)
    {
        abandoned = false;
        if (site.LevelPlacement is not null || site.TownBuilt || site.WallParent is not null) return 0;
        bool campfire = site.Record == CampfireRecord;
        bool campBed = site.Record == CampBedRecord;
        if (!campfire && !campBed && !site.Complete && (site.Progress > 0 || site.Deliverable > 0)) return 0;
        if (world.Players.Of(site.Owner) is not { } faction) return 0;

        if (faction.Dissolved && site.Destroyed)
        {
            abandoned = true;
            if (faction.DissolvedUtc == 0) faction.DissolvedUtc = now;

            return faction.DissolvedUtc + 3 * TimeSpan.SecondsPerDay;
        }

        if (site.Destroyed) return 0;

        if (campfire) return ExistingOrNew(site, now, 1);
        if (campBed) return ExistingOrNew(site, now, 2);
        if (site.Complete || site.Upgrading || site.Dismantling) return 0;

        return ExistingOrNew(site, now, 2);
    }

    /// <summary>
    /// Initialize only on first observation, including a site from an older save.
    /// </summary>
    static long ExistingOrNew(BuildSite site, long now, int days) =>
        site.ExpiryUnixSeconds > 0 ? site.ExpiryUnixSeconds : now + days * TimeSpan.SecondsPerDay;
}
