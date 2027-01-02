using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;
using Meitou.Game.Rendering.Post;

namespace Meitou.Game.Rendering.Upscalers;

/// <summary>
/// The vendor upscalers on a <see cref="GpuContext"/>, for <see cref="PostProcess.UpscalerFactory"/>: null (and a note why) when one is not
/// available.
/// </summary>
public static class VendorUpscalers
{
    /// <summary>
    /// Meitou's own DLSS project id (any GUID; engine type custom) and engine version, the same for Streamline and NGX.
    /// </summary>
    internal const string DlssProjectId = "6e8a8f8c-6f1b-4b8e-9a51-6b2d5c9b4e21", DlssEngineVersion = "0.3";

    /// <summary>
    /// MEITOU_DLSS_PRESET: DLSS's render preset for every mode over the settings' (0 default; the letters from 1, e.g. 11 = K, 5 = E): Streamline and
    /// NGX number them alike.
    /// </summary>
    static readonly uint? DlssPresetOverride = uint.TryParse(Environment.GetEnvironmentVariable("MEITOU_DLSS_PRESET"), out var p) ? p : null;

    /// <summary>
    /// The preset DLSS runs: MEITOU_DLSS_PRESET when set, else the settings' <paramref name="chosen"/>.
    /// </summary>
    internal static uint DlssPreset(uint chosen) => DlssPresetOverride ?? chosen;

    /// <summary>
    /// The FSR that runs on <paramref name="device"/> for the settings' <paramref name="chosen"/>; Auto is FSR 4 on an AMD GPU whose device has
    /// the features of FSR 4's FP8 network or of every INT8 network enabled (<see cref="VulkanDevice.HasFsr4Fp8Features"/>,
    /// <see cref="VulkanDevice.HasFsr4Int8Features"/>), else FSR 3.1.
    /// </summary>
    internal static FsrVersion FsrVersionFor(FsrVersion chosen, VulkanDevice device) =>
        FsrVersionFor(chosen, device.IsAmd, device.HasFsr4Fp8Features || device.HasFsr4Int8Features);

    /// <summary>
    /// The FSR that runs for the FSR <paramref name="asked"/> on a GPU that is or is not AMD's and whose device can or cannot run one of FSR 4's
    /// networks: FSR 4 or FSR 3.1 as asked, Auto FSR 4 only on <paramref name="amd"/> with <paramref name="fsr4Network"/>. Other vendors' GPUs
    /// stay on FSR 3.1 under Auto, even where a network would run.
    /// </summary>
    internal static FsrVersion FsrVersionFor(FsrVersion asked, bool amd, bool fsr4Network)
    {
        if (asked != FsrVersion.Auto) return asked;

        return amd && fsr4Network ? FsrVersion.Fsr4 : FsrVersion.Fsr31;
    }

    /// <summary>
    /// Whether <c>MEITOU_DLSS=0</c> disables DLSS runtime loading (Streamline and NGX).
    /// </summary>
    internal static bool DlssDisabled => Environment.GetEnvironmentVariable("MEITOU_DLSS") == "0";

    /// <summary>
    /// The folder of the DLSS runtime (Streamline's DLLs on Windows, the DLSS model on Linux): <c>MEITOU_DLSS_PATH</c>, else the older
    /// <c>MEITOU_STREAMLINE_PATH</c>; null when neither is set (the executable's folder is searched either way).
    /// </summary>
    public static string? DlssPath =>
        Environment.GetEnvironmentVariable("MEITOU_DLSS_PATH") is { Length: > 0 } path
            ? path
            : Environment.GetEnvironmentVariable("MEITOU_STREAMLINE_PATH") is { Length: > 0 } old
                ? old
                : null;

    /// <summary>
    /// Whether DLSS can run on the device Streamline or NGX was handed: one of them attached with DLSS supported (an NVIDIA RTX card on NVIDIA's
    /// driver, with the DLSS runtime there). Where it cannot, both were shut down as the device was made.
    /// </summary>
    internal static bool DlssRuns(Streamline? streamline, Ngx? ngx) => streamline is { DlssSupported: true } || ngx is { DlssSupported: true };

    /// <summary>
    /// Where DLSS cannot run (<see cref="DlssRuns"/>), takes it out of <paramref name="upscale"/>, whose start value it is: the kind, and the
    /// kind the Meitou anti-aliasing switch turns back on, become what the post chain ran in its place anyway (PostProcess.ExternalFor): FSR
    /// where its library loads, else TAA. So the setting shows and saves what draws. A choice of the command line
    /// (<see cref="UpscaleOptions.Explicit"/>: --upscaler, --render-scale, --low-end, a benchmark) stays and falls back as before. The kind
    /// taken instead; null when nothing changed.
    /// </summary>
    internal static UpscalerKind? TakeDlssOff(UpscaleOptions upscale, Streamline? streamline, Ngx? ngx)
    {
        if (upscale.Explicit || DlssRuns(streamline, ngx)) return null;
        if (upscale.Kind != UpscalerKind.Dlss && upscale.Preferred != UpscalerKind.Dlss) return null;

        var instead = FfxSwapchain.LibraryLoads(out _, out _) ? UpscalerKind.Fsr : UpscalerKind.Taa;
        if (upscale.Kind == UpscalerKind.Dlss) upscale.Kind = instead;
        if (upscale.Preferred == UpscalerKind.Dlss) upscale.Preferred = instead;
        return instead;
    }

    /// <summary>
    /// Makes the upscaler of a kind: FSR (4 or 3.1 by each frame's choice, <see cref="FsrSelector"/>), or DLSS through NGX (Linux, or with
    /// <paramref name="ngx"/>) else Streamline; null, with the reason logged, when it cannot be made.
    /// </summary>
    /// <param name="streamline">Streamline, when it was initialised before the device (DLSS on Windows); null otherwise.</param>
    /// <param name="ngx">NGX, when it was initialised before the device (DLSS on Linux, and on Windows with frame generation); null
    /// otherwise.</param>
    public static Func<UpscalerKind, IUpscaler?> Factory(GpuContext ctx, Streamline? streamline, Ngx? ngx = null) => kind =>
    {
        IUpscaler? upscaler = null;
        string? reason = null;

        if (kind == UpscalerKind.Fsr)
            upscaler = FsrSelector.TryCreate(ctx, out reason);
        else if (kind == UpscalerKind.Dlss)
        {
            upscaler = OperatingSystem.IsLinux() || ngx is not null
                ? NgxDlssUpscaler.TryCreate(ngx, ctx, out reason)
                : DlssUpscaler.TryCreate(streamline, ctx, out reason);
        }

        if (upscaler is null) Console.WriteLine($"upscaler  {reason}");
        return upscaler;
    };
}
