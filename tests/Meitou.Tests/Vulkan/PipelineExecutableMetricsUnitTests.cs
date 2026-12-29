using System.Text;
using Meitou.Game.Rendering.Bench;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Gpu.Core;

namespace Meitou.Tests.Vulkan;

/// <summary>
/// Fast, GPU-free tests for <see cref="PipelineExecutableMetrics"/> parsing, vendor isolation, cache-bypass logic, JSON persistence and
/// benchmark comparison sidecars.
/// </summary>
public sealed class PipelineExecutableMetricsUnitTests
{
    /// <summary>
    /// All 26 exact statistic names emitted by Mesa RADV via <c>VK_KHR_pipeline_executable_properties</c>.
    /// </summary>
    static List<PipelineRawStatistic> FullRadvRawStats(ulong spilledVgprs = 0, ulong scratchSize = 0, ulong subgroups = 8, ulong latency = 12345) =>
    [
        Stat("Driver pipeline hash", 14225481453776172680UL),
        Stat("SGPRs", 108),
        Stat("VGPRs", 128),
        Stat("Spilled SGPRs", 0),
        Stat("Spilled VGPRs", spilledVgprs),
        Stat("Code size", 57092),
        Stat("LDS size", 3072),
        Stat("Scratch size", scratchSize),
        Stat("Subgroups per SIMD", subgroups),
        Stat("Combined inputs", 0),
        Stat("Combined outputs", 0),
        Stat("Hash", 1217976811),
        Stat("Instructions", 10285),
        Stat("Copies", 1207),
        Stat("Branches", 399),
        Stat("Latency", latency),
        Stat("Inverse Throughput", 159899),
        Stat("VMEM Clause", 219),
        Stat("SMEM Clause", 174),
        Stat("Pre-Sched SGPRs", 93),
        Stat("Pre-Sched VGPRs", 120),
        Stat("VALU", 6775),
        Stat("SALU", 1997),
        Stat("VMEM", 275),
        Stat("SMEM", 265),
        Stat("VOPD", 0),
    ];

    /// <summary>
    /// Builds one <c>uint64</c> <see cref="PipelineRawStatistic"/> entry.
    /// </summary>
    static PipelineRawStatistic Stat(string name, ulong value) => new()
    {
        Name = name,
        Format = "uint64",
        Value = value.ToString(System.Globalization.CultureInfo.InvariantCulture),
        Uint64Value = value,
    };

    /// <summary>
    /// Verifies that all 26 RADV statistic names map cleanly into <see cref="AcoExecutableStats"/> and spill detection triggers on spills or scratch.
    /// </summary>
    [Fact]
    public void Radv_stats_map_all_26_fields_and_detect_spills()
    {
        var clean = PipelineExecutableMetrics.ParseRadvStats(FullRadvRawStats(), isRadv: true);
        Assert.NotNull(clean);
        Assert.Equal(14225481453776172680UL, clean.DriverPipelineHash);
        Assert.Equal(108UL, clean.Sgprs);
        Assert.Equal(128UL, clean.Vgprs);
        Assert.Equal(93UL, clean.PreSchedSgprs);
        Assert.Equal(120UL, clean.PreSchedVgprs);
        Assert.Equal(0UL, clean.SpilledSgprs);
        Assert.Equal(0UL, clean.SpilledVgprs);
        Assert.Equal(57092UL, clean.CodeSize);
        Assert.Equal(3072UL, clean.LdsSize);
        Assert.Equal(0UL, clean.ScratchSize);
        Assert.Equal(8UL, clean.SubgroupsPerSimd);
        Assert.Equal(0UL, clean.CombinedInputs);
        Assert.Equal(0UL, clean.CombinedOutputs);
        Assert.Equal(1217976811UL, clean.Hash);
        Assert.Equal(10285UL, clean.Instructions);
        Assert.Equal(1207UL, clean.Copies);
        Assert.Equal(399UL, clean.Branches);
        Assert.Equal(12345UL, clean.Latency);
        Assert.Equal(159899UL, clean.InverseThroughput);
        Assert.Equal(219UL, clean.VmemClause);
        Assert.Equal(174UL, clean.SmemClause);
        Assert.Equal(6775UL, clean.Valu);
        Assert.Equal(1997UL, clean.Salu);
        Assert.Equal(275UL, clean.Vmem);
        Assert.Equal(265UL, clean.Smem);
        Assert.Equal(0UL, clean.Vopd);
        Assert.False(clean.HasSpills);

        var spilled = PipelineExecutableMetrics.ParseRadvStats(FullRadvRawStats(spilledVgprs: 4), isRadv: true);
        Assert.NotNull(spilled);
        Assert.True(spilled.HasSpills);

        var scratched = PipelineExecutableMetrics.ParseRadvStats(FullRadvRawStats(scratchSize: 128), isRadv: true);
        Assert.NotNull(scratched);
        Assert.True(scratched.HasSpills);
    }

