using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Water.WindWaves;
using InternalFormat = Meitou.Game.Rendering.Gpu.InternalFormat;

namespace Meitou.Game.Rendering.Water;

/// <summary>
/// The push constants of both foam kernels (std430, 96 bytes): WaveWorks' foam constants (<see cref="WindWavesFoamConstants"/>), one
/// component per cascade.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
struct WindWaveFoamPush
{
    /// <summary>
    /// g_texelsPerMeter.
    /// </summary>
    public Vector4 TexelsPerMetre;

    /// <summary>
    /// g_foamTemporalDissipation: the energy left after the step.
    /// </summary>
    public Vector4 Retention;

    /// <summary>
    /// g_foamSpatialDissipation: the blur's offset in UV.
    /// </summary>
    public Vector4 Spread;

    /// <summary>
    /// g_foamGenerationThreshold.
    /// </summary>
    public Vector4 Threshold;

    /// <summary>
    /// g_foamGenerationAmount: the energy injected in the step.
    /// </summary>
    public Vector4 Amount;

    /// <summary>
    /// Padding to 96 bytes.
    /// </summary>
    public Vector4 Pad;
}

/// <summary>
/// The Meitou water's open waves (docs/render-water.md "Surface and waves"): NVIDIA WaveWorks' wind waves, simulated on the CPU
/// (<see cref="WindWavesSimulation"/>, four cascades) once per change of the game clock, and its foam passes on the GPU. Each step uploads the
/// cascades' displacements into <see cref="Displacement"/> (read by the vertex stage) and runs two compute kernels ported from WaveWorks' HLSL
/// (blur the foam and take the gradients and the fold; inject and blur the foam), which keep the foam energy from step to step and write
/// <see cref="Surface"/> (read by the fragment stage, one read per cascade). Nothing runs while the clock stands still (a paused game). Recorded
/// into the frame's pre-frame commands; render thread only.
/// </summary>
sealed class WindWaveMaps : IDisposable
{
    #region Simulation

    /// <summary>
    /// The largest cascade's tile (metres); the others are smaller by <see cref="WindWavesParameters.CascadeScale"/> each (1000, 191, 36.6 and
    /// 6.99 m). WaveWorks' own period: its Beaufort table's foam settings hold only there (at 250 m the foam covered half the sea at 4.3 m/s
    /// and a twentieth at 9.3).
    /// </summary>
    public const float Period = 1000;

    /// <summary>
    /// How fast the sea follows the weather's wind, per game second: its speed (m/s) and its heading (radians). The weather's wind moves in
    /// steps (a region's update, the camera crossing into another region); the sea takes about a minute from calm to the strongest wind.
    /// </summary>
    const float SeaSpeedRate = 0.25f, SeaTurnRate = 0.03f;

    /// <summary>
    /// How far the sea's wind moves (m/s, radians) before the spectrum is computed again: steps too small to see, so the waves change without
    /// a jump, and at <see cref="SeaSpeedRate"/> a new spectrum every twelfth step at most.
    /// </summary>
    const float SpectrumSpeedStep = 0.1f, SpectrumTurnStep = 0.01f;

    /// <summary>
    /// The strongest wind the sea is made for (m/s): Beaufort force 6, a significant height of about 3 m. The weather's wind goes to 20 m/s,
    /// which over the 1000 m period gives a storm's 6 m sea; the game has no storms.
    /// </summary>
    public const float MaxSeaWind = 12.3f;

    /// <summary>
    /// The calmest wind the spectrum is made for (m/s): below it the water would be a mirror.
    /// </summary>
    const float MinWind = 1.5f;

    /// <summary>
    /// How the significant height grows with the wind over WaveWorks' table: as its power 1.46. **Observed** (the port on the CPU, one step
    /// at each half force over the 1000 m period): 3.0 m at force 6 (12.3 m/s), 7.1 m at 9 (22.6), 16.9 m at 12 (40).
    /// </summary>
    const float HeightPerWind = 1.46f;

    /// <summary>
    /// The sea's wind over the weather's (<see cref="WaveSet.SeaScale"/>): the wind that makes its waves that much higher, so their lengths
    /// and periods grow with them as a rougher sea's do (0 for still water: <see cref="SetSpectrumWind"/> takes the amplitude to 0).
    /// </summary>
    static float WindScale => MathF.Pow(WaveSet.SeaScale, 1 / HeightPerWind);

    /// <summary>
    /// Fetch (m): the open water the wind has blown over. Kenshi's seas are lakes; 30 km gives a moderate sea.
    /// </summary>
    const float Fetch = 30000;

    /// <summary>
    /// The default wave resolution (<c>--water-waves</c>): WaveWorks' High, 256² per cascade.
    /// </summary>
    public const int DefaultSize = 256;

    /// <summary>
    /// The longest the sea follows the wind for in one update (game seconds): a jump of the clock is not a storm arriving at once.
    /// </summary>
    const float FollowSeconds = 1;

    /// <summary>
    /// World units per metre.
    /// </summary>
    const float UnitsPerMetre = 10;

    /// <summary>
    /// The CPU simulation.
    /// </summary>
    readonly WindWavesSimulation _simulation;

    /// <summary>
    /// Runs a step's tasks on the thread pool.
    /// </summary>
    readonly WindWaveSteps _steps = new();

    /// <summary>
    /// The displacement texels of the step shown, per cascade: a copy, read by the upload and by <see cref="HeightAt"/> while the next step
    /// is simulated.
    /// </summary>
    ushort[][] _shown;

    /// <summary>
    /// The arrays the step being simulated leaves its texels in, swapped with <see cref="_shown"/> when it is shown.
    /// </summary>
    ushort[][] _next;

    /// <summary>
    /// A step was started and is not shown yet, the constants of its GPU passes, and whether <see cref="SignificantHeight"/> is measured on it.
    /// </summary>
    bool _stepping;

