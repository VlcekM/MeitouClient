using System.Collections.Concurrent;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Gameplay.Economy;
using Meitou.Game.Ui;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Items;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Host;

/// <summary>
/// Wires the callbacks <see cref="PlayerInterface"/> asks the host for: saves, info panel, factions, buildings, world map, items, tooltips and the
/// character editor. Shared by the Vulkan and Metal loops so both expose the same interaction layer.
/// </summary>
sealed class PlayerInterfaceServices(GameHost host)
{
    /// <summary>
    /// The viewer's own identity and standing in the shown snapshot.
    /// </summary>
    Simulation.Player.SeatView Viewer => host.Session.CurrentSnapshot.Viewer;

    /// <summary>
    /// Connects the host's data and UI callbacks to <paramref name="ui"/>.
    /// </summary>
    internal void Configure(PlayerInterface ui)
    {
        host.Modding.ConnectModUi(ui);
        ConnectSaves(ui);
        ConnectMultiplayer(ui);
        ConnectInfoPanel(ui);
        ConnectVoice(ui);
        ConnectChatChannels(ui);
        ui.ChristmasNotice = new ChristmasNotice(host.Config);
        ui.OpenReplays = () => host.ReplaysDialog.Open();
        ui.InventoryWindows.SplitStacks = host.Config.SplitStacks;

        // The region (BIOME_GROUP) under a point, for the biome banner.
        ui.BiomeBanner.RegionAt = (x, z) => host.ActiveWeather?.World.RegionAt(x, z).Def is { } def ? (def.StringId, def.Name) : null;
        ui.Build.BuildHost = host.BuildingSync.MakeBuildServices();
        ui.SquadWindows.SquadLimits = () => host.PopData?.Bodies;
        ui.ModExtensions = () => host.Modding.WorldExtensions;
        ui.GameDb = () => host.Scene.Database;
        ui.Furniture.Rocks = () => host.PopData?.ResourceNodes;
        ui.Prospecting.MapData = () => host.PopData;
        ui.Frontend.RequestStartPreview = (record, kit, seed, yaw, w, h) => host.CustomStartPreview.Request(record, kit, seed, yaw, w, h);
        ui.Frontend.DiagFaultWarningPending = Rendering.Gpu.Core.DeviceFault.Tracking && InteractiveStartupDialog();

        ConnectFactions(ui);
        ConnectBuildings(ui);
        ConnectWorldMap(ui);
        ConnectItems(ui);
        host.CharacterEditor.ConfigureEditor(ui);
    }

    /// <summary>
    /// A faction's name: a human faction's as its players renamed it, else the data's (a clan's as it was founded).
    /// </summary>
    internal string? FactionNameOf(int faction)
    {
        if (HumanFactionOf(faction) is { Name: { } renamed }) return renamed;

        // A replica's data does not know the clans founded since its start, so the directory names them.
        if (host.PopData is { } d && (host.Session is WorldSession || d.Relations.Knows(faction)))
            return d.Relations.Knows(faction) ? d.FactionRecord(faction).Name : null;

        // A replica has no population data: the server's faction directory names the factions (clans founded since the start included).
        var directory = host.Session.CurrentSnapshot.FactionDirectory;
        return (uint)faction < (uint)directory.Count ? directory[faction].Name : null;
    }

    /// <summary>
    /// The human faction (the first player's or a clan) at place <paramref name="faction"/> of the faction list in the shown snapshot; null for another.
    /// </summary>
    internal Simulation.Factions.HumanFactionView? HumanFactionOf(int faction)
    {
        foreach (var human in host.Session.CurrentSnapshot.HumanFactions)
        {
            if (human.Index == faction) return human;
        }

        return null;
    }

