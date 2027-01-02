using System.Diagnostics;
using Meitou.Data;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Display;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Overlays;
using Meitou.Game.Title;

namespace Meitou.Game.Host;

/// <summary>
/// Loading without a frozen window (docs/engine.md "Loading"): the work that touches no GPU resource runs on workers, the renderer's set-up stays on
/// this thread in steps, and between the steps and while a worker runs the window's events are handled and a <see cref="LoadingScreen"/> frame is
/// drawn.
/// </summary>
sealed class LoadingHost(GameHost host)
{
    /// <summary>
    /// The steps of a start, in order, with their shown names and weights in the bar (measured seconds on an RTX 4070 machine, a cold start at The
    /// Hub; "view" holds the warm-up, whose bar follows <see cref="WarmProgress"/>); the bar's share of a step is its weight over the sum. The
    /// renderer's steps are named by WorldFrame.CreateGpu. "colourmap" comes only on a start that has to encode the terrain colour cache (the first),
    /// so its share is kept small though it then takes the longest.
    /// </summary>
    static readonly (string Step, string Label, double Seconds)[] StartSteps =
    [
        ("scene", "the world", 0.5), ("terrain", "terrain", 0.3), ("colourmap", "terrain colour map (first start only)", 0.3),
        ("biomes", "terrain textures", 2.0), ("sky", "sky", 0.25), ("weather", "weather", 0.15),
        ("particles", "weather effects", 0.2), ("water", "water", 0.6), ("reflections", "water", 0.1),
        ("objects", "buildings", 0.4), ("foliage", "foliage", 0.35),
        ("shadows", "lighting", 0.3), ("gi", "lighting", 0.15), ("people", "people", 0.3), ("world", "the world", 0.1),
        ("interface", "the interface", 0.3),
        ("navmesh", "paths", 0.5), ("characters", "characters", 0.2), ("finishing", "finishing", 0.4),
        ("shaders", "shaders", 3.5), ("view", "the view", 3.5),
    ];

    /// <summary>
    /// The steps of a load between scenes (<see cref="SceneTransitions"/>); "view" holds the warm-up, driven by <see cref="WarmProgress"/>.
    /// </summary>
    internal static readonly (string Step, string Label, double Seconds)[] SceneSteps =
    [
        ("read", "the save", 0.6), ("build", "the world", 0.5), ("people", "people", 0.3), ("finishing", "finishing", 0.2), ("view", "the view", 3.0),
    ];

    /// <summary>
    /// The window the start's loading frames are drawn in; null without a window (headless), once the loading screen ended, and on Metal once the
    /// start has loaded.
    /// </summary>
    ILoadingCanvas? _canvas;

    /// <summary>
    /// When the last loading frame was drawn (a <see cref="Stopwatch"/> timestamp); 0 before the first.
    /// </summary>
    long _lastLoadingFrame;

    /// <summary>
    /// The loading frames drawn since the last report.
    /// </summary>
    int _loadingFrames;

    /// <summary>
    /// The step running now, and the one the last frame was drawn in.
    /// </summary>
    string _currentStep = "", _lastFrameStep = "";

    /// <summary>
    /// The step running now ("" before the first).
    /// </summary>
    internal string CurrentStep => _currentStep;

    /// <summary>
    /// What <see cref="Rendering.Display.IMacWindow.KeepAlive(string)"/> attributes an overdue event gap to: the active loading step while
    /// <paramref name="loading"/> is true and a step has started, else <c>"a wait"</c>.
    /// </summary>
    internal string KeepAliveDuring(bool loading) =>
        loading && _currentStep.Length > 0 ? $"the loading step {_currentStep}" : "a wait";

    /// <summary>
    /// The longest time without a loading frame since the last report, and its step.
    /// </summary>
    (double Ms, string Step) _longestGap;

    /// <summary>
    /// <see cref="LoadingFrame"/> draws: the start is loading in a window.
    /// </summary>
    internal bool DrawsLoadingFrames => _canvas is not null && Screen is not null;

    /// <summary>
    /// The Vulkan display the loading frames are drawn on (the warm-up measures its frames); null on Metal and once the loading screen ended.
    /// </summary>
    internal VulkanDisplay? Display;

    /// <summary>
    /// The overlay the loading screen draws with; null once it ended.
    /// </summary>
    internal DebugOverlay? Overlay;

    /// <summary>
    /// The loading screen; null once it ended.
    /// </summary>
    internal LoadingScreen? Screen;

    /// <summary>
    /// The steps of the load running: <see cref="StartSteps"/>, or <see cref="SceneSteps"/> between scenes.
    /// </summary>
    internal (string Step, string Label, double Seconds)[] Steps = StartSteps;

    /// <summary>
    /// The original's background-loading bar (Faithful UI mode), stepped once a drawn frame.
    /// </summary>
    internal readonly ResourceLoadBar LoadBar = new();

