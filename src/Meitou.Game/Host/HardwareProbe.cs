using System.Runtime.InteropServices;
using System.Text.Json;
using Meitou.Game.Rendering.Gpu.Core;
using Meitou.Game.Rendering.Upscalers;
using Meitou.Game.Settings;
using Meitou.Threading;
#if MEITOU_METAL
using SharpMetal.Metal;
using SharpMetal.ObjectiveCCore;
#endif

namespace Meitou.Game.Host;

/// <summary>
/// <c>--recommend-preset &lt;file&gt;</c> (docs/launcher.md "Graphics"): looks at the GPU the game would pick (a headless Vulkan device), the memory
/// and the cores, and writes the quality preset that suits them as JSON, for the launcher's Detect button. No log, window or game files.
/// </summary>
static class HardwareProbe
{
    /// <summary>
    /// What was found and the preset for it; <see cref="Summary"/> is the line the launcher shows. <see cref="Software"/>: the device is a software
    /// renderer (the CPU draws, docs/renderer-native.md "Which GPU"). <see cref="DlssFrameGeneration"/>: <see cref="RunsDlssFrameGeneration"/>;
    /// <see cref="Fsr4FrameGeneration"/>: <see cref="RunsFsr4FrameGeneration"/>.
    /// </summary>
    public sealed record Report(string Preset, string Summary, string Gpu, bool Integrated, long VideoMemoryMb,
        long MemoryMb, int Cores, string? Problem, bool Software = false, bool DlssFrameGeneration = false, bool Fsr4FrameGeneration = false);

    /// <summary>
    /// The preset for the hardware. A judgement, not measured, but for the classes the tiers are meant for (<see cref="QualityTiers.LowPreset"/>):
    /// Apple silicon by its GPU (<see cref="AppleTier"/>); an Intel integrated GPU, a card under 3 GB of video memory, under 8 GB of memory or under 4
    /// cores is Potato, any other integrated GPU Low; a GeForce by its model (<see cref="GeForceTier"/>); any other card by its video memory (under 6 GB Medium, under 12 GB High, under
    /// 24 GB Ultra, else Extreme); under 12 GB of memory or 6 cores is Medium at most.
    /// </summary>
    public static string Recommend(bool integrated, bool apple, long videoMemoryMb, long memoryMb, int cores, string gpu = "")
    {
        var names = QualityTiers.PresetChoices;   // Potato, Low, Medium, High, Ultra, Extreme
        if (apple) return names[AppleTier(gpu, memoryMb)];
        if (memoryMb < 8 * 1024 || cores < 4) return names[QualityTiers.PotatoPreset];
        if (integrated) return names[gpu.Contains("Intel", StringComparison.OrdinalIgnoreCase) ? QualityTiers.PotatoPreset : QualityTiers.LowPreset];
        if (videoMemoryMb < 3 * 1024) return names[QualityTiers.PotatoPreset];

        int tier = GeForceTier(gpu) ?? RadeonTier(gpu) ?? (videoMemoryMb < 6 * 1024 ? QualityTiers.MediumPreset
            : videoMemoryMb < 12 * 1024 ? QualityTiers.HighPreset
            : videoMemoryMb < 24 * 1024 ? QualityTiers.UltraPreset
            : QualityTiers.ExtremePreset);
        if (memoryMb < 12 * 1024 || cores < 6) tier = Math.Min(tier, QualityTiers.MediumPreset);
        return names[tier];
    }

    /// <summary>
    /// An Apple-silicon Mac's tier: its GPU's (<see cref="AppleGpuTiers"/>), under 12 GB of memory Medium at most, under 8 GB Potato; a GPU name
    /// Metal did not give (or not an Apple chip's) goes by the memory alone: Medium from 16 GB, else Low.
    /// </summary>
    static int AppleTier(string gpu, long memoryMb)
    {
        if (memoryMb < 8 * 1024) return QualityTiers.PotatoPreset;
        if (AppleGpuTiers.Score(gpu) is not { } score)
            return memoryMb >= 16 * 1024 ? QualityTiers.MediumPreset : QualityTiers.LowPreset;

        int tier = AppleGpuTiers.Tier(score, AppleGpuTiers.TracesInHardware(gpu));
        return memoryMb < 12 * 1024 ? Math.Min(tier, QualityTiers.MediumPreset) : tier;
    }

