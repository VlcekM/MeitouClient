using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Title;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Progression;
using Meitou.Simulation.Publishing;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The Clans restoration board. Both HUDs show the same live server bill and use the same confirmation flow.
/// </summary>
sealed class HubWindow(PlayerInterface player)
{
    #region Town shortcut

    /// <summary>
    /// HUD button and modal identifiers.
    /// </summary>
    internal const string Banner = "HubContributions", Screen = "hub";

    /// <summary>
    /// Hit area from the last HUD layout.
    /// </summary>
    internal UiRect Bounds { get; set; }

    /// <summary>
    /// The published level towns for which the location was resolved.
    /// </summary>
    IReadOnlyList<SiteView>? _sites;

    /// <summary>
    /// Current Hub position and radius in the server's load order.
    /// </summary>
    (Vector3 Centre, float Radius) _hub;

    /// <summary>
    /// Only show the shortcut when both the view and a living character are in town. Chat can still inspect the board from elsewhere.
    /// </summary>
    internal bool ShowBanner { get; private set; }

    /// <summary>
    /// A new town snapshot can change the radius while the player stands still.
    /// </summary>
    internal void Poll()
    {
        ShowBanner = false;
        if (player.Viewer.Projects is not { Hub: true })
        {
            if (player.FaithfulScreens.IsOpen(Screen)) Close();
            _sites = null;
            return;
        }

        var snapshot = player.Session.CurrentSnapshot;
        if (!ReferenceEquals(snapshot.Sites, _sites) && player.GameDb?.Invoke() is { } db)
        {
            _sites = snapshot.Sites;
            var hub = _sites.FirstOrDefault(s => s.Id == HubWorks.Hub);
            _hub = hub.Id is null ? default : (hub.Position, hub.Resolve(db)?.Radius ?? 0);
        }

        if (player.TitleOpen || player.ModalOpen || player.CharacterEditor.EditorOpen || player.HideHudForSettings) return;
        if (!Inside(player.Session.Camera.Current.Target)) return;

        foreach (var character in snapshot.Characters)
        {
            if (!Carrier(character)) continue;

            ShowBanner = true;
            break;
        }
    }

    /// <summary>
    /// Use the same horizontal boundary as the server.
    /// </summary>
    bool Inside(Vector3 position) => _hub.Radius > 0 && HubWorks.InRange(position, _hub.Centre, _hub.Radius);

    /// <summary>
    /// The server checks control, freedom and inventory again before taking anything.
    /// </summary>
    bool Carrier(CharacterSnapshot character) => character.IsPlayer && character.Body is not { Dead: true }
        && player.MaySelect(character) && Inside(character.Position);

    /// <summary>
    /// Keep the parchment shortcut just above the lower right command panel.
    /// </summary>
    internal void BindBanner(UiBindings b)
    {
        float s = player.UiScale;
        float width = Math.Min(305 * s, player.Width * 0.4f);
        float height = 43 * s;
        Bounds = new(player.Width - width - 18 * s, player.Height * 0.665f - height, width, height);
        b.Positions[Banner] = Bounds;
        b.Text[Banner] = Loc.Tr("Hub contributions") + "   " + player.Viewer.Projects!.Tier + "/5";
        b.Actions[Banner] = Banner;
    }

    #endregion

    #region Restoration board

    /// <summary>
    /// Four resources per page, each with three quick amounts and the remaining balance.
    /// </summary>
    internal const int PageSize = 4, Choices = 4;

    /// <summary>
    /// First displayed resource on a custom bill.
    /// </summary>
    int _start;

    /// <summary>
    /// Freeze each visible choice so a concurrent donation cannot change what a click means.
    /// </summary>
    readonly Dictionary<string, ProjectOrder> _offers = [];

    /// <summary>
    /// Stable widget names for the layout and both painters.
    /// </summary>
    internal static string Button(int row, int choice) => "Give" + row + "_" + choice;

    /// <summary>
    /// Enter on the first page from the banner or /hub.
    /// </summary>
    internal void Open()
    {
        if (player.Viewer.Projects is not { Hub: true }) return;

        _start = 0;
        player.FaithfulScreens.Open(Screen);
        player.UpdateMenuPause();
    }

    /// <summary>
    /// Release the modal and discard any outstanding offers.
    /// </summary>
    void Close()
    {
        _offers.Clear();
        player.FaithfulScreens.Close(Screen);
        player.UpdateMenuPause();
    }

    /// <summary>
    /// A confirmed transfer preserves the quoted tier, carrier, resource and maximum quantity.
    /// </summary>
    internal void Action(MyGuiEvent e)
    {
        if (e.Widget == "CloseButton") Close();
        else if (e.Widget == "PreviousPage") _start = Math.Max(0, _start - PageSize);
        else if (e.Widget == "NextPage") _start += PageSize;
        else if (_offers.TryGetValue(e.Widget, out var order) && player.Viewer.Projects is { Hub: true, Due: 0 } view && view.Tier == order.Selection)
        {
            var cost = view.Costs.FirstOrDefault(c => c.Id == order.Item);
            if (cost is null || cost.Paid >= cost.Target) return;

            string body = Loc.Tr("Donate up to {1} × {2}?", order.Value, Resource(cost));
            player.Confirm(Loc.Tr("Hub contributions"), body, () => player.Say(order with { Tick = player.Session.CommandTick }));
        }
    }

