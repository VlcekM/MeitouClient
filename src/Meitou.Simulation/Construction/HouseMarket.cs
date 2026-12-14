using System.Numerics;
using Meitou.Data.Save;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;

namespace Meitou.Simulation.Construction;

/// <summary>
/// Lists a player-owned town house for sale on the global multiplayer market, updates its price, or unlists it when <paramref name="Price"/> is
/// zero or negative (<see cref="HouseMarket"/>).
/// </summary>
/// <param name="Building">The town house's building key.</param>
/// <param name="Price">Asking price in cats (<c>1..HouseMarket.MaxPrice</c>), or zero or less to unlist the house.</param>
public sealed record ListHouseForSaleCommand(string Building, long Price) : SimCommand;

/// <summary>
/// Buys a listed town house from the global multiplayer market at <paramref name="ExpectedPrice"/> (<see cref="HouseMarket"/>).
/// </summary>
/// <param name="Building">The town house's building key.</param>
/// <param name="ExpectedPrice">The asking price in cats the buyer expects to pay.</param>
public sealed record BuyListedHouseCommand(string Building, long ExpectedPrice) : SimCommand;

/// <summary>
/// One open town house listing published on the global multiplayer market (<see cref="HouseMarket"/>).
/// </summary>
/// <param name="Building">The town house's building key.</param>
/// <param name="Name">The house's display name.</param>
/// <param name="TownName">The name of the static town the house belongs to, or empty when none.</param>
/// <param name="SellerFaction">The selling human faction's index.</param>
/// <param name="SellerName">The selling human faction's display name.</param>
/// <param name="Position">The house's world position.</param>
/// <param name="Price">The asking price in cats.</param>
/// <param name="Preview">What a purchase of the house includes.</param>
public sealed record HouseMarketListing(string Building, string Name, string TownName, int SellerFaction, string SellerName, Vector3 Position,
    long Price, PropertyPreview Preview);

/// <summary>
/// Global multiplayer market for selling player-owned town houses directly between human factions. Sellers list a bought town house, or a house
/// of an outpost (<see cref="PropertyRef.IsPlot"/>, docs/simulation.md "Eminent domain"), at an asking price; any other active human faction with
/// enough cats buys it atomically, transferring the house and its interior through <see cref="PropertyTransfers.Give"/> and noting the price paid
/// (<see cref="HouseReclaims.Sold"/>). A house under a reclaim's notice is neither listed nor sold. Listings re-validate when buildings change or a
/// seller faction dissolves, and saved listings in unloaded towns stay pending until their town registers.
/// </summary>
public sealed class HouseMarket
{
    #region State

    /// <summary>
    /// The highest asking price a listing may set, in cats.
    /// </summary>
    public const long MaxPrice = 1_000_000_000L;

    /// <summary>
    /// Open listings keyed by town-house building key.
    /// </summary>
    readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>
    /// Saved listings whose town house has not registered in <see cref="World.Fixtures"/> yet; activated on <see cref="Step"/> once it does.
    /// </summary>
    readonly List<SavedHouseListing> _pendingSaved = [];

    /// <summary>
    /// Last <see cref="BuildingRegistry.Revision"/> at which open listings were re-validated.
    /// </summary>
    long _checkedBuildingsRevision = -1;

    /// <summary>
    /// Cached snapshot array for <see cref="Published"/>.
    /// </summary>
    HouseMarketListing[] _published = [];

    /// <summary>
    /// <see cref="Revision"/> at which <see cref="_published"/> was built.
    /// </summary>
    long _publishedRevision = -1;

    /// <summary>
    /// <see cref="Data.Gameplay.FactionRelations.Changes"/> at which <see cref="_published"/> was built.
    /// </summary>
    long _publishedRelations = -1;

    /// <summary>
    /// Monotonically incremented whenever the set of open listings or any asking price changes.
    /// </summary>
    public long Revision { get; private set; }

    /// <summary>
    /// The number of active house listings currently on the market.
    /// </summary>
    public int Count => _entries.Count;

    #endregion

    #region Commands

