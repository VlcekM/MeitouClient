using Meitou.Game.Host;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Post;

namespace Meitou.Game.Settings;

/// <summary>
/// The Graphics page's quality tiers (docs/native-ui.md "Settings"); the look and its presets are <see cref="LookPresets"/>.
/// </summary>
sealed class QualityTiers(SettingsMenu menu)
{
    /// <summary>
    /// The quality preset choice's names.
    /// </summary>
    internal static readonly string[] PresetNames = ["Potato", "Low", "Medium", "High", "Ultra", "Extreme", "Custom"];

    /// <summary>
    /// The indexes of the tiers and Custom in <see cref="PresetNames"/>. Each tier is meant for a class of GPU (<see cref="HardwareProbe"/>):
    /// Potato what is below (an Intel integrated GPU, under 3 GB of video memory), Low a GTX 1050 Ti to an RTX 3050, Medium an RTX 3060, High an
    /// RTX 3070 to 4070, Ultra an RTX 4070 Ti to 4080, Extreme above.
    /// </summary>
    internal const int PotatoPreset = 0, LowPreset = 1, MediumPreset = 2, HighPreset = 3, UltraPreset = 4, ExtremePreset = 5, CustomPreset = 6;

    /// <summary>
    /// Whether <paramref name="tier"/> is one of the two that hold costly look switches off (<see cref="LowOffSwitches"/>): Potato and Low.
    /// </summary>
    internal static bool HoldsLookOff(int tier) => tier is PotatoPreset or LowPreset;

    /// <summary>
    /// A preset's slider: its value at Low, Medium and Ultra (High is the start default; NaN: the start default too), either fixed or a multiple of
    /// the start default. <see cref="Mode"/> names the switch whose side picks the base instead (the slider's Meitou or Faithful mark), so High reads
    /// High in both looks. <see cref="Potato"/>: its value at Potato, Low's when null; <see cref="PotatoFixed"/>: that value is fixed even where the
    /// others are multiples. Potato is <c>--low-end</c> (WorldOptions.ApplyLowEnd). <see cref="Extreme"/>: its value at Extreme, Ultra's when null
    /// (the distances: Extreme adds effects, not range). <see cref="MetalUltra"/>: its value at Ultra on the Metal renderer (<see
    /// cref="MetalTiers"/>), Ultra's when null; Extreme still falls back to <see cref="Ultra"/>.
    /// </summary>
    internal sealed record PresetSlider(string Label, float Low, float Medium, float Ultra, bool Scale = false, string? Mode = null, float? High = null,
        float? Potato = null, bool PotatoFixed = false, float? Extreme = null, float? MetalUltra = null);

    /// <summary>
    /// --low-end's large foliage range, as a multiple of the default; the medium and small ranges follow it.
    /// </summary>
    const float PotatoFoliageRange = WorldOptions.LowEndLargeRange / Data.World.FoliageSizes.DefaultLargeRange;

