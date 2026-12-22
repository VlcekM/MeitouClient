using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Ui;

/// <summary>
/// The multiplayer town shops notice (docs/simulation.md "Player shops in town", <b>Engine</b>): while the viewer's characters are in a town with
/// player shops (<see cref="WorldSnapshot.PlayerShops"/>), a banner names the town, the faction that owns it and how many shops it has; hovering it
/// lists them and outlines their buildings as hovering a building does (<see cref="Outlines"/>). Drawn by <c>HudBanners</c> in the Meitou HUD and as a
/// MyGUI banner in the Faithful one; it changes nothing in the game.
/// </summary>
sealed class TownShopsNotice(PlayerInterface player)
{
    #region State

    /// <summary>
    /// How far past a town's radius the viewer's characters must be before it counts as left (so its edge does not show the banner again and again).
    /// </summary>
    const float LeaveMargin = 150;

    /// <summary>
    /// How long a hover counts after the frame that saw it, in milliseconds (the banners are drawn after the outlines are read).
    /// </summary>
    const long HoverHoldMs = 150;

    /// <summary>
    /// A time stamp for never: far enough back to count as long ago, near enough that the time since it does not overflow (long.MinValue would
    /// wrap the difference negative, so a never-hovered banner outlined its shops for good).
    /// </summary>
    const long Never = long.MinValue / 2;

    /// <summary>
    /// The town the viewer's characters are in (<see cref="PlayerShopListing.Town"/>); 0 for none.
    /// </summary>
    int _town;

    /// <summary>
    /// Whether the viewer closed the banner during this visit.
    /// </summary>
    bool _dismissed;

    /// <summary>
    /// When the banner was last hovered (<see cref="Environment.TickCount64"/>).
    /// </summary>
    long _hoveredAt = Never;

    /// <summary>
    /// The shops of <see cref="_town"/>, as last polled.
    /// </summary>
    List<PlayerShopListing> _shops = [];

    /// <summary>
    /// Whether the Meitou card's list of shops was open last frame: the pointer anywhere over the opened card keeps it open.
    /// </summary>
    public bool ListOpen { get; set; }

    #endregion

    #region Frame

    /// <summary>
    /// Follows the viewer's characters into and out of the towns with player shops.
    /// </summary>
    public void Poll()
    {
        var snapshot = player.Session.CurrentSnapshot;
        int town = TownOfViewer(snapshot);
        if (town != _town)
        {
            _town = town;
            _dismissed = false;
            ResetHover();
        }

        if (_dismissed) return;

        _shops = _town == 0 ? [] : [.. snapshot.PlayerShops.Where(s => s.Town == _town)];
    }

    /// <summary>
    /// Hides the banner and its outlines until the next town visit.
    /// </summary>
    public void Dismiss()
    {
        _dismissed = true;
        ResetHover();
    }

    /// <summary>
    /// Drops the expanded list and the brief hold on building outlines.
    /// </summary>
    void ResetHover()
    {
        ListOpen = false;
        _hoveredAt = Never;
    }

    /// <summary>
    /// The visible banner, or null outside a town with shops or after dismissal.
    /// </summary>
    public TownShopsView? Current => _dismissed || _shops.Count == 0
        ? null
        : new(_shops[0].TownName, TownOwnerName(_shops[0].TownOwner), _shops);

    /// <summary>
    /// Notes that the pointer is over the banner this frame: it lists the shops and outlines them.
    /// </summary>
    public void Hovered() => _hoveredAt = Environment.TickCount64;

    /// <summary>
    /// The shop buildings to outline while the banner is hovered, white as a hovered building's: key, floor and colour.
    /// </summary>
    public IEnumerable<(string Key, float Floor, Vector4 Colour)> Outlines()
    {
        if (Environment.TickCount64 - _hoveredAt > HoverHoldMs) yield break;

        foreach (var shop in _shops) yield return (shop.Building, shop.Position.Y, PointerView.WhiteOutline);
    }

    #endregion

    #region Faithful banner

    /// <summary>
    /// The Faithful banner's widget names.
    /// </summary>
    const string BannerRoot = "TownShopsBanner", BannerTitle = "TownShopsTitle", BannerClose = "TownShopsClose";

    /// <summary>
    /// The Faithful banner's layout, expanded once.
    /// </summary>
    MyGuiLayout? _bannerLayout;

