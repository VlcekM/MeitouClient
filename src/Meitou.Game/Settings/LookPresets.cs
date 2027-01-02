using Meitou.Game.Host;
using Meitou.Game.Rendering.Frame;

namespace Meitou.Game.Settings;

/// <summary>
/// The look and its presets on the Graphics page (docs/native-ui.md "Settings"). The look tabs (Light, Sky, Colour, Water, Skin, Surfaces) belong
/// to the look: Faithful (the game exactly as it ships) or Meitou, each plain or with a preset (the look plus the settings the preset changes). The
/// quality tabs (Distances, Detail) belong to the quality tier. Presets are JSON files in a <c>presets</c> folder beside <c>meitou.user.json</c>; a
/// share code is <c>MT1:</c> and the deflated JSON in base64.
/// </summary>
sealed class LookPresets(SettingsMenu menu)
{
    #region Look data

    /// <summary>
    /// The roles <see cref="Role"/> gives the look's settings (the rest are quality settings, which the tier sets).
    /// </summary>
    static readonly string[] LookRoles = ["Light", "Sky", "Colour", "Water", "Skin", "Surfaces"];

    /// <summary>
    /// Switches that save memory or time and leave the picture as it is (welded tangents, billboards past the impostor distance, generated levels):
    /// the look leaves them alone, so Faithful costs no memory for nothing; they are quality settings the player sets.
    /// </summary>
    internal static readonly string[] PerformanceSwitches = ["Mesh welding", "Far impostors", "Foliage levels", "Character levels"];

    /// <summary>
    /// A look preset: what it sets, by the keys the settings are saved under (a slider's label, "Meitou: " and a switch's label); everything else is
    /// its look's (<see cref="Faithful"/>: the game's, else Meitou's). Its source is "built in", "mine" (the player's file) or the name of the mod
    /// that ships it.
    /// </summary>
    internal sealed record LookPreset(string Name, string Source, string Made, Dictionary<string, float> Values, string? File = null)
    {
        /// <summary>
        /// Whether the preset is made on the Faithful look: choosing it turns Faithful on, and what it does not set is the game's.
        /// </summary>
        public bool Faithful { get; init; }

        /// <summary>
        /// The code mods' look settings it sets over their defaults, by mod id then setting key (<see cref="LookModSettings"/>).
        /// </summary>
        public Dictionary<string, Dictionary<string, string>> Mods { get; init; } = [];
    }

    /// <summary>
    /// The built-in Meitou look: it sets nothing.
    /// </summary>
    internal static readonly LookPreset MeitouLook = new("Meitou", "built in", MeitouVersion, []);

    /// <summary>
    /// The built-in Faithful look: the game as it ships. Unlike a preset it leaves the mods' look settings alone.
    /// </summary>
    internal static readonly LookPreset FaithfulOwn = new("Faithful", "built in", MeitouVersion, []) { Faithful = true };

    /// <summary>
    /// The folder of the player's look presets, beside <c>meitou.user.json</c>.
    /// </summary>
    internal const string LookFolder = "presets";

    /// <summary>
    /// The look choice's hint.
    /// </summary>
    internal const string LookHint = "Switch between vanilla Kenshi visuals and Meitou's look, with optional look presets.";

    /// <summary>
    /// The Faithful / Meitou switches whose reading stays put when set (Indirect light without ray queries); the all switch ignores them.
    /// </summary>
    internal readonly HashSet<string> StuckSwitches = [];

    /// <summary>
    /// The looks: Faithful, Meitou, the player's presets and the enabled mods'; null until listed.
    /// </summary>
    List<LookPreset>? _looks;

    /// <summary>
    /// The look chosen this session; null (or one of the other look) for the saved one.
    /// </summary>
    internal LookPreset? ChosenLook;

    /// <summary>
    /// The last preset chosen on each visual style side this session, so toggling Faithful / Meitou returns to each side's own preset.
    /// </summary>
    LookPreset? _lastFaithful, _lastMeitou;

    /// <summary>
    /// The look and quality choices, made on first use.
    /// </summary>
    SettingsMenu.Choice? _lookChoice, _qualityChoice;

    #endregion

    #region Choices and paths

    /// <summary>
    /// This build's release (its git tag without the <c>v</c>, as the settings menu shows it), written into the presets it makes.
    /// </summary>
    internal static string MeitouVersion => BuildVersion.Tag.TrimStart('v');

    /// <summary>
    /// The presets belonging to the active visual style side (Faithful or Meitou): its built-in default, then the player's and mods' presets for it.
    /// </summary>
    internal List<LookPreset> ModeLooks() => Looks().Where(l => l.Faithful == FaithfulLook).ToList();

    /// <summary>
    /// The preset choice for the active visual style side; choosing one applies it.
    /// </summary>
    internal SettingsMenu.Choice LookChoice => _lookChoice ??= new(
        () => ModeLooks().Select(ChoiceName).ToList(),
        () => ModeLooks().IndexOf(ActiveLook),
        i =>
        {
            var list = ModeLooks();
            if (i < 0 || i >= list.Count) return;

            var look = list[i];
            ApplyLook(look);
            menu.Notice = $"{look.Name} loaded.";
        });

    /// <summary>
    /// A preset as the per-mode Preset drop-down lists it: <c>Default</c> for the active side's built-in entry, the preset name for the player's own,
    /// or <c>Name · Mod</c> for a mod-provided preset.
    /// </summary>
    internal static string ChoiceName(LookPreset look) =>
        look.Source == "built in" ? "Default"
        : look.Source == "mine" ? look.Name
        : look.Name + "  ·  " + look.Source;

    /// <summary>
    /// The quality choice (<see cref="QualityTiers.PresetEntry"/>'s).
    /// </summary>
    internal SettingsMenu.Choice QualityChoice => _qualityChoice ??= menu.Tiers.PresetEntry.Choice!;

