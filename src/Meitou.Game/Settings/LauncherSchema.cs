using System.Text.Json;
using Meitou.Data.World;
using Meitou.Game.Host;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Post;
using Meitou.Game.Rendering.Shadows;
using Meitou.Game.Rendering.Sky;
using Meitou.Game.Rendering.Water;
using Meitou.Localisation;
using Meitou.Settings;

namespace Meitou.Game.Settings;

/// <summary>
/// The settings the launcher's Graphics page shows (docs/launcher.md "Graphics"), written by <c>--settings-schema &lt;file&gt;</c> into each
/// release (tools/scripts/package-release.ps1). The keys are the ones this release saves under, so a renamed setting renames its launcher row.
/// Every Tab panel slider and switch is listed, on the page the game's settings menu puts it (<see cref="SettingsMenu.Section"/>).
/// It is also the catalogue the game's own Display and Graphics pages draw their rows from (<see cref="Find"/>, <see cref="Order"/>: name, range,
/// scale direction, value text, choices, impact and order), so the launcher and the game show the same settings the same way.
/// </summary>
static class LauncherSchema
{
    /// <summary>
    /// A three-level choice's names.
    /// </summary>
    static readonly string[] LowMediumHigh = ["Low", "Medium", "High"];

    /// <summary>
    /// The names a setting's <see cref="SettingDescription.Renderer"/> takes.
    /// </summary>
    internal const string VulkanRenderer = "vulkan", MetalRenderer = "metal";
    /// <summary>
    /// The launcher's Full screen hint: borderless or, on Vulkan with <see cref="ExclusiveHint"/>'s switch, exclusive.
    /// </summary>
    const string FullScreenHint = "Fill the monitor with the game.";
    /// <summary>
    /// The launcher's Exclusive full screen hint (the game's Display page has the choice and the Resolution row).
    /// </summary>
    const string ExclusiveHint =
        "Switches the monitor to the game's resolution instead of using a borderless window. Use this if borderless doesn't work well for you.";

    /// <summary>
    /// The switches that do nothing on Metal, whose menu has no row for them either (<see cref="Has"/>): those that need tessellation shaders
    /// (docs/metal-backend.md "Tessellation"), and those whose pass its post chain does not have (docs/render-post.md "Bloom", "Contact shadows").
    /// </summary>
    static readonly string[] VulkanSwitches =
        [WorldFrame.GroundDisplaceSwitch, WorldFrame.RockSmoothingSwitch, WorldFrame.BloomSwitch, "Contact shadows"];

    /// <summary>
    /// The schema key of a <see cref="UserConfig"/> property: its name in camel case.
    /// </summary>
    static string Key(string property) => JsonNamingPolicy.CamelCase.ConvertName(property);

    /// <summary>
    /// A Graphics slider's description: the label as key, its name, hint, range, step, shown default and impact.
    /// </summary>
    static SettingDescription Graphics(string label, float min, float max, float step, float shown) => new()
    {
        Key = label,
        Graphics = true,
        Kind = SettingKind.Slider,
        Name = SettingsMenu.Label(label),
        Description = SettingHints.SliderHint(label),
        Min = min,
        Max = max,
        Step = step,
        Shown = shown,
        Impact = LookPresets.ImpactOf(label),
    };

