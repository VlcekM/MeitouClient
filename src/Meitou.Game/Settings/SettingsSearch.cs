using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Modding;

namespace Meitou.Game.Settings;

/// <summary>
/// The search box in the settings header: while it holds a query, the page shows every row of the pages (including loaded mods and their
/// registered settings) whose name, author or hint matches it, each with its own control: Meitou's own and the mods' in two groups that fold, a
/// page's or a mod's under its name, which folds too.
/// </summary>
sealed class SettingsSearch(SettingsMenu menu)
{
    #region Query

    /// <summary>
    /// The text typed, at most 40 characters.
    /// </summary>
    readonly TextField _field = new(40);

    /// <summary>
    /// The box takes the keys and the text typed.
    /// </summary>
    internal bool Focused;

    /// <summary>
    /// Where the search box was last drawn.
    /// </summary>
    UiRect _boxBounds;

    /// <summary>
    /// The text typed.
    /// </summary>
    internal string Query => _field.Text;

    /// <summary>
    /// Whether the page shows the search's results: the query holds more than spaces.
    /// </summary>
    internal bool Active => Query.Trim().Length > 0;

    /// <summary>
    /// Focuses the box with its text selected, closing any drop-down and dropping the row focus; true (the key is taken).
    /// </summary>
    internal bool Begin()
    {
        Focused = true;
        _field.SelectAll();
        menu.ModsPage.FilterFocused = false;
        menu.ActiveChoice = null;
        menu.Focus = -1;
        return true;
    }

    /// <summary>
    /// If <paramref name="at"/> is inside the search box, focuses it and places the caret there for a drag selection; false otherwise.
    /// </summary>
    internal bool PressIfHit(Vector2 at)
    {
        if (!_boxBounds.Contains(at.X, at.Y)) return false;

        Press(at);
        return true;
    }

    /// <summary>
    /// Focuses the box on a pointer press at <paramref name="at"/>, placing the caret there for a drag selection.
    /// </summary>
    void Press(Vector2 at)
    {
        Focused = true;
        menu.ModsPage.FilterFocused = false;
        menu.ActiveChoice = null;
        menu.Focus = -1;
        menu.PressTextField(_field, _boxBounds, at);
    }

    /// <summary>
    /// Empties and leaves the box.
    /// </summary>
    internal void Clear()
    {
        _field.Set("");
        Focused = false;
    }

    /// <summary>
    /// A key while the box is focused: Esc empties it (or leaves an empty one), Enter, Tab and Up / Down leave it, Page Up / Down scroll the
    /// results, the rest edit the text and its selection (<see cref="TextField"/>); every key is taken.
    /// </summary>
    internal bool OnKey(Key key, bool shift, bool ctrl)
    {
        string before = Query;

        if (key == Key.Escape)
        {
            if (Query.Length == 0) Focused = false;
            else _field.Set("");
        }
        else if (key is Key.Enter or Key.Tab or Key.Up or Key.Down) Focused = false;
        else if (key is Key.PageUp or Key.PageDown) menu.Scroll(key == Key.PageUp ? 5 : -5);
        else _field.OnKey(key, shift, ctrl, menu.Player.ClipboardRead, menu.Player.ClipboardWrite);

        if (Query != before) ShowFromTop();

        return true;
    }

    /// <summary>
    /// A character typed: replaces the selection unless it is a control character or the query is full.
    /// </summary>
    internal void OnText(char value)
    {
        if (char.IsControl(value)) return;

        if (_field.Insert(value.ToString())) ShowFromTop();
    }

    /// <summary>
    /// Shows the changed query's results from their top.
    /// </summary>
    void ShowFromTop()
    {
        menu.ScrollOffset = menu.ScrollTarget = 0;
        menu.Focus = -1;
    }

    #endregion

    #region Results

    /// <summary>
    /// A part of the results that folds: what its header reads and its id among the open groups (<see cref="FeatureGrouping.OpenGroups"/>), with
    /// its rows.
    /// </summary>
    sealed record Section(string Name, string Id, List<SettingsMenu.Entry> Rows);

    /// <summary>
    /// The groups of the results: Meitou's own settings, and the mods'.
    /// </summary>
    const string MeitouId = "search:meitou", ModsId = "search:mods";

    /// <summary>
    /// The id of the mods found by their own name or author, whose rows sit in the mods' group without a header.
    /// </summary>
    const string ModNamesId = "search:mod-names";

    /// <summary>
    /// Groups and sections shown once already: one starts open the first time it is shown, then stays as the player left it.
    /// </summary>
    readonly HashSet<string> _seen = [];

    /// <summary>
    /// The rows of every page (including loaded mods and their registered settings) that match each word of the query: Meitou's own under their
    /// page's name (a Graphics tab's as Graphics &gt; tab), then the mods' under each mod's, in two groups that fold with the number of rows found
    /// beside their names; one line saying so when none does.
    /// </summary>
    internal List<SettingsMenu.Entry> Results()
    {
        string[] words = Query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var results = new List<SettingsMenu.Entry>();

        AddGroup(results, "Meitou", MeitouId, MeitouSections(words));
        AddGroup(results, "Mods", ModsId, ModSections(words));

        if (results.Count == 0) results.Add(new("No setting matches the search."));

        return results;
    }

