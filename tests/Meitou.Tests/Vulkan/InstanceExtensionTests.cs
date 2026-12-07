using Meitou.Game.Rendering.Gpu.Core;
using Silk.NET.Vulkan;

namespace Meitou.Tests.Vulkan;

/// <summary>
/// Startup negotiation against synthetic loader capabilities, including cases unavailable on a working Vulkan test machine.
/// </summary>
public class InstanceExtensionTests
{
    /// <summary>
    /// Older Mac loaders must retain their surface requirements without being asked for an unsupported portability extension or flag.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Mac_surface_creation_uses_portability_only_when_the_loader_advertises_it(bool portabilityAvailable)
    {
        var options = new VulkanDeviceOptions { InstanceExtensions = ["VK_EXT_metal_surface"], CreateSurface = _ => default };
        var available = new HashSet<string> { "VK_KHR_surface", "VK_EXT_metal_surface" };
        if (portabilityAvailable) available.Add("VK_KHR_portability_enumeration");

        var plan = VulkanInstanceExtensions.Select(options, macOs: true, windows: false, debugUtils: false, layerSettings: false, available.Contains);

        Assert.Equal(available.Order(), plan.Names.Order());
        Assert.Equal(portabilityAvailable ? InstanceCreateFlags.EnumeratePortabilityBitKhr : 0, plan.Flags);
        Assert.False(plan.SurfaceCapabilities2);
    }

    /// <summary>
    /// A missing mandatory surface extension is reported by name before the opaque vkCreateInstance failure; supported names are kept out of it.
    /// </summary>
    [Theory]
    [InlineData("VK_KHR_surface")]
    [InlineData("VK_EXT_metal_surface")]
    public void Missing_required_surface_extensions_are_named(string missing)
    {
        var options = new VulkanDeviceOptions { InstanceExtensions = ["VK_EXT_metal_surface"], CreateSurface = _ => default };
        var error = Assert.Throws<VulkanException>(() => VulkanInstanceExtensions.Select(options,
            macOs: true, windows: false, debugUtils: false, layerSettings: false, name => name != missing));

        Assert.Equal(Result.ErrorExtensionNotPresent, error.Result);
        Assert.Contains(missing, error.Message);
        Assert.DoesNotContain(missing == "VK_KHR_surface" ? "VK_EXT_metal_surface" : "VK_KHR_surface", error.Message);
    }

    /// <summary>
    /// The real device entry point uses the capability check, so a caller sees the unavailable extension rather than only Vulkan's result code.
    /// </summary>
    [Fact, Slow]
    public void Device_startup_names_an_unavailable_caller_extension()
    {
        const string missing = "VK_MEITOU_unavailable_startup_test";
        try
        {
            var error = Assert.Throws<VulkanException>(() =>
            {
                using var device = VulkanDevice.Create(new VulkanDeviceOptions { Validation = false, InstanceExtensions = [missing] });
            });
            Assert.Equal(Result.ErrorExtensionNotPresent, error.Result);
            Assert.Contains(missing, error.Message);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or Silk.NET.Core.Loader.SymbolLoadingException)
        {
            Assert.Skip("No Vulkan loader: " + e.Message);
        }
    }

    /// <summary>
    /// Windows keeps its required surface and optional fullscreen/debug extensions once, without enabling Mac portability flags.
    /// </summary>
    [Fact]
    public void Windows_surface_extensions_are_deduplicated_and_layer_extensions_are_retained()
    {
        string[] required = ["VK_KHR_surface", "VK_KHR_win32_surface", "VK_EXT_debug_utils", "VK_KHR_get_surface_capabilities2"];
        var options = new VulkanDeviceOptions { InstanceExtensions = required, CreateSurface = _ => default };
        var available = new HashSet<string>(required) { "VK_KHR_portability_enumeration" };

        var plan = VulkanInstanceExtensions.Select(options, macOs: false, windows: true, debugUtils: true, layerSettings: true, available.Contains);

        Assert.Equal(required.Append("VK_EXT_layer_settings").Order(), plan.Names.Order());
        Assert.Equal((InstanceCreateFlags)0, plan.Flags);
        Assert.True(plan.SurfaceCapabilities2);
    }
}
