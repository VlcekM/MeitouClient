using Meitou.Game.Rendering.Frame;
using Meitou.Localisation;

namespace Meitou.Game.Settings;

/// <summary>
/// The Graphics tabs (and Advanced's Squad XP) as features (docs/native-ui.md "Settings"): each feature is one header row (its switch, or a title when it has none) with its
/// own settings folded under it, closed until opened. Settings in no group stay rows of their own.
/// </summary>
sealed class FeatureGrouping(SettingsMenu menu)
{
    #region Features

    /// <summary>
    /// A feature: the setting heading it (its switch or slider, by label) or a <see cref="Title"/> when nothing heads it, and its members' labels.
    /// <see cref="LauncherHeader"/>: the launcher's heading where it differs (the technique choice, which the game's menu shows as the effect's
    /// switch and a technique row).
    /// </summary>
    internal sealed record FeatureGroup(string Id, string? Header, string[] Members, string? Title = null, string Hint = "",
        string? LauncherHeader = null);

    /// <summary>
    /// The group of the race switches (every <c>race:</c> setting is in it).
    /// </summary>
    const string SkinGroup = "Skin";

    /// <summary>
    /// The features, in the Graphics tabs' order (then the Advanced page's): each group's id, heading setting, members, title and hint.
    /// </summary>
    internal static readonly FeatureGroup[] FeatureGroups =
    [
        // Display
        new("Upscaling", WorldFrame.UpscalerSliders[0], [WorldFrame.UpscalerSliders[1], WorldFrame.UpscalerSliders[2], WorldFrame.DlssPresetSlider,
            WorldFrame.FsrVersionSlider, WorldFrame.Fsr4VariantSlider, WorldFrame.SmaaQualitySlider]),
        new("HDR output", "hdr", ["hdrPaperNits", "hdrPeakNits"]),

        // Lighting: the shadows first (the sun's switch heads them; the lamps' and the contact shadows are inside)
        new("Shadows", WorldFrame.SunShadowsChoice, [SettingsMenu.TechniqueKey(WorldFrame.SunShadowsChoice), WorldFrame.TracedGrassSwitch,
            "Light through grass", WorldFrame.SunSizeSlider,
            WorldFrame.ShadowDistanceSlider, WorldFrame.ShadowMapSlider, WorldFrame.ShadowFilterSlider, WorldFrame.ShadowCascadesSlider,
            WorldFrame.SimpleShadowsSwitch, "Contact shadows", "Moving shadows", "Lamp shadows"]),
        new("Soft grazing sun", "Soft grazing sun", []),
        new("PBR highlights", "PBR highlights", []),
        new("Linear lighting", "Linear lighting", []),
        new("Fires by day", "Fires by day", []),
        new("Indirect light", "Indirect light", [SettingsMenu.TechniqueKey(WorldFrame.GiChoice), "Indoor GI", WorldFrame.GiRelocateSwitch,
            WorldFrame.GiCloudShadowsSwitch, WorldFrame.GiCacheSwitch, WorldFrame.GiRaysSwitch, WorldFrame.GiCharactersSwitch,
            WorldFrame.GiBounceIntensitySlider, WorldFrame.GiBounceSaturationSlider],
            LauncherHeader: WorldFrame.GiChoice),
        new("Ambient occlusion", "Ambient occlusion", [SettingsMenu.TechniqueKey(WorldFrame.OcclusionChoice), WorldFrame.GtaoQualitySlider],
            LauncherHeader: WorldFrame.OcclusionChoice),
        new("Light shafts", "Light shafts", [
            "Light shafts strength", "Light shafts air (0 = none)", "Light shafts air at dawn and dusk (x)", WorldFrame.ShaftQualitySlider]),
        new("Planetshine", "Planetshine", ["Planetshine strength (x physical)"]),
        new(WorldFrame.SunStrengthSlider, WorldFrame.SunStrengthSlider, []),
        new("Ambient light", null, ["Ambient light strength (1 = game)", "Night ambient light strength (1 = 1.2x game)"],
            "Ambient light", "Controls sky light in shade, at night and indoors."),

        // Water & reflections
        new("Water", "Water", ["Water clarity x (Meitou)", "Far water clarity (Meitou)", "Water see-through distance (Meitou, game 4000)",
            WorldFrame.WaterReflectionSlider, WorldFrame.ReflectionRangeSlider, WorldFrame.ReflectionSamplesSlider, WorldFrame.WaterGridSlider,
            WorldFrame.WaterOceanSlider, WorldFrame.WaveScaleSlider]),
        new("Water contact foam, wakes and ripples", "Water contact foam, wakes and ripples", []),
        new("Water surface shadows", "Water surface shadows", []),
        new("Physical water shading", "Physical water shading", []),
        new("Clouds in water reflections", "Clouds in water reflections", []),
        new("Optical wave caustics", "Optical wave caustics", []),
        new("Water algae and scum", "Water algae and scum", []),
        new("Underwater view", "Underwater view", []),
        new("Reflections", "Reflections", []),

        // Terrain
        new("Terrain detail", null, ["Terrain detail: error px (less = finer)", WorldFrame.MaterialDistanceSlider], "Terrain detail",
            "Controls how finely terrain shape and ground textures are drawn at a distance."),
        new("Terrain relief", null, ["Ground parallax", WorldFrame.GroundParallaxDepthSlider, "Ground parallax distance (m)",
            "Ground displacement (tessellation)", "Ground displacement distance (m)", "Ground relief depth (cm, typical ground)",
            WorldFrame.GroundReliefQualitySlider, "Rock smoothing (tessellation)"],
            "Terrain relief", "Adds ground depth and smoother rocks and hills using tessellation and parallax."),
        new("Ground trails", "Ground trails", []),
        new("Ground normal maps", "Ground normal maps", []),
        new("Ground blend", "Ground blend", []),

        // Vegetation
        new("Foliage ranges", "Foliage ranges", ["Foliage draw distance x", "Foliage LOD distance x (lod Meitou)", "Large foliage range (F6 Meitou)",
            "Medium foliage range", "Small foliage range", "Grass draw distance x", WorldFrame.GrassDensitySlider, "Foliage levels"]),
        new("Far impostors", "Far impostors", ["Impostor distance (F7 Meitou)", "Large impostor distance (F7 Meitou)",
            WorldFrame.ImpostorBudgetSlider, WorldFrame.ImpostorVegetationSwitch, WorldFrame.ImpostorRocksSwitch,
            WorldFrame.ImpostorRuinsSwitch, WorldFrame.ImpostorDebrisSwitch, WorldFrame.ImpostorResourcesSwitch]),
        new(WorldFrame.GrassCoverSwitch, WorldFrame.GrassCoverSwitch, []),
        new("Interactive grass", "Interactive grass", []),
        new(WorldFrame.NearTreeFadeSwitch, WorldFrame.NearTreeFadeSwitch, [WorldFrame.NearTreeFadeDistanceSlider]),

        // Objects
        new("Draw distances", "Draw distances", [WorldFrame.ObjectDistanceSlider, "Landmark distance (Meitou)", WorldFrame.SkylinkSlider,
            "Distant towns (zones)", "Object LOD distance x"]),
        new("Mesh welding", "Mesh welding", []),
        new("Metal on buildings", "Metal on buildings", []),
        new("Glass bottles", "Glass bottles", []),

        // Characters: the skin switch, then one row per race (added by Entries)
        new(SkinGroup, "Skin", []),
        new("Advanced materials", "Advanced materials", [WorldFrame.MaterialHairSwitch, WorldFrame.MaterialClothSwitch, WorldFrame.MaterialSkinSwitch,
            WorldFrame.MaterialEyesSwitch, WorldFrame.MaterialMetalSwitch, WorldFrame.MaterialPolishSwitch, WorldFrame.MaterialBeadsSwitch]),
        new(WorldFrame.HairFittingSwitch, WorldFrame.HairFittingSwitch, []),
        new("Blood on weapons and gear", "Blood on weapons and gear", []),
        new("Blood cells", "Blood cells", []),
        new("Blood on surfaces", "Blood on surfaces", []),
        new("Bolt tracers", "Bolt tracers", []),
        new("Full-body IK", "Full-body IK", []),

        // Sky & weather
        new("Haze", null, [WorldFrame.HazeStrengthSlider, WorldFrame.HazeDistanceSlider, WorldFrame.VolumetricHazeSwitch,
            WorldFrame.VolumetricHazeDayStrengthSlider, WorldFrame.VolumetricHazeNightStrengthSlider],
            "Haze", "Controls atmospheric haze strength, distance and optional volumetric scattering."),
        new("Clouds", "Clouds", [WorldFrame.CloudHeightSlider, "Cloud shadows", "Cloud shadows in fog"]),
        new("High Altitude Clouds", "High Altitude Clouds", WorldFrame.HighCloudSliders),
        new("Weather particles", WorldFrame.ParticleSliders[0], [WorldFrame.ParticleSliders[1]]),
        new("Fog", "Fog", []),
        new("Lit dust", "Lit dust", []),
        new(WorldFrame.WetWorldSwitch, WorldFrame.WetWorldSwitch, []),

        // Colour
        new(WorldFrame.ExposureSlider, WorldFrame.ExposureSlider, []),
        new("Tone map and grade", "Tone map and grade", [
            WorldFrame.ToneMapSlider, WorldFrame.ToneMixSlider,
            WorldFrame.ToneToeSlider, WorldFrame.ToneSlopeSlider, WorldFrame.ToneShoulderSlider,
            WorldFrame.GradingSlider,
            WorldFrame.GradeSaturationSlider, WorldFrame.GradeContrastSlider,
            WorldFrame.GradeShadowsSlider, WorldFrame.GradeHighlightsSlider]),
        new("Adaptive exposure", "Adaptive exposure", [WorldFrame.AdaptiveExposureSlider]),
        new("Night grading", "Night grading", ["Night grading strength (0 = game)"]),

        // Post FX
        new(WorldFrame.BloomSwitch, WorldFrame.BloomSwitch, [WorldFrame.BloomStrengthSlider]),
        new(WorldFrame.DepthOfFieldSwitch, WorldFrame.DepthOfFieldSwitch, [WorldFrame.DofApertureSlider, WorldFrame.CameraEffectsSwitch]),
        new(WorldFrame.VignetteSwitch, WorldFrame.VignetteSwitch, [WorldFrame.VignetteStrengthSlider]),
        new(WorldFrame.FilmGrainSwitch, WorldFrame.FilmGrainSwitch, [WorldFrame.GrainStrengthSlider]),
        new(WorldFrame.LetterboxSwitch, WorldFrame.LetterboxSwitch, [WorldFrame.LetterboxAspectSlider]),
        new("Heat haze", "Heat haze", ["Heat haze strength (1 = game)"]),

        // Advanced: each skill's own multiplier under Squad XP
        new("Squad XP", "Squad XP", SkillXp.Rows),
    ];

