using System.Security.Cryptography;

namespace Meitou.Simulation.Replication.Protocol;

/// <summary>
/// The ECDSA a <see cref="PlayerKey"/> and <see cref="JoinProof.Verify"/> work with: the platform's, unless it cannot do what they do with a P-256 key.
/// On Windows the platform's ECDsa is CNG's ncrypt, which Wine (Proton) has only for RSA (docs/replication.md "Identity"); there the key goes through
/// bcrypt.dll instead (<see cref="BCryptP256"/>). Both give the same key files, public keys and signatures.
/// </summary>
static class PlayerKeyAlgorithm
{
    /// <summary>
    /// What the check signs.
    /// </summary>
    static ReadOnlySpan<byte> CheckData => "Meitou player key check"u8;

    /// <summary>
    /// Whether the platform's ECDsa makes, stores, reads, signs with and verifies a P-256 key; checked once.
    /// </summary>
    static readonly Lazy<bool> PlatformServes = new(PlatformDoesP256);

    /// <summary>
    /// A new ECDsa without a key, to generate or import one.
    /// </summary>
    internal static ECDsa New()
    {
        if (PlatformServes.Value || !OperatingSystem.IsWindows()) return ECDsa.Create();

        return new BCryptP256();
    }

    /// <summary>
    /// Whether the platform's ECDsa does every step a player key takes: make it, write and read it as PKCS#8, sign with it, and verify that
    /// signature through the public key's SubjectPublicKeyInfo.
    /// </summary>
    static bool PlatformDoesP256()
    {
        try
        {
            using var made = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using var read = ECDsa.Create();
            read.ImportPkcs8PrivateKey(made.ExportPkcs8PrivateKey(), out _);
            byte[] signature = read.SignData(CheckData, HashAlgorithmName.SHA256);

            using var verifier = ECDsa.Create();
            verifier.ImportSubjectPublicKeyInfo(made.ExportSubjectPublicKeyInfo(), out _);
            return verifier.VerifyData(CheckData, signature, HashAlgorithmName.SHA256);
        }
        catch (CryptographicException e)
        {
            Console.Error.WriteLine($"multiplayer: the system's ECDSA cannot keep a player key ({e.Message}); player keys go through bcrypt");
            return false;
        }
    }
}
