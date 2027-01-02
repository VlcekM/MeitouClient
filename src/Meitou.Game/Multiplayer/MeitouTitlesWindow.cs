using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation.Progression;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Chat titles dialog in the Meitou UI: shows only currently available titles and active-title controls above the unlock requirements,
/// visually distinguishing finished requirements from remaining ones. Runs on both Vulkan and Metal via <see cref="KitCanvas"/>.
/// </summary>
internal sealed class MeitouTitlesWindow
{
    #region Constants & state

    /// <summary>
    /// Logical window dimensions in Meitou UI units.
    /// </summary>
    const float LogicalWidth = 680f, LogicalHeight = 620f;

    /// <summary>
    /// Layout metrics in logical pixels.
    /// </summary>
    const float OptionRowHeight = 36f, OptionGap = 6f, ControlHeight = 30f, SectionGap = 14f, WellPad = 10f;

    /// <summary>
    /// Stable widget ids for <see cref="KitInput"/> (reserved <c>0x8FA</c> block).
    /// </summary>
    static readonly ulong IdClose = KitMotion.Id(0x8FA0u), IdCloseButton = KitMotion.Id(0x8FA1u), IdHide = KitMotion.Id(0x8FA2u),
        IdRenew = KitMotion.Id(0x8FA3u), IdDonate = KitMotion.Id(0x8FA4u), IdReqScroll = KitMotion.Id(0x8FA5u),
        IdOptScroll = KitMotion.Id(0x8FA6u);

    /// <summary>
    /// Widget id scopes for available title rows, name-color chips and leader-delivery buttons.
    /// </summary>
    const uint OptionScope = 0x8FB0u, ColorScope = 0x8FC0u, DeliverScope = 0x8FD0u;

    /// <summary>
    /// Shared rust plate, backdrop, open/close fade and footer.
    /// </summary>
    readonly MeitouServerPlate _plate = new(LogicalWidth, LogicalHeight, IdClose, IdCloseButton);

    #endregion

    #region Entry points

    /// <summary>
    /// Draws the titles dialog while open (and during its close fade); returns true when drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH)
    {
        var window = player.TitlesWindow;
        bool isOpen = player.UiVisible && window.IsOpen && window.View is not null;
        return _plate.Draw(canvas, player, viewportW, viewportH, isOpen, Loc.Tr("Titles"), ("", false), window.Close,
            (bodyR, s) => DrawBody(canvas, window, bodyR, s));
    }

    /// <summary>
    /// Cancels and closes the titles dialog on Escape.
    /// </summary>
    public bool HandleKey(PlayerInterface player, Key key)
    {
        if (key != Key.Escape) return false;

        player.TitlesWindow.Close();
        return true;
    }

    #endregion

    #region Body layout

    /// <summary>
    /// Draws the available titles and active-title controls at the top, followed by the requirements section below.
    /// </summary>
    static void DrawBody(KitCanvas canvas, TitlesWindow window, UiRect bodyR, float s)
    {
        if (window.View is not { } view) return;

        var options = window.AvailableOptions(view);
        bool hasColors = TitlesWindow.HasColorChoice(view);
        bool hasActions = view.Leased != 0;

        float optionsInnerH = options.Count == 0
            ? 44f * s
            : options.Count * OptionRowHeight * s + Math.Max(0, options.Count - 1) * OptionGap * s;
        float optionsWellH = MathF.Min(optionsInnerH + WellPad * 2f * s, 216f * s);
        float controlsH = (hasColors ? (ControlHeight + 8f) * s : 0f) + (hasActions ? (ControlHeight + 8f) * s : 0f);
        float topSectionH = MeitouServerPlate.LabelHeight * s + optionsWellH + controlsH;

        var topR = new UiRect(bodyR.X, bodyR.Y, bodyR.Width, topSectionH);
        DrawOptionsSection(canvas, window, view, options, topR, optionsWellH, s);

        float reqY = topR.Y + topR.Height + SectionGap * s;
        var reqR = new UiRect(bodyR.X, reqY, bodyR.Width, MathF.Max(80f * s, bodyR.Y + bodyR.Height - reqY));
        DrawRequirementsSection(canvas, window, view, reqR, s);
    }

