using System.Diagnostics;
using System.Globalization;
using Meitou.Data.Save;
using Meitou.Data.Ui;
using Meitou.Game.Host.Replica;
using Meitou.Game.Title;
using Meitou.Game.Ui;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The host's menu in play (docs/replication.md "Host and join"), for the connection that proved the host token: the connected players with their ping
/// and a Kick, the players' mode, the server's saves, Save (under a name or as the quicksave) and Load. Every button is a host request the server
/// carries out only for the host's connection (<see cref="HostRequestKind"/>); the lists are the host's queries, asked while the window is open.
/// The Faithful UI shows it in the original's widgets (<see cref="MultiplayerLayouts.HostMenu"/>); the Meitou UI draws the same state and actions
/// itself (<see cref="MeitouHostMenuWindow"/>).
/// </summary>
sealed class HostMenuWindow(PlayerInterface player)
{
    #region State

    /// <summary>
    /// How often the players are asked while the window is open, and the saves.
    /// </summary>
    static readonly TimeSpan PlayersEvery = TimeSpan.FromSeconds(1), SavesEvery = TimeSpan.FromSeconds(3);

    /// <summary>
    /// The save name box's widget name.
    /// </summary>
    internal const string SaveNameBox = "SaveNameEdit";

    /// <summary>
    /// The clock when the players and the saves were last asked.
    /// </summary>
    long _playersAt, _savesAt;

    /// <summary>
    /// The player selected in the list (its identity), or empty.
    /// </summary>
    string _player = "";

    /// <summary>
    /// The save selected in the list (its name), or empty.
    /// </summary>
    string _save = "";

    /// <summary>
    /// The line under the buttons: the last answer of the server.
    /// </summary>
    string _status = "";

    /// <summary>
    /// Whether <see cref="_status"/> is an error.
    /// </summary>
    bool _statusError;

    /// <summary>
    /// The faction recovery: the unclaimed factions and the one chosen.
    /// </summary>
    internal FactionRecovery Recovery { get; } = new(player);

    /// <summary>
    /// The serial of the last host reply shown.
    /// </summary>
    int _shownReply;

    /// <summary>
    /// The connection to the server this game plays on; null when it plays no server's world.
    /// </summary>
    public ReplicaConnection? Connection { get; set; }

    /// <summary>
    /// Whether this game is the host of its server (the menu is only offered then).
    /// </summary>
    public bool IsHost => Connection is { IsHost: true };

    /// <summary>
    /// Whether the window is open.
    /// </summary>
    public bool IsOpen => player.FaithfulScreens.IsOpen(MultiplayerLayouts.HostScreen);

    /// <summary>
    /// The connected players as the server last answered (none before).
    /// </summary>
    internal IReadOnlyList<HostPlayer> Players => Connection?.HostPlayers ?? [];

    /// <summary>
    /// The player selected (in the list, or the Meitou menu's faction recovery); null when none or gone.
    /// </summary>
    internal HostPlayer? SelectedPlayer => Players.FirstOrDefault(p => p.PlayerId == _player);

    /// <summary>
    /// The server's saves as it last answered, the newest first.
    /// </summary>
    internal IReadOnlyList<HostSave> Saves => [.. (Connection?.HostSaves ?? []).OrderByDescending(s => s.SavedUtcTicks)];

    /// <summary>
    /// The save selected (its name), or empty.
    /// </summary>
    internal string SelectedSave => _save;

    /// <summary>
    /// The players' mode the shown world plays.
    /// </summary>
    internal PlayerMode Mode => player.Session.CurrentSnapshot.Viewer.Mode;

    /// <summary>
    /// The last answer of the server and whether it is an error.
    /// </summary>
    internal (string Text, bool Error) Status => (_status, _statusError);

    /// <summary>
    /// The text of the save name box.
    /// </summary>
    internal string SaveName
    {
        get => player.FaithfulScreens.GetText(MultiplayerLayouts.HostScreen, SaveNameBox);
        set => player.FaithfulScreens.SetText(MultiplayerLayouts.HostScreen, SaveNameBox, value);
    }

    #endregion

    #region Open and close

    /// <summary>
    /// Opens the window with the lists asked at once.
    /// </summary>
    public void Open()
    {
        if (!IsHost) return;

        (_playersAt, _savesAt) = (0, 0);
        (_player, _save, _status) = ("", "", "");
        _shownReply = Connection!.LastHostReply?.Serial ?? 0;
        player.FaithfulScreens.Open(MultiplayerLayouts.HostScreen);
        player.UpdateMenuPause();
    }

    /// <summary>
    /// Closes the window.
    /// </summary>
    internal void Close()
    {
        player.FaithfulScreens.Close(MultiplayerLayouts.HostScreen);
        player.UpdateMenuPause();
    }

