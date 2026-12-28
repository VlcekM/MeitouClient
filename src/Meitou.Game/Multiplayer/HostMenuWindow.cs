using System.Diagnostics;
using System.Globalization;
using Meitou.Data.Save;
using Meitou.Data.Ui;
using Meitou.Game.Host.Replica;
using Meitou.Game.Title;
using Meitou.Game.Ui;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Saving;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The host's menu in play (docs/replication.md "Host and join"), for the connection that proved the host token: the players' mode, the server's saves,
/// Save (under a name or as the quicksave), Load, and Players (the players window, <see cref="PlayersWindow"/>). Every button is a host request the
/// server carries out only for the host's connection (<see cref="HostRequestKind"/>); the saves are the host's query, asked while the window is open.
/// The Faithful UI shows it in the original's widgets (<see cref="MultiplayerLayouts.HostMenu"/>); the Meitou UI draws the same state and actions
/// itself (<see cref="MeitouHostMenuWindow"/>).
/// </summary>
sealed class HostMenuWindow(PlayerInterface player)
{
    #region State

    /// <summary>
    /// How often the saves are asked while the window is open.
    /// </summary>
    static readonly TimeSpan SavesEvery = TimeSpan.FromSeconds(3);

    /// <summary>
    /// The save name box's widget name.
    /// </summary>
    internal const string SaveNameBox = "SaveNameEdit";

    /// <summary>
    /// The import options shown in both UIs, in order: Faithful button widget, flag bit, English title and English description.
    /// </summary>
    internal static readonly (string Widget, ImportOptions Flag, string Title, string Description)[] ImportOptionItems =
    [
        ("ImportResetButton", ImportOptions.ResetPositions, Loc.Mark("Reset squad positions"),
            Loc.Mark("Moves every faction's squads to the reset point near The Hub. Helpful if squads are stuck or mods changed terrain.")),
        ("ImportBuildingsButton", ImportOptions.Buildings, Loc.Mark("Import Buildings"),
            Loc.Mark("Keeps built outposts, bought town houses, furniture, and stored items. Uncheck to wipe all player buildings.")),
        ("ImportResearchButton", ImportOptions.Research, Loc.Mark("Import Research"),
            Loc.Mark("Keeps all completed technologies, unlocked blueprints, and your active research queue.")),
        ("ImportDeadNpcsButton", ImportOptions.DeadNpcs, Loc.Mark("Import Dead NPCs"),
            Loc.Mark("Keeps unique NPC deaths and resulting town world-state overrides. Uncheck to revive unique NPCs and reset towns.")),
        ("ImportRelationsButton", ImportOptions.Relations, Loc.Mark("Import Relations"),
            Loc.Mark("Keeps faction standings and bounties. Uncheck to reset all faction relations back to default.")),
    ];

    /// <summary>
    /// The warning shown inside the host import options view in both UIs (English; translated where shown).
    /// </summary>
    internal static readonly string ImportWarningText =
        Loc.Mark("Starts a fresh world for every player, keeping all player factions and the selected data. Unsaved progress will be lost.");

    /// <summary>
    /// The clock when the saves were last asked.
    /// </summary>
    long _savesAt;

    /// <summary>
    /// The save selected in the list (its name), or empty.
    /// </summary>
    string _save = "";

    /// <summary>
    /// Whether the import options view is currently open for <see cref="_save"/>.
    /// </summary>
    bool _importOpen;

    /// <summary>
    /// The carry-over flags chosen in the import options view.
    /// </summary>
    ImportOptions _importOptions = ImportOptions.Default;

    /// <summary>
    /// The last reply before the host pressed quicksave. Null when no shortcut is waiting for its answer.
    /// </summary>
    int? _quickSaveAfter;

    /// <summary>
    /// The line under the buttons.
    /// </summary>
    internal HostRequestStatus Status { get; } = new();

    /// <summary>
    /// The connection to the server this game plays on; null when it plays no server's world.
    /// </summary>
    public ReplicaConnection? Connection
    {
        get;
        set
        {
            if (field != value) _quickSaveAfter = null;
            field = value;
        }
    }

    /// <summary>
    /// Whether this game is the host of its server (the menu is only offered then).
    /// </summary>
    public bool IsHost => Connection is { IsHost: true };

