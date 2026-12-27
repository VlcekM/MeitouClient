using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Gpu.Core;
using Silk.NET.Vulkan;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace Meitou.Game.Rendering.Upscalers;

/// <summary>
/// AMD's frame-interpolation swapchain (FidelityFX SDK 1.1.4 and SDK 2.4 on Windows for ML; the Vulkan API headers and
/// <c>ffx_provider_framegenerationswapchain_vk.cpp</c> give the struct layouts and the call order), standing
/// in for the plain <c>vkCreateSwapchainKHR</c> / acquire / present of <see cref="Gpu.VulkanPresenter"/>. Frames are generated on top of it by
/// <see cref="FrameGeneration"/>; without that context the layer presents every rendered frame as it is. The first <see cref="Create"/> makes the FFX
/// context (it makes the swapchain); later ones (a resize, a vsync change) destroy the old swapchain and create the next through the context's own
/// replacements, with SDK 2.4 recreating the proxy in place. Four queues are handed over (game, async compute, present, image acquire), the first of the device's graphics
/// queue, the rest its <see cref="VulkanDevice.ExtraQueues"/>; their <c>submitFunc</c>s lock (the game queue on the device's
/// <see cref="VulkanDevice.QueueLock"/>, the others on locks of their own, since only the layer submits on them). Windows, Proton and Linux
/// (<c>libamd_fidelityfx_vk.so</c>, tools/scripts/build-ffx-linux.sh).
/// </summary>
public sealed unsafe class FfxSwapchain : IDisposable
{
    #region Interop structures

    /// <summary>
    /// The descriptor types (ffx_api_vk.h): the swapchain context's create, the interface picture's registration, and the replacement functions'
    /// query.
    /// </summary>
    const ulong CreateSwapchainType = 0x40001, RegisterUiType = 0x40002, QueryFunctionsType = 0x40005;

    /// <summary>
    /// The wait for queued presents, and SDK 2.4's API version descriptor of the swapchain context.
    /// </summary>
    const ulong WaitForPresentsType = 0x40007, SwapchainVersionType = 0x4000a;

    /// <summary>
    /// Our own configure type of the patched Linux library (tools/patches/fidelityfx-sdk-1.1.4-external-fg.patch): generation by another provider.
    /// </summary>
    const ulong ExternalGenerationType = 0x400ff;

    /// <summary>
    /// SDK 2.4.0's swapchain API version (<c>FFX_FRAMEGENERATION_SWAPCHAIN_VK_VERSION</c>, 4.0.0).
    /// </summary>
    const uint SwapchainApiVersion = 4 << 22;

    /// <summary>
    /// <c>VkQueueInfoFFXAPI</c>: one queue handed to the layer, its family and its submit function.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct QueueInfo
    {
        /// <summary>
        /// The queue (a VkQueue).
        /// </summary>
        public nint Queue;

        /// <summary>
        /// The queue's family.
        /// </summary>
        public uint FamilyIndex;

        /// <summary>
        /// The function the layer submits on the queue through (<see cref="SubmitGame"/> and the others).
        /// </summary>
        public nint SubmitFunc;
    }

    /// <summary>
    /// <c>ffxCreateContextDescFrameGenerationSwapChainVK</c>: the device, the swapchain to make and the four queues.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct CreateDesc
    {
        /// <summary>
        /// The descriptor's type (<see cref="CreateSwapchainType"/>).
        /// </summary>
        public FfxApi.Header Header;

        /// <summary>
        /// The physical device, the device, where the made swapchain is written (<see cref="_swapchainSlot"/>), and the allocation callbacks (0).
        /// </summary>
        public nint PhysicalDevice, Device, Swapchain, Allocator;

        /// <summary>
        /// The swapchain to make.
        /// </summary>
        public SwapchainCreateInfoKHR CreateInfo;

        /// <summary>
        /// The game, async compute, present and image acquire queues.
        /// </summary>
        public QueueInfo GameQueue, AsyncComputeQueue, PresentQueue, ImageAcquireQueue;
    }

