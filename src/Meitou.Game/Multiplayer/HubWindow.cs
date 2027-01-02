using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Title;
using Meitou.Game.Ui;
using Meitou.Game.Ui.Kit;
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
    /// The HUD button's action (<see cref="PlayerInterface.ExecuteUiAction"/>).
    /// </summary>
    internal const string OpenAction = "hub-open";

    /// <summary>
    /// The classic HUD button's layout, expanded once.
    /// </summary>
    MyGuiLayout? _bannerLayout;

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
    bool Inside(Vector3 position) => _hub.Radius > 0
        && HubWorks.InContributionRange(position, _hub.Centre, _hub.Radius, View?.Arena);

    /// <summary>
    /// The server checks control, freedom and inventory again before taking anything.
    /// </summary>
    bool Carrier(CharacterSnapshot character) => character.IsPlayer && character.Body is not { Dead: true }
        && player.MaySelect(character) && Inside(character.Position);

    /// <summary>
    /// Whether the restoration board is open.
    /// </summary>
    internal bool IsOpen => player.FaithfulScreens.IsOpen(Screen);

    /// <summary>
    /// Live Hub progression view when the server has the Hub project enabled.
    /// </summary>
    internal ProgressionView? View => player.Viewer.Projects is { Hub: true } view ? view : null;

    /// <summary>
    /// First selected living player character standing inside The Hub, or null.
    /// </summary>
    internal CharacterSnapshot? SelectedCarrier() => player.Selected().FirstOrDefault(Carrier);

    /// <summary>
    /// Whether the player can spend clan Cats on the restoration board.
    /// </summary>
    internal bool CanSpendCats() => ClanSection.LeadsFaction(player.Session.CurrentSnapshot);

    /// <summary>
    /// The classic HUD's single-line caption, with the town's tier.
    /// </summary>
    string BannerCaption() => Loc.Tr("Hub contributions") + "   " + player.Viewer.Projects!.Tier + "/5";

    /// <summary>
    /// The button's controls on the classic HUD (none while it does not show), above the town panel among the arranged <paramref name="controls"/> so it
    /// never overlaps it; the caller puts them under every window.
    /// </summary>
    internal IReadOnlyList<UiControl> BannerControls(IReadOnlyList<UiControl> controls)
    {
        if (!ShowBanner) return [];

        _bannerLayout ??= MyGuiTemplates.Expand(
            MyGuiReader.ParseLayout(
                $"""<MyGUI type="Layout"><Widget type="Button" skin="Kenshi_Button1" position_real="0.8 0.6 0.2 0.03" layer="Middle" name="{Banner}"/></MyGUI>"""),
            player.UiResources);
        var b = new UiBindings();
        b.Positions[Banner] = ResolveBannerBounds(controls, BannerScale(), 36f);
        b.Text[Banner] = BannerCaption();
        b.Actions[Banner] = "meitou:" + OpenAction;
        return MyGuiPresentation.Arrange(_bannerLayout, player.Width, player.Height, b, player.UiResources.Layers);
    }

    /// <summary>
    /// Place the Meitou notice above the outpost card or command dock, under every window.
    /// </summary>
    internal void DrawBanner(KitCanvas canvas)
    {
        if (!ShowBanner || View is not { } view) return;

        float prevScale = canvas.Scale;
        try
        {
            canvas.Scale = BannerScale();
            var bounds = ResolveBannerBounds([], canvas.Scale, MeitouHubWindow.BannerHeight);
            if (MeitouHubWindow.DrawBanner(canvas, player, view, bounds)) Open();
        }
        finally
        {
            canvas.Scale = prevScale;
        }
    }

    /// <summary>
    /// Computes the non-overlapping screen rectangle for the Hub shortcut above the active right-edge dock or town panel.
    /// </summary>
    UiRect ResolveBannerBounds(IReadOnlyList<UiControl> controls, float s, float logicalHeight)
    {
        float gap = 8f * s;
        float margin = 8f * s;
        float height = logicalHeight * s;
        float defaultW = MathF.Min(266f * s, player.Width * 0.4f);

        UiRect anchor = default;
        if (player.NativeMeitouHud && player.HudComposer is { } hud)
        {
            if (hud.OutpostBounds is { Width: > 0f, Height: > 0f } outpost) anchor = outpost;
            else if (hud.CommandBounds is { Width: > 0f, Height: > 0f } command) anchor = command;
        }
        else if (controls.FirstOrDefault(c => c.Name == "TownPanel") is { Bounds: { Width: > 0f, Height: > 0f } town })
        {
            anchor = town;
        }

        if (anchor.Width > 0f && anchor.Height > 0f)
        {
            float width = Math.Clamp(anchor.Width, MathF.Min(240f * s, player.Width * 0.4f), MathF.Min(305f * s, player.Width * 0.45f));
            float x = Math.Clamp(anchor.X + anchor.Width - width, margin, MathF.Max(margin, player.Width - width - margin));
            float y = anchor.Y - height - gap;
            if (y < margin)
            {
                float leftX = anchor.X - width - gap;
                if (leftX >= margin) return new(leftX, Math.Clamp(anchor.Y, margin, MathF.Max(margin, player.Height - height - margin)), width, height);
                y = margin;
            }

            return new(x, y, width, height);
        }

        return new(player.Width - defaultW - 16f * s, player.Height * 0.665f - height, defaultW, height);
    }

    /// <summary>
    /// Effective UI scale for the Hub shortcut, matching the Outpost dock in Meitou HUD mode.
    /// </summary>
    internal float BannerScale()
    {
        if (!player.NativeMeitouHud || player.HudComposer is not { } hud) return player.UiScale;

        float baseScale = Ui.Hud.HudComposer.ComputeBaseScale(player.Width, player.Height, player.InterfaceScale);
        return baseScale * hud.Layout.GetOrCreate(Ui.Hud.HudLayoutConfig.OutpostId).Scale;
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
    /// Whether the next open (or active native board) should focus the contributor leaderboard tab (set by the world map icon).
    /// </summary>
    internal bool OpenOnLeaderboard { get; set; }

    /// <summary>
    /// Enter on the first page from the banner, /hub, or the world map's Hub emblem.
    /// </summary>
    internal void Open(bool leaderboard = false)
    {
        if (player.Viewer.Projects is not { Hub: true }) return;

        _start = 0;
        OpenOnLeaderboard = leaderboard;
        player.FaithfulScreens.Open(Screen);
        player.UpdateMenuPause();
    }

    /// <summary>
    /// Release the modal and discard any outstanding offers.
    /// </summary>
    internal void Close()
    {
        _offers.Clear();
        player.FaithfulScreens.Close(Screen);
        player.UpdateMenuPause();
    }

    /// <summary>
    /// Prompts for confirmation and submits a single Hub contribution order.
    /// </summary>
    internal void ConfirmGive(ProjectCost cost, int amount, CharacterSnapshot actor, int tier)
    {
        if (amount <= 0 || cost.Paid >= cost.Target) return;

        var order = new ProjectOrder(ProjectAction.Give, amount, tier, cost.Id, actor.Id, 0) { Tick = player.Session.CommandTick };
        string body = Loc.Tr("Donate up to {1} × {2}?", amount, Resource(cost));
        player.Confirm(Loc.Tr("Hub contributions"), body, () => player.Say(order with { Tick = player.Session.CommandTick }));
    }

    /// <summary>
    /// A confirmed transfer preserves the quoted tier, carrier, resource and maximum quantity.
    /// </summary>
    internal void Action(MyGuiEvent e)
    {
        if (e.Widget == "CloseButton") Close();
        else if (e.Widget == "Arena") player.ArenaWindow.Open();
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
        PageButton(b, "Arena", Loc.Tr("Arena"), view.Arena != null);
        BindSummary(b, view, funding);
        var actor = funding ? player.Selected().FirstOrDefault(Carrier) : null;
        if (actor is not null) b.Text["HubCarrier"] = actor.Name.Replace("#", "##") + "   /   " + Cats(player.Viewer.Money);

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
        b.Text["lbTitle"] = Loc.Tr("Hub contributions") + "   " + view.Tier + "/5   " + contributors;   // no dots: the title's font has none
        b.Text["HubTarget"] = Benefits(target);
        b.Text["HubBonus"] = Loc.Tr("+{1} Cats per vendor", Number(ProgressionView.VendorBonus(target)));

        if (funding)
        {
            b.Text["HubHint"] = Loc.Tr("Select a carrier in The Hub. Only leaders can spend clan funds.");
            b.Text["HubQuantities"] = Loc.Tr("Choose a donation amount");
            return;
        }

        b.Text["HubCarrier"] = view.Due > 0 ? Loc.Tr("Construction ends {1}", TitlesWindow.Deadline(view.Due)) : Loc.Tr("Completed");
        for (int row = 0; row < PageSize; row++)
        {
            int tier = row + 1;
            if (tier <= view.Tier) b.Text["Milestone" + row] = Benefits(tier) + "   /   " + Loc.Tr("Completed");
        }
    }

    /// <summary>
    /// Planned cumulative numbers match the population and construction rules.
    /// </summary>
    internal static string Benefits(int tier)
    {
        string benefits = Loc.Tr("Tier {1} / Guards {2} / Homes {3} / Merchants {4}",
            tier, ProgressionView.Guards(tier), ProgressionView.Homes(tier), HubDistrict.Merchants(tier));

        return tier >= HubArena.First ? Loc.Tr("{1} / Arena pits {2}", benefits, HubArena.Count(tier)) : benefits;
    }

    /// <summary>
    /// Localized record names for both the bill, confirmation and leaderboard.
    /// </summary>
    internal static string Resource(ProjectCost cost) => ResourceName(cost.Id, cost.Name);

    /// <summary>
    /// Localized display name for a Hub resource ID (<c>"cats"</c> or FCS item record ID).
    /// </summary>
    internal static string ResourceName(string id, string fallback) =>
        id == "cats" ? Loc.Tr("Cats") : Localisation.ShownText.Record(id, fallback);

    /// <summary>
    /// Show the full unit in narrow fonts that omit punctuation.
    /// </summary>
    internal static string Cats(long amount) => Loc.Tr("{1} Cats", Number(amount));

    /// <summary>
    /// Group large balances using the player's number format.
    /// </summary>
    internal static string Number(long amount) => amount.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>
    /// Fills <paramref name="amounts"/> with the distinct quick donation quantities for <paramref name="cost"/> and returns how many were written.
    /// </summary>
    internal static int FillChoices(ProjectCost cost, long money, bool enabled, Span<int> amounts)
    {
        bool cats = cost.Id == "cats";
        int left = Math.Max(0, cost.Target - cost.Paid);
        if (cats && enabled) left = (int)Math.Clamp(money, 0, left);
        if (left == 0) return 0;

        int count = 0;
        int step = cats ? 1000 : 1;
        for (int i = 0; i < Choices && count < amounts.Length; i++, step *= 10)
        {
            int amount = i == Choices - 1 ? left : step;
            if (i < Choices - 1 && amount >= left) continue;

            amounts[count++] = amount;
        }

        return count;
    }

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