    /// <summary>
    /// The sliders the presets set.
    /// </summary>
    internal static readonly PresetSlider[] PresetSliders =
    [
        new(WorldFrame.ObjectDistanceSlider, 0.45f, 0.6f, 2, Mode: "Draw distances", Potato: WorldOptions.LowEndObjectDistance, PotatoFixed: true),

        // --low-end's landmarks follow its object distance, at the Meitou defaults' ratio; Faithful has none.
        new(WorldFrame.LandmarkDistanceSlider, 0.45f, 0.6f, 1.5f, Mode: "Draw distances",
            Potato: WorldOptions.LowEndObjectDistance / Enhancements.MeitouObjectDistance),
        new(WorldFrame.DistantTownsSlider, 5, 6, float.NaN, Potato: WorldOptions.LowEndDistantZones),
        new(WorldFrame.ObjectLodSlider, 0.5f, 0.6f, 2, Potato: WorldOptions.LowEndObjectLod),
        new(WorldFrame.TerrainErrorSlider, 1.5f, 1.5f, 0.6f, Mode: "Draw distances", Potato: WorldOptions.LowEndTerrainError, PotatoFixed: true),
        new(WorldFrame.GroundReliefQualitySlider, 0, 1, 2, High: 1),
        new(WorldFrame.GroundReliefDepthSlider, float.NaN, float.NaN, float.NaN, High: 20),
        new(WorldFrame.FoliageDistanceSlider, 0.5f, 0.5f, 2, Scale: true, Potato: WorldOptions.LowEndFoliageRange, PotatoFixed: true),
        new(WorldFrame.FoliageLodSlider, 0.6f, 0.75f, 2, Potato: WorldOptions.LowEndFoliageLod),
        new(WorldFrame.LargeFoliageRangeSlider, 0.25f, 0.5f, 1.5f, Scale: true, Potato: PotatoFoliageRange),
        new(WorldFrame.MediumFoliageRangeSlider, 0.5f, 0.5f, 1.5f, Scale: true, Potato: PotatoFoliageRange),
        new(WorldFrame.SmallFoliageRangeSlider, 0.5f, 0.5f, 1.5f, Scale: true, Potato: PotatoFoliageRange),
        new(WorldFrame.ImpostorDistanceSlider, 0.4f, 0.6f, 1.5f, Scale: true, Potato: WorldOptions.LowEndImpostorDistance, PotatoFixed: true),
        new(WorldFrame.LargeImpostorDistanceSlider, 0.4f, 0.5f, 1.5f, Scale: true, Potato: WorldOptions.LowEndLargeImpostorDistance,
            PotatoFixed: true),
        new(WorldFrame.GrassDistanceSlider, 0.35f, 0.5f, 2, Scale: true, Potato: WorldOptions.LowEndGrassRange, PotatoFixed: true),
        new(WorldFrame.GrassDensitySlider, 0.4f, 0.5f, float.NaN, Potato: WorldOptions.LowEndGrassDensity),
        new(WorldFrame.WaterReflectionSlider, 1, 1, 4, Potato: 0),

        // The water's grid (read at start-up, so a tier's value draws from the next start): 512 at High saved 2.0 ms of the frame at sea on an M6
        // (1080p) against 1024, each wave shifting about a pixel. Low's water is Faithful (no grid); a player who turns it on gets Medium's.
        new(WorldFrame.WaterGridSlider, 256, 256, 1024, High: 512),
        new(WorldFrame.ReflectionRangeSlider, 0.6f, 1, 6),

        // The samples are 4x by default (docs/render-water.md). Potato draws no reflection, but a player may turn it on.
        new(WorldFrame.ReflectionSamplesSlider, 0, 1, float.NaN, High: 2),

        // Potato's shadow distance is the slider's left end: shadows off.
        new(WorldFrame.ShadowDistanceSlider, 0.5f, 0.6f, 1.5f, Mode: "Shadows", Potato: float.NegativeInfinity),
        new(WorldFrame.ShadowMapSlider, 0, 1, 2),
        new(WorldFrame.ShadowFilterSlider, 0, 1, 2),

        // The count is Meitou's five at High and Ultra; Low draws the game's shadows, which have four, and Potato none.
        new(WorldFrame.ShadowCascadesSlider, 4, 4, 5, High: 5, Extreme: 6),
        new(WorldFrame.ShaftQualitySlider, 0, 1, 2, High: 2, Extreme: 3),

        // Medium keeps the SSAO's twelve taps (its GTAO is off); High the GTAO's medium quality. Metal's Ultra too: the high quality's full size
        // cost an M6 2.4 ms (bench save, 1280x960) for a picture that differed from Medium's as two frames of High do.
        new(WorldFrame.GtaoQualitySlider, 0, 1, 2, High: 1, MetalUltra: 1),
        new(WorldFrame.ParticleSliders[1], 0.4f, 0.5f, float.NaN, Potato: WorldOptions.LowEndParticleDensity),
        new(WorldFrame.FilteringSlider, 1, 2, 4, High: 4, Potato: 0),

        // The start default is the saved level (applied before the menu exists), so High names the full size.
        // TextureQualitySlider stays for BenchmarkSpec.TableLevel; the menu's sliders are the three per-category ones below.
        new(WorldFrame.TextureQualitySlider, 2, 1, 0, High: 0, Potato: WorldOptions.LowEndTextureQuality),
        new(WorldFrame.CharacterTextureQualitySlider, 2, 1, 0, High: 0, Potato: WorldOptions.LowEndTextureQuality),

        // The game's own default (1024 texels a layer) at Low: at the 512 of its other textures the ground was a blur beside the original's.
        new(WorldFrame.TerrainTextureQualitySlider, 1, 1, 0, High: 0, Potato: WorldOptions.LowEndTextureQuality),
        new(WorldFrame.ObjectTextureQualitySlider, 2, 1, 0, High: 0, Potato: WorldOptions.LowEndTextureQuality),
        new(WorldFrame.GroundDisplaceDistanceSlider, 0.5f, 0.75f, 1.5f, Scale: true),
        new(WorldFrame.GroundParallaxDistanceSlider, 0.5f, 0.75f, 1.5f, Scale: true),

        // The game's 30000 at High; Potato is --low-end's. Only the textured shading and its streaming depend on it: the far arrays are made once.
        new(WorldFrame.MaterialDistanceSlider, 15000, 20000, 45000, High: 30000, Potato: WorldOptions.LowEndMaterialDistance),
    ];

    /// <summary>
    /// A quality switch: on or off at Low, Medium and Ultra; at High its start default unless <see cref="High"/> says, at Extreme as Ultra unless
    /// <see cref="Extreme"/> says, at Potato as Low unless <see cref="Potato"/> says. Meitou features only: Faithful keeps them off whatever the
    /// tier, but for one with <see cref="Faithful"/>, which saves work and follows the tier in both looks. <see cref="MetalOnly"/>: the presets set it
    /// on the Metal renderer only (<see cref="MetalTiers"/>); on Vulkan they leave it as it is.
    /// </summary>
    internal sealed record PresetToggle(string Label, bool Low, bool Medium, bool Ultra, bool? High = null, bool? Extreme = null,
        bool MetalOnly = false, bool? Potato = null, bool Faithful = false);

