using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Save;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Construction;

/// <summary>
/// The seat starts reclaiming <paramref name="Building"/> by eminent domain (<see cref="HouseReclaims"/>), quoting the compensation it saw.
/// </summary>
/// <param name="Building">The house's building key (a town house's, or the root site of a building sold out of an outpost).</param>
/// <param name="Cost">The compensation the seat was shown, in cats; refused when it changed.</param>
public sealed record HouseReclaimCommand(string Building, long Cost) : SimCommand
{
    /// <summary>
    /// Sent by a server admin for a house in a town no human faction owns (the town pays); stripped from a non-admin's command
    /// (<see cref="Replication.CommandGate"/>).
    /// </summary>
    public bool Admin { get; init; }
}

/// <summary>
/// The seat calls off the pending reclaim of <paramref name="Building"/> (<see cref="HouseReclaims"/>).
/// </summary>
/// <param name="Building">The house's building key.</param>
public sealed record HouseReclaimCancelCommand(string Building) : SimCommand
{
    /// <summary>
    /// Sent by a server admin for a reclaim the town makes; stripped from a non-admin's command (<see cref="Replication.CommandGate"/>).
    /// </summary>
    public bool Admin { get; init; }
}

/// <summary>
/// What the panel of an inspected house shows of eminent domain (<see cref="WorldSnapshot.InspectedReclaim"/>).
/// </summary>
/// <param name="Building">The house's building key.</param>
/// <param name="Name">Its name.</param>
/// <param name="Holder">The human faction holding it: its owner, or the landlord of a rented house.</param>
/// <param name="Occupant">The human faction whose it is now: the holder, or the tenant of a rented house.</param>
/// <param name="Landlord">The faction that owns the town around it (the outpost's owner, or the static town's faction).</param>
/// <param name="ByAdmin">Whether the town is no human faction's: a server admin reclaims it and the town pays.</param>
/// <param name="Cost">The compensation: the pending reclaim's, else what a reclaim would pay now.</param>
/// <param name="HoursLeft">Game hours until the pending reclaim completes; below 0 while none is pending.</param>
/// <param name="NoticeHours">The notice a reclaim gives on this server, in game hours (<see cref="World.ReclaimNoticeHours"/>).</param>
public sealed record HouseReclaimView(string Building, string Name, int Holder, int Occupant, int Landlord, bool ByAdmin, long Cost,
    double HoursLeft, float NoticeHours);

/// <summary>
/// Eminent domain over houses in towns (docs/simulation.md "Eminent domain", <b>Engine</b>, Meitou only): the owner of a town forces a house a human
/// faction holds in it back. A town house bought from a static town or the house market, an admin-placed town house, or a building sold out of
/// an outpost. A leader of the human faction owning the town (an outpost's owner) reclaims and pays; a house in a town no human faction owns is
/// reclaimed by a server admin and the town pays. The holder gets the server's notice (<see cref="World.ReclaimNoticeHours"/>, by default
/// <see cref="DefaultNoticeHours"/>), then is paid the compensation and the
/// property (<see cref="PropertyScope"/>, its storages' contents included) goes back to the town's faction. The compensation is the last price the
/// holder paid on the market (at most <see cref="PaidCapFactor"/> times the house's value), else its value, times <see cref="Premium"/>; nothing
/// for a dissolved clan's, which goes back at once. A rented house (<see cref="HouseLeases"/>) is reclaimed from its landlord, who gets the
/// compensation and refunds the tenant the unused part of the day; the town's faction renting it out ends the lease instead. Saved with the house
/// market (<see cref="SaveGame.HouseMarketName"/>).
/// </summary>
public sealed class HouseReclaims
{
    #region State

    /// <summary>
    /// The notice a holder gets before a reclaim completes, in game hours, unless the server sets another (<c>--reclaim-notice</c>).
    /// </summary>
    public const float DefaultNoticeHours = 24;