    /// <summary>
    /// The Meitou loading screen's pictures and the mods they come from (the loading screen and the Mods page), found on first use.
    /// </summary>
    internal LoadingPictures Pictures =>
        field ??= LoadingPictures.Find(host.Assets.Find, LoadingPictures.Files(host.Assets.Configured), LoadOrder.FromInstall(host.Install).Entries);

    /// <summary>
    /// What the bar counts as the original's resource loader queue: the objects' and the characters' loads waiting (engine choice: the original's
    /// queue holds the meshes and textures it loads in the background; Meitou's terrain and foliage streaming are left out, as the original's are not
    /// in that queue).
    /// </summary>
    internal int PendingLoads() => (host.ActiveObjects?.Pending ?? 0) + (host.ActiveCharacters?.PendingLoads ?? 0);

    /// <summary>
    /// Starts on workers what need not wait for the window and the device, and goes on behind the loading screen: the game's methods compiled ahead
    /// (with code mods: once they are initialized; not for a still, which ends before play would call them), the save the title's character comes
    /// from, and the world's files, whose reading it returns (null when the host was given its scene).
    /// </summary>
    internal Task<WorldScene?>? StartWorkers()
    {
        bool still = host.WorldOptions.Screenshot is not null;
        if (!still && !host.GameOptions.NoPrecompile) host.Modding.StartWarmup();
        var sceneRead = host.LoadScene is { } readScene ? Task.Run(readScene) : null;

        // The title's character comes from the save Continue loads: read on a worker from the start too, it was 1 to 3 s of the title's boot.
        if (host.GameOptions.BootsToTitle && host.StartSave is null) TitleScreen.PrefetchTitleSave(host.Install);

        return sceneRead;
    }

    /// <summary>
    /// Opens the loading screen on the window (nothing without an overlay, e.g. headless).
    /// </summary>
    internal void BeginLoadingScreen(VulkanDisplay display)
    {
        Display = display;
        Overlay = DebugOverlay.TryCreate(display.Context, host.Assets.Find);
        if (Overlay is not null)
        {
            Screen = LoadingScreen.Create(Overlay, host.Assets.Find, host.Install.DataDirectory,
                (host.GameOptions.UiMode ?? host.Config.UiMode) == UiMode.Faithful, Pictures, host.Config.ShowsLoadingPicture,
                LoadOrder.FromInstall(host.Install).Entries, host.Assets.Configured, () => host.Config.ModLoadingScreens);
            Screen.SetMultiplayerSlides(host.Replica?.Latest?.Current);
        }
        if (display.Window is { } window && Overlay is not null)
            _canvas = new VulkanLoadingCanvas(display, window, Overlay);
        Steps = StartSteps;
    }

    /// <summary>
    /// The Metal start: <see cref="LoadingStep"/> and <see cref="AwaitLoading{T}"/> draw the loading screen (made by the Metal loop) on
    /// <paramref name="canvas"/> until <see cref="EndLoadingFrames"/>.
    /// </summary>
    internal void BeginLoadingFrames(ILoadingCanvas canvas)
    {
        _canvas = canvas;
        Steps = StartSteps;
    }

    /// <summary>
    /// The Metal start has loaded: how smooth its loading frames were, and no more of them (the loop's own frames draw the screen's exit).
    /// </summary>
    internal void EndLoadingFrames()
    {
        ReportLoading("start");
        _canvas = null;
    }

    /// <summary>
    /// A step of the load starts: the bar moves to its share and the screen is drawn once (the step itself may then hold the thread).
    /// </summary>
    internal void LoadingStep(string step)
    {
        if (Screen is null) return;
        if (!OpenLoadingFrame(out bool open, nextStep: step)) throw new LoadingCancelledException();
        if (open) CloseLoadingFrame();
    }

    /// <summary>
    /// The bar moves to the step's share (no frame is drawn: the game loop draws the next one).
    /// </summary>
    internal void SetLoadingStep(string step)
    {
        if (Screen is null) return;
        int i = Array.FindIndex(Steps, s => s.Step == step);
        if (i < 0) return;
        double total = Steps.Sum(s => s.Seconds), start = Steps.Take(i).Sum(s => s.Seconds) / total;
        Screen.Step(Steps[i].Label, start, start + Steps[i].Seconds / total, Steps[i].Seconds);
        _currentStep = step;
    }

    /// <summary>
    /// Counts one covered frame of <paramref name="seconds"/> for the loading smoothness report.
    /// </summary>
    internal void NoteCoveredFrame(double seconds)
    {
        _loadingFrames++;
        if (seconds * 1000 > _longestGap.Ms) _longestGap = (seconds * 1000, _currentStep);
    }

    /// <summary>
    /// Prints how smooth the load was and starts the count again.
    /// </summary>
    internal void ReportLoading(string what)
    {
        if (_loadingFrames == 0) return;
        Console.WriteLine($"loading   {what}: {_loadingFrames} frames, the longest gap {_longestGap.Ms:0} ms (in the step {_longestGap.Step}); "
            + $"GCs so far {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}, "
            + $"paused {GC.GetTotalPauseDuration().TotalSeconds:0.0} s, "
            + $"{Process.GetCurrentProcess().TotalProcessorTime.TotalSeconds:0.0} CPU-s");
        (_loadingFrames, _lastLoadingFrame, _longestGap) = (0, 0, default);
    }

