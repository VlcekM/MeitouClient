using System.Diagnostics;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Display;
using Silk.NET.GLFW;
using Silk.NET.Windowing;
using SharpMetal.ObjectiveCCore;

namespace Meitou.Game.Rendering.Mac;

/// <summary>
/// The game's window as AppKit wants it handled, whichever renderer draws into it (docs/metal-backend.md "The window on macOS"): shown, taken into
/// a full-screen Space and back, its events, and the Dock icon. The renderer owns the window and the layer on its content view.
/// </summary>
public sealed unsafe class MacWindow : IMacWindow
{
    #region Window

    /// <summary>
    /// The <c>toggleFullScreen:</c> selector.
    /// </summary>
    static readonly Selector ToggleFullScreenSelector = new("toggleFullScreen:");

    /// <summary>
    /// The <c>orderBack:</c> selector.
    /// </summary>
    static readonly Selector OrderBackSelector = new("orderBack:");

    /// <summary>
    /// The <c>makeKeyAndOrderFront:</c> selector.
    /// </summary>
    static readonly Selector MakeKeySelector = new("makeKeyAndOrderFront:");

    /// <summary>
    /// The <c>setBackgroundColor:</c> selector.
    /// </summary>
    static readonly Selector BackgroundColorSelector = new("setBackgroundColor:");

    /// <summary>
    /// The <c>setCollectionBehavior:</c> selector.
    /// </summary>
    static readonly Selector CollectionBehaviorSelector = new("setCollectionBehavior:");

    /// <summary>
    /// NSWindowCollectionBehaviorManaged | NSWindowCollectionBehaviorFullScreenPrimary: the window may take a full-screen Space of its own (the
    /// green button, Ctrl+Cmd+F, <see cref="SetFullScreen"/>).
    /// </summary>
    const ulong FullScreenPrimaryBehavior = (1UL << 2) | (1UL << 7);

    /// <summary>
    /// NSWindowOcclusionStateVisible: set in <c>occlusionState</c> while some part of the window can be seen (not covered, minimised or on another
    /// Space).
    /// </summary>
    const ulong OcclusionVisible = 1UL << 1;

    /// <summary>
    /// The window was shown behind the others and the user has not brought the game forward yet (<see cref="ComeForward"/>).
    /// </summary>
    bool _shownBehind;

    /// <summary>
    /// How long <see cref="EnterFullScreenOnceShown"/> waits for the window to be on screen before it asks for full screen anyway.
    /// </summary>
    static readonly TimeSpan OnScreenWait = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The window the game draws into.
    /// </summary>
    readonly IWindow _window;

    /// <summary>
    /// The window's NSWindow (from GLFW).
    /// </summary>
    public IntPtr Handle { get; }

    /// <summary>
    /// Takes over <paramref name="window"/>, made hidden and initialized: <see cref="Show"/> puts it on screen.
    /// </summary>
    public MacWindow(IWindow window)
    {
        _window = window;

        // NSWindow* from GLFW: Silk.NET.GLFW has no binding for it, so the export is taken from the same dylib the engine's runtime already loads.
        var glfw = NativeLibrary.Load("libglfw.3.dylib");
        var getCocoaWindow = (delegate* unmanaged<WindowHandle*, IntPtr>)NativeLibrary.GetExport(glfw, "glfwGetCocoaWindow");
        Handle = getCocoaWindow((WindowHandle*)window.Native!.Glfw!.Value);
        EnsureFullScreenBehavior();
        FullScreenTransitions.Observe(Handle);

        // Black, not AppKit's grey, wherever the layer has no picture yet: the moment between the window showing and its first frame, and the
        // edge a resize or the full-screen animation uncovers before the next frame.
        var black = ObjectiveC.IntPtr_objc_msgSend(ObjectiveC.objc_getClass("NSColor"), "blackColor");
        MsgSendPtr(Handle, BackgroundColorSelector.SelPtr, black);
        ObjectiveC.objc_msgSend(Handle, "setPreservesContentDuringLiveResize:", true);
        _eventsStamp = Stopwatch.GetTimestamp();
    }

