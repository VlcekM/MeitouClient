using System.Globalization;
using Silk.NET.Vulkan;

namespace Meitou.Game.Rendering.Gpu.Core;

/// <summary>
/// One Vulkan physical device as the pick sees it (docs/renderer-native.md "Which GPU"): its place in the driver's list, name, type, device-local
/// memory and why it cannot be used (null when it can).
/// </summary>
public sealed record GpuCandidate(int Index, string Name, PhysicalDeviceType Type, long DeviceLocalMb, string? Unusable)
{
    /// <summary>
    /// A software renderer: drawn by the CPU (<see cref="GpuChoice.IsSoftware"/>).
    /// </summary>
    public bool Software => GpuChoice.IsSoftware(Type, Name);

    /// <summary>
    /// The candidate's kind in words, for log.txt and the settings ("discrete GPU", "software renderer").
    /// </summary>
    public string Kind => Software ? "software renderer"
        : Type switch
        {
            PhysicalDeviceType.DiscreteGpu => "discrete GPU",
            PhysicalDeviceType.IntegratedGpu => "integrated GPU",
            PhysicalDeviceType.VirtualGpu => "virtual GPU",
            _ => "other device",
        };
}

/// <summary>
/// Which Vulkan device the game draws on (docs/renderer-native.md "Which GPU"): the one asked for (<c>--gpu</c>, <c>MEITOU_GPU</c>, the Graphics card
/// setting) when it is usable, else the best: every hardware GPU before any software renderer, the preferred kind (discrete by default) first,
/// then the most device-local memory.
/// </summary>
public static class GpuChoice
{
    /// <summary>
    /// The environment variable that asks for a GPU by number or name (as <c>--gpu</c>), for runs started without the settings.
    /// </summary>
    public const string EnvironmentVariable = "MEITOU_GPU";

    /// <summary>
    /// Names software Vulkan drivers report (Mesa's llvmpipe/lavapipe and softpipe, Google's SwiftShader, Microsoft's WARP
    /// (Basic Render Driver) behind Dozen): some report
    /// a device type other than CPU, so the name decides too.
    /// </summary>
    static readonly string[] SoftwareNames = ["llvmpipe", "lavapipe", "softpipe", "swiftshader", "microsoft basic render"];

    /// <summary>
    /// Score steps of each rank; a rank always outweighs any device-local memory (MB) below it.
    /// </summary>
    const long RankStep = 1L << 40;

    /// <summary>
    /// A software renderer: a CPU device, or a driver that names itself as one (<see cref="SoftwareNames"/>).
    /// </summary>
    public static bool IsSoftware(PhysicalDeviceType type, string name)
    {
        if (type == PhysicalDeviceType.Cpu) return true;

        return SoftwareNames.Any(s => name.Contains(s, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The candidate's score; negative when it cannot be used. The rank (preferred hardware kind, the other hardware kind, a virtual or other device,
    /// a software renderer) decides; within a rank the device-local memory does.
    /// </summary>
    public static long Score(GpuCandidate c, bool preferDiscrete)
    {
        if (c.Unusable is not null) return -1;

        return Rank(c, preferDiscrete) * RankStep + Math.Max(c.DeviceLocalMb, 0);
    }

    /// <summary>
    /// The candidate's rank: 3 the preferred hardware kind, 2 the other one, 1 a virtual or other device, 0 a software renderer.
    /// </summary>
    static long Rank(GpuCandidate c, bool preferDiscrete)
    {
        if (c.Software) return 0;

        return c.Type switch
        {
            PhysicalDeviceType.DiscreteGpu => preferDiscrete ? 3 : 2,
            PhysicalDeviceType.IntegratedGpu => preferDiscrete ? 2 : 3,
            _ => 1,
        };
    }

    /// <summary>
    /// The device to use: the one <paramref name="asked"/> names (<see cref="Matches"/>) when it is usable, else the best-scoring one; -1 when none is
    /// usable. <paramref name="problem"/> says why an asked-for device was not used (null when it was, or none was asked for).
    /// </summary>
    public static int Pick(IReadOnlyList<GpuCandidate> candidates, string? asked, bool preferDiscrete, out string? problem)
    {
        problem = null;

        if (!string.IsNullOrWhiteSpace(asked))
        {
            var match = candidates.FirstOrDefault(c => string.Equals(c.Name, asked.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? candidates.FirstOrDefault(c => Matches(c, asked));
            if (match is { Unusable: null }) return match.Index;

            problem = match is null ? $"no Vulkan device matches \"{asked.Trim()}\"" : $"{match.Name} cannot be used: {match.Unusable}";
        }

        return Best(candidates, preferDiscrete);
    }

    /// <summary>
    /// The best-scoring usable candidate's index (the first of equals); -1 when none is usable.
    /// </summary>
    public static int Best(IReadOnlyList<GpuCandidate> candidates, bool preferDiscrete)
    {
        int best = -1;
        long bestScore = -1;

        foreach (var c in candidates)
        {
            long score = Score(c, preferDiscrete);
            if (score <= bestScore) continue;

            bestScore = score;
            best = c.Index;
        }

        return best;
    }

    /// <summary>
    /// Whether <paramref name="asked"/> names the candidate: its number in the list (1-based, as log.txt shows it), or its name exactly or a part of
    /// it (any case), so "4070" or "Radeon" is enough.
    /// </summary>
    public static bool Matches(GpuCandidate c, string asked)
    {
        string a = asked.Trim();
        if (a.Length == 0) return false;
        if (int.TryParse(a, NumberStyles.None, CultureInfo.InvariantCulture, out int number)) return number == c.Index + 1;

        return c.Name.Contains(a, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The GPU asked for: <c>--gpu</c> for its run, else <see cref="EnvironmentVariable"/>, else the Graphics card setting; null or empty: automatic.
    /// </summary>
    public static string? Asked(string? commandLine, string? setting)
    {
        if (!string.IsNullOrWhiteSpace(commandLine)) return commandLine;

        string? environment = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(environment)) return environment;

        return string.IsNullOrWhiteSpace(setting) ? null : setting;
    }

    /// <summary>
    /// The log.txt line of one candidate: its number, name, kind and memory, then whether it was picked or why it was skipped.
    /// </summary>
    public static string Describe(GpuCandidate c, bool picked)
    {
        string memory = c.DeviceLocalMb > 0 ? $", {c.DeviceLocalMb / 1024.0:0.#} GB" : "";
        string state = picked ? " (in use)" : c.Unusable is { } why ? $" (skipped: {why})" : "";

        return $"{c.Index + 1}: {c.Name}, {c.Kind}{memory}{state}";
    }

    /// <summary>
    /// The candidate's line in log.txt: <see cref="Describe"/> under the <c>gpu</c> tag.
    /// </summary>
    public static string LogLine(GpuCandidate c, bool picked) => $"gpu       {Describe(c, picked)}";
}
