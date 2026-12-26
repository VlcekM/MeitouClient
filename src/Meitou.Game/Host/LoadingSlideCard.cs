using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Multiplayer;
using Meitou.Game.Rendering.Ui;
using Meitou.Game.Ui;
using Meitou.Game.Ui.Hud;
using Meitou.Game.Ui.Kit;
using Meitou.Simulation;
using Meitou.Simulation.Player;

namespace Meitou.Game.Host;

/// <summary>
/// Bottom-right Meitou rust plate showing the Clans <c>/motd</c> onboarding slides (<see cref="ClansGuideSlides"/>) in place of the loading tip
/// while connecting to and loading a Clans multiplayer server. Cycles automatically while loading and steps on Left/Right arrow keys.
/// </summary>
sealed class LoadingSlideCard
{
    /// <summary>
    /// Seconds each slide stays on screen before advancing automatically.
    /// </summary>
    const double SlideSeconds = 8.0;

    /// <summary>
    /// Logical layout dimensions at 1080 rows.
    /// </summary>
    const float PreferredWidth = 500f, MinWidth = 260f, Margin = 40f, Pad = 12f, HeaderHeight = 34f, Gap = 8f, DotsHeight = 10f,
        LinkHeight = 20f;

    /// <summary>
    /// Active slides for the current multiplayer load; null for single-player, main menu, and Co-op loads.
    /// </summary>
    IReadOnlyList<ClansGuideSlides.Slide>? _slides;

    /// <summary>
    /// Zero-based index of the slide currently shown.
    /// </summary>
    int _index;

    /// <summary>
    /// Clock time (seconds) when the current slide began showing.
    /// </summary>
    double _slideStartedAt;

    /// <summary>
    /// Last drawn hit rectangle of the <see cref="BrowserLink.KenshiWikiMultiplayerLabel"/> link in framebuffer pixels; empty when hidden or exiting.
    /// </summary>
    UiRect _wikiLinkRect;

    /// <summary>
    /// Last pointer position in framebuffer pixels while the loading screen covers the window.
    /// </summary>
    Vector2 _pointer = new(-1f, -1f);

    /// <summary>
    /// Whether the loading screen should draw the multiplayer slide card instead of the tip card.
    /// </summary>
    public bool Active => _slides is { Count: > 0 };

    /// <summary>
    /// Enables the Clans onboarding slides when <paramref name="snapshot"/> is a Clans multiplayer server; otherwise clears them.
    /// </summary>
    public void Set(WorldSnapshot? snapshot, Random random, double now)
    {
        if (snapshot is not { Viewer.Mode: PlayerMode.FreeClans })
        {
            Clear();
            return;
        }

        _slides = ClansGuideSlides.Build(snapshot.Rules);
        _index = _slides.Count > 0 ? random.Next(_slides.Count) : 0;
        _slideStartedAt = now;
    }

    /// <summary>
    /// Clears the multiplayer slides so the loading screen shows normal tips again.
    /// </summary>
    public void Clear() => (_slides, _index, _slideStartedAt, _wikiLinkRect) = (null, 0, 0, default);

    /// <summary>
    /// Updates the pointer position in framebuffer pixels for link hover feedback while covered.
    /// </summary>
    public void PointerMove(Vector2 pointer) => _pointer = pointer;

    /// <summary>
    /// Opens the active slide's Kenshi Wiki Meitou multiplayer section when <paramref name="pointer"/> clicks the wiki link; returns true if handled.
    /// </summary>
    public bool Click(Vector2 pointer)
    {
        if (_slides is not { Count: > 0 } slides || _wikiLinkRect.Width <= 0f || !_wikiLinkRect.Contains(pointer.X, pointer.Y)) return false;

        int index = Math.Clamp(_index, 0, slides.Count - 1);
        BrowserLink.Open(BrowserLink.KenshiWiki(slides[index].WikiPath));
        return true;
    }

    /// <summary>
    /// Advances the active slide by <paramref name="delta"/> (wrapping around) and resets the auto-advance timer.
    /// </summary>
    public void Step(int delta, double now)
    {
        if (_slides is not { Count: > 0 } slides) return;

        _index = (_index + delta % slides.Count + slides.Count) % slides.Count;
        _slideStartedAt = now;
    }

