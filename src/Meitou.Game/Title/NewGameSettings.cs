using System.Globalization;
using Meitou.Data.Save;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Population;

namespace Meitou.Game.Title;

/// <summary>
/// Per-world difficulty options, saved under the original's CAMERA floats and bools, a missing key taking its default (<c>GameplayOptions</c> save
/// <c>FUN_1403ee910</c>, load <c>FUN_1403eef20</c>, docs/game/character-stats.md "New-game advanced options").
/// </summary>
internal sealed record NewGameSettings
{
    /// <summary>
    /// A slider: CAMERA float key, label, range, help line.
    /// </summary>
    internal sealed record Option(string Key, string Label, float Min, float Max, int HelpLine);

    /// <summary>
    /// The sliders, in the panel's order.
    /// </summary>
    public static readonly Option[] Options =
    [
        new("ht", "Hunger time", .25f, 8, 557),
        new("cod", "Chance of death", .5f, 4, 558),
        new("gdm", "Global damage multiplier", .5f, 4, 559),
        new("ps", "Production speed", .5f, 2, 560),
        new("rs", "Research speed", .5f, 2, 561),
        new("bs", "Building speed", .5f, 2, 562),
        new("nnm", "Number of nests multiplier", .5f, 4, 563),
    ];

    /// <summary>
    /// A tick under the sliders: CAMERA bool key, label, the loader's default, help line (-1: the original sets none).
    /// </summary>
    internal sealed record Tick(string Key, string Label, bool Default, int HelpLine);

    /// <summary>
    /// The ticks under the sliders, in the panel's order.
    /// </summary>
    public static readonly Tick[] Ticks =
    [
        new("bl", "Bandits loot the player", true, 564),

        // Nothing in the original reads it (docs/game/character-stats.md); kept and saved as it is.
        new("ep", "Easy prospecting", false, -1),
    ];

    /// <summary>
    /// Each slider's value, in the order of <see cref="Options"/>.
    /// </summary>
    readonly float[] _values;

    /// <summary>
    /// Each tick's state, in the order of <see cref="Ticks"/>.
    /// </summary>
    readonly bool[] _ticks;

    /// <summary>
    /// The defaults: every slider at 1, every tick at its loader's default.
    /// </summary>
    public NewGameSettings()
        : this(Enumerable.Repeat(1f, Options.Length).ToArray(), Ticks.Select(t => t.Default).ToArray())
    {
    }

    /// <summary>
    /// Settings holding <paramref name="values"/> and <paramref name="ticks"/> (not copied).
    /// </summary>
    NewGameSettings(float[] values, bool[] ticks)
    {
        this._values = values;
        this._ticks = ticks;
    }

    /// <summary>
    /// Slider <paramref name="index"/>'s value.
    /// </summary>
    public float this[int index] => _values[index];

    /// <summary>
    /// Whether tick <paramref name="index"/> is set.
    /// </summary>
    public bool Ticked(int index) => _ticks[index];

    /// <summary>
    /// Bandits loot the player (the first tick).
    /// </summary>
    public bool BanditsLoot => _ticks[0];

    /// <summary>
    /// A copy with slider <paramref name="index"/> at <paramref name="value"/>, clamped to its range (1 for a value that is not finite).
    /// </summary>
    public NewGameSettings Set(int index, float value)
    {
        var copy = (float[])_values.Clone();
        copy[index] = float.IsFinite(value) ? Math.Clamp(value, Options[index].Min, Options[index].Max) : 1;
        return new(copy, _ticks);
    }

    /// <summary>
    /// A copy with tick <paramref name="index"/> set to <paramref name="value"/>.
    /// </summary>
    public NewGameSettings SetTick(int index, bool value)
    {
        var copy = (bool[])_ticks.Clone();
        copy[index] = value;
        return new(_values, copy);
    }

    /// <summary>
    /// Whether all slider values (within <c>0.001</c>) and tick states equal <paramref name="other"/>.
    /// </summary>
    public bool Matches(NewGameSettings other)
    {
        for (int i = 0; i < Options.Length; i++)
            if (MathF.Abs(_values[i] - other._values[i]) > 0.001f) return false;

        for (int i = 0; i < Ticks.Length; i++)
            if (_ticks[i] != other._ticks[i]) return false;

        return true;
    }

    /// <summary>
    /// The body options of a new world: these and the Gameplay settings' <paramref name="dismemberment"/>.
    /// </summary>
    public PopulationData Apply(PopulationData data, Dismemberment dismemberment) =>
        data.WithBodyOptions(ApplyTo(data.BodyOptions) with { Dismemberment = dismemberment });

