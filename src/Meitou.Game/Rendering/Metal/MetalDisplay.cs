using System.Diagnostics;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Display;
using Silk.NET.GLFW;
using Silk.NET.Windowing;
using SharpMetal.Foundation;
using SharpMetal.Metal;
using SharpMetal.ObjectiveCCore;
using SharpMetal.QuartzCore;

namespace Meitou.Game.Rendering.Metal;

/// <summary>
/// The window and the Metal swapchain: a GLFW window with a CAMetalLayer on its content view, presented by Metal. The
/// mirror of the Vulkan display (Meitou.Game.Rendering.Display.VulkanDisplay) for the Metal path.
/// </summary>
public sealed unsafe class MetalDisplay : IDisposable
{
    #region Window and layer

    /// <summary>
    /// The layer on the window's content view (backs <see cref="Layer"/>).
    /// </summary>
    CAMetalLayer _layer;

    /// <summary>
    /// The window size in points and the framebuffer size in pixels the layer was last fitted to.
    /// </summary>
    int _layerWidth, _layerHeight, _layerPixelWidth, _layerPixelHeight;
    /// <summary>
    /// The window's NSWindow (from GLFW).
    /// </summary>
    readonly IntPtr _nsWindow;
    /// <summary>
    /// The content view the layer is attached to (replaced when AppKit swaps the view).
    /// </summary>
    IntPtr _contentView;

    /// <summary>
    /// The <c>valueForKey:</c> selector.
    /// </summary>
    static readonly Selector ValueForKey = new("valueForKey:");

    /// <summary>
    /// The <c>setDrawableSize:</c> selector.
    /// </summary>
    static readonly Selector DrawableSizeSelector = new("setDrawableSize:");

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
    /// <c>frame</c> and <c>backingScaleFactor</c>, for the screen's pixels (<see cref="ScreenPixels"/>).
    /// </summary>
    static readonly Selector FrameSelector = new("frame"), BackingScaleSelector = new("backingScaleFactor");

    /// <summary>
    /// NSWindowCollectionBehaviorManaged | NSWindowCollectionBehaviorFullScreenPrimary: the window may take a full-screen Space of its own (the
    /// green button, Ctrl+Cmd+F, <see cref="SetFullScreen"/>).
    /// </summary>
    const ulong FullScreenPrimaryBehavior = (1UL << 2) | (1UL << 7);

    /// <summary>
    /// NSWindowStyleMaskFullScreen: set in the style mask while the window is in its full-screen Space.
    /// </summary>
    const ulong FullScreenStyleMask = 1UL << 14;

    /// <summary>
    /// NSWindowOcclusionStateVisible: set in <c>occlusionState</c> while some part of the window can be seen (not covered, minimised or on another
    /// Space).
    /// </summary>
    const ulong OcclusionVisible = 1UL << 1;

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
    public IWindow Window { get; }

    /// <summary>
    /// The Metal device.
    /// </summary>
    public MTLDevice Device { get; }

    /// <summary>
    /// The queue the frames are committed to.
    /// </summary>
    public MTLCommandQueue Queue { get; }

    /// <summary>
    /// The layer the drawables come from (a struct wrapper: callers read it, the display owns its mutation).
    /// </summary>
    public CAMetalLayer Layer => _layer;

