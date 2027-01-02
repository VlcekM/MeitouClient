using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu.Shaders;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Title;
using Meitou.Simulation;

namespace Meitou.Game.Host;

/// <summary>
/// Loads between scenes (a new game, a loaded save, the main menu) under the loading screen (docs/engine.md "Loading"): a load is a list of stages
/// that run on this thread at frame boundaries, one per frame, each after a covered frame was drawn; a stage may hand back work to wait for (a
/// worker's read, the navmesh), and the frames go on drawing the loading screen while it runs. After the last stage, and after the start, the world
/// is drawn under the loading screen until its frames run smoothly (the first frames of a new place build pipelines and stream its terrain and
/// objects), so play starts on a smooth picture.
/// </summary>
sealed class SceneTransitions(GameHost host)
{
    /// <summary>
    /// After content is ready, gameplay's smooth-frame target and run, and the pacing limit (title too); the title requires <see
    /// cref="TitleSmoothRun"/>.
    /// </summary>
    const double SmoothFrame = 0.04, SmoothRun = 0.5, WarmLimit = 5;

    /// <summary>
    /// The title's smooth-frame run (seconds).
    /// </summary>
    const double TitleSmoothRun = 1;

    /// <summary>
    /// Seconds of the guard's pressure after which the content it holds back is not waited for: nothing new loads until the use falls (VramGuard), so
    /// on a card short of memory it may never come (as <c>WorldObjectRenderer.Settle</c>).
    /// </summary>
    const double GuardWait = 5;

    /// <summary>
    /// The seconds of pressure (<see cref="_guardSeconds"/>) after which the character editor's cover no longer waits for the bar behind it (engine
    /// choice: with 1500 MB the bar comes after 10 s, with 1100 MB never).
    /// </summary>
    const double BarWait = 15;

    /// <summary>
    /// Seconds the warm-up has run.
    /// </summary>
    double _warmSeconds;

    /// <summary>
    /// The warm-up's seconds at which the next "still preparing" report is logged.
    /// </summary>
    double _nextWarmReport;

    /// <summary>
    /// Seconds of the warm-up the VRAM guard has held its pressure, breaks left out: a pressure can end after <see cref="VramGuard.CalmSeconds"/>,
    /// under <see cref="GuardWait"/>, and begin again at once with the next texture it refuses, so counted without a break the wait may never end.
    /// </summary>
    double _guardSeconds;

    /// <summary>
    /// The title's last warm-up step (its uploads retired and compacted) was done.
    /// </summary>
    bool _titleWarmFinalized;

    /// <summary>
    /// The warm-up's content was ready once: a later frame with a few things pending pauses the smooth run instead of restarting it.
    /// </summary>
    bool _warmContentReady;

    /// <summary>
    /// Tracks pending content queues and shader compilation to drive the loading bar during warm-up.
    /// </summary>
    readonly WarmProgress _progress = new();

    /// <summary>
    /// A load between scenes: its stages in order, the work the last one started and its clock.
    /// </summary>
    internal sealed class SceneLoad
    {
        /// <summary>
        /// The stages still to run: a step name for the bar, the work (a task to wait for, or null), and whether it may run while the sky arrival
        /// still climbs.
        /// </summary>
        public readonly Queue<(string Step, Func<Task?> Run, bool DuringAscent)> Stages = new();

        /// <summary>
        /// The work the last stage started; the next stage waits for it.
        /// </summary>
        public Task? Waiting;

        /// <summary>
        /// A covered frame was drawn since the last stage ran: the next one may run (it may hold the thread).
        /// </summary>
        public bool Shown;

        /// <summary>
        /// Times the load, for the log.
        /// </summary>
        public readonly Stopwatch Clock = Stopwatch.StartNew();

        /// <summary>
        /// The epoch of the world running when the load started: a stage that fails after another was swapped in left that one half-made.
        /// </summary>
        public required long From;

        /// <summary>
        /// The load is the main menu's (<see cref="NewGameLaunch.LeaveForMainMenu"/>).
        /// </summary>
        public bool ToMainMenu;

        /// <summary>
        /// Restores host state (such as pre-seeded navmesh runtime and terrain patches) when the load fails before <see cref="From"/> is replaced.
        /// </summary>
        public Action? Rollback;
    }

    /// <summary>
    /// A stage found the load cannot go on; the message is shown, the world as it was stays.
    /// </summary>
    internal sealed class SceneLoadFailed(string message) : Exception(message);

