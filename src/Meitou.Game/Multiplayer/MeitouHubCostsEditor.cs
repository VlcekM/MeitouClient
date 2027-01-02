using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Meitou.Data;
using Meitou.Data.Gameplay.Economy;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Title;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation.Progression;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Graphical modal editor for the Host game screen's <c>--hub-costs</c> rule: edits Cats and required item quantities across Hub restoration
/// tiers 1 to 5, resolves item names from the active <see cref="GameDatabase"/>, and serializes only customised tiers back to JSON.
/// </summary>
internal sealed class MeitouHubCostsEditor
{
    #region Constants and state

    /// <summary>
    /// Logical modal dimensions and spacing metrics in Meitou UI units.
    /// </summary>
    const float LogicalWidth = 820f, LogicalHeight = 580f, HeaderHeight = 42f, FooterHeight = 48f, Pad = 14f, FieldHeight = 30f, RowHeight = 34f;

    /// <summary>
    /// Number of Hub restoration tiers and maximum cost entries per tier (matches <see cref="ProgressionRules.Parse"/>).
    /// </summary>
    const int TierCount = 5, MaxEntriesPerTier = 64, DefaultAddedQuantity = 10;

    /// <summary>
    /// Stable widget ids for <see cref="KitInput"/> (reserved <c>0x8CE</c> / <c>0x8CF</c> block).
    /// </summary>
    static readonly ulong IdClose = KitMotion.Id(0x8CE0u), IdTierTabs = KitMotion.Id(0x8CE1u), IdCatsInput = KitMotion.Id(0x8CE2u),
        IdResetTier = KitMotion.Id(0x8CE3u), IdItemScroll = KitMotion.Id(0x8CE4u), IdPickerSearch = KitMotion.Id(0x8CE5u),
        IdPickerClear = KitMotion.Id(0x8CE6u), IdPickerScroll = KitMotion.Id(0x8CE7u), IdResetAll = KitMotion.Id(0x8CE8u),
        IdCancel = KitMotion.Id(0x8CE9u), IdApply = KitMotion.Id(0x8CEAu);

    /// <summary>
    /// Widget id scopes for per-row quantity inputs, remove buttons, and picker rows.
    /// </summary>
    const uint QtyScope = 0x8CF0u, RemoveScope = 0x8CF4u, PickerRowScope = 0x8CF8u;

    /// <summary>
    /// One editable item cost row inside a tier bill.
    /// </summary>
    sealed class CostRow(string id, string qtyText)
    {
        /// <summary>
        /// FCS record string id of the item.
        /// </summary>
        public string Id { get; } = id;

        /// <summary>
        /// Current text in the row's quantity input box.
        /// </summary>
        public string QtyText { get; set; } = qtyText;
    }

    /// <summary>
    /// Editable draft of one tier's Cats and item requirements.
    /// </summary>
    sealed class TierDraft(string catsText, List<CostRow> items)
    {
        /// <summary>
        /// Current text in the tier's Cats input box.
        /// </summary>
        public string CatsText { get; set; } = catsText;

        /// <summary>
        /// Ordered item cost rows for this tier.
        /// </summary>
        public List<CostRow> Items { get; } = items;
    }

    /// <summary>
    /// Default tier bills parsed once from <see cref="ProgressionRules.Parse"/>.
    /// </summary>
    static readonly IReadOnlyList<IReadOnlyDictionary<string, int>> DefaultBills = ProgressionRules.Parse("{}");

    /// <summary>
    /// Whether the modal is currently open.
    /// </summary>
    public bool IsOpen { get; private set; }

    /// <summary>
    /// Active tier tab index (0..4 for Tiers 1..5).
    /// </summary>
    int _tier;

    /// <summary>
    /// Editable drafts for all five tiers.
    /// </summary>
    TierDraft[] _drafts = [];

    /// <summary>
    /// Live search query for the right-hand item picker.
    /// </summary>
    string _pickerSearch = "";

    /// <summary>
    /// Cached sorted list of inventory item records from the loaded <see cref="GameDatabase"/>.
    /// </summary>
    List<(string Id, string Name)>? _catalog;

    /// <summary>
    /// Database instance <see cref="_catalog"/> was built from.
    /// </summary>
    GameDatabase? _catalogDb;

