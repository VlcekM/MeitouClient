using System.Text.Json;
using System.Text.RegularExpressions;
using Meitou.Content;

namespace Meitou.Launcher;

/// <summary>
/// The launcher's settings and mod presets, in <c>launcher.json</c> in <see cref="HomeDirectory"/>.
/// </summary>
public sealed partial class LauncherConfig
{
    #region Folders

    /// <summary>
    /// The launcher's own folder and the default data and install folder (<see cref="DataFolder.Default"/>): <c>%LocalAppData%/Meitou</c> on
    /// Windows, <c>~/.local/share/Meitou</c> on Linux, <c>~/Library/Application Support/Meitou</c> on macOS. Always holds <c>launcher.json</c> (which
    /// names the install folder) and the launcher's <c>native/</c> and <c>vulkan/</c> libraries.
    /// </summary>
    public static string HomeDirectory { get; } = DataFolder.Default;

    /// <summary>
    /// The launcher's settings file, <c>launcher.json</c> in <see cref="HomeDirectory"/>.
    /// </summary>
    static string FilePath => Path.Combine(HomeDirectory, "launcher.json");

    /// <summary>
    /// Where <c>versions/</c> and <c>downloads/</c> go: <see cref="InstallFolder"/>, else <see cref="HomeDirectory"/>.
    /// </summary>
    public static string InstallDirectory { get; private set; } = HomeDirectory;

    /// <summary>
    /// Meitou's data folder (docs/launcher.md "Data folder"): the game's working directory, so its <c>meitou.user.json</c> is shared by every
    /// version, and <see cref="DataFolder"/> for the game (its saves and caches) and the launcher's own news, release and benchmark files. The
    /// install folder once <see cref="DataInInstallFolder"/>, else <see cref="HomeDirectory"/>.
    /// </summary>
    public static string DataDirectory { get; private set; } = HomeDirectory;

    /// <summary>
    /// The install folder the user chose; null for the home folder.
    /// </summary>
    string? _installFolder;

    /// <summary>
    /// The stored <see cref="DataInInstallFolder"/>.
    /// </summary>
    bool _dataInInstallFolder;

    /// <summary>
    /// The folder the user chose for the installed versions and Meitou's data; null (or blank) for the home folder. Setting it moves
    /// <see cref="InstallDirectory"/>.
    /// </summary>
    public string? InstallFolder
    {
        get => _installFolder;
        set
        {
            _installFolder = string.IsNullOrWhiteSpace(value) ? null : value;
            InstallDirectory = _installFolder ?? HomeDirectory;
            UseDataDirectory();
        }
    }

    /// <summary>
    /// Meitou's data lives in the install folder: set once it was moved there. A launcher.json from before keeps it in the home folder until the
    /// player answers the question at start (<see cref="DataMove"/>).
    /// </summary>
    public bool DataInInstallFolder
    {
        get => _dataInInstallFolder;
        set
        {
            _dataInInstallFolder = value;
            UseDataDirectory();
        }
    }

    /// <summary>
    /// Whether the data waits in the home folder for the question at start: the install folder is another one and the data was not moved there.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool DataLeftAtHome => _installFolder is not null && !_dataInInstallFolder;

    /// <summary>
    /// Sets <see cref="DataDirectory"/> from the install folder and <see cref="DataInInstallFolder"/>, and gives it to the games the launcher starts.
    /// </summary>
    void UseDataDirectory()
    {
        DataDirectory = _dataInInstallFolder ? InstallDirectory : HomeDirectory;
        DataFolder.Use(DataDirectory);
    }

    /// <summary>
    /// <paramref name="path"/> as the stored install folder: null when it is the home folder.
    /// </summary>
    public static string? StoredInstallFolder(string path) => Path.GetFullPath(path) == Path.GetFullPath(HomeDirectory) ? null : path;

    #endregion

    #region Settings

    /// <summary>
    /// The user confirmed the install and Kenshi folders in the first-start dialog.
    /// </summary>
    public bool FoldersConfirmed { get; set; }

    /// <summary>
    /// The graphics preset was chosen for the hardware once (the first version installed whose game can detect it), or did not need to be (the game's
    /// settings were already saved); the Graphics page's Detect button runs it again.
    /// </summary>
    public bool PresetDetected { get; set; }

    /// <summary>
    /// The Kenshi folder the user chose; null to search for one.
    /// </summary>
    public string? KenshiPath { get; set; }

    /// <summary>
    /// Nightly builds are offered among the versions.
    /// </summary>
    public bool IncludePrereleases { get; set; }

