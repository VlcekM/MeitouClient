using System.Globalization;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Ui;

/// <summary>
/// Two-column trading panel for the Faithful standalone trade window (<see cref="ExchangeWindow"/>); the Meitou UI renders
/// <see cref="ExchangeView"/> directly in <c>OverviewExchangePanel</c> inside <c>MeitouExchangeWindow</c>.
/// </summary>
sealed class ExchangePanel(PlayerInterface player)
{
    #region State

    /// <summary>
    /// Unit price or cats staged for the next Offer / Sell / Buy order click.
    /// </summary>
    int _price;

    /// <summary>
    /// Maximum units staged for the next Buy order click.
    /// </summary>
    int _count = 1;

    /// <summary>
    /// Whether shop listings use each item's default game value instead of <see cref="_price"/>.
    /// </summary>
    bool _useDefaultPrice;

    /// <summary>
    /// Whether new buy orders stay open permanently until storage is full or funds run out.
    /// </summary>
    bool _permanentOrder;

    /// <summary>
    /// Bulk trade quantity selected in customer view (<c>0</c> trades all available units).
    /// </summary>
    int _tradeQty = 1;

    /// <summary>
    /// Quality tier staged for the next Sell or Buy order click (<see cref="ShopQuality.Any"/> for any quality, or <c>0..5</c>).
    /// </summary>
    sbyte _qualityGrade = ShopQuality.Any;

    /// <summary>
    /// When true and <see cref="_qualityGrade"/> is <c>0..4</c>, sale prices and buy orders require an exact quality match.
    /// </summary>
    bool _exactQuality = true;

    /// <summary>
    /// Asset page.
    /// </summary>
    int _page;

    /// <summary>
    /// Terms page.
    /// </summary>
    int _terms;

    /// <summary>
    /// Action prefix currently used when building Faithful button rows.
    /// </summary>
    string _actionPrefix = "exchange:";

    /// <summary>
    /// Resets local staged inputs and paging before opening a new trade or shop counter.
    /// </summary>
    internal void Reset()
    {
        _price = 0;
        _page = 0;
        _terms = 0;
        _count = 1;
        _useDefaultPrice = false;
        _permanentOrder = false;
        _tradeQty = 1;
        _qualityGrade = ShopQuality.Any;
        _exactQuality = true;
    }

    #endregion

    #region Left column

    /// <summary>
    /// Left-column controls: actions, staged cats/price controls, and offerable assets or shop items.
    /// </summary>
    internal List<PlayerInterface.HudLine> Rows(ExchangeView view, string actionPrefix)
    {
        _actionPrefix = actionPrefix;
        return view.Shop ? ShopRows(view) : BarterRows(view);
    }

    /// <summary>
    /// Left-column lines for player-to-player barter: Accept/Decline, cats controls, and grouped offerable assets.
    /// </summary>
    List<PlayerInterface.HudLine> BarterRows(ExchangeView view)
    {
        var lines = new List<PlayerInterface.HudLine>
        {
            new("---" + Loc.Tr("Trade") + " · " + view.Title + "---", "", PlayerInterface.GreyColour),
        };

        int acceptRow = FindRow(view, ExchangeRowKind.Accept);
        int declineRow = FindRow(view, ExchangeRowKind.Decline);
        int moneyRow = FindRow(view, ExchangeRowKind.SetMoney);

        if (acceptRow >= 0)
            lines.Add(Button(view.Ready ? Loc.Tr("Accepted") + " ✓" : Loc.Tr("Not ready"),
                view.Ready ? Loc.Tr("Accepted") : Loc.Tr("Accept"), view.Revision + ":" + acceptRow));
        else lines.Add(new(Loc.Tr("Accept"), Loc.Tr("Leaders only"), PlayerInterface.GreyColour));

        if (declineRow >= 0) lines.Add(Button(Loc.Tr("Trade"), Loc.Tr("Decline"), view.Revision + ":" + declineRow));

        lines.Add(new("---" + Loc.Tr("Cats") + "---", "", PlayerInterface.GreyColour));
        lines.Add(Button("c." + _price.ToString(CultureInfo.InvariantCulture), Loc.Tr("Set"), view.Revision + ":" + moneyRow));
        AddSteps(lines, "price");

        var offerable = BuildOfferableLines(view);
        int start = Page(lines, ref _page, offerable.Count, "page");
        lines.AddRange(offerable.Skip(start).Take(10));

        return lines;
    }