    /// <summary>
    /// The compensation over the price paid or the value.
    /// </summary>
    public const double Premium = 1.25;

    /// <summary>
    /// The most times its value a price paid counts for (so a sale between friends at any price cannot make a house too dear to reclaim).
    /// </summary>
    public const long PaidCapFactor = 5;

    /// <summary>
    /// The least a house is valued at, in cats.
    /// </summary>
    public const long MinimumValue = 1000;

    /// <summary>
    /// A house's value per unit of its build target: the static towns' sale price (<see cref="Locks.FixtureRegistry.SalePrice"/>, the faction's
    /// cost multiplier left out).
    /// </summary>
    const float ValuePerTarget = 400;

    /// <summary>
    /// The last market price each house was bought at, with its buyer, by building key.
    /// </summary>
    readonly Dictionary<string, Deed> _deeds = new(StringComparer.Ordinal);

    /// <summary>
    /// The reclaims under notice, by building key.
    /// </summary>
    readonly Dictionary<string, Pending> _pending = new(StringComparer.Ordinal);

    /// <summary>
    /// A market purchase: the buyer's faction id and the price paid.
    /// </summary>
    readonly record struct Deed(string HolderId, long Paid);

    /// <summary>
    /// A reclaim under notice: the house's name, the reclaiming faction (index and id) and whether an admin reclaims for the town, the holder
    /// (index and id), the compensation and the game hour it completes at.
    /// </summary>
    readonly record struct Pending(string Name, int Landlord, string LandlordId, bool ByAdmin, int Holder, string HolderId, long Cost, double Due);

    /// <summary>
    /// What a reclaim of a house acts on: its key, the property scope of the faction whose it is now (a rented house's tenant), the holder (its
    /// owner or landlord), the faction owning the town, whether an admin reclaims, and the house's BUILDING record (null: unknown).
    /// </summary>
    readonly record struct Target(string Building, PropertyScope Scope, PlayerFaction Holder, int Landlord, bool ByAdmin, string? Record);

    /// <summary>
    /// Moves whenever deeds or pending reclaims change.
    /// </summary>
    internal long Revision { get; private set; }

    /// <summary>
    /// Whether a reclaim of <paramref name="building"/> is under notice (the house market neither lists nor sells it then).
    /// </summary>
    public bool IsPending(string building) => _pending.ContainsKey(building);

    /// <summary>
    /// Game hours until a pending eminent domain reclaim of <paramref name="building"/> completes; null when none is pending.
    /// </summary>
    internal double? PendingHoursLeft(World world, string building) =>
        _pending.TryGetValue(building, out var pending) ? Math.Max(0, pending.Due - world.GameHours) : null;

    /// <summary>
    /// Notes a market sale of <paramref name="building"/> to <paramref name="buyer"/> at <paramref name="price"/>, the basis of its compensation.
    /// </summary>
    internal void Sold(PopulationData data, string building, int buyer, long price)
    {
        _deeds[building] = new Deed(IdOf(data, buyer), price);
        Revision++;
    }

    /// <summary>
    /// Drops the market deed recorded for <paramref name="building"/> when it is dismantled, expired or transferred outside the house market.
    /// </summary>
    internal void ForgetDeed(string building)
    {
        if (_deeds.Remove(building)) Revision++;
    }

    /// <summary>
    /// Drops all market deeds held by <paramref name="faction"/> when it dissolves.
    /// </summary>
    internal void Dissolving(PopulationData data, int faction)
    {
        string id = IdOf(data, faction);
        bool removed = false;
        foreach (string key in _deeds.Where(kv => kv.Value.HolderId == id).Select(kv => kv.Key).ToList())
            removed |= _deeds.Remove(key);

        if (removed) Revision++;
    }

    /// <summary>
    /// Whether any pending reclaim or market deed still names <paramref name="clanId"/>.
    /// </summary>
    internal bool References(string clanId) =>
        _pending.Values.Any(p => p.HolderId == clanId || p.LandlordId == clanId)
        || _deeds.Values.Any(d => d.HolderId == clanId);

