using System.Security.Cryptography;
using System.Text;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;
using Meitou.Game.Rendering.Gpu.Shaders;
using Meitou.Game.Rendering.Post;
using Meitou.Game.Rendering.Upscalers;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Silk.NET.Windowing;

namespace Meitou.Game.Rendering.Display;

/// <summary>
/// The window and the GPU behind the renderers: a Vulkan device, the native <see cref="GpuContext"/> they draw with and,
/// with a window, <see cref="VulkanPresenter"/> showing its backbuffer. Without a window (offscreen pictures, benchmarks) Vulkan runs
/// headless. <c>MEITOU_VK_VALIDATION=1</c> turns on the validation layer; its error count is reported on dispose.
/// </summary>
public sealed unsafe class VulkanDisplay : IDisposable
{
    #region Device and window

    /// <summary>
    /// The window's presenter; null when headless.
    /// </summary>
    readonly VulkanPresenter? _presenter;

    /// <summary>
    /// <c>MEITOU_VK_VALIDATION</c> asked for the validation layer (dispose then reports a clean run too).
    /// </summary>
    readonly bool _validationRequested;

    /// <summary>
    /// <c>MEITOU_PIPELINE_STATS</c> enabled in-process pipeline executable statistics for this display.
    /// </summary>
    readonly bool _pipelineStatsEnv;

    /// <summary>
    /// Optional JSON output path configured through <c>MEITOU_PIPELINE_STATS</c>.
    /// </summary>
    readonly string? _pipelineStatsEnvPath;

    /// <summary>
    /// Whether this display captured shader metrics (via <see cref="PipelineExecutableProperties"/> or <c>MEITOU_PIPELINE_STATS</c>).
    /// </summary>
    readonly bool _capturePipelineStats;

    /// <summary>
    /// The window; null when headless.
    /// </summary>
    public IWindow? Window { get; }

    /// <summary>
    /// The window's behaviour on macOS, the same as the Metal path's; null elsewhere and when headless.
    /// </summary>
    internal IMacWindow? MacWindow { get; }

    /// <summary>
    /// The 1-based monitor requested for this display's full-screen window; null selects the primary monitor.
    /// </summary>
    public int? Monitor { get; }
    /// <summary>
    /// The Vulkan device.
    /// </summary>
    public VulkanDevice Device { get; }

    /// <summary>
    /// The native GPU API the renderers draw with; its frames are what <see cref="BeginFrame"/> / <see cref="Present"/> begin and submit.
    /// </summary>
    public GpuContext Context { get; }

    /// <summary>
    /// Streamline (DLSS), when <c>dlss</c> asked for it and it loaded; shut down before the device.
    /// </summary>
    public Streamline? Streamline { get; }

    /// <summary>
    /// NGX (DLSS on Linux, or on Windows with frame generation), when <c>dlss</c> asked for it and its client library and the DLSS model loaded; shut
    /// down before the device.
    /// </summary>
    public Ngx? Ngx { get; }

    /// <summary>
    /// Set before creating the display: turns on the device features of the bench's triangle measurements
    /// (<see cref="VulkanDeviceOptions.TriangleMeasurements"/>; <c>--bench-tris</c>).
    /// </summary>
    public static bool TriangleMeasurements { get; set; }

    /// <summary>
    /// Set before creating the display: enables <c>VK_KHR_pipeline_executable_properties</c> (<see cref="VulkanDeviceOptions.PipelineExecutableProperties"/>;
    /// <c>--bench-shader-stats</c>) and bypasses the on-disk pipeline cache.
    /// </summary>
    public static bool PipelineExecutableProperties { get; set; }

    /// <summary>
    /// Marks that the benchmark harness already printed the shader-metrics summary so <see cref="Dispose"/> does not duplicate it.
    /// </summary>
    internal bool ShaderStatsReported { get; set; }

    /// <summary>
    /// Set before creating the display: ray queries for the global illumination (<see cref="VulkanDeviceOptions.RayTracing"/>; <c>--gi-debug</c>).
    /// </summary>
    public static bool RayTracing { get; set; }

    /// <summary>
    /// Set before creating the display: the GPU asked for (<see cref="VulkanDeviceOptions.Gpu"/>; <see cref="GpuChoice.Asked"/>).
    /// </summary>
    public static string? Gpu { get; set; }

