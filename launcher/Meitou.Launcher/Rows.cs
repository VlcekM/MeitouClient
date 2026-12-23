using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Meitou.Content;
using Meitou.Localisation;

namespace Meitou.Launcher;

/// <summary>
/// A line of the Mods page.
/// </summary>
public sealed class ModRow(ModInfo mod, bool enabled, CodeModEntry? code = null) : INotifyPropertyChanged
{
    /// <summary>
    /// The installed endorsed port of this original mod, if one is present.
    /// </summary>
    EndorsedPort? _installedPort;

    /// <summary>
    /// How many of the blanked mods <see cref="BlankingNote"/> names; a patch out of place hits dozens.
    /// </summary>
    const int NamedBlanks = 3;

    /// <inheritdoc/>
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// The mod.
    /// </summary>
    public ModInfo Mod { get; } = mod;

    /// <summary>
    /// The mod as the code-mod rules see it (<see cref="CodeModDependencies.ReadEntry"/>), read with the list: its manifest, or why that cannot be
    /// read. Its <c>Enabled</c> is the state at reading; <see cref="Enabled"/> is current.
    /// </summary>
    public CodeModEntry Code { get; } = code ?? new CodeModEntry(mod.Name, null, enabled);

    /// <summary>
    /// The code manifest (docs/modding-dependencies.md); null for a data mod or one that cannot be read.
    /// </summary>
    public CodeModManifest? Manifest => Code.Manifest;

    /// <summary>
    /// What the game would refuse it for in the current list (<see cref="CodeModChecks.Check"/>), one line each; empty when nothing.
    /// </summary>
    public IReadOnlyList<string> DependencyProblems
    {
        get;
        set
        {
            if (field.SequenceEqual(value)) return;
            field = value;
            Changed(nameof(OtherNotes));
            Changed(nameof(HasOtherNotes));
        }
    } = [];

    /// <summary>
    /// The earlier mods whose file paths it empties where it sits in the list (<see cref="ModBlanking.Check"/>); empty when none, or disabled.
    /// </summary>
    public IReadOnlyList<BlankedFile> Blanks
    {
        get;
        set
        {
            if (field.SequenceEqual(value)) return;
            field = value;
            Changed(nameof(OtherNotes));
            Changed(nameof(HasOtherNotes));
        }
    } = [];

