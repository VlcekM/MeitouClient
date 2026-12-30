using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Meitou.Game.Rendering.Gpu.Core;
using Silk.NET.Vulkan;

namespace Meitou.Game.Rendering.Gpu;

/// <summary>
/// Serialisable snapshot of <c>VK_KHR_pipeline_executable_properties</c> metrics captured during a Vulkan run.
/// </summary>
public sealed class PipelineExecutableReport
{
    /// <summary>
    /// Format schema version.
    /// </summary>
    public int Schema { get; set; } = 1;

    /// <summary>
    /// Vulkan physical device name.
    /// </summary>
    public string DeviceName { get; set; } = "";

    /// <summary>
    /// Vulkan driver name and info string.
    /// </summary>
    public string DriverName { get; set; } = "";

    /// <summary>
    /// Whether the capturing driver is Mesa RADV (where <see cref="PipelineExecutableEntry.Aco"/> is populated).
    /// </summary>
    public bool IsRadv { get; set; }

    /// <summary>
    /// Whether the capturing driver is NVIDIA's proprietary driver (raw stats only; <c>Local Memory Size</c> carries a sentinel).
    /// </summary>
    public bool IsNvidia { get; set; }

    /// <summary>
    /// UTC timestamp when the snapshot was produced.
    /// </summary>
    public string CapturedAtUtc { get; set; } = "";

    /// <summary>
    /// Captured pipelines, sorted deterministically by kind, name and program.
    /// </summary>
    public List<PipelineExecutableRecord> Pipelines { get; set; } = [];
}

/// <summary>
/// Executable metrics captured for a single Vulkan pipeline.
/// </summary>
public sealed class PipelineExecutableRecord
{
    /// <summary>
    /// Display name of the pipeline (or program name when unnamed).
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// Source shader program name.
    /// </summary>
    public string Program { get; set; } = "";

    /// <summary>
    /// Deterministic state/variant identifier separating distinct pipelines that share the same label and program (empty when unspecified).
    /// </summary>
    public string Variant { get; set; } = "";

    /// <summary>
    /// Pipeline kind: <c>"graphics"</c> or <c>"compute"</c>.
    /// </summary>
    public string Kind { get; set; } = "";

    /// <summary>
    /// Compilation path that built this handle (<c>"monolithic"</c>, <c>"gpl-fast-link"</c> or <c>"gpl-lto"</c>).
    /// </summary>
    public string CompilationMode { get; set; } = PipelineExecutableMetrics.MonolithicMode;

    /// <summary>
    /// Driver executables inside this pipeline (typically one for compute, vertex + fragment for graphics).
    /// </summary>
    public List<PipelineExecutableEntry> Executables { get; set; } = [];
}

/// <summary>
/// Properties and statistics for one executable stage inside a pipeline.
/// </summary>
public sealed class PipelineExecutableEntry
{
    /// <summary>
    /// Vulkan shader stage flags represented by this executable.
    /// </summary>
    public string Stages { get; set; } = "";

    /// <summary>
    /// Driver-reported executable name.
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// Driver-reported executable description.
    /// </summary>
    public string Description { get; set; } = "";

    /// <summary>
    /// Subgroup (wave) size compiled for this executable.
    /// </summary>
    public uint SubgroupSize { get; set; }

    /// <summary>
    /// Typed RADV/ACO metrics; null on non-RADV drivers so vendor-specific schemas are never misinterpreted.
    /// </summary>
    public AcoExecutableStats? Aco { get; set; }

    /// <summary>
    /// Raw driver-reported statistics preserved verbatim for every vendor.
    /// </summary>
    public List<PipelineRawStatistic> RawStats { get; set; } = [];
}

/// <summary>
/// One driver-reported statistic entry from <c>vkGetPipelineExecutableStatisticsKHR</c>.
/// </summary>
public sealed class PipelineRawStatistic
{
    /// <summary>
    /// Statistic name reported by the driver.
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// Statistic description reported by the driver.
    /// </summary>
    public string Description { get; set; } = "";

    /// <summary>
    /// Value encoding: <c>"bool32"</c>, <c>"int64"</c>, <c>"uint64"</c> or <c>"float64"</c>.
    /// </summary>
    public string Format { get; set; } = "";

    /// <summary>
    /// Invariant string form of the statistic value.
    /// </summary>
    public string Value { get; set; } = "";

    /// <summary>
    /// Exact unsigned 64-bit value when <see cref="Format"/> is <c>"uint64"</c>; null otherwise.
    /// </summary>
    public ulong? Uint64Value { get; set; }
}

/// <summary>
/// Typed representation of the 26 <c>uint64</c> statistics exposed by Mesa RADV via <c>VK_KHR_pipeline_executable_properties</c>.
/// Does not include <c>ACO_DEBUG=perfinfo</c>'s floating-point resource-demand metrics (<c>vmem_usage</c>, <c>lds_usage</c> cycle demand,
/// <c>valu_usage</c>, <c>parallelism</c>, etc.) or per-instruction cycle annotations.
/// </summary>
public sealed class AcoExecutableStats
{
    /// <summary>
    /// Driver pipeline hash used by RGP (0 on GPL-linked pipelines).
    /// </summary>
    public ulong? DriverPipelineHash { get; set; }

    /// <summary>
    /// Allocated scalar registers per subgroup.
    /// </summary>
    public ulong? Sgprs { get; set; }