    /// <summary>
    /// A GeForce's tier by its model ("NVIDIA GeForce RTX 4070 Ti SUPER"), from its place against the classes the tiers are meant for; null for
    /// any other name or a series not listed (the video memory decides). A GTX has no ray tracing; a laptop GPU sits a class under its name.
    /// </summary>
    internal static int? GeForceTier(string gpu)
    {
        var m = GeForceModel(gpu);
        if (!m.Success) return null;

        int series = int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
        int model = m.Groups[3].Value[0] - '0';
        bool ti = m.Groups[4].Success;
        bool super = m.Groups[5].Success;
        const int low = QualityTiers.LowPreset;
        const int medium = QualityTiers.MediumPreset;
        const int high = QualityTiers.HighPreset;
        const int ultra = QualityTiers.UltraPreset;
        const int extreme = QualityTiers.ExtremePreset;
        int? tier = m.Groups[1].Value.Equals("GTX", StringComparison.OrdinalIgnoreCase)
            ? (series == 10 && model == 8 && ti ? medium : low)
            : (series, model) switch
            {
                (20, 6 or 7) => medium,
                (20, 8) => ti || super ? high : medium,
                (30, 5) => low,
                (30, 6) => medium,
                (30, 7) => high,
                (30, 8) => ti ? ultra : high,
                (30, 9) => ultra,
                (40, 5) => low,
                (40, 6) => ti ? high : medium,
                (40, 7) => ti ? ultra : high,
                (40, 8) => super ? extreme : ultra,
                (40, 9) => extreme,
                (50, 5) => medium,
                (50, 6) => high,
                (50, 7) => ti ? ultra : high,
                (50, 8 or 9) => extreme,
                _ => null,
            };

        return tier is { } t && gpu.Contains("Laptop", StringComparison.OrdinalIgnoreCase) ? Math.Max(t - 1, low) : tier;
    }

    /// <summary>
    /// The model in a GeForce's name: RTX or GTX, the series (two digits), the class (one digit), Ti and SUPER.
    /// </summary>
    static System.Text.RegularExpressions.Match GeForceModel(string gpu) =>
        System.Text.RegularExpressions.Regex.Match(gpu, @"(RTX|GTX)\s*(\d\d)(\d)0\s*(Ti)?\s*(SUPER)?",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// Whether <paramref name="gpu"/> can run DLSS frame generation (docs/render-post.md "DLSS frame generation"): a GeForce RTX 40 or later on
    /// Windows itself, not Wine. By the name alone: with hardware GPU scheduling off Streamline refuses it, and the game runs without.
    /// </summary>
    internal static bool RunsDlssFrameGeneration(string gpu)
    {
        if (!OperatingSystem.IsWindows() || SafePoint.Wine) return false;
        if (!gpu.Contains("GeForce RTX", StringComparison.OrdinalIgnoreCase)) return false;

        var m = GeForceModel(gpu);
        return m.Success && int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) >= 40;
    }