    /// <summary>
    /// The load between scenes under way; null when none.
    /// </summary>
    internal SceneLoad? ActiveSceneLoad;

    /// <summary>
    /// The sky arrival over the load (Meitou UI); null without one.
    /// </summary>
    internal SkyArrival? SkyArrival;

    /// <summary>
    /// The hour the sky arrival shows instead of the clock's; null without one.
    /// </summary>
    internal float? PresentationHour;

    /// <summary>
    /// The hour of the save being read, set by the reading worker as soon as its CAMERA is read (NaN until then), for the sky arrival.
    /// </summary>
    internal float ReadHour = float.NaN;

    /// <summary>
    /// Where the save being read was looked at (its camera's pivot), set by the reading worker with its CAMERA; null until then or without a view.
    /// </summary>
    internal StrongBox<Vector3>? ReadView;

    /// <summary>
    /// While a load runs, the destination the streaming loads ahead of the swap (WorldGpu.Ahead, as a flight's landing): the sky's climb, a few seconds
    /// in which nothing of the destination could load before, now streams its terrain, objects and grass.
    /// </summary>
    internal Vector3? LoadAhead => ActiveSceneLoad is not null && Volatile.Read(ref ReadView) is { } view ? view.Value : null;

    /// <summary>
    /// The view warms up under the loading screen after a load (<see cref="BeginWarm"/>).
    /// </summary>
    internal bool Warming;

    /// <summary>
    /// Seconds of smooth frames in a row while warming (offscreen: elapsed fade-in time).
    /// </summary>
    internal double SmoothSeconds;

    /// <summary>
    /// Seconds the warm-up has run since the content was ready.
    /// </summary>
    internal double ReadySeconds;

    /// <summary>
    /// The scene is ready and its pace is being measured, so streaming keeps to the play budgets. A long frame that is not ready puts the covered
    /// budgets back, while <see cref="ReadySeconds"/> runs on.
    /// </summary>
    internal bool MeasuresPace;

    /// <summary>
    /// Loading, warm-up, arrival or the loading overlay's final reveal still blocks input.
    /// </summary>
    internal bool Covered => ActiveSceneLoad is not null || Warming || SkyArrival is not null || host.Loader.Screen is { Exiting: true };

    /// <summary>
    /// A drawn automation run. Benchmarks (including sweeps) keep the player's warm-up and stills have their own settling path.
    /// </summary>
    internal bool HeadlessView => host.WorldOptions is { Headless: true, NoGpu: false, Screenshot: null } && host.GameOptions.PlayBench is null;

    /// <summary>
    /// A standalone timed screenshot exits after saving. Commands, live control and replay playback can need ordinary gameplay and recording.
    /// </summary>
    internal bool CaptureOnly => HeadlessView && host.GameOptions is { ShotAfter: not null, Exec: null, ControlPort: null, Replay: null };

    /// <summary>
    /// The offscreen loop takes completed streaming work once per frame. Leave the play cap alone and omit its waits only while loading.
    /// </summary>
    internal bool UnpacedLoading => HeadlessView && (Warming || ActiveSceneLoad is not null);

    /// <summary>
    /// The Faithful title is up: the original's opaque picture, nothing of the world shows behind it, so the world is neither warmed nor drawn.
    /// </summary>
    internal bool TitleHidesWorld => host.Player.TitleOpen && !host.Player.MeitouMainMenu && host.CharacterEditor.PendingCreation is null
        && !host.Player.CharacterEditor.EditorOpen;

    /// <summary>
    /// A load stage: its step, its work and whether it may run during the sky arrival's climb (the save's read always may).
    /// </summary>
    internal static (string Step, Func<Task?> Run, bool DuringAscent) Stage(string step, Func<Task?> run, bool duringAscent = false) =>
        (step, run, duringAscent || step == "read");

