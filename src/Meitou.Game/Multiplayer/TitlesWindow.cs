using System.Globalization;
using System.Text;
using Meitou.Data.Ui;
using Meitou.Game.Title;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Progression;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Chat titles dialog (<c>/titles</c> / <c>/title</c>): shows only currently available titles and active-title controls above the
/// unlock requirements with finished steps distinguished from unfinished ones. Both HUD styles share the same rules and confirmations.
/// </summary>
sealed class TitlesWindow(PlayerInterface player)
{
    #region Types & constants

    /// <summary>
    /// Faithful screen id for the modal titles dialog.
    /// </summary>
    internal const string Screen = "titles";

    /// <summary>
    /// Maximum number of selectable title buttons in the Faithful layout (all five badges).
    /// </summary>
    internal const int MaxOptions = 5;

    /// <summary>
    /// Number of selectable name colors for faction titles.
    /// </summary>
    internal const int ColorCount = 6;

    /// <summary>
    /// CPU Unit record id in the base game.
    /// </summary>
    const string CpuRecord = "43394-changes_otto.mod";

    /// <summary>
    /// How long a client-side optimistic toggle stays visible before falling back to the live server snapshot (covers the 1 s UTC tick plus RTT).
    /// </summary>
    const long PredictionTimeoutMs = 3000;

    /// <summary>
    /// Optimistic toggle state overlaid on top of the live server snapshot until the server catches up or times out.
    /// </summary>
    readonly record struct PendingToggle(int Badge, int Leased, int Ink, bool Renew, string CustomTitle, string CustomColor, long UntilMs);

    /// <summary>
    /// One selectable title currently available to wear or rent.
    /// </summary>
    internal readonly record struct TitleOption(int Badge, string Label, string Detail, bool Active, bool Granted, bool Leased, string? InkColor,
        string CustomName = "");

    /// <summary>
    /// One requirement line under a faction title, marked done or remaining, with optional info tooltip, status counter or action button.
    /// </summary>
    internal readonly record struct RequirementStep(string Text, bool Done, bool CanDonate = false, string? Tooltip = null, string? Status = null,
        int DeliverBadge = 0);

    /// <summary>
    /// All requirements for one unlockable faction title.
    /// </summary>
    internal readonly record struct TitleRequirement(int Badge, string Rate, bool AllDone, IReadOnlyList<RequirementStep> Steps);

    /// <summary>
    /// Target bound to each visible Faithful option button on the last frame (<c>Badge == -1</c> advances the page).
    /// </summary>
    readonly Dictionary<string, (int Badge, string CustomName)> _optionButtons = [];

    /// <summary>
    /// Current zero-based page of available titles in the Faithful layout when more than <see cref="MaxOptions"/> exist.
    /// </summary>
    int _faithfulPage;

    /// <summary>
    /// Optimistic overlay for free toggles while awaiting the once-per-second server snapshot.
    /// </summary>
    PendingToggle? _pending;

    /// <summary>
    /// Whether the dialog is currently open.
    /// </summary>
    internal bool IsOpen => player.FaithfulScreens.IsOpen(Screen);

    /// <summary>
    /// Unpredicted progression snapshot published by the server, or null when unavailable.
    /// </summary>
    ProgressionView? ServerView => player.Viewer.Projects is { Titles: true } view ? view : null;

    /// <summary>
    /// Live progression snapshot, overlaid with any unexpired optimistic free-toggle state until the server matches it.
    /// </summary>
    internal ProgressionView? View
    {
        get
        {
            var server = ServerView;
            if (server is null)
            {
                _pending = null;
                return null;
            }

            if (_pending is not { } pending) return server;

            bool matched = server.Badge == pending.Badge && server.Leased == pending.Leased
                && server.Ink == pending.Ink && server.Renew == pending.Renew
                && string.Equals(server.CustomTitle, pending.CustomTitle, StringComparison.OrdinalIgnoreCase);
            if (matched || Environment.TickCount64 >= pending.UntilMs)
            {
                _pending = null;
                return server;
            }

            return server with
            {
                Badge = pending.Badge,
                Leased = pending.Leased,
                Ink = pending.Ink,
                Renew = pending.Renew,
                CustomTitle = pending.CustomTitle,
                CustomColor = pending.CustomColor,
            };
        }
    }