    /// <summary>
    /// Creates the window, the system default device and its queue, and a CAMetalLayer (BGRA8, three drawables, display sync as
    /// <paramref name="vsync"/>) filling the window's content view.
    /// </summary>
    public MetalDisplay(WindowOptions options, bool vsync = true)
    {
        ObjectiveC.LinkMetal();
        GlfwStartup.KeepWorkingDirectory();
        Window = Silk.NET.Windowing.Window.Create(options);
        Window.Initialize();
        Device = MTLDevice.CreateSystemDefaultDevice();
        Queue = Device.NewCommandQueue();

        // NSWindow* from GLFW: Silk.NET.GLFW has no binding for it, so the export is taken from the same brew dylib the
        // engine's runtime already loads (meitou-run.sh points DYLD at it).
        var glfw = NativeLibrary.Load("libglfw.3.dylib");
        var getCocoaWindow = (delegate* unmanaged<WindowHandle*, IntPtr>)NativeLibrary.GetExport(glfw, "glfwGetCocoaWindow");
        var nsWindow = getCocoaWindow((WindowHandle*)Window.Native!.Glfw!.Value);
        this._nsWindow = nsWindow;
        SendUInteger(nsWindow, CollectionBehaviorSelector.SelPtr, FullScreenPrimaryBehavior);
        FullScreenTransitions.Observe(nsWindow);

        // Black, not AppKit's grey, wherever the layer has no picture yet: the moment between the window showing and its first frame, and the
        // edge a resize or the full-screen animation uncovers before the next frame.
        var black = ObjectiveC.IntPtr_objc_msgSend(ObjectiveC.objc_getClass("NSColor"), "blackColor");
        MsgSendPtr(nsWindow, BackgroundColorSelector.SelPtr, black);

        // The layer has to fill the view (NSViewWidthSizable | NSViewHeightSizable) or the drawable covers only part of
        // the window; its drawable size then follows the view's bounds times the scale factor, retina included.
        var contentView = ObjectiveC.IntPtr_objc_msgSend(nsWindow, "contentView");
        this._contentView = contentView;
        ObjectiveC.objc_msgSend(nsWindow, "setPreservesContentDuringLiveResize:", true);
        ObjectiveC.objc_msgSend(contentView, "setWantsLayer:", true);
        var layerPtr = new ObjectiveCClass(ObjectiveC.objc_getClass("CAMetalLayer")).AllocInit();
        ObjectiveC.objc_msgSend(layerPtr, "setAutoresizingMask:", (byte)18);
        ObjectiveC.objc_msgSend(contentView, "setLayer:", layerPtr);
        var layer = new CAMetalLayer(layerPtr);
        layer.Device = Device;
        layer.PixelFormat = MTLPixelFormat.BGRA8Unorm;
        layer.FramebufferOnly = true;

        // Three drawables, matching MetalContext.FrameRingDepth: a fourth would let the CPU run further ahead than the
        // constants ring can safely retain, and a smaller ring (the layer's old default is also three) serialises present.
        layer.MaximumDrawableCount = MetalContext.FrameRingDepth;

        // The Metal path had no vsync switch of its own; it was always on. Follow the game's setting like VulkanDisplay.
        layer.DisplaySyncEnabled = vsync;
        layer.AllowsNextDrawableTimeout = true;
        this._layer = layer;
        _eventsStamp = Stopwatch.GetTimestamp();
        Window.Resize += size => Console.WriteLine($"metal     window resize event {size.X}x{size.Y} points");
        Window.FramebufferResize += size => Console.WriteLine($"metal     framebuffer resize event {size.X}x{size.Y} pixels");
        SyncLayer();
    }

    /// <summary>
    /// What AppKit sees right now; a zoom/fullscreen can change the content view or detach the layer without GLFW reporting a framebuffer size.
    /// </summary>
    public string NativeWindowState()
    {
        var view = ObjectiveC.IntPtr_objc_msgSend(_nsWindow, "contentView");
        var layer = view == IntPtr.Zero ? IntPtr.Zero : ObjectiveC.IntPtr_objc_msgSend(view, "layer");
        var key = ObjectiveC.IntPtr_objc_msgSend(ObjectiveC.objc_getClass("NSString"), "stringWithUTF8String:", "frame");
        var value = view == IntPtr.Zero ? IntPtr.Zero : MsgSendPtr(view, ValueForKey.SelPtr, key);
        var description = value == IntPtr.Zero ? IntPtr.Zero : ObjectiveC.IntPtr_objc_msgSend(value, "description");
        string frame = description == IntPtr.Zero ? "nil" : Marshal.PtrToStringUTF8(ObjectiveC.IntPtr_objc_msgSend(description, "UTF8String")) ?? "nil";
        bool zoomed = ObjectiveC.bool_objc_msgSend(_nsWindow, "isZoomed");
        bool visible = ObjectiveC.bool_objc_msgSend(_nsWindow, "isVisible");
        ulong style = ObjectiveC.ulong_objc_msgSend(_nsWindow, "styleMask");
        return $"view {(view == _contentView ? "same" : "CHANGED")}, layer {(layer == Layer.NativePtr ? "same" : "CHANGED")}, " +
            $"frame {frame}, zoomed {zoomed}, visible {visible}, style 0x{style:X}";
    }

