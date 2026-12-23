using System.Reflection;

namespace Meitou.Game.Host;

/// <summary>
/// The build's Git tag and commit, written at build time: the tag into the assembly's metadata, the commit into the metadata when the build was
/// given one (a release) and otherwise into a file beside the assembly, so that a new commit recompiles nothing (Meitou.Game.csproj).
/// </summary>
static class BuildVersion
{
    /// <summary>
    /// The assembly's metadata, by key.
    /// </summary>
    static readonly Dictionary<string, string?> Metadata = typeof(BuildVersion).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().ToDictionary(a => a.Key, a => a.Value);

    /// <summary>
    /// The build's Git tag; "untagged" for a build without one.
    /// </summary>
    public static string Tag => Metadata.GetValueOrDefault("GitTag") ?? "untagged";

    /// <summary>
    /// The build's Git commit; "unknown commit" without one.
    /// </summary>
    public static string Commit { get; } = Metadata.GetValueOrDefault("GitCommit") ?? ReadRevisionFile() ?? "unknown commit";

    /// <summary>
    /// The commit in the revision file beside the assembly; null without the file.
    /// </summary>
    static string? ReadRevisionFile()
    {
        string name = typeof(BuildVersion).Assembly.GetName().Name + ".revision";
        string path = Path.Combine(AppContext.BaseDirectory, name);
        if (!File.Exists(path)) return null;

        string commit = File.ReadAllText(path).Trim();
        return commit.Length == 0 ? null : commit;
    }
}