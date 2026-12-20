using Meitou.Game.Rendering.Gpu;

namespace Meitou.Game.Rendering.Frame;

/// <summary>
/// Whether this frame lights its world with no sun shadows (the shadow pass off, its receivers' term 1) and no probe GI (no probes, so no traced sun
/// or contact sun either): the lighting's lookups for them are dead, and the objects, the terrain, the foliage meshes, the impostors and the
/// characters draw with programs built with <c>LIGHTING_LEAN</c> (<c>AtmosphereShaders.kenshiLight</c>), which leave them out. The picture is the
/// same; the programs are smaller (docs/render-objects.md "Lean lighting"). Set by the frame before it draws (<c>WorldFrame.PrepareTracedSun</c>).
/// </summary>
public static class LeanLighting
{
    /// <summary>
    /// The frame's lighting has no sun shadows and no probe GI.
    /// </summary>
    public static bool Active { get; internal set; }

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
    /// <paramref name="glsl"/> with <c>LIGHTING_NO_PROBES</c> defined after its version line while <see cref="NoProbes"/>.
    /// </summary>
    public static string DefineProbes(string glsl) => NoProbes ? glsl.Insert(glsl.IndexOf('\n') + 1, "#define LIGHTING_NO_PROBES\n") : glsl;
}
