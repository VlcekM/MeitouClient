using System.Numerics;
using Meitou.Data.Ui;

namespace Meitou.Game.Settings;

/// <summary>
/// Flat shapes for the windows built from MyGUI controls (the settings window, photo mode): filled rectangles and one-pixel rims.
/// </summary>
static class ControlShapes
{
    /// <summary>
    /// Adds a filled rectangle.
    /// </summary>
    public static void Fill(List<UiControl> controls, UiRect at, Vector4 colour, UiRect? clip = null) =>
        controls.Add(new("settings-fill", "Panel", at, "", "", "", true, new Dictionary<string, string>(), colour, Clip: clip, Pickable: false));

    /// <summary>
    /// Adds a rim one pixel wide at <paramref name="scale"/> around <paramref name="at"/>; without its <paramref name="top"/> or
    /// <paramref name="bottom"/> edge where the box goes on in the row above or below.
    /// </summary>
    public static void Frame(List<UiControl> controls, UiRect at, Vector4 colour, float scale, UiRect? clip = null, bool top = true, bool bottom = true)
    {
        float line = Line(scale);
        if (top) Fill(controls, at with { Height = line }, colour, clip);
        if (bottom) Fill(controls, at with { Y = at.Y + at.Height - line, Height = line }, colour, clip);
        Fill(controls, at with { Width = line }, colour, clip);
        Fill(controls, at with { X = at.X + at.Width - line, Width = line }, colour, clip);
    }

    /// <summary>
    /// One pixel at <paramref name="scale"/>, whole and at least one.
    /// </summary>
    public static float Line(float scale) => MathF.Max(1, MathF.Round(scale));
}
