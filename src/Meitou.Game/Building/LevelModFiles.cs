using Meitou.Content;
using Meitou.Data.Fcs;
using Meitou.Data.World;

namespace Meitou.Game.Building;

/// <summary>
/// The level files Save Mod wrote since the game started, each with what the mod had there before (docs/game/level-editor.md "SAVE MOD"). The next save
/// puts the session's edits over that and not over its own earlier file, which would keep an edit that was saved and then taken back: a building placed
/// and cleared again, a reverted move, a deleted new town.
/// </summary>
sealed class LevelModFiles
{
    /// <summary>
    /// By path, what the mod had before the first save (null: no such file) and what the last save wrote.
    /// </summary>
    readonly Dictionary<string, (byte[]? Before, byte[] Written)> _files = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// What the next save of <paramref name="path"/> goes over: the file as the mod had it before this session's saves, or as it is now when someone
    /// else wrote it since; null when there was none.
    /// </summary>
    internal FcsFile? Under(string path) => BytesUnder(path) is { } bytes ? LevelFile.Read(bytes).Data : null;

    /// <summary>
    /// The bytes of <see cref="Under"/>, for a file of any form.
    /// </summary>
    internal byte[]? BytesUnder(string path)
    {
        byte[]? now = File.Exists(path) ? File.ReadAllBytes(path) : null;
        bool ours = now is not null && _files.TryGetValue(path, out var known) && now.AsSpan().SequenceEqual(known.Written);
        return ours ? _files[path].Before : now;
    }

    /// <summary>
    /// Writes a file of a mod, whole or not at all.
    /// </summary>
    internal void Write(string path, byte[] bytes)
    {
        byte[]? before = BytesUnder(path);
        AtomicFile.WriteAllBytes(path, bytes);
        _files[path] = (before, bytes);
    }

    /// <summary>
    /// Whether <paramref name="path"/> was written.
    /// </summary>
    internal bool Wrote(string path) => _files.ContainsKey(path);

    /// <summary>
    /// The zones whose files were written into <paramref name="directory"/>: a save writes them again also when the last edit there was taken back.
    /// </summary>
    internal IEnumerable<ZoneCoordinate> ZonesIn(string directory)
    {
        foreach (string path in _files.Keys)
        {
            if (IsIn(path, directory) && ZoneCoordinate.TryParseFileName(path, out var zone)) yield return zone;
        }
    }

    /// <summary>
    /// Whether <paramref name="path"/> was made of <paramref name="directory"/> and a file name.
    /// </summary>
    static bool IsIn(string path, string directory) => Path.Combine(directory, Path.GetFileName(path)) == path;

    /// <summary>
    /// Another world came: only the edits written into <paramref name="directory"/> come back in it (null: none), but for its file
    /// <paramref name="except"/>. What the other files hold is the mod's own from now on.
    /// </summary>
    internal void KeepOnly(string? directory, string? except)
    {
        foreach (string path in _files.Keys.ToList())
        {
            bool kept = directory is not null && IsIn(path, directory) && Path.GetFileName(path) != except;
            if (!kept) _files.Remove(path);
        }
    }
}
