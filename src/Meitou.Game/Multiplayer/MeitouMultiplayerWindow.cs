using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Ui;
using Meitou.Game.Title;
using Meitou.Game.Ui.Kit;
using Meitou.Online;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The Multiplayer window in the Meitou UI (docs/meitou-ui.md): the state and actions of <see cref="MultiplayerDialog"/> drawn on
/// <see cref="KitCanvas"/> as a floating rust plate that fades and glides in, with the Join and Host pages on a segmented switch (the page fades
/// and slides across when it changes). Join shows the public server browser with favorites, last-joined times, sortable headers and a
/// Join IP prompt; Host shows the games to host, the server rules and the server's settings. Its boxes' texts live in the dialog's screen, so
/// both UIs read the same ones.
/// </summary>
internal sealed class MeitouMultiplayerWindow
{
    #region Constants and state

    /// <summary>
    /// Logical window dimensions (the title dialogs' 16:9 unit density, <see cref="MeitouDialogWidgets.ComputeScale"/>).
    /// </summary>
    const float LogicalWidth = 1080f, LogicalHeight = 740f;

    /// <summary>
    /// Layout proportions in logical pixels.
    /// </summary>
    const float HeaderHeight = 42f, FooterHeight = 48f, Pad = 14f, LeftWidth = 440f, ColumnGap = 16f, LabelHeight = 18f, FieldHeight = 30f;

    /// <summary>
    /// Open/close timings (seconds), the open's glide and the page change's slide (logical pixels), as the title dialogs'.
    /// </summary>
    const float OpenDuration = 0.22f, CloseDuration = 0.13f, OpenSlidePx = 28f, PageDuration = 0.18f, PageSlidePx = 18f;

    /// <summary>
    /// Stable widget ids for <see cref="KitInput"/>.
    /// </summary>
    static readonly ulong IdClose = KitMotion.Id(0x8C00u), IdPages = KitMotion.Id(0x8C01u), IdGames = KitMotion.Id(0x8C02u),
        IdStart = KitMotion.Id(0x8C03u), IdPort = KitMotion.Id(0x8C04u), IdMode = KitMotion.Id(0x8C05u), IdTransport = KitMotion.Id(0x8C06u),
        IdPassword = KitMotion.Id(0x8C07u), IdJoinIp = KitMotion.Id(0x8C08u), IdName = KitMotion.Id(0x8C0Au),
        IdCancel = KitMotion.Id(0x8C0Bu), IdGo = KitMotion.Id(0x8C0Cu), IdMaxPlayers = KitMotion.Id(0x8C0Du),
        IdCharsPerPlayer = KitMotion.Id(0x8C0Eu), IdCoopFactionSize = KitMotion.Id(0x8C0Fu), IdCoopSquadSize = KitMotion.Id(0x8C30u),
        IdCoopMaxSquads = KitMotion.Id(0x8C31u), IdRules = KitMotion.Id(0x8C32u), IdRuleSearch = KitMotion.Id(0x8C33u),
        IdRuleSearchClear = KitMotion.Id(0x8C34u), IdPublic = KitMotion.Id(0x8C35u), IdServerName = KitMotion.Id(0x8C36u),
        IdServers = KitMotion.Id(0x8C37u), IdServerSearch = KitMotion.Id(0x8C38u), IdServerSearchClear = KitMotion.Id(0x8C39u),
        IdHideFull = KitMotion.Id(0x8C3Au), IdHideBuilds = KitMotion.Id(0x8C3Bu), IdRefresh = KitMotion.Id(0x8C3Cu),
        IdFavoritesOnly = KitMotion.Id(0x8C3Du), IdHostSubPage = KitMotion.Id(0x8C3Eu), IdRuleCategory = KitMotion.Id(0x8C3Fu),
        IdRuleReset = KitMotion.Id(0x8C41u), IdServerPassword = KitMotion.Id(0x8C43u);

    /// <summary>
    /// Base widget id prefix for the host page's world settings panel.
    /// </summary>
    const ulong IdDifficultyPrefix = 0x8C9000UL;

    /// <summary>
    /// The row and button scopes of the lists.
    /// </summary>
    const uint GameRowScope = 0x8C10u, RuleControlScope = 0x8C42u, ServerRowScope = 0x8C50u, ServerHeaderScope = 0x8C60u,
        ServerFavScope = 0x8C80u;

    /// <summary>
    /// The text boxes, by id: the dialog's box each edits.
    /// </summary>
    static readonly (ulong Id, string Box)[] Boxes =
    [
        (IdPort, MultiplayerDialog.PortBox), (IdPassword, MultiplayerDialog.AdminPasswordBox),
        (IdServerPassword, MultiplayerDialog.ServerPasswordBox),
        (IdName, MultiplayerDialog.NameBox), (IdMaxPlayers, MultiplayerDialog.MaxPlayersBox),
        (IdCharsPerPlayer, MultiplayerDialog.CharsPerPlayerBox), (IdCoopFactionSize, MultiplayerDialog.CoopFactionSizeBox),
        (IdCoopSquadSize, MultiplayerDialog.CoopSquadSizeBox), (IdCoopMaxSquads, MultiplayerDialog.CoopMaxSquadsBox),
        (IdServerName, MultiplayerDialog.ServerNameBox), (IdServerSearch, ServerBrowserPage.SearchBox),
    ];

    /// <summary>
    /// Categories offered on the Server rules screen in Co-op and Clans modes.
    /// </summary>
    static readonly ServerRuleCategory[] CoopCategories =
        [ServerRuleCategory.Server, ServerRuleCategory.World, ServerRuleCategory.Combat, ServerRuleCategory.Economy];

    /// <summary>
    /// Categories offered on the Server rules screen in Clans mode.
    /// </summary>
    static readonly ServerRuleCategory[] ClansCategories =
        [ServerRuleCategory.Server, ServerRuleCategory.World, ServerRuleCategory.Combat, ServerRuleCategory.Economy, ServerRuleCategory.Clans];

    /// <summary>
    /// Open/close progress (0..1).
    /// </summary>
    float _openProgress;

    /// <summary>
    /// The page change's progress (0..1, 1 settled), and the page it was settled on.
    /// </summary>
    float _pageProgress = 1;

    /// <summary>
    /// The page shown last frame, to start the page change, and the side the page shown came from (-1: the left).
    /// </summary>
    MultiplayerPage _shownPage = MultiplayerPage.Join;

    /// <summary>
    /// The side the page shown slid in from: -1 the left, 1 the right.
    /// </summary>
    float _slideFrom = -1f;

    /// <summary>
    /// Shared world / advanced difficulty settings panel shown on the Host page when hosting a new game.
    /// </summary>
    readonly MeitouDifficultyPanel _difficultyPanel = new(IdDifficultyPrefix);

    /// <summary>
    /// Graphical modal editor for the <c>--hub-costs</c> tier bills.
    /// </summary>
    readonly MeitouHubCostsEditor _hubCostsEditor = new();

    /// <summary>
    /// Active Host sub-page: 0 server setup, 1 server rules, 2 world settings (new game only).
    /// </summary>
    int _hostSubPage;

    /// <summary>
    /// Selected Server rules category filter (0: All, 1..N: category index).
    /// </summary>
    int _ruleCategory;

    /// <summary>
    /// Live search query filtering the Server rules screen.
    /// </summary>
    string _ruleSearch = "";

    /// <summary>
    /// Whether the window was open on the previous frame (resets transient sub-page and profile-naming state).
    /// </summary>
    bool _wasOpen;

    #endregion

    #region Entry points

