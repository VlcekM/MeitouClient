using System.Numerics;
using Meitou.Data.Ui;

namespace Meitou.Game.Title;

/// <summary>
/// Swatches for a Faithful text prompt. The choice lives with the prompt until its confirmation action reads it.
/// </summary>
internal sealed class MessagePalette(Vector4[] colours, int initial)
{
    /// <summary>
    /// Stable widget names double as actions so the message box handles a swatch independently of its buttons.
    /// </summary>
    readonly string[] _actions = Enumerable.Range(0, colours.Length)
        .Select(i => "message-colour-" + i)
        .ToArray();

    /// <summary>
    /// The current palette index.
    /// </summary>
    internal int Selected { get; private set; } = initial;

    /// <summary>
    /// Consumes a swatch click without dismissing the prompt.
    /// </summary>
    internal bool Select(string action)
    {
        int index = Array.IndexOf(_actions, action);
        if (index < 0) return false;

        Selected = index;
        return true;
    }

    /// <summary>
    /// Fits the swatches into the right side of the row and returns the space left for the translated label.
    /// </summary>
    internal UiRect AddSwatches(List<UiControl> controls, UiRect row, float scale)
    {
        float step = Math.Min(32 * scale, row.Width * 0.65f / colours.Length);
        float size = Math.Min(step * 0.75f, row.Height * 0.8f);
        float left = row.X + row.Width - step * colours.Length;
        float top = row.Y + (row.Height - size) / 2;
        var properties = new Dictionary<string, string>();

        for (int i = 0; i < colours.Length; i++)
        {
            string action = _actions[i];
            var box = new UiRect(left + step * i + (step - size) / 2, top, size, size);
            float rim = size * (i == Selected ? 0.12f : 0.05f);
            var fill = new UiRect(box.X + rim, box.Y + rim, size - 2 * rim, size - 2 * rim);
            var border = i == Selected ? Vector4.One : new Vector4(0, 0, 0, 1);

            controls.Add(new(action, "Button", box, "", action, "", true, properties, border, HoverColour: Vector4.One));
            controls.Add(new(action + "-fill", "Widget", fill, "", "", "", true, properties, colours[i], Pickable: false));
        }

        return row with { Width = left - row.X };
    }
}