    /// <summary>
    /// Allocated vector registers per subgroup.
    /// </summary>
    public ulong? Vgprs { get; set; }

    /// <summary>
    /// Scalar registers used before instruction scheduling.
    /// </summary>
    public ulong? PreSchedSgprs { get; set; }

    /// <summary>
    /// Vector registers used before instruction scheduling.
    /// </summary>
    public ulong? PreSchedVgprs { get; set; }

    /// <summary>
    /// Spilled scalar registers per subgroup.
    /// </summary>
    public ulong? SpilledSgprs { get; set; }

    /// <summary>
    /// Spilled vector registers per subgroup.
    /// </summary>
    public ulong? SpilledVgprs { get; set; }

    /// <summary>
    /// Compiled code size in bytes.
    /// </summary>
    public ulong? CodeSize { get; set; }

    /// <summary>
    /// Shared memory (LDS) allocated per workgroup in bytes.
    /// </summary>
    public ulong? LdsSize { get; set; }

    /// <summary>
    /// Private scratch memory per subgroup in bytes.
    /// </summary>
    public ulong? ScratchSize { get; set; }

    /// <summary>
    /// Maximum resident subgroups (waves) per SIMD unit.
    /// </summary>
    public ulong? SubgroupsPerSimd { get; set; }

    /// <summary>
    /// Combined input slots reserved for the shader (including merged stages).
    /// </summary>
    public ulong? CombinedInputs { get; set; }

    /// <summary>
    /// Combined output slots reserved for the shader (including merged stages).
    /// </summary>
    public ulong? CombinedOutputs { get; set; }

    /// <summary>
    /// CRC32 hash of code and constant data.
    /// </summary>
    public ulong? Hash { get; set; }

    /// <summary>
    /// Total hardware instruction count.
    /// </summary>
    public ulong? Instructions { get; set; }

    /// <summary>
    /// Copy instructions generated for pseudo-instructions.
    /// </summary>
    public ulong? Copies { get; set; }

    /// <summary>
    /// Branch instruction count.
    /// </summary>
    public ulong? Branches { get; set; }

    /// <summary>
    /// Rounded estimated issue plus stall cycles (matches <c>ACO_DEBUG=perfinfo</c> <c>latency</c> rounded to an integer).
    /// </summary>
    public ulong? Latency { get; set; }

    /// <summary>
    /// Estimated busy cycles to execute one wave.
    /// </summary>
    public ulong? InverseThroughput { get; set; }

    /// <summary>
    /// Number of VMEM clauses (including 1-instruction clauses).
    /// </summary>
    public ulong? VmemClause { get; set; }

    /// <summary>
    /// Number of SMEM clauses (including 1-instruction clauses).
    /// </summary>
    public ulong? SmemClause { get; set; }

    /// <summary>
    /// Number of VALU instructions.
    /// </summary>
    public ulong? Valu { get; set; }

    /// <summary>
    /// Number of SALU instructions.
    /// </summary>
    public ulong? Salu { get; set; }

    /// <summary>
    /// Number of VMEM instructions.
    /// </summary>
    public ulong? Vmem { get; set; }

    /// <summary>
    /// Number of SMEM instructions.
    /// </summary>
    public ulong? Smem { get; set; }

    /// <summary>
    /// Number of VOPD instructions.
    /// </summary>
    public ulong? Vopd { get; set; }

    /// <summary>
    /// Whether any SGPRs spilled, VGPRs spilled or scratch memory was allocated.
    /// </summary>
    [JsonIgnore]
    public bool HasSpills => (SpilledSgprs ?? 0) > 0 || (SpilledVgprs ?? 0) > 0 || (ScratchSize ?? 0) > 0;
}

/// <summary>
/// Thread-safe collector and reporter for <c>VK_KHR_pipeline_executable_properties</c> metrics (RADV/ACO typed fields plus verbatim raw stats
/// for every supporting vendor).
/// </summary>
public sealed unsafe class PipelineExecutableMetrics
{
    #region Constants and state

    /// <summary>
    /// Compilation mode label for monolithic pipelines.
    /// </summary>
    public const string MonolithicMode = "monolithic";

    /// <summary>
    /// Compilation mode label for fast-linked graphics pipeline library handles.
    /// </summary>
    public const string GplFastLinkMode = "gpl-fast-link";

    /// <summary>
    /// Compilation mode label for monolithic pipelines re-linked after GPL fast-link.
    /// </summary>
    public const string GplLtoMode = "gpl-lto";

    /// <summary>
    /// Environment variable enabling in-process shader metrics (<c>1</c> prints a summary on dispose; a file path also writes JSON).
    /// </summary>
    public const string EnvironmentVariable = "MEITOU_PIPELINE_STATS";

    /// <summary>
    /// JSON serializer options for deterministic sidecar reports.
    /// </summary>
    static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Device owning the captured pipelines.
    /// </summary>
    readonly VulkanDevice _device;

    /// <summary>
    /// Guards <see cref="_records"/> (pipeline creation runs concurrently under <see cref="PipelineLibrary.Prepare"/>).
    /// </summary>
    readonly object _gate = new();

