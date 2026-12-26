using System.Security.Cryptography;
using System.Text;

namespace Meitou.Simulation.Replication.Protocol;

/// <summary>
/// What a client proves to the hub without sending a secret (docs/replication.md "Identity"): the server gives each connection a random challenge
/// (<see cref="ServerMessage.Challenge"/>); the client signs it with its <see cref="PlayerKey"/>, and answers it with a keyed hash of the host token or
/// the admin password. An answer is good for that connection only: another connection is given another challenge.
/// </summary>
public static class JoinProof
{
    /// <summary>
    /// DER header of the uncompressed P-256 SubjectPublicKeyInfo exported by PlayerKey, followed by two 32-byte coordinates.
    /// </summary>
    static ReadOnlySpan<byte> PublicKeyHeader =>
    [
        0x30, 0x59, 0x30, 0x13, 0x06, 0x07, 0x2a, 0x86, 0x48, 0xce, 0x3d, 0x02, 0x01,
        0x06, 0x08, 0x2a, 0x86, 0x48, 0xce, 0x3d, 0x03, 0x01, 0x07, 0x03, 0x42, 0x00, 0x04
    ];

    /// <summary>
    /// The bytes of a challenge.
    /// </summary>
    public const int NonceBytes = 32;

    /// <summary>
    /// The longest public key a hello may carry (a P-256 SubjectPublicKeyInfo is 91 bytes).
    /// </summary>
    public const int MaxPublicKeyBytes = 256;

    /// <summary>
    /// The longest signature or keyed hash an answer may carry.
    /// </summary>
    public const int MaxAnswerBytes = 256;

    /// <summary>
    /// The bytes of the key's hash an identity names (128 bits).
    /// </summary>
    const int FingerprintBytes = 16;

    /// <summary>
    /// The digits of a key identity's hex.
    /// </summary>
    static readonly System.Buffers.SearchValues<char> HexDigits = System.Buffers.SearchValues.Create("0123456789abcdef");

    /// <summary>
    /// What a direct connection's identity starts with.
    /// </summary>
    public const string KeyPrefix = "key_";

    /// <summary>
    /// What a Steam connection's identity starts with.
    /// </summary>
    public const string SteamPrefix = "steam_";

    /// <summary>
    /// What a key signs before the challenge (so a signature is never good for anything else).
    /// </summary>
    static readonly byte[] JoinContext = Encoding.ASCII.GetBytes("Meitou join proof\0");

    /// <summary>
    /// What a host-token answer hashes before the challenge.
    /// </summary>
    static readonly byte[] HostContext = Encoding.ASCII.GetBytes("Meitou host proof\0");

    /// <summary>
    /// What an admin-password answer hashes before the challenge.
    /// </summary>
    static readonly byte[] AdminContext = Encoding.ASCII.GetBytes("Meitou admin proof\0");

    /// <summary>
    /// What a server join-password answer hashes before the challenge.
    /// </summary>
    static readonly byte[] PasswordContext = Encoding.ASCII.GetBytes("Meitou server password\0");

    /// <summary>
    /// A new random challenge.
    /// </summary>
    public static byte[] NewNonce() => RandomNumberGenerator.GetBytes(NonceBytes);

    /// <summary>
    /// The identity of the player holding the key whose public half is <paramref name="publicKey"/>: <see cref="KeyPrefix"/> and the first 16 bytes
    /// of the key's SHA-256 in lower-case hex.
    /// </summary>
    public static string IdentityOf(ReadOnlySpan<byte> publicKey) =>
        KeyPrefix + Convert.ToHexStringLower(SHA256.HashData(publicKey)[..FingerprintBytes]);

