using Meitou.Data.Save;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Trading;

namespace Meitou.Simulation.Construction;

/// <summary>
/// Dedicated-server daily house and outpost upkeep (docs/simulation.md "Property upkeep"):
/// <list type="bullet">
/// <item>Charges <see cref="ServerScaling.TownPropertyUpkeepPercent"/> (default 2%) per in-game day on player-owned NPC-town real estate from its
/// reference value (<see cref="HouseReclaims.ValueOf"/>), tracking fractional remainders in <c>[0, 1)</c> per faction so rounding never drifts.</item>
/// <item>Charges the configured daily price for each active outpost at its current tier.</item>
/// <item>Charges only factions with at least one online member at midnight, prevents duplicate charges per building per rule, avoids double taxation
/// across save reloads via <see cref="SavedPropertyUpkeep"/>, and caps deductions at available balance (no negative balances or destructive
/// penalties).</item>
/// </list>
/// Inactive in single-player worlds (<see cref="WorldSettings.Server"/> is null).
/// </summary>
public sealed class PropertyUpkeep
{
    #region State

    /// <summary>
    /// Today's payments and receipts per property.
    /// </summary>
    internal PropertyAccounts Accounts { get; } = new();

    /// <summary>
    /// Faction transaction history retained across game days.
    /// </summary>
    internal PropertyLedger Ledger { get; } = new();

    /// <summary>
    /// Sentinel value for <see cref="_lastDay"/> before the first server tick initializes it.
    /// </summary>
    const int UnsetDay = int.MinValue;

    /// <summary>
    /// Lower bound for Unix day indices (year 2011) used to detect switching between real-day and game-day billing across reloads.
    /// </summary>
    const int MinUnixDay = 15_000;