    /// <summary>
    /// Latest captured record per <c>(Kind, Name, Program, Variant)</c> so distinct state variants never overwrite each other while later LTO
    /// replacements update their matching variant in place.
    /// </summary>
    readonly Dictionary<(string Kind, string Name, string Program, string Variant), PipelineExecutableRecord> _records = [];

    #endregion

    #region Construction and recording

    /// <summary>
    /// Creates a collector bound to <paramref name="device"/>.
    /// </summary>
    public PipelineExecutableMetrics(VulkanDevice device) => _device = device;

    /// <summary>
    /// Number of distinct pipelines recorded so far.
    /// </summary>
    public int Count
    {
        get
        {
            lock (_gate) return _records.Count;
        }
    }

    /// <summary>
    /// Reads <see cref="EnvironmentVariable"/> via <see cref="ParseEnvironmentValue"/>.
    /// </summary>
    public static (bool Enabled, string? OutputPath) FromEnvironment() =>
        ParseEnvironmentValue(Environment.GetEnvironmentVariable(EnvironmentVariable));

    /// <summary>
    /// Parses a <see cref="EnvironmentVariable"/> value: falsy disables, truthy enables console summary, any other value enables and names the
    /// JSON output path.
    /// </summary>
    internal static (bool Enabled, string? OutputPath) ParseEnvironmentValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return (false, null);