    /// <summary>
    /// See <see cref="_stepping"/>.
    /// </summary>
    WindWavesDispatchConstants _steppingConstants;

    /// <summary>
    /// See <see cref="_stepping"/>.
    /// </summary>
    bool _steppingMeasures;

    /// <summary>
    /// See <see cref="_stepping"/>.
    /// </summary>
    float _steppingScale = 1;

    /// <summary>
    /// The settings of the next step: everything but the time and the wind is fixed.
    /// </summary>
    WindWavesSettings _settings;

    /// <summary>
    /// The wind the spectrum was made for (direction it blows to, m/s); a speed below 0 before the first <see cref="Update"/>.
    /// </summary>
    Vector2 _windDirection;

    /// <summary>
    /// See <see cref="_windDirection"/>.
    /// </summary>
    float _windSpeed = -1;

    /// <summary>
    /// The way the waves shown travel (world x and z): the wind they were made for (<see cref="Update"/>).
    /// </summary>
    public Vector2 Heading => _windDirection;

    /// <summary>
    /// The sea's wind: the weather's, followed at <see cref="SeaSpeedRate"/> and <see cref="SeaTurnRate"/>.
    /// </summary>
    Vector2 _seaDirection;

    /// <summary>
    /// See <see cref="_seaDirection"/>.
    /// </summary>
    float _seaSpeed;

    /// <summary>
    /// The <see cref="WaveSet.SeaScale"/> that <see cref="_seaSpeed"/> was last updated for.
    /// </summary>
    float _seaScale = 1;

    /// <summary>
    /// The <see cref="WaveSet.SeaScale"/> of the step shown on the GPU, so coastal damping stays in sync with the wave maps.
    /// </summary>
    public float ShownScale { get; private set; } = 1;

    /// <summary>
    /// The spectrum changed since <see cref="SignificantHeight"/> was measured.
    /// </summary>
    bool _heightStale = true;

    /// <summary>
    /// The game clock (seconds).
    /// </summary>
    double _seconds;

    /// <summary>
    /// The clock of the last step (null: none since the maps were made).
    /// </summary>
    double? _lastStep;

    /// <summary>
    /// The whitecaps threshold of the settings (<see cref="WindWavesOutputDetails.FoamWhitecapsThreshold"/>).
    /// </summary>
    float _whitecaps;

    /// <summary>
    /// Texels along a cascade's side: 256 (WaveWorks' High) for a wave resolution of 256, else 128 (Normal).
    /// </summary>
    public int Size { get; }

    /// <summary>
    /// The horizontal displacement's scale (WaveWorks' lateral multiplier: 1 sharp crests, 0 plain heights).
    /// </summary>
    public float Choppiness { get; set; } = 1.0f;

    /// <summary>
    /// The significant wave height of the spectrum shown (units): 4 √(the heights' variance over the cascades' tiles); 0 before the first step.
    /// </summary>
    public float SignificantHeight { get; private set; }

    /// <summary>
    /// The cascades that hold the sea's long waves, the swell that runs in to the shore: the first <see cref="SwellCascades"/>; the rest are
    /// the short chop the wind makes where it blows.
    /// </summary>
    public const int SwellCascades = 2;

    /// <summary>
    /// The significant heights (units) of the long waves (the first <see cref="SwellCascades"/> cascades) and of the chop (the rest), as
    /// <see cref="SignificantHeight"/> is of all.
    /// </summary>
    public (float Swell, float Chop) BandHeights { get; private set; }

    /// <summary>
    /// The height of the last step's surface over the world point (<paramref name="x"/>, <paramref name="z"/>), in units above the still water:
    /// the point of the surface the waves' sideways motion brought there (four steps of the search). 0 before the first step. On the thread
    /// that records the steps.
    /// </summary>
    public float HeightAt(float x, float z) => HeightAt(x, z, 1, 1, float.PositiveInfinity);

    /// <summary>
    /// The height of the last step's surface over the world point (<paramref name="x"/>, <paramref name="z"/>), in units above still water,
    /// with the vertex stage's separate swell/chop scales and shoreline lateral clamp <paramref name="maxShift"/> (units). 0 before the first
    /// step. On the thread that records the steps.
    /// </summary>
    public float HeightAt(float x, float z, float swellScale, float chopScale, float maxShift)
    {
        if (!Ready || (swellScale <= 0 && chopScale <= 0)) return 0;

        float shiftMetres = float.IsFinite(maxShift) ? maxShift / UnitsPerMetre : float.PositiveInfinity;
        var d = _simulation.QueryScaledDisplacement(_shown, new Vector2(x, z) / UnitsPerMetre, swellScale, chopScale, shiftMetres, SwellCascades);
        return d.Z * UnitsPerMetre;
    }

    /// <summary>
    /// Half the span the fold is measured over (metres): crests of a metre and more count, the finest cascade's ripples average out.
    /// </summary>
    const float FoldStep = 0.25f;

    /// <summary>
    /// The last step's surface over the world point (<paramref name="x"/>, <paramref name="z"/>), its displacement scaled by
    /// <paramref name="scale"/>, all in units: its height above the still water (<see cref="HeightAt"/>), how far it is carried sideways
    /// (world x and z) and how far it folds there: 1 − the Jacobian of the sideways displacement at the undisplaced point the search finds
    /// (central differences over <see cref="FoldStep"/>), 0 on a flat or gently sloping sea, rising as a crest sharpens, 1 where the surface
    /// folds over. All 0 before the first step. On the thread that records the steps.
    /// </summary>
    public (float Lift, float Fold, Vector2 Drift) SampleAt(float x, float z, float scale) =>
        SampleAt(x, z, scale, scale, float.PositiveInfinity);

