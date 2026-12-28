using Meitou.Simulation;
using Meitou.Simulation.Progression;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Both HUD styles share the same selectable rows, quotes and confirmations.
/// </summary>
sealed class ProjectMenu(PlayerInterface player, ProgressionView view)
{
    /// <summary>
    /// Choice and callback for each visible row.
    /// </summary>
    readonly List<(string Caption, Action Give)> _rows = [];

    /// <summary>
    /// Open only modules the running server has published.
    /// </summary>
    internal void Open(string command)
    {
        if (command == "/hub" && view.Hub) Hub(0);
        else if (command == "/titles" && view.Titles) Badges();
        else player.Chat.Log.Notice(Loc.Tr("Disabled"));
    }

    /// <summary>
    /// Place the menu away from chat. Keep a private row copy for nested choices.
    /// </summary>
    void Show(string title)
    {
        var at = new System.Numerics.Vector2(Math.Max(0, player.Width / 2 - 206), player.Height / 4);
        player.ContextMenuWindow.OpenMenu = new(title, at, [.. _rows]) { MinimumWidth = 390 };
        _rows.Clear();
    }

    /// <summary>
    /// Days advance on the server clock. Show the absolute expiry even if the client clock differs.
    /// </summary>
    static string Deadline(long seconds) =>
        DateTimeOffset.FromUnixTimeSeconds(seconds).ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>
    /// Browse all server-defined materials, eight per page.
    /// </summary>
    void Hub(int start)
    {
        string title = "/hub  ·  " + Loc.Tr("Tier") + " " + view.Tier + "/5";
        int target = Math.Min(5, view.Tier + 1);
        player.Chat.Log.Guide(Loc.Tr("Tier {1} · {2} guards · {3} homes · {4} merchants",
            target, ProgressionView.Guards(target), ProgressionView.Homes(target), Math.Max(0, target - 2)));
        if (view.Tier == 5 || view.Due > 0)
        {
            player.Chat.Log.Notice(view.Due > 0 ? title + " → " + Deadline(view.Due) : title);
            return;
        }

        foreach (var cost in view.Costs.Skip(start).Take(8))
        {
            string name = cost.Id == "cats" ? Loc.Tr("Cats") : Meitou.Localisation.ShownText.Record(cost.Id, cost.Name);
            string label = name + "   " + cost.Paid + " / " + cost.Target;
            _rows.Add((label, () => Amount(cost, name)));
        }

        if (start > 0) _rows.Add((Loc.Tr("Previous"), () => Hub(start - 8)));
        if (start + 8 < view.Costs.Count) _rows.Add((Loc.Tr("Next"), () => Hub(start + 8)));

        player.Chat.Log.Guide(Loc.Tr("Select a carrier in The Hub. Only leaders can spend clan funds."));
        Show(title + "  ·  " + Loc.Tr("{1} clans", view.Contributors));
    }

    /// <summary>
    /// Partial deliveries and an explicit upper limit on the payment.
    /// </summary>
    void Amount(ProjectCost cost, string name)
    {
        int left = cost.Target - cost.Paid;
        if (left <= 0) return;

        int[] steps = cost.Id == "cats" ? [1000, 10000, 100000] : [1, 10, 100];
        foreach (int quantity in steps.Where(n => n < left).Append(left))
        {
            string body = Loc.Tr("Donate up to {1} × {2}?", quantity, name);
            _rows.Add((body, () => Confirm(body, ProjectAction.Give, quantity, cost.Id)));
        }

        Show(name);
    }

    /// <summary>
    /// The picker and hover text use the same localized names.
    /// </summary>
    internal static string Name(int badge) => badge switch
    {
        1 => Loc.Tr("Inquisitor"),
        2 => Loc.Tr("Noble"),
        3 => Loc.Tr("Unbroken"),
        ChatBadge.Veteran => Loc.Tr("Veteran"),
        ChatBadge.Distinguished => Loc.Tr("Distinguished Veteran"),
        _ => "",
    };

