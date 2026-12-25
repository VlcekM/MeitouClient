using Meitou.Game.Rendering.Display;
using Meitou.Game.Rendering.Post;
using Meitou.Localisation;
using Silk.NET.GLFW;
using Silk.NET.Input;
using Silk.NET.Windowing;
using GlfwCursor = Silk.NET.GLFW.Cursor;
using GlfwImage = Silk.NET.GLFW.Image;

namespace Meitou.Game.Rendering.Upscalers;

/// <summary>
/// The host's side of frame generation: the generator for the swapchain, the settings' and fps counter's lines on it, and the system pointer it
/// needs.
/// </summary>
static class FrameGenerationSetup
{
    #region Generator

    /// <summary>
    /// The frame generator for the display's swapchain (the Frame generation setting, where it could be honoured), or null; made on the first frame.
    /// </summary>
    internal static IFrameGenerator? CreateFrameGenerator(VulkanDisplay display)
    {
        string? why = null;
        IFrameGenerator? generator = null;
        if (display.DlssFrameGeneration) generator = DlssFrameGeneration.TryCreate(display.Context, display.Streamline, out why);
        else if (display.FrameGenerationLayer is { } layer) generator = FrameGeneration.TryCreate(display.Context, layer, out why);

        if (generator is null && why is not null) Console.WriteLine($"frame generation  unavailable: {why}");
        return generator;
    }

    /// <summary>
    /// The active provider and version, or the reason the requested provider is unavailable.
    /// </summary>
    internal static string FrameGenerationState(VulkanDisplay display, IFrameGenerator? generator, FrameGenerationMethod now, bool hdr)
    {
        if (now == FrameGenerationMethod.Off) return Loc.Tr("off");
        if (hdr) return Loc.Tr("off while the HDR output is on");

        var actual = display.ActiveFrameGeneration;
        string provider = Loc.Tr(FrameGenerationName(actual));
        if (generator is FrameGeneration { ProviderName.Length: > 0 } fg)
            provider = Loc.Tr("{1} ({2})", provider, fg.ProviderName);

        if (now == actual) return Loc.Tr("active: {1}", provider);

        string wanted = Loc.Tr(FrameGenerationName(now));
        if (display.FrameGenerationFallbackReason is { Length: > 0 } reason)
            return Loc.Tr("{1} unavailable ({2}), using {3}", wanted, reason, provider);

        return actual == FrameGenerationMethod.Off
            ? Loc.Tr("unavailable (see the log), plain swapchain in use")
            : Loc.Tr("{1} unavailable (see the log), using {2}", wanted, provider);
    }

    /// <summary>
    /// Frames shown per rendered one when a cumulative count is unavailable: DLSS's reported count, two for FSR, or one.
    /// </summary>
    static uint FramesShownPerRendered(IFrameGenerator? generator) => generator switch
    {
        DlssFrameGeneration { Enabled: true, PresentedPerRendered: > 0 } dlss => dlss.PresentedPerRendered,
        { Enabled: true } => 2,
        _ => 1,
    };

    #endregion

    #region Text

    /// <summary>
    /// Counts actual presentations from the AMD replacement swapchain; DLSS reports its presented frames per render.
    /// </summary>
    internal sealed class PresentCounter
    {
        /// <summary>
        /// The layer and cumulative count last sampled.
        /// </summary>
        FfxSwapchain? _layer;
        /// <summary>
        /// The last sampled cumulative count.
        /// </summary>
        ulong _count;

        /// <summary>
        /// The number of images presented since the previous sample.
        /// </summary>
        public uint Sample(FfxSwapchain? layer, IFrameGenerator? generator)
        {
            if (layer?.PresentedCount is not { } count)
            {
                _layer = null;
                _count = 0;
                return FramesShownPerRendered(generator);
            }

            ulong previous = layer == _layer && count >= _count ? _count : 0;
            _layer = layer;
            _count = count;
            return (uint)Math.Min(count - previous, uint.MaxValue);
        }
    }

