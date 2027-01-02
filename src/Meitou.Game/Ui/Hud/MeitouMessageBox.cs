using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Title;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Native Meitou UI Message / Confirmation dialog (<c>"message"</c>): unified rust plate with folded parchment title header, weathered dark iron
/// content well (supporting plain text, <see cref="StackSplitDialog"/> slider, and <see cref="MessageTextInput"/> text input), and
/// parchment primary + forged secondary action buttons. Always renders on top of all other windows and frontend dialogs.
/// </summary>
internal sealed class MeitouMessageBox
{
    #region Constants & Fields

    /// <summary>
    /// Logical dimensions of the confirmation dialog.
    /// </summary>
    const float DefaultWidth = 440f, LinksWidth = 560f, Pad = 12f, HeaderHeight = 36f, ButtonHeight = 34f, ButtonGap = 8f, MinButtonWidth = 110f,
        ButtonPadX = 24f;

    /// <summary>
    /// A large box's (<see cref="FrontendScreens.Confirmation.Large"/>) width, header height and title and body text sizes; the normal box's are
    /// <see cref="DefaultWidth"/>, <see cref="HeaderHeight"/>, 14.5 and 13.
    /// </summary>
    const float LargeWidth = 720f, LargeHeaderHeight = 46f, LargeTitlePx = 20f, LargeBodyPx = 17f;

    /// <summary>
    /// Last confirmation instance seen (used to auto-focus the rename input box on open).
    /// </summary>
    FrontendScreens.Confirmation? _lastConfirmation;

    /// <summary>
    /// Pop-in animation progress (<c>0..1</c>).
    /// </summary>
    float _openProgress;

    #endregion

    #region Entry Point

    /// <summary>
    /// Draws the native Meitou message box when <c>"message"</c> is open; returns <see langword="true"/> when drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float baseScale)
    {
        var confirm = player.Frontend.PendingConfirmation;
        bool isOpen = player.UiVisible && player.FaithfulScreens.IsOpen("message") && confirm is not null;
        if (!isOpen || confirm is null)
        {
            _lastConfirmation = null;
            _openProgress = 0f;
            return false;
        }

        bool firstFrame = !ReferenceEquals(_lastConfirmation, confirm);
        if (firstFrame)
        {
            _lastConfirmation = confirm;
            _openProgress = 0f;
        }

        _openProgress = canvas.Motion.Advance(_openProgress, 0.14f);
        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);

        float prevScale = canvas.Scale;
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float boxWidth = confirm.Large ? LargeWidth : confirm.Links is not null ? LinksWidth : DefaultWidth;
        float s = HudComposer.WindowScale(baseScale, (viewportW - 32f) / boxWidth, 0.70f);
        canvas.Scale = s;
        canvas.Input.BlockedByWindow = false;

        // Subtle scrim dimming everything beneath the confirmation box.
        canvas.Renderer.Rect(new UiRect(0f, 0f, viewportW, viewportH), UiTokens.Rgba(8, 6, 5, 0.52f * ease));

        // Measure buttons & wrapped body height so long messages and captions never clip.
        var buttons = CollectButtons(confirm);
        float pad = Pad * s;
        float headH = (confirm.Large ? LargeHeaderHeight : HeaderHeight) * s;
        float btnH = ButtonHeight * s;
        float btnGap = ButtonGap * s;
        var minBtnWidths = MeasureButtonWidths(canvas, buttons, s);
        float minBtnRowW = SumWidths(minBtnWidths) + Math.Max(0, buttons.Count - 1) * btnGap + pad * 2f;
        float w = MathF.Min(viewportW - 32f, MathF.Max(boxWidth * s, minBtnRowW));
        float innerW = w - pad * 2f;

        float bodyPx = (confirm.Large ? LargeBodyPx : 13f) * s;
        float lineStep = canvas.Renderer.LineHeight(bodyPx) + 2f * s;
        var progress = confirm.Download?.Invoke();
        var wrapped = !confirm.SplitAmount && confirm.TextInput is null && confirm.Links is null
            ? canvas.Renderer.WrapText(progress?.Text ?? confirm.Text, MathF.Max(80f, innerW - 24f * s), bodyPx)
            : [];
        float bodyH = confirm.SplitAmount || confirm.TextInput is not null
            ? 96f * s
            : confirm.Links is { } linkList
                ? LinksBodyHeight(canvas, linkList, innerW, bodyPx, lineStep, viewportH, s)
                : Math.Clamp(wrapped.Count * lineStep + 28f * s, 72f * s, MathF.Min(320f * s, viewportH * 0.50f));

