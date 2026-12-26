namespace Meitou.Translation;

/// <summary>
/// A machine translation service (docs/formats/localisation.md "Machine translation"): LibreTranslate, Google Cloud Translation or Azure AI
/// Translator behind one contract, so the server's chat and the game's shown text can use whichever one a user configures.
/// </summary>
public interface IMachineTranslator
{
    /// <summary>
    /// The service's kind.
    /// </summary>
    TranslatorKind Kind { get; }

    /// <summary>
    /// Translates <paramref name="html"/>, each an HTML fragment (<see cref="TranslationShield"/> makes them: its tags are kept and their text
    /// left alone), into <paramref name="to"/> (a game locale code such as <c>de_DE</c>), from <paramref name="from"/> (a locale code, or null to
    /// let the service detect it). One answer per text, in order; an answer is null where the service gave none. Throws
    /// <see cref="HttpRequestException"/>, <see cref="TaskCanceledException"/> or <see cref="MachineTranslationException"/> when the service
    /// cannot be used.
    /// </summary>
    Task<IReadOnlyList<MachineTranslated?>> TranslateAsync(IReadOnlyList<string> html, string to, string? from, CancellationToken cancel);
}

/// <summary>
/// One translated text: the HTML fragment the service gave, and the language it detected the source in (its own code, such as <c>de</c> or
/// <c>zh-CN</c>; null when it did not say).
/// </summary>
public sealed record MachineTranslated(string Html, string? Detected);

/// <summary>
/// Which machine translation service.
/// </summary>
public enum TranslatorKind : byte
{
    /// <summary>
    /// None: off.
    /// </summary>
    Off,

    /// <summary>
    /// LibreTranslate (free and open source, usually run by the user; <c>POST /translate</c>, an optional API key).
    /// </summary>
    LibreTranslate,

    /// <summary>
    /// Google Cloud Translation, Basic edition (v2), with an API key; its results must say they are Google's.
    /// </summary>
    Google,

    /// <summary>
    /// Azure AI Translator (v3), with a resource key and its region.
    /// </summary>
    Azure,
}

/// <summary>
/// The service a user configured: its kind, its address (LibreTranslate's server, or another Google or Azure endpoint; "" the service's own),
/// its key ("" none) and, for Azure, the resource's region ("" global).
/// </summary>
public sealed record TranslatorSettings(TranslatorKind Kind, string Url = "", string Key = "", string Region = "")
{
    /// <summary>
    /// The kind of the settings' name (<c>libretranslate</c>, <c>google</c>, <c>azure</c>, case ignored); <see cref="TranslatorKind.Off"/> for
    /// any other.
    /// </summary>
    public static TranslatorKind KindOf(string? name) => name?.Trim().ToLowerInvariant() switch
    {
        "libretranslate" => TranslatorKind.LibreTranslate,
        "google" => TranslatorKind.Google,
        "azure" => TranslatorKind.Azure,
        _ => TranslatorKind.Off,
    };

    /// <summary>
    /// The settings' name of <paramref name="kind"/> (<see cref="KindOf"/>'s inverse; <c>off</c> for none).
    /// </summary>
    public static string NameOf(TranslatorKind kind) => kind switch
    {
        TranslatorKind.LibreTranslate => "libretranslate",
        TranslatorKind.Google => "google",
        TranslatorKind.Azure => "azure",
        _ => "off",
    };
}

/// <summary>
/// A machine translation service's refusal or an answer that could not be read: <see cref="Exception.Message"/> says which, without the key.
/// </summary>
public sealed class MachineTranslationException(string message) : Exception(message);
