using Meitou.Data.Save;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Construction;

/// <summary>
/// The seat ends the lease of <paramref name="Building"/> (<see cref="HouseLeases"/>): the tenant hands the house back at once, the landlord gives
/// notice.
/// </summary>
/// <param name="Building">The rented house's building key.</param>
public sealed record EndLeaseCommand(string Building) : SimCommand;

/// <summary>
/// What the panel of an inspected rented house shows its landlord and its tenant (<see cref="WorldSnapshot.InspectedLease"/>).
/// </summary>
/// <param name="Building">The house's building key.</param>
/// <param name="Name">Its name.</param>
/// <param name="Landlord">The human faction renting it out.</param>
/// <param name="Tenant">The human faction renting it.</param>
/// <param name="Rent">The rent per game day, in cats.</param>
/// <param name="HoursToDue">Game hours until the next rent is due; 0 or less while it is overdue.</param>
/// <param name="EndsIn">Game hours until the lease ends on the landlord's notice; below 0 while none is given.</param>
/// <param name="NoticeHours">The notice the landlord gives on this server, in game hours (<see cref="World.ReclaimNoticeHours"/>).</param>
public sealed record HouseLeaseView(string Building, string Name, int Landlord, int Tenant, long Rent, double HoursToDue, double EndsIn,
    float NoticeHours);

/// <summary>
/// Houses rented out between human factions (docs/simulation.md "Renting", <b>Engine</b>, Meitou only). A lease hands the house to the tenant as a
/// sale would (<see cref="PropertyTransfers.Give"/>), so doors, beds, storages and jobs serve it, and the lease takes it back when it ends. Rented
/// through the house market (<see cref="HouseMarket"/>): the first day is paid then, each later day is taken from the tenant's money when it falls
/// due, online or not. A rent the tenant cannot pay is retried for <see cref="GraceHours"/>, then the house goes back. The tenant ends the lease at
/// once without a refund; the landlord gives the server's notice (<see cref="World.ReclaimNoticeHours"/>) and refunds the unused part of the day.
/// A rented house can be neither given, traded, sold, rented out again, dismantled, upgraded nor moved (<see cref="PlayerRoster.Locks"/>). Going
/// back, it takes along what is in it. Without landlords (<see cref="World.Landlords"/>) every lease ends as on the landlord's notice. Saved with
/// the house market (<see cref="SaveGame.HouseMarketName"/>).
/// </summary>
public sealed class HouseLeases
{
    #region State

    /// <summary>
    /// The game hours one rent pays for.
    /// </summary>
    public const double PeriodHours = 24;

    /// <summary>
    /// Default game hours an overdue rent is retried before the house goes back to its landlord.
    /// </summary>
    public const double GraceHours = 24;

    /// <summary>
    /// Lower bound for Unix hour timestamps (year 2011) used to detect switching between real-day and game-day rent billing across reloads.
    /// </summary>
    const double MinUnixHours = 360_000;

    /// <summary>
    /// Current rent billing clock in hours: real UTC hours when <see cref="ServerScaling.RealDayBilling"/> is set, else <see cref="World.GameHours"/>.
    /// </summary>
    internal static double BillingHours(World world) => world.Settings.Server?.RealDayBilling == true
        ? (double)DateTimeOffset.UtcNow.ToUnixTimeSeconds() / TimeSpan.SecondsPerHour
        : world.GameHours;

    /// <summary>
    /// Whether <paramref name="due"/> belongs to the other billing clock (game hours vs real UTC hours) after toggling <see cref="ServerScaling.RealDayBilling"/>.
    /// </summary>
    internal static bool NeedsClockReset(World world, double due) =>
        (world.Settings.Server?.RealDayBilling == true) != (due >= MinUnixHours);

    /// <summary>
    /// Overdue rent grace period in hours for this world (<see cref="ServerScaling.RentGraceHours"/>, default <see cref="GraceHours"/>).
    /// </summary>
    internal static double EffectiveGraceHours(World world) => world.Settings.Server?.RentGraceHours ?? GraceHours;

