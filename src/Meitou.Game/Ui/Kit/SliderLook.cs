using System.Numerics;

namespace Meitou.Game.Ui.Kit;

/// <summary>
/// The Meitou UI's one slider look (the character editor's): a carved dark-iron groove with a bronze fill, a raised button knob with a grip line,
/// <c>&lt;</c>/<c>&gt;</c> steppers and a recessed value box. Sizes are in UI units (times the scale); the kit draws it (<see cref="KitCanvas"/>)
/// and so do the windows built from MyGUI controls (<see cref="SliderControls"/>).
/// </summary>
static class SliderLook
{
    /// <summary>
    /// The groove's height.
    /// </summary>
    public const float GrooveHeight = 10f;

    /// <summary>
    /// The groove's corner radius.
    /// </summary>
    public const float GrooveRadius = 2f;

    /// <summary>
    /// The height of the shadow under the groove's top edge.
    /// </summary>
    public const float GrooveShadowHeight = 2f;

    /// <summary>
    /// The knob's width.
    /// </summary>
    public const float KnobWidth = 13f;

    /// <summary>
    /// The knob's height.
    /// </summary>
    public const float KnobHeight = 22f;

    /// <summary>
    /// The knob's nine-slice border (and corner radius).
    /// </summary>
    public const float KnobSlice = 3f;

    /// <summary>
    /// How far the grip line stops short of the knob's top and bottom.
    /// </summary>
    public const float GripInset = 4f;

    /// <summary>
    /// The size of the square <c>&lt;</c>/<c>&gt;</c> steppers.
    /// </summary>
    public const float StepperSize = 22f;

    /// <summary>
    /// The gap between a stepper and the groove, and between the right stepper and the value box.
    /// </summary>
    public const float Gap = 5f;

    /// <summary>
    /// The value box's default width.
    /// </summary>
    public const float ValueWidth = 42f;

    /// <summary>
    /// The groove's dark-iron fill.
    /// </summary>
    public static readonly Vector4 GrooveFill = UiTokens.Rgba(12, 10, 9, 0.94f);

    /// <summary>
    /// The shadow under the groove's top edge.
    /// </summary>
    public static readonly Vector4 GrooveShadow = UiTokens.Rgba(0, 0, 0, 0.55f);

    /// <summary>
    /// The warm bronze fill from the groove's left end up to the knob.
    /// </summary>
    public static readonly Vector4 Fill = UiTokens.Rgba(112, 92, 66, 0.65f);

    /// <summary>
    /// The recessed grip line down the knob's middle.
    /// </summary>
    public static readonly Vector4 Grip = UiTokens.Rgba(14, 11, 9, 0.65f);

    /// <summary>
    /// The value box's recessed fill.
    /// </summary>
    public static readonly Vector4 ValueFill = UiTokens.Rgba(14, 12, 10, 0.90f);

    /// <summary>
    /// The opacity of the notch marking the default value.
    /// </summary>
    public const float NotchAlpha = 0.75f;

    /// <summary>
    /// The knob skin's brightness at rest.
    /// </summary>
    public const float KnobRest = 0.88f;

    /// <summary>
    /// The knob skin's brightness while hovered or dragged.
    /// </summary>
    public const float KnobActive = 1.06f;

    /// <summary>
    /// The value's position along the track (0 to 1).
    /// </summary>
    public static float Fraction(float value, float min, float max) => max > min ? Math.Clamp((value - min) / (max - min), 0f, 1f) : 0f;

    /// <summary>
    /// The left edge of a knob <paramref name="knobWidth"/> wide centred at <paramref name="fraction"/> of the track, kept inside the track.
    /// </summary>
    public static float KnobX(float trackX, float trackWidth, float fraction, float knobWidth) =>
        Math.Clamp(trackX + fraction * trackWidth - knobWidth * 0.5f, trackX, MathF.Max(trackX, trackX + trackWidth - knobWidth));
}