    /// <summary>
    /// The last step's surface over the world point (<paramref name="x"/>, <paramref name="z"/>), with the vertex stage's separate swell/chop
    /// scales and shoreline lateral clamp <paramref name="maxShift"/> (units): height (<see cref="HeightAt(float, float, float, float, float)"/>),
    /// fold (1 − Jacobian over <see cref="FoldStep"/>) and sideways drift (units). All 0 before the first step.
    /// </summary>
    public (float Lift, float Fold, Vector2 Drift) SampleAt(float x, float z, float swellScale, float chopScale, float maxShift)
    {
        if (!Ready || (swellScale <= 0 && chopScale <= 0)) return default;

        float shiftMetres = float.IsFinite(maxShift) ? maxShift / UnitsPerMetre : float.PositiveInfinity;
        var found = _simulation.QueryScaledDisplacement(_shown, new Vector2(x, z) / UnitsPerMetre, swellScale, chopScale, shiftMetres,
            SwellCascades, out var under);

        var xp = _simulation.SampleScaledDisplacement(_shown, under.X + FoldStep, under.Y, swellScale, chopScale, shiftMetres, SwellCascades);
        var xm = _simulation.SampleScaledDisplacement(_shown, under.X - FoldStep, under.Y, swellScale, chopScale, shiftMetres, SwellCascades);
        var yp = _simulation.SampleScaledDisplacement(_shown, under.X, under.Y + FoldStep, swellScale, chopScale, shiftMetres, SwellCascades);
        var ym = _simulation.SampleScaledDisplacement(_shown, under.X, under.Y - FoldStep, swellScale, chopScale, shiftMetres, SwellCascades);

        float inv = 1 / (2 * FoldStep);
        float xx = (xp.X - xm.X) * inv;
        float yx = (xp.Y - xm.Y) * inv;
        float xy = (yp.X - ym.X) * inv;
        float yy = (yp.Y - ym.Y) * inv;
        float fold = 1 - ((1 + xx) * (1 + yy) - xy * yx);

        return (found.Z * UnitsPerMetre, fold, new Vector2(found.X, found.Y) * UnitsPerMetre);
    }

    /// <summary>
    /// The steps simulated so far (a paused game makes none), and the time they took on the thread pool (stopwatch ticks).
    /// </summary>
    public long Steps { get; private set; }

    /// <summary>
    /// See <see cref="Steps"/>.
    /// </summary>
    public long StepTicks => _steps.Ticks;

    /// <summary>
    /// The maps hold a step: before that they are undefined and the water must stay flat.
    /// </summary>
    public bool Ready { get; private set; }

    /// <summary>
    /// The water shaders' <c>uOcean</c>: the largest tile (units), the ratio of one cascade's tile to the next, WaveWorks' whitecaps threshold
    /// for the fold, and the texels along a side (0 while not <see cref="Ready"/>).
    /// </summary>
    public Vector4 Uniform => new(Period * UnitsPerMetre, WindWavesParameters.CascadeScale, _whitecaps, Ready ? Size : 0);

    /// <summary>
    /// The simulation for the wave resolution <paramref name="size"/> (128 or 256) and its GPU kernels; the textures come with the first
    /// <see cref="Record"/>.
    /// </summary>
    public WindWaveMaps(IGpuContext ctx, int size)
    {
        var quality = size >= 256 ? WindWavesQuality.High : WindWavesQuality.Normal;
        _simulation = new WindWavesSimulation(quality, validate: false);
        Size = WindWavesParameters.Resolution(quality);
        _texels = (ulong)Size * (ulong)Size;
        _settings = InitialSettings(quality);
        _shown = TexelCopies();
        _next = TexelCopies();
        _ctx = ctx;
        _gradientsKernel = ctx.Shaders.Compute(Kernel(GradientsSource, Size), "wind waves gradients");
        _foamKernel = ctx.Shaders.Compute(Kernel(FoamSource, Size), "wind waves foam");
        _gradientsPipe = ctx.Pipelines.Get(new ComputePipelineDesc(_gradientsKernel, "wind waves gradients"));
        _foamPipe = ctx.Pipelines.Get(new ComputePipelineDesc(_foamKernel, "wind waves foam"));
        _sampler = ctx.Samplers.Get(new SamplerDesc(TextureMinFilter.LinearMipmapLinear, TextureMagFilter.Linear, true,
            TextureWrapMode.Repeat, TextureWrapMode.Repeat, TextureWrapMode.Repeat, false, DepthFunction.Always, false, false, 8, 0));
    }

    /// <summary>
    /// Arrays for a copy of every cascade's displacement texels (four halves a texel).
    /// </summary>
    ushort[][] TexelCopies()
    {
        var copies = new ushort[Cascades][];
        for (int c = 0; c < Cascades; c++)
            copies[c] = new ushort[4 * _simulation.CascadeResolution(c) * _simulation.CascadeResolution(c)];

        return copies;
    }

    /// <summary>
    /// The settings besides the time and the wind: the period, no swell, no UV warping (the water's shaders do not warp) and no readbacks. The
    /// wind is given as a Beaufort force (<see cref="Beaufort"/>), so the base spectrum's fetch, peaking and amplitude, the choppiness and the
    /// foam come from WaveWorks' table for that force; the values set here for those only stand in, but the amplitude scales the table's
    /// (<see cref="SetSpectrumWind"/>).
    /// </summary>
    static WindWavesSettings InitialSettings(WindWavesQuality quality)
    {
        var spectrum = new SpectrumSettings
        {
            WindDirection = Vector2.UnitX,
            WindSpeed = MinWind,
            WindDistance = Fetch / 1000,
            WindDependency = 1,
            SpectrumPeaking = 3.3f,
            AmplitudeMultiplier = 1,
        };
        var swell = spectrum with { WindDirection = Vector2.UnitY, WindDistance = 520, SpectrumPeaking = 10, AmplitudeMultiplier = 0 };
        var foam = new FoamSettings
        {
            WhitecapsThreshold = 0.5f,
            GenerationThreshold = 0.37f,
            GenerationRate = 6,
            SpreadSpeed = 2.34f,
            RetentionPerSecond = 0.47f,
        };

        return new WindWavesSettings
        {
            BaseSpectrum = spectrum,
            SwellSpectrum = swell,
            Foam = foam,
            Quality = quality,
            UseBeaufortScale = true,
            SimulationPeriod = Period,
            LateralMultiplier = 1,
        };
    }

