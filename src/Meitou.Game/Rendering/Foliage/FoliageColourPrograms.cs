using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;

namespace Meitou.Game.Rendering.Foliage;

/// <summary>
/// The foliage meshes' colour programs (<see cref="FoliageShaders.MeshFragmentNative"/>): with or without the discards (EarlyDepth), the
/// terrain-object blend and the texture feedback writes, each in full and lit lean (<see cref="LeanLighting"/>). The full ones are made at once,
/// a lean one the first frame that draws with it.
/// </summary>
sealed class FoliageColourPrograms : IDisposable
{
    /// <summary>
    /// The bits of a base variant without the lighting mode.
    /// </summary>
    const int SolidBit = 1, NoBlendBit = 2, FeedbackBit = 4, BaseCount = 8;

    /// <summary>
    /// The device the programs are made on.
    /// </summary>
    readonly IGpuContext _gpu;

    /// <summary>
    /// The frame layout the programs are built against.
    /// </summary>
    readonly NativeFrame _frame;

    /// <summary>
    /// The texture feedback whose set the feedback programs declare; null: there are none.
    /// </summary>
    readonly TextureFeedback? _feedback;

    /// <summary>
    /// The programs made so far, by their base bits and lighting mode.
    /// </summary>
    readonly Dictionary<(int Bits, LightingMode Lighting), ReflectedProgram> _programs = [];

    /// <summary>
    /// Which full programs need lean lighting on this driver, indexed by base bits.
    /// </summary>
    readonly bool[] _faulted = new bool[BaseCount];

    /// <summary>
    /// Makes the full programs that have not faulted, including the feedback variants when available.
    /// </summary>
    public FoliageColourPrograms(IGpuContext gpu, NativeFrame frame, TextureFeedback? feedback)
    {
        (_gpu, _frame, _feedback) = (gpu, frame, feedback);

        for (int bits = 0; bits < BaseCount; bits++)
        {
            if ((bits & FeedbackBit) != 0 && feedback is null) continue;

            _faulted[bits] = LeanLighting.AfterFault(gpu, Name(bits, LightingMode.Full));
            if (!_faulted[bits]) _programs[(bits, LightingMode.Full)] = Make(bits, LightingMode.Full);
        }
    }

    /// <summary>
    /// The program for this frame's lighting (<see cref="LeanLighting.Mode"/>, or lean after a driver fault): <paramref name="solid"/> without
    /// the discards, <paramref name="groundBlend"/> with the terrain-object blend, <paramref name="feedback"/> with the texture feedback writes
    /// (only on a renderer that has the feedback).
    /// </summary>
    public ReflectedProgram Get(bool solid, bool groundBlend, bool feedback)
    {
        int bits = (solid ? SolidBit : 0) | (groundBlend ? 0 : NoBlendBit) | (feedback ? FeedbackBit : 0);
        LightingMode lighting = _faulted[bits] ? LightingMode.Lean : LeanLighting.Mode;
        if (!_programs.TryGetValue((bits, lighting), out var program)) _programs[(bits, lighting)] = program = Make(bits, lighting);

        return program;
    }

    /// <summary>
    /// The program name shared by the pipeline guard and shader compilation.
    /// </summary>
    static string Name(int bits, LightingMode lighting) => "foliage meshes"
        + ((bits & SolidBit) != 0 ? " solid" : "")
        + LeanLighting.Suffix(lighting)
        + ((bits & NoBlendBit) != 0 ? " no-blend" : "")
        + ((bits & FeedbackBit) != 0 ? " feedback" : "");

    /// <summary>
    /// Compiles the program of <paramref name="bits"/> and <paramref name="lighting"/>.
    /// </summary>
    ReflectedProgram Make(int bits, LightingMode lighting)
    {
        bool solid = (bits & SolidBit) != 0, groundBlend = (bits & NoBlendBit) == 0, feedback = (bits & FeedbackBit) != 0;
        string fragment = FoliageShaders.MeshFragmentNative(solid, feedback, groundBlend, lighting);
        GpuSetLayout[] own = feedback ? [_feedback!.SetLayout] : [];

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