    /// <summary>
    /// Draws the bottom-right Meitou slide plate onto <paramref name="canvas"/>, sliding out to the right with <paramref name="departure"/>.
    /// </summary>
    public void Draw(KitCanvas canvas, UiTextureStore? textures, int width, int height, float leftBoxWidth, float s, float departure,
        float opacity, double now)
    {
        if (_slides is not { Count: > 0 } slides || opacity <= 0.001f) return;

        double elapsed = Math.Max(0, now - _slideStartedAt);
        if (departure <= 0f && elapsed >= SlideSeconds)
        {
            _index = (_index + 1) % slides.Count;
            _slideStartedAt = now;
            elapsed = 0;
        }

        var slide = slides[_index];
        ClansGuideSlides.EnsureImage(textures, slide);

        float margin = Margin * s;
        float cardW = MathF.Min(PreferredWidth * s, MathF.Max(MinWidth * s, width - leftBoxWidth - margin * 3f));
        float pad = Pad * s;
        float innerW = MathF.Max(60f * s, cardW - pad * 2f);
        float headH = HeaderHeight * s;
        float gap = Gap * s;
        float dotsH = DotsHeight * s;
        float linkH = LinkHeight * s;

        float maxCardH = MathF.Max(200f * s, height - margin * 2f);
        float imgH = MathF.Round(MathF.Min(innerW * (9f / 16f), maxCardH * 0.50f));

        float titlePx = 14.5f * s;
        float descPx = 12.5f * s;
        float wellPadX = 12f * s, wellPadY = 8f * s;
        float titleH = canvas.Renderer.LineHeight(titlePx);
        float lineStep = canvas.Renderer.LineHeight(descPx) + 2.5f * s;
        var lines = canvas.Renderer.WrapText(slide.Description, MathF.Max(40f, innerW - wellPadX * 2f), descPx);

        float desiredWellH = wellPadY * 2f + titleH + 5f * s + lines.Count * lineStep;
        float fixedH = headH + pad + imgH + gap + gap + dotsH + gap * 0.75f + linkH + pad * 0.85f;
        float wellH = MathF.Min(desiredWellH, MathF.Max(60f * s, maxCardH - fixedH));
        float cardH = MathF.Min(maxCardH, fixedH + wellH);

        float slideOut = (cardW + margin + 24f * s) * departure;
        var cardR = new UiRect(MathF.Round(width - margin - cardW + slideOut), MathF.Round(height - margin - cardH),
            MathF.Round(cardW), MathF.Round(cardH));

        float prevScale = canvas.Scale;
        canvas.Scale = s;
        canvas.Renderer.PushOpacity(opacity);

        canvas.Plate(cardR, canvas.Tokens.RadiusCard, dropShadow: true);
        DrawHeader(canvas, new UiRect(cardR.X, cardR.Y, cardR.Width, headH), _index, slides.Count, pad, s);

        float y = cardR.Y + headH + pad;
        DrawScreenshot(canvas, textures, slide, new UiRect(cardR.X + pad, y, innerW, imgH), s);
        y += imgH + gap;

        DrawDescription(canvas, slide.Title, lines, new UiRect(cardR.X + pad, y, innerW, wellH), titlePx, descPx, titleH, lineStep, wellPadX,
            wellPadY, s);
        y += wellH + gap;

        float progress = (float)Math.Clamp(elapsed / SlideSeconds, 0, 1);
        DrawProgressPills(canvas, new UiRect(cardR.X + pad, y, innerW, dotsH), _index, slides.Count, progress, s);
        y += dotsH + gap * 0.75f;

        DrawWikiLink(canvas, new UiRect(cardR.X + pad, y, innerW, linkH), departure, s);

        canvas.Renderer.PopOpacity();
        canvas.Scale = prevScale;
    }

    /// <summary>
    /// Draws the dark header strip with <c>CLANS GUIDE</c> on the left and the slide counter on the right.
    /// </summary>
    static void DrawHeader(KitCanvas canvas, UiRect r, int index, int total, float pad, float s)
    {
        float line = MathF.Max(1f, MathF.Round(s));
        canvas.Renderer.Rect(new UiRect(r.X + line, r.Y + line, r.Width - line * 2f, r.Height - line),
            UiTokens.Rgba(10, 8, 7, 0.44f), canvas.Tokens.RadiusCard * s);
        canvas.Rule(r.X + line, r.Y + r.Height - line, r.Width - line * 2f);

        float px = 11f * s;
        float ty = r.Y + (r.Height - canvas.Renderer.LineHeight(px)) * 0.5f;
        canvas.Renderer.DrawText(Loc.Tr("Clans guide"), r.X + pad, ty, px, canvas.Tokens.BrassLight, 0.8f * s, uppercase: true);

        string counter = Loc.Tr("{1} / {2}", index + 1, total);
        float cw = canvas.Renderer.MeasureText(counter, px);
        canvas.Renderer.DrawText(counter, r.X + r.Width - pad - cw, ty, px, canvas.Tokens.PaperLight);
    }

