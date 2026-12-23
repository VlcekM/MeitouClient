using System.Globalization;
using System.Numerics;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Settings;

namespace Meitou.Game.DevTools;

/// <summary>
/// One measurement of a sweep (docs/bench.md "Sweep"): a tier at a view, the switch it is about and its state, the script's segments that hold its
/// settle, its recorded frames and its stage pass, and how the settle went.
/// </summary>
sealed class SweepMeasurement
{
    /// <summary>
    /// The tier (a QualityTiers preset index).
    /// </summary>
    public required int Tier;

    /// <summary>
    /// The view.
    /// </summary>
    public required SweepView View;

    /// <summary>
    /// The switch this measurement is about (flipped from its tier's value, or back at it after the flip); null for a tier's point.
    /// </summary>
    public string? Switch;

    /// <summary>
    /// The switch is flipped from its tier's value here.
    /// </summary>
    public bool Flipped;

    /// <summary>
    /// The switch's state as measured; null without a switch.
    /// </summary>
    public bool? On;

    /// <summary>
    /// The preset the settings sat at once the tier was chosen (Custom when a setting is off its tier).
    /// </summary>
    public string TierRead = "";

    /// <summary>
    /// The script's segments: the settle, the recorded frames and the stage pass (-1: none, Vulkan's frames have their stages).
    /// </summary>
    public int SettleSegment, FramesSegment, StagesSegment = -1;

    /// <summary>
    /// The seconds the settle took.
    /// </summary>
    public double SettleSeconds;

    /// <summary>
    /// The settle gave up (<see cref="SweepSettle.TimeoutSeconds"/>) and the frames were recorded anyway.
    /// </summary>
    public bool TimedOut;

    /// <summary>
    /// What was still busy when the settle gave up.
    /// </summary>
    public string Busy = "";
}

/// <summary>
/// The sweep mode of the play benchmark (<c>--play-sweep</c>, docs/bench.md "Sweep"): instead of the play script, each tier of the sweep file is
/// chosen as the settings window's Quality preset does it, the camera is put at each view, the world is let settle and frames are recorded (on Metal
/// then a second, shorter pass with the GPU stage timer on); listed switches are flipped from the tier's value and back, each state settled and
/// recorded. The sun is held at the file's hour (<see cref="GameHost.PhotoHour"/>, as photo mode holds it) while the game clock runs on: the water,
/// clouds and particles animate on game time and would stop if the game were paused. <see cref="SweepReport"/> writes the rows.
/// </summary>
sealed class PlaySweep(GameHost host, PlayBench bench, SweepFile file)
{
    #region Plan

    /// <summary>
    /// The seconds of the stage pass before its frames are recorded: the splits it adds change the frame.
    /// </summary>
    const double StageWarmSeconds = 0.5;

    /// <summary>
    /// The seconds a capture's segment lasts (the captured frame is slow).
    /// </summary>
    const double CaptureSeconds = 1;

    /// <summary>
    /// The script being built.
    /// </summary>
    readonly List<BenchSegment> _segments = [];

    /// <summary>
    /// The measurements in the order they run.
    /// </summary>
    readonly List<SweepMeasurement> _measurements = [];

    /// <summary>
    /// Each attributed switch's three measurements: at the tier's value before, flipped, at the tier's value after.
    /// </summary>
    readonly List<(SweepMeasurement Before, SweepMeasurement Flipped, SweepMeasurement After)> _attributions = [];

    /// <summary>
    /// The sweep file.
    /// </summary>
    internal SweepFile File => file;

    /// <summary>
    /// The measurements in the order they run.
    /// </summary>
    internal IReadOnlyList<SweepMeasurement> Measurements => _measurements;

    /// <summary>
    /// Each attributed switch's measurements.
    /// </summary>
    internal IReadOnlyList<(SweepMeasurement Before, SweepMeasurement Flipped, SweepMeasurement After)> Attributions => _attributions;

    /// <summary>
    /// The sweep's script; null (after the reason on the console) when the run cannot do it: no settings window, a switch it does not have, another
    /// weather.
    /// </summary>
    internal BenchSegment[]? Segments()
    {
        if (Problem() is { } problem)
        {
            Console.WriteLine($"sweep     {problem}: nothing to run");
            return null;
        }

        _segments.Add(new BenchSegment("sweep-start", 0, Begin: Pin));
        foreach (int tier in file.Tiers)
        {
            foreach (var view in file.Views) AddPoint(tier, view);
        }

        return [.. _segments];
    }