    /// <summary>
    /// A window created from <paramref name="options"/> (its Vulkan surface; shown), or headless when <paramref name="options"/> is null;
    /// <paramref name="hdr"/>: asks for an HDR10 swapchain (<see cref="HdrActive"/>).
    /// </summary>
    public VulkanDisplay(WindowOptions? options, bool vsync, bool dlss = false, FrameGenerationMethod frameGeneration = FrameGenerationMethod.Off,
        bool hdr = false, int? monitor = null)
    {
        Monitor = monitor;
        var (validation, sync, gpu) = VulkanDeviceOptions.FromEnvironment();
        _validationRequested = validation == true;
        (_pipelineStatsEnv, _pipelineStatsEnvPath) = PipelineExecutableMetrics.FromEnvironment();
        _capturePipelineStats = PipelineExecutableProperties || _pipelineStatsEnv;
        var deviceOptions = new VulkanDeviceOptions
        {
            Validation = validation == true,
            SyncValidation = sync,
            GpuValidation = gpu,
            PipelineCachePath = PipelineCacheFile(),
            PipelineFaultFolder = PipelineFaultFolder(),
            TriangleMeasurements = TriangleMeasurements,
            PipelineExecutableProperties = _capturePipelineStats,
            RayTracing = RayTracing,
            Gpu = Gpu,
        };

        // Both vendors' frame generation are made ready where they can be, whatever the setting says now, so that it is followed without a
        // restart (ApplyDisplayMode). DLSS's goes through Streamline (Windows, a window): its feature is loaded with DLSS, and unloaded until
        // asked for. FSR 3's needs AMD's library and queues of its own, after Streamline's (a compute family's where the graphics family lacks
        // them); its swapchain is made when asked for.
        bool ready = options is not null;
        string? layerWhy = OperatingSystem.IsMacOS() ? "the FFX library is not available for Metal" : null;
        _layerLoads = ready && layerWhy is null && FfxSwapchain.LibraryLoads(out _, out layerWhy);
        _layerWhy = layerWhy;
        (Ngx, Streamline) = LoadDlss(dlss, dlss && ready && OperatingSystem.IsWindows(), deviceOptions);
        _layerFirstQueue = deviceOptions.ExtraGraphicsQueues;
        if (_layerLoads || ready && OperatingSystem.IsWindows() && FfxApi.Fsr4FrameGenerationLibraryThere)
        {
            deviceOptions.ExtraGraphicsQueues += FfxSwapchain.WantedExtraQueues;
            deviceOptions.ExtraComputeQueues += FfxSwapchain.WantedExtraQueues;
        }
        if (options is not null) Window = OpenWindow(options.Value, deviceOptions);
#if MEITOU_METAL
        if (Window is not null && OperatingSystem.IsMacOS()) MacWindow = new Mac.MacWindow(Window);
#endif
        Device = VulkanDevice.Create(deviceOptions);
        ReportDevice();

        Context = new GpuContext(Device);
        if (options is not null)
        {
            _presenter = CreatePresenter(vsync, hdr);
            ApplyDisplayMode(frameGeneration, hdr);
        }
    }

    /// <summary>
    /// The signature before <c>monitor</c>, kept for code mods built against it (docs/modding.md "API compatibility").
    /// </summary>
    public VulkanDisplay(WindowOptions? options, bool vsync, bool dlss, FrameGenerationMethod frameGeneration, bool hdr)
        : this(options, vsync, dlss, frameGeneration, hdr, null)
    {
    }

    /// <summary>
    /// Whether AMD's library loaded (and why not), and the first of the device's extra queues that is the layer's (those before are
    /// Streamline's).
    /// </summary>
    readonly bool _layerLoads;

    /// <summary>
    /// See <see cref="_layerLoads"/>.
    /// </summary>
    readonly string? _layerWhy;

    /// <summary>
    /// See <see cref="_layerLoads"/>.
    /// </summary>
    readonly int _layerFirstQueue;