    /// <summary>
    /// The Tab panel sliders (WorldFrame.CreateSettingsPanel) with their ranges; the game clamps a saved value to its slider.
    /// </summary>
    static IEnumerable<SettingDescription> GraphicsSliders() =>
    [
        Graphics(WorldFrame.CharacterTextureQualitySlider, 0, Data.Textures.TextureQuality.Maximum, 1, 0) with
            { Labels = [.. Data.Textures.TextureQuality.Labels], Reversed = true },
        Graphics(WorldFrame.TerrainTextureQualitySlider, 0, Data.Textures.TextureQuality.Maximum, 1, 0) with
            { Labels = [.. Data.Textures.TextureQuality.Labels], Reversed = true },
        Graphics(WorldFrame.ObjectTextureQualitySlider, 0, Data.Textures.TextureQuality.Maximum, 1, 0) with
            { Labels = [.. Data.Textures.TextureQuality.Labels], Reversed = true },
        Graphics(WorldFrame.FilteringSlider, 0, 4, 1, 4) with { Name = "Texture filtering", Labels = ["1x", "2x", "4x", "8x", "16x"] },
        // The Vulkan renderer's anti-aliasing and upscaling; Metal has its own rows (MetalUpscalingSettings).
        Graphics(WorldFrame.UpscalerSliders[0], 0, 5, 1, 3) with
            { Name = "Anti-aliasing/upscaling", Labels = ["Off", "FXAA", "SMAA", "TAA", "FSR", "DLSS"], Renderer = VulkanRenderer },
        Graphics(WorldFrame.DlssPresetSlider, 0, UpscaleOptions.DlssPresets.Length - 1, 1, 0) with
        {
            Labels = [.. UpscaleOptions.DlssPresets.Select(p => p.Name)],
            ShownWhen = new() { Key = WorldFrame.UpscalerSliders[0], Value = 5 },   // anti-aliasing at DLSS
            Renderer = VulkanRenderer,
        },
        Graphics(WorldFrame.FsrVersionSlider, 0, UpscaleOptions.FsrVersions.Length - 1, 1, 0) with   // at Auto, the options' default
        {
            Labels = [.. UpscaleOptions.FsrVersions.Select(f => f.Name)],
            ShownWhen = new() { Key = WorldFrame.UpscalerSliders[0], Value = 4 },   // anti-aliasing at FSR
            Renderer = VulkanRenderer,
        },
        Graphics(WorldFrame.Fsr4VariantSlider, 0, UpscaleOptions.Fsr4Variants.Length - 1, 1, 0) with   // at the library's choice
        {
            Labels = [.. UpscaleOptions.Fsr4Variants.Select(f => f.Name)],
            ShownWhen = new() { Key = WorldFrame.UpscalerSliders[0], Value = 4,   // anti-aliasing at FSR
                And = new() { Key = WorldFrame.FsrVersionSlider, Value = 2, Not = true } },   // not at FSR 3.1
            Renderer = VulkanRenderer,
        },
        Graphics(WorldFrame.SmaaQualitySlider, 0, PostOptions.MaxSmaaQuality, 1, 2) with
        {
            Labels = [.. LowMediumHigh, "Ultra"],
            ShownWhen = new() { Key = WorldFrame.UpscalerSliders[0], Value = 2 },   // anti-aliasing at SMAA
            Renderer = VulkanRenderer,
        },
        // The render scale with an upscaler or none (plain scaling); FXAA and SMAA render at native size.
        Graphics(WorldFrame.UpscalerSliders[1], 0.33f, 1, 0.01f, Percent(UpscaleOptions.DefaultScale)) with
            { Scale = 100, Suffix = " %", Modes = RenderScaleModes(), ShownWhen = AntiAliasingNot(1, 2), Renderer = VulkanRenderer },
        Graphics(WorldFrame.UpscalerSliders[2], 0, 1, 0.01f, new UpscaleOptions().Sharpness) with
            { Format = "0.00", ShownWhen = AntiAliasingNot(0, 1, 2), Renderer = VulkanRenderer },   // the upscalers' sharpening
        // World
        Graphics(WorldFrame.ObjectDistanceSlider, 1000, 400000, 100, Enhancements.MeitouObjectDistance) with { Logarithmic = true },
        Graphics(WorldFrame.LandmarkDistanceSlider, 1000, 400000, 100, Enhancements.MeitouLandmarkDistance) with { Logarithmic = true },
        Graphics(WorldFrame.SkylinkSlider, 0, 1, 1, 1) with
            { Labels = ["Off", "On"], ShownWhen = new() { Key = SettingsMenu.SwitchKey("Draw distances"), Value = 1 } },
        Graphics(WorldFrame.DistantTownsSlider, 0, ObjectRanges.MaxDistantTownRangeZones * 10, 1, ObjectRanges.MaxDistantTownRangeZones) with
            { Suffix = Loc.Mark(" zones") },
        Graphics(WorldFrame.CharacterDistanceSlider, Rendering.Characters.CharacterRenderer.MinDrawDistance,
            Rendering.Characters.CharacterRenderer.MaxDrawDistance, 50, GameplaySettings.DefaultNpcRange),
        Multiplier(WorldFrame.ObjectLodSlider, 0.25f, 4, 1),
        // Fewer pixels of error are finer: drawn mirrored, so right is more detail.
        Graphics(WorldFrame.TerrainErrorSlider, 4, 32, 0.1f, Enhancements.MeitouTerrainPixelError) with
            { Logarithmic = true, Format = "0.0", Suffix = " px", Reversed = true },
        Multiplier(WorldFrame.FoliageDistanceSlider, 0.25f, 80, Rendering.Foliage.FoliageRenderer.DefaultRange),
        Multiplier(WorldFrame.FoliageLodSlider, 0.25f, 8, 1),
        Graphics(WorldFrame.LargeFoliageRangeSlider, 1000, 120000, 50, FoliageSizes.DefaultLargeRange) with { Logarithmic = true },
        Graphics(WorldFrame.MediumFoliageRangeSlider, 400, 80000, 50, FoliageSizes.DefaultMediumRange) with { Logarithmic = true },
        Graphics(WorldFrame.SmallFoliageRangeSlider, 200, 40000, 50, FoliageSizes.DefaultSmallRange) with { Logarithmic = true },
        Graphics(WorldFrame.ImpostorDistanceSlider, 500, 40000, 50, Rendering.Foliage.FoliageRenderer.DefaultImpostorDistance) with
            { Logarithmic = true },
        Graphics(WorldFrame.LargeImpostorDistanceSlider, 500, 40000, 50, Rendering.Foliage.FoliageRenderer.DefaultLargeImpostorDistance) with
            { Logarithmic = true },
        Graphics(WorldFrame.ImpostorBudgetSlider, 0, 2048, 16, 0) with
            { Suffix = " MB", OffBelow = WorldFrame.ImpostorBudgetFloor, OffText = "Automatic" },
        Multiplier(WorldFrame.GrassDistanceSlider, 0.25f, 80, Rendering.Foliage.FoliageRenderer.DefaultGrassRange),
        Graphics(WorldFrame.GrassDensitySlider, 0.1f, 2, 0.05f, 1) with { Format = "0.00", Suffix = "x" },
        Graphics(WorldFrame.NearTreeFadeDistanceSlider, Rendering.Foliage.FoliageNearFade.MinDistance / 10,
            Rendering.Foliage.FoliageNearFade.MaxDistance / 10, 1, Rendering.Foliage.FoliageNearFade.DefaultDistance / 10) with
            { Suffix = " m", Logarithmic = true },
        Graphics(WorldFrame.MaterialDistanceSlider, 2000, 100000, 500, 30000) with { Logarithmic = true },
        Graphics(WorldFrame.GroundReliefQualitySlider, 0, 2, 1, 2) with { Labels = LowMediumHigh },
        Graphics(WorldFrame.GroundReliefDepthSlider, 0, 80, 0.5f, 20) with { Format = "0.0", Suffix = " cm" },
        Graphics(WorldFrame.GroundDisplaceDistanceSlider, 10, 200, 1, 100) with { Suffix = " m", Renderer = VulkanRenderer },
        Graphics(WorldFrame.GroundParallaxDepthSlider, 10, 200, 5, 100) with { Suffix = " %" },
        Graphics(WorldFrame.GroundParallaxDistanceSlider, 10, 150, 1, 60) with { Suffix = " m" },
        Graphics(WorldFrame.BloodDrawsSlider, Rendering.Terrain.TerrainDecalRenderer.MinSurfaceDraws,
            Rendering.Terrain.TerrainDecalRenderer.MaxSurfaceDraws, 64, Rendering.Terrain.TerrainDecalRenderer.DefaultSurfaceDraws),
        // Water
        Graphics(WorldFrame.WaterReflectionSlider, 0, 4, 1, 4) with { Labels = ["Off", "Landscape", "Characters", "Buildings", "Everything"] },
        Multiplier(WorldFrame.ReflectionRangeSlider, 0.1f, 50, WorldGpuBuilder.ReflectionRange),
        Graphics(WorldFrame.ReflectionSamplesSlider, 0, 3, 1, 2) with { Labels = ["Off", "2x", "4x", "8x"] },
        // The Meitou water's own rows: shown while the water is Meitou (the Faithful water has no grid, wave maps or sea).
        Graphics(WorldFrame.WaterGridSlider, 64, 1024, 64, WaterRenderer.DefaultGridSegments) with
            { Logarithmic = true, ShownWhen = MeitouWater() },
        Graphics(WorldFrame.WaterOceanSlider, 0, 1, 1, 1) with { Labels = ["128", "256"], ShownWhen = MeitouWater() },
        Multiplier(WorldFrame.WaveScaleSlider, 0, WaveSet.MaxSeaScale, 1) with
            { Step = 0.1f, Format = "0.0", ShownWhen = MeitouWater() },
        Multiplier(WorldFrame.WaterClaritySlider, 0.25f, 8, 0.5f) with { ShownWhen = MeitouWater() },
        Graphics(WorldFrame.FarWaterClaritySlider, 0, 1, 0.01f, 0.25f) with { Format = "0.00", ShownWhen = MeitouWater() },
        Graphics(WorldFrame.WaterClearDistanceSlider, 1000, 100000, 100, 10000) with
            { Logarithmic = true, ShownWhen = MeitouWater() },
        // Lighting: the technique choices first (WorldFrame.AddChoiceSliders), their defaults as a fresh WorldOptions' switches have them
        Graphics(WorldFrame.SunShadowsChoice, 0, 3, 1, ChoiceDefault(WorldFrame.SunShadowsChoice)) with
            { Labels = ["Off", "Faithful cascades", "Meitou cascades", "Traced (ray tracing)"] },
        Graphics(WorldFrame.OcclusionChoice, 0, 2, 1, ChoiceDefault(WorldFrame.OcclusionChoice)) with
            { Name = "Ambient occlusion", Labels = ["Off", "SSAO", "GTAO"] },
        Graphics(WorldFrame.GiChoice, 0, 2, 1, ChoiceDefault(WorldFrame.GiChoice)) with
            { Labels = ["Off (flat ambient)", "Probes (ray tracing)", "Probes + hybrid cache"] },
        Graphics(WorldFrame.ShadowDistanceSlider, KenshiShadows.MinRange * 0.9f, 200000, 100, Enhancements.MeitouShadowRange) with
            { Logarithmic = true, OffBelow = KenshiShadows.MinRange },
        Graphics(WorldFrame.ShadowMapSlider, 0, 2, 1, 2) with
            { Labels = [.. KenshiShadows.QualitySizes.Select((s, i) => $"{LowMediumHigh[i]} · {s}")] },
        Graphics(WorldFrame.ShadowFilterSlider, 0, 2, 1, 2) with { Labels = LowMediumHigh },
        Graphics(WorldFrame.SunSizeSlider, 1, 8, 0.1f, 1) with { Format = "0.0", Suffix = "x", ShownWhen = SunTraced() },
        Graphics(WorldFrame.ShadowCascadesSlider, ShadowPass.MinCascadeSetting, ShadowPass.MaxCascadeSetting, 1, MeitouShadowFit.DefaultCascades),
        Graphics(WorldFrame.HazeStrengthSlider, 0, 3, 0.01f, Enhancements.MeitouHazeStrength) with { Format = "0.00" },
        Graphics(WorldFrame.HazeDistanceSlider, 10000, 1000000, 1000, 250000) with { Logarithmic = true },
        Graphics(WorldFrame.VolumetricHazeDayStrengthSlider, 0, 3, 0.05f, Enhancements.MeitouVolumetricHazeDayStrength) with
            { Format = "0.00", Suffix = "x", ShownWhen = VolumetricHazeOn() },
        Graphics(WorldFrame.VolumetricHazeNightStrengthSlider, 0, 3, 0.05f, Enhancements.MeitouVolumetricHazeNightStrength) with
            { Format = "0.00", Suffix = "x", ShownWhen = VolumetricHazeOn() },
        Graphics(WorldFrame.PlanetshineStrengthSlider, 0, 200, 1, Enhancements.MeitouPlanetshineStrength),
        Graphics(WorldFrame.GiBounceIntensitySlider, 0, 4, 0.05f, Rendering.Gi.GiProbes.DefaultBounceIntensity) with { Format = "0.00" },
        Graphics(WorldFrame.GiBounceSaturationSlider, 0, 3, 0.05f, Rendering.Gi.GiProbes.DefaultBounceSaturation) with { Format = "0.00" },
        Graphics(WorldFrame.CloudHeightSlider, VolumetricClouds.MinBottom, VolumetricClouds.MaxBottom, 100, VolumetricClouds.Bottom) with
            { Logarithmic = true },
        Graphics(WorldFrame.HighCloudAmountSlider, 0, 100, 5, HighClouds.DefaultAmount),
        Graphics(WorldFrame.HighCloudDensitySlider, 0, 100, 5, HighClouds.DefaultDensity),
        Graphics(WorldFrame.HighCirrusAmountSlider, 0, 100, 5, HighClouds.DefaultCirrusAmount),
        Graphics(WorldFrame.HighCirrusDensitySlider, 0, 100, 5, HighClouds.DefaultCirrusDensity),
        Graphics(WorldFrame.SunStrengthSlider, 0, 5, 0.05f, 1) with { Format = "0.00" },
        Graphics(WorldFrame.AmbientStrengthSlider, 0, 3, 0.05f, 1) with { Format = "0.00" },
        Graphics(WorldFrame.NightAmbientStrengthSlider, 0, 5, 0.05f, Rendering.Sky.SkyRenderer.DefaultNightAmbientStrength) with { Format = "0.00" },
        Graphics(WorldFrame.ShaftStrengthSlider, 0, 1, 0.05f, new PostOptions().ShaftStrength) with { Format = "0.00" },
        Graphics(WorldFrame.ShaftAirSlider, 0, 4, 0.05f, 1) with { Format = "0.00" },
        Multiplier(WorldFrame.ShaftAirDawnSlider, 0, 6, 1) with { Step = 0.1f, Format = "0.0" },
        Graphics(WorldFrame.ShaftQualitySlider, 0, PostOptions.MaxShaftQuality, 1, 2) with { Labels = [.. LowMediumHigh, "Ultra"] },
        Graphics(WorldFrame.GtaoQualitySlider, 0, 2, 1, 1) with { Labels = LowMediumHigh },
        // Effects
        Graphics(WorldFrame.ParticleSliders[0], 0, 4, 1, 3) with
        {
            Name = "Weather particles",
            Labels = ["Off", "Quarter resolution", "Half resolution", "Automatic", "Full resolution"],
        },
        Graphics(WorldFrame.ParticleSliders[1], 0.1f, 1, 0.05f, 1) with { Format = "0.00", Suffix = "x" },
        Graphics(WorldFrame.ExposureSlider, 0.25f, 4, 0.05f, 1) with { Format = "0.00" },
        Graphics(WorldFrame.ToneMapSlider, 1, 5, 1, (int)ToneMapOperator.Hybrid) with
            { Labels = ["Shoulder", "ACES", "Hybrid", "AgX", "Custom"] },
        Graphics(WorldFrame.ToneMixSlider, 0, 1, 0.05f, 0.75f) with
        {
            Format = "0.00",
            ShownWhen = new() { Key = WorldFrame.ToneMapSlider, Value = (int)ToneMapOperator.Hybrid },
        },
        Graphics(WorldFrame.ToneToeSlider, 0, 1, 0.01f, PostOptions.DefaultToneToe) with
        {
            Format = "0.00",
            ShownWhen = new() { Key = WorldFrame.ToneMapSlider, Value = (int)ToneMapOperator.Custom },
        },
        Graphics(WorldFrame.ToneSlopeSlider, 0.5f, 2, 0.01f, PostOptions.DefaultToneSlope) with
        {
            Format = "0.00",
            ShownWhen = new() { Key = WorldFrame.ToneMapSlider, Value = (int)ToneMapOperator.Custom },
        },
        Graphics(WorldFrame.ToneShoulderSlider, 0, 1, 0.01f, PostOptions.DefaultToneShoulder) with
        {
            Format = "0.00",
            ShownWhen = new() { Key = WorldFrame.ToneMapSlider, Value = (int)ToneMapOperator.Custom },
        },
        Graphics(WorldFrame.GradingSlider, 0, 1, 1, 1) with { Name = "Colour grading", Labels = ["Off", "On"] },
        Graphics(WorldFrame.GradeSaturationSlider, 0, 2, 0.01f, PostOptions.Saturation) with
        {
            Format = "0.00",
            ShownWhen = new() { Key = WorldFrame.GradingSlider, Value = 1 },
        },
        Graphics(WorldFrame.GradeContrastSlider, 0.5f, 2, 0.01f, PostOptions.Contrast) with
        {
            Format = "0.00",
            ShownWhen = new() { Key = WorldFrame.GradingSlider, Value = 1 },
        },
        Graphics(WorldFrame.GradeShadowsSlider, -0.5f, 0.5f, 0.01f, 0) with
        {
            Format = "0.00",
            ShownWhen = new() { Key = WorldFrame.GradingSlider, Value = 1 },
        },
        Graphics(WorldFrame.GradeHighlightsSlider, -0.5f, 0.5f, 0.01f, 0) with
        {
            Format = "0.00",
            ShownWhen = new() { Key = WorldFrame.GradingSlider, Value = 1 },
        },
        Graphics(WorldFrame.HeatHazeStrengthSlider, 0, 3, 0.05f, Enhancements.MeitouHeatHazeStrength) with { Format = "0.00" },
        Graphics(WorldFrame.NightGradeStrengthSlider, 0, 1, 0.05f, NightGrade.MeitouStrength) with { Format = "0.00" },
        Graphics(WorldFrame.AdaptiveExposureSlider, 1, 3, 0.05f, PostOptions.MeitouAdaptiveExposureStrength) with { Format = "0.00", Suffix = "x" },
        Graphics(WorldFrame.BloomStrengthSlider, 0, 0.25f, 0.005f, new PostOptions().BloomStrength) with
            { Format = "0.000", Renderer = VulkanRenderer },
        Graphics(WorldFrame.DofApertureSlider, 0.25f, 22, 0.05f, new PostOptions().DofAperture) with { Logarithmic = true, Format = "0.00" },
        Graphics(WorldFrame.VignetteStrengthSlider, 0, 1, 0.05f, new PostOptions().VignetteStrength) with { Format = "0.00" },
        Graphics(WorldFrame.GrainStrengthSlider, 0, 1, 0.05f, new PostOptions().GrainStrength) with { Format = "0.00" },
        Graphics(WorldFrame.LetterboxAspectSlider, Letterbox.MinAspect, Letterbox.MaxAspect, 0.01f, Letterbox.DefaultAspect) with { Format = "0.00" },
    ];

