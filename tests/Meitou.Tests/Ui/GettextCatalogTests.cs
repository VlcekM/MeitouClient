using Meitou.Game;
using Meitou.Game.Host.Input;
using Meitou.Game.Settings;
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

    // Every editable key binding has a dedicated hint rather than the generic "Choose the control for ..." fallback (#3379).
    [Fact]
    public void Every_editable_key_binding_has_explicit_hint()
    {
        foreach (var action in Enum.GetValues<InputAction>().Where(SettingsMenu.CanEditBinding))
        {
            string hint = SettingHints.BindingHint(action);
            Assert.False(hint.StartsWith("Choose the control for ", StringComparison.Ordinal),
                $"{action} fell back to generic hint: {hint}");
        }
    }

    // Key binding labels, confirmation prompts, placement notices and the secondary faction dye label are present in every built-in catalog (#3379).
    [Fact]
    public void Embedded_catalogs_cover_reported_meitou_ui_texts()
    {
        string[] required =
        [
            "Build Rotate Left",
            "Build Rotate Right",
            "Build Move Up",
            "Build Move Down",
            "Build Tilt Increase",
            "Build Tilt Decrease",
            "Build Undo",
            "Build Apply",
            "Toggle Photo Mode",
            "Rotate Item",
            "Edit Hud",
            "Open or close the HUD layout editor.",
            "Open Chat",
            "Toggle Players",
            "Attack Move",
            "There are other characters whose appearance haven't been changed. Are you sure you want to continue?",
            "Invalid placing floor number.",
            "That building is not available yet.",
            "Secondary",
        ];

        Assert.NotEmpty(MeitouTranslations.EmbeddedCodes);
        foreach (string code in MeitouTranslations.EmbeddedCodes)
        {
            var catalog = MeitouTranslations.Load(code, (string?)null);
            foreach (string id in required)
            {
                string? translated = catalog.Find(id);
                Assert.False(string.IsNullOrEmpty(translated), $"{code}.po is missing \"{id}\"");
            }
        }
    }

    // Ukrainian is a built-in catalogue Kenshi has no folder for, with the three plural forms of its own rule.
    [Theory]
    [InlineData(1, "1 мод")]
    [InlineData(3, "3 моди")]
    [InlineData(5, "5 модів")]
    [InlineData(11, "11 модів")]
    [InlineData(21, "21 мод")]
    [InlineData(22, "22 моди")]
    public void Ukrainian_catalog_is_embedded_with_its_plural_rule(long n, string expected)
    {
        Assert.Contains("uk_UA", MeitouTranslations.EmbeddedCodes);

        var catalog = MeitouTranslations.Load("uk_UA", (string?)null);
        string? form = catalog.FindPlural("{1} mod", n);

        Assert.Equal(expected, form?.Replace("{1}", n.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    /// <summary>
    /// No built-in text lost letters to a wrong encoding, which leaves a question mark (or the replacement character) where the source text has none.
    /// </summary>
    [Fact]
    public void Embedded_catalogs_have_no_letters_lost_to_a_wrong_encoding()
    {
        var damaged = new List<string>();
        foreach (string code in MeitouTranslations.EmbeddedCodes)
        {
            var catalog = MeitouTranslations.Load(code, (string?)null);
            foreach (string id in catalog.Messages.Select(m => m.Key))
            {
                foreach (string? form in Enumerable.Range(0, 200).Select(n => catalog.FindPlural(id, n)).Distinct())
                {
                    if (form!.Contains('\uFFFD') || (form.Contains('?') && !id.Contains('?')) || (form.Contains("??") && !id.Contains("??")))
                        damaged.Add($"{code}: {id} -> {form}");
                }
            }
        }

        Assert.Empty(damaged);
    }
}
