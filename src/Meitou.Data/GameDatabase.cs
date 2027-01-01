using System.Text.Json;
using Meitou.Content;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Dialogue;
using Meitou.Localisation;

namespace Meitou.Data;

/// <summary>
/// All game records after applying the files of a load order, with the merge rules in docs/formats/fcs-mod.md ("Merging"): the game's own loader
/// rules, which differ from the editor's in places.
/// </summary>
public sealed class GameDatabase
{
    #region Records

    /// <summary>
    /// Every loaded record by string id; a record whose merged <c>REMOVED</c> bool is true is taken out.
    /// </summary>
    readonly Dictionary<string, GameRecord> _records = new(StringComparer.Ordinal);

    /// <summary>
    /// Ids of records a translation file created because no data file defined them (its entries for mods that are not loaded);
    /// <see cref="DropTranslationOnlyRecords"/> removes them after loading.
    /// </summary>
    readonly HashSet<string> _translationOnly = new(StringComparer.Ordinal);

    /// <summary>
    /// Ids of the records Meitou's built-in features added or completed (<see cref="BuiltInRecords"/>).
    /// </summary>
    readonly HashSet<string> _builtIn = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether the records this database makes are local (<see cref="GameRecord.IsLocal"/>): it is a level file's own database, whose records no
    /// other copy of the game data has by string id.
    /// </summary>
    public bool LocalRecords { get; init; }

    /// <summary>
    /// Every loaded record by string id.
    /// </summary>
    public IReadOnlyDictionary<string, GameRecord> Records => _records;

    /// <summary>
    /// Ids of the records a built-in feature of Meitou added, completed or unlocked after the files (the copper drills,
    /// <see cref="Gameplay.Construction.CopperDrills"/>, and the stock town buildings and their copies,
    /// <see cref="Gameplay.Construction.StockBuildings"/>), which its setting may keep out of play; a record a data file defined whole and Meitou left
    /// alone is not listed.
    /// </summary>
    public IReadOnlySet<string> BuiltInRecords => _builtIn;

    /// <summary>
    /// Changes whenever a file, a translation or a post-pass adds, removes or changes records: what an index built over them checks.
    /// </summary>
    public int Version { get; private set; }

    /// <summary>
    /// Files applied so far, in order.
    /// </summary>
    public List<string> Files { get; } = [];

    /// <summary>
    /// The load order's files that failed to load and were left out (they do not open, or their file type is unknown), in order.
    /// </summary>
    public List<LoadOrderEntry> NotLoaded { get; } = [];

