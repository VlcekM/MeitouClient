using System.Diagnostics;
using System.Runtime.InteropServices;
using SharpMetal.ObjectiveCCore;

namespace Meitou.Game.Rendering.Metal;

/// <summary>
/// A load's progress on the game's Dock icon: the app's icon with a progress bar along its foot, as the Dock tile's content view, so a load can
/// be followed from another app or Space. The view is made on first use from stock AppKit views (no subclass); the Dock shows the plain icon
/// again once it is taken away. Main thread only.
/// </summary>
static class DockProgress
{
    /// <summary>
    /// The path of the Objective-C runtime.
    /// </summary>
    const string ObjC = "/usr/lib/libobjc.A.dylib";

    /// <summary>
    /// The tile view's side in points: the Dock scales the view to the icon's size.
    /// </summary>
    const double TileSize = 128;

    /// <summary>
    /// NSImageScaleProportionallyUpOrDown: the icon fills the tile.
    /// </summary>
    const ulong ScaleProportionally = 3;

    /// <summary>
    /// The shortest time between two redraws of the tile: each is a message to the Dock's process.
    /// </summary>
    static readonly TimeSpan RedrawPeriod = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// The smallest change of the fraction worth a redraw.
    /// </summary>
    const double RedrawStep = 0.01;

    /// <summary>
    /// The tile's view with the icon and the bar, and the bar (zero until first shown).
    /// </summary>
    static IntPtr s_view, s_bar;

    /// <summary>
    /// The view is the Dock tile's content now.
    /// </summary>
    static bool s_shown;

    /// <summary>
    /// The fraction last drawn, and when (Stopwatch ticks).
    /// </summary>
    static double s_drawn;

    /// <summary>
    /// When the tile was last redrawn (Stopwatch ticks).
    /// </summary>
    static long s_drawnStamp;

    /// <summary>
    /// Shows <paramref name="fraction"/> (0..1) on the Dock icon; redrawn at most every <see cref="RedrawPeriod"/> and only when it moved.
    /// </summary>
    public static void Show(double fraction)
    {
        fraction = Math.Clamp(fraction, 0, 1);
        bool due = Stopwatch.GetElapsedTime(s_drawnStamp) >= RedrawPeriod && Math.Abs(fraction - s_drawn) >= RedrawStep;
        if (s_shown && !due) return;

        if (s_view == IntPtr.Zero) CreateView();
        SendDouble(s_bar, new Selector("setDoubleValue:").SelPtr, fraction);
        if (!s_shown) Send(DockTile, new Selector("setContentView:").SelPtr, s_view);
        ObjectiveC.objc_msgSend(DockTile, "display");
        (s_shown, s_drawn, s_drawnStamp) = (true, fraction, Stopwatch.GetTimestamp());
    }

    /// <summary>
    /// Gives the Dock its plain icon back.
    /// </summary>
    public static void Hide()
    {
        if (!s_shown) return;

        Send(DockTile, new Selector("setContentView:").SelPtr, IntPtr.Zero);
        ObjectiveC.objc_msgSend(DockTile, "display");
        s_shown = false;
    }

    /// <summary>
    /// <c>[NSApp dockTile]</c>.
    /// </summary>
    static IntPtr DockTile => ObjectiveC.IntPtr_objc_msgSend(SharedApplication, "dockTile");

    /// <summary>
    /// <c>[NSApplication sharedApplication]</c>.
    /// </summary>
    static IntPtr SharedApplication => ObjectiveC.IntPtr_objc_msgSend(ObjectiveC.objc_getClass("NSApplication"), "sharedApplication");

    /// <summary>
    /// The tile's view: the app's icon filling it and a determinate bar from 0 to 1 along its foot. Kept for the run.
    /// </summary>
    static void CreateView()
    {
        var whole = new Rect(0, 0, TileSize, TileSize);
        s_view = NewView("NSView", whole);

        var icon = NewView("NSImageView", whole);
        Send(icon, new Selector("setImage:").SelPtr, ObjectiveC.IntPtr_objc_msgSend(SharedApplication, "applicationIconImage"));
        SendUInteger(icon, new Selector("setImageScaling:").SelPtr, ScaleProportionally);
        Send(s_view, new Selector("addSubview:").SelPtr, icon);

        s_bar = NewView("NSProgressIndicator", new Rect(16, 12, TileSize - 32, 16));
        SendUInteger(s_bar, new Selector("setStyle:").SelPtr, 0);   // NSProgressIndicatorStyleBar
        ObjectiveC.objc_msgSend(s_bar, "setIndeterminate:", false);
        SendDouble(s_bar, new Selector("setMinValue:").SelPtr, 0);
        SendDouble(s_bar, new Selector("setMaxValue:").SelPtr, 1);
        Send(s_view, new Selector("addSubview:").SelPtr, s_bar);
    }

    /// <summary>
    /// A new view of <paramref name="className"/> with <paramref name="frame"/> (<c>alloc</c>, <c>initWithFrame:</c>).
    /// </summary>
    static IntPtr NewView(string className, Rect frame)
    {
        var allocated = ObjectiveC.IntPtr_objc_msgSend(ObjectiveC.objc_getClass(className), "alloc");
        return InitWithFrame(allocated, new Selector("initWithFrame:").SelPtr, frame);
    }

    /// <summary>
    /// An NSRect passed by value (four doubles: in registers on arm64, on the stack on x64).
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    readonly struct Rect(double x, double y, double width, double height)
    {
        /// <summary>
        /// The origin.
        /// </summary>
        public readonly double X = x, Y = y;

        /// <summary>
        /// The size.
        /// </summary>
        public readonly double Width = width, Height = height;
    }

    /// <summary>
    /// <c>objc_msgSend</c> with one NSRect argument, returning a pointer (for <c>initWithFrame:</c>).
    /// </summary>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    static extern IntPtr InitWithFrame(IntPtr receiver, IntPtr selector, Rect frame);

    /// <summary>
    /// <c>objc_msgSend</c> with one pointer argument.
    /// </summary>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    static extern void Send(IntPtr receiver, IntPtr selector, IntPtr arg);

    /// <summary>
    /// <c>objc_msgSend</c> with one NSUInteger argument.
    /// </summary>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    static extern void SendUInteger(IntPtr receiver, IntPtr selector, ulong value);

    /// <summary>
    /// <c>objc_msgSend</c> with one double argument.
    /// </summary>
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    static extern void SendDouble(IntPtr receiver, IntPtr selector, double value);
}
