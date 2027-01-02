using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Meitou.Game.Building;
using Meitou.Game.DevTools;
using Meitou.Game.DevTools.Benchmark;
using Meitou.Game.Host.Cameras;
using Meitou.Game.Host.Input;
using Meitou.Game.Host.Photo;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Display;
using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Rendering.Post;
using Meitou.Game.Rendering.Profiling;
using Meitou.Game.Rendering.Terrain;
using Meitou.Game.Rendering.Upscalers;
using Meitou.Game.Settings;
using Meitou.Game.Tutorials;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Session;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using EngineButton = Meitou.Game.Host.Input.MouseButton;
using EngineKey = Meitou.Game.Host.Input.Key;
using SilkButton = Silk.NET.Input.MouseButton;
using SilkKey = Silk.NET.Input.Key;

namespace Meitou.Game.Host;

/// <summary>
/// The interactive run on the Vulkan display, windowed or headless (docs/engine.md "Host and loading"): the window and the device, the world loaded
/// behind the loading screen, the settings panel, the keyboard and mouse, then one <see cref="Frame"/> after another until the window closes or the
/// game quits.
/// </summary>
sealed class GameLoop(GameHost host)
{
    // The display and its window (none headless: --headless draws into an offscreen picture), and the frame rate as this run started.
    #region State

    /// <summary>
    /// The Vulkan display (the device, the window's swapchain or the headless target), made by <see cref="OpenDisplay"/>.
    /// </summary>
    VulkanDisplay _display = null!;
    /// <summary>
    /// The game window; null headless.
    /// </summary>
    IWindow? _window;
    /// <summary>
    /// The window's screen mode by the settings (Alt+Enter, the Display page's Full screen and Resolution rows); null headless.
    /// </summary>
    GameScreen? _screen;
    /// <summary>
    /// A run without a window (<c>--headless</c>), and vsync as the run started.
    /// </summary>
    bool _headless, _vsync;
    /// <summary>
    /// The frame limit in use (0 = unlimited), and the one the run started with.
    /// </summary>
    int _fpsLimit, _initialFpsLimit;
    /// <summary>
    /// Vsync and full screen as last written to the config: a change is saved at the end.
    /// </summary>
    bool _savedVSync, _savedFullScreen;

    /// <summary>
    /// The frame generation the setting last asked for, and the one the display is set up for (that one, or off where it cannot be had):
    /// <see cref="FollowDisplayMode"/>.
    /// </summary>
    FrameGenerationMethod _frameGenerationAsked, _frameGenerationLoaded;
    /// <summary>
    /// Whether frame generation is held off for the rest of the run: the video memory in use reached the VRAM guard's budget while it was on
    /// (<see cref="HoldFrameGenerationOverBudget"/>).
    /// </summary>
    bool _frameGenerationOverBudget;
    /// <summary>
    /// Live HDR output tracking: what the run wants (CLI override until the user toggles <see cref="UserConfig.Hdr"/>), the last config value seen,
    /// the last request applied to the display, and whether HDR was active when <see cref="_frameGen"/> was created.
    /// </summary>
    bool _hdrWanted, _hdrConfigSeen, _hdrAsked, _hdrActiveForGen;

    // The debug overlay the interface draws through, the Faithful / Meitou switches and the settings panel (null without an overlay).
    /// <summary>
    /// The debug overlay.
    /// </summary>
    DebugOverlay? _overlay;
    /// <summary>
    /// The Faithful / Meitou switches of the look (<see cref="WorldFrame.LiveSwitches"/>).
    /// </summary>
    IReadOnlyList<Enhancement> _switches = [];
    /// <summary>
    /// F1's switch of every look switch between Faithful and Meitou.
    /// </summary>
    MeitouToggle _meitou = null!;
    /// <summary>
    /// The settings panel; null without an overlay.
    /// </summary>
    SettingsMenu? _panel;

    /// <summary>
    /// --low-end (WorldOptions.LowEnd) and --benchmark-baseline are presets for this run: the saved sliders and switches would undo them, so they are
    /// left as saved.
    /// </summary>
    bool _lowEnd;

    /// <summary>
    /// The keys this run leaves as saved (<see cref="RunOnlySettings.Keys"/>).
    /// </summary>
    HashSet<string> _runOnly = [];

    /// <summary>
    /// The command line overrides a switch or quality-preset key for this run (<see cref="RunOnlySettings.LeavesPresetAlone"/>): the saved quality
    /// preset is left as saved.
    /// </summary>
    bool _presetRunOnly;

    /// <summary>
    /// The saved look (<see cref="UserConfig.FaithfulLook"/>), Given when <c>--meitou</c> / <c>--faithful</c> chose this run's
    /// (<see cref="ApplyCommandLineLook"/>): written back in its place.
    /// </summary>
    (bool? Look, bool Given) _savedLook;

    /// <summary>
    /// Whether <see cref="DlssOffWhereUnsupported"/> has already logged replacing DLSS on this run.
    /// </summary>
    bool _dlssOffLogged;

    // The cinematic camera and the squad tour; while either holds the drawn camera the rig's state is not applied.
    /// <summary>
    /// The cinematic camera.
    /// </summary>
    Cinema _cinema = null!;
    /// <summary>
    /// The settings window, once made (the agent channel's <c>gfx</c>).
    /// </summary>
    internal SettingsMenu? Panel => _panel;

    /// <summary>
    /// The cinema (or the tour) holds the drawn camera: the rig's state is not applied until a camera input takes it back.
    /// </summary>
    bool _cinemaHolds;

    /// <summary>
    /// Last frame the lens keys were live (the free camera or one the cinema holds): leaving them for the strategy camera puts the lens back.
    /// </summary>
    bool _lensWasLive;

    /// <summary>
    /// Photo mode (docs/viewer.md "Photo mode"): while it is on it owns the camera, the interface's visibility and the pause.
    /// </summary>
    PhotoMode _photo = null!;
    /// <summary>
    /// The squad tour (numpad /) and the character flights.
    /// </summary>
    SquadTour _tour = null!;
    /// <summary>
    /// The tour's character is followed once it ends (a double-clicked member).
    /// </summary>
    bool _tourFollows;
    /// <summary>
    /// The cinema's playing and recording state last frame, for the duel's start.
    /// </summary>
    bool _cinemaWasPlaying, _cinemaWasRecording;

    // The keyboards and mice (none headless), and the pointer's state between their events.
    /// <summary>
    /// The input context.
    /// </summary>
    Silk.NET.Input.IInputContext? _silkInput;
    /// <summary>
    /// The keyboards; none headless.
    /// </summary>
    IReadOnlyList<Silk.NET.Input.IKeyboard> _keyboards = [];
    /// <summary>
    /// The mice; none headless.
    /// </summary>
    IReadOnlyList<Silk.NET.Input.IMouse> _mice = [];
    /// <summary>
    /// The temporary X11 pointer grab for Alt-clicks (<see cref="UpdateAltClickGrab"/>).
    /// </summary>
    X11PointerGrab? _altClickGrab;
    /// <summary>
    /// The last <see cref="OverAltClickTarget"/>.
    /// </summary>
    bool _altClickOver;
    /// <summary>
    /// Where the pointer was when it was last picked for the grab.
    /// </summary>
    Vector2 _altClickAt;
    /// <summary>
    /// The real time (seconds) of that pick.
    /// </summary>
    double _altClickTime = double.NegativeInfinity;
    /// <summary>
    /// The real seconds a pick for the grab holds under a still pointer, as the pointer's own (<c>PointerView.RepickSeconds</c>).
    /// </summary>
    const double AltClickRepickSeconds = 0.1;
    /// <summary>
    /// The headless run's clipboard (no keyboard to hold one).
    /// </summary>
    string? _headlessClipboard;
    /// <summary>
    /// The pointer's last position (window units); null before the first move or after the window lost it.
    /// </summary>
    Vector2? _lastMouse;
    /// <summary>
    /// The headless pointer last applied from the dev console.
    /// </summary>
    Vector2? _appliedHeadlessMouse;

    /// <summary>
    /// Rotating pins the pointer. Windows and Linux lock it (GLFW's disabled cursor), while macOS puts it back after every move (HoldPointer).
    /// On Windows, putting it back with SetCursorPos on every WM_MOUSEMOVE spams OS cursor updates inside DoEvents (especially with a visible
    /// cursor under frame generation and high-polling-rate mice) and pins against screen edges; on Linux it over-counts movement (Wayland ignores
    /// glfwSetCursorPos; X11 and XWayland double-count and jitter, Observed 2026-10-25). While locked, the game treats the pointer as at
    /// <see cref="_orbitAnchor"/>.
    /// </summary>
    bool _lockOrbit;
    /// <summary>
    /// The pointer's position while the orbit locks it, or a slowed gizmo drag (<see cref="HostInput.SlowGizmoDrag"/>), which moves it; null when
    /// not locked.
    /// </summary>
    Vector2? _orbitAnchor;
    /// <summary>
    /// The orbit locked the pointer in the poll under way: the moves of that poll do not count. On Windows the lock puts the pointer in the middle
    /// of the window, and a move message queued before still holds the old position, which GLFW measures from the middle: the camera jumped by the
    /// distance between the two (#3463).
    /// </summary>
    bool _orbitLocking;
    /// <summary>
    /// The window's cursor mode as last set.
    /// </summary>
    Silk.NET.Input.CursorMode _windowCursor = Silk.NET.Input.CursorMode.Normal;
    /// <summary>
    /// The cursor mode before the orbit locked it, put back after.
    /// </summary>
    Silk.NET.Input.CursorMode _cursorBeforeOrbit = Silk.NET.Input.CursorMode.Normal;
    /// <summary>
    /// A drag on the settings panel is under way, Shift is held, and a click went to a debug panel (their releases are not the game's).
    /// </summary>
    bool _panelDrag, _shiftDown, _debugMenuClick;
    /// <summary>
    /// The window has the focus: the highlight shows only then.
    /// </summary>
    bool _windowFocused = true;

    /// <summary>
    /// Silk raises KeyDown once per press (no OS key repeat), so a held erase or caret key in a text field repeats here: after 0.5 s, then 30 times a
    /// second (the Windows defaults). Typed characters already repeat through KeyChar.
    /// </summary>
    (Silk.NET.Input.IKeyboard Keyboard, SilkKey Key, long Next)? _heldEditKey;

    // The loop's clock and end.
    /// <summary>
    /// A <see cref="Stopwatch"/> from the first frame.
    /// </summary>
    Stopwatch _frame = null!;
    /// <summary>
    /// The time of the last frame (seconds of <see cref="_frame"/>).
    /// </summary>
    double _last;
    /// <summary>
    /// The frames drawn so far.
    /// </summary>
    int _totalFrames;
    /// <summary>
    /// The loop ends after this frame.
    /// </summary>
    bool _quit;

    // What a frame draws into: the interface's layer, frame generation (made on the first frame), the headless backbuffer.
    /// <summary>
    /// The interface's layer.
    /// </summary>
    UiLayer? _uiLayer;
    /// <summary>
    /// The frame generator; null when off or not made.
    /// </summary>
    IFrameGenerator? _frameGen;
    /// <summary>
    /// The pointer the window system draws while frame generation is on.
    /// </summary>
    readonly FrameGenerationSetup.SystemPointer _systemPointer = new();
    /// <summary>
    /// Frame generation was tried (on the first frame).
    /// </summary>
    bool _frameGenTried;
    /// <summary>
    /// The window got the focus back: the next frame goes out without AMD's frame generation, which restarts its frame pacing.
    /// </summary>
    bool _frameGenPacingRestart;
    /// <summary>
    /// The headless run's backbuffer.
    /// </summary>
    GpuTexture? _headlessTarget;

    // The fps counter (the mean over a tenth of a second) and F11's statistics (once a second); the triangle counts summed over the statistics'
    // second.
    /// <summary>
    /// F11's statistics lines.
    /// </summary>
    readonly List<string> _stats = [];
    /// <summary>
    /// The fps counter's text.
    /// </summary>
    string _fpsText = "";
    /// <summary>
    /// The fps counter's second line, the round trip to the server; null in a game of one's own.
    /// </summary>
    string? _pingText;
    /// <summary>
    /// The fps counter's window (seconds), reset every tenth of a second.
    /// </summary>
    double _fpsWindow;
    /// <summary>
    /// The frames in the fps counter's window.
    /// </summary>
    int _fpsWindowFrames;

    /// <summary>
    /// Actual images presented during the two statistics intervals.
    /// </summary>
    uint _fpsWindowPresented, _statsPresented, _lastPresented;

    /// <summary>
    /// Samples the presentation layer counter once per rendered frame.
    /// </summary>
    readonly FrameGenerationSetup.PresentCounter _presentCounter = new();

    /// <summary>
    /// The statistics second's summed draw time (ms) and GPU time (ms), and its length so far (seconds).
    /// </summary>
    double _drawTotal, _gpuSum, _statsTimer;
    /// <summary>
    /// The statistics second's GPU samples and frames.
    /// </summary>
    int _gpuSamples, _statsFrames;
    /// <summary>
    /// The world ticks run before the statistics second.
    /// </summary>
    long _statsTicks;
    /// <summary>
    /// The statistics second's summed terrain and character triangles and grass blades.
    /// </summary>
    double _terrainTris, _characterTris, _grassBlades;
    /// <summary>
    /// The object triangles counted before the statistics second.
    /// </summary>
    long _objectTris0;

    #endregion

    #region Run and window

    /// <summary>
    /// What the mouse is over in a frame, decided once before the world is drawn: the pointer (drawn last) and the hover outline (drawn with the
    /// world) agree.
    /// </summary>
    readonly record struct FramePointer(Silk.NET.Input.IMouse? Mouse, Vector2 At, bool OverWorld, bool FreeLook);

    /// <summary>
    /// The world's files read on a worker since <see cref="OpenDisplay"/>, when the host owns the scene.
    /// </summary>
    Task<WorldScene?>? _sceneRead;

    /// <summary>
    /// The screen mode the window takes when it first gets the focus (<see cref="ApplyModeOnFocus"/>); null when none waits.
    /// </summary>
    ScreenMode? _modeOnFocus;

    /// <summary>
    /// Runs the game: opens the display, shows the window, loads the world, sets up the tools, settings and input, then draws frames until the window
    /// closes; returns the exit code.
    /// </summary>
    internal int Run()
    {
        using var owned = OpenDisplay();
        var device = _display.Context.Device;
        bool lacksRayQueries = BenchmarkSpec.LacksRayQueries(host.GameOptions, device.HasRayQuery, device.DeviceName);
        if (lacksRayQueries) return BenchmarkSpec.NoRayQueriesExit;

        ShowWindow();
        if (LoadWorld() is { } exit) return exit;
        CreateDebugTools();
        // --log-spikes: the run's allocations by type (the runtime's samples, one per ~100 KB), printed with the summary.
        using var spikeGc = SpikeLog.Enabled ? new BenchGcListener() : null;
        CreateSettingsPanel();
        SettingsLink.ApplyUserConfig(host, host.Player);
        ApplySavedGraphics();
        if (!PrecompileActiveShaders()) return 0;
        if (!BeginWorldWarm()) return 0;
        host.AgentChannel.SettingsPanel = _panel;
        host.AgentChannel.InitControl();
        SetUpCameraFlights();
        ConnectInput();
        Console.WriteLine(GameOptions.Usage[GameOptions.Usage.IndexOf("Keys:", StringComparison.Ordinal)..]);
        Console.WriteLine($"display   vsync {(_vsync ? "on" : "off")}, frame limit {(_vsync || _fpsLimit <= 0 ? "none" : _fpsLimit + " fps")}, "
            + $"control tick {host.Session.Ticks.TickRate:0} Hz, world tick {SimulationClock.TickRate:0} per game second; "
            + $"settings in {host.Config.Path}");

        _frame = Stopwatch.StartNew();
        ConnectGameEvents();
        while (_window?.IsClosing != true && !_quit)
        {
            if (!Frame()) break;
        }

        ShutDown(spikeGc);

        // A benchmark whose script did not finish (the window closed) wrote no result.json; a sweep that did not (or could not start) is cut short.
        if ((host.GameOptions.Benchmark is not null || host.GameOptions.Sweep is not null) && !host.PlayBench.Completed) return 1;
        return host.AgentChannel.ControlExitCode;
    }

    // ---- start-up ----

    /// <summary>
    /// The display, its window hidden while the device is made; the audio and the world's files start on workers meanwhile.
    /// </summary>
    VulkanDisplay OpenDisplay()
    {
        _headless = host.WorldOptions.Headless;   // --headless: no window, no swapchain, no input devices; the loop draws into an offscreen picture
        _vsync = !_headless && (host.GameOptions.VSync ?? host.Config.VSync);
        _fpsLimit = host.GameOptions.FpsLimit ?? (_headless ? 30 : host.Config.FpsLimit);
        _initialFpsLimit = _fpsLimit;
        VulkanDisplay.RayTracing = host.WorldOptions.WantsRayTracing;
        VulkanDisplay.Gpu = Rendering.Gpu.Core.GpuChoice.Asked(host.WorldOptions.Gpu, host.Config.Gpu);
        // The game's methods compiled ahead, from now on (with code mods: once they are initialized), behind the loading.
        if (!host.GameOptions.NoPrecompile) host.Modding.StartWarmup();
        // The world's files are read on a worker from here on: while the window and the device are made, then behind the loading screen.
        _sceneRead = host.LoadScene is { } readScene ? Task.Run(readScene) : null;
        // The title's character comes from the save Continue loads: read on a worker from the start too, it was 1 to 3 s of the title's boot.
        if (host.GameOptions.BootsToTitle && host.StartSave is null) Title.TitleScreen.PrefetchTitleSave(host.Install);
        host.Sound.BeginAudio();
        _hdrConfigSeen = host.Config.Hdr;
        _hdrWanted = !_headless && (host.GameOptions.Hdr ?? host.Config.Hdr);
        _hdrAsked = _hdrWanted;
        _frameGenerationAsked = _headless ? FrameGenerationMethod.Off : host.Config.FrameGenerationMethod;

        // Load before the device so the settings panel can switch to DLSS without restarting.
        _display = new VulkanDisplay(_headless ? null : WindowOptions.Default with
        {
            Size = new Vector2D<int>(host.WorldOptions.Width, host.WorldOptions.Height),
            Title = "MeitouClient",
            // Hidden while the device is made (a second or two in which nothing can be drawn), shown maximised with the first loading frame.
            IsVisible = false,
            FramesPerSecond = 0,
            UpdatesPerSecond = 0,
        }, _vsync, dlss: true, frameGeneration: _frameGenerationAsked, hdr: _hdrAsked, monitor: host.WorldOptions.Monitor);
        _frameGenerationLoaded = _display.ActiveFrameGeneration;
        host.Streamline = _display.Streamline;
        host.Ngx = _display.Ngx;
        DlssOffWhereUnsupported();   // known once the device is made, so before the world is built on it
        _window = _headless ? null : _display.Window!;
        _screen = _window is null || Mac is not null ? null : new GameScreen(_window, _display, host.Config, ChosenMonitor);
        return _display;
    }

    /// <summary>
    /// Sizes the window while hidden and starts the loading screen or the Faithful splash.
    /// </summary>
    void ShowWindow()
    {
        // X11 opens it where Silk.NET asks (50,50), the desktop's corner, which can be another monitor (Observed 2026-10-26, XWayland): on the
        // chosen monitor instead, else the primary, the one full screen starts on; leaving full screen puts it back where it was when full screen
        // began. Elsewhere only onto a chosen monitor: Wayland places windows itself.
        if (_screen is not null && _display.Monitor is null) RememberedMonitor.Keep(host.Config, GlfwMonitors.Names(), OnWayland);
        var monitor = ChosenMonitor();
        bool placed = _window?.Native?.X11 is not null || (monitor is not null && _window?.Native?.Wayland is null);
        if (_window is not null && placed && Mac is null) GlfwMonitors.MoveWindowTo(_window, monitor);
        bool exclusiveLater = Mac is null && SizeAtStart(monitor);
        if (Mac is { } mac) ShowOnMac(mac);
        host.Loader.BeginLoadingScreen(_display);   // its textures and fonts are made before the window shows
        // The Faithful start shows the original's splash, as the game does before its title, instead of the loading screen (unless the Interface
        // setting turns it off).
        if (host.Loader.Screen is { Faithful: true } && host.Config.SplashScreens && host.OpensOnTitle(interactive: true) && !_headless)
            host.Loader.Screen.StartSplash();

        PrepareFirstPresent();
        host.Loader.LoadingFrame();
        host.Splash?.Dispose();

        // On Windows GLFW's full screen shows the window itself, before the first frame and without focus: borderless until it shows, then the
        // Exclusive mode.
        if (exclusiveLater) _screen!.Apply(ScreenMode.Exclusive, monitor, followWindow: false);
    }