    #endregion

    #region Bindings

    /// <summary>
    /// The window's captions, lists and buttons for this frame; also asks the server for the lists while it is open.
    /// </summary>
    public void Bind(UiBindings b)
    {
        Step();
        b.Text["lbTitle"] = FrontendScreens.UpperCaption("Host menu");
        b.Text["lbPlayers"] = Loc.Tr("Players");
        b.Text["lbMode"] = Loc.Tr("Mode");
        b.Text["lbSaves"] = Loc.Tr("Saves");
        b.Text["lbSaveName"] = Loc.Tr("Save name");
        BindPlayers(b);
        BindMode(b);
        BindSaves(b);
        BindButtons(b);
        BindRecovery(b);
        b.Text["StatusText"] = _status;
        if (_statusError) b.Properties["StatusText"] = new Dictionary<string, string> { ["TextColour"] = PlayerInterface.BadColour };
    }

    /// <summary>
    /// The players' list: name (the host marked), faction and ping.
    /// </summary>
    void BindPlayers(UiBindings b)
    {
        float scale = player.UiScale;
        b.Columns["PlayersList"] =
        [
            new(Loc.Tr("Player"), 160 * scale, MyGuiResizingPolicy.Fill), new(Loc.Tr("Faction"), 150 * scale), new(Loc.Tr("Ping"), 70 * scale),
        ];
        var players = Connection?.HostPlayers ?? [];
        b.Lists["PlayersList"] = [.. players.Select(PlayerRow)];
        b.SelectedItems["PlayersList"] = players.ToList().FindIndex(p => p.PlayerId == _player);
    }

    /// <summary>
    /// The row of <paramref name="p"/>, keyed by its identity: its name (the host's marked, a player who left greyed), faction and ping.
    /// </summary>
    static UiListItem PlayerRow(HostPlayer p)
    {
        string name = ShownName(p);
        string ping = !p.Connected ? Loc.Tr("away") : p.PingMs < 0 ? "-" : Loc.Tr("{1} ms", p.PingMs);
        return new(p.PlayerId, name, [name, p.Faction, ping], null, p.Connected ? null : "0.6 0.6 0.6");
    }

    /// <summary>
    /// The mode buttons, the current mode down.
    /// </summary>
    void BindMode(UiBindings b)
    {
        b.Text["ModeCoop"] = FrontendScreens.UpperCaption("Co-op");
        b.Text["ModeClans"] = FrontendScreens.UpperCaption("Clans");
        var mode = player.Session.CurrentSnapshot.Viewer.Mode;
        foreach (string name in new[] { "ModeCoop", "ModeClans" })
        {
            b.Disabled.Remove(name);
            b.Actions[name] = name;
            bool on = name == "ModeClans" ? mode == PlayerMode.FreeClans : mode == PlayerMode.SharedCoop;
            b.Properties[name] = new Dictionary<string, string> { ["StateSelected"] = on ? "true" : "false" };
        }
    }

    /// <summary>
    /// The saves' list: name and date.
    /// </summary>
    void BindSaves(UiBindings b)
    {
        float scale = player.UiScale;
        b.Columns["SavesList"] = [new(Loc.Tr("Name"), 170 * scale, MyGuiResizingPolicy.Fill), new(Loc.Tr("Date"), 180 * scale)];
        b.Sorts["SavesList"] = (1, false);
        var saves = Connection?.HostSaves ?? [];
        b.Lists["SavesList"] =
        [
            .. saves.Select(s => new UiListItem(s.Name, s.Name, [s.Name, Date(s)], [s.Name.ToLowerInvariant(), s.SavedUtcTicks.ToString("D20", CultureInfo.InvariantCulture)])),
        ];
        b.SelectedItems["SavesList"] = saves.ToList().FindIndex(s => s.Name == _save);
    }