    /// <summary>
    /// Whether an offline tenant skips a due rent payment on this server (<see cref="ServerScaling.NoOfflineRent"/>).
    /// </summary>
    internal static bool SkipOfflineCharge(World world, PlayerFaction tenant, bool warned) =>
        world.Settings.Server?.NoOfflineRent == true && !warned && !world.Players.HasOnlineMember(tenant);

    /// <summary>
    /// Advances a due timestamp past <paramref name="now"/> in whole <see cref="PeriodHours"/> steps so skipped offline days are not back-billed.
    /// </summary>
    internal static double NextDueAfter(double due, double now) =>
        due + (Math.Floor((now - due) / PeriodHours) + 1) * PeriodHours;

    /// <summary>
    /// The leases by house building key.
    /// </summary>
    readonly Dictionary<string, Lease> _leases = new(StringComparer.Ordinal);

    /// <summary>
    /// Scratch buffer reused by <see cref="Step(World, PopulationData)"/> so iterating while mutating allocates nothing.
    /// </summary>
    readonly List<KeyValuePair<string, Lease>> _stepScratch = [];

    /// <summary>
    /// One lease: the house's name, the landlord and the tenant (index and id), the rent per day, the game hour the next rent is due, whether the
    /// tenant was told it is overdue, the game hour the landlord's notice runs out (below 0: none), and whether the house is a site (a level town
    /// house is not, and may be unknown while its town is not loaded).
    /// </summary>
    readonly record struct Lease(string Name, int Landlord, string LandlordId, int Tenant, string TenantId, long Rent, double Due, bool Warned,
        double EndsAt, bool Site);

    /// <summary>
    /// Moves whenever a lease starts, changes terms or ends.
    /// </summary>
    internal long Revision { get; private set; }

    /// <summary>
    /// Whether <paramref name="building"/> is rented out.
    /// </summary>
    public bool IsLeased(string building) => _leases.ContainsKey(building);

    /// <summary>
    /// The landlord of the rented <paramref name="building"/>; -1 when it is not rented out.
    /// </summary>
    public int LandlordOf(string building) => _leases.TryGetValue(building, out var lease) ? lease.Landlord : -1;

    /// <summary>
    /// The tenant of the rented <paramref name="building"/>; -1 when it is not rented out.
    /// </summary>
    public int TenantOf(string building) => _leases.TryGetValue(building, out var lease) ? lease.Tenant : -1;

    #endregion

    #region Starting and ending

    /// <summary>
    /// Notes the lease of <paramref name="building"/> the house market just handed to <paramref name="tenant"/>, its first day paid.
    /// </summary>
    internal void Start(World world, PopulationData data, string building, string name, int landlord, int tenant, long rent)
    {
        var lease = new Lease(name, landlord, HouseReclaims.IdOf(data, landlord), tenant, HouseReclaims.IdOf(data, tenant), rent,
            BillingHours(world) + PeriodHours, false, -1, world.Buildings.Find(building) is not null);
        _leases[building] = lease;
        Revision++;
    }

    /// <summary>
    /// Ends the lease of <paramref name="building"/> as a reclaim by eminent domain takes the house (<see cref="HouseReclaims"/>): the landlord
    /// refunds the tenant the unused part of the day.
    /// </summary>
    internal void Reclaimed(World world, string building)
    {
        if (!_leases.Remove(building, out var lease)) return;

        Revision++;
        Refund(world, lease);
    }

    /// <summary>
    /// Ends the leases of clan <paramref name="faction"/> as it dissolves, before its buildings are ruined (<see cref="Factions.ClanDissolution"/>):
    /// the houses it rents go back to their landlords, the ones it rents out stay with their tenants.
    /// </summary>
    internal void Dissolving(World world, PopulationData data, int faction)
    {
        foreach (var (building, lease) in _leases.ToList())
        {
            if (lease.Tenant == faction) TenantGone(world, data, building, lease);
            else if (lease.Landlord == faction) LandlordGone(world, building, lease);
        }
    }

