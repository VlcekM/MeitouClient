namespace Meitou.Data.Gameplay.Construction;

/// <summary>
/// The buildings Meitou adds to the game data or to its research behind a world switch: the copper drills (<see cref="CopperDrills"/>) and the
/// stock town buildings and their copies (<see cref="StockBuildings"/>). The one way to tell whether such a building is held back and to take the
/// held-back ones out of a set of unlocked buildings; never test <see cref="CopperDrills.Ids"/> or <see cref="StockBuildings.Ids"/> for it
/// directly, so the build menu, the placement check, the research screen and the blueprint tooltip agree.
/// </summary>
public static class BuiltInBuildings
{
    /// <summary>
    /// The copper drills' ids.
    /// </summary>
    static readonly HashSet<string> Drills = new(CopperDrills.Ids, StringComparer.Ordinal);

    /// <summary>
    /// The stock town buildings' ids, copies and town records.
    /// </summary>
    static readonly HashSet<string> Stock = new(StockBuildings.Ids, StringComparer.Ordinal);

    /// <summary>
    /// Whether <paramref name="id"/> is a building Meitou added to <paramref name="db"/> or listed in a research
    /// (<see cref="GameDatabase.BuiltInRecords"/>) that the switches hold back: a copper drill with <paramref name="copperDrills"/> off, a stock town
    /// building with <paramref name="stockBuildings"/> off. A record a mod made under the same id, or a town building a mod already unlocks, is never
    /// held back.
    /// </summary>
    public static bool Withheld(GameDatabase db, string id, bool copperDrills, bool stockBuildings)
    {
        bool switchedOff = (!copperDrills && Drills.Contains(id)) || (!stockBuildings && Stock.Contains(id));
        return switchedOff && db.BuiltInRecords.Contains(id);
    }

    /// <summary>
    /// Whether a research's unlock of <paramref name="id"/> through its <paramref name="field"/> is left out of what the research screen and the
    /// blueprint tooltip list: an <c>enable buildings</c> entry <see cref="Withheld"/> holds back.
    /// </summary>
    public static bool HiddenUnlock(GameDatabase db, string field, string id, bool copperDrills, bool stockBuildings) =>
        field == "enable buildings" && Withheld(db, id, copperDrills, stockBuildings);

    /// <summary>
    /// <paramref name="unlocked"/> without the buildings <see cref="Withheld"/> holds back: what the build menu offers. The set itself when it holds
    /// none of them.
    /// </summary>
    public static IReadOnlySet<string> Offered(GameDatabase db, IReadOnlySet<string> unlocked, bool copperDrills, bool stockBuildings)
    {
        if (!unlocked.Any(id => Withheld(db, id, copperDrills, stockBuildings))) return unlocked;

        var offered = new HashSet<string>(unlocked, StringComparer.Ordinal);
        offered.RemoveWhere(id => Withheld(db, id, copperDrills, stockBuildings));
        return offered;
    }
}
