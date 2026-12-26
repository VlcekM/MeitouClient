using System.Net;
using System.Text;
using System.Text.Json;
using Meitou.Translation;

namespace Meitou.Tests.Translation;

/// <summary>
/// The machine translation services' requests and answers (<see cref="MachineTranslators"/>), against a fake server: what each sends (texts as
/// HTML, the language's code, the key never in the address) and how it reads answers and refusals.
/// </summary>
public sealed class MachineTranslatorTests
{
    /// <summary>
    /// A fake server: answers each request with <see cref="Answer"/> and keeps what was asked.
    /// </summary>
    sealed class FakeServer(Func<HttpRequestMessage, string, (HttpStatusCode, string)> answer) : HttpMessageHandler
    {
        /// <summary>
        /// The requests, with their bodies.
        /// </summary>
        public List<(HttpRequestMessage Request, string Body)> Asked { get; } = [];

        /// <summary>
        /// The fake's answer to a request and its body.
        /// </summary>
        Func<HttpRequestMessage, string, (HttpStatusCode, string)> Answer { get; } = answer;

        /// <inheritdoc/>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Asked.Add((request, body));
            var (status, text) = Answer(request, body);
            return new HttpResponseMessage(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
        }
    }

    /// <summary>
    /// Google: the key goes in its header, not the address; texts go as HTML with the target's code; translations and detected languages are read.
    /// </summary>
    [Fact]
    public async Task Google_sends_html_with_the_key_in_a_header()
    {
        var server = new FakeServer((_, _) => (HttpStatusCode.OK,
            """{"data":{"translations":[{"translatedText":"Hallo","detectedSourceLanguage":"en"},{"translatedText":"Welt"}]}}"""));
        var translator = MachineTranslators.Create(new(TranslatorKind.Google, Key: "secret"), new HttpClient(server))!;

        var answers = await translator.TranslateAsync(["Hello", "World"], "zh_CN", null, TestContext.Current.CancellationToken);

        var (request, body) = server.Asked.Single();
        Assert.DoesNotContain("secret", request.RequestUri!.ToString(), StringComparison.Ordinal);
        Assert.Equal("secret", request.Headers.GetValues("X-goog-api-key").Single());
        using var json = JsonDocument.Parse(body);
        Assert.Equal("zh-CN", json.RootElement.GetProperty("target").GetString());
        Assert.Equal("html", json.RootElement.GetProperty("format").GetString());
        Assert.False(json.RootElement.TryGetProperty("source", out _));
        Assert.Equal(["Hello", "World"], json.RootElement.GetProperty("q").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(new MachineTranslated("Hallo", "en"), answers[0]);
        Assert.Equal(new MachineTranslated("Welt", null), answers[1]);
    }

    /// <summary>
    /// Azure: key and region in headers, the target in the address (Chinese as <c>zh-Hans</c>), texts as <c>[{"Text"}]</c>.
    /// </summary>
    [Fact]
    public async Task Azure_sends_key_region_and_the_script_code()
    {
        var server = new FakeServer((_, _) => (HttpStatusCode.OK,
            """[{"detectedLanguage":{"language":"en","score":1},"translations":[{"text":"你好","to":"zh-Hans"}]}]"""));
        var translator = MachineTranslators.Create(new(TranslatorKind.Azure, Key: "k1", Region: "westeurope"), new HttpClient(server))!;

        var answers = await translator.TranslateAsync(["Hello"], "zh_CN", null, TestContext.Current.CancellationToken);

        var (request, body) = server.Asked.Single();
        Assert.Contains("to=zh-Hans", request.RequestUri!.Query, StringComparison.Ordinal);
        Assert.Contains("textType=html", request.RequestUri.Query, StringComparison.Ordinal);
        Assert.DoesNotContain("k1", request.RequestUri.ToString(), StringComparison.Ordinal);
        Assert.Equal("k1", request.Headers.GetValues("Ocp-Apim-Subscription-Key").Single());
        Assert.Equal("westeurope", request.Headers.GetValues("Ocp-Apim-Subscription-Region").Single());
        Assert.Equal("Hello", JsonDocument.Parse(body).RootElement[0].GetProperty("Text").GetString());
        Assert.Equal(new MachineTranslated("你好", "en"), answers[0]);
    }

    /// <summary>
    /// LibreTranslate: asks the server's languages once and uses the code it lists (<c>zh-Hans</c> or <c>zh</c>), with source <c>auto</c> and the
    /// optional key in the body.
    /// </summary>
    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("zh")]
    public async Task LibreTranslate_uses_the_code_its_server_lists(string listed)
    {
        var server = new FakeServer((request, _) => request.RequestUri!.AbsolutePath.EndsWith("/languages", StringComparison.Ordinal)
            ? (HttpStatusCode.OK, $$"""[{"code":"en","name":"English"},{"code":"{{listed}}","name":"Chinese"}]""")
            : (HttpStatusCode.OK,
                """{"translatedText":["你好","世界"],"detectedLanguage":[{"confidence":90,"language":"en"},{"confidence":90,"language":"en"}]}"""));
        var translator = MachineTranslators.Create(new(TranslatorKind.LibreTranslate, "http://translate.test/", "k"), new HttpClient(server))!;

        var answers = await translator.TranslateAsync(["Hello", "World"], "zh_CN", null, TestContext.Current.CancellationToken);
        await translator.TranslateAsync(["Good", "Day"], "zh_CN", null, TestContext.Current.CancellationToken);

        Assert.Single(server.Asked, a => a.Request.RequestUri!.AbsolutePath == "/languages");
        var (request, body) = server.Asked[1];
        Assert.Equal("http://translate.test/translate", request.RequestUri!.ToString());
        using var json = JsonDocument.Parse(body);
        Assert.Equal(listed, json.RootElement.GetProperty("target").GetString());
        Assert.Equal("auto", json.RootElement.GetProperty("source").GetString());
        Assert.Equal("k", json.RootElement.GetProperty("api_key").GetString());
        Assert.Equal(new MachineTranslated("世界", "en"), answers[1]);
    }

