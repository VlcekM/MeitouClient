using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;

namespace Meitou.Game.Settings;

/// <summary>
/// The Controls overview's local search and category filter, independent of the settings header search.
/// </summary>
sealed class KeybindOverviewFilter(SettingsMenu menu)
{
    /// <summary>
    /// The registered actions to include in a search.
    /// </summary>
    enum Category
    {
        /// <summary>
        /// All controls.
        /// </summary>
        All,
        /// <summary>
        /// Built-in controls.
        /// </summary>
        Game,
        /// <summary>
        /// Controls registered by code mods.
        /// </summary>
        Mod,
        /// <summary>
        /// Assignments with a registered same-map conflict.
        /// </summary>
        Conflict,
    }

    /// <summary>
    /// The query's text and caret.
    /// </summary>
    readonly TextField _field = new(64);

    /// <summary>
    /// The nonempty query terms, rebuilt only when the text changes.
    /// </summary>
    string[] _words = [];

    /// <summary>
    /// An exact visible physical key name, when the query names one rather than action or mod text.
    /// </summary>
    string? _keyName;

    /// <summary>
    /// The category currently inspected.
    /// </summary>
    Category _category;

    /// <summary>
    /// The last drawn text box.
    /// </summary>
    UiRect _bounds;

    /// <summary>
    /// Whether the query box takes keyboard input.
    /// </summary>
    internal bool Focused { get; set; }

    /// <summary>
    /// Whether a query or non-default category is narrowing the overview.
    /// </summary>
    internal bool Active => _words.Length > 0 || _category != Category.All;

    /// <summary>
    /// Changes when the results need a new selection and scroll position.
    /// </summary>
    internal int Revision { get; private set; }

    /// <summary>
    /// Draws the local search and category filter at the right of the modifier row.
    /// </summary>
    internal void Draw(float top)
    {
        const float searchWidth = 272, choiceWidth = 136, gap = 6;
        float right = menu.ContentWidth;
        _bounds = menu.Canvas.C(right - choiceWidth - searchWidth - gap, top, searchWidth, 25);
        menu.Canvas.FilterBox("keybind-search", "Search", _bounds, _field, Focused, () => Press(menu.Pointer));

        var at = menu.Canvas.C(right - choiceWidth, top, choiceWidth, 25);
        string[] labels = ["All", "Meitou", "Mods", "Warnings"];
        var choice = new SettingsMenu.Choice(() => labels, () => (int)_category, i =>
        {
            _category = (Category)i;
            Changed();
        });
        menu.Canvas.DropDown(labels[(int)_category], at, () => menu.OpenChoice(choice, at));
    }

    /// <summary>
    /// Focuses the local search if the pointer was pressed in its box.
    /// </summary>
    internal bool PressIfHit(Vector2 at)
    {
        if (!_bounds.Contains(at.X, at.Y)) return false;

        Press(at);
        return true;
    }

    /// <summary>
    /// Places the caret and begins the native drag selection.
    /// </summary>
    void Press(Vector2 at)
    {
        Focused = true;
        menu.ActiveChoice = null;
        menu.Focus = -1;
        menu.PressTextField(_field, _bounds, at);
    }

    /// <summary>
    /// Edits the search with the settings' ordinary text field keys.
    /// </summary>
    internal bool OnKey(Key key, bool shift, bool ctrl)
    {
        string before = _field.Text;
        if (key == Key.Escape)
        {
            if (before.Length == 0) Focused = false;
            else _field.Set("");
        }
        else if (key is Key.Enter or Key.Tab or Key.Up or Key.Down) Focused = false;
        else if (key is Key.PageUp or Key.PageDown) menu.Scroll(key == Key.PageUp ? 5 : -5);
        else _field.OnKey(key, shift, ctrl, menu.Player.ClipboardRead, menu.Player.ClipboardWrite);

        if (_field.Text != before) Changed();
        return true;
    }

    /// <summary>
    /// Adds a typed character and refreshes the query terms.
    /// </summary>
    internal void OnText(char value)
    {
        if (!char.IsControl(value) && _field.Insert(value.ToString())) Changed();
    }

    /// <summary>
    /// Restores the unfiltered view and leaves the text field.
    /// </summary>
    internal void Clear()
    {
        Focused = false;
        if (_field.Text.Length == 0 && _category == Category.All) return;

        _field.Set("");
        _category = Category.All;
        Changed();
    }

    /// <summary>
    /// Updates the search terms and invalidates the displayed results.
    /// </summary>
    void Changed()
    {
        _words = _field.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string query = _field.Text.Trim();
        _keyName = Enum.GetValues<Key>().Select(Binding.Of).Concat(Enum.GetValues<MouseButton>().Select(Binding.Of))
            .Any(binding => SameName(binding.DisplayName(), query)) ? query : null;
        Revision++;
        menu.ScrollOffset = menu.ScrollTarget = 0;
        menu.Focus = -1;
    }

    /// <summary>
    /// Whether the physical key or any of its registered bindings matches the current filters. A key name can match even when unbound.
    /// </summary>
    internal bool MatchesKey(Binding binding, IReadOnlyList<KeybindAssignment> assignments)
    {
        if (!Active) return true;
        if (_category == Category.All && _words.Length > 0 && MatchesKeyName(binding)) return true;

        return assignments.Any(MatchesAssignment);
    }

    /// <summary>
    /// Whether a registered assignment matches the category and every query term across its action, key and owner labels.
    /// </summary>
    internal bool MatchesAssignment(KeybindAssignment assignment)
    {
        bool category = _category switch
        {
            Category.Game => assignment.Mod is null,
            Category.Mod => assignment.Mod is not null,
            Category.Conflict => assignment.Conflict,
            _ => true,
        };
        if (!category || _words.Length == 0) return category;
        if (_keyName is not null) return assignment.Binding is { } binding && MatchesKeyName(binding);

        var mod = assignment.Mod;
        string label = mod?.ShownLabel ?? SettingsMenu.ActionLabel(assignment.Action);
        return MatchesWords(label, mod is null ? Loc.Tr(label) : mod.Name, mod?.OwnerName ?? "Meitou", mod?.Owner,
            assignment.Binding?.DisplayName() ?? Loc.Tr("Unbound"), assignment.Binding?.Plain.DisplayName());
    }

    /// <summary>
    /// Searches only displayed labels, so the physical US token does not produce a second match on another language layout.
    /// </summary>
    bool MatchesKeyName(Binding binding) => _keyName is { } exact
        ? SameName(binding.DisplayName(), exact) || SameName(binding.Plain.DisplayName(), exact)
        : MatchesWords(binding.DisplayName(), binding.Plain.DisplayName());

    /// <summary>
    /// Compares visible key names in the same manner as the rest of the search.
    /// </summary>
    static bool SameName(string name, string query) => name.Equals(query, StringComparison.CurrentCultureIgnoreCase);

    /// <summary>
    /// Every search term must occur in at least one of the searchable labels.
    /// </summary>
    bool MatchesWords(params string?[] values) =>
        _words.All(word => values.Any(value => value?.Contains(word, StringComparison.CurrentCultureIgnoreCase) == true));
}
