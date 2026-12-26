using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Meitou.Localisation;

namespace Meitou.Translation;

/// <summary>
/// Machine translation of the text the game shows (docs/formats/localisation.md "Machine translation"): the interface's messages that no catalog
/// translated, records' texts (item names and descriptions among them) and dialogue lines, into one language, through one
/// <see cref="IMachineTranslator"/>. It is <see cref="ShownText"/>'s last pass: a text is shown as it is until its translation comes back, then
/// <see cref="ShownText.Refresh"/> shows the translation. Texts a catalog or a mod's source already changed, and names of their own, are left
/// alone. Translations are kept in a file, so each text is sent once; texts that differ only in their numbers (a counter, a timer) are sent
/// <see cref="MaxVariants"/> times at most, and a <see cref="TranslationAllowance"/> caps the characters sent a day. Display only, like every
/// shown text.
/// </summary>
public sealed partial class ShownTranslation : IDisposable
{
    #region State

    /// <summary>
    /// The most texts one request sends.
    /// </summary>
    const int BatchTexts = 100;

    /// <summary>
    /// The most characters one request sends.
    /// </summary>
    const int BatchChars = 20000;

    /// <summary>
    /// The longest text sent; a longer one stays as it is.
    /// </summary>
    const int MaxChars = ShownText.MaxText;

    /// <summary>
    /// The most translations read from the file.
    /// </summary>
    const int MaxKept = 500_000;

    /// <summary>
    /// The most texts sent that differ only in their numbers: a text that shows a live count changes all the time, and each change would be a
    /// new text sent again.
    /// </summary>
    public const int MaxVariants = 8;

    /// <summary>
    /// How long the worker waits for a new text while the day's allowance is spent before it tries again.
    /// </summary>
    static readonly TimeSpan HeldWait = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The service.
    /// </summary>
    readonly IMachineTranslator _translator;

    /// <summary>
    /// The language translated into (a locale code such as <c>de_DE</c>).
    /// </summary>
    readonly string _language;

    /// <summary>
    /// The file translations are kept in; null for none.
    /// </summary>
    readonly string? _file;

    /// <summary>
    /// The translations known, by source text; "" where the text stays as it is (already in the language, or nothing to translate).
    /// </summary>
    readonly ConcurrentDictionary<string, string> _known = new(StringComparer.Ordinal);

    /// <summary>
    /// The texts waiting for, or in, a request.
    /// </summary>
    readonly ConcurrentDictionary<string, byte> _pending = new(StringComparer.Ordinal);

    /// <summary>
    /// The texts waiting, in the order they were first shown.
    /// </summary>
    readonly ConcurrentQueue<string> _queue = new();

    /// <summary>
    /// How many texts of each shape (<see cref="Shape"/>: digits as <c>#</c>) were sent or kept.
    /// </summary>
    readonly ConcurrentDictionary<string, int> _variants = new(StringComparer.Ordinal);

    /// <summary>
    /// Released when a text is queued.
    /// </summary>
    readonly SemaphoreSlim _signal = new(0);

    /// <summary>
    /// Stops the worker.
    /// </summary>
    readonly CancellationTokenSource _stop = new();

    /// <summary>
    /// Held while the file is written.
    /// </summary>
    readonly Lock _writing = new();

    /// <summary>
    /// The pass as <see cref="ShownText.Machine"/> holds it, so <see cref="Dispose"/> removes only its own.
    /// </summary>
    readonly Func<ShownTextContext, string?> _pass;

    /// <summary>
    /// The worker sending the queued texts; null until <see cref="Start"/>.
    /// </summary>
    Task? _worker;

    /// <summary>
    /// The characters sent so far.
    /// </summary>
    long _sent;

    /// <summary>
    /// Translates into <paramref name="language"/> through <paramref name="translator"/>, keeping translations in <paramref name="file"/> (null:
    /// none).
    /// </summary>
    public ShownTranslation(IMachineTranslator translator, string language, string? file)
        : this(translator, language, file, null)
    {
    }