    /// <summary>
    /// The quality switches the presets set: the relief's (docs/render-terrain.md "Ground relief", RTX 4090: refinement +0.38 ms; parallax and
    /// displacement are effects, not tiers), then Meitou's effects by what they cost (RTX 4090 at 1440p native, GPU time, the settings matrix of
    /// <see cref="LookPresets.ImpactOf"/>: the materials, trails, foam and far grass up to 0.35 ms; reflections 0.65 to 1.4, GTAO 0.7 to 0.8 and
    /// 0.47 more at its high quality; the hybrid GI up to 1.3; lamp shadows 1.1 to 4.6; the GI traced on characters 2.7 to 3.6; the traced grass
    /// shadows +2.6 to +4.8 in grassland). The techniques (traced sun, GTAO, hybrid GI) are the switches their choices stand for (<see
    /// cref="WorldFrame.ChoiceDrivenSwitches"/>).
    /// </summary>
    internal static readonly PresetToggle[] AllPresetToggles =
    [
        new(WorldFrame.RockSmoothingSwitch, false, false, true),

        // The simple terrain material: Potato only, on Faithful too (docs/render-terrain.md "Simple material": 1.3-2.7 ms of terrain on an Iris Xe
        // at --low-end). Its hard borders between biomes look worse than the game's own ground.
        new(WorldFrame.SimpleTerrainSwitch, false, false, false, High: false, Potato: true, Faithful: true),

        // The game's cascades with four taps instead of twelve: Low only, on Faithful too (docs/render-shadows.md "Simple filter").
        new(WorldFrame.SimpleShadowsSwitch, true, false, false, High: false, Potato: false, Faithful: true),
        new("Advanced materials", false, true, true, High: true),
        // The parallax alone was 0.3 to 0.5 ms of a 1.7 ms terrain stage near the ground at Medium (docs/render-terrain.md "Cost at Medium").
        new(WorldFrame.GroundParallaxSwitch, false, false, true, High: true),
        new("Ground trails", false, true, true, High: true),
        new("Water contact foam, wakes and ripples", false, true, true, High: true),
        // The water surface shadows: on from Ultra. Off, the water's program has no cascade lookup (docs/render-water.md): 1.7 ms of the frame at
        // sea at High on an M6 (1080p), 0.9 at a lake. The caustics: within the runs' noise (0.15 ms of the GPU frame) at Shark (RTX 3060 Laptop,
        // 1080p, default settings, rain, switched in one session, two sessions), left at their start value. The underwater view draws nothing
        // above water.
        new("Water surface shadows", false, false, true, High: false),
        new("Optical wave caustics", false, false, true, High: true),
        new("Underwater view", false, true, true, High: true),
        new(WorldFrame.GrassCoverSwitch, false, true, true, High: true),
        new("Interactive grass", false, true, true, High: true),

        // Effects whose cost shows only in their content (Radeon 8060S, 1080p, High; Observed with fresh blood, in forced rain): the blood on walls
        // and objects 2.5 ms, the water beads up to 0.6 ms close up, the rain's drops and puddles 0.6-0.7 ms. On from High, as they start.
        new("Blood on surfaces", false, false, true, High: true),
        new("Water beads", false, false, true, High: true),
        new("Rain drops and puddles", false, false, true, High: true),

        // The terrain-object blend (docs/render-objects.md "Terrain-object blend"): GPU +0.9 ms at the Hub and +0.5 ms in Heft's rocks (RTX 3060
        // Laptop, 1080p, switched in one session), the objects' band pass and the ground side pass. On from High.
        new("Ground blend", false, false, true, High: true),

        // The contact shadows: 0.4-0.8 ms at High (same machine). From Ultra, where they act only without the traced sun (it replaces them).
        new("Contact shadows", false, false, true, High: false),

        // The cascades' movers drawn again as they move: GPU shadows +0.25 ms, CPU +0.15-0.25 ms at Medium and High (an Apple M-series, a town
        // and a squad of twenty walking; docs/render-shadows.md "Movers"). It runs with neither the game's cascades (Low) nor the
        // traced sun.
        new("Moving shadows", false, true, true, High: true),
        new("Reflections", false, false, true, High: true),
        new("Ground-truth occlusion", false, false, true, High: true),

        // The indirect light and its share indoors: from Ultra, the classes that trace (the tiers below run on GPUs without ray tracing). Before the
        // traced rows, which follow the indirect light (SwitchTargetHere). Off where the device has no GI (GiSwitches).
        new("Indirect light", false, false, true, High: false),
        new("Indoor GI", false, false, true, High: false),
        new("Hybrid GI", false, false, true, High: false),
        new("Traced sun shadows", false, false, true, High: false),
        // Traced lamp shadows: 0.9 to 6.3 ms on an RTX 4090 at 1440p (a lit hall at night the most), so only from the classes that trace the sun.
        new("Lamp shadows", false, false, true, High: false),
        // The characters' traced indirect light: 2.7 ms on a close-up, 3.6 in a hall full of characters; High keeps GTAO without it.
        new(WorldFrame.GiCharactersSwitch, false, false, true, High: false),
        new(WorldFrame.TracedGrassSwitch, false, false, false, High: false, Extreme: true),

        // Metal: the hybrid GI's radiance cache and the probes' 64 rays at Extreme only (docs/metal-performance-memory.md "Metal profiler": an M6 at
        // Ultra on the bench save, 1280x960, the cache 7 ms of a 23.5 ms GPU frame, the 64 rays 1.2 ms). Vulkan's tiers leave both as they are.
        new(WorldFrame.GiCacheSwitch, false, false, false, Extreme: true, MetalOnly: true),
        new(WorldFrame.GiRaysSwitch, false, false, false, Extreme: true, MetalOnly: true),
    ];

    /// <summary>
    /// The renderer is Metal (set with its host, before anything asks for a tier): the <see cref="PresetToggle.MetalOnly"/> rows apply.
    /// </summary>
    internal static bool MetalTiers;

    /// <summary>
    /// <see cref="AllPresetToggles"/> without the Metal rows.
    /// </summary>
    static readonly PresetToggle[] VulkanPresetToggles = [.. AllPresetToggles.Where(p => !p.MetalOnly)];

    /// <summary>
    /// The quality switches the presets set on this renderer (<see cref="AllPresetToggles"/>, the Metal rows only on Metal).
    /// </summary>
    internal static IReadOnlyList<PresetToggle> PresetToggles => MetalTiers ? AllPresetToggles : VulkanPresetToggles;

    /// <summary>
    /// Whether a switch acts, and so has a row, with the Faithful look too (<see cref="PresetToggle.Faithful"/>).
    /// </summary>
    internal static bool InBothLooks(string label) => AllPresetToggles.Any(p => p.Faithful && p.Label == label);

    /// <summary>
    /// The tier switches that need the traced scene: off, whatever the tier, without ray tracing on the device; the traced sun also while the
    /// shadows are the game's, the others while the indirect light is off (the Faithful look keeps them off).
    /// </summary>
    internal static readonly string[] TracedSwitches =
        ["Hybrid GI", "Traced sun shadows", "Lamp shadows", WorldFrame.GiCharactersSwitch];

    /// <summary>
    /// The tier switches of the indirect light itself: off, whatever the tier, on a device without the GI (no ray queries, <c>--no-gi</c>; <see
    /// cref="GiHere"/>), where the switch reads off whatever it is set to.
    /// </summary>
    internal static readonly string[] GiSwitches = ["Indirect light", "Indoor GI"];

    /// <summary>
    /// The launcher keys of every switch that does nothing without the traced scene, whether a tier sets it or not.
    /// </summary>
    internal static readonly IReadOnlySet<string> TracedSceneKeys = new HashSet<string>(SwitchKeys(
    [
        .. GiSwitches, .. TracedSwitches, WorldFrame.TracedGrassSwitch, WorldFrame.GiRelocateSwitch, WorldFrame.GiCloudShadowsSwitch,
        WorldFrame.GiCacheSwitch, WorldFrame.GiRaysSwitch,
    ]));