    /// <summary>
    /// Sets the window's swapchain up for <paramref name="method"/>'s frame generation, keeping the current HDR output setting.
    /// </summary>
    public bool ApplyFrameGeneration(FrameGenerationMethod method) => ApplyDisplayMode(method, WantHdr);

    /// <summary>
    /// Sets the window's swapchain up for <paramref name="method"/>'s frame generation and <paramref name="hdr"/> output, between two frames (also
    /// the first): AMD's layer made or destroyed, DLSS's feature loaded or unloaded, HDR toggled, and the swapchain dropped for the next frame to make
    /// it anew with the right format and provider (<see cref="VulkanPresenter.DropSwapchain"/>). Nothing when it is set up so already. False when the
    /// method cannot be had here (logged): the plain swapchain is in use then.
    /// </summary>
    internal bool ApplyDisplayMode(FrameGenerationMethod method, bool hdr)
    {
        if (_presenter is null) return method == FrameGenerationMethod.Off;

        bool wantMl = method == FrameGenerationMethod.Fsr4;
        bool wantLayer = method == FrameGenerationMethod.Fsr || wantMl, wantDlss = method == FrameGenerationMethod.Dlss;
        var sl = Streamline is { FrameGenerationSupported: true } ? Streamline : null;
        bool hasLayer = _presenter.FrameGeneration is not null, hasDlss = sl is { FrameGenerationOn: true };
        bool layerChanges = wantLayer != hasLayer || (hasLayer && _presenter.FrameGeneration!.MachineLearning != wantMl);
        bool hdrChanges = _presenter.WantHdr != hdr;
        if (hdrChanges || layerChanges || (sl is not null && wantDlss != hasDlss))
        {
            _presenter.DropSwapchain();
            _presenter.SetWantHdr(hdr);
            sl?.SetFrameGenerationLoaded(wantDlss);
            if (wantLayer) _presenter.FrameGeneration = CreateFrameGenerationLayer(wantMl);
        }

        if (wantDlss && sl is null)
        {
            Console.WriteLine("frame generation  DLSS unavailable: "
                + (OperatingSystem.IsWindows() ? "see the frame generation and upscaler lines above" : "it needs Streamline, which is Windows only"));
        }

        return method switch
        {
            FrameGenerationMethod.Fsr or FrameGenerationMethod.Fsr4 => _presenter.FrameGeneration is not null,
            FrameGenerationMethod.Dlss => sl is { FrameGenerationOn: true },
            _ => true,
        };
    }

    /// <summary>
    /// Selects the ML layer where available and falls back to the SDK 1.1.4 layer otherwise.
    /// </summary>
    FfxSwapchain? CreateFrameGenerationLayer(bool ml)
    {
        string? why = _layerWhy;
        if (ml)
        {
            if (Upscalers.FrameGeneration.TryLoadMl(Device, out _, out _, out why)
                && FfxSwapchain.TryCreate(Device, _layerFirstQueue, true, out why) is { } mlLayer)
                return mlLayer;

            Console.WriteLine($"frame generation  FSR 4 unavailable, trying FSR 3: {why}");
        }

        why = _layerWhy;
        var layer = _layerLoads ? FfxSwapchain.TryCreate(Device, _layerFirstQueue, out why) : null;
        if (layer is null) Console.WriteLine($"frame generation  FSR 3 unavailable: {why}");

        return layer;
    }

    /// <summary>
    /// DLSS's library, loaded before the instance (each adds what it needs to the device): NGX, or Streamline on Windows when NGX is not taken.
    /// </summary>
    static (Ngx? Ngx, Streamline? Streamline) LoadDlss(bool dlss, bool dlssFrameGeneration, VulkanDeviceOptions deviceOptions)
    {
        Ngx? ngx = null;
        Streamline? streamline = null;
        if (dlss && OperatingSystem.IsWindows())
        {
            // Streamline goes in before the instance and adds what it needs to the device. Without it NGX directly (meitou_ngx.dll), when there.
            streamline = Streamline.TryInit(dlssFrameGeneration, out var why);
            if (streamline is not null) streamline.Apply(deviceOptions);
            else
            {
                Console.WriteLine($"upscaler  {why}");
                ngx = Ngx.TryInit(out _);
                ngx?.Apply(deviceOptions);
            }
        }
        else if (dlss && OperatingSystem.IsLinux())
        {
            // Linux: NGX through NVIDIA's client library (libmeitou_ngx.so), likewise before the instance.
            ngx = Ngx.TryInit(out var why);
            if (ngx is null) Console.WriteLine($"upscaler  {why}");
            else ngx.Apply(deviceOptions);
        }

        return (ngx, streamline);
    }