    /// <summary>
    /// The render scale's quality modes, lowest first: FSR's and DLSS's ratios, as the slider stores them (whole percent).
    /// </summary>
    static List<SettingMode> RenderScaleModes() =>
    [
        new() { Name = "Ultra performance", Value = Percent(1 / 3f) },
        new() { Name = "Performance", Value = Percent(0.5f) },
        new() { Name = "Balanced", Value = Percent(1 / 1.7f) },
        new() { Name = "Quality", Value = Percent(1 / 1.5f) },
        new() { Name = "Ultra quality", Value = Percent(UpscaleOptions.UltraQualityScale) },
        new()
        {
            Name = "Native",
            Value = 1,
            NamesWhen =
            [
                new() { When = new() { Key = WorldFrame.UpscalerSliders[0], Value = 5 }, Name = "DLAA" },
                new() { When = new() { Key = WorldFrame.UpscalerSliders[0], Value = 4 }, Name = "Native AA" },
            ],
        },
    ];

    /// <summary>
    /// The Metal render scale's quality modes, lowest first: the game's MetalFX presets (<c>MetalUpscaling</c>).
    /// </summary>
    static List<SettingMode> MetalScaleModes() =>
    [
        new() { Name = "Ultra performance", Value = 0.40f },
        new() { Name = "Performance", Value = 0.50f },
        new() { Name = "Balanced", Value = 0.59f },
        new() { Name = "Quality", Value = 0.67f },
        new() { Name = "Super quality", Value = 0.77f },
    ];

