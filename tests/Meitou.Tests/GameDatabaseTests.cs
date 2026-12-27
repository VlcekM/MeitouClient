using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Gameplay.Dialogue;

namespace Meitou.Tests;

public class GameDatabaseTests
{
    const uint New = 0x10, Modified = 0x11, Renamed = 0x13;

    static FcsRecord Record(string id, uint flags, string name = "thing", FcsRecordType type = FcsRecordType.Item) =>
        new() { StringId = id, Flags = flags, Name = name, RecordType = type };

    static FcsFile File(params FcsRecord[] records)
    {
        var file = new FcsFile();
        file.Records.AddRange(records);
        return file;
    }

    [Fact]
    public void Later_file_overrides_listed_fields_and_keeps_the_rest()
    {
        var baseRecord = Record("1-a.mod", New);
        baseRecord.Floats["weight"] = 2;
        baseRecord.Ints["value"] = 10;
        var change = Record("1-a.mod", Modified, name: "ignored");
        change.Floats["weight"] = 5;

        var db = new GameDatabase();
        db.Apply(File(baseRecord), "a.mod");
        db.Apply(File(change), "b.mod");

        var r = db.Find("1-a.mod")!;
        Assert.Equal(5f, r.GetFloat("weight"));
        Assert.Equal(10, r.GetInt("value"));
        Assert.Equal("thing", r.Name);
        Assert.Equal("a.mod", r.DefinedBy);
        Assert.Equal(["b.mod"], r.ModifiedBy);
        Assert.Empty(db.Issues);
    }

    [Fact]
    public void A_record_names_every_mod_that_defines_or_changes_it_once_in_load_order()
    {
        var db = new GameDatabase();
        db.Apply(File(Record("1-gamedata.base", New), Record("2-a.mod", New)), "gamedata.base");
        db.Apply(File(Record("1-gamedata.base", Modified), Record("3-a.mod", New)), "a.mod");
        db.Apply(File(Record("1-gamedata.base", Modified), Record("3-a.mod", New)), "b.mod");
        db.Change(Record("1-gamedata.base", Modified), "a.mod");
        db.Change(Record("3-a.mod", Modified), "c.mod");

        Assert.Equal(["a", "b"], db.ModsOf(db.Find("1-gamedata.base")!));
        Assert.Equal(["a", "b", "c"], db.ModsOf(db.Find("3-a.mod")!));
        Assert.Empty(db.ModsOf(db.Find("2-a.mod")!));
    }