    /// <summary>
    /// The window (shown, with its icon), its Vulkan surface's instance extensions and surface factory added to <paramref name="deviceOptions"/>.
    /// </summary>
    IWindow OpenWindow(WindowOptions options, VulkanDeviceOptions deviceOptions)
    {
        VulkanDevice.RequireLoader();
        GlfwStartup.Prepare();
        var window = Silk.NET.Windowing.Window.Create(options with { API = GraphicsAPI.DefaultVulkan, VSync = false });
        WaylandDesktop.Initialize(window);
        if (window.Native?.Wayland is null) SetWindowIcon(window);
        var surface = window.VkSurface ?? throw new InvalidOperationException("the window has no Vulkan surface support");
        var names = surface.GetRequiredExtensions(out uint count);
        var extensions = new string[count];
        for (int i = 0; i < count; i++) extensions[i] = SilkMarshal.PtrToString((nint)names[i])!;

        // Always enable VK_EXT_swapchain_colorspace where offered so HDR output can be toggled at run time without restarting.
        string[] hdrExtensions = HasInstanceExtension("VK_EXT_swapchain_colorspace") ? ["VK_EXT_swapchain_colorspace"] : [];
        deviceOptions.InstanceExtensions = [.. extensions, .. hdrExtensions, .. deviceOptions.InstanceExtensions ?? []];
        deviceOptions.CreateSurface = instance => surface.Create<AllocationCallbacks>(instance.ToHandle(), null).ToSurface();

        // DLSS frame generation looks the window up by its surface: once the device is handed over, the surface is made again through the
        // interposer.
        if (Streamline is { FrameGenerationLoaded: true } sl && window.Native?.Win32 is { } win32)
            sl.UseWindow(win32.Hwnd, win32.HInstance);
        return window;
    }

    /// <summary>
    /// Every Vulkan device with its kind and why one was skipped, why the GPU asked for is not in use, and a warning when the device in use is a
    /// software renderer (docs/renderer-native.md "Which GPU"), and the memory a small integrated GPU shares with the system, in log.txt.
    /// </summary>
    void ReportGpus()
    {
        foreach (var c in Device.Candidates)
        {
            Console.WriteLine(GpuChoice.LogLine(c, c.Index == Device.CandidateIndex));
        }

        if (Device.GpuProblem is { } problem) Console.WriteLine($"gpu       the GPU asked for is not in use: {problem}");
        if (Device.Allocator.SharesSystemHeap)
        {
            ulong own = Device.LocalMemory().Budget, all = Device.VideoMemory().Budget;
            Console.WriteLine($"gpu       {own >> 20} MB of video memory of its own: up to {(all - own) >> 20} MB of system memory is used with it");
        }

        if (Device.IsSoftware) Console.WriteLine($"warning   {SoftwareRendererLog}");
        SoftwareRendererNotice.Report(Device);
    }

    /// <summary>
    /// log.txt's warning when the game draws on a software renderer.
    /// </summary>
    const string SoftwareRendererLog = "drawing on a software renderer: the CPU draws every frame, so the game runs very slowly. Install or update the "
        + "graphics card's driver (it needs Vulkan 1.3); the gpu lines above say why each device was skipped. --gpu or MEITOU_GPU picks one.";

