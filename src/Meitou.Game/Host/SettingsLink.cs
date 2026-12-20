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
        menu.ModSettings = () => host.Modding.SettingsGroups();
        menu.ModFolders = host.Modding.EnabledModFolders;
        menu.AudioChanged = host.Sound.AudioSettingsChanged;
        menu.AudioDevices = host.Sound.AudioDevices;
        menu.AudioDeviceChanged = host.Sound.AudioDeviceChanged;
        menu.AudioInputDevices = host.Sound.AudioInputDevices;
        menu.AudioInputDeviceChanged = host.Sound.AudioInputDeviceChanged;
        menu.SkinRaceList = host.Scene.Database is { } raceDb ? CharacterRenderer.PersonRaces(raceDb) : [];
        menu.SkinRacesChanged = () => { if (host.ActiveCharacters is { } chars) chars.SkinRaces = host.Config.SkinRaces; };
        menu.CameraRotateSpeedChanged = speed => ApplyCameraRotateSpeed(host, speed);
        menu.CameraChanged = () => host.Config.ApplyCamera(host.Session.Camera.Settings);
        menu.TutorialsChanged = on => { if (host.Saves.Tutorials is { } t) t.Enabled = on; };
        menu.ResetTutorials = () => host.Saves.Tutorials?.Reset();

        // The settings that reach into the running world's systems.
        menu.AttackSlotsChanged = slots => EachSystem<Simulation.Combat.CombatSystem>(host, combat => combat.UseAttackSlots(slots));
        menu.LateDefencesChanged = on => EachSystem<Simulation.Combat.CombatSystem>(host, combat => combat.LateDefences = on);
        menu.GunnerFacingChanged = on => EachSystem<Simulation.Combat.CombatSystem>(host, combat => combat.GunnerFacesBarrel = on);
        menu.PunchReachChanged = on => EachSystem<Simulation.Combat.CombatSystem>(host, combat => combat.PunchReachFix = on);
        menu.AnimalMovesChanged = on => EachSystem<Simulation.Combat.CombatSystem>(host, combat => combat.AnimalMovesFix = on);
        menu.ArmOutKickChanged = on => EachSystem<Simulation.Combat.CombatSystem>(host, combat => combat.ArmOutKickFix = on);
        menu.TurretAssaultChanged = on => EachSystem<Simulation.Combat.CombatSystem>(host, combat => combat.TurretAssault = on);
        menu.IndoorShotsChanged = on => EachSystem<Simulation.Combat.CombatSystem>(host, combat => combat.IndoorTargetsNeedSight = on);
        menu.GateShotsChanged = on => EachSystem<Simulation.Combat.CombatSystem>(host, combat => combat.GatesStopShots = on);
        menu.WorldSwitchChanged = (s, on) =>
        {
            if (host.LocalWorld is { } world) s.Set(world, on);
        };
        menu.TimeSpeedsChanged = () => host.Session.Simulation.SetFastSpeeds(host.Config.FastSpeed, host.Config.FastestSpeed);
        menu.AnimalsPickUpChanged = on => EachSystem<Simulation.Player.PlayerSystem>(host, players => players.AnimalsPickUp = on);
        menu.OffscreenChanged = () => ApplyOffscreenSettings(host);
        menu.NoDiskWrites = host.GameOptions.Benchmark is not null;   // nor the look presets beside meitou.user.json
    }

    /// <summary>
    /// Runs <paramref name="act"/> on each of the world's systems of type <typeparamref name="T"/>.
    /// </summary>
    static void EachSystem<T>(GameHost host, Action<T> act)
    {
        foreach (var system in host.LocalWorld?.Systems.OfType<T>() ?? []) act(system);
    }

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