    /// <summary>
    /// Opens or closes every group and section of the results (Expand all, Collapse all), also those a closed group hides.
    /// </summary>
    internal void FoldAll(bool open)
    {
        string[] words = Query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var ids = MeitouSections(words).Concat(ModSections(words)).Select(section => section.Id);
        foreach (string id in ids.Concat([MeitouId, ModsId]))
        {
            _seen.Add(id);
            if (open) menu.Grouping.OpenGroups.Add(id);
            else menu.Grouping.OpenGroups.Remove(id);
        }

        ShowFromTop();
    }

    /// <summary>
    /// Whether the group or section <paramref name="id"/> is open.
    /// </summary>
    bool IsOpen(string id)
    {
        if (_seen.Add(id)) menu.Grouping.OpenGroups.Add(id);

        return menu.Grouping.OpenGroups.Contains(id);
    }

    /// <summary>
    /// Appends a group's header and, while it is open, its sections: each one's header and, while that is open, its rows. Nothing without rows.
    /// </summary>
    void AddGroup(List<SettingsMenu.Entry> results, string name, string id, List<Section> sections)
    {
        if (sections.Count == 0) return;

        bool open = IsOpen(id);
        results.Add(Header(name, id, open, depth: 0, sections.Sum(section => section.Rows.Count)));
        if (!open) return;

        foreach (var section in sections)
        {
            if (section.Id == ModNamesId)
            {
                results.AddRange(section.Rows.Select(row => Under(row, section.Id, depth: 1)));
                continue;
            }

            bool sectionOpen = IsOpen(section.Id);
            results.Add(Header(section.Name, section.Id, sectionOpen, depth: 1, section.Rows.Count));
            if (sectionOpen) results.AddRange(section.Rows.Select(row => Under(row, section.Id, depth: 2)));
        }
    }

    /// <summary>
    /// A header that folds, with the number of rows found under it as its tag.
    /// </summary>
    static SettingsMenu.Entry Header(string name, string id, bool open, int depth, int count) =>
        new(name, Open: open, GroupId: id, Depth: depth, Tag: count.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// A row found, under the header <paramref name="id"/>: no fold of its own.
    /// </summary>
    static SettingsMenu.Entry Under(SettingsMenu.Entry row, string id, int depth) =>
        row with { Depth = depth, Open = null, GroupId = id, Raw = null };

    /// <summary>
    /// Meitou's own settings that match, by page.
    /// </summary>
    List<Section> MeitouSections(string[] words)
    {
        var sections = new List<Section>();
        foreach (var (name, rows) in Sections())
        {
            var found = Found(rows, words);
            if (found.Count > 0) sections.Add(new(name, "search:page:" + name, found));
        }

        return sections;
    }

    /// <summary>
    /// The code mods' settings that match, by mod, then the loaded mods without a matching setting whose name or author does (each with a button
    /// that opens it on the Mods page).
    /// </summary>
    List<Section> ModSections(string[] words)
    {
        var sections = new List<Section>();
        var modRows = menu.Player.TitleMenu.Mods?.Rows ?? [];
        var authorByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in modRows)
        {
            if (!row.Separator) authorByName.TryAdd(row.Name, row.Author);
        }

        var shownMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in menu.ModSettings())
        {
            string author = authorByName.GetValueOrDefault(group.Name, "");
            string header = $"{group.Name}\n{group.ModId}\n{author}";
            string groupId = ModSettingsRows.GroupId(group);
            var matched = new List<SettingsMenu.Entry>();

            foreach (var setting in group.Settings)
            {
                if (!setting.Visible) continue;

                string text = $"{header}\n{setting.SubGroup}\n{setting.Label}\n{setting.Hint}";
                if (!words.All(word => text.Contains(word, StringComparison.CurrentCultureIgnoreCase))) continue;

                matched.Add(menu.ModsPage.Settings.ModSettingEntry(setting, groupId, depth: 0));
            }

            if (matched.Count == 0) continue;

            shownMods.Add(group.Name);
            sections.Add(new(group.Name, "search:" + groupId, matched));
        }

        var named = new List<SettingsMenu.Entry>();
        foreach (var row in modRows)
        {
            if (row.Separator || shownMods.Contains(row.Name)) continue;

            string text = $"{row.Name}\n{row.Author}";
            if (!words.All(word => text.Contains(word, StringComparison.CurrentCultureIgnoreCase))) continue;

            string modName = row.Name;
            named.Add(new(modName, ModResultHint(row), Run: () => menu.ModsPage.OpenMod(modName), RunLabel: "Show"));
        }

        if (named.Count > 0) sections.Add(new("", ModNamesId, named));