    /// <summary>
    /// Builds grouped offerable asset rows (characters, items, property) for the barter left column.
    /// </summary>
    List<PlayerInterface.HudLine> BuildOfferableLines(ExchangeView view)
    {
        var list = new List<PlayerInterface.HudLine>();
        AppendGroup(list, view, ExchangeRowKind.OfferMember, Loc.TrIn("people", "Characters"));
        AppendGroup(list, view, ExchangeRowKind.OfferItem, Loc.Tr("Items"));
        AppendGroup(list, view, ExchangeRowKind.OfferProperty, Loc.Tr("Property"));
        AppendGroup(list, view, ExchangeRowKind.OfferTech, Loc.Tr("Technology"));
        if (list.Count == 0) list.Add(new(Loc.Tr("Select characters to offer them or their items."), "", PlayerInterface.GreyColour));

        return list;
    }

    /// <summary>
    /// Left-column lines for a player shop counter.
    /// </summary>
    List<PlayerInterface.HudLine> ShopRows(ExchangeView view)
    {
        var lines = new List<PlayerInterface.HudLine> { new("---" + Loc.Tr("Shop counter") + "---", "", PlayerInterface.GreyColour) };
        lines.Add(Button("", Loc.Tr("Close"), view.Revision + ":-1"));

        int refreshRow = FindRow(view, ExchangeRowKind.Refresh);
        if (refreshRow >= 0) lines.Add(Button("", Loc.Tr("Refresh"), view.Revision + ":" + refreshRow));

        if (view.Manager)
        {
            int toggleRow = FindRow(view, ExchangeRowKind.ShopToggle);
            if (toggleRow >= 0)
                lines.Add(Button(Loc.Tr("Shop counter"), view.Ready ? Loc.Tr("Shop: Open") : Loc.Tr("Shop: Closed"),
                    view.Revision + ":" + toggleRow));

            int townsfolkRow = FindRow(view, ExchangeRowKind.ShopTownsfolkToggle);
            if (townsfolkRow >= 0)
                lines.Add(Button(Loc.Tr("Sell to townsfolk"), view.SellToTownsfolk ? Loc.Tr("Townsfolk: On") : Loc.Tr("Townsfolk: Off"),
                    view.Revision + ":" + townsfolkRow));

            string priceHeading = _useDefaultPrice
                ? "---" + Loc.Tr("Price") + ": " + Loc.Tr("Default") + "---"
                : "---" + Loc.Tr("Price") + ": c." + _price.ToString(CultureInfo.InvariantCulture) + "---";
            lines.Add(new(priceHeading, "", PlayerInterface.GreyColour));
            lines.Add(Button(Loc.Tr("Default"), _useDefaultPrice ? Loc.Tr("On") : Loc.Tr("Off"), "price:-1"));
            AddSteps(lines, "price");

            string qtyHeading = _permanentOrder
                ? "---" + Loc.Tr("Quantity") + ": " + Loc.Tr("Permanent") + "---"
                : "---" + Loc.Tr("Quantity") + ": " + _count.ToString(CultureInfo.InvariantCulture) + "---";
            lines.Add(new(qtyHeading, "", PlayerInterface.GreyColour));
            lines.Add(Button(Loc.Tr("Permanent"), _permanentOrder ? Loc.Tr("On") : Loc.Tr("Off"), "count:-1"));
            AddSteps(lines, "count");

            string qualLabel = ShopQuality.CombinedSelectorLabel(_qualityGrade, _exactQuality);
            lines.Add(new("---" + Loc.Tr("Quality") + ": " + qualLabel + "---", "", PlayerInterface.GreyColour));
            lines.Add(Button(qualLabel, Loc.Tr("Any"), "qual:0"));
            lines.Add(Button("", "‹", "qual:-1"));
            lines.Add(Button("", "›", "qual:1"));
            if (_qualityGrade >= 0 && _qualityGrade < ShopQuality.MaxGrade)
                lines.Add(Button("", _exactQuality ? Loc.Tr("Exact only") : Loc.Tr("or higher"), "qual:2"));
        }
        else if (view.Ready)
        {
            string qtyText = _tradeQty == 0 ? Loc.Tr("All") : _tradeQty.ToString(CultureInfo.InvariantCulture);
            lines.Add(Button(Loc.Tr("Qty") + ": " + qtyText, Loc.Tr("Cycle"), "qty:1"));
        }

        var items = BuildShopActionLines(view);
        int start = Page(lines, ref _page, items.Count, "page");
        lines.AddRange(items.Skip(start).Take(10));

        return lines;
    }