    /// <summary>
    /// The warning that this mod and its endorsed port are not both enabled (<see cref="PortPairs.Warning"/>); null when none.
    /// </summary>
    public string? PairWarning
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Changed(nameof(OtherNotes));
            Changed(nameof(HasOtherNotes));
            Changed(nameof(HasWarning));
        }
    }

    /// <summary>
    /// Whether <see cref="DependencyProblems"/> judged the mod's <c>gameVersion</c>: the version Play starts says its release. Otherwise the
    /// row says the game checks it at start.
    /// </summary>
    public bool GameVersionJudged
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Changed(nameof(OtherNotes));
        }
    }

    /// <summary>
    /// Whether the details pane shows the notes as a warning: the game would refuse the mod, or it and its port are not both enabled.
    /// </summary>
    public bool HasWarning => DependencyProblems.Count > 0 || PairWarning is not null;

    /// <summary>
    /// The mod's name.
    /// </summary>
    public string Name => Mod.Name;

    /// <summary>
    /// Where it comes from (Steam workshop or local) and its author.
    /// </summary>
    public string Detail => LauncherText.Translate(Mod.Source == ModSource.Workshop ? "Steam workshop" : "Local mod")
        + (Mod.Header is { Author.Length: > 0 } h ? $" · {h.Author}" : "");

    /// <summary>
    /// The mod's Steam workshop page; null for a local mod. A workshop item's folder is named by its published file id.
    /// </summary>
    public Uri? WorkshopPage => CoveredMods.WorkshopId(Mod) is { } id ? CoveredMods.WorkshopPage(id) : null;

    /// <summary>
    /// The entry that has the mod built into Meitou (<see cref="CoveredMods.BuiltInOf(ModInfo, string?)"/>), by name, code mod id (the id the
    /// game reads, found even when <c>meitou.json</c> does not parse) or workshop item; null when none does.
    /// </summary>
    public BuiltInMod? BuiltIn => CoveredMods.BuiltInOf(Mod, Code.Id);

    /// <summary>
    /// The installed endorsed port or the launcher's default offer.
    /// </summary>
    public EndorsedPort? Port => _installedPort ?? CoveredMods.PortOf(Mod);

    /// <summary>
    /// Whether the list already holds a port endorsed for this original mod.
    /// </summary>
    public bool PortInstalled => _installedPort is not null;

    /// <summary>
    /// Selects the first endorsed port already present in the mod list.
    /// </summary>
    public void RefreshPort(IReadOnlyList<ModInfo> mods)
    {
        var installedPort = CoveredMods.PortsOf(Mod).FirstOrDefault(port => CoveredMods.HasPort(port, mods));
        if (_installedPort == installedPort) return;

        _installedPort = installedPort;
        Changed(nameof(Port));
        Changed(nameof(PortInstalled));
        Changed(nameof(OtherNotes));
        Changed(nameof(PortPage));
    }

    /// <summary>
    /// The Steam workshop page of the endorsed port while it is not installed; null otherwise, and the row shows no button.
    /// </summary>
    public Uri? PortPage => Port is { } r && !PortInstalled ? CoveredMods.WorkshopPage(r.PortWorkshopId) : null;

    /// <summary>
    /// The text of the button that offers <see cref="Port"/>.
    /// </summary>
    public string? PortLabel => Port is null ? null : LauncherText.Translate("Get the port");

    /// <summary>
    /// The tip of the button that offers <see cref="Port"/> (bound: the list's own text is not translated with the window's labels).
    /// </summary>
    public string? PortTip => Port is null ? null
        : LauncherText.Translate("Subscribe to this mod's Meitou port on the Steam workshop, or open its page");

    /// <summary>
    /// The tip of the row's link icon, which opens <see cref="WorkshopPage"/>; null (no tip) for a local mod, whose row has no icon.
    /// </summary>
    public string? PageTip => WorkshopPage is null ? null : LauncherText.Translate("Open its Steam workshop page");

    /// <summary>
    /// Whether the row is marked as an incompatible plugin: Meitou ignores the plugin (<see cref="IgnoredPlugin"/>) and the mod is not
    /// <see cref="DeclaredCompatible"/>.
    /// </summary>
    public bool HasIncompatiblePlugin => IgnoredPlugin && !DeclaredCompatible;

    /// <summary>
    /// Whether the mod's author declares it compatible with Meitou though Meitou ignores its plugin (<see cref="ModInfo.DeclaresMeitouCompatible"/>)
    /// and Meitou endorses no port of it, whose entry outweighs the author's word: the row is neither marked incompatible nor hidden by the filter.
    /// </summary>
    public bool DeclaredCompatible => IgnoredPlugin && Mod.DeclaresMeitouCompatible && Port is null;

    /// <summary>
    /// Whether Meitou ignores the native plugin and the mod provides neither Meitou code nor a built-in equivalent.
    /// </summary>
    bool IgnoredPlugin => Mod.HasNativePlugin && !Mod.HasCode && BuiltIn is null;

    /// <summary>
    /// Whether the row shows a Meitou code mod subtitle.
    /// </summary>
    public bool HasCodeNote => Mod.HasCode && BuiltIn is null;

    /// <summary>
    /// The Meitou code mod subtitle.
    /// </summary>
    public string? CodeNote => HasCodeNote ? LauncherText.Translate("Code mod: runs C# code of its own") : null;

    /// <summary>
    /// The ignored native plugin subtitle.
    /// </summary>
    public string? PluginNote => HasIncompatiblePlugin ? LauncherText.Translate("RE_Kenshi plugin: its DLLs are ignored in Meitou") : null;

    /// <summary>
    /// The combined notes for the details pane.
    /// </summary>
    public string Notes => string.Join(" · ", new[] { CodeNote, PluginNote, OtherNotes }
        .Where(n => !string.IsNullOrEmpty(n)));

    /// <summary>
    /// The row's built-in coverage, supported RE_Kenshi data, endorsed port, dependencies and blanked records.
    /// </summary>
    public string OtherNotes => string.Join(" · ", new[]
    {
        CoveredNote,
        DeclaredCompatible ? LauncherText.Translate("Compatible with RE_Kenshi and MeitouClient") : null,
        Mod.ReKenshi is { FileRebinds.Count: > 0 } ? LauncherText.Translate("RE_Kenshi file rebinds: applied to the map files") : null,
        Mod.ReKenshi is { SoundBanks.Count: > 0 } ? LauncherText.Translate("RE_Kenshi sound banks: loaded before the game's") : null,
        PortNote,
        PairWarning,
        UpdatedNote,
        Manifest is { DependsOn.Count: > 0 } m ? Loc.Format(LauncherText.Translate("Requires {1}"), string.Join(", ", m.DependsOn)) : null,
        Manifest is { LoadAfter.Count: > 0 } a ? Loc.Format(LauncherText.Translate("Loads after {1}"), string.Join(", ", a.LoadAfter)) : null,
        Manifest is { Incompatible.Count: > 0 } c
            ? Loc.Format(LauncherText.Translate("Incompatible with {1}"), string.Join(", ", c.Incompatible)) : null,
        Manifest is { GameVersion: { } g } ? Loc.Format(LauncherText.Translate(GameVersionJudged
            ? "Built for Meitou {1}"
            : "Built for Meitou {1} (checked when the game starts)"), g) : null,
    }
        .Concat(DependencyProblems.Select(p => Loc.Format(LauncherText.Translate("Will not load: {1}"), p)))
        .Append(BlankingNote)
        .OfType<string>());

    /// <summary>
    /// The note for <see cref="BuiltIn"/>: the Meitou setting the feature became, and that the mod is not run (a plugin's DLLs never are, a code
    /// mod is skipped); null when not built in.
    /// </summary>
    string? CoveredNote => BuiltIn is not { } built ? null
        : Loc.Format(LauncherText.Translate("Built into Meitou: {1}; this mod is not run"), LauncherText.Translate(built.Setting));

    /// <summary>
    /// The note for <see cref="Port"/>: the port, its maintainer, and whether the list holds it; null when the mod has none.
    /// </summary>
    string? PortNote => Port is not { } r ? null
        : PortInstalled ? Loc.Format(LauncherText.Translate("Meitou port, endorsed by Meitou: {1} by {2} (installed)"), r.Port, r.Maintainer)
        : Loc.Format(LauncherText.Translate("Meitou port on the Steam workshop, endorsed by Meitou: {1} by {2}"), r.Port, r.Maintainer);

    /// <summary>
    /// The note for a covered workshop mod updated after the version its cover was matched against (<see cref="CoveredMods.UpdatedSince"/>): the
    /// update's date, and that features it added may be missing; null otherwise.
    /// </summary>
    string? UpdatedNote
    {
        get
        {
            var items = BuiltIn?.Items ?? Port?.Items;
            if (items is null || CoveredMods.UpdatedSince(Mod, items) is not { } updated) return null;

            string date = updated.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string note = LauncherText.Translate("Updated on the workshop on {1}, after Meitou last checked it: some new features may be missing");
            return Loc.Format(note, date);
        }
    }

    /// <summary>
    /// The public wishlist (<see cref="CoveredMods.Wishlist"/>) for an RE_Kenshi plugin Meitou neither builds in nor knows a port of, so the
    /// player can ask for it; null otherwise, and the row shows no Request button.
    /// </summary>
    public Uri? RequestPage => HasIncompatiblePlugin && Port is null ? CoveredMods.Wishlist : null;

    /// <summary>
    /// The text of the button that opens <see cref="RequestPage"/>.
    /// </summary>
    public string? RequestLabel => RequestPage is null ? null : LauncherText.Translate("Request it");

    /// <summary>
    /// The tip of the button that opens <see cref="RequestPage"/>.
    /// </summary>
    public string? RequestTip => RequestPage is null ? null
        : LauncherText.Translate("Open the public wishlist of RE_Kenshi mods for Meitou, where you can ask for this one");

    /// <summary>
    /// The note for <see cref="Blanks"/>: how many records lose file paths and whose, most records first; null when none.
    /// </summary>
    string? BlankingNote
    {
        get
        {
            if (Blanks.Count == 0) return null;

            string mods = string.Join(", ", Blanks.Take(NamedBlanks).Select(b => b.Mod));
            if (Blanks.Count > NamedBlanks) mods = Loc.Format(LauncherText.Translate("{1} and {2} more"), mods, Blanks.Count - NamedBlanks);
            string text = LauncherText.Translate("Empties file paths in {1} records of {2}: it likely belongs above them");
            return Loc.Format(text, Blanks.Sum(b => b.Records), mods);
        }
    }

    /// <summary>
    /// Whether the details pane has notes to show.
    /// </summary>
    public bool HasNotes => HasCodeNote || HasIncompatiblePlugin || HasOtherNotes;

    /// <summary>
    /// Whether there are notes besides the mod type subtitle.
    /// </summary>
    public bool HasOtherNotes =>
        Mod.ReKenshi is { FileRebinds.Count: > 0 } or { SoundBanks.Count: > 0 }
        || DeclaredCompatible
        || BuiltIn is not null
        || Port is not null
        || PairWarning is not null
        || Manifest is { DependsOn.Count: > 0 } or { LoadAfter.Count: > 0 } or { Incompatible.Count: > 0 } or { GameVersion: not null }
        || DependencyProblems.Count > 0
        || Blanks.Count > 0;

    /// <summary>
    /// The creation and last-write times of the installed mod file in UTC, with unavailable times sorting last.
    /// </summary>
    public (DateTime Added, DateTime Modified) Dates { get; init; }

    /// <summary>
    /// The dates line: when the mod's files were last written (a workshop item's download, a local mod's last change) and, for a workshop item,
    /// when the installed version was published on the workshop; null when neither is known.
    /// </summary>
    public string? DatesNote
    {
        get
        {
            string note = string.Join(" · ", new[] { WrittenNote, PublishedNote }.OfType<string>());

            return note.Length > 0 ? note : null;
        }
    }

    /// <summary>
    /// When the mod's files were last written: a workshop item's download, a local mod's last change; null when unknown.
    /// </summary>
    string? WrittenNote
    {
        get
        {
            if (Dates.Modified == default) return null;

            string text = Mod.Source == ModSource.Workshop ? LauncherText.Translate("Downloaded {1}") : LauncherText.Translate("Last changed {1}");
            return Loc.Format(text, Day(Dates.Modified));
        }
    }

    /// <summary>
    /// When the installed version of a workshop item was published (<see cref="WorkshopUpdates"/>); null for a local mod or an unknown time.
    /// </summary>
    string? PublishedNote
    {
        get
        {
            if (CoveredMods.WorkshopId(Mod) is not { } id || WorkshopUpdates.TimeUpdated(Mod.Folder, id) is not { } time) return null;

            var published = DateTimeOffset.FromUnixTimeSeconds(time).UtcDateTime;
            return Loc.Format(LauncherText.Translate("Updated on the workshop {1}"), Day(published));
        }
    }

    /// <summary>
    /// The local day of UTC time <paramref name="utc"/>, as <c>yyyy-MM-dd</c>.
    /// </summary>
    static string Day(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// Whether the page is showing the load order and the row can be moved.
    /// </summary>
    public bool CanReorder
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Changed();
        }
    } = true;

    /// <summary>
    /// Whether the row passes the Mods page filters. A hidden row keeps its place in the load order.
    /// </summary>
    public bool IsShown
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Changed();
        }
    } = true;

    /// <summary>
    /// Whether <paramref name="search"/> is empty or found, ignoring case, in the mod's name or author.
    /// </summary>
    public bool Matches(string search) =>
        search.Length == 0
        || Name.Contains(search, StringComparison.OrdinalIgnoreCase)
        || Mod.Header is { Author.Length: > 0 } h && h.Author.Contains(search, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the mod is ticked; a change raises <see cref="PropertyChanged"/>.
    /// </summary>
    public bool Enabled
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                Changed();
            }
        }
    } = enabled;

    /// <summary>
    /// The launcher's language changed: the translated texts are read again.
    /// </summary>
    public void LanguageChanged()
    {
        Changed(nameof(Detail));
        Changed(nameof(CodeNote));
        Changed(nameof(PluginNote));
        Changed(nameof(OtherNotes));
        Changed(nameof(PageTip));
        Changed(nameof(PortLabel));
        Changed(nameof(PortTip));
        Changed(nameof(RequestLabel));
        Changed(nameof(RequestTip));
    }

    /// <summary>
    /// Raises <see cref="PropertyChanged"/> for <paramref name="name"/>.
    /// </summary>
    void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// The Versions page's tabs: which releases its list shows.
