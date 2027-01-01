using System.Numerics;
using Meitou.Content;
using Meitou.Data.Ogre;
using Meitou.Game.DevTools;
using Meitou.Game.DevTools.Benchmark;
using Meitou.Game.Host.Steamworks;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Terrain;
using Meitou.Game.Scenarios;
using Meitou.Game.Settings;
using Meitou.Game.Title;
using Meitou.Modding;
using Meitou.Steam;

namespace Meitou.Game.Host;

/// <summary>
/// The game's entry point.
/// </summary>
static class Program
{
    /// <summary>
    /// The launcher's preset detection (<see cref="HardwareProbe"/>), named in the settings schema.
    /// </summary>
    internal const string HardwareProbeFlag = "--recommend-preset";

    /// <summary>
    /// The saved water grid and FFT size before the world loads: the water is made once with them. <c>--water-grid</c> and <c>--water-ocean</c>
    /// choose them for this run instead.
    /// </summary>
    static void ReadSavedWaterSizes(WorldOptions world, UserConfig config, string[] args)
    {
        if (!args.Contains("--water-grid") && config.Graphics.TryGetValue(WorldFrame.WaterGridSlider, out float grid))
            world.WaterGrid = Math.Clamp((int)MathF.Round(grid / 64) * 64, 64, 1024);

        if (!args.Contains("--water-ocean") && config.Graphics.TryGetValue(WorldFrame.WaterOceanSlider, out float ocean))
            world.WaterOcean = 64 << Math.Clamp((int)MathF.Round(ocean), 0, 2);
    }

    /// <summary>
    /// The entry: the mod sync's child process, else <see cref="Run"/> and, once it ended, the relaunch it asked for (<see cref="Relaunch"/>).
    /// </summary>
    static int Main(string[] args)
    {
        // The mod sync's child (Meitou.Steam.WorkshopSubscribeProcess): only subscribes to Workshop items, no log, window or game files.
        if (args is [WorkshopSubscribeProcess.Argument, _, _, ..]) return WorkshopSubscribeProcess.RunChild(args[1..]);

        Relaunch.Remember(args);
        int exitCode = Run(args);
        SteamSession.Current?.Dispose();   // one started late, for a server joined from the title (SteamSession.StartOnlineLate)
        return Relaunch.RunPending(exitCode);
    }

    /// <summary>
    /// Runs the game from the command line: the launcher's settings schema and hardware probe first, then the options, the install, the data check
    /// and the other one-shot modes, then the window and the game loop; returns the process's exit code (2 for bad options, 1 without an install).
    /// </summary>
    static int Run(string[] args)
    {
        GameConsole.AttachToParent();
        // The launcher's settings description (package-release.ps1): no log, window or game files.
        if (args is ["--settings-schema", var schema]) return LauncherSchema.Write(schema);
        if (args is [HardwareProbeFlag, var report]) return HardwareProbe.Write(report);
        if (args is [HardwareRecord.ProbeFlag, var record]) return HardwareRecord.WriteProbe(record);
        if (args is [HardwareRecord.ProbeFlag, var probeFile, "--renderer", var probeRenderer])
            return HardwareRecord.WriteProbe(probeFile, probeRenderer.ToLowerInvariant());
        if (args is [BenchmarkSpec.ListFlag, var list]) return BenchmarkSpec.WriteList(list);
        GameConsole.StartLog();
        RenderJobs.RaiseRenderThread();
        GameOptions game;
        string[] rest;
        WorldOptions? world;
        try
        {
            (game, rest) = GameOptions.Split(ServerConfigFile.Prepend(args));
            world = WorldOptions.Parse(rest);
        }
        catch (Exception e) when (e is ArgumentException or FormatException or IndexOutOfRangeException)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }
        if (world is null)
        {
            Console.WriteLine(GameOptions.Usage);
            return 2;
        }
        if (game.Utf8Names) GameNameEncoding.UseUtf8();
        if (CheckScreenshotOptions(game, world) is { } screenshotExit) return screenshotExit;
        if (CheckNoGpuOptions(game, world) is { } noGpuExit) return noGpuExit;
        if (StartBenchmark(game, world) is { } benchmarkExit) return benchmarkExit;
        PlaceDefaultView(game, world);
        var install = LocateInstall();
        if (install is null) return 1;
        if (game.Continue && ContinueSave(game, install) is { } continueExit) return continueExit;
        if (UseModsCfg(game) is { } modsExit) return modsExit;
        if (game.WikiExport is { } wikiDir) return WikiExport.Run(wikiDir, install, game.WikiFactsOnly);
        if (game.DataCheck) return CheckData(install);
        if (game.Bots > 0) return BotMode.Run(install, game);