    /// <summary>
    /// Callback invoked with the serialized JSON string (empty when all tiers match defaults) on Apply.
    /// </summary>
    Action<string>? _onApply;

    #endregion

    #region Entry points

    /// <summary>
    /// Opens the modal populated from the current <c>--hub-costs</c> JSON string (blank or invalid falls back to defaults).
    /// </summary>
    public void Open(string currentJson, Action<string> onApply)
    {
        var bills = ParseOrDefault(currentJson);
        _drafts = new TierDraft[TierCount];
        for (int i = 0; i < TierCount; i++) _drafts[i] = DraftFromBill(bills[i]);

        _tier = 0;
        _pickerSearch = "";
        _onApply = onApply;
        IsOpen = true;
    }

    /// <summary>
    /// Closes the modal and cancels any active text edit owned by it.
    /// </summary>
    public void Close(KitInput? input = null)
    {
        if (input is not null && OwnsTextEdit(input.EditingId)) input.CancelEdit();
        IsOpen = false;
        _onApply = null;
    }

    /// <summary>
    /// Handles Escape and Enter while the modal is open; returns true when consumed.
    /// </summary>
    public bool HandleKey(KitInput input, Key key)
    {
        if (!IsOpen) return false;

        if (OwnsTextEdit(input.EditingId))
        {
            if (key == Key.Escape) input.CancelEdit();
            else if (key == Key.Enter) input.CommitEdit();
            else return false;

            return true;
        }

        if (key == Key.Escape)
        {
            Close(input);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="editingId"/> belongs to a text box inside this modal.
    /// </summary>
    public bool OwnsTextEdit(ulong editingId)
    {
        if (editingId == 0) return false;
        if (editingId == IdCatsInput || editingId == IdPickerSearch) return true;

        int rows = _tier >= 0 && _tier < _drafts.Length ? _drafts[_tier].Items.Count : 0;
        for (int i = 0; i < rows; i++)
            if (KitMotion.Id(QtyScope, i) == editingId) return true;

        return false;
    }

    /// <summary>
    /// Draws the modal overlay when open; returns true while open.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH)
    {
        if (!IsOpen) return false;

        var db = player.GameDb?.Invoke();
        EnsureCatalog(db);

        float prevScale = canvas.Scale;
        float s = MeitouDialogWidgets.ComputeScale(viewportW, viewportH, LogicalWidth, LogicalHeight);
        canvas.Scale = s;

        MeitouDialogWidgets.DrawBackdrop(canvas, viewportW, viewportH, 0.56f);

        float winW = MathF.Round(LogicalWidth * s), winH = MathF.Round(LogicalHeight * s);
        var winR = new UiRect(MathF.Round((viewportW - winW) * 0.5f), MathF.Round((viewportH - winH) * 0.5f), winW, winH);
        canvas.Input.RegisterOverlayHitArea(winR);
        canvas.Plate(winR, canvas.Tokens.RadiusCard, dropShadow: true);

        if (MeitouDialogWidgets.DrawDialogHeader(canvas, IdClose, Loc.Tr("Hub tier costs"), winR, HeaderHeight, Pad, s))
            Close(canvas.Input);

        if (IsOpen)
        {
            var bodyR = new UiRect(winR.X + Pad * s, winR.Y + (HeaderHeight + 10f) * s, winR.Width - Pad * 2f * s,
                winR.Height - (HeaderHeight + FooterHeight + 20f) * s);
            DrawBody(canvas, db, bodyR, s);
            DrawFooter(canvas, winR, s);
        }

        canvas.Scale = prevScale;
        return true;
    }

    #endregion

    #region Drawing

    /// <summary>
    /// Draws the tier selector tabs, Cats row, and two-column item list and picker.
    /// </summary>
    void DrawBody(KitCanvas canvas, GameDatabase? db, UiRect r, float s)
    {
        float tabH = FieldHeight * s, gap = 10f * s;
        string[] labels = new string[TierCount];
        for (int i = 0; i < TierCount; i++)
        {
            bool custom = !MatchesDefault(i);
            labels[i] = custom ? Loc.Tr("Tier {1} *", i + 1) : Loc.Tr("Tier {1}", i + 1);
        }

        int chosen = canvas.SegmentedSwitch(IdTierTabs, new UiRect(r.X, r.Y, r.Width, tabH), labels, _tier);
        if (chosen != _tier)
        {
            if (OwnsTextEdit(canvas.Input.EditingId)) canvas.Input.CommitEdit();
            _tier = chosen;
        }

        float catsY = r.Y + tabH + gap;
        DrawCatsRow(canvas, new UiRect(r.X, catsY, r.Width, FieldHeight * s), s);

        float colsY = catsY + FieldHeight * s + gap;
        float colsH = MathF.Max(120f * s, r.Y + r.Height - colsY);
        float colGap = 12f * s;
        float leftW = MathF.Round((r.Width - colGap) * 0.56f);
        var leftR = new UiRect(r.X, colsY, leftW, colsH);
        var rightR = new UiRect(r.X + leftW + colGap, colsY, r.Width - leftW - colGap, colsH);

        DrawItemsColumn(canvas, db, leftR, s);
        DrawPickerColumn(canvas, rightR, s);
    }

    /// <summary>
    /// Draws the Cats input field and Reset tier button for the active tier.
    /// </summary>
    void DrawCatsRow(KitCanvas canvas, UiRect r, float s)
    {
        var draft = _drafts[_tier];
        float labelPx = 12f * s;
        string catsLabel = Loc.Tr("Cats");
        float labelW = MathF.Max(56f * s, canvas.Renderer.MeasureText(catsLabel, labelPx) + 12f * s);
        float labelY = r.Y + (r.Height - canvas.Renderer.LineHeight(labelPx)) * 0.5f;
        canvas.Renderer.DrawText(catsLabel, r.X + 2f * s, labelY, labelPx, canvas.Tokens.BrassLight, 0.7f * s, uppercase: true);

        float inputW = 190f * s;
        var inputR = new UiRect(r.X + labelW, r.Y, inputW, r.Height);
        string typed = MeitouDialogWidgets.DrawTextInput(canvas, IdCatsInput, inputR, draft.CatsText, "0", s, 13f);
        if (typed != draft.CatsText) draft.CatsText = DigitsOnly(typed);

        float resetW = 124f * s;
        var resetR = new UiRect(r.X + r.Width - resetW, r.Y, resetW, r.Height);
        if (canvas.ForgedButton(IdResetTier, resetR, Loc.Tr("Reset tier"), disabled: MatchesDefault(_tier), fontSize: 11f))
        {
            if (OwnsTextEdit(canvas.Input.EditingId)) canvas.Input.CancelEdit();
            _drafts[_tier] = DraftFromBill(DefaultBills[_tier]);
        }
    }

    /// <summary>
    /// Draws the left column: active tier's required items with editable quantities and remove buttons.
    /// </summary>
    void DrawItemsColumn(KitCanvas canvas, GameDatabase? db, UiRect r, float s)
    {
        var draft = _drafts[_tier];
        float labelH = 18f * s;
        float px = 11f * s;
        string heading = Loc.Tr("Required items ({1})", draft.Items.Count);
        canvas.Renderer.DrawText(heading, r.X + 2f * s, r.Y + (labelH - canvas.Renderer.LineHeight(px)) * 0.5f, px,
            canvas.Tokens.BrassLight, 0.8f * s, uppercase: true);

        var wellR = new UiRect(r.X, r.Y + labelH + 4f * s, r.Width, MathF.Max(60f * s, r.Height - labelH - 4f * s));
        canvas.Well(wellR, 6f);
        if (draft.Items.Count == 0)
        {
            canvas.DrawCenteredText(Loc.Tr("No items required for this tier."), wellR, 11.5f * s, canvas.Tokens.GreyedBright);
            return;
        }

        float padIn = 6f * s, rowH = RowHeight * s, rowGap = 4f * s;
        float contentH = padIn * 2f + draft.Items.Count * (rowH + rowGap) - rowGap;
        float scroll = canvas.Input.Scroll(IdItemScroll, wellR, contentH, rowH, barPadY: 4f * s, barHitW: 14f * s);
        float innerW = wellR.Width - padIn * 2f - (contentH > wellR.Height + 1f ? 10f * s : 0f);

        int removeIndex = -1;
        canvas.Renderer.PushClip(wellR);
        for (int i = 0; i < draft.Items.Count; i++)
        {
            float ry = wellR.Y + padIn + i * (rowH + rowGap) - scroll;
            if (ry + rowH < wellR.Y || ry > wellR.Y + wellR.Height) continue;

            if (DrawCostRow(canvas, db, draft.Items[i], i, new UiRect(wellR.X + padIn, ry, innerW, rowH), s))
                removeIndex = i;
        }

        canvas.Renderer.PopClip();
        MeitouDialogWidgets.DrawScrollbar(canvas, IdItemScroll, wellR, contentH);

        if (removeIndex < 0) return;

        if (OwnsTextEdit(canvas.Input.EditingId)) canvas.Input.CancelEdit();
        draft.Items.RemoveAt(removeIndex);
    }

    /// <summary>
    /// Draws one required item row with its resolved name, numeric quantity input, and remove button; returns true when removed.
    /// </summary>
    static bool DrawCostRow(KitCanvas canvas, GameDatabase? db, CostRow item, int index, UiRect rowR, float s)
    {
        var t = canvas.Tokens;
        canvas.Renderer.Rect(rowR, UiTokens.Rgba(24, 19, 16, 0.65f), 4f * s, t.PlateRimSoft, 1f * s);

        float removeW = 26f * s, qtyW = 86f * s, gap = 6f * s, padX = 8f * s;
        float removeX = rowR.X + rowR.Width - padX - removeW;
        float qtyX = removeX - gap - qtyW;
        float nameW = MathF.Max(40f * s, qtyX - rowR.X - padX - gap);

        string name = ItemLabel(db, item.Id);
        float namePx = 12f * s;
        float nameY = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(namePx)) * 0.5f;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(name, nameW, namePx), rowR.X + padX, nameY, namePx, t.PaperLight);

        float ctrlH = 26f * s, ctrlY = rowR.Y + (rowR.Height - ctrlH) * 0.5f;
        var qtyR = new UiRect(qtyX, ctrlY, qtyW, ctrlH);
        string typed = MeitouDialogWidgets.DrawTextInput(canvas, KitMotion.Id(QtyScope, index), qtyR, item.QtyText, "0", s, 12f);
        if (typed != item.QtyText) item.QtyText = DigitsOnly(typed);

        var remR = new UiRect(removeX, ctrlY, removeW, ctrlH);
        var (clicked, hovered, _, drawR, _) = canvas.ForgedButtonFrame(KitMotion.Id(RemoveScope, index), remR, danger: true,
            tooltip: Loc.Tr("Remove"));
        MeitouDialogWidgets.DrawCrossGlyph(canvas.Renderer, drawR, 4f * s, 1.5f * s, hovered ? t.PaperLight : t.BadBright);
        return clicked;
    }