    #endregion

    #region Shared formatting

    /// <summary>
    /// Days advance on the server clock. Show the absolute expiry even if the client clock differs.
    /// </summary>
    internal static string Deadline(long seconds) =>
        DateTimeOffset.FromUnixTimeSeconds(seconds).ToLocalTime().ToString("g", CultureInfo.CurrentCulture);

    /// <summary>
    /// The picker and hover text use the same localized names.
    /// </summary>
    internal static string Name(int badge) => badge switch
    {
        ChatBadge.Inquisitor => Loc.Tr("Inquisitor"),
        ChatBadge.Noble => Loc.Tr("Noble"),
        ChatBadge.Unbroken => Loc.Tr("Unbroken"),
        ChatBadge.Veteran => Loc.Tr("Veteran"),
        ChatBadge.Distinguished => Loc.Tr("Distinguished Veteran"),
        _ => "",
    };

    /// <summary>
    /// Group large amounts using the player's number format.
    /// </summary>
    internal static string Number(long amount) => amount.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>
    /// Stable Faithful button id for an available title slot.
    /// </summary>
    internal static string OptionButton(int index) => "TitleOption" + index;

    /// <summary>
    /// Stable Faithful button id for a name-color swatch.
    /// </summary>
    internal static string ColorButton(int index) => "TitleColor" + index;

    /// <summary>
    /// Stable Faithful button id for one faction title's leader-delivery button.
    /// </summary>
    internal static string DeliverButton(int badge) => "TitleDeliver" + badge;

    /// <summary>
    /// Clears any active optimistic toggle overlay.
    /// </summary>
    void ClearPrediction() => _pending = null;

    /// <summary>
    /// Stores a short-lived optimistic overlay for a zero-cost toggle.
    /// </summary>
    void Predict(int badge, int leased, int ink, bool renew, string customTitle = "", string customColor = "") =>
        _pending = new(badge, leased, ink, renew, customTitle, customColor, Environment.TickCount64 + PredictionTimeoutMs);

    #endregion

    #region Lifecycle

    /// <summary>
    /// Opens the dialog when the running server has titles enabled, otherwise notifies chat.
    /// </summary>
    internal void Open()
    {
        if (ServerView is null)
        {
            player.Chat.Log.Notice(Loc.Tr("Disabled"));
            return;
        }

        player.FaithfulScreens.Open(Screen);
        player.UpdateMenuPause();
    }

    /// <summary>
    /// Closes the dialog and updates menu pause state.
    /// </summary>
    internal void Close()
    {
        if (!IsOpen) return;

        _optionButtons.Clear();
        _faithfulPage = 0;
        ClearPrediction();
        player.FaithfulScreens.Close(Screen);
        player.UpdateMenuPause();
    }

    /// <summary>
    /// Closes the dialog if the server disables titles or the connection ends.
    /// </summary>
    internal void Poll()
    {
        if (IsOpen && ServerView is null) Close();
    }

    #endregion

    #region Options & requirements

