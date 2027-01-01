using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Meitou.Game.Rendering.Gpu.Core;
using Meitou.Game.Settings;
#if MEITOU_METAL
using SharpMetal.Metal;
using SharpMetal.ObjectiveCCore;
#endif

namespace Meitou.Game.Host;

/// <summary>
/// The quality preset that suits this computer (docs/launcher.md "Graphics"): looks at the GPU the game would pick (a headless Vulkan device), the
/// memory and the cores. <c>--recommend-preset &lt;file&gt;</c> writes it as JSON for the launcher's Detect button (no log, window or game files);
/// the game takes it itself on a first start (Program.ChooseFirstPreset).
/// </summary>
static class HardwareProbe
{
    /// <summary>
    /// What was found and the preset for it; <see cref="Summary"/> is the line the launcher shows. <see cref="Software"/>: the device is a software
    /// renderer (the CPU draws, docs/renderer-native.md "Which GPU"). <see cref="RayQueries"/>: the device offers ray queries, which the tiers
    /// that trace need (<see cref="QualityTiers.NeedsRayQueries"/>).
    /// </summary>
    public sealed record Report(string Preset, string Summary, string Gpu, bool Integrated, long VideoMemoryMb,
        long MemoryMb, int Cores, string? Problem, bool Software = false, bool RayQueries = false);

    /// <summary>
    /// The preset for the hardware. A judgement, not measured, but for the classes the tiers are meant for (<see cref="QualityTiers.LowPreset"/>):
    /// Apple silicon by its GPU (<see cref="AppleTier"/>); an integrated GPU, under 3 GB of video memory, under 8 GB of memory or under 4 cores is
    /// Low; a GeForce, a Radeon RX or an Arc by its model (<see cref="GeForceTier"/>, <see cref="RadeonTier"/>, <see cref="ArcTier"/>); any other
    /// card by its video memory (<see cref="VideoMemoryTier"/>); under 12 GB of memory or 6 cores is Medium at most; without
    /// <paramref name="rayQueries"/> no tier that traces (<see cref="WithoutRayQueries"/>).
    /// </summary>
    public static string Recommend(bool integrated, bool apple, long videoMemoryMb, long memoryMb, int cores, string gpu = "",
        bool rayQueries = true)
    {
        var names = QualityTiers.PresetChoices;   // Low, Medium, High, Ultra, Extreme
        if (apple) return names[AppleTier(gpu, memoryMb)];
        if (integrated || videoMemoryMb < 3 * 1024 || memoryMb < 8 * 1024 || cores < 4) return names[QualityTiers.LowPreset];

        int tier = GeForceTier(gpu) ?? RadeonTier(gpu) ?? ArcTier(gpu) ?? VideoMemoryTier(videoMemoryMb, rayQueries);
        if (memoryMb < 12 * 1024 || cores < 6) tier = Math.Min(tier, QualityTiers.MediumPreset);
        return names[rayQueries ? tier : WithoutRayQueries(tier)];
    }

    /// <summary>
    /// The tier of a card not known by its model, by its video memory: under 6 GB Medium, under 12 GB High, under 24 GB Ultra, else Extreme.
    /// Without <paramref name="rayQueries"/> Medium at most: the cards that lack them are older than the classes High is meant for, whatever
    /// their memory (a 12 GB GTX Titan X, a 16 GB Radeon VII).
    /// </summary>
    static int VideoMemoryTier(long videoMemoryMb, bool rayQueries)
    {
        int tier = videoMemoryMb < 6 * 1024 ? QualityTiers.MediumPreset
            : videoMemoryMb < 12 * 1024 ? QualityTiers.HighPreset
            : videoMemoryMb < 24 * 1024 ? QualityTiers.UltraPreset
            : QualityTiers.ExtremePreset;

        return rayQueries ? tier : Math.Min(tier, QualityTiers.MediumPreset);
    }

    /// <summary>
    /// <paramref name="tier"/> on a device without ray queries: the highest tier up to it whose switches need none
    /// (<see cref="QualityTiers.NeedsRayQueries"/>), as the launcher benchmark leaves those tiers out there.
    /// </summary>
    static int WithoutRayQueries(int tier)
    {
        while (tier > QualityTiers.LowPreset && QualityTiers.NeedsRayQueries(tier)) tier--;

        return tier;
    }

