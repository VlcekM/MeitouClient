using Meitou.Data;
using Meitou.Data.Ui;
using Meitou.Game.Building;
using Meitou.Game.Title;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// The Meitou UI's shop sign picker (<see cref="ShopSignPicker"/>): a panel at the screen's top right, the world left in view so the shop's sign
/// can be watched, with a search box and a two-column grid of the sign models, No sign first. Hovering a cell hangs that sign on the shop
/// meanwhile; clicking one picks it.
/// </summary>
sealed class MeitouShopSignPicker
{
    #region Layout

    /// <summary>
    /// The panel's size at scale 1, and its padding, header and cell heights.
    /// </summary>
    const float LogicalWidth = 360f, LogicalHeight = 560f, Pad = 12f, HeaderHeight = 34f, CellHeight = 38f, CellGap = 6f;

    /// <summary>
    /// The control ids: the header's close, the search box and its clear button, the grid's scroll, the cells and Close.
    /// </summary>
    static readonly ulong IdClose = KitMotion.Id(0x5E10u), IdSearch = KitMotion.Id(0x5E11u), IdSearchClear = KitMotion.Id(0x5E12u),
        IdScroll = KitMotion.Id(0x5E13u), IdCloseButton = KitMotion.Id(0x5E15u);

    /// <summary>
    /// How far the panel has slid in (0..1).
    /// </summary>
    float _openProgress;

    #endregion

    #region Drawing

    /// <summary>
    /// Draws the panel while the picker is open in the Meitou UI. True when drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH)
    {
        var picker = player.ShopSignPicker;
        bool isOpen = picker.IsOpen && player.UiMode == UiMode.Meitou && !HudComposer.HardHidden(player);
        if (picker.IsOpen) picker.Step();

        _openProgress = canvas.Motion.Advance(_openProgress, isOpen ? 0.18f : -0.12f);
        if (!isOpen) picker.Hover(null);
        if (_openProgress <= 0.001f) return false;

        float prevScale = canvas.Scale;
        float s = MeitouDialogWidgets.ComputeScale(viewportW, viewportH, LogicalWidth * 2.6f, LogicalHeight * 1.5f);
        canvas.Scale = s;
        DrawPanel(canvas, picker, viewportW, viewportH, isOpen, s);
        canvas.Scale = prevScale;
        return true;
    }

    /// <summary>
    /// The panel sliding in from the right above the outpost panel (the building panel and its storage window take the left), its header, search
    /// box, grid and Close.
    /// </summary>
    void DrawPanel(KitCanvas canvas, ShopSignPicker picker, float viewportW, float viewportH, bool isOpen, float s)
    {
        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);
        float winW = MathF.Round(LogicalWidth * s);
        float winH = MathF.Round(MathF.Min(LogicalHeight * s, viewportH * 0.45f));
        float winX = viewportW - 16f * s - winW + (1f - ease) * 40f * s;
        var winR = new UiRect(MathF.Round(winX), MathF.Round(60f * s), winW, winH);
        if (isOpen) canvas.Input.RegisterOverlayHitArea(winR);

        canvas.Renderer.PushOpacity(ease);
        canvas.Plate(winR, canvas.Tokens.RadiusCard, dropShadow: true);
        if (MeitouDialogWidgets.DrawDialogHeader(canvas, IdClose, Loc.Tr("Shop sign"), winR, HeaderHeight, Pad, s)) picker.Close();

        float pad = Pad * s;
        float x = winR.X + pad;
        float w = winR.Width - pad * 2f;
        float y = winR.Y + HeaderHeight * s + pad;
        picker.Search = MeitouPanelHelpers.DrawSearchBox(canvas, IdSearch, IdSearchClear, new UiRect(x, y, w, 30f * s), picker.Search, Loc.Tr("Search"), s);
        y += 30f * s + 8f * s;

        float footH = 32f * s;
        var gridR = new UiRect(x, y, w, MathF.Max(60f * s, winR.Y + winR.Height - pad - footH - 8f * s - y));
        DrawGrid(canvas, picker, gridR, s);

