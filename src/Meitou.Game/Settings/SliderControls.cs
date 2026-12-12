using System.Globalization;
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;

namespace Meitou.Game.Settings;

/// <summary>
/// The Meitou slider look (<see cref="SliderLook"/>) for the windows built from MyGUI controls (the settings window, photo mode), which have no
/// <see cref="KitCanvas"/> to draw with: the same groove, fill, knob and value box from flat rectangles and the baked button surface. A locked
/// slider (a mode's value) is drawn greyed.
/// </summary>
static class SliderControls
{
    /// <summary>
    /// The default theme's inks: these windows draw in the kit's fixed inks, not a theme's.
    /// </summary>
    static readonly UiTokens Inks = new();

    /// <summary>
    /// The knob's width here: smaller than <see cref="SliderLook.KnobWidth"/>, as a settings row's track sits low under its quick switch.
    /// </summary>
    const float KnobWidth = 11f;

    /// <summary>
    /// The knob's height here (see <see cref="KnobWidth"/>).
    /// </summary>
    const float KnobHeight = 18f;

    /// <summary>
    /// A compact knob's width (the settings window's header opacity slider).
    /// </summary>
    const float CompactKnobWidth = 9f;

    /// <summary>
    /// A compact knob's height.
    /// </summary>
    const float CompactKnobHeight = 14f;

    /// <summary>
    /// Adds a slider's groove filling <paramref name="track"/>, filled up to <paramref name="fraction"/>.
    /// </summary>
    public static void Groove(List<UiControl> controls, UiRect track, float fraction, bool locked, float scale, UiRect? clip = null)
    {
        float line = ControlShapes.Line(scale);
        ControlShapes.Fill(controls, track, SliderLook.GrooveFill, clip);
        ControlShapes.Frame(controls, track, Inks.PlateRim, scale, clip);

        float shadowH = MathF.Min(SliderLook.GrooveShadowHeight * scale, MathF.Max(1f, track.Height - line * 2f));
        var shadow = new UiRect(track.X + line, track.Y + line, MathF.Max(0f, track.Width - line * 2f), shadowH);
        ControlShapes.Fill(controls, shadow, SliderLook.GrooveShadow, clip);

        if (fraction <= 0.005f) return;

        float fillW = MathF.Max(0f, (track.Width - 4f) * Math.Clamp(fraction, 0f, 1f));
        var fill = new UiRect(track.X + 2f, track.Y + 2f, fillW, MathF.Max(2f, track.Height - 4f));
        ControlShapes.Fill(controls, fill, locked ? SettingsCanvas.MutedInk with { W = 0.42f } : SliderLook.Fill, clip);
    }

    /// <summary>
    /// Adds a slider's knob at <paramref name="fraction"/> of <paramref name="track"/>, centred on its value and kept inside the track: the raised
    /// button surface in the Meitou UI (<paramref name="meitou"/>), else a bevelled plate; brighter with a light rim when <paramref name="active"/>.
    /// </summary>
    public static void Knob(List<UiControl> controls, UiRect track, float fraction, bool locked, bool active, bool meitou, float scale,
        UiRect? clip = null, bool compact = false)
    {
        float w = MathF.Round((compact ? CompactKnobWidth : KnobWidth) * scale);
        float h = MathF.Round((compact ? CompactKnobHeight : KnobHeight) * scale);
        float x = MathF.Round(SliderLook.KnobX(track.X, track.Width, fraction, w));
        var knob = new UiRect(x, MathF.Round(track.Y + (track.Height - h) * 0.5f), w, h);

        if (meitou && !locked) SurfaceKnob(controls, knob, active, scale, clip);
        else PlateKnob(controls, knob, locked, active, scale, clip);

        var rim = locked ? SettingsCanvas.MutedInk with { W = 0.45f } : active ? Inks.BrassLight : Inks.Main with { W = 0.35f };
        ControlShapes.Frame(controls, knob, rim, scale, clip);

        float line = ControlShapes.Line(scale);
        float inset = SliderLook.GripInset * scale;
        var grip = new UiRect(MathF.Round(knob.X + (knob.Width - line) * 0.5f), knob.Y + inset, line, MathF.Max(0f, knob.Height - inset * 2f));
        ControlShapes.Fill(controls, grip, SliderLook.Grip, clip);
    }

    /// <summary>
    /// Adds a slider's recessed value box, its rim lit when <paramref name="hovered"/> (it takes a typed value); the caller writes the value.
    /// </summary>
    public static void ValueBox(List<UiControl> controls, UiRect at, bool hovered, float scale, UiRect? clip = null)
    {
        ControlShapes.Fill(controls, at, SliderLook.ValueFill, clip);
        ControlShapes.Frame(controls, at, hovered ? SettingsCanvas.Brass with { W = 0.72f } : Inks.PlateRimSoft, scale, clip);
    }

    /// <summary>
    /// The knob as the kit's: the baked raised button surface (<see cref="SettingsMenuArt"/>), its hover bake while active.
    /// </summary>
    static void SurfaceKnob(List<UiControl> controls, UiRect knob, bool active, float scale, UiRect? clip)
    {
        var properties = new Dictionary<string, string>
        {
            ["ImageTexture"] = SettingsMenuArt.SurfacePrefix + (active ? "button-hover" : "button"),
            ["ImageBorder"] = SliderLook.KnobSlice.ToString(CultureInfo.InvariantCulture),
            ["ImageBorderScale"] = scale.ToString(CultureInfo.InvariantCulture),
        };
        controls.Add(new("settings-surface", "ImageBox", knob, "", "", "", true, properties, Vector4.Zero, Clip: clip, Pickable: false));
    }

    /// <summary>
    /// The knob without the Meitou surfaces (the Faithful UI) or locked: a bevelled metal plate, grey when <paramref name="locked"/>.
    /// </summary>
    static void PlateKnob(List<UiControl> controls, UiRect knob, bool locked, bool active, float scale, UiRect? clip)
    {
        var body = locked
            ? new Vector4(0.32f, 0.30f, 0.27f, 0.96f)
            : active
                ? new Vector4(0.64f, 0.56f, 0.44f, 1f)
                : new Vector4(0.50f, 0.44f, 0.35f, 1f);
        ControlShapes.Fill(controls, knob, body, clip);

        // A top bevel highlight and a bottom shadow.
        float line = ControlShapes.Line(scale);
        float innerW = MathF.Max(0f, knob.Width - line * 2f);
        ControlShapes.Fill(controls, new(knob.X + line, knob.Y + line, innerW, line), new(1f, 0.96f, 0.88f, locked ? 0.12f : 0.28f), clip);
        ControlShapes.Fill(controls, new(knob.X + line, knob.Y + knob.Height - line * 2f, innerW, line), new(0f, 0f, 0f, 0.38f), clip);
    }
}
