using System.Diagnostics;
using System.Runtime.InteropServices;
using SharpMetal.ObjectiveCCore;

namespace Meitou.Game.Rendering.Mac;

/// <summary>
/// Tracks native full-screen transitions of the game's window. AppKit posts <c>NSWindowWillEnterFullScreenNotification</c> /
/// <c>NSWindowWillExitFullScreenNotification</c> as a transition begins and <c>NSWindowDidEnterFullScreenNotification</c> /
/// <c>NSWindowDidExitFullScreenNotification</c> once the animation into or out of the Space is over (a refused or failed transition posts no end
/// notification). The observer is an object of an Objective-C class registered at run time, its methods managed functions; the notifications arrive on
/// the main thread while the window's events are handled. A run has one game window, so the state is the process's.
/// </summary>
static unsafe class FullScreenTransitions
{
    /// <summary>
    /// The path of the Objective-C runtime.
    /// </summary>
    const string ObjC = "/usr/lib/libobjc.A.dylib";

    /// <summary>
    /// The notifications that mark the start of a transition.
    /// </summary>
    static readonly string[] StartNotifications = ["NSWindowWillEnterFullScreenNotification", "NSWindowWillExitFullScreenNotification"];

    /// <summary>
    /// The notifications that mark the end of a transition.
    /// </summary>
    static readonly string[] EndNotifications = ["NSWindowDidEnterFullScreenNotification", "NSWindowDidExitFullScreenNotification"];

    /// <summary>
    /// The observer's method for transition start notifications.
    /// </summary>
    static readonly Selector Started = new("meitouFullScreenTransitionStarted:");

    /// <summary>
    /// The observer's method for transition end notifications.
    /// </summary>
    static readonly Selector Ended = new("meitouFullScreenTransitionEnded:");

    /// <summary>
    /// The <c>addObserver:selector:name:object:</c> selector.
    /// </summary>
    static readonly Selector AddObserver = new("addObserver:selector:name:object:");

    /// <summary>
    /// The <c>window:willUseFullScreenPresentationOptions:</c> delegate selector.
    /// </summary>
    static readonly Selector WillUsePresentationOptions = new("window:willUseFullScreenPresentationOptions:");

    /// <summary>
    /// The <c>setDelegate:</c> selector, used to refresh AppKit's delegate selector cache after adding the delegate method.
    /// </summary>
    static readonly Selector SetDelegate = new("setDelegate:");

    /// <summary>
    /// NSApplicationPresentationHideDock | NSApplicationPresentationHideMenuBar | NSApplicationPresentationFullScreen: hides the Dock, the menu
    /// bar and the fullscreen title bar while the window is in its native full-screen Space, leaving Cmd+Tab and Space switches intact.
    /// </summary>
    const ulong FullScreenPresentationOptions = (1UL << 1) | (1UL << 3) | (1UL << 10);

    /// <summary>
    /// When the current transition started (Stopwatch ticks; 0 when none is in flight).
    /// </summary>
    static long s_startedStamp;

    /// <summary>
    /// The transitions ended so far.
    /// </summary>
    static int s_count;

    /// <summary>
    /// The transitions ended so far (a request's transition is over once this has moved past its value at the request).
    /// </summary>
    public static int Count => Volatile.Read(ref s_count);

    /// <summary>
    /// Whether AppKit has started a transition (including via the green button or Ctrl+Cmd+F) that has not ended yet, capped at
    /// <paramref name="timeout"/> in case a failed transition posts no end notification.
    /// </summary>
    public static bool IsActive(TimeSpan timeout) => Volatile.Read(ref s_startedStamp) is var stamp && stamp != 0
        && Stopwatch.GetElapsedTime(stamp) < timeout;

    /// <summary>
    /// Tracks the transitions of <paramref name="nsWindow"/> from now on. The observer is never released: it lives as long as the window.
    /// </summary>
    public static void Observe(IntPtr nsWindow)
    {
        ConfigurePresentationOptions(nsWindow);
        var observer = new ObjectiveCClass(ObserverClass()).AllocInit();
        var center = ObjectiveC.IntPtr_objc_msgSend(ObjectiveC.objc_getClass("NSNotificationCenter"), "defaultCenter");
        AddObservers(center, observer, Started.SelPtr, StartNotifications, nsWindow);
        AddObservers(center, observer, Ended.SelPtr, EndNotifications, nsWindow);
    }

    /// <summary>
    /// Adds <c>window:willUseFullScreenPresentationOptions:</c> to GLFW's window delegate class so AppKit hides the menu bar and fullscreen
    /// title bar instead of pinning them open when system menu-bar auto-hide overrides <c>AutoHideMenuBar</c>.
    /// </summary>
    static void ConfigurePresentationOptions(IntPtr nsWindow)
    {
        var windowDelegate = ObjectiveC.IntPtr_objc_msgSend(nsWindow, "delegate");
        if (windowDelegate == IntPtr.Zero) return;

        var delegateClass = ObjectGetClass(windowDelegate);
        if (delegateClass == IntPtr.Zero) return;

        var method = (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, ulong, ulong>)&FullScreenPresentation;
        if (AddMethod(delegateClass, WillUsePresentationOptions.SelPtr, method, "Q@:@Q\0"u8) == 0) return;

        // NSWindow caches delegate selector availability in setDelegate:; re-bind while retained so AppKit sees the added method.
        ObjectiveC.IntPtr_objc_msgSend(windowDelegate, "retain");
        MsgSendPtr(nsWindow, SetDelegate.SelPtr, IntPtr.Zero);
        MsgSendPtr(nsWindow, SetDelegate.SelPtr, windowDelegate);
        ObjectiveC.objc_msgSend(windowDelegate, "release");
    }

