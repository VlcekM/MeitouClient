using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Ui;
using Meitou.Game.Tutorials;
using Meitou.Modding;
using Meitou.Tests.Simulation;
using Xunit;

namespace Meitou.Tests.Modding;

/// <summary>
/// Mods' tutorials in the Tutorials window (<see cref="ModContext.AddTutorial"/>, docs/modding.md "Tutorials").
/// </summary>
public sealed class ModTutorialTests
{
    /// <summary>
    /// A loaded mod with id <paramref name="id"/> and no files.
    /// </summary>
    static LoadedMod FakeMod(string id) => new(
        new ModInfo(id, Path.GetTempPath(), default(ModSource)),
        new CodeModManifest(id, ModApi.Version, [], "Test.Mod", null, null));

    /// <summary>
    /// An open context of mod <paramref name="id"/> on <paramref name="registry"/>.
    /// </summary>
    static ModContext Context(ModRegistry registry, string id) =>
        new(FakeMod(id), registry, new GameDatabase(), SyntheticTown.Data(SyntheticTown.Database()), () => null);

    /// <summary>
    /// Ends <paramref name="context"/>'s registration and takes it into <paramref name="registry"/>.
    /// </summary>
    static void Commit(ModRegistry registry, ModContext context)
    {
        context.Open = false;
        registry.Commit(context.Id, context.Pending);
    }

    [Fact]
    public void Mod_tutorials_follow_the_games_rows_in_load_order()
    {
        var registry = new ModRegistry();
        var first = Context(registry, "test.first");
        var a = first.AddTutorial("Families", "Page one", "Page two");
        var b = first.AddTutorial("Cribs", "Only page");
        Assert.Equal(-1, a.Row);
        Commit(registry, first);
        var second = Context(registry, "test.second");
        var c = second.AddTutorial("Farming", "Plant");
        Commit(registry, second);

        int games = TutorialCatalog.Items.Length;
        Assert.Equal([games, games + 1, games + 2], new[] { a.Row, b.Row, c.Row });
        Assert.Equal([a, b, c], registry.Tutorials);
        Assert.Equal("test.second", c.Mod);
    }

    [Fact]
    public void A_tutorial_keeps_its_own_copy_of_the_pages()
    {
        var registry = new ModRegistry();
        var context = Context(registry, "test.copy");
        string[] pages = ["One", "Two"];
        var tutorial = context.AddTutorial("Title", pages);
        pages[0] = "Changed";

        Assert.Equal(["One", "Two"], tutorial.Pages);
    }

    [Theory]
    [InlineData("", new[] { "Page" })]
    [InlineData("  ", new[] { "Page" })]
    [InlineData("Title", new string[0])]
    [InlineData("Title", new[] { "Page", " " })]
    public void A_tutorial_needs_a_title_and_pages(string title, string[] pages)
    {
        var context = Context(new ModRegistry(), "test.bad");

        Assert.ThrowsAny<ArgumentException>(() => context.AddTutorial(title, pages));
        Assert.Empty(context.Pending.Tutorials);
    }

    [Fact]
    public void Tutorials_are_added_only_during_initialize()
    {
        var context = Context(new ModRegistry(), "test.late");
        context.Open = false;

        Assert.Throws<InvalidOperationException>(() => context.AddTutorial("Title", "Page"));
    }

    [Fact]
    public void The_window_lists_the_games_rows_then_the_mods_through_their_translations()
    {
        var registry = new ModRegistry();
        var context = Context(registry, "test.rows");
        context.AddTranslations(context.Language, [new("Families", "Familien"), new("Page two", "Seite zwei")]);
        var tutorial = context.AddTutorial("Families", "Page one", "Page two");
        Commit(registry, context);
        var texts = TutorialCatalog.From([new PotEntry([("kenshi/TutorialsData.cpp", TutorialCatalog.Items[0].Title)], "Basic Controls")]);
        var rows = new TutorialRows(texts, registry.Tutorials);

        Assert.Equal(TutorialCatalog.Items.Length + 1, rows.Count);
        Assert.False(TutorialRows.IsMod(tutorial.Row - 1));
        Assert.True(TutorialRows.IsMod(tutorial.Row));
        Assert.Equal("Basic Controls", rows.Title(0));
        Assert.Equal(TutorialCatalog.Items[0].Pages.Length, rows.PageCount(0));
        Assert.Equal("Familien", rows.Title(tutorial.Row));
        Assert.Equal(2, rows.PageCount(tutorial.Row));
        Assert.Equal("Page one", rows.Page(tutorial.Row, 0));
        Assert.Equal("Seite zwei", rows.Page(tutorial.Row, 1));
    }
}
