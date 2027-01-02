using Meitou.Game.Rendering.Frame;
using Meitou.Game.Settings;

namespace Meitou.Game.Host;

/// <summary>
/// Settings keys that a command-line option overrides for one run alone (docs/launch-options.md): neither read from nor written to
/// <c>meitou.user.json</c>.
/// </summary>
static class RunOnlySettings
{
    /// <summary>
    /// Panel rows kept out of <c>graphics</c> in meitou.user.json: the session's hour, and those with config keys of their own (vsync, full screen,
    /// Metal's upscaling).
    /// </summary>
    static readonly HashSet<string> SessionSliders =
    [
        "Time of day", "VSync", "Full screen",
        SettingsMenu.MetalUseUpscalingSlider, SettingsMenu.MetalPresetSlider, SettingsMenu.MetalRenderScaleSlider,
        SettingsMenu.MetalRetinaResolutionSlider, SettingsMenu.MetalRenderResolutionSlider, SettingsMenu.MetalUiResolutionSlider,
    ];

    /// <summary>
    /// The settings rows a command-line option sets for one run (<c>--water-grid</c>, <c>--fog</c>, ...), by option: this run neither reads nor
    /// writes their saved values.
    /// </summary>
    static readonly (string Option, string[] Keys)[] OptionKeys =
    [
        ("--water-grid", [WorldFrame.WaterGridSlider]),
        ("--water-waves", [WorldFrame.WaterOceanSlider]),
        ("--water-ocean", [WorldFrame.WaterOceanSlider]),
        ("--reflection-samples", [WorldFrame.ReflectionSamplesSlider]),
        ("--fog", [WorldFrame.HazeDistanceSlider]),
        ("--material-distance", [WorldFrame.MaterialDistanceSlider]),
        ("--impostor-budget", [WorldFrame.ImpostorBudgetSlider]),
        ("--texture-quality", [WorldFrame.TextureQualitySlider, WorldFrame.CharacterTextureQualitySlider,
            WorldFrame.TerrainTextureQualitySlider, WorldFrame.ObjectTextureQualitySlider]),
        ("--character-texture-quality", [WorldFrame.CharacterTextureQualitySlider]),
        ("--terrain-texture-quality", [WorldFrame.TerrainTextureQualitySlider]),
        ("--object-texture-quality", [WorldFrame.ObjectTextureQualitySlider]),
        ("--gi-hybrid", [.. new[] { WorldFrame.GiRelocateSwitch, WorldFrame.GiCloudShadowsSwitch, WorldFrame.GiCacheSwitch }
            .Select(label => SettingsMenu.SwitchKeyPrefix + label)]),
    ];

    /// <summary>
    /// The <c>graphics</c> keys this run neither reads from nor writes to meitou.user.json: <see cref="SessionSliders"/>, the bloom's switch and
    /// strength when <c>--bloom</c> sets them for one run, the rows of the options in <see cref="OptionKeys"/> the command line gives, and the rows of
    /// the Faithful / Meitou <paramref name="switches"/> it sets (<see cref="CommandLineSwitches"/>) with the technique choice standing for each.
    /// </summary>
    internal static HashSet<string> Keys(IReadOnlyList<Enhancement> switches)
    {
        var args = Environment.GetCommandLineArgs();
        var keys = new HashSet<string>(SessionSliders);
        if (args.Contains("--bloom"))
        {
            keys.Add(WorldFrame.BloomStrengthSlider);
            keys.Add(SettingsMenu.SwitchKeyPrefix + WorldFrame.BloomSwitch);
        }
        foreach (var (option, optionKeys) in OptionKeys)
        {
            if (args.Contains(option)) keys.UnionWith(optionKeys);
        }

        foreach (var e in CommandLineSwitches(switches, args))
        {
            keys.Add(SettingsMenu.SwitchKeyPrefix + e.Name);
            if (WorldFrame.ChoiceOf(e.Name) is { } choice) keys.Add(choice);
        }

        return keys;
    }

    /// <summary>
    /// Whether <c>--meitou</c> or <c>--faithful</c> is on the command line <paramref name="args"/>: the saved quality preset is not applied (it would
    /// move the switches they set).
    /// </summary>
    internal static bool SwitchesOnCommandLine(string[] args) => args.Any(a => a is "--meitou" or "--faithful");

    /// <summary>
    /// Whether this run overrides any switch or quality-preset key (<see cref="QualityTiers.PresetKeys"/>): the saved quality preset is then not
    /// written (values set for the run would read as another preset).
    /// </summary>
    internal static bool LeavesPresetAlone(IReadOnlyList<Enhancement> switches, HashSet<string> runOnly) =>
        SetsSwitches(switches) || QualityTiers.PresetKeys().Any(runOnly.Contains);

    /// <summary>
    /// Whether the command line sets any of the Faithful / Meitou <paramref name="switches"/> for this run.
    /// </summary>
    static bool SetsSwitches(IReadOnlyList<Enhancement> switches) =>
        CommandLineSwitches(switches, Environment.GetCommandLineArgs()).Any();

    /// <summary>
    /// The <paramref name="switches"/> <c>--meitou</c> / <c>--faithful &lt;all|id,id...&gt;</c> set: every one for <c>all</c> (the optional ones
    /// too, which <c>--meitou all</c> leaves at their default), else the named ones. The game does not act on <c>--ab</c> (the model viewer's
    /// bench flips the switch, and it saves no settings).
    /// </summary>
    static IEnumerable<Enhancement> CommandLineSwitches(IReadOnlyList<Enhancement> switches, string[] args)
    {
        for (int i = 0; i + 1 < args.Length; i++)
        {
            if (args[i] is not ("--meitou" or "--faithful")) continue;

            foreach (var id in args[i + 1].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                foreach (var e in switches.Where(e => id == "all" || e.Id.Equals(id, StringComparison.OrdinalIgnoreCase))) yield return e;
            }
        }
    }
}
