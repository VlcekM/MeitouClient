using System.Text.Json.Nodes;
using Meitou.Content;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Tutorials;

namespace Meitou.Game.Host;

/// <summary>
/// What the settings reach in the running game, the same for the Vulkan loop and the Metal loop: the settings menu's links to the game
/// (gameplay, audio, camera, tutorials, the mods' settings and the switches that reach into the world's systems) and the saved camera, input,
/// marker and tutorial settings applied at start.
/// </summary>
static class SettingsLink
{
    /// <summary>
    /// Links <paramref name="menu"/> to the running game: right after it is made, before its saved values are applied.
    /// </summary>
    internal static void Connect(SettingsMenu menu, GameHost host)
    {
        menu.GameplayChanged = host.Saves.ApplyGameplay;
        host.Player.OpenOptions = () => menu.Visible = true;
        host.Input.Settings = menu;
        menu.ModSettings = () => host.Modding.SettingsGroups();
        menu.ModFolders = host.Modding.EnabledModFolders;
        menu.AudioChanged = host.Sound.AudioSettingsChanged;
        menu.AudioDevices = host.Sound.AudioDevices;
        menu.AudioDeviceChanged = host.Sound.AudioDeviceChanged;
        menu.AudioInputDevices = host.Sound.AudioInputDevices;
        menu.AudioInputDeviceChanged = host.Sound.AudioInputDeviceChanged;
        menu.VoiceOutputDeviceChanged = host.Sound.VoiceOutputDeviceChanged;
        menu.SkinRaceList = host.Scene.Database is { } raceDb ? CharacterRenderer.PersonRaces(raceDb) : [];
        menu.SkinRacesChanged = () => { if (host.ActiveCharacters is { } chars) chars.SkinRaces = host.Config.SkinRaces; };
        menu.CameraRotateSpeedChanged = speed => ApplyCameraRotateSpeed(host, speed);
        menu.CameraChanged = () => host.Config.ApplyCamera(host.Session.Camera.Settings);
        menu.TutorialsChanged = on => { if (host.Saves.Tutorials is { } t) t.Enabled = on; };
        menu.ResetTutorials = () => host.Saves.Tutorials?.Reset();
        menu.DebugMenuChanged = on => { if (!on) host.DebugMenu.DebugMenuOpen = false; };

        if (host.Scene.Database is { } data) menu.LoadedAttackSlots = Simulation.Combat.CombatSystem.LoadedAttackSlots(data);

        // The settings that reach into the running world.
        menu.WorldSettingsChanged = settings => ApplyWorldSettings(host, settings);
        menu.WorldSwitchChanged = (s, on) =>
        {
            if (host.LocalWorld is { } world) s.Set(world, on);
        };
        menu.TimeSpeedsChanged = () => host.Session.Simulation.SetFastSpeeds(host.Config.FastSpeed, host.Config.FastestSpeed);
        menu.NoDiskWrites = host.GameOptions.Benchmark is not null;   // nor the look presets beside meitou.user.json
    }

