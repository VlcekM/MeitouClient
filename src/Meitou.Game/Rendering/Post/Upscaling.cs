using System.Globalization;
using System.Numerics;

namespace Meitou.Game.Rendering.Post;

/// <summary>
/// How the scene gets from its render size to the display: drawn at full size, edges smoothed by FXAA (off), or temporally reconstructed from
/// jittered frames at a render scale (the built-in TAA, AMD FSR, NVIDIA DLSS). docs/engine.md "Upscaling".
/// </summary>
public enum UpscalerKind
{
    /// <summary>
    /// No temporal upscaler: the full render scale, edges smoothed by FXAA.
    /// </summary>
    Off,
    /// <summary>
    /// The built-in TAA.
    /// </summary>
    Taa,
    /// <summary>
    /// AMD FSR.
    /// </summary>
    Fsr,
    /// <summary>
    /// NVIDIA DLSS.
    /// </summary>
    Dlss,
    /// <summary>
    /// Apple MetalFX (the Metal backend).
    /// </summary>
    MetalFx
}

/// <summary>
/// Which FSR <see cref="UpscalerKind.Fsr"/> runs: FSR 4 where the GPU runs one of its networks (an AMD GPU with the FP8 or INT8 features
/// enabled), else FSR 3.1; or either one (docs/render-post.md "FSR 4").
/// </summary>
public enum FsrVersion
{
    /// <summary>
    /// FSR 4 on an AMD GPU whose device has the features of FSR 4's FP8 network or of its INT8 networks enabled, else FSR 3.1.
    /// </summary>
    Auto,
    /// <summary>
    /// FSR 4, falling back to FSR 3.1 where it cannot be had.
    /// </summary>
    Fsr4,
    /// <summary>
    /// FSR 3.1.
    /// </summary>
    Fsr31
}

/// <summary>
/// Which of FSR 4.1.2's networks the library runs when <see cref="FsrVersion.Fsr4"/> runs: the library's own choice, or one forced through the
/// fsr4up-vk library's <c>FSR4UP_INT8</c> environment variable (AMD's DLL picks its network itself; docs/render-post.md "FSR 4").
/// </summary>
public enum Fsr4Variant
{
    /// <summary>
    /// The library's choice: FP8 where the device runs it, else the INT8 network its device check picks.
    /// </summary>
    Auto,
    /// <summary>
    /// The FP8 network only (RDNA 4, RX 9000): <c>FSR4UP_INT8=0</c>, so a device without FP8 gets no FSR 4.
    /// </summary>
    Fp8,
    /// <summary>
    /// The INT8 <c>FSR4-i8</c> network (RDNA 3, RX 7000, Strix Halo): <c>FSR4UP_INT8=i8</c>.
    /// </summary>
    Int8,
    /// <summary>
    /// The INT8 <c>FSR4-i8-2</c> network (RDNA 2, RX 6000): <c>FSR4UP_INT8=navi2</c>.
    /// </summary>
    Int8Navi2,
    /// <summary>
    /// The INT8 <c>FSR4L-i8</c> network, FSR 4 Lite (Steam Deck's Van Gogh, Strix Point): <c>FSR4UP_INT8=lite</c>.
    /// </summary>
    Lite
}

/// <summary>
/// The Frame generation setting: off, AMD's FSR 3 or FSR 4, or NVIDIA's DLSS through Streamline
/// (docs/render-post.md).
/// </summary>
public enum FrameGenerationMethod
{
    /// <summary>
    /// No frame generation.
    /// </summary>
    Off,
    /// <summary>
    /// AMD's FSR 3 frame-interpolation swapchain.
    /// </summary>
    Fsr,
    /// <summary>
    /// NVIDIA's DLSS frame generation through Streamline.
    /// </summary>
    Dlss,
    /// <summary>
    /// AMD's FSR 4 machine-learning frame generation.
    /// </summary>
    Fsr4
}

