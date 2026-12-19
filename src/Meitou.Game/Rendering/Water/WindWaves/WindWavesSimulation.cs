// Derived from NVIDIA WaveWorks (MIT), commit 1b2ea624758041c86ff15d2d0da172288aee9a56: see THIRD_PARTY_NOTICES.md.

using System.Numerics;

namespace Meitou.Game.Rendering.Water.WindWaves;

/// <summary>
/// The wind waves of NVIDIA WaveWorks on the CPU (its CPU backend): four cascades of FFT ocean whose displacement texels (RGBA16F: x, y
/// lateral, z height, in metres) a renderer uploads as they are, the constants of the GPU passes that follow them (foam, gradients, mips,
/// readbacks), and queries of the surface on the CPU. Metres and seconds; x and y are horizontal, z is up.
/// A step: <see cref="SetSettings"/>, then <see cref="BeginStep"/> and every task of each stage in order (<see cref="RunTask"/>, the tasks of
/// a stage on any threads), or <see cref="RunStep"/>; then the results. Nothing allocates after the constructor, but
/// <see cref="RunStep"/> with threads (Parallel.For).
/// </summary>
sealed class WindWavesSimulation
{
    #region Simulation

    /// <summary>
    /// The H0 rows, the half spectrum's rows and the columns of a task. A task transforms the rows and the columns 4 at a time.
    /// </summary>
    const int H0RowsPerTask = 32, RowsPerTask = 16, ColumnsPerTask = 16;

    /// <summary>
    /// The quality the simulation was created with: it sets the resolutions, whatever the settings ask for.
    /// </summary>
    readonly WindWavesQuality _quality;

    /// <summary>
    /// Whether settings and positions are checked (the original's enableValidation): invalid ones are rejected with
    /// <see cref="WindWavesResult.InvalidArgument"/> instead of being used.
    /// </summary>
    readonly bool _validate;

    /// <summary>
    /// The cascades, the first the largest in world space.
    /// </summary>
    readonly WindWavesCascade[] _cascades;

    /// <summary>
    /// The settings set last.
    /// </summary>
    WindWavesSettings _settings;

    /// <summary>
    /// Whether the angular frequencies are up to date: they need computing again when the resolution or the period changes.
    /// </summary>
    bool _omegaInitialized;

    /// <summary>
    /// Whether the amplitudes are up to date: they need computing again when the resolution, the period or any spectrum setting changes.
    /// </summary>
    bool _h0Initialized;

    /// <summary>
    /// The time of the step being simulated.
    /// </summary>
    double _time;

    /// <summary>
    /// How the queries sample the cascades, with the settings of the step being simulated.
    /// </summary>
    WindWavesSampling _sampling;

    /// <summary>
    /// A simulation at <paramref name="quality"/>, checking the settings and positions when <paramref name="validate"/>. Allocates all its
    /// buffers and generates the Gaussian noise (tens of milliseconds).
    /// </summary>
    public WindWavesSimulation(WindWavesQuality quality, bool validate = true)
    {
        if ((uint)quality > (uint)WindWavesQuality.Extreme) throw new ArgumentOutOfRangeException(nameof(quality));

        _quality = quality;
        _validate = validate;
        _settings.Quality = quality;

        Vector2[][] gauss = GaussNoise.Maps(quality);
        _cascades = new WindWavesCascade[WindWavesParameters.CascadeCount];
        for (int i = 0; i < _cascades.Length; i++)
            _cascades[i] = new WindWavesCascade(WindWavesParameters.CascadeResolution(quality, i), gauss[i]);

        InitTasks();
    }

    /// <summary>
    /// The quality the simulation was created with.
    /// </summary>
    public WindWavesQuality Quality => _quality;

    /// <summary>
    /// The settings for the next steps (SetSimulationSettings). A change of the period or of a spectrum setting makes the next step compute
    /// the spectrum again; another quality than the simulation's is taken, but answers <see cref="WindWavesResult.NeedReallocation"/>.
    /// </summary>
    public WindWavesResult SetSettings(in WindWavesSettings settings)
    {
        if (_validate && !settings.IsValid()) return WindWavesResult.InvalidArgument;

        WindWavesResult result = WindWavesResult.Success;
        if (_settings.Quality != settings.Quality)
        {
            result = WindWavesResult.NeedReallocation;
            _omegaInitialized = false;
            _h0Initialized = false;
        }

        if (_settings.SimulationPeriod != settings.SimulationPeriod)
        {
            _omegaInitialized = false;
            _h0Initialized = false;
        }

        if (_settings.UseBeaufortScale != settings.UseBeaufortScale
            || !SpectrumSettings.BitwiseEquals(_settings.BaseSpectrum, settings.BaseSpectrum)
            || !SpectrumSettings.BitwiseEquals(_settings.SwellSpectrum, settings.SwellSpectrum))
        {
            _h0Initialized = false;
        }

        _settings = settings;
        return result;
    }