        float totalH = pad + headH + 10f * s + bodyH + 12f * s + btnH + pad;
        float slideY = (1f - ease) * 18f * s;
        var winR = new UiRect(MathF.Round((viewportW - w) * 0.5f), MathF.Round((viewportH - totalH) * 0.46f + slideY), w, totalH);
        canvas.Input.RegisterOverlayHitArea(winR);

        canvas.Renderer.PushOpacity(ease);
        canvas.Plate(winR, canvas.Tokens.RadiusWindow, tileOffset: new Vector2(-70f, -35f));

        // Folded parchment header strip inside the unified rust plate.
        var headR = new UiRect(winR.X + pad, winR.Y + pad, innerW, headH);
        canvas.PaperCard(headR, 4f, dropShadow: false);
        float titlePx = (confirm.Large ? LargeTitlePx : 14.5f) * s;
        string title = canvas.Renderer.FitText(confirm.Title, innerW - 20f * s, titlePx, 0.6f * s, uppercase: true);
        canvas.DrawCenteredText(title, headR, titlePx, canvas.Tokens.Secondary, 0.6f * s);

        // Middle content well.
        var wellR = new UiRect(winR.X + pad, headR.Y + headH + 10f * s, innerW, bodyH);
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);

        if (confirm.SplitAmount)
            DrawSplitAmountBody(canvas, player, wellR, s);
        else if (confirm.TextInput is { } input)
            DrawTextInputBody(canvas, input, wellR, firstFrame, s);
        else if (confirm.Links is { } links)
            DrawLinksBody(canvas, links, bodyPx, lineStep, wellR, s);
        else
            DrawMessageTextBody(canvas, wrapped, bodyPx, lineStep, wellR, s);

        if (progress is not null)
        {
            var bar = new UiRect(wellR.X + 12 * s, wellR.Y + wellR.Height - 10 * s, wellR.Width - 24 * s, 5 * s);
            canvas.Renderer.Rect(bar, UiTokens.Rgba(8, 6, 5, 0.8f));
            canvas.Renderer.Rect(bar with { Width = bar.Width * progress.Fraction }, canvas.Tokens.Main);
        }

        // Bottom buttons row.
        var btnRowR = new UiRect(winR.X + pad, wellR.Y + bodyH + 12f * s, innerW, btnH);
        var btnWidths = ResolveButtonWidths(minBtnWidths, btnRowR.Width, btnGap);
        DrawButtonsRow(canvas, player, buttons, btnWidths, btnRowR, btnGap, s, primaryDisabled: confirm.RemainingConfirmSeconds() > 0);

        canvas.Renderer.PopOpacity();
        canvas.Input.BlockedByWindow = prevBlocked;
        canvas.Scale = prevScale;
        return true;
    }

    #endregion

    #region Content Modes

    /// <summary>
    /// Draws scrollable centered/wrapped plain message text inside <paramref name="wellR"/>.
    /// </summary>
    static void DrawMessageTextBody(KitCanvas canvas, IReadOnlyList<string> lines, float px, float lineStep, UiRect wellR, float s)
    {
        float padX = 12f * s, padY = 10f * s;
        var innerR = new UiRect(wellR.X + padX, wellR.Y + padY, MathF.Max(20f, wellR.Width - padX * 2f), MathF.Max(20f, wellR.Height - padY * 2f));
        float contentH = lines.Count * lineStep;
        ulong scrollId = KitMotion.Id(0x7D00u);
        float scroll = canvas.Input.Scroll(scrollId, wellR, contentH, viewHeight: innerR.Height, barPadY: 4f * s, barHitW: 14f * s);

        canvas.Renderer.PushClip(innerR);
        float startY = contentH < innerR.Height ? innerR.Y + (innerR.Height - contentH) * 0.5f : innerR.Y - scroll;
        for (int i = 0; i < lines.Count; i++)
        {
            float ly = startY + i * lineStep;
            if (ly + lineStep >= innerR.Y && ly <= innerR.Y + innerR.Height && lines[i].Length > 0)
            {
                float lw = canvas.Renderer.MeasureText(lines[i], px);
                float lx = innerR.X + MathF.Max(0f, (innerR.Width - lw) * 0.5f);
                canvas.Renderer.DrawText(lines[i], lx, ly, px, canvas.Tokens.Main);
            }
        }

        canvas.Renderer.PopClip();
        if (contentH > innerR.Height + 1f)
            canvas.Scrollbar(scrollId, wellR, contentH, innerR.Height, insetRight: 3f, padY: 4f);
    }

    /// <summary>
    /// Computes the scrollable content well height for a <see cref="MessageLinkList"/> dialog.
    /// </summary>
    static float LinksBodyHeight(KitCanvas canvas, MessageLinkList list, float innerW, float bodyPx, float lineStep, float viewportH, float s)
    {
        var introLines = string.IsNullOrEmpty(list.Intro)
            ? []
            : canvas.Renderer.WrapText(list.Intro, MathF.Max(80f, innerW - 28f * s), bodyPx);
        float introH = introLines.Count > 0 ? introLines.Count * lineStep + 10f * s : 0f;
        float rowH = 50f * s;
        float gap = 6f * s;
        float contentH = introH + list.Links.Count * (rowH + gap) + 20f * s;
        return Math.Clamp(contentH, 96f * s, MathF.Min(360f * s, viewportH * 0.55f));
    }

    /// <summary>
    /// Draws a scrollable list of clickable link cards (<see cref="MessageLinkList"/>) inside <paramref name="wellR"/>.
    /// </summary>
    static void DrawLinksBody(KitCanvas canvas, MessageLinkList list, float bodyPx, float lineStep, UiRect wellR, float s)
    {
        float padX = 12f * s, padY = 10f * s, rowH = 50f * s, gap = 6f * s;
        var innerR = new UiRect(wellR.X + padX, wellR.Y + padY, MathF.Max(20f, wellR.Width - padX * 2f), MathF.Max(20f, wellR.Height - padY * 2f));
        var introLines = string.IsNullOrEmpty(list.Intro)
            ? []
            : canvas.Renderer.WrapText(list.Intro, MathF.Max(40f, innerR.Width - 14f * s), bodyPx);
        float introH = introLines.Count > 0 ? introLines.Count * lineStep + 8f * s : 0f;
        float contentH = introH + list.Links.Count * (rowH + gap);
        ulong scrollId = KitMotion.Id(0x7D30u);
        float scroll = canvas.Input.Scroll(scrollId, wellR, contentH, viewHeight: innerR.Height, barPadY: 4f * s, barHitW: 14f * s);
        float rowW = contentH > innerR.Height + 1f ? MathF.Max(40f, innerR.Width - 12f * s) : innerR.Width;

        canvas.Renderer.PushClip(innerR);
        float y = innerR.Y - scroll;
        for (int i = 0; i < introLines.Count; i++)
        {
            float ly = y + i * lineStep;
            if (ly + lineStep >= innerR.Y && ly <= innerR.Y + innerR.Height && introLines[i].Length > 0)
                canvas.Renderer.DrawText(introLines[i], innerR.X, ly, bodyPx, canvas.Tokens.Main);
        }

        y += introH;
        float urlPx = 11.5f * s;
        for (int i = 0; i < list.Links.Count; i++)
        {
            float rowY = y + i * (rowH + gap);
            if (rowY + rowH < innerR.Y || rowY > innerR.Y + innerR.Height) continue;

            var link = list.Links[i];
            var rowR = new UiRect(innerR.X, rowY, rowW, rowH);
            ulong rowId = KitMotion.Id(0x7D40u + (uint)i);
            var (clicked, hovered, _, drawR, _) = canvas.ForgedButtonFrame(rowId, rowR);
            float textX = drawR.X + 10f * s;
            float textW = MathF.Max(20f, drawR.Width - 20f * s);
            string summary = canvas.Renderer.FitText(link.Summary, textW, bodyPx);
            string url = canvas.Renderer.FitText(link.Url, textW, urlPx);
            canvas.Renderer.DrawText(summary, textX, drawR.Y + 7f * s, bodyPx, hovered ? canvas.Tokens.SelectedInk : canvas.Tokens.PaperLight);
            canvas.Renderer.DrawText(url, textX, drawR.Y + 27f * s, urlPx, hovered ? canvas.Tokens.PaperLight : canvas.Tokens.BrassLight);
            if (clicked) BrowserLink.Open(link.Url);
        }

        canvas.Renderer.PopClip();
        if (contentH > innerR.Height + 1f)
            canvas.Scrollbar(scrollId, wellR, contentH, innerR.Height, insetRight: 3f, padY: 4f);
    }

    /// <summary>
    /// Draws the interactive stack-split amount: <c>"Take N of M"</c> over the Meitou slider control (<see cref="KitCanvas.SteppedSlider"/>).
    /// </summary>
    static void DrawSplitAmountBody(KitCanvas canvas, PlayerInterface player, UiRect wellR, float s)
    {
        var split = player.StackSplitDialog;
        int max = Math.Max(1, split.Max);
        var labelR = new UiRect(wellR.X + 10f * s, wellR.Y + 10f * s, wellR.Width - 20f * s, 28f * s);
        canvas.DrawCenteredText(Loc.Tr("Take {1} of {2}", split.Amount, max), labelR, 14.5f * s, canvas.Tokens.PaperLight);

        var rowR = new UiRect(wellR.X + 14f * s, wellR.Y + 48f * s, wellR.Width - 28f * s, 28f * s);
        float next = canvas.SteppedSlider(KitMotion.Id(0x7D10u), rowR, split.Amount, 1, max, 1f, FormatAmount);
        split.Amount = Math.Clamp((int)next, 1, max);
    }

    /// <summary>
    /// The split amount as the slider's value box shows it.
    /// </summary>
    static string FormatAmount(float value) => ((int)value).ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Draws a text-input prompt hint and live text input box (<see cref="MessageTextInput"/>).
    /// </summary>
    static void DrawTextInputBody(KitCanvas canvas, MessageTextInput input, UiRect wellR, bool firstFrame, float s)
    {
        var hintR = new UiRect(wellR.X + 10f * s, wellR.Y + 10f * s, wellR.Width - 20f * s, 26f * s);
        canvas.DrawCenteredText(input.Hint, hintR, 12f * s, canvas.Tokens.GreyedBright);

        var boxR = new UiRect(wellR.X + 16f * s, wellR.Y + 46f * s, wellR.Width - 32f * s, 32f * s);
        ulong editId = KitMotion.Id(0x7D20u);
        if (firstFrame)
            canvas.Input.BeginEdit(editId, input.Text, boxR);

        string updated = input.Masked
            ? MeitouDialogWidgets.DrawTextInput(canvas, editId, boxR, input.Text, input.Placeholder, s, 13f, masked: true)
            : MeitouPanelHelpers.DrawSearchBox(canvas, editId, KitMotion.Id(0x7D21u),
                boxR, input.Text, input.Placeholder, s, showSearchIcon: false);
        input.Text = updated;
    }

    #endregion

    #region Buttons

    /// <summary>
    /// Collects the visible button definitions (<c>ButtonA</c>, optional <c>ButtonB</c> / <c>ButtonC</c>) matching <see cref="FrontendScreens"/>.
    /// </summary>
    static List<(string Widget, string Label, bool Primary)> CollectButtons(FrontendScreens.Confirmation confirm)
    {
        var list = new List<(string, string, bool)>(3)
        {
            ("ButtonA", confirm.ConfirmCaption(), true),
        };
        if (confirm.OkOnly) return list;

        if (confirm.Middle is { } mid)
        {
            list.Add(("ButtonB", mid.Caption, false));
            list.Add(("ButtonC", confirm.Cancel ?? TitleMenu.UpperTr("CANCEL"), false));
        }
        else
        {
            list.Add(("ButtonB", confirm.Cancel ?? TitleMenu.UpperTr("NO"), false));
        }

        return list;
    }

    /// <summary>
    /// Minimum pixel width for each button so its uppercase caption fits with horizontal padding.
    /// </summary>
    static float[] MeasureButtonWidths(KitCanvas canvas, List<(string Widget, string Label, bool Primary)> buttons, float s)
    {
        var widths = new float[buttons.Count];
        float minW = MinButtonWidth * s;
        float padX = ButtonPadX * s;
        float fontPx = 13f * s;
        for (int i = 0; i < buttons.Count; i++)
        {
            var (_, label, primary) = buttons[i];
            float tracking = (primary ? 0.7f : 0.6f) * s;
            float textW = canvas.Renderer.MeasureText(label, fontPx, tracking, uppercase: true);
            widths[i] = MathF.Max(minW, textW + padX);
        }

        return widths;
    }

    /// <summary>
    /// Sum of <paramref name="widths"/>.
    /// </summary>
    static float SumWidths(float[] widths)
    {
        float sum = 0f;
        for (int i = 0; i < widths.Length; i++) sum += widths[i];

        return sum;
    }

    /// <summary>
    /// Resolves final button widths inside <paramref name="rowWidth"/>: equal widths when every caption fits in an equal share, otherwise minimum
    /// widths with remaining space distributed evenly (or scaled proportionally if the viewport is too narrow).
    /// </summary>
    static float[] ResolveButtonWidths(float[] minWidths, float rowWidth, float gap)
    {
        int count = minWidths.Length;
        var resolved = new float[count];
        if (count == 0) return resolved;

        float avail = MathF.Max(1f, rowWidth - gap * Math.Max(0, count - 1));
        float equal = avail / count;
        float maxMin = 0f, sumMin = 0f;
        for (int i = 0; i < count; i++)
        {
            maxMin = MathF.Max(maxMin, minWidths[i]);
            sumMin += minWidths[i];
        }

        if (maxMin <= equal)
        {
            for (int i = 0; i < count; i++) resolved[i] = equal;
        }
        else if (sumMin <= avail)
        {
            float extra = (avail - sumMin) / count;
            for (int i = 0; i < count; i++) resolved[i] = minWidths[i] + extra;
        }
        else
        {
            float scale = avail / sumMin;
            for (int i = 0; i < count; i++) resolved[i] = minWidths[i] * scale;
        }

        return resolved;
    }

    /// <summary>
    /// Draws the bottom button row (<c>ButtonA</c> as worn parchment primary action; secondary choices as forged buttons).
    /// </summary>
    static void DrawButtonsRow(KitCanvas canvas, PlayerInterface player, List<(string Widget, string Label, bool Primary)> buttons,
        float[] widths, UiRect rowR, float gap, float s, bool primaryDisabled)
    {
        float x = rowR.X;
        float fontPx = 13f * s;
        for (int i = 0; i < buttons.Count; i++)
        {
            var (widget, label, primary) = buttons[i];
            float btnW = widths[i];
            var btnR = new UiRect(x, rowR.Y, btnW, rowR.Height);
            x += btnW + gap;

            float tracking = (primary ? 0.7f : 0.6f) * s;
            string fitted = canvas.Renderer.FitText(label, MathF.Max(12f * s, btnW - 12f * s), fontPx, tracking, uppercase: true);
            bool clicked;
            if (primary && primaryDisabled)
            {
                canvas.PaperCard(btnR, 4f, brightness: 0.62f, dropShadow: false);
                canvas.DrawCenteredText(fitted, btnR, fontPx, canvas.Tokens.GreyedBright, tracking, uppercase: true);
                clicked = false;
            }
            else if (primary)
            {
                var (hov, pressed, c, _, _) = canvas.Input.Interact(KitMotion.Id(0x7D30u, i), btnR, focusable: true);
                var drawR = pressed ? btnR with { Y = btnR.Y + 1f } : btnR;
                canvas.PaperCard(drawR, 4f, brightness: pressed ? 0.94f : hov ? 1.08f : 1.00f, dropShadow: false);
                canvas.DrawCenteredText(fitted, drawR, fontPx, canvas.Tokens.Secondary, tracking, uppercase: true);
                clicked = c;
            }
            else
            {
                clicked = canvas.ForgedButton(KitMotion.Id(0x7D30u, i), btnR, fitted, fontSize: 13f);
            }

            if (clicked)
            {
                var e = new MyGuiEvent("message", widget, widget);
                player.InterfaceSounds.SoundForScreen(e);
                player.Frontend.HandleFrontendAction(e);
                return;
            }
        }
    }

    #endregion
}