    /// <summary>
    /// How each world setting that is not a <see cref="WorldSwitch"/> reaches the running world, by its <see cref="UserConfig"/> property. A new one
    /// (<see cref="WorldSettingAttribute"/>) gets its line here: the settings menu and a server whose host changes it both apply it through this table.
    /// </summary>
    static readonly Dictionary<string, Action<GameHost>> WorldSettingActions = new(StringComparer.OrdinalIgnoreCase)
    {
        [nameof(UserConfig.Gameplay)] = ApplyGameplay,
        [nameof(UserConfig.CagesSpareOwn)] = ApplyGameplay,
        [nameof(UserConfig.Decapitation)] = ApplyGameplay,
        [nameof(UserConfig.SquadXp)] = ApplyGameplay,
        [nameof(UserConfig.SquadSkillXp)] = ApplyGameplay,
        [nameof(UserConfig.OthersXp)] = ApplyGameplay,
        [nameof(UserConfig.HealingRate)] = ApplyGameplay,
        [nameof(UserConfig.BedHealRate)] = ApplyGameplay,
        [nameof(UserConfig.BedrollHealRate)] = ApplyGameplay,
        [nameof(UserConfig.AttackSlots)] = Combat((combat, config) => combat.UseAttackSlots(config.AttackSlotsOption)),
        [nameof(UserConfig.FixGunnerFacing)] = Combat((combat, config) => combat.GunnerFacesBarrel = config.FixGunnerFacing),
        [nameof(UserConfig.FixPunchReach)] = Combat((combat, config) => combat.PunchReachFix = config.FixPunchReach),
        [nameof(UserConfig.FixAnimalMoves)] = Combat((combat, config) => combat.AnimalMovesFix = config.FixAnimalMoves),
        [nameof(UserConfig.FixArmOutKick)] = Combat((combat, config) => combat.ArmOutKickFix = config.FixArmOutKick),
        [nameof(UserConfig.FixTurretAssault)] = Combat((combat, config) => combat.TurretAssault = config.FixTurretAssault),
        [nameof(UserConfig.FixIndoorShots)] = Combat((combat, config) => combat.IndoorTargetsNeedSight = config.FixIndoorShots),
        [nameof(UserConfig.FixGateShots)] = Combat((combat, config) => combat.GatesStopShots = config.FixGateShots),
        [nameof(UserConfig.FixArrestLifts)] = Arrest((arrests, config) => arrests.LiftFix = config.FixArrestLifts),
        [nameof(UserConfig.FixArrestChases)] = Arrest((arrests, config) => arrests.LostFix = config.FixArrestChases),
        [nameof(UserConfig.FixJailExit)] = Arrest((arrests, config) => arrests.ReleaseOutsideFix = config.FixJailExit),
        [nameof(UserConfig.KeepRoamers)] = ApplyOffscreenSettings,
        [nameof(UserConfig.OffscreenFights)] = ApplyOffscreenSettings,
        [nameof(UserConfig.OffscreenHealing)] = ApplyOffscreenSettings,
        [nameof(UserConfig.CampaignAncestorsOnce)] = ApplyOffscreenSettings,
        [nameof(UserConfig.FixRaidClocks)] = host =>
            EachSystem<Simulation.Population.PopulationSystem>(host, population => population.KeepCampaignClocks = host.Config.FixRaidClocks),
        [nameof(UserConfig.KeepWild)] = ApplyOffscreenSettings,
        [nameof(UserConfig.KeepDowned)] = ApplyOffscreenSettings,
        [nameof(UserConfig.ResidentSchedule)] = ApplyOffscreenSettings,
        [nameof(UserConfig.OffscreenOverrides)] = ApplyOffscreenSettings,
        [nameof(UserConfig.UnloadedProduction)] = ApplyOffscreenSettings,
        [nameof(UserConfig.AnimalsPickUp)] = host =>
            EachSystem<Simulation.Player.PlayerSystem>(host, players => players.AnimalsPickUp = host.Config.AnimalsPickUp),
        [nameof(UserConfig.GroundItemLimit)] = host => host.Session.GroundItemLimit = host.Config.GroundItemLimit,   // from the next drop on
        [nameof(UserConfig.GroupTravel)] = host =>
        {
            if (host.LocalWorld is { } world) world.GroupTravel = host.Config.GroupTravel;
        },
    };

    /// <summary>
    /// Hands the config's <paramref name="settings"/> (<see cref="UserConfig"/> properties or their file keys) to the running world, each action once.
    /// </summary>
    static void ApplyWorldSettings(GameHost host, IEnumerable<string> settings)
    {
        foreach (var apply in settings.Select(WorldSettingActions.GetValueOrDefault).Distinct()) apply?.Invoke(host);
    }

    /// <summary>
    /// Takes the world settings <paramref name="changes"/> into the config and hands the ones that changed to the running world (the
    /// Gameplay page's and the offscreen world's settings each as a group); the others are left alone, as a mod may have set the world's own value
    /// of one. False, with nothing changed, when a value cannot be read.
    /// </summary>
    internal static bool TakeWorldSettings(GameHost host, JsonObject changes)
    {
        var before = new UserConfig();
        before.TakeWorldSettings(host.Config.WorldSettings());
        if (!host.Config.TakeWorldSettings(changes)) return false;

        if (host.LocalWorld is { } world)
        {
            foreach (var worldSwitch in WorldSwitch.All)
            {
                bool on = worldSwitch.Setting(host.Config);
                if (on != worldSwitch.Setting(before)) worldSwitch.Set(world, on);
            }
        }

        ApplyWorldSettings(host, UserConfig.WorldSettingChanges(before, host.Config).Select(change => change.Key));
        return true;
    }

    /// <summary>
    /// Runs <paramref name="act"/> on each of the world's systems of type <typeparamref name="T"/>.
    /// </summary>
    static void EachSystem<T>(GameHost host, Action<T> act)
    {
        foreach (var system in host.LocalWorld?.Systems.OfType<T>() ?? []) act(system);
    }

    /// <summary>
    /// The Gameplay page's settings, the body rates and the cage guards' switch (<see cref="GameSaves.ApplyGameplay"/>).
    /// </summary>
    static void ApplyGameplay(GameHost host) => host.Saves.ApplyGameplay();

    /// <summary>
    /// The action that hands one setting to the combat system, the others left as they are.
    /// </summary>
    static Action<GameHost> Combat(Action<Simulation.Combat.CombatSystem, UserConfig> set) =>
        host => EachSystem<Simulation.Combat.CombatSystem>(host, combat => set(combat, host.Config));

    /// <summary>
    /// The action that hands one setting to the arrest system, the others left as they are.
    /// </summary>
    static Action<GameHost> Arrest(Action<Simulation.Crime.ArrestSystem, UserConfig> set) =>
        host => EachSystem<Simulation.Crime.ArrestSystem>(host, arrests => set(arrests, host.Config));