/// <summary>
/// The upscaler options of <see cref="PostOptions"/>: which one, the render scale (per axis) and the sharpening.
/// </summary>
public sealed class UpscaleOptions
{
    /// <summary>
    /// DLSS by default: the Meitou anti-aliasing (Off is the game's FXAA). On a GPU that cannot run DLSS the game makes it FSR or TAA at start
    /// (VendorUpscalers.TakeDlssOff).
    /// </summary>
    public UpscalerKind Kind = UpscalerKind.Dlss;
    /// <summary>
    /// The temporal method the Meitou anti-aliasing switch turns on (the last one chosen; DLSS until then).
    /// </summary>
    public UpscalerKind Preferred = UpscalerKind.Dlss;
    /// <summary>
    /// Render size over display size per axis; null selects <see cref="DefaultScale"/> for temporal Meitou rendering, native when off.
    /// </summary>
    public float? Scale;
    /// <summary>
    /// The Meitou default with an upscaler: Quality (the High preset's).
    /// </summary>
    public const float DefaultScale = 1 / 1.5f;
    /// <summary>
    /// The ultra-quality mode's render scale.
    /// </summary>
    public const float UltraQualityScale = 0.83f;
    /// <summary>
    /// 0..1: FSR's own sharpening (RCAS); after TAA and DLSS the composite's (PostProcessShaders.Composite).
    /// </summary>
    public float Sharpness = 0.3f;
    /// <summary>
    /// Set on the command line: the saved settings don't override it.
    /// </summary>
    public bool Explicit;
    /// <summary>
    /// DLSS's render preset for every mode, Streamline's and NGX's number (0 their default, 10 = J .. 13 = M; <see cref="DlssPresets"/>).
    /// </summary>
    public uint DlssPreset;
    /// <summary>
    /// Which FSR runs when the upscaler is FSR (<see cref="Post.FsrVersion"/>); Auto by default (FSR 4 on supported AMD cards, else FSR 3.1).
    /// </summary>
    public FsrVersion FsrVersion = FsrVersion.Auto;
    /// <summary>
    /// Which of FSR 4.1.2's networks runs when FSR 4 runs (<see cref="Post.Fsr4Variant"/>); the library's choice until the player forces one.
    /// </summary>
    public Fsr4Variant Fsr4Variant = Fsr4Variant.Auto;
    /// <summary>
    /// FXAA or SMAA is the anti-aliasing setting's choice: no upscaler, and the render scale (shown only with an upscaler or none) is not applied.
    /// </summary>
    public bool Spatial;

    /// <summary>
    /// The DLSS presets the settings offer: the defaults (K at Quality, Balanced and DLAA, M at Performance, L at Ultra Performance) and the
    /// transformer ones.
    /// </summary>
    public static readonly (string Name, uint Number)[] DlssPresets = [("Default", 0), ("J", 10), ("K", 11), ("L", 12), ("M", 13)];

    /// <summary>
    /// The FSR versions the settings offer, in the row's order (the saved value is the index).
    /// </summary>
    public static readonly (string Name, FsrVersion Version)[] FsrVersions = [("Auto", FsrVersion.Auto), ("FSR 4", FsrVersion.Fsr4),
        ("FSR 3.1", FsrVersion.Fsr31)];

    /// <summary>
    /// The FSR 4 networks the settings offer, in the row's order (the saved value is the index): the library's choice or one forced through
    /// <c>FSR4UP_INT8</c>, named by the GPU family each network's device check accepts.
    /// </summary>
    public static readonly (string Name, Fsr4Variant Variant)[] Fsr4Variants = [("Auto", Fsr4Variant.Auto), ("FP8 (RX 9000)", Fsr4Variant.Fp8),
        ("INT8 (RX 7000)", Fsr4Variant.Int8), ("INT8 (RX 6000)", Fsr4Variant.Int8Navi2), ("Lite", Fsr4Variant.Lite)];

    /// <summary>
    /// The quality modes' scales, FSR's and DLSS's shared ratios (1.5, 1.7, 2, 3 per axis).
    /// </summary>
    public static readonly (string Name, float Scale)[] Modes =
        [("native", 1f), ("ultra-quality", UltraQualityScale), ("quality", 1 / 1.5f), ("balanced", 1 / 1.7f), ("performance", 0.5f), ("ultra", 1 / 3f)];

    /// <summary>
    /// Whether an upscaler is on (not <see cref="UpscalerKind.Off"/>).
    /// </summary>
    public bool Temporal => Kind != UpscalerKind.Off;
    /// <summary>
    /// The render scale; with Off too (FXAA then runs on the plainly scaled-up picture: no jitter, no history), except native when the setting
    /// chose FXAA or SMAA (<see cref="Spatial"/>).
    /// </summary>
    public float EffectiveScale => !Temporal && Spatial ? 1 : Scale ?? (Temporal ? DefaultScale : 1);

    /// <summary>
    /// A render scale from <c>--render-scale</c>: a mode's name or a number from 0.25 to 1.
    /// </summary>
    public static float ParseScale(string s)
    {
        foreach (var (name, scale) in Modes)
        {
            if (string.Equals(name, s, StringComparison.OrdinalIgnoreCase)) return scale;
        }

        float v = float.Parse(s, CultureInfo.InvariantCulture);
        if (v is < 0.25f or > 1)
            throw new ArgumentException("--render-scale must be 0.25..1 or native, ultra-quality, quality, balanced, performance, ultra");

        return v;
    }

