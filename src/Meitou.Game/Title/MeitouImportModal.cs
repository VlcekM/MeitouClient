using System.Numerics;
using Meitou.Data.Save;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Title;

/// <summary>
/// Reworked Import Game options modal opened from <see cref="MeitouLoadDialog"/>.
/// Shows the five carry-over checkboxes with clear inline explanations on the left, and the world/difficulty settings (including expanded
/// explanations for Bandits loot the player and Easy prospecting) on the right.
/// </summary>
internal sealed class MeitouImportModal
{
    #region Constants & Fields

    /// <summary>
    /// Logical dimensions of the import options modal.
    /// </summary>
    const float LogicalWidth = 980f, LogicalHeight = 690f;

    /// <summary>
    /// Layout dimensions in logical pixels.
    /// </summary>
    const float HeaderHeight = 52f, FooterHeight = 52f, Pad = 16f, LeftWidth = 396f, ColGap = 16f;

    /// <summary>
    /// Stable widget IDs for <see cref="KitInput"/>.
    /// </summary>
    static readonly ulong IdClose = KitMotion.Id(0x8800u);
    static readonly ulong IdCancel = KitMotion.Id(0x8801u);
    static readonly ulong IdConfirm = KitMotion.Id(0x8802u);
    const ulong IdDifficultyPrefix = 0x890000UL;

    /// <summary>
    /// The five import flag ticks in the order of <see cref="FrontendScreens.ImportFlags"/>:
    /// Reset squad positions, Import Buildings, Import Research, Import Dead NPCs, Import Relations.
    /// </summary>
    readonly bool[] _ticks = new bool[5];

    /// <summary>
    /// Save slot being configured for import; null while closed.
    /// </summary>
    SaveSlot? _slot;

    /// <summary>
    /// Cached metadata for <see cref="_slot"/> (used for subtitle and version check).
    /// </summary>
    SaveSlotInfo? _info;

    /// <summary>
    /// Right-hand world/difficulty settings panel with profile picker and inline save.
    /// </summary>
    readonly MeitouDifficultyPanel _difficultyPanel = new(IdDifficultyPrefix);

    /// <summary>
    /// Whether the import options modal is currently open.
    /// </summary>
    public bool IsOpen => _slot is not null;

    #endregion

    #region Open, Close & Input

    /// <summary>
    /// Opens the import options modal for <paramref name="slot"/>, loading its difficulty sliders and initializing the five carry-over ticks.
    /// </summary>
    public void Open(PlayerInterface player, SaveSlot slot, SaveSlotInfo? info)
    {
        _slot = slot;
        _info = info;
        _difficultyPanel.Reset();

        Array.Copy(new[] { false, true, true, true, true }, _ticks, _ticks.Length);
        if (player.Frontend.IsOldImportSave(info)) Array.Fill(_ticks, false, 0, 4);

        player.Frontend.ReadSlotDifficultyFor(slot);
    }

    /// <summary>
    /// Closes the import options modal without importing.
    /// </summary>
    public void Close(KitInput? input = null)
    {
        _slot = null;
        _info = null;
        _difficultyPanel.Reset(input);
    }

    /// <summary>
    /// Handles keyboard input while the import modal is open (Escape closes, Enter confirms; profile naming gets first priority).
    /// </summary>
    public bool HandleKey(PlayerInterface player, KitInput input, Key key)
    {
        if (!IsOpen) return false;

        if (_difficultyPanel.HandleKey(player, input, key))
            return true;

        if (_difficultyPanel.OwnsEdit(input))
            return false;

        if (key == Key.Escape)
        {
            Close(input);
            return true;
        }

        if (key == Key.Enter)
        {
            ExecuteImport(player);
            return true;
        }

        return true;
    }

    #endregion

    #region Drawing

