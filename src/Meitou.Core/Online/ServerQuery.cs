using System.Buffers.Binary;
using System.Text;

namespace Meitou.Online;

/// <summary>
/// The question anyone may ask a server on its UDP game port without connecting, and its answer (docs/replication.md "Server list"): the
/// datagrams' bytes. Both are LiteNetLib unconnected messages, so the game port's library hands the question to the server and a plain socket can
/// ask it: one header byte (<see cref="LibraryHeader"/>), then the payload.
/// </summary>
public static class ServerQuery
{
    #region Layout

    /// <summary>
    /// The first byte of a LiteNetLib 2.1.5 unconnected message datagram (its <c>PacketProperty.UnconnectedMessage</c>).
    /// </summary>
    public const byte LibraryHeader = 9;

    /// <summary>
    /// The bytes of a question's payload, and the most an answer's has: a question is padded to it, so an answer is never longer than what was
    /// sent for it (a forged sender address gains nothing).
    /// </summary>
    public const int PayloadBytes = 256;

    /// <summary>
    /// The most bytes of a name on the wire (UTF-8).
    /// </summary>
    const int MaxNameBytes = 96;

    /// <summary>
    /// The most bytes of a version.
    /// </summary>
    const int MaxVersionBytes = 32;

    /// <summary>
    /// The most bytes of a mode.
    /// </summary>
    const int MaxModeBytes = 16;

    /// <summary>
    /// The most bytes of a mods hash (a SHA-256 in hex).
    /// </summary>
    const int MaxHashBytes = 64;

    /// <summary>
    /// The bytes ahead of an answer's fields: the magic and the nonce.
    /// </summary>
    const int HeadBytes = 12;

    /// <summary>
    /// The start of a question.
    /// </summary>
    static ReadOnlySpan<byte> RequestMagic => "MTQ1"u8;

    /// <summary>
    /// The start of an answer.
    /// </summary>
    static ReadOnlySpan<byte> ReplyMagic => "MTA1"u8;

    #endregion

    #region Question

