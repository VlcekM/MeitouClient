using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Ui.Hud;

/// <summary>
/// The small dark tag with a downward pointer that names a Command dock speed button's speed (<c>2x</c>), since the speeds are the player's to
/// set and the buttons carry no numbers: over the button whose speed was just chosen (a click, a key or anything else that changed the speed)
/// for <see cref="ShowSeconds"/>, then fading out over <see cref="FadeSeconds"/>; over a play-speed button while it is hovered, which wins.
/// The pause button gets none. It takes no input and is drawn after the dock's cached slice, so the cache never freezes it, and after the Christmas lights on the rim.
/// </summary>
internal sealed class SpeedButtonTag
{
    /// <summary>
    /// Seconds the tag stays fully shown over a newly chosen speed.
    /// </summary>
    const float ShowSeconds = 1.5f;

    /// <summary>
    /// Seconds the tag over a newly chosen speed then takes to fade out.
    /// </summary>
    const float FadeSeconds = 0.4f;

    /// <summary>
    /// The tag's font size, horizontal/vertical padding, pointer height and gap from the button, at scale 1.
    /// </summary>
    const float FontSize = 11f, PadX = 6f, PadY = 2.5f, PointerHeight = 4f, Lift = 2f;

    /// <summary>
    /// The speed seen last frame; NaN before the first, so the speed the game starts at raises no tag.
    /// </summary>
    double _lastSpeed = double.NaN;

    /// <summary>
    /// The button (1-3) whose speed was chosen last, or -1 when none is tagged (paused, or a speed no button holds).
    /// </summary>
    int _chosenButton = -1;

    /// <summary>
    /// Motion clock time (<see cref="KitMotion.Time"/>) at which <see cref="_chosenButton"/> was chosen.
    /// </summary>
    float _chosenAt;

    /// <summary>
    /// The play-speed button (1-3) hovered this frame, or -1.
    /// </summary>
    int _hoveredButton = -1;

    /// <summary>
    /// Starts a frame: notes the speed, and when it differs from last frame's, tags <paramref name="button"/> (the button holding
    /// <paramref name="speed"/>, 0 or less for none) from <paramref name="time"/> on. Forgets last frame's hover.
    /// </summary>
    public void Track(double speed, int button, float time)
    {
        _hoveredButton = -1;

        bool firstFrame = double.IsNaN(_lastSpeed);
        bool changed = speed != _lastSpeed;
        _lastSpeed = speed;
        if (firstFrame || !changed) return;

        _chosenButton = button > 0 ? button : -1;
        _chosenAt = time;
    }

    /// <summary>
    /// Notes that speed button <paramref name="button"/> is hovered this frame; the pause button (0) gets no tag.
    /// </summary>
    public void Hover(int button)
    {
        if (button > 0) _hoveredButton = button;
    }

    /// <summary>
    /// The button to tag at <paramref name="time"/> and the tag's <paramref name="opacity"/>: the hovered one fully shown, else the one just
    /// chosen while it shows or fades (gone at once after showing when <paramref name="instant"/>); -1 for none.
    /// </summary>
    public int Shown(float time, bool instant, out float opacity)
    {
        opacity = 1f;
        if (_hoveredButton > 0) return _hoveredButton;
        if (_chosenButton <= 0) return -1;

        float age = time - _chosenAt;
        opacity = age <= ShowSeconds ? 1f : KitMotion.Advance(1f, age - ShowSeconds, -FadeSeconds, instant);
        if (opacity > 0f) return _chosenButton;

        _chosenButton = -1;
        return -1;
    }

    /// <summary>
    /// The rectangle that wraps <paramref name="buttonR"/> together with the tag drawn above (or below) it, so a hover tooltip anchored to the
    /// button clears the tag instead of covering it.
    /// </summary>
    public static UiRect TooltipAnchor(KitCanvas canvas, UiRect buttonR, float s)
    {
        float h = MathF.Round(canvas.Renderer.LineHeight(FontSize * s) + PadY * 2f * s);
        float extra = (Lift + PointerHeight) * s + h;
        float aboveY = buttonR.Y - extra;
        return aboveY < 0f
            ? new UiRect(buttonR.X, buttonR.Y, buttonR.Width, buttonR.Height + extra)
            : new UiRect(buttonR.X, aboveY, buttonR.Width, buttonR.Height + extra);
    }

    /// <summary>
    /// Draws a tag reading <paramref name="text"/> centred over <paramref name="buttonR"/>, its pointer down at the button, at
    /// <paramref name="opacity"/>; under the button, pointing up, where the screen's top edge leaves no room above.
    /// </summary>
    public static void Draw(KitCanvas canvas, UiRect buttonR, string text, float opacity, float s)
    {
        float fontPx = FontSize * s;
        float padX = PadX * s;
        float padY = PadY * s;
        float pointerH = PointerHeight * s;
        float lift = Lift * s;
        float w = MathF.Round(canvas.Renderer.MeasureText(text, fontPx) + padX * 2f);
        float h = MathF.Round(canvas.Renderer.LineHeight(fontPx) + padY * 2f);
        float centreX = buttonR.X + buttonR.Width * 0.5f;

        float aboveY = buttonR.Y - lift - pointerH - h;
        bool below = aboveY < 0f;
        float tagY = below ? buttonR.Y + buttonR.Height + lift + pointerH : aboveY;
        var tagR = new UiRect(MathF.Round(centreX - w * 0.5f), MathF.Round(tagY), w, h);

        canvas.Renderer.PushOpacity(opacity);
        DrawPlate(canvas, tagR, centreX, below, pointerH, s);
        canvas.DrawCenteredText(text, tagR, fontPx, canvas.Tokens.PaperLight);
        canvas.Renderer.PopOpacity();
    }

    /// <summary>
    /// Draws the tag's dark plate in <paramref name="tagR"/> with its pointer at <paramref name="centreX"/>: below the plate pointing down,
    /// or above it pointing up when <paramref name="below"/>.
    /// </summary>
    static void DrawPlate(KitCanvas canvas, UiRect tagR, float centreX, bool below, float pointerH, float s)
    {
        var fill = UiTokens.Rgba(14, 11, 9, 0.94f);
        float radius = 3f * s;
        canvas.Renderer.Shadow(tagR, radius, 6f * s, 2f * s, canvas.Tokens.Shadow with { W = 0.45f });
        canvas.Renderer.Rect(tagR, fill, radius, canvas.Tokens.Main with { W = 0.24f }, 1f);

        // The pointer's base sits a pixel inside the plate so it covers the rim where they meet.
        float baseY = below ? tagR.Y + 1f : tagR.Y + tagR.Height - 1f;
        float tipY = below ? tagR.Y - pointerH : tagR.Y + tagR.Height + pointerH;
        var left = new Vector2(centreX - pointerH, baseY);
        var right = new Vector2(centreX + pointerH, baseY);
        canvas.Renderer.Triangle(left, right, new Vector2(centreX, tipY), fill);
    }
}
