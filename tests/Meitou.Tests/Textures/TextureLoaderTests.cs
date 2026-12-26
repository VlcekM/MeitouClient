using Meitou.Content;
using Meitou.Data.Textures;

namespace Meitou.Tests.Textures;

public class TextureLoaderTests
{
    /// <summary>
    /// Every base-game <c>.tga</c> and <c>.jpg</c>, and separate samples of fixed and cached <c>.png</c> files, decode to RGBA8.
    /// </summary>
    [Fact]
    [Slow]
    public void Loads_base_game_png_tga_and_jpg()
    {
        var install = GameInstall.Locate();
        Assert.SkipWhen(install is null, "Kenshi install not configured (KENSHI_PATH or meitou.local.json).");

        var all = Directory.EnumerateFiles(install!.DataDirectory, "*", SearchOption.AllDirectories)
            .GroupBy(f => Path.GetExtension(f).ToLowerInvariant()).ToDictionary(g => g.Key, g => g.Order().ToList());
        // Kenshi saves item and building pictures under data/icons as it runs. Their count must not shift the sample of fixed textures.
        string icons = Path.Combine(install.DataDirectory, "icons") + Path.DirectorySeparatorChar;
        bool IsIcon(string path) => path.StartsWith(icons, StringComparison.OrdinalIgnoreCase);

        var png = all.GetValueOrDefault(".png", []);
        Assert.Equal(11, all.GetValueOrDefault(".tga", []).Count);
        Assert.Equal(507, png.Count(path => !IsIcon(path)));

        var files = all.GetValueOrDefault(".tga", []).Concat(all.GetValueOrDefault(".jpg", []))
            .Concat(png.GroupBy(IsIcon).SelectMany(group => group.Where((_, i) => i % 20 == 0)));
        foreach (var file in files)
        {
            var tex = TextureLoader.LoadFile(file, allMips: false);
            Assert.True(tex.Width > 0 && tex.Height > 0, file);
            Assert.Equal(tex.Width * tex.Height * 4, tex.Levels[0].Pixels.Length);
        }
    }
}