    /// <summary>
    /// Draws the right column: searchable inventory item picker to add items to the active tier.
    /// </summary>
    void DrawPickerColumn(KitCanvas canvas, UiRect r, float s)
    {
        float labelH = 18f * s, px = 11f * s;
        canvas.Renderer.DrawText(Loc.Tr("Add item"), r.X + 2f * s, r.Y + (labelH - canvas.Renderer.LineHeight(px)) * 0.5f, px,
            canvas.Tokens.BrassLight, 0.8f * s, uppercase: true);

        float searchY = r.Y + labelH + 4f * s, searchH = FieldHeight * s;
        _pickerSearch = MeitouDialogWidgets.DrawSearchBox(canvas, IdPickerSearch, IdPickerClear,
            new UiRect(r.X, searchY, r.Width, searchH), _pickerSearch, Loc.Tr("Search"), s);

        var listR = new UiRect(r.X, searchY + searchH + 6f * s, r.Width, MathF.Max(60f * s, r.Y + r.Height - (searchY + searchH + 6f * s)));
        canvas.Well(listR, 6f);

        var draft = _drafts[_tier];
        bool atLimit = draft.Items.Count >= MaxEntriesPerTier - 1;
        var matches = FilteredCatalog(draft);
        if (matches.Count == 0)
        {
            canvas.DrawCenteredText(Loc.Tr("No matching items."), listR, 11.5f * s, canvas.Tokens.GreyedBright);
            return;
        }

        var (clicked, _) = MeitouDialogWidgets.DrawRowList(canvas, IdPickerScroll, PickerRowScope, listR, matches.Count, 28f * s,
            static _ => false,
            (i, rowR, _) =>
            {
                float rowPx = 11.5f * s;
                float ry = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(rowPx)) * 0.5f;
                var col = atLimit ? canvas.Tokens.GreyedBright : canvas.Tokens.Main;
                canvas.Renderer.DrawText(canvas.Renderer.FitText(matches[i].Name, rowR.Width - 14f * s, rowPx), rowR.X + 8f * s, ry, rowPx, col);
            }, s);

