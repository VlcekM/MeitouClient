using System.Globalization;
using Meitou.Data.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Construction;

namespace Meitou.Game.Ui;

/// <summary>
/// Controls the claimable temporary inventory for admin-dismantled building ingredients (<see cref="DismantleStashView"/>): its screen id,
/// commands, Faithful top banner and Faithful floating window. In <see cref="UiMode.Meitou"/>, <c>HudBanners</c> draws the clickable banner and
/// <c>MeitouDismantleStashWindow</c> draws the window natively.
/// </summary>
sealed class DismantleStashWindow(PlayerInterface player)
{
    #region Constants and state

    /// <summary>
    /// Registered screen id for the standalone removed-buildings stash window.
    /// </summary>
    internal const string ScreenId = "dismantle-stash";

    /// <summary>
    /// Faithful screen widget names.
    /// </summary>
    const string TitleLabel = "lbTitle", CloseButton = "CloseButton", ListPanel = "DismantleStashPanel";

    /// <summary>
    /// Faithful HUD banner widget names.
    /// </summary>
    const string BannerRoot = "DismantleStashBanner",
        BannerTitle = "DismantleStashTitle",
        BannerDetail = "DismantleStashDetail",
        BannerButton = "DismantleStashOpenButton";

    /// <summary>
    /// Action prefix for buttons in the Faithful stash window.
    /// </summary>
    const string ActionPrefix = "dismantle-stash:";

    /// <summary>
    /// Expanded Faithful HUD banner layout, built lazily on first use.
    /// </summary>
    MyGuiLayout? _bannerLayout;

    /// <summary>
    /// The viewer's active stash view, or null when nothing is waiting.
    /// </summary>
    internal DismantleStashView? View => player.Session.CurrentSnapshot.Viewer.DismantleStash;

    /// <summary>
    /// Whether the standalone stash window is currently open.
    /// </summary>
    internal bool IsOpen => player.FaithfulScreens.IsOpen(ScreenId);

    /// <summary>
    /// Total item units currently waiting in <paramref name="view"/>.
    /// </summary>
    internal static int TotalUnits(DismantleStashView view)
    {
        long total = 0;
        for (int i = 0; i < view.Items.Count; i++) total += view.Items[i].Quantity;

        return total > int.MaxValue ? int.MaxValue : (int)total;
    }

    /// <summary>
    /// Formatted summary line for <paramref name="view"/> combining removed building count and unclaimed ingredient count.
    /// </summary>
    internal static string SummaryText(DismantleStashView view)
    {
        int total = TotalUnits(view);
        if (view.RemovedCount > 0 && total > 0)
        {
            return Loc.Plural("{1,num} building removed", "{1,num} buildings removed", view.RemovedCount, view.RemovedCount)
                + ", "
                + Loc.Plural("{1,num} item to claim", "{1,num} items to claim", total, total);
        }

        if (view.RemovedCount > 0)
            return Loc.Plural("{1,num} building removed", "{1,num} buildings removed", view.RemovedCount, view.RemovedCount);

        return Loc.Plural("{1,num} item to claim", "{1,num} items to claim", total, total);
    }

    #endregion

    #region Commands and window state

    /// <summary>
    /// Opens the stash window when anything is waiting.
    /// </summary>
    internal void OpenWindow()
    {
        if (View is null) return;

        player.FaithfulScreens.Open(ScreenId);
    }

    /// <summary>
    /// Toggles the stash window open or closed; when only a removed-buildings notice remains with no items, dismisses it instead.
    /// </summary>
    internal void ToggleWindow()
    {
        if (View is not { } view) return;
        if (view.Items.Count == 0 && !IsOpen)
        {
            Dismiss();
            return;
        }

        if (IsOpen) CloseWindow();
        else OpenWindow();
    }

    /// <summary>
    /// Closes the standalone stash window without discarding any unclaimed items.
    /// </summary>
    internal void CloseWindow() => player.FaithfulScreens.Close(ScreenId);

    /// <summary>
    /// Closes the window once the stash and notice are both gone.
    /// </summary>
    internal void Sync()
    {
        if (View is null && IsOpen) CloseWindow();
    }

    /// <summary>
    /// Claims up to <paramref name="quantity"/> units of <paramref name="record"/> into the first selected character's inventory (0: full stack).
    /// </summary>
    internal void Take(string record, int quantity = 0) =>
        player.Say(new DismantleStashCommand(DismantleStashAction.Take, record, quantity, SelectedTarget()) { Tick = player.Session.CommandTick });

    /// <summary>
    /// Claims as many stashed items as fit into the first selected character's inventory.
    /// </summary>
    internal void TakeAll() =>
        player.Say(new DismantleStashCommand(DismantleStashAction.TakeAll, Target: SelectedTarget()) { Tick = player.Session.CommandTick });

    /// <summary>
    /// Clears the removed-buildings notice count (keeping any remaining items claimable).
    /// </summary>
    internal void Dismiss() =>
        player.Say(new DismantleStashCommand(DismantleStashAction.Dismiss) { Tick = player.Session.CommandTick });