    #endregion

    #region Commands

    /// <summary>
    /// Applies a reclaim command for the seat that gave it.
    /// </summary>
    internal void Apply(World world, PopulationData data, SimCommand command)
    {
        if (world.Players.SeatOf(command) is not { } seat) return;

        switch (command)
        {
            case HouseReclaimCommand reclaim:
                Start(world, data, seat, reclaim);
                break;
            case HouseReclaimCancelCommand cancel:
                Cancel(world, seat, cancel);
                break;
        }
    }

    /// <summary>
    /// Starts the reclaim: checks the seat may make it for the town, that the compensation is what it saw and can be paid, then gives notice
    /// (or, for a dissolved clan's house, takes it back at once).
    /// </summary>
    void Start(World world, PopulationData data, PlayerSeat seat, HouseReclaimCommand command)
    {
        if (_pending.ContainsKey(command.Building)) return;
        if (!world.Landlords || TargetOf(world, data, command.Building) is not { } target)
        {
            world.Post(command, Loc.Tr("Nobody can reclaim that."));
            return;
        }

        if (!MayReclaim(seat, target, command.Admin))
        {
            world.Post(command, Loc.Tr("Only the leaders of the town's faction can reclaim its houses."));
            return;
        }

        long cost = CostOf(data, target);
        if (cost != command.Cost)
        {
            world.Post(command, Loc.Tr("The compensation for {1} changed to c.{2,num}.", target.Scope.Name, cost));
            return;
        }

        if (!target.ByAdmin && seat.Faction.Money < cost)
        {
            world.Post(command, Loc.Tr("You can't afford that."));
            return;
        }

        if (!Begin(world, data, target, cost)) return;

        float notice = world.ReclaimNoticeHours;
        string name = target.Scope.Name;
        if (!target.ByAdmin) world.Post(seat.Faction, Loc.Tr("Reclaiming {1} in {2,num} hours for c.{3,num}.", name, notice, cost));
        else world.Post(command, Loc.Tr("Reclaiming {1} for its town in {2,num} hours.", name, notice));
    }

    /// <summary>
    /// Gives the holder (and a tenant) of <paramref name="target"/> the server's notice of its reclaim for <paramref name="cost"/>, or takes a
    /// dissolved clan's house back at once; whether the reclaim is under notice now.
    /// </summary>
    bool Begin(World world, PopulationData data, Target target, long cost)
    {
        var pending = new Pending(target.Scope.Name, target.Landlord, IdOf(data, target.Landlord), target.ByAdmin, target.Holder.Index,
            IdOf(data, target.Holder.Index), cost, world.GameHours + world.ReclaimNoticeHours);
        if (target.Holder.Dissolved)
        {
            Complete(world, data, target.Building, pending);
            return false;
        }

        _pending[target.Building] = pending;
        Revision++;
        float notice = world.ReclaimNoticeHours;
        world.Post(target.Holder, Loc.Tr("{1} will be reclaimed by eminent domain in {2,num} hours, paying you c.{3,num}. Empty it before then.",
            pending.Name, notice, cost));
        if (world.Players.Of(world.Players.Leases.TenantOf(target.Building)) is { } tenant)
        {
            world.Post(tenant, Loc.Tr("{1} will be reclaimed by eminent domain in {2,num} hours; the lease ends then and the unused rent is "
                + "refunded. Empty it before then.", pending.Name, notice));
        }

        return true;
    }

