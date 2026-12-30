using System.Diagnostics;
using System.Numerics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Data.World;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Display;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Rendering.Particles;
using Meitou.Game.Rendering.Upscalers;
using Meitou.Game.Settings;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Editing;
using Meitou.Simulation.Population;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Saving;
using Meitou.Simulation.Session;
using EngineButton = Meitou.Game.Host.Input.MouseButton;
using EngineKey = Meitou.Game.Host.Input.Key;

namespace Meitou.Game.Host;

/// <summary>
/// Boots the world, renderers, session, bindings, player interface, character renderer and initial start or save (docs/engine.md "Host and loading").
/// </summary>
sealed class GameBoot(GameHost host, NewGameStart? start) : IDisposable
{
    #region Boot

    /// <summary>
    /// The far cadence (docs/simulation.md "Far cadence"): a character far from the camera and from every player character steps once in this
    /// many ticks.
    /// </summary>
    internal const int FarTickPeriod = 4;

    /// <summary>
    /// The install's heightmap as the world was made, which the world in play reads when a terrain patch changes the ground under its characters;
    /// opened on the first change.
    /// </summary>
    TerrainHeightmap? _terrainGround;

    /// <summary>
    /// Boots the world: the simulation's data read on a worker while the renderers are made a step at a time, then the session and the player.
    /// </summary>
    internal void Boot(VulkanDisplay display, bool interactive)
    {
        PrepareStart();

        // The simulation's data (the navmesh system, the towns' homes, the population's data and systems) is read on a worker while the renderer is
        // made here, a step at a time with a loading frame between the steps (docs/engine.md "Loading").
        var simulation = Task.Run(() => BootSimulation(StartHeights(), interactive));
        CreateRenderer(display, interactive);
        if (host.GameOptions.GraphicsStudio is not null) Scenarios.GraphicsStudio.Setup(host);

        host.Loader.LoadingStep("people");
        var (walkability, systems, constants) = host.Loader.AwaitLoading(simulation);

        host.Loader.LoadingStep("world");
        CreateSession(host.Gpu.Terrain.HeightAt, walkability, systems, constants);
        BootPlayer(display.Context, interactive);
    }

    /// <summary>
    /// Boots the world without a graphics device (<c>--no-gpu</c>, <see cref="HeadlessGameLoop"/>): the simulation's side of <see cref="Boot"/>,
    /// the session on the host's ground (<see cref="GameHost.ActiveGround"/>) and the player, with no renderer, loading screen or overlay.
    /// </summary>
    internal void BootWithoutGpu()
    {
        PrepareStart();
        var (walkability, systems, constants) = BootSimulation(StartHeights(), interactive: true);
        SetUpCamera();
        CreateSession(host.ActiveGround, walkability, systems, constants);
        BootPlayer(null, interactive: true);
    }

    /// <summary>
    /// The start's options before the boot: the weather schedule's first day, and <c>--crowd</c> as the game's simulated characters.
    /// </summary>
    void PrepareStart()
    {
        host.WorldOptions.Day ??= (int)GameClock.DefaultStartDay;   // the weather schedule starts on the clock's first day (--day moves both)

        // --crowd in the game: simulated characters (SpawnCrowd), not the viewer's posed harness, which would take the renderer's place.
        host.Sandbox.Crowd = host.WorldOptions.Crowd;
        host.WorldOptions.Crowd = 0;
    }

    /// <summary>
    /// The simulation's ground at the start: the scene's window and whole-world grid under the terrain patches (any thread).
    /// </summary>
    GroundHeights StartHeights() =>
        new(host.Scene.Window, host.Scene.Coarse, host.Scene.CoarseSize, WorldFrame.CoarseStep, TerrainEditLayer.Shared);

    /// <summary>
    /// Lets the session's world move the characters standing on ground a terrain patch changes (docs/game/terrain-patches.md,
    /// <see cref="Simulation.Ground.WorldTerrain.Ground"/>); the worlds loaded after it keep the reader.
    /// </summary>
    internal void FollowTerrainGround() =>
        host.LocalSession.World.Terrain.Ground = (x, z, patches) => (_terrainGround ??= OpenTerrainGround()).HeightAt(x, z, patches);