    /// <summary>
    /// Takes the game clock and the weather's wind (direction it blows to, speed in units per second). The sea's wind follows it at a limited
    /// rate (<see cref="Follow"/>), and the spectrum follows the sea's wind in steps too small to see; the first call takes the wind as it is.
    /// </summary>
    public void Update(double gameHours, Vector2 windDirection, float windSpeed)
    {
        double seconds = gameHours * WaveSet.SecondsPerGameHour;
        float elapsed = (float)Math.Clamp(seconds - _seconds, 0, FollowSeconds);
        _seconds = seconds;
        var direction = windDirection.LengthSquared() > 1e-8f ? Vector2.Normalize(windDirection) : Vector2.UnitX;
        float scale = WaveSet.SeaScale;
        float wind = Math.Clamp(windSpeed / UnitsPerMetre, MinWind, MaxSeaWind) * WindScale;
        bool scaleChanged = _windSpeed >= 0 && scale != _seaScale;
        if (_windSpeed < 0) (_seaDirection, _seaSpeed, _seaScale) = (direction, wind, scale);
        else if (scaleChanged) (_seaSpeed, _seaScale) = (wind, scale);
        else Follow(direction, wind, elapsed);

        if (_windSpeed >= 0 && !scaleChanged && !WindMoved(_seaDirection, _seaSpeed)) return;

        (_windDirection, _windSpeed) = (_seaDirection, _seaSpeed);
        // WaveWorks moves each wave as H0(k) exp(i omega t) under a transform with a positive exponent, so against its k, and its spectrum
        // keeps the k along its wind: given the weather's wind (the way it blows, as the clouds drift and the wind generators face against it,
        // docs/game/buildings-production.md "Rotating parts"), the sea ran upwind. **Observed** (the open sea, heights along the wind
        // cross-correlated 0.3 s apart): the crests moved 3.3 m/s against the weather's wind.
        _settings.BaseSpectrum.WindDirection = -_seaDirection;
        SetSpectrumWind(_seaSpeed);
        _heightStale = true;
    }

    /// <summary>
    /// The spectrum for the sea's wind <paramref name="wind"/> (m/s): the table's force for it, and past the table's ends (the strongest,
    /// force 12, and <see cref="MinWind"/>) the amplitude that height would take (<see cref="HeightPerWind"/>).
    /// </summary>
    void SetSpectrumWind(float wind)
    {
        float simulated = Math.Clamp(wind, MinWind, BeaufortPresets.WindSpeed[^1]);
        _settings.BaseSpectrum.WindSpeed = Beaufort(simulated);
        _settings.BaseSpectrum.AmplitudeMultiplier = MathF.Pow(wind / simulated, HeightPerWind);
    }

    /// <summary>
    /// Moves the sea's wind towards the weather's over <paramref name="elapsed"/> game seconds: the speed by <see cref="SeaSpeedRate"/>, the
    /// heading the shorter way round by <see cref="SeaTurnRate"/> (the speed's rate raised with <see cref="WindScale"/>, so a rougher sea
    /// builds in the same time; never lowered, so a calmer one, still water too, settles at the weather's rate).
    /// </summary>
    void Follow(Vector2 direction, float wind, float elapsed)
    {
        float rate = SeaSpeedRate * MathF.Max(WindScale, 1) * elapsed;
        _seaSpeed += Math.Clamp(wind - _seaSpeed, -rate, rate);

        float cross = _seaDirection.X * direction.Y - _seaDirection.Y * direction.X;
        float angle = MathF.Atan2(cross, Vector2.Dot(_seaDirection, direction));
        float turn = Math.Clamp(angle, -SeaTurnRate * elapsed, SeaTurnRate * elapsed);
        (float sin, float cos) = MathF.SinCos(turn);
        _seaDirection = Vector2.Normalize(new Vector2(_seaDirection.X * cos - _seaDirection.Y * sin, _seaDirection.X * sin + _seaDirection.Y * cos));
    }

    /// <summary>
    /// The Beaufort force (with its fraction) of a wind in metres a second, by the speeds of WaveWorks' table; past its last entry, that entry.
    /// </summary>
    static float Beaufort(float wind)
    {
        var speeds = BeaufortPresets.WindSpeed;
        int last = speeds.Length - 1;
        if (wind <= speeds[0]) return 0;

        for (int i = 0; i < last; i++)
        {
            if (wind < speeds[i + 1]) return i + (wind - speeds[i]) / (speeds[i + 1] - speeds[i]);
        }

        return last;
    }

    /// <summary>
    /// Whether the wind has turned or changed a step from the one the spectrum was made for, or has died (still water: a step short of it
    /// would leave a faint sea).
    /// </summary>
    bool WindMoved(Vector2 direction, float wind)
    {
        float turn = MathF.Acos(Math.Clamp(Vector2.Dot(direction, _windDirection), -1, 1));
        return turn > SpectrumTurnStep || MathF.Abs(wind - _windSpeed) > SpectrumSpeedStep || (wind == 0 && _windSpeed != 0);
    }

