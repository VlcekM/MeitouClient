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
/// are rows (a click puts the name in the box to overwrite it, a double click loads it after asking); Save, Quick save and Load sit by the name box.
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
    /// Stable widget ids for <see cref="KitInput"/>.
    /// </summary>
    static readonly ulong IdClose = KitMotion.Id(0x8D00u), IdMode = KitMotion.Id(0x8D02u), IdSaves = KitMotion.Id(0x8D03u),
        IdSaveName = KitMotion.Id(0x8D04u), IdSave = KitMotion.Id(0x8D05u), IdQuickSave = KitMotion.Id(0x8D06u), IdLoad = KitMotion.Id(0x8D07u),
        IdCloseButton = KitMotion.Id(0x8D08u), IdPlayers = KitMotion.Id(0x8D0Cu), IdMutualWar = KitMotion.Id(0x8D0Du);

    /// <summary>
    /// The scope of the save rows.
    /// </summary>
    const uint SaveRowScope = 0x8D20u;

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
        if (!isOpen && canvas.Input.EditingId == IdSaveName) canvas.Input.CancelEdit();
        if (isOpen) menu.Step();

        return _plate.Draw(canvas, player, viewportW, viewportH, isOpen, Loc.Tr("Host menu"), menu.Status.Shown, menu.Close,
            (bodyR, s) => DrawBody(canvas, menu, bodyR, s));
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

        float rowY = boxR.Y + fieldH + 10f * s, halfW = (nameR.Width - gap) * 0.5f;
        if (canvas.ForgedButton(IdQuickSave, new UiRect(nameR.X, rowY, halfW, fieldH), Loc.Tr("Quick save"), fontSize: 11.5f)) menu.QuickSave();

        var loadR = new UiRect(nameR.X + halfW + gap, rowY, halfW, fieldH);
        if (canvas.ForgedButton(IdLoad, loadR, Loc.Tr("Load"), disabled: menu.SelectedSave.Length == 0, fontSize: 11.5f)) menu.ConfirmLoad();
    }

    #endregion
}
