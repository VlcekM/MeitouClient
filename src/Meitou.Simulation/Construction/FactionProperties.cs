using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;

namespace Meitou.Simulation.Construction;

/// <summary>
/// The kind of property listed in <see cref="WorldSnapshot.FactionProperties"/>.
/// </summary>
public enum FactionPropertyKind : byte
{
    /// <summary>
    /// A player-owned outpost (<see cref="PlayerTown"/>).
    /// </summary>
    Outpost = 0,

    /// <summary>
    /// A bought static town house or admin-placed town house.
    /// </summary>
    TownHouse = 1,

    /// <summary>
    /// A house or plot owned or rented inside another faction's outpost.
    /// </summary>
    OutpostPlot = 2,

    /// <summary>
    /// An inn bed, storage chest, or bed+chest combo (<see cref="InnRentals"/>).
    /// </summary>
    InnUnit = 3,
}

/// <summary>
/// The viewer faction's relationship to a property in <see cref="WorldSnapshot.FactionProperties"/>.
/// </summary>
public enum FactionPropertyRole : byte
{
    /// <summary>
    /// Owned directly by the faction and not rented out.
    /// </summary>
    Owned = 0,

    /// <summary>
    /// Actively rented by the faction from another human faction (tenant).
    /// </summary>
    Rented = 1,

    /// <summary>
    /// Owned by the faction and actively rented out to another human faction (landlord).
    /// </summary>
    RentedOut = 2,
}

/// <summary>
/// One property owned, rented, or rented out by a human faction, published in <see cref="WorldSnapshot.FactionProperties"/> for remote plot
/// management in both single-player and multiplayer (issue #3178).
/// </summary>
/// <param name="Id">The building key or primary site id; empty for an outpost.</param>
/// <param name="TownNumber">The outpost's <see cref="PlayerTown.Number"/> for an outpost; 0 otherwise.</param>
/// <param name="Kind">Whether this is an outpost, town house, outpost plot, or inn unit.</param>
/// <param name="Role">Whether the faction owns it, rents it as tenant, or rents it out as landlord.</param>
/// <param name="Name">The display name (custom name first, then building or outpost name).</param>
/// <param name="TypeName">The underlying building or unit type name.</param>
/// <param name="LocationName">The static town or outpost name where it stands, or empty when none.</param>
/// <param name="BuildingRecord">The BUILDING record id for icon lookup, or empty when unknown.</param>
/// <param name="Position">The world position for camera focus and map centering.</param>
/// <param name="Public">Whether the property is open to the public.</param>
/// <param name="EntryAccess">The four-tier entry access level for houses and plots.</param>
/// <param name="CanRename">Whether the faction can rename this property remotely.</param>
/// <param name="CanManageAccess">Whether the faction can toggle privacy/public access remotely.</param>
/// <param name="CanListOnMarket">Whether the faction can list this property for sale or rent on the house market.</param>
/// <param name="IsListed">Whether the property currently has an open listing on the house market.</param>
/// <param name="ListedForRent">Whether the active house market listing is for rent rather than for sale.</param>
/// <param name="ListedPrice">The asking price or daily rent of the active house market listing; 0 when unlisted.</param>
/// <param name="OtherFaction">The landlord (when <paramref name="Role"/> is <see cref="FactionPropertyRole.Rented"/>) or tenant (when
/// <see cref="FactionPropertyRole.RentedOut"/>) faction index; -1 otherwise.</param>
/// <param name="RentPerDay">The daily rent in cats for active leases or listed inn units; 0 otherwise.</param>
/// <param name="HoursToDue">Game hours until the next rent is due; 0 or less while overdue.</param>
/// <param name="EndsIn">Game hours until the lease ends on the landlord's notice; below 0 when none is given.</param>
/// <param name="NoticeHours">The server's lease notice duration in game hours.</param>
/// <param name="LinkedChests">Number of storage chests linked to this inn unit.</param>
/// <param name="TownLevel">Outpost tier (1..3); 0 for non-outposts.</param>
/// <param name="PowerGenerated">Outpost power generated; 0 for non-outposts.</param>
/// <param name="PowerDemand">Outpost power demanded; 0 for non-outposts.</param>
/// <param name="TradeVisibility">Outpost market visibility setting.</param>
/// <param name="AllyBuildAccess">Outpost ally building permission setting.</param>
/// <param name="Destroyed">Whether the building is ruined/destroyed.</param>
/// <param name="Complete">Whether construction is complete.</param>
/// <param name="SubCount">For outposts, non-furniture building count; for houses/plots, interior site count.</param>
/// <param name="ReclaimHoursLeft">Game hours until an eminent domain reclaim completes; below 0 when none is pending.</param>
public sealed record FactionPropertyEntry(
    string Id,
    int TownNumber,
    FactionPropertyKind Kind,
    FactionPropertyRole Role,
    string Name,
    string TypeName,
    string LocationName,
    string BuildingRecord,
    Vector3 Position,
    bool Public,
    AccessTier EntryAccess,
    bool CanRename,
    bool CanManageAccess,
    bool CanListOnMarket,
    bool IsListed,
    bool ListedForRent,
    long ListedPrice,
    int OtherFaction,
    long RentPerDay,
    double HoursToDue,
    double EndsIn,
    float NoticeHours,
    int LinkedChests,
    int TownLevel,
    float PowerGenerated,
    float PowerDemand,
    OutpostTradeVisibility TradeVisibility,
    OutpostBuildAccess AllyBuildAccess,
    bool Destroyed,
    bool Complete,
    int SubCount,
    double ReclaimHoursLeft)
{
    /// <summary>
    /// Current game day activity visible to this faction alone.
    /// </summary>
    public PropertyFinances? Finances { get; init; }

    /// <summary>
    /// Reference value subject to daily upkeep for this viewer, zero for exempt properties.
    /// </summary>
    public long UpkeepValue { get; init; }

    /// <summary>
    /// Current city offer or free return to the owning player town.
    /// </summary>
    public HouseReturnTerms? ReturnTerms { get; init; }

}