    /// <summary>
    /// Draws the available titles list, name-color chips and renewal/hide actions.
    /// </summary>
    static void DrawOptionsSection(KitCanvas canvas, TitlesWindow window, ProgressionView view, IReadOnlyList<TitlesWindow.TitleOption> options,
        UiRect area, float wellH, float s)
    {
        var contentR = MeitouServerPlate.DrawLabel(canvas, Loc.Tr("Available"), area, s);
        var wellR = new UiRect(contentR.X, contentR.Y, contentR.Width, wellH);
        canvas.Well(wellR, canvas.Tokens.RadiusInner);

        if (options.Count == 0)
        {
            canvas.DrawCenteredText(Loc.Tr("No titles available yet."), wellR, 12f * s, canvas.Tokens.GreyedBright);
        }
        else
        {
            float pad = WellPad * s;
            float rowH = OptionRowHeight * s;
            float totalH = options.Count * rowH + Math.Max(0, options.Count - 1) * OptionGap * s;
            float viewH = wellR.Height - pad * 2f;
            bool scrolls = totalH > viewH + 0.5f;
            float scroll = scrolls ? canvas.Input.Scroll(IdOptScroll, wellR, totalH, viewH, barPadY: 4f * s, barHitW: 12f * s) : 0f;
            float rowW = wellR.Width - pad * 2f - (scrolls ? 10f * s : 0f);

            canvas.Renderer.PushClip(new UiRect(wellR.X + 2f, wellR.Y + 2f, wellR.Width - 4f, wellR.Height - 4f));
            float y = wellR.Y + pad - scroll;
            for (int i = 0; i < options.Count; i++)
            {
                var rowR = new UiRect(wellR.X + pad, y, rowW, rowH);
                DrawOptionRow(canvas, window, options[i], i, rowR, s);
                y += rowH + OptionGap * s;
            }

            canvas.Renderer.PopClip();
            if (scrolls) canvas.Scrollbar(IdOptScroll, wellR, totalH, viewH, insetRight: 3f, padY: 4f);
        }

        float curY = wellR.Y + wellR.Height + 8f * s;
        if (TitlesWindow.HasColorChoice(view))
        {
            DrawColorRow(canvas, window, view, new UiRect(contentR.X, curY, contentR.Width, ControlHeight * s), s);
            curY += (ControlHeight + 8f) * s;
        }

        if (view.Leased != 0)
            DrawActionRow(canvas, window, view, new UiRect(contentR.X, curY, contentR.Width, ControlHeight * s), s);
    }

    /// <summary>
    /// Draws one selectable available title row using background fill, rim and text brightness (no left accent bar).
    /// </summary>
    static void DrawOptionRow(KitCanvas canvas, TitlesWindow window, TitlesWindow.TitleOption opt, int index, UiRect r, float s)
    {
        var (hovered, pressed, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(OptionScope, index), r, focusable: true);
        Vector4 fill = opt.Active
            ? new Vector4(0.24f, 0.20f, 0.14f, hovered ? 0.92f : 0.80f)
            : pressed ? new Vector4(0.18f, 0.15f, 0.12f, 0.88f)
            : hovered ? new Vector4(0.19f, 0.16f, 0.13f, 0.78f)
            : new Vector4(0.12f, 0.10f, 0.09f, 0.65f);
        Vector4 rim = opt.Active
            ? canvas.Tokens.BrassLight with { W = 0.75f }
            : hovered ? canvas.Tokens.PlateRim with { W = 0.55f }
            : canvas.Tokens.WellBorder;

        canvas.Renderer.Rect(r, fill, canvas.Tokens.RadiusButton * s, rim, opt.Active ? 1.5f : 1f);

        float pad = 12f * s;
        float labelPx = 13f * s;
        float detailPx = 11.5f * s;
        Vector4 labelCol = opt.InkColor is { } ink ? ChatRows.Ink(ink)
            : opt.Active ? canvas.Tokens.PaperLight
            : canvas.Tokens.Main;
        Vector4 detailCol = opt.Active ? canvas.Tokens.Good : canvas.Tokens.GreyedBright;

        float labelY = r.Y + (r.Height - canvas.Renderer.LineHeight(labelPx)) * 0.5f;
        canvas.Renderer.DrawText(opt.Label, r.X + pad, labelY, labelPx, labelCol);

        string detailText = opt.Active ? "✓  " + opt.Detail : opt.Detail;
        canvas.DrawRightText(detailText, new UiRect(r.X, r.Y, r.Width - pad, r.Height), detailPx, detailCol);

        if (clicked) window.SelectBadge(opt.Badge, opt.CustomName);
    }