    /// <summary>
    /// Applies a house-market command (<see cref="ListHouseForSaleCommand"/> or <see cref="BuyListedHouseCommand"/>) for the seat that issued it.
    /// </summary>
    internal void Apply(World world, PopulationData data, SimCommand command)
    {
        if (world.Players.SeatOf(command) is not { } seat) return;

        switch (command)
        {
            case ListHouseForSaleCommand list:
                List(world, data, seat, list);
                break;
            case BuyListedHouseCommand buy:
                Buy(world, data, seat, buy);
                break;
        }
    }

    /// <summary>
    /// Lists a house for sale, updates its asking price, or unlists it when <see cref="ListHouseForSaleCommand.Price"/> is zero or negative.
    /// </summary>
    void List(World world, PopulationData data, PlayerSeat seat, ListHouseForSaleCommand cmd)
    {
        if (string.IsNullOrEmpty(cmd.Building)) return;

        if (cmd.Price <= 0)
        {
            Unlist(world, data, seat, cmd.Building);
            return;
        }

        if (cmd.Price is < 1 or > MaxPrice) return;
        if (seat.Faction is not { Exists: true, Dissolved: false } seller) return;

        string key = PropertyScope.SaleRefOf(world, cmd.Building, seller.Index)?.Building ?? cmd.Building;
        if (world.Players.Reclaims.IsPending(key) || TryCreateEntry(world, data, seller, key, cmd.Price) is not { } entry)
        {
            world.Post(cmd, Loc.Tr("Your faction cannot list that house for sale."));
            return;
        }

        RemovePending(key);
        _entries[key] = entry;
        Revision++;
        world.Post(seller, Loc.Tr("Listed {1} for sale at c.{2,num}.", entry.Name, entry.Price));
    }

    /// <summary>
    /// Removes an active or pending listing belonging to <paramref name="seat"/>'s faction.
    /// </summary>
    void Unlist(World world, PopulationData data, PlayerSeat seat, string building)
    {
        if (_entries.TryGetValue(building, out var existing) && existing.SellerFaction == seat.Faction.Index)
        {
            _entries.Remove(building);
            RemovePending(building);
            Revision++;
            world.Post(seat.Faction, Loc.Tr("Removed {1} from the market.", existing.Name));
            return;
        }

        for (int i = _pendingSaved.Count - 1; i >= 0; i--)
        {
            if (_pendingSaved[i].Building == building && data.FactionIndex(_pendingSaved[i].SellerFactionId) == seat.Faction.Index)
                _pendingSaved.RemoveAt(i);
        }
    }

    /// <summary>
    /// Completes a purchase of a listed house if it is still open at the expected price, unchanged, and affordable by the buyer.
    /// </summary>
    void Buy(World world, PopulationData data, PlayerSeat seat, BuyListedHouseCommand cmd)
    {
        if (string.IsNullOrEmpty(cmd.Building)) return;
        if (seat.Faction is not { Exists: true, Dissolved: false } buyer) return;

        if (!_entries.TryGetValue(cmd.Building, out var entry) || entry.Price != cmd.ExpectedPrice)
        {
            world.Post(cmd, Loc.Tr("That house is no longer for sale at that price."));
            return;
        }

        if (entry.SellerFaction == buyer.Index) return;

        if (ValidScope(world, data, entry, out var seller) is not { } scope || seller is null || world.Players.Reclaims.IsPending(cmd.Building))
        {
            _entries.Remove(cmd.Building);
            Revision++;
            string expired = Loc.Tr("The listing for {1} expired: the property changed.", entry.Name);
            world.Post(cmd, expired);
            if (seller is { Exists: true, Dissolved: false }) world.Post(seller, expired);
            return;
        }

        if (buyer.Money < entry.Price)
        {
            world.Post(cmd, Loc.Tr("You can't afford that."));
            return;
        }

        buyer.Money -= entry.Price;
        seller.Money += entry.Price;
        PropertyTransfers.Give(world, scope, buyer.Index);
        world.Players.Reclaims.Sold(data, cmd.Building, buyer.Index, entry.Price);
        _entries.Remove(cmd.Building);
        Revision++;

        world.Post(buyer, Loc.Tr("Bought {1} for c.{2,num}.", entry.Name, entry.Price));
        world.Post(seller, Loc.Tr("{1} bought {2} for c.{3,num}.", ClanMembership.FactionLabel(data, buyer), entry.Name, entry.Price));
    }