    /// <summary>
    /// Starts a load between scenes under the loading screen (and, in the Meitou UI with transitions on, the sky arrival towards
    /// <paramref name="destinationHour"/>): <paramref name="stages"/> run one a frame (<see cref="StepSceneLoad"/>).
    /// </summary>
    internal void StartSceneLoad(bool mainMenuTransition, float? destinationHour, params (string Step, Func<Task?> Run, bool DuringAscent)[] stages)
    {
        if (ActiveSceneLoad is not null) return;

        if (host.Replays.InLiveRewind) host.Replays.ExitLiveRewind();

        host.DebugMenu.DebugMenuOpen = false;
        ActiveSceneLoad = new() { From = host.Session.Epoch };
        // The sky arrival is a picture: a run without one (--no-gpu) loads at once.
        bool flies = host.Gpu is not null && (mainMenuTransition ? host.Player.MeitouMainMenu && host.Config.MainMenuTransitions
            : host.Player.UiMode == UiMode.Meitou && host.Config.InGameTransitions);
        if (flies)
            SkyArrival = new(host.Camera,
                PresentationHour ?? (host.TitleScreen.TitleVisible ? host.TitleScreen.TitleHour : (float)host.Session.Clock.HourOfDay),
                mainMenuTransition ? host.Config.MainMenuTransitionSpeed : host.Config.InGameTransitionSpeed,
                immediate: !host.TitleScreen.TitleVisible);
        if (destinationHour is { } hour) SkyArrival?.SetDestination(hour);
        Volatile.Write(ref ReadHour, float.NaN);
        Volatile.Write(ref ReadView, null);
        foreach (var stage in stages) ActiveSceneLoad.Stages.Enqueue(stage);
        host.Loader.Screen?.Restart();
        host.Loader.Steps = LoadingHost.SceneSteps;
        host.Loader.SetLoadingStep(stages.Length > 0 ? stages[0].Step : "build");
    }

    /// <summary>
    /// Once a frame, between ticks: the next stage of the running load when its work is done and a covered frame was drawn.
    /// </summary>
    internal void StepSceneLoad()
    {
        if (ActiveSceneLoad is not { } load || !load.Shown || load.Waiting is { IsCompleted: false }) return;
        // Reading a save can overlap the ascent; world mutations wait until the ground is out of view.
        if (SkyArrival is { AtStars: false } && load.Stages.TryPeek(out var next) && !next.DuringAscent) return;
        try
        {
            if (load.Waiting is { IsFaulted: true } failed) throw failed.Exception!.GetBaseException();
            if (!load.Stages.TryDequeue(out var stage))
            {
                // The sky fades to black before the destination is drawn under it.
                if (SkyArrival is { Fade: < 1 } covering)
                {
                    covering.Cover();
                    return;
                }
                ActiveSceneLoad = null;
                if (host.CharacterEditor.PendingCreation is not null)
                    (SkyArrival, PresentationHour) = (null, null);
                host.Loader.ReportLoading($"scene loaded in {load.Clock.Elapsed.TotalSeconds:0.0} s");
                BeginWarm();
                return;
            }
            host.Loader.SetLoadingStep(stage.Step);
            string sky = SkyArrival is { } flight ? $" (sky {(flight.AtStars ? "at the stars" : "ascending")})" : "";
            Console.WriteLine($"loading   stage {stage.Step} starts at {load.Clock.Elapsed.TotalSeconds:0.0} s{sky}");
            load.Waiting = stage.Run();
            load.Shown = false;
        }
        catch (Exception e)
        {
            ActiveSceneLoad = null;
            SkyArrival = null;
            PresentationHour = null;
            if (e is not SceneLoadFailed) Console.Error.WriteLine($"scene     load failed: {e}");
            string failure = e is SceneLoadFailed ? e.Message : $"Load failed: {e.Message}";

            // A world swapped in before the failure (its first tick threw, #1198) stopped mid-phase: the main menu's world replaces it.
            // Otherwise restore any navmesh/terrain state pre-seeded for the failed load so the running world stays intact.
            if (host.Session.Epoch != load.From && !load.ToMainMenu)
            {
                LeaveBrokenWorld(failure);
                return;
            }

            host.Player.Notice(failure, true);
            if (host.Session.Epoch == load.From) load.Rollback?.Invoke();
        }
    }

    /// <summary>
    /// The title's world in place of one a failed load left half-made: the main menu's load, or leaving the server a failed join swapped in.
    /// <paramref name="failure"/> then shows in a message box.
    /// </summary>
    void LeaveBrokenWorld(string failure)
    {
        if (host.Replica is not null) host.Servers.Leave(failure);
        else host.NewGame.LeaveForMainMenu(failure);
    }

