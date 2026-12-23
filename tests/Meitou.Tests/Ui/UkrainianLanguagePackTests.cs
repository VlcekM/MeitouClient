using System.Text.RegularExpressions;
using System.Xml.Linq;
using Meitou.Content;
using Meitou.Localisation;
using Meitou.Data.Ui;

namespace Meitou.Tests.Ui;

/// <summary>
/// The Ukrainian language folder Meitou ships (assets/locale/uk_UA, docs/formats/localisation.md): used when the install has none, and complete.
/// </summary>
public sealed partial class UkrainianLanguagePackTests : IDisposable
{
    /// <summary>
    /// A scratch folder holding a fake install and a fake built-in locale root.
    /// </summary>
    readonly string _root = Path.Combine(Path.GetTempPath(), "meitou-uk-" + Guid.NewGuid().ToString("N"));

    /// <summary>
    /// The shipped folder, as the build copies it beside the tests.
    /// </summary>
    static readonly string Shipped = Path.Combine(GameLanguage.BuiltInLocaleRoot, "uk_UA");

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    // An install without locale/uk_UA takes Meitou's folder: its fonts, tips and names as the overlay and its main.po as the messages.
    [Fact]
    public void Built_in_folder_stands_in_for_a_missing_install_folder()
    {
        var install = FakeInstall("uk_UA");
        string builtIn = Path.Combine(_root, "builtin");
        Directory.CreateDirectory(Path.Combine(builtIn, "uk_UA", "LC_MESSAGES"));

        var language = GameLanguage.Detect(install, [], builtIn);

        Assert.Equal("uk_UA", language.Code);
        Assert.Equal(Path.Combine(builtIn, "uk_UA"), language.OverlayFolder);
        Assert.Equal(Path.Combine(builtIn, "uk_UA", "LC_MESSAGES"), language.MessagesDirectory);
        Assert.Null(language.CoreTranslationFile);
    }

    // The install's own folder wins over Meitou's, so a newer or corrected translation dropped into Kenshi replaces the shipped one.
    [Fact]
    public void Install_folder_wins_over_the_built_in_one()
    {
        var install = FakeInstall("uk_UA");
        string own = Path.Combine(install.Root, "locale", "uk_UA");
        Directory.CreateDirectory(own);
        string builtIn = Path.Combine(_root, "builtin");
        Directory.CreateDirectory(Path.Combine(builtIn, "uk_UA", "LC_MESSAGES"));

        var language = GameLanguage.Detect(install, [], builtIn);

        Assert.Equal(own, language.OverlayFolder);
        Assert.Null(language.MessagesDirectory);
    }

    // English never takes a folder, built in or not.
    [Fact]
    public void English_takes_no_built_in_folder()
    {
        var install = FakeInstall("en_GB");
        string builtIn = Path.Combine(_root, "builtin");
        Directory.CreateDirectory(Path.Combine(builtIn, "en_GB"));

        var language = GameLanguage.Detect(install, [], builtIn);

        Assert.True(language.IsDefault);
        Assert.Null(language.OverlayFolder);
    }

    // The shipped catalogue of Kenshi's interface: every message translated, its placeholders kept, no dashes, Ukrainian plurals.
    [Fact]
    public void Shipped_interface_catalogue_is_complete()
    {
        var catalog = GettextCatalog.Load(Path.Combine(Shipped, "LC_MESSAGES"));

        Assert.True(catalog.Count > 2000, $"only {catalog.Count} messages");
        foreach (var (id, text) in catalog.Messages)
        {
            Assert.False(string.IsNullOrWhiteSpace(text) && !string.IsNullOrWhiteSpace(id), $"\"{id}\" is untranslated");
            Assert.Equal(Placeholders(id), Placeholders(text));
            Assert.DoesNotContain('—', text);
            Assert.DoesNotContain('–', text);
        }

        Assert.Equal("Без мети", catalog.Find("Aimless"));
        Assert.Equal("{1,num} година", catalog.FindPlural("{1,num} hour", 21));
        Assert.Equal("{1,num} години", catalog.FindPlural("{1,num} hour", 3));
        Assert.Equal("{1,num} годин", catalog.FindPlural("{1,num} hour", 11));
    }

    // Every font resource draws every Ukrainian letter and the apostrophe, in a face of the game's own.
    [Fact]
    public void Shipped_fonts_cover_the_Ukrainian_alphabet()
    {
        var resources = XDocument.Load(Path.Combine(Shipped, "gui", "fonts", "kenshi_fonts.xml")).Root!.Elements("Resource").ToList();
        string alphabet = "АБВГҐДЕЄЖЗИІЇЙКЛМНОПРСТУФХЦЧШЩЬЮЯабвгґдеєжзиіїйклмнопрстуфхцчшщьюя’";

        Assert.Equal(12, resources.Count);
        foreach (var resource in resources)
        {
            var font = MyGuiTrueTypeFont.Read(resource);
            Assert.NotNull(font);
            Assert.StartsWith("Exo2-", font.Source, StringComparison.Ordinal);
            foreach (char letter in alphabet)
                Assert.True(font.Codes.Contains(letter), $"{resource.Attribute("name")?.Value} lacks {letter}");
        }
    }

    // The loading tips and the random names are there, one per line, in Ukrainian.
    [Theory]
    [InlineData("tips.txt")]
    [InlineData("namesM.txt")]
    [InlineData("namesF.txt")]
    [InlineData("namesMF.txt")]
    public void Shipped_text_files_are_Ukrainian(string name)
    {
        string[] lines = [.. File.ReadAllLines(Path.Combine(Shipped, name)).Where(l => l.Trim().Length > 0)];

        Assert.True(lines.Length > 30, $"{name} has {lines.Length} lines");
        Assert.All(lines, l => Assert.Matches(Cyrillic(), l));
        Assert.All(lines, l => Assert.DoesNotContain('—', l));
    }

    /// <summary>
    /// An install under the scratch folder whose settings.cfg selects <paramref name="code"/>.
    /// </summary>
    GameInstall FakeInstall(string code)
    {
        string root = Path.Combine(_root, "kenshi");
        Directory.CreateDirectory(Path.Combine(root, "data"));
        File.WriteAllText(Path.Combine(root, "data", "gamedata.base"), "");
        File.WriteAllText(Path.Combine(root, "settings.cfg"), $"language={code}\nsteam_language=\n");
        return GameInstall.Open(root);
    }

    /// <summary>
    /// The <c>{N...}</c> placeholders of <paramref name="text"/>, sorted.
    /// </summary>
    static string[] Placeholders(string text) => [.. Placeholder().Matches(text).Select(m => m.Value).Order(StringComparer.Ordinal)];

    [GeneratedRegex(@"\{\d+[^}]*\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"[\u0400-\u04FF]")]
    private static partial Regex Cyrillic();
}