    /// <summary>
    /// Calls off a pending reclaim the seat's faction (or, for the town, an admin) made.
    /// </summary>
    void Cancel(World world, PlayerSeat seat, HouseReclaimCancelCommand command)
    {
        if (!_pending.TryGetValue(command.Building, out var pending)) return;

        bool may = pending.ByAdmin
            ? command.Admin
            : seat.Faction.Index == pending.Landlord && seat.Faction.Roles.Leads(seat.MemberKey);
        if (!may)
        {
            world.Post(command, Loc.Tr("Only the leaders of the town's faction can reclaim its houses."));
            return;
        }

        _pending.Remove(command.Building);
        Revision++;
        Tell(world, command.Building, pending, Loc.Tr("The reclaim of {1} was called off.", pending.Name));
        if (pending.ByAdmin) world.Post(command, Loc.Tr("The reclaim of {1} was called off.", pending.Name));
    }

    /// <summary>
    /// Whether <paramref name="seat"/> may reclaim for the town: an admin for a town no human faction owns, else a leader of the town's faction;
    /// never the holder's own faction.
    /// </summary>
    static bool MayReclaim(PlayerSeat seat, Target target, bool admin)
    {
        if (seat.Faction.Index == target.Holder.Index) return false;

        return target.ByAdmin ? admin : seat.Faction.Index == target.Landlord && seat.Faction.Roles.Leads(seat.MemberKey);
    }

    #endregion

    #region Operator

    /// <summary>
    /// A server operator reclaims house <paramref name="building"/> for its town (RCON <c>reclaim</c>, docs/dedicated-server.md "RCON") as an admin
    /// does from its panel: a house in a town no human faction owns, paid by the town after the server's notice, or immediately when
    /// <paramref name="now"/> is set (including completing an already pending town reclaim). The house's name and compensation, or null with
    /// <paramref name="error"/> saying why not.
    /// </summary>
    internal (string Name, long Cost)? OperatorReclaim(World world, PopulationData data, string building, out string error, bool now = false)
    {
        error = "";
        if (_pending.TryGetValue(building, out var existing))
            return CompletePendingNow(world, data, building, existing, now, out error);

        if (!world.Landlords || TargetOf(world, data, building) is not { ByAdmin: true } target)
        {
            error = "no house a human faction holds in a town no human faction owns";
            return null;
        }

        long cost = CostOf(data, target);
        world.RunOperatorStep(() =>
        {
            if (now) CompleteNow(world, data, target, cost);
            else Begin(world, data, target, cost);
        });
        return (target.Scope.Name, cost);
    }

    /// <summary>
    /// Finishes an already pending town reclaim immediately when <paramref name="now"/> is set, or refuses otherwise.
    /// </summary>
    (string Name, long Cost)? CompletePendingNow(World world, PopulationData data, string building, Pending existing, bool now, out string error)
    {
        error = "";
        if (!now)
        {
            error = "its reclaim is already under notice";
            return null;
        }

        if (!existing.ByAdmin)
        {
            error = "its reclaim is under notice by a player faction";
            return null;
        }

        if (!world.Landlords)
        {
            error = "landlords are off on this server";
            return null;
        }

        bool completed = false;
        world.RunOperatorStep(() =>
        {
            _pending.Remove(building);
            Revision++;
            completed = Complete(world, data, building, existing);
        });
        if (!completed)
        {
            error = "the reclaim is void: the house changed hands";
            return null;
        }

        return (existing.Name, existing.Cost);
    }

    /// <summary>
    /// Completes an immediate town reclaim of <paramref name="target"/> for <paramref name="cost"/> without waiting for the notice period.
    /// </summary>
    bool CompleteNow(World world, PopulationData data, Target target, long cost)
    {
        var pending = new Pending(target.Scope.Name, target.Landlord, IdOf(data, target.Landlord), true, target.Holder.Index,
            IdOf(data, target.Holder.Index), cost, world.GameHours);
        return Complete(world, data, target.Building, pending);
    }