    /// <summary>
    /// Builds the actionable item rows for a shop counter's left column.
    /// </summary>
    List<PlayerInterface.HudLine> BuildShopActionLines(ExchangeView view)
    {
        var list = new List<PlayerInterface.HudLine>();
        if (view.Manager)
        {
            for (int i = 0; i < view.Rows.Count; i++)
            {
                var row = view.Rows[i];
                if (row.Kind is not (ExchangeRowKind.ShopSellPrice or ExchangeRowKind.ShopBuyOrder)) continue;

                string label = row.Detail.Length > 0 ? row.Label + " (" + row.Detail + ")" : row.Label;
                list.Add(Button(label, row.Button, view.Revision + ":" + i) with { Item = row.Item });
            }

            if (list.Count == 0)
                list.Add(new(Loc.Tr("Place goods in the counter or select a character carrying items."), "", PlayerInterface.GreyColour));

            return list;
        }

        if (!view.Ready)
        {
            list.Add(new(Loc.Tr("This shop is closed."), "", PlayerInterface.GreyColour));
            return list;
        }

        AppendGroup(list, view, ExchangeRowKind.ShopBuy, Loc.Tr("For sale"));
        AppendGroup(list, view, ExchangeRowKind.ShopSell, Loc.Tr("You can sell"));
        if (list.Count == 0) list.Add(new(Loc.Tr("Nothing for sale."), "", PlayerInterface.GreyColour));

        return list;
    }

    #endregion

    #region Right column

    /// <summary>
    /// Right-column summary: live outgoing/incoming offers in barter, or active listings and buy orders in shop mode.
    /// </summary>
    internal List<PlayerInterface.HudLine> Terms(ExchangeView view, string actionPrefix)
    {
        _actionPrefix = actionPrefix;
        return view.Shop ? ShopTerms(view) : BarterTerms(view);
    }

    /// <summary>
    /// Right-column summary for player-to-player barter: You give (with Remove buttons) and what the other faction gives.
    /// </summary>
    List<PlayerInterface.HudLine> BarterTerms(ExchangeView view)
    {
        var lines = new List<PlayerInterface.HudLine> { new("---" + Loc.Tr("Offer") + "---", "", PlayerInterface.GreyColour) };
        var body = new List<PlayerInterface.HudLine>();

        string myStatus = view.Ready ? Loc.Tr("Accepted") + " ✓" : Loc.Tr("Not ready");
        body.Add(new("---" + Loc.Tr("You give") + " (" + myStatus + ")---", "", PlayerInterface.GreyColour));

        bool myEmpty = true;
        int moneyRow = FindRow(view, ExchangeRowKind.SetMoney);
        if (view.MyMoney > 0)
        {
            myEmpty = false;
            body.Add(Button(Loc.Tr("Cats") + ": c." + view.MyMoney.ToString(CultureInfo.InvariantCulture), Loc.Tr("Clear"),
                "zero:" + view.Revision + ":" + moneyRow));
        }

        for (int i = 0; i < view.Rows.Count; i++)
        {
            var row = view.Rows[i];
            if (row.Kind is not (ExchangeRowKind.RemoveMember or ExchangeRowKind.RemoveItem or ExchangeRowKind.RemoveProperty
                or ExchangeRowKind.RemoveTech))
                continue;

            myEmpty = false;
            if (row.Button.Length > 0) body.Add(Button(row.Label, row.Button, view.Revision + ":" + i) with { Item = row.Item });
            else body.Add(new("  " + row.Label, row.Detail, PlayerInterface.GreyColour) { Item = row.Item });
        }

        if (myEmpty) body.Add(new(Loc.Tr("Nothing offered yet."), "", PlayerInterface.GreyColour));

        string otherStatus = view.OtherReady ? Loc.Tr("Accepted") + " ✓" : Loc.Tr("Waiting");
        body.Add(new("---" + Loc.Tr("{1} gives", view.Title) + " (" + otherStatus + ")---", "", PlayerInterface.GreyColour));

        bool otherEmpty = true;
        if (view.OtherMoney > 0)
        {
            otherEmpty = false;
            body.Add(new(Loc.Tr("Cats"), "c." + view.OtherMoney.ToString(CultureInfo.InvariantCulture)));
        }

        foreach (var term in view.Terms)
        {
            otherEmpty = false;
            body.Add(new(term.Label, term.Detail) { Item = term.Item });
        }

        if (otherEmpty) body.Add(new(Loc.Tr("Nothing offered yet."), "", PlayerInterface.GreyColour));

        int start = Page(lines, ref _terms, body.Count, "terms");
        lines.AddRange(body.Skip(start).Take(12));
        return lines;
    }