    /// <summary>
    /// The fps counter's first line (Shift+F9), the separate rendered and presented rates.
    /// </summary>
    internal static string FpsCounterText(int frames, uint presented, double seconds, IFrameGenerator? generator) =>
        generator is { Enabled: true } ? Loc.Tr("FPS: {1} rendered / {2} presented", (frames / seconds).ToString("0"),
            (presented / seconds).ToString("0")) : Host.FpsCounter.FpsLine(frames / seconds);

    /// <summary>
    /// The method's name as the settings and the log show it: "FSR 3", "DLSS" or "off".
    /// </summary>
    internal static string FrameGenerationName(FrameGenerationMethod method) => method switch
    {
        FrameGenerationMethod.Fsr => "FSR 3",
        FrameGenerationMethod.Fsr4 => "FSR 4",
        FrameGenerationMethod.Dlss => "DLSS",
        _ => "off",
    };

    #endregion

    /// <summary>
    /// The game's pointer as the window's cursor (a custom cursor image of the pointer at its drawn size, its hot spot on the mouse), set again only
    /// when the pointer changes, or a system cursor. Each GLFW cursor handle is created once and cached, avoiding per-change GDI icon creation and
    /// destruction on the main thread (and Silk.NET 2.23.0's <c>GlfwCursor</c> leaks, #652). While frame generation runs the window system draws it:
    /// in a frame it would reach the screen a held-back frame late and, as part of the interface, be interpolated between frames.
    /// </summary>
    internal sealed class SystemPointer : IDisposable
    {
        /// <summary>
        /// The GLFW API, resolved once when a GLFW window handle is available.
        /// </summary>
        Glfw? _glfw;

        /// <summary>
        /// The GLFW window handle a cursor was last applied to, so <see cref="Dispose"/> can clear it before destroying handles.
        /// </summary>
        nint _window;

        /// <summary>
        /// Cached custom GLFW cursor handles (<c>GLFWcursor*</c>), keyed by pointer name.
        /// </summary>
        readonly Dictionary<string, nint> _custom = [];

        /// <summary>
        /// Cached standard GLFW cursor handles (<c>GLFWcursor*</c>), keyed by standard cursor kind.
        /// </summary>
        readonly Dictionary<StandardCursor, nint> _standards = [];

        /// <summary>
        /// The pointer image last shown (null: a system cursor).
        /// </summary>
        string? _shown;

        /// <summary>
        /// The system cursor last set.
        /// </summary>
        StandardCursor _standard = StandardCursor.Default;

        /// <summary>
        /// The GLFW cursor handle last applied to <see cref="_window"/> (0: the platform default arrow).
        /// </summary>
        nint _active;

        /// <summary>
        /// Whether a GLFW cursor has been applied to <see cref="_window"/> yet.
        /// </summary>
        bool _activeSet;

        /// <summary>
        /// Shows the pointer <paramref name="name"/> as the window's cursor: its cached custom handle, or the system arrow when the interface has no
        /// image for it; nothing when it is already shown.
        /// </summary>
        public void Show(IWindow? window, ICursor cursor, PlayerInterface player, string name)
        {
            if (name == _shown) return;

            _shown = name;
            if (window?.Native?.Glfw is { } rawWindow)
            {
                SetGlfw(rawWindow, CustomHandle(player, name));
                return;
            }

            ShowFallback(cursor, player, name);
        }

        /// <summary>
        /// Back to a system cursor (Hardware mouse, or frame generation off): the arrow, or the enhanced Hardware mouse's hand or crosshair.
        /// </summary>
        public void Standard(IWindow? window, ICursor cursor, StandardCursor kind = StandardCursor.Default)
        {
            if (_shown is null && kind == _standard) return;

            _shown = null;
            _standard = kind;
            if (window?.Native?.Glfw is { } rawWindow)
            {
                SetGlfw(rawWindow, StandardHandle(kind));
                return;
            }

            cursor.Type = CursorType.Standard;
            cursor.StandardCursor = kind;
        }

        /// <summary>
        /// Clears the active GLFW cursor from the window and destroys every cached GLFW cursor handle.
        /// </summary>
        public unsafe void Dispose()
        {
            if (_glfw is not { } glfw) return;

            if (_window != 0)
            {
                glfw.SetCursor((WindowHandle*)_window, null);
                _window = 0;
            }

            foreach (nint handle in _custom.Values)
            {
                if (handle != 0) glfw.DestroyCursor((GlfwCursor*)handle);
            }

            foreach (nint handle in _standards.Values)
            {
                if (handle != 0) glfw.DestroyCursor((GlfwCursor*)handle);
            }

            _custom.Clear();
            _standards.Clear();
            _shown = null;
            _standard = StandardCursor.Default;
            _active = 0;
            _activeSet = false;
        }

