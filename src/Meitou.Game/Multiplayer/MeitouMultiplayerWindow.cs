using System.Globalization;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Title;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The Multiplayer window in the Meitou UI (docs/meitou-ui.md): the state and actions of <see cref="MultiplayerDialog"/> drawn on
/// <see cref="KitCanvas"/> as a floating rust plate that fades and glides in, with the Host and Join pages on a segmented switch (the page fades and slides across when it
/// changes), the games to host and the recent servers as selectable rows, the settings as forged switches and wells, and a status strip whose brass
/// shimmer runs while a server starts. Its boxes' texts live in the dialog's screen, so both UIs read the same ones.
/// </summary>
internal sealed class MeitouMultiplayerWindow
{
    #region Constants and state

    /// <summary>
    /// Logical window dimensions (the title dialogs' 16:9 unit density, <see cref="MeitouDialogWidgets.ComputeScale"/>).
    /// </summary>
    const float LogicalWidth = 860f, LogicalHeight = 656f;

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
        IdCoopMaxSquads = KitMotion.Id(0x8C31u);

    /// <summary>
    /// The row scopes of the two lists.
    /// </summary>
    const uint GameRowScope = 0x8C10u, RecentRowScope = 0x8C20u;

    /// <summary>
    /// The text boxes, by id: the dialog's box each edits.
    /// </summary>
    static readonly (ulong Id, string Box)[] Boxes =
    [
        (IdPort, MultiplayerDialog.PortBox), (IdPassword, MultiplayerDialog.AdminPasswordBox), (IdAddress, MultiplayerDialog.AddressBox),
        (IdName, MultiplayerDialog.NameBox), (IdMaxPlayers, MultiplayerDialog.MaxPlayersBox),
        (IdCharsPerPlayer, MultiplayerDialog.CharsPerPlayerBox), (IdCoopFactionSize, MultiplayerDialog.CoopFactionSizeBox),
        (IdCoopSquadSize, MultiplayerDialog.CoopSquadSizeBox), (IdCoopMaxSquads, MultiplayerDialog.CoopMaxSquadsBox),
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
    /// The page shown last frame (true: Host), to start the page change.
    /// </summary>
    bool _shownHostPage = true;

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
    /// The Host / Join switch under the header (it waits while a server starts).
    /// </summary>
    static void DrawPageSwitch(KitCanvas canvas, MultiplayerDialog dialog, UiRect winR, float s)
    {
        var switchR = new UiRect(winR.X + Pad * s, winR.Y + (HeaderHeight + 12f) * s, 320f * s, FieldHeight * s);
        string[] pages = [Loc.Tr("Host game"), Loc.Tr("Join game")];
        int chosen = canvas.SegmentedSwitch(IdPages, switchR, pages, dialog.HostPage ? 0 : 1);
        if (chosen != (dialog.HostPage ? 0 : 1)) dialog.ChoosePage(chosen == 0);
    }

    /// <summary>
    /// The page shown, fading and sliding in from the side it comes from when it changes.
    /// </summary>
    void DrawPage(KitCanvas canvas, PlayerInterface player, MultiplayerDialog dialog, UiRect bodyR, float s)
    {
        if (dialog.HostPage != _shownHostPage) (_shownHostPage, _pageProgress) = (dialog.HostPage, 0f);
        _pageProgress = canvas.Motion.Advance(_pageProgress, PageDuration);

        float ease = 1f - MathF.Pow(1f - _pageProgress, 3f);
        float slide = (1f - ease) * PageSlidePx * s * (dialog.HostPage ? -1f : 1f);
        var pageR = bodyR with { X = bodyR.X + slide };

        canvas.Renderer.PushOpacity(ease);
        if (dialog.HostPage) DrawHostPage(canvas, player, dialog, pageR, s);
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
    /// (only with a choice) and the admin password.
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

        DrawPassword(canvas, dialog, rowR, s);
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
        int current = dialog.Settings.Mode == "clans" ? 1 : 0;
        int chosen = canvas.SegmentedSwitch(IdMode, fieldR, [Loc.Tr("Co-op"), Loc.Tr("Clans")], current);
        if (chosen != current) dialog.Settings.Mode = chosen == 1 ? "clans" : "coop";
    }

    /// <summary>
    /// Character and squad limits for the selected mode: Co-op total faction, squad size and max squads, or Clans characters per player.
    /// </summary>
    static void DrawCharacterCaps(KitCanvas canvas, MultiplayerDialog dialog, UiRect r, float s)
    {
        if (dialog.Settings.Mode == "clans")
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

        string action = dialog.HostPage ? Loc.Tr("Host") : Loc.Tr("Join");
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