    /// <summary>
    /// Right-column summary for a shop counter: active sale prices and buy orders.
    /// </summary>
    List<PlayerInterface.HudLine> ShopTerms(ExchangeView view)
    {
        string heading = view.Manager ? Loc.Tr("Active listings") : Loc.Tr("Buy orders");
        var lines = new List<PlayerInterface.HudLine> { new("---" + heading + "---", "", PlayerInterface.GreyColour) };
        var body = new List<PlayerInterface.HudLine>();

        if (view.Manager)
        {
            for (int i = 0; i < view.Rows.Count; i++)
            {
                var row = view.Rows[i];
                if (row.Kind == ExchangeRowKind.ShopRemovePrice)
                    body.Add(Button(row.Label + " · " + row.Detail, row.Button, view.Revision + ":" + i));
            }

            for (int i = 0; i < view.Rows.Count; i++)
            {
                var row = view.Rows[i];
                if (row.Kind == ExchangeRowKind.ShopRemoveOrder)
                    body.Add(Button(row.Label + " · " + row.Detail, row.Button, view.Revision + ":" + i));
            }

            if (body.Count == 0) body.Add(new(Loc.Tr("No active listings."), "", PlayerInterface.GreyColour));
        }
        else
        {
            foreach (var term in view.Terms) body.Add(new(term.Label, term.Detail));
            if (body.Count == 0) body.Add(new(Loc.Tr("No buy orders."), "", PlayerInterface.GreyColour));
        }

        int start = Page(lines, ref _terms, body.Count, "terms");
        lines.AddRange(body.Skip(start).Take(12));
        return lines;
    }

    #endregion

    #region Helpers and presses

    /// <summary>
    /// Appends decimal increment buttons and a Clear button for the faithful UI.
    /// </summary>
    void AddSteps(List<PlayerInterface.HudLine> lines, string key)
    {
        lines.Add(Button("", Loc.Tr("Clear"), key + ":0"));
        foreach (int step in new[] { 10, 100, 1000, 10000 }) lines.Add(Button("", "+" + step, key + ":" + step));
    }

    /// <summary>
    /// Appends a heading and every row of <paramref name="kind"/> from <paramref name="view"/> if any exist.
    /// </summary>
    void AppendGroup(List<PlayerInterface.HudLine> list, ExchangeView view, ExchangeRowKind kind, string heading)
    {
        bool added = false;
        for (int i = 0; i < view.Rows.Count; i++)
        {
            var row = view.Rows[i];
            if (row.Kind != kind) continue;

            if (!added)
            {
                list.Add(new("---" + heading + "---", "", PlayerInterface.GreyColour));
                added = true;
            }

            string label = row.Detail.Length > 0 ? row.Label + " · " + row.Detail : row.Label;
            list.Add(Button(label, row.Button, view.Revision + ":" + i) with { Item = row.Item });
        }
    }

    /// <summary>
    /// Finds the first row index matching <paramref name="kind"/>, or -1 if absent.
    /// </summary>
    static int FindRow(ExchangeView view, ExchangeRowKind kind)
    {
        for (int i = 0; i < view.Rows.Count; i++)
        {
            if (view.Rows[i].Kind == kind) return i;
        }

        return -1;
    }