    /// <summary>
    /// <c>ffxConfigureDescFrameGenerationSwapChainRegisterUiResourceVK</c>: the interface picture laid over every presented image.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct RegisterUiDesc
    {
        /// <summary>
        /// The descriptor's type (<see cref="RegisterUiType"/>).
        /// </summary>
        public FfxApi.Header Header;

        /// <summary>
        /// The interface picture (default: none).
        /// </summary>
        public FfxApi.Resource Ui;

        /// <summary>
        /// The flags: premultiplied alpha and the layer's own double buffering.
        /// </summary>
        public uint Flags;
    }

    /// <summary>
    /// <c>ffxQueryDescSwapchainReplacementFunctionsVK</c>: the context's replacements for the swapchain calls.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct FunctionsQuery
    {
        /// <summary>
        /// The descriptor's type (<see cref="QueryFunctionsType"/>).
        /// </summary>
        public FfxApi.Header Header;

        /// <summary>
        /// The replacements of <c>vkCreateSwapchainKHR</c>, <c>vkDestroySwapchainKHR</c>, <c>vkGetSwapchainImagesKHR</c>,
        /// <c>vkAcquireNextImageKHR</c> and <c>vkQueuePresentKHR</c>, and the HDR metadata and present count functions.
        /// </summary>
        public nint Create, Destroy, GetImages, Acquire, Present, SetHdrMetadata, GetLastPresentCount;
    }

    #endregion

    #region Queues

    /// <summary>
    /// Queues beyond the game's that this wants: present, image acquire and async compute. They come from the graphics family, else from a compute
    /// family (<see cref="VulkanDevice.ComputeQueues"/>; RADV's graphics family has one queue).
    /// </summary>
    public const int WantedExtraQueues = 3;

    /// <summary>
    /// The fewest extra queues it works with: present and image acquire. The async compute role is then left empty, which the layer allows: it
    /// takes the queue only for asynchronous work, which <see cref="FrameGeneration"/> never allows (it rejects any two roles on one queue).
    /// </summary>
    public const int MinimumExtraQueues = 2;

    /// <summary>
    /// A queue handed to the layer and its family.
    /// </summary>
    readonly record struct LayerQueue(Queue Queue, uint Family);

    /// <summary>
    /// The device of the layer that exists: <c>submitFunc</c> has no queue argument, so each role has a function of its own; one layer at a time per
    /// process.
    /// </summary>
    static VulkanDevice? s_submitDevice;

    /// <summary>
    /// The queues of the four roles: the device's graphics queue for the game, then its extra and compute queues for present (the first that can
    /// present), image acquire and async compute (none when there are only two).
    /// </summary>
    static LayerQueue s_gameQueue, s_computeQueue, s_presentQueue, s_acquireQueue;

    /// <summary>
    /// The locks of the queues only the layer submits on.
    /// </summary>
    static readonly object ComputeLock = new(), PresentLock = new(), AcquireLock = new();

    /// <summary>
    /// Guards <see cref="s_submitDevice"/>: one layer at a time.
    /// </summary>
    static readonly object LayerLock = new();

    /// <summary>
    /// The swapchain's submit functions the layer calls, one per role (the game, async compute, present and image acquire queues).
    /// </summary>
    [UnmanagedCallersOnly]
    static Result SubmitGame(uint count, SubmitInfo* submits, Fence fence) =>
        Submit(s_gameQueue, s_submitDevice!.QueueLock, count, submits, fence);

    /// <summary>
    /// Submits on the async compute queue, under its own lock.
    /// </summary>
    [UnmanagedCallersOnly]
    static Result SubmitCompute(uint count, SubmitInfo* submits, Fence fence) =>
        Submit(s_computeQueue, ComputeLock, count, submits, fence);