    /// <summary>
    /// Draws the inline name-color swatches for the active faction badge.
    /// </summary>
    static void DrawColorRow(KitCanvas canvas, TitlesWindow window, ProgressionView view, UiRect r, float s)
    {
        float labelW = 118f * s;
        float px = 11.5f * s;
        float textY = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        canvas.Renderer.DrawText(Loc.Tr("Name color"), r.X + 2f * s, textY, px, canvas.Tokens.GreyedBright);

        float gap = 6f * s;
        float chipW = (r.Width - labelW - gap * (TitlesWindow.ColorCount - 1)) / TitlesWindow.ColorCount;
        string glyph = ChatInk.Insignia(view.Leased).Trim();
        for (int i = 0; i < TitlesWindow.ColorCount; i++)
        {
            var chipR = new UiRect(r.X + labelW + i * (chipW + gap), r.Y, chipW, r.Height);
            bool selected = view.Ink == i;
            var (hovered, _, clicked, _, _) = canvas.Input.Interact(KitMotion.Id(ColorScope, i), chipR, focusable: true);

            Vector4 tint = ChatRows.Ink(ChatInk.BadgeInk(ChatBadge.Style(view.Leased, i)));
            Vector4 fill = selected
                ? new Vector4(0.24f, 0.20f, 0.14f, 0.92f)
                : hovered ? new Vector4(0.18f, 0.15f, 0.12f, 0.80f)
                : new Vector4(0.11f, 0.09f, 0.08f, 0.72f);
            Vector4 rim = selected ? tint with { W = 0.95f } : hovered ? tint with { W = 0.55f } : canvas.Tokens.WellBorder;

            canvas.Renderer.Rect(chipR, fill, canvas.Tokens.RadiusButton * s, rim, selected ? 1.5f : 1f);
            string text = selected ? glyph + " ✓" : glyph;
            canvas.DrawCenteredText(text, chipR, 12.5f * s, tint);

            if (clicked) window.SelectInk(i);
        }
    }

    /// <summary>
    /// Draws the daily renewal toggle and hide-badge button.
    /// </summary>
    static void DrawActionRow(KitCanvas canvas, TitlesWindow window, ProgressionView view, UiRect r, float s)
    {
        float gap = 8f * s;
        if (TitlesWindow.HasRenewal(view))
        {
            float renewW = (r.Width - gap) * 0.58f;
            string renewLabel = Loc.Tr("Daily renewal") + "  ·  " + (view.Renew ? Loc.Tr("On") : Loc.Tr("Off"));
            if (canvas.ForgedButton(IdRenew, new UiRect(r.X, r.Y, renewW, r.Height), renewLabel, selected: view.Renew, fontSize: 11.5f))
                window.ToggleRenew();

            float hideX = r.X + renewW + gap;
            if (canvas.ForgedButton(IdHide, new UiRect(hideX, r.Y, r.Width - renewW - gap, r.Height), Loc.Tr("Hide badge"), fontSize: 11.5f))
                window.HideBadge();
            return;
        }

        if (canvas.ForgedButton(IdHide, new UiRect(r.X, r.Y, MathF.Min(210f * s, r.Width), r.Height), Loc.Tr("Hide badge"), fontSize: 11.5f))
            window.HideBadge();
    }

