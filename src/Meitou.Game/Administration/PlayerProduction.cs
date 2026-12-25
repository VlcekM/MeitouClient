using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;
using Meitou.Simulation.Production;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Administration;

/// <summary>
/// One faction's production and trade deltas. Retain fractional costs until reporting to avoid rounding each recipe input.
/// </summary>
sealed record GdpRow(string Day, string Id, string Name, double Mining = 0, double Agriculture = 0, double Manufacturing = 0,
    double Construction = 0, long Imports = 0, long Exports = 0)
{
    /// <summary>
    /// Cross-faction sales are shown separately and never added to production.
    /// </summary>
    internal double Output => Mining + Agriculture + Manufacturing + Construction;
}

/// <summary>
/// Fixed-price production accounting for the current monitoring interval. The caller resolves only human factions.
/// </summary>
sealed class PlayerProduction
{
    /// <summary>
    /// Per-faction increments since the previous flush.
    /// </summary>
    readonly Dictionary<string, GdpRow> _rows = new(StringComparer.Ordinal);

    /// <summary>
    /// Record values of ordinary, ungraded materials in the current world.
    /// </summary>
    readonly Dictionary<string, int> _prices = new(StringComparer.Ordinal);

    /// <summary>
    /// Reuse the game's no-trader valuation, independent of regional prices and actual deals.
    /// </summary>
    Market? _market;

    /// <summary>
    /// A world replacement may change the loaded mods. Keep amounts already earned at their original prices.
    /// </summary>
    internal void Attach(PopulationData? data, ulong seed)
    {
        _prices.Clear();
        _market = data is null ? null : new Market(data, seed);
    }

    /// <summary>
    /// Start with the unflushed totals for the owner.
    /// </summary>
    internal GdpRow Row(string day, string id, string name) =>
        _rows.TryGetValue(id, out var row) ? row : new GdpRow(day, id, name);

    /// <summary>
    /// Snapshot immutable deltas for readers and the asynchronous writer.
    /// </summary>
    internal GdpRow[] Snapshot() => [.. _rows.Values];

    /// <summary>
    /// Called once ownership passes to a flush batch.
    /// </summary>
    internal void Clear() => _rows.Clear();

    /// <summary>
    /// Treat a completed counter sale as an import for the payer and an export for the supplier.
    /// </summary>
    internal void Trade(GdpRow buyer, GdpRow seller, long amount)
    {
        if (buyer.Id == seller.Id) return;

        _rows[buyer.Id] = buyer with { Imports = buyer.Imports + amount };
        _rows[seller.Id] = seller with { Exports = seller.Exports + amount };
    }

    /// <summary>
    /// Charge only physical irrigation units drawn from storage. Rain supplies no purchased input.
    /// </summary>
    internal void Irrigate(GdpRow row, string item) =>
        _rows[row.Id] = row with { Agriculture = row.Agriculture - Price(item) };

    /// <summary>
    /// Value completed units after capacity limits. Work in progress and transfers between containers earn nothing.
    /// </summary>
    internal void Produce(GdpRow row, Machine machine, int count, ItemInstance? crafted)
    {
        if (_market is null) return;

        double value = crafted is not null ? _market.UnitValue(crafted) : Price(machine.Output!.Recipe.Item);
        value *= count;
        if (machine.Farm is not null)
        {
            _rows[row.Id] = row with { Agriculture = row.Agriculture + value };
            return;
        }

        if (machine.Data.IsFurnace && machine.Storage is { } storage)
        {
            foreach (var item in storage.Items) value -= (double)_market.UnitValue(item) * item.Quantity;
        }
        else
        {
            foreach (var input in machine.Inputs)
                if (input.Rate > 0) value -= (double)input.Rate * count * Price(input.Item);
        }

        bool mine = machine.Data.Function is MachineData.MineFunction or MachineData.NaturalMineFunction;
        _rows[row.Id] = mine
            ? row with { Mining = row.Mining + value }
            : row with { Manufacturing = row.Manufacturing + value };
    }

    /// <summary>
    /// Value new construction using the existing property assessment less materials.
    /// </summary>
    internal void Build(GdpRow row, PopulationData data, BuildSite site)
    {
        double value = HouseReclaims.ValueOf(data, site.Record);
        foreach (var material in site.Materials) value -= (double)material.Required * Price(material.Item);

        _rows[row.Id] = row with { Construction = row.Construction + value };
    }

    /// <summary>
    /// Ignore missing item records. Crafted gear is valued individually outside this cache.
    /// </summary>
    int Price(string record)
    {
        if (_prices.TryGetValue(record, out int price)) return price;
        if (_market is null) return 0;

        price = _market.Items.Create(record) is { } unit ? _market.UnitValue(unit) : 0;
        _prices[record] = price;
        return price;
    }
}