    #endregion

    #region Stepping and publishing

    /// <summary>
    /// Activates saved listings whose towns have registered and removes active listings whose seller dissolved or whose property changed.
    /// </summary>
    internal void Step(World world, PopulationData? data)
    {
        bool changed = false;
        if (_pendingSaved.Count > 0 && data is not null && ActivatePending(world, data)) changed = true;

        if (_entries.Count > 0)
        {
            bool buildingsChanged = world.Buildings.Revision != _checkedBuildingsRevision;
            if (buildingsChanged) _checkedBuildingsRevision = world.Buildings.Revision;
            if (RevalidateActive(world, data, buildingsChanged)) changed = true;
        }

        if (changed) Revision++;
    }

    /// <summary>
    /// Returns the published snapshot listings, cached by <see cref="Revision"/> and <see cref="Data.Gameplay.FactionRelations.Changes"/> so
    /// unchanged ticks allocate nothing.
    /// </summary>
    internal IReadOnlyList<HouseMarketListing> Published(World world, PopulationData? data)
    {
        long relations = data?.Relations.Changes ?? 0;
        if (_publishedRevision == Revision && _publishedRelations == relations) return _published;

        if (_entries.Count == 0)
        {
            _published = [];
        }
        else
        {
            _published = [.. _entries.Values
                .OrderBy(static e => e.TownName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(static e => e.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(static e => e.Price)
                .ThenBy(static e => e.Building, StringComparer.Ordinal)
                .Select(e => ToListing(world, data, e))];
        }

        _publishedRevision = Revision;
        _publishedRelations = relations;
        return _published;
    }

    /// <summary>
    /// Tries to activate pending saved listings whose town houses have now registered in <see cref="World.Fixtures"/>.
    /// </summary>
    bool ActivatePending(World world, PopulationData data)
    {
        bool activated = false;
        for (int i = _pendingSaved.Count - 1; i >= 0; i--)
        {
            var saved = _pendingSaved[i];
            if (_entries.ContainsKey(saved.Building))
            {
                _pendingSaved.RemoveAt(i);
                continue;
            }

            int factionIndex = data.FactionIndex(saved.SellerFactionId);
            if (world.Players.Of(factionIndex) is not { Exists: true, Dissolved: false } seller)
            {
                _pendingSaved.RemoveAt(i);
                continue;
            }

            if (TryCreateEntry(world, data, seller, saved.Building, saved.Price) is { } entry)
            {
                _entries[saved.Building] = entry;
                _pendingSaved.RemoveAt(i);
                activated = true;
                continue;
            }

            if (Registered(world, saved.Building)) _pendingSaved.RemoveAt(i);
        }

        return activated;
    }

    /// <summary>
    /// Drops any active listing whose seller dissolved or whose house is under a reclaim's notice, or, when <paramref name="buildingsChanged"/> is
    /// true, whose property scope changed.
    /// </summary>
    bool RevalidateActive(World world, PopulationData? data, bool buildingsChanged)
    {
        List<(string Building, string Name, PlayerFaction? Seller)>? stale = null;
        foreach (var entry in _entries.Values)
        {
            var seller = world.Players.Of(entry.SellerFaction);
            bool sellerValid = seller is { Exists: true, Dissolved: false } && (data is null || IdOf(data, seller) == entry.SellerFactionId);
            if (!sellerValid)
            {
                (stale ??= []).Add((entry.Building, entry.Name, null));
                continue;
            }

            if (world.Players.Reclaims.IsPending(entry.Building))
            {
                (stale ??= []).Add((entry.Building, entry.Name, seller));
                continue;
            }

            if (!buildingsChanged) continue;

            if (PropertyScope.Of(world, SaleProperty(world, entry.Building, seller!.Index), seller!.Index) is not { } scope
                || scope.Fingerprint != entry.Scope)
                (stale ??= []).Add((entry.Building, entry.Name, seller));
        }

        if (stale is null) return false;

        foreach (var (building, name, seller) in stale)
        {
            _entries.Remove(building);
            if (seller is not null)
                world.Post(seller, Loc.Tr("The listing for {1} expired: the property changed.", name));
        }

        return true;
    }

    #endregion

    #region Hashing and saving

    /// <summary>
    /// Adds open and pending listings to <paramref name="hasher"/> in deterministic ordinal key order; adds nothing while empty.
    /// </summary>
    internal void Hash(ref StateHasher hasher)
    {
        if (_entries.Count == 0 && _pendingSaved.Count == 0) return;

        hasher.Add(_entries.Count);
        foreach (var entry in _entries.Values.OrderBy(static e => e.Building, StringComparer.Ordinal))
        {
            hasher.Add(Rng.StableHash(entry.Building));
            hasher.Add(entry.SellerFaction);
            hasher.Add(Rng.StableHash(entry.SellerFactionId));
            hasher.Add(entry.Price);
            hasher.Add(entry.Scope);
        }

        hasher.Add(_pendingSaved.Count);
        foreach (var pending in _pendingSaved.OrderBy(static p => p.Building, StringComparer.Ordinal))
        {
            hasher.Add(Rng.StableHash(pending.Building));
            hasher.Add(Rng.StableHash(pending.SellerFactionId));
            hasher.Add(pending.Price);
        }
    }

    /// <summary>
    /// Captures active and still-pending listings for saving into <see cref="SaveGame.HouseListings"/>.
    /// </summary>
    internal IReadOnlyList<SavedHouseListing> Snapshot(PopulationData data)
    {
        if (_entries.Count == 0 && _pendingSaved.Count == 0) return [];

        var result = new List<SavedHouseListing>(_entries.Count + _pendingSaved.Count);
        foreach (var entry in _entries.Values)
        {
            string sellerId = data.Relations.FactionOf(entry.SellerFaction)?.Id ?? entry.SellerFactionId;
            if (sellerId.Length > 0) result.Add(new SavedHouseListing(entry.Building, sellerId, entry.Price));
        }

        foreach (var pending in _pendingSaved)
        {
            if (!_entries.ContainsKey(pending.Building) && pending.SellerFactionId.Length > 0) result.Add(pending);
        }

        result.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.Building, b.Building));
        return result;
    }