    /// <summary>
    /// The device has the GI: it was made with ray queries.
    /// </summary>
    static bool GiHere => WorldFrame.RayTracingAvailable;

    /// <summary>
    /// The settings no tier sets that the look holds instead (<see cref="LookPresets.IsLook"/>), by their launcher key, each group with why no tier
    /// does. Moving one does not make the quality Custom, so only the look can mark it, save it in a preset and set it back.
    /// </summary>
    internal static readonly IReadOnlySet<string> HeldByLook = new HashSet<string>(
    [
        // A matter of taste or content, not of cost.
        WorldFrame.NearTreeFadeDistanceSlider, WorldFrame.SkylinkSlider,
        .. SwitchKeys("Gear sway", "Full-body IK", WorldFrame.HairFittingSwitch, "Bolt tracers", WorldFrame.NearTreeFadeSwitch,
            "Item icons", "Portrait and editor sun", "Character editor bar"),

        // The Faithful / Meitou base the tier's distances scale from.
        .. SwitchKeys("Draw distances", "Foliage ranges"),

        // No measurable cost (same machine and tier as below, the noise about 0.3 ms, in close and wide views, the sea's for the water): left at
        // their start values. The water's smallest wave grid, the GI parts (with the hybrid GI on) and the blood detail effects all stayed within
        // the noise.
        WorldFrame.WaterOceanSlider, WorldFrame.BloodDrawsSlider,
        .. SwitchKeys("Blood cells", "Bloody footprints", "Blood on weapons and gear", WorldFrame.GiRelocateSwitch, WorldFrame.GiCloudShadowsSwitch),
    ]);

    /// <summary>
    /// The graphics settings no tier sets, by their launcher key, each group with why (docs/native-ui.md "Settings"): every other graphics setting
    /// is a tier row (<see cref="PresetKeys"/>) or the look's (LauncherSchemaTests checks both ways).
    /// </summary>
    internal static readonly IReadOnlySet<string> OutsideTiers = new HashSet<string>(
    [
        // The anti-aliasing's: the player's, by hardware and taste (the launcher benchmark pins TAA).
        WorldFrame.DlssPresetSlider, WorldFrame.FsrVersionSlider, WorldFrame.Fsr4VariantSlider,
        WorldFrame.SmaaQualitySlider, WorldFrame.UpscalerSliders[2],

        // Follows the hardware by itself.
        WorldFrame.ImpostorBudgetSlider,

        // The look's.
        .. HeldByLook,

        // Saves memory for the same picture: on at every tier.
        SettingsMenu.SwitchKey("Mesh welding"),

        // Save GPU time for the same picture, on at every tier (the look keeps them too, LookPresets.PerformanceSwitches). Observed (Radeon 8060S,
        // 1080p, Ultra, GPU-bound; the cost of turning each off): character levels up to +1.1 ms, foliage levels +6.0, far impostors +8.8.
        .. SwitchKeys("Character levels", "Foliage levels", "Far impostors",
            WorldFrame.ImpostorVegetationSwitch, WorldFrame.ImpostorRocksSwitch, WorldFrame.ImpostorRuinsSwitch,
            WorldFrame.ImpostorDebrisSwitch, WorldFrame.ImpostorResourcesSwitch),

        // The game's NPC View Range: the simulation's on-screen test reads it too (docs/formats/settings.md), so a tier would change play; only Potato
        // does, on purpose (LowTierSliders). Observed: 8000 to 2000 saved 0.5 ms at High and 2.0 at Ultra in a wide low view, nothing near.
        WorldFrame.CharacterDistanceSlider,
    ]);

    /// <summary>
    /// The launcher keys of the switches <paramref name="labels"/>.
    /// </summary>
    static IEnumerable<string> SwitchKeys(params string[] labels) => labels.Select(SettingsMenu.SwitchKey);

    /// <summary>
    /// The Meitou effects Potato and Low set Faithful, as <c>--low-end</c> does. The look's ones (docs/native-ui.md "Settings") are held off without
    /// changing the preset, unless kept on (<see cref="UserConfig.KeepAtLow"/>). Low draws the game's own sun shadows in place of Meitou's.
    /// </summary>
    internal static readonly string[] LowOffSwitches =
        ["Ambient occlusion", "Light shafts", "Water", "Shadows", WorldFrame.GroundDisplaceSwitch];

    /// <summary>
    /// The on/off effects Potato and Low turn off too (the tessellation's rocks; not a Faithful / Meitou switch).
    /// </summary>
    internal static readonly string[] LowOffToggles = [WorldFrame.RockSmoothingSwitch];


    /// <summary>
    /// The quality preset choice's hint.
    /// </summary>
    internal const string PresetHint =
        "Sets draw distances, shadows, detail and Meitou effects together for your graphics card. Potato matches --low-end.";

    /// <summary>
    /// The sliders only Potato and Low set, and what they were before.
    /// </summary>
    readonly LowTierSliders _lowTierSliders = new(menu);

    /// <summary>
    /// The tier being applied (<see cref="ApplyPreset"/>, <see cref="LookPresets.SetFaithful"/>), so the Low cut follows it before the sliders reach
    /// it.
    /// </summary>
    internal int? TierOverride;

    /// <summary>
    /// The tier the settings sat at when last looked (<see cref="SyncTier"/>); -1 not yet.
    /// </summary>
    internal int LastTier = -1;

    /// <summary>
    /// The quality preset row: its choice applies the preset.
    /// </summary>
    internal SettingsMenu.Entry PresetEntry => new("Quality preset", PresetHint, Choice: new(() => PresetNames, CurrentPreset, ApplyPreset));

    /// <summary>
    /// The quality tier: the one the settings sit at (<see cref="CurrentPreset"/>), so a slider moved off it makes it Custom.
    /// </summary>
    internal int Tier => TierOverride ?? CurrentPreset();

    /// <summary>
    /// The preset names a saved <see cref="UserConfig.GraphicsPreset"/> takes, the last one (Custom) applying nothing.
    /// </summary>
    internal static IReadOnlyList<string> PresetChoices => PresetNames;

