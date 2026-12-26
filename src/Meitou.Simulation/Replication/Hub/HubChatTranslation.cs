using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Translation;

namespace Meitou.Simulation.Replication.Hub;

/// <summary>
/// The server's chat translation (docs/replication.md "Chat translation"): a player's line goes out at once as it was said; then, when the server
/// has a translator, the line's channel is translated and its sender lets their lines be translated, it is translated once into each language
/// its readers asked for that is not the sender's, off the tick thread, and each reader who still shows translations is sent it
/// (<see cref="ServerMessage.ChatTranslated"/>). Mentions and links are kept as they are. A daily budget of characters caps what is sent.
/// </summary>
sealed partial class HubChatTranslation(HubSettings settings, HubStats stats) : IDisposable
{
    #region State

    /// <summary>
    /// The most translations remembered, so a line said again ("gg", "hello") is not sent again.
    /// </summary>
    const int MaxRemembered = 2000;

    /// <summary>
    /// The most lines being translated at once; a line past it goes untranslated.
    /// </summary>
    const int MaxInFlight = 32;

    /// <summary>
    /// A shout's mark (a line's first <c>#</c>), a mention (<c>@name</c>) or a link: kept as it is.
    /// </summary>
    [GeneratedRegex(@"^#|@\S+|https?://\S+")]
    private static partial Regex Kept();

    /// <summary>
    /// The translations done, waiting for the tick thread to send them.
    /// </summary>
    readonly ConcurrentQueue<Done> _done = new();

    /// <summary>
    /// Translations already made, by text and language.
    /// </summary>
    readonly ConcurrentDictionary<(string Text, string Language), string> _remembered = new();

    /// <summary>
    /// The writer translations are built in (tick thread).
    /// </summary>
    readonly WireWriter _writer = new(1024);

    /// <summary>
    /// Stops the translations under way when the hub ends.
    /// </summary>
    readonly CancellationTokenSource _stop = new();

    /// <summary>
    /// The last line number given (tick thread).
    /// </summary>
    uint _lastId;

    /// <summary>
    /// The day (UTC) <see cref="_spentToday"/> counts, and what was sent that day (tick thread).
    /// </summary>
    DateOnly _day;

    /// <summary>
    /// The characters sent today.
    /// </summary>
    long _spentToday;

    /// <summary>
    /// The lines being translated.
    /// </summary>
    int _inFlight;

    /// <summary>
    /// The day the budget's end was last logged.
    /// </summary>
    DateOnly _toldSpent;

    /// <summary>
    /// A translation to send: the line, its language, its text and the readers it is for.
    /// </summary>
    readonly record struct Done(uint Id, string Language, string Text, IReadOnlyList<HubClient> Readers);

    /// <summary>
    /// Whether the server translates chat.
    /// </summary>
    public bool On => settings.ChatTranslator is not null;

    /// <summary>
    /// The flags the chat roster carries for a server of <paramref name="settings"/>.
    /// </summary>
    public static ChatServerFlags FlagsOf(HubSettings settings) => settings.ChatTranslator is not { } translator ? ChatServerFlags.None
        : ChatServerFlags.Translation | (MachineTranslators.NeedsAttribution(translator.Kind) ? ChatServerFlags.TranslationByGoogle : 0);

    /// <inheritdoc/>
    public void Dispose()
    {
        _stop.Cancel();
        _writer.Dispose();
    }

    #endregion

    #region Offering

    /// <summary>
    /// The number for a player's next line: one a translation can follow while the server translates, else 0.
    /// </summary>
    public uint NextId()
    {
        if (!On) return 0;

        _lastId = _lastId == uint.MaxValue ? 1 : _lastId + 1;
        return _lastId;
    }

    /// <summary>
    /// Translates <paramref name="line"/>, which <paramref name="sender"/> said and <paramref name="audience"/> was sent, into its readers'
    /// languages, if its channel is translated and its sender allows it (tick thread).
    /// </summary>
    public void Offer(ChatLine line, HubClient sender, IReadOnlyList<HubClient> audience, DateTime now)
    {
        if (settings.ChatTranslator is not { } translator || line.Id == 0) return;
        if (!settings.ChatTranslationChannels.Contains(line.Channel)) return;
        if (!sender.ChatTranslation.HasFlag(ChatTranslationChoice.TranslateMine)) return;

        foreach (var (language, readers) in Readers(sender, audience))
        {
            if (_remembered.TryGetValue((line.Text, language), out string? known))
            {
                _done.Enqueue(new Done(line.Id, language, known, readers));
                continue;
            }

            if (!Spend(line.Text, now)) return;

            Start(translator, line, language, readers);
        }
    }

