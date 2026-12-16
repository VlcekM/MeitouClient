using System.Numerics;
using Meitou.Data.Ui;

namespace Meitou.Game.Ui.Kit;

/// <summary>
/// A character stage picture in the Meitou UI (the faction tab's dye preview, the custom start's preview): a recessed studio backdrop that turns the
/// character while dragged sideways (<see cref="Yaw"/>), and the stage texture the host renders into it.
/// </summary>
internal sealed class StageView(ulong id)
{
    /// <summary>
    /// The camera's turn round the character (radians), set by dragging.
    /// </summary>
    public float Yaw = 0.28f;

    /// <summary>
    /// The pointer's x on the previous frame of a drag.
    /// </summary>
    float _dragLastX;

    /// <summary>
    /// Whether the view was being dragged on the previous frame.
    /// </summary>
    bool _dragging;

    /// <summary>
    /// Draws the backdrop in <paramref name="r"/> and turns <see cref="Yaw"/> while it is dragged.
    /// </summary>
    public void DrawBackdrop(KitCanvas canvas, UiRect r, float s)
    {
        // Recessed studio backdrop with subtle radial spotlight.
        canvas.Renderer.Rect(r, UiTokens.Rgba(13, 11, 10, 0.94f), 3f * s, canvas.Tokens.MetalEdge, 1f);
        canvas.Renderer.RadialGradient(r, UiTokens.Rgba(58, 49, 41, 0.42f), UiTokens.Rgba(10, 8, 7, 0f), 3f * s, new Vector2(0f, -r.Height * 0.08f));

        Drag(canvas, r);
    }

    /// <summary>
    /// Draws the stage texture <paramref name="textureName"/> over the backdrop, or Loading... while the host has none.
    /// </summary>
    public static void DrawPicture(KitCanvas canvas, PlayerInterface player, UiRect r, float s, string textureName)
    {
        if (player.UiTextures?.TryGetTextureSampled(textureName) is { } texture)
            canvas.Renderer.Texture(texture.Sampled, r, new Vector4(0f, 0f, 1f, 1f), Vector4.One, 3f * s, flipV: true);
        else
            canvas.DrawCenteredText(Loc.Tr("Loading..."), r, 11.5f * s, canvas.Tokens.GreyedBright);
    }

    /// <summary>
    /// The picture's pixel size for the stage request: <paramref name="r"/>'s, clamped to 64..1024 each way.
    /// </summary>
    public static (int Width, int Height) PixelSize(UiRect r) =>
        (Math.Clamp((int)MathF.Round(r.Width), 64, 1024), Math.Clamp((int)MathF.Round(r.Height), 64, 1024));

    /// <summary>
    /// Turns <see cref="Yaw"/> by the pointer's sideways movement while the view is pressed.
    /// </summary>
    void Drag(KitCanvas canvas, UiRect r)
    {
        var (_, pressed, _, _, _) = canvas.Input.Interact(id, r, Loc.Tr("Drag to rotate preview"), focusable: false, silent: true);
        if (!pressed)
        {
            _dragging = false;
            return;
        }

        if (_dragging) Yaw -= (canvas.Input.Pointer.X - _dragLastX) * 0.012f;
        _dragLastX = canvas.Input.Pointer.X;
        _dragging = true;
    }
}
