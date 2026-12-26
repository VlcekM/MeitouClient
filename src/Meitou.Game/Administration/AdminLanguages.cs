using Microsoft.AspNetCore.Http;

namespace Meitou.Game.Administration;

/// <summary>
/// Each operator sees the dashboard in their own language, independent of the server's game language.
/// </summary>
static class AdminLanguages
{
    /// <summary>
    /// Browser language tags use hyphens, unlike the game's locale folders.
    /// </summary>
    static readonly string English = GameLanguage.DefaultCode.Replace('_', '-');

    /// <summary>
    /// Keep just the dashboard messages of each requested built-in catalog. The English source is in the page itself.
    /// </summary>
    static readonly Dictionary<string, Lazy<Dictionary<string, string>>> Catalogs = MeitouTranslations.EmbeddedCodes
        .Prepend(GameLanguage.DefaultCode)
        .ToDictionary(code => code.Replace('_', '-'), code => new Lazy<Dictionary<string, string>>(() => Load(code)));

    /// <summary>
    /// Return the available language tags and only the dictionary the browser needs. Never load mods or files from an operator's request.
    /// </summary>
    internal static IResult ForBrowser(string[] lang)
    {
        var codes = Catalogs.Keys;
        string code = lang.Select(Match).FirstOrDefault(tag => tag is not null) ?? English;
        return Results.Json(new { codes, code, messages = Catalogs[code].Value });
    }

    /// <summary>
    /// Prefer an exact tag, then a regional variant of the same language (e.g. pt-PT can use pt-BR).
    /// </summary>
    static string? Match(string tag)
    {
        string language = tag.Split('-')[0] + "-";
        return Catalogs.Keys.FirstOrDefault(code => code.Equals(tag, StringComparison.OrdinalIgnoreCase))
            ?? Catalogs.Keys.FirstOrDefault(code => code.StartsWith(language, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The context keeps dashboard terminology separate from the game's translations of the same words.
    /// </summary>
    static Dictionary<string, string> Load(string code) =>
        MeitouTranslations.Load(code, Enumerable.Empty<string>()).MessagesIn("admin");
}
