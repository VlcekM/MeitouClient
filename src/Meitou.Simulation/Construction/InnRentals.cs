using System.Numerics;
using Meitou.Data;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Save;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Construction;

/// <summary>
/// Sets or clears the daily inn rent on a player-built bed or unlinked storage chest (<see cref="InnRentals"/>): zero or less unlists it.
/// </summary>
/// <param name="Site">The bed or storage chest's site id.</param>
/// <param name="Rent">Rent per game day in cats (<c>1..HouseMarket.MaxPrice</c>), or zero or less to unlist.</param>
public sealed record SetInnRentCommand(string Site, long Rent) : SimCommand;

/// <summary>
/// Links a player-built storage chest to a bed in the same building as an inn combo, or unlinks it when <paramref name="Bed"/> is null or empty
/// (<see cref="InnRentals"/>).
/// </summary>
/// <param name="Chest">The storage chest's site id.</param>
/// <param name="Bed">The bed's site id, or null/empty to unlink.</param>
public sealed record LinkInnChestCommand(string Chest, string? Bed) : SimCommand;

/// <summary>
/// Rents a listed inn bed (with its linked chests) or standalone storage chest at <paramref name="ExpectedRent"/> per game day, paying the first day
/// (<see cref="InnRentals"/>).
/// </summary>
/// <param name="Site">The bed or chest's site id (a linked chest resolves to its bed).</param>
/// <param name="ExpectedRent">The rent per game day in cats the tenant expects to pay.</param>
public sealed record RentInnUnitCommand(string Site, long ExpectedRent) : SimCommand;

/// <summary>
/// Ends the inn lease of <paramref name="Site"/> (<see cref="InnRentals"/>): the tenant ends it at once, the landlord gives notice.
/// </summary>
/// <param name="Site">The rented bed or chest's site id (a linked chest resolves to its bed).</param>
public sealed record EndInnLeaseCommand(string Site) : SimCommand;

/// <summary>
/// A bed in the same building that an inspected storage chest can be linked to (<see cref="InnRentalView.LinkableBeds"/>).
/// </summary>
/// <param name="Site">The bed's site id.</param>
/// <param name="Name">The bed's display name.</param>
public sealed record InnLinkTarget(string Site, string Name);

/// <summary>
/// What the panel of an inspected player-built bed or storage chest shows for inn rentals (<see cref="WorldSnapshot.InspectedInnRental"/>).
/// </summary>
/// <param name="Site">The inspected site id.</param>
/// <param name="PrimarySite">The rentable unit's primary site id (the bed when inspecting a linked chest, else <paramref name="Site"/>).</param>
/// <param name="Name">The unit's display name.</param>
/// <param name="IsBed">Whether the primary unit is a bed (false for a standalone storage chest).</param>
/// <param name="IsLinkedChest">Whether the inspected site is a chest linked to a bed.</param>
/// <param name="Landlord">The owning human faction's index.</param>
/// <param name="Tenant">The renting human faction's index, or -1 while unleased.</param>
/// <param name="Rent">The rent per game day in cats, or 0 while unlisted and unleased.</param>
/// <param name="LinkedChests">How many storage chests are linked to this unit.</param>
/// <param name="LinkableBeds">Beds in the same building this chest can be linked to (populated for the owner on an unlinked, unleased chest).</param>
/// <param name="HoursToDue">Game hours until the next rent is due; 0 or less while overdue (meaningful when leased).</param>
/// <param name="EndsIn">Game hours until the lease ends on the landlord's notice; below 0 while none is given.</param>
/// <param name="NoticeHours">The notice the landlord gives on this server, in game hours (<see cref="World.ReclaimNoticeHours"/>).</param>
/// <param name="LinkedBedName">The linked bed's display name when <paramref name="IsLinkedChest"/> is true; null otherwise.</param>
public sealed record InnRentalView(string Site, string PrimarySite, string Name, bool IsBed, bool IsLinkedChest, int Landlord, int Tenant, long Rent,
    int LinkedChests, IReadOnlyList<InnLinkTarget> LinkableBeds, double HoursToDue, double EndsIn, float NoticeHours, string? LinkedBedName);

/// <summary>
/// Per-bed, per-chest and bed+chest combo rentals between human factions (docs/simulation.md "Inn rentals", <b>Engine</b>, Meitou only).
/// Owners set a daily rent on any completed player-built bed or storage chest and may link chests in the same building to a bed as one combo.
/// Renting pays the first 24 game hours and grants exclusive tenant access to the bed, its linked chests, and the host building's doors (and
/// outpost gates), even while the landlord is offline or the door is locked and private. A visitor who lies down in a listed bed without renting it
/// pays one day's rent (<see cref="VisitorRent"/>). Auto-renews every 24 hours with a 24-hour grace period;
/// tenants end immediately without refund, landlords give <see cref="World.ReclaimNoticeHours"/> notice and refund the unused part of the day.
/// Saved in the house market sidecar (<see cref="SaveGame.HouseMarketName"/>).
/// </summary>
public sealed class InnRentals
{
    #region State

    /// <summary>
    /// The game hours one rent payment covers.
    /// </summary>
    public const double PeriodHours = HouseLeases.PeriodHours;

    /// <summary>
    /// The game hours an overdue rent is retried before the lease ends.
    /// </summary>
    public const double GraceHours = HouseLeases.GraceHours;