    /// <summary>
    /// The Versions page's chosen tab: all releases, the nightlies or the full releases; an unknown stored value is All.
    /// </summary>
    public ReleaseTab VersionsTab
    {
        get => _versionsTab;
        set => _versionsTab = Enum.IsDefined(value) ? value : ReleaseTab.All;
    }

    /// <summary>
    /// The stored <see cref="VersionsTab"/>.
    /// </summary>
    ReleaseTab _versionsTab;

    /// <summary>
    /// Read, never written: the renderer choice of launchers up to 1.32. The Mac decides now (<see cref="MacSupport.Renderer"/>), and
    /// <see cref="DropRendererChoice"/> clears it.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Renderer { get; set; }

    /// <summary>
    /// macOS Metal: the soft GPU allocation budget in MB (5120 safe, 6144 balanced, 8120 high), or 0 for automatic: the game sizes it to the Mac's
    /// memory (<c>MetalMemoryBudget</c> in the game). It is a VramGuard ceiling, not a hard reservation; Vulkan ignores it.
    /// </summary>
    public int MetalMemoryBudget
    {
        get => _metalMemoryBudget;
        set
        {
            if (value is not (0 or 5120 or 6144 or 8120))
            {
                _metalMemoryBudget = 0;
                return;
            }
            _metalMemoryBudget = value == 8120 && OperatingSystem.IsMacOS() && !MacSupport.CanUseHighBudget ? 5120 : value;
        }
    }

    /// <summary>
    /// The stored <see cref="MetalMemoryBudget"/>.
    /// </summary>
    int _metalMemoryBudget;

    /// <summary>
    /// The version Play starts; null for the newest installed.
    /// </summary>
    public string? SelectedVersion { get; set; }

    /// <summary>
    /// A game release the user chose not to be offered as an update; a newer one is offered again.
    /// </summary>
    public string? SkippedVersion { get; set; }

    /// <summary>
    /// Extra command-line arguments for the game (split as a shell would).
    /// </summary>
    public string LaunchArguments { get; set; } = "";

    /// <summary>
    /// Last local Continue launch, which supersedes older joins even before the next save.
    /// </summary>
    public DateTime LastContinueUtc { get; set; }

    /// <summary>
    /// Windows and Linux: start the game with Kenshi's Steam App ID (steam_appid.txt and SteamAppId), so Steam sees it as Kenshi.
    /// </summary>
    public bool LaunchAsSteamKenshi { get; set; } = true;

    /// <summary>
    /// The locale code of the launcher and the game (also written to the Kenshi folder's settings.cfg <c>language</c>); the settings.cfg wins when it
    /// has one.
    /// </summary>
    public string Language { get; set; } = "en_GB";

    /// <summary>
    /// Whether the Mods page hides disabled rows.
    /// </summary>
    public bool HideDisabledMods { get; set; }

    /// <summary>
    /// Mods the launcher has not seen before (newly subscribed or copied in) start disabled on the Mods page instead of enabled
    /// (<see cref="Meitou.Content.ModList.LauncherOrder(Meitou.Content.GameInstall, IReadOnlyList{Meitou.Content.ModInfo}, bool)"/>); off by default, as the original launcher enables them.
    /// </summary>
    public bool LeaveNewModsDisabled { get; set; }

    /// <summary>
    /// Launcher interface size as a percentage of the system scale.
    /// </summary>
    public int LauncherScale { get; set; } = 100;

    /// <summary>
    /// An installed launcher applies its own update at startup and restarts into it.
    /// </summary>
    public bool AutoUpdateLauncher { get; set; } = true;

    /// <summary>
    /// The window's width at the last close, when it was not maximised (its size before that); null before the first close.
    /// </summary>
    public double? WindowWidth { get; set; }

    /// <summary>
    /// The window's height at the last close, as <see cref="WindowWidth"/>.
    /// </summary>
    public double? WindowHeight { get; set; }

    /// <summary>
    /// Whether the window was maximised or full screen at the last close (Normal otherwise).
    /// </summary>
    public Avalonia.Controls.WindowState WindowState { get; set; }

    /// <summary>
    /// Whether the Mods page shows the selected mod's details in its side pane.
    /// </summary>
    public bool ModDetailsShown { get; set; } = true;

    /// <summary>
    /// Mods page layout: <c>list</c> (vertical list) or <c>kanban</c> (category columns).
    /// </summary>
    public string ModsViewMode
    {
        get => _modsViewMode;
        set => _modsViewMode = value is "list" or "kanban" ? value : "list";
    }

    /// <summary>
    /// The stored <see cref="ModsViewMode"/>.
    /// </summary>
    string _modsViewMode = "list";