    /// <summary>
    /// Submits on the present queue, under its own lock.
    /// </summary>
    [UnmanagedCallersOnly]
    static Result SubmitPresent(uint count, SubmitInfo* submits, Fence fence) =>
        Submit(s_presentQueue, PresentLock, count, submits, fence);

    /// <summary>
    /// Submits on the image acquire queue, under its own lock.
    /// </summary>
    [UnmanagedCallersOnly]
    static Result SubmitAcquire(uint count, SubmitInfo* submits, Fence fence) =>
        Submit(s_acquireQueue, AcquireLock, count, submits, fence);

    /// <summary>
    /// Submits on <paramref name="queue"/> under <paramref name="gate"/>; an exception becomes <see cref="Result.ErrorDeviceLost"/>, since nothing
    /// may escape into the library.
    /// </summary>
    static Result Submit(LayerQueue queue, object gate, uint count, SubmitInfo* submits, Fence fence)
    {
        try
        {
            lock (gate)
            {
                return s_submitDevice!.Vk.QueueSubmit(queue.Queue, count, submits, fence);
            }
        }
        catch (Exception)
        {
            // nothing may escape into the library
            return Result.ErrorDeviceLost;
        }
    }

    /// <summary>
    /// A queue as the layer is handed it, with its family and submit function (an empty role: no queue, no function, the game's family).
    /// </summary>
    static QueueInfo Info(LayerQueue queue, nint submit) => queue.Queue.Handle == 0
        ? new QueueInfo { FamilyIndex = s_gameQueue.Family }
        : new QueueInfo { Queue = queue.Queue.Handle, FamilyIndex = queue.Family, SubmitFunc = submit };

    /// <summary>
    /// The queues the layer may take, in order of preference: the device's extra graphics queues from <paramref name="firstQueue"/> on (those
    /// before are Streamline's), then its compute queues.
    /// </summary>
    static List<LayerQueue> OfferedQueues(VulkanDevice device, int firstQueue)
    {
        var offered = new List<LayerQueue>();
        foreach (var q in device.ExtraQueues.AsSpan(Math.Min(firstQueue, device.ExtraQueues.Length))) offered.Add(new(q, device.GraphicsFamily));
        foreach (var q in device.ComputeQueues) offered.Add(new(q, (uint)device.ComputeFamily));
        return offered;
    }

    /// <summary>
    /// Takes the present queue out of <paramref name="offered"/>: the first whose family can present to the window's surface (the graphics family
    /// always can); false when none can.
    /// </summary>
    static bool TakePresentQueue(VulkanDevice device, List<LayerQueue> offered, out LayerQueue present)
    {
        int i = offered.FindIndex(q => CanPresent(device, q.Family));
        present = i >= 0 ? offered[i] : default;
        if (i < 0) return false;

        offered.RemoveAt(i);
        return true;
    }

    /// <summary>
    /// Whether queues of <paramref name="family"/> can present to the device's surface.
    /// </summary>
    static bool CanPresent(VulkanDevice device, uint family)
    {
        if (family == device.GraphicsFamily) return true;
        if (device.SurfaceExtension is null) return false;

        device.SurfaceExtension.GetPhysicalDeviceSurfaceSupport(device.PhysicalDevice, family, device.Surface, out var ok);
        return ok;
    }

    #endregion

    #region Swapchain

    /// <summary>
    /// The device the swapchain is made on.
    /// </summary>
    readonly VulkanDevice _device;

    /// <summary>
    /// <c>ffxCreateContext</c>.
    /// </summary>
    readonly delegate* unmanaged<nint*, void*, void*, uint> _createContext;

    /// <summary>
    /// <c>ffxDestroyContext</c>.
    /// </summary>
    readonly delegate* unmanaged<nint*, void*, uint> _destroyContext;

    /// <summary>
    /// <c>ffxQuery</c>.
    /// </summary>
    readonly delegate* unmanaged<nint*, void*, uint> _query;

    /// <summary>
    /// <c>ffxConfigure</c>.
    /// </summary>
    readonly delegate* unmanaged<nint*, void*, uint> _configure;