    /// <summary>
    /// The simulation's side of <see cref="Boot"/>, on a worker (it reads the game data and the scene's level data and makes no GPU resource): the
    /// world's content (<see cref="WorldBoot"/>), the code mods and the systems. Returns the walkability, the systems and the game constants for
    /// the session.
    /// </summary>
    internal (IWalkability Walkability, IReadOnlyList<ITickSystem> Systems, GameConstants? Constants) BootSimulation(
        GroundHeights heights, bool interactive)
    {
        // The simulation samples the CPU heightmap (immutable, any thread), not the renderer's terrain.
        IWalkability walkability = new OpenGroundWalkability(heights.HeightAt);
        IReadOnlyList<ITickSystem> systems = [];
        GameConstants? constants = null;   // parsed once: the body factory's, else for the clock alone

        if (!host.GameOptions.NoPopulation && host.Scene.Database is { } gameDb)
        {
            // The sandbox, the duel and the battle walk on open ground (the heightmap): the sandbox has no world, and the duel's spot may be a
            // navmesh island the build prunes. None has towns: their own characters are the only ones.
            bool ownCharactersOnly = host.Sandbox.IsSandbox || host.Duel.IsDuel || host.Battle.IsBattle;
            var levels = ownCharactersOnly ? null : host.Scene.Objects?.Levels ?? WorldBoot.LoadLevels(host.Install, gameDb);
            var boot = WorldBoot.Load(BootOptions(gameDb, heights, levels));
            KeepWorldContent(boot, levels);
            host.Modding.StartMods(gameDb, boot.Data);
            walkability = host.SimWalkability = boot.Walkability;

            constants = boot.Data.Bodies.Constants;

            // A replica has no world: the server runs the population and the systems, the game keeps the content and the navmesh for its own picks.
            if (host.Replica is null)
            {
                var difficulty = StartDifficulty();
                host.Saves.Difficulty = difficulty;
                var built = host.Saves.BuildSystems(interactive, boot.Data, difficulty);
                host.Population = built.Population;
                if (host.Nav is not null) host.Population!.ZoneGate = zone => host.Nav.Walkability.World.Contains(zone);

                host.Saves.SnapshotPlayerTowns();
                systems = built.Systems;
            }
        }

        host.Modding.StartDeferredWarmup();
        return (walkability, systems, constants);
    }

    /// <summary>
    /// The game clock with sunrise, sunset and days per year from the CONSTANTS record (defaults without data).
    /// </summary>
    internal static GameClock GameClockFor(GameConstants? c, double startHour, long startDay)
    {
        if (c is null) return new GameClock(startHour, startDay);

        return new GameClock(startHour, startDay, sunrise: c.Sunrise, sunset: c.Sunset, daysPerYear: c.DaysPerYear);
    }

    /// <summary>
    /// The install's controls.cfg as the defaults, then the config's changes over them, then the code mods' key actions; skipped lines are reported on
    /// the console.
    /// </summary>
    internal static void UseSavedBindings(InputBindings bindings, GameInstall install, UserConfig config, IReadOnlyList<ModKeyAction> modActions)
    {
        bindings.UseGameControls(GameControls.Read(install.Root, out var problems));
        foreach (var problem in problems) Console.Error.WriteLine($"controls.cfg binding skipped: {problem}");
        foreach (var problem in bindings.ApplySaved(config.Bindings)) Console.Error.WriteLine($"config    binding skipped: {problem}");
        foreach (var problem in bindings.UseModActions(modActions, config.ModBindings)) Console.WriteLine($"mods      key action: {problem}");
    }

    /// <inheritdoc/>
    public void Dispose() => _terrainGround?.Dispose();

    /// <summary>
    /// Makes the world's renderers (a step at a time between loading frames), the camera and the render options.
    /// </summary>
    void CreateRenderer(VulkanDisplay display, bool interactive)
    {
        var context = display.Context;
        host.Gpu = WorldFrame.CreateGpu(context, host.Install, host.Scene, host.Assets, host.WorldOptions, interactive,
            host.Loader.LoadingStep, host.Loader.AwaitLoading);
        if (!host.WorldOptions.NoParticles)
            host.TitleScreen.TitleParticleFactory = () => ParticleRenderer.Create(context, host.Assets, host.Gpu.Particles?.Library);
        if (host.Gpu.Post is { } vendorPost)
            vendorPost.UpscalerFactory = VendorUpscalers.Factory(context, host.Streamline, host.Ngx);

        SetUpCamera();
    }

    /// <summary>
    /// The camera and the render options the command line asks for.
    /// </summary>
    void SetUpCamera()
    {
        (host.Camera, host.Render) = WorldFrame.Setup(host.Scene, host.WorldOptions);
        host.Render.Grid = host.Battle.IsFlat;
    }

    /// <summary>
    /// Opens the install's heightmap without patches.
    /// </summary>
    TerrainHeightmap OpenTerrainGround() => TerrainHeightmap.OpenBase(TerrainHeightmap.PathOf(host.Install));

    /// <summary>
    /// The simulation threads when the user config sets none: a server's (<see cref="ServerScaling.ThreadsFor"/>), else half the cores, 1 to 8.
    /// </summary>
    static int SimulationThreads(ServerScaling? server) =>
        server?.ThreadsFor(Environment.ProcessorCount) ?? Math.Clamp(Environment.ProcessorCount / 2, 1, 8);

    /// <summary>
    /// The ground and the walkability the boot made the first session on, which the sessions that replace it take too (a server joined or left,
    /// <see cref="Multiplayer.ServerSessions"/>).
    /// </summary>
    internal (Func<float, float, float> Ground, IWalkability Walkability) SessionBase { get; private set; }