    [Fact]
    public void A_translation_is_not_a_mod_of_the_records_it_translates()
    {
        string dir = Directory.CreateTempSubdirectory("meitou-mods-of-").FullName;
        try
        {
            var translation = File(Record("1-gamedata.base", Renamed, name: "Ding"));
            string path = Path.Combine(dir, "de.translation");
            FcsWriter.WriteFile(translation, path);

            var db = new GameDatabase();
            db.Apply(File(Record("1-gamedata.base", New)), "gamedata.base");
            db.LoadTranslation(path);

            Assert.Equal("Ding", db.Find("1-gamedata.base")!.Name);
            Assert.Empty(db.ModsOf(db.Find("1-gamedata.base")!));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // Meitou's text form of a translation changes the records it names as the binary file with the same changes does, and names no record of its own.
    [Fact]
    public void A_text_translation_changes_records_as_a_binary_one_does()
    {
        string dir = Directory.CreateTempSubdirectory("meitou-text-translation-").FullName;
        try
        {
            var renamed = Record("1-gamedata.base", Renamed, name: "Ding");
            renamed.Strings["description"] = "Ein Ding";
            var described = Record("2-gamedata.base", Modified);
            described.Strings["description"] = "Noch ein Ding";
            string binary = Path.Combine(dir, "de.translation"), text = Path.Combine(dir, "de.translation.json");
            FcsWriter.WriteFile(File(renamed, described), binary);
            System.IO.File.WriteAllText(text, """
                {
                  "1-gamedata.base": { "name": "Ding", "strings": { "description": "Ein Ding" } },
                  "2-gamedata.base": { "strings": { "description": "Noch ein Ding" } },
                  "9-unloaded.mod": { "name": "Nichts" }
                }
                """);

            var fromBinary = Translated(binary);
            var fromText = Translated(text);

            foreach (string id in (string[])["1-gamedata.base", "2-gamedata.base"])
            {
                var expected = fromBinary.Find(id)!;
                var actual = fromText.Find(id)!;
                Assert.Equal(expected.Name, actual.Name);
                Assert.Equal(expected.BaseName, actual.BaseName);
                Assert.Equal(expected.GetString("description"), actual.GetString("description"));
            }
            Assert.Equal("thing", fromText.Find("1-gamedata.base")!.BaseName);
            Assert.Null(fromText.Find("9-unloaded.mod"));
            Assert.Equal(["de.translation.json"], fromText.Translations);
            Assert.Empty(fromText.Issues);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // A text translation's own word swaps are made as ru_RU's .translation makes its: the female text under IS_FEMALE on the swap's who, the
    // male text with no condition; the token finds them and, with no data file defining them, they are still kept.
    [Fact]
    public void A_text_translation_defines_gendered_word_swaps()
    {
        string path = Path.Combine(Directory.CreateTempSubdirectory("meitou-text-translation-").FullName, "uk.translation.json");
        try
        {
            System.IO.File.WriteAllText(path, """
                {
                  "1-gamedata.base": { "name": "Річ" },
                  "word swaps": {
                    "в_ла": { "who": "me", "male": "в", "female": "ла" },
                    "ий_а1": { "who": "target", "male": "ий", "female": "а" }
                  }
                }
                """);

            var db = Translated(path);
            db.DropTranslationOnlyRecords();
            var dialogue = new DialogueDatabase(db);

            AssertSwap(dialogue.WordSwap("в_ла")!, Talker.Me, "в", "ла");
            AssertSwap(dialogue.WordSwap("ий_а1")!, Talker.Target, "ий", "а");
            Assert.Equal("Річ", db.Find("1-gamedata.base")!.Name);
            Assert.Empty(db.Issues);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    /// <summary>
    /// Asserts that <paramref name="swap"/> says <paramref name="female"/> when <paramref name="who"/> is female, first, and else
    /// <paramref name="male"/>.
    /// </summary>
    static void AssertSwap(DialogueNode swap, Talker who, string male, string female)
    {
        Assert.Equal(2, swap.Children.Count);
        var (femaleLine, maleLine) = (swap.Children[0], swap.Children[1]);
        Assert.Equal([female], femaleLine.Texts);
        Assert.Equal([new DialogueCondition(DialogueConditions.IsFemale, 0, (int)who, 1) { Tag = -1 }], femaleLine.Conditions);
        Assert.Equal([male], maleLine.Texts);
        Assert.Empty(maleLine.Conditions);
        Assert.True(femaleLine.Score > maleLine.Score);
    }

    // A text translation that is not a JSON object of records is reported and changes nothing, as an unreadable binary one is.
    [Fact]
    public void An_unreadable_text_translation_is_reported_and_skipped()
    {
        string path = Path.Combine(Directory.CreateTempSubdirectory("meitou-text-translation-").FullName, "de.translation.json");
        try
        {
            System.IO.File.WriteAllText(path, "[\"not records\"]");

            var db = Translated(path);

            Assert.Equal("thing", db.Find("1-gamedata.base")!.Name);
            Assert.Contains(db.Issues, i => i.Kind == GameDataIssueKind.TranslationNotLoaded);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    /// <summary>
    /// Two items from <c>gamedata.base</c> with the translation at <paramref name="path"/> applied.
    /// </summary>
    static GameDatabase Translated(string path)
    {
        var db = new GameDatabase();
        db.Apply(File(Record("1-gamedata.base", New), Record("2-gamedata.base", New)), "gamedata.base");
        db.LoadTranslation(path);
        return db;
    }

    [Fact]
    public void References_are_added_overwritten_and_removed_per_target()
    {
        var baseRecord = Record("1-a.mod", New);
        baseRecord.References["items"] = [new("10-a.mod", 1, 0, 0), new("11-a.mod", 2, 0, 0), new("13-a.mod", 4, 0, 0)];
        var change = Record("1-a.mod", Modified);
        change.References["items"] =
        [
            new("10-a.mod", 7, 0, 0), FcsReference.Removed("11-a.mod"), new("12-a.mod", 3, 0, 0),
            new("13-a.mod", 5, 0, int.MaxValue), // only all three values at int.MaxValue remove
        ];

        var db = new GameDatabase();
        db.Apply(File(baseRecord), "a.mod");
        db.Apply(File(change), "b.mod");

        Assert.Equal(
            [
                new GameReference("10-a.mod", new(7, 0, 0)), new GameReference("13-a.mod", new(5, 0, int.MaxValue)),
                new GameReference("12-a.mod", new(3, 0, 0)),
            ],
            db.Find("1-a.mod")!.GetReferences("items"));
    }

    [Fact]
    public void Instances_merge_by_id_and_empty_target_clears()
    {
        var baseRecord = Record("1-a.mod", New);
        baseRecord.Instances.Add(new FcsInstance { Id = "door", Target = "5-a.mod", Position = new(1, 0, 0), States = { "open" } });
        baseRecord.Instances.Add(new FcsInstance { Id = "lamp", Target = "6-a.mod", States = { "lit" } });
        var change = Record("1-a.mod", Modified);
        change.Instances.Add(new FcsInstance { Id = "door", Target = "5-a.mod", Position = new(2, 0, 0), States = { "open" } });
        change.Instances.Add(new FcsInstance { Id = "lamp", Target = "" });

        var db = new GameDatabase();
        db.Apply(File(baseRecord), "a.mod");
        db.Apply(File(change), "b.mod");

        var instances = db.Find("1-a.mod")!.Instances;
        Assert.Equal(2f, instances["door"].Position.X);
        Assert.Equal(["open", "open"], instances["door"].States);
        Assert.True(instances["lamp"].IsCleared);
        Assert.Empty(instances["lamp"].States);
    }

    [Fact]
    public void Mods_cfg_follows_the_game_rules()
    {
        string[] lines =
        ["A.mod", "", " B.mod ", "B.x.mod", "#C.mod", "/C.mod", ";C.mod", "C.MOD", "C", "rebirth.mod", "Dialogue.mod", "A.mod",];
        Assert.Equal(["A", "B.x", "A"], LoadOrder.ParseModsCfg(lines));
    }

    [Fact]
    public void Stock_buildings_scales_unclaimed_tier_five_walls_and_gates_at_default_scale()
    {
        var wall = Record("2940-Walls2.mod", New, name: "Defensive Wall V", type: FcsRecordType.Building);
        wall.Floats["scale"] = 1f;
        wall.References["wall subsections"] = [new("3017-walls.mod", 0, 0, 0)];
        var subsection = Record("3017-walls.mod", New, name: "Defensive Wall V Short", type: FcsRecordType.Building);
        subsection.Floats["scale"] = 1f;
        var gate = Record("2935-Walls2.mod", New, name: "Defensive Gate V", type: FcsRecordType.Building);
        gate.Floats["scale"] = 1f;
        var strongWalls = Record("2996-gamedata.base", New, name: "Strong Defensive Walls", type: FcsRecordType.Research);

        var db = new GameDatabase();
        db.Apply(File(wall, subsection, gate, strongWalls), "gamedata.base");
        StockBuildings.Add(db);

        Assert.Equal(0.85f, db.Find("2940-Walls2.mod")!.GetFloat("scale"), 1e-4f);
        Assert.Equal(0.85f, db.Find("3017-walls.mod")!.GetFloat("scale"), 1e-4f);
        Assert.Equal(0.85f, db.Find("2935-Walls2.mod")!.GetFloat("scale"), 1e-4f);

        // Claimed by a mod's research: left at 1.
        var modResearch = Record("1-mod.mod", New, name: "Mod Walls", type: FcsRecordType.Research);
        modResearch.References["enable buildings"] = [new("2940-Walls2.mod", 0, 0, 0)];
        var claimedDb = new GameDatabase();
        claimedDb.Apply(File(wall, subsection, gate, strongWalls, modResearch), "gamedata.base");
        StockBuildings.Add(claimedDb);

        Assert.Equal(1f, claimedDb.Find("2940-Walls2.mod")!.GetFloat("scale"), 1e-4f);
        Assert.Equal(1f, claimedDb.Find("3017-walls.mod")!.GetFloat("scale"), 1e-4f);
        Assert.Equal(0.85f, claimedDb.Find("2935-Walls2.mod")!.GetFloat("scale"), 1e-4f);

        // Custom scale set by data or a mod: left untouched.
        var customGate = Record("2935-Walls2.mod", New, name: "Defensive Gate V", type: FcsRecordType.Building);
        customGate.Floats["scale"] = 0.9f;
        var customDb = new GameDatabase();
        customDb.Apply(File(customGate, strongWalls), "gamedata.base");
        StockBuildings.Add(customDb);

        Assert.Equal(0.9f, customDb.Find("2935-Walls2.mod")!.GetFloat("scale"), 1e-4f);
    }

    [Fact]
    [Slow]
    public void Base_game_loads_with_every_record_accounted_for()
    {
        var install = GameInstall.Locate();
        Assert.SkipWhen(install is null, $"No Kenshi install configured ({GameInstall.EnvironmentVariable}).");

        var order = LoadOrder.BaseGame(install!);
        var db = InstallData.BaseGame!;

        var files = order.Entries.Select(e => FcsReader.ReadFile(e.Path)).ToList();
        var defined = files.SelectMany(f => f.Records)
            .Where(r => !r.IsModified)
            .Select(r => r.StringId)
            .ToHashSet();
        var everRemoved = files.SelectMany(f => f.Records)
            .Where(r => r.IsRemoved)
            .Select(r => r.StringId)
            .ToHashSet();
        // The gear blueprints' research is made at load, one <id>.TECH.1 per ARMOUR, CONTAINER and CROSSBOW (GameDatabase.AddGearBlueprints),
        // and built-in records (such as the built-in copper drills) are added when no mod defines them (GameDatabase.BuiltInRecords).
        defined.UnionWith(db.Records.Values
            .Where(r => r.Type is FcsRecordType.Armour or FcsRecordType.Container or FcsRecordType.Crossbow)
            .Select(r => r.StringId + ".TECH.1"));
        defined.UnionWith(db.BuiltInRecords);

        // Every surviving record was defined somewhere; every defined record either survives or was removed.
        Assert.All(db.Records.Keys, id => Assert.Contains(id, defined));
        Assert.All(defined.Where(id => !db.Records.ContainsKey(id)), id => Assert.Contains(id, everRemoved));

        // The base game is consistent under these rules: nothing to report, and no reference dangles.
        Assert.Empty(db.Issues);
        Assert.All(db.Records.Values, r =>
        {
            foreach (var list in r.ReferenceLists)
            {
                foreach (var reference in r.GetReferences(list))
                {
                    Assert.True(db.Find(reference.TargetStringId) is not null, $"{r.StringId} '{list}' -> {reference.TargetStringId}");
                }
            }
        });
    }
}