/// <summary>
/// Builds each human faction's remote plot and property ledger (<see cref="WorldSnapshot.FactionProperties"/>) from live outposts, owned town
/// houses, outpost plots, house leases, and inn rentals.
/// </summary>
internal static class FactionProperties
{
    #region Building Snapshot

    /// <summary>
    /// Collects all properties owned, rented, or rented out by <paramref name="faction"/>, deterministically ordered by role then name.
    /// Reuses the previous list reference while no property inputs or entries changed (<see cref="FactionPropertyCache"/>).
    /// </summary>
    public static IReadOnlyList<FactionPropertyEntry> ForFaction(World world, PopulationData? data, int faction) =>
        world.PropertyViews.For(world, data, faction);

    /// <summary>
    /// Builds <paramref name="faction"/>'s property list from scratch against <paramref name="outposts"/> (or the live outpost view when null).
    /// </summary>
    internal static IReadOnlyList<FactionPropertyEntry> BuildForFaction(World world, PopulationData? data, int faction,
        IReadOnlyList<OutpostSnapshot>? outposts = null)
    {
        if (faction < 0) return [];

        outposts ??= world.SystemOf<ProductionSystem>()?.OutpostView(world) ?? [];
        var ownedTowns = world.Buildings.Towns;
        var ownedHouseKeys = world.Fixtures.OwnedPropertyKeys(faction);
        var ownedSites = world.Buildings.OwnedBy(faction);
        var leases = new List<HouseLeaseView>();
        world.Players.Leases.CollectViewsOf(world, faction, leases);
        var innUnits = new List<InnRentals.InnPropertyInfo>();
        world.Players.InnRentals.CollectFor(world, data, faction, innUnits);
        var marketListings = world.HouseMarket.Published(world, data);

        bool hasOutpost = false;
        for (int i = 0; i < ownedTowns.Count; i++)
        {
            if (!ownedTowns[i].Twin && ownedTowns[i].Owner == faction)
            {
                hasOutpost = true;
                break;
            }
        }

        bool hasOwnMarket = false;
        for (int i = 0; i < marketListings.Count; i++)
        {
            if (marketListings[i].SellerFaction == faction)
            {
                hasOwnMarket = true;
                break;
            }
        }

        if (!hasOutpost && ownedHouseKeys.Length == 0 && ownedSites.Count == 0 && leases.Count == 0 && innUnits.Count == 0 && !hasOwnMarket)
            return [];

        var entries = new List<FactionPropertyEntry>();
        var seenBuildings = new HashSet<string>(StringComparer.Ordinal);
        Dictionary<string, HouseMarketListing>? ownListings = null;
        if (hasOwnMarket)
        {
            ownListings = new Dictionary<string, HouseMarketListing>(StringComparer.Ordinal);
            for (int i = 0; i < marketListings.Count; i++)
            {
                var listing = marketListings[i];
                if (listing.SellerFaction == faction) ownListings[listing.Building] = listing;
            }
        }

        var childCounts = BuildChildCounts(ownedSites);
        AddOutposts(world, ownedTowns, outposts, faction, ownedSites, entries);
        AddLeases(world, data, leases, faction, childCounts, seenBuildings, entries);
        AddOwnedTownHouses(world, data, ownedHouseKeys, childCounts, ownListings, seenBuildings, entries);
        AddOwnedSites(world, data, ownedSites, faction, childCounts, ownListings, seenBuildings, entries);
        AddUnseenMarketPlots(world, data, ownListings, childCounts, seenBuildings, entries);
        AddInnUnits(innUnits, faction, entries);

        if (entries.Count == 0) return [];

        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var amounts = world.Players.Upkeep.Accounts.For(world, faction, entry.Id, entry.TownNumber);
            HouseReturnTerms? terms = null;
            if (data is not null && entry.Role == FactionPropertyRole.Owned
                && entry.Kind is FactionPropertyKind.TownHouse or FactionPropertyKind.OutpostPlot)
                terms = HouseReturns.Quote(world, data, faction, entry.Id);

            long value = 0;
            if (world.Settings.Server?.TownPropertyUpkeepFor(world.Players.Mode) > 0 && data is not null
                && entry.Kind == FactionPropertyKind.TownHouse)
                value = PropertyUpkeep.Assessment(world, data, faction, entry.Id);

            if (terms is not null || amounts is not null || value > 0)
                entries[i] = entry with { Finances = amounts, ReturnTerms = terms, UpkeepValue = value };
        }