    /// <summary>
    /// Makes the world session on the ground <paramref name="heightAt"/> (both loops), or the replica session of a <c>--connect</c> run.
    /// </summary>
    internal void CreateSession(Func<float, float, float> heightAt, IWalkability walkability, IReadOnlyList<ITickSystem> systems,
        GameConstants? constants)
    {
        SessionBase = (heightAt, walkability);
        if (host.Replica is { } replica)
        {
            host.Session = MakeReplicaSession(replica, heightAt, walkability, bindings: null);
            ConfigureSession();
            return;
        }

        host.Session = MakeWorldSession(heightAt, walkability, systems, constants, bindings: null);
        ConfigureWorldSession();
    }

    /// <summary>
    /// A world session on the ground <paramref name="heightAt"/>: its clock from the game constants (read from the data when the population did not),
    /// its simulation settings and systems; <paramref name="bindings"/> are the session's it replaces (null: new ones).
    /// </summary>
    internal WorldSession MakeWorldSession(Func<float, float, float> heightAt, IWalkability walkability, IReadOnlyList<ITickSystem> systems,
        GameConstants? constants, InputBindings? bindings)
    {
        constants ??= host.Scene.Database is { } clockDb ? GameConstants.FromDatabase(clockDb) : null;
        var clock = GameClockFor(constants, host.WorldOptions.Hour, host.WorldOptions.Day ?? GameClock.DefaultStartDay);

        var server = host.GameOptions.ServerSettings();
        var settings = new WorldSettings
        {
            Seed = host.GameOptions.Seed,
            Threads = Math.Max(1, host.Config.SimThreads ?? SimulationThreads(server)),
            Sunrise = (float)clock.Sunrise,
            Sunset = (float)clock.Sunset,
            FarTickPeriod = FarTickPeriod,
            Server = server,
            ChatLocalRadius = host.GameOptions.ChatLocalRadius,
            ChristmasParts = host.Config.ChristmasMask,
            ChristmasSchedule = () => host.Config.ChristmasMask,
        };
        host.Duel.WorldSettings = settings;

        var bounds = (host.Scene.X0, host.Scene.Z0, host.Scene.X1, host.Scene.Z1);
        return new WorldSession(host.Scene.Focus, bounds, heightAt, host.WorldOptions.Hour, host.Config.TickRate, bindings,
            clock: clock, simulation: settings, systems: systems, walkability: walkability);
    }

    /// <summary>
    /// Applies the world switches, ground item limit, action log, terrain patch ground and fast speeds before the shared session setup.
    /// </summary>
    internal void ConfigureWorldSession()
    {
        WorldSwitch.ApplyAll(host.Config, host.LocalSession.World);
        host.FrameRunner.SyncAutoSlowshift();
        host.LocalSession.GroundItemLimit = host.Config.GroundItemLimit;
        host.LocalSession.World.GroupTravel = host.Config.GroupTravel;
        host.LocalSession.World.ActionLog = host.ActionLogs.Log;
        if (host.ServerHub?.Economy is { } economy)
        {
            host.LocalSession.World.Economy = economy;
            economy.Attach(host.LocalSession.World);
        }
        FollowTerrainGround();
        host.Session.Simulation.SetFastSpeeds(host.Config.FastSpeed, host.Config.FastestSpeed);
        ConfigureSession();
    }

    /// <summary>
    /// The replica session over <paramref name="connection"/>, which is seated and has its first frame: the server's clocks and snapshots, the client's
    /// camera on the ground <paramref name="heightAt"/>, its picks on <paramref name="walkability"/> and the effects it derives itself;
    /// <paramref name="bindings"/> are the session's it replaces (null: new ones).
    /// </summary>
    internal Replica.ReplicaSession MakeReplicaSession(Replica.ReplicaConnection connection, Func<float, float, float> heightAt,
        IWalkability walkability, InputBindings? bindings)
    {
        var bounds = (host.Scene.X0, host.Scene.Z0, host.Scene.X1, host.Scene.Z1);
        connection.Mods = host.Modding.WorldExtensions;
        var session = new Replica.ReplicaSession(connection, host.Scene.Focus, bounds, heightAt, host.Config.TickRate, walkability, bindings);
        session.Derive(() => host.Scene.Database, () => host.AnimationLibrary);
        if (host.AnimationLibrary is { } library && host.AnimationLengths is { } lengths && host.PopData is { } animData)
            session.Animations = new ReplicaAnimations(library, lengths, host.CharacterRigs, animData.Bodies.Constants.AnimationBlendRate);

        if (host.CharacterRigs is { } rigs && host.PopData is { } data)
            session.Ragdolls = new ReplicaRagdolls(rigs, host.RagdollGeometry, data.BodyOptions, walkability);

        return session;
    }

    /// <summary>
    /// Rebinds the shared ragdoll geometry to the current session's cut rooms and sets the far cadence's near reach.
    /// Every drawn character steps every tick (docs/simulation.md "Far cadence"). The renderer is made later and its draw distance can change.
    /// </summary>
    internal void ConfigureSession()
    {
        if (host.RagdollGeometry is { } geometry) geometry.InsideCutInterior = host.Session.InsideCutRoom;

        float? rendererlessRange = host.Gpu is null ? GameplaySettings.NpcRange(host.Install) : null;
        host.Session.NearReach = () => NearReach(rendererlessRange);
        host.Session.ChristmasMask = () => host.Config.ChristmasMask;
        host.SyncGearDyeMode();
    }