    /// <summary>
    /// Whether <paramref name="device"/> can run FSR 4 ML frame generation (docs/render-post.md "FSR 4 frame generation"): an AMD GPU with the
    /// required Vulkan features enabled and a 4.x ML provider offered by the library.
    /// </summary>
    static bool RunsFsr4FrameGeneration(VulkanDevice device)
    {
        if (device.IsSoftware || !device.HasFsr4FrameGenerationFeatures) return false;

        try
        {
            return FrameGeneration.TryLoadMl(device, out _, out _, out _);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// A Radeon's tier by its model ("AMD Radeon RX 460 Graphics"), matching the classes the tiers are meant for; null for any other name (the
    /// video memory decides).
    /// </summary>
    internal static int? RadeonTier(string gpu)
    {
        var m = System.Text.RegularExpressions.Regex.Match(gpu, @"RX\s*(\d{3,4})([MS])?\s*(XT|XTX|GRE)?",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success) return null;

        int model = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        bool mobile = m.Groups[2].Success || gpu.Contains("Laptop", StringComparison.OrdinalIgnoreCase);
        string suffix = m.Groups[3].Value;
        bool xt = suffix.Equals("XT", StringComparison.OrdinalIgnoreCase) || suffix.Equals("XTX", StringComparison.OrdinalIgnoreCase);
        bool gre = suffix.Equals("GRE", StringComparison.OrdinalIgnoreCase);
        const int low = QualityTiers.LowPreset;
        const int medium = QualityTiers.MediumPreset;
        const int high = QualityTiers.HighPreset;
        const int ultra = QualityTiers.UltraPreset;
        int? tier = model switch
        {
            < 600 => low,                                     // Polaris RX 460-590
            >= 5300 and <= 5500 => low,                       // RDNA 1 entry
            >= 5600 and <= 5700 => medium,                    // RDNA 1 mid
            >= 6400 and <= 6500 => low,                       // RDNA 2 entry
            6600 or 6650 => medium,
            6700 or 6750 => xt ? high : medium,
            >= 6800 and <= 6950 => high,
            7600 => medium,
            7700 or 7800 => high,
            7900 => gre ? high : ultra,
            9060 => medium,
            9070 => xt ? ultra : high,
            _ => null,
        };
        return tier is { } t && mobile ? Math.Max(t - 1, low) : tier;
    }

    /// <summary>
    /// Looks at the GPU the game would pick, the memory and the cores, and recommends a preset (<see cref="Recommend"/>).
    /// </summary>
    public static Report Probe()
    {
        long memoryMb = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >> 20;
        int cores = Environment.ProcessorCount;
        bool appleSilicon = OperatingSystem.IsMacOS() && RuntimeInformation.OSArchitecture == Architecture.Arm64;
        string gpu = "";
        bool integrated = appleSilicon;
        long videoMemoryMb = appleSilicon ? memoryMb : 0;
        string? problem = null;
        bool software = false, fsr4FrameGeneration = false;
        try
        {
            var options = new VulkanDeviceOptions { Validation = false, Gpu = GpuChoice.Asked(null, UserConfig.Load(readOnly: true).Gpu) };
            using var device = VulkanDevice.Create(options);
            gpu = device.DeviceName;
            software = device.IsSoftware;
            integrated = device.IsIntegrated;
            videoMemoryMb = (long)(device.DeviceLocalBytes() >> 20);
            fsr4FrameGeneration = RunsFsr4FrameGeneration(device);
        }
        catch (Exception e)
        {
            // No Vulkan (Metal-only Mac, a missing driver): the memory and the cores decide alone, but on Apple silicon Metal names the GPU.
            problem = e.Message;
        }

        if (gpu.Length == 0 && appleSilicon) gpu = MetalGpuName();
        bool apple = appleSilicon || gpu.StartsWith("Apple", StringComparison.Ordinal);
        // A software renderer's "video memory" is the system's: Potato, whatever it reports.
        string preset = software ? QualityTiers.PresetChoices[QualityTiers.PotatoPreset] : Recommend(integrated, apple, videoMemoryMb, memoryMb, cores, gpu);
        // An integrated GPU's device-local heap is a share of the system's memory, not memory of its own.
        string what = gpu.Length == 0 ? NoDevice(problem)
            : software ? $"{gpu} (software renderer: the CPU draws, not the graphics card; install or update its driver)"
            : integrated ? $"{gpu} (integrated)"
            : $"{gpu} ({videoMemoryMb / 1024.0:0.#} GB video memory)";
        string summary = $"{what}, {memoryMb / 1024.0:0.#} GB memory, {cores} threads: {preset}";
        return new(preset, summary, gpu, integrated, videoMemoryMb, memoryMb, cores, problem, software, RunsDlssFrameGeneration(gpu),
            fsr4FrameGeneration);
    }

    /// <summary>
    /// The Mac's default Metal device's name ("Apple M6"); empty where Metal is not built in or gives no device.
    /// </summary>
    static string MetalGpuName()
    {
#if MEITOU_METAL
#pragma warning disable CA1416
        try
        {
            ObjectiveC.LinkMetal();
            var device = MTLDevice.CreateSystemDefaultDevice();
            return device.NativePtr == IntPtr.Zero ? "" : device.Name.ToString() ?? "";
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return "";
        }
#pragma warning restore CA1416
#else
        return "";
#endif
    }

    /// <summary>
    /// The summary's GPU part without a Vulkan device. Off macOS (where Metal-only is normal) the reason is shown: the card is usually there with a
    /// driver that fails Vulkan, so "GPU not found" would blame the card.
    /// </summary>
    static string NoDevice(string? problem) => OperatingSystem.IsMacOS() || problem is null ? "GPU not found" : $"no Vulkan device: {problem}";

    /// <summary>
    /// Writes the probe's report as JSON to <paramref name="path"/> and logs its summary; returns the exit code, 0.
    /// </summary>
    public static int Write(string path)
    {
        var report = Probe();
        File.WriteAllText(path,
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        Console.WriteLine($"hardware  {report.Summary}");
        return 0;
    }
}