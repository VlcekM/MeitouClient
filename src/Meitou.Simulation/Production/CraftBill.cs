using Meitou.Data.Gameplay.Construction;
using Meitou.Simulation.Trading;

namespace Meitou.Simulation.Production;

/// <summary>
/// Player-editable bill settings. A null stock target selects fixed-quantity production.
/// </summary>
public sealed record CraftBillSettings(string Name, int Remaining, int? StockTarget = null, int? ResumeAt = null)
{
    /// <summary>
    /// Sentinel <see cref="StockGrade"/> meaning default grade filtering: weapons count only items of the craft's broad grade
    /// (<see cref="ShopQuality.WeaponGrade"/>), while other crafts count all grades.
    /// </summary>
    public const sbyte DefaultStockGrade = -1;

    /// <summary>
    /// Sentinel <see cref="StockGrade"/> meaning count all grades regardless of item type.
    /// </summary>
    public const sbyte AnyStockGrade = -2;

    /// <summary>
    /// Grade filter for stock-target bills: <see cref="DefaultStockGrade"/> (weapon broad grade / any for others), <see cref="AnyStockGrade"/>
    /// (any grade), or <c>0..5</c> (<see cref="ShopQuality"/>).
    /// </summary>
    public sbyte StockGrade { get; init; } = DefaultStockGrade;

    /// <summary>
    /// When true and <see cref="StockGrade"/> is <c>0..4</c>, only items of that exact broad grade count toward stock; otherwise that grade or
    /// higher counts.
    /// </summary>
    public bool ExactGrade { get; init; }

    /// <summary>
    /// Keeps names bounded, the restart threshold below the stock target, and the grade filter within valid bounds.
    /// </summary>
    internal CraftBillSettings Normalize()
    {
        string name = new((Name ?? "").Where(ch => !char.IsControl(ch)).Take(80).ToArray());
        int? target = StockTarget is int amount ? Math.Max(0, amount) : null;
        int? resume = target is > 0 && ResumeAt is int threshold ? Math.Clamp(threshold, 0, target.Value - 1) : null;
        sbyte grade = (sbyte)Math.Clamp((int)StockGrade, AnyStockGrade, ShopQuality.MaxGrade);
        bool exact = grade >= 0 && grade < ShopQuality.MaxGrade && ExactGrade;
        return new(name.Trim(), Math.Max(0, Remaining), target, resume) { StockGrade = grade, ExactGrade = exact };
    }

    /// <summary>
    /// Resolves the effective grade filter (<see cref="ShopQuality.Any"/> when counting all grades, else <c>0..5</c>) and exact flag for a craft of
    /// <paramref name="kind"/> at <paramref name="optionLevel"/>.
    /// </summary>
    public static (sbyte Grade, bool Exact) EffectiveGradeFilter(CraftKind kind, int optionLevel, sbyte stockGrade, bool exactGrade)
    {
        if (!SupportsGradeFilter(kind) || stockGrade == AnyStockGrade) return (ShopQuality.Any, false);
        if (stockGrade == DefaultStockGrade)
            return kind == CraftKind.Weapon ? ((sbyte)ShopQuality.WeaponGrade(optionLevel), true) : (ShopQuality.Any, false);

        sbyte clamped = (sbyte)Math.Clamp((int)stockGrade, 0, ShopQuality.MaxGrade);
        return (clamped, exactGrade || clamped >= ShopQuality.MaxGrade);
    }

    /// <summary>
    /// Whether crafts of <paramref name="kind"/> produce graded gear that supports grade-filtered stock counting.
    /// </summary>
    public static bool SupportsGradeFilter(CraftKind kind) =>
        kind is CraftKind.Weapon or CraftKind.Armour or CraftKind.Crossbow or CraftKind.Robotics;

    /// <summary>
    /// Counts settlement stock matching <paramref name="record"/> under <paramref name="settings"/>'s grade filter.
    /// </summary>
    public static int CountStock(IReadOnlyDictionary<string, int> baseStock, IReadOnlyDictionary<string, int> gradedStock, CraftKind kind,
        string record, int optionLevel, CraftBillSettings settings)
    {
        var (grade, exact) = EffectiveGradeFilter(kind, optionLevel, settings.StockGrade, settings.ExactGrade);
        if (grade < 0) return baseStock.GetValueOrDefault(record);
        if (exact) return gradedStock.GetValueOrDefault(CraftStock.GradeKey(record, grade));

        long total = 0;
        for (int g = grade; g <= ShopQuality.MaxGrade; g++)
            total += gradedStock.GetValueOrDefault(CraftStock.GradeKey(record, g));

        return (int)Math.Min(total, int.MaxValue);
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
    /// What a fixed bill makes each round while its bench repeats the queue (<see cref="CraftState.Repeat"/>): the count it was last given, kept as
    /// <see cref="CraftBillSettings.Remaining"/> counts down. 0: it is not made again.
    /// </summary>
    public int Amount { get; init; } = Settings.Remaining;

    /// <summary>
    /// The bill back at its full <see cref="Amount"/> for the queue's next round, or null when it is not a finished fixed bill with an amount.
    /// </summary>
    internal CraftBill? NextRound() =>
        Settings is { StockTarget: null, Remaining: 0 } && Amount > 0 ? this with { Settings = Settings with { Remaining = Amount } } : null;

    /// <summary>
    /// The bill with a player's <paramref name="settings"/>: a new fixed count is its new <see cref="Amount"/>, and a changed target or threshold
    /// lifts the stock pause.
    /// </summary>
    internal CraftBill Edited(CraftBillSettings settings, bool preserveRemaining)
    {
        var next = settings.Normalize();
        if (preserveRemaining) next = next with { Remaining = Settings.Remaining };
        bool keepPause = next.StockTarget == Settings.StockTarget && next.ResumeAt == Settings.ResumeAt;
        return this with
        {
            Settings = next,
            StockPaused = keepPause && StockPaused,
            Amount = preserveRemaining ? Amount : next.Remaining,
        };
    }

    /// <summary>
    /// The bill a quantity arrow moved by <paramref name="delta"/>: its stock target, or its remaining count and with it its
    /// <see cref="Amount"/>, which a count taken to zero ends and a finished bill starts anew.
    /// </summary>
    internal CraftBill Adjusted(int delta)
    {
        int quantity = AdjustCraftBill.AdjustQuantity(Settings.StockTarget ?? Settings.Remaining, delta);
        if (Settings.StockTarget.HasValue) return Edited(Settings with { StockTarget = quantity }, preserveRemaining: true);

        bool underWay = quantity > 0 && Settings.Remaining > 0;
        int amount = underWay ? Math.Max(quantity, AdjustCraftBill.AdjustQuantity(Amount, delta)) : quantity;
        return Edited(Settings with { Remaining = quantity }, preserveRemaining: false) with { Amount = amount };
    }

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
