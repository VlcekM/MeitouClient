using System.Diagnostics;
using System.Globalization;
using Meitou.Data.Save;
using Meitou.Game.Host;
using Meitou.Simulation.Saving;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The end of a server the game started for its host (<c>--stop-with-host</c>, docs/replication.md "Host and join"): once the host has gone, the game
/// is saved to its hosted save (<see cref="Folder"/>) and the server stops when that write has ended, or after <see cref="SaveLimit"/>.
/// </summary>
sealed class HostedServerStop(GameHost host)
{
    /// <summary>
    /// How long the save may take before the server stops without it (the host's game waits a little longer, <see cref="ServerSessions"/>).
    /// </summary>
    internal static readonly TimeSpan SaveLimit = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The time a new hosted save's name carries (<see cref="Folder"/>).
    /// </summary>
    const string StampFormat = "yyyy-MM-dd HH-mm-ss";

    /// <summary>
    /// The clock when the host was found gone; 0 while it was not.
    /// </summary>
    long _since;

    /// <summary>
    /// Whether the save was handed to the game's saves (<see cref="GameSaves.SaveRequestedFolder"/>).
    /// </summary>
    bool _saveAsked;

    /// <summary>
    /// Once a loop frame after the host has gone: true when the run is to end now. Asks for the save once no load covers the world, then waits for its
    /// write; a game with nothing to save ends at once.
    /// </summary>
    internal bool Step()
    {
        if (_since == 0) _since = Stopwatch.GetTimestamp();
        if (!_saveAsked && !TryAskSave()) return true;
        if (_saveAsked && host.Saves.SaveRequestedFolder is null && !host.Saves.Busy()) return true;
        if (Stopwatch.GetElapsedTime(_since) <= SaveLimit) return false;

        Console.Error.WriteLine("hub       the hosted game's save did not end in time: the server stops without waiting for it");
        return true;
    }

    /// <summary>
    /// Hands the save to the game's saves when it can be made now; false when the game has nothing to save, true otherwise (a load that runs is
    /// waited for: the save is asked again next frame).
    /// </summary>
    bool TryAskSave()
    {
        if (!host.Saves.SavesAvailable(out string why) || !host.LocalSession.World.Player.Exists)
        {
            Console.WriteLine($"hub       the host has gone: the server stops without saving ({(why.Length > 0 ? why : "no player squad")})");
            return false;
        }

        if (host.Saves.Busy() || host.Saves.RequestPending) return true;

        string folder = Folder();
        host.Saves.SaveRequestedFolder = folder;
        _saveAsked = true;
        Console.WriteLine($"hub       the host has gone: saving the hosted game to {folder}, then the server stops (--stop-with-host)");
        return true;
    }

    /// <summary>
    /// The hosted save: the save the game was last loaded from when it is in Meitou's save folder, else (a new game, an original Kenshi save, which is
    /// never written, or an autosave or quicksave, which the next game played writes over) a new save there named after the time.
    /// </summary>
    string Folder()
    {
        string root = QuickSave.DefaultRoot;
        if (host.Saves.LoadedFolder is { } loaded && SaveCatalog.IsUnder(root, loaded)
            && !QuickSave.IsGameNamed(Path.GetFileName(Path.TrimEndingDirectorySeparator(loaded))))
            return loaded;

        return SaveCatalog.SlotFolder(root, HostedName(DateTime.Now.ToString(StampFormat, CultureInfo.InvariantCulture)));
    }

    /// <summary>
    /// A test of whether a name is a hosted save's name as the game makes it (<see cref="Folder"/>) in the language it runs in now: a name the game
    /// chose, not the player, which a feedback report keeps readable (<see cref="SaveNames"/>). The language is read here, on the calling thread, so
    /// the test itself runs on any thread.
    /// </summary>
    internal static Func<string, bool> HostedNameTest()
    {
        string[] around = HostedName("\n").Split('\n');
        return name => IsHostedName(name, around);
    }

    /// <summary>
    /// Whether <paramref name="name"/> is a time stamp between <paramref name="around"/>'s two parts (<see cref="HostedName"/> split at its stamp).
    /// </summary>
    static bool IsHostedName(string name, string[] around)
    {
        if (around.Length != 2 || name.Length <= around[0].Length + around[1].Length) return false;
        if (!name.StartsWith(around[0], StringComparison.Ordinal) || !name.EndsWith(around[1], StringComparison.Ordinal)) return false;

        string stamp = name[around[0].Length..^around[1].Length];
        return DateTime.TryParseExact(stamp, StampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    }

    /// <summary>
    /// A hosted save's name around <paramref name="stamp"/>.
    /// </summary>
    static string HostedName(string stamp) => Loc.Tr("Hosted game {1}", stamp);
}