    /// <summary>
    /// The presets folder beside the user config.
    /// </summary>
    string PresetFolder => Path.Combine(Path.GetDirectoryName(menu.Config.Path) is { Length: > 0 } dir ? dir : ".", LookFolder);

    /// <summary>
    /// The built-in Meitou looks with what each sets: Meitou alone (saved as no <see cref="UserConfig.LookPreset"/>); the player's are in <see
    /// cref="LookFolder"/>. Faithful (<see cref="FaithfulOwn"/>) is the launcher's own.
    /// </summary>
    internal static IReadOnlyList<(string Name, IReadOnlyDictionary<string, float> Values)> BuiltInLooks =>
        [(MeitouLook.Name, MeitouLook.Values)];

    #endregion

    #region Setting keys

    /// <summary>
    /// The <c>graphics</c> keys a look sets: every Faithful / Meitou graphics switch (Faithful turns them all off; the
    /// <see cref="PerformanceSwitches"/> are quality switches) and the look tabs' sliders.
    /// </summary>
    internal static IEnumerable<string> LookKeys(IEnumerable<string> switchLabels, IEnumerable<string> sliderLabels)
    {
        var switchKeys = switchLabels
            .Where(label => !PerformanceSwitches.Contains(label))
            .Where(label => SettingsMenu.GraphicsPages.Contains(SettingsMenu.GraphicsSection(label, true)))
            .Select(SettingsMenu.SwitchKey);
        var sliderKeys = sliderLabels.Where(label => SettingsMenu.Section(label) is not ("Display" or "Advanced") && IsLook(label, false));
        return switchKeys.Concat(sliderKeys);
    }

    /// <summary>
    /// The quality tiers' switches (their keys): the tier sets them under a Meitou look, so a look leaves them alone (Faithful turns them off).
    /// </summary>
    internal static IEnumerable<string> TierSwitchKeys => QualityTiers.PresetToggles.Select(p => SettingsMenu.SwitchKey(p.Label));

    /// <summary>
    /// A switch the menus leave out, which another setting already covers: anti-aliasing (the Display page's method) and weather particles (their
    /// size). Its saved state is not read back, so it cannot undo that setting.
    /// </summary>
    internal static bool HiddenSwitch(string label) => SettingsMenu.GraphicsSection(label, true) == "Hidden";

    /// <summary>
    /// A slider under a feature's switch (a strength): the switch is its Faithful side, so Faithful leaves the slider as it is.
    /// </summary>
    internal static bool UnderSwitch(string label) =>
        FeatureGrouping.FeatureGroups.Any(g => g.Header is not null && g.Members.Contains(label));

