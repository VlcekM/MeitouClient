using System.Globalization;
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
        result.Add(new("UI style", "Choose original Kenshi skins or Meitou materials.",
            Choice: new(() => ["Faithful", "Meitou"], () => (int)menu.Player.UiMode, i => menu.Player.SetUiMode((UiMode)i))));
        if (menu.Player.UiMode == UiMode.Meitou) AddMeitouHudRows(result);
        else
        {
            result.Add(new("Map pins",
                "Show map pin filters and Shift-click to place pins in singleplayer. Both are always available in multiplayer.",
                Toggle: new("Map pins", () => menu.Config.SingleplayerMapPins,
                    v => menu.Player.WorldMap.SingleplayerMapPins = menu.Config.SingleplayerMapPins = v, OnOff: true)));
        }

        result.Add(new("Main menu style", "Choose the original Kenshi title screen or the Meitou main menu over a live world scene, whatever the UI style.",
            Choice: new(() => ["Faithful", "Meitou"], () => menu.Config.MeitouMainMenu ? 1 : 0, i => menu.Player.MeitouMainMenu = menu.Config.MeitouMainMenu = i == 1)));
        if (menu.Player.MeitouMainMenu)
        {
            result.Add(new("Main menu scene", "Show Okran's Pride or the region where you last played in singleplayer or multiplayer. "
                + "This does not change what Continue loads.",
                Choice: new(() => ["Default", "Where you left off"], () => menu.Config.MainMenuSceneFromSave ? 1 : 0,
                    i => menu.Config.MainMenuSceneFromSave = i == 1)));
        }
        result.Add(new("Speed units", "The unit of the run speed in the character's information panel, and with it of weapon ranges, "
            + "bolt speeds and wind speeds: yards, ft/s and mph, or metres, m/s and km/h (the game: mph, the weapons metric).",
            Choice: new(() => ["mph", "km/h"], () => (int)menu.Config.SpeedUnit, i => menu.Player.SpeedUnit = menu.Config.SpeedUnit = (SpeedUnit)i)));
        result.Add(new("Damage floaters", "Numbers that float over a character when a blow lands, with the damage armour stopped in brackets. "
            + "Simple shows the total, Full one number per damage type and the part hit.",
            Choice: new(() => ["Off", "Simple info", "Full info"], () => (int)menu.Config.Floaters,
                i => menu.Player.Floaters = menu.Config.Floaters = (FloaterMode)i)));
        result.Add(new("Unavailable menu rows",
            "Greyed: a menu row your selection can't do now, such as First Aid without a medkit, is greyed; Shift-click it to "
            + "set up the job anyway. Faithful: every row as in the game.",
            Choice: new(() => ["Faithful", "Greyed"], () => menu.Config.GreyUnavailableVerbs ? 1 : 0,
                i => menu.Player.GreyUnavailableVerbs = menu.Config.GreyUnavailableVerbs = i == 1)));
        result.Add(new("Font size", "Points added to every interface font's default height (the game: 3).",
            Slider: new("Font size", UserConfig.MinFontSize, UserConfig.MaxFontSize, () => menu.Config.FontSize ?? KenshiFontSize.DefaultSetting,
                v => SetFontSize(v), "0", Faithful: KenshiFontSize.DefaultSetting)));
        result.Add(new("Interface scale", "The size of the whole interface: text, buttons and windows (100%: as the window's height makes it).",
            Slider: new("Interface scale", UserConfig.MinInterfaceScale, UserConfig.MaxInterfaceScale, () => menu.Config.InterfaceScale,
                SetInterfaceScale, "0.00", Text: v => $"{v * 100:0}%", Faithful: 1, Scale: 100, Step: 0.05f)));
        result.Add(new("No animations",
            "Windows, menus and the HUD open and close without sliding or fading, hover glows and bars change at once, lists scroll without "
            + "easing and alert pulses hold steady.",
            Toggle: new("No animations", () => menu.Config.NoAnimations, v => menu.Player.NoAnimations = menu.Config.NoAnimations = v, OnOff: true)));
        result.Add(new("Settings window opacity", "How opaque the in-game settings window is (lower to see the world behind it while adjusting settings).",
            Slider: menu.Window.OpacitySlider));
        result.Add(new("Show names",
            "The name over each of your characters (the game's Show names option). Off, only the stealth and light icons stay.",
            Toggle: new("Show names", () => menu.Config.ShowNames, v => menu.Player.ShowNames = menu.Config.ShowNames = v, OnOff: true)));
        if (menu.Config.ShowNames)
        {
            result.Add(new(PlayerTagRangeSlider.Label,
                "How far horizontally from your characters other players' overhead name tags show in multiplayer. Off hides them.",
                Slider: PlayerTagRangeSlider, Depth: 1));
            result.Add(new(PlayerTagDotsSlider.Label,
                "Replace overlapping overhead player name tags with small faction dots in multiplayer when more than this many player characters "
                + "are on screen. Always uses dots at any count; Off never uses dots.",
                Slider: PlayerTagDotsSlider, Depth: 1));
        }
        result.Add(new("Show mod information",
            "The mods an item or building comes from, shown at the bottom of the item tooltip and the building description.",
            Toggle: new("Show mod information", () => menu.Config.ShowModInformation,
                v => menu.Player.ShowModInformation = menu.Config.ShowModInformation = v, OnOff: true)));
        result.Add(new("Item comparison",
            "When hovering an unequipped item, show the matching equipped item on its right. Holding Shift also shows it while this is off.",
            Toggle: new("Item comparison", () => menu.Config.ItemComparison,
                v => menu.Player.ItemComparison = menu.Config.ItemComparison = v, OnOff: true)));
        if (menu.Config.ItemComparison)
        {
            result.Add(new("Comparison deltas",
                "On the hovered item's tooltip, show the signed difference on each shared number row.",
                Toggle: new("Comparison deltas", () => menu.Config.ItemComparisonDeltas,
                    v => menu.Player.ItemComparisonDeltas = menu.Config.ItemComparisonDeltas = v, OnOff: true),
                Depth: 1));
        }
        result.Add(new("Highlight idle portraits",
            "Highlights a squad member's portrait when the character is idle with no active task.",
            Toggle: new("Highlight idle portraits", () => menu.Config.HighlightIdlePortraits,
                v => menu.Player.PortraitBar.HighlightIdlePortraits = menu.Config.HighlightIdlePortraits = v, OnOff: true)));
        result.Add(new("Show movement marker", "The green marker where a move order sends your characters (the game: on).",
            Toggle: new("Show movement marker", () => menu.Config.MovementMarker != false,
                v => menu.Player.MovementMarker = (menu.Config.MovementMarker = v) == true, OnOff: true)));
        result.Add(new("Show rotation marker", "The green marker on the camera's pivot while you turn it (the game: on).",
            Toggle: new("Show rotation marker", () => menu.Config.RotationMarker != false,
                v => menu.Player.RotationMarker = (menu.Config.RotationMarker = v) == true, OnOff: true)));
        result.Add(new("Show town limits",
            "Draws town limits as a white circle with a fading wall in build mode and when hovering the town panel.",
            Toggle: new("Show town limits", () => menu.Config.ShowTownLimits,
                v => menu.Player.ShowTownLimits = menu.Config.ShowTownLimits = v, OnOff: true)));
        result.Add(new("Censorship", "Swaps a few strong words in the dialogue for milder ones (the game's censorship option).",
            Toggle: new("Censorship", () => menu.Config.Censorship, v => menu.Config.Censorship = v, OnOff: true)));
        result.Add(new("Discord Rich Presence", "Share your region, combat, day and squad or player count on Discord.",
            Toggle: new("Discord Rich Presence", () => menu.Config.DiscordPresence, v => menu.Config.DiscordPresence = v, OnOff: true)));
        result.Add(new("Feedback button",
            "The FEEDBACK button during play (movable in HUD layout edit). Off, it still shows on the title screen and in the Esc menu.",
            Toggle: new("Feedback button", () => menu.Config.FeedbackButton, v =>
            {
                menu.Player.FeedbackButtonInPlay = menu.Config.FeedbackButton = v;
                if (menu.Config.HudLayout?.Docks.TryGetValue(Ui.Hud.HudLayoutConfig.FeedbackButtonId, out var cfgDock) == true)
                    cfgDock.Visible = v;
                if (menu.Player.HudComposer?.Layout.Docks.TryGetValue(Ui.Hud.HudLayoutConfig.FeedbackButtonId, out var liveDock) == true)
                    liveDock.Visible = v;
            }, OnOff: true)));
        result.Add(new("Admin help button", "Show the Admin help button in multiplayer.",
            Toggle: new("Admin help button", () => menu.Config.AdminHelpButton,
                v => menu.Player.AdminHelpButtonInPlay = menu.Config.AdminHelpButton = v, OnOff: true)));
        result.Add(new("Check my feedback for activity",
            "On the main menu, check your submitted GitHub feedback issues for new comments or status changes.",
            Toggle: new("Check my feedback for activity", () => menu.Config.FeedbackCheckActivity,
                v => menu.Player.FeedbackCheckActivity = menu.Config.FeedbackCheckActivity = v, OnOff: true)));
        result.Add(new("Chat pings",
            "A multiplayer chat message with @ and your name plays a sound and flashes the chat. Off, only an admin's still does.",
            Toggle: new("Chat pings", () => menu.Config.ChatPings, v => menu.Player.Chat.Pings.Enabled = menu.Config.ChatPings = v, OnOff: true)));
        result.Add(new("Translate my chat messages",
            "On a server that translates chat, your messages may be sent to its translation service so players of other languages can read them. "
            + "Off, they are never sent and others read them as you wrote them.",
            Toggle: new("Translate my chat messages", () => menu.Config.ChatTranslateMine, v =>
            {
                menu.Config.ChatTranslateMine = v;
                Multiplayer.ChatTranslationChoices.Use(menu.Config);
            }, OnOff: true)));
        result.Add(new("Show chat translations",
            "On a server that translates chat, other players' messages in another language are shown translated into the game's language. "
            + "Point at the sender's name to read the original.",
            Toggle: new("Show chat translations", () => menu.Config.ChatShowTranslations, v =>
            {
                menu.Config.ChatShowTranslations = v;
                Multiplayer.ChatTranslationChoices.Use(menu.Config);
            }, OnOff: true)));
        AddMachineTranslationRows(result);
        result.Add(new("Low video memory warning",
            "The warning at the top left when video memory runs low. Off, the game still lowers the draw distances to fit, without telling you.",
            Toggle: new("Low video memory warning", () => menu.Config.MemoryWarning,
                v => menu.Player.MemoryWarning.Enabled = menu.Config.MemoryWarning = v, OnOff: true)));
        result.Add(new("Hardware mouse",
            "Use the Windows cursor instead of the game's drawn pointer (no hover pointers unless Enhanced hardware mouse is on).",
            Toggle: new("Hardware mouse", () => menu.Config.HardwareMouse, v => menu.Config.HardwareMouse = v)));
        if (menu.Config.HardwareMouse)
        {
            result.Add(new("Enhanced hardware mouse",
                "The icon of what a right click would do beside the Windows cursor (none for a walk), and the hand over buttons and targets.",
                Toggle: new("Enhanced hardware mouse", () => menu.Config.EnhancedHardwareMouse, v => menu.Config.EnhancedHardwareMouse = v,
                    OnOff: true),
                Depth: 1));
        }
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
            result.Add(new("Theme", "Colour and material theme for the native Meitou HUD.",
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
        result.Add(new("HUD layout", "Choose a built-in dock layout preset for the native Meitou HUD.",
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

        result.Add(new("Edit HUD layout", "Drag, snap, scale, and toggle individual HUD docks directly over the world.",
            Run: () =>
            {
                if (composer is null) return;
                menu.Visible = false;
                composer.OpenEditMode(() => menu.Visible = true);
            },
            Depth: 1));

        result.Add(new("Copy HUD layout code", "Copies a compact MH1 share code of your current HUD dock layout to the clipboard.",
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

        result.Add(new("Paste HUD layout code", "Applies a copied MH1 HUD layout share code from the clipboard.",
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

        result.Add(new("Plate opacity", "Overall opacity of the Meitou HUD rust plates.",
            Slider: new("Plate opacity", 0.50f, 1.00f, () => menu.Config.HudPlateOpacity,
                v => menu.Config.HudPlateOpacity = Math.Clamp(MathF.Round(v * 20f) / 20f, 0.50f, 1.00f),
                "0.00", Text: v => $"{v * 100:0}%", Meitou: 1.00f, Scale: 100, Step: 0.05f),
            Depth: 1));

        result.Add(new("Rust grain", "Intensity of the weathered rust texture blended onto HUD plates.",
            Slider: new("Rust grain", 0f, 0.90f, () => menu.Config.HudRustOpacity,
                v => menu.Config.HudRustOpacity = Math.Clamp(MathF.Round(v * 20f) / 20f, 0f, 0.90f),
                "0.00", Text: v => $"{v * 100:0}%", Meitou: 0.65f, Scale: 100, Step: 0.05f),
            Depth: 1));

        result.Add(new("Dark inventory slots", "Uses darker recessed slot tiles in inventory and container windows.",
            Toggle: new("Dark inventory slots", () => menu.Config.HudDarkInventorySlots,
                v => menu.Config.HudDarkInventorySlots = v, OnOff: true),
            Depth: 1));

        result.Add(new("Item quality borders", "Colors item borders with a subtle inward glow based on weapon and armor quality.",
            Toggle: new("Item quality borders", () => menu.Config.HudItemQualityBorders,
                v => menu.Config.HudItemQualityBorders = v, OnOff: true),
            Depth: 1));

        result.Add(new("Effective stat values",
            "Shows final modified stat totals in the character inspector (matching original Kenshi) instead of base trained levels.",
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
        result.Add(new(CameraRotateSpeed.Label, "How fast the rotate and tilt keys and the mouse turn the camera (the game: 6).",
            Slider: CameraRotateSpeed));
        result.Add(new(CameraMoveSpeed.Label,
            "How fast the arrow keys and the screen edge pan the camera (the game: 500; faster the higher the camera).", Slider: CameraMoveSpeed));
        result.Add(new(CameraZoomSpeed.Label, "How fast the wheel and the zoom keys move the camera in and out (the game: 125).",
            Slider: CameraZoomSpeed));
        result.Add(new("Shift pan boost", "Holding Shift with the camera move keys pans the camera faster (the game has no such boost).",
            Toggle: new("Shift pan boost", () => menu.Config.ShiftPanBoost, SetShiftPanBoost, Remaster: true, OnOff: true)));
        if (menu.Config.ShiftPanBoost)
        {
            result.Add(new(ShiftPanMultiplier.Label, "The camera's pan speed while Shift is held, of its normal speed.", Slider: ShiftPanMultiplier,
                Depth: 1));
        }
        result.Add(new("Invert mouse X", "Reverses the camera's turn, for the mouse and the keys (the game: off).",
            Toggle: new("Invert mouse X", () => menu.Config.InvertX == true, v => { menu.Config.InvertX = v; menu.CameraChanged?.Invoke(); },
                OnOff: true)));
        result.Add(new("Invert mouse Y", "Reverses the camera's tilt, for the mouse and the keys (the game: on).",
            Toggle: new("Invert mouse Y", () => menu.Config.InvertY != false, v => { menu.Config.InvertY = v; menu.CameraChanged?.Invoke(); },
                OnOff: true)));
        result.Add(new("Swap mouse buttons", "Swap the left and right mouse buttons (the game: off; the game view follows, as in the original).",
            Toggle: new("Swap mouse buttons", () => menu.Config.SwapMouseButtons == true,
                v => KeyMap.SwapButtons = (menu.Config.SwapMouseButtons = v) == true, OnOff: true)));
        result.Add(new("Edge scrolling", "The camera moves when the pointer is at the edge of the screen.",
            Toggle: new("Edge scrolling", () => menu.Config.EdgeScroll != false, v => menu.Config.EdgeScroll = v)));
        result.Add(new("Camera smoothing",
            "The camera's turn and tilt ease in and out (the game: always on). Off: they follow the mouse and the keys at once.",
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
            "Volume of the biome music and the main theme.",
            "Volume of the weather and the world's ambience.",
            "Volume of footsteps.",
            "Volume of combat, building and other sound effects.",
            "Volume of the interface sounds.",
            "Volume of the voices.",
            "Volume of the working machines' hum and grinding: drills, wells, generators, wind generators, batteries, processors, stills, looms, "
            + "benches, ovens, lamps and miners (the game: 100%).",
            "Average minutes of silence between pieces of biome music.",
            "The most sounds heard at once: the loudest play, quieter ones wait silently and come back when they are loud enough. Lower it if big "
            + "fights stutter; All mixes every sound.",
            "How far away sounds are heard: 1x is the original, 4x hears fights, footsteps and machines four times as far. Higher values mix more "
            + "sounds at once.",
        ];
        if (OutputDeviceRow() is { } device) result.Add(device);
        for (int i = 0; i < AudioSliders.Length; i++)
            result.Add(new(AudioSliders[i].Label, hints[i], Slider: AudioSliders[i]));
        result.Add(new("Hear from",
            "Camera: you hear the world where the camera is. Character: you hear it where your first selected character stands (from the camera while "
            + "nobody is selected).",
            Toggle: new("Hear from", () => menu.Config.HearFromSelected, v => menu.Config.HearFromSelected = v,
                Text: () => menu.Config.HearFromSelected ? "Character" : "Camera")));
        result.Add(new("Mute corpse flies", "Silences the buzzing of the flies over corpses; the flies are still shown (the game: off).",
            Toggle: new("Mute corpse flies", () => menu.Config.MuteCorpseFlies, v => menu.Config.MuteCorpseFlies = v, OnOff: true)));
        result.Add(new("Quiet corpse flies", "The flies over corpses are heard only close to them, not from across the base (the game: off).",
            Toggle: new("Quiet corpse flies", () => menu.Config.QuietCorpseFlies, v => menu.Config.QuietCorpseFlies = v, OnOff: true)));
        if (menu.Config.QuietCorpseFlies)
        {
            result.Add(new(CorpseFlyRange.Label, "How far the corpse flies are heard, of the game's distance: lower to hear them less, higher for more.",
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

        result.Add(new("Voice mode", "Push to talk: transmit while the Push To Talk key is held. Voice activation: transmit automatically when you speak.",
            Toggle: new("Voice mode", () => menu.Config.VoiceActivation, v => menu.Config.VoiceActivation = v,
                Text: () => menu.Config.VoiceActivation ? "Voice activation" : "Push to talk"), Depth: 1));
        if (InputDeviceRow() is { } input) result.Add(input);
        if (VoiceOutputDeviceRow() is { } voiceOutput) result.Add(voiceOutput);
        result.Add(new(VoiceVolumeSlider.Label, "Playback volume of other players' proximity voice chat.", Slider: VoiceVolumeSlider, Depth: 1));
        result.Add(new(VoiceInteriorMuffleSlider.Label,
            "How much proximity voice chat is muffled across building walls (inside vs outside, or in different buildings). 0%: off.",
            Slider: VoiceInteriorMuffleSlider, Depth: 1));
        result.Add(new(VoiceMicGainSlider.Label, "Input gain applied to your microphone before transmitting.", Slider: VoiceMicGainSlider, Depth: 1));
        if (menu.Config.VoiceActivation)
        {
            result.Add(new(VoiceThresholdSlider.Label, "Minimum loudness needed to open the microphone in Voice activation mode.",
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
        return new("Input device", "The microphone used for multiplayer proximity voice chat. Automatic: the system's default input.",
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
            "Optional separate speakers or headphones for multiplayer proximity voice chat. Same as game: play through the main Output device.",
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
        return new("Output device", "The speakers or headphones the sound plays on. Automatic: the system's default output, followed when it changes.",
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
            "Size of the squads made from now on: townspeople, roaming squads and raids (the game: 1). Affects performance.",
            "How many squads roam and live in the wild (the game: 1). Affects performance.",
            "How many fighters a raid on your towns gathers (the game: 1).",
            "How often factions start raids on your towns (the game: 1).",
        ];
        for (int i = 0; i < GameplaySliders.Length; i++)
            result.Add(new(GameplaySliders[i].Label, hints[i], Slider: GameplaySliders[i]));
        result.Add(new("Town attacks frequency",
            "How long a faction waits between attacks on your towns by squads passing by (the game: Normal). Never stops them.",
            Choice: new(() => GameplaySettings.TownAttackLabels, () => (menu.WorldConfig.Gameplay ??= new()).TownAttacks,
                i => SetGameplay((menu.WorldConfig.Gameplay ?? new()) with { TownAttacks = i }))));
        result.Add(new("Dismemberment",
            "When a destroyed limb is cut off: Rare only by a single heavy blow, Frequent also when a wound worsens (the game: Rare).",
            Choice: new(() => GameplaySettings.DismembermentLabels, () => (int)(menu.WorldConfig.Gameplay ??= new()).Dismemberment,
                i => SetGameplay((menu.WorldConfig.Gameplay ?? new()) with { Dismemberment = (Simulation.Bodies.Dismemberment)i }))));
        result.Add(new("Auto save",
            "Saves the game on its own every few minutes of unpaused play, into three slots in turn (autosave0 to autosave2).",
            Toggle: new("Auto save", () => (menu.WorldConfig.Gameplay ??= new()).AutoSave,
                v => SetGameplay((menu.WorldConfig.Gameplay ?? new()) with { AutoSave = v }), OnOff: true)));
        result.Add(new(AutoSaveSlider.Label, "Minutes of unpaused play between autosaves (the game: 10).", Slider: AutoSaveSlider));
        result.Add(new("Fast zone hopping",
            "Keeps a larger area loaded round each of your characters, so switching between distant ones skips most of the loading (the game: off; "
            + "uses more memory).",
            Toggle: new("Fast zone hopping", () => (menu.WorldConfig.Gameplay ??= new()).FastZoneHopping,
                v => SetGameplay((menu.WorldConfig.Gameplay ?? new()) with { FastZoneHopping = v }), OnOff: true)));
        result.Add(new("Blood", "Shows blood pools, smears, splashes and weapon/clothing blood (seeded from settings.cfg; the game: on).",
            Toggle: new("Blood", () => menu.Config.Blood != false, v => menu.Config.Blood = v, OnOff: true)));
        result.Add(new("Tutorials", "Shows the tutorial hints as you play (the game: on).",
            Toggle: new("Tutorials", () => menu.Config.Tutorials != false, v => { menu.Config.Tutorials = v; menu.TutorialsChanged?.Invoke(v); },
                OnOff: true)));
        result.Add(new("Reset Tutorials", "Every tutorial can show again, the ones already seen included.", Run: () => menu.ResetTutorials?.Invoke(),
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
        result.Insert(0, menu.PageSidesEntry(result, "All fixes", "Every bug on this page as the game ships it, or every fix.", "fix"));
    }

    /// <summary>
    /// Fixes for the world, raids and buildings.
    /// </summary>
    void WorldFixes(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Raids as written",
            "Raid and campaign data that builds on a base campaign counts the base's squads and follow-up campaigns once. "
            + "The game counts them twice, so inherited squads come up more often and follow-up raids are about twice as likely.",
            Toggle: new("Raids as written", () => menu.WorldConfig.CampaignAncestorsOnce,
                v => menu.SetWorldSetting(nameof(UserConfig.CampaignAncestorsOnce), c => c.CampaignAncestorsOnce = v), Remaster: true, OnOff: true)));
        result.Add(new("Raids keep their progress",
            "A raid under way when you save goes on where it was when that save is loaded. "
            + "The game starts its current stage over at every load, so its waits and time limits begin again.",
            Toggle: new("Raids keep their progress", () => menu.WorldConfig.FixRaidClocks,
                v => menu.SetWorldSetting(nameof(UserConfig.FixRaidClocks), c => c.FixRaidClocks = v), Remaster: true, OnOff: true)));
        result.Add(new("Prisoners don't lead raids",
            "When a faction gathers a raid, a leader who is held prisoner is passed over and the next one who is free leads it. "
            + "In the game the prisoner leads it from the cage, so the raid appears around that cage, even inside your walls.",
            Toggle: new("Prisoners don't lead raids", () => menu.WorldConfig.FixCaptiveLeader,
                v => menu.SetWorldSwitch(WorldSwitch.CaptiveLeader, v), Remaster: true, OnOff: true)));
        result.Add(new("Guards stop passing bodies",
            "During arrests, guards only pick up prisoners if a cage is free and never take them from others in their faction. "
            + "This keeps guards from passing prisoners back and forth at a full jail. "
            + "Even if a player outpost overlaps their town, guards can jail wanted prisoners when they return instead of carrying them on patrol forever.",
            Toggle: new("Guards stop passing bodies", () => menu.WorldConfig.FixArrestLifts,
                v => menu.SetWorldSetting(nameof(UserConfig.FixArrestLifts), c => c.FixArrestLifts = v), Remaster: true, OnOff: true)));
        result.Add(new("Guards give up lost suspects",
            "A guard who loses sight of the character he was arresting gives up and goes back to his duties. "
            + "The game has him take the fight up again wherever the character is, so he can run straight to someone hiding out of sight.",
            Toggle: new("Guards give up lost suspects", () => menu.WorldConfig.FixArrestChases,
                v => menu.SetWorldSetting(nameof(UserConfig.FixArrestChases), c => c.FixArrestChases = v), Remaster: true, OnOff: true)));
        result.Add(new("Release outside locked jails",
            "When guards release you or someone pays your bail, you leave a locked jail outside its door to avoid a trespassing charge.",
            Toggle: new("Release outside locked jails", () => menu.WorldConfig.FixJailExit,
                v => menu.SetWorldSetting(nameof(UserConfig.FixJailExit), c => c.FixJailExit = v), Remaster: true, OnOff: true)));
        result.Add(new("Town guards protect resident shops",
            "Town guards defend non-hostile resident shops of another faction (such as Skeleton Doctors in Mongrel and United Cities), witness "
            + "crimes against them, answer their alarms, and neighbouring shops treat goods stolen from them as local. "
            + "In the game, guards ignore them and neighbouring shops fence their goods at 100% chance.",
            Toggle: new("Town guards protect resident shops", () => menu.WorldConfig.FixTownProtectsShops,
                v => menu.SetWorldSwitch(WorldSwitch.TownProtectsShops, v), Remaster: true, OnOff: true)));
        result.Add(new("Door break sound",
            "Doors and gates make their breaking sound when they are bashed or broken open. "
            + "The game never picks which breaking sound to play, so it plays none.",
            Toggle: new("Door break sound", () => menu.Config.FixDoorBreak, v => menu.Config.FixDoorBreak = v, Remaster: true, OnOff: true)));
        result.Add(new("Ambience after loading",
            "A biome whose sounds were not loaded yet starts its day or night ambience by the time of day. "
            + "The game plays the opposite one (night sounds by day) until the next biome or day change.",
            Toggle: new("Ambience after loading", () => menu.Config.FixAmbienceSuffix, v => menu.Config.FixAmbienceSuffix = v,
                Remaster: true, OnOff: true)));
        result.Add(new("Wind stops",
            "The wind's sound ends when the wind dies down. The game asks for a stop sound that does not exist, so once the wind has blown it never "
            + "goes quiet.",
            Toggle: new("Wind stops", () => menu.Config.FixWindStop, v => menu.Config.FixWindStop = v, Remaster: true, OnOff: true)));
        result.Add(new("Load button",
            "The load window's Load button works only once a save that can be read is selected. "
            + "The game keeps it live: with nothing selected a click does nothing, and an unreadable save fails to load.",
            Toggle: new("Load button", () => menu.Config.FixLoadButton,
                v => menu.Player.Frontend.FixLoadButton = menu.Config.FixLoadButton = v, Remaster: true, OnOff: true)));
        result.Add(new("Turret gunners turn",
            "A turret's gunner turns with the gun, facing where it aims. "
            + "In the game the gunner keeps facing the turret, so once the gun swings toward a target the gunner looks off to the side.",
            Toggle: new("Turret gunners turn", () => menu.WorldConfig.FixGunnerFacing,
                v => menu.SetWorldSetting(nameof(UserConfig.FixGunnerFacing), c => c.FixGunnerFacing = v), Remaster: true, OnOff: true)));
        result.Add(new("Weak punch reach",
            "Fighters with martial arts of 20 or less throw their weak punch from a normal punching distance. "
            + "The game's data gives it a negative reach, so they throw it only when nearly touching their target.",
            Toggle: new("Weak punch reach", () => menu.WorldConfig.FixPunchReach,
                v => menu.SetWorldSetting(nameof(UserConfig.FixPunchReach), c => c.FixPunchReach = v), Remaster: true, OnOff: true)));
        result.Add(new("Kick with an arm out",
            "Unarmed fighters whose only attacks need an arm that is out, such as a weak puncher with a broken left arm, kick instead. "
            + "The game finds no attack for them, so they stand facing their enemy and never strike.",
            Toggle: new("Kick with an arm out", () => menu.WorldConfig.FixArmOutKick,
                v => menu.SetWorldSetting(nameof(UserConfig.FixArmOutKick), c => c.FixArmOutKick = v), Remaster: true, OnOff: true)));
        result.Add(new("Shots into buildings",
            "Turrets and crossbowmen do not shoot at someone inside another building that they cannot see; a crossbowman walks closer instead. "
            + "In the game many buildings' walls only stop shots near the floor, so turrets outside keep hitting people indoors through the walls.",
            Toggle: new("Shots into buildings", () => menu.WorldConfig.FixIndoorShots,
                v => menu.SetWorldSetting(nameof(UserConfig.FixIndoorShots), c => c.FixIndoorShots = v), Remaster: true, OnOff: true)));
        result.Add(new("Gates stop shots",
            "A closed gate stops crossbow bolts and turret harpoons, so crossbowmen and turrets do not shoot through it; a crossbowman walks closer "
            + "instead. In the game shots pass through closed gates.",
            Toggle: new("Gates stop shots", () => menu.WorldConfig.FixGateShots,
                v => menu.SetWorldSetting(nameof(UserConfig.FixGateShots), c => c.FixGateShots = v), Remaster: true, OnOff: true)));
        result.Add(new("Swamp turtle attacks",
            "A swamp turtle butts and bites when it fights. "
            + "In the game it fights with a sword or club drawn for it, whose moves its body cannot play, so its blows land without any motion.",
            Toggle: new("Swamp turtle attacks", () => menu.WorldConfig.FixAnimalMoves,
                v => menu.SetWorldSetting(nameof(UserConfig.FixAnimalMoves), c => c.FixAnimalMoves = v), Remaster: true, OnOff: true)));
        result.Add(new("Turret fire is a crime",
            "Shooting a turret at someone who is not an enemy and not fighting is an assault, as attacking them in person is, and guards who see it "
            + "put a bounty on you. In the game turret fire is never a crime: the victim's faction only likes you less.",
            Toggle: new("Turret fire is a crime", () => menu.WorldConfig.FixTurretAssault,
                v => menu.SetWorldSetting(nameof(UserConfig.FixTurretAssault), c => c.FixTurretAssault = v), Remaster: true, OnOff: true)));
        result.Add(new("Bench facing",
            "A character on a bench with the table behind it sits facing away from the table. "
            + "The game mirrors the bench's look point through the middle of the world map, so the sitter faces an unrelated direction.",
            Toggle: new("Bench facing", () => menu.WorldConfig.FixBenchFacing,
                v => menu.SetWorldSwitch(WorldSwitch.BenchFacing, v), Remaster: true, OnOff: true)));
    }

    /// <summary>
    /// Bed, inventory and job fixes.
    /// </summary>
    void BedAndJobFixes(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Beds used as seats",
            "A character sleeping on furniture that works as a seat, such as Bed (job), lies along the mattress as in a real bed. "
            + "The game seats it on the furniture's middle, so it lies across the foot of the bed.",
            Toggle: new("Beds used as seats", () => menu.WorldConfig.FixSeatBeds,
                v => menu.SetWorldSwitch(WorldSwitch.SeatBeds, v), Remaster: true, OnOff: true)));
        result.Add(new("Sleepers lie along mod beds",
            "A character sleeping in a bed that a mod copied from the base Bed, such as Town Furniture Variety's, lies along the mattress as in the base bed. "
            + "The game lies it at the copy's middle, because the copy lost the base bed's sleeping spots, so it lies across the foot of the bed.",
            Toggle: new("Sleepers lie along mod beds", () => menu.WorldConfig.FixBedNodes,
                v => menu.SetWorldSwitch(WorldSwitch.BedNodes, v), Remaster: true, OnOff: true)));
        result.Add(new("Carried squad mates are put down",
            "Someone carrying a member of their own squad puts them down once they have come round and can walk. "
            + "In the game most squads never do, so a raid whose leader woke up on a shoulder waits outside your base without ever attacking.",
            Toggle: new("Carried squad mates are put down", () => menu.WorldConfig.FixWokenCarry,
                v => menu.SetWorldSwitch(WorldSwitch.WokenCarry, v), Remaster: true, OnOff: true)));
        result.Add(new("Kidnappers are fought",
            "Your characters fight raiders or slavers carrying one of your knocked-out characters away, once they see them. "
            + "In the game nobody reacts, so a raider can walk into your base and carry off a wounded character in front of everyone.",
            Toggle: new("Kidnappers are fought", () => menu.WorldConfig.FixKidnapRescue,
                v => menu.SetWorldSwitch(WorldSwitch.KidnapRescue, v), Remaster: true, OnOff: true)));
        result.Add(new("Followers fight back",
            "A character told to follow someone stops following and fights back when it is attacked itself. "
            + "In the game it keeps following and takes the hits until the one it follows is attacked.",
            Toggle: new("Followers fight back", () => menu.WorldConfig.FixFollowerDefence,
                v => menu.SetWorldSwitch(WorldSwitch.FollowerDefence, v), Remaster: true, OnOff: true)));
        result.Add(new("Prisoners hold still",
            "A wounded prisoner on a pole or in a cage keeps the pole's or cage's pose. "
            + "In the game it clutches its wounds there instead.",
            Toggle: new("Prisoners hold still", () => menu.WorldConfig.FixPrisonPose,
                v => menu.SetWorldSwitch(WorldSwitch.PrisonPose, v), Remaster: true, OnOff: true)));
        result.Add(new("Caged animals idle",
            "An animal in a cage or on a pole breathes, looks around and lies down when knocked out. "
            + "In the game it stands frozen there, since the cage's poses are for people only.",
            Toggle: new("Caged animals idle", () => menu.WorldConfig.FixCagedAnimals,
                v => menu.SetWorldSwitch(WorldSwitch.CagedAnimals, v), Remaster: true, OnOff: true)));
        result.Add(new("Walls inside buildings",
            "Seen into a building your characters are in, parts of other buildings that run through it are left out, such as the Hub's town wall "
            + "in the Shinobi Thieves tower. The game's world places them there and draws them inside the room.",
            Toggle: new("Walls inside buildings", () => menu.Config.FixPartsInBuildings, v => menu.Config.FixPartsInBuildings = v,
                Remaster: true, OnOff: true)));
        result.Add(new("Rain in open buildings",
            "Seen into a building with its roof hidden, no rain or ash falls over the open room. "
            + "The game leaves out only what falls inside it, so with the camera pulled back the rain in front still streaks across the room.",
            Toggle: new("Rain in open buildings", () => menu.Config.FixRainInBuildings, v => menu.Config.FixRainInBuildings = v,
                Remaster: true, OnOff: true)));
        result.Add(new("Ground in buried ruins",
            "The ash filling a half-buried Ash Dome ruin stays drawn while your characters are in it, and they are ordered onto it. "
            + "The game hides the ground inside the ruin, showing buried floors nobody can reach under characters that seem to walk on air.",
            Toggle: new("Ground in buried ruins", () => menu.Config.FixRuinGround, v => menu.Config.FixRuinGround = v,
                Remaster: true, OnOff: true)));
        result.Add(new("Bags in the inventory",
            "Guards searching for smuggled or stolen goods and bandits after food or loot also look inside bags carried in the inventory, and guards "
            + "confiscating stolen goods inside the worn backpack. The game misses those bags, so goods hidden in them are never found.",
            Toggle: new("Bags in the inventory", () => menu.WorldConfig.FixBagSearch,
                v => menu.SetWorldSwitch(WorldSwitch.BagSearch, v), Remaster: true, OnOff: true)));
        result.Add(new("Pick-up thefts from the owner",
            "Taking someone else's item from the floor of a building is a theft from the item's owner. "
            + "The game counts it as stolen from whoever owns the building you stand in, even when the item belongs to someone else.",
            Toggle: new("Pick-up thefts from the owner", () => menu.WorldConfig.FixPickUpTheft,
                v => menu.SetWorldSwitch(WorldSwitch.PickUpTheft, v), Remaster: true, OnOff: true)));
        result.Add(new("Builders name missing materials",
            "A builder told to build something it has no materials for says which materials are missing, such as Iron Plates. "
            + "The game always says it has no building materials, even when it carries Building Materials and the site wants something else.",
            Toggle: new("Builders name missing materials", () => menu.WorldConfig.FixMissingMaterials,
                v => menu.SetWorldSwitch(WorldSwitch.MissingMaterials, v), Remaster: true, OnOff: true)));
        result.Add(new("Builders fetch all they need",
            "A builder fetching materials from a storage takes all the building still needs of them that it has room for, and hands them over in one go. "
            + "The game takes two at a time, so a builder walks back and forth to the storage for every two Iron Plates or crops.",
            Toggle: new("Builders fetch all they need", () => menu.WorldConfig.FixFetchAll,
                v => menu.SetWorldSwitch(WorldSwitch.FetchAll, v), Remaster: true, OnOff: true)));
        result.Add(new("Builders keep what they fetch",
            "A builder keeps the materials it fetched while it helps build, even when someone else brought the last ones, "
            + "and a hauling job puts them away once the building is done. "
            + "A builder with no room for a material first takes resources to storage when Ditch items is on. "
            + "Without this, a hauling job above the building job puts the materials back as soon as the builder carries them, over and over, "
            + "and a builder with a full inventory does its other jobs until something makes room.",
            Toggle: new("Builders keep what they fetch", () => menu.WorldConfig.FixKeepMaterials,
                v => menu.SetWorldSwitch(WorldSwitch.KeepMaterials, v), Remaster: true, OnOff: true)));
        result.Add(new("Builders finish free upgrades",
            "Builders finish an upgrade that needs no more materials than the building already has, such as Hybrid Stone Mine II. "
            + "In the game such an upgrade waits for materials that never come, so it stays unfinished.",
            Toggle: new("Builders finish free upgrades", () => menu.WorldConfig.FixCoveredUpgrade,
                v => menu.SetWorldSwitch(WorldSwitch.CoveredUpgrade, v), Remaster: true, OnOff: true)));
        result.Add(new("Freed slaves stay free",
            "A slave you set free from a cage stops obeying its owner and is marked an escaped slave, so it can run off. "
            + "In the game it still obeys, and a farm slave walks straight back into its cage, which locks behind it.",
            Toggle: new("Freed slaves stay free", () => menu.WorldConfig.FixFreedSlaves,
                v => menu.SetWorldSwitch(WorldSwitch.FreedSlaves, v), Remaster: true, OnOff: true)));
        result.Add(new("Medics share out patients",
            "At most two NPC medics treat one wounded person at a time, so guards don't all crowd around one prisoner. "
            + "In the game a whole squad of guards can kneel around the same cage.",
            Toggle: new("Medics share out patients", () => menu.WorldConfig.FixMedicsPerPatient,
                v => menu.SetWorldSwitch(WorldSwitch.MedicsPerPatient, v), Remaster: true, OnOff: true)));
    }

    /// <summary>
    /// Character and squad behaviour fixes.
    /// </summary>
    void CharacterFixes(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Sleepers stay in bed",
            "Someone who went to bed sleeps through the night, also after you load a game, unless danger wakes them. "
            + "In the game a town leader with a throne gets up in the middle of the night to sit on it, and right away after a load.",
            Toggle: new("Sleepers stay in bed", () => menu.WorldConfig.FixSleepersStay,
                v => menu.SetWorldSwitch(WorldSwitch.SleepersStay, v), Remaster: true, OnOff: true)));
        result.Add(new("Repair beds for skeletons",
            "Rescuers take skeletons to a free repair bed if possible. Otherwise they use a regular bed.",
            Toggle: new("Repair beds for skeletons", () => menu.WorldConfig.FixRepairBeds,
                v => menu.SetWorldSwitch(WorldSwitch.RepairBeds, v), Remaster: true, OnOff: true)));
        result.Add(new("Reorder research freely",
            "You can drag research in the queue to a new place even when something queued needs research you have not queued. "
            + "Research still cannot move ahead of queued research it needs. In the game such a queue cannot be reordered at all.",
            Toggle: new("Reorder research freely", () => menu.WorldConfig.FixResearchOrder,
                v => menu.SetWorldSwitch(WorldSwitch.ResearchOrder, v), Remaster: true, OnOff: true)));
        result.Add(new("Animal bodyguards keep following",
            "An animal you set to bodyguard someone keeps following them when you turn its jobs off, as people do. "
            + "In the game it stops following until its jobs are turned back on.",
            Toggle: new("Animal bodyguards keep following", () => menu.WorldConfig.FixAnimalStayClose,
                v => menu.SetWorldSwitch(WorldSwitch.AnimalStayClose, v), Remaster: true, OnOff: true)));
        result.Add(new("Animals get out of bed to fight",
            "An animal lying in a bed gets out and fights back when it is attacked or an enemy is near, as people do. "
            + "In the game an animal put in a bed never gets out on its own, so it can be beaten without fighting back.",
            Toggle: new("Animals get out of bed to fight", () => menu.WorldConfig.FixAnimalBed,
                v => menu.SetWorldSwitch(WorldSwitch.AnimalBed, v), Remaster: true, OnOff: true)));
        result.Add(new("Squads relax with their leader",
            "When a squad's leader sits down for a drink in a bar, the rest of the squad takes seats there too. "
            + "In the game they stand around the seated leader until it gets up.",
            Toggle: new("Squads relax with their leader", () => menu.WorldConfig.FixRelaxWithLeader,
                v => menu.SetWorldSwitch(WorldSwitch.RelaxWithLeader, v), Remaster: true, OnOff: true)));
        result.Add(new("Talk past ambient speech",
            "You can talk to someone even while a bystander is speaking a line at them. "
            + "In the game, clicking Talk does nothing until the speaker finishes talking.",
            Toggle: new("Talk past ambient speech", () => menu.WorldConfig.FixTalkOverStarter,
                v => menu.SetWorldSwitch(WorldSwitch.TalkOverStarter, v), Remaster: true, OnOff: true)));
        result.Add(new("Hide robot replies from organics",
            "Hides player replies to robot-only lines when the talker is neither a robot nor fitted with a robot limb. "
            + "In the game, an organic talker whose squad includes a skeleton can say robot repair lines.",
            Toggle: new("Hide robot replies from organics", () => menu.WorldConfig.FixRobotReply,
                v => menu.SetWorldSwitch(WorldSwitch.RobotReply, v), Remaster: true, OnOff: true)));
        result.Add(new("Fogmen share prisoner poles",
            "Fogmen can use prisoner poles in any nest of their faction. Otherwise they may carry a captive back and forth between nests.",
            Toggle: new("Fogmen share prisoner poles", () => menu.WorldConfig.FixFogmenPoles,
                v => menu.SetWorldSwitch(WorldSwitch.FogmenPoles, v), Remaster: true, OnOff: true)));
        result.Add(new("Freed prisoners always thank you",
            "A prisoner you free right after talking to them thanks you, and joins you if they offer to. "
            + "In the game they stay silent while their last line is still showing, and stand where they were freed.",
            Toggle: new("Freed prisoners always thank you", () => menu.WorldConfig.FixFreedThanks,
                v => menu.SetWorldSwitch(WorldSwitch.FreedThanks, v), Remaster: true, OnOff: true)));
        result.Add(new("Regenerating squads keep survivors",
            "When a town or nest squad marked for regeneration still has living members, it keeps them and spawns only the missing ones. "
            + "In the game it deletes the survivors and rebuilds the whole squad from its template.",
            Toggle: new("Regenerating squads keep survivors", () => menu.WorldConfig.FixRegenerateMembersOnly,
                v => menu.SetWorldSwitch(WorldSwitch.RegenerateMembersOnly, v), Remaster: true, OnOff: true)));
        result.Add(new("Steady slave hunger",
            "Characters kept fed by the game, such as slaves at 100 hunger and prisoners at 200, stay at that level instead of dipping just below "
            + "it and bouncing back every tick. In the game a slave's status flickers between Starving and Hungry or Wounded.",
            Toggle: new("Steady slave hunger", () => menu.WorldConfig.FixHungerFloor,
                v => menu.SetWorldSwitch(WorldSwitch.HungerFloor, v), Remaster: true, OnOff: true)));
        result.Add(new("Shop restock clears all containers",
            "When a shop restocks, every stock container in the shop is cleared of non-unique items, including weapon cabinets and other "
            + "containers the shop's own stock lists never fill. In the game those containers are skipped, so items you sold into them stay forever.",
            Toggle: new("Shop restock clears all containers", () => menu.WorldConfig.FixShopRestockClear,
                v => menu.SetWorldSwitch(WorldSwitch.ShopRestockClear, v), Remaster: true, OnOff: true)));
        result.Add(new("Slavers pay for slaves",
            "A slaver can pay for every character you offer in the Selling Slaves window. "
            + "In the game the window checks the slaver's own money, and most slavers carry none, so nobody can be sold.",
            Toggle: new("Slavers pay for slaves", () => menu.WorldConfig.FixSlaveSale,
                v => menu.SetWorldSwitch(WorldSwitch.SlaveSale, v), Remaster: true, OnOff: true)));
        result.Add(new("Failed stealth KO provokes retaliation",
            "An awake, non-friendly NPC you fail to knock out with assassination treats you as a threat and fights back or flees. "
            + "In the game, neutral NPCs that do not report crimes ignore missed attempts until their speech triggers hostility.",
            Toggle: new("Failed stealth KO provokes retaliation", () => menu.WorldConfig.FixStealthKoRetaliation,
                v => menu.SetWorldSwitch(WorldSwitch.StealthKoRetaliation, v), Remaster: true, OnOff: true)));
        result.Add(new("Hive Queens can eat",
            "Robot races with a hunger rate, such as the Hive Queen, eat food and fetch it from storage. "
            + "When off, robot races never eat, so a captured or recruited Hive Queen starves.",
            Toggle: new("Hive Queens can eat", () => menu.WorldConfig.FixHungryRobotsEat,
                v => menu.SetWorldSwitch(WorldSwitch.HungryRobotsEat, v), Remaster: true, OnOff: true)));
        result.Add(new("Eat from a food store with a full bag",
            "A hungry character whose bag has no room for the food a store would hand over eats a bite from the store. "
            + "In the game the take needs room, so a bag filled with anything (ore, bars, crops) leaves the character idle and hungry.",
            Toggle: new("Eat from a food store with a full bag", () => menu.WorldConfig.FixFullBagStoreEat,
                v => menu.SetWorldSwitch(WorldSwitch.FullBagStoreEat, v), Remaster: true, OnOff: true)));
        result.Add(new("Prosthetic unarmed damage bonus",
            "Fitted prosthetics add their unarmed damage bonus to martial arts attacks. "
            + "In the game the stat is shown on the item tooltip but never applied.",
            Toggle: new("Prosthetic unarmed damage bonus", () => menu.WorldConfig.FixLimbUnarmedDamage,
                v => menu.SetWorldSwitch(WorldSwitch.LimbUnarmedDamage, v), Remaster: true, OnOff: true)));
        result.Add(new("Removing a prosthetic leg doesn't knock you out",
            "Taking off or swapping a prosthetic leg while standing drops the character straight into crawling instead of knocking them "
            + "unconscious for 3 seconds. In the game the 3-second knockout triggers playing dead near enemies, allowing repeated Toughness XP "
            + "without fighting.",
            Toggle: new("Removing a prosthetic leg doesn't knock you out", () => menu.WorldConfig.FixProstheticLegKo,
                v => menu.SetWorldSwitch(WorldSwitch.ProstheticLegKo, v), Remaster: true, OnOff: true)));
        result.Add(new("Player dogs play near their squad and obey Hold",
            "Your dogs run in short legs round the nearest squad mate when they play with a severed limb, and on Hold they leave limbs alone. "
            + "In the game they run off far with a limb, whatever their orders.",
            Toggle: new("Player dogs play near their squad and obey Hold", () => menu.WorldConfig.FixDogPlayLeash,
                v => menu.SetWorldSwitch(WorldSwitch.DogPlayLeash, v), Remaster: true, OnOff: true)));
        result.Add(new("Workers skip leftovers that don't fit",
            "At a full bench a worker whose pack has no room for a leftover ingredient leaves it there and takes the finished item instead, "
            + "so the work goes on. In the game the worker keeps going for the leftover and the bench stands still.",
            Toggle: new("Workers skip leftovers that don't fit", () => menu.WorldConfig.FixLeftoverSkip,
                v => menu.SetWorldSwitch(WorldSwitch.LeftoverSkip, v), Remaster: true, OnOff: true)));
        result.Add(new("Raids wait outside outer gates",
            "Raids and visits stop outside the nearest outer gate instead of picking inner partition gates, announcing from inside walls, "
            + "or activating inside sealed player bases. In the game, bases pick the last-built gate regardless of approach side, allow "
            + "announcements from just inside a gate, and do not relocate squads whose origin is already inside walls.",
            Toggle: new("Raids wait outside outer gates", () => menu.WorldConfig.FixRaidGate,
                v => menu.SetWorldSwitch(WorldSwitch.RaidGate, v), Remaster: true, OnOff: true)));
        result.Add(new("Guards spare their own",
            "Slavers and other cage guards leave their own faction's people in their cages alone instead of making them slaves. "
            + "In the game they enslave them too. Arrests that end in slavery are not affected.",
            Toggle: new("Guards spare their own", () => menu.WorldConfig.CagesSpareOwn,
                v => menu.SetWorldSetting(nameof(UserConfig.CagesSpareOwn), c => c.CagesSpareOwn = v), Remaster: true, OnOff: true)));
    }

    /// <summary>
    /// Rendering and interface fixes.
    /// </summary>
    void DisplayFixes(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Head turns back",
            "A character that turned its head toward what it was talking to or watching looks ahead again once it stops looking. "
            + "In the game the head stays turned until the next thing it looks at.",
            Toggle: new("Head turns back", () => menu.Config.FixHeadTurnBack, v => menu.Config.FixHeadTurnBack = v, Remaster: true, OnOff: true)));
        result.Add(new("Armour clipping",
            "Fits male-only armour meshes worn by female characters clear of the body and tucks bulky leg armour under long coats when no overlap "
            + "mesh is supplied. Applies to newly loaded or re-equipped characters.",
            Toggle: new("Armour clipping", () => menu.Config.FixArmourClipping,
                v => menu.Config.FixArmourClipping = Rendering.Characters.ArmourClipFix.Enabled = v, Remaster: true, OnOff: true)));
        result.Add(new("Information panel stays open",
            "The character information panel at the bottom left stays extended or collapsed as you last left it, also after restarting the game. "
            + "The game starts it collapsed every time.",
            Toggle: new("Information panel stays open", () => menu.Config.KeepInfoPanel, v => menu.Config.KeepInfoPanel = v, Remaster: true,
                OnOff: true)));
        result.Add(new("Building window above the information panel",
            "A building's window opens above the information panel while the panel is extended, and moves with it, so it does not cover the "
            + "building's buttons such as Upgrade. The game always places it above the collapsed panel.",
            Toggle: new("Building window above the information panel", () => menu.Config.FixBuildingWindowClear,
                v => menu.Player.FixBuildingWindowClear = menu.Config.FixBuildingWindowClear = v, Remaster: true, OnOff: true)));
        result.Add(new("One storage window at a time",
            "Selecting a building while a storage or container is open beside a character's inventory closes them and shows the selected "
            + "building's window alone. The game opens the selected building's window as well, so two storage windows show at once.",
            Toggle: new("One storage window at a time", () => menu.Config.FixReplaceTargetWindow,
                v => menu.Player.FixReplaceTargetWindow = menu.Config.FixReplaceTargetWindow = v, Remaster: true, OnOff: true)));
        result.Add(new("Lockpick chance on the pointer",
            "Pointing at a lock too hard to pick shows 0%, as its Pick Lock menu entry does, since the character cannot pick it. "
            + "The game shows the chance before that limit there, such as 3% for a lock the menu gives 0%.",
            Toggle: new("Lockpick chance on the pointer", () => menu.Config.FixLockpickLabel,
                v => menu.Player.FixLockpickLabel = menu.Config.FixLockpickLabel = v, Remaster: true, OnOff: true)));
        result.Add(new("Dying only while bleeding",
            "A knocked-out character who has lost a limb and whose blood is below zero shows Dying only while still bleeding. Once the bleeding "
            + "has stopped the blood comes back on its own, so the header shows the knockout time instead. The game shows Dying until the blood is "
            + "back above zero.",
            Toggle: new("Dying only while bleeding", () => menu.Config.FixDyingLabel,
                v => menu.Player.FixDyingLabel = menu.Config.FixDyingLabel = v, Remaster: true, OnOff: true)));
        result.Add(new("Floating text only nearby",
            "Text that floats up over characters and things, such as a harvest's Failed, a lock pick's result or a price paid, shows only near "
            + "the camera, as damage numbers do. The game shows it at any distance, even over a base across the map.",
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

        string hint = "Small pits in the ground are filled and thin needles of ground standing above flat land are lowered, such as the pit near "
            + "the Dead Workshop and some needles in the Crater. Off, the ground is exactly as the game's map file has it.";
        bool pending = menu.Config.FixGround != HeightmapRepair.IsOn;
        return new(label, hint, Toggle: toggle, Tag: pending ? "Restart to apply" : "Needs restart", TagHot: pending);
    }

    /// <summary>
    /// Seasonal decorations and optional character effects.
    /// </summary>
    internal void ExtrasRows(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Disable Christmas", "Hide Christmas effects from December 23 through December 31.",
            Toggle: new("Disable Christmas", () => menu.Config.DisableChristmas, value => menu.Config.DisableChristmas = value)));

        ChristmasRows(result);

        result.Add(new("Big head mode",
            "classic arcade big-head mode: enlarges every character's head (humans, custom races and animals), along with jaws, hair, beards, "
            + "helmets and head-attached gear, around the neck-head joint (drawing only; off by default)",
            Toggle: new("Big head mode", () => menu.Config.BigHeadMode,
                v => Rendering.Characters.BigHeadMode.Enabled = menu.Config.BigHeadMode = v)));
        if (menu.Config.BigHeadMode)
            result.Add(new("Bobblehead wobble",
                "optional spring-damper wobble for Big head mode: heads bobble in response to movement, turns and combat, stepped in game time "
                + "and paused cleanly with the game (drawing only; off by default)",
                Toggle: new("Bobblehead wobble", () => menu.Config.BobbleheadWobble,
                    v => Rendering.Characters.BigHeadMode.Wobble = menu.Config.BobbleheadWobble = v)));

        result.Add(new("luckyren Mode",
            "A character that takes a fatal hit explodes, covers everything around in blood and sends bones flying everywhere. "
            + "Its gear falls to the ground around the spot.",
            Toggle: new("luckyren Mode", () => menu.WorldConfig.LuckyrenMode, v => menu.SetWorldSwitch(WorldSwitch.Luckyren, v)),
            Picture: SettingsMenuArt.LuckyrenImage));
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
        result.Insert(0, menu.PageSidesEntry(result, "All gameplay changes", "Every change on this page as the game plays, or every Meitou change.",
            "gameplay change"));
    }

    /// <summary>
    /// The fight rows: attack slots, the stuck bolt and harpoon limit and group speed.
    /// </summary>
    void AddFightRows(List<SettingsMenu.Entry> result)
    {
        result.Add(new(AttackSlotsSlider.Label,
            "How many enemies may swing at one character at once (the game: 1, plus its race's extra slots); the others wait at reach or circle.",
            Slider: AttackSlotsSlider));
        result.Add(new(HarpoonLimitSlider.Label,
            "How many bolts and harpoons stay stuck in the ground and buildings, per kind of bolt; past it the one that flew longest disappears (the "
            + "game: 60).",
            Slider: HarpoonLimitSlider));
        result.Add(new("Keep group speed in combat",
            "Characters set to Group keep pace with their group when they fight back or use Attack Move. Off lets them run at their own speed.",
            Toggle: new("Keep group speed in combat", () => menu.WorldConfig.KeepGroupSpeedInCombat,
                v => menu.SetWorldSwitch(WorldSwitch.KeepGroupSpeedInCombat, v), Remaster: true, OnOff: true)));
    }

    /// <summary>
    /// The rows for what goes on away from the player's squads: roaming squads, fights, healing, towns and production.
    /// </summary>
    void AddOffscreenRows(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Squads keep their people",
            "Roaming squads keep their characters when they leave the area around your squads, and travel on as themselves. "
            + "In the game they are removed and new ones are made later.",
            Toggle: new("Squads keep their people", () => menu.WorldConfig.KeepRoamers,
                v => menu.SetWorldSetting(nameof(UserConfig.KeepRoamers), c => c.KeepRoamers = v), Remaster: true, OnOff: true)));
        result.Add(new("Fights far away",
            "Hostile squads that meet far from your squads fight it out by strength; the loser is wiped out. In the game nothing happens far away.",
            Toggle: new("Fights far away", () => menu.WorldConfig.OffscreenFights,
                v => menu.SetWorldSetting(nameof(UserConfig.OffscreenFights), c => c.OffscreenFights = v), Remaster: true, OnOff: true)));
        result.Add(new("Healing far away",
            "A squad coming back into the area around your squads has healed for the time it was away. In the game it comes back as it left.",
            Toggle: new("Healing far away", () => menu.WorldConfig.OffscreenHealing,
                v => menu.SetWorldSetting(nameof(UserConfig.OffscreenHealing), c => c.OffscreenHealing = v), Remaster: true, OnOff: true)));
        result.Add(new("Wild squads stay",
            "Animals, bandits and other wild squads keep their characters, wounds and places when the area around them unloads, "
            + "and are there again when you come back. Each area keeps at most as many squads as it makes itself; the rest are removed. "
            + "In the game all of them are removed and new ones are made.",
            Toggle: new("Wild squads stay", () => menu.WorldConfig.KeepWild,
                v => menu.SetWorldSetting(nameof(UserConfig.KeepWild), c => c.KeepWild = v), Remaster: true, OnOff: true)));
        result.Add(new("Knocked out stay",
            "A knocked-out character left lying near your squads, such as a guard you carried off and put down, stays when his squad or town "
            + "unloads far away. In the game he vanishes with them once you look away.",
            Toggle: new("Knocked out stay", () => menu.WorldConfig.KeepDowned,
                v => menu.SetWorldSetting(nameof(UserConfig.KeepDowned), c => c.KeepDowned = v), Remaster: true, OnOff: true)));
        result.Add(new("Towns keep their schedule",
            "Townspeople you come back to after an hour or more are where their day puts them: in bed at night, at the counter, at their posts and "
            + "seats. "
            + "In the game they are where they stood when you left.",
            Toggle: new("Towns keep their schedule", () => menu.WorldConfig.ResidentSchedule,
                v => menu.SetWorldSetting(nameof(UserConfig.ResidentSchedule), c => c.ResidentSchedule = v), Remaster: true, OnOff: true)));
        result.Add(new("Towns change far away",
            "A town far from your squads is taken over or destroyed as soon as its story calls for it, so the map and the factions show it at once. "
            + "In the game it changes only when you come near.",
            Toggle: new("Towns change far away", () => menu.WorldConfig.OffscreenOverrides,
                v => menu.SetWorldSetting(nameof(UserConfig.OffscreenOverrides), c => c.OffscreenOverrides = v), Remaster: true, OnOff: true)));
        result.Add(new("Production far away",
            "Farms, mines, wells and generators away from your squads keep working. "
            + "In the game they stop while their area is unloaded, and only farms catch up when you come back.",
            Toggle: new("Production far away", () => menu.WorldConfig.UnloadedProduction,
                v => menu.SetWorldSetting(nameof(UserConfig.UnloadedProduction), c => c.UnloadedProduction = v), Remaster: true, OnOff: true)));
    }

    /// <summary>
    /// The formation rows (docs/game/formations.md): the drag, then the per-squad shapes it uses.
    /// </summary>
    void AddFormationRows(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Formation drag",
            "Hold the right mouse button on open ground with two or more characters selected and drag: they line up along the line you draw, further "
            + "apart the longer you drag, and turn to face its front when they arrive. A left click before you let go cancels it. Each squad keeps "
            + "that spacing while it follows its leader, also after loading. A plain right click is still a move, as in the game.",
            Toggle: new("Formation drag", () => menu.Config.FormationDrag,
                v => menu.Player.FormationDrag = menu.Config.FormationDrag = v, Remaster: true, OnOff: true)));
        result.Add(new("Advanced squad formations",
            "Each squad box on the Squads tab gets a Formation drop-down (line, box, circle, wedge or column) and a tick box that puts the leader "
            + "alone in front, for that squad's drag and while it follows its leader, in place of the one formation the AI tab sets for all. Needs "
            + "Formation drag. Off, every squad is dragged as a line.",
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
            "A blow that destroys a character's head cuts it off, by the same rule the Dismemberment setting cuts off limbs. "
            + "In the game a destroyed head only kills.",
            Toggle: new("Decapitation", () => menu.WorldConfig.Decapitation,
                v => menu.SetWorldSetting(nameof(UserConfig.Decapitation), c => c.Decapitation = v), Remaster: true, OnOff: true)));
        result.Add(new("Advanced ragdolls",
            "A character knocked down or killed by a blow falls with its own momentum and is pushed away from the hit, harder the heavier the blow "
            + "and most at the part that was struck, its arms and legs flung by it, and a cut-off head flies the same way. "
            + "Limp bodies have joints that ease to a stop and a slight muscle tone, so they settle into natural poses. "
            + "In the game a body drops where it stood, its joints stopping hard.",
            Toggle: new("Advanced ragdolls", () => menu.Config.AdvancedRagdolls,
                v => { menu.Config.AdvancedRagdolls = v; menu.GameplayChanged?.Invoke(); }, Remaster: true)));
        result.Add(new(SquadXpSlider.Label,
            "How fast your characters and the rest of your faction learn: every skill and stat gain is multiplied by this (the game: 1x). "
            + "0 stops it. Click the number to type an exact value. A training dummy still stops at its level. "
            + "Open it to give single skills their own multiplier.",
            Slider: SquadXpSlider, Raw: SquadXpSlider.Label));
        foreach (var (slider, skill) in SkillXpSliders.Zip(SkillXp.Skills))
        {
            result.Add(new(Loc.Tr("Squad XP {1}", Loc.Tr(skill.Label)),
                "This skill's own multiplier for your faction, in place of Squad XP. At the far left (Squad XP) it follows Squad XP.",
                Slider: slider, Raw: SkillXp.Raw(skill.Stat)));
        }

        result.Add(new(OthersXpSlider.Label,
            "The same for everyone outside your faction: other factions, enemies and wild animals (the game: 1x).", Slider: OthersXpSlider));
        result.Add(new(HealingRateSlider.Label,
            "How fast every character recovers: treated wounds heal, stun wears off and lost blood comes back this many times faster (the game: 1x). "
            + "Bleeding, untreated wounds and repair beds are unchanged.",
            Slider: HealingRateSlider));
        result.Add(new(BedHealRateSlider.Label,
            "What a bed's healing bonus is multiplied by (the game: 1).",
            Slider: BedHealRateSlider));
        result.Add(new(BedrollHealRateSlider.Label,
            "What a bedroll's healing bonus is multiplied by (the game: 1).",
            Slider: BedrollHealRateSlider));
        result.Add(new(MaxFactionSizeSlider.Label,
            "The faction's recruitment limit: how many characters and animals your faction may hold (the game: 30). Existing members stay if you lower "
            + "it. Click the number to type an exact value.",
            Slider: MaxFactionSizeSlider));
        result.Add(new(MaxSquadSizeSlider.Label,
            "How many members one of your squads may hold (the game: 20). Full squads put new recruits into a new squad.",
            Slider: MaxSquadSizeSlider));
        result.Add(new(MaxSquadsSlider.Label,
            "How many squads your faction may create (the game: 10).",
            Slider: MaxSquadsSlider));
        result.Add(new(FastSpeedSlider.Label, "The game speed of the second speed button (two arrows) and its key (the game: 2x).",
            Slider: FastSpeedSlider));
        result.Add(new(FastestSpeedSlider.Label,
            "The game speed of the third speed button (three arrows) and its key (the game: 5x). "
            + "High speeds need a fast processor; when it cannot keep up the game runs slower than chosen.",
            Slider: FastestSpeedSlider));
        result.Add(new("Pause after loading",
            "A save starts paused once it has loaded, so nothing happens before you look around. In the game it runs at once.",
            Toggle: new("Pause after loading", () => menu.Config.PauseOnLoad, v => menu.Config.PauseOnLoad = v)));
        result.Add(new("Pause while loading",
            "Faithful, as in the game: when the camera comes to places that are not loaded yet (a jump to a squad far away), the game pauses and "
            + "shows Loading... until they are. Meitou: the game runs on while they load.",
            Toggle: new("Pause while loading", () => !menu.Config.LoadingPause, v => menu.Config.LoadingPause = !v, Remaster: true)));
        result.Add(CameraLeashRow());
        result.Add(new("Open bags at once",
            "A character's bag window opens with their inventory until you close it with OPEN BAG. In the game every bag stays shut after loading "
            + "until OPEN BAG is pressed for it.",
            Toggle: new("Open bags at once", () => menu.Config.AutoOpenBags,
                v => menu.Player.InventoryWindows.AutoOpenBags = menu.Config.AutoOpenBags = v, Remaster: true, OnOff: true)));
        result.Add(new("Split stacks",
            "A click on a stack picks up all of it, Shift+click half, Alt+click one item, and Shift+Alt+click asks how many with a slider. "
            + "In the game a click picks up one item and Shift or Ctrl the whole stack.",
            Toggle: new("Split stacks", () => menu.Config.SplitStacks,
                v => menu.Player.InventoryWindows.SplitStacks = menu.Config.SplitStacks = v, Remaster: true, OnOff: true)));
        result.Add(new("Animals pick up items",
            "Faithful, as in the game: your pack animals pick up an item you point them at, into the bag they wear (or wear a bag they pick up). "
            + "Meitou: only people pick items up, and an animal only a limb to carry in its mouth.",
            Toggle: new("Animals pick up items", () => !menu.WorldConfig.AnimalsPickUp,
                v => menu.SetWorldSetting(nameof(UserConfig.AnimalsPickUp), c => c.AnimalsPickUp = !v), Remaster: true)));
        result.Add(new("Animals eat severed limbs",
            "Your hungry animals eat a severed limb lying near them when there is no other food about, as they eat raw meat. "
            + "In the game only bonedogs and boneyard wolves pick limbs up, and your other animals leave them where they lie.",
            Toggle: new("Animals eat severed limbs", () => menu.WorldConfig.AnimalsEatLimbs,
                v => menu.SetWorldSwitch(WorldSwitch.AnimalsEatLimbs, v), Remaster: true, OnOff: true)));
        result.Add(new("Haulers carry full loads",
            "Faithful, as in the game: a worker takes 5 of a full farm's, mine's or machine's output to a storage per trip. "
            + "Meitou: as much as the storage has room for and the worker can carry.",
            Toggle: new("Haulers carry full loads", () => menu.WorldConfig.FullHaulLoads,
                v => menu.SetWorldSwitch(WorldSwitch.FullHaulLoads, v), Remaster: true)));
        result.Add(new("Workers carry what no storage takes",
            "Faithful, as in the game: a worker stops at a full farm, mine or machine when no storage takes its output. "
            + "Meitou: it carries the output and keeps working until its inventory is full. "
            + "A worker with a hauling job for a storage or machine that takes the output leaves it there while that is full, and goes on to its next job.",
            Toggle: new("Workers carry what no storage takes", () => menu.WorldConfig.CarryUnstoredOutput,
                v => menu.SetWorldSwitch(WorldSwitch.CarryUnstoredOutput, v), Remaster: true)));
        result.Add(new("Copper drills",
            "Copper Ore Drills I, II and III, built on copper rocks as the Ore Drills are on iron, unlock with the same research and mine copper "
            + "without a pickaxe. In the game copper is only mined by hand. Off, they are no longer offered; drills already built keep working.",
            Toggle: new("Copper drills", () => menu.WorldConfig.CopperDrills,
                v => menu.SetWorldSwitch(WorldSwitch.CopperDrills, v), Remaster: true, OnOff: true)));
        result.Add(new("Research town buildings",
            "Buildings and furniture of the game's own that no research unlocks, such as the swamp and Lagoon houses, storage, cages, torches and "
            + "tier V walls, unlock with the research for the player's buildings of their size or use, at prices in line with the game's own. One a "
            + "mod already unlocks is left to that mod. Off, they are not offered, as in the game; ones already built stay.",
            Toggle: new("Research town buildings", () => menu.WorldConfig.StockBuildings,
                v => menu.SetWorldSwitch(WorldSwitch.StockBuildings, v), OnOff: true)));
        result.Add(new("Clothes keep blood stains",
            "With Blood on weapons and gear on, blood soaks into worn clothes and armour slowly, stays when the wound heals, and washes out in "
            + "water and rain or fades with time. Off, the clothes show only the blood of the wound under them.",
            Toggle: new("Clothes keep blood stains", () => menu.Config.KeptStains,
                v => Rendering.Characters.GearBlood.KeptStains = menu.Config.KeptStains = v, Remaster: true, OnOff: true)));
        result.Add(new("Talk across shop counters",
            "Faithful, as in the game: to talk or trade with a shopkeeper behind a counter, your character often walks round the counter to stand "
            + "behind them. Meitou: shopkeepers can be reached from the customer's side of the counter.",
            Toggle: new("Talk across shop counters", () => menu.WorldConfig.CounterTalk,
                v => menu.SetWorldSwitch(WorldSwitch.CounterTalk, v), Remaster: true)));
        result.Add(new("Drop from loot",
            "An item dragged out of a knocked-out or dead character's inventory onto the ground drops there, as a take from that character: "
            + "it can be seen as theft, and a body whose meat or parts are dropped is butchered. In the game it goes back to the body.",
            Toggle: new("Drop from loot", () => menu.WorldConfig.DropFromLoot,
                v => menu.SetWorldSwitch(WorldSwitch.DropFromLoot, v), Remaster: true, OnOff: true)));
        result.Add(new("Hover outline", "Outline and tint the character under the cursor, in the colour of what a right click would do.",
            Toggle: new("Hover outline", () => menu.Config.HoverOutline, v => menu.Config.HoverOutline = v, Remaster: true, OnOff: true)));
        if (menu.Config.HoverOutline)
        {
            result.Add(new(HighlightReachSlider.Label,
                "How far from the camera's focus holding the Highlight key outlines characters, so it still helps when zoomed out. "
                + "A longer range outlines more characters at once and can lower the frame rate, most in crowded towns.",
                Slider: HighlightReachSlider, Depth: 1));
        }
        result.Add(new("Highlight toggles",
            "A press of the Highlight key lights the signs, outlines the characters and labels the ground items until the next press, "
            + "instead of while it is held. Stealing, looting and picking locks still need the key held.",
            Toggle: new("Highlight toggles", () => menu.Config.HighlightToggles, v => menu.Config.HighlightToggles = v, OnOff: true)));
        result.Add(new("Building outline",
            "Outline and tint the selected building, and the building under the cursor in the colour of what a right click would do, "
            + "like a character under the cursor, except while its interior is shown.",
            Toggle: new("Building outline", () => menu.Config.BuildingOutline, v => menu.Config.BuildingOutline = v, Remaster: true, OnOff: true)));
        result.Add(new("Outline tint",
            "Tint the visible parts of outlined characters, buildings and objects in the outline's colour. Off keeps only the outline.",
            Toggle: new("Outline tint", () => menu.Config.OutlineTint, v => menu.Config.OutlineTint = v, OnOff: true)));
        result.Add(new("Click away deselects",
            "A left click on the ground ends the selection of the selected building and closes its panels. In the game the building stays selected.",
            Toggle: new("Click away deselects", () => menu.Config.DeselectBuildings,
                v => menu.Player.BuildingSelection.DeselectBuildings = menu.Config.DeselectBuildings = v, Remaster: true, OnOff: true)));
        result.Add(new("Box select inspects",
            "A box drawn over no characters of yours but over another faction's shows that character in the panels at the bottom left, as a "
            + "click on it does. In the game the box selects only your own.",
            Toggle: new("Box select inspects", () => menu.Config.BoxSelectInspects,
                v => menu.Player.BoxSelectInspects = menu.Config.BoxSelectInspects = v, Remaster: true, OnOff: true)));
        result.Add(new("Attack move",
            "Hold the Attack move key (X by default) and right click the ground: the selected characters walk there and attack the nearest "
            + "enemy to that spot. The movement marker shows red. The game has no attack move.",
            Toggle: new("Attack move", () => menu.Config.AttackMove, v => menu.Player.AttackMove = menu.Config.AttackMove = v, Remaster: true,
                OnOff: true)));
        result.Add(new(GroundItemsSlider.Label,
            "How many items dropped during play (severed limbs, luckyren Mode's gear) stay on the ground; past it the oldest disappears. "
            + "Items that were on the ground in the save always stay.",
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
            "The camera following a character looks higher than the game's point 10 units above its feet, and to one side if wanted, for a view "
            + "from head height or over the shoulder. The free camera and the unlocked camera are not changed. From ErasmianFolly's Camera Tweaks.",
            Toggle: new("Follow camera offset", () => menu.Config.FollowCameraOffset, v => menu.Config.FollowCameraOffset = v)));
        if (menu.Config.FollowCameraOffset) AddFollowCameraRows(result);

        result.Add(new("Loot into backpack",
            "Picked-up and looted items go into the character's backpack first, then its slots and inventory (the game: only while the bag "
            + "window is open).",
            Toggle: new("Loot into backpack", () => menu.WorldConfig.TakeIntoBackpack,
                v => menu.SetWorldSwitch(WorldSwitch.TakeIntoBackpack, v), OnOff: true)));

        result.Add(new("Item rotation",
            "The Rotate item control (the middle mouse button by default, Controls page) turns the inventory item on the mouse a quarter, or the "
            + "item under the pointer in a character's grid, so long items fit across. Worn items are never turned. In the game items "
            + "cannot be turned. From ErasmianFolly's GetRotatedIdiot.",
            Toggle: new("Item rotation", () => menu.WorldConfig.RotateItems, v => menu.SetWorldSwitch(WorldSwitch.RotateItems, v))));
        result.Add(BuildMoveLimitRow());
        AddHideHatsRows(result);
        result.Add(new("Dye all colourable player gear",
            "Off follows the normal dye rules. Per item lets you enable dye on extra player gear with a colour map. "
            + "On dyes it by default. Use the drop under the eye to override the default for everyone who sees the item.",
            Choice: new(() => ["Off", "Per item", "On"], DyeMode, SetDyeMode)));
        result.Add(new("Debug menu",
            "Enable the F10 (Ctrl+F10 on macOS) debug menu shortcut for developer tools and world repair. On by default.",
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

        result.Add(new("Also translate game text", "Translates the interface's untranslated texts, item names and descriptions and dialogue "
            + "too, for mods not translated into your language and for testing. A text shows as it is until its translation arrives. This sends "
            + "far more text than chat.",
            Toggle: new("Also translate game text", () => config.MachineTranslationGameText,
                v => SetMachineTranslation(() => config.MachineTranslationGameText = v), OnOff: true), Depth: 1));
        result.Add(new("Translate into", "The language texts are translated into. A text already in it stays as it is.",
            Choice: new(MachineTranslationSetup.LanguageNames,
                () => Math.Max(0, Array.IndexOf(MachineTranslationSetup.Languages, config.MachineTranslationLanguage)),
                i => SetMachineTranslation(() => config.MachineTranslationLanguage = MachineTranslationSetup.Languages[i])), Depth: 1));
        result.Add(new("Translation service address", MachineTranslationAddressHint(kind),
            Text: new("machine-translation-url", () => config.MachineTranslationUrl,
                v => SetMachineTranslation(() => config.MachineTranslationUrl = v.Trim()), 200), Depth: 1));
        result.Add(new("Translation service key",
            "The service's key. Google and Azure need one; a LibreTranslate server may. Kept only in Meitou's settings file.",
            Text: new("machine-translation-key", () => config.MachineTranslationKey,
                v => SetMachineTranslation(() => config.MachineTranslationKey = v.Trim()), 200, Secret: true), Depth: 1));
        if (MachineTranslationSetup.Billed(kind))
        {
            result.Add(new("Daily character limit", "The most characters sent to the service in a day (UTC), for every language together. "
                + "Once it is reached, texts show as they are until the next day. Google and Azure bill by the character; Google's free tier is "
                + "500,000 characters a month.",
                Choice: new(DailyLimitNames, () => DailyLimitIndex(config.MachineTranslationDailyChars),
                    i => SetMachineTranslation(() => config.MachineTranslationDailyChars = MachineTranslationSetup.DailyLimits[i])), Depth: 1));
        }

        if (kind != TranslatorKind.Azure) return;

        result.Add(new("Azure region", "The region of the Azure Translator resource, such as westeurope. Empty for a global resource.",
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
        string hint = Loc.Tr("Translates other players' chat messages with a translation service of your own, for a server that does not "
            + "translate chat. If the server does, yours replaces it for what you read. Google and Azure need a key and may charge for each "
            + "character sent; LibreTranslate is free on your own computer. Click How to set it up for a guide.");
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
        ? Loc.Tr("The LibreTranslate server's address. Empty for one on this computer ({1}).", "http://localhost:5000")
        : Loc.Tr("The service's address. Empty for its own.");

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
            "Leaves the hats and helmets of your characters out of the picture, so their faces and hair show; they stay worn and protect as before. "
            + "Portraits only: in the interface's portraits. On: in the world too. Off: hats are drawn everywhere, as in the game.",
            Choice: new(() => ["Off", "Portraits only", "On"], () => (int)menu.Config.HideHats, i => menu.Config.HideHats = (HideHats)i)));
        if (menu.Config.HideHats != HideHats.On) return;

        result.Add(new("Hide other factions' hats",
            "The hats of every other character are left out the same way, not only your own characters'.",
            Toggle: new("Hide other factions' hats", () => menu.Config.HideHatsOfOthers, v => menu.Config.HideHatsOfOthers = v, OnOff: true),
            Depth: 1));
    }

    /// <summary>
    /// The follow camera offset's own rows: the head lock, the height and the side.
    /// </summary>
    void AddFollowCameraRows(List<SettingsMenu.Entry> result)
    {
        result.Add(new("Follow camera head lock",
            "The camera's height follows the character's head as it crouches, sits or lies down. On, the height slider is not used.",
            Toggle: new("Follow camera head lock", () => menu.Config.FollowCameraHeadLock, v => menu.Config.FollowCameraHeadLock = v, OnOff: true),
            Depth: 1));
        result.Add(new(FollowRaiseSlider.Label, "How far above the game's point the camera looks: 0 is the game's height, about 17 a person's head.",
            Slider: FollowRaiseSlider, Depth: 1));
        result.Add(new(FollowSideSlider.Label,
            "Moves the point the camera looks at sideways: above 0 the character stands left of the middle (a view over the right shoulder), below 0 "
            + "right of it. It shows less the farther the camera is.",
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
            "As in the game, the camera (the free camera too) cannot go farther than 2250 units from the nearest of your characters. "
            + "Off, it can fly anywhere in the world.",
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
            return new(label, "This server limits how far a building can be moved with the gizmo in build mode to half its size.",
                Toggle: new(label, () => true, _ => { }, OnOff: true), Locked: true, Tag: HostRuledRows.StartTag(menu.Player));
        }

        return new(label,
            "Limits how far a building can be moved with the gizmo in build mode to half its size. Off, buildings can be moved freely without a "
            + "distance limit.",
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
            "Faithful shows the game's logos at startup (Faithful UI); a key or a click skips each one. Meitou shows the menu as soon as the game has "
            + "loaded.",
            Toggle: new("Splash screens", () => !menu.Config.SplashScreens, v => menu.Config.SplashScreens = !v, Remaster: true)));
        result.Add(new("Mod loading screens",
            "Faithful shows only the game's loading screen pictures and replaces tips with the last mod's tips.txt. Meitou also shows mod pictures "
            + "and merges tips from every enabled mod's tips.txt.",
            Toggle: new("Mod loading screens", () => menu.Config.ModLoadingScreens, v => menu.Config.ModLoadingScreens = v, Remaster: true)));
        result.Add(new("Main menu scene transitions", "Sky flight to/from the main menu (Meitou main menu).",
            Toggle: new("Main menu scene transitions", () => menu.Config.MainMenuTransitions, v => menu.Config.MainMenuTransitions = v)));
        result.Add(new(_mainMenuTransitionSpeed.Label, "Higher values make the camera ascend and descend faster.",
            Slider: _mainMenuTransitionSpeed));
        result.Add(new("In-game scene transitions", "Sky flight for save loads/new games during play (Meitou UI).",
            Toggle: new("In-game scene transitions", () => menu.Config.InGameTransitions, v => menu.Config.InGameTransitions = v)));
        result.Add(new(_inGameTransitionSpeed.Label, "Higher values make the camera ascend and descend faster.", Slider: _inGameTransitionSpeed));
        result.Add(new("Character flights",
            "A double click on a squad member far from the view (or a double tap of their number) flies the camera there in an arc instead of "
            + "cutting.",
            Toggle: new("Character flights", () => menu.Config.CharacterFlights, v => menu.Config.CharacterFlights = v)));
        result.Add(new("Keep textures at characters",
            "Keeps the meshes and textures around every squad member loaded, not only around the camera, so a flight or jump to them lands on finished "
            + "detail. "
            + "Costs video memory.",
            Toggle: new("Keep textures at characters", () => menu.Config.KeepTexturesAtCharacters,
                v => menu.Config.KeepTexturesAtCharacters = v)));
        if (menu.Config.KeepTexturesAtCharacters)
        {
            result.Add(new("Keep textures at all squads",
                "Also keeps the surroundings of your other squads' members loaded, not only the squad on the squad bar. Costs more video memory.",
                Toggle: new("Keep textures at all squads", () => menu.Config.KeepTexturesAtAllSquads,
                    v => menu.Config.KeepTexturesAtAllSquads = v)));
        }

        result.Add(new(_characterFlightTime.Label, "Seconds a character flight takes, and each hop of the squad tour (numpad /).",
            Slider: _characterFlightTime));
        result.Add(new("Instant replay",
            "Keeps a rolling replay buffer in memory while playing so Photo mode can scrub back and save clips at any moment.",
            Toggle: new("Instant replay", () => menu.Config.InstantReplay, v => menu.Config.InstantReplay = v)));
        if (menu.Config.InstantReplay)
        {
            result.Add(new(_instantReplayLength.Label, "Game seconds kept in the rolling instant-replay buffer.",
                Slider: _instantReplayLength, Depth: 1));
        }
        foreach (var action in menu.Values.Actions)
        {
            result.Add(new(action.Label, "Delete cached billboards; they are rebuilt when needed.", Run: () =>
            {
                menu.PendingAction = action.Run;
                menu.ConfirmTitle = "Clear cached files?";
                menu.Confirmation = action.Question();
                menu.Focus = -1;
            }, RunLabel: "Clear cache"));
        }
    }
}
