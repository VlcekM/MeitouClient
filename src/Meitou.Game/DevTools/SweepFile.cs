using System.Text.Json;
using System.Text.Json.Serialization;
using Meitou.Game.Settings;

namespace Meitou.Game.DevTools;

/// <summary>
/// A named camera view of a sweep (docs/bench.md "Sweep"): the pivot (x, z) and the angles in degrees and the distance, as the control channel's
/// <c>camera set</c> takes them.
/// </summary>
sealed record SweepView(string Name, float X, float Z, float Pitch, float Zoom, float Yaw);

/// <summary>
/// When a sweep's point counts as settled (docs/bench.md "Sweep"): at least <see cref="MinSeconds"/> after the change, the streamers idle and no
/// pipeline made for <see cref="QuietFrames"/> frames and two successive windows of <see cref="WindowFrames"/> frames whose mean frame times differ by
/// at most <see cref="Tolerance"/> (a fraction of the earlier one); given up after <see cref="TimeoutSeconds"/>.
/// </summary>
sealed record SweepSettle(double MinSeconds = 3, int QuietFrames = 30, int WindowFrames = 60, double Tolerance = 0.02, double TimeoutSeconds = 90);

/// <summary>
/// A sweep's switch attribution: each of <see cref="Switches"/> (settings window labels) flipped from its tier's value and back at each of
/// <see cref="Tiers"/> (QualityTiers preset indexes) and <see cref="Views"/>.
/// </summary>
sealed record SweepAttribution(IReadOnlyList<int> Tiers, IReadOnlyList<string> Views, IReadOnlyList<string> Switches);