    /// <summary>
    /// Whether the conflict checker hides overrides where the later mod explicitly depends on or references the earlier mod.
    /// </summary>
    public bool HideExpectedPatchConflicts { get; set; } = true;

    /// <summary>
    /// User-defined mod categories in left-to-right Kanban load order.
    /// </summary>
    public List<ModCategory> ModCategories { get; set; } = [];

    /// <summary>
    /// Category assignment per mod name (mod name -> <see cref="ModCategory.Id"/>).
    /// </summary>
    public Dictionary<string, string> ModCategoryMap { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The saved mod presets.
    /// </summary>
    public List<ModPreset> Presets { get; set; } = [];

    /// <summary>
    /// The Workshop items whose folders are on disk though they are no longer subscribed: those the last sync found (macOS) and those removed on the
    /// Mods page. The page leaves them out until Steam deletes the folders, which it does not while a process runs as Kenshi, and then forgets them
    /// (docs/launcher.md "Workshop sync", "Removing mods").
    /// </summary>
    public List<ulong> WorkshopUnsubscribed { get; set; } = [];

    /// <summary>
    /// The RE_Kenshi mods (by name) whose endorsed ports the Mods page has offered once (<see cref="Meitou.Content.CoveredMods.Endorsed"/>).
    /// </summary>
    public List<string> OfferedPorts { get; set; } = [];

    /// <summary>
    /// The Benchmark page's install id, handle and machine record.
    /// </summary>
    public Benchmarks.BenchmarkSettings Benchmark { get; set; } = new();

    /// <summary>
    /// Reads <c>launcher.json</c>, defaults when it is missing or cannot be read, and uses its data folder.
    /// </summary>
    public static LauncherConfig Load()
    {
        var config = Read() ?? new();
        config.DropRendererChoice();
        config.UseDataDirectory();
        return config;
    }

    /// <summary>
    /// Clears a stored <see cref="Renderer"/>. On macOS it overrode any <c>--renderer</c> in <see cref="LaunchArguments"/>, so one left there did
    /// nothing until now: it goes too, or it would suddenly hold the player on Vulkan. One typed from now on counts.
    /// </summary>
    void DropRendererChoice()
    {
        if (Renderer is null) return;

        Renderer = null;
        if (OperatingSystem.IsMacOS()) LaunchArguments = RendererArgument().Replace(LaunchArguments, "").Trim();
    }

    /// <summary>
    /// A <c>--renderer</c> with its value, and the space before it.
    /// </summary>
    [GeneratedRegex(@"(^|\s+)--renderer\s+\S+")]
    private static partial Regex RendererArgument();

    /// <summary>
    /// <c>launcher.json</c>'s settings; null when it is missing or cannot be read.
    /// </summary>
    static LauncherConfig? Read()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize(File.ReadAllText(FilePath), LauncherJson.Default.LauncherConfig);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        return null;
    }

    /// <summary>
    /// Writes <c>launcher.json</c> (the home folder made when missing).
    /// </summary>
    public void Save()
    {
        Directory.CreateDirectory(HomeDirectory);
        AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(this, LauncherJson.Default.LauncherConfig));
    }

    #endregion
}

/// <summary>
/// A mod category with a user-visible name and color code, ordered left-to-right in Kanban view.
/// </summary>
public sealed class ModCategory
{
    /// <summary>
    /// Stable short identifier referenced by <see cref="LauncherConfig.ModCategoryMap"/>.
    /// </summary>
    public string Id { get; set; } = "";

    /// <summary>
    /// Category display name.
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// Hex color code (e.g. <c>#c48a47</c>).
    /// </summary>
    public string Color { get; set; } = "#c4a062";
}

/// <summary>
/// A named mod list: mod names in load order, each enabled or not.
/// </summary>
public sealed class ModPreset
{
    /// <summary>
    /// The preset's name.
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// The mods in load order.
    /// </summary>
    public List<PresetMod> Mods { get; set; } = [];
    public override string ToString() => Name;
}

/// <summary>
/// A mod of a preset: its name and whether it is enabled.
/// </summary>
public sealed class PresetMod
{
    /// <summary>
    /// The mod's name (its folder).
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// The mod is enabled.
    /// </summary>
    public bool Enabled { get; set; }
}

/// <summary>
/// Source-generated JSON for the launcher's files, so it works trimmed.
/// </summary>
[System.Text.Json.Serialization.JsonSourceGenerationOptions(WriteIndented = true)]
[System.Text.Json.Serialization.JsonSerializable(typeof(LauncherConfig))]
[System.Text.Json.Serialization.JsonSerializable(typeof(ReleaseCache.Cache))]
sealed partial class LauncherJson : System.Text.Json.Serialization.JsonSerializerContext;
