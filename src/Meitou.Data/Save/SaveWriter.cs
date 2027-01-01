namespace Meitou.Data.Save;

/// <summary>
/// Writes a <see cref="SaveGame"/> into a save folder the way the game does (docs/formats/save.md "The save file system").
/// </summary>
public sealed class SaveWriter(SaveGame game)
{
    /// <summary>
    /// The save it writes.
    /// </summary>
    readonly SaveGame _game = game;

    /// <summary>
    /// Writes the save into <paramref name="folder"/> the way the game does (docs/formats/save.md "The save file system"): first into a working
    /// folder <c>_current&lt;N&gt;</c> beside it (the first N whose folder does not exist), then the finished folder replaces the old one in two
    /// renames, so a crash leaves either the old save or the new one, never half of one. The old folder's contents are replaced as a whole: files the
    /// new save no longer has are gone. <paramref name="beforeInstall"/> runs between the two renames (a test uses it to fail there); the old save is
    /// then moved back. Working folders of writes that never finished go first (<see cref="RemoveAbandoned"/>).
    /// </summary>
    public void Write(string folder, Action? beforeInstall = null)
    {
        folder = Path.GetFullPath(folder);
        var (work, claim) = CreateWorkFolder(folder);
        string? old = null;
        try
        {
            using (claim)
            {
                WriteFiles(work);

                // The claim goes as soon as the files are whole: a folder that still holds one is never a finished save.
                File.Delete(Path.Combine(work, ClaimFile));
            }

            if (Directory.Exists(folder))
            {
                old = folder + ".old";
                if (Directory.Exists(old)) Directory.Delete(old, recursive: true);
                Directory.Move(folder, old);
            }
            beforeInstall?.Invoke();
            Directory.Move(work, folder);
        }
        catch
        {
            if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
            // The old save goes back if the new one could not be moved in.
            if (old is not null && !Directory.Exists(folder) && Directory.Exists(old)) Directory.Move(old, folder);
            throw;
        }
        DeleteOld(old);
    }

    /// <summary>
    /// The file that claims a working folder for one writer until its files are written (engine choice): it is made only if it does not exist yet,
    /// so two saves written at once into folders with one parent never share a working folder. The writer keeps it open meanwhile, so nobody takes a
    /// write that still runs for an abandoned one, whatever the clock says (<see cref="RemoveAbandoned"/>).
    /// </summary>
    const string ClaimFile = ".meitou-claim";

    /// <summary>
    /// A working folder claimed this long ago was left by a game that stopped in the middle of a write (engine choice: a write takes seconds, and
    /// the caches' abandoned temporary files go after the same hour).
    /// </summary>
    static readonly TimeSpan Abandoned = TimeSpan.FromHours(1);

    /// <summary>
    /// Makes the working folder <c>_current&lt;N&gt;</c> beside <paramref name="folder"/>: the first N whose folder does not exist and that this writer
    /// claims (<see cref="ClaimFile"/>), with the claim held open.
    /// </summary>
    static (string Work, FileStream Claim) CreateWorkFolder(string folder)
    {
        var parent = Path.GetDirectoryName(folder) ?? throw new ArgumentException("A save folder needs a parent folder.", nameof(folder));
        Directory.CreateDirectory(parent);
        RemoveAbandoned(parent);
        for (int n = 1; ; n++)
        {
            string work = Path.Combine(parent, "_current" + n);
            if (!Directory.Exists(work) && TryClaim(work) is { } claim) return (work, claim);
        }
    }

