using Meitou.Data.Fcs;
using Meitou.Localisation;

namespace Meitou.Data.Gameplay.Construction;

/// <summary>
/// Town buildings made researchable (docs/game/buildings-production.md "Stock town buildings"): the base game's complete buildings and furniture
/// that no research unlocks (the swamp towns' buildings, the Lagoon houses, the Metal Wallhouse and Warehouse, tier V walls, storage, lights, cages
/// and more), each listed in a research of the game's own tree that unlocks the player's buildings of its size or use. Where the game's record carries
/// a price in line with the player's buildings, the record itself is listed, so its upgrade chain still works; where its price is a placeholder no player
/// ever paid (50 Building Material on a hut, 300 on a partition) or it needs a name, a built-in copy with a new price is listed instead. The game's
/// records are not changed except for tier V defensive wall and gate scale and vertex colours (<see cref="FixTierFiveWalls"/>), so towns, their
/// prices for sale and their names stay as the game has them, and the World's <c>StockBuildings</c> switch (off by default) decides whether the build
/// menu offers any of them.
/// <para>
/// A building that any research already lists, from any data file or code mod's data phase, is left wholly to that mod: it is listed in no further
/// research (a copy is still made, so a save that holds one built keeps it). The pass runs after every data file and every code mod's data phase
/// (<see cref="GameDatabase.Load(Content.LoadOrder, Action{GameDatabase}?)"/>), so the load order does not matter.
/// </para>
/// </summary>
public static class StockBuildings
{
    #region The table

    /// <summary>
    /// What a copy's string id adds to the town record's.
    /// </summary>
    public const string IdSuffix = ".STOCK";

    /// <summary>
    /// The base game's Prisoner Pole, also placed in Fog Deathyards.
    /// </summary>
    public const string PrisonerPole = "18913-small_changes_otto.mod";

    /// <summary>
    /// What the full-size copy of a tier V wall record adds to its string id (<see cref="FullSizeOf"/>).
    /// </summary>
    const string FullSizeSuffix = ".FULLSIZE";

    /// <summary>
    /// <see cref="Entry.Materials"/> of an entry that keeps the town record's own price.
    /// </summary>
    const int Own = -1;

    /// <summary>
    /// The Building Material item (gamedata.base).
    /// </summary>
    const string BuildingMaterial = "580-gamedata.base";

    /// <summary>
    /// The Iron Plates item (gamedata.base).
    /// </summary>
    const string IronPlates = "42159-gamedata.base";

    /// <summary>
    /// One town building made researchable: the town record and the research that unlocks it. An entry with none of the rest lists the town record
    /// itself at its own price. Any of the rest makes it a copy: priced at <see cref="Materials"/> Building Material and <see cref="Plates"/> Iron
    /// Plates (null: the town record's own Iron Plates count), or at whatever player building <see cref="Like"/> costs, and named
    /// <see cref="Name"/> where the town record's name says nothing or repeats another's. A copy may also repair the town record: placed on the
    /// floor (<see cref="OnFloor"/>) where the model already hangs at its height over it, and without the collision of its parts
    /// (<see cref="NoCollision"/>) where the game's collision file is broken.
    /// </summary>
    sealed record Entry(string Town, string Research, int Materials = Own, int? Plates = null, string? Like = null, Func<string>? Name = null,
        bool OnFloor = false, bool NoCollision = false)
    {
        /// <summary>
        /// Whether the entry is a copy, not the town record itself.
        /// </summary>
        public bool IsCopy => Materials != Own || Like is not null || Name is not null;

        /// <summary>
        /// The string id of the record listed: the copy's or the town record's.
        /// </summary>
        public string Id => IsCopy ? Town + IdSuffix : Town;
    }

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
    /// Building Materials (rebirth.mod): the Stone Mine, for a start that does not hand it out.
    /// </summary>
    const string BuildingMaterials = "46045-rebirth.mod";

    /// <summary>
    /// Scrap Tent (rebirth.mod).
    /// </summary>
    const string ScrapTent = "96565-rebirth.mod";

    /// <summary>
    /// Makeshift Walls (gamedata.base).
    /// </summary>
    const string MakeshiftWalls = "2910-gamedata.base";