    /// <summary>
    /// Why the run cannot do the sweep, or null.
    /// </summary>
    string? Problem()
    {
        if (host.AgentChannel.SettingsPanel is not { } panel) return "no settings window in this run";

        var unknown = file.Attributions.SelectMany(a => a.Switches).Distinct().Where(s => !panel.Toggles.Any(t => t.Label == s)).ToList();
        if (unknown.Count > 0) return $"the settings window has no switch {string.Join(", ", unknown.Select(s => $"\"{s}\""))}";

        var options = host.WorldOptions;
        if (file.Weather is { } weather && (options.AutoWeather || !weather.Equals(options.Weather, StringComparison.OrdinalIgnoreCase)))
            return $"the file's weather is {weather}, the run's {(options.AutoWeather ? "auto" : options.Weather)}: start it with --weather {weather}";

        return null;
    }

    /// <summary>
    /// A tier's point at <paramref name="view"/>, then the switches attributed there (each flipped and back, the measurement before it the first at
    /// the tier's value), then its capture.
    /// </summary>
    void AddPoint(int tier, SweepView view)
    {
        AddMeasurement(tier, view, null, flipped: false);
        foreach (string label in SwitchesAt(tier, view.Name))
        {
            var before = _measurements[^1];
            var flipped = AddMeasurement(tier, view, label, flipped: true);
            var after = AddMeasurement(tier, view, label, flipped: false);
            _attributions.Add((before, flipped, after));
        }

        if (file.Captures.Contains((tier, view.Name))) AddCapture(tier, view);
    }

    /// <summary>
    /// The switches the file attributes at <paramref name="tier"/> and view <paramref name="view"/>, each once.
    /// </summary>
    IEnumerable<string> SwitchesAt(int tier, string view) =>
        file.Attributions
            .Where(a => a.Tiers.Contains(tier) && a.Views.Contains(view))
            .SelectMany(a => a.Switches)
            .Distinct();

    /// <summary>
    /// A measurement's segments: the change and its settle, the recorded frames, and on a backend without stages in its frames the stage pass.
    /// </summary>
    SweepMeasurement AddMeasurement(int tier, SweepView view, string? label, bool flipped)
    {
        var m = new SweepMeasurement { Tier = tier, View = view, Switch = label, Flipped = flipped };
        string id = $"m{_measurements.Count}";
        _measurements.Add(m);
        m.SettleSegment = Add(new BenchSegment(id + "-settle", 0, (t, dt) => SettleFrame(m, t, dt), () => Change(m), () => Unsettled(m)));
        m.FramesSegment = Add(Counted(id + "-frames", file.Frames));
        if (!bench.SeparateStagePass) return m;

        Add(new BenchSegment(id + "-stages-warm", StageWarmSeconds, Begin: () => bench.StageTiming = true));
        m.StagesSegment = Add(Counted(id + "-stages", file.StageFrames));
        return m;
    }

    /// <summary>
    /// A capture of the frame after the last measurement (Metal only: elsewhere the console says so and the sweep goes on).
    /// </summary>
    void AddCapture(int tier, SweepView view)
    {
        int index = _measurements.Count - 1;
        string dir = Path.GetFullPath(host.GameOptions.PlayBench ?? ".");
        string path = Path.Combine(dir, $"capture-m{index}-{QualityTiers.PresetNames[tier]}-{view.Name}.gputrace");
        Add(new BenchSegment($"m{index}-capture", CaptureSeconds, Begin: () => Capture(path)));
    }

    /// <summary>
    /// Asks the backend for a capture of the next frame into <paramref name="path"/>.
    /// </summary>
    void Capture(string path)
    {
        bench.StageTiming = false;
        if (bench.CaptureFrame is not { } capture)
        {
            Console.WriteLine("sweep     capture: Metal only, skipped");
            return;
        }

        Console.WriteLine($"sweep     capture into {path}");
        capture(path);
    }

    /// <summary>
    /// Adds <paramref name="segment"/> to the script; its index.
    /// </summary>
    int Add(BenchSegment segment)
    {
        _segments.Add(segment);
        return _segments.Count - 1;
    }

    /// <summary>
    /// A segment named <paramref name="name"/> that lasts <paramref name="frames"/> frames.
    /// </summary>
    static BenchSegment Counted(string name, int frames)
    {
        int seen = 0;
        return new BenchSegment(name, 0, (t, dt) => seen++, () => seen = 0, () => seen < frames);
    }

    #endregion

    #region Changes

    /// <summary>
    /// The tier last chosen; -1 before the first.
    /// </summary>
    int _tier = -1;

    /// <summary>
    /// The switch flipped by the last measurement and its tier's value, to put back; null when none is.
    /// </summary>
    (Toggle Toggle, bool Value)? _flip;

    /// <summary>
    /// The sweep's start: normal speed, the camera free, no panel, the sun held at the file's hour.
    /// </summary>
    void Pin()
    {
        host.Session.Simulation.SetSpeed(1);
        host.Player.Follow = null;
        host.Player.ShowUiPanel(null);
        if (file.Hour is { } hour) host.PhotoHour = hour;

        string sun = file.Hour is { } h ? string.Create(CultureInfo.InvariantCulture, $"held at {h:0.##} h") : "on the game clock";
        Console.WriteLine($"sweep     {_measurements.Count} measurements, sun {sun}, weather {host.WorldOptions.Weather}");
    }

    /// <summary>
    /// A measurement's start: the last flip put back, its tier chosen (when another), its switch flipped, the camera at its view, the settle begun.
    /// </summary>
    void Change(SweepMeasurement m)
    {
        bench.StageTiming = false;
        var panel = host.AgentChannel.SettingsPanel!;
        Unflip();
        if (_tier != m.Tier) ChooseTier(panel, m.Tier);

        m.TierRead = QualityTiers.PresetNames[panel.Tiers.CurrentPreset()];
        if (m.Flipped) Flip(panel, m);
        else if (m.Switch is { } label) m.On = Switch(panel, label).Get();

        var view = m.View;
        host.Player.Follow = null;
        host.Session.Camera.Place(new Vector2(view.X, view.Z), view.Yaw * MathF.PI / 180, view.Pitch * MathF.PI / 180, view.Zoom);
        StartSettle();
        string state = m.Switch is null ? "" : $", {m.Switch} {(m.On == true ? "on" : "off")}";
        Console.WriteLine($"sweep     {QualityTiers.PresetNames[m.Tier]} at {view.Name}{state}");
    }

    /// <summary>
    /// Chooses <paramref name="tier"/> as the settings window's Quality preset choice does.
    /// </summary>
    void ChooseTier(SettingsMenu panel, int tier)
    {
        panel.Tiers.PresetEntry.Choice!.Choose(tier);
        panel.Notice = "";
        _tier = tier;
        Console.WriteLine($"sweep     tier {QualityTiers.PresetNames[tier]}: {panel.Tiers.StartLine()}");
    }

    /// <summary>
    /// Flips <paramref name="m"/>'s switch from its tier's value, to be put back by the next measurement.
    /// </summary>
    void Flip(SettingsMenu panel, SweepMeasurement m)
    {
        var toggle = Switch(panel, m.Switch!);
        bool value = toggle.Get();
        toggle.Set(!value);
        _flip = (toggle, value);
        m.On = toggle.Get();
    }

    /// <summary>
    /// Puts the flipped switch back at its tier's value.
    /// </summary>
    void Unflip()
    {
        if (_flip is not { } flip) return;

        flip.Toggle.Set(flip.Value);
        _flip = null;
    }

    /// <summary>
    /// The settings window's switch <paramref name="label"/> (checked to exist before the sweep starts).
    /// </summary>
    static Toggle Switch(SettingsMenu panel, string label) => panel.Toggles.First(t => t.Label == label);

    #endregion

    #region Settle

    /// <summary>
    /// The seconds into the running settle.
    /// </summary>
    double _t;

    /// <summary>
    /// The frames in a row with the streamers idle and no pipeline made.
    /// </summary>
    int _quiet;

    /// <summary>
    /// The late pipelines counted at the last frame.
    /// </summary>
    int _lateAt;

    /// <summary>
    /// When in the settle the last pipeline was made; -1 none.
    /// </summary>
    double _pipelineAt;

    /// <summary>
    /// The quiet frames' times in ms, the newest last (two windows at most).
    /// </summary>
    readonly List<double> _frameMs = [];

    /// <summary>
    /// A settle starts.
    /// </summary>
    void StartSettle()
    {
        (_t, _quiet, _pipelineAt) = (0, 0, -1);
        _frameMs.Clear();
        _lateAt = bench.LatePipelinesSeen;
    }

    /// <summary>
    /// A settle's frame (<paramref name="t"/> seconds into it, <paramref name="dt"/> the frame's interval): a busy streamer or a new pipeline starts
    /// the quiet frames over.
    /// </summary>
    void SettleFrame(SweepMeasurement m, double t, double dt)
    {
        (_t, m.SettleSeconds) = (t, t);
        int late = bench.LatePipelinesSeen;
        if (late != _lateAt) _pipelineAt = t;

        bool quiet = StreamingIdle() && late == _lateAt;
        _lateAt = late;
        if (!quiet)
        {
            _quiet = 0;
            _frameMs.Clear();
            return;
        }

        _quiet++;
        _frameMs.Add(dt * 1000);
        if (_frameMs.Count > 2 * file.Settle.WindowFrames) _frameMs.RemoveAt(0);
    }

    /// <summary>
    /// Whether the settle goes on: not settled and not timed out. A timeout marks the measurement with what was still busy.
    /// </summary>
    bool Unsettled(SweepMeasurement m)
    {
        if (Settled()) return false;
        if (_t < file.Settle.TimeoutSeconds) return true;

        (m.TimedOut, m.Busy) = (true, Busy());
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"sweep     not settled after {_t:0} s ({m.Busy}): measured anyway"));
        return false;
    }

    /// <summary>
    /// The least time is past, the quiet frames cover both windows and their mean frame times agree.
    /// </summary>
    bool Settled()
    {
        var s = file.Settle;
        return _t >= s.MinSeconds && _quiet >= Math.Max(s.QuietFrames, 2 * s.WindowFrames) && Stable(out _, out _);
    }

    /// <summary>
    /// Whether the two newest windows' mean frame times (<paramref name="earlier"/>, <paramref name="later"/>) are within the tolerance.
    /// </summary>
    bool Stable(out double earlier, out double later)
    {
        int w = file.Settle.WindowFrames;
        (earlier, later) = (double.NaN, double.NaN);
        if (_frameMs.Count < 2 * w) return false;

        earlier = _frameMs.Take(w).Average();
        later = _frameMs.Skip(w).Average();
        return Math.Abs(later - earlier) <= file.Settle.Tolerance * earlier;
    }

    /// <summary>
    /// The terrain, object, foliage and character streamers have nothing in flight.
    /// </summary>
    bool StreamingIdle()
    {
        var gpu = host.Gpu;
        return gpu?.Streamer?.Idle != false && (gpu?.Objects?.Pending ?? 0) == 0 && (gpu?.Foliage?.Pending ?? 0) == 0
            && (host.ActiveCharacters?.PendingLoads ?? 0) == 0;
    }

    /// <summary>
    /// What keeps the settle from ending, for the row.
    /// </summary>
    string Busy()
    {
        var gpu = host.Gpu;
        var busy = new List<string>();
        if (gpu?.Streamer is { Idle: false }) busy.Add("terrain");
        if (gpu?.Objects is { Pending: > 0 } objects) busy.Add($"objects {objects.Pending}");
        if (gpu?.Foliage is { Pending: > 0 } foliage) busy.Add($"foliage {foliage.Pending}");
        if (host.ActiveCharacters is { PendingLoads: > 0 } characters) busy.Add($"characters {characters.PendingLoads}");
        if (_pipelineAt >= 0) busy.Add(string.Create(CultureInfo.InvariantCulture, $"last pipeline at {_pipelineAt:0.0} s"));
        if (!Stable(out double earlier, out double later) && !double.IsNaN(earlier))
            busy.Add(string.Create(CultureInfo.InvariantCulture, $"frame {earlier:0.00} then {later:0.00} ms"));

        return busy.Count > 0 ? string.Join("; ", busy) : "too few quiet frames";
    }

    #endregion
}