    /// <summary>
    /// Translates into <paramref name="language"/> through <paramref name="translator"/>, keeping translations in <paramref name="file"/> (null:
    /// none) and sending no more each day than <paramref name="allowance"/> allows (null: no limit).
    /// </summary>
    public ShownTranslation(IMachineTranslator translator, string language, string? file, TranslationAllowance? allowance)
    {
        _translator = translator;
        _language = language;
        _file = file;
        Allowance = allowance;
        _pass = Shown;
    }

    /// <summary>
    /// The day's allowance of characters; null for no limit.
    /// </summary>
    public TranslationAllowance? Allowance { get; }

    /// <summary>
    /// Whether the last request was held back because the day's allowance was spent: texts show as they are until the next day.
    /// </summary>
    public bool LimitReached { get; private set; }

    /// <summary>
    /// The characters sent to the service since <see cref="Start"/> (each counts; services bill by them).
    /// </summary>
    public long CharactersSent => Interlocked.Read(ref _sent);

    /// <summary>
    /// The service's last error; null when the last request worked.
    /// </summary>
    public string? LastError { get; private set; }

    /// <summary>
    /// The failed requests in a row.
    /// </summary>
    public int Failures { get; private set; }

    /// <summary>
    /// Whether it gave up after <see cref="MachineTranslators.MaxFailures"/> failed requests in a row; it asks again only once it is made anew.
    /// </summary>
    public bool Stopped => Failures >= MachineTranslators.MaxFailures;

    /// <summary>
    /// Raised on the worker's thread at each failed request: the failures in a row and the service's error.
    /// </summary>
    public event Action<int, string>? Failed;

    /// <summary>
    /// How many translations are known.
    /// </summary>
    public int Known => _known.Count;

    /// <summary>
    /// Reads the kept translations and makes this <see cref="ShownText"/>'s machine pass; with <paramref name="worker"/>, starts sending texts as
    /// they are shown (without it, <see cref="TranslateQueuedAsync"/> sends them).
    /// </summary>
    public void Start(bool worker = true)
    {
        Load();
        ShownText.Machine = _pass;
        if (worker) _worker = Task.Run(() => RunAsync(_stop.Token));
    }

    /// <summary>
    /// Stops: the pass is removed (texts show as the game has them again) and the worker ends.
    /// </summary>
    public void Dispose()
    {
        if (ReferenceEquals(ShownText.Machine, _pass)) ShownText.Machine = null;
        _stop.Cancel();
        try
        {
            _worker?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
        }

        if (_worker is null || _worker.IsCompleted)
        {
            _stop.Dispose();
            _signal.Dispose();
        }
    }

    #endregion

    #region Shown

