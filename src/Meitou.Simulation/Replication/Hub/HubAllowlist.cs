namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// The server's allowlist (docs/replication.md "Identity"): while its file exists, only the identities it lists join. One identity a line
/// (<c>key_…</c>, <c>steam_…</c>); text after a <c>#</c> and blank lines are ignored. The file is read again whenever it changed, so the host can edit
/// it while the server runs.
/// </summary>
sealed class HubAllowlist(string? file)
{
    /// <summary>
    /// The identities the file listed when last read.
    /// </summary>
    HashSet<string> _listed = [];

    /// <summary>
    /// When the file was written as last read; null while it was not read (or did not exist).
    /// </summary>
    DateTime? _readAt;

    /// <summary>
    /// Whether <paramref name="identity"/> may join: always without the file, else when the file lists it. A file that cannot be read lets nobody in.
    /// </summary>
    public bool Admits(string identity)
    {
        if (file is null || !File.Exists(file)) return true;

        try
        {
            Refresh(file);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        return _listed.Contains(identity);
    }

    /// <summary>
    /// Lists <paramref name="identity"/> in the file (made when missing) with <paramref name="name"/> as its comment, unless it is listed; false
    /// when the hub keeps no file or it cannot be written.
    /// </summary>
    public bool Add(string identity, string name)
    {
        if (file is null) return false;

        try
        {
            if (File.Exists(file)) Refresh(file);
            if (File.Exists(file) && _listed.Contains(identity)) return true;

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);

            // a hand-edited file may end without a line break: the entry would land in the last line's comment
            string lead = File.Exists(file) && File.ReadAllText(file) is { Length: > 0 } text && text[^1] != '\n' ? Environment.NewLine : "";
            File.AppendAllLines(file, [$"{lead}{identity}  # {Comment(name)}"]);
            Console.WriteLine($"hub       {name} ({Protocol.JoinProof.Short(identity)}) was added to the allowlist {file}");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"hub       the allowlist {file} cannot be written: {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// Whether the server keeps an allowlist now: without its file everyone may join.
    /// </summary>
    public bool Exists => file is not null && File.Exists(file);

    /// <summary>
    /// The identities the file lists, in its order, each with its comment ("" for none); empty without the file, null when it cannot be read.
    /// </summary>
    public IReadOnlyList<(string Identity, string Name)>? Entries()
    {
        if (!Exists) return [];

        try
        {
            return [.. File.ReadAllLines(file!).Select(line => (Entry(line), Name(line))).Where(e => e.Item1.Length > 0)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"hub       the allowlist {file} cannot be read: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// Takes <paramref name="identity"/> off the file, keeping its other lines; the file stays when that was the last one, so nobody joins. False
    /// when it cannot be written.
    /// </summary>
    public bool Remove(string identity)
    {
        if (!Exists) return false;

        try
        {
            string[] kept = [.. File.ReadAllLines(file!).Where(line => Entry(line) != identity)];
            string draft = file + ".tmp";
            File.WriteAllLines(draft, kept);
            File.Move(draft, file!, overwrite: true);
            _readAt = null;
            Console.WriteLine($"hub       {Protocol.JoinProof.Short(identity)} was taken off the allowlist {file}");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"hub       the allowlist {file} cannot be written: {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// <paramref name="name"/> as a comment: on one line.
    /// </summary>
    static string Comment(string name) => string.Concat(name.Select(c => char.IsControl(c) ? ' ' : c));

    /// <summary>
    /// Reads <paramref name="path"/> again when it was written since it was last read.
    /// </summary>
    void Refresh(string path)
    {
        var writtenAt = File.GetLastWriteTimeUtc(path);
        if (_readAt == writtenAt) return;

        _listed = [.. File.ReadAllLines(path).Select(Entry).Where(e => e.Length > 0)];
        _readAt = writtenAt;
    }

    /// <summary>
    /// The identity a line lists (empty: none).
    /// </summary>
    static string Entry(string line)
    {
        int comment = line.IndexOf('#');
        return (comment >= 0 ? line[..comment] : line).Trim();
    }

    /// <summary>
    /// The comment of a line, which names the player (empty: none).
    /// </summary>
    static string Name(string line)
    {
        int comment = line.IndexOf('#');
        return comment >= 0 ? line[(comment + 1)..].Trim() : "";
    }
}
