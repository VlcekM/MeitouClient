using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Player;

namespace Meitou.Game.Ui;

/// <summary>
/// Current holdings at the server's daily rate, before carry and any shortfall. Historical payments stay in the transaction list.
/// </summary>
internal sealed class UpkeepEstimate
{
    /// <summary>
    /// Fraction of assessed value charged per day.
    /// </summary>
    readonly decimal _rate;

    /// <summary>
    /// Effective tier fees, absent when outpost upkeep is disabled.
    /// </summary>
    readonly OutpostPrices? _prices;

    /// <summary>
    /// Use the full list, regardless of sorting or filters in Plots.
    /// </summary>
    readonly WorldSnapshot _snapshot;

    /// <summary>
    /// Taxable houses and active outposts subject to a tier schedule.
    /// </summary>
    internal readonly FactionPropertyEntry[] Properties;

    /// <summary>
    /// Combined assessment before applying the rate.
    /// </summary>
    internal readonly decimal Total;

    /// <summary>
    /// Combined daily fee, including tier prices and expansion surcharges.
    /// </summary>
    internal readonly string DailyTotal;

    /// <summary>
    /// Use the same rate and assessment as the nightly charge.
    /// </summary>
    internal UpkeepEstimate(WorldSnapshot snapshot)
    {
        _snapshot = snapshot;
        _rate = PropertyUpkeep.Rate(snapshot.Rules.TownPropertyUpkeepPercent);
        _prices = snapshot.Rules.OutpostUpkeep;
        Properties = snapshot.FactionProperties
            .Where(p => p.UpkeepValue > 0 || _prices is not null && p.Kind == FactionPropertyKind.Outpost)
            .ToArray();
        Total = Properties.Sum(p => (decimal)p.UpkeepValue);
        DailyTotal = Loc.Tr("c.{1,num}", Properties.Sum(Charge));
    }

    /// <summary>
    /// The rate and which settlements it covers.
    /// </summary>
    internal string Rule => Loc.Tr("Houses in NPC towns cost {1,num}% of their assessed value per game day in upkeep while online.", _rate * 100);

    /// <summary>
    /// Compact rate label for the faithful ledger.
    /// </summary>
    internal string Rate => Loc.Tr("{1,num}% / day", _rate * 100);

    /// <summary>
    /// The second line of the ledger explains which tier price applies.
    /// </summary>
    internal string OutpostRule => _prices is null
        ? Loc.Tr("Outposts are exempt. Landlords pay for rented houses.")
        : Schedule(_prices, _snapshot.Viewer.Mode == PlayerMode.FreeClans);

    /// <summary>
    /// Daily prices in tier order for the ledger and Clans guide.
    /// </summary>
    internal static string Schedule(OutpostPrices prices, bool clans = true) => clans
        ? Loc.Tr("Tiers 0-3: {1,num}/{2,num}/{3,num}/{4,num} cats/day + {5,num} per earlier outpost.",
            prices.Tier0, prices.Tier1, prices.Tier2, prices.Tier3, OutpostPrices.ExpansionStep)
        : Loc.Tr("Outposts per day (tiers 0-3)  {1,num} / {2,num} / {3,num} / {4,num} cats", prices.Tier0, prices.Tier1, prices.Tier2, prices.Tier3);

    /// <summary>
    /// Town numbers follow registry order. The oldest active outpost has no surcharge.
    /// </summary>
    internal static long OutpostDaily(WorldSnapshot snapshot, FactionPropertyEntry entry)
    {
        int earlier = snapshot.FactionProperties.Count(p => p.Kind == FactionPropertyKind.Outpost && p.TownNumber < entry.TownNumber);
        return snapshot.Rules.OutpostUpkeep!.Daily(entry.TownLevel, earlier, snapshot.Viewer.Mode);
    }

    /// <summary>
    /// An outpost is its own location, so identify its kind instead of repeating its name.
    /// </summary>
    internal static string Location(FactionPropertyEntry entry) =>
        entry.Kind == FactionPropertyKind.Outpost ? Loc.Tr("Outpost") : entry.LocationName;

    /// <summary>
    /// Show the basis of each charge alongside its price.
    /// </summary>
    internal static string Basis(FactionPropertyEntry entry) => entry.Kind == FactionPropertyKind.Outpost
        ? Loc.Tr("Tier {1}", entry.TownLevel)
        : Loc.Tr("c.{1,num}", entry.UpkeepValue);

    /// <summary>
    /// Amount before rounding to whole cats at settlement.
    /// </summary>
    internal string Daily(FactionPropertyEntry entry) => Loc.Tr("c.{1,num}", Charge(entry));

    /// <summary>
    /// The percentage applies only to houses.
    /// </summary>
    decimal Charge(FactionPropertyEntry entry) => entry.Kind == FactionPropertyKind.Outpost
        ? OutpostDaily(_snapshot, entry)
        : entry.UpkeepValue * _rate;
}
