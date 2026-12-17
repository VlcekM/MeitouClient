using Meitou.Data.Fcs;
using Meitou.Localisation;

namespace Meitou.Data.Gameplay.Construction;

/// <summary>
/// Town buildings made researchable (docs/game/buildings-production.md "Stock town buildings"): the base game's complete buildings that its towns
/// use but no research unlocks (the swamp towns' buildings, the Metal Wallhouse and Warehouse, the Hive Commune Hut with its doorway plugs and the
/// Hive Queen Throne), each added as a built-in copy of the town's record that a research of the game's own tree unlocks, at a price measured
/// against the game's player houses. The town records are not touched, so towns, their prices for sale and their names stay as the game has them,
/// and the World's <c>StockBuildings</c> switch (off by default) decides whether the build menu offers the copies.
/// <para>
/// A building that any research already lists, from any data file or code mod's data phase, is left wholly to that mod: its copy is unlocked by no
/// research (it is still made, so a save that holds one built keeps it). The pass runs after every data file and every code mod's data phase
/// (<see cref="GameDatabase.Load(Content.LoadOrder, Action{GameDatabase}?)"/>), so the load order does not matter.
/// </para>
/// </summary>
public static class StockBuildings
{
    /// <summary>
    /// What a copy's string id adds to the town record's.
    /// </summary>
    public const string IdSuffix = ".STOCK";

    /// <summary>
    /// The Building Material item (gamedata.base).
    /// </summary>
    const string BuildingMaterial = "580-gamedata.base";

    /// <summary>
    /// The Iron Plates item (gamedata.base).
    /// </summary>
    const string IronPlates = "42159-gamedata.base";

    /// <summary>
    /// One town building made researchable: the town record, the research that unlocks its copy, the copy's price in Building Material and Iron
    /// Plates (null: the town record's own Iron Plates count), and its name when the town record's says nothing or repeats another's.
    /// </summary>
    sealed record Entry(string Town, string Research, int Materials, int? Plates = null, Func<string>? Name = null);

    /// <summary>
    /// Small House (gamedata.base).
    /// </summary>
    const string SmallHouse = "1892-gamedata.base";

    /// <summary>
    /// Medium Building Shells (gamedata.base).
    /// </summary>
    const string MediumShells = "1879-gamedata.base";

    /// <summary>
    /// Large Building Shells (gamedata.base).
    /// </summary>
    const string LargeShells = "1878-gamedata.base";

    /// <summary>
    /// Makeshift Walls (gamedata.base).
    /// </summary>
    const string MakeshiftWalls = "2910-gamedata.base";

    /// <summary>
    /// Item Storage (gamedata.base).
    /// </summary>
    const string ItemStorage = "1886-gamedata.base";

    /// <summary>
    /// Random Furniture (rebirth.mod).
    /// </summary>
    const string RandomFurniture = "62167-rebirth.mod";