    /// <summary>
    /// The houses <paramref name="faction"/> holds (owns or rents out) that an operator may reclaim now (<see cref="OperatorReclaim"/>), with their
    /// names and compensations, in registration order. When <paramref name="includePending"/> is set, houses already under town reclaim notice are
    /// included so <c>reclaim --player ... --now</c> can complete them immediately.
    /// </summary>
    internal List<(string Building, string Name, long Cost)> OperatorReclaimable(World world, PopulationData data, int faction,
        bool includePending = false)
    {
        var houses = new List<(string Building, string Name, long Cost)>();
        if (!world.Landlords) return houses;

        foreach (string building in world.Fixtures.TownHouses(world))
        {
            if (_pending.TryGetValue(building, out var pending))
            {
                if (includePending && pending.ByAdmin && pending.Holder == faction) houses.Add((building, pending.Name, pending.Cost));
                continue;
            }

            if (TargetOf(world, data, building) is not { ByAdmin: true } target) continue;
            if (target.Holder.Index == faction) houses.Add((building, target.Scope.Name, CostOf(data, target)));
        }

        return houses;
    }

    /// <summary>
    /// Reclaims a player-owned city house in a town no human faction owns once its owning clan has been inactive for at least
    /// <paramref name="days"/> real days (<see cref="PlayerFaction.LastOnlineUtc"/>; unknown times are skipped).
    /// </summary>
    internal bool ReclaimAbandoned(World world, PopulationData data, string building, long now, float days)
    {
        if (_pending.ContainsKey(building)) return false;

        // Who holds it is a lookup; the rest of the target gathers the house's scope from every site of the world.
        if (HolderOf(world, building).Holder is not { } holder || !world.Players.IsInactive(holder, now, days)) return false;
        if (TargetOf(world, data, building) is not { ByAdmin: true } target) return false;

        return CompleteNow(world, data, target, CostOf(data, target));
    }

    /// <summary>
    /// Reclaims every town house <paramref name="faction"/> holds in a town no human faction owns immediately (including any already under town
    /// reclaim notice), paying compensation and returning each house for sale. Used when every member of a clan is permanently banned.
    /// </summary>
    internal int ReclaimBannedFactionNow(World world, PopulationData data, PlayerFaction faction)
    {
        var houses = world.Fixtures.TownHouses(world).ToList();
        int reclaimed = 0;
        world.RunOperatorStep(() =>
        {
            foreach (string building in houses)
            {
                if (_pending.TryGetValue(building, out var existing))
                {
                    if (!existing.ByAdmin || existing.Holder != faction.Index) continue;

                    _pending.Remove(building);
                    Revision++;
                    if (Complete(world, data, building, existing)) reclaimed++;
                    continue;
                }

                if (HolderOf(world, building).Holder != faction) continue;
                if (TargetOf(world, data, building) is not { ByAdmin: true } target) continue;
                if (CompleteNow(world, data, target, CostOf(data, target))) reclaimed++;
            }
        });
        return reclaimed;
    }

    #endregion

    #region Stepping

    /// <summary>
    /// Completes the reclaims whose notice ran out (inputs phase); without landlords (<see cref="World.Landlords"/>) every pending one is called off.
    /// </summary>
    internal void Step(World world, PopulationData data)
    {
        if (_pending.Count == 0) return;
        if (!world.Landlords)
        {
            CallOffAll(world);
            return;
        }

        List<KeyValuePair<string, Pending>>? due = null;
        foreach (var entry in _pending)
        {
            if (entry.Value.Due <= world.GameHours) (due ??= []).Add(entry);
        }

        if (due is null) return;

        foreach (var (building, pending) in due)
        {
            _pending.Remove(building);
            Revision++;
            Complete(world, data, building, pending);
        }
    }

    /// <summary>
    /// Calls off every pending reclaim, telling both sides.
    /// </summary>
    void CallOffAll(World world)
    {
        foreach (var (building, pending) in _pending) Tell(world, building, pending, Loc.Tr("The reclaim of {1} was called off.", pending.Name));
        _pending.Clear();
        Revision++;
    }