    /// <summary>
    /// <paramref name="scale"/> rounded to two decimals.
    /// </summary>
    static float Percent(float scale) => MathF.Round(scale * 100) / 100;

    /// <summary>
    /// A multiplier slider's description: steps of 0.05, logarithmic when its minimum is above 0, shown with an x.
    /// </summary>
    static SettingDescription Multiplier(string label, float min, float max, float shown) =>
        Graphics(label, min, max, 0.05f, shown) with { Logarithmic = min > 0, Format = "0.00", Suffix = "x" };

    /// <summary>
    /// A technique choice's value for a fresh <see cref="WorldOptions"/>'s switches (Meitou cascades, SSAO or GTAO, probes or probes + hybrid).
    /// </summary>
    static float ChoiceDefault(string choice)
    {
        var on = WorldFrame.LiveSwitches(new WorldOptions(), () => null, () => null, () => null).ToDictionary(e => e.Name, e => e.IsMeitou);

        return WorldFrame.ChoiceFromSwitches(choice, name => on.TryGetValue(name, out bool v) && v, shadows: true);
    }

    /// <summary>
    /// The anti-aliasing choice at none of <paramref name="values"/> (an older launcher, which knows no Not, shows the row).
    /// </summary>
    static SettingCondition AntiAliasingNot(params int[] values)
    {
        SettingCondition? condition = null;
        foreach (int v in values.Reverse())
            condition = new SettingCondition { Key = WorldFrame.UpscalerSliders[0], Value = v, Not = true, And = condition };

        return condition!;
    }

