using Meitou.Data.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Carrying;

namespace Meitou.Game.Ui;

/// <summary>
/// Formats pick-up and sparring offers (<see cref="CarryOffers"/>), sends their commands, and renders the Faithful HUD
/// notification banner for these offers (Meitou HUD renders them via <c>HudBanners</c>).
/// </summary>
sealed class CarryOfferBanner(PlayerInterface player)
{
    #region State

    /// <summary>
    /// The Faithful banner's widget names (<see cref="Multiplayer.MultiplayerLayouts.CarryOfferBanner"/>).
    /// </summary>
    const string BannerRoot = "CarryOfferBanner",
        BannerTitle = "CarryOfferTitle",
        BannerDetail = "CarryOfferDetail",
        BannerAcceptButton = "CarryOfferAcceptButton",
        BannerDeclineButton = "CarryOfferDeclineButton";

    /// <summary>
    /// Offers whose Faithful banner has already chimed (keyed by carrier, target, expiry tick and kind so each chimes once).
    /// </summary>
    readonly HashSet<(CharacterId Carrier, CharacterId Target, long Expires, bool Sparring)> _announced = [];

    /// <summary>
    /// The Faithful banner's layout, expanded once.
    /// </summary>
    MyGuiLayout? _bannerLayout;

    /// <summary>
    /// The invitation bound to the Faithful buttons when drawn.
    /// </summary>
    CarryOffer? _displayed;

    #endregion

    #region Queries & commands

    /// <summary>
    /// Incoming invitations take priority over outgoing challenges in the limited banner space.
    /// </summary>
    internal IEnumerable<CarryOffer> Visible(WorldSnapshot snapshot)
    {
        int own = snapshot.Viewer.Faction;
        foreach (var offer in snapshot.Viewer.CarryOffers)
        {
            if (offer.TargetFaction == own && offer.Expires > snapshot.Tick) yield return offer;
        }

        foreach (var offer in snapshot.Viewer.CarryOffers)
        {
            if (offer.Sparring && offer.CarrierFaction == own && offer.Expires > snapshot.Tick) yield return offer;
        }
    }

    /// <summary>
    /// Fraction of a challenge left on the server clock. Pick-up offers have no countdown strip.
    /// </summary>
    internal float Remaining(WorldSnapshot snapshot, CarryOffer offer)
    {
        if (!offer.Sparring) return 0;

        long ticks = CarryOffers.LifeTicks(player.Session.Simulation.TickSeconds);

        return Math.Clamp((offer.Expires - snapshot.Tick) / (float)ticks, 0, 1);
    }

    /// <summary>
    /// The viewer's faction's open outgoing offer for <paramref name="target"/>, or null when none is open.
    /// </summary>
    internal CarryOffer? OutgoingFor(WorldSnapshot snapshot, CharacterId target, bool sparring = false)
    {
        int own = snapshot.Viewer.Faction;
        foreach (var offer in snapshot.Viewer.CarryOffers)
        {
            if (offer.Sparring == sparring && offer.CarrierFaction == own && offer.Target == target && offer.Expires > snapshot.Tick) return offer;
        }

        return null;
    }

    /// <summary>
    /// The requester can only withdraw. The recipient can also decline.
    /// </summary>
    internal static (string Action, bool CanDecline) Actions(WorldSnapshot snapshot, CarryOffer offer) =>
        offer.CarrierFaction == snapshot.Viewer.Faction ? (Loc.Tr("Withdraw offer"), false) : (Loc.Tr("Accept"), true);

    /// <summary>
    /// Title and detail line for an <paramref name="offer"/> banner.
    /// </summary>
    internal (string Title, string Detail) Describe(WorldSnapshot snapshot, CarryOffer offer)
    {
        string carrier = CharacterName(snapshot, offer.Carrier, offer.CarrierName);
        string target = CharacterName(snapshot, offer.Target, offer.TargetName);
        if (offer.Sparring)
        {
            string title = offer.CarrierFaction == snapshot.Viewer.Faction ? Loc.Tr("Spar request pending") : Loc.Tr("Spar until knockout");

            return (title, Loc.Tr("{1} vs. {2}", carrier, target));
        }

        string? faction = player.ShownFactionName(offer.CarrierFaction);
        string detail = string.IsNullOrEmpty(faction)
            ? Loc.Tr("{1} wants to pick up {2}", carrier, target)
            : Loc.Tr("{1} ({2}) wants to pick up {3}", carrier, faction, target);

        return (Loc.Tr("Pick up offer"), detail);
    }

    /// <summary>
    /// Sends <see cref="OfferPickUpCommand"/> for the viewer's selection to pick up <paramref name="target"/>.
    /// </summary>
    internal void Offer(CharacterId target) =>
        player.Say(new OfferPickUpCommand([], target) { Tick = player.Session.CommandTick });

