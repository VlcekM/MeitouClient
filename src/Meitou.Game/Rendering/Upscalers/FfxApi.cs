using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;
using Silk.NET.Vulkan;

namespace Meitou.Game.Rendering.Upscalers;

/// <summary>
/// The ffx_api layouts, constants and library lookup that FSR 3.1, FSR 4 and frame generation share (FidelityFX SDK 1.1.x and FSR SDK 2.4.0
/// <c>ffx_api.h</c>, <c>ffx_api_types.h</c>, <c>ffx_api_vk.h</c>, <c>ffx_upscale.h</c>, MIT; our own code). The upscale create and dispatch
/// descriptors are the same in both SDKs.
/// </summary>
internal static unsafe class FfxApi
{
    #region Shared layouts

    /// <summary>
    /// <c>ffxApiHeader</c>: every ffx_api descriptor starts with its type and the next descriptor in its chain.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Header
    {
        /// <summary>
        /// The descriptor's type (a <c>FFX_API_*_DESC_TYPE_*</c> value).
        /// </summary>
        public ulong Type;

        /// <summary>
        /// The next descriptor in the chain (0: none).
        /// </summary>
        public nint Next;
    }

    /// <summary>
    /// <c>FfxApiDimensions2D</c>: a size in pixels.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Dimensions
    {
        /// <summary>
        /// The width and height.
        /// </summary>
        public uint Width, Height;
    }

    /// <summary>
    /// <c>FfxApiFloatCoords2D</c>: a pair of floats.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Coords
    {
        /// <summary>
        /// The two values.
        /// </summary>
        public float X, Y;
    }