    /// <summary>
    /// Applies the body-related difficulty sliders (<c>ht</c>, <c>cod</c>, <c>gdm</c>) onto <paramref name="body"/>.
    /// </summary>
    public BodyOptions ApplyTo(BodyOptions body) => body with
    {
        HungerTime = this[0],
        ChanceOfDeath = this[1],
        GlobalDamageMultiplier = this[2],
    };

    /// <summary>
    /// Command-line arguments (<c>--world-setting key=value</c>) for every option and tick that differs from its default, iterating
    /// <see cref="Options"/> and <see cref="Ticks"/> dynamically.
    /// </summary>
    public List<string> ToArguments()
    {
        var args = new List<string>();
        for (int i = 0; i < Options.Length; i++)
        {
            if (MathF.Abs(_values[i] - 1f) > 0.0001f)
                args.AddRange(["--world-setting", $"{Options[i].Key}={_values[i].ToString("0.####", CultureInfo.InvariantCulture)}"]);
        }

        for (int i = 0; i < Ticks.Length; i++)
        {
            if (_ticks[i] != Ticks[i].Default)
                args.AddRange(["--world-setting", $"{Ticks[i].Key}={(_ticks[i] ? "true" : "false")}"]);
        }

        return args;
    }

    /// <summary>
    /// Parses <c>key=value</c> pairs against <see cref="Options"/> and <see cref="Ticks"/> (case-insensitive keys), starting from the defaults.
    /// Throws <see cref="ArgumentException"/> for an unknown key, bad syntax or out-of-range value.
    /// </summary>
    public static NewGameSettings FromArguments(IReadOnlyList<string> pairs)
    {
        var settings = new NewGameSettings();
        foreach (string pair in pairs)
        {
            int eq = pair.IndexOf('=');
            if (eq <= 0 || eq == pair.Length - 1)
                throw new ArgumentException($"--world-setting must be <key>=<value>, got '{pair}'");

            string key = pair[..eq].Trim();
            string raw = pair[(eq + 1)..].Trim();
            int optionIndex = Array.FindIndex(Options, o => o.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (optionIndex >= 0)
            {
                var opt = Options[optionIndex];
                if (!float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
                    || !float.IsFinite(value) || value < opt.Min || value > opt.Max)
                {
                    string min = opt.Min.ToString("0.##", CultureInfo.InvariantCulture);
                    string max = opt.Max.ToString("0.##", CultureInfo.InvariantCulture);
                    throw new ArgumentException($"--world-setting {key} must be a number from {min} to {max}");
                }

                settings = settings.Set(optionIndex, value);
                continue;
            }

            int tickIndex = Array.FindIndex(Ticks, t => t.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (tickIndex >= 0)
            {
                if (!bool.TryParse(raw, out bool enabled))
                    throw new ArgumentException($"--world-setting {key} must be true or false");

                settings = settings.SetTick(tickIndex, enabled);
                continue;
            }

            string valid = string.Join(", ", Options.Select(o => o.Key).Concat(Ticks.Select(t => t.Key)));
            throw new ArgumentException($"--world-setting unknown key '{key}' (valid: {valid})");
        }

        return settings;
    }

    /// <summary>
    /// Writes the options into a save. <c>bl</c> is the world's too (<c>PlayerState.BanditsLoot</c>, which the capture writes): both hold the same
    /// value, and an import needs it here.
    /// </summary>
    public void Write(SaveCamera camera)
    {
        for (int i = 0; i < Options.Length; i++) camera.Record.Floats[Options[i].Key] = this[i];
        for (int i = 0; i < Ticks.Length; i++) camera.Record.Bools[Ticks[i].Key] = _ticks[i];

        // Earlier Meitou builds saved the sliders under keys of their own; a save made from one of theirs drops them.
        foreach (var key in camera.Record.Floats.Keys.Where(k => k.StartsWith("meitou difficulty ", StringComparison.Ordinal)).ToList())
            camera.Record.Floats.Remove(key);
    }

    /// <summary>
    /// As the original's loader: without <c>cod</c> every option keeps its default; with it <c>cod gdm ps rs bs ep</c> are read as they are (a
    /// missing one is 0 / false), <c>ht nnm bl</c> only when present. Values are not clamped.
    /// </summary>
    public static NewGameSettings Read(SaveCamera camera)
    {
        var settings = new NewGameSettings();
        var (floats, bools) = (camera.Record.Floats, camera.Record.Bools);
        if (!floats.ContainsKey("cod")) return settings;

        for (int i = 0; i < Options.Length; i++)
        {
            settings._values[i] = Options[i].Key is "ht" or "nnm"
                ? floats.GetValueOrDefault(Options[i].Key, 1)
                : floats.GetValueOrDefault(Options[i].Key);
        }

        settings._ticks[0] = bools.GetValueOrDefault("bl", true);
        settings._ticks[1] = bools.GetValueOrDefault("ep");
        return settings;
    }
}
