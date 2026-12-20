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
/// <see cref="MeitouServerPlate"/>. The players' mode is a switch with what each mode means under it, and Players opens the players window; the saves
/// are rows (a click puts the name in the box to overwrite it, a double click loads it after asking); Save, Quick save, Load and Import sit by the
/// name box, and Import opens an options modal over the plate.
/// </summary>
internal sealed class MeitouHostMenuWindow
{
    #region Constants and state

    /// <summary>
    /// Logical window dimensions (the title dialogs' unit density, <see cref="MeitouDialogWidgets.ComputeScale"/>).
    /// </summary>
    const float LogicalWidth = 900f, LogicalHeight = 440f;

    /// <summary>
    /// Layout proportions in logical pixels.
    /// </summary>
    const float LeftWidth = 380f, ColumnGap = 16f, FieldHeight = 30f;

    /// <summary>
    /// Logical dimensions of the host import options modal.
    /// </summary>
    const float ImportWidth = 540f, ImportHeight = 620f, ImportHeaderHeight = 52f, ImportFooterHeight = 52f, ImportPad = 16f;

    /// <summary>
    /// Stable widget ids for <see cref="KitInput"/>.
    /// </summary>
    static readonly ulong IdClose = KitMotion.Id(0x8D00u), IdMode = KitMotion.Id(0x8D02u), IdSaves = KitMotion.Id(0x8D03u),
        IdSaveName = KitMotion.Id(0x8D04u), IdSave = KitMotion.Id(0x8D05u), IdQuickSave = KitMotion.Id(0x8D06u), IdLoad = KitMotion.Id(0x8D07u),
        IdCloseButton = KitMotion.Id(0x8D08u), IdPlayers = KitMotion.Id(0x8D0Cu), IdMutualWar = KitMotion.Id(0x8D0Du),
        IdImport = KitMotion.Id(0x8D0Eu), IdImportClose = KitMotion.Id(0x8D0Fu), IdImportCancel = KitMotion.Id(0x8D10u),
        IdImportConfirm = KitMotion.Id(0x8D11u);

    /// <summary>
    /// The scope of the save rows and the import option cards.
    /// </summary>
    const uint SaveRowScope = 0x8D20u, ImportOptionScope = 0x8D40u;

    /// <summary>
    /// The plate, its fades and its footer.
    /// </summary>
    readonly MeitouServerPlate _plate = new(LogicalWidth, LogicalHeight, IdClose, IdCloseButton);

    #endregion

    #region Entry points

    /// <summary>
    /// Draws the window while the host menu is open (and its close fade after); true when drawn. Also asks the server for the saves.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH)
    {
        var menu = player.HostMenu;
        bool isOpen = player.UiVisible && menu.IsOpen;
        if ((!isOpen || menu.ImportOpen) && canvas.Input.EditingId == IdSaveName) canvas.Input.CancelEdit();
        if (isOpen) menu.Step();

        bool drawn = _plate.Draw(canvas, player, viewportW, viewportH, isOpen, Loc.Tr("Host menu"), menu.Status.Shown, menu.Close,
            (bodyR, s) => DrawBody(canvas, menu, bodyR, s), blocked: menu.ImportOpen);
        if (isOpen && menu.ImportOpen) DrawImportModal(canvas, player, menu, viewportW, viewportH);
        return drawn;
    }