    /// <summary>
    /// The device and the diagnostics in effect, in log.txt.
    /// </summary>
    void ReportDevice()
    {
        // The validation mode in log.txt: a report then shows whether MEITOU_VK_VALIDATION=sync took effect.
        string validationMode = !Device.ValidationEnabled ? "" : Device.SyncValidationEnabled ? ", validation on (sync)" : ", validation on";

        // The driver in log.txt: a report of a driver-specific fault then shows which driver it was. Its version number apart: Intel's Windows
        // driver names none in its own text ("Intel Corporation Intel driver", #2142).
        string driver = Device.DriverName.Length > 0 ? $"{Device.DriverName} ({Device.DriverVersion})" : Device.DriverVersion;
        string api = PackedVersion.Vulkan(Device.ApiVersion);
        Console.WriteLine($"vulkan    {Device.DeviceName}, driver {driver}, Vulkan {api}{validationMode}");
        ReportGpus();
        if (GpuContext.DiagSubmit || GpuContext.DiagIdle)
        {
            string submit = GpuContext.DiagSubmit ? " MEITOU_DIAG_SUBMIT" : "";
            string idle = GpuContext.DiagIdle ? " MEITOU_DIAG_IDLE" : "";
            Console.WriteLine($"diagnostic{submit}{idle} on (issue #108; slower frames)");
        }

        if (GpuContext.DiagNoMaterialCache || GpuContext.DiagNoGrow)
        {
            string cache = GpuContext.DiagNoMaterialCache ? " MEITOU_DIAG_NO_MATERIAL_CACHE" : "";
            string grow = GpuContext.DiagNoGrow ? " MEITOU_DIAG_NO_GROW" : "";
            Console.WriteLine($"diagnostic{cache}{grow} on (issue #319)");
        }

        if (DeviceFault.Tracking) Console.WriteLine($"diagnostic MEITOU_DIAG_FAULT on (issue #319): {Device.Faults.Describe()}");
    }

    /// <summary>
    /// The window's presenter, through Streamline's present and swapchain hooks where DLSS loaded, and AMD's layer when frame generation wants it.
    /// </summary>
    VulkanPresenter CreatePresenter(bool vsync, bool hdr) => new(Context, vsync)
    {
        PresentFunction = Streamline is { DlssSupported: true } s ? s.PresentProxy : null,
        StreamlineHooks = Streamline is { FrameGenerationSupported: true } g ? g.Swapchain : null,
        WantHdr = hdr,
    };

    /// <summary>
    /// The two moons as the window's icon (the embedded 256 x 256 RGBA); a window system that refuses it keeps the default.
    /// </summary>
    static void SetWindowIcon(IWindow window)
    {
        try
        {
            using var stream = typeof(VulkanDisplay).Assembly.GetManifestResourceStream("meitou-256.rgba");
            if (stream is null) return;
            var pixels = new byte[256 * 256 * 4];
            stream.ReadExactly(pixels);
            var icon = new Silk.NET.Core.RawImage(256, 256, pixels);
            window.SetWindowIcon(ref icon);
        }
        catch (Exception e)
        {
            Console.WriteLine($"window icon  {e.Message}");
        }
    }

    /// <summary>
    /// Whether an HDR10 swapchain is asked for (<see cref="VulkanPresenter.WantHdr"/>).
    /// </summary>
    public bool WantHdr => _presenter?.WantHdr ?? false;

    /// <summary>
    /// The window shows HDR10: draw with <see cref="Meitou.Game.Rendering.Frame.UiLayer.CompositeHdr"/>. Known after the first
    /// <see cref="BeginFrame"/>.
    /// </summary>
    public bool HdrActive => _presenter?.HdrActive ?? false;

