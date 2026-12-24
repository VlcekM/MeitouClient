using Meitou.Data.World;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// Removes the terrain caches' files nothing uses any more (<see cref="LoadCaches.Root"/>'s <c>terrain</c>: the normal layers, the colour tiles and
/// the world colour maps). Each is named by a hash of its source file's path, length and write time, so an updated game or mod file, another
/// install or a new encoding leaves the old set behind. A file's last use is its last write time: a hit sets it (<see cref="Touch"/>).
/// </summary>
public static class TerrainCacheUpkeep
{
    /// <summary>
    /// A temporary file older than this is a write that never finished (engine choice, as the foliage and impostor caches).
    /// </summary>
    static readonly TimeSpan AbandonedTemporary = TimeSpan.FromHours(1);
    /// <summary>
    /// A file unused for this long is deleted (engine choice, as the foliage cache's keys); it is made again if it is ever needed.
    /// </summary>
    static readonly TimeSpan Unused = TimeSpan.FromDays(30);

    /// <summary>
    /// The cache files' folders under the root, with the pattern of the names in each.
    /// </summary>
    static readonly (string Folder, string Pattern)[] Files = [("normals", "*.bc5"), ("colour", "*.bc3"), ("", "worldcolour_*.bin")];

    /// <summary>
    /// Marks a cache file used now; one that cannot be touched is left as it is.
    /// </summary>
    public static void Touch(string file)
    {
        try
        {
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// A <see cref="Maintain"/> pass on a worker; nothing with the load caches off.
    /// </summary>
    public static void MaintainInBackground()
    {
        if (!LoadCaches.Disabled) Task.Run(() => Maintain(LoadCaches.Folder("terrain"), DateTime.UtcNow));
    }

    /// <summary>
    /// Deletes the files under <paramref name="root"/> unused for 30 days at <paramref name="now"/> (UTC) and the abandoned temporary files; other
    /// files stay. Returns how many went. A file or folder that cannot be read or deleted is left for the next start.
    /// </summary>
    public static int Maintain(string root, DateTime now)
    {
        int deleted = 0;
        foreach (var (folder, pattern) in Files)
        {
            deleted += DeleteOlder(Path.Combine(root, folder), pattern, now - Unused);
            deleted += DeleteOlder(Path.Combine(root, folder), pattern + ".*.tmp", now - AbandonedTemporary);
        }

        return deleted;
    }

    /// <summary>
    /// Deletes the files of <paramref name="folder"/> named as <paramref name="pattern"/> and last written before <paramref name="before"/>.
    /// </summary>
    static int DeleteOlder(string folder, string pattern, DateTime before)
    {
        int deleted = 0;
        try
        {
            if (!Directory.Exists(folder)) return 0;
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles(pattern))
                if (file.LastWriteTimeUtc < before && TryDelete(file)) deleted++;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return deleted;
    }

    /// <summary>
    /// Deletes a file; false when it cannot go (another game reads it).
    /// </summary>
    static bool TryDelete(FileInfo file)
    {
        try
        {
            file.Delete();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