    /// <summary>
    /// Applies <see cref="EndLeaseCommand"/> for the seat that gave it: the tenant hands the house back now, the landlord gives notice.
    /// </summary>
    internal void Apply(World world, PopulationData data, EndLeaseCommand command)
    {
        if (world.Players.SeatOf(command) is not { } seat || !_leases.TryGetValue(command.Building, out var lease)) return;

        if (seat.Faction.Index == lease.Tenant)
        {
            HandBack(world, data, command.Building, lease, refund: false, Loc.Tr("The lease of {1} was ended by its tenant.", lease.Name));
            return;
        }

        if (seat.Faction.Index != lease.Landlord || lease.EndsAt >= 0) return;

        float notice = world.ReclaimNoticeHours;
        _leases[command.Building] = lease with { EndsAt = world.GameHours + notice };
        Revision++;
        Tell(world, lease, Loc.Tr("The lease of {1} ends in {2,num} hours on its landlord's notice. Empty it before then.", lease.Name, notice));
    }

    #endregion

    #region Stepping

    /// <summary>
    /// Takes the rents that fell due and ends the leases whose notice ran out, whose rent stayed unpaid, or whose landlord or tenant is gone (inputs
    /// phase); without landlords (<see cref="World.Landlords"/>) every lease ends as on the landlord's notice.
    /// </summary>
    internal void Step(World world, PopulationData data)
    {
        if (_leases.Count == 0) return;

        _stepScratch.Clear();
        _stepScratch.AddRange(_leases);
        for (int i = 0; i < _stepScratch.Count; i++)
        {
            var entry = _stepScratch[i];
            Step(world, data, entry.Key, entry.Value);
        }

        _stepScratch.Clear();
    }

    /// <summary>
    /// Steps one lease.
    /// </summary>
    void Step(World world, PopulationData data, string building, Lease lease)
    {
        if (!Holds(world, data, lease.Landlord, lease.LandlordId))
            LandlordGone(world, building, lease);
        else if (!Holds(world, data, lease.Tenant, lease.TenantId))
            TenantGone(world, data, building, lease);
        else if (!world.Landlords || lease.EndsAt >= 0 && world.GameHours >= lease.EndsAt)
            HandBack(world, data, building, lease, refund: true, Loc.Tr("The lease of {1} ended.", lease.Name));
        else if (NeedsClockReset(world, lease.Due))
        {
            _leases[building] = lease with { Due = BillingHours(world) + PeriodHours, Warned = false };
            Revision++;
        }
        else if (BillingHours(world) >= lease.Due)
            Charge(world, data, building, lease);
    }

    /// <summary>
    /// Ends a lease whose landlord is gone: the house stays with the tenant.
    /// </summary>
    void LandlordGone(World world, string building, Lease lease)
    {
        _leases.Remove(building);
        Revision++;
        if (world.Players.Of(lease.Tenant) is { } tenant)
            world.Post(tenant, Loc.Tr("The lease of {1} ended: its landlord is gone. It is yours now.", lease.Name));
    }

    /// <summary>
    /// Ends a lease whose tenant is gone: the house goes back to the landlord, unrefunded.
    /// </summary>
    void TenantGone(World world, PopulationData data, string building, Lease lease) =>
        HandBack(world, data, building, lease, refund: false, Loc.Tr("The lease of {1} ended: its tenant is gone.", lease.Name));

