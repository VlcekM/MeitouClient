using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Ui.Kit;
using Meitou.Localisation;
using Meitou.Simulation.Dialogue;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// Native Meitou UI NPC Conversation / Dialogue panel (<c>"dialogue"</c>): unified bottom-center rust plate with live NPC and player portraits,
/// folded worn-parchment speaker bar, scrollable weathered dark iron dialogue well, and numbered forged reply choices (including mod replies).
/// </summary>
internal sealed class MeitouDialogueWindow
{
    #region Constants & Fields

    /// <summary>
    /// Logical width and spacing of the conversation window.
    /// </summary>
    const float LogicalWidth = 920f, Pad = 12f, HeaderHeight = 32f, ChoiceGap = 5f;

    /// <summary>
    /// Last displayed NPC text (used to reset the NPC text scroll to top on new lines).
    /// </summary>
    string? _lastLine;

    /// <summary>
    /// Open/close fade progress (<c>0..1</c>).
    /// </summary>
    float _openProgress;

    #endregion

    #region Entry Point

    /// <summary>
    /// Draws the native Meitou Dialogue panel when <c>"dialogue"</c> is open; returns <see langword="true"/> when drawn.
    /// </summary>
    public bool Draw(KitCanvas canvas, PlayerInterface player, float viewportW, float viewportH, float baseScale,
        SampledTexture? portraitAtlas, int portraitAtlasW, int portraitAtlasH)
    {
        var talk = player.Session.CurrentSnapshot.Conversation;
        bool isOpen = player.UiVisible && !player.TitleOpen && !player.HideHudForSettings
            && player.FaithfulScreens.IsOpen("dialogue") && talk is not null;

        _openProgress = canvas.Motion.Advance(_openProgress, isOpen ? 0.18f : -0.10f);
        if (_openProgress <= 0.001f || talk is null) return false;

        float ease = 1f - MathF.Pow(1f - _openProgress, 3f);
        float prevScale = canvas.Scale;
        bool prevBlocked = canvas.Input.BlockedByWindow;
        float s = HudComposer.WindowScale(baseScale, (viewportW - 32f) / LogicalWidth, 0.65f);
        canvas.Scale = s;
        canvas.Input.BlockedByWindow = !isOpen || player.FaithfulScreens.IsOpen("message") || player.FaithfulScreens.IsOpen("menu");

        var choices = player.DialogueWindow.Choices(talk);
        float w = LogicalWidth * s;
        float pad = Pad * s;
        // Portrait size matches the Faithful UI's dialogue portraits (FaithfulPortraitSize = 128); Meitou's hardcoded 96 made them too small (#3901).
        float portSz = CharacterRenderer.FaithfulPortraitSize * s;
        float headH = HeaderHeight * s;
        float npcWellH = 104f * s;
        float topSectionH = MathF.Max(portSz, headH + 6f * s + npcWellH);

        float rightColW = w - pad * 2f - portSz - 12f * s;
        float choicePx = 13f * s;
        float choiceLineH = canvas.Renderer.LineHeight(choicePx);
        float choiceTextW = MathF.Max(80f, rightColW - 46f * s);
        var wrappedChoices = new List<IReadOnlyList<string>>(choices.Count);
        float choicesContentH = 0f;
        for (int i = 0; i < choices.Count; i++)
        {
            var lines = canvas.Renderer.WrapText(choices[i], choiceTextW, choicePx);
            wrappedChoices.Add(lines);
            float rh = MathF.Max(30f * s, lines.Count * choiceLineH + 12f * s);
            choicesContentH += rh + (i + 1 < choices.Count ? ChoiceGap * s : 0f);
        }

        float maxChoicesH = MathF.Min(230f * s, viewportH * 0.34f);
        float choicesAreaH = MathF.Max(portSz - 24f * s, MathF.Min(maxChoicesH, choicesContentH + 8f * s));
        float botSectionH = MathF.Max(portSz, 24f * s + choicesAreaH);
        float totalH = pad + topSectionH + 16f * s + botSectionH + pad;
        float slideY = (1f - ease) * 28f * s;
        var winR = new UiRect(MathF.Round((viewportW - w) * 0.5f), MathF.Round(viewportH - totalH - 20f * s + slideY), w, totalH);
        if (isOpen) canvas.Input.RegisterOverlayHitArea(winR);

        canvas.Renderer.PushOpacity(ease);
        canvas.Plate(winR, canvas.Tokens.RadiusWindow, tileOffset: new Vector2(-110f, -60f));

        // Top section: NPC portrait + folded parchment speaker header + spoken line well
        float topY = winR.Y + pad;
        var npcPortR = new UiRect(winR.X + pad, topY, portSz, portSz);
        DrawPortraitFrame(canvas, portraitAtlas, portraitAtlasW, portraitAtlasH, PortraitBar.DialogueNpcCell, npcPortR, s);

        float rightX = npcPortR.X + portSz + 12f * s;
        var headR = new UiRect(rightX, topY, rightColW, headH);
        if (DrawSpeakerHeader(canvas, player, talk, headR, s))
        {
            canvas.Renderer.PopOpacity();
            canvas.Input.BlockedByWindow = prevBlocked;
            canvas.Scale = prevScale;
            return true;
        }

        var npcWellR = new UiRect(rightX, headR.Y + headH + 6f * s, rightColW, npcWellH);
        DrawNpcLine(canvas, talk.Text, npcWellR, s);

        // Divider rule between NPC and Player halves
        float divY = topY + topSectionH + 8f * s;
        canvas.Rule(winR.X + pad, divY, w - pad * 2f, soft: false);

        // Bottom section: Player portrait + player name/money row + numbered forged choices
        float botY = divY + 8f * s;
        var playerPortR = new UiRect(winR.X + pad, botY, portSz, portSz);
        DrawPortraitFrame(canvas, portraitAtlas, portraitAtlasW, portraitAtlasH, PortraitBar.DialoguePlayerCell, playerPortR, s);

        float playerRowH = 22f * s;
        DrawPlayerMeta(canvas, talk, new UiRect(rightX, botY, rightColW, playerRowH), s);

        var choicesR = new UiRect(rightX, botY + playerRowH + 4f * s, rightColW, MathF.Max(40f, winR.Y + winR.Height - pad - (botY + playerRowH + 4f * s)));
        DrawChoices(canvas, player, talk, wrappedChoices, choicesContentH, choicePx, choiceLineH, choicesR, s);

        canvas.Renderer.PopOpacity();
        canvas.Input.BlockedByWindow = prevBlocked;
        canvas.Scale = prevScale;
        return true;
    }