    /// <summary>
    /// Draws the window while the dialog is open (and its close fade after); true when drawn. Also steps a server that is starting.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH)
    {
        var dialog = player.MultiplayerDialog;
        bool isOpen = player.UiVisible && dialog.IsOpen;
        if (isOpen && !_wasOpen)
        {
            _hostSubPage = 0;
            _ruleCategory = 0;
            _ruleSearch = "";
            _difficultyPanel.Reset();
        }

        if (!isOpen && _wasOpen)
        {
            _difficultyPanel.Reset(canvas.Input);
            _hubCostsEditor.Close(canvas.Input);
        }
        _wasOpen = isOpen;

        if (!isOpen && OwnsTextEdit(canvas.Input.EditingId)) canvas.Input.CancelEdit();
        if (isOpen) dialog.Step();

        _openProgress = canvas.Motion.Advance(_openProgress, isOpen ? OpenDuration : -CloseDuration);
        if (_openProgress <= 0.001f) return false;

        float prevScale = canvas.Scale;
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float s = MeitouDialogWidgets.ComputeScale(viewportW, viewportH, LogicalWidth, LogicalHeight);
        canvas.Scale = s;
        bool messageOpen = !isOpen || player.FaithfulScreens.IsOpen("message");
        canvas.Input.BlockedByWindow = messageOpen || _hubCostsEditor.IsOpen;

        DrawWindow(canvas, player, dialog, viewportW, viewportH, isOpen, s);

        if (_hubCostsEditor.IsOpen)
        {
            canvas.Input.BlockedByWindow = messageOpen;
            _hubCostsEditor.Draw(canvas, player, viewportW, viewportH);
        }

        canvas.Input.BlockedByWindow = prevBlocked;
        canvas.Scale = prevScale;
        return true;
    }

    /// <summary>
    /// A key while the window is open: a box being edited takes it (Enter or Esc ends the editing); else Esc closes the window and Enter hosts or
    /// joins. True when taken.
    /// </summary>
    public bool HandleKey(PlayerInterface player, KitInput input, Key key)
    {
        if (_hubCostsEditor.IsOpen) return _hubCostsEditor.HandleKey(input, key);

        if (player.MultiplayerDialog.Page == MultiplayerPage.Host
            && player.MultiplayerDialog.Selection == MultiplayerDialog.NewGameRow
            && _hostSubPage == 2)
        {
            if (_difficultyPanel.HandleKey(player, input, key)) return true;
            if (_difficultyPanel.OwnsEdit(input)) return false;
        }

        if (OwnsTextEdit(input.EditingId))
        {
            if (key == Key.Escape) input.CancelEdit();
            else if (key == Key.Enter) input.CommitEdit();
            else return false;

            return true;
        }

        if (key == Key.Escape) player.MultiplayerDialog.Close();
        else if (key == Key.Enter) player.MultiplayerDialog.Go();
        else return false;

        return true;
    }

    /// <summary>
    /// Whether <paramref name="editingId"/> belongs to a text box in this window (including inline rule inputs and rule search).
    /// </summary>
    static bool OwnsTextEdit(ulong editingId)
    {
        if (editingId == 0) return false;
        if (editingId == IdRuleSearch || Boxes.Any(b => b.Id == editingId)) return true;

        for (int i = 0; i < ServerRules.All.Count; i++)
            if (KitMotion.Id(RuleControlScope, i) == editingId) return true;

        return false;
    }

    #endregion

    #region Window

    /// <summary>
    /// The backdrop, the plate gliding in, and its header, pages, name row and footer.
    /// </summary>
    void DrawWindow(KitCanvas canvas, PlayerInterface player, MultiplayerDialog dialog, float viewportW, float viewportH, bool isOpen, float s)
    {
        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);
        MeitouDialogWidgets.DrawBackdrop(canvas, viewportW, viewportH, 0.58f * ease);

        float winW = MathF.Round(LogicalWidth * s), winH = MathF.Round(LogicalHeight * s);
        float winY = MathF.Round((viewportH - winH) * 0.5f + (1f - ease) * OpenSlidePx * s);
        var winR = new UiRect(MathF.Round((viewportW - winW) * 0.5f), winY, winW, winH);
        if (isOpen) canvas.Input.RegisterOverlayHitArea(winR);

