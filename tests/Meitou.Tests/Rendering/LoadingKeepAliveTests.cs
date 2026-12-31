using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Meitou.Game.Host;
using Meitou.Game.Rendering.Display;
using Meitou.Game.Rendering.Terrain;
using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace Meitou.Tests.Rendering;

/// <summary>
/// Regression tests for macOS loading step attribution (<see cref="LoadingHost.OpenLoadingFrame"/> and
/// <see cref="LoadingHost.KeepAliveDuring"/>) and settle-time window keep-alive pumping (<see cref="UploadQueue.Run(double, bool)"/>). Runs on
/// every OS.
/// </summary>
public class LoadingKeepAliveTests
{
    /// <summary>
    /// <see cref="LoadingHost.OpenLoadingFrame"/> handles events under the previous step before advancing to <c>nextStep</c>, and stays a no-op
    /// (symmetric with <see cref="LoadingHost.CloseLoadingFrame"/>) when <see cref="LoadingHost.Screen"/> is null.
    /// </summary>
    [Fact]
    public void OpenLoadingFrame_handles_events_under_previous_step_before_advancing()
    {
        var loader = new LoadingHost(null!);
        var seenOnEvents = new List<string>();
        var seenOnBegin = new List<string>();
        var canvas = new FakeCanvas(
            onHandleEvents: () => seenOnEvents.Add(loader.CurrentStep),
            onBeginFrame: () => seenOnBegin.Add(loader.CurrentStep));
        loader.BeginLoadingFrames(canvas);

        // Without a Screen, OpenLoadingFrame returns true with open = false without invoking the canvas.
        Assert.True(loader.OpenLoadingFrame(out bool openWithoutScreen, nextStep: "objects"));
        Assert.False(openWithoutScreen);
        Assert.Equal("", loader.CurrentStep);
        Assert.Empty(seenOnEvents);
        Assert.Empty(seenOnBegin);

        loader.Screen = CreateMinimalScreen();

        Assert.True(loader.OpenLoadingFrame(out bool open1, nextStep: "objects"));
        Assert.True(open1);
        Assert.Equal("objects", loader.CurrentStep);

        Assert.True(loader.OpenLoadingFrame(out bool open2, nextStep: "foliage"));
        Assert.True(open2);
        Assert.Equal("foliage", loader.CurrentStep);

        Assert.True(loader.OpenLoadingFrame(out bool open3, nextStep: "shadows"));
        Assert.True(open3);
        Assert.Equal("shadows", loader.CurrentStep);

        // HandleEvents must see the step that just finished; BeginLoadingFrame sees the new step being drawn.
        Assert.Equal(["", "objects", "foliage"], seenOnEvents);
        Assert.Equal(["objects", "foliage", "shadows"], seenOnBegin);
    }

    /// <summary>
    /// <see cref="LoadingHost.KeepAliveDuring"/> reports the active loading step while loading is in progress, and falls back to <c>"a wait"</c>
    /// before the first step or outside loading.
    /// </summary>
    [Fact]
    public void KeepAliveDuring_attributes_active_loading_step_and_falls_back_to_wait()
    {
        var loader = new LoadingHost(null!) { Screen = CreateMinimalScreen() };

        Assert.Equal("a wait", loader.KeepAliveDuring(loading: true));
        Assert.Equal("a wait", loader.KeepAliveDuring(loading: false));

        loader.SetLoadingStep("objects");

        Assert.Equal("the loading step objects", loader.KeepAliveDuring(loading: true));
        Assert.Equal("a wait", loader.KeepAliveDuring(loading: false));
    }

    /// <summary>
    /// <see cref="UploadQueue.Run(double, bool)"/> ticks <see cref="WindowKeepAlive"/> only when off-frame settle passes <c>keepAlive: true</c>.
    /// </summary>
    [Fact]
    public void UploadQueue_ticks_window_keep_alive_only_when_requested()
    {
        int ticks = 0;
        WindowKeepAlive.Use(() => ticks++);
        try
        {
            double now = 0;
            var queue = new UploadQueue(() => now);
            int ran = 0;
            for (int i = 0; i < 3; i++) queue.Add(() => { ran++; now += 1; }, "slab");

            // Normal per-frame Run(budgetMs) never pumps WindowKeepAlive.
            queue.Run(1e9);
            Assert.Equal(3, ran);
            Assert.Equal(0, ticks);

            for (int i = 0; i < 4; i++) queue.Add(() => { ran++; now += 1; }, "slab");

            // Off-frame settle Run(budgetMs, keepAlive: true) pumps once per completed step.
            queue.Run(1e9, keepAlive: true);
            Assert.Equal(7, ran);
            Assert.Equal(4, ticks);
        }
        finally
        {
            WindowKeepAlive.Use(null);
        }
    }

    /// <summary>
    /// Minimal <see cref="LoadingScreen"/> with its clock initialised so <see cref="LoadingScreen.Step"/> runs without GPU resources.
    /// </summary>
    static LoadingScreen CreateMinimalScreen()
    {
        var screen = (LoadingScreen)RuntimeHelpers.GetUninitializedObject(typeof(LoadingScreen));
        typeof(LoadingScreen).GetField("_clock", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(screen, Stopwatch.StartNew());
        return screen;
    }

    /// <summary>
    /// Minimal <see cref="ILoadingCanvas"/> recording the step seen during <see cref="HandleEvents"/> and <see cref="BeginLoadingFrame"/>.
    /// </summary>
    sealed class FakeCanvas(Action onHandleEvents, Action onBeginFrame) : ILoadingCanvas
    {
        /// <summary>
        /// Minimal non-closing window proxy supplying <c>IsClosing</c> and <c>FramebufferSize</c>.
        /// </summary>
        public IWindow Window { get; } = FakeWindow.Create();

        public void HandleEvents() => onHandleEvents();

        public bool BeginLoadingFrame(int width, int height)
        {
            onBeginFrame();
            return true;
        }

        public void PresentLoadingFrame() { }
    }

    /// <summary>
    /// Dispatch proxy implementing <see cref="IWindow"/>'s <c>IsClosing</c> and <c>FramebufferSize</c> without a native window.
    /// </summary>
    class FakeWindow : DispatchProxy
    {
        public static IWindow Create() => Create<IWindow, FakeWindow>();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            "get_IsClosing" => false,
            "get_FramebufferSize" => new Vector2D<int>(1280, 720),
            _ => null,
        };
    }
}
