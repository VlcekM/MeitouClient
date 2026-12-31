using System.Globalization;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Economy;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Dedicated Meitou UI panel for multiplayer faction barter and player shop counters (<see cref="ExchangeView"/>), drawn inside the standalone
/// <see cref="MeitouExchangeWindow"/>. Includes item icons, a searchable all-items buy-order catalog, and quick price/quantity controls.
/// </summary>
sealed class OverviewExchangePanel
{
    #region State

    /// <summary>
    /// Base widget id for exchange controls; distinct from <see cref="OverviewClanTab"/>'s ids.
    /// </summary>
    const uint BaseId = 0x7400u;

    /// <summary>
    /// Default unit price staged when first opening a shop counter so clicking Buy order or Sell immediately sets a valid price.
    /// </summary>
    const int DefaultShopPrice = 100;

    /// <summary>
    /// Maximum number of catalog rows shown in the all-items buy order picker before requiring a narrower search.
    /// </summary>
    const int MaxCatalogRows = 80;

    /// <summary>
    /// Last revision synced into <see cref="_price"/> for barter money updates.
    /// </summary>
    int _syncedRevision = -1;

    /// <summary>
    /// Whether the panel was in shop mode on the previous frame (resets default shop price when entering shop mode).
    /// </summary>
    bool _wasShop;

    /// <summary>
    /// Local cats input value (barter) or unit price input value (shop counter).
    /// </summary>
    int _price;

    /// <summary>
    /// Local buy order quantity input value (shop counter).
    /// </summary>
    int _count = 1;

    /// <summary>
    /// Whether shop listings use each item's default game value instead of the manual <see cref="_price"/> field.
    /// </summary>
    bool _useDefaultPrice;

    /// <summary>
    /// Whether new buy orders stay open permanently until storage is full or funds run out.
    /// </summary>
    bool _permanentOrder;

    /// <summary>
    /// Bulk trade quantity selected in the customer shop view (<c>0</c> trades all available units).
    /// </summary>
    int _tradeQty = 1;

    /// <summary>
    /// Live search query for the shop owner's local storage &amp; bags item list.
    /// </summary>
    string _localSearch = "";

    /// <summary>
    /// Categories collapsed by the user in the shop owner's local storage &amp; bags list.
    /// </summary>
    readonly HashSet<MarketCategory> _collapsedLocalCategories = [];

    /// <summary>
    /// Categories expanded by the user in the shop owner's all-items catalog list.
    /// </summary>
    readonly HashSet<MarketCategory> _expandedCatalogCategories = [];

    /// <summary>
    /// Database instance <see cref="_priceConstants"/> was read from.
    /// </summary>
    GameDatabase? _constantsDb;

    /// <summary>
    /// Cached economy price constants for default item value calculations.
    /// </summary>
    PriceConstants? _priceConstants;

    /// <summary>
    /// Selected quality grade filter for shop sale prices and buy orders (<see cref="ShopQuality.Any"/> for any quality, or <c>0..5</c>).
    /// </summary>
    sbyte _qualityGrade = ShopQuality.Any;

    /// <summary>
    /// When true and <see cref="_qualityGrade"/> is <c>0..4</c>, sale prices and buy orders require an exact grade match rather than grade or
    /// higher. Defaults to exact so selecting a tier targets that tier alone unless switched to "or higher".
    /// </summary>
    bool _exactQuality = true;

    /// <summary>
    /// True when the shop owner's left column is browsing all game items to add a buy order; false for items in the counter and bags.
    /// </summary>
    bool _browseCatalog;

    /// <summary>
    /// Live search query for the all-items buy-order catalog.
    /// </summary>
    string _catalogSearch = "";

    /// <summary>
    /// Cached tradeable item catalog sorted by name, rebuilt only when the loaded <see cref="GameDatabase"/> instance changes.
    /// </summary>
    GameDatabase? _catalogDb;

    /// <summary>
    /// Cached tradeable item entries for <see cref="_catalogDb"/>.
    /// </summary>
    List<CatalogItem> _catalogItems = [];

    /// <summary>
    /// Whether a revision-consuming command was already sent during this frame's draw pass.
    /// </summary>
    bool _sent;

    /// <summary>
    /// Currently inspected character stats, building info, or technology info text shown in the barter inspection strip; empty when hidden.
    /// </summary>
    string _inspectedInfo = "";

    /// <summary>
    /// True when the barter left column is browsing offerable technologies; false for characters, items, and property.
    /// </summary>
    bool _browseTechs;

    /// <summary>
    /// Live search query for the barter technology list.
    /// </summary>
    string _techSearch = "";

    /// <summary>
    /// One tradeable item in the all-items buy order catalog.
    /// </summary>
    readonly record struct CatalogItem(string Record, string Name, string Category, MarketCategory MarketCategory, FcsRecordType Type);

    /// <summary>
    /// One flattened row rendered in the categorized local storage or catalog list.
    /// </summary>
    readonly record struct ShopListRow(bool IsCategory, MarketCategory Category, int ItemCount, bool Expanded, int ItemIndex);

    #endregion

    #region Entry point

    /// <summary>
    /// Draws the active <paramref name="view"/> inside <paramref name="r"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, WorldSnapshot snapshot, ExchangeView view, UiRect r, float s)
    {
        _sent = false;
        if (view.Shop && !_wasShop)
        {
            _wasShop = true;
            if (_price <= 0) _price = DefaultShopPrice;
            if (_count <= 0) _count = 1;
        }
        else if (!view.Shop)
        {
            _wasShop = false;
            if (_syncedRevision != view.Revision)
            {
                _syncedRevision = view.Revision;
                _price = view.MyMoney;
            }
        }

        if (view.Shop) DrawShop(canvas, player, view, r, s);
        else DrawBarter(canvas, player, snapshot, view, r, s);
    }

    /// <summary>
    /// Sends a single revision-bound exchange command if none has been sent this frame.
    /// </summary>
    void Send(PlayerInterface player, ExchangeView view, int row, int price = 0, int count = 0, sbyte qualityGrade = ShopQuality.Any,
        bool exactQuality = false, bool permanent = false)
    {
        if (_sent) return;

        _sent = true;
        player.Say(new ExchangeCommand(-1, "", view.Revision, row, price, count)
        {
            Tick = player.Session.CommandTick,
            QualityGrade = qualityGrade,
            ExactQuality = exactQuality,
            Permanent = permanent,
        });
    }

    /// <summary>
    /// Sends a direct catalog shop order command for any item record if no command was sent this frame.
    /// </summary>
    void SendCatalogOrder(PlayerInterface player, ExchangeView view, string itemRecord, int price, int count, bool buyOrder,
        sbyte qualityGrade = ShopQuality.Any, bool exactQuality = false, bool permanent = false)
    {
        if (_sent || string.IsNullOrEmpty(view.Site)) return;

        _sent = true;
        player.Say(new ShopOrderCommand(view.Site, itemRecord, price, count, buyOrder)
        {
            Tick = player.Session.CommandTick,
            QualityGrade = qualityGrade,
            ExactQuality = exactQuality,
            Permanent = permanent,
        });
    }

    #endregion

    #region Barter

    /// <summary>
    /// Draws a two-column faction barter view: offerable assets and cats input on the left, live deal summary and Accept/Decline on the right.
    /// </summary>
    void DrawBarter(KitCanvas canvas, PlayerInterface player, WorldSnapshot snapshot, ExchangeView view, UiRect r, float s)
    {
        float gap = 14f * s;
        float leftW = MathF.Round((r.Width - gap) * 0.5f);
        var leftR = new UiRect(r.X, r.Y, leftW, r.Height);
        var rightR = new UiRect(r.X + leftW + gap, r.Y, r.Width - leftW - gap, r.Height);

        DrawBarterLeft(canvas, player, snapshot, view, leftR, s);
        DrawBarterRight(canvas, player, snapshot, view, rightR, s);
    }

