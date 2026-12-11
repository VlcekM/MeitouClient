namespace Meitou.Data.Parity;

/// <summary>
/// What kind of data file an entry of the manifest is.
/// </summary>
public enum ModParityKind : byte
{
    /// <summary>
    /// A core file of the game's <c>data</c> folder (<see cref="LoadOrder.BaseFiles"/>): its digest tells the game's version.
    /// </summary>
    Core = 0,

    /// <summary>
    /// A mod of <c>mods.cfg</c>.
    /// </summary>
    Mod = 1,
}

/// <summary>
/// One file of a mod that the manifest names: its path in the mod's folder (forward slashes) and the SHA-256 of its bytes.
/// </summary>
/// <param name="Path">The path relative to the mod's folder.</param>
/// <param name="Digest">The SHA-256 of the file's bytes, lower-case hex.</param>
public readonly record struct ModFileDigest(string Path, string Digest);

/// <summary>
/// A set of files of a mod that the manifest does not list one by one: how many, and one SHA-256 over their paths and digests.
/// </summary>
/// <param name="Count">How many files.</param>
/// <param name="Digest">The SHA-256 over the sorted paths and file digests, lower-case hex.</param>
public readonly record struct ModFileGroup(int Count, string Digest)
{
    /// <summary>
    /// No files.
    /// </summary>
    public static readonly ModFileGroup None = new(0, "");
}

/// <summary>
/// A data file of the server's load order as the manifest says it (docs/replication.md "Mod parity"): its name, where its Workshop item is, whether it
/// carries code, and the SHA-256 digests of everything of it that changes the simulation.
/// </summary>
/// <param name="Name">The file's name: <c>gamedata.base</c> for a core file, the mod's name (its <c>.mod</c> file's stem) for a mod.</param>
/// <param name="Kind">Core file or mod.</param>
/// <param name="WorkshopId">The Steam Workshop item the mod was published as; 0 for none (not part of <see cref="SameContent"/>).</param>
/// <param name="HasCode">Whether the mod's folder has a code manifest (<c>meitou.json</c>): it runs C# code.</param>
/// <param name="DataDigest">The SHA-256 of the data file (<c>.mod</c>, <c>.base</c>); empty when the file is missing.</param>
/// <param name="Level">The files of the mod's <c>leveldata</c> folder.</param>
/// <param name="Collision">The mod's <c>.xml</c> files outside <c>leveldata</c> (collision and boundary files).</param>
/// <param name="Scripts">The mod's Lua scripts, one by one.</param>
/// <param name="Code">The code mod's DLLs and native libraries beside its manifest, and the manifest, one by one.</param>
public sealed record ModParityEntry(
    string Name, ModParityKind Kind, ulong WorkshopId, bool HasCode, string DataDigest, ModFileGroup Level, ModFileGroup Collision,
    IReadOnlyList<ModFileDigest> Scripts, IReadOnlyList<ModFileDigest> Code)
{
    /// <summary>
    /// Whether <paramref name="other"/> is the same mod with the same bytes (the Workshop id left out: a copy in <c>mods</c> equals the Workshop's).
    /// </summary>
    public bool SameContent(ModParityEntry other) =>
        Name == other.Name && Kind == other.Kind && HasCode == other.HasCode && DataDigest == other.DataDigest
        && Level == other.Level && Collision == other.Collision
        && Scripts.SequenceEqual(other.Scripts) && Code.SequenceEqual(other.Code);

    /// <summary>
    /// The parts of this mod that differ from <paramref name="other"/>, named for the player: <c>mod file</c>, <c>level data</c>, <c>collision files</c>,
    /// <c>script &lt;path&gt;</c>, <c>code &lt;path&gt;</c>; empty when <see cref="SameContent"/>.
    /// </summary>
    public IReadOnlyList<string> PartsDifferingFrom(ModParityEntry other)
    {
        var parts = new List<string>();
        if (DataDigest != other.DataDigest) parts.Add("mod file");
        if (Level != other.Level) parts.Add("level data");
        if (Collision != other.Collision) parts.Add("collision files");
        parts.AddRange(FilesDiffering(Scripts, other.Scripts).Select(path => "script " + path));
        parts.AddRange(FilesDiffering(Code, other.Code).Select(path => "code " + path));
        if (parts.Count == 0 && HasCode != other.HasCode) parts.Add("code manifest");
        return parts;
    }

    /// <summary>
    /// The paths in one list that the other lacks or holds with another digest, in path order.
    /// </summary>
    static IEnumerable<string> FilesDiffering(IReadOnlyList<ModFileDigest> mine, IReadOnlyList<ModFileDigest> theirs)
    {
        var mineByPath = mine.ToDictionary(f => f.Path, f => f.Digest, StringComparer.Ordinal);
        var theirsByPath = theirs.ToDictionary(f => f.Path, f => f.Digest, StringComparer.Ordinal);
        return mineByPath.Keys.Union(theirsByPath.Keys, StringComparer.Ordinal)
            .Where(path => mineByPath.GetValueOrDefault(path) != theirsByPath.GetValueOrDefault(path))
            .Order(StringComparer.Ordinal);
    }
}