    /// <summary>
    /// Draws one loading frame and handles the window's events; false when the window is being closed.
    /// </summary>
    internal bool LoadingFrame()
    {
        if (!OpenLoadingFrame(out bool open)) return false;

        if (open) CloseLoadingFrame();
        return true;
    }

    /// <summary>
    /// The first half of <see cref="LoadingFrame"/>, for work that needs the backend's open frame (Metal's streamers upload into it): the
    /// window's events handled and a frame begun, which <see cref="CloseLoadingFrame"/> draws the loading screen into and presents. False when
    /// the window is being closed; <paramref name="open"/> is false when no frame could be begun (nothing drawn at the start, a minimised
    /// window): there is then nothing to close. When <paramref name="nextStep"/> is given, it takes effect after noting the previous gap and
    /// handling events so any stall is attributed to the step that just finished.
    /// </summary>
    internal bool OpenLoadingFrame(out bool open, string? nextStep = null)
    {
        open = false;
        if (_canvas is not { } canvas || Screen is null)
        {
            if (nextStep is not null) SetLoadingStep(nextStep);
            return true;
        }

        NoteLoadingFrame();
        canvas.HandleEvents();
        if (nextStep is not null) SetLoadingStep(nextStep);
        _lastFrameStep = _currentStep;
        if (canvas.Window.IsClosing) return false;

        var size = canvas.Window.FramebufferSize;
        open = canvas.BeginLoadingFrame(size.X, size.Y);
        return true;
    }

    /// <summary>
    /// Draws the loading screen into the frame <see cref="OpenLoadingFrame"/> began and presents it.
    /// </summary>
    internal void CloseLoadingFrame()
    {
        if (_canvas is not { } canvas || Screen is null) return;

        var size = canvas.Window.FramebufferSize;
        LoadBar.Update(Screen.Faithful ? PendingLoads() : 0);
        Screen.LoadBar = LoadBar;
        Screen.Draw(size.X, size.Y);
        canvas.PresentLoadingFrame();
    }

    /// <summary>
    /// Counts a loading frame and notes the time since the last: the longest time the window went without a frame (the measure of a frozen
    /// screen), and the step it was in.
    /// </summary>
    void NoteLoadingFrame()
    {
        long now = Stopwatch.GetTimestamp();
        if (_lastLoadingFrame != 0
                && Stopwatch.GetElapsedTime(_lastLoadingFrame, now).TotalMilliseconds is var gap && gap > _longestGap.Ms)
            _longestGap = (gap, _lastFrameStep);
        if (_lastLoadingFrame != 0 && Stopwatch.GetElapsedTime(_lastLoadingFrame, now).TotalMilliseconds is var held && held > 250)
            Console.WriteLine($"loading   no frame for {held:0} ms in the step {_lastFrameStep}");
        _lastLoadingFrame = now;
        _loadingFrames++;
    }

    /// <summary>
    /// Waits for <paramref name="work"/> drawing loading frames (about 60 a second); the window closing cancels the start.
    /// </summary>
    internal T AwaitLoading<T>(Task<T> work) => AwaitLoading(work, onTick: null);

    /// <summary>
    /// Waits for <paramref name="work"/> drawing loading frames (about 60 a second); the window closing cancels the start. When
    /// <paramref name="onTick"/> is set, it runs before each loading frame so the worker can report live progress to the bar.
    /// </summary>
    internal T AwaitLoading<T>(Task<T> work, Action? onTick)
    {
        while (!work.IsCompleted)
        {
            onTick?.Invoke();
            if (!LoadingFrame()) throw new LoadingCancelledException();
            work.Wait(TimeSpan.FromMilliseconds(15));
        }

        onTick?.Invoke();
        return work.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Waits for <paramref name="work"/> drawing loading frames, as <see cref="AwaitLoading{T}(Task{T})"/>; its exception is thrown here.
    /// </summary>
    internal void AwaitLoading(Task work) => AwaitLoading(work, onTick: null);

    /// <summary>
    /// Waits for <paramref name="work"/> drawing loading frames, calling <paramref name="onTick"/> before each frame; its exception is thrown here.
    /// </summary>
    internal void AwaitLoading(Task work, Action? onTick) => AwaitLoading(work.ContinueWith(t =>
    {
        t.GetAwaiter().GetResult();
        return true;
    }, TaskScheduler.Default), onTick);

    /// <summary>
    /// Frees the loading screen, its overlay and its display.
    /// </summary>
    internal void EndLoadingScreen()
    {
        Screen?.Dispose();
        Overlay?.Dispose();
        (Screen, Overlay, Display, _canvas) = (null, null, null, null);
    }

    /// <summary>
    /// The window was closed while the game was loading.
    /// </summary>
    internal sealed class LoadingCancelledException : Exception;
}
