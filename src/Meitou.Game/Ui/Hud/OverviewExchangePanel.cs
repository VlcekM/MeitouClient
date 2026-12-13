using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Dedicated Meitou UI panel for multiplayer faction barter and player shop counters (<see cref="ExchangeView"/>), drawn in place of the
/// Clan tab's normal columns while an exchange is open.
/// </summary>
sealed class OverviewExchangePanel
{
    #region State

    /// <summary>
    /// Base widget id for exchange controls; distinct from <see cref="OverviewClanTab"/>'s ids.
    /// </summary>
    const uint BaseId = 0x7400u;

    /// <summary>
    /// Last revision synced into <see cref="_moneyText"/> so server-side money updates reflect in the cats input box.
    /// </summary>
    int _syncedRevision = -1;

    /// <summary>
    /// Local cats input value (barter) or unit price input value (shop counter).
    /// </summary>
    int _price;

    /// <summary>
    /// Local buy order quantity input value (shop counter).
    /// </summary>
    int _count = 1;

    /// <summary>
    /// Whether a revision-consuming command was already sent during this frame's draw pass.
    /// </summary>
    bool _sent;

    #endregion

    #region Entry point

    /// <summary>
    /// Draws the active <paramref name="view"/> inside <paramref name="r"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, WorldSnapshot snapshot, ExchangeView view, UiRect r, float s)
    {
        _sent = false;
        if (!view.Shop && _syncedRevision != view.Revision)
        {
            _syncedRevision = view.Revision;
            _price = view.MyMoney;
        }

        if (view.Shop) DrawShop(canvas, player, view, r, s);
        else DrawBarter(canvas, player, snapshot, view, r, s);
    }