    /// <summary>
    /// Draws the centered Import Options modal over <see cref="MeitouLoadDialog"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH)
    {
        if (_slot is not { } slot) return;

        float prevScale = canvas.Scale;
        float s = MeitouDialogWidgets.ComputeScale(viewportW, viewportH, LogicalWidth, LogicalHeight);
        canvas.Scale = s;

        MeitouDialogWidgets.DrawBackdrop(canvas, viewportW, viewportH, 0.56f);

        float winW = LogicalWidth * s;
        float winH = LogicalHeight * s;
        var winR = new UiRect(MathF.Round((viewportW - winW) * 0.5f), MathF.Round((viewportH - winH) * 0.5f), winW, winH);
        canvas.Input.RegisterOverlayHitArea(winR);
        canvas.Plate(winR, canvas.Tokens.RadiusCard, dropShadow: true);

        DrawHeader(canvas, slot, winR, s);

        float pad = Pad * s;
        float bodyY = winR.Y + HeaderHeight * s + 10f * s;
        float bodyH = winR.Height - HeaderHeight * s - FooterHeight * s - 20f * s;
        float leftW = LeftWidth * s;
        float gap = ColGap * s;

        var leftR = new UiRect(winR.X + pad, bodyY, leftW, bodyH);
        var rightR = new UiRect(leftR.X + leftW + gap, bodyY, winR.Width - pad * 2f - leftW - gap, bodyH);

        DrawCarryOverColumn(canvas, player, leftR, s);
        _difficultyPanel.Draw(canvas, player, rightR, twoColumnSliders: false, s);
        DrawFooter(canvas, player, winR, s);

        canvas.Scale = prevScale;
    }

    /// <summary>
    /// Draws the modal header showing the title, save summary subtitle, and close button.
    /// </summary>
    void DrawHeader(KitCanvas canvas, SaveSlot slot, UiRect winR, float s)
    {
        var t = canvas.Tokens;
        float headH = HeaderHeight * s;
        canvas.Renderer.Rect(new UiRect(winR.X, winR.Y, winR.Width, headH), UiTokens.Rgba(12, 9, 8, 0.58f), t.RadiusCard * s);
        canvas.Rule(winR.X + 1f, winR.Y + headH, winR.Width - 2f);

        float titlePx = 16.5f * s;
        float subPx = 11.5f * s;
        float x = winR.X + Pad * s;
        canvas.Renderer.DrawText(Loc.Tr("Import game"), x, winR.Y + 7f * s, titlePx, t.PaperLight, 0.9f * s, uppercase: true);

        string subtitle = _info is { } info
            ? Loc.Tr("Save: {1} | Day {2} | {3}", slot.Name, info.Day, info.Faction)
            : Loc.Tr("Save: {1}", slot.Name);
        canvas.Renderer.DrawText(canvas.Renderer.FitText(subtitle, winR.Width - 90f * s, subPx), x, winR.Y + 30f * s, subPx, t.BrassLight);

        float closeSz = 26f * s;
        var closeR = new UiRect(winR.X + winR.Width - Pad * s - closeSz, winR.Y + (headH - closeSz) * 0.5f, closeSz, closeSz);
        if (MeitouDialogWidgets.DrawCloseButton(canvas, IdClose, closeR, s)) Close();
    }

