// Derived from NVIDIA WaveWorks (MIT), commit 1b2ea624758041c86ff15d2d0da172288aee9a56: see THIRD_PARTY_NOTICES.md.

using System.Runtime.InteropServices;

namespace Meitou.Game.Rendering.Water.WindWaves;

/// <summary>
/// The foam of the wind waves (FoamSimulationSettings). The GPU passes after the FFT simulate it; the CPU side only turns these into
/// their constants (<see cref="WindWavesFoamConstants"/>).
/// </summary>
[StructLayout(LayoutKind.Sequential)]
struct FoamSettings
{
    /// <summary>
    /// The crests of the waves become covered with foam where the folding measure 1 - J goes past this threshold. J is a heuristic
    /// Jacobian of the displacements taken over two texels, twice as sensitive as the Jacobian itself: for a compression along one
    /// direction, 1 - J is 1 where the surface is compressed to half its size and 2 where it folds over. The range is [0, 1].
    /// </summary>
    public float WhitecapsThreshold;

    /// <summary>
    /// The turbulent energy representing foam and bubbles spread in water is generated where 1 - J (see <see cref="WhitecapsThreshold"/>)
    /// goes past this threshold. The range is [0, 1], the typical values are in the [0.2, 0.4] range.
    /// </summary>
    public float GenerationThreshold;

    /// <summary>
    /// The turbulent energy injected per second where 1 - J goes past <see cref="GenerationThreshold"/>, for each unit it goes past it by.
    /// The typical values are in the [0, 10] range.
    /// </summary>
    public float GenerationRate;

    /// <summary>
    /// How fast the turbulent energy spreads over the surface, in metres per second. The spread of one simulation step is limited to half
    /// a texel of the simulation grid. The typical values are in the [0, 3] range.
    /// </summary>
    public float SpreadSpeed;

    /// <summary>
    /// The fraction of the turbulent energy left after one second, besides the spreading. The range is [0, 1], the typical values are in
    /// the [0.3, 0.8] range.
    /// </summary>
    public float RetentionPerSecond;

    /// <summary>
    /// Whether the settings are usable.
    /// </summary>
    public readonly bool IsValid()
    {
        return WhitecapsThreshold >= 0 && WhitecapsThreshold <= 1
            && GenerationThreshold >= 0 && GenerationThreshold <= 1
            && float.IsFinite(GenerationRate) && GenerationRate >= 0
            && float.IsFinite(SpreadSpeed) && SpreadSpeed >= 0
            && RetentionPerSecond >= 0 && RetentionPerSecond <= 1;
    }
}