    /// <summary>
    /// Status, requirements and one-day rates.
    /// </summary>
    void Badges()
    {
        foreach (int badge in new[] { ChatBadge.Inquisitor, ChatBadge.Noble, ChatBadge.Unbroken })
        {
            bool granted = ChatBadge.HasAward(view.Awards, badge);
            string label = ChatInk.Insignia(badge) + Name(badge);
            if (view.Badge == badge) label += " ✓";
            if (!granted)
            {
                if (view.Terms.End(badge) > 0) label += "  ·  " + Deadline(view.Terms.End(badge));
                else label += "  ·  " + ProgressionView.Rent(badge) + " " + Loc.Tr("Cats") + " / 24 h";
            }

            _rows.Add((label, granted ? () => Send(ProjectAction.Wear, badge) : () => Select(badge)));
        }

        foreach (int badge in new[] { ChatBadge.Veteran, ChatBadge.Distinguished })
        {
            if (!ChatBadge.HasAward(view.Awards, badge)) continue;

            string label = ChatInk.Insignia(badge) + Name(badge) + (view.Badge == badge ? " ✓" : "");
            var color = ChatRows.Ink(ChatInk.BadgeInk((byte)badge));
            _rows.Add(Ui.ContextMenuWindow.Inked((label, () => Send(ProjectAction.Wear, badge)), color));
        }

        bool faction = view.Leased != 0 && !ChatBadge.IsAward(view.Leased);
        bool rental = faction && !ChatBadge.HasAward(view.Awards, view.Leased);
        if (faction) _rows.Add((Loc.Tr("Name color"), Colors));
        if (view.Leased != 0) _rows.Add((Loc.Tr("Hide badge"), () => Send(ProjectAction.Wear, 0)));
        if (rental)
        {
            string renew = Loc.Tr("Daily renewal") + "  ·  " + (view.Renew ? Loc.Tr("On") : Loc.Tr("Off"));
            _rows.Add((renew, () => Renew()));
        }

        Show("/titles");
    }

    /// <summary>
    /// Preview each color using the player's actual insignia.
    /// </summary>
    void Colors()
    {
        foreach (int ink in Enumerable.Range(0, 6))
        {
            string label = ChatInk.Insignia(view.Leased) + Name(view.Leased) + (view.Ink == ink ? " ✓" : "");
            var color = ChatRows.Ink(ChatInk.BadgeInk(ChatBadge.Style(view.Leased, ink)));
            _rows.Add(Ui.ContextMenuWindow.Inked((label, () => Send(ProjectAction.Ink, ink)), color));
        }

        Show(Loc.Tr("Name color"));
    }

    /// <summary>
    /// Access existing proofs or display a precise payment quote before charging.
    /// </summary>
    void Select(int badge)
    {
        if (view.Terms.End(badge) > 0)
        {
            Send(ProjectAction.Wear, badge);
            return;
        }

        if (badge == 2 && view.Donations < 10)
        {
            Donate();
            return;
        }

        if (badge == 3 && !view.Defended)
        {
            player.Chat.Log.Notice(Loc.Tr("Survive a victorious defense of your outpost."));
            return;
        }

        string extra = "";
        if (badge == 1)
        {
            extra = Loc.Tr("Holy Nation +50. No Skeletons or fitted prosthetics in the clan.");
            if (!view.Pure)
            {
                player.Chat.Log.Notice(extra);
                return;
            }

            if (!view.Cpu) extra += "  +  " + Meitou.Localisation.ShownText.Record("43394-changes_otto.mod", "CPU Unit");
        }

        int cost = ProgressionView.Rent(badge) + (badge == 2 && !view.Noble ? ProgressionView.Charter : 0);
        Confirm(Name(badge) + "  ·  " + cost + " " + Loc.Tr("Cats") + " / 24 h  " + extra, ProjectAction.Wear, badge);
    }

    /// <summary>
    /// Confirm irreversible donations by name.
    /// </summary>
    void Donate()
    {
        if (player.Selected().FirstOrDefault() is not { } recruit) return;

        string warning = Loc.Tr("Give {1} to the Slave Traders for free? Bring another recruit and stand near a slave trader.", recruit.Name);
        Confirm(warning + "  (" + view.Donations + "/10)", ProjectAction.Donate, 0);
    }

    /// <summary>
    /// Explicit opt-in. Opt-out takes effect without a second prompt.
    /// </summary>
    void Renew()
    {
        if (view.Renew) Send(ProjectAction.Renew, 0);
        else Confirm(Loc.Tr("Daily renewal") + "  ·  " + ProgressionView.Rent(view.Leased) + " " + Loc.Tr("Cats") + " / 24 h", ProjectAction.Renew, 1);
    }

    /// <summary>
    /// Freeze the selected character before the modal opens.
    /// </summary>
    void Confirm(string body, ProjectAction action, int value, string item = "")
    {
        var actor = player.Selected().FirstOrDefault()?.Id ?? CharacterId.None;
        player.Confirm(action == ProjectAction.Give ? "/hub" : "/titles", body, () => Send(action, value, item, actor));
    }

    /// <summary>
    /// All mutations go through the ordinary seat command gate.
    /// </summary>
    void Send(ProjectAction action, int value, string item = "", CharacterId actor = default)
    {
        int selection = action == ProjectAction.Give ? view.Tier : view.Leased;
        long quote = action == ProjectAction.Wear && value > 0 ? view.Terms.End(value) : view.Until;
        player.Say(new ProjectOrder(action, value, selection, item, actor, quote) { Tick = player.Session.CommandTick });
    }
}
