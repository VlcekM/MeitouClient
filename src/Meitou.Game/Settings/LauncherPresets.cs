using Meitou.Data.World;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Post;
using Meitou.Game.Rendering.Terrain;
using Meitou.Settings;

namespace Meitou.Game.Settings;

/// <summary>
/// The quality presets as <c>graphics</c> values for the launcher (docs/launcher.md "Graphics"), from the tiers' tables and the settings' start
/// values: what <see cref="QualityTiers"/> sets when the game applies the tier on a device with ray tracing.
/// </summary>
static class LauncherPresets
{
    /// <summary>
    /// The sliders whose tier values start from the Faithful side's own value under the Faithful look (their marks in WorldFrame's panel).
    /// </summary>
    static readonly Dictionary<string, float> FaithfulStart = new()
    {
        [WorldFrame.ObjectDistanceSlider] = Enhancements.FaithfulObjectDistance,
        [WorldFrame.LandmarkDistanceSlider] = 0,
        [WorldFrame.TerrainErrorSlider] = WorldRenderOptions.DefaultTerrainPixelError,
        [WorldFrame.ShadowDistanceSlider] = KenshiShadows.DefaultRange,
    };

    /// <summary>
    /// Every tier's values, Potato to Extreme; <paramref name="switches"/> and <paramref name="sliders"/> are the listed settings at their start
    /// values.
    /// </summary>
    internal static List<SettingsPreset> Create(List<SettingDescription> switches, List<SettingDescription> sliders) =>
        [.. Enumerable.Range(0, QualityTiers.CustomPreset).Select(tier => Preset(tier, switches, sliders))];

    /// <summary>
    /// One tier's values.
    /// </summary>
    static SettingsPreset Preset(int tier, List<SettingDescription> switches, List<SettingDescription> sliders)
    {
        var preset = new SettingsPreset
        {
            Name = QualityTiers.PresetChoices[tier],
            Meitou = SliderValues(tier, sliders, faithful: false),
            Faithful = SliderValues(tier, sliders, faithful: true),
        };
        AddSwitches(preset.Meitou, tier, switches);
        AddChoices(preset.Meitou, tier, switches);

        AddFaithfulSwitches(preset.Faithful, tier, switches);

        if (tier == QualityTiers.PotatoPreset) preset.Faithful[WorldFrame.SunShadowsChoice] = 0;
        else preset.When.Add(Value(new() { Key = WorldFrame.SunShadowsChoice, Value = 0 }, WorldFrame.SunShadowsChoice, 1));
        if (tier == QualityTiers.HighPreset) preset.When.AddRange(HighRenderScale());

        return preset;
    }

    /// <summary>
    /// The tier's sliders, and those only Potato and Low set (<see cref="LowTierSliders"/>).
    /// </summary>
    static Dictionary<string, float> SliderValues(int tier, List<SettingDescription> sliders, bool faithful)
    {
        var values = new Dictionary<string, float>();
        foreach (var p in QualityTiers.PresetSliders)
        {
            if (sliders.FirstOrDefault(s => s.Key == p.Label) is not { } s) continue;

            // A switch the tier holds off (Low's Meitou shadows) puts its slider on the game's side under either look.
            bool gameSide = faithful || p.Mode is { } mode && SwitchAt(mode, tier, start: true) == false;
            float start = gameSide && FaithfulStart.TryGetValue(p.Label, out float own) ? own : s.Shown;
            float value = QualityTiers.TierValue(p, start, s.Min, s.Max, tier);
            if (gameSide && p.Label == WorldFrame.ShadowDistanceSlider) value = Math.Min(value, KenshiShadows.MaxRange);
            values[p.Label] = value <= s.Min ? s.Min : MathF.Round(MathF.Round(value / s.Step) * s.Step, 3);
        }

        foreach (var row in LowTierSliders.All)
        {
            if (row.At(tier) is { } value) values[row.Label] = value;
        }

        return values;
    }

    /// <summary>
    /// The switches that follow the tier with the Faithful look too (<see cref="QualityTiers.PresetToggle.Faithful"/>).
    /// </summary>
    static void AddFaithfulSwitches(Dictionary<string, float> values, int tier, List<SettingDescription> switches)
    {
        foreach (var row in QualityTiers.PresetToggles.Where(p => p.Faithful))
        {
            if (switches.FirstOrDefault(s => s.Key == SettingsMenu.SwitchKey(row.Label)) is { } s)
                values[s.Key] = QualityTiers.SwitchTarget(row, s.Shown >= 0.5f, tier) ? 1 : 0;
        }
    }

    /// <summary>
    /// The listed switches the tier sets, and those Potato and Low hold off; the switches a technique choice stands for are <see cref="AddChoices"/>'.
    /// </summary>
    static void AddSwitches(Dictionary<string, float> values, int tier, List<SettingDescription> switches)
    {
        foreach (var s in switches)
        {
            string label = s.Key[SettingsMenu.SwitchKeyPrefix.Length..];
            if (SwitchAt(label, tier, s.Shown >= 0.5f) is { } on) values[s.Key] = on ? 1 : 0;
        }
    }

    /// <summary>
    /// The technique choices as the tier's switches give them; the effects no tier sets are on but where a low tier holds them
    /// off, and only Potato draws no sun shadows.
    /// </summary>
    static void AddChoices(Dictionary<string, float> values, int tier, List<SettingDescription> switches)
    {
        bool shadows = tier != QualityTiers.PotatoPreset;
        foreach (string choice in WorldFrame.ChoiceSliders)
            values[choice] = WorldFrame.ChoiceFromSwitches(choice, label => SwitchAt(label, tier, start: true) ?? true, shadows);
    }

    /// <summary>
    /// Whether the tier has the switch <paramref name="label"/> on; null when it leaves it alone.
    /// </summary>
    static bool? SwitchAt(string label, int tier, bool start)
    {
        if (QualityTiers.PresetToggles.FirstOrDefault(p => p.Label == label) is { } row) return QualityTiers.SwitchTarget(row, start, tier);

        bool heldOff = QualityTiers.LowOffSwitches.Contains(label) || QualityTiers.LowOffToggles.Contains(label);
        return QualityTiers.HoldsLookOff(tier) && heldOff ? false : null;
    }

    /// <summary>
    /// High's render scale (<see cref="QualityTiers"/>' SetHighRenderScale): Quality with an upscaler (TAA, FSR, DLSS), native without.
    /// </summary>
    static IEnumerable<SettingsPresetValue> HighRenderScale()
    {
        for (int kind = 0; kind <= 5; kind++)
        {
            float scale = kind >= 3 ? MathF.Round(UpscaleOptions.DefaultScale, 2) : 1;
            yield return Value(new() { Key = WorldFrame.UpscalerSliders[0], Value = kind }, WorldFrame.UpscalerSliders[1], scale);
        }
    }

    /// <summary>
    /// A value set while <paramref name="when"/> holds.
    /// </summary>
    static SettingsPresetValue Value(SettingCondition when, string key, float value) => new() { When = when, Key = key, Value = value };
}