    /// <summary>
    /// The identity of the Steam user <paramref name="steamId"/>.
    /// </summary>
    public static string SteamIdentity(ulong steamId) => SteamPrefix + steamId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Whether <paramref name="text"/> has an identity's form: <see cref="KeyPrefix"/> and 32 lower-case hex digits, or <see cref="SteamPrefix"/> and a
    /// number.
    /// </summary>
    public static bool IsIdentity(string text)
    {
        if (text.StartsWith(KeyPrefix, StringComparison.Ordinal))
            return text.Length == KeyPrefix.Length + FingerprintBytes * 2 && !text.AsSpan(KeyPrefix.Length).ContainsAnyExcept(HexDigits);

        var steamId = text.AsSpan(Math.Min(text.Length, SteamPrefix.Length));
        bool number = ulong.TryParse(steamId, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _);
        return text.StartsWith(SteamPrefix, StringComparison.Ordinal) && number;
    }

    /// <summary>
    /// The short form of <paramref name="identity"/> the logs show.
    /// </summary>
    public static string Short(string identity) =>
        identity.StartsWith(KeyPrefix, StringComparison.Ordinal) && identity.Length > KeyPrefix.Length + 8 ? identity[..(KeyPrefix.Length + 8)] : identity;

    /// <summary>
    /// What a key signs for <paramref name="nonce"/>.
    /// </summary>
    internal static byte[] Signed(ReadOnlySpan<byte> nonce) => [.. JoinContext, .. nonce];

    /// <summary>
    /// Whether <paramref name="signature"/> is the signature of <paramref name="nonce"/> by the P-256 key <paramref name="publicKey"/>.
    /// </summary>
    public static bool Verify(ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> signature)
    {
        // Only pass the game's named curve to the provider. Unsupported curves can throw outside CryptographicException.
        if (publicKey.Length != PublicKeyHeader.Length + 64 || !publicKey.StartsWith(PublicKeyHeader)) return false;
        if (signature.Length != 64) return false;

        using var key = PlayerKeyAlgorithm.New();

        try
        {
            key.ImportSubjectPublicKeyInfo(publicKey, out int read);
            return read == publicKey.Length && key.KeySize == 256 && key.VerifyData(Signed(nonce), signature, HashAlgorithmName.SHA256);
        }
        catch (Exception e) when (e is CryptographicException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// The answer that proves the host token <paramref name="token"/> for <paramref name="nonce"/>.
    /// </summary>
    public static byte[] HostAnswer(string token, ReadOnlySpan<byte> nonce) => Answer(HostContext, token, nonce);

    /// <summary>
    /// The answer that proves the admin password <paramref name="password"/> for <paramref name="nonce"/>.
    /// </summary>
    public static byte[] AdminAnswer(string password, ReadOnlySpan<byte> nonce) => Answer(AdminContext, password, nonce);

    /// <summary>
    /// The answer that proves the server join password <paramref name="password"/> for <paramref name="nonce"/>.
    /// </summary>
    public static byte[] PasswordAnswer(string password, ReadOnlySpan<byte> nonce) => Answer(PasswordContext, password, nonce);

    /// <summary>
    /// Whether <paramref name="answer"/> proves the server join password <paramref name="password"/> for <paramref name="nonce"/>, compared in
    /// constant time; never for an empty password.
    /// </summary>
    internal static bool ProvesPassword(string password, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> answer)
    {
        if (password.Length == 0) return false;

        byte[] expected = Answer(PasswordContext, password, nonce);
        return CryptographicOperations.FixedTimeEquals(expected, answer);
    }

    /// <summary>
    /// Whether <paramref name="answer"/> proves <paramref name="secret"/> for <paramref name="nonce"/>, compared in constant time; never for an empty
    /// secret.
    /// </summary>
    internal static bool Proves(string secret, bool host, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> answer)
    {
        if (secret.Length == 0) return false;

        byte[] expected = Answer(host ? HostContext : AdminContext, secret, nonce);
        return CryptographicOperations.FixedTimeEquals(expected, answer);
    }

    /// <summary>
    /// HMAC-SHA256 keyed by <paramref name="secret"/> over <paramref name="context"/> and <paramref name="nonce"/>.
    /// </summary>
    static byte[] Answer(byte[] context, string secret, ReadOnlySpan<byte> nonce)
    {
        byte[] message = [.. context, .. nonce];
        return HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), message);
    }
}
