using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace Meitou.Simulation.Replication.Protocol;

/// <summary>
/// The calls of Windows' bcrypt.dll that make, store and use an ECDSA P-256 key (<see cref="BCryptP256"/>). Each throws
/// <see cref="CryptographicException"/> when bcrypt fails.
/// </summary>
[SupportedOSPlatform("windows")]
static partial class BCryptNative
{
    /// <summary>
    /// The library.
    /// </summary>
    const string Library = "bcrypt.dll";

    /// <summary>
    /// The algorithm's name (<c>BCRYPT_ECDSA_P256_ALGORITHM</c>).
    /// </summary>
    const string AlgorithmName = "ECDSA_P256";

    /// <summary>
    /// The key size in bits.
    /// </summary>
    const int KeyBits = 256;

    /// <summary>
    /// <c>STATUS_INVALID_SIGNATURE</c>: a signature that does not verify.
    /// </summary>
    const int StatusInvalidSignature = unchecked((int)0xC000A000);

    /// <summary>
    /// The blob type of a public key (<c>BCRYPT_ECCPUBLIC_BLOB</c>).
    /// </summary>
    internal const string PublicBlob = "ECCPUBLICBLOB";

    /// <summary>
    /// The blob type of a key pair (<c>BCRYPT_ECCPRIVATE_BLOB</c>).
    /// </summary>
    internal const string PrivateBlob = "ECCPRIVATEBLOB";

    /// <summary>
    /// The algorithm's provider, opened on first use and kept for the process.
    /// </summary>
    static readonly Lazy<nint> Algorithm = new(OpenAlgorithm);

    /// <summary>
    /// A new key pair.
    /// </summary>
    internal static KeyHandle Generate()
    {
        Check(BCryptGenerateKeyPair(Algorithm.Value, out var key, KeyBits, 0), nameof(BCryptGenerateKeyPair));

        int status = BCryptFinalizeKeyPair(key, 0);
        if (status != 0) key.Dispose();

        Check(status, nameof(BCryptFinalizeKeyPair));
        return key;
    }

    /// <summary>
    /// The key in <paramref name="blob"/>, of type <paramref name="blobType"/> (<see cref="PublicBlob"/> or <see cref="PrivateBlob"/>).
    /// </summary>
    internal static KeyHandle Import(string blobType, ReadOnlySpan<byte> blob)
    {
        Check(BCryptImportKeyPair(Algorithm.Value, 0, blobType, out var key, blob, blob.Length, 0), nameof(BCryptImportKeyPair));
        return key;
    }

    /// <summary>
    /// <paramref name="key"/> as a blob of type <paramref name="blobType"/>, which is <paramref name="size"/> bytes long.
    /// </summary>
    internal static byte[] Export(KeyHandle key, string blobType, int size)
    {
        byte[] blob = new byte[size];
        Check(BCryptExportKey(key, 0, blobType, blob, size, out int written, 0), nameof(BCryptExportKey));
        if (written != size) throw new CryptographicException("bcrypt exported a key blob of an unexpected size");

        return blob;
    }

    /// <summary>
    /// The signature of <paramref name="hash"/> by <paramref name="key"/>, <paramref name="size"/> bytes (r and s).
    /// </summary>
    internal static byte[] Sign(KeyHandle key, ReadOnlySpan<byte> hash, int size)
    {
        // The output is given at its full size: asked for the size first, Wine's bcrypt answers with half of it.
        byte[] signature = new byte[size];
        Check(BCryptSignHash(key, 0, hash, hash.Length, signature, size, out int written, 0), nameof(BCryptSignHash));
        if (written != size) throw new CryptographicException("bcrypt made a signature of an unexpected size");

        return signature;
    }

    /// <summary>
    /// Whether <paramref name="signature"/> is <paramref name="key"/>'s signature of <paramref name="hash"/>.
    /// </summary>
    internal static bool Verify(KeyHandle key, ReadOnlySpan<byte> hash, ReadOnlySpan<byte> signature)
    {
        int status = BCryptVerifySignature(key, 0, hash, hash.Length, signature, signature.Length, 0);
        if (status == StatusInvalidSignature) return false;

        Check(status, nameof(BCryptVerifySignature));
        return true;
    }

    /// <summary>
    /// Opens the algorithm's provider.
    /// </summary>
    static nint OpenAlgorithm()
    {
        Check(BCryptOpenAlgorithmProvider(out nint algorithm, AlgorithmName, null, 0), nameof(BCryptOpenAlgorithmProvider));
        return algorithm;
    }

    /// <summary>
    /// Throws when <paramref name="status"/> (an NTSTATUS) is not success.
    /// </summary>
    static void Check(int status, string call)
    {
        if (status != 0) throw new CryptographicException($"{call} failed with 0x{status:X8}");
    }

    /// <summary>
    /// <c>BCryptOpenAlgorithmProvider</c>.
    /// </summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int BCryptOpenAlgorithmProvider(out nint algorithm, string algorithmId, string? implementation, int flags);

    /// <summary>
    /// <c>BCryptGenerateKeyPair</c>.
    /// </summary>
    [LibraryImport(Library)]
    private static partial int BCryptGenerateKeyPair(nint algorithm, out KeyHandle key, int length, int flags);

    /// <summary>
    /// <c>BCryptFinalizeKeyPair</c>.
    /// </summary>
    [LibraryImport(Library)]
    private static partial int BCryptFinalizeKeyPair(KeyHandle key, int flags);

    /// <summary>
    /// <c>BCryptImportKeyPair</c>.
    /// </summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int BCryptImportKeyPair(nint algorithm, nint importKey, string blobType, out KeyHandle key, ReadOnlySpan<byte> input,
        int inputLength, int flags);

    /// <summary>
    /// <c>BCryptExportKey</c>.
    /// </summary>
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int BCryptExportKey(KeyHandle key, nint exportKey, string blobType, Span<byte> output, int outputLength, out int written,
        int flags);

    /// <summary>
    /// <c>BCryptSignHash</c>.
    /// </summary>
    [LibraryImport(Library)]
    private static partial int BCryptSignHash(KeyHandle key, nint padding, ReadOnlySpan<byte> hash, int hashLength, Span<byte> signature,
        int signatureLength, out int written, int flags);

    /// <summary>
    /// <c>BCryptVerifySignature</c>.
    /// </summary>
    [LibraryImport(Library)]
    private static partial int BCryptVerifySignature(KeyHandle key, nint padding, ReadOnlySpan<byte> hash, int hashLength,
        ReadOnlySpan<byte> signature, int signatureLength, int flags);

    /// <summary>
    /// <c>BCryptDestroyKey</c>.
    /// </summary>
    [LibraryImport(Library)]
    private static partial int BCryptDestroyKey(nint key);

    /// <summary>
    /// A bcrypt key, destroyed with its handle.
    /// </summary>
    internal sealed class KeyHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        /// <summary>
        /// An empty handle, for the marshaller to fill.
        /// </summary>
        public KeyHandle()
            : base(ownsHandle: true)
        {
        }

        /// <summary>
        /// Destroys the key.
        /// </summary>
        protected override bool ReleaseHandle() => BCryptDestroyKey(handle) == 0;
    }
}
