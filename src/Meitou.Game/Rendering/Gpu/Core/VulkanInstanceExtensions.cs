using Silk.NET.Vulkan;

namespace Meitou.Game.Rendering.Gpu.Core;

/// <summary>
/// The instance extension names and their matching flags, selected before Vulkan creates an instance.
/// </summary>
internal sealed class VulkanInstanceExtensions
{
    /// <summary>
    /// The loader extension that opts into enumerating portability drivers such as MoltenVK.
    /// </summary>
    internal const string Portability = "VK_KHR_portability_enumeration";

    /// <summary>
    /// The deduplicated names to pass to vkCreateInstance.
    /// </summary>
    internal string[] Names { get; }

    /// <summary>
    /// Instance creation flags corresponding to the enabled extensions.
    /// </summary>
    internal InstanceCreateFlags Flags { get; }

    /// <summary>
    /// Whether the Windows surface capability queries needed by exclusive fullscreen were enabled.
    /// </summary>
    internal bool SurfaceCapabilities2 { get; }

    /// <summary>
    /// Keeps the instance names and dependent flags together.
    /// </summary>
    VulkanInstanceExtensions(IEnumerable<string> names, bool portability, bool surfaceCapabilities2)
    {
        Names = names.Distinct(StringComparer.Ordinal).ToArray();
        Flags = portability ? InstanceCreateFlags.EnumeratePortabilityBitKhr : 0;
        SurfaceCapabilities2 = surfaceCapabilities2;
    }

    /// <summary>
    /// Combines caller and surface requirements with the available optional extensions; validation extensions were queried against their layer.
    /// </summary>
    internal static VulkanInstanceExtensions Select(VulkanDeviceOptions options, bool macOs, bool windows, bool debugUtils, bool layerSettings,
        Func<string, bool> available)
    {
        var names = Required(options, available);
        if (debugUtils) names.Add("VK_EXT_debug_utils");
        if (layerSettings) names.Add("VK_EXT_layer_settings");

        // Required by VK_EXT_full_screen_exclusive, which only Windows drivers offer.
        bool surfaceCapabilities2 = options.CreateSurface is not null && windows && available("VK_KHR_get_surface_capabilities2");
        if (surfaceCapabilities2) names.Add("VK_KHR_get_surface_capabilities2");

        bool portability = macOs && available(Portability);
        if (portability) names.Add(Portability);

        return new(names, portability, surfaceCapabilities2);
    }

    /// <summary>
    /// Refuses unavailable caller or window-surface requirements by name; silently dropping one would leave an unusable instance.
    /// </summary>
    static List<string> Required(VulkanDeviceOptions options, Func<string, bool> available)
    {
        var required = new List<string>(options.InstanceExtensions ?? []);
        if (options.CreateSurface is not null) required.Add("VK_KHR_surface");

        required = required.Distinct(StringComparer.Ordinal).ToList();
        var missing = required.Where(name => !available(name)).ToArray();
        if (missing.Length > 0)
        {
            throw new VulkanException("Vulkan instance extensions unavailable: " + string.Join(", ", missing), Result.ErrorExtensionNotPresent);
        }

        return required;
    }
}
