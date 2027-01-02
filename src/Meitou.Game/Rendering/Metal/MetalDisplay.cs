using System.Diagnostics;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Display;
using Meitou.Game.Rendering.Mac;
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
    /// The window's NSWindow.
    /// </summary>
    IntPtr NSWindow => MacWindow.Handle;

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
    /// <c>frame</c> and <c>backingScaleFactor</c>, for the screen's pixels (<see cref="ScreenPixels"/>).
    /// </summary>
    static readonly Selector FrameSelector = new("frame"), BackingScaleSelector = new("backingScaleFactor");

    /// <summary>
    /// The window the game draws into.
    /// </summary>
    public IWindow Window { get; }

    /// <summary>
    /// The window's behaviour on macOS: showing, full screen, its events, the Dock icon.
    /// </summary>
    public MacWindow MacWindow { get; }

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
        GlfwStartup.Prepare();
        Window = Silk.NET.Windowing.Window.Create(options);
        Window.Initialize();
        Device = MTLDevice.CreateSystemDefaultDevice();
        Queue = Device.NewCommandQueue();

        MacWindow = new MacWindow(Window);

        // The layer has to fill the view (NSViewWidthSizable | NSViewHeightSizable) or the drawable covers only part of
        // the window; its drawable size then follows the view's bounds times the scale factor, retina included.
        var contentView = ObjectiveC.IntPtr_objc_msgSend(NSWindow, "contentView");
        this._contentView = contentView;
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
        Window.Resize += size => Console.WriteLine($"metal     window resize event {size.X}x{size.Y} points");
        Window.FramebufferResize += size => Console.WriteLine($"metal     framebuffer resize event {size.X}x{size.Y} pixels");
        SyncLayer();
    }

    /// <summary>
    /// What AppKit sees right now; a zoom/fullscreen can change the content view or detach the layer without GLFW reporting a framebuffer size.
    /// </summary>
    public string NativeWindowState()
    {
        var view = ObjectiveC.IntPtr_objc_msgSend(NSWindow, "contentView");
        var layer = view == IntPtr.Zero ? IntPtr.Zero : ObjectiveC.IntPtr_objc_msgSend(view, "layer");
        var key = ObjectiveC.IntPtr_objc_msgSend(ObjectiveC.objc_getClass("NSString"), "stringWithUTF8String:", "frame");
        var value = view == IntPtr.Zero ? IntPtr.Zero : MsgSendPtr(view, ValueForKey.SelPtr, key);
        var description = value == IntPtr.Zero ? IntPtr.Zero : ObjectiveC.IntPtr_objc_msgSend(value, "description");
        string frame = description == IntPtr.Zero ? "nil" : Marshal.PtrToStringUTF8(ObjectiveC.IntPtr_objc_msgSend(description, "UTF8String")) ?? "nil";
        bool zoomed = ObjectiveC.bool_objc_msgSend(NSWindow, "isZoomed");
        bool visible = ObjectiveC.bool_objc_msgSend(NSWindow, "isVisible");
        ulong style = ObjectiveC.ulong_objc_msgSend(NSWindow, "styleMask");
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
        var view = ObjectiveC.IntPtr_objc_msgSend(NSWindow, "contentView");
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
    /// The size in pixels of the screen the window is on (its frame in points times its pixels per point), null when AppKit gives no screen: the
    /// size native full screen draws at.
    /// </summary>
    public (int Width, int Height)? ScreenPixels
    {
        get
        {
            var screen = ObjectiveC.IntPtr_objc_msgSend(NSWindow, "screen");
            if (screen == IntPtr.Zero) return null;

            var frame = SendRect(screen, FrameSelector.SelPtr);
            double scale = SendDouble(screen, BackingScaleSelector.SelPtr);
            return ((int)Math.Round(frame.Width * scale), (int)Math.Round(frame.Height * scale));
        }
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

    #region HDR (EDR)

    /// <summary>
    /// CoreGraphics framework path for extended-linear sRGB colour-space lookup.
    /// </summary>
    const string CoreGraphicsPath = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";

    /// <summary>
    /// Objective-C selectors for querying <c>NSScreen</c> EDR headroom and configuring <c>CAMetalLayer</c> HDR output.
    /// </summary>
    static readonly Selector RespondsToSelector = new("respondsToSelector:"),
        MaxPotentialEdrSelector = new("maximumPotentialExtendedDynamicRangeColorComponentValue"),
        MaxEdrSelector = new("maximumExtendedDynamicRangeColorComponentValue"),
        SetWantsEdrSelector = new("setWantsExtendedDynamicRangeContent:"),
        SetColorspaceSelector = new("setColorspace:");

    /// <summary>
    /// CoreGraphics <c>kCGColorSpaceExtendedLinearSRGB</c> <c>CFStringRef</c>, resolved once (zero when unavailable).
    /// </summary>
    static readonly IntPtr ExtendedLinearSrgbName = LoadExtendedLinearSrgbName();

    /// <summary>
    /// Stopwatch timestamp of the last EDR headroom query (0: none yet), rate-limited to once a second.
    /// </summary>
    long _edrPollStamp;

    /// <summary>
    /// The window's screen's maximum potential EDR headroom from the last poll (1.0 on SDR screens).
    /// </summary>
    float _potentialEdr = 1f;

    /// <summary>
    /// Whether the layer is presenting Extended Dynamic Range (RGBA16Float, Extended Linear sRGB).
    /// </summary>
    public bool HdrActive { get; private set; }

    /// <summary>
    /// The screen's current live EDR headroom multiplier (1.0 = SDR white ceiling, &gt; 1.0 on HDR/XDR displays), refreshed about once a second.
    /// </summary>
    public float EdrHeadroom { get; private set; } = 1f;

    /// <summary>
    /// Refreshes the screen's potential and live EDR headroom from <c>NSWindow.screen</c>, at most once a second unless <paramref name="force"/> is set.
    /// </summary>
    public void RefreshEdrHeadroom(bool force = false)
    {
        long now = Stopwatch.GetTimestamp();
        if (!force && _edrPollStamp != 0 && now - _edrPollStamp < Stopwatch.Frequency) return;

        _edrPollStamp = now;
        var screen = ObjectiveC.IntPtr_objc_msgSend(NSWindow, "screen");
        (_potentialEdr, EdrHeadroom) = QueryScreenEdr(screen);
    }

    /// <summary>
    /// Whether the layer should be in HDR mode for <paramref name="wantHdr"/> given the last polled screen capability.
    /// </summary>
    public bool WantHdrActive(bool wantHdr) => wantHdr && _potentialEdr > 1.001f && ExtendedLinearSrgbName != IntPtr.Zero;

    /// <summary>
    /// Switches the layer between Extended Linear sRGB HDR (<see cref="MTLPixelFormat.RGBA16Float"/>) and SDR (<see cref="MTLPixelFormat.BGRA8Unorm"/>).
    /// Call outside a frame after draining in-flight GPU work.
    /// </summary>
    public bool ApplyHdr(bool enable)
    {
        bool want = WantHdrActive(enable);
        if (want == HdrActive) return HdrActive;

        if (want)
        {
            var colorSpace = CGColorSpaceCreateWithName(ExtendedLinearSrgbName);
            if (colorSpace == IntPtr.Zero) return HdrActive;

            _layer.PixelFormat = MTLPixelFormat.RGBA16Float;
            ObjectiveC.objc_msgSend(Layer.NativePtr, SetWantsEdrSelector, true);
            SendVoidPtr(Layer.NativePtr, SetColorspaceSelector.SelPtr, colorSpace);
            CGColorSpaceRelease(colorSpace);
            HdrActive = true;
            Console.WriteLine($"metal     HDR output on (EDR headroom {EdrHeadroom:0.00}x, potential {_potentialEdr:0.00}x)");
            return true;
        }

        _layer.PixelFormat = MTLPixelFormat.BGRA8Unorm;
        ObjectiveC.objc_msgSend(Layer.NativePtr, SetWantsEdrSelector, false);
        SendVoidPtr(Layer.NativePtr, SetColorspaceSelector.SelPtr, IntPtr.Zero);
        HdrActive = false;
        Console.WriteLine("metal     HDR output off");
        return false;
    }

    /// <summary>
    /// Queries <c>NSScreen</c> for its potential and current EDR headroom; returns (1, 1) when no screen is attached or the selectors are absent.
    /// </summary>
    static (float Potential, float Current) QueryScreenEdr(IntPtr screen)
    {
        if (screen == IntPtr.Zero) return (1f, 1f);

        float potential = SendBytePtr(screen, RespondsToSelector.SelPtr, MaxPotentialEdrSelector.SelPtr) != 0
            ? MathF.Max((float)SendDouble(screen, MaxPotentialEdrSelector.SelPtr), 1f)
            : 1f;
        float current = SendBytePtr(screen, RespondsToSelector.SelPtr, MaxEdrSelector.SelPtr) != 0
            ? MathF.Max((float)SendDouble(screen, MaxEdrSelector.SelPtr), 1f)
            : 1f;
        return (potential, current);
    }

    /// <summary>
    /// Loads CoreGraphics and dereferences the exported <c>kCGColorSpaceExtendedLinearSRGB</c> <c>CFStringRef</c>.
    /// </summary>
    static IntPtr LoadExtendedLinearSrgbName()
    {
        if (!NativeLibrary.TryLoad(CoreGraphicsPath, out var library)) return IntPtr.Zero;

        return NativeLibrary.TryGetExport(library, "kCGColorSpaceExtendedLinearSRGB", out var symbol)
            ? Marshal.ReadIntPtr(symbol)
            : IntPtr.Zero;
    }

    /// <summary>
    /// <c>objc_msgSend</c> with one pointer argument returning ObjC <c>BOOL</c> (<see cref="byte"/>), for <c>respondsToSelector:</c>.
    /// </summary>
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern byte SendBytePtr(IntPtr receiver, IntPtr selector, IntPtr arg);

    /// <summary>
    /// <c>objc_msgSend</c> with one pointer argument returning void, for <c>setColorspace:</c>.
    /// </summary>
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern void SendVoidPtr(IntPtr receiver, IntPtr selector, IntPtr arg);

    /// <summary>
    /// CoreGraphics <c>CGColorSpaceCreateWithName</c>.
    /// </summary>
    [DllImport(CoreGraphicsPath)]
    static extern IntPtr CGColorSpaceCreateWithName(IntPtr name);

    /// <summary>
    /// CoreGraphics <c>CGColorSpaceRelease</c>.
    /// </summary>
    [DllImport(CoreGraphicsPath)]
    static extern void CGColorSpaceRelease(IntPtr space);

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