    /// <summary>
    /// The default preset's name (High).
    /// </summary>
    internal static string DefaultPreset => PresetNames[HighPreset];

    /// <summary>
    /// The value of <paramref name="slider"/> at <paramref name="preset"/>: High's, else the factor (fixed or times the start default, the base by
    /// the mode switch's side), clamped; a Faithful shadow distance stays within the game's slider.
    /// </summary>
    internal float PresetTarget(PresetSlider p, Slider slider, int preset)
    {
        float start = 0;
        for (int i = 0; i < menu.Values.Sliders.Count; i++)
        {
            if (ReferenceEquals(menu.Values.Sliders[i], slider)) start = menu.Defaults[i];
        }

        if (p.Mode is { } mode && menu.Values.Toggles.FirstOrDefault(t => t.Label == mode) is { } toggle
            && (toggle.Get() ? slider.Meitou : slider.Faithful) is { } mark)
        {
            start = mark;
        }

        float value = TierValue(p, start, slider.Min, slider.Max, preset);

        // A Faithful shadow distance stays within the game's slider.
        if (p.Mode == "Shadows" && !SwitchOn("Shadows") && value > slider.Min) value = Math.Min(value, Data.World.KenshiShadows.MaxRange);

        return value;
    }

    /// <summary>
    /// Flips the switch <paramref name="mode"/> with <paramref name="flip"/> and takes along the sliders measured from its side
    /// (<see cref="PresetSlider.Mode"/>): while they sit at a tier's values, they go to the same tier's on the new side, so Draw distances' Faithful
    /// is the game's at Low or Ultra too. Sliders the player moved elsewhere stay.
    /// </summary>
    internal void KeepTier(string mode, Action flip)
    {
        var measured = PresetPairs().Where(x => x.Preset.Mode == mode).ToList();
        int tier = CurrentPreset();
        for (int t = 0; t < CustomPreset && tier == CustomPreset; t++)
            if (measured.All(x => SameSliderPlace(x.Preset, x.Slider, t))) tier = t;

        flip();
        if (tier == CustomPreset) return;

        foreach (var (preset, slider) in measured) slider.Set(PresetTarget(preset, slider, tier));
    }

    /// <summary>
    /// <paramref name="p"/>'s value at <paramref name="preset"/> from the slider's start value and range (<see cref="PresetTarget"/>, and the
    /// launcher's presets, <see cref="LauncherSchema"/>).
    /// </summary>
    internal static float TierValue(PresetSlider p, float start, float min, float max, int preset)
    {
        float factor = FactorOf(p, preset);
        float value = preset == HighPreset ? p.High ?? start
            : float.IsNaN(factor) ? p.High ?? start
            : float.IsNegativeInfinity(factor) ? min
            : (p.Scale || p.Mode is not null) && !(preset == PotatoPreset && p.PotatoFixed) ? start * factor
            : factor;

        return Math.Clamp(value, min, max);
    }

    /// <summary>
    /// <paramref name="p"/>'s own factor or fixed value at <paramref name="tier"/>; NaN where it has none (High's is <see cref="PresetSlider.High"/>).
    /// </summary>
    static float FactorOf(PresetSlider p, int tier) => tier switch
    {
        PotatoPreset => p.Potato ?? p.Low,
        LowPreset => p.Low,
        MediumPreset => p.Medium,
        UltraPreset => UltraOf(p),
        ExtremePreset => p.Extreme ?? p.Ultra,
        _ => float.NaN,
    };

    /// <summary>
    /// <paramref name="p"/>'s value at Ultra on this renderer (<see cref="PresetSlider.MetalUltra"/> on Metal).
    /// </summary>
    static float UltraOf(PresetSlider p) => MetalTiers && p.MetalUltra is { } metal ? metal : p.Ultra;

    /// <summary>
    /// The preset sliders with the menu's sliders of their labels.
    /// </summary>
    internal IEnumerable<(PresetSlider Preset, Slider Slider)> PresetPairs() =>
        PresetSliders
            .Select(p => (p, menu.Values.Sliders.FirstOrDefault(s => s.Label == p.Label)))
            .Where(x => x.Item2 is not null)!;

    /// <summary>
    /// The state of switch <paramref name="p"/> at <paramref name="preset"/> (High: <paramref name="start"/>).
    /// </summary>
    internal static bool SwitchTarget(PresetToggle p, bool start, int preset) => preset switch
    {
        PotatoPreset => p.Potato ?? p.Low,
        LowPreset => p.Low,
        MediumPreset => p.Medium,
        UltraPreset => p.Ultra,
        ExtremePreset => p.Extreme ?? p.Ultra,
        _ => p.High ?? start,
    };

    /// <summary>
    /// <see cref="SwitchTarget"/> on this device: the GI's own switches (<see cref="GiSwitches"/>) are off without the GI, and a switch that needs
    /// the traced scene (<see cref="TracedSwitches"/>) is off where <see cref="TracedSceneHere"/> says.
    /// </summary>
    internal bool SwitchTargetHere(PresetToggle p, bool start, int preset) =>
        SwitchTarget(p, start, preset)
        && (!GiSwitches.Contains(p.Label) || GiHere)
        && (!TracedSwitches.Contains(p.Label) || TracedSceneHere(p.Label));

    /// <summary>
    /// Whether the traced switch <paramref name="label"/> can be on: the traced sun with ray tracing on the device and the Meitou shadows (it
    /// replaces their cascades), the others with the indirect light on (which reads off without ray tracing).
    /// </summary>
    bool TracedSceneHere(string label) => label == "Traced sun shadows" ? GiHere && SwitchOn("Shadows") : SwitchOn("Indirect light");

    /// <summary>
    /// Whether the switch <paramref name="label"/> is on.
    /// </summary>
    bool SwitchOn(string label) => menu.Values.Toggles.Any(t => t.Label == label && t.Get());