    /// <summary>
    /// Defensive Walls (gamedata.base): Defensive Wall, Gate and Ramp II.
    /// </summary>
    const string DefensiveWalls = "2915-gamedata.base";

    /// <summary>
    /// Strong Defensive Walls (gamedata.base): Defensive Wall, Gate and Ramp IV, the game's last wall research.
    /// </summary>
    const string StrongWalls = "2996-gamedata.base";

    /// <summary>
    /// Item Storage (gamedata.base).
    /// </summary>
    const string ItemStorage = "1886-gamedata.base";

    /// <summary>
    /// Storage Boxes: Farming (gamedata.base): the Water Tank.
    /// </summary>
    const string FarmingBoxes = "2949-gamedata.base";

    /// <summary>
    /// Gear Storage (rebirth.mod).
    /// </summary>
    const string GearStorage = "97245-rebirth.mod";

    /// <summary>
    /// Rum Brewing (gamedata.base): Rum Barrels.
    /// </summary>
    const string RumBrewing = "1938-gamedata.base";

    /// <summary>
    /// Grog Distillation (rebirth.mod).
    /// </summary>
    const string GrogDistillation = "52281-rebirth.mod";

    /// <summary>
    /// Basic Furniture (rebirth.mod).
    /// </summary>
    const string BasicFurniture = "62165-rebirth.mod";

    /// <summary>
    /// Random Furniture (rebirth.mod).
    /// </summary>
    const string RandomFurniture = "62167-rebirth.mod";

    /// <summary>
    /// Cooking (rebirth.mod).
    /// </summary>
    const string Cooking = "43962-rebirth.mod";

    /// <summary>
    /// Indoor Lighting (gamedata.base).
    /// </summary>
    const string IndoorLighting = "5346-gamedata.base";

    /// <summary>
    /// Corpse Disposal (gamedata.base).
    /// </summary>
    const string CorpseDisposal = "3965-gamedata.base";

    /// <summary>
    /// Imprisonment (gamedata.base).
    /// </summary>
    const string Imprisonment = "2793-gamedata.base";

    /// <summary>
    /// Advanced Stone Mining (gamedata.base): Stone Mine V and VI.
    /// </summary>
    const string AdvancedStoneMining = "2088-gamedata.base";

