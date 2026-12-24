using Meitou.Steam;

namespace Meitou.Tests.Content;

public sealed class SteamOverlayTests : IDisposable
{
    readonly string _home = Path.Combine(Path.GetTempPath(), "meitou-overlay-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_home)) Directory.Delete(_home, recursive: true);
    }

    string MakeRenderer()
    {
        string renderer = Path.Combine(_home, ".steam", "bin64", "gameoverlayrenderer.so");
        Directory.CreateDirectory(Path.GetDirectoryName(renderer)!);
        File.WriteAllText(renderer, "");
        return renderer;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void The_running_clients_renderer_is_preloaded(string? inherited)
    {
        string renderer = MakeRenderer();
        Assert.Equal(renderer, SteamOverlay.AddRenderer(inherited, _home));
    }

    [Fact]
    public void An_inherited_preload_is_kept()
    {
        string renderer = MakeRenderer();
        Assert.Equal(renderer + ":/usr/lib/libother.so", SteamOverlay.AddRenderer("/usr/lib/libother.so", _home));
    }

    [Fact]
    public void A_renderer_that_steam_preloaded_is_not_added_again()
    {
        MakeRenderer();
        Assert.Null(SteamOverlay.AddRenderer("/steam/ubuntu12_32/gameoverlayrenderer.so:/steam/steamrt64/gameoverlayrenderer.so", _home));
    }

    [Fact]
    public void Nothing_is_preloaded_without_steam()
    {
        Assert.Null(SteamOverlay.AddRenderer("/usr/lib/libother.so", _home));
    }
}