    /// <summary>
    /// Starts a step at the game clock on the thread pool (a new spectrum first, when the wind moved), the foam's time step the game seconds
    /// since the last one (at most 1; 0 for the first). The render thread does not wait for it: <see cref="Show"/> takes it when it is done.
    /// </summary>
    void Begin()
    {
        _settings.GlobalTime = _seconds;
        _settings.ElapsedTime = _lastStep is { } last ? (float)Math.Clamp(_seconds - last, 0, 1) : 0;
        _settings.LateralMultiplier = Choppiness;
        _lastStep = _seconds;
        _simulation.SetSettings(_settings);
        _whitecaps = _simulation.GetOutputDetails().FoamWhitecapsThreshold;
        _steppingConstants = _simulation.GetDispatchConstants();
        _steppingMeasures = _heightStale;
        _steppingScale = _seaScale;
        _heightStale = false;

        _steps.Start(_simulation, _next);
        _stepping = true;
        Steps++;
    }

    /// <summary>
    /// Takes the step started last, waiting for it when it is still running: its texels become the ones shown and queried, and its passes are
    /// recorded.
    /// </summary>
    void Show()
    {
        _steps.Wait();
        (_shown, _next) = (_next, _shown);
        _stepping = false;
        if (_steppingMeasures) SignificantHeight = MeasureHeight();
        ShownScale = _steppingScale;

        RecordPasses(_ctx.Frame.PreFrame, _steppingConstants);
        Ready = true;
    }

    /// <summary>
    /// The significant wave height of the last step (units): the cascades keep apart bands of wave numbers, so their heights' variances over
    /// their whole tiles add up to the surface's (Parseval: the same at every time).
    /// </summary>
    float MeasureHeight()
    {
        double variance = 0, swell = 0;
        for (int c = 0; c < WindWavesParameters.CascadeCount; c++)
        {
            ushort[] texels = _shown[c];
            double sum = 0, squares = 0;
            for (int i = 2; i < texels.Length; i += 4)
            {
                double z = WindWavesMath.HalfToFloat(texels[i]);
                sum += z;
                squares += z * z;
            }

            double n = texels.Length / 4;
            variance += squares / n - (sum / n) * (sum / n);
            if (c == SwellCascades - 1) swell = variance;
        }

        BandHeights = ((float)(4 * Math.Sqrt(Math.Max(swell, 0)) * UnitsPerMetre),
            (float)(4 * Math.Sqrt(Math.Max(variance - swell, 0)) * UnitsPerMetre));

        return (float)(4 * Math.Sqrt(Math.Max(variance, 0)) * UnitsPerMetre);
    }

    #endregion

    #region GPU

    /// <summary>
    /// What both kernels share: the push block, the texel index of a cascade's (x, y) (wrapping) and the foam along one axis at a fractional
    /// texel position, linearly filtered and wrapping (the original samples it bilinearly at the texel's centre plus an offset along x or y).
    /// </summary>
    const string Common = """
        layout(local_size_x = 16, local_size_y = 16) in;
        layout(push_constant) uniform Push { vec4 texelsPerMetre; vec4 retention; vec4 spread; vec4 threshold; vec4 amount; vec4 pad; } pc;
        uint at(uint c, uint x, uint y) { return (c * N + (y & (N - 1u))) * N + (x & (N - 1u)); }
        // The texel position t (in texels, its centre at a whole number) of a row (along x) or a column (along y), filtered between its two texels.
        float lerpAt(float t, out uint a, out uint b)
        {
            float f = floor(t);
            a = uint(int(f) + int(N));
            b = a + 1u;
            return t - f;
        }

        """;

    /// <summary>
    /// WindWaves_BlurFoamAndCalculateGradientsAndMoments (WaveWorks, MIT; THIRD_PARTY_NOTICES.md), without the moments: per texel the height's
    /// gradient over the stretch of the lateral displacement (the mean of both sides), the fold J of the displacement taken over two texels, and
    /// the last step's foam energy blurred along y and decayed. Displacements in metres, scaled to texels.
    /// </summary>
    const string GradientsSource = """
        layout(std430, set = 0, binding = 0) readonly buffer Displacements { uvec2 displacements[]; };   // halves x, y lateral, z height, 0
        layout(std430, set = 0, binding = 1) readonly buffer Foam { float foam[]; };
        layout(std430, set = 0, binding = 2) writeonly buffer Gradients { vec4 gradients[]; };       // gradient x, y, J, the foam blurred along y
        vec3 displacement(uint c, uint x, uint y)
        {
            uvec2 t = displacements[at(c, x, y)];
            return vec3(unpackHalf2x16(t.x), unpackHalf2x16(t.y).x) * pc.texelsPerMetre[c];
        }
        float foamAlongY(uint c, uint x, float y)
        {
            uint a, b;
            float f = lerpAt(y, a, b);
            return mix(foam[at(c, x, a)], foam[at(c, x, b)], f);
        }
        void main()
        {
            uvec3 id = gl_GlobalInvocationID;
            uint c = id.z, x = id.x, y = id.y;
            vec3 centre = displacement(c, x, y), left = displacement(c, x + N - 1u, y), right = displacement(c, x + 1u, y);
            vec3 back = displacement(c, x, y + N - 1u), front = displacement(c, x, y + 1u);
            // The gradient calculation takes the lateral displacements into account.
            float gradientLeft = -(centre.z - left.z) / max(0.1, centre.x - left.x + 1.0);
            float gradientRight = -(right.z - centre.z) / max(0.1, right.x - centre.x + 1.0);
            float gradientFront = -(front.z - centre.z) / max(0.1, front.y - centre.y + 1.0);
            float gradientBack = -(centre.z - back.z) / max(0.1, centre.y - back.y + 1.0);
            vec2 gradient = vec2(gradientLeft + gradientRight, gradientFront + gradientBack) / 2.0;
            vec2 dx = right.xy - left.xy, dy = front.xy - back.xy;
            float j = (1.0 + dx.x) * (1.0 + dy.y) - dx.y * dy.x;
            float s = pc.spread[c] * float(N);
            float energy = foamAlongY(c, x, float(y) - 2.0 * s) + foamAlongY(c, x, float(y) - s) + foamAlongY(c, x, float(y) + s)
                + foamAlongY(c, x, float(y) + 2.0 * s);
            gradients[at(c, x, y)] = vec4(gradient, j, energy * 0.25 * pc.retention[c]);
        }
        """;