    /// <summary>
    /// <c>ffxDispatch</c> for waiting for queued presentations.
    /// </summary>
    readonly delegate* unmanaged<nint*, void*, uint> _dispatch;

    /// <summary>
    /// SDK 2.4 swapchain version descriptor, retained for the context lifetime.
    /// </summary>
    readonly FrameGeneration.VersionDesc* _version;

    /// <summary>
    /// The swapchain's real presentation count function.
    /// </summary>
    delegate* unmanaged<SwapchainKHR, ulong> _getLastPresentCount;

    /// <summary>
    /// The swapchain's replacement <c>vkSetHdrMetadataEXT</c> (null when VK_EXT_hdr_metadata is not enabled on the device).
    /// </summary>
    delegate* unmanaged<Device, uint, SwapchainKHR*, HdrMetadataEXT*, void> _setHdrMetadata;

    /// <summary>
    /// The swapchain handle and luminance values last sent via <see cref="_setHdrMetadata"/>, to avoid redundant calls.
    /// </summary>
    (ulong Swapchain, float PeakNits, float PaperNits) _sentHdrMetadata;

    /// <summary>
    /// The create descriptor: it and the swapchain handle it points to stay valid as long as the context (ffx_api.h).
    /// </summary>
    readonly CreateDesc* _desc;

    /// <summary>
    /// Where the context writes the swapchain it made.
    /// </summary>
    readonly SwapchainKHR* _swapchainSlot;

    /// <summary>
    /// The swapchain context (0: none yet).
    /// </summary>
    nint _context;

    /// <summary>
    /// Whether the layer was disposed.
    /// </summary>
    bool _disposed;

    /// <summary>
    /// The context's <c>vkCreateSwapchainKHR</c>.
    /// </summary>
    delegate* unmanaged<Device, SwapchainCreateInfoKHR*, AllocationCallbacks*, SwapchainKHR*, nint, Result> _replaceCreate;

    /// <summary>
    /// The context's <c>vkDestroySwapchainKHR</c>.
    /// </summary>
    delegate* unmanaged<Device, SwapchainKHR, AllocationCallbacks*, nint, void> _replaceDestroy;

    /// <summary>
    /// The context's <c>vkGetSwapchainImagesKHR</c>.
    /// </summary>
    delegate* unmanaged<Device, SwapchainKHR, uint*, Image*, Result> _getImages;

    /// <summary>
    /// The context's <c>vkAcquireNextImageKHR</c>.
    /// </summary>
    delegate* unmanaged<Device, SwapchainKHR, ulong, Semaphore, Fence, uint*, Result> _acquire;

    /// <summary>
    /// The context's <c>vkQueuePresentKHR</c>.
    /// </summary>
    delegate* unmanaged<Queue, PresentInfoKHR*, Result> _present;

    /// <summary>
    /// Raised at the start of <see cref="Dispose"/>, while the swapchain still exists: a frame-generation context on it is destroyed then, first, as
    /// the FFX API requires.
    /// </summary>
    internal event Action? Disposing;

    /// <summary>
    /// The swapchain the layer made last (changes on a resize or a vsync change); what the frame-generation context is configured with.
    /// </summary>
    public SwapchainKHR Swapchain { get; private set; }

    /// <summary>
    /// The swapchain's colour format as FfxApiSurfaceFormat (B8G8R8A8, R8G8B8A8, or R10G10B10A2 UNORM).
    /// </summary>
    public uint SurfaceFormat { get; private set; }

    /// <summary>
    /// Whether the swapchain uses HDR10 PQ (<see cref="ColorSpaceKHR.SpaceHdr10ST2084Ext"/>).
    /// </summary>
    public bool IsHdr { get; private set; }