    /// <summary>
    /// Current billing day index: UTC real day when <see cref="ServerScaling.RealDayBilling"/> is set, else in-game day (<see cref="ShoppingList.DayOf"/>).
    /// </summary>
    internal static int CurrentDay(World world) => world.Settings.Server?.RealDayBilling == true
        ? (int)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() / TimeSpan.SecondsPerDay)
        : ShoppingList.DayOf(world.GameHours);

    /// <summary>
    /// Highest fractional remainder persisted in <see cref="_carries"/> so values always remain strictly below 1.
    /// </summary>
    const decimal MaxCarry = 0.999999999m;

    /// <summary>
    /// Last in-game day index (<see cref="ShoppingList.DayOf"/>) initialized or billed; <see cref="UnsetDay"/> until first observed or loaded.
    /// </summary>
    int _lastDay = UnsetDay;

    /// <summary>
    /// Fractional town property upkeep carry in <c>(0, 1)</c>, keyed by faction string id (<see cref="HouseReclaims.IdOf"/>).
    /// </summary>
    readonly Dictionary<string, decimal> _carries = new(StringComparer.Ordinal);

    /// <summary>
    /// Scratch buffer of player-owned static town properties reused across billing passes.
    /// </summary>
    readonly List<(string Key, int Site, int Owner, string Record)> _propertiesScratch = [];

    /// <summary>
    /// Scratch map accumulating daily charges per billed faction index.
    /// </summary>
    readonly Dictionary<int, List<(string Key, int Town, decimal Weight)>> _charges = [];


    /// <summary>
    /// Scratch deduplication set of building keys already charged under town property upkeep this pass.
    /// </summary>
    readonly HashSet<string> _seenProperties = new(StringComparer.Ordinal);


    #endregion

    #region Stepping

    /// <summary>
    /// Advances upkeep billing for <paramref name="world"/> when running as a server. First observation seeds <see cref="_lastDay"/> without charging
    /// retroactively; subsequent in-game day rollovers charge each elapsed day once for factions with an online member.
    /// </summary>
    internal void Step(World world, PopulationData data, PopulationSystem population)
    {
        if (world.Settings.Server is not { } rules) return;

        int today = CurrentDay(world);
        bool realDay = rules.RealDayBilling;
        if (_lastDay == UnsetDay || realDay != (_lastDay >= MinUnixDay))
        {
            _lastDay = today;
            return;
        }

        if (today <= _lastDay) return;

        int days = today - _lastDay;
        _lastDay = today;

        decimal rate = Rate(rules.TownPropertyUpkeepFor(world.Players.Mode));
        var prices = OutpostPrices.For(world);
        if (rate == 0 && prices is null) return;
        if (!rules.OfflineUpkeep && !world.Players.AnyPresent()) return;

        _charges.Clear();
        if (rate > 0) CollectHouses(world, data, rate);
        if (prices is not null) CollectOutposts(world, population, prices);

        foreach (var faction in world.Players.Factions)
        {
            if (!faction.Exists || faction.Dissolved) continue;
            if (!rules.OfflineUpkeep && !world.Players.HasOnlineMember(faction)) continue;

            ApplyPropertyUpkeep(world, faction, HouseReclaims.IdOf(data, faction.Index), days);
        }
    }

    /// <summary>
    /// Use the same live outposts as Plots. Take their level at settlement even if their published views have yet to refresh.
    /// </summary>
    void CollectOutposts(World world, PopulationSystem population, OutpostPrices prices)
    {
        foreach (var town in world.Buildings.Towns)
        {
            if (ActiveFaction(world, town.Owner) is null || !TownLookup.IsActiveOutpost(world, town)) continue;

            int tier = population.TownLevel(world, town.Number);
            AddCharge(town.Owner, "", town.Number, prices.Daily(tier));
        }
    }

    /// <summary>
    /// Gather NPC-town real estate from static properties and admin-placed houses.
    /// </summary>
    void CollectHouses(World world, PopulationData data, decimal rate)
    {
        _seenProperties.Clear();
        _propertiesScratch.Clear();
        world.Fixtures.CollectOwnedNpcTownProperties(world, _propertiesScratch);
        foreach (var entry in _propertiesScratch)
            CollectHouse(world, data, rate, entry.Site, entry.Key, entry.Owner, entry.Record);

        foreach (var site in world.Buildings.All)
        {
            if (!TownHouse(site)) continue;

            CollectHouse(world, data, rate, site.TownSiteIndex, site.Id, site.Owner, site.Record);
        }
    }

    /// <summary>
    /// Bill the title holder once even when both registries contain the house.
    /// </summary>
    void CollectHouse(World world, PopulationData data, decimal rate, int town, string key, int owner, string record)
    {
        int title = Payer(world, data, town, key, owner);
        if (title < 0 || !_seenProperties.Add(key)) return;

        AddCharge(title, key, 0, HouseReclaims.ValueOf(data, record) * rate);
    }

    /// <summary>
    /// Daily share of the reference value, used for both settlement and the ledger estimate.
    /// </summary>
    internal static decimal Rate(float percent) =>
        float.IsFinite(percent) ? (decimal)Math.Clamp(percent, 0, ServerScaling.MaxTaxPercent) / 100m : 0;

    /// <summary>
    /// Reference value billed to the viewing faction. Match the static registry first, as in the midnight pass.
    /// </summary>
    internal static long Assessment(World world, PopulationData data, int faction, string key)
    {
        if (world.Fixtures.UpkeepHouse(world, key) is { } house)
        {
            int payer = Payer(world, data, house.Site, key, house.Owner);
            if (payer >= 0) return payer == faction ? HouseReclaims.ValueOf(data, house.Record) : 0;
        }

        if (world.Buildings.Find(key) is not { } site || !TownHouse(site)) return 0;
        if (Payer(world, data, site.TownSiteIndex, key, site.Owner) != faction) return 0;

        return HouseReclaims.ValueOf(data, site.Record);
    }

    /// <summary>
    /// Only live, top-level admin houses supplement the static registry.
    /// </summary>
    static bool TownHouse(BuildSite site) => site is { TownBuilt: true, LevelPlacement: null, Hibernated: false, Container: null, WallParent: null };

    /// <summary>
    /// The active title holder in an NPC town, including a landlord who leased the house to another faction.
    /// </summary>
    static int Payer(World world, PopulationData data, int town, string key, int owner)
    {
        if (town < 0 || world.Players.IsPlayed(data.FactionOfSite(town))) return -1;

        int title = TitleHolder(world, key, owner);
        return ActiveFaction(world, title) is null ? -1 : title;
    }

    /// <summary>
    /// Charges accumulated town property upkeep for <paramref name="faction"/>, persisting any sub-cat remainder when paid in full.
    /// </summary>
    void ApplyPropertyUpkeep(World world, PlayerFaction faction, string factionId, int days)
    {
        if (!_charges.TryGetValue(faction.Index, out var shares))
        {
            _carries.Remove(factionId);
            return;
        }

        decimal value = shares.Sum(s => s.Weight);
        decimal carry = _carries.GetValueOrDefault(factionId);
        decimal total = value * days + carry;
        long due = ToWholeCats(total);
        decimal remainder = total - due;
        long paid = Deduct(faction, due);

        Accounts.Allocate(world, faction.Index, paid, value, shares);
        Ledger.Record(world, faction.Index, PropertyTransactionKind.Property, "", -paid);
        if (paid < due) _carries.Remove(factionId);
        else if (remainder > 0m) _carries[factionId] = Math.Min(remainder, MaxCarry);
        else _carries.Remove(factionId);

        if (paid > 0)
            world.Economy?.Record(world, EconomyEvent.Cash(world.Tick, EconomyFlowKind.Outflow, EconomySource.PropertyUpkeep, paid,
                faction.Index, -1));
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Resolves the active player town (non-twin, non-hibernated, owned by an active human faction) that <paramref name="site"/> belongs to, checking
    /// explicit membership first, for grouping shop receipts in Properties.
    /// </summary>
    internal static PlayerTown? ResolvePlayerTown(World world, BuildSite? site)
    {
        if (site is null) return null;

        if (TownLookup.MemberTown(world, site) is { Twin: false } member && ActiveFaction(world, member.Owner) is not null)
            return member;

        var root = world.Buildings.TownRoot(site);
        if (root.TownBuilt || root.LevelPlacement is not null || root.ForeignTown is not null) return null;
        if (TownLookup.ParentKeyOf(world, root) is { } parentKey && world.Fixtures.PropertyOwner(parentKey) is not null) return null;

        PlayerTown? best = null;
        float bestDistSq = float.MaxValue;
        foreach (var town in world.Buildings.Towns)
        {
            if (town.Twin || world.Buildings.IsTownHibernated(town.Number)) continue;
            if (ActiveFaction(world, town.Owner) is null) continue;

            float dx = town.Position.X - site.Position.X;
            float dz = town.Position.Z - site.Position.Z;
            float distSq = dx * dx + dz * dz;
            if (distSq <= town.Radius * town.Radius && distSq < bestDistSq)
            {
                bestDistSq = distSq;
                best = town;
            }
        }

        return best;
    }

    /// <summary>
    /// Returns the landlord faction index when <paramref name="building"/> is leased, else <paramref name="owner"/>.
    /// </summary>
    static int TitleHolder(World world, string building, int owner) =>
        world.Players.Leases.LandlordOf(building) is >= 0 and var lessor ? lessor : owner;

    /// <summary>
    /// Returns <paramref name="faction"/> when it is a started, undissolved human faction; null otherwise.
    /// </summary>
    static PlayerFaction? ActiveFaction(World world, int faction) =>
        world.Players.Of(faction) is { Exists: true, Dissolved: false } active ? active : null;


    /// <summary>
    /// Adds <paramref name="value"/> to <paramref name="faction"/>'s total daily charges.
    /// </summary>
    void AddCharge(int faction, string key, int town, decimal value)
    {
        if (value <= 0) return;

        if (!_charges.TryGetValue(faction, out var shares)) _charges[faction] = shares = [];
        shares.Add((key, town, value));
    }


    /// <summary>
    /// Floors <paramref name="amount"/> to non-negative whole cats clamped to <see cref="long.MaxValue"/>.
    /// </summary>
    static long ToWholeCats(decimal amount)
    {
        if (amount <= 0m) return 0;

        decimal floored = decimal.Floor(amount);
        return floored >= long.MaxValue ? long.MaxValue : (long)floored;
    }

    /// <summary>
    /// Deducts up to <paramref name="due"/> from <paramref name="faction"/> without ever producing a negative balance; returns the deducted amount.
    /// </summary>
    static long Deduct(PlayerFaction faction, long due)
    {
        if (due <= 0 || faction.Money <= 0) return 0;

        long paid = Math.Min(due, faction.Money);
        faction.Money -= paid;
        faction.Messages.Payment(PropertyPayment.Upkeep, paid);
        return paid;
    }

    #endregion

    #region Hashing and saving

    /// <summary>
    /// Adds persisted upkeep billing state to <paramref name="hasher"/>; adds nothing when uninitialized so single-player hashes stay unchanged.
    /// </summary>
    internal void Hash(ref StateHasher hasher)
    {
        if (_lastDay == UnsetDay && _carries.Count == 0) return;

        hasher.Add(0x55706B70);
        hasher.Add(_lastDay);
        hasher.Add(_carries.Count);
        foreach (var (id, carry) in _carries.OrderBy(static c => c.Key, StringComparer.Ordinal))
        {
            hasher.Add(Rng.StableHash(id));
            hasher.Add((double)carry);
        }
    }

    /// <summary>
    /// Captures billing state for <see cref="SaveGame.PropertyUpkeep"/>; null before first server tick.
    /// </summary>
    internal SavedPropertyUpkeep? Snapshot(World world, PopulationData data)
    {
        if (_lastDay == UnsetDay) return null;

        var carries = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (id, carry) in _carries)
        {
            if (carry > 0m && carry < 1m) carries[id] = (double)carry;
        }

        return new SavedPropertyUpkeep(_lastDay, carries)
        {
            Accounts = Accounts.Snapshot(world, data, _lastDay),
            Ledger = Ledger.Snapshot(data),
        };
    }

    /// <summary>
    /// Restores billing state from <paramref name="saved"/>; null resets to uninitialized.
    /// </summary>
    internal void Restore(World world, PopulationData data, SavedPropertyUpkeep? saved)
    {
        Accounts.Restore(world, data, saved);
        Ledger.Restore(data, saved);
        _carries.Clear();
        if (saved is null)
        {
            _lastDay = UnsetDay;
            return;
        }

        _lastDay = saved.LastDay;
        foreach (var (id, value) in saved.Carries)
        {
            if (id.Length > 0 && double.IsFinite(value) && value > 0 && value < 1)
                _carries[id] = (decimal)value;
        }
    }

    #endregion
}