    /// <summary>
    /// The water switch on its Meitou side.
    /// </summary>
    static SettingCondition MeitouWater() => new() { Key = SettingsMenu.SwitchKey("Water"), Value = 1 };

    /// <summary>
    /// The volumetric haze switch on.
    /// </summary>
    static SettingCondition VolumetricHazeOn() => new() { Key = SettingsMenu.SwitchKey(WorldFrame.VolumetricHazeSwitch), Value = 1 };

    /// <summary>
    /// The sun shadows' choice at its traced position (3): at none of 0, 1 and 2 (an older launcher, which knows no Not, shows the row).
    /// </summary>
    static SettingCondition SunTraced()
    {
        const string key = WorldFrame.SunShadowsChoice;
        var notMeitou = new SettingCondition { Key = key, Value = 2, Not = true };
        var notFaithful = new SettingCondition { Key = key, Value = 1, Not = true, And = notMeitou };

        return new SettingCondition { Key = key, Value = 0, Not = true, And = notFaithful };
    }

    /// <summary>
    /// The Tab panel switches: the Faithful / Meitou ones (their state as a fresh <see cref="WorldOptions"/> has it) and the plain on/off ones.
    /// </summary>
    static IEnumerable<SettingDescription> Switches()
    {
        static SettingDescription Switch(string label, string off, string on, bool shown) => new()
        {
            Key = SettingsMenu.SwitchKeyPrefix + label,
            Graphics = true,
            Kind = SettingKind.Toggle,
            Name = SettingsMenu.Label(label),
            Description = SettingHints.ToggleHint(label),
            Off = off,
            On = on,
            Shown = shown ? 1 : 0,
            Impact = LookPresets.ImpactOf(label),
            Renderer = VulkanSwitches.Contains(label) ? VulkanRenderer : null,
        };
        // The switches a technique choice stands for are saved but not shown: the choice is their row (the launcher writes it, the game applies it
        // last).
        foreach (var e in WorldFrame.LiveSwitches(new WorldOptions(), () => null, () => null, () => null)
                     .Where(e => !LookPresets.HiddenSwitch(e.Name) && !WorldFrame.ChoiceDrivenSwitches.Contains(e.Name)))
            yield return Switch(e.Name,
                e.Optional || e.Faithful is "off" or "none" ? "Off" : $"Faithful: {e.Faithful}",
                e.Optional ? "On" : $"Meitou: {e.Meitou}",
                e.IsMeitou);

        // The hybrid GI's parts (--gi-hybrid), on at start.
        yield return Switch(WorldFrame.GiRelocateSwitch, "Off", "On", true);
        yield return Switch(WorldFrame.GiCloudShadowsSwitch, "Off", "On", true);
        yield return Switch(WorldFrame.GiCacheSwitch, "Off", "On", true);
        // The probes' rays, 32 at start.
        yield return Switch(WorldFrame.GiRaysSwitch, "32 rays", "64 rays", false);
        // The characters' traced indirect light, on at start.
        yield return Switch(WorldFrame.GiCharactersSwitch, "Off", "On", true);
        // The Advanced materials' parts, on at start.
        yield return Switch(WorldFrame.MaterialHairSwitch, "Off", "On", true);
        yield return Switch(WorldFrame.MaterialClothSwitch, "Off", "On", true);
        yield return Switch(WorldFrame.MaterialSkinSwitch, "Off", "On", true);
        yield return Switch(WorldFrame.MaterialEyesSwitch, "Off", "On", true);
        yield return Switch(WorldFrame.MaterialMetalSwitch, "Off", "On", true);
        // Polished armour (worn plate shines wherever gloss is painted), off at start.
        yield return Switch(WorldFrame.MaterialPolishSwitch, "Off", "On", false);
        yield return Switch(WorldFrame.MaterialBeadsSwitch, "Off", "On", true);
        yield return Switch(WorldFrame.TracedGrassSwitch, "Off", "On", true) with { ShownWhen = SunTraced() };
        yield return Switch(WorldFrame.GrassCoverSwitch, "Off", "Meitou: on", true);
        yield return Switch(WorldFrame.NearTreeFadeSwitch, "Off", "Meitou: on", true);
        yield return Switch(WorldFrame.ImpostorVegetationSwitch, "Off", "On", true);
        yield return Switch(WorldFrame.ImpostorRocksSwitch, "Off", "On", true);
        yield return Switch(WorldFrame.ImpostorRuinsSwitch, "Off", "On", true);
        yield return Switch(WorldFrame.ImpostorDebrisSwitch, "Off", "On", true);
        yield return Switch(WorldFrame.ImpostorResourcesSwitch, "Off", "On", true);
        yield return Switch(WorldFrame.WetWorldSwitch, "Off", "On", true);
        // An optional effect, in neither look: plain Off / On (Toggle.Optional).
        yield return Switch(WorldFrame.BloomSwitch, "Off", "On", false);
        yield return Switch(WorldFrame.CameraEffectsSwitch, "Off", "On", false);
        yield return Switch(WorldFrame.SimpleTerrainSwitch, "Off", "On", false);
        yield return Switch(WorldFrame.SimpleShadowsSwitch, "Off", "On", false) with
            { ShownWhen = new SettingCondition { Key = WorldFrame.SunShadowsChoice, Value = 1 } };
        // A Faithful / Meitou switch whose game side is off; it starts off (Ultra turns it on).
        yield return Switch(WorldFrame.RockSmoothingSwitch, "Off", "Meitou: on", false);
    }

