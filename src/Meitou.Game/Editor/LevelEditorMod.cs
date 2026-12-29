using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.World;
using Meitou.Game.Building;

namespace Meitou.Game.Editor;

/// <summary>
/// The mod the level editor saves into (docs/game/level-editor.md "Save Mod"): any active one, as in the original, or <see cref="LevelEdits.ModName"/>,
/// which Meitou makes when it is saved into. The level files go into its <c>leveldata</c> folder over what it holds, the whole-map files (map features)
/// into the folder the game reads them from.
/// </summary>
sealed class LevelEditorMod(GameHost host, LevelEditorHost editor)
{
    #region The choice

    /// <summary>
    /// A mod's own folder of the files the game opens from its Landscape resource group (docs/formats/overview.md): map features and fog.
    /// </summary>
    static readonly string LandscapeFolder = Path.Combine("newland", "land", "textures");

    /// <summary>
    /// The mods that can be saved into, by name with their folders, read on first use: the active ones in load order, and Meitou's own.
    /// </summary>
    Dictionary<string, string>? _folders;

    /// <summary>
    /// Whether Meitou's own mod is among the active ones: the game reads what is saved into it only then.
    /// </summary>
    bool _ownActive;

    /// <summary>
    /// The mods that can be saved into.
    /// </summary>
    Dictionary<string, string> Folders => _folders ??= ReadFolders();

    /// <summary>
    /// The names the bar's mod box lists.
    /// </summary>
    internal IReadOnlyList<string> Names => [.. Folders.Keys];

    /// <summary>
    /// The mod saved into: the one chosen last while it is still active, else Meitou's own.
    /// </summary>
    internal string Name => host.Config.LevelEditorMod is { Length: > 0 } chosen && Folders.ContainsKey(chosen) ? chosen : LevelEdits.ModName;

    /// <summary>
    /// Chooses the mod to save into, kept for the next start (the original keeps it as <c>editor</c> in <c>settings.cfg</c>, a file Meitou does not
    /// write).
    /// </summary>
    internal void Choose(string name)
    {
        if (!Folders.ContainsKey(name)) return;

        host.Config.LevelEditorMod = name;
        host.Config.Save();
    }

    /// <summary>
    /// The active mods' folders by name (the file's, extension dropped), and Meitou's own beside the installed ones.
    /// </summary>
    Dictionary<string, string> ReadFolders()
    {
        var folders = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in LoadOrder.FromInstall(host.Install).Entries)
        {
            if (entry.Path.Length == 0 || LoadOrder.BaseFiles.Contains(entry.Name, StringComparer.OrdinalIgnoreCase)) continue;

            folders.TryAdd(Path.GetFileNameWithoutExtension(entry.Name), Path.GetDirectoryName(entry.Path)!);
        }