    /// <summary>
    /// A question's payload: the magic, <paramref name="nonce"/> (the answer repeats it), then zeros up to <see cref="PayloadBytes"/>.
    /// </summary>
    public static byte[] Request(ulong nonce)
    {
        byte[] payload = new byte[PayloadBytes];
        RequestMagic.CopyTo(payload);
        BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(RequestMagic.Length), nonce);
        return payload;
    }

    /// <summary>
    /// Reads a question; false for anything else, a shorter one included.
    /// </summary>
    public static bool TryReadRequest(ReadOnlySpan<byte> payload, out ulong nonce)
    {
        nonce = 0;
        if (payload.Length < PayloadBytes || !payload.StartsWith(RequestMagic)) return false;

        nonce = BinaryPrimitives.ReadUInt64LittleEndian(payload[RequestMagic.Length..]);
        return true;
    }

    #endregion

    #region Answer

    /// <summary>
    /// An answer's payload (at most <see cref="PayloadBytes"/>): the magic, <paramref name="nonce"/>, the protocol, the players, the most players and
    /// the mod count as 16-bit numbers, then the name, the version, the mode and the mods hash, each a length byte and its UTF-8 bytes (a longer
    /// text is cut at a character).
    /// </summary>
    public static byte[] Reply(ulong nonce, ServerInfo info)
    {
        byte[] buffer = new byte[PayloadBytes];
        ReplyMagic.CopyTo(buffer);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(ReplyMagic.Length), nonce);

        int at = HeadBytes;
        at = WriteNumber(buffer, at, info.Protocol);
        at = WriteNumber(buffer, at, info.Players);
        at = WriteNumber(buffer, at, info.MaxPlayers);
        at = WriteNumber(buffer, at, info.ModCount);
        at = WriteText(buffer, at, info.Name, MaxNameBytes);
        at = WriteText(buffer, at, info.Version, MaxVersionBytes);
        at = WriteText(buffer, at, info.Mode, MaxModeBytes);
        at = WriteText(buffer, at, info.ModsHash, MaxHashBytes);
        if (at < PayloadBytes) buffer[at++] = (byte)(info.PasswordRequired ? 1 : 0);
        return buffer[..at];
    }

    /// <summary>
    /// Reads the answer to the question with <paramref name="nonce"/>, its texts cleaned (<see cref="ServerText"/>); false for anything else.
    /// </summary>
    public static bool TryReadReply(ReadOnlySpan<byte> payload, ulong nonce, out ServerInfo info)
    {
        info = null!;
        if (payload.Length is < HeadBytes or > PayloadBytes || !payload.StartsWith(ReplyMagic)) return false;
        if (BinaryPrimitives.ReadUInt64LittleEndian(payload[ReplyMagic.Length..]) != nonce) return false;

        var rest = payload[HeadBytes..];
        if (!TryReadNumber(ref rest, out int protocol) || !TryReadNumber(ref rest, out int players)) return false;
        if (!TryReadNumber(ref rest, out int maxPlayers) || !TryReadNumber(ref rest, out int modCount)) return false;
        if (!TryReadText(ref rest, MaxNameBytes, out string name) || !TryReadText(ref rest, MaxVersionBytes, out string version)) return false;
        if (!TryReadText(ref rest, MaxModeBytes, out string mode) || !TryReadText(ref rest, MaxHashBytes, out string hash)) return false;

        bool passwordRequired = rest.Length > 0 && (rest[0] & 1) != 0;
        info = new ServerInfo(ServerText.CleanName(name), ServerText.CleanToken(version, MaxVersionBytes), protocol,
            ServerText.CleanToken(mode, MaxModeBytes), players, maxPlayers, ServerText.CleanToken(hash, MaxHashBytes), modCount)
        {
            PasswordRequired = passwordRequired,
        };
        return true;
    }

    /// <summary>
    /// Writes <paramref name="value"/> as 16 bits (clamped to them) at <paramref name="at"/>; the offset after it.
    /// </summary>
    static int WriteNumber(byte[] buffer, int at, int value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(at), (ushort)Math.Clamp(value, 0, ushort.MaxValue));
        return at + 2;
    }

    /// <summary>
    /// Writes <paramref name="text"/> as a length byte and at most <paramref name="max"/> UTF-8 bytes at <paramref name="at"/>; the offset after it.
    /// </summary>
    static int WriteText(byte[] buffer, int at, string text, int max)
    {
        while (Encoding.UTF8.GetByteCount(text) > max) text = text[..^(char.IsLowSurrogate(text[^1]) && text.Length > 1 ? 2 : 1)];

        int count = Encoding.UTF8.GetBytes(text, buffer.AsSpan(at + 1));
        buffer[at] = (byte)count;
        return at + 1 + count;
    }

    /// <summary>
    /// Takes a 16-bit number off the front of <paramref name="rest"/>.
    /// </summary>
    static bool TryReadNumber(ref ReadOnlySpan<byte> rest, out int value)
    {
        value = 0;
        if (rest.Length < 2) return false;

        value = BinaryPrimitives.ReadUInt16LittleEndian(rest);
        rest = rest[2..];
        return true;
    }

    /// <summary>
    /// Takes a text of at most <paramref name="max"/> bytes off the front of <paramref name="rest"/>.
    /// </summary>
    static bool TryReadText(ref ReadOnlySpan<byte> rest, int max, out string text)
    {
        text = "";
        if (rest.Length < 1 || rest[0] > max || rest.Length < 1 + rest[0]) return false;

        text = Encoding.UTF8.GetString(rest.Slice(1, rest[0]));
        rest = rest[(1 + rest[0])..];
        return true;
    }

    #endregion

    #region Datagram

    /// <summary>
    /// <paramref name="payload"/> as the datagram a plain socket sends: <see cref="LibraryHeader"/>, then the payload.
    /// </summary>
    public static byte[] Datagram(ReadOnlySpan<byte> payload)
    {
        byte[] datagram = new byte[payload.Length + 1];
        datagram[0] = LibraryHeader;
        payload.CopyTo(datagram.AsSpan(1));
        return datagram;
    }

    /// <summary>
    /// The payload of a datagram a plain socket received; false when it is no unconnected message.
    /// </summary>
    public static bool TryPayload(ReadOnlySpan<byte> datagram, out ReadOnlySpan<byte> payload)
    {
        payload = default;
        if (datagram.Length < 1 || datagram[0] != LibraryHeader) return false;

        payload = datagram[1..];
        return true;
    }

    #endregion
}