    /// <summary>
    /// The header of each file applied (version, author, description), by file name.
    /// </summary>
    public Dictionary<string, FileHeader> Headers { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Problems found while applying files. None of them stop loading.
    /// </summary>
    public List<GameDataIssue> Issues { get; } = [];

    /// <summary>
    /// The record of <paramref name="stringId"/>, or null when none is loaded.
    /// </summary>
    public GameRecord? Find(string stringId) => _records.GetValueOrDefault(stringId);

    /// <summary>
    /// The name of a <paramref name="what"/> (<c>character</c>, <c>squad</c>, <c>outpost</c>, <c>faction</c>, <c>place</c>) made from record
    /// <paramref name="record"/> ("" none) and called <paramref name="name"/>, as the mods' text sources show it
    /// (<see cref="ShownText.Name"/>: still its record's name, asked as the record's; else as a name of its own). Display only.
    /// </summary>
    public string ShownName(string what, string record, string name) => ShownName(what, record, name, 0, ShownPlace.Unknown);

    /// <summary>
    /// As <see cref="ShownName(string, string, string)"/>, for one character's name: <paramref name="character"/> its lasting id (0: none),
    /// <paramref name="place"/> where it is shown (<see cref="ShownText.Name(string, string, string, string, ulong, ShownPlace)"/>).
    /// </summary>
    public string ShownName(string what, string record, string name, ulong character, ShownPlace place) =>
        !ShownText.Any ? name
            : ShownText.Name(what, record ?? "", record is { Length: > 0 } && Find(record) is { } r ? r.Name : "", name, character, place);

    /// <summary>
    /// Every record of <paramref name="type"/>, in no defined order (a scan of all records each call).
    /// </summary>
    public IEnumerable<GameRecord> OfType(FcsRecordType type) => _records.Values.Where(r => r.Type == type);

    /// <summary>
    /// Every record of <paramref name="type"/> in the order the original lists them (<c>FUN_1406c0420</c>, <c>GameDataContainer::getDataOfType</c>):
    /// its per-type map by string id, a boost hash map filled in load order (docs/formats/boost-unordered.md).
    /// </summary>
    public List<GameRecord> OfTypeInGameOrder(FcsRecordType type) =>
        BoostHashOrder.Of(OfType(type).Select(r => r.StringId), BoostHashOrder.StringHash).ConvertAll(id => _records[id]);

    /// <summary>
    /// The mods whose data files (or data phase, which counts as the mod's <c>.mod</c> file) define or change <paramref name="record"/>, by name
    /// (the file without <c>.mod</c>), each once, in load order; empty for a base-game record no mod changed. The core files
    /// (<see cref="LoadOrder.BaseFiles"/>) and translation files are not mods.
    /// </summary>
    public IReadOnlyList<string> ModsOf(GameRecord record)
    {
        var mods = new List<string>();
        foreach (var file in record.ModifiedBy.Prepend(record.DefinedBy))
        {
            if (LoadOrder.BaseFiles.Contains(file) || Translations.Contains(file)) continue;

            string name = file.EndsWith(".mod", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file;
            if (!mods.Contains(name)) mods.Add(name);
        }

        return mods;
    }

    /// <summary>
    /// Translation files applied, by file name, in order (not in <see cref="Files"/>: they are not data files a save depends on).
    /// </summary>
    public List<string> Translations { get; } = [];

    /// <summary>
    /// A fingerprint of each set of changes code merged after the data files (<see cref="Change"/>: a code mod's data phase, docs/modding.md "Data
    /// phase"), in order, for the caches keyed on what the records were made from; empty when no code changed them.
    /// </summary>
    public List<string> CodeEdits { get; } = [];

    #endregion

    #region Loading

    /// <summary>
    /// What the game loader keeps from one file to the next (its value buffer), for the files of this database's load.
    /// </summary>
    readonly FcsLoaderSession _loader = new();

    /// <summary>
    /// Reads and applies every file of <paramref name="loadOrder"/>: the core files, the language's core translation, the mods, then the translation
    /// of the first mod that has one (docs/formats/localisation.md, "Data translation"). <paramref name="edit"/> (the code mods' data phase,
    /// docs/modding.md "Data phase") runs on the merged records after the translations and before the loader's own passes (wall masters, gear
    /// blueprints, the copper drills), so its changes are treated like a last data file's.
    /// </summary>
    public static GameDatabase Load(LoadOrder loadOrder, Action<GameDatabase>? edit = null)
    {
        var db = new GameDatabase();
        db.Issues.AddRange(loadOrder.Issues);
        bool coreTranslated = false;
        foreach (var entry in loadOrder.Entries)
        {
            if (!coreTranslated && !LoadOrder.BaseFiles.Contains(entry.Name))
            {
                db.LoadTranslation(loadOrder.Language.CoreTranslationFile);
                coreTranslated = true;
            }
            db.LoadDataFile(entry);
        }
        if (!coreTranslated) db.LoadTranslation(loadOrder.Language.CoreTranslationFile);
        db.LoadTranslation(loadOrder.Language.ModTranslationFile);
        db.DropTranslationOnlyRecords();
        edit?.Invoke(db);
        db.AddWallMasters();
        db.AddGearBlueprints();
        Gameplay.Construction.CopperDrills.Add(db);
        Gameplay.Construction.StockBuildings.Add(db);
        return db;
    }

    /// <summary>
    /// The signature before <c>edit</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public static GameDatabase Load(LoadOrder loadOrder) => Load(loadOrder, null);

    /// <summary>
    /// Reads and applies one data file of the load order as the game does (docs/formats/fcs-mod.md, "Game loader", "Files that fail to load"): one
    /// that does not open or has a file type outside 8..17 is left out (<see cref="NotLoaded"/>); one that ends early is applied as far as the
    /// loader gets.
    /// </summary>
    void LoadDataFile(LoadOrderEntry entry)
    {
        FcsGameLoader loader;
        try
        {
            loader = OpenLoader(entry.Path, LoaderName(entry));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FcsFormatException)
        {
            Issues.Add(new GameDataIssue(GameDataIssueKind.DataFileNotLoaded, entry.Name, null, e.Message));
            NotLoaded.Add(entry);
            return;
        }

        Version++;
        Files.Add(entry.Name);
        Headers[entry.Name] = HeaderOf(entry.Path);
        while (loader.Next() is { } record)
            Apply(record, entry.Name);
        ReportLoad(loader, entry.Name, entry.Path);
    }

    /// <summary>
    /// Applies a <c>.translation</c> file like any data file (the game loads it with the same loader, <b>Verified</b> <c>Fcs_LoadTranslationFile</c>
    /// → <c>GameDataContainer_Load</c>, with no entry name): its records change the names and text fields of records already loaded. A file that
    /// cannot be opened or has a bad file type is reported as an issue and skipped, as the game logs an error and goes on.
    /// </summary>
    public void LoadTranslation(string? path)
    {
        if (path is null) return;
        if (path.EndsWith(".translation.json", StringComparison.OrdinalIgnoreCase))
        {
            LoadRecordTexts(path);
            return;
        }

        string fileName = Path.GetFileName(path);
        FcsGameLoader loader;
        try
        {
            loader = OpenLoader(path, "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FcsFormatException)
        {
            Issues.Add(new GameDataIssue(GameDataIssueKind.TranslationNotLoaded, fileName, null, e.Message));
            return;
        }

        Version++;
        Translations.Add(fileName);
        while (loader.Next() is { } source)
            ApplyTranslated(source, fileName);
        ReportLoad(loader, fileName, path);
    }

    /// <summary>
    /// Applies Meitou's text form of a translation (<see cref="RecordTextFile"/>) as the <c>.translation</c> file with the same changes would be:
    /// each entry renames its record and sets its string fields, and each word swap it defines is made as such a file's are. An entry for a record no data file defined is skipped (a binary translation's
    /// would be dropped after loading, <see cref="DropTranslationOnlyRecords"/>). A file that cannot be read is reported and skipped.
    /// </summary>
    void LoadRecordTexts(string path)
    {
        string fileName = Path.GetFileName(path);
        RecordTextFile.Contents contents;
        try
        {
            contents = RecordTextFile.Read(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            Issues.Add(new GameDataIssue(GameDataIssueKind.TranslationNotLoaded, fileName, null, e.Message));
            return;
        }

        Version++;
        Translations.Add(fileName);
        foreach (var entry in contents.Records)
        {
            if (_records.GetValueOrDefault(entry.StringId) is { } record)
                ApplyTranslated(TranslationRecord(entry, record), fileName);
        }

        int next = 1;
        foreach (var swap in contents.WordSwaps)
        {
            foreach (var source in SwapRecords(swap, fileName, ref next))
                ApplyTranslated(source, fileName);
        }
    }

    /// <summary>
    /// The records a <c>.translation</c> defines for one gendered word swap of its own, as ru_RU's are made (docs/formats/localisation.md): the
    /// WORD_SWAPS record, a DIALOGUE_LINE with the female text under an IS_FEMALE condition on the swap's <c>who</c>, and one with the male text
    /// and no condition. Their ids are <c>&lt;n&gt;-&lt;file&gt;</c>, numbered from <paramref name="next"/>.
    /// </summary>
    static IEnumerable<FcsRecord> SwapRecords(RecordTextFile.GenderSwap swap, string fileName, ref int next)
    {
        string Id(ref int n) => $"{n++}-{fileName}";
        string swapId = Id(ref next), femaleId = Id(ref next), conditionId = Id(ref next), maleId = Id(ref next);

        var condition = new FcsRecord { StringId = conditionId, RecordType = FcsRecordType.DialogAction, Name = "DIALOG_ACTION" };
        condition.Ints["condition name"] = DialogueConditions.IsFemale;
        condition.Ints["compare by"] = 0;
        condition.Ints["who"] = (int)swap.Who;
        condition.Ints["tag"] = -1;

        var female = SwapLine(femaleId, swap.Female);
        female.References["conditions"] = [new FcsReference(conditionId, 1, 0, 0)];
        var male = SwapLine(maleId, swap.Male);

        var record = new FcsRecord { StringId = swapId, RecordType = FcsRecordType.WordSwaps, Name = swap.Name };
        record.References["lines"] = [new FcsReference(femaleId, 0, 0, 0), new FcsReference(maleId, 0, 0, 0)];
        return [condition, female, male, record];
    }

    /// <summary>
    /// A word swap's DIALOGUE_LINE saying <paramref name="text"/>, defined by the translation (MODIFIED clear).
    /// </summary>
    static FcsRecord SwapLine(string id, string text)
    {
        var line = new FcsRecord { StringId = id, RecordType = FcsRecordType.DialogueLine, Name = "DIALOGUE_LINE" };
        line.Strings["text0"] = text;
        line.Floats["chance permanent"] = 100;
        line.Floats["chance temporary"] = 100;
        return line;
    }

    /// <summary>
    /// The <c>.translation</c> record that says what <paramref name="entry"/> says about <paramref name="record"/>: a change (MODIFIED) that
    /// renames it when the entry has a name.
    /// </summary>
    static FcsRecord TranslationRecord(RecordTextFile.Entry entry, GameRecord record)
    {
        var source = new FcsRecord
        {
            StringId = entry.StringId,
            RecordType = record.Type,
            Name = entry.Name ?? record.Name,
            Flags = entry.Name is null ? 1u : 3u,
        };
        foreach (var (key, text) in entry.Strings)
            source.Strings[key] = text;
        return source;
    }

    /// <summary>
    /// <see cref="Apply(FcsRecord, string, bool)"/> for a record of a translation file. A rename keeps the English name in
    /// <see cref="GameRecord.BaseName"/>; the <c>_original_*</c> strings (the English text the translator saw) are not kept, nothing reads them.
    /// A record no data file defined is a placeholder, except the word swaps the translation defines itself (<see cref="OwnWordSwap"/>).
    /// </summary>
    void ApplyTranslated(FcsRecord source, string fileName)
    {
        foreach (var key in source.Strings.Keys.Where(k => k.StartsWith("_original_", StringComparison.Ordinal)).ToList())
            source.Strings.Remove(key);
        bool known = _records.ContainsKey(source.StringId);
        Apply(source, fileName, translation: true);
        if (!known && !OwnWordSwap(source) && _records.ContainsKey(source.StringId)) _translationOnly.Add(source.StringId);
    }

    /// <summary>
    /// Whether a translation record is part of the word swaps the translation defines itself (MODIFIED clear; WORD_SWAPS, their DIALOGUE_LINEs and
    /// conditions): the gendered endings its names and texts take as tokens (docs/formats/localisation.md). Other records it defines with no data
    /// file defining them (a CHARACTER, a FACTION, a NEW_GAME_STARTOFF in ru_RU) are dropped, as they would reach lists.
    /// </summary>
    static bool OwnWordSwap(FcsRecord source) =>
        !source.IsModified && source.RecordType is FcsRecordType.WordSwaps or FcsRecordType.DialogueLine or FcsRecordType.DialogAction;

    /// <summary>
    /// Starts the game loader on the file at <paramref name="path"/>; <paramref name="entryName"/> and the path go in as the game has them, bytes in
    /// the code page names are kept in (<see cref="GameNameEncoding"/>).
    /// </summary>
    FcsGameLoader OpenLoader(string path, string entryName) =>
        new(File.ReadAllBytes(path), AsGameBytes(path), AsGameBytes(entryName), _loader, _records.ContainsKey);

    /// <summary>
    /// The load entry's name the game loads a file under: <c>base</c> for <c>gamedata.base</c>, a mod's name (its file without <c>.mod</c>).
    /// </summary>
    static string LoaderName(LoadOrderEntry entry) => entry.Name == "gamedata.base" ? "base" : Path.GetFileNameWithoutExtension(entry.Name);

    /// <summary>
    /// <paramref name="text"/> as the game's bytes in the code page names are kept in, as an FCS string holds bytes (<see cref="LosslessUtf8"/>).
    /// </summary>
    static string AsGameBytes(string text) => LosslessUtf8.GetString(GameNameEncoding.Encoding.GetBytes(text));

    /// <summary>
    /// The header fields of the file at <paramref name="path"/>, which the loader skips, for Meitou's mod report; defaults when unreadable.
    /// </summary>
    static FileHeader HeaderOf(string path)
    {
        var header = FcsReader.TryReadHeader(path) ?? new FcsFile();
        return new(header.Version, header.Author, header.Description);
    }

    /// <summary>
    /// Reports what the loader met in a file: an early end (<see cref="GameDataIssueKind.DataFileDamaged"/>) and out-of-date GLOBAL_CONSTANTS
    /// changes (<see cref="GameDataIssueKind.OutdatedConstants"/>, the game's "Mod Warning" box naming <paramref name="path"/>).
    /// </summary>
    void ReportLoad(FcsGameLoader loader, string fileName, string path)
    {
        foreach (var stringId in loader.OutdatedConstants)
            Issue(GameDataIssueKind.OutdatedConstants, fileName, stringId, path);

        if (!loader.Damaged) return;

        string stop = loader.StoppedAt is { } at
            ? $"; reading stopped at byte {at}, where the game goes on with values the file does not decide"
            : "; read to the end with the values last read";
        Issues.Add(new GameDataIssue(GameDataIssueKind.DataFileDamaged, fileName, null, "the file ends early" + stop));
    }

    /// <summary>
    /// Drops the placeholders a translation file created when no data file touched them. A translation file lists records of mods that may
    /// not be loaded; the game creates them from the translation's changes, Meitou drops them so a record with only a name and a description never
    /// reaches a list (Meitou choice, docs/formats/localisation.md). The word swaps the translation defines itself are kept.
    /// </summary>
    internal void DropTranslationOnlyRecords()
    {
        Version++;
        foreach (var id in _translationOnly) _records.Remove(id);
        _translationOnly.Clear();
    }

    /// <summary>
    /// The loader's post-pass (docs/formats/fcs-mod.md "Game loader", <b>Verified</b> <c>FUN_1406c34f0</c>): every BUILDING whose <c>link type</c> is
    /// not 3 (SINGLE: towers, gates) sets a <c>wall master</c> reference (values 0, 0, 0) on each record its <c>wall subsections</c> lists, back to
    /// itself; a subsection that is not loaded is skipped. Run once after the files.
    /// </summary>
    public void AddWallMasters()
    {
        Version++;
        foreach (var master in _records.Values)
        {
            if (master.Type != FcsRecordType.Building || master.GetInt("link type") == 3) continue;
            foreach (var sub in master.GetReferences("wall subsections"))
                if (_records.TryGetValue(sub.TargetStringId, out var section))
                    section.ReferenceList("wall master")[master.StringId] = new ReferenceValues(0, 0, 0);
        }
    }

    /// <summary>
    /// The research of gear blueprints (docs/game/buildings-production.md "Blueprints", <b>Verified</b> <c>Research::_setup</c> ->
    /// <c>_createBlueprintsFor</c>): each ARMOUR, CONTAINER and CROSSBOW gets a RESEARCH <c>&lt;id&gt;.TECH.1</c>, a copy of <c>RESEARCH_TEMPLATE</c>
    /// named as the item, <c>blueprint only</c>, <c>money</c> = trunc(ItemValue(item, 40, raw) x <c>blueprint price mult</c>), enabling the item's
    /// craft and showing as <c>BLUEPRINT_ITEM_ARMOUR</c> (armour) or <c>BLUEPRINT_ITEM_GEAR</c>. An id that already exists is kept (the original's
    /// handling of that is <b>Unknown</b>). Run once after the files and translations.
    /// </summary>
    public void AddGearBlueprints()
    {
        Version++;
        var template = Find("RESEARCH_TEMPLATE") is { Type: FcsRecordType.Research } t ? t : null;
        var prices = Gameplay.Economy.PriceConstants.FromDatabase(this);
        foreach (var item in _records.Values.Where(r => r.Type is FcsRecordType.Armour or FcsRecordType.Container or FcsRecordType.Crossbow).ToList())
        {
            string id = item.StringId + ".TECH.1";
            if (_records.ContainsKey(id)) continue;
            var research = new GameRecord(id, FcsRecordType.Research, item.BaseName, item.DefinedBy);
            if (item.Name != item.BaseName) research.Translate(item.Name);
            if (template is not null) CopyFields(template, research);
            research.BoolTable["blueprint only"] = true;
            research.IntTable["money"] = (int)(Gameplay.Economy.ItemValue.Of(this, item, 40, false, prices) * prices.BlueprintPriceMult);
            string enable = item.Type switch
            {
                FcsRecordType.Armour => "enable armour",
                FcsRecordType.Container => "enable backpack",
                _ => "enable crossbow"
            };
            research.ReferenceList(enable)[item.StringId] = new ReferenceValues(0, 0, 0);
            string blueprintItem = item.Type == FcsRecordType.Armour ? "BLUEPRINT_ITEM_ARMOUR" : "BLUEPRINT_ITEM_GEAR";
            research.ReferenceList("blueprint item")[blueprintItem] = new ReferenceValues(0, 0, 0);
            _records.Add(id, research);
        }
    }

    /// <summary>
    /// Adds a record a built-in feature made (<see cref="Gameplay.Construction.CopperDrills"/>) and returns it.
    /// </summary>
    internal GameRecord AddBuiltIn(GameRecord record)
    {
        Version++;
        _records.Add(record.StringId, record);
        return record;
    }

    /// <summary>
    /// Lists <paramref name="id"/> in <see cref="BuiltInRecords"/>.
    /// </summary>
    internal void MarkBuiltIn(string id)
    {
        Version++;
        _builtIn.Add(id);
    }

    #endregion

    #region Merging

    /// <summary>
    /// Copies every value, reference and instance of <paramref name="from"/> onto <paramref name="to"/>, replacing values of the same key and kind
    /// and instances of the same id. A building's instances are its nodes, lights and effects: a copy without them takes no turret (#3380).
    /// </summary>
    internal static void CopyFields(GameRecord from, GameRecord to)
    {
        if (from.BoolTableOrNull is { Count: > 0 } bools) CopyTable(bools, to.BoolTable);
        if (from.FloatTableOrNull is { Count: > 0 } floats) CopyTable(floats, to.FloatTable);
        if (from.IntTableOrNull is { Count: > 0 } ints) CopyTable(ints, to.IntTable);
        if (from.Vector3TableOrNull is { Count: > 0 } v3s) CopyTable(v3s, to.Vector3Table);
        if (from.Vector4TableOrNull is { Count: > 0 } v4s) CopyTable(v4s, to.Vector4Table);
        if (from.StringTableOrNull is { Count: > 0 } strings) CopyTable(strings, to.StringTable);
        if (from.FilenameTableOrNull is { Count: > 0 } filenames) CopyTable(filenames, to.FilenameTable);
        foreach (var list in from.ReferenceLists)
            foreach (var r in from.GetReferences(list)) to.ReferenceList(list)[r.TargetStringId] = r.Values;
        foreach (var instance in from.Instances.Values) to.MutableInstances[instance.Id] = Copy(instance);
    }

    /// <summary>
    /// An instance of its own with the values of <paramref name="from"/>.
    /// </summary>
    static GameInstance Copy(GameInstance from)
    {
        var copy = new GameInstance(from.Id) { Target = from.Target, Position = from.Position, Rotation = from.Rotation };
        copy.States.AddRange(from.States);
        return copy;
    }

    /// <summary>
    /// Copies the values of <paramref name="from"/> whose key and kind <paramref name="to"/> lacks, each reference list <paramref name="to"/> has no
    /// entry in, and the instances of <paramref name="from"/> when <paramref name="to"/> has none, keeping everything <paramref name="to"/> has.
    /// </summary>
    internal static void CopyMissingFields(GameRecord from, GameRecord to)
    {
        if (from.BoolTableOrNull is { Count: > 0 } bools) CopyMissingTable(bools, to.BoolTable);
        if (from.FloatTableOrNull is { Count: > 0 } floats) CopyMissingTable(floats, to.FloatTable);
        if (from.IntTableOrNull is { Count: > 0 } ints) CopyMissingTable(ints, to.IntTable);
        if (from.Vector3TableOrNull is { Count: > 0 } v3s) CopyMissingTable(v3s, to.Vector3Table);
        if (from.Vector4TableOrNull is { Count: > 0 } v4s) CopyMissingTable(v4s, to.Vector4Table);
        if (from.StringTableOrNull is { Count: > 0 } strings) CopyMissingTable(strings, to.StringTable);
        if (from.FilenameTableOrNull is { Count: > 0 } filenames) CopyMissingTable(filenames, to.FilenameTable);
        foreach (var list in from.ReferenceLists.Where(l => to.ReferenceCount(l) == 0))
            foreach (var r in from.GetReferences(list)) to.ReferenceList(list)[r.TargetStringId] = r.Values;
        if (to.Instances.Count > 0) return;

        foreach (var instance in from.Instances.Values) to.MutableInstances[instance.Id] = Copy(instance);
    }

    /// <summary>
    /// Copies every entry of <paramref name="from"/> into <paramref name="to"/>, replacing existing keys.
    /// </summary>
    static void CopyTable<T>(Dictionary<string, T> from, Dictionary<string, T> to)
    {
        to.EnsureCapacity(to.Count + from.Count);
        foreach (var (k, v) in from) to[k] = v;
    }

    /// <summary>
    /// Copies every entry of <paramref name="from"/> whose key <paramref name="to"/> lacks.
    /// </summary>
    static void CopyMissingTable<T>(Dictionary<string, T> from, Dictionary<string, T> to)
    {
        to.EnsureCapacity(to.Count + from.Count);
        foreach (var (k, v) in from) to.TryAdd(k, v);
    }

    /// <summary>
    /// Applies one file on top of everything loaded so far.
    /// </summary>
    public void Apply(FcsFile file, string fileName)
    {
        Version++;
        Files.Add(fileName);
        Headers[fileName] = new(file.Version, file.Author, file.Description);
        foreach (var record in file.Records)
            Apply(record, fileName);
    }

    /// <summary>
    /// Merges one record change made by code after the data files (a code mod's data phase, docs/modding.md "Data phase") by the rules of a file's
    /// record, as if the file <paramref name="by"/> listed it after everything loaded so far; <paramref name="by"/> is not added to
    /// <see cref="Files"/>, and problems are <see cref="Issues"/> as a file's are.
    /// </summary>
    public void Change(FcsRecord change, string by)
    {
        Version++;
        Apply(change, by);
    }

    /// <summary>
    /// Merges one record of a file: finds or creates the record, merges each value table, the references and the instances, then removes the record
    /// when its merged <c>REMOVED</c> bool is true.
    /// </summary>
    void Apply(FcsRecord source, string fileName, bool translation = false)
    {
        var record = EnsureRecord(source, fileName, translation);
        CopyFields(source, record);

        // Checked on the merged record after each change: true takes the record out, so a later file that
        // lists the id starts a fresh record.
        if (record.GetBool(FcsRecord.RemovedKey))
            _records.Remove(record.StringId);
    }

    /// <summary>
    /// The record a source changes or defines: the existing one (warned about unless the source is a change), or a new one.
    /// </summary>
    GameRecord EnsureRecord(FcsRecord source, string fileName, bool translation)
    {
        var record = _records.GetValueOrDefault(source.StringId);
        if (!translation) _translationOnly.Remove(source.StringId);
        if (record is null)
        {
            // The game creates the record anyway (FUN_1406c0b50); the editor would skip it. A translation lists records of mods that need not be
            // loaded: no issue for those.
            if (source.IsModified && !translation)
                Issue(GameDataIssueKind.ModifiedRecordNotFound, fileName, source.StringId,
                    $"changes record '{source.Name}', which no earlier file defines; created from the change");
            record = new GameRecord(source.StringId, source.RecordType, source.Name, fileName) { IsLocal = LocalRecords };
            _records.Add(source.StringId, record);
            return record;
        }

        if (!source.IsModified)
            Issue(GameDataIssueKind.RecordAlreadyDefined, fileName, source.StringId,
                $"defines record '{record.Name}' again (first defined by {record.DefinedBy}); fields merged");
        if (source.RecordType != record.Type)
            Issue(GameDataIssueKind.ChangedRecordType, fileName, source.StringId,
                $"type {source.RecordType} differs from {record.Type}; kept {record.Type}");
        if (source.IsRenamed)
        {
            if (translation) record.Translate(source.Name);
            else record.Rename(source.Name);
        }
        if (source.BoolsOrNull is { Count: > 0 } bools && !LoadOrder.BaseFiles.Contains(fileName)) record.KeepMadeBools(bools);
        record.ModifiedBy.Add(fileName);
        return record;
    }

    /// <summary>
    /// Merges every value table, the references and the instances of <paramref name="source"/> into <paramref name="record"/>.
    /// </summary>
    internal static void CopyFields(FcsRecord source, GameRecord record)
    {
        if (source.BoolsOrNull is { Count: > 0 } bools) Merge(record.BoolTable, bools);
        if (source.FloatsOrNull is { Count: > 0 } floats) Merge(record.FloatTable, floats);
        if (source.IntsOrNull is { Count: > 0 } ints) Merge(record.IntTable, ints);
        if (source.Vector3SOrNull is { Count: > 0 } v3s) Merge(record.Vector3Table, v3s);
        if (source.Vector4SOrNull is { Count: > 0 } v4s) Merge(record.Vector4Table, v4s);
        if (source.StringsOrNull is { Count: > 0 } strings) Merge(record.StringTable, strings);
        if (source.FilenamesOrNull is { Count: > 0 } filenames) Merge(record.FilenameTable, filenames);
        MergeReferences(record, source);
        MergeInstances(record, source);
    }

    /// <summary>
    /// Merges the reference lists of <paramref name="source"/>: an entry with the removed values deletes the target from the list, any other sets
    /// its values.
    /// </summary>
    static void MergeReferences(GameRecord record, FcsRecord source)
    {
        if (source.ReferencesOrNull is not { Count: > 0 } references) return;

        foreach (var (list, refs) in references)
        {
            var target = record.ReferenceList(list);
            target.EnsureCapacity(target.Count + refs.Count);   // grown once (fewer needed when some repeat or go)
            foreach (var r in refs)
            {
                if (r.IsRemoved) target.Remove(r.TargetStringId);
                else target[r.TargetStringId] = new ReferenceValues(r.Value0, r.Value1, r.Value2);
            }
        }
    }

    /// <summary>
    /// Merges the instances of <paramref name="source"/> by id: a removed one clears the entry it names (target and states) but keeps it; any other
    /// sets target, position and rotation and appends its states.
    /// </summary>
    static void MergeInstances(GameRecord record, FcsRecord source)
    {
        if (source.InstancesOrNull is not { Count: > 0 } sourceInstances) return;

        var instances = record.MutableInstances;
        foreach (var si in sourceInstances)
        {
            if (si.IsRemoved)
            {
                // The game clears the instance but keeps its entry.
                if (instances.TryGetValue(si.Id, out var cleared))
                {
                    cleared.Target = "";
                    cleared.States.Clear();
                }
                continue;
            }
            if (!instances.TryGetValue(si.Id, out var instance))
                instances[si.Id] = instance = new GameInstance(si.Id);
            instance.Target = si.Target;
            instance.Position = si.Position;
            instance.Rotation = si.Rotation;
            instance.States.AddRange(si.States);
        }
    }

    /// <summary>
    /// Sets every key of <paramref name="from"/> in <paramref name="into"/>, replacing a value of the same key.
    /// </summary>
    static void Merge<T>(Dictionary<string, T> into, OrderedDictionary<string, T> from)
    {
        // Grown once to hold them all (fewer when keys repeat): set one by one, a record's tables grew by doubling, a quarter of a heavy mod
        // list's load.
        if (from.Count > 0) into.EnsureCapacity(into.Count + from.Count);
        foreach (var (k, v) in from) into[k] = v;
    }

    #endregion

    #region Issues

    /// <summary>
    /// Records a problem found while applying <paramref name="file"/>.
    /// </summary>
    void Issue(GameDataIssueKind kind, string file, string stringId, string message) =>
        Issues.Add(new GameDataIssue(kind, file, stringId, message));

    #endregion
}

/// <summary>
/// What kind of problem a <see cref="GameDataIssue"/> reports.
/// </summary>
public enum GameDataIssueKind
{
    /// <summary>
    /// A file in the load order (e.g. from <c>mods.cfg</c>) doesn't exist.
    /// </summary>
    MissingFile,
    /// <summary>
    /// A record changes a record no earlier file defines; the game creates it from the change.
    /// </summary>
    ModifiedRecordNotFound,
    /// <summary>
    /// A translation file could not be read; the game logs an error and goes on without it.
    /// </summary>
    TranslationNotLoaded,
    /// <summary>
    /// A record defines an id an earlier file already defined; its fields are merged.
    /// </summary>
    RecordAlreadyDefined,
    /// <summary>
    /// A record has a different type than the record it changes; the original type is kept.
    /// </summary>
    ChangedRecordType,
    /// <summary>
    /// A world level file could not be read (a mod's file with its zero bytes turned to spaces); it is left out.
    /// </summary>
    LevelFileNotLoaded,
    /// <summary>
    /// A data file of the load order does not open or has an unknown file type; the game leaves it out and goes on.
    /// </summary>
    DataFileNotLoaded,
    /// <summary>
    /// A data file ends before its declared content; what the game loader reads of it is applied and the file counts as loaded.
    /// </summary>
    DataFileDamaged,
    /// <summary>
    /// A type 11 or 13 file changes GLOBAL_CONSTANTS with tags: the game shows its "Mod Warning" box (the message is the file's path) and keeps the
    /// change untagged.
    /// </summary>
    OutdatedConstants,
}

/// <summary>
/// A data file's version, author and description.
/// </summary>
public sealed record FileHeader(int Version, string Author, string Description);

/// <summary>
/// A problem found while building the load order or applying a file: its kind, the file, the record's string id (null when it concerns the whole
/// file) and a message.
/// </summary>
public sealed record GameDataIssue(GameDataIssueKind Kind, string File, string? StringId, string Message)
{
    /// <summary>
    /// Whether the issue is a problem to show the player: any but a record defined again or one changed before any file defines it, which is how
    /// mods are built and what the game itself merges without a word (docs/formats/fcs-mod.md); those are only logged.
    /// </summary>
    public bool IsProblem => Kind is not (GameDataIssueKind.RecordAlreadyDefined or GameDataIssueKind.ModifiedRecordNotFound);

    public override string ToString() => StringId is null ? $"{File}: {Message}" : $"{File}: {StringId} {Message}";
}