        canvas.Renderer.PushOpacity(ease);
        canvas.Plate(winR, canvas.Tokens.RadiusCard, dropShadow: true);
        DrawHeader(canvas, dialog, winR, s);
        DrawPageSwitch(canvas, dialog, winR, s);
        DrawPage(canvas, player, dialog, BodyRect(winR, s), s);
        DrawNameRow(canvas, dialog, winR, s);
        DrawFooter(canvas, dialog, winR, s);
        canvas.Renderer.PopOpacity();
    }

    /// <summary>
    /// The pages' area: under the page switch, above the name row.
    /// </summary>
    static UiRect BodyRect(UiRect winR, float s)
    {
        float top = winR.Y + (HeaderHeight + 12f + FieldHeight + 14f) * s;
        float bottom = winR.Y + winR.Height - (FooterHeight + LabelHeight + FieldHeight + 28f) * s;
        return new UiRect(winR.X + Pad * s, top, winR.Width - Pad * 2f * s, bottom - top);
    }

    /// <summary>
    /// The dark header with the title and the close button.
    /// </summary>
    static void DrawHeader(KitCanvas canvas, MultiplayerDialog dialog, UiRect winR, float s)
    {
        if (MeitouDialogWidgets.DrawDialogHeader(canvas, IdClose, Loc.Tr("Multiplayer"), winR, HeaderHeight, Pad, s)) dialog.Close();
    }

    /// <summary>
    /// The Join / Host switch under the header (it waits while a server starts).
    /// </summary>
    static void DrawPageSwitch(KitCanvas canvas, MultiplayerDialog dialog, UiRect winR, float s)
    {
        var switchR = new UiRect(winR.X + Pad * s, winR.Y + (HeaderHeight + 12f) * s, 320f * s, FieldHeight * s);
        string[] pages = [Loc.Tr("Join game"), Loc.Tr("Host game")];
        int shown = (int)dialog.Page;
        int chosen = canvas.SegmentedSwitch(IdPages, switchR, pages, shown);
        if (chosen != shown) dialog.ChoosePage((MultiplayerPage)chosen);
    }

    /// <summary>
    /// The page shown, fading and sliding in from the side it comes from when it changes.
    /// </summary>
    void DrawPage(KitCanvas canvas, PlayerInterface player, MultiplayerDialog dialog, UiRect bodyR, float s)
    {
        if (dialog.Page != _shownPage)
        {
            (_slideFrom, _shownPage, _pageProgress) = (dialog.Page < _shownPage ? -1f : 1f, dialog.Page, 0f);
            _hostSubPage = 0;
            _difficultyPanel.Reset(canvas.Input);
        }
        _pageProgress = canvas.Motion.Advance(_pageProgress, PageDuration);

        float ease = 1f - MathF.Pow(1f - _pageProgress, 3f);
        float slide = (1f - ease) * PageSlidePx * s * _slideFrom;
        var pageR = bodyR with { X = bodyR.X + slide };

        canvas.Renderer.PushOpacity(ease);
        if (dialog.Page == MultiplayerPage.Host) DrawHostPage(canvas, player, dialog, pageR, s);
        else DrawServersPage(canvas, dialog, pageR, s);
        canvas.Renderer.PopOpacity();
    }

    #endregion

    #region Host page

    /// <summary>
    /// The Host page: a tabbed screen switching between Server setup (saves + core server options), Server rules (full-width searchable
    /// settings screen) and World settings (for a new game).
    /// </summary>
    void DrawHostPage(KitCanvas canvas, PlayerInterface player, MultiplayerDialog dialog, UiRect r, float s)
    {
        bool isNewGame = dialog.Selection == MultiplayerDialog.NewGameRow;
        if (!isNewGame && _hostSubPage == 2)
        {
            _hostSubPage = 0;
            _difficultyPanel.Reset(canvas.Input);
        }

        float tabH = 30f * s, tabGap = 12f * s;
        var tabR = new UiRect(r.X, r.Y, MathF.Min(540f * s, r.Width), tabH);
        string[] tabs = [Loc.Tr("Server"), Loc.Tr("Server rules"), Loc.Tr("World settings")];
        int chosen = canvas.SegmentedSwitch(IdHostSubPage, tabR, tabs, _hostSubPage, i => i == 2 && !isNewGame);
        if (chosen != _hostSubPage)
        {
            _hostSubPage = chosen;
            _difficultyPanel.Reset(canvas.Input);
            _hubCostsEditor.Close(canvas.Input);
            if (OwnsTextEdit(canvas.Input.EditingId)) canvas.Input.CancelEdit();
        }

        var contentR = new UiRect(r.X, r.Y + tabH + tabGap, r.Width, r.Height - tabH - tabGap);
        if (_hostSubPage == 1)
        {
            DrawRulesScreen(canvas, dialog, dialog.Rules, contentR, s);
            return;
        }

        if (_hostSubPage == 2)
        {
            _difficultyPanel.Draw(canvas, player, contentR, twoColumnSliders: true, s);
            return;
        }

        float leftW = LeftWidth * s, gap = ColumnGap * s;
        DrawGames(canvas, player, dialog, new UiRect(contentR.X, contentR.Y, leftW, contentR.Height), s);
        DrawHostSettings(canvas, player, dialog, new UiRect(contentR.X + leftW + gap, contentR.Y, contentR.Width - leftW - gap, contentR.Height), s);
    }

    /// <summary>
    /// The list of games to host: a new game first (its start under it), then the saves with their dates, newest first.
    /// </summary>
    static void DrawGames(KitCanvas canvas, PlayerInterface player, MultiplayerDialog dialog, UiRect r, float s)
    {
        var listR = DrawLabel(canvas, Loc.Tr("Game to host"), r, s);
        var rows = GameRows(player);
        canvas.Well(listR, 6f);

        var (clicked, doubleClicked) = MeitouDialogWidgets.DrawRowList(canvas, IdGames, GameRowScope, listR, rows.Count, 40f * s,
            i => rows[i].Id == dialog.Selection, (i, rowR, selected) => MeitouDialogWidgets.DrawTwoLineRow(canvas, rows[i].Name, rows[i].Meta, rowR, selected, s), s);

        if (clicked >= 0) dialog.Select(rows[clicked].Id);
        if (doubleClicked < 0) return;

        dialog.Select(rows[doubleClicked].Id);
        dialog.Go();
    }

    /// <summary>
    /// The games to host: the new game row (its start's name under it), then each save with its date, the newest first.
    /// </summary>
    static List<(string Id, string Name, string Meta)> GameRows(PlayerInterface player)
    {
        var rows = new List<(string Id, string Name, string Meta)> { (MultiplayerDialog.NewGameRow, Loc.Tr("New game"), ChosenStartName(player)) };
        foreach (var slot in player.Frontend.Slots.OrderByDescending(slot => slot.ModifiedUtc))
        {
            string date = slot.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            rows.Add((slot.Folder, slot.Name, date));
        }

        return rows;
    }

    /// <summary>
    /// The name of the new game's start as chosen; empty without starts.
    /// </summary>
    static string ChosenStartName(PlayerInterface player)
    {
        var starts = player.Frontend.Starts;
        if (starts.Count == 0) return "";

        var start = starts[Math.Clamp(player.Frontend.StartIndex, 0, starts.Count - 1)];
        return ShownText.Record(start.Id, start.Name);
    }

    /// <summary>
    /// The server's settings stacked: the new game's start (only for a new game), the port and the player limit, the players' mode, the connection
    /// (only with a choice), the public listing and the admin password.
    /// </summary>
    static void DrawHostSettings(KitCanvas canvas, PlayerInterface player, MultiplayerDialog dialog, UiRect r, float s)
    {
        float step = (LabelHeight + FieldHeight + 14f) * s;
        var rowR = new UiRect(r.X, r.Y, r.Width, (LabelHeight + FieldHeight) * s);
        if (dialog.Selection == MultiplayerDialog.NewGameRow && player.Frontend.Starts.Count > 0)
        {
            DrawStartChoice(canvas, player, dialog, rowR, s);
            rowR = rowR with { Y = rowR.Y + step };
        }

        DrawBox(canvas, dialog, IdPort, MultiplayerDialog.PortBox, Loc.Tr("Port"), "", rowR with { Width = 140f * s }, s);
        var limitR = rowR with { X = rowR.X + 160f * s, Width = 140f * s };
        DrawBox(canvas, dialog, IdMaxPlayers, MultiplayerDialog.MaxPlayersBox, Loc.Tr("Max players"), Loc.Tr("No limit"), limitR, s);
        rowR = rowR with { Y = rowR.Y + step };
        DrawModeChoice(canvas, dialog, rowR, s);
        rowR = rowR with { Y = rowR.Y + step };
        DrawCharacterCaps(canvas, dialog, rowR, s);
        rowR = rowR with { Y = rowR.Y + step };
        if (HostTransports.All.Count > 1)
        {
            DrawTransportChoice(canvas, dialog, rowR, s);
            rowR = rowR with { Y = rowR.Y + step };
        }

        DrawListing(canvas, dialog, rowR, s);
        rowR = rowR with { Y = rowR.Y + step };
        DrawPassword(canvas, dialog, rowR, s);
    }

    /// <summary>
    /// The public listing: the switch that puts the server on the public server list (greyed for a connection that cannot be listed) and the
    /// server's name there.
    /// </summary>
    static void DrawListing(KitCanvas canvas, MultiplayerDialog dialog, UiRect r, float s)
    {
        float switchW = 170f * s, gap = 10f * s;
        var switchR = new UiRect(r.X, r.Y + LabelHeight * s, switchW, FieldHeight * s);
        bool listed = dialog.CanListPublicly && dialog.Settings.ListPublicly;
        string tip = MultiplayerDialog.ListingWarning;
        if (canvas.StanceToggle(IdPublic, switchR, Loc.Tr("List publicly"), listed, disabled: !dialog.CanListPublicly, tooltip: tip))
            dialog.ToggleListing();

        var nameR = r with { X = r.X + switchW + gap, Width = r.Width - switchW - gap };
        string ownName = Loc.Tr("{1}'s game", dialog.PlayerId);
        DrawBox(canvas, dialog, IdServerName, MultiplayerDialog.ServerNameBox, Loc.Tr("Server name"), ownName, nameR, s);
    }

    /// <summary>
    /// The new game's start, stepped with the arrows.
    /// </summary>
    static void DrawStartChoice(KitCanvas canvas, PlayerInterface player, MultiplayerDialog dialog, UiRect r, float s)
    {
        var fieldR = DrawLabel(canvas, Loc.Tr("Start"), r, s);
        int step = canvas.StepperPill(IdStart, fieldR, ChosenStartName(player), true, true, null, uppercase: false);
        if (step != 0) dialog.StepStart(step);
    }

    /// <summary>
    /// How the players share the world: Co-op or Clans.
    /// </summary>
    static void DrawModeChoice(KitCanvas canvas, MultiplayerDialog dialog, UiRect r, float s)
    {
        var fieldR = DrawLabel(canvas, Loc.Tr("Players"), r, s);
        int current = dialog.HostedMode == "clans" ? 1 : 0;
        int chosen = canvas.SegmentedSwitch(IdMode, fieldR, [Loc.Tr("Co-op"), Loc.Tr("Clans")], current, i => i == 0 && dialog.SaveIsClans);
        if (chosen != current) dialog.Settings.Mode = chosen == 1 ? "clans" : "coop";
    }

    /// <summary>
    /// Character and squad limits for the selected mode: Clans' characters per player or Co-op's total faction size, then squad size and max squads
    /// in both modes.
    /// </summary>
    static void DrawCharacterCaps(KitCanvas canvas, MultiplayerDialog dialog, UiRect r, float s)
    {
        float gap = 10f * s;
        float colW = (r.Width - gap * 2f) / 3f;
        if (dialog.HostedMode == "clans")
        {
            DrawBox(canvas, dialog, IdCharsPerPlayer, MultiplayerDialog.CharsPerPlayerBox, Loc.Tr("Characters per player"),
                Simulation.ServerScaling.DefaultCharactersPerPlayer.ToString(CultureInfo.InvariantCulture), r with { Width = colW }, s);
        }
        else
        {
            DrawBox(canvas, dialog, IdCoopFactionSize, MultiplayerDialog.CoopFactionSizeBox, Loc.Tr("Max faction size"),
                Simulation.ServerScaling.DefaultCoopMaxFactionSize.ToString(CultureInfo.InvariantCulture), r with { Width = colW }, s);
        }

        DrawBox(canvas, dialog, IdCoopSquadSize, MultiplayerDialog.CoopSquadSizeBox, Loc.Tr("Max squad size"),
            Simulation.ServerScaling.DefaultCoopMaxSquadSize.ToString(CultureInfo.InvariantCulture), r with { X = r.X + colW + gap, Width = colW }, s);
        DrawBox(canvas, dialog, IdCoopMaxSquads, MultiplayerDialog.CoopMaxSquadsBox, Loc.Tr("Max squads"),
            Simulation.ServerScaling.DefaultCoopMaxSquads.ToString(CultureInfo.InvariantCulture), r with { X = r.X + (colW + gap) * 2f, Width = colW }, s);
    }

    /// <summary>
    /// The transport the server listens on, one switch per choice.
    /// </summary>
    static void DrawTransportChoice(KitCanvas canvas, MultiplayerDialog dialog, UiRect r, float s)
    {
        var fieldR = DrawLabel(canvas, Loc.Tr("Connection"), r, s);
        var all = HostTransports.All;
        int current = all.ToList().FindIndex(t => t.Id == dialog.ChosenTransport.Id);
        int chosen = canvas.SegmentedSwitch(IdTransport, fieldR, [.. all.Select(t => t.Caption)], current);
        if (chosen != current) dialog.Settings.Transport = all[chosen].Id;
    }

    /// <summary>
    /// The server join password and admin password, side by side, typed as stars, with a hint underneath.
    /// </summary>
    static void DrawPassword(KitCanvas canvas, MultiplayerDialog dialog, UiRect r, float s)
    {
        float gap = 10f * s, colW = (r.Width - gap) * 0.5f;
        DrawBox(canvas, dialog, IdServerPassword, MultiplayerDialog.ServerPasswordBox, Loc.Tr("Server password"), Loc.Tr("None"),
            r with { Width = colW }, s, masked: true);
        DrawBox(canvas, dialog, IdPassword, MultiplayerDialog.AdminPasswordBox, Loc.Tr("Admin password"), Loc.Tr("None"),
            r with { X = r.X + colW + gap, Width = colW }, s, masked: true);

        float hintPx = 11f * s;
        string hint = Loc.Tr("Server password is required to join. Admin password unlocks F10 cheats (you are admin as host).");
        DrawWrapped(canvas, hint, new UiRect(r.X, r.Y + r.Height + 5f * s, r.Width, 32f * s), hintPx, canvas.Tokens.GreyedBright);
    }

    #endregion

    #region Server rules

    /// <summary>
    /// Category header height and inline control column width on the Server rules screen, in logical pixels.
    /// </summary>
    const float RuleSectionHeaderH = 24f, RuleControlWidth = 230f;

    /// <summary>
    /// Full-width Host Server rules screen: search box, category filter bar, Reset defaults button, and a scrollable list of applicable rules
    /// with inline controls and always-visible descriptions.
    /// </summary>
    void DrawRulesScreen(KitCanvas canvas, MultiplayerDialog dialog, ServerRulesPage rules, UiRect r, float s)
    {
        float toolH = FieldHeight * s, toolGap = 10f * s;
        DrawRulesToolbar(canvas, dialog, new UiRect(r.X, r.Y, r.Width, toolH), s);

        var listR = new UiRect(r.X, r.Y + toolH + toolGap, r.Width, r.Height - toolH - toolGap);
        canvas.Well(listR, 6f);
        DrawRulesList(canvas, dialog, rules, listR, s);
    }

    /// <summary>
    /// Top toolbar of the Server rules screen: live search box, category filter pills, and Reset defaults.
    /// </summary>
    void DrawRulesToolbar(KitCanvas canvas, MultiplayerDialog dialog, UiRect r, float s)
    {
        float gap = 8f * s, searchW = 240f * s, resetW = 132f * s;
        var searchR = r with { Width = searchW };
        _ruleSearch = MeitouDialogWidgets.DrawSearchBox(canvas, IdRuleSearch, IdRuleSearchClear, searchR, _ruleSearch, Loc.Tr("Search"), s);

        var categories = dialog.HostedMode == "clans" ? ClansCategories : CoopCategories;
        if (_ruleCategory > categories.Length) _ruleCategory = 0;

        string[] labels = new string[categories.Length + 1];
        labels[0] = Loc.Tr("All");
        for (int i = 0; i < categories.Length; i++) labels[i + 1] = Loc.Tr(ServerRules.CategoryCaption(categories[i]));

        float catX = r.X + searchW + gap;
        float catW = MathF.Max(120f * s, r.Width - searchW - resetW - gap * 2f);
        int chosen = canvas.SegmentedSwitch(IdRuleCategory, new UiRect(catX, r.Y, catW, r.Height), labels, _ruleCategory);
        if (chosen != _ruleCategory) _ruleCategory = chosen;

        bool hasCustom = ServerRules.CountSet(dialog.Settings, dialog.HostedMode) > 0;
        var resetR = new UiRect(r.X + r.Width - resetW, r.Y, resetW, r.Height);
        if (canvas.ForgedButton(IdRuleReset, resetR, Loc.Tr("Reset defaults"), disabled: !hasCustom, fontSize: 11f))
            ServerRules.Reset(dialog.Settings, dialog.HostedMode);
    }

    /// <summary>
    /// Scrollable well of inline rule cards, grouped by category when viewing All without a search query.
    /// </summary>
    void DrawRulesList(KitCanvas canvas, MultiplayerDialog dialog, ServerRulesPage rules, UiRect wellR, float s)
    {
        var entries = FilteredRules(dialog, rules, out bool showHeaders);
        if (entries.Count == 0)
        {
            canvas.DrawCenteredText(Loc.Tr("No matching rules."), wellR, 12.5f * s, canvas.Tokens.GreyedBright);
            return;
        }

        float padIn = 10f * s, rowGap = 6f * s, sectionGap = 10f * s;
        float barReserve = 12f * s;
        float innerW = wellR.Width - padIn * 2f - barReserve;
        float controlW = RuleControlWidth * s, textW = MathF.Max(160f * s, innerW - controlW - 28f * s);
        float captionPx = 12.5f * s, hintPx = 11f * s;
        float captionH = canvas.Renderer.LineHeight(captionPx), hintLineH = canvas.Renderer.LineHeight(hintPx) + 1.5f * s;

        var layout = new List<(ServerRuleCategory? Header, int RuleIndex, float Height)>(entries.Count + 6);
        ServerRuleCategory? lastCat = null;
        float contentH = padIn;
        foreach (int idx in entries)
        {
            var rule = ServerRules.All[idx];
            if (showHeaders && rule.Category != lastCat)
            {
                if (lastCat is not null) contentH += sectionGap;
                lastCat = rule.Category;
                float hh = RuleSectionHeaderH * s;
                layout.Add((rule.Category, -1, hh));
                contentH += hh + 4f * s;
            }

            var hintLines = canvas.Renderer.WrapText(Loc.Tr(rule.Hint), textW, hintPx);
            float textBlockH = captionH + 4f * s + Math.Max(1, hintLines.Count) * hintLineH;
            float rowH = MathF.Max(54f * s, textBlockH + 16f * s);
            layout.Add((null, idx, rowH));
            contentH += rowH + rowGap;
        }
        contentH += padIn;

        float scroll = canvas.Input.Scroll(IdRules, wellR, contentH, 54f * s, barPadY: 4f * s, barHitW: 14f * s);
        canvas.Renderer.PushClip(wellR);

        float y = wellR.Y + padIn - scroll;
        bool seenHeader = false;
        foreach (var (header, ruleIndex, h) in layout)
        {
            if (header is { } cat)
            {
                if (seenHeader) y += sectionGap;
                seenHeader = true;
                if (y + h >= wellR.Y && y <= wellR.Y + wellR.Height)
                    DrawRuleSectionHeader(canvas, cat, new UiRect(wellR.X + padIn, y, innerW, h), s);
                y += h + 4f * s;
                continue;
            }

            var rowR = new UiRect(wellR.X + padIn, y, innerW, h);
            if (rowR.Y + rowR.Height >= wellR.Y && rowR.Y <= wellR.Y + wellR.Height)
                DrawRuleCard(canvas, dialog, rules, ruleIndex, rowR, controlW, textW, captionPx, hintPx, hintLineH, s);
            y += h + rowGap;
        }

        canvas.Renderer.PopClip();
        MeitouDialogWidgets.DrawScrollbar(canvas, IdRules, wellR, contentH);
    }

    /// <summary>
    /// Applicable rules matching the active category and search query, ordered by category when showing section headers.
    /// </summary>
    List<int> FilteredRules(MultiplayerDialog dialog, ServerRulesPage rules, out bool showHeaders)
    {
        var categories = dialog.HostedMode == "clans" ? ClansCategories : CoopCategories;
        ServerRuleCategory? filterCat = _ruleCategory > 0 && _ruleCategory <= categories.Length ? categories[_ruleCategory - 1] : null;
        string query = _ruleSearch.Trim();
        showHeaders = filterCat is null && query.Length == 0;

        var result = new List<int>(ServerRules.All.Count);
        var order = filterCat is { } single ? [single] : categories;
        foreach (var cat in order)
        {
            for (int i = 0; i < ServerRules.All.Count; i++)
            {
                var rule = ServerRules.All[i];
                if (!rules.Live(rule) || rule.Category != cat) continue;
                if (query.Length > 0 && !MatchesQuery(rule, query)) continue;

                result.Add(i);
            }
        }

        return result;
    }

    /// <summary>
    /// Whether <paramref name="rule"/> matches <paramref name="query"/> in its translated caption or hint.
    /// </summary>
    static bool MatchesQuery(ServerRule rule, string query) =>
        Loc.Tr(rule.Caption).Contains(query, StringComparison.OrdinalIgnoreCase)
        || Loc.Tr(rule.Hint).Contains(query, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Section heading separating rule categories inside the scrollable well.
    /// </summary>
    static void DrawRuleSectionHeader(KitCanvas canvas, ServerRuleCategory category, UiRect r, float s)
    {
        float px = 11.5f * s;
        string title = Loc.Tr(ServerRules.CategoryCaption(category));
        float textY = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        canvas.Renderer.DrawText(title, r.X + 2f * s, textY, px, canvas.Tokens.BrassLight, 0.9f * s, uppercase: true);
        canvas.Rule(r.X, r.Y + r.Height - 1f, r.Width, soft: true);
    }

    /// <summary>
    /// A full-width settings row for one rule: caption and wrapped hint on the left, direct inline control on the right.
    /// </summary>
    void DrawRuleCard(KitCanvas canvas, MultiplayerDialog dialog, ServerRulesPage rules, int ruleIndex, UiRect rowR,
        float controlW, float textW, float captionPx, float hintPx, float hintLineH, float s)
    {
        var rule = ServerRules.All[ruleIndex];
        var t = canvas.Tokens;
        bool enabled = ServerRules.IsEnabled(rules.Settings, rule, dialog.HostedMode);
        bool customized = enabled && rules.IsSet(rule);

        var fill = customized
            ? UiTokens.Rgba(42, 34, 24, 0.72f)
            : enabled
                ? UiTokens.Rgba(20, 16, 13, 0.56f)
                : UiTokens.Rgba(16, 13, 11, 0.36f);
        var rim = customized ? t.BrassLight with { W = 0.55f } : t.PlateRimSoft;
        canvas.Renderer.Rect(rowR, fill, 5f * s, rim, 1f * s);

        float textX = rowR.X + 12f * s;
        float captionY = rowR.Y + 8f * s;
        var captionColour = !enabled ? t.GreyedBright : customized ? t.BrassLight : t.PaperLight;
        var baseStatus = enabled ? ServerRules.BaseGameStatus(rules.Settings, rule, dialog.HostedMode) : null;
        float badgePx = 10f * s, badgeGap = 8f * s;
        float badgeW = baseStatus is { } bs ? canvas.Renderer.MeasureText(bs.Label, badgePx) + 12f * s : 0f;
        float captionMaxW = baseStatus is not null ? MathF.Max(60f * s, textW - badgeW - badgeGap) : textW;
        string fittedCaption = canvas.Renderer.FitText(Loc.Tr(rule.Caption), captionMaxW, captionPx);
        float drawnCaptionW = canvas.Renderer.DrawText(fittedCaption, textX, captionY, captionPx, captionColour);
        if (baseStatus is { } status && textW > badgeW + badgeGap + 24f * s)
        {
            float pillH = canvas.Renderer.LineHeight(badgePx) + 4f * s;
            float pillX = MathF.Min(textX + drawnCaptionW + badgeGap, textX + textW - badgeW);
            float pillY = captionY + (canvas.Renderer.LineHeight(captionPx) - pillH) * 0.5f;
            var pillR = new UiRect(pillX, pillY, badgeW, pillH);
            var pillFill = status.Matches ? UiTokens.Rgba(26, 46, 30, 0.75f) : UiTokens.Rgba(52, 39, 24, 0.80f);
            var pillRim = status.Matches ? t.Good with { W = 0.50f } : t.BrassLight with { W = 0.55f };
            var pillInk = status.Matches ? t.Good : t.BrassLight;
            canvas.Renderer.Rect(pillR, pillFill, 3f * s, pillRim, 1f * s);
            canvas.DrawCenteredText(status.Label, pillR, badgePx, pillInk);
        }

        var hintLines = canvas.Renderer.WrapText(Loc.Tr(rule.Hint), textW, hintPx);
        float hintY = captionY + canvas.Renderer.LineHeight(captionPx) + 4f * s;
        var hintColour = enabled ? t.GreyedBright : t.GreyedBright with { W = 0.6f };
        for (int i = 0; i < hintLines.Count; i++)
            canvas.Renderer.DrawText(hintLines[i], textX, hintY + i * hintLineH, hintPx, hintColour);

        float ctrlH = FieldHeight * s;
        var ctrlR = new UiRect(rowR.X + rowR.Width - controlW - 12f * s, rowR.Y + (rowR.Height - ctrlH) * 0.5f, controlW, ctrlH);
        ulong ctrlId = KitMotion.Id(RuleControlScope, ruleIndex);
        DrawRuleControl(canvas, dialog, rules, rule, ctrlId, ctrlR, enabled, s);
    }

    /// <summary>
    /// Draws the inline control for one rule row (switch, choice, Hub tier costs button, or text input).
    /// </summary>
    void DrawRuleControl(KitCanvas canvas, MultiplayerDialog dialog, ServerRulesPage rules, ServerRule rule, ulong ctrlId, UiRect ctrlR,
        bool enabled, float s)
    {
        if (rule.Option == "--hub-costs")
        {
            string current = ServerRules.Value(rules.Settings, rule);
            int customTiers = ServerRules.CountCustomHubTiers(current);
            string label = customTiers > 0 ? Loc.Tr("Edit ({1} custom)", customTiers) : Loc.Tr("Edit costs");
            if (canvas.ForgedButton(ctrlId, ctrlR, label, disabled: !enabled, fontSize: 11.5f))
                _hubCostsEditor.Open(current, json => rules.SetTyped(rule, json));
            return;
        }

        if (rule.Kind == ServerRuleKind.Switch)
        {
            int current = enabled && rules.IsOn(rule) ? 1 : 0;
            int chosen = canvas.SegmentedSwitch(ctrlId, ctrlR, [Loc.Tr("Off"), Loc.Tr("On")], current, enabled ? null : static _ => true);
            if (enabled && chosen != current) rules.SetOn(rule, chosen == 1);
        }
        else if (rule.Kind == ServerRuleKind.Choice && rule.Choices is { Count: > 0 } choices)
        {
            int current = rules.ChoiceIndex(rule);
            string[] labels = [.. choices.Select(c => Loc.Tr(c.Label))];
            int chosen = canvas.SegmentedSwitch(ctrlId, ctrlR, labels, current, enabled ? null : static _ => true);
            if (enabled && chosen != current) rules.SetChoice(rule, chosen);
        }
        else
        {
            string before = ServerRules.Value(rules.Settings, rule);
            string placeholder = rule.DefaultFor(dialog.HostedMode);
            string typed = MeitouDialogWidgets.DrawTextInput(canvas, ctrlId, ctrlR, before, placeholder, s);
            if (enabled && typed != before) rules.SetTyped(rule, typed);
        }
    }

    #endregion

    #region Join page (server browser)

    /// <summary>
    /// The height of a server's row, the column header bar, and the leading favorite icon gutter, in logical pixels.
    /// </summary>
    const float ServerRowHeight = 30f, ServerHeaderHeight = 24f, ServerIconGutter = 26f;

    /// <summary>
    /// The widths of a server's right-aligned columns after its name, in logical pixels: players, mode, mods, build, last joined, ping.
    /// </summary>
    static readonly float[] ServerColumns = [68f, 72f, 104f, 88f, 94f, 54f];

    /// <summary>
    /// The sort column for each header cell (name first, then <see cref="ServerColumns"/>).
    /// </summary>
    static readonly ServerSortColumn[] ServerHeaderColumns =
    [
        ServerSortColumn.Name, ServerSortColumn.Players, ServerSortColumn.Mode, ServerSortColumn.Mods,
        ServerSortColumn.Version, ServerSortColumn.LastJoined, ServerSortColumn.Ping,
    ];

    /// <summary>
    /// The Join page: the search box, the filters and Refresh over the public servers, each a row with a favorite toggle, name, players,
    /// mode, mods, build, last joined and ping. Column headers sort; a click selects a server, a double click joins it.
    /// </summary>
    static void DrawServersPage(KitCanvas canvas, MultiplayerDialog dialog, UiRect r, float s)
    {
        var page = dialog.Browser;
        DrawServerTools(canvas, dialog, page, new UiRect(r.X, r.Y, r.Width, FieldHeight * s), s);

        float top = r.Y + (FieldHeight + 8f) * s;
        string summary = canvas.Renderer.FitText(page.Summary, r.Width, 11f * s);
        var listR = DrawLabel(canvas, summary, new UiRect(r.X, top, r.Width, r.Y + r.Height - top), s);
        canvas.Well(listR, 6f);

        var headerR = new UiRect(listR.X + 5f * s, listR.Y + 2f * s, listR.Width - 10f * s, ServerHeaderHeight * s);
        DrawServerHeader(canvas, page, headerR, s);
        canvas.Rule(listR.X + 4f * s, listR.Y + ServerHeaderHeight * s + 2f * s, listR.Width - 8f * s);

        var rowsR = listR with { Y = listR.Y + ServerHeaderHeight * s + 3f * s, Height = listR.Height - ServerHeaderHeight * s - 3f * s };
        DrawServerRows(canvas, dialog, page, rowsR, s);
    }

    /// <summary>
    /// The row over the list: the search box, the three filters and Refresh (waiting while the list is read).
    /// </summary>
    static void DrawServerTools(KitCanvas canvas, MultiplayerDialog dialog, ServerBrowserPage page, UiRect r, float s)
    {
        float gap = 8f * s, searchW = 240f * s, fullW = 115f * s, buildsW = 175f * s, favW = 115f * s, refreshW = 100f * s;
        string before = dialog.Text(ServerBrowserPage.SearchBox);
        var searchR = r with { Width = searchW };
        string typed = MeitouDialogWidgets.DrawSearchBox(canvas, IdServerSearch, IdServerSearchClear, searchR, before, Loc.Tr("Search"), s);
        if (typed != before) dialog.SetText(ServerBrowserPage.SearchBox, typed);

        var fullR = r with { X = r.X + searchW + gap, Width = fullW };
        if (canvas.StanceToggle(IdHideFull, fullR, Loc.Tr("Hide full"), page.HideFull)) page.Toggle(builds: false);

        var buildsR = r with { X = fullR.X + fullW + gap, Width = buildsW };
        if (canvas.StanceToggle(IdHideBuilds, buildsR, Loc.Tr("Hide other builds"), page.HideOtherBuilds)) page.Toggle(builds: true);

        var favR = r with { X = buildsR.X + buildsW + gap, Width = favW };
        if (canvas.StanceToggle(IdFavoritesOnly, favR, Loc.Tr("Favorites"), page.FavoritesOnly)) page.ToggleFavoritesOnly();

        var refreshR = r with { X = r.X + r.Width - refreshW, Width = refreshW };
        if (canvas.ForgedButton(IdRefresh, refreshR, Loc.Tr("Refresh"), disabled: page.Scan.Loading, fontSize: 12f)) page.Scan.Refresh();
    }

    /// <summary>
    /// Clickable column headers with sort direction arrows.
    /// </summary>
    static void DrawServerHeader(KitCanvas canvas, ServerBrowserPage page, UiRect headerR, float s)
    {
        string[] captions =
        [
            Loc.Tr("Name"), Loc.Tr("Players"), Loc.Tr("Mode"), Loc.Tr("Mods"), Loc.Tr("Build"), Loc.Tr("Last joined"), Loc.Tr("Ping"),
        ];
        var t = canvas.Tokens;
        float px = 10.5f * s, lineH = canvas.Renderer.LineHeight(px), y = headerR.Y + (headerR.Height - lineH) * 0.5f;
        float pad = 9f * s, gutter = ServerIconGutter * s;
        var rects = ServerColumnRects(headerR, gutter, pad, s);

        for (int i = 0; i < captions.Length; i++)
        {
            var col = ServerHeaderColumns[i];
            var cellR = rects[i];
            var (hovered, _, click, _, _) = canvas.Input.Interact(KitMotion.Id(ServerHeaderScope, i), cellR, null);
            if (click) page.SortBy(col);

            bool active = page.Sort.Column == col;
            var colour = active ? t.BrassLight : hovered ? t.Main : t.GreyedBright;
            float arrowSpace = active ? 12f * s : 0f;
            string text = canvas.Renderer.FitText(captions[i], MathF.Max(10f * s, cellR.Width - 6f * s - arrowSpace), px);
            if (i == 0)
            {
                canvas.Renderer.DrawText(text, cellR.X, y, px, colour);
                if (active)
                {
                    float ax = cellR.X + canvas.Renderer.MeasureText(text, px) + 4f * s;
                    DrawSortArrow(canvas.Renderer, ax, headerR.Y + headerR.Height * 0.5f, 3.5f * s, page.Sort.Ascending, colour);
                }
            }
            else
            {
                float textRight = cellR.X + cellR.Width - arrowSpace;
                var textR = new UiRect(cellR.X, y, textRight - cellR.X, lineH);
                canvas.DrawRightText(text, textR, px, colour);
                if (active) DrawSortArrow(canvas.Renderer, textRight + 5f * s, headerR.Y + headerR.Height * 0.5f, 3.5f * s, page.Sort.Ascending, colour);
            }
        }
    }

    /// <summary>
    /// Computes the horizontal bounds of each column (name first after the icon gutter, then the right-aligned columns).
    /// </summary>
    static UiRect[] ServerColumnRects(UiRect rowR, float gutter, float pad, float s)
    {
        var rects = new UiRect[ServerColumns.Length + 1];
        float right = rowR.X + rowR.Width - pad;
        for (int i = ServerColumns.Length; i >= 1; i--)
        {
            float width = ServerColumns[i - 1] * s;
            rects[i] = new UiRect(right - width, rowR.Y, width, rowR.Height);
            right -= width;
        }

        float nameX = rowR.X + pad + gutter;
        rects[0] = new UiRect(nameX, rowR.Y, MathF.Max(20f * s, right - nameX - pad), rowR.Height);
        return rects;
    }

    /// <summary>
    /// The servers as rows with a favorite toggle each; with none, why the list is empty.
    /// </summary>
    static void DrawServerRows(KitCanvas canvas, MultiplayerDialog dialog, ServerBrowserPage page, UiRect r, float s)
    {
        var rows = page.Rows;
        if (rows.Count == 0)
        {
            string none = page.Scan.Servers.Count == 0 ? page.Summary : Loc.Tr("No server matches the search and filters.");
            canvas.DrawCenteredText(canvas.Renderer.FitText(none, r.Width - 20f * s, 12f * s), r, 12f * s, canvas.Tokens.GreyedBright);
            return;
        }

        float rowH = ServerRowHeight * s, rowGap = 2f * s, padIn = 5f * s;
        float contentH = padIn * 2f + rows.Count * (rowH + rowGap) - rowGap;
        float scroll = canvas.Input.Scroll(IdServers, r, contentH, rowH, barPadY: 4f * s, barHitW: 14f * s);
        float innerW = r.Width - padIn * 2f - (contentH > r.Height + 1f ? 8f * s : 0f);
        string selectedAddr = page.SelectedAddress;

        string? toggleFav = null;
        int clicked = -1, doubleClicked = -1;
        canvas.Renderer.PushClip(r);
        for (int i = 0; i < rows.Count; i++)
        {
            float ry = r.Y + padIn + i * (rowH + rowGap) - scroll;
            if (ry + rowH < r.Y || ry > r.Y + r.Height) continue;

            var server = rows[i];
            var rowR = new UiRect(r.X + padIn, ry, innerW, rowH);
            bool selected = server.Entry.Address == selectedAddr;
            float iconBox = 20f * s, iconY = rowR.Y + (rowH - iconBox) * 0.5f;
            var favR = new UiRect(rowR.X + 6f * s, iconY, iconBox, iconBox);
            var bodyR = new UiRect(rowR.X + ServerIconGutter * s, rowR.Y, rowR.Width - ServerIconGutter * s, rowH);

            bool fav = page.IsFavorite(server);
            var (favHov, _, favClick, _, _) = canvas.Input.Interact(KitMotion.Id(ServerFavScope, i), favR,
                fav ? Loc.Tr("Remove favorite") : Loc.Tr("Favorite"));
            var (rowHov, _, rowClick, rowDbl, _) = canvas.Input.Interact(KitMotion.Id(ServerRowScope, i), bodyR, server.Entry.Address, focusable: true);

            DrawServerRowFrame(canvas, rowR, selected, rowHov || favHov, fav, s);
            DrawStarIcon(canvas.Renderer, favR, fav ? canvas.Tokens.BrassLight : favHov ? canvas.Tokens.Main : canvas.Tokens.GreyedBright with { W = 0.55f }, fav, s);
            DrawServerRow(canvas, page, server, rowR, selected, s);

            if (favClick) toggleFav = server.Entry.Address;
            if (rowClick) clicked = i;
            if (rowDbl) doubleClicked = i;
        }

        canvas.Renderer.PopClip();
        MeitouDialogWidgets.DrawScrollbar(canvas, IdServers, r, contentH);

        if (toggleFav is not null) page.ToggleFavorite(toggleFav);
        if (clicked >= 0) page.Select(rows[clicked].Entry.Address);
        if (doubleClicked < 0) return;

        page.Select(rows[doubleClicked].Entry.Address);
        dialog.Go();
    }

    /// <summary>
    /// A server row's frame: slightly warmer for a favorite, brighter when selected or hovered.
    /// </summary>
    static void DrawServerRowFrame(KitCanvas canvas, UiRect rowR, bool selected, bool hovered, bool favorite, float s)
    {
        var t = canvas.Tokens;
        var fill = selected
            ? UiTokens.Rgba(64, 50, 38, 0.88f)
            : hovered
                ? UiTokens.Rgba(44, 35, 28, 0.65f)
                : favorite
                    ? UiTokens.Rgba(34, 27, 20, 0.62f)
                    : UiTokens.Rgba(20, 16, 13, 0.48f);
        var rim = selected
            ? t.BrassLight with { W = 0.65f }
            : hovered
                ? t.Main with { W = 0.22f }
                : favorite
                    ? t.Brass with { W = 0.30f }
                    : t.PlateRimSoft;
        canvas.Renderer.Rect(rowR, fill, 4f * s, rim, 1f * s);
    }

    /// <summary>
    /// A server's row: its name, then its players, mode, mods, build, last joined and ping; greyed for a server of another build, which cannot
    /// be joined.
    /// </summary>
    static void DrawServerRow(KitCanvas canvas, ServerBrowserPage page, ScannedServer server, UiRect rowR, bool selected, float s)
    {
        var t = canvas.Tokens;
        bool joinable = ServerBrowserPage.Joinable(server);
        var nameColour = !joinable ? t.GreyedBright : selected ? t.PaperLight : t.Main;
        var restColour = joinable ? t.BrassLight : t.GreyedBright with { W = 0.6f };
        string[] cells =
        [
            server.DisplayName, server.PlayersText, Loc.Tr(server.ModeCaption), page.ModsText(server), server.Info.Version,
            page.LastJoinedText(server), server.PingText,
        ];
        DrawServerCells(canvas, rowR, cells, nameColour, restColour, server, s);
    }

    /// <summary>
    /// The name follows the server badges. Other cells align to the right of their columns.
    /// </summary>
    static void DrawServerCells(KitCanvas canvas, UiRect rowR, ReadOnlySpan<string> cells, Vector4 nameColour, Vector4 restColour,
        ScannedServer server, float s)
    {
        float px = 12f * s;
        float lineH = canvas.Renderer.LineHeight(px), y = rowR.Y + (rowR.Height - lineH) * 0.5f, pad = 9f * s;
        var rects = ServerColumnRects(rowR, ServerIconGutter * s, pad, s);
        for (int i = 1; i < cells.Length; i++)
        {
            var cellR = rects[i];
            canvas.DrawRightText(canvas.Renderer.FitText(cells[i], cellR.Width - 6f * s, px), new UiRect(cellR.X, y, cellR.Width, lineH), px, restColour);
        }

        var name = DrawNameIcons(canvas, rects[0], server, s);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(cells[0], name.Width, px), name.X, y, px, nameColour);
    }

    /// <summary>
    /// Return the remaining name column. Hovering the shield changes the tooltip without taking the row's click.
    /// </summary>
    static UiRect DrawNameIcons(KitCanvas canvas, UiRect rowR, ScannedServer server, float s)
    {
        float nameX = rowR.X;
        if (server.IsOfficial)
        {
            float size = 18f * s;
            var badge = new UiRect(nameX, rowR.Y + (rowR.Height - size) * 0.5f, size, size);
            ServerShield.Draw(badge, canvas.Tokens.BrassLight, canvas.Renderer.Triangle);
            if (canvas.Input.Hovers(badge)) canvas.Input.SetTooltip(badge, Loc.Tr(ScannedServer.OfficialTooltip));

            nameX += size + 5f * s;
        }

        if (server.Info.PasswordRequired)
        {
            float lockSize = 13f * s;
            var lockR = new UiRect(nameX, rowR.Y + (rowR.Height - lockSize) * 0.5f, lockSize, lockSize);
            DrawLockIcon(canvas.Renderer, lockR, canvas.Tokens.BrassLight, s);
            nameX += lockSize + 5f * s;
        }

        return rowR with { X = nameX, Width = MathF.Max(0, rowR.Width - (nameX - rowR.X)) };
    }

    /// <summary>
    /// Draws a compact padlock icon inside <paramref name="box"/> for password-protected servers.
    /// </summary>
    static void DrawLockIcon(MeitouUiRenderer renderer, UiRect box, Vector4 colour, float s)
    {
        float stroke = MathF.Max(1.2f * s, 1f);
        float bodyY = box.Y + box.Height * 0.44f, bodyH = box.Height * 0.54f;
        var bodyR = new UiRect(box.X + box.Width * 0.14f, bodyY, box.Width * 0.72f, bodyH);
        renderer.Rect(bodyR, colour with { W = 0.85f }, 1.5f * s);

        float shackleX = box.X + box.Width * 0.28f, shackleW = box.Width * 0.44f, shackleTop = box.Y + box.Height * 0.10f;
        renderer.Line(new(shackleX, bodyY), new(shackleX, shackleTop + 2f * s), stroke, colour);
        renderer.Line(new(shackleX + shackleW, bodyY), new(shackleX + shackleW, shackleTop + 2f * s), stroke, colour);
        renderer.Line(new(shackleX, shackleTop + 2f * s), new(shackleX + shackleW * 0.25f, shackleTop), stroke, colour);
        renderer.Line(new(shackleX + shackleW * 0.25f, shackleTop), new(shackleX + shackleW * 0.75f, shackleTop), stroke, colour);
        renderer.Line(new(shackleX + shackleW * 0.75f, shackleTop), new(shackleX + shackleW, shackleTop + 2f * s), stroke, colour);
    }

    /// <summary>
    /// Draws a small upward or downward sort indicator triangle centred at (<paramref name="cx"/>, <paramref name="cy"/>).
    /// </summary>
    static void DrawSortArrow(MeitouUiRenderer renderer, float cx, float cy, float size, bool ascending, Vector4 colour)
    {
        if (ascending)
            renderer.Triangle(new(cx, cy - size * 0.7f), new(cx + size, cy + size * 0.6f), new(cx - size, cy + size * 0.6f), colour);
        else
            renderer.Triangle(new(cx - size, cy - size * 0.6f), new(cx + size, cy - size * 0.6f), new(cx, cy + size * 0.7f), colour);
    }

    /// <summary>
    /// Draws a compact five-point star icon inside <paramref name="box"/> (filled when <paramref name="filled"/>, outline otherwise).
    /// </summary>
    static void DrawStarIcon(MeitouUiRenderer renderer, UiRect box, Vector4 colour, bool filled, float s)
    {
        float cx = box.X + box.Width * 0.5f, cy = box.Y + box.Height * 0.52f;
        float outerR = box.Width * 0.34f, innerR = outerR * 0.44f;
        Span<Vector2> pts = stackalloc Vector2[10];
        for (int i = 0; i < 10; i++)
        {
            float angle = -MathF.PI * 0.5f + i * MathF.PI / 5f;
            float rad = i % 2 == 0 ? outerR : innerR;
            pts[i] = new(cx + MathF.Cos(angle) * rad, cy + MathF.Sin(angle) * rad);
        }

        if (filled)
        {
            var centre = new Vector2(cx, cy);
            for (int i = 0; i < 10; i++) renderer.Triangle(centre, pts[i], pts[(i + 1) % 10], colour);
            return;
        }

        float stroke = MathF.Max(1.1f * s, 1f);
        for (int i = 0; i < 10; i++) renderer.Line(pts[i], pts[(i + 1) % 10], stroke, colour);
    }

    #endregion

    #region Name row and footer

    /// <summary>
    /// The player's name, on both pages, above the footer.
    /// </summary>
    static void DrawNameRow(KitCanvas canvas, MultiplayerDialog dialog, UiRect winR, float s)
    {
        float y = winR.Y + winR.Height - (FooterHeight + LabelHeight + FieldHeight + 14f) * s;
        var rowR = new UiRect(winR.X + Pad * s, y, LeftWidth * s, (LabelHeight + FieldHeight) * s);
        DrawBox(canvas, dialog, IdName, MultiplayerDialog.NameBox, Loc.Tr("Your name"), "", rowR, s);
    }

    /// <summary>
    /// The footer: the status strip on the left, Join IP (on the Join page), Cancel and Host or Join on the right (waiting while a server starts).
    /// </summary>
    static void DrawFooter(KitCanvas canvas, MultiplayerDialog dialog, UiRect winR, float s)
    {
        float footH = FooterHeight * s, footY = winR.Y + winR.Height - footH;
        canvas.Rule(winR.X + 1f, footY, winR.Width - 2f);

        float btnH = 30f * s, btnY = footY + (footH - btnH) * 0.5f, goW = 140f * s, cancelW = 104f * s, joinIpW = 112f * s, gap = 8f * s;
        var goR = new UiRect(winR.X + winR.Width - Pad * s - goW, btnY, goW, btnH);
        var cancelR = new UiRect(goR.X - gap - cancelW, btnY, cancelW, btnH);
        float statusRight = cancelR.X - gap;
        if (!dialog.Hosting)
        {
            var joinIpR = new UiRect(cancelR.X - gap - joinIpW, btnY, joinIpW, btnH);
            statusRight = joinIpR.X - gap;
            if (canvas.ForgedButton(IdJoinIp, joinIpR, Loc.Tr("Join IP"), disabled: dialog.Starting, fontSize: 12f)) dialog.OpenJoinIpPrompt();
        }

        var statusR = new UiRect(winR.X + Pad * s, footY + 6f * s, statusRight - winR.X - Pad * s, footH - 12f * s);
        DrawStatus(canvas, dialog, statusR, s);

        if (canvas.ForgedButton(IdCancel, cancelR, Loc.Tr("Cancel"), fontSize: 12f)) dialog.Close();

        string action = dialog.Hosting ? Loc.Tr("Host") : Loc.Tr("Join");
        if (canvas.PaperButton(IdGo, goR, action, disabled: dialog.Starting, fontSize: 13f)) dialog.Go();
    }

    /// <summary>
    /// The status: while a server starts, its line over a brass shimmer sweeping a sunken strip; else the last message, an error in the bad
    /// colour.
    /// </summary>
    static void DrawStatus(KitCanvas canvas, MultiplayerDialog dialog, UiRect r, float s)
    {
        var (text, error) = dialog.Status;
        if (dialog.Starting) DrawShimmer(canvas, r, s);
        if (text.Length == 0) return;

        var colour = error ? canvas.Tokens.BadBright : dialog.Starting ? canvas.Tokens.PaperLight : canvas.Tokens.BrassLight;
        DrawWrapped(canvas, text, new UiRect(r.X + 8f * s, r.Y, r.Width - 16f * s, r.Height), 11.5f * s, colour, centred: true);
    }

    /// <summary>
    /// A sunken strip with a brass band sweeping across it, over and over (an indeterminate progress bar).
    /// </summary>
    static void DrawShimmer(KitCanvas canvas, UiRect r, float s)
    {
        canvas.Well(r, 4f);

        float band = r.Width * 0.28f;
        float phase = canvas.Motion.Time * 0.7f % 1f;
        float x = r.X - band + phase * (r.Width + band);
        canvas.Renderer.PushClip(r);
        canvas.Renderer.Rect(new UiRect(x, r.Y + 1f, band, r.Height - 2f), canvas.Tokens.Brass with { W = 0.28f }, 4f * s);
        canvas.Renderer.PopClip();
    }

    #endregion

    #region Shared pieces

    /// <summary>
    /// A field's caption over <paramref name="r"/>; returns the rest of <paramref name="r"/> under it.
    /// </summary>
    static UiRect DrawLabel(KitCanvas canvas, string caption, UiRect r, float s)
    {
        float px = 11f * s, labelH = LabelHeight * s;
        canvas.Renderer.DrawText(caption, r.X + 1f * s, r.Y + (labelH - canvas.Renderer.LineHeight(px)) * 0.5f, px, canvas.Tokens.BrassLight,
            0.8f * s, uppercase: true);

        return new UiRect(r.X, r.Y + labelH, r.Width, MathF.Max(10f, r.Height - labelH));
    }

    /// <summary>
    /// A captioned text box editing the dialog's box <paramref name="box"/> (<paramref name="masked"/>: a star per character).
    /// </summary>
    static void DrawBox(KitCanvas canvas, MultiplayerDialog dialog, ulong id, string box, string caption, string placeholder, UiRect r, float s,
        bool masked = false)
    {
        var fieldR = DrawLabel(canvas, caption, r, s);
        fieldR = fieldR with { Height = FieldHeight * s };

        string before = dialog.Text(box);
        string typed = MeitouDialogWidgets.DrawTextInput(canvas, id, fieldR, before, placeholder, s, 13f, masked);
        if (typed != before) dialog.SetText(box, typed);
    }

    /// <summary>
    /// <paramref name="text"/> wrapped in <paramref name="r"/>, as many lines as fit (<paramref name="centred"/>: the lines centred vertically).
    /// </summary>
    static void DrawWrapped(KitCanvas canvas, string text, UiRect r, float px, System.Numerics.Vector4 colour, bool centred = false)
    {
        var lines = canvas.Renderer.WrapText(text, r.Width, px);
        float lineH = canvas.Renderer.LineHeight(px) + 1f;
        int count = Math.Max(1, Math.Min(lines.Count, (int)(r.Height / lineH)));
        float y = centred ? r.Y + (r.Height - count * lineH) * 0.5f : r.Y;
        for (int i = 0; i < count && i < lines.Count; i++) canvas.Renderer.DrawText(lines[i], r.X, y + i * lineH, px, colour);
    }

    #endregion
}
