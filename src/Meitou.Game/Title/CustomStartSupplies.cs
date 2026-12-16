using System.Globalization;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Title;

/// <summary>
/// The Supplies tab of the custom start (<see cref="MeitouCustomStartPanel"/>): the active character's supplies (<see cref="StartKit.Supplies"/>)
/// on the left, each with its quantity (0 takes it off), beside a searchable list of the named ITEM records (food, first aid, building materials,
/// tools and the rest) on the right, a click on one adding a unit.
/// </summary>
internal sealed class CustomStartSupplies
{
    #region Items

    /// <summary>
    /// The highest quantity of one supply.
    /// </summary>
    const int MaxQuantity = 200;

    /// <summary>
    /// The <c>item function</c>s left out of the list: blank blueprint look templates (11), money (14) and severed limbs (17).
    /// </summary>
    static readonly HashSet<int> ExcludedFunctions = [11, 14, 17];

    /// <summary>
    /// The database <see cref="_items"/> was made from.
    /// </summary>
    GameDatabase? _database;

    /// <summary>
    /// The offered ITEM records, sorted by name, with their category as detail.
    /// </summary>
    List<CustomStartChoice> _items = [];

    /// <summary>
    /// The offered ITEM records of <paramref name="db"/>, made once per database.
    /// </summary>
    IReadOnlyList<CustomStartChoice> Items(GameDatabase db)
    {
        if (ReferenceEquals(_database, db)) return _items;

        _database = db;
        _items = [.. db.OfType(FcsRecordType.Item)
            .Where(r => r.Name.Length > 0 && !ExcludedFunctions.Contains(r.GetInt("item function")))
            .Select(r => new CustomStartChoice(r.StringId, ShownText.Record(r.StringId, r.Name), CategoryOf(r)))
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(c => c.Id, StringComparer.Ordinal)];
        return _items;
    }

    /// <summary>
    /// The shown category of an ITEM by its <c>item function</c> (the FCS editor's <c>ItemFunction</c>): first aid and splint kits, food and raw
    /// food, tools; empty for the rest (building materials among them).
    /// </summary>
    static string CategoryOf(GameRecord r) => r.GetInt("item function") switch
    {
        1 or 2 => Loc.Tr("First Aid"),
        3 or 15 => Loc.Tr("Food"),
        9 => Loc.Tr("Tools"),
        _ => "",
    };

    /// <summary>
    /// The shown name of ITEM <paramref name="id"/>; the id itself when it is not offered.
    /// </summary>
    string NameOf(GameDatabase db, string id) => Items(db).FirstOrDefault(c => c.Id == id)?.Name ?? id;

    #endregion

    #region Drawing

    /// <summary>
    /// The search box of the item list.
    /// </summary>
    static readonly ulong IdSearch = KitMotion.Id(0x8480u);

    /// <summary>
    /// The search box's clear button.
    /// </summary>
    static readonly ulong IdSearchClear = KitMotion.Id(0x8481u);

    /// <summary>
    /// The scroll of the picked supplies.
    /// </summary>
    static readonly ulong IdPickedScroll = KitMotion.Id(0x8482u);

    /// <summary>
    /// The scroll of the item list.
    /// </summary>
    static readonly ulong IdItemScroll = KitMotion.Id(0x8483u);

    /// <summary>
    /// The scopes of the quantity sliders (by row) and of the item list's rows.
    /// </summary>
    const uint QuantityScope = 0x8484u, ItemRowScope = 0x8485u;

    /// <summary>
    /// The entries of the item list matching <see cref="_search"/>.
    /// </summary>
    readonly List<CustomStartChoice> _shown = [];

    /// <summary>
    /// The live search of the item list.
    /// </summary>
    string _search = "";

    /// <summary>
    /// Whether the Supplies tab is shown in place of the inventory pickers and the skills.
    /// </summary>
    public bool Open { get; set; }

    /// <summary>
    /// Whether the tab's search box is being edited (the dialog then leaves Escape and Enter to it).
    /// </summary>
    public bool OwnsEdit(KitInput input) => input.EditingId == IdSearch;

    /// <summary>
    /// Draws the tab in <paramref name="r"/> for the active character's <paramref name="supplies"/>: the picked supplies on the left, the item
    /// list on the right.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, List<StartSupply> supplies, UiRect r, float s)
    {
        if (player.Frontend.GameData is not { } db) return;

        float pickedW = MathF.Round(r.Width * 0.4f);
        float gap = 10f * s;
        DrawPicked(canvas, db, supplies, new UiRect(r.X, r.Y, pickedW, r.Height), s);
        DrawItems(canvas, db, supplies, new UiRect(r.X + pickedW + gap, r.Y, r.Width - pickedW - gap, r.Height), s);
    }

