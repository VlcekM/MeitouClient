using Meitou.Data.Ogre;
using Meitou.Game.Host;

namespace Meitou.Tests.Ui;

/// <summary>
/// The Meitou loading screen's pictures (<see cref="LoadingScreen.Pictures"/>, docs/game/ui-screens.md "Loading screen"): the game's numbered ones,
/// and apart from them the other <c>loading_screen*.dds</c> pictures enabled mods add, which the Mod loading screens setting's Meitou side shows.
/// </summary>
public sealed class LoadingScreenPicturesTests : IDisposable
{
    /// <summary>
    /// A fresh folder for the resource folders' files.
    /// </summary>
    readonly string _root = Path.Combine(Path.GetTempPath(), "meitou-loading-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    /// <summary>
    /// Writes an empty file at <paramref name="relative"/> and returns its full path.
    /// </summary>
    string Touch(string relative)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return Path.GetFullPath(path);
    }

    [Fact]
    public void Numbered_pictures_come_from_the_lookup_and_the_other_names_once_each_in_name_order()
    {
        string[] shipped = ["loading_screen1.dds", "loading_screen2.dds", "loading_screen12.dds"];
        string? Resolve(string name) => shipped.Contains(name) ? "/data/" + name : null;
        string[] found =
        [
            "/data/gui/loading_screen1.dds",
            "/mods/B/gui/loading_screen_b.dds",
            "/mods/A/gui/Loading_Screen_A.DDS",
            "/mods/C/gui/loading_screen_b.dds",
            "/mods/C/gui/loading_screen12.dds",
            "/mods/C/gui/loading_screen99.dds",
            "/mods/C/gui/loading_screen_c.png",
        ];

        var (numbered, extra) = LoadingScreen.Pictures(Resolve, found);

        Assert.Equal(shipped, numbered);

        // A numbered name a mod ships is found by the lookup (it replaces the game's); a number past the looked-for ones counts as a mod's own.
        Assert.Equal(["loading_screen99.dds", "Loading_Screen_A.DDS", "loading_screen_b.dds"], extra);
    }

    [Fact]
    public void Picture_files_are_found_in_every_resource_folder_in_any_case()
    {
        var game = Touch("data/gui/loading_screen1.dds");
        Touch("data/gui/other.dds");
        File.WriteAllText(Path.Combine(_root, "resources.cfg"), "[GUI]\nFileSystem=./data/gui\n");
        var resources = OgreScriptResources.ReadConfig(Path.Combine(_root, "resources.cfg"), _root);

        Touch("mods/M/M.mod");
        var mod = Touch("mods/M/gui/Loading_Screen_M.dds");
        var loose = Touch("mods/M/loading_screen_root.dds");
        resources.AddModFolder(Path.Combine(_root, "mods", "M"));

        var files = LoadingScreen.PictureFiles(resources).Select(Path.GetFullPath).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(new[] { game, loose, mod }.Order(StringComparer.Ordinal), files);
    }

    [Fact]
    public void Mod_pictures_are_on_by_default()
    {
        Assert.True(new UserConfig().ModLoadingScreens);
    }
}