    /// <summary>
    /// The world is drawn under the loading screen until its frames run smoothly.
    /// </summary>
    internal void BeginWarm()
    {
        // A standalone capture wants the fully visible scenery even on the first frame after streaming.
        if (CaptureOnly)
        {
            if (host.Gpu?.Objects is { } objects) objects.AppearFade = 0;
            if (host.Gpu?.Foliage is { } foliage) foliage.AppearFade = 0;
        }

        if (host.ActiveCharacters is { } characters) characters.LoadingFocus = null;   // an earlier warm-up cut short may have left it
        if (host.Loader.Screen is null)
        {
            SkyArrival?.Arrive();
            return;
        }
        // The Metal host draws its own frames and has no Vulkan loading display to measure a warm-up with: let the loading screen
        // slide away and start the sky's descent at once.
        if (host.Loader.Display is null)
        {
            FinishCover();
            SkyArrival?.Arrive();
            return;
        }
        (Warming, SmoothSeconds, _warmSeconds, ReadySeconds, _guardSeconds) = (true, 0, 0, 0, 0);
        _nextWarmReport = 5;
        (_titleWarmFinalized, _warmContentReady, MeasuresPace) = (false, false, false);
        host.Loader.SetLoadingStep("view");
        host.Loader.Screen.Report(0, _progress.Begin());
        if (host.Loader.DrawsLoadingFrames && !host.Loader.LoadingFrame()) throw new LoadingHost.LoadingCancelledException();
    }

    /// <summary>
    /// After a covered frame of <paramref name="seconds"/>: wait for the requested scene to be ready and its view to settle.
    /// </summary>
    internal void CoveredFrame(double seconds)
    {
        if (ActiveSceneLoad is { } load) load.Shown = true;

        // The frames under the cover count for the loading report (LoadingFrame counts the start's).
        host.Loader.NoteCoveredFrame(seconds);
        if (!Warming) return;
        _warmSeconds += seconds;

        // The Faithful title is the original's opaque picture: nothing of the world shows behind it, so its view is not warmed (the original loads
        // the world only for a game). The start's splash plays out first.
        if (host.Player.TitleOpen && !host.Player.MeitouMainMenu && host.CharacterEditor.PendingCreation is null)
        {
            if (host.Loader.Screen is { SplashPlaying: true }) return;
            Warming = false;
            if (host.ActiveCharacters is { } titleCharacters) titleCharacters.LoadingFocus = null;
            FinishCover();
            host.Loader.ReportLoading("the Faithful title shows");
            return;
        }

        var (populationReady, charactersReady, sceneReady, heldBack) = CheckContent(seconds);
        bool creationEditor = host.CharacterEditor.PendingCreation is not null
            || host.Player.CharacterEditor.EditorOpen && host.CharacterEditor.CreationWarmOwed;
        if (creationEditor && !host.TitleScreen.TitleVisible)
        {
            WarmEditor(heldBack);
            return;
        }

        WarmView(seconds, populationReady, charactersReady, sceneReady);
    }

    /// <summary>
    /// A ready character mesh alone is insufficient: finish terrain, scenery and deferred textures too.
    /// </summary>
    (bool Population, bool Characters, bool Scene, bool HeldBack) CheckContent(double seconds)
    {
        // Content readiness has no pacing timeout that can expose missing NPCs or white stand-ins.
        var focus = host.Session.Camera.Current.Target;
        bool populationReady = host.TitleScreen.TitleVisible || host.LocalWorld is not { } preparing || preparing.PreparePopulation(focus);

        // The renderer also prepares requested portraits outside the camera's loading reach.
        if (!host.TitleScreen.TitleVisible && host.ActiveCharacters is { } near) near.LoadingFocus = new Vector2(focus.X, focus.Z);

        bool charactersReady = host.ActiveCharacters is not { } characters || !characters.ContentPending &&
            !host.Session.CurrentSnapshot.Characters.Any(c => AwaitsLook(c, characters));
        bool sceneReady = host.TitleScreen.TitleVisible ? host.TitleScreen.TitleSceneReady : populationReady && charactersReady &&
            host.Gpu?.Streamer is not { Idle: false } && !(host.Gpu?.Objects?.LoadingPending > 0) && !(host.Gpu?.Foliage?.LoadingPending > 0);

        var guard = host.Gpu?.Guard;
        if (guard is { Pressure: true }) _guardSeconds += seconds;
        bool heldBack = guard is { Pressure: true } && _guardSeconds >= GuardWait;
        if (!sceneReady && heldBack && (host.TitleScreen.TitleVisible || populationReady))
        {
            sceneReady = true;
            if (_guardSeconds - seconds < GuardWait)
            {
                Console.WriteLine($"loading   stopped waiting for content held back by memory pressure (VramGuard, {guard!.Fraction * 100:0}% "
                    + $"of the {guard.BudgetBytes / 1048576} MB budget)");
            }
        }

        return (populationReady, charactersReady, sceneReady, heldBack);
    }

