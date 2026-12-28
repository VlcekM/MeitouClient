using System.Runtime.InteropServices;
using Meitou.Platform;
using Meitou.Settings;

namespace Meitou.Launcher;

/// <summary>
/// What the launcher gives the game on macOS: Metal on Apple silicon, Vulkan through MoltenVK on an Intel Mac, when Homebrew (or a user-supplied
/// <c>DYLD_LIBRARY_PATH</c>) has it and the loader. The game itself owns the actual renderers; this only decides which one to start and keeps the
/// Vulkan loader out of the game's broad Homebrew dyld path.
/// </summary>
static class MacSupport
{
    /// <summary>
    /// The renderers' names as the game's <c>--renderer</c> takes them.
    /// </summary>
    public const string Metal = "metal", Vulkan = "vulkan";

    /// <summary>
    /// The game's option that names its renderer.
    /// </summary>
    const string RendererOption = "--renderer";

    /// <summary>
    /// The first eight bytes of a 64-bit Mach-O program for Intel Macs: the magic number 0xFEEDFACF, then the processor (x86-64), little-endian.
    /// </summary>
    static readonly byte[] IntelProgram = [0xCF, 0xFA, 0xED, 0xFE, 0x07, 0x00, 0x00, 0x01];

    /// <summary>
    /// Whether this Mac has Apple silicon, also when the launcher itself is the Intel build, run by Rosetta (.NET names the Mac's own processor then).
    /// </summary>
    public static bool AppleSilicon { get; } = OperatingSystem.IsMacOS() && RuntimeInformation.OSArchitecture == Architecture.Arm64;

    /// <summary>
    /// The renderer a release is started with: the one <paramref name="launchArguments"/> name with <c>--renderer</c>, else Metal on Apple silicon
    /// when the release (<paramref name="schema"/>) has it, else Vulkan. Always Vulkan off macOS.
    /// </summary>
    public static string Renderer(IEnumerable<string> launchArguments, SettingsSchema? schema)
    {
        if (!OperatingSystem.IsMacOS()) return Vulkan;

        string[] arguments = [.. launchArguments];
        int option = Array.LastIndexOf(arguments, RendererOption);
        if (option >= 0 && option + 1 < arguments.Length && arguments[option + 1].ToLowerInvariant() is Metal or Vulkan)
            return arguments[option + 1].ToLowerInvariant();

        return AppleSilicon && HasMetal(schema) ? Metal : Vulkan;
    }

    /// <summary>
    /// Whether a release has the Metal renderer: it lists its renderers in its settings schema; an old one without the list has only Vulkan.
    /// </summary>
    public static bool HasMetal(SettingsSchema? schema) => schema?.Renderers.Contains(Metal, StringComparer.OrdinalIgnoreCase) == true;

    /// <summary>
    /// Whether the program at <paramref name="path"/> is built for Intel Macs only.
    /// </summary>
    public static bool IsIntelProgram(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            Span<byte> header = stackalloc byte[IntelProgram.Length];
            return file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length && header.SequenceEqual(IntelProgram);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// libc's <c>sysctlbyname</c>, for the Mac's memory size.
    /// </summary>
    [DllImport("libc", SetLastError = true)]
    static extern int sysctlbyname(string name, out ulong oldp, ref ulong oldlenp, IntPtr newp, ulong newlen);

    /// <summary>
    /// The Mac's physical memory in bytes, or 0 when it cannot be read.
    /// </summary>
    public static ulong PhysicalMemoryBytes
    {
        get
        {
            if (!OperatingSystem.IsMacOS()) return 0;

            try
            {
                ulong value = 0, length = sizeof(ulong);
                return sysctlbyname("hw.memsize", out value, ref length, IntPtr.Zero, 0) == 0 ? value : 0;
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
                return 0;
            }
        }
    }

    /// <summary>
    /// The 8 GB Metal budget preset is offered on 16 GB machines and larger; an unknown size stays conservative.
    /// </summary>
    public static bool CanUseHighBudget => MacMemory.CanUseHighBudget(PhysicalMemoryBytes);

    /// <summary>
    /// The command that installs MoltenVK and the Vulkan loader with Homebrew; shown and copied for the player, never run by the launcher.
    /// </summary>
    public const string InstallVulkanCommand = "brew install molten-vk vulkan-loader";

    /// <summary>
    /// What the player is told when <see cref="AddVulkanEnvironment"/> finds MoltenVK or the loader missing.
    /// </summary>
    public static string VulkanMissing => LauncherText.Translate(
        "To draw with Vulkan on this Mac, Meitou needs MoltenVK and the Vulkan loader, and at least one of them is not installed. "
        + "Run '{1}' in a terminal, then try again. The command needs Homebrew (brew.sh).", InstallVulkanCommand);

    /// <summary>
    /// Points the game at a narrow folder holding the loader and MoltenVK, and sets the argument-buffer switch; false when either is not installed.
    /// </summary>
    public static bool AddVulkanEnvironment(IDictionary<string, string?> environment)
    {
        string[] folders = Candidates(environment.TryGetValue("DYLD_LIBRARY_PATH", out var existing) ? existing : null);
        string? source = folders.FirstOrDefault(dir => File.Exists(Path.Combine(dir, "libvulkan.1.dylib")));
        string? molten = folders.FirstOrDefault(dir => File.Exists(Path.Combine(dir, "libMoltenVK.dylib")));
        if (source is null || molten is null) return false;

        environment["DYLD_LIBRARY_PATH"] = LinkLibraries(source, molten) ?? source;
        if (!environment.TryGetValue("MVK_CONFIG_USE_METAL_ARGUMENT_BUFFERS", out var mvk) || string.IsNullOrEmpty(mvk))
            environment["MVK_CONFIG_USE_METAL_ARGUMENT_BUFFERS"] = "1";
        return true;
    }

    /// <summary>
    /// The folders to look for the loader and MoltenVK in: those of <paramref name="existing"/> (a DYLD_LIBRARY_PATH), then Homebrew's two prefixes.
    /// </summary>
    static string[] Candidates(string? existing) =>
        (existing ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Concat(["/opt/homebrew/lib", "/usr/local/lib"])
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// The loader is looked up by name from DYLD_LIBRARY_PATH; the ICD JSON still points MoltenVK at its absolute Homebrew path. Links the loader
    /// and MoltenVK into the home folder's <c>vulkan</c> folder and returns it; null when that fails.
    /// </summary>
    static string? LinkLibraries(string source, string molten)
    {
        try
        {
            var directory = Path.GetFullPath(Path.Combine(LauncherConfig.HomeDirectory, "vulkan"));
            Directory.CreateDirectory(directory);

            // Silk.NET 2.23 looks for libvulkan.dylib, then calls MoltenVK directly if missing. GLFW needs instances from the same loader.
            var loader = Path.Combine(directory, "libvulkan.1.dylib");
            Link(loader, Path.Combine(source, "libvulkan.1.dylib"));
            Link(Path.Combine(directory, "libvulkan.dylib"), loader);
            Link(Path.Combine(directory, "libMoltenVK.dylib"), Path.Combine(molten, "libMoltenVK.dylib"));
            return directory;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Makes <paramref name="path"/> a symbolic link to <paramref name="target"/>, replacing what is there (nothing when they are the same file).
    /// </summary>
    static void Link(string path, string target)
    {
        if (Path.GetFullPath(path) == Path.GetFullPath(target)) return;
        try
        {
            File.Delete(path);
        }
        catch (FileNotFoundException)
        {
        }
        File.CreateSymbolicLink(path, target);
    }
}