    /// <summary>
    /// Returns only titles the player can currently wear or rent.
    /// </summary>
    internal IReadOnlyList<TitleOption> AvailableOptions(ProgressionView view)
    {
        var list = new List<TitleOption>(MaxOptions);
        foreach (int badge in ChatBadge.All)
        {
            bool granted = ChatBadge.HasAward(view.Awards, badge);
            bool leased = !ChatBadge.IsAward(badge) && view.Terms.End(badge) > 0;
            bool unlocked = badge switch
            {
                ChatBadge.Inquisitor => view.Pure && TitleProofs.Has(view.Proofs, TitleProofs.InquisitorBounty),
                ChatBadge.Noble => view.Donations >= 10 && TitleProofs.Has(view.Proofs, TitleProofs.NobleBounty),
                ChatBadge.Unbroken => view.Defended
                    && TitleProofs.Has(view.Proofs, TitleProofs.UnbrokenBounty)
                    && TitleProofs.Has(view.Proofs, TitleProofs.UnbrokenPhoenix)
                    && TitleProofs.Has(view.Proofs, TitleProofs.UnbrokenTengu),
                _ => false,
            };
            if (!granted && !leased && !unlocked) continue;

            bool active = view.Badge == badge;
            string detail = OptionDetail(view, badge, active, granted, leased);
            string? ink = ChatBadge.IsAward(badge) ? ChatInk.BadgeInk((byte)badge)
                : active ? ChatInk.BadgeInk(view.Style)
                : null;
            list.Add(new(badge, ChatInk.Insignia(badge) + Name(badge), detail, active, granted, leased, ink));
        }

        foreach (var custom in view.CustomTitles)
        {
            bool active = view.Badge == ChatBadge.Custom
                && string.Equals(view.CustomTitle, custom.Name, StringComparison.OrdinalIgnoreCase);
            string detail = active ? Loc.Tr("Active") : Loc.Tr("Available");
            string? ink = ChatInk.HexToMyGui(custom.Color);
            list.Add(new(ChatBadge.Custom, custom.Name, detail, active, true, false, ink, custom.Name));
        }

        return list;
    }

