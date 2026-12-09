using System.Runtime.InteropServices;
using System.Text;

namespace Meitou.Content;

/// <summary>
/// The encoding the original keeps file and mod names in (docs/formats/overview.md, "Name encoding"): the system's ANSI code page on Windows, so
/// <c>mods.cfg</c>, <c>__mods.list</c> and the header dependency lists compare as bytes in it; UTF-8 elsewhere, where there is no such code page,
/// and everywhere after <see cref="UseUtf8"/>.
/// </summary>
public static partial class GameNameEncoding
{
    /// <summary>
    /// Whether <see cref="UseUtf8"/> asked for UTF-8 whatever the code page.
    /// </summary>
    static volatile bool s_utf8;

    /// <summary>
    /// Whether the encodings were made (<see cref="Codec"/>): from then on the choice is fixed for the process.
    /// </summary>
    static volatile bool s_made;

    /// <summary>
    /// The encoding for reading and writing name lists.
    /// </summary>
    public static Encoding Encoding => Codec.Lenient;

    /// <summary>
    /// Names in UTF-8 on Windows too (<c>--utf8-names</c>, docs/formats/overview.md "Name encoding"): every system of a multiplayer session then
    /// reads, writes and makes ids from the same bytes. Called before the first name is read; throws once the code page is in use.
    /// </summary>
    public static void UseUtf8()
    {
        if (s_made && !IsUtf8(Codec.Lenient)) throw new InvalidOperationException("UseUtf8 must be called before the first name is read.");

        s_utf8 = true;
    }

    /// <summary>
    /// Whether the code page holds every character of <paramref name="name"/>; a name it does not hold turns into <c>?</c>s in the original, which
    /// then name no file.
    /// </summary>
    public static bool CanEncode(string name)
    {
        try
        {
            Codec.Strict.GetByteCount(name);
            return true;
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>
    /// <paramref name="name"/> as the original has it: characters the code page lacks become <c>?</c>.
    /// </summary>
    public static string AsGameName(string name) => Codec.Lenient.GetString(Codec.Lenient.GetBytes(name));

    /// <summary>
    /// Whether <paramref name="encoding"/> is UTF-8.
    /// </summary>
    static bool IsUtf8(Encoding encoding) => encoding.CodePage == 65001;

    /// <summary>
    /// The encoding of the code page the system uses for file names.
    /// </summary>
    static Encoding Create(EncoderFallback encoderFallback)
    {
        if (s_utf8 || !OperatingSystem.IsWindows()) return new UTF8Encoding(false);

        int codePage = (int)GetACP();
        if (codePage == 65001) return new UTF8Encoding(false);

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(codePage, encoderFallback, DecoderFallback.ReplacementFallback);
    }

    /// <summary>
    /// The encodings, made on first use with the choice <see cref="UseUtf8"/> left.
    /// </summary>
    static class Codec
    {
        /// <summary>
        /// The code page, with an encoder that throws on a character the code page lacks (the original converts without best fit).
        /// </summary>
        internal static readonly Encoding Strict = Create(EncoderFallback.ExceptionFallback);

        /// <summary>
        /// The code page, with an encoder that writes <c>?</c> for a character the code page lacks, as the original's conversion does.
        /// </summary>
        internal static readonly Encoding Lenient = Create(new EncoderReplacementFallback("?"));

        /// <summary>
        /// Marks the choice fixed (an explicit static constructor: the fields are made at the first use, not earlier).
        /// </summary>
        static Codec() => s_made = true;
    }

    /// <summary>
    /// The system's ANSI code page (kernel32).
    /// </summary>
    [LibraryImport("kernel32.dll")]
    private static partial uint GetACP();
}