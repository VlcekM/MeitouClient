namespace Meitou.Platform;

/// <summary>
/// Metal memory-budget policy shared between the launcher and tests.
/// </summary>
internal static class MacMemory
{
    /// <summary>
    /// The minimum physical memory (16 GB) required to offer the 8 GB Metal budget preset.
    /// </summary>
    internal const ulong HighBudgetMinimumBytes = 16UL << 30;

    /// <summary>
    /// Whether a Mac with <paramref name="physicalMemoryBytes"/> of RAM qualifies for the 8 GB Metal budget preset; an unknown size (0) stays
    /// conservative.
    /// </summary>
    internal static bool CanUseHighBudget(ulong physicalMemoryBytes) => physicalMemoryBytes >= HighBudgetMinimumBytes;
}
