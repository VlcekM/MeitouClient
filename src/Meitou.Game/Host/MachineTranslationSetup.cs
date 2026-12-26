using Meitou.Content;
using Meitou.Localisation;
using Meitou.Translation;

namespace Meitou.Game.Host;

/// <summary>
/// Starts and stops the player's own translation service as their settings say (<see cref="UserConfig.MachineTranslation"/> and the rows after
/// it on the Interface page): the chat they read (<see cref="Chat"/>, replacing the server's translation, docs/replication.md "Chat
/// translation") and, when they also ask for it, the game's own text (<see cref="Running"/>, docs/formats/localisation.md "Machine
/// translation"). Both share one daily allowance.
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
    /// The services, by the Interface page's choice.
    /// </summary>
    internal static readonly TranslatorKind[] Kinds =
        [TranslatorKind.Off, TranslatorKind.LibreTranslate, TranslatorKind.Google, TranslatorKind.Azure];

    /// <summary>
    /// The guide's path on the wiki.
    /// </summary>
    const string GuidePath = "/meitouclient/translation";

    /// <summary>
    /// The characters a day Google or Azure is sent by default: about 1.5 million a month at most.
    /// </summary>
    internal const int DefaultDailyChars = 50_000;

    /// <summary>
    /// The daily limits the Interface page offers, in characters; 0 for no limit.
    /// </summary>
    internal static readonly int[] DailyLimits = [10_000, DefaultDailyChars, 100_000, 250_000, 500_000, 0];

    /// <summary>
    /// The connection the services are asked through.
    /// </summary>
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>
    /// The translation of the game's text running; null while off.
    /// </summary>
    internal static ShownTranslation? Running { get; private set; }

    /// <summary>
    /// The translation of the chat the player reads; null while the player has no service of their own.
    /// </summary>
    internal static ChatLineTranslation? Chat { get; private set; }

    /// <summary>
    /// The day's allowance both translations share; null with no limit or no service.
    /// </summary>
    internal static TranslationAllowance? Allowance { get; private set; }

    /// <summary>
    /// What stopped the settings from starting a translation ("" nothing): a service that needs a key without one.
    /// </summary>
    internal static string Problem { get; private set; } = "";

    /// <summary>
    /// Stops the running translation and starts the one <paramref name="config"/> sets, if any.
    /// </summary>
    internal static void Apply(UserConfig config)
    {
        Stop();
        Multiplayer.ChatTranslationChoices.Use(config);

        var kind = TranslatorSettings.KindOf(config.MachineTranslation);
        if (kind == TranslatorKind.Off) return;

        var settings = new TranslatorSettings(kind, config.MachineTranslationUrl, config.MachineTranslationKey, config.MachineTranslationRegion);
        if (MachineTranslators.Create(settings, Http) is not { } translator)
        {
            if (Billed(kind) && string.IsNullOrWhiteSpace(config.MachineTranslationKey))
                Problem = Loc.Tr("This service needs a key.");
            else
                Console.WriteLine("machine translation: invalid service URL or header value");
            return;
        }

        string language = LanguageOf(config);
        Allowance = AllowanceOf(kind, config);
        Chat = new ChatLineTranslation(translator, language, Allowance);
        Console.WriteLine($"machine translation: chat through {TranslatorSettings.NameOf(kind)} into {language}");
        if (!config.MachineTranslationGameText) return;

        Running = new ShownTranslation(translator, language, KeptFile(kind, language), Allowance);
        Running.Start();
        Console.WriteLine($"machine translation: game text into {language}, {Running.Known} translations kept");
    }

    /// <summary>
    /// Stops both translations.
    /// </summary>
    static void Stop()
    {
        Running?.Dispose();
        Running = null;
        Chat?.Dispose();
        Chat = null;
        Allowance = null;
        Problem = "";
    }

    /// <summary>
    /// The characters sent since the service started, by both translations.
    /// </summary>
    internal static long CharactersSent => (Running?.CharactersSent ?? 0) + (Chat?.CharactersSent ?? 0);

    /// <summary>
    /// Whether the day's limit is reached: the game text's translation holds texts back, or the shared allowance has nothing left (chat alone).
    /// </summary>
    internal static bool LimitReached => Running is { LimitReached: true } || Allowance is { PerDay: > 0 } day && day.Left() == 0;

    /// <summary>
    /// The service's last error, either translation's; null for none.
    /// </summary>
    internal static string? LastError => Running?.LastError ?? Chat?.LastError;

    /// <summary>
    /// The day's allowance for <paramref name="kind"/>: Google and Azure bill by the character, so they get <paramref name="config"/>'s limit,
    /// counted per service in Meitou's data folder whatever the language; LibreTranslate none.
    /// </summary>
    internal static TranslationAllowance? AllowanceOf(TranslatorKind kind, UserConfig config) => Billed(kind)
        ? new TranslationAllowance(config.MachineTranslationDailyChars,
            DataFolder.Folder("translations", $"{TranslatorSettings.NameOf(kind)}.usage.json"))
        : null;

    /// <summary>
    /// Whether <paramref name="kind"/> bills by the character sent.
    /// </summary>
    internal static bool Billed(TranslatorKind kind) => kind is TranslatorKind.Google or TranslatorKind.Azure;

    /// <summary>
    /// The wiki's guide to setting a translation service up: its page in the language of <paramref name="code"/> (a locale code) where the wiki
    /// has one, else the English page.
    /// </summary>
    internal static string GuideUrl(string code)
    {
        string language = code.Length >= 2 ? code[..2].ToLowerInvariant() : "";
        string prefix = language is "ja" or "ru" or "uk" or "zh" ? "/" + language : "";
        return Ui.BrowserLink.KenshiWiki(prefix + GuidePath);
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
