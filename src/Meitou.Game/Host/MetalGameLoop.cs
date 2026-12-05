#if MEITOU_METAL
// Metal exists on macOS only; the file is compiled only there (the csproj's MEITOU_METAL constant).
#pragma warning disable CA1416
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime;
using Meitou.Data.Save;
using Meitou.Data.Textures;
using Meitou.Data.World;
using Meitou.Game.DevTools;
using Meitou.Game.DevTools.Benchmark;
using Meitou.Game.Editor;
using Meitou.Game.Host.Cameras;
using Meitou.Game.Host.Input;
using Meitou.Game.Host.Photo;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Display;
using Meitou.Game.Rendering.Foliage;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Metal;
using Meitou.Game.Rendering.Metal.Gi;
using Meitou.Game.Rendering.Objects;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Rendering.Particles;
using Meitou.Game.Rendering.Post;
using Meitou.Game.Rendering.Profiling;
using Meitou.Game.Rendering.Shadows;
using Meitou.Game.Rendering.Sky;
using Meitou.Game.Rendering.Terrain;
using Meitou.Game.Rendering.Upscalers;
using Meitou.Game.Rendering.Water;
using Meitou.Game.Settings;
using Meitou.Game.Title;
using Meitou.Game.Tutorials;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Saving;
using Meitou.Simulation.Session;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using EngineButton = Meitou.Game.Host.Input.MouseButton;
using EngineKey = Meitou.Game.Host.Input.Key;
using SilkKey = Silk.NET.Input.Key;

namespace Meitou.Game.Host;

/// <summary>
/// The Metal path (macOS): the game boots without the Vulkan renderer and draws the world through the seam's recording model (native segments around
/// the scene's host pass, guests inside it, the frame committed with the present). The loop is interactive: the strategy camera and the HUD's
/// selection/orders read the window's input, while the frontend, audio and the remaining host services wait (docs/metal-backend.md).
/// </summary>
sealed class MetalGameLoop(GameHost host, Data.Gameplay.NewGameStart? start)
{
    #region Run and window

    /// <summary>
    /// The window's display: its drawable, vsync and full-screen presentation.
    /// </summary>
    MetalDisplay _display = null!;

    /// <summary>
    /// The Metal device, its queue and the frame being recorded.
    /// </summary>
    MetalContext _ctx = null!;

    /// <summary>
    /// The display's window.
    /// </summary>
    IWindow _window = null!;

    /// <summary>
    /// The frame cap without vsync (0: none), changed live by the settings' Frame limit.
    /// </summary>
    int _fpsLimit;

    /// <summary>
    /// The GPU allocation the memory guard keeps the caches under.
    /// </summary>
    ulong _memoryBudget;

    /// <summary>
    /// The memory guard is on (MEITOU_VRAM_GUARD is not 0).
    /// </summary>
    bool _guardEnabled;

    /// <summary>
    /// The shared renderers' memory guard (null when off).
    /// </summary>
    VramGuard? _memoryGuard;

    /// <summary>
    /// The play benchmark's hooks in this loop (inert without <c>--play-bench</c>).
    /// </summary>
    MetalPlayBench _bench = null!;

    /// <summary>
    /// MEITOU_METAL_NO_TAA: the diagnostic native view without jitter or temporal resolve.
    /// </summary>
    bool _noTaaRequested;

    /// <summary>
    /// <c>--upscaler metalfx</c> or MEITOU_METALFX asked for MetalFX temporal.
    /// </summary>
    bool _metalFxRequested;

    /// <summary>
    /// Foliage is drawn (MEITOU_METAL_FOLIAGE is not 0).
    /// </summary>
    bool _metalFoliage;

    /// <summary>
    /// Cloud shadows may be on (MEITOU_METAL_CLOUD_SHADOWS is not 0).
    /// </summary>
    bool _metalCloudShadows;

    /// <summary>
    /// Water is drawn (MEITOU_METAL_WATER is not 0).
    /// </summary>
    bool _metalWater;

    /// <summary>
    /// Shadows may be on (MEITOU_METAL_SHADOWS is not 0).
    /// </summary>
    bool _metalShadows;

    /// <summary>
    /// Far impostors may be on (MEITOU_METAL_NO_IMPOSTORS is not 1).
    /// </summary>
    bool _metalImpostors;

    /// <summary>
    /// The final composite through the game's tone map.
    /// </summary>
    PostComposite _composite = null!;

    /// <summary>
    /// The temporal resolve.
    /// </summary>
    PostTaa _taa = null!;

    /// <summary>
    /// MetalFX temporal, when the device has it.
    /// </summary>
    MetalFxUpscaler? _metalFx;

    /// <summary>
    /// MetalFX spatial, when the device has it.
    /// </summary>
    MetalFxSpatialUpscaler? _metalFxSpatial;

    /// <summary>
    /// The upscaler mode and render scale the Display page sets.
    /// </summary>
    MetalUpscaling _upscaling = null!;

    /// <summary>
    /// The post chain the shared frame draw runs.
    /// </summary>
    MetalPostChain _postChain = null!;

    /// <summary>
    /// MEITOU_METAL_SETTINGS: a still opens the settings dialog.
    /// </summary>
    bool _openSettingsForStill;

    /// <summary>
    /// The text and quad painter of the HUD and the frame-stats lines (null when it could not be made).
    /// </summary>
    DebugOverlay? _overlay;

    /// <summary>
    /// The world's files read on a worker since <see cref="OpenDisplay"/>, when the host owns the scene (an interactive run; a still's is given).
    /// </summary>
    Task<WorldScene?>? _sceneRead;

    /// <summary>
    /// Opens the window and the device, boots the world, the simulation and the interface, then draws frames until the window closes or the game
    /// quits.
    /// </summary>
    internal int Run()
    {
        using var display = OpenDisplay();
        using var ctx = OpenContext();
        bool lacksRayQueries = BenchmarkSpec.LacksRayQueries(host.GameOptions, ctx.HasRayQuery, ctx.Device.Name.ToString() ?? "");
        if (lacksRayQueries) return BenchmarkSpec.NoRayQueriesExit;

        SetUpMemoryAndWindow();

        ReadSwitches();
        CreatePostChain();
        _bench = new MetalPlayBench(host, ctx, BenchDescription);
        ShowWindow();
        if (LoadWorld() is { } exit) return exit;

        // The audio device is up before the first frame; the title theme starts here when the menu is open.
        host.Sound.AttachAudio();

        // The real input path: the window's keys and pointer go to PlayerInterface first (its panels, builds and the world's
        // selection/order clicks), then to the session's bindings so the strategy camera pans, turns and zooms.
        using var input = OpenInput();
        ConnectClipboard();
        HookInput();
        // The agent control channel (--control-dir, --exec, --screenshot-after) and the dev console's commands that read the settings dialog.
        host.AgentChannel.SettingsPanel = _settings;
        host.AgentChannel.InitControl();

        PrepareStills();
        RunLoop();

        Shutdown();

        // A benchmark whose script did not finish (the window closed) wrote no result.json.
        if (host.GameOptions.Benchmark is not null && !host.PlayBench.Completed) return 1;
        return host.AgentChannel.ControlExitCode;
    }

    /// <summary>
    /// The window and its display, with the run's vsync and frame cap; the world's files start on a worker meanwhile.
    /// </summary>
    MetalDisplay OpenDisplay()
    {
        // Same setting as VulkanDisplay: Metal used to always present with display sync, even under --no-vsync.
        bool vsync = host.GameOptions.VSync ?? host.Config.VSync;
        _fpsLimit = host.GameOptions.FpsLimit ?? host.Config.FpsLimit;
        _sceneRead = host.LoadScene is { } readScene ? Task.Run(readScene) : null;
        return _display = new MetalDisplay(WindowOptions.Default with
        {
            Size = new Vector2D<int>(host.WorldOptions.Width, host.WorldOptions.Height),
            Title = "Meitou (metal)",
            // Hidden until the first loading frame is in it: shown at once, macOS showed an empty window and took that into the full-screen Space.
            IsVisible = false,
            FramesPerSecond = 0,
            UpdatesPerSecond = 0,
        }, vsync);
    }

    /// <summary>
    /// The Metal device on the display.
    /// </summary>
    MetalContext OpenContext()
    {
        Console.WriteLine($"metal     vsync {(_display.VSync ? "on" : "off")}, frame cap {(_fpsLimit > 0 ? $"{_fpsLimit} fps" : "off")}");
        return _ctx = new MetalContext(_display);
    }

    /// <summary>
    /// The memory guard's budget, the window and the texture filtering.
    /// </summary>
    void SetUpMemoryAndWindow()
    {
        // The Metal path has no single GPU allocator with a global budget: every cache has its own high-water mark.
        // Travelling through the world can fill the object, foliage and character caches at the same time, so keep the
        // whole device allocation under a share of the Mac's memory (MetalMemoryBudget). The guard pauses/evicts caches
        // and shortens the ranges as the ceiling approaches, exactly as it does on Vulkan.
        ulong defaultMb = MetalMemoryBudget.DefaultMb((ulong)GC.GetGCMemoryInfo().TotalAvailableMemoryBytes, _ctx.VideoMemoryBudget);
        _memoryBudget = defaultMb << 20;
        ulong budgetMb = RequestedBudgetMb();
        if (budgetMb > 0) _memoryBudget = budgetMb << 20;
        _guardEnabled = Environment.GetEnvironmentVariable("MEITOU_VRAM_GUARD") != "0";
        if (_guardEnabled) Console.WriteLine($"metal     memory guard: {_memoryBudget / 1048576} MB of GPU allocation");
        if (budgetMb > defaultMb)
        {
            Console.WriteLine($"warning   metal GPU budget {budgetMb} MB is above this Mac's {defaultMb} MB default; full screen and a busy world can "
                + "exhaust its memory. Leave the default unless profiling.");
        }
        _window = _display.Window;

        _ctx.Samplers.MaxAnisotropy = host.WorldOptions.Anisotropy;
    }

    /// <summary>
    /// The memory guard's ceiling asked for, in MB: <c>--metal-gpu-budget</c>, else <c>MEITOU_METAL_GPU_BUDGET_MB</c> (the launcher's setting); 0 for
    /// the default (<see cref="MetalMemoryBudget.DefaultMb"/>).
    /// </summary>
    ulong RequestedBudgetMb()
    {
        if (host.GameOptions.MetalGpuBudgetMb is { } option) return option;

        string? variable = Environment.GetEnvironmentVariable("MEITOU_METAL_GPU_BUDGET_MB");
        return ulong.TryParse(variable, NumberStyles.None, CultureInfo.InvariantCulture, out ulong mb) ? mb : 0;
    }

    /// <summary>
    /// The play benchmark's run line: the device, the scene and window sizes, the upscaler, the pacing, the GPU budget and the memory guard.
    /// </summary>
    string BenchDescription()
    {
        var window = _window.FramebufferSize;
        string pacing = _display.VSync
            ? "vsync on"
            : _fpsLimit > 0
                ? $"vsync off, frame cap {_fpsLimit}"
                : "frame limit and vsync off";
        string guard = _memoryGuard?.Status ?? "guard off";
        string scene = $"scene {_ctx.SceneWidth}x{_ctx.SceneHeight} in {window.X}x{window.Y}";
        return string.Create(CultureInfo.InvariantCulture, $"Metal {_ctx.Device.Name}, {scene}, {_upscaling.UpscalerStatusText()}; {pacing}; "
            + $"GPU budget {_memoryBudget >> 20} MB ({guard} at the end)");
    }

    /// <summary>
    /// Switches native macOS full screen.
    /// </summary>
    void ToggleFullScreen() => _display.SetFullScreen(!_display.FullScreen);

    /// <summary>
    /// The upscaler requests and the diagnostic opt-outs of the environment.
    /// </summary>
    void ReadSwitches()
    {
        // Same scale as the Vulkan path's TAA/upscaler setting: the scene is rendered smaller and an upscaler reconstructs it.
        // The Metal default is MetalFX Balanced at 0.50; Native at 1.00 is the fallback when MetalFX is unavailable.
        // MEITOU_METAL_NO_TAA is a diagnostic view: native size, no jitter and no temporal resolve.
        _noTaaRequested = Environment.GetEnvironmentVariable("MEITOU_METAL_NO_TAA") is "1" or "true";
        // `--upscaler metalfx` is the command-line form; MEITOU_METALFX stays usable for launch scripts.
        _metalFxRequested = !_noTaaRequested && (host.WorldOptions.Post.Upscale.Kind == UpscalerKind.MetalFx ||
            Environment.GetEnvironmentVariable("MEITOU_METALFX") is "1" or "true");

        // Safe Metal defaults while the foliage mesh path and the cloud-shadow path are being fixed: both are opt-in.
        _metalFoliage = Environment.GetEnvironmentVariable("MEITOU_METAL_FOLIAGE") != "0";
        _metalCloudShadows = Environment.GetEnvironmentVariable("MEITOU_METAL_CLOUD_SHADOWS") != "0";
        _metalWater = Environment.GetEnvironmentVariable("MEITOU_METAL_WATER") != "0";
        _metalShadows = Environment.GetEnvironmentVariable("MEITOU_METAL_SHADOWS") != "0";
        _metalImpostors = Environment.GetEnvironmentVariable("MEITOU_METAL_NO_IMPOSTORS") != "1";
        if (!_metalFoliage) Console.WriteLine("metal     foliage disabled (MEITOU_METAL_FOLIAGE=0)");
        if (!_metalCloudShadows) Console.WriteLine("metal     cloud shadows disabled (MEITOU_METAL_CLOUD_SHADOWS=0)");
        if (!_metalWater) Console.WriteLine("metal     water disabled (MEITOU_METAL_WATER=0)");
        if (!_metalShadows) Console.WriteLine("metal     shadows disabled (MEITOU_METAL_SHADOWS=0)");
        if (!_metalImpostors) Console.WriteLine("metal     impostors disabled (MEITOU_METAL_NO_IMPOSTORS=1)");
    }

    /// <summary>
    /// The composite, the temporal resolve and the MetalFX upscalers, and the post chain the shared frame draw runs.
    /// </summary>
    void CreatePostChain()
    {
        // The world's renderers are built by the shared WorldFrame path after the display/upscaler setup. Metal's post chain
        // (PostComposite/PostTaa and the MetalFX adapters) sits behind IWorldPostChain, so WorldFrame.Draw owns the frame.
        // The final composite through the game's tone map: the scene draws into an HDR target, then this writes the LDR picture.
        _composite = new PostComposite(_ctx, flipY: true);
        _composite.LoadHeatHaze(host.Assets);
        _taa = new PostTaa(_ctx);
        // MetalFX temporal is the default at every preset scale; spatial is an explicit alternative.
        _metalFx = MetalFxUpscaler.TryCreate(_ctx);
        _metalFxSpatial = MetalFxSpatialUpscaler.TryCreate(_ctx);
        _upscaling = new MetalUpscaling(host.Config, _ctx, _taa, _metalFx, _metalFxSpatial, () => _display.FullScreen, BackingScale,
            () => _display.ScreenPixels);
        _upscaling.Start(ChooseUpscalerMode());
        if (host.GameOptions.Benchmark is not null) MetalBenchmark.UseFixedResolution(_upscaling, host.Config);
        if (_upscaling.NoTaa) Console.WriteLine("metal     no TAA/upscaler: no jitter, no temporal resolve");
        // The seam's post chain for the shared WorldFrame.Draw: the scene effects and the composite are the same calls the local
        // loop used, with the jitter and temporal choice decided live as the settings change them.
        _postChain = new MetalPostChain(_ctx, _composite, _taa, host.WorldOptions.Post,
            noTaa: () => _upscaling.NoTaa,
            temporal: () => _upscaling.Mode is MetalUpscalerMode.Temporal or MetalUpscalerMode.Taa,
            jitter: (frame, sceneWidth, displayWidth) => _upscaling.NoTaa || _upscaling.Spatial
                ? Vector2.Zero
                : PostTaa.Offset(frame, sceneWidth, displayWidth));
    }

    /// <summary>
    /// Says what the screen chose while the player has not set the Use Metal upscaling switch (<see cref="UserConfig.DefaultMetalUpscaling"/>).
    /// </summary>
    void LogScreenDefault()
    {
        var screen = _display.ScreenPixels;
        string size = screen is var (w, h) ? $"{w}x{h}" : "of unknown size";
        string kind = _upscaling.Retina ? "Retina screen" : "screen";
        string choice = _upscaling.SavedEnabled ? "MetalFX" : $"no upscaler, full screen at screen / {_upscaling.Divisor}";
        Console.WriteLine($"metal     upscaling not chosen: {choice} for this {kind} {size}");
    }

    /// <summary>
    /// The upscaler mode and render scale from the settings, the command line and the environment, as far as the device supports them.
    /// </summary>
    MetalUpscalerMode ChooseUpscalerMode()
    {
        // The launcher benchmark draws every tier at the window's pixels with no upscaler (the settings and the environment do not apply).
        if (host.GameOptions.Benchmark is not null)
        {
            _ctx.RenderScale = 1f;
            return MetalUpscalerMode.Disabled;
        }

        MetalUpscalerMode mode = _upscaling.SavedEnabled ? host.Config.MetalUpscaler : MetalUpscalerMode.Disabled;
        if (host.Config.MetalUseUpscaling is null) LogScreenDefault();
        float scale = Math.Clamp(host.Config.MetalRenderScale, 0.33f, 1f);
        if (_noTaaRequested)
        {
            mode = MetalUpscalerMode.Disabled;
            scale = 1f;
        }
        else if (Environment.GetEnvironmentVariable("MEITOU_METALFX_SPATIAL") is "1" or "true")
        {
            mode = MetalUpscalerMode.Spatial;
            scale = 0.4f;
        }
        else if (_metalFxRequested)
        {
            mode = MetalUpscalerMode.Temporal;
            // --upscaler metalfx without a scale means the balanced default; an explicit --render-scale wins.
            scale = host.WorldOptions.Post.Upscale.Scale is null ? 0.5f : host.WorldOptions.Post.Upscale.EffectiveScale;
        }
        else if (host.WorldOptions.Post.Upscale.Explicit)
            scale = host.WorldOptions.Post.Upscale.EffectiveScale;

        if (mode == MetalUpscalerMode.Temporal && _metalFx is null)
        {
            Console.WriteLine("metal     MetalFX temporal unavailable; using no upscaler");
            mode = MetalUpscalerMode.Disabled;
            scale = 1f;
        }
        if (mode == MetalUpscalerMode.Spatial && _metalFxSpatial is null)
        {
            Console.WriteLine("metal     MetalFX spatial unavailable; using " + (_metalFx is null ? "no upscaler" : "MetalFX temporal"));
            mode = _metalFx is null ? MetalUpscalerMode.Disabled : MetalUpscalerMode.Temporal;
            scale = mode == MetalUpscalerMode.Disabled ? 1f : scale;
        }
        if (mode == MetalUpscalerMode.Disabled) scale = 1f;
        // 0.33 is below what MetalFX temporal can run reliably on this device (it crashed before the first frame);
        // the lowest shipped MetalFX tier is 0.40.
        if (mode is MetalUpscalerMode.Temporal or MetalUpscalerMode.Spatial) scale = Math.Clamp(scale, 0.4f, 1f);
        else scale = Math.Clamp(scale, 0.33f, 1f);
        _ctx.RenderScale = scale;
        return mode;
    }

    /// <summary>
    /// The overlay painter and the loading screen, then the window brought forward with the first loading frame in it, in place of the splash, and
    /// taken into full screen.
    /// </summary>
    void ShowWindow()
    {
        _openSettingsForStill = Environment.GetEnvironmentVariable("MEITOU_METAL_SETTINGS") is "1" or "true";
        Console.WriteLine($"metal     upscaler {_upscaling.Mode.ToString().ToLowerInvariant()} at {_ctx.RenderScale:0.00}");
        // The text/quad painter, shared by the HUD and the debug panels. It is created even for a screenshot: the game's HUD is part of the picture.
        _overlay = DebugOverlay.TryCreate(_ctx);
        if (_overlay is not null) host.DebugMenu.Profiler = new FrameProfiler(new MetalStageTimer(_ctx), ProfilerMemory);
        _simProfile = new SimProfileWindow(host);
        CreateLoadingScreen();

        // Shown before the first loading frame (a still draws none): the layer of a window not shown yet gives no drawable, nor does it for the
        // first frame right after showing; the next one does (Observed 2026-11-12, Apple M6, macOS 27.2). The window's black background fills
        // that moment. It is on screen before it goes full screen: AppKit ignores the request for a hidden window, and animates the Space from
        // what it shows.
        _window.IsVisible = true;
        _display.Activate();
        host.Loader.LoadingFrame();
        EnterFullScreen();
        host.Splash?.Dispose();
    }

    /// <summary>
    /// The shared window setting: native macOS full screen (a Space of its own); --windowed keeps the window for one run.
    /// </summary>
    void EnterFullScreen()
    {
        if (!host.Config.FullScreen || host.WorldOptions.Windowed) return;
        ToggleFullScreen();
        AwaitFullScreen();
    }

    /// <summary>
    /// Loading frames until the window is in its Space: AppKit runs the animation only while the window's events are handled, and a load step
    /// holding the thread meanwhile left the Space showing the window's last picture. Not for a still, which draws no loading frames.
    /// </summary>
    void AwaitFullScreen()
    {
        if (host.WorldOptions.Screenshot is not null || host.Loader.Screen is null) return;
        var watch = Stopwatch.StartNew();
        while (_display.FullScreenTransitioning && host.Loader.LoadingFrame()) Thread.Sleep(5);
        Console.WriteLine($"window    full-screen transition over after {watch.ElapsedMilliseconds} ms");
    }

    /// <summary>
    /// The scene and the boot under the loading screen; the exit code when the run ends here (the window closed, the scene failed), else null.
    /// </summary>
    int? LoadWorld()
    {
        try
        {
            if (!ReadScene()) return 1;
            BootWorld();
            BootInterface();
            EndStartLoading();
            return null;
        }
        catch (LoadingHost.LoadingCancelledException)
        {
            Console.WriteLine("loading   cancelled: the window was closed");
            host.Loader.EndLoadingScreen();
            _ctx.Finish();
            return 0;
        }
    }

    /// <summary>
    /// The world's files from <see cref="_sceneRead"/> as the host's scene; false when they could not be read.
    /// </summary>
    bool ReadScene()
    {
        if (_sceneRead is null) return true;
        host.Loader.LoadingStep("scene");
        if (host.Loader.AwaitLoading(_sceneRead) is not { } loaded)
        {
            Console.Error.WriteLine("metal     the world could not be read");
            return false;
        }
        host.Scene = host.OwnedScene = loaded;
        return true;
    }

    /// <summary>
    /// The world's renderers, the simulation and its session, the start's squad and navmesh, and the characters.
    /// </summary>
    void BootWorld()
    {
        CreateWorldGpu();
        CreateGi();
        UnpackRenderers();
        ConfigureFoliage();
        KeepRenderers();

        BootWorldSession();
        StartPlayerSquad();
        LoadZonesAroundStart();
        host.CameraSync.ApplyCamera(host.Session.Camera.Current);
        host.CameraSync.SendFocus();
        host.CameraSync.SendView();
        host.Loader.LoadingStep("characters");
        CreateCharacters();

        // The squad tour and character flights (docs/viewer.md "Squad tour"). Metal has no cinema, so a held camera is
        // only the tour's; EndTour hands the view back to the rig as the Vulkan host does.
        _tour = new SquadTour();
    }

