using System.Globalization;
using System.Numerics;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;

namespace Meitou.Game.Ui;

/// <summary>
/// Formats pick-up offers, sparring challenges (<see cref="CarryOffers"/>), and Get dropped carried notices, sends their commands, and renders
/// the Faithful HUD notification banners (Meitou HUD renders them via <c>HudBanners</c>).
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
    /// Vertical gap in relative screen height between stacked Faithful banners.
    /// </summary>
    internal const float FaithfulBannerGap = 0.008f;

    /// <summary>
    /// Extra height for the Faithful sparring banner's controls.
    /// </summary>
    const float SparFooter = 0.044f;

    /// <summary>
    /// Maximum number of banners of each kind shown at once.
    /// </summary>
    const int MaxShown = 3;

    /// <summary>
    /// Offers whose Faithful banner has already chimed (keyed by carrier, target, expiry tick and kind so each chimes once).
    /// </summary>
    readonly HashSet<(CharacterId Carrier, CharacterId Target, long Expires, bool Sparring)> _announced = [];

    /// <summary>
    /// Carried characters whose Faithful banner has already chimed (keyed by carried character and carrier).
    /// </summary>
    readonly HashSet<(CharacterId Carried, CharacterId Carrier)> _announcedCarried = [];

    /// <summary>
    /// Button click handlers registered during the latest Faithful HUD banner pass, keyed by emitted control name.
    /// </summary>
    readonly Dictionary<string, Action> _bannerActions = new(StringComparer.Ordinal);

    /// <summary>
    /// Reused per-frame scratch set of active carried pairs so <see cref="AddCarriedBanners"/> avoids allocating a <see cref="HashSet{T}"/> every frame.
    /// </summary>
    readonly HashSet<(CharacterId Carried, CharacterId Carrier)> _activeCarried = [];

    /// <summary>
    /// The Faithful banner's layout, expanded once.
    /// </summary>
    MyGuiLayout? _bannerLayout;

    #endregion

    #region Sparring

    /// <summary>
    /// An unsent proposal has a negative expiry. Only the server creates pending (positive) and active (zero) banners.
    /// </summary>
    CarryOffer? _draft;

    /// <summary>
    /// The pair under the pointer during the latest banner pass.
    /// </summary>
    CarryOffer? _hoveredSpar;

    /// <summary>
    /// Last drawn card under the pointer. The world outline pass can precede this frame's banners.
    /// </summary>
    UiRect _hoverBounds;

    /// <summary>
    /// Keep a hover only while the pointer stays over a current banner.
    /// </summary>
    internal CarryOffer? HoveredSpar =>
        _hoveredSpar is { } pair && _hoverBounds.Contains(player.Mouse.X, player.Mouse.Y)
        && (pair == _draft || player.Session.CurrentSnapshot.Viewer.CarryOffers.Contains(pair)) ? pair : null;

    /// <summary>
    /// Track the whole card including all child controls.
    /// </summary>
    internal void Hover(CarryOffer offer, UiRect bounds)
    {
        _hoveredSpar = offer;
        _hoverBounds = bounds;
    }

    /// <summary>
    /// Start a fresh unchecked proposal for the exact fighters chosen in the context menu.
    /// </summary>
    internal void PrepareSpar(CharacterSnapshot fighter, CharacterSnapshot target) =>
        _draft = new CarryOffer(fighter.Id, target.Id, fighter.Faction, target.Faction, fighter.Name, target.Name, -1) { Sparring = true };

    /// <summary>
    /// Toggle only an unsent proposal. Once sent, the terms are fixed for both sides.
    /// </summary>
    internal void ToggleDeath(CarryOffer offer)
    {
        if (_draft == offer) _draft = offer with { ToTheDeath = !offer.ToTheDeath };
    }

    /// <summary>
    /// Dismiss a proposal if either fighter has left or can no longer take part.
    /// </summary>
    bool CanPropose(WorldSnapshot snapshot, CarryOffer draft) =>
        snapshot.Viewer.SparringEnabled && snapshot.Viewer.Faction == draft.CarrierFaction
        && Available(snapshot, draft.Carrier, draft.CarrierFaction) && Available(snapshot, draft.Target, draft.TargetFaction);

    /// <summary>
    /// A standing fighter in the original faction with no active opponent.
    /// </summary>
    bool Available(WorldSnapshot snapshot, CharacterId id, int faction) =>
        player.Session.CharacterOf(id) is { Down: false, Prison: null, CarriedBy.IsNone: true } c
        && c.Faction == faction && !IsSparring(snapshot, id);

    /// <summary>
    /// Each row compares the challenger and recipient in the order shown above it.
    /// </summary>
    internal static string Comparison(string names, SparComparison stats)
    {
        var a = stats.Challenger;
        var b = stats.Recipient;

        return string.Join("\n", names,
            Row(StatsEnumerated.MeleeAttack, a.Attack, b.Attack),
            Row(StatsEnumerated.MeleeDefence, a.Defence, b.Defence),
            Row(StatsEnumerated.MartialArts, a.MartialArts, b.MartialArts),
            Row(StatsEnumerated.Dodge, a.Dodge, b.Dodge),
            Row(StatsEnumerated.Strength, a.Strength, b.Strength),
            Row(StatsEnumerated.Dexterity, a.Dexterity, b.Dexterity),
            Row(StatsEnumerated.Toughness, a.Toughness, b.Toughness));
    }

    /// <summary>
    /// A translated stat name followed by the two whole levels.
    /// </summary>
    static string Row(StatsEnumerated stat, int a, int b) => Loc.Tr("{1} ({2})", StatsWindow.StatLabel(stat), Loc.Tr("{1} vs {2}", a, b));

    #endregion

    #region Queries & commands

    /// <summary>
    /// Draft, active matches, incoming invitations, then outgoing challenges in the limited banner space.
    /// </summary>
    internal IEnumerable<CarryOffer> Visible(WorldSnapshot snapshot)
    {
        _hoveredSpar = null;
        if (_draft is { } draft)
        {
            if (CanPropose(snapshot, draft)) yield return draft;
            else _draft = null;
        }

        int own = snapshot.Viewer.Faction;
        foreach (var offer in snapshot.Viewer.CarryOffers)
        {
            if (offer.IsActiveSpar() && (offer.CarrierFaction == own || offer.TargetFaction == own)) yield return offer;
        }

        foreach (var offer in snapshot.Viewer.CarryOffers)
        {
            if (offer.TargetFaction == own && offer.Expires > snapshot.Tick) yield return offer;
        }

        foreach (var offer in snapshot.Viewer.CarryOffers)
        {
            if (offer.Sparring && !offer.IsActiveSpar() && offer.CarrierFaction == own && offer.Expires > snapshot.Tick) yield return offer;
        }
    }

    /// <summary>
    /// The viewer's own characters carried by another human faction that the viewer may ask to drop them (<see cref="DiplomacySection.CanGetDropped"/>).
    /// </summary>
    internal static IEnumerable<(CharacterSnapshot Carried, CharacterSnapshot Carrier, int CarrierFaction)> CarriedTargets(WorldSnapshot snapshot)
    {
        foreach (var c in snapshot.Characters)
        {
            if (DiplomacySection.CanGetDropped(snapshot, c, out var carrier, out int carrierFaction))
                yield return (c, carrier, carrierFaction);
        }
    }

    /// <summary>
    /// Fraction of a pick-up or sparring offer left on the server clock; 0 for ongoing sparring matches.
    /// </summary>
    internal float Remaining(WorldSnapshot snapshot, CarryOffer offer)
    {
        if (offer.Expires <= 0) return 0;

        long ticks = CarryOffers.LifeTicks(player.Session.Simulation.TickSeconds);

        return OfferCountdown.Fraction(offer.Expires, snapshot.Tick, ticks);
    }

    /// <summary>
    /// Whether <paramref name="id"/> is currently in an active sparring match visible to the viewer.
    /// </summary>
    internal static bool IsSparring(WorldSnapshot snapshot, CharacterId id)
    {
        foreach (var offer in snapshot.Viewer.CarryOffers)
        {
            if (offer.IsActiveSpar() && (offer.Carrier == id || offer.Target == id)) return true;
        }

        return false;
    }

    /// <summary>
    /// The first character in <paramref name="selection"/> actively sparring <paramref name="target"/>, or null.
    /// </summary>
    internal static CharacterId? ActiveSparFighter(WorldSnapshot snapshot, IReadOnlyList<CharacterId> selection, CharacterId target)
    {
        foreach (var offer in snapshot.Viewer.CarryOffers)
        {
            if (!offer.IsActiveSpar()) continue;

            CharacterId? fighter = offer.Carrier == target ? offer.Target : offer.Target == target ? offer.Carrier : null;
            if (fighter is { } match && selection.Contains(match)) return match;
        }

        return null;
    }

    /// <summary>
    /// Drops expired pending keys and ended active-spar keys from <paramref name="announced"/>.
    /// </summary>
    internal static void PruneAnnounced(WorldSnapshot snapshot, HashSet<(CharacterId Carrier, CharacterId Target, long Expires, bool Sparring)> announced)
    {
        if (announced.Count == 0) return;

        announced.RemoveWhere(k => k.Expires > 0 ? k.Expires <= snapshot.Tick : !HasActiveSpar(snapshot, k.Carrier, k.Target));
    }

    /// <summary>
    /// Whether <paramref name="snapshot"/> currently carries an active sparring banner for <paramref name="carrier"/> and <paramref name="target"/>.
    /// </summary>
    static bool HasActiveSpar(WorldSnapshot snapshot, CharacterId carrier, CharacterId target)
    {
        foreach (var offer in snapshot.Viewer.CarryOffers)
        {
            if (offer.IsActiveSpar() && offer.Carrier == carrier && offer.Target == target) return true;
        }

        return false;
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
    /// Active spars show Cancel; the requester can only withdraw; the recipient can accept or decline.
    /// </summary>
    internal static (string Action, bool CanDecline) Actions(WorldSnapshot snapshot, CarryOffer offer) =>
        offer.Expires < 0 ? (Loc.Tr("Send"), true)
        : offer.IsActiveSpar() ? (Loc.Tr("Cancel"), false)
        : offer.CarrierFaction == snapshot.Viewer.Faction ? (Loc.Tr("Withdraw offer"), false)
        : (Loc.Tr("Accept"), true);

    /// <summary>
    /// Title and detail line for an <paramref name="offer"/> banner.
    /// </summary>
    internal (string Title, string Detail) Describe(WorldSnapshot snapshot, CarryOffer offer)
    {
        string carrier = CharacterName(snapshot, offer.Carrier, offer.CarrierName);
        string target = CharacterName(snapshot, offer.Target, offer.TargetName);
        if (offer.Sparring)
        {
            string title = offer.Expires < 0 ? Loc.Tr("Offer to spar")
                : offer.ToTheDeath ? Loc.Tr("Spar to the death")
                : offer.IsActiveSpar() ? Loc.Tr("Sparring")
                : offer.CarrierFaction == snapshot.Viewer.Faction ? Loc.Tr("Spar request pending")
                : Loc.Tr("Spar until knockout");

            return (title, Loc.Tr("{1} vs. {2}", carrier, target));
        }

        string? faction = player.ShownFactionName(offer.CarrierFaction);
        string detail = string.IsNullOrEmpty(faction)
            ? Loc.Tr("{1} wants to pick up {2}", carrier, target)
            : Loc.Tr("{1} ({2}) wants to pick up {3}", carrier, faction, target);

        return (Loc.Tr("Pick up offer"), detail);
    }

    /// <summary>
    /// Title and detail line for a Get dropped banner when <paramref name="carried"/> is held by <paramref name="carrier"/>.
    /// </summary>
    internal (string Title, string Detail) DescribeCarried(CharacterSnapshot carried, CharacterSnapshot carrier, int carrierFaction)
    {
        string? faction = player.ShownFactionName(carrierFaction);
        string detail = string.IsNullOrEmpty(faction)
            ? Loc.Tr("{1} is carried by {2}", carried.Name, carrier.Name)
            : Loc.Tr("{1} is carried by {2} ({3})", carried.Name, carrier.Name, faction);

        return (Loc.Tr("Being carried"), detail);
    }

    /// <summary>
    /// Sends <see cref="OfferPickUpCommand"/> for the viewer's selection to pick up <paramref name="target"/>.
    /// </summary>
    internal void Offer(CharacterId target) =>
        player.Say(new OfferPickUpCommand([], target) { Tick = player.Session.CommandTick });

    /// <summary>
    /// Sends <see cref="ReleaseCarriedCommand"/> so <paramref name="carried"/>'s carrier drops it.
    /// </summary>
    internal void ReleaseCarried(CharacterId carried) =>
        player.Say(new ReleaseCarriedCommand(carried) { Tick = player.Session.CommandTick });

    /// <summary>
    /// Sends a proposal, cancels an active spar, withdraws a sent challenge, or accepts an incoming offer.
    /// </summary>
    internal void Primary(CarryOffer offer)
    {
        if (offer.Expires < 0)
        {
            if (_draft != offer) return;

            _draft = null;
            SendSpar(offer, null);
            return;
        }

        if (offer.IsActiveSpar() || offer.CarrierFaction == player.Session.CurrentSnapshot.Viewer.Faction) Decline(offer);
        else if (offer.Sparring) SendSpar(offer, true);
        else player.Say(new AcceptPickUpOfferCommand(offer.Carrier, offer.Target) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// Discards an unsent proposal, declines or withdraws an invitation, or stops a match.
    /// </summary>
    internal void Decline(CarryOffer offer)
    {
        if (offer.Expires < 0)
        {
            if (offer == _draft) _draft = null;
            return;
        }

        if (offer.Sparring) SendSpar(offer, false);
        else player.Say(new DeclinePickUpOfferCommand(offer.Carrier, offer.Target) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// Send only the proposed or displayed rules. The server supplies the expiry and character levels.
    /// </summary>
    void SendSpar(CarryOffer offer, bool? accept) =>
        player.Say(new SparCommand(offer.Carrier, offer.Target, accept, Math.Max(0, offer.Expires))
        {
            Tick = player.Session.CommandTick,
            ToTheDeath = offer.ToTheDeath,
        });

    /// <summary>
    /// The live name of <paramref name="id"/> in <paramref name="snapshot"/>, falling back to <paramref name="fallback"/> when outside the stream.
    /// </summary>
    static string CharacterName(WorldSnapshot snapshot, CharacterId id, string fallback) =>
        snapshot.Characters.FirstOrDefault(c => c.Id == id)?.Name is { Length: > 0 } live ? live : fallback;

    #endregion

    #region Faithful HUD banner

    /// <summary>
    /// Adds stacked Faithful HUD cards for open pick-up/sparring offers and carried characters eligible for Get dropped, advancing
    /// <paramref name="nextY"/> after each card so banners never overlap.
    /// </summary>
    internal void AddBanner(List<UiControl> controls, ref float nextY)
    {
        _bannerActions.Clear();
        var snapshot = player.Session.CurrentSnapshot;
        PruneAnnounced(snapshot, _announced);

        AddOfferBanners(controls, snapshot, ref nextY);
        AddCarriedBanners(controls, snapshot, ref nextY);
    }

    /// <summary>
    /// Emits up to <see cref="MaxShown"/> stacked Faithful offer cards starting at <paramref name="nextY"/>.
    /// </summary>
    void AddOfferBanners(List<UiControl> controls, WorldSnapshot snapshot, ref float nextY)
    {
        int index = 0;
        foreach (var offer in Visible(snapshot))
        {
            if (index >= MaxShown) break;

            if (offer.Expires >= 0 && _announced.Add((offer.Carrier, offer.Target, offer.Expires, offer.Sparring)))
                player.InterfaceSounds.Chime();

            var (title, detail) = Describe(snapshot, offer);
            var (action, canDecline) = Actions(snapshot, offer);
            float remaining = Remaining(snapshot, offer);
            var captured = offer;

            // A new challenge must never inherit a press on a different pair or different terms in the same slot.
            string tag = offer.Sparring
                ? string.Create(CultureInfo.InvariantCulture, $"spar{offer.Carrier}/{offer.Target}/{offer.Expires}/{offer.ToTheDeath}")
                : "offer" + index.ToString(CultureInfo.InvariantCulture);

            EmitBannerCard(controls, ref nextY, tag, title, detail, action, canDecline, remaining,
                () => Primary(captured), canDecline ? () => Decline(captured) : null, offer);
            index++;
        }
    }

    /// <summary>
    /// Emits up to <see cref="MaxShown"/> stacked Faithful Get dropped cards starting at <paramref name="nextY"/>.
    /// </summary>
    void AddCarriedBanners(List<UiControl> controls, WorldSnapshot snapshot, ref float nextY)
    {
        _activeCarried.Clear();
        int own = snapshot.Viewer.Faction;
        int index = 0;
        foreach (var carried in snapshot.Characters)
        {
            if (carried.Faction != own || carried.CarriedBy.IsNone) continue;
            if (!DiplomacySection.CanGetDropped(snapshot, carried, out var carrier, out int carrierFaction)) continue;

            var key = (carried.Id, carried.CarriedBy);
            _activeCarried.Add(key);
            if (index >= MaxShown) continue;

            if (_announcedCarried.Add(key)) player.InterfaceSounds.Chime();

            var (title, detail) = DescribeCarried(carried, carrier, carrierFaction);
            var id = carried.Id;
            string tag = "drop" + index.ToString(CultureInfo.InvariantCulture);

            EmitBannerCard(controls, ref nextY, tag, title, detail, Loc.Tr("Get dropped"), canDecline: false, remaining: 0,
                () => ReleaseCarried(id), onDecline: null);
            index++;
        }

        if (_announcedCarried.Count > 0) _announcedCarried.RemoveWhere(k => !_activeCarried.Contains(k));
    }

    /// <summary>
    /// Arranges one Faithful banner card at relative height <paramref name="nextY"/>, registers its button callbacks under unique names, and
    /// advances <paramref name="nextY"/> past the card.
    /// </summary>
    void EmitBannerCard(List<UiControl> controls, ref float nextY, string tag, string title, string detail, string action, bool canDecline,
        float remaining, Action onPrimary, Action? onDecline, CarryOffer offer = default)
    {
        _bannerLayout ??= MyGuiTemplates.Expand(Multiplayer.MultiplayerLayouts.CarryOfferBanner(), player.UiResources);
        var b = Bindings(title, detail, action, canDecline, nextY);
        if (offer.Sparring) ArrangeSpar(b, offer, canDecline);

        var arranged = MyGuiPresentation.Arrange(_bannerLayout, player.Width, player.Height, b, player.UiResources.Layers);
        string acceptName = BannerAcceptButton + "#" + tag;
        string declineName = BannerDeclineButton + "#" + tag;
        _bannerActions[acceptName] = onPrimary;
        if (onDecline is not null) _bannerActions[declineName] = onDecline;

        foreach (var c in arranged)
        {
            var control = c with { Name = c.Name + "#" + tag, Pickable = c.Name is BannerRoot or BannerAcceptButton or BannerDeclineButton };
            controls.Add(control);
            if (c.Name == BannerRoot) AddCardFooter(controls, tag, offer, control, detail, remaining);
        }

        if (_bannerLayout.Find(BannerRoot) is { } root) nextY += b.RelativePositions[root].Height + FaithfulBannerGap;
    }

    /// <summary>
    /// Give the fighters' names the full width and align the action buttons with the checkbox or stats control below.
    /// </summary>
    void ArrangeSpar(UiBindings b, CarryOffer offer, bool canDecline)
    {
        if (_bannerLayout!.Find(BannerRoot) is not { } root) return;

        var card = b.RelativePositions[root];
        b.RelativePositions[root] = card with { Height = card.Height + SparFooter };
        if (offer.Expires < 0) b.Text[BannerDeclineButton] = Loc.Tr("Cancel");

        if (_bannerLayout.Find(BannerTitle) is { } title) b.RelativePositions[title] = new(0.03f, 0.04f, 0.94f, 0.26f);
        if (_bannerLayout.Find(BannerDetail) is { } detail) b.RelativePositions[detail] = new(0.03f, 0.30f, 0.94f, 0.26f);
        if (_bannerLayout.Find(BannerAcceptButton) is { } accept)
            b.RelativePositions[accept] = new(0.59f, 0.60f, canDecline ? 0.19f : 0.39f, 0.33f);
        if (_bannerLayout.Find(BannerDeclineButton) is { } decline)
            b.RelativePositions[decline] = new(0.79f, 0.60f, 0.19f, 0.33f);
    }

    /// <summary>
    /// The countdown sits at the bottom of the expanded card. Sparring adds a rule selector or a comparison tooltip.
    /// </summary>
    void AddCardFooter(List<UiControl> controls, string tag, CarryOffer offer, UiControl root, string detail, float remaining)
    {
        var r = root.Bounds;
        if (remaining > 0)
        {
            var bar = new UiRect(r.X, r.Y + r.Height - 2, r.Width * remaining, 2);
            ProgressLine.AddStrip(controls, player.UiResources, bar, "BannerCountdown#" + tag);
        }

        if (!offer.Sparring) return;
        if (MyGuiPresentation.Under(root, player.Mouse.X, player.Mouse.Y)) Hover(offer, r);

        var row = new UiRect(0.03f, 0.60f, 0.54f, 0.33f).RelativeTo(r, true);
        if (offer.Comparison is { } stats)
        {
            var tip = UiTooltips.TextProperties(Comparison(detail, stats));
            controls.Add(new("SparStats#" + tag, "Button", row with { Width = row.Width * 0.55f }, Loc.Tr("Stats"), "",
                "Kenshi_Button1", true, tip, Vector4.Zero));
        }
        else if (offer.Expires < 0) AddDeathToggle(controls, offer, row, tag);
    }

    /// <summary>
    /// Both the tick and the label toggle the rule before the challenge is sent.
    /// </summary>
    void AddDeathToggle(List<UiControl> controls, CarryOffer offer, UiRect row, string tag)
    {
        string ticked = offer.ToTheDeath ? "true" : "false";
        string box = "SparDeath#" + tag;
        string label = "SparDeathLabel#" + tag;
        _bannerActions[box] = () => ToggleDeath(offer);
        _bannerActions[label] = _bannerActions[box];

        var state = new Dictionary<string, string> { ["Checked"] = ticked, ["StateSelected"] = ticked };
        controls.Add(new(box, "Button", row with { Width = row.Height }, "", "", "Kenshi_TickBoxSkin", true, state, Vector4.Zero));

        var ink = new Dictionary<string, string> { ["TextAlign"] = "Left VCenter", ["TextColour"] = MyGuiColours.PanelInk };
        var caption = row with { X = row.X + row.Height * 1.2f, Width = row.Width - row.Height * 1.2f };
        controls.Add(new(label, "TextBox", caption, Loc.Tr("To the death?"), "", "Kenshi_TextboxStandardText", true, ink, Vector4.Zero));
    }

    /// <summary>
    /// Binds one Faithful banner card's texts, vertical slot <paramref name="y"/>, and single- or two-button layout.
    /// </summary>
    UiBindings Bindings(string title, string detail, string action, bool canDecline, float y)
    {
        var b = new UiBindings();
        if (_bannerLayout!.Find(BannerRoot) is { } root) b.RelativePositions[root] = root.Position with { Y = y };

        b.Text[BannerTitle] = title;
        b.Text[BannerDetail] = detail;
        b.Text[BannerAcceptButton] = action;
        if (!canDecline)
        {
            b.Hidden.Add(BannerDeclineButton);
            if (_bannerLayout.Find(BannerAcceptButton) is { } button) b.RelativePositions[button] = button.Position with { Width = 0.37f };
        }

        b.Text[BannerDeclineButton] = Loc.Tr("Decline");
        b.Properties[BannerTitle] = new Dictionary<string, string> { ["NeedMouse"] = "false" };
        b.Properties[BannerDetail] = new Dictionary<string, string> { ["NeedMouse"] = "false" };

        return b;
    }

    /// <summary>
    /// Handles a click on any Faithful HUD offer or Get dropped card's action button; returns true when consumed.
    /// </summary>
    internal bool TryClickBanner(UiControl c)
    {
        if (!_bannerActions.TryGetValue(c.Name, out var action)) return false;

        player.InterfaceSounds.Sound("General_Click");
        action();
        return true;
    }

    #endregion
}