    /// <summary>
    /// Fits the layer to the window: its frame in points and its contents scale from the framebuffer's pixels. The window can
    /// change size during play, and a layer left at its first size either keeps the old drawable (a resized window shows black)
    /// or leaves the new area untouched (the desktop shows through at the edge).
    /// </summary>
    public void SyncLayer()
    {
        // A title-bar zoom (and native fullscreen) can replace the content view's layer without changing the window's
        // size; reattach ours before looking at the size, or the game keeps presenting into a detached layer.
        var view = ObjectiveC.IntPtr_objc_msgSend(_nsWindow, "contentView");
        bool reattached = false;
        if (view != IntPtr.Zero && (view != _contentView || ObjectiveC.IntPtr_objc_msgSend(view, "layer") != Layer.NativePtr))
        {
            _contentView = view;
            ObjectiveC.objc_msgSend(view, "setWantsLayer:", true);
            ObjectiveC.objc_msgSend(Layer.NativePtr, "setAutoresizingMask:", (byte)18);
            ObjectiveC.objc_msgSend(view, "setLayer:", Layer.NativePtr);
            reattached = true;
            Console.WriteLine("metal     reattached the metal layer to the window's content view");
        }
        var size = Window.Size;
        var pixels = Window.FramebufferSize;
        if (!reattached && size.X == _layerWidth && size.Y == _layerHeight && pixels.X == _layerPixelWidth && pixels.Y == _layerPixelHeight) return;
        (_layerWidth, _layerHeight, _layerPixelWidth, _layerPixelHeight) = (size.X, size.Y, pixels.X, pixels.Y);
        if (size.X <= 0 || size.Y <= 0) return;

        // CAMetalLayer's drawable is bounds * contentsScale, not frame * contentsScale: setting only the frame during a
        // resize leaves the drawable at its old pixel size (a black or stale window after the drag).
        ObjectiveC.objc_msgSend(Layer.NativePtr, "setFrame:", new NSRect(0, 0, size.X, size.Y));
        ObjectiveC.objc_msgSend(Layer.NativePtr, "setBounds:", new NSRect(0, 0, size.X, size.Y));
        ObjectiveC.objc_msgSend(Layer.NativePtr, "setContentsScale:", pixels.X / (double)size.X);

        // CAMetalLayer keeps the drawableSize it first computed; setting bounds/contentsScale does not necessarily
        // recompute it, and a stale drawable is a black (or old-size) window after a drag.
        SetDrawableSize(Layer.NativePtr, DrawableSizeSelector.SelPtr, pixels.X, pixels.Y);
        Console.WriteLine($"metal     window {size.X}x{size.Y} points, {pixels.X}x{pixels.Y} pixels (scale {pixels.X / (double)size.X:0.##})");
    }

    /// <summary>
    /// Sizes the window so that its picture is <paramref name="width"/> by <paramref name="height"/> pixels (rounded up to whole points; a
    /// Retina screen has 2 pixels a point): a headless run's window, which is never shown, is drawn at the size asked for.
    /// </summary>
    public void SizeInPixels(int width, int height)
    {
        var (points, pixels) = (Window.Size, Window.FramebufferSize);
        if (points.X <= 0 || pixels.X <= points.X) return;

        double scale = pixels.X / (double)points.X;
        Window.Size = new Silk.NET.Maths.Vector2D<int>((int)Math.Ceiling(width / scale), (int)Math.Ceiling(height / scale));
        SyncLayer();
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
            MsgSendPtr(_nsWindow, OrderBackSelector.SelPtr, IntPtr.Zero);
            (_shownBehind, _fullScreenWhenActivated) = (true, fullScreen);
            return;
        }