    /// <summary>
    /// The buildings. A house's price is set by its walkable floor area against the game's player houses (Small Shack 5 Building Material for
    /// 7,488; Storm House 16 for 31,200; Longhouse 24 for 60,800; L-House 35 for 82,624; Snailhouse 40 for 129,120, in square units of floor); a
    /// metal-clad one takes a few Iron Plates out of that; a deck about half a room of its size. Furniture, cages and machines whose own price is a
    /// placeholder cost what the player's piece of the same use does. The research is the one that unlocks the player buildings of that size or use.
    /// </summary>
    static readonly Entry[] Entries =
    [
        // Swamp towns and Metal buildings: copies, the town records' own counts (50 Building Material on most) were never paid by a player.
        new("5183-TwoStorey.mod", SmallHouse, 4, 1),                                                   // Swamp Shack, 5,184 walkable
        new("5237-D-TwoStorey.mod", SmallHouse, 3, 1),                                                 // Swamp Store, 3,712
        new("5226-TwoStorey.mod", SmallHouse, 3),                                                      // Swamp Platform Small
        new("5230-TwoStorey.mod", SmallHouse, 4),                                                      // Swamp Platform
        new("50631-Newwworld.mod", SmallHouse, 3),                                                     // Swamp High Walkway
        new("50634-Newwworld.mod", SmallHouse, 5, Name: () => Loc.Tr("Swamp High Walkway Long")),      // "High Walkway"
        new("50639-Newwworld.mod", SmallHouse, 1, Name: () => Loc.Tr("Swamp High Walkway Support")),   // "High Walkway Support"
        new("50627-Newwworld.mod", SmallHouse),                                                        // Swamp Walkboard, 1
        new("5205-TwoStorey.mod", SmallHouse),                                                         // Shade Cover, 3
        new("5212-TwoStorey.mod", MediumShells, 7, 1),                                                 // Swamp House, 14,912
        new("5206-D-TwoStorey.mod", MediumShells, 6),                                                  // Swamp Platform Large
        new("42175-Newwworld.mod", MediumShells, 14, 4),                                               // Metal Wallhouse, 26,880 over three levels
        new("5224-TwoStorey.mod", LargeShells, 30, 6),                                                 // Swamp Dome, 94,464
        new("5229-TwoStorey.mod", LargeShells, 12),                                                    // Swamp Platform Round
        new("40591-Newwworld.mod", LargeShells, 26, 8),                                                // Metal Warehouse, 85,440
        new("50625-Newwworld.mod", MakeshiftWalls, 12),                                                // Swamp Lookout Tower
        new("51838-Newwworld.mod", MakeshiftWalls),                                                    // Swamp Fence (a wall line), 1
        new("5204-TwoStorey.mod", ItemStorage, 5, 3, Name: () => Loc.Tr("Swamp Water Tank")),          // "Tank unused", holds water

        // Houses and tents.
        new("56171-Newwworld.mod", SmallHouse),                                                        // Storm House Lagoon Version, 16 as Storm House
        new("56173-Newwworld.mod", MediumShells),                                                      // L-House Lagoon, 35 as the L-House
        new("56729-Newwworld.mod", LargeShells),                                                       // Snailhouse Lagoon, 40 as the Snailhouse
        new("2630-Cannibals.mod", SmallHouse),                                                         // Cannibal Shack, 5 for 9,706
        new("2614-Cannibals.mod", ScrapTent),                                                          // Small Tent, 2
        new("2330-Cannibals.mod", ScrapTent),                                                          // Medium Tent, 3
        new("12853-nodes_otto.mod", RandomFurniture),                                                  // Market Tent Small, 3
        new("12854-nodes_otto.mod", RandomFurniture),                                                  // Market Tent
        new("12855-nodes_otto.mod", RandomFurniture),                                                  // Market Tent Long
        new("12856-nodes_otto.mod", RandomFurniture),                                                  // Market Tent Big

        // Furniture and decoration.
        new("2619-Cannibals.mod", RandomFurniture),                                                    // Cannibal Trophy
        new("2623-Cannibals.mod", RandomFurniture),                                                    // Trophy
        new("42325-changes_otto.mod", RandomFurniture),                                                // Emperor Statue
        new("867-gamedata.base", RandomFurniture),                                                     // Ceiling Fan
        new("5357-furniture_otto.mod", RandomFurniture),                                               // Carpet
        new("50606-Newwworld.mod", RandomFurniture),                                                   // Carpet: Rusty Rug
        new("56107-Newwworld.mod", RandomFurniture),                                                   // Throne
        new("56109-Newwworld.mod", RandomFurniture),                                                   // Throne Platform
        new("62859-Newwworld.mod", RandomFurniture),                                                   // Hive Queen Throne, a seat, 4
        new("5360-furniture_otto.mod", BasicFurniture),                                                // Wall Shelf 1
        new("12618-nodes_otto.mod", BasicFurniture),                                                   // Wall Shelf 2
        new("888-gamedata.base", RandomFurniture, Like: "5431-new_furniture_otto.mod"),                // Partition (own 300), as the Interior Wall
        new("664-gamedata.base", BasicFurniture, Like: "3470-otto.mod"),                               // Shelves (own 300), as the Shelf
        new("891-gamedata.base", BasicFurniture, Like: "3472-otto.mod", Name: () => Loc.Tr("Barrel Table {1}", "A")),  // "barrelTable", as the Table
        new("892-gamedata.base", BasicFurniture, Like: "3472-otto.mod", Name: () => Loc.Tr("Barrel Table {1}", "B")),  // "barrelTable2"

        // Storage.
        new("5465-new_furniture_otto.mod", ItemStorage),                                               // Large Basket
        new("3464-otto.mod", ItemStorage),                                                             // Safe
        new("879-gamedata.base", ItemStorage),                                                         // Secure Wooden Chest
        new("5355-furniture_otto.mod", ItemStorage),                                                   // Small Barrel
        new("5463-new_furniture_otto.mod", ItemStorage),                                               // Small Crate
        new("5351-furniture_otto.mod", ItemStorage),                                                   // Wooden Barrel
        new("14394-Newwworld.mod", ItemStorage),                                                       // Storage Crate [Lost Race]
        new("48459-rebirth.mod", ItemStorage),                                                         // Metal Box
        new("48456-rebirth.mod", ItemStorage),                                                         // Smallbox
        new("48468-rebirth.mod", ItemStorage),                                                         // Strongbox
        new("48462-rebirth.mod", ItemStorage),                                                         // Ancient Safe
        new("3475-otto.mod", GearStorage),                                                             // Weapon Display
        new("5356-furniture_otto.mod", GearStorage),                                                   // Weapon Display Board
        new("44926-rebirth.mod", GearStorage),                                                         // Secure Weapon Cabinet
        new("3458-otto.mod", GearStorage),                                                             // Armour Stand
        new("895-gamedata.base", RumBrewing),                                                          // Booze Barrels ("Barrels for rum storage")
        new("896-gamedata.base", RumBrewing),                                                          // Large Barrels
        new("5352-furniture_otto.mod", RumBrewing),                                                    // Five Booze Barrels
        new("49382-rebirth.mod", RumBrewing),                                                          // Booze Barrel
        new("43910-rebirth.mod", RumBrewing),                                                          // Booze Barrel Table
        new("1950-gamedata.base", FarmingBoxes),                                                       // Water Tower

        // Machines, cages and lights.
        new("5354-furniture_otto.mod", GrogDistillation),                                              // Brewing Booze Barrels, makes grog
        new("2673-gamedata.base", Cooking),                                                            // Cooking Pit
        new("56183-Newwworld.mod", CorpseDisposal, Like: "3962-gamedata.base"),                        // Skeleton Shredder (own 1), as Corpse Furnace
        new(PrisonerPole, Imprisonment, Like: "1783-gamedata.base"),                                 // Prisoner Pole (own 1), as the Prisoner Cage
        new("2633-Cannibals.mod", Imprisonment, Like: "1783-gamedata.base"),                           // Spiked Cage (own 2)
        new("42310-Newwworld.mod", IndoorLighting),                                                    // Holy Sinner Torch, as Electrical Torch Post
        new("42309-Newwworld.mod", IndoorLighting),                                                    // Holy Street Torch
        new("44905-rebirth.mod", IndoorLighting),                                                      // Large Torch Post
        new("48464-Newwworld.mod", IndoorLighting, Like: "5418-lights_otto.mod", OnFloor: true), // Flourescent Light (own 1)
        new("46979-Newwworld.mod", IndoorLighting, Like: "5418-lights_otto.mod", NoCollision: true),   // Lamp Indoor Gas (own 1)
        new("2076-gamedata.base", AdvancedStoneMining),                                                // Stone Mine VII, 25; VI upgrades to it
        new("47945-Newwworld.mod", BuildingMaterials),                                                 // Quarry Mine A, the Stone Mine's machine, 3
        new("47948-Newwworld.mod", BuildingMaterials),                                                 // Quarry Mine B

        // Walls.
        new("2940-Walls2.mod", StrongWalls),                                                           // Defensive Wall V, 5; IV upgrades to it
        new("2993-gamedata.base", StrongWalls),                                                        // Defensive Wall Ramp V, 3
        new("2935-Walls2.mod", StrongWalls),                                                           // Defensive Gate V, 10; IV upgrades to it
        new("2039-gamedata.base", MakeshiftWalls),                                                     // Basic Wall, 1; upgrades to the Concrete Wall
        new("2041-gamedata.base", DefensiveWalls),                                                     // Concrete Wall, 2
        new("2045-gamedata.base", DefensiveWalls),                                                     // Concrete Gate, 5
        new("2893-gamedata.base", DefensiveWalls),                                                     // Wall Ramp, 1, snaps to the Concrete Wall
        new("18912-Newwworld.mod", MakeshiftWalls, 1),                                                 // Split-Rail Fence A (own 120)
        new("18916-Newwworld.mod", MakeshiftWalls, 1),                                                 // Split-Rail Fence B
        new("18917-Newwworld.mod", MakeshiftWalls, 1),                                                 // Split-Rail Fence C
    ];

