using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;
using Meitou.Game.Rendering.Post;
using Silk.NET.Vulkan;
using static Meitou.Game.Rendering.Upscalers.FfxApi;

namespace Meitou.Game.Rendering.Upscalers;

/// <summary>
/// One FidelityFX upscale context with the descriptors that live as long as it, for <see cref="FsrUpscaler"/> (FSR 3.1, SDK 1.1.x) and
/// <see cref="Fsr4Upscaler"/> (FSR 4, SDK 2.4.0), whose create and dispatch descriptors are the same. The context is made for the render and display
/// size of a dispatch and again when they change; the dispatch is recorded into the <see cref="GpuContext"/>'s frame. Inputs follow
/// <see cref="UpscaleInputs"/>: images stay in GENERAL, motion is turned into FSR's convention (render pixels towards the previous position) by the
/// motion-vector scale. docs/render-post.md "FSR 4".
/// </summary>
internal sealed unsafe class FfxUpscaleContext : IDisposable
{
    /// <summary>
    /// The Vulkan device.
    /// </summary>
    readonly VulkanDevice _device;

    /// <summary>
    /// The device context the dispatch is recorded on.
    /// </summary>
    readonly GpuContext _ctx;

    /// <summary>
    /// <c>ffxCreateContext</c>.
    /// </summary>
    readonly delegate* unmanaged<nint*, void*, void*, uint> _createContext;

    /// <summary>
    /// <c>ffxDestroyContext</c>.
    /// </summary>
    readonly delegate* unmanaged<nint*, void*, uint> _destroyContext;

    /// <summary>
    /// <c>ffxDispatch</c>.
    /// </summary>
    readonly delegate* unmanaged<nint*, void*, uint> _dispatch;

    /// <summary>
    /// <c>ffxQuery</c> (null: the library lacks it, as SDK 1.1.x's FSR 3.1 path does not need it).
    /// </summary>
    readonly delegate* unmanaged<nint*, void*, uint> _query;

    /// <summary>
    /// The FSR 4 provider the context is pinned to (SDK 2.4.0's chain: the new backend type, the upscale version and the override); null for SDK
    /// 1.1.x's chain (the deprecated backend type alone).
    /// </summary>
    readonly ulong? _versionId;

    /// <summary>
    /// Whether the library's debug checking and messages are on (<c>MEITOU_UPSCALER_LOG=1</c>).
    /// </summary>
    readonly bool _debug;

    /// <summary>
    /// The create descriptor: it must stay alive as long as the context (ffx_api.h), so it lives in native memory, as do the three after it.
    /// </summary>
    readonly CreateUpscaleDesc* _createDesc;

    /// <summary>
    /// The backend descriptor.
    /// </summary>
    readonly BackendVkDesc* _backendDesc;

    /// <summary>
    /// The upscale version descriptor (SDK 2.4.0's chain only).
    /// </summary>
    readonly UpscaleVersionDesc* _versionDesc;

    /// <summary>
    /// The version override descriptor (SDK 2.4.0's chain only).
    /// </summary>
    readonly OverrideVersionDesc* _overrideDesc;

    /// <summary>
    /// The upscale context (0: none).
    /// </summary>
    nint _context;

    /// <summary>
    /// The render and display sizes the context was made for.
    /// </summary>
    (int, int, int, int) _contextSize;

    /// <summary>
    /// Binds the library's functions and allocates the descriptors that live with the context; <paramref name="versionId"/> pins an FSR 4 provider
    /// (null: SDK 1.1.x's chain).
    /// </summary>
    internal FfxUpscaleContext(GpuContext ctx, nint library, ulong? versionId)
    {
        _device = ctx.Device;
        _ctx = ctx;
        _createContext = (delegate* unmanaged<nint*, void*, void*, uint>)NativeLibrary.GetExport(library, "ffxCreateContext");
        _destroyContext = (delegate* unmanaged<nint*, void*, uint>)NativeLibrary.GetExport(library, "ffxDestroyContext");
        _dispatch = (delegate* unmanaged<nint*, void*, uint>)NativeLibrary.GetExport(library, "ffxDispatch");
        _query = NativeLibrary.TryGetExport(library, "ffxQuery", out var query) ? (delegate* unmanaged<nint*, void*, uint>)query : null;
        _versionId = versionId;
        _debug = Environment.GetEnvironmentVariable("MEITOU_UPSCALER_LOG") == "1";
        _createDesc = (CreateUpscaleDesc*)NativeMemory.AllocZeroed((nuint)sizeof(CreateUpscaleDesc));
        _backendDesc = (BackendVkDesc*)NativeMemory.AllocZeroed((nuint)sizeof(BackendVkDesc));
        _versionDesc = (UpscaleVersionDesc*)NativeMemory.AllocZeroed((nuint)sizeof(UpscaleVersionDesc));
        _overrideDesc = (OverrideVersionDesc*)NativeMemory.AllocZeroed((nuint)sizeof(OverrideVersionDesc));
    }

    /// <summary>
    /// Makes the context for the inputs' render and display sizes (again when they changed); false when it cannot be made. <paramref name="made"/>:
    /// a new context was made.
    /// </summary>
    internal bool Ensure(UpscaleInputs i, out bool made)
    {
        made = false;
        var size = (i.RenderWidth, i.RenderHeight, i.DisplayWidth, i.DisplayHeight);
        if (_context != 0 && _contextSize == size) return true;

        DestroyContext();
        WriteCreateChain(i);
        nint created = 0;
        uint rc = _createContext(&created, _createDesc, null);
        if (rc != 0)
        {
            Console.WriteLine($"upscaler  ffxCreateContext failed ({rc})");
            return false;
        }

        (_context, _contextSize, made) = (created, size, true);
        return true;
    }