    /// <summary>
    /// The offscreen world's settings into the population and production systems.
    /// </summary>
    static void ApplyOffscreenSettings(GameHost host)
    {
        foreach (var population in host.LocalWorld?.Systems.OfType<Simulation.Population.PopulationSystem>() ?? [])
        {
            (population.KeepRoamers, population.OffscreenFights, population.OffscreenHealing) =
                (host.Config.KeepRoamers, host.Config.OffscreenFights, host.Config.OffscreenHealing);
            (population.CampaignAncestorsOnce, population.KeepWild, population.ResidentSchedule) =
                (host.Config.CampaignAncestorsOnce, host.Config.KeepWild, host.Config.ResidentSchedule);
            population.OffscreenOverrides = host.Config.OffscreenOverrides;
            population.KeepDowned = host.Config.KeepDowned;
        }

        foreach (var production in host.LocalWorld?.Systems.OfType<Simulation.Production.ProductionSystem>() ?? [])
            production.UnloadedProduction = host.Config.UnloadedProduction;
    }

    /// <summary>
    /// The strategy camera's turn and tilt rate (degrees per second per unit of input), clamped to the Controls slider's range.
    /// </summary>
    static void ApplyCameraRotateSpeed(GameHost host, float speed) => host.Session.Camera.Settings.RotateSpeedX =
        host.Session.Camera.Settings.RotateSpeedY = Math.Clamp(speed, UserConfig.MinCameraRotateSpeed, UserConfig.MaxCameraRotateSpeed);

    /// <summary>
    /// The camera, mouse, font, markers and tutorials as the user set them (the install's settings.cfg where meitou.user.json has none), into
    /// <paramref name="player"/>'s interface when there is one.
    /// </summary>
    internal static void ApplyUserConfig(GameHost host, PlayerInterface? player)
    {
        ApplyCameraRotateSpeed(host, host.Config.CameraRotateSpeed);
        host.Config.EdgeScroll ??= Audio.AudioSystem.Setting(host.Install, "Edge scrolling", 1) != 0;
        host.Config.Tutorials ??= Audio.AudioSystem.Setting(host.Install, "tutorials", 1) != 0;
        host.Config.Blood ??= Audio.AudioSystem.Setting(host.Install, "Blood", 1) != 0;
        host.Config.SeedCamera(host.Install);
        host.Config.ApplyCamera(host.Session.Camera.Settings);
        KeyMap.SwapButtons = host.Config.SwapMouseButtons == true;
        host.Config.MovementMarker ??= Audio.AudioSystem.Setting(host.Install, "Movement marker", 1) != 0;
        host.Config.RotationMarker ??= Audio.AudioSystem.Setting(host.Install, "Rotation marker", 1) != 0;
        host.Saves.Tutorials ??= new TutorialManager(ResolveTutorialsPath(host.Config.ReadOnly));
        host.Saves.Tutorials.Enabled = host.Config.Tutorials == true;
        if (player is null) return;

        player.FontSize = host.Config.FontSize ?? Data.Ui.KenshiFontSize.DefaultSetting;
        player.InterfaceScale = Math.Clamp(host.Config.InterfaceScale, UserConfig.MinInterfaceScale, UserConfig.MaxInterfaceScale);
        (player.MovementMarker, player.RotationMarker) = (host.Config.MovementMarker == true, host.Config.RotationMarker == true);
        player.TutorialWindow.ConfigureTutorials(host.Saves.Tutorials);
    }

    /// <summary>
    /// Writes display choices that changed during the run into <paramref name="config"/> and updates the saved baseline, leaving command-line
    /// overrides (<c>--no-vsync</c>, <c>--fps-limit</c>, <c>--windowed</c>, <c>--headless</c>) for this run alone.
    /// </summary>
    internal static void SaveDisplayChoices(UserConfig config, bool vsync, ref bool savedVSync, int fpsLimit, ref int initialFpsLimit,
        bool fullScreen, ref bool savedFullScreen)
    {
        if (vsync != savedVSync) config.VSync = savedVSync = vsync;
        if (fpsLimit != initialFpsLimit) config.FpsLimit = initialFpsLimit = fpsLimit;
        if (fullScreen != savedFullScreen) config.FullScreen = savedFullScreen = fullScreen;
    }

    /// <summary>
    /// The tutorial state file in <see cref="DataFolder.Root"/>; copies an existing legacy file from the working directory or next to the
    /// executable into it on first use (skipped when <paramref name="readOnly"/>).
    /// </summary>
    static string ResolveTutorialsPath(bool readOnly)
    {
        string target = DataFolder.Folder(TutorialManager.FileName);
        if (readOnly || File.Exists(target)) return target;

        string? legacy = UserConfig.FindLegacyFile(TutorialManager.FileName, target, [Directory.GetCurrentDirectory(), AppContext.BaseDirectory]);
        if (legacy is null) return target;

        try
        {
            if (Path.GetDirectoryName(target) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
            File.Copy(legacy, target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"tutorials migrate failed: {e.Message}");
        }

        return target;
    }
}
