using System.Security.Cryptography;

namespace Meitou.Simulation.Replication.Protocol;

/// <summary>
/// A player's key pair (ECDSA P-256, docs/replication.md "Identity"): its public half goes in the hello, its private half answers the server's
/// challenge (<see cref="JoinProof"/>). A direct connection's player is who holds the key: the game keeps one in its data folder; a new key is a new
/// player.
/// </summary>
public sealed class PlayerKey : IDisposable
{
    /// <summary>
    /// The key pair.
    /// </summary>
    readonly ECDsa _key;

    /// <summary>
    /// A key over <paramref name="key"/>, which it disposes.
    /// </summary>
    PlayerKey(ECDsa key)
    {
        _key = key;
        PublicKey = key.ExportSubjectPublicKeyInfo();
        Identity = JoinProof.IdentityOf(PublicKey);
    }

    /// <summary>
    /// The public key (X.509 SubjectPublicKeyInfo, DER), as the hello carries it.
    /// </summary>
    public byte[] PublicKey { get; }

    /// <summary>
    /// The identity a server gives the key's player on a direct connection (<see cref="JoinProof.IdentityOf"/>).
    /// </summary>
    public string Identity { get; }

    /// <summary>
    /// A new key pair.
    /// </summary>
    public static PlayerKey Create()
    {
        var key = PlayerKeyAlgorithm.New();
        key.GenerateKey(ECCurve.NamedCurves.nistP256);
        return new PlayerKey(key);
    }

    /// <summary>
    /// The key pair stored as <paramref name="pkcs8"/> (<see cref="Export"/>); throws <see cref="CryptographicException"/> for anything else.
    /// </summary>
    public static PlayerKey Import(ReadOnlySpan<byte> pkcs8)
    {
        var key = PlayerKeyAlgorithm.New();
        try
        {
            key.ImportPkcs8PrivateKey(pkcs8, out _);
            if (key.KeySize != 256) throw new CryptographicException("not a P-256 key");
            return new PlayerKey(key);
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The key pair as PKCS#8 (its private half included: kept by the player only).
    /// </summary>
    public byte[] Export() => _key.ExportPkcs8PrivateKey();

    /// <summary>
    /// The answer to the server's challenge <paramref name="nonce"/> (<see cref="JoinProof.Signed"/>).
    /// </summary>
    public byte[] Sign(ReadOnlySpan<byte> nonce) => _key.SignData(JoinProof.Signed(nonce), HashAlgorithmName.SHA256);

    /// <summary>
    /// Disposes the key pair.
    /// </summary>
    public void Dispose() => _key.Dispose();
}