        _ownActive = folders.ContainsKey(LevelEdits.ModName);
        folders.TryAdd(LevelEdits.ModName, Path.Combine(host.Install.ModsDirectory, LevelEdits.ModName));
        return folders;
    }

    #endregion

    #region Saving

    /// <summary>
    /// The level files written since the game started.
    /// </summary>
    readonly LevelModFiles _files = new();

    /// <summary>
    /// Save Mod: writes the session's edits into the chosen mod; the message to show.
    /// </summary>
    internal string Save()
    {
        if (host.Replica is not null) return "MP town edits are saved automatically with the server save";
        if (host.Scene.Objects is not { } objects) return "Level editor: no level data loaded";

        editor.LevelEditsFollowWorld();
        string name = Name, folder = Folders[name], levels = Path.Combine(folder, WorldLevelData.ModDirectory);
        string levelFile = Path.Combine(levels, LevelEditorTowns.FileName);

        // What was saved and taken back since is a change of the mod's files too.
        bool buildingsEdited = !editor.LevelEdits.IsEmpty || _files.ZonesIn(levels).Any();
        bool levelDataEdited = editor.Towns.Edited || editor.Roads.Edited || _files.Wrote(levelFile);
        bool overlayEdited = editor.Roads.OverlayEdited;
        if (!buildingsEdited && !editor.Features.Edited && !editor.Fog.Edited && !levelDataEdited && !overlayEdited)
            return "Level editor: nothing to save";

        try
        {
            if (name == LevelEdits.ModName && MakeOwnMod(folder) is { } refused) return refused;

            var zones = buildingsEdited ? editor.LevelEdits.Save(levels, objects.Levels, editor.RecordName, host.Scene.Database, _files) : [];
            if (editor.Features.Edited) SaveFeatures(name, folder);
            if (editor.Fog.Edited) AtomicFile.WriteAllBytes(LandscapePath(folder, LevelEditorFog.FileName), editor.Fog.Snapshot());
            if (levelDataEdited) SaveTowns(levels, levelFile);
            int overlayTiles = overlayEdited ? editor.Roads.SaveOverlayTiles(folder) : 0;

            if (IsActive(name)) RememberSaved(levels, objects.Levels);

            var edits = editor.LevelEdits;
            Console.WriteLine($"level     saved {edits.Added.Count} placed, {edits.Cleared.Count} cleared and {edits.MovedEntries.Count} moved buildings in "
                + $"{zones.Count} zones"
                + $"{(editor.Features.Edited ? " and the map features" : "")}{(editor.Fog.Edited ? " and the fog" : "")}"
                + $"{(editor.Towns.Edited ? " and the towns" : "")}{(editor.Roads.Edited ? " and the roads" : "")}"
                + $"{(overlayTiles > 0 ? $" and {overlayTiles} overlay tile(s)" : "")} to {folder}");
            return $"Saved mod {name}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return $"Level editor: saving failed: {e.Message}";
        }
    }

    /// <summary>
    /// The towns and roads, over the mod's own.
    /// </summary>
    void SaveTowns(string levels, string path)
    {
        Directory.CreateDirectory(levels);
        _files.Write(path, editor.WriteLevelData(_files.Under(path)));
    }

    /// <summary>
    /// The map features, over the mod's own; those of an active mod are kept for the next world.
    /// </summary>
    void SaveFeatures(string name, string folder)
    {
        string path = LandscapePath(folder, LevelEditorFeatures.FileName);
        _files.Write(path, editor.Features.WholeOver(_files.BytesUnder(path)));
        if (IsActive(name)) _savedFeatures = editor.Features.Whole();
    }

    /// <summary>
    /// Writes a level file of the mod: what <paramref name="content"/> makes of the one it has (null: none).
    /// </summary>
    static void SaveLevelFile(string folder, string file, Func<FcsFile?, byte[]> content)
    {
        string directory = Path.Combine(folder, WorldLevelData.ModDirectory), path = Path.Combine(directory, file);
        Directory.CreateDirectory(directory);
        var earlier = File.Exists(path) ? LevelFile.ReadFile(path).Data : null;
        File.WriteAllBytes(path, content(earlier));
    }

    /// <summary>
    /// Writes the building layouts of the chosen mod at once, as the original's Layout window does; the refusal, null when they are written.
    /// </summary>
    internal string? SaveLayouts(Func<FcsFile?, byte[]> content)
    {
        string name = Name, folder = Folders[name];
        try
        {
            if (name == LevelEdits.ModName && MakeOwnMod(folder) is { } refused) return refused;

            SaveLevelFile(folder, WorldLevelData.InteriorsFileName, content);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FcsFormatException or InvalidDataException)
        {
            return $"Level editor: saving failed: {e.Message}";
        }
    }

    /// <summary>
    /// The path of a whole-map file of the mod, its folder made: the game reads one such file, the last mod's, not layers.
    /// </summary>
    static string LandscapePath(string folder, string file)
    {
        string directory = Path.Combine(folder, LandscapeFolder);
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, file);
    }

    /// <summary>
    /// Makes Meitou's own mod where it is not there yet: its marker and its game-data file, empty, so the launcher lists it and the game loads its
    /// folder once it is active. The refusal when a folder of that name is someone else's.
    /// </summary>
    static string? MakeOwnMod(string folder)
    {
        string marker = Path.Combine(folder, LevelEdits.MarkerFile);
        if (Directory.Exists(folder) && !File.Exists(marker))
            return $"Level editor: mods/{LevelEdits.ModName} exists and is not Meitou's; nothing saved";

        Directory.CreateDirectory(folder);
        if (!File.Exists(marker))
            File.WriteAllText(marker, "Made by Meitou's level editor (docs/game/level-editor.md).\n");

        string data = Path.Combine(folder, LevelEdits.ModName + ".mod");
        if (!File.Exists(data))
            FcsWriter.WriteFile(new FcsFile { Author = "Meitou", Description = "Made with Meitou's level editor" }, data);
        return null;
    }

    #endregion

    #region Another world

    /// <summary>
    /// The edits last saved into an active mod, in a game save's form: its zone files and its towns and roads (null: none saved). A new world of the
    /// same run starts with them, as it would after a restart, which reads them from the mod.
    /// </summary>
    (string Directory, SortedDictionary<ZoneCoordinate, byte[]> Zones, byte[]? LevelFile)? _saved;

    /// <summary>
    /// The whole map's features as they were when last saved into an active mod, null for none.
    /// </summary>
    byte[]? _savedFeatures;

    /// <summary>
    /// The zones whose used ids are counted already (<see cref="CountUsedIds"/>).
    /// </summary>
    readonly HashSet<ZoneCoordinate> _counted = [];

    /// <summary>
    /// The zone files of the edits last saved into an active mod.
    /// </summary>
    internal IReadOnlyDictionary<ZoneCoordinate, byte[]> SavedZones => _saved?.Zones ?? [];

    /// <summary>
    /// The towns and roads last saved into an active mod, null for none.
    /// </summary>
    internal byte[]? SavedLevelFile => _saved?.LevelFile;

    /// <summary>
    /// Whether the game reads the mod of this name: every one that can be saved into is active but, maybe, Meitou's own.
    /// </summary>
    bool IsActive(string name) => name != LevelEdits.ModName || _ownActive;

    /// <summary>
    /// Keeps what Save Mod just wrote into the active mod of <paramref name="directory"/> for the next world.
    /// </summary>
    void RememberSaved(string directory, WorldLevelData levels)
    {
        var zones = editor.LevelEdits.Snapshot(levels, editor.RecordName, host.Scene.Database, EditedLayouts.BaseName);
        bool towns = editor.Towns.Edited || editor.Roads.Edited;
        _saved = (directory, zones, towns ? editor.WriteLevelData(null) : null);
    }

    /// <summary>
    /// Another world came: what it does not get back of the saved edits is the mod's own from now on, so the next save keeps it.
    /// <paramref name="savesOwnTowns"/>: the towns and roads come from the loaded save.
    /// </summary>
    internal void WorldReplaced(bool savesOwnTowns)
    {
        _files.KeepOnly(_saved?.Directory, savesOwnTowns ? LevelEditorTowns.FileName : null);
        if (_savedFeatures is { } features) MapFeatureFile.Shared(host.Install).Rebase(features);
    }

    /// <summary>
    /// Counts the ids Meitou's own mod gave buildings of <paramref name="zone"/> in earlier sessions as used while it is not active: the level data
    /// does not know them, and a new building of the same id would take a saved one's place in the file.
    /// </summary>
    internal void CountUsedIds(WorldLevelData levels, ZoneCoordinate zone)
    {
        string path = Path.Combine(Folders[LevelEdits.ModName], WorldLevelData.ModDirectory, zone.FileName);
        if (_ownActive || !_counted.Add(zone) || !File.Exists(path)) return;

        levels.ApplyEdit(zone, new FcsFile { FileType = FcsFileType.V15, NextId = LevelFile.ReadFile(path).Data.NextId }, LevelEdits.ModName);
    }

    #endregion
}
