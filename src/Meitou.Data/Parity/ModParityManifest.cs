using System.Security.Cryptography;

namespace Meitou.Data.Parity;

/// <summary>
/// What a server and its clients must hold the same of to play one world (docs/replication.md "Mod parity"): the game's version, the server's
/// settings that the replica's own data depends on, the load order with each mod's Workshop item and SHA-256 digests, and the fingerprints of what
/// code mods changed in the game data. Built once per process (<see cref="ModParity"/>); two manifests are the same when their <see cref="Hash"/> is.
/// </summary>
public sealed class ModParityManifest
{
    /// <summary>
    /// The most mods a manifest holds (a longer one is refused when read).
    /// </summary>
    public const int MaxMods = 2048;

    /// <summary>
    /// The most files one list of an entry (scripts, code) holds.
    /// </summary>
    public const int MaxFiles = 8192;

    /// <summary>
    /// The most settings and code edits a manifest holds.
    /// </summary>
    public const int MaxSmallLists = 4096;

    /// <summary>
    /// The longest name, path or text in a manifest (UTF-8 bytes).
    /// </summary>
    public const int MaxTextBytes = 1024;

    /// <summary>
    /// The encoded manifest, made on first use.
    /// </summary>
    byte[]? _encoded;

    /// <summary>
    /// A manifest of <paramref name="engine"/>'s build with the given settings, mods in load order and code edits; <see cref="Hash"/> is made here.
    /// </summary>
    public ModParityManifest(
        string engine, IReadOnlyDictionary<string, string> config, IReadOnlyList<ModParityEntry> mods, IReadOnlyList<string> codeEdits)
    {
        Engine = engine;
        Config = config;
        Mods = mods;
        CodeEdits = codeEdits;
        Hash = Convert.ToHexStringLower(SHA256.HashData(ModParityCodec.Encode(this, withWorkshopIds: false)));
    }

    /// <summary>
    /// The game's version: the build's tag and commit.
    /// </summary>
    public string Engine { get; }

    /// <summary>
    /// The settings the replica's own data depends on (<see cref="ModParityBuilder.CurrentConfig"/>), by key.
    /// </summary>
    public IReadOnlyDictionary<string, string> Config { get; }

    /// <summary>
    /// The data files of the load order, in order: the core files, then the mods.
    /// </summary>
    public IReadOnlyList<ModParityEntry> Mods { get; }

    /// <summary>
    /// The fingerprints of the changes code mods made to the game data after the files (<see cref="GameDatabase.CodeEdits"/>), in order.
    /// </summary>
    public IReadOnlyList<string> CodeEdits { get; }

    /// <summary>
    /// The SHA-256, lower-case hex, of everything above but the Workshop ids: the one value that tells equal manifests (what a lobby publishes as
    /// <c>meitou_mods_hash</c>).
    /// </summary>
    public string Hash { get; }

    /// <summary>
    /// Data packages offered for this join only. Excluded from the parity hash and the launcher's public mod list.
    /// </summary>
    public IReadOnlyDictionary<string, ModPackage> Packages { get; init; } = new Dictionary<string, ModPackage>();

    /// <summary>
    /// The manifest as it travels (the Workshop ids included), made once.
    /// </summary>
    public byte[] Encode() => _encoded ??= ModParityCodec.Encode(this, withWorkshopIds: true);

    /// <summary>
    /// Reads a manifest a peer sent; false, with <paramref name="problem"/>, when it is malformed or holds more than the limits allow. Never throws.
    /// </summary>
    public static bool TryDecode(ReadOnlySpan<byte> bytes, out ModParityManifest? manifest, out string? problem) =>
        ModParityCodec.TryDecode(bytes, out manifest, out problem);

    /// <summary>
    /// The mods of the load order that are mods (the core files left out), in order.
    /// </summary>
    public IEnumerable<ModParityEntry> ModFiles => Mods.Where(m => m.Kind == ModParityKind.Mod);
}
