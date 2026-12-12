using System.Diagnostics;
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

        if (host.Saves.Busy()) return true;

        string folder = Folder();
        host.Saves.SaveRequestedFolder = folder;
        _saveAsked = true;
        Console.WriteLine($"hub       the host has gone: saving the hosted game to {folder}, then the server stops (--stop-with-host)");
        return true;
    }

    /// <summary>
    /// The hosted save: the save the game was last loaded from when it is in Meitou's save folder, else (a new game, an original Kenshi save, which is
    /// never written) a new save there named after the time.
    /// </summary>
    string Folder()
    {
        string root = QuickSave.DefaultRoot;
        if (host.Saves.LoadedFolder is { } loaded && SaveCatalog.IsUnder(root, loaded)) return loaded;

        string name = Loc.Tr("Hosted game {1}", DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture));
        return SaveCatalog.SlotFolder(root, name);
    }
}
