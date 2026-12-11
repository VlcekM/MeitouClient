using Meitou.Content;

namespace Meitou.Data.Parity;

/// <summary>
/// The process's own <see cref="ModParityManifest"/>, made once when a server starts listening or a client connects (it reads every mod's files, so
/// nothing makes it before). <see cref="Hash"/> is what a lobby publishes as <c>meitou_mods_hash</c>.
/// </summary>
public static class ModParity
{
    /// <summary>
    /// Guards <see cref="Ensure"/>.
    /// </summary>
    static readonly Lock Gate = new();

    /// <summary>
    /// The manifest <see cref="Ensure"/> made; null before.
    /// </summary>
    static ModParityManifest? s_local;

    /// <summary>
    /// The manifest of this process's loaded data; null until <see cref="Ensure"/> ran.
    /// </summary>
    public static ModParityManifest? Local => Volatile.Read(ref s_local);

    /// <summary>
    /// The combined hash of <see cref="Local"/> (64 lower-case hex characters, a lobby's <c>meitou_mods_hash</c>); null until <see cref="Ensure"/> ran.
    /// </summary>
    public static string? Hash => Local?.Hash;

    /// <summary>
    /// The manifest of <paramref name="install"/> with <paramref name="data"/> loaded (its files and code edits), made on the first call and the same
    /// after, whatever the arguments of a later one.
    /// </summary>
    public static ModParityManifest Ensure(GameInstall install, GameDatabase data, string engine)
    {
        lock (Gate)
        {
            return s_local ??= ModParityBuilder.Build(install, data.Files, data.CodeEdits, engine, ModParityBuilder.CurrentConfig());
        }
    }

    /// <summary>
    /// Forgets <see cref="Local"/> (a test, or a load order that changed in the process).
    /// </summary>
    public static void Reset()
    {
        lock (Gate) s_local = null;
    }
}