    /// <summary>
    /// The interface, the settings, the menus' actions and a --load save, then the view settled round the start's camera.
    /// </summary>
    void BootInterface()
    {
        // The game's HUD and panels. PlayerInterface is the interface's data/layout owner; ArrangeUi/BindUi and the UiPainter
        // work with the session the loop has. Only the panels' pointer/keyboard controls are wired here so far.
        host.Loader.LoadingStep("finishing");
        if (_overlay is not null) CreateInterface(_overlay);
        CreatePhotoMode();
        PlaceStartCamera();
        ApplyUserConfig();

        // The shared settings layout: Metal supplies the settings it can change live (window, upscaler, distances,
        // shadows, sky and the composite); the Interface/Controls/Advanced/Audio pages are the game's own.
        if (_overlay is not null && _hud is not null) CreateSettingsMenu(_hud);
        ConnectScreenActions();
        OpenStartSave();

        host.Loader.LoadingStep("view");
        SettleStart();
    }

    /// <summary>
    /// The start has loaded: no more loading frames, and the screen slides away over the world's first frames (Metal measures no warm-up).
    /// </summary>
    void EndStartLoading()
    {
        host.Loader.EndLoadingFrames();
        host.Transitions.BeginWarm();
    }

    /// <summary>
    /// Saves the settings, lets the queue finish and releases the interface, the world's renderers and the post chain.
    /// </summary>
    void Shutdown()
    {
        _bench.Finish(host.GameOptions.Benchmark is null ? _window.FramebufferSize : new Vector2D<int>(_ctx.SceneWidth, _ctx.SceneHeight));

        // Let the queue finish before the renderers release views, buffers and bindless entries; a quit during a
        // streaming upload otherwise freed resources the GPU was still reading and could fault on the way out.
        SaveSettings();
        host.Loader.Screen?.Dispose();
        host.Loader.Screen = null;
        _ctx.Finish();
        _hud?.DisposeUi();
        host.DebugMenu.Profiler?.Dispose();
        host.DebugMenu.Profiler = null;
        _profilerFace?.Dispose();
        _overlay?.Dispose();
        host.TitleScreen.DisposeTitleScene();   // its particles' buffers are this context's, released before it goes (as on Vulkan)
        // The shared world owns terrain (and its textures), sky, weather surfaces, particles, lamps, objects, foliage,
        // water, characters, interior masks, streamer and shadow. Metal's post chain and the picture target are local.
        host.Gpu?.Dispose();
        _postChain.Dispose();
        _composite.Dispose();
        _taa.Dispose();
        _metalFx?.Dispose();           // PostTaa owns it while selected; safe to dispose again after a preset switch
        _metalFxSpatial?.Dispose();
        double elapsed = _clock.Elapsed.TotalSeconds;
        Console.WriteLine($"metal     {_frames} frames in {elapsed:0.0} s: {_frames / Math.Max(elapsed, 1e-3):0} fps, " +
            $"camera {host.Camera.Target.X:0}, {host.Camera.Target.Z:0}, yaw {host.Camera.Yaw * 180 / MathF.PI:0}, " +
            $"pitch {host.Camera.Pitch * 180 / MathF.PI:0}, boom {host.Camera.Distance:0}");
    }

    #endregion

    #region World

    /// <summary>
    /// The world's renderers from the shared construction path.
    /// </summary>
    WorldGpu _worldGpu = null!;

    /// <summary>
    /// The sky.
    /// </summary>
    SkyRenderer _sky = null!;

    /// <summary>
    /// The weather surfaces.
    /// </summary>
    WorldWeather? _weather;

    /// <summary>
    /// The fog volumes.
    /// </summary>
    FogVolumes _fogVolumes = null!;

    /// <summary>
    /// The shadow pass.
    /// </summary>
    ShadowPass _shadow = null!;

    /// <summary>
    /// The terrain streamer.
    /// </summary>
    TerrainStreamer? _streamer;

    /// <summary>
    /// The buildings and props.
    /// </summary>
    WorldObjectRenderer? _objects;

    /// <summary>
    /// The foliage (null when MEITOU_METAL_FOLIAGE=0).
    /// </summary>
    FoliageRenderer? _foliage;

    /// <summary>
    /// The water (null when MEITOU_METAL_WATER=0).
    /// </summary>
    WaterRenderer? _water;

    /// <summary>
    /// The lamps.
    /// </summary>
    WorldLamps? _lamps;

    /// <summary>
    /// The simulation's CPU height grid, the one the shared renderer uses.
    /// </summary>
    Meitou.Data.World.GroundHeights _heights = null!;

    /// <summary>
    /// Where the camera starts: the focus, the new game's leader or the test mode's spot.
    /// </summary>
    Vector3 _startTarget;

    /// <summary>
    /// The characters (null without a database or with --no-population).
    /// </summary>
    CharacterRenderer? _characters;

    /// <summary>
    /// The world's renderers through the shared construction path, and the combat aftermath's.
    /// </summary>
    void CreateWorldGpu()
    {
        // The world's renderers through the shared construction path: terrain, textures, streamer, sky and weather,
        // particles, lamps, objects, foliage, faithful water, shadows and the memory guard, with a loading frame between the steps and while
        // the workers' files and bakes are awaited.
        // --crowd means simulated characters (SpawnCrowd) here too; the posed harness is only for a renderer test.
        host.Sandbox.Crowd = host.WorldOptions.Crowd;
        host.WorldOptions.Crowd = 0;
        bool terrainTexturesOff = Environment.GetEnvironmentVariable("MEITOU_METAL_NO_TERRAIN_TEXTURES") == "1";
        if (terrainTexturesOff) Console.WriteLine("metal     terrain textures disabled (MEITOU_METAL_NO_TERRAIN_TEXTURES=1)");
        bool metalParticles = Environment.GetEnvironmentVariable("MEITOU_METAL_NO_PARTICLES") != "1";
        // Upstream ground relief is on by default on Metal (validated with the 2026-10-24 run); the
        // experimental GPU cull, not the relief, caused the earlier progress timeouts.
        // MEITOU_METAL_GROUND_RELIEF=0 disables it for an A/B.
        bool metalGroundRelief = Environment.GetEnvironmentVariable("MEITOU_METAL_GROUND_RELIEF") is not ("0" or "false");
        GroundRelief.Enabled = metalGroundRelief;
        GroundRelief.ParallaxActive &= metalGroundRelief;   // keeps --faithful parallax
        Console.WriteLine(metalGroundRelief
            ? "metal     ground relief on (MEITOU_METAL_GROUND_RELIEF=0 disables it)"
            : "metal     ground relief off (MEITOU_METAL_GROUND_RELIEF=0)");
        _worldGpu = WorldFrame.CreateGpu(_ctx, host.Install, host.Scene, host.Assets, host.WorldOptions, interactive: true,
            step: host.Loader.LoadingStep, wait: host.Loader.AwaitLoading,
            terrainTextures: !terrainTexturesOff, particlesEnabled: metalParticles, objectLoadBudget: 0,
            vramSample: _guardEnabled ? () => ((ulong)_ctx.Device.CurrentAllocatedSize, _memoryBudget) : null);
        _worldGpu.PostChain = _postChain;
        host.Gpu = _worldGpu;
        if (metalParticles && !host.WorldOptions.NoParticles)
            host.TitleScreen.TitleParticleFactory = () => ParticleRenderer.Create(_ctx, host.Assets, _worldGpu.Particles?.Library);
        // The combat aftermath's renderers and store exist before a loaded save's decals are read and before the first frame.
        host.BloodDecals.SetUpBlood(_ctx);
        host.Trails.SetUpTrails(_ctx);
    }

    /// <summary>
    /// The native probe GI, unless <c>--no-gi</c>, on a GPU that traces rays in hardware (<see cref="MetalContext.HasRayQuery"/>: M3 and later).
    /// </summary>
    void CreateGi()
    {
        if (!host.WorldOptions.Gi) return;

        if (!_ctx.HasRayQuery)
        {
            Console.WriteLine("gi        metal off: the GPU has no hardware ray tracing (Apple9 family, M3 and later)");
            return;
        }

        var probes = new MetalProbeGi(_ctx) { Enabled = host.WorldOptions.GiProbes, InteriorEnabled = host.WorldOptions.InteriorGi };
        _worldGpu.ProbeGi = probes;
        _postChain.Probes = probes;
        Console.WriteLine($"gi        {_worldGpu.ProbeGi.Describe()}");
    }

    /// <summary>
    /// The renderers the loop and the settings use, with the diagnostic opt-outs applied.
    /// </summary>
    void UnpackRenderers()
    {
        _memoryGuard = _worldGpu.Guard;
        _sky = _worldGpu.Sky;
        _weather = _worldGpu.Weather;
        _fogVolumes = _worldGpu.FogVolumes!;
        _shadow = _worldGpu.Shadow!;
        _streamer = _worldGpu.Streamer;
        _objects = _worldGpu.Objects;
        _foliage = _worldGpu.Foliage;
        _water = _worldGpu.Water;
        _lamps = _worldGpu.Lamps;
        // The diagnostic opt-outs keep their old meaning now that the shared path owns construction.
        if (!_metalFoliage)
        {
            _foliage?.Dispose();
            _worldGpu.Foliage = null;
            _foliage = null;
        }
        if (!_metalWater)
        {
            _water?.Dispose();
            _worldGpu.Water = null;
            _water = null;
        }
        if (!_metalShadows) _shadow.Enabled = false;
        if (!_metalCloudShadows) _sky.CloudShadows = false;
        if (!_metalImpostors) _foliage?.DisableImpostors();
    }

    /// <summary>
    /// The foliage's still sway, its grass and mesh switches and its cull.
    /// </summary>
    void ConfigureFoliage()
    {
        if (_foliage is not null)
        {
            _foliage.SwaySeconds = 0;   // a still picture: the grass holds still, so it repeats
            _foliage.DrawGrass = Environment.GetEnvironmentVariable("MEITOU_METAL_NO_GRASS") != "1";
            _foliage.DrawMeshes = Environment.GetEnvironmentVariable("MEITOU_METAL_NO_FOLIAGE_MESHES") != "1";
            // The GPU cull is the default; the CPU cull is the reference path and the A/B diagnostic (MEITOU_METAL_GPU_CULL=0 or
            // MEITOU_METAL_CPU_CULL=1, see MetalGpuCull).
            _foliage.GpuCull = MetalGpuCull.Enabled;
            Console.WriteLine(_foliage.GpuCull
                ? "metal     foliage GPU cull"
                : "metal     foliage CPU cull (MEITOU_METAL_GPU_CULL=0 or MEITOU_METAL_CPU_CULL=1)");
        }
    }

    /// <summary>
    /// The buildings' interior masks, and the renderers kept as the host's own.
    /// </summary>
    void KeepRenderers()
    {
        // The buildings' interior masks (docs/render-interior-cut.md): the depth range the terrain, foliage and map features are cut by
        // while a viewed building is open. The renderer is backend-neutral; Metal draws it into its own target before the scene.
        InteriorMaskRenderer? interiorMask = _objects is null ? null : new InteriorMaskRenderer(_ctx, _objects);
        _worldGpu.InteriorMask = interiorMask;
        host.KeepMetalRenderers(_weather, _lamps, _objects, _foliage);
    }

    /// <summary>
    /// The simulation on the renderer's height grid, the camera and the world session.
    /// </summary>
    void BootWorldSession()
    {
        // The simulation's side, using the same CPU height grid as the shared renderer.
        _heights = new Meitou.Data.World.GroundHeights(host.Scene.Window, host.Scene.Coarse, host.Scene.CoarseSize, WorldFrame.CoarseStep,
            Meitou.Data.World.TerrainEditLayer.Shared);
        host.KeepMetalGround(_heights.HeightAt);

        // On a worker (it makes no GPU resource), the loading screen drawn meanwhile.
        var heights = _heights;
        host.Loader.LoadingStep("people");
        var (walkability, systems, constants) = host.Loader.AwaitLoading(Task.Run(() => host.BootHost.BootSimulation(heights, interactive: true)));

        host.Loader.LoadingStep("world");
        (host.Camera, host.Render) = WorldFrame.Setup(host.Scene, host.WorldOptions);
        // Terrain shader A/B: the no-normal program is a compile-time variant, so the option must be fixed before the first draw.
        if (Environment.GetEnvironmentVariable("MEITOU_TERRAIN_NO_NORMAL") is "1" or "true")
        {
            host.Render.NormalMaps = false;
            Console.WriteLine("metal     terrain normal maps off (MEITOU_TERRAIN_NO_NORMAL=1)");
        }
        host.Session = new WorldSession(host.Scene.Focus, (host.Scene.X0, host.Scene.Z0, host.Scene.X1, host.Scene.Z1), _heights.HeightAt,
            host.WorldOptions.Hour, host.Config.TickRate,
            clock: GameBoot.GameClockFor(
                constants ??= host.Scene.Database is { } clockDb ? Meitou.Data.Gameplay.GameConstants.FromDatabase(clockDb) : null,
                host.WorldOptions.Hour, host.WorldOptions.Day ?? GameClock.DefaultStartDay),
            simulation: host.Duel.WorldSettings = new Meitou.Simulation.WorldSettings
            {
                Seed = host.GameOptions.Seed,
                Threads = Math.Max(1, host.Config.SimThreads ?? Math.Clamp(Environment.ProcessorCount / 2, 1, 8)),
                FarTickPeriod = GameBoot.FarTickPeriod,
            },
            systems: systems, walkability: walkability);
        if (host.RagdollGeometry is not null) host.RagdollGeometry.InsideCutInterior = p => host.Session.World.Sight.InsideCutRoom(p);
        host.Session.World.BenchFacingFix = host.Config.FixBenchFacing;
        host.Session.World.SeatBedFix = host.Config.FixSeatBeds;
        host.Session.World.WokenCarryFix = host.Config.FixWokenCarry;
        host.Session.World.PrisonPoseFix = host.Config.FixPrisonPose;
        host.Session.World.CagedAnimalFix = host.Config.FixCagedAnimals;
        host.Session.World.BagSearchFix = host.Config.FixBagSearch;
        host.Session.World.PickUpTheftFix = host.Config.FixPickUpTheft;
        host.Session.World.MissingMaterialsFix = host.Config.FixMissingMaterials;
        host.Session.World.FetchAllFix = host.Config.FixFetchAll;
        host.Session.World.KeepMaterialsFix = host.Config.FixKeepMaterials;
        host.Session.World.CoveredUpgradeFix = host.Config.FixCoveredUpgrade;
        host.Session.World.FreedSlaveFix = host.Config.FixFreedSlaves;
        host.Session.World.SleepersStayFix = host.Config.FixSleepersStay;
        host.Session.World.ResearchOrderFix = host.Config.FixResearchOrder;
        host.Session.World.AnimalStayCloseFix = host.Config.FixAnimalStayClose;
        host.Session.World.TalkOverStarterFix = host.Config.FixTalkOverStarter;
        host.Session.World.HungerFloorFix = host.Config.FixHungerFloor;
        host.Session.World.CounterTalk = host.Config.CounterTalk;
        host.Session.World.AnimalsEatLimbs = host.Config.AnimalsEatLimbs;
        host.Session.World.TakeIntoBackpack = host.Config.TakeIntoBackpack;
        host.Session.World.DropFromLoot = host.Config.DropFromLoot;
        host.Session.World.ActionLog = host.ActionLogs.Log;
        host.BootHost.FollowTerrainGround();
        host.Session.Simulation.SetFastSpeeds(host.Config.FastSpeed, host.Config.FastestSpeed);
        host.Render.Grid = host.Sandbox.IsSandbox;
        host.Session.Camera.Place(new Vector2((float)(host.WorldOptions.X ?? host.Scene.Focus.X), (float)(host.WorldOptions.Z ?? host.Scene.Focus.Z)),
            (float)(host.WorldOptions.Yaw ?? 30) * MathF.PI / 180,
            (float)(host.WorldOptions.Pitch ?? Meitou.Data.World.KenshiCamera.InitialPitchDegrees) * MathF.PI / 180,
            (float)(host.WorldOptions.Distance ?? Meitou.Data.World.KenshiCamera.InitialDistance));
        _startTarget = host.Session.Camera.Current.Target;
    }

    /// <summary>
    /// The saved key bindings, then the new game's squad.
    /// </summary>
    void StartPlayerSquad()
    {
        // The saved key bindings feed the same settings dialog and camera/order input as Vulkan.
        GameBoot.UseSavedBindings(host.Session.Bindings, host.Install, host.Config, host.Modding.KeyActions);
        // The game's new-game shortcut: the player's squad in the simulation, which the world draw list then shows.
        if (start is not null && host.Population is not null)
        {
            try
            {
                host.PlayerSquad = host.Population.StartPlayer(host.Session.World, start);
                host.Session.World.TellReady(new Simulation.WorldStart(Simulation.WorldStartKind.NewGame));
                var lead = host.Session.World.Characters.Previous[host.PlayerSquad.Leader.Slot].Position;
                _startTarget = lead;
                Console.WriteLine($"metal     player squad: {host.PlayerSquad.Members.Count} characters, leader at {lead.X:0}, {lead.Z:0}");
                // --new-game is a shortcut past the menus: the rolled characters are kept (the menu's New game opens the editor);
                // a still keeps creation open for the showcase's editor pictures.
                if (host.WorldOptions.Screenshot is null)
                    host.Session.World.Commands.Enqueue(new Meitou.Simulation.Editing.FinishCreation { Tick = host.Session.World.Tick });
            }
            catch (InvalidOperationException e)
            {
                Console.WriteLine($"metal     player squad skipped: {e.Message}");
            }
        }
    }

    /// <summary>
    /// The navmesh zones round the start, loaded before the first frame.
    /// </summary>
    void LoadZonesAroundStart()
    {
        // The population's zones: the background towns activate the zones round the player, and a walker's path may cross one
        // that has to be built first. The interactive loop keeps this table current (UpdateNav), as the Vulkan host does.
        if (host.Nav is not null && host.Population is not null)
        {
            host.Population.ZoneGate = zone => host.Nav.Walkability.World.Contains(zone);
            if (host.StartSave is not null && _overlay is not null) return;   // OpenStartSave seeds the save's runtime buildings before loading zones

            var around = host.PlayerSquad is not null
                ? host.Session.World.Characters.Previous[host.PlayerSquad.Leader.Slot].Position
                : host.Session.Focus;
            var zones = Meitou.Simulation.Population.ZoneActivation.ZonesAround(around, 0);
            var watch = Stopwatch.StartNew();
            host.Loader.LoadingStep("navmesh");
            host.Loader.AwaitLoading(Task.WhenAll(zones.Select(z => (Task)host.Nav.LoadZone(z))));
            foreach (var z in zones) host.NavStreamer.NavZones[z] = Stopwatch.GetTimestamp();
            Console.WriteLine($"metal     navmesh {zones.Count} zone(s) round the start ready in {watch.ElapsedMilliseconds} ms");
        }
    }

    /// <summary>
    /// The character renderer: the --crowd harness the shared path made, else one fed by the simulation's draw list.
    /// </summary>
    void CreateCharacters()
    {
        // Characters: WorldFrame.CreateGpu already made the `--crowd` harness; otherwise the live loop supplies the
        // simulation's snapshot list. The player interface is not booted here, so the source has no editor previews.
        _characters = _worldGpu.Characters;
        if (_characters is not null) Console.WriteLine($"metal     crowd ready ({_characters.Assets} appearances)");
        else if (host.Scene.Database is { } characterDb && !host.GameOptions.NoPopulation)
        {
            _characters = new CharacterRenderer(_ctx, host.Install, characterDb, host.Assets, host.CharacterRigs)
            {
                DrawDistance = GameplaySettings.NpcRange(host.Install),
                Source = host.Characters.FillWorldDrawList, SettleFirst = true, GeneratedLod = host.WorldOptions.CharacterLod,
                SkinShading = host.WorldOptions.SkinShading, SkinRaces = host.Config.SkinRaces, EnhancedIcons = host.WorldOptions.MeitouIcons,
                PoseClock = () => host.RealTime.Elapsed.TotalSeconds,
            };
            _worldGpu.Characters = _characters;
            Console.WriteLine("metal     characters ready (population draw list)");
        }
        host.KeepMetalCharacters(_characters);
        if (_characters is not null)
        {
            _characters.Guard = _memoryGuard;
            _characters.InteriorObjects = _objects;
        }
    }

    /// <summary>
    /// The content test modes, then the camera at the start and the new game's follow.
    /// </summary>
    void PlaceStartCamera()
    {
        // The content test modes, in the Vulkan boot's order: a sandbox on the flat floor, the duel on its measured
        // spot, then a simulated crowd round the start. The duel restarts a world, so it needs the HUD's player state.
        if (host.Sandbox.IsSandbox && host.Population is not null) _startTarget = host.Sandbox.SandboxSpawn();
        else if (host.Duel.IsDuel && host.Population is not null)
        {
            if (_hud is not null) _startTarget = host.Duel.DuelStart();
            else Console.Error.WriteLine("duel      skipped: the Metal host has no interface/player state");
        }
        if (!host.Sandbox.IsSandbox && host.Sandbox.Crowd > 0 && host.Population is not null) host.Sandbox.SpawnCrowd(_startTarget, host.Sandbox.Crowd);
        var startRig = host.Session.Camera;
        startRig.Place(new Vector2(_startTarget.X, _startTarget.Z), (host.WorldOptions.Yaw ?? 30) * MathF.PI / 180,
            (host.WorldOptions.Pitch ?? Meitou.Data.World.KenshiCamera.InitialPitchDegrees) * MathF.PI / 180,
            host.WorldOptions.Distance ?? Meitou.Data.World.KenshiCamera.InitialDistance);
        host.CameraSync.SendFocus();
        host.CameraSync.ApplyCamera(host.Session.Camera.Current);
        host.CameraSync.SendView();
        // --new-game is a shortcut past the creation editor; the same follow the editor's close gives a menu New Game.
        if (_hud is not null && start is not null && host.StartSave is null && host.WorldOptions.Screenshot is null
                && host.PlayerSquad is { Leader.IsNone: false } squad)
            _hud.Follow = squad.Leader;
    }

    /// <summary>
    /// The camera rotation slider changes the same StrategyCamera settings the Vulkan host changes.
    /// </summary>
    void ApplyCameraRotateSpeed(float speed) => host.Session.Camera.Settings.RotateSpeedX = host.Session.Camera.Settings.RotateSpeedY =
        Math.Clamp(speed, UserConfig.MinCameraRotateSpeed, UserConfig.MaxCameraRotateSpeed);

    /// <summary>
    /// The saved camera, input, marker and tutorial settings.
    /// </summary>
    void ApplyUserConfig()
    {
        ApplyCameraRotateSpeed(host.Config.CameraRotateSpeed);
        host.Config.EdgeScroll ??= Meitou.Game.Audio.AudioSystem.Setting(host.Install, "Edge scrolling", 1) != 0;
        host.Config.Tutorials ??= Meitou.Game.Audio.AudioSystem.Setting(host.Install, "tutorials", 1) != 0;
        host.Config.SeedCamera(host.Install);
        host.Config.ApplyCamera(host.Session.Camera.Settings);
        KeyMap.SwapButtons = host.Config.SwapMouseButtons == true;
        _hud?.FontSize = host.Config.FontSize ?? Meitou.Data.Ui.KenshiFontSize.DefaultSetting;
        _hud?.InterfaceScale = Math.Clamp(host.Config.InterfaceScale, UserConfig.MinInterfaceScale, UserConfig.MaxInterfaceScale);
        host.Config.MovementMarker ??= Meitou.Game.Audio.AudioSystem.Setting(host.Install, "Movement marker", 1) != 0;
        host.Config.RotationMarker ??= Meitou.Game.Audio.AudioSystem.Setting(host.Install, "Rotation marker", 1) != 0;
        if (_hud is not null) (_hud.MovementMarker, _hud.RotationMarker) = (host.Config.MovementMarker == true, host.Config.RotationMarker == true);
        host.Saves.Tutorials ??= new TutorialManager(Path.Combine(Directory.GetCurrentDirectory(), TutorialManager.FileName));
        host.Saves.Tutorials.Enabled = host.Config.Tutorials == true;
        _hud?.TutorialWindow.ConfigureTutorials(host.Saves.Tutorials);
    }