    /// <summary>
    /// macOS: the window on screen in the run's state, in its Space or a window, before anything is loaded (docs/metal-backend.md "The window on
    /// macOS").
    /// </summary>
    void ShowOnMac(IMacWindow mac)
    {
        _savedVSync = _vsync;
        WindowKeepAlive.Use(KeepMacWindowAlive);
        mac.HandleEvents("the device's set-up");
        if (host.WorldOptions.HiddenWindow) return;

        _savedFullScreen = host.Config.FullScreen && !host.WorldOptions.Windowed;
        _windowFocused = !host.WorldOptions.Background;
        mac.Show(host.WorldOptions.Background, _savedFullScreen);
        if (!Unpaced) mac.LoadProgress = LoadFraction;
    }

    /// <summary>
    /// Whether the start or a scene is currently loading, for macOS keep-alive attribution and Dock progress.
    /// </summary>
    bool IsMacLoading() => _frame is null || host.Transitions.Warming || host.Transitions.ActiveSceneLoad is not null;

    /// <summary>
    /// A round of a wait on the main thread on macOS: handles events when due under the active loading step, or <c>"a wait"</c> outside loading.
    /// </summary>
    void KeepMacWindowAlive() => Mac?.KeepAlive(host.Loader.KeepAliveDuring(IsMacLoading()));

    /// <summary>
    /// The loading bar's fraction while the start or a scene loads, for the Dock icon (<see cref="IMacWindow.LoadProgress"/>); null otherwise.
    /// </summary>
    double? LoadFraction() => IsMacLoading() && host.Loader.Screen is { } screen ? screen.Progress : null;

    /// <summary>
    /// Normally the first loading frame is ready when the window shows. Wayland must configure the surface first, and Windows Radeon full
    /// screen starts with the window visible so the swapchain never presents across the hidden-to-visible transition.
    /// </summary>
    void PrepareFirstPresent()
    {
        if (_window is null) return;

        // On macOS the window is on screen already (ShowOnMac).
        if (host.WorldOptions.HiddenWindow || Mac is not null)
        {
            host.Loader.LoadingFrame();
            return;
        }

        // Wayland drops a client that attaches a buffer before configure. On Windows the RX 5500 XT crashed in QueuePresent during startup (#3135).
        bool radeonFullScreen = OperatingSystem.IsWindows() && _savedFullScreen && _display.Device.IsAmd;
        if (_window.Native?.Wayland is not null || radeonFullScreen)
        {
            Reveal(_window);
            _window.DoEvents();
            return;
        }

        host.Loader.LoadingFrame();
        Reveal(_window);
    }

    /// <summary>
    /// The saved screen mode as the game starts (Alt+Enter and the Display page switch it); --windowed keeps a window for this run: the size asked by
    /// --size, else the Resolution setting's, else maximised. Sized while still hidden: resizing after it shows (maximised, then borderless) flashed
    /// white and black before the first frame. Full screen and maximising show and focus the window, so with --background they wait for its first
    /// focus (<see cref="ApplyModeOnFocus"/>). True: the Exclusive mode is entered once the window shows.
    /// </summary>
    bool SizeAtStart(int? monitor)
    {
        bool fullScreen = host.Config.FullScreen && !host.WorldOptions.Windowed && !_headless;
        bool background = host.WorldOptions.Background && _window is not null;
        bool maximise = !fullScreen && !host.WorldOptions.SizeGiven && !host.WorldOptions.HiddenWindow && _screen?.Resolution is null;

        // Waiting, the run starts in the window, and the settings keep the full screen they had if it never gets the focus.
        if (background && (fullScreen || maximise))
        {
            _modeOnFocus = fullScreen ? _screen!.ChosenFullScreen : ScreenMode.Window;
            fullScreen = false;
        }
        (_savedVSync, _savedFullScreen) = (_vsync, fullScreen);

        bool exclusiveLater = fullScreen && OperatingSystem.IsWindows() && _screen!.ChosenFullScreen == ScreenMode.Exclusive;
        if (_window is null) { }
        else if (exclusiveLater) _screen!.Apply(ScreenMode.Borderless, monitor, followWindow: false);
        else if (fullScreen) _screen!.Apply(_screen.ChosenFullScreen, monitor, followWindow: false);
        else if (!host.WorldOptions.SizeGiven && !host.WorldOptions.HiddenWindow && _modeOnFocus is null)
            ScreenModes.SizeWindow(_window, monitor, _screen!.Resolution);   // maximising would show a hidden window
        return exclusiveLater;
    }

    /// <summary>
    /// Shows the window: focused, or with --background behind the others without the focus.
    /// </summary>
    void Reveal(IWindow window)
    {
        if (!host.WorldOptions.Background)
        {
            window.IsVisible = true;
            return;
        }

        _windowFocused = false;
        BackgroundWindow.Show(window);
    }

    /// <summary>
    /// The screen mode a window shown with --background waited with, once it has the focus (in the frame: GLFW's focus callback is no place to
    /// change the window's mode).
    /// </summary>
    void ApplyModeOnFocus()
    {
        if (_modeOnFocus is not { } mode || !_windowFocused) return;

        _modeOnFocus = null;
        _screen!.Apply(mode, ChosenMonitor(), followWindow: false);
    }

    /// <summary>
    /// The scene and the boot under the loading screen; the exit code when the run ends here (the window closed, the scene failed), else null.
    /// </summary>
    int? LoadWorld()
    {
        try
        {
            if (_sceneRead is not null)
            {
                host.Loader.LoadingStep("scene");
                if (host.Loader.AwaitLoading(_sceneRead) is not { } loaded) return 1;
                host.Scene = host.OwnedScene = loaded;
            }
            host.BootHost.Boot(_display, interactive: true);
            host.Sound.AttachAudio();
            return null;
        }
        catch (LoadingHost.LoadingCancelledException)
        {
            Console.WriteLine("loading   cancelled: the window was closed");
            host.Loader.EndLoadingScreen();
            return 0;
        }
    }

    /// <summary>
    /// Precompiles the active settings' cold SPIR-V shaders (terrain, sky, GI, traced sun, lamps and post-processing) in parallel on workers while
    /// pumping the loading screen with live compilation progress. Returns false when the window closed during loading.
    /// </summary>
    bool PrecompileActiveShaders()
    {
        try
        {
            if (host.Gpu is { } gpu)
            {
                if (host.Loader.DrawsLoadingFrames) host.Loader.LoadingStep("shaders");
                int compiled = 0, total = 0;
                var work = Task.Run(() => WorldShaderPrecompile.PrecompileActive(_display.Context, gpu, host.Render, (done, count) =>
                {
                    Volatile.Write(ref compiled, done);
                    Volatile.Write(ref total, count);
                }));
                if (host.Loader.DrawsLoadingFrames)
                {
                    host.Loader.AwaitLoading(work, () =>
                    {
                        int count = Volatile.Read(ref total);
                        if (count > 0) host.Loader.Screen?.Report(Volatile.Read(ref compiled) / (double)count, null);
                    });
                }
                else
                {
                    work.GetAwaiter().GetResult();
                }
            }

            return !host.Loader.DrawsLoadingFrames || host.Loader.LoadingFrame();
        }
        catch (LoadingHost.LoadingCancelledException)
        {
            Console.WriteLine("loading   cancelled: the window was closed");
            host.Loader.EndLoadingScreen();
            return false;
        }
    }

    /// <summary>
    /// Starts the view warm-up under the loading screen once saved graphics and active shaders are ready. Returns false when the window closed.
    /// </summary>
    bool BeginWorldWarm()
    {
        try
        {
            host.Transitions.BeginWarm();
            return true;
        }
        catch (LoadingHost.LoadingCancelledException)
        {
            Console.WriteLine("loading   cancelled: the window was closed");
            host.Loader.EndLoadingScreen();
            return false;
        }
    }

    #endregion

    #region Settings

    /// <summary>
    /// The overlay the interface draws through, the portraits' texture, and the debug overlays (docs/engine.md): F10 the debug menu, F11 the
    /// statistics, F12 the profiler.
    /// </summary>
    void CreateDebugTools()
    {
        _overlay = DebugOverlay.TryCreate(_display.Context, host.Assets.Find);
        if (_overlay is not null)
        {
            host.Player.CreateUiPainter(_overlay, host.Assets.Find);
            if (host.Player.HudComposer is { } hudComposer) hudComposer.Config = host.Config;
            host.ItemIconFiles.ConnectItemIcons();
        }
        if (host.Gpu.Characters is { } portraits)
        {
            var (atlas, sampled) = portraits.PortraitAtlas;
            host.Player.SetUiTexture(PortraitBar.PortraitTexture, atlas, sampled);
        }
        host.DebugMenu.DrawsCharacterOverlays = true;
        host.DebugMenu.Profiler = _overlay is null ? null : new FrameProfiler(_display.Context, () => _display.Context.GpuFrameMs);
    }

    /// <summary>
    /// The Faithful / Meitou switches (Shift+F1 turns Meitou off and back on; plain F2..F4 and F8 are the game's speed and screenshot keys) and the
    /// settings panel, which keeps the shared rendering settings' callbacks and persistence keys with the game's own modal layout.
    /// </summary>
    void CreateSettingsPanel()
    {
        _switches = WorldFrame.LiveSwitches(host.WorldOptions, () => host.Gpu, () => host.Camera, () => host.Render);
        _meitou = new MeitouToggle(_switches);
        _lowEnd = Environment.GetCommandLineArgs().Contains("--low-end") || host.GameOptions.BenchmarkBaseline
            || host.GameOptions.Benchmark is not null;
        _runOnly = RunOnlySettings.Keys(_switches);
        _presetRunOnly = RunOnlySettings.LeavesPresetAlone(_switches, _runOnly);
        if (_overlay is null) return;
        var values = WorldFrame.CreateSettingsPanel(_overlay, host.Gpu, host.Render,
            getHour: () => (float)host.Session.Clock.HourOfDay,
            setHour: v =>
            {
                host.Session.Clock.SetHourOfDay(v);
                if (host.Duel.IsDuel) host.Duel.HeldHour = v;
            },
            getVSync: () => _display.VSync, setVSync: v => _display.VSync = v,
            getFullScreen: Mac is null ? null : FullScreenOn, setFullScreen: Mac is { } mac ? mac.SetFullScreen : null, switches: _switches,
            extraChoices: [new PanelChoice(() => $"UI mode: {host.Player.UiMode}", () => ["Faithful", "Meitou"], () => (int)host.Player.UiMode,
                index =>
                {
                    host.Player.SetUiMode(index switch { 0 => Data.Ui.UiMode.Faithful, 1 => Data.Ui.UiMode.Meitou,
                        _ => throw new ArgumentOutOfRangeException(nameof(index)) });
                    return $"UI mode: {host.Player.UiMode}";
                })]);
        var frameLimit = new Slider("Frame limit", 0, 360, () => _fpsLimit, v => _fpsLimit = (int)MathF.Round(v), "0",
            Text: v => v <= 0 ? "Unlimited" : $"{v:0} fps");
        _panel = new SettingsMenu(host.Player, values, host.Session.Bindings, SaveSettings, frameLimit, host.Config)
        {
            UpscalerStatus = () => host.Gpu.Post?.ActiveUpscaler ?? "Off",
            MonitorNames = _screen is null ? null : GlfwMonitors.Names,
            MonitorChanged = MonitorChanged,
            ScreenModeRows = _screen?.Hooks,
            GpuCards = _headless ? null : GpuCards,
            // The loaded frame generation's state; a change it cannot follow shows as pending until the restart.
            FrameGenerationStatus = () => FrameGenerationSetup.FrameGenerationState(_display, _frameGen,
                host.Config.FrameGenerationMethod),
        };
        SettingsLink.Connect(_panel, host);
    }

    /// <summary>
    /// Whether the command line overrides <paramref name="label"/> for this run, so neither saved graphics values nor the saved quality preset
    /// should move it.
    /// </summary>
    bool SliderOverridden(string label) =>
        _runOnly.Contains(label)
        || (host.WorldOptions.Post.Upscale.Explicit && WorldFrame.UpscalerSliders.Contains(label));

    /// <summary>
    /// The saved sliders, the look the command line chose, then the saved switches and preset.
    /// </summary>
    void ApplySavedGraphics()
    {
        var args = Environment.GetCommandLineArgs();
        if (_panel is not null && !_lowEnd)
            foreach (var slider in _panel.Sliders)
                // the saved one was applied before the boot (Program); the technique choices set switches, so they come after the switches below,
                // and not at all when the command line chose the look (a saved GTAO choice would turn --faithful's occlusion back on)
                if (!WorldFrame.ChoiceSliders.Contains(slider.Label) && !SliderOverridden(slider.Label)
                        && host.Config.Graphics.TryGetValue(slider.Label, out float v))
                    slider.Set(Math.Clamp(v, slider.Min, slider.Max));
        ApplyCommandLineLook();
        if (_panel is not null && !_lowEnd) ApplySavedSwitches(args);
        if (host.GameOptions.BenchmarkBaseline) _panel?.Tiers.ApplyBenchmarkBaseline();
        if (host.GameOptions.Benchmark is { } tier) ApplyBenchmarkTier(tier);
        DlssOffWhereUnsupported();   // a saved DLSS: it was the start value where it cannot run too
        if (_panel is not null) Console.WriteLine(_panel.Tiers.StartLine());
    }

    /// <summary>
    /// The look as the command line chose it: Faithful or Meitou for "all", else read from the switches; the saved look stays saved
    /// (<see cref="SaveSettings"/>).
    /// </summary>
    void ApplyCommandLineLook()
    {
        if (CommandLineLook() is not (true, var faithfulLook)) return;

        _savedLook = (host.Config.FaithfulLook, true);
        host.Config.FaithfulLook = faithfulLook;
    }

    /// <summary>
    /// The switches as saved but those the command line sets (<see cref="RunOnlySettings.Keys"/>), then the saved preset (one the launcher chose,
    /// or High on a fresh/reset config) unless <c>--meitou</c> / <c>--faithful</c> chose switches: it would move them.
    /// </summary>
    void ApplySavedSwitches(string[] args)
    {
        foreach (var toggle in _panel!.Toggles)
            if (!LookPresets.HiddenSwitch(toggle.Label) && !_runOnly.Contains(SwitchKey(toggle.Label))
                    && host.Config.Graphics.TryGetValue(SwitchKey(toggle.Label), out float v) && (v >= 0.5f) != toggle.Get())
                toggle.Set(v >= 0.5f);

        // The technique choices after the switches they stand for: the launcher writes the choice alone, and it wins (a file of switches only
        // keeps them).
        foreach (var choice in _panel.Sliders.Where(s => WorldFrame.ChoiceSliders.Contains(s.Label) && !_runOnly.Contains(s.Label)))
        {
            if (host.Config.Graphics.TryGetValue(choice.Label, out float c) && MathF.Round(c) != MathF.Round(choice.Get()))
                choice.Set(Math.Clamp(c, choice.Min, choice.Max));
        }

        if (!RunOnlySettings.SwitchesOnCommandLine(args)) _panel.Tiers.ApplySavedPreset(SliderOverridden);
    }

    /// <summary>
    /// DLSS is the anti-aliasing's start value; on a GPU that cannot run it the choice becomes FSR or TAA, which ran in its place anyway
    /// (<see cref="VendorUpscalers.TakeDlssOff"/>), and the log says so once.
    /// </summary>
    void DlssOffWhereUnsupported()
    {
        if (VendorUpscalers.TakeDlssOff(host.WorldOptions.Post.Upscale, host.Streamline, host.Ngx) is not { } instead) return;
        if (_dlssOffLogged) return;

        _dlssOffLogged = true;
        Console.WriteLine($"upscaler  DLSS cannot run on this GPU: the anti-aliasing is {instead.ToString().ToUpperInvariant()} instead");
    }

    /// <summary>
    /// <c>--benchmark</c>'s tier over the default settings, and the hash of what it set for result.json; without the settings panel the run
    /// cannot set it and quits.
    /// </summary>
    void ApplyBenchmarkTier(int tier)
    {
        if (_panel is null)
        {
            Console.Error.WriteLine("--benchmark: no settings panel to set the tier with; the run stops");
            _quit = true;
            return;
        }

        _panel.Tiers.ApplyBenchmarkTier(tier);
        var settings = _panel.Sliders.Select(s => (s.Label, s.Get().ToString("R", CultureInfo.InvariantCulture)))
            .Concat(_panel.Toggles.Select(t => (SwitchKey(t.Label), t.Get() ? "on" : "off")));
        host.PlayBench.Applied = BenchmarkSpec.AppliedHash(settings);
    }

    #endregion

    #region Camera tour

    /// <summary>
    /// The cinematic camera (docs/viewer.md "Cinematic camera", F6 its editor): while it flies, previews or cuts to a key it holds the drawn camera
    /// and the rig's state is not applied; the first camera input after that hands the camera back to the rig (CameraRig.TakeOver). The hour is the
    /// game clock's (time does not follow the keys); Home puts the lens back while the editor is open, in the free camera and on a camera the cinema
    /// holds. Numpad / flies the camera across the squad in portrait order (docs/viewer.md "Squad tour"), and a double click on a far squad member
    /// flies there; both hold the camera as the cinema does.
    /// </summary>
    void SetUpCameraFlights()
    {
        _cinema = new Cinema(() => host.Camera, () => (float)host.Session.Clock.HourOfDay, null, FullScreenOn, ToggleFullScreen,
            Cinema.GameFile, lensKeysAlways: host.Duel.IsDuel);   // the duel has no floors: PageUp/PageDown zoom the lens there
        _cinema.Moved = () => _cinemaHolds = true;
        // PageUp/PageDown zoom the lens and Home puts it back in these cameras; in the strategy camera PageUp/PageDown are the game's floor keys.
        _cinema.LensKeys = () => host.Session.Camera.IsFree || _cinemaHolds;
        _cinema.Load();
        host.Input.LoopPanelClick = CinemaClick;
        _tour = new SquadTour();
        _photo = host.Photo = new PhotoMode(host)
        {
            Allowed = PhotoAllowed,
            Entering = () => _cinemaHolds = false,
        };
        // A double click on a squad member more than FlightDistance from the view flies there (Advanced settings "Character flights").
        host.Player.FlyTo = id =>
        {
            if (!host.Config.CharacterFlights || host.Duel.IsDuel || host.Session.Camera.IsFree || _cinema.Playing || _cinema.Recording
                    || TourPosition(id) is not { } at)
                return false;
            if (new Vector2(at.X - host.Camera.Target.X, at.Z - host.Camera.Target.Z).Length() <= UserConfig.FlightDistance) return false;
            host.Player.Follow = null;
            _tour.HopSeconds = host.Config.CharacterFlightSeconds;
            _tour.Fly(host.Camera, id, TourPosition);
            (_cinemaHolds, _tourFollows) = (true, true);
            return true;
        };
        // A Market house focus flies smoothly to the building's position without switching character follow on.
        host.Player.FlyToPosition = at =>
        {
            if (host.Duel.IsDuel || host.Session.Camera.IsFree || _cinema.Playing || _cinema.Recording) return false;

            float ground = new Vector2(at.X - host.Camera.Target.X, at.Z - host.Camera.Target.Z).Length();
            if (ground < 1f) return false;

            host.Player.Follow = null;
            _tour.HopSeconds = SquadTour.PointHopSeconds(ground, host.Config.CharacterFlightSeconds);
            _tour.Fly(host.Camera, at);
            (_cinemaHolds, _tourFollows) = (true, false);
            return true;
        };
        // Pressing the member again while the flight is under way (a triple tap) cuts straight to the end of it.
        host.Player.SkipFlight = id =>
        {
            if (!_tour.Active || !_tourFollows || _tour.Current != id) return;
            _tour.Finish(host.Camera, TourPosition);
            EndTour();
        };
    }