    /// <summary>
    /// The render size for a display size: each axis scaled and rounded, at least 1.
    /// </summary>
    public (int Width, int Height) RenderSize(int width, int height)
    {
        float s = EffectiveScale;
        return (Math.Max((int)MathF.Round(width * s), 1), Math.Max((int)MathF.Round(height * s), 1));
    }

    /// <summary>
    /// Copies the kind, the preferred kind, the scale, the sharpness, the DLSS preset, the FSR version, the FSR 4 variant and
    /// <see cref="Spatial"/> from <paramref name="other"/>.
    /// </summary>
    public void CopyFrom(UpscaleOptions other)
    {
        (Kind, Preferred, Scale, Sharpness, DlssPreset) = (other.Kind, other.Preferred, other.Scale, other.Sharpness, other.DlssPreset);
        (FsrVersion, Fsr4Variant, Spatial) = (other.FsrVersion, other.Fsr4Variant, other.Spatial);
    }

    /// <summary>
    /// The upscaler and its scale for the log: <c>off</c> at native size, else the kind and the scale.
    /// </summary>
    public string Describe()
    {
        if (Kind == UpscalerKind.Off && EffectiveScale >= 1) return "off";

        return string.Create(CultureInfo.InvariantCulture, $"{Kind.ToString().ToLowerInvariant()} at {EffectiveScale:0.###}");
    }
}

/// <summary>
/// Sub-pixel camera jitter for temporal upscaling: Halton(2, 3) offsets in render pixels (−0.5..0.5), the sequence length growing with the square of
/// the upscale ratio so every display pixel gets samples (FSR's rule: 8 × ratio²). The offset moves the projected picture by that many render pixels
/// (<see cref="Apply"/>).
/// </summary>
public static class Jitter
{
    /// <summary>
    /// The Halton sequence's <paramref name="index"/>th value in base <paramref name="radix"/>, in [0, 1).
    /// </summary>
    public static float Halton(int index, int radix)
    {
        float result = 0, f = 1;
        for (int i = index; i > 0; i /= radix)
        {
            f /= radix;
            result += f * (i % radix);
        }
        return result;
    }

    /// <summary>
    /// The jitter sequence's length: 8 × the upscale ratio squared, at least 8.
    /// </summary>
    public static int PhaseCount(int renderWidth, int displayWidth)
    {
        float ratio = displayWidth / (float)Math.Max(renderWidth, 1);
        return Math.Max((int)MathF.Ceiling(8 * ratio * ratio), 8);
    }

    /// <summary>
    /// The offset of frame <paramref name="frame"/> in render pixels (Halton indices start at 1: index 0 would be the centre).
    /// </summary>
    public static Vector2 Offset(long frame, int phases)
    {
        int i = (int)(frame % phases) + 1;
        return new Vector2(Halton(i, 2) - 0.5f, Halton(i, 3) - 0.5f);
    }

    /// <summary>
    /// The projection moved by <paramref name="pixels"/> render pixels: a clip-space translation scaled by w (row vectors).
    /// </summary>
    public static Matrix4x4 Apply(Matrix4x4 projection, Vector2 pixels, int renderWidth, int renderHeight)
    {
        if (pixels == Vector2.Zero) return projection;

        var translation = Matrix4x4.CreateTranslation(2 * pixels.X / renderWidth, 2 * pixels.Y / renderHeight, 0);
        return projection * translation;
    }
}