    /// <summary>
    /// Cycle through bounded pages.
    /// </summary>
    int Page(List<PlayerInterface.HudLine> lines, ref int page, int count, string key)
    {
        int pages = Math.Max(1, (count + 9) / 10);
        page %= pages;
        if (pages > 1) lines.Add(Button((page + 1) + " / " + pages, "›", key + ":1"));

        return page * 10;
    }

    /// <summary>
    /// Standalone exchange window action binding.
    /// </summary>
    PlayerInterface.HudLine Button(string label, string caption, string key) =>
        new(label, caption, Action: _actionPrefix + key, ButtonWidth: 0.36f);

    /// <summary>
    /// Local edits or a revision-bound server command.
    /// </summary>
    internal void Press(string[] parts)
    {
        if (parts.Length == 3 && parts[0] == "zero" && int.TryParse(parts[1], out int zeroRev) && int.TryParse(parts[2], out int zeroRow))
        {
            player.Say(new ExchangeCommand(-1, "", zeroRev, zeroRow, 0, 0) { Tick = player.Session.CommandTick });
            return;
        }

        if (parts.Length != 2 || !int.TryParse(parts[1], out int n)) return;

        switch (parts[0])
        {
            case "page":
                _page++;
                break;
            case "terms":
                _terms++;
                break;
            case "price":
                if (n < 0) _useDefaultPrice = !_useDefaultPrice;
                else
                {
                    _useDefaultPrice = false;
                    _price = n == 0 ? 0 : Math.Min(1_000_000_000, _price + n);
                }
                break;
            case "count":
                if (n < 0) _permanentOrder = !_permanentOrder;
                else
                {
                    _permanentOrder = false;
                    _count = n == 0 ? 0 : Math.Min(1_000_000_000, _count + n);
                }
                break;
            case "qty":
                _tradeQty = _tradeQty switch { 1 => 5, 5 => 10, 10 => 0, _ => 1 };
                break;
            case "qual":
                if (n == 0) _qualityGrade = ShopQuality.Any;
                else if (n == 2) _exactQuality = !_exactQuality;
                else _qualityGrade = (sbyte)Math.Clamp(_qualityGrade + n, ShopQuality.Any, ShopQuality.MaxGrade);
                break;
            default:
                if (!int.TryParse(parts[0], out int revision)) return;

                var view = player.Session.CurrentSnapshot.Viewer.Exchange;
                int sendPrice = _price;
                int sendCount = _count;
                bool sendPermanent = false;
                if (view is { Shop: true } && n >= 0 && n < view.Rows.Count)
                {
                    var row = view.Rows[n];
                    if (row.Kind is ExchangeRowKind.ShopBuy or ExchangeRowKind.ShopSell)
                    {
                        sendCount = _tradeQty == 0 ? int.MaxValue : _tradeQty;
                    }
                    else if (row.Kind is ExchangeRowKind.ShopSellPrice or ExchangeRowKind.ShopBuyOrder)
                    {
                        if (_useDefaultPrice)
                        {
                            sendPrice = ResolveDefaultPrice(row);
                            if (sendPrice <= 0) return;
                        }

                        if (row.Kind == ExchangeRowKind.ShopBuyOrder && _permanentOrder)
                        {
                            sendCount = 1;
                            sendPermanent = true;
                        }
                    }
                }

                player.Say(new ExchangeCommand(-1, "", revision, n, sendPrice, sendCount)
                {
                    Tick = player.Session.CommandTick,
                    QualityGrade = _qualityGrade,
                    ExactQuality = _exactQuality,
                    Permanent = sendPermanent,
                });
                break;
        }
    }

    /// <summary>
    /// Computes the default game value for <paramref name="row"/> using its exact item price when matching or the database fallback for the staged
    /// quality grade.
    /// </summary>
    int ResolveDefaultPrice(ExchangeRow row)
    {
        if (row.DefaultPrice > 0 && (_qualityGrade < 0 || _qualityGrade == row.QualityGrade)) return row.DefaultPrice;
        if (player.GameDb?.Invoke() is not { } db || db.Find(row.Record) is not { } rec) return row.DefaultPrice;

        sbyte grade = _qualityGrade >= 0 ? _qualityGrade : row.QualityGrade;
        return ShopQuality.DefaultValue(db, rec, grade);
    }

    #endregion
}