    /// <summary>
    /// Show progress until the bill is complete, then the local completion time or the fully restored town.
    /// </summary>
    internal void Bind(UiBindings b)
    {
        _offers.Clear();
        b.Text["CloseButton"] = Loc.Tr("Close");
        FrontendScreens.Enable(b, "CloseButton");
        if (player.Viewer.Projects is not { Hub: true } view) return;

        bool funding = view.Tier < 5 && view.Due == 0;
        BindSummary(b, view, funding);
        var actor = funding ? player.Selected().FirstOrDefault(Carrier) : null;
        if (actor is not null) b.Text["HubCarrier"] = actor.Name.Replace("#", "##") + "   ·   c." + Number(player.Viewer.Money);

        if (!funding || _start >= view.Costs.Count) _start = 0;
        PageButton(b, "PreviousPage", Loc.Tr("Previous"), _start > 0);
        PageButton(b, "NextPage", Loc.Tr("Next"), funding && _start + PageSize < view.Costs.Count);
        for (int row = 0; row < PageSize; row++)
        {
            var cost = funding && _start + row < view.Costs.Count ? view.Costs[_start + row] : null;
            BindRow(b, row, cost, actor, view.Tier);
        }
    }

    /// <summary>
    /// Benefits for the target tier, or the completed milestones once the final bill is closed.
    /// </summary>
    static void BindSummary(UiBindings b, ProgressionView view, bool funding)
    {
        int target = Math.Min(5, view.Tier + 1);
        string contributors = Loc.Tr("Contributing clans {1}", view.Contributors);
        b.Text["lbTitle"] = Loc.Tr("Hub contributions") + "   ·   " + view.Tier + "/5   ·   " + contributors;
        b.Text["HubTarget"] = Benefits(target);
        b.Text["HubBonus"] = Loc.Tr("+{1} Cats per vendor", Number(ProgressionView.VendorBonus(target)));

        if (funding)
        {
            b.Text["HubHint"] = Loc.Tr("Select a carrier in The Hub. Only leaders can spend clan funds.");
            b.Text["HubQuantities"] = Loc.Tr("Choose a donation amount");
            return;
        }

        b.Text["HubCarrier"] = view.Due > 0 ? Loc.Tr("Construction ends {1}", ProjectMenu.Deadline(view.Due)) : Loc.Tr("Completed");
        for (int row = 0; row < PageSize; row++)
        {
            int tier = row + 1;
            if (tier <= view.Tier) b.Text["Milestone" + row] = Benefits(tier) + "   ·   " + Loc.Tr("Completed");
        }
    }

    /// <summary>
    /// Planned cumulative numbers match the population and construction rules.
    /// </summary>
    static string Benefits(int tier) => Loc.Tr("Tier {1} · Guards {2} · Homes {3} · Merchants {4}",
        tier, ProgressionView.Guards(tier), ProgressionView.Homes(tier), HubDistrict.Merchants(tier));

    /// <summary>
    /// Localized record names for both the bill and confirmation.
    /// </summary>
    static string Resource(ProjectCost cost) => cost.Id == "cats" ? Loc.Tr("Cats") : Localisation.ShownText.Record(cost.Id, cost.Name);

    /// <summary>
    /// Group large balances using the player's number format.
    /// </summary>
    static string Number(long amount) => amount.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>
    /// Hide navigation that would take the player off the bill.
    /// </summary>
    static void PageButton(UiBindings b, string name, string text, bool offered)
    {
        if (!offered) b.Hidden.Add(name);
        else FrontendScreens.Enable(b, name);
        b.Text[name] = text;
    }

    /// <summary>
    /// Each row offers only distinct amounts. The server accepts partial material deliveries from the carrier's bags.
    /// </summary>
    void BindRow(UiBindings b, int row, ProjectCost? cost, CharacterSnapshot? actor, int tier)
    {
        if (cost is not null)
        {
            b.Text["Resource" + row] = Resource(cost);
            b.Text["Balance" + row] = Number(cost.Paid) + " / " + Number(cost.Target);
            b.Progress["Paid" + row] = (float)cost.Paid / cost.Target;
        }
        else
        {
            b.Hidden.Add("Track" + row);
            b.Hidden.Add("Paid" + row);
        }

        bool cats = cost?.Id == "cats";
        int left = cost is null ? 0 : Math.Max(0, cost.Target - cost.Paid);
        bool enabled = actor is not null && (!cats || ClanSection.LeadsFaction(player.Session.CurrentSnapshot));
        if (cats && enabled) left = (int)Math.Clamp(player.Viewer.Money, 0, left);

        int step = cats ? 1000 : 1;
        for (int i = 0; i < Choices; i++, step *= 10)
        {
            string key = Button(row, i);
            int amount = i == Choices - 1 ? left : step;
            if (cost is null || left == 0 || (i < Choices - 1 && amount >= left))
            {
                b.Hidden.Add(key);
                continue;
            }

            b.Text[key] = Number(amount);
            if (!enabled)
            {
                b.Disabled.Add(key);
                continue;
            }

            FrontendScreens.Enable(b, key);
            _offers[key] = new(ProjectAction.Give, amount, tier, cost.Id, actor!.Id, 0) { Tick = player.Session.CommandTick };
        }
    }

    #endregion
}