    /// <summary>
    /// The features among a launcher section's <paramref name="keys"/> (docs/launcher.md "Graphics"), by the keys their settings are saved under.
    /// </summary>
    internal static List<global::Meitou.Settings.SettingsGroup> LauncherGroups(IReadOnlyCollection<string> keys)
    {
        string? Key(string label) =>
            keys.Contains(label)
                ? label
                : keys.Contains(SettingsMenu.SwitchKeyPrefix + label)
                    ? SettingsMenu.SwitchKeyPrefix + label
                    : null;

        return [.. FeatureGroups
            .Select(g => new global::Meitou.Settings.SettingsGroup
            {
                Header = (g.LauncherHeader ?? g.Header) is { } header ? Key(header) : null,
                Title = g.Title ?? g.Id,
                Description = g.Hint,
                Members = [.. g.Members.Select(Key).OfType<string>()],
            })
            .Where(g => g.Members.Count > 0)];
    }

    /// <summary>
    /// Where a Graphics row stands on its tab, in both menus: its feature's place in <see cref="FeatureGroups"/>, the rows of no feature after every
    /// feature (within each, the catalogue's order). <paramref name="label"/> without the switch key's prefix.
    /// </summary>
    internal static int GroupRank(string label)
    {
        int i = Array.FindIndex(FeatureGroups, g => g.Header == label || g.LauncherHeader == label || InGroup(g, label));
        return i < 0 ? FeatureGroups.Length : i;
    }