    /// <summary>
    /// Returns the three unlockable faction titles and each requirement's completion state, tooltips and action flags.
    /// </summary>
    internal IReadOnlyList<TitleRequirement> Requirements(ProgressionView view)
    {
        string threshold = Number(ProgressionView.BountyThreshold);
        string cpuName = Localisation.ShownText.Record(CpuRecord, "CPU Unit");

        bool inqGranted = ChatBadge.HasAward(view.Awards, ChatBadge.Inquisitor);
        bool inqPure = inqGranted || view.Pure;
        bool inqCpu = inqGranted || view.Cpu;
        bool inqBounty = inqGranted || TitleProofs.Has(view.Proofs, TitleProofs.InquisitorBounty);

        bool nobleGranted = ChatBadge.HasAward(view.Awards, ChatBadge.Noble);
        bool nobleDonated = nobleGranted || view.Donations >= 10;
        bool nobleBounty = nobleGranted || TitleProofs.Has(view.Proofs, TitleProofs.NobleBounty);
        bool nobleCharter = nobleGranted || view.Noble;

        bool unbrokenGranted = ChatBadge.HasAward(view.Awards, ChatBadge.Unbroken);
        bool unbrokenDefended = unbrokenGranted || view.Defended;
        bool unbrokenBounty = unbrokenGranted || TitleProofs.Has(view.Proofs, TitleProofs.UnbrokenBounty);
        bool phoenixDone = unbrokenGranted || TitleProofs.Has(view.Proofs, TitleProofs.UnbrokenPhoenix);
        bool tenguDone = unbrokenGranted || TitleProofs.Has(view.Proofs, TitleProofs.UnbrokenTengu);
        bool unbrokenLeaders = phoenixDone && tenguDone;
        int leadersCount = (phoenixDone ? 1 : 0) + (tenguDone ? 1 : 0);

        string phoenixLine = phoenixDone
            ? Loc.Tr("High Lord Phoenix: Delivered")
            : Loc.Tr("High Lord Phoenix: Pending");
        string tenguLine = tenguDone
            ? Loc.Tr("Emperor Tengu: Delivered")
            : Loc.Tr("Emperor Tengu: Pending");
        string leadersTip = phoenixLine + "\n" + tenguLine + "\n"
            + Loc.Tr("Carry each leader alive near Esata the Stone Golem and click Deliver.");

        return
        [
            new(ChatBadge.Inquisitor, Rate(ChatBadge.Inquisitor), inqPure && inqCpu && inqBounty,
            [
                new(Loc.Tr("Holy Nation +50. Humans only, no fitted prosthetics in the clan."), inqPure,
                    Tooltip: Loc.Tr("Every living humanoid clan member must be Greenlander or Scorchlander with no fitted robotic limbs.")),
                new(Loc.Tr("Have 1x {1} in inventory when renting", cpuName), inqCpu,
                    Tooltip: Loc.Tr("Keep 1x {1} unlocked in the selected character's main inventory or worn backpack (not inside a nested container) when confirming the rental. No NPC delivery needed.", cpuName)),
                new(Loc.Tr("Deliver a bounty over {1} Cats to High Lord Phoenix.", threshold), inqBounty,
                    Tooltip: Loc.Tr("Carry a captive with an unclaimed Holy Nation bounty paying over {1} Cats (dead bounties pay half) near High Lord Phoenix and click Deliver.", threshold),
                    DeliverBadge: inqBounty ? 0 : ChatBadge.Inquisitor),
            ]),
            new(ChatBadge.Noble, Rate(ChatBadge.Noble), nobleDonated && nobleBounty && nobleCharter,
            [
                new(Loc.Tr("Give {1}/10 recruits to the Slave Traders.", view.Donations), nobleDonated, CanDonate: !nobleDonated,
                    Tooltip: Loc.Tr("Select a recruit standing near a Slave Trader with another free clan member present and click Donate recruit.")),
                new(Loc.Tr("Deliver a bounty over {1} Cats to Emperor Tengu.", threshold), nobleBounty,
                    Tooltip: Loc.Tr("Carry a captive with an unclaimed United Cities bounty paying over {1} Cats (dead bounties pay half) near Emperor Tengu and click Deliver.", threshold),
                    DeliverBadge: nobleBounty ? 0 : ChatBadge.Noble),
                new(Loc.Tr("One-time charter: {1} Cats", Number(ProgressionView.Charter)), nobleCharter),
            ]),
            new(ChatBadge.Unbroken, Rate(ChatBadge.Unbroken), unbrokenDefended && unbrokenBounty && unbrokenLeaders,
            [
                new(Loc.Tr("Survive a victorious defense of your outpost."), unbrokenDefended,
                    Tooltip: Loc.Tr("A hostile raid targeting your outpost must reach it, fight players, and end in defeat while a living controlled character of yours is inside the outpost in combat or within 2 minutes of combat. Retreats and timeouts do not count.")),
                new(Loc.Tr("Deliver a bounty over {1} Cats to Esata the Stone Golem.", threshold), unbrokenBounty,
                    Tooltip: Loc.Tr("Carry a captive with an unclaimed Shek Kingdom bounty paying over {1} Cats (dead bounties pay half) near Esata the Stone Golem and click Deliver. Delivering High Lord Phoenix alive also counts.", threshold),
                    DeliverBadge: unbrokenBounty ? 0 : ChatBadge.Unbroken),
                new(Loc.Tr("Bring High Lord Phoenix and Emperor Tengu alive to Esata."), unbrokenLeaders,
                    Tooltip: leadersTip,
                    Status: unbrokenLeaders ? null : leadersCount + "/2",
                    DeliverBadge: unbrokenBounty && !unbrokenLeaders ? ChatBadge.Unbroken : 0),
            ]),
        ];
    }

    /// <summary>
    /// Whether the currently active title is a faction badge that supports custom name colors.
    /// </summary>
    internal static bool HasColorChoice(ProgressionView view) => view.Leased != 0 && !ChatBadge.IsAward(view.Leased);

    /// <summary>
    /// Whether the currently active title is a paid faction rental that supports daily renewal.
    /// </summary>
    internal static bool HasRenewal(ProgressionView view) => HasColorChoice(view) && !ChatBadge.HasAward(view.Awards, view.Leased);

    /// <summary>
    /// Currently selected character eligible for a Slave Trader donation prompt, or null.
    /// </summary>
    internal CharacterSnapshot? SelectedRecruit() => player.Selected().FirstOrDefault();

