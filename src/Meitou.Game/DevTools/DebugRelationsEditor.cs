using System.Globalization;
using System.Numerics;
using Meitou.Data.Gameplay;
using Meitou.Data.Ui;
using Meitou.Game.Host;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Factions;

namespace Meitou.Game.DevTools;

/// <summary>
/// The debug menu's Faction relations window (docs/game/ui-input.md "Faction relations window"): a non-modal window of the game's own window system
/// (<see cref="MyGuiScreenHost"/>), standing above the squad bar. Lists all real factions on the left (defaulting to the player's own) and every
/// other faction on the right with a -100 to 100 slider and number box per row, both searchable, plus an "All factions" bulk slider along the bottom.
/// Slider drags apply on pointer release and typed numbers on Enter or focus loss (<see cref="DebugSetRelation"/>). Layout:
/// <see cref="DebugRelationsLayout"/>.
/// </summary>
sealed class DebugRelationsEditor(PlayerInterface player)
{
    #region State

    /// <summary>
    /// Debounce delay (seconds) after the last search keystroke.
    /// </summary>
    const double SearchDelay = 0.25;

    /// <summary>
    /// Minimum window height in layout pixels when the squad bar leaves less room.
    /// </summary>
    const float MinHeight = 380;

    /// <summary>
    /// Debounced search boxes for the subject factions list and the target factions scroll view.
    /// </summary>
    readonly DebouncedText _subjectSearch = new(SearchDelay), _targetSearch = new(SearchDelay);

    /// <summary>
    /// Window origin and size in pixels, computed on <see cref="Open"/>.
    /// </summary>
    Vector2 _origin, _size;

    /// <summary>
    /// Filtered subject list items for <see cref="DebugRelationsLayout.SubjectsList"/>.
    /// </summary>
    List<UiListItem> _subjects = [];

    /// <summary>
    /// Filtered target faction indices shown as rows inside <see cref="DebugRelationsLayout.TargetsView"/>.
    /// </summary>
    int[] _targets = [];

    /// <summary>
    /// Total number of other real factions for the currently selected subject (before target search filtering).
    /// </summary>
    int _totalTargets;

    /// <summary>
    /// Currently selected subject faction index (<c>-1</c> before first open; defaults to the viewer's faction).
    /// </summary>
    int _subject = -1;

    /// <summary>
    /// Row sliders currently being dragged (row index to preview relation in -100..100); sent on <see cref="PointerUp"/>.
    /// </summary>
    readonly Dictionary<int, float> _sliding = [];

    /// <summary>
    /// Uncommitted text typed into a row's number box while it has focus (row index to raw text).
    /// </summary>
    readonly Dictionary<int, string> _rowTexts = [];

    /// <summary>
    /// Current value of the bottom "All factions" slider/box (-100..100), and its uncommitted typed text while focused.
    /// </summary>
    float _allValue;
    string? _allText;

    /// <summary>
    /// Last focused widget observed in <see cref="Sync"/>, used to apply a row's number box on focus loss.
    /// </summary>
    (string Screen, string Widget)? _lastFocus;

    /// <summary>
    /// Last <see cref="WorldSnapshot.FactionsRevision"/> observed, so faction renames refresh the lists.
    /// </summary>
    long _seenFactionsRev = -1;

    /// <summary>
    /// Cached widget names for each built target row, avoiding per-frame string concatenations in <see cref="BindTargets"/>.
    /// </summary>
    readonly record struct RowWidgets(string Panel, string Name, string Bar, string Value, string Info);

    /// <summary>
    /// Per-row widget names for the currently built layout.
    /// </summary>
    RowWidgets[] _rowWidgets = [];

    /// <summary>
    /// Number of target rows currently built into the registered layout.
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
    bool HasFactions => LocalRelations is not null || player.Session.CurrentSnapshot.FactionDirectory.Count > 0;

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
        _sliding.Clear();
        _rowTexts.Clear();
        _allText = null;
        _status = "";
        _lastFocus = null;

        int own = OwnFaction();
        if (!HasLocalSubject(_subject)) _subject = own;

        RebuildSubjects();
        RebuildTargets(resetScroll: true);

        screens.SetText(DebugRelationsLayout.Screen, DebugRelationsLayout.SubjectSearchBox, "");
        screens.SetText(DebugRelationsLayout.Screen, DebugRelationsLayout.TargetSearchBox, "");
        screens.SetText(DebugRelationsLayout.Screen, DebugRelationsLayout.AllValue, Format(_allValue));