    /// <summary>
    /// WindWaves_InjectAndBlurFoam (WaveWorks, MIT; THIRD_PARTY_NOTICES.md): the foam blurred along x, plus the energy injected where the surface
    /// folds past the generation threshold, at most 1. Writes it for the next step and, with the gradient and the fold, the surface's texel.
    /// </summary>
    const string FoamSource = """
        layout(std430, set = 0, binding = 1) writeonly buffer Foam { float foam[]; };
        layout(std430, set = 0, binding = 2) readonly buffer Gradients { vec4 gradients[]; };
        layout(std430, set = 0, binding = 3) writeonly buffer Surface { uvec2 surface[]; };   // halves: gradient x, y, foam energy, J
        float blurredAlongX(uint c, float x, uint y)
        {
            uint a, b;
            float f = lerpAt(x, a, b);
            return mix(gradients[at(c, a, y)].w, gradients[at(c, b, y)].w, f);
        }
        void main()
        {
            uvec3 id = gl_GlobalInvocationID;
            uint c = id.z, x = id.x, y = id.y, i = at(c, x, y);
            float s = pc.spread[c] * float(N);
            float energy = (blurredAlongX(c, float(x) - 2.0 * s, y) + blurredAlongX(c, float(x) - s, y) + blurredAlongX(c, float(x) + s, y)
                + blurredAlongX(c, float(x) + 2.0 * s, y)) * 0.25;
            vec4 g = gradients[i];
            energy += max(0.0, 1.0 - max(0.0, g.z) - pc.threshold[c]) * pc.amount[c];
            energy = min(1.0, energy);
            foam[i] = energy;
            surface[i] = uvec2(packHalf2x16(g.xy), packHalf2x16(vec2(energy, g.z)));
        }
        """;

    /// <summary>
    /// The cascades.
    /// </summary>
    const int Cascades = WindWavesParameters.CascadeCount;

    /// <summary>
    /// The context the buffers, textures and passes go through.
    /// </summary>
    readonly IGpuContext _ctx;

    /// <summary>
    /// The two kernels.
    /// </summary>
    readonly GpuProgram _gradientsKernel, _foamKernel;

    /// <summary>
    /// Their pipelines.
    /// </summary>
    readonly GpuComputePipeline _gradientsPipe, _foamPipe;

    /// <summary>
    /// The maps' sampler: trilinear, repeating, 8x anisotropic.
    /// </summary>
    readonly GpuSampler _sampler;

    /// <summary>
    /// Texels in one cascade (<see cref="Size"/>²).
    /// </summary>
    readonly ulong _texels;

    /// <summary>
    /// The foam energy kept between steps (a float per texel and cascade), the first kernel's output (four floats) and the surface's texels before
    /// their copy into <see cref="_surface"/> (four halves); null while released.
    /// </summary>
    DeviceBuffer? _foam, _gradients, _surfaceTexels;

    /// <summary>
    /// The displacement and surface arrays (one layer per cascade, with mips); null while released.
    /// </summary>
    GpuTexture? _displacement, _surface;

    /// <summary>
    /// The foam buffer was cleared (once, before the first pass after it was made).
    /// </summary>
    bool _foamCleared;

    /// <summary>
    /// Per cascade displacement x, y lateral and z height (metres; the simulation's x, y is the world's x, z).
    /// </summary>
    public SampledTexture Displacement => new(_sampler, _displacement!.View());

    /// <summary>
    /// Per cascade the height's gradient along x and y (the slopes negated, so the normal is (x, 1, y) in the world's axes), the foam energy (0 to
    /// 1) and the fold J (1 flat, below where the surface is compressed, below 0 where it folds over).
    /// </summary>
    public SampledTexture Surface => new(_sampler, _surface!.View());

    /// <summary>
    /// Records the step that finished since the last frame into the frame's pre-frame commands (a frame must be open) and starts the next
    /// when the clock moved: the maps show the sea a frame or so behind the clock, and the render thread never waits for a step, except for
    /// the first after the maps were made (the water has nothing to show before it).
    /// </summary>
    public void Record()
    {
        if (_windSpeed < 0) return;

        EnsureGpu();
        if (_stepping && Ready && !_steps.Finished) return;

        if (_stepping) Show();
        if (_lastStep == _seconds && !_heightStale) return;

        Begin();
        if (!Ready) Show();
    }

    /// <summary>
    /// Makes the buffers and the arrays when the water comes into view or range.
    /// </summary>
    void EnsureGpu()
    {
        if (_surface is not null) return;

        _foam = DeviceBuffer.Create(_ctx, Cascades * _texels * 4, BufferUse.Storage | BufferUse.TransferDst, "wind waves foam");
        _gradients = DeviceBuffer.Create(_ctx, Cascades * _texels * 16, BufferUse.Storage, "wind waves gradients");
        _surfaceTexels = DeviceBuffer.Create(_ctx, Cascades * _texels * 8, BufferUse.Storage | BufferUse.TransferSrc, "wind waves surface texels");
        using var batch = _ctx.Uploads.Begin();
        _displacement = batch.Create(MapDesc("wind waves displacement"));
        _surface = batch.Create(MapDesc("wind waves surface"));
    }