    /// <summary>
    /// Draws the requirements section below the options, clearly distinguishing finished steps from remaining ones.
    /// </summary>
    static void DrawRequirementsSection(KitCanvas canvas, TitlesWindow window, ProgressionView view, UiRect area, float s)
    {
        var wellR = MeitouServerPlate.DrawLabel(canvas, Loc.Tr("Requirements"), area, s);
        canvas.Well(wellR, canvas.Tokens.RadiusInner);

        var groups = window.Requirements(view);
        float pad = WellPad * s;
        float contentW = wellR.Width - pad * 2f - 10f * s;
        float totalH = MeasureRequirementsHeight(canvas, groups, contentW, s);
        float scroll = canvas.Input.Scroll(IdReqScroll, wellR, totalH, wellR.Height - pad * 2f, barPadY: 4f * s, barHitW: 12f * s);

        canvas.Renderer.PushClip(new UiRect(wellR.X + 2f, wellR.Y + 2f, wellR.Width - 4f, wellR.Height - 4f));
        float y = wellR.Y + pad - scroll;
        float x = wellR.X + pad;

        for (int g = 0; g < groups.Count; g++)
        {
            if (g > 0)
            {
                canvas.Rule(x, y + 4f * s, contentW, soft: true);
                y += 12f * s;
            }

            y = DrawRequirementGroup(canvas, window, groups[g], x, y, contentW, s);
        }

        canvas.Renderer.PopClip();
        if (totalH > wellR.Height - pad * 2f)
            canvas.Scrollbar(IdReqScroll, wellR, totalH, wellR.Height - pad * 2f, insetRight: 3f, padY: 4f);
    }

    /// <summary>
    /// Horizontal space reserved on the right side of a requirement row.
    /// </summary>
    static float RightReserve(TitlesWindow.RequirementStep step, float s)
    {
        float info = step.Tooltip is { Length: > 0 } ? 22f * s : 0f;
        if (step.CanDonate) return 140f * s + info;
        if (step.DeliverBadge != 0) return 118f * s + info;
        if (step.Done) return 96f * s + info;
        if (step.Status is { Length: > 0 }) return 54f * s + info;
        return 8f * s + info;
    }

    /// <summary>
    /// Measures the total height of all requirement groups so the well scrolls cleanly when needed.
    /// </summary>
    static float MeasureRequirementsHeight(KitCanvas canvas, IReadOnlyList<TitlesWindow.TitleRequirement> groups, float contentW, float s)
    {
        float headH = 22f * s;
        float stepPx = 11.5f * s;
        float lineH = canvas.Renderer.LineHeight(stepPx) + 2f;
        float total = 0f;

        for (int g = 0; g < groups.Count; g++)
        {
            if (g > 0) total += 12f * s;
            total += headH + 4f * s;
            foreach (var step in groups[g].Steps)
            {
                float rightReserve = RightReserve(step, s);
                int lines = Math.Max(1, canvas.Renderer.WrapText(step.Text, MathF.Max(80f, contentW - 22f * s - rightReserve), stepPx).Count);
                bool hasButton = step.CanDonate || step.DeliverBadge != 0;
                float rowH = MathF.Max(hasButton ? 26f * s : 20f * s, lines * lineH + 4f * s);
                total += rowH + 4f * s;
            }
        }

        return total;
    }