        (_origin, _size) = DebugWindowParts.AboveSquadBar(player, DebugRelationsLayout.WindowWidth, DebugRelationsLayout.WindowHeight, MinHeight);
        screens.Open(DebugRelationsLayout.Screen);
        screens.SetOffset(DebugRelationsLayout.Screen, Vector2.Zero);
    }

    /// <summary>
    /// Per-frame sync while open: commits any blurred number box, refreshes on faction renames, and applies debounced searches.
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

        CheckFocus();

        if (!HasFactions) return;

        long rev = player.Session.CurrentSnapshot.FactionsRevision;
        if (rev != _seenFactionsRev)
        {
            RebuildSubjects();
            RebuildTargets(resetScroll: false);
            return;
        }

        if (_subjectSearch.Settle()) RebuildSubjects();
        if (_targetSearch.Settle()) RebuildTargets(resetScroll: true);
    }

    /// <summary>
    /// Detects when keyboard focus leaves a row's number box (or the "All factions" box) and commits its typed value.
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

    #region Lists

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
    /// Rebuilds the left-column subject factions list from the local relations table (or the replica's faction directory) and the settled subject
    /// search, putting the viewer's own faction first.
    /// </summary>
    void RebuildSubjects()
    {
        _seenFactionsRev = player.Session.CurrentSnapshot.FactionsRevision;
        int own = OwnFaction();
        string query = _subjectSearch.Settled;
        int[] listed = LocalRelations is { } relations
            ? ListedFactions(relations, own, NameOf)
            : ListedReplicaSubjects(player.Session.CurrentSnapshot.FactionDirectory, own, NameOf);

        var rows = new List<UiListItem>(listed.Length);
        foreach (int f in listed)
        {
            string name = NameOf(f);
            if (query.Length > 0 && !name.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            string caption = f == own ? $"{name} (yours)" : name;
            rows.Add(new(f.ToString(CultureInfo.InvariantCulture), caption));
        }

        _subjects = rows;
        if (!HasLocalSubject(_subject) && listed.Length > 0) _subject = listed[0];
        var screens = player.FaithfulScreens;
        if (screens.IsRegistered(DebugRelationsLayout.Screen))
        {
            screens.ClearSelection(DebugRelationsLayout.Screen, DebugRelationsLayout.SubjectsList);
            screens.SetScroll(DebugRelationsLayout.Screen, DebugRelationsLayout.SubjectsList, 0);
        }
    }

    /// <summary>
    /// Rebuilds the right-column target faction rows for <see cref="_subject"/> and the settled target search, replacing the screen layout if the row
    /// count changed.
    /// </summary>
    void RebuildTargets(bool resetScroll)
    {
        _sliding.Clear();
        _rowTexts.Clear();

        if (!HasLocalSubject(_subject))
        {
            _targets = [];
            _totalTargets = 0;
        }
        else
        {
            string query = _targetSearch.Settled;
            int[] allOthers = LocalRelations is { } relations
                ? [.. ListedFactions(relations, -1, NameOf).Where(f => f != _subject)]
                : ListedReplicaFactions(player.Session.CurrentSnapshot.FactionDirectory, _subject, NameOf);
            _totalTargets = allOthers.Length;
            _targets = query.Length == 0
                ? allOthers
                : [.. allOthers.Where(f => NameOf(f).Contains(query, StringComparison.OrdinalIgnoreCase))];
        }

        var screens = player.FaithfulScreens;
        if (!screens.IsRegistered(DebugRelationsLayout.Screen) || _builtRowCount != _targets.Length)
        {
            var layout = DebugRelationsLayout.Build(_targets.Length);
            if (screens.IsRegistered(DebugRelationsLayout.Screen)) screens.Replace(DebugRelationsLayout.Screen, layout);
            else screens.Register(DebugRelationsLayout.Screen, layout);
            _builtRowCount = _targets.Length;
            _rowWidgets = BuildRowWidgets(_targets.Length);
        }

        if (resetScroll) screens.SetScroll(DebugRelationsLayout.Screen, DebugRelationsLayout.TargetsView, 0);
    }

    /// <summary>
    /// Lists all real factions from a replica's <see cref="WorldSnapshot.FactionDirectory"/> with <paramref name="first"/> at the head and the rest
    /// sorted by <paramref name="name"/>.
    /// </summary>
    static int[] ListedReplicaSubjects(IReadOnlyList<FactionEntry> dir, int first, Func<int, string> name)
    {
        return [.. Enumerable.Range(0, dir.Count)
            .Where(i => i == first || (!dir[i].NotReal && dir[i].Id != "GENERATION_TEMPLATE_FACTION"))
            .OrderBy(i => i != first)
            .ThenBy(name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Lists all real factions other than <paramref name="exclude"/> from a replica's <see cref="WorldSnapshot.FactionDirectory"/>, sorted by
    /// <paramref name="name"/>.
    /// </summary>
    static int[] ListedReplicaFactions(IReadOnlyList<FactionEntry> dir, int exclude, Func<int, string> name)
    {
        return [.. Enumerable.Range(0, dir.Count)
            .Where(i => i != exclude && !dir[i].NotReal && dir[i].Id != "GENERATION_TEMPLATE_FACTION")
            .OrderBy(name, StringComparer.OrdinalIgnoreCase)];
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
    /// Faction <paramref name="faction"/>'s shown name: a human faction's rename if present, else the game data or directory name.
    /// </summary>
    string NameOf(int faction)
    {
        if (player.FactionName?.Invoke(faction) is { Length: > 0 } renamed) return renamed;
        if (LocalRelations is { } relations && relations.Knows(faction)) return relations.Record(faction).Name;
        var dir = player.Session.CurrentSnapshot.FactionDirectory;
        return (uint)faction < (uint)dir.Count ? dir[faction].Name : "";
    }

    /// <summary>
    /// Reads the live relation pair (towards, back) between <see cref="_subject"/> and <paramref name="other"/>, and whether the value is known
    /// (on a multiplayer replica, only the viewer's own faction standings are replicated; other pairs show values sent in this session).
    /// </summary>
    (float Towards, float Back, bool Known) LiveRelation(int other)
    {
        if (LocalRelations is { } relations) return (relations.Get(_subject, other), relations.Get(other, _subject), true);
        int own = OwnFaction();
        if (_subject == own)
        {
            float standing = player.StandingTo(other).Value;
            return (standing, standing, true);
        }
        if (other == own)
        {
            float standing = player.StandingTo(_subject).Value;
            return (standing, standing, true);
        }
        var snapshot = player.Session.CurrentSnapshot;
        if (ReplicaHumanRelation(snapshot, _subject, other) is { } humanRelation)
            return (humanRelation, humanRelation, true);

        var key = _subject < other ? (_subject, other) : (other, _subject);
        return _replicaSent.TryGetValue(key, out float sent) ? (sent, sent, true) : (0f, 0f, false);
    }

    /// <summary>
    /// Live relation between two human factions read from the replica's replicated treaties and coalitions; null when either faction is not human.
    /// </summary>
    static float? ReplicaHumanRelation(WorldSnapshot snapshot, int a, int b)
    {
        bool humanA = false, humanB = false;
        foreach (var h in snapshot.HumanFactions)
        {
            if (h.Index == a) humanA = true;
            if (h.Index == b) humanB = true;
        }
        if (!humanA || !humanB) return null;

        int lo = Math.Min(a, b), hi = Math.Max(a, b);
        foreach (var t in snapshot.Treaties)
        {
            if (t.First != lo || t.Second != hi) continue;
            if (t.Treaty == FactionTreaty.War) return -100f;
            if (t.Treaty == FactionTreaty.Allied) return 100f;
        }

        foreach (var c in snapshot.Coalitions)
        {
            if (c.Members.Contains(a) && c.Members.Contains(b)) return 100f;
        }

        return 0f;
    }

    /// <summary>
    /// Formats a relation number for display in boxes and status text.
    /// </summary>
    static string Format(float value) => value.ToString("0.#", CultureInfo.InvariantCulture);

    #endregion

    #region Bindings

    /// <summary>
    /// Binds the window's geometry, search bars, subject list, target relation rows and bottom bulk controls.
    /// </summary>
    internal void Bind(UiBindings b)
    {
        float scale = player.UiScale;
        b.TemplateScale = scale;
        b.WindowPosition = _origin;
        b.Positions[DebugRelationsLayout.Root] = new(0, 0, _size.X, _size.Y);

        bool validSubject = HasLocalSubject(_subject);
        string subjectName = validSubject ? NameOf(_subject) : "";
        b.Text[DebugRelationsLayout.Root] = DebugRelationsLayout.CaptionFor(subjectName);
        b.Text[DebugRelationsLayout.SubjectSearchLabel] = "Search";
        b.Text[DebugRelationsLayout.TargetSearchLabel] = "Search targets";
        b.Text[DebugRelationsLayout.SubjectClearButton] = "CLEAR";
        b.Text[DebugRelationsLayout.TargetClearButton] = "CLEAR";
        b.Text[DebugRelationsLayout.SubjectsHead] = "FACTION";
        b.Text[DebugRelationsLayout.TargetsHead] = TargetsHeading();
        b.Text[DebugRelationsLayout.AllLabel] = "All factions";
        b.Text[DebugRelationsLayout.ApplyAllButton] = "APPLY ALL";
        b.Text[DebugRelationsLayout.StatusText] = _status;
        b.Text[DebugRelationsLayout.HelpText] =
            "Drag a slider or type -100 to 100 and press Enter to set both ways. Use All factions to set every relation at once.";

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
    string TargetsHeading()
    {
        if (_totalTargets == 0) return "RELATIONS";
        return _targets.Length == _totalTargets
            ? $"RELATIONS ({_totalTargets.ToString(CultureInfo.InvariantCulture)})"
            : $"RELATIONS ({_targets.Length.ToString(CultureInfo.InvariantCulture)} of {_totalTargets.ToString(CultureInfo.InvariantCulture)})";
    }

    /// <summary>
    /// Binds the left subject list and its empty placeholder.
    /// </summary>
    void BindSubjects(UiBindings b)
    {
        b.Lists[DebugRelationsLayout.SubjectsList] = _subjects;
        b.SelectedItems[DebugRelationsLayout.SubjectsList] = _subjects.FindIndex(r => r.Id == _subject.ToString(CultureInfo.InvariantCulture));
        if (_subjects.Count == 0) b.Text[DebugRelationsLayout.SubjectsEmpty] = "Nothing found";
        else b.Hidden.Add(DebugRelationsLayout.SubjectsEmpty);
    }

    /// <summary>
    /// Binds each visible target faction row's name, slider, number box and standing label, and stacks them inside the scroll view.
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
        var layout = screens.Layout(DebugRelationsLayout.Screen);
        float scale = player.UiScale;
        float rowHeight = DebugRelationsLayout.RowHeight * scale;
        float total = _targets.Length * rowHeight;
        b.Canvas[DebugRelationsLayout.TargetsView] = (0, total);

        var focus = screens.Focus;
        for (int i = 0; i < _targets.Length; i++)
        {
            int other = _targets[i];
            var w = _rowWidgets[i];

            var (live, back, known) = LiveRelation(other);
            bool sliding = _sliding.TryGetValue(i, out float preview);
            float shown = sliding ? preview : live;

            b.Text[w.Name] = NameOf(other);
            screens.SetScroll(DebugRelationsLayout.Screen, w.Bar,
                Math.Clamp(MathF.Round(shown) - DebugRelationsLayout.RelationMin, 0, DebugRelationsLayout.SliderRange - 1));

            bool typing = focus is { } f && f.Screen == DebugRelationsLayout.Screen && f.Widget == w.Value;
            if (!typing) screens.SetText(DebugRelationsLayout.Screen, w.Value, known || sliding ? Format(shown) : "");

            b.Text[w.Info] = known || sliding ? StandingLabel(shown, sliding ? shown : back) : "Not synced";

            if (layout.Find(w.Panel) is { } panel)
                b.RelativePositions[panel] = new(0, i * rowHeight / total, 1f, rowHeight / total);
        }
    }

    /// <summary>
    /// Keeps the bottom "All factions" slider and number box in sync with <see cref="_allValue"/>.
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
    static string StandingLabel(float towards, float back)
    {
        string standing = towards >= FactionRelations.AllyThreshold ? "Allied"
            : towards <= FactionRelations.HostileThreshold ? "Hostile"
            : "Neutral";
        return MathF.Abs(towards - back) > 0.5f ? $"{standing} (back {Format(back)})" : standing;
    }

    /// <summary>
    /// Enables or disables a button and binds its action when enabled.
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

    #region Events

    /// <summary>
    /// Handles widget events from the Faction relations window: searches, faction selection, sliders, number boxes and Apply All.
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
    /// Pointer release anywhere: commits any target row sliders that were dragged.
    /// </summary>
    internal void PointerUp()
    {
        if (_sliding.Count == 0) return;

        var moved = _sliding.ToArray();
        _sliding.Clear();
        if (!Shown || !HasLocalSubject(_subject)) return;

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
        player.FaithfulScreens.SetText(DebugRelationsLayout.Screen, DebugRelationsLayout.SubjectSearchBox, "");
        if (HasFactions) RebuildSubjects();
    }

    /// <summary>
    /// Clears the target search box and refreshes the target rows at once.
    /// </summary>
    void ClearTargetSearch()
    {
        _targetSearch.Clear();
        player.FaithfulScreens.SetText(DebugRelationsLayout.Screen, DebugRelationsLayout.TargetSearchBox, "");
        if (HasFactions) RebuildTargets(resetScroll: true);
    }

    /// <summary>
    /// Selects a new subject faction from <see cref="DebugRelationsLayout.SubjectsList"/> and rebuilds the target rows.
    /// </summary>
    void SelectSubject(string id)
    {
        if (!int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out int picked)) return;
        if (picked == _subject || !HasLocalSubject(picked)) return;

        _subject = picked;
        RebuildTargets(resetScroll: true);
    }

    /// <summary>
    /// Filters typed characters in a row's number box to a signed number and stores it until Enter or blur.
    /// </summary>
    void OnRowTyped(int row, string text)
    {
        string clean = SanitizeNumber(text);
        _rowTexts[row] = clean;
        if (clean != text)
            player.FaithfulScreens.SetText(DebugRelationsLayout.Screen, DebugRelationsLayout.RowValuePrefix + row, clean);
    }

    /// <summary>
    /// Parses and sends the uncommitted text in row <paramref name="row"/>'s number box, if valid.
    /// </summary>
    void CommitRowText(int row)
    {
        if (!_rowTexts.Remove(row, out var raw) || raw.Length == 0) return;
        if (!HasLocalSubject(_subject) || (uint)row >= (uint)_targets.Length) return;

        if (!TryParseRelation(raw, out float value))
        {
            _status = "Type a relation from -100 to 100.";
            return;
        }

        SendRelation(_targets[row], value);
    }

    /// <summary>
    /// Filters typed characters in the "All factions" box and updates <see cref="_allValue"/> live when parseable.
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
    /// Normalizes the "All factions" box when it loses focus.
    /// </summary>
    void NormalizeAllText()
    {
        if (_allText is { Length: > 0 } raw && TryParseRelation(raw, out float value)) _allValue = value;
        _allText = null;
        player.FaithfulScreens.SetText(DebugRelationsLayout.Screen, DebugRelationsLayout.AllValue, Format(_allValue));
    }

    /// <summary>
    /// Applies <see cref="_allValue"/> to every other faction for the selected subject.
    /// </summary>
    void ApplyAll()
    {
        if (!HasLocalSubject(_subject)) return;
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
    /// Enqueues <see cref="DebugSetRelation"/> for <see cref="_subject"/> and <paramref name="other"/> (null for all factions), stepping once if
    /// paused so the window reflects the change immediately.
    /// </summary>
    void SendRelation(int? other, float value)
    {
        float clamped = Math.Clamp(value, DebugRelationsLayout.RelationMin, DebugRelationsLayout.RelationMax);
        player.Session.Enqueue(new DebugSetRelation(_subject, other, clamped) { Tick = player.Session.CommandTick });
        if (LocalRelations is null)
        {
            if (other is { } target)
                _replicaSent[_subject < target ? (_subject, target) : (target, _subject)] = clamped;
            else
            {
                int count = player.Session.CurrentSnapshot.FactionDirectory.Count;
                for (int t = 0; t < count; t++)
                {
                    if (t != _subject) _replicaSent[_subject < t ? (_subject, t) : (t, _subject)] = clamped;
                }
            }
        }
        string whom = other is { } targetName ? NameOf(targetName) : "every faction";
        _status = $"{NameOf(_subject)} and {whom}: {Format(clamped)}";
        DebugWindowParts.ApplyWhilePaused(player.Session);
    }

    /// <summary>
    /// Maps a slider position (0..200) to a relation value (-100..100).
    /// </summary>
    static float SliderToRelation(float sliderPos) =>
        Math.Clamp(MathF.Round(sliderPos) + DebugRelationsLayout.RelationMin, DebugRelationsLayout.RelationMin, DebugRelationsLayout.RelationMax);

    /// <summary>
    /// Keeps an optional leading minus sign, ASCII digits and at most one decimal point.
    /// </summary>
    static string SanitizeNumber(string text)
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
    static bool TryParseRelation(string text, out float value)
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