    /// <summary>
    /// Sets the tier switches that need the traced scene, once the look has set the indirect light and the shadows (<see cref="LookPresets.SetFaithful"/>).
    /// </summary>
    internal void ApplyTracedSwitches(int preset)
    {
        foreach (var (p, toggle, start) in PresetSwitches().Where(x => TracedSwitches.Contains(x.Preset.Label)))
        {
            if (toggle.Get() != SwitchTargetHere(p, start, preset)) toggle.Set(SwitchTargetHere(p, start, preset));
        }
    }

    /// <summary>
    /// The tier every tier slider and tier switch (with the Faithful look only those that follow the tier there, <see
    /// cref="PresetToggle.Faithful"/>) sits at, else <see cref="CustomPreset"/>; the look switches do not count.
    /// </summary>
    internal int CurrentPreset()
    {
        bool faithful = menu.LookPresets.FaithfulLook;
        for (int preset = 0; preset < CustomPreset; preset++)
        {
            if (PresetPairs().All(x => SameSliderPlace(x.Preset, x.Slider, preset))
                && PresetSwitches().All(x => faithful && !x.Preset.Faithful
                    || x.Toggle.Get() == SwitchTargetHere(x.Preset, x.Default, preset)))
            {
                return preset;
            }
        }

        return CustomPreset;
    }

    /// <summary>
    /// The graphics keys a preset may set: a launcher that changes one of them no longer asks for a preset. The technique choices count, as each
    /// stands for tier switches and the launcher writes the choice alone.
    /// </summary>
    internal static IEnumerable<string> PresetKeys()
    {
        var switches = LowOffSwitches.Concat(LowOffToggles).Concat(AllPresetToggles.Select(p => p.Label));
        return PresetSliders.Select(p => p.Label)
            .Concat(LowTierSliders.All.Select(s => s.Label).Where(label => !OutsideTiers.Contains(label)))
            .Concat(WorldFrame.ChoiceSliders)
            .Concat(switches.Select(label => SettingsMenu.SwitchKeyPrefix + label))
            .Distinct();
    }

    /// <summary>
    /// The quality preset index to apply from <paramref name="config"/>: its saved <see cref="UserConfig.GraphicsPreset"/> when that names a tier
    /// (not Custom), or <see cref="HighPreset"/> (<see cref="DefaultPreset"/>) when neither a preset nor any graphics setting is saved yet (a fresh
    /// or reset config, matching the launcher's preset row); -1 otherwise.
    /// </summary>
    internal static int SavedPresetIndex(UserConfig config)
    {
        int preset = Array.IndexOf(PresetNames, config.GraphicsPreset);
        if (preset is >= 0 and < CustomPreset) return preset;

        return config.GraphicsPreset is null && config.Graphics.Count == 0 ? HighPreset : -1;
    }

    /// <summary>
    /// At start, after the saved sliders and switches: applies the saved preset (or <see cref="HighPreset"/> on a fresh/reset config via
    /// <see cref="SavedPresetIndex"/>) when the settings do not sit at it, so a preset the launcher chose (docs/launcher.md "Graphics") or the
    /// default tier takes effect; sliders <paramref name="keepSlider"/> names (command-line overrides) are left untouched.
    /// </summary>
    internal void ApplySavedPreset(Func<string, bool>? keepSlider = null)
    {
        int preset = SavedPresetIndex(menu.Config);
        if (preset >= 0 && preset != CurrentPreset())
        {
            ApplyPreset(preset, keepSlider);
            menu.Notice = "";
        }

        // The look switches Potato and Low hold off stay off, also where the launcher's look turned them on (unless kept on).
        foreach (var label in menu.LookPresets.LowCut())
        {
            if (menu.Values.Toggles.FirstOrDefault(t => t.Label == label && t.Get()) is { } toggle) toggle.Set(false);
        }

        LastTier = CurrentPreset();
        if (HoldsLookOff(LastTier))
        {
            _lowTierSliders.StartAt(LastTier);
            if (!menu.LookPresets.FaithfulLook) SeedLowOffOutsideLook();
        }

        ApplyReflectionScale(LastTier);
    }

    /// <summary>
    /// The settings the start log line names besides the tier: the technique choices, then the anti-aliasing and render scale (Vulkan's, Metal's).
    /// </summary>
    static readonly string[] StartLineSliders =
    [
        .. WorldFrame.ChoiceSliders, WorldFrame.UpscalerSliders[0], WorldFrame.UpscalerSliders[1], SettingsMenu.MetalUseUpscalingSlider,
        SettingsMenu.MetalRenderScaleSlider,
    ];

    /// <summary>
    /// The start's log line of what the run draws with (docs/bench.md "Play benchmark"), once the saved settings, the preset and a benchmark tier
    /// are applied: the tier the settings sit at and the saved preset's name, the technique choices, the anti-aliasing and render scale, and
    /// whether the device has the GI. The quality preset leaves the anti-aliasing to the player.
    /// </summary>
    internal string StartLine()
    {
        var values = StartLineSliders
            .Select(label => menu.Values.Sliders.FirstOrDefault(s => s.Label == label))
            .OfType<Slider>()
            .Select(s => $"{s.Label} = {s.Get():0.##}");
        bool gi = GiHere && menu.Values.Toggles.Any(t => t.Label == "Indirect light");
        string saved = menu.Config.GraphicsPreset ?? "none";
        string tier = PresetNames[CurrentPreset()];

        return $"settings  preset {tier} (saved {saved}); {string.Join("; ", values)}; GI on the device: {(gi ? "yes" : "no")}";
    }

