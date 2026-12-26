using System.Collections.Concurrent;

namespace Meitou.Translation;

/// <summary>
/// A player's own translation of the chat lines they read (docs/replication.md "Chat translation"), through their own service, in place of the
/// server's: each line is sent once (a text already translated is answered from memory), within the day's <see cref="TranslationAllowance"/>,
/// off the asking thread; the asking thread takes the answers with <see cref="TryTake"/>. A line already in the language, or one whose answer
/// lost a token, stays as it is.
/// </summary>
public sealed class ChatLineTranslation : IDisposable
{
    #region State

    /// <summary>
    /// The most translations remembered; past it the memory starts again.
    /// </summary>
    const int MaxRemembered = 2000;

    /// <summary>
    /// The service.
    /// </summary>
    readonly IMachineTranslator _translator;

    /// <summary>
    /// The language translated into (a locale code such as <c>de_DE</c>).
    /// </summary>
    readonly string _language;

    /// <summary>
    /// Translations already made, by source text; "" where the text stays as it is.
    /// </summary>
    readonly ConcurrentDictionary<string, string> _remembered = new(StringComparer.Ordinal);

    /// <summary>
    /// The translations ready for the asking thread.
    /// </summary>
    readonly ConcurrentQueue<(long Key, string Text)> _done = new();

    /// <summary>
    /// One request at a time, so lines arrive in order and a burst of chat is not a burst of requests.
    /// </summary>
    readonly SemaphoreSlim _one = new(1);

    /// <summary>
    /// Stops the requests under way.
    /// </summary>
    readonly CancellationTokenSource _stop = new();

    /// <summary>
    /// The failed requests in a row.
    /// </summary>
    int _failures;

    /// <summary>
    /// The characters sent since it started (<see cref="CharactersSent"/>).
    /// </summary>
    long _sent;

    /// <summary>
    /// Translates chat into <paramref name="language"/> through <paramref name="translator"/>, within <paramref name="allowance"/> (null: no limit).
    /// </summary>
    public ChatLineTranslation(IMachineTranslator translator, string language, TranslationAllowance? allowance)
    {
        _translator = translator;
        _language = language;
        Allowance = allowance;
    }

    /// <summary>
    /// The service's kind, which a translated line names.
    /// </summary>
    public TranslatorKind Kind => _translator.Kind;

    /// <summary>
    /// The day's allowance of characters; null for no limit.
    /// </summary>
    public TranslationAllowance? Allowance { get; }

    /// <summary>
    /// The service's last error; null when the last request worked.
    /// </summary>
    public string? LastError { get; private set; }

    /// <summary>
    /// The characters sent since it started.
    /// </summary>
    public long CharactersSent => Interlocked.Read(ref _sent);

    /// <summary>
    /// Whether it still translates: not stopped, not given up after failures in a row, and with room left in the day's allowance. While it does
    /// not, the server's translations stand in for it (docs/replication.md "Chat translation").
    /// </summary>
    public bool Working => !_stop.IsCancellationRequested && !Stopped && (Allowance is null || Allowance.Left() > 0);

    /// <summary>
    /// The failed requests in a row.
    /// </summary>
    public int Failures => Volatile.Read(ref _failures);

    /// <summary>
    /// Whether it gave up after <see cref="MachineTranslators.MaxFailures"/> failed requests in a row; it asks again only once it is made anew.
    /// </summary>
    public bool Stopped => Failures >= MachineTranslators.MaxFailures;

    /// <summary>
    /// Raised on a worker thread at each failed request: the failures in a row and the service's error.
    /// </summary>
    public event Action<int, string>? Failed;

    /// <inheritdoc/>
    public void Dispose()
    {
        _stop.Cancel();
    }

    #endregion

    #region Asking

    /// <summary>
    /// Translates <paramref name="text"/>, the line the caller knows as <paramref name="key"/>; its translation is taken later with
    /// <see cref="TryTake"/>. Returns the task that does it (tests wait for it).
    /// </summary>
    public Task Offer(long key, string text)
    {
        if (_stop.IsCancellationRequested || Stopped || string.IsNullOrWhiteSpace(text)) return Task.CompletedTask;

        if (_remembered.TryGetValue(text, out string? known))
        {
            if (known.Length > 0) _done.Enqueue((key, known));
            return Task.CompletedTask;
        }

        return Task.Run(() => TranslateAsync(key, text, _stop.Token));
    }

    /// <summary>
    /// The next translation ready: the line's key and its text; false when none is.
    /// </summary>
    public bool TryTake(out long key, out string text)
    {
        bool taken = _done.TryDequeue(out var done);
        (key, text) = done;
        text ??= "";
        return taken;
    }

    /// <summary>
    /// Sends <paramref name="text"/> and queues its translation; a refusal is counted and said, and the line stays as it is. A text the request
    /// before it translated (the same line said twice in a burst) is answered from memory once its turn comes.
    /// </summary>
    async Task TranslateAsync(long key, string text, CancellationToken stop)
    {
        try
        {
            await _one.WaitAsync(stop).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            // A burst queued before the limit was reached stops here instead of sending past MaxFailures or raising Stopped again.
            if (Stopped) return;

            if (_remembered.TryGetValue(text, out string? known))
            {
                if (known.Length > 0) _done.Enqueue((key, known));
                return;
            }

            if (Answer(await AskAsync(text, stop).ConfigureAwait(false), text) is { Length: > 0 } translated) _done.Enqueue((key, translated));
        }
        catch (Exception e) when (e is HttpRequestException or MachineTranslationException or TaskCanceledException)
        {
            if (stop.IsCancellationRequested) return;

            int failures = Interlocked.Increment(ref _failures);
            LastError = e.Message;
            Console.WriteLine($"chat translation: {_translator.Kind} failed ({failures}): {e.Message}");
            Failed?.Invoke(failures, e.Message);
        }
        finally
        {
            _one.Release();
        }
    }

    /// <summary>
    /// Asks the service for <paramref name="text"/>'s translation; null when the day's allowance has no room for it or it has no words.
    /// </summary>
    async Task<(TranslationShield Shield, MachineTranslated? Answer)?> AskAsync(string text, CancellationToken stop)
    {
        var shield = new TranslationShield(text, TranslationShield.ChatTokens());
        if (!shield.HasWords) return null;
        if (Allowance is not null && !Allowance.TryTake(shield.Html.Length)) return null;

        Interlocked.Add(ref _sent, shield.Html.Length);
        try
        {
            var answers = await _translator.TranslateAsync([shield.Html], _language, null, stop).ConfigureAwait(false);
            Volatile.Write(ref _failures, 0);
            LastError = null;
            return (shield, answers.Count > 0 ? answers[0] : null);
        }
        catch (Exception e) when (e is HttpRequestException or MachineTranslationException or TaskCanceledException)
        {
            Allowance?.Refund(shield.Html.Length);
            throw;
        }
    }

    /// <summary>
    /// What <paramref name="text"/> shows from <paramref name="asked"/>, remembered: its translation, or "" (as it is) for none, a broken one,
    /// the same text, or a text already in the language. Nothing is remembered for a line not sent.
    /// </summary>
    string Answer((TranslationShield Shield, MachineTranslated? Answer)? asked, string text)
    {
        if (asked is not { } got) return "";

        string translation = got.Answer is null || MachineTranslators.Same(got.Answer.Detected, _language) ? ""
            : got.Shield.Restore(got.Answer.Html) is { } restored && restored != text ? restored : "";
        if (_remembered.Count >= MaxRemembered) _remembered.Clear();
        _remembered[text] = translation;
        return translation;
    }

    #endregion
}
