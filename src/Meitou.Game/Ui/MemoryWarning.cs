using System.Numerics;
using Meitou.Data.Ui;

namespace Meitou.Game.Ui;

/// <summary>
/// The low video memory warning (Meitou): a line at the screen's top left edge while the memory guard is acting (pressure, or the ranges it cut not
/// back yet) and for <see cref="HoldMs"/> after, telling the player to lower the settings. Shown in play, over the HUD and screens, both UI modes.
/// </summary>
sealed class MemoryWarning(PlayerInterface player)
{
    /// <summary>
    /// How long the warning stays after the guard last acted, in milliseconds (so a guard that comes and goes does not make it flicker).
    /// </summary>
    const long HoldMs = 10_000;

    /// <summary>
    /// The warning's font.
    /// </summary>
    const string Font = "Kenshi_StandardFont_Medium";

    /// <summary>
    /// Whether the memory guard is acting now (<c>VramGuard.Active</c>); null: no guard, never shown.
    /// </summary>
    public Func<bool>? GuardActive { get; set; }

    /// <summary>
    /// Whether the warning may show (<see cref="Host.UserConfig.MemoryWarning"/>); off, it never does.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// <see cref="Environment.TickCount64"/> when the guard was last seen acting (0: never).
    /// </summary>
    long _lastActive;

    /// <summary>
    /// Adds the warning to <paramref name="controls"/> when it shows: a dark box with the text, not pickable.
    /// </summary>
    internal void AddMemoryWarning(List<UiControl> controls)
    {
        if (!Shows()) return;

        float scale = player.UiScale;
        float width = Math.Min(player.Width * 0.45f, 520 * scale);
        float textWidth = width - 20 * scale;
        float height = TextHeight(textWidth) + 12 * scale;
        var box = new UiRect(8 * scale, 8 * scale, width, height);
        controls.Add(new("MemoryWarning", "Widget", box, "", "", "Kenshi_GenericTextBoxSkin", true, new Dictionary<string, string>(),
            Vector4.Zero, Pickable: false));

        var style = new Dictionary<string, string>
        {
            ["FontName"] = Font,
            ["TextAlign"] = "Left VCenter",
            ["TextColour"] = PlayerInterface.BadBrightColour,
            ["WordWrap"] = "true",
        };
        var text = new UiRect(box.X + 10 * scale, box.Y + 6 * scale, textWidth, height - 12 * scale);
        controls.Add(new("MemoryWarningText", "TextBox", text, Text, "", "", true, style, Vector4.Zero, Pickable: false));
    }

    /// <summary>
    /// The height of the text wrapped at <paramref name="width"/> (two lines of 18 pixels a scale unit before the painter can measure).
    /// </summary>
    float TextHeight(float width)
    {
        if (player.UiPainter is not { } painter) return 36 * player.UiScale;

        return painter.MeasureText(Font, Text, player.Height, width, player.StandardPixels).Height;
    }

    /// <summary>
    /// The warning's text.
    /// </summary>
    internal static string Text => Loc.Tr("Video memory is running low. Lower Texture quality or the draw distances in Settings.");

    /// <summary>
    /// Whether the warning shows this frame: in play (not on the title or in the character editor) while the guard acts and for
    /// <see cref="HoldMs"/> after.
    /// </summary>
    bool Shows()
    {
        long now = Environment.TickCount64;
        if (GuardActive?.Invoke() == true) _lastActive = now;
        if (!Enabled || _lastActive == 0 || now - _lastActive > HoldMs) return false;

        return !player.TitleOpen && !player.CharacterEditor.EditorOpen;
    }
}
