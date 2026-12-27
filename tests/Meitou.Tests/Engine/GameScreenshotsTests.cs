using Meitou.Game.Host;

namespace Meitou.Tests.Engine;

/// <summary>
/// Screenshot fallback handling (<see cref="GameScreenshots.Save(string, Action{string}, Func{string?})"/>): saves to the OS pictures folder when
/// writable, falls back to the install folder's <c>_screens</c> when blocked, and returns null without throwing if both fail (#4086).
/// </summary>
public class GameScreenshotsTests
{
    /// <summary>
    /// Creates a disposable temporary directory for isolating <c>screens.cfg</c> and screenshot paths.
    /// </summary>
    static string TempRoot()
    {
        string dir = Path.Combine(Path.GetTempPath(), "meitou-shots-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>
    /// Writes directly to the pictures folder when it is writable without touching the install fallback.
    /// </summary>
    [Fact]
    public void Save_uses_pictures_folder_when_writable()
    {
        string root = TempRoot();
        try
        {
            string pictures = Path.Combine(root, "Pictures", "Meitou");
            var attempts = new List<string>();
            string? saved = GameScreenshots.Save(root, attempts.Add, () => pictures);

            Assert.NotNull(saved);
            Assert.StartsWith(pictures, saved, StringComparison.Ordinal);
            Assert.EndsWith(".png", saved, StringComparison.Ordinal);
            Assert.Single(attempts);
            Assert.False(File.Exists(Path.Combine(root, GameScreenshots.ConfigFile)));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Falls back to <c>_screens/screenshot_1.png</c> and updates <c>screens.cfg</c> when the pictures folder throws <see cref="FileNotFoundException"/>
    /// (as Windows Controlled folder access does).
    /// </summary>
    [Fact]
    public void Save_falls_back_to_install_folder_when_pictures_folder_is_blocked()
    {
        string root = TempRoot();
        try
        {
            string pictures = Path.Combine(root, "Blocked", "Meitou");
            string? saved = GameScreenshots.Save(root, path =>
            {
                if (path.StartsWith(pictures, StringComparison.Ordinal)) throw new FileNotFoundException("blocked");
            }, () => pictures);

            Assert.Equal(Path.Combine(root, GameScreenshots.Folder, "screenshot_1.png"), saved);
            Assert.Contains("count=1", File.ReadAllText(Path.Combine(root, GameScreenshots.ConfigFile)), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Returns null without throwing when both the pictures folder and the install fallback fail with permission errors.
    /// </summary>
    [Fact]
    public void Save_returns_null_without_throwing_when_both_locations_fail()
    {
        string root = TempRoot();
        try
        {
            string pictures = Path.Combine(root, "Blocked", "Meitou");
            string? saved = GameScreenshots.Save(root, _ => throw new UnauthorizedAccessException("denied"), () => pictures);

            Assert.Null(saved);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