    /// <summary>
    /// Daily rents by primary site id (a bed or an unlinked storage chest).
    /// </summary>
    readonly Dictionary<string, long> _rates = new(StringComparer.Ordinal);

    /// <summary>
    /// Chest-to-bed combo links: storage chest site id -&gt; bed site id.
    /// </summary>
    readonly Dictionary<string, string> _links = new(StringComparer.Ordinal);

    /// <summary>
    /// Active leases by primary site id.
    /// </summary>
    readonly Dictionary<string, Lease> _leases = new(StringComparer.Ordinal);

    /// <summary>
    /// Scratch buffer reused by <see cref="Step"/> so stepping active leases allocates nothing.
    /// </summary>
    readonly List<KeyValuePair<string, Lease>> _leaseScratch = [];

    /// <summary>
    /// Scratch key buffer reused by <see cref="PruneLinks"/> and <see cref="PruneRates"/>.
    /// </summary>
    readonly List<string> _removeScratch = [];

    /// <summary>
    /// One active inn lease: unit name, landlord and tenant (index and faction string id), daily rent, next due hour, overdue warning flag, and
    /// notice expiry hour (-1 for none).
    /// </summary>
    readonly record struct Lease(string Name, int Landlord, string LandlordId, int Tenant, string TenantId, long Rent, double Due, bool Warned,
        double EndsAt);

    /// <summary>
    /// Whether any active inn lease exists in the world.
    /// </summary>
    public bool AnyActive => _leases.Count > 0;

    /// <summary>
    /// Changes to the tenant a site resolves to, including linked chests. Payment and notice changes keep the same tenant.
    /// </summary>
    internal long TenantRevision { get; private set; }

    /// <summary>
    /// Moves whenever inn rates, chest links, or inn leases change.
    /// </summary>
    internal long Revision { get; private set; }

    /// <summary>
    /// The primary rentable site id for <paramref name="site"/>: its linked bed when it is a linked chest, else <paramref name="site"/>.
    /// </summary>
    public string PrimaryOf(string site) => _links.TryGetValue(site, out var bed) ? bed : site;

    /// <summary>
    /// The active tenant faction index of <paramref name="site"/> (or its linked bed); -1 when not leased.
    /// </summary>
    public int TenantOfSite(string site) => _leases.Count > 0 && _leases.TryGetValue(PrimaryOf(site), out var lease) ? lease.Tenant : -1;

    /// <summary>
    /// Whether <paramref name="site"/> is actively leased to another faction than <paramref name="faction"/> (blocking both strangers and the
    /// landlord).
    /// </summary>
    public bool IsBlockedFor(string site, int faction) => TenantOfSite(site) is >= 0 and var tenant && tenant != faction;

    /// <summary>
    /// Whether <paramref name="faction"/> is the active tenant of <paramref name="site"/>.
    /// </summary>
    public bool IsTenantOfSite(string site, int faction) => faction >= 0 && TenantOfSite(site) == faction;

    /// <summary>
    /// Whether <paramref name="site"/> (or its linked bed) is actively leased.
    /// </summary>
    public bool IsLeasedSite(string site) => _leases.ContainsKey(PrimaryOf(site));

    /// <summary>
    /// Whether <paramref name="site"/> (or its linked bed) is listed for rent.
    /// </summary>
    public bool IsListedSite(string site) => _rates.ContainsKey(PrimaryOf(site));

    #endregion

    #region Visitors

    /// <summary>
    /// What a character of <paramref name="faction"/> pays to lie down in the listed bed <paramref name="site"/> without leasing it: its daily rent
    /// for another human faction, whatever its <see cref="BuildSite.UseAccess"/>; 0 for a bed that is unlisted or leased, for its owner, for an NPC
    /// and while the landlord's faction is gone.
    /// </summary>
    internal int VisitorRent(World world, BuildSite site, int faction)
    {
        if (!_rates.TryGetValue(site.Id, out long rent) || _leases.ContainsKey(site.Id)) return 0;
        if (faction == site.Owner || !world.Players.IsHuman(faction)) return 0;

        return world.Players.Of(site.Owner) is { Exists: true, Dissolved: false } ? (int)rent : 0;
    }

    /// <summary>
    /// Pays <paramref name="rent"/> from <paramref name="visitor"/> to the owner of the listed bed <paramref name="site"/> and tells the owner.
    /// </summary>
    internal static void PayVisit(World world, GameDatabase db, BuildSite site, PlayerFaction visitor, int rent)
    {
        var landlord = world.Players.Of(site.Owner)!;
        Transfer(world, visitor, landlord, UnitName(db, site), rent);
        FactionMessages.RentReceived(world, landlord, rent);
    }

    #endregion

    #region Queries

    /// <summary>
    /// Which BUILDING records make a storage (<see cref="IsChestSite"/>), read once per record: a seat inspecting a chest asks every send. Not saved
    /// or hashed.
    /// </summary>
    readonly StorageRecords _storageRecords = new();

