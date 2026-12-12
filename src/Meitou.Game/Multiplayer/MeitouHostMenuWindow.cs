using System.Globalization;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Title;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The host's menu in the Meitou UI (docs/meitou-ui.md): the state and actions of <see cref="HostMenuWindow"/> drawn on <see cref="KitCanvas"/> as a
/// floating rust plate that fades and glides in. The players are cards with their faction, a ping coloured by how good it is and their own Kick
/// button; the players' mode is a switch with what each mode means under it; the saves are rows (a click puts the name in the box to overwrite it, a
/// double click loads it after asking); Kick asks first; Save, Quick save and Load sit by the name box; the server's last answer fades in at the foot.
/// </summary>
internal sealed class MeitouHostMenuWindow
{
    #region Constants and state

    /// <summary>
    /// Logical window dimensions (the title dialogs' unit density, <see cref="MeitouDialogWidgets.ComputeScale"/>).
    /// </summary>
    const float LogicalWidth = 900f, LogicalHeight = 560f;

    /// <summary>
    /// Layout proportions in logical pixels.
    /// </summary>
    const float HeaderHeight = 42f, FooterHeight = 48f, Pad = 14f, LeftWidth = 420f, ColumnGap = 16f, LabelHeight = 18f, FieldHeight = 30f,
        PlayerRowHeight = 44f;

    /// <summary>
    /// Open/close timings (seconds) and the open's glide (logical pixels), as the title dialogs'; how long a new status takes to fade in.
    /// </summary>
    const float OpenDuration = 0.22f, CloseDuration = 0.13f, OpenSlidePx = 28f, StatusFade = 0.25f;

    /// <summary>
    /// Pings up to the first are good, up to the second fair; slower ones are bad.
    /// </summary>
    const int GoodPingMs = 100, FairPingMs = 200;

    /// <summary>
    /// Stable widget ids for <see cref="KitInput"/>.
    /// </summary>
    static readonly ulong IdClose = KitMotion.Id(0x8D00u), IdPlayersScroll = KitMotion.Id(0x8D01u), IdMode = KitMotion.Id(0x8D02u),
        IdSaves = KitMotion.Id(0x8D03u), IdSaveName = KitMotion.Id(0x8D04u), IdSave = KitMotion.Id(0x8D05u), IdQuickSave = KitMotion.Id(0x8D06u),
        IdLoad = KitMotion.Id(0x8D07u), IdCloseButton = KitMotion.Id(0x8D08u), IdGivePlayer = KitMotion.Id(0x8D09u),
        IdGiveFaction = KitMotion.Id(0x8D0Au), IdGive = KitMotion.Id(0x8D0Bu);

    /// <summary>
    /// The scopes of the players' Kick and Allow buttons and of the save rows.
    /// </summary>
    const uint KickScope = 0x8D10u, SaveRowScope = 0x8D20u, AllowScope = 0x8D30u;

    /// <summary>
    /// Open/close progress (0..1).
    /// </summary>
    float _openProgress;

    /// <summary>
    /// The status shown, to start its fade when it changes.
    /// </summary>
    string _shownStatus = "";

    /// <summary>
    /// How far <see cref="_shownStatus"/> has faded in (0..1).
    /// </summary>
    float _statusProgress;

    #endregion

    #region Entry points

    /// <summary>
    /// Draws the window while the host menu is open (and its close fade after); true when drawn. Also asks the server for the lists.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH)
    {
        var menu = player.HostMenu;
        bool isOpen = player.UiVisible && menu.IsOpen;
        if (!isOpen && canvas.Input.EditingId == IdSaveName) canvas.Input.CancelEdit();
        if (isOpen) menu.Step();

        _openProgress = Math.Clamp(_openProgress + canvas.Motion.DeltaTime / (isOpen ? OpenDuration : -CloseDuration), 0f, 1f);
        if (_openProgress <= 0.001f) return false;

        float prevScale = canvas.Scale;
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float s = MeitouDialogWidgets.ComputeScale(viewportW, viewportH, LogicalWidth, LogicalHeight);
        canvas.Scale = s;
        canvas.Input.BlockedByWindow = !isOpen || player.FaithfulScreens.IsOpen("message");

        DrawWindow(canvas, menu, viewportW, viewportH, isOpen, s);

        canvas.Input.BlockedByWindow = prevBlocked;
        canvas.Scale = prevScale;
        return true;
    }

