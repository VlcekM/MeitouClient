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

        folders.TryAdd(LevelEdits.ModName, Path.Combine(host.Install.ModsDirectory, LevelEdits.ModName));
        return folders;
    }

    #endregion

    #region Saving

    /// <summary>
    /// Save Mod: writes the session's edits into the chosen mod; the message to show.
    /// </summary>
    internal string Save()
    {
        if (host.Replica is not null) return "MP town edits are saved automatically with the server save";
        if (host.Scene.Objects is not { } objects) return "Level editor: no level data loaded";

        editor.LevelEditsFollowWorld();
        bool levelDataEdited = editor.Towns.Edited || editor.Roads.Edited;
        bool overlayEdited = editor.Roads.OverlayEdited;
        if (editor.LevelEdits.IsEmpty && !editor.Features.Edited && !editor.Fog.Edited && !levelDataEdited && !overlayEdited)
            return "Level editor: nothing to save";

        string name = Name, folder = Folders[name];
        try
        {
            if (name == LevelEdits.ModName && MakeOwnMod(folder) is { } refused) return refused;

            var zones = SaveLevel(folder, objects.Levels);
            if (editor.Features.Edited) SaveLandscape(folder, LevelEditorFeatures.FileName, editor.Features.Whole());
            if (editor.Fog.Edited) SaveLandscape(folder, LevelEditorFog.FileName, editor.Fog.Snapshot());
            if (levelDataEdited) SaveLevelFile(folder, LevelEditorTowns.FileName, editor.WriteLevelData);
            int overlayTiles = overlayEdited ? editor.Roads.SaveOverlayTiles(folder) : 0;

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
    /// The edited zones' files, over the mod's own.
    /// </summary>
    IReadOnlyList<ZoneCoordinate> SaveLevel(string folder, WorldLevelData levels) =>
        editor.LevelEdits.IsEmpty ? [] : editor.LevelEdits.Save(Path.Combine(folder, WorldLevelData.ModDirectory), levels,
            id => host.Scene.Database?.Find(id)?.Name ?? id, host.Scene.Database);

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
    /// A whole-map file of the mod: the game reads one such file, the last mod's, not layers.
    /// </summary>
    static void SaveLandscape(string folder, string file, byte[] bytes)
    {
        string directory = Path.Combine(folder, LandscapeFolder);
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, file), bytes);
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
}