    /// <summary>
    /// One line on the queues handed over, for the log.
    /// </summary>
    public string QueueLayout
    {
        get
        {
            string async = s_computeQueue.Queue.Handle == 0 ? "none" : Describe(s_computeQueue);
            string roles = $"game = {Describe(s_gameQueue)}, present = {Describe(s_presentQueue)}, image acquire = {Describe(s_acquireQueue)}";
            return $"{roles}, async compute = {async}";
        }
    }

    /// <summary>
    /// A queue for <see cref="QueueLayout"/>: its family and its index there.
    /// </summary>
    string Describe(LayerQueue queue)
    {
        if (queue.Queue.Handle == _device.GraphicsQueue.Handle) return $"family {queue.Family} queue 0";

        int extra = Array.IndexOf(_device.ExtraQueues, queue.Queue);
        int index = extra >= 0 ? extra + 1 : Array.IndexOf(_device.ComputeQueues, queue.Queue);
        return $"family {queue.Family} queue {index}";
    }

    /// <summary>
    /// True when the library exists and loads (<c>MEITOU_FFX_PATH</c> or next to the executable, as for FSR upscaling), else false with the reason.
    /// </summary>
    public static bool LibraryLoads(out nint library, out string? reason)
    {
        if (!FfxApi.TryLoad(FfxApi.Sdk1LibraryName, out library, out _, out reason)) return false;

        return FfxApi.HasFrameGenerationExports(library, out reason);
    }

    /// <summary>
    /// Whether this layer hosts an SDK 2.4 ML generation context.
    /// </summary>
    internal bool MachineLearning { get; }

    /// <summary>
    /// SDK 2.4's swapchain is available through the Windows loader.
    /// </summary>
    bool Sdk2 => MachineLearning && OperatingSystem.IsWindows();

    /// <summary>
    /// The layer for <paramref name="device"/>, its queues the device's extra ones from <paramref name="firstQueue"/> on (those before are
    /// Streamline's), or null with the reason (library missing, too few queues).
    /// </summary>
    public static FfxSwapchain? TryCreate(VulkanDevice device, int firstQueue, out string? reason)
    {
        return TryCreate(device, firstQueue, false, out reason);
    }

    /// <summary>
    /// Selects the replacement swapchain library and reserves its queues.
    /// </summary>
    internal static FfxSwapchain? TryCreate(VulkanDevice device, int firstQueue, bool ml, out string? reason)
    {
        nint library;
        if (ml && OperatingSystem.IsWindows())
        {
            if (!FfxApi.TryLoad(FfxApi.Fsr4LibraryName, out library, out _, out reason) || !FfxApi.HasFrameGenerationExports(library, out reason))
                return null;
        }
        else
        {
            if (!LibraryLoads(out library, out reason)) return null;
            if (ml && !NativeLibrary.TryGetExport(library, "meitouSupportsExternalFrameGeneration", out _))
            {
                reason = "the Linux FFX swapchain library needs the external frame-generation patch";
                return null;
            }
        }

        var offered = OfferedQueues(device, firstQueue);
        if (offered.Count < MinimumExtraQueues)
        {
            reason = $"the graphics and compute queue families leave {offered.Count} queues for the layer, it needs {MinimumExtraQueues}";
            return null;
        }

        if (!TakePresentQueue(device, offered, out var present))
        {
            reason = "none of the queues left for the layer can present to the window";
            return null;
        }

        lock (LayerLock)
        {
            if (s_submitDevice is not null)
            {
                reason = "a swapchain layer already exists";
                return null;
            }

            s_submitDevice = device;
        }

        s_gameQueue = new(device.GraphicsQueue, device.GraphicsFamily);
        s_presentQueue = present;
        s_acquireQueue = offered[0];
        s_computeQueue = offered.Count > 1 ? offered[1] : default;
        return new FfxSwapchain(device, library, ml);
    }