    /// <summary>
    /// The level editor's services for a game with a world of its own, made once (they follow <see cref="GameHost.Session"/>); a replica has none, its
    /// world being the server's (<see cref="Editor.LevelEditorHost.OpenLevelEditor"/> refuses it).
    /// </summary>
    internal void ConfigureLevelEditor()
    {
        var panel = host.Player.LevelEditorPanel;
        panel.LevelHost = host.Replica is null ? panel.LevelHost ?? host.LevelEditorHost.MakeLevelEditorServices() : null;
    }

    /// <summary>
    /// The far cadence's near radii (plain and gigantic races): the character renderer's reach, or without a renderer (<c>--no-gpu</c>) the reach it
    /// would have at <paramref name="rendererlessRange"/>; null while a GPU run's renderer is not made yet.
    /// </summary>
    (float Near, float Gigantic)? NearReach(float? rendererlessRange)
    {
        float gigantic = Meitou.Data.Gameplay.Bodies.RaceData.GiganticDrawScale;
        if (host.ActiveCharacters is { } characters) return (characters.NearReach, characters.NearReachAt(gigantic));
        if (rendererlessRange is not { } range) return null;

        return (CharacterRenderer.NearReachOf(range, 1), CharacterRenderer.NearReachOf(range, gigantic));
    }

    /// <summary>
    /// Keeps what the world was loaded with for the renderers, the saves and the next world of a quickload.
    /// </summary>
    void KeepWorldContent(WorldBoot boot, WorldLevelData? levels)
    {
        host.Nav = boot.Nav;
        if (host.Nav is { } nav)
        {
            nav.Walkability.StreamsZones = true;   // LoadWantedZones streams in the zones routes ask for
            if (host.GameOptions is { Server: true, StopWithHost: false, NavBackgroundRebuild: true })
                nav.EnableBackgroundRebuild();
        }

        host.RagdollGeometry = boot.RagdollGeometry;
        host.CharacterRigs = boot.Rigs;
        host.AnimationLengths = boot.AnimationLengths;
        host.AnimationLibrary = boot.AnimationLibrary;
        host.PopData = boot.Data;
        host.TownPlacements = boot.Towns;
        host.SaveLevels = levels;
    }

    /// <summary>
    /// The per-world difficulty settings for a <c>--new-game</c> boot (<c>--world-setting</c>); defaults otherwise.
    /// </summary>
    Title.NewGameSettings StartDifficulty() =>
        host.GameOptions.NewGame && host.GameOptions.WorldSettings.Count > 0
            ? Title.NewGameSettings.FromArguments(host.GameOptions.WorldSettings)
            : new();

    /// <summary>
    /// The world's content as this scene loads it: its levels and the renderer's layouts, the body settings, and the nav zones reported to the host.
    /// </summary>
    WorldBootOptions BootOptions(GameDatabase gameDb, GroundHeights heights, WorldLevelData? levels) =>
        new(host.Install, gameDb, heights, host.Assets)
        {
            Levels = levels,
            Layouts = host.Scene.Objects?.Layouts,
            Bodies = BodyRates.Apply(host.Config, StartDifficulty().ApplyTo(BodyOptions.Default with
            {
                Dismemberment = host.Saves.Gameplay.Dismemberment,
                Decapitation = host.Config.Decapitation,
                AdvancedRagdolls = host.Config.AdvancedRagdolls,
            }), includeLimits: !host.GameOptions.Server),
            ZoneReady = ready => host.NavStreamer.NoteZoneReady(ready.Zone),
        };

    #endregion

    #region Boot: the player

    /// <summary>
    /// The rest of <see cref="Boot"/> once the session exists: bindings, the player's interface, the start (a new game's squad, the sandbox, the
    /// duel), the camera, a <c>--load</c> save.
    /// </summary>
    void BootPlayer(GpuContext? context, bool interactive)
    {
        var target = host.Camera.Target;
        MigrateBindings();

        host.Loader.LoadingStep("interface");
        CreatePlayer();
        host.Player.AdvancedOptions.NewGameOptions = host.Saves.Difficulty;
        if (context is not null) CreatePlayerOverlays(context);
        ConnectPicking();
        host.InterfaceServices.Configure(host.Player);
        ConfigureLevelEditor();
        ConfigureFrontend(interactive);

        LoadStartZones(interactive);
        target = PlaceStart(target, interactive);

        host.Loader.LoadingStep("characters");
        if (context is not null) CreateCharacterRenderer(context);
        PlaceCamera(target);
        LoadStartSave(interactive);

        if (interactive && context is not null)
        {
            host.Loader.LoadingStep("finishing");
            WorldFrame.FinishLoading(context);
            host.Loader.ReportLoading("start");
        }
    }

