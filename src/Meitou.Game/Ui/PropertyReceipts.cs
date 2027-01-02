using Meitou.Data.Save;
using Meitou.Simulation.Session;

namespace Meitou.Game.Ui;

/// <summary>
/// Shared formatting and totals for the faction ledger in both property panels.
/// </summary>
internal static class PropertyReceipts
{
    /// <summary>
    /// Time of settlement using the game's day and clock conventions.
    /// </summary>
    internal static string Time(PropertyTransaction row)
    {
        var clock = new GameClock(row.Hours, (long)Math.Floor(row.Hours / 24));
        return Loc.Tr("Day {1} | {2}", clock.Day, clock.TimeText);
    }

    /// <summary>
    /// Ledger categories. The sign of a transfer depends on which side is viewing it.
    /// </summary>
    internal static string Label(PropertyTransaction row) => row.Kind switch
    {
        PropertyTransactionKind.Founding => Loc.Tr("Outpost founding"),
        PropertyTransactionKind.Property => Loc.Tr("Property upkeep"),
        PropertyTransactionKind.Buildings => Loc.Tr("Building upkeep"),
        PropertyTransactionKind.Sale or PropertyTransactionKind.TownSale => Loc.Tr("Gross sales"),
        PropertyTransactionKind.TaxIncome => Loc.Tr("Tax income"),
        PropertyTransactionKind.Rent => Loc.Tr("Rent"),
        PropertyTransactionKind.Refund => Loc.Tr("Rent refund"),
        PropertyTransactionKind.House => row.Amount < 0 ? Loc.Tr("House purchase") : Loc.Tr("House sale"),
        _ => throw new ArgumentOutOfRangeException(nameof(row)),
    };

    /// <summary>
    /// The charge withheld from the sale in the same row.
    /// </summary>
    internal static string Charge(PropertyTransaction row) =>
        row.Kind == PropertyTransactionKind.TownSale ? Loc.Tr("Sales tax paid") : Loc.Tr("Shop fees");

    /// <summary>
    /// Explicit signs keep the direction visible without relying on colour.
    /// </summary>
    internal static string Amount(decimal cats) => cats switch
    {
        > 0 => Loc.Tr("+c.{1,num}", cats),
        < 0 => Loc.Tr("-c.{1,num}", -cats),
        _ => Loc.Tr("c.{1,num}", 0),
    };

    /// <summary>
    /// Totals cover all retained transactions, independent of scrolling and pagination.
    /// </summary>
    internal static IEnumerable<(string Label, decimal Cats)> Totals(IReadOnlyList<PropertyTransaction> rows)
    {
        decimal income = 0;
        decimal costs = 0;
        foreach (var row in rows)
        {
            if (row.Amount > 0) income += row.Amount;
            else costs += row.Amount;

            costs -= row.Withheld;
        }

        yield return (Loc.Tr("Income"), income);
        yield return (Loc.Tr("Expenses"), costs);
        yield return (Loc.Tr("Net"), income + costs);
    }
}
