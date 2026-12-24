using System.Text.RegularExpressions;
using System.Xml.Linq;
using Meitou.Content;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Dialogue;
using Meitou.Data.Ui;
using Meitou.Localisation;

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

    // The install's own folder wins over Meitou's for each resource it has, so a newer or corrected translation dropped into Kenshi replaces the
    // shipped one, while what it lacks still comes from Meitou's.
    [Fact]
    public void Install_folder_wins_over_the_built_in_one()
    {
        var install = FakeInstall("uk_UA");
        string own = Path.Combine(install.Root, "locale", "uk_UA");
        Directory.CreateDirectory(Path.Combine(own, "gui"));
        string builtIn = Path.Combine(_root, "builtin");
        Directory.CreateDirectory(Path.Combine(builtIn, "uk_UA", "LC_MESSAGES"));
        File.WriteAllText(Path.Combine(builtIn, "uk_UA", "uk_UA.translation.json"), "{}");

        var language = GameLanguage.Detect(install, [], builtIn);

        Assert.Equal(own, language.OverlayFolder);
        Assert.Equal(Path.Combine(builtIn, "uk_UA", "LC_MESSAGES"), language.MessagesDirectory);
        Assert.Equal(Path.Combine(builtIn, "uk_UA", "uk_UA.translation.json"), language.CoreTranslationFile);

        Directory.CreateDirectory(Path.Combine(own, "LC_MESSAGES"));
        File.WriteAllBytes(Path.Combine(own, "uk_UA.translation"), []);
        language = GameLanguage.Detect(install, [], builtIn);

        Assert.Equal(Path.Combine(own, "LC_MESSAGES"), language.MessagesDirectory);
        Assert.Equal(Path.Combine(own, "uk_UA.translation"), language.CoreTranslationFile);
    }

    // A meitou.po alone in the install's folder (a tweak of Meitou's texts) applies over the built-in texts and leaves Meitou's folder in place:
    // its fonts, interface catalogue and record translation.
    [Fact]
    public void A_meitou_po_alone_keeps_the_built_in_folder()
    {
        var install = FakeInstall("uk_UA");
        string own = Path.Combine(install.Root, "locale", "uk_UA");
        Directory.CreateDirectory(own);
        string tweak = Path.Combine(own, MeitouTranslations.OverrideFile);
        File.WriteAllText(tweak, "");
        string shipped = Path.Combine(_root, "builtin", "uk_UA");
        Directory.CreateDirectory(Path.Combine(shipped, "LC_MESSAGES"));
        Directory.CreateDirectory(Path.Combine(shipped, "gui", "fonts"));
        File.WriteAllText(Path.Combine(shipped, "uk_UA.translation.json"), "{}");

        var language = GameLanguage.Detect(install, [], Path.Combine(_root, "builtin"));

        Assert.Equal(shipped, language.OverlayFolder);
        Assert.Equal(Path.Combine(shipped, "LC_MESSAGES"), language.MessagesDirectory);
        Assert.Equal(Path.Combine(shipped, "uk_UA.translation.json"), language.CoreTranslationFile);
        Assert.Equal([tweak], language.MeitouFiles);
    }

    // Without a built-in folder the install's folder is the overlay whatever it holds, as in the original.
    [Fact]
    public void Install_folder_alone_is_the_overlay_even_empty()
    {
        var install = FakeInstall("uk_UA");
        string own = Path.Combine(install.Root, "locale", "uk_UA");
        Directory.CreateDirectory(own);

        var language = GameLanguage.Detect(install, [], Path.Combine(_root, "builtin"));

        Assert.Equal(own, language.OverlayFolder);
        Assert.Null(language.MessagesDirectory);
        Assert.Null(language.CoreTranslationFile);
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

    // The built-in folder's record translation is the language's core translation when the folder has no binary one.
    [Fact]
    public void Built_in_folder_supplies_its_record_translation()
    {
        var install = FakeInstall("uk_UA");
        string folder = Path.Combine(_root, "builtin", "uk_UA");
        Directory.CreateDirectory(folder);
        string texts = Path.Combine(folder, "uk_UA.translation.json");
        File.WriteAllText(texts, "{}");

        Assert.Equal(texts, GameLanguage.Detect(install, [], Path.Combine(_root, "builtin")).CoreTranslationFile);

        string binary = Path.Combine(folder, "uk_UA.translation");
        File.WriteAllBytes(binary, []);
        Assert.Equal(binary, GameLanguage.Detect(install, [], Path.Combine(_root, "builtin")).CoreTranslationFile);
    }

    // The shipped record translation: item, place, building, character and research names and texts, keyed by record id, in letters the shipped
    // fonts draw, with no dashes or semicolons, and only the string fields the original's translations set.
    [Fact]
    public void Shipped_record_translation_is_Ukrainian()
    {
        var entries = RecordTextFile.Read(Path.Combine(Shipped, "uk_UA.translation.json")).Records;
        var codes = MyGuiTrueTypeFont.Read(XDocument.Load(Path.Combine(Shipped, "gui", "fonts", "kenshi_fonts.xml")).Root!.Element("Resource")!)!.Codes;
        string[] fields = ["Description", "description", "building category", "building group", "category", "inventory content name",
            "building name", "string", "company description", "unexplored name", "display name"];

        Assert.True(entries.Count > 2500, $"only {entries.Count} records");
        Assert.True(entries.Count(e => e.Name is not null && Cyrillic().IsMatch(e.Name)) > 2000);
        foreach (var entry in entries)
        {
            Assert.Matches(RecordId(), entry.StringId);
            Assert.All(entry.Strings.Keys, k => Assert.True(fields.Contains(k) || DialogueField().IsMatch(k), $"{entry.StringId}: field {k}"));
            foreach (string text in entry.Strings.Values.Append(entry.Name ?? ""))
            {
                Assert.DoesNotContain('—', text);
                Assert.DoesNotContain('–', text);
                Assert.DoesNotContain(';', text);
                Assert.All(text.Where(c => c is not '\n' and not '\t'), c => Assert.True(codes.Contains(c), $"{entry.StringId}: no glyph for {c}"));
            }
        }

        var byId = entries.ToDictionary(e => e.StringId);
        Assert.Equal("Сталеві злитки", byId["579-gamedata.base"].Name);
        Assert.Equal("Катана", byId["476-gamedata.base"].Name);
        Assert.Equal("Барк", byId["1076-gamedata.base"].Name);
    }

    // The shipped dialogue: every line translated, gendered words written only through the word swaps the file defines.
    [Fact]
    public void Shipped_dialogue_uses_only_its_own_word_swaps()
    {
        var contents = RecordTextFile.Read(Path.Combine(Shipped, "uk_UA.translation.json"));
        var swaps = contents.WordSwaps.ToDictionary(s => s.Name);
        string[] lines = [.. contents.Records.SelectMany(e => e.Strings.Where(s => DialogueField().IsMatch(s.Key)).Select(s => s.Value))];

        Assert.True(lines.Length > 35000, $"only {lines.Length} dialogue lines");
        Assert.True(swaps.Count >= 28, $"only {swaps.Count} word swaps");
        foreach (var swap in swaps.Values)
        {
            Assert.Equal(swap.Name.EndsWith('1') ? Talker.Target : Talker.Me, swap.Who);
            Assert.Equal(swap.Name.TrimEnd('1'), swap.Male + "_" + swap.Female);
        }

        foreach (string line in lines)
        {
            foreach (Match token in Token().Matches(line))
            {
                string name = token.Groups[1].Value;
                if (Cyrillic().IsMatch(name)) Assert.True(swaps.ContainsKey(name), $"undefined word swap /{name}/ in: {line}");
            }

            Assert.DoesNotMatch(LatinWord(), Token().Replace(line, ""));
        }
    }

    // A line that uses a word swap reads right for a man and for a woman.
    [Fact]
    public void Shipped_word_swaps_make_both_forms()
    {
        var swaps = RecordTextFile.Read(Path.Combine(Shipped, "uk_UA.translation.json")).WordSwaps.ToDictionary(s => s.Name);

        Assert.Equal(("зробив", "зробила"), Both("зроби/в_ла/", swaps));
        Assert.Equal(("готовий", "готова"), Both("готов/ий_а1/", swaps));
        Assert.Equal(("повернувся", "повернулася"), Both("поверну/вся_лася1/", swaps));
        Assert.Equal(("міг", "могла"), Both("м/іг_огла/", swaps));
    }

    static (string Male, string Female) Both(string text, Dictionary<string, RecordTextFile.GenderSwap> swaps) =>
        (Token().Replace(text, m => swaps[m.Groups[1].Value].Male), Token().Replace(text, m => swaps[m.Groups[1].Value].Female));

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

    // A name the game drops in unchanged never meets a masculine past tense or adjective of its own: a noun in front carries the gender.
    [Fact]
    public void Names_dropped_into_messages_assume_no_gender()
    {
        var catalog = GettextCatalog.Load(Path.Combine(Shipped, "LC_MESSAGES"));

        foreach (var (_, text) in catalog.Messages)
            Assert.DoesNotMatch(NameWithMasculineWord(), text);

        Assert.Equal("Персонаж {1} загинув.", catalog.Find("{1} is dead."));
        Assert.Equal("Ваше маскування: {1}", catalog.Find("You are currently disguised as {1}"));
    }

    // The words a review settled: the crime Assault, Burglary, the Assassination skill, the map and the backpack.
    [Fact]
    public void Shipped_texts_use_the_settled_words()
    {
        var catalog = GettextCatalog.Load(Path.Combine(Shipped, "LC_MESSAGES"));
        string[] files = ["tips.txt", "uk_UA.translation.json", Path.Combine("LC_MESSAGES", "main.po")];

        Assert.Equal("Напад", catalog.Find("Assault"));
        Assert.Equal("Крадіжка зі зламом", catalog.Find("Burglary"));
        Assert.Equal("Тихе оглушення", catalog.Find("Assassination"));
        foreach (string file in files)
            Assert.DoesNotMatch(RetiredWord(), File.ReadAllText(Path.Combine(Shipped, file)));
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

    // Every character of Meitou's own Ukrainian texts is one the shipped fonts draw, so Faithful mode shows none as a substitute.
    [Fact]
    public void Shipped_fonts_draw_every_character_of_Meitous_texts()
    {
        var resources = XDocument.Load(Path.Combine(Shipped, "gui", "fonts", "kenshi_fonts.xml")).Root!.Elements("Resource");
        string used = string.Concat(MeitouTranslations.Load("uk_UA", (string?)null).Messages.Select(m => m.Value));

        foreach (var resource in resources)
        {
            var font = MyGuiTrueTypeFont.Read(resource)!;
            foreach (char c in used.Where(c => c is not '\n' and not '\t').Distinct())
                Assert.True(font.Codes.Contains(c), $"{resource.Attribute("name")?.Value} lacks U+{(int)c:X4}");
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

    [GeneratedRegex(@"^\{1\} (помер|загинув|мертвий|вбитий|поранений)\b")]
    private static partial Regex NameWithMasculineWord();

    [GeneratedRegex(@"(?i)\b(мап[аиуі]|наплічник\w*|роботехнік\w*|квартирна крадіжка|тихе вирубання)\b")]
    private static partial Regex RetiredWord();

    [GeneratedRegex(@"^text\d+$")]
    private static partial Regex DialogueField();

    [GeneratedRegex(@"/([^/\n]*)/")]
    private static partial Regex Token();

    // A Latin word that is no leftover token name (in capitals) or Roman numeral.
    [GeneratedRegex(@"\b(?![A-Z_]{2,}\b|[IVX]+\b)[A-Za-z]+")]
    private static partial Regex LatinWord();

    [GeneratedRegex(@"^\S(.*\S)?$")]
    private static partial Regex RecordId();

    [GeneratedRegex(@"[\u0400-\u04FF]")]
    private static partial Regex Cyrillic();
}