    /// <summary>
    /// Registers (or, with a null <paramref name="ui"/>, removes) the interface picture the layer lays over every presented image, rendered and
    /// generated: premultiplied alpha, copied by the layer at the present into a buffer of its own (so the next frame may overwrite it). The layer
    /// forgets it at each present, so this is called every frame. The image must be top-down like the presented one and have TransferSrc usage.
    /// </summary>
    internal bool RegisterUi(FfxApi.Resource? ui)
    {
        if (_context == 0) return false;

        const uint premulAlpha = 1 << 0, internalDoubleBuffering = 1 << 1;
        var d = new RegisterUiDesc
        {
            Header = new FfxApi.Header { Type = RegisterUiType },
            Ui = ui ?? default,
            Flags = ui is null ? 0 : premulAlpha | internalDoubleBuffering,
        };
        nint c = _context;
        return _configure(&c, &d) == 0;
    }

    /// <summary>
    /// Configures the Linux replacement swapchain for generation by an external provider.
    /// </summary>
    internal bool ConfigureExternal(FrameGeneration.ConfigureDesc desc, bool enabled)
    {
        if (_context == 0) return false;

        desc.Header.Type = ExternalGenerationType;
        desc.FrameGenerationEnabled = (byte)(enabled ? 1 : 0);
        desc.Flags = 0;
        nint c = _context;
        return _configure(&c, &desc) == 0;
    }

    /// <summary>
    /// Makes the swapchain described by <paramref name="info"/>. The first call makes the FFX context, subsequent calls recreate through the
    /// SDK's replacement entry point. False with <paramref name="why"/> on failure, after which the layer must be disposed.
    /// </summary>
    public bool Create(SwapchainCreateInfoKHR info, SwapchainKHR old, out SwapchainKHR swapchain, out string? why)
    {
        info.OldSwapchain = default;
        IsHdr = info.ImageColorSpace == ColorSpaceKHR.SpaceHdr10ST2084Ext;
        SurfaceFormat = info.ImageFormat switch
        {
            Format.A2B10G10R10UnormPack32 or Format.A2R10G10B10UnormPack32 => FfxApi.FormatR10G10B10A2Unorm,
            Format.R8G8B8A8Unorm => FfxApi.FormatR8G8B8A8Unorm,
            _ => FfxApi.FormatB8G8R8A8Unorm,
        };
        _sentHdrMetadata = default;
        bool ok = _context == 0 ? CreateInitial(info, old, out why) : Recreate(info, old, out why);
        swapchain = ok ? Swapchain : default;
        return ok;
    }

    /// <summary>
    /// Creates the layer's context and the first replacement swapchain, then binds its replacement entry points.
    /// </summary>
    bool CreateInitial(SwapchainCreateInfoKHR info, SwapchainKHR old, out string? why)
    {
        *_swapchainSlot = old;
        *_desc = new CreateDesc
        {
            Header = new FfxApi.Header { Type = CreateSwapchainType },
            PhysicalDevice = _device.PhysicalDevice.Handle,
            Device = _device.Device.Handle,
            Swapchain = (nint)_swapchainSlot,
            CreateInfo = info,
            GameQueue = Info(s_gameQueue, (nint)(delegate* unmanaged<uint, SubmitInfo*, Fence, Result>)&SubmitGame),
            AsyncComputeQueue = Info(s_computeQueue, (nint)(delegate* unmanaged<uint, SubmitInfo*, Fence, Result>)&SubmitCompute),
            PresentQueue = Info(s_presentQueue, (nint)(delegate* unmanaged<uint, SubmitInfo*, Fence, Result>)&SubmitPresent),
            ImageAcquireQueue = Info(s_acquireQueue, (nint)(delegate* unmanaged<uint, SubmitInfo*, Fence, Result>)&SubmitAcquire),
        };
        *_version = new FrameGeneration.VersionDesc
        {
            Header = new FfxApi.Header { Type = SwapchainVersionType },
            Version = SwapchainApiVersion,
        };
        if (Sdk2) _desc->Header.Next = (nint)_version;

        nint created = 0;
        uint rc = _createContext(&created, _desc, null);
        if (rc != 0)
        {
            why = $"ffxCreateContext (swapchain) returned {rc}";
            return false;
        }

        _context = created;
        Swapchain = *_swapchainSlot;
        if (!QueryReplacementFunctions(out why)) return false;
        if (Swapchain.Handle != 0) return true;

        why = "the context made no swapchain";
        return false;
    }