    /// <summary>
    /// The save windows' services: the Load button fix, the Hide Kenshi saves tick (kept in the config), the save in use, deleting saves and
    /// managing playthrough folders.
    /// </summary>
    void ConnectSaves(PlayerInterface ui)
    {
        ui.Frontend.CanUseLocalSaves = host.Input.CanUseLocalSaves;
        ui.Frontend.FixLoadButton = host.Config.FixLoadButton;
        ui.Frontend.HideKenshiSaves = host.Config.HideKenshiSaves;
        ui.Frontend.HideKenshiSavesChanged = KeepHideKenshiSaves;
        ui.Frontend.SaveInUse = SaveInUse;
        ui.Frontend.DeleteSave = DeleteSave;
        ui.Frontend.SaveRoot = Simulation.Saving.QuickSave.DefaultRoot;
        ui.Frontend.CreateSaveFolder = CreateSaveFolder;
        ui.Frontend.DeleteSaveFolder = DeleteSaveFolder;
        ui.Frontend.RenameSaveFolder = RenameSaveFolder;
        ui.Frontend.MoveSaveToFolder = MoveSaveToFolder;
    }

    /// <summary>
    /// Whether this run is an interactive graphical session that can show a startup dialog (not a screenshot, headless, no-GPU, hidden-window or
    /// benchmark run).
    /// </summary>
    bool InteractiveStartupDialog() =>
        host.WorldOptions.Screenshot is null
        && !host.WorldOptions.Headless
        && !host.WorldOptions.NoGpu
        && !host.WorldOptions.HiddenWindow
        && host.GameOptions.Benchmark is null
        && host.GameOptions.PlayBench is null
        && host.GameOptions.Sweep is null;

    /// <summary>
    /// The hash of this game's mod parity manifest for the server browser, which asks on its worker: the manifest is made from the game data in
    /// play, as a join makes it (<see cref="Replica.ModParityLocal"/>); null while no game data is loaded.
    /// </summary>
    string? LocalModsHash() => host.Scene.Database is { } db ? Replica.ModParityLocal.Of(host.Install, db).Hash : null;

    /// <summary>
    /// The Multiplayer window's remembered choices (kept in the config) and its joins in this game, the connection the host menu uses, and a notice the
    /// title shows.
    /// </summary>
    void ConnectMultiplayer(PlayerInterface ui)
    {
        ui.MultiplayerDialog.Settings = host.Config.Multiplayer ??= new();
        ui.MultiplayerDialog.SaveSettings = host.Config.Save;
        ui.MultiplayerDialog.Joins = host.Servers;
        ui.MultiplayerDialog.Browser.LocalMods = LocalModsHash;
        ui.HostMenu.Connection = host.Replica;
        ui.ServerSettings = host.Servers.WorldSettings;
        ui.Frontend.StartNotice = host.GameOptions.TitleNotice;
    }

    /// <summary>
    /// The information panel opens as it was last left while the fix keeps it (<see cref="UserConfig.KeepInfoPanel"/>); each press is kept.
    /// </summary>
    void ConnectInfoPanel(PlayerInterface ui)
    {
        ui.InfoExpanded = host.Config.KeepInfoPanel && host.Config.InfoPanelExtended;
        ui.InfoExpandedChanged = KeepInfoPanelState;
    }

    /// <summary>
    /// Writes the information panel's state to the config at once, so a quit or crash keeps it.
    /// </summary>
    void KeepInfoPanelState(bool extended)
    {
        host.Config.InfoPanelExtended = extended;
        host.Config.Save();
    }

    /// <summary>
    /// Connects proximity voice chat enablement and persisted per-server voice mutes to <c>meitou.user.json</c>.
    /// </summary>
    void ConnectVoice(PlayerInterface ui)
    {
        ui.Voice.SetInitialEnabled(host.Config.VoiceChatEnabled);
        ui.Voice.EnabledChanged = KeepVoiceChatEnabled;
        ui.Voice.RememberedVoiceMutes = remote => GetServerList(host.Config.Multiplayer?.VoiceMutes, remote);
        ui.Voice.SetRememberedVoiceMute = (remote, name, muted) => SetServerList(host.Config.Multiplayer?.VoiceMutes, remote, name, muted);
    }

    /// <summary>
    /// Writes the proximity voice chat enabled state to the config at once.
    /// </summary>
    void KeepVoiceChatEnabled(bool enabled)
    {
        host.Config.VoiceChatEnabled = enabled;
        host.Config.Save();
    }

