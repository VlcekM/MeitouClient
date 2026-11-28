using Meitou.Game;
using Meitou.Game.Rendering.Display;
using Meitou.Game.Rendering.Gpu.Core;
using Silk.NET.Vulkan;

namespace Meitou.Tests.Rendering;

/// <summary>
/// Which Vulkan device the game draws on (docs/renderer-native.md "Which GPU"): real GPUs before software renderers, the asked-for card, the
/// Graphics card setting's row.
/// </summary>
public class GpuChoiceTests
{
    /// <summary>
    /// llvmpipe as Mesa reports it: a CPU device whose one device-local heap is the system's 32 GB.
    /// </summary>
    static GpuCandidate Llvmpipe(int index) => new(index, "llvmpipe (LLVM 20.1.2, 256 bits)", PhysicalDeviceType.Cpu, 32 * 1024, null);

    /// <summary>
    /// A laptop's integrated GPU with a 2 GB shared heap.
    /// </summary>
    static GpuCandidate Intel(int index) => new(index, "Intel(R) UHD Graphics 620", PhysicalDeviceType.IntegratedGpu, 2048, null);

    /// <summary>
    /// A discrete GPU with 8 GB of video memory.
    /// </summary>
    static GpuCandidate Nvidia(int index, string? unusable = null) =>
        new(index, "NVIDIA GeForce RTX 4060 Laptop GPU", PhysicalDeviceType.DiscreteGpu, 8192, unusable);

    [Fact]
    public void IntegratedGpuBeatsASoftwareRendererWithMoreMemory()
    {
        // The old score (type bonus + device-local MB) gave llvmpipe 32,769 against the integrated GPU's 3,048.
        Assert.Equal(1, GpuChoice.Best([Llvmpipe(0), Intel(1)], preferDiscrete: true));
        Assert.Equal(1, GpuChoice.Best([Llvmpipe(0), Intel(1)], preferDiscrete: false));
    }

    [Fact]
    public void DiscreteGpuIsPreferredUnlessIntegratedIsAsked()
    {
        Assert.Equal(1, GpuChoice.Best([Intel(0), Nvidia(1), Llvmpipe(2)], preferDiscrete: true));
        Assert.Equal(0, GpuChoice.Best([Intel(0), Nvidia(1), Llvmpipe(2)], preferDiscrete: false));
    }

    [Fact]
    public void VirtualGpuBeatsSoftwareButNotHardware()
    {
        var virtualGpu = new GpuCandidate(1, "Virtio-GPU Venus", PhysicalDeviceType.VirtualGpu, 1024, null);

        Assert.Equal(1, GpuChoice.Best([Llvmpipe(0), virtualGpu], true));
        Assert.Equal(2, GpuChoice.Best([Llvmpipe(0), virtualGpu, Intel(2)], true));
    }

    [Fact]
    public void SoftwareRendererIsKnownByTypeOrName()
    {
        Assert.True(GpuChoice.IsSoftware(PhysicalDeviceType.Cpu, "anything"));
        Assert.True(GpuChoice.IsSoftware(PhysicalDeviceType.Other, "SwiftShader Device (Subzero)"));
        Assert.True(GpuChoice.IsSoftware(PhysicalDeviceType.Other, "Microsoft Direct3D12 (Microsoft Basic Render Driver)"));
        Assert.False(GpuChoice.IsSoftware(PhysicalDeviceType.DiscreteGpu, "AMD Radeon RX 7800 XT"));
    }

    [Fact]
    public void UnusableGpuFallsBackToTheNextBest()
    {
        var oldDriver = Nvidia(0, "its driver offers Vulkan 1.2.0, the game needs 1.3");

        Assert.Equal(1, GpuChoice.Best([oldDriver, Intel(1), Llvmpipe(2)], true));
        Assert.Equal(-1, GpuChoice.Best([oldDriver], true));
    }