/// <summary>
/// One frame's inputs to an external upscaler (FSR, DLSS), as native textures (each kept in GENERAL). Conventions: textures are bottom-up (GL row 0
/// is the first row of the image), so "up" in them is +row; <see cref="Motion"/> holds, per render pixel, the screen-space motion in UV units from
/// the previous frame to this one without the jitter (previous UV = UV − motion; RG of an RGBA16F);
/// <see cref="Depth"/> is an R32F 0..1 depth of one D3D-style projection with <see cref="Near"/> and <see cref="Far"/> (1 = far, not inverted);
/// <see cref="JitterPixels"/> is the offset the projection was moved by, in render pixels along +column and +row; <see cref="Exposure"/>, when given,
/// is a 1 x 1 R32F holding what the composite multiplies the colour by before its tone map (null: the upscaler measures its own).
/// </summary>
public sealed record UpscaleInputs
{
    /// <summary>
    /// The scene colour, the depth, the motion and the output.
    /// </summary>
    public required Gpu.GpuTexture Colour, Depth, Motion, Output;
    /// <summary>
    /// The reactive mask and the exposure (null: none).
    /// </summary>
    public Gpu.GpuTexture? Reactive, Exposure;
    /// <summary>
    /// DLSS's render preset (<see cref="UpscaleOptions.DlssPreset"/>).
    /// </summary>
    public uint Preset;
    /// <summary>
    /// Which FSR runs (<see cref="UpscaleOptions.FsrVersion"/>).
    /// </summary>
    public FsrVersion FsrVersion;
    /// <summary>
    /// Which of FSR 4.1.2's networks runs when FSR 4 runs (<see cref="UpscaleOptions.Fsr4Variant"/>).
    /// </summary>
    public Fsr4Variant Fsr4Variant;
    /// <summary>
    /// The render and display sizes.
    /// </summary>
    public required int RenderWidth, RenderHeight, DisplayWidth, DisplayHeight;
    /// <summary>
    /// The jitter, in render pixels.
    /// </summary>
    public required Vector2 JitterPixels;
    /// <summary>
    /// The depth's planes, the vertical field of view, the frame time in seconds and the sharpening.
    /// </summary>
    public required float Near, Far, FieldOfView, DeltaSeconds, Sharpness;
    /// <summary>
    /// The history is to be dropped (a cut).
    /// </summary>
    public required bool Reset;
    /// <summary>
    /// The camera, for upscalers that want matrices (DLSS): the unjittered projection of <see cref="Depth"/> (eye-relative view to clip), this
    /// frame's clip space to the previous frame's for that projection (<see cref="Reprojection.ClipToPrevious"/>), the eye and its axes.
    /// </summary>
    public Matrix4x4 ViewToClip, ClipToPreviousClip;
    /// <summary>
    /// The eye and its axes.
    /// </summary>
    public Vector3 Eye, Right, Up, Forward;
    /// <summary>
    /// The aspect ratio.
    /// </summary>
    public float Aspect;
}

/// <summary>
/// An upscaler outside the post-processing chain's own TAA, backed by a vendor library (Meitou.Game.Rendering.Upscalers).
/// </summary>
public interface IUpscaler : IDisposable
{
    /// <summary>
    /// The upscaler this is.
    /// </summary>
    UpscalerKind Kind { get; }
    /// <summary>
    /// Its name for the log.
    /// </summary>
    string Name { get; }
    /// <summary>
    /// Upscales <see cref="UpscaleInputs.Colour"/> into <see cref="UpscaleInputs.Output"/> (RGBA16F, display size), recorded in the frame; false on
    /// failure (the chain falls back to TAA).
    /// </summary>
    bool Dispatch(UpscaleInputs inputs);
}

/// <summary>
/// Camera reprojection for motion vectors.
/// </summary>
public static class Reprojection
{
    /// <summary>
    /// The matrix (row vectors) from this frame's clip space to the previous frame's, for points of a static world: both views taken relative to this
    /// frame's eye (the previous view shifted by the eye's step), so no large world translations meet in float.
    /// <paramref name="rotation"/> / <paramref name="previousRotation"/> are the view matrices without translation; the projections
    /// are what each frame drew with (this frame's jittered, the previous one's not, so the motion carries no jitter).
    /// </summary>
    public static Matrix4x4 ClipToPrevious(Matrix4x4 rotation, Vector3 eye, Matrix4x4 projection, Matrix4x4 previousRotation, Vector3 previousEye,
        Matrix4x4 previousProjection) => ClipToPrevious(rotation, eye - previousEye, projection, previousRotation, previousProjection);

    /// <summary>
    /// As above from the eye's step since the previous frame. The scene is drawn from an eye kept in double precision
    /// (<c>WorldCamera.EyeResidual</c>), so the step must be that eye's: the float eye moves in steps of its grid (0.004 units at 50000) while the
    /// picture moves smoothly, and a reprojection by the float step is off by up to a step each frame, a pixel or more for what is near: temporal
    /// filters blur and generated frames shake.
    /// </summary>
    public static Matrix4x4 ClipToPrevious(Matrix4x4 rotation, Vector3 eyeStep, Matrix4x4 projection, Matrix4x4 previousRotation,
        Matrix4x4 previousProjection)
    {
        if (!Matrix4x4.Invert(rotation * projection, out var inverse)) return Matrix4x4.Identity;

        var previousView = previousRotation;
        var shift = Vector3.TransformNormal(eyeStep, previousRotation);
        previousView.M41 = shift.X;
        previousView.M42 = shift.Y;
        previousView.M43 = shift.Z;
        return inverse * previousView * previousProjection;
    }
}