    /// <summary>
    /// Withdraws a sent challenge or accepts an incoming offer.
    /// </summary>
    internal void Primary(CarryOffer offer)
    {
        if (offer.CarrierFaction == player.Session.CurrentSnapshot.Viewer.Faction) Decline(offer);
        else Accept(offer);
    }

    /// <summary>
    /// Accepts the displayed challenge or pick-up offer.
    /// </summary>
    void Accept(CarryOffer offer) =>
        player.Say(offer.Sparring
            ? new Meitou.Simulation.Combat.SparCommand(offer.Carrier, offer.Target, true, offer.Expires) { Tick = player.Session.CommandTick }
            : new AcceptPickUpOfferCommand(offer.Carrier, offer.Target) { Tick = player.Session.CommandTick });

    /// <summary>
    /// Declines or withdraws the displayed challenge or pick-up offer.
    /// </summary>
    internal void Decline(CarryOffer offer) =>
        player.Say(offer.Sparring
            ? new Meitou.Simulation.Combat.SparCommand(offer.Carrier, offer.Target, false, offer.Expires) { Tick = player.Session.CommandTick }
            : new DeclinePickUpOfferCommand(offer.Carrier, offer.Target) { Tick = player.Session.CommandTick });

    /// <summary>
    /// The live name of <paramref name="id"/> in <paramref name="snapshot"/>, falling back to <paramref name="fallback"/> when outside the stream.
    /// </summary>
    static string CharacterName(WorldSnapshot snapshot, CharacterId id, string fallback) =>
        snapshot.Characters.FirstOrDefault(c => c.Id == id)?.Name is { Length: > 0 } live ? live : fallback;

    #endregion

    #region Faithful HUD banner

    /// <summary>
    /// Adds the Faithful HUD offer card when an invitation is pending.
    /// </summary>
    internal void AddBanner(List<UiControl> controls)
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (_announced.Count > 0) _announced.RemoveWhere(k => k.Expires <= snapshot.Tick);

        using var offers = Visible(snapshot).GetEnumerator();
        _displayed = offers.MoveNext() ? offers.Current : null;
        if (_displayed is not { } first) return;

        if (_announced.Add((first.Carrier, first.Target, first.Expires, first.Sparring))) player.InterfaceSounds.Sound("Thing_Complete");

        _bannerLayout ??= MyGuiTemplates.Expand(Multiplayer.MultiplayerLayouts.CarryOfferBanner(), player.UiResources);
        var b = Bindings(snapshot, first);
        var arranged = MyGuiPresentation.Arrange(_bannerLayout, player.Width, player.Height, b, player.UiResources.Layers);
        float remaining = Remaining(snapshot, first);
        foreach (var c in arranged)
        {
            controls.Add(c with { Pickable = c.Name is BannerAcceptButton or BannerDeclineButton });
            if (c.Name != BannerRoot || remaining <= 0) continue;

            var r = c.Bounds;
            var bar = new UiRect(r.X, r.Y + r.Height - 2, r.Width * remaining, 2);
            ProgressLine.AddStrip(controls, player.UiResources, bar, "SparCountdown");
        }
    }

    /// <summary>
    /// Bind the two response buttons or a single wide withdrawal button for the challenger.
    /// </summary>
    UiBindings Bindings(WorldSnapshot snapshot, CarryOffer first)
    {
        var (title, detail) = Describe(snapshot, first);
        var b = new UiBindings();
        b.Text[BannerTitle] = title;
        b.Text[BannerDetail] = detail;

        var (action, canDecline) = Actions(snapshot, first);
        b.Text[BannerAcceptButton] = action;
        if (!canDecline)
        {
            b.Hidden.Add(BannerDeclineButton);
            if (_bannerLayout!.Find(BannerAcceptButton) is { } button) b.RelativePositions[button] = button.Position with { Width = 0.37f };
        }

        b.Text[BannerDeclineButton] = Loc.Tr("Decline");
        b.Properties[BannerTitle] = new Dictionary<string, string> { ["NeedMouse"] = "false" };
        b.Properties[BannerDetail] = new Dictionary<string, string> { ["NeedMouse"] = "false" };

        return b;
    }

    /// <summary>
    /// Handles a click on the Faithful HUD offer card's action buttons; returns true when consumed.
    /// </summary>
    internal bool TryClickBanner(UiControl c)
    {
        if (c.Name is not (BannerAcceptButton or BannerDeclineButton)) return false;

        if (_displayed is not { } first) return false;

        player.InterfaceSounds.Sound("General_Click");
        if (c.Name == BannerAcceptButton) Primary(first);
        else Decline(first);

        return true;
    }

    #endregion
}
