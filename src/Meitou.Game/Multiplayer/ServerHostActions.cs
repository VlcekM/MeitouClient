using System.Text.Json.Nodes;
using Meitou.Data.Save;
using Meitou.Game.Host;
using Meitou.Simulation.Replication.Hub;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Saving;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// What the host's menu and the players' feedback forms ask of a server's saves (docs/replication.md "Host and join", docs/feedback.md
/// "Multiplayer"): a save, a load or a feedback save is a request <see cref="GameSaves"/> takes
/// between ticks on the next loop frame, as the keys F5 and F9 and the control channel's <c>quicksave</c> make them. A name is a save folder's name
/// under Meitou's save folder (<see cref="SaveCatalog.SlotFolder"/> validates it: no path leaves it), never a path.
/// </summary>
sealed class ServerHostActions(GameHost host) : IHubHostActions
{
    /// <summary>
    /// <see cref="WorldSettings"/>' text, kept until a setting changes.
    /// </summary>
    string? _worldSettings;

    /// <summary>
    /// The mods' server-wide settings as <see cref="WorldSettings"/> holds them (null: no mod has one).
    /// </summary>
    string? _modSettings;

    /// <summary>
    /// Whether a feedback save is queued, being written or being uploaded (one at a time; 0 or 1).
    /// </summary>
    int _feedbackSaving;

    /// <inheritdoc/>
    public HostResult Save(string name) => Save(name, _ => { });

    /// <inheritdoc/>
    public HostResult Save(string name, Action<HostResult> done)
    {
        if (!host.Saves.SavesAvailable(out _) || Occupied) return HostResult.Busy;
        if (!TrySaveFolder(name, out string folder)) return HostResult.BadText;

        host.Saves.HostSaveRequested = (folder, written => _ = Answer(written, done));
        return HostResult.Ok;
    }

    /// <summary>
    /// Says how the host's save ended once its write has (none: nothing was written).
    /// </summary>
    static async Task Answer(Task<bool>? written, Action<HostResult> done)
    {
        var result = HostResult.Failed;
        try
        {
            if (written is not null && await written) result = HostResult.Ok;
        }
        finally
        {
            done(result);
        }
    }

    /// <inheritdoc/>
    public HostResult Load(string name)
    {
        if (!TryResolveSave(name, out string folder, out var error)) return error;

        host.Saves.LoadRequested = (folder, false);
        return HostResult.Ok;
    }

    /// <inheritdoc/>
    public HostResult Import(string name, ImportOptions options)
    {
        if (!TryResolveSave(name, out string folder, out var error)) return error;

        host.Saves.ImportRequested = (folder, options);
        return HostResult.Ok;
    }

    /// <summary>
    /// Checks that saves can be read now and resolves <paramref name="name"/> (empty: the host's quicksave, its name: the players' slot,
    /// <see cref="QuickSave.PlayerQuicksaveName"/>) to an existing save folder.
    /// </summary>
    bool TryResolveSave(string name, out string folder, out HostResult error)
    {
        folder = "";
        if (!host.Saves.SavesAvailable(out _) || Occupied)
        {
            error = HostResult.Busy;
            return false;
        }

        if (!TrySaveFolder(name, out folder))
        {
            error = HostResult.BadText;
            return false;
        }

        if (!File.Exists(Path.Combine(folder, SaveFolder.QuickSaveName)))
        {
            error = HostResult.NoSuchSave;
            return false;
        }

        error = HostResult.Ok;
        return true;
    }

    /// <inheritdoc/>
    public IReadOnlyList<HostSave> Saves()
    {
        string root = QuickSave.DefaultRoot;
        return [.. SaveCatalog.Scan(root).Select(slot => new HostSave(NameOf(root, slot), slot.ModifiedUtc.Ticks))];
    }

    /// <summary>
    /// Whether a save or a load is being written or read, or one is asked for and not yet taken: one request at a time, so none is accepted and then
    /// dropped by the frame that runs another (<see cref="GameSaves.RequestPending"/>).
    /// </summary>
    bool Occupied => host.Saves.Busy() || host.Saves.RequestPending;

    /// <inheritdoc/>
    public string? WorldSettings
    {
        get
        {
            // A mod may change its own server-wide setting (a window of its own, its console command): the players get that too.
            string? mods = ServerModSettings.Values(host.Modding.SettingsGroups())?.ToJsonString();
            if (mods != _modSettings) (_modSettings, _worldSettings) = (mods, null);

            return _worldSettings ??= WorldSettingsText();
        }
    }

