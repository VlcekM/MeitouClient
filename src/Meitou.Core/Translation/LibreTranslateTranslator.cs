using System.Text.Json;

namespace Meitou.Translation;

/// <summary>
/// LibreTranslate (<c>POST /translate</c>), usually the user's own server, with an optional API key; texts as HTML. Up to 50 texts a request, kept
/// under 10,000 characters (a server's <c>--batch-limit</c> and <c>--char-limit</c> may refuse more). A language's code is the first of
/// <see cref="MachineTranslators.Candidates"/> the server lists (<c>GET /languages</c>, asked once), so <c>zh</c> and <c>zh-Hans</c> servers
/// both work.
/// </summary>
sealed class LibreTranslateTranslator(HttpClient http, string url, string key) : IMachineTranslator
{
    /// <summary>
    /// The address of a LibreTranslate server run on the same computer with its defaults.
    /// </summary>
    public const string LocalServer = "http://localhost:5000";

    /// <summary>
    /// The address used.
    /// </summary>
    readonly string _url = MachineTranslators.BaseUrl(url, LocalServer);

    /// <summary>
    /// The codes the server lists; null until asked, empty when it could not be asked (then a language's own code is used).
    /// </summary>
    HashSet<string>? _languages;

    /// <inheritdoc/>
    public TranslatorKind Kind => TranslatorKind.LibreTranslate;

    /// <inheritdoc/>
    public async Task<IReadOnlyList<MachineTranslated?>> TranslateAsync(IReadOnlyList<string> html, string to, string? from,
        CancellationToken cancel)
    {
        var languages = Volatile.Read(ref _languages);
        if (languages is null)
        {
            languages = await LanguagesAsync(cancel).ConfigureAwait(false);
            if (languages.Count > 0) Volatile.Write(ref _languages, languages);
        }
        string target = Code(languages, to);
        string source = from is null ? "auto" : Code(languages, from);
        var answers = new MachineTranslated?[html.Count];
        foreach (var (start, count) in MachineTranslators.Batches(html, 50, 10000))
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, _url + "/translate")
            {
                Content = MachineTranslators.Json(json => Body(json, html, start, count, target, source)),
            };
            using var document = await MachineTranslators.SendAsync(http, request, "LibreTranslate", cancel).ConfigureAwait(false);
            Read(document.RootElement, answers, start, count);
        }

        return answers;
    }

    /// <summary>
    /// The codes the server lists (<c>[{"code", "name", "targets"}]</c>); empty when it cannot be asked or answers otherwise.
    /// </summary>
    async Task<HashSet<string>> LanguagesAsync(CancellationToken cancel)
    {
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _url + "/languages");
            using var document = await MachineTranslators.SendAsync(http, request, "LibreTranslate", cancel).ConfigureAwait(false);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return codes;

            foreach (var row in document.RootElement.EnumerateArray())
                if (MachineTranslators.Text(row, "code") is { } code) codes.Add(code);
        }
        catch (Exception e) when (e is HttpRequestException or MachineTranslationException)
        {
        }

        return codes;
    }

    /// <summary>
    /// The server's code for <paramref name="locale"/>: the first candidate it lists, else the language's own code.
    /// </summary>
    internal static string Code(HashSet<string> languages, string locale)
    {
        var candidates = MachineTranslators.Candidates(locale);
        foreach (string code in candidates)
            if (languages.TryGetValue(code, out string? listed)) return listed;

        return candidates[^1];
    }

    /// <summary>
    /// Writes the request's body: <c>{"q": [...], "source", "target", "format": "html", "api_key"?}</c>.
    /// </summary>
    void Body(Utf8JsonWriter json, IReadOnlyList<string> html, int start, int count, string target, string source)
    {
        json.WriteStartObject();
        json.WriteStartArray("q");
        for (int i = start; i < start + count; i++) json.WriteStringValue(html[i]);
        json.WriteEndArray();
        json.WriteString("source", source);
        json.WriteString("target", target);
        json.WriteString("format", "html");
        if (key.Length > 0) json.WriteString("api_key", key);
        json.WriteEndObject();
    }

    /// <summary>
    /// Reads the answer <c>{"translatedText": [...], "detectedLanguage"?: [{"language"}]}</c> into <paramref name="answers"/>.
    /// </summary>
    static void Read(JsonElement root, MachineTranslated?[] answers, int start, int count)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("translatedText", out var texts)
            || texts.ValueKind != JsonValueKind.Array || texts.GetArrayLength() != count)
            throw new MachineTranslationException("LibreTranslate gave an answer of another shape.");

        root.TryGetProperty("detectedLanguage", out var detected);
        for (int i = 0; i < count; i++)
        {
            string? text = texts[i].ValueKind == JsonValueKind.String ? texts[i].GetString() : null;
            string? language = detected.ValueKind == JsonValueKind.Array && i < detected.GetArrayLength()
                ? MachineTranslators.Text(detected[i], "language") : null;
            answers[start + i] = text is null ? null : new MachineTranslated(text, language);
        }
    }
}
