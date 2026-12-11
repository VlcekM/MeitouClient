using Meitou.Game.Rendering.Gpu;

namespace Meitou.Game.Rendering.Sky;

/// <summary>
/// The parts of the physical sky's fragment shader that can be left out (<see cref="SkyRenderer.PartialSkyFragment"/>).
/// </summary>
[Flags]
internal enum SkyParts
{
    /// <summary>
    /// The scattered light and the fog over it alone.
    /// </summary>
    None = 0,

    /// <summary>
    /// The starfield: the game's texture or the procedural Meitou stars.
    /// </summary>
    Stars = 1,

    /// <summary>
    /// The two planets and the night air over them.
    /// </summary>
    Planets = 2,

    /// <summary>
    /// The game's cloud layer on the dome.
    /// </summary>
    CloudLayer = 4,

    /// <summary>
    /// The Meitou volumetric clouds' image.
    /// </summary>
    CloudVolume = 8,

    /// <summary>
    /// The whole sky.
    /// </summary>
    All = Stars | Planets | CloudLayer | CloudVolume,
}

/// <summary>
/// Cut-down copies of the physical sky's fragment shader whose pipelines are made, one by one, before the sky's own first one on a device and driver
/// it was never made on. A driver whose compiler faults on the sky (#2142: Intel HD 620, driver 101.2140) ends the game while making one of them,
/// so log.txt's last <c>pipeline</c> line, and the next start's record of the fault, names the part it chokes on. Every probe's pipelines are guarded
/// like the sky's (<see cref="IGpuContext.GuardPipelines"/>): a probe that faulted also turns the physical sky off.
/// </summary>
internal sealed class SkyPipelineProbes(IGpuContext gpu, string vertex)
{
    /// <summary>
    /// The probes in the order they are made: the air alone, then each part on its own over it.
    /// </summary>
    static readonly (string Name, SkyParts Parts)[] Probes =
    [
        ("sky probe air", SkyParts.None),
        ("sky probe stars", SkyParts.Stars),
        ("sky probe planets", SkyParts.Planets),
        ("sky probe cloud layer", SkyParts.CloudLayer),
        ("sky probe cloud volume", SkyParts.CloudVolume),
    ];

    /// <summary>
    /// Guards every probe's pipelines and returns whether making one of them faulted in an earlier run on this device and driver.
    /// </summary>
    public bool AnyFaulted()
    {
        bool faulted = false;
        foreach (var (name, _) in Probes) faulted |= gpu.GuardPipelines(name) == PipelineRecord.Faulted;
        return faulted;
    }

    /// <summary>
    /// Makes each probe's pipeline for the sky's draw state and targets, then lets the probe go.
    /// </summary>
    public void Run(DrawState state, AttachmentFormats formats)
    {
        foreach (var (name, parts) in Probes)
        {
            using var program = LegacyProgram.Create(gpu, vertex, SkyRenderer.PartialSkyFragment(parts), name);
            new NativeSegment(gpu, program, PrimitiveType.Triangles, name).Get(state, formats, null);
        }
    }
}