    /// <summary>
    /// A key while the window is open: while the import modal is open, Esc closes only the modal; the name box being edited takes Enter (keeps the
    /// name) and Esc (ends the editing); else Esc closes the window. Enter never saves: a picked save's name fills the box, so it would overwrite
    /// that save. True when taken.
    /// </summary>
    public bool HandleKey(PlayerInterface player, KitInput input, Key key)
    {
        if (player.HostMenu.ImportOpen)
        {
            if (key == Key.Escape) player.HostMenu.CloseImport();
            return true;
        }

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

    #region Mode and players

    /// <summary>
    /// The two columns: the mode and Players on the left, the saves on the right.
    /// </summary>
    static void DrawBody(KitCanvas canvas, HostMenuWindow menu, UiRect bodyR, float s)
    {
        float leftW = LeftWidth * s, gap = ColumnGap * s;
        DrawLeftColumn(canvas, menu, new UiRect(bodyR.X, bodyR.Y, leftW, bodyR.Height), s);
        DrawSavesColumn(canvas, menu, new UiRect(bodyR.X + leftW + gap, bodyR.Y, bodyR.Width - leftW - gap, bodyR.Height), s);
    }

    /// <summary>
    /// The left column: the players' mode and mutual war with what they mean, and Players (the players window: kick, ban, mute, the allowlist, a
    /// faction given).
    /// </summary>
    static void DrawLeftColumn(KitCanvas canvas, HostMenuWindow menu, UiRect r, float s)
    {
        float modeH = (MeitouServerPlate.LabelHeight + FieldHeight + 40f) * s;
        DrawMode(canvas, menu, r with { Height = modeH }, s);
        DrawMutualWar(canvas, menu, r with { Y = r.Y + modeH + 12f * s, Height = modeH }, s);

        float playersY = r.Y + 2 * (modeH + 12f * s);
        var playersR = MeitouServerPlate.DrawLabel(canvas, Loc.Tr("Players"), r with { Y = playersY }, s) with { Height = FieldHeight * s };
        if (canvas.ForgedButton(IdPlayers, playersR, Loc.Tr("Players"), fontSize: 12f)) menu.OpenPlayers();

        var noteR = new UiRect(r.X, playersR.Y + playersR.Height + 6f * s, r.Width, 32f * s);
        string note = Loc.Tr("Kick, ban and mute players, add them to the allowlist or give one a faction.");
        MeitouServerPlate.DrawWrapped(canvas, note, noteR, 11f * s, canvas.Tokens.GreyedBright);
    }

    /// <summary>
    /// The players' mode switch, with what the chosen mode means under it.
    /// </summary>
    static void DrawMode(KitCanvas canvas, HostMenuWindow menu, UiRect r, float s)
    {
        var fieldR = MeitouServerPlate.DrawLabel(canvas, Loc.Tr("Mode"), r, s) with { Height = FieldHeight * s };
        int current = menu.Mode == PlayerMode.FreeClans ? 1 : 0;
        int chosen = canvas.SegmentedSwitch(IdMode, fieldR, [Loc.Tr("Co-op"), Loc.Tr("Clans")], current, i => !menu.MayChoose(ModeAt(i)));
        if (chosen != current) menu.SetMode(ModeAt(chosen));

        string meaning = current == 1
            ? Loc.Tr("Each player can found a clan of their own; the game runs at the slowest speed anyone votes for.")
            : Loc.Tr("Everyone plays one faction; the game runs at the slowest speed anyone picks.");
        if (!menu.MayChoose(PlayerMode.SharedCoop)) meaning += " " + Loc.Tr(HostMenuWindow.ClansStayText);

        var meaningR = new UiRect(r.X, fieldR.Y + fieldR.Height + 6f * s, r.Width, 32f * s);
        MeitouServerPlate.DrawWrapped(canvas, meaning, meaningR, 11f * s, canvas.Tokens.GreyedBright);
    }

    /// <summary>
    /// The mode of the mode switch's option <paramref name="index"/>.
    /// </summary>
    static PlayerMode ModeAt(int index) => index == 1 ? PlayerMode.FreeClans : PlayerMode.SharedCoop;

    /// <summary>
    /// The mutual war switch, with what it means under it; greyed in co-op, whose one faction has nobody to be at war with.
    /// </summary>
    static void DrawMutualWar(KitCanvas canvas, HostMenuWindow menu, UiRect r, float s)
    {
        var fieldR = MeitouServerPlate.DrawLabel(canvas, Loc.Tr("Mutual war"), r, s) with { Height = FieldHeight * s };
        int current = menu.MutualWar ? 1 : 0;
        int chosen = canvas.SegmentedSwitch(IdMutualWar, fieldR, [Loc.Tr("Off"), Loc.Tr("On")], current, _ => !menu.MutualWarOffered);
        if (chosen != current) menu.SetMutualWar(chosen == 1);

        string meaning = menu.MutualWarOffered
            ? Loc.Tr("A war needs both factions to declare it; factions not at war cannot attack or rob each other.")
            : Loc.Tr(ServerRules.ClansOnlyText);
        var meaningR = new UiRect(r.X, fieldR.Y + fieldR.Height + 6f * s, r.Width, 32f * s);
        MeitouServerPlate.DrawWrapped(canvas, meaning, meaningR, 11f * s, canvas.Tokens.GreyedBright);
    }

    #endregion

    #region Saves

    /// <summary>
    /// The right column: the server's saves over the name box with Save, Quick save and Load.
    /// </summary>
    static void DrawSavesColumn(KitCanvas canvas, HostMenuWindow menu, UiRect r, float s)
    {
        float controlsH = (MeitouServerPlate.LabelHeight + FieldHeight * 2f + 10f) * s;
        DrawSaves(canvas, menu, new UiRect(r.X, r.Y, r.Width, r.Height - controlsH - 12f * s), s);
        DrawSaveControls(canvas, menu, new UiRect(r.X, r.Y + r.Height - controlsH, r.Width, controlsH), s);
    }

    /// <summary>
    /// The saves, the newest first: a click puts the name in the box (to overwrite it), a double click loads it after asking.
    /// </summary>
    static void DrawSaves(KitCanvas canvas, HostMenuWindow menu, UiRect r, float s)
    {
        var saves = menu.Saves;
        var listR = MeitouServerPlate.DrawLabel(canvas, Loc.Tr("Saves"), r, s);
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
        var nameR = MeitouServerPlate.DrawLabel(canvas, Loc.Tr("Save name"), r, s);
        var boxR = new UiRect(nameR.X, nameR.Y, nameR.Width - saveW - gap, fieldH);
        string typed = MeitouDialogWidgets.DrawTextInput(canvas, IdSaveName, boxR, menu.SaveName, Loc.Tr("Save name"), s);
        if (typed != menu.SaveName) menu.SaveName = typed;

        var saveR = new UiRect(boxR.X + boxR.Width + gap, boxR.Y, saveW, fieldH);
        if (canvas.PaperButton(IdSave, saveR, Loc.Tr("Save"), disabled: typed.Trim().Length == 0, fontSize: 12.5f)) menu.SaveAs();

        float rowY = boxR.Y + fieldH + 10f * s, btnW = (nameR.Width - gap * 2f) / 3f;
        if (canvas.ForgedButton(IdQuickSave, new UiRect(nameR.X, rowY, btnW, fieldH), Loc.Tr("Quick save"), fontSize: 11.5f)) menu.QuickSave();

        var loadR = new UiRect(nameR.X + btnW + gap, rowY, btnW, fieldH);
        if (canvas.ForgedButton(IdLoad, loadR, Loc.Tr("Load"), disabled: menu.SelectedSave.Length == 0, fontSize: 11.5f)) menu.ConfirmLoad();

        var importR = new UiRect(loadR.X + btnW + gap, rowY, btnW, fieldH);
        if (canvas.ForgedButton(IdImport, importR, Loc.Tr("Import"), disabled: menu.SelectedSave.Length == 0, fontSize: 11.5f)) menu.OpenImport();
    }

    #endregion

    #region Import modal

    /// <summary>
    /// Draws the centered import options modal over the host menu: header, five carry-over option cards, warning note, and Cancel / Import save.
    /// </summary>
    static void DrawImportModal(KitCanvas canvas, PlayerInterface player, HostMenuWindow menu, float viewportW, float viewportH)
    {
        float prevScale = canvas.Scale;
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float s = MeitouDialogWidgets.ComputeScale(viewportW, viewportH, ImportWidth, ImportHeight);
        canvas.Scale = s;
        canvas.Input.BlockedByWindow = player.FaithfulScreens.IsOpen("message");

        MeitouDialogWidgets.DrawBackdrop(canvas, viewportW, viewportH, 0.56f);

        float winW = MathF.Round(ImportWidth * s), winH = MathF.Round(ImportHeight * s);
        var winR = new UiRect(MathF.Round((viewportW - winW) * 0.5f), MathF.Round((viewportH - winH) * 0.5f), winW, winH);
        canvas.Input.RegisterOverlayHitArea(winR);
        canvas.Plate(winR, canvas.Tokens.RadiusCard, dropShadow: true);

        DrawImportHeader(canvas, menu, winR, s);
        DrawImportBody(canvas, menu, winR, s);
        DrawImportFooter(canvas, menu, winR, s);

        canvas.Input.BlockedByWindow = prevBlocked;
        canvas.Scale = prevScale;
    }

    /// <summary>
    /// Draws the import modal's header with title, selected save subtitle, and close button.
    /// </summary>
    static void DrawImportHeader(KitCanvas canvas, HostMenuWindow menu, UiRect winR, float s)
    {
        var t = canvas.Tokens;
        float headH = ImportHeaderHeight * s, pad = ImportPad * s;
        canvas.Renderer.Rect(new UiRect(winR.X, winR.Y, winR.Width, headH), UiTokens.Rgba(12, 9, 8, 0.58f), t.RadiusCard * s);
        canvas.Rule(winR.X + 1f, winR.Y + headH, winR.Width - 2f);

        float titlePx = 16.5f * s, subPx = 11.5f * s, x = winR.X + pad;
        canvas.Renderer.DrawText(Loc.Tr("Import game"), x, winR.Y + 7f * s, titlePx, t.PaperLight, 0.9f * s, uppercase: true);
        string subtitle = Loc.Tr("Save: {1}", menu.SelectedSave);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(subtitle, winR.Width - 90f * s, subPx), x, winR.Y + 30f * s, subPx, t.BrassLight);

        float closeSz = 26f * s;
        var closeR = new UiRect(winR.X + winR.Width - pad - closeSz, winR.Y + (headH - closeSz) * 0.5f, closeSz, closeSz);
        if (MeitouDialogWidgets.DrawCloseButton(canvas, IdImportClose, closeR, s)) menu.CloseImport();
    }