    /// <summary>
    /// The buildings. A house's Building Material is set by its walkable floor area against the game's player houses (Small Shack 5 for 7,488;
    /// Storm House 16 for 31,200; Longhouse 24 for 60,800; L-House 35 for 82,624; Snailhouse 40 for 129,120, in square units of floor); a
    /// metal-clad one takes a few Iron Plates out of that; a deck about half a room of its size. The research is the one that unlocks the player
    /// buildings of that size or kind. The town records' own counts (50 Building Material on most) were never paid by a player.
    /// </summary>
    static readonly Entry[] Entries =
    [
        new("5183-TwoStorey.mod", SmallHouse, 4, 1),                                                   // Swamp Shack, 5,184 walkable
        new("5237-D-TwoStorey.mod", SmallHouse, 3, 1),                                                 // Swamp Store, 3,712
        new("5226-TwoStorey.mod", SmallHouse, 3),                                                      // Swamp Platform Small
        new("5230-TwoStorey.mod", SmallHouse, 4),                                                      // Swamp Platform
        new("50631-Newwworld.mod", SmallHouse, 3),                                                     // Swamp High Walkway
        new("50634-Newwworld.mod", SmallHouse, 5, Name: () => Loc.Tr("Swamp High Walkway Long")),     // "High Walkway"
        new("50639-Newwworld.mod", SmallHouse, 1, Name: () => Loc.Tr("Swamp High Walkway Support")),  // "High Walkway Support"
        new("50627-Newwworld.mod", SmallHouse, 1),                                                     // Swamp Walkboard
        new("5205-TwoStorey.mod", SmallHouse, 3),                                                      // Shade Cover
        new("5212-TwoStorey.mod", MediumShells, 7, 1),                                                 // Swamp House, 14,912
        new("5206-D-TwoStorey.mod", MediumShells, 6),                                                  // Swamp Platform Large
        new("42175-Newwworld.mod", MediumShells, 14, 4),                                               // Metal Wallhouse, 26,880 over three levels
        new("5224-TwoStorey.mod", LargeShells, 30, 6),                                                 // Swamp Dome, 94,464
        new("5229-TwoStorey.mod", LargeShells, 12),                                                    // Swamp Platform Round
        new("40591-Newwworld.mod", LargeShells, 26, 8),                                                // Metal Warehouse, 85,440
        new("50625-Newwworld.mod", MakeshiftWalls, 12),                                                // Swamp Lookout Tower
        new("51838-Newwworld.mod", MakeshiftWalls, 1),                                                 // Swamp Fence (a wall line)
        new("5204-TwoStorey.mod", ItemStorage, 5, 3, () => Loc.Tr("Swamp Water Tank")),              // "Tank unused", holds water
        new("40599-Newwworld.mod", MediumShells, 16),                                                  // Hive Commune Hut, 32,640
        new("40615-Newwworld.mod", MediumShells, 1, Name: () => Loc.Tr("Hive Doorway Plug {1}", "A")),      // "HIVE Door A", snaps into the hut
        new("40618-Newwworld.mod", MediumShells, 1, Name: () => Loc.Tr("Hive Doorway Plug {1}", "B")),
        new("40619-Newwworld.mod", MediumShells, 1, Name: () => Loc.Tr("Hive Doorway Plug {1}", "C")),
        new("62859-Newwworld.mod", RandomFurniture, 4),                                                // Hive Queen Throne, a seat
    ];

    /// <summary>
    /// The copies' string ids, in table order (whether or not this load made them; which are held back: <see cref="BuiltInBuildings.Withheld"/>).
    /// </summary>
    public static IReadOnlyList<string> Ids { get; } = [.. Entries.Select(e => e.Town + IdSuffix)];

    /// <summary>
    /// Adds a copy of each table building to <paramref name="db"/> and lists it in its research's <c>enable buildings</c> (<see cref="Listed"/>);
    /// a town building that is gone, or a copy id a mod already defines, is left out. A copy's references to another copied town building (the
    /// doorway plugs' <c>snaps to</c> the hut) point at that building's copy. Run once, after the code mods' data phase.
    /// </summary>
    internal static void Add(GameDatabase db)
    {
        var claimed = Claimed(db);
        var made = new Dictionary<string, (GameRecord Copy, Entry Entry)>(StringComparer.Ordinal);
        foreach (var entry in Entries)
        {
            string id = entry.Town + IdSuffix;
            if (db.Find(id) is not null || db.Find(entry.Town) is not { Type: FcsRecordType.Building } town) continue;

            made[entry.Town] = (Copy(town, entry, id), entry);
        }

        foreach (var (copy, _) in made.Values) Retarget(copy, made);

        var listed = Listed(db, made, claimed);
        foreach (var (copy, entry) in made.Values)
        {
            db.AddBuiltIn(copy);

            // A copy some research already lists is that mod's unlock: no switch of Meitou's holds it back.
            if (!claimed.Contains(copy.StringId)) db.MarkBuiltIn(copy.StringId);
            if (!listed.Contains(copy.StringId)) continue;

            db.Find(entry.Research)!.ReferenceList("enable buildings").TryAdd(copy.StringId, new ReferenceValues(0, 0, 0));
        }
    }