/// <summary>
/// The sweep file of <c>--play-sweep</c> (docs/bench.md "Sweep"): the tiers in the order they run, the views each tier is measured at, the frames a
/// measurement records (and its stage pass on Metal), the hour the sun is held at, the weather the run must have, the settle rule, the switches to
/// attribute and the points to capture a frame of. Read once at start: a malformed file stops the run with the reason.
/// </summary>
sealed record SweepFile(IReadOnlyList<int> Tiers, IReadOnlyList<SweepView> Views, int Frames, int StageFrames, float? Hour, string? Weather,
    SweepSettle Settle, IReadOnlyList<SweepAttribution> Attributions, IReadOnlyList<(int Tier, string View)> Captures)
{
    #region Reading

    /// <summary>
    /// The JSON reader's options: comments and trailing commas allowed, a key the format does not have refused (a typo would otherwise be ignored).
    /// </summary>
    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>
    /// Reads the sweep file <paramref name="path"/>; an <see cref="ArgumentException"/> names the file and what is wrong.
    /// </summary>
    internal static SweepFile Load(string path)
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ArgumentException($"--play-sweep {path}: {e.Message}");
        }

        return Parse(text, path);
    }

    /// <summary>
    /// The sweep file of JSON <paramref name="text"/>; an <see cref="ArgumentException"/> names <paramref name="name"/> and what is wrong.
    /// </summary>
    internal static SweepFile Parse(string text, string name)
    {
        RawFile? raw;
        try
        {
            raw = JsonSerializer.Deserialize<RawFile>(text, Json);
        }
        catch (JsonException e)
        {
            throw new ArgumentException($"--play-sweep {name}: not a sweep file: {e.Message}");
        }

        if (raw is null) throw new ArgumentException($"--play-sweep {name}: empty");
        try
        {
            return From(raw);
        }
        catch (FormatException e)
        {
            throw new ArgumentException($"--play-sweep {name}: {e.Message}");
        }
    }

    /// <summary>
    /// The checked file of <paramref name="raw"/>; a <see cref="FormatException"/> says what is wrong.
    /// </summary>
    static SweepFile From(RawFile raw)
    {
        var tiers = Need(raw.Tiers, "tiers").Select(TierOf).ToList();
        var views = Need(raw.Views, "views").Select(ViewOf).ToList();
        var names = views.Select(v => v.Name).ToList();
        if (names.Distinct(StringComparer.Ordinal).Count() != names.Count) throw new FormatException("two views have the same name");

        int frames = Positive(raw.Frames ?? 300, "frames");
        int stageFrames = Positive(raw.StageFrames ?? 120, "stageFrames");
        if (raw.Hour is < 0 or >= 24) throw new FormatException("hour must be from 0 to below 24");

        var attributions = (raw.Attribution ?? []).Select(a => AttributionOf(a, tiers, names)).ToList();
        var captures = (raw.Capture ?? []).Select(c => CaptureOf(c, tiers, names)).ToList();
        return new SweepFile(tiers, views, frames, stageFrames, raw.Hour, raw.Weather, SettleOf(raw.Settle), attributions, captures);
    }

    /// <summary>
    /// The preset index of tier name <paramref name="name"/> (Low to Extreme, any case).
    /// </summary>
    static int TierOf(string name)
    {
        int tier = Array.FindIndex(QualityTiers.PresetNames, n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (tier is < 0 or >= QualityTiers.CustomPreset)
            throw new FormatException($"tier \"{name}\" is not one of {string.Join(", ", QualityTiers.PresetNames[..QualityTiers.CustomPreset])}");

        return tier;
    }

    /// <summary>
    /// The view of <paramref name="raw"/>: a name, a position of two numbers and a distance above 0.
    /// </summary>
    static SweepView ViewOf(RawView raw)
    {
        string name = raw.Name is { Length: > 0 } n ? n : throw new FormatException("a view has no name");
        if (raw.Pos is not { Length: 2 } pos) throw new FormatException($"view {name}: pos must be [x, z]");
        if (raw.Zoom is not { } zoom || zoom <= 0) throw new FormatException($"view {name}: zoom must be above 0");

        return new SweepView(name, pos[0], pos[1], raw.Pitch ?? 0, zoom, raw.Yaw ?? 0);
    }

    /// <summary>
    /// The attribution of <paramref name="raw"/>: its tiers and views among the file's (all of them when it names none), at least one switch.
    /// </summary>
    static SweepAttribution AttributionOf(RawAttribution raw, List<int> tiers, List<string> views)
    {
        var switches = Need(raw.Switches, "attribution switches");
        var at = raw.Tiers is null ? tiers.Distinct().ToList() : raw.Tiers.Select(TierOf).ToList();
        foreach (int tier in at.Where(t => !tiers.Contains(t)))
            throw new FormatException($"attribution tier {QualityTiers.PresetNames[tier]} is not in tiers");

        var named = raw.Views ?? views;
        foreach (var view in named.Where(v => !views.Contains(v))) throw new FormatException($"attribution view \"{view}\" is not in views");

        return new SweepAttribution(at, named, switches);
    }

    /// <summary>
    /// The capture point of <paramref name="raw"/>: a tier and a view of the file's.
    /// </summary>
    static (int Tier, string View) CaptureOf(RawCapture raw, List<int> tiers, List<string> views)
    {
        int tier = TierOf(raw.Tier ?? throw new FormatException("a capture has no tier"));
        if (!tiers.Contains(tier)) throw new FormatException($"capture tier {QualityTiers.PresetNames[tier]} is not in tiers");
        if (raw.View is not { } view || !views.Contains(view)) throw new FormatException($"capture view \"{raw.View}\" is not in views");

        return (tier, view);
    }

    /// <summary>
    /// The settle rule of <paramref name="raw"/>, the defaults where it says nothing.
    /// </summary>
    static SweepSettle SettleOf(RawSettle? raw)
    {
        var d = new SweepSettle();
        if (raw is null) return d;

        var settle = new SweepSettle(raw.MinSeconds ?? d.MinSeconds, raw.QuietFrames ?? d.QuietFrames, raw.WindowFrames ?? d.WindowFrames,
            raw.Tolerance ?? d.Tolerance, raw.TimeoutSeconds ?? d.TimeoutSeconds);
        if (settle.MinSeconds < 0 || settle.QuietFrames < 0 || settle.WindowFrames < 1 || settle.Tolerance < 0 || settle.TimeoutSeconds <= 0)
            throw new FormatException("settle: minSeconds, quietFrames and tolerance must not be negative, windowFrames and timeoutSeconds above 0");
        if (settle.TimeoutSeconds > BenchSegment.MaxHoldSeconds)
            throw new FormatException($"settle: timeoutSeconds must be at most {BenchSegment.MaxHoldSeconds}");

        return settle;
    }

    /// <summary>
    /// <paramref name="list"/> when it has an entry; else a <see cref="FormatException"/> that <paramref name="key"/> needs one.
    /// </summary>
    static List<T> Need<T>(List<T>? list, string key) =>
        list is { Count: > 0 } ? list : throw new FormatException($"{key} needs at least one entry");

    /// <summary>
    /// <paramref name="value"/> when above 0; else a <see cref="FormatException"/> naming <paramref name="key"/>.
    /// </summary>
    static int Positive(int value, string key) => value > 0 ? value : throw new FormatException($"{key} must be above 0");

    #endregion

    #region The file's JSON

    /// <summary>
    /// The file as written, before it is checked.
    /// </summary>
    sealed class RawFile
    {
        /// <summary>
        /// The tier names in the order they run (a tier may come again).
        /// </summary>
        public List<string>? Tiers { get; set; }

        /// <summary>
        /// The views, measured in this order at each tier.
        /// </summary>
        public List<RawView>? Views { get; set; }

        /// <summary>
        /// The frames a measurement records (300 when absent).
        /// </summary>
        public int? Frames { get; set; }

        /// <summary>
        /// The frames of a measurement's stage pass on Metal (120 when absent).
        /// </summary>
        public int? StageFrames { get; set; }

        /// <summary>
        /// The hour the sun and sky are held at; the clock runs on when absent.
        /// </summary>
        public float? Hour { get; set; }

        /// <summary>
        /// The weather the run must have been started with (<c>--weather</c>).
        /// </summary>
        public string? Weather { get; set; }

        /// <summary>
        /// The settle rule's values.
        /// </summary>
        public RawSettle? Settle { get; set; }

        /// <summary>
        /// The switches to attribute and where.
        /// </summary>
        public List<RawAttribution>? Attribution { get; set; }

        /// <summary>
        /// The points to capture a frame of.
        /// </summary>
        public List<RawCapture>? Capture { get; set; }
    }

    /// <summary>
    /// A view as written.
    /// </summary>
    sealed class RawView
    {
        /// <summary>
        /// The view's name.
        /// </summary>
        public string? Name { get; set; }

        /// <summary>
        /// The pivot's x and z.
        /// </summary>
        public float[]? Pos { get; set; }

        /// <summary>
        /// The pitch in degrees.
        /// </summary>
        public float? Pitch { get; set; }

        /// <summary>
        /// The camera's distance.
        /// </summary>
        public float? Zoom { get; set; }

        /// <summary>
        /// The yaw in degrees.
        /// </summary>
        public float? Yaw { get; set; }
    }

    /// <summary>
    /// The settle rule as written.
    /// </summary>
    sealed class RawSettle
    {
        /// <summary>
        /// The least seconds after a change.
        /// </summary>
        public double? MinSeconds { get; set; }

        /// <summary>
        /// The frames the streamers stay idle and no pipeline is made.
        /// </summary>
        public int? QuietFrames { get; set; }

        /// <summary>
        /// The frames of each of the two windows compared.
        /// </summary>
        public int? WindowFrames { get; set; }

        /// <summary>
        /// The largest difference of the windows' means, a fraction of the earlier one.
        /// </summary>
        public double? Tolerance { get; set; }

        /// <summary>
        /// The seconds after which the point is measured unsettled.
        /// </summary>
        public double? TimeoutSeconds { get; set; }
    }

    /// <summary>
    /// An attribution as written.
    /// </summary>
    sealed class RawAttribution
    {
        /// <summary>
        /// The tier names (all the file's when absent).
        /// </summary>
        public List<string>? Tiers { get; set; }

        /// <summary>
        /// The view names (all the file's when absent).
        /// </summary>
        public List<string>? Views { get; set; }

        /// <summary>
        /// The switches' settings window labels.
        /// </summary>
        public List<string>? Switches { get; set; }
    }

    /// <summary>
    /// A capture point as written.
    /// </summary>
    sealed class RawCapture
    {
        /// <summary>
        /// The tier name.
        /// </summary>
        public string? Tier { get; set; }

        /// <summary>
        /// The view name.
        /// </summary>
        public string? View { get; set; }
    }

    #endregion
}