    #endregion

    #region Sections

    /// <summary>
    /// Draws the folded parchment speaker header with the NPC's name and a forged close button.
    /// </summary>
    static bool DrawSpeakerHeader(KitCanvas canvas, PlayerInterface player, ConversationView talk, UiRect headR, float s)
    {
        canvas.PaperCard(headR, 4f, dropShadow: false);

        float closeSz = 22f * s;
        var closeR = new UiRect(headR.X + headR.Width - closeSz - 5f * s, headR.Y + (headR.Height - closeSz) * 0.5f, closeSz, closeSz);
        if (canvas.ForgedButton(KitMotion.Id(0x7C00u), closeR, "x", fontSize: 11.5f, uppercase: false))
        {
            player.FaithfulScreens.Close("dialogue");
            return true;
        }

        float px = 14.5f * s;
        string name = canvas.Renderer.FitText(talk.SpeakerName, MathF.Max(20f, closeR.X - headR.X - 18f * s), px, 0.5f * s, uppercase: true);
        canvas.Renderer.DrawText(name, headR.X + 10f * s, headR.Y + (headR.Height - canvas.Renderer.LineHeight(px)) * 0.5f,
            px, canvas.Tokens.Secondary, 0.5f * s);
        return false;
    }

    /// <summary>
    /// Draws the scrollable weathered dark iron well holding the NPC's spoken dialogue line.
    /// </summary>
    void DrawNpcLine(KitCanvas canvas, string text, UiRect wellR, float s)
    {
        MeitouPanelHelpers.DrawWarmWell(canvas, wellR, 4f);
        float padX = 12f * s, padY = 9f * s;
        var innerR = new UiRect(wellR.X + padX, wellR.Y + padY, MathF.Max(20f, wellR.Width - padX * 2f - 10f * s), MathF.Max(20f, wellR.Height - padY * 2f));
        float px = 13.5f * s;
        float lineStep = canvas.Renderer.LineHeight(px) + 2f * s;
        var lines = canvas.Renderer.WrapText(text, innerR.Width, px);
        float contentH = lines.Count * lineStep;

        ulong scrollId = KitMotion.Id(0x7C10u);
        if (!string.Equals(_lastLine, text, StringComparison.Ordinal))
        {
            _lastLine = text;
            canvas.Input.SetScroll(scrollId, 0f);
        }

        float scroll = canvas.Input.Scroll(scrollId, wellR, contentH, viewHeight: innerR.Height, barPadY: 5f * s, barHitW: 14f * s);
        canvas.Renderer.PushClip(innerR);
        float y = innerR.Y - scroll;
        for (int i = 0; i < lines.Count; i++)
        {
            if (y + lineStep >= innerR.Y && y <= innerR.Y + innerR.Height && lines[i].Length > 0)
                canvas.Renderer.DrawText(lines[i], innerR.X, y, px, canvas.Tokens.PaperLight);
            y += lineStep;
        }

        canvas.Renderer.PopClip();
        canvas.Scrollbar(scrollId, wellR, contentH, innerR.Height, insetRight: 3f, padY: 5f);
    }