        Activate();
        Window.IsVisible = true;   // GLFW makes the window key as it shows it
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
        while (!OnScreen && watch.Elapsed < OnScreenWait && !Window.IsClosing)
        {
            HandleEvents("the window's showing");
            Thread.Sleep(5);
        }
        Console.WriteLine($"window    on screen after {watch.ElapsedMilliseconds} ms{(OnScreen ? "" : " (not the key window yet)")}");

        SetFullScreen(true);
        watch.Restart();
        while (FullScreenTransitioning && !Window.IsClosing)
        {
            HandleEvents("the full-screen transition");
            Thread.Sleep(5);
        }
        Console.WriteLine($"window    full-screen transition over after {watch.ElapsedMilliseconds} ms");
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
        MsgSendPtr(_nsWindow, MakeKeySelector.SelPtr, IntPtr.Zero);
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
    public bool InBackground => !ObjectiveC.bool_objc_msgSend(_nsWindow, "isKeyWindow")
        || (ObjectiveC.ulong_objc_msgSend(_nsWindow, "occlusionState") & OcclusionVisible) == 0;

    /// <summary>
    /// The refresh rate of the screen the window is on (Hz; ProMotion reports its maximum), 0 when AppKit gives no screen.
    /// </summary>
    public double RefreshRate
    {
        get
        {
            var screen = ObjectiveC.IntPtr_objc_msgSend(_nsWindow, "screen");
            return screen == IntPtr.Zero ? 0 : ObjectiveC.ulong_objc_msgSend(screen, "maximumFramesPerSecond");
        }
    }

    /// <summary>
    /// The size in pixels of the screen the window is on (its frame in points times its pixels per point), null when AppKit gives no screen: the
    /// size native full screen draws at.
    /// </summary>
    public (int Width, int Height)? ScreenPixels
    {
        get
        {
            var screen = ObjectiveC.IntPtr_objc_msgSend(_nsWindow, "screen");
            if (screen == IntPtr.Zero) return null;

            var frame = SendRect(screen, FrameSelector.SelPtr);
            double scale = SendDouble(screen, BackingScaleSelector.SelPtr);
            return ((int)Math.Round(frame.Width * scale), (int)Math.Round(frame.Height * scale));
        }
    }

    /// <summary>
    /// Whether the window is in native macOS full screen, its own Space: the state last asked for while the animation into or out of it runs,
    /// then AppKit's, which the green button and Ctrl+Cmd+F also change.
    /// </summary>
    public bool FullScreen => _fullScreenAskedStamp != 0 && Stopwatch.GetElapsedTime(_fullScreenAskedStamp) < FullScreenTransition
        ? _fullScreenWanted
        : (ObjectiveC.ulong_objc_msgSend(_nsWindow, "styleMask") & FullScreenStyleMask) != 0;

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
    /// away from it, and AppKit hides the menu bar and the Dock itself. A window that is not shown yet ignores the request.
    /// </summary>
    public void SetFullScreen(bool on)
    {
        if (on == FullScreen) return;
        _fullScreenWanted = on;
        _fullScreenAskedStamp = Stopwatch.GetTimestamp();
        _transitionsAtRequest = FullScreenTransitions.Count;
        MsgSendPtr(_nsWindow, ToggleFullScreenSelector.SelPtr, IntPtr.Zero);
        Console.WriteLine($"window    {(on ? "entering" : "leaving")} native full screen");
    }

    /// <summary>
    /// The layer's actual display-sync state (diagnostic and the game's settings).
    /// </summary>
    public bool VSync
    {
        get => _layer.DisplaySyncEnabled;
        set => _layer.DisplaySyncEnabled = value;
    }

