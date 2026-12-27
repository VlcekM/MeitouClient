using System.Text;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Shadows;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// Compile-time lighting specializations for world colour programs (<see cref="LeanLighting"/>): probe/traced paths, shadow receiver model and
/// wet-world rain drops. All flags reflect graphics settings rather than dynamic per-frame weather/lamp state so gameplay never stalls on pipeline
/// creation.
/// </summary>
[Flags]
internal enum LightingMode
{
    /// <summary>
    /// Full runtime dispatch: sun shadows (both receivers), probe GI, traced sun and wet-world rain drops.
    /// </summary>
    Full = 0,

    /// <summary>
    /// Sun shadows without probe GI, traced sun, contact sun or traced lamps (<c>LIGHTING_NO_PROBES</c>).
    /// </summary>
    NoProbes = 1,

    /// <summary>
    /// Neither sun shadows nor probe GI (<c>LIGHTING_LEAN</c>).
    /// </summary>
    Lean = 2,

    /// <summary>
    /// Meitou shadow receiver only (<c>SHADOW_MEITOU</c>, omits <c>kenshiShadowFaithful</c>).
    /// </summary>
    MeitouShadows = 4,

    /// <summary>
    /// Faithful shadow receiver only (<c>SHADOW_FAITHFUL</c>, omits <c>kenshiShadowMeitou</c>).
    /// </summary>
    FaithfulShadows = 8,

    /// <summary>
    /// Wet-world switch is off (<c>NO_WET_WORLD</c>, omits <c>wetObject</c> and <c>wetFoliage</c> on objects and foliage).
    /// </summary>
    NoWetWorld = 16,

    /// <summary>
    /// The Faithful receiver's cheaper filter (<c>SHADOW_SIMPLE</c>, <see cref="ShadowPass.SimpleFilter"/>), with <see cref="FaithfulShadows"/> or
    /// the runtime dispatch. Changes the picture.
    /// </summary>
    SimpleShadows = 32,

    /// <summary>
    /// Traced sun is active with Meitou shadows (<c>SHADOW_TRACED_SUN</c>): zero shadow cascades are drawn, so <c>msCascade</c>/<c>msCascades</c>
    /// are omitted while <c>msVolumeSurface</c>, <c>msTerrain</c> and <c>msLandmark</c> stay intact.
    /// </summary>
    TracedSun = 64,
}

/// <summary>
/// Settings-driven compile-time lighting specializations for the world colour programs (objects, terrain, foliage meshes, impostors and characters):
/// <list type="bullet">
/// <item><c>LIGHTING_LEAN</c> (<see cref="Active"/>): neither sun shadows nor probe GI.</item>
/// <item><c>LIGHTING_NO_PROBES</c> (<see cref="ProbesIdle"/> / <see cref="NoProbes"/>): sun shadows without probe GI, traced sun, contact sun or
/// traced lamps.</item>
/// <item><c>SHADOW_MEITOU</c> / <c>SHADOW_FAITHFUL</c> (<see cref="ShadowMeitou"/>): only the active shadow receiver.</item>
/// <item><c>NO_WET_WORLD</c> (<see cref="NoWetWorld"/>): omits rain-drop shading on objects and foliage when the wet-world switch is off.</item>
/// </list>
/// The picture is identical; the shaders are smaller with lower register pressure and never switch on mid-gameplay state (docs/render-objects.md
/// "Lean lighting"). <c>SHADOW_SIMPLE</c> (<see cref="SimpleShadows"/>) is chosen the same way but is a setting that changes the picture. Set by the
/// frame before it draws (<c>WorldFrame.PrepareTracedSun</c>).
/// </summary>
public static class LeanLighting
{
    /// <summary>
    /// The frame's lighting has no sun shadows and no probe GI.
    /// </summary>
    public static bool Active { get; internal set; }

    /// <summary>
    /// The frame's lighting has no active probe GI, traced sun, contact sun or traced lamps (sun shadows may still be on).
    /// </summary>
    public static bool ProbesIdle { get; internal set; }