    /// <summary>
    /// Adds the Faithful HUD banner while it shows at <paramref name="nextY"/> and advances it: the town's shop count, the list as its tooltip; the
    /// pointer over it counts as hovering it.
    /// </summary>
    internal void AddBanner(List<UiControl> controls, ref float nextY)
    {
        if (Current is not { } view) return;

        _bannerLayout ??= MyGuiTemplates.Expand(Multiplayer.MultiplayerLayouts.TownShopsBanner(), player.UiResources);
        var b = new UiBindings();
        if (_bannerLayout.Find(BannerRoot) is { } rootWidget) b.RelativePositions[rootWidget] = rootWidget.Position with { Y = nextY };
        b.Text[BannerClose] = "x";
        b.Text[BannerTitle] = Title(view.Town, view.Shops.Count);
        b.Properties[BannerTitle] = new Dictionary<string, string> { ["NeedMouse"] = "false" };
        b.Properties[BannerRoot] = UiTooltips.RowProperties(TooltipRows(view));

        var arranged = MyGuiPresentation.Arrange(_bannerLayout, player.Width, player.Height, b, player.UiResources.Layers);
        controls.AddRange(arranged.Select(c => c with { Pickable = c.Name is BannerRoot or BannerClose }));
        if (arranged.FirstOrDefault(c => c.Name == BannerRoot) is { } root && MyGuiPresentation.Under(root, player.Mouse.X, player.Mouse.Y)) Hovered();
        if (_bannerLayout.Find(BannerRoot) is { } placed) nextY += placed.Position.Height + CarryOfferBanner.FaithfulBannerGap;
    }

    /// <summary>
    /// The Faithful banner's tooltip: the town's owner, then each shop's name and owner.
    /// </summary>
    static List<(string Key, string Value)> TooltipRows(TownShopsView view)
    {
        var rows = new List<(string Key, string Value)>(view.Shops.Count + 1);
        if (view.Owner is { } owner) rows.Add((Loc.Tr("Owner"), owner));
        rows.AddRange(view.Shops.Select(s => (s.Name, s.OwnerName)));
        return rows;
    }

    /// <summary>
    /// Handles the Faithful banner's close button.
    /// </summary>
    internal bool TryClickBanner(UiControl control)
    {
        if (control.Name != BannerClose) return false;

        player.InterfaceSounds.Sound("General_Click");
        Dismiss();
        return true;
    }

    /// <summary>
    /// The banner's line: the town and how many player shops it has.
    /// </summary>
    internal static string Title(string town, int count) => Loc.Plural("{1}: {2,num} player shop", "{1}: {2,num} player shops", count, town, count);

    #endregion

    #region Towns

    /// <summary>
    /// The shown name of town owner <paramref name="faction"/>; null for none or a faction the viewer cannot name.
    /// </summary>
    string? TownOwnerName(int faction) => faction < 0 ? null : player.ShownFactionName(faction);

    /// <summary>
    /// The town with player shops that both the camera pivot and one of the viewer's living characters are in (the one kept while both stay within
    /// its radius and <see cref="LeaveMargin"/>); 0 for none.
    /// </summary>
    int TownOfViewer(WorldSnapshot snapshot)
    {
        if (snapshot.PlayerShops.Count == 0) return 0;

        int faction = snapshot.Viewer.Faction;
        var own = snapshot.Characters
            .Where(c => c.IsPlayer && c.Faction == faction && c.Body is not { Dead: true })
            .Select(c => new Vector2(c.Position.X, c.Position.Z))
            .ToList();
        if (own.Count == 0) return 0;

        var target = player.Session.Camera.Current.Target;
        var pivot = new Vector2(target.X, target.Z);
        if (_town != 0 && snapshot.PlayerShops.FirstOrDefault(s => s.Town == _town) is { } held
            && NearPoint(pivot, held, LeaveMargin) && Near(own, held, LeaveMargin))
            return _town;

        return snapshot.PlayerShops.FirstOrDefault(s => s.Town != 0 && NearPoint(pivot, s, 0) && Near(own, s, 0))?.Town ?? 0;
    }

    /// <summary>
    /// Whether any of <paramref name="points"/> is within the radius of <paramref name="shop"/>'s town and <paramref name="margin"/>.
    /// </summary>
    static bool Near(List<Vector2> points, PlayerShopListing shop, float margin) =>
        points.Exists(p => NearPoint(p, shop, margin));

    /// <summary>
    /// Whether <paramref name="point"/> is within the radius of <paramref name="shop"/>'s town and <paramref name="margin"/>.
    /// </summary>
    static bool NearPoint(Vector2 point, PlayerShopListing shop, float margin)
    {
        var centre = new Vector2(shop.TownPosition.X, shop.TownPosition.Z);
        float reach = shop.TownRadius + margin;
        return Vector2.DistanceSquared(point, centre) <= reach * reach;
    }

    #endregion
}

/// <summary>
/// What the town shops banner shows: the town's name, the shown name of the faction that owns it (null for none), and its player shops.
/// </summary>
sealed record TownShopsView(string Town, string? Owner, IReadOnlyList<PlayerShopListing> Shops);
