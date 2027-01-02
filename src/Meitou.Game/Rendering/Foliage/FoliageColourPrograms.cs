using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;

namespace Meitou.Game.Rendering.Foliage;

/// <summary>
/// Surface specialization of a foliage mesh colour shader (<see cref="FoliageShaders.MeshFragmentNative"/>).
/// </summary>
internal enum FoliageSurfaceMode
{
    /// <summary>
    /// Solid opaque non-leaf foliage with terrain-object ground blending and deferred resolved GI (<c>atmoReceiver = 0</c>).
    /// </summary>
    GroundBlend = 0,
    /// <summary>
    /// Solid opaque non-leaf foliage without terrain-object ground blending (<c>NO_GROUND_BLEND</c>), preserving deferred resolved GI,
    /// probe visibility, SSR and solid receiver rules (<c>atmoReceiver = 0</c>).
    /// </summary>
    NoBlend = 1,
    /// <summary>
    /// Leaf cards and water reflections: <c>NO_GROUND_BLEND</c>, in-shader probe GI (<c>GI_NO_VISIBILITY</c>), and <c>atmoReceiver = 2</c>.
    /// </summary>
    LeafCard = 2,
}

/// <summary>
/// The foliage meshes' colour programs (<see cref="FoliageShaders.MeshFragmentNative"/>): with or without the discards (EarlyDepth), the
/// surface mode (<see cref="FoliageSurfaceMode"/>) and the texture feedback writes, each in full and lit lean (<see cref="LeanLighting"/>).
/// The full ones are made at once, a specialized lighting mode on the first frame that draws with it.
/// </summary>
sealed class FoliageColourPrograms : IDisposable
{
    /// <summary>
    /// The bits of a base variant without the lighting mode: bit 0 = solid, bit 1 = feedback, bits 2..3 = surface mode (0..2).
    /// </summary>
    const int SolidBit = 1, FeedbackBit = 2, SurfaceShift = 2, BaseCount = 12;

    /// <summary>
    /// The device the programs are made on.
    /// </summary>
    readonly IGpuContext _gpu;

    /// <summary>
    /// The frame layout the programs are built against.
    /// </summary>
    readonly NativeFrame _frame;

    /// <summary>
    /// The texture feedback whose set the feedback programs declare; null: there are none, on this device or after a driver fault making one
    /// (<see cref="FeedbackFaulted"/>).
    /// </summary>
    public TextureFeedback? Feedback { get; }

    /// <summary>
    /// The programs made so far, by their base bits and lighting mode.
    /// </summary>
    readonly Dictionary<(int Bits, LightingMode Lighting), ReflectedProgram> _programs = [];

    /// <summary>
    /// Which programs need lean lighting on this driver, indexed by base bits: a program and its feedback variant alike. The feedback one draws
    /// only the frames that sample (<see cref="TextureFeedback.ActiveThisFrame"/>), so lit differently the picture flickered at their rate (#4881).
    /// </summary>
    readonly bool[] _faulted = new bool[BaseCount];

    /// <summary>
    /// Makes the full programs that have not faulted, including the feedback variants when available (<see cref="Feedback"/>).
    /// </summary>
    public FoliageColourPrograms(IGpuContext gpu, NativeFrame frame, TextureFeedback? feedback)
    {
        (_gpu, _frame) = (gpu, frame);
        Feedback = feedback is not null && !FeedbackFaulted(gpu) ? feedback : null;

        for (int bits = 0; bits < BaseCount; bits++)
        {
            bool withFeedback = (bits & FeedbackBit) != 0;
            if (withFeedback && Feedback is null) continue;

            _faulted[bits] = withFeedback ? _faulted[bits & ~FeedbackBit] : LeanLighting.AfterFault(gpu, Name(bits, LightingMode.Full));
            if (!_faulted[bits]) _programs[(bits, LightingMode.Full)] = Make(bits, LightingMode.Full);
            Display.WindowKeepAlive.Tick();
        }
    }

    /// <summary>
    /// Guards the feedback variants, full and lean, against a driver fault: whether making one faulted in an earlier run on this device and
    /// driver. The meshes then draw every frame with the programs without the feedback, as the buildings do.
    /// </summary>
    static bool FeedbackFaulted(IGpuContext gpu)
    {
        bool faulted = false;
        for (int bits = 0; bits < BaseCount; bits++)
        {
            if ((bits & FeedbackBit) == 0) continue;

            faulted |= gpu.GuardPipelines(Name(bits, LightingMode.Full)) == PipelineRecord.Faulted;
            faulted |= gpu.GuardPipelines(Name(bits, LightingMode.Lean)) == PipelineRecord.Faulted;
        }

        if (faulted)
        {
            Console.WriteLine("foliage   texture mip feedback off: the driver faulted making a feedback pipeline in an earlier run on this device "
                + "and driver");
        }

        return faulted;
    }

    /// <summary>
    /// The program for this frame's lighting (<see cref="LeanLighting.Mode"/>, or lean after a driver fault): <paramref name="solid"/> without
    /// the discards, <paramref name="surface"/> selecting ground-blend / resolved no-blend / leaf-card shading, <paramref name="feedback"/> with
    /// the texture feedback writes (only with <see cref="Feedback"/>).
    /// </summary>
    public ReflectedProgram Get(bool solid, FoliageSurfaceMode surface, bool feedback)
    {
        int bits = (solid ? SolidBit : 0) | (feedback ? FeedbackBit : 0) | ((int)surface << SurfaceShift);
        LightingMode lighting = _faulted[bits] ? LightingMode.Lean : LeanLighting.Mode;
        if (!_programs.TryGetValue((bits, lighting), out var program)) _programs[(bits, lighting)] = program = Make(bits, lighting);

        return program;
    }

    /// <summary>
    /// The program name shared by the pipeline guard and shader compilation.
    /// </summary>
    static string Name(int bits, LightingMode lighting)
    {
        var surface = (FoliageSurfaceMode)(bits >> SurfaceShift);
        return "foliage meshes"
            + ((bits & SolidBit) != 0 ? " solid" : "")
            + LeanLighting.Suffix(lighting)
            + (surface == FoliageSurfaceMode.LeafCard ? " leaf" : surface == FoliageSurfaceMode.NoBlend ? " no-blend" : "")
            + ((bits & FeedbackBit) != 0 ? " feedback" : "");
    }

    /// <summary>
    /// Compiles the program of <paramref name="bits"/> and <paramref name="lighting"/>.
    /// </summary>
    ReflectedProgram Make(int bits, LightingMode lighting)
    {
        bool solid = (bits & SolidBit) != 0, feedback = (bits & FeedbackBit) != 0;
        var surface = (FoliageSurfaceMode)(bits >> SurfaceShift);
        bool groundBlend = surface == FoliageSurfaceMode.GroundBlend;
        bool leafCard = surface == FoliageSurfaceMode.LeafCard;
        string fragment = FoliageShaders.MeshFragmentNative(solid, feedback, groundBlend, lighting, leafCard);
        GpuSetLayout[] own = feedback ? [Feedback!.SetLayout] : [];

        return new ReflectedProgram(_gpu, _frame, FoliageShaders.MeshVertexNative(), fragment, Name(bits, lighting), FoliageShaders.InstanceLocation,
            own);
    }

    /// <summary>
    /// Frees the programs.
    /// </summary>
    public void Dispose()
    {
        foreach (var program in _programs.Values) program.Dispose();
    }
}