    /// <summary>
    /// Draws the player character's name on the left and current money readout on the right.
    /// </summary>
    static void DrawPlayerMeta(KitCanvas canvas, ConversationView talk, UiRect r, float s)
    {
        float px = 12.5f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        canvas.Renderer.DrawText(talk.PlayerName, r.X + 2f * s, ty, px, canvas.Tokens.BrassLight, 0.4f * s, uppercase: true);

        string money = string.Concat(Loc.Tr("Money:"), " c.", talk.PlayerMoney.ToString("N0", CultureInfo.InvariantCulture));
        float mw = canvas.Renderer.MeasureText(money, px);
        canvas.Renderer.DrawText(money, r.X + r.Width - mw - 2f * s, ty, px, canvas.Tokens.Main);
    }

    /// <summary>
    /// Draws the scrollable numbered reply buttons (matching number keys <c>1..9</c>).
    /// </summary>
    static void DrawChoices(KitCanvas canvas, PlayerInterface player, ConversationView talk, List<IReadOnlyList<string>> wrappedChoices,
        float contentH, float px, float lineH, UiRect areaR, float s)
    {
        ulong scrollId = KitMotion.Id(0x7C20u);
        float scroll = canvas.Input.Scroll(scrollId, areaR, contentH, viewHeight: areaR.Height, barPadY: 4f * s, barHitW: 14f * s);
        float listW = contentH > areaR.Height + 1f ? areaR.Width - 12f * s : areaR.Width;
        var clipR = new UiRect(areaR.X, areaR.Y, listW, areaR.Height);

        canvas.Renderer.PushClip(clipR);
        float y = areaR.Y - scroll;
        float gap = ChoiceGap * s;
        float chipW = 24f * s;

        for (int i = 0; i < wrappedChoices.Count; i++)
        {
            var lines = wrappedChoices[i];
            float rowH = MathF.Max(30f * s, lines.Count * lineH + 12f * s);
            var rowR = new UiRect(areaR.X, y, listW, rowH);
            if (rowR.Y + rowR.Height >= clipR.Y && rowR.Y <= clipR.Y + clipR.Height)
            {
                var hitR = rowR.Intersect(clipR);
                var (clicked, hov, _, drawR, _) = hitR.Width > 0f && hitR.Height > 0f
                    ? canvas.ForgedButtonFrame(KitMotion.Id(0x7C30u, i), rowR, selected: false)
                    : (false, false, false, rowR, canvas.Tokens.Main);

                if (clicked)
                {
                    player.DialogueWindow.Choose(talk, i);
                    break;
                }

                // Number key chip on the left ([1]..[9])
                float chipH = 20f * s;
                var chipR = new UiRect(drawR.X + 7f * s, drawR.Y + (drawR.Height - chipH) * 0.5f, chipW, chipH);
                canvas.Renderer.Rect(chipR, UiTokens.Rgba(14, 11, 9, 0.85f), 3f * s,
                    hov ? canvas.Tokens.BrassLight with { W = 0.75f } : canvas.Tokens.PlateRimSoft, 1f);
                string num = (i + 1).ToString(CultureInfo.InvariantCulture);
                canvas.DrawCenteredText(num, chipR, 11f * s, hov ? canvas.Tokens.PaperLight : canvas.Tokens.BrassLight);

                float tx = chipR.X + chipW + 9f * s;
                float textBlockH = lines.Count * lineH;
                float ty = drawR.Y + (drawR.Height - textBlockH) * 0.5f;
                var ink = hov ? canvas.Tokens.Good : canvas.Tokens.Main;
                for (int l = 0; l < lines.Count; l++)
                    canvas.Renderer.DrawText(lines[l], tx, ty + l * lineH, px, ink);
            }

            y += rowH + gap;
        }

        canvas.Renderer.PopClip();
        if (contentH > areaR.Height + 1f)
            canvas.Scrollbar(scrollId, areaR, contentH, areaR.Height, insetRight: 2f, padY: 4f);
    }

    /// <summary>
    /// Draws a live dialogue portrait from the shared portrait atlas cell with soft edge fade.
    /// </summary>
    static void DrawPortraitFrame(KitCanvas canvas, SampledTexture? portraitAtlas, int atlasW, int atlasH, int cell, UiRect frameR, float s)
    {
        canvas.Renderer.Rect(frameR, UiTokens.Rgba(34, 28, 24, 0.94f), 4f * s, canvas.Tokens.PlateRim, 1f);
        if (portraitAtlas is not { } tex || atlasW <= 0 || atlasH <= 0) return;

        const int cellSize = 256;
        int cols = Math.Max(1, atlasW / cellSize);
        int cx = (cell % cols) * cellSize;
        int cy = (cell / cols) * cellSize;
        var uv = new Vector4(cx / (float)atlasW, cy / (float)atlasH, (cx + cellSize) / (float)atlasW, (cy + cellSize) / (float)atlasH);
        var inner = new UiRect(frameR.X + 2f, frameR.Y + 2f, frameR.Width - 4f, frameR.Height - 4f);
        canvas.Renderer.Texture(tex, inner, uv, Vector4.One, 3f * s, flipV: true, bottomFade: 0.10f, sideFade: 0.08f, topFade: 0.05f);
    }

    #endregion
}
