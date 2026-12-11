using System.Runtime.InteropServices;
using System.Text;

namespace Meitou.Game.Host.Steamworks;

/// <summary>
/// A pointer to one of the Steam client's C++ interface objects (<c>ISteamNetworkingSockets</c>, <c>ISteamMatchMaking</c>, ...), called through its
/// virtual table: the client library exports no flat C functions, only <c>CreateInterface</c>, so a method is the pointer at its slot, counted in the
/// order the SDK's header declares the methods. The slot numbers sit next to each call, in the wrapper of the interface.
/// </summary>
readonly unsafe struct SteamInterface(nint pointer)
{
    /// <summary>
    /// The object's address; 0 for an interface the client does not have.
    /// </summary>
    public nint Pointer { get; } = pointer;

    /// <summary>
    /// Whether the client gave no object.
    /// </summary>
    public bool IsNull => Pointer == 0;

    /// <summary>
    /// The method at <paramref name="slot"/> of the virtual table; the object is its first argument.
    /// </summary>
    public nint Method(int slot) => (*(nint**)Pointer)[slot];

    /// <summary>
    /// <paramref name="text"/> as zero-terminated UTF-8 bytes, for a <c>const char *</c> argument.
    /// </summary>
    public static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text + "\0");

    /// <summary>
    /// The text of the zero-terminated UTF-8 string at <paramref name="text"/>; empty for a null pointer.
    /// </summary>
    public static string ReadText(byte* text) => text is null ? "" : Marshal.PtrToStringUTF8((nint)text) ?? "";
}
