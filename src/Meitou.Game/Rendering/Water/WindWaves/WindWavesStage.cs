// Derived from NVIDIA WaveWorks (MIT), commit 1b2ea624758041c86ff15d2d0da172288aee9a56: see THIRD_PARTY_NOTICES.md.

namespace Meitou.Game.Rendering.Water.WindWaves;

/// <summary>
/// The kinds of the CPU stages of a step (WindWavesCPUStage), in the order they run.
/// </summary>
enum WindWavesStageKind
{
    /// <summary>
    /// The amplitudes and the angular frequencies of the waves: only in the first step and after a change of the spectrum.
    /// </summary>
    UpdateH0,

    /// <summary>
    /// The spectra at the step's time and their FFT along the rows.
    /// </summary>
    UpdateHtAndRows,

    /// <summary>
    /// The FFT along the columns and the displacement texels.
    /// </summary>
    ColumnsAndDisplacements,
}

/// <summary>
/// A CPU stage of a step (CPUStageDesc): its tasks are independent of each other and can run on any threads in any order; a stage starts
/// when all the tasks of the previous one have completed.
/// </summary>
readonly struct WindWavesStage(WindWavesStageKind kind, int taskCount)
{
    /// <summary>
    /// What the stage computes.
    /// </summary>
    public WindWavesStageKind Kind { get; } = kind;

    /// <summary>
    /// The number of tasks of the stage.
    /// </summary>
    public int TaskCount { get; } = taskCount;

    /// <summary>
    /// The stage's name, for profilers.
    /// </summary>
    public string Name => Kind switch
    {
        WindWavesStageKind.UpdateH0 => "WaveWorks::WindWaves - Update H0",
        WindWavesStageKind.UpdateHtAndRows => "WaveWorks::WindWaves - Update Ht and FFT for rows",
        _ => "WaveWorks::WindWaves - FFT for columns and displacement output",
    };
}
