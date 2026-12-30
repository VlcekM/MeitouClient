using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Ui;

/// <summary>
/// Live visual phase of an active multiplayer faction barter deal (<see cref="ExchangeView"/> with <see cref="ExchangeView.Shop"/> false).
/// </summary>
enum ExchangeDealPhase : byte
{
    /// <summary>
    /// Deal was opened or offered with nothing staged yet and neither faction ready.
    /// </summary>
    Offered,

    /// <summary>
    /// At least one side has offered cats or assets, and neither faction has accepted yet.
    /// </summary>
    Negotiating,

    /// <summary>
    /// The viewer's faction has accepted and is waiting for the partner faction.
    /// </summary>
    WaitingForPartner,

    /// <summary>
    /// The partner faction has accepted and is waiting for the viewer's faction.
    /// </summary>
    PartnerAccepted,

    /// <summary>
    /// Both factions have accepted and settlement is completing.
    /// </summary>
    Completing,
}

/// <summary>
/// Visual status descriptor for an active multiplayer barter deal, shared by the HUD notification widget and the standalone trade window header.
/// </summary>
readonly record struct ExchangeDealStatus(ExchangeDealPhase Phase, string Label, Vector4 Colour, string HexColour, bool Pulse);

/// <summary>
/// Owns the standalone multiplayer trade window (<see cref="ScreenId"/>) and the Faithful UI HUD notification widget shown whenever a player
/// barter deal is active (docs/simulation.md "Multiplayer trade", <b>Engine</b>). In <see cref="UiMode.Meitou"/>, <c>HudBanners</c> draws the
/// notification widget and <c>MeitouExchangeWindow</c> draws the floating window natively; in <see cref="UiMode.Faithful"/>, this class arranges
/// both in MyGUI controls using <see cref="ExchangePanel"/>.
/// </summary>
sealed class ExchangeWindow(PlayerInterface player)
{
    #region Constants and state

    /// <summary>
    /// Registered screen id for the standalone trade window.
    /// </summary>
    internal const string ScreenId = "exchange";

    /// <summary>
    /// Faithful screen widget names.
    /// </summary>
    const string TitleLabel = "lbTitle", CloseButton = "CloseButton", LeftPanel = "ExchangeLeftPanel", RightPanel = "ExchangeRightPanel";

    /// <summary>
    /// Faithful HUD notification widget names.
    /// </summary>
    const string BannerRoot = "TradeOfferBanner", BannerTitle = "TradeOfferTitle", BannerStatus = "TradeOfferStatus",
        BannerOpenButton = "TradeOfferOpenButton";

    /// <summary>
    /// Action prefix for buttons added inside the Faithful exchange window.
    /// </summary>
    const string ActionPrefix = "exchange:";

    /// <summary>
    /// How long (seconds) a newly requested exchange window waits for the server's first <see cref="ExchangeView"/> before auto-closing.
    /// </summary>
    const double AwaitTimeoutSeconds = 2.0;

    /// <summary>
    /// Duration (seconds) of the attention flash shown on the trade window and HUD banner whenever a live barter offer changes.
    /// </summary>
    const double FlashDurationSeconds = 0.85;

    /// <summary>
    /// Warm amber alert tint used when flashing the trade window on an offer change.
    /// </summary>
    internal static readonly Vector4 FlashColour = new(0.95f, 0.68f, 0.28f, 1f);

    /// <summary>
    /// Faithful two-column panel formatter and local input state.
    /// </summary>
    readonly ExchangePanel _panel = new(player);

    /// <summary>
    /// Expanded Faithful HUD notification layout, built lazily on first use.
    /// </summary>
    MyGuiLayout? _bannerLayout;

    /// <summary>
    /// True after <see cref="Open"/> sends a start request until the server publishes <see cref="ActiveExchange"/> or the timeout expires.
    /// </summary>
    bool _awaitingExchange;

    /// <summary>
    /// Stopwatch timestamp recorded when <see cref="Open"/> began waiting for the server.
    /// </summary>
    long _awaitingSince;

    /// <summary>
    /// Partner faction title of the barter deal currently tracked for offer-change flashes, or null when no deal is active.
    /// </summary>
    string? _trackedDealTitle;

