using Silk.NET.Vulkan;

namespace Meitou.Game.Rendering.Gpu.Core;

/// <summary>
/// Vulkan on a Mac without MoltenVK or the Vulkan loader, which the player installs (docs/macos-port.md "Running"). The message says what was not
/// found (<paramref name="problem"/>), how to install both, and what else can cause it (<paramref name="hint"/>).
/// </summary>
internal sealed class MoltenVkMissingException(string problem, string hint = "") : VulkanException(
    problem + " Vulkan on a Mac needs MoltenVK and the Vulkan loader: run 'brew install molten-vk vulkan-loader' in a terminal (Homebrew: brew.sh), "
    + "then start Meitou again." + hint, Result.ErrorIncompatibleDriver);
