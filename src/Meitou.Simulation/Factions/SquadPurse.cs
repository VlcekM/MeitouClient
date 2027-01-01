using Meitou.Data.Save;

namespace Meitou.Simulation.Factions;

/// <summary>
/// A squad's cats and daily shopping and livestock checks. They follow the purse through unloading and saving.
/// </summary>
internal readonly record struct SquadPurse(long Money, int? ShoppingDay = null, int? AnimalDay = null)
{
    /// <summary>
    /// The Meitou-only PLATOON key for the last shopping budget check.
    /// </summary>
    const string DayKey = "meitou shopping day";

    /// <summary>
    /// The last day the squad checked its animals for sale.
    /// </summary>
    const string AnimalDayKey = "meitou animal restock day";

    /// <summary>
    /// Restore the purse and any daily checks.
    /// </summary>
    internal static SquadPurse Read(SavePlatoon platoon) =>
        new(platoon.Money, ReadDay(platoon, DayKey), ReadDay(platoon, AnimalDayKey));

    /// <summary>
    /// A missing key marks a check that has never run.
    /// </summary>
    static int? ReadDay(SavePlatoon platoon, string key) => platoon.Record.Ints.TryGetValue(key, out int day) ? day : null;

    /// <summary>
    /// Save the balance in the original's 32-bit money field and the last daily checks alongside it.
    /// </summary>
    internal void Write(SavePlatoon platoon)
    {
        platoon.Money = (int)Math.Clamp(Money, int.MinValue, int.MaxValue);

        WriteDay(platoon, DayKey, ShoppingDay);
        WriteDay(platoon, AnimalDayKey, AnimalDay);
    }

    /// <summary>
    /// Keep a reused platoon record clear of stale dates.
    /// </summary>
    static void WriteDay(SavePlatoon platoon, string key, int? day)
    {
        if (day.HasValue) platoon.Record.Ints[key] = day.Value;
        else platoon.Record.Ints.Remove(key);
    }

    /// <summary>
    /// Preserve the original hash for a purse without daily checks.
    /// </summary>
    internal void Hash(ref StateHasher hasher)
    {
        hasher.Add(Money);
        if (ShoppingDay is { } day) hasher.Add(day);
        if (AnimalDay is { } restock)
        {
            hasher.Add(0x414E494D);
            hasher.Add(restock);
        }
    }
}