    /// <summary>
    /// A key while the window is open: the name box being edited takes Enter (keeps the name) and Esc (ends the editing); else Esc closes the window.
    /// Enter never saves: a picked save's name fills the box, so it would overwrite that save. True when taken.
    /// </summary>
    public bool HandleKey(PlayerInterface player, KitInput input, Key key)
    {
        if (input.EditingId == IdSaveName)
        {
            if (key == Key.Escape) input.CancelEdit();
            else if (key == Key.Enter) input.CommitEdit();
            else return false;

            return true;
        }

        if (key != Key.Escape) return false;

        player.HostMenu.Close();
        return true;
    }

    #endregion

    #region Window

    /// <summary>
    /// The backdrop, the plate gliding in, its header, the two columns and the footer.
    /// </summary>
    void DrawWindow(KitCanvas canvas, HostMenuWindow menu, float viewportW, float viewportH, bool isOpen, float s)
    {
        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);
        MeitouDialogWidgets.DrawBackdrop(canvas, viewportW, viewportH, 0.5f * ease);

        float winW = MathF.Round(LogicalWidth * s), winH = MathF.Round(LogicalHeight * s);
        float winY = MathF.Round((viewportH - winH) * 0.5f + (1f - ease) * OpenSlidePx * s);
        var winR = new UiRect(MathF.Round((viewportW - winW) * 0.5f), winY, winW, winH);
        if (isOpen) canvas.Input.RegisterOverlayHitArea(winR);

        canvas.Renderer.PushOpacity(ease);
        canvas.Plate(winR, canvas.Tokens.RadiusCard, dropShadow: true);
        if (MeitouDialogWidgets.DrawDialogHeader(canvas, IdClose, Loc.Tr("Host menu"), winR, HeaderHeight, Pad, s)) menu.Close();