    /// <summary>
    /// Last seen fingerprint of the active barter deal's offered money and assets on both sides.
    /// </summary>
    int _trackedOfferHash;

    /// <summary>
    /// Stopwatch timestamp when the current trade-change flash ends, or 0 when idle.
    /// </summary>
    long _flashUntil;

    /// <summary>
    /// Whether the standalone trade window is currently open.
    /// </summary>
    internal bool IsOpen => player.FaithfulScreens.IsOpen(ScreenId);

    /// <summary>
    /// The viewer's currently active exchange view (barter deal or shop counter), or null when none is active.
    /// </summary>
    internal ExchangeView? ActiveExchange => player.Session.CurrentSnapshot.Viewer.Exchange;

    /// <summary>
    /// The viewer's currently active player-to-player barter trade deal, or null when none (or only a shop counter) is active.
    /// </summary>
    internal ExchangeView? ActiveDeal => ActiveExchange is { Shop: false } deal ? deal : null;

    /// <summary>
    /// Whether the window is still waiting for the server's initial exchange view after <see cref="Open"/>.
    /// </summary>
    internal bool IsAwaiting => _awaitingExchange && ActiveExchange is null;

    /// <summary>
    /// Last screen-space bounds of the native Meitou barter window where a dragged inventory item can be dropped to offer it.
    /// </summary>
    internal UiRect LastDropBounds { get; set; }

    #endregion

    #region Opening, closing and sync

    /// <summary>
    /// Initiates a multiplayer barter deal (with <paramref name="other"/>) or opens a shop counter (<paramref name="site"/>) in the standalone
    /// trade window.
    /// </summary>
    internal void Open(int other, string site)
    {
        _panel.Reset();
        _awaitingExchange = true;
        _awaitingSince = Stopwatch.GetTimestamp();
        player.Say(new ExchangeCommand(other, site, 0, 0, 0, 0) { Tick = player.Session.CommandTick });
        player.FaithfulScreens.Open(ScreenId);
    }

    /// <summary>
    /// Opens the standalone trade window when an active exchange exists.
    /// </summary>
    internal void OpenWindow()
    {
        if (ActiveExchange is null) return;

        player.FaithfulScreens.Open(ScreenId);
    }

    /// <summary>
    /// Toggles the standalone trade window open or closed.
    /// </summary>
    internal void ToggleWindow()
    {
        if (IsOpen) CloseWindow();
        else OpenWindow();
    }

    /// <summary>
    /// Closes the standalone trade window. For shop counters, also tells the server to close the counter panel; for barter deals, keeps the
    /// deal open on the server so the HUD notification widget stays visible and can reopen it.
    /// </summary>
    internal void CloseWindow()
    {
        _awaitingExchange = false;
        if (ActiveExchange is { Shop: true } shop)
            player.Say(new ExchangeCommand(-1, "", shop.Revision, -1, 0, 0) { Tick = player.Session.CommandTick });

        player.FaithfulScreens.Close(ScreenId);
    }

    /// <summary>
    /// Reconciles the window open state with the latest snapshot: clears the pending open wait once data arrives, tracks live offer changes for
    /// the trade window flash, and closes the window once a deal or shop counter ends on the server.
    /// </summary>
    internal void Sync()
    {
        TrackDealFlash(ActiveDeal);

        if (ActiveExchange is not null)
        {
            _awaitingExchange = false;
            return;
        }

        if (_awaitingExchange)
        {
            double elapsed = (double)(Stopwatch.GetTimestamp() - _awaitingSince) / Stopwatch.Frequency;
            if (elapsed < AwaitTimeoutSeconds) return;

            _awaitingExchange = false;
        }

        if (IsOpen) player.FaithfulScreens.Close(ScreenId);
    }

    /// <summary>
    /// Whether the trade window or HUD banner is currently running a trade-change attention flash.
    /// </summary>
    internal bool IsFlashing => FlashIntensity() > 0f;