    /// <summary>
    /// Deletes the working folders in <paramref name="parent"/> left by writes that never finished: each is as large as a save, and the load window
    /// does not show it. Only one that still holds its <see cref="ClaimFile"/>, made over an hour ago and open in no game, goes; the claim goes last,
    /// so one that cannot go whole yet is found again by the next write.
    /// </summary>
    static void RemoveAbandoned(string parent)
    {
        foreach (string work in Directory.GetDirectories(parent, "_current*"))
        {
            string claim = Path.Combine(work, ClaimFile);
            try
            {
                if (!File.Exists(claim) || DateTime.UtcNow - File.GetLastWriteTimeUtc(claim) <= Abandoned) continue;

                using (new FileStream(claim, FileMode.Open, FileAccess.Read, FileShare.None))   // refused while its writer holds it
                {
                    foreach (string inner in Directory.GetDirectories(work)) Directory.Delete(inner, recursive: true);
                    foreach (string file in Directory.GetFiles(work))
                        if (Path.GetFileName(file) != ClaimFile) File.Delete(file);
                }

                Directory.Delete(work, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                /* the next write tries again */
            }
        }
    }

    /// <summary>
    /// Makes <paramref name="work"/> and its <see cref="ClaimFile"/>, held open; null when another writer made the claim first (or moved the folder
    /// away).
    /// </summary>
    static FileStream? TryClaim(string work)
    {
        Directory.CreateDirectory(work);
        try
        {
            return new FileStream(Path.Combine(work, ClaimFile), FileMode.CreateNew, FileAccess.Write, FileShare.Delete);
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Every file of the save into the working folder: the record files, the rejected files carried on as read, the portraits, the mod data, the
    /// level edits, the weapon blood, the terrain and map patches and the clans.
    /// </summary>
    void WriteFiles(string work)
    {
        Directory.CreateDirectory(Path.Combine(work, SaveFolder.PlatoonDirectory));
        Directory.CreateDirectory(Path.Combine(work, SaveFolder.ZoneDirectory));
        using var output = new SaveFileOutput();
        foreach (var (name, file) in _game.AllFiles())
            output.WriteFile(file, Path.Combine(work, name.Replace('/', Path.DirectorySeparatorChar)));
        foreach (var (name, bytes) in _game.CarriedRejects())
            File.WriteAllBytes(Path.Combine(work, name.Replace('/', Path.DirectorySeparatorChar)), bytes);
        if (_game.Portraits is not null) File.WriteAllBytes(Path.Combine(work, SaveFolder.PortraitName), _game.Portraits);
        WriteModData(work);
        WriteLevelEdits(work);
        if (_game.WeaponBlood is not null)
            File.WriteAllBytes(Path.Combine(work, SaveFolder.WeaponBloodName), _game.WeaponBlood);
        if (_game.LootRecovery is not null)
            File.WriteAllBytes(Path.Combine(work, SaveFolder.LootRecoveryName), _game.LootRecovery);
        if (_game.TerrainPatches is not null)
            File.WriteAllBytes(Path.Combine(work, SaveFolder.TerrainPatchesName), _game.TerrainPatches);
        if (_game.DeadEnds is not null)
            File.WriteAllBytes(Path.Combine(work, SaveFolder.DeadEndsName), _game.DeadEnds);
        if (_game.MapPatches is not null)
            File.WriteAllBytes(Path.Combine(work, SaveFolder.MapPatchesName), _game.MapPatches);
        if (_game.Screenshot is not null)
            File.WriteAllBytes(Path.Combine(work, SaveFolder.ScreenshotName), _game.Screenshot);
        WriteClans(work, output);
        WriteHouseListings(work);
    }

    /// <summary>
    /// The house market's sidecar (<see cref="SaveGame.HouseMarketName"/>, <see cref="HouseMarketFile"/>): written when it holds anything, removed
    /// otherwise.
    /// </summary>
    void WriteHouseListings(string work)
    {
        string path = Path.Combine(work, SaveGame.HouseMarketName);
        if (HouseMarketFile.IsEmpty(_game))
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }

        File.WriteAllBytes(path, HouseMarketFile.Write(_game));
    }

    /// <summary>
    /// The clans' folder (<see cref="SaveFolder.ClansDirectory"/>): their JSON, their PLATOON records and the platoon files, when the save has clans.
    /// </summary>
    void WriteClans(string work, SaveFileOutput output)
    {
        if (_game.Clans is not { } clans) return;

        Directory.CreateDirectory(Path.Combine(work, SaveFolder.ClansDirectory, SaveFolder.PlatoonDirectory));
        using (var stream = File.Create(Path.Combine(work, SaveFolder.ClansName))) clans.WriteJson(stream);

        output.WriteFile(clans.SquadsFile(), Path.Combine(work, SaveFolder.ClansSquadsName));
        foreach (var (name, file) in clans.PlatoonFiles())
            output.WriteFile(file, Path.Combine(work, name.Replace('/', Path.DirectorySeparatorChar)));
    }

    /// <summary>
    /// The code mods' sidecar files, the mod environment and the characters' lasting ids, when the save has any.
    /// </summary>
    void WriteModData(string work)
    {
        if (_game.ModData.Count == 0 && _game.ModEnvironment is null && _game.LastingIds is null) return;
        Directory.CreateDirectory(Path.Combine(work, SaveFolder.ModDataDirectory));
        foreach (var (id, bytes) in _game.ModData)
            File.WriteAllBytes(Path.Combine(work, SaveFolder.ModDataName(id).Replace('/', Path.DirectorySeparatorChar)), bytes);
        if (_game.ModEnvironment is not null)
            File.WriteAllBytes(Path.Combine(work, SaveFolder.ModEnvironmentName.Replace('/', Path.DirectorySeparatorChar)), _game.ModEnvironment);
        if (_game.LastingIds is not null)
            File.WriteAllBytes(Path.Combine(work, SaveFolder.LastingIdsName.Replace('/', Path.DirectorySeparatorChar)), _game.LastingIds);
    }

    /// <summary>
    /// The level editor's edits, one file per zone and its other files, when the save has any.
    /// </summary>
    void WriteLevelEdits(string work)
    {
        if (_game.LevelEdits.Count == 0 && _game.LevelEditorFiles.Count == 0) return;

        Directory.CreateDirectory(Path.Combine(work, SaveFolder.LevelEditsDirectory));
        foreach (var (zone, bytes) in _game.LevelEdits)
            File.WriteAllBytes(Path.Combine(work, SaveFolder.LevelEditsName(zone).Replace('/', Path.DirectorySeparatorChar)), bytes);
        foreach (var (file, bytes) in _game.LevelEditorFiles)
            File.WriteAllBytes(Path.Combine(work, SaveFolder.LevelEditorFileName(file).Replace('/', Path.DirectorySeparatorChar)), bytes);
    }

    /// <summary>
    /// Removes the replaced save's <c>.old</c> folder; one that cannot go yet is removed by the next write.
    /// </summary>
    static void DeleteOld(string? old)
    {
        if (old is null) return;
        try
        {
            Directory.Delete(old, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            /* a leftover .old folder is removed by the next write */
        }
    }
}
