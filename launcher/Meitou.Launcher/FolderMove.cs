namespace Meitou.Launcher;

/// <summary>
/// Moves files and folders between folders, possibly on other drives or file systems, merging into a folder already there and never following a
/// link (the benchmark's Proton prefix links to <c>/</c>): a link is made again with its target.
/// </summary>
public static class FolderMove
{
    /// <summary>
    /// Moves the file, folder or link <paramref name="from"/> to <paramref name="to"/>, copying across drives; a folder already there gets what it
    /// lacks, a file or link already there stays as it is (and so does the source).
    /// </summary>
    public static void Move(string from, string to)
    {
        bool taken = File.Exists(to) || Directory.Exists(to) || IsLink(to);
        if (IsLink(from) || File.Exists(from))
        {
            if (!taken) MoveItem(from, to);
            return;
        }

        if (!taken)
        {
            MoveFolder(from, to);
            return;
        }

        if (IsLink(to) || !Directory.Exists(to)) return;

        MergeFolder(from, to);
    }

    /// <summary>
    /// Deletes the file, link or folder <paramref name="entry"/> (a link itself, never what it points at).
    /// </summary>
    public static void Delete(string entry)
    {
        if (IsLink(entry) && IsFolder(entry)) Directory.Delete(entry);
        else if (IsLink(entry) || File.Exists(entry)) File.Delete(entry);
        else if (Directory.Exists(entry)) Directory.Delete(entry, recursive: true);
    }

    /// <summary>
    /// The bytes of the file or folder <paramref name="entry"/>, links not followed.
    /// </summary>
    public static long Bytes(string entry)
    {
        if (IsLink(entry)) return 0;
        if (File.Exists(entry)) return new FileInfo(entry).Length;

        return Directory.EnumerateFileSystemEntries(entry).Sum(Bytes);
    }

    /// <summary>
    /// <paramref name="entry"/>'s name in the folder <paramref name="to"/>.
    /// </summary>
    public static string Target(string entry, string to) => Path.Combine(to, Path.GetFileName(entry));

    /// <summary>
    /// Moves each entry of the folder <paramref name="from"/> into the existing folder <paramref name="to"/>; <paramref name="from"/> goes when
    /// emptied.
    /// </summary>
    static void MergeFolder(string from, string to)
    {
        foreach (string child in Directory.EnumerateFileSystemEntries(from).ToList()) Move(child, Target(child, to));
        if (!Directory.EnumerateFileSystemEntries(from).Any()) Directory.Delete(from);
    }

    /// <summary>
    /// Moves the file or link <paramref name="from"/> to <paramref name="to"/> (not there yet).
    /// </summary>
    static void MoveItem(string from, string to)
    {
        if (!IsLink(from))
        {
            File.Move(from, to);
            return;
        }

        CopyLink(from, to);
        Delete(from);
    }

    /// <summary>
    /// Moves the folder <paramref name="from"/> to <paramref name="to"/> (not there yet): renamed on one file system, copied and deleted across
    /// them (a cross-device rename fails with an <see cref="IOException"/>).
    /// </summary>
    static void MoveFolder(string from, string to)
    {
        try
        {
            Directory.Move(from, to);
        }
        catch (IOException) when (Directory.Exists(from) && !Directory.Exists(to))
        {
            CopyTree(from, to);
            Directory.Delete(from, recursive: true);
        }
    }

    /// <summary>
    /// Copies the folder <paramref name="from"/> and everything below it to <paramref name="to"/>, links made again rather than followed.
    /// </summary>
    static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string entry in Directory.EnumerateFileSystemEntries(from))
        {
            string target = Target(entry, to);
            if (IsLink(entry)) CopyLink(entry, target);
            else if (File.Exists(entry)) File.Copy(entry, target);
            else CopyTree(entry, target);
        }
    }

    /// <summary>
    /// Makes <paramref name="to"/> a link with the target of the link <paramref name="from"/>.
    /// </summary>
    static void CopyLink(string from, string to)
    {
        string target = new FileInfo(from).LinkTarget!;
        if (IsFolder(from)) Directory.CreateSymbolicLink(to, target);
        else File.CreateSymbolicLink(to, target);
    }

    /// <summary>
    /// Whether <paramref name="path"/> is a symbolic link or junction.
    /// </summary>
    static bool IsLink(string path) => new FileInfo(path).LinkTarget is not null;

    /// <summary>
    /// Whether the entry <paramref name="path"/> is a folder or a link made as one.
    /// </summary>
    static bool IsFolder(string path) => (File.GetAttributes(path) & FileAttributes.Directory) != 0;
}
