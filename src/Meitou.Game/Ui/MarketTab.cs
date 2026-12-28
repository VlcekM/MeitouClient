using System.Globalization;
using Meitou.Data.Ui;
using Meitou.Game.Building;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Ui;

/// <summary>
/// The overview's multiplayer Market tab in the faithful UI (and availability rules shared with <see cref="Hud.OverviewMarketTab"/>): shows every
/// visible player outpost's buy orders and items for sale across the world, with a toggleable map pin per outpost.
/// </summary>
sealed class MarketTab(PlayerInterface player)
{
    #region Tab

    /// <summary>
    /// The Market tab's index in the overview's tabs: immediately after <see cref="ClanTab.Index"/>.
    /// </summary>
    internal const int Index = ClanTab.Index + 1;

    /// <summary>
    /// The tab's widget name in the overview layout.
    /// </summary>
    const string TabName = "MarketTab";

    /// <summary>
    /// The left and right panels inside the faithful Market tab.
    /// </summary>
    const string BuyPanel = "MarketBuyPanel", SalePanel = "MarketSalePanel";

    /// <summary>
    /// Action prefix for faithful Market tab outpost pin buttons.
    /// </summary>
    const string ActionPrefix = "market:pin:";

    /// <summary>
    /// Action prefix for faithful Market tab house buy buttons.
    /// </summary>
    const string HouseBuyPrefix = "market:house-buy:";

    /// <summary>
    /// Action prefix for faithful Market tab house unlist buttons.
    /// </summary>
    const string HouseUnlistPrefix = "market:house-unlist:";

    /// <summary>
    /// Action prefix for faithful Market tab house camera-focus buttons.
    /// </summary>
    const string HouseShowPrefix = "market:house-show:";

    /// <summary>
    /// Whether the overview shows the Market tab: multiplayer with player shops enabled or open house listings.
    /// </summary>
    internal static bool Available(WorldSnapshot snapshot) =>
        ClanTab.Available(snapshot) && (!snapshot.Viewer.NoPlayerShops || snapshot.HouseListings.Count > 0);

    /// <summary>
    /// Selects the Faction tab when the Market tab is selected but no longer available.
    /// </summary>
    internal static void KeepSelection(PlayerInterface player)
    {
        if (player.FaithfulScreens.GetTab("overview", "TabsMain") != Index || Available(player.Session.CurrentSnapshot)) return;

        player.FaithfulScreens.SetTab("overview", "TabsMain", FactionWindow.FactionTab);
    }

    /// <summary>
    /// Binds the faithful Market tab into the overview layout and hides it while unavailable.
    /// </summary>
    internal void Bind(UiBindings b)
    {
        AddTab();
        KeepSelection(player);
        if (!Available(player.Session.CurrentSnapshot)) b.Hidden.Add(TabName);
    }

    /// <summary>
    /// Appends the Market tab to <c>TabsMain</c> when missing.
    /// </summary>
    void AddTab()
    {
        var layout = player.FaithfulScreens.Layout("overview");
        if (layout.Find(TabName) is not null || layout.Find("TabsMain") is null) return;

        var tab = MyGuiTemplates.Expand(new MyGuiLayout(layout.Version, [TabItem()]), player.UiResources).Roots[0];

        MyGuiWidget Put(MyGuiWidget w) => w.Name == "TabsMain"
            ? w with { Children = [.. w.Children, tab] }
            : w with { Children = [.. w.Children.Select(Put)] };

        player.FaithfulScreens.Replace("overview", layout with { Roots = [.. layout.Roots.Select(Put)] });
    }

    /// <summary>
    /// Builds the faithful tab widget with side-by-side Buy Orders and For Sale frames.
    /// </summary>
    static MyGuiWidget TabItem()
    {
        var properties = new Dictionary<string, string> { ["Caption"] = "MARKET" };
        var place = new UiRect(0, 0.0501433f, 1, 0.948424f);
        return Widget("TabItem", TabName, "", "Stretch", place, properties, [Frame(BuyPanel, 0), Frame(SalePanel, 0.51f)]);
    }