    /// <summary>
    /// Restores listings from a save, activating houses whose towns are already registered and queuing unloaded houses until they register.
    /// </summary>
    internal void Restore(World world, PopulationData data, IReadOnlyList<SavedHouseListing> saved)
    {
        bool hadEntries = _entries.Count > 0;
        _entries.Clear();
        _pendingSaved.Clear();
        _checkedBuildingsRevision = -1;
        _published = [];
        _publishedRevision = -1;
        _publishedRelations = -1;

        bool activated = false;
        foreach (var item in saved)
        {
            if (string.IsNullOrEmpty(item.Building) || string.IsNullOrEmpty(item.SellerFactionId)) continue;
            if (item.Price is < 1 or > MaxPrice) continue;

            int factionIndex = data.FactionIndex(item.SellerFactionId);
            if (world.Players.Of(factionIndex) is not { Exists: true, Dissolved: false } seller) continue;

            if (TryCreateEntry(world, data, seller, item.Building, item.Price) is { } entry)
            {
                _entries[item.Building] = entry;
                RemovePending(item.Building);
                activated = true;
            }
            else if (!Registered(world, item.Building))
            {
                RemovePending(item.Building);
                _pendingSaved.Add(item);
            }
        }

        if (hadEntries || activated) Revision++;
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Builds an active listing entry when <paramref name="seller"/> currently owns <paramref name="building"/> as a givable town house.
    /// </summary>
    static Entry? TryCreateEntry(World world, PopulationData data, PlayerFaction seller, string building, long price)
    {
        var property = SaleProperty(world, building, seller.Index);
        if (PropertyScope.Of(world, property, seller.Index) is not { } scope) return null;

        var position = world.Fixtures.PropertyPosition(building) ?? world.Buildings.Find(building)?.Position ?? Vector3.Zero;
        string townName = property.IsPlot && world.Buildings.FindTown(property.Town) is { } outpost ? outpost.Name : ResolveTownName(data, position);
        string sellerId = IdOf(data, seller);
        return new Entry(building, seller.Index, sellerId, price, scope.Fingerprint, scope.Name, townName, position, scope.Preview(world));
    }

    /// <summary>
    /// Re-verifies that <paramref name="entry"/>'s seller still exists, matches its saved faction id, and still owns the unchanged house scope.
    /// </summary>
    static PropertyScope? ValidScope(World world, PopulationData? data, Entry entry, out PlayerFaction? seller)
    {
        seller = world.Players.Of(entry.SellerFaction);
        if (seller is not { Exists: true, Dissolved: false }) return null;
        if (data is not null && IdOf(data, seller) != entry.SellerFactionId) return null;

        var property = SaleProperty(world, entry.Building, seller.Index);
        return PropertyScope.Of(world, property, seller.Index) is { } scope && scope.Fingerprint == entry.Scope ? scope : null;
    }

    /// <summary>
    /// The property a listing of <paramref name="building"/> by <paramref name="seller"/> sells: a house of an outpost when the building is one's
    /// root (<see cref="PropertyScope.SaleRefOf"/>), else the town house of that key.
    /// </summary>
    static PropertyRef SaleProperty(World world, string building, int seller) =>
        PropertyScope.SaleRefOf(world, building, seller) is { } property && property.Building == building ? property : PropertyRef.House(building);

    /// <summary>
    /// Whether <paramref name="building"/> is known to the world now (a registered town house, or a site): a saved listing of it that does not
    /// list again is dropped rather than kept pending.
    /// </summary>
    static bool Registered(World world, string building) =>
        world.Fixtures.PropertyOwner(building) is not null || world.Buildings.Find(building) is not null;

    /// <summary>
    /// Converts an internal listing entry into its wire-serializable snapshot DTO.
    /// </summary>
    static HouseMarketListing ToListing(World world, PopulationData? data, Entry entry)
    {
        string sellerName = data is not null && world.Players.Of(entry.SellerFaction) is { } seller
            ? ClanMembership.FactionLabel(data, seller)
            : "";
        return new HouseMarketListing(entry.Building, entry.Name, entry.TownName, entry.SellerFaction, sellerName, entry.Position, entry.Price,
            entry.Preview);
    }

    /// <summary>
    /// Returns the string id of human faction <paramref name="faction"/> (game data or clan).
    /// </summary>
    static string IdOf(PopulationData data, PlayerFaction faction) => data.Relations.FactionOf(faction.Index)?.Id ?? "";

    /// <summary>
    /// Finds the static town name containing <paramref name="position"/>, falling back to the nearest static town in <paramref name="data"/>.
    /// </summary>
    static string ResolveTownName(PopulationData data, Vector3 position)
    {
        int placed = data.TownAt(position);
        if (placed >= 0 && placed < data.Sites.Count) return data.Sites[placed].Town.Name;

        string best = "";
        float bestDistSq = float.MaxValue;
        for (int i = 0; i < data.Sites.Count; i++)
        {
            var site = data.Sites[i];
            float dx = site.Position.X - position.X;
            float dz = site.Position.Z - position.Z;
            float distSq = dx * dx + dz * dz;
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                best = site.Town.Name;
            }
        }

        return best;
    }

    /// <summary>
    /// Removes any pending saved entry matching <paramref name="building"/>.
    /// </summary>
    void RemovePending(string building)
    {
        for (int i = _pendingSaved.Count - 1; i >= 0; i--)
        {
            if (_pendingSaved[i].Building == building) _pendingSaved.RemoveAt(i);
        }
    }

    /// <summary>
    /// Internal state of one active house listing.
    /// </summary>
    /// <param name="Building">The town house's building key.</param>
    /// <param name="SellerFaction">The selling faction's index.</param>
    /// <param name="SellerFactionId">The selling faction's string id.</param>
    /// <param name="Price">The asking price in cats.</param>
    /// <param name="Scope">The <see cref="PropertyScope.Fingerprint"/> recorded at listing time.</param>
    /// <param name="Name">The house's display name.</param>
    /// <param name="TownName">The static town's name, or empty.</param>
    /// <param name="Position">The house's world position.</param>
    /// <param name="Preview">What a purchase of the house includes.</param>
    sealed record Entry(string Building, int SellerFaction, string SellerFactionId, long Price, ulong Scope, string Name, string TownName,
        Vector3 Position, PropertyPreview Preview);

    #endregion
}