    /// <summary>
    /// Queries all swapchain entry points from the chosen SDK's context.
    /// </summary>
    bool QueryReplacementFunctions(out string? why)
    {
        var q = new FunctionsQuery { Header = new FfxApi.Header { Type = QueryFunctionsType } };
        nint c = _context;
        uint rc = _query(&c, &q);
        _replaceDestroy = (delegate* unmanaged<Device, SwapchainKHR, AllocationCallbacks*, nint, void>)q.Destroy;
        if (rc != 0 || q.Create == 0 || q.Destroy == 0 || q.GetImages == 0 || q.Acquire == 0 || q.Present == 0)
        {
            why = $"ffxQuery (replacement functions) returned {rc}";
            return false;
        }

        _replaceCreate = (delegate* unmanaged<Device, SwapchainCreateInfoKHR*, AllocationCallbacks*, SwapchainKHR*, nint, Result>)q.Create;
        _getImages = (delegate* unmanaged<Device, SwapchainKHR, uint*, Image*, Result>)q.GetImages;
        _acquire = (delegate* unmanaged<Device, SwapchainKHR, ulong, Semaphore, Fence, uint*, Result>)q.Acquire;
        _present = (delegate* unmanaged<Queue, PresentInfoKHR*, Result>)q.Present;
        _setHdrMetadata = (delegate* unmanaged<Device, uint, SwapchainKHR*, HdrMetadataEXT*, void>)q.SetHdrMetadata;
        _getLastPresentCount = (delegate* unmanaged<SwapchainKHR, ulong>)q.GetLastPresentCount;
        if (Sdk2)
        {
            var version = new FfxApi.ProviderVersionDesc { Header = new FfxApi.Header { Type = FfxApi.ProviderVersionType } };
            if (_query(&c, &version) == 0 && version.VersionName != null)
                Console.WriteLine($"frame generation  SDK 2.4 swapchain provider {Marshal.PtrToStringUTF8((nint)version.VersionName)}");
        }

        why = null;
        return true;
    }

    /// <summary>
    /// SDK 1.1.4 recreates through its context; SDK 2.4 recreates the proxy in place, using the swapchain handle as pContext.
    /// </summary>
    bool Recreate(SwapchainCreateInfoKHR info, SwapchainKHR old, out string? why)
    {
        if (!Sdk2 && old.Handle != 0) _replaceDestroy(_device.Device, old, null, _context);

        var created = default(SwapchainKHR);
        var rc = _replaceCreate(_device.Device, &info, null, &created, Sdk2 ? (nint)old.Handle : _context);
        if (rc != Result.Success)
        {
            why = $"the replacement vkCreateSwapchainKHR returned {rc}";
            return false;
        }

        Swapchain = created;
        why = null;
        return true;
    }

    /// <summary>
    /// The swapchain's images, through the context's <c>vkGetSwapchainImagesKHR</c>.
    /// </summary>
    public Result GetImages(Device d, SwapchainKHR swapchain, uint* count, Image* images) => _getImages(d, swapchain, count, images);

    /// <summary>
    /// Acquires the next image, through the context's <c>vkAcquireNextImageKHR</c>.
    /// </summary>
    public Result Acquire(Device d, SwapchainKHR swapchain, ulong timeout, Semaphore semaphore, Fence fence, uint* index) =>
        _acquire(d, swapchain, timeout, semaphore, fence, index);

    /// <summary>
    /// Presents, through the context's <c>vkQueuePresentKHR</c> (where frames are generated).
    /// </summary>
    public Result Present(Queue queue, PresentInfoKHR* info) => _present(queue, info);