    /// <summary>
    /// Creates a half-width framed panel at <paramref name="x"/>.
    /// </summary>
    static MyGuiWidget Frame(string panel, float x)
    {
        var inner = Widget("Widget", panel, "PanelEmpty", "Stretch", new(0.02f, 0.0146789f, 0.95f, 0.965138f), new(), []);
        return Widget("Widget", "", "Kenshi_GenericTextBoxSkin", "Stretch", new(x, 0.0120846f, 0.49f, 0.983384f), new(), [inner]);
    }

    /// <summary>
    /// Helper creating a fractional MyGUI widget definition.
    /// </summary>
    static MyGuiWidget Widget(string type, string name, string skin, string align, UiRect position, Dictionary<string, string> properties,
        IReadOnlyList<MyGuiWidget> children) =>
        new(type, name, skin, "", align, position, true, properties, new Dictionary<string, string>(), children);

    #endregion

    #region Content & Actions

    /// <summary>
    /// Populates the faithful Market tab panels when selected.
    /// </summary>
    internal void AddContent(List<UiControl> controls)
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (player.FaithfulScreens.GetTab("overview", "TabsMain") != Index || !Available(snapshot)) return;

        float row = 26 * player.UiScale;
        AddLines(controls, BuyPanel, BuildLines(snapshot, buyOrders: true), row);
        AddLines(controls, SalePanel, BuildLines(snapshot, buyOrders: false), row);
    }

    /// <summary>
    /// Handles a faithful UI click on a Market tab pin or house-market button.
    /// </summary>
    internal bool Action(MyGuiEvent e)
    {
        if (e.Action.StartsWith(ActionPrefix, StringComparison.Ordinal))
        {
            if (!int.TryParse(e.Action[ActionPrefix.Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx)) return false;

            var listings = player.Session.CurrentSnapshot.MarketListings;
            if ((uint)idx >= (uint)listings.Count) return false;

            player.WorldMap.ToggleMarketOutpostPin(listings[idx]);
            return true;
        }

        if (e.Action.StartsWith(HouseBuyPrefix, StringComparison.Ordinal))
        {
            if (!int.TryParse(e.Action[HouseBuyPrefix.Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx)) return false;

            var houses = player.Session.CurrentSnapshot.HouseListings;
            if ((uint)idx >= (uint)houses.Count) return false;

            PropertyGifts.ConfirmBuyListed(player, houses[idx]);
            return true;
        }

        if (e.Action.StartsWith(HouseUnlistPrefix, StringComparison.Ordinal))
        {
            if (!int.TryParse(e.Action[HouseUnlistPrefix.Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx)) return false;

            var houses = player.Session.CurrentSnapshot.HouseListings;
            if ((uint)idx >= (uint)houses.Count) return false;

            PropertyGifts.UnlistHouse(player, houses[idx].Building);
            return true;
        }

        if (e.Action.StartsWith(HouseShowPrefix, StringComparison.Ordinal))
        {
            if (!int.TryParse(e.Action[HouseShowPrefix.Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx)) return false;

            var houses = player.Session.CurrentSnapshot.HouseListings;
            if ((uint)idx >= (uint)houses.Count) return false;

            PropertyGifts.FocusListedHouse(player, houses[idx]);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Builds the faithful lines for either buy orders or items for sale across all visible outposts.
    /// </summary>
    List<PlayerInterface.HudLine> BuildLines(WorldSnapshot snapshot, bool buyOrders)
    {
        string heading = buyOrders ? Loc.Tr("Buy orders") : Loc.Tr("For sale");
        var lines = new List<PlayerInterface.HudLine> { new("---" + heading + "---", "", PlayerInterface.GreyColour) };
        var listings = snapshot.MarketListings;
        bool any = false;

        for (int i = 0; i < listings.Count; i++)
        {
            var outpost = listings[i];
            var matching = outpost.Orders.Where(o => o.IsBuyOrder == buyOrders).ToList();
            if (matching.Count == 0) continue;

            any = true;
            bool pinned = player.WorldMap.IsMarketOutpostPinned(outpost);
            string visTag = outpost.Visibility switch
            {
                OutpostTradeVisibility.AlliesOnly => " [" + Loc.Tr("Allies") + "]",
                OutpostTradeVisibility.Coalition => " [" + Loc.Tr("Coalition") + "]",
                OutpostTradeVisibility.Private => " [" + Loc.Tr("Private") + "]",
                _ => "",
            };
            string title = outpost.OutpostName + " (" + outpost.OwnerName + ")" + visTag;
            lines.Add(new(title, pinned ? Loc.Tr("Pinned") : Loc.Tr("Pin on map"),
                Action: ActionPrefix + i.ToString(CultureInfo.InvariantCulture), ButtonWidth: 0.3f) { Switched = pinned });

            foreach (var order in matching)
            {
                string detail = buyOrders
                    ? order.Permanent
                        ? "c." + order.Price.ToString(CultureInfo.InvariantCulture) + " · "
                            + (order.Count < int.MaxValue
                                ? Loc.Tr("Permanent") + " (x" + order.Count.ToString(CultureInfo.InvariantCulture) + ")"
                                : Loc.Tr("Permanent"))
                        : "c." + order.Price.ToString(CultureInfo.InvariantCulture) + " x " + order.Count.ToString(CultureInfo.InvariantCulture)
                    : "c." + order.Price.ToString(CultureInfo.InvariantCulture) + " (x" + order.Count.ToString(CultureInfo.InvariantCulture) + ")";
                if (order.QualityTag.Length > 0) detail += " · " + order.QualityTag;
                if (order.ShopName.Length > 0 && !string.Equals(order.ShopName, outpost.OutpostName, StringComparison.OrdinalIgnoreCase))
                    detail += " · " + order.ShopName;

                lines.Add(new("  " + order.ItemName, detail));
            }
        }

        if (!any) lines.Add(new(buyOrders ? Loc.Tr("No buy orders.") : Loc.Tr("Nothing for sale."), "", PlayerInterface.GreyColour));

        if (!buyOrders && snapshot.HouseListings.Count > 0) AddHouseLines(snapshot, lines);

        return lines;
    }

    /// <summary>
    /// Appends open town house listings to the faithful For Sale panel.
    /// </summary>
    void AddHouseLines(WorldSnapshot snapshot, List<PlayerInterface.HudLine> lines)
    {
        lines.Add(new("---" + Loc.Tr("Houses") + "---", "", PlayerInterface.GreyColour));
        int viewerFaction = snapshot.Viewer.Faction;

        for (int i = 0; i < snapshot.HouseListings.Count; i++)
        {
            var house = snapshot.HouseListings[i];
            string where = house.TownName.Length > 0 ? house.Name + " - " + house.TownName : house.Name;
            string title = where + " (" + house.SellerName + ")";
            if (house.SellerFaction == viewerFaction)
            {
                lines.Add(new(title, Loc.Tr("Unlist"), PlayerInterface.MainColour, PlayerInterface.BadBrightColour, PropertyGifts.UnlistTip(house),
                    HouseUnlistPrefix + i.ToString(CultureInfo.InvariantCulture), ButtonWidth: 0.3f));
            }
            else
            {
                string tip = PropertyGifts.TakeTip(house) + "\n\n" + PropertyGifts.PreviewText(house.Preview);
                string take = house.Rent ? Loc.Tr("Rent c.{1,num} a day", house.Price) : Loc.Tr("Buy c.{1,num}", house.Price);
                lines.Add(new(title, take, PlayerInterface.MainColour, PlayerInterface.GoodColour, tip,
                    HouseBuyPrefix + i.ToString(CultureInfo.InvariantCulture), ButtonWidth: 0.35f));
            }

            if (player.Session.Camera.InRange(house.Position))
            {
                lines.Add(new("  ", Loc.Tr("Show"), PlayerInterface.GreyColour, PlayerInterface.MainColour,
                    Loc.Tr("Fly the camera to {1} and select it.", house.Name),
                    HouseShowPrefix + i.ToString(CultureInfo.InvariantCulture), ButtonWidth: 0.3f));
            }
        }
    }

    /// <summary>
    /// Adds <paramref name="lines"/> onto panel <paramref name="panel"/>.
    /// </summary>
    void AddLines(List<UiControl> controls, string panel, List<PlayerInterface.HudLine> lines, float row)
    {
        if (controls.FirstOrDefault(c => c.Name == panel) is not { } host || host.Bounds.Width <= 0 || host.Bounds.Height <= 0) return;

        player.AddLines(controls, panel, lines, row, player.StandardPixels, top: 0.03f * host.Bounds.Height);
    }

    #endregion
}