    /// <summary>
    /// Disposes the window.
    /// </summary>
    public void Dispose() => Window.Dispose();

    /// <summary>
    /// <c>objc_msgSend</c> with one pointer argument, returning a pointer.
    /// </summary>
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern IntPtr MsgSendPtr(IntPtr receiver, IntPtr selector, IntPtr arg);

    /// <summary>
    /// CAMetalLayer's <c>drawableSize</c> is a CGSize (two doubles): SharpMetal models it as an IntPtr, so the
    /// setter is called directly with the two doubles the ABI passes for the struct.
    /// </summary>
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern void SetDrawableSize(IntPtr layer, IntPtr selector, double width, double height);

    /// <summary>
    /// <c>objc_msgSend</c> with one NSUInteger argument (for <c>setCollectionBehavior:</c>).
    /// </summary>
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern void SendUInteger(IntPtr receiver, IntPtr selector, ulong value);

    /// <summary>
    /// <c>objc_msgSend</c> returning a CGRect (four doubles, returned in registers on arm64), for <c>frame</c>.
    /// </summary>
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern ScreenRect SendRect(IntPtr receiver, IntPtr selector);

    /// <summary>
    /// <c>objc_msgSend</c> returning a CGFloat, for <c>backingScaleFactor</c>.
    /// </summary>
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern double SendDouble(IntPtr receiver, IntPtr selector);

