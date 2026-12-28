using System.Collections.Concurrent;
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
        int generation = Interlocked.Increment(ref s_generation);
        Chat = new ChatLineTranslation(translator, language, Allowance);
        Chat.Failed += (failures, error) => Report(generation, TranslationPart.Chat, failures, error);
        Console.WriteLine($"machine translation: chat through {TranslatorSettings.NameOf(kind)} into {language}");
        if (!config.MachineTranslationGameText) return;

        Running = new ShownTranslation(translator, language, KeptFile(kind, language), Allowance);
        Running.Failed += (failures, error) => Report(generation, TranslationPart.GameText, failures, error);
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
        Interlocked.Increment(ref s_generation);
        ReportedFailures.Clear();
    }

    /// <summary>
    /// The characters sent since the service started, by both translations.
    /// </summary>
    internal static long CharactersSent => (Running?.CharactersSent ?? 0) + (Chat?.CharactersSent ?? 0);

    /// <summary>
    /// Whether the day's limit is reached: the game text's translation holds texts back, or the shared allowance has nothing left (chat alone).
    /// </summary>
    internal static bool LimitReached => Running is { LimitReached: true } || Allowance is { PerDay: > 0 } day && day.Left() == 0;

    #region Failures

    /// <summary>
    /// What a failure was translating.
    /// </summary>
    internal enum TranslationPart
    {
        /// <summary>
        /// Other players' chat.
        /// </summary>
        Chat,

        /// <summary>
        /// The game's own text.
        /// </summary>
        GameText,
    }

    /// <summary>
    /// The failures the translations reported since the game's thread last took them: what failed, the failures in a row, the error.
    /// </summary>
    static readonly ConcurrentQueue<(TranslationPart Part, int Failures, string Error)> ReportedFailures = new();

    /// <summary>
    /// Which start of the translations is current: a failure an earlier one reports after <see cref="Apply"/> replaced it is dropped.
    /// </summary>
    static int s_generation;

    /// <summary>
    /// Queues a failure of the translations of <paramref name="generation"/> for the game's thread, if they are still the current ones.
    /// </summary>
    static void Report(int generation, TranslationPart part, int failures, string error)
    {
        if (generation == Volatile.Read(ref s_generation)) ReportedFailures.Enqueue((part, failures, error));
    }

    /// <summary>
    /// The on-screen messages for the failures since the last call, one each (game's thread): a failure counted against the limit, or, at
    /// the limit, that the translation stopped until its settings change or the game restarts.
    /// </summary>
    internal static List<string> TakeFailureNotices()
    {
        List<string> notices = [];
        while (ReportedFailures.TryDequeue(out var failure)) notices.Add(FailureNotice(failure.Part, failure.Failures, failure.Error));

        return notices;
    }

    /// <summary>
    /// The message for <paramref name="part"/>'s failure number <paramref name="failures"/> in a row, with the service's <paramref name="error"/>.
    /// </summary>
    internal static string FailureNotice(TranslationPart part, int failures, string error)
    {
        if (failures >= MachineTranslators.MaxFailures)
            return Stopped(part == TranslationPart.Chat, part == TranslationPart.GameText) + " " + Loc.Tr("Last error: {1}", error);

        return part == TranslationPart.Chat
            ? Loc.Tr("Chat translation failed ({1} of {2}): {3}", failures, MachineTranslators.MaxFailures, error)
            : Loc.Tr("Game text translation failed ({1} of {2}): {3}", failures, MachineTranslators.MaxFailures, error);
    }

    /// <summary>
    /// What the settings say in red while a translation does not work ("" while all do): a service missing its key, or a translation that
    /// gave up after <see cref="MachineTranslators.MaxFailures"/> failures in a row, with the last error.
    /// </summary>
    internal static string StoppedNote()
    {
        if (Problem.Length > 0) return Problem;

        bool chat = Chat is { Stopped: true }, gameText = Running is { Stopped: true };
        if (!chat && !gameText) return "";

        string note = Stopped(chat, gameText);
        string? error = chat && !gameText ? Chat?.LastError : gameText && !chat ? Running?.LastError : LastError;
        return error is not null ? note + " " + Loc.Tr("Last error: {1}", error) : note;
    }

    /// <summary>
    /// That the chat's translation (<paramref name="chat"/>), the game text's (<paramref name="gameText"/>) or both stopped after
    /// <see cref="MachineTranslators.MaxFailures"/> failures in a row, and until when.
    /// </summary>
    static string Stopped(bool chat, bool gameText)
    {
        int max = MachineTranslators.MaxFailures;
        string stopped = chat && gameText ? Loc.Tr("Chat and game text translation stopped after {1} failures in a row.", max)
            : chat ? Loc.Tr("Chat translation stopped after {1} failures in a row.", max)
            : Loc.Tr("Game text translation stopped after {1} failures in a row.", max);

        return stopped + " " + Loc.Tr("It won't try again until you change a translation setting or restart the game.");
    }

    #endregion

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