    /// <summary>
    /// Current attention flash intensity (<c>0..1</c>) for the active barter trade window and HUD banner after an offer change.
    /// </summary>
    internal float FlashIntensity()
    {
        if (_flashUntil == 0) return 0f;

        long remaining = _flashUntil - Stopwatch.GetTimestamp();
        if (remaining <= 0)
        {
            _flashUntil = 0;
            return 0f;
        }

        float t = Math.Clamp((float)((double)remaining / Stopwatch.Frequency / FlashDurationSeconds), 0f, 1f);
        float pulse = 0.55f + 0.45f * MathF.Abs(MathF.Sin(t * MathF.PI * 2f));
        return Math.Clamp(t * pulse, 0f, 1f);
    }

    /// <summary>
    /// Starts a brief flash whenever the active barter deal's offered items, characters, property, technologies or cats change on either side.
    /// </summary>
    void TrackDealFlash(ExchangeView? deal)
    {
        if (deal is null)
        {
            _trackedDealTitle = null;
            _trackedOfferHash = 0;
            _flashUntil = 0;
            return;
        }

        int hash = OfferFingerprint(deal);
        if (_trackedDealTitle == deal.Title && hash != _trackedOfferHash)
            _flashUntil = Stopwatch.GetTimestamp() + (long)(FlashDurationSeconds * Stopwatch.Frequency);

        _trackedDealTitle = deal.Title;
        _trackedOfferHash = hash;
    }

    /// <summary>
    /// Hashes the offered money and assets on both sides of <paramref name="deal"/>, ignoring acceptance toggles and unoffered left-column options.
    /// </summary>
    static int OfferFingerprint(ExchangeView deal)
    {
        var hash = new HashCode();
        hash.Add(deal.MyMoney);
        hash.Add(deal.OtherMoney);

        for (int i = 0; i < deal.Rows.Count; i++)
        {
            var row = deal.Rows[i];
            if (row.Kind is not (ExchangeRowKind.RemoveMember or ExchangeRowKind.RemoveItem or ExchangeRowKind.RemoveProperty
                or ExchangeRowKind.RemoveTech))
                continue;

            hash.Add(row.Kind);
            hash.Add(row.Label, StringComparer.Ordinal);
            hash.Add(row.Detail, StringComparer.Ordinal);
            hash.Add(row.Record, StringComparer.Ordinal);
            hash.Add(row.Button, StringComparer.Ordinal);
        }

        for (int i = 0; i < deal.Terms.Count; i++)
        {
            var term = deal.Terms[i];
            hash.Add(term.Kind);
            hash.Add(term.Label, StringComparer.Ordinal);
            hash.Add(term.Detail, StringComparer.Ordinal);
            hash.Add(term.Record, StringComparer.Ordinal);
        }

        return hash.ToHashCode();
    }

    /// <summary>
    /// If an active barter trade window is open under <paramref name="p"/>, sends an <see cref="ExchangeCommand.OfferHeld"/> command to add the
    /// player's held inventory item to the offer and returns true.
    /// </summary>
    internal bool TryDropHeldAt(Vector2 p)
    {
        if (!IsOpen || ActiveDeal is not { } deal) return false;
        if (!ContainsDrop(p)) return false;

        player.Say(new ExchangeCommand(-1, "", deal.Revision, 0, 0, 0) { Tick = player.Session.CommandTick, OfferHeld = true });
        return true;
    }

    /// <summary>
    /// Whether screen point <paramref name="p"/> lies inside the open barter window: the native Meitou window, or one of the Faithful layout's two
    /// columns (its only widgets named for it; every layout has a <c>Root</c>).
    /// </summary>
    bool ContainsDrop(Vector2 p)
    {
        if (LastDropBounds.Width > 0f && LastDropBounds.Height > 0f && LastDropBounds.Contains(p.X, p.Y)) return true;

        return player.ArrangeUi().Any(c => c.Name is "ExchangeLeftPanel" or "ExchangeRightPanel" && c.Bounds.Contains(p.X, p.Y));
    }

    #endregion

    #region Deal status