    /// <summary>
    /// What the renderer needs to sample the cascades, for the settings set last.
    /// </summary>
    public WindWavesOutputDetails GetOutputDetails()
    {
        return WindWavesOutputDetails.From(_settings, _quality);
    }

    /// <summary>
    /// The constants of the GPU passes of the step, for the settings set last.
    /// </summary>
    public WindWavesDispatchConstants GetDispatchConstants()
    {
        return WindWavesDispatchConstants.From(_settings, _quality);
    }

    /// <summary>
    /// The resolution of cascade <paramref name="cascade"/> (0 the largest in world space).
    /// </summary>
    public int CascadeResolution(int cascade)
    {
        return _cascades[cascade].Resolution;
    }

    /// <summary>
    /// The Gaussian noise of cascade <paramref name="cascade"/>, its resolution squared pairs row after row: the input of the GPU
    /// backend's H0 pass, which this simulation doesn't need.
    /// </summary>
    public ReadOnlySpan<Vector2> GetGaussData(int cascade)
    {
        return _cascades[cascade].Gauss;
    }

    /// <summary>
    /// Takes the settings of the step: the cascades' spectra, the time and the sampling of the queries. Says whether H0 is computed.
    /// </summary>
    bool PrepareStep()
    {
        WindWavesParameters.Build(_settings, _quality, out WindWavesParameters parameters);

        // As on the GPU, the spectrum only changes with the settings
        bool updateH0 = !_h0Initialized || !_omegaInitialized;
        _h0Initialized = true;
        _omegaInitialized = true;

        for (int i = 0; i < _cascades.Length; i++)
            _cascades[i].Constants = WindWavesCascadeConstants.From(parameters.Cascades[i]);

        _sampling.UvScales = parameters.UvScales();
        _sampling.UvShifts = parameters.UvShifts();
        _sampling.UvWarpingAmplitude = _settings.UvWarpingAmplitude;
        _sampling.UvWarpingFrequency = _settings.UvWarpingFrequency;
        _time = _settings.GlobalTime;
        return updateH0;
    }

    #endregion

    #region Stages and tasks

    /// <summary>
    /// For each stage kind, the first task of each cascade, then the number of tasks of the stage.
    /// </summary>
    readonly int[][] _firstTasks = new int[3][];

    /// <summary>
    /// The stages of the current step, the first <see cref="_stageCount"/>.
    /// </summary>
    readonly WindWavesStage[] _stages = new WindWavesStage[3];

    /// <summary>
    /// The number of stages of the current step.
    /// </summary>
    int _stageCount;

    /// <summary>
    /// The tasks of the current step, and those completed.
    /// </summary>
    int _taskCount, _completedTaskCount;

    /// <summary>
    /// Whether a step has begun.
    /// </summary>
    bool _stepStarted;

    /// <summary>
    /// The stage <see cref="RunStep"/> runs on threads, and its task delegate.
    /// </summary>
    int _parallelStage;

    /// <summary>
    /// See <see cref="_parallelStage"/>.
    /// </summary>
    Action<int>? _runParallelTask;

    /// <summary>
    /// Begins a step with the settings set last (GetCPUSimulationStages): its stages, to run in order. The update of H0 is only there in
    /// the first step and after a change of the spectrum.
    /// </summary>
    public ReadOnlySpan<WindWavesStage> BeginStep()
    {
        bool updateH0 = PrepareStep();

        _stageCount = 0;
        _taskCount = 0;
        for (int kind = 0; kind < _firstTasks.Length; kind++)
        {
            if (kind == (int)WindWavesStageKind.UpdateH0 && !updateH0) continue;

            int taskCount = _firstTasks[kind][WindWavesParameters.CascadeCount];
            _stages[_stageCount++] = new WindWavesStage((WindWavesStageKind)kind, taskCount);
            _taskCount += taskCount;
        }

        Volatile.Write(ref _completedTaskCount, 0);
        _stepStarted = true;
        return _stages.AsSpan(0, _stageCount);
    }

