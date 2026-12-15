using Silk.NET.GLFW;
using Silk.NET.Input;
using Silk.NET.Windowing;

namespace Meitou.Game.Host;

/// <summary>
/// The characters typed into the window, as UTF-16 code units. Silk.NET's <see cref="IKeyboard.KeyChar"/> casts GLFW's code point to one
/// <see cref="char"/>, which cuts a character outside the BMP (an emoji from Win+.) to another one (😎 U+1F60E to U+F60E). On a GLFW window the
/// character callback is taken over instead and a code point beyond the BMP is handed on as its surrogate pair, high half first.
/// </summary>
static unsafe class TypedCharacters
{
    /// <summary>
    /// The GLFW API, got once (<c>Glfw.GetApi</c> makes a native context on every call).
    /// </summary>
    static Glfw? s_glfw;

    /// <summary>
    /// The callback GLFW holds, kept here so the collector does not free it while GLFW calls it.
    /// </summary>
    static GlfwCallbacks.CharCallback? s_callback;

    /// <summary>
    /// Hands each character typed into <paramref name="window"/> to <paramref name="typed"/>: through GLFW's character callback where the window is
    /// GLFW's, else through <paramref name="keyboard"/>'s <see cref="IKeyboard.KeyChar"/>.
    /// </summary>
    public static void Connect(IWindow? window, IKeyboard keyboard, Action<char> typed)
    {
        if (window?.Native?.Glfw is not { } handle)
        {
            keyboard.KeyChar += (_, value) => typed(value);
            return;
        }

        s_callback = (_, codePoint) => Hand(codePoint, typed);
        var api = s_glfw ??= Glfw.GetApi();
        api.SetCharCallback((WindowHandle*)handle, s_callback);
    }

    /// <summary>
    /// Hands code point <paramref name="codePoint"/> to <paramref name="typed"/> as its UTF-16 code units; one that is no Unicode scalar value is
    /// dropped.
    /// </summary>
    static void Hand(uint codePoint, Action<char> typed)
    {
        if (!System.Text.Rune.TryCreate(codePoint, out var rune)) return;

        Span<char> units = stackalloc char[2];
        int count = rune.EncodeToUtf16(units);
        for (int i = 0; i < count; i++) typed(units[i]);
    }
}