    /// <summary>
    /// Verifies non-RADV schemas (including NVIDIA's packed <c>Local Memory Size</c> sentinel) stay raw-only with <c>Aco == null</c>.
    /// </summary>
    [Fact]
    public void Non_radv_drivers_preserve_raw_stats_without_misinterpreting_aco_metrics()
    {
        List<PipelineRawStatistic> nvidiaStats =
        [
            Stat("Register Count", 80),
            Stat("Binary Size", 163712),
            Stat("Stack Size", 0),
            Stat("Local Memory Size", 68719477216UL),
            Stat("Shared Memory Size", 2048),
        ];

        Assert.Null(PipelineExecutableMetrics.ParseRadvStats(nvidiaStats, isRadv: false));

        var report = new PipelineExecutableReport
        {
            DeviceName = "NVIDIA GeForce RTX 5070 Ti Laptop GPU",
            DriverName = "NVIDIA 620.85.02",
            IsRadv = false,
            IsNvidia = true,
            Pipelines =
            [
                new PipelineExecutableRecord
                {
                    Name = "gi cache trace",
                    Program = "gi cache trace",
                    Kind = "compute",
                    Executables =
                    [
                        new PipelineExecutableEntry
                        {
                            Stages = "ComputeBit",
                            Name = "CS",
                            SubgroupSize = 32,
                            Aco = null,
                            RawStats = nvidiaStats,
                        },
                    ],
                },
            ],
        };

        using var writer = new StringWriter();
        PipelineExecutableMetrics.PrintSummary(report, writer);
        string text = writer.ToString();
        Assert.Contains("non-RADV driver", text, StringComparison.Ordinal);
        Assert.Contains("Local Memory Size=68719477216", text, StringComparison.Ordinal);
        Assert.DoesNotContain("warning", text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verifies null-terminated UTF-8 fixed-buffer decoding handles empty strings, multibyte UTF-8 and unterminated buffers.
    /// </summary>
    [Fact]
    public void Decode_utf8_handles_null_termination_and_unterminated_buffers()
    {
        Assert.Equal("", PipelineExecutableMetrics.DecodeUtf8([]));
        Assert.Equal("", PipelineExecutableMetrics.DecodeUtf8([0, 65, 66]));
        byte[] terminated = [.. Encoding.UTF8.GetBytes("SGPRs/µs"), 0, (byte)'X', (byte)'Y'];
        Assert.Equal("SGPRs/µs", PipelineExecutableMetrics.DecodeUtf8(terminated));
        byte[] full = Encoding.UTF8.GetBytes("no-null");
        Assert.Equal("no-null", PipelineExecutableMetrics.DecodeUtf8(full));
    }

    /// <summary>
    /// Verifies environment variable parsing distinguishes disabled, summary-only and file-path modes.
    /// </summary>
    [Theory]
    [InlineData(null, false, null)]
    [InlineData("", false, null)]
    [InlineData("   ", false, null)]
    [InlineData("0", false, null)]
    [InlineData("off", false, null)]
    [InlineData("FALSE", false, null)]
    [InlineData("1", true, null)]
    [InlineData("true", true, null)]
    [InlineData("ON", true, null)]
    [InlineData(" /tmp/stats.json ", true, "/tmp/stats.json")]
    public void Environment_variable_parses_modes_cleanly(string? raw, bool expectedEnabled, string? expectedPath)
    {
        var (enabled, path) = PipelineExecutableMetrics.ParseEnvironmentValue(raw);
        Assert.Equal(expectedEnabled, enabled);
        Assert.Equal(expectedPath, path);
    }

    /// <summary>
    /// Verifies disk pipeline cache bypass triggers whenever statistics or internal representations are enabled.
    /// </summary>
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void Disk_pipeline_cache_bypass_truth_table(bool stats, bool internalReps, bool expectedBypass)
    {
        Assert.Equal(expectedBypass, VulkanDevice.ShouldBypassDiskPipelineCache(stats, internalReps));
    }

    /// <summary>
    /// Verifies JSON round-trip, sidecar path resolution, RADV diff regression flags, GPU/driver mismatch warning and <see cref="BenchResult.Compare"/>
    /// integration.
    /// </summary>
    [Fact]
    public void Json_round_trip_and_bench_compare_sidecar_diff()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"meitou-exec-metrics-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string benchA = Path.Combine(dir, "base.json");
            string benchB = Path.Combine(dir, "cand.json");
            Assert.Equal(Path.Combine(dir, "base.shaders.json"), PipelineExecutableMetrics.SidecarPath(benchA));

            var reportA = MakeRadvReport("AMD Radeon 610M", "radv Mesa 26.3.3", spilledVgprs: 0, subgroups: 10, latency: 1000);
            var reportB = MakeRadvReport("AMD Radeon 610M", "radv Mesa 26.3.3", spilledVgprs: 4, subgroups: 8, latency: 1200);
            PipelineExecutableMetrics.Save(reportA, PipelineExecutableMetrics.SidecarPath(benchA));
            PipelineExecutableMetrics.Save(reportB, PipelineExecutableMetrics.SidecarPath(benchB));

            var loaded = PipelineExecutableMetrics.Load(PipelineExecutableMetrics.SidecarPath(benchB));
            Assert.Equal("AMD Radeon 610M", loaded.DeviceName);
            Assert.True(loaded.IsRadv);
            Assert.Equal(4UL, loaded.Pipelines[0].Executables[0].Aco!.SpilledVgprs);

            var benchResult = new BenchResult { Configs = { ["A"] = new BenchConfig { Label = "A", Frames = 10 } } };
            benchResult.Save(benchA);
            benchResult.Save(benchB);

            using var compareOut = new StringWriter();
            BenchResult.Compare(benchA, benchB, compareOut);
            string diff = compareOut.ToString();
            Assert.Contains("! SPILL", diff, StringComparison.Ordinal);
            Assert.Contains("! WAVES-", diff, StringComparison.Ordinal);
            Assert.Contains("1 changed", diff, StringComparison.Ordinal);

            var otherGpu = MakeRadvReport("AMD Radeon RX 9070 XT", "radv Mesa 26.3.2", spilledVgprs: 0, subgroups: 12, latency: 900);
            using var mismatchOut = new StringWriter();
            PipelineExecutableMetrics.PrintDiff(reportA, otherGpu, mismatchOut);
            Assert.Contains("warning   shader GPU/driver differs", mismatchOut.ToString(), StringComparison.Ordinal);

            File.Delete(PipelineExecutableMetrics.SidecarPath(benchA));
            using var noSidecarOut = new StringWriter();
            BenchResult.Compare(benchA, benchB, noSidecarOut);
            Assert.DoesNotContain("shaders   A:", noSidecarOut.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// Creates a minimal RADV report with one compute executable for diff tests.
    /// </summary>
    static PipelineExecutableReport MakeRadvReport(string device, string driver, ulong spilledVgprs, ulong subgroups, ulong latency)
    {
        var raw = FullRadvRawStats(spilledVgprs: spilledVgprs, subgroups: subgroups, latency: latency);
        return new PipelineExecutableReport
        {
            DeviceName = device,
            DriverName = driver,
            IsRadv = true,
            Pipelines =
            [
                new PipelineExecutableRecord
                {
                    Name = "gi cache trace",
                    Program = "gi cache trace",
                    Kind = "compute",
                    CompilationMode = PipelineExecutableMetrics.MonolithicMode,
                    Executables =
                    [
                        new PipelineExecutableEntry
                        {
                            Stages = "ComputeBit",
                            Name = "compute",
                            SubgroupSize = 32,
                            Aco = PipelineExecutableMetrics.ParseRadvStats(raw, isRadv: true),
                            RawStats = raw,
                        },
                    ],
                },
            ],
        };
    }
}