    /// <summary>
    /// How and where the full screen shows. Not on macOS, where it is always a Space of the window's own (docs/metal-backend.md "The window on
    /// macOS").
    /// </summary>
    static SettingDescription[] ScreenSettings(UserConfig defaults) =>
    [
        new()
        {
            // The Resolution row is the game's alone: the launcher cannot list the monitor's modes.
            Key = Key(nameof(UserConfig.ExclusiveFullScreen)), Kind = SettingKind.Toggle, Name = "Exclusive full screen",
            Description = ExclusiveHint, Default = defaults.ExclusiveFullScreen ? 1 : 0,
            ShownWhen = new() { Key = Key(nameof(UserConfig.FullScreen)), Value = 1 }, Renderer = VulkanRenderer,
        },
        new()
        {
            Key = Key(nameof(UserConfig.Monitor)), Kind = SettingKind.Slider, Name = SettingsMenu.MonitorName,
            Description = SettingsMenu.MonitorHint, Default = defaults.Monitor, Shown = defaults.Monitor, Min = 0,
            Max = SettingsMenu.LauncherMonitors, Step = 1, OffBelow = 1, OffText = "Automatic", Renderer = VulkanRenderer,
        },
    ];

    /// <summary>
    /// Frame generation: the switch, and the provider (FSR 3, DLSS or FSR 4) as a slider of its own key.
    /// </summary>
    static SettingDescription[] FrameGenerationSettings(UserConfig defaults) =>
    [
        new()
        {
            Key = Key(nameof(UserConfig.FrameGeneration)), Kind = SettingKind.Toggle, Name = "Frame generation",
            Description = "Adds a generated frame between rendered ones. Nearly twice the frame rate, a little more input delay.",
            Default = defaults.FrameGeneration ? 1 : 0, On = "On", Off = "Off", Renderer = VulkanRenderer,
        },
        new()
        {
            Key = Key(nameof(UserConfig.FrameGenerationVendor)), Kind = SettingKind.Slider, Name = "Frame generation by",
            Description = "FSR 3: any GPU, DLSS: Windows with an RTX 40xx or later. FSR 4: RX 9000 or later, slightly experimental.",
            Default = (int)defaults.FrameGenerationVendor, Shown = (int)defaults.FrameGenerationVendor, Min = 0, Max = 2, Step = 1,
            Labels = ["FSR 3", "DLSS", "FSR 4"], Renderer = VulkanRenderer,
        },
    ];

    /// <summary>
    /// HDR output (docs/render-post.md "HDR output"): the switch (followed while the game runs) and the picture's white and the display's peak in nits.
    /// </summary>
    static SettingDescription[] HdrSettings(UserConfig defaults) =>
    [
        new()
        {
            Key = Key(nameof(UserConfig.Hdr)), Kind = SettingKind.Toggle, Name = SettingsMenu.HdrName, Description = SettingsMenu.PlatformHdrHint,
            Default = defaults.Hdr ? 1 : 0, On = "On", Off = "Off",
        },
        new()
        {
            Key = Key(nameof(UserConfig.HdrPaperNits)), Kind = SettingKind.Slider, Name = SettingsMenu.HdrPaperName,
            Description = SettingsMenu.PlatformHdrPaperHint,
            Default = UserConfig.HdrPaperAuto - 10, Shown = UserConfig.HdrPaperAuto - 10, Min = UserConfig.HdrPaperAuto - 10, Max = 500, Step = 10,
            Suffix = " nits",
            OffBelow = UserConfig.HdrPaperAuto, OffText = "Automatic",
        },
        new()
        {
            Key = Key(nameof(UserConfig.HdrPeakNits)), Kind = SettingKind.Slider, Name = SettingsMenu.HdrPeakName,
            Description = SettingsMenu.HdrPeakHint,
            Default = defaults.HdrPeakNits, Shown = defaults.HdrPeakNits, Min = 200, Max = 4000, Step = 50, Suffix = " nits",
        },
    ];

    /// <summary>
    /// The Metal renderer's upscaling (docs/metal-backend.md "Upscaling"): the Use Metal upscaling switch, and two trees under it. On: the upscaler
    /// (MetalFX, TAA) and the render scale. Off: in a window whether to render in its real or virtual Retina pixels, in full screen the render
    /// resolution (the screen's pixels divided by 1 to 4), and whether the interface is drawn at the screen's size over the stretched picture.
    /// The switch and the division show a Retina screen's defaults (every Apple-silicon Mac's own screen): until they are saved the game takes
    /// its screen's (<see cref="UserConfig.DefaultMetalUpscaling"/>).
    /// </summary>
    static SettingDescription[] MetalUpscalingSettings(UserConfig defaults)
    {
        int upscalingDefault = UserConfig.DefaultMetalUpscaling(retina: true, screenHeight: null) ? 1 : 0;
        int divisorDefault = UserConfig.DefaultMetalRenderDivisor(retina: true);
        var useUpscaling = Key(nameof(UserConfig.MetalUseUpscaling));
        var upscalingOn = new SettingCondition { Key = useUpscaling, Value = 1 };
        var upscalingOff = new SettingCondition { Key = useUpscaling, Value = 0 };
        var fullScreen = Key(nameof(UserConfig.FullScreen));
        var upscalingOffInFullScreen = upscalingOff with { And = new() { Key = fullScreen, Value = 1 } };
        var upscalingOffInWindow = upscalingOff with { And = new() { Key = fullScreen, Value = 0 } };
        return
        [
            new()
            {
                Key = useUpscaling, Kind = SettingKind.Toggle, Name = SettingsMenu.MetalUseUpscalingSlider,
                Description = SettingHints.SliderHint(SettingsMenu.MetalUseUpscalingSlider), Default = upscalingDefault,
                On = "On", Off = "Off", Renderer = MetalRenderer,
            },
            new()
            {
                Key = Key(nameof(UserConfig.MetalUpscaler)), Kind = SettingKind.Slider, Name = SettingsMenu.MetalPresetSlider,
                Description = SettingHints.SliderHint(SettingsMenu.MetalPresetSlider), Default = (int)defaults.MetalUpscaler,
                Shown = (int)defaults.MetalUpscaler, Min = (int)MetalUpscalerMode.Temporal, Max = (int)MetalUpscalerMode.Taa, Step = 1,
                Labels = ["MetalFX temporal", "MetalFX spatial", "TAA (experimental)"], ShownWhen = upscalingOn, Renderer = MetalRenderer,
            },
            new()
            {
                Key = Key(nameof(UserConfig.MetalRenderScale)), Kind = SettingKind.Slider, Name = SettingsMenu.MetalRenderScaleSlider,
                Description = SettingHints.SliderHint(SettingsMenu.MetalRenderScaleSlider), Default = defaults.MetalRenderScale,
                Shown = defaults.MetalRenderScale, Min = 0.4f, Max = 1, Step = 0.01f, Scale = 100, Suffix = " %", Modes = MetalScaleModes(),
                ShownWhen = upscalingOn, Renderer = MetalRenderer,
            },
            new()
            {
                Key = Key(nameof(UserConfig.MetalRetinaResolution)), Kind = SettingKind.Toggle, Name = SettingsMenu.MetalRetinaResolutionSlider,
                Description = SettingHints.SliderHint(SettingsMenu.MetalRetinaResolutionSlider), Default = defaults.MetalRetinaResolution ? 1 : 0,
                On = "On", Off = "Off", ShownWhen = upscalingOffInWindow, Renderer = MetalRenderer,
            },
            new()
            {
                Key = Key(nameof(UserConfig.MetalRenderDivisor)), Kind = SettingKind.Slider, Name = SettingsMenu.MetalRenderResolutionSlider,
                Description = SettingHints.SliderHint(SettingsMenu.MetalRenderResolutionSlider), Default = divisorDefault,
                Shown = divisorDefault, Min = 1, Max = UserConfig.MetalRenderDivisorMax, Step = 1,
                Labels = ["Screen resolution", .. Enumerable.Range(2, UserConfig.MetalRenderDivisorMax - 1).Select(d => $"Screen / {d}")],
                ShownWhen = upscalingOffInFullScreen, Renderer = MetalRenderer,
            },
            new()
            {
                Key = Key(nameof(UserConfig.MetalUiAtScreenResolution)), Kind = SettingKind.Toggle, Name = SettingsMenu.MetalUiResolutionSlider,
                Description = SettingHints.SliderHint(SettingsMenu.MetalUiResolutionSlider), Default = defaults.MetalUiAtScreenResolution ? 1 : 0,
                On = "On", Off = "Off", ShownWhen = upscalingOff, Renderer = MetalRenderer,
            },
        ];
    }