    /// <summary>
    /// The four cascades of the maps: RGBA16F with mips.
    /// </summary>
    TextureDesc MapDesc(string name) => new(InternalFormat.Rgba16F, Size, Size, 1 + (int)Math.Log2(Size), Cascades,
        Kind: TextureKind.Texture2DArray, Use: TextureUse.Sampled | TextureUse.TransferDst | TextureUse.TransferSrc, Name: name);

    /// <summary>
    /// Releases the buffers and the arrays while no water is near (the kernels and the simulation stay). The foam starts again from none.
    /// </summary>
    internal void ReleaseGpu()
    {
        if (_surface is null) return;

        _foam?.Dispose();
        _gradients?.Dispose();
        _surfaceTexels?.Dispose();
        _displacement?.Dispose();
        _surface.Dispose();
        (_foam, _gradients, _surfaceTexels, _displacement, _surface) = (null, null, null, null, null);
        Ready = false;
        _foamCleared = false;
        _lastStep = null;

        // A step still running is left to finish and dropped.
        _steps.Wait();
        _stepping = false;
    }

    /// <summary>
    /// Copies the step's displacements into the frame's constant ring and from there into <see cref="Displacement"/>, runs the two kernels over all
    /// cascades (each dispatch covers the four, in the original's order: every cascade's gradients, then every cascade's foam), copies the
    /// surface texels into <see cref="Surface"/> and makes both arrays' mips.
    /// </summary>
    void RecordPasses(IGpuCommandList cmd, in WindWavesDispatchConstants constants)
    {
        var displacements = UploadDisplacements();
        var push = Push(constants);
        cmd.BeginLabel("wind waves");
        if (!_foamCleared)
        {
            cmd.FillBuffer(_foam!.Handle, 0, _foam.Size, 0);
            _foamCleared = true;
        }

        // The last frame's draws sampled the arrays and its passes used the buffers.
        cmd.Order();
        for (int c = 0; c < Cascades; c++)
            cmd.CopyBufferToImage(displacements.Handle, displacements.Offset + (ulong)c * _texels * 8, _displacement!, 0, c);
        uint groups = (uint)Size / 16;
        ReadOnlySpan<GpuBinding> gradients =
        [
            GpuBinding.Storage(0, displacements.Binding),
            GpuBinding.Storage(1, Whole(_foam!)),
            GpuBinding.Storage(2, Whole(_gradients!)),
        ];
        Dispatch(cmd, _gradientsKernel, _gradientsPipe, gradients, push, groups);
        cmd.Barrier([new GpuDependency(Access.StorageWrite, Access.StorageRead | Access.StorageWrite)]);
        ReadOnlySpan<GpuBinding> foam =
        [
            GpuBinding.Storage(1, Whole(_foam!)),
            GpuBinding.Storage(2, Whole(_gradients!)),
            GpuBinding.Storage(3, Whole(_surfaceTexels!)),
        ];
        Dispatch(cmd, _foamKernel, _foamPipe, foam, push, groups);
        cmd.Barrier([new GpuDependency(Access.StorageWrite, Access.TransferSrc)]);
        for (int c = 0; c < Cascades; c++)
            cmd.CopyBufferToImage(_surfaceTexels!.Handle, (ulong)c * _texels * 8, _surface!, 0, c);
        cmd.GenerateMips(_displacement!);
        cmd.GenerateMips(_surface!);
        cmd.EndLabel();
    }

    /// <summary>
    /// The step's displacement texels, all cascades one after the other, in the frame's constant ring (the copies' and the first kernel's source).
    /// </summary>
    unsafe Transient UploadDisplacements()
    {
        ulong bytes = _texels * 8;
        var slice = _ctx.Frame.AllocateConstants(Cascades * bytes, 256);
        for (int c = 0; c < Cascades; c++)
            MemoryMarshal.AsBytes(_shown[c].AsSpan()).CopyTo(new Span<byte>(slice.Pointer + c * (long)bytes, (int)bytes));

        return slice;
    }

    /// <summary>
    /// The kernels' push block from the step's foam constants.
    /// </summary>
    static WindWaveFoamPush Push(in WindWavesDispatchConstants constants)
    {
        var push = new WindWaveFoamPush();
        for (int c = 0; c < Cascades; c++)
        {
            var f = constants.Foam[c];
            push.TexelsPerMetre[c] = f.TexelsPerMeter;
            push.Retention[c] = f.FoamTemporalDissipation;
            push.Spread[c] = f.FoamSpatialDissipation;
            push.Threshold[c] = f.FoamGenerationThreshold;
            push.Amount[c] = f.FoamGenerationAmount;
        }

        return push;
    }

    /// <summary>
    /// A whole buffer as a binding.
    /// </summary>
    static GpuBufferBinding Whole(DeviceBuffer b) => new(b.Handle, 0, b.Size);

    /// <summary>
    /// Binds a kernel's buffers and push constants and dispatches it over every texel of every cascade.
    /// </summary>
    static void Dispatch(IGpuCommandList cmd, GpuProgram p, GpuComputePipeline pipe, ReadOnlySpan<GpuBinding> bindings, in WindWaveFoamPush push,
        uint groups)
    {
        cmd.BindPipeline(pipe);
        cmd.BindProgramResources(p, 0, bindings);
        cmd.PushConstants(p, GpuStage.Compute, in push);
        cmd.Dispatch(groups, groups, Cascades);
    }

    /// <summary>
    /// A kernel's source: GLSL 450 with <c>N</c> defined, the shared part and the body.
    /// </summary>
    static string Kernel(string body, int n) => $"#version 450\n#define N {n}u\n" + Common + body;

    /// <summary>
    /// Frees the buffers, the arrays and the kernels.
    /// </summary>
    public void Dispose()
    {
        ReleaseGpu();
        _steps.Dispose();
        _ctx.Shaders.Dispose(_gradientsKernel);
        _ctx.Shaders.Dispose(_foamKernel);
    }