    /// <summary>
    /// Currently selected character who is carrying someone (for leader bounty/prisoner delivery), or null.
    /// </summary>
    internal CharacterSnapshot? SelectedCarrier() => player.Selected().FirstOrDefault(c => !c.Carrying.IsNone);

    /// <summary>
    /// Formats a daily title rental cost in cats per real day.
    /// </summary>
    static string FormatRate(long amount) => Loc.Tr("{1} Cats / real day", Number(amount));

    /// <summary>
    /// Rental rate text for one faction title.
    /// </summary>
    static string Rate(int badge) => FormatRate(ProgressionView.Rent(badge));

    /// <summary>
    /// Right-aligned status or price label for one available title row.
    /// </summary>
    static string OptionDetail(ProgressionView view, int badge, bool active, bool granted, bool leased)
    {
        if (active) return leased && !granted ? Loc.Tr("Active") + "  ·  " + Deadline(view.Terms.End(badge)) : Loc.Tr("Active");
        if (granted) return Loc.Tr("Available");
        if (leased) return Deadline(view.Terms.End(badge));

        int cost = ProgressionView.Rent(badge) + (badge == ChatBadge.Noble && !view.Noble ? ProgressionView.Charter : 0);
        string detail = FormatRate(cost);
        if (badge == ChatBadge.Inquisitor && !view.Cpu)
            detail += "  +  " + Localisation.ShownText.Record(CpuRecord, "CPU Unit");

        return detail;
    }

    #endregion

    #region Actions

    /// <summary>
    /// Wears an awarded, custom or already leased badge immediately, or opens a payment confirmation for a new 24-hour lease.
    /// </summary>
    internal void SelectBadge(int badge, string customName = "")
    {
        if (View is not { } view) return;

        if (badge == ChatBadge.Custom)
        {
            var custom = view.CustomTitles.FirstOrDefault(t => string.Equals(t.Name, customName, StringComparison.OrdinalIgnoreCase));
            if (custom is null) return;

            Send(view, ProjectAction.Wear, ChatBadge.Custom, item: custom.Name);
            Predict(ChatBadge.Custom, ChatBadge.Custom, view.Ink, false, custom.Name, custom.Color);
            return;
        }

        bool granted = ChatBadge.HasAward(view.Awards, badge);
        if (granted || view.Terms.End(badge) > 0)
        {
            Send(view, ProjectAction.Wear, badge);
            int nextInk = granted && view.Ink == 0 && !ChatBadge.IsAward(badge) ? badge : view.Ink;
            bool nextRenew = !granted && badge == view.Leased && view.Renew;
            Predict(badge, badge, nextInk, nextRenew);
            return;
        }

        if (ServerView is not { } server) return;
        string threshold = Number(ProgressionView.BountyThreshold);
        if (badge == ChatBadge.Noble)
        {
            if (server.Donations < 10)
            {
                DonateRecruit();
                return;
            }

            if (!TitleProofs.Has(server.Proofs, TitleProofs.NobleBounty))
            {
                player.Chat.Log.Notice(Loc.Tr("Deliver a bounty over {1} Cats to Emperor Tengu.", threshold));
                return;
            }
        }

        if (badge == ChatBadge.Unbroken)
        {
            if (!server.Defended)
            {
                player.Chat.Log.Notice(Loc.Tr("Survive a victorious defense of your outpost."));
                return;
            }

            if (!TitleProofs.Has(server.Proofs, TitleProofs.UnbrokenBounty))
            {
                player.Chat.Log.Notice(Loc.Tr("Deliver a bounty over {1} Cats to Esata the Stone Golem.", threshold));
                return;
            }

            if (!TitleProofs.Has(server.Proofs, TitleProofs.UnbrokenPhoenix)
                || !TitleProofs.Has(server.Proofs, TitleProofs.UnbrokenTengu))
            {
                player.Chat.Log.Notice(Loc.Tr("Bring High Lord Phoenix and Emperor Tengu alive to Esata."));
                return;
            }
        }

        string extra = "";
        if (badge == ChatBadge.Inquisitor)
        {
            extra = Loc.Tr("Holy Nation +50. Humans only, no fitted prosthetics in the clan.");
            if (!server.Pure)
            {
                player.Chat.Log.Notice(extra);
                return;
            }

            if (!TitleProofs.Has(server.Proofs, TitleProofs.InquisitorBounty))
            {
                player.Chat.Log.Notice(Loc.Tr("Deliver a bounty over {1} Cats to High Lord Phoenix.", threshold));
                return;
            }

            if (!server.Cpu) extra += "  +  " + Localisation.ShownText.Record(CpuRecord, "CPU Unit");
        }

        int cost = ProgressionView.Rent(badge) + (badge == ChatBadge.Noble && !server.Noble ? ProgressionView.Charter : 0);
        Confirm(server, Name(badge) + "  ·  " + FormatRate(cost) + "  " + extra, ProjectAction.Wear, badge);
    }

