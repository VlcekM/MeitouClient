using System.Globalization;
using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Ui;
using Meitou.Game.Host;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Factions;

namespace Meitou.Game.DevTools;

/// <summary>
/// The debug menu's Faction relations window (docs/game/ui-input.md "Faction relations window"): a non-modal window standing above the squad bar,
/// rendered natively by <see cref="MeitouRelationsWindow"/> in Meitou UI mode and via <see cref="MyGuiScreenHost"/> in Faithful mode. Lists all
/// real factions on the left (defaulting to the player's own) and every other faction on the right with a -100 to 100 slider and number box per row,
/// both searchable, plus an "All factions" bulk slider along the bottom. Slider drags apply on pointer release and typed numbers on Enter or focus
/// loss (<see cref="DebugSetRelation"/>). Layout: <see cref="DebugRelationsLayout"/>.
/// </summary>
sealed class DebugRelationsEditor(PlayerInterface player)
{
    #region State

    /// <summary>
    /// Debounce delay (seconds) after the last search keystroke in Faithful mode.
    /// </summary>
    const double SearchDelay = 0.25;

    /// <summary>
    /// Minimum window height in layout pixels when the squad bar leaves less room.
    /// </summary>
    const float MinHeight = 380;

    /// <summary>
    /// Extra offscreen rows kept bound above and below the viewport in Faithful mode so scrolling stays seamless.
    /// </summary>
    const int FaithfulRowBuffer = 2;

    /// <summary>
    /// Aggregated live relation values between the selected subject faction(s) and one target faction.
    /// </summary>
    internal readonly record struct RelationSummary(float Towards, float Back, bool Known, bool Mixed, float Min, float Max);

    /// <summary>
    /// Cached real faction index and its resolved shown name, kept sorted by name for fast O(N) filtering without re-sorting.
    /// </summary>
    readonly record struct FactionItem(int Index, string Name);

    /// <summary>
    /// Cached widget names for each built Faithful target row, avoiding per-frame string concatenations in <see cref="BindTargets"/>.
    /// </summary>
    readonly record struct RowWidgets(string Panel, string Name, string Bar, string Value, string Info);

    /// <summary>
    /// Debounced search boxes for the subject factions list and the target factions scroll view in Faithful mode.
    /// </summary>
    readonly DebouncedText _subjectSearch = new(SearchDelay), _targetSearch = new(SearchDelay);

    /// <summary>
    /// Active trimmed filter queries for the subject and target lists (shared by Meitou and Faithful views).
    /// </summary>
    string _subjectQuery = "", _targetQuery = "";

    /// <summary>
    /// Window origin and size in pixels, computed on <see cref="Open"/> for Faithful mode.
    /// </summary>
    Vector2 _origin, _size;

    /// <summary>
    /// All real factions sorted by shown name, rebuilt only when <see cref="WorldSnapshot.FactionsRevision"/> or faction count changes.
    /// </summary>
    FactionItem[] _sortedFactions = [];

    /// <summary>
    /// Shown names indexed directly by faction index for O(1) lookup.
    /// </summary>
    string[] _namesByIndex = [];

    /// <summary>
    /// Filtered subject faction indices (viewer's own faction first when matching).
    /// </summary>
    int[] _subjectFactions = [];

    /// <summary>
    /// Filtered subject list items for Faithful <see cref="DebugRelationsLayout.SubjectsList"/>, built lazily when Faithful binds.
    /// </summary>
    List<UiListItem> _subjects = [];

    /// <summary>
    /// Whether <see cref="_subjects"/> needs rebuilding from <see cref="_subjectFactions"/> before Faithful binding.
    /// </summary>
    bool _subjectsDirty = true;

    /// <summary>
    /// Filtered target faction indices for <see cref="_subject"/>.
    /// </summary>
    int[] _targets = [];

    /// <summary>
    /// Total number of other real factions for the currently selected subject (before target search filtering).
    /// </summary>
    int _totalTargets;

    /// <summary>
    /// Primary/anchor selected subject faction index (<c>-1</c> before first open; defaults to the viewer's faction).
    /// </summary>
    int _subject = -1;

    /// <summary>
    /// All currently selected subject faction indices (always contains <see cref="_subject"/> while any valid subject is selected).
    /// </summary>
    readonly HashSet<int> _selectedSubjects = [];

    /// <summary>
    /// Cached viewer's own faction index, updated whenever the faction cache refreshes.
    /// </summary>
    int _ownFaction = -1;

    /// <summary>
    /// Row sliders currently being dragged in Faithful mode (row index to preview relation in -100..100); sent on <see cref="PointerUp"/>.
    /// </summary>
    readonly Dictionary<int, float> _sliding = [];

    /// <summary>
    /// Uncommitted text typed into a Faithful row's number box while it has focus (row index to raw text).
    /// </summary>
    readonly Dictionary<int, string> _rowTexts = [];

    /// <summary>
    /// Current value of the bottom "All factions" slider/box (-100..100), and its uncommitted typed text while focused in Faithful mode.
    /// </summary>
    float _allValue;

    /// <summary>
    /// Uncommitted text typed into the Faithful "All factions" box while focused.
    /// </summary>
    string? _allText;

    /// <summary>
    /// Last focused Faithful widget observed in <see cref="Sync"/>, used to apply a row's number box on focus loss.
    /// </summary>
    (string Screen, string Widget)? _lastFocus;

    /// <summary>
    /// Last <see cref="WorldSnapshot.FactionsRevision"/> and total faction count observed, so renames or world switches refresh the cache.
    /// </summary>
    long _seenFactionsRev = -1;

    /// <summary>
    /// Total faction count when <see cref="_sortedFactions"/> was last built.
    /// </summary>
    int _seenFactionCount = -1;

    /// <summary>
    /// Cached replica human faction set and pairwise human standings, avoiding O(N) scans of treaties/coalitions per row every frame.
    /// </summary>
    WorldSnapshot? _replicaCacheSnapshot;

    /// <summary>
    /// Set of human faction indices in <see cref="_replicaCacheSnapshot"/>.
    /// </summary>
    readonly HashSet<int> _replicaHumans = [];

    /// <summary>
    /// Replicated treaty/coalition standings between pairs of human factions in <see cref="_replicaCacheSnapshot"/>, keyed by sorted pair.
    /// </summary>
    readonly Dictionary<(int A, int B), float> _replicaHumanStandings = [];

    /// <summary>
    /// Per-row widget names for the currently built Faithful layout.
    /// </summary>
    RowWidgets[] _rowWidgets = [];