    [Fact]
    public void SoftwareRendererIsStillUsedWhenNothingElseIs()
    {
        // The cloud containers and CI draw on llvmpipe: the pick must keep working there.
        Assert.Equal(0, GpuChoice.Best([Llvmpipe(0)], true));
        Assert.Equal(0, GpuChoice.Pick([Llvmpipe(0)], null, true, out var problem));
        Assert.Null(problem);
    }

    [Theory]
    [InlineData("2", 1)]
    [InlineData("intel", 1)]
    [InlineData("Intel(R) UHD Graphics 620", 1)]
    [InlineData("llvmpipe", 2)]
    [InlineData("  rtx 4060 ", 0)]
    public void AskedGpuIsPickedByNumberOrName(string asked, int expected)
    {
        Assert.Equal(expected, GpuChoice.Pick([Nvidia(0), Intel(1), Llvmpipe(2)], asked, true, out var problem));
        Assert.Null(problem);
    }

    [Fact]
    public void ExactNameWinsOverAnEarlierPartialMatch()
    {
        var ti = new GpuCandidate(0, "NVIDIA GeForce RTX 4070 Ti", PhysicalDeviceType.DiscreteGpu, 12288, null);
        var plain = new GpuCandidate(1, "NVIDIA GeForce RTX 4070", PhysicalDeviceType.DiscreteGpu, 12288, null);

        Assert.Equal(1, GpuChoice.Pick([ti, plain], "NVIDIA GeForce RTX 4070", true, out _));
    }

    [Fact]
    public void MissingOrUnusableAskedGpuFallsBackWithAReason()
    {
        Assert.Equal(0, GpuChoice.Pick([Nvidia(0), Intel(1)], "Radeon", true, out var missing));
        Assert.Contains("Radeon", missing);

        Assert.Equal(1, GpuChoice.Pick([Nvidia(0, "no graphics queue"), Intel(1)], "rtx", true, out var unusable));
        Assert.Contains("no graphics queue", unusable);
    }

    [Fact]
    public void CommandLineWinsOverTheSetting()
    {
        // MEITOU_GPU sits between the two; this process does not set it.
        Assert.SkipWhen(Environment.GetEnvironmentVariable(GpuChoice.EnvironmentVariable) is not null, "MEITOU_GPU is set");

        Assert.Equal("2", GpuChoice.Asked("2", "Intel"));
        Assert.Equal("Intel", GpuChoice.Asked(null, "Intel"));
        Assert.Null(GpuChoice.Asked(" ", ""));
    }

    [Fact]
    public void LogLineSaysWhichIsInUseAndWhyOneWasSkipped()
    {
        Assert.Equal("1: llvmpipe (LLVM 20.1.2, 256 bits), software renderer, 32 GB (in use)", GpuChoice.Describe(Llvmpipe(0), true));
        Assert.Equal("1: NVIDIA GeForce RTX 4060 Laptop GPU, discrete GPU, 8 GB (skipped: no graphics queue)",
            GpuChoice.Describe(Nvidia(0, "no graphics queue"), false));
    }

    [Fact]
    public void GraphicsCardRowShowsTheSavedCardOrAutomatic()
    {
        string[] names = ["NVIDIA GeForce RTX 4060 Laptop GPU", "Intel(R) UHD Graphics 620"];

        Assert.Equal(0, SettingsMenu.GpuChoiceIndex(names, null));
        Assert.Equal(2, SettingsMenu.GpuChoiceIndex(names, "Intel(R) UHD Graphics 620"));
        Assert.Equal(0, SettingsMenu.GpuChoiceIndex(names, "AMD Radeon RX 7800 XT"));
    }

    [Fact]
    public void SoftwareWarningNamesTheRendererAndTheFix()
    {
        string text = SoftwareRendererNotice.For("llvmpipe");

        Assert.Contains("llvmpipe", text);
        Assert.Contains("Graphics card", text);
    }
}