    /// <summary>
    /// Changes the active faction badge's name color without a new charge.
    /// </summary>
    internal void SelectInk(int ink)
    {
        if (View is not { } view || !HasColorChoice(view)) return;

        Send(view, ProjectAction.Ink, ink);
        Predict(view.Badge, view.Leased, ink, view.Renew);
    }

    /// <summary>
    /// Hides the active badge without forfeiting paid rental time.
    /// </summary>
    internal void HideBadge()
    {
        if (View is not { Leased: not 0 } view) return;

        Send(view, ProjectAction.Wear, 0);
        Predict(0, view.Leased, view.Ink, false, view.CustomTitle, view.CustomColor);
    }

    /// <summary>
    /// Explicit opt-in for daily renewal; opt-out takes effect immediately.
    /// </summary>
    internal void ToggleRenew()
    {
        if (View is not { } view || !HasRenewal(view)) return;

        if (view.Renew)
        {
            Send(view, ProjectAction.Renew, 0);
            Predict(view.Badge, view.Leased, view.Ink, false);
            return;
        }

        if (ServerView is { } server)
            Confirm(server, Loc.Tr("Daily renewal") + "  ·  " + Rate(server.Leased), ProjectAction.Renew, 1);
    }

    /// <summary>
    /// Confirms an irreversible Slave Trader recruit transfer by name.
    /// </summary>
    internal void DonateRecruit()
    {
        if (ServerView is not { } view || view.Donations >= 10) return;
        if (SelectedRecruit() is not { } recruit) return;

        string warning = Loc.Tr("Give {1} to the Slave Traders for free? Bring another recruit and stand near a slave trader.", recruit.Name);
        Confirm(view, warning + "  (" + view.Donations + "/10)", ProjectAction.Donate, 0);
    }

    /// <summary>
    /// Confirms handing a carried bounty or alive faction leader to the target title's faction leader.
    /// </summary>
    internal void DeliverToLeader(int badge)
    {
        if (ServerView is not { } view || badge is < 1 or > 3) return;
        if (SelectedCarrier() is not { } carrier) return;

        string leader = badge switch
        {
            ChatBadge.Inquisitor => Loc.Tr("High Lord Phoenix"),
            ChatBadge.Noble => Loc.Tr("Emperor Tengu"),
            ChatBadge.Unbroken => Loc.Tr("Esata the Stone Golem"),
            _ => "",
        };
        string body = Loc.Tr("Hand over the captive carried by {1} to {2}?", carrier.Name, leader);
        Confirm(view, body, ProjectAction.Deliver, badge, carrier.Id);
    }

    /// <summary>
    /// Freezes the selected character before the confirmation modal opens.
    /// </summary>
    void Confirm(ProgressionView view, string body, ProjectAction action, int value, CharacterId actorOverride = default)
    {
        var actor = actorOverride.IsNone ? (SelectedRecruit()?.Id ?? CharacterId.None) : actorOverride;
        player.Confirm(Loc.Tr("Titles"), body, () => Send(view, action, value, actor));
    }