    /// <summary>
    /// Draws the left barter column: cats input with balance, Assets / Technology mode tabs, and offerable assets or searchable technologies.
    /// </summary>
    void DrawBarterLeft(KitCanvas canvas, PlayerInterface player, WorldSnapshot snapshot, ExchangeView view, UiRect r, float s)
    {
        float headH = 18f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Add to offer"), new UiRect(r.X, r.Y, r.Width, headH), s);

        var wellR = new UiRect(r.X, r.Y + headH + 5f * s, r.Width, r.Height - headH - 5f * s);
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        float pad = 10f * s;
        float barH = 30f * s;
        var moneyBarR = new UiRect(wellR.X + pad, wellR.Y + pad, wellR.Width - pad * 2f, barH);
        DrawMoneyBar(canvas, player, snapshot, view, moneyBarR, s);

        float ruleY = moneyBarR.Y + barH + 8f * s;
        canvas.Rule(wellR.X + pad, ruleY, wellR.Width - pad * 2f, soft: true);

        float tabY = ruleY + 6f * s;
        float tabH = 26f * s;
        float tabGap = 6f * s;
        float contentW = wellR.Width - pad * 2f;
        float tabW = MathF.Round((contentW - tabGap) * 0.5f);
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 17u), new UiRect(wellR.X + pad, tabY, tabW, tabH), Loc.Tr("Assets"),
            selected: !_browseTechs, fontSize: 11f, uppercase: false))
            _browseTechs = false;

        if (canvas.ForgedButton(KitMotion.Id(BaseId + 18u), new UiRect(wellR.X + pad + tabW + tabGap, tabY, contentW - tabW - tabGap, tabH),
            Loc.Tr("Technology"), selected: _browseTechs, fontSize: 11f, uppercase: false))
            _browseTechs = true;

        float bodyTop = tabY + tabH + 6f * s;
        if (_browseTechs)
        {
            var techWellR = new UiRect(wellR.X, bodyTop, wellR.Width, MathF.Max(20f, wellR.Y + wellR.Height - bodyTop));
            DrawOfferableTechList(canvas, player, view, techWellR, s);
            return;
        }

        float hintH = 20f * s;
        bool holding = player.InventoryWindows.Held is not null;
        string hintText = holding
            ? Loc.Tr("Drop item here to add it to your offer.")
            : Loc.Tr("Drag and drop items from your inventory here to offer them.");
        float hintPx = 11f * s;
        var hintCol = holding ? canvas.Tokens.BrassLight : canvas.Tokens.GreyedBright;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(hintText, contentW, hintPx), wellR.X + pad,
            bodyTop + (hintH - canvas.Renderer.LineHeight(hintPx)) * 0.5f, hintPx, hintCol);

        float listTop = bodyTop + hintH + 3f * s;
        var listWellR = new UiRect(wellR.X, listTop, wellR.Width, MathF.Max(20f, wellR.Y + wellR.Height - listTop));
        DrawOfferableList(canvas, player, view, listWellR, s);
    }

    /// <summary>
    /// Draws the cats input row at the top of the left barter column: pressing Enter or clicking Set sends the amount to the server.
    /// </summary>
    void DrawMoneyBar(KitCanvas canvas, PlayerInterface player, WorldSnapshot snapshot, ExchangeView view, UiRect r, float s)
    {
        int setMoneyRow = FindRow(view, ExchangeRowKind.SetMoney);
        float px = 12.5f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;

        string catsLabel = Loc.Tr("Cats");
        float labelW = canvas.Renderer.DrawText(catsLabel, r.X, ty, px, canvas.Tokens.Main);

        string balance = "c." + snapshot.Viewer.Money.ToString("N0", CultureInfo.InvariantCulture);
        float balPx = 11f * s;
        float balTy = r.Y + (r.Height - canvas.Renderer.LineHeight(balPx)) * 0.5f;
        float balX = r.X + labelW + 8f * s;
        float balW = canvas.Renderer.DrawText(balance, balX, balTy, balPx, canvas.Tokens.GreyedBright);

        float btnW = 68f * s;
        float fieldX = MathF.Max(balX + balW + 12f * s, r.X + r.Width * 0.45f);
        float fieldW = MathF.Max(60f * s, r.X + r.Width - btnW - 8f * s - fieldX);
        var fieldR = new UiRect(fieldX, r.Y + 2f * s, fieldW, r.Height - 4f * s);
        canvas.Well(fieldR, 3f);

        var inputR = new UiRect(fieldR.X + 6f * s, fieldR.Y, fieldR.Width - 12f * s, fieldR.Height);
        string current = _price.ToString(CultureInfo.InvariantCulture);
        if (canvas.EditableLabel(KitMotion.Id(BaseId + 1u), inputR, current, canEdit: setMoneyRow >= 0, fontSize: 13f) is { } typed)
        {
            if (int.TryParse(typed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed >= 0)
            {
                _price = parsed;
                if (setMoneyRow >= 0) Send(player, view, setMoneyRow, price: parsed);
            }
        }

        var btnR = new UiRect(r.X + r.Width - btnW, r.Y + 2f * s, btnW, r.Height - 4f * s);
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 2u), btnR, Loc.Tr("Set"), disabled: setMoneyRow < 0, fontSize: 11.5f, uppercase: false))
            Send(player, view, setMoneyRow, price: _price);
    }

    /// <summary>
    /// Draws the scrollable grouped list of offerable characters, items (with icons), and properties in <paramref name="area"/>.
    /// </summary>
    void DrawOfferableList(KitCanvas canvas, PlayerInterface player, ExchangeView view, UiRect area, float s)
    {
        var items = new List<(bool Header, string Title, string Detail, int RowIndex, string Button, string Record, string Info, ExchangeRowKind Kind)>();
        AppendOfferGroup(items, view, ExchangeRowKind.OfferMember, Loc.TrIn("people", "Characters"));
        AppendOfferGroup(items, view, ExchangeRowKind.OfferItem, Loc.Tr("Items"));
        AppendOfferGroup(items, view, ExchangeRowKind.OfferProperty, Loc.Tr("Property"));

        float pad = 10f * s;
        var innerR = new UiRect(area.X + pad, area.Y + 4f * s, area.Width - pad * 2f - 10f * s, MathF.Max(10f, area.Height - pad - 4f * s));
        if (items.Count == 0)
        {
            DrawMutedHint(canvas, Loc.Tr("No offerable characters, items, or property in this squad."), innerR, s);
            return;
        }

        float rowH = 30f * s;
        float contentH = items.Count * rowH;
        ulong scrollId = KitMotion.Id(BaseId + 0x10u);
        float scroll = canvas.Input.Scroll(scrollId, area, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        for (int i = 0; i < items.Count; i++)
        {
            var rowR = new UiRect(innerR.X, innerR.Y - scroll + i * rowH, innerR.Width, rowH);
            if (rowR.Y + rowR.Height < innerR.Y || rowR.Y > innerR.Y + innerR.Height) continue;

            var entry = items[i];
            if (entry.Header)
            {
                MeitouPanelHelpers.DrawSectionHeader(canvas, entry.Title, rowR, s);
                continue;
            }

            if (DrawBarterOfferRow(canvas, player, i, rowR, entry.Title, entry.Detail, entry.Button, entry.Record, entry.Info, entry.Kind, s,
                view.Rows[entry.RowIndex].Item))
                Send(player, view, entry.RowIndex);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, area, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Draws the searchable list of offerable completed technologies (including All technologies) in <paramref name="area"/>.
    /// </summary>
    void DrawOfferableTechList(KitCanvas canvas, PlayerInterface player, ExchangeView view, UiRect area, float s)
    {
        float pad = 10f * s;
        float searchH = 26f * s;
        var searchBoxR = new UiRect(area.X + pad, area.Y + 2f * s, area.Width - pad * 2f, searchH);
        _techSearch = MeitouPanelHelpers.DrawSearchBox(canvas, KitMotion.Id(BaseId + 19u), KitMotion.Id(BaseId + 20u),
            searchBoxR, _techSearch, Loc.Tr("Search..."), s);

        var listArea = new UiRect(area.X, searchBoxR.Y + searchH + 6f * s, area.Width,
            MathF.Max(10f, area.Y + area.Height - (searchBoxR.Y + searchH + 6f * s)));
        var innerR = new UiRect(listArea.X + pad, listArea.Y, listArea.Width - pad * 2f - 10f * s, MathF.Max(10f, listArea.Height - pad));

        bool anyTech = false;
        string needle = _techSearch.Trim();
        var rows = new List<int>();
        for (int i = 0; i < view.Rows.Count; i++)
        {
            var row = view.Rows[i];
            if (row.Kind != ExchangeRowKind.OfferTech) continue;

            anyTech = true;
            if (needle.Length > 0
                && !row.Label.Contains(needle, StringComparison.OrdinalIgnoreCase)
                && !row.Detail.Contains(needle, StringComparison.OrdinalIgnoreCase))
                continue;

            rows.Add(i);
        }

        if (!anyTech)
        {
            DrawMutedHint(canvas, Loc.Tr("No offerable technologies."), innerR, s);
            return;
        }

        if (rows.Count == 0)
        {
            DrawMutedHint(canvas, Loc.Tr("No technologies match your search."), innerR, s);
            return;
        }

        float rowH = 30f * s;
        float contentH = rows.Count * rowH;
        ulong scrollId = KitMotion.Id(BaseId + 0x17u);
        float scroll = canvas.Input.Scroll(scrollId, listArea, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        for (int i = 0; i < rows.Count; i++)
        {
            var rowR = new UiRect(innerR.X, innerR.Y - scroll + i * rowH, innerR.Width, rowH);
            if (rowR.Y + rowR.Height < innerR.Y || rowR.Y > innerR.Y + innerR.Height) continue;

            var row = view.Rows[rows[i]];
            if (DrawBarterOfferRow(canvas, player, i, rowR, row.Label, row.Detail, row.Button, row.Record, row.Info, row.Kind, s, row.Item))
                Send(player, view, rows[i]);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, listArea, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Draws one offerable character, item, or property row on the left barter column, with an optional Stats/Info inspection button and tooltip.
    /// </summary>
    bool DrawBarterOfferRow(KitCanvas canvas, PlayerInterface player, int index, UiRect rowR, string title, string detail, string button,
        string record, string info, ExchangeRowKind kind, float s, InventoryItemView? item)
    {
        float offerBtnW = 68f * s;
        bool hasInfo = info.Length > 0;
        float infoBtnW = hasInfo ? 52f * s : 0f;
        float btnGap = hasInfo ? 5f * s : 0f;

        float x = rowR.X;
        DrawOptionalIcon(canvas, player, record, rowR, ref x, s);

        float textRight = rowR.X + rowR.Width - offerBtnW - infoBtnW - btnGap - 8f * s;
        float textW = MathF.Max(20f, textRight - x);
        if (hasInfo) canvas.Input.Interact(KitMotion.Id(BaseId + 0x500u, index), new UiRect(x, rowR.Y, textW, rowR.Height), info, silent: true);
        canvas.Input.SetItemTooltip(rowR with { Width = textRight - rowR.X }, title, item);

        float px = 12f * s;
        float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        MeitouPanelHelpers.DrawLabelValue(canvas, title, detail, canvas.Tokens.Main, canvas.Tokens.GreyedBright, x, textW, ty, px, s);

        if (hasInfo)
        {
            var infoR = new UiRect(rowR.X + rowR.Width - offerBtnW - btnGap - infoBtnW, rowR.Y + 3f * s, infoBtnW, rowR.Height - 6f * s);
            string infoLabel = kind == ExchangeRowKind.OfferMember ? Loc.Tr("Stats") : Loc.Tr("Info");
            bool selected = _inspectedInfo == info;
            if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x580u, index), infoR, infoLabel, selected: selected, fontSize: 10.5f,
                uppercase: false, tooltip: info))
                _inspectedInfo = selected ? "" : info;
        }

        var btnR = new UiRect(rowR.X + rowR.Width - offerBtnW, rowR.Y + 3f * s, offerBtnW, rowR.Height - 6f * s);
        return canvas.ForgedButton(KitMotion.Id(BaseId + 0x20u, index), btnR, button, fontSize: 11f, uppercase: false);
    }

    /// <summary>
    /// Appends a section header and all rows of <paramref name="kind"/> from <paramref name="view"/> if any exist.
    /// </summary>
    static void AppendOfferGroup(
        List<(bool Header, string Title, string Detail, int RowIndex, string Button, string Record, string Info, ExchangeRowKind Kind)> list,
        ExchangeView view, ExchangeRowKind kind, string heading)
    {
        bool addedHeader = false;
        for (int i = 0; i < view.Rows.Count; i++)
        {
            var row = view.Rows[i];
            if (row.Kind != kind) continue;

            if (!addedHeader)
            {
                list.Add((true, heading, "", -1, "", "", "", kind));
                addedHeader = true;
            }

            list.Add((false, row.Label, row.Detail, i, row.Button, row.Record, row.Info, kind));
        }
    }

    /// <summary>
    /// Draws the right barter column: what you give (with inline Remove buttons), what the other faction gives, and pinned Accept/Decline buttons.
    /// </summary>
    void DrawBarterRight(KitCanvas canvas, PlayerInterface player, WorldSnapshot snapshot, ExchangeView view, UiRect r, float s)
    {
        float headH = 18f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Offer"), new UiRect(r.X, r.Y, r.Width, headH), s);

        var wellR = new UiRect(r.X, r.Y + headH + 5f * s, r.Width, r.Height - headH - 5f * s);
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        float pad = 10f * s;
        float footerH = 38f * s;
        float footerY = wellR.Y + wellR.Height - footerH - pad;
        float infoH = _inspectedInfo.Length > 0 ? MeasureInfoBoxHeight(canvas, _inspectedInfo, wellR.Width - pad * 2f, s) : 0f;
        float summaryBottom = infoH > 0f ? footerY - infoH - 14f * s : footerY - 8f * s;
        var summaryArea = new UiRect(wellR.X, wellR.Y, wellR.Width, MathF.Max(20f, summaryBottom - wellR.Y));
        DrawBarterSummary(canvas, player, snapshot, view, summaryArea, s);

        if (infoH > 0f)
        {
            var infoR = new UiRect(wellR.X + pad, footerY - infoH - 10f * s, wellR.Width - pad * 2f, infoH);
            DrawInspectedInfoCard(canvas, infoR, s);
        }

        canvas.Rule(wellR.X + pad, footerY - 6f * s, wellR.Width - pad * 2f, soft: true);
        DrawBarterFooter(canvas, player, view, new UiRect(wellR.X + pad, footerY, wellR.Width - pad * 2f, footerH), s);
    }

    /// <summary>
    /// Measures the height needed for the inline character stats / building info card.
    /// </summary>
    static float MeasureInfoBoxHeight(KitCanvas canvas, string info, float width, float s)
    {
        string[] lines = info.Split('\n');
        float lineH = canvas.Renderer.LineHeight(11.5f * s) + 2f * s;
        return MathF.Min(136f * s, MathF.Max(42f * s, lines.Length * lineH + 16f * s));
    }

    /// <summary>
    /// Draws the inline character stats or building info card inside the right barter column with a close button.
    /// </summary>
    void DrawInspectedInfoCard(KitCanvas canvas, UiRect r, float s)
    {
        canvas.Well(r, 3f);
        float closeSz = 18f * s;
        var closeR = new UiRect(r.X + r.Width - closeSz - 5f * s, r.Y + 5f * s, closeSz, closeSz);
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x5FFu), closeR, "x", fontSize: 10f, uppercase: false))
        {
            _inspectedInfo = "";
            return;
        }

        float pad = 8f * s;
        float px = 11.5f * s;
        float lineH = canvas.Renderer.LineHeight(px) + 2f * s;
        float textW = MathF.Max(20f, closeR.X - r.X - pad - 4f * s);
        string[] lines = _inspectedInfo.Split('\n');
        float y = r.Y + pad;
        for (int i = 0; i < lines.Length && y + lineH <= r.Y + r.Height; i++)
        {
            var col = i == 0 ? canvas.Tokens.PaperLight : canvas.Tokens.Main;
            string line = lines[i].TrimEnd('\r');
            canvas.Renderer.DrawText(canvas.Renderer.FitText(line, i == 0 ? textW : r.Width - pad * 2f, px), r.X + pad, y, px, col);
            y += lineH;
        }
    }

    /// <summary>
    /// Draws the scrollable deal summary: "You give" with inline Remove actions and "{1} gives" with incoming assets.
    /// </summary>
    void DrawBarterSummary(KitCanvas canvas, PlayerInterface player, WorldSnapshot snapshot, ExchangeView view, UiRect area, float s)
    {
        int setMoneyRow = FindRow(view, ExchangeRowKind.SetMoney);
        var entries = BuildSummaryEntries(snapshot, view, setMoneyRow);

        float pad = 10f * s;
        var innerR = new UiRect(area.X + pad, area.Y + pad, area.Width - pad * 2f - 10f * s, MathF.Max(10f, area.Height - pad));
        float rowH = 30f * s;
        float contentH = entries.Count * rowH;
        ulong scrollId = KitMotion.Id(BaseId + 0x11u);
        float scroll = canvas.Input.Scroll(scrollId, area, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        for (int i = 0; i < entries.Count; i++)
        {
            var rowR = new UiRect(innerR.X, innerR.Y - scroll + i * rowH, innerR.Width, rowH);
            if (rowR.Y + rowR.Height < innerR.Y || rowR.Y > innerR.Y + innerR.Height) continue;

            DrawSummaryEntry(canvas, player, view, entries[i], KitMotion.Id(BaseId + 0x80u, i), rowR, s);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, area, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// One row in the barter summary list.
    /// </summary>
    readonly record struct SummaryEntry(SummaryKind Kind, string Left, string Right, bool Highlight, bool Danger, int ActionRow, int ActionPrice,
        string Button, string Record, string Info = "", bool IsCharacter = false, InventoryItemView? Item = null);

    /// <summary>
    /// Visual style of a <see cref="SummaryEntry"/>.
    /// </summary>
    enum SummaryKind : byte
    {
        /// <summary>
        /// Section heading with a right-aligned readiness status.
        /// </summary>
        Section,

        /// <summary>
        /// Blank spacer row between sections.
        /// </summary>
        Spacer,

        /// <summary>
        /// Muted empty-state message.
        /// </summary>
        Empty,

        /// <summary>
        /// Asset or cats line with an optional inline button.
        /// </summary>
        Row,
    }

    /// <summary>
    /// Builds the ordered summary entries for both sides of a barter deal.
    /// </summary>
    static List<SummaryEntry> BuildSummaryEntries(WorldSnapshot snapshot, ExchangeView view, int setMoneyRow)
    {
        var entries = new List<SummaryEntry>();

        string myStatus = view.Ready ? Loc.Tr("Accepted") : Loc.Tr("Not ready");
        entries.Add(new(SummaryKind.Section, Loc.Tr("You give"), myStatus, view.Ready, false, -1, 0, "", ""));

        bool myEmpty = true;
        if (view.MyMoney > 0)
        {
            myEmpty = false;
            bool shortFunds = view.MyMoney > snapshot.Viewer.Money;
            string amount = "c." + view.MyMoney.ToString("N0", CultureInfo.InvariantCulture);
            entries.Add(new(SummaryKind.Row, Loc.Tr("Cats"), amount, !shortFunds, shortFunds, setMoneyRow, 0, Loc.Tr("Remove"), ""));
        }

        for (int i = 0; i < view.Rows.Count; i++)
        {
            var row = view.Rows[i];
            if (row.Kind is not (ExchangeRowKind.RemoveMember or ExchangeRowKind.RemoveItem or ExchangeRowKind.RemoveProperty
                or ExchangeRowKind.RemoveTech))
                continue;

            myEmpty = false;
            string tag = AssetTag(row.Kind, row.Detail);
            bool isChar = row.Kind == ExchangeRowKind.RemoveMember;
            int actionRow = row.Button.Length > 0 ? i : -1;
            entries.Add(new(SummaryKind.Row, row.Label, tag, false, false, actionRow, 0, row.Button, row.Record, row.Info, isChar, row.Item));
        }

        if (myEmpty) entries.Add(new(SummaryKind.Empty, Loc.Tr("Nothing offered yet."), "", false, false, -1, 0, "", ""));

        entries.Add(new(SummaryKind.Spacer, "", "", false, false, -1, 0, "", ""));

        string otherStatus = view.OtherReady ? Loc.Tr("Accepted") : Loc.Tr("Waiting");
        entries.Add(new(SummaryKind.Section, Loc.Tr("{1} gives", view.Title), otherStatus, view.OtherReady, false, -1, 0, "", ""));

        bool otherEmpty = true;
        if (view.OtherMoney > 0)
        {
            otherEmpty = false;
            string amount = "c." + view.OtherMoney.ToString("N0", CultureInfo.InvariantCulture);
            entries.Add(new(SummaryKind.Row, Loc.Tr("Cats"), amount, true, false, -1, 0, "", ""));
        }

        foreach (var term in view.Terms)
        {
            otherEmpty = false;
            bool isChar = term.Kind == ExchangeRowKind.OfferMember;
            entries.Add(new(SummaryKind.Row, term.Label, AssetTag(term.Kind, term.Detail), false, false, -1, 0, "", term.Record, term.Info, isChar,
                term.Item));
        }

        if (otherEmpty) entries.Add(new(SummaryKind.Empty, Loc.Tr("Nothing offered yet."), "", false, false, -1, 0, "", ""));

        return entries;
    }

    /// <summary>
    /// Draws a single <see cref="SummaryEntry"/> in <paramref name="rowR"/>.
    /// </summary>
    void DrawSummaryEntry(KitCanvas canvas, PlayerInterface player, ExchangeView view, SummaryEntry entry, ulong id, UiRect rowR, float s)
    {
        switch (entry.Kind)
        {
            case SummaryKind.Spacer:
                return;
            case SummaryKind.Empty:
                DrawMutedHint(canvas, entry.Left, rowR, s);
                return;
            case SummaryKind.Section:
                DrawStatusHeader(canvas, entry.Left, entry.Right, entry.Highlight, rowR, s);
                return;
            case SummaryKind.Row:
                DrawSummaryAssetRow(canvas, player, view, entry, id, rowR, s);
                return;
        }
    }

    /// <summary>
    /// Draws an asset or cats row in the summary, with an optional item icon and inline button.
    /// </summary>
    void DrawSummaryAssetRow(KitCanvas canvas, PlayerInterface player, ExchangeView view, SummaryEntry entry, ulong id, UiRect rowR, float s)
    {
        float x = rowR.X;
        float btnW = entry.ActionRow >= 0 ? 70f * s : 0f;
        bool hasInfo = entry.Info.Length > 0;
        float infoBtnW = hasInfo ? 52f * s : 0f;
        float gap = 5f * s;
        float rightUsed = btnW + (hasInfo ? infoBtnW + (btnW > 0f ? gap : 0f) : 0f);
        float textRight = rightUsed > 0f ? rowR.X + rowR.Width - rightUsed - 8f * s : rowR.X + rowR.Width;
        DrawOptionalIcon(canvas, player, entry.Record, rowR, ref x, s);

        float textW = MathF.Max(20f, textRight - x);
        if (hasInfo) canvas.Input.Interact(id ^ 0x4000u, new UiRect(x, rowR.Y, textW, rowR.Height), entry.Info, silent: true);
        canvas.Input.SetItemTooltip(rowR with { Width = textRight - rowR.X }, entry.Left, entry.Item);

        float px = 12.5f * s;
        float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        var valCol = entry.Danger ? canvas.Tokens.BadBright : entry.Highlight ? canvas.Tokens.BrassLight : canvas.Tokens.GreyedBright;
        MeitouPanelHelpers.DrawLabelValue(canvas, entry.Left, entry.Right, canvas.Tokens.Main, valCol, x, textW, ty, px, s);

        if (hasInfo)
        {
            float infoX = rowR.X + rowR.Width - btnW - (btnW > 0f ? gap : 0f) - infoBtnW;
            var infoR = new UiRect(infoX, rowR.Y + 2f * s, infoBtnW, rowR.Height - 4f * s);
            string infoLabel = entry.IsCharacter ? Loc.Tr("Stats") : Loc.Tr("Info");
            bool selected = _inspectedInfo == entry.Info;
            if (canvas.ForgedButton(id ^ 0x2000u, infoR, infoLabel, selected: selected, fontSize: 10.5f, uppercase: false, tooltip: entry.Info))
                _inspectedInfo = selected ? "" : entry.Info;
        }

        if (entry.ActionRow < 0) return;

        var btnR = new UiRect(rowR.X + rowR.Width - btnW, rowR.Y + 2f * s, btnW, rowR.Height - 4f * s);
        if (canvas.ForgedButton(id, btnR, entry.Button, fontSize: 11f, uppercase: false))
            Send(player, view, entry.ActionRow, price: entry.ActionPrice);
    }

    /// <summary>
    /// Draws the pinned Decline and Accept buttons at the bottom of the right barter column.
    /// </summary>
    void DrawBarterFooter(KitCanvas canvas, PlayerInterface player, ExchangeView view, UiRect r, float s)
    {
        int declineRow = FindRow(view, ExchangeRowKind.Decline);
        int acceptRow = FindRow(view, ExchangeRowKind.Accept);
        float gap = 10f * s;
        float btnW = MathF.Round((r.Width - gap) * 0.5f);

        var declineR = new UiRect(r.X, r.Y + 2f * s, btnW, r.Height - 4f * s);
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 3u), declineR, Loc.Tr("Decline"), danger: true, disabled: declineRow < 0, fontSize: 12f,
            uppercase: false))
            Send(player, view, declineRow);

        var acceptR = new UiRect(r.X + btnW + gap, r.Y + 2f * s, r.Width - btnW - gap, r.Height - 4f * s);
        string acceptLabel = acceptRow < 0
            ? Loc.Tr("Leaders only")
            : view.Ready
                ? Loc.Tr("Accepted")
                : Loc.Tr("Accept");
        string tip = Loc.Tr("Both factions must accept to complete the trade. Any change resets approval.");
        bool acceptClicked = view.Ready
            ? canvas.ForgedButton(KitMotion.Id(BaseId + 4u), acceptR, acceptLabel, selected: true, disabled: acceptRow < 0, fontSize: 12f,
                uppercase: false, tooltip: tip)
            : canvas.PaperButton(KitMotion.Id(BaseId + 4u), acceptR, acceptLabel, disabled: acceptRow < 0, fontSize: 12f,
                uppercase: false, tooltip: tip);
        if (acceptClicked) Send(player, view, acceptRow);
    }

    #endregion

    #region Shop

    /// <summary>
    /// Draws a player shop counter view: compact header bar (status toggle, Refresh, Close) above two columns.
    /// </summary>
    void DrawShop(KitCanvas canvas, PlayerInterface player, ExchangeView view, UiRect r, float s)
    {
        float barH = 30f * s;
        DrawShopTopBar(canvas, player, view, new UiRect(r.X, r.Y, r.Width, barH), s);

        var bodyR = new UiRect(r.X, r.Y + barH + 10f * s, r.Width, MathF.Max(20f, r.Height - barH - 10f * s));
        float gap = 14f * s;
        float leftW = MathF.Round((bodyR.Width - gap) * 0.52f);
        var leftR = new UiRect(bodyR.X, bodyR.Y, leftW, bodyR.Height);
        var rightR = new UiRect(bodyR.X + leftW + gap, bodyR.Y, bodyR.Width - leftW - gap, bodyR.Height);

        if (view.Manager)
        {
            DrawShopManagerLeft(canvas, player, view, leftR, s);
            DrawShopManagerRight(canvas, player, view, rightR, s);
            return;
        }

        DrawShopCustomerLeft(canvas, player, view, leftR, s);
        DrawShopCustomerRight(canvas, player, view, rightR, s);
    }

    /// <summary>
    /// Draws the top bar of the shop counter: title, Open/Closed toggle for the owner, Refresh, and Close.
    /// </summary>
    void DrawShopTopBar(KitCanvas canvas, PlayerInterface player, ExchangeView view, UiRect r, float s)
    {
        float btnW = 84f * s;
        float gap = 8f * s;
        var closeR = new UiRect(r.X + r.Width - btnW, r.Y + 2f * s, btnW, r.Height - 4f * s);
        var refreshR = new UiRect(closeR.X - gap - btnW, r.Y + 2f * s, btnW, r.Height - 4f * s);
        float rightEdge = refreshR.X - gap;

        if (canvas.ForgedButton(KitMotion.Id(BaseId + 5u), closeR, Loc.Tr("Close"), fontSize: 11.5f, uppercase: false))
            Send(player, view, -1);

        int refreshRow = FindRow(view, ExchangeRowKind.Refresh);
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 6u), refreshR, Loc.Tr("Refresh"), disabled: refreshRow < 0, fontSize: 11.5f, uppercase: false))
            Send(player, view, refreshRow);

        if (view.Manager)
        {
            int toggleRow = FindRow(view, ExchangeRowKind.ShopToggle);
            float toggleW = 122f * s;
            var toggleR = new UiRect(rightEdge - toggleW, r.Y + 2f * s, toggleW, r.Height - 4f * s);
            string label = view.Ready ? Loc.Tr("Shop: Open") : Loc.Tr("Shop: Closed");
            string tip = Loc.Tr("Open the shop so visiting players can buy stocked goods and fill your buy orders.");
            if (canvas.ForgedButton(KitMotion.Id(BaseId + 7u), toggleR, label, selected: view.Ready, disabled: toggleRow < 0, fontSize: 11.5f,
                uppercase: false, tooltip: tip))
                Send(player, view, toggleRow);

            rightEdge = toggleR.X - gap;

            int townsfolkRow = FindRow(view, ExchangeRowKind.ShopTownsfolkToggle);
            if (townsfolkRow >= 0) rightEdge = DrawTownsfolkCheckbox(canvas, player, view, townsfolkRow, rightEdge, r, s) - gap * 1.5f;
        }
        else
        {
            rightEdge = DrawCustomerBulkPicker(canvas, rightEdge, r, s) - gap * 1.5f;
        }

        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Shop counter"), new UiRect(r.X, r.Y, MathF.Max(40f, rightEdge - r.X), r.Height), s);
    }

    /// <summary>
    /// Draws bulk Buy/Sell quantity pills (<c>1</c>, <c>5</c>, <c>10</c>, <c>All</c>) right-aligned before <paramref name="rightEdge"/> in the
    /// customer top bar; returns the left X consumed.
    /// </summary>
    float DrawCustomerBulkPicker(KitCanvas canvas, float rightEdge, UiRect r, float s)
    {
        ReadOnlySpan<(int Qty, string Label, float W)> options =
        [
            (1, "1", 30f * s),
            (5, "5", 30f * s),
            (10, "10", 34f * s),
            (0, Loc.Tr("All"), 42f * s),
        ];

        float gap = 4f * s;
        float totalW = 0f;
        for (int i = 0; i < options.Length; i++) totalW += options[i].W + (i > 0 ? gap : 0f);

        string qtyLabel = Loc.Tr("Qty") + ":";
        float px = 11f * s;
        float labelW = canvas.Renderer.MeasureText(qtyLabel, px);
        float startX = rightEdge - totalW - labelW - 6f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        canvas.Renderer.DrawText(qtyLabel, startX, ty, px, canvas.Tokens.GreyedBright);

        float x = startX + labelW + 6f * s;
        for (int i = 0; i < options.Length; i++)
        {
            var (qty, label, w) = options[i];
            var btnR = new UiRect(x, r.Y + 3f * s, w, r.Height - 6f * s);
            string tip = qty == 0
                ? Loc.Tr("Trade all available units per click.")
                : Loc.Tr("Trade up to {1} units per click.", qty);
            if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x20u, i), btnR, label, selected: _tradeQty == qty, fontSize: 10.5f,
                uppercase: false, tooltip: tip))
                _tradeQty = qty;

            x += w + gap;
        }

        return startX;
    }

    /// <summary>
    /// Draws the Sell to townsfolk checkbox right-aligned before <paramref name="rightEdge"/> in the shop top bar; returns its left X.
    /// </summary>
    float DrawTownsfolkCheckbox(KitCanvas canvas, PlayerInterface player, ExchangeView view, int row, float rightEdge, UiRect r, float s)
    {
        string text = Loc.Tr("Sell to townsfolk");
        string tip = Loc.Tr("Allow NPC townsfolk to buy from this counter and its shop stock storages at your set prices (market price if unpriced).");
        float px = 11f * s;
        float boxSz = 18f * s;
        float labelGap = 6f * s;
        float textW = canvas.Renderer.MeasureText(text, px);
        float totalW = boxSz + labelGap + textW + 6f * s;
        float x = rightEdge - totalW;
        var boxR = new UiRect(x, r.Y + (r.Height - boxSz) * 0.5f, boxSz, boxSz);

        bool boxClicked = canvas.TickBox(KitMotion.Id(BaseId + 15u), boxR, view.SellToTownsfolk, tip);
        var (_, _, labelClicked, _, _) = canvas.Input.Interact(KitMotion.Id(BaseId + 16u),
            new UiRect(boxR.X + boxSz, r.Y, totalW - boxSz, r.Height), tip);
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        var ink = view.SellToTownsfolk ? canvas.Tokens.Good : canvas.Tokens.Main;
        canvas.Renderer.DrawText(text, boxR.X + boxSz + labelGap, ty, px, ink);
        if (boxClicked || labelClicked) Send(player, view, row);

        return x;
    }

    /// <summary>
    /// Draws the shop owner's left column: guided Price/Quantity bar, source mode switch (Counter &amp; bags vs All items catalog), and item list.
    /// </summary>
    void DrawShopManagerLeft(KitCanvas canvas, PlayerInterface player, ExchangeView view, UiRect r, float s)
    {
        float headH = 18f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Add and configure items"), new UiRect(r.X, r.Y, r.Width, headH), s);

        var wellR = new UiRect(r.X, r.Y + headH + 5f * s, r.Width, r.Height - headH - 5f * s);
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        float pad = 10f * s;
        float x = wellR.X + pad;
        float w = wellR.Width - pad * 2f;
        float y = wellR.Y + pad;

        // Price, Quantity, and Quality controls with quick-step buttons
        float inputsH = DrawShopInputs(canvas, new UiRect(x, y, w, 105f * s), s);
        y += inputsH + 8f * s;

        // Mode tabs: In counter & bags vs All items (Buy order)
        float modeH = 26f * s;
        float tabGap = 6f * s;
        float tabW = MathF.Round((w - tabGap) * 0.5f);
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 10u), new UiRect(x, y, tabW, modeH), Loc.Tr("In counter & bags"),
            selected: !_browseCatalog, fontSize: 11f, uppercase: false))
            _browseCatalog = false;

        if (canvas.ForgedButton(KitMotion.Id(BaseId + 11u), new UiRect(x + tabW + tabGap, y, w - tabW - tabGap, modeH),
            Loc.Tr("All items (Buy order)"), selected: _browseCatalog, fontSize: 11f, uppercase: false))
            _browseCatalog = true;

        y += modeH + 8f * s;
        canvas.Rule(x, y, w, soft: true);
        y += 6f * s;

        var area = new UiRect(wellR.X, y, wellR.Width, MathF.Max(20f, wellR.Y + wellR.Height - y));
        if (_browseCatalog) DrawShopCatalogList(canvas, player, view, area, s);
        else DrawShopLocalList(canvas, player, view, area, s);
    }

    /// <summary>
    /// Draws the Price (c.), Quantity, and Buy-order Quality controls, returning the total height consumed.
    /// </summary>
    float DrawShopInputs(KitCanvas canvas, UiRect r, float s)
    {
        float gap = 12f * s;
        float halfW = MathF.Round((r.Width - gap) * 0.5f);
        float topH = 26f * s;
        float btnH = 22f * s;
        float stepY = r.Y + topH + 5f * s;

        int prevPrice = _price;
        DrawNumberField(canvas, KitMotion.Id(BaseId + 8u), new UiRect(r.X, r.Y, halfW, topH), Loc.Tr("Unit price"), ref _price, 0, s);
        if (_price != prevPrice) _useDefaultPrice = false;

        int prevCount = _count;
        DrawNumberField(canvas, KitMotion.Id(BaseId + 9u), new UiRect(r.X + halfW + gap, r.Y, r.Width - halfW - gap, topH),
            Loc.Tr("Quantity"), ref _count, 1, s);
        if (_count != prevCount) _permanentOrder = false;

        DrawPriceSteps(canvas, new UiRect(r.X, stepY, halfW, btnH), s);
        DrawQtySteps(canvas, new UiRect(r.X + halfW + gap, stepY, r.Width - halfW - gap, btnH), s);

        float qualY = stepY + btnH + 7f * s;
        float qualH = DrawQualityPicker(canvas, new UiRect(r.X, qualY, r.Width, 45f * s), s);
        return (qualY - r.Y) + qualH;
    }

    /// <summary>
    /// Draws the compact Quality selector row for sale prices and buy orders: current summary, optional Exact / or higher toggle, and 7 tier buttons
    /// (Any..Masterwork).
    /// </summary>
    float DrawQualityPicker(KitCanvas canvas, UiRect r, float s)
    {
        float headH = 20f * s;
        float btnH = 22f * s;
        float px = 11f * s;
        float ty = r.Y + (headH - canvas.Renderer.LineHeight(px)) * 0.5f;

        string label = Loc.Tr("Quality") + ":";
        float labelW = canvas.Renderer.DrawText(label, r.X, ty, px, canvas.Tokens.GreyedBright);

        string summary = ShopQuality.CombinedSelectorLabel(_qualityGrade, _exactQuality);
        var summaryCol = _qualityGrade >= 0 ? MeitouInventoryWindows.ItemQualityColour(_qualityGrade) : canvas.Tokens.Main;
        float sumX = r.X + labelW + 6f * s;

        bool canToggleExact = _qualityGrade >= 0 && _qualityGrade < ShopQuality.MaxGrade;
        float toggleW = canToggleExact ? 78f * s : 0f;
        float sumMaxW = MathF.Max(20f, r.X + r.Width - toggleW - (canToggleExact ? 6f * s : 0f) - sumX);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(summary, sumMaxW, px), sumX, ty, px, summaryCol);

        if (canToggleExact)
        {
            var toggleR = new UiRect(r.X + r.Width - toggleW, r.Y, toggleW, headH);
            string modeLabel = _exactQuality ? Loc.Tr("Exact only") : Loc.Tr("or higher");
            string modeTip = Loc.Tr("Switch between matching this quality or higher, or only this exact quality.");
            if (canvas.ForgedButton(KitMotion.Id(BaseId + 14u), toggleR, modeLabel, selected: _exactQuality, fontSize: 10f, uppercase: false,
                tooltip: modeTip))
                _exactQuality = !_exactQuality;
        }

        float rowY = r.Y + headH + 3f * s;
        const int tierCount = 7;
        float gap = 3f * s;
        float btnW = (r.Width - gap * (tierCount - 1)) / tierCount;
        float btnPx = 10f * s;
        var tokens = canvas.Tokens;

        for (int i = 0; i < tierCount; i++)
        {
            sbyte grade = (sbyte)(i - 1);
            var btnR = new UiRect(r.X + i * (btnW + gap), rowY, btnW, btnH);
            string text = grade < 0 ? Loc.Tr("Any") : Loc.Tr(ArmourTooltip.GradeNames[grade]);
            string tip = grade < 0
                ? Loc.Tr("Minimum or exact quality for gear sale prices and buy orders (ignored for non-gear items).")
                : ShopQuality.CombinedSelectorLabel(grade, _exactQuality);

            var (hovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(BaseId + 0x40u, i), btnR, tip);
            if (clicked) _qualityGrade = grade;

            bool active = _qualityGrade == grade;
            var accent = grade >= 0 ? MeitouInventoryWindows.ItemQualityColour(grade) : tokens.PaperLight;
            var fill = active
                ? Vector4.Lerp(tokens.Plate, accent, 0.24f) with { W = 0.94f }
                : hovered
                    ? Vector4.Lerp(tokens.Plate, tokens.Paper, 0.22f) with { W = 0.85f }
                    : tokens.WellFill with { W = 0.72f };
            var rim = active
                ? accent with { W = 0.90f }
                : hovered
                    ? tokens.BrassLight with { W = 0.65f }
                    : tokens.PlateRim with { W = 0.50f };
            var ink = active
                ? accent
                : hovered
                    ? tokens.PaperLight
                    : grade >= 0 ? Vector4.Lerp(tokens.GreyedBright, accent, 0.55f) : tokens.GreyedBright;

            canvas.Renderer.Rect(btnR, fill, 3f * s, rim);
            canvas.DrawCenteredText(canvas.Renderer.FitText(text, MathF.Max(8f, btnR.Width - 4f * s), btnPx), btnR, btnPx, ink);
        }

        return headH + 3f * s + btnH;
    }

    /// <summary>
    /// Draws compact quick-step buttons under the Price input (+10, +100, +1k, 0) plus a Default value toggle.
    /// </summary>
    void DrawPriceSteps(KitCanvas canvas, UiRect r, float s)
    {
        ReadOnlySpan<(string Label, int Delta)> steps = [("+10", 10), ("+100", 100), ("+1k", 1000), ("0", 0)];
        float gap = 3f * s;
        float defaultW = MathF.Round(r.Width * 0.28f);
        float stepsW = r.Width - defaultW - gap;
        float btnW = (stepsW - gap * (steps.Length - 1)) / steps.Length;
        for (int i = 0; i < steps.Length; i++)
        {
            var btnR = new UiRect(r.X + i * (btnW + gap), r.Y, btnW, r.Height);
            if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x30u, i), btnR, steps[i].Label, fontSize: 10f, uppercase: false))
            {
                _useDefaultPrice = false;
                _price = steps[i].Delta == 0 ? 0 : Math.Min(1_000_000_000, _price + steps[i].Delta);
            }
        }

        var defR = new UiRect(r.X + stepsW + gap, r.Y, defaultW, r.Height);
        string defTip = Loc.Tr("Use each item's default game value when setting sell prices or buy orders.");
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x36u), defR, Loc.Tr("Default"), selected: _useDefaultPrice, fontSize: 10f,
            uppercase: false, tooltip: defTip))
            _useDefaultPrice = !_useDefaultPrice;
    }

    /// <summary>
    /// Draws compact quick-step buttons under the Quantity input (-1, +1, +5, +10) plus a Permanent buy-order toggle.
    /// </summary>
    void DrawQtySteps(KitCanvas canvas, UiRect r, float s)
    {
        ReadOnlySpan<(string Label, int Delta)> steps = [("-1", -1), ("+1", 1), ("+5", 5), ("+10", 10)];
        float gap = 3f * s;
        float permW = MathF.Round(r.Width * 0.30f);
        float stepsW = r.Width - permW - gap;
        float btnW = (stepsW - gap * (steps.Length - 1)) / steps.Length;
        for (int i = 0; i < steps.Length; i++)
        {
            var btnR = new UiRect(r.X + i * (btnW + gap), r.Y, btnW, r.Height);
            if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x38u, i), btnR, steps[i].Label, fontSize: 10f, uppercase: false))
            {
                _permanentOrder = false;
                _count = Math.Clamp(_count + steps[i].Delta, 1, 1_000_000);
            }
        }

        var permR = new UiRect(r.X + stepsW + gap, r.Y, permW, r.Height);
        string permTip = Loc.Tr("Keep this buy order open continuously until storage is full or funds run out.");
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x3Eu), permR, Loc.Tr("Permanent"), selected: _permanentOrder, fontSize: 10f,
            uppercase: false, tooltip: permTip))
            _permanentOrder = !_permanentOrder;
    }

    /// <summary>
    /// Resolves the unit price to submit for <paramref name="record"/>: the manual <see cref="_price"/> when custom pricing is active, or the
    /// item's default game value when <see cref="_useDefaultPrice"/> is toggled on.
    /// </summary>
    int EffectivePrice(GameDatabase? db, string record, int rowDefaultPrice, sbyte itemGrade)
    {
        if (!_useDefaultPrice) return _price;

        bool matchInstance = rowDefaultPrice > 0 && (_qualityGrade < 0 || _qualityGrade == itemGrade);
        if (matchInstance) return rowDefaultPrice;
        if (db is null || db.Find(record) is not { } rec) return rowDefaultPrice;

        if (!ReferenceEquals(_constantsDb, db) || _priceConstants is null)
        {
            _constantsDb = db;
            _priceConstants = PriceConstants.FromDatabase(db);
        }

        sbyte targetGrade = _qualityGrade >= 0 ? _qualityGrade : itemGrade;
        return ShopQuality.DefaultValue(db, rec, targetGrade, _priceConstants);
    }

    /// <summary>
    /// Draws the searchable, categorized list of items currently in the shop counter or selected characters' bags, with icons, stock badges, and
    /// Sell / Buy order buttons.
    /// </summary>
    void DrawShopLocalList(KitCanvas canvas, PlayerInterface player, ExchangeView view, UiRect area, float s)
    {
        var pairs = PairShopItems(view);
        float pad = 10f * s;
        if (pairs.Count == 0)
        {
            var emptyR = new UiRect(area.X + pad, area.Y + 2f * s, area.Width - pad * 2f - 10f * s, MathF.Max(10f, area.Height - pad - 2f * s));
            DrawEmptyShopGuide(canvas, emptyR, s);
            return;
        }

        float searchH = 26f * s;
        var searchBoxR = new UiRect(area.X + pad, area.Y + 2f * s, area.Width - pad * 2f, searchH);
        _localSearch = MeitouPanelHelpers.DrawSearchBox(canvas, KitMotion.Id(BaseId + 17u), KitMotion.Id(BaseId + 18u),
            searchBoxR, _localSearch, Loc.Tr("Search items in storage..."), s);

        var listArea = new UiRect(area.X, searchBoxR.Y + searchH + 6f * s, area.Width,
            MathF.Max(10f, area.Y + area.Height - (searchBoxR.Y + searchH + 6f * s)));
        var innerR = new UiRect(listArea.X + pad, listArea.Y, listArea.Width - pad * 2f - 10f * s, MathF.Max(10f, listArea.Height - pad));

        var db = player.GameDb?.Invoke();
        string needle = _localSearch.Trim();
        var rows = BuildCategorizedLocalRows(db, pairs, needle);
        if (rows.Count == 0)
        {
            DrawMutedHint(canvas, Loc.Tr("No items match your search."), innerR, s);
            return;
        }

        float catH = 26f * s;
        float rowH = 34f * s;
        float contentH = MeasureShopRows(rows, catH, rowH);
        ulong scrollId = KitMotion.Id(BaseId + 0x12u);
        float scroll = canvas.Input.Scroll(scrollId, listArea, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);
        string needPriceTip = Loc.Tr("Set a unit price above 0 first.");

        canvas.Renderer.PushClip(innerR);
        float y = innerR.Y - scroll;
        for (int i = 0; i < rows.Count; i++)
        {
            var entry = rows[i];
            float h = entry.IsCategory ? catH : rowH;
            var rowR = new UiRect(innerR.X, y, innerR.Width, h);
            y += h;
            if (rowR.Y + rowR.Height < innerR.Y || rowR.Y > innerR.Y + innerR.Height) continue;

            if (entry.IsCategory)
            {
                if (DrawCategoryHeader(canvas, KitMotion.Id(BaseId + 0x2C0u, (int)entry.Category), rowR, entry.Category, entry.ItemCount,
                    entry.Expanded, s) && needle.Length == 0)
                {
                    if (!_collapsedLocalCategories.Add(entry.Category)) _collapsedLocalCategories.Remove(entry.Category);
                }

                continue;
            }

            DrawShopLocalItemRow(canvas, player, view, db, pairs[entry.ItemIndex], entry.ItemIndex, rowR, needPriceTip, s);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, listArea, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Draws a single local storage/bag item row with icon, stock badge, and Set sell / Buy order buttons.
    /// </summary>
    void DrawShopLocalItemRow(KitCanvas canvas, PlayerInterface player, ExchangeView view, GameDatabase? db,
        (string Name, string Record, int Stock, int SellRow, int BuyRow, sbyte QualityGrade, InventoryItemView? Item, int DefaultPrice) pair,
        int index, UiRect rowR, string needPriceTip, float s)
    {
        int effPrice = EffectivePrice(db, pair.Record, pair.DefaultPrice, pair.QualityGrade);
        bool validPrice = effPrice > 0;
        bool validOrder = effPrice > 0 && (_permanentOrder || _count > 0);
        int sendCount = _permanentOrder ? 1 : _count;

        float buyBtnW = 84f * s;
        float sellBtnW = 68f * s;
        float gap = 6f * s;
        float x = rowR.X;
        DrawOptionalIcon(canvas, player, pair.Record, rowR, ref x, s);

        float textRight = rowR.X + rowR.Width - buyBtnW - sellBtnW - gap * 2f - 6f * s;
        string stockTag = pair.Stock > 0 ? Loc.Tr("x{1} stocked", pair.Stock) : Loc.Tr("In bag");
        float px = 12f * s;
        float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        var nameCol = pair.QualityGrade >= 0 ? MeitouInventoryWindows.ItemQualityColour(pair.QualityGrade) : canvas.Tokens.Main;
        var tagCol = pair.Stock > 0 ? canvas.Tokens.Good : canvas.Tokens.GreyedBright;
        MeitouPanelHelpers.DrawLabelValue(canvas, pair.Name, stockTag, nameCol, tagCol, x, MathF.Max(40f, textRight - x), ty, px, s);
        canvas.Input.SetItemTooltip(rowR with { Width = MathF.Max(0f, textRight - rowR.X) }, pair.Name, pair.Item);

        var rec = db?.Find(pair.Record);
        string bareName = rec is { Name.Length: > 0 } ? rec.Name : pair.Name;
        string qualTag = rec is not null
            ? ShopQuality.FilterLabel(rec.Type, _qualityGrade, _exactQuality)
            : _qualityGrade >= 0 ? ShopQuality.CombinedSelectorLabel(_qualityGrade, _exactQuality) : "";

        var sellR = new UiRect(rowR.X + rowR.Width - buyBtnW - gap - sellBtnW, rowR.Y + 3f * s, sellBtnW, rowR.Height - 6f * s);
        string sellTip = !validPrice
            ? needPriceTip
            : qualTag.Length > 0
                ? Loc.Tr("Sell {1} ({2}) at c.{3} each from this counter's storage.", bareName, qualTag, effPrice)
                : Loc.Tr("Sell {1} at c.{2} each from this counter's storage.", bareName, effPrice);
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x100u, index), sellR, Loc.Tr("Set sell"), disabled: !validPrice, fontSize: 10.5f,
            uppercase: false, tooltip: sellTip))
            Send(player, view, pair.SellRow, price: effPrice, qualityGrade: _qualityGrade, exactQuality: _exactQuality);

        var buyR = new UiRect(rowR.X + rowR.Width - buyBtnW, rowR.Y + 3f * s, buyBtnW, rowR.Height - 6f * s);
        string buyTip = !validOrder
            ? needPriceTip
            : _permanentOrder
                ? qualTag.Length > 0
                    ? Loc.Tr("Post a permanent buy order for {1} ({2}) at c.{3} each.", bareName, qualTag, effPrice)
                    : Loc.Tr("Post a permanent buy order for {1} at c.{2} each.", bareName, effPrice)
                : qualTag.Length > 0
                    ? Loc.Tr("Post a buy order for {1} x {2} ({3}) at c.{4} each.", bareName, _count, qualTag, effPrice)
                    : Loc.Tr("Post a buy order for {1} x {2} at c.{3} each.", bareName, _count, effPrice);
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x140u, index), buyR, Loc.Tr("Buy order"), disabled: !validOrder, fontSize: 10.5f,
            uppercase: false, tooltip: buyTip))
            Send(player, view, pair.BuyRow, price: effPrice, count: sendCount, qualityGrade: _qualityGrade, exactQuality: _exactQuality,
                permanent: _permanentOrder);
    }

    /// <summary>
    /// Groups <paramref name="pairs"/> into collapsible <see cref="MarketCategory"/> sections filtered by <paramref name="needle"/>.
    /// </summary>
    List<ShopListRow> BuildCategorizedLocalRows(GameDatabase? db,
        List<(string Name, string Record, int Stock, int SellRow, int BuyRow, sbyte QualityGrade, InventoryItemView? Item, int DefaultPrice)> pairs,
        string needle)
    {
        var buckets = new Dictionary<MarketCategory, List<int>>();
        for (int i = 0; i < pairs.Count; i++)
        {
            var rec = db?.Find(pairs[i].Record);
            var cat = rec is not null ? MarketBrowserCatalog.CategoryOf(rec) : MarketCategory.Items;
            if (needle.Length > 0
                && !pairs[i].Name.Contains(needle, StringComparison.OrdinalIgnoreCase)
                && !MarketBrowserCatalog.CategoryLabel(cat).Contains(needle, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!buckets.TryGetValue(cat, out var list)) buckets[cat] = list = [];
            list.Add(i);
        }

        var rows = new List<ShopListRow>();
        foreach (var cat in MarketBrowserCatalog.CategoryOrder)
        {
            if (!buckets.TryGetValue(cat, out var indices) || indices.Count == 0) continue;

            bool expanded = needle.Length > 0 || !_collapsedLocalCategories.Contains(cat);
            rows.Add(new(true, cat, indices.Count, expanded, -1));
            if (!expanded) continue;

            for (int j = 0; j < indices.Count; j++) rows.Add(new(false, cat, 0, true, indices[j]));
        }

        return rows;
    }

    /// <summary>
    /// Groups catalog <paramref name="matches"/> into collapsible <see cref="MarketCategory"/> sections.
    /// </summary>
    List<ShopListRow> BuildCategorizedCatalogRows(List<CatalogItem> matches, bool searching)
    {
        var buckets = new Dictionary<MarketCategory, List<int>>();
        for (int i = 0; i < matches.Count; i++)
        {
            var cat = matches[i].MarketCategory;
            if (!buckets.TryGetValue(cat, out var list)) buckets[cat] = list = [];
            list.Add(i);
        }

        var rows = new List<ShopListRow>();
        int shownItems = 0;
        foreach (var cat in MarketBrowserCatalog.CategoryOrder)
        {
            if (!buckets.TryGetValue(cat, out var indices) || indices.Count == 0) continue;

            bool expanded = searching || _expandedCatalogCategories.Contains(cat);
            rows.Add(new(true, cat, indices.Count, expanded, -1));
            if (!expanded) continue;

            for (int j = 0; j < indices.Count && shownItems < MaxCatalogRows; j++)
            {
                rows.Add(new(false, cat, 0, true, indices[j]));
                shownItems++;
            }
        }

        return rows;
    }

    /// <summary>
    /// Computes total content height of flattened category and item rows.
    /// </summary>
    static float MeasureShopRows(List<ShopListRow> rows, float catH, float rowH)
    {
        float h = 0f;
        for (int i = 0; i < rows.Count; i++) h += rows[i].IsCategory ? catH : rowH;
        return h;
    }

    /// <summary>
    /// Draws a clickable collapsible category header row and returns true when toggled.
    /// </summary>
    static bool DrawCategoryHeader(KitCanvas canvas, ulong id, UiRect rowR, MarketCategory category, int count, bool expanded, float s)
    {
        var (hovered, _, clicked, _, _) = canvas.Input.Interact(id, rowR);
        var bg = hovered ? canvas.Tokens.Plate with { W = 0.72f } : canvas.Tokens.Plate with { W = 0.44f };
        canvas.Renderer.Rect(rowR with { Height = rowR.Height - 2f * s }, bg, 3f * s, canvas.Tokens.PlateRimSoft with { W = 0.45f }, 1f);

        float px = 11f * s;
        float ty = rowR.Y + (rowR.Height - 2f * s - canvas.Renderer.LineHeight(px)) * 0.5f;
        string arrow = expanded ? "v " : "> ";
        string title = arrow + MarketBrowserCatalog.CategoryLabel(category);
        string badge = count.ToString(CultureInfo.InvariantCulture);
        MeitouPanelHelpers.DrawLabelValue(canvas, title, badge, canvas.Tokens.BrassLight, canvas.Tokens.GreyedBright,
            rowR.X + 7f * s, MathF.Max(20f, rowR.Width - 14f * s), ty, px, s);
        return clicked;
    }

    /// <summary>
    /// Draws a clear multi-line guide when no items are currently in the shop counter or selected characters' inventories.
    /// </summary>
    static void DrawEmptyShopGuide(KitCanvas canvas, UiRect r, float s)
    {
        float px = 12f * s;
        float lineH = canvas.Renderer.LineHeight(px) + 5f * s;
        float y = r.Y + 6f * s;

        string line1 = Loc.Tr("To sell goods: drop items into this counter's Storage window, then set a price here.");
        string line2 = Loc.Tr("To request any item: switch to 'All items (Buy order)' above and search.");
        canvas.Renderer.DrawText(canvas.Renderer.FitText(line1, r.Width, px), r.X, y, px, canvas.Tokens.Main);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(line2, r.Width, px), r.X, y + lineH, px, canvas.Tokens.BrassLight);
    }

    /// <summary>
    /// Draws the searchable, categorized all-items catalog so the shop owner can post a buy order or sale price for any tradeable item in the game.
    /// </summary>
    void DrawShopCatalogList(KitCanvas canvas, PlayerInterface player, ExchangeView view, UiRect area, float s)
    {
        float pad = 10f * s;
        float searchH = 26f * s;
        var searchBoxR = new UiRect(area.X + pad, area.Y + 2f * s, area.Width - pad * 2f, searchH);
        _catalogSearch = MeitouPanelHelpers.DrawSearchBox(canvas, KitMotion.Id(BaseId + 12u), KitMotion.Id(BaseId + 13u),
            searchBoxR, _catalogSearch, Loc.Tr("Search any item to place a buy order..."), s);

        var listArea = new UiRect(area.X, searchBoxR.Y + searchH + 6f * s, area.Width,
            MathF.Max(10f, area.Y + area.Height - (searchBoxR.Y + searchH + 6f * s)));
        var innerR = new UiRect(listArea.X + pad, listArea.Y, listArea.Width - pad * 2f - 10f * s, MathF.Max(10f, listArea.Height - pad));

        var db = player.GameDb?.Invoke();
        var matches = QueryCatalog(db, _catalogSearch);
        if (matches.Count == 0)
        {
            DrawMutedHint(canvas, Loc.Tr("No items match your search."), innerR, s);
            return;
        }

        bool searching = _catalogSearch.Trim().Length > 0;
        var rows = BuildCategorizedCatalogRows(matches, searching);
        int shownItems = 0;
        for (int i = 0; i < rows.Count; i++)
        {
            if (!rows[i].IsCategory) shownItems++;
        }

        bool hasMore = searching && matches.Count > shownItems;
        float catH = 26f * s;
        float rowH = 34f * s;
        float contentH = MeasureShopRows(rows, catH, rowH) + (hasMore ? rowH : 0f);
        ulong scrollId = KitMotion.Id(BaseId + 0x16u);
        float scroll = canvas.Input.Scroll(scrollId, listArea, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);
        string needPriceTip = Loc.Tr("Set a unit price above 0 first.");

        canvas.Renderer.PushClip(innerR);
        float y = innerR.Y - scroll;
        for (int i = 0; i < rows.Count; i++)
        {
            var entry = rows[i];
            float h = entry.IsCategory ? catH : rowH;
            var rowR = new UiRect(innerR.X, y, innerR.Width, h);
            y += h;
            if (rowR.Y + rowR.Height < innerR.Y || rowR.Y > innerR.Y + innerR.Height) continue;

            if (entry.IsCategory)
            {
                if (DrawCategoryHeader(canvas, KitMotion.Id(BaseId + 0x2E0u, (int)entry.Category), rowR, entry.Category, entry.ItemCount,
                    entry.Expanded, s) && !searching)
                {
                    if (!_expandedCatalogCategories.Add(entry.Category)) _expandedCatalogCategories.Remove(entry.Category);
                }

                continue;
            }

            var item = matches[entry.ItemIndex];
            int effPrice = EffectivePrice(db, item.Record, 0, ShopQuality.Any);
            bool validPrice = effPrice > 0;
            bool validOrder = effPrice > 0 && (_permanentOrder || _count > 0);
            int sendCount = _permanentOrder ? 1 : _count;

            float buyBtnW = 84f * s;
            float sellBtnW = 68f * s;
            float gap = 6f * s;
            float x = rowR.X;
            DrawOptionalIcon(canvas, player, item.Record, rowR, ref x, s);

            float textW = MathF.Max(40f, rowR.X + rowR.Width - buyBtnW - sellBtnW - gap * 2f - 6f * s - x);
            float px = 12f * s;
            float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
            MeitouPanelHelpers.DrawLabelValue(canvas, item.Name, item.Category, canvas.Tokens.Main, canvas.Tokens.GreyedBright, x, textW, ty, px, s);

            string qualTag = ShopQuality.FilterLabel(item.Type, _qualityGrade, _exactQuality);
            var sellR = new UiRect(rowR.X + rowR.Width - buyBtnW - gap - sellBtnW, rowR.Y + 3f * s, sellBtnW, rowR.Height - 6f * s);
            string sellTip = !validPrice
                ? needPriceTip
                : qualTag.Length > 0
                    ? Loc.Tr("Sell {1} ({2}) at c.{3} each from this counter's storage.", item.Name, qualTag, effPrice)
                    : Loc.Tr("Sell {1} at c.{2} each from this counter's storage.", item.Name, effPrice);
            if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x280u, entry.ItemIndex), sellR, Loc.Tr("Set sell"), disabled: !validPrice,
                fontSize: 10.5f, uppercase: false, tooltip: sellTip))
                SendCatalogOrder(player, view, item.Record, effPrice, 0, buyOrder: false, qualityGrade: _qualityGrade, exactQuality: _exactQuality);

            var btnR = new UiRect(rowR.X + rowR.Width - buyBtnW, rowR.Y + 3f * s, buyBtnW, rowR.Height - 6f * s);
            string tip = !validOrder
                ? needPriceTip
                : _permanentOrder
                    ? qualTag.Length > 0
                        ? Loc.Tr("Post a permanent buy order for {1} ({2}) at c.{3} each.", item.Name, qualTag, effPrice)
                        : Loc.Tr("Post a permanent buy order for {1} at c.{2} each.", item.Name, effPrice)
                    : qualTag.Length > 0
                        ? Loc.Tr("Post a buy order for {1} x {2} ({3}) at c.{4} each.", item.Name, _count, qualTag, effPrice)
                        : Loc.Tr("Post a buy order for {1} x {2} at c.{3} each.", item.Name, _count, effPrice);
            if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x240u, entry.ItemIndex), btnR, Loc.Tr("Buy order"), disabled: !validOrder,
                fontSize: 10.5f, uppercase: false, tooltip: tip))
                SendCatalogOrder(player, view, item.Record, effPrice, sendCount, buyOrder: true, qualityGrade: _qualityGrade,
                    exactQuality: _exactQuality, permanent: _permanentOrder);
        }

        if (hasMore)
        {
            var moreR = new UiRect(innerR.X, y, innerR.Width, rowH);
            DrawMutedHint(canvas, Loc.Tr("{1} more items: type to filter.", matches.Count - shownItems), moreR, s);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, listArea, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Returns cached tradeable catalog items matching <paramref name="search"/>.
    /// </summary>
    List<CatalogItem> QueryCatalog(GameDatabase? db, string search)
    {
        if (db is null) return [];

        if (!ReferenceEquals(_catalogDb, db))
        {
            _catalogDb = db;
            _catalogItems = [.. db.Records.Values
                .Where(r => VendorList.IsItemType(r.Type) && !string.IsNullOrWhiteSpace(r.Name) && r.GetInt("item function") != 11)
                .Select(r =>
                {
                    var cat = MarketBrowserCatalog.CategoryOf(r);
                    return new CatalogItem(r.StringId, r.Name, MarketBrowserCatalog.CategoryLabel(cat), cat, r.Type);
                })
                .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)];
        }

        string needle = search.Trim();
        if (needle.Length == 0) return _catalogItems;

        return [.. _catalogItems.Where(e =>
            e.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || e.Category.Contains(needle, StringComparison.OrdinalIgnoreCase))];
    }

    /// <summary>
    /// Draws a labeled numeric edit well in <paramref name="r"/> and updates <paramref name="value"/> on commit.
    /// </summary>
    static void DrawNumberField(KitCanvas canvas, ulong id, UiRect r, string label, ref int value, int min, float s)
    {
        float px = 11.5f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        float labelW = canvas.Renderer.DrawText(label, r.X, ty, px, canvas.Tokens.GreyedBright);

        float fieldX = r.X + labelW + 8f * s;
        var fieldR = new UiRect(fieldX, r.Y + 1f * s, MathF.Max(50f * s, r.X + r.Width - fieldX), r.Height - 2f * s);
        canvas.Well(fieldR, 3f);

        var inputR = new UiRect(fieldR.X + 6f * s, fieldR.Y, fieldR.Width - 12f * s, fieldR.Height);
        if (canvas.EditableLabel(id, inputR, value.ToString(CultureInfo.InvariantCulture), canEdit: true, fontSize: 12.5f) is { } typed
            && int.TryParse(typed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed >= min)
            value = parsed;
    }

    /// <summary>
    /// Draws the shop owner's right column: active For Sale listings (with icons, stock status, and Clear) and active Buy Orders (with icons and Remove).
    /// </summary>
    void DrawShopManagerRight(KitCanvas canvas, PlayerInterface player, ExchangeView view, UiRect r, float s)
    {
        float headH = 18f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Active listings"), new UiRect(r.X, r.Y, r.Width, headH), s);

        var wellR = new UiRect(r.X, r.Y + headH + 5f * s, r.Width, r.Height - headH - 5f * s);
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        var entries = new List<(bool Header, string Label, string Detail, int RowIndex, string Button, string Record, sbyte Grade)>();
        bool addedSale = false;
        for (int i = 0; i < view.Rows.Count; i++)
        {
            var row = view.Rows[i];
            if (row.Kind != ExchangeRowKind.ShopRemovePrice) continue;

            if (!addedSale)
            {
                entries.Add((true, Loc.Tr("For sale"), "", -1, "", "", ShopQuality.Any));
                addedSale = true;
            }

            string detail = row.Stock > 0
                ? row.Detail + " (" + Loc.Tr("x{1}", row.Stock) + ")"
                : row.Detail + " (" + Loc.Tr("out of stock") + ")";
            entries.Add((false, row.Label, detail, i, row.Button, row.Record, row.QualityGrade));
        }

        bool addedOrders = false;
        for (int i = 0; i < view.Rows.Count; i++)
        {
            var row = view.Rows[i];
            if (row.Kind != ExchangeRowKind.ShopRemoveOrder) continue;

            if (!addedOrders)
            {
                entries.Add((true, Loc.Tr("Buy orders"), "", -1, "", "", ShopQuality.Any));
                addedOrders = true;
            }

            entries.Add((false, row.Label, row.Detail, i, row.Button, row.Record, row.QualityGrade));
        }

        float pad = 10f * s;
        var innerR = new UiRect(wellR.X + pad, wellR.Y + pad, wellR.Width - pad * 2f - 10f * s, MathF.Max(10f, wellR.Height - pad * 2f));
        if (entries.Count == 0)
        {
            DrawMutedHint(canvas, Loc.Tr("No active listings."), innerR, s);
            return;
        }

        float rowH = 32f * s;
        float contentH = entries.Count * rowH;
        ulong scrollId = KitMotion.Id(BaseId + 0x13u);
        float scroll = canvas.Input.Scroll(scrollId, wellR, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        for (int i = 0; i < entries.Count; i++)
        {
            var rowR = new UiRect(innerR.X, innerR.Y - scroll + i * rowH, innerR.Width, rowH);
            if (rowR.Y + rowR.Height < innerR.Y || rowR.Y > innerR.Y + innerR.Height) continue;

            var entry = entries[i];
            if (entry.Header)
            {
                MeitouPanelHelpers.DrawSectionHeader(canvas, entry.Label, rowR, s);
                continue;
            }

            if (DrawActionRow(canvas, player, KitMotion.Id(BaseId + 0x180u, i), rowR, entry.Label, entry.Detail, entry.Button, entry.Record,
                74f * s, s, entry.Grade))
                Send(player, view, entry.RowIndex, price: 0, count: 0);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, wellR, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Draws the customer's left column: stocked items available to buy from the counter, with item icons.
    /// </summary>
    void DrawShopCustomerLeft(KitCanvas canvas, PlayerInterface player, ExchangeView view, UiRect r, float s)
    {
        float headH = 18f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("For sale"), new UiRect(r.X, r.Y, r.Width, headH), s);

        var wellR = new UiRect(r.X, r.Y + headH + 5f * s, r.Width, r.Height - headH - 5f * s);
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        float pad = 10f * s;
        var innerR = new UiRect(wellR.X + pad, wellR.Y + pad, wellR.Width - pad * 2f - 10f * s, MathF.Max(10f, wellR.Height - pad * 2f));
        if (!view.Ready)
        {
            DrawMutedHint(canvas, Loc.Tr("This shop is closed."), innerR, s);
            return;
        }

        var rows = new List<int>();
        for (int i = 0; i < view.Rows.Count; i++)
        {
            if (view.Rows[i].Kind == ExchangeRowKind.ShopBuy) rows.Add(i);
        }

        if (rows.Count == 0)
        {
            DrawMutedHint(canvas, Loc.Tr("Nothing for sale."), innerR, s);
            return;
        }

        float rowH = 32f * s;
        float contentH = rows.Count * rowH;
        ulong scrollId = KitMotion.Id(BaseId + 0x14u);
        float scroll = canvas.Input.Scroll(scrollId, wellR, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);

        int tradeCount = _tradeQty == 0 ? int.MaxValue : _tradeQty;
        string buyButton = _tradeQty == 0 ? Loc.Tr("Buy all") : _tradeQty > 1 ? Loc.Tr("Buy x{1}", _tradeQty) : Loc.Tr("Buy");
        float buyBtnW = _tradeQty == 1 ? 74f * s : 86f * s;

        canvas.Renderer.PushClip(innerR);
        for (int i = 0; i < rows.Count; i++)
        {
            var rowR = new UiRect(innerR.X, innerR.Y - scroll + i * rowH, innerR.Width, rowH);
            if (rowR.Y + rowR.Height < innerR.Y || rowR.Y > innerR.Y + innerR.Height) continue;

            var row = view.Rows[rows[i]];
            if (DrawActionRow(canvas, player, KitMotion.Id(BaseId + 0x1C0u, i), rowR, row.Label, row.Detail, buyButton, row.Record, buyBtnW, s,
                row.QualityGrade, row.Item))
                Send(player, view, rows[i], count: tradeCount);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, wellR, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Draws the customer's right column: items the customer can sell right now, followed by all active buy orders, with item icons.
    /// </summary>
    void DrawShopCustomerRight(KitCanvas canvas, PlayerInterface player, ExchangeView view, UiRect r, float s)
    {
        float headH = 18f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Buy orders"), new UiRect(r.X, r.Y, r.Width, headH), s);

        var wellR = new UiRect(r.X, r.Y + headH + 5f * s, r.Width, r.Height - headH - 5f * s);
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        float pad = 10f * s;
        var innerR = new UiRect(wellR.X + pad, wellR.Y + pad, wellR.Width - pad * 2f - 10f * s, MathF.Max(10f, wellR.Height - pad * 2f));
        var entries = new List<(bool Header, string Label, string Detail, int RowIndex, string Button, string Record, sbyte Grade)>();
        bool addedSellable = false;
        for (int i = 0; i < view.Rows.Count; i++)
        {
            var row = view.Rows[i];
            if (row.Kind != ExchangeRowKind.ShopSell) continue;

            if (!addedSellable)
            {
                entries.Add((true, Loc.Tr("You can sell"), "", -1, "", "", ShopQuality.Any));
                addedSellable = true;
            }

            entries.Add((false, row.Label, row.Detail, i, row.Button, row.Record, row.QualityGrade));
        }

        if (view.Terms.Count > 0)
        {
            if (addedSellable) entries.Add((true, Loc.Tr("Buy orders"), "", -1, "", "", ShopQuality.Any));
            foreach (var term in view.Terms) entries.Add((false, term.Label, term.Detail, -1, "", term.Record, term.QualityGrade));
        }

        if (entries.Count == 0)
        {
            DrawMutedHint(canvas, Loc.Tr("No buy orders."), innerR, s);
            return;
        }

        float rowH = 32f * s;
        float contentH = entries.Count * rowH;
        ulong scrollId = KitMotion.Id(BaseId + 0x15u);
        float scroll = canvas.Input.Scroll(scrollId, wellR, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        for (int i = 0; i < entries.Count; i++)
        {
            var rowR = new UiRect(innerR.X, innerR.Y - scroll + i * rowH, innerR.Width, rowH);
            if (rowR.Y + rowR.Height < innerR.Y || rowR.Y > innerR.Y + innerR.Height) continue;

            var entry = entries[i];
            if (entry.Header)
            {
                MeitouPanelHelpers.DrawSectionHeader(canvas, entry.Label, rowR, s);
                continue;
            }

            if (entry.RowIndex >= 0)
            {
                int tradeCount = _tradeQty == 0 ? int.MaxValue : _tradeQty;
                string sellButton = _tradeQty == 0 ? Loc.Tr("Sell all") : _tradeQty > 1 ? Loc.Tr("Sell x{1}", _tradeQty) : entry.Button;
                float sellBtnW = _tradeQty == 1 ? 74f * s : 86f * s;
                if (DrawActionRow(canvas, player, KitMotion.Id(BaseId + 0x200u, i), rowR, entry.Label, entry.Detail, sellButton, entry.Record,
                    sellBtnW, s, entry.Grade, view.Rows[entry.RowIndex].Item))
                    Send(player, view, entry.RowIndex, count: tradeCount);
            }
            else
            {
                float x = rowR.X;
                DrawOptionalIcon(canvas, player, entry.Record, rowR, ref x, s);
                float px = 12f * s;
                float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
                var detailCol = entry.Grade >= 0 ? MeitouInventoryWindows.ItemQualityColour(entry.Grade) : canvas.Tokens.BrassLight;
                MeitouPanelHelpers.DrawLabelValue(canvas, entry.Label, entry.Detail, canvas.Tokens.Main, detailCol, x,
                    MathF.Max(20f, rowR.X + rowR.Width - x), ty, px, s);
            }
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, wellR, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Pairs consecutive <see cref="ExchangeRowKind.ShopSellPrice"/> and <see cref="ExchangeRowKind.ShopBuyOrder"/> rows for each item.
    /// </summary>
    static List<(string Name, string Record, int Stock, int SellRow, int BuyRow, sbyte QualityGrade, InventoryItemView? Item, int DefaultPrice)>
        PairShopItems(ExchangeView view)
    {
        var pairs = new List<(string, string, int, int, int, sbyte, InventoryItemView?, int)>();
        for (int i = 0; i + 1 < view.Rows.Count; i++)
        {
            if (view.Rows[i].Kind == ExchangeRowKind.ShopSellPrice && view.Rows[i + 1].Kind == ExchangeRowKind.ShopBuyOrder)
            {
                var row = view.Rows[i];
                pairs.Add((row.Label, row.Record, row.Stock, i, i + 1, row.QualityGrade, row.Item, row.DefaultPrice));
                i++;
            }
        }

        return pairs;
    }

    #endregion

    #region Drawing helpers

    /// <summary>
    /// Draws a row with an optional item icon, left label, optional right-aligned detail, and a forged button on the far right; returns true when clicked.
    /// </summary>
    static bool DrawActionRow(KitCanvas canvas, PlayerInterface player, ulong id, UiRect rowR, string label, string detail, string button,
        string record, float btnW, float s, sbyte qualityGrade = ShopQuality.Any, InventoryItemView? item = null)
    {
        float x = rowR.X;
        DrawOptionalIcon(canvas, player, record, rowR, ref x, s);

        float textW = MathF.Max(20f, rowR.X + rowR.Width - btnW - 8f * s - x);
        canvas.Input.SetItemTooltip(rowR with { Width = x + textW - rowR.X }, label, item);
        float px = 12f * s;
        float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        var detailCol = qualityGrade >= 0 ? MeitouInventoryWindows.ItemQualityColour(qualityGrade) : canvas.Tokens.BrassLight;
        MeitouPanelHelpers.DrawLabelValue(canvas, label, detail, canvas.Tokens.Main, detailCol, x, textW, ty, px, s);

        var btnR = new UiRect(rowR.X + rowR.Width - btnW, rowR.Y + 3f * s, btnW, rowR.Height - 6f * s);
        return canvas.ForgedButton(id, btnR, button, fontSize: 11f, uppercase: false);
    }

    /// <summary>
    /// Draws a square item icon slot at <paramref name="x"/> and advances <paramref name="x"/> when <paramref name="record"/> is non-empty.
    /// </summary>
    static void DrawOptionalIcon(KitCanvas canvas, PlayerInterface player, string record, UiRect rowR, ref float x, float s)
    {
        if (string.IsNullOrEmpty(record)) return;

        float sz = MathF.Min(26f * s, rowR.Height - 4f * s);
        var box = new UiRect(x, rowR.Y + (rowR.Height - sz) * 0.5f, sz, sz);
        MeitouPanelHelpers.TryDrawItemIcon(canvas, player, record, box, radius: 2f);
        x += sz + 7f * s;
    }

    /// <summary>
    /// Draws a section heading on the left with a readiness status label on the right and a soft rule between them.
    /// </summary>
    static void DrawStatusHeader(KitCanvas canvas, string caption, string status, bool positive, UiRect r, float s)
    {
        float px = 11f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        float leftW = canvas.Renderer.DrawText(caption, r.X, ty, px, canvas.Tokens.BrassLight, 0.85f * s, uppercase: true);

        float statusW = canvas.Renderer.MeasureText(status, px);
        var statusCol = positive ? canvas.Tokens.Good : canvas.Tokens.GreyedBright;
        canvas.Renderer.DrawText(status, r.X + r.Width - statusW, ty, px, statusCol);

        float ruleX = r.X + leftW + 8f * s;
        float ruleW = r.X + r.Width - statusW - 8f * s - ruleX;
        if (ruleW > 8f * s) canvas.Rule(ruleX, r.Y + r.Height * 0.5f, ruleW, soft: true);
    }

    /// <summary>
    /// Draws a muted single-line hint inside <paramref name="r"/>.
    /// </summary>
    static void DrawMutedHint(KitCanvas canvas, string text, UiRect r, float s)
    {
        float px = 12f * s;
        float ty = r.Y + (MathF.Min(r.Height, 28f * s) - canvas.Renderer.LineHeight(px)) * 0.5f;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(text, r.Width, px), r.X, ty, px, canvas.Tokens.GreyedBright);
    }

    /// <summary>
    /// Returns the short category label for an offered asset kind, with the holder's name for items when present.
    /// </summary>
    static string AssetTag(ExchangeRowKind kind, string detail) => kind switch
    {
        ExchangeRowKind.OfferMember or ExchangeRowKind.RemoveMember => detail.Length > 0 ? detail : Loc.Tr("Character"),
        ExchangeRowKind.OfferItem or ExchangeRowKind.RemoveItem => detail.Length > 0 ? Loc.Tr("Item") + ": " + detail : Loc.Tr("Item"),
        ExchangeRowKind.OfferProperty or ExchangeRowKind.RemoveProperty => detail.Length > 0 ? detail : Loc.Tr("Property"),
        ExchangeRowKind.OfferTech or ExchangeRowKind.RemoveTech => detail.Length > 0 ? detail : Loc.Tr("Technology"),
        _ => detail,
    };

    /// <summary>
    /// Finds the first row index in <paramref name="view"/> matching <paramref name="kind"/>, or -1 if absent.
    /// </summary>
    static int FindRow(ExchangeView view, ExchangeRowKind kind)
    {
        for (int i = 0; i < view.Rows.Count; i++)
        {
            if (view.Rows[i].Kind == kind) return i;
        }

        return -1;
    }

    #endregion
}