    /// <summary>
    /// A refusal throws with the status and the service's own message, never the key.
    /// </summary>
    [Fact]
    public async Task A_refusal_says_why_without_the_key()
    {
        var server = new FakeServer((_, _) => (HttpStatusCode.Forbidden, """{"error":{"code":403,"message":"API key not valid."}}"""));
        var translator = MachineTranslators.Create(new(TranslatorKind.Google, Key: "secret"), new HttpClient(server))!;

        var error = await Assert.ThrowsAsync<MachineTranslationException>(() =>
            translator.TranslateAsync(["Hello"], "de_DE", null, TestContext.Current.CancellationToken));

        Assert.Contains("403", error.Message, StringComparison.Ordinal);
        Assert.Contains("API key not valid.", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Many texts go in several requests, each within the service's limits, and the answers come back in order.
    /// </summary>
    [Fact]
    public async Task Many_texts_are_split_into_requests_in_order()
    {
        var server = new FakeServer((_, body) =>
        {
            var texts = JsonDocument.Parse(body).RootElement.GetProperty("q").EnumerateArray().Select(e => e.GetString());
            var rows = texts.Select(t => $$"""{"translatedText":"{{t}}!"}""");
            return (HttpStatusCode.OK, """{"data":{"translations":[""" + string.Join(",", rows) + "]}}");
        });
        var translator = MachineTranslators.Create(new(TranslatorKind.Google, Key: "k"), new HttpClient(server))!;
        string[] texts = [.. Enumerable.Range(0, 300).Select(i => $"t{i}")];

        var answers = await translator.TranslateAsync(texts, "de_DE", null, TestContext.Current.CancellationToken);

        Assert.Equal(3, server.Asked.Count);
        Assert.Equal(texts.Select(t => t + "!"), answers.Select(a => a!.Html));
    }

    /// <summary>
    /// No key, no Google or Azure; LibreTranslate needs none; off is off.
    /// </summary>
    [Fact]
    public void Services_that_need_a_key_are_not_made_without_one()
    {
        var http = new HttpClient();
        Assert.Null(MachineTranslators.Create(new(TranslatorKind.Google), http));
        Assert.Null(MachineTranslators.Create(new(TranslatorKind.Azure), http));
        Assert.Null(MachineTranslators.Create(new(TranslatorKind.Off, Key: "k"), http));
        Assert.NotNull(MachineTranslators.Create(new(TranslatorKind.LibreTranslate), http));
    }

    /// <summary>
    /// The settings' names map to kinds and back, case ignored; anything else is off.
    /// </summary>
    [Theory]
    [InlineData("LibreTranslate", TranslatorKind.LibreTranslate)]
    [InlineData("google", TranslatorKind.Google)]
    [InlineData(" Azure ", TranslatorKind.Azure)]
    [InlineData("deepl", TranslatorKind.Off)]
    [InlineData(null, TranslatorKind.Off)]
    public void Settings_names_map_to_kinds(string? name, TranslatorKind kind)
    {
        Assert.Equal(kind, TranslatorSettings.KindOf(name));
        Assert.Equal(kind, TranslatorSettings.KindOf(TranslatorSettings.NameOf(kind)));
    }

    /// <summary>
    /// A detected language matches a locale by its language, Chinese also by its script.
    /// </summary>
    [Theory]
    [InlineData("de", "de_DE", true)]
    [InlineData("pt-BR", "pt_BR", true)]
    [InlineData("en", "de_DE", false)]
    [InlineData("zh-CN", "zh_CN", true)]
    [InlineData("zh-TW", "zh_CN", false)]
    [InlineData(null, "de_DE", false)]
    public void Detected_languages_match_locales(string? detected, string locale, bool same) =>
        Assert.Equal(same, MachineTranslators.Same(detected, locale));
}