    /// <summary>
    /// Sends the seat command with the quoted deadline so a stale dialog cannot double-charge.
    /// </summary>
    void Send(ProgressionView view, ProjectAction action, int value, CharacterId actor = default, string item = "")
    {
        long quote = action == ProjectAction.Wear && value > 0 ? view.Terms.End(value) : view.Until;
        player.Say(new ProjectOrder(action, value, view.Leased, item, actor, quote) { Tick = player.Session.CommandTick });
    }

    #endregion

    #region Faithful UI

    /// <summary>
    /// Dispatches clicks from the Faithful MyGUI layout.
    /// </summary>
    internal void Action(MyGuiEvent e)
    {
        if (e.Widget == "CloseButton") Close();
        else if (e.Widget == "TitleHide") HideBadge();
        else if (e.Widget == "TitleRenew") ToggleRenew();
        else if (e.Widget == "TitleDonate") DonateRecruit();
        else if (e.Widget.StartsWith("TitleDeliver", StringComparison.Ordinal)
            && int.TryParse(e.Widget["TitleDeliver".Length..], CultureInfo.InvariantCulture, out int badge)
            && badge is >= 1 and <= 3)
            DeliverToLeader(badge);
        else if (_optionButtons.TryGetValue(e.Widget, out var opt))
        {
            if (opt.Badge < 0) _faithfulPage++;
            else SelectBadge(opt.Badge, opt.CustomName);
        }
        else if (e.Widget.StartsWith("TitleColor", StringComparison.Ordinal)
            && int.TryParse(e.Widget["TitleColor".Length..], CultureInfo.InvariantCulture, out int ink)
            && ink is >= 0 and < ColorCount)
            SelectInk(ink);
    }

    /// <summary>
    /// Populates the Faithful MyGUI layout from the live server view.
    /// </summary>
    internal void Bind(UiBindings b)
    {
        _optionButtons.Clear();
        b.Text["lbTitle"] = Loc.Tr("Titles");
        b.Text["CloseButton"] = Loc.Tr("Close");
        FrontendScreens.Enable(b, "CloseButton");
        if (View is not { } view) return;

        BindAvailable(b, view);
        BindControls(b, view);
        BindRequirements(b, view);
    }

    /// <summary>
    /// Binds only the currently available title buttons or the empty notice.
    /// </summary>
    void BindAvailable(UiBindings b, ProgressionView view)
    {
        b.Text["TitlesAvailableHeading"] = Loc.Tr("Available");
        var options = AvailableOptions(view);
        if (options.Count == 0) b.Text["TitlesEmpty"] = Loc.Tr("No titles available yet.");
        else b.Hidden.Add("TitlesEmpty");

        bool paged = options.Count > MaxOptions;
        int pageSize = paged ? MaxOptions - 1 : MaxOptions;
        int pages = paged ? (options.Count + pageSize - 1) / pageSize : 1;
        _faithfulPage %= pages;
        int start = _faithfulPage * pageSize;

        for (int i = 0; i < MaxOptions; i++)
        {
            string key = OptionButton(i);
            if (paged && i == MaxOptions - 1)
            {
                b.Text[key] = Loc.Tr("Next") + " (" + (_faithfulPage + 1) + "/" + pages + ")";
                FrontendScreens.Enable(b, key);
                _optionButtons[key] = (-1, "");
                continue;
            }

            int idx = start + i;
            if (idx >= options.Count)
            {
                b.Hidden.Add(key);
                continue;
            }

            var opt = options[idx];
            string caption = opt.Label + "  -  " + opt.Detail;
            b.Text[key] = opt.InkColor is { } ink ? PlayerInterface.Tag(ink) + MyGuiColours.Literal(caption) : caption;
            FrontendScreens.Enable(b, key);
            _optionButtons[key] = (opt.Badge, opt.CustomName);
        }
    }