        /// <summary>
        /// Applies <paramref name="handle"/> (0 for the system default arrow) to <paramref name="rawWindow"/> when it differs from the active one.
        /// </summary>
        unsafe void SetGlfw(nint rawWindow, nint handle)
        {
            if (_activeSet && _window == rawWindow && _active == handle) return;

            var glfw = _glfw ??= Glfw.GetApi();
            glfw.SetCursor((WindowHandle*)rawWindow, (GlfwCursor*)handle);
            _window = rawWindow;
            _active = handle;
            _activeSet = true;
        }

        /// <summary>
        /// Returns the cached custom GLFW cursor handle for <paramref name="name"/>, creating it once from <see cref="PointerView.PointerImage"/>.
        /// </summary>
        unsafe nint CustomHandle(PlayerInterface player, string name)
        {
            if (_custom.TryGetValue(name, out nint cached)) return cached;

            if (player.PointerPanel.PointerImage(name) is not { } pointer) return 0;

            var glfw = _glfw ??= Glfw.GetApi();
            nint created;
            fixed (byte* pixels = pointer.Image.Pixels)
            {
                var image = new GlfwImage { Width = pointer.Image.Width, Height = pointer.Image.Height, Pixels = pixels };
                created = (nint)glfw.CreateCursor(&image, pointer.HotX, pointer.HotY);
            }

            if (created != 0) _custom[name] = created;
            return created;
        }

        /// <summary>
        /// Returns the cached standard GLFW cursor handle for <paramref name="kind"/> (0 for <see cref="StandardCursor.Default"/>).
        /// </summary>
        unsafe nint StandardHandle(StandardCursor kind)
        {
            if (kind == StandardCursor.Default) return 0;
            if (_standards.TryGetValue(kind, out nint cached)) return cached;

            var shape = StandardShape(kind);
            if (shape is null) return 0;

            var glfw = _glfw ??= Glfw.GetApi();
            nint created = (nint)glfw.CreateStandardCursor(shape.Value);
            if (created != 0) _standards[kind] = created;
            return created;
        }

        /// <summary>
        /// Maps Silk.NET's <see cref="StandardCursor"/> to GLFW's <see cref="CursorShape"/>, or null for the default arrow.
        /// </summary>
        static CursorShape? StandardShape(StandardCursor kind) => kind switch
        {
            StandardCursor.Arrow => CursorShape.Arrow,
            StandardCursor.IBeam => CursorShape.IBeam,
            StandardCursor.Crosshair => CursorShape.Crosshair,
            StandardCursor.Hand => CursorShape.Hand,
            StandardCursor.HResize => CursorShape.HResize,
            StandardCursor.VResize => CursorShape.VResize,
            StandardCursor.ResizeAll => CursorShape.AllResize,
            StandardCursor.NeswResize => CursorShape.NeswResize,
            StandardCursor.NwseResize => CursorShape.NwseResize,
            StandardCursor.NotAllowed => CursorShape.NotAllowed,
            _ => null,
        };

        /// <summary>
        /// Non-GLFW fallback through Silk.NET's <see cref="ICursor"/>: switches to Standard before Custom so Silk.NET destroys the previous cursor.
        /// </summary>
        void ShowFallback(ICursor cursor, PlayerInterface player, string name)
        {
            if (player.PointerPanel.PointerImage(name) is not { } pointer)
            {
                cursor.Type = CursorType.Standard;
                cursor.StandardCursor = _standard = StandardCursor.Default;
                return;
            }

            cursor.Type = CursorType.Standard;
            cursor.HotspotX = pointer.HotX;
            cursor.HotspotY = pointer.HotY;
            cursor.Image = new Silk.NET.Core.RawImage(pointer.Image.Width, pointer.Image.Height, pointer.Image.Pixels);
            cursor.Type = CursorType.Custom;
        }
    }
}
