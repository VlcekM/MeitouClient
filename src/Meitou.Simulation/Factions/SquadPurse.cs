using Meitou.Data.Save;

namespace Meitou.Simulation.Factions;

/// <summary>
/// A squad's cats and the game day its shopping budget was last checked. Both follow the purse through unloading and saving.
/// </summary>
internal readonly record struct SquadPurse(long Money, int? ShoppingDay = null)
{
    /// <summary>
    /// The Meitou-only PLATOON key for the last shopping budget check.
    /// </summary>
    const string DayKey = "meitou shopping day";

    /// <summary>
    /// Restore the purse, including a previous check on a server that enabled shopping budgets.
    /// </summary>
    internal static SquadPurse Read(SavePlatoon platoon) =>
        new(platoon.Money, platoon.Record.Ints.TryGetValue(DayKey, out int day) ? day : null);

    /// <summary>
    /// Save the balance in the original's 32-bit money field and the last budget check alongside it.
    /// </summary>
    internal void Write(SavePlatoon platoon)
    {
        platoon.Money = (int)Math.Clamp(Money, int.MinValue, int.MaxValue);

        if (ShoppingDay is { } day) platoon.Record.Ints[DayKey] = day;
        else platoon.Record.Ints.Remove(DayKey);
    }

    /// <summary>
    /// Preserve the original hash for a purse that has never had a shopping budget.
    /// </summary>
    internal void Hash(ref StateHasher hasher)
    {
        hasher.Add(Money);
        if (ShoppingDay is { } day) hasher.Add(day);
    }
}