    /// <summary>
    /// Puts the window on screen in the state the run asks for, before anything is loaded (docs/metal-backend.md "The window on macOS"). In
    /// front it takes the focus, the one time the game does so by itself, and with <paramref name="fullScreen"/> goes into its Space as soon as
    /// it is on screen as a window (<see cref="EnterFullScreenOnceShown"/>). With <paramref name="behind"/> (--background) it is shown behind
    /// the other windows without activating the app, and full screen waits until the user brings the game forward (<see cref="ComeForward"/>).
    /// </summary>
    public void Show(bool behind, bool fullScreen)
    {
        _bounceWhenLoaded = !behind;
        if (behind)
        {
            MsgSendPtr(Handle, OrderBackSelector.SelPtr, IntPtr.Zero);
            (_shownBehind, _fullScreenWhenActivated) = (true, fullScreen);
            return;
        }

        Activate();
        _window.IsVisible = true;   // GLFW makes the window key as it shows it
        if (fullScreen) EnterFullScreenOnceShown();
    }

    /// <summary>
    /// Takes the window just shown into its Space, the events handled here until AppKit says the animation is over: the window is still
    /// empty (black), so no stale picture rides the animation, and every later frame is drawn at the final size.
    /// </summary>
    void EnterFullScreenOnceShown()
    {
        // macOS takes a window into a Space, not an app that starts in one: the window is really on screen first (ordered in, the key
        // window, its events handled), and only then asked to go full screen.
        var watch = Stopwatch.StartNew();
        while (!OnScreen && watch.Elapsed < OnScreenWait && !_window.IsClosing)
        {
            HandleEvents("the window's showing");
            Thread.Sleep(5);
        }
        Console.WriteLine($"window    on screen after {watch.ElapsedMilliseconds} ms{(OnScreen ? "" : " (not the key window yet)")}");

        SetFullScreen(true);
        watch.Restart();
        while (FullScreenTransitioning && !_window.IsClosing)
        {
            HandleEvents("the full-screen transition");
            Thread.Sleep(5);
        }
        string outcome = ActualFullScreen ? "over" : "did not complete";
        Console.WriteLine($"window    full-screen transition {outcome} after {watch.ElapsedMilliseconds} ms");
    }

    /// <summary>
    /// The window is on screen as an ordinary window: the key window, and some part of it visible.
    /// </summary>
    bool OnScreen => !InBackground;

    /// <summary>
    /// Brings the app to the front.
    /// </summary>
    public void Activate() => ObjectiveC.objc_msgSend(SharedApplication, "activateIgnoringOtherApps:", true);

    /// <summary>
    /// A window shown behind the others, once the user activates the game (the Dock icon, Cmd+Tab): AppKit brings it forward but does not make
    /// it the key window, as it never was one, so it would get no keys; it is made key here and taken into full screen when the run asks for
    /// it. Nothing waits for that animation: the caller goes on handling events (loading frames or the game's).
    /// </summary>
    void ComeForward()
    {
        if (!_shownBehind || !AppActive) return;

        _shownBehind = false;
        MsgSendPtr(Handle, MakeKeySelector.SelPtr, IntPtr.Zero);
        if (!_fullScreenWhenActivated) return;

        _fullScreenWhenActivated = false;
        SetFullScreen(true);
    }

    /// <summary>
    /// The app is the active one (it has the focus, its menu bar is shown).
    /// </summary>
    bool AppActive => ObjectiveC.bool_objc_msgSend(SharedApplication, "isActive");

    /// <summary>
    /// <c>[NSApplication sharedApplication]</c>.
    /// </summary>
    static IntPtr SharedApplication => ObjectiveC.IntPtr_objc_msgSend(ObjectiveC.objc_getClass("NSApplication"), "sharedApplication");

    /// <summary>
    /// The window is not the one in front: it is not the key window (another app or window has the focus, or its Space is not the active one), or
    /// none of it is visible. AppKit then stops pacing the layer's presents, with display sync on as well.
    /// </summary>
    public bool InBackground => !ObjectiveC.bool_objc_msgSend(Handle, "isKeyWindow")
        || (ObjectiveC.ulong_objc_msgSend(Handle, "occlusionState") & OcclusionVisible) == 0;

    /// <summary>
    /// The refresh rate of the screen the window is on (Hz; ProMotion reports its maximum), 0 when AppKit gives no screen.
    /// </summary>
    public double RefreshRate
    {
        get
        {
            var screen = ObjectiveC.IntPtr_objc_msgSend(Handle, "screen");
            return screen == IntPtr.Zero ? 0 : ObjectiveC.ulong_objc_msgSend(screen, "maximumFramesPerSecond");
        }
    }