    /// <summary>
    /// Number of target rows currently built into the registered Faithful layout.
    /// </summary>
    int _builtRowCount = -1;

    /// <summary>
    /// Last relation value sent by this window for non-viewer pairs on a multiplayer replica (where only the viewer's own faction standings are
    /// replicated), keyed by sorted pair <c>(min(a, b), max(a, b))</c>.
    /// </summary>
    readonly Dictionary<(int A, int B), float> _replicaSent = [];

    /// <summary>
    /// Status message describing the last applied relation change.
    /// </summary>
    string _status = "";

    /// <summary>
    /// Whether the Faction relations window is currently open.
    /// </summary>
    internal bool Shown => player.FaithfulScreens.IsRegistered(DebugRelationsLayout.Screen)
        && player.FaithfulScreens.IsOpen(DebugRelationsLayout.Screen);

    /// <summary>
    /// The live relations table on a local or host session; null on a server replica client or before a world is loaded.
    /// </summary>
    FactionRelations? LocalRelations => player.Session is WorldSession ? player.PopulationOf?.Invoke()?.Relations : null;

    /// <summary>
    /// Whether any faction source (local relations table or replica faction directory) is available.
    /// </summary>
    internal bool HasFactions => LocalRelations is not null || player.Session.CurrentSnapshot.FactionDirectory.Count > 0;

    /// <summary>
    /// Currently selected primary/anchor subject faction index.
    /// </summary>
    internal int Subject => _subject;

    /// <summary>
    /// Number of currently selected subject factions.
    /// </summary>
    internal int SelectedSubjectCount => _selectedSubjects.Count;

    /// <summary>
    /// Whether <paramref name="faction"/> is in the current subject selection.
    /// </summary>
    internal bool IsSubjectSelected(int faction) => _selectedSubjects.Contains(faction);

    /// <summary>
    /// The viewer's own faction index.
    /// </summary>
    internal int OwnFactionIndex => _ownFaction;

    /// <summary>
    /// Whether at least one valid subject faction is currently selected.
    /// </summary>
    internal bool HasValidSubject => _selectedSubjects.Count > 0 && HasLocalSubject(_subject);

    /// <summary>
    /// Filtered subject faction indices (viewer's own faction first when matching).
    /// </summary>
    internal ReadOnlySpan<int> SubjectFactions => _subjectFactions;

    /// <summary>
    /// Total number of real factions available as subjects.
    /// </summary>
    internal int TotalSubjects => _sortedFactions.Length;

    /// <summary>
    /// Filtered target faction indices for <see cref="Subject"/>.
    /// </summary>
    internal ReadOnlySpan<int> TargetFactions => _targets;

    /// <summary>
    /// Total number of other real factions for <see cref="Subject"/> before target search filtering.
    /// </summary>
    internal int TotalTargets => _totalTargets;

    /// <summary>
    /// Active subject search query.
    /// </summary>
    internal string SubjectSearchText => _subjectQuery;

    /// <summary>
    /// Active target search query.
    /// </summary>
    internal string TargetSearchText => _targetQuery;

    /// <summary>
    /// Current value of the bottom "All factions" slider/box (-100..100).
    /// </summary>
    internal float AllValue
    {
        get => _allValue;
        set => _allValue = Math.Clamp(value, DebugRelationsLayout.RelationMin, DebugRelationsLayout.RelationMax);
    }

    /// <summary>
    /// Status message describing the last applied relation change.
    /// </summary>
    internal string Status => _status;

    #endregion

    #region Lifetime

    /// <summary>
    /// Opens the Faction relations window above the squad bar, defaulting to the player's own faction and clearing searches.
    /// </summary>
    internal void Open()
    {
        if (!HasFactions) return;

        var screens = player.FaithfulScreens;
        _subjectSearch.Clear();
        _targetSearch.Clear();
        _subjectQuery = "";
        _targetQuery = "";
        _sliding.Clear();
        _rowTexts.Clear();
        _allText = null;
        _status = "";
        _lastFocus = null;

        RefreshFactionCache(force: true);
        EnsureValidSelection();

        RebuildSubjects();
        RebuildTargets(resetScroll: true);

        if (!player.NativeMeitouHud)
        {
            screens.SetText(DebugRelationsLayout.Screen, DebugRelationsLayout.SubjectSearchBox, "");
            screens.SetText(DebugRelationsLayout.Screen, DebugRelationsLayout.TargetSearchBox, "");
            screens.SetText(DebugRelationsLayout.Screen, DebugRelationsLayout.AllValue, Format(_allValue));
            (_origin, _size) = DebugWindowParts.AboveSquadBar(player, DebugRelationsLayout.WindowWidth, DebugRelationsLayout.WindowHeight, MinHeight);
        }

        screens.Open(DebugRelationsLayout.Screen);
        screens.SetOffset(DebugRelationsLayout.Screen, Vector2.Zero);
    }

    /// <summary>
    /// Closes the Faction relations window.
    /// </summary>
    internal void Close()
    {
        if (player.FaithfulScreens.IsRegistered(DebugRelationsLayout.Screen))
            player.FaithfulScreens.Close(DebugRelationsLayout.Screen);
    }

    /// <summary>
    /// Per-frame sync while open: commits any blurred Faithful number box, refreshes on faction renames, and applies debounced Faithful searches.
    /// </summary>
    internal void Sync()
    {
        if (!Shown)
        {
            _lastFocus = null;
            _sliding.Clear();
            _rowTexts.Clear();
            _allText = null;
            return;
        }

        if (!player.NativeMeitouHud) CheckFocus();

        if (!HasFactions) return;

        if (NeedsFactionRefresh())
        {
            RefreshFactionCache(force: false);
            RebuildSubjects();
            RebuildTargets(resetScroll: false);
            return;
        }

        if (!player.NativeMeitouHud)
        {
            if (_subjectSearch.Settle())
            {
                _subjectQuery = _subjectSearch.Settled;
                RebuildSubjects();
            }

            if (_targetSearch.Settle())
            {
                _targetQuery = _targetSearch.Settled;
                RebuildTargets(resetScroll: true);
            }
        }
    }

    /// <summary>
    /// Detects when keyboard focus leaves a Faithful row's number box (or the "All factions" box) and commits its typed value.
    /// </summary>
    void CheckFocus()
    {
        var focus = player.FaithfulScreens.Focus is { } f ? (f.Screen, f.Widget) : ((string, string)?)null;
        if (_lastFocus is { } last && last != focus && last.Screen == DebugRelationsLayout.Screen)
        {
            if (IndexOf(last.Widget, DebugRelationsLayout.RowValuePrefix) is >= 0 and var row)
                CommitRowText(row);
            else if (last.Widget == DebugRelationsLayout.AllValue)
                NormalizeAllText();
        }

        _lastFocus = focus;
    }

