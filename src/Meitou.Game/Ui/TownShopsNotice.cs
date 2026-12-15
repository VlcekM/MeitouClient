using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Ui;

/// <summary>
/// The multiplayer town shops notice (docs/simulation.md "Player shops in town", <b>Engine</b>): when the viewer's characters enter a town with player
/// shops (<see cref="WorldSnapshot.PlayerShops"/>), a banner names how many there are for <see cref="ShowSeconds"/>; hovering it lists them and
/// outlines their buildings as hovering a building does (<see cref="Outlines"/>), and keeps it up. Drawn by <c>HudBanners</c> in the Meitou HUD and
/// as a MyGUI banner in the Faithful one; real time, it changes nothing in the game.
/// </summary>
sealed class TownShopsNotice(PlayerInterface player)
{
    #region State

    /// <summary>
    /// The seconds the banner shows after entering a town, the last of them fading out.
    /// </summary>
    const float ShowSeconds = 12, FadeSeconds = 1;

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
    /// When the banner was last shown or hovered, and when it was last hovered (<see cref="Environment.TickCount64"/>).
    /// </summary>
    long _shownAt = Never, _hoveredAt = Never;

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
    /// Follows the viewer's characters into and out of the towns with player shops; entering one shows the banner.
    /// </summary>
    public void Poll()
    {
        var snapshot = player.Session.CurrentSnapshot;
        int town = TownOfViewer(snapshot);
        if (town == 0)
        {
            _town = 0;
            _shops = [];
            return;
        }

        _shops = [.. snapshot.PlayerShops.Where(s => s.Town == town)];
        if (town == _town) return;

        _town = town;
        _shownAt = Environment.TickCount64;
    }

    /// <summary>
    /// The banner's town name, its shops and its opacity while it shows; null while it does not.
    /// </summary>
    public (string Town, IReadOnlyList<PlayerShopListing> Shops, float Alpha)? Current
    {
        get
        {
            if (_shops.Count == 0) return null;

            float left = ShowSeconds - (Environment.TickCount64 - _shownAt) / 1000f;
            if (left <= 0) return null;

            return (_shops[0].TownName, _shops, Math.Clamp(left / FadeSeconds, 0, 1));
        }
    }

    /// <summary>
    /// Notes that the pointer is over the banner this frame: it lists the shops, outlines them and stays up.
    /// </summary>
    public void Hovered()
    {
        _hoveredAt = Environment.TickCount64;
        _shownAt = _hoveredAt;
    }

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
    const string BannerRoot = "TownShopsBanner", BannerTitle = "TownShopsTitle";

    /// <summary>
    /// The Faithful banner's layout, expanded once.
    /// </summary>
    MyGuiLayout? _bannerLayout;

    /// <summary>
    /// Adds the Faithful HUD banner while it shows: the town's shop count, the list as its tooltip; the pointer over it counts as hovering it.
    /// </summary>
    internal void AddBanner(List<UiControl> controls)
    {
        if (Current is not var (town, shops, _)) return;

        _bannerLayout ??= MyGuiTemplates.Expand(Multiplayer.MultiplayerLayouts.TownShopsBanner(), player.UiResources);
        var b = new UiBindings();
        b.Text[BannerTitle] = Title(town, shops.Count);
        b.Properties[BannerTitle] = new Dictionary<string, string> { ["NeedMouse"] = "false" };
        b.Properties[BannerRoot] = UiTooltips.RowProperties([.. shops.Select(s => (s.Name, s.OwnerName))]);

        var arranged = MyGuiPresentation.Arrange(_bannerLayout, player.Width, player.Height, b, player.UiResources.Layers);
        controls.AddRange(arranged.Select(c => c with { Pickable = c.Name == BannerRoot }));
        if (arranged.FirstOrDefault(c => c.Name == BannerRoot) is { } root && MyGuiPresentation.Under(root, player.Mouse.X, player.Mouse.Y)) Hovered();
    }

    /// <summary>
    /// The banner's line: the town and how many player shops it has.
    /// </summary>
    internal static string Title(string town, int count) => Loc.Plural("{1}: {2,num} player shop", "{1}: {2,num} player shops", count, town, count);

    #endregion

    #region Towns

    /// <summary>
    /// The town with player shops one of the viewer's living characters stands in (the one it is in already while any is within its radius and
    /// <see cref="LeaveMargin"/>); 0 for none.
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

        if (_town != 0 && snapshot.PlayerShops.FirstOrDefault(s => s.Town == _town) is { } held && Near(own, held, LeaveMargin)) return _town;

        return snapshot.PlayerShops.FirstOrDefault(s => s.Town != 0 && Near(own, s, 0))?.Town ?? 0;
    }

    /// <summary>
    /// Whether any of <paramref name="points"/> is within the radius of <paramref name="shop"/>'s town and <paramref name="margin"/>.
    /// </summary>
    static bool Near(List<Vector2> points, PlayerShopListing shop, float margin)
    {
        var centre = new Vector2(shop.TownPosition.X, shop.TownPosition.Z);
        float reach = shop.TownRadius + margin;
        return points.Exists(p => Vector2.DistanceSquared(p, centre) <= reach * reach);
    }

    #endregion
}