    /// <summary>
    /// Connects remembered per-server chat channel opt-outs, collapsed state, and Faithful panel size to <c>meitou.user.json</c>.
    /// </summary>
    void ConnectChatChannels(PlayerInterface ui)
    {
        ui.Chat.RememberedOptOuts = remote => GetServerList(host.Config.Multiplayer?.ChannelOptOuts, remote);
        ui.Chat.SetRememberedOptOut = (remote, channel, optedOut) => SetServerList(host.Config.Multiplayer?.ChannelOptOuts, remote, channel, optedOut);
        ui.Chat.Log.RememberedIgnores = remote => GetServerList(host.Config.Multiplayer?.IgnoredPlayers, remote);
        ui.Chat.Log.SetRememberedIgnore = (remote, name, ignored) => SetServerList(host.Config.Multiplayer?.IgnoredPlayers, remote, name, ignored);
        ui.Chat.Collapsed = host.Config.ChatCollapsed;
        ui.Chat.SetCollapsed = KeepChatCollapsed;
        ui.Chat.WhisperTabEnabled = host.Config.ChatWhisperTab;
        ui.Chat.SetWhisperTabEnabled = KeepWhisperTabEnabled;
        ui.ChatPanel.SavedSize = () => (host.Config.FaithfulChatWidth, host.Config.FaithfulChatHeight);
        ui.ChatPanel.SaveSize = KeepFaithfulChatSize;
    }

    /// <summary>
    /// Saves the private-message tab's visibility through the same config as the other chat preferences.
    /// </summary>
    void KeepWhisperTabEnabled(bool enabled)
    {
        host.Config.ChatWhisperTab = enabled;
        host.Config.Save();
    }

    /// <summary>
    /// Writes the multiplayer chat panel's collapsed state to the config at once.
    /// </summary>
    void KeepChatCollapsed(bool collapsed)
    {
        host.Config.ChatCollapsed = collapsed;
        host.Config.Save();
    }

    /// <summary>
    /// Writes the Faithful UI chat panel's saved width and height fractions to the config at once.
    /// </summary>
    void KeepFaithfulChatSize(float widthFrac, float heightFrac)
    {
        host.Config.FaithfulChatWidth = widthFrac;
        host.Config.FaithfulChatHeight = heightFrac;
        host.Config.Save();
    }

    /// <summary>
    /// Reads a per-server string list from <paramref name="map"/> (case-insensitive server address key, merging any legacy gateway or IP aliases).
    /// </summary>
    IReadOnlyList<string> GetServerList(Dictionary<string, List<string>>? map, string remote)
    {
        if (map is null) return [];

        var keys = ServerKeys(remote);
        List<string>? merged = null;
        HashSet<string>? seen = null;
        foreach (var (k, list) in map)
        {
            if (list is null || !keys.Contains(k)) continue;

            if (merged is null)
            {
                merged = [.. list];
                seen = new(merged, StringComparer.OrdinalIgnoreCase);
                continue;
            }

            foreach (string item in list)
            {
                if (seen!.Add(item)) merged.Add(item);
            }
        }

        return merged ?? [];
    }