    /// <summary>
    /// Copies of retired town buildings (deprecated "old" buildings, the Saloon, the Hive Commune Hut and its doorway plugs) that used to be listed
    /// here; still added to the database so a save holding one built keeps it, but listed in no research and hidden from the level editor.
    /// </summary>
    static readonly Entry[] RetiredCopies =
    [
        new("778-gamedata.base", "", 5),                                                               // Old Small Shack, 7,325 (own 15)
        new("772-gamedata.base", "", 6),                                                               // Old House, 12,616 (own 20)
        new("665-gamedata.base", "", Like: "3468-otto.mod"),                                           // Old Stool (own 300), as the Stool
        new("611-gamedata.base", "", 9),                                                               // Saloon, 17,984 (own 30)
        new("40599-Newwworld.mod", "", 16),                                                            // Hive Commune Hut, 32,640
        new("40615-Newwworld.mod", "", 1, Name: () => Loc.Tr("Hive Doorway Plug {1}", "A")),           // "HIVE Door A", snaps into the hut
        new("40618-Newwworld.mod", "", 1, Name: () => Loc.Tr("Hive Doorway Plug {1}", "B")),
        new("40619-Newwworld.mod", "", 1, Name: () => Loc.Tr("Hive Doorway Plug {1}", "C")),
    ];