    /// <summary>
    /// The settings this server's world plays by, the Gameplay ones read from the install's settings.cfg when the config has none, and the mods'
    /// server-wide settings (<see cref="ServerModSettings"/>).
    /// </summary>
    string WorldSettingsText()
    {
        _ = host.Saves.Gameplay;
        var settings = host.Config.WorldSettings();
        var mods = ServerModSettings.Values(host.Modding.SettingsGroups());
        _modSettings = mods?.ToJsonString();
        if (mods is not null) settings[ServerModSettings.Key] = mods;

        return settings.ToJsonString();
    }

    /// <inheritdoc/>
    public HostResult ChangeWorldSettings(string json)
    {
        if (Occupied) return HostResult.Busy;   // a load makes its world from the config, so none changes under it
        if (UserConfig.ParseWorldSettings(json) is not { } changes || !TakeSettings(changes)) return HostResult.BadText;

        _worldSettings = WorldSettingsText();
        host.LocalWorld?.MarkSeatInterestChanged();   // a paused world publishes the rules the players read
        if (!host.GameOptions.StopWithHost) host.Config.Save();   // a hosted game's config is its host's, which keeps the change itself
        Console.WriteLine($"server    the settings changed: {changes.ToJsonString()}");
        return HostResult.Ok;
    }

    /// <summary>
    /// Takes the changed world settings and mods' server-wide settings in <paramref name="changes"/>: all of them or, when one cannot be read,
    /// none (false). The mods' are checked first, as the world's are taken at once.
    /// </summary>
    bool TakeSettings(JsonObject changes)
    {
        bool hasMods = changes.Remove(ServerModSettings.Key, out var node);
        var mods = node is JsonObject values ? ServerModSettings.Checked(host.Modding.SettingsGroups(), values) : null;
        if (hasMods && mods is null) return false;
        if (changes.Count > 0 && !SettingsLink.TakeWorldSettings(host, changes)) return false;

        if (mods is not null) ServerModSettings.Take(mods);
        if (node is not null) changes[ServerModSettings.Key] = node;
        return true;
    }

    /// <inheritdoc/>
    public HostResult FeedbackSave(string token, Action<HostResult> done)
    {
        if (!host.Saves.SavesAvailable(out _)) return HostResult.Off;   // a server with no population has no world to save
        if (Occupied || Interlocked.CompareExchange(ref _feedbackSaving, 1, 0) != 0) return HostResult.Busy;

        string folder = FeedbackSender.NewSaveFolder();
        host.Saves.FeedbackSaveRequested = (folder, written => _ = Send(token, folder, written, done));
        return HostResult.Ok;
    }

    /// <summary>
    /// Uploads the written feedback save (none: the world could not be saved) and says how it ended.
    /// </summary>
    async Task Send(string token, string folder, Task? written, Action<HostResult> done)
    {
        var result = HostResult.Failed;
        try
        {
            if (written is not null) result = await FeedbackSender.SendServerSave(token, folder, written);
        }
        finally
        {
            Volatile.Write(ref _feedbackSaving, 0);
            done(result);
        }
    }

    /// <summary>
    /// The save name a request uses for <paramref name="slot"/>: its folder name after its playthrough folders under <paramref name="root"/>.
    /// </summary>
    static string NameOf(string root, SaveSlot slot) =>
        SaveCatalog.RelativeGroup(root, slot.Folder) is { Length: > 0 } group ? group + "/" + slot.Name : slot.Name;

    /// <summary>
    /// Resolves <paramref name="name"/> to a save folder: empty for the host's quicksave, <see cref="QuickSave.PlayerQuicksaveName"/> for the
    /// players' slot (routed by name because the hub reaches a save only by name), or a validated save slot name.
    /// </summary>
    static bool TrySaveFolder(string name, out string folder)
    {
        if (name.Length == 0)
        {
            folder = QuickSave.Folder();
            return true;
        }

        if (name.Equals(QuickSave.PlayerQuicksaveName, StringComparison.OrdinalIgnoreCase))
        {
            folder = QuickSave.PlayerFolder();
            return true;
        }

        return TryFolder(name, out folder);
    }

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
