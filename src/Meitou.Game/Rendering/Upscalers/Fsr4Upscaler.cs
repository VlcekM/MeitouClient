using System.Runtime.InteropServices;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;
using Meitou.Game.Rendering.Post;
using Meitou.Steam;
using static Meitou.Game.Rendering.Upscalers.FfxApi;

namespace Meitou.Game.Rendering.Upscalers;

/// <summary>
/// AMD FSR 4 upscaling through the FSR API of FSR SDK 2.4.0 (<see cref="FfxApi.Fsr4LibraryName"/>: AMD's signed loader on Windows, a library
/// with the same API on Linux; the player supplies it), looked up as FSR 3.1's library is (<see cref="FfxApi.TryLoad"/>). The library is
/// asked which providers it has for the device (GET_VERSIONS); the newest FSR 4 one is pinned (<c>ffxOverrideVersion</c>), and without one
/// there is no FSR 4. The network is the library's choice or the one <see cref="Fsr4Variant"/> forces through <c>FSR4UP_INT8</c>, which
/// fsr4up-vk reads when it makes a context and lists its versions (AMD's DLL picks its own network and ignores the variable). The context and
/// the dispatch are
/// <see cref="FfxUpscaleContext"/>'s, with SDK 2.4.0's create chain; inputs and conventions as FSR 3.1's. docs/render-post.md "FSR 4".
/// </summary>
internal sealed unsafe class Fsr4Upscaler : IUpscaler
{
    /// <summary>
    /// The most providers read from GET_VERSIONS (AMD's loader lists three).
    /// </summary>
    const ulong MaxVersions = 16;

    /// <summary>
    /// The environment variable the fsr4up-vk library reads to pick its network: unset the library's choice, <c>0</c> FP8 only, <c>1</c> INT8
    /// even where FP8 runs, or a network's name (<c>i8</c>, <c>navi2</c>, <c>lite</c>) forced.
    /// </summary>
    const string VariantEnvVar = "FSR4UP_INT8";

    /// <summary>
    /// The upscale context.
    /// </summary>
    readonly FfxUpscaleContext _context;

    /// <summary>
    /// The pinned provider's version name as GET_VERSIONS lists it (e.g. <c>4.1.2</c>).
    /// </summary>
    readonly string _provider;

    /// <summary>
    /// A context or dispatch failed: this upscaler is done.
    /// </summary>
    bool _failed;

    /// <summary>
    /// The upscaler over the loaded <paramref name="library"/>, pinned to <paramref name="provider"/>.
    /// </summary>
    Fsr4Upscaler(GpuContext ctx, nint library, (ulong Id, string Name) provider)
    {
        _context = new FfxUpscaleContext(ctx, library, provider.Id);
        _provider = provider.Name;
        Name = $"fsr {provider.Name}";
    }

    /// <summary>
    /// The upscaler's kind: FSR, as FSR 3.1's.
    /// </summary>
    public UpscalerKind Kind => UpscalerKind.Fsr;

    /// <summary>
    /// The upscaler's name: the provider's version name as the context reports it, with the render size of the context.
    /// </summary>
    public string Name { get; private set; }

    /// <summary>
    /// The upscaler on <paramref name="variant"/> of FSR 4.1.2's networks, or null with the reason when the device has none of FSR 4's
    /// networks' features enabled (the library is then not loaded), or the library is not found, does not load, or offers no FSR 4 provider
    /// for the device. The variant is set through <see cref="VariantEnvVar"/> before the library is loaded, as fsr4up-vk reads the variable
    /// when it makes a context and lists its versions.
    /// </summary>
    internal static Fsr4Upscaler? TryCreate(GpuContext ctx, Fsr4Variant variant, out string? reason)
    {
        if (!ctx.Device.HasFsr4Fp8Features && !ctx.Device.HasFsr4Int8Features)
        {
            reason = $"{ctx.Device.DeviceName} has none of its networks' Vulkan features enabled";
            return null;
        }

        SetVariantEnv(VariantEnvOf(variant));

        if (!TryLoad(Fsr4LibraryName, out var library, out var path, out reason)) return null;

        if (!NativeLibrary.TryGetExport(library, "ffxQuery", out var query))
        {
            reason = $"{path} lacks ffxQuery";
            return null;
        }

        var versions = Versions((delegate* unmanaged<nint*, void*, uint>)query, ctx.Device);
        if (Newest4(versions) is not { } provider)
        {
            reason = $"{path} offers no FSR 4 on {ctx.Device.DeviceName} (providers: {Listed(versions)})";
            return null;
        }

        string forced = variant == Fsr4Variant.Auto ? "" : $" forced to {variant}";
        Console.WriteLine($"upscaler  FSR {provider.Name} from {path}{forced} (providers: {Listed(versions)})");
        return new Fsr4Upscaler(ctx, library, provider);
    }