    /// <summary>
    /// <c>--benchmark-baseline</c>, at start instead of the saved settings: the Medium tier, then no GI, ground parallax or tessellation (Medium's
    /// rock smoothing too), no upscaler and SMAA at full size. Nothing is saved (SettingsHost leaves the saved graphics as they are).
    /// </summary>
    internal void ApplyBenchmarkBaseline()
    {
        ApplyPreset(MediumPreset);
        string[] off =
        [
            "Indirect light", "Indoor GI", "Hybrid GI", WorldFrame.GroundParallaxSwitch, WorldFrame.GroundDisplaceSwitch,
            WorldFrame.RockSmoothingSwitch,
        ];
        foreach (var toggle in menu.Values.Toggles.Where(t => off.Contains(t.Label) && t.Get())) toggle.Set(false);

        if (menu.Values.Sliders.FirstOrDefault(s => s.Label == WorldFrame.UpscalerSliders[0]) is { } antiAliasing) antiAliasing.Set(2);   // SMAA
        if (menu.Values.Sliders.FirstOrDefault(s => s.Label == WorldFrame.UpscalerSliders[1]) is { } scale) scale.Set(1);

        menu.Notice = "";
        LastTier = CurrentPreset();
    }

    /// <summary>
    /// The launcher benchmark's tier (<c>--benchmark</c>, docs/bench.md "Launcher benchmark"), at start instead of the saved settings: the Meitou
    /// look, the tier, its traced switches, then the anti-aliasing: an upscaler (FSR, DLSS) becomes TAA and every tier from Medium draws at render
    /// scale 1 (Potato and Low keep their own anti-aliasing and scale). The indirect light is the tier's, as in the game (a tier without it has no ray queries
    /// on the device either, WorldOptions.ApplyBenchmarkTier). Nothing is saved.
    /// </summary>
    internal void ApplyBenchmarkTier(int tier)
    {
        menu.LookPresets.ApplyLook(LookPresets.MeitouLook);
        ApplyPreset(tier);
        ApplyTracedSwitches(tier);
        if (!HoldsLookOff(tier)) SetBenchmarkAntiAliasing();
        menu.Notice = "";
        LastTier = CurrentPreset();
    }

    /// <summary>
    /// Whether tier <paramref name="tier"/> turns on a switch that needs ray queries (<see cref="GiSwitches"/>, <see cref="TracedSwitches"/>), from
    /// the tables alone.
    /// </summary>
    internal static bool NeedsRayQueries(int tier) =>
        PresetToggles.Any(p => (GiSwitches.Contains(p.Label) || TracedSwitches.Contains(p.Label)) && TableSwitch(p, tier) == true);

    /// <summary>
    /// The table's value of <paramref name="p"/> at <paramref name="tier"/> (High's own, else the tier's factor or fixed value); null where the
    /// tier keeps the start default. How it applies (fixed, a multiple, the mode's base) is <see cref="PresetTarget"/>'s.
    /// </summary>
    internal static float? TableValue(PresetSlider p, int tier)
    {
        float factor = FactorOf(p, tier);
        return float.IsNaN(factor) ? p.High : factor;
    }

    /// <summary>
    /// The table's state of switch <paramref name="p"/> at <paramref name="tier"/>; null where the tier keeps the start default (High).
    /// </summary>
    internal static bool? TableSwitch(PresetToggle p, int tier) => tier == HighPreset && p.High is null ? null : SwitchTarget(p, false, tier);

    /// <summary>
    /// The benchmark's anti-aliasing past Low: an upscaler (FSR, DLSS) becomes TAA, at render scale 1.
    /// </summary>
    void SetBenchmarkAntiAliasing()
    {
        if (menu.Values.Sliders.FirstOrDefault(s => s.Label == WorldFrame.UpscalerSliders[0]) is { } antiAliasing && antiAliasing.Get() > 3)
            antiAliasing.Set(3);   // TAA

        if (menu.Values.Sliders.FirstOrDefault(s => s.Label == WorldFrame.UpscalerSliders[1]) is { } scale) scale.Set(1);
    }

    /// <summary>
    /// Once the settings leave Potato and Low (a slider moved), the look switches they held off come back.
    /// </summary>
    internal void SyncTier()
    {
        int now = CurrentPreset();
        if (now == LastTier) return;

        bool leftLow = HoldsLookOff(LastTier) && !HoldsLookOff(now);
        LastTier = now;
        ApplyReflectionScale(now);
        if (leftLow && !menu.LookPresets.FaithfulLook)
        {
            menu.LookPresets.ApplyLowCut();
            ApplyLowOffOutsideLook(now);
        }
    }

    /// <summary>
    /// Saves the preset the settings sit at (Custom when none), for the launcher to show.
    /// </summary>
    internal void SavePreset() => menu.Config.GraphicsPreset = PresetNames[CurrentPreset()];

    /// <summary>
    /// Applies tier <paramref name="tier"/> (the settings showcase).
    /// </summary>
    internal void ShowcaseTier(int tier) => ApplyPreset(tier);

    /// <summary>
    /// Whether the slider already sits at the preset's place (within half a percent of its range).
    /// </summary>
    bool SameSliderPlace(PresetSlider preset, Slider slider, int tier) =>
        MathF.Abs(slider.FractionOf(slider.Get()) - slider.FractionOf(PresetTarget(preset, slider, tier))) <= 0.005f;

    /// <summary>
    /// The preset switches with the menu's toggles of their labels and their start defaults.
    /// </summary>
    IEnumerable<(PresetToggle Preset, Toggle Toggle, bool Default)> PresetSwitches() =>
        PresetToggles
            .Select(p => (p, Index: menu.Values.Toggles.ToList().FindIndex(t => t.Label == p.Label)))
            .Where(x => x.Index >= 0)
            .Select(x => (x.p, menu.Values.Toggles[x.Index], menu.ToggleDefaults[x.Index]));


    /// <summary>
    /// Applies <paramref name="preset"/> (nothing for Custom) with the Low cut following it, and says so in the notice.
    /// </summary>
    void ApplyPreset(int preset) => ApplyPreset(preset, null);

    /// <summary>
    /// Applies <paramref name="preset"/> (nothing for Custom) with the Low cut following it, skipping sliders <paramref name="keepSlider"/> names.
    /// </summary>
    void ApplyPreset(int preset, Func<string, bool>? keepSlider)
    {
        if (preset is < 0 or >= CustomPreset) return;

        TierOverride = preset;
        try
        {
            ApplyTier(preset, keepSlider);
        }
        finally
        {
            TierOverride = null;
        }

        LastTier = CurrentPreset();
        menu.Notice = HoldsLookOff(preset) && menu.LookPresets.LowCut().Any()
            ? Loc.Tr("{1} quality applied: Meitou's {2} off until you keep them on.", Loc.Tr(PresetNames[preset]), menu.LookPresets.LowCutList())
            : Loc.Tr("{1} quality applied.", Loc.Tr(PresetNames[preset]));
    }

