// Derived from NVIDIA WaveWorks (MIT), commit 1b2ea624758041c86ff15d2d0da172288aee9a56: see THIRD_PARTY_NOTICES.md.

namespace Meitou.Game.Rendering.Water.WindWaves;

/// <summary>
/// What a call of <see cref="WindWavesSimulation"/> did (the original's Result, without the codes only its GPU side uses).
/// </summary>
enum WindWavesResult
{
    /// <summary>
    /// Done.
    /// </summary>
    Success,

    /// <summary>
    /// The arguments were rejected and nothing changed.
    /// </summary>
    InvalidArgument,

    /// <summary>
    /// The settings were taken, but they ask for another quality than the simulation was created with: the simulation keeps its own
    /// quality until it is created again.
    /// </summary>
    NeedReallocation,

    /// <summary>
    /// The tasks of the step haven't all run yet.
    /// </summary>
    NotReady,
}