    /// <summary>
    /// The launcher's Display section: full screen, its monitor, VSync, the frame limit, frame generation, HDR output, the world tick and the
    /// Display ones of the given sliders.
    /// </summary>
    static SettingsSection DisplaySection(UserConfig defaults, List<SettingDescription> sliders) => new()
    {
        Name = "Display",
        Settings =
        [
            new()
            {
                Key = Key(nameof(UserConfig.FullScreen)), Kind = SettingKind.Toggle, Name = "Full screen",
                Description = FullScreenHint, Default = defaults.FullScreen ? 1 : 0, Off = "Window",
            },
            .. (!OperatingSystem.IsMacOS() ? ScreenSettings(defaults) : []),
            new()
            {
                Key = Key(nameof(UserConfig.VSync)), Kind = SettingKind.Toggle, Name = "VSync", Description = SettingHints.SliderHint("VSync"),
                Default = defaults.VSync ? 1 : 0,
            },
            new()
            {
                Key = Key(nameof(UserConfig.FpsLimit)), Kind = SettingKind.Slider, Name = "Frame limit",
                Description = SettingHints.SliderHint("Frame limit"), Default = defaults.FpsLimit, Shown = defaults.FpsLimit, Min = 0, Max = 360,
                Step = 1, Suffix = " fps", OffBelow = 1, OffText = "Unlimited",
            },
            .. (!OperatingSystem.IsMacOS() ? FrameGenerationSettings(defaults) : []),
            .. HdrSettings(defaults),
            new()
            {
                Key = Key(nameof(UserConfig.TickAhead)), Kind = SettingKind.Slider, Name = "World tick alongside drawing",
                Description = SettingsMenu.TickAheadHint, Default = (int)defaults.TickAhead, Shown = (int)defaults.TickAhead, Min = 0, Max = 2,
                Step = 1, Labels = [.. SettingsMenu.TickAheadChoices],
            },
            new()
            {
                Key = Key(nameof(UserConfig.Downshift)), Kind = SettingKind.Toggle, Name = SettingsMenu.DownshiftName,
                Description = SettingsMenu.DownshiftHint, Default = defaults.Downshift ? 1 : 0,
            },
            .. (OperatingSystem.IsMacOS() ? MetalUpscalingSettings(defaults) : []),
            // Null defaults below: the game's value depends on the Faithful / Meitou mode and the computer until the setting is saved.
            .. sliders.Where(s => SettingsMenu.Section(s.Key) == "Display"),
        ],
    };

    /// <summary>
    /// The schema: the settings version, the renderers, the Display section and the Graphics pages' sections with their groups, and the presets.
    /// </summary>
    public static SettingsSchema Create()
    {
        var defaults = new UserConfig();
        var sliders = GraphicsSliders().ToList();
        var switches = Switches().ToList();
        var presets = LauncherPresets.Create(switches, sliders);
        ShowDefaultPreset(presets, [.. switches, .. sliders]);
        var display = DisplaySection(defaults, sliders);
        display.Groups = FeatureGrouping.LauncherGroups([.. display.Settings.Select(s => s.Key)]);
        return new SettingsSchema
        {
            SettingsVersion = UserConfig.CurrentVersion,
            GameVersion = BuildVersion.Tag,
            CodeModApi = Content.CodeModApiRange.Current,
            Renderers = OperatingSystem.IsMacOS() ? ["vulkan", "metal"] : ["vulkan"],
            // The game's Graphics sub-pages (the look tabs, then the quality tabs), each with its switches first, as in the settings menu.
            Sections =
            [
                display,
                // Interior lamps is left out: the stealth sight counts its light, so the game keeps it with the gameplay changes (Advanced).
                .. SettingsMenu.GraphicsPages.Select(page => new SettingsSection
                {
                    Name = page,
                    // Feature by feature, as the menu's tab (SettingsMenu.GroupRank); within, switches first, in the catalogue's order.
                    Settings = [.. switches.Where(s => SettingsMenu.ToggleSection(s.Key[SettingsMenu.SwitchKeyPrefix.Length..]) == page)
                        .Concat(sliders.Where(s => SettingsMenu.Section(s.Key) == page))
                        .OrderBy(s => FeatureGrouping.GroupRank(RankKey(s.Key)))],
                }).Where(section => section.Settings.Count > 0)
                .Select(section =>
                {
                    section.Groups = FeatureGrouping.LauncherGroups([.. section.Settings.Select(s => s.Key)]);
                    return section;
                }),
            ],
            Presets = new SettingsPresets
            {
                Key = Key(nameof(UserConfig.GraphicsPreset)),
                Name = "Quality preset",
                Description = QualityTiers.PresetHint,
                Names = [.. QualityTiers.PresetChoices],
                Custom = QualityTiers.PresetChoices[^1],
                Default = QualityTiers.DefaultPreset,
                Keys = [.. QualityTiers.PresetKeys()],
                Detect = Program.HardwareProbeFlag,
                Values = presets,
            },
            Looks = Looks(switches, sliders),
        };
    }