    /// <summary>
    /// Sends a single revision-bound exchange command if none has been sent this frame.
    /// </summary>
    void Send(PlayerInterface player, ExchangeView view, int row, int price = 0, int count = 0)
    {
        if (_sent) return;

        _sent = true;
        player.Say(new ExchangeCommand(-1, "", view.Revision, row, price, count) { Tick = player.Session.CommandTick });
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
    /// Draws the left barter column: cats input with balance and grouped offerable assets (characters, items, property).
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

        var listWellR = new UiRect(wellR.X, ruleY + 6f * s, wellR.Width, wellR.Y + wellR.Height - (ruleY + 6f * s));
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
    /// Draws the scrollable grouped list of offerable characters, items, and properties in <paramref name="area"/>.
    /// </summary>
    void DrawOfferableList(KitCanvas canvas, PlayerInterface player, ExchangeView view, UiRect area, float s)
    {
        var items = new List<(bool Header, string Title, string Detail, int RowIndex, string Button)>();
        AppendOfferGroup(items, view, ExchangeRowKind.OfferMember, Loc.Tr("Characters"));
        AppendOfferGroup(items, view, ExchangeRowKind.OfferItem, Loc.Tr("Items"));
        AppendOfferGroup(items, view, ExchangeRowKind.OfferProperty, Loc.Tr("Property"));

        float pad = 10f * s;
        var innerR = new UiRect(area.X + pad, area.Y + 4f * s, area.Width - pad * 2f - 10f * s, MathF.Max(10f, area.Height - pad - 4f * s));
        if (items.Count == 0)
        {
            DrawMutedHint(canvas, Loc.Tr("Select characters to offer them or their items."), innerR, s);
            return;
        }

        float rowH = 28f * s;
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

            if (DrawActionRow(canvas, KitMotion.Id(BaseId + 0x20u, i), rowR, entry.Title, entry.Detail, entry.Button, 76f * s, s))
                Send(player, view, entry.RowIndex);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, area, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Appends a section header and all rows of <paramref name="kind"/> from <paramref name="view"/> if any exist.
    /// </summary>
    static void AppendOfferGroup(List<(bool Header, string Title, string Detail, int RowIndex, string Button)> list, ExchangeView view,
        ExchangeRowKind kind, string heading)
    {
        bool addedHeader = false;
        for (int i = 0; i < view.Rows.Count; i++)
        {
            var row = view.Rows[i];
            if (row.Kind != kind) continue;

            if (!addedHeader)
            {
                list.Add((true, heading, "", -1, ""));
                addedHeader = true;
            }

            list.Add((false, row.Label, row.Detail, i, row.Button));
        }
    }

    /// <summary>
    /// Draws the right barter column: what you give (with inline Remove buttons), what the other faction gives, and pinned Accept/Decline buttons.
    /// </summary>
    void DrawBarterRight(KitCanvas canvas, PlayerInterface player, WorldSnapshot snapshot, ExchangeView view, UiRect r, float s)
    {
        float headH = 18f * s;
        string heading = Loc.Tr("Trade") + " · " + view.Title;
        MeitouPanelHelpers.DrawSectionHeader(canvas, heading, new UiRect(r.X, r.Y, r.Width, headH), s);

        var wellR = new UiRect(r.X, r.Y + headH + 5f * s, r.Width, r.Height - headH - 5f * s);
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        float pad = 10f * s;
        float footerH = 38f * s;
        float footerY = wellR.Y + wellR.Height - footerH - pad;
        var summaryArea = new UiRect(wellR.X, wellR.Y, wellR.Width, MathF.Max(20f, footerY - wellR.Y - 8f * s));
        DrawBarterSummary(canvas, player, snapshot, view, summaryArea, s);

        canvas.Rule(wellR.X + pad, footerY - 6f * s, wellR.Width - pad * 2f, soft: true);
        DrawBarterFooter(canvas, player, view, new UiRect(wellR.X + pad, footerY, wellR.Width - pad * 2f, footerH), s);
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
        float rowH = 28f * s;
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
        string Button);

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

        string myStatus = view.Ready ? Loc.Tr("Accepted") + " ✓" : Loc.Tr("Not ready");
        entries.Add(new(SummaryKind.Section, Loc.Tr("You give"), myStatus, view.Ready, false, -1, 0, ""));

        bool myEmpty = true;
        if (view.MyMoney > 0)
        {
            myEmpty = false;
            bool shortFunds = view.MyMoney > snapshot.Viewer.Money;
            string amount = "c." + view.MyMoney.ToString("N0", CultureInfo.InvariantCulture);
            entries.Add(new(SummaryKind.Row, Loc.Tr("Cats"), amount, !shortFunds, shortFunds, setMoneyRow, 0, Loc.Tr("Remove")));
        }

        for (int i = 0; i < view.Rows.Count; i++)
        {
            var row = view.Rows[i];
            if (row.Kind is not (ExchangeRowKind.RemoveMember or ExchangeRowKind.RemoveItem or ExchangeRowKind.RemoveProperty)) continue;

            myEmpty = false;
            string tag = AssetTag(row.Kind, row.Detail);
            entries.Add(new(SummaryKind.Row, row.Label, tag, false, false, i, 0, row.Button));
        }

        if (myEmpty) entries.Add(new(SummaryKind.Empty, Loc.Tr("Nothing offered yet."), "", false, false, -1, 0, ""));

        entries.Add(new(SummaryKind.Spacer, "", "", false, false, -1, 0, ""));

        string otherStatus = view.OtherReady ? Loc.Tr("Accepted") + " ✓" : Loc.Tr("Waiting");
        entries.Add(new(SummaryKind.Section, Loc.Tr("{1} gives", view.Title), otherStatus, view.OtherReady, false, -1, 0, ""));

        bool otherEmpty = true;
        if (view.OtherMoney > 0)
        {
            otherEmpty = false;
            string amount = "c." + view.OtherMoney.ToString("N0", CultureInfo.InvariantCulture);
            entries.Add(new(SummaryKind.Row, Loc.Tr("Cats"), amount, true, false, -1, 0, ""));
        }

        foreach (var term in view.Terms)
        {
            otherEmpty = false;
            entries.Add(new(SummaryKind.Row, term.Label, AssetTag(term.Kind, term.Detail), false, false, -1, 0, ""));
        }

        if (otherEmpty) entries.Add(new(SummaryKind.Empty, Loc.Tr("Nothing offered yet."), "", false, false, -1, 0, ""));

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
    /// Draws an asset or cats row in the summary, with an inline button when <see cref="SummaryEntry.ActionRow"/> is set.
    /// </summary>
    void DrawSummaryAssetRow(KitCanvas canvas, PlayerInterface player, ExchangeView view, SummaryEntry entry, ulong id, UiRect rowR, float s)
    {
        float btnW = entry.ActionRow >= 0 ? 76f * s : 0f;
        float textW = btnW > 0f ? rowR.Width - btnW - 8f * s : rowR.Width;
        float px = 12.5f * s;
        float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        var valCol = entry.Danger ? canvas.Tokens.BadBright : entry.Highlight ? canvas.Tokens.BrassLight : canvas.Tokens.GreyedBright;
        MeitouPanelHelpers.DrawLabelValue(canvas, entry.Left, entry.Right, canvas.Tokens.Main, valCol, rowR.X, textW, ty, px, s);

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
        string acceptLabel = view.Ready ? Loc.Tr("Accepted") + " ✓" : Loc.Tr("Accept");
        string tip = Loc.Tr("Both factions must accept to complete the trade. Any change resets approval.");
        if (canvas.ForgedButton(KitMotion.Id(BaseId + 4u), acceptR, acceptLabel, selected: view.Ready, disabled: acceptRow < 0, fontSize: 12f,
            uppercase: false, tooltip: tip))
            Send(player, view, acceptRow);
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
        float leftW = MathF.Round((bodyR.Width - gap) * 0.5f);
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
            float toggleW = 116f * s;
            var toggleR = new UiRect(rightEdge - toggleW, r.Y + 2f * s, toggleW, r.Height - 4f * s);
            string label = view.Ready ? Loc.Tr("Shop: Open") : Loc.Tr("Shop: Closed");
            if (canvas.ForgedButton(KitMotion.Id(BaseId + 7u), toggleR, label, selected: view.Ready, disabled: toggleRow < 0, fontSize: 11.5f,
                uppercase: false))
                Send(player, view, toggleRow);

            rightEdge = toggleR.X - gap;
        }

        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Shop counter"), new UiRect(r.X, r.Y, MathF.Max(40f, rightEdge - r.X), r.Height), s);
    }

    /// <summary>
    /// Draws the shop owner's left column: Price and Quantity inputs above the list of configurable items.
    /// </summary>
    void DrawShopManagerLeft(KitCanvas canvas, PlayerInterface player, ExchangeView view, UiRect r, float s)
    {
        float headH = 18f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Configure items"), new UiRect(r.X, r.Y, r.Width, headH), s);

        var wellR = new UiRect(r.X, r.Y + headH + 5f * s, r.Width, r.Height - headH - 5f * s);
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        float pad = 10f * s;
        float barH = 30f * s;
        DrawShopInputs(canvas, new UiRect(wellR.X + pad, wellR.Y + pad, wellR.Width - pad * 2f, barH), s);

        float ruleY = wellR.Y + pad + barH + 8f * s;
        canvas.Rule(wellR.X + pad, ruleY, wellR.Width - pad * 2f, soft: true);

        var area = new UiRect(wellR.X, ruleY + 6f * s, wellR.Width, wellR.Y + wellR.Height - (ruleY + 6f * s));
        var pairs = PairShopItems(view);
        var innerR = new UiRect(area.X + pad, area.Y + 4f * s, area.Width - pad * 2f - 10f * s, MathF.Max(10f, area.Height - pad - 4f * s));
        if (pairs.Count == 0)
        {
            DrawMutedHint(canvas, Loc.Tr("Place goods in the counter or select a character carrying items."), innerR, s);
            return;
        }

        float rowH = 32f * s;
        float contentH = pairs.Count * rowH;
        ulong scrollId = KitMotion.Id(BaseId + 0x12u);
        float scroll = canvas.Input.Scroll(scrollId, area, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        for (int i = 0; i < pairs.Count; i++)
        {
            var rowR = new UiRect(innerR.X, innerR.Y - scroll + i * rowH, innerR.Width, rowH);
            if (rowR.Y + rowR.Height < innerR.Y || rowR.Y > innerR.Y + innerR.Height) continue;

            var pair = pairs[i];
            float buyBtnW = 86f * s;
            float sellBtnW = 64f * s;
            float gap = 6f * s;
            float textW = MathF.Max(40f, rowR.Width - buyBtnW - sellBtnW - gap * 2f - 6f * s);
            float px = 12.5f * s;
            float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
            canvas.Renderer.DrawText(canvas.Renderer.FitText(pair.Name, textW, px), rowR.X, ty, px, canvas.Tokens.Main);

            var sellR = new UiRect(rowR.X + rowR.Width - buyBtnW - gap - sellBtnW, rowR.Y + 3f * s, sellBtnW, rowR.Height - 6f * s);
            if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x100u, i), sellR, Loc.Tr("Sell"), fontSize: 11f, uppercase: false))
                Send(player, view, pair.SellRow, price: _price);

            var buyR = new UiRect(rowR.X + rowR.Width - buyBtnW, rowR.Y + 3f * s, buyBtnW, rowR.Height - 6f * s);
            if (canvas.ForgedButton(KitMotion.Id(BaseId + 0x140u, i), buyR, Loc.Tr("Buy order"), fontSize: 11f, uppercase: false))
                Send(player, view, pair.BuyRow, price: _price, count: _count);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, area, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Draws the Price (c.) and Quantity inputs side by side for configuring shop listings.
    /// </summary>
    void DrawShopInputs(KitCanvas canvas, UiRect r, float s)
    {
        float gap = 14f * s;
        float halfW = MathF.Round((r.Width - gap) * 0.5f);
        DrawNumberField(canvas, KitMotion.Id(BaseId + 8u), new UiRect(r.X, r.Y, halfW, r.Height), Loc.Tr("Price"), ref _price, 0, s);
        DrawNumberField(canvas, KitMotion.Id(BaseId + 9u), new UiRect(r.X + halfW + gap, r.Y, r.Width - halfW - gap, r.Height),
            Loc.Tr("Quantity"), ref _count, 0, s);
    }

    /// <summary>
    /// Draws a labeled numeric edit well in <paramref name="r"/> and updates <paramref name="value"/> on commit.
    /// </summary>
    static void DrawNumberField(KitCanvas canvas, ulong id, UiRect r, string label, ref int value, int min, float s)
    {
        float px = 12f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        float labelW = canvas.Renderer.DrawText(label, r.X, ty, px, canvas.Tokens.GreyedBright);

        float fieldX = r.X + labelW + 8f * s;
        var fieldR = new UiRect(fieldX, r.Y + 2f * s, MathF.Max(50f * s, r.X + r.Width - fieldX), r.Height - 4f * s);
        canvas.Well(fieldR, 3f);

        var inputR = new UiRect(fieldR.X + 6f * s, fieldR.Y, fieldR.Width - 12f * s, fieldR.Height);
        if (canvas.EditableLabel(id, inputR, value.ToString(CultureInfo.InvariantCulture), canEdit: true, fontSize: 12.5f) is { } typed
            && int.TryParse(typed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed >= min)
            value = parsed;
    }

    /// <summary>
    /// Draws the shop owner's right column: active For Sale listings (with Clear) and active Buy Orders (with Remove).
    /// </summary>
    void DrawShopManagerRight(KitCanvas canvas, PlayerInterface player, ExchangeView view, UiRect r, float s)
    {
        float headH = 18f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Active listings"), new UiRect(r.X, r.Y, r.Width, headH), s);

        var wellR = new UiRect(r.X, r.Y + headH + 5f * s, r.Width, r.Height - headH - 5f * s);
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        var entries = new List<(bool Header, string Label, string Detail, int RowIndex, string Button)>();
        bool addedSale = false;
        for (int i = 0; i < view.Rows.Count; i++)
        {
            var row = view.Rows[i];
            if (row.Kind != ExchangeRowKind.ShopSellPrice || row.Detail.Length == 0) continue;

            if (!addedSale)
            {
                entries.Add((true, Loc.Tr("For sale"), "", -1, ""));
                addedSale = true;
            }

            entries.Add((false, row.Label, row.Detail, i, Loc.Tr("Clear")));
        }

        bool addedOrders = false;
        for (int i = 0; i < view.Rows.Count; i++)
        {
            var row = view.Rows[i];
            if (row.Kind != ExchangeRowKind.ShopRemoveOrder) continue;

            if (!addedOrders)
            {
                entries.Add((true, Loc.Tr("Buy orders"), "", -1, ""));
                addedOrders = true;
            }

            entries.Add((false, row.Label, row.Detail, i, row.Button));
        }

        float pad = 10f * s;
        var innerR = new UiRect(wellR.X + pad, wellR.Y + pad, wellR.Width - pad * 2f - 10f * s, MathF.Max(10f, wellR.Height - pad * 2f));
        if (entries.Count == 0)
        {
            DrawMutedHint(canvas, Loc.Tr("No active listings."), innerR, s);
            return;
        }

        float rowH = 28f * s;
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

            if (DrawActionRow(canvas, KitMotion.Id(BaseId + 0x180u, i), rowR, entry.Label, entry.Detail, entry.Button, 76f * s, s))
                Send(player, view, entry.RowIndex, price: 0, count: 0);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, wellR, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Draws the customer's left column: items available to buy from the counter.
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

        float rowH = 28f * s;
        float contentH = rows.Count * rowH;
        ulong scrollId = KitMotion.Id(BaseId + 0x14u);
        float scroll = canvas.Input.Scroll(scrollId, wellR, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        for (int i = 0; i < rows.Count; i++)
        {
            var rowR = new UiRect(innerR.X, innerR.Y - scroll + i * rowH, innerR.Width, rowH);
            if (rowR.Y + rowR.Height < innerR.Y || rowR.Y > innerR.Y + innerR.Height) continue;

            var row = view.Rows[rows[i]];
            if (DrawActionRow(canvas, KitMotion.Id(BaseId + 0x1C0u, i), rowR, row.Label, row.Detail, row.Button, 76f * s, s))
                Send(player, view, rows[i]);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, wellR, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Draws the customer's right column: items the customer can sell right now, followed by all active buy orders.
    /// </summary>
    void DrawShopCustomerRight(KitCanvas canvas, PlayerInterface player, ExchangeView view, UiRect r, float s)
    {
        float headH = 18f * s;
        MeitouPanelHelpers.DrawSectionHeader(canvas, Loc.Tr("Buy orders"), new UiRect(r.X, r.Y, r.Width, headH), s);

        var wellR = new UiRect(r.X, r.Y + headH + 5f * s, r.Width, r.Height - headH - 5f * s);
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        float pad = 10f * s;
        var innerR = new UiRect(wellR.X + pad, wellR.Y + pad, wellR.Width - pad * 2f - 10f * s, MathF.Max(10f, wellR.Height - pad * 2f));
        var entries = new List<(bool Header, string Label, string Detail, int RowIndex, string Button)>();
        bool addedSellable = false;
        for (int i = 0; i < view.Rows.Count; i++)
        {
            var row = view.Rows[i];
            if (row.Kind != ExchangeRowKind.ShopSell) continue;

            if (!addedSellable)
            {
                entries.Add((true, Loc.Tr("You can sell"), "", -1, ""));
                addedSellable = true;
            }

            entries.Add((false, row.Label, row.Detail, i, row.Button));
        }

        if (view.Terms.Count > 0)
        {
            if (addedSellable) entries.Add((true, Loc.Tr("Buy orders"), "", -1, ""));
            foreach (var term in view.Terms) entries.Add((false, term.Label, term.Detail, -1, ""));
        }

        if (entries.Count == 0)
        {
            DrawMutedHint(canvas, Loc.Tr("No buy orders."), innerR, s);
            return;
        }

        float rowH = 28f * s;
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
                if (DrawActionRow(canvas, KitMotion.Id(BaseId + 0x200u, i), rowR, entry.Label, entry.Detail, entry.Button, 76f * s, s))
                    Send(player, view, entry.RowIndex);
            }
            else
            {
                float px = 12.5f * s;
                float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
                MeitouPanelHelpers.DrawLabelValue(canvas, entry.Label, entry.Detail, canvas.Tokens.Main, canvas.Tokens.BrassLight, rowR.X,
                    rowR.Width, ty, px, s);
            }
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, wellR, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// Pairs consecutive <see cref="ExchangeRowKind.ShopSellPrice"/> and <see cref="ExchangeRowKind.ShopBuyOrder"/> rows for each item.
    /// </summary>
    static List<(string Name, int SellRow, int BuyRow)> PairShopItems(ExchangeView view)
    {
        var pairs = new List<(string, int, int)>();
        for (int i = 0; i + 1 < view.Rows.Count; i++)
        {
            if (view.Rows[i].Kind == ExchangeRowKind.ShopSellPrice && view.Rows[i + 1].Kind == ExchangeRowKind.ShopBuyOrder)
            {
                pairs.Add((view.Rows[i].Label, i, i + 1));
                i++;
            }
        }

        return pairs;
    }

    #endregion

    #region Drawing helpers

    /// <summary>
    /// Draws a row with a left label, an optional right-aligned detail, and a forged button on the far right; returns true when clicked.
    /// </summary>
    static bool DrawActionRow(KitCanvas canvas, ulong id, UiRect rowR, string label, string detail, string button, float btnW, float s)
    {
        float textW = MathF.Max(20f, rowR.Width - btnW - 8f * s);
        float px = 12.5f * s;
        float ty = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        MeitouPanelHelpers.DrawLabelValue(canvas, label, detail, canvas.Tokens.Main, canvas.Tokens.GreyedBright, rowR.X, textW, ty, px, s);

        var btnR = new UiRect(rowR.X + rowR.Width - btnW, rowR.Y + 2f * s, btnW, rowR.Height - 4f * s);
        return canvas.ForgedButton(id, btnR, button, fontSize: 11.5f, uppercase: false);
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
        ExchangeRowKind.OfferMember or ExchangeRowKind.RemoveMember => Loc.Tr("Character"),
        ExchangeRowKind.OfferItem or ExchangeRowKind.RemoveItem => detail.Length > 0 ? Loc.Tr("Item") + " · " + detail : Loc.Tr("Item"),
        ExchangeRowKind.OfferProperty or ExchangeRowKind.RemoveProperty => Loc.Tr("Property"),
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
