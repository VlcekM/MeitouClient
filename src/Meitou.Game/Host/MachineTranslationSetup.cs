using Meitou.Content;
using Meitou.Localisation;
using Meitou.Translation;

namespace Meitou.Game.Host;

/// <summary>
/// Starts and stops the machine translation of shown text (<see cref="ShownTranslation"/>, docs/formats/localisation.md "Machine translation")
/// as the player's settings say (<see cref="UserConfig.MachineTranslation"/> and the rows after it on the Advanced page).
/// </summary>
static class MachineTranslationSetup
{
    /// <summary>
    /// The languages machine translation offers, by locale code: Kenshi's, then others players often have; "" the game's language.
    /// </summary>
    internal static readonly string[] Languages =
        ["", "en_GB", "de_DE", "es_ES", "fr_FR", "it_IT", "ja_JP", "ko_KR", "pt_BR", "ru_RU", "zh_CN", "zh_TW", "uk_UA", "pl_PL", "cs_CZ",
            "tr_TR", "nl_NL", "sv_SE", "hu_HU", "ro_RO", "th_TH", "vi_VN", "id_ID"];

    /// <summary>
    /// Each language's own name, by <see cref="Languages"/>' order after "".
    /// </summary>
    static readonly string[] Names =
        ["English", "Deutsch", "Español", "Français", "Italiano", "日本語", "한국어", "Português (Brasil)", "Русский", "简体中文", "繁體中文",
            "Українська", "Polski", "Čeština", "Türkçe", "Nederlands", "Svenska", "Magyar", "Română", "ไทย", "Tiếng Việt", "Bahasa Indonesia"];

    /// <summary>
    /// The services, by the Advanced page's choice.
    /// </summary>
    internal static readonly TranslatorKind[] Kinds =
        [TranslatorKind.Off, TranslatorKind.LibreTranslate, TranslatorKind.Google, TranslatorKind.Azure];

    /// <summary>
    /// The connection the services are asked through.
    /// </summary>
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>
    /// The translation running; null while off.
    /// </summary>
    internal static ShownTranslation? Running { get; private set; }

    /// <summary>
    /// What stopped the settings from starting a translation ("" nothing): a service that needs a key without one.
    /// </summary>
    internal static string Problem { get; private set; } = "";

    /// <summary>
    /// Stops the running translation and starts the one <paramref name="config"/> sets, if any.
    /// </summary>
    internal static void Apply(UserConfig config)
    {
        Running?.Dispose();
        Running = null;
        Problem = "";

        var kind = TranslatorSettings.KindOf(config.MachineTranslation);
        if (kind == TranslatorKind.Off) return;

        var settings = new TranslatorSettings(kind, config.MachineTranslationUrl, config.MachineTranslationKey, config.MachineTranslationRegion);
        if (MachineTranslators.Create(settings, Http) is not { } translator)
        {
            Problem = Loc.Tr("This service needs a key.");
            return;
        }

        string language = LanguageOf(config);
        Running = new ShownTranslation(translator, language, KeptFile(kind, language));
        Running.Start();
        Console.WriteLine($"machine translation: {TranslatorSettings.NameOf(kind)} into {language}, {Running.Known} translations kept");
    }

    /// <summary>
    /// The language <paramref name="config"/> translates into: its choice, or the game's language.
    /// </summary>
    internal static string LanguageOf(UserConfig config) =>
        config.MachineTranslationLanguage.Length > 0 ? config.MachineTranslationLanguage : Loc.Language.Code;

    /// <summary>
    /// The language choice's options: the game's language first, then each language's own name.
    /// </summary>
    internal static IReadOnlyList<string> LanguageNames() => [Loc.Tr("The game's language"), .. Names];

    /// <summary>
    /// The file a service's translations into a language are kept in, in Meitou's data folder.
    /// </summary>
    static string KeptFile(TranslatorKind kind, string language) =>
        DataFolder.Folder("translations", $"{TranslatorSettings.NameOf(kind)}.{language}.jsonl");
}