    /// <summary>
    /// The game's value a slider's label names ("Tone map (0 = game)"), if any.
    /// </summary>
    internal static float? LabelGameValue(string label) =>
        System.Text.RegularExpressions.Regex.Match(label, @"\((-?\d+(?:\.\d+)?) = game") is { Success: true } m
            ? float.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)
            : null;

    #endregion

    #region Preset files

    /// <summary>
    /// The looks, listed once: Faithful, Meitou, the player's presets (an unreadable folder adds none) and those the enabled mods ship.
    /// </summary>
    List<LookPreset> Looks()
    {
        if (_looks is not null) return _looks;

        _looks = [FaithfulOwn, MeitouLook];
        try
        {
            AddDiskLooks();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        AddModLooks();

        return _looks;
    }

    /// <summary>
    /// Adds the presets the enabled mods ship in their own <see cref="LookFolder"/> folder (docs/modding.md "Look presets"), in load order, marked
    /// with the mod's name; a name a look already has is left out. They are the mod's files: the player saves a copy to change one.
    /// </summary>
    void AddModLooks()
    {
        foreach (var (mod, folder) in menu.ModFolders())
        {
            foreach (var (_, read) in global::Meitou.Settings.LookPresetFile.ReadFolder(Path.Combine(folder, LookFolder)))
            {
                if (_looks!.Any(l => l.Name.Equals(read.Name, StringComparison.OrdinalIgnoreCase))) continue;

                _looks!.Add(new LookPreset(read.Name, mod, read.Made, read.Values) { Mods = read.Mods, Faithful = read.Faithful });
            }
        }
    }

    /// <summary>
    /// Whether a name is a look the player cannot save over: a built-in one or a mod's (case ignored).
    /// </summary>
    internal bool IsFixedName(string name) =>
        Looks().Any(l => l.Source != "mine" && l.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Adds the presets the player saved in the presets folder, by file name.
    /// </summary>
    void AddDiskLooks()
    {
        if (menu.NoDiskWrites || !Directory.Exists(PresetFolder)) return;

        foreach (var file in Directory.GetFiles(PresetFolder, "*.json").Order(StringComparer.OrdinalIgnoreCase))
        {
            if (ReadLook(File.ReadAllText(file), "mine") is { } look) _looks!.Add(look with { File = file });
        }
    }

    /// <summary>
    /// The active look, of the look on (<see cref="FaithfulLook"/>): the chosen one, else the saved one by name, else the look's built-in one.
    /// </summary>
    internal LookPreset ActiveLook
    {
        get
        {
            bool faithful = FaithfulLook;
            if (ChosenLook is { } chosen && chosen.Faithful == faithful) return chosen;

            return ChosenLook = SavedLook(faithful);
        }
    }

    /// <summary>
    /// Whether the look is the plain Faithful one, which leaves the mods' look settings alone.
    /// </summary>
    internal bool PlainFaithful => ReferenceEquals(ActiveLook, FaithfulOwn);

    /// <summary>
    /// The saved preset (<see cref="UserConfig.LookPreset"/>) when it is one of <paramref name="faithful"/>'s look, else that look's built-in one.
    /// </summary>
    LookPreset SavedLook(bool faithful) =>
        Looks().FirstOrDefault(l => l.Faithful == faithful && l.Name == menu.Config.LookPreset) ?? BuiltIn(faithful);

    /// <summary>
    /// The built-in look of the Faithful or the Meitou side.
    /// </summary>
    internal static LookPreset BuiltIn(bool faithful) => faithful ? FaithfulOwn : MeitouLook;

    /// <summary>
    /// The preset files and share codes are LookPresetFile's (Meitou.Core), the launcher's too. A look read from preset JSON, marked as from
    /// <paramref name="source"/>; null when it is not one.
    /// </summary>
    static LookPreset? ReadLook(string json, string source) =>
        global::Meitou.Settings.LookPresetFile.Read(json) is { } read ? FromData(read, source) : null;

    /// <summary>
    /// A preset read from a file or a share code, marked as from <paramref name="source"/>.
    /// </summary>
    static LookPreset FromData(global::Meitou.Settings.LookPresetData read, string source) =>
        new(read.Name, source, read.Made, read.Values) { Mods = read.Mods, Faithful = read.Faithful };

    /// <summary>
    /// The preset file data of <paramref name="look"/>.
    /// </summary>
    static global::Meitou.Settings.LookPresetData Data(LookPreset look) =>
        new(look.Name, look.Made, look.Values) { Mods = look.Mods, Faithful = look.Faithful };

    /// <summary>
    /// <paramref name="look"/> as preset file JSON.
    /// </summary>
    static string WriteLook(LookPreset look) => global::Meitou.Settings.LookPresetFile.Write(Data(look));

    /// <summary>
    /// The share code of the look as it is now: the active look's name, what a preset saved now would hold, and the version (this one's when the
    /// look has changes).
    /// </summary>
    internal string ShareCode()
    {
        var look = ActiveLook;
        var now = look with
        {
            Made = LookChanges().Count > 0 ? MeitouVersion : look.Made,
            Values = SavedValues(),
            Mods = PlainFaithful ? [] : menu.LookMods.Capture(look.Mods),
            Faithful = FaithfulLook,
        };

        return global::Meitou.Settings.LookPresetFile.ShareCode(Data(now));
    }

    #endregion

    #region Roles

    /// <summary>
    /// Whether a setting is part of the look or of the quality: the look's (<see cref="LookRoles"/>) are the effects and their strengths, the
    /// quality's the distances and the detail. As the Graphics tabs were split before they were grouped by feature, so the looks and the tiers set
    /// what they set before.
    /// </summary>
    static string Role(string label, bool toggle) => toggle ? ToggleRole(label) : SliderRole(label);

    /// <summary>
    /// A look switch's role (its group) by its label.
    /// </summary>
    static string ToggleRole(string label) => label switch
    {
        "Interior lamps" or "Lamp warmth" or "People in closed buildings" => "Advanced",
        "Anti-aliasing" or "Weather particles" or "Haze" => "Hidden",
        "Shadows" or "Indirect light" or "Indoor GI" or "Ambient occlusion" or "Light shafts" or "Planetshine" or "PBR highlights"
            or "Linear lighting" or "Light through grass" or "Fires by day" or "Soft grazing sun" => "Light",
        WorldFrame.VolumetricHazeSwitch or "Night air" or "Night sky" or "Clouds" or "High Altitude Clouds" or "Cloud shadows"
            or "Cloud shadows in fog" or "Heat haze" or "Fog" or "Lit dust" => "Sky",
        "Tone map and grade" or "Adaptive exposure" or "Night grading" or "Dithering" or WorldFrame.BloomSwitch
            or WorldFrame.DepthOfFieldSwitch or WorldFrame.CameraEffectsSwitch or WorldFrame.VignetteSwitch or WorldFrame.FilmGrainSwitch
            or WorldFrame.LetterboxSwitch => "Colour",
        "Water" or "Water surface shadows" or "Physical water shading" or "Clouds in water reflections"
            or "Optical wave caustics" or "Water algae and scum" or "Underwater view" => "Water",
        "Skin" => "Skin",
        "Ground normal maps" or "Hair highlights" or "Cloth sheen" or "Skin sheen and glow" or "Eye catchlights"
            or "Metal on characters" or "Polished armour" or "Metal on buildings" or "Glass bottles" => "Surfaces",
        "Draw distances" or "Foliage ranges" or "Far impostors" => "Distances",
        _ => "Detail",
    };

    /// <summary>
    /// A look slider's role (its group) by its label prefix.
    /// </summary>
    static string SliderRole(string label)
    {
        // The technique choices stand for switches the looks and tiers already set: not a look value of their own.
        if (WorldFrame.ChoiceSliders.Contains(label)) return "Choice";

        bool S(string prefix) => label.StartsWith(prefix, StringComparison.Ordinal);
        if (label == WorldFrame.SunStrengthSlider || S("Ambient") || S("Night ambient") || S("Light shafts") || S("Planetshine")
            || label == WorldFrame.GiBounceIntensitySlider || label == WorldFrame.GiBounceSaturationSlider)
            return "Light";

        if (S("Haze") || S("Volumetric haze") || S("Heat haze") || label == WorldFrame.HazeDistanceSlider || label == WorldFrame.CloudHeightSlider
            || label == WorldFrame.SunSizeSlider || WorldFrame.HighCloudSliders.Contains(label))
            return "Sky";

        if (label == WorldFrame.ExposureSlider || S("Tone map") || S("Hybrid") || S("Custom curve") || S("Grading") || S("Night grading")
            || S("Adaptive exposure") || S("Bloom") || S("Depth of field") || S("Vignette")
            || S("Film grain") || S("Letterbox")) return "Colour";

        if (label.Contains("clarity", StringComparison.Ordinal) || label.Contains("see-through", StringComparison.Ordinal)
            || label == WorldFrame.WaveScaleSlider) return "Water";

        if (label == WorldFrame.GroundParallaxDepthSlider) return "Surfaces";

        return IsDistanceSlider(label) ? "Distances" : "Detail";
    }

    /// <summary>
    /// Whether a slider sets a draw or detail distance.
    /// </summary>
    static bool IsDistanceSlider(string label)
    {
        bool S(string prefix) => label.StartsWith(prefix, StringComparison.Ordinal);
        return label == WorldFrame.ObjectDistanceSlider || label == WorldFrame.ShadowDistanceSlider || S("Landmark") || S("Distant towns")
            || S("Object LOD") || S("Foliage") || S("Large ") || S("Medium foliage") || S("Small foliage") || S("Impostor") || S("Grass draw")
            || S("Terrain detail") || S("Reflection range");
    }

    /// <summary>
    /// Whether a switch or slider is part of the look (presets set it): one with a look role, or one no tier sets that the look holds
    /// (<see cref="QualityTiers.HeldByLook"/>).
    /// </summary>
    internal static bool IsLook(string label, bool toggle) =>
        HasLookRole(label, toggle) || QualityTiers.HeldByLook.Contains(toggle ? SettingsMenu.SwitchKey(label) : label);

    /// <summary>
    /// Whether a switch or slider has one of the <see cref="LookRoles"/>; a quality tier's setting on a look tab does not count (light shafts
    /// quality, the indirect light: the tier sets it under the Meitou look, Faithful turns it off).
    /// </summary>
    static bool HasLookRole(string label, bool toggle) => SettingsMenu.GraphicsSection(label, toggle) != "Hidden"
        && LookRoles.Contains(Role(label, toggle))
        && (toggle ? !QualityTiers.PresetToggles.Any(p => p.Label == label) : !QualityTiers.PresetSliders.Any(p => p.Label == label));

    /// <summary>
    /// A Faithful / Meitou switch of the Graphics page that Faithful turns off (not the gameplay one, Interior lamps, nor the <see
    /// cref="PerformanceSwitches"/>).
    /// </summary>
    static bool IsGraphicsSwitch(Toggle t) =>
        t.Remaster && !PerformanceSwitches.Contains(t.Label) && SettingsMenu.GraphicsPages.Contains(SettingsMenu.GraphicsSection(t.Label, true));

    /// <summary>
    /// How much a setting costs, as a level a player can use on any machine: the GPU frame time one notch down saves (RTX 4090, 1440p, render
    /// scale 1) in five views, a hall full of characters at night, a city at night, a town by day, a close-up on sand and a wide view of a desert
    /// (docs/native-ui.md "Settings"): High 1 ms or more in one of them, Medium 0.3 ms or more, Low less, or only in some views. The distances
    /// and densities cost memory and streaming more than frame time. "Faster with Meitou": a switch whose Meitou side saves work.
    /// </summary>
    internal static string? ImpactOf(string label) => label switch
    {
        "Indirect light" or WorldFrame.GiCharactersSwitch or "Lamp shadows" or "Indoor GI" or "Planetshine" or "Reflections" or "Anti-aliasing"
            or "Hybrid GI" or WorldFrame.GiCacheSwitch or WorldFrame.TracedGrassSwitch or WorldFrame.SunShadowsChoice
            or WorldFrame.WaterReflectionSlider or "Ground parallax" or "Render scale (upscaler)" => "High impact",
        "Ambient occlusion" or "Ground-truth occlusion" or WorldFrame.GtaoQualitySlider or "Light shafts" or "Water" or "Clouds" or "Cloud shadows"
            or "Ground trails" or "Ground blend" or "Ground displacement (tessellation)" or "Ground parallax distance (m)"
            or WorldFrame.ShadowDistanceSlider or WorldFrame.ShadowMapSlider or "Shadow filter 0-2 (Meitou; 0 low-end)" or "Blood on surfaces"
            or "Moving shadows"
            or "Bloody footprints" or "Blood on weapons and gear" or "Water beads" or "Metal on buildings" or "Metal on characters"
            or "Fires by day" or "Skin sheen and glow" or "Eye catchlights" or "Anti-aliasing: 0 off 1 FXAA 2 SMAA 3 TAA 4 FSR 5 DLSS" or "Draw distances"
            or WorldFrame.DepthOfFieldSwitch => "Medium impact",
        "Night air" or "Night sky" or "Skin" or "Rock smoothing (tessellation)" or "Cloud shadows in fog" or "Bloom strength (0 = game)" or "Lit dust"
            or WorldFrame.BloomSwitch or "Heat haze" or "Blood cells" or WorldFrame.BloodDrawsSlider or "Item icons" or "Fog" or "Bolt tracers"
            or "Water contact foam, wakes and ripples" or "Water surface shadows" or "Physical water shading"
            or "Clouds in water reflections" or "Optical wave caustics" or "Water algae and scum" or "Underwater view"
            or "Light shafts air (0 = none)" or WorldFrame.ShaftQualitySlider
            or WorldFrame.SmaaQualitySlider or WorldFrame.GiRaysSwitch or WorldFrame.ShadowCascadesSlider or "Reflection range x (game 0.6)"
            or WorldFrame.ReflectionSamplesSlider or "Hair highlights" or "Cloth sheen"
            or "Lamp warmth" or "Soft grazing sun" or "Contact shadows" or "Glass bottles" or "Haze" or WorldFrame.VolumetricHazeSwitch or "Advanced materials" or "Mesh welding"
            or WorldFrame.FilteringSlider or WorldFrame.ObjectDistanceSlider or "Foliage draw distance x" or "Grass draw distance x"
            or "Large foliage range (F6 Meitou)" or "Medium foliage range" or "Small foliage range" or "Landmark distance (Meitou)"
            or "Distant towns (zones)" or "Object LOD distance x" or "Foliage LOD distance x (lod Meitou)" or WorldFrame.TerrainErrorSlider
            or WorldFrame.GrassDensitySlider or "Impostor distance (F7 Meitou)" or "Large impostor distance (F7 Meitou)"
            or "Ground displacement distance (m)" or WorldFrame.MaterialDistanceSlider or "Character draw distance" or WorldFrame.GroundReliefQualitySlider
            or WorldFrame.VignetteSwitch or WorldFrame.FilmGrainSwitch or WorldFrame.VignetteStrengthSlider or WorldFrame.GrainStrengthSlider
            or WorldFrame.LetterboxSwitch or WorldFrame.LetterboxAspectSlider
            or "High Altitude Clouds" or "Interactive grass" => "Low impact",
        "Far impostors" or "Foliage levels" or "Character levels" or "Weather particles" or "Shadows"
            or "People in closed buildings" => "Faster with Meitou",
        _ when label == WorldFrame.ParticleSliders[0] || label == WorldFrame.ParticleSliders[1] => "Low impact",
        _ when HasLookRole(label, false) || HasLookRole(label, true) => "No impact",
        _ => null,
    };

    #endregion

    #region Look toggles and sliders

    /// <summary>
    /// The technique choices in the order they are set.
    /// </summary>
    static readonly string[] ChoiceOrder = [WorldFrame.GiChoice, WorldFrame.OcclusionChoice, WorldFrame.SunShadowsChoice];

    /// <summary>
    /// The look switches (the Meitou features and the plain on / off parts of one, such as the hair highlights) with their keys and Meitou defaults.
    /// </summary>
    IEnumerable<(string Key, Toggle Toggle, bool Default)> LookToggles() =>
        menu.Values.Toggles.Select((t, i) => (SettingsMenu.SwitchKey(t.Label), t, menu.ToggleDefaults[i]))
            .Where(x => IsLook(x.t.Label, true));

    /// <summary>
    /// The look sliders (outside Display and Advanced) with their keys and Meitou defaults.
    /// </summary>
    IEnumerable<(string Key, Slider Slider, float Default)> LookSliders() =>
        menu.Values.Sliders
            .Select((s, i) => (s.Label, s, menu.Defaults[i]))
            .Where(x => SettingsMenu.Section(x.s.Label) is not ("Display" or "Advanced") && IsLook(x.s.Label, false));

    /// <summary>
    /// Whether <paramref name="look"/> has switch <paramref name="key"/> on: its value, else its look's (off in Faithful, else
    /// <paramref name="meitou"/>).
    /// </summary>
    static bool LookOn(LookPreset look, string key, bool meitou) => look.Values.TryGetValue(key, out float v) ? v >= 0.5f : !look.Faithful && meitou;

    /// <summary>
    /// Slider <paramref name="key"/>'s value in <paramref name="look"/>, else its look's (the game's in Faithful, else <paramref name="meitou"/>).
    /// </summary>
    static float LookValue(LookPreset look, string key, Slider slider, float meitou) =>
        look.Values.TryGetValue(key, out float v)
            ? v
            : look.Faithful
                ? GameValue(slider, meitou)
                : meitou;

    /// <summary>
    /// Whether the active look has switch <paramref name="label"/> on.
    /// </summary>
    bool PresetHas(string label)
    {
        var found = LookToggles().FirstOrDefault(x => x.Toggle.Label == label);
        return found.Toggle is not null && LookOn(ActiveLook, found.Key, found.Default);
    }

    /// <summary>
    /// Whether the quality tier holds this look switch off: one of <see cref="QualityTiers.LowOffSwitches"/> the preset has on, at Potato or Low, not
    /// kept on.
    /// </summary>
    bool CutAtLow(string label) =>
        QualityTiers.LowOffSwitches.Contains(label) && !menu.Config.KeepAtLow.Contains(label) && !FaithfulLook && PresetHas(label)
        && QualityTiers.HoldsLookOff(menu.Tiers.Tier);

    /// <summary>
    /// The switches Potato or Low holds off now.
    /// </summary>
    internal IEnumerable<string> LowCut() => QualityTiers.LowOffSwitches.Where(CutAtLow);

    /// <summary>
    /// The switches Potato or Low holds off, translated, as one list for a hint or notice.
    /// </summary>
    internal string LowCutList() => string.Join(", ", LowCut().Select(s => Loc.Tr(s)));

    /// <summary>
    /// The <see cref="QualityTiers.LowOffSwitches"/> as the preset and the tier say: off where Potato or Low cuts them, else the preset's.
    /// </summary>
    internal void ApplyLowCut()
    {
        foreach (var (key, toggle, meitou) in LookToggles().Where(x => QualityTiers.LowOffSwitches.Contains(x.Toggle.Label)))
        {
            bool on = LookOn(ActiveLook, key, meitou) && !CutAtLow(toggle.Label);
            if (toggle.Get() != on) toggle.Set(on);
        }
    }

    /// <summary>
    /// What a look switch is measured against: the active look's side (off, the game's, in plain Faithful).
    /// </summary>
    bool BaseToggle(string key, bool meitou) => LookOn(ActiveLook, key, meitou);

    /// <summary>
    /// What a look slider is measured against: the active look's value (the game's in plain Faithful: its Faithful mark, or its default where it
    /// has none).
    /// </summary>
    float BaseSlider(string key, Slider slider, float meitou) => LookValue(ActiveLook, key, slider, meitou);

    /// <summary>
    /// A slider's game value: its Faithful mark, else the one its label names ("Tone map (0 = game)"), else its default (a Meitou-only setting).
    /// </summary>
    static float GameValue(Slider slider, float meitou) =>
        UnderSwitch(slider.Label) ? meitou : slider.Faithful ?? LabelGameValue(slider.Label) ?? meitou;

    /// <summary>
    /// The look settings that differ from the game's (plain Faithful) or the active preset's (by key); a switch the tier holds off is not a change.
    /// Under a preset the mods' look settings count too (<see cref="LookModSettings"/>); plain Faithful leaves them alone.
    /// </summary>
    internal HashSet<string> LookChanges()
    {
        bool faithful = FaithfulLook;
        var changed = new HashSet<string>();
        foreach (var (key, toggle, meitou) in LookToggles())
        {
            if (faithful && !SettingsMenu.IsFaithfulToggle(toggle.Label)) continue;

            if (toggle.Get() != BaseToggle(key, meitou) && !(CutAtLow(toggle.Label) && !toggle.Get())) changed.Add(key);
        }

        foreach (var (key, slider, meitou) in LookSliders())
        {
            if (faithful && !SettingsMenu.IsFaithfulSlider(slider.Label)) continue;

            if (MathF.Abs(slider.Get() - BaseSlider(key, slider, meitou)) > 0.002f * (slider.Max - slider.Min))
                changed.Add(key);
        }
        if (!PlainFaithful) changed.UnionWith(menu.LookMods.Changes(ActiveLook.Mods));

        return changed;
    }

    /// <summary>
    /// Whether the look is Faithful (the game as it ships, every option still free to change) rather than a Meitou preset: saved (<see
    /// cref="UserConfig.FaithfulLook"/>); unknown, it is Faithful while every Faithful / Meitou effect switch is on the game's side (one that does
    /// not take, such as indirect light without ray queries, is ignored; so are the tier's switches and the optional bloom). The guess is not saved:
    /// choosing a look saves it.
    /// </summary>
    internal bool FaithfulLook => menu.Config.FaithfulLook ?? menu.Values.Toggles
        .Where(t => IsGraphicsSwitch(t) && !t.Optional && !QualityTiers.PresetToggles.Any(p => p.Label == t.Label)
            && !StuckSwitches.Contains(t.Label))
        .All(t => !t.Get());

    /// <summary>
    /// Applies <paramref name="look"/> and saves it as the choice: its look first when that is not the one on (<see cref="SwitchLook"/>), then its
    /// switches (one the tier holds off stays off), sliders and the mods' look settings.
    /// </summary>
    internal void ApplyLook(LookPreset look)
    {
        if (look.Faithful != FaithfulLook)
        {
            SwitchLook(look);
            return;
        }

        SetLookValues(look);
    }

    /// <summary>
    /// Makes <paramref name="look"/> the chosen one (its look saved) and sets what it sets. Plain Faithful keeps a saved Meitou preset to go back
    /// to (a Faithful one is dropped) and leaves the mods' look settings alone; Meitou is saved as no preset.
    /// </summary>
    void SetLookValues(LookPreset look)
    {
        menu.Config.FaithfulLook = look.Faithful;
        ChosenLook = look;
        if (look.Faithful) _lastFaithful = look;
        else _lastMeitou = look;

        if (!ReferenceEquals(look, FaithfulOwn))
            menu.Config.LookPreset = ReferenceEquals(look, MeitouLook) ? null : look.Name;
        else if (Looks().Any(l => l.Faithful && l.Name == menu.Config.LookPreset))
            menu.Config.LookPreset = null;

        foreach (var (key, toggle, meitou) in LookToggles())
        {
            SetLookSwitch(toggle, LookOn(look, key, meitou) && !CutAtLow(toggle.Label));
        }

        foreach (var (key, slider, meitou) in LookSliders())
        {
            slider.Set(LookValue(look, key, slider, meitou));
        }
        if (look.Faithful) SetFaithfulChoices(look);
        if (!ReferenceEquals(look, FaithfulOwn)) menu.LookMods.Apply(look.Mods);
    }

    /// <summary>
    /// Turns a look switch on or off, if it is not so already, as its row does: the tier's distances measured from its side go with it
    /// (<see cref="QualityTiers.KeepTier"/>), but while the look's side changes, which sets them itself (<see cref="SwitchLook"/>).
    /// </summary>
    void SetLookSwitch(Toggle toggle, bool on)
    {
        if (toggle.Get() == on) return;

        if (menu.Tiers.TierOverride is null) menu.Tiers.KeepTier(toggle.Label, () => toggle.Set(on));
        else toggle.Set(on);
    }

    /// <summary>
    /// A Faithful look's technique choices, as the launcher writes them: the preset's, else each at most Faithful's cap
    /// (<see cref="WorldFrame.FaithfulChoices"/>; one below kept, the sun's shadows off stay off).
    /// </summary>
    void SetFaithfulChoices(LookPreset look)
    {
        foreach (string label in ChoiceOrder)
        {
            if (menu.Values.Sliders.FirstOrDefault(s => s.Label == label) is not { } choice) continue;

            float cap = WorldFrame.FaithfulChoices[label];
            float target = look.Values.TryGetValue(label, out float own) ? own : MathF.Min(MathF.Round(choice.Get()), cap);
            if (MathF.Round(choice.Get()) != MathF.Round(target)) choice.Set(target);
        }
    }

    /// <summary>
    /// One look setting back to the game's value (plain Faithful) or the active preset's (a switch the tier holds off stays off).
    /// </summary>
    void ResetLook(string key)
    {
        foreach (var (k, toggle, meitou) in LookToggles())
        {
            if (k == key)
            {
                SetLookSwitch(toggle, BaseToggle(k, meitou) && !CutAtLow(toggle.Label));
            }
        }

        foreach (var (k, slider, meitou) in LookSliders())
        {
            if (k == key) slider.Set(BaseSlider(k, slider, meitou));
        }

        menu.Notice = PlainFaithful ? "Back to the game's value." : $"Back to {ActiveLook.Name}'s value.";
    }

    /// <summary>
    /// Switches the look to plain Faithful, or to Meitou with the saved Meitou preset, keeping the quality tier (<see cref="SwitchLook"/>).
    /// </summary>
    internal void SetFaithful(bool faithful) => SwitchLook(faithful ? FaithfulOwn : SavedLook(false));

    /// <summary>
    /// Switches between the Faithful and Meitou visual styles, restoring that side's last chosen or saved preset while keeping the quality tier.
    /// </summary>
    internal void SwitchMode(bool faithful)
    {
        if (faithful == FaithfulLook) return;

        var list = Looks();
        var target = faithful
            ? (_lastFaithful is { } lf && list.Contains(lf) ? lf : SavedLook(true))
            : (_lastMeitou is { } lm && list.Contains(lm) ? lm : SavedLook(false));
        SwitchLook(target);
    }

    /// <summary>
    /// Turns <paramref name="look"/>'s look on (Faithful or Meitou) with it, keeping the quality tier: its sliders are set again for the new look.
    /// </summary>
    void SwitchLook(LookPreset look)
    {
        // The tier stays: its sliders are measured from the switches' sides (Draw distances, Shadows), so they are set again for the new look.
        int tier = menu.Tiers.CurrentPreset();
        menu.Tiers.TierOverride = tier;
        try
        {
            SetLookSide(look, tier);
            if (tier < QualityTiers.CustomPreset)
            {
                foreach (var (p, slider) in menu.Tiers.PresetPairs())
                {
                    slider.Set(menu.Tiers.PresetTarget(p, slider, tier));
                }
            }
        }
        finally
        {
            menu.Tiers.TierOverride = null;
        }

        menu.Tiers.LastTier = tier;
        menu.Notice = !look.Faithful ? Loc.Tr("Meitou look: {1}.", look.Name)
            : ReferenceEquals(look, FaithfulOwn) ? "Faithful: every graphics feature as the game ships it."
            : Loc.Tr("Faithful look: {1}.", look.Name);
    }

    /// <summary>
    /// Saves <paramref name="look"/>'s side and sets its switches: Faithful's all off with the game's sliders, or Meitou's quality switches as
    /// <paramref name="tier"/> has them; then the look's own values.
    /// </summary>
    void SetLookSide(LookPreset look, int tier)
    {
        // Saved first: the switches the tier holds off follow the look.
        menu.Config.FaithfulLook = look.Faithful;
        if (look.Faithful)
        {
            SetFaithfulSwitchesAndSliders();
            if (tier < QualityTiers.CustomPreset) menu.Tiers.ApplyFaithfulSwitches(tier);
            SetLookValues(look);
            return;
        }

        // The Meitou quality switches as the tier has them, then the preset's look.
        SetMeitouSwitches(tier);
        SetLookValues(look);

        // The traced techniques follow the indirect light, which the look has just set.
        menu.Tiers.ApplyTracedSwitches(tier < QualityTiers.CustomPreset ? tier : QualityTiers.HighPreset);
    }

    /// <summary>
    /// Turns off the Faithful / Meitou switches that are on and the look sliders to the game's values.
    /// </summary>
    void SetFaithfulSwitchesAndSliders()
    {
        foreach (var toggle in menu.Values.Toggles.Where(t => IsGraphicsSwitch(t) && t.Get()))
        {
            toggle.Set(false);
            if (toggle.Get()) StuckSwitches.Add(toggle.Label);
        }

        foreach (var (_, slider, meitou) in LookSliders())
        {
            slider.Set(GameValue(slider, meitou));
        }
    }

    /// <summary>
    /// At start, with a Faithful look saved: the graphics switches that <paramref name="unsaved"/> says the settings file does not have (it was written
    /// before they existed) as that look has them, off but for a preset's own, where their start value is the Meitou one.
    /// </summary>
    internal void StartFaithful(Func<string, bool> unsaved)
    {
        var toggles = menu.Values.Toggles.Where(t => IsGraphicsSwitch(t) && unsaved(t.Label)).ToList();
        if (toggles.Count == 0) return;

        var look = SavedLook(faithful: true);
        foreach (var toggle in toggles)
        {
            bool on = LookOn(look, SettingsMenu.SwitchKey(toggle.Label), meitou: false);
            if (toggle.Get() != on) toggle.Set(on);
        }
    }

    /// <summary>
    /// Sets the Meitou quality switches as the tier has them; the active preset's look is applied after.
    /// </summary>
    void SetMeitouSwitches(int tier)
    {
        int switches = tier < QualityTiers.CustomPreset ? tier : QualityTiers.HighPreset;
        for (int i = 0; i < menu.Values.Toggles.Count; i++)
        {
            if (menu.Values.Toggles[i] is var t && IsGraphicsSwitch(t) && !IsLook(t.Label, true))
            {
                bool on = QualityTiers.PresetToggles.FirstOrDefault(p => p.Label == t.Label) is { } tierSwitch
                    ? QualityTiers.SwitchTarget(tierSwitch, menu.ToggleDefaults[i], switches)
                    : menu.ToggleDefaults[i];
                if (t.Get() != on) t.Set(on);
            }
        }
    }

    #endregion

    #region Saving presets

    /// <summary>
    /// Saves the look as the player's preset <paramref name="name"/>, of the look on, and makes it the active one; null (the notice says why) when
    /// its file could not be written.
    /// </summary>
    internal LookPreset? SaveLook(string name)
    {
        var saved = new LookPreset(name, "mine", MeitouVersion, SavedValues(), Path.Combine(PresetFolder, MakeFileName(name)))
        {
            Mods = menu.LookMods.Capture(ActiveLook.Mods),
            Faithful = FaithfulLook,
        };
        if (!WritePreset(saved)) return null;

        var list = Looks();
        int at = list.FindIndex(l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (at >= 0)
        {
            list[at] = saved;
        }
        else
        {
            list.Add(saved);
        }

        ApplyLook(saved);
        return saved;
    }

    /// <summary>
    /// The look values a preset saved now holds: those that differ from Meitou's and, on Faithful, from the game's (so a game older than the
    /// preset's look reads it as close as a Meitou preset can be). A Faithful preset holds the technique choices above Faithful's caps
    /// (<see cref="WorldFrame.FaithfulChoices"/>) too: the game and the launcher set them, and cap the others (<see cref="SetFaithfulChoices"/>).
    /// </summary>
    Dictionary<string, float> SavedValues()
    {
        bool faithful = FaithfulLook;
        var set = new Dictionary<string, float>();
        foreach (var (key, toggle, meitou) in LookToggles())
        {
            bool on = toggle.Get() || CutAtLow(toggle.Label);   // a switch the tier holds off keeps the preset's side
            if (on != meitou || faithful && on) set[key] = on ? 1 : 0;
        }

        foreach (var (key, slider, meitou) in LookSliders())
        {
            float tolerance = 0.002f * (slider.Max - slider.Min);
            bool fromGame = faithful && MathF.Abs(slider.Get() - GameValue(slider, meitou)) > tolerance;
            if (MathF.Abs(slider.Get() - meitou) > tolerance || fromGame) set[key] = MathF.Round(slider.Get(), 3);
        }

        if (!faithful) return set;

        foreach (var choice in menu.Values.Sliders.Where(c => WorldFrame.FaithfulChoices.ContainsKey(c.Label)))
        {
            if (MathF.Round(choice.Get()) > WorldFrame.FaithfulChoices[choice.Label]) set[choice.Label] = MathF.Round(choice.Get());
        }

        return set;
    }

    /// <summary>
    /// Deletes the player's preset <paramref name="look"/> (its file too) and applies its look's built-in one.
    /// </summary>
    internal void DeleteLook(LookPreset look)
    {
        if (look.File is { } file && !menu.NoDiskWrites)
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        if (ReferenceEquals(_lastFaithful, look)) _lastFaithful = null;
        if (ReferenceEquals(_lastMeitou, look)) _lastMeitou = null;
        Looks().Remove(look);
        ApplyLook(BuiltIn(look.Faithful));
    }

    /// <summary>
    /// The file name of a preset named <paramref name="name"/>.
    /// </summary>
    static string MakeFileName(string name) => global::Meitou.Settings.LookPresetFile.FileName(name);

    /// <summary>
    /// <paramref name="stem"/>, or it with a number, so no look has the name.
    /// </summary>
    internal string FreeName(string stem) => global::Meitou.Settings.LookPresetFile.FreeName(stem, Looks().Select(l => l.Name));

    /// <summary>
    /// Adds the preset of the clipboard's share code under a free name and applies it; the notice says when the clipboard holds none.
    /// </summary>
    internal void PasteLook()
    {
        if (global::Meitou.Settings.LookPresetFile.FromShareCode(menu.Player.ClipboardRead?.Invoke()) is not { } read
            || FromData(read, "pasted") is not { } pasted)
        {
            menu.Notice = "The clipboard holds no preset code (MT1:…). Copy one with Share first.";
            return;
        }

        if (SaveLookAs(pasted with { Name = FreeName(pasted.Name) }) is { } look)
            menu.Notice = $"{look.Name} pasted and loaded (made on Meitou {look.Made}).";
    }

    /// <summary>
    /// Adds <paramref name="preset"/> as a preset of the player's and makes it the active one; null (the notice says why) when its file could not
    /// be written.
    /// </summary>
    LookPreset? SaveLookAs(LookPreset preset)
    {
        var look = preset with { Source = "mine", File = Path.Combine(PresetFolder, MakeFileName(preset.Name)) };
        if (!WritePreset(look)) return null;

        Looks().Add(look);
        ApplyLook(look);
        return look;
    }

    /// <summary>
    /// Writes a preset's file (the showcase writes none); false, with the reason in the notice, when it could not be written.
    /// </summary>
    bool WritePreset(LookPreset look)
    {
        if (menu.NoDiskWrites) return true;
        try
        {
            Directory.CreateDirectory(PresetFolder);
            File.WriteAllText(look.File!, WriteLook(look));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            menu.Notice = "Could not write the preset: " + e.Message;
            return false;
        }
    }

    #endregion

    #region Showcase and rows

    /// <summary>
    /// Switches the look to plain Faithful or Meitou (the settings showcase: <c>--settings-showcase</c> with <c>--screenshot</c>, the Graphics page
    /// offscreen).
    /// </summary>
    internal void ShowcaseFaithful(bool faithful) => SetFaithful(faithful);

    /// <summary>
    /// Applies look <paramref name="index"/> and returns its name (the settings showcase).
    /// </summary>
    internal string ShowcaseLook(int index)
    {
        ApplyLook(Looks()[index]);
        return Looks()[index].Name;
    }

    /// <summary>
    /// How many looks there are (the settings showcase).
    /// </summary>
    internal int ShowcaseLookCount => Looks().Count;

    /// <summary>
    /// A Graphics row, with its performance impact. A look row is marked when it differs from the game's (Faithful) or the active preset's value; a
    /// costly look switch the tier holds off says so, and turning it on keeps it on at Potato and Low.
    /// </summary>
    internal SettingsMenu.Entry LookRow(SettingsMenu.Entry entry, string key, string label, bool toggle, HashSet<string> changes)
    {
        entry = entry with { Impact = ImpactOf(label), Raw = label };
        if (!IsLook(label, toggle)) return entry;

        if (toggle && entry.Toggle is { } cut && CutAtLow(label) && !cut.Get())
        {
            return entry with
            {
                Warn = true,
                Hint = "Off at Potato and Low quality. Choose Meitou to keep it on there.",
                Toggle = cut with
                {
                    Set = v =>
                    {
                        if (v && !menu.Config.KeepAtLow.Contains(label)) menu.Config.KeepAtLow.Add(label);
                        cut.Set(v);
                    },
                },
            };
        }

        if (toggle && entry.Toggle is { } kept && menu.Config.KeepAtLow.Contains(label))
        {
            entry = entry with
            {
                Toggle = kept with
                {
                    Set = v =>
                    {
                        if (!v) menu.Config.KeepAtLow.Remove(label);
                        kept.Set(v);
                    },
                },
            };
        }

        return entry with { Changed = changes.Contains(key), Reset = () => ResetLook(key) };
    }

    #endregion
}