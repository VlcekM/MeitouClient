using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// The native help panel uses the same controls and hit areas as Faithful. Only the artwork changes.
/// </summary>
static class HelpMenuPainter
{
    /// <summary>
    /// Meitou's dark plate with small parchment icons and a quieter community footer.
    /// </summary>
    internal static void Draw(KitCanvas canvas, IReadOnlyList<UiControl> controls, Vector2 pointer, bool down, int width, int height, float scale)
    {
        if (Find("Root") is not { Bounds: var root }) return;

        float s = Math.Min(scale, root.Width / 540f);
        canvas.Renderer.Rect(new(0, 0, width, height), UiTokens.Rgba(12, 9, 6, 0.38f));
        canvas.Plate(root, 6f);
        if (Find("lbTitle") is { } title)
        {
            canvas.Rule(title.Bounds.X + 12 * s, title.Bounds.Y + title.Bounds.Height, title.Bounds.Width - 24 * s);
            canvas.DrawCenteredText(title.Caption, title.Bounds, 19f * s, canvas.Tokens.PaperLight, 1.5f * s, uppercase: true);
        }

        Route("AssistanceButton", "ServerHint", UiTokens.Rgba(92, 48, 9, 1));
        Route("ReportBug", "BugHint", UiTokens.Rgba(121, 34, 20, 1));
        Route("SuggestButton", "SuggestHint", UiTokens.Rgba(22, 65, 55, 1));
        if (Find("CommunityHint") is { } hint)
        {
            var r = hint.Bounds;
            canvas.Rule(r.X, r.Y, r.Width);
            canvas.DrawCenteredText(hint.Caption, r, 13f * s, canvas.Tokens.BrassLight);
        }

        foreach (var c in controls)
            if (c.Name is "CommunityButton" or "CloseButton" or "UpButton" or "DownButton")
                MeitouMyGuiScreens.DrawForgedButton(canvas, c, pointer, down, false, false, s);

        UiControl? Find(string name) => controls.FirstOrDefault(c => c.Name == name);

        void Route(string name, string description, Vector4 colour)
        {
            if (Find(name) is not { } button || Find(description) is not { } detail) return;

            DrawRoute(canvas, button, detail, pointer, down, colour, s);
        }
    }

    /// <summary>
    /// Frame each label and its explanation as a single choice. The rim and fill brighten on hover.
    /// </summary>
    static void DrawRoute(KitCanvas canvas, UiControl button, UiControl hint, Vector2 pointer, bool down, Vector4 colour, float s)
    {
        var r = button.Bounds;
        bool hover = r.Contains(pointer.X, pointer.Y);
        var tokens = canvas.Tokens;
        var fill = hover ? tokens.SelectedFill : tokens.PaperLight with { W = 0.07f };
        var rim = hover ? tokens.FocusRing : tokens.PlateRim;
        canvas.Renderer.Rect(r, hover && down ? tokens.WellFill : fill, 5f * s, rim, 1f);

        float cy = r.Y + r.Height * 0.5f;
        float cx = r.X + 36f * s;
        float half = 23f * s;
        canvas.PaperCard(new(cx - half, cy - half, 2 * half, 2 * half), 6f, hover ? 1.35f : 1.2f, dropShadow: false);
        DrawSymbol(canvas, button.Name, new(cx, cy), colour, 0.8f * s);
        DrawLabel(canvas, button, hint, hover, s);

        var arrow = hover ? tokens.SelectedInk : tokens.Main;
        float edge = r.X + r.Width - 21f * s;
        canvas.Renderer.Line(new(edge - 6f * s, cy - 6f * s), new(edge, cy), 1.6f * s, arrow);
        canvas.Renderer.Line(new(edge - 6f * s, cy + 6f * s), new(edge, cy), 1.6f * s, arrow);
    }

    /// <summary>
    /// Centre the label and its explanation together, allowing extra lines for translated hints and long server names.
    /// </summary>
    static void DrawLabel(KitCanvas canvas, UiControl button, UiControl hint, bool hover, float s)
    {
        var r = button.Bounds;
        var renderer = canvas.Renderer;
        float x = r.X + 71f * s;
        float w = r.Width - 108f * s;
        float px = 18f * s, detailPx = 13f * s;
        float titleHeight = renderer.LineHeight(px) + 2f * s;
        float lineHeight = renderer.LineHeight(detailPx);
        var lines = renderer.WrapText(hint.Caption, w, detailPx);
        float top = r.Y + (r.Height - titleHeight - lines.Count * lineHeight) * 0.5f;
        var ink = hover ? canvas.Tokens.SelectedInk : canvas.Tokens.PaperLight;
        renderer.DrawText(renderer.FitText(button.Caption, w, px), x, top, px, ink);

        for (int i = 0; i < lines.Count; i++)
            renderer.DrawText(lines[i], x, top + titleHeight + i * lineHeight, detailPx, hover ? canvas.Tokens.PaperLight : canvas.Tokens.Main);
    }

    /// <summary>
    /// Small line icons for moderation, bugs and suggestions, drawn at the same scale as their labels.
    /// </summary>
    static void DrawSymbol(KitCanvas canvas, string name, Vector2 centre, Vector4 ink, float s)
    {
        if (name == "AssistanceButton")
        {
            Stroke(0, -16, 14, -11, 12, 5, 7, 12, 0, 17, -7, 12, -12, 5, -14, -11, 0, -16);
            Stroke(-7, 0, -2, 5, 7, -5);
        }
        else if (name == "ReportBug")
        {
            Stroke(-9, -6, 9, -6, 9, 6, 6, 11, 0, 14, -6, 11, -9, 6, -9, -6);
            Stroke(-6, -6, -4, -11, 4, -11, 6, -6);
            Stroke(0, -1, 0, 13);
            foreach (int side in new[] { -1, 1 })
            {
                Stroke(4 * side, -11, 8 * side, -16);
                Stroke(9 * side, -4, 15 * side, -9);
                Stroke(9 * side, 2, 16 * side, 2);
                Stroke(8 * side, 7, 15 * side, 13);
            }
        }
        else
        {
            Stroke(-5, 9, -6, 5, -11, -2, -11, -8, -7, -13, 0, -15, 7, -13, 11, -8, 11, -2, 6, 5, 5, 9, -5, 9);
            Stroke(-5, 13, 5, 13);
            Stroke(-2, 17, 2, 17);
            Stroke(-4, -3, 0, 1, 4, -3);
            Stroke(0, 1, 0, 9);
        }

        void Stroke(params ReadOnlySpan<int> points)
        {
            for (int i = 2; i < points.Length; i += 2)
            {
                var a = new Vector2(points[i - 2], points[i - 1]);
                var b = new Vector2(points[i], points[i + 1]);
                canvas.Renderer.Line(centre + a * s, centre + b * s, 2f * s, ink);
            }
        }
    }
}