    /// <summary>
    /// Takes the install's controls.cfg and the config's bindings, then moves those of older saved configs off the keys the game has since given
    /// to other actions. An action the config explicitly saved is kept, so a later launch does not undo a player's choice.
    /// </summary>
    internal void MigrateBindings()
    {
        var bindings = host.Session.Bindings;
        UseSavedBindings(bindings, host.Install, host.Config, host.Modding.KeyActions);

        // Left Control orbits as the middle button does (mouse_rotate, FUN_1403636c0: only code 0x1d); older saved configs had the middle
        // button alone.
        if (!SavedByPlayer(InputAction.Orbit) && BoundOnlyTo(InputAction.Orbit, Binding.Of(EngineButton.Middle)))
            bindings.Set(InputAction.Orbit, EngineButton.Middle, EngineKey.LeftControl);

        // F12 is the profiler now (as in the viewer); older saved configs took it for the screenshot.
        if (!SavedByPlayer(InputAction.Screenshot) && BoundOnlyTo(InputAction.Screenshot, Binding.Of(EngineKey.F12)))
            bindings.Set(InputAction.Screenshot, EngineKey.F8, EngineKey.PrintScreen);

        // The profiler and debug menu were briefly on F10 and Insert; configs saved then go back to F12 and F10.
        if (!SavedByPlayer(InputAction.CycleProfiler) && !SavedByPlayer(InputAction.ToggleDebugMenu)
                && BoundOnlyTo(InputAction.CycleProfiler, Binding.Of(EngineKey.F10))
                && BoundOnlyTo(InputAction.ToggleDebugMenu, Binding.Of(EngineKey.Insert)))
        {
            bindings.Set(InputAction.CycleProfiler, EngineKey.F12);
            bindings.Set(InputAction.ToggleDebugMenu, EngineKey.F10);
        }

        // F9 is the game's quickload now (F5 quicksave); older saved configs took F9 for the fps counter, which is on Shift+F9 and unbound here.
        if (!SavedByPlayer(InputAction.ToggleFps) && BoundOnlyTo(InputAction.ToggleFps, Binding.Of(EngineKey.F9)))
            bindings.Set(InputAction.ToggleFps);

        // Tab is the game's change_squad, not the settings (they open from the Esc menu); older saved configs bound Tab to them.
        if (!SavedByPlayer(InputAction.ToggleSettings) && BoundOnlyTo(InputAction.ToggleSettings, Binding.Of(EngineKey.Tab)))
            bindings.Set(InputAction.ToggleSettings);
    }

    /// <summary>
    /// Whether an action is bound to that one binding alone.
    /// </summary>
    bool BoundOnlyTo(InputAction action, Binding binding) => host.Session.Bindings.Get(action).SequenceEqual([binding]);