    /// <summary>
    /// The lead selected character to receive claimed items, or <see cref="CharacterId.None"/> when none is selected.
    /// </summary>
    CharacterId SelectedTarget()
    {
        var selected = player.SelectedIds();
        return selected.Count > 0 ? selected[0] : CharacterId.None;
    }

    #endregion

    #region Faithful window

    /// <summary>
    /// Faithful MyGUI layout for the stash window.
    /// </summary>
    internal static MyGuiLayout Layout() => Multiplayer.MultiplayerLayouts.DismantleStash();

    /// <summary>
    /// Binds the Faithful stash window's title and close button.
    /// </summary>
    internal void BindScreen(UiBindings b)
    {
        b.Text[TitleLabel] = Loc.Tr("Removed buildings");
        b.Text[CloseButton] = Loc.Tr("Close");
        b.Disabled.Remove(CloseButton);
        b.Actions[CloseButton] = ActionPrefix + "close";
    }

    /// <summary>
    /// Populates the Faithful stash window with the summary, bulk actions and item rows.
    /// </summary>
    internal void AddScreenContent(List<UiControl> controls)
    {
        if (controls.FirstOrDefault(c => c.Name == ListPanel) is not { } host || host.Bounds.Width <= 0 || host.Bounds.Height <= 0) return;

        float row = 26f * player.UiScale;
        var lines = new List<PlayerInterface.HudLine>();
        if (View is not { } view)
        {
            lines.Add(new(Loc.Tr("No items left to claim."), "", PlayerInterface.GreyColour));
            player.AddLines(controls, ListPanel, lines, row, player.StandardPixels, top: 0.02f * host.Bounds.Height);
            return;
        }

        lines.Add(new(SummaryText(view), ""));
        if (view.Items.Count > 0)
        {
            lines.Add(new("", Loc.Tr("Take all"), Action: ActionPrefix + "all"));
            foreach (var item in view.Items)
            {
                string name = ShownText.Record(item.Record, item.Name);
                string label = string.Create(CultureInfo.InvariantCulture, $"{name}  x{item.Quantity}");
                lines.Add(new(label, Loc.Tr("Take"), Action: ActionPrefix + "take:" + item.Record));
            }
        }
        else
        {
            lines.Add(new(Loc.Tr("No items left to claim."), "", PlayerInterface.GreyColour));
        }

        if (view.RemovedCount > 0) lines.Add(new("", Loc.Tr("Dismiss"), Action: ActionPrefix + "dismiss"));
        player.AddLines(controls, ListPanel, lines, row, player.StandardPixels, top: 0.02f * host.Bounds.Height);
    }

    /// <summary>
    /// Handles actions in the Faithful stash window.
    /// </summary>
    internal void ScreenAction(MyGuiEvent e)
    {
        if (e.Widget == CloseButton || e.Action == ActionPrefix + "close")
        {
            CloseWindow();
            return;
        }

        if (!e.Action.StartsWith(ActionPrefix, StringComparison.Ordinal)) return;

        string rest = e.Action[ActionPrefix.Length..];
        if (rest == "all") TakeAll();
        else if (rest == "dismiss") Dismiss();
        else if (rest.StartsWith("take:", StringComparison.Ordinal)) Take(rest[5..]);
    }

    #endregion

    #region Faithful HUD banner

    /// <summary>
    /// Adds the clickable Faithful HUD banner while removed buildings or unclaimed ingredients are waiting.
    /// </summary>
    internal void AddBanner(List<UiControl> controls, ref float nextY)
    {
        if (View is not { } view) return;

        _bannerLayout ??= MyGuiTemplates.Expand(Multiplayer.MultiplayerLayouts.DismantleStashBanner(), player.UiResources);
        var b = new UiBindings();
        if (_bannerLayout.Find(BannerRoot) is { } root) b.RelativePositions[root] = root.Position with { Y = nextY };

        bool empty = view.Items.Count == 0;
        b.Text[BannerTitle] = Loc.Tr("Removed buildings");
        b.Text[BannerDetail] = SummaryText(view);
        b.Text[BannerButton] = empty ? Loc.Tr("Dismiss") : IsOpen ? Loc.Tr("Hide") : Loc.Tr("Open");
        b.Properties[BannerTitle] = new Dictionary<string, string> { ["NeedMouse"] = "false" };
        b.Properties[BannerDetail] = new Dictionary<string, string> { ["NeedMouse"] = "false" };

        var arranged = MyGuiPresentation.Arrange(_bannerLayout, player.Width, player.Height, b, player.UiResources.Layers);
        controls.AddRange(arranged.Select(c => c with { Pickable = c.Name is BannerRoot or BannerButton }));
        if (_bannerLayout.Find(BannerRoot) is { } placed) nextY += placed.Position.Height + CarryOfferBanner.FaithfulBannerGap;
    }

    /// <summary>
    /// Handles clicks on the Faithful HUD banner or its button.
    /// </summary>
    internal bool TryClickBanner(UiControl c)
    {
        if (c.Name is not (BannerRoot or BannerButton) || View is null) return false;

        player.InterfaceSounds.Sound("General_Click");
        ToggleWindow();
        return true;
    }

    #endregion
}