    /// <summary>
    /// The title camera, the terrain settled round it and a still's --fly-to walked through the windows on the way.
    /// </summary>
    void SettleStart()
    {
        // Put the title's camera and staging up before the streamers settle, so the menu's first frame is already the staged view.
        if (_hud is not null) host.TitleScreen.ApplyTitleCamera();
        // The streamer settles the fine heights and biome maps round the camera before the first frame draws (the still's camera does not move).
        _streamer?.Settle(host.Camera.Eye);
        if (_streamer is { } settled) Console.WriteLine($"metal     {settled.Describe()}");
        // --fly-to with a still: walk the camera through the intervening windows before the picture, so the map-window
        // recenter/upload path is exercised without needing an interactive flight.
        if (host.WorldOptions.Screenshot is not null && host.WorldOptions.FlyToX is { } flyX && host.WorldOptions.FlyToZ is { } flyZ)
        {
            var start = host.Session.Camera.Current.Target;
            const int steps = 6;
            for (int i = 1; i <= steps; i++)
            {
                double t = i / (double)steps;
                float x = (float)(start.X + (flyX - start.X) * t), z = (float)(start.Z + (flyZ - start.Z) * t);
                var view = host.Session.Camera.Current;
                host.Session.Camera.Place(new Vector2(x, z), view.Yaw, view.Pitch, view.Distance);
                host.CameraSync.ApplyCamera(host.Session.Camera.Current);
                _streamer?.Settle(host.Camera.Eye);
                Console.WriteLine($"metal     fly-to {i}/{steps}: {x:0}, {z:0}");
            }
            if (_streamer is { } flown) Console.WriteLine($"metal     fly-to settled: {flown.Describe()}");
        }
    }

    #endregion

    #region Squad tour

    /// <summary>
    /// The squad tour and the character flights.
    /// </summary>
    SquadTour _tour = null!;

    /// <summary>
    /// The tour holds the camera.
    /// </summary>
    bool _tourHolds;

    /// <summary>
    /// The camera follows the tour's character when it ends.
    /// </summary>
    bool _tourFollows;

    /// <summary>
    /// Where a character is drawn (null when it is not in the snapshot).
    /// </summary>
    Vector3? TourPosition(CharacterId id) =>
        host.Session.CurrentSnapshot.Characters.FirstOrDefault(c => c.Id == id) is { } c ? host.Characters.TrackedPosition(c) : null;

    /// <summary>
    /// Stops the tour and hands the view back to the rig.
    /// </summary>
    void EndTour()
    {
        _tour.Stop();
        _tourHolds = false;
        host.Session.Camera.TakeOver(new CameraState(host.Camera.Eye, host.Camera.Forward, Vector3.UnitY, host.Camera.Target, host.Camera.Yaw,
            host.Camera.Pitch, host.Camera.Distance, true), strategy: true);
        if (_tourFollows && _tour.Current is { } id) host.Player.Follow = id;
    }

    #endregion

    #region Photo mode

    /// <summary>
    /// Photo mode (docs/viewer.md "Photo mode"): while it is on it owns the camera, the interface's visibility and the pause (null without the
    /// interface).
    /// </summary>
    PhotoMode? _photo;

    /// <summary>
    /// Makes the mode the keys, the control channel and the frame reach through <see cref="GameHost.Photo"/>.
    /// </summary>
    void CreatePhotoMode()
    {
        if (_hud is null) return;

        _photo = host.Photo = new PhotoMode(host) { Allowed = PhotoAllowed };
    }

    /// <summary>
    /// Photo mode starts only over a running game scene: not the title, a loading cover, a duel or a squad tour.
    /// </summary>
    bool PhotoAllowed() => !host.Transitions.Covered && !host.TitleScreen.TitleVisible && !host.Duel.IsDuel && host.Transitions.SkyArrival is null
        && !host.GameOptions.NoPopulation && !_tour.Active && !_tourHolds;

    /// <summary>
    /// A key that goes down with modifiers held as a code mod's chord (<see cref="InputBindings.TakeChord"/>, docs/modding.md "Key actions"): it
    /// reaches that key action only, before photo mode, the interface and the game's bindings. Not while a text field has the keys, over the
    /// title, in photo mode, or for the view's own keys (F7, F8, F11, F12, Print Screen).
    /// </summary>
    bool ChordKey(SilkKey key, bool ctrl)
    {
        if (_hud is null || _hud.UiEditing || _hud.TitleOpen || _photo?.Active == true) return false;
        if (key is SilkKey.F7 or SilkKey.F8 or SilkKey.F11 or SilkKey.F12 or SilkKey.PrintScreen || KeyMap.Map(key) is not { } mapped) return false;
        if (!host.Session.Bindings.TakeChord(mapped, InputBindings.Modifiers(ctrl, _shiftDown, Alt()))) return false;

        host.Session.Input.SetKey(mapped, true);
        return true;
    }

    /// <summary>
    /// A key while photo mode is on or starts it (see <see cref="PhotoMode.KeyDown"/>); not while a text field has the keyboard, not in the terrain
    /// sandbox (P is its patrol key) or with a window open over the game (true: taken).
    /// </summary>
    bool PhotoKey(SilkKey key)
    {
        if (_photo is null || _hud is null || _hud.UiEditing || host.GameOptions.NoPopulation) return false;
        if (ModalKeyOf(key) is not { } mapped) return _photo.Active;
        if (!_photo.Active && (host.Sandbox.IsSandbox || _hud.ModalOpen)) return false;

        return _photo.KeyDown(mapped, key == SilkKey.Escape);
    }

    /// <summary>
    /// Photo mode's press: the panel takes the left button (the right one steps a choice back), a left click on the picture sets the focus point; no
    /// click reaches the world (no selecting, no orders), the camera sees the other buttons.
    /// </summary>
    void PhotoPointerDown(PhotoMode photo, EngineButton button, Vector2 at)
    {
        if (button == EngineButton.Left && photo.Panel.MouseDown(at)) return;
        if (photo.Panel.Contains(at))
        {
            if (button == EngineButton.Right) photo.Panel.MouseDown(at, back: true);   // a choice steps back
            return;
        }

        if (button != EngineButton.Left)
        {
            host.Session.Input.SetMouseButton(button, true);
            return;
        }

        // A click on the picture is where the lens focuses.
        var pixels = _window.FramebufferSize;
        var (width, height) = _upscaling.UiSize(pixels.X, pixels.Y);
        photo.FocusAt(new Vector2(at.X / Math.Max(width, 1), at.Y / Math.Max(height, 1)));
    }

    /// <summary>
    /// The mode's frame bars, grid, panel and message over the finished picture; a saved picture keeps the bars alone (true: something was written).
    /// </summary>
    bool DrawPhotoMode(DebugOverlay overlay, DebugOverlay.OverlayPass overlayPass, Vector2D<int> size, bool feedbackShot)
    {
        if (_photo is not { Active: true } || host.Transitions.Covered) return false;

        _photo.Panel.Draw(overlay, size.X, size.Y, _shotFrame || feedbackShot, overlayPass);
        return true;
    }

    #endregion

    #region Interface

    /// <summary>
    /// The game's HUD and panels (null without an overlay).
    /// </summary>
    PlayerInterface? _hud;

    /// <summary>
    /// The hover outlines.
    /// </summary>
    HoverOutlineRenderer? _hoverOutline;

    /// <summary>
    /// The move-order marker.
    /// </summary>
    MarkerRenderer? _moveMarker;

    /// <summary>
    /// The navmesh overlay.
    /// </summary>
    NavmeshOverlayRenderer? _navOverlay;

    /// <summary>
    /// The menu's Exit asked to quit.
    /// </summary>
    bool _quit;

    /// <summary>
    /// The HUD and its panels, their flights, picks and markers.
    /// </summary>
    void CreateInterface(DebugOverlay overlay)
    {
        _hud = new PlayerInterface(host.Session, _heights.HeightAt, host.Characters.DrawnPosition)
        {
            SpeedUnit = host.Config.SpeedUnit,
            Floaters = host.Config.Floaters,
            GreyUnavailableVerbs = host.Config.GreyUnavailableVerbs,
            FixLockpickLabel = host.Config.FixLockpickLabel,
            FixDyingLabel = host.Config.FixDyingLabel,
            FormationDrag = host.Config.FormationDrag,
            SquadFormations = host.Config.SquadFormations,
            FixBuildingWindowClear = host.Config.FixBuildingWindowClear,
            FixReplaceTargetWindow = host.Config.FixReplaceTargetWindow,
            FeedbackButtonInPlay = host.Config.FeedbackButton,
        };
        _hud.MemoryWarning.GuardActive = () => _memoryGuard?.Active == true;
        _hud.MemoryWarning.Enabled = host.Config.MemoryWarning;
        host.Player = _hud;
        _hud.LoadUi(host.GameOptions.UiMode ?? host.Config.UiMode, host.Assets.Find);
        _hud.MeitouMainMenu = host.GameOptions.MeitouMainMenu ?? host.Config.MeitouMainMenu;
        _hud.CreateUiPainter(overlay, host.Assets.Find);
        host.InterfaceServices.Configure(_hud);
        if (host.Sandbox.IsSandbox)
            _hud.ReservedKeys.UnionWith([Meitou.Game.Host.Input.Key.Z, Meitou.Game.Host.Input.Key.X, Meitou.Game.Host.Input.Key.C,
                Meitou.Game.Host.Input.Key.Y, Meitou.Game.Host.Input.Key.P, Meitou.Game.Host.Input.Key.G]);
        ConnectFlights(_hud);
        ConnectInterface(_hud);
        CreateMarkers(_hud);
    }

    /// <summary>
    /// The character flights a double click starts and the third press ends.
    /// </summary>
    void ConnectFlights(PlayerInterface hud)
    {
        // A double click on a far squad member flies there (Advanced settings "Character flights"); the third press
        // ends the flight on that member. With the setting off PlayerInterface centres on them instead.
        hud.FlyTo = id =>
        {
            if (!host.Config.CharacterFlights || host.Duel.IsDuel || host.Session.Camera.IsFree || TourPosition(id) is not { } at) return false;
            if (new Vector2(at.X - host.Camera.Target.X, at.Z - host.Camera.Target.Z).Length() <= UserConfig.FlightDistance) return false;
            hud.Follow = null;
            _tour.HopSeconds = host.Config.CharacterFlightSeconds;
            _tour.Fly(host.Camera, id, TourPosition);
            (_tourHolds, _tourFollows) = (true, true);
            return true;
        };
        hud.SkipFlight = id =>
        {
            if (!_tour.Active || !_tourFollows || _tour.Current != id) return;
            _tour.Finish(host.Camera, TourPosition);
            EndTour();
        };
    }

    /// <summary>
    /// The portraits, the item icons, the frontend and the picks the interface asks the host for.
    /// </summary>
    void ConnectInterface(PlayerInterface hud)
    {
        if (_characters is not null)
        {
            // The HUD now owns the editor previews and portraits: use the same draw list as Vulkan instead of the
            // interface-less list, or the editor stage never shows a race, gender or slider change.
            _characters.Source = host.Characters.FillDrawList;
            var (atlas, sampled) = _characters.PortraitAtlas;
            hud.SetUiTexture(PortraitBar.PortraitTexture, atlas, sampled);
        }
        host.ItemIconFiles.ConnectItemIcons();
        hud.Frontend.ConfigureFrontend(host.Scene.Database,
            () => SaveCatalog.Scan(QuickSave.DefaultRoot, [host.Install.SaveDirectory, .. host.Install.UserSaveDirectories]),
            host.Assets.Find("credits.txt") is { } creditsFile ? File.ReadAllText(creditsFile) : "",
            () => host.Config.ContinueFolder(host.Install));
        // The picks the interface asks the host for: the drawn character meshes, the buildings' floors and their closed shells.
        hud.Picking.MeshHit = (id, origin, direction) => _characters?.RayHit(host.Characters.DrawKey(id), origin, direction);
        hud.Floor = (() => host.Interiors.ViewedFloorValue, host.Interiors.StepFloor);
        hud.Picking.BuildingMoveHit = (origin, direction, distance) => _objects?.MoveHit(origin, direction, host.Interiors.ViewedFloorValue, distance);
        hud.Picking.CutGroundReach = (origin, direction, ground) => _objects?.CutGroundReach(origin, direction, ground);
        hud.Picking.SurfaceMoveHit = host.Interiors.SurfaceMoveHit;
        hud.Picking.InteriorFaceHit = (origin, direction, distance) => _objects?.FaceHit(origin, direction, host.Interiors.ViewedFloorValue, distance);
        hud.Picking.HasRooms = key => _objects?.InteriorFor(key) is not null;
        hud.Picking.SurfaceBelow = host.Interiors.SurfaceBelow;
        hud.Picking.ClosedBuildingHit = (origin, direction, distance, drawn) => _objects?.ClosedBuildingHit(origin, direction, distance, drawn);
        hud.StealthView.HiddenInWorld = host.Interiors.HiddenIndoors.Contains;
        hud.StealthView.DrawnHead = id => _characters?.BonePosition(host.Characters.DrawKey(id), "Bip01 Head");
        hud.Picking.ShownInteriorHit = (origin, direction, distance) => _objects?.ShownInteriorHit(origin, direction, distance);
        hud.Furniture.AboveViewedFloor = host.Interiors.AboveViewedFloor;
        hud.Furniture.FloorAboveViewed = host.Interiors.FloorAboveViewed;
        hud.Furniture.FloorHidden = host.Interiors.FloorHidden;
        hud.GroundItemPicks.GroundItemShape = host.GroundItemSync.GroundShape;
        hud.GroundItemPicks.GroundItemHidden = host.GroundItemSync.HiddenGround.Contains;
        hud.Furniture.DoorShape = (record, door) => host.Nav?.Walkability.DoorGeometry?.Shape(record, door) ?? [];
    }

    /// <summary>
    /// The hover outlines, the move marker and the navmesh overlay, drawn by the shared frame after the post chain.
    /// </summary>
    void CreateMarkers(PlayerInterface hud)
    {
        _hoverOutline = new HoverOutlineRenderer(_ctx);
        _moveMarker = MarkerRenderer.Create(_ctx, host.Assets.Find);
        hud.Markers = _moveMarker;
        _navOverlay = new NavmeshOverlayRenderer(_ctx);
        host.DebugOverlays.NavOverlayRenderer = _navOverlay;
        // The shared frame draw owns the overlays after the post chain now.
        _worldGpu.Markers = _moveMarker;
        _worldGpu.NavmeshOverlay = _navOverlay;
        _worldGpu.InspectorOverlay = new NavmeshOverlayRenderer(_ctx);   // the pick & collision inspector's hulls (F10 > Tools)
        _worldGpu.TownRangeOverlay = new NavmeshOverlayRenderer(_ctx);   // the outposts' build limit rings in build mode
        _worldGpu.HoverOutline = _hoverOutline;
        Console.WriteLine($"metal     HUD ready ({hud.UiMode})");
    }