        var closeR = new UiRect(x + w * 0.5f, winR.Y + winR.Height - pad - footH, w * 0.5f, footH);
        if (canvas.PaperButton(IdCloseButton, closeR, TitleMenu.UpperTr("Close"), fontSize: 12.5f)) picker.Close();
        canvas.Renderer.PopOpacity();
    }

    /// <summary>
    /// The scrolled grid of No sign and the signs matching the search, two to a row; sets the picker's hovered sign.
    /// </summary>
    static void DrawGrid(KitCanvas canvas, ShopSignPicker picker, UiRect wellR, float s)
    {
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);
        var cells = Cells(picker);
        float cellH = CellHeight * s;
        float gap = CellGap * s;
        int rows = (cells.Count + 1) / 2;
        float contentH = rows * (cellH + gap) + gap;
        float scroll = canvas.Input.Scroll(IdScroll, wellR, contentH, stepPx: cellH * 2f, barPadY: 4f * s, barHitW: 14f * s);
        float usableW = wellR.Width - gap * 2f - (contentH > wellR.Height + 1f ? 9f * s : 0f);
        float cellW = (usableW - gap) * 0.5f;

        string? hovered = null;
        string chosen = picker.Chosen;
        canvas.Renderer.PushClip(new UiRect(wellR.X + 2f, wellR.Y + 2f, wellR.Width - 4f, wellR.Height - 4f));
        for (int i = 0; i < cells.Count; i++)
        {
            var cellR = new UiRect(wellR.X + gap + i % 2 * (cellW + gap), wellR.Y + gap + i / 2 * (cellH + gap) - scroll, cellW, cellH);
            if (cellR.Y + cellH < wellR.Y || cellR.Y > wellR.Y + wellR.Height) continue;

            var (id, name) = cells[i];
            var (hover, click) = DrawCell(canvas, i, name, cellR, id == chosen, s);
            if (hover) hovered = id;
            if (click) picker.Pick(id);
        }

        canvas.Renderer.PopClip();
        if (contentH > wellR.Height + 1f) canvas.Scrollbar(IdScroll, wellR, contentH, wellR.Height, insetRight: 3f, padY: 4f);
        picker.Hover(hovered);
    }

    /// <summary>
    /// The grid's cells: No sign ("" id), then each matching sign's record id and name.
    /// </summary>
    static List<(string Id, string Name)> Cells(ShopSignPicker picker)
    {
        var cells = new List<(string, string)> { ("", Loc.Tr("No sign")) };
        cells.AddRange(picker.Matching(picker.Search).Select(r => (r.StringId, ShopSignPicker.SignName(r))));
        return cells;
    }

    /// <summary>
    /// One cell: a paper card while chosen, else a dark one lit on hover, with the sign's name. Whether hovered and clicked.
    /// </summary>
    static (bool Hover, bool Click) DrawCell(KitCanvas canvas, int index, string name, UiRect cellR, bool chosen, float s)
    {
        var (hover, _, click, _, _) = canvas.Input.Interact(KitMotion.Id(0x5E20u, index), cellR, null, focusable: false);
        if (chosen)
            canvas.PaperCard(cellR, 4f, brightness: hover ? 1.06f : 1f, dropShadow: false);
        else
            canvas.Renderer.Rect(cellR, hover ? UiTokens.Rgba(44, 37, 30, 0.95f) : UiTokens.Rgba(24, 20, 17, 0.92f), 4f * s,
                hover ? canvas.Tokens.BrassLight with { W = 0.72f } : canvas.Tokens.PlateRimSoft, 1f);

        float px = 12f * s;
        var textR = new UiRect(cellR.X + 6f * s, cellR.Y, cellR.Width - 12f * s, cellR.Height);
        var colour = chosen ? canvas.Tokens.Secondary : hover ? canvas.Tokens.PaperLight : canvas.Tokens.Main;
        canvas.DrawCenteredText(canvas.Renderer.FitText(name, textR.Width, px), textR, px, colour);
        return (hover, click);
    }

    #endregion
}