    /// <summary>
    /// Whether setting <paramref name="raw"/> is a member of <paramref name="g"/> (a race switch of the Skin group too).
    /// </summary>
    static bool InGroup(FeatureGroup g, string raw) =>
        g.Members.Contains(raw) || g.Id == SkinGroup && raw.StartsWith("race:", StringComparison.Ordinal);

    #endregion

    #region Open state

    /// <summary>
    /// The groups the player opened (this session).
    /// </summary>
    internal readonly HashSet<string> OpenGroups = [];

    /// <summary>
    /// Opens or closes group <paramref name="id"/> and drops the keyboard focus.
    /// </summary>
    internal void ToggleGroup(string id)
    {
        if (!OpenGroups.Remove(id)) OpenGroups.Add(id);
        menu.Focus = -1;
    }

    /// <summary>
    /// Opens or closes every feature among <paramref name="rows"/> that has settings to fold (Expand all, Collapse all) and drops the keyboard focus.
    /// </summary>
    internal void FoldAll(IEnumerable<SettingsMenu.Entry> rows, bool open)
    {
        foreach (var id in rows.Where(r => r.Open is not null).Select(r => r.GroupId).OfType<string>())
        {
            if (open) OpenGroups.Add(id);
            else OpenGroups.Remove(id);
        }

        menu.Focus = -1;
    }