    /// <summary>
    /// Completes a reclaim when the house is still the same holder's in the same town and the town's faction can pay: the holder is paid and the
    /// property goes back to the town's faction; else the reclaim is void. Returns whether the house was reclaimed.
    /// </summary>
    bool Complete(World world, PopulationData data, string building, Pending pending)
    {
        if (TargetOf(world, data, building) is not { } target || !Same(data, target, pending))
        {
            Tell(world, building, pending, Loc.Tr("The reclaim of {1} is void: the house changed hands.", pending.Name));
            return false;
        }

        var payer = target.ByAdmin ? null : world.Players.Of(target.Landlord);
        if (payer is not null && payer.Money < pending.Cost)
        {
            string failed = Loc.Tr("The reclaim of {1} failed: the compensation of c.{2,num} could not be paid.", pending.Name, pending.Cost);
            Tell(world, building, pending, failed);
            return false;
        }

        if (payer is not null) payer.Money -= pending.Cost;
        target.Holder.Money += pending.Cost;
        if (pending.Cost > 0)
            world.Economy?.Record(world, Trading.EconomyEvent.Cash(world.Tick,
                payer is null ? Trading.EconomyFlowKind.Inflow : Trading.EconomyFlowKind.Transfer,
                Trading.EconomySource.HouseReclaim, pending.Cost, payer?.Index ?? -1, target.Holder.Index));

        // told before the lease ends, so its tenant hears it too
        Tell(world, building, pending, Loc.Tr("{1} was reclaimed by eminent domain for c.{2,num}.", pending.Name, pending.Cost));
        world.Players.Leases.Reclaimed(world, building);
        HandBack(world, target.Scope, target.Landlord, pending.ByAdmin);
        return true;
    }

    /// <summary>
    /// Restore the town's ownership and release a city house for purchase after a reclaim or a voluntary return.
    /// </summary>
    internal void HandBack(World world, PropertyScope scope, int owner, bool city)
    {
        string building = scope.Property.Building;
        PropertyTransfers.Give(world, scope, owner);
        if (world.Buildings.Find(building) is { TownBuilt: true } site) site.Public = true;
        if (city) world.Fixtures.ForSaleAgain(building);

        _deeds.Remove(building);
    }

    /// <summary>
    /// Whether the house is still held and reclaimed as the pending reclaim said (the same factions by index and id).
    /// </summary>
    static bool Same(PopulationData data, Target target, Pending pending) =>
        target.Holder.Index == pending.Holder && IdOf(data, target.Holder.Index) == pending.HolderId
        && target.Landlord == pending.Landlord && IdOf(data, target.Landlord) == pending.LandlordId && target.ByAdmin == pending.ByAdmin;

    /// <summary>
    /// Posts <paramref name="text"/> to the holder, to the tenant of <paramref name="building"/> while it is rented out, and to the reclaiming
    /// faction when it is a human one.
    /// </summary>
    static void Tell(World world, string building, Pending pending, string text)
    {
        if (world.Players.Of(pending.Holder) is { } holder) world.Post(holder, text);
        if (world.Players.Of(world.Players.Leases.TenantOf(building)) is { } tenant) world.Post(tenant, text);
        if (!pending.ByAdmin && world.Players.Of(pending.Landlord) is { } landlord && landlord != world.Players.Of(pending.Holder))
            world.Post(landlord, text);
    }

    #endregion

    #region Targets

    /// <summary>
    /// The owner of <paramref name="building"/>, the faction with the title to it (its landlord while it is rented out, else its owner), and that
    /// faction when it is a human one still there.
    /// </summary>
    static (int Owner, int Title, PlayerFaction? Holder) HolderOf(World world, string building)
    {
        int owner = world.Buildings.Find(building)?.Owner ?? world.Fixtures.OwnerOf(building);
        int title = world.Players.Leases.LandlordOf(building) is >= 0 and var lessor ? lessor : owner;
        return (owner, title, world.Players.Of(title) is { Exists: true } holder ? holder : null);
    }