    /// <summary>
    /// The date a save shows.
    /// </summary>
    static string Date(HostSave save) => new DateTime(save.SavedUtcTicks, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// The buttons: Kick with a connected player selected, Allow with a player selected, Load with a save selected, Save with a name, Quick save and
    /// Close.
    /// </summary>
    void BindButtons(UiBindings b)
    {
        b.Text["KickButton"] = FrontendScreens.UpperCaption("Kick");
        b.Text["AllowButton"] = FrontendScreens.UpperCaption("Allow");
        b.Text["SaveButton"] = FrontendScreens.UpperCaption("Save");
        b.Text["QuickSaveButton"] = FrontendScreens.UpperCaption("Quick save");
        b.Text["LoadButton"] = FrontendScreens.UpperCaption("Load");
        b.Text["CancelButton"] = FrontendScreens.UpperCaption("Close");
        var kickable = SelectedPlayer;
        string[] live = ["QuickSaveButton", "CancelButton", "SaveButton"];
        foreach (string name in kickable is { Connected: true, IsHost: false } ? [.. live, "KickButton"] : live) Enable(b, name);

        if (kickable is { IsHost: false }) Enable(b, "AllowButton");
        if (_save.Length > 0) Enable(b, "LoadButton");
        b.Text["KickText"] = kickable is null ? "" : kickable.Name;
    }

    /// <summary>
    /// The faction recovery's row: the unclaimed faction chosen and Give for the player selected; hidden while no faction is unclaimed.
    /// </summary>
    void BindRecovery(UiBindings b)
    {
        string[] row = ["lbGive", "GivePrev", "GiveName", "GiveNext", "GiveButton"];
        if (Recovery.Chosen is null)
        {
            foreach (string name in row) b.Hidden.Add(name);
            return;
        }

        b.Text["lbGive"] = Loc.Tr("Give a faction");
        (b.Text["GivePrev"], b.Text["GiveName"], b.Text["GiveNext"]) = ("<", Recovery.ChosenName, ">");
        b.Text["GiveButton"] = FrontendScreens.UpperCaption("Give");
        Enable(b, "GivePrev");
        Enable(b, "GiveNext");
        if (SelectedPlayer is { IsHost: false }) Enable(b, "GiveButton");
    }

    /// <summary>
    /// How the host's menus name <paramref name="p"/>: the name it joined with, the host's marked.
    /// </summary>
    internal static string ShownName(HostPlayer p) => p.IsHost ? Loc.Tr("{1} (host)", p.Name) : p.Name;

    /// <summary>
    /// Makes button <paramref name="name"/> live.
    /// </summary>
    static void Enable(UiBindings b, string name)
    {
        b.Disabled.Remove(name);
        b.Actions[name] = name;
    }

    #endregion

    #region Server

    /// <summary>
    /// Once a frame while the window is open (whichever UI draws it): asks for the lists and shows the server's last answer.
    /// </summary>
    internal void Step()
    {
        Ask();
        ShowReply();
    }

    /// <summary>
    /// Asks the server for the players and the saves, as often as the window needs them.
    /// </summary>
    void Ask()
    {
        if (Connection is not { IsHost: true } connection) return;

        if (Stopwatch.GetElapsedTime(_playersAt) >= PlayersEvery || _playersAt == 0)
        {
            _playersAt = Stopwatch.GetTimestamp();
            connection.AskHostPlayers();
        }

        if (Stopwatch.GetElapsedTime(_savesAt) >= SavesEvery || _savesAt == 0)
        {
            _savesAt = Stopwatch.GetTimestamp();
            connection.AskHostSaves();
        }
    }

    /// <summary>
    /// Shows the server's answer to the last request, once.
    /// </summary>
    void ShowReply()
    {
        if (Connection?.LastHostReply is not { } reply || reply.Serial == _shownReply) return;

        _shownReply = reply.Serial;
        (_status, _statusError) = (Describe(reply), reply.Result != HostResult.Ok);
    }

    /// <summary>
    /// What the server's <paramref name="reply"/> means for the host.
    /// </summary>
    static string Describe(HostReply reply) => reply.Result switch
    {
        HostResult.Ok => reply.Kind switch
        {
            HostRequestKind.Save => Loc.Tr("Saving the game."),
            HostRequestKind.Load => Loc.Tr("Loading the save: the players join the loaded world."),
            HostRequestKind.SetMode => Loc.Tr("The players' mode is set."),
            HostRequestKind.Allow => Loc.Tr("The player is on the allowlist."),
            HostRequestKind.GiveFaction => Loc.Tr("The faction was given."),
            _ => Loc.Tr("The player was kicked."),
        },
        HostResult.NoAllowlist => Loc.Tr("The server's allowlist could not be written."),
        HostResult.NotHost => Loc.Tr("Only the server's host can do this."),
        HostResult.BadText => Loc.Tr("That name cannot be used."),
        HostResult.NoSuchSave => Loc.Tr("There is no such save."),
        HostResult.Busy => Loc.Tr("The server is busy saving or loading."),
        _ => Loc.Tr("That player is not connected."),
    };

    #endregion

    #region Actions

    /// <summary>
    /// An event of the window: a row picked, a button, or the save name typed.
    /// </summary>
    public void Action(MyGuiEvent e)
    {
        if (e.Action != "text") player.InterfaceSounds.Sound("General_Click");

        switch (e.Widget)
        {
            case "CancelButton": Close(); break;
            case "PlayersList" when e.Action == "select": _player = e.Text; break;
            case "SavesList" when e.Action == "select": PickSave(e.Text); break;
            case "KickButton": Kick(_player); break;
            case "AllowButton": AllowSelected(); break;
            case "GivePrev" or "GiveNext": Recovery.Step(e.Widget == "GiveNext" ? 1 : -1); break;
            case "GiveButton": GiveSelected(); break;
            case "ModeCoop" or "ModeClans": SetMode(e.Widget == "ModeClans" ? PlayerMode.FreeClans : PlayerMode.SharedCoop); break;
            case "QuickSaveButton": QuickSave(); break;
            case "SaveButton": SaveAs(); break;
            case "LoadButton": ConfirmLoad(); break;
        }
    }

    /// <summary>
    /// Kicks the player whose identity is <paramref name="playerId"/>.
    /// </summary>
    internal void Kick(string playerId) => Request(HostRequestKind.Kick, playerId);

    /// <summary>
    /// Allow for the player selected in the list.
    /// </summary>
    void AllowSelected()
    {
        if (SelectedPlayer is { } selected) ConfirmAllow(selected);
    }

    /// <summary>
    /// Give for the player selected in the list.
    /// </summary>
    void GiveSelected()
    {
        if (SelectedPlayer is { IsHost: false } selected) ConfirmGive(selected);
    }

    /// <summary>
    /// Selects the player <paramref name="delta"/> places on among the connected ones who are not the host, round the list (the Meitou menu's
    /// recovery: a lost key's seat stays, away, beside its player's new one).
    /// </summary>
    internal void StepPlayer(int delta)
    {
        var others = Players.Where(p => p is { IsHost: false, Connected: true }).ToList();
        if (others.Count == 0) return;

        int at = others.FindIndex(p => p.PlayerId == _player);
        _player = others[at < 0 ? 0 : (at + delta + others.Count) % others.Count].PlayerId;
    }

    /// <summary>
    /// Gives the faction chosen in the recovery to <paramref name="p"/>, asked first: they play it from then on.
    /// </summary>
    internal void ConfirmGive(HostPlayer p)
    {
        if (Recovery.Chosen is not { } faction) return;

        string text = Loc.Tr("Give {1} to {2}? They play it from now on; the faction they play now keeps its characters.", Recovery.ChosenName, p.Name);
        player.Confirm("Give", text, () => Request(HostRequestKind.GiveFaction, p.PlayerId + "\n" + faction.Id));
    }

    /// <summary>
    /// Puts <paramref name="p"/> on the server's allowlist, asked first: the first one made keeps out everyone not on it.
    /// </summary>
    internal void ConfirmAllow(HostPlayer p) =>
        player.Confirm("Allow", Loc.Tr("Add {1} to the allowlist? While the server has one, only the players on it can join.", p.Name),
            () => Request(HostRequestKind.Allow, p.PlayerId));

    /// <summary>
    /// Kick, asked first: a kicked player cannot come back for a while.
    /// </summary>
    internal void ConfirmKick(HostPlayer p) =>
        player.Confirm("Kick", Loc.Tr("Kick {1}? They cannot rejoin for 10 minutes.", p.Name), () => Kick(p.PlayerId));

    /// <summary>
    /// Sets the players' mode.
    /// </summary>
    internal void SetMode(PlayerMode mode) => Request(HostRequestKind.SetMode, mode == PlayerMode.FreeClans ? "clans" : "coop");

    /// <summary>
    /// Saves the game as the quicksave.
    /// </summary>
    internal void QuickSave() => Request(HostRequestKind.Save, "");

    /// <summary>
    /// A save picked: its name goes into the name box, ready to overwrite.
    /// </summary>
    internal void PickSave(string name)
    {
        _save = name;
        SaveName = name;
    }

    /// <summary>
    /// Save: the name box's text names the save; an unusable name is refused here.
    /// </summary>
    internal void SaveAs()
    {
        string name = SaveName.Trim();
        try
        {
            SaveCatalog.SlotFolder(Simulation.Saving.QuickSave.DefaultRoot, name);
        }
        catch (ArgumentException)
        {
            (_status, _statusError) = (Loc.Tr("That name cannot be used."), true);
            return;
        }

        Request(HostRequestKind.Save, name);
    }

    /// <summary>
    /// Load: asks first, since the server's world is replaced for every player.
    /// </summary>
    internal void ConfirmLoad()
    {
        string name = _save;
        player.Confirm("LOAD GAME", "Load this save for every player? Unsaved progress will be lost.", () => Request(HostRequestKind.Load, name));
    }

    /// <summary>
    /// Sends a host request; the answer comes back as the status.
    /// </summary>
    void Request(HostRequestKind kind, string text)
    {
        if (Connection?.SendHostRequest(kind, text) == true) return;

        (_status, _statusError) = (Loc.Tr("The request could not be sent."), true);
    }

    #endregion
}
