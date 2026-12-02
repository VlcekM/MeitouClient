using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.World;

namespace Meitou.Modding;

/// <summary>
/// What a mod gets in <see cref="IModDataPhase.EditData"/> (docs/modding.md "Data phase"): the merged records so far to read, and record changes
/// in the form of a <c>.mod</c> file's records, queued and applied in order when it returns, each merged as a data file's record listed after
/// every loaded one (docs/formats/fcs-mod.md "Merging"). Changes can be queued only during <see cref="IModDataPhase.EditData"/> and
/// <see cref="IModDataPhase.EditLateData"/>.
/// </summary>
public sealed class ModDataContext
{
    /// <summary>
    /// The changes queued, in order.
    /// </summary>
    readonly List<FcsRecord> _changes = [];

    /// <summary>
    /// The level files queued (<see cref="AddLevelFile"/>), in order.
    /// </summary>
    readonly List<CodeLevelFile> _levelFiles = [];

    /// <summary>
    /// Made by the host for one mod before its <see cref="IModDataPhase.EditData"/>.
    /// </summary>
    internal ModDataContext(LoadedMod mod, GameDatabase data, GameInstall? install = null)
    {
        Mod = mod;
        Data = data;
        Install = install;
    }

    /// <summary>
    /// The game install whose data is read (its folders, load order, heightmap and level files, for a mod that reads the world before it places
    /// anything: <see cref="WorldLevelData.Load(GameInstall, GameDatabase, bool)"/> with <see cref="Data"/> gives the level data with the earlier
    /// mods' level files); null where the data was read without one (tests).
    /// </summary>
    public GameInstall? Install { get; }

    /// <summary>
    /// The mod this context belongs to.
    /// </summary>
    internal LoadedMod Mod { get; }

    /// <summary>
    /// Whether changes may be queued: true during <see cref="IModDataPhase.EditData"/>, cleared when it returns.
    /// </summary>
    internal bool Open { get; set; } = true;

    /// <summary>
    /// The mod's manifest id.
    /// </summary>
    public string Id => Mod.Manifest.Id;

    /// <summary>
    /// The mod's name (its <c>.mod</c> file's stem, as in mods.cfg).
    /// </summary>
    public string Name => Mod.Info.Name;

    /// <summary>
    /// The mod's folder (its <c>.mod</c> file's).
    /// </summary>
    public string Folder => Mod.Info.Folder;

    /// <summary>
    /// The mod's code manifest.
    /// </summary>
    public CodeModManifest Manifest => Mod.Manifest;

    /// <summary>
    /// The merged records: every data file and translation, and the changes of the mods before this one. Read it only: change records through
    /// <see cref="Edit"/>, <see cref="Add"/>, <see cref="Remove"/> and <see cref="Apply"/>, which this mod's reads do not see until it returns.
    /// Writing to it directly (its records' tables, its methods that change records) is unsupported: such a change is not checked, not counted
    /// as the mod's and not in the navmesh cache key.
    /// </summary>
    public GameDatabase Data { get; }

    /// <summary>
    /// The data file the changes count as made by (a record's <c>ModifiedBy</c>, and the file named in a problem): the mod's own <c>.mod</c> file.
    /// </summary>
    internal string FileName => Path.GetFileName(Mod.Info.Path);

    /// <summary>
    /// The changes queued, in order.
    /// </summary>
    internal IReadOnlyList<FcsRecord> Changes => _changes;

    /// <summary>
    /// The level files queued, in order.
    /// </summary>
    internal IReadOnlyList<CodeLevelFile> LevelFiles => _levelFiles;

    /// <summary>
    /// Queues a change of the loaded record <paramref name="stringId"/> and returns it to fill: a value set replaces the record's value of that
    /// key, a reference set adds or replaces that entry (<see cref="FcsReference.Removed"/> takes it out), and setting <see cref="FcsRecord.Name"/>
    /// with flag 2 in <see cref="FcsRecord.Flags"/> renames the record. Throws <see cref="ArgumentException"/> when no such record is loaded.
    /// </summary>
    public FcsRecord Edit(string stringId)
    {
        EnsureOpen();
        var record = Data.Find(stringId) ?? throw new ArgumentException($"no record {stringId} is loaded", nameof(stringId));
        return Queue(new FcsRecord { StringId = stringId, RecordType = record.Type, Name = record.Name, Flags = 1 });
    }

    /// <summary>
    /// Queues a new record and returns it to fill. Throws <see cref="ArgumentException"/> when a record of that id is loaded already.
    /// </summary>
    public FcsRecord Add(string stringId, FcsRecordType type, string name)
    {
        EnsureOpen();
        if (Data.Find(stringId) is not null) throw new ArgumentException($"record {stringId} is loaded already", nameof(stringId));

        return Queue(new FcsRecord { StringId = stringId, RecordType = type, Name = name });
    }

    /// <summary>
    /// Queues the removal of the loaded record <paramref name="stringId"/> (its <c>REMOVED</c> bool, as a data file removes one). Throws
    /// <see cref="ArgumentException"/> when no such record is loaded.
    /// </summary>
    public void Remove(string stringId) => Edit(stringId).Bools[FcsRecord.RemovedKey] = true;

    /// <summary>
    /// Queues <paramref name="record"/> as a data file's record, as it is (its flags decide whether it defines, changes or renames).
    /// </summary>
    public void Apply(FcsRecord record) => Queue(record);

    /// <summary>
    /// Queues <paramref name="file"/> as the level file <paramref name="fileName"/> of this mod's own level layer (docs/formats/zones.md "Mods"):
    /// read as if it lay in the mod's <c>leveldata</c> folder, in a layer right after that folder's, so a town or building it places is the
    /// game's like any map mod's. Written now, so later changes to <paramref name="file"/> do not count. Throws <see cref="ArgumentException"/>
    /// for a name the level loader does not read (<c>zone.X.Y.zone</c>, <c>leveldata.level</c>, <c>interiors.level</c>).
    /// </summary>
    public void AddLevelFile(string fileName, FcsFile file)
    {
        EnsureOpen();
        ArgumentNullException.ThrowIfNull(file);
        if (!CodeLevelFile.IsLevelFileName(fileName)) throw new ArgumentException($"{fileName} is not a level file name", nameof(fileName));

        using var bytes = new MemoryStream();
        FcsWriter.Write(file, bytes);
        _levelFiles.Add(new CodeLevelFile(Path.GetFileNameWithoutExtension(FileName), fileName, bytes.ToArray()));
    }

    /// <summary>
    /// Writes a line to the game's log, tagged with the mod's id.
    /// </summary>
    public void Log(string message) => Console.WriteLine($"mod       {Id}: {message}");

    /// <summary>
    /// Writes a line to the game's error log, tagged with the mod's id.
    /// </summary>
    public void LogError(string message) => Console.Error.WriteLine($"mod       {Id}: {message}");

    /// <summary>
    /// Adds <paramref name="record"/> to the queue and returns it.
    /// </summary>
    FcsRecord Queue(FcsRecord record)
    {
        EnsureOpen();
        ArgumentNullException.ThrowIfNull(record);
        _changes.Add(record);
        return record;
    }

    /// <summary>
    /// Throws <see cref="InvalidOperationException"/> once <see cref="IModDataPhase.EditData"/> has returned: a change queued later would never be
    /// applied.
    /// </summary>
    void EnsureOpen()
    {
        if (!Open) throw new InvalidOperationException("game data changes can be queued only during EditData or EditLateData");
    }
}
