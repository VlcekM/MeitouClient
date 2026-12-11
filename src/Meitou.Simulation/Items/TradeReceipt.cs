namespace Meitou.Simulation.Items;

/// <summary>
/// Transient trade-window lifetime; closing it invalidates even receipts on moved items. Never saved.
/// </summary>
internal sealed class TradeSession
{
    /// <summary>
    /// Whether the trade window is still open (receipts of a closed one no longer count).
    /// </summary>
    public bool Active { get; set; } = true;
}

/// <summary>
/// Exact paid coins per unit, retained through stack splits. Sell is the direction that undoes the trade. A receipt covers the first
/// <see cref="Units"/> units of its stack, which may hold more: as the original's buy-back count per item (<c>FUN_14070e3b0</c>), units the open
/// trade moved join stacks with other units, and units leave a stack receipt first.
/// </summary>
internal sealed record TradeReceipt(TradeSession Session, bool Sell, long[] Coins)
{
    /// <summary>
    /// The units the receipt covers.
    /// </summary>
    public int Units => Coins.Length;
    /// <summary>
    /// The coins paid for the first <paramref name="units"/> units.
    /// </summary>
    public long Price(int units) => Coins.Take(units).Sum();
    /// <summary>
    /// The receipt of the first <paramref name="units"/> units (a split's); null when that is none.
    /// </summary>
    public TradeReceipt? Take(int units) => units <= 0 ? null : this with { Coins = Coins.Take(units).ToArray() };
    /// <summary>
    /// The receipt without the first <paramref name="units"/> units; null when none are left.
    /// </summary>
    public TradeReceipt? Skip(int units) => units >= Coins.Length ? null : this with { Coins = Coins.Skip(units).ToArray() };
    /// <summary>
    /// Units of the same trade and direction share a stack: their coins join.
    /// </summary>
    public bool Joins(TradeReceipt other) => ReferenceEquals(Session, other.Session) && Sell == other.Sell;
    /// <summary>
    /// The receipt with <paramref name="other"/>'s coins after its own.
    /// </summary>
    public TradeReceipt Append(TradeReceipt other) => this with { Coins = [.. Coins, .. other.Coins] };

    /// <summary>
    /// The one way two stacks' receipts combine when units of <paramref name="coming"/>'s stack join <paramref name="kept"/>'s (the original moves
    /// the buy-back count with the units, <c>FUN_14070f0d0</c>): either alone stays; two of the same trade and direction join their coins; of the
    /// other direction (units of a sale meeting bought ones) the kept stack's stays and the coming units trade at the market from then on.
    /// </summary>
    public static TradeReceipt? Join(TradeReceipt? kept, TradeReceipt? coming) =>
        kept is null ? coming
            : coming is null || !kept.Joins(coming) ? kept
            : kept.Append(coming);
}