    /// <summary>
    /// The Kenshi loading screen, drawn while the start loads (not for a still) and between scenes.
    /// </summary>
    void CreateLoadingScreen()
    {
        // The loading screen is backend-neutral: the same Kenshi layout, picture and tips the Vulkan host draws.
        if (_overlay is null) return;
        try
        {
            host.Loader.Screen = LoadingScreen.Create(_overlay, host.Assets.Find, host.Install.DataDirectory,
                (host.GameOptions.UiMode ?? host.Config.UiMode) == Meitou.Data.Ui.UiMode.Faithful, host.Loader.Pictures,
                host.Config.ShowsLoadingPicture);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"loading   the loading screen did not load: {e.Message}");
            return;
        }
        if (host.WorldOptions.Screenshot is null) host.Loader.BeginLoadingFrames(new MetalLoadingCanvas(_ctx, _window, _overlay));
    }

    /// <summary>
    /// The menus' save, load, import, new game, feedback, options and exit, and the title when nothing chose the world.
    /// </summary>
    void ConnectScreenActions()
    {
        // The title opens unless a start, a save or a picture chose the world; --title-preview opens it for a still.
        bool showTitle = _hud is not null && (host.GameOptions.TitlePreview || host.WorldOptions.Screenshot is null && start is null
            && host.StartSave is null && !host.Sandbox.IsSandbox && !host.Duel.IsDuel && !host.GameOptions.NoPopulation);
        if (_hud is not null)
        {
            _hud.ScreenAction += e =>
            {
                if (e.Action == "save") host.Saves.SaveRequestedFolder = SaveCatalog.Folder(QuickSave.DefaultRoot, e.Text);
                else if (e.Action == "load") host.Saves.LoadRequested = (e.Text, _hud.Frontend.LoadResetsSquads(e));
                else if (e.Action == "import") host.Saves.ImportRequested = (e.Text, _hud.Frontend.ImportFlags);
                else if (e.Action == "new-game") host.NewGame.NewGameRequested = e.Text;
                else if (e.Action.StartsWith("feedback-", StringComparison.Ordinal)) host.FeedbackCapture.FeedbackAction(e);
                else if (e.Action == "main-menu") host.NewGame.MainMenuRequested = true;
                else if (e.Widget == "OptionsButton" && _settings is not null) _settings.Visible = true;
                else if (e.Widget == "ExitGameButton" || e.Action == "exit") _quit = true;
            };
            if (showTitle) _hud.Frontend.ShowTitle();
        }
    }

    /// <summary>
    /// A --load save swapped in before the first frame.
    /// </summary>
    void OpenStartSave()
    {
        // --load starts in the save: the same swap the menu's load uses, with the world already read around its camera.
        if (_hud is not null && host.StartSave is { } startSave)
        {
            host.Saves.ReadingFolder = host.GameOptions.Load ?? "";
            try
            {
                // Seed the save's runtime buildings, player towns, ruins, bought houses and terrain patches before loading the mesh round the player
                // so the initial load hits the on-disk cache with the final hash and seats characters on the real mesh.
                var read = Task.FromResult(startSave);
                GameSaves.NavRollback? rollback = null;
                Task initialNav = host.PopData is not null
                    ? host.Saves.PrepareSaveNavmesh(read, host.PopData, GameSaves.FirstPlayerPosition(startSave), out rollback)
                    : host.Saves.NavmeshOfPlayer(read);
                host.Loader.AwaitLoading(initialNav);

                var navmesh = host.Saves.SwapInSave(read, interactive: true, out string summary, rollback: rollback);
                host.Loader.AwaitLoading(navmesh);
                host.Transitions.SettleNewWorld();
                _hud.FollowSelected();
                host.Saves.FinishLoadNotice(summary);
                host.CameraSync.ApplyCamera(host.Session.Camera.Current);
            }
            catch (SceneTransitions.SceneLoadFailed e)
            {
                Console.Error.WriteLine($"load      {e.Message}");
                _hud.Notice(e.Message, true);
            }
        }
    }

    #endregion

    #region Settings

    /// <summary>
    /// The settings Metal can change live (null without the HUD).
    /// </summary>
    SettingsPanel? _settingsValues;

    /// <summary>
    /// The settings dialog (null without the HUD).
    /// </summary>
    SettingsMenu? _settings;

    /// <summary>
    /// The settings dialog over Metal's live settings, with the saved values.
    /// </summary>
    void CreateSettingsMenu(PlayerInterface hud)
    {
        QualityTiers.MetalTiers = true;   // the presets' Metal rows (QualityTiers.AllPresetToggles)
        _settingsValues = CreateMetalSettings();
        _settings = new SettingsMenu(hud, _settingsValues, host.Session.Bindings, SaveSettings,
            new Slider("Frame limit", 0, 360, () => _fpsLimit, v => _fpsLimit = (int)MathF.Round(v), "0",
                Text: v => v <= 0 ? "Unlimited" : $"{v:0} fps"), host.Config)
        {
            UpscalerStatus = _upscaling.UpscalerStatusText,
            DisplayRowShown = DisplayRowShown,
            RenderResolutionLabels = RenderResolutionLabels,
            GameplayChanged = host.Saves.ApplyGameplay,
            ModSettings = () => host.Modding.SettingsGroups(),
            ModFolders = host.Modding.EnabledModFolders,
            AttackSlotsChanged = slots =>
            {
                foreach (var combat in host.Session.World.Systems.OfType<Meitou.Simulation.Combat.CombatSystem>()) combat.UseAttackSlots(slots);
            },
            LateDefencesChanged = on =>
            {
                foreach (var combat in host.Session.World.Systems.OfType<Meitou.Simulation.Combat.CombatSystem>()) combat.LateDefences = on;
            },
            TimeSpeedsChanged = () => host.Session.Simulation.SetFastSpeeds(host.Config.FastSpeed, host.Config.FastestSpeed),
            AnimalsPickUpChanged = on =>
            {
                foreach (var players in host.Session.World.Systems.OfType<Meitou.Simulation.Player.PlayerSystem>()) players.AnimalsPickUp = on;
            },
            BenchFacingChanged = on => host.Session.World.BenchFacingFix = on,
            SeatBedsChanged = on => host.Session.World.SeatBedFix = on,
            WokenCarryChanged = on => host.Session.World.WokenCarryFix = on,
            PrisonPoseChanged = on => host.Session.World.PrisonPoseFix = on,
            CagedAnimalsChanged = on => host.Session.World.CagedAnimalFix = on,
            BagSearchChanged = on => host.Session.World.BagSearchFix = on,
            PickUpTheftChanged = on => host.Session.World.PickUpTheftFix = on,
            MissingMaterialsChanged = on => host.Session.World.MissingMaterialsFix = on,
            FetchAllChanged = on => host.Session.World.FetchAllFix = on,
            KeepMaterialsChanged = on => host.Session.World.KeepMaterialsFix = on,
            CoveredUpgradeChanged = on => host.Session.World.CoveredUpgradeFix = on,
            FreedSlavesChanged = on => host.Session.World.FreedSlaveFix = on,
            SleepersStayChanged = on => host.Session.World.SleepersStayFix = on,
            ResearchOrderChanged = on => host.Session.World.ResearchOrderFix = on,
            AnimalStayCloseChanged = on => host.Session.World.AnimalStayCloseFix = on,
            TalkOverStarterChanged = on => host.Session.World.TalkOverStarterFix = on,
            HungerFloorChanged = on => host.Session.World.HungerFloorFix = on,
            CounterTalkChanged = on => host.Session.World.CounterTalk = on,
            AnimalsEatLimbsChanged = on => host.Session.World.AnimalsEatLimbs = on,
            TakeIntoBackpackChanged = on => host.Session.World.TakeIntoBackpack = on,
            DropFromLootChanged = on => host.Session.World.DropFromLoot = on,
            TutorialsChanged = on => { if (host.Saves.Tutorials is { } t) t.Enabled = on; },
            ResetTutorials = () => host.Saves.Tutorials?.Reset(),
            OffscreenChanged = () =>
            {
                foreach (var population in host.Session.World.Systems.OfType<Meitou.Simulation.Population.PopulationSystem>())
                {
                    (population.KeepRoamers, population.OffscreenFights, population.OffscreenHealing, population.CampaignAncestorsOnce,
                        population.KeepWild, population.ResidentSchedule) = (host.Config.KeepRoamers, host.Config.OffscreenFights,
                        host.Config.OffscreenHealing, host.Config.CampaignAncestorsOnce, host.Config.KeepWild, host.Config.ResidentSchedule);
                    population.OffscreenOverrides = host.Config.OffscreenOverrides;
                    population.KeepDowned = host.Config.KeepDowned;
                }
                foreach (var production in host.Session.World.Systems.OfType<Meitou.Simulation.Production.ProductionSystem>())
                    production.UnloadedProduction = host.Config.UnloadedProduction;
            },
            CameraRotateSpeedChanged = ApplyCameraRotateSpeed,
            CameraChanged = () => host.Config.ApplyCamera(host.Session.Camera.Settings),
            AudioChanged = host.Sound.AudioSettingsChanged,
            AudioDevices = host.Sound.AudioDevices,
            AudioDeviceChanged = host.Sound.AudioDeviceChanged,
            NoDiskWrites = host.GameOptions.Benchmark is not null,   // nor the look presets beside meitou.user.json
        };
        ApplySavedSettings(_settingsValues, _settings);
    }

    /// <summary>
    /// The saved graphics values, the preset and the diagnostic opt-outs that win over them.
    /// </summary>
    void ApplySavedSettings(SettingsPanel settingsValues, SettingsMenu settings)
    {
        // The saved graphics values are the same keys the Vulkan panel uses. The Metal display choices have their own
        // config fields, and a command-line upscaler/scale stays explicit for this run.
        var metalDisplayKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "VSync", "Full screen", SettingsMenu.MetalUseUpscalingSlider, SettingsMenu.MetalPresetSlider, SettingsMenu.MetalRenderScaleSlider,
            WorldFrame.UpscalerSliders[1], SettingsMenu.MetalRetinaResolutionSlider, SettingsMenu.MetalRenderResolutionSlider,
            SettingsMenu.MetalUiResolutionSlider,
        };
        var args = Environment.GetCommandLineArgs();
        foreach (var slider in settingsValues.Sliders)
            if (!RunOnlySettings.Keys().Contains(slider.Label) && !metalDisplayKeys.Contains(slider.Label)
                    && !WorldFrame.ChoiceSliders.Contains(slider.Label) && !TextureQualityOverridden(slider.Label, args)
                    && host.Config.Graphics.TryGetValue(slider.Label, out float value))
                slider.Set(Math.Clamp(value, slider.Min, slider.Max));

        // The switches as saved, the technique choices after them, then the saved preset, as the Vulkan loop (GameLoop.ApplySavedGraphics): unless
        // the command line chose the switches (--meitou / --faithful).
        if (!Environment.GetCommandLineArgs().Any(a => a is "--meitou" or "--faithful"))
        {
            ApplySavedSwitches(settingsValues);
            ApplySavedChoices(settingsValues);
            settings.Tiers.ApplySavedPreset();
        }

        if (host.GameOptions.Benchmark is { } tier)
            host.PlayBench.Applied = MetalBenchmark.ApplyTier(settings, settingsValues, tier);
        Console.WriteLine(settings.Tiers.StartLine());
        // The impostor atlas path is re-enabled after the frame-slot fence. Keep the diagnostic off switch as a
        // fallback; the saved "Far impostors" toggle is otherwise allowed through.
        if (_foliage is not null && !_metalImpostors) _foliage.DisableImpostors();
        // The saved Cloud shadows and Shadow distance settings can re-enable the safe-mode suspects after the sky and the
        // shadow pass were made; keep both off until the black-terrain path is fixed, unless the diagnostic env asks.
        if (!_metalCloudShadows) _sky.CloudShadows = false;
        if (!_metalShadows) _shadow.Enabled = false;
        if (_openSettingsForStill) settings.Visible = true;
    }

    /// <summary>
    /// The saved switches (not the hidden ones, nor those the command line sets for this run).
    /// </summary>
    void ApplySavedSwitches(SettingsPanel settingsValues)
    {
        foreach (var toggle in settingsValues.Toggles)
            if (!LookPresets.HiddenSwitch(toggle.Label) && !RunOnlySettings.Keys().Contains(SettingsMenu.SwitchKeyPrefix + toggle.Label)
                    && host.Config.Graphics.TryGetValue(SettingsMenu.SwitchKeyPrefix + toggle.Label, out float value)
                    && (value >= 0.5f) != toggle.Get())
                toggle.Set(value >= 0.5f);
    }

    /// <summary>
    /// The saved technique choices (<see cref="WorldFrame.ChoiceSliders"/>) after the switches they stand for: the launcher writes the choice
    /// alone, and it wins.
    /// </summary>
    void ApplySavedChoices(SettingsPanel settingsValues)
    {
        foreach (var choice in settingsValues.Sliders.Where(s => WorldFrame.ChoiceSliders.Contains(s.Label)))
            if (host.Config.Graphics.TryGetValue(choice.Label, out float c) && MathF.Round(c) != MathF.Round(choice.Get()))
                choice.Set(Math.Clamp(c, choice.Min, choice.Max));
    }

    /// <summary>
    /// The settings Metal supplies: display, world distances, lighting, characters, ground relief, water and effects.
    /// </summary>
    SettingsPanel CreateMetalSettings()
    {
        var sliders = new List<Slider>();
        var toggles = new List<Toggle>();
        AddDisplaySettings(sliders);
        AddWorldSettings(sliders, toggles);
        AddLightingSettings(sliders, toggles);
        AddCharacterSettings(sliders, toggles);
        AddWaterSettings(sliders, toggles);
        AddEffectSettings(sliders, toggles);

        // The rows made here over Metal's renderers take the catalogue's Faithful / Meitou marks, so the looks reach them as on Vulkan.
        WorldFrame.MarkFromCatalogue(toggles, LiveSwitches);
        WorldFrame.AddChoiceSliders(sliders, toggles, _worldGpu);   // the launcher's technique choices, over the switches above
        var actions = new List<PanelAction>();
        if (_foliage?.ImpostorDiskCache is { } cache)
            actions.Add(new PanelAction("Delete billboard cache", () =>
            {
                var (files, bytes) = cache.Measure();
                return $"Delete {files} billboard atlases ({bytes / 1048576.0:0} MB) in {cache.Root}?";
            }, () =>
            {
                var (files, bytes) = cache.Clear();
                Console.WriteLine($"impostors deleted {files} cached atlases ({bytes / 1048576.0:0} MB) from {cache.Root}");
                return $"Deleted {files} atlases ({bytes / 1048576.0:0} MB); they are baked again when next needed.";
            }));
        return new SettingsPanel(_overlay!, "Settings   (Tab hides this)", sliders, toggles, "Metal switches", actions, null, null)
        {
            SetReflectionScale = scale => WorldFrame.ApplyReflectionScale(_worldGpu, scale),
        };
    }

    /// <summary>
    /// VSync, full screen, the MetalFX preset, filtering and texture quality.
    /// </summary>
    void AddDisplaySettings(List<Slider> sliders)
    {
        // Display: VSync, full screen, the MetalFX scale preset, the free render scale under it and filtering. The frame limit is added by
        // SettingsMenu itself.
        sliders.Add(new Slider("VSync", 0, 1, () => _display.VSync ? 1 : 0, v => _display.VSync = v >= 0.5f,
            Text: v => v >= 0.5f ? "on" : "off (uncapped)"));
        sliders.Add(new Slider("Full screen", 0, 1, () => _display.FullScreen ? 1 : 0, v => _display.SetFullScreen(v >= 0.5f),
            Text: v => v >= 0.5f ? "on" : "window"));
        sliders.Add(new Slider(SettingsMenu.MetalUseUpscalingSlider, 0, 1, () => _upscaling.Enabled ? 1 : 0,
            v => _upscaling.SetEnabled(v >= 0.5f), "0"));
        sliders.Add(new Slider(SettingsMenu.MetalPresetSlider, 0, 8, () => _upscaling.CurrentPresetIndex(), v =>
        {
            int index = (int)MathF.Round(v);
            if (index is >= 0 and <= 7) _upscaling.SetPreset(index);
        }, "0"));
        sliders.Add(new Slider(SettingsMenu.MetalRenderScaleSlider, 0.33f, 1, () => _ctx.RenderScale, _upscaling.SetRenderScale, "0.00",
            Text: RenderScaleText, Step: 0.01f));
        sliders.Add(new Slider(SettingsMenu.MetalRetinaResolutionSlider, 0, 1, () => host.Config.MetalRetinaResolution ? 1 : 0,
            v => _upscaling.SetRetinaResolution(v >= 0.5f), "0"));
        sliders.Add(new Slider(SettingsMenu.MetalRenderResolutionSlider, 1, UserConfig.MetalRenderDivisorMax, () => _upscaling.Divisor,
            v => _upscaling.SetDivisor((int)MathF.Round(v)), "0"));
        sliders.Add(new Slider(SettingsMenu.MetalUiResolutionSlider, 0, 1, () => host.Config.MetalUiAtScreenResolution ? 1 : 0,
            v => _upscaling.SetUiAtScreen(v >= 0.5f), "0"));
        sliders.Add(new Slider(WorldFrame.FilteringSlider, 0, 4, () => MathF.Log2(_ctx.Samplers.MaxAnisotropy),
            v => _ctx.Samplers.MaxAnisotropy = 1 << (int)MathF.Round(v), "0",
            Text: v => (1 << (int)MathF.Round(v)) + "x"));
        string LabelText(float v) => TextureQuality.Labels[Math.Clamp((int)MathF.Round(v), 0, TextureQuality.Maximum)];
        sliders.Add(new Slider(WorldFrame.CharacterTextureQualitySlider, 0, TextureQuality.Maximum, () => TextureQuality.CharacterLevel,
            v => TextureQuality.CharacterLevel = (int)MathF.Round(v), "0", Text: LabelText));
        sliders.Add(new Slider(WorldFrame.TerrainTextureQualitySlider, 0, TextureQuality.Maximum, () => TextureQuality.TerrainLevel,
            v => TextureQuality.TerrainLevel = (int)MathF.Round(v), "0", Text: LabelText));
        sliders.Add(new Slider(WorldFrame.ObjectTextureQualitySlider, 0, TextureQuality.Maximum, () => TextureQuality.ObjectLevel,
            v => TextureQuality.ObjectLevel = (int)MathF.Round(v), "0", Text: LabelText));
    }

    /// <summary>
    /// Whether the command line overrode the texture quality slider <paramref name="label"/> for this run.
    /// </summary>
    static bool TextureQualityOverridden(string label, string[] args) => label switch
    {
        WorldFrame.CharacterTextureQualitySlider => args.Contains("--character-texture-quality") || args.Contains("--texture-quality"),
        WorldFrame.TerrainTextureQualitySlider => args.Contains("--terrain-texture-quality") || args.Contains("--texture-quality"),
        WorldFrame.ObjectTextureQualitySlider => args.Contains("--object-texture-quality") || args.Contains("--texture-quality"),
        WorldFrame.TextureQualitySlider => args.Contains("--texture-quality"),
        _ => false,
    };

    /// <summary>
    /// Whether a Display row of the Metal upscaling is shown: with the switch on the preset and the render scale, off the interface's size and, in a
    /// window the Retina resolution, in full screen the render resolution.
    /// </summary>
    bool DisplayRowShown(string key) => key switch
    {
        "metalUpscaler" or SettingsMenu.MetalRenderScaleSlider => _upscaling.Enabled,
        "metalUiAtScreenResolution" => !_upscaling.Enabled,
        "metalRetinaResolution" => !_upscaling.Enabled && !_display.FullScreen,
        "metalRenderDivisor" => !_upscaling.Enabled && _display.FullScreen,
        _ => true,
    };

    /// <summary>
    /// The Render resolution row's choices with their sizes on the screen as it is now.
    /// </summary>
    string[] RenderResolutionLabels()
    {
        var pixels = _display.Window.FramebufferSize;
        return MetalUpscaling.ResolutionLabels(pixels.X, pixels.Y);
    }

    /// <summary>
    /// The window's pixels per point: 2 on a Retina display, 1 elsewhere.
    /// </summary>
    float BackingScale() => _window.FramebufferSize.X / (float)Math.Max(_window.Size.X, 1);

    /// <summary>
    /// The render scale slider's value with the scene's size it gives, from the window's pixels as they are now (full screen, a resize).
    /// </summary>
    string RenderScaleText(float scale)
    {
        var pixels = _display.Window.FramebufferSize;
        var (width, height) = MetalContext.SceneSize(pixels.X, pixels.Y, scale);
        string ratio = scale.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        return $"{ratio} ({width} x {height} px)";
    }

    /// <summary>
    /// The object, character, foliage and terrain distances.
    /// </summary>
    void AddWorldSettings(List<Slider> sliders, List<Toggle> toggles)
    {
        // World: the distances the Metal renderers actually read every frame.
        if (_objects is not null)
        {
            sliders.Add(new Slider("Object draw distance", 1000, 400000, () => _objects.ObjectDistance, v => _objects.ObjectDistance = v, "0",
                Logarithmic: true, Faithful: Enhancements.FaithfulObjectDistance, Meitou: Enhancements.MeitouObjectDistance));
            if (_objects.HasLandmarks)
                sliders.Add(new Slider("Landmark distance (Meitou)", 1000, 400000, () => _objects.LandmarkDistance,
                    v => _objects.LandmarkDistance = MathF.Round(v / 100) * 100, "0", Logarithmic: true));
            sliders.Add(new Slider("Distant towns (zones)", 0, ObjectRanges.MaxDistantTownRangeZones * 10,
                () => _objects.DistantRange / Meitou.Data.World.WorldLayout.ZoneSize,
                v => _objects.DistantRange = MathF.Round(v) * Meitou.Data.World.WorldLayout.ZoneSize, "0"));
            sliders.Add(new Slider("Object LOD distance x", 0.25f, 4, () => 1 / _objects.LodBias,
                v => _objects.LodBias = 1 / v, "0.00", Logarithmic: true));
        }
        if (_characters is not null) sliders.Add(WorldFrame.CharacterDistance(_characters));
        if (_foliage is not null)
        {
            sliders.Add(new Slider("Foliage draw distance x", 0.25f, 80, () => _foliage.RangeSetting,
                v => _foliage.RangeSetting = v, "0.00", Logarithmic: true));
            sliders.Add(new Slider("Grass draw distance x", 0.25f, 80, () => _foliage.GrassRangeSetting,
                v => _foliage.GrassRangeSetting = v, "0.00", Logarithmic: true));
            sliders.Add(new Slider("Grass density x", 0.1f, 2, () => _foliage.GrassDensitySetting,
                v => _foliage.GrassDensitySetting = v, "0.00"));
            sliders.Add(new Slider("Large foliage range (F6 Meitou)", 1000, 120000, () => _foliage.LargeRange,
                v => _foliage.LargeRange = MathF.Round(v / 50) * 50, "0", Logarithmic: true));
            sliders.Add(new Slider("Medium foliage range", 400, 80000, () => _foliage.MediumRange,
                v => _foliage.MediumRange = MathF.Round(v / 50) * 50, "0", Logarithmic: true));
            sliders.Add(new Slider("Small foliage range", 200, 40000, () => _foliage.SmallRange,
                v => _foliage.SmallRange = MathF.Round(v / 50) * 50, "0", Logarithmic: true));
            sliders.Add(new Slider("Foliage LOD distance x (lod Meitou)", 0.25f, 8,
                () => FoliageRenderer.DefaultLodTolerance / _foliage.LodTolerance,
                v => _foliage.LodTolerance = FoliageRenderer.DefaultLodTolerance / v, "0.00", Logarithmic: true));
            toggles.Add(new Toggle("Foliage ranges", () => _foliage.MeitouRange, v => _foliage.MeitouRange = v));
            toggles.Add(new Toggle(WorldFrame.NearTreeFadeSwitch, () => _foliage.NearFade.Enabled, v => _foliage.NearFade.Enabled = v));
            toggles.Add(new Toggle(WorldFrame.GrassCoverSwitch, () => _foliage.GrassFarCover, v => _foliage.GrassFarCover = v));
            toggles.Add(new Toggle("Far impostors", () => _foliage.Impostors, v => _foliage.Impostors = v));
            sliders.Add(new Slider("Impostor distance (F7 Meitou)", 500, 40000, () => _foliage.ImpostorDistance,
                v => _foliage.ImpostorDistance = MathF.Round(v / 50) * 50, "0", Logarithmic: true));
            sliders.Add(new Slider("Large impostor distance (F7 Meitou)", 500, 40000, () => _foliage.LargeImpostorDistance,
                v => _foliage.LargeImpostorDistance = MathF.Round(v / 50) * 50, "0", Logarithmic: true));
            sliders.Add(WorldFrame.ImpostorBudget(_foliage));
        }
        sliders.Add(new Slider("Terrain detail: error px (less = finer)", 1, 32, () => host.Render.TerrainPixelError,
            v => host.Render.TerrainPixelError = v, "0.0", Logarithmic: true,
            Faithful: WorldRenderOptions.DefaultTerrainPixelError, Meitou: Enhancements.MeitouTerrainPixelError));
        sliders.Add(WorldFrame.MaterialDistance(host.Render, _streamer, host.WorldOptions));
    }

    /// <summary>
    /// The shadow controls and the sky's switches.
    /// </summary>
    void AddLightingSettings(List<Slider> sliders, List<Toggle> toggles)
    {
        // Lighting: the same shadow controls the Vulkan settings expose, and the sky switches the Metal sky reads.
        const float shadowsOff = Meitou.Data.World.KenshiShadows.MinRange * 0.9f;
        sliders.Add(new Slider("Shadow distance (game 1k-9k, 0 off)", shadowsOff, 200000,
            () => _shadow.Enabled ? _shadow.Settings.Range : shadowsOff, v =>
            {
                _shadow.Enabled = v >= Meitou.Data.World.KenshiShadows.MinRange;
                if (_shadow.Enabled) _shadow.Settings = _shadow.Settings with { Range = MathF.Round(v / 100) * 100 };
            }, "0", Logarithmic: true, Text: v => _shadow.Enabled ? v.ToString("0", CultureInfo.InvariantCulture) : "0 (off)",
            Faithful: Meitou.Data.World.KenshiShadows.DefaultRange, Meitou: Enhancements.MeitouShadowRange));
        sliders.Add(new Slider("Shadow map size (game quality 0-2)", 0, 2,
            () => Array.IndexOf(Meitou.Data.World.KenshiShadows.QualitySizes, _shadow.Settings.MapSize),
            v => _shadow.Settings = _shadow.Settings with { MapSize = Meitou.Data.World.KenshiShadows.MapSize((int)MathF.Round(v)) }, "0",
            Text: v => Meitou.Data.World.KenshiShadows.MapSize((int)MathF.Round(v)).ToString(CultureInfo.InvariantCulture) + "²"));
        toggles.Add(SwitchToggle("shadows"));
        if (_shadow.Meitou)
        {
            sliders.Add(new Slider("Shadow filter 0-2 (Meitou; 0 low-end)", 0, 2, () => _shadow.FilterQuality,
                v => _shadow.FilterQuality = (int)MathF.Round(v), "0"));
            sliders.Add(WorldFrame.ShadowCascades(_shadow));
        }
        sliders.Add(new Slider("Haze strength (1 = game)", 0, 3, () => _sky.HazeStrength,
            v => _sky.HazeStrength = v, "0.00", Faithful: 1, Meitou: Enhancements.MeitouHazeStrength));
        sliders.Add(WorldFrame.HazeDistance(host.WorldOptions));
        sliders.Add(new Slider("Planetshine strength (x physical)", 0, 200, () => _sky.PlanetshineStrength,
            v => _sky.PlanetshineStrength = MathF.Round(v), "0"));
        sliders.Add(new Slider(WorldFrame.CloudHeightSlider, Meitou.Data.World.VolumetricClouds.MinBottom,
            Meitou.Data.World.VolumetricClouds.MaxBottom, () => _sky.CloudHeight,
            v => _sky.CloudHeight = MathF.Round(v / 100) * 100, "0", Logarithmic: true));
        WorldFrame.AddHighCloudSliders(sliders);
        sliders.Add(new Slider("Ambient light strength (1 = game)", 0, 3, () => _sky.AmbientStrength,
            v => _sky.AmbientStrength = MathF.Round(v * 20) / 20, "0.00"));
        sliders.Add(new Slider("Night ambient light strength (1 = game)", 0, 5, () => _sky.NightAmbientStrength,
            v => _sky.NightAmbientStrength = MathF.Round(v * 20) / 20, "0.00"));
        if (_worldGpu.ProbeGi is { } probeGi)
        {
            toggles.Add(new Toggle("Indirect light", () => probeGi.Enabled, v => probeGi.Enabled = v));
            toggles.Add(new Toggle("Indoor GI", () => probeGi.InteriorEnabled, v => probeGi.InteriorEnabled = v));
            AddTracedSettings(toggles);
        }
        toggles.Add(SwitchToggle("ssr"));
        toggles.Add(new Toggle("Cloud shadows", () => _sky.CloudShadows, v => _sky.CloudShadows = v));
        toggles.Add(new Toggle("Night air", () => _sky.NightAir, v => _sky.NightAir = v));
        toggles.Add(new Toggle("Planetshine", () => _sky.Planetshine, v => _sky.Planetshine = v));
        toggles.Add(new Toggle("Night sky", () => _sky.MeitouStars, v => _sky.MeitouStars = v));
        toggles.Add(new Toggle("Clouds", () => _sky.LitClouds, v => _sky.LitClouds = v));
        toggles.Add(new Toggle("High Altitude Clouds", () => HighClouds.Enabled, v => HighClouds.Enabled = v));
    }

    /// <summary>
    /// The switches that need the indirect light's traced scene, under the same names as the Vulkan panel's (so the saved values and the quality
    /// tiers reach them): the hybrid GI and its parts, the traced sun shadows and their grass, the lamp shadows and the GI traced on characters.
    /// </summary>
    void AddTracedSettings(List<Toggle> toggles)
    {
        var post = host.WorldOptions.Post;
        toggles.Add(SwitchToggle("gihybrid"));
        toggles.AddRange(WorldFrame.GiHybridToggles(post));
        toggles.Add(SwitchToggle("traced"));
        toggles.Add(new Toggle(WorldFrame.TracedGrassSwitch, () => post.TracedGrass, v => post.TracedGrass = v));
        toggles.Add(SwitchToggle("lampshadows"));
        toggles.Add(new Toggle(WorldFrame.GiCharactersSwitch, () => post.CharacterOcclusion, v => post.CharacterOcclusion = v));
    }

    /// <summary>
    /// The row of the Faithful / Meitou switch <paramref name="id"/> over the live renderer (<see cref="WorldFrame.LiveSwitches"/>).
    /// </summary>
    Toggle SwitchToggle(string id) => WorldFrame.SwitchToggle(LiveSwitches.First(e => e.Id == id));

    /// <summary>
    /// See <see cref="LiveSwitches"/>.
    /// </summary>
    IReadOnlyList<Enhancement>? _liveSwitches;

    /// <summary>
    /// The Faithful / Meitou switches over the live renderer, made the first time a row asks.
    /// </summary>
    IReadOnlyList<Enhancement> LiveSwitches =>
        _liveSwitches ??= WorldFrame.LiveSwitches(host.WorldOptions, () => _worldGpu, () => host.Camera, () => host.Render);

    /// <summary>
    /// The character and icon switches, and ground relief.
    /// </summary>
    void AddCharacterSettings(List<Slider> sliders, List<Toggle> toggles)
    {
        // The Meitou character, icon and audio switches from the Vulkan panel, which the shared renderers read.
        if (_characters is not null)
        {
            toggles.Add(new Toggle("Skin", () => _characters.SkinShading, v => _characters.SkinShading = v));
            toggles.Add(new Toggle("Item icons", () => _characters.EnhancedIcons, v => _characters.EnhancedIcons = v));
            toggles.Add(SwitchToggle("chars2"));
            WorldFrame.AddMaterialToggles(toggles, _worldGpu, host.WorldOptions);
        }
        toggles.Add(SwitchToggle("trails"));
        toggles.Add(new Toggle(WorldFrame.SimpleTerrainSwitch, () => TerrainSimpleShading.Enabled, v => TerrainSimpleShading.Enabled = v));
        // Ground relief (docs/render-terrain.md): the Tab panel's quality, depth, parallax distance and toggle.
        if (GroundRelief.Enabled)
        {
            sliders.Add(new Slider(WorldFrame.GroundReliefQualitySlider, 0, 2, () => GroundRelief.Quality,
                v => GroundRelief.Quality = Math.Clamp((int)MathF.Round(v), 0, 2), "0",
                Text: v => GroundRelief.QualityName((int)MathF.Round(v))));
            sliders.Add(new Slider("Ground relief depth (cm, typical ground)", 0, 40, () => GroundRelief.Depth * 10,
                v => GroundRelief.Depth = MathF.Round(v * 2) / 20, "0.0"));
            sliders.Add(new Slider(WorldFrame.GroundParallaxDepthSlider, 10, 200, () => GroundRelief.ParallaxScale * 100,
                v => GroundRelief.ParallaxScale = MathF.Round(v / 5) / 20, "0"));
            sliders.Add(new Slider("Ground parallax distance (m)", 10, 150, () => GroundRelief.ParallaxDistance / 10,
                v => GroundRelief.ParallaxDistance = MathF.Round(v) * 10, "0"));
            toggles.Add(new Toggle("Ground parallax", () => GroundRelief.ParallaxActive, v => GroundRelief.ParallaxActive = v, OnOff: true));
        }
    }

    /// <summary>
    /// The water reflection, the Meitou water clarity and its contact foam.
    /// </summary>
    void AddWaterSettings(List<Slider> sliders, List<Toggle> toggles)
    {
        toggles.Add(SwitchToggle("contactfoam"));
        // Water reflection: the same game setting and reflection range the Vulkan panel exposes; the reflection pass is seam-neutral.
        if (_worldGpu.Reflection is { } reflection)
        {
            sliders.Add(new Slider(WorldFrame.WaterReflectionSlider, 0, 4, () => reflection.Level,
                v => reflection.Level = (int)MathF.Round(v), "0",
                Text: v => (int)MathF.Round(v) switch { 0 => "0 off", 1 => "1 landscape", 2 => "2 characters",
                    3 => "3 buildings", _ => "4 everything" }));
            sliders.Add(new Slider("Reflection range x (game 0.6)", 0.1f, 50, () => reflection.Range,
                v => reflection.Range = v, "0.00", Logarithmic: true));
            sliders.Add(WorldFrame.ReflectionSamples(reflection, host.WorldOptions));
        }
        // Water: the Meitou clarity controls only mean something on the Meitou surface; the faithful surface keeps them hidden.
        if (_water is { Meitou: true })
        {
            sliders.Add(new Slider("Water clarity x (Meitou)", 0.25f, 8, () => _water.Clarity,
                v => _water.Clarity = v, "0.00", Logarithmic: true));
            sliders.Add(new Slider("Far water clarity (Meitou)", 0, 1, () => _water.FarClarity,
                v => _water.FarClarity = v, "0.00", Text: v => v <= 0 ? "0 (true slant)" : v.ToString("0.00", CultureInfo.InvariantCulture)));
            sliders.Add(new Slider("Water see-through distance (Meitou, game 4000)", 1000, 100000,
                () => _water.ClearDistance, v => _water.ClearDistance = MathF.Round(v / 100) * 100, "0", Logarithmic: true));
            WorldFrame.AddWaterSizeSliders(sliders, host.WorldOptions);
        }
    }

    /// <summary>
    /// The tone map, grading, heat haze, particles, light shafts and dithering.
    /// </summary>
    void AddEffectSettings(List<Slider> sliders, List<Toggle> toggles)
    {
        // Effects: the composite already supports the game's exposure/tone-map/grading path, even before the rest of
        // the Vulkan post chain is ported.
        sliders.Add(new Slider("Tone map (0 = game)", 1, 3, () => (int)host.WorldOptions.Post.ToneMap,
            v => host.WorldOptions.Post.ToneMap = (ToneMapOperator)(int)MathF.Round(v), "0",
            Text: v => (ToneMapOperator)(int)MathF.Round(v) switch
            {
                ToneMapOperator.Shoulder => "shoulder",
                ToneMapOperator.Aces => "ACES",
                ToneMapOperator.Hybrid => "hybrid (clamp + ACES)",
                _ => "clamp (as the game)",
            }));
        sliders.Add(new Slider("Hybrid tone map: ACES share", 0, 1, () => host.WorldOptions.Post.ToneMix,
            v => host.WorldOptions.Post.ToneMix = MathF.Round(v * 20) / 20, "0.00"));
        sliders.Add(new Slider("Grading (0 = game)", 0, 1, () => host.WorldOptions.Post.Grade ? 1 : 0,
            v => host.WorldOptions.Post.Grade = v >= 0.5f,
            Text: v => v >= 0.5f ? $"saturation {PostOptions.Saturation:0.00}, contrast {PostOptions.Contrast:0.00}" : "off (as the game)"));
        sliders.Add(new Slider("Heat haze strength (1 = game)", 0, 3, () => host.WorldOptions.Post.HeatHazeStrength,
            v => host.WorldOptions.Post.HeatHazeStrength = MathF.Round(v * 20) / 20, "0.00", Faithful: 1,
                Meitou: Enhancements.MeitouHeatHazeStrength));
        sliders.Add(new Slider(WorldFrame.ParticleSliders[0], 0, 4,
            () => WorldFrame.WeatherParticlesSlider(_worldGpu.WeatherParticles, host.WorldOptions.Post), v =>
            {
                int i = (int)MathF.Round(v);
                _worldGpu.WeatherParticles = i > 0;
                if (i > 0)
                    (host.WorldOptions.Post.LowResParticles, host.WorldOptions.Post.ParticleDivisor) = i switch { 1 => (true, 4), 2 => (true, 2),
                        3 => (true, 0), _ => (false, 0) };
            }, "0"));
        sliders.Add(new Slider(WorldFrame.ParticleSliders[1], 0.1f, 1, () => _worldGpu.ParticleDensity,
            v => _worldGpu.ParticleDensity = MathF.Round(v * 20) / 20, "0.00"));
        sliders.Add(new Slider("Night grading strength (0 = game)", 0, 1, () => host.WorldOptions.Post.NightGradeStrength,
            v => host.WorldOptions.Post.NightGradeStrength = MathF.Round(v * 20) / 20, "0.00"));
        sliders.Add(new Slider(WorldFrame.AdaptiveExposureSlider, 1, 3, () => host.WorldOptions.Post.AdaptiveExposureStrength,
            v => host.WorldOptions.Post.AdaptiveExposureStrength = MathF.Round(v * 20) / 20, "0.00"));
        sliders.Add(new Slider("Light shafts strength", 0, 1, () => host.WorldOptions.Post.ShaftStrength,
            v => host.WorldOptions.Post.ShaftStrength = MathF.Round(v * 20) / 20, "0.00"));
        sliders.Add(new Slider("Light shafts air (0 = none)", 0, 4, () => host.WorldOptions.Post.ShaftAir,
            v => host.WorldOptions.Post.ShaftAir = MathF.Round(v * 20) / 20, "0.00"));
        sliders.Add(new Slider("Light shafts air at dawn and dusk (x)", 0, 6, () => host.WorldOptions.Post.ShaftAirDawn,
            v => host.WorldOptions.Post.ShaftAirDawn = MathF.Round(v * 10) / 10, "0.0"));
        sliders.Add(WorldFrame.ShaftQuality(host.WorldOptions.Post));
        sliders.Add(WorldFrame.OcclusionQuality(host.WorldOptions.Post));
        toggles.Add(SwitchToggle("ao"));
        toggles.Add(SwitchToggle("gtao"));
        toggles.Add(new Toggle("Dithering", () => host.WorldOptions.Post.Dither, v => host.WorldOptions.Post.Dither = v));
    }

    /// <summary>
    /// Saves the display choices, the interface mode, the bindings and the graphics values.
    /// </summary>
    void SaveSettings()
    {
        host.Config.VSync = _display.VSync;
        host.Config.FpsLimit = _fpsLimit;
        host.Config.FullScreen = _display.FullScreen;
        if (_upscaling.Enabled) host.Config.MetalRenderScale = _ctx.RenderScale;   // without the upscaler it renders by the division
        if (_hud is not null && (!host.GameOptions.LowEnd || _hud.UiMode != Meitou.Data.Ui.UiMode.Faithful))
            host.Config.UiMode = _hud.UiMode;   // --low-end's Faithful UI is for the run
        host.Config.Bindings = host.Session.Bindings.ToDictionary();
        host.Config.ModBindings = host.Session.Bindings.ModChanges(host.Config.ModBindings);
        if (_settingsValues is not null)
        {
            foreach (var slider in _settingsValues.Sliders)
            {
                // These have their own config fields; the rest use the same graphics keys as the Vulkan settings.
                if (RunOnlySettings.Keys().Contains(slider.Label) || slider.Label == WorldFrame.UpscalerSliders[1] ||
                    slider.Label is SettingsMenu.MetalUseUpscalingSlider or SettingsMenu.MetalPresetSlider or SettingsMenu.MetalRenderScaleSlider
                        or SettingsMenu.MetalRetinaResolutionSlider or SettingsMenu.MetalRenderResolutionSlider
                        or SettingsMenu.MetalUiResolutionSlider) continue;
                host.Config.Graphics[slider.Label] = slider.Get();
            }
            foreach (var toggle in _settingsValues.Toggles)
                if (!RunOnlySettings.Keys().Contains(SettingsMenu.SwitchKeyPrefix + toggle.Label))
                    host.Config.Graphics[SettingsMenu.SwitchKeyPrefix + toggle.Label] = toggle.Get() ? 1 : 0;
            _settings?.Tiers.SavePreset();
        }
        host.Config.Save();
    }

    #endregion

    #region Input

    /// <summary>
    /// The window's keyboards and mice.
    /// </summary>
    Silk.NET.Input.IInputContext _input = null!;

    /// <summary>
    /// A Shift key is held.
    /// </summary>
    bool _shiftDown;

    /// <summary>
    /// The last left press went to the debug menu or the profiler's legend, so its release is not the interface's.
    /// </summary>
    bool _debugMenuClick;

    /// <summary>
    /// Silk raises KeyDown once per press (no OS key repeat), so a held Up or Down in the debug menu, or an erase or caret key in the dev console,
    /// repeats here, to scroll its lists and edit its line: after 0.5 s, then 30 times a second (the Windows defaults). No other key repeats.
    /// </summary>
    (Silk.NET.Input.IKeyboard Keyboard, SilkKey Key, long Next)? _heldMenuKey;

    /// <summary>
    /// This frame's picture is saved (a screenshot key, the control channel's <c>screenshot</c>): the debug panels and the pointer stay out of it.
    /// </summary>
    bool _shotFrame;

    /// <summary>
    /// Ctrl+/ asked for a GPU capture of the next frame.
    /// </summary>
    bool _gpuCaptureRequested;

    /// <summary>
    /// The pointer's last position in window points.
    /// </summary>
    Vector2? _lastMouse;

    /// <summary>
    /// The window's input devices.
    /// </summary>
    Silk.NET.Input.IInputContext OpenInput()
    {
        return _input = Silk.NET.Input.InputWindowExtensions.CreateInput(_window);
    }

    /// <summary>
    /// The interface's clipboard through the first keyboard.
    /// </summary>
    void ConnectClipboard()
    {
        if (_hud is not null)
        {
            _hud.ClipboardRead = () => _input.Keyboards.Count > 0 ? ClipboardText.Read(_input.Keyboards[0]) : null;
            _hud.ClipboardWrite = text => { if (_input.Keyboards.Count > 0) _input.Keyboards[0].ClipboardText = text; };
        }
    }

    /// <summary>
    /// The keyboards, the mice, the window's focus and the session's ticks.
    /// </summary>
    void HookInput()
    {
        foreach (var keyboard in _input.Keyboards) HookKeyboard(keyboard);
        foreach (var mouse in _input.Mice) HookMouse(mouse);
        _window.FocusChanged += OnFocusChanged;
        // The game's quick save/load keys are control actions, as in the Vulkan host (F5/F9 by default).
        host.Session.Ticked += OnTicked;
    }

    /// <summary>
    /// A keyboard's keys and text.
    /// </summary>
    void HookKeyboard(Silk.NET.Input.IKeyboard keyboard)
    {
        keyboard.KeyDown += (keyboard, key, _) =>
        {
            _heldMenuKey = Repeats(key) ? (keyboard, key, Stopwatch.GetTimestamp() + Stopwatch.Frequency / 2) : null;
            OnKeyDown(keyboard, key);
        };
        keyboard.KeyUp += (_, key, _) =>
        {
            if (_heldMenuKey?.Key == key) _heldMenuKey = null;
            if (key is SilkKey.ShiftLeft or SilkKey.ShiftRight)
            {
                _shiftDown = false;
                if (_hud is not null) _hud.SlowModifier = false;
            }
            if (KeyMap.Map(key) is { } mapped)
            {
                host.Session.Input.SetKey(mapped, false);
                _hud?.Build.BuildKeyUp(mapped);
            }
        };
        keyboard.KeyChar += (_, value) =>
        {
            if (host.Transitions.Covered) return;
            if (host.DevConsoleHost.ConsoleOpen) host.DevConsoleHost.DevConsole.Type(value);
            else if (_settings?.Modal == true) _settings.TextInput(value);
            else if (host.Sandbox.SandboxPicker is { Open: true }) host.Sandbox.SandboxPicker.TextInput(value);
            else if (host.DebugMenu.DebugMenuOpen && host.DebugMenu.DebugMenuTakesText) host.DebugMenu.DebugMenuText(value);
            else if (_photo?.TextInput(value) == true) { }   // a preset's name being typed
            else _hud?.UiText(value);
        };
    }

    /// <summary>
    /// Whether a held key repeats: the debug menu's arrows (its list scrolls with them), or the dev console's erase, caret and history keys.
    /// </summary>
    bool Repeats(SilkKey key) => key is SilkKey.Up or SilkKey.Down && host.DebugMenu.DebugMenuOpen
        || key is SilkKey.Backspace or SilkKey.Delete or SilkKey.Left or SilkKey.Right or SilkKey.Up or SilkKey.Down
            && host.DevConsoleHost.ConsoleOpen;

    /// <summary>
    /// Repeats a held key (<see cref="_heldMenuKey"/>): when its time has come, again 30 times a second; a release or the menu or console
    /// closing stops it.
    /// </summary>
    void RepeatMenuKey()
    {
        if (_heldMenuKey is not { } held || Stopwatch.GetTimestamp() < held.Next) return;
        if (!held.Keyboard.IsKeyPressed(held.Key) || !Repeats(held.Key))
        {
            _heldMenuKey = null;
            return;
        }

        _heldMenuKey = held with { Next = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 30 };
        OnKeyDown(held.Keyboard, held.Key);
    }

    /// <summary>
    /// A key goes to the dialogs and menus first, then the view keys, the camera codes, the tour, the interface and the session.
    /// </summary>
    void OnKeyDown(Silk.NET.Input.IKeyboard keyboard, SilkKey key)
    {
        if (key is SilkKey.ShiftLeft or SilkKey.ShiftRight)
        {
            _shiftDown = true;
            if (_hud is not null) _hud.SlowModifier = true;
        }
        if (key == SilkKey.Enter && Alt())
        {
            ToggleFullScreen();
            return;
        }
        if (host.Transitions.Covered)
        {
            if (key is SilkKey.Escape or SilkKey.Space) host.Transitions.SkyArrival?.Skip();
            return;
        }
        bool ctrl = Ctrl();
        // Ctrl+/ records one frame for Xcode's Metal debugger; it works over the settings dialog too.
        if (ctrl && (key is SilkKey.Slash or SilkKey.KeypadDivide))
        {
            _gpuCaptureRequested = true;
            return;
        }
        if (ConsoleKey(keyboard, key, ctrl) || MenuKey(key, ctrl) || ChordKey(key, ctrl) || PhotoKey(key)) return;
        // With the interface hidden (F7) Esc brings it back with the game menu open, as the Vulkan host does.
        if (key == SilkKey.Escape && _hud is { UiVisible: false })
        {
            host.AgentChannel.InterfaceHidden = false;
            _hud.UiVisible = true;
            _hud.UiKey(EngineKey.Escape);
            return;
        }
        if (ViewKey(key)) return;
        if (CameraCodeKey(keyboard, key, ctrl)) return;
        if (TourKey(key)) return;
        if (KeyMap.Map(key) is not { } mapped) return;
        // The interface's keys come first (I/C, M/T/Y, Esc, B), as in the Vulkan host; what it does not take reaches
        // the session (WASD, Q/E, Space, F2..F4, PageUp/PageDown, the camera bindings).
        if (_hud is not null && (_hud.UiKey(mapped, ctrl, _shiftDown) || _hud.Build.BuildKey(mapped, _shiftDown))) return;
        host.Session.Input.SetKey(mapped, true);
        if (_hud is not null) _hud.GameHotkeys.Key(mapped, _shiftDown);
        host.Sandbox.SandboxKey(mapped);
        if (host.Duel.IsDuel && mapped == EngineKey.Backspace) host.Duel.DuelRestartRequested = true;
        if (host.Battle.IsBattle && mapped == EngineKey.Backspace) host.Battle.BattleRestartRequested = true;
    }

    /// <summary>
    /// Insert or Ctrl+` opens the dev console, which then takes every key (the settings dialog's, the animation list's and the debug menu's too)
    /// until it closes (true: taken).
    /// </summary>
    bool ConsoleKey(Silk.NET.Input.IKeyboard keyboard, SilkKey key, bool ctrl)
    {
        if (_hud is null) return false;
        if (DevConsoleHost.IsConsoleToggle(key, ctrl))
        {
            host.DevConsoleHost.ToggleConsole();
            return true;
        }

        if (!host.DevConsoleHost.ConsoleOpen) return false;
        host.DevConsoleHost.ConsoleKey(keyboard, key);
        return true;
    }

    /// <summary>
    /// The key a modal window takes: the keypad's Enter as Enter.
    /// </summary>
    static EngineKey? ModalKeyOf(SilkKey key) => key == SilkKey.KeypadEnter ? EngineKey.Enter : KeyMap.Map(key);

    /// <summary>
    /// The settings dialog, the sandbox list, the debug menu, the pick and collision inspector's menu and the interior editor take the key (true:
    /// taken).
    /// </summary>
    bool MenuKey(SilkKey key, bool ctrl)
    {
        // The full settings dialog (Metal's F10 used to be a preset overlay; the preset now lives in Display).
        if (_settings?.Modal == true)
        {
            if (ModalKeyOf(key) is { } settingsKey)
            {
                if (settingsKey is EngineKey.F8 or EngineKey.PrintScreen) host.ScreenshotRequested = true;
                else _settings.KeyDown(settingsKey, _shiftDown, ctrl, Alt());
            }
            return true;
        }
        // The sandbox animation list, while open, takes every key too.
        if (host.Sandbox.SandboxPicker is { Open: true })
        {
            if (ModalKeyOf(key) is { } pickerKey) host.Sandbox.SandboxPicker.KeyDown(pickerKey);
            return true;
        }
        if (_hud is not null && DebugToggle(key))
        {
            host.DebugMenu.DebugMenuOpen = !host.DebugMenu.DebugMenuOpen;
            host.DebugMenu.DebugParts = null;
            return true;
        }
        // The debug menu takes every key while its selection takes typed text, else only the navigation and activation keys; the rest are the game's.
        if (host.DebugMenu.DebugMenuOpen)
        {
            if (ModalKeyOf(key) is not { } menuKey) return false;
            if (!host.DebugMenu.DebugMenuTakesText && !DebugMenu.DebugMenuTakesKey(menuKey)) return false;
            host.DebugMenu.DebugMenuKey(menuKey);
            return true;
        }
        if (ToolMenuKey(key)) return true;
        // Photo mode takes the settings keys as it takes every other (they open the window again once it is left).
        if (_photo is { Active: true }) return false;
        if (key == SilkKey.F10 && _settings is not null)
        {
            _settings.Toggle();
            return true;
        }
        if (_settings is not null && KeyMap.Map(key) is { } settingsToggle &&
            host.Session.Bindings.Get(InputAction.ToggleSettings).Contains(Binding.Of(settingsToggle)))
        {
            _settings.Toggle();
            return true;
        }
        return false;
    }

    /// <summary>
    /// The pick and collision inspector's menu and the interior editor (both opened from the debug menu's Tools rows) take every key while open,
    /// before the game interface, whose Esc would open the game menu instead (true: taken).
    /// </summary>
    bool ToolMenuKey(SilkKey key)
    {
        if (host.DebugMenu.InspectorMenuOpen)
        {
            if (ModalKeyOf(key) is { } inspectorKey) host.DebugMenu.InspectorMenuKey(inspectorKey);
            return true;
        }

        if (!host.InteriorEditorHost.InteriorEditorOpen) return false;
        if (ModalKeyOf(key) is { } editorKey) host.InteriorEditorHost.InteriorEditorKey(editorKey);
        return true;
    }

    /// <summary>
    /// The keys that are the host's own and not the session's: Shift+F11 steps the navmesh overlay, Shift+F9 the fps counter (F9 is the game's
    /// quickload), the interface's switch hides the interface (true: taken). The screenshot, statistics, fps and profiler bindings reach
    /// <see cref="OnTicked"/> as actions, so they can be rebound.
    /// </summary>
    bool ViewKey(SilkKey key)
    {
        if (key == SilkKey.F11 && _shiftDown)
        {
            host.DebugOverlays.ToggleNavOverlay();
            return true;
        }
        if (key == SilkKey.F9 && (_shiftDown || Ctrl()))
        {
            host.DebugMenu.FpsVisible = !host.DebugMenu.FpsVisible;
            return true;
        }

        // toggle_bar (F7, rebindable) hides the game's interface, except while a field of it is being edited.
        if (_hud is { UiEditing: false } && KeyMap.Map(key) is { } hideKey
            && host.Session.Bindings.Get(InputAction.ToggleInterface).Contains(Binding.Of(hideKey)))
        {
            host.AgentChannel.InterfaceHidden = !host.AgentChannel.InterfaceHidden;
            Console.WriteLine(host.AgentChannel.InterfaceHidden ? "interface hidden (F7 shows it)" : "interface shown");
            return true;
        }
        return false;
    }

    /// <summary>
    /// Ctrl+C and Ctrl+V with the free camera: the viewer camera codes (true: taken).
    /// </summary>
    bool CameraCodeKey(Silk.NET.Input.IKeyboard keyboard, SilkKey key, bool ctrl)
    {
        // Ctrl+C copies the free camera's position as a viewer camera code; Ctrl+V flies to the clipboard's code or feedback camera location.
        if (key is SilkKey.C or SilkKey.V && host.Session.Camera.IsFree && _hud is not null && !_hud.UiEditing && ctrl)
        {
            if (key == SilkKey.C)
            {
                string code = WorldCameraCode.Encode(host.Camera);
                keyboard.ClipboardText = code;
                Console.WriteLine($"camera    copied {code} ({WorldCameraCode.Describe(host.Camera)})");
            }
            else if (WorldCameraCode.Decode(ClipboardText.Read(keyboard)) is { } pose)
            {
                Vector3 back = new(MathF.Cos(pose.Pitch) * MathF.Sin(pose.Yaw), MathF.Sin(pose.Pitch),
                    MathF.Cos(pose.Pitch) * MathF.Cos(pose.Yaw));
                host.Session.Camera.TakeOver(new CameraState(pose.Target + back * pose.Distance, -back, Vector3.UnitY, pose.Target,
                    pose.Yaw, pose.Pitch, pose.Distance, true), strategy: false);
                _hud.Follow = null;
                Console.WriteLine("camera    moved to the clipboard's camera code");
            }
            else Console.WriteLine("camera    the clipboard holds no camera code (Ctrl+C in a viewer copies one) or feedback camera location");
            return true;
        }
        return false;
    }

    /// <summary>
    /// Numpad / starts or ends the squad tour (true: taken).
    /// </summary>
    bool TourKey(SilkKey key)
    {
        // Numpad / flies the camera across the squad in portrait order; it holds the camera like the tour on Vulkan.
        if (key == SilkKey.KeypadDivide && !host.Duel.IsDuel && _hud is not null)
        {
            if (_tour.Active) EndTour();
            else
            {
                _hud.Follow = null;
                _tour.HopSeconds = host.Config.CharacterFlightSeconds;
                _tourFollows = false;
                _tour.Start(host.Camera, [.. _hud.PortraitBar.SquadBarMembers().Select(c => c.Id)], TourPosition);
                if (_tour.Active) _tourHolds = true;
                else Console.WriteLine("squad tour: nobody else in the squad to fly to");
            }
            return true;
        }
        return false;
    }

    /// <summary>
    /// A mouse's pointer, buttons and wheel.
    /// </summary>
    void HookMouse(Silk.NET.Input.IMouse mouse)
    {
        mouse.MouseMove += OnMouseMove;
        mouse.MouseDown += (_, button) =>
        {
            if (host.Transitions.Covered) return;
            if (KeyMap.Map(button) is not { } mapped) return;
            host.Session.Input.SetPointer(mapped, true);
            var at = Pixels(mouse.Position);
            if (_settings?.MouseDown(at, mapped) == true) return;
            if (_settings?.Contains(at) == true) return;
            if (_photo is { Active: true } photo)
            {
                PhotoPointerDown(photo, mapped, at);
                return;
            }
            // The debug menu takes the left clicks on its panel while it is open; a click elsewhere is the interface's and the world's.
            if (_hud is not null && host.DebugMenu.DebugMenuOpen && host.Input.PlayerButton(mapped) == Meitou.Game.Host.Input.MouseButton.Left
                && host.DebugMenu.DebugMenuContains(at))
            {
                host.DebugMenu.DebugMenuClick(at);
                _debugMenuClick = true;
                return;
            }
            bool select = host.Input.PlayerButton(mapped) == Meitou.Game.Host.Input.MouseButton.Left;
            // F12's legend opens and closes rows
            if (select && host.DebugMenu.Profiler?.Click(at) == true)
            {
                _debugMenuClick = true;
                return;
            }
            if (_hud is { UiVisible: true } && select && !host.Config.SandboxPanelCollapsed && host.Sandbox.SandboxPicker?.MouseDown(at) == true)
                return;
            if (_hud is { UiVisible: true } && select && host.Sandbox.SandboxToggleClick(at)) return;
            // PlayerInterface sees every click: it takes the HUD's controls, selects, starts a drag box or gives a move order.
            if (_hud is not null && _hud.MouseDown(host.Input.PlayerButton(mapped), at, _shiftDown, Ctrl(), host.Input.HighlightHeld())) return;
            host.Session.Input.SetMouseButton(mapped, true);
        };
        mouse.MouseUp += (_, button) =>
        {
            if (KeyMap.Map(button) is { } up) host.Session.Input.SetPointer(up, false);
            if (host.Transitions.Covered) return;
            bool menuClick = _debugMenuClick;
            _debugMenuClick = false;
            bool settingsDrag = _settings?.MouseUp() == true;
            if (_settings?.Modal == true || settingsDrag) return;
            if (KeyMap.Map(button) is not { } mapped) return;
            if (_photo is { Active: true } photo)
            {
                photo.Panel.MouseUp();
                host.Session.Input.SetMouseButton(mapped, false);
                return;
            }
            if (!menuClick) _hud?.MouseUp(host.Input.PlayerButton(mapped), Pixels(mouse.Position), _shiftDown);
            host.Session.Input.SetMouseButton(mapped, false);
        };
        mouse.Scroll += (_, wheel) =>
        {
            if (host.Transitions.Covered) return;
            if (_settings?.Scroll(wheel.Y) == true) return;
            if (_photo is { Active: true } photo)
            {
                // Over the panel the wheel steps the setting under it; over the picture it zooms, or sets the fly speed with Ctrl.
                if (!photo.Panel.Wheel(Pixels(mouse.Position), wheel.Y)) photo.Wheel(wheel.Y, Ctrl());
                return;
            }
            var at = Pixels(mouse.Position);
            // The debug menu takes the wheel over its panel while it is open; elsewhere the wheel zooms the camera as usual.
            if (_hud is not null && host.DebugMenu.DebugMenuOpen && host.DebugMenu.DebugMenuContains(at))
            {
                host.DebugMenu.Scroll(wheel.Y);
                return;
            }
            if (_hud is { UiVisible: true } && !host.Config.SandboxPanelCollapsed && host.Sandbox.SandboxPicker?.Scroll(wheel.Y) == true) return;
            // A panel's own scroll wins; over any HUD rectangle the wheel does not zoom the camera, as in the Vulkan host.
            if (_hud is not null && (_hud.UiScroll(at, wheel.Y) || _hud.ContainsUi(at))) return;
            host.Session.Input.AddWheel(wheel.Y);
        };
    }

    /// <summary>
    /// The pointer goes to the dialog or the interface; a held orbit turns the camera with the pointer held in place.
    /// </summary>
    void OnMouseMove(Silk.NET.Input.IMouse m, Vector2 p)
    {
        if (host.Transitions.Covered)
        {
            _lastMouse = p;
            return;
        }
        if (_settings?.MouseMove(Pixels(p)) == true)
        {
            _lastMouse = p;
            return;
        }
        if (_photo is { Active: true } photo && !host.Input.OrbitHeld() && photo.Panel.MouseMove(Pixels(p)))
        {
            _lastMouse = p;
            return;
        }
        bool hold = _lastMouse is not null && host.Input.MouseLook();
        _hud?.MouseMove(Pixels(hold ? _lastMouse!.Value : p));
        // The panels and their drags own the pointer: the camera must not also turn under them.
        if (_hud is { UiCapturesPointer: true })
        {
            _lastMouse = p;
            return;
        }
        if (_lastMouse is { } last) host.Session.Input.AddMouseDelta(p.X - last.X, p.Y - last.Y);
        if (hold)
        {
            host.Input.HoldPointer(m, _lastMouse!.Value);
            return;
        }
        _lastMouse = p;
    }

    /// <summary>
    /// Losing the focus lets go of every key and button.
    /// </summary>
    void OnFocusChanged(bool focused)
    {
        if (focused) return;
        host.Session.Input.ReleaseAll();
        if (_hud is not null) _hud.SlowModifier = false;
        _shiftDown = false;
        _lastMouse = null;
    }

    /// <summary>
    /// The screenshot, statistics, fps and profiler keys (as bound), the quick save and load and floor keys; panning or the free camera lets go
    /// of the followed character.
    /// </summary>
    void OnTicked(ActionState actions)
    {
        if (actions.Pressed(InputAction.Screenshot)) host.ScreenshotRequested = true;
        if (actions.Pressed(InputAction.ToggleStats)) host.DebugMenu.StatsVisible = !host.DebugMenu.StatsVisible;
        if (actions.Pressed(InputAction.ToggleFps)) host.DebugMenu.FpsVisible = !host.DebugMenu.FpsVisible;
        if (actions.Pressed(InputAction.CycleProfiler) && host.DebugMenu.Profiler is { } profiler)
            profiler.Showing = (FrameProfiler.Mode)(((int)profiler.Showing + 1) % 3);
        if (actions.Pressed(InputAction.QuickSave)) host.Saves.QuickSaveRequested = true;
        if (actions.Pressed(InputAction.QuickLoad)) host.Saves.QuickLoadRequested = true;
        if (actions.Pressed(InputAction.FloorUp)) host.Interiors.StepFloor(1);
        if (actions.Pressed(InputAction.FloorDown)) host.Interiors.StepFloor(-1);
        host.Modding.PressKeyActions(actions);
        if (_hud is not null)
        {
            // Panning, or leaving for the free camera, lets go of the character the camera follows; turning and
            // zooming keep it, as in the Vulkan host.
            if (actions.Held(InputAction.MoveForward) || actions.Held(InputAction.MoveBack) ||
                actions.Held(InputAction.MoveLeft) || actions.Held(InputAction.MoveRight) ||
                actions.Pressed(InputAction.ToggleFreeCamera)) _hud.Follow = null;
            if (_tour.Active && HostInput.CameraInput(actions)) EndTour();
        }
    }

    /// <summary>
    /// A window point in the interface's pixels (the framebuffer's, or the render size's while the interface is drawn with a stretched picture).
    /// </summary>
    Vector2 Pixels(Vector2 p)
    {
        var pixels = _window.FramebufferSize;
        var (width, height) = _upscaling.UiSize(pixels.X, pixels.Y);
        return p * new Vector2(width / (float)Math.Max(_window.Size.X, 1), height / (float)Math.Max(_window.Size.Y, 1));
    }

    /// <summary>
    /// Either key is held on any keyboard.
    /// </summary>
    bool Held(SilkKey a, SilkKey b) => _input.Keyboards.Any(k => k.IsKeyPressed(a) || k.IsKeyPressed(b));

    /// <summary>
    /// A Ctrl key is held.
    /// </summary>
    bool Ctrl() => Held(SilkKey.ControlLeft, SilkKey.ControlRight);

    /// <summary>
    /// An Alt key is held.
    /// </summary>
    bool Alt() => Held(SilkKey.AltLeft, SilkKey.AltRight);

    /// <summary>
    /// Metal keeps F10 for its settings; the shared debug menu is on Ctrl+F10 (or another binding, except F10).
    /// </summary>
    bool DebugToggle(SilkKey key) => key == SilkKey.F10
        ? Ctrl()
        : KeyMap.Map(key) is { } mapped && mapped != EngineKey.F10 &&
          host.Session.Bindings.Get(InputAction.ToggleDebugMenu).Contains(Binding.Of(mapped));

    #endregion

    #region Stills

    /// <summary>
    /// A --screenshot run: the simulation freezes after the first frame and the loop saves its pictures.
    /// </summary>
    bool _still;

    /// <summary>
    /// The still's first frame has prepared it.
    /// </summary>
    bool _stillPrepared;

    /// <summary>
    /// The still's panels, one picture each (null: the plain world).
    /// </summary>
    string?[] _stillPanels = [];

    /// <summary>
    /// The panel being pictured.
    /// </summary>
    int _stillPanel;

    /// <summary>
    /// The frames the panel has warmed up.
    /// </summary>
    int _stillPanelFrames;

    /// <summary>
    /// The still's panels, or the one shared layout a run opens by name.
    /// </summary>
    void PrepareStills()
    {
        // The still's selection, --move-to walk and --ticks happen on the first frame: its Settle calls upload textures through
        // the open frame (Metal cannot open one before a drawable exists), and the loop then only lets the picture warm up.
        _still = host.WorldOptions.Screenshot is not null;
        _stillPanels = _hud is not null && _still ? host.ScreenshotScenes.StillPanels() : new string?[] { null };
        // A run can still open one shared layout by name for manual review; the still loop owns its panels.
        if (!_still && _hud is not null && host.GameOptions.UiPanel is { Length: > 0 } selectedPanel
            && selectedPanel is not ("trade" or "talk" or "edited"))
            _hud.ShowUiPanel(selectedPanel is "hud" or "hud-expanded" ? null : selectedPanel, selectedPanel == "hud-expanded");
    }

    /// <summary>
    /// Opens a still's panel (false: it could not open).
    /// </summary>
    bool BeginStillPanel(string? panelName)
    {
        if (panelName == "trade")
        {
            if (host.Player is null || !host.ScreenshotScenes.ShowcaseTrade()) return false;
            // The trade picture shows a stock item's tooltip: the pointer rests on the first item.
            if (host.Player.UiFrame.FirstOrDefault(c => c.Name.StartsWith("trade-item-", StringComparison.Ordinal)
                    && !c.Name.EndsWith("-background", StringComparison.Ordinal)
                    && !c.Name.EndsWith("-icon", StringComparison.Ordinal)) is { } item)
                host.Player.MouseMove(new Vector2(item.Bounds.X + item.Bounds.Width / 2, item.Bounds.Y + item.Bounds.Height / 2));
            return true;
        }
        if (panelName == "talk") return host.Player is not null && host.ScreenshotScenes.ShowcaseTalk();
        if (panelName == "edited" && host.Player is not null)
        {
            host.Player.CharacterEditor.ShowcaseEdit();
            host.Session.AdvanceSimulation(host.Session.Ticks.TickSeconds);
        }
        if (panelName?.StartsWith("editor", StringComparison.Ordinal) == true && _hud is not null)
        {
            _hud.ShowUiPanel(panelName);
            host.CharacterEditor.EditorCamera();
        }
        return true;
    }

    /// <summary>
    /// Shows a still's panel on its first frame.
    /// </summary>
    void ApplyStillPanel(string? panelName)
    {
        if (host.Player is null) return;
        if (host.GameOptions.TitlePreview) host.Player.Frontend.ShowTitle();
        else if (_hud is not null && panelName is not ("trade" or "talk"))
            _hud.ShowUiPanel(panelName is "hud-expanded" or "edited" ? null : panelName, panelName == "hud-expanded");
        if (_hud is not null) host.TitleScreen.ApplyTitleCamera();
    }

    /// <summary>
    /// Keeps a still's panel staged while it warms up.
    /// </summary>
    void KeepStillPanel(string? panelName)
    {
        if (host.Player is null) return;
        if (_hud is not null && panelName?.StartsWith("editor", StringComparison.Ordinal) == true) host.CharacterEditor.EditorCamera();
        if (_hud is not null) host.TitleScreen.ApplyTitleCamera();
    }

    /// <summary>
    /// A still's frame: the panel to picture opened and staged (false: none left).
    /// </summary>
    bool ShowStillPanel(Vector2D<int> size)
    {
        // A still freezes the simulation after PrepareStill: only the panel and the warm-up frames change, never the tick.
        host.FrameRunner.TickAhead = false;
        if (_hud is not null)
        {
            _hud.Width = size.X;
            _hud.Height = size.Y;
        }
        bool panelReady = false;
        while (_stillPanel < _stillPanels.Length)
        {
            string? candidate = _stillPanels[_stillPanel];
            if (_stillPanelFrames == 0 && !BeginStillPanel(candidate))
            {
                _stillPanel++;
                continue;
            }
            panelReady = true;
            break;
        }
        if (!panelReady) return false;
        string? panelName = _stillPanels[_stillPanel];
        if (_stillPanelFrames == 0) ApplyStillPanel(panelName);
        KeepStillPanel(panelName);
        return true;
    }

    /// <summary>
    /// Saves the panel's picture once it has warmed up (false: the last one is saved).
    /// </summary>
    bool CaptureStill(GpuTexture picture)
    {
        // A panel's item icons are drawn after the frame that asks for them, and their textures stream in: let a UI still
        // wait for them (up to a bound), while an ordinary world still keeps its 40 frames. The simulation stays frozen.
        int pendingIcons = (_characters?.PendingIcons ?? 0) + (_hud?.ItemCells.PendingIconFiles ?? 0);
        bool pendingStillContent = pendingIcons > 0 || _objects is { StagePropPending: true } || _objects is { PendingBuildingIcons: > 0 };
        if (_still)
        {
            _stillPanelFrames++;
            if (_stillPanelFrames >= 40 && (!pendingStillContent || _stillPanelFrames >= 400))
            {
                string? panelName = _stillPanels[_stillPanel];
                if (_foliage is not null && _stillPanel == _stillPanels.Length - 1)
                {
                    Console.WriteLine($"metal     foliage: {_foliage.DrawnInstances} instances, {_foliage.DrawnBlades} blades, "
                        + $"{_foliage.DrawCalls} calls");
                }
                Capture(_ctx, picture, host.ScreenshotScenes.StillPicturePath(panelName));
                _stillPanel++;
                _stillPanelFrames = 0;
                if (_stillPanel >= _stillPanels.Length) return false;
            }
        }
        return true;
    }

    /// <summary>
    /// The backbuffer's picture as a PNG (the readback's rows are the picture's own: Metal draws right side up).
    /// </summary>
    static void Capture(MetalContext ctx, GpuTexture backbuffer, string path)
    {
        WritePicture(ctx, backbuffer, path);
        Console.WriteLine($"shot      {path} ({backbuffer.Desc.Width}x{backbuffer.Desc.Height})");
    }

    /// <summary>
    /// Writes the control channel's (or photo mode's) <paramref name="picture"/> to <paramref name="file"/> and gives the size it saved.
    /// </summary>
    (int Width, int Height) SaveControlPicture(GpuTexture picture, string file)
    {
        WritePicture(_ctx, picture, file);
        return (picture.Desc.Width, picture.Desc.Height);
    }

    /// <summary>
    /// Writes the picture to <paramref name="path"/> as a PNG (its folder made, alpha opaque).
    /// </summary>
    static void WritePicture(MetalContext ctx, GpuTexture picture, string path)
    {
        var pixels = ctx.Readback(picture);
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (dir is not null) Directory.CreateDirectory(dir);
        PngWriter.Write(path, picture.Desc.Width, picture.Desc.Height, pixels);
    }

    #endregion

    #region Frame loop

    /// <summary>
    /// A save load or a new game swapped the world after the first frame: the objects and foliage settle at the new camera.
    /// </summary>
    bool _settleAfterWorldLoad;

    /// <summary>
    /// A frame has been drawn.
    /// </summary>
    bool _worldHasRendered;

    /// <summary>
    /// The overlay pass every frame reuses (<see cref="DrawOverlayPass"/>): its vertex, chunk and run lists keep their capacity, where a pass made
    /// each frame grew them from empty (several MB of large arrays a frame).
    /// </summary>
    DebugOverlay.OverlayPass? _overlayPass;

    /// <summary>
    /// F12's simulation row and its parts, from the world's tick profile.
    /// </summary>
    SimProfileWindow _simProfile = null!;

    /// <summary>
    /// The overlay F12's chart draws with: the debug face baked at <see cref="_profilerFacePixels"/> (made on first use, again when the scale
    /// changes).
    /// </summary>
    DebugOverlay? _profilerFace;

    /// <summary>
    /// The size <see cref="_profilerFace"/>'s glyphs are baked at.
    /// </summary>
    float _profilerFacePixels;

    /// <summary>
    /// The loop's clock.
    /// </summary>
    Stopwatch _clock = null!;

    /// <summary>
    /// The previous frame's time on the clock.
    /// </summary>
    double _last;

    /// <summary>
    /// The seconds the frame-rate counter has gathered.
    /// </summary>
    double _fpsWindow;

    /// <summary>
    /// The seconds since the window title was written.
    /// </summary>
    double _titleTimer;

    /// <summary>
    /// When the last trace line was written.
    /// </summary>
    double _traceAt;

    /// <summary>
    /// When the last native trace lines were written.
    /// </summary>
    double _nativeAt;

    /// <summary>
    /// The last frame's wait for a drawable, in milliseconds.
    /// </summary>
    double _lastWait;

    /// <summary>
    /// The last frame's recording time, in milliseconds.
    /// </summary>
    double _lastRecord;

    /// <summary>
    /// The frames drawn.
    /// </summary>
    int _frames;

    /// <summary>
    /// The frames the frame-rate counter has gathered.
    /// </summary>
    int _fpsFrames;

    /// <summary>
    /// The frame-rate line.
    /// </summary>
    string _fpsText = "";

    /// <summary>
    /// MEITOU_METAL_TRACE=1: the loop's trace lines and watchdog.
    /// </summary>
    bool _trace;

    /// <summary>
    /// The stats panel's lines.
    /// </summary>
    readonly List<string> _statsLines = [];

    /// <summary>
    /// When the streamers went quiet (0: busy).
    /// </summary>
    double _streamingIdleSince;

    /// <summary>
    /// When the managed heap was last trimmed.
    /// </summary>
    double _lastManagedTrim = double.NegativeInfinity;

    /// <summary>
    /// The cursor mode the window was last given.
    /// </summary>
    Silk.NET.Input.CursorMode _windowCursor = Silk.NET.Input.CursorMode.Normal;

    /// <summary>
    /// The system cursor's shape.
    /// </summary>
    readonly FrameGenerationSetup.SystemPointer _systemPointer = new();

    /// <summary>
    /// A save load or a new game swapped the world: after the first frame the streamers settle at the new camera.
    /// </summary>
    internal void WorldSettled()
    {
        // A save load or a new game swaps the world after the first frame: force the object and foliage streamers
        // to settle at the new camera, as the first world does at frame 0. Otherwise they can stay empty until the
        // camera moves, even though the characters and the simulation are already there.
        if (_worldHasRendered) _settleAfterWorldLoad = true;
    }

    /// <summary>
    /// The loop's clock and trace, then frames until the window closes or the game quits.
    /// </summary>
    void RunLoop()
    {
        _clock = Stopwatch.StartNew();
        _trace = Environment.GetEnvironmentVariable("MEITOU_METAL_TRACE") == "1";
        if (_trace)
        {
            var watchdog = new Thread(() =>
            {
                while (true)
                {
                    Thread.Sleep(2000);
                    Console.WriteLine($"metal     trace watchdog: main loop at frame {Volatile.Read(ref _frames)}");
                }
            }) { IsBackground = true, Name = "metal trace" };
            watchdog.Start();
        }
        // Loading can take long enough for the terminal that started the game to take focus back: bring the game forward again
        // before the interactive loop (its title and FPS are watched there).
        _display.Activate();
        while (!_window.IsClosing && !_quit)
        {
            _bench.Lap(PlayBench.BenchTail);
            _window.DoEvents();
            if (_window.IsClosing) break;
            if (!Frame()) break;
        }
    }

    /// <summary>
    /// One frame: the world advanced (or the still staged), the shared frame drawn, the overlays, the present and the pictures (false: the run ends).
    /// </summary>
    bool Frame()
    {
        Rendering.Frame.FrameTick.Advance();
        RepeatMenuKey();
        if (host.DevConsoleHost.ControlQuit) return false;
        double now = _clock.Elapsed.TotalSeconds, frameStart = now, dt = now - _last;
        _last = now;
        TraceFrame(now, dt);
        // The interface's size: the screen's, or the render size when the Disabled upscaler draws it with the picture.
        _upscaling.Update();
        var screen = _window.FramebufferSize;
        var (uiWidth, uiHeight) = _upscaling.UiSize(screen.X, screen.Y);
        var size = new Vector2D<int>(uiWidth, uiHeight);
        var pointerMouse = _input.Mice.FirstOrDefault();
        var pointerAt = pointerMouse is null ? Vector2.Zero : Pixels(pointerMouse.Position);
        host.DevConsoleHost.ConsolePointer = pointerAt;
        ShowLoadBar();
        CountFps(dt);
        if (!_still && !_bench.BeginFrame(dt)) return false;
        bool highlighting = false;
        if (!_still) highlighting = AdvanceWorld(dt);
        else if (!ShowStillPanel(size)) return false;
        PollControl();
        // Ctrl+/ records the next complete frame for Xcode. Start before BeginFrame makes the command buffer and stop
        // after EndFrame commits the present, so the trace holds exactly one frame rather than the three in flight.
        MetalGpuCapture? gpuCapture = StartGpuCapture();
        _bench.Lap(5);

        // A live resize can leave the window without pixels for a moment: wait for the next frame instead of spinning
        // the main thread (the window would stop responding to its own resize).
        bool began = _ctx.BeginFrame();
        if (!began)
        {
            if (gpuCapture is not null)
            {
                // No frame yet: discard the empty capture and ask for the next frame instead.
                gpuCapture.Abort();
                _gpuCaptureRequested = true;
            }
            if (host.ScreenshotRequested && host.AgentChannel.ShotPath is not null && ++host.ShotNoFrame >= 30)
                host.AgentChannel.ControlShotFailed("the frame cannot be drawn (window minimised or device lost)");
            Thread.Sleep(1);
            return true;
        }
        host.ShotNoFrame = 0;
        (_shotFrame, host.ScreenshotRequested) = (host.ScreenshotRequested, false);
        _bench.FrameBegun();
        if (!_bench.Active) host.DebugMenu.Profiler?.BeginFrame();   // the play benchmark runs the stage clock itself
        SettleBeforeDraw();
        long recordStart = Stopwatch.GetTimestamp();
        // The world draws into the picture: the backbuffer, or while it is stretched a target of the render size.
        var picture = _ctx.Picture;
        var worldSize = new Vector2D<int>(picture.Desc.Width, picture.Desc.Height);
        // The editor's scene: in the Meitou UI the bar, drawn by the world pass below from the editor's camera (CharacterEditorHost); else the
        // original's stage, the character and its platform drawn into the stage texture the interface shows over the world.
        var editorBarFrame = _hud is { CharacterEditor.EditorOpen: true } ? host.CharacterEditor.Bar.BeginEditorBar(worldSize.X, worldSize.Y) : null;
        PrepareDrawInputs(highlighting);
        // The frame's inputs, as WorldFrame.Draw prepares them: the weather at the camera, the atmosphere's tables for the sun and the
        // eye's height, the fog distance the light ends at, and the view distance that keeps the haze complete before the far plane.
        bool titleLook = _hud is not null && host.TitleScreen.TitleVisible;
        float hour = editorBarFrame is not null ? EditorBarScene.EditorBarHour
            : host.Transitions.PresentationHour ?? (titleLook ? host.TitleScreen.TitleHour : (float)host.Session.Clock.HourOfDay);
        var aspect = size.X / (float)Math.Max(size.Y, 1);
        var eye = host.Camera.Eye;
        var view = host.Camera.View;
        DrawSharedFrame(worldSize, now, titleLook, hour);
        if (editorBarFrame is { } barFrame) host.CharacterEditor.Bar.EndEditorBar(barFrame, worldSize.X, worldSize.Y);
        var shown = ShowPicture(picture);
        // The feedback screenshot: the frame without the menus, the settings, the debug overlays and the pointer (FeedbackCapture).
        bool feedbackShot = host.FeedbackCapture.FeedbackShotRequested && _hud is not null && !_still;
        if (_hud is not null) _hud.FeedbackPanel.ShotWithoutMenus = feedbackShot;
        if (_overlay is not null) DrawOverlays(_overlay, size, dt, eye, view, aspect, shown, feedbackShot, pointerMouse, pointerAt);
        PresentFrame(gpuCapture, recordStart);
        _bench.FramePresented(_lastRecord);
        if (!_bench.Active) host.DebugMenu.Profiler?.EndFrame();
        TrimManagedHeap(now);
        SavePictures(shown, feedbackShot);
        if (!CaptureStill(shown)) return false;
        UpdateTitle(dt);
        double period = FramePeriod();
        if (period > 0) GameLoop.Limit(_clock, frameStart, period);
        if (host.GameOptions.QuitAfter is { } quitAfter && now >= quitAfter) return false;
        return true;
    }

    /// <summary>
    /// Once per frame, after the world advanced: the dev console's pending <c>version --say</c> bubble, the control channel's poll (the console's
    /// commands registered, the <c>--exec</c> list, the command file, the timed screenshot) and the screenshot request, which a shown camera
    /// grid delays two frames. Not in a still, and not without the interface the console and the channel's commands work on.
    /// </summary>
    void PollControl()
    {
        if (_hud is null || _still) return;
        host.DevConsoleHost.PumpPendingSay();
        host.AgentChannel.PollControl();
        host.ScreenshotRequested = _hud.GateScreenshot(host.ScreenshotRequested);
    }

    /// <summary>
    /// The seconds a frame should take, 0 for no wait. In front: the frame limit, only without vsync (vsync already paces the present). Not in
    /// front (<see cref="MetalDisplay.InBackground"/>), AppKit stops pacing the presents, so vsync and the limit no longer hold:
    /// <see cref="BackgroundPacing"/>. A still or a benchmark is paced as in front.
    /// </summary>
    double FramePeriod()
    {
        if (!_still && !_bench.Active && _display.InBackground)
            return BackgroundPacing.Period(_display.VSync, _fpsLimit, _display.RefreshRate);

        return !_display.VSync && _fpsLimit > 0 ? 1.0 / _fpsLimit : 0;
    }

    /// <summary>
    /// MEITOU_METAL_TRACE: the frame's timings each second, the native state and the streaming every five.
    /// </summary>
    void TraceFrame(double now, double dt)
    {
        if (_trace && now - _traceAt >= 1)
        {
            _traceAt = now;
            Console.WriteLine($"metal     trace t={now:0.0}s frame {_frames}, window {_window.Size.X}x{_window.Size.Y} points, " +
                $"framebuffer {_window.FramebufferSize.X}x{_window.FramebufferSize.Y} pixels, cpu {dt * 1000:0.0} ms " +
                $"(drawable {_lastWait:0.0} ms, record {_lastRecord:0.0} ms), gpu {_ctx.LastGpuMilliseconds:0.0} ms");
        }
        if (_trace && now - _nativeAt >= 5)
        {
            _nativeAt = now;
            Console.WriteLine($"metal     native {_display.NativeWindowState()}");
            Console.WriteLine($"metal     resources {_ctx.ResourceSummary()}");
            Console.WriteLine($"metal     streaming terrain {_streamer?.Pending ?? 0} ({(_streamer is null || _streamer.Idle ? "idle" : "busy")}), " +
                $"objects {_objects?.Pending ?? 0}, foliage {_foliage?.Pending ?? 0}, cull groups {_foliage?.LastCullGroups ?? 0}, " +
                $"cull dispatches {_foliage?.GpuCullDispatches ?? 0}");
            if (_streamer is not null) Console.WriteLine($"metal     terrain stream: {_streamer.Describe()}");
            if (_memoryGuard is not null) Console.WriteLine($"metal     memory guard {_memoryGuard.Status}");
            if (_objects is not null) Console.WriteLine($"metal     objects resident: {_objects.ResidentDescription}");
            if (_foliage is not null) Console.WriteLine($"metal     foliage resident: {_foliage.ResidentDescription}");
            if (_characters is not null) Console.WriteLine($"metal     characters: {_characters.Describe()}");
        }
    }

    /// <summary>
    /// The background-loading bar, in the interface's mode.
    /// </summary>
    void ShowLoadBar()
    {
        // The original's background-loading bar follows the interface's mode, as on Vulkan; the Metal host keeps the same shared bar.
        bool faithfulUi = _hud?.UiMode == Meitou.Data.Ui.UiMode.Faithful;
        host.Loader.LoadBar.Update(faithfulUi ? host.Loader.PendingLoads() : 0);
        if (_hud is not null) _hud.LoadBar = host.Loader.LoadBar;
        if (host.Loader.Screen is not null) (host.Loader.Screen.LoadBar, host.Loader.Screen.Faithful) = (host.Loader.LoadBar, faithfulUi);
    }

    /// <summary>
    /// The frame-rate counter over the last quarter second.
    /// </summary>
    void CountFps(double dt)
    {
        // The counter is the mean over the last quarter second, so one late frame does not read as a drop; then a frame's work
        // (its time without the waits) and its whole time in brackets.
        _fpsWindow += dt;
        _fpsFrames++;
        if (_fpsWindow >= 0.25)
        {
            _fpsText = string.Create(CultureInfo.InvariantCulture,
                $"{_fpsFrames / _fpsWindow:0} fps  ({_fpsWindow * 1000 / _fpsFrames:0.0} ms)");
            _fpsWindow = 0;
            _fpsFrames = 0;
        }
    }

    /// <summary>
    /// The simulation, the camera and the world's state for this frame (the Highlight key's state).
    /// </summary>
    bool AdvanceWorld(double dt)
    {
        // F7 and the agent channel's `hud hide` hide the interface, as on Vulkan; --no-population has none to show.
        if (_hud is not null) _hud.UiVisible = !host.AgentChannel.InterfaceHidden && !host.GameOptions.NoPopulation;
        AdvanceSession(dt);
        FollowWithCamera(dt);
        _bench.Lap(3);
        // The pointer's Ctrl/Alt modifiers and the Highlight key (Alt): labels on the ground items near the focus, signs and the hover
        // outlines agree.
        bool ctrlHeld = Ctrl();
        bool altHeld = host.Input.HighlightHeld();
        bool highlighting = altHeld && !host.Transitions.Covered && !host.TitleScreen.TitleVisible && _hud is { UiVisible: true } &&
            _settings?.Modal != true && !host.Session.Camera.IsFree;
        if (_hud is not null)
        {
            _hud.CtrlHeld = ctrlHeld;
            _hud.AltHeld = altHeld;
            _hud.GroundItemPicks.HighlightFocus = highlighting ? host.Camera.Target : null;
        }
        if (_objects is not null) _objects.HighlightSigns = highlighting;
        UpdateWorldViews(dt);
        return highlighting;
    }

    /// <summary>
    /// Edge scrolling, the duel, the session's ticks, the saves and menus, the scene load and the sky arrival.
    /// </summary>
    void AdvanceSession(double dt)
    {
        // Edge scrolling only while the world owns the pointer (the interface is visible and not dragging a panel).
        host.Session.Camera.Settings.EdgeScroll = host.Config.EdgeScroll != false;
        host.Session.Camera.Strategy.EdgePointer = host.Transitions.Covered || _hud is not null && host.TitleScreen.TitleVisible || _settings?.Modal == true ||
            _hud is { UiVisible: false } or { UiCapturesPointer: true } ? null : WindowPointer.InWindow(_window);
        host.CameraSync.UpdateCameraLeash(_tourHolds || _tour.Active);

        // The duel restarts between ticks when Backspace asks or its measured lap ends; its sun then holds at the lap's hour.
        if (_hud is not null) host.Duel.DuelFrame(false);
        AdvanceTicks(dt);
        if (_hud is not null)
        {
            host.News.Pump();
            host.Saves.HandleSaves(dt);
            host.NewGame.HandleNewGame();
            host.NewGame.HandleMainMenu();
        }
        host.Transitions.StepSceneLoad();
        host.Transitions.AdvanceSkyArrival(dt);
        _bench.Lap(2);
    }

    /// <summary>
    /// The world's ticks for the frame (none while covered) and the duel's held clock, timed for the play benchmark (its tick profile on).
    /// </summary>
    void AdvanceTicks(double dt)
    {
        host.Session.World.Profile.Enabled = _bench.Active || host.DebugMenu.Profiler is { Showing: not FrameProfiler.Mode.Off };
        long started = Stopwatch.GetTimestamp();

        host.CameraSync.UpdateLoadingPause();
        if (!host.Transitions.Covered) host.Session.Advance(dt);
        if (_hud is not null) host.Duel.DuelHoldClock();

        double ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        _bench.Updated(ms);   // before SimProfile, which clears the world's tick profile
        if (host.DebugMenu.Profiler is { } profiler) _simProfile.SimProfile(profiler, ms);   // F12's sim row and its parts
    }

    /// <summary>
    /// The profiler header's video memory: Metal's allocated size against the game's GPU budget.
    /// </summary>
    (ulong Used, ulong Budget) ProfilerMemory() => ((ulong)_ctx.Device.CurrentAllocatedSize, _memoryBudget);

    /// <summary>
    /// The tour or the rig moves the camera, the editors and the title stage it, and the focus follows.
    /// </summary>
    void FollowWithCamera(double dt)
    {
        // The squad tour and character flights hold the camera while they fly; otherwise the rig owns the view.
        if (_photo is { Active: true } && (host.Transitions.Covered || host.TitleScreen.TitleVisible)) _photo.Abandon();   // its world is gone
        if (!_tourHolds) host.CameraSync.ApplyCamera(host.Session.CameraAt());

        // The near tree fade (FoliageNearFade): the gameplay camera only, not the free camera, a flight or the title.
        if (_foliage is not null) _foliage.NearFade.Gameplay = !host.Session.Camera.IsFree && !_tourHolds && !host.TitleScreen.TitleVisible;
        _photo?.Apply();   // the roll, lens, exposure and hour for this frame's draw, over the camera the rig just placed
        if (_tour.Active && !_tour.Advance(dt, host.Camera, TourPosition)) EndTour();
        host.Gpu.Ahead = _tour.ArrivalEye(TourPosition) ?? host.Transitions.LoadAhead;
        if (_hud is not null)
            host.Gpu.Kept = host.Config.KeepTexturesAtCharacters
                ? [.. _hud.PortraitBar.SquadBarMembers().Select(c => TourPosition(c.Id)).OfType<Vector3>()] : [];
        if (!_tourHolds && _hud is not null)
        {
            host.Sandbox.SandboxFollowCamera();
            host.Sandbox.FollowCamera();
            host.CharacterEditor.EditorCamera();
        }
        // The merged character editor is shared with Vulkan: a new game opens it once the squad is in the snapshot, and the world resumes
        // when it closes.
        host.CharacterEditor.OpenPendingEditor();
        host.CharacterEditor.ResumeAfterCreation();
        if (_hud is not { CharacterEditor.EditorOpen: true })
        {
            host.CharacterEditor.ClearEditorStage();
            host.CharacterEditor.Bar.ClearEditorBar();
        }
        if (!_tourHolds && _hud is not null) host.TitleScreen.ApplyTitleCamera();
        // A flight puts the focus where it lands, so the towns there populate during the flight; otherwise the
        // followed character's pivot is already in the rig.
        host.CameraSync.ViewAspect = _window.Size.X / (float)Math.Max(_window.Size.Y, 1);
        host.CameraSync.SendFocus(_tour.Active && _tour.Current is { } tourLanding && TourPosition(tourLanding) is { } tourAt ? tourAt
            : _tourHolds ? host.Camera.Target : null);
        // The strategy camera's eye clearance for the followed character and the tour's arcs over hills.
        if (host.Transitions.SkyArrival is null && _hud is not null && !host.TitleScreen.TitleVisible
            && (_tour.Active || !host.Session.Camera.IsFree && !_tourHolds))
        {
            var clearEye = host.Camera.Eye;
            float shortfall = host.Session.Camera.EyeGroundAt(clearEye.X, clearEye.Z, clearEye.Y) +
                Meitou.Data.World.KenshiCamera.EyeClearance(host.Camera.Distance) - clearEye.Y;
            // Over a hair only.
            if (shortfall > 1e-3f) host.Camera.Target += new Vector3(0, shortfall, 0);
        }

        host.CameraSync.SendView();
    }

    /// <summary>
    /// The title battle, the sky arrival, the audio, the navmesh, the buildings, the interior view and the tick ahead.
    /// </summary>
    void UpdateWorldViews(double dt)
    {
        if (!host.Transitions.Covered && _hud is not null && host.TitleScreen.TitleVisible) host.TitleScreen.TitleBattle?.Advance(dt);
        if (host.Transitions.SkyArrival is not null)
        {
            host.CameraSync.ApplyCamera(host.Session.Camera.Current);
            if (_hud is not null) host.TitleScreen.ApplyTitleCamera();
            host.Transitions.ApplySkyArrival();
        }
        if (!host.Transitions.Covered) host.Sound.UpdateAudio(dt);
        _bench.Lap(4);
        host.NavStreamer.UpdateNav();
        host.DebugOverlays.UpdateNavOverlay();
        if (_hud is not null) host.DebugOverlays.UpdateInspectorOverlay();
        if (_hud is not null) host.TownRangeRing.Update();
        // Diagnostic isolation for the far-travel freeze: skip the runtime building/ground-item/lamps diff.
        if (Environment.GetEnvironmentVariable("MEITOU_METAL_NO_BUILDINGS") != "1") host.BuildingSync.UpdateBuildings();
        // The interior view (docs/formats/zones.md): the player's building opens, its upper floors and their characters are hidden.
        // It must run before the character draw list (which carries aboveFloor) and before the shadow casters.
        host.Interiors.UpdateInteriorView();
        // The next world tick may run on its own thread while the frame is drawn, as in the Vulkan loop (docs/simulation.md "Tick ahead").
        host.FrameRunner.TickAhead = !host.Transitions.Covered && host.Transitions.SkyArrival is null && !host.Duel.IsDuel && !host.TitleScreen.TitleVisible
            && !host.Player.CharacterEditor.EditorOpen && host.GameOptions.PlayBench is null && host.FrameRunner.TickAheadWanted();
    }

    /// <summary>
    /// Ctrl+/: starts a capture of this frame once the world has drawn one.
    /// </summary>
    MetalGpuCapture? StartGpuCapture()
    {
        MetalGpuCapture? gpuCapture = null;
        if (_gpuCaptureRequested)
        {
            _gpuCaptureRequested = false;
            // Never start during the loading frames: they create and upload most of the world's resources, and a
            // capture that spans them can write many gigabytes before the first picture exists.
            if (_frames < 1)
            {
                Console.WriteLine("metal     gpu capture: wait until the world has drawn a frame, then press Ctrl+/ again");
            }
            else
            {
                gpuCapture = MetalGpuCapture.TryStart(_ctx.Queue, out string? captureError);
                Console.WriteLine(gpuCapture is not null
                    ? $"metal     gpu capture: {gpuCapture.OutputPath}"
                    : $"metal     gpu capture unavailable: {captureError}");
            }
        }
        return gpuCapture;
    }

    /// <summary>
    /// A still's first frame prepares it; a swapped world settles its objects and foliage.
    /// </summary>
    void SettleBeforeDraw()
    {
        if (_still && !_stillPrepared)
        {
            host.ScreenshotScenes.PrepareStill(_ctx, finish: false);
            _stillPrepared = true;
        }
        // The world swaps in the load's last stage, with the load still active: its destination is the streamers' arrival point and the camera is
        // still the sky's, and the settle would wait for objects the frames that end the load have to bring. It waits for the load to end.
        if (_settleAfterWorldLoad && host.Transitions.ActiveSceneLoad is null)
        {
            _settleAfterWorldLoad = false;
            Console.WriteLine($"metal     settling objects and foliage at the loaded view");
            ShareViewPoints();
            _objects?.Settle(host.Camera.Eye);
            _foliage?.Settle(host.Camera.Eye);
        }
    }

    /// <summary>
    /// Gives the object and foliage streamers this frame's arrival point and kept points, which the draw would only hand them after the settle (they
    /// would settle with the last frame's: while an arrival point is set a mesh is requested only near it).
    /// </summary>
    void ShareViewPoints()
    {
        var kept = ObjectStreamer.MergeKept(host.Gpu.Kept, host.Camera.Eye);
        if (_objects is not null) (_objects.Ahead, _objects.Kept) = (host.Gpu.Ahead, kept);
        if (_foliage is not null) (_foliage.Ahead, _foliage.Kept) = (host.Gpu.Ahead, kept);
    }

    /// <summary>
    /// The first frame's settle, the portrait requests and the hover outlines the shared draw needs.
    /// </summary>
    void PrepareDrawInputs(bool highlighting)
    {
        // The still's objects are all resident before the first picture, as the Vulkan screenshot path settles them (its Settle
        // opens its own frame; here the frame is the first one's).
        if (_frames == 0)
        {
            _objects?.Settle(host.Camera.Eye);
            _foliage?.Settle(host.Camera.Eye);
        }
        // What the shared draw needs before it updates the characters: the squad's portrait requests and the hover masks.
        if (_characters is not null)
        {
            _characters.PortraitRequests.Clear();
            if (_hud is not null)
            {
                foreach (var (member, cell) in _hud.PortraitBar.SquadBarMembers().Take(PortraitBar.DialogueNpcCell)
                    .Select((member, cell) => (member, cell)))
                {
                    _characters.PortraitRequests.Add(new PortraitRequest(host.Characters.PortraitKey(member.Id), cell, member.PortraitSerial));
                }

                foreach (var (id, cell) in _hud.RecordPortraits.Live)
                    _characters.PortraitRequests.Add(new PortraitRequest(host.Characters.PortraitKey(id), cell, _hud.PortraitBar.PortraitSerial(id)));
            }
        }
        // Saved pictures have neither the ground items' labels nor the hover and building outlines.
        if (_shotFrame && _hud is not null) _hud.GroundItemPicks.HighlightFocus = null;
        var hoverKeys = new List<(long Key, Vector4 Colour)>();
        bool outlines = !host.Session.Camera.IsFree && _hud is { UiVisible: true } && !host.Transitions.Covered && _settings?.Modal != true
            && !_shotFrame;
        bool outlining = host.Config.HoverOutline && outlines;
        if (outlining)
        {
            if (highlighting)
                hoverKeys.AddRange(_hud!.PointerPanel.HighlightTargets(host.Camera.Target, PointerView.HighlightRadius)
                    .Select(t => (host.Characters.DrawKey(t.Id), t.Colour)));
            else if (_hud!.PointerPanel.HoverTarget is { } hover)
                hoverKeys.Add((host.Characters.DrawKey(hover.Id), hover.Colour));
        }
        host.Gpu.HoverKeys = hoverKeys;
        host.Gpu.OutlinedBuildings = outlines && host.Config.BuildingOutline ? _hud!.BuildingSelection.OutlinedBuildings(hover: true) : [];
        host.Gpu.HoverOutline = _hoverOutline;
    }

    /// <summary>
    /// The shared frame draw, with the title's staged look put back after it.
    /// </summary>
    void DrawSharedFrame(Vector2D<int> size, double now, bool titleLook, float hour)
    {
        // The title stages the world as the poster: clear morning light, the sun right of the view, the moons full and the ruin
        // beside the logo. Save the gameplay values and put them back after the world pass.
        var savedClock = host.Scene.Clock;
        var savedWeather = host.Gpu.Weather;
        var savedSkyWeather = _sky.Weather;
        float? savedCloudCoverage = _sky.CloudCoverage;
        var savedCloudWind = _sky.CloudWind;
        var savedPlanetTurn = _sky.PlanetTurn;
        float savedPlanetFill = _sky.PlanetFill;
        var savedFill = _characters?.Fill ?? default;
        bool savedHidePlaced = _fogVolumes.HidePlaced;
        if (titleLook) StageTitleLook(hour);
        // One shared frame: the weather and sky preparation, streaming, shadows, the scene host pass, the post-chain scene
        // effects, the particles and the post chain, then the overlays over the finished picture. The Metal chain fills the
        // seam's Vulkan-only gaps (no reflection, GI, low-resolution particles or fog-rate target).
        PrepareSharedDraw();
        var (savedParticles, savedDensity, savedWeatherParticles) = (host.Gpu.Particles, host.Gpu.ParticleDensity, host.Gpu.WeatherParticles);
        // the staged title sky and its own particles (its dust and the fight's twisters), not the world's weather: as the title's world pass
        if (titleLook)
        {
            host.Gpu.Weather = null;
            host.Gpu.Particles = host.TitleScreen.PrepareTitleParticles(host.RealTime.Elapsed.TotalSeconds);
            host.Gpu.ParticleDensity = 0.3f;
            host.Gpu.WeatherParticles = true;
        }

        // The title's animation runs on real time; the world's (and the editor bar's) on the shown game time, still while paused, as on Vulkan.
        float time = titleLook ? (float)now / 600f : host.FrameRunner.ShownGameTime();

        if (host.FrameRunner.TickAhead) host.Session.BeginTickAhead();
        try
        {
            // Photo mode draws its own hour; the weather schedule keeps the game's.
            WorldFrame.Draw(host.Gpu, host.Scene, host.Camera, host.Render, size.X, size.Y, host.PhotoHour ?? hour, time,
                host.WorldOptions.FogDistance, weatherHour: hour);
        }
        finally
        {
            if (host.FrameRunner.TickAhead) host.Session.EndTickAhead();
            host.Gpu.Weather = savedWeather;
            (host.Gpu.Particles, host.Gpu.ParticleDensity, host.Gpu.WeatherParticles) = (savedParticles, savedDensity, savedWeatherParticles);
            if (titleLook)
            {
                host.Scene.Clock = savedClock;
                _sky.Weather = savedSkyWeather;
                _sky.CloudCoverage = savedCloudCoverage;
                _sky.CloudWind = savedCloudWind;
                _sky.PlanetTurn = savedPlanetTurn;
                _sky.PlanetFill = savedPlanetFill;
                if (_characters is not null) _characters.Fill = savedFill;
                _fogVolumes.HidePlaced = savedHidePlaced;
            }
        }
    }

    /// <summary>
    /// The finished world picture on its way to the screen, and the target the interface is drawn into. A picture that is the backbuffer goes as
    /// it is. A stretched one (the Disabled upscaler below the screen's size in full screen) is copied to the backbuffer with the nearest pixel,
    /// and the interface is drawn over it at the screen's size; or, with the interface at the render size, the interface is drawn into the
    /// picture and the present stretches that.
    /// </summary>
    GpuTexture ShowPicture(GpuTexture picture)
    {
        if (!_ctx.PictureApart) return picture;

        if (_upscaling.UiAtRenderSize)
        {
            _ctx.PresentPicture = true;
            return picture;
        }

        var cmd = (MetalCommandList)_ctx.BeginNative("post stretch");
        _composite.Stretch(cmd, picture, _ctx.Backbuffer);
        _ctx.EndNative(cmd);
        return _ctx.Backbuffer;
    }

    /// <summary>
    /// The title's poster: clear morning light, the sun right of the view and the moons full.
    /// </summary>
    void StageTitleLook(float hour)
    {
        float fill = Math.Clamp(host.Scene.Clock.SunDirection(hour).Y
            / MathF.Max(host.Scene.Clock.SunDirection(host.TitleScreen.TitleHour).Y, 1e-3f), 0, 1);
        fill = fill * fill * (3 - 2 * fill);
        _sky.Weather = Meitou.Data.World.SkyWeather.Default;
        _sky.CloudCoverage = 0.38f;
        _sky.CloudWind = TitleComposition.CloudWind(host.Camera);
        _sky.PlanetTurn = TitleComposition.MoonTurn(host.Camera);
        _sky.PlanetFill = 0.8f * fill;
        host.Scene.Clock = host.Scene.Clock with { SunTurn = TitleComposition.SunTurn(host.Scene.Clock, hour, host.Camera) };
        if (_characters is not null) _characters.Fill = new Vector3(0.064f, 0.052f, 0.04f) * fill;
        _fogVolumes.HidePlaced = true;
    }

    /// <summary>
    /// The game hours, the blood, the mods' hits and the characters' look before the shared draw.
    /// </summary>
    void PrepareSharedDraw()
    {
        host.Gpu.GameHours = host.Session.Clock.HoursSinceStart;
        host.BloodDecals.UpdateBlood();
        host.Trails.UpdateTrails();
        host.Wakes.UpdateWakes();
        host.Splashes.UpdateSplashes(host.CameraSync.ViewAspect);
        host.Modding.UpdateModHits();
        host.Modding.UpdateModFrames();
        host.Modding.UpdateModProjectiles();
        host.Modding.UpdateModEffects();
        host.Modding.UpdateModFaults();
        if (_characters is not null)
        {
            _characters.Look = Meitou.Game.Rendering.Characters.PreviewLook.Of(host.WorldOptions.Post);
            if (_hud is not null)
            {
                _hud.PortraitBar.PortraitSize = Meitou.Game.Rendering.Characters.CharacterRenderer.PortraitSizeFor(_characters.Look);
                host.ItemIconFiles.SyncIconLook();
            }
        }
    }

    /// <summary>
    /// The overlays over the finished picture (<paramref name="target"/>, <paramref name="size"/> big), then the loading screen.
    /// </summary>
    void DrawOverlays(DebugOverlay overlay, Vector2D<int> size, double dt, Vector3 eye, Matrix4x4 view, float aspect, GpuTexture target,
        bool feedbackShot, Silk.NET.Input.IMouse? pointerMouse, Vector2 pointerAt)
    {
        overlay.Target = target;
        // One overlay pass: the HUD, the direct HUD lines and the stats/settings text would otherwise each load/store the whole backbuffer.
        DrawOverlayPass(overlay, size, dt, eye, view, aspect, feedbackShot, pointerMouse, pointerAt);
        // F12's chart flushes the overlay itself: after the pass, never in a saved picture.
        if (!feedbackShot && !_shotFrame) DrawProfiler(target, size);
        // The scene changes use the same Kenshi loading screen as Vulkan; it covers the world until the sky arrival is done.
        if (host.Loader.Screen is not null && (host.Transitions.ActiveSceneLoad is not null || host.Loader.Screen.Exiting))
        {
            overlay.Target = target;
            host.Loader.Screen.Draw(size.X, size.Y);
        }
        else host.Loader.Screen?.ReleaseWhenGone();
    }

    /// <summary>
    /// F12's chart (it flushes on its own: after the overlay pass) in <see cref="_profilerFace"/>, at the debug text's scale.
    /// </summary>
    void DrawProfiler(GpuTexture target, Vector2D<int> size)
    {
        if (host.DebugMenu.Profiler is not { Showing: not FrameProfiler.Mode.Off } profiler) return;

        // The framebuffer is 2x the window's points on a Retina display: the chart lays itself out by its face's size, baked at the scale.
        float pixels = 16 * MathF.Max(1, size.X / (float)Math.Max(_window.Size.X, 1));
        if (_profilerFace is null || _profilerFacePixels != pixels)
        {
            _profilerFace?.Dispose();
            (_profilerFace, _profilerFacePixels) = (DebugOverlay.TryCreate(_ctx, pixelHeight: pixels), pixels);
        }
        if (_profilerFace is not { } face) return;

        face.Target = target;
        profiler.Draw(face, size.X, size.Y);
    }

    /// <summary>
    /// One overlay pass: the HUD, the stats and settings text and the pointer.
    /// </summary>
    void DrawOverlayPass(DebugOverlay overlay, Vector2D<int> size, double dt, Vector3 eye, Matrix4x4 view, float aspect, bool feedbackShot,
        Silk.NET.Input.IMouse? pointerMouse, Vector2 pointerAt)
    {
        // Disposing the pass draws its runs; Reset empties it for the frame.
        using var overlayPass = (_overlayPass ??= overlay.BeginPass(size.X, size.Y)).Reset(size.X, size.Y);
        if (_hud is not null)
        {
            _hud.Width = size.X;
            _hud.Height = size.Y;
            _hud.Eye = eye;
            _hud.ViewProjection = view * host.Camera.Projection(aspect, host.Camera.Near, host.Camera.ViewDistance);
            // The move order under a held right button follows the cursor once a frame, as the Vulkan host's Steer does.
            _hud.Steer();

            // The world draws the marker, so it fades with the interface hidden (F7) too.
            _hud.MoveMarker.FadeMarker();
            if (_hud.UiVisible)
            {
                _hud.Draw(overlay, size.X, size.Y, overlayPass);
                if (host.Sandbox.IsSandbox && !host.GameOptions.UiShowcase) host.Sandbox.DrawSandbox(overlay, size.X, size.Y);
            }
            else if (host.AgentChannel.InterfaceHidden && !host.Transitions.Covered && !host.GameOptions.NoPopulation)
                _hud.DrawSpeechOnly(overlay, size.X, size.Y, overlayPass);   // a clean picture keeps the speech (photo mode's Dialogue row)
        }
        bool wrote = DrawDebugText(overlay, overlayPass, size, dt, feedbackShot);
        if (DrawPhotoMode(overlay, overlayPass, size, feedbackShot)) wrote = true;
        // The mouse pointer over everything, as Vulkan draws it: the system cursor when Hardware mouse is on (enhanced, with the action's
        // pointer beside it and the hand over what a click acts on), else the game's own pointer. The free camera hides it, and saved
        // pictures never contain it.
        if (DrawPointer(overlayPass, size, feedbackShot, pointerMouse, pointerAt)) wrote = true;
        if (wrote) overlay.Flush(size.X, size.Y, null, overlayPass);
    }

    /// <summary>
    /// The debug panels (not in a saved picture) and the settings dialog (not in the feedback picture) (true: something was written).
    /// </summary>
    bool DrawDebugText(DebugOverlay overlay, DebugOverlay.OverlayPass overlayPass, Vector2D<int> size, double dt, bool feedbackShot)
    {
        // The framebuffer is 2x the window's points on a Retina display: the fixed-pixel debug text would be half size.
        float textScale = MathF.Max(1, size.X / (float)Math.Max(_window.Size.X, 1));
        bool wrote = !feedbackShot && !_shotFrame && DrawDebugPanels(overlay, overlayPass, size, dt, textScale);
        if (_settings?.Visible == true && !feedbackShot)
        {
            _settings.Draw(size.X, size.Y, overlayPass);
            wrote = true;
        }
        return wrote;
    }

    /// <summary>
    /// The fps counter, the stats panel, the frame-rate lines, the tools' hints and panels, the dev console and the debug menu, the menu over the
    /// rest (true: something was written).
    /// </summary>
    bool DrawDebugPanels(DebugOverlay overlay, DebugOverlay.OverlayPass overlayPass, Vector2D<int> size, double dt, float textScale)
    {
        bool wrote = false;
        float menuTop = (_hud is { UiVisible: true } ? _hud.HudBottom : 0) + 8, panelsBottom = menuTop;
        if (host.DebugMenu.FpsVisible && _fpsText.Length > 0)
        {
            panelsBottom = DrawFpsLabel(overlay, panelsBottom, textScale);
            wrote = true;
        }
        if (host.DebugMenu.StatsVisible)
        {
            panelsBottom = DrawStatsPanel(overlay, size, dt, panelsBottom, textScale);
            wrote = true;
        }
        if (DrawToolPanels(overlay, overlayPass, size, panelsBottom, textScale)) wrote = true;

        // The debug menu is drawn last, over every other debug panel.
        if (host.DebugMenu.DebugMenuOpen && _hud is not null)
        {
            host.DebugMenu.DrawDebugMenu(overlay, size.X, size.Y, menuTop, "Ctrl+F10", scale: textScale, pass: overlayPass);
            wrote = true;
        }
        return wrote;
    }

    /// <summary>
    /// The fps counter in a small panel below <paramref name="top"/>; returns the new bottom (the panels add their own margin).
    /// </summary>
    float DrawFpsLabel(DebugOverlay overlay, float top, float scale)
    {
        float w = _fpsText.Length * overlay.CharWidth * scale + 12 * scale, h = overlay.LineHeight * scale + 8 * scale, y = top + 8 * scale;
        overlay.Rect(8 * scale, y, 8 * scale + w, y + h, DebugOverlay.PanelColour);
        overlay.TextScaled(_fpsText, 14 * scale, y + 4 * scale, DebugOverlay.TextColour, scale);
        return y + h - 8 * scale;
    }

    /// <summary>
    /// The stats panel below <paramref name="top"/>; returns its bottom.
    /// </summary>
    float DrawStatsPanel(DebugOverlay overlay, Vector2D<int> size, double dt, float top, float scale)
    {
        _statsLines.Clear();
        _statsLines.Add($"{_fpsText}  {dt * 1000:0.00} ms  {ResolutionText()}");
        var session = host.Session;
        var camera = host.Camera;
        _statsLines.Add($"sim {session.Simulation.TotalTicks} ticks  {session.CurrentSnapshot.Characters.Count} characters  "
            + $"x{session.TimeScale:0}  {session.Clock.TimeText}");
        _statsLines.Add($"camera {camera.Target.X:0}, {camera.Target.Y:0}, {camera.Target.Z:0}  yaw {camera.Yaw * 180 / MathF.PI:0}  "
            + $"pitch {camera.Pitch * 180 / MathF.PI:0}  boom {camera.Distance:0}");
        if (_characters is not null) _statsLines.Add(_characters.Statistics());
        if (_foliage is not null)
            _statsLines.Add($"foliage {_foliage.DrawnInstances} instances, {_foliage.DrawnBlades} blades, {_foliage.DrawCalls} calls");
        return overlay.Panel(size.X, size.Y, "Metal frame (F11 hides this)", _statsLines, top, scale);
    }

    /// <summary>
    /// The hints of the teleport-on-map and explode-click modes, the pick and collision inspector's menu, the interior editor and the dev console,
    /// as on the Vulkan host's debug panels: not with the interface hidden (true: something was written).
    /// </summary>
    bool DrawToolPanels(DebugOverlay overlay, DebugOverlay.OverlayPass overlayPass, Vector2D<int> size, float top, float scale)
    {
        if (_hud is null || host.AgentChannel.InterfaceHidden) return false;
        var menu = host.DebugMenu;
        var editor = host.InteriorEditorHost;
        if (_hud.WorldMap.MapPick is not null && _hud.WorldMap.MapTabShown) menu.DrawMapPickHint(overlay, size.X, size.Y, scale, overlayPass);
        if (menu.ExplodeClickOn) menu.DrawExplodeClickHint(overlay, size.X, size.Y, scale, overlayPass);
        if (menu.InspectorMenuOpen) menu.DrawInspectorMenu(overlay, size.X, size.Y, top, scale, overlayPass);
        if (editor.InteriorEditorOpen) editor.DrawInteriorEditor(overlay, size.X, size.Y, top, scale, overlayPass);
        if (host.DevConsoleHost.ConsoleOpen) host.DevConsoleHost.DrawConsole(overlay, size.X, size.Y, scale, overlayPass);
        return true;
    }

    /// <summary>
    /// The stats lines' sizes: what the scene renders at (an upscaler's input, or the stretched picture's) and the screen's.
    /// </summary>
    string ResolutionText()
    {
        var screen = _window.FramebufferSize;
        return $"render {_ctx.SceneWidth}x{_ctx.SceneHeight}  screen {screen.X}x{screen.Y}";
    }

    /// <summary>
    /// The mouse pointer over everything: the system cursor or the game's own (true: the game's was drawn).
    /// </summary>
    bool DrawPointer(DebugOverlay.OverlayPass overlayPass, Vector2D<int> size, bool feedbackShot, Silk.NET.Input.IMouse? pointerMouse,
        Vector2 pointerAt)
    {
        bool wrote = false;
        if (!_still && !_shotFrame && !feedbackShot && pointerMouse is not null && _hud is not null)
        {
            bool pointerWorld = !host.Transitions.Covered && !host.GameOptions.NoPopulation && _settings?.Modal != true && !host.TitleScreen.TitleVisible;
            // Photo mode flies the free camera too, but its panel is worked with the pointer: hidden only while the view is turned or the panel is.
            bool freeLook = pointerWorld && host.Session.Camera.IsFree
                && (_photo is not { Active: true } || !_photo.PanelShown || host.Input.OrbitHeld());
            var cursorMode = host.Config.HardwareMouse && !freeLook ? Silk.NET.Input.CursorMode.Normal : Silk.NET.Input.CursorMode.Hidden;
            if (cursorMode != _windowCursor) pointerMouse.Cursor.CursorMode = _windowCursor = cursorMode;
            string pointerName = pointerWorld && _photo is not { Active: true } ? _hud.PointerPanel.PointerName : "arrow";
            bool enhanced = host.Config.HardwareMouse && host.Config.EnhancedHardwareMouse && !freeLook;
            bool hand = enhanced
                && (pointerWorld ? _hud.PointerPanel.PointsAtClickable(pointerName) : _settings?.OverClickable(pointerAt) == true);
            _systemPointer.Standard(pointerMouse.Cursor, hand ? Silk.NET.Input.StandardCursor.Hand : Silk.NET.Input.StandardCursor.Default);
            if (!host.Config.HardwareMouse && !freeLook)
            {
                _hud.PointerPanel.DrawPointer(pointerName, pointerAt, size.X, size.Y, overlayPass);
                wrote = true;
            }
            else if (enhanced && pointerName != "arrow")
            {
                _hud.PointerPanel.DrawPointerBeside(pointerName, pointerAt, size.X, size.Y, overlayPass);
                wrote = true;
            }
        }
        return wrote;
    }

    /// <summary>
    /// Commits the frame with the present, stops a GPU capture and counts the frame.
    /// </summary>
    void PresentFrame(MetalGpuCapture? gpuCapture, long recordStart)
    {
        _ctx.EndFrame();
        if (gpuCapture is not null)
        {
            gpuCapture.Stop();
            Console.WriteLine($"metal     gpu capture written: {gpuCapture.OutputPath}");
        }
        // Mark the covered frame: the next one may run the next stage (which can hold the thread).
        if (host.Transitions.ActiveSceneLoad is { } pendingLoad) pendingLoad.Shown = true;
        _lastWait = _display.LastDrawableWaitMilliseconds;
        _lastRecord = Stopwatch.GetElapsedTime(recordStart).TotalMilliseconds - _lastWait;
        _frames++;
        _worldHasRendered = true;
    }

    /// <summary>
    /// Collects the managed heap once the streamers have been quiet or the heap is past 4 GB (at most once a minute): compacting, the large object
    /// heap too, only where a loading screen or a menu covers the pause; else in the background.
    /// </summary>
    void TrimManagedHeap(double now)
    {
        // Once the terrain, object and foliage streamers have been quiet for two seconds, the large decode/upload
        // buffers are garbage. Collect at that idle point (at most once a minute) so the LOH does not keep them
        // for the rest of the session. Active streaming is never interrupted.
        bool streamingIdle = (_streamer?.Idle ?? true) && (_objects?.Pending ?? 0) == 0 && (_foliage?.Pending ?? 0) == 0;
        if (!streamingIdle) _streamingIdleSince = 0;
        else if (_streamingIdleSince == 0) _streamingIdleSince = now;
        var before = GC.GetGCMemoryInfo();
        bool managedHighWater = before.HeapSizeBytes > 4L << 30;
        bool wanted = streamingIdle && now - _streamingIdleSince >= 2 || managedHighWater;
        if (!wanted || now - _lastManagedTrim < 60) return;

        _lastManagedTrim = now;

        // Compacting the LOH is a stop-the-world move of every large object: 270-585 ms in play on a 4 GB heap (0.9 GB of it live), 1.6 s on a
        // larger one. Only where a loading screen or a menu covers the pause; in play a background collection, which does not move live arrays.
        // Neither the heap's size (it counts the garbage gen2 holds) nor a background collection's survivors (they count what was allocated while
        // it ran) tells the live data, so no size makes the pause worth it in play.
        bool compact = host.TitleScreen.TitleVisible || _settings?.Modal == true || host.Transitions.ActiveSceneLoad is not null || host.Loader.Screen?.Exiting == true;
        if (compact)
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        }
        else GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false, compacting: false);

        if (_trace) TraceTrim(before, compact);
    }

    /// <summary>
    /// The trace line of a trim: the heap before and after, and the LOH left.
    /// </summary>
    static void TraceTrim(GCMemoryInfo before, bool compact)
    {
        var after = GC.GetGCMemoryInfo();
        long loh = after.GenerationInfo.Length > 3 ? after.GenerationInfo[3].SizeAfterBytes : 0;
        Console.WriteLine($"metal     idle trim ({(compact ? "compacting" : "background")}): " +
            $"heap {before.HeapSizeBytes / 1048576} -> {after.HeapSizeBytes / 1048576} MB, LOH {loh / 1048576} MB");
    }

    /// <summary>
    /// The pictures asked of this frame: the screenshot, the dev console's <c>studio shot</c> and the feedback shot.
    /// </summary>
    void SavePictures(GpuTexture backbuffer, bool feedbackShot)
    {
        if (_shotFrame) SaveShot(backbuffer);
        if (host.CharacterEditor.TakeStudioShot() is { } studio) Capture(_ctx, studio.Picture, studio.Path);
        if (feedbackShot)
        {
            _hud!.FeedbackPanel.ShotWithoutMenus = false;
            var picture = _ctx.Readback(backbuffer);
            for (int i = 3; i < picture.Length; i += 4) picture[i] = 255;
            host.FeedbackCapture.FeedbackCaptured(picture, backbuffer.Desc.Width, backbuffer.Desc.Height);
        }
    }

    /// <summary>
    /// The screenshot of this frame: the file the control channel asked for, else the next <c>_screens/screenshot_n.png</c> of the install
    /// (<see cref="GameScreenshots"/>, as on Vulkan). A camera grid hidden for the picture is shown again.
    /// </summary>
    void SaveShot(GpuTexture picture)
    {
        _shotFrame = false;
        if (host.AgentChannel.ShotPath is { } shotPath)
        {
            bool saved = host.AgentChannel.SaveControlShot(file => SaveControlPicture(picture, file));
            host.Photo?.PictureSaved(shotPath, saved);
        }
        else
        {
            // The tiled shot of screens.cfg's multiplier (docs/game/ui-input.md "Screenshots") is not done on Metal.
            if (GameScreenshots.Multiplier(host.Install.Root) is >= 2 and var multiplier)
                Console.WriteLine($"shot      screens.cfg multiplier {multiplier} is not done on Metal: saving the window's picture");
            string file = GameScreenshots.Next(host.Install.Root);
            WritePicture(_ctx, picture, file);
            Console.WriteLine($"saved     {file}");
        }
        _hud?.EndScreenshot();
    }

    /// <summary>
    /// The window title: the frame rate, the camera and the game clock, twice a second.
    /// </summary>
    void UpdateTitle(double dt)
    {
        _titleTimer += dt;
        if (_titleTimer >= 0.5)
        {
            var s = host.Session.Camera.Current;
            _window.Title = $"Meitou (metal) | {_fpsText} | {(host.Session.Camera.IsFree ? "free camera" : $"boom {s.Distance:0}")} | " +
                $"{host.Session.Clock.TimeText} {host.Session.Clock.DayText} | {s.Target.X:0}, {s.Target.Z:0}";
            _titleTimer = 0;
        }
    }

    #endregion
}
#endif
