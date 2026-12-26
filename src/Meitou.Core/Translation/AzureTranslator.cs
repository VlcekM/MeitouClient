using System.Text.Json;

namespace Meitou.Translation;

/// <summary>
/// Azure AI Translator (v3, <c>POST /translate?api-version=3.0</c>), with a resource key and its region in the headers; texts as HTML. Up to
/// 1,000 texts a request, kept under 40,000 characters.
/// </summary>
sealed class AzureTranslator(HttpClient http, string url, string key, string region) : IMachineTranslator
{
    /// <summary>
    /// The service's global address.
    /// </summary>
    const string Endpoint = "https://api.cognitive.microsofttranslator.com";

    /// <summary>
    /// The address used.
    /// </summary>
    readonly string _url = MachineTranslators.BaseUrl(url, Endpoint);

    /// <inheritdoc/>
    public TranslatorKind Kind => TranslatorKind.Azure;

    /// <inheritdoc/>
    public async Task<IReadOnlyList<MachineTranslated?>> TranslateAsync(IReadOnlyList<string> html, string to, string? from,
        CancellationToken cancel)
    {
        var answers = new MachineTranslated?[html.Count];
        foreach (var (start, count) in MachineTranslators.Batches(html, 1000, 40000))
        {
            using var request = Request(html, start, count, to, from);
            using var document = await MachineTranslators.SendAsync(http, request, "Azure", cancel).ConfigureAwait(false);
            Read(document.RootElement, answers, start, count);
        }

        return answers;
    }

    /// <summary>
    /// The request for <paramref name="count"/> texts of <paramref name="html"/> from <paramref name="start"/>.
    /// </summary>
    HttpRequestMessage Request(IReadOnlyList<string> html, int start, int count, string to, string? from)
    {
        string address = $"{_url}/translate?api-version=3.0&textType=html&to={Uri.EscapeDataString(Code(to))}"
            + (from is null ? "" : "&from=" + Uri.EscapeDataString(Code(from)));
        var request = new HttpRequestMessage(HttpMethod.Post, address)
        {
            Content = MachineTranslators.Json(json => Body(json, html, start, count)),
        };
        request.Headers.Add("Ocp-Apim-Subscription-Key", key);
        if (!string.IsNullOrWhiteSpace(region)) request.Headers.Add("Ocp-Apim-Subscription-Region", region.Trim());
        return request;
    }

    /// <summary>
    /// Writes the request's body: <c>[{"Text": "..."}, ...]</c>.
    /// </summary>
    static void Body(Utf8JsonWriter json, IReadOnlyList<string> html, int start, int count)
    {
        json.WriteStartArray();
        for (int i = start; i < start + count; i++)
        {
            json.WriteStartObject();
            json.WriteString("Text", html[i]);
            json.WriteEndObject();
        }

        json.WriteEndArray();
    }

    /// <summary>
    /// Azure's code for a locale: <c>zh-Hans</c> or <c>zh-Hant</c> for Chinese, <c>pt-pt</c> for Portugal's Portuguese, else the language
    /// (<c>pt</c> is Brazil's).
    /// </summary>
    internal static string Code(string locale)
    {
        string language = MachineTranslators.LanguageOf(locale);
        if (language == "zh") return MachineTranslators.Candidates(locale)[^2];

        return language == "pt" && locale.EndsWith("PT", StringComparison.OrdinalIgnoreCase) ? "pt-pt" : language;
    }

    /// <summary>
    /// Reads the answer <c>[{"detectedLanguage"?: {"language"}, "translations": [{"text"}]}]</c> into <paramref name="answers"/>.
    /// </summary>
    static void Read(JsonElement root, MachineTranslated?[] answers, int start, int count)
    {
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() != count)
            throw new MachineTranslationException("Azure gave an answer of another shape.");

        int i = start;
        foreach (var row in root.EnumerateArray()) answers[i++] = ReadRow(row);
    }

    /// <summary>
    /// One text's answer; null when it has no translation.
    /// </summary>
    static MachineTranslated? ReadRow(JsonElement row)
    {
        if (!row.TryGetProperty("translations", out var translations) || translations.ValueKind != JsonValueKind.Array
            || translations.GetArrayLength() == 0) return null;

        string? detected = row.TryGetProperty("detectedLanguage", out var language) ? MachineTranslators.Text(language, "language") : null;
        return MachineTranslators.Text(translations[0], "text") is { } text ? new MachineTranslated(text, detected) : null;
    }
}