    /// <summary>
    /// Computes the live status descriptor for a barter trade deal <paramref name="deal"/> in the weathered Meitou/Kenshi palette.
    /// </summary>
    internal static ExchangeDealStatus DescribeDeal(ExchangeView deal)
    {
        if (deal.Ready && deal.OtherReady)
            return new(ExchangeDealPhase.Completing, Loc.Tr("Accepted"), new(0.659f, 0.718f, 0.455f, 1f), "#A8B774", false);

        if (!deal.Ready && deal.OtherReady)
            return new(ExchangeDealPhase.PartnerAccepted, Loc.Tr("{1} accepted", deal.Title), new(0.659f, 0.718f, 0.455f, 1f), "#A8B774", true);

        if (deal.Ready && !deal.OtherReady)
            return new(ExchangeDealPhase.WaitingForPartner, Loc.Tr("Waiting for {1}", deal.Title), new(0.851f, 0.765f, 0.596f, 1f), "#D9C398", false);

        if (HasAnyOffer(deal))
            return new(ExchangeDealPhase.Negotiating, Loc.Tr("Negotiating"), new(0.812f, 0.769f, 0.682f, 1f), "#CFC4AE", false);

        return new(ExchangeDealPhase.Offered, Loc.Tr("Trade offer"), new(0.839f, 0.659f, 0.431f, 1f), "#D6A86E", true);
    }