    /// <summary>
    /// <c>objc_msgSend</c> with one pointer argument, returning a pointer.
    /// </summary>
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern IntPtr MsgSendPtr(IntPtr receiver, IntPtr selector, IntPtr arg);

    /// <summary>
    /// <c>objc_msgSend</c> with one NSUInteger argument (for <c>setCollectionBehavior:</c>).
    /// </summary>
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern void SendUInteger(IntPtr receiver, IntPtr selector, ulong value);

    #endregion

    #region Full screen

    /// <summary>
    /// NSWindowStyleMaskFullScreen: set in the style mask while the window is in its full-screen Space.
    /// </summary>
    const ulong FullScreenStyleMask = 1UL << 14;

    /// <summary>
    /// How long the state last asked for is reported in place of AppKit's: the change into or out of the Space is animated, and the style mask
    /// follows only during it, so a setting read every frame would otherwise ask again.
    /// </summary>
    static readonly TimeSpan FullScreenTransition = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The full-screen state last asked for through <see cref="SetFullScreen"/>.
    /// </summary>
    bool _fullScreenWanted;

    /// <summary>
    /// When <see cref="_fullScreenWanted"/> was asked for (Stopwatch ticks; 0 before any request).
    /// </summary>
    long _fullScreenAskedStamp;

    /// <summary>
    /// <see cref="FullScreenTransitions.Count"/> when <see cref="_fullScreenWanted"/> was asked for.
    /// </summary>
    int _transitionsAtRequest;

    /// <summary>
    /// Full screen is owed to a window shown behind the others: it is entered when the user activates the game (<see cref="ComeForward"/>).
    /// </summary>
    bool _fullScreenWhenActivated;

    /// <summary>
    /// Whether the window is in native macOS full screen, its own Space: the state last asked for only while AppKit's transition is still in
    /// flight (<see cref="FullScreenTransitioning"/>), otherwise AppKit's actual <c>styleMask</c>, which the green button and Ctrl+Cmd+F also
    /// change.
    /// </summary>
    public bool FullScreen => FullScreenTransitioning ? _fullScreenWanted : ActualFullScreen;

    /// <summary>
    /// The full-screen state the player has chosen: <see cref="FullScreen"/>, or full screen still owed to a window waiting behind the others
    /// (<see cref="ComeForward"/>). This is what the setting saves.
    /// </summary>
    public bool FullScreenChosen => FullScreen || _fullScreenWhenActivated;

    /// <summary>
    /// The animation into or out of the full-screen Space last asked for is still running: AppKit has not said it ended, and it was asked for less
    /// than <see cref="FullScreenTransition"/> ago (a refused or failed request ends nothing).
    /// </summary>
    public bool FullScreenTransitioning => _fullScreenAskedStamp != 0 && FullScreenTransitions.Count == _transitionsAtRequest
        && Stopwatch.GetElapsedTime(_fullScreenAskedStamp) < FullScreenTransition;

    /// <summary>
    /// Enters or leaves native macOS full screen. A Space of its own, not a window covering the monitor: Cmd+Tab and Ctrl+Left/Right switch
    /// away from it, and AppKit hides the menu bar and the Dock itself. A window that is not shown yet, or whose transition is still running,
    /// ignores the request rather than desynchronising the reported state from AppKit's.
    /// </summary>
    public void SetFullScreen(bool on)
    {
        if (FullScreenTransitioning || FullScreenTransitions.IsActive(FullScreenTransition)) return;
        if (!Visible || on == ActualFullScreen) return;

        EnsureFullScreenBehavior();
        _fullScreenWanted = on;
        _fullScreenAskedStamp = Stopwatch.GetTimestamp();
        _transitionsAtRequest = FullScreenTransitions.Count;
        MsgSendPtr(Handle, ToggleFullScreenSelector.SelPtr, IntPtr.Zero);
        Console.WriteLine($"window    {(on ? "entering" : "leaving")} native full screen");
    }

    /// <summary>
    /// Whether the window is currently in native macOS full screen according to AppKit's <c>styleMask</c>.
    /// </summary>
    bool ActualFullScreen => (ObjectiveC.ulong_objc_msgSend(Handle, "styleMask") & FullScreenStyleMask) != 0;

    /// <summary>
    /// Whether AppKit considers the window visible (ordered in on screen).
    /// </summary>
    bool Visible => ObjectiveC.bool_objc_msgSend(Handle, "isVisible");