    /// <summary>
    /// The settings' start values as the default preset has them: a fresh start applies it.
    /// </summary>
    static void ShowDefaultPreset(List<SettingsPreset> presets, List<SettingDescription> settings)
    {
        var values = presets.First(p => p.Name == QualityTiers.DefaultPreset).Meitou;
        foreach (var s in settings)
        {
            if (values.TryGetValue(s.Key, out float value)) s.Shown = value;
        }
    }

    /// <summary>
    /// The key a rank is looked up by: a switch's label, without its prefix.
    /// </summary>
    static string RankKey(string key) => key.StartsWith(SettingsMenu.SwitchKeyPrefix, StringComparison.Ordinal)
        ? key[SettingsMenu.SwitchKeyPrefix.Length..]
        : key;

    /// <summary>
    /// The looks as <c>graphics</c> values, as the settings menu applies them (SettingsMenu.SetFaithful, ApplyLook): Faithful turns every look switch
    /// off and puts the look sliders at the game's value (the one their label names; a strength under a switch stays); Meitou leaves them at their
    /// start value, the tier's switches to the quality preset.
    /// </summary>
    static SettingsLooks Looks(List<SettingDescription> switches, List<SettingDescription> sliders)
    {
        var shown = switches.Concat(sliders).ToDictionary(s => s.Key, s => s.Shown);
        var keys = LookPresets.LookKeys(switches.Select(s => s.Key[SettingsMenu.SwitchKeyPrefix.Length..]), sliders.Select(s => s.Key)).ToList();
        var tier = LookPresets.TierSwitchKeys.ToHashSet();
        static bool IsSwitch(string key) => key.StartsWith(SettingsMenu.SwitchKeyPrefix, StringComparison.Ordinal);
        return new SettingsLooks
        {
            Name = "Look",
            Description = LookPresets.LookHint,
            FaithfulKey = Key(nameof(UserConfig.FaithfulLook)),
            PresetKey = Key(nameof(UserConfig.LookPreset)),
            Faithful = keys.ToDictionary(k => k,
                k => IsSwitch(k) ? 0 : LookPresets.UnderSwitch(k) ? shown[k] : LookPresets.LabelGameValue(k) ?? shown[k]),
            FaithfulCaps = WorldFrame.FaithfulChoices.Where(c => shown.ContainsKey(c.Key)).ToDictionary(c => c.Key, c => c.Value),
            Meitou = keys.Where(k => !tier.Contains(k)).ToDictionary(k => k, k => shown[k]),
            Presets = [.. LookPresets.BuiltInLooks.Select(l => new SettingsLook { Name = l.Name, Values = new(l.Values) })],
            Folder = LookPresets.LookFolder,
            Keys = [.. keys.Where(k => IsSwitch(k)
                ? LookPresets.IsLook(k[SettingsMenu.SwitchKeyPrefix.Length..], true)
                : LookPresets.IsLook(k, false))],
            Choices = [.. LookChoices().Where(c => shown.ContainsKey(c.Key))],
            Made = LookPresets.MeitouVersion,
        };
    }

    /// <summary>
    /// The technique choices that stand for a look switch (the ambient occlusion, the Meitou shadows), each with its place while that switch is off.
    /// The indirect light's switch is the quality tier's.
    /// </summary>
    static IEnumerable<SettingsLookChoice> LookChoices() =>
        from label in WorldFrame.ChoiceDrivenSwitches
        where LookPresets.IsLook(label, true)
        let choice = WorldFrame.ChoiceOf(label)!
        select new SettingsLookChoice { Key = choice, Switch = SettingsMenu.SwitchKey(label), Off = WorldFrame.FaithfulChoices[choice] };

    /// <summary>
    /// Every listed setting's description by key, and its place in the schema's order.
    /// </summary>
    static readonly Lazy<(Dictionary<string, SettingDescription> Find, Dictionary<string, int> Order)> Catalogue = new(() =>
    {
        var all = Create().Sections.SelectMany(section => section.Settings).ToList();
        return (all.ToDictionary(s => s.Key), all.Select((s, i) => (s.Key, i)).ToDictionary(x => x.Key, x => x.i));
    });

    /// <summary>
    /// A setting's description by its key (a slider's label, <c>Meitou: </c> and a switch's label, a top-level key such as <c>fpsLimit</c>); null
    /// when not listed.
    /// </summary>
    internal static SettingDescription? Find(string key) => Catalogue.Value.Find.GetValueOrDefault(key);

    /// <summary>
    /// Whether the setting saved under <paramref name="key"/> acts on <paramref name="renderer"/>: one it has no part in is marked with the other
    /// (<see cref="SettingDescription.Renderer"/>), so the launcher's page and the game's menu leave out the same ones.
    /// </summary>
    internal static bool Has(string key, string renderer) => Find(key)?.Renderer is not { } only || only == renderer;

    /// <summary>
    /// Where a setting comes on its page (the launcher's order, the game's too); unlisted ones go last, in their own order.
    /// </summary>
    internal static int Order(string key) => Catalogue.Value.Order.GetValueOrDefault(key, int.MaxValue);

    /// <summary>
    /// <c>--settings-schema &lt;file&gt;</c>: writes the schema and exits, before anything else starts.
    /// </summary>
    public static int Write(string path)
    {
        File.WriteAllText(path, Create().ToJson());
        Console.WriteLine($"schema    {path}");
        return 0;
    }
}