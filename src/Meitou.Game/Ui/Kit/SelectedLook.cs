using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Hud;

namespace Meitou.Game.Ui.Kit;

/// <summary>
/// The one selected look of the Meitou UI mode's choices (an Off | On or Faithful | Meitou side, a list's option, a toggled button): a bronze fill
/// inside a gold rim (<see cref="UiTokens.SelectedFill"/>, <see cref="UiTokens.SelectedRim"/>), its text in <see cref="UiTokens.SelectedInk"/>.
/// <see cref="KitCanvas.SelectedPlate"/> draws it on the kit's canvas, <see cref="AddPanels"/> as flat panels in a control list (the settings
/// window, photo mode). The Faithful UI mode keeps the game's pushed button skin instead.
/// </summary>
internal static class SelectedLook
{
    /// <summary>
    /// The rim's thickness in logical units.
    /// </summary>
    const float RimUnits = 1.5f;

    /// <summary>
    /// The default theme, for a window drawn before the HUD (which resolves the player's theme) exists.
    /// </summary>
    static readonly UiTokens DefaultTokens = new();

    /// <summary>
    /// The player's theme as <paramref name="hud"/> resolves it, the default theme before there is one.
    /// </summary>
    internal static UiTokens ThemeOf(HudComposer? hud) => hud?.ThemeTokens ?? DefaultTokens;

    /// <summary>
    /// The rim's thickness in pixels at <paramref name="scale"/>, at least one.
    /// </summary>
    internal static float Rim(float scale) => MathF.Max(1, MathF.Round(RimUnits * scale));

    /// <summary>
    /// Adds the look over <paramref name="at"/> to <paramref name="controls"/>: the fill, then the rim along its four sides.
    /// </summary>
    internal static void AddPanels(List<UiControl> controls, UiRect at, UiTokens tokens, float scale, UiRect? clip = null)
    {
        float rim = Rim(scale);
        AddPanel(controls, at, tokens.SelectedFill, clip);
        AddPanel(controls, at with { Height = rim }, tokens.SelectedRim, clip);
        AddPanel(controls, at with { Y = at.Y + at.Height - rim, Height = rim }, tokens.SelectedRim, clip);
        AddPanel(controls, at with { Width = rim }, tokens.SelectedRim, clip);
        AddPanel(controls, at with { X = at.X + at.Width - rim, Width = rim }, tokens.SelectedRim, clip);
    }

    /// <summary>
    /// Adds a flat, unpickable panel of <paramref name="colour"/> over <paramref name="at"/>.
    /// </summary>
    static void AddPanel(List<UiControl> controls, UiRect at, Vector4 colour, UiRect? clip) =>
        controls.Add(new("selected-plate", "Panel", at, "", "", "", true, new Dictionary<string, string>(), colour, Clip: clip, Pickable: false));
}
