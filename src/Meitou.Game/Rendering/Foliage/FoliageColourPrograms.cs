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
    /// The bits of a program's place in <see cref="_programs"/>.
    /// </summary>
    const int SolidBit = 1, NoBlendBit = 2, FeedbackBit = 4, LeanBit = 8;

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
    /// The programs made so far, by their bits.
    /// </summary>
    readonly ReflectedProgram?[] _programs = new ReflectedProgram?[16];

    /// <summary>
    /// Which full programs need lean lighting on this driver, indexed without the lean bit.
    /// </summary>
    readonly bool[] _faulted = new bool[LeanBit];

    /// <summary>
    /// Makes the full programs that have not faulted, including the feedback variants when available.
    /// </summary>
    public FoliageColourPrograms(IGpuContext gpu, NativeFrame frame, TextureFeedback? feedback)
    {
        (_gpu, _frame, _feedback) = (gpu, frame, feedback);

        for (int bits = 0; bits < LeanBit; bits++)
        {
            if ((bits & FeedbackBit) != 0 && feedback is null) continue;

            _faulted[bits] = LeanLighting.AfterFault(gpu, Name(bits));
            if (!_faulted[bits]) _programs[bits] = Make(bits);
        }
    }

    /// <summary>
    /// The program for this frame's lighting (the lean one while <see cref="LeanLighting.Active"/>): <paramref name="solid"/> without the
    /// discards, <paramref name="groundBlend"/> with the terrain-object blend, <paramref name="feedback"/> with the texture feedback writes
    /// (only on a renderer that has the feedback).
    /// </summary>
    public ReflectedProgram Get(bool solid, bool groundBlend, bool feedback)
    {
        int bits = (solid ? SolidBit : 0) | (groundBlend ? 0 : NoBlendBit) | (feedback ? FeedbackBit : 0);
        if (LeanLighting.Active || _faulted[bits]) bits |= LeanBit;

        return _programs[bits] ??= Make(bits);
    }

    /// <summary>
    /// The program name shared by the pipeline guard and shader compilation.
    /// </summary>
    static string Name(int bits) => "foliage meshes"
        + ((bits & SolidBit) != 0 ? " solid" : "")
        + ((bits & LeanBit) != 0 ? " lean" : "")
        + ((bits & NoBlendBit) != 0 ? " no-blend" : "")
        + ((bits & FeedbackBit) != 0 ? " feedback" : "");

    /// <summary>
    /// Compiles the program of <paramref name="bits"/>.
    /// </summary>
    ReflectedProgram Make(int bits)
    {
        bool solid = (bits & SolidBit) != 0, groundBlend = (bits & NoBlendBit) == 0, feedback = (bits & FeedbackBit) != 0, lean = (bits & LeanBit) != 0;
        string fragment = FoliageShaders.MeshFragmentNative(solid, feedback, groundBlend, lean);
        GpuSetLayout[] own = feedback ? [_feedback!.SetLayout] : [];

        return new ReflectedProgram(_gpu, _frame, FoliageShaders.MeshVertexNative(), fragment, Name(bits), FoliageShaders.InstanceLocation, own);
    }

    /// <summary>
    /// Frees the programs.
    /// </summary>
    public void Dispose()
    {
        foreach (var program in _programs) program?.Dispose();
    }
}