/// </summary>
public enum ReleaseTab
{
    /// <summary>
    /// The nightlies and the full releases.
    /// </summary>
    All,

    /// <summary>
    /// The nightlies (GitHub pre-releases) only.
    /// </summary>
    Nightly,

    /// <summary>
    /// The full releases only.
    /// </summary>
    Stable,
}

/// <summary>
/// A line of the Versions page; latest: it is the newest nightly or the newest full release, tagged so on the All tab.
/// </summary>
public sealed class ReleaseRow(Release release, bool installed, bool played, bool latest)
{
    /// <summary>
    /// What separates the parts of <see cref="Detail"/> and <see cref="State"/>.
    /// </summary>
    const string Separator = " - ";

    /// <summary>
    /// The release.
    /// </summary>
    public Release Release { get; } = release;

    /// <summary>
    /// Whether it is installed.
    /// </summary>
    public bool Installed { get; } = installed;

    /// <summary>
    /// The release's title.
    /// </summary>
    public string Title => Release.Title;

    /// <summary>
    /// Its publish date, whether it is a nightly and whether it has no build for this runtime.
    /// </summary>
    public string Detail => string.Join(Separator, new[]
    {
        Release.Published.ToString("yyyy-MM-dd"),
        Release.Prerelease ? LauncherText.Translate("nightly") : null,
        Release.Asset is null && !Release.IsLocal ? Loc.Format(LauncherText.Translate("no {1} build"), Releases.Rid) : null,
    }.OfType<string>());

    /// <summary>
    /// The version Play starts.
    /// </summary>
    public bool Played { get; } = played;

    /// <summary>
    /// Whether it is the newest nightly or the newest full release, tagged so in <see cref="State"/>.
    /// </summary>
    public bool Latest { get; } = latest;

    /// <summary>
    /// Its <see cref="LatestTag"/> and <see cref="InstalledState"/>, e.g. "Latest stable - Installed - Play"; empty for neither.
    /// </summary>
    public string State => string.Join(Separator, new[] { LatestTag, InstalledState }.OfType<string>());

    /// <summary>
    /// "Latest nightly" or "Latest stable" when <see cref="Latest"/>, else null.
    /// </summary>
    string? LatestTag
    {
        get
        {
            if (!Latest) return null;
            return Release.Prerelease ? LauncherText.Translate("Latest nightly") : LauncherText.Translate("Latest stable");
        }
    }

    /// <summary>
    /// "Installed - Play" for the version Play starts, "Installed" for another installed one, else null.
    /// </summary>
    string? InstalledState => Played ? LauncherText.Translate("Installed - Play")
        : Installed ? LauncherText.Translate("Installed")
        : null;
}
