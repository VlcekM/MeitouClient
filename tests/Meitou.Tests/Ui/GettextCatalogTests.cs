using Meitou.Localisation;

namespace Meitou.Tests.Ui;

public class GettextCatalogTests
{
    // A layout captions "SKILLS" where the catalog keys "Skills" (docs/native-ui.md "Text of a layout").
    [Fact]
    public void Layout_caption_finds_its_translation_ignoring_case()
    {
        var catalog = GettextCatalog.ReadPo("msgid \"Skills\"\nmsgstr \"技能\"\n\nmsgid \"Map\"\nmsgstr \"地图\"\n\nmsgid \"MAP\"\nmsgstr \"大地图\"\n");

        Assert.Null(catalog.Find("SKILLS"));
        Assert.Equal("技能", catalog.FindIgnoringCase("SKILLS"));
        Assert.Equal("地图", catalog.FindIgnoringCase("map"));
        Assert.Null(catalog.FindIgnoringCase("WEAPON I"));

        catalog.Add(GettextCatalog.ReadPo("msgid \"Weapon I\"\nmsgstr \"武器1\"\n"));
        Assert.Equal("武器1", catalog.FindIgnoringCase("WEAPON I"));
    }

    [Fact]
    public void BuiltIn_locale_catalogs_have_no_encoding_corrupted_question_marks()
    {
        var assembly = typeof(GettextCatalog).Assembly;
        var resources = assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith("Meitou.locale.", StringComparison.Ordinal) && n.EndsWith(".po", StringComparison.Ordinal))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(resources);

        var corrupted = new List<string>();
        foreach (string resource in resources)
        {
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
            var catalog = GettextCatalog.ReadPo(reader.ReadToEnd());
            foreach (var (key, value) in catalog.Messages)
            {
                if (value.Contains('\uFFFD')
                    || (value.Contains('?') && !key.Contains('?'))
                    || (value.Contains("??") && !key.Contains("??")))
                    corrupted.Add($"{resource}: {key} -> {value}");
            }
        }

        Assert.Empty(corrupted);
    }
}