        return sections;
    }

    /// <summary>
    /// A compact hint line for a loaded mod in search results: author, version and issue count when present.
    /// </summary>
    static string ModResultHint(ModRow row)
    {
        var parts = new List<string>();
        if (row.Author.Length > 0) parts.Add($"{Loc.Tr("Author")}: {row.Author}");
        if (row.Version is { } version) parts.Add($"{Loc.Tr("Version")}: {version.ToString(CultureInfo.InvariantCulture)}");
        if (row.Issues.Count > 0) parts.Add(Loc.Plural("{1} issue", "{1} issues", row.Issues.Count, row.Issues.Count));
        return string.Join(" · ", parts);
    }

    /// <summary>
    /// The rows that match, each with the rows under it (a mode's custom value, <see cref="SettingModes"/>).
    /// </summary>
    static List<SettingsMenu.Entry> Found(List<SettingsMenu.Entry> rows, string[] words)
    {
        var found = new List<SettingsMenu.Entry>();
        bool parentFound = false;

        foreach (var row in rows)
        {
            bool match = Matches(row, words) || row.Depth > 0 && parentFound;
            if (row.Depth == 0) parentFound = match;
            if (match) found.Add(row);
        }

        return found;
    }

    /// <summary>
    /// Each page's name with its rows, unfolded: the Graphics page as its tabs.
    /// </summary>
    IEnumerable<(string Name, List<SettingsMenu.Entry> Rows)> Sections()
    {
        for (int page = 0; page < SettingsMenu.ModsPageIndex; page++)
        {
            if (page != SettingsMenu.GraphicsPageIndex)
            {
                yield return (SettingsMenu.Pages[page], menu.PageRows(page, 0));
                continue;
            }

            foreach (int tab in SettingsMenu.VisibleGraphicsTabs(menu.LookPresets.FaithfulLook))
            {
                string name = Loc.Tr(SettingsMenu.Pages[page]) + " > " + Loc.TrIn("people", SettingsMenu.GraphicsPages[tab]);
                yield return (name, menu.PageRows(page, tab));
            }
        }
    }

    /// <summary>
    /// Whether every word is in the row's name or hint, as written or as shown in the language chosen (case ignored).
    /// </summary>
    static bool Matches(SettingsMenu.Entry row, string[] words)
    {
        string text = $"{row.Label}\n{row.Hint}\n{Loc.Tr(row.Label)}\n{Loc.Tr(row.Hint)}";

        return words.All(word => text.Contains(word, StringComparison.CurrentCultureIgnoreCase));
    }

    #endregion

    #region Drawing

    /// <summary>
    /// The box at the header's right, between the opacity slider and the minimize button: the query with its caret while focused, else the query or
    /// a muted prompt; a click focuses it.
    /// </summary>
    internal void DrawBox()
    {
        var canvas = menu.Canvas;
        var (boxX, boxW) = menu.Window.SearchBoxSlot();
        var box = _boxBounds = canvas.R(boxX, 7, boxW, 22);
        bool lit = Focused || box.Contains(menu.Pointer.X, menu.Pointer.Y);
        canvas.Rect(box, new(0.06f, 0.05f, 0.04f, 0.94f));
        canvas.Frame(box, lit ? SettingsCanvas.Brass with { W = 0.85f } : SettingsCanvas.MainInk with { W = 0.22f });
        menu.Hits.Add(new(box, () => Press(menu.Pointer), Label: "Search"));

        bool showHint = !Focused && Query.Length == 0 && boxW >= 170;
        var textAt = box with { X = box.X + 7 * menu.Scale, Width = box.Width - (showHint ? 48 : 14) * menu.Scale };
        if (Focused || Query.Length > 0) DrawEdit(textAt);
        else canvas.Text("Search settings", textAt, 13, SettingsCanvas.MutedInk);

        if (showHint)
        {
            var keycap = new UiRect(box.X + box.Width - 40 * menu.Scale, box.Y + 3 * menu.Scale, 36 * menu.Scale, box.Height - 6 * menu.Scale);
            canvas.Rect(keycap, SettingsCanvas.MainInk with { W = 0.10f });
            canvas.Frame(keycap, SettingsCanvas.MainInk with { W = 0.22f });
            canvas.Text(Binding.EditChord("F"), keycap, 11, SettingsCanvas.MutedInk, "Center", translate: false);
        }
    }

    /// <summary>
    /// The box's text, and while focused its caret and selection.
    /// </summary>
    void DrawEdit(UiRect at)
    {
        menu.Controls.Add(new("settings-search", "EditBox", at, Query, "", "", true,
            new Dictionary<string, string>
            {
                ["Focused"] = Focused ? "true" : "false",
                ["TextAlign"] = "Left VCenter",
                ["FontPixels"] = menu.Canvas.FontPixels(13).ToString(CultureInfo.InvariantCulture),
                ["CaretIndex"] = _field.Caret.ToString(CultureInfo.InvariantCulture),
                ["SelectionStart"] = _field.SelectionStart.ToString(CultureInfo.InvariantCulture),
                ["SelectionLength"] = _field.SelectionLength.ToString(CultureInfo.InvariantCulture),
            }, Vector4.Zero, SettingsCanvas.LightInk, Pickable: false));
    }

    #endregion
}