    /// <summary>
    /// Active sun-shadow receiver model: <c>true</c> for Meitou, <c>false</c> for Faithful, <c>null</c> for runtime dispatch (or shadows off).
    /// </summary>
    public static bool? ShadowMeitou { get; internal set; }

    /// <summary>
    /// The frame's sun shadows are the Faithful ones, filtered with four taps (<see cref="ShadowPass.SimpleFilter"/>). A setting, so it holds with
    /// <see cref="Enabled"/> off too.
    /// </summary>
    public static bool SimpleShadows { get; internal set; }

    /// <summary>
    /// The wet-world switch is off (Faithful look or "Rain drops and puddles" disabled).
    /// </summary>
    public static bool NoWetWorld { get; internal set; }

    /// <summary>
    /// Traced sun is active with Meitou shadows: zero shadow cascades are drawn (<c>SHADOW_TRACED_SUN</c>).
    /// </summary>
    public static bool TracedSun { get; internal set; }

    /// <summary>
    /// The lighting mode for this frame's colour programs that include wet-world rain drops (objects and foliage).
    /// </summary>
    internal static LightingMode Mode => ModeFor(usesWetWorld: true);

    /// <summary>
    /// The lighting mode for this frame's colour programs, including <see cref="LightingMode.NoWetWorld"/> only when <paramref name="usesWetWorld"/>
    /// is true (objects and foliage).
    /// </summary>
    internal static LightingMode ModeFor(bool usesWetWorld)
    {
        LightingMode mode = Active ? LightingMode.Lean : (ProbesIdle && !NoProbes ? LightingMode.NoProbes : LightingMode.Full);
        if (!Active && ShadowMeitou is { } meitou) mode |= meitou ? LightingMode.MeitouShadows : LightingMode.FaithfulShadows;
        if (!Active && TracedSun && ShadowMeitou == true) mode |= LightingMode.TracedSun;
        if (!Active && SimpleShadows) mode |= LightingMode.SimpleShadows;
        if (usesWetWorld && NoWetWorld) mode |= LightingMode.NoWetWorld;
        return mode;
    }

    /// <summary>
    /// What the programs without variants of their own (grass) are built with while <see cref="Mode"/> has the simple filter; else
    /// <see cref="LightingMode.Full"/>.
    /// </summary>
    internal static LightingMode FilterMode =>
        (ModeFor(usesWetWorld: false) & LightingMode.SimpleShadows) != 0
            ? LightingMode.FaithfulShadows | LightingMode.SimpleShadows : LightingMode.Full;

    /// <summary>
    /// The world has no probe GI (<c>WorldGpuBuilder.ProbesWanted</c>, set before its programs are made): the lit programs are built with
    /// <c>LIGHTING_NO_PROBES</c> (<see cref="Gi.GiResolveShaders.WithAlbedo"/>), which leaves the probes' and the traced sun's lookups out. The picture
    /// is the same.
    /// </summary>
    public static bool NoProbes { get; internal set; }

    /// <summary>
    /// The lean programs may be used (the A/B <c>lean-lighting</c>; false: always the full ones).
    /// </summary>
    public static bool Enabled { get; set; } = true;

    /// <summary>
    /// Guards a full lighting program and selects its lean replacement after a pipeline fault on this device and driver.
    /// </summary>
    internal static bool AfterFault(IGpuContext gpu, string program)
    {
        if (gpu.GuardPipelines(program) != PipelineRecord.Faulted) return false;

        Console.WriteLine($"pipeline  using lean lighting for {program} after a pipeline fault on this device and driver");
        return true;
    }

    /// <summary>
    /// <paramref name="glsl"/> with <c>LIGHTING_LEAN</c> defined after its version line.
    /// </summary>
    public static string Define(string glsl) => glsl.Insert(glsl.IndexOf('\n') + 1, "#define LIGHTING_LEAN\n");

