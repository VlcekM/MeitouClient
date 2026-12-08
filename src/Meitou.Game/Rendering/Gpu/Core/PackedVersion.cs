namespace Meitou.Game.Rendering.Gpu.Core;

/// <summary>
/// The version numbers Vulkan packs into one 32-bit value, as text (docs/renderer-native.md "Which GPU").
/// </summary>
public static class PackedVersion
{
    /// <summary>
    /// The PCI vendor ids whose drivers pack their version their own way.
    /// </summary>
    const uint Nvidia = 0x10DE, Intel = 0x8086;

    /// <summary>
    /// A Vulkan version (<c>VK_MAKE_VERSION</c>: 10 bits major, 10 minor, 12 patch), as "1.3.215".
    /// </summary>
    public static string Vulkan(uint version) => $"{version >> 22}.{(version >> 12) & 0x3FF}.{version & 0xFFF}";

    /// <summary>
    /// A driver's <c>VkPhysicalDeviceProperties.driverVersion</c> the way its vendor numbers it: NVIDIA packs four fields of 10, 8, 8 and 6 bits
    /// ("620.85.2.0"), Intel's Windows driver two of 18 and 14 ("101.2140", the end of its "31.0.101.2140"), the others a Vulkan version.
    /// </summary>
    public static string Driver(uint vendor, uint version, bool windows)
    {
        if (vendor == Nvidia) return $"{version >> 22}.{(version >> 14) & 0xFF}.{(version >> 6) & 0xFF}.{version & 0x3F}";
        if (vendor == Intel && windows) return $"{version >> 14}.{version & 0x3FFF}";

        return Vulkan(version);
    }
}