    /// <summary>
    /// Records the upscale of <paramref name="i"/> into the frame (the context made by <see cref="Ensure"/>); false when the library refused it.
    /// </summary>
    internal bool Dispatch(UpscaleInputs i)
    {
        var desc = DispatchDescFor(i);
        var list = (CommandList)_ctx.BeginNative("fsr upscale");
        desc.CommandList = list.Handle.Handle;
        nint c = _context;
        uint rc = _dispatch(&c, &desc);
        _ctx.EndNative(list);
        if (rc == 0) return true;

        Console.WriteLine($"upscaler  ffxDispatch failed ({rc})");
        return false;
    }

    /// <summary>
    /// The version name of the provider the context runs (GET_PROVIDER_VERSION); null without a context, <c>ffxQuery</c> or an answer.
    /// </summary>
    internal string? ProviderName()
    {
        if (_context == 0 || _query is null) return null;

        var desc = new ProviderVersionDesc { Header = new Header { Type = ProviderVersionType } };
        nint c = _context;
        if (_query(&c, &desc) != 0 || desc.VersionName is null) return null;

        return Marshal.PtrToStringUTF8((nint)desc.VersionName);
    }

    /// <summary>
    /// Destroys the context and frees the descriptors; the library stays loaded for the process.
    /// </summary>
    public void Dispose()
    {
        DestroyContext();
        NativeMemory.Free(_createDesc);
        NativeMemory.Free(_backendDesc);
        NativeMemory.Free(_versionDesc);
        NativeMemory.Free(_overrideDesc);
    }

    /// <summary>
    /// The library's message callback: errors and warnings to the console.
    /// </summary>
    [UnmanagedCallersOnly]
    static void OnMessage(uint type, char* message) =>
        Console.WriteLine($"fsr       {(type == 0 ? "error" : "warning")}: {WideString(message)}");

    /// <summary>
    /// Writes the create chain for the inputs' sizes: the upscale descriptor, the backend, and with a pinned provider the upscale version and the
    /// override.
    /// </summary>
    void WriteCreateChain(UpscaleInputs i)
    {
        bool pinned = _versionId is not null;
        *_overrideDesc = new OverrideVersionDesc { Header = new Header { Type = OverrideVersionType }, VersionId = _versionId ?? 0 };
        var versionHeader = new Header { Type = UpscaleVersionType, Next = (nint)_overrideDesc };
        *_versionDesc = new UpscaleVersionDesc { Header = versionHeader, Version = UpscalerVersion };
        *_backendDesc = BackendVk(_device, pinned ? BackendVkType : BackendVkDeprecatedType);
        _backendDesc->Header.Next = pinned ? (nint)_versionDesc : 0;
        *_createDesc = new CreateUpscaleDesc
        {
            Header = new Header { Type = CreateUpscaleType, Next = (nint)_backendDesc },

            // The scene colour is linear HDR before the exposure (which the chain applies after the upscaler): FSR measures its own.
            Flags = EnableHdr | EnableAutoExposure | (_debug ? EnableDebugChecking : 0),
            MaxRenderSize = new Dimensions { Width = (uint)i.RenderWidth, Height = (uint)i.RenderHeight },
            MaxUpscaleSize = new Dimensions { Width = (uint)i.DisplayWidth, Height = (uint)i.DisplayHeight },
            Message = _debug ? (nint)(delegate* unmanaged<uint, char*, void>)&OnMessage : 0,
        };
    }

    /// <summary>
    /// The dispatch descriptor of one frame's inputs (the command buffer still to be set).
    /// </summary>
    DispatchUpscaleDesc DispatchDescFor(UpscaleInputs i) => new()
    {
        Header = new Header { Type = DispatchUpscaleType },
        Color = Input(_ctx, i.Colour),
        Depth = Input(_ctx, i.Depth),
        MotionVectors = Input(_ctx, i.Motion),
        Reactive = i.Reactive is { } r ? Input(_ctx, r) : default,
        Output = Output(_ctx, i.Output),

        // Both move the picture by +jitter along +column and +row of the image (ours is bottom-up GL, FSR's top-down D3D with the y offset
        // negated in the projection: the same direction in image rows).
        JitterOffset = new Coords { X = i.JitterPixels.X, Y = i.JitterPixels.Y },

        // Ours: UV from previous to current; FSR: render pixels from current towards previous.
        MotionVectorScale = new Coords { X = -i.RenderWidth, Y = -i.RenderHeight },
        RenderSize = new Dimensions { Width = (uint)i.RenderWidth, Height = (uint)i.RenderHeight },
        UpscaleSize = new Dimensions { Width = (uint)i.DisplayWidth, Height = (uint)i.DisplayHeight },
        EnableSharpening = (byte)(i.Sharpness > 0 ? 1 : 0),
        Sharpness = i.Sharpness,
        FrameTimeDelta = i.DeltaSeconds * 1000,
        PreExposure = 1,
        Reset = (byte)(i.Reset ? 1 : 0),
        CameraNear = i.Near,
        CameraFar = i.Far,
        CameraFovAngleVertical = i.FieldOfView,
        Flags = 0,
        ViewSpaceToMetersFactor = 0.1f,   // Kenshi units taken as decimetres (docs/formats/terrain.md "Unit size"; DECISIONS 16)
    };

    /// <summary>
    /// Destroys the context after the device has gone idle: <c>ffxDestroyContext</c> does not wait for frames in flight that may still use it.
    /// </summary>
    void DestroyContext()
    {
        if (_context == 0) return;

        _device.WaitIdle();
        nint c = _context;
        _destroyContext(&c, null);
        _context = 0;
    }
}