    /// <summary>
    /// The total number of real and interpolated images presented by the layer.
    /// </summary>
    internal ulong? PresentedCount => _getLastPresentCount != null && Swapchain.Handle != 0 ? _getLastPresentCount(Swapchain) : null;

    /// <summary>
    /// Updates the layer's HDR10 mastering metadata (BT.2020 primaries and luminance bounds) when the swapchain or brightness settings change.
    /// </summary>
    internal void SetHdrMetadata(float peakNits, float paperNits)
    {
        if (!IsHdr || _setHdrMetadata == null || Swapchain.Handle == 0) return;

        var key = (Swapchain.Handle, peakNits, paperNits);
        if (_sentHdrMetadata == key) return;

        var sc = Swapchain;
        var metadata = new HdrMetadataEXT
        {
            SType = StructureType.HdrMetadataExt,
            DisplayPrimaryRed = new XYColorEXT(0.708f, 0.292f),
            DisplayPrimaryGreen = new XYColorEXT(0.170f, 0.797f),
            DisplayPrimaryBlue = new XYColorEXT(0.131f, 0.046f),
            WhitePoint = new XYColorEXT(0.3127f, 0.3290f),
            MaxLuminance = peakNits,
            MinLuminance = 0.001f,
            MaxContentLightLevel = peakNits,
            MaxFrameAverageLightLevel = paperNits,
        };
        _setHdrMetadata(_device.Device, 1, &sc, &metadata);
        _sentHdrMetadata = key;
    }

    /// <summary>
    /// Drains the layer's outstanding presentation work before destroying a generator.
    /// </summary>
    internal void WaitForPresents()
    {
        if (_context == 0 || Swapchain.Handle == 0) return;

        var desc = new FfxApi.Header { Type = WaitForPresentsType };
        nint context = _context;
        _dispatch(&context, &desc);
    }

    /// <summary>
    /// Destroys the context after the device is idle. SDK 2.4 also destroys the proxy through its replacement destroy function.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;

        _disposed = true;
        Disposing?.Invoke();
        Disposing = null;
        if (_context != 0)
        {
            nint c = _context;
            _destroyContext(&c, null);
            if (Sdk2 && Swapchain.Handle != 0 && _replaceDestroy != null)
                _replaceDestroy(_device.Device, Swapchain, null, (nint)Swapchain.Handle);
            _context = 0;
        }

        lock (LayerLock)
        {
            if (s_submitDevice == _device) s_submitDevice = null;
        }

        NativeMemory.Free(_desc);
        NativeMemory.Free(_swapchainSlot);
        NativeMemory.Free(_version);
    }

    /// <summary>
    /// Binds the library's functions and allocates the descriptor and the swapchain slot that live with the context.
    /// </summary>
    FfxSwapchain(VulkanDevice device, nint library, bool ml)
    {
        MachineLearning = ml;
        this._device = device;
        _createContext = (delegate* unmanaged<nint*, void*, void*, uint>)NativeLibrary.GetExport(library, "ffxCreateContext");
        _destroyContext = (delegate* unmanaged<nint*, void*, uint>)NativeLibrary.GetExport(library, "ffxDestroyContext");
        _query = (delegate* unmanaged<nint*, void*, uint>)NativeLibrary.GetExport(library, "ffxQuery");
        _configure = (delegate* unmanaged<nint*, void*, uint>)NativeLibrary.GetExport(library, "ffxConfigure");
        _dispatch = (delegate* unmanaged<nint*, void*, uint>)NativeLibrary.GetExport(library, "ffxDispatch");
        _version = (FrameGeneration.VersionDesc*)NativeMemory.AllocZeroed((nuint)sizeof(FrameGeneration.VersionDesc));
        _desc = (CreateDesc*)NativeMemory.AllocZeroed((nuint)sizeof(CreateDesc));
        _swapchainSlot = (SwapchainKHR*)NativeMemory.AllocZeroed((nuint)sizeof(SwapchainKHR));
    }

    #endregion
}