    /// <summary>
    /// The readers of <paramref name="audience"/> who want translations, by their language: not the sender, a language told and not the sender's.
    /// </summary>
    static IEnumerable<(string Language, IReadOnlyList<HubClient> Readers)> Readers(HubClient sender, IReadOnlyList<HubClient> audience) =>
        audience
            .Where(c => !ReferenceEquals(c, sender) && c.ChatLanguage.Length > 0 && c.ChatTranslation.HasFlag(ChatTranslationChoice.ShowTranslations))
            .Where(c => !MachineTranslators.Same(c.ChatLanguage, sender.ChatLanguage))
            .GroupBy(c => c.ChatLanguage, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, (IReadOnlyList<HubClient>)[.. g]));

    /// <summary>
    /// Takes <paramref name="text"/>'s characters from today's budget; false, nothing taken, when they do not fit or too many lines are under way.
    /// </summary>
    bool Spend(string text, DateTime now)
    {
        var day = DateOnly.FromDateTime(now.ToUniversalTime());
        if (day != _day)
        {
            _day = day;
            _spentToday = 0;
        }

        long characters = HubStats.CodePoints(text);
        bool over = settings.ChatTranslationDailyChars > 0 && _spentToday + characters > settings.ChatTranslationDailyChars;
        if (over && _toldSpent != day)
        {
            _toldSpent = day;
            Console.WriteLine($"chat      translation stopped for today: {_spentToday} of {settings.ChatTranslationDailyChars} characters used");
        }

        if (over || Volatile.Read(ref _inFlight) >= MaxInFlight) return false;

        _spentToday += characters;
        stats.CountTranslated(characters);
        return true;
    }

    /// <summary>
    /// Sends <paramref name="line"/> to <paramref name="translator"/> for <paramref name="language"/>, off the tick thread.
    /// </summary>
    void Start(IMachineTranslator translator, ChatLine line, string language, IReadOnlyList<HubClient> readers)
    {
        Interlocked.Increment(ref _inFlight);
        var token = _stop.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                if (await TranslateAsync(translator, line.Text, language, token).ConfigureAwait(false) is { } text)
                    _done.Enqueue(new Done(line.Id, language, text, readers));
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }, token);
    }

    /// <summary>
    /// <paramref name="text"/> in <paramref name="language"/>, remembered; null when the service failed (logged), gave nothing usable, or found the
    /// text already in that language.
    /// </summary>
    async Task<string?> TranslateAsync(IMachineTranslator translator, string text, string language, CancellationToken cancel)
    {
        var shield = new TranslationShield(text, Kept());
        if (!shield.HasWords) return null;

        try
        {
            var answers = await translator.TranslateAsync([shield.Html], language, null, cancel).ConfigureAwait(false);
            if (answers.Count == 0 || answers[0] is not { } answer || MachineTranslators.Same(answer.Detected, language)) return null;
            if (shield.Restore(answer.Html) is not { } restored || restored == text) return null;

            Remember(text, language, restored);
            return restored;
        }
        catch (Exception e) when (e is HttpRequestException or MachineTranslationException or TaskCanceledException)
        {
            if (!cancel.IsCancellationRequested) Console.WriteLine($"chat      translation into {language} failed: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// Remembers a translation, forgetting them all first when full.
    /// </summary>
    void Remember(string text, string language, string translation)
    {
        if (_remembered.Count >= MaxRemembered) _remembered.Clear();
        _remembered[(text, language)] = translation;
    }

    #endregion

    #region Sending

    /// <summary>
    /// Sends the translations done to their readers still connected, still in that language and still showing translations (tick thread).
    /// </summary>
    public void Deliver()
    {
        if (settings.ChatTranslator is not { } translator) return;

        while (_done.TryDequeue(out var done))
        {
            _writer.Reset();
            HubProtocol.WriteChatTranslated(_writer, done.Id, done.Text, translator.Kind);
            foreach (var reader in done.Readers.Where(r => Wants(r, done.Language))) reader.Connection.TrySend(_writer.Written);
        }
    }

    /// <summary>
    /// Whether <paramref name="reader"/> still wants a translation into <paramref name="language"/>.
    /// </summary>
    static bool Wants(HubClient reader, string language) =>
        reader.Phase == ClientPhase.Active && reader.ChatTranslation.HasFlag(ChatTranslationChoice.ShowTranslations)
        && string.Equals(reader.ChatLanguage, language, StringComparison.OrdinalIgnoreCase);

    #endregion
}