    /// <summary>
    /// Whether either side of <paramref name="deal"/> has offered cats or at least one character, item, or property.
    /// </summary>
    static bool HasAnyOffer(ExchangeView deal)
    {
        if (deal.MyMoney > 0 || deal.OtherMoney > 0 || deal.Terms.Count > 0) return true;

        for (int i = 0; i < deal.Rows.Count; i++)
        {
            if (deal.Rows[i].Kind is ExchangeRowKind.RemoveMember or ExchangeRowKind.RemoveItem or ExchangeRowKind.RemoveProperty
                or ExchangeRowKind.RemoveTech)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Compact summary of what the partner faction is currently offering (e.g. cats and term count), or empty when nothing is offered yet.
    /// </summary>
    internal static string IncomingSummary(ExchangeView deal)
    {
        bool hasMoney = deal.OtherMoney > 0;
        int terms = deal.Terms.Count;
        if (!hasMoney && terms == 0) return "";

        string cats = hasMoney ? "c." + deal.OtherMoney.ToString("N0", CultureInfo.InvariantCulture) : "";
        string items = terms > 0 ? terms.ToString(CultureInfo.InvariantCulture) + " " + Loc.Tr("Items") : "";
        if (hasMoney && terms > 0) return cats + ", " + items;

        return hasMoney ? cats : items;
    }

    #endregion

    #region Faithful window

    /// <summary>
    /// Faithful MyGUI layout for the standalone trade window: title, close button, and two side-by-side framed columns.
    /// </summary>
    internal static MyGuiLayout Layout() => Multiplayer.MultiplayerLayouts.Exchange();

    /// <summary>
    /// Binds the Faithful standalone trade window's title and close button.
    /// </summary>
    internal void BindScreen(UiBindings b)
    {
        var view = ActiveExchange;
        if (view is { Shop: false })
        {
            var status = DescribeDeal(view);
            b.Text[TitleLabel] = Loc.Tr("Trade") + ": " + view.Title + "  " + status.HexColour + status.Label;
            float flash = FlashIntensity();
            if (flash > 0.01f)
            {
                string tint = FlashTint(flash);
                b.Properties["Root"] = new Dictionary<string, string> { ["Colour"] = tint };
                b.Properties["RightFrame"] = new Dictionary<string, string> { ["Colour"] = tint };
            }
        }
        else if (view is { Shop: true })
        {
            b.Text[TitleLabel] = view.Title;
        }
        else
        {
            b.Text[TitleLabel] = Loc.Tr("Trade");
        }

        b.Text[CloseButton] = Loc.Tr("Close");
        b.Disabled.Remove(CloseButton);
        b.Actions[CloseButton] = ActionPrefix + "close";
    }

    /// <summary>
    /// Populates the Faithful standalone trade window's left and right columns from <see cref="ActiveExchange"/>.
    /// </summary>
    internal void AddScreenContent(List<UiControl> controls)
    {
        float row = 26f * player.UiScale;
        if (ActiveExchange is not { } view)
        {
            AddPanelLines(controls, LeftPanel, [new(Loc.Tr("Opening trade..."), "", PlayerInterface.GreyColour)], row);
            return;
        }

        AddPanelLines(controls, LeftPanel, _panel.Rows(view, ActionPrefix), row);
        AddPanelLines(controls, RightPanel, _panel.Terms(view, ActionPrefix), row);
    }

    /// <summary>
    /// Handles button actions inside the Faithful standalone trade window.
    /// </summary>
    internal void ScreenAction(MyGuiEvent e)
    {
        if (e.Widget == CloseButton || e.Action == ActionPrefix + "close")
        {
            CloseWindow();
            return;
        }

        if (!e.Action.StartsWith(ActionPrefix, StringComparison.Ordinal)) return;

        string[] parts = e.Action[ActionPrefix.Length..].Split(':');
        _panel.Press(parts);
    }

    /// <summary>
    /// Appends <paramref name="lines"/> into <paramref name="panelName"/> if it is present in <paramref name="controls"/>.
    /// </summary>
    void AddPanelLines(List<UiControl> controls, string panelName, List<PlayerInterface.HudLine> lines, float row)
    {
        if (controls.FirstOrDefault(c => c.Name == panelName) is not { } host || host.Bounds.Width <= 0 || host.Bounds.Height <= 0) return;

        player.AddLines(controls, panelName, lines, row, player.StandardPixels, top: 0.02f * host.Bounds.Height);
    }

    #endregion

    #region Faithful HUD notification widget

    /// <summary>
    /// Adds the Faithful HUD trade deal notification card whenever a barter trade deal is active, positioned at <paramref name="nextY"/> and
    /// advancing it so stacked banners never overlap.
    /// </summary>
    internal void AddBanner(List<UiControl> controls, ref float nextY)
    {
        if (ActiveDeal is not { } deal) return;

        _bannerLayout ??= MyGuiTemplates.Expand(Multiplayer.MultiplayerLayouts.TradeOfferBanner(), player.UiResources);
        var status = DescribeDeal(deal);
        var b = new UiBindings();
        if (_bannerLayout.Find(BannerRoot) is { } root) b.RelativePositions[root] = root.Position with { Y = nextY };
        b.Text[BannerTitle] = Loc.Tr("Trade") + ": " + deal.Title;
        b.Text[BannerStatus] = status.HexColour + status.Label;
        b.Text[BannerOpenButton] = IsOpen ? Loc.Tr("Hide") : Loc.Tr("Open");
        b.Properties[BannerTitle] = new Dictionary<string, string> { ["NeedMouse"] = "false" };
        b.Properties[BannerStatus] = new Dictionary<string, string> { ["NeedMouse"] = "false" };
        b.Properties[BannerRoot] = new Dictionary<string, string>
        {
            ["Colour"] = FlashIntensity() is float flash and > 0.01f ? FlashTint(flash) : BannerTint(status.Colour),
        };

        var arranged = MyGuiPresentation.Arrange(_bannerLayout, player.Width, player.Height, b, player.UiResources.Layers);
        controls.AddRange(arranged.Select(c => c with { Pickable = c.Name is BannerRoot or BannerOpenButton }));
        if (_bannerLayout.Find(BannerRoot) is { } placed) nextY += placed.Position.Height + CarryOfferBanner.FaithfulBannerGap;
    }

    /// <summary>
    /// Handles a click on the Faithful HUD trade notification's Open/Hide button; returns true when consumed.
    /// </summary>
    internal bool TryClickBanner(UiControl c)
    {
        if (c.Name != BannerOpenButton || ActiveDeal is null) return false;

        player.InterfaceSounds.Sound("General_Click");
        ToggleWindow();
        return true;
    }

    /// <summary>
    /// Subtle panel tint toward <paramref name="accent"/> formatted as MyGUI <c>"r g b"</c>.
    /// </summary>
    static string BannerTint(Vector4 accent)
    {
        var tinted = Vector4.Lerp(Vector4.One, accent, 0.28f);
        return FormattableString.Invariant($"{tinted.X:0.###} {tinted.Y:0.###} {tinted.Z:0.###}");
    }

    /// <summary>
    /// Panel flash tint for the Faithful trade window and banner at normalized intensity <paramref name="flash"/>.
    /// </summary>
    static string FlashTint(float flash)
    {
        var tinted = Vector4.Lerp(Vector4.One, FlashColour, 0.55f * flash);
        return FormattableString.Invariant($"{tinted.X:0.###} {tinted.Y:0.###} {tinted.Z:0.###}");
    }

    #endregion
}
