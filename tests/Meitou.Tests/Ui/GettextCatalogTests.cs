using Meitou.Game;
using Meitou.Game.Host.Input;
using Meitou.Game.Settings;
using Meitou.Localisation;

namespace Meitou.Tests.Ui;

public class GettextCatalogTests
{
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
