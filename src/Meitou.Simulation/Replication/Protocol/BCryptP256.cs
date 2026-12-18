using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace Meitou.Simulation.Replication.Protocol;

/// <summary>
/// An ECDSA P-256 key kept by bcrypt.dll (<see cref="BCryptNative"/>), for Windows systems whose ncrypt has no P-256 (<see cref="PlayerKeyAlgorithm"/>).
/// It moves through <see cref="ECParameters"/>, so .NET's own PKCS#8 and SubjectPublicKeyInfo code reads and writes it, and it signs in IEEE P1363
/// (r and s, 32 bytes each), as the platform's ECDsa does.
/// </summary>
[SupportedOSPlatform("windows")]
sealed class BCryptP256 : ECDsa
{
    /// <summary>
    /// The bytes of a coordinate, of the private scalar and of each half of a signature.
    /// </summary>
    const int FieldBytes = 32;

    /// <summary>
    /// The bytes of a key blob's header (<c>BCRYPT_ECCKEY_BLOB</c>: the magic and the field size).
    /// </summary>
    const int HeaderBytes = 8;

    /// <summary>
    /// The magic of a public key blob (<c>BCRYPT_ECDSA_PUBLIC_P256_MAGIC</c>).
    /// </summary>
    const uint PublicMagic = 0x31534345;

    /// <summary>
    /// The magic of a key pair blob (<c>BCRYPT_ECDSA_PRIVATE_P256_MAGIC</c>).
    /// </summary>
    const uint PrivateMagic = 0x32534345;

    /// <summary>
    /// The object identifier of the curve (secp256r1).
    /// </summary>
    const string CurveOid = "1.2.840.10045.3.1.7";

    /// <summary>
    /// The key, once made or imported.
    /// </summary>
    BCryptNative.KeyHandle? _key;

    /// <summary>
    /// Whether <see cref="_key"/> has its private half.
    /// </summary>
    bool _private;

    /// <summary>
    /// An instance without a key, to generate or import one.
    /// </summary>
    public BCryptP256()
    {
        KeySizeValue = FieldBytes * 8;
        LegalKeySizesValue = [new KeySizes(KeySizeValue, KeySizeValue, 0)];
    }

    /// <summary>
    /// Makes a new key pair on <paramref name="curve"/>, which must be P-256.
    /// </summary>
    public override void GenerateKey(ECCurve curve)
    {
        RequireP256(curve);
        Replace(BCryptNative.Generate(), true);
    }

    /// <summary>
    /// Takes the P-256 key in <paramref name="parameters"/>: its public point, and its private scalar when there is one.
    /// </summary>
    public override void ImportParameters(ECParameters parameters)
    {
        parameters.Validate();
        RequireP256(parameters.Curve);
        if (parameters.Q.X?.Length != FieldBytes || parameters.Q.Y?.Length != FieldBytes) throw new CryptographicException("not a P-256 public point");
        if (parameters.D is { Length: not FieldBytes }) throw new CryptographicException("not a P-256 private key");

        bool hasPrivate = parameters.D is not null;
        byte[] blob = Blob(parameters, hasPrivate);
        try
        {
            Replace(BCryptNative.Import(hasPrivate ? BCryptNative.PrivateBlob : BCryptNative.PublicBlob, blob), hasPrivate);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(blob);
        }
    }

    /// <summary>
    /// The key's public point, and its private scalar when <paramref name="includePrivateParameters"/>.
    /// </summary>
    public override ECParameters ExportParameters(bool includePrivateParameters)
    {
        var key = Key;
        if (includePrivateParameters && !_private) throw new CryptographicException("the key has no private half");

        // A key pair is read through its private blob, which holds the public point too.
        int fields = _private ? 3 : 2;
        byte[] blob = BCryptNative.Export(key, _private ? BCryptNative.PrivateBlob : BCryptNative.PublicBlob, HeaderBytes + fields * FieldBytes);
        try
        {
            return Parameters(blob, includePrivateParameters);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(blob);
        }
    }

    /// <summary>
    /// The signature of <paramref name="hash"/> (IEEE P1363).
    /// </summary>
    public override byte[] SignHash(byte[] hash)
    {
        if (!_private) throw new CryptographicException("the key has no private half");

        return BCryptNative.Sign(Key, hash, 2 * FieldBytes);
    }

    /// <summary>
    /// Whether <paramref name="signature"/> (IEEE P1363) is the key's signature of <paramref name="hash"/>.
    /// </summary>
    public override bool VerifyHash(byte[] hash, byte[] signature) =>
        signature.Length == 2 * FieldBytes && BCryptNative.Verify(Key, hash, signature);

    /// <summary>
    /// Destroys the key.
    /// </summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing) _key?.Dispose();

        base.Dispose(disposing);
    }

    /// <summary>
    /// The key; throws when there is none yet.
    /// </summary>
    BCryptNative.KeyHandle Key => _key ?? throw new CryptographicException("no key has been generated or imported");

    /// <summary>
    /// Makes <paramref name="key"/> this instance's key, destroying the one before.
    /// </summary>
    void Replace(BCryptNative.KeyHandle key, bool hasPrivate)
    {
        _key?.Dispose();
        _key = key;
        _private = hasPrivate;
    }

    /// <summary>
    /// Throws unless <paramref name="curve"/> is the named curve P-256.
    /// </summary>
    static void RequireP256(ECCurve curve)
    {
        if (!curve.IsNamed || curve.Oid.Value != CurveOid) throw new CryptographicException("not a P-256 key");
    }

    /// <summary>
    /// The bcrypt blob of <paramref name="parameters"/>: the header, X, Y and, for a key pair, the private scalar.
    /// </summary>
    static byte[] Blob(ECParameters parameters, bool hasPrivate)
    {
        byte[] blob = new byte[HeaderBytes + (hasPrivate ? 3 : 2) * FieldBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(blob, hasPrivate ? PrivateMagic : PublicMagic);
        BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(4), FieldBytes);

        parameters.Q.X!.CopyTo(blob, HeaderBytes);
        parameters.Q.Y!.CopyTo(blob, HeaderBytes + FieldBytes);
        if (hasPrivate) parameters.D!.CopyTo(blob, HeaderBytes + 2 * FieldBytes);

        return blob;
    }

    /// <summary>
    /// The parameters in the bcrypt blob <paramref name="blob"/>, with the private scalar when <paramref name="includePrivate"/>.
    /// </summary>
    static ECParameters Parameters(byte[] blob, bool includePrivate)
    {
        var point = new ECPoint
        {
            X = blob[HeaderBytes..(HeaderBytes + FieldBytes)],
            Y = blob[(HeaderBytes + FieldBytes)..(HeaderBytes + 2 * FieldBytes)],
        };
        return new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = point,
            D = includePrivate ? blob[(HeaderBytes + 2 * FieldBytes)..] : null,
        };
    }
}