    /// <summary>
    /// The pass: a wanted text's translation when known; else null (the text as it is), the text queued to be sent.
    /// </summary>
    public string? Shown(ShownTextContext context)
    {
        if (!Wanted(context)) return null;
        if (_known.TryGetValue(context.Text, out string? known)) return known.Length > 0 ? known : null;

        if (_pending.TryAdd(context.Text, 0))
        {
            if (!Admit(context.Text))
            {
                _pending.TryRemove(context.Text, out _);
                return null;
            }

            _queue.Enqueue(context.Text);
            if (_worker is not null && !_stop.IsCancellationRequested && _signal.CurrentCount == 0)
            {
                try
                {
                    _signal.Release();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="context"/>'s text is translated: a message no catalog or source translated (still its English <c>msgid</c>), a
    /// record's text or a dialogue line no source changed; never a name of its own, nor a text too long.
    /// </summary>
    public static bool Wanted(ShownTextContext context)
    {
        if (context.Text.Length > MaxChars) return false;

        return context.Kind switch
        {
            ShownTextKind.Message => context.Text == context.Key && context.Text == context.Original,
            ShownTextKind.Record or ShownTextKind.DialogueLine => context.Text == context.Original,
            _ => false,
        };
    }

    /// <summary>
    /// Whether <paramref name="text"/> may be sent: true unless <see cref="MaxVariants"/> texts of its shape were already sent or kept, which it
    /// then counts.
    /// </summary>
    bool Admit(string text)
    {
        string shape = Shape(text);
        if (ReferenceEquals(shape, text)) return true;

        while (true)
        {
            if (!_variants.TryGetValue(shape, out int count))
            {
                if (_variants.TryAdd(shape, 1)) return true;
                continue;
            }

            if (count >= MaxVariants) return false;
            if (_variants.TryUpdate(shape, count + 1, count)) return true;
        }
    }

    /// <summary>
    /// <paramref name="text"/> with each run of digits as <c>#</c>; the same instance when it has none.
    /// </summary>
    internal static string Shape(string text) => text.AsSpan().IndexOfAnyInRange('0', '9') < 0 ? text : Digits().Replace(text, "#");

    /// <summary>
    /// A run of digits.
    /// </summary>
    [GeneratedRegex("[0-9]+")]
    private static partial Regex Digits();

    #endregion

    #region Sending

    /// <summary>
    /// The worker: waits for texts, gathers a moment's worth, sends them and shows the translations; after a failure waits longer each time
    /// (5 s doubling to 5 minutes) and stops after <see cref="MachineTranslators.MaxFailures"/> in a row.
    /// </summary>
    async Task RunAsync(CancellationToken stop)
    {
        try
        {
            while (Failures < MachineTranslators.MaxFailures)
            {
                if (LimitReached) await _signal.WaitAsync(HeldWait, stop).ConfigureAwait(false);
                else await _signal.WaitAsync(stop).ConfigureAwait(false);

                await Task.Delay(300, stop).ConfigureAwait(false);
                await SendQueuedAsync(stop).ConfigureAwait(false);
            }

            Console.WriteLine($"machine translation: stopped after {Failures} failed requests: {LastError}");
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// Sends every queued text, request by request, then shows what came back; waits after a failure.
    /// </summary>
    async Task SendQueuedAsync(CancellationToken stop)
    {
        while (_signal.Wait(0))
        {
        }

        int translated = 0;
        while (!_queue.IsEmpty && Failures < MachineTranslators.MaxFailures)
        {
            try
            {
                translated += await TranslateQueuedAsync(stop).ConfigureAwait(false);
                if (LimitReached) break;
            }
            catch (Exception e) when (e is HttpRequestException or MachineTranslationException or TaskCanceledException && !stop.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(300, 5 << Math.Min(Failures, 6))), stop).ConfigureAwait(false);
            }
        }

        if (translated > 0) ShownText.Refresh();
    }

    /// <summary>
    /// Sends one request's worth of the queued texts and keeps their translations; returns how many texts now show a translation. Texts the
    /// day's allowance has no room for go back to the queue and <see cref="LimitReached"/> says so. On a failure the texts go back to the queue,
    /// <see cref="Failures"/> and <see cref="LastError"/> say so, and the error is thrown.
    /// </summary>
    public async Task<int> TranslateQueuedAsync(CancellationToken cancel)
    {
        var texts = Take();
        if (texts.Count == 0) return 0;

        var shields = texts.Select(t => new TranslationShield(t, TranslationShield.GameTokens())).ToList();
        var sent = Enumerable.Range(0, texts.Count).Where(i => shields[i].HasWords).ToList();
        foreach (int i in Enumerable.Range(0, texts.Count).Except(sent)) Keep(texts[i], "");
        HoldBack(texts, shields, sent);

        try
        {
            int shown = await SendAsync(texts, shields, sent, cancel).ConfigureAwait(false);
            Failures = 0;
            LastError = null;
            return shown;
        }
        catch (Exception e) when (e is HttpRequestException or MachineTranslationException or TaskCanceledException)
        {
            foreach (int i in sent) _queue.Enqueue(texts[i]);
            Allowance?.Refund(sent.Sum(i => (long)shields[i].Html.Length));
            Failures++;
            LastError = e.Message;
            Console.WriteLine($"machine translation: {_translator.Kind} failed ({Failures}): {e.Message}");
            if (!cancel.IsCancellationRequested) Failed?.Invoke(Failures, e.Message);
            throw;
        }
    }

    /// <summary>
    /// Leaves in <paramref name="sent"/> only as many texts as the day's allowance has room for (counting them), putting the rest back.
    /// </summary>
    void HoldBack(List<string> texts, List<TranslationShield> shields, List<int> sent)
    {
        LimitReached = false;
        if (Allowance is null || sent.Count == 0) return;

        long left = Allowance.Left();
        long chars = 0;
        int fits = 0;
        while (fits < sent.Count && chars + shields[sent[fits]].Html.Length <= left)
        {
            chars += shields[sent[fits]].Html.Length;
            fits++;
        }

        if (!Allowance.TryTake(chars)) fits = 0;
        if (fits == sent.Count) return;

        LimitReached = true;
        foreach (int i in sent.Skip(fits)) _queue.Enqueue(texts[i]);
        sent.RemoveRange(fits, sent.Count - fits);
    }

    /// <summary>
    /// Takes the next request's texts from the queue.
    /// </summary>
    List<string> Take()
    {
        var texts = new List<string>();
        int chars = 0;
        while (texts.Count < BatchTexts && _queue.TryPeek(out string? next) && (texts.Count == 0 || chars + next.Length <= BatchChars))
        {
            _queue.TryDequeue(out _);
            texts.Add(next);
            chars += next.Length;
        }

        return texts;
    }

    /// <summary>
    /// Sends the texts <paramref name="sent"/> names and keeps each answer; returns how many show a translation.
    /// </summary>
    async Task<int> SendAsync(List<string> texts, List<TranslationShield> shields, List<int> sent, CancellationToken cancel)
    {
        if (sent.Count == 0) return 0;

        var html = sent.Select(i => shields[i].Html).ToList();
        Interlocked.Add(ref _sent, html.Sum(h => (long)h.Length));
        var answers = await _translator.TranslateAsync(html, _language, null, cancel).ConfigureAwait(false);
        int shown = 0;
        for (int n = 0; n < sent.Count; n++)
        {
            string source = texts[sent[n]];
            string translation = Translation(source, shields[sent[n]], n < answers.Count ? answers[n] : null);
            Keep(source, translation);
            if (translation.Length > 0) shown++;
        }

        return shown;
    }

    /// <summary>
    /// What <paramref name="source"/> shows from <paramref name="answer"/>: its text restored, or "" (as it is) for no answer, a broken one, the
    /// same text, or a text already in the language.
    /// </summary>
    string Translation(string source, TranslationShield shield, MachineTranslated? answer)
    {
        if (answer is null || MachineTranslators.Same(answer.Detected, _language)) return "";

        string? restored = shield.Restore(answer.Html);
        return restored is null || restored == source ? "" : restored;
    }

    #endregion

    #region Kept

    /// <summary>
    /// Keeps <paramref name="translation"/> of <paramref name="source"/> ("" as it is) and writes it to the file.
    /// </summary>
    void Keep(string source, string translation)
    {
        _known[source] = translation;
        _pending.TryRemove(source, out _);
        if (_file is null) return;

        try
        {
            lock (_writing) File.AppendAllText(_file, Line(source, translation) + "\n");
        }
        catch (IOException e)
        {
            Console.WriteLine($"machine translation: could not write {_file}: {e.Message}");
        }
    }

    /// <summary>
    /// A kept translation's line in the file: <c>{"s": source, "t": translation}</c>.
    /// </summary>
    static string Line(string source, string translation)
    {
        var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("s", source);
            json.WriteString("t", translation);
            json.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>
    /// Reads the kept translations from the file (a later line wins); a line that cannot be read is skipped.
    /// </summary>
    void Load()
    {
        if (_file is null) return;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_file))!);
            if (!File.Exists(_file)) return;

            foreach (string line in File.ReadLines(_file).Take(MaxKept))
            {
                if (Read(line) is not { } kept) continue;

                if (_known.TryAdd(kept.Source, kept.Translation)) Admit(kept.Source);
                else _known[kept.Source] = kept.Translation;
            }
        }
        catch (IOException e)
        {
            Console.WriteLine($"machine translation: could not read kept translations: {e.Message}");
        }
    }

    /// <summary>
    /// One line of the file; null when it cannot be read.
    /// </summary>
    static (string Source, string Translation)? Read(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            string? source = MachineTranslators.Text(root, "s");
            string? translation = MachineTranslators.Text(root, "t");
            return source is null || translation is null ? null : (source, translation);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    #endregion
}