    /// <summary>
    /// The picked supplies, one quantity slider each under its name, scrolled in whole rows; None when there are none.
    /// </summary>
    void DrawPicked(KitCanvas canvas, GameDatabase db, List<StartSupply> supplies, UiRect r, float s)
    {
        canvas.Well(r, 6f);
        if (supplies.Count == 0)
        {
            canvas.DrawCenteredText(Loc.Tr("None"), r, 12f * s, canvas.Tokens.GreyedBright);
            return;
        }

        float step = 48f * s;
        int visible = Math.Max(1, (int)((r.Height - 8f * s) / step));
        float content = supplies.Count * step + 8f * s;
        float scroll = canvas.Input.Scroll(IdPickedScroll, r, content, step, barPadY: 4f * s, barHitW: 14f * s);
        int first = (int)MathF.Round(scroll / step);

        for (int i = first; i < Math.Min(first + visible, supplies.Count); i++)
        {
            var rowR = new UiRect(r.X + 10f * s, r.Y + 4f * s + (i - first) * step + 2f * s, r.Width - 28f * s, 44f * s);
            if (!DrawSupply(canvas, db, supplies, i, rowR, s)) break;
        }

        MeitouDialogWidgets.DrawScrollbar(canvas, IdPickedScroll, r, content);
    }

    /// <summary>
    /// One picked supply's name and quantity slider; false when the slider took it off the list.
    /// </summary>
    bool DrawSupply(KitCanvas canvas, GameDatabase db, List<StartSupply> supplies, int index, UiRect r, float s)
    {
        var supply = supplies[index];
        string name = canvas.Renderer.FitText(NameOf(db, supply.Item), r.Width - 4f * s, 10.5f * s);
        var slider = MeitouCustomStartPanel.Captioned(canvas, r, name, s);

        ulong id = KitMotion.Id(QuantityScope, index);
        int next = (int)canvas.SteppedSlider(id, slider, supply.Quantity, 0, MaxQuantity, 1, FormatQuantity, valueWidth: 70);
        if (next == supply.Quantity) return true;

        if (next > 0)
        {
            supplies[index] = supply with { Quantity = next };
            return true;
        }

        supplies.RemoveAt(index);
        return false;
    }

    /// <summary>
    /// A supply's quantity.
    /// </summary>
    static string FormatQuantity(float value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The item list's search box and rows; a click adds a unit of the item to <paramref name="supplies"/>.
    /// </summary>
    void DrawItems(KitCanvas canvas, GameDatabase db, List<StartSupply> supplies, UiRect r, float s)
    {
        float searchH = 28f * s;
        _search = MeitouDialogWidgets.DrawSearchBox(canvas, IdSearch, IdSearchClear, new UiRect(r.X, r.Y, r.Width, searchH), _search,
            Loc.Tr("Search..."), s);

        var listR = new UiRect(r.X, r.Y + searchH + 6f * s, r.Width, MathF.Max(40f * s, r.Height - searchH - 6f * s));
        canvas.Well(listR, 6f);
        Filter(db);

        var (clicked, _) = MeitouDialogWidgets.DrawRowList(canvas, IdItemScroll, ItemRowScope, listR, _shown.Count, 30f * s,
            i => IndexOf(supplies, _shown[i].Id!) >= 0,
            (i, rowR, selected) => MeitouCustomStartPanel.DrawOptionRow(canvas, _shown[i], rowR, selected, s), s);

        if (clicked >= 0) AddUnit(supplies, _shown[clicked].Id!);
    }

    /// <summary>
    /// Fills <see cref="_shown"/> with the offered items whose name or category matches <see cref="_search"/>.
    /// </summary>
    void Filter(GameDatabase db)
    {
        _shown.Clear();
        string query = _search.Trim();
        foreach (var item in Items(db))
        {
            bool matches = query.Length == 0
                || item.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || item.Detail.Contains(query, StringComparison.CurrentCultureIgnoreCase);
            if (matches) _shown.Add(item);
        }
    }

    /// <summary>
    /// Adds a unit of ITEM <paramref name="id"/> to <paramref name="supplies"/>: one more of its supply (up to <see cref="MaxQuantity"/>), else a new
    /// supply of one at the end.
    /// </summary>
    static void AddUnit(List<StartSupply> supplies, string id)
    {
        int index = IndexOf(supplies, id);
        if (index < 0)
        {
            supplies.Add(new StartSupply { Item = id });
            return;
        }

        var supply = supplies[index];
        supplies[index] = supply with { Quantity = Math.Min(supply.Quantity + 1, MaxQuantity) };
    }

    /// <summary>
    /// The place of ITEM <paramref name="id"/>'s supply in <paramref name="supplies"/>; -1 when it has none.
    /// </summary>
    static int IndexOf(List<StartSupply> supplies, string id) => supplies.FindIndex(supply => supply.Item == id);

    #endregion
}