    /// <summary>
    /// Whether any active inn lease sits inside <paramref name="building"/> (a host town building key or player-built house site id).
    /// </summary>
    internal bool HasActiveLeaseInBuilding(World world, string building)
    {
        if (_leases.Count == 0) return false;

        foreach (var primary in _leases.Keys)
        {
            if (world.Buildings.Find(primary) is { } site && HostBuildingOf(world, site) == building) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="faction"/> holds an active inn lease inside <paramref name="building"/>.
    /// </summary>
    internal bool HasTenantInBuilding(World world, string building, int faction)
    {
        if (_leases.Count == 0 || faction < 0) return false;

        foreach (var (primary, lease) in _leases)
        {
            if (lease.Tenant != faction) continue;
            if (world.Buildings.Find(primary) is { } site && HostBuildingOf(world, site) == building) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="faction"/> holds an active inn lease inside the player outpost numbered <paramref name="townNumber"/>.
    /// </summary>
    internal bool HasTenantInTown(World world, int townNumber, int faction)
    {
        if (_leases.Count == 0 || townNumber <= 0 || faction < 0) return false;

        foreach (var (primary, lease) in _leases)
        {
            if (lease.Tenant == faction && LeaseTown(world, primary) == townNumber) return true;
        }

        return false;
    }

    /// <summary>
    /// Adds to <paramref name="into"/> the player outposts in which <paramref name="faction"/> holds an active inn lease
    /// (<see cref="HasTenantInTown"/> for each).
    /// </summary>
    internal void TenantTowns(World world, int faction, HashSet<int> into)
    {
        if (faction < 0) return;

        foreach (var (primary, lease) in _leases)
        {
            if (lease.Tenant == faction && LeaseTown(world, primary) is > 0 and var town) into.Add(town);
        }
    }

    /// <summary>
    /// The player outpost the leased <paramref name="primary"/> belongs to by membership; 0 for none or a building that is gone.
    /// </summary>
    static int LeaseTown(World world, string primary) =>
        world.Buildings.Find(primary) is { } site ? TownLookup.MemberKey(world.Buildings, site) : 0;

    /// <summary>
    /// Whether <paramref name="faction"/> may pass through <paramref name="door"/> as an inn tenant: either the door belongs to a building holding
    /// one of its leases, or the door is a gate of an outpost holding one of its leases.
    /// </summary>
    internal bool MayPassDoor(World world, Fixture door, int faction)
    {
        if (_leases.Count == 0 || faction < 0) return false;
        if (HasTenantInBuilding(world, door.Building, faction)) return true;

        return GateOutpostOf(world, door.Building) is { } town && HasTenantInTown(world, town.Number, faction);
    }

    /// <summary>
    /// The outpost whose gate <paramref name="building"/> is (owned by the outpost's owner), or null when <paramref name="building"/> is no gate.
    /// </summary>
    static PlayerTown? GateOutpostOf(World world, string building)
    {
        if (world.Buildings.Find(building) is not { Container: null } gate) return null;
        if (world.SystemOf<ConstructionSystem>()?.FunctionKey(gate.Record) != TownRefit.Gate) return null;

        return TownLookup.MemberTown(world, gate) is { Twin: false } town && town.Owner == gate.Owner ? town : null;
    }

    /// <summary>
    /// The normalized building key of the host building <paramref name="site"/> stands in, or null when <paramref name="site"/> stands outdoors.
    /// </summary>
    internal static string? HostBuildingOf(World world, BuildSite site) => TownLookup.ParentKeyOf(world, site);

    /// <summary>
    /// Whether <paramref name="site"/> is a completed, standing player-built bed (regular or skeleton repair bed).
    /// </summary>
    internal static bool IsBedSite(GameDatabase db, BuildSite site) =>
        site is { Complete: true, Destroyed: false } && db.Find(site.Record) is { } record && FixtureRegistry.BedFunctionOf(db, record) is not null;

    /// <summary>
    /// Whether <paramref name="site"/> is a completed, standing player-built storage chest or container.
    /// </summary>
    internal bool IsChestSite(GameDatabase db, BuildSite site) =>
        site is { Complete: true, Destroyed: false } && db.Find(site.Record) is { } record && _storageRecords.IsStorage(db, record);

    #endregion

    #region Commands

    /// <summary>
    /// Applies an inn rental command for the seat that gave it.
    /// </summary>
    internal void Apply(World world, PopulationData data, SimCommand command)
    {
        if (world.Players.SeatOf(command) is not { } seat) return;

        switch (command)
        {
            case SetInnRentCommand set:
                ApplySetRent(world, data, seat, set);
                break;
            case LinkInnChestCommand link:
                ApplyLinkChest(world, data, seat, link);
                break;
            case RentInnUnitCommand rent:
                ApplyRent(world, data, seat, rent);
                break;
            case EndInnLeaseCommand end:
                ApplyEnd(world, seat, end);
                break;
        }
    }

    /// <summary>
    /// Sets or clears the daily rent on a bed or unlinked storage chest owned by <paramref name="seat"/>'s faction.
    /// </summary>
    void ApplySetRent(World world, PopulationData data, PlayerSeat seat, SetInnRentCommand command)
    {
        if (world.Buildings.Find(command.Site) is not { } site || site.Owner != seat.Faction.Index) return;
        if (!IsBedSite(data.Db, site) && !IsChestSite(data.Db, site)) return;
        if (_links.ContainsKey(site.Id))
        {
            world.Post(seat.Faction, Loc.Tr("Unlink the chest from its bed before setting its own rent."));
            return;
        }

        if (_leases.ContainsKey(site.Id))
        {
            world.Post(seat.Faction, Loc.Tr("That rental is active; end the lease before changing its rent."));
            return;
        }

        if (command.Rent <= 0)
        {
            if (_rates.Remove(site.Id)) Revision++;
            return;
        }

        if (command.Rent > HouseMarket.MaxPrice) return;
        _rates[site.Id] = command.Rent;
        Revision++;
    }

    /// <summary>
    /// Links a storage chest to a bed in the same building/outpost, or unlinks it when <see cref="LinkInnChestCommand.Bed"/> is empty.
    /// </summary>
    void ApplyLinkChest(World world, PopulationData data, PlayerSeat seat, LinkInnChestCommand command)
    {
        if (world.Buildings.Find(command.Chest) is not { } chest || chest.Owner != seat.Faction.Index || !IsChestSite(data.Db, chest)) return;
        if (IsLeasedSite(chest.Id))
        {
            world.Post(seat.Faction, Loc.Tr("That rental is active; it can't be changed while the lease lasts."));
            return;
        }

        if (string.IsNullOrEmpty(command.Bed))
        {
            if (_links.Remove(chest.Id))
            {
                TenantRevision++;
                Revision++;
            }
            return;
        }

        if (world.Buildings.Find(command.Bed) is not { } bed || bed.Owner != seat.Faction.Index || !IsBedSite(data.Db, bed)) return;
        if (_leases.ContainsKey(bed.Id))
        {
            world.Post(seat.Faction, Loc.Tr("That rental is active; it can't be changed while the lease lasts."));
            return;
        }

        if (!SamePlacement(world, chest, bed))
        {
            world.Post(seat.Faction, Loc.Tr("The chest and bed must be in the same building."));
            return;
        }

        _rates.Remove(chest.Id);
        _links[chest.Id] = bed.Id;
        TenantRevision++;
        Revision++;
    }

    /// <summary>
    /// Rents a listed bed (with linked chests) or standalone storage chest, paying the first day immediately.
    /// </summary>
    void ApplyRent(World world, PopulationData data, PlayerSeat seat, RentInnUnitCommand command)
    {
        string primary = PrimaryOf(command.Site);
        if (!_rates.TryGetValue(primary, out long rent) || rent != command.ExpectedRent || _leases.ContainsKey(primary)) return;
        if (world.Buildings.Find(primary) is not { } site || (!IsBedSite(data.Db, site) && !IsChestSite(data.Db, site))) return;

        int landlordIndex = site.Owner;
        if (landlordIndex == seat.Faction.Index) return;
        if (world.Players.Of(landlordIndex) is not { Exists: true, Dissolved: false } landlord) return;
        if (seat.Faction is not { Exists: true, Dissolved: false } tenant) return;
        if (tenant.Money < rent)
        {
            world.Post(tenant, Loc.Tr("Can't afford c.{1,num} for inn rental.", rent));
            return;
        }

        string name = UnitName(data.Db, site);
        Transfer(world, tenant, landlord, name, rent);
        // The tenant has the bed alone, so visitors who paid for the day get what is left of it back.
        foreach (var (visitor, left) in world.SystemOf<Locks.BedSystem>()?.EndPayments(world, primary) ?? [])
            Refund(world, landlord.Index, visitor, name, (long)(rent * left));
        var lease = new Lease(name, landlord.Index, HouseReclaims.IdOf(data, landlord.Index), tenant.Index, HouseReclaims.IdOf(data, tenant.Index),
            rent, HouseLeases.BillingHours(world) + PeriodHours, false, -1);
        _leases[primary] = lease;
        TenantRevision++;
        Revision++;
        EvictSleeper(world, primary, tenant.Index);
        CloseOtherContainers(world, primary, tenant.Index);
        Tell(world, lease, Loc.Tr("{1} rented for c.{2,num} a day.", name, rent));
    }

    /// <summary>
    /// Ends an active inn lease: the tenant ends it at once without refund; the landlord gives notice.
    /// </summary>
    void ApplyEnd(World world, PlayerSeat seat, EndInnLeaseCommand command)
    {
        string primary = PrimaryOf(command.Site);
        if (!_leases.TryGetValue(primary, out var lease)) return;

        if (seat.Faction.Index == lease.Tenant)
        {
            EndLease(world, primary, lease, refund: false, Loc.Tr("The lease of {1} was ended by its tenant.", lease.Name));
            return;
        }

        if (seat.Faction.Index != lease.Landlord || lease.EndsAt >= 0) return;

        float notice = world.ReclaimNoticeHours;
        _leases[primary] = lease with { EndsAt = world.GameHours + notice };
        Revision++;
        Tell(world, lease, Loc.Tr("The lease of {1} ends in {2,num} hours on its landlord's notice. Empty it before then.", lease.Name, notice));
    }

    /// <summary>
    /// Ends all inn leases involving clan <paramref name="faction"/> as it dissolves (<see cref="Factions.ClanDissolution"/>).
    /// </summary>
    internal void Dissolving(World world, int faction)
    {
        foreach (var (primary, lease) in _leases.ToList())
        {
            if (lease.Tenant == faction)
                EndLease(world, primary, lease, refund: false, Loc.Tr("The lease of {1} ended: its tenant is gone.", lease.Name));
            else if (lease.Landlord == faction)
                EndLease(world, primary, lease, refund: false, Loc.Tr("The lease of {1} ended.", lease.Name));
        }

        foreach (var site in _rates.Keys.ToList())
        {
            if (world.Buildings.Find(site) is not { } found || found.Owner == faction)
            {
                _rates.Remove(site);
                Revision++;
            }
        }

        foreach (var (chest, _) in _links.ToList())
        {
            if (world.Buildings.Find(chest) is { } found && found.Owner != faction) continue;

            if (_links.Remove(chest))
            {
                TenantRevision++;
                Revision++;
            }
        }
    }

    #endregion

    #region Stepping

    /// <summary>
    /// Advances active inn leases (charging due rents, ending expired/invalid ones) and prunes rates/links whose sites are gone (inputs phase).
    /// </summary>
    internal void Step(World world, PopulationData data)
    {
        if (_leases.Count > 0)
        {
            _leaseScratch.Clear();
            _leaseScratch.AddRange(_leases);
            for (int i = 0; i < _leaseScratch.Count; i++)
            {
                var entry = _leaseScratch[i];
                StepLease(world, data, entry.Key, entry.Value);
            }

            _leaseScratch.Clear();
        }

        if (_links.Count > 0) PruneLinks(world, data);
        if (_rates.Count > 0) PruneRates(world, data);
    }

    /// <summary>
    /// Steps one active inn lease.
    /// </summary>
    void StepLease(World world, PopulationData data, string primary, Lease lease)
    {
        var site = world.Buildings.Find(primary);
        if (site is null || site.Destroyed)
        {
            EndLease(world, primary, lease, refund: true, Loc.Tr("The lease of {1} ended.", lease.Name));
            return;
        }

        if (!Holds(world, data, lease.Landlord, lease.LandlordId) || site.Owner != lease.Landlord)
        {
            EndLease(world, primary, lease, refund: true, Loc.Tr("The lease of {1} ended.", lease.Name));
            return;
        }

        if (!Holds(world, data, lease.Tenant, lease.TenantId))
        {
            EndLease(world, primary, lease, refund: false, Loc.Tr("The lease of {1} ended: its tenant is gone.", lease.Name));
            return;
        }

        if (lease.EndsAt >= 0 && world.GameHours >= lease.EndsAt)
        {
            EndLease(world, primary, lease, refund: true, Loc.Tr("The lease of {1} ended.", lease.Name));
            return;
        }

        if (HouseLeases.NeedsClockReset(world, lease.Due))
        {
            _leases[primary] = lease with { Due = HouseLeases.BillingHours(world) + PeriodHours, Warned = false };
            Revision++;
            return;
        }

        if (HouseLeases.BillingHours(world) >= lease.Due) Charge(world, primary, lease);
    }

    /// <summary>
    /// Charges the due rent from the tenant to the landlord; warns once if unaffordable and ends the lease after <see cref="GraceHours"/>.
    /// </summary>
    void Charge(World world, string primary, Lease lease)
    {
        double now = HouseLeases.BillingHours(world);
        var tenant = world.Players.Of(lease.Tenant)!;
        if (HouseLeases.SkipOfflineCharge(world, tenant, lease.Warned))
        {
            _leases[primary] = lease with { Due = HouseLeases.NextDueAfter(lease.Due, now) };
            Revision++;
            return;
        }

        var landlord = world.Players.Of(lease.Landlord)!;
        if (tenant.Money >= lease.Rent)
        {
            Transfer(world, tenant, landlord, lease.Name, lease.Rent);
            FactionMessages.RentPaid(world, tenant, landlord, lease.Rent);
            _leases[primary] = lease with { Due = lease.Due + PeriodHours, Warned = false };
            Revision++;
            return;
        }

        double grace = HouseLeases.EffectiveGraceHours(world);
        if (now >= lease.Due + grace)
        {
            EndLease(world, primary, lease, refund: false, Loc.Tr("The lease of {1} ended: the rent was not paid.", lease.Name));
            return;
        }

        if (lease.Warned) return;

        _leases[primary] = lease with { Warned = true };
        Revision++;
        Tell(world, lease, Loc.Tr("The rent of c.{1,num} for {2} is overdue; the lease ends in {3,num} hours unless it is paid.",
            lease.Rent, lease.Name, grace));
    }

    /// <summary>
    /// Moves <paramref name="rent"/> from the payer to the landlord, in both property ledgers and the economy's records.
    /// </summary>
    static void Transfer(World world, PlayerFaction payer, PlayerFaction landlord, string name, long rent)
    {
        payer.Money -= rent;
        landlord.Money += rent;
        world.Players.Upkeep.Ledger.Transfer(world, payer.Index, landlord.Index, name, rent, PropertyTransactionKind.Rent);
        if (rent > 0)
            world.Economy?.Record(world, Trading.EconomyEvent.Cash(world.Tick, Trading.EconomyFlowKind.Transfer,
                Trading.EconomySource.InnRental, rent, payer.Index, landlord.Index));
    }

    /// <summary>
    /// Ends a lease, refunding the unused part of the day when <paramref name="refund"/> is true, and removes tenant sleepers and open chest windows.
    /// </summary>
    void EndLease(World world, string primary, Lease lease, bool refund, string text)
    {
        _leases.Remove(primary);
        TenantRevision++;
        Revision++;
        if (refund) Refund(world, lease);
        EvictSleeper(world, primary, lease.Landlord);
        CloseOtherContainers(world, primary, lease.Landlord);
        Tell(world, lease, text);
    }

    /// <summary>
    /// Removes chest links whose chest or bed is gone, destroyed, no longer of the same owner, or no longer in the same building.
    /// </summary>
    void PruneLinks(World world, PopulationData data)
    {
        _removeScratch.Clear();
        foreach (var (chestId, bedId) in _links)
        {
            if (world.Buildings.Find(chestId) is not { } chest || world.Buildings.Find(bedId) is not { } bed
                || !IsChestSite(data.Db, chest) || !IsBedSite(data.Db, bed)
                || chest.Owner != bed.Owner || !SamePlacement(world, chest, bed))
            {
                _removeScratch.Add(chestId);
            }
        }

        if (_removeScratch.Count > 0)
        {
            TenantRevision++;
            Revision++;
        }
        for (int i = 0; i < _removeScratch.Count; i++) _links.Remove(_removeScratch[i]);
        _removeScratch.Clear();
    }

    /// <summary>
    /// Removes listings whose site is gone, destroyed, or no longer a valid bed or unlinked chest.
    /// </summary>
    void PruneRates(World world, PopulationData data)
    {
        _removeScratch.Clear();
        foreach (var siteId in _rates.Keys)
        {
            if (world.Buildings.Find(siteId) is not { } site || (!IsBedSite(data.Db, site) && !IsChestSite(data.Db, site))
                || _links.ContainsKey(siteId))
            {
                _removeScratch.Add(siteId);
            }
        }

        if (_removeScratch.Count > 0) Revision++;
        for (int i = 0; i < _removeScratch.Count; i++) _rates.Remove(_removeScratch[i]);
        _removeScratch.Clear();
    }

    /// <summary>
    /// Refunds the unused portion of the paid day from landlord to tenant.
    /// </summary>
    static void Refund(World world, Lease lease)
    {
        double unused = Math.Clamp((lease.Due - HouseLeases.BillingHours(world)) / PeriodHours, 0, 1);
        Refund(world, lease.Landlord, lease.Tenant, lease.Name, (long)(lease.Rent * unused));
    }

    /// <summary>
    /// Pays <paramref name="amount"/> of a rent back from <paramref name="from"/> to <paramref name="to"/>, as far as the landlord's money goes.
    /// </summary>
    static void Refund(World world, int from, int to, string name, long amount)
    {
        if (world.Players.Of(from) is not { } landlord || world.Players.Of(to) is not { } payer) return;

        long refund = Math.Min(amount, Math.Max(0, landlord.Money));
        landlord.Money -= refund;
        payer.Money += refund;
        world.Players.Upkeep.Ledger.Transfer(world, landlord.Index, payer.Index, name, refund, PropertyTransactionKind.Refund);
        if (refund > 0)
            world.Economy?.Record(world, Trading.EconomyEvent.Cash(world.Tick, Trading.EconomyFlowKind.Transfer,
                Trading.EconomySource.InnRental, refund, landlord.Index, payer.Index));
    }

    /// <summary>
    /// Wakes any occupant of the bed <paramref name="primary"/> whose faction is not <paramref name="allowedFaction"/>.
    /// </summary>
    static void EvictSleeper(World world, string primary, int allowedFaction) =>
        EvictSleepers(world, primary, faction => faction == allowedFaction);

    /// <summary>
    /// Wakes any occupant of the bed fixtures on <paramref name="primary"/> whose faction fails <paramref name="allowed"/>.
    /// </summary>
    internal static void EvictSleepers(World world, string primary, Func<int, bool> allowed)
    {
        foreach (var f in world.Fixtures.OfBuilding(primary))
        {
            if (f.Kind != FixtureKind.Bed) continue;

            foreach (var id in f.Occupants.ToArray())
            {
                if (id.IsNone || !world.Characters.TryResolveNext(id, out int slot)) continue;
                if (world.Characters.Cold(slot) is { } cold && !allowed(cold.Faction))
                    world.Fixtures.LeaveBed(world, id);
            }
        }
    }

    /// <summary>
    /// Closes any seat's open container window on <paramref name="primary"/> or its linked chests when the seat is not of
    /// <paramref name="allowedFaction"/>.
    /// </summary>
    void CloseOtherContainers(World world, string primary, int allowedFaction)
    {
        foreach (var seat in world.Players.Seats)
        {
            if (seat.Faction.Index == allowedFaction) continue;
            if (seat.OpenContainer is { } open && PrimaryOf(open) == primary) seat.OpenContainer = null;
            if (seat.OpeningContainer is { } opening && PrimaryOf(opening) == primary) seat.OpeningContainer = null;
        }
    }

    /// <summary>
    /// Whether two sites stand in the same host building (or both outdoors in the same outpost).
    /// </summary>
    static bool SamePlacement(World world, BuildSite a, BuildSite b)
    {
        string? hostA = HostBuildingOf(world, a);
        string? hostB = HostBuildingOf(world, b);
        if (hostA is not null || hostB is not null) return hostA == hostB;

        return TownLookup.MemberKey(world.Buildings, a) == TownLookup.MemberKey(world.Buildings, b);
    }

    /// <summary>
    /// Whether faction <paramref name="index"/> is still the started, undissolved human faction <paramref name="id"/> the lease named.
    /// </summary>
    static bool Holds(World world, PopulationData data, int index, string id) =>
        world.Players.Of(index) is { Exists: true, Dissolved: false } && HouseReclaims.IdOf(data, index) == id;

    /// <summary>
    /// Posts <paramref name="text"/> to both landlord and tenant.
    /// </summary>
    static void Tell(World world, Lease lease, string text)
    {
        if (world.Players.Of(lease.Landlord) is { } landlord) world.Post(landlord, text);
        if (world.Players.Of(lease.Tenant) is { } tenant) world.Post(tenant, text);
    }

    /// <summary>
    /// The display name of a rentable bed or chest site.
    /// </summary>
    static string UnitName(GameDatabase db, BuildSite site) =>
        site.CustomName is { Length: > 0 } custom ? custom : db.Find(site.Record)?.ShownName() ?? site.Record;

    #endregion

    #region View

    /// <summary>
    /// The inn rental view of the inspected building <paramref name="siteId"/> as <paramref name="viewer"/> sees it; null when not a player-built
    /// bed or storage chest, or in single-player with no listings/leases.
    /// </summary>
    internal InnRentalView? ViewOf(World world, PopulationData? data, string? siteId, int viewer)
    {
        if (data is null || siteId is null || world.Buildings.Find(siteId) is not { } site) return null;
        if (!world.Players.IsHuman(site.Owner)) return null;

        bool siteIsBed = IsBedSite(data.Db, site);
        bool siteIsChest = !siteIsBed && IsChestSite(data.Db, site);
        if (!siteIsBed && !siteIsChest) return null;

        string primary = PrimaryOf(site.Id);
        bool isLinkedChest = primary != site.Id;
        var primarySite = isLinkedChest ? world.Buildings.Find(primary) : site;
        if (primarySite is null) return null;

        bool hasLease = _leases.TryGetValue(primary, out var lease);
        bool hasRate = _rates.TryGetValue(primary, out long rate);
        if (world.Players.Factions.Count < 2 && !hasLease && !hasRate && !isLinkedChest) return null;

        bool primaryIsBed = isLinkedChest ? IsBedSite(data.Db, primarySite) : siteIsBed;
        int linkedChests = CountLinkedChests(primary);
        var linkable = siteIsChest && !isLinkedChest && !hasLease && viewer == site.Owner
            ? LinkableBedsOf(world, data.Db, site)
            : (IReadOnlyList<InnLinkTarget>)[];

        long shownRent = hasLease ? lease.Rent : hasRate ? rate : 0;
        double hoursToDue = hasLease ? lease.Due - HouseLeases.BillingHours(world) : 0;
        double endsIn = hasLease && lease.EndsAt >= 0 ? Math.Max(0, lease.EndsAt - world.GameHours) : -1;
        string name = UnitName(data.Db, primarySite);
        string? linkedBedName = isLinkedChest ? name : null;

        return new InnRentalView(site.Id, primary, name, primaryIsBed, isLinkedChest, primarySite.Owner, hasLease ? lease.Tenant : -1, shownRent,
            linkedChests, linkable, hoursToDue, endsIn, world.ReclaimNoticeHours, linkedBedName);
    }

    /// <summary>
    /// Summary entry for one inn rental unit (active lease or unleased listing) published in <see cref="WorldSnapshot.FactionProperties"/>.
    /// </summary>
    /// <param name="View">The unit's rental view.</param>
    /// <param name="Position">World position of the bed or chest.</param>
    /// <param name="Record">BUILDING record id for icon lookup.</param>
    /// <param name="TownName">Host outpost or nearest static town name.</param>
    internal readonly record struct InnPropertyInfo(InnRentalView View, Vector3 Position, string Record, string TownName);

    /// <summary>
    /// Collects all active inn leases involving <paramref name="faction"/> (as landlord or tenant) and unleased listed units owned by
    /// <paramref name="faction"/>.
    /// </summary>
    internal void CollectFor(World world, PopulationData? data, int faction, List<InnPropertyInfo> into)
    {
        if (data is null || faction < 0 || (_leases.Count == 0 && _rates.Count == 0)) return;

        foreach (var (primary, lease) in _leases)
        {
            if (lease.Tenant != faction && lease.Landlord != faction) continue;

            var site = world.Buildings.Find(primary);
            int linked = CountLinkedChests(primary);
            bool isBed = site is not null && IsBedSite(data.Db, site);
            double endsIn = lease.EndsAt >= 0 ? Math.Max(0, lease.EndsAt - world.GameHours) : -1;
            var view = new InnRentalView(primary, primary, lease.Name, isBed, IsLinkedChest: false, lease.Landlord, lease.Tenant, lease.Rent,
                linked, [], lease.Due - HouseLeases.BillingHours(world), endsIn, world.ReclaimNoticeHours, LinkedBedName: null);
            var pos = site?.Position ?? Vector3.Zero;
            string record = site?.Record ?? "";
            string town = site is not null
                ? TownLookup.MemberTown(world, site)?.Name ?? HouseMarket.ResolveTownName(data, pos)
                : "";
            into.Add(new InnPropertyInfo(view, pos, record, town));
        }

        foreach (var (primary, rate) in _rates)
        {
            if (_leases.ContainsKey(primary) || world.Buildings.Find(primary) is not { } site || site.Owner != faction) continue;

            bool isBed = IsBedSite(data.Db, site);
            if (!isBed && !IsChestSite(data.Db, site)) continue;

            int linked = CountLinkedChests(primary);
            var view = new InnRentalView(primary, primary, UnitName(data.Db, site), isBed, IsLinkedChest: false, site.Owner, Tenant: -1, rate,
                linked, [], HoursToDue: 0, EndsIn: -1, world.ReclaimNoticeHours, LinkedBedName: null);
            string town = TownLookup.MemberTown(world, site)?.Name ?? HouseMarket.ResolveTownName(data, site.Position);
            into.Add(new InnPropertyInfo(view, site.Position, site.Record, town));
        }
    }

    /// <summary>
    /// Counts how many storage chests are linked to <paramref name="primary"/>.
    /// </summary>
    int CountLinkedChests(string primary)
    {
        int count = 0;
        foreach (var bed in _links.Values)
        {
            if (bed == primary) count++;
        }

        return count;
    }

    /// <summary>
    /// The unleased beds owned by <paramref name="chest"/>'s owner in the same building/outpost that <paramref name="chest"/> may be linked to.
    /// </summary>
    List<InnLinkTarget> LinkableBedsOf(World world, GameDatabase db, BuildSite chest)
    {
        var list = new List<InnLinkTarget>();
        foreach (var candidate in world.Buildings.OwnedBy(chest.Owner))
        {
            if (!IsBedSite(db, candidate) || _leases.ContainsKey(candidate.Id)) continue;
            if (!SamePlacement(world, chest, candidate)) continue;

            list.Add(new InnLinkTarget(candidate.Id, UnitName(db, candidate)));
        }

        return list;
    }

    #endregion

    #region Hashing and saving

    /// <summary>
    /// Adds the rates, links and active leases to <paramref name="hasher"/> in ordinal key order; adds nothing while empty.
    /// </summary>
    internal void Hash(ref StateHasher hasher)
    {
        if (_rates.Count == 0 && _links.Count == 0 && _leases.Count == 0) return;

        hasher.Add(0x496E6E52);
        hasher.Add(_rates.Count);
        foreach (var (site, rent) in _rates.OrderBy(static r => r.Key, StringComparer.Ordinal))
        {
            hasher.Add(Rng.StableHash(site));
            hasher.Add(rent);
        }

        hasher.Add(_links.Count);
        foreach (var (chest, bed) in _links.OrderBy(static l => l.Key, StringComparer.Ordinal))
        {
            hasher.Add(Rng.StableHash(chest));
            hasher.Add(Rng.StableHash(bed));
        }

        hasher.Add(_leases.Count);
        foreach (var (site, lease) in _leases.OrderBy(static l => l.Key, StringComparer.Ordinal))
        {
            hasher.Add(Rng.StableHash(site));
            hasher.Add(lease.Landlord);
            hasher.Add(lease.Tenant);
            hasher.Add(lease.Rent);
            hasher.Add(lease.Due);
            hasher.Add(lease.EndsAt);
        }
    }

    /// <summary>
    /// Snapshots the rates, links and leases for saving in ordinal key order.
    /// </summary>
    internal (List<SavedInnRate> Rates, List<SavedInnLink> Links, List<SavedInnLease> Leases) Snapshot() =>
    (
        [.. _rates.OrderBy(static r => r.Key, StringComparer.Ordinal).Select(static r => new SavedInnRate(r.Key, r.Value))],
        [.. _links.OrderBy(static l => l.Key, StringComparer.Ordinal).Select(static l => new SavedInnLink(l.Key, l.Value))],
        [.. _leases.OrderBy(static l => l.Key, StringComparer.Ordinal)
            .Select(static l => new SavedInnLease(l.Key, l.Value.Name, l.Value.LandlordId, l.Value.TenantId, l.Value.Rent, l.Value.Due,
                l.Value.Warned, l.Value.EndsAt))]
    );

    /// <summary>
    /// Restores the saved rates, links and leases; leases whose factions this game lacks are dropped.
    /// </summary>
    internal void Restore(PopulationData data, IEnumerable<SavedInnRate> rates, IEnumerable<SavedInnLink> links, IEnumerable<SavedInnLease> leases)
    {
        _rates.Clear();
        foreach (var rate in rates)
        {
            if (rate.Rent is >= 1 and <= HouseMarket.MaxPrice) _rates[rate.Site] = rate.Rent;
        }

        _links.Clear();
        TenantRevision++;
        Revision++;
        foreach (var link in links)
        {
            if (link.Chest.Length > 0 && link.Bed.Length > 0 && link.Chest != link.Bed) _links[link.Chest] = link.Bed;
        }

        _leases.Clear();
        foreach (var lease in leases)
        {
            int landlord = data.FactionIndex(lease.LandlordId);
            int tenant = data.FactionIndex(lease.TenantId);
            if (landlord < 0 || tenant < 0 || lease.Rent < 1) continue;

            _leases[lease.Site] = new Lease(lease.Name, landlord, lease.LandlordId, tenant, lease.TenantId, lease.Rent, lease.Due, lease.Warned,
                lease.EndsAt);
        }
    }

    #endregion
}