        if (clicked >= 0 && !atLimit)
            draft.Items.Add(new CostRow(matches[clicked].Id, DefaultAddedQuantity.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>
    /// Draws the modal footer: Reset all, validation warning if any tier is empty, Cancel, and Apply.
    /// </summary>
    void DrawFooter(KitCanvas canvas, UiRect winR, float s)
    {
        float footH = FooterHeight * s, footY = winR.Y + winR.Height - footH;
        canvas.Rule(winR.X + 1f, footY, winR.Width - 2f);

        float btnH = 30f * s, btnY = footY + (footH - btnH) * 0.5f, gap = 8f * s;
        float resetW = 118f * s, applyW = 116f * s, cancelW = 104f * s;

        var resetR = new UiRect(winR.X + Pad * s, btnY, resetW, btnH);
        bool anyCustom = Enumerable.Range(0, TierCount).Any(i => !MatchesDefault(i));
        if (canvas.ForgedButton(IdResetAll, resetR, Loc.Tr("Reset all"), disabled: !anyCustom, fontSize: 11.5f))
        {
            if (OwnsTextEdit(canvas.Input.EditingId)) canvas.Input.CancelEdit();
            for (int i = 0; i < TierCount; i++) _drafts[i] = DraftFromBill(DefaultBills[i]);
        }

        int invalidTier = FirstEmptyTier();
        var applyR = new UiRect(winR.X + winR.Width - Pad * s - applyW, btnY, applyW, btnH);
        var cancelR = new UiRect(applyR.X - gap - cancelW, btnY, cancelW, btnH);

        if (invalidTier >= 0)
        {
            string warn = Loc.Tr("Tier {1} needs at least one cost above 0.", invalidTier + 1);
            var warnR = new UiRect(resetR.X + resetR.Width + gap, footY + 4f * s, cancelR.X - resetR.X - resetR.Width - gap * 2f, footH - 8f * s);
            canvas.DrawCenteredText(canvas.Renderer.FitText(warn, warnR.Width, 11.5f * s), warnR, 11.5f * s, canvas.Tokens.BadBright);
        }

        if (canvas.ForgedButton(IdCancel, cancelR, Loc.Tr("Cancel"), fontSize: 12f)) Close(canvas.Input);

        if (canvas.PaperButton(IdApply, applyR, Loc.Tr("Apply"), disabled: invalidTier >= 0, fontSize: 12.5f))
        {
            if (OwnsTextEdit(canvas.Input.EditingId)) canvas.Input.CommitEdit();
            string json = SerializeChanges();
            var callback = _onApply;
            Close(canvas.Input);
            callback?.Invoke(json);
        }
    }

    #endregion

    #region Data and serialization

    /// <summary>
    /// Parses <paramref name="json"/> with <see cref="ProgressionRules.Parse"/>, falling back to <see cref="DefaultBills"/> when blank or invalid.
    /// </summary>
    static IReadOnlyList<IReadOnlyDictionary<string, int>> ParseOrDefault(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return DefaultBills;

        try
        {
            return ProgressionRules.Parse(json);
        }
        catch (ArgumentException)
        {
            return DefaultBills;
        }
    }

    /// <summary>
    /// Builds an editable <see cref="TierDraft"/> from a tier's bill dictionary.
    /// </summary>
    static TierDraft DraftFromBill(IReadOnlyDictionary<string, int> bill)
    {
        int cats = bill.GetValueOrDefault("cats", 0);
        var items = new List<CostRow>();
        foreach (var (id, qty) in bill)
            if (id != "cats" && qty > 0) items.Add(new CostRow(id, qty.ToString(CultureInfo.InvariantCulture)));

        return new TierDraft(cats.ToString(CultureInfo.InvariantCulture), items);
    }

    /// <summary>
    /// Builds a normalized bill dictionary for tier <paramref name="index"/> (including non-zero Cats and positive item rows).
    /// </summary>
    Dictionary<string, int> BuildBill(int index)
    {
        var draft = _drafts[index];
        var bill = new Dictionary<string, int>(StringComparer.Ordinal);
        int cats = ParseNonNegative(draft.CatsText);
        if (cats > 0) bill["cats"] = cats;

        foreach (var row in draft.Items)
        {
            int qty = ParseNonNegative(row.QtyText);
            if (qty > 0 && !bill.ContainsKey(row.Id)) bill[row.Id] = qty;
        }

        return bill;
    }

    /// <summary>
    /// Whether tier <paramref name="index"/> matches its default bill in <see cref="DefaultBills"/>.
    /// </summary>
    bool MatchesDefault(int index)
    {
        var cur = BuildBill(index);
        var def = DefaultBills[index];
        int defCount = 0;
        foreach (var (id, qty) in def)
        {
            if (qty <= 0) continue;
            defCount++;
            if (cur.GetValueOrDefault(id, 0) != qty) return false;
        }

        return cur.Count == defCount;
    }

    /// <summary>
    /// Index of the first tier with no positive cost entry, or -1 when all five tiers are valid.
    /// </summary>
    int FirstEmptyTier()
    {
        for (int i = 0; i < TierCount; i++)
            if (BuildBill(i).Count == 0) return i;

        return -1;
    }

    /// <summary>
    /// Serializes only customised tiers into a compact <c>--hub-costs</c> JSON object, or empty when every tier matches defaults.
    /// </summary>
    string SerializeChanges()
    {
        var overrides = new Dictionary<string, Dictionary<string, int>>();
        for (int i = 0; i < TierCount; i++)
            if (!MatchesDefault(i)) overrides[(i + 1).ToString(CultureInfo.InvariantCulture)] = BuildBill(i);

        return overrides.Count == 0 ? "" : JsonSerializer.Serialize(overrides);
    }

    /// <summary>
    /// Populates <see cref="_catalog"/> once per <see cref="GameDatabase"/> with all inventory item records sorted by display name.
    /// </summary>
    void EnsureCatalog(GameDatabase? db)
    {
        if (ReferenceEquals(db, _catalogDb) && _catalog is not null) return;

        _catalogDb = db;
        _catalog = [];
        if (db is null) return;

        foreach (var record in db.Records.Values)
        {
            if (!VendorList.IsItemType(record.Type) || string.IsNullOrWhiteSpace(record.Name)) continue;
            _catalog.Add((record.StringId, ShownText.Record(record.StringId, record.Name)));
        }

        _catalog.Sort(static (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Returns catalog items not already present in <paramref name="draft"/> that match <see cref="_pickerSearch"/>.
    /// </summary>
    List<(string Id, string Name)> FilteredCatalog(TierDraft draft)
    {
        if (_catalog is null || _catalog.Count == 0) return [];

        var present = new HashSet<string>(draft.Items.Select(static r => r.Id), StringComparer.Ordinal);
        string query = _pickerSearch.Trim();
        var result = new List<(string Id, string Name)>();
        foreach (var entry in _catalog)
        {
            if (present.Contains(entry.Id)) continue;
            if (query.Length > 0 && !entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !entry.Id.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;

            result.Add(entry);
            if (result.Count >= 200) break;
        }

        return result;
    }

    /// <summary>
    /// Display name for item record <paramref name="id"/>, falling back to <paramref name="id"/> when not found.
    /// </summary>
    static string ItemLabel(GameDatabase? db, string id) =>
        db?.Find(id) is { Name.Length: > 0 } record ? ShownText.Record(id, record.Name) : id;

    /// <summary>
    /// Strips non-ASCII-digit characters from a numeric quantity input.
    /// </summary>
    static string DigitsOnly(string text)
    {
        var chars = new char[text.Length];
        int n = 0;
        foreach (char c in text)
            if (c is >= '0' and <= '9') chars[n++] = c;

        return new string(chars, 0, n);
    }

    /// <summary>
    /// Parses a non-negative integer from <paramref name="text"/>, clamping overflow to <see cref="int.MaxValue"/>.
    /// </summary>
    static int ParseNonNegative(string text)
    {
        if (text.Length == 0) return 0;
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value)) return value;
        return int.MaxValue;
    }

    #endregion
}