        // Steamworks must start before Vulkan creates its device so Steam can hook the renderer for Shift+Tab. Not for pictures or a
        // listing: those must not count as Kenshi play time or get the overlay.
        using var steam = StartSteam(install, game, world);
        if (CheckSteamTransport(game) is { } steamExit) return steamExit;
        // A native splash at once, until the game window draws (docs/engine.md "Loading"); not for pictures, a listing or a hidden window.
        bool showSplash = world.Screenshot is null && !game.ListStarts && !world.HiddenWindow && !world.Headless;
        using var splash = showSplash ? SplashWindow.Show(install.DataDirectory) : null;
        var config = game.Benchmark is null ? UserConfig.Load() : UserConfig.ForBenchmark();
        Data.World.HeightmapRepair.Configure(install, config.FixGround);
        Rendering.Characters.ArmourClipFix.Enabled = config.FixArmourClipping;
        Data.Gameplay.ItemColours.ColouriseAll = config.DyeAllPlayerGear;
        Loc.Use(install);   // the language of settings.cfg: texts from locale/<code>/LC_MESSAGES/main.mo (docs/formats/localisation.md)
        Rendering.Ui.UiFontFallbacks.UseInstall(install.Root);   // Meitou mode draws Chinese, Japanese and Korean mod text (docs/formats/mygui.md)
        ChooseFirstPreset(args, game, rest, config);
        RestoreTextureQuality(args, game, world, config);
        Title.TitleSpots.UseLastSave(game, world, install, config);
        return RunGame(install, game, rest, world, config, splash);
    }

    /// <summary>
    /// Steamworks for the run (docs/replication.md "## Steam"): Kenshi's own library and the connection to the Steam client for a game that draws a
    /// window (so Steam's Join Game and invites reach the title and single player), and the Steam client connection for a headless multiplayer run
    /// (a hub, a replica, the Steam transport, a lobby join). Not for pictures or a listing. Null when none starts.
    /// </summary>
    static SteamSession? StartSteam(GameInstall install, GameOptions game, WorldOptions world)
    {
        if (world.Screenshot is not null || game.ListStarts) return null;

        bool library = !world.Headless;
        bool online = !game.NoSteamOnline && (library || game.WantsSteamNetwork);
        return library || online ? SteamSession.TryStart(install, library, online) : null;
    }

    /// <summary>
    /// What a Steam transport or a lobby join needs from Steam (docs/replication.md "## Steam"): a lobby is turned into its host's address, and the Steam
    /// transport needs the connection to the Steam client. The exit code (3) when it is not there or the lobby cannot be joined, else null.
    /// </summary>
    static int? CheckSteamTransport(GameOptions game)
    {
        if (Replica.ReplicaStart.ResolveLobby(game) is { } lobbyProblem)
        {
            Console.Error.WriteLine(lobbyProblem);
            return 3;
        }

        if (!SteamTransports.Wanted(game) || SteamSession.Current?.Online is not null) return null;

        Console.Error.WriteLine($"--transport steam needs the Steam client: {SteamSession.Current?.OnlineProblem ?? "Steam did not start (see Steamworks lines above)"}");
        return 3;
    }

    /// <summary>
    /// <c>--benchmark</c> (docs/bench.md "Launcher benchmark"): the tier's settings that must precede the device, over the whole command line, then
    /// the save's hash; the exit code for an unknown scenario or a save that is not the scenario's, else null.
    /// </summary>
    static int? StartBenchmark(GameOptions game, WorldOptions world)
    {
        if (game.Benchmark is not { } tier) return null;

        if (BenchmarkSpec.Find(game.BenchmarkScenario) is not { } scenario)
        {
            string known = string.Join(", ", BenchmarkSpec.Scenarios.Select(s => s.Id));
            Console.Error.WriteLine($"--benchmark-scenario {game.BenchmarkScenario}: no such scenario (known: {known})");
            return BenchmarkSpec.UnknownScenarioExit;
        }

        bool low = tier == QualityTiers.LowPreset;
        bool windowed = game.Renderer != BenchmarkSpec.Metal;
        world.ApplyBenchmarkTier(low, QualityTiers.NeedsRayQueries(tier), BenchmarkSpec.TextureQuality(tier), windowed);
        return scenario.Save is null ? null : SaveDigest.Check(game.Load!, scenario);
    }

    /// <summary>
    /// The options that only work with <c>--screenshot</c>: an exit code when one is given without it.
    /// </summary>
    static int? CheckScreenshotOptions(GameOptions game, WorldOptions world)
    {
        if (game.UiShowcase && world.Screenshot is null)
        {
            Console.Error.WriteLine("--ui-showcase needs --screenshot <path>.");
            return 2;
        }
        if (game.TitlePreview && world.Screenshot is null)
        {
            Console.Error.WriteLine("--title-preview needs --screenshot <path>.");
            return 2;
        }
        return null;
    }

    /// <summary>
    /// The options that need a picture, refused with <c>--no-gpu</c>, and <c>--listen</c>, which needs it: an exit code when one is wrong.
    /// </summary>
    static int? CheckNoGpuOptions(GameOptions game, WorldOptions world)
    {
        if (game.Listen is not null && !world.NoGpu)
        {
            Console.Error.WriteLine("--listen runs in the headless loop: add --no-gpu.");
            return 2;
        }

        if (!world.NoGpu) return null;

        string? needsPicture = world.Screenshot is not null ? "--screenshot" : game.Benchmark is not null ? "--benchmark" : null;
        if (needsPicture is null) return null;

        Console.Error.WriteLine($"--no-gpu draws nothing: drop {needsPicture} (--headless draws offscreen on a GPU).");
        return 2;
    }

    /// <summary>
    /// Where the world loads when the command line names no place: round the title's view when booting to the title, else The Hub.
    /// </summary>
    static void PlaceDefaultView(GameOptions game, WorldOptions world)
    {
        // Booting to the Meitou title: the world is loaded round the title's view, which it shows first (docs/engine.md).
        bool toTitle = game.TitlePreview || world.Screenshot is null && !game.NewGame && game.Load is null && !game.Continue && game.Sandbox == 0
            && !game.Duel && game.Battle is null && !game.NoPopulation && (game.Connect is null || game.Bots > 0);
        game.BootsToTitle = toTitle && world.Screenshot is null;
        if (world.X is null && world.Zone is null && world.Town is null && toTitle) (world.X, world.Z) = TitleComposition.Focus;
        if (world.X is null && world.Zone is null && world.Town is null) world.Town = "The Hub";
    }

    /// <summary>
    /// The Kenshi install, asked for at a prompt when it isn't configured; null (with the message printed) when there is none.
    /// </summary>
    static GameInstall? LocateInstall()
    {
        var install = GameInstall.Locate();
        if (install is null)
            using (GameConsole.ForPrompt()) install = GameInstall.LocateOrAsk();
        if (install is null)
            Console.Error.WriteLine($"Kenshi install not found: set {GameInstall.EnvironmentVariable} or create {GameInstall.LocalConfigFile}.");
        return install;
    }

    /// <summary>
    /// <c>--mods-cfg</c> (or <c>MEITOU_MODS_CFG</c>): reads the enabled mods from that file; an exit code when it is missing. <c>--benchmark</c>:
    /// no mods at all.
    /// </summary>
    static int? UseModsCfg(GameOptions game)
    {
        // The launcher benchmark runs on the base data alone: no data or code mods, whatever mods.cfg, --mods-cfg or MEITOU_MODS_CFG say.
        if (game.Benchmark is not null)
        {
            ModList.UseNoMods();
            return null;
        }

        try
        {
            var modsCfg = game.ModsCfg ?? Environment.GetEnvironmentVariable("MEITOU_MODS_CFG");
            if (!string.IsNullOrEmpty(modsCfg)) ModList.UseModsCfg(modsCfg);
        }
        catch (FileNotFoundException e)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }
        return null;
    }

    /// <summary>
    /// <c>--data-check</c>: prints every game data and level file problem of the load order; the exit code (0 none, 1 some).
    /// </summary>
    static int CheckData(GameInstall install)
    {
        var checkedDb = Data.GameDatabase.Load(Data.LoadOrder.FromInstall(install));
        var levels = Data.World.WorldLevelData.Load(install, includeInteriors: true);
        var levelProblems = levels.Problems();
        Console.WriteLine($"load order: {string.Join(", ", checkedDb.Files)}");
        foreach (var (what, issues) in new[] { ("game data", checkedDb.Issues), ("world levels", levelProblems) })
        {
            Console.WriteLine($"{what}: {issues.Count} problems");
            foreach (var issue in issues) Console.WriteLine($"  {issue.Kind}: {issue}");
        }
        int overridden = levels.Issues.Count - levelProblems.Count;
        Console.WriteLine($"world levels: {overridden} records a later layer defines again (how layers replace placements; not problems)");
        return checkedDb.Issues.Count + levelProblems.Count == 0 ? 0 : 1;
    }

    /// <summary>
    /// On a first start (no graphics settings and no preset saved yet, <see cref="TakesFirstPreset"/>): takes the quality preset that suits this
    /// computer (<see cref="HardwareProbe.ProbeInChild"/>) as the saved one, so <see cref="RestoreTextureQuality"/> sizes the textures for it and
    /// the start applies it (Settings.QualityTiers.ApplySavedPreset), as a preset the launcher detected (docs/launcher.md "Graphics"). Saved
    /// settings are kept. A probe that fails, or finds no GPU or a software renderer (a driver to install: its Low would stay once it is),
    /// takes nothing: the start is as without it.
    /// </summary>
    static void ChooseFirstPreset(string[] args, GameOptions game, string[] rest, UserConfig config)
    {
        if (config.GraphicsPreset is not null || config.Graphics.Count > 0) return;
        if (!TakesFirstPreset(args, game, rest)) return;

        if (HardwareProbe.ProbeInChild() is not { } report)
        {
            Console.WriteLine("hardware  not detected (the probe did not finish): the quality preset stays the default");
            return;
        }

        bool taken = report.Gpu.Length > 0 && !report.Software;
        Console.WriteLine($"hardware  {report.Summary} ({(taken ? "first start: taken as the quality preset" : "not taken: the default stays")})");
        if (taken) config.GraphicsPreset = report.Preset;
    }

    /// <summary>
    /// Whether a first start takes the hardware's preset: a plain start, whose graphics are the saved settings' alone. Not a benchmark, a
    /// listing, a timed picture, <c>--low-end</c> or a look the command line chose, and not one whose command line has a world option
    /// (<paramref name="rest"/>: a graphics value the preset would set over, a picture, <c>--headless</c>, <c>--no-gpu</c>, <c>--gpu</c>), which
    /// starts as it did before.
    /// </summary>
    static bool TakesFirstPreset(string[] args, GameOptions game, string[] rest)
    {
        if (game.Benchmark is not null || game.BenchmarkBaseline || game.PlayBench is not null || game.LowEnd) return false;
        if (game.ListStarts || game.ShotAfter is not null || ChoosesLook(args)) return false;

        return rest.Length == 0;
    }

    /// <summary>
    /// The saved texture quality before the world loads, unless the command line chooses it for this run. When the saved settings name a quality
    /// preset (chosen in the launcher, not Custom), that preset's texture quality wins over the previously saved slider values so the terrain layer
    /// arrays are sized for it on the first start instead of after a second restart.
    /// </summary>
    static void RestoreTextureQuality(string[] args, GameOptions game, WorldOptions world, UserConfig config)
    {
        // The saved texture quality before the world loads: the terrain's layer arrays are sized from it once.
        // --texture-quality, --low-end and --benchmark-baseline choose it for this run instead.
        if (!args.Contains("--low-end") && !game.BenchmarkBaseline && game.Benchmark is null)
        {
            static int Clamp(float v) => Math.Clamp((int)MathF.Round(v), 0, Data.Textures.TextureQuality.Maximum);
            bool globalFlag = args.Contains("--texture-quality");
            int preset = SavedQualityPreset(config, args);

            if (!globalFlag && PresetOrSavedQuality(preset, WorldFrame.TextureQualitySlider, config, Clamp) is { } legacyQuality)
                world.TextureQuality = legacyQuality;

            if (!globalFlag && !args.Contains("--character-texture-quality")
                && PresetOrSavedQuality(preset, WorldFrame.CharacterTextureQualitySlider, config, Clamp) is { } savedChar)
                world.CharacterTextureQuality = savedChar;

            if (!globalFlag && !args.Contains("--terrain-texture-quality")
                && PresetOrSavedQuality(preset, WorldFrame.TerrainTextureQualitySlider, config, Clamp) is { } savedTerrain)
                world.TerrainTextureQuality = savedTerrain;

            if (!globalFlag && !args.Contains("--object-texture-quality")
                && PresetOrSavedQuality(preset, WorldFrame.ObjectTextureQualitySlider, config, Clamp) is { } savedObject)
                world.ObjectTextureQuality = savedObject;
        }

        ReadSavedWaterSizes(world, config, args);
    }

    /// <summary>
    /// Whether the command line chooses the look for this run (<c>--meitou</c>, <c>--faithful</c>): the saved switches and preset are then not
    /// applied, as switches it moved would read as another preset.
    /// </summary>
    internal static bool ChoosesLook(string[] args) => args.Any(a => a is "--meitou" or "--faithful");

    /// <summary>
    /// The saved quality preset index when <see cref="UserConfig.GraphicsPreset"/> names a tier (not Custom) and the command line does not override
    /// the look; -1 otherwise. Matches <see cref="Settings.QualityTiers.ApplySavedPreset"/>.
    /// </summary>
    static int SavedQualityPreset(UserConfig config, string[] args)
    {
        if (ChoosesLook(args)) return -1;

        int preset = Array.IndexOf(Settings.QualityTiers.PresetNames, config.GraphicsPreset);
        return preset is >= 0 and < Settings.QualityTiers.CustomPreset ? preset : -1;
    }

    /// <summary>
    /// The texture quality for <paramref name="slider"/> from <paramref name="preset"/> (when non-negative and the tier sets it), else from
    /// <paramref name="config"/>'s saved graphics dictionary; null when neither sets it.
    /// </summary>
    static int? PresetOrSavedQuality(int preset, string slider, UserConfig config, Func<float, int> clamp)
    {
        if (preset >= 0
            && Settings.QualityTiers.PresetSliders.FirstOrDefault(p => p.Label == slider) is { } row
            && Settings.QualityTiers.TableValue(row, preset) is { } value)
        {
            return clamp(value);
        }

        return config.Graphics.TryGetValue(slider, out float saved) ? clamp(saved) : null;
    }

    /// <summary>
    /// Sets the world up for the scene the options ask for (a sandbox, the duel, a battle, a new game, a save) and runs the game; the exit code.
    /// </summary>
    static int RunGame(GameInstall install, GameOptions game, string[] rest, WorldOptions world, UserConfig config, SplashWindow? splash)
    {
        if (game.Battle is not null && (game.NewGame || game.NoPopulation || game.Load is not null || game.Duel || game.Sandbox > 0))
        {
            Console.Error.WriteLine("--battle makes its own characters: drop --new-game, --no-population, --load, --duel and --sandbox "
                + "(--battle-map sandbox is its flat floor).");
            return 2;
        }
        if (game.Sandbox > 0 || game.Battle is not null && game.BattleFlat) return RunFlatSandbox(install, game, world, config, splash);
        if (game.TerrainSandbox is { } field && PlaceTerrainSandbox(game, field, rest, world) is { } terrainExit) return terrainExit;
        if (game.Duel && PlaceDuel(game, rest, world) is { } duelExit) return duelExit;
        if (game.Battle is not null) PlaceBattle(game, rest, world);

        // The game data is read with the code mods' data phase (docs/modding.md "Data phase").
        var dataPhase = new ModDataPhase(install);
        Data.GameDatabase? db = null;
        Data.Gameplay.NewGameStart? start = null;
        if ((game.ListStarts || game.NewGame) && PrepareNewGame(install, dataPhase, game, rest, world, out db, out start) is { } startExit)
            return startExit;
        if (LoadStartSave(game, world, out var save) is { } loadExit) return loadExit;
        Replica.ReplicaConnection? replica = null;
        game.PlayerId ??= config.Multiplayer?.PlayerId;   // a join plays as the Multiplayer window's name, an invite's too
        if (game.Connect is not null && Replica.ReplicaStart.Connect(install, game, dataPhase, world, out db, out replica) is { } connectExit)
            return Multiplayer.GameRelaunch.ReturnToTitle(connectExit, Replica.ReplicaStart.Failure);

        // Interactive: the host reads the world behind its loading screen (docs/engine.md "Loading"); a picture reads it first.
        if (world.Screenshot is null)
        {
            var sceneHost = new GameHost(install, null!, new AssetLocator(install), world, game, config, start)
            {
                StartSave = save, Splash = splash, DataPhase = dataPhase, Replica = replica,
                LoadScene = () => WorldFrame.Load(install, world, db, dataPhase.LoadData),
            };
            return RunGame(sceneHost);
        }
        using var scene = WorldFrame.Load(install, world, db, dataPhase.LoadData);
        if (scene is null) return 1;
        return RunGame(new GameHost(install, scene, new AssetLocator(install), world, game, config, start)
        {
            StartSave = save, DataPhase = dataPhase, Replica = replica,
        });
    }

    /// <summary>
    /// Runs the game; its exit code, or, when a replica's server connection ended it, the title with the reason (<see cref="GameHost.ReplicaEndReason"/>,
    /// exit code 3 where the title is not started).
    /// </summary>
    static int RunGame(GameHost host)
    {
        int exitCode = host.Run();
        return host.ReplicaEndReason is { } reason ? Multiplayer.GameRelaunch.ReturnToTitleAfterPlay(3, reason) : exitCode;
    }

    /// <summary>
    /// The animation sandbox (and a <c>--battle-map sandbox</c> battle): no world, a flat floor; runs the game and returns its exit code.
    /// </summary>
    static int RunFlatSandbox(GameInstall install, GameOptions game, WorldOptions world, UserConfig config, SplashWindow? splash)
    {
        // The animation sandbox: no world, a flat floor (docs/simulation.md "Sandbox"). The real game data is still loaded for the characters and
        // animations.
        var dataPhase = new ModDataPhase(install);
        var db = dataPhase.LoadData();
        (world.NoTextures, world.NoObjects, world.NoFoliage, world.NoWater, world.NoFogFeatures,
            world.WaterReflection, world.DistantZones) = (true, true, true, true, true, 0, 0);
        world.Post.Ssao = false;   // SSAO bands a perfectly flat floor; the Tab panel can turn it back on
        world.NoParticles = true;   // no weather or map effects to show (the effect library and every map placer would be read)
        world.Clouds ??= 0;   // no cloud layer: the volume march and the cloud shadows skip at density 0
        world.Weather ??= "Default";   // clear; the scheduler would roll the weather of the world region under the floor
        world.Distance ??= game.Battle is null ? 70 : 150;
        world.Pitch ??= 22;
        world.Yaw ??= 35;
        using var flat = WorldFrame.LoadFlat(world, db);
        return new GameHost(install, flat, new AssetLocator(install), world, game, config, null) { Splash = splash, DataPhase = dataPhase }.Run();
    }

    /// <summary>
    /// <c>--terrain-sandbox</c>: the empty world round <paramref name="field"/>; an exit code when other scene options are given with it.
    /// </summary>
    static int? PlaceTerrainSandbox(GameOptions game, (float X, float Z) field, string[] rest, WorldOptions world)
    {
        // The terrain sandbox (docs/render-terrain.md "Texture field"): the empty world round the spot, its ground the field of every ground
        // texture.
        if (game.NewGame || game.Load is not null || game.Duel || game.Battle is not null)
        {
            Console.Error.WriteLine("--terrain-sandbox is an empty world: drop --new-game, --load, --duel and --battle.");
            return 2;
        }
        game.NoPopulation = true;
        (world.X, world.Z, world.Town, world.Zone) = (field.X, field.Z, null, null);
        GroundRelief.FieldCentre = new Vector2(field.X, field.Z);
        GroundRelief.FieldCliffs = game.TerrainSandboxCliffs;
        (world.NoFoliage, world.NoObjects) = (true, true);   // the ground alone: no grass, rocks or scattered objects over the tiles
        world.Weather ??= "Default";
        if (!rest.Contains("--time")) world.Hour = 10;
        world.Distance ??= 250;
        world.Pitch ??= game.TerrainSandboxCliffs ? 10 : 30;
        if (game.TerrainSandboxCliffs) world.Yaw ??= 180;   // from below the face, looking up it (it faces −Z)
        return null;
    }

    /// <summary>
    /// <c>--duel</c>: the world and camera round the duel's spot; an exit code when other scene options are given with it.
    /// </summary>
    static int? PlaceDuel(GameOptions game, string[] rest, WorldOptions world)
    {
        // The trailer duel (docs/simulation.md "Duel"): the world round its spot at sunset, clear, the camera low beside the pair looking into
        // the sun.
        if (game.NewGame || game.NoPopulation)
        {
            Console.Error.WriteLine("--duel makes its own two characters: drop --new-game and --no-population.");
            return 2;
        }
        var spot = game.DuelAt is { } at ? new Vector2(at.X, at.Z) : DuelScenario.DuelSpot;
        (world.X, world.Z, world.Town) = (spot.X, spot.Y, null);
        if (!rest.Contains("--time")) world.Hour = DuelScenario.DuelHour;
        world.Weather ??= "Default";
        world.Distance ??= 90;
        world.Pitch ??= 8;
        world.Yaw ??= 90;   // looking west into the sunset, the pair left and right
        return null;
    }

    /// <summary>
    /// <c>--battle</c> on the map: the world and camera round the battle's spot.
    /// </summary>
    static void PlaceBattle(GameOptions game, string[] rest, WorldOptions world)
    {
        // The battle on the map (docs/simulation.md "Battle"): the world round its spot, with no towns; the camera across the two blocks.
        var spot = game.BattleAt is { } at ? new Vector2(at.X, at.Z) : BattleScenario.BattleSpot;
        (world.X, world.Z, world.Town) = (spot.X, spot.Y, null);
        world.Distance ??= 150;
        world.Yaw ??= 90;
        if (!rest.Contains("--time")) world.Hour = BattleScenario.BattleHour;
    }

    /// <summary>
    /// <c>--list-starts</c> and <c>--new-game</c>: loads the game data and either lists the starts or finds the chosen one and puts the world
    /// round its place; an exit code when the run ends here.
    /// </summary>
    static int? PrepareNewGame(GameInstall install, ModDataPhase dataPhase, GameOptions game, string[] rest, WorldOptions world,
        out Data.GameDatabase? db, out Data.Gameplay.NewGameStart? start)
    {
        db = dataPhase.LoadData();
        var starts = Data.Gameplay.NewGameStart.LoadAll(db);
        start = null;
        if (game.ListStarts)
        {
            PrintStarts(starts);
            return 0;
        }
        start = Data.Gameplay.NewGameStart.Find(starts, game.NewGameName ?? Data.Gameplay.NewGameStart.DefaultName);
        if (start is null)
        {
            Console.Error.WriteLine($"No start '{game.NewGameName ?? Data.Gameplay.NewGameStart.DefaultName}'; --list-starts shows them.");
            return 2;
        }
        if (game.NoPopulation)
        {
            Console.Error.WriteLine("--new-game needs the population (it is the player's squad); drop --no-population.");
            return 2;
        }
        // Load the world round the place the squad will stand: the start's town drawn with the world's seed, as StartPlayer draws it.
        var at = Simulation.Population.PopulationSystem.StartPlace(
            Simulation.Population.PopulationData.Create(db, Data.World.WorldLevelData.Load(install).Towns()), game.Seed, start).Centre;
        (world.X, world.Z) = (at.X, at.Y);
        world.Town = null;
        if (!rest.Contains("--time")) world.Hour = (float)Simulation.Session.GameClock.DefaultStartHour;
        Console.WriteLine($"new game  {start.Name}: {start.Money} cats, {start.Squad.Count} squad link(s), at {at.X:0}, {at.Y:0}");
        return null;
    }

    /// <summary>
    /// <c>--list-starts</c>: one line per start, by name.
    /// </summary>
    static void PrintStarts(IEnumerable<Data.Gameplay.NewGameStart> starts)
    {
        foreach (var s in starts.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            string towns = s.ForceStartPos ? "fixed position" : s.Towns.Count + " town(s)";
            Console.WriteLine($"{s.Name,-28} {s.Money,7} cats  {s.Squad.Count} squad links  {towns}");
        }
    }

    /// <summary>
    /// <c>--load</c>: reads the save into <paramref name="save"/> (null without the option) and puts the world round its camera; an exit code
    /// when it can't.
    /// </summary>
    static int? LoadStartSave(GameOptions game, WorldOptions world, out Data.Save.SaveGame? save)
    {
        save = null;
        if (game.Load is not { } folder) return null;

        if (game.NewGame || game.NoPopulation || game.Duel)
        {
            Console.Error.WriteLine("--load starts in the save: drop --new-game, --no-population and --duel.");
            return 2;
        }
        try
        {
            save = Data.Save.SaveGame.Load(folder);
        }
        catch (Exception e) when (e is IOException or FormatException or ArgumentException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"--load {folder}: {e.Message}");
            return 1;
        }
        // The world round the saved camera; the load then puts the camera on the player's leader (GameHost.FinishQuickLoad).
        var at = save.Camera.Position;
        (world.X, world.Z, world.Town, world.Zone) = (at.X, at.Z, null, null);
        return null;
    }

    /// <summary>
    /// <c>--continue</c>: puts the newest save into <see cref="GameOptions.Load"/>; an exit code when it can't.
    /// </summary>
    static int? ContinueSave(GameOptions game, GameInstall install)
    {
        if (game.Load is not null)
        {
            Console.Error.WriteLine("--continue picks the save itself: drop --load.");
            return 2;
        }

        var newest = SaveModList.Scan(SaveModList.Roots(install)).FirstOrDefault();
        if (newest is null)
        {
            Console.Error.WriteLine("--continue: no save found.");
            return 1;
        }

        Console.WriteLine($"continue  {newest.Name} ({newest.Source}, {newest.ModifiedUtc.ToLocalTime():g})");
        game.Load = newest.Folder;
        return null;
    }
}