    /// <summary>
    /// Draws the five carry-over checkboxes and the world-replacement note inside the import modal.
    /// </summary>
    static void DrawImportBody(KitCanvas canvas, HostMenuWindow menu, UiRect winR, float s)
    {
        var t = canvas.Tokens;
        float pad = ImportPad * s, x = winR.X + pad, w = winR.Width - pad * 2f;
        float curY = winR.Y + ImportHeaderHeight * s + 10f * s;
        float headH = 22f * s, headingPx = 12f * s;
        canvas.Renderer.DrawText(Loc.Tr("Carry over from save"), x, curY + (headH - canvas.Renderer.LineHeight(headingPx)) * 0.5f,
            headingPx, t.BrassLight, 0.8f * s, uppercase: true);

        curY += headH + 6f * s;
        canvas.Rule(x, curY, w, soft: true);
        curY += 8f * s;

        var items = HostMenuWindow.ImportOptionItems;
        float cardGap = 8f * s, noteH = 44f * s;
        float availH = MathF.Max(220f * s, winR.Y + winR.Height - ImportFooterHeight * s - 12f * s - noteH - 10f * s - curY);
        float cardH = MathF.Min(78f * s, (availH - cardGap * (items.Length - 1)) / items.Length);

        for (int i = 0; i < items.Length; i++)
        {
            var (_, flag, title, description) = items[i];
            DrawImportOptionCard(canvas, menu, i, new UiRect(x, curY + i * (cardH + cardGap), w, cardH), flag, Loc.Tr(title), Loc.Tr(description), s);
        }

        float noteY = curY + items.Length * cardH + (items.Length - 1) * cardGap + 10f * s;
        var noteR = new UiRect(x, noteY, w, noteH);
        canvas.Renderer.Rect(noteR, t.BrassLight with { W = 0.08f }, 4f * s, t.BrassLight with { W = 0.30f }, 1f * s);
        MeitouServerPlate.DrawWrapped(canvas, Loc.Tr(HostMenuWindow.ImportWarningText),
            new UiRect(noteR.X + 10f * s, noteR.Y + 6f * s, noteR.Width - 20f * s, noteR.Height - 12f * s), 11f * s, t.Main, centred: true);
    }

