// Derived from NVIDIA WaveWorks (MIT), commit 1b2ea624758041c86ff15d2d0da172288aee9a56: see THIRD_PARTY_NOTICES.md.

namespace Meitou.Game.Rendering.Water.WindWaves;

/// <summary>
/// The detail level of the wind waves (WindWavesSimulationQuality): the FFT resolution of the most detailed cascade, the other cascades
/// taking at most <see cref="WindWavesParameters.LodResolution"/>.
/// </summary>
enum WindWavesQuality : uint
{
    /// <summary>
    /// 128 texels a side.
    /// </summary>
    Normal,

    /// <summary>
    /// 256 texels a side.
    /// </summary>
    High,

    /// <summary>
    /// 512 texels a side for the most detailed cascade, 256 for the others.
    /// </summary>
    Extreme,
}