    /// <summary>
    /// Draws one faction title's header and its individual requirement steps.
    /// </summary>
    static float DrawRequirementGroup(KitCanvas canvas, TitlesWindow window, TitlesWindow.TitleRequirement group, float x, float y, float width,
        float s)
    {
        float headH = 22f * s;
        float headPx = 12.5f * s;
        float headTextY = y + (headH - canvas.Renderer.LineHeight(headPx)) * 0.5f;
        string heading = ChatInk.Insignia(group.Badge) + TitlesWindow.Name(group.Badge);
        Vector4 headCol = group.AllDone ? canvas.Tokens.Good : canvas.Tokens.PaperLight;
        canvas.Renderer.DrawText(heading, x, headTextY, headPx, headCol);

        string badgeStatus = group.AllDone ? "✓  " + Loc.Tr("Completed") : group.Rate;
        Vector4 statusCol = group.AllDone ? canvas.Tokens.Good : canvas.Tokens.GreyedBright;
        canvas.DrawRightText(badgeStatus, new UiRect(x, y, width, headH), 11f * s, statusCol);
        y += headH + 4f * s;

        float stepPx = 11.5f * s;
        float lineH = canvas.Renderer.LineHeight(stepPx) + 2f;
        float iconW = 18f * s;
        foreach (var step in group.Steps)
        {
            float rightReserve = RightReserve(step, s);
            var lines = canvas.Renderer.WrapText(step.Text, MathF.Max(80f, width - iconW - rightReserve), stepPx);
            bool hasButton = step.CanDonate || step.DeliverBadge != 0;
            float rowH = MathF.Max(hasButton ? 26f * s : 20f * s, lines.Count * lineH + 4f * s);
            var rowR = new UiRect(x, y, width, rowH);

            string marker = step.Done ? "✓" : "○";
            Vector4 markerCol = step.Done ? canvas.Tokens.Good : canvas.Tokens.GreyedBright;
            Vector4 textCol = step.Done ? canvas.Tokens.Good with { W = 0.88f } : canvas.Tokens.Main;

            float topOffset = (rowH - lines.Count * lineH) * 0.5f;
            canvas.Renderer.DrawText(marker, x + 2f * s, y + topOffset, stepPx, markerCol);
            for (int i = 0; i < lines.Count; i++)
                canvas.Renderer.DrawText(lines[i], x + iconW, y + topOffset + i * lineH, stepPx, textCol);

            float rightCursor = x + width;
            if (step.Tooltip is { Length: > 0 } tip)
            {
                float infoSize = 16f * s;
                var infoR = new UiRect(rightCursor - infoSize, y + (rowH - infoSize) * 0.5f, infoSize, infoSize);
                DrawInfoIcon(canvas, infoR, tip, s);
                rightCursor -= infoSize + 6f * s;
                if (canvas.Input.Hovers(rowR)) canvas.Input.SetTooltip(rowR, tip);
            }

            if (step.Done)
            {
                canvas.DrawRightText(Loc.Tr("Completed"), new UiRect(x, y, rightCursor - x, rowH), 10.5f * s, canvas.Tokens.Good with { W = 0.85f });
            }
            else if (step.CanDonate)
            {
                float btnW = 130f * s, btnH = 24f * s;
                var btnR = new UiRect(rightCursor - btnW, y + (rowH - btnH) * 0.5f, btnW, btnH);
                bool canSelect = window.SelectedRecruit() is not null;
                if (canvas.ForgedButton(IdDonate, btnR, Loc.Tr("Donate recruit"), disabled: !canSelect, fontSize: 10.5f))
                    window.DonateRecruit();
            }
            else if (step.DeliverBadge != 0)
            {
                float btnW = 108f * s, btnH = 24f * s;
                var btnR = new UiRect(rightCursor - btnW, y + (rowH - btnH) * 0.5f, btnW, btnH);
                bool canCarry = window.SelectedCarrier() is not null;
                if (canvas.ForgedButton(KitMotion.Id(DeliverScope, step.DeliverBadge), btnR, Loc.Tr("Deliver"), disabled: !canCarry, fontSize: 10.5f))
                    window.DeliverToLeader(step.DeliverBadge);
            }
            else if (step.Status is { Length: > 0 } statusText)
            {
                canvas.DrawRightText(statusText, new UiRect(x, y, rightCursor - x, rowH), 10.5f * s, canvas.Tokens.BrassLight);
            }

            y += rowH + 4f * s;
        }

        return y;
    }

    /// <summary>
    /// Draws a compact circular info indicator <c>(i)</c> that shows <paramref name="tooltip"/> on hover.
    /// </summary>
    static void DrawInfoIcon(KitCanvas canvas, UiRect r, string tooltip, float s)
    {
        bool hovered = canvas.Input.Hovers(r);
        Vector4 fill = hovered ? new Vector4(0.28f, 0.23f, 0.16f, 0.92f) : new Vector4(0.15f, 0.13f, 0.11f, 0.80f);
        Vector4 rim = hovered ? canvas.Tokens.BrassLight with { W = 0.90f } : canvas.Tokens.PlateRim with { W = 0.55f };
        Vector4 ink = hovered ? canvas.Tokens.PaperLight : canvas.Tokens.GreyedBright;
        canvas.Renderer.Rect(r, fill, r.Height * 0.5f, rim, 1f);
        canvas.DrawCenteredText("i", r, 10f * s, ink);
        if (hovered) canvas.Input.SetTooltip(r, tooltip);
    }

    #endregion
}