    /// <summary>
    /// The string ids of every building the table lists, copies and town records, in table order (whether or not this load listed them; which are
    /// held back: <see cref="BuiltInBuildings.Withheld"/>).
    /// </summary>
    public static IReadOnlyList<string> Ids { get; } = [.. Entries.Select(e => e.Id)];

    /// <summary>
    /// The copies' string ids, including retired copies kept for save compatibility.
    /// </summary>
    static readonly HashSet<string> CopyIds = new(
        Entries
            .Concat(RetiredCopies)
            .Where(e => e.IsCopy)
            .Select(e => e.Id),
        StringComparer.Ordinal);

    /// <summary>
    /// Whether <paramref name="id"/> is a copy this pass made in <paramref name="db"/>: a record only Meitou has, unlike the town records it lists.
    /// </summary>
    public static bool IsCopy(GameDatabase db, string id) =>
        (CopyIds.Contains(id) || id.EndsWith(FullSizeSuffix, StringComparison.Ordinal)) && db.BuiltInRecords.Contains(id);

    /// <summary>
    /// The full-size copy of the tier V wall, wall piece or gate <paramref name="id"/>, for the ones built before v0.54.0 gave tier V its smaller
    /// scale; null for any other record, or one <see cref="FixTierFiveWalls"/> left alone.
    /// </summary>
    public static GameRecord? FullSizeOf(GameDatabase db, string id) =>
        db.BuiltInRecords.Contains(id + FullSizeSuffix) ? db.Find(id + FullSizeSuffix) : null;

    /// <summary>
    /// The game's own record behind a full-size copy, which is what a save names; any other id as it is.
    /// </summary>
    public static string WithoutFullSize(string id) =>
        id.EndsWith(FullSizeSuffix, StringComparison.Ordinal) ? id[..^FullSizeSuffix.Length] : id;

    #endregion

    #region Adding

    /// <summary>
    /// Defensive Wall V (<c>gamedata.base</c>): <c>link length</c> 300 and mesh length 300 match tiers III/IV (scale 0.85), but <c>scale</c> is left
    /// at 1 in the unused stock record.
    /// </summary>
    const string DefensiveWallV = "2940-Walls2.mod";

    /// <summary>
    /// Defensive Gate V (<c>gamedata.base</c>): <c>link length</c> 255 matches tiers III/IV (scale 0.85), but <c>scale</c> is left at 1 in the
    /// unused stock record.
    /// </summary>
    const string DefensiveGateV = "2935-Walls2.mod";

    /// <summary>
    /// The scale shared by Defensive Wall/Gate III, IV and Ramp III-V.
    /// </summary>
    const float TierFiveWallScale = 0.85f;