    /// <summary>
    /// Ensures <see cref="FullScreenPrimaryBehavior"/> is included in the window's collection behavior without clearing existing flags.
    /// </summary>
    void EnsureFullScreenBehavior()
    {
        ulong behavior = ObjectiveC.ulong_objc_msgSend(Handle, "collectionBehavior");
        if ((behavior & FullScreenPrimaryBehavior) != FullScreenPrimaryBehavior)
            SendUInteger(Handle, CollectionBehaviorSelector.SelPtr, behavior | FullScreenPrimaryBehavior);
    }

    #endregion

    #region Events

    /// <summary>
    /// How long the main thread may go without handling the window's events before it is logged. macOS shows an app that does not take its
    /// events for about two seconds as not responding (the spinning pointer over its window, "Application Not Responding" in the Dock and Force
    /// Quit), and a full-screen animation stands still meanwhile.
    /// </summary>
    static readonly TimeSpan EventsOverdue = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How often a wait on the main thread handles the events (<see cref="KeepAlive"/>).
    /// </summary>
    static readonly TimeSpan KeepAlivePeriod = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// When the events were last handled (Stopwatch ticks; 0 before the first time).
    /// </summary>
    long _eventsStamp;

    /// <summary>
    /// Handles the window's events: the only place the game does so on macOS (docs/metal-backend.md "The window on macOS"). AppKit delivers events
    /// only on the main thread, which is the one that loads and draws, so everything that holds it must come back here often: a gap past
    /// <see cref="EventsOverdue"/> is logged with <paramref name="during"/>, what the thread was doing since the last call.
    /// </summary>
    public void HandleEvents(string during)
    {
        if (_eventsStamp != 0 && Stopwatch.GetElapsedTime(_eventsStamp) is var held && held > EventsOverdue)
            Console.WriteLine($"window    events not handled for {held.TotalMilliseconds:0} ms during {during}");

        _window.DoEvents();
        _eventsStamp = Stopwatch.GetTimestamp();
        ComeForward();
        ShowLoadProgress();
    }

    /// <summary>
    /// <see cref="HandleEvents"/> for a wait on the main thread that calls every round (<see cref="WindowKeepAlive"/>): at most once in
    /// <see cref="KeepAlivePeriod"/>. Nothing is drawn, so the window keeps its last picture, but it moves, takes the focus and leaves no
    /// spinning pointer.
    /// </summary>
    public void KeepAlive() => KeepAlive("a wait");

    /// <summary>
    /// <see cref="KeepAlive()"/> attributing any overdue gap to <paramref name="during"/> (for example the active loading step).
    /// </summary>
    public void KeepAlive(string during)
    {
        if (Stopwatch.GetElapsedTime(_eventsStamp) >= KeepAlivePeriod) HandleEvents(during);
    }

    #endregion

    #region Dock

    /// <summary>
    /// NSInformationalRequest: the Dock icon bounces once.
    /// </summary>
    const ulong InformationalRequest = 10;

    /// <summary>
    /// The <c>requestUserAttention:</c> selector.
    /// </summary>
    static readonly Selector RequestAttentionSelector = new("requestUserAttention:");

    /// <summary>
    /// A load ended while the user was elsewhere: the Dock icon bounces. Not for a run shown behind the others (--background), which asked
    /// not to draw attention.
    /// </summary>
    bool _bounceWhenLoaded;

    /// <summary>
    /// The Dock icon shows a load's progress now.
    /// </summary>
    bool _loadShown;

    /// <summary>
    /// The fraction (0..1) of the load running, null when none is: asked whenever the events are handled and shown on the Dock icon
    /// (<see cref="DockProgress"/>), so a load can be followed from another app or Space. Null (the default) shows nothing.
    /// </summary>
    public Func<double?>? LoadProgress { get; set; }

    /// <summary>
    /// The running load's progress on the Dock icon; once it ends the plain icon again, with one bounce when the game is not the active app
    /// (AppKit ignores the request for an active one).
    /// </summary>
    void ShowLoadProgress()
    {
        if (LoadProgress?.Invoke() is { } fraction)
        {
            DockProgress.Show(fraction);
            _loadShown = true;
            return;
        }
        if (!_loadShown) return;

        _loadShown = false;
        DockProgress.Hide();
        if (_bounceWhenLoaded && !AppActive && !_window.IsClosing)
            SendUInteger(SharedApplication, RequestAttentionSelector.SelPtr, InformationalRequest);
    }

    #endregion
}
