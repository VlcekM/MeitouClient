using System.Diagnostics;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Parity;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// This process's mod manifest (docs/replication.md "Mod parity"), made once when a server starts listening or a client connects, from the loaded game
/// data. The hash it gives is the one a lobby publishes as <c>meitou_mods_hash</c> (<see cref="ModParity.Hash"/>).
/// </summary>
static class ModParityLocal
{
    /// <summary>
    /// The game's version as the manifest names it: the build's tag and commit.
    /// </summary>
    public static string Engine => $"{BuildVersion.Tag} {BuildVersion.Commit}";

    /// <summary>
    /// The manifest of <paramref name="install"/> with <paramref name="data"/> loaded: made (every mod's files read and hashed) on the first call,
    /// logged, and the same after.
    /// </summary>
    public static ModParityManifest Of(GameInstall install, GameDatabase data)
    {
        if (ModParity.Local is { } made) return made;

        var watch = Stopwatch.StartNew();
        var manifest = ModParity.Ensure(install, data, Engine);
        Console.WriteLine($"mods      parity manifest: {manifest.Mods.Count} data files in {watch.ElapsedMilliseconds} ms, hash {manifest.Hash}");
        return manifest;
    }
}
