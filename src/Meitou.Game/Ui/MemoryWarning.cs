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
    /// Adds the warning to <paramref name="controls"/> when it shows: a dark box with the text, not pickable. Shifts clear of the visible chat panel
    /// when their rectangles overlap so chat controls stay unobstructed.
    /// </summary>
    internal void AddMemoryWarning(List<UiControl> controls)
    {
        if (!Shows()) return;

        float scale = player.UiScale;
        float margin = 8 * scale;
        float width = Math.Min(player.Width * 0.45f, 520 * scale);
        float textWidth = width - 20 * scale;
        float height = TextHeight(textWidth) + 12 * scale;
        var box = PlaceBox(new(margin, margin, width, height), VisibleChatBounds(), margin, player.Width, player.Height, scale);
        if (box.Width != width)
        {
            textWidth = box.Width - 20 * scale;
            box = box with { Height = TextHeight(textWidth) + 12 * scale };
        }

        controls.Add(new("MemoryWarning", "Widget", box, "", "", "Kenshi_GenericTextBoxSkin", true, new Dictionary<string, string>(),
            Vector4.Zero, Pickable: false));

        var style = new Dictionary<string, string>
        {
            ["FontName"] = Font,
            ["TextAlign"] = "Left VCenter",
            ["TextColour"] = PlayerInterface.BadBrightColour,
            ["WordWrap"] = "true",
        };
        var text = new UiRect(box.X + 10 * scale, box.Y + 6 * scale, textWidth, box.Height - 12 * scale);
        controls.Add(new("MemoryWarningText", "TextBox", text, Text, "", "", true, style, Vector4.Zero, Pickable: false));
    }

    /// <summary>
    /// Moves <paramref name="box"/> clear of <paramref name="chat"/> when they overlap: to its right first (keeping the warning at the top edge
    /// without bouncing as chat lines grow), else below it if horizontal room is too narrow.
    /// </summary>
    internal static UiRect PlaceBox(UiRect box, UiRect chat, float margin, float screenWidth, float screenHeight, float uiScale)
    {
        if (chat.Width <= 0f || chat.Height <= 0f || !Overlaps(box, chat)) return box;

        float rightX = chat.X + chat.Width + margin;
        float roomRight = screenWidth - margin - rightX;
        float minWidth = Math.Min(box.Width, 260 * uiScale);
        if (roomRight >= minWidth)
            return new(rightX, box.Y, Math.Min(box.Width, roomRight), box.Height);

        float belowY = chat.Y + chat.Height + margin;
        if (belowY + box.Height <= screenHeight - margin)
            return new(box.X, belowY, box.Width, box.Height);

        return box;
    }

    /// <summary>
    /// The visible chat panel's screen-space bounds from the last frame, or empty when chat is hidden.
    /// </summary>
    UiRect VisibleChatBounds()
    {
        if (!player.Chat.Shown) return default;

        return player.NativeMeitouHud && player.HudComposer is { } hud
            ? hud.ChatDropBounds
            : player.ChatPanel.LastBounds;
    }

    /// <summary>
    /// Whether two screen-space rectangles intersect with non-zero area.
    /// </summary>
    static bool Overlaps(UiRect a, UiRect b) =>
        a.X < b.X + b.Width && a.X + a.Width > b.X && a.Y < b.Y + b.Height && a.Y + a.Height > b.Y;

    /// <summary>
    /// The height of the text wrapped at <paramref name="width"/> (two lines of 18 pixels a scale unit before the painter can measure).
    /// </summary>
    float TextHeight(float width)
    {
        if (!player.CanMeasureUiText) return 36 * player.UiScale;

        return player.MeasureUiText(Font, Text, width, player.StandardPixels)!.Value.Height;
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
