using Meitou.Simulation;
using Meitou.Simulation.Construction;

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
    /// Only the viewer's taxable houses, including those rented out.
    /// </summary>
    internal readonly FactionPropertyEntry[] Houses;

    /// <summary>
    /// Combined assessment before applying the rate.
    /// </summary>
    internal readonly decimal Total;

    /// <summary>
    /// Use the same rate and assessment as the nightly charge.
    /// </summary>
    internal UpkeepEstimate(WorldSnapshot snapshot)
    {
        _rate = PropertyUpkeep.Rate(snapshot.Rules.TownPropertyUpkeepPercent);
        Houses = snapshot.FactionProperties.Where(p => p.UpkeepValue > 0).ToArray();
        Total = Houses.Sum(p => (decimal)p.UpkeepValue);
    }

    /// <summary>
    /// The rate and which settlements it covers.
    /// </summary>
    internal string Rule => Loc.Tr("Houses in NPC towns cost {1,num}% of their assessed value per game day in upkeep.", _rate * 100);

    /// <summary>
    /// Compact rate label for the faithful ledger.
    /// </summary>
    internal string Rate => Loc.Tr("{1,num}% / day", _rate * 100);

    /// <summary>
    /// Amount before rounding to whole cats at settlement.
    /// </summary>
    internal string Daily(decimal value) => Loc.Tr("c.{1,num}", value * _rate);
}
