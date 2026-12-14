using System.Globalization;
using System.Numerics;
using System.Text;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Ui;
using Meitou.Game.Host;
using Meitou.Game.Title;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;

namespace Meitou.Game.DevTools;

/// <summary>
/// Admin-friendly F10 debug window for unlocking and forgetting technologies for the viewer's faction or any other player faction in the session
/// (<see cref="DebugResearch"/>). Includes player faction selection, category and unlocked/locked filters, debounced search, per-technology Unlock
/// and Forget controls, and confirmation-guarded Unlock All and Reset All buttons. Layout: <see cref="DebugResearchLayout"/>.
/// </summary>
sealed class DebugResearchWindow(PlayerInterface player)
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
    /// Category list sentinel id and caption for showing all categories.
    /// </summary>
    const string AllCategoriesId = "*", AllCategoriesCaption = "--- ALL TECHS ---";

    /// <summary>
    /// Fallback category name for RESEARCH records with an empty <c>category</c> field.
    /// </summary>
    const string UncategorisedName = "Other";

    /// <summary>
    /// Status filter applied to the technologies list.
    /// </summary>
    enum StatusFilter : byte
    {
        /// <summary>
        /// Show every technology regardless of unlock state.
        /// </summary>
        All,

        /// <summary>
        /// Show only technologies with at least one completed repetition.
        /// </summary>
        Unlocked,

        /// <summary>
        /// Show only technologies that still have unfinished repetitions.
        /// </summary>
        Locked,
    }

    /// <summary>
    /// Debounced search box state.
    /// </summary>
    readonly DebouncedText _search = new(SearchDelay);

    /// <summary>
    /// Window origin and size in pixels, computed on <see cref="Open"/>.
    /// </summary>
    Vector2 _origin, _size;

    /// <summary>
    /// Cached catalog of all RESEARCH records from <see cref="_catalogDb"/>, sorted by tech level then name.
    /// </summary>
    GameDatabase? _catalogDb;

    /// <summary>
    /// All parsed RESEARCH entries in display order.
    /// </summary>
    List<ResearchData> _allTechs = [];

    /// <summary>
    /// Bound list rows for player factions, categories, and filtered technologies.
    /// </summary>
    List<UiListItem> _factions = [], _categories = [], _techs = [];

    /// <summary>
    /// Selected human faction index (<c>-1</c> before first open; defaults to the viewer's own faction).
    /// </summary>
    int _faction = -1;

    /// <summary>
    /// Selected category id (<see cref="AllCategoriesId"/> or a category name).
    /// </summary>
    string _category = AllCategoriesId;

    /// <summary>
    /// Selected RESEARCH record id, or null when none is selected.
    /// </summary>
    string? _selectedTech;

    /// <summary>
    /// Active unlocked/locked filter.
    /// </summary>
    StatusFilter _filter = StatusFilter.All;

    /// <summary>
    /// Last factions revision and research version observed, used to keep lists fresh after edits or clan changes.
    /// </summary>
    long _seenFactionsRev = -1, _seenResearchRev = -1;

    /// <summary>
    /// Last status message shown in the bottom bar.
    /// </summary>
    string _status = "";

    /// <summary>
    /// Whether the Research cheat window is currently open.
    /// </summary>
    internal bool Shown => player.FaithfulScreens.IsRegistered(DebugResearchLayout.Screen)
        && player.FaithfulScreens.IsOpen(DebugResearchLayout.Screen);

    /// <summary>
    /// Loaded game database (available on both local host and remote replica clients).
    /// </summary>
    GameDatabase? Database => player.GameDb?.Invoke() ?? player.PopulationOf?.Invoke()?.Db;

    #endregion

    #region Lifetime

    /// <summary>
    /// Opens the Research cheat window above the squad bar, defaulting to the viewer's own faction if no valid faction is selected.
    /// </summary>
    internal void Open()
    {
        var screens = player.FaithfulScreens;
        if (!screens.IsRegistered(DebugResearchLayout.Screen)) screens.Register(DebugResearchLayout.Screen, DebugResearchLayout.Build());

        _search.Clear();
        _status = "";
        screens.SetText(DebugResearchLayout.Screen, DebugResearchLayout.SearchBox, "");
        EnsureCatalog();
        RebuildFactions();
        RebuildTechs();
        (_origin, _size) = DebugWindowParts.AboveSquadBar(player, DebugResearchLayout.WindowWidth, DebugResearchLayout.WindowHeight, MinHeight);
        screens.Open(DebugResearchLayout.Screen);
        screens.SetOffset(DebugResearchLayout.Screen, Vector2.Zero);
    }

    /// <summary>
    /// Per-frame sync while open: applies settled search input and refreshes faction/tech lists when the simulation updates.
    /// </summary>
    internal void Sync()
    {
        if (!Shown) return;

        bool dirty = _search.Settle();
        EnsureCatalog();

        var snap = player.Session.CurrentSnapshot;
        if (snap.FactionsRevision != _seenFactionsRev)
        {
            RebuildFactions();
            dirty = true;
        }

        long researchRev = CurrentResearchVersion(snap);
        if (researchRev != _seenResearchRev)
        {
            _seenResearchRev = researchRev;
            dirty = true;
        }

        if (dirty) RebuildTechs();
    }

    #endregion

    #region Catalog and lists

    /// <summary>
    /// Loads all RESEARCH records and builds the sorted category list whenever the loaded <see cref="GameDatabase"/> changes.
    /// </summary>
    void EnsureCatalog()
    {
        var db = Database;
        if (ReferenceEquals(db, _catalogDb)) return;

        _catalogDb = db;
        if (db is null)
        {
            _allTechs = [];
            _categories = [new(AllCategoriesId, AllCategoriesCaption)];
            return;
        }

        _allTechs =
        [
            .. ResearchData.LoadAll(db)
                .OrderBy(static r => r.Level)
                .ThenBy(static r => r.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(static r => r.Id, StringComparer.Ordinal),
        ];

        var cats = _allTechs
            .Select(CategoryOf)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static c => c, StringComparer.OrdinalIgnoreCase);
        _categories = [new(AllCategoriesId, AllCategoriesCaption), .. cats.Select(static c => new UiListItem(c, c))];
    }

    /// <summary>
    /// Rebuilds the player factions list from <see cref="WorldSnapshot.HumanFactions"/> and ensures <see cref="_faction"/> points to an active one.
    /// </summary>
    void RebuildFactions()
    {
        var snap = player.Session.CurrentSnapshot;
        _seenFactionsRev = snap.FactionsRevision;
        int own = snap.Viewer.Faction;

        var rows = new List<UiListItem>();
        bool selectedValid = false;
        foreach (var hf in snap.HumanFactions)
        {
            string label = FormatFactionLabel(snap, hf, own);
            rows.Add(new(hf.Index.ToString(CultureInfo.InvariantCulture), label));
            if (hf.Index == _faction) selectedValid = true;
        }

        if (rows.Count == 0 && own >= 0)
        {
            string ownName = FactionDisplayName(own);
            rows.Add(new(own.ToString(CultureInfo.InvariantCulture), $"{ownName} (You)"));
            if (own == _faction) selectedValid = true;
        }

        _factions = rows;
        if (!selectedValid)
            _faction = own >= 0 ? own : (snap.HumanFactions.Count > 0 ? snap.HumanFactions[0].Index : -1);
    }

    /// <summary>
    /// Formats a human faction entry for the left-hand faction picker, tagging the viewer's own faction with <c>(You)</c>.
    /// </summary>
    string FormatFactionLabel(WorldSnapshot snap, HumanFactionView hf, int ownFaction)
    {
        string name = !string.IsNullOrEmpty(hf.Name) ? hf.Name : FactionDisplayName(hf.Index);
        return hf.Index == ownFaction ? $"{name} (You)" : name;
    }

    /// <summary>
    /// Resolves a readable display name for faction <paramref name="index"/>.
    /// </summary>
    string FactionDisplayName(int index)
    {
        string? name = player.FactionName?.Invoke(index);
        return !string.IsNullOrEmpty(name) ? name : $"Faction {index}";
    }

    /// <summary>
    /// Rebuilds the filtered technologies list for the selected faction, category, search query, and status filter.
    /// </summary>
    void RebuildTechs()
    {
        var snap = player.Session.CurrentSnapshot;
        _seenResearchRev = CurrentResearchVersion(snap);
        var (counts, known) = ReadFactionCounts(snap, _faction);
        string query = _search.Settled;

        var rows = new List<UiListItem>();
        foreach (var tech in _allTechs)
        {
            if (_category != AllCategoriesId && !string.Equals(CategoryOf(tech), _category, StringComparison.OrdinalIgnoreCase)) continue;
            if (!MatchesQuery(tech, query)) continue;

            int maxReps = MaxReps(tech);
            int done = counts.GetValueOrDefault(tech.Id);
            if (known && !MatchesStatus(done, maxReps)) continue;

            rows.Add(new(tech.Id, FormatTechRow(tech, done, maxReps, known)));
        }

        _techs = rows;
        if (_selectedTech is not null && rows.TrueForAll(r => r.Id != _selectedTech))
            _selectedTech = rows.Count > 0 ? rows[0].Id : null;
        else if (_selectedTech is null && rows.Count > 0)
            _selectedTech = rows[0].Id;
    }

    /// <summary>
    /// Whether <paramref name="tech"/> matches the debounced search query across name, category, or record id.
    /// </summary>
    static bool MatchesQuery(ResearchData tech, string query) =>
        query.Length == 0
        || tech.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
        || CategoryOf(tech).Contains(query, StringComparison.OrdinalIgnoreCase)
        || tech.Id.Contains(query, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a tech with <paramref name="done"/> of <paramref name="maxReps"/> completions passes the active <see cref="_filter"/>.
    /// </summary>
    bool MatchesStatus(int done, int maxReps) => _filter switch
    {
        StatusFilter.Unlocked => done > 0,
        StatusFilter.Locked => done < maxReps,
        _ => true,
    };

    /// <summary>
    /// Formats one row of the technologies list with unlock status prefix, tech level, and name.
    /// </summary>
    static string FormatTechRow(ResearchData tech, int done, int maxReps, bool known)
    {
        string prefix = !known
            ? "[ ? ]"
            : done >= maxReps
                ? "[DONE]"
                : done > 0
                    ? $"[{done}/{maxReps}]"
                    : "[    ]";
        string level = tech.Level > 0 ? $"T{tech.Level} " : "";
        return $"{prefix} {level}{tech.Name}";
    }

    /// <summary>
    /// Normalized display category of <paramref name="tech"/>.
    /// </summary>
    static string CategoryOf(ResearchData tech) => string.IsNullOrWhiteSpace(tech.Category) ? UncategorisedName : tech.Category;

    /// <summary>
    /// Total completions possible for <paramref name="tech"/> (1 for non-repeatable techs).
    /// </summary>
    static int MaxReps(ResearchData tech) => Math.Max(1, tech.Repeats);

    #endregion

    #region Faction research inspection

    /// <summary>
    /// Finds the local <see cref="PlayerFaction"/> for <paramref name="factionIndex"/> when running a local world, or null on a remote replica.
    /// </summary>
    PlayerFaction? LocalFaction(int factionIndex)
    {
        if (player.Session is not WorldSession local) return null;

        foreach (var faction in local.World.Players.Factions)
        {
            if (!faction.Dissolved && faction.Index == factionIndex) return faction;
        }

        return null;
    }

    /// <summary>
    /// Returns a monotonic version number for the selected faction's research state so <see cref="Sync"/> refreshes immediately on changes.
    /// </summary>
    long CurrentResearchVersion(WorldSnapshot snap)
    {
        if (LocalFaction(_faction) is { } local) return local.Research.Version;
        if (_faction == snap.Viewer.Faction) return snap.Research.Finished * 1000L + snap.Research.TechLevel;
        return 0;
    }

    /// <summary>
    /// Reads completed repetition counts for <paramref name="factionIndex"/>; <c>Known</c> is false for another clan on a remote replica client.
    /// </summary>
    (Dictionary<string, int> Counts, bool Known) ReadFactionCounts(WorldSnapshot snap, int factionIndex)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        if (LocalFaction(factionIndex) is { } local)
        {
            foreach (var id in local.Research.Completed)
                counts[id] = counts.GetValueOrDefault(id) + 1;
            return (counts, true);
        }

        if (factionIndex == snap.Viewer.Faction)
        {
            // The tree leaves out hidden techs (an underscore name no other tech requires, such as _Default Start): Known has every finished
            // one, the tree adds the repetitions of the ones it shows.
            foreach (string id in snap.Research.Known)
                counts[id] = 1;

            foreach (var node in snap.Research.Tree)
            {
                if (node.TimesDone > 0) counts[node.Id] = node.TimesDone;
            }

            return (counts, true);
        }

        return (counts, false);
    }

    /// <summary>
    /// Display name of the currently selected player faction.
    /// </summary>
    string SelectedFactionName()
    {
        var snap = player.Session.CurrentSnapshot;
        foreach (var hf in snap.HumanFactions)
        {
            if (hf.Index == _faction)
                return !string.IsNullOrEmpty(hf.Name) ? hf.Name : FactionDisplayName(hf.Index);
        }

        return _faction >= 0 ? FactionDisplayName(_faction) : "Player faction";
    }

    #endregion

    #region Bindings

    /// <summary>
    /// Binds all widgets in the Research cheat window.
    /// </summary>
    internal void Bind(UiBindings b)
    {
        var snap = player.Session.CurrentSnapshot;
        var (counts, known) = ReadFactionCounts(snap, _faction);

        b.TemplateScale = player.UiScale;
        b.WindowPosition = _origin;
        b.Positions[DebugResearchLayout.Root] = new(0, 0, _size.X, _size.Y);
        b.Text[DebugResearchLayout.Root] = "RESEARCH";
        b.Text[DebugResearchLayout.SearchLabel] = "Search";
        b.Text[DebugResearchLayout.StatusText] = _status;
        b.Text[DebugResearchLayout.HelpText] = "Select a player faction on the left, then unlock or forget individual techs, or use Unlock All / Reset All.";

        BindTopControls(b, snap, counts, known);
        BindLists(b);
        BindDetailAndActions(b, counts, known);
    }

    /// <summary>
    /// Binds the Clear button, All/Unlocked/Locked filter buttons, and top-right summary counter.
    /// </summary>
    void BindTopControls(UiBindings b, WorldSnapshot snap, Dictionary<string, int> counts, bool known)
    {
        bool hasSearch = player.FaithfulScreens.GetText(DebugResearchLayout.Screen, DebugResearchLayout.SearchBox).Length > 0;
        b.Text[DebugResearchLayout.ClearButton] = "CLEAR";
        Enable(b, DebugResearchLayout.ClearButton, DebugResearchLayout.ClearAction, hasSearch);

        b.Text[DebugResearchLayout.FilterAllButton] = _filter == StatusFilter.All ? "[ALL]" : "ALL";
        b.Text[DebugResearchLayout.FilterUnlockedButton] = _filter == StatusFilter.Unlocked ? "[UNLOCKED]" : "UNLOCKED";
        b.Text[DebugResearchLayout.FilterLockedButton] = _filter == StatusFilter.Locked ? "[LOCKED]" : "LOCKED";
        Enable(b, DebugResearchLayout.FilterAllButton, DebugResearchLayout.FilterAllAction, true);
        Enable(b, DebugResearchLayout.FilterUnlockedButton, DebugResearchLayout.FilterUnlockedAction, known);
        Enable(b, DebugResearchLayout.FilterLockedButton, DebugResearchLayout.FilterLockedAction, known);

        if (!known)
        {
            b.Text[DebugResearchLayout.SummaryText] = "Remote faction (server-side)";
            return;
        }

        int unlockedCount = 0;
        foreach (var tech in _allTechs)
        {
            if (counts.GetValueOrDefault(tech.Id) > 0) unlockedCount++;
        }

        int techLevel = LocalFaction(_faction)?.Research.TechLevel ?? (_faction == snap.Viewer.Faction ? snap.Research.TechLevel : 1);
        b.Text[DebugResearchLayout.SummaryText] = $"{unlockedCount} / {_allTechs.Count} unlocked (Tech Lv {techLevel})";
    }

    /// <summary>
    /// Binds the four column headings and the three lists (player factions, categories, technologies).
    /// </summary>
    void BindLists(UiBindings b)
    {
        b.Text[DebugResearchLayout.FactionsHead] = "PLAYER FACTIONS";
        b.Text[DebugResearchLayout.CategoriesHead] = "CATEGORY";
        b.Text[DebugResearchLayout.TechsHead] = "TECHNOLOGIES";
        b.Text[DebugResearchLayout.DetailHead] = "DETAILS";

        b.Lists[DebugResearchLayout.FactionsList] = _factions;
        string factionKey = _faction.ToString(CultureInfo.InvariantCulture);
        b.SelectedItems[DebugResearchLayout.FactionsList] = _factions.FindIndex(f => f.Id == factionKey);

        b.Lists[DebugResearchLayout.CategoriesList] = _categories;
        b.SelectedItems[DebugResearchLayout.CategoriesList] = _categories.FindIndex(c => c.Id == _category);

        b.Lists[DebugResearchLayout.TechsList] = _techs;
        b.SelectedItems[DebugResearchLayout.TechsList] = _techs.FindIndex(t => t.Id == _selectedTech);

        if (_techs.Count > 0)
        {
            b.Hidden.Add(DebugResearchLayout.TechsEmpty);
            return;
        }

        b.Text[DebugResearchLayout.TechsEmpty] = "No matching technologies";
    }

    /// <summary>
    /// Binds the selected technology's details, Unlock/Forget buttons, and bottom Unlock All / Reset All buttons.
    /// </summary>
    void BindDetailAndActions(UiBindings b, Dictionary<string, int> counts, bool known)
    {
        var tech = _selectedTech is not null ? _allTechs.FirstOrDefault(t => t.Id == _selectedTech) : null;
        int done = tech is not null ? counts.GetValueOrDefault(tech.Id) : 0;
        int maxReps = tech is not null ? MaxReps(tech) : 1;

        b.Text[DebugResearchLayout.DetailText] = tech is not null ? FormatDetail(tech, done, maxReps, known) : "Select a technology to inspect.";

        b.Text[DebugResearchLayout.UnlockButton] = maxReps > 1 ? "UNLOCK (+1)" : "UNLOCK";
        b.Text[DebugResearchLayout.ForgetButton] = maxReps > 1 ? "FORGET (-1)" : "FORGET";
        bool canUnlock = tech is not null && _faction >= 0 && (!known || done < maxReps);
        bool canForget = tech is not null && _faction >= 0 && (!known || done > 0);
        Enable(b, DebugResearchLayout.UnlockButton, DebugResearchLayout.UnlockAction, canUnlock);
        Enable(b, DebugResearchLayout.ForgetButton, DebugResearchLayout.ForgetAction, canForget);

        b.Text[DebugResearchLayout.UnlockAllButton] = "UNLOCK ALL TECHS";
        b.Text[DebugResearchLayout.ResetAllButton] = "RESET ALL TECHS";
        Enable(b, DebugResearchLayout.UnlockAllButton, DebugResearchLayout.UnlockAllAction, _faction >= 0 && _allTechs.Count > 0);
        Enable(b, DebugResearchLayout.ResetAllButton, DebugResearchLayout.ResetAllAction, _faction >= 0 && (!known || counts.Count > 0));
    }

    /// <summary>
    /// Formats the right-hand detail panel text for <paramref name="tech"/>.
    /// </summary>
    string FormatDetail(ResearchData tech, int done, int maxReps, bool known)
    {
        var db = Database;
        var sb = new StringBuilder();
        sb.AppendLine(tech.Name);
        sb.AppendLine($"Category: {CategoryOf(tech)}   |   Tech Level: {tech.Level}");
        sb.AppendLine(known
            ? (maxReps > 1 ? $"Status: {done} / {maxReps} unlocked" : done > 0 ? "Status: Unlocked" : "Status: Locked")
            : "Status: Remote faction (unknown locally)");
        if (tech.BlueprintOnly) sb.AppendLine("Blueprint only");
        if (tech.IsLevelUpgrade) sb.AppendLine("Upgrades Tech Level");

        AppendNamedList(sb, db, "Requires", tech.Requirements, 4);
        AppendNamedList(sb, db, "Unlocks buildings", tech.EnableBuildings, 5);
        if (!string.IsNullOrWhiteSpace(tech.Description))
        {
            sb.AppendLine();
            sb.AppendLine(tech.Description.Trim());
        }

        return sb.ToString();
    }

    /// <summary>
    /// Appends a compact named list of record references to <paramref name="sb"/> when <paramref name="ids"/> is non-empty.
    /// </summary>
    static void AppendNamedList(StringBuilder sb, GameDatabase? db, string label, IReadOnlyList<string> ids, int limit)
    {
        if (ids.Count == 0) return;

        var names = new List<string>(Math.Min(ids.Count, limit));
        for (int i = 0; i < ids.Count && i < limit; i++)
        {
            string? name = db?.Find(ids[i])?.Name;
            names.Add(string.IsNullOrEmpty(name) ? ids[i] : name);
        }

        string tail = ids.Count > limit ? $" (+{ids.Count - limit} more)" : "";
        sb.AppendLine($"{label}: {string.Join(", ", names)}{tail}");
    }

    /// <summary>
    /// Enables or disables a button widget in <paramref name="b"/>.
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

    #region Events and commands

    /// <summary>
    /// Handles search edits, list selections, filter toggles, and Unlock / Forget / Unlock All / Reset All button presses.
    /// </summary>
    internal void Action(MyGuiEvent e)
    {
        switch (e.Widget, e.Action)
        {
            case (DebugResearchLayout.SearchBox, "text"):
                _search.Type(e.Text);
                break;
            case (DebugResearchLayout.ClearButton, DebugResearchLayout.ClearAction):
                ClearSearch();
                break;
            case (DebugResearchLayout.FilterAllButton, DebugResearchLayout.FilterAllAction):
                SetFilter(StatusFilter.All);
                break;
            case (DebugResearchLayout.FilterUnlockedButton, DebugResearchLayout.FilterUnlockedAction):
                SetFilter(StatusFilter.Unlocked);
                break;
            case (DebugResearchLayout.FilterLockedButton, DebugResearchLayout.FilterLockedAction):
                SetFilter(StatusFilter.Locked);
                break;
            case (DebugResearchLayout.FactionsList, "select"):
                PickFaction(e.Text);
                break;
            case (DebugResearchLayout.CategoriesList, "select"):
                _category = string.IsNullOrEmpty(e.Text) ? AllCategoriesId : e.Text;
                RebuildTechs();
                break;
            case (DebugResearchLayout.TechsList, "select"):
                _selectedTech = e.Text;
                break;
            case (DebugResearchLayout.UnlockButton, DebugResearchLayout.UnlockAction):
                SendSingle(DebugResearchAction.Unlock);
                break;
            case (DebugResearchLayout.ForgetButton, DebugResearchLayout.ForgetAction):
                SendSingle(DebugResearchAction.Forget);
                break;
            case (DebugResearchLayout.UnlockAllButton, DebugResearchLayout.UnlockAllAction):
                ConfirmUnlockAll();
                break;
            case (DebugResearchLayout.ResetAllButton, DebugResearchLayout.ResetAllAction):
                ConfirmResetAll();
                break;
        }
    }

    /// <summary>
    /// Clears the search box and refreshes the technologies list immediately.
    /// </summary>
    void ClearSearch()
    {
        player.FaithfulScreens.SetText(DebugResearchLayout.Screen, DebugResearchLayout.SearchBox, "");
        _search.Clear();
        RebuildTechs();
    }

    /// <summary>
    /// Updates the unlocked/locked filter and refreshes the technologies list.
    /// </summary>
    void SetFilter(StatusFilter filter)
    {
        _filter = filter;
        RebuildTechs();
    }

    /// <summary>
    /// Switches the target player faction and refreshes the technologies list.
    /// </summary>
    void PickFaction(string id)
    {
        if (!int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index)) return;

        _faction = index;
        var (_, known) = ReadFactionCounts(player.Session.CurrentSnapshot, _faction);
        if (!known) _filter = StatusFilter.All;
        _status = $"Target faction: {SelectedFactionName()}";
        RebuildTechs();
    }

    /// <summary>
    /// Sends an Unlock or Forget command for the currently selected technology and faction.
    /// </summary>
    void SendSingle(DebugResearchAction action)
    {
        if (_selectedTech is not { } techId || _faction < 0) return;

        var tech = _allTechs.FirstOrDefault(t => t.Id == techId);
        string name = tech?.Name ?? techId;
        Send(action, techId, _faction);
        _status = action == DebugResearchAction.Unlock
            ? $"Unlocked \"{name}\" for {SelectedFactionName()}."
            : $"Forgot \"{name}\" for {SelectedFactionName()}.";
        RebuildTechs();
    }

    /// <summary>
    /// Opens an "Are you sure?" confirmation dialog before unlocking every technology for the selected faction.
    /// </summary>
    void ConfirmUnlockAll()
    {
        if (_faction < 0) return;

        int factionIndex = _faction;
        string factionName = SelectedFactionName();
        player.Frontend.PendingConfirmation = new(
            "Unlock all research",
            $"Are you sure you want to unlock every technology for {factionName}?",
            () =>
            {
                Send(DebugResearchAction.UnlockAll, null, factionIndex);
                _status = $"Unlocked all technologies for {factionName}.";
                RebuildTechs();
            },
            Yes: "UNLOCK ALL",
            Cancel: "CANCEL");
        player.FaithfulScreens.Open("message");
    }

    /// <summary>
    /// Opens an "Are you sure?" confirmation dialog before resetting all researched technologies for the selected faction.
    /// </summary>
    void ConfirmResetAll()
    {
        if (_faction < 0) return;

        int factionIndex = _faction;
        string factionName = SelectedFactionName();
        player.Frontend.PendingConfirmation = new(
            "Reset all research",
            $"Are you sure you want to forget every researched technology for {factionName}?",
            () =>
            {
                Send(DebugResearchAction.ResetAll, null, factionIndex);
                _status = $"Reset all research for {factionName}.";
                RebuildTechs();
            },
            Yes: "RESET ALL",
            Cancel: "CANCEL");
        player.FaithfulScreens.Open("message");
    }

    /// <summary>
    /// Enqueues a <see cref="DebugResearch"/> command and steps one tick if paused on a local world so the change reflects immediately.
    /// </summary>
    void Send(DebugResearchAction action, string? researchId, int faction)
    {
        player.Session.Enqueue(new DebugResearch(action, researchId, faction) { Tick = player.Session.CommandTick });
        DebugWindowParts.ApplyWhilePaused(player.Session);
    }

    #endregion
}