    /// <summary>
    /// Photo mode starts only over a running game scene: not the title, a loading cover, a duel, a flight of the cinema or a squad tour.
    /// </summary>
    bool PhotoAllowed() => !host.Transitions.Covered && !host.TitleScreen.TitleVisible && !host.Duel.IsDuel && host.Transitions.SkyArrival is null
        && !host.GameOptions.NoPopulation && !_cinema.Playing && !_cinema.Recording && !_tour.Active;

    /// <summary>
    /// Where a character is drawn now (the tracked position, which photo mode freezes); null when it is not in the snapshot.
    /// </summary>
    Vector3? TourPosition(CharacterId id) => host.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == id) is { } c
        ? host.Characters.TrackedPosition(c) : null;

    /// <summary>
    /// Ends the tour or flight: the rig takes the drawn camera back (as the strategy camera), and a flown-to member is followed.
    /// </summary>
    void EndTour()
    {
        _tour.Stop();
        _cinemaHolds = false;
        host.Session.Camera.TakeOver(new CameraState(host.Camera.Eye, host.Camera.Forward, Vector3.UnitY, host.Camera.Target, host.Camera.Yaw,
            host.Camera.Pitch, host.Camera.Distance, true), strategy: true);
        if (_tourFollows) host.Player.Follow = _tour.Current;   // a double-clicked member is followed, as a cut to it would be
    }

    #endregion

    #region Input

    /// <summary>
    /// The window's keyboards and mice, and the clipboard the faithful windows' edit boxes copy and paste through (headless: a clipboard of the
    /// game's own).
    /// </summary>
    void ConnectInput()
    {
        _silkInput = _window is null ? null : Silk.NET.Input.InputWindowExtensions.CreateInput(_window);
        _keyboards = _silkInput is null ? [] : _silkInput.Keyboards;
        _mice = _silkInput is null ? [] : _silkInput.Mice;
        _altClickGrab = X11PointerGrab.ForWindow(_window);
        host.Player.ClipboardRead = () => _keyboards.Count > 0 ? ClipboardText.Read(_keyboards[0]) : _headless ? _headlessClipboard : null;
        host.Player.ClipboardWrite = text =>
        {
            if (_keyboards.Count > 0) _keyboards[0].ClipboardText = text;
            else if (_headless) _headlessClipboard = text;
        };
        _lockOrbit = OperatingSystem.IsWindows() || OperatingSystem.IsLinux();
        foreach (var kb in _keyboards) ConnectKeyboard(kb);
        foreach (var mouse in _mice) ConnectMouse(mouse);
    }

    /// <summary>
    /// The interface's actions (saves, loads, a new game, the menus), the window's focus and the control tick's input actions.
    /// </summary>
    void ConnectGameEvents()
    {
        host.Player.ScreenAction += OnScreenAction;
        if (_window is not null) _window.FocusChanged += focused =>
        {
            if (focused && !_windowFocused) _frameGenPacingRestart = true;
            _windowFocused = focused;
            if (!focused)
            {
                host.Player.Highlight.CancelHold();
                host.Input.CancelSharedPress();
                host.Session.Input.ReleaseAll();
                ReleaseOrbitLock(_mice.FirstOrDefault());
                _altClickGrab?.Update(false);
                host.Player.GroundItemPicks.LabelPress = null;
            }
        };
        host.Session.Ticked += OnTicked;
    }

    /// <summary>
    /// An action of the game's screens: save, load, import and new game requests, the feedback form, the main menu, the options and exit buttons.
    /// </summary>
    void OnScreenAction(MyGuiEvent e)
    {
        var rest = host.Input.TakeScreenAction(e);
        if (rest == HostInput.ScreenActionRest.Options && _panel is not null) _panel.Visible = true;
        else if (rest == HostInput.ScreenActionRest.Exit) _quit = true;
    }

    /// <summary>
    /// After each control tick, its actions: Esc, the settings, screenshot, statistics, quicksave and quickload, floor and
    /// profiler keys, and a camera input taking the camera back from the tour or the cinema.
    /// </summary>
    void OnTicked(ActionState actions)
    {
        // The duel is for filming: Esc must not close it. The terrain sandbox and graphics studio have no game menu: Esc opens the settings.
        if (actions.Pressed(InputAction.Quit) && (host.GameOptions.TerrainSandbox is not null || host.GameOptions.GraphicsStudio is not null))
        {
            if (_panel is not null) _panel.Visible = true;
        }
        else if (actions.Pressed(InputAction.Quit) && !host.Duel.IsDuel) _quit = true;
        // Panning (or leaving for the free camera) lets go of the character the camera follows; turning and zooming keep it.
        if (actions.Held(InputAction.MoveForward) || actions.Held(InputAction.MoveBack) || actions.Held(InputAction.MoveLeft)
            || actions.Held(InputAction.MoveRight) || actions.Pressed(InputAction.ToggleFreeCamera)) host.Player.Follow = null;
        if (actions.Pressed(InputAction.ToggleSettings) && _panel is not null) _panel.Toggle();
        if (actions.Pressed(InputAction.Screenshot)) host.ScreenshotRequested = true;
        if (actions.Pressed(InputAction.ToggleStats)) host.DebugMenu.ToggleStats();
        if (actions.Pressed(InputAction.ToggleFps)) host.DebugMenu.FpsVisible = !host.DebugMenu.FpsVisible;
        host.Input.TakeGameActions(actions);
        if (actions.Pressed(InputAction.CycleProfiler) && host.DebugMenu.Profiler is not null)
            host.DebugMenu.Profiler.Showing = (FrameProfiler.Mode)(((int)host.DebugMenu.Profiler.Showing + 1) % 3);
        // The camera the cinema left (a cut, a scrub, the end of a flight) goes back to the rig at the first camera input: the free camera at
        // that eye (only it can stand anywhere), or with ; the strategy camera where the view meets the ground. A flight in progress keeps it.
        if (_tour.Active && HostInput.CameraInput(actions)) EndTour();
        else if (_cinemaHolds && !_cinema.Playing && HostInput.CameraInput(actions))
        {
            _cinemaHolds = false;
            host.Session.Camera.TakeOver(new CameraState(host.Camera.Eye, host.Camera.Forward, Vector3.UnitY, host.Camera.Target, host.Camera.Yaw,
                host.Camera.Pitch, host.Camera.Distance, true), strategy: actions.Pressed(InputAction.ToggleFreeCamera));
        }
    }

    // ---- the window and the pointer ----

    /// <summary>
    /// The framebuffer's size: the window's, or the headless run's size.
    /// </summary>
    Vector2D<int> FramebufferSizeNow() => _window is null
        ? new Vector2D<int>(host.WorldOptions.Width, host.WorldOptions.Height) : _window.FramebufferSize;

    /// <summary>
    /// The window's behaviour on macOS, which both renderers share; null elsewhere and when headless.
    /// </summary>
    IMacWindow? Mac => _display.MacWindow;

    /// <summary>
    /// Whether the window is in full screen: borderless or exclusive, on macOS its own Space.
    /// </summary>
    bool FullScreenOn() => Mac?.FullScreen ?? (_window is not null && BorderlessFullScreen.IsOn(_window));

    /// <summary>
    /// Switches the window between the chosen full screen and windowed (Alt+Enter).
    /// </summary>
    void ToggleFullScreen()
    {
        if (Mac is { } mac) mac.SetFullScreen(!mac.FullScreen);
        else _screen?.Toggle();
    }

    /// <summary>
    /// The monitor asked for (1-based): <c>--monitor</c> for its run, else the Monitor setting; null: automatic (<see cref="UserConfig.Monitor"/>),
    /// and without a window.
    /// </summary>
    int? ChosenMonitor() => _display.Monitor is not null || _window is null ? _display.Monitor : RememberedMonitor.Find(host.Config, GlfwMonitors.Names(), OnWayland);

    /// <summary>
    /// Whether the game's window is a Wayland one, which is never told where it is.
    /// </summary>
    bool OnWayland => _window?.Native?.Wayland is not null;

    /// <summary>
    /// Moves a full-screen window to the monitor the Monitor setting now names.
    /// </summary>
    void MonitorChanged()
    {
        if (_window is not null) BorderlessFullScreen.MoveTo(_window, ChosenMonitor());
    }

    /// <summary>
    /// The Graphics card setting's cards: every Vulkan device in the driver's order, with why the game cannot draw on it (null when it can).
    /// </summary>
    IReadOnlyList<(string Name, string? Unusable)> GpuCards() => [.. _display.Device.Candidates.Select(c => (c.Name, c.Unusable))];

    /// <summary>
    /// A position in window units as framebuffer pixels.
    /// </summary>
    Vector2 Pixels(Vector2 p) => _window is null ? p
        : p * new Vector2(_window.FramebufferSize.X / (float)Math.Max(_window.Size.X, 1),
            _window.FramebufferSize.Y / (float)Math.Max(_window.Size.Y, 1));

    /// <summary>
    /// The settings panel takes the mouse only while it is drawn (F7 and the cinema's clean picture hide it).
    /// </summary>
    bool PanelLive() => !host.AgentChannel.InterfaceHidden && !_cinema.Clean;

    /// <summary>
    /// Whether either of two keys is held on any keyboard.
    /// </summary>
    bool Held(SilkKey a, SilkKey b) => _keyboards.Any(k => k.IsKeyPressed(a) || k.IsKeyPressed(b));

    /// <summary>
    /// Whether a Ctrl key is held on the keyboard.
    /// </summary>
    static bool CtrlDown(Silk.NET.Input.IKeyboard keyboard) => keyboard.IsKeyPressed(SilkKey.ControlLeft)
        || keyboard.IsKeyPressed(SilkKey.ControlRight);

    /// <summary>
    /// Whether an Alt key is held.
    /// </summary>
    static bool AltDown(Silk.NET.Input.IKeyboard keyboard) => keyboard.IsKeyPressed(SilkKey.AltLeft) || keyboard.IsKeyPressed(SilkKey.AltRight);

    /// <summary>
    /// The key a modal window takes: the keypad's Enter as Enter.
    /// </summary>
    static EngineKey? ModalKeyOf(SilkKey k) => k == SilkKey.KeypadEnter ? EngineKey.Enter : KeyMap.Map(k);

    // ---- keyboard ----

    /// <summary>
    /// Whether a text field takes the keys (the settings panel, the debug menu's field, the dev console, an edited UI field).
    /// </summary>
    bool TextFieldFocused() => _panel?.Modal == true || host.ReplaysDialog.IsTyping || host.DebugMenu.DebugMenuOpen && host.DebugMenu.DebugMenuTakesText
        || host.DevConsoleHost.ConsoleOpen || host.Player.UiEditing;

    /// <summary>
    /// Whether a held key repeats: a text field's erase and caret keys, or the debug menu's arrows (its list scrolls with them).
    /// </summary>
    bool Repeats(SilkKey k) => k is SilkKey.Backspace or SilkKey.Delete or SilkKey.Left or SilkKey.Right or SilkKey.Up or SilkKey.Down
        && (TextFieldFocused() || host.DebugMenu.DebugMenuOpen);

    /// <summary>
    /// Repeats a held erase or caret key in a text field (<see cref="_heldEditKey"/>): when its time has come, again 30 times a second; a release or
    /// the field closing stops it.
    /// </summary>
    void RepeatEditKey()
    {
        if (_heldEditKey is not { } held || Stopwatch.GetTimestamp() < held.Next) return;
        if (!held.Keyboard.IsKeyPressed(held.Key) || !Repeats(held.Key))
        {
            _heldEditKey = null;
            return;
        }
        _heldEditKey = held with { Next = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 30 };
        OnKeyDown(held.Keyboard, held.Key);
    }

    /// <summary>
    /// Hooks a keyboard's key down (with the edit-key repeat), key up (Shift, the session's keys, the build mode's) and typed characters.
    /// </summary>
    void ConnectKeyboard(Silk.NET.Input.IKeyboard kb)
    {
        KeyboardLabels.Connect(_window);
        kb.KeyDown += (keyboard, k, _) =>
        {
            KeyboardLabels.Refresh();
            _heldEditKey = Repeats(k) ? (keyboard, k, Stopwatch.GetTimestamp() + Stopwatch.Frequency / 2) : null;
            OnKeyDown(keyboard, k);
        };
        kb.KeyUp += (keyboard, k, _) =>
        {
            if (_heldEditKey?.Key == k) _heldEditKey = null;
            if (k is SilkKey.ShiftLeft or SilkKey.ShiftRight)
            {
                _shiftDown = false;
                host.Player.SlowModifier = false;
            }
            host.Player.HeldModifiers = InputBindings.Modifiers(CtrlDown(keyboard), _shiftDown, AltDown(keyboard));
            if (KeyMap.Map(k) is { } key)
            {
                host.Session.Input.SetKey(key, false);
                _panel?.KeyUp(key);
                host.Player.Build.BuildKeyUp(key);
            }
            if (_altClickGrab is { Active: true } && !AltClickHeld()) _altClickGrab.Update(false);
        };
        TypedCharacters.Connect(_window, kb, OnKeyChar);
    }

    /// <summary>
    /// A typed character to the first that takes text: the dev console, the settings panel, the sandbox picker, the debug menu, else the
    /// game's interface.
    /// </summary>
    void OnKeyChar(char value)
    {
        if (host.Transitions.Covered) return;
        if (host.DevConsoleHost.ConsoleOpen) host.DevConsoleHost.DevConsole.Type(value);
        else if (_panel?.Modal == true) _panel.TextInput(value);
        else if (host.Sandbox.SandboxPicker is { Open: true }) host.Sandbox.SandboxPicker.TextInput(value);
        else if (host.DebugMenu.DebugMenuOpen && host.DebugMenu.DebugMenuTakesText) host.DebugMenu.DebugMenuText(value);
        else if (_photo.TextInput(value)) { }   // a preset's name being typed
        else if (host.ReplaysDialog.TextInput(value)) { }
        else host.Player.UiText(value);
    }

    /// <summary>
    /// A key goes to the first that takes it: the loading screen, a modal window, the interface's own toggles, the game's interface, then the game.
    /// </summary>
    void OnKeyDown(Silk.NET.Input.IKeyboard keyboard, SilkKey k)
    {
        if (k is SilkKey.ShiftLeft or SilkKey.ShiftRight)
        {
            _shiftDown = true;
            host.Player.SlowModifier = true;
        }
        host.Player.HeldModifiers = InputBindings.Modifiers(CtrlDown(keyboard), _shiftDown, AltDown(keyboard));
        if (k == SilkKey.Enter && (keyboard.IsKeyPressed(SilkKey.AltLeft) || keyboard.IsKeyPressed(SilkKey.AltRight)))
        {
            host.Player.Highlight.CancelHold(stillHeld: true);
            ToggleFullScreen();
            return;
        }
        if (host.Transitions.Covered)
        {
            if (k is SilkKey.Escape or SilkKey.Space) host.Transitions.SkyArrival?.Skip();
            if (k is SilkKey.Left or SilkKey.Right) host.Loader.Screen?.StepSlide(k == SilkKey.Right ? 1 : -1);
            host.Loader.Screen?.SkipSplash();
            return;
        }
        if (ModalKey(keyboard, k) || ChordKey(keyboard, k) || PhotoKey(keyboard, k) || InterfaceKey(keyboard, k)) return;
        var uiKey = k == SilkKey.KeypadEnter && host.Player.FaithfulScreens.IsOpen("message") ? EngineKey.Enter : KeyMap.Map(k);
        if (uiKey is { } mappedUi && host.Player.UiKey(mappedUi, CtrlDown(keyboard), _shiftDown)) return;
        GameKey(keyboard, k);
    }

    /// <summary>
    /// The dev console, the settings panel, the sandbox's animation list, the debug menu, the inspector and the interior editor each take every key
    /// while open.
    /// </summary>
    bool ModalKey(Silk.NET.Input.IKeyboard keyboard, SilkKey k)
    {
        var held = InputBindings.Modifiers(CtrlDown(keyboard), _shiftDown, AltDown(keyboard));
        // While the dev console is open it takes every key (except its own toggle binding, which closes it).
        if (host.DevConsoleHost.ConsoleOpen)
        {
            if (KeyMap.Map(k) is { } consoleKey && host.DevConsoleHost.IsConsoleToggle(consoleKey, held))
                host.DevConsoleHost.ToggleConsole();
            else
                host.DevConsoleHost.ConsoleKey(keyboard, k);
            return true;
        }
        host.Player.UiVisible = PanelLive() && !host.GameOptions.NoPopulation;
        if (host.ReplaysDialog.IsOpen)
        {
            if (ModalKeyOf(k) is { } replayDialogKey) host.ReplaysDialog.KeyDown(replayDialogKey, k == SilkKey.Escape);
            return true;
        }
        if (_panel?.Modal == true)
        {
            if (ModalKeyOf(k) is { } settingsKey)
            {
                if (settingsKey is EngineKey.F8 or EngineKey.PrintScreen) host.ScreenshotRequested = true;
                else _panel.KeyDown(settingsKey, _shiftDown, CtrlDown(keyboard), AltDown(keyboard));
            }
            return true;
        }
        if (host.Sandbox.SandboxPicker is { Open: true })
        {
            if (ModalKeyOf(k) is { } pickerKey) host.Sandbox.SandboxPicker.KeyDown(pickerKey);
            return true;
        }
        // ToggleConsole (rebindable, default Insert / Ctrl+`) opens the dev console; F10 (when enabled in Advanced settings) opens the debug menu.
        if (KeyMap.Map(k) is { } mapped)
        {
            if (host.DevConsoleHost.IsConsoleToggle(mapped, held))
            {
                host.DevConsoleHost.ToggleConsole();
                return true;
            }
            if (DebugMenuBinding(mapped, held)) return true;
        }
        // The debug menu takes every key while its selection takes typed text, else only the navigation and activation keys; the rest are the game's.
        if (host.DebugMenu.DebugMenuOpen)
        {
            if (ModalKeyOf(k) is not { } menuKey) return false;
            if (!host.DebugMenu.DebugMenuTakesText && !DebugMenu.DebugMenuTakesKey(menuKey)) return false;
            host.DebugMenu.DebugMenuKey(menuKey, _shiftDown);
            return true;
        }
        // The pick & collision inspector's menu (opened from F10's Tools row, DebugMenu): while open it takes every key, like F10's (before the game
        // interface, whose Esc would open the game menu instead).
        if (host.DebugMenu.InspectorMenuOpen)
        {
            if (ModalKeyOf(k) is { } inspectorKey) host.DebugMenu.InspectorMenuKey(inspectorKey);
            return true;
        }
        return false;
    }

    /// <summary>
    /// A key that goes down with modifiers held as a tick-resolved chord (<see cref="InputBindings.TakeChord"/>): it reaches that key action only,
    /// before photo mode, the interface and the game's other bindings (yielding to build-map chords while build mode is active). Not while a text
    /// field has the keys, over the title or in photo mode.
    /// </summary>
    bool ChordKey(Silk.NET.Input.IKeyboard keyboard, SilkKey k)
    {
        if (host.Player.UiEditing || host.Player.TitleOpen || _photo.Active || KeyMap.Map(k) is not { } key) return false;

        var held = InputBindings.Modifiers(CtrlDown(keyboard), _shiftDown, AltDown(keyboard));
        if (host.Player.Build.Active && host.Session.Bindings.HasChord(key, held, buildMap: true)) return false;
        if (!host.Session.Bindings.TakeChord(key, held)) return false;

        host.Session.Input.SetKey(key, true);
        return true;
    }

    /// <summary>
    /// A key while photo mode is on or starts it (see <see cref="PhotoMode.KeyDown"/>); not while a text field has the keyboard, not in the terrain
    /// sandbox (P is its patrol key) or with a window open over the game.
    /// </summary>
    bool PhotoKey(Silk.NET.Input.IKeyboard keyboard, SilkKey k)
    {
        if (!PhotoHears()) return false;
        if (ModalKeyOf(k) is not { } key) return _photo.Active;
        if (!PhotoCanTake()) return false;
        return _photo.KeyDown(key, k == SilkKey.Escape, InputBindings.Modifiers(CtrlDown(keyboard), _shiftDown, AltDown(keyboard)));
    }

    /// <summary>
    /// Photo mode hears keys and buttons: no text field has the keyboard and the run has a world (not the terrain sandbox's patrol key).
    /// </summary>
    bool PhotoHears() => !host.Player.UiEditing && !host.GameOptions.NoPopulation;

    /// <summary>
    /// Photo mode may take a key or button: it is on, or it may start (not in the terrain sandbox, no window open over the game).
    /// </summary>
    bool PhotoCanTake() => _photo.Active || (!host.Sandbox.IsSandbox && !host.Player.ModalOpen);

    /// <summary>
    /// F7 hides the interface, Ctrl+C / Ctrl+V the free camera's code, the settings key opens the panel, Esc with the interface hidden brings it
    /// back.
    /// </summary>
    bool InterfaceKey(Silk.NET.Input.IKeyboard keyboard, SilkKey k)
    {
        var held = InputBindings.Modifiers(CtrlDown(keyboard), _shiftDown, AltDown(keyboard));

        // toggle_bar (F7, rebindable) hides the game's interface.
        if (KeyMap.Map(k) is { } hideKey && !host.Player.UiEditing && host.Input.ToggleInterface(hideKey, held)) return true;

        if (KeyMap.Map(k) is { } replayKey && !host.Player.UiEditing)
        {
            if (host.Session.Bindings.Matches(InputAction.ToggleReplayMode, replayKey, held))
            {
                host.Replays.ToggleReplayMode();
                return true;
            }
            if (host.Session.Bindings.Matches(InputAction.ToggleReplayRecord, replayKey, held))
            {
                host.Replays.ToggleRecording();
                return true;
            }
            if (host.Session.Bindings.Matches(InputAction.SaveInstantReplay, replayKey, held))
            {
                host.Replays.SaveInstantReplay();
                return true;
            }
            if (host.Replays.InReplay && host.Replays.Bar.KeyDown(host, replayKey)) return true;
        }

        // Only in the free camera: elsewhere Ctrl+C and Ctrl+V keep their own meaning, and so do they in a focused edit box.
        if (k is SilkKey.C or SilkKey.V && host.Session.Camera.IsFree && !host.Player.UiEditing && CtrlDown(keyboard))
        {
            CameraCodeKey(keyboard, k);
            return true;
        }
        if (_panel is not null && KeyMap.Map(k) is { } settingsToggle
                && host.Session.Bindings.Matches(InputAction.ToggleSettings, settingsToggle, held))
        {
            _panel.Visible = true;
            return true;
        }
        // Esc is the game menu's, never Quit's while there is a game: with the interface hidden (F7) it comes back with the menu open,
        // under the cinema's clean picture it does nothing.
        if (k == SilkKey.Escape && !host.GameOptions.NoPopulation && !host.Player.UiVisible)
        {
            if (host.AgentChannel.InterfaceHidden && !_cinema.Clean)
            {
                host.AgentChannel.InterfaceHidden = false;
                host.Player.UiVisible = true;
                host.Player.UiKey(EngineKey.Escape);
            }
            return true;
        }
        return false;
    }

    /// <summary>
    /// Ctrl+C copies the free camera's position as a viewer camera code, Ctrl+V flies the free camera to the code (or a feedback report's camera
    /// location) in the clipboard.
    /// </summary>
    void CameraCodeKey(Silk.NET.Input.IKeyboard keyboard, SilkKey k)
    {
        if (k == SilkKey.C)
        {
            string code = WorldCameraCode.Encode(host.Camera);
            keyboard.ClipboardText = code;
            Console.WriteLine($"camera    copied {code} ({WorldCameraCode.Describe(host.Camera)})");
        }
        else if (WorldCameraCode.Decode(ClipboardText.Read(keyboard)) is { } pose)
        {
            // The code's orbit (target, yaw, pitch, distance) as the free camera's eye and look direction.
            Vector3 back = new(MathF.Cos(pose.Pitch) * MathF.Sin(pose.Yaw), MathF.Sin(pose.Pitch), MathF.Cos(pose.Pitch) * MathF.Cos(pose.Yaw));
            host.Session.Camera.TakeOver(new CameraState(pose.Target + back * pose.Distance, -back, Vector3.UnitY, pose.Target, pose.Yaw, pose.Pitch,
                pose.Distance, true), strategy: false);
            host.Player.Follow = null;
            Console.WriteLine("camera    moved to the clipboard's camera code");
        }
        else Console.WriteLine("camera    the clipboard holds no camera code (Ctrl+C in a viewer copies one) or feedback camera location");
    }

    /// <summary>
    /// The keys the interface left: the squad tour, the cinema, the fps counter, the debug combinations, then the game's input bindings.
    /// </summary>
    void GameKey(Silk.NET.Input.IKeyboard keyboard, SilkKey k)
    {
        bool ctrl = CtrlDown(keyboard);
        bool cameraKey = host.Input.CameraKeyAllowed(k);

        if (host.Input.SquadTourKey(k))
        {
            ToggleSquadTour();
            return;
        }

        var mapped = KeyMap.Map(k);
        var mods = host.Player.HeldModifiers;
        bool boundChord = mods != KeyModifiers.None && mapped is { } chordKey
            && (host.Session.Bindings.HasChord(chordKey, mods, buildMap: false)
                || (host.Player.Build.Active && host.Session.Bindings.HasChord(chordKey, mods, buildMap: true)));
        // F6 opens the editor, which also takes Space, Delete and the lens keys.
        // A free camera numpad key bound to an action (the orders hotkeys, NUM0..NUM8 by default, or any the player binds) is the
        // game's, except with Ctrl (saving a shot, unless that exact chord is bound) or the cinema's editor open (F6).
        bool hotkey = !host.Duel.IsDuel && !_cinema.EditorVisible && mapped is { } gameKey
            && (boundChord || (!ctrl && (host.Player.GameHotkeys.IsHotkey(gameKey) || host.Session.Bindings.IsNumpadBound(gameKey)
                || host.Player.Build.OwnsBuildNumpad(gameKey))));

        if (cameraKey && !hotkey && Enum.TryParse(k.ToString(), out CinemaKey cinemaKey) && _cinema.OnKey(cinemaKey, ctrl, _shiftDown))
            return;

        // Consume the modified F9 before the quickload binding (unless that exact chord is bound). Keep Ctrl+F9 where the desktop passes it through.
        if (!boundChord && k == SilkKey.F9 && (_shiftDown || ctrl))
        {
            host.DebugMenu.FpsVisible = !host.DebugMenu.FpsVisible;
            return;
        }
        if (mapped is not { } key || (!boundChord && DebugKey(key, ctrl))) return;
        if (host.Player.Build.BuildKey(key, _shiftDown)) return;
        if (!host.Session.Bindings.HasChord(key, host.Player.HeldModifiers, buildMap: false)) host.Session.Input.SetKey(key, true);
        host.Player.GameHotkeys.Key(key, _shiftDown);
        host.Sandbox.SandboxKey(key);
        if (host.Duel.IsDuel && key == EngineKey.Backspace) host.Duel.DuelRestartRequested = true;
        if (host.Battle.IsBattle && key == EngineKey.Backspace) host.Battle.BattleRestartRequested = true;
    }

    /// <summary>
    /// Numpad /: the squad tour starts, or the one under way ends.
    /// </summary>
    void ToggleSquadTour()
    {
        if (_tour.Active) EndTour();
        else if (!_cinema.Playing && !_cinema.Recording)
        {
            host.Player.Follow = null;
            _tour.HopSeconds = host.Config.CharacterFlightSeconds;
            _tourFollows = false;
            _tour.Start(host.Camera, [.. host.Player.PortraitBar.SquadBarMembers().Select(c => c.Id)], TourPosition);
            if (_tour.Active) _cinemaHolds = true;
            else Console.WriteLine("squad tour: nobody else in the squad to fly to");
        }
    }

    /// <summary>
    /// The Shift combinations: Meitou on and off (F1), the skin switch alone (F2), the navmesh view (F11), the VRAM pie and dump (F12).
    /// </summary>
    bool DebugKey(EngineKey key, bool ctrl)
    {
        if (!_shiftDown) return false;
        if (key == EngineKey.F1)
        {
            Console.WriteLine(_meitou.Toggle());
            host.Config.FaithfulLook = !_meitou.On;
            return true;
        }
        if (key == EngineKey.F2 && _switches.FirstOrDefault(e => e.Id == "skin") is { } skin)   // the skin switch alone, to compare faces
        { skin.IsMeitou = !skin.IsMeitou; Console.WriteLine($"skin      {skin.State}"); return true; }
        if (key == EngineKey.F11)
        {
            // Ctrl+Shift+F11 is the original's navmesh rebuild, which players press by habit: not the view.
            if (!ctrl) host.DebugOverlays.ToggleNavOverlay();
            return true;
        }
        if (ctrl && key == EngineKey.F12)
        {
            DumpVram(host.DebugMenu.Profiler);
            return true;
        }
        // the VRAM pie (F12 alone cycles the profiler); the very first Shift+F12 explains where the level editor moved
        if (key == EngineKey.F12)
        {
            if (host.LevelEditorHost.ShowShiftF12Hint("F10")) return true;
            if (host.DebugMenu.Profiler is not null) host.DebugMenu.Profiler.ShowVram = !host.DebugMenu.Profiler.ShowVram;
            return true;
        }
        return false;
    }

    // ---- mouse ----

    /// <summary>
    /// Hooks a mouse's buttons (a press under the loading screen skips the splash), moves and wheel.
    /// </summary>
    void ConnectMouse(Silk.NET.Input.IMouse mouse)
    {
        mouse.MouseDown += (m, b) =>
        {
            if (host.Transitions.Covered)
            {
                if (b == SilkButton.Left && host.Loader.Screen?.Click(Pixels(_orbitAnchor ?? m.Position)) == true) return;
                host.Loader.Screen?.SkipSplash();
                return;
            }
            PointerDown(KeyMap.Map(b), Pixels(_orbitAnchor ?? m.Position));
        };
        mouse.MouseUp += (m, b) => PointerUp(KeyMap.Map(b), Pixels(_orbitAnchor ?? m.Position));
        mouse.MouseMove += OnMouseMove;
        mouse.Scroll += (m, wheel) =>
        {
            if (host.Transitions.Covered || PanelLive() && _panel?.Scroll(wheel.Y) == true) return;
            var wheelAt = Pixels(_orbitAnchor ?? m.Position);
            if (host.ReplaysDialog.Wheel(wheelAt, wheel.Y)) return;
            if (host.Replays.Bar.Wheel(wheelAt, wheel.Y)) return;
            if (_photo.Active)
            {
                // Over the panel the wheel steps the setting under it; over the picture it zooms, or sets the fly speed with Alt.
                if (!_photo.Panel.Wheel(wheelAt, wheel.Y))
                    _photo.Wheel(wheel.Y, Held(SilkKey.AltLeft, SilkKey.AltRight));
                return;
            }

            var at = wheelAt;
            // The debug menu takes the wheel over its panel while it is open; elsewhere the wheel zooms the camera as usual.
            if (PanelLive() && _overlay is not null && host.DebugMenu.DebugMenuOpen && host.DebugMenu.DebugMenuContains(at))
            {
                host.DebugMenu.Scroll(wheel.Y);
                return;
            }
            if (PanelLive() && !host.Config.SandboxPanelCollapsed && host.Sandbox.SandboxPicker?.Scroll(wheel.Y) == true) return;
            if (!_cinema.Contains(at) && !host.Player.UiScroll(at, wheel.Y) && !(PanelLive() && host.Player.ContainsUi(at)))
                host.Session.Input.AddWheel(wheel.Y);
        };
    }

    /// <summary>
    /// The press of a pointer button, shared by the window's events and the control channel's <c>click</c> (which injects them at a pixel).
    /// </summary>
    void PointerDown(EngineButton? physical, Vector2 at)
    {
        if (physical is { } down) host.Session.Input.SetPointer(down, true);
        if (host.ReplaysDialog.IsOpen)
        {
            host.ReplaysDialog.MouseDown(at, back: physical == EngineButton.Right);
            return;
        }
        if (host.Replays.Bar.MouseDown(at, back: physical == EngineButton.Right)) return;
        if (_photo.Active)
        {
            PhotoPointerDown(physical, at);
            return;
        }

        host.Player.UiVisible = PanelLive() && !host.GameOptions.NoPopulation;
        bool select = physical is { } pressed && host.Input.InterfaceButton(pressed) == EngineButton.Left;   // the interface's left button
        if (PanelLive() && physical is { } settingsButton && _panel?.MouseDown(at, settingsButton) == true)
        {
            _panelDrag = true;
            return;
        }
        if (PanelLive() && _panel?.Contains(at) == true) return;
        if (physical is { } bound && HostButton(bound)) return;
        // The debug menu, F12's legend and F11's checkboxes.
        if (select && host.Input.PanelClick(at, menuDrawn: PanelLive() && _overlay is not null))
        {
            _debugMenuClick = true;
            return;
        }
        if (select && PanelLive() && !host.Config.SandboxPanelCollapsed && host.Sandbox.SandboxPicker?.MouseDown(at) == true) return;
        if (select && PanelLive() && host.Sandbox.SandboxToggleClick(at)) return;
        // The cinema's editor: its clicks never select or move characters.
        if (select && _cinema.MouseDown(at)) return;
        if (_cinema.Contains(at)) return;
        if (physical is { } button)
        {
            // Ctrl and Highlight (Alt) with the right button: pick up / put down and loot (docs/game/ui-input.md, Meitou's carry bindings).
            bool ctrl = Held(SilkKey.ControlLeft, SilkKey.ControlRight);
            bool alt = host.Input.HighlightHeld();
            var seen = host.Input.PressedButton(button, at);
            if (host.Input.SharedPointerDown(button, seen, at, _shiftDown, ctrl, alt)) return;
            if (host.Player.MouseDown(seen, at, _shiftDown, ctrl, alt)) return;
            host.Session.Input.SetMouseButton(button, true);
        }
    }

    /// <summary>
    /// A key's Select click on the cinema's editor, over at once; true when the editor lies there.
    /// </summary>
    bool CinemaClick(Vector2 at)
    {
        if (!_cinema.Contains(at)) return false;

        if (_cinema.MouseDown(at)) _cinema.MouseUp();
        return true;
    }

    /// <summary>
    /// A mouse button bound to one of the host's key-down actions, as the original sends every button through its key bindings (docs/game/ui-input.md,
    /// Mouse buttons): the debug menu, photo mode's (while it is on, it takes the interface key) and the interface keys, before the interface or
    /// photo mode sees the press (the settings key reaches the tick, <see cref="OnTicked"/>). Never the Select or Command button, nor while the
    /// console, the settings or the animation list has the keys. True when taken.
    /// </summary>
    bool HostButton(EngineButton button)
    {
        if (host.Input.ClickButton(button)) return false;

        var held = ButtonModifiers();
        if (host.DevConsoleHost.ConsoleOpen)
        {
            if (!host.DevConsoleHost.IsConsoleToggle(button, held)) return false;

            host.DevConsoleHost.ToggleConsole();
            return true;
        }
        if (_panel?.Modal == true || host.Sandbox.SandboxPicker is { Open: true }) return false;

        if (host.DevConsoleHost.IsConsoleToggle(button, held))
        {
            host.DevConsoleHost.ToggleConsole();
            return true;
        }
        if (DebugMenuBinding(button, held)) return true;
        if (PhotoHears() && PhotoCanTake() && _photo.ButtonDown(button, held)) return true;
        return !_photo.Active && !host.Player.UiEditing && host.Input.ToggleInterface(button, held);
    }

    /// <summary>
    /// <paramref name="binding"/> pressed with <paramref name="held"/> is the debug menu's key (F10, rebindable, enabled in Advanced settings):
    /// opens or closes the menu.
    /// </summary>
    bool DebugMenuBinding(Binding binding, KeyModifiers held)
    {
        if (!host.Config.DebugMenuEnabled || !host.Session.Bindings.Matches(InputAction.ToggleDebugMenu, binding, held)) return false;

        host.DebugMenu.ToggleMenu();
        return true;
    }

    /// <summary>
    /// The modifiers held during a mouse press.
    /// </summary>
    KeyModifiers ButtonModifiers() =>
        InputBindings.Modifiers(Held(SilkKey.ControlLeft, SilkKey.ControlRight), _shiftDown, Held(SilkKey.AltLeft, SilkKey.AltRight));

    /// <summary>
    /// Photo mode's press: the panel takes the left button (the right one steps a choice back), a left click on the picture sets the focus point; no
    /// click reaches the world (no selecting, no orders), the camera sees the other buttons.
    /// </summary>
    void PhotoPointerDown(EngineButton? physical, Vector2 at)
    {
        if (physical is { } bound && HostButton(bound)) return;
        if (physical == EngineButton.Left && _photo.Panel.MouseDown(at)) return;
        if (_photo.Panel.Contains(at))
        {
            if (physical == EngineButton.Right) _photo.Panel.MouseDown(at, back: true);   // a choice steps back
            return;
        }

        if (physical == EngineButton.Left)
        {
            // A click on the picture is where the lens focuses, or on the Pose tab the character it chooses or drags.
            var size = FramebufferSizeNow();
            _photo.PicturePress(at, new Vector2(size.X, size.Y), Held(SilkKey.ControlLeft, SilkKey.ControlRight));
            return;
        }

        if (physical is { } button) host.Session.Input.SetMouseButton(button, true);
    }

    /// <summary>
    /// The release of a pointer button (see <see cref="PointerDown"/>).
    /// </summary>
    void PointerUp(EngineButton? physical, Vector2 at)
    {
        if (physical is { } up) host.Session.Input.SetPointer(up, false);
        if (host.ReplaysDialog.IsOpen)
        {
            host.ReplaysDialog.MouseUp(at, physical);
            return;
        }
        if (host.Replays.Bar.MouseUp(at, physical)) return;
        if (_photo.Active)
        {
            _photo.Panel.MouseUp(at, physical);
            if (physical == EngineButton.Left)
            {
                _photo.Poses.Release();
                _photo.Lights.Release();
                _photo.Gizmo.Release();
            }
            if (physical is { } photoButton) host.Session.Input.SetMouseButton(photoButton, false);
            return;
        }

        bool cinemaDrag = _cinema.MouseUp();
        bool selectUp = physical is { } lifted && host.Input.InterfaceButton(lifted) == EngineButton.Left;
        bool pickerRelease = selectUp && host.Sandbox.SandboxPicker?.MouseUp(at) == true;
        bool suppressPlayerUp = host.Transitions.Covered || cinemaDrag || pickerRelease || _panelDrag || _debugMenuClick
            || _panel?.Modal == true;
        if (physical is { } released && !host.Input.SharedPointerUp(released, allowClick: !suppressPlayerUp) && !suppressPlayerUp)
            host.Player.MouseUp(host.Input.ReleasedButton(released), at, _shiftDown);
        _debugMenuClick = false;
        _panel?.MouseUp(at, physical);
        _panelDrag = false;
        if (physical is { } button) host.Session.Input.SetMouseButton(button, false);
    }

    /// <summary>
    /// A pointer move: the orbit's drag (locked or held), the settings panel's drag, the interface's hover and the camera's mouse input.
    /// </summary>
    void OnMouseMove(Silk.NET.Input.IMouse m, Vector2 p)
    {
        UpdateAltClickGrab(m, _altClickOver);
        if (_lockOrbit && _windowFocused && _lastMouse is { } slowFrom && SlowsPointer())
        {
            var step = _orbitLocking ? Vector2.Zero : p - slowFrom;
            if (_orbitAnchor is null) LockPointer(m);
            else _lastMouse = p;
            MoveSlowed(step * BuildGizmo.PrecisionScale);
            return;
        }
        if (_orbitAnchor is not null)
        {
            // Locked: p is GLFW's virtual position, only its movement counts, and not under a loading screen or the interface (as below).
            if (_lastMouse is { } prev && !_orbitLocking && !host.Transitions.Covered && !host.Player.UiCapturesPointer && !host.Player.ModalOpen)
                host.Input.AddMouseDelta(p.X - prev.X, p.Y - prev.Y);
            _lastMouse = p;
            return;
        }
        host.Session.Input.SetMousePosition(p.X, p.Y);
        if (host.Transitions.Covered)
        {
            _lastMouse = p;
            host.Loader.Screen?.PointerMove(Pixels(p));
            return;
        }
        if (host.ReplaysDialog.MouseMove(Pixels(p)))
        {
            _lastMouse = p;
            return;
        }
        if (!host.Input.OrbitHeld() && host.Replays.Bar.MouseMove(Pixels(p)))
        {
            _lastMouse = p;
            return;
        }
        if (PanelLive() && _panel?.MouseMove(Pixels(p)) == true || _panelDrag)
        {
            _lastMouse = p;
            return;
        }
        // Photo mode's Pose tab: the chosen character follows the pointer over the ground while it is dragged.
        if (_photo.Active && _photo.Poses.Dragging) _photo.Poses.Drag(Pixels(p));
        if (_photo.Active && _photo.Lights.Dragging) _photo.Lights.Drag(host.Player, Pixels(p));
        if (_photo.Active && _photo.Gizmo.Dragging) _photo.Gizmo.Drag(host.Player, Pixels(p));
        if (_cinema.MouseMove(Pixels(p))
            || _photo.Active && !host.Input.OrbitHeld()
                && (_photo.Poses.Dragging || _photo.Lights.Dragging || _photo.Gizmo.Dragging || _photo.Panel.MouseMove(Pixels(p))))
        {
            _lastMouse = p;
            return;
        }
        host.Input.SharedPointerMove(Pixels(p));
        bool hold = _windowFocused && _lastMouse is not null && host.Input.MouseLook();
        host.Player.MouseMove(Pixels(hold ? _lastMouse!.Value : p));
        if (host.Player.UiCapturesPointer || host.Player.ModalOpen)
        {
            _lastMouse = p;
            return;
        }
        if (_lastMouse is { } last) host.Input.AddMouseDelta(p.X - last.X, p.Y - last.Y);
        if (hold && _lockOrbit)
        {
            // Locked here, not with the cursor mode at the end of the frame: until then the pointer moves on, and GLFW counts that movement
            // twice (X11) or drops it (Wayland) when the lock starts. Movement is then measured from where GLFW's virtual position starts.
            host.Session.Input.SetMousePosition(_lastMouse!.Value.X, _lastMouse.Value.Y);
            LockPointer(m);
            return;
        }
        if (hold)
        {
            host.Input.HoldPointer(m, _lastMouse!.Value);
            return;
        }
        _lastMouse = p;
    }

    /// <summary>
    /// Locks the pointer where it last was (<see cref="_orbitAnchor"/>) until <see cref="ReleaseOrbitLock"/>.
    /// </summary>
    void LockPointer(Silk.NET.Input.IMouse m)
    {
        _orbitAnchor = _lastMouse;
        _orbitLocking = true;
        _cursorBeforeOrbit = _windowCursor;
        _altClickGrab?.Update(false);
        m.Cursor.CursorMode = _windowCursor = Silk.NET.Input.CursorMode.Disabled;
        _lastMouse = m.Position;
    }

    /// <summary>
    /// Whether the pointer is locked and moved here for a slowed gizmo drag. Not on Wayland, where no program can put it back down elsewhere: the
    /// gizmo slows what it drags by itself there (<see cref="BuildGizmo.PointerSlowed"/>).
    /// </summary>
    bool SlowsPointer() => !OnWayland && host.Input.SlowGizmoDrag();

    /// <summary>
    /// Moves the locked pointer of a slowed gizmo drag by <paramref name="step"/>, within the window, and the drag with it.
    /// </summary>
    void MoveSlowed(Vector2 step)
    {
        var size = new Vector2(_window!.Size.X, _window.Size.Y);
        var at = Vector2.Clamp(_orbitAnchor!.Value + step, Vector2.Zero, Vector2.Max(size - Vector2.One, Vector2.Zero));
        _orbitAnchor = at;
        host.Player.Build.Gizmo.PointerSlowed = true;
        host.Session.Input.SetMousePosition(at.X, at.Y);
        host.Input.SharedPointerMove(Pixels(at));
        host.Player.MouseMove(Pixels(at));
    }

    // ---- a frame ----

    #endregion

    #region Frame loop

    /// <summary>
    /// One frame of the loop: input, the world's ticks, the camera, the audio, then the picture drawn and presented. False ends the loop (the window
    /// closed, the control channel quit).
    /// </summary>
    bool Frame()
    {
        Rendering.Frame.FrameTick.Advance();
        SteamSession.Current?.Frame();
        host.Discord.Frame(host);
        host.PlayBench.BenchLap(PlayBench.BenchTail);
        _display.BeginLatencyFrame();   // DLSS frame generation's Reflex: before the input is read
        if (Mac is { } mac) mac.HandleEvents("a frame");
        else _window?.DoEvents();
        _orbitLocking = false;
        if (_window?.IsClosing == true) return false;
        ApplyModeOnFocus();
        if (host.RunStopping())
        {
            _quit = true;
            return false;
        }
        RepeatEditKey();
        double now = _frame.Elapsed.TotalSeconds, dt = now - _last;
        _last = now;
        bool loading = host.Transitions.UnpacedLoading;
        double frameDt = BeginFrameTime(dt);

        // A headless reveal can follow a slow upload or HUD build. None of that covered time belongs to the first live tick.
        if (loading && !host.Transitions.Covered) (dt, frameDt) = (0, 0);

        AdvanceWorld(frameDt);
        MoveCamera(dt);
        host.AgentChannel.PollControl();
        string? takeFile = _cinema.TakeFrame();
        PlaceSceneCameras();
        host.PlayBench.BenchLap(3);
        host.Sound.UpdateAudio(dt);
        host.PlayBench.BenchLap(4);
        AdvanceTitleAndArrival(frameDt);
        KeepEyeAboveGround();
        host.CameraSync.SendView();
        var size = FramebufferSizeNow();
        // Until the warm-up's frames run smoothly the water reflection draws everything and the sky its cloud volume, so their pipelines are made
        // under the cover (ReflectionPass.Warm, SkyClouds.Warm).
        bool warmPasses = host.Transitions.Warming && host.Transitions.SmoothSeconds == 0;
        if (host.Gpu.Reflection is { } reflection) reflection.Warm = warmPasses;
        host.Gpu.Sky.Clouds.Warm = warmPasses;
        host.CameraSync.UpdateView(size.X, size.Y);
        FollowDisplayMode();
        var pointer = PreparePointer(takeFile);
        host.PlayBench.BenchLap(5);
        if (_display.BeginFrame(size.X, size.Y)) DrawFrame(size, pointer, takeFile);
        else host.AgentChannel.FrameNotDrawn();
        if (pointer.Mouse is { } mouse) UpdateAltClickGrab(mouse, _altClickOver = OverAltClickTarget(pointer.At));
        UpdateStats(dt);
        _totalFrames++;
        if (host.GameOptions.QuitAfter is { } quitAfter && now >= quitAfter)
        {
            PrintRunSummary(now);
            _quit = true;
        }
        double period = FramePeriod();
        if (period > 0) GameLoop.Limit(_frame, now, period);
        return true;
    }

    /// <summary>
    /// The run is a benchmark or a still: its frames are not paced in the background and the Dock icon shows no progress, as on the Metal path.
    /// </summary>
    bool Unpaced => host.GameOptions.Benchmark is not null || host.GameOptions.Sweep is not null || host.GameOptions.PlayBench is not null
        || host.WorldOptions.Screenshot is not null;

    /// <summary>
    /// The seconds a frame should take, 0 for no wait: the frame limit without vsync, on presented frames: with frame generation on every rendered
    /// frame brings a generated one, so the render rate is half of it. A window on macOS that is not in front is paced by the loop
    /// (<see cref="BackgroundPacing"/>), but not in a benchmark.
    /// </summary>
    double FramePeriod()
    {
        if (host.Transitions.UnpacedLoading) return 0;

        if (Mac is { InBackground: true } mac && !Unpaced && !host.WorldOptions.HiddenWindow)
            return BackgroundPacing.Period(_display.VSync, _fpsLimit, mac.RefreshRate);

        return !_display.VSync && _fpsLimit > 0 ? (_frameGen is { Enabled: true } ? 2.0 : 1.0) / _fpsLimit : 0;
    }

    /// <summary>
    /// The frame's time for the counters and the scripted runs; returns the time the simulation advances by (a recording cinema's frame, else the
    /// real time).
    /// </summary>
    double BeginFrameTime(double dt)
    {
        // The last frame was drawn under the loading screen: a scene load's next stage may run, the warm-up counts it.
        if (host.Transitions.Covered) host.Transitions.CoveredFrame(dt);
        host.Transitions.AdvanceSkyArrival(dt);
        if (host.GameOptions.QuitAfter is not null && host.TitleScreen.TitleVisible && !host.Transitions.Covered)
        {
            host.MenuFrames++;
            host.MenuFrameSeconds += dt;
            host.MenuLongestFrame = Math.Max(host.MenuLongestFrame, dt);
            if (dt > 0.1) host.MenuSlowFrames++;
        }
        // The counter: the mean over the last tenth of a second, so a single late frame doesn't read as a drop; then a frame's work
        // (its time without the waits) and its whole time in brackets.
        _fpsWindow += dt;
        _fpsWindowFrames++;
        if (_fpsWindow >= 0.1)
        {
            _fpsText = FrameGenerationSetup.FpsCounterText(_fpsWindowFrames, _fpsWindowPresented, _fpsWindow, _frameGen);
            _pingText = FpsCounter.PingLine(host.Session.RoundTripSeconds);
            _fpsWindow = 0;
            _fpsWindowFrames = 0;
            _fpsWindowPresented = 0;
        }
        // While the cinema records, every frame is exactly one frame of its rate, for the simulation too (the take plays at game speed
        // however slowly the frames are drawn and saved); otherwise the real time.
        double frameDt = _cinema.Recording ? _cinema.FrameTime(dt) : dt;
        // The duel starts a lap when a flight starts (played or recorded), so every take begins with the fight's first frame, and when its lap is
        // over. Replays also sync their start/stop with Cinema flights and PNG sequence takes.
        bool cinemaStarted = _cinema.Playing && !_cinemaWasPlaying || _cinema.Recording && !_cinemaWasRecording;
        host.Duel.DuelFrame(cinemaStarted);
        if (cinemaStarted) host.Replays.SyncCinemaStart(_cinema.Recording);
        if (!_cinema.Recording && _cinemaWasRecording) host.Replays.SyncCinemaRecordingEnd();
        host.Battle.BattleFrame();
        (_cinemaWasPlaying, _cinemaWasRecording) = (_cinema.Playing, _cinema.Recording);
        if (!host.PlayBench.PlayBenchFrame(dt, host.DebugMenu.Profiler)) _quit = true;
        host.PlayBench.BenchLap(0);
        return frameDt;
    }

    /// <summary>
    /// The world's ticks for the frame, then what follows them between ticks: news, saves, loads, the navmesh and the buildings.
    /// </summary>
    void AdvanceWorld(double frameDt)
    {
        long a0 = Stopwatch.GetTimestamp();
        if (_panel?.Modal == true || host.ReplaysDialog.IsOpen)
        {
            host.Input.CancelSharedPress();
            foreach (var key in Enum.GetValues<EngineKey>()) host.Session.Input.SetKey(key, false);
            foreach (var button in Enum.GetValues<EngineButton>()) host.Session.Input.SetMouseButton(button, false);
            host.Session.Input.Consume();
        }
        // Edge scrolling (the game's default): the pointer at the edge of the window pans the camera, unless something else has the pointer.
        host.Session.Camera.Settings.EdgeScroll = host.Config.EdgeScroll != false;
        bool edgeOff = !host.Session.Camera.Settings.EdgeScroll || host.Transitions.Covered || host.TitleScreen.TitleVisible
            || _panel?.Modal == true || host.ReplaysDialog.IsOpen || host.AgentChannel.InterfaceHidden || _cinemaHolds || _cinema.EditorVisible
            || _orbitAnchor is not null;
        host.Session.Camera.Strategy.EdgePointer = edgeOff ? null : _window is null ? null : WindowPointer.InWindow(_window);
        host.CameraSync.UpdateCameraLeash(_cinemaHolds || _tour.Active);
        if (host.LocalWorld is { } world)
        {
            world.Profile.Enabled = host.DebugMenu.Profiler is { Showing: not FrameProfiler.Mode.Off }
                || host.GameOptions.PlayBench is not null || SpikeLog.Enabled;
        }

        host.CameraSync.UpdateLoadingPause();

        // TICKS HAPPEN HERE!
        if (!host.Transitions.Covered) host.Session.Advance(frameDt);   // loading and arrival preserve the loaded world's exact time

        host.Duel.DuelHoldClock();
        double advanceMs = Stopwatch.GetElapsedTime(a0).TotalMilliseconds;
        host.AdvanceTotal += advanceMs;
        host.PlayBench.PlayBenchUpdated(advanceMs);   // before SimProfile, which clears the world's tick profile
        if (host.DebugMenu.Profiler is not null) _simProfile.SimProfile(host.DebugMenu.Profiler, advanceMs);   // F12's sim row and its parts
        host.PlayBench.BenchLap(1);
        host.FrameRunner.StepBetweenTicks(frameDt);
        host.DebugOverlays.UpdateNavOverlay();
        host.DebugOverlays.UpdateInspectorOverlay();
        host.TownRangeRing.Update();
        host.BuildingSync.UpdateBuildings();
        host.PlayBench.BenchLap(2);
    }

    /// <summary>
    /// The drawn camera: the rig's, unless the cinema or a flight holds it; and what the streaming and the simulation read from it.
    /// </summary>
    void MoveCamera(double dt)
    {
        host.AgentWorld.ControlCameraMoveTick();   // a timed `camera ... --over` move, before the camera is drawn
        if (_photo.Active && (host.Transitions.Covered || host.TitleScreen.TitleVisible)) _photo.Abandon();   // its world is gone
        if (!_cinemaHolds) host.CameraSync.ApplyCamera(host.Session.CameraAt());
        ResetLensOnLeavingFree();
        _cinema.Advance(_cinema.FrameTime(dt));   // a flight through the keys moves the camera (and takes it from the rig)
        // The camera effects (docs/render-post.md "Camera effects order"): for these cameras, never over the title.
        bool cinema = _cinemaHolds || _cinema.Playing || _cinema.Recording || _cinema.EditorVisible;
        bool cinematicView = !host.TitleScreen.TitleVisible && (host.Session.Camera.IsFree || cinema);

        // The code mods' camera modifiers (docs/modding.md "Camera modifiers") move the camera placed above and may ask for the camera effects.
        if (!host.TitleScreen.TitleVisible && host.Modding?.Mods?.CameraModifiers is { Any: true } cameraMods)
            cinematicView = cameraMods.Apply(host.Camera, dt, host.Session.Camera.IsFree, cinema, _photo.Active, cinematicView);
        host.WorldOptions.Post.CinematicView = cinematicView;

        // The near tree fade (FoliageNearFade): the gameplay camera only, not the cameras above, photo mode or the title.
        if (host.Gpu.Foliage is { } foliage)
            foliage.NearFade.Gameplay = !host.WorldOptions.Post.CinematicView && !host.TitleScreen.TitleVisible && !_photo.Active;
        _photo.Apply();
        if (_tour.Active && !_tour.Advance(dt, host.Camera, TourPosition)) EndTour();
        host.Gpu.Ahead = _tour.ArrivalEye(TourPosition) ?? host.Transitions.LoadAhead;   // the streaming loads the landing view during the flight or the load
        host.Session.ViewEye = _cinemaHolds ? host.Camera.Eye : null;   // the simulation's far cadence follows the flying camera, not the rig it left
        host.Session.StorageLevelsApply = host.Player.UiMode == Data.Ui.UiMode.Meitou;   // the storages' own levels are the Meitou UI's
        host.Gpu.CameraFlying = _tour.Moving;   // the far shadow cascades wait for the landing (docs/render-shadows.md "Flights")
        host.Gpu.Kept = !host.Config.KeepTexturesAtCharacters ? []
            : host.Config.KeepTexturesAtAllSquads
                ? [.. host.Session.CurrentSnapshot.PlayerSquads.SelectMany(s => s.Members).Select(TourPosition).OfType<Vector3>()]
            : [.. host.Player.PortraitBar.SquadBarMembers().Select(c => TourPosition(c.Id)).OfType<Vector3>()];
        // A load's destination is a kept point too: the grass walk follows the eye and the kept points only, and its pages can be made during the climb.
        if (host.Transitions.LoadAhead is { } destination) host.Gpu.Kept = [.. host.Gpu.Kept, destination];
        host.CameraSync.ViewAspect = FramebufferSizeNow().X / (float)Math.Max(FramebufferSizeNow().Y, 1);   // headless: no window, the size asked for
    }

    /// <summary>
    /// Back in the strategy camera from the free camera or one the cinema held, the lens they zoomed returns to its default; photo mode puts back
    /// its own.
    /// </summary>
    void ResetLensOnLeavingFree()
    {
        bool live = host.Session.Camera.IsFree || _cinemaHolds;
        if (_lensWasLive && !live && !_photo.Active) _cinema.ResetLens();
        _lensWasLive = live;
    }

    /// <summary>
    /// The focus the world loads round, and the cameras of the scenes that place it themselves (the sandbox, the editor, the title).
    /// </summary>
    void PlaceSceneCameras()
    {
        // A flight puts the focus on where it lands from the first frame (the towns there populate during the flight), not on the arc.
        host.CameraSync.SendFocus(_tour.Destination(TourPosition) ?? (_cinemaHolds ? host.Camera.Target : null));
        if (!_cinemaHolds) host.Sandbox.SandboxFollowCamera();
        if (!_cinemaHolds) host.Sandbox.FollowCamera();
        if (!_cinemaHolds) host.CharacterEditor.EditorCamera();
        host.CharacterEditor.OpenPendingEditor();
        host.CharacterEditor.ResumeAfterCreation();
        if (!_cinemaHolds) host.TitleScreen.ApplyTitleCamera();
    }

    /// <summary>
    /// The title's battle and the sky arrival advance by the frame; during the arrival the camera follows it.
    /// </summary>
    void AdvanceTitleAndArrival(double frameDt)
    {
        if (host.TitleScreen.TitleVisible && !host.Transitions.Warming) host.TitleScreen.TitleBattle?.Advance(frameDt);
        if (host.Transitions.SkyArrival is not null)
        {
            host.CameraSync.ApplyCamera(host.Session.Camera.Current);
            host.TitleScreen.ApplyTitleCamera();
            host.Transitions.ApplySkyArrival();
        }
    }

    /// <summary>
    /// The strategy camera's eye clearance (StrategyCamera's height rule) for what bypasses the rig's pivot: a followed character's feet as the
    /// target, and the squad tour's and character flights' arcs over hills.
    /// </summary>
    void KeepEyeAboveGround()
    {
        if (host.Transitions.SkyArrival is not null || host.TitleScreen.TitleVisible || !(_tour.Active || !host.Session.Camera.IsFree && !_cinemaHolds)) return;
        var eye = host.Camera.Eye;
        float shortfall = host.Session.Camera.EyeGroundAt(eye.X, eye.Z, eye.Y) + Data.World.KenshiCamera.EyeClearance(host.Camera.Distance) - eye.Y;
        // Over a hair only: at the clearance's edge the ground read under the eye wavers by a few ten-thousandths frame to frame, and lifting by
        // that moved the eye by a float step now and then, a jump of a pixel or two for a character close to it.
        if (shortfall > 1e-3f) host.Camera.Target += new Vector3(0, shortfall, 0);
    }

    #endregion

    #region Pointer and highlight

    /// <summary>
    /// The frame's pointer: the window's mouse or the control channel's, the modifiers, the highlight and the hover outlines.
    /// </summary>
    FramePointer PreparePointer(string? takeFile)
    {
        var pointerMouse = _mice.FirstOrDefault();
        FeedHeadlessMouse();
        host.DevConsoleHost.PumpPendingSay();
        StepControlPointer();
        // Rotation over (or focus/modal took the window): release the locked pointer back to its prior cursor mode before its position is read
        // (while still locked, GLFW reports its virtual position). The next move starts afresh.
        bool slowed = _windowFocused && SlowsPointer();
        if (_orbitAnchor is not null && (!slowed && !host.Input.MouseLook() || !_windowFocused || _panel?.Modal == true || host.ReplaysDialog.IsOpen || host.Transitions.Covered))
            ReleaseOrbitLock(pointerMouse);
        host.Player.PointerPanel.Orbiting = _orbitAnchor is not null && !slowed;
        var pointerAt = _headless ? host.DevConsoleHost.HeadlessMouse ?? Vector2.Zero : pointerMouse is null ? Vector2.Zero
            : Pixels(_orbitAnchor ?? pointerMouse.Position);
        host.DevConsoleHost.ConsolePointer = pointerAt;
        host.Player.CtrlHeld = Held(SilkKey.ControlLeft, SilkKey.ControlRight);
        host.Player.AltHeld = host.Input.HighlightHeld();
        host.ScreenshotRequested = host.Player.GateScreenshot(host.ScreenshotRequested);
        bool highlighting = Highlight(takeFile);
        bool pointerWorld = (pointerMouse is not null || _headless && host.DevConsoleHost.HeadlessMouse is not null) && !host.Transitions.Covered
            && !host.GameOptions.NoPopulation && !host.ReplaysDialog.IsOpen && !host.Replays.Bar.Contains(pointerAt)
            && !(PanelLive() && _panel?.Contains(pointerAt) == true) && !_cinema.Contains(pointerAt);
        // Photo mode flies the free camera too, but its panel is worked with the pointer: hidden only while the view is turned or the panel is.
        bool freeLook = pointerWorld && host.Session.Camera.IsFree && !host.Player.ModalOpen
            && (!_photo.Active || !_photo.PanelShown || host.Input.OrbitHeld());
        Outline(takeFile, highlighting, pointerWorld);
        return new FramePointer(pointerMouse, pointerAt, pointerWorld, freeLook);
    }

    /// <summary>
    /// Releases a locked orbit pointer back to its prior cursor mode and, on Windows, back onto the exact pixel where rotation started. A
    /// slowed gizmo drag's pointer has moved meanwhile, so it is put there on every system.
    /// </summary>
    void ReleaseOrbitLock(Silk.NET.Input.IMouse? pointerMouse)
    {
        if (_orbitAnchor is not { } anchor) return;

        _orbitAnchor = null;
        _lastMouse = null;
        bool moved = host.Player.Build.Gizmo.PointerSlowed;
        host.Player.Build.Gizmo.PointerSlowed = false;
        if (pointerMouse is null) return;

        pointerMouse.Cursor.CursorMode = _windowCursor = _cursorBeforeOrbit;
        if (moved || OperatingSystem.IsWindows()) pointerMouse.Position = anchor;
    }

    /// <summary>
    /// A window manager's Alt-drag (Cinnamon's, Xfce's) takes the mouse press before GLFW gets it. Grab the pointer while Alt and Highlight are held
    /// over anything the click acts on (an item label, a chest, a door, #4417), in full screen over everything, where there is no window to drag.
    /// The grab stays until the button is up again, so the normal release handler finishes the press.
    /// </summary>
    void UpdateAltClickGrab(Silk.NET.Input.IMouse mouse, bool overTarget)
    {
        if (_altClickGrab is not { } grab) return;

        bool enabled = _windowFocused && !host.Transitions.Covered && PanelLive() && !host.GameOptions.NoPopulation && !_photo.Active
            && _orbitAnchor is null && !host.Input.MouseLook() && _panel?.Modal != true && !host.Player.ModalOpen && !host.Player.TitleOpen
            && AltClickHeld();
        bool pressed = mouse.SupportedButtons.Any(mouse.IsButtonPressed);
        grab.Update(enabled && (pressed ? grab.Active : FullScreenOn() || overTarget));
    }

    /// <summary>
    /// The pointer is over an item label or an object of the world, not over the interface: asked once a frame, and picked again under a still
    /// pointer only every <see cref="AltClickRepickSeconds"/>. False without a grab to take (not on X11), without Alt and in full screen, where the
    /// grab needs no target.
    /// </summary>
    bool OverAltClickTarget(Vector2 at)
    {
        if (_altClickGrab is null || !_windowFocused || host.Transitions.Covered || FullScreenOn() || !AltClickHeld()) return false;

        double now = host.RealTime.Elapsed.TotalSeconds;
        if (at == _altClickAt && now - _altClickTime < AltClickRepickSeconds) return _altClickOver;

        (_altClickAt, _altClickTime) = (at, now);
        if (_panel?.Contains(at) == true || _cinema.Contains(at) || host.ReplaysDialog.IsOpen || host.Replays.Bar.Contains(at) || host.Player.OverHud(at))
            return false;

        var labels = host.Player.GroundItemPicks;
        return labels.HighlightFocus is not null && labels.LabelAt(at) is not null || host.Player.Picking.PickAt(at).Kind != WorldPicking.Picked.None;
    }

    /// <summary>
    /// A physical Alt key is down and the player's bound Highlight action is held.
    /// </summary>
    bool AltClickHeld() => host.Input.HighlightHeld() && Held(SilkKey.AltLeft, SilkKey.AltRight);

    /// <summary>
    /// Headless: the pointer is the control channel's <c>mouse &lt;x&gt; &lt;y&gt;</c> (none until it is given).
    /// </summary>
    void FeedHeadlessMouse()
    {
        if (!_headless || host.DevConsoleHost.HeadlessMouse is not { } fedMouse || _appliedHeadlessMouse == fedMouse) return;
        _appliedHeadlessMouse = fedMouse;
        host.Session.Input.SetMousePosition(fedMouse.X, fedMouse.Y);
        if (!host.Transitions.Covered && !(PanelLive() && _panel?.MouseMove(fedMouse) == true) && !_cinema.MouseMove(fedMouse)) host.Player.MouseMove(fedMouse);
    }

    /// <summary>
    /// The control channel's <c>click</c>: one step per frame (move, a frame for the ghost and hover to follow, press, release), through the window's
    /// press and release.
    /// </summary>
    void StepControlPointer()
    {
        if (host.DevConsoleHost.PointerSteps.Count == 0) return;
        var (kind, right, at) = host.DevConsoleHost.PointerSteps.Dequeue();
        switch (kind)
        {
            case 'm':
                if (_headless) host.DevConsoleHost.HeadlessMouse = at;
                host.Session.Input.SetMousePosition(at.X, at.Y);
                if (!host.Transitions.Covered && !(PanelLive() && _panel?.MouseMove(at) == true) && !_cinema.MouseMove(at)) host.Player.MouseMove(at);
                break;
            case 'd':
                if (!host.Transitions.Covered) PointerDown(KeyMap.Map(right ? SilkButton.Right : SilkButton.Left), at);
                break;
            case 'u':
                if (!host.Transitions.Covered) PointerUp(KeyMap.Map(right ? SilkButton.Right : SilkButton.Left), at);
                break;
        }
    }

    /// <summary>
    /// The Highlight key (Alt) lights up the signs, outlines the characters near the focus and labels the ground items there.
    /// </summary>
    bool Highlight(string? takeFile)
    {
        if (host.TitleScreen.TitleVisible) host.Player.Highlight.Reset();
        bool allowed = _windowFocused && !host.Transitions.Covered && !host.TitleScreen.TitleVisible && !host.Session.Camera.IsFree &&
            _panel?.Modal != true && !host.AgentChannel.InterfaceHidden && !_cinema.Clean && !_cinemaHolds && !_cinema.EditorVisible;
        bool highlighting = host.Player.Highlight.Update(host.Input.HighlightHeld(), host.Config.HighlightToggles, allowed);
        if (host.Gpu.Objects is { } signObjects) signObjects.HighlightSigns = highlighting;
        host.Session.HighlightCentre = highlighting && host.Config.HoverOutline ? host.Camera.Target : null;   // the outline colours' talk facts
        host.Session.HighlightReach = host.Config.HighlightReach;
        bool saved = host.ScreenshotRequested || takeFile is not null;
        host.Player.GroundItemPicks.SavedPicture = saved;
        host.Player.GroundItemPicks.HighlightFocus = highlighting && !saved ? host.Camera.Target : null;
        return highlighting;
    }

    /// <summary>
    /// Hover and building outlines (Advanced, Meitou only): not in the free camera, with the interface hidden, or in saved pictures.
    /// </summary>
    void Outline(string? takeFile, bool highlighting, bool pointerWorld)
    {
        bool outlines = !host.Session.Camera.IsFree && !host.AgentChannel.InterfaceHidden && !_cinema.Clean
            && !host.ScreenshotRequested && takeFile is null;
        bool outlining = host.Config.HoverOutline && outlines;
        if (host.Gpu.HoverOutline is { } renderer) renderer.Tints = host.Config.OutlineTint;
        host.Gpu.HoverKeys = outlining ? host.Characters.HoverKeys(host.Player, highlighting, pointerWorld) : [];

        // Photo mode's Pose tab outlines the chosen character (never in a saved picture).
        if (_photo.Active && _photo.PanelShown && _photo.Panel.Group == PhotoMode.PoseGroup && _photo.Poses.Selected is { } chosen
                && !host.ScreenshotRequested && takeFile is null)
            host.Gpu.HoverKeys = [(host.Characters.DrawKey(chosen), PhotoPanel.ChosenOutline)];
        if (host.ActiveObjects is { } objs) objs.MeitouGhosts = host.Player.NativeMeitouHud;
        host.Gpu.OutlinedBuildings = OutlinedObjects(outlines, pointerWorld);
    }

    /// <summary>
    /// The buildings and objects to outline: the selected and hovered building (Building outline on), Meitou build-mode movable furniture outlines,
    /// then the mods' object outlines (docs/modding.md "Object outlines", whatever the setting); none where <paramref name="outlines"/> is off.
    /// </summary>
    List<(string Key, float Floor, Vector4 Colour)> OutlinedObjects(bool outlines, bool pointerWorld)
    {
        if (!outlines) return [];

        var list = host.Config.BuildingOutline ? host.Player.BuildingSelection.OutlinedBuildings(hover: pointerWorld) : [];
        host.Player.Build.Gizmo.AddOutlines(host.Player.Build, list);
        host.Player.LevelEditorPanel.AddOutlines(list);
        host.Modding.AppendModOutlines(list);
        return list;
    }

    // ---- drawing ----

    #endregion

    #region Drawing

    /// <summary>
    /// The frame the display began: the world (or the loading sky), the interface, the loading screen and the pointer, presented, then saved where a
    /// picture was asked for.
    /// </summary>
    void DrawFrame(Vector2D<int> size, FramePointer pointer, string? takeFile)
    {
        host.AgentChannel.FrameDrawn();
        host.PlayBench.BenchLap(6);
        long t0 = Stopwatch.GetTimestamp();
        var backbuffer = PrepareTargets(size, takeFile, out var uiTarget);
        host.DebugMenu.Profiler?.BeginFrame();
        // A scene load draws only the loading screen; the warm-up draws whole frames under it (the first frames of a new place build what it needs).
        bool covered = host.Transitions.Covered;
        DrawWorldOrSky(size, covered);
        StageClock.UiPart(StageClock.UiWorldEnd);
        // MEITOU_DIAG_SUBMIT=1 (issue #108): the world submitted and finished before the interface draws, and the interface before the present.
        if (GpuContext.DiagSubmit) _display.Context.SubmitAndWait();
        // The sky arrival's fade to and from black, over the world and under everything else.
        if (host.Transitions.SkyArrival is { Fade: > 0 } fading && _overlay is not null)
        {
            _overlay.Rect(0, 0, size.X, size.Y, new Vector4(0, 0, 0, fading.Fade));
            _overlay.Flush(size.X, size.Y);
        }
        _drawTotal += Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        bool shot = host.ScreenshotRequested, take = takeFile is not null;
        // The feedback screenshot: the frame without the menus, the settings, the debug overlays and the pointer (FeedbackCapture).
        bool feedbackShot = host.FeedbackCapture.FeedbackShotRequested && !take;
        host.Player.FeedbackPanel.ShotWithoutMenus = feedbackShot;
        DrawInterface(size, covered, shot, take, feedbackShot);
        // The loading screen over the whole frame while a scene loads or the world warms up.
        DrawLoadingCover(size, covered, uiTarget);
        StageClock.UiPart(StageClock.UiLoading);
        if (!shot && !take && !feedbackShot) DrawPointer(size, pointer);
        StageClock.UiPart(StageClock.UiPointer);
        host.Saves.ScreenshotCaptureAvailable = true;
        var finalPicture = Present(backbuffer, uiTarget, shot || take || feedbackShot);
        host.PlayBench.PlayBenchRendered(Stopwatch.GetElapsedTime(t0).TotalMilliseconds, _display.Context.Pipelines.LatePipelines, _lastPresented);
        TallyFrame();
        SavePictures(size, takeFile, shot, feedbackShot, finalPicture ?? backbuffer, backbuffer, topDown: finalPicture is not null);
    }

    /// <summary>
    /// Follows the Frame generation and HDR output settings between two frames, without a restart: when either changes, the generator goes (before
    /// the swapchain it configures), the display sets its swapchain up for the method and HDR mode asked (<see cref="VulkanDisplay.ApplyDisplayMode"/>:
    /// AMD's layer, DLSS's feature, or neither, in HDR10 or SDR), and the next frame makes the generator for it. Where the frame-generation method
    /// cannot be had the plain swapchain stays.
    /// </summary>
    void FollowDisplayMode()
    {
        HoldFrameGenerationOverBudget();
        if (host.Config.Hdr != _hdrConfigSeen)
        {
            _hdrConfigSeen = host.Config.Hdr;
            _hdrWanted = !_headless && host.Config.Hdr;
        }

        var wantedFg = _headless || _frameGenerationOverBudget ? FrameGenerationMethod.Off : host.Config.FrameGenerationMethod;
        bool wantedHdr = _hdrWanted;
        bool fgChanged = wantedFg != _frameGenerationAsked, hdrChanged = wantedHdr != _hdrAsked;
        bool failed = _frameGenerationLoaded != FrameGenerationMethod.Off
            && (_display.ActiveFrameGeneration != _frameGenerationLoaded || _frameGen is FrameGeneration { Failed: true }
                || (_frameGenTried && _frameGen is null));
        bool mlFailed = failed && _frameGenerationLoaded == FrameGenerationMethod.Fsr4;
        if (!fgChanged && !hdrChanged && !failed) return;

        if (failed)
        {
            string failure = (_frameGen as FrameGeneration)?.FailureReason ?? "the context or the swapchain could not be made";
            Console.WriteLine($"frame generation  {FrameGenerationSetup.FrameGenerationName(_frameGenerationLoaded)} stopped: {failure}");
        }

        _frameGenerationAsked = wantedFg;
        _hdrAsked = wantedHdr;
        _frameGen?.Dispose();
        (_frameGen, _frameGenTried) = (null, false);
        if (host.Gpu.Post is { } post) post.FrameGen = null;
        if (!wantedHdr) _uiLayer?.ReleaseHdr();

        var fallback = mlFailed ? FrameGenerationMethod.Fsr : FrameGenerationMethod.Off;
        var attempt = fgChanged || hdrChanged ? wantedFg : fallback;
        _display.ApplyDisplayMode(attempt, wantedHdr);
        _frameGenerationLoaded = _display.ActiveFrameGeneration;
        if (hdrChanged) Console.WriteLine($"display   HDR output {(wantedHdr ? "on" : "off")}");
        if (fgChanged || failed)
        {
            Console.WriteLine($"frame generation  setting {FrameGenerationSetup.FrameGenerationName(wantedFg)}: "
                + (_frameGenerationLoaded == wantedFg ? "set up" : $"using {FrameGenerationSetup.FrameGenerationName(_frameGenerationLoaded)}"));
        }
    }

    /// <summary>
    /// Holds frame generation off for the rest of the run once the video memory in use reaches the VRAM guard's budget (the driver's, less what
    /// it keeps for other programs) while it is on: its images (FSR 3 at 1080p about 120 MB, the context's and its swapchain's) are not the
    /// guard's to shed, and with them the use stayed at the driver's budget until the device was lost in AMD's present (#1683, a 2 GB card).
    /// </summary>
    void HoldFrameGenerationOverBudget()
    {
        if (_frameGenerationOverBudget || _frameGenerationLoaded == FrameGenerationMethod.Off) return;
        if (host.Gpu.Guard is not { Fraction: >= 1 } guard) return;

        _frameGenerationOverBudget = true;
        Console.WriteLine($"frame generation  off for this run: video memory at {guard.Fraction * 100:0}% of the {guard.BudgetBytes >> 20} MB "
            + "budget, its images do not fit beside the world");
    }

    /// <summary>
    /// The backbuffer the chain draws into (headless: one of its own), frame generation for this frame, and the interface's cleared layer.
    /// </summary>
    GpuTexture PrepareTargets(Vector2D<int> size, string? takeFile, out GpuTexture uiTarget)
    {
        // The chain and the panel draw into the window's backbuffer (made again when the size changes).
        var backbuffer = _display.Backbuffer
            ?? (_headlessTarget ??= _display.Context.CreateTexture(new TextureDesc(InternalFormat.Rgba8, size.X, size.Y,
            Use: TextureUse.ColourTarget | TextureUse.TransferSrc | TextureUse.Sampled, Name: "headless backbuffer")));
        host.Gpu.Post!.Target = backbuffer;
        host.Gpu.Post.Options.HdrPeak = _display.HdrActive ? PostOptions.HdrPeakFor(host.Config.HdrPeakNits, host.Config.HdrPaperNitsNow) : 0;
        // Frame generation (the one the display is set up for, FollowDisplayMode): made on its first frame; wanted except under the loading
        // screen and for saved pictures. Recreate if the layer fell back or the swapchain's HDR state changed out-of-band (monitor / OS HDR change).
        if (_frameGen is FrameGeneration && _display.FrameGenerationLayer is null)
        {
            _frameGen.Dispose();
            _frameGen = null;
        }
        else if (_frameGen is not null && _hdrActiveForGen != _display.HdrActive)
        {
            _frameGen.Dispose();
            (_frameGen, _frameGenTried) = (null, false);
            if (!_display.HdrActive) _uiLayer?.ReleaseHdr();
        }
        if (!_frameGenTried)
        {
            _frameGenTried = true;
            _hdrActiveForGen = _display.HdrActive;
            _frameGen = FrameGenerationSetup.CreateFrameGenerator(_display);
        }
        bool frameGenWanted = _frameGenerationLoaded != FrameGenerationMethod.Off
            && !host.Transitions.Covered && !host.Transitions.TitleHidesWorld && !host.ScreenshotRequested && !host.FeedbackCapture.FeedbackShotRequested && takeFile is null
            && !_photo.WorldMarksShown;   // photo mode's marks and gizmos follow the real frames only (PhotoMode.WorldMarksShown)

        // Back from another window, one frame without AMD's frame generation restarts its pacing (docs/render-post.md, "Frame generation").
        bool pacingRestart = _frameGenPacingRestart && _frameGen is FrameGeneration;
        _frameGenPacingRestart = false;
        _frameGen?.BeginFrame(frameGenWanted && !pacingRestart, size.X, size.Y);
        host.Gpu.Post!.FrameGen = _frameGen;
        // The interface draws into a transparent layer of its own when frame generation, HDR output or a clean save screenshot needs the world
        // without UI; otherwise overlays blend straight onto the backbuffer and the present blit flips it once.
        bool useUiLayer = _frameGen is { Wanted: true } || _display.HdrActive || host.Saves.SaveScreenshotRequested;
        if (useUiLayer)
        {
            _uiLayer ??= new UiLayer(_display.Context);
            uiTarget = _uiLayer.Clear(size.X, size.Y);
        }
        else
        {
            _display.Context.EnsureFrame();
            uiTarget = backbuffer;
        }
        if (_overlay is not null) _overlay.Target = uiTarget;
        return backbuffer;
    }

    /// <summary>
    /// The world, or the loading sky at the stars of a sky arrival while its scene loads; nothing else while a scene loads.
    /// </summary>
    void DrawWorldOrSky(Vector2D<int> size, bool covered)
    {
        bool sceneLoading = host.Transitions.ActiveSceneLoad is not null;
        // Under the cover the streams take bigger shares of a frame (smooth frames do not matter there), until the warm-up's content is ready: its
        // run of smooth frames is then measured at the play budgets.
        bool streamsCovered = covered && !(host.Transitions.Warming && host.Transitions.MeasuresPace);
        if (host.Gpu.Characters is { } coveredCharacters) coveredCharacters.Covered = streamsCovered;
        if (host.Gpu.Foliage is { } coveredFoliage) coveredFoliage.Covered = streamsCovered;
        if (host.Gpu.Objects is { } coveredObjects) coveredObjects.Covered = streamsCovered;
        if (host.Nav is not null) host.Nav.Covered = covered;
        // The loading screen follows the interface's mode as it is now (the settings can switch it at any time); only the Faithful mode counts loads.
        bool faithfulUi = host.Player.UiMode == Data.Ui.UiMode.Faithful;
        // Behind the Faithful title nothing is drawn, so nothing loads: the waiting requests would hold an empty bar up.
        host.Loader.LoadBar.Update(faithfulUi && !host.Transitions.TitleHidesWorld ? host.Loader.PendingLoads() : 0);
        host.Player.LoadBar = host.Loader.LoadBar;
        if (host.Loader.Screen is not null) (host.Loader.Screen.LoadBar, host.Loader.Screen.Faithful) = (host.Loader.LoadBar, faithfulUi);
        if (sceneLoading && host.Transitions.SkyArrival is { AtStars: true })
            WorldFrame.DrawLoadingSky(host.Gpu, host.Scene, host.Camera, size.X, size.Y, host.Transitions.PresentationHour ?? 0, (float)host.AnimSeconds,
                host.WorldOptions.FogDistance);
        else if (host.Transitions.TitleHidesWorld)
        {
            ClearBackbuffer(size);
            host.FrameRunner.DrawTitleStage(size.X, size.Y);
        }
        else if (!sceneLoading || host.Transitions.SkyArrival is not null)
        {
            // The duel's laps and recorded flights replay exactly, and the play benchmark is deterministic from its save: their ticks stay in step
            // with the frame.
            host.FrameRunner.TickAhead = !covered && host.Transitions.SkyArrival is null && !host.Duel.IsDuel && !_cinema.Recording
                && host.GameOptions.PlayBench is null && host.FrameRunner.TickAheadWanted();
            host.FrameRunner.DrawWorld(size.X, size.Y);
            host.FrameRunner.TickAhead = false;
        }
    }

    /// <summary>
    /// Black in place of the world, for a frame the interface covers whole (<see cref="SceneTransitions.TitleHidesWorld"/>).
    /// </summary>
    void ClearBackbuffer(Vector2D<int> size)
    {
        var cmd = _display.Context.BeginNative("backbuffer clear");
        cmd.BeginRendering(new RenderingDesc(new RenderTarget(host.Gpu.Post!.Target!.Attachment(), LoadOp.Clear, default), default, size.X, size.Y));
        cmd.EndRendering();
        _display.Context.EndNative(cmd);
    }

    /// <summary>
    /// The game's interface (HUD, panels), the debug overlays, the settings panel, the cinema's editor and F11's boxes and paths, in that
    /// order.
    /// </summary>
    void DrawInterface(Vector2D<int> size, bool covered, bool shot, bool take, bool feedbackShot)
    {
        // Hidden by F7, the cinema's clean picture and in recorded frames.
        bool revealing = host.Loader.Screen is { Exiting: true } && host.Transitions.ActiveSceneLoad is null && !host.Transitions.Warming && host.Transitions.SkyArrival is null;

        // Bake menu surfaces, fonts and pipelines behind the opaque cover. Offscreen there is no animated reveal to prepare the HUD.
        bool warmUi = host.Transitions.Warming && host.Transitions.SkyArrival is null
            && (host.Player.TitleOpen || host.Transitions.HeadlessView && host.Transitions.MeasuresPace);
        bool ui = !host.AgentChannel.InterfaceHidden && !_cinema.Clean && !take && (!covered || revealing || warmUi);
        host.Player.UiVisible = ui && !host.GameOptions.NoPopulation;
        host.ScreenshotRequested = false;

        bool worldDebug = ui && !covered && !shot && !feedbackShot;
        bool characterBoxes = worldDebug && host.DebugOverlays.CharacterBoxes;
        if (characterBoxes && _overlay is not null && !host.GameOptions.NoPopulation)
            host.Characters.DrawMarkers(_overlay, size.X, size.Y);

        // Before the interface, so windows and the map cover the rings.
        if (worldDebug && _overlay is not null && host.DebugOverlays.RouteChecks && host.LocalWorld is { } world)
            DebugOverlays.DrawRouteChecks(_overlay, world, host.Camera, size.X, size.Y);

        StageClock.UiPart(StageClock.UiMarkers);
        DrawHud(size, ui, covered, take);
        // The debug overlays are left out of saved pictures: the statistics at the top left, the key list below them, the profiler.
        if (ui && _overlay is not null && !shot && !feedbackShot) DrawDebugPanels(_overlay, size, covered);
        StageClock.UiPart(StageClock.UiDebug);
        if (ui && !feedbackShot) _panel?.Draw(size.X, size.Y);
        StageClock.UiPart(StageClock.UiSettings);
        // Over everything: the letterbox and the cinema's editor (F6, also with F7); the game hides its status line.
        // Flushed at once: left queued, it went out with the next frame's first flush, under that frame's HUD.
        if (_overlay is not null && !covered)
        {
            _cinema.Draw(_overlay, size.X, size.Y,
                shot || take || feedbackShot || (host.AgentChannel.InterfaceHidden && !_cinema.EditorVisible), showStatus: false);
            _overlay.Flush(size.X, size.Y);
        }
        if (_overlay is not null && !covered && _photo.Active)
        {
            _photo.Panel.Draw(_overlay, size.X, size.Y, shot || take || feedbackShot);
            _overlay.Flush(size.X, size.Y);
        }
        if (_overlay is not null && !covered)
        {
            host.Replays.Bar.Draw(host, _overlay, size.X, size.Y, shot || take || feedbackShot || _cinema.Clean);
            if (host.ReplaysDialog.IsOpen && !shot && !take && !feedbackShot)
                host.ReplaysDialog.Draw(_overlay, size.X, size.Y);
            _overlay.Flush(size.X, size.Y);
        }
        // The character boxes and paths (F11's tickboxes, also F10's Overlays rows), on top of everything; both stay once ticked, with the statistics
        // hidden too.
        if (worldDebug && _overlay is not null)
        {
            if (characterBoxes && host.Gpu.Characters is { } boxed)
                host.DebugOverlays.DrawCharacterBoxes(_overlay, boxed, host.Camera, size.X, size.Y);

            if (host.DebugOverlays.WalkPaths) host.DebugOverlays.DrawWalkPaths(_overlay, host.Session.CurrentSnapshot, host.Camera, size.X, size.Y);
        }
        StageClock.UiPart(StageClock.UiCinema);
    }

    /// <summary>
    /// The steering, the HUD (or what stays visible with the interface hidden), and the sandbox's and the battle's own panels.
    /// </summary>
    void DrawHud(Vector2D<int> size, bool ui, bool covered, bool take)
    {
        if (!host.GameOptions.NoPopulation && !covered && _panel?.Modal != true)
        {
            host.Input.UpdateSharedPress();
            host.Player.Steer();
        }
        StageClock.UiPart(StageClock.UiSteer);

        // The world draws the marker, so it fades with the interface hidden (F7) too.
        host.Player.MoveMarker.FadeMarker();
        if (ui && _overlay is not null && !host.GameOptions.NoPopulation) host.Player.Draw(_overlay, size.X, size.Y);
        else if (host.AgentChannel.InterfaceHidden && !_cinema.Clean && !take && !covered && _overlay is not null && !host.GameOptions.NoPopulation)
            host.Player.DrawSpeechOnly(_overlay, size.X, size.Y, speech: _photo.Active);
        if (ui && _overlay is not null && host.Sandbox.IsSandbox) host.Sandbox.DrawSandbox(_overlay, size.X, size.Y);
        if (ui && _overlay is not null && host.Battle.IsBattle) host.Battle.DrawBattleCounter(_overlay, size.X, size.Y);
        StageClock.UiPart(StageClock.UiHud);
    }

    /// <summary>
    /// Below the HUD, which holds the top left corner in the game: the fps counter, the terrain sandbox's tile, F11's statistics, then the menus and
    /// the profiler.
    /// </summary>
    void DrawDebugPanels(DebugOverlay overlay, Vector2D<int> size, bool covered)
    {
        float panelsBottom = host.GameOptions.NoPopulation ? 0 : host.Player.HudBottom;
        if (host.DebugMenu.FpsVisible && _fpsText.Length > 0) panelsBottom = DrawLabel(overlay, size, _fpsText, panelsBottom, _pingText);
        if (host.Session.Camera is { IsFree: true, Free.SpeedShown: true } rig)
            panelsBottom = DrawLabel(overlay, size, $"Camera speed {rig.Free.SpeedScale * 100:0}%", panelsBottom);
        // The terrain sandbox: the texture field's tile under the camera.
        if (GroundRelief.FieldCentre is not null && host.Gpu.Terrain.FieldLabelAt(host.Camera.Target.X, host.Camera.Target.Z) is { } tileLabel)
            panelsBottom = DrawLabel(overlay, size, tileLabel, panelsBottom);
        if (host.DebugOverlays.WalkPaths && !covered)
            panelsBottom = DebugOverlays.DrawWalkPathsLabel(overlay, host.Session.CurrentSnapshot, size.X, size.Y, panelsBottom);
        host.DebugOverlays.CharacterBoxesToggle = host.DebugOverlays.WalkPathsToggle = null;
        float menuTop = panelsBottom;   // the debug menu stands at the right beside the statistics, else below the panels
        if (host.DebugMenu.StatsVisible && _stats.Count > 0)
        {
            host.DebugOverlays.TickStatsToggles(_stats);
            panelsBottom = overlay.Panel(size.X, size.Y, "Meitou   (F11 hides this)", _stats, panelsBottom, laidOut: host.DebugOverlays.StatsLaidOut);
            host.DebugOverlays.FindStatsToggles(overlay.CharWidth);
        }
        if (host.Player.WorldMap.MapPick is not null && host.Player.WorldMap.MapTabShown) host.DebugMenu.DrawMapPickHint(overlay, size.X, size.Y);
        if (host.DebugMenu.ExplodeClickOn) host.DebugMenu.DrawExplodeClickHint(overlay, size.X, size.Y);
        if (host.DebugMenu.HealClickOn) host.DebugMenu.DrawHealClickHint(overlay, size.X, size.Y);
        if (host.DebugMenu.InspectorMenuOpen) host.DebugMenu.DrawInspectorMenu(overlay, size.X, size.Y, panelsBottom);
        if (host.DevConsoleHost.ConsoleOpen) host.DevConsoleHost.DrawConsole(overlay, size.X, size.Y);
        host.DebugMenu.Profiler?.Draw(overlay, size.X, size.Y);
        host.DebugMenu.Profiler?.DrawVram(overlay, size.X, size.Y);
        // The debug menu is drawn last, over every other debug panel (the console, the profiler, the editors and the hints).
        if (host.DebugMenu.DebugMenuOpen)
            host.DebugMenu.DrawDebugMenu(overlay, size.X, size.Y, host.DebugMenu.StatsVisible ? menuTop : panelsBottom,
                atRight: host.DebugMenu.StatsVisible, scale: DebugTextScale());
    }

    /// <summary>
    /// The debug menu's text scale: the framebuffer's pixels per window point (2 on a Retina display), 1 without a window.
    /// </summary>
    float DebugTextScale() => _window is null ? 1 : MathF.Max(1, _window.FramebufferSize.X / (float)Math.Max(_window.Size.X, 1));

    /// <summary>
    /// One line, or two with <paramref name="second"/>, in a panel at the left below <paramref name="top"/>; returns the new bottom (the panels
    /// add their own 16 px margin).
    /// </summary>
    static float DrawLabel(DebugOverlay overlay, Vector2D<int> size, string text, float top, string? second = null)
    {
        int lines = second is null ? 1 : 2;
        float w = Math.Max(text.Length, second?.Length ?? 0) * overlay.CharWidth + 12, h = lines * overlay.LineHeight + 8, y = top + 8;
        overlay.Rect(8, y, 8 + w, y + h, DebugOverlay.PanelColour);
        overlay.Text(text, 14, y + 4, DebugOverlay.TextColour);
        if (second is not null) overlay.Text(second, 14, y + 4 + overlay.LineHeight, DebugOverlay.TextColour);

        overlay.Flush(size.X, size.Y);
        return y + h - 8;
    }

    /// <summary>
    /// The loading screen over the frame while covered (with the sky arrival: only once it is at the stars, or exiting), else it frees its pictures
    /// once gone.
    /// </summary>
    void DrawLoadingCover(Vector2D<int> size, bool covered, GpuTexture uiTarget)
    {
        if (covered && host.Loader.Screen is not null && host.Loader.Overlay is not null)
        {
            host.Loader.Overlay.Target = uiTarget;
            if (host.Transitions.SkyArrival is null) host.Loader.Screen.Draw(size.X, size.Y);
            else if (host.Loader.Screen.Exiting
                    || host.Transitions.SkyArrival is { AtStars: true, Arriving: false } && host.Transitions.ActiveSceneLoad?.Clock.Elapsed.TotalSeconds >= 2)
                host.Loader.Screen.Draw(size.X, size.Y, background: false);
        }
        else host.Loader.Screen?.ReleaseWhenGone();
    }

    /// <summary>
    /// The mouse pointer over everything, as the original's Pointer layer; never in saved pictures. What the right button would do picks it, the
    /// arrow over the settings panel, the cinema's editor and the loading screen. The free camera hides it (the original's <c>invisible</c>);
    /// Hardware mouse shows Windows' cursor instead; enhanced, the action's pointer beside it and the hand over what a click acts on. With frame
    /// generation the window system draws the game's pointer (SystemPointer): in a frame it would come a held-back frame late and be interpolated.
    /// </summary>
    void DrawPointer(Vector2D<int> size, FramePointer pointer)
    {
        if (_overlay is null || pointer.Mouse is not { } pointerMouse) return;

        bool freeLook = pointer.FreeLook;
        bool lockedOrbit = _orbitAnchor is not null;
        bool byWindow = _frameGen is { Wanted: true } && !host.Config.HardwareMouse && !freeLook;
        var cursorMode = lockedOrbit ? Silk.NET.Input.CursorMode.Disabled
            : (host.Config.HardwareMouse || byWindow) && !freeLook ? Silk.NET.Input.CursorMode.Normal : Silk.NET.Input.CursorMode.Hidden;
        if (cursorMode != _windowCursor) pointerMouse.Cursor.CursorMode = _windowCursor = cursorMode;

        string pointerName = pointer.OverWorld && !_photo.Active ? host.Player.PointerPanel.PointerName : "arrow";
        bool crosshair = pointer.OverWorld && !_photo.Active && host.Player.WorldMap.PlacingPinCursor;
        bool enhanced = host.Config.HardwareMouse && host.Config.EnhancedHardwareMouse && !freeLook;
        bool hand = enhanced && !crosshair
            && (pointer.OverWorld ? host.Player.PointerPanel.PointsAtClickable(pointerName) : _panel?.OverClickable(pointer.At) == true);
        if (byWindow)
        {
            if (lockedOrbit) host.Player.PointerPanel.DrawPointer(pointerName, pointer.At, size.X, size.Y);
            else _systemPointer.Show(_window, pointerMouse.Cursor, host.Player, pointerName);
            return;
        }

        if (!lockedOrbit)
        {
            var standard = enhanced && crosshair ? Silk.NET.Input.StandardCursor.Crosshair
                : hand ? Silk.NET.Input.StandardCursor.Hand
                : Silk.NET.Input.StandardCursor.Default;
            _systemPointer.Standard(_window, pointerMouse.Cursor, standard);
        }

        // A slowed gizmo drag's locked pointer moves, and the window system shows none for it.
        bool slowed = lockedOrbit && host.Player.Build.Gizmo.PointerSlowed;
        if ((!host.Config.HardwareMouse || slowed) && !freeLook) host.Player.PointerPanel.DrawPointer(pointerName, pointer.At, size.X, size.Y);
        else if (enhanced && !crosshair && !lockedOrbit) host.Player.PointerPanel.DrawPointerBeside(pointerName, LivePointer(pointer.At), size.X, size.Y);
    }

    /// <summary>
    /// The Windows cursor's position now in framebuffer pixels, else <paramref name="sampled"/> (the frame's start): the enhanced Hardware mouse's
    /// icon follows the cursor the OS draws, and the position taken before the world was drawn left it trailing.
    /// </summary>
    Vector2 LivePointer(Vector2 sampled) => _window is not null && WindowPointer.ClientNow(_window) is { } now ? Pixels(now) : sampled;

    /// <summary>
    /// World and interface into the top-down picture the window shows (and a screenshot reads), presented. With frame generation on this frame the
    /// window shows the world alone (the backbuffer, flipped by the present) and the layer lays the interface over every frame, generated ones too:
    /// then null.
    /// </summary>
    GpuTexture? Present(GpuTexture backbuffer, GpuTexture uiTarget, bool capturing)
    {
        if (ReferenceEquals(uiTarget, backbuffer))
        {
            _frameGen?.Finish(backbuffer, null, topDown: false);
            StageClock.UiPart(StageClock.UiComposite);
            if (GpuContext.DiagSubmit) _display.Context.SubmitAndWait();
            _display.Present(null);
            _lastPresented = _headless ? 0 : _presentCounter.Sample(_display.FrameGenerationLayer, _frameGen);
            _fpsWindowPresented += _lastPresented;
            _statsPresented += _lastPresented;
            host.DebugMenu.Profiler?.EndFrame();
            host.PlayBench.BenchLap(7);
            return null;
        }

        bool hdr = _display.HdrActive;
        float paperNits = host.Config.HdrPaperNitsNow;
        if (hdr) _display.FrameGenerationLayer?.SetHdrMetadata(host.Config.HdrPeakNits, paperNits);

        bool hdrSplit = hdr && _frameGen is { Wanted: true };
        GpuTexture? hdrWorld = hdrSplit ? _uiLayer!.EncodeHdrWorld(backbuffer, paperNits) : null;
        GpuTexture? hdrUi = hdrSplit ? _uiLayer!.EncodeHdrUi(paperNits) : null;
        bool generating = _frameGen is not null
            && (hdrSplit ? _frameGen.Finish(hdrWorld!, hdrUi, topDown: true) : _frameGen.Finish(backbuffer, uiTarget, topDown: false));
        bool worldAlone = generating && _frameGen!.PresentsWorldAlone;

        // Pictures saved from an HDR frame are the SDR composite; the shown one is PQ (split world for AMD FG, pre-encoded composite for DLSS-G).
        var finalPicture = worldAlone
            ? null
            : !hdr || capturing
                ? _uiLayer!.Composite(backbuffer)
                : null;
        var shownPicture = !hdr ? finalPicture
            : hdrSplit ? (worldAlone || hdrUi is null ? hdrWorld : _uiLayer!.CompositeHdrPreencoded(hdrWorld!, hdrUi))
            : _uiLayer!.CompositeHdr(backbuffer, paperNits);
        StageClock.UiPart(StageClock.UiComposite);
        if (GpuContext.DiagSubmit) _display.Context.SubmitAndWait();
        _display.Present(shownPicture);
        _lastPresented = _headless ? 0 : _presentCounter.Sample(_display.FrameGenerationLayer, _frameGen);
        _fpsWindowPresented += _lastPresented;
        _statsPresented += _lastPresented;
        host.DebugMenu.Profiler?.EndFrame();
        host.PlayBench.BenchLap(7);
        return finalPicture;
    }

    #endregion

    #region Statistics and profiling

    /// <summary>
    /// F12's simulation row and --log-spikes' steady simulation cost.
    /// </summary>
    readonly SimProfileWindow _simProfile = new(host);

    /// <summary>
    /// The graphics card's time and the drawn triangles, summed for F11's statistics.
    /// </summary>
    void TallyFrame()
    {
        if (_display.Context.GpuFrameMs > 0)
        {
            _gpuSum += _display.Context.GpuFrameMs;
            _gpuSamples++;
        }
        _statsFrames++;
        _terrainTris += host.Gpu.Terrain.DrawnTriangles;
        _characterTris += host.Gpu.Characters?.DrawnTriangles ?? 0;
        if (host.Gpu.Foliage is { Enabled: true } drawnFoliage) _grassBlades += drawnFoliage.DrawnBlades;
    }

    /// <summary>
    /// The pictures asked of this frame: the cinema's take, the control channel's shot, a screenshot (tiled when screens.cfg multiplies it), the
    /// feedback shot and the clean world preview for a save in flight.
    /// </summary>
    void SavePictures(Vector2D<int> size, string? takeFile, bool shot, bool feedbackShot, GpuTexture picture, GpuTexture worldBackbuffer, bool topDown)
    {
        if (takeFile is not null)
        {
            FramebufferCapture.SavePng(_display.Context, picture, takeFile, size.X, size.Y, topDown: topDown);
            _cinema.FrameDone();
        }
        else if (shot && host.AgentChannel.ShotPath is { } photoPath && _photo.Saving)
        {
            _photo.PictureSaved(photoPath, host.AgentChannel.SaveControlShot(file => SavePhoto(file, size, picture, topDown)));
        }
        else if (shot && host.AgentChannel.ShotPath is not null)
        {
            host.AgentChannel.SaveControlShot(_display.Context, picture, size.X, size.Y, topDown: topDown);
        }
        else if (shot && GameScreenshots.Multiplier(host.Install.Root) is >= 2 and var multiplier)
            SaveTiles(_display.Context, multiplier, size.X, size.Y);
        else if (shot) SaveScreenshot(_display.Context, picture, size.X, size.Y, topDown: topDown);
        if (shot) host.Player.EndScreenshot();
        host.CharacterEditor.SaveStudioShot(_display.Context);
        if (feedbackShot)
        {
            host.Player.FeedbackPanel.ShotWithoutMenus = false;
            var captured = FramebufferCapture.ReadPicture(_display.Context, picture, size.X, size.Y, topDown: topDown);
            host.FeedbackCapture.FeedbackCaptured(captured, size.X, size.Y);
        }
        if (host.Saves.SaveScreenshotRequested || host.Replays.ThumbnailRequested)
        {
            var worldPixels = FramebufferCapture.ReadPicture(_display.Context, worldBackbuffer, size.X, size.Y, topDown: false);
            if (host.Saves.SaveScreenshotRequested) host.Saves.CompleteSaveScreenshot(worldPixels, size.X, size.Y);
            if (host.Replays.ThumbnailRequested) host.Replays.CompleteThumbnail(worldPixels, size.X, size.Y);
        }
    }

    /// <summary>
    /// Once a second: F11's statistics, the frame and the simulation, then the renderer's sections.
    /// </summary>
    void UpdateStats(double dt)
    {
        _statsTimer += dt;
        if (_statsTimer < 1) return;
        _stats.Clear();
        _stats.Add("Performance");
        if (FpsCounter.TickLine(host.Session) is { } tickLine) _stats.Add(tickLine);

        string limit = _display.VSync ? "vsync" : _fpsLimit > 0 ? $"limit {_fpsLimit}" : "uncapped";
        string gpuMs = _gpuSamples > 0 ? $"{_gpuSum / _gpuSamples:0.0}" : "-";
        _stats.Add($"  frame rate    {_statsFrames / _statsTimer:0} fps rendered, {_statsPresented / _statsTimer:0} fps presented, {limit}; "
            + $"graphics card {gpuMs} ms a frame");
        long ticks = host.Session.Simulation.TotalTicks - _statsTicks;
        _statsTicks = host.Session.Simulation.TotalTicks;
        _stats.Add($"  simulation    {ticks / _statsTimer:0} ticks/s, {host.Session.CurrentSnapshot.Characters.Count} characters, "
            + $"{host.Session.Simulation.DroppedTicks} ticks dropped since the start");
        long objectTris = host.Gpu.Objects?.Totals[0, 1] ?? 0;
        int frames = Math.Max(_statsFrames, 1);
        var triangles = new WorldStats.Triangles(_terrainTris / frames, (objectTris - _objectTris0) / (double)frames,
            host.Gpu.Foliage?.ColourTrianglesPerFrame, _characterTris / frames, _grassBlades / frames);
        WorldStats.Add(_stats, _display.Context, host.Gpu, host.Camera.Eye, triangles, characterBoxes: true);
        host.Gpu.Foliage?.ResetDrawTally();
        _objectTris0 = objectTris;
        _terrainTris = _characterTris = _grassBlades = 0;
        _statsTimer = _gpuSum = 0;
        _statsFrames = _gpuSamples = 0;
        _statsPresented = 0;
    }

    /// <summary>
    /// --quit-after: the run's profile, audio, menu and smoke lines.
    /// </summary>
    void PrintRunSummary(double now)
    {
        var snapshot = host.Session.CurrentSnapshot;
        string characters = host.Gpu.Characters is { } chars ? chars.Statistics() : "no characters";
        Console.WriteLine($"profile   {snapshot.Characters.Count} characters in the snapshot, "
            + $"{snapshot.Characters.Count(c => c.Appearance is not null)} drawable; "
            + $"per frame: simulation advance {host.AdvanceTotal / Math.Max(_totalFrames, 1):0.000} ms ({host.Session.Simulation.TotalTicks} ticks, "
            + $"{host.AdvanceTotal / Math.Max(host.Session.Simulation.TotalTicks, 1):0.000} ms per tick), "
            + $"host draw-list fill {host.Characters.FillTotal / Math.Max(host.Characters.FillCalls, 1):0.000} ms, "
            + $"world draw cpu {_drawTotal / Math.Max(_totalFrames, 1):0.00} ms, "
            + $"{characters}");
        if (host.Sound.Audio is not null)
        {
            Console.WriteLine($"audio     {host.Sound.Audio.StatsLine()}");
            Console.WriteLine($"audio     world: {host.Sound.World.Stats()}");
            Console.WriteLine($"audio     characters: {host.Sound.Characters.Stats()}, {host.Sound.Ui.Stats()}");
        }
        if (host.MenuFrames > 0)
        {
            Console.WriteLine($"menu      {host.MenuFrames} visible frames in {host.MenuFrameSeconds:0.0} s: "
                + $"{host.MenuFrames / host.MenuFrameSeconds:0} fps, "
                + $"{host.MenuSlowFrames} frames over 100 ms, longest {host.MenuLongestFrame * 1000:0.0} ms");
        }
        Console.WriteLine($"smoke     {_totalFrames} frames in {now:0.0} s: {_totalFrames / now:0} fps on average, "
            + $"{host.Session.Ticks.TotalTicks} control ticks, "
            + $"{host.Session.Simulation.TotalTicks} simulation ticks, game time {host.Session.Clock.TimeText}");
    }

    // ---- pictures and profiles ----

    /// <summary>
    /// The look the command line chose: Given when <c>--meitou</c> or <c>--faithful</c> is on it; Faithful by the last <c>all</c> (<c>--faithful
    /// all</c> true, <c>--meitou all</c> false), null when only some switches are named (the menu then reads the look from the switches without
    /// saving it).
    /// </summary>
    static (bool Given, bool? Faithful) CommandLineLook()
    {
        var args = Environment.GetCommandLineArgs();
        bool given = false;
        bool? faithful = null;
        for (int i = 0; i + 1 < args.Length; i++)
            if (args[i] is "--meitou" or "--faithful")
            {
                given = true;
                if (args[i + 1].Split(',', StringSplitOptions.TrimEntries).Contains("all")) faithful = args[i] == "--faithful";
            }
        return (given, faithful);
    }

    /// <summary>
    /// Reads a picture back and hands it to the screenshot writer (<see cref="ScreenshotWriter"/>).
    /// </summary>
    void SaveScreenshot(GpuContext context, GpuTexture picture, int width, int height, bool topDown = false)
    {
        host.Screenshots.Save(width, height, FramebufferCapture.ReadPicture(context, picture, width, height, topDown));
    }

    /// <summary>
    /// Draws and saves the tiled shot of <c>screens.cfg</c>'s <c>multiplier</c> n (docs/game/ui-input.md "Screenshots"): the world alone, no
    /// interface, n x n tiles of window size, each drawn with the camera frustum offset to it (<see cref="ViewWindow"/>) and blitted into one
    /// picture n times the window in each direction, as the original does. Screen-space effects therefore keep the window's pixel scale. Each tile
    /// is drawn <see cref="GameScreenshots.TileGuard"/> pixels larger on every side and cropped, so what samples neighbours (ambient occlusion, bloom) has them at
    /// the tile's border; its temporal history is dropped and warmed up again. The exposure of the live view is pinned for the whole shot, as the
    /// original zeroes the adaptation rate. Handed to the screenshot writer (<see cref="ScreenshotWriter"/>).
    /// </summary>
    void SaveTiles(GpuContext context, int n, int width, int height)
    {
        var post = host.Gpu.Post!;
        int warm = post.WarmupFrames, guard = GameScreenshots.TileGuard(width, height), tw = width + 2 * guard, th = height + 2 * guard;
        var (adapted, _) = post.ReadExposure();
        if (!float.IsNaN(adapted)) post.HoldExposure(adapted, n * n * (warm + 1) + 2);
        var live = post.Target;
        using var tile = context.CreateTexture(new TextureDesc(InternalFormat.Rgba8, tw, th,
            Use: TextureUse.ColourTarget | TextureUse.TransferSrc | TextureUse.Sampled, Name: "screenshot tile"));
        var picture = new byte[n * width * n * height * 4];
        post.Target = tile;
        try
        {
            for (int row = 0; row < n; row++)
                for (int column = 0; column < n; column++)
                {
                    ViewWindow.Current = ViewWindow.Tile(n, column, row, width, height, guard);
                    post.ResetHistory();
                    for (int i = 0; i <= warm; i++)
                    {
                        host.FrameRunner.DrawWorld(tw, th);
                        context.EndFrame();   // headless frames: the window's own frame was presented already
                    }
                    context.Finish();
                    GameScreenshots.BlitTile(FramebufferCapture.ReadPicture(context, tile, tw, th), tw, guard, picture, n * width,
                        column * width, row * height, width, height);
                }
        }
        finally
        {
            ViewWindow.Current = ViewWindow.Whole;
            post.Target = live;
            post.ResetHistory();
        }
        host.Screenshots.Save(n * width, n * height, picture, $" ({n * width} x {n * height}, multiplier {n})");
    }

    /// <summary>
    /// Photo mode's picture into <paramref name="file"/>: the frame as drawn, or the world drawn again larger by the Picture size
    /// (<see cref="PhotoMode.PictureScale"/>, <see cref="DrawLarger"/>); then the frame's shape cut out of it (<see cref="PhotoMode.Cropped"/>). The
    /// size saved.
    /// </summary>
    (int Width, int Height) SavePhoto(string file, Vector2D<int> size, GpuTexture picture, bool topDown)
    {
        float scale = _photo.PictureScale(size.X, size.Y);
        var (pixels, width, height) = scale > 1
            ? DrawLarger(_display.Context, (int)MathF.Round(size.X * scale), (int)MathF.Round(size.Y * scale), scale)
            : (FramebufferCapture.ReadPicture(_display.Context, picture, size.X, size.Y, topDown), size.X, size.Y);
        var (kept, w, h) = _photo.Cropped(pixels, width, height);
        GameScreenshots.WritePng(file, w, h, kept);
        return (w, h);
    }

    /// <summary>
    /// The world alone (no interface) drawn once more as a whole view at <paramref name="width"/> x <paramref name="height"/>, as RGBA8 rows from the
    /// top: the lens, depth of field and every camera effect as in the window (unlike the tiled shot, whose tiles are no whole view), the depth of
    /// field's largest blur grown by <paramref name="scale"/> (<see cref="PostOptions.PictureScale"/>). The temporal history is dropped and warmed up
    /// again, the exposure of the live view pinned, as for the tiled shot.
    /// </summary>
    (byte[] Pixels, int Width, int Height) DrawLarger(GpuContext context, int width, int height, float scale)
    {
        var post = host.Gpu.Post!;
        int warm = post.WarmupFrames;
        var (adapted, _) = post.ReadExposure();
        if (!float.IsNaN(adapted)) post.HoldExposure(adapted, warm + 3);
        var live = post.Target;
        using var target = context.CreateTexture(new TextureDesc(InternalFormat.Rgba8, width, height,
            Use: TextureUse.ColourTarget | TextureUse.TransferSrc | TextureUse.Sampled, Name: "photo picture"));
        post.Target = target;
        post.Options.PictureScale = scale;
        try
        {
            post.ResetHistory();
            for (int i = 0; i <= warm; i++)
            {
                host.FrameRunner.DrawWorld(width, height);
                context.EndFrame();   // headless frames: the window's own frame was presented already
            }
            context.Finish();
            return (FramebufferCapture.ReadPicture(context, target, width, height), width, height);
        }
        finally
        {
            post.Options.PictureScale = 1;
            post.Target = live;
            post.ResetHistory();
        }
    }

    /// <summary>
    /// --log-spikes, at exit: the most allocated types over the run and the collections by generation, their pauses summed.
    /// </summary>
    static void PrintAllocations(BenchGcListener gc)
    {
        var (allocated, collections) = gc.Take();
        long total = allocated.Values.Sum();
        var generations = collections
            .GroupBy(c => c.Generation)
            .OrderBy(g => g.Key)
            .Select(g => $"gen{g.Key} x{g.Count()} {g.Sum(c => c.PauseMs):0} ms");
        Console.WriteLine($"spikes    allocated {total / 1048576.0:0} MB over the run (sampled); collections {string.Join(", ", generations)}; "
            + "the most allocated types (MB):");
        foreach (var (type, bytes) in allocated.OrderByDescending(p => p.Value).Take(30))
            Console.WriteLine($"spikes      {type,-90} {bytes / 1048576.0,9:0}");
    }

    /// <summary>
    /// Ctrl+Shift+F12: what is in video memory now, to vram-&lt;time&gt;.txt beside log.txt (<see cref="FrameProfiler.DumpVram"/>).
    /// </summary>
    void DumpVram(FrameProfiler? profiler)
    {
        if (profiler is null) return;
        string path = Path.Combine(AppContext.BaseDirectory, $"vram-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        void Caches(TextWriter w)
        {
            if (host.Gpu.Guard is { } guard)
            {
                w.WriteLine(guard.Status);
                w.WriteLine();
            }
            host.Gpu.Objects?.WriteViewReport(w);
            host.Gpu.Objects?.Textures.WriteReport(w);
            host.Gpu.Foliage?.Textures.WriteReport(w);
            host.Gpu.Characters?.Textures.WriteReport(w);
        }
        try
        {
            profiler.DumpVram(path, Caches);
            Console.WriteLine($"vram      dumped to {path}");
        }
        catch (IOException e)
        {
            Console.WriteLine($"vram      dump failed: {e.Message}");
        }
    }

    #endregion

    #region Shutdown

    /// <summary>
    /// The bench's report, the save in flight, the settings, the run's logs, then the renderer and the interface let go.
    /// </summary>
    void ShutDown(BenchGcListener? spikeGc)
    {
        host.PlayBench.WritePlayBench(FramebufferSizeNow());
        // A save still being written finishes before the game closes (the original's quit waits while its save manager is busy, FUN_14082b6e0,
        // Verified).
        try
        {
            host.Saves.SaveWrite?.Wait();
        }
        catch (AggregateException)
        {
        }
        host.TitleScreen.RememberPlace();
        SaveSettings();
        // Collect the last frames' GPU timestamps and print the --log-spikes run summary: the game's own one-shot runs
        // otherwise dispose the profiler before the frame ring has delivered them.
        host.DebugMenu.Profiler?.Flush();
        if (SpikeLog.Enabled) SpikeLog.PrintSummary();
        if (spikeGc is not null) PrintAllocations(spikeGc);
        if (Simulation.Navigation.NavQuery.Stats is { Searches: > 0 } paths)
        {
            Console.WriteLine($"paths     {paths.Searches} searches, {paths.Expanded / paths.Searches} polygons each on average, "
                + $"{paths.Exhausted} ran to the limit of {Simulation.Navigation.NavQuery.MaxIterations}");
        }
        _altClickGrab?.Update(false);
        host.DebugMenu.Profiler?.Dispose();
        host.Player.DisposeUi();
        host.Loader.EndLoadingScreen();
        _overlay?.Dispose();
        if (host.Gpu.Post is { } postChain) postChain.FrameGen = null;
        _frameGen?.Dispose();   // before the display: it configures the layer's swapchain
        _uiLayer?.Dispose();
        _headlessTarget?.Dispose();
        host.TitleScreen.DisposeTitleScene();
        host.Gpu.Dispose();
        _systemPointer.Dispose();
        _silkInput?.Dispose();
    }

    /// <summary>
    /// The settings into meitou.user.json; the command line's window and vsync overrides, and the keys and look it sets for one run
    /// (<see cref="_runOnly"/>, <see cref="_savedLook"/>), stay this run's.
    /// </summary>
    void SaveSettings()
    {
        host.Modding.FlushLuaSettings();
        bool fullScreen = Mac?.FullScreenChosen ?? FullScreenOn();
        SettingsLink.SaveDisplayChoices(host.Config, _display.VSync, ref _savedVSync, _fpsLimit, ref _initialFpsLimit, fullScreen,
            ref _savedFullScreen);
        if (_panel is not null && !_lowEnd)
        {
            foreach (var slider in _panel.Sliders)
            {
                if (!_runOnly.Contains(slider.Label) && !host.AgentGraphics.GfxRunOnly.Contains(slider.Label))
                    host.Config.Graphics[slider.Label] = slider.Get();
            }

            foreach (var toggle in _panel.Toggles)
            {
                if (!_runOnly.Contains(SwitchKey(toggle.Label)) && !host.AgentGraphics.GfxRunOnly.Contains(toggle.Label))
                    host.Config.Graphics[SwitchKey(toggle.Label)] = toggle.Get() ? 1 : 0;
            }

            if (!_presetRunOnly) _panel.Tiers.SavePreset();
        }
        host.Config.Bindings = host.Session.Bindings.ToDictionary();
        host.Config.ModBindings = host.Session.Bindings.ModChanges(host.Config.ModBindings);
        if (!host.GameOptions.LowEnd || host.Player.UiMode != Data.Ui.UiMode.Faithful)
            host.Config.UiMode = host.Player.UiMode;   // --low-end's Faithful UI is for the run
        SaveConfig();
    }

    /// <summary>
    /// Writes meitou.user.json with the saved look in place of the one the command line chose for this run (<see cref="_savedLook"/>).
    /// </summary>
    void SaveConfig()
    {
        if (!_savedLook.Given)
        {
            host.Config.Save();
            return;
        }

        bool? runLook = host.Config.FaithfulLook;
        host.Config.FaithfulLook = _savedLook.Look;
        host.Config.Save();
        host.Config.FaithfulLook = runLook;
    }

    /// <summary>
    /// The config key of a look switch's label.
    /// </summary>
    static string SwitchKey(string label) => SettingsMenu.SwitchKeyPrefix + label;

    /// <summary>
    /// Waits until <paramref name="period"/> has passed since <paramref name="start"/>: sleeps most of it, spins the last 1.5 ms.
    /// </summary>
    internal static void Limit(Stopwatch clock, double start, double period)
    {
        double end = start + period;
        double remaining = end - clock.Elapsed.TotalSeconds;
        if (remaining > 0.002) Thread.Sleep(TimeSpan.FromSeconds(remaining - 0.0015));
        while (clock.Elapsed.TotalSeconds < end) Thread.SpinWait(64);
    }
    #endregion

}
