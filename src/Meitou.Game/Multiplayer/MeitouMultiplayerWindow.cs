using System.Globalization;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Title;
using Meitou.Game.Ui.Kit;
using Meitou.Online;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The Multiplayer window in the Meitou UI (docs/meitou-ui.md): the state and actions of <see cref="MultiplayerDialog"/> drawn on
/// <see cref="KitCanvas"/> as a floating rust plate that fades and glides in, with the Host, Server rules, Servers and Join pages on a segmented
/// switch (the page fades and slides across when it changes), the games to host, the server's rules, the public servers and the recent servers
/// as selectable rows, the settings as forged switches and wells, and a status strip whose brass shimmer runs while a server starts. Its
/// boxes' texts live in the dialog's screen, so both UIs read the same ones.
/// </summary>
internal sealed class MeitouMultiplayerWindow
{
    #region Constants and state

    /// <summary>
    /// Logical window dimensions (the title dialogs' 16:9 unit density, <see cref="MeitouDialogWidgets.ComputeScale"/>).
    /// </summary>
    const float LogicalWidth = 860f, LogicalHeight = 718f;

    /// <summary>
    /// Layout proportions in logical pixels.
    /// </summary>
    const float HeaderHeight = 42f, FooterHeight = 48f, Pad = 14f, LeftWidth = 400f, ColumnGap = 16f, LabelHeight = 18f, FieldHeight = 30f;

    /// <summary>
    /// Open/close timings (seconds), the open's glide and the page change's slide (logical pixels), as the title dialogs'.
    /// </summary>
    const float OpenDuration = 0.22f, CloseDuration = 0.13f, OpenSlidePx = 28f, PageDuration = 0.18f, PageSlidePx = 18f;

    /// <summary>
    /// Stable widget ids for <see cref="KitInput"/>.
    /// </summary>
    static readonly ulong IdClose = KitMotion.Id(0x8C00u), IdPages = KitMotion.Id(0x8C01u), IdGames = KitMotion.Id(0x8C02u),
        IdStart = KitMotion.Id(0x8C03u), IdPort = KitMotion.Id(0x8C04u), IdMode = KitMotion.Id(0x8C05u), IdTransport = KitMotion.Id(0x8C06u),
        IdPassword = KitMotion.Id(0x8C07u), IdAddress = KitMotion.Id(0x8C08u), IdRecent = KitMotion.Id(0x8C09u), IdName = KitMotion.Id(0x8C0Au),
        IdCancel = KitMotion.Id(0x8C0Bu), IdGo = KitMotion.Id(0x8C0Cu), IdMaxPlayers = KitMotion.Id(0x8C0Du),
        IdCharsPerPlayer = KitMotion.Id(0x8C0Eu), IdCoopFactionSize = KitMotion.Id(0x8C0Fu), IdCoopSquadSize = KitMotion.Id(0x8C30u),
        IdCoopMaxSquads = KitMotion.Id(0x8C31u), IdRules = KitMotion.Id(0x8C32u), IdRuleSwitch = KitMotion.Id(0x8C33u),
        IdRuleValue = KitMotion.Id(0x8C34u), IdPublic = KitMotion.Id(0x8C35u), IdServerName = KitMotion.Id(0x8C36u),
        IdServers = KitMotion.Id(0x8C37u), IdServerSearch = KitMotion.Id(0x8C38u), IdServerSearchClear = KitMotion.Id(0x8C39u),
        IdHideFull = KitMotion.Id(0x8C3Au), IdHideBuilds = KitMotion.Id(0x8C3Bu), IdRefresh = KitMotion.Id(0x8C3Cu);

    /// <summary>
    /// The row scopes of the four lists.
    /// </summary>
    const uint GameRowScope = 0x8C10u, RecentRowScope = 0x8C20u, RuleRowScope = 0x8C40u, ServerRowScope = 0x8C50u;