    /// <summary>
    /// Opens groups <paramref name="ids"/> (the settings showcase).
    /// </summary>
    internal void ShowcaseOpen(params string[] ids)
    {
        foreach (var id in ids)
        {
            OpenGroups.Add(id);
        }
    }

    #endregion

    #region Rows

    /// <summary>
    /// Stripped member and switch labels produced by <see cref="SettingsMenu.Label(string)"/> and <see cref="WithinGroup"/> that do not appear as
    /// standalone literals elsewhere, marked for MEI0002 across all catalogs.
    /// </summary>
    internal static readonly string[] StrippedLabels =
    [
        Loc.Mark("Technique"), Loc.Mark("Air"), Loc.Mark("Air at dawn and dusk"),
        Loc.Mark("Clarity multiplier"), Loc.Mark("See-through distance"), Loc.Mark("Reflection"),
        Loc.Mark("Grid segments"), Loc.Mark("Wave resolution"), Loc.Mark("Wave scale multiplier"),
        Loc.Mark("Ground displacement"), Loc.Mark("Rock smoothing"), Loc.Mark("Aspect"),
    ];

    /// <summary>
    /// A tab's rows as features: each group's header where its first row was, its members under it while it is open; the rest as they were.
    /// </summary>
    internal List<SettingsMenu.Entry> Grouped(List<SettingsMenu.Entry> rows)
    {
        var output = new List<SettingsMenu.Entry>();
        var done = new HashSet<string>();
        foreach (var row in rows)
        {
            var group = row.Raw is not { } raw ? null : FeatureGroups.FirstOrDefault(g => g.Header == raw || InGroup(g, raw));
            if (group is null)
            {
                output.Add(row);
                continue;
            }

            if (!done.Add(group.Id)) continue;

            // In the group's own order (the races after it), named without the feature's name they repeat ("Light shafts strength" is "Strength").
            var members = rows.Where(r => r.Raw is { } m && InGroup(group, m))
                .OrderBy(r => Array.IndexOf(group.Members, r.Raw) is var i and >= 0 ? i : int.MaxValue).ToList();
            var foundHeader = rows.FirstOrDefault(r => r.Raw == group.Header);
            if ((group.Header is not null && foundHeader is null) || (group.Header is null && members.Count <= 1))
            {
                output.AddRange(members);
                continue;
            }

            var header = foundHeader ?? new SettingsMenu.Entry(group.Title ?? group.Id, group.Hint);
            bool open = OpenGroups.Contains(group.Id);
            var resets = new[] { header }.Concat(members).Where(m => m.Changed).Select(m => m.Reset).OfType<Action>().ToList();
            output.Add(header with
            {
                Open = members.Count > 0 ? open : null,
                GroupId = group.Id,
                Changed = header.Changed || members.Any(m => m.Changed),
                Reset = resets.Count > 0 ? () => { foreach (var reset in resets) reset(); }
                : null,
            });

            string name = header.Label;
            // A member that sits under another already (a mode's custom value) goes one step further in.
            if (open) output.AddRange(members.Select(m => m with { Depth = m.Depth + 1, Label = WithinGroup(m.Label, name) }));
        }

        return output;
    }

    /// <summary>
    /// A member's <paramref name="label"/> without the feature's name it starts with ("Light shafts strength" in Light shafts is "Strength"); whole
    /// in a language that has the whole label, where the rest alone may be another word (a stat's "Strength").
    /// </summary>
    static string WithinGroup(string label, string group) =>
        label.Length > group.Length + 1 && label.StartsWith(group + " ", StringComparison.OrdinalIgnoreCase) && Loc.Tr(label) == label
            ? char.ToUpperInvariant(label[group.Length + 1]) + label[(group.Length + 2)..]
            : label;

    #endregion
}