    /// <summary>
    /// The copies in <paramref name="made"/> to list in their research: the town building and the copy unlocked by no research yet
    /// (<paramref name="claimed"/>), their research present, and every copy they refer to listed too, so a doorway plug is never offered without
    /// the hut it snaps to. A town building a mod already unlocks is left to that mod; its copy is still made, so a save holding one keeps it.
    /// </summary>
    static HashSet<string> Listed(GameDatabase db, Dictionary<string, (GameRecord Copy, Entry Entry)> made, HashSet<string> claimed)
    {
        var copies = made.Values.ToDictionary(m => m.Copy.StringId, m => m.Copy, StringComparer.Ordinal);
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (copy, entry) in made.Values)
        {
            bool free = !claimed.Contains(entry.Town) && !claimed.Contains(copy.StringId);
            if (free && db.Find(entry.Research) is { Type: FcsRecordType.Research }) listed.Add(copy.StringId);
        }

        // Drop each copy that refers to a copy not listed, until none does (the table's references are one step deep).
        while (listed.RemoveWhere(id => RefersOutside(copies[id], copies, listed)) > 0)
        {
        }

        return listed;
    }

    /// <summary>
    /// Whether <paramref name="copy"/> refers to one of the <paramref name="copies"/> that is not <paramref name="listed"/>.
    /// </summary>
    static bool RefersOutside(GameRecord copy, Dictionary<string, GameRecord> copies, HashSet<string> listed)
    {
        foreach (string list in copy.ReferenceLists)
        {
            foreach (var r in copy.GetReferences(list))
                if (copies.ContainsKey(r.TargetStringId) && !listed.Contains(r.TargetStringId)) return true;
        }

        return false;
    }

    /// <summary>
    /// Every building some research of <paramref name="db"/> lists in <c>enable buildings</c>.
    /// </summary>
    static HashSet<string> Claimed(GameDatabase db)
    {
        var claimed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var research in db.OfType(FcsRecordType.Research))
            foreach (var r in research.GetReferences("enable buildings")) claimed.Add(r.TargetStringId);

        return claimed;
    }

    /// <summary>
    /// The copy of <paramref name="town"/>: every field and reference of it, with the entry's price, and its name (the town record's, translated
    /// as it is, unless the entry names it).
    /// </summary>
    static GameRecord Copy(GameRecord town, Entry entry, string id)
    {
        var copy = new GameRecord(id, FcsRecordType.Building, entry.Name?.Invoke() ?? town.BaseName, town.DefinedBy);
        if (entry.Name is null && town.Name != town.BaseName) copy.Translate(town.Name);

        GameDatabase.CopyFields(town, copy);
        int plates = entry.Plates ?? town.GetReferences("construction").FirstOrDefault(c => c.TargetStringId == IronPlates).Values.Value0;

        // A building with a construction list costs only what the list names (its "build materials" count is then not read).
        copy.IntTable["build materials"] = entry.Materials;
        var construction = copy.ReferenceList("construction");
        construction.Clear();
        construction[BuildingMaterial] = new ReferenceValues(entry.Materials, 0, 0);
        if (plates > 0) construction[IronPlates] = new ReferenceValues(plates, 0, 0);
        return copy;
    }

    /// <summary>
    /// Points each reference of <paramref name="copy"/> to a copied town building at that building's copy, keeping its values and order.
    /// </summary>
    static void Retarget(GameRecord copy, Dictionary<string, (GameRecord Copy, Entry Entry)> made)
    {
        foreach (string list in copy.ReferenceLists.ToList())
        {
            var refs = copy.ReferenceList(list);
            if (!refs.Keys.Any(made.ContainsKey)) continue;

            var kept = refs.ToList();
            refs.Clear();
            foreach (var (target, values) in kept) refs[made.TryGetValue(target, out var m) ? m.Copy.StringId : target] = values;
        }
    }
}
