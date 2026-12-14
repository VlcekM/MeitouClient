using Meitou.Data.Fcs;
using Meitou.Localisation;

namespace Meitou.Data.Gameplay.Construction;

/// <summary>
/// Copper drills built in (docs/game/buildings-production.md "Copper drills"): three BUILDINGs that mine copper rocks as the Ore Drills mine iron
/// rocks, under the string ids of Erei's "Copper Ore Drills" mod (workshop 893422439, <c>Copper drill.mod</c>), so a save made with the mod keeps its
/// drills without it, and the mod's translations rename them. Each is the Ore Drill of its tier with the mod's changes, unlocked by the same research.
/// The data files win: a field they set is kept, so with the mod loaded nothing changes, and a translation that created a drill from its name alone
/// gets the rest.
/// </summary>
public static class CopperDrills
{
    /// <summary>
    /// One tier: the drill's string id, the Ore Drill it is made from, the research that unlocks both, the next tier's drill (null for the last),
    /// its name and description in the active language, and the mod's other changes to the Ore Drill.
    /// </summary>
    sealed record Tier(string Id, string IronDrill, string Research, string? Next, Func<string> Name, Func<string> Description,
        Action<GameRecord>? Changes = null);

    /// <summary>
    /// The <c>copper mine</c> functionality the copper rocks are mined with (gamedata.base).
    /// </summary>
    const string CopperMine = "42251-gamedata.base";

    /// <summary>
    /// The <c>Copper Resource</c> rock BUILDING (gamedata.base).
    /// </summary>
    const string CopperResource = "42249-gamedata.base";

    /// <summary>
    /// The tiers in upgrade order, as the mod defines them (<b>Verified</b> against its 2019-01-05 file: names, descriptions, <c>building group</c>
    /// Copper Mine, functionality <c>copper mine</c> 0,0,0, snapping to <c>Copper Resource</c>; Drill II's <c>select sound</c> 7 and Drill III's
    /// construction Iron Plates 20, Electrical Components 15, Building Material 10; every other field the Ore Drill's).
    /// </summary>
    static readonly Tier[] Tiers =
    [
        new("56977-Copper drill.mod", "2096-gamedata.base", "2099-gamedata.base", "56978-Copper drill.mod",
            () => Loc.Tr("Copper Ore Drill"), SemiAutomated),
        new("56978-Copper drill.mod", "2097-gamedata.base", "64563-rebirth.mod", "56979-Copper drill.mod",
            () => Loc.Tr("Copper Ore Drill II"), SemiAutomated, r => r.IntTable["select sound"] = 7),
        new("56979-Copper drill.mod", "2098-gamedata.base", "64562-rebirth.mod", null,
            () => Loc.Tr("Copper Ore Drill III"), () => Loc.Tr("A fully-automated, cutting edge copper mining system."), SetDrillThreeConstruction),
    ];

    /// <summary>
    /// The description of Drills I and II.
    /// </summary>
    static string SemiAutomated() => Loc.Tr("A semi-automated mining system for hauling raw copper out of the ground.");

    /// <summary>
    /// The drills' string ids, in upgrade order.
    /// </summary>
    public static IReadOnlyList<string> Ids { get; } = [.. Tiers.Select(t => t.Id)];

    /// <summary>
    /// <paramref name="unlocked"/> without the drills Meitou added (<see cref="GameDatabase.BuiltInRecords"/>): what the build menu offers with the
    /// Copper drills setting off. The set itself when it holds none of them.
    /// </summary>
    public static IReadOnlySet<string> Without(GameDatabase db, IReadOnlySet<string> unlocked)
    {
        if (!Ids.Any(id => unlocked.Contains(id) && db.BuiltInRecords.Contains(id))) return unlocked;

        var offered = new HashSet<string>(unlocked, StringComparer.Ordinal);
        offered.ExceptWith(Ids.Where(db.BuiltInRecords.Contains));
        return offered;
    }

    /// <summary>
    /// Adds the drills the data files did not complete and lists them in <see cref="GameDatabase.BuiltInRecords"/>; a tier whose Ore Drill is gone is
    /// left out. Run once after the files, translations and the code mods' data phase.
    /// </summary>
    internal static void Add(GameDatabase db)
    {
        foreach (var tier in Tiers)
        {
            if (db.Find(tier.IronDrill) is not { Type: FcsRecordType.Building } iron) continue;
            if (db.Find(tier.Id) is { } loaded && loaded.ReferenceCount("functionality") > 0) continue;

            var drill = db.Find(tier.Id) ?? db.AddBuiltIn(new GameRecord(tier.Id, FcsRecordType.Building, tier.Name(), iron.DefinedBy));
            GameDatabase.CopyMissingFields(Template(tier, iron), drill);
            db.MarkBuiltIn(tier.Id);
            Unlock(db, tier);
        }
    }

    /// <summary>
    /// The drill as the mod makes it: the Ore Drill's fields with the mod's changes.
    /// </summary>
    static GameRecord Template(Tier tier, GameRecord iron)
    {
        var drill = new GameRecord(tier.Id, FcsRecordType.Building, tier.Name(), iron.DefinedBy);
        GameDatabase.CopyFields(iron, drill);
        drill.StringTable["building group"] = Loc.Tr("Copper Mine");
        drill.StringTable["Description"] = tier.Description();
        SetOnly(drill, "functionality", CopperMine);
        SetOnly(drill, "snaps to", CopperResource);
        drill.ReferenceList("upgrades to").Clear();
        if (tier.Next is { } next) drill.ReferenceList("upgrades to")[next] = new ReferenceValues(0, 0, 0);
        tier.Changes?.Invoke(drill);
        return drill;
    }

    /// <summary>
    /// Drill III's construction: the Ore Drill III's with the Building Material and Electrical Components counts swapped.
    /// </summary>
    static void SetDrillThreeConstruction(GameRecord drill)
    {
        var construction = drill.ReferenceList("construction");
        construction.Clear();
        construction["42159-gamedata.base"] = new ReferenceValues(20, 0, 0);
        construction["42164-gamedata.base"] = new ReferenceValues(15, 0, 0);
        construction["580-gamedata.base"] = new ReferenceValues(10, 0, 0);
    }

    /// <summary>
    /// Makes <paramref name="target"/> the only entry of <paramref name="list"/>, with values 0, 0, 0.
    /// </summary>
    static void SetOnly(GameRecord record, string list, string target)
    {
        var refs = record.ReferenceList(list);
        refs.Clear();
        refs[target] = new ReferenceValues(0, 0, 0);
    }

    /// <summary>
    /// Lists the drill in its research's <c>enable buildings</c> (repetition 0, as the mod does), unless an entry is there.
    /// </summary>
    static void Unlock(GameDatabase db, Tier tier)
    {
        if (db.Find(tier.Research) is not { Type: FcsRecordType.Research } research) return;

        research.ReferenceList("enable buildings").TryAdd(tier.Id, new ReferenceValues(0, 0, 0));
    }
}