    /// <summary>
    /// Registers <paramref name="observer"/> on <paramref name="center"/> for every notification in <paramref name="names"/>.
    /// </summary>
    static void AddObservers(IntPtr center, IntPtr observer, IntPtr selector, string[] names, IntPtr nsWindow)
    {
        foreach (string name in names)
        {
            var nsName = ObjectiveC.IntPtr_objc_msgSend(ObjectiveC.objc_getClass("NSString"), "stringWithUTF8String:", name);
            SendObserver(center, AddObserver.SelPtr, observer, selector, nsName, nsWindow);
        }
    }

    /// <summary>
    /// The observer's class: an NSObject whose <see cref="Started"/> and <see cref="Ended"/> methods track transitions (registered on first use).
    /// </summary>
    static IntPtr ObserverClass()
    {
        var existing = ObjectiveC.objc_getClass("MeitouFullScreenObserver");
        if (existing != IntPtr.Zero) return existing;

        var observerClass = AllocateClass(ObjectiveC.objc_getClass("NSObject"), "MeitouFullScreenObserver\0"u8);
        var startMethod = (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)&TransitionStarted;
        var endMethod = (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)&TransitionEnded;
        AddMethod(observerClass, Started.SelPtr, startMethod, "v@:@\0"u8);   // returns void; self, _cmd and the notification
        AddMethod(observerClass, Ended.SelPtr, endMethod, "v@:@\0"u8);   // returns void; self, _cmd and the notification
        RegisterClassPair(observerClass);
        return observerClass;
    }

    /// <summary>
    /// The observer's method: a transition started.
    /// </summary>
    [UnmanagedCallersOnly]
    static void TransitionStarted(IntPtr self, IntPtr selector, IntPtr notification) => Volatile.Write(ref s_startedStamp, Stopwatch.GetTimestamp());

    /// <summary>
    /// The observer's method: a transition ended.
    /// </summary>
    [UnmanagedCallersOnly]
    static void TransitionEnded(IntPtr self, IntPtr selector, IntPtr notification)
    {
        Volatile.Write(ref s_startedStamp, 0);
        Interlocked.Increment(ref s_count);
    }

    /// <summary>
    /// The window delegate method: requests full-screen presentation options that keep the menu bar and title bar hidden.
    /// </summary>
    [UnmanagedCallersOnly]
    static ulong FullScreenPresentation(IntPtr self, IntPtr selector, IntPtr window, ulong proposedOptions) => FullScreenPresentationOptions;

    /// <summary>
    /// A new subclass of <paramref name="superclass"/> named <paramref name="name"/> (NUL-terminated UTF-8), to be registered once its methods
    /// are added.
    /// </summary>
    static IntPtr AllocateClass(IntPtr superclass, ReadOnlySpan<byte> name)
    {
        fixed (byte* n = name) return AllocateClassPair(superclass, n, 0);
    }

    /// <summary>
    /// Adds a method to <paramref name="cls"/>; <paramref name="types"/> is its NUL-terminated UTF-8 type encoding. Returns non-zero if added.
    /// </summary>
    static byte AddMethod(IntPtr cls, IntPtr selector, IntPtr implementation, ReadOnlySpan<byte> types)
    {
        fixed (byte* t = types) return ClassAddMethod(cls, selector, implementation, t);
    }

    /// <summary>
    /// The runtime's <c>object_getClass</c>.
    /// </summary>
    [DllImport(ObjC, EntryPoint = "object_getClass")]
    static extern IntPtr ObjectGetClass(IntPtr obj);

    /// <summary>
    /// <c>objc_msgSend</c> with one pointer argument, returning a pointer.
    /// </summary>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    static extern IntPtr MsgSendPtr(IntPtr receiver, IntPtr selector, IntPtr arg);

    /// <summary>
    /// The runtime's <c>objc_allocateClassPair</c>.
    /// </summary>
    [DllImport(ObjC, EntryPoint = "objc_allocateClassPair")]
    static extern IntPtr AllocateClassPair(IntPtr superclass, byte* name, nuint extraBytes);

    /// <summary>
    /// The runtime's <c>class_addMethod</c>.
    /// </summary>
    [DllImport(ObjC, EntryPoint = "class_addMethod")]
    static extern byte ClassAddMethod(IntPtr cls, IntPtr selector, IntPtr implementation, byte* types);

    /// <summary>
    /// The runtime's <c>objc_registerClassPair</c>.
    /// </summary>
    [DllImport(ObjC, EntryPoint = "objc_registerClassPair")]
    static extern void RegisterClassPair(IntPtr cls);

    /// <summary>
    /// <c>objc_msgSend</c> with four pointer arguments (for <c>addObserver:selector:name:object:</c>).
    /// </summary>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    static extern void SendObserver(IntPtr receiver, IntPtr selector, IntPtr observer, IntPtr observerSelector, IntPtr name, IntPtr sender);
}