    /// <summary>
    /// The bool of a MATERIAL_SPEC (Meitou's own) that draws its meshes without their vertex colours, which the game multiplies every building's
    /// texture by.
    /// </summary>
    public const string NoVertexColours = "meitou no vertex colours";

    /// <summary>
    /// Adds a copy of each copied table building to <paramref name="db"/> and lists each table building, copy or town record, in its research's
    /// <c>enable buildings</c> (<see cref="Listed"/>); a town building that is gone, or a copy id a mod already defines, is left out. A copy's
    /// references to another copied town building (the doorway plugs' <c>snaps to</c> the hut) point at that building's copy. Every listed building
    /// and every copy no research lists yet goes into <see cref="GameDatabase.BuiltInRecords"/>, which is what the switch holds back. Run once,
    /// after the code mods' data phase.
    /// </summary>
    internal static void Add(GameDatabase db)
    {
        var claimed = Claimed(db);
        var made = Made(db, Entries);
        var listed = Listed(db, made, claimed);
        foreach (var (record, entry) in made.Values)
        {
            // A copy some research already lists is that mod's unlock: no switch of Meitou's holds it back.
            if (entry.IsCopy) db.AddBuiltIn(record);
            if (entry.IsCopy && !claimed.Contains(record.StringId)) db.MarkBuiltIn(record.StringId);
            if (!listed.Contains(record.StringId)) continue;

            if (!entry.IsCopy) db.MarkBuiltIn(record.StringId);
            ResearchGate.Enable(db, entry.Research, record.StringId);
        }

        foreach (var (record, _) in Made(db, RetiredCopies).Values)
        {
            db.AddBuiltIn(record);
            if (!claimed.Contains(record.StringId)) db.MarkBuiltIn(record.StringId);
        }

        FixTierFiveWalls(db, listed);
    }

    /// <summary>
    /// Sets <c>scale</c> to <see cref="TierFiveWallScale"/> on the listed tier V defensive wall (with its subsections: Short, Connector, Wedge) and
    /// gate when they still carry the unfinished stock value 1. Tiers III, IV and Ramp V all use 0.85 with the same <c>link length</c> (300, 47, 255)
    /// and unscaled mesh length, so upgrading IV to V at scale 1 stretches each segment 45 units past its slot and overlaps the next segment (#4050).
    /// No vanilla zone file places these records; records claimed by a mod's research, and any whose <c>scale</c> a mod set, are untouched. Each
    /// changed record keeps a copy at scale 1, listed nowhere, for the walls already built at that size (#4113). Their meshes' vertex colours, left
    /// black as unfinished, are not drawn (<see cref="LeaveOutVertexColours"/>).
    /// </summary>
    static void FixTierFiveWalls(GameDatabase db, HashSet<string> listed)
    {
        var records = new HashSet<GameRecord>(ReferenceEqualityComparer.Instance);
        if (listed.Contains(DefensiveWallV) && db.Find(DefensiveWallV) is { Type: FcsRecordType.Building } wall)
        {
            records.Add(wall);
            foreach (var sub in wall.GetReferences("wall subsections"))
                if (db.Find(sub.TargetStringId) is { Type: FcsRecordType.Building } piece) records.Add(piece);
        }

        if (listed.Contains(DefensiveGateV) && db.Find(DefensiveGateV) is { Type: FcsRecordType.Building } gate) records.Add(gate);

        LeaveOutVertexColours(db, records);
        records.RemoveWhere(r => MathF.Abs(r.GetFloat("scale") - 1f) >= 1e-4f);
        AddFullSize(db, records);
        foreach (var record in records) record.FloatTable["scale"] = TierFiveWallScale;
    }

    /// <summary>
    /// Marks the materials of <paramref name="records"/> and their parts with <see cref="NoVertexColours"/> (engine choice, #4188): the tier V
    /// meshes run from black to white along each piece and have a black walkway, which tiers III and IV do not.
    /// </summary>
    static void LeaveOutVertexColours(GameDatabase db, HashSet<GameRecord> records)
    {
        foreach (var record in records)
        {
            var parts = record.GetReferences("parts").Select(p => db.Find(p.TargetStringId)).OfType<GameRecord>();
            foreach (var material in parts.Prepend(record).SelectMany(r => r.GetReferences("material")))
                if (db.Find(material.TargetStringId) is { Type: FcsRecordType.MaterialSpec } spec) spec.BoolTable[NoVertexColours] = true;
        }
    }