    /// <summary>
    /// The text boxes, by id: the dialog's box each edits.
    /// </summary>
    static readonly (ulong Id, string Box)[] Boxes =
    [
        (IdPort, MultiplayerDialog.PortBox), (IdPassword, MultiplayerDialog.AdminPasswordBox), (IdAddress, MultiplayerDialog.AddressBox),
        (IdName, MultiplayerDialog.NameBox), (IdMaxPlayers, MultiplayerDialog.MaxPlayersBox),
        (IdCharsPerPlayer, MultiplayerDialog.CharsPerPlayerBox), (IdCoopFactionSize, MultiplayerDialog.CoopFactionSizeBox),
        (IdCoopSquadSize, MultiplayerDialog.CoopSquadSizeBox), (IdCoopMaxSquads, MultiplayerDialog.CoopMaxSquadsBox),
        (IdRuleValue, ServerRulesPage.ValueBox), (IdServerName, MultiplayerDialog.ServerNameBox), (IdServerSearch, ServerBrowserPage.SearchBox),
    ];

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
    MultiplayerPage _shownPage = MultiplayerPage.Host;

    /// <summary>
    /// The side the page shown slid in from: -1 the left, 1 the right.
    /// </summary>
    float _slideFrom = -1f;

    #endregion

    #region Entry points