    /// <summary>
    /// <c>FfxApiRect2D</c>: a rectangle in pixels.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        /// <summary>
        /// The left and top corner and the size.
        /// </summary>
        public int Left, Top, Width, Height;
    }

    /// <summary>
    /// <c>FfxApiResourceDescription</c>: what an image is.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ResourceDescription
    {
        /// <summary>
        /// The resource type, its format (FfxApiSurfaceFormat), size, depth, mip count, flags and usage.
        /// </summary>
        public uint Type, Format, Width, Height, Depth, MipCount, Flags, Usage;
    }

    /// <summary>
    /// <c>FfxApiResource</c>: a native image with its description and state.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Resource
    {
        /// <summary>
        /// The native image (a VkImage).
        /// </summary>
        public nint Handle;

        /// <summary>
        /// What the image is.
        /// </summary>
        public ResourceDescription Description;

        /// <summary>
        /// The image's state (<see cref="StateCommon"/> or <see cref="StateUnorderedAccess"/>).
        /// </summary>
        public uint State;
    }

    /// <summary>
    /// Resource states, usage and type: <c>COMMON</c>, <c>UNORDERED_ACCESS</c> (both GENERAL to the Vulkan backend), the UAV usage and a 2D texture.
    /// </summary>
    internal const uint StateCommon = 1, StateUnorderedAccess = 2, UsageUav = 2, TypeTexture2D = 2;

    /// <summary>
    /// FfxApiSurfaceFormat values (ffx_api_types.h; the swapchain's colour formats and the engine's).
    /// </summary>
    internal const uint FormatR8G8B8A8Unorm = 10, FormatB8G8R8A8Unorm = 14, FormatR10G10B10A2Unorm = 17;

    /// <summary>
    /// The FfxApiSurfaceFormat of an engine format (0, unknown, for one not listed).
    /// </summary>
    internal static uint SurfaceFormat(InternalFormat f) => f switch
    {
        InternalFormat.Rgba16F => 4,
        InternalFormat.Rgba32F => 3,
        InternalFormat.Rg16F => 18,
        InternalFormat.R32F => 28,
        InternalFormat.Rgba8 => FormatR8G8B8A8Unorm,
        InternalFormat.Rgb10A2 => FormatR10G10B10A2Unorm,
        InternalFormat.R8 => 25,
        InternalFormat.R11FG11FB10F => 16,
        _ => 0,
    };

    /// <summary>
    /// An engine texture as an FFX input: its image, in GENERAL (declared COMMON, which the backend reads as GENERAL and returns it to).
    /// </summary>
    internal static Resource Input(GpuContext ctx, GpuTexture texture) => ResourceOf(ctx, texture, 0, StateCommon);

    /// <summary>
    /// An engine texture as an FFX output: its image with UAV usage, in GENERAL (declared UNORDERED_ACCESS, which the backend reads as GENERAL).
    /// </summary>
    internal static Resource Output(GpuContext ctx, GpuTexture texture) => ResourceOf(ctx, texture, UsageUav, StateUnorderedAccess);

    /// <summary>
    /// <paramref name="texture"/>'s image with its description, <paramref name="usage"/> and <paramref name="state"/>.
    /// </summary>
    static Resource ResourceOf(GpuContext ctx, GpuTexture texture, uint usage, uint state)
    {
        var d = texture.Desc;
        return new Resource
        {
            Handle = (nint)ctx.Device.NativeImage(texture).Handle,
            Description = new ResourceDescription
            {
                Type = TypeTexture2D,
                Format = SurfaceFormat(d.Format),
                Width = (uint)d.Width,
                Height = (uint)d.Height,
                Depth = 1,
                MipCount = 1,
                Usage = usage,
            },
            State = state,
        };
    }

    #endregion

    #region Library

    /// <summary>
    /// The FidelityFX SDK 1.1.x library (FSR 3.1 upscaling and frame generation) on this platform.
    /// </summary>
    internal static readonly string Sdk1LibraryName =
        OperatingSystem.IsMacOS() ? "libamd_fidelityfx_vk.dylib" : OperatingSystem.IsLinux() ? "libamd_fidelityfx_vk.so" : "amd_fidelityfx_vk.dll";

    /// <summary>
    /// The FSR 4 library on this platform, which the player supplies: AMD's signed loader (FSR SDK 2.4.0, which loads
    /// <c>amd_fidelityfx_upscaler_vk.dll</c> from the executable's folder when one is there, else from its own; docs/render-post.md "FSR 4") on
    /// Windows, a library with the same API on Linux.
    /// </summary>
    internal static readonly string Fsr4LibraryName = OperatingSystem.IsWindows() ? "amd_fidelityfx_loader_vk.dll" : "libamd_fidelityfx_upscaler_vk.so";

    /// <summary>
    /// The SDK 2.4 loader on Windows or the independent FSR 4 frame-generation provider on Linux.
    /// </summary>
    internal static readonly string Fsr4FrameGenerationLibraryName = OperatingSystem.IsWindows()
        ? Fsr4LibraryName : "amd_fidelityfx_framegeneration_vk.so";

    /// <summary>
    /// Whether the ML frame-generation provider was installed at device creation.
    /// </summary>
    internal static bool Fsr4FrameGenerationLibraryThere { get; } = Candidates(Fsr4FrameGenerationLibraryName).Any(File.Exists);

    /// <summary>
    /// Whether the FSR 4 upscaler library was present when the game started. Its device features, shared with ML generation where applicable,
    /// must be enabled at device creation.
    /// </summary>
    internal static bool Fsr4LibraryThere { get; } = Candidates(Fsr4LibraryName).Any(File.Exists);

    /// <summary>
    /// The Vulkan loader the process is bound to (FFX calls <c>vkGetDeviceProcAddr</c> through it).
    /// </summary>
    internal static string VulkanLoaderName =>
        OperatingSystem.IsMacOS() ? "libvulkan.1.dylib" : OperatingSystem.IsLinux() ? "libvulkan.so.1" : "vulkan-1.dll";

    /// <summary>
    /// Where a FidelityFX library named <paramref name="name"/> (<see cref="Sdk1LibraryName"/> or <see cref="Fsr4LibraryName"/>) is looked for:
    /// under <c>MEITOU_FFX_PATH</c> (<see cref="UnderFfxPath"/>), then next to the executable.
    /// </summary>
    internal static IEnumerable<string> Candidates(string name)
    {
        if (Environment.GetEnvironmentVariable("MEITOU_FFX_PATH") is { Length: > 0 } env) yield return UnderFfxPath(env, name);

        yield return Path.Combine(AppContext.BaseDirectory, name);
    }

    /// <summary>
    /// The library named <paramref name="name"/> under a <c>MEITOU_FFX_PATH</c> of <paramref name="env"/>: a folder holds it under its name; a
    /// file identifies the SDK 2.4 loader or one of the Linux providers by name; other filenames designate SDK 1.1.4.
    /// The remaining libraries are looked for beside that file.
    /// </summary>
    internal static string UnderFfxPath(string env, string name)
    {
        if (Directory.Exists(env)) return Path.Combine(env, name);

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string fileName = Path.GetFileName(env);
        if (OperatingSystem.IsWindows() && (string.Equals(fileName, "amd_fidelityfx_framegeneration_vk.dll", comparison)
            || string.Equals(fileName, "amd_fidelityfx_upscaler_vk.dll", comparison)))
            return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(env)) ?? "", name);

        string libraryName = string.Equals(fileName, Fsr4LibraryName, comparison) ? Fsr4LibraryName
            : string.Equals(fileName, Fsr4FrameGenerationLibraryName, comparison) ? Fsr4FrameGenerationLibraryName
            : Sdk1LibraryName;
        if (string.Equals(name, libraryName, comparison)) return env;

        return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(env)) ?? "", name);
    }

    /// <summary>
    /// The first of <see cref="Candidates"/> for <paramref name="name"/> that exists, loaded; false with the reason when none exists or it does not
    /// load. The library stays loaded for the process: unloading it under a live device is not worth the risk.
    /// </summary>
    internal static bool TryLoad(string name, out nint library, out string path, out string? reason)
    {
        library = 0;
        path = "";
        foreach (var candidate in Candidates(name))
        {
            if (!File.Exists(candidate)) continue;

            path = candidate;
            reason = NativeLibrary.TryLoad(candidate, out library) ? null : $"{candidate} does not load";
            return reason is null;
        }

        reason = $"{name} not found (set MEITOU_FFX_PATH or put it next to the executable)";
        return false;
    }

    /// <summary>
    /// Checks the complete API required by the replacement swapchain and frame generators.
    /// </summary>
    internal static bool HasFrameGenerationExports(nint library, out string? reason)
    {
        foreach (string name in new[] { "ffxCreateContext", "ffxDestroyContext", "ffxConfigure", "ffxQuery", "ffxDispatch" })
        {
            if (NativeLibrary.TryGetExport(library, name, out _)) continue;

            reason = $"the FFX library lacks {name}";
            return false;
        }

        reason = null;
        return true;
    }

    /// <summary>
    /// A null-terminated <c>wchar_t</c> string of the library (UTF-16 on Windows, UTF-32 on Linux and macOS).
    /// </summary>
    internal static string WideString(char* s)
    {
        if (OperatingSystem.IsWindows()) return new string(s);

        var sb = new System.Text.StringBuilder();
        for (int* p = (int*)s; *p != 0; p++)
        {
            int code = *p is >= 0 and <= 0x10FFFF and not (>= 0xD800 and <= 0xDFFF) ? *p : 0xFFFD;
            sb.Append(char.ConvertFromUtf32(code));
        }

        return sb.ToString();
    }

    #endregion

    #region Vulkan backend

    /// <summary>
    /// The Vulkan backend's create descriptor types: SDK 1.1.x's <c>0x3</c> (deprecated in SDK 2.x, still read by its FSR 3.1 path) and
    /// SDK 2.x's <c>FFX_API_CREATE_CONTEXT_DESC_TYPE_BACKEND_VK</c>.
    /// </summary>
    internal const ulong BackendVkDeprecatedType = 0x00000003, BackendVkType = 0x01000003;

    /// <summary>
    /// <c>VkDeviceContext</c>: the device, the physical device and the loader's <c>vkGetDeviceProcAddr</c>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct DeviceContext
    {
        /// <summary>
        /// The device, the physical device and the loader's <c>vkGetDeviceProcAddr</c>.
        /// </summary>
        public nint Device, PhysicalDevice, DeviceProcAddr;
    }

    /// <summary>
    /// <c>ffxCreateBackendVKDesc</c> (and SDK 1.1.x's, laid out the same): the Vulkan device a context runs on.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct BackendVkDesc
    {
        /// <summary>
        /// The descriptor's type (<see cref="BackendVkType"/> or <see cref="BackendVkDeprecatedType"/>).
        /// </summary>
        public Header Header;

        /// <summary>
        /// The device.
        /// </summary>
        public DeviceContext Device;
    }

    /// <summary>
    /// <paramref name="device"/> as FFX takes it; FFX calls <c>vkGetDeviceProcAddr</c> through the loader the process is already bound to, but
    /// <c>vkAllocateMemory</c> comes back wrapped (the guard below).
    /// </summary>
    internal static DeviceContext DeviceContextOf(VulkanDevice device) => new()
    {
        Device = device.Device.Handle,
        PhysicalDevice = device.PhysicalDevice.Handle,
        DeviceProcAddr = GuardedDeviceProcAddr(device),
    };

    /// <summary>
    /// The backend descriptor of <paramref name="type"/> for <paramref name="device"/>.
    /// </summary>
    internal static BackendVkDesc BackendVk(VulkanDevice device, ulong type) => new()
    {
        Header = new Header { Type = type },
        Device = DeviceContextOf(device),
    };

    #endregion

    #region Protected memory guard

    /// <summary>
    /// <c>VK_MEMORY_PROPERTY_PROTECTED_BIT</c>: memory only protected command buffers can read; an ordinary one reads garbage from it.
    /// </summary>
    const uint ProtectedBit = 0x20;

    /// <summary>
    /// The loader's <c>vkGetDeviceProcAddr</c>; resolved once, when the first FFX context is made.
    /// </summary>
    static delegate* unmanaged[Cdecl]<nint, byte*, nint> s_loaderGetProcAddr;

    /// <summary>
    /// The real <c>vkAllocateMemory</c> the wrapper calls; resolved with the loader's above.
    /// </summary>
    static delegate* unmanaged[Cdecl]<nint, nint, nint, nint, uint> s_allocateMemory;

    /// <summary>
    /// Every memory type's property flags and heap index, indexed by type; null until the first FFX context queries them.
    /// </summary>
    static (uint Properties, uint Heap)[]? s_memoryTypes;

    /// <summary>
    /// Our <c>vkGetDeviceProcAddr</c> for FFX: the loader's, but <c>vkAllocateMemory</c> comes back wrapped. FFX resolves every device function
    /// through this pointer (ffx_api_vk.h's <c>VkDeviceContext</c>), so the wrapper sees every allocation FSR or frame generation makes. RADV
    /// lists device-local protected memory types after the plain ones on some APUs (Radeon 780M / PHOENIX: types 7-10), and FFX keeps the last
    /// match when it picks one, so FSR 3.1's device-local resources landed there: reading protected memory from an ordinary command buffer is
    /// garbage, and the scene was full-screen noise (docs/render-post.md "FSR 4").
    /// </summary>
    static nint GuardedDeviceProcAddr(VulkanDevice device)
    {
        if (s_loaderGetProcAddr == null)
            s_loaderGetProcAddr = (delegate* unmanaged[Cdecl]<nint, byte*, nint>)NativeLibrary.GetExport(NativeLibrary.Load(VulkanLoaderName), "vkGetDeviceProcAddr");

        byte* name = stackalloc byte[17];
        for (int i = 0; i < 16; i++) name[i] = "vkAllocateMemory"u8[i];
        name[16] = 0;
        s_allocateMemory = (delegate* unmanaged[Cdecl]<nint, nint, nint, nint, uint>)s_loaderGetProcAddr(device.Device.Handle, name);

        if (s_memoryTypes == null)
        {
            var props = new PhysicalDeviceMemoryProperties2 { SType = StructureType.PhysicalDeviceMemoryProperties2 };
            device.Vk.GetPhysicalDeviceMemoryProperties2(device.PhysicalDevice, &props);
            var types = new (uint Properties, uint Heap)[props.MemoryProperties.MemoryTypeCount];
            for (int i = 0; i < types.Length; i++)
                types[i] = ((uint)props.MemoryProperties.MemoryTypes[i].PropertyFlags, props.MemoryProperties.MemoryTypes[i].HeapIndex);
            s_memoryTypes = types;
        }

        return (nint)(delegate* unmanaged[Cdecl]<nint, byte*, nint>)&GetDeviceProcAddr;
    }

    /// <summary>
    /// The guarded <c>vkGetDeviceProcAddr</c>: every name goes to the loader's, except <c>vkAllocateMemory</c>, which comes back wrapped.
    /// </summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static nint GetDeviceProcAddr(nint device, byte* name) =>
        IsAllocateMemory(name) ? (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, nint, uint>)&AllocateMemory : s_loaderGetProcAddr(device, name);

    /// <summary>
    /// Whether <paramref name="name"/> is exactly <c>"vkAllocateMemory"</c>; stops at the first differing byte, never reads past it.
    /// </summary>
    static bool IsAllocateMemory(byte* name)
    {
        int i = 0;
        while (i < 16 && name[i] == "vkAllocateMemory"u8[i]) i++;
        return i == 16 && name[16] == 0;
    }

    /// <summary>
    /// <c>VkAllocateMemoryInfo</c>: the structure type, the chain's next pointer, the size, and the memory type index the caller picked.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct AllocateMemoryInfo
    {
        /// <summary>
        /// The structure type (<c>VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO</c>); the layout needs it ahead of the next pointer.
        /// </summary>
        public uint SType;

        /// <summary>
        /// The next descriptor in the chain (0: none).
        /// </summary>
        public nint Next;

        /// <summary>
        /// The allocation's size in bytes.
        /// </summary>
        public ulong Size;

        /// <summary>
        /// The memory type index the caller picked.
        /// </summary>
        public uint MemoryTypeIndex;
    }

    /// <summary>
    /// The wrapped <c>vkAllocateMemory</c>: a protected memory type becomes a plain one of the same heap, every other allocation passes through.
    /// </summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static uint AllocateMemory(nint device, nint info, nint callbacks, nint memory)
    {
        var alloc = (AllocateMemoryInfo*)info;
        if (s_memoryTypes != null && alloc->MemoryTypeIndex < (uint)s_memoryTypes.Length)
        {
            var (properties, heap) = s_memoryTypes[alloc->MemoryTypeIndex];
            if ((properties & ProtectedBit) != 0) alloc->MemoryTypeIndex = PlainTypeOf(s_memoryTypes, properties, heap, alloc->MemoryTypeIndex);
        }

        return s_allocateMemory(device, info, callbacks, memory);
    }

    /// <summary>
    /// A non-protected type of <paramref name="heap"/> that offers everything <paramref name="properties"/> offered besides the protected bit,
    /// with the fewest extra properties; <paramref name="original"/> when there is none.
    /// </summary>
    static uint PlainTypeOf((uint Properties, uint Heap)[] memoryTypes, uint properties, uint heap, uint original)
    {
        uint wanted = properties & ~ProtectedBit, best = original;
        int fewest = int.MaxValue;

        for (int i = 0; i < memoryTypes.Length; i++)
        {
            var (other, otherHeap) = memoryTypes[i];
            if ((other & ProtectedBit) != 0 || otherHeap != heap || (other & wanted) != wanted) continue;

            int extra = System.Numerics.BitOperations.PopCount(other & ~wanted);
            if (extra < fewest)
            {
                fewest = extra;
                best = (uint)i;
            }
        }

        return best;
    }

    #endregion

    #region Upscale

    /// <summary>
    /// The upscale create and dispatch descriptor types (<c>ffx_upscale.h</c>, the same in SDK 1.1.x and 2.4.0).
    /// </summary>
    internal const ulong CreateUpscaleType = 0x00010000, DispatchUpscaleType = 0x00010001;

    /// <summary>
    /// The upscale context's creation flags: HDR colour, the library's own auto exposure, and debug checking.
    /// </summary>
    internal const uint EnableHdr = 1 << 0, EnableAutoExposure = 1 << 5, EnableDebugChecking = 1 << 7;

    /// <summary>
    /// <c>ffxCreateContextDescUpscale</c>: the context's flags, its largest render and upscale sizes, and the message callback.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct CreateUpscaleDesc
    {
        /// <summary>
        /// The descriptor's type (<see cref="CreateUpscaleType"/>) and the backend descriptor after it.
        /// </summary>
        public Header Header;

        /// <summary>
        /// The creation flags.
        /// </summary>
        public uint Flags;

        /// <summary>
        /// The largest render size and the largest upscaled size.
        /// </summary>
        public Dimensions MaxRenderSize, MaxUpscaleSize;

        /// <summary>
        /// The message callback (0: none).
        /// </summary>
        public nint Message;
    }

    /// <summary>
    /// <c>ffxDispatchDescUpscale</c>: one frame's inputs, output and camera.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct DispatchUpscaleDesc
    {
        /// <summary>
        /// The descriptor's type (<see cref="DispatchUpscaleType"/>).
        /// </summary>
        public Header Header;

        /// <summary>
        /// The command buffer the dispatch is recorded into.
        /// </summary>
        public nint CommandList;

        /// <summary>
        /// The colour, depth and motion inputs, the exposure, reactive and transparency masks (exposure and transparency unused), and the output.
        /// </summary>
        public Resource Color, Depth, MotionVectors, Exposure, Reactive, TransparencyAndComposition, Output;

        /// <summary>
        /// The jitter in pixels, and the scale that turns our motion vectors into FSR's.
        /// </summary>
        public Coords JitterOffset, MotionVectorScale;

        /// <summary>
        /// The render size and the upscaled size.
        /// </summary>
        public Dimensions RenderSize, UpscaleSize;

        /// <summary>
        /// Whether FSR sharpens (when the sharpness is above 0).
        /// </summary>
        public byte EnableSharpening;

        /// <summary>
        /// The sharpening, the frame time in milliseconds, and the pre-exposure the colour was multiplied by (1).
        /// </summary>
        public float Sharpness, FrameTimeDelta, PreExposure;

        /// <summary>
        /// Whether the history is cut.
        /// </summary>
        public byte Reset;

        /// <summary>
        /// The camera's near and far planes, its vertical field of view, and the view space to metres factor (0.1: Kenshi units taken as decimetres).
        /// </summary>
        public float CameraNear, CameraFar, CameraFovAngleVertical, ViewSpaceToMetersFactor;

        /// <summary>
        /// The dispatch flags.
        /// </summary>
        public uint Flags;
    }

    #endregion

    #region Versions

    /// <summary>
    /// The version descriptor types (FSR SDK 2.4.0 <c>ffx_api.h</c>, <c>ffx_upscale.h</c>): the GET_VERSIONS query, the version override, the
    /// GET_PROVIDER_VERSION query, and the upscale version a caller was built against.
    /// </summary>
    internal const ulong GetVersionsType = 4, OverrideVersionType = 5, ProviderVersionType = 6, UpscaleVersionType = 0x0001000b;

    /// <summary>
    /// <c>FFX_UPSCALER_VERSION</c> of FSR SDK 2.4.0: 4.1.2 as <c>major &lt;&lt; 22 | minor &lt;&lt; 12 | patch</c>.
    /// </summary>
    internal const uint UpscalerVersion = 4 << 22 | 1 << 12 | 2;

    /// <summary>
    /// <c>ffxQueryDescGetVersions</c>: the providers a library offers for a create descriptor type on a device.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct GetVersionsDesc
    {
        /// <summary>
        /// The descriptor's type (<see cref="GetVersionsType"/>).
        /// </summary>
        public Header Header;

        /// <summary>
        /// The create descriptor type whose providers are listed (<see cref="CreateUpscaleType"/>).
        /// </summary>
        public ulong CreateDescType;

        /// <summary>
        /// The device (Vulkan: a <see cref="DeviceContext"/>).
        /// </summary>
        public DeviceContext* Device;

        /// <summary>
        /// In: the arrays' capacity; out: how many were written (with both arrays null, how many there are).
        /// </summary>
        public ulong* OutputCount;

        /// <summary>
        /// The providers' version ids, for <see cref="OverrideVersionDesc"/> (null: not asked for).
        /// </summary>
        public ulong* VersionIds;

        /// <summary>
        /// The providers' version names, null-terminated UTF-8 the library keeps (null: not asked for).
        /// </summary>
        public byte** VersionNames;
    }

    /// <summary>
    /// <c>ffxOverrideVersion</c>: the provider a context is made with, by its id from <see cref="GetVersionsDesc"/>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct OverrideVersionDesc
    {
        /// <summary>
        /// The descriptor's type (<see cref="OverrideVersionType"/>) and the next in the chain.
        /// </summary>
        public Header Header;

        /// <summary>
        /// The provider's version id.
        /// </summary>
        public ulong VersionId;
    }

    /// <summary>
    /// <c>ffxQueryGetProviderVersion</c>: the provider a context runs.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ProviderVersionDesc
    {
        /// <summary>
        /// The descriptor's type (<see cref="ProviderVersionType"/>).
        /// </summary>
        public Header Header;

        /// <summary>
        /// The provider's version id (0: the query was invalid).
        /// </summary>
        public ulong VersionId;

        /// <summary>
        /// The provider's version name (null: the query was invalid).
        /// </summary>
        public byte* VersionName;
    }

    /// <summary>
    /// The providers the library lists for <paramref name="device"/> (GET_VERSIONS: the count, then the ids and names); empty when it
    /// lists none or the query fails.
    /// </summary>
    internal static (ulong Id, string Name)[] Versions(delegate* unmanaged<nint*, void*, uint> query, VulkanDevice device, ulong createType)
    {
        var deviceContext = DeviceContextOf(device);
        ulong count = 0;
        var desc = new GetVersionsDesc
        {
            Header = new Header { Type = GetVersionsType },
            CreateDescType = createType,
            Device = &deviceContext,
            OutputCount = &count,
        };
        if (query(null, &desc) != 0 || count == 0) return [];

        count = Math.Min(count, 16UL);
        ulong capacity = count;
        var ids = stackalloc ulong[(int)capacity];
        var names = stackalloc byte*[(int)capacity];
        desc.VersionIds = ids;
        desc.VersionNames = names;
        if (query(null, &desc) != 0) return [];

        var versions = new (ulong, string)[(int)Math.Min(count, capacity)];
        for (int k = 0; k < versions.Length; k++) versions[k] = (ids[k], Marshal.PtrToStringUTF8((nint)names[k]) ?? "");
        return versions;
    }

    /// <summary>
    /// The newest provider whose version name starts with <c>4.</c> (by the version at the start of the name), or null.
    /// </summary>
    internal static (ulong Id, string Name)? Newest4((ulong Id, string Name)[] versions)
    {
        (ulong Id, string Name)? newest = null;
        Version? newestVersion = null;
        foreach (var v in versions)
        {
            if (!v.Name.StartsWith("4.", StringComparison.Ordinal) || !Version.TryParse(v.Name.Split(' ')[0], out var number)) continue;
            if (newestVersion is not null && number <= newestVersion) continue;

            (newest, newestVersion) = (v, number);
        }

        return newest;
    }

    /// <summary>
    /// <c>ffxCreateContextDescUpscaleVersion</c>: the upscale API version the caller was built against (<see cref="UpscalerVersion"/>), which AMD's
    /// loader requires since SDK 2.1.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct UpscaleVersionDesc
    {
        /// <summary>
        /// The descriptor's type (<see cref="UpscaleVersionType"/>) and the next in the chain.
        /// </summary>
        public Header Header;

        /// <summary>
        /// The version.
        /// </summary>
        public uint Version;
    }

    #endregion
}
