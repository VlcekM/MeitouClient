using System.Diagnostics;
using Meitou.Content;
using Meitou.Data.Ogre;
using Meitou.Game.Audio;
using Meitou.Game.DevTools;
using Meitou.Game.DevTools.Agents;
using Meitou.Game.Editor;
using Meitou.Game.Effects;
using Meitou.Game.Host;
using Meitou.Game.Host.Input;
using Meitou.Game.Host.WorldSync;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Sky;
using Meitou.Game.Rendering.Terrain;
using Meitou.Game.Scenarios;
using Meitou.Game.Title;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Session;

namespace Meitou.Game;

/// <summary>
/// The game loop: a real-time control tick (<see cref="FixedStepClock"/>, 30 Hz by default) runs the input actions, the camera rig and pause/speed; a
/// game-time simulation tick (<see cref="SimulationClock"/>) advances the game clock; each displayed frame draws the camera interpolated between the
/// last two ticks at the display rate.
/// </summary>
sealed partial class GameHost(
    GameInstall install, WorldScene scene, AssetLocator assets, WorldOptions o, GameOptions g, UserConfig config, Data.Gameplay.NewGameStart? start)
{
    #region Inputs

    // Primary-constructor parameters the feature classes read.
    /// <summary>
    /// The game install.
    /// </summary>
    internal readonly GameInstall Install = install;
    /// <summary>
    /// Writes the player's screenshots on a worker; finished when the game ends.
    /// </summary>
    internal readonly ScreenshotWriter Screenshots = new(install.Root);
    /// <summary>
    /// The world's data and level (replaced when the host reads it itself).
    /// </summary>
    internal WorldScene Scene = scene;
    /// <summary>
    /// Finds the game's asset files.
    /// </summary>
    internal readonly AssetLocator Assets = assets;
    /// <summary>
    /// The world and renderer options of the command line.
    /// </summary>
    internal readonly WorldOptions WorldOptions = o;
    /// <summary>
    /// The game's own options of the command line.
    /// </summary>
    internal readonly GameOptions GameOptions = g;
    /// <summary>
    /// The player's settings (<c>meitou.user.json</c>).
    /// </summary>
    internal readonly UserConfig Config = config;
    /// <summary>
    /// The scene the host read itself (<see cref="LoadScene"/>), disposed with it; null when it was given.
    /// </summary>
    internal WorldScene? OwnedScene;

    /// <summary>
    /// The save the run starts in (<c>--load</c>), loaded at the end of <see cref="GameBoot.Boot"/> through the menu's load path; null for a new world.
    /// </summary>
    public Data.Save.SaveGame? StartSave { get; init; }

    /// <summary>
    /// The connection of the server the game plays on: a <c>--connect</c> run's, made and seated before the scene loaded, or one joined from the title
    /// (<see cref="Multiplayer.ServerSessions"/>, which also clears it on leaving); null while the game shows a world of its own.
    /// </summary>
    internal Host.Replica.ReplicaConnection? Replica { get; set; }

    /// <summary>
    /// The replication hub of a <c>--server --listen</c> run, for its operator's moderation commands (docs/replication.md "Moderation"); null in any
    /// other run.
    /// </summary>
    internal Host.ServerHubHost? ServerHub { get; set; }

    /// <summary>
    /// Why the replica's link ended during the run, which ends the run (<see cref="RunStopping"/>); null while it holds and in a game with no replica.
    /// </summary>
    internal string? ReplicaEndReason { get; private set; }

    /// <summary>
    /// Reads the world in the interactive run, on a worker behind the loading screen (the host owns the scene then); null: the scene was given.
    /// </summary>
    public Func<WorldScene?>? LoadScene { get; init; }

    /// <summary>
    /// The native splash shown since the program started; closed when the game window first shows.
    /// </summary>
    public IDisposable? Splash { get; init; }

    /// <summary>
    /// How the session's game data was read, with the code mods' data phase (docs/modding.md "Data phase"); null: read without one.
    /// </summary>
    internal Meitou.Modding.ModDataPhase? DataPhase { get; init; }

    #endregion

    #region Features

    /// <summary>
    /// Desktop activity for this process, shared across world changes.
    /// </summary>
    internal readonly DiscordPresence Discord = new();

    // The features, each a class of its own taking the host (made first in Run).
    /// <summary>
    /// The game loop: the window, the device, the input and the frames.
    /// </summary>
    internal GameLoop GameLoop = null!;
    /// <summary>
    /// Loading screens, step progress and background-load frames.
    /// </summary>
    internal LoadingHost Loader = null!;
    /// <summary>
    /// Scene load staging, warm-up pacing, sky arrival and new-world settle.
    /// </summary>
    internal SceneTransitions Transitions = null!;
    /// <summary>
    /// Shared input helpers for both loops.
    /// </summary>
    internal HostInput Input = null!;
    /// <summary>
    /// Between-tick world notices, event logs and ahead-tick spike notes.
    /// </summary>
    internal WorldNews News = null!;
    /// <summary>
    /// Drawn camera sync, picking view, simulation focus/view cone and camera leash.
    /// </summary>
    internal CameraSync CameraSync = null!;
    /// <summary>
    /// World, renderer, session, bindings and start/save boot sequence.
    /// </summary>
    internal GameBoot BootHost = null!;
    /// <summary>
    /// Host data and callback wiring for <see cref="PlayerInterface"/>.
    /// </summary>
    internal PlayerInterfaceServices InterfaceServices = null!;
    /// <summary>
    /// Rendered world frame pipeline, clocks, effects and dynamic tick-ahead.
    /// </summary>
    internal WorldFrameRunner FrameRunner = null!;
    /// <summary>
    /// The game's sound.
    /// </summary>
    internal GameSound Sound = null!;
    /// <summary>
    /// The title screen's world.
    /// </summary>
    internal TitleScreen TitleScreen = null!;
    /// <summary>
    /// Leaving for the main menu and starting a new game.
    /// </summary>
    internal NewGameLaunch NewGame = null!;
    /// <summary>
    /// Quicksave, quickload, import and the autosave.
    /// </summary>
    internal GameSaves Saves = null!;
    /// <summary>
    /// The code mods.
    /// </summary>
    internal GameMods Modding = null!;
    /// <summary>
    /// Joining a server from the title, and leaving it, in this process.
    /// </summary>
    internal Multiplayer.ServerSessions Servers = null!;
    /// <summary>
    /// Recording, rolling instant-replay buffering, standalone playback, and Photo Mode live rewind.
    /// </summary>
    internal Host.Replays.ReplayHost Replays = null!;
    /// <summary>
    /// Modal Replays browser dialog opened from the Title and Pause menus.
    /// </summary>
    internal Host.Replays.ReplaysDialog ReplaysDialog = null!;
    /// <summary>
    /// The battle scenario (<c>--battle</c>).
    /// </summary>
    internal BattleScenario Battle = null!;
    /// <summary>
    /// The trailer duel (<c>--duel</c>).
    /// </summary>
    internal DuelScenario Duel = null!;
    /// <summary>
    /// The animation sandbox (<c>--sandbox</c>).
    /// </summary>
    internal SandboxScenario Sandbox = null!;

    /// <summary>
    /// The player's construction sites from the snapshot to the renderer, the navmesh and the lamps.
    /// </summary>
    internal BuildingSync BuildingSync = null!;
    /// <summary>
    /// The crops of the player's farms.
    /// </summary>
    internal FarmCrops FarmCrops = null!;
    /// <summary>
    /// The bought houses and the ruins under the renderer.
    /// </summary>
    internal TownChanges TownChanges = null!;
    /// <summary>
    /// The shop signs under the renderer.
    /// </summary>
    internal ShopSignSync ShopSigns = null!;
    /// <summary>
    /// The loose items on the ground.
    /// </summary>
    internal GroundItemSync GroundItemSync = null!;
    /// <summary>
    /// The interior view of the buildings holding a player character.
    /// </summary>
    internal InteriorView Interiors = null!;
    /// <summary>
    /// The weather the simulation reads.
    /// </summary>
    internal WeatherFeed WeatherFeed = null!;
    /// <summary>
    /// The item icons Meitou draws.
    /// </summary>
    internal ItemIconFiles ItemIconFiles = null!;
    /// <summary>
    /// The character draw list, portrait requests and interpolated character places.
    /// </summary>
    internal CharacterFeed Characters = null!;
    /// <summary>
    /// Navmesh zone streaming, caching, repath coalescing and gate region codes.
    /// </summary>
    internal NavStreamer NavStreamer = null!;

    /// <summary>
    /// The blood on the ground.
    /// </summary>
    internal BloodDecals BloodDecals = null!;
    /// <summary>
    /// The birds.
    /// </summary>
    internal Birds Birds = null!;
    /// <summary>
    /// The flying and lying debris (bursts, limbs, bolts).
    /// </summary>
    internal Debris Debris = null!;
    /// <summary>
    /// Meitou decapitation's falling heads and spurts.
    /// </summary>
    internal Decapitation Decapitation = null!;
    /// <summary>
    /// The corpse flies.
    /// </summary>
    internal CorpseFlies CorpseFlies = null!;
    /// <summary>
    /// The animations' dust kicks on dry ground.
    /// </summary>
    internal DryGroundEffects DryGround = null!;
    /// <summary>
    /// The animations' ground effects in the water and puddles.
    /// </summary>
    internal GroundSplashes Splashes = null!;
    /// <summary>
    /// The ground trails and real body-contact imprints.
    /// </summary>
    internal GroundTrails Trails = null!;
    /// <summary>
    /// The posed bodies' water wakes.
    /// </summary>
    internal WaterWakes Wakes = null!;
    /// <summary>
    /// Nearby characters and animals parting grass blades.
    /// </summary>
    internal GrassBenders GrassBenders = null!;

    /// <summary>
    /// The character editor's host side.
    /// </summary>
    internal CharacterEditorHost CharacterEditor = null!;

    /// <summary>
    /// Live NPC and inventory item dye previews for the Meitou UI Faction tab.
    /// </summary>
    internal FactionDyePreviewHost FactionDyePreview = null!;

    /// <summary>
    /// The live preview of the custom start's selected character.
    /// </summary>
    internal CustomStartPreviewHost CustomStartPreview = null!;

    /// <summary>
    /// The level editor's host side.
    /// </summary>
    internal LevelEditorHost LevelEditorHost = null!;

    /// <summary>
    /// The debug menu (F10).
    /// </summary>
    internal DebugMenu DebugMenu = null!;
    /// <summary>
    /// The debug views over the world.
    /// </summary>
    internal DebugOverlays DebugOverlays = null!;
    /// <summary>
    /// The outposts' build limit rings in build mode.
    /// </summary>
    internal Building.TownRangeRing TownRangeRing = null!;
    /// <summary>
    /// The dev console.
    /// </summary>
    internal DevConsoleHost DevConsoleHost = null!;
    /// <summary>
    /// The agent control channel (debug only).
    /// </summary>
    internal AgentChannel AgentChannel = null!;
    /// <summary>
    /// The agent control channel's play commands.
    /// </summary>
    internal AgentPlay AgentPlay = null!;
    /// <summary>
    /// The agent control channel's seat commands.
    /// </summary>
    internal AgentSeats AgentSeats = null!;
    /// <summary>
    /// The agent control channel's latency measurement.
    /// </summary>
    internal AgentLatency AgentLatency = null!;
    /// <summary>
    /// The agent control channel's town commands.
    /// </summary>
    internal AgentTowns AgentTowns = null!;
    /// <summary>
    /// The agent control channel's dialogue command.
    /// </summary>
    internal AgentDialogue AgentDialogue = null!;
    /// <summary>
    /// The agent control channel's world commands.
    /// </summary>
    internal AgentWorld AgentWorld = null!;
    /// <summary>
    /// The agent control channel's world-event counter.
    /// </summary>
    internal AgentEvents AgentEvents = null!;
    /// <summary>
    /// The agent control channel's graphics commands.
    /// </summary>
    internal AgentGraphics AgentGraphics = null!;
    /// <summary>
    /// The agent control channel's interior view, lamp and render debug commands.
    /// </summary>
    internal AgentInterior AgentInterior = null!;
    /// <summary>
    /// The agent control channel's spawn debug commands.
    /// </summary>
    internal AgentSpawns AgentSpawns = null!;
    /// <summary>
    /// The play benchmark (<c>--play-bench</c>).
    /// </summary>
    internal PlayBench PlayBench = null!;
    /// <summary>
    /// The <c>--screenshot</c> runs.
    /// </summary>
    internal ScreenshotScenes ScreenshotScenes = null!;
    /// <summary>
    /// The feedback button's host side.
    /// </summary>
    internal FeedbackCapture FeedbackCapture = null!;

    /// <summary>
    /// Makes the feature classes; first in <see cref="Run"/>, before anything reads them.
    /// </summary>
    void CreateFeatures()
    {
        GameLoop = new(this);
        Loader = new(this);
        Transitions = new(this);
        Input = new(this);
        News = new(this);
        CameraSync = new(this);
        BootHost = new(this, start);
        InterfaceServices = new(this);
        FrameRunner = new(this);
        Sound = new(this);
        TitleScreen = new(this);
        NewGame = new(this);
        Saves = new(this);
        Modding = new(this);
        Servers = new(this);
        Replays = new(this);
        ReplaysDialog = new(this);
        if (!GameOptions.Server) SteamSession.JoinHandler = Servers.JoinFriend;   // a friend's join plays in this game
        Battle = new(this);
        Duel = new(this);
        Sandbox = new(this);

        BuildingSync = new(this);
        FarmCrops = new(this);
        TownChanges = new(this);
        ShopSigns = new(this);
        GroundItemSync = new(this);
        Interiors = new(this);
        WeatherFeed = new(this);
        ItemIconFiles = new(this);
        Characters = new(this);
        NavStreamer = new(this);

        BloodDecals = new(this);
        Birds = new(this);
        Debris = new(this);
        Decapitation = new(this);
        CorpseFlies = new(this);
        DryGround = new(this);
        Splashes = new(this);
        Trails = new(this);
        Wakes = new(this);
        GrassBenders = new(this);

        CharacterEditor = new(this);
        FactionDyePreview = new(this);
        CustomStartPreview = new(this);
        LevelEditorHost = new(this);

        DebugMenu = new(this);
        DebugOverlays = new(this);
        TownRangeRing = new(this);
        DevConsoleHost = new(this);
        AgentChannel = new(this);
        AgentPlay = new(this);
        AgentTowns = new(this);
        AgentDialogue = new(this);
        AgentSeats = new(this);
        AgentLatency = new(this);
        AgentWorld = new(this);
        AgentEvents = new(this);
        AgentGraphics = new(this);
        AgentInterior = new(this);
        AgentSpawns = new(this);
        PlayBench = new(this);
        ScreenshotScenes = new(this);
        FeedbackCapture = new(this);
    }

    #endregion

    #region World state

    /// <summary>
    /// The session the game shows: a world's (<see cref="WorldSession"/>) or a server's replica; its clocks, camera rig and input. Disposed with the host
    /// (Run).
    /// </summary>
    internal ClientSession Session = null!;

    /// <summary>
    /// The session as a world's: what the saves, loads, scenes, editors and the server's hub do. Throws on a replica, which has no world; the code
    /// that asks it is host-only (docs/replication.md "Remaining direct World uses").
    /// </summary>
    internal WorldSession LocalSession =>
        Session as WorldSession ?? throw new InvalidOperationException("this session has no world: it is a replica's");

    /// <summary>
    /// The world of a session that has one; null on a replica. For the host's own bookkeeping (the profiler, the logs) that a replica simply lacks.
    /// </summary>
    internal World? LocalWorld => (Session as WorldSession)?.World;

    /// <summary>
    /// Whether the storages' own put and take levels count (<see cref="Simulation.World.StorageLevelsApply"/>): the Meitou UI's setting, so by this
    /// game's UI mode; always on a server, whose players each have a UI of their own.
    /// </summary>
    internal bool StorageLevelsCount => GameOptions.Listen is not null || Player.UiMode == Data.Ui.UiMode.Meitou;
    /// <summary>
    /// The action log the session's worlds follow characters with (log_actions.txt; <c>--action-log</c>, F10 "Action log").
    /// </summary>
    internal readonly Host.ActionLogHost ActionLogs = new();
    /// <summary>
    /// The dedicated server's anonymous combat data (<c>--combat-data</c>); null without it.
    /// </summary>
    internal Host.CombatData? CombatData;
    /// <summary>
    /// The world's population system; null without population.
    /// </summary>
    internal Simulation.Population.PopulationSystem? Population;

    // The game data the world was built from, kept to build the next world of a quickload (GameSaves).
    /// <summary>
    /// The population's data.
    /// </summary>
    internal Simulation.Population.PopulationData? PopData;

    /// <summary>
    /// The Hub by its placement's record, independent of the display language.
    /// </summary>
    internal Simulation.Population.TownSite? HubSite => PopData?.Sites.FirstOrDefault(t => t.Record.Id == "18919-Newwworld.mod");

    /// <summary>
    /// The towns' placements of the data, for the saves.
    /// </summary>
    internal IReadOnlyList<Meitou.Data.World.TownPlacement> TownPlacements = [];

    /// <summary>
    /// The level data, for the zone files and town handles of a save (null in the sandbox and the duel).
    /// </summary>
    internal Meitou.Data.World.WorldLevelData? SaveLevels;

    /// <summary>
    /// The walkability the simulation's systems read (the navmesh, else the terrain).
    /// </summary>
    internal IWalkability? SimWalkability;
    /// <summary>
    /// The characters' skeletons, for the ragdolls.
    /// </summary>
    internal Data.Characters.CharacterRigs? CharacterRigs;
    /// <summary>
    /// The ragdolls' collision geometry; disposed with the host.
    /// </summary>
    internal Simulation.Navigation.RagdollGeometry? RagdollGeometry;
    /// <summary>
    /// The navmesh system; null without one; disposed with the host.
    /// </summary>
    internal Simulation.Navigation.NavSystem? Nav;
    /// <summary>
    /// The animations' lengths, for the simulation.
    /// </summary>
    internal Data.Gameplay.AnimationLengths? AnimationLengths;
    /// <summary>
    /// The animation library, for the simulation.
    /// </summary>
    internal Data.Gameplay.AnimationLibrary? AnimationLibrary;

    /// <summary>
    /// The player's interface.
    /// </summary>
    internal PlayerInterface Player = null!;
    /// <summary>
    /// The player's squad in the world; null without one.
    /// </summary>
    internal Simulation.Factions.Squad? PlayerSquad;

    /// <summary>
    /// The camera the world is drawn with.
    /// </summary>
    internal WorldCamera Camera = null!;
    /// <summary>
    /// The render options.
    /// </summary>
    internal WorldRenderOptions Render = null!;
    /// <summary>
    /// Photo mode's hour of day, drawn in place of the game clock's (the sun, sky, stars and lamps follow it; the clock, the weather and the
    /// simulation do not); null outside photo mode or while it shows the game's own time.
    /// </summary>
    internal float? PhotoHour;
    /// <summary>
    /// Photo mode is on: the right button turns the view like the Orbit action.
    /// </summary>
    internal bool PhotoLook;
    /// <summary>
    /// The photo mode (null before the interactive loop makes it).
    /// </summary>
    internal Host.Photo.PhotoMode? Photo;
    /// <summary>
    /// The real time since the host was made.
    /// </summary>
    internal readonly Stopwatch RealTime = Stopwatch.StartNew();

    /// <summary>
    /// The seconds <see cref="EffectSeconds"/> has held back (paused or slowed), and the clock it last read.
    /// </summary>
    double _effectHeld, _effectAt;

    /// <summary>
    /// The server world epoch last seen on a replica session (0: none yet); a change while connected bumps <see cref="Host.GameSaves.WorldEpoch"/>
    /// so character draw keys, traced structures and debris trails do not collide across a server reload.
    /// </summary>
    long _replicaEpoch;

    /// <summary>
    /// The next frame is saved as a screenshot (the Screenshot action).
    /// </summary>
    internal bool ScreenshotRequested;

    // The interactive run's animation clock (foliage sway, clouds, water): the frame steps, which are exact while the cinema records; off, the
    // real time.
    /// <summary>
    /// The frame steps' seconds.
    /// </summary>
    internal double AnimSeconds;
    /// <summary>
    /// The animation clock runs on <see cref="AnimSeconds"/> instead of the real time.
    /// </summary>
    internal bool AnimClock;

    // Profile of the interactive run (printed by --quit-after).
    /// <summary>
    /// The world's advance summed (ms).
    /// </summary>
    internal double AdvanceTotal;

    // --quit-after keeps the exposed menu's frame pacing separate from covered loading work.
    /// <summary>
    /// The menu frames' summed and longest time (seconds).
    /// </summary>
    internal double MenuFrameSeconds, MenuLongestFrame;
    /// <summary>
    /// The menu frames, and those that were slow.
    /// </summary>
    internal long MenuFrames, MenuSlowFrames;

    /// <summary>
    /// The clock of the ambient motion drawn outside the simulation (the foliage's sway, the birds): the frames' clock (real time without one) at the
    /// simulation's rate, still while that is paused and faster or slower with its speed, as the water and the particles are (the frame's game time).
    /// The title screen feeds the sway its own clock.
    /// </summary>
    internal double EffectSeconds
    {
        get
        {
            double now = AnimClock ? AnimSeconds : RealTime.Elapsed.TotalSeconds;
            double rate = Session.Simulation.IsPaused ? 0 : Session.Simulation.Speed;
            _effectHeld += (now - _effectAt) * (1 - rate);
            _effectAt = now;
            return now - _effectHeld;
        }
    }

    /// <summary>
    /// Keeps <see cref="Host.GameSaves.WorldEpoch"/> moving when a connected server reloads or restarts its world without swapping the client's
    /// session, so character draw keys and per-world effect caches never collide with the previous world.
    /// </summary>
    internal void SyncReplicaEpoch()
    {
        if (Replica is null)
        {
            _replicaEpoch = 0;
            return;
        }

        long epoch = Session.Epoch;
        if (_replicaEpoch == epoch) return;

        if (_replicaEpoch != 0)
        {
            Saves.WorldEpoch++;
            Characters.ResetWorld();
        }

        _replicaEpoch = epoch;
    }

    /// <summary>
    /// Applies the active equipment dye mode: the connected server's rule while playing on a server, otherwise the player's local setting.
    /// </summary>
    internal void SyncGearDyeMode() =>
        Data.Gameplay.ItemColours.ApplyMode(Replica is not null ? Session.CurrentSnapshot.Rules.DyeAllGear : Config.LocalGearDyeMode());

    /// <summary>
    /// Notifies the Metal platform split after a new world settled.
    /// </summary>
    internal void NotifyWorldSettled() => OnWorldSettled();

    /// <summary>
    /// The Metal host's hook after a new world settled (GameHost.Metal.cs); nothing elsewhere.
    /// </summary>
    partial void OnWorldSettled();

    #endregion

    #region Renderer services

    /// <summary>
    /// The world's renderers; null in a <c>--no-gpu</c> run (<see cref="HeadlessGameLoop"/>), where the <c>Active*</c> services below stand in.
    /// </summary>
    internal WorldGpu Gpu = null!;
    /// <summary>
    /// NVIDIA Streamline (DLSS frame generation); null when not loaded.
    /// </summary>
    internal Rendering.Upscalers.Streamline? Streamline;
    /// <summary>
    /// NVIDIA NGX (DLSS); null when not loaded.
    /// </summary>
    internal Rendering.Upscalers.Ngx? Ngx;

    /// <summary>
    /// This run uses the native Metal loop: the shared world object exists, but its Vulkan post/loading path does not drive it.
    /// </summary>
    internal bool MetalRenderer = false;   // set by the Metal loop (GameHost.Metal.cs, macOS builds only)

    // Fallback services for a host whose renderers are not in WorldGpu yet (the shared title, audio and save code asks through these).
    /// <summary>
    /// The weather.
    /// </summary>
    WorldWeather? _fallbackWeather = null;
    /// <summary>
    /// The object renderer for a host without one in <see cref="Gpu"/>.
    /// </summary>
    WorldObjectRenderer? _hostObjects = null;
    /// <summary>
    /// The foliage renderer for a host without one in <see cref="Gpu"/>.
    /// </summary>
    FoliageRenderer? _hostFoliage = null;
    /// <summary>
    /// The character renderer for a host without one in <see cref="Gpu"/>.
    /// </summary>
    CharacterRenderer? _hostCharacters = null;
    /// <summary>
    /// The lamps for a host without them in <see cref="Gpu"/>.
    /// </summary>
    WorldLamps? _hostLamps = null;
    /// <summary>
    /// The ground height for a host without a terrain in <see cref="Gpu"/>.
    /// </summary>
    Func<float, float, float>? _hostGround = null;
    /// <summary>
    /// The effect groups of a host without a particle renderer (<c>--no-gpu</c>).
    /// </summary>
    Rendering.Particles.HeadlessEffects? _hostEffects = null;
    /// <summary>
    /// The buildings of a host without an object renderer (<c>--no-gpu</c>).
    /// </summary>
    HeadlessObjects? _hostSpace = null;

    /// <summary>
    /// The weather drawn: the renderer's, else the fallback.
    /// </summary>
    internal WorldWeather? ActiveWeather => Gpu is null ? _fallbackWeather : Gpu.Weather ?? _fallbackWeather;
    /// <summary>
    /// The object renderer: the renderer's, else the fallback.
    /// </summary>
    internal WorldObjectRenderer? ActiveObjects => Gpu is null ? _hostObjects : Gpu.Objects ?? _hostObjects;
    /// <summary>
    /// The buildings as the game asks about them: the object renderer, else a <c>--no-gpu</c> run's (<see cref="HeadlessObjects"/>).
    /// </summary>
    internal IObjectSpace? ObjectSpace => ActiveObjects is { } objects ? objects : _hostSpace;
    /// <summary>
    /// The foliage renderer: the renderer's, else the fallback.
    /// </summary>
    internal FoliageRenderer? ActiveFoliage => Gpu is null ? _hostFoliage : Gpu.Foliage ?? _hostFoliage;
    /// <summary>
    /// The character renderer: the renderer's, else the fallback.
    /// </summary>
    internal CharacterRenderer? ActiveCharacters => Gpu is null ? _hostCharacters : Gpu.Characters ?? _hostCharacters;
    /// <summary>
    /// The lamps: the renderer's, else the fallback.
    /// </summary>
    internal WorldLamps? ActiveLamps => Gpu is null ? _hostLamps : Gpu.Lamps ?? _hostLamps;
    /// <summary>
    /// The ground height at a point: the fallback's, else the terrain's (0 without a renderer).
    /// </summary>
    internal float ActiveGround(float x, float z) => _hostGround?.Invoke(x, z) ?? (Gpu is null ? 0 : Gpu.Terrain.HeightAt(x, z));
    /// <summary>
    /// The world's effect groups (the weather's, the placers', the buildings'): the particle renderer's, else the <c>--no-gpu</c> run's.
    /// </summary>
    internal Rendering.Particles.IEffectGroups? ActiveEffects => Gpu is null ? _hostEffects : Gpu.Particles;
    /// <summary>
    /// The level's building effects are still being read: a building's own set before they are in would be put back by them.
    /// </summary>
    internal bool LevelEffectsPending => Gpu is null ? _hostEffects?.BuildingEffectsPending == true : Gpu.BuildingEffects is not null;

    /// <summary>
    /// The <c>--no-gpu</c> loop's weather, ground, effect groups and buildings, kept as the host's own (<see cref="ActiveWeather"/>,
    /// <see cref="ActiveGround"/>, <see cref="ActiveEffects"/>, <see cref="ObjectSpace"/>).
    /// </summary>
    internal void KeepCpuWorld(WorldWeather? weather, Func<float, float, float> ground, Rendering.Particles.HeadlessEffects? effects,
        HeadlessObjects? objects) =>
        (_fallbackWeather, _hostGround, _hostEffects, _hostSpace) = (weather, ground, effects, objects);

    #endregion

    #region Run

    /// <summary>
    /// Runs the game: the features, then the Metal loop, a screenshot run or the game loop; the world, the navmesh, the ragdolls and an owned scene
    /// are disposed after. Returns the exit code.
    /// </summary>
    /// <summary>
    /// Whether the loop ends this frame: the control channel's quit, or the replica's link gone (a kick, the server stopped, the network lost), whose
    /// reason is logged and kept in <see cref="ReplicaEndReason"/> once; a game that goes back to its title instead (<see cref="Servers"/>) runs on.
    /// </summary>
    internal bool RunStopping()
    {
        if (DevConsoleHost.ControlQuit) return true;
        if (Replica is not { Ended: true } replica) return false;
        if (Servers.TakeEndedLink(replica)) return false;

        if (ReplicaEndReason is null)
        {
            ReplicaEndReason = replica.EndReason;
            Console.WriteLine($"replica   {ReplicaEndReason}");
        }

        return true;
    }

    public int Run()
    {
        CreateFeatures();
        Modding.InstallLightingHooks();
        Modding.InstallCharacterSurfaceHooks();
        ActionLogs.Scope = WorldOptions.ActionLog;
        try
        {
            if (WorldOptions.NoGpu) return new HeadlessGameLoop(this).Run();
#if MEITOU_METAL
            if (GameOptions.Renderer == "metal") return Metal();
#endif
            if (GameOptions.Renderer != "vulkan")
            {
                Console.Error.WriteLine($"the {GameOptions.Renderer} renderer is macOS only.");
                return 2;
            }

            return WorldOptions.Screenshot is not null ? ScreenshotScenes.Screenshot() : GameLoop.Run();
        }
        catch (ListenFailedException e)
        {
            Console.Error.WriteLine($"{e.Service,-10}cannot listen: {e.Message}");
            return HeadlessGameLoop.ListenFailedExit;
        }
        finally
        {
            Screenshots.Finish();
            AgentChannel.Socket?.Dispose();
            Sound.DisposeAudio();
            Discord.Dispose();
            TitleScreen.DisposeTitleScene();
            ReplaysDialog?.Dispose();
            Replays?.Dispose();
            Session?.Dispose();   // a replica's says goodbye to its server
            Servers?.AwaitHostedServerAtExit();
            ActionLogs.Dispose();
            CombatData?.Dispose();
            Nav?.Dispose();
            BootHost?.Dispose();
            RagdollGeometry?.Dispose();
            OwnedScene?.Dispose();
        }
    }

    /// <summary>
    /// Both backends open the title for a preview or an interactive launch without a chosen world or server connection.
    /// </summary>
    internal bool OpensOnTitle(bool interactive)
    {
        if (GameOptions.TitlePreview) return true;

        bool startAsked = start is not null || StartSave is not null || Replica is not null || GameOptions.Replay is not null
            || Sandbox.IsSandbox || Duel.IsDuel || Battle.IsBattle;
        return interactive && !startAsked && !GameOptions.NoPopulation;
    }

    #endregion

}
