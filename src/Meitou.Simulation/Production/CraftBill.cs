namespace Meitou.Simulation.Production;

/// <summary>
/// Player-editable bill settings. A null stock target selects fixed-quantity production.
/// </summary>
public sealed record CraftBillSettings(string Name, int Remaining, int? StockTarget = null, int? ResumeAt = null)
{
    /// <summary>
    /// Keeps names bounded and the restart threshold below the stock target.
    /// </summary>
    internal CraftBillSettings Normalize()
    {
        string name = new((Name ?? "").Where(ch => !char.IsControl(ch)).Take(80).ToArray());
        int? target = StockTarget is int amount ? Math.Max(0, amount) : null;
        int? resume = target is > 0 && ResumeAt is int threshold ? Math.Clamp(threshold, 0, target.Value - 1) : null;
        return new(name.Trim(), Math.Max(0, Remaining), target, resume);
    }
}

/// <summary>
/// A persistent crafting bill. Its identity survives changes to its name, settings and queue position.
/// </summary>
public sealed record CraftBill(Guid Id, CraftBillSettings Settings, bool StockPaused = false)
{
    /// <summary>
    /// Whether this bill should be considered for work.
    /// </summary>
    public bool Active => Settings.StockTarget is int target ? target > 0 && !StockPaused : Settings.Remaining > 0;

    /// <summary>
    /// Updates the stock latch. A paused bill with a restart threshold stays paused until stock reaches that threshold.
    /// </summary>
    internal CraftBill WithStock(int stock)
    {
        if (Settings.StockTarget is not int target) return this;

        bool paused = stock >= target || StockPaused && Settings.ResumeAt is int threshold && stock > threshold;
        return paused == StockPaused ? this : this with { StockPaused = paused };
    }
}