    /// <summary>
    /// Takes the due rent from the tenant for the landlord; when the tenant cannot pay, tells both sides once and, after <see cref="GraceHours"/>,
    /// hands the house back.
    /// </summary>
    void Charge(World world, PopulationData data, string building, Lease lease)
    {
        double now = BillingHours(world);
        var tenant = world.Players.Of(lease.Tenant)!;
        if (SkipOfflineCharge(world, tenant, lease.Warned))
        {
            _leases[building] = lease with { Due = NextDueAfter(lease.Due, now) };
            Revision++;
            return;
        }

        var landlord = world.Players.Of(lease.Landlord)!;
        if (tenant.Money >= lease.Rent)
        {
            tenant.Money -= lease.Rent;
            landlord.Money += lease.Rent;

            FactionMessages.RentPaid(world, tenant, landlord, lease.Rent);
            world.Players.Upkeep.Ledger.Transfer(world, tenant.Index, landlord.Index, lease.Name, lease.Rent, PropertyTransactionKind.Rent);

            if (lease.Rent > 0)
                world.Economy?.Record(world, Trading.EconomyEvent.Cash(world.Tick, Trading.EconomyFlowKind.Transfer,
                    Trading.EconomySource.HouseLease, lease.Rent, tenant.Index, landlord.Index));
            _leases[building] = lease with { Due = lease.Due + PeriodHours, Warned = false };
            Revision++;
            return;
        }

        double grace = EffectiveGraceHours(world);
        if (now >= lease.Due + grace)
        {
            HandBack(world, data, building, lease, refund: false, Loc.Tr("The lease of {1} ended: the rent was not paid.", lease.Name));
            return;
        }

        if (lease.Warned) return;

        _leases[building] = lease with { Warned = true };
        Revision++;
        Tell(world, lease, Loc.Tr("The rent of c.{1,num} for {2} is overdue; the house goes back to its landlord in {3,num} hours unless it is paid.",
            lease.Rent, lease.Name, grace));
    }

    /// <summary>
    /// Hands the house back to the landlord with what is in it, refunding the unused part of the day when <paramref name="refund"/> is true, and ends
    /// the lease; a house whose town is not loaded is kept until it is, one gone for good ends the lease where it stands.
    /// </summary>
    void HandBack(World world, PopulationData data, string building, Lease lease, bool refund, string text)
    {
        if (PropertyScope.OfLease(world, building, lease.Tenant) is not { } scope)
        {
            if (!lease.Site && !HouseMarket.Registered(world, building)) return;

            _leases.Remove(building);
            Revision++;
            Tell(world, lease, Loc.Tr("The lease of {1} ended.", lease.Name));
            return;
        }

        _leases.Remove(building);
        Revision++;
        if (refund) Refund(world, lease);
        if (world.Players.Of(lease.Landlord) is { Dissolved: false } && HouseReclaims.IdOf(data, lease.Landlord) == lease.LandlordId)
            PropertyTransfers.Give(world, scope, lease.Landlord);

        Tell(world, lease, text);
    }

    /// <summary>
    /// The landlord pays the tenant back the part of the paid day not used yet, as far as its money goes.
    /// </summary>
    void Refund(World world, Lease lease)
    {
        if (world.Players.Of(lease.Landlord) is not { } landlord || world.Players.Of(lease.Tenant) is not { } tenant) return;

        double unused = Math.Clamp((lease.Due - BillingHours(world)) / PeriodHours, 0, 1);
        long refund = Math.Min((long)(lease.Rent * unused), Math.Max(0, landlord.Money));
        landlord.Money -= refund;
        tenant.Money += refund;
        world.Players.Upkeep.Ledger.Transfer(world, landlord.Index, tenant.Index, lease.Name, refund, PropertyTransactionKind.Refund);
        if (refund > 0)
            world.Economy?.Record(world, Trading.EconomyEvent.Cash(world.Tick, Trading.EconomyFlowKind.Transfer,
                Trading.EconomySource.HouseLease, refund, landlord.Index, tenant.Index));
    }

    /// <summary>
    /// Whether faction <paramref name="index"/> is still the started, undissolved human faction <paramref name="id"/> the lease named.
    /// </summary>
    static bool Holds(World world, PopulationData data, int index, string id) =>
        world.Players.Of(index) is { Exists: true, Dissolved: false } && HouseReclaims.IdOf(data, index) == id;