    /// <summary>
    /// An Apple-silicon Mac's tier: its GPU's (<see cref="AppleGpuTiers"/>), under 12 GB of memory Medium at most, under 8 GB Low; a GPU name
    /// Metal did not give (or not an Apple chip's) goes by the memory alone: Medium from 16 GB, else Low.
    /// </summary>
    static int AppleTier(string gpu, long memoryMb)
    {
        if (memoryMb < 8 * 1024) return QualityTiers.LowPreset;
        if (AppleGpuTiers.Score(gpu) is not { } score)
            return memoryMb >= 16 * 1024 ? QualityTiers.MediumPreset : QualityTiers.LowPreset;

        int tier = AppleGpuTiers.Tier(score, AppleGpuTiers.TracesInHardware(gpu));
        return memoryMb < 12 * 1024 ? Math.Min(tier, QualityTiers.MediumPreset) : tier;
    }

    /// <summary>
    /// A GeForce's tier by its model ("NVIDIA GeForce RTX 4070 Ti SUPER"), from its place against the classes the tiers are meant for; null for
    /// any other name or a series not listed (the video memory decides). A GTX has no ray tracing, and one of three digits (the 900 series and
    /// before) is Low; a laptop GPU sits a class under its name.
    /// </summary>
    internal static int? GeForceTier(string gpu)
    {
        // A GTX of three digits (the 900 series and before) is older than the first class: its video memory would place a 6 GB GTX 980 Ti at High.
        if (Regex.IsMatch(gpu, @"GTX\s*\d\d\d(?!\d)", RegexOptions.IgnoreCase)) return QualityTiers.LowPreset;

        var m = Regex.Match(gpu, @"(RTX|GTX)\s*(\d\d)(\d)0\s*(Ti)?\s*(SUPER)?", RegexOptions.IgnoreCase);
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
    /// A Radeon RX's tier by its model ("AMD Radeon RX 7900 XTX", RADV's "AMD Radeon RX 6700 XT (RADV NAVI22)"), from its place against the
    /// GeForce classes the tiers are meant for (<see cref="GeForceTier"/>); null for any other name or a series not listed (the video memory
    /// decides, which would place an 8 GB RX 580 at High). The RX 400 and 500 series and the RX Vega are Low; a tier that traces (Ultra) only
    /// where the card's ray tracing keeps up with that class's, not its rasterising alone (an RX 7900 XTX, an RX 9070 XT; an RX 6900 XT is
    /// High); a laptop GPU (M or S after the number) sits a class under its name.
    /// </summary>
    internal static int? RadeonTier(string gpu)
    {
        if (Regex.IsMatch(gpu, @"\bRX\s*(Vega|[45]\d0(?!\d))", RegexOptions.IgnoreCase)) return QualityTiers.LowPreset;

        var m = Regex.Match(gpu, @"\bRX\s*(\d)(\d)(\d)0(M|S)?\s*(XTX|XT)?", RegexOptions.IgnoreCase);
        if (!m.Success) return null;

        // The model is the second digit (RX 6700), in the RX 9000 series the third (RX 9070).
        int series = m.Groups[1].Value[0] - '0';
        int model = m.Groups[series == 9 ? 3 : 2].Value[0] - '0';
        bool xt = m.Groups[5].Success;
        bool xtx = m.Groups[5].Value.Equals("XTX", StringComparison.OrdinalIgnoreCase);
        const int low = QualityTiers.LowPreset;
        const int medium = QualityTiers.MediumPreset;
        const int high = QualityTiers.HighPreset;
        const int ultra = QualityTiers.UltraPreset;
        int? tier = (series, model) switch
        {
            (5, 5) => low,
            (5, 6 or 7) => medium,
            (6, 4 or 5) => low,
            (6, 6) => medium,
            (6, 7) => xt ? high : medium,
            (6, 8 or 9) => high,
            (7, 6) => medium,
            (7, 7 or 8) => high,
            (7, 9) => xtx ? ultra : high,
            (9, 6) => xt ? high : medium,
            (9, 7) => xt ? ultra : high,
            _ => null,
        };

        return tier is { } t && m.Groups[4].Success ? Math.Max(t - 1, low) : tier;
    }

    /// <summary>
    /// An Intel Arc card's tier by its model ("Intel(R) Arc(TM) A770 Graphics", "Intel(R) Arc(TM) B580 Graphics"): the A5, A7 and B5 cards are
    /// Medium (about an RTX 3060), the A3 and every laptop GPU (M after the number) Low; null for any other name (the video memory decides,
    /// which would place a 16 GB A770 at Ultra).
    /// </summary>
    internal static int? ArcTier(string gpu)
    {
        var m = Regex.Match(gpu, @"\bArc\S*\s+[AB](\d)\d0(M)?", RegexOptions.IgnoreCase);
        if (!m.Success) return null;

        bool laptop = m.Groups[2].Success;
        return !laptop && m.Groups[1].Value[0] >= '5' ? QualityTiers.MediumPreset : QualityTiers.LowPreset;
    }

    /// <summary>
    /// Looks at the GPU the game would pick (<paramref name="askedGpu"/>: the one asked for, <see cref="GpuChoice.Asked"/>; null: automatic), the
    /// memory and the cores, and recommends a preset (<see cref="Recommend"/>).
    /// </summary>
    public static Report Probe(string? askedGpu)
    {
        long memoryMb = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >> 20;
        int cores = Environment.ProcessorCount;
        bool appleSilicon = OperatingSystem.IsMacOS() && RuntimeInformation.OSArchitecture == Architecture.Arm64;
        string gpu = "";
        bool integrated = appleSilicon;
        long videoMemoryMb = appleSilicon ? memoryMb : 0;
        string? problem = null;
        bool software = false;
        bool rayQueries = false;
        try
        {
            var options = new VulkanDeviceOptions { Validation = false, Gpu = askedGpu };
            using var device = VulkanDevice.Create(options);
            gpu = device.DeviceName;
            software = device.IsSoftware;
            integrated = device.IsIntegrated;
            videoMemoryMb = (long)(device.DeviceLocalBytes() >> 20);
            rayQueries = device.OffersRayQuery;
        }
        catch (Exception e)
        {
            // No Vulkan (Metal-only Mac, a missing driver): the memory and the cores decide alone, but on Apple silicon Metal names the GPU.
            problem = e.Message;
        }

        if (gpu.Length == 0 && appleSilicon) gpu = MetalGpuName();
        bool apple = appleSilicon || gpu.StartsWith("Apple", StringComparison.Ordinal);
        // A software renderer's "video memory" is the system's: Low, whatever it reports.
        string preset = software ? QualityTiers.PresetChoices[QualityTiers.LowPreset]
            : Recommend(integrated, apple, videoMemoryMb, memoryMb, cores, gpu, rayQueries);
        string what = GpuSummary(gpu, software, integrated, videoMemoryMb, rayQueries || apple, problem);
        string summary = $"{what}, {memoryMb / 1024.0:0.#} GB memory, {cores} threads: {preset}";
        return new(preset, summary, gpu, integrated, videoMemoryMb, memoryMb, cores, problem, software, rayQueries);
    }

    /// <summary>
    /// The summary's GPU part: its name with what decided (a software renderer, integrated, else its video memory and, when it has no ray
    /// queries, that); without a device <see cref="NoDevice"/>'s.
    /// </summary>
    static string GpuSummary(string gpu, bool software, bool integrated, long videoMemoryMb, bool traces, string? problem)
    {
        if (gpu.Length == 0) return NoDevice(problem);
        if (software) return $"{gpu} (software renderer: the CPU draws, not the graphics card; install or update its driver)";

        // An integrated GPU's device-local heap is a share of the system's memory, not memory of its own.
        if (integrated) return $"{gpu} (integrated)";

        return $"{gpu} ({videoMemoryMb / 1024.0:0.#} GB video memory{(traces ? "" : ", no ray tracing")})";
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
        var report = Probe(GpuChoice.Asked(null, UserConfig.Load().Gpu));
        File.WriteAllText(path,
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        Console.WriteLine($"hardware  {report.Summary}");
        return 0;
    }
}