    /// <summary>
    /// Runs task <paramref name="task"/> of stage <paramref name="stage"/> of the step begun last (RunCPUSimulationTask). Tasks can run
    /// concurrently with each other, but not with the other methods. A task needs up to 48 KB of stack.
    /// </summary>
    public WindWavesResult RunTask(int stage, int task)
    {
        if ((uint)stage >= (uint)_stageCount || (uint)task >= (uint)_stages[stage].TaskCount) return WindWavesResult.InvalidArgument;

        WindWavesStageKind kind = _stages[stage].Kind;
        int[] firstTasks = _firstTasks[(int)kind];
        int cascadeNumber = 0;
        while (task >= firstTasks[cascadeNumber + 1])
            cascadeNumber++;

        RunCascadeTask(kind, _cascades[cascadeNumber], task - firstTasks[cascadeNumber]);

        // Publishes the results of the task to the thread that checks the count
        Interlocked.Increment(ref _completedTaskCount);
        return WindWavesResult.Success;
    }

    /// <summary>
    /// Begins a step and runs all its tasks, on this thread or, with <paramref name="parallel"/>, on the thread pool.
    /// </summary>
    public void RunStep(bool parallel = false)
    {
        ReadOnlySpan<WindWavesStage> stages = BeginStep();
        for (int stage = 0; stage < stages.Length; stage++)
        {
            if (parallel)
            {
                _parallelStage = stage;
                Parallel.For(0, stages[stage].TaskCount, _runParallelTask ??= RunParallelTask);
                continue;
            }

            for (int task = 0; task < stages[stage].TaskCount; task++)
                RunTask(stage, task);
        }
    }

    /// <summary>
    /// Whether all the tasks of the step begun last have run.
    /// </summary>
    public bool IsStepComplete => _stepStarted && Volatile.Read(ref _completedTaskCount) == _taskCount;

    /// <summary>
    /// The task layout: per stage kind, the tasks of each cascade one after the other.
    /// </summary>
    void InitTasks()
    {
        for (int kind = 0; kind < _firstTasks.Length; kind++)
            _firstTasks[kind] = new int[WindWavesParameters.CascadeCount + 1];

        for (int cascade = 0; cascade < _cascades.Length; cascade++)
        {
            int n = _cascades[cascade].Resolution;
            int halfN = n / 2;
            AddTasks(WindWavesStageKind.UpdateH0, cascade, (n + 1 + H0RowsPerTask - 1) / H0RowsPerTask);
            AddTasks(WindWavesStageKind.UpdateHtAndRows, cascade, (halfN + 1 + RowsPerTask - 1) / RowsPerTask);
            AddTasks(WindWavesStageKind.ColumnsAndDisplacements, cascade, (n + ColumnsPerTask - 1) / ColumnsPerTask);
        }
    }

    /// <summary>
    /// Gives cascade <paramref name="cascade"/> <paramref name="count"/> tasks in the stages of <paramref name="kind"/>, after the previous
    /// cascades'.
    /// </summary>
    void AddTasks(WindWavesStageKind kind, int cascade, int count)
    {
        int[] firstTasks = _firstTasks[(int)kind];
        firstTasks[cascade + 1] = firstTasks[cascade] + count;
    }

    /// <summary>
    /// Task <paramref name="cascadeTask"/> of a cascade in a stage of <paramref name="kind"/>.
    /// </summary>
    void RunCascadeTask(WindWavesStageKind kind, WindWavesCascade cascade, int cascadeTask)
    {
        int n = cascade.Resolution;
        switch (kind)
        {
            case WindWavesStageKind.UpdateH0:
                int h0Row = cascadeTask * H0RowsPerTask;
                cascade.UpdateH0(h0Row, Math.Min(h0Row + H0RowsPerTask, n + 1));
                break;

            case WindWavesStageKind.UpdateHtAndRows:
                int row = cascadeTask * RowsPerTask;
                cascade.UpdateHtAndRows(_time, row, Math.Min(row + RowsPerTask, (n / 2) + 1));
                break;

            default:
                int column = cascadeTask * ColumnsPerTask;
                cascade.UpdateColumns(column, Math.Min(column + ColumnsPerTask, n));
                break;
        }
    }

    /// <summary>
    /// A task of <see cref="_parallelStage"/>, for Parallel.For.
    /// </summary>
    void RunParallelTask(int task)
    {
        RunTask(_parallelStage, task);
    }

    #endregion

    #region Results