    /// <summary>
    /// Draws the window while the dialog is open (and its close fade after); true when drawn. Also steps a server that is starting.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH)
    {
        var dialog = player.MultiplayerDialog;
        bool isOpen = player.UiVisible && dialog.IsOpen;
        if (!isOpen && Boxes.Any(b => b.Id == canvas.Input.EditingId)) canvas.Input.CancelEdit();
        if (isOpen) dialog.Step();

        _openProgress = canvas.Motion.Advance(_openProgress, isOpen ? OpenDuration : -CloseDuration);
        if (_openProgress <= 0.001f) return false;

        float prevScale = canvas.Scale;
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float s = MeitouDialogWidgets.ComputeScale(viewportW, viewportH, LogicalWidth, LogicalHeight);
        canvas.Scale = s;
        canvas.Input.BlockedByWindow = !isOpen || player.FaithfulScreens.IsOpen("message");

        DrawWindow(canvas, player, dialog, viewportW, viewportH, isOpen, s);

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
        if (Boxes.Any(b => b.Id == input.EditingId))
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
    /// The Host / Server rules / Servers / Join switch under the header (it waits while a server starts).
    /// </summary>
    static void DrawPageSwitch(KitCanvas canvas, MultiplayerDialog dialog, UiRect winR, float s)
    {
        var switchR = new UiRect(winR.X + Pad * s, winR.Y + (HeaderHeight + 12f) * s, 620f * s, FieldHeight * s);
        string[] pages = [Loc.Tr("Host game"), Loc.Tr("Server rules"), Loc.Tr("Servers"), Loc.Tr("Join game")];
        int shown = (int)dialog.Page;
        int chosen = canvas.SegmentedSwitch(IdPages, switchR, pages, shown);
        if (chosen != shown) dialog.ChoosePage((MultiplayerPage)chosen);
    }

    /// <summary>
    /// The page shown, fading and sliding in from the side it comes from when it changes.
    /// </summary>
    void DrawPage(KitCanvas canvas, PlayerInterface player, MultiplayerDialog dialog, UiRect bodyR, float s)
    {
        if (dialog.Page != _shownPage) (_slideFrom, _shownPage, _pageProgress) = (dialog.Page < _shownPage ? -1f : 1f, dialog.Page, 0f);
        _pageProgress = canvas.Motion.Advance(_pageProgress, PageDuration);

        float ease = 1f - MathF.Pow(1f - _pageProgress, 3f);
        float slide = (1f - ease) * PageSlidePx * s * _slideFrom;
        var pageR = bodyR with { X = bodyR.X + slide };

        canvas.Renderer.PushOpacity(ease);
        if (dialog.Page == MultiplayerPage.Host) DrawHostPage(canvas, player, dialog, pageR, s);
        else if (dialog.Page == MultiplayerPage.Rules) DrawRulesPage(canvas, dialog.Rules, pageR, s);
        else if (dialog.Page == MultiplayerPage.Servers) DrawServersPage(canvas, dialog, pageR, s);
        else DrawJoinPage(canvas, dialog, pageR, s);
        canvas.Renderer.PopOpacity();
    }

    #endregion

    #region Host page

    /// <summary>
    /// The Host page: the games to host on the left, the server's settings on the right.
    /// </summary>
    static void DrawHostPage(KitCanvas canvas, PlayerInterface player, MultiplayerDialog dialog, UiRect r, float s)
    {
        float leftW = LeftWidth * s, gap = ColumnGap * s;
        DrawGames(canvas, player, dialog, new UiRect(r.X, r.Y, leftW, r.Height), s);
        DrawHostSettings(canvas, player, dialog, new UiRect(r.X + leftW + gap, r.Y, r.Width - leftW - gap, r.Height), s);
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
    /// Character and squad limits for the selected mode: Co-op total faction, squad size and max squads, or Clans characters per player.
    /// </summary>
    static void DrawCharacterCaps(KitCanvas canvas, MultiplayerDialog dialog, UiRect r, float s)
    {
        if (dialog.HostedMode == "clans")
        {
            DrawBox(canvas, dialog, IdCharsPerPlayer, MultiplayerDialog.CharsPerPlayerBox, Loc.Tr("Characters per player"),
                Simulation.ServerScaling.DefaultCharactersPerPlayer.ToString(CultureInfo.InvariantCulture), r with { Width = 180f * s }, s);
            return;
        }

        float gap = 10f * s;
        float colW = (r.Width - gap * 2f) / 3f;
        DrawBox(canvas, dialog, IdCoopFactionSize, MultiplayerDialog.CoopFactionSizeBox, Loc.Tr("Max faction size"),
            Simulation.ServerScaling.DefaultCoopMaxFactionSize.ToString(CultureInfo.InvariantCulture), r with { Width = colW }, s);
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
    /// The admin password, typed as stars, with what it does under it.
    /// </summary>
    static void DrawPassword(KitCanvas canvas, MultiplayerDialog dialog, UiRect r, float s)
    {
        DrawBox(canvas, dialog, IdPassword, MultiplayerDialog.AdminPasswordBox, Loc.Tr("Admin password"), Loc.Tr("None"), r, s, masked: true);

        float hintPx = 11f * s;
        string hint = Loc.Tr("Players who type it in the F10 menu may use the cheats. You are admin as the host.");
        DrawWrapped(canvas, hint, new UiRect(r.X, r.Y + r.Height + 5f * s, r.Width, 32f * s), hintPx, canvas.Tokens.GreyedBright);
    }

    #endregion

    #region Server rules page

    /// <summary>
    /// The height of a rule's row and of the selected rule's editor under the list, in logical pixels.
    /// </summary>
    const float RuleRowHeight = 28f, RuleEditorHeight = 88f;

    /// <summary>
    /// The Server rules page: the rules with their values as rows, and the selected rule's switch or box with its hint under them.
    /// </summary>
    static void DrawRulesPage(KitCanvas canvas, ServerRulesPage rules, UiRect r, float s)
    {
        float editorH = RuleEditorHeight * s, gap = 10f * s;
        var listR = DrawLabel(canvas, Loc.Tr("Server rules"), r with { Height = r.Height - editorH - gap }, s);
        var all = ServerRules.All;
        canvas.Well(listR, 6f);

        var (clicked, _) = MeitouDialogWidgets.DrawRowList(canvas, IdRules, RuleRowScope, listR, all.Count, RuleRowHeight * s,
            i => all[i] == rules.Selected, (i, rowR, selected) => DrawRuleRow(canvas, rules, all[i], rowR, selected, s), s);
        if (clicked >= 0) rules.Select(all[clicked].Key);

        DrawRuleEditor(canvas, rules, new UiRect(r.X, r.Y + r.Height - editorH, r.Width, editorH), s);
    }

    /// <summary>
    /// A rule's row: its name, and its value at the right (brass when the host set it, greyed with the name for a rule the chosen mode has no
    /// use for).
    /// </summary>
    static void DrawRuleRow(KitCanvas canvas, ServerRulesPage rules, ServerRule rule, UiRect rowR, bool selected, float s)
    {
        var t = canvas.Tokens;
        bool live = rules.Live(rule);
        float px = 12f * s, valueW = 170f * s, y = rowR.Y + (rowR.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        var nameColour = !live ? t.GreyedBright : selected ? t.PaperLight : t.Main;
        string name = canvas.Renderer.FitText(Loc.Tr(rule.Caption), rowR.Width - valueW - 24f * s, px);
        canvas.Renderer.DrawText(name, rowR.X + 9f * s, y, px, nameColour);

        var valueColour = !live ? t.GreyedBright with { W = 0.6f } : rules.IsSet(rule) ? t.BrassLight : t.GreyedBright;
        var valueR = new UiRect(rowR.X + rowR.Width - valueW - 9f * s, y, valueW, canvas.Renderer.LineHeight(px));
        canvas.DrawRightText(canvas.Renderer.FitText(rules.Shown(rule), valueW, px), valueR, px, valueColour);
    }

    /// <summary>
    /// The selected rule under the list: its name over its Off / On switch or its box (the server's own number where the box is empty), with
    /// what the rule does beside it. A rule the chosen mode has no use for has its switch greyed and no box.
    /// </summary>
    static void DrawRuleEditor(KitCanvas canvas, ServerRulesPage rules, UiRect r, float s)
    {
        var rule = rules.Selected;
        float fieldW = (rule.Kind == ServerRuleKind.Text ? 360f : 200f) * s, gap = 16f * s;
        var fieldR = DrawLabel(canvas, Loc.Tr(rule.Caption), r with { Width = fieldW }, s) with { Height = FieldHeight * s };
        if (rule.Kind == ServerRuleKind.Switch) DrawRuleSwitch(canvas, rules, rule, fieldR);
        else if (rules.Live(rule)) DrawRuleBox(canvas, rules, rule, fieldR, s);

        var hintR = new UiRect(r.X + fieldW + gap, r.Y + LabelHeight * s, r.Width - fieldW - gap, r.Height - LabelHeight * s);
        DrawWrapped(canvas, rules.Hint(rule), hintR, 11.5f * s, canvas.Tokens.GreyedBright);
    }

    /// <summary>
    /// The selected switch: Off or On, greyed for a rule the chosen mode has no use for.
    /// </summary>
    static void DrawRuleSwitch(KitCanvas canvas, ServerRulesPage rules, ServerRule rule, UiRect fieldR)
    {
        bool live = rules.Live(rule);
        int current = live && rules.IsOn(rule) ? 1 : 0;
        int chosen = canvas.SegmentedSwitch(IdRuleSwitch, fieldR, [Loc.Tr("Off"), Loc.Tr("On")], current, _ => !live);
        if (chosen != current) rules.SetOn(chosen == 1);
    }

    /// <summary>
    /// The selected number's or text's box, kept as it is typed.
    /// </summary>
    static void DrawRuleBox(KitCanvas canvas, ServerRulesPage rules, ServerRule rule, UiRect fieldR, float s)
    {
        string before = ServerRules.Value(rules.Settings, rule);
        string typed = MeitouDialogWidgets.DrawTextInput(canvas, IdRuleValue, fieldR, before, rule.Default, s);
        if (typed != before) rules.Typed(typed);
    }

    #endregion

    #region Servers page

    /// <summary>
    /// The height of a server's row and of the column captions over the list, in logical pixels.
    /// </summary>
    const float ServerRowHeight = 28f, ServerHeaderHeight = 20f;

    /// <summary>
    /// The widths of a server's columns after its name, in logical pixels: players, mode, mods, build, ping.
    /// </summary>
    static readonly float[] ServerColumns = [70f, 80f, 120f, 100f, 50f];

    /// <summary>
    /// The Servers page: the search box, the filters and Refresh over the public servers, each a row of its name, players, mode, mods, build and
    /// ping. A click selects a server, a double click joins it.
    /// </summary>
    static void DrawServersPage(KitCanvas canvas, MultiplayerDialog dialog, UiRect r, float s)
    {
        var page = dialog.Browser;
        DrawServerTools(canvas, dialog, page, new UiRect(r.X, r.Y, r.Width, FieldHeight * s), s);

        float top = r.Y + (FieldHeight + 8f) * s;
        string summary = canvas.Renderer.FitText(page.Summary, r.Width, 11f * s);
        var listR = DrawLabel(canvas, summary, new UiRect(r.X, top, r.Width, r.Y + r.Height - top), s);
        canvas.Well(listR, 6f);

        var grey = canvas.Tokens.GreyedBright;
        string[] captions = [Loc.Tr("Name"), Loc.Tr("Players"), Loc.Tr("Mode"), Loc.Tr("Mods"), Loc.Tr("Build"), Loc.Tr("Ping")];
        var captionsR = new UiRect(listR.X + 5f * s, listR.Y + 2f * s, listR.Width - 10f * s, ServerHeaderHeight * s);
        DrawServerCells(canvas, captionsR, captions, 10.5f * s, grey, grey, s);

        var rowsR = listR with { Y = listR.Y + ServerHeaderHeight * s, Height = listR.Height - ServerHeaderHeight * s };
        DrawServerRows(canvas, dialog, page, rowsR, s);
    }

    /// <summary>
    /// The row over the list: the search box, the two filters and Refresh (waiting while the list is read).
    /// </summary>
    static void DrawServerTools(KitCanvas canvas, MultiplayerDialog dialog, ServerBrowserPage page, UiRect r, float s)
    {
        float gap = 8f * s, searchW = 250f * s, fullW = 130f * s, buildsW = 200f * s, refreshW = 110f * s;
        string before = dialog.Text(ServerBrowserPage.SearchBox);
        var searchR = r with { Width = searchW };
        string typed = MeitouDialogWidgets.DrawSearchBox(canvas, IdServerSearch, IdServerSearchClear, searchR, before, Loc.Tr("Search"), s);
        if (typed != before) dialog.SetText(ServerBrowserPage.SearchBox, typed);

        var fullR = r with { X = r.X + searchW + gap, Width = fullW };
        if (canvas.StanceToggle(IdHideFull, fullR, Loc.Tr("Hide full"), page.HideFull)) page.Toggle(builds: false);

        var buildsR = r with { X = fullR.X + fullW + gap, Width = buildsW };
        if (canvas.StanceToggle(IdHideBuilds, buildsR, Loc.Tr("Hide other builds"), page.HideOtherBuilds)) page.Toggle(builds: true);

        var refreshR = r with { X = r.X + r.Width - refreshW, Width = refreshW };
        if (canvas.ForgedButton(IdRefresh, refreshR, Loc.Tr("Refresh"), disabled: page.Scan.Loading, fontSize: 12f)) page.Scan.Refresh();
    }

    /// <summary>
    /// The servers as rows; with none, why the list is empty.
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

        string selected = page.SelectedAddress;
        var (clicked, doubleClicked) = MeitouDialogWidgets.DrawRowList(canvas, IdServers, ServerRowScope, r, rows.Count, ServerRowHeight * s,
            i => rows[i].Entry.Address == selected, (i, rowR, isSelected) => DrawServerRow(canvas, page, rows[i], rowR, isSelected, s), s);
        if (clicked >= 0) page.Select(rows[clicked].Entry.Address);
        if (doubleClicked < 0) return;

        page.Select(rows[doubleClicked].Entry.Address);
        dialog.Go();
    }

    /// <summary>
    /// A server's row: its name, then its players, mode, mods, build and ping; greyed for a server of another build, which cannot be joined.
    /// </summary>
    static void DrawServerRow(KitCanvas canvas, ServerBrowserPage page, ScannedServer server, UiRect rowR, bool selected, float s)
    {
        var t = canvas.Tokens;
        bool joinable = ServerBrowserPage.Joinable(server);
        var nameColour = !joinable ? t.GreyedBright : selected ? t.PaperLight : t.Main;
        var restColour = joinable ? t.BrassLight : t.GreyedBright with { W = 0.6f };
        string[] cells =
        [
            server.Info.Name, server.PlayersText, Loc.Tr(server.ModeCaption), page.ModsText(server), server.Info.Version, server.PingText,
        ];
        DrawServerCells(canvas, rowR, cells, 12f * s, nameColour, restColour, s);
    }

    /// <summary>
    /// A row's cells: the first (the name) from the left in what the columns leave, the others each right-aligned in its column
    /// (<see cref="ServerColumns"/>), every text cut to its room.
    /// </summary>
    static void DrawServerCells(KitCanvas canvas, UiRect rowR, ReadOnlySpan<string> cells, float px, System.Numerics.Vector4 nameColour,
        System.Numerics.Vector4 restColour, float s)
    {
        float lineH = canvas.Renderer.LineHeight(px), y = rowR.Y + (rowR.Height - lineH) * 0.5f, pad = 9f * s;
        float right = rowR.X + rowR.Width - pad;
        for (int i = cells.Length - 1; i >= 1; i--)
        {
            float width = ServerColumns[i - 1] * s;
            canvas.DrawRightText(canvas.Renderer.FitText(cells[i], width - 6f * s, px), new UiRect(right - width, y, width, lineH), px, restColour);
            right -= width;
        }

        canvas.Renderer.DrawText(canvas.Renderer.FitText(cells[0], right - rowR.X - pad * 2f, px), rowR.X + pad, y, px, nameColour);
    }

    #endregion

    #region Join page

    /// <summary>
    /// The Join page: the address with what it takes, then the servers joined last.
    /// </summary>
    static void DrawJoinPage(KitCanvas canvas, MultiplayerDialog dialog, UiRect r, float s)
    {
        var addressR = new UiRect(r.X, r.Y, r.Width, (LabelHeight + FieldHeight) * s);
        DrawBox(canvas, dialog, IdAddress, MultiplayerDialog.AddressBox, Loc.Tr("Server address"), "host:port", addressR, s);

        float hintPx = 11f * s;
        var hintR = new UiRect(r.X, addressR.Y + addressR.Height + 5f * s, r.Width, 18f * s);
        DrawWrapped(canvas, Loc.Tr("An address (host:port), an invite link or a +connect text."), hintR, hintPx, canvas.Tokens.GreyedBright);

        float top = hintR.Y + hintR.Height + 12f * s;
        DrawRecent(canvas, dialog, new UiRect(r.X, top, r.Width, r.Y + r.Height - top), s);
    }

    /// <summary>
    /// The servers joined last, the newest first: a click puts one in the address box, a double click joins it.
    /// </summary>
    static void DrawRecent(KitCanvas canvas, MultiplayerDialog dialog, UiRect r, float s)
    {
        var listR = DrawLabel(canvas, Loc.Tr("Recent servers"), r, s);
        var recent = dialog.Settings.Recent;
        canvas.Well(listR, 6f);
        if (recent.Count == 0)
        {
            canvas.DrawCenteredText(Loc.Tr("No servers joined yet."), listR, 12f * s, canvas.Tokens.GreyedBright);
            return;
        }

        string typed = dialog.Text(MultiplayerDialog.AddressBox).Trim();
        var (clicked, doubleClicked) = MeitouDialogWidgets.DrawRowList(canvas, IdRecent, RecentRowScope, listR, recent.Count, 40f * s,
            i => string.Equals(recent[i].Address, typed, StringComparison.OrdinalIgnoreCase),
            (i, rowR, selected) => MeitouDialogWidgets.DrawTwoLineRow(canvas, recent[i].Address, JoinedText(recent[i]), rowR, selected, s), s);

        if (clicked >= 0) dialog.SetText(MultiplayerDialog.AddressBox, recent[clicked].Address);
        if (doubleClicked < 0) return;

        dialog.SetText(MultiplayerDialog.AddressBox, recent[doubleClicked].Address);
        dialog.Go();
    }

    /// <summary>
    /// When a recent server was joined, in local time.
    /// </summary>
    static string JoinedText(RecentServer server) =>
        Loc.Tr("Joined {1}", server.UsedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));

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
    /// The footer: the status strip on the left, Cancel and Host or Join on the right (waiting while a server starts).
    /// </summary>
    static void DrawFooter(KitCanvas canvas, MultiplayerDialog dialog, UiRect winR, float s)
    {
        float footH = FooterHeight * s, footY = winR.Y + winR.Height - footH;
        canvas.Rule(winR.X + 1f, footY, winR.Width - 2f);

        float btnH = 30f * s, btnY = footY + (footH - btnH) * 0.5f, goW = 140f * s, cancelW = 104f * s, gap = 8f * s;
        var goR = new UiRect(winR.X + winR.Width - Pad * s - goW, btnY, goW, btnH);
        var cancelR = new UiRect(goR.X - gap - cancelW, btnY, cancelW, btnH);
        var statusR = new UiRect(winR.X + Pad * s, footY + 6f * s, cancelR.X - gap - winR.X - Pad * s, footH - 12f * s);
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