    /// <summary>
    /// The canonical key of the per-server lists for <paramref name="remote"/> (<c>udp://host:port</c>): its stable listed address when joined
    /// through a gateway or verified IP (<see cref="Multiplayer.MultiplayerSettings.Gateways"/>), else <paramref name="remote"/>, lower-cased.
    /// </summary>
    string ListedAddress(string remote)
    {
        string address = remote.Trim().ToLowerInvariant();
        int scheme = address.IndexOf("://", StringComparison.Ordinal);
        string prefix = scheme < 0 ? "" : address[..(scheme + 3)];
        string hostPort = address[prefix.Length..];

        if (host.Config.Multiplayer?.Gateways is { } gateways)
        {
            foreach (var (gateway, listed) in gateways)
            {
                if (string.Equals(gateway, hostPort, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(listed))
                    return prefix + listed.Trim().ToLowerInvariant();
            }
        }

        return address;
    }

    /// <summary>
    /// The canonical key for <paramref name="remote"/> together with any raw or gateway/IP aliases that map to it, so entries saved before a
    /// server gained a DNS name or gateway mapping stay readable and removable.
    /// </summary>
    HashSet<string> ServerKeys(string remote)
    {
        string address = remote.Trim().ToLowerInvariant();
        string key = ListedAddress(remote);
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { key, address };
        int scheme = key.IndexOf("://", StringComparison.Ordinal);
        string prefix = scheme < 0 ? "" : key[..(scheme + 3)];
        string listedHostPort = key[prefix.Length..];

        if (host.Config.Multiplayer?.Gateways is { } gateways)
        {
            foreach (var (gateway, listed) in gateways)
            {
                if (string.Equals(listed, listedHostPort, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(gateway))
                    keys.Add(prefix + gateway.Trim().ToLowerInvariant());
            }
        }

        return keys;
    }

    /// <summary>
    /// Adds or removes <paramref name="value"/> (case-insensitive) in a per-server string list and persists <see cref="GameHost.Config"/>.
    /// </summary>
    void SetServerList(Dictionary<string, List<string>>? map, string remote, string value, bool include)
    {
        if (map is null) return;

        string key = ListedAddress(remote);
        if (!include)
        {
            var keys = ServerKeys(remote);
            foreach (string existing in map.Keys.Where(keys.Contains).ToList())
            {
                if (map[existing] is not { } aliasList) continue;

                aliasList.RemoveAll(n => n.Equals(value, StringComparison.OrdinalIgnoreCase));
                if (aliasList.Count == 0) map.Remove(existing);
            }

            host.Config.Save();
            return;
        }

        string? existingKey = map.Keys.FirstOrDefault(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        List<string>? list = existingKey is not null ? map[existingKey] : null;
        if (list is null)
        {
            list = [];
            map[existingKey ?? key] = list;
        }

        list.RemoveAll(n => n.Equals(value, StringComparison.OrdinalIgnoreCase));
        list.Add(value);
        host.Config.Save();
    }

    /// <summary>
    /// Writes the load window's Hide Kenshi saves tick to the config at once, so a closed window or crash keeps it.
    /// </summary>
    void KeepHideKenshiSaves(bool hide)
    {
        host.Config.HideKenshiSaves = hide;
        host.Config.Save();
    }

    /// <summary>
    /// The save folder is the one the running world was loaded from or last saved to.
    /// </summary>
    bool SaveInUse(string folder)
    {
        if (!Viewer.Exists || host.Saves.SaveInUse is not { } used) return false;

        return string.Equals(Path.GetFullPath(used), Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Deletes a save folder; returns the message to show when that failed, else null.
    /// </summary>
    static string? DeleteSave(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "Failed to delete save: " + e.Message;
        }
    }

    /// <summary>
    /// Creates a playthrough folder under Meitou's writable save root; returns an error message on failure, else null.
    /// </summary>
    static string? CreateSaveFolder(string relativeGroup)
    {
        try
        {
            string target = Data.Save.SaveCatalog.GroupFolder(Simulation.Saving.QuickSave.DefaultRoot, relativeGroup);
            if (Directory.Exists(target)) return "A folder with that name already exists.";

            Directory.CreateDirectory(target);
            return null;
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }
    }

    /// <summary>
    /// Deletes a playthrough folder under Meitou's writable save root (refusing if any save inside is currently in use); returns an error message
    /// on failure, else null.
    /// </summary>
    string? DeleteSaveFolder(string relativeGroup)
    {
        try
        {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Simulation.Saving.QuickSave.DefaultRoot));
            string target = Path.TrimEndingDirectorySeparator(Data.Save.SaveCatalog.GroupFolder(root, relativeGroup));
            if (string.Equals(target, root, StringComparison.OrdinalIgnoreCase)) return "Cannot delete the main save folder.";

            if (Viewer.Exists && host.Saves.SaveInUse is { } used)
            {
                string usedFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(used));
                if (string.Equals(usedFull, target, StringComparison.OrdinalIgnoreCase)
                    || usedFull.StartsWith(target + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    return "This folder contains the save currently in use and cannot be deleted.";
                }
            }

            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            return null;
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return "Failed to delete folder: " + e.Message;
        }
    }

    /// <summary>
    /// Renames a playthrough folder under Meitou's writable save root (refusing if any save inside is in use or the destination already exists),
    /// updating <see cref="UserConfig.ContinueSave"/> if it pointed inside the renamed folder. Returns an error message on failure, else null.
    /// </summary>
    string? RenameSaveFolder(string relativeGroup, string newLeafName)
    {
        try
        {
            string validated = Data.Save.SaveCatalog.ValidateName(newLeafName.Trim());
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Simulation.Saving.QuickSave.DefaultRoot));
            string source = Path.TrimEndingDirectorySeparator(Data.Save.SaveCatalog.GroupFolder(root, relativeGroup));
            if (string.Equals(source, root, StringComparison.OrdinalIgnoreCase)) return "Cannot rename the main save folder.";
            if (!Directory.Exists(source)) return "Folder does not exist.";

            string? parent = Path.GetDirectoryName(source);
            if (string.IsNullOrEmpty(parent)) return "Invalid folder path.";

            string dest = Path.TrimEndingDirectorySeparator(Path.Combine(parent, validated));
            if (string.Equals(source, dest, StringComparison.Ordinal)) return null;

            if (Viewer.Exists && host.Saves.SaveInUse is { } used)
            {
                string usedFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(used));
                if (string.Equals(usedFull, source, StringComparison.OrdinalIgnoreCase)
                    || usedFull.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    return "This folder contains the save currently in use and cannot be renamed.";
                }
            }

            bool caseOnly = string.Equals(source, dest, StringComparison.OrdinalIgnoreCase);
            if (!caseOnly && Directory.Exists(dest)) return "A folder with that name already exists.";

            if (caseOnly)
            {
                string temp = Path.Combine(parent, "_rename_" + Guid.NewGuid().ToString("N")[..8]);
                Directory.Move(source, temp);
                Directory.Move(temp, dest);
            }
            else
            {
                Directory.Move(source, dest);
            }

            if (host.Config.ContinueSave is { Length: > 0 } cont)
            {
                string contFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cont));
                if (string.Equals(contFull, source, StringComparison.OrdinalIgnoreCase))
                {
                    host.Config.ContinueSave = dest;
                    host.Config.Save();
                }
                else if (contFull.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    host.Config.ContinueSave = dest + contFull[source.Length..];
                    host.Config.Save();
                }
            }

            return null;
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return "Failed to rename folder: " + e.Message;
        }
    }

    /// <summary>
    /// Moves a writable Meitou save folder into playthrough folder <paramref name="targetGroup"/> (empty for root), updating
    /// <see cref="UserConfig.ContinueSave"/> when it pointed at the moved save. Returns an error message on failure, else null.
    /// </summary>
    string? MoveSaveToFolder(string slotFolder, string targetGroup)
    {
        try
        {
            if (SaveInUse(slotFolder)) return "This save is currently in use and cannot be moved.";

            string root = Simulation.Saving.QuickSave.DefaultRoot;
            string source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(slotFolder));
            string name = Path.GetFileName(source);
            string destParent = Data.Save.SaveCatalog.GroupFolder(root, targetGroup);
            Directory.CreateDirectory(destParent);
            string dest = Path.Combine(destParent, name);

            if (string.Equals(source, Path.TrimEndingDirectorySeparator(Path.GetFullPath(dest)), StringComparison.OrdinalIgnoreCase))
                return null;
            if (Directory.Exists(dest)) return "A save with that name already exists in the destination folder.";

            Directory.Move(source, dest);

            if (host.Config.ContinueSave is { Length: > 0 } cont
                && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(cont)), source, StringComparison.OrdinalIgnoreCase))
            {
                host.Config.ContinueSave = dest;
                host.Config.Save();
            }

            return null;
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return "Failed to move save: " + e.Message;
        }
    }

    /// <summary>
    /// The faction services: names, the rename's test, the faction tab's list and its info panel.
    /// </summary>
    void ConnectFactions(PlayerInterface ui)
    {
        ui.FactionName = FactionNameOf;
        ui.OwnerName = (faction, town) => host.BuildingSync.OwnerName(faction, town);
        ui.PlayerFactionName = () => ui.ShownFactionName(Viewer.Faction) ?? "";

        // The rename's test (FUN_1402e7950, as RenameFactionCommand's): another faction of the data has the name.
        ui.FactionWindow.FactionNameTaken = name => host.PopData is { } fd
            ? fd.Factions.Where((f, i) => i != Viewer.Faction).Any(f => f.Name == name)
            : host.Session.CurrentSnapshot.FactionDirectory.Where((f, i) => i != Viewer.Faction).Any(f => f.Name == name);

        // The faction tab's list (docs/game/ui-screens.md "Faction tab"): every faction the player has met but the player's, the `not real` ones and
        // the generation template, with the player's relation towards it.
        ui.FactionWindow.FactionRelations = () =>
        {
            if (host.PopData is not { } d || host.Session is not WorldSession) return ReplicaFactionRows(ui);
            if (Viewer.Faction is not (>= 0 and var own) || !d.Relations.Contains(own)) return [];

            var known = host.Session.CurrentSnapshot.KnownFactions;
            return [.. d.Relations.Factions
                .Select((f, i) => (f, i))
                .Where(p => p.i != own && known.Contains(p.i) && !p.f.NotReal && p.f.Id != "GENERATION_TEMPLATE_FACTION")
                .Select(p => new FactionListRow(p.i, d.ShownFactionName(p.i), ui.StandingTo(p.i).Value))];
        };

        // Its info panel's contracts and events, read from the live world as the list above is (a collection changed mid-read shows the panel empty
        // for that frame).
        ui.FactionWindow.FactionInfo = () =>
        {
            try
            {
                return host.Session.FactionInfo(FactionNameOf);
            }
            catch (InvalidOperationException)
            {
                return ([], []);
            }
        };

        ui.FactionWindow.FactionColour = () => host.Session.CurrentSnapshot.FactionColour;
        ui.FactionWindow.RequestDyePreview = (c1, c2, yaw, w, h) => host.FactionDyePreview.RequestPreview(c1, c2, yaw, w, h);
        ui.FactionWindow.RandomizeDyePreviewNpc = () => host.FactionDyePreview.RandomizeNpc();
        ui.FactionWindow.NextDyePreviewItem = () => host.FactionDyePreview.NextPreviewItem();
        ui.FactionWindow.DyePreviewItem = () => host.FactionDyePreview.CurrentPreviewItem();
    }

    /// <summary>
    /// The faction tab's list of a replica (no population data): the same rows from the snapshot's faction directory and standings.
    /// </summary>
    IReadOnlyList<FactionListRow> ReplicaFactionRows(PlayerInterface ui)
    {
        var snapshot = host.Session.CurrentSnapshot;
        if (Viewer.Faction is not (>= 0 and var own)) return [];

        return [.. snapshot.FactionDirectory
            .Select((f, i) => (f, i))
            .Where(p => p.i != own && snapshot.KnownFactions.Contains(p.i) && !p.f.NotReal && p.f.Id != "GENERATION_TEMPLATE_FACTION")
            .Select(p => new FactionListRow(p.i, FactionNameOf(p.i) ?? p.f.Name, ui.StandingTo(p.i).Value))];
    }

    /// <summary>
    /// The building panel's services: the build target, the upgrade chain, the build data and the power output.
    /// </summary>
    void ConnectBuildings(PlayerInterface ui)
    {
        var selection = ui.BuildingSelection;

        // A BUILDING's construction target (its Condition rows): the sum of its materials' required amounts.
        selection.BuildTarget = record => BuildingDataOf(record)?.Materials.Sum(m => m.Required);

        // The upgrade chain of a BUILDING (the panel's [UPGRADE] / [DOWNGRADE]) and its build data (their tooltips' materials).
        selection.UnlockedUpgradeOf = (record, wall, unlocked) =>
            host.PopData is { } d ? BuildingUpgrades.UnlockedUpgradeOf(d.Db, record, wall, unlocked.Contains) : null;
        selection.DowngradeOf = record => host.PopData is { } d ? BuildingUpgrades.DowngradeOf(d.Db, record) : null;
        selection.BuildingData = BuildingDataOf;
        selection.FunctionKeyOf = record => host.PopData is { } d && BuildingDataOf(record) is { } data
            ? ConstructionSystem.FunctionKey(d.Db, data, record)
            : null;
        selection.PowerOutput = record => host.PopData?.Db.Find(record)?.GetInt("power output");
        selection.Useable.MachineData = record => host.PopData is { } d && d.Db.Find(record) is { Type: FcsRecordType.Building } r
            ? MachineData.From(d.Db, r)
            : null;
    }

    /// <summary>
    /// The build data of a BUILDING record; null for another record or without data.
    /// </summary>
    BuildingBuildData? BuildingDataOf(string record) =>
        host.PopData?.Db.Find(record) is { Type: FcsRecordType.Building } r ? BuildingBuildData.From(r) : null;

    /// <summary>
    /// The world map's services: the towns, their factions and the towns a map item reveals.
    /// </summary>
    void ConnectWorldMap(PlayerInterface ui)
    {
        ui.WorldMap.MapTowns = host.BuildingSync.ShownTowns;
        ui.WorldMap.MapRoads = () => host.PopData?.Roads ?? host.Nav?.Walkability.Roads;
        ui.WorldMap.MapWeather = () => host.ActiveWeather?.World;
        ui.WorldMap.MapFactionOf = MapFactionOf;
        ui.WorldMap.MapFactionId = MapFactionIdOf;
        ui.WorldMap.ApplyFilters(host.Config.MapFilters);
        ui.WorldMap.FiltersChanged = KeepMapFilters;
        ui.WorldMap.MapItemTowns = record =>
        {
            if (host.PopData is not { } d || d.Db.Find(record) is not { Type: FcsRecordType.MapItem } map)
                return null;

            var snapshot = host.Session.CurrentSnapshot;
            if (MapItems.ReadAgain(snapshot.Rules.LearnInPlace, snapshot.Viewer.MapsRead, map.StringId)) return [];

            var revealed = MapItems.Reveals(d, map, snapshot.Towns, snapshot.Rules.Seed);
            return [.. revealed.Select(i => ShownText.Record(d.Sites[i].Town.Id, d.Sites[i].Town.Name))];
        };
        ui.WorldMap.IsResearch = record => host.PopData?.Db.Find(record) is { Type: FcsRecordType.Research };
    }

    /// <summary>
    /// Writes the world map's filter checkboxes to the config at once, so a closed window or crash keeps them.
    /// </summary>
    void KeepMapFilters(MapFilterSettings filters)
    {
        host.Config.MapFilters = filters.Copy();
        host.Config.Save();
    }

    /// <summary>
    /// The string id of faction <paramref name="faction"/> (clans included, on both a host and a replica), or null when unknown.
    /// </summary>
    string? MapFactionIdOf(int faction)
    {
        var directory = host.Session.CurrentSnapshot.FactionDirectory;
        if ((uint)faction < (uint)directory.Count && directory[faction].Id is { Length: > 0 } id) return id;

        return host.PopData is { } d && d.Relations.Knows(faction) ? d.FactionRecord(faction).Id : null;
    }

    /// <summary>
    /// A town's faction on the map, with the player's standing towards it (clans included, on both a host and a replica).
    /// </summary>
    MapFaction? MapFactionOf(string? id)
    {
        if (string.IsNullOrEmpty(id) || MapFactionIndex(id) is not { } found) return null;

        var (town, notReal) = found;
        string name = host.Player.ShownFactionName(town) ?? "";
        if (Viewer.Faction is not (>= 0 and var mine))
            return new MapFaction(name, 0, MapStanding.Neutral, notReal);

        var shown = host.Player.StandingTo(town);
        float relation = shown.Value;
        var standing = town == mine ? MapStanding.Player
            : shown.Ally ? MapStanding.Ally
            : shown.Hostile ? MapStanding.Enemy
            : MapStanding.Neutral;
        return new MapFaction(name, relation, standing, notReal);
    }

    /// <summary>
    /// The index of the faction with string id <paramref name="id"/> and whether it is not real: from the population data, else from the
    /// snapshot's faction directory past the data's own factions (a replica's data does not know the clans founded on the server); null when
    /// unknown.
    /// </summary>
    (int Index, bool NotReal)? MapFactionIndex(string id)
    {
        var d = host.PopData;
        if (d is not null && d.FactionIndex(id) is >= 0 and var known) return (known, d.FactionRecord(known).NotReal);

        var directory = host.Session.CurrentSnapshot.FactionDirectory;
        int start = d is not null ? Math.Min(d.Factions.Count, directory.Count) : 0;
        for (int i = start; i < directory.Count; i++)
        {
            if (directory[i].Id == id) return (i, directory[i].NotReal);
        }

        return null;
    }

    /// <summary>
    /// The item services: armour, names, prices and the rest the interface asks of the data.
    /// </summary>
    void ConnectItems(PlayerInterface ui)
    {
        ui.ArmourOf = record => host.PopData?.Combat.Armour(record);
        ui.RecordName = id => host.PopData?.Db.Find(id)?.ShownName();
        ui.PopulationOf = () => host.PopData;
        ui.PricesOf = PriceLookup();
        ui.GroundItemPicks.ArtifactOf = id => host.PopData?.Db.Find(id)?.GetBool("artifact") == true;

        // Kept per item with the shown text revision it was made at, since the race names in it are shown text.
        var specialFoodRaces = new ConcurrentDictionary<string, (int Revision, string Text)>(StringComparer.Ordinal);
        ui.TooltipRuntime.ItemRecordOf = id => host.PopData?.Db.Find(id);
        ui.TooltipRuntime.RecordModsLine = record =>
            ui.ShowModInformation && host.PopData?.Db is { } db ? RecordModsText.Of(db, record) : "";
        ui.TooltipRuntime.SpecialFoodRaces = id =>
        {
            if (host.PopData is not { } d) return "";
            int revision = ShownText.Revision;
            if (specialFoodRaces.TryGetValue(id, out var known) && known.Revision == revision) return known.Text;
            string text = SpecialFood.EatenBy(d.Db, id);
            specialFoodRaces[id] = (revision, text);
            return text;
        };
        ui.TooltipRuntime.CombatOf = () => host.PopData?.Combat;
        ui.TooltipRuntime.RangedDamageMultiplier = () => host.Session.CurrentSnapshot.Rules.Body?.GlobalDamageMultiplier ?? 1;
    }

    /// <summary>
    /// The tooltips' prices of an item: gear by its own price rules, anything else at a shelf with no trader. The price constants and the shelf are
    /// made on first use.
    /// </summary>
    Func<TooltipRuntime.ItemTip, (int Value, int Sell, int? Average)?> PriceLookup()
    {
        PriceConstants? priceConstants = null;
        Market? shelf = null;
        return tip =>
        {
            if (host.PopData is not { } d || d.Db.Find(tip.Record) is not { } r) return null;

            if (r.Type is FcsRecordType.Armour or FcsRecordType.Weapon or FcsRecordType.Crossbow)
            {
                priceConstants ??= PriceConstants.FromDatabase(d.Db);
                return Market.GearPrices(d.Db, priceConstants, tip.Record, tip.Level, tip.Company) is { } gear
                    ? (gear.Value, gear.Sell, null) : null;
            }

            // No trader, so no town or culture factor (the seed only rolls those).
            var market = shelf ??= new Market(d, 0);
            var item = ShelfItem(d.Db, r.Type, tip);
            var none = Trader.None;
            return (market.UnitPrice(item, false, none, -1), market.UnitPrice(item, true, none, -1), market.AveragePrice(item));
        };
    }

    /// <summary>
    /// The item a tooltip shows, as a shelf would hold it. StolenFrom is set only when the item is stolen for its holder; holder -1 keeps that.
    /// </summary>
    static ItemInstance ShelfItem(GameDatabase db, FcsRecordType type, TooltipRuntime.ItemTip tip) => new()
    {
        Record = tip.Record,
        Type = db.Find(tip.Company) is { Type: FcsRecordType.Research } ? FcsRecordType.Blueprint : type,
        Quality = tip.Quality,
        CompanyId = tip.Company,
        Level = tip.Level,
        Charges = tip.Charges,
        MaxCharges = tip.MaxCharges,
        Quantity = tip.Quantity,
        StolenFrom = tip.StolenFrom,
    };
}