    /// <summary>
    /// <paramref name="glsl"/>, lean (<see cref="Define(string)"/>) when <paramref name="lean"/>.
    /// </summary>
    public static string Define(string glsl, bool lean) => lean ? Define(glsl) : glsl;

    /// <summary>
    /// <paramref name="glsl"/> with the compile-time lighting macros of <paramref name="mode"/> defined after its version line.
    /// </summary>
    internal static string Define(string glsl, LightingMode mode)
    {
        if (mode == LightingMode.Full) return glsl;

        var defines = new StringBuilder();
        if ((mode & LightingMode.Lean) != 0) defines.Append("#define LIGHTING_LEAN\n");
        else if ((mode & LightingMode.NoProbes) != 0 && !HasHeaderDefine(glsl, "#define LIGHTING_NO_PROBES\n"))
            defines.Append("#define LIGHTING_NO_PROBES\n");

        if ((mode & LightingMode.Lean) == 0)
        {
            if ((mode & LightingMode.MeitouShadows) != 0) defines.Append("#define SHADOW_MEITOU\n");
            else if ((mode & LightingMode.FaithfulShadows) != 0) defines.Append("#define SHADOW_FAITHFUL\n");
            if ((mode & LightingMode.TracedSun) != 0) defines.Append("#define SHADOW_TRACED_SUN\n");
            if ((mode & LightingMode.SimpleShadows) != 0) defines.Append("#define SHADOW_SIMPLE\n");
        }
        if ((mode & LightingMode.NoWetWorld) != 0) defines.Append("#define NO_WET_WORLD\n");

        return defines.Length == 0 ? glsl : glsl.Insert(glsl.IndexOf('\n') + 1, defines.ToString());
    }

    /// <summary>
    /// The program-name suffix of <paramref name="mode"/>.
    /// </summary>
    internal static string Suffix(LightingMode mode)
    {
        if (mode == LightingMode.Full) return "";

        var suffix = new StringBuilder();
        if ((mode & LightingMode.Lean) != 0) suffix.Append(" lean");
        else if ((mode & LightingMode.NoProbes) != 0) suffix.Append(" no-probes");

        if ((mode & LightingMode.Lean) == 0)
        {
            if ((mode & LightingMode.MeitouShadows) != 0) suffix.Append(" meitou-shadows");
            else if ((mode & LightingMode.FaithfulShadows) != 0) suffix.Append(" faithful-shadows");
            if ((mode & LightingMode.TracedSun) != 0) suffix.Append(" traced-sun");
            if ((mode & LightingMode.SimpleShadows) != 0) suffix.Append(" simple-filter");
        }
        if ((mode & LightingMode.NoWetWorld) != 0) suffix.Append(" no-wet");
        return suffix.ToString();
    }

    /// <summary>
    /// <paramref name="glsl"/> with <c>LIGHTING_NO_PROBES</c> defined after its version line while <see cref="NoProbes"/>.
    /// </summary>
    public static string DefineProbes(string glsl) => NoProbes ? DefineNoProbes(glsl) : glsl;

    /// <summary>
    /// <paramref name="glsl"/> with <c>LIGHTING_NO_PROBES</c> defined after its version line when not already present in the header.
    /// </summary>
    static string DefineNoProbes(string glsl) =>
        HasHeaderDefine(glsl, "#define LIGHTING_NO_PROBES\n") ? glsl : glsl.Insert(glsl.IndexOf('\n') + 1, "#define LIGHTING_NO_PROBES\n");

    /// <summary>
    /// Whether <paramref name="define"/> is already declared in the header immediately after <c>#version</c> (checks only the header so the
    /// <c>#ifdef LIGHTING_LEAN</c> fallback inside <c>AtmosphereShaders</c> does not suppress <c>LIGHTING_NO_PROBES</c>).
    /// </summary>
    static bool HasHeaderDefine(string glsl, string define)
    {
        int line = glsl.IndexOf('\n') + 1;
        ReadOnlySpan<char> head = glsl.AsSpan(0, Math.Min(glsl.Length, line + 256));
        return head.Contains(define, StringComparison.Ordinal);
    }
}