    /// <summary>
    /// Whether the Vulkan loader offers the instance extension <paramref name="name"/>.
    /// </summary>
    static unsafe bool HasInstanceExtension(string name)
    {
        var vk = Vk.GetApi();
        uint n = 0;
        if (vk.EnumerateInstanceExtensionProperties((byte*)null, &n, null) != Result.Success) return false;

        var properties = new ExtensionProperties[n];
        fixed (ExtensionProperties* p = properties)
        {
            if (vk.EnumerateInstanceExtensionProperties((byte*)null, &n, p) != Result.Success) return false;

            for (uint i = 0; i < n; i++)
            {
                if (SilkMarshal.PtrToString((nint)p[i].ExtensionName) == name) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Disposes the presenter and the context, waits for the frames in flight, then releases Streamline, NGX, the device and the window; reports the
    /// validation errors when there were any or the layer was asked for. Diagnostic shader-stats I/O runs before teardown and never interrupts it.
    /// </summary>
    public void Dispose()
    {
        try
        {
            if (_capturePipelineStats && Context.Pipelines.ExecutableMetrics is { } metrics)
            {
                TryFlushPipelineStats(metrics.Snapshot(), _pipelineStatsEnvPath, _pipelineStatsEnv && !ShaderStatsReported,
                    Console.Out, Console.Error);
            }
        }
        finally
        {
            _presenter?.Dispose();
            Context.Dispose();
            Device.Frames.WaitAll();   // what was released after the frames in flight
            Streamline?.Dispose();
            Ngx?.Dispose();
            if (Device.ValidationErrors > 0)
                Console.WriteLine($"vulkan validation: {Device.ValidationErrors} errors\n{string.Join("\n", Device.ValidationLog.Take(20))}");
            else if (_validationRequested) Console.WriteLine("vulkan validation: 0 errors");
            Device.Dispose();
            Window?.Dispose();
        }
    }

    /// <summary>
    /// Writes and/or prints captured pipeline executable metrics without letting file-system errors abort teardown or mask an unwinding exception.
    /// </summary>
    internal static bool TryFlushPipelineStats(PipelineExecutableReport report, string? outputPath, bool printSummary, TextWriter stdout,
        TextWriter stderr)
    {
        bool ok = true;
        if (!string.IsNullOrEmpty(outputPath))
        {
            try
            {
                PipelineExecutableMetrics.Save(report, outputPath);
                stdout.WriteLine($"saved     {outputPath} (VK_KHR_pipeline_executable_properties)");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                stderr.WriteLine($"shaders   failed to write pipeline stats to '{outputPath}': {e.Message}");
                ok = false;
            }
        }

        if (printSummary) PipelineExecutableMetrics.PrintSummary(report, stdout);
        return ok;
    }

    /// <summary>
    /// <see cref="Data.World.LoadCaches.Root"/>'s <c>pipeline-cache.bin</c> (the driver checks the header and ignores a cache from another device or
    /// driver); <c>--no-load-cache</c> turns it off. Drops the file when the shared shader ABI (<see cref="PipelineCacheStamp"/>) changed so stale
    /// pipelines from older versions do not bloat the cache. Null when there is no place for it.
    /// </summary>
    static string? PipelineCacheFile()
    {
        if (Data.World.LoadCaches.Disabled) return null;
        var dir = Data.World.LoadCaches.Root;
        if (!Path.IsPathRooted(dir)) return null;

        try
        {
            Directory.CreateDirectory(dir);
            string cachePath = Path.Combine(dir, "pipeline-cache.bin");
            ResetCacheOnAbiChange(dir, cachePath);
            return cachePath;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Removes <paramref name="cachePath"/> when <c>pipeline-cache.stamp</c> does not match <see cref="PipelineCacheStamp"/>, then records the
    /// current stamp. Changing <see cref="NativeShaders.FrameBlock"/> invalidates every native shader, so keeping the old cache only bloats it.
    /// </summary>
    static void ResetCacheOnAbiChange(string dir, string cachePath)
    {
        string stampPath = Path.Combine(dir, "pipeline-cache.stamp");
        string expected = PipelineCacheStamp();
        string? existing = File.Exists(stampPath) ? File.ReadAllText(stampPath).Trim() : null;
        if (string.Equals(existing, expected, StringComparison.Ordinal)) return;

        if (File.Exists(cachePath))
        {
            Console.WriteLine("pipeline  shader ABI changed: resetting pipeline-cache.bin");
            File.Delete(cachePath);
        }

        File.WriteAllText(stampPath, expected);
    }

    /// <summary>
    /// Short hex hash of the shared shader ABI (frame UBO layout and SPIR-V cache versions).
    /// </summary>
    static string PipelineCacheStamp()
    {
        string input = $"v{GlslProgramCompiler.CacheVersion}:{GlslProgramCompiler.NativeCacheVersion}\n{NativeShaders.FrameBlock}";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash.AsSpan(0, 8));
    }

    /// <summary>
    /// <see cref="Data.World.LoadCaches.Root"/>, where the pipeline fault guard keeps its files (#2142), also with <c>--no-load-cache</c>; null when
    /// it is not a full path.
    /// </summary>
    static string? PipelineFaultFolder()
    {
        var dir = Data.World.LoadCaches.Root;
        return Path.IsPathRooted(dir) ? dir : null;
    }

    #endregion

    #region Frames

    /// <summary>
    /// With a window: what the frame is drawn into (the window's framebuffer size), valid after <see cref="BeginFrame"/>; null when headless.
    /// </summary>
    public GpuTexture? Backbuffer => _presenter?.Backbuffer;

    /// <summary>
    /// Stopwatch ticks spent acquiring swapchain images (0 when headless).
    /// </summary>
    public long AcquireTicks => _presenter?.AcquireTicks ?? 0;
    /// <summary>
    /// Stopwatch ticks spent presenting (0 when headless).
    /// </summary>
    public long PresentTicks => _presenter?.PresentTicks ?? 0;

    /// <summary>
    /// The window's vsync (<see cref="VulkanPresenter.VSync"/>; the swapchain is remade at the next frame). Always off without a window.
    /// </summary>
    public bool VSync { get => _presenter?.VSync ?? false; set { if (_presenter is not null) _presenter.VSync = value; } }

    /// <summary>
    /// Whether the driver may take the monitor for the window (<see cref="VulkanPresenter.ExclusiveAllowed"/>, the Exclusive screen mode).
    /// </summary>
    public bool ExclusiveAllowed
    {
        get => _presenter?.ExclusiveAllowed ?? false;
        set
        {
            if (_presenter is not null) _presenter.ExclusiveAllowed = value;
        }
    }

    /// <summary>
    /// True while the swapchain goes through AMD's frame-interpolation layer (the Frame generation setting, when it could be honoured; false after a
    /// fallback).
    /// </summary>
    public bool FrameGeneration => _presenter?.FrameGeneration is not null;

    /// <summary>
    /// The actual method the replacement swapchain was configured for, including fallback.
    /// </summary>
    internal FrameGenerationMethod ActiveFrameGeneration => DlssFrameGeneration ? FrameGenerationMethod.Dlss
        : _presenter?.FrameGeneration is { MachineLearning: true } ? FrameGenerationMethod.Fsr4
        : FrameGeneration ? FrameGenerationMethod.Fsr : FrameGenerationMethod.Off;

    /// <summary>
    /// The frame-interpolation layer itself (null for the plain swapchain); frame generation is configured on top of it.
    /// </summary>
    public FfxSwapchain? FrameGenerationLayer => _presenter?.FrameGeneration;

    /// <summary>
    /// True while the swapchain goes through Streamline with DLSS frame generation (the Frame generation setting's DLSS, where supported).
    /// </summary>
    public bool DlssFrameGeneration => _presenter?.StreamlineHooks is not null && Streamline is { FrameGenerationOn: true };

    /// <summary>
    /// Opens a rendered frame for Reflex (DLSS frame generation): its frame token, Reflex's sleep, the simulation start marker. Call before the world
    /// advances; does nothing without DLSS frame generation.
    /// </summary>
    public void BeginLatencyFrame() => Streamline?.BeginFrame();

    /// <summary>
    /// Starts a frame of the given size; false when nothing can be shown (a minimised window): skip drawing.
    /// </summary>
    public bool BeginFrame(int width, int height)
    {
        Streamline?.Marker(PclMarker.SimulationEnd);
        Streamline?.Marker(PclMarker.RenderSubmitStart);
        return _presenter?.BeginFrame(width, height) ?? width > 0 && height > 0;
    }

    /// <summary>
    /// Shows the frame (headless: just submits it). The backbuffer stays intact until the next frame, so a screenshot of it is read after this. With
    /// <paramref name="topDown"/> the window shows that finished picture (row 0 the top) instead of the flipped backbuffer.
    /// </summary>
    public void Present(GpuTexture? topDown = null)
    {
        Streamline?.Marker(PclMarker.RenderSubmitEnd);
        Streamline?.Marker(PclMarker.PresentStart);
        if (_presenter is not null) _presenter.Present(topDown);
        else Context.EndFrame();
        Streamline?.Marker(PclMarker.PresentEnd);
        Streamline?.EndFrame();
    }

    /// <summary>
    /// Headless: ends the frame (submits it).
    /// </summary>
    public void EndFrame() => Context.EndFrame();

    #endregion
}