    /// <summary>
    /// Draws the left column with the five carry-over checkboxes and their clear multi-line explanations.
    /// </summary>
    void DrawCarryOverColumn(KitCanvas canvas, PlayerInterface player, UiRect r, float s)
    {
        var t = canvas.Tokens;
        float headH = 24f * s;
        float headingPx = 12f * s;
        canvas.Renderer.DrawText(Loc.Tr("Carry over from save"), r.X, r.Y + (headH - canvas.Renderer.LineHeight(headingPx)) * 0.5f,
            headingPx, t.BrassLight, 0.8f * s, uppercase: true);

        float curY = r.Y + headH + 6f * s;
        canvas.Rule(r.X, curY, r.Width, soft: true);
        curY += 8f * s;

        bool oldSave = player.Frontend.IsOldImportSave(_info);
        if (oldSave)
        {
            float warnH = 42f * s;
            var warnR = new UiRect(r.X, curY, r.Width, warnH);
            canvas.Renderer.Rect(warnR, t.BadBright with { W = 0.14f }, 4f * s, t.BadBright with { W = 0.50f }, 1f * s);
            var lines = canvas.Renderer.WrapText(Loc.Tr("Saves older than 0.90.0 can only carry over faction relations."),
                warnR.Width - 16f * s, 11f * s);
            for (int l = 0; l < lines.Count; l++)
                canvas.Renderer.DrawText(lines[l], warnR.X + 8f * s, warnR.Y + 6f * s + l * 15f * s, 11f * s, t.BadBright);
            curY += warnH + 8f * s;
        }

        var items = new (string Title, string Description)[]
        {
            (Loc.Tr("Reset squad positions"),
                Loc.Tr("Moves all player squads back to the saved camera spot. Helpful if a squad is stuck or mods changed terrain.")),
            (Loc.Tr("Import Buildings"),
                Loc.Tr("Keeps built outposts, bought town houses, furniture, and stored items. Uncheck to wipe all player buildings.")),
            (Loc.Tr("Import Research"),
                Loc.Tr("Keeps all completed technologies, unlocked blueprints, and your active research queue.")),
            (Loc.Tr("Import Dead NPCs"),
                Loc.Tr("Keeps unique NPC deaths and resulting town world-state overrides. Uncheck to revive unique NPCs and reset towns.")),
            (Loc.Tr("Import Relations"),
                Loc.Tr("Keeps faction standings and bounties. Uncheck to reset all faction relations back to default.")),
        };

        float cardGap = 8f * s;
        float availH = MathF.Max(200f * s, r.Y + r.Height - curY);
        float cardH = MathF.Min(92f * s, (availH - cardGap * (items.Length - 1)) / items.Length);

        for (int i = 0; i < items.Length; i++)
        {
            bool disabled = oldSave && i < 4;
            var cardR = new UiRect(r.X, curY + i * (cardH + cardGap), r.Width, cardH);
            ulong id = KitMotion.Id(0x8820u, i);
            var (hov, _, clicked, _, _) = disabled
                ? (false, false, false, false, false)
                : canvas.Input.Interact(id, cardR, null, focusable: true);

            if (clicked) _ticks[i] = !_ticks[i];

            bool on = _ticks[i];
            var fill = disabled
                ? UiTokens.Rgba(14, 11, 9, 0.35f)
                : on
                    ? UiTokens.Rgba(44, 36, 28, 0.72f)
                    : hov
                        ? UiTokens.Rgba(34, 28, 23, 0.62f)
                        : UiTokens.Rgba(16, 12, 10, 0.54f);
            var rim = disabled ? t.PlateRimSoft : (on ? t.BrassLight with { W = 0.48f } : (hov ? t.Main with { W = 0.25f } : t.PlateRimSoft));
            canvas.Renderer.Rect(cardR, fill, 5f * s, rim, 1f * s);

            float boxSz = 19f * s;
            var boxR = new UiRect(cardR.X + 10f * s, cardR.Y + 11f * s, boxSz, boxSz);
            MeitouDialogWidgets.DrawCheckboxVisual(canvas, boxR, on, hov, s, disabled);

            float tx = boxR.X + boxSz + 10f * s;
            float tw = MathF.Max(20f, cardR.X + cardR.Width - tx - 10f * s);
            float titlePx = 12.5f * s;
            float descPx = 11f * s;
            canvas.Renderer.DrawText(canvas.Renderer.FitText(items[i].Title, tw, titlePx), tx, cardR.Y + 9f * s, titlePx,
                disabled ? t.Greyed : (on ? t.PaperLight : t.Main));

            var descLines = canvas.Renderer.WrapText(items[i].Description, tw, descPx);
            float descY = cardR.Y + 30f * s;
            float step = canvas.Renderer.LineHeight(descPx) + 1.5f * s;
            for (int l = 0; l < descLines.Count && descY + l * step + step <= cardR.Y + cardR.Height - 4f * s; l++)
                canvas.Renderer.DrawText(descLines[l], tx, descY + l * step, descPx, disabled ? t.Greyed : t.GreyedBright);
        }
    }

    /// <summary>
    /// Draws the modal footer with Cancel and primary worn-paper Import Save buttons.
    /// </summary>
    void DrawFooter(KitCanvas canvas, PlayerInterface player, UiRect winR, float s)
    {
        float footH = FooterHeight * s;
        float footY = winR.Y + winR.Height - footH;
        canvas.Rule(winR.X + 1f, footY, winR.Width - 2f);

        float btnH = 34f * s;
        float btnY = footY + (footH - btnH) * 0.5f;
        float importW = 166f * s;
        float cancelW = 112f * s;
        float gap = 10f * s;

        var importR = new UiRect(winR.X + winR.Width - Pad * s - importW, btnY, importW, btnH);
        var cancelR = new UiRect(importR.X - gap - cancelW, btnY, cancelW, btnH);

        if (canvas.ForgedButton(IdCancel, cancelR, Loc.Tr("Cancel"), fontSize: 12.5f))
            Close();

        if (canvas.PaperButton(IdConfirm, importR, Loc.Tr("Import save"), fontSize: 13f))
            ExecuteImport(player);
    }

    /// <summary>
    /// Launches the import for <see cref="_slot"/> with the selected flags and difficulty settings.
    /// </summary>
    void ExecuteImport(PlayerInterface player)
    {
        if (_slot is not { } slot) return;

        Close();
        player.Frontend.ImportSaveSlot(slot, _ticks);
    }

    #endregion
}
