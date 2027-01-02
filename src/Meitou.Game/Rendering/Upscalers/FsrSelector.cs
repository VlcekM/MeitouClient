using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Post;

namespace Meitou.Game.Rendering.Upscalers;

/// <summary>
/// The upscaler of <see cref="UpscalerKind.Fsr"/>: FSR 4 (<see cref="Fsr4Upscaler"/>) or FSR 3.1 (<see cref="FsrUpscaler"/>) by each frame's
/// <see cref="UpscaleInputs.FsrVersion"/> as <see cref="VendorUpscalers.FsrVersionFor"/> resolves it, made again when that or the frame's
/// <see cref="UpscaleInputs.Fsr4Variant"/> changes. FSR 4 that cannot be had or fails (no library, no FSR 4 provider for the GPU, its context
/// not made, a failed dispatch) falls back to FSR 3.1 with the reason logged; a failure of FSR 3.1 is the chain's (TAA until another FSR
/// version is chosen). docs/render-post.md "FSR 4".
/// </summary>
internal sealed class FsrSelector : IUpscaler
{
    /// <summary>
    /// The device context the upscalers record on.
    /// </summary>
    readonly GpuContext _ctx;

    /// <summary>
    /// The FSR running (null: none could be made).
    /// </summary>
    IUpscaler? _active;

    /// <summary>
    /// The resolved choice <see cref="_active"/> was made for — the version and, at FSR 4, the variant (null: none made yet).
    /// </summary>
    (FsrVersion Version, Fsr4Variant Variant)? _madeFor;

    /// <summary>
    /// The FSR 4 that fell back to FSR 3.1 this frame, freed at the next dispatch: a failed dispatch may have recorded commands that use its
    /// resources into this frame (its context is destroyed after the device has gone idle).
    /// </summary>
    IUpscaler? _retired;

    /// <summary>
    /// The selector on <paramref name="ctx"/>; the upscaler is made at the first dispatch, when the choice is known.
    /// </summary>
    FsrSelector(GpuContext ctx) => _ctx = ctx;

    /// <summary>
    /// The upscaler's kind.
    /// </summary>
    public UpscalerKind Kind => UpscalerKind.Fsr;

    /// <summary>
    /// The name of the FSR running (its version and render size).
    /// </summary>
    public string Name => _active?.Name ?? "fsr";

    /// <summary>
    /// Whether either FSR upscaler library (FSR 4 or FSR 3.1) is present beside the executable or under <c>MEITOU_FFX_PATH</c>.
    /// </summary>
    internal static bool LibraryAvailable() =>
        FfxApi.Candidates(FfxApi.Fsr4LibraryName)
            .Concat(FfxApi.Candidates(FsrUpscaler.LibraryName))
            .Any(File.Exists);

    /// <summary>
    /// The selector, or null with the reason when neither FSR library is there.
    /// </summary>
    internal static FsrSelector? TryCreate(GpuContext ctx, out string? reason)
    {
        bool any = LibraryAvailable();
        reason = any ? null : $"neither {FfxApi.Fsr4LibraryName} nor {FsrUpscaler.LibraryName} found (set MEITOU_FFX_PATH or put them next to the executable)";
        return any ? new FsrSelector(ctx) : null;
    }

    /// <inheritdoc/>
    public bool Dispatch(UpscaleInputs i)
    {
        DisposeRetired();
        var wanted = VendorUpscalers.FsrVersionFor(i.FsrVersion, _ctx.Device);
        var variant = wanted == FsrVersion.Fsr4 ? i.Fsr4Variant : default;
        if (_madeFor != (wanted, variant))
        {
            string choice = wanted == FsrVersion.Fsr4 ? $"{i.FsrVersion} at {variant}" : i.FsrVersion.ToString();
            Console.WriteLine($"upscaler  FSR choice {choice} runs {wanted}");
            Select(wanted, variant);
        }

        if (_active is Fsr4Upscaler fsr4)
        {
            if (!fsr4.Prepare(i)) FallBack("its context could not be made");
            else if (fsr4.Dispatch(i)) return true;
            else FallBack("its dispatch failed");
        }

        return _active?.Dispatch(i) == true;
    }

    /// <summary>
    /// Drops the FSR running and one retired.
    /// </summary>
    public void Dispose()
    {
        DisposeRetired();
        _active?.Dispose();
        _active = null;
    }

    /// <summary>
    /// Frees the FSR 4 retired at the last dispatch, whose frame has been submitted since.
    /// </summary>
    void DisposeRetired()
    {
        _retired?.Dispose();
        _retired = null;
    }

    /// <summary>
    /// Makes the FSR of <paramref name="version"/> (FSR 4 on the network <paramref name="variant"/> forces, or FSR 3.1) in place of the one
    /// running, FSR 3.1 when FSR 4 cannot be made.
    /// </summary>
    void Select(FsrVersion version, Fsr4Variant variant)
    {
        Dispose();
        _madeFor = (version, variant);
        if (version != FsrVersion.Fsr4)
        {
            UseFsr31();
            return;
        }

        _active = Fsr4Upscaler.TryCreate(_ctx, variant, out string? reason);
        if (_active is null) FallBack(reason);
    }

    /// <summary>
    /// FSR 3.1 in place of an FSR 4 that could not be had or failed, for <paramref name="reason"/>; the FSR 4 is retired, not freed, as its failed
    /// dispatch may be in this frame.
    /// </summary>
    void FallBack(string? reason)
    {
        Console.WriteLine($"upscaler  FSR 4 is not available ({reason}); using FSR 3.1");
        _retired = _active;
        _active = null;
        UseFsr31();
    }

    /// <summary>
    /// FSR 3.1 as the FSR running; none, with the reason logged, when it cannot be made.
    /// </summary>
    void UseFsr31()
    {
        _active = FsrUpscaler.TryCreate(_ctx, out string? reason);
        if (_active is null) Console.WriteLine($"upscaler  {reason}");
    }
}
