using System.Globalization;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Gameplay;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Title;

/// <summary>
/// The Relations tab of the custom start (<see cref="MeitouCustomStartPanel"/>), beside Inventory and Skills: a searchable grid of every named FACTION
/// but the player's, each with a slider of its starting relation with the player (-100 to 100) that begins at the relation a new game of the base
/// start would give it. A moved slider is kept as an override (<see cref="CustomStart.Relations"/>); the relations are start-wide, not per character.
/// </summary>
internal sealed class CustomStartRelations
{
    #region Choices

    /// <summary>
    /// One listed faction: its FACTION id, shown name and the relation with the player the base start gives it.
    /// </summary>
    sealed record FactionRow(string Id, string Name, int Default);

    /// <summary>
    /// The database <see cref="_rows"/> were made from.
    /// </summary>
    GameDatabase? _database;

    /// <summary>
    /// The base start whose <c>faction relations</c> <see cref="_rows"/>' defaults include.
    /// </summary>
    NewGameStart? _baseStart;

    /// <summary>
    /// The listed factions, sorted by name.
    /// </summary>
    List<FactionRow> _rows = [];

    /// <summary>
    /// The relations the player set, by FACTION id; a faction left out keeps its default.
    /// </summary>
    readonly Dictionary<string, int> _overrides = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether the tab is shown in place of the inventory pickers and the skill grid.
    /// </summary>
    public bool Shown { get; set; }

    /// <summary>
    /// The relations the player set, for <see cref="CustomStart.Relations"/>; null when none is set.
    /// </summary>
    public IReadOnlyDictionary<string, int>? Overrides => _overrides.Count == 0 ? null : new Dictionary<string, int>(_overrides);

    /// <summary>
    /// Makes <see cref="_rows"/> afresh when <paramref name="db"/> or <paramref name="baseStart"/> is not the one they were made from: each faction's
    /// default is the base start's <c>faction relations</c> entry, else the FACTION records' start relation with the player.
    /// </summary>
    void Track(GameDatabase db, NewGameStart baseStart)
    {
        if (ReferenceEquals(_database, db) && ReferenceEquals(_baseStart, baseStart)) return;

        _database = db;
        _baseStart = baseStart;
        var table = FactionRelations.Build(db);
        int player = table.IndexOf(FactionData.PlayerId);
        var listed = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var link in baseStart.FactionRelations) listed[link.Id] = link.V0;