    /// <summary>
    /// Whether the game menu offers its server button (<see cref="MultiplayerLayouts.MenuButton"/>): to every connected player.
    /// </summary>
    public bool Offered => Connection is not null;

    /// <summary>
    /// The English caption of the game menu's server button (translated where shown): the host menu's, or the players window's for everyone else.
    /// </summary>
    internal string MenuCaption => IsHost ? "Host menu" : "Players";

    /// <summary>
    /// Whether the window is open.
    /// </summary>
    public bool IsOpen => player.FaithfulScreens.IsOpen(MultiplayerLayouts.HostScreen);

    /// <summary>
    /// The server's saves as it last answered, the newest first.
    /// </summary>
    internal IReadOnlyList<HostSave> Saves => [.. (Connection?.HostSaves ?? []).OrderByDescending(s => s.SavedUtcTicks)];

    /// <summary>
    /// The save selected (its name), or empty.
    /// </summary>
    internal string SelectedSave => _save;

    /// <summary>
    /// Whether the import options view is currently open.
    /// </summary>
    internal bool ImportOpen => _importOpen;

    /// <summary>
    /// Whether import option <paramref name="flag"/> is currently enabled.
    /// </summary>
    internal bool HasImportOption(ImportOptions flag) => (_importOptions & flag) != 0;

    /// <summary>
    /// The players' mode the shown world plays.
    /// </summary>
    internal PlayerMode Mode => player.Session.CurrentSnapshot.Viewer.Mode;

    /// <summary>
    /// Why the Co-op choice is off in a clans world (English; translated where shown).
    /// </summary>
    internal static readonly string ClansStayText = Loc.Mark("A clans game cannot go back to co-op.");

    /// <summary>
    /// Whether the mode switch offers <paramref name="mode"/>: the mode played, or one the world may change to (<see cref="PlayerModes.MayBecome"/>).
    /// </summary>
    internal bool MayChoose(PlayerMode mode) => Mode.MayBecome(mode);

    /// <summary>
    /// Whether the shown world plays with mutual war (docs/simulation.md "Mutual war").
    /// </summary>
    internal bool MutualWar => player.Session.CurrentSnapshot.Rules.MutualWar;

    /// <summary>
    /// Whether the mutual war switch is live: only between clans (<see cref="ServerRules"/>).
    /// </summary>
    internal bool MutualWarOffered => Mode == PlayerMode.FreeClans;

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