    /// <summary>
    /// Draws the active slide's embedded screenshot aspect-fitted inside a dark rimmed frame.
    /// </summary>
    static void DrawScreenshot(KitCanvas canvas, UiTextureStore? textures, ClansGuideSlides.Slide slide, UiRect r, float s)
    {
        canvas.Renderer.Rect(r, UiTokens.Rgba(10, 8, 7, 0.94f), 4f * s, canvas.Tokens.PlateRim, 1.1f * s);

        if (ClansGuideSlides.TextureOf(textures, slide.TextureKey) is { Width: > 0, Height: > 0 } tex)
        {
            var inner = new UiRect(r.X + 2f * s, r.Y + 2f * s, r.Width - 4f * s, r.Height - 4f * s);
            float fit = MathF.Min(inner.Width / tex.Width, inner.Height / tex.Height);
            float dw = tex.Width * fit;
            float dh = tex.Height * fit;
            var dst = new UiRect(inner.X + (inner.Width - dw) * 0.5f, inner.Y + (inner.Height - dh) * 0.5f, dw, dh);
            canvas.Renderer.Texture(tex.Sampled, dst, new Vector4(0f, 0f, 1f, 1f), Vector4.One, radius: 2.5f * s);
            return;
        }

        canvas.DrawCenteredText(slide.Title, r, 13f * s, canvas.Tokens.GreyedBright);
    }

    /// <summary>
    /// Draws the warm recessed well containing the slide title and wrapped description lines.
    /// </summary>
    static void DrawDescription(KitCanvas canvas, string title, IReadOnlyList<string> lines, UiRect r, float titlePx, float descPx,
        float titleH, float lineStep, float padX, float padY, float s)
    {
        MeitouPanelHelpers.DrawWarmWell(canvas, r, 4f);

        string fittedTitle = canvas.Renderer.FitText(title, MathF.Max(40f, r.Width - padX * 2f), titlePx);
        canvas.Renderer.DrawText(fittedTitle, r.X + padX, r.Y + padY, titlePx, canvas.Tokens.PaperLight);

        float descTop = r.Y + padY + titleH + 5f * s;
        var clipR = new UiRect(r.X + padX, descTop, MathF.Max(20f, r.Width - padX * 2f), MathF.Max(10f, r.Y + r.Height - descTop - padY * 0.5f));
        canvas.Renderer.PushClip(clipR);
        for (int i = 0; i < lines.Count; i++)
        {
            float ly = descTop + i * lineStep;
            if (ly > clipR.Y + clipR.Height) break;
            if (lines[i].Length > 0) canvas.Renderer.DrawText(lines[i], clipR.X, ly, descPx, canvas.Tokens.Main);
        }

        canvas.Renderer.PopClip();
    }

    /// <summary>
    /// Draws horizontal slide indicator bars across <paramref name="r"/>, filling the active slide's bar as its auto-advance timer runs.
    /// </summary>
    static void DrawProgressPills(KitCanvas canvas, UiRect r, int index, int count, float progress, float s)
    {
        float gap = 5f * s;
        float barH = MathF.Max(4f, 5f * s);
        float barY = r.Y + (r.Height - barH) * 0.5f;
        float segW = MathF.Max(8f, (r.Width - Math.Max(0, count - 1) * gap) / Math.Max(1, count));
        float rad = barH * 0.5f;

        for (int i = 0; i < count; i++)
        {
            var segR = new UiRect(r.X + i * (segW + gap), barY, segW, barH);
            bool active = i == index;
            var fill = active ? UiTokens.Rgba(62, 50, 36, 0.90f) : UiTokens.Rgba(20, 17, 14, 0.85f);
            var rim = active ? canvas.Tokens.BrassLight : canvas.Tokens.PlateRimSoft;
            canvas.Renderer.Rect(segR, fill, rad, rim, 1f);

            if (active && progress > 0.01f)
            {
                float fillW = MathF.Max(barH, segW * progress);
                canvas.Renderer.Rect(new UiRect(segR.X, segR.Y, MathF.Min(segW, fillW), barH), canvas.Tokens.BrassLight, rad);
            }
        }
    }

    /// <summary>
    /// Draws a centred, underlined, clickable <see cref="BrowserLink.KenshiWikiMultiplayerLabel"/> link at the foot of the card.
    /// </summary>
    void DrawWikiLink(KitCanvas canvas, UiRect r, float departure, float s)
    {
        float px = 12f * s;
        string label = canvas.Renderer.FitText(BrowserLink.KenshiWikiMultiplayerLabel, r.Width, px);
        float textW = canvas.Renderer.MeasureText(label, px);
        float textH = canvas.Renderer.LineHeight(px);
        float tx = r.X + (r.Width - textW) * 0.5f;
        float ty = r.Y + (r.Height - textH) * 0.5f;
        float hitPad = 4f * s;
        var hitR = new UiRect(tx - hitPad, r.Y - hitPad * 0.5f, textW + hitPad * 2f, r.Height + hitPad);
        _wikiLinkRect = departure <= 0f ? hitR : default;

        bool hovered = _wikiLinkRect.Width > 0f && _wikiLinkRect.Contains(_pointer.X, _pointer.Y);
        var colour = hovered ? canvas.Tokens.PaperLight : canvas.Tokens.BrassLight;
        canvas.Renderer.DrawText(label, tx, ty, px, colour);

        float underlineH = MathF.Max(1f, MathF.Round(s));
        canvas.Renderer.Rect(new UiRect(tx, ty + textH - underlineH, textW, underlineH), colour with { W = hovered ? 0.9f : 0.6f });
    }
}
