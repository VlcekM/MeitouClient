using System.Globalization;
using Meitou.Content;
using Meitou.Data.Ui;
using Meitou.Translation;
using Meitou.Data.World;
using Meitou.Game.Effects;
using Meitou.Game.Host;
using Meitou.Game.Host.Cameras;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Title;
using Meitou.Simulation.Session;
using Xmas = Meitou.Simulation.ChristmasState;
using AudioSettings = Meitou.Game.Audio.AudioSettings;

namespace Meitou.Game.Settings;

/// <summary>
/// The Interface, Controls, Advanced, Audio, Gameplay and Fixes pages: their rows and the sliders made for them.
/// </summary>
sealed class GamePages(SettingsMenu menu)
{
    /// <summary>Group the optional ground-floor rules without changing character-based visibility.</summary>
    void InteriorRows(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Show building interiors", "Enable the selected ground-floor views without changing occupied buildings.",
            Toggle: new("Show building interiors", () => menu.Config.InteriorViewsEnabled,
                v => menu.Config.ShowBuildingInteriors = v, OnOff: true)));
        if (!menu.Config.InteriorViewsEnabled) return;
        result.Add(new("Build mode only", "Use the selected interior views only while building.",
            Toggle: new("Build mode only", () => menu.Config.InteriorsBuildOnly,
                v => menu.Config.InteriorsBuildOnly = v, OnOff: true), Depth: 1));
        result.Add(new("Show all owned interiors in build mode", "Open your buildings on the ground floor while building.",
            Toggle: new("Show all owned interiors in build mode", () => menu.Config.BuildInteriors,
                v => menu.Config.BuildInteriors = v, OnOff: true), Depth: 1));
        result.Add(new("Show interiors under cursor", "Reveal the ground floor under the cursor.",
            Toggle: new("Show interiors under cursor", () => menu.Config.HoverInteriors,
                v => menu.Config.HoverInteriors = v, OnOff: true), Depth: 1));
        result.Add(new("Show interiors at camera focus", "Reveal the ground floor at the point the camera rotates around.",
            Toggle: new("Show interiors at camera focus", () => menu.Config.CameraInteriors,
                v => menu.Config.CameraInteriors = v, OnOff: true), Depth: 1));
    }

    /// <summary>Inventory placement and optional persistence.</summary>
    void WindowRows(List<SettingsMenu.Entry> result)
    {
        var screens = menu.Player.FaithfulScreens;
        result.Add(new("Remember window positions", "Restore inventory and trade windows where you moved them.",
            Toggle: new("Remember window positions", () => menu.Config.RememberWindows,
                v => screens.Remember(menu.Config, v, menu.Config.PersistWindows), OnOff: true)));
        if (!menu.Config.RememberWindows) return;
        result.Add(new("Remember across sessions", "Keep window positions after restarting the game.",
            Toggle: new("Remember across sessions", () => menu.Config.PersistWindows,
                v => screens.Remember(menu.Config, true, v), OnOff: true), Depth: 1));
        result.Add(new("Reset window positions", "Clear all remembered window positions.", Run: menu.Player.InventoryLayout.ResetPositions, Depth: 1));
    }

    /// <summary>Local appearance controls for the Extras page.</summary>
    void BodyRows(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Body Morph Cap", "Limit physique changes without affecting actual stats.",
            Toggle: new("Body Morph Cap", () => menu.Config.BodyMorphCap, v => menu.Config.BodyMorphCap = v, OnOff: true)));
        if (!menu.Config.BodyMorphCap) return;
        result.Add(new("Apply to player characters", "Include player characters as well as NPCs.",
            Toggle: new("Apply to player characters", () => menu.Config.CapPlayerBody,
                v => menu.Config.CapPlayerBody = v, OnOff: true), Depth: 1));
        result.Add(new("Body morph limit", "Maximum level for strength, smithing and muscle definition.",
            Slider: new("Body morph limit", 1, 1000, () => menu.Config.BodyMorphLimit,
                v => menu.Config.BodyMorphLimit = (int)MathF.Round(v), "0", Meitou: 100, Step: 1), Depth: 1));
    }

    #region Fields

    /// <summary>
    /// The ground repair setting as named in both the Fixes page and multiplayer join errors.
    /// </summary>
    internal const string GroundLabel = "Holes and needles in the ground";

    /// <summary>
    /// OpenAL Soft's prefix on every output's name, left out of the Output device row.
    /// </summary>
    const string OpenAlDevicePrefix = "OpenAL Soft on ";

    /// <summary>
    /// The player squad and faction cap sliders' labels (Advanced settings).
    /// </summary>
    internal const string MaxFactionSizeLabel = "Max faction size", MaxSquadSizeLabel = "Max squad size", MaxSquadsLabel = "Max squads";

    /// <summary>
    /// The bed and bedroll healing sliders' labels (Advanced settings).
    /// </summary>
    internal const string BedHealRateLabel = "Bed healing", BedrollHealRateLabel = "Bedroll healing";

    /// <summary>
    /// The Main menu transition speed slider (the sky flight's speed from the title).
    /// </summary>
    readonly Slider _mainMenuTransitionSpeed = new("Main menu transition speed", SkyArrival.MinSpeed, SkyArrival.MaxSpeed,
        () => menu.Config.MainMenuTransitionSpeed, v => menu.Config.MainMenuTransitionSpeed = v, "0.00'x'");

    /// <summary>
    /// The In-game transition speed slider (the sky flight's speed in play).
    /// </summary>
    readonly Slider _inGameTransitionSpeed = new("In-game transition speed", SkyArrival.MinSpeed, SkyArrival.MaxSpeed,
        () => menu.Config.InGameTransitionSpeed, v => menu.Config.InGameTransitionSpeed = v, "0.00'x'");

    /// <summary>
    /// The Character flight time slider, 0.5 to 6 seconds.
    /// </summary>
    readonly Slider _characterFlightTime = new("Character flight time", 0.5f, 6, () => menu.Config.CharacterFlightSeconds,
        v => menu.Config.CharacterFlightSeconds = v, "0.0' s'");
    /// <summary>
    /// Rolling instant-replay buffer duration in game seconds.
    /// </summary>
    readonly Slider _instantReplayLength = new("Instant replay length", 30, 300, () => menu.Config.InstantReplaySeconds,
        v => menu.Config.InstantReplaySeconds = MathF.Round(v / 15f) * 15f, "0' s'");

    /// <summary>
    /// The camera rotation speed slider, made on first use.
    /// </summary>
    Slider? _cameraRotateSpeed;

    /// <summary>
    /// The camera move and zoom speed sliders, made on first use.
    /// </summary>
    Slider? _cameraMoveSpeed, _cameraZoomSpeed;

    /// <summary>
    /// The Shift pan multiplier slider, made on first use.
    /// </summary>
    Slider? _shiftPanMultiplier;
    /// <summary>
    /// The Corpse flies range slider, made on first use.
    /// </summary>
    Slider? _corpseFlyRange;

    /// <summary>
    /// Proximity voice chat volume, microphone gain and activation threshold sliders, made on first use.
    /// </summary>
    Slider? _voiceVolume, _voiceMicGain, _voiceThreshold, _voiceInteriorMuffle;

    /// <summary>
    /// The audio sliders, made on first use.
    /// </summary>
    Slider[]? _audioSliders;

    /// <summary>
    /// The gameplay multiplier sliders, made on first use.
    /// </summary>
    Slider[]? _gameplaySliders;

    /// <summary>
    /// The auto save time slider, made on first use.
    /// </summary>
    Slider? _autoSaveSlider;

    /// <summary>
    /// The attackers per target slider, made on first use.
    /// </summary>
    Slider? _attackSlotsSlider;

    /// <summary>
    /// The harpoon limit slider, made on first use.
    /// </summary>
    Slider? _harpoonLimitSlider;

    /// <summary>
    /// The fast and fastest speed sliders, made on first use.
    /// </summary>
    Slider? _fastSpeedSlider, _fastestSpeedSlider;

    /// <summary>
    /// The squad and others' XP sliders, made on first use.
    /// </summary>
    Slider? _squadXpSlider, _othersXpSlider;

    /// <summary>
    /// The healing rate slider, made on first use.
    /// </summary>
    Slider? _healingRateSlider;

    /// <summary>
    /// The bed and bedroll healing sliders, made on first use.
    /// </summary>
    Slider? _bedHealRateSlider, _bedrollHealRateSlider;

    /// <summary>
    /// The skills' own Squad XP sliders, in <see cref="SkillXp.Skills"/>' order, made on first use.
    /// </summary>
    Slider[]? _skillXpSliders;

    /// <summary>
    /// The player faction size, squad size and squad count limit sliders, made on first use.
    /// </summary>
    Slider? _maxFactionSizeSlider, _maxSquadSizeSlider, _maxSquadsSlider;

    /// <summary>
    /// The dropped items kept slider, made on first use.
    /// </summary>
    Slider? _groundItemsSlider;

    /// <summary>
    /// The highlight range slider, made on first use.
    /// </summary>
    Slider? _highlightReachSlider;

    /// <summary>
    /// The multiplayer player tag range slider, made on first use.
    /// </summary>
    Slider? _playerTagRangeSlider;

    /// <summary>
    /// The multiplayer player tag dots threshold slider, made on first use.
    /// </summary>
    Slider? _playerTagDotsSlider;

    /// <summary>
    /// The follow camera offset's height and side sliders, made on first use.
    /// </summary>
    Slider? _followRaiseSlider, _followSideSlider;

    #endregion

    /// <summary>
    /// The camera rotation speed slider, in half steps; a change goes to <see cref="SettingsMenu.CameraRotateSpeedChanged"/>.
    /// </summary>
    internal Slider CameraRotateSpeed => _cameraRotateSpeed ??= new("Camera rotation speed", UserConfig.MinCameraRotateSpeed,
        UserConfig.MaxCameraRotateSpeed, () => menu.Config.CameraRotateSpeed,
        v =>
        {
            menu.Config.CameraRotateSpeed = MathF.Round(v * 2) / 2;
            menu.CameraRotateSpeedChanged?.Invoke(menu.Config.CameraRotateSpeed);
        },
        "0.#", Faithful: Data.World.KenshiCamera.DefaultRotateSpeed);

    /// <summary>
    /// The camera move speed slider (the game's default when unset).
    /// </summary>
    Slider CameraMoveSpeed => _cameraMoveSpeed ??= CameraSpeedSlider("Camera move speed", UserConfig.MinCameraMoveSpeed,
        UserConfig.MaxCameraMoveSpeed, () => menu.Config.CameraMoveSpeed ?? Data.World.KenshiCamera.DefaultMoveSpeed,
        v => menu.Config.CameraMoveSpeed = v, Data.World.KenshiCamera.DefaultMoveSpeed);

    /// <summary>
    /// The camera zoom speed slider (the game's default when unset).
    /// </summary>
    Slider CameraZoomSpeed => _cameraZoomSpeed ??= CameraSpeedSlider("Camera zoom speed", UserConfig.MinCameraZoomSpeed,
        UserConfig.MaxCameraZoomSpeed, () => menu.Config.CameraZoomSpeed ?? Data.World.KenshiCamera.DefaultZoomSpeed,
        v => menu.Config.CameraZoomSpeed = v, Data.World.KenshiCamera.DefaultZoomSpeed);

    /// <summary>
    /// The Shift pan multiplier slider in 25% steps, marked at Meitou's 200%; a change goes to <see cref="SettingsMenu.CameraChanged"/>.
    /// </summary>
    Slider ShiftPanMultiplier => _shiftPanMultiplier ??= new("Shift pan speed", UserConfig.MinShiftPanMultiplier,
        UserConfig.MaxShiftPanMultiplier, () => menu.Config.ShiftPanMultiplier, SetShiftPanMultiplier, "0.00", Text: v => $"{v * 100:0}%",
        Meitou: UserConfig.DefaultShiftPanMultiplier, Scale: 100, Step: 0.25f);

    /// <summary>
    /// The Corpse flies range slider in 5% steps, marked at Meitou's 30%.
    /// </summary>
    Slider CorpseFlyRange => _corpseFlyRange ??= new("Corpse flies range", UserConfig.MinCorpseFlyRange, UserConfig.MaxCorpseFlyRange,
        () => menu.Config.CorpseFlyRange, SetCorpseFlyRange, "0.00", Text: v => $"{v * 100:0}%", Meitou: UserConfig.DefaultCorpseFlyRange,
        Scale: 100, Step: 0.05f);

    /// <summary>
    /// Proximity voice chat playback volume slider (0%..200% in 5% steps).
    /// </summary>
    Slider VoiceVolumeSlider => _voiceVolume ??= new("Voice volume", UserConfig.MinVoiceGain, UserConfig.MaxVoiceGain,
        () => menu.Config.VoiceVolume,
        v => menu.Config.VoiceVolume = Math.Clamp(MathF.Round(v * 20) / 20, UserConfig.MinVoiceGain, UserConfig.MaxVoiceGain),
        "0.00", Text: v => $"{v * 100:0}%", Scale: 100, Step: 0.05f);

    /// <summary>
    /// Proximity voice microphone input gain slider (0%..200% in 5% steps).
    /// </summary>
    Slider VoiceMicGainSlider => _voiceMicGain ??= new("Microphone gain", UserConfig.MinVoiceGain, UserConfig.MaxVoiceGain,
        () => menu.Config.VoiceMicGain,
        v => menu.Config.VoiceMicGain = Math.Clamp(MathF.Round(v * 20) / 20, UserConfig.MinVoiceGain, UserConfig.MaxVoiceGain),
        "0.00", Text: v => $"{v * 100:0}%", Scale: 100, Step: 0.05f);

    /// <summary>
    /// Proximity voice activation sensitivity threshold slider (0%..100% in 2% steps).
    /// </summary>
    Slider VoiceThresholdSlider => _voiceThreshold ??= new("Voice threshold", 0, 1,
        () => menu.Config.VoiceThreshold,
        v => menu.Config.VoiceThreshold = Math.Clamp(MathF.Round(v * 50) / 50, 0, 1),
        "0.00", Text: v => $"{v * 100:0}%", Scale: 100, Step: 0.02f);

    /// <summary>
    /// Proximity voice indoor/outdoor wall muffling strength slider (0%..100% in 5% steps).
    /// </summary>
    Slider VoiceInteriorMuffleSlider => _voiceInteriorMuffle ??= new("Indoor voice muffling", 0, 1,
        () => menu.Config.VoiceInteriorMuffle,
        v => menu.Config.VoiceInteriorMuffle = Math.Clamp(MathF.Round(v * 20) / 20, 0, 1),
        "0.00", Text: v => $"{v * 100:0}%", Scale: 100, Step: 0.05f);

    /// <summary>
    /// The corpse flies' range, rounded to 5% and clamped, into the config.
    /// </summary>
    void SetCorpseFlyRange(float v) =>
        menu.Config.CorpseFlyRange = Math.Clamp(MathF.Round(v * 20) / 20, UserConfig.MinCorpseFlyRange, UserConfig.MaxCorpseFlyRange);

    /// <summary>
    /// The Shift pan multiplier, rounded to 25% and clamped, into the config and the camera.
    /// </summary>
    void SetShiftPanMultiplier(float v)
    {
        float multiplier = Math.Clamp(MathF.Round(v * 4) / 4, UserConfig.MinShiftPanMultiplier, UserConfig.MaxShiftPanMultiplier);
        menu.Config.ShiftPanMultiplier = multiplier;
        menu.CameraChanged?.Invoke();
    }

    /// <summary>
    /// A camera speed slider in whole steps, marked at the game's <paramref name="original"/>; a change goes to <see
    /// cref="SettingsMenu.CameraChanged"/>.
    /// </summary>
    Slider CameraSpeedSlider(string label, float min, float max, Func<float> get, Action<float> set, float original) =>
        new(label, min, max, get,
            v =>
            {
                set(MathF.Round(v));
                menu.CameraChanged?.Invoke();
            },
            "0", Faithful: original);

    /// <summary>
    /// The audio sliders of the original's options (docs/formats/settings.md); each writes <see cref="UserConfig.Audio"/> and calls <see
    /// cref="SettingsMenu.AudioChanged"/>.
    /// </summary>
    Slider[] AudioSliders => _audioSliders ??=
    [
        Volume("Music volume", a => a.Music, (a, v) => a with { Music = v }),
        Volume("Ambient volume", a => a.Ambient, (a, v) => a with { Ambient = v }),
        Volume("Footstep volume", a => a.Footstep, (a, v) => a with { Footstep = v }),
        Volume("Sfx volume", a => a.Sfx, (a, v) => a with { Sfx = v }),
        Volume("UI volume", a => a.Ui, (a, v) => a with { Ui = v }),
        Volume("VO volume", a => a.Vo, (a, v) => a with { Vo = v }),
        Volume("Machine volume", a => a.Machine, (a, v) => a with { Machine = v }, faithful: 1),
        new("Music frequency", AudioSettings.MinFrequency, AudioSettings.MaxFrequency,
            () => (menu.Config.Audio ??= new()).MusicFrequency,
            v =>
            {
                menu.Config.Audio = (menu.Config.Audio ?? new()) with { MusicFrequency = MathF.Round(v) };
                menu.AudioChanged?.Invoke();
            },
            "0", Text: v => $"{v:0} min", Faithful: 5),
        // Meitou's voice cap (docs/audio.md "Voice cap"): the top of the track mixes every sound.
        new("Sound voices", AudioSettings.MinVoices, AudioSettings.MaxVoices,
            () => (menu.Config.Audio ??= new()).Voices,
            v =>
            {
                menu.Config.Audio = (menu.Config.Audio ?? new()) with { Voices = (int)MathF.Round(v / 8) * 8 };
                menu.AudioChanged?.Invoke();
            },
            "0", Text: v => v >= AudioSettings.MaxVoices ? "All" : $"{v:0}", Faithful: AudioSettings.MaxVoices, Meitou: AudioSettings.MeitouVoices),
        // Meitou's hearing range (docs/audio.md "Hearing range"): a factor on every distance sounds are heard from.
        new("Sound range", AudioSettings.MinRange, AudioSettings.MaxRange,
            () => (menu.Config.Audio ??= new()).Range,
            v =>
            {
                float range = Math.Clamp(MathF.Round(v * 4) / 4, AudioSettings.MinRange, AudioSettings.MaxRange);
                menu.Config.Audio = (menu.Config.Audio ?? new()) with { Range = range };
                menu.AudioChanged?.Invoke();
            },
            "0.##", Text: v => $"{v:0.##}x", Faithful: 1, Meitou: AudioSettings.MeitouRange),
    ];

    /// <summary>
    /// The four sliders of the original's Gameplay page (docs/formats/settings.md "Gameplay"); each writes <see cref="UserConfig.Gameplay"/>.
    /// </summary>
    Slider[] GameplaySliders => _gameplaySliders ??=
    [
        Multiplier("Squad size multiplier", GameplaySettings.MinSquadSize, GameplaySettings.MaxSquadSize, g => g.SquadSize,
            (g, v) => g with { SquadSize = v }),
        Multiplier("Global population multiplier", GameplaySettings.MinPopulation, GameplaySettings.MaxPopulation, g => g.Population,
            (g, v) => g with { Population = v }),
        Multiplier("Town raid events: size", GameplaySettings.MinRaidSize, GameplaySettings.MaxRaidSize, g => g.RaidSize,
            (g, v) => g with { RaidSize = v }),
        Multiplier("Town raid events: frequency", GameplaySettings.MinRaidFrequency, GameplaySettings.MaxRaidFrequency, g => g.RaidFrequency,
            (g, v) => g with { RaidFrequency = v }),
    ];

    /// <summary>
    /// A gameplay multiplier slider in steps of 0.05, marked at 1 (the game's); a change saves through <see cref="SetGameplay"/>.
    /// </summary>
    Slider Multiplier(string label, float min, float max, Func<GameplaySettings, float> get, Func<GameplaySettings, float, GameplaySettings> set) =>
        new(label, min, max, () => get(menu.WorldConfig.Gameplay ??= new()),
            v => SetGameplay(set(menu.WorldConfig.Gameplay ?? new(), Math.Clamp(MathF.Round(v * 20) / 20, min, max))),
            "0.##", Faithful: 1);

    /// <summary>
    /// The auto save time slider, whole minutes, marked at the game's 10.
    /// </summary>
    Slider AutoSaveSlider => _autoSaveSlider ??= new("Auto save time (minutes)", GameplaySettings.MinAutoSaveMinutes,
        GameplaySettings.MaxAutoSaveMinutes, () => (menu.WorldConfig.Gameplay ??= new()).AutoSaveMinutes,
        v => SetGameplay((menu.WorldConfig.Gameplay ?? new()) with { AutoSaveMinutes = MathF.Round(v) }), "0", Text: v => $"{v:0} min", Faithful: 10);

    /// <summary>
    /// Sets the gameplay settings.
    /// </summary>
    void SetGameplay(GameplaySettings value) => menu.SetWorldSetting(nameof(UserConfig.Gameplay), c => c.Gameplay = value);

    /// <summary>
    /// A volume slider 0..1 shown as a percentage, marked at the game's value (<paramref name="faithful"/>: 0.5, the original's volumes' default);
    /// a change calls <see cref="SettingsMenu.AudioChanged"/>.
    /// </summary>
    Slider Volume(string label, Func<AudioSettings, float> get, Func<AudioSettings, float, AudioSettings> set, float faithful = 0.5f) =>
        new(label, 0, 1, () => get(menu.Config.Audio ??= new()),
            v =>
            {
                menu.Config.Audio = set(menu.Config.Audio ?? new(), Math.Clamp(v, 0, 1));
                menu.AudioChanged?.Invoke();
            },
            "0.00", Text: v => $"{v * 100:0}%", Faithful: faithful, Scale: 100);

    /// <summary>
    /// The attackers per target slider, 1 to 5, its Faithful value the loaded game data's (<see cref="SettingsMenu.LoadedAttackSlots"/>, which a mod
    /// may raise).
    /// </summary>
    internal Slider AttackSlotsSlider => _attackSlotsSlider ??= new("Attackers per target", 1, Simulation.Combat.CombatSystem.MaxAttackSlots,
        () => menu.WorldConfig.ShownAttackSlots(menu.LoadedAttackSlots),
        v => menu.SetWorldSetting(nameof(UserConfig.AttackSlots), c => c.ChooseAttackSlots((int)MathF.Round(v), menu.LoadedAttackSlots)), "0",
        Faithful: menu.LoadedAttackSlots, Meitou: UserConfig.MeitouAttackSlots);

    /// <summary>
    /// The harpoon limit slider (logarithmic, whole counts), marked at the game's default.
    /// </summary>
    Slider HarpoonLimitSlider => _harpoonLimitSlider ??= new("Harpoon limit", Simulation.Combat.RangedTuning.MinStuckLimit,
        Simulation.Combat.RangedTuning.MaxStuckLimit, () => (menu.WorldConfig.Gameplay ??= new()).HarpoonLimit,
        v => SetGameplay((menu.WorldConfig.Gameplay ?? new()) with { HarpoonLimit = ClampHarpoonLimit(v) }), "0", Logarithmic: true,
        Faithful: Simulation.Combat.RangedTuning.DefaultStuckLimit);

    /// <summary>
    /// A stuck-limit slider value as a whole count within the ranged tuning's bounds.
    /// </summary>
    static int ClampHarpoonLimit(float v) =>
        Math.Clamp((int)MathF.Round(v), Simulation.Combat.RangedTuning.MinStuckLimit, Simulation.Combat.RangedTuning.MaxStuckLimit);

    /// <summary>
    /// The squad XP slider, marked at the game's rate.
    /// </summary>
    Slider SquadXpSlider => _squadXpSlider ??= XpRate("Squad XP", nameof(UserConfig.SquadXp), c => c.SquadXp, (c, v) => c.SquadXp = v);

    /// <summary>
    /// The others' XP slider, marked at the game's rate.
    /// </summary>
    Slider OthersXpSlider => _othersXpSlider ??= XpRate("Others' XP", nameof(UserConfig.OthersXp), c => c.OthersXp, (c, v) => c.OthersXp = v);

    /// <summary>
    /// The healing rate slider, marked at the game's rate; a change reaches the running world at once.
    /// </summary>
    Slider HealingRateSlider => _healingRateSlider ??=
        new("Healing rate", UserConfig.MinHealingRate, UserConfig.MaxHealingRate, () => menu.WorldConfig.HealingRate, SetHealingRate,
            "0.##", Text: v => $"{v:0.##}x", Faithful: 1, Step: 0.25f);

    /// <summary>
    /// Sets the healing rate in hundredths within its range and applies it to the running world.
    /// </summary>
    void SetHealingRate(float value)
    {
        float rate = Math.Clamp(MathF.Round(value * 100) / 100, UserConfig.MinHealingRate, UserConfig.MaxHealingRate);
        menu.SetWorldSetting(nameof(UserConfig.HealingRate), c => c.HealingRate = rate);
    }

    /// <summary>
    /// The raised-bed healing slider, marked at the game's rate; a change reaches the running world at once.
    /// </summary>
    Slider BedHealRateSlider => _bedHealRateSlider ??=
        BedRate(BedHealRateLabel, nameof(UserConfig.BedHealRate), c => c.BedHealRate, (c, v) => c.BedHealRate = v);

    /// <summary>
    /// The bedroll healing slider, marked at the game's rate; a change reaches the running world at once.
    /// </summary>
    Slider BedrollHealRateSlider => _bedrollHealRateSlider ??=
        BedRate(BedrollHealRateLabel, nameof(UserConfig.BedrollHealRate), c => c.BedrollHealRate, (c, v) => c.BedrollHealRate = v);

    /// <summary>
    /// A bed healing multiplier slider (0.25x to 10x, marked at the game's 1x), applied to the running world at once.
    /// </summary>
    Slider BedRate(string label, string setting, Func<UserConfig, float> get, Action<UserConfig, float> set) =>
        new(label, Simulation.ServerScaling.MinBedHealRate, Simulation.ServerScaling.MaxBedHealRate, () => get(menu.WorldConfig),
            v =>
            {
                float rate = Math.Clamp(MathF.Round(v * 100) / 100, Simulation.ServerScaling.MinBedHealRate, Simulation.ServerScaling.MaxBedHealRate);
                menu.SetWorldSetting(setting, c => set(c, rate));
            },
            "0.##", Text: v => $"{v:0.##}x", Faithful: 1, Step: 0.25f);

    /// <summary>
    /// The skills' own Squad XP sliders, folded under Squad XP (<see cref="FeatureGrouping.FeatureGroups"/>).
    /// </summary>
    Slider[] SkillXpSliders => _skillXpSliders ??= [.. SkillXp.Skills.Select(s => SkillXpRate(s.Label, SkillXp.Key(s.Stat)))];

    /// <summary>
    /// A skill's own Squad XP multiplier (<see cref="UserConfig.SquadSkillXp"/>, by its config key <paramref name="key"/>), in hundredths like
    /// <see cref="XpRate"/>; at its left end, shown as "Squad XP", the skill follows Squad XP.
    /// </summary>
    Slider SkillXpRate(string label, string key) =>
        new(SquadXpSlider.Label + " " + label, SkillXp.Follows, UserConfig.MaxXpRate,
            () => menu.WorldConfig.SquadSkillXp.GetValueOrDefault(key, SkillXp.Follows),
            v => SetSkillXp(key, v),
            "0.##", Text: v => v < 0 ? "Squad XP" : $"{v:0.##}x", Faithful: SkillXp.Follows, Step: 0.25f);

    /// <summary>
    /// Sets a skill's own multiplier to <paramref name="value"/> in hundredths, or makes it follow Squad XP below 0, and applies it to the running
    /// world at once.
    /// </summary>
    void SetSkillXp(string key, float value)
    {
        float rate = MathF.Round(value * 100) / 100;
        menu.SetWorldSetting(nameof(UserConfig.SquadSkillXp), c =>
        {
            if (rate < 0) c.SquadSkillXp.Remove(key);
            else c.SquadSkillXp[key] = rate == 0 ? 0 : Math.Min(rate, UserConfig.MaxXpRate);   // a typed -0 is kept as 0
        });
    }

    /// <summary>
    /// The XP multiplier <paramref name="setting"/> in hundredths (typed by clicking its number; the arrow keys move it in quarters), applied to
    /// the running world at once.
    /// </summary>
    Slider XpRate(string label, string setting, Func<UserConfig, float> get, Action<UserConfig, float> set) =>
        new(label, UserConfig.MinXpRate, UserConfig.MaxXpRate, () => get(menu.WorldConfig),
            v =>
            {
                float rate = Math.Clamp(MathF.Round(v * 100) / 100, UserConfig.MinXpRate, UserConfig.MaxXpRate);
                menu.SetWorldSetting(setting, c => set(c, rate));
            },
            "0.##", Text: v => $"{v:0.##}x", Faithful: 1, Step: 0.25f);

    /// <summary>
    /// The max faction size slider (1 to 2048), marked at the game's 30.
    /// </summary>
    Slider MaxFactionSizeSlider => _maxFactionSizeSlider ??= SquadLimitSlider(MaxFactionSizeLabel, UserConfig.DefaultMaxFactionSize,
        windows => windows.FactionHeadCap(menu.Player.Session.CurrentSnapshot),
        () => menu.Config.MaxFactionSize ?? menu.Player.SquadWindows.SquadLimits?.Invoke()?.Constants.MaxFactionSize
            ?? UserConfig.DefaultMaxFactionSize,
        v => menu.Config.MaxFactionSize = v);

    /// <summary>
    /// The max squad size slider (1 to 2048), marked at the game's 20.
    /// </summary>
    Slider MaxSquadSizeSlider => _maxSquadSizeSlider ??= SquadLimitSlider(MaxSquadSizeLabel, UserConfig.DefaultMaxSquadSize,
        windows => windows.SquadSizeCap(menu.Player.Session.CurrentSnapshot),
        () => menu.Config.MaxSquadSize ?? menu.Player.SquadWindows.SquadLimits?.Invoke()?.Constants.MaxSquadSize
            ?? UserConfig.DefaultMaxSquadSize,
        v => menu.Config.MaxSquadSize = v);

    /// <summary>
    /// The max squads slider (1 to 2048), marked at the game's 10.
    /// </summary>
    Slider MaxSquadsSlider => _maxSquadsSlider ??= SquadLimitSlider(MaxSquadsLabel, UserConfig.DefaultMaxSquads,
        windows => windows.MaxSquadsCap(menu.Player.Session.CurrentSnapshot),
        () => menu.Config.MaxSquads ?? menu.Player.SquadWindows.SquadLimits?.Invoke()?.Constants.MaxSquads
            ?? UserConfig.DefaultMaxSquads,
        v => menu.Config.MaxSquads = v);

    /// <summary>
    /// A player squad or faction cap slider (1 to 2048, whole counts, marked at the game's <paramref name="faithful"/>), applied to the running
    /// world at once. On a server it shows the server's own limit, <paramref name="server"/>.
    /// </summary>
    Slider SquadLimitSlider(string label, int faithful, Func<Ui.SquadPanel, int> server, Func<int> get, Action<int> set) =>
        new(label, UserConfig.MinSquadLimit, UserConfig.MaxSquadLimit, () => menu.Player.PlaysOnServer ? server(menu.Player.SquadWindows) : get(),
            v =>
            {
                set(Math.Clamp((int)MathF.Round(v), UserConfig.MinSquadLimit, UserConfig.MaxSquadLimit));
                menu.GameplayChanged?.Invoke();
            },
            "0", Faithful: faithful, Step: 1);

    /// <summary>
    /// The fast speed slider, in half steps, marked at the game's default.
    /// </summary>
    Slider FastSpeedSlider => _fastSpeedSlider ??= TimeSpeed("Fast speed", SimulationClock.MinFastSpeed, SimulationClock.MaxFastSpeed, 1,
        () => menu.Config.FastSpeed, v => menu.Config.FastSpeed = v);

    /// <summary>
    /// The fastest speed slider, in half steps, marked at the game's default.
    /// </summary>
    Slider FastestSpeedSlider => _fastestSpeedSlider ??= TimeSpeed("Fastest speed", SimulationClock.MinFastestSpeed,
        SimulationClock.MaxFastestSpeed, 2, () => menu.Config.FastestSpeed, v => menu.Config.FastestSpeed = v);

    /// <summary>
    /// A speed button's game speed, in half steps, applied to the running clock at once.
    /// </summary>
    Slider TimeSpeed(string label, double min, double max, int step, Func<double> get, Action<double> set) =>
        new(label, (float)min, (float)max, () => (float)get(),
            v =>
            {
                set(Math.Clamp(Math.Round(v * 2) / 2, min, max));
                menu.TimeSpeedsChanged?.Invoke();
            },
            "0.#", Text: v => $"{v:0.#}x", Faithful: (float)SimulationClock.DefaultSpeeds[step]);

    /// <summary>
    /// The dropped items kept slider (logarithmic), marked at Meitou's default.
    /// </summary>
    Slider GroundItemsSlider => _groundItemsSlider ??= new("Dropped items kept", 16, Simulation.Items.GroundItems.MaxLimit,
        () => menu.WorldConfig.GroundItemLimit,
        v => menu.SetWorldSetting(nameof(UserConfig.GroundItemLimit),
            c => c.GroundItemLimit = Math.Clamp((int)MathF.Round(v), 1, Simulation.Items.GroundItems.MaxLimit)), "0", Logarithmic: true,
        Meitou: Simulation.Items.GroundItems.DefaultLimit);

    /// <summary>
    /// The highlight range slider in steps of 250, marked at Meitou's default.
    /// </summary>
    Slider HighlightReachSlider => _highlightReachSlider ??= new("Highlight range", Simulation.Player.PlayerSeat.MinHighlightReach,
        Simulation.Player.PlayerSeat.MaxHighlightReach, () => menu.Config.HighlightReach,
        v => menu.Config.HighlightReach = Simulation.Player.PlayerSeat.ClampHighlightReach(MathF.Round(v / 250) * 250), "0",
        Meitou: Simulation.Player.PlayerSeat.DefaultHighlightReach, Step: 250);

    /// <summary>
    /// The multiplayer player tag range slider in steps of 100, marked at Meitou's default.
    /// </summary>
    Slider PlayerTagRangeSlider => _playerTagRangeSlider ??= new("Player tag range", UserConfig.MinPlayerTagRange, UserConfig.MaxPlayerTagRange,
        () => menu.Config.PlayerTagRange, SetPlayerTagRange, "0", Text: v => v <= 0 ? Loc.Tr("Off") : $"{v:0}",
        Meitou: UserConfig.DefaultPlayerTagRange, Step: 100);

    /// <summary>
    /// Sets the multiplayer player tag range in steps of 100 within its bounds and applies it to the interface.
    /// </summary>
    void SetPlayerTagRange(float v) =>
        menu.Player.PlayerTagRange = menu.Config.PlayerTagRange = UserConfig.ClampPlayerTagRange(MathF.Round(v / 100) * 100);

    /// <summary>
    /// The multiplayer player tag dots threshold slider in steps of 5, marked at Meitou's default.
    /// </summary>
    Slider PlayerTagDotsSlider => _playerTagDotsSlider ??= new("Player tag dots", UserConfig.MinPlayerTagDots, UserConfig.MaxPlayerTagDots,
        () => menu.Config.PlayerTagDots, SetPlayerTagDots, "0",
        Text: v => v <= UserConfig.MinPlayerTagDots ? Loc.Tr("Always") : v >= UserConfig.MaxPlayerTagDots ? Loc.Tr("Off") : $"{v:0}",
        Meitou: UserConfig.DefaultPlayerTagDots, Step: 5);

    /// <summary>
    /// Sets the multiplayer player tag dots threshold in steps of 5 within its bounds and applies it to the interface.
    /// </summary>
    void SetPlayerTagDots(float v) =>
        menu.Player.PlayerTagDots = menu.Config.PlayerTagDots = UserConfig.ClampPlayerTagDots((int)MathF.Round(v / 5) * 5);

    /// <summary>
    /// The Interface page: UI style, units, floaters, font size, interface scale, animations, names, markers and the mouse.
    /// </summary>
    internal void InterfaceRows(List<SettingsMenu.Entry> result)
    {
        result.Add(new("UI style", "Choose between original Kenshi UI skins and Meitou's native UI.",
            Choice: new(() => ["Faithful", "Meitou"], () => (int)menu.Player.UiMode, i => menu.Player.SetUiMode((UiMode)i))));
        if (menu.Player.UiMode == UiMode.Meitou) AddMeitouHudRows(result);
        else
        {
            result.Add(new("Map pins",
                "Enables map pin filters and Shift-click pin placement in singleplayer. Always on in multiplayer.",
                Toggle: new("Map pins", () => menu.Config.SingleplayerMapPins,
                    v => menu.Player.WorldMap.SingleplayerMapPins = menu.Config.SingleplayerMapPins = v, OnOff: true)));
        }

        result.Add(new("Main menu style", "Choose between the original Kenshi title screen and Meitou's main menu over a live world scene, "
            + "independent of UI style.",
            Choice: new(() => ["Faithful", "Meitou"], () => menu.Config.MeitouMainMenu ? 1 : 0, i => menu.Player.MeitouMainMenu = menu.Config.MeitouMainMenu = i == 1)));
        if (menu.Player.MeitouMainMenu)
        {
            result.Add(new("Main menu scene", "Show Okran's Pride or the region where you last played in singleplayer or multiplayer. Does not "
                + "affect what Continue loads.",
                Choice: new(() => ["Default", "Where you left off"], () => menu.Config.MainMenuSceneFromSave ? 1 : 0,
                    i => menu.Config.MainMenuSceneFromSave = i == 1)));
        }
        result.Add(new("Speed units", "Units for run speed, weapon ranges, bolt speeds and wind speeds. Uses yards, ft/s and mph, or metres, m/s "
            + "and km/h.",
            Choice: new(() => ["mph", "km/h"], () => (int)menu.Config.SpeedUnit, i => menu.Player.SpeedUnit = menu.Config.SpeedUnit = (SpeedUnit)i)));
        result.Add(new("Damage floaters", "Floating numbers over characters when a hit lands, with damage blocked by armour in brackets. Simple "
            + "shows the total, Full shows each damage type and body part.",
            Choice: new(() => ["Off", "Simple info", "Full info"], () => (int)menu.Config.Floaters,
                i => menu.Player.Floaters = menu.Config.Floaters = (FloaterMode)i)));
        result.Add(new("Unavailable menu rows",
            "Greyed dims context menu actions your selection can't do right now, like First Aid without a medkit (Shift-click still adds the job). "
                + "Faithful shows every row normally.",
            Choice: new(() => ["Faithful", "Greyed"], () => menu.Config.GreyUnavailableVerbs ? 1 : 0,
                i => menu.Player.GreyUnavailableVerbs = menu.Config.GreyUnavailableVerbs = i == 1)));
        result.Add(new("Font size", "Points added to every UI font's default size (default is 3).",
            Slider: new("Font size", UserConfig.MinFontSize, UserConfig.MaxFontSize, () => menu.Config.FontSize ?? KenshiFontSize.DefaultSetting,
                v => SetFontSize(v), "0", Faithful: KenshiFontSize.DefaultSetting)));
        result.Add(new("Interface scale", "Overall size of the UI, including text, buttons and windows. 100% scales normally to window height.",
            Slider: new("Interface scale", UserConfig.MinInterfaceScale, UserConfig.MaxInterfaceScale, () => menu.Config.InterfaceScale,
                SetInterfaceScale, "0.00", Text: v => $"{v * 100:0}%", Faithful: 1, Scale: 100, Step: 0.05f)));
        result.Add(new("No animations",
            "Disables UI sliding, fading, hover transitions, smooth list scrolling and pulsing alerts so everything updates instantly.",
            Toggle: new("No animations", () => menu.Config.NoAnimations, v => menu.Player.NoAnimations = menu.Config.NoAnimations = v, OnOff: true)));
        WindowRows(result);
        result.Add(new("Settings window opacity", "How opaque the settings window is. Lower it to see the world behind it while tweaking settings.",
            Slider: menu.Window.OpacitySlider));
        AddNameTagRows(result);
        result.Add(new("Show mod information",
            "Shows which mods an item or building comes from at the bottom of tooltips and descriptions.",
            Toggle: new("Show mod information", () => menu.Config.ShowModInformation,
                v => menu.Player.ShowModInformation = menu.Config.ShowModInformation = v, OnOff: true)));
        result.Add(new("Item comparison",
            "Shows your currently equipped item on the right when hovering an unequipped item. Holding Shift also shows it when off.",
            Toggle: new("Item comparison", () => menu.Config.ItemComparison,
                v => menu.Player.ItemComparison = menu.Config.ItemComparison = v, OnOff: true)));
        if (menu.Config.ItemComparison)
        {
            result.Add(new("Comparison deltas",
                "Shows the +/- stat difference on each matching row when comparing items.",
                Toggle: new("Comparison deltas", () => menu.Config.ItemComparisonDeltas,
                    v => menu.Player.ItemComparisonDeltas = menu.Config.ItemComparisonDeltas = v, OnOff: true),
                Depth: 1));
        }
        result.Add(new("Highlight idle portraits",
            "Highlights a squad member's portrait when they are idle with no active task.",
            Toggle: new("Highlight idle portraits", () => menu.Config.HighlightIdlePortraits,
                v => menu.Player.PortraitBar.HighlightIdlePortraits = menu.Config.HighlightIdlePortraits = v, OnOff: true)));
        result.Add(new("Show movement marker", "Shows the green marker on the ground where you ordered characters to move.",
            Toggle: new("Show movement marker", () => menu.Config.MovementMarker != false,
                v => menu.Player.MovementMarker = (menu.Config.MovementMarker = v) == true, OnOff: true)));
        result.Add(new("Attack move red cursor", "Show the attack cursor while aiming an attack move.",
            Toggle: new("Attack move red cursor", () => menu.Config.AttackCursor,
                v => menu.Config.AttackCursor = v, OnOff: true)));
        result.Add(new("Show rotation marker", "Shows the green pivot marker while rotating the camera.",
            Toggle: new("Show rotation marker", () => menu.Config.RotationMarker != false,
                v => menu.Player.RotationMarker = (menu.Config.RotationMarker = v) == true, OnOff: true)));
        result.Add(new("Show town limits",
            "Draws town boundaries as a white circle with a fading wall in build mode and when hovering the town panel.",
            Toggle: new("Show town limits", () => menu.Config.ShowTownLimits,
                v => menu.Player.ShowTownLimits = menu.Config.ShowTownLimits = v, OnOff: true)));
        InteriorRows(result);
        result.Add(new("Censorship", "Replaces strong language in dialogue with milder words.",
            Toggle: new("Censorship", () => menu.Config.Censorship, v => menu.Config.Censorship = v, OnOff: true)));
        result.Add(new("Discord Rich Presence", "Shows your current region, combat status, day and squad or player count on Discord.",
            Toggle: new("Discord Rich Presence", () => menu.Config.DiscordPresence, v => menu.Config.DiscordPresence = v, OnOff: true)));
        result.Add(new("Help & Reports",
            "Show Help & Reports during play.",
            Toggle: new("Help & Reports", () => menu.Config.FeedbackButton, v =>
            {
                menu.Player.FeedbackButtonInPlay = menu.Config.FeedbackButton = v;
                if (menu.Config.HudLayout?.Docks.TryGetValue(Ui.Hud.HudLayoutConfig.FeedbackButtonId, out var cfgDock) == true)
                    cfgDock.Visible = v;
                if (menu.Player.HudComposer?.Layout.Docks.TryGetValue(Ui.Hud.HudLayoutConfig.FeedbackButtonId, out var liveDock) == true)
                    liveDock.Visible = v;
            }, OnOff: true)));
        result.Add(new("Check my feedback for activity",
            "Checks your submitted GitHub feedback issues on the main menu for new comments or status changes.",
            Toggle: new("Check my feedback for activity", () => menu.Config.FeedbackCheckActivity,
                v => menu.Player.FeedbackCheckActivity = menu.Config.FeedbackCheckActivity = v, OnOff: true)));
        result.Add(new("Chat pings",
            "Plays a sound and flashes chat when someone @mentions your name in multiplayer. When off, only admin pings still alert you.",
            Toggle: new("Chat pings", () => menu.Config.ChatPings, v => menu.Player.Chat.Pings.Enabled = menu.Config.ChatPings = v, OnOff: true)));
        result.Add(new("Translate my chat messages",
            "Allows servers with chat translation to send your messages to their translation service so other players can read them. Turn off to "
                + "never send your messages.",
            Toggle: new("Translate my chat messages", () => menu.Config.ChatTranslateMine, v =>
            {
                menu.Config.ChatTranslateMine = v;
                Multiplayer.ChatTranslationChoices.Use(menu.Config);
            }, OnOff: true)));
        result.Add(new("Show chat translations",
            "Shows other players' chat messages translated into your language on servers that support it. Hover the sender's name to read the "
                + "original.",
            Toggle: new("Show chat translations", () => menu.Config.ChatShowTranslations, v =>
            {
                menu.Config.ChatShowTranslations = v;
                Multiplayer.ChatTranslationChoices.Use(menu.Config);
            }, OnOff: true)));
        AddMachineTranslationRows(result);
        result.Add(new("Low video memory warning",
            "Shows a warning in the top left when VRAM runs low. When off, the game still reduces draw distances automatically without notifying "
                + "you.",
            Toggle: new("Low video memory warning", () => menu.Config.MemoryWarning,
                v => menu.Player.MemoryWarning.Enabled = menu.Config.MemoryWarning = v, OnOff: true)));
        result.Add(new("Hardware mouse",
            "Uses your system cursor instead of the game's drawn pointer. Hover icons are hidden unless Enhanced hardware mouse is on.",
            Toggle: new("Hardware mouse", () => menu.Config.HardwareMouse, v => menu.Config.HardwareMouse = v)));
        if (menu.Config.HardwareMouse)
        {
            result.Add(new("Enhanced hardware mouse",
                "Shows a small right-click action icon next to the system cursor (except for walking) and a hand cursor over buttons and targets.",
                Toggle: new("Enhanced hardware mouse", () => menu.Config.EnhancedHardwareMouse, v => menu.Config.EnhancedHardwareMouse = v,
                    OnOff: true),
                Depth: 1));
        }
    }

    /// <summary>
    /// Name visibility and the multiplayer options under Show names.
    /// </summary>
    void AddNameTagRows(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Show names",
            "Shows names above your characters. When off, only stealth and light icons stay visible.",
            Toggle: new("Show names", () => menu.Config.ShowNames, v => menu.Player.ShowNames = menu.Config.ShowNames = v, OnOff: true)));
        if (!menu.Config.ShowNames) return;

        result.Add(new(PlayerTagRangeSlider.Label,
            "How far from your characters other players' overhead names appear in multiplayer. Set to Off to hide them.",
            Slider: PlayerTagRangeSlider, Depth: 1));
        result.Add(new("Hide obscured player tags",
            "In multiplayer, hide other clans' name tags and dots when terrain or buildings block your view.",
            Toggle: new("Hide obscured player tags", () => menu.Config.HideObscuredPlayerTags,
                v => menu.Player.HideObscuredPlayerTags = menu.Config.HideObscuredPlayerTags = v, OnOff: true),
            Depth: 1));
        result.Add(new(PlayerTagDotsSlider.Label,
            "Replaces crowded overhead player name tags with small faction dots in multiplayer when more than this many player characters are "
                + "on screen. Always uses dots at any count, and Off disables dots.",
            Slider: PlayerTagDotsSlider, Depth: 1));
    }

    /// <summary>
    /// Adds the folded Meitou HUD customization rows under <c>UI style</c> while <see cref="UiMode.Meitou"/> is active.
    /// </summary>
    void AddMeitouHudRows(List<SettingsMenu.Entry> result)
    {
        var composer = menu.Player.HudComposer;
        var themes = composer?.Themes.Themes;

        if (themes is { Count: > 1 })
        {
            result.Add(new("Theme", "Colour and material theme for the Meitou HUD.",
                Choice: new(
                    () => [.. themes.Select(t => t.Name)],
                    () =>
                    {
                        for (int i = 0; i < themes.Count; i++)
                            if (themes[i].Id.Equals(menu.Config.UiTheme, StringComparison.OrdinalIgnoreCase)) return i;
                        return 0;
                    },
                    i =>
                    {
                        if (i >= 0 && i < themes.Count) menu.Config.UiTheme = themes[i].Id;
                    }),
                Depth: 1));
        }

        string[] layoutPresets = ["Default", "Compact", "Ultrawide Centered"];
        result.Add(new("HUD layout", "Choose a built-in dock layout preset for the Meitou HUD.",
            Choice: new(
                () => layoutPresets,
                () =>
                {
                    string cur = menu.Config.HudLayout?.Preset ?? "Default";
                    int idx = Array.FindIndex(layoutPresets, p => p.Equals(cur, StringComparison.OrdinalIgnoreCase));
                    return idx >= 0 ? idx : 0;
                },
                i =>
                {
                    menu.Config.HudLayout ??= new();
                    menu.Config.HudLayout.ApplyBuiltInPreset(layoutPresets[Math.Clamp(i, 0, layoutPresets.Length - 1)]);
                }),
            Depth: 1));

        result.Add(new("Edit HUD layout", "Drag, snap, scale and toggle individual HUD panels directly over the game.",
            Run: () =>
            {
                if (composer is null) return;
                menu.Visible = false;
                composer.OpenEditMode(() => menu.Visible = true);
            },
            Depth: 1));

        result.Add(new("Copy HUD layout code", "Copies a short MH1 share code of your current HUD layout to the clipboard.",
            Run: () =>
            {
                var layout = menu.Config.HudLayout ?? composer?.Layout;
                if (layout is null)
                {
                    layout = new();
                    layout.ApplyBuiltInPreset("Default");
                }

                menu.Player.ClipboardWrite?.Invoke(layout.ToShareCode());
            },
            Depth: 1));

        result.Add(new("Paste HUD layout code", "Applies an MH1 HUD layout share code from your clipboard.",
            Run: () =>
            {
                string? code = menu.Player.ClipboardRead?.Invoke();
                if (Ui.Hud.HudLayoutConfig.FromShareCode(code) is { } parsed)
                {
                    menu.Config.HudLayout = parsed;
                    menu.Config.Save();
                }
            },
            Depth: 1));

        result.Add(new("Plate opacity", "Overall opacity of the Meitou HUD panels.",
            Slider: new("Plate opacity", 0.50f, 1.00f, () => menu.Config.HudPlateOpacity,
                v => menu.Config.HudPlateOpacity = Math.Clamp(MathF.Round(v * 20f) / 20f, 0.50f, 1.00f),
                "0.00", Text: v => $"{v * 100:0}%", Meitou: 1.00f, Scale: 100, Step: 0.05f),
            Depth: 1));

        result.Add(new("Rust grain", "Intensity of the weathered rust texture blended onto HUD panels.",
            Slider: new("Rust grain", 0f, 0.90f, () => menu.Config.HudRustOpacity,
                v => menu.Config.HudRustOpacity = Math.Clamp(MathF.Round(v * 20f) / 20f, 0f, 0.90f),
                "0.00", Text: v => $"{v * 100:0}%", Meitou: 0.65f, Scale: 100, Step: 0.05f),
            Depth: 1));

        result.Add(new("Inventory slot darkness", "Adjust the darkness of inventory and container slots.",
            Slider: new("Inventory slot darkness", 0, 100, () => menu.Config.InventoryDarkness * 100,
                v => menu.Config.SlotDarkness = (int)MathF.Round(v), "0", Text: v => $"{v:0}%", Meitou: 0, Step: 1),
            Depth: 1));

        result.Add(new("Item quality borders", "Adds a subtle coloured inner border to items based on weapon and armour quality.",
            Toggle: new("Item quality borders", () => menu.Config.HudItemQualityBorders,
                v => menu.Config.HudItemQualityBorders = v, OnOff: true),
            Depth: 1));

        result.Add(new("Effective stat values",
            "Shows final modified stat totals in the character inspector like vanilla Kenshi, instead of base trained levels.",
            Toggle: new("Effective stat values", () => menu.Config.HudEffectiveStats,
                v => menu.Config.HudEffectiveStats = v, OnOff: true),
            Depth: 1));
    }

    /// <summary>
    /// The UI font size, rounded and clamped, into the config and the player interface.
    /// </summary>
    void SetFontSize(float v)
    {
        float size = Math.Clamp(MathF.Round(v), UserConfig.MinFontSize, UserConfig.MaxFontSize);
        menu.Config.FontSize = size;
        menu.Player.FontSize = size;
    }

    /// <summary>
    /// The Interface scale, rounded to 5% and clamped, into the config and the player interface.
    /// </summary>
    void SetInterfaceScale(float v)
    {
        float scale = Math.Clamp(MathF.Round(v * 20) / 20, UserConfig.MinInterfaceScale, UserConfig.MaxInterfaceScale);
        menu.Config.InterfaceScale = scale;
        menu.Player.InterfaceScale = scale;
    }

    /// <summary>
    /// The Controls page: the camera's speeds and mouse, then one row per bindable action, the code mods' last.
    /// </summary>
    internal void ControlsRows(List<SettingsMenu.Entry> result)
    {
        result.Add(new(CameraRotateSpeed.Label, "How fast the mouse and rotation keys turn the camera (default is 6).",
            Slider: CameraRotateSpeed));
        result.Add(new(CameraMoveSpeed.Label,
            "How fast the arrow keys and screen edges pan the camera (default is 500, faster at higher altitudes).", Slider: CameraMoveSpeed));
        result.Add(new(CameraZoomSpeed.Label, "How fast the mouse wheel and zoom keys move the camera in and out (default is 125).",
            Slider: CameraZoomSpeed));
        result.Add(new("Shift pan boost", "Holding Shift while moving the camera pans faster.",
            Toggle: new("Shift pan boost", () => menu.Config.ShiftPanBoost, SetShiftPanBoost, Remaster: true, OnOff: true)));
        if (menu.Config.ShiftPanBoost)
        {
            result.Add(new(ShiftPanMultiplier.Label, "Camera pan speed multiplier while holding Shift.", Slider: ShiftPanMultiplier,
                Depth: 1));
        }
        result.Add(new("Invert mouse X", "Reverses horizontal camera rotation for both mouse and keys (off by default).",
            Toggle: new("Invert mouse X", () => menu.Config.InvertX == true, v => { menu.Config.InvertX = v; menu.CameraChanged?.Invoke(); },
                OnOff: true)));
        result.Add(new("Invert mouse Y", "Reverses vertical camera tilt for both mouse and keys (on by default).",
            Toggle: new("Invert mouse Y", () => menu.Config.InvertY != false, v => { menu.Config.InvertY = v; menu.CameraChanged?.Invoke(); },
                OnOff: true)));
        result.Add(new("Swap mouse buttons", "Swaps left and right mouse buttons everywhere, matching vanilla Kenshi.",
            Toggle: new("Swap mouse buttons", () => menu.Config.SwapMouseButtons == true,
                v => KeyMap.SwapButtons = (menu.Config.SwapMouseButtons = v) == true, OnOff: true)));
        result.Add(new("Edge scrolling", "Pans the camera when the mouse pointer reaches the edge of the screen.",
            Toggle: new("Edge scrolling", () => menu.Config.EdgeScroll != false, v => menu.Config.EdgeScroll = v)));
        result.Add(new("Camera smoothing",
            "Smooths camera rotation and tilt acceleration. Turn off for instant, snappy response.",
            Toggle: new("Camera smoothing", () => menu.Config.CameraSmoothing, SetCameraSmoothing)));
        HostRuledRows.Apply(result, menu.Player);
        var shown = Enum.GetValues<InputAction>().Where(SettingsMenu.CanEditBinding).ToArray();
        var mods = menu.Bindings.ModActions;
        foreach (var action in shown)
        {
            result.Add(new(SettingsMenu.ActionLabel(action), SettingHints.BindingHint(action), Binding: action));

            // A code mod's key action that names this row follows it, in load order (docs/modding.md "Key actions").
            foreach (var mod in mods.Where(m => m.After == action)) result.Add(ModKeyRow(mod));
        }

        // The other code mods' key actions follow the game's, in load order.
        foreach (var mod in mods.Where(m => m.After is not { } after || !shown.Contains(after)))
            result.Add(ModKeyRow(mod));
    }

    /// <summary>
    /// A code mod's key action's row: its label (in the mod's translation) and the mod's name.
    /// </summary>
    static SettingsMenu.Entry ModKeyRow(ModKeyAction mod) =>
        new(mod.Caption, Loc.Tr("A key of the mod {1}: {2}.", mod.OwnerName, mod.ShownLabel), Binding: mod.Action);

    /// <summary>
    /// The Shift pan boost switch, into the config and the camera.
    /// </summary>
    void SetShiftPanBoost(bool on)
    {
        menu.Config.ShiftPanBoost = on;
        menu.CameraChanged?.Invoke();
    }

    /// <summary>
    /// The Camera smoothing toggle, into the config and the camera.
    /// </summary>
    void SetCameraSmoothing(bool on)
    {
        menu.Config.CameraSmoothing = on;
        menu.CameraChanged?.Invoke();
    }

    /// <summary>
    /// The Audio page: the volumes, music frequency, voices and range, where the listener is, and the corpse flies' sound and range.
    /// </summary>
    internal void AudioRows(List<SettingsMenu.Entry> result)
    {
        string[] hints = [
            "Volume of biome music and the main theme.",
            "Volume of weather and world ambience.",
            "Volume of footsteps.",
            "Volume of combat, building and other sound effects.",
            "Volume of interface sounds.",
            "Volume of character voices.",
            "Volume of working machines like drills, wells, generators, batteries, processors, looms, benches, ovens, lamps and miners (vanilla is "
                + "100%).",
            "Average minutes of silence between biome music tracks.",
            "Maximum sounds played at once. Loudest sounds take priority while quieter ones wait. Lower this if big fights stutter, or set to All "
                + "to mix everything.",
            "How far away sounds can be heard. 1x is vanilla, 4x hears fights, footsteps and machines four times farther away and mixes more "
                + "sounds.",
        ];
        if (OutputDeviceRow() is { } device) result.Add(device);
        for (int i = 0; i < AudioSliders.Length; i++)
            result.Add(new(AudioSliders[i].Label, hints[i], Slider: AudioSliders[i]));
        result.Add(new("Hear from",
            "Camera plays audio from the camera position. Character plays audio from your first selected character (or the camera if nobody is "
                + "selected).",
            Toggle: new("Hear from", () => menu.Config.HearFromSelected, v => menu.Config.HearFromSelected = v,
                Text: () => menu.Config.HearFromSelected ? "Character" : "Camera")));
        result.Add(new("Mute corpse flies", "Silences the buzzing of corpse flies while keeping the visual flies (off in vanilla).",
            Toggle: new("Mute corpse flies", () => menu.Config.MuteCorpseFlies, v => menu.Config.MuteCorpseFlies = v, OnOff: true)));
        result.Add(new("Quiet corpse flies", "Makes corpse flies only audible up close instead of across your whole base (off in vanilla).",
            Toggle: new("Quiet corpse flies", () => menu.Config.QuietCorpseFlies, v => menu.Config.QuietCorpseFlies = v, OnOff: true)));
        if (menu.Config.QuietCorpseFlies)
        {
            result.Add(new(CorpseFlyRange.Label, "How far away corpse flies can be heard compared to vanilla distance.",
                Slider: CorpseFlyRange, Depth: 1));
        }

        AddVoiceRows(result);
    }

    /// <summary>
    /// Proximity voice chat rows on the Audio page: enable toggle, input mode, microphone device, optional voice output device, volume, mic gain
    /// and activation threshold.
    /// </summary>
    void AddVoiceRows(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Proximity voice chat", "Talk to nearby players in multiplayer with 3D positional audio.",
            Toggle: new("Proximity voice chat", () => menu.Config.VoiceChatEnabled, v => menu.Config.VoiceChatEnabled = v, OnOff: true)));
        if (!menu.Config.VoiceChatEnabled) return;

        result.Add(new("Voice mode", "Push to talk transmits while holding your Push To Talk key. Voice activation transmits automatically when you "
            + "speak.",
            Toggle: new("Voice mode", () => menu.Config.VoiceActivation, v => menu.Config.VoiceActivation = v,
                Text: () => menu.Config.VoiceActivation ? "Voice activation" : "Push to talk"), Depth: 1));
        if (InputDeviceRow() is { } input) result.Add(input);
        if (VoiceOutputDeviceRow() is { } voiceOutput) result.Add(voiceOutput);
        result.Add(new(VoiceVolumeSlider.Label, "Playback volume of other players' proximity voice chat.", Slider: VoiceVolumeSlider, Depth: 1));
        result.Add(new(VoiceInteriorMuffleSlider.Label,
            "How much voice chat is muffled through building walls. Set to 0% to turn off.",
            Slider: VoiceInteriorMuffleSlider, Depth: 1));
        result.Add(new(VoiceMicGainSlider.Label, "Input volume boost applied to your microphone before transmitting.", Slider: VoiceMicGainSlider, Depth: 1));
        if (menu.Config.VoiceActivation)
        {
            result.Add(new(VoiceThresholdSlider.Label, "Minimum microphone loudness needed to transmit in Voice activation mode.",
                Slider: VoiceThresholdSlider, Depth: 2));
        }
    }

    /// <summary>
    /// The Input device row: Automatic (system default), then each available OpenAL Soft capture device; null when none are reported.
    /// </summary>
    SettingsMenu.Entry? InputDeviceRow()
    {
        var names = menu.AudioInputDevices?.Invoke() ?? [];
        if (names.Count == 0) return null;

        var options = new List<string> { "Automatic" };
        foreach (var name in names) options.Add(OutputDeviceLabel(name));

        var choice = new SettingsMenu.Choice(() => options, () => SettingsMenu.GpuChoiceIndex(names, menu.Config.VoiceInputDevice),
            i => ChooseInputDevice(names, i));
        return new("Input device", "Microphone used for multiplayer proximity voice chat. Automatic uses your system default.",
            Choice: choice, Depth: 1);
    }

    /// <summary>
    /// Saves the microphone chosen in the Input device row (0: Automatic) and reopens capture on it.
    /// </summary>
    void ChooseInputDevice(IReadOnlyList<string> names, int index)
    {
        menu.Config.VoiceInputDevice = index <= 0 ? null : names[index - 1];
        menu.AudioInputDeviceChanged?.Invoke();
    }

    /// <summary>
    /// The Voice output device row: Same as game (routed through the main output), then each available OpenAL Soft output device; null without sound.
    /// </summary>
    SettingsMenu.Entry? VoiceOutputDeviceRow()
    {
        var names = menu.AudioDevices?.Invoke() ?? [];
        if (names.Count == 0) return null;

        var options = new List<string> { "Same as game" };
        foreach (var name in names) options.Add(OutputDeviceLabel(name));

        var choice = new SettingsMenu.Choice(() => options, () => SettingsMenu.GpuChoiceIndex(names, menu.Config.VoiceOutputDevice),
            i => ChooseVoiceOutputDevice(names, i));
        return new("Voice output device",
            "Optional separate speakers or headphones for multiplayer voice chat. Same as game uses your main Output device.",
            Choice: choice, Depth: 1);
    }

    /// <summary>
    /// Saves the voice output chosen in the Voice output device row (0: Same as game) and routes voice playback there.
    /// </summary>
    void ChooseVoiceOutputDevice(IReadOnlyList<string> names, int index)
    {
        menu.Config.VoiceOutputDevice = index <= 0 ? null : names[index - 1];
        menu.VoiceOutputDeviceChanged?.Invoke();
    }

    /// <summary>
    /// The Output device row: Automatic (the system default), then the outputs there are now, by name; null without sound. A saved output that is
    /// gone shows as Automatic, which is where the sound plays until it is back.
    /// </summary>
    SettingsMenu.Entry? OutputDeviceRow()
    {
        var names = menu.AudioDevices?.Invoke() ?? [];
        if (names.Count == 0) return null;

        var options = new List<string> { "Automatic" };
        foreach (var name in names) options.Add(OutputDeviceLabel(name));

        var choice = new SettingsMenu.Choice(() => options, () => SettingsMenu.GpuChoiceIndex(names, menu.Config.AudioDevice),
            i => ChooseOutputDevice(names, i));
        return new("Output device", "Speakers or headphones used for game audio. Automatic follows your system default device.",
            Choice: choice);
    }

    /// <summary>
    /// An output's name as the Output device row shows it: without OpenAL Soft's prefix.
    /// </summary>
    static string OutputDeviceLabel(string name) =>
        name.StartsWith(OpenAlDevicePrefix, StringComparison.Ordinal) ? name[OpenAlDevicePrefix.Length..] : name;

    /// <summary>
    /// Saves the output chosen in the Output device row (0: Automatic) and moves the sound there.
    /// </summary>
    void ChooseOutputDevice(IReadOnlyList<string> names, int index)
    {
        menu.Config.AudioDevice = index <= 0 ? null : names[index - 1];
        menu.AudioDeviceChanged?.Invoke();
    }

    /// <summary>
    /// The Gameplay page: the original's multipliers and options, autosave, zone hopping and tutorials.
    /// </summary>
    internal void GameplayRows(List<SettingsMenu.Entry> result)
    {
        string[] hints = [
            "Scales the size of newly spawned squads, including townspeople, roamers and raids (default is 1). Affects performance.",
            "Scales how many squads roam and live in the world (default is 1). Affects performance.",
            "Scales how many fighters show up in raids on your towns (default is 1).",
            "Scales how often factions launch raids on your towns (default is 1).",
        ];
        for (int i = 0; i < GameplaySliders.Length; i++)
            result.Add(new(GameplaySliders[i].Label, hints[i], Slider: GameplaySliders[i]));
        result.Add(new("Town attacks frequency",
            "How long factions wait between opportunistic attacks by passing squads (default is Normal). Never disables them.",
            Choice: new(() => GameplaySettings.TownAttackLabels, () => (menu.WorldConfig.Gameplay ??= new()).TownAttacks,
                i => SetGameplay((menu.WorldConfig.Gameplay ?? new()) with { TownAttacks = i }))));
        result.Add(new("Dismemberment",
            "Controls when destroyed limbs get severed. Rare only severs on a single heavy hit, while Frequent also severs when wounds worsen "
                + "(default is Rare).",
            Choice: new(() => GameplaySettings.DismembermentLabels, () => (int)(menu.WorldConfig.Gameplay ??= new()).Dismemberment,
                i => SetGameplay((menu.WorldConfig.Gameplay ?? new()) with { Dismemberment = (Simulation.Bodies.Dismemberment)i }))));
        result.Add(new("Auto save",
            "Automatically saves every few minutes of unpaused play, rotating through autosave0 to autosave2.",
            Toggle: new("Auto save", () => (menu.WorldConfig.Gameplay ??= new()).AutoSave,
                v => SetGameplay((menu.WorldConfig.Gameplay ?? new()) with { AutoSave = v }), OnOff: true)));
        result.Add(new(AutoSaveSlider.Label, "Minutes of unpaused play between autosaves (default is 10).", Slider: AutoSaveSlider));
        result.Add(new("Fast zone hopping",
            "Keeps a wider area loaded around each of your characters so switching between distant squad members loads much faster. Uses more "
                + "memory.",
            Toggle: new("Fast zone hopping", () => (menu.WorldConfig.Gameplay ??= new()).FastZoneHopping,
                v => SetGameplay((menu.WorldConfig.Gameplay ?? new()) with { FastZoneHopping = v }), OnOff: true)));
        result.Add(new("Blood", "Shows blood pools, smears, splashes and bloody weapons or clothes (on by default).",
            Toggle: new("Blood", () => menu.Config.Blood != false, v => menu.Config.Blood = v, OnOff: true)));
        result.Add(new("Tutorials", "Shows tutorial hints as you play (on by default).",
            Toggle: new("Tutorials", () => menu.Config.Tutorials != false, v => { menu.Config.Tutorials = v; menu.TutorialsChanged?.Invoke(v); },
                OnOff: true)));
        result.Add(new("Reset Tutorials", "Resets all tutorials so previously seen hints can appear again.", Run: () => menu.ResetTutorials?.Invoke(),
            RunLabel: "Reset"));
        HostRuledRows.Apply(result, menu.Player);
    }

    /// <summary>
    /// The Fixes page: the game's bugs, each fixed or as it ships, under one switch for all.
    /// </summary>
    internal void FixesRows(List<SettingsMenu.Entry> result)
    {
        WorldFixes(result);
        BedAndJobFixes(result);
        CharacterFixes(result);
        new GroupTravelRows(menu).Add(result);
        DisplayFixes(result);
        result.Add(GroundRow());
        HostRuledRows.Apply(result, menu.Player);
        result.Insert(0, menu.PageSidesEntry(result, "All fixes", "Switch every bug fix on this page between vanilla behavior and fixed.", "fix"));
    }

    /// <summary>
    /// Fixes for the world, raids and buildings.
    /// </summary>
    void WorldFixes(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Raids as written",
            "Counts inherited squads and follow-up campaigns once instead of double-counting them like vanilla, which made inherited squads and "
                + "follow-up raids roughly twice as likely.",
            Toggle: new("Raids as written", () => menu.WorldConfig.CampaignAncestorsOnce,
                v => menu.SetWorldSetting(nameof(UserConfig.CampaignAncestorsOnce), c => c.CampaignAncestorsOnce = v), Remaster: true, OnOff: true)));
        result.Add(new("Raids keep their progress",
            "Saves and restores the progress of ongoing raids when you reload. Vanilla restarts the current raid stage and its timers on every "
                + "load.",
            Toggle: new("Raids keep their progress", () => menu.WorldConfig.FixRaidClocks,
                v => menu.SetWorldSetting(nameof(UserConfig.FixRaidClocks), c => c.FixRaidClocks = v), Remaster: true, OnOff: true)));
        result.Add(new("Prisoners don't lead raids",
            "Skips imprisoned faction leaders when forming a raid so a free leader takes over. In vanilla the prisoner leads it from their cage, "
                + "spawning the raid right around your prison.",
            Toggle: new("Prisoners don't lead raids", () => menu.WorldConfig.FixCaptiveLeader,
                v => menu.SetWorldSwitch(WorldSwitch.CaptiveLeader, v), Remaster: true, OnOff: true)));
        result.Add(new("Guards stop passing bodies",
            "Guards only pick up prisoners when a cage is free and won't snatch them from fellow guards, stopping endless prisoner-passing loops at "
                + "full jails and letting guards jail suspects even near overlapping player outposts.",
            Toggle: new("Guards stop passing bodies", () => menu.WorldConfig.FixArrestLifts,
                v => menu.SetWorldSetting(nameof(UserConfig.FixArrestLifts), c => c.FixArrestLifts = v), Remaster: true, OnOff: true)));
        result.Add(new("Guards give up lost suspects",
            "Guards give up arresting a suspect if they lose sight of them and return to duty. In vanilla they magically track hiding suspects "
                + "anywhere.",
            Toggle: new("Guards give up lost suspects", () => menu.WorldConfig.FixArrestChases,
                v => menu.SetWorldSetting(nameof(UserConfig.FixArrestChases), c => c.FixArrestChases = v), Remaster: true, OnOff: true)));
        result.Add(new("Release outside locked jails",
            "Places you outside the door when guards release you or someone pays your bail from a locked jail, preventing instant trespassing "
                + "charges.",
            Toggle: new("Release outside locked jails", () => menu.WorldConfig.FixJailExit,
                v => menu.SetWorldSetting(nameof(UserConfig.FixJailExit), c => c.FixJailExit = v), Remaster: true, OnOff: true)));
        result.Add(new("Town guards protect resident shops",
            "Town guards defend non-hostile shops of other factions (like Skeleton Doctors in Mongrel and UC), witness crimes against them, answer "
                + "alarms, and nearby shops treat their stolen goods as local. In vanilla guards ignore them.",
            Toggle: new("Town guards protect resident shops", () => menu.WorldConfig.FixTownProtectsShops,
                v => menu.SetWorldSwitch(WorldSwitch.TownProtectsShops, v), Remaster: true, OnOff: true)));
        result.Add(new("Door break sound",
            "Plays the proper breaking sound when doors and gates are bashed open. Vanilla never selects a sound and stays silent.",
            Toggle: new("Door break sound", () => menu.Config.FixDoorBreak, v => menu.Config.FixDoorBreak = v, Remaster: true, OnOff: true)));
        result.Add(new("Ambience after loading",
            "Starts a newly loaded biome with the right day or night ambience for the current time. Vanilla plays the wrong one until the next "
                + "time-of-day change.",
            Toggle: new("Ambience after loading", () => menu.Config.FixAmbienceSuffix, v => menu.Config.FixAmbienceSuffix = v,
                Remaster: true, OnOff: true)));
        result.Add(new("Wind stops",
            "Stops the wind sound when wind dies down. Vanilla triggers a nonexistent stop event so wind never goes quiet once it starts.",
            Toggle: new("Wind stops", () => menu.Config.FixWindStop, v => menu.Config.FixWindStop = v, Remaster: true, OnOff: true)));
        result.Add(new("Load button",
            "Only enables the Load button once a readable save is selected. Vanilla leaves it clickable even when nothing valid is selected.",
            Toggle: new("Load button", () => menu.Config.FixLoadButton,
                v => menu.Player.Frontend.FixLoadButton = menu.Config.FixLoadButton = v, Remaster: true, OnOff: true)));
        result.Add(new("Turret gunners turn",
            "Turret gunners rotate with their gun to face where they're aiming. In vanilla they stay locked facing the turret base and look off to "
                + "the side.",
            Toggle: new("Turret gunners turn", () => menu.WorldConfig.FixGunnerFacing,
                v => menu.SetWorldSetting(nameof(UserConfig.FixGunnerFacing), c => c.FixGunnerFacing = v), Remaster: true, OnOff: true)));
        result.Add(new("Weak punch reach",
            "Gives fighters with 20 or less martial arts normal punching reach on their weak punch. Vanilla's negative reach value forces them to "
                + "practically touch their target.",
            Toggle: new("Weak punch reach", () => menu.WorldConfig.FixPunchReach,
                v => menu.SetWorldSetting(nameof(UserConfig.FixPunchReach), c => c.FixPunchReach = v), Remaster: true, OnOff: true)));
        result.Add(new("Kick with an arm out",
            "Unarmed fighters whose only attacks need a broken arm kick instead. In vanilla they find no valid attack and stand there without "
                + "swinging.",
            Toggle: new("Kick with an arm out", () => menu.WorldConfig.FixArmOutKick,
                v => menu.SetWorldSetting(nameof(UserConfig.FixArmOutKick), c => c.FixArmOutKick = v), Remaster: true, OnOff: true)));
        result.Add(new("Shots into buildings",
            "Stops turrets and crossbowmen from shooting targets they can't see inside other buildings, making crossbowmen walk closer instead. In "
                + "vanilla many walls only block low shots, letting turrets shoot straight through walls.",
            Toggle: new("Shots into buildings", () => menu.WorldConfig.FixIndoorShots,
                v => menu.SetWorldSetting(nameof(UserConfig.FixIndoorShots), c => c.FixIndoorShots = v), Remaster: true, OnOff: true)));
        result.Add(new("Gates stop shots",
            "Closed gates block crossbow bolts and turret harpoons so shooters don't fire through them. In vanilla shots pass right through closed "
                + "gates.",
            Toggle: new("Gates stop shots", () => menu.WorldConfig.FixGateShots,
                v => menu.SetWorldSetting(nameof(UserConfig.FixGateShots), c => c.FixGateShots = v), Remaster: true, OnOff: true)));
        result.Add(new("Swamp turtle attacks",
            "Swamp turtles headbutt and bite in combat. In vanilla they try to use sword or club animations they don't have, dealing hits with no "
                + "animation.",
            Toggle: new("Swamp turtle attacks", () => menu.WorldConfig.FixAnimalMoves,
                v => menu.SetWorldSetting(nameof(UserConfig.FixAnimalMoves), c => c.FixAnimalMoves = v), Remaster: true, OnOff: true)));
        result.Add(new("Turret fire is a crime",
            "Shooting a non-hostile character with a turret counts as assault and earns a bounty if guards see it. In vanilla turret fire is never "
                + "treated as a crime.",
            Toggle: new("Turret fire is a crime", () => menu.WorldConfig.FixTurretAssault,
                v => menu.SetWorldSetting(nameof(UserConfig.FixTurretAssault), c => c.FixTurretAssault = v), Remaster: true, OnOff: true)));
        result.Add(new("Bench facing",
            "Characters sitting on a bench with a table behind them face away from the table properly. Vanilla mirrors the look direction across "
                + "the world map centre so they face a random way.",
            Toggle: new("Bench facing", () => menu.WorldConfig.FixBenchFacing,
                v => menu.SetWorldSwitch(WorldSwitch.BenchFacing, v), Remaster: true, OnOff: true)));
    }

    /// <summary>
    /// Bed, inventory and job fixes.
    /// </summary>
    void BedAndJobFixes(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Beds used as seats",
            "Characters sleeping on seat-type beds like Bed (job) lie along the mattress properly instead of sitting across the foot of the bed.",
            Toggle: new("Beds used as seats", () => menu.WorldConfig.FixSeatBeds,
                v => menu.SetWorldSwitch(WorldSwitch.SeatBeds, v), Remaster: true, OnOff: true)));
        result.Add(new("Sleepers lie along mod beds",
            "Characters sleeping in modded beds copied from the base Bed lie along the mattress properly even if the mod dropped the original sleep "
                + "nodes.",
            Toggle: new("Sleepers lie along mod beds", () => menu.WorldConfig.FixBedNodes,
                v => menu.SetWorldSwitch(WorldSwitch.BedNodes, v), Remaster: true, OnOff: true)));
        result.Add(new("Carried squad mates are put down",
            "Characters carrying a recovered squad mate put them down once they wake up. In vanilla they often stay carried forever, stalling raids "
                + "outside your base.",
            Toggle: new("Carried squad mates are put down", () => menu.WorldConfig.FixWokenCarry,
                v => menu.SetWorldSwitch(WorldSwitch.WokenCarry, v), Remaster: true, OnOff: true)));
        result.Add(new("Kidnappers are fought",
            "Your characters attack raiders and slavers carrying off your knocked-out squad mates on sight. In vanilla nobody reacts as they walk "
                + "right out of your base.",
            Toggle: new("Kidnappers are fought", () => menu.WorldConfig.FixKidnapRescue,
                v => menu.SetWorldSwitch(WorldSwitch.KidnapRescue, v), Remaster: true, OnOff: true)));
        result.Add(new("Followers fight back",
            "Characters ordered to follow someone stop following and defend themselves when attacked. In vanilla they keep following and absorb "
                + "hits until their leader is attacked.",
            Toggle: new("Followers fight back", () => menu.WorldConfig.FixFollowerDefence,
                v => menu.SetWorldSwitch(WorldSwitch.FollowerDefence, v), Remaster: true, OnOff: true)));
        result.Add(new("Prisoners hold still",
            "Wounded prisoners tied to a pole or locked in a cage stay in their bound pose instead of breaking into wounded-clutching animations.",
            Toggle: new("Prisoners hold still", () => menu.WorldConfig.FixPrisonPose,
                v => menu.SetWorldSwitch(WorldSwitch.PrisonPose, v), Remaster: true, OnOff: true)));
        result.Add(new("Caged animals idle",
            "Animals in cages or on poles breathe, look around and lie down when knocked out instead of freezing stiff.",
            Toggle: new("Caged animals idle", () => menu.WorldConfig.FixCagedAnimals,
                v => menu.SetWorldSwitch(WorldSwitch.CagedAnimals, v), Remaster: true, OnOff: true)));
        result.Add(new("Walls inside buildings",
            "Hides overlapping exterior structures (like the Hub's town wall cutting through the Shinobi Thieves tower) when viewing inside a "
                + "building.",
            Toggle: new("Walls inside buildings", () => menu.Config.FixPartsInBuildings, v => menu.Config.FixPartsInBuildings = v,
                Remaster: true, OnOff: true)));
        result.Add(new("Rain in open buildings",
            "Prevents rain and ash from streaking across the open room when viewing a building with its roof hidden.",
            Toggle: new("Rain in open buildings", () => menu.Config.FixRainInBuildings, v => menu.Config.FixRainInBuildings = v,
                Remaster: true, OnOff: true)));
        result.Add(new("Ground in buried ruins",
            "Keeps the ash floor inside half-buried Ash Dome ruins visible and clickable while your characters are inside, instead of hiding it and "
                + "making them look like they walk on air.",
            Toggle: new("Ground in buried ruins", () => menu.Config.FixRuinGround, v => menu.Config.FixRuinGround = v,
                Remaster: true, OnOff: true)));
        result.Add(new("Bags in the inventory",
            "Guards checking for contraband or stolen goods and bandits looting food also search backpacks stored inside inventories, plus worn "
                + "backpacks when confiscating stolen items.",
            Toggle: new("Bags in the inventory", () => menu.WorldConfig.FixBagSearch,
                v => menu.SetWorldSwitch(WorldSwitch.BagSearch, v), Remaster: true, OnOff: true)));
        result.Add(new("Pick-up thefts from the owner",
            "Picking up someone else's item off the floor counts as stealing from the item's owner instead of whoever owns the building.",
            Toggle: new("Pick-up thefts from the owner", () => menu.WorldConfig.FixPickUpTheft,
                v => menu.SetWorldSwitch(WorldSwitch.PickUpTheft, v), Remaster: true, OnOff: true)));
        result.Add(new("Builders name missing materials",
            "Builders report which exact material they're missing, such as Iron Plates, instead of always claiming they have no Building Materials.",
            Toggle: new("Builders name missing materials", () => menu.WorldConfig.FixMissingMaterials,
                v => menu.SetWorldSwitch(WorldSwitch.MissingMaterials, v), Remaster: true, OnOff: true)));
        result.Add(new("Builders fetch all they need",
            "Builders grab as much material as the building needs and their inventory can hold in one trip instead of hauling two items at a time.",
            Toggle: new("Builders fetch all they need", () => menu.WorldConfig.FixFetchAll,
                v => menu.SetWorldSwitch(WorldSwitch.FetchAll, v), Remaster: true, OnOff: true)));
        result.Add(new("Builders keep what they fetch",
            "Builders hold onto materials they fetched until the build finishes (then haulers put leftovers away), and dump resources first if "
                + "Ditch items is on and their bag is full. Stops haulers and builders from looping back and forth.",
            Toggle: new("Builders keep what they fetch", () => menu.WorldConfig.FixKeepMaterials,
                v => menu.SetWorldSwitch(WorldSwitch.KeepMaterials, v), Remaster: true, OnOff: true)));
        result.Add(new("Builders finish free upgrades",
            "Builders complete building upgrades that already have all required materials, like Hybrid Stone Mine II, instead of stalling forever.",
            Toggle: new("Builders finish free upgrades", () => menu.WorldConfig.FixCoveredUpgrade,
                v => menu.SetWorldSwitch(WorldSwitch.CoveredUpgrade, v), Remaster: true, OnOff: true)));
        result.Add(new("Freed slaves stay free",
            "Slaves freed from a cage stop obeying their master and become escaped slaves so they can flee instead of walking right back into their "
                + "cage.",
            Toggle: new("Freed slaves stay free", () => menu.WorldConfig.FixFreedSlaves,
                v => menu.SetWorldSwitch(WorldSwitch.FreedSlaves, v), Remaster: true, OnOff: true)));
        result.Add(new("Medics share out patients",
            "Limits NPC medics to two per wounded patient so an entire squad of guards doesn't pile around a single prisoner.",
            Toggle: new("Medics share out patients", () => menu.WorldConfig.FixMedicsPerPatient,
                v => menu.SetWorldSwitch(WorldSwitch.MedicsPerPatient, v), Remaster: true, OnOff: true)));
    }

    /// <summary>
    /// Character and squad behaviour fixes.
    /// </summary>
    void CharacterFixes(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Sleepers stay in bed",
            "Characters who go to bed stay asleep through the night and across save reloads unless danger wakes them, instead of immediately "
                + "getting up for thrones or seats.",
            Toggle: new("Sleepers stay in bed", () => menu.WorldConfig.FixSleepersStay,
                v => menu.SetWorldSwitch(WorldSwitch.SleepersStay, v), Remaster: true, OnOff: true)));
        result.Add(new("Repair beds for skeletons",
            "Rescuers bring skeletons to a free repair bed when one is available, falling back to a regular bed otherwise.",
            Toggle: new("Repair beds for skeletons", () => menu.WorldConfig.FixRepairBeds,
                v => menu.SetWorldSwitch(WorldSwitch.RepairBeds, v), Remaster: true, OnOff: true)));
        result.Add(new("Reorder research freely",
            "Lets you drag queued research into a new order even when an item has an unqueued prerequisite. Items still can't move ahead of queued "
                + "prerequisites.",
            Toggle: new("Reorder research freely", () => menu.WorldConfig.FixResearchOrder,
                v => menu.SetWorldSwitch(WorldSwitch.ResearchOrder, v), Remaster: true, OnOff: true)));
        result.Add(new("Animal bodyguards keep following",
            "Animals assigned to bodyguard someone keep following even when their jobs are turned off, matching humans.",
            Toggle: new("Animal bodyguards keep following", () => menu.WorldConfig.FixAnimalStayClose,
                v => menu.SetWorldSwitch(WorldSwitch.AnimalStayClose, v), Remaster: true, OnOff: true)));
        result.Add(new("Animals get out of bed to fight",
            "Animals resting in a bed get up to fight back when attacked or when enemies get close, matching humans.",
            Toggle: new("Animals get out of bed to fight", () => menu.WorldConfig.FixAnimalBed,
                v => menu.SetWorldSwitch(WorldSwitch.AnimalBed, v), Remaster: true, OnOff: true)));
        result.Add(new("Squads relax with their leader",
            "When a squad leader sits down at a bar, the rest of the squad takes nearby seats too instead of standing around.",
            Toggle: new("Squads relax with their leader", () => menu.WorldConfig.FixRelaxWithLeader,
                v => menu.SetWorldSwitch(WorldSwitch.RelaxWithLeader, v), Remaster: true, OnOff: true)));
        result.Add(new("Talk past ambient speech",
            "Lets you start a conversation even while a bystander is speaking an ambient line to that character.",
            Toggle: new("Talk past ambient speech", () => menu.WorldConfig.FixTalkOverStarter,
                v => menu.SetWorldSwitch(WorldSwitch.TalkOverStarter, v), Remaster: true, OnOff: true)));
        result.Add(new("Hide robot replies from organics",
            "Hides robot-only dialogue replies when the speaker isn't a skeleton and has no robotic limbs. In vanilla having a skeleton anywhere in "
                + "the squad unlocks them.",
            Toggle: new("Hide robot replies from organics", () => menu.WorldConfig.FixRobotReply,
                v => menu.SetWorldSwitch(WorldSwitch.RobotReply, v), Remaster: true, OnOff: true)));
        result.Add(new("Fogmen share prisoner poles",
            "Lets Fogmen use prisoner poles in any nest of their faction instead of carrying captives back and forth between nests.",
            Toggle: new("Fogmen share prisoner poles", () => menu.WorldConfig.FixFogmenPoles,
                v => menu.SetWorldSwitch(WorldSwitch.FogmenPoles, v), Remaster: true, OnOff: true)));
        result.Add(new("Freed prisoners always thank you",
            "Prisoners you free right after talking still thank you and offer to join instead of staying silent while their previous line is still "
                + "up.",
            Toggle: new("Freed prisoners always thank you", () => menu.WorldConfig.FixFreedThanks,
                v => menu.SetWorldSwitch(WorldSwitch.FreedThanks, v), Remaster: true, OnOff: true)));
        result.Add(new("Regenerating squads keep survivors",
            "Town and nest squads that regenerate keep their living members and only spawn replacements for the missing ones instead of deleting "
                + "everyone and rebuilding.",
            Toggle: new("Regenerating squads keep survivors", () => menu.WorldConfig.FixRegenerateMembersOnly,
                v => menu.SetWorldSwitch(WorldSwitch.RegenerateMembersOnly, v), Remaster: true, OnOff: true)));
        result.Add(new("Steady slave hunger",
            "Keeps fed slaves (at 100 hunger) and prisoners (at 200) steady instead of dipping below the threshold every tick and flickering "
                + "between Starving and Hungry.",
            Toggle: new("Steady slave hunger", () => menu.WorldConfig.FixHungerFloor,
                v => menu.SetWorldSwitch(WorldSwitch.HungerFloor, v), Remaster: true, OnOff: true)));
        result.Add(new("Shop restock clears all containers",
            "Clears non-unique items from every stock container in a shop on restock, including weapon cabinets and extra shelves so items you sold "
                + "don't sit there forever.",
            Toggle: new("Shop restock clears all containers", () => menu.WorldConfig.FixShopRestockClear,
                v => menu.SetWorldSwitch(WorldSwitch.ShopRestockClear, v), Remaster: true, OnOff: true)));
        result.Add(new("Slavers pay for slaves",
            "Lets slavers pay for characters you sell in the Selling Slaves window even when the slaver isn't carrying personal cats.",
            Toggle: new("Slavers pay for slaves", () => menu.WorldConfig.FixSlaveSale,
                v => menu.SetWorldSwitch(WorldSwitch.SlaveSale, v), Remaster: true, OnOff: true)));
        result.Add(new("Failed stealth KO provokes retaliation",
            "Awake non-friendly NPCs fight back or flee immediately when you fail an assassination attempt, instead of neutral non-crime-reporting "
                + "NPCs ignoring missed attempts.",
            Toggle: new("Failed stealth KO provokes retaliation", () => menu.WorldConfig.FixStealthKoRetaliation,
                v => menu.SetWorldSwitch(WorldSwitch.StealthKoRetaliation, v), Remaster: true, OnOff: true)));
        result.Add(new("Hive Queens can eat",
            "Lets robot races with a hunger rate, such as the Hive Queen, eat food and grab it from storage so captured or recruited ones don't "
                + "starve.",
            Toggle: new("Hive Queens can eat", () => menu.WorldConfig.FixHungryRobotsEat,
                v => menu.SetWorldSwitch(WorldSwitch.HungryRobotsEat, v), Remaster: true, OnOff: true)));
        result.Add(new("Eat from a food store with a full bag",
            "Hungry characters with a full inventory can still eat a bite straight from food storage instead of standing around starving.",
            Toggle: new("Eat from a food store with a full bag", () => menu.WorldConfig.FixFullBagStoreEat,
                v => menu.SetWorldSwitch(WorldSwitch.FullBagStoreEat, v), Remaster: true, OnOff: true)));
        result.Add(new("Prosthetic unarmed damage bonus",
            "Applies the unarmed damage bonus on prosthetic limbs to martial arts attacks. In vanilla the stat appears on tooltips but never "
                + "applies.",
            Toggle: new("Prosthetic unarmed damage bonus", () => menu.WorldConfig.FixLimbUnarmedDamage,
                v => menu.SetWorldSwitch(WorldSwitch.LimbUnarmedDamage, v), Remaster: true, OnOff: true)));
        result.Add(new("Removing a prosthetic leg doesn't knock you out",
            "Removing or swapping a prosthetic leg while standing drops the character straight to crawling instead of knocking them out for 3 "
                + "seconds (which could be farmed for free Toughness XP).",
            Toggle: new("Removing a prosthetic leg doesn't knock you out", () => menu.WorldConfig.FixProstheticLegKo,
                v => menu.SetWorldSwitch(WorldSwitch.ProstheticLegKo, v), Remaster: true, OnOff: true)));
        result.Add(new("Player dogs play near their squad and obey Hold",
            "Your dogs play with severed limbs near their squad instead of running far away, and leave limbs alone when set to Hold.",
            Toggle: new("Player dogs play near their squad and obey Hold", () => menu.WorldConfig.FixDogPlayLeash,
                v => menu.SetWorldSwitch(WorldSwitch.DogPlayLeash, v), Remaster: true, OnOff: true)));
        result.Add(new("Workers skip leftovers that don't fit",
            "At a full crafting bench, workers whose bag has no room for leftover ingredients skip them and take the finished item so work doesn't "
                + "stall.",
            Toggle: new("Workers skip leftovers that don't fit", () => menu.WorldConfig.FixLeftoverSkip,
                v => menu.SetWorldSwitch(WorldSwitch.LeftoverSkip, v), Remaster: true, OnOff: true)));
        result.Add(new("Raids wait outside outer gates",
            "Raids and visits stop outside your nearest outer gate instead of picking inner gates, announcing from inside your walls, or spawning "
                + "inside sealed bases.",
            Toggle: new("Raids wait outside outer gates", () => menu.WorldConfig.FixRaidGate,
                v => menu.SetWorldSwitch(WorldSwitch.RaidGate, v), Remaster: true, OnOff: true)));
        result.Add(new("Guards spare their own",
            "Slavers and cage guards won't enslave members of their own faction placed in their cages. Normal arrests that lead to slavery still "
                + "work.",
            Toggle: new("Guards spare their own", () => menu.WorldConfig.CagesSpareOwn,
                v => menu.SetWorldSetting(nameof(UserConfig.CagesSpareOwn), c => c.CagesSpareOwn = v), Remaster: true, OnOff: true)));
    }

    /// <summary>
    /// Rendering and interface fixes.
    /// </summary>
    void DisplayFixes(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Head turns back",
            "Characters look forward again after finishing a conversation or looking at something, instead of keeping their head twisted sideways.",
            Toggle: new("Head turns back", () => menu.Config.FixHeadTurnBack, v => menu.Config.FixHeadTurnBack = v, Remaster: true, OnOff: true)));
        result.Add(new("Armour clipping",
            "Adjusts male-only armour worn by female characters to reduce body clipping and tucks bulky leg armour under long coats. Applies to "
                + "newly loaded or re-equipped characters.",
            Toggle: new("Armour clipping", () => menu.Config.FixArmourClipping,
                v => menu.Config.FixArmourClipping = Rendering.Characters.ArmourClipFix.Enabled = v, Remaster: true, OnOff: true)));
        result.Add(new("Information panel stays open",
            "Remembers whether the bottom-left character info panel was expanded or collapsed across restarts instead of always starting collapsed.",
            Toggle: new("Information panel stays open", () => menu.Config.KeepInfoPanel, v => menu.Config.KeepInfoPanel = v, Remaster: true,
                OnOff: true)));
        result.Add(new("Building window above the information panel",
            "Moves the building window up when the character info panel is expanded so it doesn't cover buttons like Upgrade.",
            Toggle: new("Building window above the information panel", () => menu.Config.FixBuildingWindowClear,
                v => menu.Player.FixBuildingWindowClear = menu.Config.FixBuildingWindowClear = v, Remaster: true, OnOff: true)));
        result.Add(new("One storage window at a time",
            "Selecting a building while another container is open closes the old one instead of stacking two storage windows at once.",
            Toggle: new("One storage window at a time", () => menu.Config.FixReplaceTargetWindow,
                v => menu.Player.FixReplaceTargetWindow = menu.Config.FixReplaceTargetWindow = v, Remaster: true, OnOff: true)));
        result.Add(new("Lockpick chance on the pointer",
            "Shows 0% on the hover tooltip when a lock is too hard to pick, matching the Pick Lock menu instead of showing the uncapped chance.",
            Toggle: new("Lockpick chance on the pointer", () => menu.Config.FixLockpickLabel,
                v => menu.Player.FixLockpickLabel = menu.Config.FixLockpickLabel = v, Remaster: true, OnOff: true)));
        result.Add(new("Dying only while bleeding",
            "Only shows Dying on a downed character with negative blood while they are still bleeding. Once bleeding stops, shows the knockout "
                + "timer instead.",
            Toggle: new("Dying only while bleeding", () => menu.Config.FixDyingLabel,
                v => menu.Player.FixDyingLabel = menu.Config.FixDyingLabel = v, Remaster: true, OnOff: true)));
        result.Add(new("Floating text only nearby",
            "Only shows floating world text (like harvest Failed, lockpick results or prices) near the camera instead of across the whole map.",
            Toggle: new("Floating text only nearby", () => menu.Config.FixFloaterRange,
                v => menu.Player.FixFloaterRange = menu.Config.FixFloaterRange = v, Remaster: true, OnOff: true)));

    }

    /// <summary>
    /// The Fixes page's ground row (<see cref="UserConfig.FixGround"/>): read when the game starts, so tagged for a restart once changed; greyed
    /// without a tag, naming the mod, while a mod's heightmap stands in for the game's.
    /// </summary>
    SettingsMenu.Entry GroundRow()
    {
        const string label = GroundLabel;
        var toggle = new Toggle(label, () => menu.Config.FixGround, v => menu.Config.FixGround = v, Remaster: true, OnOff: true);
        if (HeightmapRepair.Replaced)
        {
            string by = HeightmapRepair.ReplacedBy is { } mod ? $"The mod {mod}" : "A mod";
            return new(label, $"{by} replaces the ground, so its map is used as it is and this fix does nothing.", Toggle: toggle, Locked: true);
        }

        string hint = "Fixes small terrain holes and sharp spikes like the pit near the Dead Workshop and needles in the Crater. Turn off to use "
            + "the original heightmap untouched.";
        bool pending = menu.Config.FixGround != HeightmapRepair.IsOn;
        return new(label, hint, Toggle: toggle, Tag: pending ? "Restart to apply" : "Needs restart", TagHot: pending);
    }

    /// <summary>
    /// Seasonal decorations and optional character effects.
    /// </summary>
    internal void ExtrasRows(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Disable Christmas", "Hides seasonal Christmas effects from December 23 through December 31.",
            Toggle: new("Disable Christmas", () => menu.Config.DisableChristmas, value => menu.Config.DisableChristmas = value)));

        ChristmasRows(result);

        result.Add(new("Big head mode",
            "Classic arcade big-head mode that enlarges every character's head, hair, beard and headgear. Visual only, off by default.",
            Toggle: new("Big head mode", () => menu.Config.BigHeadMode,
                v => Rendering.Characters.BigHeadMode.Enabled = menu.Config.BigHeadMode = v)));
        if (menu.Config.BigHeadMode)
            result.Add(new("Bobblehead wobble",
                "Adds springy bobblehead wobble to Big head mode that reacts to movement, turns and combat. Visual only, off by default.",
                Toggle: new("Bobblehead wobble", () => menu.Config.BobbleheadWobble,
                    v => Rendering.Characters.BigHeadMode.Wobble = menu.Config.BobbleheadWobble = v)));

        result.Add(new("luckyren Mode",
            "Fatal hits make characters explode in a shower of blood and flying bones, scattering their gear around the spot.",
            Toggle: new("luckyren Mode", () => menu.WorldConfig.LuckyrenMode, v => menu.SetWorldSwitch(WorldSwitch.Luckyren, v)),
            Picture: SettingsMenuArt.LuckyrenImage));
        if (!menu.Config.ExternalBodyCap) BodyRows(result);
        HostRuledRows.Apply(result, menu.Player);
    }

    /// <summary>
    /// Keep each choice when the seasonal master switch is off.
    /// </summary>
    void ChristmasRows(List<SettingsMenu.Entry> result)
    {
        void Add(string label, int bit)
        {
            bool Enabled() => (menu.Config.DisabledChristmasEffects & bit) == 0;

            void Set(bool on)
            {
                if (on) menu.Config.DisabledChristmasEffects &= ~bit;
                else menu.Config.DisabledChristmasEffects |= bit;
            }

            result.Add(new(label, Toggle: new(label, Enabled, Set)));
        }

        Add(Loc.Tr("Snow everywhere"), Xmas.Snow);
        Add(Loc.Tr("Overcast skies"), Xmas.Cloudy);
        Add(Loc.Tr("Ashlands Christmas menu"), Xmas.AshlandsMenu);
        Add(Loc.Tr("Christmas tree"), Xmas.Tree);
        Add(Loc.Tr("Snowman"), Xmas.Snowman);
        Add(Loc.Tr("Christmas lights"), Xmas.Lights);
        Add(Loc.Tr("Menu and HUD lights"), Xmas.UiLights);
        Add(Loc.Tr("Wrap dropped items"), Xmas.Gifts);
        Add(Loc.Tr("Santa hats"), Xmas.Hats);
        Add(Loc.Tr("White beards"), Xmas.Beards);
        Add(Loc.Tr("Santa gi"), Xmas.Jacket);
        Add(Loc.Tr("Santa trousers"), Xmas.Trousers);
        Add(Loc.Tr("Belly"), Xmas.Belly);
        Add(Loc.Tr("Santa's sleigh"), Xmas.Sleigh);
        Add(Loc.Tr("Garru team"), Xmas.Garru);
        Add(Loc.Tr("Sleigh trails"), Xmas.Trails);
        Add(Loc.Tr("Sleigh bells"), Xmas.Bells);
        Add(Loc.Tr("Ho ho ho!"), Xmas.Calls);
    }

    /// <summary>
    /// The Advanced page: Meitou's gameplay changes and conveniences, under one switch for all, and the cache buttons.
    /// </summary>
    internal void AdvancedRows(List<SettingsMenu.Entry> result)
    {
        // A graphics switch that changes play: the stealth sight counts the lamps it lights, so no look preset or Faithful sets it.
        if (menu.Values.Toggles.FirstOrDefault(t => t.Label == "Interior lamps") is { } lamps)
            result.Add(new("Interior lamps", SettingHints.ToggleHint(lamps.Label), Toggle: lamps));

        // The lamps' colour is kept here with it, out of the look presets: a preference, not a part of a look.
        if (menu.Values.Toggles.FirstOrDefault(t => t.Label == "Lamp warmth") is { } warmth)
            result.Add(new("Lamp warmth", SettingHints.ToggleHint(warmth.Label), Toggle: warmth));

        if (menu.Values.Toggles.FirstOrDefault(t => t.Label == "People in closed buildings") is { } closed)
            result.Add(new("People in closed buildings", SettingHints.ToggleHint(closed.Label), Toggle: closed));

        AddFightRows(result);
        AddOffscreenRows(result);
        AddWorldRows(result);
        AddFormationRows(result);
        AddOptionalRows(result);
        AddSceneRows(result);
        HostRuledRows.Apply(result, menu.Player);
        result.Insert(0, menu.PageSidesEntry(result, "All gameplay changes", "Switch every gameplay change on this page between vanilla Kenshi and "
            + "Meitou.",
            "gameplay change"));
    }

    /// <summary>
    /// The fight rows: attack slots, the stuck bolt and harpoon limit and group speed.
    /// </summary>
    void AddFightRows(List<SettingsMenu.Entry> result)
    {
        result.Add(new(AttackSlotsSlider.Label,
            "How many enemies can attack one character at the same time (vanilla is 1, plus race bonuses). Extra attackers wait or circle.",
            Slider: AttackSlotsSlider));
        result.Add(new(HarpoonLimitSlider.Label,
            "Maximum stuck bolts and harpoons kept in the ground and buildings per ammo type before the oldest vanishes (vanilla is 60).",
            Slider: HarpoonLimitSlider));
        result.Add(new("Keep group speed in combat",
            "Characters set to Group speed stay together when fighting back or using Attack Move. Turn off to let them run at full speed.",
            Toggle: new("Keep group speed in combat", () => menu.WorldConfig.KeepGroupSpeedInCombat,
                v => menu.SetWorldSwitch(WorldSwitch.KeepGroupSpeedInCombat, v), Remaster: true, OnOff: true)));
    }

    /// <summary>
    /// The rows for what goes on away from the player's squads: roaming squads, fights, healing, towns and production.
    /// </summary>
    void AddOffscreenRows(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Squads keep their people",
            "Roaming squads keep their exact characters when leaving your area and continue travelling. In vanilla Kenshi they despawn and new ones "
                + "are generated later.",
            Toggle: new("Squads keep their people", () => menu.WorldConfig.KeepRoamers,
                v => menu.SetWorldSetting(nameof(UserConfig.KeepRoamers), c => c.KeepRoamers = v), Remaster: true, OnOff: true)));
        result.Add(new("Fights far away",
            "Hostile squads that meet far from your characters resolve fights based on strength, wiping out the loser. In vanilla nothing happens "
                + "offscreen.",
            Toggle: new("Fights far away", () => menu.WorldConfig.OffscreenFights,
                v => menu.SetWorldSetting(nameof(UserConfig.OffscreenFights), c => c.OffscreenFights = v), Remaster: true, OnOff: true)));
        result.Add(new("Healing far away",
            "Squads heal for the time they spent outside your loaded area before returning. In vanilla they come back in the exact same state.",
            Toggle: new("Healing far away", () => menu.WorldConfig.OffscreenHealing,
                v => menu.SetWorldSetting(nameof(UserConfig.OffscreenHealing), c => c.OffscreenHealing = v), Remaster: true, OnOff: true)));
        result.Add(new("Wild squads stay",
            "Animals, bandits and wild squads keep their members, wounds and positions when their area unloads, up to each area's normal spawn cap. "
                + "In vanilla they are all wiped and recreated.",
            Toggle: new("Wild squads stay", () => menu.WorldConfig.KeepWild,
                v => menu.SetWorldSetting(nameof(UserConfig.KeepWild), c => c.KeepWild = v), Remaster: true, OnOff: true)));
        result.Add(new("Knocked out stay",
            "Knocked-out characters left near your squad stay put even if their home squad or town unloads. In vanilla they vanish as soon as you "
                + "look away.",
            Toggle: new("Knocked out stay", () => menu.WorldConfig.KeepDowned,
                v => menu.SetWorldSetting(nameof(UserConfig.KeepDowned), c => c.KeepDowned = v), Remaster: true, OnOff: true)));
        result.Add(new("Towns keep their schedule",
            "Returning to a town after an hour or more puts townspeople where their daily schedule expects them - in bed at night, at shops, or on "
                + "patrol. In vanilla they stay frozen where you left them.",
            Toggle: new("Towns keep their schedule", () => menu.WorldConfig.ResidentSchedule,
                v => menu.SetWorldSetting(nameof(UserConfig.ResidentSchedule), c => c.ResidentSchedule = v), Remaster: true, OnOff: true)));
        result.Add(new("Towns change far away",
            "Applies town takeovers and world-state changes immediately even when you are far away, updating the map and factions right away "
                + "instead of waiting until you visit.",
            Toggle: new("Towns change far away", () => menu.WorldConfig.OffscreenOverrides,
                v => menu.SetWorldSetting(nameof(UserConfig.OffscreenOverrides), c => c.OffscreenOverrides = v), Remaster: true, OnOff: true)));
        result.Add(new("Production far away",
            "Farms, mines, wells and generators keep running while their area is unloaded. In vanilla they pause and only farms catch up later.",
            Toggle: new("Production far away", () => menu.WorldConfig.UnloadedProduction,
                v => menu.SetWorldSetting(nameof(UserConfig.UnloadedProduction), c => c.UnloadedProduction = v), Remaster: true, OnOff: true)));
    }

    /// <summary>
    /// The formation rows (docs/game/formations.md): the drag, then the per-squad shapes it uses.
    /// </summary>
    void AddFormationRows(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Formation drag",
            "Hold right-click on open ground with multiple characters selected and drag to line them up facing the drag direction, spaced by how "
                + "far you drag. Left-click cancels. Squads keep their spacing while following. A normal right-click moves as usual.",
            Toggle: new("Formation drag", () => menu.Config.FormationDrag,
                v => menu.Player.FormationDrag = menu.Config.FormationDrag = v, Remaster: true, OnOff: true)));
        result.Add(new("Advanced squad formations",
            "Adds a per-squad Formation picker (line, box, circle, wedge or column) and leader-in-front checkbox on the Squads tab, replacing the "
                + "global AI formation. Needs Formation drag enabled.",
            Toggle: new("Advanced squad formations", () => menu.Config.SquadFormations,
                v => menu.Player.SquadFormations = menu.Config.SquadFormations = v, Remaster: true, OnOff: true),
            Depth: 1));
    }

    /// <summary>
    /// The world and play rows: decapitation, ragdolls, XP, the speeds, pausing, animals, outlines, selection and ground items.
    /// </summary>
    void AddWorldRows(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Decapitation",
            "A heavy blow that destroys a character's head cuts it off using the same rules as Dismemberment. In vanilla a destroyed head only "
                + "kills them.",
            Toggle: new("Decapitation", () => menu.WorldConfig.Decapitation,
                v => menu.SetWorldSetting(nameof(UserConfig.Decapitation), c => c.Decapitation = v), Remaster: true, OnOff: true)));
        result.Add(new("Advanced ragdolls",
            "Knocked-down and killed characters carry momentum from the hit, flinging limbs and severed heads realistically, with damped joints "
                + "that settle into natural poses instead of dropping stiffly in place.",
            Toggle: new("Advanced ragdolls", () => menu.Config.AdvancedRagdolls,
                v => { menu.Config.AdvancedRagdolls = v; menu.GameplayChanged?.Invoke(); }, Remaster: true)));
        result.Add(new(SquadXpSlider.Label,
            "Multiplies all skill and stat XP earned by your faction (vanilla is 1x, 0 disables XP). Click the number to type an exact value. "
                + "Expand to override individual skills. Training dummies still cap normally.",
            Slider: SquadXpSlider, Raw: SquadXpSlider.Label));
        foreach (var (slider, skill) in SkillXpSliders.Zip(SkillXp.Skills))
        {
            result.Add(new(Loc.Tr("Squad XP {1}", Loc.Tr(skill.Label)),
                "Overrides Squad XP for this specific skill in your faction. Slide all the way left to follow Squad XP.",
                Slider: slider, Raw: SkillXp.Raw(skill.Stat)));
        }

        result.Add(new(OthersXpSlider.Label,
            "Multiplies skill and stat XP earned by everyone outside your faction, including NPCs, enemies and wild animals (vanilla is 1x).", Slider: OthersXpSlider));
        result.Add(new(HealingRateSlider.Label,
            "Multiplies how fast treated wounds heal, stun fades and blood regenerates (vanilla is 1x). Does not affect bleeding, untreated wounds "
                + "or repair beds.",
            Slider: HealingRateSlider));
        result.Add(new(BedHealRateSlider.Label,
            "Multiplies the healing bonus from beds (vanilla is 1x).",
            Slider: BedHealRateSlider));
        result.Add(new(BedrollHealRateSlider.Label,
            "Multiplies the healing bonus from bedrolls (vanilla is 1x).",
            Slider: BedrollHealRateSlider));
        result.Add(new(MaxFactionSizeSlider.Label,
            "Maximum characters and animals allowed in your faction (vanilla is 30). Lowering this won't remove existing members. Click the number "
                + "to type an exact value.",
            Slider: MaxFactionSizeSlider));
        result.Add(new(MaxSquadSizeSlider.Label,
            "Maximum members in a single squad (vanilla is 20). New recruits spill into a new squad when full.",
            Slider: MaxSquadSizeSlider));
        result.Add(new(MaxSquadsSlider.Label,
            "Maximum number of squads your faction can have (vanilla is 10).",
            Slider: MaxSquadsSlider));
        result.Add(new(FastSpeedSlider.Label, "Game speed for the second speed button and its hotkey (vanilla is 2x).",
            Slider: FastSpeedSlider));
        result.Add(new(FastestSpeedSlider.Label,
            "Game speed for the third speed button and its hotkey (vanilla is 5x). High speeds need a fast CPU and will cap out if your system "
                + "can't keep up.",
            Slider: FastestSpeedSlider));
        result.Add(new("Pause after loading",
            "Starts every loaded save paused so nothing happens before you get your bearings. In vanilla the game unpauses immediately.",
            Toggle: new("Pause after loading", () => menu.Config.PauseOnLoad, v => menu.Config.PauseOnLoad = v)));
        result.Add(new("Pause while loading",
            "Faithful pauses the game with a Loading popup when jumping to unloaded areas, like vanilla Kenshi. Meitou keeps the game running while "
                + "terrain loads.",
            Toggle: new("Pause while loading", () => !menu.Config.LoadingPause, v => menu.Config.LoadingPause = !v, Remaster: true)));
        result.Add(CameraLeashRow());
        result.Add(new("Open bags at once",
            "Automatically opens a character's backpack window alongside their inventory until you close it. In vanilla every bag starts closed "
                + "after loading.",
            Toggle: new("Open bags at once", () => menu.Config.AutoOpenBags,
                v => menu.Player.InventoryWindows.AutoOpenBags = menu.Config.AutoOpenBags = v, Remaster: true, OnOff: true)));
        result.Add(new("Split stacks",
            "Click grabs a whole stack, Shift-click takes half, Alt-click takes one, and Shift-Alt-click opens a split slider. In vanilla, click "
                + "takes one and Shift or Ctrl takes all.",
            Toggle: new("Split stacks", () => menu.Config.SplitStacks,
                v => menu.Player.InventoryWindows.SplitStacks = menu.Config.SplitStacks = v, Remaster: true, OnOff: true)));
        result.Add(new("Animals pick up items",
            "Faithful lets pack animals pick up items straight into their bag like vanilla. Meitou restricts item pickup to people, letting animals "
                + "only carry severed limbs in their mouths.",
            Toggle: new("Animals pick up items", () => !menu.WorldConfig.AnimalsPickUp,
                v => menu.SetWorldSetting(nameof(UserConfig.AnimalsPickUp), c => c.AnimalsPickUp = !v), Remaster: true)));
        result.Add(new("Animals eat severed limbs",
            "Lets all of your hungry animals eat nearby severed limbs when no other food is around. In vanilla only bonedogs and boneyard wolves "
                + "pick them up.",
            Toggle: new("Animals eat severed limbs", () => menu.WorldConfig.AnimalsEatLimbs,
                v => menu.SetWorldSwitch(WorldSwitch.AnimalsEatLimbs, v), Remaster: true, OnOff: true)));
        result.Add(new("Haulers carry full loads",
            "Faithful limits haulers to 5 items per trip from farms, mines and machines like vanilla. Meitou lets them carry as much as fits in "
                + "their inventory and the target storage.",
            Toggle: new("Haulers carry full loads", () => menu.WorldConfig.FullHaulLoads,
                v => menu.SetWorldSwitch(WorldSwitch.FullHaulLoads, v), Remaster: true)));
        result.Add(new("Workers carry what no storage takes",
            "Faithful stops workers at a full farm, mine or machine when no storage accepts its output. Meitou lets them carry the output and keep "
                + "working until their inventory is full, while haulers move on to their next job if storage is full.",
            Toggle: new("Workers carry what no storage takes", () => menu.WorldConfig.CarryUnstoredOutput,
                v => menu.SetWorldSwitch(WorldSwitch.CarryUnstoredOutput, v), Remaster: true)));
        result.Add(new("Copper drills",
            "Adds Copper Ore Drills I, II and III unlocked alongside iron Ore Drills so you can mine copper automatically. Turning this off hides "
                + "them from the build menu, but existing drills keep working.",
            Toggle: new("Copper drills", () => menu.WorldConfig.CopperDrills,
                v => menu.SetWorldSwitch(WorldSwitch.CopperDrills, v), Remaster: true, OnOff: true)));
        result.Add(new("Research town buildings",
            "Makes unresearchable vanilla buildings and furniture (swamp and Lagoon houses, extra storage, cages, torches, tier V walls) unlockable "
                + "via matching research. Mods that already unlock an item take priority. Existing buildings stay if turned off.",
            Toggle: new("Research town buildings", () => menu.WorldConfig.StockBuildings,
                v => menu.SetWorldSwitch(WorldSwitch.StockBuildings, v), OnOff: true)));
        result.Add(new("Trader backpacks in shops",
            "Puts the large trading backpack items into the stock of the usual backpack vendors - very useful for multiplayer servers that don't "
                + "want to deal with players knocking out traders to get access to this backpack.",
            Toggle: new("Trader backpacks in shops", () => menu.WorldConfig.TraderBackpacksInShops,
                v => menu.SetWorldSwitch(WorldSwitch.TraderBackpacksInShops, v), OnOff: true)));
        result.Add(new("Clothes keep blood stains",
            "When Blood on weapons and gear is on, blood slowly stains worn clothes and armour, lingers after healing, and washes out in water or "
                + "rain. Turn off to only show blood from active wounds.",
            Toggle: new("Clothes keep blood stains", () => menu.Config.KeptStains,
                v => Rendering.Characters.GearBlood.KeptStains = menu.Config.KeptStains = v, Remaster: true, OnOff: true)));
        result.Add(new("Talk across shop counters",
            "Faithful makes characters walk around behind the counter to talk to shopkeepers like vanilla. Meitou lets them talk and trade from the "
                + "customer side.",
            Toggle: new("Talk across shop counters", () => menu.WorldConfig.CounterTalk,
                v => menu.SetWorldSwitch(WorldSwitch.CounterTalk, v), Remaster: true)));
        result.Add(new("Drop from loot",
            "Dragging an item out of a knocked-out or dead character's inventory drops it on the ground (still counting as theft or butchering if "
                + "applicable). In vanilla it snaps back to the body.",
            Toggle: new("Drop from loot", () => menu.WorldConfig.DropFromLoot,
                v => menu.SetWorldSwitch(WorldSwitch.DropFromLoot, v), Remaster: true, OnOff: true)));
        result.Add(new("Hover outline", "Outlines and tints the character under your cursor using the colour of the right-click action.",
            Toggle: new("Hover outline", () => menu.Config.HoverOutline, v => menu.Config.HoverOutline = v, Remaster: true, OnOff: true)));
        if (menu.Config.HoverOutline)
        {
            result.Add(new(HighlightReachSlider.Label,
                "How far from the camera holding Highlight outlines characters. Larger ranges outline more characters and can hurt framerate in "
                    + "crowded towns.",
                Slider: HighlightReachSlider, Depth: 1));
        }
        result.Add(new("Highlight toggles",
            "Pressing Highlight toggles signs, character outlines and ground item labels on or off instead of requiring you to hold it. Stealing, "
                + "looting and lockpicking still need the key held.",
            Toggle: new("Highlight toggles", () => menu.Config.HighlightToggles, v => menu.Config.HighlightToggles = v, OnOff: true)));
        result.Add(new("Building outline",
            "Outlines and tints the selected building and the building under your cursor in the right-click action colour, except when viewing its "
                + "interior.",
            Toggle: new("Building outline", () => menu.Config.BuildingOutline, v => menu.Config.BuildingOutline = v, Remaster: true, OnOff: true)));
        result.Add(new("Outline tint",
            "Tints the visible body of outlined characters, buildings and objects. Turn off to show only the edge outline.",
            Toggle: new("Outline tint", () => menu.Config.OutlineTint, v => menu.Config.OutlineTint = v, OnOff: true)));
        result.Add(new("Click away deselects",
            "Left-clicking the ground deselects the current building and closes its panels. In vanilla the building stays selected.",
            Toggle: new("Click away deselects", () => menu.Config.DeselectBuildings,
                v => menu.Player.BuildingSelection.DeselectBuildings = menu.Config.DeselectBuildings = v, Remaster: true, OnOff: true)));
        result.Add(new("Box select inspects",
            "Drawing a selection box over another faction's character (with none of yours inside) inspects them in the bottom-left panel. In "
                + "vanilla box select only picks your own characters.",
            Toggle: new("Box select inspects", () => menu.Config.BoxSelectInspects,
                v => menu.Player.BoxSelectInspects = menu.Config.BoxSelectInspects = v, Remaster: true, OnOff: true)));
        result.Add(new("Attack move",
            "Hold the Attack move key (X by default) and right-click the ground to send selected characters there to fight the nearest enemy. Shows "
                + "a red movement marker.",
            Toggle: new("Attack move", () => menu.Config.AttackMove, v => menu.Player.AttackMove = menu.Config.AttackMove = v, Remaster: true,
                OnOff: true)));
        result.Add(new(GroundItemsSlider.Label,
            "Maximum items dropped during play (like severed limbs or luckyren Mode gear) kept on the ground before the oldest disappears. Items "
                + "saved on the ground always stay.",
            Slider: GroundItemsSlider));
    }

    /// <summary>
    /// The follow camera offset's height slider, in half steps, marked at the game's 0.
    /// </summary>
    Slider FollowRaiseSlider => _followRaiseSlider ??= new("Follow camera height", FollowFocus.MinRaise, FollowFocus.MaxRaise,
        () => menu.Config.FollowCameraRaise, v => menu.Config.FollowCameraRaise = HalfStep(v, FollowFocus.MinRaise, FollowFocus.MaxRaise), "0.0",
        Faithful: 0, Step: 0.5f);

    /// <summary>
    /// The follow camera offset's side slider, in half steps, marked at the game's 0.
    /// </summary>
    Slider FollowSideSlider => _followSideSlider ??= new("Follow camera side", -FollowFocus.MaxSide, FollowFocus.MaxSide,
        () => menu.Config.FollowCameraSide, v => menu.Config.FollowCameraSide = HalfStep(v, -FollowFocus.MaxSide, FollowFocus.MaxSide), "0.0",
        Faithful: 0, Step: 0.5f);

    /// <summary>
    /// <paramref name="v"/> rounded to a half and kept within <paramref name="min"/> and <paramref name="max"/>.
    /// </summary>
    static float HalfStep(float v, float min, float max) => Math.Clamp(MathF.Round(v * 2) / 2, min, max);

    /// <summary>
    /// The optional rows, off by default and in neither the all Faithful nor the all Meitou switch: the follow camera offset and item rotation
    /// (after ErasmianFolly's Camera Tweaks and GetRotatedIdiot mods) plus backpack looting and hidden hats.
    /// </summary>
    void AddOptionalRows(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Follow camera offset",
            "Raises and optionally offsets the follow camera for an eye-level or over-the-shoulder view instead of vanilla's fixed height. Does not "
                + "affect free or unlocked cameras. From ErasmianFolly's Camera Tweaks.",
            Toggle: new("Follow camera offset", () => menu.Config.FollowCameraOffset, v => menu.Config.FollowCameraOffset = v)));
        if (menu.Config.FollowCameraOffset) AddFollowCameraRows(result);

        result.Add(new("Loot into backpack",
            "Puts picked-up and looted items straight into the character's backpack before using inventory slots. In vanilla this only happens "
                + "while the bag window is open.",
            Toggle: new("Loot into backpack", () => menu.WorldConfig.TakeIntoBackpack,
                v => menu.SetWorldSwitch(WorldSwitch.TakeIntoBackpack, v), OnOff: true)));

        result.Add(new("Item rotation",
            "Lets the Rotate item key (middle mouse by default) rotate held or hovered inventory items 90 degrees to fit your grid. Equipped items "
                + "cannot be rotated. From ErasmianFolly's GetRotatedIdiot.",
            Toggle: new("Item rotation", () => menu.WorldConfig.RotateItems, v => menu.SetWorldSwitch(WorldSwitch.RotateItems, v))));
        result.Add(BuildMoveLimitRow());
        AddHideHatsRows(result);
        result.Add(new("Dye all colourable player gear",
            "Off uses vanilla dye rules. Per item lets you toggle dye on extra colourable player gear. On dyes it by default. Use the drop button "
                + "under the eye icon to override individual items.",
            Choice: new(() => ["Off", "Per item", "On"], DyeMode, SetDyeMode)));
        result.Add(new("Debug menu",
            "Enables the F10 (Ctrl+F10 on macOS) debug menu shortcut for developer tools and world fixes. On by default.",
            Toggle: new("Debug menu", () => menu.Config.DebugMenuEnabled, v =>
            {
                menu.Config.DebugMenuEnabled = v;
                menu.DebugMenuChanged?.Invoke(v);
            }, OnOff: true)));
    }

    /// <summary>
    /// The player's own translation service rows (docs/replication.md "Chat translation", docs/formats/localisation.md "Machine translation"):
    /// the service, with a link to its setup guide, and while one is chosen the game text switch, the language, its address and key, the daily
    /// limit for a billed service, and for Azure its region. Each change starts the translation again.
    /// </summary>
    void AddMachineTranslationRows(List<SettingsMenu.Entry> result)
    {
        var config = menu.Config;
        var kind = TranslatorSettings.KindOf(config.MachineTranslation);
        result.Add(new("My translation service", MachineTranslationHint(kind), Help: MachineTranslationSetup.GuideUrl(Loc.Language.Code),
            Choice: new(() => ["Off", "LibreTranslate", "Google", "Azure"], () => Math.Max(0, Array.IndexOf(MachineTranslationSetup.Kinds, kind)),
                i => SetMachineTranslation(() => config.MachineTranslation = TranslatorSettings.NameOf(MachineTranslationSetup.Kinds[i])))));
        if (kind == TranslatorKind.Off) return;

        if (MachineTranslationSetup.StoppedNote() is { Length: > 0 } stopped)
            result.Add(new("Translation stopped", stopped, Depth: 1, Danger: true));

        result.Add(new("Also translate game text", "Also translates untranslated UI text, item names, descriptions and dialogue - handy for "
            + "untranslated mods. Original text shows until the translation arrives, and this sends much more text than chat.",
            Toggle: new("Also translate game text", () => config.MachineTranslationGameText,
                v => SetMachineTranslation(() => config.MachineTranslationGameText = v), OnOff: true), Depth: 1));
        result.Add(new("Translate into", "Target language for translations. Text already in this language is left alone.",
            Choice: new(MachineTranslationSetup.LanguageNames,
                () => Math.Max(0, Array.IndexOf(MachineTranslationSetup.Languages, config.MachineTranslationLanguage)),
                i => SetMachineTranslation(() => config.MachineTranslationLanguage = MachineTranslationSetup.Languages[i])), Depth: 1));
        result.Add(new("Translation service address", MachineTranslationAddressHint(kind),
            Text: new("machine-translation-url", () => config.MachineTranslationUrl,
                v => SetMachineTranslation(() => config.MachineTranslationUrl = v.Trim()), 200), Depth: 1));
        result.Add(new("Translation service key",
            "API key for your translation service. Required for Google and Azure, optional for LibreTranslate. Stored only in Meitou's local "
                + "settings file.",
            Text: new("machine-translation-key", () => config.MachineTranslationKey,
                v => SetMachineTranslation(() => config.MachineTranslationKey = v.Trim()), 200, Secret: true), Depth: 1));
        if (MachineTranslationSetup.Billed(kind))
        {
            result.Add(new("Daily character limit", "Maximum characters sent to the translation service per day (UTC) across all languages. Once "
                + "reached, text stays untranslated until the next day. Google's free tier covers 500,000 characters a month.",
                Choice: new(DailyLimitNames, () => DailyLimitIndex(config.MachineTranslationDailyChars),
                    i => SetMachineTranslation(() => config.MachineTranslationDailyChars = MachineTranslationSetup.DailyLimits[i])), Depth: 1));
        }

        if (kind != TranslatorKind.Azure) return;

        result.Add(new("Azure region", "Region of your Azure Translator resource, such as westeurope. Leave empty for a global resource.",
            Text: new("machine-translation-region", () => config.MachineTranslationRegion,
                v => SetMachineTranslation(() => config.MachineTranslationRegion = v.Trim()), 40), Depth: 1));
    }

    /// <summary>
    /// The daily limit choice's options: each limit in characters, then no limit.
    /// </summary>
    static IReadOnlyList<string> DailyLimitNames() =>
        [.. MachineTranslationSetup.DailyLimits.Select(n => n > 0 ? n.ToString("N0", CultureInfo.InvariantCulture) : Loc.Tr("No limit"))];

    /// <summary>
    /// The daily limit choice's option for <paramref name="chars"/>: the largest offered limit not over it (no limit for 0).
    /// </summary>
    internal static int DailyLimitIndex(int chars)
    {
        var limits = MachineTranslationSetup.DailyLimits;
        if (chars <= 0) return Array.IndexOf(limits, 0);

        int best = 0;
        for (int i = 0; i < limits.Length; i++)
        {
            if (limits[i] > 0 && limits[i] <= chars) best = i;
        }

        return best;
    }

    /// <summary>
    /// Changes a machine translation setting with <paramref name="change"/> and starts the translation again.
    /// </summary>
    void SetMachineTranslation(Action change)
    {
        change();
        MachineTranslationSetup.Apply(menu.Config);
    }

    /// <summary>
    /// The machine translation row's hint: what it does and, while it runs, what it has sent and its last error.
    /// </summary>
    static string MachineTranslationHint(TranslatorKind kind)
    {
        string hint = Loc.Tr("Translates multiplayer chat using your own translation service when a server doesn't translate chat (or overrides the "
            + "server's translation for you). Google and Azure need an API key and may charge per character, while LibreTranslate is free to "
            + "self-host. Click How to set it up for a guide.");
        if (kind == TranslatorKind.Google) hint += " " + Loc.Tr("Translations by Google Translate.");
        if (MachineTranslationSetup.Chat is null) return hint;

        hint += " " + Loc.Tr("{1} characters sent.", MachineTranslationSetup.CharactersSent);
        if (MachineTranslationSetup.Allowance is { PerDay: > 0 } allowance)
            hint += " " + Loc.Tr("{1} of {2} characters sent today.", allowance.UsedToday, allowance.PerDay);
        if (MachineTranslationSetup.LimitReached)
            hint += " " + Loc.Tr("The daily limit is reached: texts show as they are until the next day (UTC).");
        return MachineTranslationSetup.LastError is { } error ? hint + " " + Loc.Tr("Last error: {1}", error) : hint;
    }

    /// <summary>
    /// The address row's hint for <paramref name="kind"/>.
    /// </summary>
    static string MachineTranslationAddressHint(TranslatorKind kind) => kind == TranslatorKind.LibreTranslate
        ? Loc.Tr("URL of your LibreTranslate server. Leave empty to use one running on this PC ({1}).", "http://localhost:5000")
        : Loc.Tr("Custom endpoint URL for the translation service. Leave empty to use the default.");

    /// <summary>
    /// Existing enabled configurations retain automatic dye on player gear.
    /// </summary>
    int DyeMode() => (int)menu.Config.LocalGearDyeMode();

    /// <summary>
    /// Changes the default for extra player gear without altering saved item choices.
    /// </summary>
    void SetDyeMode(int mode)
    {
        menu.Config.DyeGearPerItem = mode == 1;
        menu.Config.DyeAllPlayerGear = mode == 2;
        if (!menu.Player.PlaysOnServer) Data.Gameplay.ItemColours.ApplyMode((Data.Gameplay.GearDyeMode)mode);
    }

    /// <summary>
    /// The Hide hats choice and, while it is on, its row for the other factions' characters.
    /// </summary>
    void AddHideHatsRows(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Hide hats",
            "Hides hats and helmets on your characters while keeping their stats and protection. Choose Portraits only, On (everywhere), or Off "
                + "(vanilla).",
            Choice: new(() => ["Off", "Portraits only", "On"], () => (int)menu.Config.HideHats, i => menu.Config.HideHats = (HideHats)i)));
        if (menu.Config.HideHats != HideHats.On) return;

        result.Add(new("Hide other factions' hats",
            "Also hides hats and helmets on characters from other factions.",
            Toggle: new("Hide other factions' hats", () => menu.Config.HideHatsOfOthers, v => menu.Config.HideHatsOfOthers = v, OnOff: true),
            Depth: 1));
    }

    /// <summary>
    /// The follow camera offset's own rows: the head lock, the height and the side.
    /// </summary>
    void AddFollowCameraRows(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Follow camera head lock",
            "Tracks the character's head height as they crouch, sit or lie down. Overrides the height slider when on.",
            Toggle: new("Follow camera head lock", () => menu.Config.FollowCameraHeadLock, v => menu.Config.FollowCameraHeadLock = v, OnOff: true),
            Depth: 1));
        result.Add(new(FollowRaiseSlider.Label, "How far above vanilla's focus point the follow camera looks. 0 is vanilla height, around 17 is "
            + "head height.",
            Slider: FollowRaiseSlider, Depth: 1));
        result.Add(new(FollowSideSlider.Label,
            "Shifts the follow camera sideways. Positive values put the character to the left (over the right shoulder), negative to the right. "
                + "Less noticeable when zoomed out.",
            Slider: FollowSideSlider, Depth: 1));
    }

    /// <summary>
    /// The Camera stays near your squads row (<see cref="UserConfig.CameraLeash"/>): shown on, greyed and tagged while the server holds this
    /// player's camera (<see cref="ClientSession.LeashForced"/>), the player's own choice kept for other games.
    /// </summary>
    SettingsMenu.Entry CameraLeashRow()
    {
        const string label = "Camera stays near your squads";
        var row = new SettingsMenu.Entry(label,
            "Keeps the camera (including free camera) within 2250 units of your nearest character, like vanilla. Turn off to fly anywhere on the "
                + "map.",
            Toggle: new(label, () => menu.Config.CameraLeash, v => menu.Config.CameraLeash = v, OnOff: true));
        if (!menu.Player.Session.LeashForced) return row;

        return HostRuledRows.Locked(row, HostRuledRows.Tag) with { Toggle = new(label, () => true, _ => { }, OnOff: true) };
    }

    /// <summary>
    /// The Limit building move distance row (<see cref="UserConfig.LimitBuildMoveDistance"/>): shown on, greyed and tagged while the server plays
    /// by the limit (<see cref="PlayerInterface.ServerLimitsBuildMoves"/>), the player's own choice kept for other games.
    /// </summary>
    SettingsMenu.Entry BuildMoveLimitRow()
    {
        const string label = "Limit building move distance";
        if (menu.Player.ServerLimitsBuildMoves)
        {
            return new(label, "This server caps how far you can shift a building with the move gizmo in build mode to half its size.",
                Toggle: new(label, () => true, _ => { }, OnOff: true), Locked: true, Tag: HostRuledRows.StartTag(menu.Player));
        }

        return new(label,
            "Caps how far you can shift a building with the move gizmo in build mode to half its size. Turn off to move buildings freely.",
            Toggle: new(label, () => menu.Config.LimitBuildMoveDistance, SetLimitBuildMoveDistance, OnOff: true));
    }

    /// <summary>
    /// The Limit building move distance switch, into the config and the player interface.
    /// </summary>
    void SetLimitBuildMoveDistance(bool on) => menu.Player.LimitBuildMoveDistance = menu.Config.LimitBuildMoveDistance = on;

    /// <summary>
    /// Restores the local optional rows. Item rotation resets with the other world switches.
    /// </summary>
    internal void ResetOptional()
    {
        SetLimitBuildMoveDistance(true);
        (menu.Config.FollowCameraOffset, menu.Config.FollowCameraHeadLock) = (false, false);
        (menu.Config.FollowCameraRaise, menu.Config.FollowCameraSide) = (FollowFocus.DefaultRaise, 0);
        (menu.Config.HideHats, menu.Config.HideHatsOfOthers) = (HideHats.Off, false);
        SetDyeMode(0);
        menu.Config.DebugMenuEnabled = true;
        menu.DebugMenuChanged?.Invoke(true);
    }

    /// <summary>
    /// The scene rows: splash screens, mod loading screens, the sky flights and the texture keeping.
    /// </summary>
    void AddSceneRows(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Splash screens",
            "Faithful plays the startup logo screens in Faithful UI (press any key or click to skip). Meitou jumps straight to the main menu once "
                + "loaded.",
            Toggle: new("Splash screens", () => !menu.Config.SplashScreens, v => menu.Config.SplashScreens = !v, Remaster: true)));
        result.Add(new("Mod loading screens",
            "Faithful shows only vanilla loading screens and uses the last mod's tips.txt. Meitou also shows modded loading screens and merges tips "
                + "from all enabled mods.",
            Toggle: new("Mod loading screens", () => menu.Config.ModLoadingScreens, v => menu.Config.ModLoadingScreens = v, Remaster: true)));
        result.Add(new("Main menu scene transitions", "Smooth sky-flight camera transition to and from the Meitou main menu.",
            Toggle: new("Main menu scene transitions", () => menu.Config.MainMenuTransitions, v => menu.Config.MainMenuTransitions = v)));
        result.Add(new(_mainMenuTransitionSpeed.Label, "Controls how fast the camera flies to and from the main menu.",
            Slider: _mainMenuTransitionSpeed));
        result.Add(new("In-game scene transitions", "Smooth sky-flight camera transition when loading saves or starting a new game in Meitou UI.",
            Toggle: new("In-game scene transitions", () => menu.Config.InGameTransitions, v => menu.Config.InGameTransitions = v)));
        result.Add(new(_inGameTransitionSpeed.Label, "Controls how fast the camera flies during in-game save loads.", Slider: _inGameTransitionSpeed));
        result.Add(new("Character flights",
            "Double-clicking a distant squad member (or double-tapping their number key) smoothly flies the camera over in an arc instead of "
                + "cutting.",
            Toggle: new("Character flights", () => menu.Config.CharacterFlights, v => menu.Config.CharacterFlights = v)));
        result.Add(new("Keep textures at characters",
            "Keeps meshes and textures loaded around every active squad member, not just the camera, so jumping to them looks sharp right away. "
                + "Uses more VRAM.",
            Toggle: new("Keep textures at characters", () => menu.Config.KeepTexturesAtCharacters,
                v => menu.Config.KeepTexturesAtCharacters = v)));
        if (menu.Config.KeepTexturesAtCharacters)
        {
            result.Add(new("Keep textures at all squads",
                "Also keeps meshes and textures loaded around your other squads, not just the active squad bar. Uses even more VRAM.",
                Toggle: new("Keep textures at all squads", () => menu.Config.KeepTexturesAtAllSquads,
                    v => menu.Config.KeepTexturesAtAllSquads = v)));
        }

        result.Add(new(_characterFlightTime.Label, "How many seconds a character camera flight takes, including each hop of the squad tour (numpad "
            + "/).",
            Slider: _characterFlightTime));
        result.Add(new("Instant replay",
            "Keeps a rolling replay buffer in memory while you play so Photo mode can rewind and save clips at any time.",
            Toggle: new("Instant replay", () => menu.Config.InstantReplay, v => menu.Config.InstantReplay = v)));
        if (menu.Config.InstantReplay)
        {
            result.Add(new(_instantReplayLength.Label, "How many game seconds are kept in the rolling instant-replay buffer.",
                Slider: _instantReplayLength, Depth: 1));
        }

        AddCacheRows(result);
    }

    /// <summary>
    /// Cache actions have their own confirmation and leave installed mods and subscriptions alone.
    /// </summary>
    void AddCacheRows(List<SettingsMenu.Entry> result)
    {
        const string question = "Delete cached multiplayer mods? Installed mods and Steam subscriptions will be kept.";
        result.Add(new("Multiplayer mod cache", question, Run: () =>
        {
            menu.PendingAction = ClearModCache;
            menu.ConfirmTitle = "Clear cached files?";
            menu.Confirmation = Loc.Tr(question);
            menu.Focus = -1;
        }, RunLabel: "Clear cache"));

        foreach (var action in menu.Values.Actions)
        {
            result.Add(new(action.Label, "Deletes cached billboard images. They will be rebuilt automatically when needed.", Run: () =>
            {
                menu.PendingAction = action.Run;
                menu.ConfirmTitle = "Clear cached files?";
                menu.Confirmation = action.Question();
                menu.Focus = -1;
            }, RunLabel: "Clear cache"));
        }
    }

    /// <summary>
    /// Never remove files that are still streaming into the current session.
    /// </summary>
    string ClearModCache()
    {
        if (ModList.SessionMods.Count > 0) return Loc.Tr("Restart the game before clearing mods in use.");

        try
        {
            var removal = MultiplayerCache.ClearAsync();
            _ = ReportRemoval(removal);
            return Loc.Tr("Mod cache cleared.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }
    }

    /// <summary>
    /// Report a locked file even if the cache directory was already detached.
    /// </summary>
    async Task ReportRemoval(Task removal)
    {
        try
        {
            await removal;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            menu.Notice = e.Message;
        }
    }
}