    /// <summary>
    /// Waits for the character editor's own scene before opening it.
    /// </summary>
    void WarmEditor(bool heldBack)
    {
        // A new game shows the character editor before the world: keep the loading cover up until the characters the editor's scene draws are
        // listed and drawable (the shown one, and in the bar the seated others: the rest of the squad and the world's NPCs are not drawn, so
        // they must not block readiness; the draw list holds the look and place each is drawn with) and, in the Meitou UI, the bar scene has
        // finished streaming in. Textures the guard holds back are not waited for here either, and the bar for BarWait only: it is never laid
        // out while the ground under it may not load (the editor then opens on its stage).
        bool editorCharactersReady = host.ActiveCharacters is not { } editorChars
            || !(heldBack ? editorChars.LooksPending : editorChars.ContentPending)
            && host.Player.CharacterEditor.EditorFocus is { } edited && host.Player.CharacterEditor.EditorCharacters.All(id =>
                !host.Characters.EditorDraws(id, edited.Character, out _) || editorChars.Lists(host.Characters.DrawKey(id))
                || host.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == id) is not { Appearance: not null });

        if (host.CharacterEditor.PendingCreation is not null || !editorCharactersReady) return;
        if (_guardSeconds < BarWait && host.CharacterEditor.Bar.EditorBarPending) return;