    /// <summary>
    /// Whether the config explicitly saved <paramref name="action"/>: its file holds only changes, and names the action. The entries of a legacy file
    /// holding every action are defaults as often as choices, so they are left to the migrations.
    /// </summary>
    bool SavedByPlayer(InputAction action) =>
        !InputBindings.IsLegacyBindingList(host.Config.Bindings)
        && host.Config.Bindings.Keys.Any(k => string.Equals(k.Trim(), action.ToString(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Makes the player's interface with the config's settings (shared by Vulkan, headless and Metal).
    /// </summary>
    internal void CreatePlayer()
    {
        // Picks against the drawn terrain (the streamed fine window): the boot window's heights fall back to a 144-unit grid away from the start.
        // Without the renderer, the host's ground (the whole heightmap, --no-gpu).
        Func<float, float, float> pickGround = host.Gpu is null ? host.ActiveGround : host.Gpu.Terrain.HeightAt;
        host.Player = new PlayerInterface(host.Session, pickGround, host.Characters.DrawnPosition);
        host.Player.GameHotkeys.HostPanelClick = host.Input.KeyClick;
        host.Player.LoadUi(host.GameOptions.UiMode ?? host.Config.UiMode, host.Assets.Find);
        host.Player.MeitouMainMenu = host.GameOptions.MeitouMainMenu ?? host.Config.MeitouMainMenu;
        ApplyPlayerConfig(host.Player, host.Config, () => host.Gpu?.Guard?.Active == true);
    }

    /// <summary>
    /// Applies the user config's gameplay and interface settings to <paramref name="player"/> and the shared static visual toggles.
    /// </summary>
    internal static void ApplyPlayerConfig(PlayerInterface player, UserConfig config, Func<bool>? guardActive = null)
    {
        player.SpeedUnit = config.SpeedUnit;
        player.ShowNames = config.ShowNames;
        player.ShowModInformation = config.ShowModInformation;
        player.ItemComparison = config.ItemComparison;
        player.ItemComparisonDeltas = config.ItemComparisonDeltas;
        player.ShowWorldRoads = config.ShowWorldRoads;
        player.ShowTownLimits = config.ShowTownLimits;
        player.WorldMap.SingleplayerMapPins = config.SingleplayerMapPins;
        player.PlayerTagRange = config.PlayerTagRange;
        player.PlayerTagDots = config.PlayerTagDots;
        player.PortraitBar.HighlightIdlePortraits = config.HighlightIdlePortraits;
        player.Floaters = config.Floaters;
        player.GreyUnavailableVerbs = config.GreyUnavailableVerbs;
        player.NoAnimations = config.NoAnimations;
        player.FixLockpickLabel = config.FixLockpickLabel;
        player.FixDyingLabel = config.FixDyingLabel;
        player.FormationDrag = config.FormationDrag;
        player.SquadFormations = config.SquadFormations;
        player.LimitBuildMoveDistance = config.LimitBuildMoveDistance;
        player.FixBuildingWindowClear = config.FixBuildingWindowClear;
        player.FixFloaterRange = config.FixFloaterRange;
        player.FixReplaceTargetWindow = config.FixReplaceTargetWindow;
        player.FeedbackButtonInPlay = config.FeedbackButton;
        player.AdminHelpButtonInPlay = config.AdminHelpButton;
        player.FeedbackCheckActivity = config.FeedbackCheckActivity;
        if (guardActive is not null) player.MemoryWarning.GuardActive = guardActive;
        player.MemoryWarning.Enabled = config.MemoryWarning;
        player.Chat.Pings.Enabled = config.ChatPings;
        player.Frontend.FixLoadButton = config.FixLoadButton;
        player.BuildingSelection.DeselectBuildings = config.DeselectBuildings;
        player.BoxSelectInspects = config.BoxSelectInspects;
        player.AttackMove = config.AttackMove;
        player.InventoryWindows.AutoOpenBags = config.AutoOpenBags;
        GearBlood.KeptStains = config.KeptStains;
        BigHeadMode.Enabled = config.BigHeadMode;
        BigHeadMode.Wobble = config.BobbleheadWobble;
    }

    /// <summary>
    /// The overlays the player's interface draws with: the markers, the blood and trails, the outlines and the navmesh views.
    /// </summary>
    void CreatePlayerOverlays(GpuContext context)
    {
        host.Player.Markers = host.Gpu.Markers ??= MarkerRenderer.Create(context, host.Assets.Find);
        if (host.Player.Markers is { } markers) markers.Christmas = new ChristmasScene(host, markers.Models);
        host.BloodDecals.SetUpBlood(context);
        host.Trails.SetUpTrails(context);
        host.Gpu.HoverOutline ??= new HoverOutlineRenderer(context);
        host.Gpu.NavmeshOverlay ??= new NavmeshOverlayRenderer(context);
        host.DebugOverlays.NavOverlayRenderer = host.Gpu.NavmeshOverlay;
        host.Gpu.InspectorOverlay ??= new NavmeshOverlayRenderer(context);
        host.Gpu.TownRangeOverlay ??= new NavmeshOverlayRenderer(context);
    }

    /// <summary>
    /// What the interface's picks and visibility tests ask the drawn world: character meshes and heads, buildings, floors, doors, ground items.
    /// </summary>
    void ConnectPicking()
    {
        host.Player.Picking.MeshHit = (id, origin, direction) => host.ActiveCharacters?.RayHit(host.Characters.DrawKey(id), origin, direction);
        host.Player.Picking.BuildingMoveHit = (origin, direction, distance) =>
            host.ObjectSpace?.MoveHit(origin, direction, host.Interiors.ViewedFloorValue, distance);
        host.Player.Picking.CutGroundReach = (origin, direction, ground) => host.ActiveObjects?.CutGroundReach(origin, direction, ground);
        host.Player.Picking.SurfaceMoveHit = host.Interiors.SurfaceMoveHit;
        host.Player.Picking.CarrierHidden = host.Interiors.Carriers.Hides;
        host.Player.Picking.InteriorFaceHit = (origin, direction, distance) =>
            host.ObjectSpace?.FaceHit(origin, direction, host.Interiors.ViewedFloorValue, distance);
        host.Player.Picking.HasRooms = key => host.ObjectSpace?.InteriorFor(key) is not null;
        host.Player.Picking.SurfaceBelow = host.Interiors.SurfaceBelow;
        host.Player.Picking.ClosedBuildingHit = (origin, direction, distance, drawn, ownInside) =>
            host.ActiveObjects?.ClosedBuildingHit(origin, direction, distance, drawn, ownInside);
        host.Player.Picking.ShownInteriorHit = (origin, direction, distance) => host.ObjectSpace?.ShownInteriorHit(origin, direction, distance);

        host.Player.Floor = (() => host.Interiors.ViewedFloorValue, host.Interiors.StepFloor, () => host.Interiors.FloorBounds);
        host.Player.StealthView.HiddenInWorld = host.Interiors.HiddenIndoors.Contains;
        host.Player.StealthView.InClosedBuilding = host.Interiors.InClosedHull;
        host.Player.StealthView.DrawnHead = id => host.ActiveCharacters?.BonePosition(host.Characters.DrawKey(id), "Bip01 Head");
        host.Player.Furniture.AboveViewedFloor = host.Interiors.AboveViewedFloor;
        host.Player.Furniture.FloorAboveViewed = host.Interiors.FloorAboveViewed;
        host.Player.Furniture.CarrierSiteHidden = host.Interiors.Carriers.Sites.Contains;
        host.Player.Furniture.FloorHidden = host.Interiors.FloorHidden;
        host.Player.Furniture.DoorShape = (record, door) => host.Nav?.Walkability.DoorGeometry?.Shape(record, door) ?? [];

        host.Player.GroundItemPicks.GroundItemShape = host.GroundItemSync.GroundShape;
        host.Player.GroundItemPicks.GroundItemHidden = host.GroundItemSync.HiddenGround.Contains;
    }

    /// <summary>
    /// The menus' data: the sandbox keys, the save list, the credits, the data problems and the mod list (shared by Vulkan, headless and Metal).
    /// </summary>
    internal void ConfigureFrontendData()
    {
        if (host.Sandbox.IsSandbox) host.Player.ReservedKeys.UnionWith([Key.Z, Key.X, Key.C, Key.Y, Key.P, Key.G]);

        string credits = host.Assets.Find("credits.txt") is { } creditsFile ? File.ReadAllText(creditsFile) : "";
        host.Player.Frontend.ConfigureFrontend(host.Scene.Database,
            () => SaveCatalog.Scan(QuickSave.DefaultRoot, [host.Install.SaveDirectory, .. host.Install.UserSaveDirectories]), credits,
            () => host.Config.ContinueFolder(host.Install));

        int dataIssues = host.Scene.Database?.Issues.Count(i => i.IsProblem) ?? 0;
        host.Player.TitleMenu.DataProblems = dataIssues + (host.Scene.Objects?.Levels.Problems().Count ?? 0);
        if (host.Scene.Database is { } db)
        {
            host.Player.TitleMenu.Mods = ModReport.Build(host.Install, db, host.Modding.Mods?.Refused, host.Loader.Pictures);
            LogMods(host.Player.TitleMenu.Mods);
        }
    }

    /// <summary>
    /// The title and menus: the save list, the credits, the data problems and mod list, and the title itself when the run opens on it.
    /// </summary>
    void ConfigureFrontend(bool interactive)
    {
        ConfigureFrontendData();
        if (host.OpensOnTitle(interactive)) host.Player.Frontend.ShowTitle();
    }

    /// <summary>
    /// Logs the mod list the game data was loaded from: enabled (the names the list file gives), loaded (those whose .mod file was found), problems.
    /// </summary>
    static void LogMods(ModReport report)
    {
        string file = ModList.ModsCfgOverride ?? "data/mods.cfg";
        string problems = report.Problems == 1 ? "problem" : "problems";
        Console.WriteLine($"mods      {report.Enabled} enabled, {report.Loaded} loaded, {report.Problems} {problems}, from {file}");
    }

    /// <summary>
    /// Waits for the navmesh round the start when a new game's squad is placed on it or a still is taken: the squad stands on the mesh, and a still
    /// has its town at once (a cold build is about 2 s, then cached).
    /// </summary>
    void LoadStartZones(bool interactive)
    {
        if (host.Nav is null || host.StartSave is not null || host.Replica is not null || start is null && interactive) return;

        var watch = Stopwatch.StartNew();
        var zones = ZoneActivation.ZonesAround(host.Scene.Focus, 0);
        host.Loader.LoadingStep("navmesh");
        host.Loader.AwaitLoading(Task.WhenAll(zones.Select(z => (Task)host.Nav.LoadZone(z))));

        foreach (var z in zones)
            host.NavStreamer.NavZones[z] = Stopwatch.GetTimestamp();
        Console.WriteLine($"navmesh   {zones.Count} zone(s) round the start ready in {watch.ElapsedMilliseconds} ms");
    }

    /// <summary>
    /// Places the start's characters (a new game's squad, the sandbox, the duel, the battle, a <c>--crowd</c>) and returns where the camera
    /// looks first.
    /// </summary>
    Vector3 PlaceStart(Vector3 target, bool interactive)
    {
        if (host.Population is null) return target;

        if (start is not null)
        {
            host.LocalSession.World.Player.BanditsLoot = host.Saves.Difficulty.BanditsLoot;
            host.PlayerSquad = host.Population.StartPlayer(host.LocalSession.World, start);
            host.LocalSession.World.TellReady(new WorldStart(WorldStartKind.NewGame));
            var lead = host.LocalSession.World.Characters.Previous[host.PlayerSquad.Leader.Slot].Position;
            target = lead;
            Console.WriteLine($"player    {host.PlayerSquad.Members.Count} characters, leader at {lead.X:0}, {lead.Z:0}");

            // --new-game is a shortcut past the menus: the start's characters stay as rolled (the menu's New game opens the character editor); a
            // still keeps the creation open for the showcase's editor pictures, and a listening cooperative server keeps it open for the first player to join.
            bool coopServer = host.GameOptions.Server && host.GameOptions.Listen is not null
                && host.GameOptions.PlayerMode != Simulation.Player.PlayerMode.FreeClans;
            if (interactive && !coopServer)
                host.Session.Enqueue(new FinishCreation { Tick = host.Session.CommandTick });
        }

        if (host.Sandbox.IsSandbox) target = host.Sandbox.SandboxSpawn();
        if (host.Duel.IsDuel) target = host.Duel.DuelStart();
        if (host.Battle.IsBattle) target = host.Battle.BattleStart();
        if (!host.Sandbox.IsSandbox && host.Sandbox.Crowd > 0) host.Sandbox.SpawnCrowd(target, host.Sandbox.Crowd);

        return target;
    }

    /// <summary>
    /// Makes the character renderer (with population data and none yet), shared by Vulkan and Metal.
    /// </summary>
    internal void CreateCharacterRenderer(IGpuContext context)
    {
        if (host.Scene.Database is not { } characterDb || host.GameOptions.NoPopulation || host.Gpu.Characters is not null) return;

        host.Gpu.Characters = new CharacterRenderer(context, host.Install, characterDb, host.Assets, host.CharacterRigs, host.Gpu.TexFeedback)
        {
            DrawDistance = GameplaySettings.NpcRange(host.Install),
            Source = host.Characters.FillDrawList,
            Guard = host.Gpu.Guard,
            GeneratedLod = host.WorldOptions.CharacterLod,
            SkinShading = host.WorldOptions.SkinShading,
            Chars2 = host.WorldOptions.Chars2,
            SurfaceParts = host.WorldOptions.Chars2Parts,
            SkinRaces = host.Config.SkinRaces,
            EnhancedIcons = host.WorldOptions.MeitouIcons,
            // The frame clock DrawWorld gives the foliage sway: a recorded flight poses the same every take.
            PoseClock = () => host.AnimClock ? host.AnimSeconds : host.RealTime.Elapsed.TotalSeconds,
            SoakClock = () => host.Session.ShownGameSeconds,
            MotionClock = () => host.Session.ShownGameSeconds + (host.Photo?.MotionSeconds ?? 0),
            RainWetness = () => host.Gpu.Surfaces?.Wetness ?? 0,
            PoseModifiers = host.Modding?.Mods?.PoseModifiers,
        };
    }

    /// <summary>
    /// Places the strategy camera on <paramref name="target"/> with the command line's yaw, pitch and distance (else the game's start view), and
    /// sends the focus.
    /// </summary>
    void PlaceCamera(Vector3 target)
    {
        if (host.GameOptions.GraphicsStudio is not null)
        {
            Scenarios.GraphicsStudio.PlaceCamera(host);
            return;
        }
        var yaw = (host.WorldOptions.Yaw ?? 30) * MathF.PI / 180;
        var pitch = (host.WorldOptions.Pitch ?? KenshiCamera.InitialPitchDegrees) * MathF.PI / 180;
        var distance = host.WorldOptions.Distance ?? KenshiCamera.InitialDistance;
        host.Session.Camera.Place(new Vector2(target.X, target.Z), yaw, pitch, distance, target.Y);

        host.CameraSync.SendFocus();
        host.CameraSync.ApplyCamera(host.Session.Camera.Current);
        if (host.TitleScreen.TitleVisible) host.TitleScreen.ApplyTitleCamera();
        host.CameraSync.SendView();
    }

    /// <summary>
    /// Swaps in the <c>--load</c> save through the menu's load path and waits for its navmesh.
    /// </summary>
    void LoadStartSave(bool interactive)
    {
        if (host.GameOptions.Replay is { } replayPath)
        {
            host.Replays.OpenFile(replayPath);
            return;
        }
        if (host.StartSave is not { } save || host.GameOptions.Load is not { } folder) return;

        host.Saves.ReadingFolder = folder;
        var read = Task.FromResult(save);

        // Seed the save's runtime buildings, player towns, ruins, bought houses and terrain patches before loading the mesh round the player so the
        // initial load hits the on-disk cache with the final hash and seats characters on the real mesh.
        host.Loader.LoadingStep("navmesh");
        GameSaves.NavRollback? rollback = null;
        Task initialNav = host.PopData is not null
            ? host.Saves.PrepareSaveNavmesh(read, host.PopData, GameSaves.FirstPlayerPosition(save), out rollback)
            : host.Saves.NavmeshOfPlayer(read);
        host.Loader.AwaitLoading(initialNav);

        Task navmesh;
        string summary;
        try
        {
            navmesh = host.Saves.SwapInSave(read, interactive, out summary, rollback: rollback);
        }
        catch (SceneTransitions.SceneLoadFailed e)
        {
            throw new InvalidDataException($"--load {folder}: {e.Message}");
        }

        host.Loader.LoadingStep("navmesh");
        host.Loader.AwaitLoading(navmesh);
        host.Transitions.SettleNewWorld();
        host.Saves.FinishLoadNotice(summary);
        host.Saves.PauseAfterLoad();
    }

    #endregion
}
