using Meitou.Data.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Carrying;

namespace Meitou.Game.Ui;

/// <summary>
/// Formats incoming and outgoing player-to-player pick-up offers (<see cref="CarryOffers"/>), sends their commands, and renders the Faithful HUD
/// notification banner for incoming offers (Meitou HUD renders them via <c>HudBanners</c>).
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

    #endregion

    #region Queries & commands

    /// <summary>
    /// Active incoming pick-up offers addressed to the viewer's faction, oldest first.
    /// </summary>
    internal IEnumerable<CarryOffer> Incoming(WorldSnapshot snapshot)
    {
        int own = snapshot.Viewer.Faction;
        foreach (var offer in snapshot.Viewer.CarryOffers)
        {
            if (offer.TargetFaction == own && offer.Expires > snapshot.Tick) yield return offer;
        }
    }

    /// <summary>
    /// The oldest active incoming pick-up offer addressed to the viewer's faction, or null when none is open. Never take <c>FirstOrDefault</c> of
    /// <see cref="Incoming"/>: an empty list gives a default offer whose characters are slot 0, a real character.
    /// </summary>
    CarryOffer? FirstIncoming(WorldSnapshot snapshot)
    {
        foreach (var offer in Incoming(snapshot)) return offer;

        return null;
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
    /// Title and detail line for an incoming <paramref name="offer"/> banner.
    /// </summary>
    internal (string Title, string Detail) Describe(WorldSnapshot snapshot, CarryOffer offer)
    {
        string carrier = CharacterName(snapshot, offer.Carrier, offer.CarrierName);
        string target = CharacterName(snapshot, offer.Target, offer.TargetName);
        if (offer.Sparring) return (Loc.Tr("Spar until knockout"), Loc.Tr("{1} vs. {2}", carrier, target));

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
    /// Accepts the displayed challenge or pick-up offer.
    /// </summary>
    internal void Accept(CarryOffer offer) =>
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
    /// Adds the Faithful HUD pick-up offer card when an incoming offer is pending for the viewer's faction.
    /// </summary>
    internal void AddBanner(List<UiControl> controls)
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (_announced.Count > 0) _announced.RemoveWhere(k => k.Expires <= snapshot.Tick);

        if (FirstIncoming(snapshot) is not { } first) return;

        if (_announced.Add((first.Carrier, first.Target, first.Expires, first.Sparring))) player.InterfaceSounds.Sound("Thing_Complete");

        _bannerLayout ??= MyGuiTemplates.Expand(Multiplayer.MultiplayerLayouts.CarryOfferBanner(), player.UiResources);
        var (title, detail) = Describe(snapshot, first);
        var b = new UiBindings();
        b.Text[BannerTitle] = title;
        b.Text[BannerDetail] = detail;
        b.Text[BannerAcceptButton] = Loc.Tr("Accept");
        b.Text[BannerDeclineButton] = Loc.Tr("Decline");
        b.Properties[BannerTitle] = new Dictionary<string, string> { ["NeedMouse"] = "false" };
        b.Properties[BannerDetail] = new Dictionary<string, string> { ["NeedMouse"] = "false" };

        var arranged = MyGuiPresentation.Arrange(_bannerLayout, player.Width, player.Height, b, player.UiResources.Layers);
        controls.AddRange(arranged.Select(c => c with { Pickable = c.Name is BannerAcceptButton or BannerDeclineButton }));
    }

    /// <summary>
    /// Handles a click on the Faithful HUD pick-up offer card's Accept or Decline button; returns true when consumed.
    /// </summary>
    internal bool TryClickBanner(UiControl c)
    {
        if (c.Name is not (BannerAcceptButton or BannerDeclineButton)) return false;

        if (FirstIncoming(player.Session.CurrentSnapshot) is not { } first) return false;

        player.InterfaceSounds.Sound("General_Click");
        if (c.Name == BannerAcceptButton) Accept(first);
        else Decline(first);

        return true;
    }

    #endregion
}