    /// <summary>
    /// Binds active-title color swatches, daily renewal and hide controls.
    /// </summary>
    static void BindControls(UiBindings b, ProgressionView view)
    {
        bool colors = HasColorChoice(view);
        if (colors) b.Text["TitlesColorLabel"] = Loc.Tr("Name color");
        else b.Hidden.Add("TitlesColorLabel");

        for (int i = 0; i < ColorCount; i++)
        {
            string key = ColorButton(i);
            if (!colors)
            {
                b.Hidden.Add(key);
                continue;
            }

            string ink = ChatInk.BadgeInk(ChatBadge.Style(view.Leased, i));
            string mark = view.Ink == i ? " *" : "";
            b.Text[key] = PlayerInterface.Tag(ink) + MyGuiColours.Literal(ChatInk.Insignia(view.Leased).Trim() + mark);
            FrontendScreens.Enable(b, key);
        }

        if (HasRenewal(view))
        {
            b.Text["TitleRenew"] = Loc.Tr("Daily renewal") + "  ·  " + (view.Renew ? Loc.Tr("On") : Loc.Tr("Off"));
            FrontendScreens.Enable(b, "TitleRenew");
        }
        else b.Hidden.Add("TitleRenew");

        if (view.Leased != 0)
        {
            b.Text["TitleHide"] = Loc.Tr("Hide badge");
            FrontendScreens.Enable(b, "TitleHide");
        }
        else b.Hidden.Add("TitleHide");
    }

    /// <summary>
    /// Binds the requirements block below the options, coloring finished steps green and unfinished ones neutral, plus action buttons.
    /// </summary>
    void BindRequirements(UiBindings b, ProgressionView view)
    {
        b.Text["TitlesReqHeading"] = Loc.Tr("Requirements");
        string doneTag = PlayerInterface.Tag("0.66 0.72 0.45");
        string todoTag = PlayerInterface.Tag(PlayerInterface.MainColour);
        string headTag = PlayerInterface.Tag("0.851 0.808 0.722");

        var sb = new StringBuilder();
        bool showDonate = false;
        var deliverNeeded = new HashSet<int>();
        foreach (var req in Requirements(view))
        {
            if (sb.Length > 0) sb.Append('\n');
            string status = req.AllDone ? doneTag + "[x] " + Loc.Tr("Completed") : todoTag + req.Rate;
            sb.Append(headTag).Append(MyGuiColours.Literal(ChatInk.Insignia(req.Badge) + Name(req.Badge))).Append("  -  ").Append(status).Append('\n');
            foreach (var step in req.Steps)
            {
                if (step.CanDonate) showDonate = true;
                if (step.DeliverBadge != 0) deliverNeeded.Add(step.DeliverBadge);
                string tag = step.Done ? doneTag : todoTag;
                string bullet = step.Done ? "  [x] " : "  [ ] ";
                string suffix = step.Status is { Length: > 0 } st ? " (" + st + ")" : "";
                sb.Append(tag).Append(MyGuiColours.Literal(bullet + step.Text + suffix)).Append('\n');
            }
        }

        b.Text["TitlesRequirements"] = sb.ToString().TrimEnd();
        if (showDonate)
        {
            b.Text["TitleDonate"] = Loc.Tr("Donate recruit");
            if (SelectedRecruit() is not null) FrontendScreens.Enable(b, "TitleDonate");
            else b.Disabled.Add("TitleDonate");
        }
        else b.Hidden.Add("TitleDonate");

        bool hasCarrier = SelectedCarrier() is not null;
        for (int badge = 1; badge <= 3; badge++)
        {
            string key = DeliverButton(badge);
            if (!deliverNeeded.Contains(badge))
            {
                b.Hidden.Add(key);
                continue;
            }

            b.Text[key] = Loc.Tr("Deliver") + " (" + Name(badge) + ")";
            if (hasCarrier) FrontendScreens.Enable(b, key);
            else b.Disabled.Add(key);
        }
    }

    #endregion
}