        string trimmed = value.Trim();
        string lower = trimmed.ToLowerInvariant();
        if (lower is "0" or "off" or "false") return (false, null);
        if (lower is "1" or "on" or "true") return (true, null);
        return (true, trimmed);
    }

    /// <summary>
    /// Adds or replaces <paramref name="record"/> under its <c>(Kind, Name, Program, Variant)</c> key.
    /// </summary>
    public void Add(PipelineExecutableRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_gate) _records[(record.Kind, record.Name, record.Program, record.Variant)] = record;
    }

    /// <summary>
    /// Captures metrics from <paramref name="pipeline"/> and stores the record when supported.
    /// </summary>
    public PipelineExecutableRecord? Record(Pipeline pipeline, string name, string program, string kind,
        string compilationMode = MonolithicMode) =>
        Record(pipeline, name, program, kind, compilationMode, "");

    /// <summary>
    /// Captures metrics from <paramref name="pipeline"/> under <paramref name="variant"/> and stores the record when supported.
    /// </summary>
    public PipelineExecutableRecord? Record(Pipeline pipeline, string name, string program, string kind,
        string compilationMode, string variant)
    {
        var record = Capture(_device, pipeline, name, program, kind, compilationMode, variant);
        if (record is not null) Add(record);
        return record;
    }

    /// <summary>
    /// Produces a deterministically sorted report snapshot of all recorded pipelines.
    /// </summary>
    public PipelineExecutableReport Snapshot()
    {
        List<PipelineExecutableRecord> pipelines;
        lock (_gate)
        {
            pipelines = _records.Values
                .OrderBy(r => r.Kind, StringComparer.Ordinal)
                .ThenBy(r => r.Name, StringComparer.Ordinal)
                .ThenBy(r => r.Program, StringComparer.Ordinal)
                .ThenBy(r => r.Variant, StringComparer.Ordinal)
                .ToList();
        }

        return new PipelineExecutableReport
        {
            DeviceName = _device.DeviceName,
            DriverName = _device.DriverName,
            IsRadv = _device.IsRadv,
            IsNvidia = _device.IsNvidiaDriver,
            CapturedAtUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            Pipelines = pipelines,
        };
    }

    #endregion

    #region Vulkan capture and parsing

    /// <summary>
    /// Builds a deterministic, cross-process-stable variant key covering every equality-relevant field of <paramref name="desc"/> plus
    /// <paramref name="fragmentOverride"/>.
    /// </summary>
    internal static string GraphicsVariantKey(in GraphicsPipelineDesc desc, bool fragmentOverride = false)
    {
        var t = desc.Targets;
        var b = desc.Blend;
        string canonical = string.Create(CultureInfo.InvariantCulture,
            $"v={desc.Vertex}|topo={desc.Topology}|c={t.Colour}|e1={t.Extra}|e2={t.Extra2}|e3={t.Extra3}|d={t.Depth}|s={t.Samples}" +
            $"|vrs={t.ShadingRate}|be={b.Enable}|bs={b.Src}|bd={b.Dst}|bc={b.ColourOp}|ba={b.AlphaOp}|bas={b.AlphaSrc}|bad={b.AlphaDst}" +
            $"|mask={desc.ColourMask}|poly={desc.Polygon}|a2c={desc.AlphaToCoverage}|dc={desc.DepthClamp}|fo={fragmentOverride}");
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)).AsSpan(0, 4)).ToLowerInvariant();
        string suffix = fragmentOverride ? "/frag-override" : "";
        return $"{t.Colour}+{t.Depth}/s{t.Samples}{suffix}#{hash}";
    }

    /// <summary>
    /// Builds a deterministic variant key for a compute pipeline from its required subgroup size and optional logical shader specialization.
    /// </summary>
    internal static string ComputeVariantKey(uint requiredSubgroupSize, string? specialization = null)
    {
        string sg = requiredSubgroupSize == 0
            ? "sg=auto"
            : string.Create(CultureInfo.InvariantCulture, $"sg={requiredSubgroupSize}");
        return string.IsNullOrWhiteSpace(specialization) ? sg : $"{sg},{specialization.Trim()}";
    }

    /// <summary>
    /// Queries <c>VK_KHR_pipeline_executable_properties</c> for <paramref name="pipeline"/>; returns null when the device lacks the extension or
    /// the handle is empty. Safe to call outside locks.
    /// </summary>
    public static PipelineExecutableRecord? Capture(VulkanDevice device, Pipeline pipeline, string name, string program, string kind,
        string compilationMode = MonolithicMode) =>
        Capture(device, pipeline, name, program, kind, compilationMode, "");

    /// <summary>
    /// Queries <c>VK_KHR_pipeline_executable_properties</c> for <paramref name="pipeline"/> under <paramref name="variant"/>; returns null when
    /// the device lacks the extension or the handle is empty. Safe to call outside locks.
    /// </summary>
    public static PipelineExecutableRecord? Capture(VulkanDevice device, Pipeline pipeline, string name, string program, string kind,
        string compilationMode, string variant)
    {
        var ext = device.PipelineExecutableProperties;
        if (!device.HasPipelineExecutableProperties || ext is null || pipeline.Handle == 0) return null;

        var pi = new PipelineInfoKHR { SType = StructureType.PipelineInfoKhr, Pipeline = pipeline };
        uint execCount = 0;
        if (ext.GetPipelineExecutableProperties(device.Device, in pi, ref execCount, null) != Result.Success || execCount == 0)
            return null;

        var execs = new PipelineExecutablePropertiesKHR[execCount];
        for (int i = 0; i < execs.Length; i++) execs[i].SType = StructureType.PipelineExecutablePropertiesKhr;
        fixed (PipelineExecutablePropertiesKHR* pExecs = execs)
        {
            if (ext.GetPipelineExecutableProperties(device.Device, in pi, ref execCount, pExecs) != Result.Success)
                return null;
        }

        var record = new PipelineExecutableRecord
        {
            Name = name,
            Program = program,
            Kind = kind,
            Variant = variant,
            CompilationMode = compilationMode,
            Executables = new List<PipelineExecutableEntry>((int)execCount),
        };

        for (uint e = 0; e < execCount; e++)
            record.Executables.Add(CaptureExecutable(device, ext, pipeline, e, ref execs[e]));

        return record;
    }

    /// <summary>
    /// Captures properties and statistics for executable index <paramref name="index"/>.
    /// </summary>
    static PipelineExecutableEntry CaptureExecutable(VulkanDevice device, Silk.NET.Vulkan.Extensions.KHR.KhrPipelineExecutableProperties ext,
        Pipeline pipeline, uint index, ref PipelineExecutablePropertiesKHR props)
    {
        string execName;
        string execDesc;
        fixed (PipelineExecutablePropertiesKHR* pProps = &props)
        {
            execName = DecodeUtf8(new ReadOnlySpan<byte>(pProps->Name, 256));
            execDesc = DecodeUtf8(new ReadOnlySpan<byte>(pProps->Description, 256));
        }

        var rawStats = CaptureStats(device, ext, pipeline, index);
        return new PipelineExecutableEntry
        {
            Stages = props.Stages.ToString(),
            Name = execName,
            Description = execDesc,
            SubgroupSize = props.SubgroupSize,
            Aco = ParseRadvStats(rawStats, device.IsRadv),
            RawStats = rawStats,
        };
    }

    /// <summary>
    /// Queries all driver-reported statistics for one executable.
    /// </summary>
    static List<PipelineRawStatistic> CaptureStats(VulkanDevice device, Silk.NET.Vulkan.Extensions.KHR.KhrPipelineExecutableProperties ext,
        Pipeline pipeline, uint index)
    {
        var info = new PipelineExecutableInfoKHR
        {
            SType = StructureType.PipelineExecutableInfoKhr,
            Pipeline = pipeline,
            ExecutableIndex = index,
        };
        uint count = 0;
        if (ext.GetPipelineExecutableStatistic(device.Device, in info, ref count, null) != Result.Success || count == 0)
            return [];

        var stats = new PipelineExecutableStatisticKHR[count];
        for (int i = 0; i < stats.Length; i++) stats[i].SType = StructureType.PipelineExecutableStatisticKhr;
        fixed (PipelineExecutableStatisticKHR* pStats = stats)
        {
            if (ext.GetPipelineExecutableStatistic(device.Device, in info, ref count, pStats) != Result.Success)
                return [];
        }

        var list = new List<PipelineRawStatistic>((int)count);
        for (uint s = 0; s < count; s++)
            list.Add(ConvertStatistic(ref stats[s]));

        return list;
    }

    /// <summary>
    /// Converts one native Vulkan statistic struct into a managed <see cref="PipelineRawStatistic"/>.
    /// </summary>
    static PipelineRawStatistic ConvertStatistic(ref PipelineExecutableStatisticKHR stat)
    {
        string statName;
        string statDesc;
        fixed (PipelineExecutableStatisticKHR* pStat = &stat)
        {
            statName = DecodeUtf8(new ReadOnlySpan<byte>(pStat->Name, 256));
            statDesc = DecodeUtf8(new ReadOnlySpan<byte>(pStat->Description, 256));
        }

        var (format, value, u64) = stat.Format switch
        {
            PipelineExecutableStatisticFormatKHR.Bool32Khr =>
                ("bool32", stat.Value.B32.Value != 0 ? "true" : "false", (ulong?)null),
            PipelineExecutableStatisticFormatKHR.Int64Khr =>
                ("int64", stat.Value.I64.ToString(CultureInfo.InvariantCulture), (ulong?)null),
            PipelineExecutableStatisticFormatKHR.Uint64Khr =>
                ("uint64", stat.Value.U64.ToString(CultureInfo.InvariantCulture), (ulong?)stat.Value.U64),
            PipelineExecutableStatisticFormatKHR.Float64Khr =>
                ("float64", stat.Value.F64.ToString("G17", CultureInfo.InvariantCulture), (ulong?)null),
            _ => (stat.Format.ToString(), "", (ulong?)null),
        };
        return new PipelineRawStatistic
        {
            Name = statName,
            Description = statDesc,
            Format = format,
            Value = value,
            Uint64Value = u64,
        };
    }

    /// <summary>
    /// Decodes a null-terminated UTF-8 fixed byte buffer safely (tolerates buffers with no terminator).
    /// </summary>
    internal static string DecodeUtf8(ReadOnlySpan<byte> bytes)
    {
        int len = bytes.IndexOf((byte)0);
        if (len < 0) len = bytes.Length;
        return len == 0 ? "" : Encoding.UTF8.GetString(bytes[..len]);
    }

    /// <summary>
    /// Maps RADV's 26 <c>uint64</c> statistics to <see cref="AcoExecutableStats"/>. Returns null on non-RADV drivers so vendor-specific schemas
    /// (such as NVIDIA's packed <c>Local Memory Size</c> sentinel) are never misinterpreted.
    /// </summary>
    internal static AcoExecutableStats? ParseRadvStats(IReadOnlyList<PipelineRawStatistic> rawStats, bool isRadv)
    {
        if (!isRadv || rawStats.Count == 0) return null;

        var aco = new AcoExecutableStats();
        bool matched = false;
        foreach (var stat in rawStats)
        {
            if (stat.Uint64Value is not { } v) continue;

            switch (stat.Name)
            {
                case "Driver pipeline hash": aco.DriverPipelineHash = v; matched = true; break;
                case "SGPRs": aco.Sgprs = v; matched = true; break;
                case "VGPRs": aco.Vgprs = v; matched = true; break;
                case "Pre-Sched SGPRs": aco.PreSchedSgprs = v; matched = true; break;
                case "Pre-Sched VGPRs": aco.PreSchedVgprs = v; matched = true; break;
                case "Spilled SGPRs": aco.SpilledSgprs = v; matched = true; break;
                case "Spilled VGPRs": aco.SpilledVgprs = v; matched = true; break;
                case "Code size": aco.CodeSize = v; matched = true; break;
                case "LDS size": aco.LdsSize = v; matched = true; break;
                case "Scratch size": aco.ScratchSize = v; matched = true; break;
                case "Subgroups per SIMD": aco.SubgroupsPerSimd = v; matched = true; break;
                case "Combined inputs": aco.CombinedInputs = v; matched = true; break;
                case "Combined outputs": aco.CombinedOutputs = v; matched = true; break;
                case "Hash": aco.Hash = v; matched = true; break;
                case "Instructions": aco.Instructions = v; matched = true; break;
                case "Copies": aco.Copies = v; matched = true; break;
                case "Branches": aco.Branches = v; matched = true; break;
                case "Latency": aco.Latency = v; matched = true; break;
                case "Inverse Throughput": aco.InverseThroughput = v; matched = true; break;
                case "VMEM Clause": aco.VmemClause = v; matched = true; break;
                case "SMEM Clause": aco.SmemClause = v; matched = true; break;
                case "VALU": aco.Valu = v; matched = true; break;
                case "SALU": aco.Salu = v; matched = true; break;
                case "VMEM": aco.Vmem = v; matched = true; break;
                case "SMEM": aco.Smem = v; matched = true; break;
                case "VOPD": aco.Vopd = v; matched = true; break;
            }
        }

        return matched ? aco : null;
    }

    #endregion

    #region Persistence, summary and diff

    /// <summary>
    /// Returns the sidecar shader-metrics path beside a benchmark JSON file (<c>&lt;stem&gt;.shaders.json</c>).
    /// </summary>
    public static string SidecarPath(string benchJsonPath) => Path.ChangeExtension(benchJsonPath, null) + ".shaders.json";

    /// <summary>
    /// Deletes any stale sidecar file beside <paramref name="benchJsonPath"/> before writing a new benchmark result.
    /// </summary>
    public static void InvalidateSidecar(string benchJsonPath)
    {
        string sidecar = SidecarPath(benchJsonPath);
        if (File.Exists(sidecar)) File.Delete(sidecar);
    }

    /// <summary>
    /// Saves <paramref name="report"/> atomically as indented JSON (temp file + rename in the destination directory), creating parent directories
    /// if needed and deleting the temp file on failure.
    /// </summary>
    public static void Save(PipelineExecutableReport report, string path)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string full = Path.GetFullPath(path);
        string? dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        string json = JsonSerializer.Serialize(report, JsonOptions);
        string tmp = $"{full}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, json);
            File.Move(tmp, full, overwrite: true);
        }
        catch
        {
            TryDeleteTemp(tmp);
            throw;
        }
    }

    /// <summary>
    /// Best-effort cleanup of an uncommitted temporary report file.
    /// </summary>
    static void TryDeleteTemp(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Loads a report written by <see cref="Save"/>.
    /// </summary>
    public static PipelineExecutableReport Load(string path) =>
        JsonSerializer.Deserialize<PipelineExecutableReport>(File.ReadAllText(path), JsonOptions)
        ?? throw new InvalidDataException($"{path} is not a pipeline executable report");

    /// <summary>
    /// Writes a concise summary table of captured shader metrics to <paramref name="w"/>.
    /// </summary>
    public static void PrintSummary(PipelineExecutableReport report, TextWriter w)
    {
        w.WriteLine();
        w.WriteLine($"shaders   {report.DeviceName} ({report.DriverName}), {report.Pipelines.Count} pipelines " +
            "(VK_KHR_pipeline_executable_properties)");
        if (report.Pipelines.Count == 0) return;

        if (!report.IsRadv)
        {
            PrintNonRadvSummary(report, w);
            return;
        }

        var rows = FlattenRadv(report);
        if (rows.Count == 0) return;

        int spills = rows.Count(r => r.Aco.HasSpills);
        if (spills > 0) w.WriteLine($"warning   {spills} executable(s) report register spills or scratch allocation");

        var sorted = rows
            .OrderByDescending(r => r.Aco.HasSpills)
            .ThenBy(r => r.Aco.SubgroupsPerSimd ?? ulong.MaxValue)
            .ThenByDescending(r => r.Aco.Vgprs ?? 0)
            .ThenByDescending(r => r.Aco.CodeSize ?? 0)
            .ThenBy(r => r.Label, StringComparer.Ordinal)
            .ToList();

        int col = Math.Max(34, sorted.Max(r => r.Label.Length) + 2);
        w.WriteLine($"{"pipeline".PadRight(col)}{"stage",-9}{"sg",3}{"SGPR",6}{"VGPR(pre)",11}{"LDS",7}{"waves",6}" +
            $"{"sp/scr",9}{"code",8}{"instr",7}{"latency",9}");
        foreach (var row in sorted)
        {
            var a = row.Aco;
            string vgpr = $"{Num(a.Vgprs)}({Num(a.PreSchedVgprs)})";
            string spillText = $"{a.SpilledSgprs ?? 0}/{a.SpilledVgprs ?? 0}/{a.ScratchSize ?? 0}";
            string mark = a.HasSpills ? " !" : "";
            w.WriteLine($"{row.Label.PadRight(col)}{ShortStage(row.Exec.Stages),-9}{row.Exec.SubgroupSize,3}{Num(a.Sgprs),6}" +
                $"{vgpr,11}{Num(a.LdsSize),7}{Num(a.SubgroupsPerSimd),6}{spillText,9}{Num(a.CodeSize),8}{Num(a.Instructions),7}" +
                $"{Num(a.Latency),9}{mark}");
        }
    }

    /// <summary>
    /// Writes a diff table comparing two reports, warning on GPU/driver mismatches and flagging spill regressions or occupancy drops on RADV.
    /// </summary>
    public static void PrintDiff(PipelineExecutableReport a, PipelineExecutableReport b, TextWriter w)
    {
        w.WriteLine();
        w.WriteLine($"shaders   A: {a.DeviceName} ({a.DriverName}), {a.Pipelines.Count} pipelines");
        w.WriteLine($"          B: {b.DeviceName} ({b.DriverName}), {b.Pipelines.Count} pipelines");
        if (a.DeviceName != b.DeviceName || a.DriverName != b.DriverName)
            w.WriteLine($"warning   shader GPU/driver differs: A {a.DeviceName} ({a.DriverName}), B {b.DeviceName} ({b.DriverName})");

        if (!a.IsRadv || !b.IsRadv)
        {
            PrintNonRadvDiff(a, b, w);
            return;
        }

        var mapA = IndexExecutables(a);
        var mapB = IndexExecutables(b);
        var multiVariants = MultiVariantNames(a.Pipelines.Concat(b.Pipelines));
        var common = mapA.Keys.Where(mapB.ContainsKey)
            .OrderBy(k => k.Name, StringComparer.Ordinal)
            .ThenBy(k => k.Variant, StringComparer.Ordinal)
            .ThenBy(k => k.Stages, StringComparer.Ordinal)
            .ThenBy(k => k.ExecName, StringComparer.Ordinal)
            .ToList();
        int added = mapB.Keys.Count(k => !mapA.ContainsKey(k));
        int removed = mapA.Keys.Count(k => !mapB.ContainsKey(k));
        int unchanged = 0;
        var changed = new List<(string Label, string Stages, AcoExecutableStats A, AcoExecutableStats B)>();

        foreach (var key in common)
        {
            var sa = mapA[key].Aco;
            var sb = mapB[key].Aco;
            if (sa is null || sb is null) continue;

            if (!RadvDiffChanged(sa, sb)) unchanged++;
            else changed.Add((DisplayLabel(key.Kind, key.Name, key.Variant, multiVariants), key.Stages, sa, sb));
        }

        if (changed.Count > 0)
        {
            int col = Math.Max(34, changed.Max(c => c.Label.Length) + 2);
            w.WriteLine($"{"pipeline".PadRight(col)}{"stage",-9}{"SGPR",10}{"VGPR",10}{"LDS",10}{"waves",9}{"sp/scr",17}{"code",12}{"latency",14}");
            foreach (var item in changed)
                w.WriteLine(FormatRadvDiffLine(item.Label, item.Stages, item.A, item.B, col));
        }

        w.WriteLine($"shaders   {changed.Count} changed, {unchanged} unchanged, {added} added, {removed} removed");
    }

    /// <summary>
    /// Whether any tracked RADV metric differs between <paramref name="a"/> and <paramref name="b"/>.
    /// </summary>
    static bool RadvDiffChanged(AcoExecutableStats a, AcoExecutableStats b) =>
        a.Sgprs != b.Sgprs || a.Vgprs != b.Vgprs || a.LdsSize != b.LdsSize || a.SubgroupsPerSimd != b.SubgroupsPerSimd
        || a.SpilledSgprs != b.SpilledSgprs || a.SpilledVgprs != b.SpilledVgprs || a.ScratchSize != b.ScratchSize
        || a.CodeSize != b.CodeSize || a.Latency != b.Latency;

    /// <summary>
    /// Formats one RADV executable diff line aligned to <paramref name="labelWidth"/>.
    /// </summary>
    static string FormatRadvDiffLine(string label, string stages, AcoExecutableStats a, AcoExecutableStats b, int labelWidth)
    {
        bool spillUp = (b.SpilledSgprs ?? 0) > (a.SpilledSgprs ?? 0)
            || (b.SpilledVgprs ?? 0) > (a.SpilledVgprs ?? 0)
            || (b.ScratchSize ?? 0) > (a.ScratchSize ?? 0);
        bool wavesDown = a.SubgroupsPerSimd is { } wa && b.SubgroupsPerSimd is { } wb && wb < wa;
        var flags = new StringBuilder();
        if (spillUp) flags.Append(" ! SPILL");
        if (wavesDown) flags.Append(" ! WAVES-");

        string spillText = $"{a.SpilledSgprs ?? 0}/{a.SpilledVgprs ?? 0}/{a.ScratchSize ?? 0}->" +
            $"{b.SpilledSgprs ?? 0}/{b.SpilledVgprs ?? 0}/{b.ScratchSize ?? 0}";
        return $"{label.PadRight(labelWidth)}{ShortStage(stages),-9}{Pair(a.Sgprs, b.Sgprs),10}{Pair(a.Vgprs, b.Vgprs),10}" +
            $"{Pair(a.LdsSize, b.LdsSize),10}{Pair(a.SubgroupsPerSimd, b.SubgroupsPerSimd),9}{spillText,17}" +
            $"{Pair(a.CodeSize, b.CodeSize),12}{Pair(a.Latency, b.Latency),14}{flags}";
    }

    /// <summary>
    /// Summary output for non-RADV drivers (raw key=value stats only; no ACO/spill interpretation).
    /// </summary>
    static void PrintNonRadvSummary(PipelineExecutableReport report, TextWriter w)
    {
        var multiVariants = MultiVariantNames(report.Pipelines);
        w.WriteLine("shaders   non-RADV driver: typed ACO metrics omitted; showing raw driver statistics verbatim");
        foreach (var p in report.Pipelines)
        {
            string label = DisplayLabel(p.Kind, p.Name, p.Variant, multiVariants);
            foreach (var e in p.Executables)
                w.WriteLine($"  {label} [{ShortStage(e.Stages)} sg={e.SubgroupSize}]: {FormatRawStats(e.RawStats)}");
        }
    }

    /// <summary>
    /// Diff output when at least one side is not RADV, taking the union of executable keys and raw statistic names so additions and removals are
    /// reported explicitly alongside value changes.
    /// </summary>
    static void PrintNonRadvDiff(PipelineExecutableReport a, PipelineExecutableReport b, TextWriter w)
    {
        w.WriteLine("shaders   non-RADV driver on one or both sides: comparing raw driver statistics verbatim");
        var mapA = IndexExecutables(a);
        var mapB = IndexExecutables(b);
        var multiVariants = MultiVariantNames(a.Pipelines.Concat(b.Pipelines));
        var keys = mapA.Keys.Union(mapB.Keys)
            .OrderBy(k => k.Name, StringComparer.Ordinal)
            .ThenBy(k => k.Variant, StringComparer.Ordinal)
            .ThenBy(k => k.Stages, StringComparer.Ordinal)
            .ThenBy(k => k.ExecName, StringComparer.Ordinal)
            .ToList();
        int changed = 0;
        int unchanged = 0;
        int added = 0;
        int removed = 0;

        foreach (var key in keys)
        {
            string label = DisplayLabel(key.Kind, key.Name, key.Variant, multiVariants);
            bool hasA = mapA.TryGetValue(key, out var execA);
            bool hasB = mapB.TryGetValue(key, out var execB);
            if (!hasA)
            {
                added++;
                w.WriteLine($"  + {label} [{ShortStage(key.Stages)} sg={execB!.SubgroupSize}]: {FormatRawStats(execB.RawStats)}");
                continue;
            }

            if (!hasB)
            {
                removed++;
                w.WriteLine($"  - {label} [{ShortStage(key.Stages)} sg={execA!.SubgroupSize}]: {FormatRawStats(execA.RawStats)}");
                continue;
            }

            var diffs = DiffRawStats(execA!.RawStats, execB!.RawStats);
            if (diffs.Count == 0)
            {
                unchanged++;
                continue;
            }

            changed++;
            w.WriteLine($"  {label} [{ShortStage(key.Stages)}]: {string.Join(", ", diffs)}");
        }

        w.WriteLine($"shaders   {changed} changed, {unchanged} unchanged, {added} added, {removed} removed");
    }

    /// <summary>
    /// Computes per-counter additions, removals and value changes across the union of raw statistic names.
    /// </summary>
    static List<string> DiffRawStats(IReadOnlyList<PipelineRawStatistic> statsA, IReadOnlyList<PipelineRawStatistic> statsB)
    {
        var rawA = IndexRawStats(statsA);
        var rawB = IndexRawStats(statsB);
        var diffs = new List<string>();
        foreach (string name in rawA.Keys.Union(rawB.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            bool inA = rawA.TryGetValue(name, out var valA);
            bool inB = rawB.TryGetValue(name, out var valB);
            if (!inA) diffs.Add($"+{name}={valB}");
            else if (!inB) diffs.Add($"-{name}={valA}");
            else if (valA != valB) diffs.Add($"{name}: {valA} -> {valB}");
        }

        return diffs;
    }

    /// <summary>
    /// Indexes raw statistics by name without throwing if a driver or report repeats a statistic name.
    /// </summary>
    static Dictionary<string, string> IndexRawStats(IReadOnlyList<PipelineRawStatistic> stats)
    {
        var map = new Dictionary<string, string>(stats.Count, StringComparer.Ordinal);
        foreach (var stat in stats) map[stat.Name] = stat.Value;
        return map;
    }

    /// <summary>
    /// Formats a list of raw statistics as comma-separated <c>name=value</c> pairs.
    /// </summary>
    static string FormatRawStats(IReadOnlyList<PipelineRawStatistic> stats) =>
        string.Join(", ", stats.Select(s => $"{s.Name}={s.Value}"));

    /// <summary>
    /// Flattens every executable in a RADV report that carries typed ACO metrics.
    /// </summary>
    static List<(string Label, PipelineExecutableEntry Exec, AcoExecutableStats Aco)> FlattenRadv(PipelineExecutableReport report)
    {
        var multiVariants = MultiVariantNames(report.Pipelines);
        var list = new List<(string, PipelineExecutableEntry, AcoExecutableStats)>();
        foreach (var p in report.Pipelines)
        {
            string label = DisplayLabel(p.Kind, p.Name, p.Variant, multiVariants);
            foreach (var e in p.Executables)
            {
                if (e.Aco is { } aco) list.Add((label, e, aco));
            }
        }

        return list;
    }

    /// <summary>
    /// Indexes executables by pipeline, variant and stage identity for cross-report diffing.
    /// </summary>
    static Dictionary<(string Kind, string Name, string Program, string Variant, string Stages, string ExecName), PipelineExecutableEntry>
        IndexExecutables(PipelineExecutableReport report)
    {
        var map = new Dictionary<(string, string, string, string, string, string), PipelineExecutableEntry>();
        foreach (var p in report.Pipelines)
        {
            foreach (var e in p.Executables) map[(p.Kind, p.Name, p.Program, p.Variant, e.Stages, e.Name)] = e;
        }

        return map;
    }

    /// <summary>
    /// Finds <c>(Kind, Name)</c> pairs that appear with more than one distinct variant so labels can be disambiguated cleanly.
    /// </summary>
    static HashSet<(string Kind, string Name)> MultiVariantNames(IEnumerable<PipelineExecutableRecord> pipelines)
    {
        var seen = new Dictionary<(string Kind, string Name), HashSet<string>>();
        foreach (var p in pipelines)
        {
            if (!seen.TryGetValue((p.Kind, p.Name), out var variants))
                seen[(p.Kind, p.Name)] = variants = new HashSet<string>(StringComparer.Ordinal);
            variants.Add(p.Variant);
        }

        return seen.Where(kv => kv.Value.Count > 1).Select(kv => kv.Key).ToHashSet();
    }

    /// <summary>
    /// Formats a pipeline display label, appending its variant when multiple variants share the same name.
    /// </summary>
    static string DisplayLabel(string kind, string name, string variant, HashSet<(string Kind, string Name)> multiVariants) =>
        variant.Length > 0 && multiVariants.Contains((kind, name)) ? $"{name} [{variant}]" : name;

    /// <summary>
    /// Shortens a Vulkan stage flag string for tabular output.
    /// </summary>
    static string ShortStage(string stages) => stages switch
    {
        "ComputeBit" => "CS",
        "VertexBit" => "VS",
        "FragmentBit" => "FS",
        "TessellationControlBit" => "TCS",
        "TessellationEvaluationBit" => "TES",
        "GeometryBit" => "GS",
        _ => stages.Replace("Bit", "", StringComparison.Ordinal),
    };

    /// <summary>
    /// Formats a nullable unsigned metric or <c>"-"</c>.
    /// </summary>
    static string Num(ulong? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "-";

    /// <summary>
    /// Formats a before/after pair (<c>"a->b"</c> when changed, else <c>"a"</c>).
    /// </summary>
    static string Pair(ulong? a, ulong? b) => a == b ? Num(a) : $"{Num(a)}->{Num(b)}";

    #endregion
}
