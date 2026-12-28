using System.Security.Cryptography;
using Meitou.Content;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// This player's key (docs/replication.md "Identity"): made on the first join and kept in the data folder (<see cref="Path"/>), so servers know the
/// player again under any name. Whoever has the file is the player: it is never sent, logged or bundled with feedback. A lost file is a new player.
/// </summary>
static class PlayerKeyFile
{
    /// <summary>
    /// The key, once read or made.
    /// </summary>
    static PlayerKey? s_key;

    /// <summary>
    /// Guards the first read.
    /// </summary>
    static readonly Lock Gate = new();

    /// <summary>
    /// The file the key is kept in.
    /// </summary>
    internal static string Path => DataFolder.Folder("multiplayer", "player.key");

    /// <summary>
    /// The player's key: the file's, else a new one written to it. One the file cannot give or take (unreadable, not a key, a folder that cannot be
    /// written) is made for this run alone: servers see a new player, and the file is left as it was.
    /// </summary>
    internal static PlayerKey Key
    {
        get
        {
            lock (Gate)
            {
                return s_key ??= Load();
            }
        }
    }

    /// <summary>
    /// The player's identity as servers and their saves know it; null while the player has no key yet, which reading this never makes.
    /// </summary>
    internal static string? KnownIdentity => File.Exists(Path) ? Key.Identity : null;

    /// <summary>
    /// Reads the file, or makes a key and writes it when there is none.
    /// </summary>
    static PlayerKey Load()
    {
        string path = Path;
        try
        {
            var key = File.Exists(path) ? PlayerKey.Import(File.ReadAllBytes(path)) : Made(path);
            Console.WriteLine($"multiplayer: playing as identity {key.Identity}");
            return key;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            Console.Error.WriteLine($"multiplayer: the player key at {path} cannot be used ({e.Message}); this run joins with a key of its own");
            return PlayerKey.Create();
        }
    }

    /// <summary>
    /// A new key, written to <paramref name="path"/> (readable by this user only where the system has file modes).
    /// </summary>
    static PlayerKey Made(string path)
    {
        var key = PlayerKey.Create();
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        string written = path + ".new";
        File.WriteAllBytes(written, key.Export());
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(written, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(written, path);
        return key;
    }
}