        (Warming, SkyArrival, PresentationHour) = (false, null, null);
        if (host.ActiveCharacters is { } editorCharacters) editorCharacters.LoadingFocus = null;
        FinishCover();
        host.Loader.ReportLoading($"the editor scene was ready in {_warmSeconds:0.0} s; the editor opens first");
    }

    /// <summary>
    /// Tracks the content queues, retires the title's uploads and reveals the settled view.
    /// </summary>
    void WarmView(double seconds, bool populationReady, bool charactersReady, bool sceneReady)
    {
        if (!sceneReady)
        {
            // Once the content was ready, a few things coming into range (the title's drifting camera, a part resolved the next frame) pause the run:
            // restarting it held the cover up to a second more each time. A long frame restarts the smooth run, as when ready, but never the pacing
            // limit: where every frame is long, a texture sharpened now and then would keep the cover up for minutes.
            // Offscreen the last part to arrive needs a fresh HUD draw and, where enabled, its fade.
            if (!_warmContentReady || HeadlessView || seconds >= SmoothFrame)
                (SmoothSeconds, MeasuresPace) = (0, false);

            if (!_warmContentReady) ReadySeconds = 0;
            ReportWarmProgress(seconds, populationReady, charactersReady, sceneReady: false);
            if (_warmSeconds >= _nextWarmReport) ReportPreparing(populationReady, charactersReady);
            return;
        }

        if (host.TitleScreen.TitleVisible && !_titleWarmFinalized && host.Loader.Display is { } display)
        {
            // Streaming allocates after Boot's collection: retire its uploads and compact before exposing the menu.
            _titleWarmFinalized = true;
            WorldFrame.FinishLoading(display.Context);
            SmoothSeconds = 0;
            ReportWarmProgress(seconds, populationReady, charactersReady, sceneReady: true);
            return;
        }

        bool ready = ViewSettled(seconds);
        ReportWarmProgress(seconds, populationReady, charactersReady, sceneReady: true);
        if (!ready) return;

        ShaderWork.MarkPrimed();
        Warming = false;
        if (host.ActiveCharacters is { } world) world.LoadingFocus = null;
        FinishCover();
        SkyArrival?.Arrive();
        host.Loader.ReportLoading($"the view warmed up in {_warmSeconds:0.0} s");
    }

    /// <summary>
    /// A window waits for a smooth run, bounded on slow GPUs. Offscreen the first ready frame draws the HUD and requests portraits.
    /// A standalone capture also draws one frame with the normal passes before revealing. Other offscreen runs wait for the scenery fade.
    /// </summary>
    bool ViewSettled(double seconds)
    {
        if (_warmContentReady || !HeadlessView) ReadySeconds += seconds;

        // The first ready draw still warms extra passes. A positive duration means a normal draw followed it (GameLoop.Frame).
        bool normalFrame = SmoothSeconds > 0;
        bool countFrame = !HeadlessView || MeasuresPace;
        (_warmContentReady, MeasuresPace) = (true, true);

        if (countFrame) SmoothSeconds = HeadlessView || seconds < SmoothFrame ? SmoothSeconds + seconds : 0;

        if (CaptureOnly) return normalFrame || ReadySeconds >= WarmLimit;

        return SmoothSeconds >= SettleTime || ReadySeconds >= WarmLimit;
    }

    /// <summary>
    /// Time the loading bar and readiness check allow for a settled picture.
    /// </summary>
    double SettleTime => HeadlessView ? WorldObjectRenderer.InteractiveAppearFade
        : host.TitleScreen.TitleVisible ? TitleSmoothRun
        : SmoothRun;

    /// <summary>
    /// The offscreen view can be captured without waiting for the loading panels to slide out.
    /// </summary>
    void FinishCover() => host.Loader.Screen?.Finish(immediate: HeadlessView);

    /// <summary>
    /// Feeds the loading bar's view step from the warm-up's queues, shader work and smooth-frame run.
    /// </summary>
    void ReportWarmProgress(double seconds, bool populationReady, bool charactersReady, bool sceneReady)
    {
        if (host.Loader.Screen is not { } screen) return;

        bool title = host.TitleScreen.TitleVisible;
        bool charsDone = title ? host.TitleScreen.TitleCharactersReady : charactersReady;
        int charPending = charsDone ? 0 : Math.Max(host.ActiveCharacters?.PendingLoads ?? 0, 1);
        ReadOnlySpan<int> pending =
        [
            host.Gpu?.Streamer is { Idle: false } ? 1 : 0,
            host.Gpu?.Objects?.LoadingPending ?? 0,
            host.Gpu?.Foliage?.LoadingPending ?? 0,
            charPending,
            populationReady ? 0 : 1,
        ];
        double smooth = sceneReady ? Math.Min(Math.Max(SmoothSeconds / SettleTime, ReadySeconds / WarmLimit), 1) : 0;
        var (done, label) = _progress.Frame(seconds, pending, sceneReady, smooth);
        screen.Report(done, label);
    }

    /// <summary>
    /// Advances the sky arrival by <paramref name="seconds"/>, aiming at the read save's hour once known; a finished one ends.
    /// </summary>
    internal void AdvanceSkyArrival(double seconds)
    {
        if (SkyArrival is not { } arrival) return;
        if (Volatile.Read(ref ReadHour) is var hour && !float.IsNaN(hour)) arrival.SetDestination(hour);
        arrival.Advance(seconds);
        if (!arrival.Finished) return;
        SkyArrival = null;
        PresentationHour = null;
    }

    /// <summary>
    /// The sky arrival's camera and hour for this frame.
    /// </summary>
    internal void ApplySkyArrival()
    {
        PresentationHour = SkyArrival?.Apply(host.Camera,
            host.TitleScreen.TitleVisible ? host.TitleScreen.TitleHour : (float)host.Session.Clock.HourOfDay, Warming);
    }

    /// <summary>
    /// The host's side of a new world: the camera focus sent again, the first tick (it publishes the snapshot), the draw list and the mouse state
    /// dropped, the menus closed. The caller has set the game clock: the first tick runs at its hours, not at the world's default, or what that
    /// tick stamps (an escaped slave's time) lies in the future once the session's ticks set the clock's (#515).
    /// </summary>
    internal void SettleNewWorld()
    {
        SendCamera();
        host.LocalSession.World.GameHours = host.Session.Clock.TotalHours;
        host.LocalSession.World.Daytime = host.Session.Clock.IsDaytime;
        host.Session.StorageLevelsApply = host.Player.UiMode == UiMode.Meitou;
        host.LocalSession.World.StorageLevelsApply = host.Session.StorageLevelsApply;
        RunCoveredTick();
        ForgetShownWorld();
    }

    /// <summary>
    /// The host's side of a server's world shown in place of the game's own (<see cref="Multiplayer.ServerSessions"/>): as <see cref="SettleNewWorld"/>,
    /// without a world to tick (the server's frames carry the clock).
    /// </summary>
    internal void SettleServerWorld()
    {
        SendCamera();
        host.Session.StorageLevelsApply = host.Player.UiMode == UiMode.Meitou;
        ForgetShownWorld();
    }

    /// <summary>
    /// The camera's focus and view sent again to a new world.
    /// </summary>
    void SendCamera()
    {
        host.CameraSync.ResetFocusSent();
        host.CameraSync.SendFocus();
        host.CameraSync.SendView();
    }

    /// <summary>
    /// What the host drew of the world before drops: the draw list's index and previous places, the mouse state, the menus,
    /// the character editor's scene (a new game asked for in the editor: its bar stood in the world before, #3562), the mods' holds.
    /// </summary>
    void ForgetShownWorld()
    {
        host.Characters.ResetWorld();
        host.Player.Reset();
        host.CharacterEditor.ResetForNewWorld();
        host.Player.Frontend.CloseFrontend();
        host.CharacterEditor.ClearEditorStage();
        host.CharacterEditor.Bar.ClearEditorBar();
        host.Modding.Mods?.DropOldHolds();
        host.NotifyWorldSettled();
    }

    /// <summary>
    /// The new world's first tick, run while the loading screen still covers it: a town whose navigation is already ready (often on a second
    /// load in a session, its navigation cached) loads in this tick and keeps its TOWN, as one loaded behind the screen later does
    /// (<see cref="World.LoadingScreen"/>).
    /// </summary>
    void RunCoveredTick()
    {
        var world = host.LocalSession.World;
        world.LoadingScreen = true;
        try
        {
            world.RunTick();
        }
        finally
        {
            world.LoadingScreen = false;
        }
    }

    /// <summary>
    /// The loading report every 5 s while the view is not ready: what each part (terrain, objects, foliage, population, characters) waits for.
    /// </summary>
    void ReportPreparing(bool populationReady, bool charactersReady)
    {
        _nextWarmReport = _warmSeconds + 5;
        int pendingLooks = host.ActiveCharacters is { } characterRenderer
            ? host.TitleScreen.TitleVisible ? characterRenderer.PendingLoads
                : host.Session.CurrentSnapshot.Characters.Count(c => AwaitsLook(c, characterRenderer))
            : 0;
        bool charactersDone = host.TitleScreen.TitleVisible ? host.TitleScreen.TitleCharactersReady : charactersReady;
        Console.WriteLine($"loading   {(host.TitleScreen.TitleVisible ? "menu" : "game")} still preparing: "
            + $"terrain {(host.Gpu?.Streamer?.Idle == false ? "pending" : "ready")}, "
            + $"objects {host.Gpu?.Objects?.LoadingPending ?? 0}{(host.Gpu?.Objects is { LoadingPending: > 0 } po ? $" ({po.PendingDetail})" : "")}, "
            + $"foliage {host.Gpu?.Foliage?.LoadingPending ?? 0}{(host.Gpu?.Foliage is { LoadingPending: > 0 } pf ? $" ({pf.PendingDetail})" : "")}, "
            + $"population {(populationReady ? "ready" : "pending")}, "
            + $"characters {(charactersDone ? "ready" : $"pending ({pendingLooks} looks; {host.ActiveCharacters?.PendingLoads ?? 0} assets/textures)")}, "
            + $"streaming {BackgroundWork.Describe()}, "
            + $"guard {(host.Gpu?.Guard is { } gd ? $"{gd.Fraction:0.00} pressure {gd.Pressure}" : "-")}");
    }

    /// <summary>
    /// Whether a character is one the loading screen waits for (within the renderer's <see cref="CharacterRenderer.LoadingReach"/> of its focus).
    /// </summary>
    bool InLoadingReach(CharacterSnapshot c) => host.ActiveCharacters is not { LoadingFocus: { } f } r
        || Vector2.DistanceSquared(new Vector2(c.Position.X, c.Position.Z), f) <= r.LoadingReach * r.LoadingReach;

    /// <summary>
    /// Whether the loading screen still waits for a character's look: one in its reach whose drawn look is not prepared. An operator's tool look,
    /// once prepared, is the drawn one (<see cref="HeldToolLooks.HeldLook"/>) and its plain look is listed no more, so that may never be built.
    /// </summary>
    bool AwaitsLook(CharacterSnapshot c, CharacterRenderer characters)
    {
        if (c.Appearance is null || !InLoadingReach(c)) return false;

        // The drawn look may be the one without its hat (Hide hats).
        var look = host.Characters.WorldLook(c, out _);
        return !characters.IsPrepared(look) && !host.Characters.HeldLooks.HeldPrepared(look, c.HeldTool, characters);
    }
}