        _savesAt = 0;
        _save = "";
        _importOpen = false;
        _importOptions = ImportOptions.Default;
        Status.Reset(Connection);
        player.FaithfulScreens.Open(MultiplayerLayouts.HostScreen);
        player.UpdateMenuPause();
    }

    /// <summary>
    /// The game menu's server button: the host menu for the host, the players window for everyone else.
    /// </summary>
    public void OpenForRole()
    {
        if (IsHost) Open();
        else player.Players.Open();
    }

    /// <summary>
    /// Closes the window.
    /// </summary>
    internal void Close()
    {
        _importOpen = false;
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
        b.Text["lbTitle"] = FrontendScreens.UpperCaption(_importOpen ? "Import game" : "Host menu");
        if (_importOpen)
        {
            Hide(b, MultiplayerLayouts.HostMainPage);
            BindImport(b);
        }
        else
        {
            Hide(b, MultiplayerLayouts.HostImportPage);
            b.Text["lbMode"] = Loc.Tr("Mode");
            b.Text["lbSaves"] = Loc.Tr("Saves");
            b.Text["lbSaveName"] = Loc.Tr("Save name");
            BindMode(b);
            BindSaves(b);
            BindButtons(b);
        }

        var (text, error) = Status.Shown;
        b.Text["StatusText"] = text;
        if (error) b.Properties["StatusText"] = new Dictionary<string, string> { ["TextColour"] = PlayerInterface.BadColour };
    }

    /// <summary>
    /// Hides the widgets <paramref name="names"/>.
    /// </summary>
    static void Hide(UiBindings b, string[] names)
    {
        foreach (string name in names) b.Hidden.Add(name);
    }

    /// <summary>
    /// The import options page in the Faithful UI: the selected save, the five toggle buttons, warning text, Import and Cancel.
    /// </summary>
    void BindImport(UiBindings b)
    {
        b.Text["lbImportSave"] = Loc.Tr("Save: {1}", _save);
        b.Text["lbImportWarning"] = Loc.Tr(ImportWarningText);
        b.Text["ConfirmImportButton"] = FrontendScreens.UpperCaption("Import");
        b.Text["BackImportButton"] = FrontendScreens.UpperCaption("Cancel");
        Enable(b, "ConfirmImportButton");
        Enable(b, "BackImportButton");
        foreach (var (widget, flag, title, _) in ImportOptionItems)
        {
            b.Text[widget] = Loc.Tr(title);
            Enable(b, widget);
            b.Properties[widget] = new Dictionary<string, string> { ["StateSelected"] = HasImportOption(flag) ? "true" : "false" };
        }
    }

    /// <summary>
    /// The mode buttons, the current mode down.
    /// </summary>
    void BindMode(UiBindings b)
    {
        b.Text["ModeCoop"] = FrontendScreens.UpperCaption("Co-op");
        b.Text["ModeClans"] = FrontendScreens.UpperCaption("Clans");
        foreach (var (name, mode) in new[] { ("ModeCoop", PlayerMode.SharedCoop), ("ModeClans", PlayerMode.FreeClans) })
        {
            if (MayChoose(mode)) Enable(b, name);
            b.Properties[name] = new Dictionary<string, string> { ["StateSelected"] = Mode == mode ? "true" : "false" };
        }

        // Mutual war is between clans: hide its switch in co-op.
        if (MutualWarOffered)
        {
            b.Text["MutualWarButton"] = FrontendScreens.UpperCaption("Mutual war");
            Enable(b, "MutualWarButton");
            b.Properties["MutualWarButton"] = new Dictionary<string, string> { ["StateSelected"] = MutualWar ? "true" : "false" };
        }
        else
        {
            b.Hidden.Add("MutualWarButton");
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
    /// The buttons: Load and Import with a save selected, Save, Quick save, Players and Close.
    /// </summary>
    void BindButtons(UiBindings b)
    {
        b.Text["SaveButton"] = FrontendScreens.UpperCaption("Save");
        b.Text["QuickSaveButton"] = FrontendScreens.UpperCaption("Quick save");
        b.Text["LoadButton"] = FrontendScreens.UpperCaption("Load");
        b.Text["ImportButton"] = FrontendScreens.UpperCaption("Import");
        b.Text["PlayersButton"] = FrontendScreens.UpperCaption("Players");
        b.Text["CancelButton"] = FrontendScreens.UpperCaption("Close");
        foreach (string name in new[] { "QuickSaveButton", "CancelButton", "SaveButton", "PlayersButton" }) Enable(b, name);

        if (_save.Length == 0) return;

        Enable(b, "LoadButton");
        Enable(b, "ImportButton");
    }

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
    /// Once a frame while the window is open (whichever UI draws it): asks for the saves and shows the server's last answer.
    /// </summary>
    internal void Step()
    {
        Ask();
        Status.Take(Connection, Describe);
    }

    /// <summary>
    /// Asks the server for the saves, once every <see cref="SavesEvery"/>.
    /// </summary>
    void Ask()
    {
        if (Connection is not { IsHost: true } connection || (_savesAt != 0 && Stopwatch.GetElapsedTime(_savesAt) < SavesEvery)) return;

        _savesAt = Stopwatch.GetTimestamp();
        connection.AskHostSaves();
    }

    /// <summary>
    /// What the server's <paramref name="reply"/> means for the host.
    /// </summary>
    static string Describe(HostReply reply) => reply.Result switch
    {
        HostResult.Ok => reply.Kind switch
        {
            HostRequestKind.Save => Loc.Tr("Saved"),
            HostRequestKind.Load => Loc.Tr("Loading the save: the players join the loaded world."),
            HostRequestKind.Import => Loc.Tr("Importing the save: the players join the imported world."),
            HostRequestKind.SetMutualWar => Loc.Tr("Mutual war is set."),
            _ => Loc.Tr("The players' mode is set."),
        },
        HostResult.Failed => Loc.Tr("The server could not save the game."),
        HostResult.NotHost => Loc.Tr("Only the server's host can do this."),
        HostResult.NoSuchSave => Loc.Tr("There is no such save."),
        HostResult.Busy => Loc.Tr("The server is busy saving or loading."),
        HostResult.Soon => Loc.Tr("The server is taking the request up."),
        HostResult.ModeKept => Loc.Tr(ClansStayText),
        _ => Loc.Tr("That name cannot be used."),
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
            case "SavesList" when e.Action == "select": PickSave(e.Text); break;
            case "PlayersButton": OpenPlayers(); break;
            case "ModeCoop" or "ModeClans": SetMode(e.Widget == "ModeClans" ? PlayerMode.FreeClans : PlayerMode.SharedCoop); break;
            case "MutualWarButton": SetMutualWar(!MutualWar); break;
            case "QuickSaveButton": QuickSave(); break;
            case "SaveButton": SaveAs(); break;
            case "LoadButton": ConfirmLoad(); break;
            case "ImportButton": OpenImport(); break;
            case "BackImportButton": CloseImport(); break;
            case "ConfirmImportButton": ConfirmImport(); break;
            default:
                foreach (var (widget, flag, _, _) in ImportOptionItems)
                {
                    if (e.Widget == widget) ToggleImportOption(flag);
                }
                break;
        }
    }

    /// <summary>
    /// Players: the players window in place of this one.
    /// </summary>
    internal void OpenPlayers()
    {
        Close();
        player.Players.Open();
    }

    /// <summary>
    /// Sets the players' mode.
    /// </summary>
    internal void SetMode(PlayerMode mode) => Request(HostRequestKind.SetMode, mode.OptionName());

    /// <summary>
    /// Turns mutual war on or off.
    /// </summary>
    internal void SetMutualWar(bool on) => Request(HostRequestKind.SetMutualWar, on ? "on" : "off");

    /// <summary>
    /// Saves the game as the quicksave.
    /// </summary>
    internal void QuickSave() => Request(HostRequestKind.Save, "");

    /// <summary>
    /// Gives the host the menu's save feedback during play. The server answers a host save when the write finishes or it refuses the request.
    /// </summary>
    internal void StepQuickSave(bool pressed)
    {
        if (Connection is not { IsHost: true } connection) return;

        var reply = connection.LastSaveReply;
        if (_quickSaveAfter is { } serial && reply is not null && reply.Serial != serial)
        {
            _quickSaveAfter = null;
            player.Notice(Describe(reply), reply.Result != HostResult.Ok);
        }

        if (!pressed || _quickSaveAfter is not null) return;

        QuickSave();
        var (text, error) = Status.Shown;
        if (!error) _quickSaveAfter = reply?.Serial ?? 0;

        player.Notice(text, error);
    }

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
            Status.Fail(Loc.Tr("That name cannot be used."));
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
    /// Opens the import options view for the selected save with the default carry-over flags.
    /// </summary>
    internal void OpenImport()
    {
        if (_save.Length == 0) return;

        _importOptions = ImportOptions.Default;
        _importOpen = true;
    }

    /// <summary>
    /// Closes the import options view without importing.
    /// </summary>
    internal void CloseImport() => _importOpen = false;

    /// <summary>
    /// Toggles import carry-over option <paramref name="flag"/>.
    /// </summary>
    internal void ToggleImportOption(ImportOptions flag) => _importOptions ^= flag;

    /// <summary>
    /// Sends the queued <see cref="HostRequestKind.Import"/> request for the selected save and chosen flags, closing the import options view.
    /// </summary>
    internal void ConfirmImport()
    {
        if (_save.Length == 0) return;

        string name = _save;
        var options = _importOptions;
        _importOpen = false;
        Request(HostRequestKind.Import, HubProtocol.ImportRequestText(name, options));
    }

    /// <summary>
    /// Sends a host request; the answer comes back as the status. A save is answered once written, so the line says it is saving until then.
    /// </summary>
    void Request(HostRequestKind kind, string text) =>
        Status.Request(Connection, kind, text, kind == HostRequestKind.Save ? Loc.Tr("Saving the game.") : null);

    #endregion
}
