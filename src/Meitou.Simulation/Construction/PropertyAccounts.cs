using Meitou.Data.Save;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;

namespace Meitou.Simulation.Construction;

/// <summary>
/// Daily receipts scoped to the faction viewing each property. Published records are immutable.
/// </summary>
internal sealed class PropertyAccounts
{
    /// <summary>
    /// Day represented by the entries.
    /// </summary>
    int _day = int.MinValue;

    /// <summary>
    /// Houses use a building key and outposts use a town number, as in FactionProperties.
    /// </summary>
    readonly Dictionary<(int Faction, string Building, int Town), PropertyFinances> _entries = [];

    /// <summary>
    /// Moves whenever daily property account totals change.
    /// </summary>
    internal long Revision { get; private set; }

    /// <summary>
    /// Returns only current activity without changing the simulation during publication.
    /// </summary>
    internal PropertyFinances? For(World world, int faction, string building, int town) =>
        world.Settings.Server is not null && _day == PropertyUpkeep.CurrentDay(world)
            ? _entries.GetValueOrDefault((faction, building, town))
            : null;

    /// <summary>
    /// Credit the full sale price, including orders filled by a visiting seller. Retain the actual credit if the purse reached its limit.
    /// </summary>
    internal void SettleSale(World world, BuildSite? site, PlayerFaction seller, long price)
    {
        if (price <= 0) return;

        long before = seller.Money;
        seller.Money = before > long.MaxValue - price ? long.MaxValue : before + price;
        if (world.Settings.Server is null) return;

        long proceeds = seller.Money - before;
        var town = PropertyUpkeep.ResolvePlayerTown(world, site);
        var kind = town is null ? PropertyTransactionKind.Sale : PropertyTransactionKind.TownSale;
        string building = site is null ? "" : PropertyScope.RootKey(world, world.Buildings, site, site.Id);
        string name = site is null ? "" : Trading.PlayerShops.NameOf(world, building);
        world.Players.Upkeep.Ledger.Record(world, seller.Index, kind, name, proceeds);
        if (site is null) return;

        var amounts = new PropertyFinances(0, 0, price, 0, 0, 0, proceeds);
        if (town is not null && town.Owner == seller.Index) Add(world, seller.Index, "", town.Number, amounts);
        else Add(world, seller.Index, building, 0, amounts);
    }

    /// <summary>
    /// Split the amount actually deducted by cumulative weight so whole-cat shares always sum to the payment.
    /// </summary>
    internal void Allocate(World world, int faction, long paid, decimal total, List<(string Key, int Town, decimal Weight)> shares)
    {
        if (paid <= 0) return;

        decimal cumulative = 0;
        long allocated = 0;
        foreach (var (key, town, weight) in shares)
        {
            cumulative += weight;
            long target = cumulative == total ? paid : (long)decimal.Floor(cumulative / total * paid);
            long part = target - allocated;
            if (part <= 0) continue;

            allocated = target;
            Add(world, faction, key, town, new PropertyFinances(part, 0, 0, 0, 0, 0, 0));
        }
    }

    /// <summary>
    /// Start a fresh ledger on the first transaction after midnight.
    /// </summary>
    void Add(World world, int faction, string building, int town, PropertyFinances amount)
    {
        int day = PropertyUpkeep.CurrentDay(world);
        if (day != _day)
        {
            _entries.Clear();
            _day = day;
        }

        var key = (faction, building, town);
        _entries[key] = _entries.TryGetValue(key, out var previous) ? Combine(previous, amount) : amount;
        Revision++;
    }

    /// <summary>
    /// Combine receipts without overflowing on repeated high-value trades.
    /// </summary>
    internal static PropertyFinances Combine(PropertyFinances a, PropertyFinances b) =>
        new(Sum(a.PropertyPaid, b.PropertyPaid), Sum(a.BuildingPaid, b.BuildingPaid), Sum(a.Sales, b.Sales),
            Sum(a.Fees, b.Fees), Sum(a.TaxPaid, b.TaxPaid), Sum(a.TaxReceived, b.TaxReceived), Sum(a.Proceeds, b.Proceeds));

    /// <summary>
    /// Clamp a daily total to the currency range.
    /// </summary>
    static long Sum(long a, long b) => (long)Math.Clamp((decimal)a + b, 0, long.MaxValue);

    /// <summary>
    /// Save stable faction identities alongside the billing day.
    /// </summary>
    internal SavedPropertyAccount[] Snapshot(World world, PopulationData data, int day)
    {
        if (day != _day) return [];

        List<SavedPropertyAccount> rows = [];
        foreach (var (key, amounts) in _entries)
        {
            string instance = "";
            if (key.Town != 0)
            {
                var town = world.Buildings.FindTown(key.Town);
                if (town is null || town.Owner != key.Faction) continue;

                var id = town.SaveInstance ?? ClanOutpostKeys.InstanceOf(world, data, CampaignTown.OfPlayer(key.Town));
                if (string.IsNullOrEmpty(id)) continue;

                instance = id;
            }

            rows.Add(new SavedPropertyAccount(HouseReclaims.IdOf(data, key.Faction), key.Building, instance, amounts));
        }

        return [.. rows];
    }

    /// <summary>
    /// Resolve outposts by persistent instance id because their numeric keys can change on load.
    /// </summary>
    internal void Restore(World world, PopulationData data, SavedPropertyUpkeep? saved)
    {
        _entries.Clear();
        _day = saved?.LastDay ?? int.MinValue;
        Revision++;
        if (saved is null) return;

        foreach (var account in saved.Accounts)
        {
            int faction = data.FactionIndex(account.Faction);
            if (faction < 0) continue;

            int number = 0;
            if (account.Town.Length > 0)
            {
                var town = ClanOutpostKeys.TownOf(world, CampaignTown.None, account.Town);
                if (town.PlayerTown <= 0) continue;

                number = town.PlayerTown;
            }

            _entries[(faction, account.Building, number)] = account.Amounts;
        }
    }
}