    /// <summary>
    /// Sets a tier's switches, the sliders only the low tiers set, High's render scale and the preset sliders, leaving sliders <paramref
    /// name="keepSlider"/> names untouched.
    /// </summary>
    void ApplyTier(int preset, Func<string, bool>? keepSlider)
    {
        // The switches first: they move the distances that sit at their mode's default, and the mode decides the distances' base.
        if (menu.LookPresets.FaithfulLook) ApplyFaithfulSwitches(preset);
        else ApplyMeitouSwitches(preset);

        ApplyLowOffOutsideLook(preset);
        _lowTierSliders.Apply(preset, remember: LastTier >= 0, keepSlider);
        if (preset == HighPreset) SetHighRenderScale(keepSlider);
        ApplyReflectionScale(preset);
        menu.Config.Downshift = preset <= MediumPreset;
        foreach (var (p, slider) in PresetPairs())
        {
            if (keepSlider?.Invoke(slider.Label) != true) slider.Set(PresetTarget(p, slider, preset));
        }
    }

    /// <summary>
    /// The tier's switches with the Faithful look: only those that save work in both looks (<see cref="PresetToggle.Faithful"/>).
    /// </summary>
    internal void ApplyFaithfulSwitches(int preset)
    {
        foreach (var (p, toggle, start) in PresetSwitches().Where(x => x.Preset.Faithful)) SetSwitch(p, toggle, start, preset);
    }

    /// <summary>
    /// The tier's switches with the Meitou look, and those the low tiers hold off.
    /// </summary>
    void ApplyMeitouSwitches(int preset)
    {
        foreach (var (p, toggle, start) in PresetSwitches()) SetSwitch(p, toggle, start, preset);

        menu.LookPresets.ApplyLowCut();

        // Again after the Low cut: the traced sun needs the Meitou shadows, which a file saved at Low has off until here (#3491).
        ApplyTracedSwitches(preset);
        if (!HoldsLookOff(preset)) return;

        foreach (var label in LowOffToggles)
        {
            if (menu.Values.Toggles.FirstOrDefault(t => t.Label == label && t.Get()) is { } relief) relief.Set(false);
        }
    }

    /// <summary>
    /// Sets switch <paramref name="p"/> as tier <paramref name="preset"/> has it on this device.
    /// </summary>
    void SetSwitch(PresetToggle p, Toggle toggle, bool start, int preset)
    {
        bool on = SwitchTargetHere(p, start, preset);
        if (toggle.Get() != on) toggle.Set(on);
    }

    /// <summary>
    /// The switches outside the look that Potato or Low turned off (<see cref="ApplyLowOffOutsideLook"/>), for another tier to turn on again.
    /// </summary>
    readonly HashSet<string> _lowTurnedOff = [];

    /// <summary>
    /// --low-end's switches outside the look (<see cref="LowOffSwitches"/> that are no look switch: the ground displacement): Potato and Low
    /// turn them off, another tier turns on again those they turned off; the look's are <see cref="LookPresets.ApplyLowCut"/>'s. Left off, a later
    /// tier read back as that tier without them (Observed, M6, Metal, High at a sea view after Low: the parallax off, 2.5 ms less terrain).
    /// </summary>
    void ApplyLowOffOutsideLook(int preset)
    {
        foreach (var toggle in menu.Values.Toggles)
        {
            if (!toggle.Remaster || !LowOffSwitches.Contains(toggle.Label) || LookPresets.IsLook(toggle.Label, true)) continue;

            if (HoldsLookOff(preset) && toggle.Get())
            {
                toggle.Set(false);
                _lowTurnedOff.Add(toggle.Label);
            }
            else if (!HoldsLookOff(preset) && !menu.LookPresets.FaithfulLook && _lowTurnedOff.Remove(toggle.Label) && !toggle.Get())
                toggle.Set(true);
        }
    }

    /// <summary>
    /// Seeds <see cref="_lowTurnedOff"/> when the game starts saved at Potato or Low, so leaving it later restores the switches outside the look whose
    /// start default is on.
    /// </summary>
    void SeedLowOffOutsideLook()
    {
        for (int i = 0; i < menu.Values.Toggles.Count; i++)
        {
            var toggle = menu.Values.Toggles[i];
            if (!toggle.Remaster || !LowOffSwitches.Contains(toggle.Label) || LookPresets.IsLook(toggle.Label, true)) continue;
            if (menu.ToggleDefaults[i] && !toggle.Get()) _lowTurnedOff.Add(toggle.Label);
        }
    }

    /// <summary>
    /// Sets the size of the planar reflection targets for the selected quality tier.
    /// </summary>
    void ApplyReflectionScale(int preset) => menu.Values.SetReflectionScale?.Invoke(preset switch
        {
            PotatoPreset or LowPreset or MediumPreset => 0.5f,
            HighPreset => 0.75f,
            _ => ReflectionPass.Scale,
        });

    /// <summary>
    /// High's render scale: Quality with an upscaler (TAA, FSR, DLSS), native without one (no plain scaling), unless
    /// <paramref name="keepSlider"/> keeps it.
    /// </summary>
    void SetHighRenderScale(Func<string, bool>? keepSlider)
    {
        var antiAliasing = menu.Values.Sliders.FirstOrDefault(s => s.Label == WorldFrame.UpscalerSliders[0]);
        if (menu.Values.Sliders.FirstOrDefault(s => s.Label == WorldFrame.UpscalerSliders[1]) is not { } scale
            || keepSlider?.Invoke(scale.Label) == true)
            return;

        bool upscaler = antiAliasing is not null && antiAliasing.Get() >= 3;
        scale.Set(upscaler ? UpscaleOptions.DefaultScale : 1);
    }
}
