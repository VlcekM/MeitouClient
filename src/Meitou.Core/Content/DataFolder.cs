namespace Meitou.Content;

/// <summary>
/// Meitou's own data folder (docs/launcher.md "Data folder"): its saves, photo presets, camera shots and every derived-data cache. By default
/// <c>%LocalAppData%/Meitou</c> (<c>~/.local/share/Meitou</c>, <c>~/Library/Application Support/Meitou</c>); <c>MEITOU_DATA_DIR</c> moves it, which
/// the launcher sets to its install folder when the player chose one. The game's settings file is in its working directory, which the launcher
/// starts it in.
/// </summary>
public static class DataFolder
{
    /// <summary>
    /// The variable naming the data folder; ignored unless it is a fully qualified path (a Linux path seen by the Windows build under Proton is not).
    /// </summary>
    public const string EnvironmentVariable = "MEITOU_DATA_DIR";

    /// <summary>
    /// The folder <see cref="Use"/> chose or the variable named, once read; null before.
    /// </summary>
    static string? s_root;

    /// <summary>
    /// The data folder when nothing moves it (the per-user folder made when missing: a fresh Linux account may have no <c>~/.local/share</c>, and
    /// the lookup is empty then).
    /// </summary>
    public static string Default { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "Meitou");

    /// <summary>
    /// The data folder: the one <see cref="Use"/> chose, else <see cref="EnvironmentVariable"/>'s, else <see cref="Default"/>.
    /// </summary>
    public static string Root => s_root ??= FromEnvironment() ?? Default;

    /// <summary>
    /// <paramref name="parts"/> under <see cref="Root"/>.
    /// </summary>
    public static string Folder(params string[] parts) => Path.Combine([Root, .. parts]);

    /// <summary>
    /// Makes <paramref name="folder"/> the data folder of this process and of the processes it starts (the variable is set for them).
    /// </summary>
    public static void Use(string folder)
    {
        s_root = Path.GetFullPath(folder);
        Environment.SetEnvironmentVariable(EnvironmentVariable, s_root);
    }

    /// <summary>
    /// <see cref="EnvironmentVariable"/>'s folder, or null when it is unset or not a fully qualified path.
    /// </summary>
    static string? FromEnvironment()
    {
        var value = Environment.GetEnvironmentVariable(EnvironmentVariable)?.Trim();
        return string.IsNullOrEmpty(value) || !Path.IsPathFullyQualified(value) ? null : Path.GetFullPath(value);
    }
}