        var bodyR = BodyRect(winR, s);
        float leftW = LeftWidth * s, gap = ColumnGap * s;
        DrawLeftColumn(canvas, menu, new UiRect(bodyR.X, bodyR.Y, leftW, bodyR.Height), s);
        DrawSavesColumn(canvas, menu, new UiRect(bodyR.X + leftW + gap, bodyR.Y, bodyR.Width - leftW - gap, bodyR.Height), s);
        DrawFooter(canvas, menu, winR, s);
        canvas.Renderer.PopOpacity();
    }

    /// <summary>
    /// The columns' area: between the header and the footer, inside the padding.
    /// </summary>
    static UiRect BodyRect(UiRect winR, float s)
    {
        float top = winR.Y + (HeaderHeight + 12f) * s;
        float bottom = winR.Y + winR.Height - (FooterHeight + 12f) * s;
        return new UiRect(winR.X + Pad * s, top, winR.Width - Pad * 2f * s, bottom - top);
    }

    #endregion

    #region Players and mode

    /// <summary>
    /// The left column: the players, the faction recovery while a faction is unclaimed and a player can take it, and the players' mode.
    /// </summary>
    static void DrawLeftColumn(KitCanvas canvas, HostMenuWindow menu, UiRect r, float s)
    {
        float modeH = (LabelHeight + FieldHeight + 40f) * s;
        bool recovery = menu.Recovery.Chosen is not null && menu.Players.Any(p => p is { IsHost: false, Connected: true });
        float recoveryH = recovery ? (LabelHeight + FieldHeight + 12f) * s : 0f;
        DrawPlayers(canvas, menu, new UiRect(r.X, r.Y, r.Width, r.Height - modeH - recoveryH - 12f * s), s);
        if (recovery) DrawRecovery(canvas, menu, new UiRect(r.X, r.Y + r.Height - modeH - recoveryH, r.Width, recoveryH), s);
        DrawMode(canvas, menu, new UiRect(r.X, r.Y + r.Height - modeH, r.Width, modeH), s);
    }

    /// <summary>
    /// The faction recovery: a player who is not the host and an unclaimed faction, each a stepper, and Give (asked first).
    /// </summary>
    static void DrawRecovery(KitCanvas canvas, HostMenuWindow menu, UiRect r, float s)
    {
        var rowR = DrawLabel(canvas, Loc.Tr("Give a faction"), r, s) with { Height = FieldHeight * s };
        float gap = 8f * s, giveW = 72f * s, playerW = 130f * s;
        if (menu.SelectedPlayer is not { IsHost: false, Connected: true }) menu.StepPlayer(0);

        var target = menu.SelectedPlayer;
        var playerR = rowR with { Width = playerW };
        int playerStep = canvas.StepperPill(IdGivePlayer, playerR, target?.Name ?? "", true, true, null, uppercase: false);
        if (playerStep != 0) menu.StepPlayer(playerStep);

        var factionR = new UiRect(playerR.X + playerW + gap, rowR.Y, rowR.Width - playerW - giveW - gap * 2f, rowR.Height);
        int factionStep = canvas.StepperPill(IdGiveFaction, factionR, menu.Recovery.ChosenName, true, true, null, uppercase: false);
        if (factionStep != 0) menu.Recovery.Step(factionStep);

        var giveR = new UiRect(rowR.X + rowR.Width - giveW, rowR.Y, giveW, rowR.Height);
        if (canvas.ForgedButton(IdGive, giveR, Loc.Tr("Give"), disabled: target is null, fontSize: 11f) && target is not null) menu.ConfirmGive(target);
    }

    /// <summary>
    /// The connected players as cards in a well, scrolled when they do not fit.
    /// </summary>
    static void DrawPlayers(KitCanvas canvas, HostMenuWindow menu, UiRect r, float s)
    {
        var players = menu.Players;
        var wellR = DrawLabel(canvas, Loc.Tr("Players"), r, s);
        canvas.Well(wellR, 6f);

        float pad = 6f * s, rowH = PlayerRowHeight * s, rowGap = 4f * s;
        var innerR = new UiRect(wellR.X + pad, wellR.Y + pad, wellR.Width - pad * 2f - 10f * s, wellR.Height - pad * 2f);
        float contentH = players.Count * (rowH + rowGap);
        float scroll = canvas.Input.Scroll(IdPlayersScroll, wellR, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        for (int i = 0; i < players.Count; i++)
        {
            var rowR = new UiRect(innerR.X, innerR.Y - scroll + i * (rowH + rowGap), innerR.Width, rowH);
            if (rowR.Y + rowR.Height >= innerR.Y && rowR.Y <= innerR.Y + innerR.Height) DrawPlayer(canvas, menu, players[i], i, rowR, s);
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(IdPlayersScroll, wellR, contentH, innerR.Height, insetRight: 4f, padY: 5f);
    }

    /// <summary>
    /// One player's card: the name (the host marked) over the faction, the ping on the right in its colour, and for a player who is not the host
    /// Allow (onto the allowlist) and, while connected, Kick.
    /// </summary>
    static void DrawPlayer(KitCanvas canvas, HostMenuWindow menu, HostPlayer p, int index, UiRect r, float s)
    {
        var t = canvas.Tokens;
        canvas.Renderer.Rect(r, UiTokens.Rgba(26, 21, 17, p.Connected ? 0.78f : 0.45f), 4f * s, t.PlateRimSoft, 1f * s);

        bool kickable = p.Connected && !p.IsHost;
        float buttonW = 72f * s, gap = 6f * s;
        float actionsW = p.IsHost ? 0f : (kickable ? 2f : 1f) * (buttonW + gap);
        float pingW = 70f * s;
        string name = HostMenuWindow.ShownName(p);
        var textR = new UiRect(r.X, r.Y, r.Width - actionsW - pingW - 8f * s, r.Height);
        MeitouDialogWidgets.DrawTwoLineRow(canvas, name, p.Faction, textR, p.Connected, s);

        float px = 11.5f * s;
        var pingR = new UiRect(textR.X + textR.Width, r.Y, pingW, r.Height);
        canvas.DrawCenteredText(PingText(p), pingR, px, PingColour(canvas, p));
        if (p.IsHost) return;

        float buttonY = r.Y + (r.Height - 26f * s) * 0.5f;
        var allowR = new UiRect(pingR.X + pingW + 2f * s, buttonY, buttonW, 26f * s);
        if (canvas.ForgedButton(KitMotion.Id(AllowScope, index), allowR, Loc.Tr("Allow"), fontSize: 11f)) menu.ConfirmAllow(p);
        if (!kickable) return;

        var kickR = new UiRect(r.X + r.Width - buttonW - gap, buttonY, buttonW, 26f * s);
        if (canvas.ForgedButton(KitMotion.Id(KickScope, index), kickR, Loc.Tr("Kick"), danger: true, fontSize: 11f)) menu.ConfirmKick(p);
    }

    /// <summary>
    /// A player's ping as the card shows it: "away" for one who left, "-" before it is known.
    /// </summary>
    static string PingText(HostPlayer p) =>
        !p.Connected ? Loc.Tr("away")
        : p.PingMs < 0 ? "-"
        : Loc.Tr("{1} ms", p.PingMs);

    /// <summary>
    /// The ping's colour: good, fair or bad, greyed for a player who left.
    /// </summary>
    static System.Numerics.Vector4 PingColour(KitCanvas canvas, HostPlayer p) =>
        !p.Connected || p.PingMs < 0 ? canvas.Tokens.GreyedBright
        : p.PingMs <= GoodPingMs ? canvas.Tokens.Good
        : p.PingMs <= FairPingMs ? canvas.Tokens.Main
        : canvas.Tokens.BadBright;

    /// <summary>
    /// The players' mode switch, with what the chosen mode means under it.
    /// </summary>
    static void DrawMode(KitCanvas canvas, HostMenuWindow menu, UiRect r, float s)
    {
        var fieldR = DrawLabel(canvas, Loc.Tr("Mode"), r, s) with { Height = FieldHeight * s };
        int current = menu.Mode == PlayerMode.FreeClans ? 1 : 0;
        int chosen = canvas.SegmentedSwitch(IdMode, fieldR, [Loc.Tr("Co-op"), Loc.Tr("Clans")], current);
        if (chosen != current) menu.SetMode(chosen == 1 ? PlayerMode.FreeClans : PlayerMode.SharedCoop);

        string meaning = current == 1
            ? Loc.Tr("Each player can found a clan of their own; the clock stays at 1x.")
            : Loc.Tr("Everyone plays one faction; the game runs at the slowest speed anyone picks.");
        var meaningR = new UiRect(r.X, fieldR.Y + fieldR.Height + 6f * s, r.Width, 32f * s);
        DrawWrapped(canvas, meaning, meaningR, 11f * s, canvas.Tokens.GreyedBright);
    }

    #endregion

    #region Saves

    /// <summary>
    /// The right column: the server's saves over the name box with Save, Quick save and Load.
    /// </summary>
    static void DrawSavesColumn(KitCanvas canvas, HostMenuWindow menu, UiRect r, float s)
    {
        float controlsH = (LabelHeight + FieldHeight * 2f + 10f) * s;
        DrawSaves(canvas, menu, new UiRect(r.X, r.Y, r.Width, r.Height - controlsH - 12f * s), s);
        DrawSaveControls(canvas, menu, new UiRect(r.X, r.Y + r.Height - controlsH, r.Width, controlsH), s);
    }

    /// <summary>
    /// The saves, the newest first: a click puts the name in the box (to overwrite it), a double click loads it after asking.
    /// </summary>
    static void DrawSaves(KitCanvas canvas, HostMenuWindow menu, UiRect r, float s)
    {
        var saves = menu.Saves;
        var listR = DrawLabel(canvas, Loc.Tr("Saves"), r, s);
        canvas.Well(listR, 6f);
        if (saves.Count == 0)
        {
            canvas.DrawCenteredText(Loc.Tr("No saves yet."), listR, 12f * s, canvas.Tokens.GreyedBright);
            return;
        }

        var (clicked, doubleClicked) = MeitouDialogWidgets.DrawRowList(canvas, IdSaves, SaveRowScope, listR, saves.Count, 40f * s,
            i => saves[i].Name == menu.SelectedSave,
            (i, rowR, selected) => MeitouDialogWidgets.DrawTwoLineRow(canvas, saves[i].Name, SavedText(saves[i]), rowR, selected, s), s);

        if (clicked >= 0) menu.PickSave(saves[clicked].Name);
        if (doubleClicked < 0) return;

        menu.PickSave(saves[doubleClicked].Name);
        menu.ConfirmLoad();
    }

    /// <summary>
    /// When a save was written, in local time.
    /// </summary>
    static string SavedText(HostSave save) =>
        new DateTime(save.SavedUtcTicks, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// The save name box with Save beside it, and Quick save and Load (with a save picked) under it.
    /// </summary>
    static void DrawSaveControls(KitCanvas canvas, HostMenuWindow menu, UiRect r, float s)
    {
        float gap = 8f * s, fieldH = FieldHeight * s, saveW = 110f * s;
        var nameR = DrawLabel(canvas, Loc.Tr("Save name"), r, s);
        var boxR = new UiRect(nameR.X, nameR.Y, nameR.Width - saveW - gap, fieldH);
        string typed = MeitouDialogWidgets.DrawTextInput(canvas, IdSaveName, boxR, menu.SaveName, Loc.Tr("Save name"), s);
        if (typed != menu.SaveName) menu.SaveName = typed;

        var saveR = new UiRect(boxR.X + boxR.Width + gap, boxR.Y, saveW, fieldH);
        if (canvas.PaperButton(IdSave, saveR, Loc.Tr("Save"), disabled: typed.Trim().Length == 0, fontSize: 12.5f)) menu.SaveAs();

        float rowY = boxR.Y + fieldH + 10f * s, halfW = (nameR.Width - gap) * 0.5f;
        if (canvas.ForgedButton(IdQuickSave, new UiRect(nameR.X, rowY, halfW, fieldH), Loc.Tr("Quick save"), fontSize: 11.5f)) menu.QuickSave();

        var loadR = new UiRect(nameR.X + halfW + gap, rowY, halfW, fieldH);
        if (canvas.ForgedButton(IdLoad, loadR, Loc.Tr("Load"), disabled: menu.SelectedSave.Length == 0, fontSize: 11.5f)) menu.ConfirmLoad();
    }

    #endregion

    #region Footer

    /// <summary>
    /// The footer: the server's last answer fading in on the left (an error in the bad colour), Close on the right.
    /// </summary>
    void DrawFooter(KitCanvas canvas, HostMenuWindow menu, UiRect winR, float s)
    {
        float footH = FooterHeight * s, footY = winR.Y + winR.Height - footH;
        canvas.Rule(winR.X + 1f, footY, winR.Width - 2f);

        float btnH = 30f * s, closeW = 110f * s;
        var closeR = new UiRect(winR.X + winR.Width - Pad * s - closeW, footY + (footH - btnH) * 0.5f, closeW, btnH);
        if (canvas.ForgedButton(IdCloseButton, closeR, Loc.Tr("Close"), fontSize: 12f)) menu.Close();

        var statusR = new UiRect(winR.X + Pad * s, footY + 6f * s, closeR.X - winR.X - Pad * 2f * s, footH - 12f * s);
        DrawStatus(canvas, menu, statusR, s);
    }

    /// <summary>
    /// The server's last answer, fading in when it changes.
    /// </summary>
    void DrawStatus(KitCanvas canvas, HostMenuWindow menu, UiRect r, float s)
    {
        var (text, error) = menu.Status;
        if (text != _shownStatus) (_shownStatus, _statusProgress) = (text, 0f);
        _statusProgress = MathF.Min(1f, _statusProgress + canvas.Motion.DeltaTime / StatusFade);
        if (text.Length == 0) return;

        canvas.Renderer.PushOpacity(_statusProgress);
        DrawWrapped(canvas, text, r, 11.5f * s, error ? canvas.Tokens.BadBright : canvas.Tokens.BrassLight, centred: true);
        canvas.Renderer.PopOpacity();
    }

    #endregion

    #region Shared pieces

    /// <summary>
    /// A section's caption over <paramref name="r"/>; returns the rest of <paramref name="r"/> under it.
    /// </summary>
    static UiRect DrawLabel(KitCanvas canvas, string caption, UiRect r, float s)
    {
        float px = 11f * s, labelH = LabelHeight * s;
        canvas.Renderer.DrawText(caption, r.X + 1f * s, r.Y + (labelH - canvas.Renderer.LineHeight(px)) * 0.5f, px, canvas.Tokens.BrassLight,
            0.8f * s, uppercase: true);

        return new UiRect(r.X, r.Y + labelH, r.Width, MathF.Max(10f, r.Height - labelH));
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
