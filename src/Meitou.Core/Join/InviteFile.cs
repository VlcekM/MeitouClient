using Meitou.Content;

namespace Meitou.Join;

/// <summary>
/// The invite of the game that is hosting now: a one-line <c>meitou://join/...</c> link in Meitou's data folder, written by the game while it hosts and
/// read by the launcher's Copy Invite Link (docs/replication.md "## Steam"). Absent when no game hosts.
/// </summary>
public static class InviteFile
{
    /// <summary>
    /// The file's name in <see cref="DataFolder.Root"/>.
    /// </summary>
    public const string FileName = "current-invite.txt";

    /// <summary>
    /// The file's path.
    /// </summary>
    public static string Path => System.IO.Path.Combine(DataFolder.Root, FileName);

    /// <summary>
    /// Writes <paramref name="target"/>'s link; a file that cannot be written is skipped (the invite is a convenience).
    /// </summary>
    public static void Write(JoinTarget target)
    {
        try
        {
            AtomicFile.WriteAllText(Path, target.Link);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"invite    could not write {Path}: {e.Message}");
        }
    }

    /// <summary>
    /// Removes the file when it still holds <paramref name="written"/> (another game's invite stays).
    /// </summary>
    public static void Clear(JoinTarget written)
    {
        if (Read() != written) return;

        try
        {
            File.Delete(Path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// The invite in the file; null when there is none or it is not a valid link.
    /// </summary>
    public static JoinTarget? Read()
    {
        try
        {
            return File.Exists(Path) && JoinParser.TryParseLink(File.ReadAllText(Path).Trim(), out var target) ? target : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