    #endregion

    #region Lists & Caching

    /// <summary>
    /// The factions worth listing (not <c>not real</c>, not the generation template), <paramref name="first"/> at the head and the rest by their
    /// <paramref name="name"/>.
    /// </summary>
    internal static int[] ListedFactions(FactionRelations relations, int first, Func<int, string> name)
    {
        return [.. Enumerable.Range(0, relations.Total)
            .Where(i => i == first || (!relations.Record(i).NotReal && relations.Record(i).Id != "GENERATION_TEMPLATE_FACTION"))
            .OrderBy(i => i != first)
            .ThenBy(name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Whether the cached sorted faction directory needs rebuilding due to a faction rename or world switch.
    /// </summary>
    bool NeedsFactionRefresh()
    {
        var snapshot = player.Session.CurrentSnapshot;
        int total = LocalRelations is { } relations ? relations.Total : snapshot.FactionDirectory.Count;
        return snapshot.FactionsRevision != _seenFactionsRev || total != _seenFactionCount;
    }

    /// <summary>
    /// Rebuilds the cached name array and pre-sorted list of all real factions once per revision so searches filter in linear time without sorting.
    /// </summary>
    void RefreshFactionCache(bool force)
    {
        if (!force && !NeedsFactionRefresh()) return;

        var snapshot = player.Session.CurrentSnapshot;
        _seenFactionsRev = snapshot.FactionsRevision;
        _ownFaction = OwnFaction();

        if (LocalRelations is { } relations)
        {
            int total = relations.Total;
            _seenFactionCount = total;
            _namesByIndex = new string[total];
            var items = new List<FactionItem>(total);
            for (int i = 0; i < total; i++)
            {
                string name = ResolveName(i, relations, snapshot.FactionDirectory);
                _namesByIndex[i] = name;
                var rec = relations.Record(i);
                if (i == _ownFaction || (!rec.NotReal && rec.Id != "GENERATION_TEMPLATE_FACTION"))
                    items.Add(new(i, name));
            }

            items.Sort(CompareFactionItems);
            _sortedFactions = [.. items];
        }
        else
        {
            var dir = snapshot.FactionDirectory;
            int total = dir.Count;
            _seenFactionCount = total;
            _namesByIndex = new string[total];
            var items = new List<FactionItem>(total);
            for (int i = 0; i < total; i++)
            {
                string name = ResolveName(i, null, dir);
                _namesByIndex[i] = name;
                if (i == _ownFaction || (!dir[i].NotReal && dir[i].Id != "GENERATION_TEMPLATE_FACTION"))
                    items.Add(new(i, name));
            }

            items.Sort(CompareFactionItems);
            _sortedFactions = [.. items];
        }

        _replicaCacheSnapshot = null;
    }

    /// <summary>
    /// Compares two cached factions alphabetically by name (case-insensitive), breaking ties by index.
    /// </summary>
    static int CompareFactionItems(FactionItem a, FactionItem b)
    {
        int cmp = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
        return cmp != 0 ? cmp : a.Index.CompareTo(b.Index);
    }

    /// <summary>
    /// Resolves faction <paramref name="faction"/>'s shown name from any human rename, else the local record or replica directory.
    /// </summary>
    string ResolveName(int faction, FactionRelations? relations, IReadOnlyList<FactionEntry> dir)
    {
        if (player.FactionName?.Invoke(faction) is { Length: > 0 } renamed) return renamed;
        if (relations is not null && relations.Knows(faction)) return relations.Record(faction).Name;
        return (uint)faction < (uint)dir.Count ? dir[faction].Name : "";
    }

    /// <summary>
    /// Updates the subject search filter immediately (used by <see cref="MeitouRelationsWindow"/>).
    /// </summary>
    internal void SetSubjectSearchImmediate(string query)
    {
        string trimmed = query.Trim();
        if (string.Equals(_subjectQuery, trimmed, StringComparison.Ordinal)) return;

        _subjectQuery = trimmed;
        RebuildSubjects();
    }

    /// <summary>
    /// Updates the target search filter immediately (used by <see cref="MeitouRelationsWindow"/>).
    /// </summary>
    internal void SetTargetSearchImmediate(string query)
    {
        string trimmed = query.Trim();
        if (string.Equals(_targetQuery, trimmed, StringComparison.Ordinal)) return;

        _targetQuery = trimmed;
        RebuildTargets(resetScroll: true);
    }

    /// <summary>
    /// Selects only subject faction <paramref name="picked"/> and rebuilds the target list.
    /// </summary>
    internal void SelectSubjectIndex(int picked)
    {
        if (!HasLocalSubject(picked)) return;
        if (_selectedSubjects.Count == 1 && _subject == picked) return;

        _subject = picked;
        _selectedSubjects.Clear();
        _selectedSubjects.Add(picked);
        _subjectsDirty = true;
        RebuildTargets(resetScroll: true);
    }

    /// <summary>
    /// Handles a subject row click with optional Shift (range from anchor) and Ctrl (toggle / additive range) modifiers.
    /// </summary>
    internal void ClickSubject(int picked, bool shift, bool ctrl)
    {
        if (!HasLocalSubject(picked)) return;

        if (shift) SelectSubjectRange(picked, add: ctrl);
        else if (ctrl) ToggleSubjectIndex(picked);
        else SelectSubjectIndex(picked);
    }

    /// <summary>
    /// Selects the contiguous range in <see cref="_subjectFactions"/> between <see cref="_subject"/> and <paramref name="picked"/>.
    /// </summary>
    void SelectSubjectRange(int picked, bool add)
    {
        int anchorPos = Array.IndexOf(_subjectFactions, _subject);
        int pickedPos = Array.IndexOf(_subjectFactions, picked);
        if (anchorPos < 0 || pickedPos < 0)
        {
            SelectSubjectIndex(picked);
            return;
        }

        if (!add) _selectedSubjects.Clear();

        int from = Math.Min(anchorPos, pickedPos);
        int to = Math.Max(anchorPos, pickedPos);
        for (int i = from; i <= to; i++) _selectedSubjects.Add(_subjectFactions[i]);

        _subjectsDirty = true;
        RebuildTargets(resetScroll: false);
    }

    /// <summary>
    /// Toggles <paramref name="picked"/> in or out of <see cref="_selectedSubjects"/>, keeping at least one faction selected.
    /// </summary>
    void ToggleSubjectIndex(int picked)
    {
        if (_selectedSubjects.Contains(picked))
        {
            if (_selectedSubjects.Count <= 1) return;

            _selectedSubjects.Remove(picked);
            if (_subject == picked) _subject = FirstSelectedSubject();
        }
        else
        {
            _selectedSubjects.Add(picked);
            _subject = picked;
        }

        _subjectsDirty = true;
        RebuildTargets(resetScroll: false);
    }

    /// <summary>
    /// Selects every currently listed subject faction in <see cref="_subjectFactions"/> (Ctrl+A).
    /// </summary>
    internal void SelectAllSubjects()
    {
        if (_subjectFactions.Length == 0) return;

        _selectedSubjects.Clear();
        for (int i = 0; i < _subjectFactions.Length; i++) _selectedSubjects.Add(_subjectFactions[i]);
        if (!_selectedSubjects.Contains(_subject)) _subject = _subjectFactions[0];

        _subjectsDirty = true;
        _status = $"Selected {_selectedSubjects.Count.ToString(CultureInfo.InvariantCulture)} factions.";
        RebuildTargets(resetScroll: false);
    }

    /// <summary>
    /// Handles window-level keyboard shortcuts while open (Ctrl+A selects all listed subject factions).
    /// </summary>
    internal bool ShortcutKey(Key key, bool ctrl, bool shift)
    {
        if (!Shown || !HasFactions) return false;
        if (ctrl && !shift && key == Key.A)
        {
            SelectAllSubjects();
            return true;
        }

        return false;
    }

    /// <summary>
    /// Prunes invalid entries from <see cref="_selectedSubjects"/> and ensures at least one valid subject is selected when factions exist.
    /// </summary>
    void EnsureValidSelection()
    {
        _selectedSubjects.RemoveWhere(f => !HasLocalSubject(f));
        if (!HasLocalSubject(_subject))
            _subject = _selectedSubjects.Count > 0 ? FirstSelectedSubject() : _ownFaction;

        if (!HasLocalSubject(_subject) && _sortedFactions.Length > 0)
            _subject = _ownFaction >= 0 && HasLocalSubject(_ownFaction) ? _ownFaction : _sortedFactions[0].Index;

        if (HasLocalSubject(_subject) && _selectedSubjects.Count == 0) _selectedSubjects.Add(_subject);
    }

    /// <summary>
    /// Returns the first selected faction in <see cref="_subjectFactions"/> order, or any remaining selected faction if all are filtered out.
    /// </summary>
    int FirstSelectedSubject()
    {
        for (int i = 0; i < _subjectFactions.Length; i++)
        {
            if (_selectedSubjects.Contains(_subjectFactions[i])) return _subjectFactions[i];
        }

        foreach (int f in _selectedSubjects) return f;
        return -1;
    }

    /// <summary>
    /// Subject label for the window caption: the single faction's name, or the selected count when multiple are selected.
    /// </summary>
    internal string CaptionSubject()
    {
        if (!HasValidSubject) return "";
        if (_selectedSubjects.Count == 1) return NameOf(_subject);
        return $"{_selectedSubjects.Count.ToString(CultureInfo.InvariantCulture)} factions";
    }

    /// <summary>
    /// Rebuilds the left-column subject faction indices from the pre-sorted cache and <see cref="_subjectQuery"/>, putting the viewer's own
    /// faction first.
    /// </summary>
    void RebuildSubjects()
    {
        string query = _subjectQuery;
        int own = _ownFaction;
        var filtered = new List<int>(_sortedFactions.Length);

        if (own >= 0 && own < _namesByIndex.Length
            && (query.Length == 0 || _namesByIndex[own].Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            filtered.Add(own);
        }

        for (int i = 0; i < _sortedFactions.Length; i++)
        {
            var item = _sortedFactions[i];
            if (item.Index == own) continue;
            if (query.Length > 0 && !item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            filtered.Add(item.Index);
        }

        _subjectFactions = [.. filtered];
        _subjectsDirty = true;

        EnsureValidSelection();

        var screens = player.FaithfulScreens;
        if (!player.NativeMeitouHud && screens.IsRegistered(DebugRelationsLayout.Screen))
        {
            screens.ClearSelection(DebugRelationsLayout.Screen, DebugRelationsLayout.SubjectsList);
            screens.SetScroll(DebugRelationsLayout.Screen, DebugRelationsLayout.SubjectsList, 0);
        }
    }

    /// <summary>
    /// Rebuilds the right-column target faction indices for <see cref="_subject"/> and <see cref="_targetQuery"/> from the pre-sorted cache,
    /// avoiding XML layout rebuilds in Meitou UI mode.
    /// </summary>
    void RebuildTargets(bool resetScroll)
    {
        _sliding.Clear();
        _rowTexts.Clear();

        if (!HasValidSubject)
        {
            _targets = [];
            _totalTargets = 0;
        }
        else
        {
            string query = _targetQuery;
            int singleSubject = _selectedSubjects.Count == 1 ? _subject : -1;
            var filtered = new List<int>(_sortedFactions.Length);
            int totalOthers = 0;
            for (int i = 0; i < _sortedFactions.Length; i++)
            {
                var item = _sortedFactions[i];
                if (item.Index == singleSubject) continue;

                totalOthers++;
                if (query.Length > 0 && !item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                filtered.Add(item.Index);
            }

            _totalTargets = totalOthers;
            _targets = [.. filtered];
        }

        var screens = player.FaithfulScreens;
        if (player.NativeMeitouHud)
        {
            // Keep only an empty shell registered so FaithfulScreens tracks open/close/Escape without parsing hundreds of MyGUI rows.
            if (!screens.IsRegistered(DebugRelationsLayout.Screen))
            {
                screens.Register(DebugRelationsLayout.Screen, DebugRelationsLayout.Build(0));
                _builtRowCount = 0;
                _rowWidgets = [];
            }

            return;
        }

        EnsureFaithfulLayout();
        if (resetScroll) screens.SetScroll(DebugRelationsLayout.Screen, DebugRelationsLayout.TargetsView, 0);
    }

    /// <summary>
    /// Ensures the Faithful MyGUI layout matches the current <see cref="_targets"/> row count.
    /// </summary>
    void EnsureFaithfulLayout()
    {
        var screens = player.FaithfulScreens;
        if (screens.IsRegistered(DebugRelationsLayout.Screen) && _builtRowCount == _targets.Length) return;

        var layout = DebugRelationsLayout.Build(_targets.Length);
        if (screens.IsRegistered(DebugRelationsLayout.Screen)) screens.Replace(DebugRelationsLayout.Screen, layout);
        else screens.Register(DebugRelationsLayout.Screen, layout);
        _builtRowCount = _targets.Length;
        _rowWidgets = BuildRowWidgets(_targets.Length);
    }

    /// <summary>
    /// Whether <paramref name="faction"/> is a valid selectable subject in the current session.
    /// </summary>
    bool HasLocalSubject(int faction)
    {
        if (faction < 0) return false;
        if (LocalRelations is { } relations) return relations.Knows(faction);
        return faction < player.Session.CurrentSnapshot.FactionDirectory.Count;
    }

    /// <summary>
    /// The viewer's own faction index, or <see cref="FactionRelations.PlayerFaction"/> as fallback.
    /// </summary>
    int OwnFaction()
    {
        int viewer = player.Session.CurrentSnapshot.Viewer.Faction;
        if (LocalRelations is { } relations) return relations.Knows(viewer) ? viewer : relations.PlayerFaction;
        return viewer >= 0 && viewer < player.Session.CurrentSnapshot.FactionDirectory.Count ? viewer : -1;
    }

    /// <summary>
    /// Faction <paramref name="faction"/>'s shown name in O(1) from the cached name table, falling back to a live lookup if uncached.
    /// </summary>
    internal string NameOf(int faction)
    {
        if ((uint)faction < (uint)_namesByIndex.Length) return _namesByIndex[faction];
        return ResolveName(faction, LocalRelations, player.Session.CurrentSnapshot.FactionDirectory);
    }

    /// <summary>
    /// Reads the live relation summary between the selected subject faction(s) and <paramref name="other"/>.
    /// </summary>
    internal RelationSummary LiveRelation(int other)
    {
        if (_selectedSubjects.Count <= 1)
        {
            var (towards, back, known) = LiveRelationPair(_subject, other);
            return new(towards, back, known, Mixed: false, towards, towards);
        }

        int knownCount = 0;
        float sum = 0f, backSum = 0f;
        float min = float.PositiveInfinity, max = float.NegativeInfinity;
        float backMin = float.PositiveInfinity, backMax = float.NegativeInfinity;

        foreach (int subj in _selectedSubjects)
        {
            if (subj == other) continue;

            var (towards, back, known) = LiveRelationPair(subj, other);
            if (!known) continue;

            knownCount++;
            sum += towards;
            backSum += back;
            if (towards < min) min = towards;
            if (towards > max) max = towards;
            if (back < backMin) backMin = back;
            if (back > backMax) backMax = back;
        }

        if (knownCount == 0) return new(0f, 0f, Known: false, Mixed: false, 0f, 0f);

        bool mixed = max - min > 0.5f;
        float shown = mixed ? MathF.Round(sum / knownCount) : min;
        bool backMixed = backMax - backMin > 0.5f;
        float backShown = backMixed ? MathF.Round(backSum / knownCount) : backMin;
        return new(shown, backShown, Known: true, mixed, min, max);
    }

    /// <summary>
    /// Reads the live relation pair (towards, back) between <paramref name="subj"/> and <paramref name="other"/>, and whether the value is known
    /// (on a multiplayer replica, only the viewer's own faction standings and human-to-human treaties/coalitions are replicated; other pairs show
    /// values sent in this session).
    /// </summary>
    (float Towards, float Back, bool Known) LiveRelationPair(int subj, int other)
    {
        if (LocalRelations is { } relations) return (relations.Get(subj, other), relations.Get(other, subj), true);

        int own = _ownFaction;
        if (subj == own)
        {
            float standing = player.StandingTo(other).Value;
            return (standing, standing, true);
        }

        if (other == own)
        {
            float standing = player.StandingTo(subj).Value;
            return (standing, standing, true);
        }

        var snapshot = player.Session.CurrentSnapshot;
        EnsureReplicaCache(snapshot);
        var key = subj < other ? (subj, other) : (other, subj);
        if (_replicaHumans.Contains(subj) && _replicaHumans.Contains(other))
        {
            float humanRelation = _replicaHumanStandings.GetValueOrDefault(key, 0f);
            return (humanRelation, humanRelation, true);
        }

        return _replicaSent.TryGetValue(key, out float sent) ? (sent, sent, true) : (0f, 0f, false);
    }

    /// <summary>
    /// Builds the O(1) lookup tables of human factions and pairwise replicated treaties/coalitions for <paramref name="snapshot"/>.
    /// </summary>
    void EnsureReplicaCache(WorldSnapshot snapshot)
    {
        if (ReferenceEquals(_replicaCacheSnapshot, snapshot)) return;

        _replicaCacheSnapshot = snapshot;
        _replicaHumans.Clear();
        _replicaHumanStandings.Clear();

        var humans = snapshot.HumanFactions;
        for (int i = 0; i < humans.Count; i++) _replicaHumans.Add(humans[i].Index);

        var coalitions = snapshot.Coalitions;
        for (int i = 0; i < coalitions.Count; i++)
        {
            var members = coalitions[i].Members;
            for (int a = 0; a < members.Count; a++)
            {
                for (int b = a + 1; b < members.Count; b++)
                {
                    int first = members[a], second = members[b];
                    _replicaHumanStandings[first < second ? (first, second) : (second, first)] = 100f;
                }
            }
        }

        // Treaties take precedence over coalitions, and earlier treaties over later ones (matching ReplicaHumanRelation).
        var treaties = snapshot.Treaties;
        for (int i = treaties.Count - 1; i >= 0; i--)
        {
            var t = treaties[i];
            if (t.First == t.Second) continue;

            var key = t.First < t.Second ? (t.First, t.Second) : (t.Second, t.First);
            if (t.Treaty == FactionTreaty.War) _replicaHumanStandings[key] = -100f;
            else if (t.Treaty == FactionTreaty.Allied) _replicaHumanStandings[key] = 100f;
        }
    }

    /// <summary>
    /// Formats a relation number for display in boxes and status text.
    /// </summary>
    internal static string Format(float value) => value.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>
    /// Sets the bottom status line text.
    /// </summary>
    internal void SetStatus(string text) => _status = text;

    #endregion

    #region Faithful Bindings

    /// <summary>
    /// Binds the Faithful MyGUI window's geometry, search bars, subject list, visible target relation rows and bottom bulk controls.
    /// </summary>
    internal void Bind(UiBindings b)
    {
        EnsureFaithfulLayout();
        if (_size == Vector2.Zero)
            (_origin, _size) = DebugWindowParts.AboveSquadBar(player, DebugRelationsLayout.WindowWidth, DebugRelationsLayout.WindowHeight, MinHeight);

        float scale = player.UiScale;
        b.TemplateScale = scale;
        b.WindowPosition = _origin;
        b.Positions[DebugRelationsLayout.Root] = new(0, 0, _size.X, _size.Y);

        bool validSubject = HasValidSubject;
        b.Text[DebugRelationsLayout.Root] = DebugRelationsLayout.CaptionFor(CaptionSubject());
        b.Text[DebugRelationsLayout.SubjectSearchLabel] = "Search";
        b.Text[DebugRelationsLayout.TargetSearchLabel] = "Search targets";
        b.Text[DebugRelationsLayout.SubjectClearButton] = "CLEAR";
        b.Text[DebugRelationsLayout.TargetClearButton] = "CLEAR";
        b.Text[DebugRelationsLayout.SubjectsHead] = _selectedSubjects.Count > 1
            ? $"FACTION ({_selectedSubjects.Count.ToString(CultureInfo.InvariantCulture)} selected)"
            : "FACTION";
        b.Text[DebugRelationsLayout.TargetsHead] = TargetsHeading();
        b.Text[DebugRelationsLayout.AllLabel] = "All factions";
        b.Text[DebugRelationsLayout.ApplyAllButton] = "APPLY ALL";
        b.Text[DebugRelationsLayout.StatusText] = _status;
        b.Text[DebugRelationsLayout.HelpText] =
            "Shift-click or Ctrl-click to select multiple factions, Ctrl+A to select all. Drag a slider or type -100 to 100 and press Enter.";

        Enable(b, DebugRelationsLayout.SubjectClearButton, DebugRelationsLayout.SubjectClearAction,
            player.FaithfulScreens.GetText(DebugRelationsLayout.Screen, DebugRelationsLayout.SubjectSearchBox).Length > 0);
        Enable(b, DebugRelationsLayout.TargetClearButton, DebugRelationsLayout.TargetClearAction,
            player.FaithfulScreens.GetText(DebugRelationsLayout.Screen, DebugRelationsLayout.TargetSearchBox).Length > 0);
        Enable(b, DebugRelationsLayout.ApplyAllButton, DebugRelationsLayout.ApplyAllAction, validSubject);

        BindSubjects(b);
        BindTargets(b);
        BindAllBar();
    }

    /// <summary>
    /// Heading for the right column, showing visible vs total faction count when filtered.
    /// </summary>
    internal string TargetsHeading()
    {
        if (_totalTargets == 0) return "RELATIONS";
        return _targets.Length == _totalTargets
            ? $"RELATIONS ({_totalTargets.ToString(CultureInfo.InvariantCulture)})"
            : $"RELATIONS ({_targets.Length.ToString(CultureInfo.InvariantCulture)} of {_totalTargets.ToString(CultureInfo.InvariantCulture)})";
    }

    /// <summary>
    /// Binds the left Faithful subject list and its empty placeholder.
    /// </summary>
    void BindSubjects(UiBindings b)
    {
        if (_subjectsDirty)
        {
            _subjectsDirty = false;
            bool multi = _selectedSubjects.Count > 1;
            var rows = new List<UiListItem>(_subjectFactions.Length);
            for (int i = 0; i < _subjectFactions.Length; i++)
            {
                int f = _subjectFactions[i];
                string name = NameOf(f);
                string caption = f == _ownFaction ? $"{name} (yours)" : name;
                if (multi && _selectedSubjects.Contains(f)) caption = $"* {caption}";
                rows.Add(new(f.ToString(CultureInfo.InvariantCulture), caption));
            }

            _subjects = rows;
        }

        b.Lists[DebugRelationsLayout.SubjectsList] = _subjects;
        b.SelectedItems[DebugRelationsLayout.SubjectsList] = Array.IndexOf(_subjectFactions, _subject);
        if (_subjects.Count == 0) b.Text[DebugRelationsLayout.SubjectsEmpty] = "Nothing found";
        else b.Hidden.Add(DebugRelationsLayout.SubjectsEmpty);
    }

    /// <summary>
    /// Binds only the currently visible target faction rows (plus a small scroll buffer) in Faithful mode, hiding offscreen row panels so MyGUI
    /// skips laying out and painting hundreds of offscreen widgets.
    /// </summary>
    void BindTargets(UiBindings b)
    {
        if (!HasFactions || _targets.Length == 0)
        {
            b.Text[DebugRelationsLayout.TargetsEmpty] = !HasFactions ? "No world loaded" : "Nothing found";
            b.Hidden.Add(DebugRelationsLayout.TargetsView);
            return;
        }

        b.Hidden.Add(DebugRelationsLayout.TargetsEmpty);

        var screens = player.FaithfulScreens;
        float scale = player.UiScale;
        float rowHeight = DebugRelationsLayout.RowHeight * scale;
        float total = _targets.Length * rowHeight;
        b.Canvas[DebugRelationsLayout.TargetsView] = (0, total);

        float scrollY = screens.GetScroll(DebugRelationsLayout.Screen, DebugRelationsLayout.TargetsView);
        float viewH = _size.Y > 1f ? _size.Y * 0.676f : total;
        int first = Math.Max(0, (int)MathF.Floor(scrollY / rowHeight) - FaithfulRowBuffer);
        int last = Math.Min(_targets.Length, (int)MathF.Ceiling((scrollY + viewH) / rowHeight) + FaithfulRowBuffer);

        var focus = screens.Focus;
        for (int i = 0; i < _targets.Length; i++)
        {
            var w = _rowWidgets[i];
            if (i < first || i >= last)
            {
                b.Hidden.Add(w.Panel);
                continue;
            }

            int other = _targets[i];
            var rel = LiveRelation(other);
            bool sliding = _sliding.TryGetValue(i, out float preview);
            float shown = sliding ? preview : rel.Towards;
            bool mixed = !sliding && rel.Mixed;

            b.Text[w.Name] = NameOf(other);
            screens.SetScroll(DebugRelationsLayout.Screen, w.Bar,
                Math.Clamp(MathF.Round(shown) - DebugRelationsLayout.RelationMin, 0, DebugRelationsLayout.SliderRange - 1));

            bool typing = focus is { } f && f.Screen == DebugRelationsLayout.Screen && f.Widget == w.Value;
            if (!typing)
            {
                string boxText = sliding ? Format(shown) : !rel.Known ? "" : mixed ? "~" : Format(shown);
                screens.SetText(DebugRelationsLayout.Screen, w.Value, boxText);
            }

            b.Text[w.Info] = sliding
                ? StandingLabel(shown, shown)
                : !rel.Known
                    ? "Not synced"
                    : mixed
                        ? $"Mixed ({Format(rel.Min)}..{Format(rel.Max)})"
                        : StandingLabel(shown, rel.Back);
        }
    }

    /// <summary>
    /// Keeps the bottom Faithful "All factions" slider and number box in sync with <see cref="_allValue"/>.
    /// </summary>
    void BindAllBar()
    {
        var screens = player.FaithfulScreens;
        screens.SetScroll(DebugRelationsLayout.Screen, DebugRelationsLayout.AllBar,
            Math.Clamp(MathF.Round(_allValue) - DebugRelationsLayout.RelationMin, 0, DebugRelationsLayout.SliderRange - 1));

        bool typing = screens.Focus is { } f && f.Screen == DebugRelationsLayout.Screen && f.Widget == DebugRelationsLayout.AllValue;
        if (!typing) screens.SetText(DebugRelationsLayout.Screen, DebugRelationsLayout.AllValue, Format(_allValue));
    }

    /// <summary>
    /// Builds the cached widget-name table for <paramref name="count"/> target rows.
    /// </summary>
    static RowWidgets[] BuildRowWidgets(int count)
    {
        var result = new RowWidgets[count];
        for (int i = 0; i < count; i++)
        {
            string n = i.ToString(CultureInfo.InvariantCulture);
            result[i] = new(DebugRelationsLayout.RowPanelName + n, DebugRelationsLayout.RowNamePrefix + n,
                DebugRelationsLayout.RowBarPrefix + n, DebugRelationsLayout.RowValuePrefix + n, DebugRelationsLayout.RowInfoPrefix + n);
        }

        return result;
    }

    /// <summary>
    /// Human-readable standing label for a relation value, appending the reverse relation when asymmetric.
    /// </summary>
    internal static string StandingLabel(float towards, float back)
    {
        string standing = towards >= FactionRelations.AllyThreshold ? "Allied"
            : towards <= FactionRelations.HostileThreshold ? "Hostile"
            : "Neutral";
        return MathF.Abs(towards - back) > 0.5f ? $"{standing} (back {Format(back)})" : standing;
    }

    /// <summary>
    /// Enables or disables a Faithful button and binds its action when enabled.
    /// </summary>
    static void Enable(UiBindings b, string name, string action, bool on)
    {
        if (!on)
        {
            b.Disabled.Add(name);
            return;
        }

        b.Disabled.Remove(name);
        b.Actions[name] = action;
    }

    #endregion

    #region Events & Commands

    /// <summary>
    /// Handles Faithful widget events from the Faction relations window: searches, faction selection, sliders, number boxes and Apply All.
    /// </summary>
    internal void Action(MyGuiEvent e)
    {
        if (e.Action == "scroll")
        {
            if (e.Widget == DebugRelationsLayout.AllBar)
            {
                _allValue = SliderToRelation(e.Value);
                _allText = null;
                player.FaithfulScreens.SetText(DebugRelationsLayout.Screen, DebugRelationsLayout.AllValue, Format(_allValue));
                return;
            }

            if (IndexOf(e.Widget, DebugRelationsLayout.RowBarPrefix) is >= 0 and var bar && bar < _targets.Length)
            {
                _rowTexts.Remove(bar);
                _sliding[bar] = SliderToRelation(e.Value);
                return;
            }
        }

        if (e.Action == "text")
        {
            if (e.Widget == DebugRelationsLayout.SubjectSearchBox) { _subjectSearch.Type(e.Text); return; }
            if (e.Widget == DebugRelationsLayout.TargetSearchBox) { _targetSearch.Type(e.Text); return; }
            if (e.Widget == DebugRelationsLayout.AllValue) { OnAllTyped(e.Text); return; }
            if (IndexOf(e.Widget, DebugRelationsLayout.RowValuePrefix) is >= 0 and var typed && typed < _targets.Length)
            {
                OnRowTyped(typed, e.Text);
                return;
            }
        }

        if (e.Action == DebugRelationsLayout.RowSubmitAction
            && IndexOf(e.Widget, DebugRelationsLayout.RowValuePrefix) is >= 0 and var submitted && submitted < _targets.Length)
        {
            OnRowTyped(submitted, e.Text);
            CommitRowText(submitted);
            return;
        }

        if (e.Action == DebugRelationsLayout.AllSubmitAction && e.Widget == DebugRelationsLayout.AllValue)
        {
            OnAllTyped(e.Text);
            ApplyAll();
            return;
        }

        switch (e.Widget, e.Action)
        {
            case (DebugRelationsLayout.SubjectClearButton, DebugRelationsLayout.SubjectClearAction):
                ClearSubjectSearch();
                break;
            case (DebugRelationsLayout.TargetClearButton, DebugRelationsLayout.TargetClearAction):
                ClearTargetSearch();
                break;
            case (DebugRelationsLayout.SubjectsList, "select"):
                SelectSubject(e.Text);
                break;
            case (DebugRelationsLayout.ApplyAllButton, DebugRelationsLayout.ApplyAllAction):
                ApplyAll();
                break;
        }
    }

    /// <summary>
    /// Pointer release anywhere: commits any Faithful target row sliders that were dragged.
    /// </summary>
    internal void PointerUp()
    {
        if (_sliding.Count == 0) return;

        var moved = _sliding.ToArray();
        _sliding.Clear();
        if (!Shown || !HasValidSubject) return;

        foreach (var (row, value) in moved)
        {
            if ((uint)row < (uint)_targets.Length) SendRelation(_targets[row], value);
        }
    }

    /// <summary>
    /// Clears the subject search box and refreshes the subject list at once.
    /// </summary>
    void ClearSubjectSearch()
    {
        _subjectSearch.Clear();
        _subjectQuery = "";
        player.FaithfulScreens.SetText(DebugRelationsLayout.Screen, DebugRelationsLayout.SubjectSearchBox, "");
        if (HasFactions) RebuildSubjects();
    }

    /// <summary>
    /// Clears the target search box and refreshes the target rows at once.
    /// </summary>
    void ClearTargetSearch()
    {
        _targetSearch.Clear();
        _targetQuery = "";
        player.FaithfulScreens.SetText(DebugRelationsLayout.Screen, DebugRelationsLayout.TargetSearchBox, "");
        if (HasFactions) RebuildTargets(resetScroll: true);
    }

    /// <summary>
    /// Selects subject faction(s) from Faithful <see cref="DebugRelationsLayout.SubjectsList"/> using current Shift/Ctrl modifiers.
    /// </summary>
    void SelectSubject(string id)
    {
        if (!int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out int picked)) return;

        bool shift = player.HeldModifiers.HasFlag(KeyModifiers.Shift) || player.SlowModifier;
        bool ctrl = player.HeldModifiers.HasFlag(KeyModifiers.Ctrl) || player.CtrlHeld;
        ClickSubject(picked, shift, ctrl);
    }

    /// <summary>
    /// Filters typed characters in a Faithful row's number box to a signed number and stores it until Enter or blur.
    /// </summary>
    void OnRowTyped(int row, string text)
    {
        string clean = SanitizeNumber(text);
        _rowTexts[row] = clean;
        if (clean != text)
            player.FaithfulScreens.SetText(DebugRelationsLayout.Screen, DebugRelationsLayout.RowValuePrefix + row, clean);
    }

    /// <summary>
    /// Parses and sends the uncommitted text in Faithful row <paramref name="row"/>'s number box, if valid.
    /// </summary>
    void CommitRowText(int row)
    {
        if (!_rowTexts.Remove(row, out var raw) || raw.Length == 0) return;
        if (!HasValidSubject || (uint)row >= (uint)_targets.Length) return;

        if (!TryParseRelation(raw, out float value))
        {
            _status = "Type a relation from -100 to 100.";
            return;
        }

        SendRelation(_targets[row], value);
    }

    /// <summary>
    /// Filters typed characters in the Faithful "All factions" box and updates <see cref="_allValue"/> live when parseable.
    /// </summary>
    void OnAllTyped(string text)
    {
        string clean = SanitizeNumber(text);
        _allText = clean;
        if (clean != text)
            player.FaithfulScreens.SetText(DebugRelationsLayout.Screen, DebugRelationsLayout.AllValue, clean);
        if (TryParseRelation(clean, out float value)) _allValue = value;
    }

    /// <summary>
    /// Normalizes the Faithful "All factions" box when it loses focus.
    /// </summary>
    void NormalizeAllText()
    {
        if (_allText is { Length: > 0 } raw && TryParseRelation(raw, out float value)) _allValue = value;
        _allText = null;
        player.FaithfulScreens.SetText(DebugRelationsLayout.Screen, DebugRelationsLayout.AllValue, Format(_allValue));
    }

    /// <summary>
    /// Applies <see cref="_allValue"/> to every other faction for the selected subject(s).
    /// </summary>
    internal void ApplyAll()
    {
        if (!HasValidSubject) return;
        if (_allText is { Length: > 0 } raw)
        {
            if (!TryParseRelation(raw, out float parsed))
            {
                _status = "Type a relation from -100 to 100.";
                return;
            }

            _allValue = parsed;
            _allText = null;
        }

        _rowTexts.Clear();
        SendRelation(other: null, _allValue);
    }

    /// <summary>
    /// Enqueues <see cref="DebugSetRelation"/> for each selected subject and <paramref name="other"/> (null for all factions), stepping once if
    /// paused so the window reflects the change immediately.
    /// </summary>
    internal void SendRelation(int? other, float value)
    {
        if (!HasValidSubject) return;

        float clamped = Math.Clamp(value, DebugRelationsLayout.RelationMin, DebugRelationsLayout.RelationMax);
        long tick = player.Session.CommandTick;
        int replicaCount = LocalRelations is null ? player.Session.CurrentSnapshot.FactionDirectory.Count : 0;

        foreach (int subj in _selectedSubjects)
        {
            if (other is { } target && subj == target) continue;

            player.Session.Enqueue(new DebugSetRelation(subj, other, clamped) { Tick = tick });
            if (LocalRelations is null) RecordReplicaSent(subj, other, clamped, replicaCount);
        }

        string who = _selectedSubjects.Count == 1
            ? NameOf(_subject)
            : $"{_selectedSubjects.Count.ToString(CultureInfo.InvariantCulture)} factions";
        string whom = other is { } targetName ? NameOf(targetName) : "every faction";
        _status = $"{who} and {whom}: {Format(clamped)}";
        DebugWindowParts.ApplyWhilePaused(player.Session);
    }

    /// <summary>
    /// Records a relation value sent on a multiplayer replica so non-viewer pairs reflect the edit locally.
    /// </summary>
    void RecordReplicaSent(int subj, int? other, float clamped, int factionCount)
    {
        if (other is { } target)
        {
            _replicaSent[subj < target ? (subj, target) : (target, subj)] = clamped;
            return;
        }

        for (int t = 0; t < factionCount; t++)
        {
            if (t != subj) _replicaSent[subj < t ? (subj, t) : (t, subj)] = clamped;
        }
    }

    /// <summary>
    /// Maps a Faithful slider position (0..200) to a relation value (-100..100).
    /// </summary>
    static float SliderToRelation(float sliderPos) =>
        Math.Clamp(MathF.Round(sliderPos) + DebugRelationsLayout.RelationMin, DebugRelationsLayout.RelationMin, DebugRelationsLayout.RelationMax);

    /// <summary>
    /// Keeps an optional leading minus sign, ASCII digits and at most one decimal point.
    /// </summary>
    internal static string SanitizeNumber(string text)
    {
        Span<char> buf = stackalloc char[Math.Min(text.Length, 16)];
        int len = 0;
        bool dot = false;
        for (int i = 0; i < text.Length && len < buf.Length; i++)
        {
            char c = text[i];
            if (char.IsAsciiDigit(c)) buf[len++] = c;
            else if (c == '-' && len == 0) buf[len++] = c;
            else if (c == '.' && !dot) { buf[len++] = c; dot = true; }
        }

        return new string(buf[..len]);
    }

    /// <summary>
    /// Parses a finite number and clamps it to -100..100.
    /// </summary>
    internal static bool TryParseRelation(string text, out float value)
    {
        if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || !float.IsFinite(value))
            return false;
        value = Math.Clamp(value, DebugRelationsLayout.RelationMin, DebugRelationsLayout.RelationMax);
        return true;
    }

    /// <summary>
    /// Parses the non-negative suffix index from a widget name with prefix <paramref name="prefix"/>, or -1 if it does not match.
    /// </summary>
    static int IndexOf(string name, string prefix) =>
        name.StartsWith(prefix, StringComparison.Ordinal)
        && int.TryParse(name.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int n)
            ? n
            : -1;

    #endregion
}