    /// <summary>
    /// Adds the full-size copies of <paramref name="records"/>, referring to each other as the records do. What snaps to one of the records (the
    /// ramps) also snaps to its copy.
    /// </summary>
    static void AddFullSize(GameDatabase db, HashSet<GameRecord> records)
    {
        var copies = records.ToDictionary(r => r.StringId, r => r.StringId + FullSizeSuffix, StringComparer.Ordinal);
        foreach (var record in records)
        {
            var copy = Clone(record, copies[record.StringId], null);
            Retarget(copy, copies);
            db.AddBuiltIn(copy);
            db.MarkBuiltIn(copy.StringId);
        }

        foreach (var building in db.OfType(FcsRecordType.Building).ToList())
        {
            foreach (var target in building.GetReferences("snaps to").ToList())
                if (copies.TryGetValue(target.TargetStringId, out string? copy)) building.ReferenceList("snaps to")[copy] = target.Values;
        }
    }

    /// <summary>
    /// The record each present building of <paramref name="entries"/> lists, by town id: its copy (made here, not yet added to
    /// <paramref name="db"/>, references to other copied town buildings pointing at their copies) or the town record itself. A copy priced like a
    /// player building that is gone is not made.
    /// </summary>
    static Dictionary<string, (GameRecord Record, Entry Entry)> Made(GameDatabase db, Entry[] entries)
    {
        var made = new Dictionary<string, (GameRecord Record, Entry Entry)>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (db.Find(entry.Town) is not { Type: FcsRecordType.Building } town) continue;
            if (entry.IsCopy && db.Find(entry.Id) is not null) continue;
            if (entry.Like is not null && db.Find(entry.Like) is not { Type: FcsRecordType.Building }) continue;

            made[entry.Town] = (entry.IsCopy ? Copy(db, town, entry) : town, entry);
        }

        var copies = made.Where(m => m.Value.Entry.IsCopy).ToDictionary(m => m.Key, m => m.Value.Record.StringId, StringComparer.Ordinal);
        foreach (var (record, entry) in made.Values)
            if (entry.IsCopy) Retarget(record, copies);