        _rows = [.. table.Factions
            .Select((faction, index) => (faction, index))
            .Where(pair => pair.index != player && pair.faction.Name.Length > 0)
            .Select(pair => Row(pair.faction, pair.index, table, player, listed))
            .OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(row => row.Id, StringComparer.Ordinal)];
    }

    /// <summary>
    /// The row of <paramref name="faction"/> (index <paramref name="index"/> of <paramref name="table"/>), its default from <paramref name="listed"/>
    /// or the table.
    /// </summary>
    static FactionRow Row(FactionData faction, int index, FactionRelations table, int player, Dictionary<string, int> listed)
    {
        int fromRecords = player < 0 ? 0 : (int)MathF.Round(table.Get(index, player));
        int value = Math.Clamp(listed.GetValueOrDefault(faction.Id, fromRecords), MinRelation, MaxRelation);
        return new FactionRow(faction.Id, ShownText.Record(faction.Id, faction.Name), value);
    }

    #endregion

    #region Drawing

    /// <summary>
    /// The slider range of a relation.
    /// </summary>
    const int MinRelation = -100, MaxRelation = 100;

    /// <summary>
    /// The tab's search box and its clear button.
    /// </summary>
    static readonly ulong IdSearch = KitMotion.Id(0x8480u);
    static readonly ulong IdSearchClear = KitMotion.Id(0x8481u);

    /// <summary>
    /// Scroll position of the relation grid.
    /// </summary>
    static readonly ulong IdScroll = KitMotion.Id(0x8482u);

    /// <summary>
    /// The Reset all button.
    /// </summary>
    static readonly ulong IdReset = KitMotion.Id(0x8483u);

    /// <summary>
    /// Scope of the per-faction slider ids.
    /// </summary>
    const uint SliderScope = 0x8484u;

    /// <summary>
    /// The live search of the faction names.
    /// </summary>
    string _search = "";

    /// <summary>
    /// The rows matching <see cref="_search"/>.
    /// </summary>
    readonly List<FactionRow> _matches = [];

    /// <summary>
    /// Whether the tab's search box is being edited (the dialog then leaves Escape and Enter to it).
    /// </summary>
    public bool OwnsEdit(KitInput input) => input.EditingId == IdSearch;

    /// <summary>
    /// Clears the search and scrolls to the top, as a tab is opened.
    /// </summary>
    public void Open(KitCanvas canvas)
    {
        _search = "";
        canvas.Input.SetScroll(IdScroll, 0f);
        Shown = true;
    }

    /// <summary>
    /// Draws the search box, Reset all and the relation grid in <paramref name="r"/>; nothing without game data or a base start.
    /// </summary>
    public void Draw(KitCanvas canvas, GameDatabase? db, NewGameStart? baseStart, UiRect r, float s)
    {
        if (db is null || baseStart is null) return;

        Track(db, baseStart);
        var search = new UiRect(r.X, r.Y, r.Width - 126 * s, 28 * s);
        var reset = new UiRect(r.X + r.Width - 120 * s, r.Y, 120 * s, search.Height);
        string query = MeitouDialogWidgets.DrawSearchBox(canvas, IdSearch, IdSearchClear, search, _search, Loc.Tr("Search..."), s);
        if (query != _search) canvas.Input.SetScroll(IdScroll, 0);
        _search = query;

        if (canvas.ForgedButton(IdReset, reset, Loc.Tr("Reset all"), disabled: _overrides.Count == 0)) _overrides.Clear();

        Filter();
        DrawGrid(canvas, new UiRect(r.X, r.Y + 34 * s, r.Width, r.Height - 34 * s), s);
    }

    /// <summary>
    /// Fills <see cref="_matches"/> with the rows whose name contains <see cref="_search"/>.
    /// </summary>
    void Filter()
    {
        _matches.Clear();
        string term = _search.Trim();
        foreach (var row in _rows)
        {
            if (row.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase)) _matches.Add(row);
        }
    }

    /// <summary>
    /// Two columns of sliders, scrolled in whole rows so slider hit areas always stay inside the well.
    /// </summary>
    void DrawGrid(KitCanvas canvas, UiRect r, float s)
    {
        canvas.Well(r, 6);
        int visible = Math.Max(1, (int)((r.Height - 8 * s) / (48 * s)));
        float step = r.Height / visible;
        float content = ((_matches.Count + 1) / 2) * step;
        float scroll = canvas.Input.Scroll(IdScroll, r, content, step, barPadY: 4 * s, barHitW: 14 * s);
        int first = (int)MathF.Round(scroll / step) * 2;
        float width = (r.Width - 46 * s) / 2;

        for (int i = first; i < Math.Min(first + visible * 2, _matches.Count); i++)
        {
            float x = r.X + 10 * s + (i % 2) * (width + 18 * s);
            float y = r.Y + (i - first) / 2 * step + (step - 44 * s) / 2;
            DrawRelation(canvas, _matches[i], new UiRect(x, y, width, 44 * s), s);
        }

        MeitouDialogWidgets.DrawScrollbar(canvas, IdScroll, r, content);
    }

    /// <summary>
    /// One faction's slider, its value in hostile or allied ink past the relation thresholds; a value moved back to the default drops the override.
    /// </summary>
    void DrawRelation(KitCanvas canvas, FactionRow row, UiRect r, float s)
    {
        int current = _overrides.TryGetValue(row.Id, out int set) ? set : row.Default;
        var slider = MeitouCustomStartPanel.Captioned(canvas, r, row.Name, s);
        ulong id = KitMotion.Id(SliderScope, row.Id);
        var ink = Ink(canvas, current);
        int next = (int)canvas.SteppedSlider(id, slider, current, MinRelation, MaxRelation, 1, FormatRelation, valueInk: ink, valueWidth: 70);
        if (next == current) return;

        if (next == row.Default) _overrides.Remove(row.Id);
        else _overrides[row.Id] = next;
    }

    /// <summary>
    /// A relation as a signed whole number.
    /// </summary>
    static string FormatRelation(float value) => ((int)value).ToString("+0;-0;0", CultureInfo.InvariantCulture);

    /// <summary>
    /// The value ink of <paramref name="relation"/>: hostile at or below <see cref="FactionRelations.HostileThreshold"/>, allied at or above
    /// <see cref="FactionRelations.AllyThreshold"/>, else the slider's own.
    /// </summary>
    static Vector4? Ink(KitCanvas canvas, int relation)
    {
        if (relation <= FactionRelations.HostileThreshold) return canvas.Tokens.BadBright;
        if (relation >= FactionRelations.AllyThreshold) return canvas.Tokens.Good;

        return null;
    }

    #endregion
}