    /// <summary>
    /// The displacement texels of cascade <paramref name="cascade"/> after the step (GetSimulationUploads): its resolution squared
    /// RGBA16_SFLOAT texels row after row (x, y lateral, z height in metres, w 0), to upload into its texture as they are.
    /// <see cref="WindWavesResult.NotReady"/> while tasks of the step haven't run. The data stays valid until the next step begins.
    /// </summary>
    public WindWavesResult GetDisplacements(int cascade, out ReadOnlySpan<ushort> texels)
    {
        texels = default;
        if ((uint)cascade >= (uint)_cascades.Length) return WindWavesResult.InvalidArgument;
        if (!IsStepComplete) return WindWavesResult.NotReady;

        texels = _cascades[cascade].Displacements;
        return WindWavesResult.Success;
    }

    /// <summary>
    /// Reads the water surface at world positions in metres, from the results of the last step (QueryDisplacements): for each position, xyz
    /// the displacement of the surface point found above it and w its remaining horizontal distance to the position, with
    /// <paramref name="iterations"/> steps of the search for the point (0: the displacement of the point at the position itself; 4 is
    /// enough for typical choppiness). The same as the GPU readbacks with as many iterations, except that the CPU interpolates the
    /// cascades exactly. Queries can run concurrently with each other, but not with the tasks or the other methods.
    /// </summary>
    public WindWavesResult QueryDisplacements(ReadOnlySpan<Vector2> positions, Span<Vector4> results, int iterations)
    {
        if (results.Length < positions.Length || iterations < 0) return WindWavesResult.InvalidArgument;
        if (_validate && !AllFinite(positions)) return WindWavesResult.InvalidArgument;
        if (!IsStepComplete) return WindWavesResult.NotReady;

        WindWavesQuery.Query(_cascades, _sampling, positions, results, iterations);
        return WindWavesResult.Success;
    }

    /// <summary>
    /// <see cref="QueryDisplacements(ReadOnlySpan{Vector2}, Span{Vector4}, int)"/> over <paramref name="texels"/>, a copy of each cascade's
    /// <see cref="GetDisplacements"/> from an earlier step, so it may run while a later step's tasks do (not with the other methods).
    /// </summary>
    public WindWavesResult QueryDisplacements(ushort[][] texels, ReadOnlySpan<Vector2> positions, Span<Vector4> results, int iterations)
    {
        if (results.Length < positions.Length || iterations < 0 || texels.Length != _cascades.Length) return WindWavesResult.InvalidArgument;
        if (_validate && !AllFinite(positions)) return WindWavesResult.InvalidArgument;

        WindWavesQuery.Query(_cascades, _sampling, positions, results, iterations, texels);
        return WindWavesResult.Success;
    }

    /// <summary>
    /// Band-scaled displacement (metres) over <paramref name="position"/> using <paramref name="texels"/> from an earlier step, matching the
    /// vertex stage's separate swell/chop scales and shoreline lateral clamp (<see cref="WindWavesQuery.QueryScaled"/>).
    /// </summary>
    public Vector3 QueryScaledDisplacement(ushort[][] texels, Vector2 position, float swellScale, float chopScale, float maxShift, int swellCascades) =>
        QueryScaledDisplacement(texels, position, swellScale, chopScale, maxShift, swellCascades, out _);

    /// <summary>
    /// <see cref="QueryScaledDisplacement(ushort[][], Vector2, float, float, float, int)"/> also returning the converged undisplaced point
    /// <paramref name="undisplaced"/> (metres).
    /// </summary>
    public Vector3 QueryScaledDisplacement(ushort[][] texels, Vector2 position, float swellScale, float chopScale, float maxShift, int swellCascades,
        out Vector2 undisplaced)
    {
        undisplaced = position;
        if (texels.Length != _cascades.Length) return Vector3.Zero;

        return WindWavesQuery.QueryScaled(_cascades, _sampling, texels, position, swellScale, chopScale, maxShift, swellCascades, out undisplaced);
    }

    /// <summary>
    /// Band-scaled displacement (metres) directly at an undisplaced point (<paramref name="px"/>, <paramref name="py"/>) with no fixed-point search,
    /// for central-difference Jacobian queries.
    /// </summary>
    public Vector3 SampleScaledDisplacement(ushort[][] texels, float px, float py, float swellScale, float chopScale, float maxShift, int swellCascades)
    {
        if (texels.Length != _cascades.Length) return Vector3.Zero;

        return WindWavesQuery.ScaledDisplacement(_cascades, texels, _sampling, px, py, swellScale, chopScale, maxShift, swellCascades);
    }

    /// <summary>
    /// Whether every coordinate of <paramref name="positions"/> is finite.
    /// </summary>
    static bool AllFinite(ReadOnlySpan<Vector2> positions)
    {
        foreach (Vector2 position in positions)
        {
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y)) return false;
        }

        return true;
    }

    #endregion
}