    /// <summary>
    /// A CGRect as <c>objc_msgSend</c> returns it: origin, then size, in points.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    readonly struct ScreenRect
    {
        /// <summary>
        /// The origin.
        /// </summary>
        public readonly double X, Y;

        /// <summary>
        /// The size.
        /// </summary>
        public readonly double Width, Height;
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
    /// Handles the window's events: the only place the Metal path does so (docs/metal-backend.md "The window on macOS"). AppKit delivers events only
    /// on the main thread, which is the one that loads and draws, so everything that holds it must come back here often: a gap past
    /// <see cref="EventsOverdue"/> is logged with <paramref name="during"/>, what the thread was doing since the last call.
    /// </summary>
    public void HandleEvents(string during)
    {
        if (_eventsStamp != 0 && Stopwatch.GetElapsedTime(_eventsStamp) is var held && held > EventsOverdue)
            Console.WriteLine($"window    events not handled for {held.TotalMilliseconds:0} ms during {during}");

        Window.DoEvents();
        _eventsStamp = Stopwatch.GetTimestamp();
        ComeForward();
        ShowLoadProgress();
    }

    /// <summary>
    /// <see cref="HandleEvents"/> for a wait on the main thread that calls every round (<see cref="WindowKeepAlive"/>): at most once in
    /// <see cref="KeepAlivePeriod"/>. Nothing is drawn, so the window keeps its last picture, but it moves, takes the focus and leaves no
    /// spinning pointer.
    /// </summary>
    public void KeepAlive()
    {
        if (Stopwatch.GetElapsedTime(_eventsStamp) >= KeepAlivePeriod) HandleEvents("a wait");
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
        if (_bounceWhenLoaded && !AppActive && !Window.IsClosing)
            SendUInteger(SharedApplication, RequestAttentionSelector.SelPtr, InformationalRequest);
    }

    #endregion

    #region Frames

    /// <summary>
    /// When "no drawable" was last logged (Stopwatch ticks): it is logged at most once a second.
    /// </summary>
    long _noDrawableStamp;

    /// <summary>
    /// The earliest time the next frame may be presented (Stopwatch ticks), while <see cref="PresentPeriod"/> spaces the presents.
    /// </summary>
    long _presentSlot;

    /// <summary>
    /// The least seconds between two presents: 0 presents every frame, infinity none. A frame that comes sooner is drawn and not presented, so
    /// it takes no drawable: a window's compositor takes one drawable a refresh, and a loop that presents faster waits in
    /// <c>nextDrawable</c> for it (docs/metal-backend.md "Present pacing").
    /// </summary>
    public double PresentPeriod { get; set; }

    /// <summary>
    /// How long the last <see cref="TryNextDrawable"/> waited in <c>CAMetalLayer.nextDrawable</c> (ms). The trace
    /// separates this present/swapchain stall from the CPU time spent recording the frame.
    /// </summary>
    public double LastDrawableWaitMilliseconds { get; private set; }

    /// <summary>
    /// Begins a frame: the command buffer to record it in. The drawable is not taken here but as late as possible (<see cref="TryNextDrawable"/>),
    /// so the wait for the display to release one does not hold the frame's recording or its GPU work. False while the window has no pixels
    /// (minimised, mid-resize): the frame is skipped.
    /// </summary>
    public bool TryBeginFrame(out MTLCommandBuffer command)
    {
        SyncLayer();
        command = default;
        var pixels = Window.FramebufferSize;
        if (pixels.X <= 0 || pixels.Y <= 0) return false;

        command = Queue.CommandBuffer();
        return true;
    }

    /// <summary>
    /// The layer's next drawable, taken when the frame's scene work is already committed; false (and logged once a second) when none is ready.
    /// </summary>
    public bool TryNextDrawable(out CAMetalDrawable drawable)
    {
        drawable = default;
        LastDrawableWaitMilliseconds = 0;
        if (!PresentDue()) return false;

        long started = Stopwatch.GetTimestamp();
        drawable = Layer.NextDrawable;
        LastDrawableWaitMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (drawable.DrawableID != 0) return true;

        long now = Stopwatch.GetTimestamp();
        if (now - _noDrawableStamp > Stopwatch.Frequency)
        {
            _noDrawableStamp = now;
            Console.WriteLine($"metal     no drawable: window {Window.Size.X}x{Window.Size.Y} points, " +
                $"framebuffer {Window.FramebufferSize.X}x{Window.FramebufferSize.Y} pixels");
        }
        drawable = default;
        return false;
    }

    /// <summary>
    /// Whether this frame is presented under <see cref="PresentPeriod"/>. The slots keep the period's rhythm, so a loop a little faster than
    /// the period presents nearly every frame; after a pause the next slot is at least half a period on.
    /// </summary>
    bool PresentDue()
    {
        if (PresentPeriod <= 0) return true;
        if (double.IsPositiveInfinity(PresentPeriod)) return false;

        long now = Stopwatch.GetTimestamp();
        if (now < _presentSlot) return false;

        long period = (long)(PresentPeriod * Stopwatch.Frequency);
        _presentSlot = Math.Max(_presentSlot + period, now + period / 2);
        return true;
    }

    /// <summary>
    /// Opens the render pass for a frame: the drawable cleared to <paramref name="clear"/>.
    /// </summary>
    public MTLRenderCommandEncoder BeginPass(MTLCommandBuffer command, CAMetalDrawable drawable, MTLClearColor clear)
    {
        var descriptor = new MTLRenderPassDescriptor(
            ObjectiveC.IntPtr_objc_msgSend(ObjectiveC.objc_getClass("MTLRenderPassDescriptor"), "renderPassDescriptor"));

        // The attachments come back as a struct copy, so a value-type property (the clear colour) has to be written back
        // into the array, or the pass clears to whatever the descriptor's memory held.
        var attachments = descriptor.ColorAttachments;
        var attachment = attachments.Object(0);
        attachment.Texture = drawable.Texture;
        attachment.LoadAction = MTLLoadAction.Clear;
        attachment.StoreAction = MTLStoreAction.Store;
        attachment.ClearColor = clear;
        attachments.SetObject(attachment, 0);
        return command.RenderCommandEncoder(descriptor);
    }

    /// <summary>
    /// Presents the frame and commits the command buffer.
    /// </summary>
    public void Present(MTLCommandBuffer command, CAMetalDrawable drawable)
    {
        command.PresentDrawable(drawable);
        command.Commit();
    }

    #endregion
}