        entries.Sort(CompareEntries);
        return entries;
    }

    #endregion

    #region Sections

    /// <summary>
    /// Adds player-owned non-twin outposts.
    /// </summary>
    static void AddOutposts(World world, IReadOnlyList<PlayerTown> towns, IReadOnlyList<OutpostSnapshot> snapshots, int faction,
        IReadOnlyList<BuildSite> ownedSites, List<FactionPropertyEntry> entries)
    {
        for (int i = 0; i < towns.Count; i++)
        {
            var town = towns[i];
            if (!TownLookup.IsOwnedOutpost(world, town, faction)) continue;

            OutpostSnapshot? snap = null;
            for (int j = 0; j < snapshots.Count; j++)
            {
                if (snapshots[j].Number == town.Number)
                {
                    snap = snapshots[j];
                    break;
                }
            }

            int buildings = 0;
            for (int s = 0; s < ownedSites.Count; s++)
            {
                var site = ownedSites[s];
                if (site.LevelPlacement is null && site.Container is null && TownLookup.MemberKey(world.Buildings, site) == town.Number)
                    buildings++;
            }

            var access = town.Public ? AccessTier.Public : AccessTier.Private;
            entries.Add(new FactionPropertyEntry(
                Id: "",
                TownNumber: town.Number,
                Kind: FactionPropertyKind.Outpost,
                Role: FactionPropertyRole.Owned,
                Name: town.Name,
                TypeName: Loc.Tr("Outpost"),
                LocationName: town.Name,
                BuildingRecord: "",
                Position: town.Position,
                Public: town.Public,
                EntryAccess: access,
                CanRename: true,
                CanManageAccess: true,
                CanListOnMarket: false,
                IsListed: false,
                ListedForRent: false,
                ListedPrice: 0,
                OtherFaction: -1,
                RentPerDay: 0,
                HoursToDue: 0,
                EndsIn: -1,
                NoticeHours: world.ReclaimNoticeHours,
                LinkedChests: 0,
                TownLevel: snap?.Level ?? 0,
                PowerGenerated: snap?.Power.Generated ?? 0f,
                PowerDemand: snap?.Power.Demand ?? 0f,
                TradeVisibility: town.TradeVisibility,
                AllyBuildAccess: town.AllyBuildAccess,
                Destroyed: false,
                Complete: true,
                SubCount: buildings,
                ReclaimHoursLeft: -1));
        }
    }

    /// <summary>
    /// Adds active house leases where <paramref name="faction"/> is tenant or landlord, marking their building keys as seen so they are not
    /// duplicated under owned houses or plots.
    /// </summary>
    static void AddLeases(World world, PopulationData? data, List<HouseLeaseView> leases, int faction, Dictionary<string, int> childCounts,
        HashSet<string> seenBuildings, List<FactionPropertyEntry> entries)
    {
        for (int i = 0; i < leases.Count; i++)
        {
            var lease = leases[i];
            seenBuildings.Add(lease.Building);
            bool tenant = lease.Tenant == faction;
            var role = tenant ? FactionPropertyRole.Rented : FactionPropertyRole.RentedOut;
            int other = tenant ? lease.Landlord : lease.Tenant;

            var details = DescribeBuilding(world, data, lease.Building, lease.Name);
            var kind = details.IsOutpostPlot ? FactionPropertyKind.OutpostPlot : FactionPropertyKind.TownHouse;
            double reclaimLeft = world.Players.Reclaims.PendingHoursLeft(world, lease.Building) ?? -1;

            entries.Add(new FactionPropertyEntry(
                Id: lease.Building,
                TownNumber: 0,
                Kind: kind,
                Role: role,
                Name: details.Name,
                TypeName: details.TypeName,
                LocationName: details.LocationName,
                BuildingRecord: details.Record,
                Position: details.Position,
                Public: details.Access == AccessTier.Public,
                EntryAccess: details.Access,
                CanRename: tenant,
                CanManageAccess: tenant,
                CanListOnMarket: false,
                IsListed: false,
                ListedForRent: false,
                ListedPrice: 0,
                OtherFaction: other,
                RentPerDay: lease.Rent,
                HoursToDue: lease.HoursToDue,
                EndsIn: lease.EndsIn,
                NoticeHours: lease.NoticeHours,
                LinkedChests: 0,
                TownLevel: 0,
                PowerGenerated: 0f,
                PowerDemand: 0f,
                TradeVisibility: OutpostTradeVisibility.Everyone,
                AllyBuildAccess: OutpostBuildAccess.Off,
                Destroyed: details.Destroyed,
                Complete: details.Complete,
                SubCount: childCounts.GetValueOrDefault(lease.Building),
                ReclaimHoursLeft: reclaimLeft));
        }
    }

    /// <summary>
    /// Adds owned static town houses not already listed as active leases.
    /// </summary>
    static void AddOwnedTownHouses(World world, PopulationData? data, string[] ownedHouseKeys, Dictionary<string, int> childCounts,
        Dictionary<string, HouseMarketListing>? ownListings, HashSet<string> seenBuildings, List<FactionPropertyEntry> entries)
    {
        for (int i = 0; i < ownedHouseKeys.Length; i++)
        {
            string key = ownedHouseKeys[i];
            if (!seenBuildings.Add(key)) continue;

            var details = DescribeBuilding(world, data, key, key);
            HouseMarketListing? listing = ownListings is not null && ownListings.TryGetValue(key, out var found) ? found : null;
            bool locked = world.Players.Locked(key);
            double reclaimLeft = world.Players.Reclaims.PendingHoursLeft(world, key) ?? -1;

            entries.Add(new FactionPropertyEntry(
                Id: key,
                TownNumber: 0,
                Kind: FactionPropertyKind.TownHouse,
                Role: FactionPropertyRole.Owned,
                Name: details.Name,
                TypeName: details.TypeName,
                LocationName: details.LocationName,
                BuildingRecord: details.Record,
                Position: details.Position,
                Public: details.Access == AccessTier.Public,
                EntryAccess: details.Access,
                CanRename: true,
                CanManageAccess: true,
                CanListOnMarket: !locked && world.Players.Factions.Count >= 2,
                IsListed: listing is not null,
                ListedForRent: listing?.Rent ?? false,
                ListedPrice: listing?.Price ?? 0,
                OtherFaction: -1,
                RentPerDay: 0,
                HoursToDue: 0,
                EndsIn: -1,
                NoticeHours: world.ReclaimNoticeHours,
                LinkedChests: 0,
                TownLevel: 0,
                PowerGenerated: 0f,
                PowerDemand: 0f,
                TradeVisibility: OutpostTradeVisibility.Everyone,
                AllyBuildAccess: OutpostBuildAccess.Off,
                Destroyed: details.Destroyed,
                Complete: details.Complete,
                SubCount: childCounts.GetValueOrDefault(key),
                ReclaimHoursLeft: reclaimLeft));
        }
    }

    /// <summary>
    /// Adds admin-placed town houses (<see cref="BuildSite.TownBuilt"/>) and plots owned inside another faction's outpost.
    /// </summary>
    static void AddOwnedSites(World world, PopulationData? data, IReadOnlyList<BuildSite> ownedSites, int faction,
        Dictionary<string, int> childCounts, Dictionary<string, HouseMarketListing>? ownListings, HashSet<string> seenBuildings,
        List<FactionPropertyEntry> entries)
    {
        for (int i = 0; i < ownedSites.Count; i++)
        {
            var site = ownedSites[i];
            if (site.LevelPlacement is not null || site.Container is not null || seenBuildings.Contains(site.Id)) continue;

            bool isTownBuilt = site.TownBuilt;
            bool isForeignPlot = false;
            PlayerTown? hostTown = null;
            if (!isTownBuilt && site.Complete && PropertyScope.IsHouseRecord(world, site.Record))
            {
                hostTown = TownLookup.MemberTown(world, site);
                isForeignPlot = hostTown is { Twin: false } && hostTown.Owner != faction;
            }

            if (!isTownBuilt && !isForeignPlot) continue;
            if (!seenBuildings.Add(site.Id)) continue;

            HouseMarketListing? listing = ownListings is not null && ownListings.TryGetValue(site.Id, out var found) ? found : null;
            bool locked = world.Players.Locked(site.Id);
            double reclaimLeft = world.Players.Reclaims.PendingHoursLeft(world, site.Id) ?? -1;
            string location = isTownBuilt
                ? TownNameOfSite(data, site.TownSiteIndex, site.Position)
                : hostTown?.Name ?? TownNameOfSite(data, -1, site.Position);
            string typeName = site.Name.Length > 0 ? site.Name : world.ShownName("place", site.Record, site.Record);
            string name = site.CustomName ?? typeName;

            entries.Add(new FactionPropertyEntry(
                Id: site.Id,
                TownNumber: 0,
                Kind: isTownBuilt ? FactionPropertyKind.TownHouse : FactionPropertyKind.OutpostPlot,
                Role: FactionPropertyRole.Owned,
                Name: name,
                TypeName: typeName,
                LocationName: location,
                BuildingRecord: site.Record,
                Position: site.Position,
                Public: site.Public,
                EntryAccess: site.EntryAccess,
                CanRename: true,
                CanManageAccess: true,
                CanListOnMarket: !locked && world.Players.Factions.Count >= 2 && PropertyScope.IsHouseRecord(world, site.Record),
                IsListed: listing is not null,
                ListedForRent: listing?.Rent ?? false,
                ListedPrice: listing?.Price ?? 0,
                OtherFaction: -1,
                RentPerDay: 0,
                HoursToDue: 0,
                EndsIn: -1,
                NoticeHours: world.ReclaimNoticeHours,
                LinkedChests: 0,
                TownLevel: 0,
                PowerGenerated: 0f,
                PowerDemand: 0f,
                TradeVisibility: OutpostTradeVisibility.Everyone,
                AllyBuildAccess: OutpostBuildAccess.Off,
                Destroyed: site.Destroyed,
                Complete: site.Complete,
                SubCount: childCounts.GetValueOrDefault(site.Id),
                ReclaimHoursLeft: reclaimLeft));
        }
    }

    /// <summary>
    /// Adds any building inside the faction's own outpost that is currently listed on the house market so the owner can inspect or unlist it.
    /// </summary>
    static void AddUnseenMarketPlots(World world, PopulationData? data, Dictionary<string, HouseMarketListing>? ownListings,
        Dictionary<string, int> childCounts, HashSet<string> seenBuildings, List<FactionPropertyEntry> entries)
    {
        if (ownListings is null) return;

        foreach (var (building, listing) in ownListings)
        {
            if (!seenBuildings.Add(building)) continue;

            var details = DescribeBuilding(world, data, building, listing.Name);
            double reclaimLeft = world.Players.Reclaims.PendingHoursLeft(world, building) ?? -1;

            entries.Add(new FactionPropertyEntry(
                Id: building,
                TownNumber: 0,
                Kind: details.IsOutpostPlot ? FactionPropertyKind.OutpostPlot : FactionPropertyKind.TownHouse,
                Role: FactionPropertyRole.Owned,
                Name: details.Name,
                TypeName: details.TypeName,
                LocationName: details.LocationName.Length > 0 ? details.LocationName : listing.TownName,
                BuildingRecord: details.Record.Length > 0 ? details.Record : listing.BuildingRecord,
                Position: details.Position != Vector3.Zero ? details.Position : listing.Position,
                Public: details.Access == AccessTier.Public,
                EntryAccess: details.Access,
                CanRename: true,
                CanManageAccess: true,
                CanListOnMarket: true,
                IsListed: true,
                ListedForRent: listing.Rent,
                ListedPrice: listing.Price,
                OtherFaction: -1,
                RentPerDay: 0,
                HoursToDue: 0,
                EndsIn: -1,
                NoticeHours: world.ReclaimNoticeHours,
                LinkedChests: 0,
                TownLevel: 0,
                PowerGenerated: 0f,
                PowerDemand: 0f,
                TradeVisibility: OutpostTradeVisibility.Everyone,
                AllyBuildAccess: OutpostBuildAccess.Off,
                Destroyed: details.Destroyed,
                Complete: details.Complete,
                SubCount: childCounts.GetValueOrDefault(building),
                ReclaimHoursLeft: reclaimLeft));
        }
    }

    /// <summary>
    /// Adds active inn rental leases (as tenant or landlord) and unleased listed inn units owned by <paramref name="faction"/>.
    /// </summary>
    static void AddInnUnits(List<InnRentals.InnPropertyInfo> innUnits, int faction, List<FactionPropertyEntry> entries)
    {
        for (int i = 0; i < innUnits.Count; i++)
        {
            var info = innUnits[i];
            var view = info.View;
            bool leased = view.Tenant >= 0;
            bool tenant = leased && view.Tenant == faction;
            var role = !leased
                ? FactionPropertyRole.Owned
                : tenant
                    ? FactionPropertyRole.Rented
                    : FactionPropertyRole.RentedOut;
            int other = !leased ? -1 : tenant ? view.Landlord : view.Tenant;
            string typeName = view.IsBed
                ? view.LinkedChests > 0 ? Loc.Tr("Bed + Chests") : Loc.Tr("Inn bed")
                : Loc.Tr("Storage chest");

            entries.Add(new FactionPropertyEntry(
                Id: view.PrimarySite,
                TownNumber: 0,
                Kind: FactionPropertyKind.InnUnit,
                Role: role,
                Name: view.Name,
                TypeName: typeName,
                LocationName: info.TownName,
                BuildingRecord: info.Record,
                Position: info.Position,
                Public: false,
                EntryAccess: AccessTier.Private,
                CanRename: false,
                CanManageAccess: false,
                CanListOnMarket: false,
                IsListed: !leased && view.Rent > 0,
                ListedForRent: !leased && view.Rent > 0,
                ListedPrice: !leased ? view.Rent : 0,
                OtherFaction: other,
                RentPerDay: view.Rent,
                HoursToDue: leased ? view.HoursToDue : 0,
                EndsIn: leased ? view.EndsIn : -1,
                NoticeHours: view.NoticeHours,
                LinkedChests: view.LinkedChests,
                TownLevel: 0,
                PowerGenerated: 0f,
                PowerDemand: 0f,
                TradeVisibility: OutpostTradeVisibility.Everyone,
                AllyBuildAccess: OutpostBuildAccess.Off,
                Destroyed: false,
                Complete: true,
                SubCount: view.LinkedChests,
                ReclaimHoursLeft: -1));
        }
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Resolved display and status metadata for a town house or site.
    /// </summary>
    readonly record struct BuildingDetails(string Name, string TypeName, string LocationName, string Record, Vector3 Position,
        AccessTier Access, bool Complete, bool Destroyed, bool IsOutpostPlot);

    /// <summary>
    /// Counts how many owned child sites (furniture/turrets) sit directly inside each parent building key.
    /// </summary>
    static Dictionary<string, int> BuildChildCounts(IReadOnlyList<BuildSite> ownedSites)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < ownedSites.Count; i++)
        {
            if (ownedSites[i].Container is not { Length: > 0 } container) continue;

            counts[container] = counts.GetValueOrDefault(container) + 1;
        }

        return counts;
    }

    /// <summary>
    /// Resolves metadata for a town house key or player-built site id.
    /// </summary>
    static BuildingDetails DescribeBuilding(World world, PopulationData? data, string building, string fallbackName)
    {
        if (world.Fixtures.TryGetPropertyInfo(building, out var townBuilding, out int siteIndex, out bool destroyed))
        {
            string name = world.Fixtures.CustomNameOf(building) ?? townBuilding.Name;
            string location = TownNameOfSite(data, siteIndex, townBuilding.Position);
            var access = world.Fixtures.AccessOf(building) ?? AccessTier.Private;
            var rebuild = world.Fixtures.PropertySite(building);
            bool complete = rebuild is null ? !destroyed : rebuild.Complete;
            return new BuildingDetails(name, townBuilding.Name, location, townBuilding.BuildingId, townBuilding.Position, access, complete,
                destroyed, IsOutpostPlot: false);
        }

        if (world.Buildings.Find(building) is { } site)
        {
            string typeName = site.Name.Length > 0 ? site.Name : world.ShownName("place", site.Record, site.Record);
            string name = site.CustomName ?? typeName;
            bool isPlot = !site.TownBuilt && site.LevelPlacement is null;
            string location = isPlot
                ? TownLookup.MemberTown(world, site)?.Name ?? TownNameOfSite(data, -1, site.Position)
                : TownNameOfSite(data, site.TownSiteIndex, site.Position);
            return new BuildingDetails(name, typeName, location, site.Record, site.Position, site.EntryAccess, site.Complete, site.Destroyed, isPlot);
        }

        return new BuildingDetails(fallbackName, Loc.Tr("House"), "", "", Vector3.Zero, AccessTier.Private, Complete: true, Destroyed: false,
            IsOutpostPlot: false);
    }

    /// <summary>
    /// Resolves the static town name for <paramref name="siteIndex"/>, falling back to the nearest static town around <paramref name="position"/>.
    /// </summary>
    static string TownNameOfSite(PopulationData? data, int siteIndex, Vector3 position)
    {
        if (data is null) return "";
        if (siteIndex >= 0 && siteIndex < data.Sites.Count) return data.Sites[siteIndex].Town.Name;

        return position != Vector3.Zero ? HouseMarket.ResolveTownName(data, position) : "";
    }

    /// <summary>
    /// Deterministic ordering: Rented first (so leases needing attention stand out), then Rented out, then Owned; within each, by kind then name.
    /// </summary>
    static int CompareEntries(FactionPropertyEntry a, FactionPropertyEntry b)
    {
        int role = RoleRank(a.Role).CompareTo(RoleRank(b.Role));
        if (role != 0) return role;

        int kind = a.Kind.CompareTo(b.Kind);
        if (kind != 0) return kind;

        int name = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
        if (name != 0) return name;

        int town = a.TownNumber.CompareTo(b.TownNumber);
        return town != 0 ? town : StringComparer.Ordinal.Compare(a.Id, b.Id);
    }

    /// <summary>
    /// Sort rank for <see cref="FactionPropertyRole"/>: Rented, RentedOut, Owned.
    /// </summary>
    static int RoleRank(FactionPropertyRole role) => role switch
    {
        FactionPropertyRole.Rented => 0,
        FactionPropertyRole.RentedOut => 1,
        _ => 2,
    };

    #endregion
}