    /// <summary>
    /// What a reclaim of <paramref name="building"/> acts on: a house (or a building sold out of an outpost) a human faction holds as its
    /// property, or rents out (<see cref="HouseLeases"/>), in a town another faction owns; null otherwise.
    /// </summary>
    static Target? TargetOf(World world, PopulationData data, string building)
    {
        var (owner, title, found) = HolderOf(world, building);
        if (found is not { } holder) return null;
        if (PropertyScope.RefOf(world, building, owner) is not { IsOutpost: false } property || property.Building != building) return null;
        if (PropertyScope.Of(world, property, owner) is not { } scope) return null;
        if (TownOf(world, data, building) is not ( >= 0 and var landlord, var record) || landlord == owner || landlord == title) return null;

        return new Target(building, scope, holder, landlord, !world.Players.IsPlayed(landlord), record);
    }

    /// <summary>
    /// The faction a reclaim gives <paramref name="building"/> back to and the building's BUILDING record: an admin-placed town house's static
    /// town, an outpost's owner for a building in it, else for a town house the static town's faction when a human faction plays it, otherwise the
    /// faction that owned the house before its sale (<see cref="PopulationData.LevelOwnerOf"/>, so a town of no faction, as the Hub, reclaims too);
    /// (-1, null) for none.
    /// </summary>
    static (int Landlord, string? Record) TownOf(World world, PopulationData data, string building)
    {
        if (world.Buildings.Find(building) is { LevelPlacement: null } site)
        {
            if (site.TownBuilt) return (data.FactionOfSite(site.TownSiteIndex), site.Record);

            return TownLookup.MemberTown(world, site) is { Twin: false } outpost ? (outpost.Owner, site.Record) : (-1, null);
        }

        if (world.Fixtures.PropertyPosition(building) is not { } at || data.TownAt(at) is not (>= 0 and var town)) return (-1, null);

        var house = data.Sites[town].Buildings.FirstOrDefault(b => b.Key == building);
        int townFaction = data.FactionOfSite(town);
        int landlord = world.Players.IsPlayed(townFaction) || house is null ? townFaction : data.LevelOwnerOf(house, townFaction);
        return (landlord, house?.BuildingId);
    }

    /// <summary>
    /// The compensation for <paramref name="target"/> now: nothing for a dissolved clan's house, else <see cref="Premium"/> times the price its
    /// holder paid on the market (capped at <see cref="PaidCapFactor"/> times its value), or times its value when it did not buy it there.
    /// </summary>
    long CostOf(PopulationData data, Target target)
    {
        if (target.Holder.Dissolved) return 0;

        long value = ValueOf(data, target.Record);
        long basis = _deeds.TryGetValue(target.Building, out var deed) && deed.HolderId == IdOf(data, target.Holder.Index)
            ? Math.Min(deed.Paid, value * PaidCapFactor)
            : value;
        return (long)Math.Ceiling(basis * Premium);
    }

    /// <summary>
    /// A house's value: its build target times <see cref="ValuePerTarget"/>, at least <see cref="MinimumValue"/>.
    /// </summary>
    internal static long ValueOf(PopulationData data, string? record)
    {
        float target = record is not null && data.Db.Find(record) is { } r ? BuildingBuildData.From(r).Target : 0;
        return Math.Max(MinimumValue, (long)(target * ValuePerTarget));
    }

    /// <summary>
    /// The string id of faction <paramref name="faction"/> (the game data's, or a clan's).
    /// </summary>
    internal static string IdOf(PopulationData data, int faction) => faction >= 0 ? data.FactionRecord(faction).Id : "";

    #endregion

    #region View