    /// <summary>
    /// Posts <paramref name="text"/> to the landlord and the tenant.
    /// </summary>
    static void Tell(World world, Lease lease, string text)
    {
        if (world.Players.Of(lease.Landlord) is { } landlord) world.Post(landlord, text);
        if (world.Players.Of(lease.Tenant) is { } tenant) world.Post(tenant, text);
    }

    #endregion

    #region View

    /// <summary>
    /// The lease of the inspected <paramref name="building"/> as <paramref name="viewer"/> sees it: to its landlord and its tenant; null otherwise.
    /// </summary>
    internal HouseLeaseView? ViewOf(World world, string? building, int viewer)
    {
        if (building is null || !_leases.TryGetValue(building, out var lease) || viewer != lease.Landlord && viewer != lease.Tenant) return null;

        return MakeView(world, building, lease);
    }

    /// <summary>
    /// Collects views for every active lease where <paramref name="faction"/> is the landlord or the tenant.
    /// </summary>
    internal void CollectViewsOf(World world, int faction, List<HouseLeaseView> into)
    {
        if (faction < 0 || _leases.Count == 0) return;

        foreach (var (building, lease) in _leases)
        {
            if (lease.Landlord == faction || lease.Tenant == faction) into.Add(MakeView(world, building, lease));
        }
    }

    /// <summary>
    /// Builds the wire-visible view of <paramref name="building"/>'s <paramref name="lease"/>.
    /// </summary>
    static HouseLeaseView MakeView(World world, string building, Lease lease)
    {
        double endsIn = lease.EndsAt >= 0 ? Math.Max(0, lease.EndsAt - world.GameHours) : -1;
        return new HouseLeaseView(building, lease.Name, lease.Landlord, lease.Tenant, lease.Rent, lease.Due - BillingHours(world), endsIn,
            world.ReclaimNoticeHours);
    }

    #endregion

    #region Hashing and saving

    /// <summary>
    /// Adds the leases to <paramref name="hasher"/> in ordinal key order; adds nothing while there are none.
    /// </summary>
    internal void Hash(ref StateHasher hasher)
    {
        if (_leases.Count == 0) return;

        hasher.Add(_leases.Count);
        foreach (var (building, lease) in _leases.OrderBy(static l => l.Key, StringComparer.Ordinal))
        {
            hasher.Add(Rng.StableHash(building));
            hasher.Add(lease.Landlord);
            hasher.Add(lease.Tenant);
            hasher.Add(lease.Rent);
            hasher.Add(lease.Due);
            hasher.Add(lease.EndsAt);
        }
    }

    /// <summary>
    /// The leases as the save keeps them, by faction id, in ordinal key order.
    /// </summary>
    internal List<SavedHouseLease> Snapshot() =>
        [.. _leases
            .OrderBy(static l => l.Key, StringComparer.Ordinal)
            .Select(static l => new SavedHouseLease(l.Key, l.Value.Name, l.Value.LandlordId, l.Value.TenantId, l.Value.Rent, l.Value.Due,
                l.Value.Warned, l.Value.EndsAt, l.Value.Site))];

    /// <summary>
    /// Restores the saved leases; a lease whose factions this game lacks is dropped.
    /// </summary>
    internal void Restore(PopulationData data, IEnumerable<SavedHouseLease> saved)
    {
        _leases.Clear();
        Revision++;
        foreach (var lease in saved)
        {
            int landlord = data.FactionIndex(lease.LandlordId);
            int tenant = data.FactionIndex(lease.TenantId);
            if (landlord < 0 || tenant < 0 || lease.Rent < 1) continue;

            _leases[lease.Building] = new Lease(lease.Name, landlord, lease.LandlordId, tenant, lease.TenantId, lease.Rent, lease.Due, lease.Warned,
                lease.EndsAt, lease.Site);
        }
    }

    #endregion
}