        return made;
    }

    /// <summary>
    /// The records in <paramref name="made"/> to list in their research: the town building and the copy unlocked by no research yet
    /// (<paramref name="claimed"/>), their research present, and every table building they refer to listed or a mod's unlock, so a doorway plug is
    /// never offered without the hut it snaps to, nor a ramp without its wall. A town building a mod already unlocks is left to that mod; its copy
    /// is still made, so a save holding one keeps it.
    /// </summary>
    static HashSet<string> Listed(GameDatabase db, Dictionary<string, (GameRecord Record, Entry Entry)> made, HashSet<string> claimed)
    {
        var records = made.Values.ToDictionary(m => m.Record.StringId, m => m.Record, StringComparer.Ordinal);
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (record, entry) in made.Values)
        {
            bool free = !claimed.Contains(entry.Town) && !claimed.Contains(record.StringId);
            if (free && db.Find(entry.Research) is { Type: FcsRecordType.Research }) listed.Add(record.StringId);
        }

        // Drop each record that refers to a table building neither listed nor a mod's unlock, until none does (the references are one step deep).
        while (listed.RemoveWhere(id => RefersOutside(records[id], records, listed, claimed)) > 0)
        {
        }

        return listed;
    }

    /// <summary>
    /// Whether <paramref name="record"/> refers to one of the table's <paramref name="records"/> that is neither <paramref name="listed"/> nor
    /// <paramref name="claimed"/>.
    /// </summary>
    static bool RefersOutside(GameRecord record, Dictionary<string, GameRecord> records, HashSet<string> listed, HashSet<string> claimed)
    {
        foreach (string list in record.ReferenceLists)
        {
            foreach (var r in record.GetReferences(list))
            {
                string target = r.TargetStringId;
                bool missing = !listed.Contains(target) && !claimed.Contains(target);
                if (target != record.StringId && records.ContainsKey(target) && missing) return true;
            }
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

    #endregion

    #region Copies

    /// <summary>
    /// The copy of <paramref name="town"/>: every field and reference of it, with the entry's price (<see cref="Price"/>), and its name (the town
    /// record's, translated as it is, unless the entry names it).
    /// </summary>
    static GameRecord Copy(GameDatabase db, GameRecord town, Entry entry)
    {
        var copy = Clone(town, entry.Id, entry.Name?.Invoke());
        Price(db, town, entry, copy);
        if (entry.OnFloor) copy.BoolTable["ceiling placement"] = false;
        if (entry.NoCollision) LeaveOutCollision(db, copy);
        return copy;
    }

    /// <summary>
    /// Gives <paramref name="copy"/> its own copies of its parts, without their collision files: the gas lamp's is drawn a hundred times its model's
    /// size (962 across, 3,018 to 5,755 up), so no room ever held the lamp (#4640). Like the game's ceiling fan it is then picked by its
    /// mesh's bounds (<c>BuildingFootprints.Plot</c>).
    /// </summary>
    static void LeaveOutCollision(GameDatabase db, GameRecord copy)
    {
        var copies = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in copy.GetReferences("parts").Select(p => db.Find(p.TargetStringId)).OfType<GameRecord>())
        {
            string id = part.StringId + IdSuffix;
            if (db.Find(id) is null)
            {
                var bare = Clone(part, id, null);
                bare.FilenameTable["xml collision"] = "";
                db.AddBuiltIn(bare);
                db.MarkBuiltIn(id);
            }

            copies[part.StringId] = id;
        }

        Retarget(copy, copies);
    }

    /// <summary>
    /// A record with every field, reference and instance of <paramref name="record"/> under the string id <paramref name="id"/>, named
    /// <paramref name="name"/> (null: as the record, translated as it is).
    /// </summary>
    static GameRecord Clone(GameRecord record, string id, string? name)
    {
        var copy = new GameRecord(id, record.Type, name ?? record.BaseName, record.DefinedBy);
        if (name is null && record.Name != record.BaseName) copy.Translate(record.Name);

        GameDatabase.CopyFields(record, copy);
        return copy;
    }

    /// <summary>
    /// Sets the copy's price: the <see cref="Entry.Like"/> building's <c>build materials</c> and <c>construction</c> list whole, or the entry's
    /// Building Material and Iron Plates; a copy made only for its name keeps the town record's price. A building with a construction list costs only
    /// what the list names (its <c>build materials</c> count is then not read).
    /// </summary>
    static void Price(GameDatabase db, GameRecord town, Entry entry, GameRecord copy)
    {
        var construction = copy.ReferenceList("construction");
        if (entry.Like is not null && db.Find(entry.Like) is { } like)
        {
            copy.IntTable["build materials"] = like.GetInt("build materials");
            construction.Clear();
            foreach (var c in like.GetReferences("construction")) construction[c.TargetStringId] = c.Values;
            return;
        }

        if (entry.Materials == Own) return;

        int plates = entry.Plates ?? town.GetReferences("construction").FirstOrDefault(c => c.TargetStringId == IronPlates).Values.Value0;
        copy.IntTable["build materials"] = entry.Materials;
        construction.Clear();
        construction[BuildingMaterial] = new ReferenceValues(entry.Materials, 0, 0);
        if (plates > 0) construction[IronPlates] = new ReferenceValues(plates, 0, 0);
    }

    /// <summary>
    /// Points each reference of <paramref name="copy"/> to a copied town building at that building's copy (<paramref name="copies"/>: town id to
    /// copy id), keeping its values and order.
    /// </summary>
    static void Retarget(GameRecord copy, Dictionary<string, string> copies)
    {
        foreach (string list in copy.ReferenceLists.ToList())
        {
            var refs = copy.ReferenceList(list);
            if (!refs.Keys.Any(copies.ContainsKey)) continue;

            var kept = refs.ToList();
            refs.Clear();
            foreach (var (target, values) in kept) refs[copies.GetValueOrDefault(target, target)] = values;
        }
    }

    #endregion
}
