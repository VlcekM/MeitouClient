using System.Text.Json;

namespace Meitou.Translation;

/// <summary>
/// Google Cloud Translation, Basic edition (v2, <c>POST /language/translate/v2</c>), with an API key sent in its header (never in the address);
/// texts as HTML. Up to 128 texts a request, kept under 20,000 characters.
/// </summary>
sealed class GoogleTranslator(HttpClient http, string url, string key) : IMachineTranslator
{
    /// <summary>
    /// The service's address.
    /// </summary>
    const string Endpoint = "https://translation.googleapis.com/language/translate/v2";

    /// <summary>
    /// The address used.
    /// </summary>
    readonly string _url = MachineTranslators.BaseUrl(url, Endpoint);

    /// <inheritdoc/>
    public TranslatorKind Kind => TranslatorKind.Google;

    /// <inheritdoc/>
    public async Task<IReadOnlyList<MachineTranslated?>> TranslateAsync(IReadOnlyList<string> html, string to, string? from,
        CancellationToken cancel)
    {
        var answers = new MachineTranslated?[html.Count];
        foreach (var (start, count) in MachineTranslators.Batches(html, 128, 20000))
        {
            using var request = Request(html, start, count, to, from);
            using var document = await MachineTranslators.SendAsync(http, request, "Google", cancel).ConfigureAwait(false);
            Read(document.RootElement, answers, start, count);
        }

        return answers;
    }

    /// <summary>
    /// The request for <paramref name="count"/> texts of <paramref name="html"/> from <paramref name="start"/>.
    /// </summary>
    HttpRequestMessage Request(IReadOnlyList<string> html, int start, int count, string to, string? from)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, _url)
        {
            Content = MachineTranslators.Json(json => Body(json, html, start, count, to, from)),
        };
        request.Headers.Add("X-goog-api-key", key);
        return request;
    }

    /// <summary>
    /// Writes the request's body: <c>{"q": [...], "target", "source"?, "format": "html"}</c>.
    /// </summary>
    static void Body(Utf8JsonWriter json, IReadOnlyList<string> html, int start, int count, string to, string? from)
    {
        json.WriteStartObject();
        json.WriteStartArray("q");
        for (int i = start; i < start + count; i++) json.WriteStringValue(html[i]);
        json.WriteEndArray();
        json.WriteString("target", Code(to));
        if (from is not null) json.WriteString("source", Code(from));
        json.WriteString("format", "html");
        json.WriteEndObject();
    }

    /// <summary>
    /// Google's code for a locale: <c>zh-CN</c> and <c>zh-TW</c> for Chinese, else the language (<c>pt</c> is Brazil's Portuguese).
    /// </summary>
    internal static string Code(string locale)
    {
        string language = MachineTranslators.LanguageOf(locale);
        if (language != "zh") return language;

        return MachineTranslators.Candidates(locale)[^2] == "zh-Hant" ? "zh-TW" : "zh-CN";
    }

    /// <summary>
    /// Reads the answer <c>{"data": {"translations": [{"translatedText", "detectedSourceLanguage"?}]}}</c> into <paramref name="answers"/>.
    /// </summary>
    static void Read(JsonElement root, MachineTranslated?[] answers, int start, int count)
    {
        if (!root.TryGetProperty("data", out var data) || !data.TryGetProperty("translations", out var rows)
            || rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != count)
            throw new MachineTranslationException("Google gave an answer of another shape.");

        int i = start;
        foreach (var row in rows.EnumerateArray())
        {
            answers[i++] = MachineTranslators.Text(row, "translatedText") is { } text
                ? new MachineTranslated(text, MachineTranslators.Text(row, "detectedSourceLanguage")) : null;
        }
    }
}