    #endregion
}

/// <summary>
/// Runs a wind waves step's tasks (<see cref="WindWavesSimulation.BeginStep"/>, <see cref="WindWavesSimulation.RunTask"/>) on the thread pool, a
/// stage after the one before, then copies the step's displacement texels out: the thread that starts a step does not wait for it. Allocates
/// nothing per step. One step at a time.
/// </summary>
sealed class WindWaveSteps : IThreadPoolWorkItem, IDisposable
{
    /// <summary>
    /// The pool threads asked to help with a stage at most: one per other core.
    /// </summary>
    readonly int _helpers = Math.Max(Environment.ProcessorCount - 1, 0);

    /// <summary>
    /// Set when the stage's last task has finished.
    /// </summary>
    readonly ManualResetEventSlim _done = new(false);

    /// <summary>
    /// Set while no step is running.
    /// </summary>
    readonly ManualResetEventSlim _idle = new(true);

    /// <summary>
    /// The pool's work item that runs a step's stages (the steps themselves are the helpers' item).
    /// </summary>
    readonly Driver _driver;

    /// <summary>
    /// The simulation whose step runs, its stages' task counts and where its texels go.
    /// </summary>
    WindWavesSimulation? _simulation;

    /// <summary>
    /// See <see cref="_simulation"/>.
    /// </summary>
    readonly int[] _counts = new int[8];

    /// <summary>
    /// See <see cref="_simulation"/>.
    /// </summary>
    int _stages;

    /// <summary>
    /// See <see cref="_simulation"/>.
    /// </summary>
    ushort[][]? _into;

    /// <summary>
    /// The stage's tasks: the high half its index (bits 16 up) and task count (low 16 bits), the low half the next task to take. A thread takes a
    /// task and reads which stage it belongs to in one atomic step, so a helper that comes late (after its stage) takes nothing it should not.
    /// </summary>
    long _cursor;

    /// <summary>
    /// The stage's tasks not finished yet.
    /// </summary>
    int _remaining;

    /// <summary>
    /// The time the steps took from their first task to their texels' copy (stopwatch ticks).
    /// </summary>
    long _ticks;

    /// <summary>
    /// Makes the runner, idle.
    /// </summary>
    public WindWaveSteps() => _driver = new Driver(this);

    /// <summary>
    /// See <see cref="_ticks"/>.
    /// </summary>
    public long Ticks => Interlocked.Read(ref _ticks);

    /// <summary>
    /// No step is running: the one started last is done and its texels are copied.
    /// </summary>
    public bool Finished => _idle.IsSet;

    /// <summary>
    /// Returns when no step is running.
    /// </summary>
    public void Wait() => _idle.Wait();

    /// <summary>
    /// Starts a step of <paramref name="simulation"/> (with the settings set last; none may be running) and returns at once. When it is
    /// <see cref="Finished"/>, each cascade's displacement texels are in <paramref name="into"/>, and until then nothing of the simulation
    /// but a query over a copy may be used.
    /// </summary>
    public void Start(WindWavesSimulation simulation, ushort[][] into)
    {
        _simulation = simulation;
        _into = into;
        var stages = simulation.BeginStep();
        _stages = stages.Length;
        for (int stage = 0; stage < stages.Length; stage++)
            _counts[stage] = stages[stage].TaskCount;

        _idle.Reset();
        ThreadPool.UnsafeQueueUserWorkItem(_driver, preferLocal: false);
    }

    /// <summary>
    /// The step on a pool thread: its stages in order, then the texels' copy.
    /// </summary>
    void Drive()
    {
        long start = Stopwatch.GetTimestamp();
        try
        {
            for (int stage = 0; stage < _stages; stage++)
                RunStage(stage, _counts[stage]);

            for (int c = 0; c < _into!.Length; c++)
            {
                _simulation!.GetDisplacements(c, out var texels);
                texels.CopyTo(_into[c]);
            }
        }
        finally
        {
            Interlocked.Add(ref _ticks, Stopwatch.GetTimestamp() - start);
            _idle.Set();
        }
    }

    /// <summary>
    /// Publishes a stage's tasks, asks helpers in, takes tasks itself and waits for the rest.
    /// </summary>
    void RunStage(int stage, int count)
    {
        _done.Reset();
        Volatile.Write(ref _remaining, count);
        Interlocked.Exchange(ref _cursor, (long)((stage << 16) | count) << 32);
        int helpers = Math.Min(_helpers, count - 1);
        for (int i = 0; i < helpers; i++)
            ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);

        TakeTasks();
        _done.Wait();
    }

    /// <summary>
    /// A pool thread's help.
    /// </summary>
    public void Execute() => TakeTasks();

    /// <summary>
    /// Frees the events once the step running has finished.
    /// </summary>
    public void Dispose()
    {
        _idle.Wait();
        _done.Dispose();
        _idle.Dispose();
    }

    /// <summary>
    /// Takes and runs the stage's tasks until none is left.
    /// </summary>
    void TakeTasks()
    {
        while (true)
        {
            long claim = Interlocked.Increment(ref _cursor) - 1;
            int header = (int)(claim >>> 32);
            int task = (int)(uint)claim;
            if (task >= (header & 0xffff)) return;

            _simulation!.RunTask(header >>> 16, task);
            if (Interlocked.Decrement(ref _remaining) == 0) _done.Set();
        }
    }

    /// <summary>
    /// The pool's work item for <see cref="Drive"/>.
    /// </summary>
    sealed class Driver(WindWaveSteps steps) : IThreadPoolWorkItem
    {
        /// <summary>
        /// Runs the step.
        /// </summary>
        public void Execute() => steps.Drive();
    }
}