    /// <summary>
    /// Draws one interactive carry-over checkbox card in the import modal.
    /// </summary>
    static void DrawImportOptionCard(KitCanvas canvas, HostMenuWindow menu, int index, UiRect cardR, Simulation.Saving.ImportOptions flag,
        string title, string description, float s)
    {
        var t = canvas.Tokens;
        var (hov, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(ImportOptionScope, index), cardR, null, focusable: true);
        if (clicked) menu.ToggleImportOption(flag);

        bool on = menu.HasImportOption(flag);
        var fill = on ? UiTokens.Rgba(44, 36, 28, 0.72f) : hov ? UiTokens.Rgba(34, 28, 23, 0.62f) : UiTokens.Rgba(16, 12, 10, 0.54f);
        var rim = on ? t.BrassLight with { W = 0.48f } : hov ? t.Main with { W = 0.25f } : t.PlateRimSoft;
        canvas.Renderer.Rect(cardR, fill, 5f * s, rim, 1f * s);

        float boxSz = 19f * s;
        var boxR = new UiRect(cardR.X + 10f * s, cardR.Y + 10f * s, boxSz, boxSz);
        MeitouDialogWidgets.DrawCheckboxVisual(canvas, boxR, on, hov, s);

        float tx = boxR.X + boxSz + 10f * s, tw = MathF.Max(20f, cardR.X + cardR.Width - tx - 10f * s);
        float titlePx = 12.5f * s, descPx = 11f * s;
        canvas.Renderer.DrawText(canvas.Renderer.FitText(title, tw, titlePx), tx, cardR.Y + 8f * s, titlePx, on ? t.PaperLight : t.Main);

        var descLines = canvas.Renderer.WrapText(description, tw, descPx);
        float descY = cardR.Y + 28f * s, step = canvas.Renderer.LineHeight(descPx) + 1.5f * s;
        for (int l = 0; l < descLines.Count && descY + l * step + step <= cardR.Y + cardR.Height - 4f * s; l++)
            canvas.Renderer.DrawText(descLines[l], tx, descY + l * step, descPx, t.GreyedBright);
    }

    /// <summary>
    /// Draws the import modal's footer with Cancel and worn-paper Import save buttons.
    /// </summary>
    static void DrawImportFooter(KitCanvas canvas, HostMenuWindow menu, UiRect winR, float s)
    {
        float footH = ImportFooterHeight * s, footY = winR.Y + winR.Height - footH, pad = ImportPad * s;
        canvas.Rule(winR.X + 1f, footY, winR.Width - 2f);

        float btnH = 34f * s, btnY = footY + (footH - btnH) * 0.5f, importW = 166f * s, cancelW = 112f * s, gap = 10f * s;
        var importR = new UiRect(winR.X + winR.Width - pad - importW, btnY, importW, btnH);
        var cancelR = new UiRect(importR.X - gap - cancelW, btnY, cancelW, btnH);
        if (canvas.ForgedButton(IdImportCancel, cancelR, Loc.Tr("Cancel"), fontSize: 12.5f)) menu.CloseImport();
        if (canvas.PaperButton(IdImportConfirm, importR, Loc.Tr("Import save"), fontSize: 13f)) menu.ConfirmImport();
    }

    #endregion
}
