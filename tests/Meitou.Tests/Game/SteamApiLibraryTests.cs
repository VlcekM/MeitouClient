using Meitou.Game.Host;

namespace Meitou.Tests.Game;

/// <summary>
/// Where the game finds the Steam API library on Linux (docs/launcher.md "Steam overlay and play time"): a copy shipped beside the executable
/// first, then <c>MEITOU_STEAM_API_PATH</c>, then <c>steam-runtime/</c> in the working directory; none skips Steamworks.
/// </summary>
public sealed class SteamApiLibraryTests : IDisposable
{
    /// <summary>
    /// A temporary folder holding the executable's folder, the configured folder and the working directory.
    /// </summary>
    readonly string _root = Directory.CreateTempSubdirectory("meitou-steam-api-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void BundledCopyComesFirstThenTheConfiguredPathThenSteamRuntime()
    {
        string bundled = Library("app");
        string configured = Library("sdk");
        string local = Library(Path.Combine("work", "steam-runtime"));
        string app = Path.Combine(_root, "app");
        string sdk = Path.Combine(_root, "sdk");
        string work = Path.Combine(_root, "work");

        Assert.Equal(bundled, SteamApiLibrary.FindLinux(app, sdk, work, out _));

        File.Delete(bundled);
        Assert.Equal(configured, SteamApiLibrary.FindLinux(app, sdk, work, out _));
        Assert.Equal(configured, SteamApiLibrary.FindLinux(app, configured, work, out _));

        File.Delete(configured);
        Assert.Equal(local, SteamApiLibrary.FindLinux(app, sdk, work, out _));
    }

    [Fact]
    public void NoLibrarySkipsWithTheReason()
    {
        string app = Directory.CreateDirectory(Path.Combine(_root, "app")).FullName;

        Assert.Null(SteamApiLibrary.FindLinux(app, null, _root, out string? skipped));
        Assert.Contains("libsteam_api.so", skipped);
        Assert.Contains("MEITOU_STEAM_API_PATH", skipped);
    }

    /// <summary>
    /// Writes an empty <c>libsteam_api.so</c> in <paramref name="folder"/> under the root; answers its path.
    /// </summary>
    string Library(string folder)
    {
        string path = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, folder)).FullName, "libsteam_api.so");
        File.WriteAllText(path, "");
        return path;
    }
}