    /// <summary>
    /// Sets (null: removes) <see cref="VariantEnvVar"/> in the process's real environment, which the library reads: .NET's own setter changes only
    /// its copy off Windows.
    /// </summary>
    static void SetVariantEnv(string? value)
    {
        if (OperatingSystem.IsWindows()) Environment.SetEnvironmentVariable(VariantEnvVar, value);
        else if (value is null) Libc.UnsetEnvironment(VariantEnvVar);
        else Libc.SetEnvironment(VariantEnvVar, value, 1);
    }

    /// <summary>
    /// The value <see cref="VariantEnvVar"/> gets for <paramref name="variant"/> (null: unset, the library's own choice).
    /// </summary>
    static string? VariantEnvOf(Fsr4Variant variant) => variant switch
    {
        Fsr4Variant.Auto => null,
        Fsr4Variant.Fp8 => "0",
        Fsr4Variant.Int8 => "i8",
        Fsr4Variant.Int8Navi2 => "navi2",
        Fsr4Variant.Lite => "lite",
        _ => null,
    };

    /// <summary>
    /// Makes the context for the inputs' sizes before anything is recorded; false when it cannot be made (nothing recorded, so the upscaler can be
    /// dropped at once).
    /// </summary>
    internal bool Prepare(UpscaleInputs i)
    {
        if (_failed) return false;

        if (!_context.Ensure(i, out bool made))
        {
            _failed = true;
            return false;
        }

        if (made) Name = $"fsr {_context.ProviderName() ?? _provider} {i.RenderWidth}x{i.RenderHeight}";
        return true;
    }

    /// <inheritdoc/>
    public bool Dispatch(UpscaleInputs i)
    {
        if (!Prepare(i)) return false;

        if (!_context.Dispatch(i)) _failed = true;
        return !_failed;
    }

    /// <summary>
    /// Destroys the context and frees the descriptors; the library stays loaded for the process.
    /// </summary>
    public void Dispose() => _context.Dispose();

    /// <summary>
    /// The upscale providers the library lists for <paramref name="device"/> (GET_VERSIONS: the count, then the ids and names); empty when it
    /// lists none or the query fails.
    /// </summary>
    static (ulong Id, string Name)[] Versions(delegate* unmanaged<nint*, void*, uint> query, VulkanDevice device)
    {
        var deviceContext = DeviceContextOf(device);
        ulong count = 0;
        var desc = new GetVersionsDesc
        {
            Header = new Header { Type = GetVersionsType },
            CreateDescType = CreateUpscaleType,
            Device = &deviceContext,
            OutputCount = &count,
        };
        if (query(null, &desc) != 0 || count == 0) return [];

        count = Math.Min(count, MaxVersions);
        var ids = stackalloc ulong[(int)count];
        var names = stackalloc byte*[(int)count];
        desc.VersionIds = ids;
        desc.VersionNames = names;
        if (query(null, &desc) != 0) return [];

        var versions = new (ulong, string)[(int)count];
        for (int k = 0; k < versions.Length; k++) versions[k] = (ids[k], Marshal.PtrToStringUTF8((nint)names[k]) ?? "");
        return versions;
    }

    /// <summary>
    /// The providers' version names for the log, in the library's order (<c>none</c> for an empty list).
    /// </summary>
    static string Listed((ulong Id, string Name)[] versions) => versions.Length == 0 ? "none" : string.Join(", ", versions.Select(v => v.Name));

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
}
