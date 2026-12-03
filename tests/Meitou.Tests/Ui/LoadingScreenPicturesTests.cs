using Meitou.Data;
using Meitou.Data.Ogre;
using Meitou.Game.Host;

namespace Meitou.Tests.Ui;

/// <summary>
/// The Meitou loading screen's pictures (<see cref="LoadingPictures"/>, docs/game/ui-screens.md "Loading screen"): the game's numbered ones, and
/// apart from them the other <c>loading_screen*.dds</c> pictures enabled mods add, each with its mod, which the Mod loading screens setting's
/// Meitou side shows unless the player turned that mod's pictures off.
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

    /// <summary>
    /// The load order entry of mod <paramref name="name"/> in mods/<paramref name="name"/>.
    /// </summary>
    LoadOrderEntry Mod(string name) => new(name + ".mod", Path.Combine(_root, "mods", name, name + ".mod"));

    [Fact]
    public void Numbered_pictures_come_from_the_lookup_and_the_other_names_once_each_in_name_order_with_their_mod()
    {
        var game = Touch("data/gui/loading_screen1.dds");
        Touch("data/gui/loading_screen2.dds");
        Touch("data/gui/loading_screen_base.dds");
        var a = Touch("mods/A/gui/Loading_Screen_A.DDS");
        Touch("mods/B/gui/loading_screen_b.dds");
        var lateB = Touch("mods/AB/gui/loading_screen_b.dds");
        var number = Touch("mods/AB/gui/loading_screen12.dds");
        var high = Touch("mods/AB/gui/loading_screen99.dds");
        Touch("mods/AB/gui/loading_screen_c.png");
        string[] found = Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();

        // The lookup gives the file drawn for a name: a later mod's wins.
        var drawn = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["loading_screen1.dds"] = game, ["loading_screen2.dds"] = game, ["loading_screen12.dds"] = number,
            ["Loading_Screen_A.DDS"] = a, ["loading_screen_b.dds"] = lateB, ["loading_screen99.dds"] = high,
            ["loading_screen_base.dds"] = Path.Combine(_root, "data", "gui", "loading_screen_base.dds"),
        };
        var core = new LoadOrderEntry("gamedata.base", Path.Combine(_root, "data", "gamedata.base"));

        var pictures = LoadingPictures.Find(n => drawn.GetValueOrDefault(n), found, [core, Mod("A"), Mod("B"), Mod("AB")]);

        Assert.Equal(["loading_screen1.dds", "loading_screen2.dds", "loading_screen12.dds"], pictures.Numbered);

        // A numbered name a mod ships is found by the lookup (it replaces the game's); a number past the looked-for ones counts as a mod's own.
        // Mod AB's folder name starts like A's, and the core files' folder is no mod's.
        LoadingPicture[] extra =
        [
            new("loading_screen99.dds", "AB"),
            new("Loading_Screen_A.DDS", "A"),
            new("loading_screen_b.dds", "AB"),
            new("loading_screen_base.dds", null),
        ];
        Assert.Equal(extra, pictures.Extra);
        Assert.Equal(["loading_screen99.dds", "loading_screen_b.dds"], pictures.OfMod("ab"));
        Assert.Empty(pictures.OfMod("B"));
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

        var files = LoadingPictures.Files(resources).Select(Path.GetFullPath).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(new[] { game, loose, mod }.Order(StringComparer.Ordinal), files);
    }

    [Fact]
    public void Mod_pictures_show_by_default_and_each_mods_can_be_turned_off()
    {
        var config = new UserConfig();
        var mine = new LoadingPicture("loading_screen_mine.dds", "Mine");
        var theirs = new LoadingPicture("loading_screen_theirs.dds", "Theirs");
        var loose = new LoadingPicture("loading_screen_loose.dds", null);

        Assert.True(config.ModLoadingScreens);
        Assert.True(config.ShowsLoadingPicture(mine));

        config.ShowLoadingPictures("mine", false);
        Assert.False(config.ShowsLoadingPicture(mine));
        Assert.True(config.ShowsLoadingPicture(theirs));
        Assert.True(config.ShowsLoadingPicture(loose));

        config.ShowLoadingPictures("MINE", true);
        Assert.True(config.ShowsLoadingPicture(mine));
        Assert.Empty(config.HiddenLoadingScreenMods);

        // The setting's Faithful side leaves every mod's pictures out.
        config.ModLoadingScreens = false;
        Assert.False(config.ShowsLoadingPicture(theirs));
        Assert.False(config.ShowsLoadingPicture(loose));
    }
}
