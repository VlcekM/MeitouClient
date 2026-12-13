using Meitou.Simulation.Trading;

namespace Meitou.Game.Ui;

/// <summary>
/// Two-column trading panel in the overview. The left pages through assets, the right holds terms and unit controls.
/// </summary>
sealed class ExchangePanel(PlayerInterface player)
{
    /// <summary>
    /// Unit price or cats offered.
    /// </summary>
    int _price;

    /// <summary>
    /// Maximum units to buy.
    /// </summary>
    int _count = 1;

    /// <summary>
    /// Asset page.
    /// </summary>
    int _page;

    /// <summary>
    /// Terms page.
    /// </summary>
    int _terms;

    /// <summary>
    /// Opens the overview directly on trade.
    /// </summary>
    internal void Open(int other, string site)
    {
        _price = 0;
        _page = 0;
        _terms = 0;
        _count = 1;
        player.Say(new ExchangeCommand(other, site, 0, 0, 0, 0) { Tick = player.Session.CommandTick });
        player.FaithfulScreens.Open("overview");
        player.FaithfulScreens.SetTab("overview", "TabsMain", ClanTab.Index);
    }

    /// <summary>
    /// Offer, accept, cancel and asset controls.
    /// </summary>
    internal List<PlayerInterface.HudLine> Rows(ExchangeView view)
    {
        var lines = new List<PlayerInterface.HudLine> { new(view.Shop ? view.Title : Loc.Tr("Trade") + " · " + view.Title, "") };
        if (view.Shop) lines.Add(Button("", Loc.Tr("Close"), view.Revision + ":-1"));

        int start = Page(lines, ref _page, view.Rows.Count, "page");
        for (int i = start; i < Math.Min(start + 10, view.Rows.Count); i++)
        {
            var row = view.Rows[i];
            lines.Add(Button(row.Label, row.Button, view.Revision + ":" + i));
        }

        return lines;
    }

    /// <summary>
    /// Review all outgoing and incoming terms or edit order limits.
    /// </summary>
    internal List<PlayerInterface.HudLine> Terms(ExchangeView view)
    {
        var lines = new List<PlayerInterface.HudLine> { new(Loc.Tr("Offer"), "") };
        if (!view.Shop || view.Manager) Number(lines, "c.", _price, "price");
        if (view.Manager) Number(lines, Loc.Tr("Buy order") + " × ", _count, "count");

        int start = Page(lines, ref _terms, view.Terms.Count, "terms");
        foreach (string term in view.Terms.Skip(start).Take(10)) lines.Add(new(term, ""));

        return lines;
    }

    /// <summary>
    /// Decimal controls with reset.
    /// </summary>
    void Number(List<PlayerInterface.HudLine> lines, string label, int value, string key)
    {
        if (player.UiMode == Data.Ui.UiMode.Meitou)
        {
            lines.Add(new(label, value.ToString(System.Globalization.CultureInfo.InvariantCulture), Action: "trade-" + key));
            return;
        }

        lines.Add(Button(label + value, "0", key + ":0"));
        foreach (int step in new[] { 1, 10, 100, 1000, 10000, 100000 }) lines.Add(Button("", "+" + step, key + ":" + step));
    }

    /// <summary>
    /// Accept a decimal amount from the native editor.
    /// </summary>
    internal void Amount(string key, string text)
    {
        if (!int.TryParse(text, out int value) || value < 0) return;

        if (key == "trade-price") _price = value;
        else _count = value;
    }

    /// <summary>
    /// Cycle through bounded pages.
    /// </summary>
    static int Page(List<PlayerInterface.HudLine> lines, ref int page, int count, string key)
    {
        int pages = Math.Max(1, (count + 9) / 10);
        page %= pages;
        if (pages > 1) lines.Add(Button((page + 1) + " / " + pages, "›", key + ":1"));

        return page * 10;
    }

    /// <summary>
    /// Clan tab action binding.
    /// </summary>
    static PlayerInterface.HudLine Button(string label, string caption, string key) =>
        new(label, caption, Action: "clan:exchange:" + key, ButtonWidth: 0.36f);

    /// <summary>
    /// Local edits or a revision-bound server command.
    /// </summary>
    internal void Press(string[] parts)
    {
        if (parts.Length != 3 || !int.TryParse(parts[2], out int n)) return;

        switch (parts[1])
        {
            case "page":
                _page++;
                break;
            case "terms":
                _terms++;
                break;
            case "price":
                _price = n == 0 ? 0 : Math.Min(1_000_000_000, _price + n);
                break;
            case "count":
                _count = n == 0 ? 0 : Math.Min(1_000_000_000, _count + n);
                break;
            default:
                if (!int.TryParse(parts[1], out int revision)) return;

                player.Say(new ExchangeCommand(-1, "", revision, n, _price, _count) { Tick = player.Session.CommandTick });
                break;
        }
    }
}
