using Silk.NET.Vulkan;

namespace Meitou.Game.Rendering.Gpu.Core;

/// <summary>
/// No Vulkan device the game can draw on (docs/renderer-native.md "Which GPU"): no driver, no device, or each one fails a requirement. The message
/// lists every device with why it was skipped, as log.txt's <c>gpu</c> lines.
/// </summary>
public sealed class NoUsableGpuException : VulkanException
{
    /// <summary>
    /// None of <paramref name="candidates"/> can be used.
    /// </summary>
    public NoUsableGpuException(IReadOnlyList<GpuCandidate> candidates) : base(Describe(candidates)) => Candidates = candidates;

    /// <summary>
    /// There is not even a driver to ask for devices (<paramref name="problem"/>).
    /// </summary>
    internal NoUsableGpuException(string problem) : base(problem, Result.ErrorIncompatibleDriver) => Candidates = [];

    /// <summary>
    /// Every Vulkan device the instance offered, in the driver's order; empty when it offered none.
    /// </summary>
    public IReadOnlyList<GpuCandidate> Candidates { get; }

    /// <summary>
    /// The requirement that was not met, then one <see cref="GpuChoice.LogLine"/> per device.
    /// </summary>
    static string Describe(IReadOnlyList<GpuCandidate> candidates)
    {
        if (candidates.Count == 0) return "No Vulkan physical devices";

        var lines = candidates.Select(c => GpuChoice.LogLine(c, picked: false));

        return "No Vulkan 1.3 device with dynamic rendering, synchronization2 and timeline semaphores" + Environment.NewLine
            + string.Join(Environment.NewLine, lines);
    }
}
