using Meitou.Data.Save;
using Meitou.Game.Host;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Saving;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// What the host's menu asks of a server's saves (docs/replication.md "Host and join"): a save or a load is a request <see cref="GameSaves"/> takes
/// between ticks on the next loop frame, as the keys F5 and F9 and the control channel's <c>quicksave</c> make them. A name is a save folder's name
/// under Meitou's save folder (<see cref="SaveCatalog.SlotFolder"/> validates it: no path leaves it), never a path.
/// </summary>
sealed class ServerHostActions(GameHost host) : IHubHostActions
{
    /// <inheritdoc/>
    public HostResult Save(string name)
    {
        if (!host.Saves.SavesAvailable(out _) || host.Saves.Busy()) return HostResult.Busy;

        if (name.Length == 0)
        {
            host.Saves.QuickSaveRequested = true;
            return HostResult.Ok;
        }

        if (!TryFolder(name, out string folder)) return HostResult.BadText;

        host.Saves.SaveRequestedFolder = folder;
        return HostResult.Ok;
    }

    /// <inheritdoc/>
    public HostResult Load(string name)
    {
        if (!host.Saves.SavesAvailable(out _) || host.Saves.Busy()) return HostResult.Busy;

        string folder = QuickSave.Folder();
        if (name.Length > 0 && !TryFolder(name, out folder)) return HostResult.BadText;
        if (!File.Exists(Path.Combine(folder, SaveFolder.QuickSaveName))) return HostResult.NoSuchSave;

        host.Saves.LoadRequested = (folder, false);
        return HostResult.Ok;
    }

    /// <inheritdoc/>
    public IReadOnlyList<HostSave> Saves()
    {
        string root = QuickSave.DefaultRoot;
        return [.. SaveCatalog.Scan(root).Select(slot => new HostSave(NameOf(root, slot), slot.ModifiedUtc.Ticks))];
    }

    /// <summary>
    /// The save name a request uses for <paramref name="slot"/>: its folder name after its playthrough folders under <paramref name="root"/>.
    /// </summary>
    static string NameOf(string root, SaveSlot slot) =>
        SaveCatalog.RelativeGroup(root, slot.Folder) is { Length: > 0 } group ? group + "/" + slot.Name : slot.Name;

    /// <summary>
    /// The folder of the save <paramref name="name"/> under the save folder; false for a name that is not a safe one.
    /// </summary>
    static bool TryFolder(string name, out string folder)
    {
        try
        {
            folder = SaveCatalog.SlotFolder(QuickSave.DefaultRoot, name);
            return true;
        }
        catch (ArgumentException)
        {
            folder = "";
            return false;
        }
    }
}
