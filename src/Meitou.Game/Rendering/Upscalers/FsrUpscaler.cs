using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Post;

namespace Meitou.Game.Rendering.Upscalers;

/// <summary>
/// AMD FSR 3.1 upscaling through the FidelityFX API (<c>amd_fidelityfx_vk.dll</c>, MIT, from the FidelityFX SDK 1.1.x; never in the repository):
/// loaded at run time from <c>MEITOU_FFX_PATH</c> or next to the executable (<see cref="FfxApi.Candidates"/>). The context and
/// the dispatch are <see cref="FfxUpscaleContext"/>'s, with SDK 1.1.x's create chain. docs/render-post.md "FSR 4".
/// </summary>
public sealed class FsrUpscaler : IUpscaler
{
    /// <summary>
    /// The FidelityFX library's file name on this platform.
    /// </summary>
    public static readonly string LibraryName = FfxApi.Sdk1LibraryName;

    /// <summary>
    /// The upscale context.
    /// </summary>
    readonly FfxUpscaleContext _context;

    /// <summary>
    /// A context or dispatch failed: FSR is off for the rest of the run.
    /// </summary>
    bool _failed;

    /// <summary>
    /// The upscaler over the loaded <paramref name="library"/>.
    /// </summary>
    FsrUpscaler(GpuContext ctx, nint library) => _context = new FfxUpscaleContext(ctx, library, null);

    /// <summary>
    /// The upscaler's kind, for the post chain's choice and the statistics.
    /// </summary>
    public UpscalerKind Kind => UpscalerKind.Fsr;

    /// <summary>
    /// The upscaler's name with the render size of its context.
    /// </summary>
    public string Name { get; private set; } = "fsr 3.1";

    /// <summary>
    /// The upscaler, or null with the reason when the library is not found or does not load.
    /// </summary>
    public static FsrUpscaler? TryCreate(GpuContext ctx, out string? reason)
    {
        if (!FfxApi.TryLoad(LibraryName, out var library, out var path, out reason)) return null;

        Console.WriteLine($"upscaler  FSR from {path}");
        return new FsrUpscaler(ctx, library);
    }

    /// <inheritdoc/>
    public bool Dispatch(UpscaleInputs i)
    {
        if (_failed || !_context.Ensure(i, out bool made) || !_context.Dispatch(i))
        {
            _failed = true;
            return false;
        }

        if (made) Name = $"fsr 3.1 {i.RenderWidth}x{i.RenderHeight}";
        return true;
    }

    /// <summary>
    /// Destroys the context and frees the descriptors; the library stays loaded for the process.
    /// </summary>
    public void Dispose() => _context.Dispose();
}