    /// <summary>
    /// The eminent domain line of the inspected <paramref name="building"/> as <paramref name="viewer"/> sees it: while a reclaim is pending, to
    /// its holder, its tenant and the town's faction (anyone, for a town's own); else to them, or anyone when an admin would reclaim it (the
    /// interface shows the button to admins only). Null otherwise.
    /// </summary>
    internal HouseReclaimView? ViewOf(World world, PopulationData? data, string? building, int viewer)
    {
        if (!world.Landlords || building is null || data is null || TargetOf(world, data, building) is not { } target) return null;

        int occupant = target.Scope.Owner;
        bool involved = viewer == target.Holder.Index || viewer == occupant || viewer == target.Landlord || target.ByAdmin;
        if (!involved) return null;

        if (_pending.TryGetValue(building, out var pending))
            return new HouseReclaimView(building, pending.Name, pending.Holder, occupant, pending.Landlord, pending.ByAdmin, pending.Cost,
                Math.Max(0, pending.Due - world.GameHours), world.ReclaimNoticeHours);

        return new HouseReclaimView(building, target.Scope.Name, target.Holder.Index, occupant, target.Landlord, target.ByAdmin,
            CostOf(data, target), -1, world.ReclaimNoticeHours);
    }

    #endregion

    #region Hashing and saving

    /// <summary>
    /// Adds the deeds and pending reclaims to <paramref name="hasher"/> in ordinal key order; adds nothing while there are none.
    /// </summary>
    internal void Hash(ref StateHasher hasher)
    {
        if (_deeds.Count == 0 && _pending.Count == 0) return;

        hasher.Add(_deeds.Count);
        foreach (var (building, deed) in _deeds.OrderBy(static d => d.Key, StringComparer.Ordinal))
        {
            hasher.Add(Rng.StableHash(building));
            hasher.Add(Rng.StableHash(deed.HolderId));
            hasher.Add(deed.Paid);
        }

        hasher.Add(_pending.Count);
        foreach (var (building, pending) in _pending.OrderBy(static p => p.Key, StringComparer.Ordinal))
        {
            hasher.Add(Rng.StableHash(building));
            hasher.Add(pending.Landlord);
            hasher.Add(pending.Holder);
            hasher.Add(pending.Cost);
            hasher.Add(pending.Due);
        }
    }

    /// <summary>
    /// The deeds and pending reclaims as the save keeps them, by faction id, in ordinal key order.
    /// </summary>
    internal (List<SavedHouseDeed> Deeds, List<SavedHouseReclaim> Reclaims) Snapshot()
    {
        var deeds = _deeds
            .OrderBy(static d => d.Key, StringComparer.Ordinal)
            .Select(static d => new SavedHouseDeed(d.Key, d.Value.HolderId, d.Value.Paid))
            .ToList();
        var reclaims = _pending
            .OrderBy(static p => p.Key, StringComparer.Ordinal)
            .Select(static p => new SavedHouseReclaim(p.Key, p.Value.Name, p.Value.LandlordId, p.Value.ByAdmin, p.Value.HolderId, p.Value.Cost,
                p.Value.Due))
            .ToList();
        return (deeds, reclaims);
    }

    /// <summary>
    /// Restores the saved deeds and pending reclaims; a reclaim whose factions this game lacks is dropped.
    /// </summary>
    internal void Restore(PopulationData data, IEnumerable<SavedHouseDeed> deeds, IEnumerable<SavedHouseReclaim> reclaims)
    {
        _deeds.Clear();
        _pending.Clear();
        Revision++;
        foreach (var deed in deeds) _deeds[deed.Building] = new Deed(deed.HolderId, deed.Paid);

        foreach (var saved in reclaims)
        {
            int landlord = data.FactionIndex(saved.LandlordId);
            int holder = data.FactionIndex(saved.HolderId);
            if (landlord < 0 || holder < 0) continue;

            _pending[saved.Building] = new Pending(saved.Name, landlord, saved.LandlordId, saved.ByAdmin, holder, saved.HolderId, saved.Cost,
                saved.Due);
        }
    }

    #endregion
}
