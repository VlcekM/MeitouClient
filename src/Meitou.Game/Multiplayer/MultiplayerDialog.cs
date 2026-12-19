using System.Globalization;
using Meitou.Data.Save;
using Meitou.Data.Ui;
using Meitou.Game.Title;
using Meitou.Game.Ui;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The pages of the Multiplayer window.
/// </summary>
enum MultiplayerPage
{
    /// <summary>
    /// The game to host and the server's own boxes.
    /// </summary>
    Host,

    /// <summary>
    /// The hosted server's rules (<see cref="ServerRulesPage"/>); Host starts the game from here too.
    /// </summary>
    Rules,

    /// <summary>
    /// The public servers (<see cref="ServerBrowserPage"/>); Join joins the selected one.
    /// </summary>
    Servers,

    /// <summary>
    /// The server to join, by its address.
    /// </summary>
    Join,
}

/// <summary>
/// The Multiplayer window of the title (docs/replication.md "Host and join"): a Host page (a save or a new game, the port, how the players share the
/// world, the transport, whether it is listed publicly), a Server rules page (<see cref="ServerRulesPage"/>), a Servers page (the public server
/// list, <see cref="ServerBrowserPage"/>) and a Join page (an address, an invite or a recent server), and the player's name on all. Host
/// starts a server of this game's own executable (<see cref="HostLauncher"/>) and, once it listens, joins it in this game as its host; Join
/// connects in this game (<see cref="Joins"/>), a Steam lobby too.
/// The Faithful UI shows it in the original's own widgets (<see cref="MultiplayerLayouts.Dialog"/>); the Meitou UI draws the same state and actions
/// itself (<see cref="MeitouMultiplayerWindow"/>), its boxes' texts kept in the same screen.
/// </summary>
sealed class MultiplayerDialog(PlayerInterface player)
{
    #region State

    /// <summary>
    /// The id of the Host page's first row, which is a new game.
    /// </summary>
    internal const string NewGameRow = ":new-game";

    /// <summary>
    /// The edit boxes' widget names: the port, the admin password, the player's name, the address to join, the player limit, the character/squad
    /// caps and the hosted server's name.
    /// </summary>
    internal const string PortBox = "PortEdit", AdminPasswordBox = "AdminPasswordEdit", NameBox = "NameEdit", AddressBox = "AddressEdit",
        MaxPlayersBox = "MaxPlayersEdit", CharsPerPlayerBox = "CharsPerPlayerEdit", CoopFactionSizeBox = "CoopFactionSizeEdit",
        CoopSquadSizeBox = "CoopSquadSizeEdit", CoopMaxSquadsBox = "CoopMaxSquadsEdit", ServerNameBox = "ServerNameEdit";

    /// <summary>
    /// The Host page's switch that lists the server publicly.
    /// </summary>
    internal const string PublicButton = "PublicButton";

    /// <summary>
    /// The widgets only the Host page shows, and only the Join page shows.
    /// </summary>
    static readonly string[] HostWidgets =
    [
        "lbSaves", "HostSaves", "lbStart", "StartPrev", "StartName", "StartNext", "lbPort", PortBox, "lbMode", "ModeCoop", "ModeClans",
        "lbCharsPerPlayer", CharsPerPlayerBox, "lbCoopFactionSize", CoopFactionSizeBox, "lbCoopSquadSize", CoopSquadSizeBox,
        "lbCoopMaxSquads", CoopMaxSquadsBox, "lbTransport", "TransportButton", "lbAdminPassword", AdminPasswordBox, "lbMaxPlayers", MaxPlayersBox,
        PublicButton, "lbServerName", ServerNameBox,
    ], JoinWidgets = ["lbAddress", AddressBox, "lbAddressHint", "lbRecent", "RecentList"];

    /// <summary>
    /// The character/squad limit widgets shown only in Co-op mode, and only in Clans mode.
    /// </summary>
    static readonly string[] CoopCapWidgets =
    [
        "lbCoopFactionSize", CoopFactionSizeBox, "lbCoopSquadSize", CoopSquadSizeBox, "lbCoopMaxSquads", CoopMaxSquadsBox,
    ], ClansCapWidgets = ["lbCharsPerPlayer", CharsPerPlayerBox];

    /// <summary>
    /// The widgets of the start choice, shown while the Host page has the new game row selected.
    /// </summary>
    static readonly string[] StartWidgets = ["lbStart", "StartPrev", "StartName", "StartNext"];

    /// <summary>
    /// The tab buttons, by their page.
    /// </summary>
    static readonly (string Button, MultiplayerPage Page)[] Tabs =
    [
        ("HostTabButton", MultiplayerPage.Host), ("RulesTabButton", MultiplayerPage.Rules), ("ServersTabButton", MultiplayerPage.Servers),
        ("JoinTabButton", MultiplayerPage.Join),
    ];

    /// <summary>
    /// The page shown.
    /// </summary>
    MultiplayerPage _page = MultiplayerPage.Host;

    /// <summary>
    /// The Host page's selected row: <see cref="NewGameRow"/> or a save's folder.
    /// </summary>
    string _selection = NewGameRow;

    /// <summary>
    /// The selection last asked whether it is a clans game's save, with the answer (the save's clans file is read once per selection).
    /// </summary>
    (string Selection, bool Clans) _savedMode = (NewGameRow, false);

    /// <summary>
    /// The line under the pages, and whether it is an error.
    /// </summary>
    string _status = "";

    /// <summary>
    /// Whether <see cref="_status"/> is an error.
    /// </summary>
    bool _statusError;

    /// <summary>
    /// Starts the server of the Host page.
    /// </summary>
    readonly HostLauncher _launcher = new();

    /// <summary>
    /// What the window remembers; the host of the game hands in the saved ones.
    /// </summary>
    public MultiplayerSettings Settings { get; set; } = new();

    /// <summary>
    /// Writes <see cref="Settings"/> to the player's config (set by the host of the game).
    /// </summary>
    public Action? SaveSettings { get; set; }

    /// <summary>
    /// Joins a server in this game (set by the host of the game); null: a join starts the game again.
    /// </summary>
    internal IServerJoin? Joins { get; set; }

    /// <summary>
    /// Whether the window is open.
    /// </summary>
    public bool IsOpen => player.FaithfulScreens.IsOpen(MultiplayerLayouts.DialogScreen);

    /// <summary>
    /// The page shown.
    /// </summary>
    internal MultiplayerPage Page => _page;

    /// <summary>
    /// Whether the window is about to host (the Host or the Server rules page) and not to join: what the action button does.
    /// </summary>
    internal bool Hosting => _page is MultiplayerPage.Host or MultiplayerPage.Rules;

    /// <summary>
    /// The Server rules page.
    /// </summary>
    internal ServerRulesPage Rules => field ??= new(this, player);

    /// <summary>
    /// The Servers page.
    /// </summary>
    internal ServerBrowserPage Browser => field ??= new(this, player);

    /// <summary>
    /// Whether the transport the Host page has chosen can be listed publicly: the list service asks a server on its UDP port.
    /// </summary>
    internal bool CanListPublicly => Settings.Transport == HostTransports.Udp;

    /// <summary>
    /// The Host page's selected row: <see cref="NewGameRow"/> or a save's folder.
    /// </summary>
    internal string Selection => _selection;

    /// <summary>
    /// Whether the selected save is a clans game's, which stays one however it is hosted (<see cref="PlayerModes.MayBecome"/>): the Co-op choice
    /// is then off.
    /// </summary>
    internal bool SaveIsClans
    {
        get
        {
            if (_savedMode.Selection != _selection) _savedMode = (_selection, _selection != NewGameRow && SavedAsClans(_selection));

            return _savedMode.Clans;
        }
    }

    /// <summary>
    /// The mode the hosted game plays in (<c>coop</c> or <c>clans</c>): the Host page's choice, or clans for a clans game's save.
    /// </summary>
    internal string HostedMode => SaveIsClans ? "clans" : Settings.Mode;

    /// <summary>
    /// Whether a server is starting or a join connecting (the pages and the action wait for it).
    /// </summary>
    internal bool Starting => _launcher.State == HostLaunchState.Starting || Joins?.Connecting == true;

    #endregion

    #region Open and close

    /// <summary>
    /// Opens the window on the page the player used last, with its boxes filled from the settings; the first time, after the player has read and
    /// accepted <see cref="ShowDisclaimer"/>.
    /// </summary>
    public void Open()
    {
        if (!Settings.DisclaimerAccepted)
        {
            ShowDisclaimer();
            return;
        }

        player.Frontend.RefreshSaveSlots();
        _selection = Settings.Save.Length > 0 && player.Frontend.Slots.Any(s => s.Folder == Settings.Save) ? Settings.Save : NewGameRow;
        SetStatus("", false);
        var screens = player.FaithfulScreens;
        screens.Open(MultiplayerLayouts.DialogScreen);
        SetText(PortBox, Settings.Port.ToString(CultureInfo.InvariantCulture));
        SetText(MaxPlayersBox, Settings.MaxPlayers > 0 ? Settings.MaxPlayers.ToString(CultureInfo.InvariantCulture) : "");
        SetText(CharsPerPlayerBox, NormalizedCap(Settings.CharactersPerPlayer, Simulation.ServerScaling.DefaultCharactersPerPlayer).ToString(CultureInfo.InvariantCulture));
        SetText(CoopFactionSizeBox, NormalizedCap(Settings.CoopFactionSize, Simulation.ServerScaling.DefaultCoopMaxFactionSize).ToString(CultureInfo.InvariantCulture));
        SetText(CoopSquadSizeBox, NormalizedCap(Settings.CoopSquadSize, Simulation.ServerScaling.DefaultCoopMaxSquadSize).ToString(CultureInfo.InvariantCulture));
        SetText(CoopMaxSquadsBox, NormalizedCap(Settings.CoopMaxSquads, Simulation.ServerScaling.DefaultCoopMaxSquads).ToString(CultureInfo.InvariantCulture));
        SetText(NameBox, Settings.PlayerId);
        SetText(AddressBox, Settings.Address);
        SetText(ServerNameBox, Settings.ServerName);
        ServerRules.AdoptOlderSettings(Settings);
        Rules.Open();
        player.UpdateMenuPause();
        PromptUsernameIfDefault();
    }

    /// <summary>
    /// The warning that multiplayer is still in development, in the large message box; its Ok remembers it and opens the window (Esc leaves it to
    /// show again next time).
    /// </summary>
    void ShowDisclaimer()
    {
        const string text = "Multiplayer is currently in development and will contain many issues.\n\n"
            + "Expect desyncs, crashes, missing features and lost progress. Back up every save before you host it.";
        player.MessageBox("Multiplayer is experimental", text, AcceptDisclaimer, large: true);
    }

    /// <summary>
    /// Ok on <see cref="ShowDisclaimer"/>: remembers it in the settings and opens the window.
    /// </summary>
    void AcceptDisclaimer()
    {
        Settings.DisclaimerAccepted = true;
        SaveSettings?.Invoke();
        Open();
    }

    /// <summary>
    /// Prompts once to choose a username when opening the window while the name is still the automatic <c>player-</c> default.
    /// </summary>
    void PromptUsernameIfDefault()
    {
        if (Starting || Settings.NamePrompted || !Settings.UsesDefaultName) return;

        Settings.NamePrompted = true;
        SaveSettings?.Invoke();
        player.PromptText(TitleMenu.UpperTr("Set username"), Loc.Tr("Choose a username for multiplayer."), Loc.Tr("Your name"), "",
            HubProtocol.MaxPlayerIdBytes, ApplyUsername, TitleMenu.UpperTr("Save"), TitleMenu.UpperTr("CANCEL"));
    }

    /// <summary>
    /// Applies the username typed into <see cref="PromptUsernameIfDefault"/>; empty keeps the default, an invalid name shows the name error.
    /// </summary>
    void ApplyUsername(string typed)
    {
        string name = typed.Trim();
        if (name.Length == 0) return;

        if (!HubProtocol.IsPlayerId(name))
        {
            SetStatus(Loc.Tr("The name has 1 to 64 characters and no control characters."), true);
            return;
        }

        Settings.PlayerName = name;
        SetText(NameBox, Settings.PlayerId);
        SaveSettings?.Invoke();
    }

    /// <summary>
    /// The player id a join uses (<see cref="MultiplayerSettings.PlayerId"/>).
    /// </summary>
    internal string PlayerId => Settings.PlayerId;

    /// <summary>
    /// A join started outside the window (a friend's invite): the window opens on the Join page with it connecting and its Cancel (the first time, the
    /// warning opens instead).
    /// </summary>
    internal void ShowJoining(string display)
    {
        Open();
        if (!IsOpen) return;

        _page = MultiplayerPage.Join;
        SetStatus(Loc.Tr("Connecting to {1}...", display), false);
    }

    /// <summary>
    /// Closes the window (a title button was pressed), ending a server that is starting.
    /// </summary>
    public void Dismiss()
    {
        if (!IsOpen) return;

        Close();
    }

    /// <summary>
    /// Closes the window, ending a server that is starting and giving up a join that is connecting.
    /// </summary>
    internal void Close()
    {
        _launcher.Cancel();
        Joins?.Cancel();
        Browser.Scan.Stop();
        player.FaithfulScreens.Close(MultiplayerLayouts.DialogScreen);
        player.UpdateMenuPause();
    }


    #endregion

    #region Bindings

    /// <summary>
    /// The window's captions, pages, lists and buttons for this frame; also the step of a server that is starting (the window is open while it does).
    /// </summary>
    public void Bind(UiBindings b)
    {
        Step();
        BindCaptions(b);
        BindPages(b);
        if (_page == MultiplayerPage.Host) BindHostPage(b);
        else if (_page == MultiplayerPage.Rules) Rules.Bind(b);
        else if (_page == MultiplayerPage.Servers) Browser.Bind(b);
        else BindJoinPage(b);

        BindStatus(b);
        BindButtons(b);
    }

    /// <summary>
    /// The captions that do not change.
    /// </summary>
    static void BindCaptions(UiBindings b)
    {
        b.Text["lbTitle"] = FrontendScreens.UpperCaption("Multiplayer");
        b.Text["HostTabButton"] = FrontendScreens.UpperCaption("Host game");
        b.Text["RulesTabButton"] = FrontendScreens.UpperCaption("Server rules");
        b.Text["ServersTabButton"] = FrontendScreens.UpperCaption("Servers");
        b.Text["JoinTabButton"] = FrontendScreens.UpperCaption("Join game");
        b.Text["lbName"] = Loc.Tr("Your name");
        b.Text["CancelButton"] = FrontendScreens.UpperCaption("Cancel");
    }

    /// <summary>
    /// The tab buttons (the page's is down) and the widgets of the pages that are not shown, hidden.
    /// </summary>
    void BindPages(UiBindings b)
    {
        foreach (var (tab, page) in Tabs)
        {
            b.Actions[tab] = tab;
            b.Disabled.Remove(tab);
            Selected(b, tab, _page == page);
        }

        if (_page != MultiplayerPage.Host) Hide(b, HostWidgets);
        if (_page != MultiplayerPage.Rules) Hide(b, ServerRulesPage.Widgets);
        if (_page != MultiplayerPage.Servers) Hide(b, ServerBrowserPage.Widgets);
        if (_page != MultiplayerPage.Join) Hide(b, JoinWidgets);
    }

    /// <summary>
    /// Hides the widgets <paramref name="names"/>.
    /// </summary>
    static void Hide(UiBindings b, string[] names)
    {
        foreach (string name in names) b.Hidden.Add(name);
    }

    /// <summary>
    /// Puts button <paramref name="name"/> down (its selected look) or up.
    /// </summary>
    static void Selected(UiBindings b, string name, bool on) =>
        b.Properties[name] = new Dictionary<string, string> { ["StateSelected"] = on ? "true" : "false" };

    /// <summary>
    /// The Host page: the games to start from, the start of a new game, the port, the mode, the transport, the admin password and the public
    /// listing.
    /// </summary>
    void BindHostPage(UiBindings b)
    {
        b.Text["lbSaves"] = Loc.Tr("Game to host");
        b.Text["lbStart"] = Loc.Tr("Start");
        b.Text["lbPort"] = Loc.Tr("Port");
        b.Text["lbMode"] = Loc.Tr("Players");
        b.Text["lbTransport"] = Loc.Tr("Connection");
        b.Text["lbAdminPassword"] = Loc.Tr("Admin password");
        b.Text["lbMaxPlayers"] = Loc.Tr("Max players");
        b.Text["lbCharsPerPlayer"] = Loc.Tr("Characters per player");
        b.Text["lbCoopFactionSize"] = Loc.Tr("Max faction size");
        b.Text["lbCoopSquadSize"] = Loc.Tr("Max squad size");
        b.Text["lbCoopMaxSquads"] = Loc.Tr("Max squads");
        b.Text["ModeCoop"] = FrontendScreens.UpperCaption("Co-op");
        b.Text["ModeClans"] = FrontendScreens.UpperCaption("Clans");
        BindGames(b);
        BindStart(b);
        BindMode(b);
        BindCaps(b);
        BindTransport(b);
        BindListing(b);
    }

    /// <summary>
    /// The public listing: the switch (down while the server is to be listed; off for a transport that cannot be) and the server's name.
    /// </summary>
    void BindListing(UiBindings b)
    {
        b.Text[PublicButton] = Loc.Tr("List publicly");
        b.Text["lbServerName"] = Loc.Tr("Server name");
        Selected(b, PublicButton, CanListPublicly && Settings.ListPublicly);
        if (CanListPublicly) Enable(b, PublicButton);
    }

    /// <summary>
    /// What listing a server publicly means for its host: the switch's tooltip, and the status line once the switch is on.
    /// </summary>
    internal static string ListingWarning => Loc.Tr("Shows this server in everyone's server browser. Your address becomes public.");

    /// <summary>
    /// Turns the public listing on or off; on, the status line says what it means (<see cref="ListingWarning"/>).
    /// </summary>
    internal void ToggleListing()
    {
        Settings.ListPublicly = !Settings.ListPublicly;
        SetStatus(Settings.ListPublicly ? ListingWarning : "", false);
    }

    /// <summary>
    /// The list of games: a new game first, then the saves.
    /// </summary>
    void BindGames(UiBindings b)
    {
        float scale = player.UiScale;
        b.Columns["HostSaves"] = [new(Loc.Tr("Name"), 170 * scale, MyGuiResizingPolicy.Fill), new(Loc.Tr("Date"), 180 * scale)];
        b.Sorts["HostSaves"] = (1, false);
        var rows = new List<UiListItem> { new(NewGameRow, Loc.Tr("New game"), [Loc.Tr("New game"), ""], ["", "9999"]) };
        foreach (var slot in player.Frontend.Slots)
        {
            string date = slot.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            rows.Add(new(slot.Folder, slot.Name, [slot.Name, date], [slot.Name.ToLowerInvariant(), slot.ModifiedUtc.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)]));
        }

        b.Lists["HostSaves"] = rows;
        b.SelectedItems["HostSaves"] = rows.FindIndex(r => r.Id == _selection);
    }

    /// <summary>
    /// The new game's start with its arrows, shown only while the new game row is selected.
    /// </summary>
    void BindStart(UiBindings b)
    {
        var starts = player.Frontend.Starts;
        if (_selection != NewGameRow || starts.Count == 0)
        {
            foreach (string name in StartWidgets) b.Hidden.Add(name);
            return;
        }

        var start = starts[Math.Clamp(player.Frontend.StartIndex, 0, starts.Count - 1)];
        b.Text["StartName"] = ShownText.Record(start.Id, start.Name);
        b.Text["StartPrev"] = "<";
        b.Text["StartNext"] = ">";
        Enable(b, "StartPrev", "StartNext");
    }

    /// <summary>
    /// The two modes, the chosen one down.
    /// </summary>
    void BindMode(UiBindings b)
    {
        Enable(b, "ModeClans");
        if (!SaveIsClans) Enable(b, "ModeCoop");
        Selected(b, "ModeCoop", HostedMode != "clans");
        Selected(b, "ModeClans", HostedMode == "clans");
    }

    /// <summary>
    /// Shows only the character/squad cap boxes of the selected mode (Co-op faction/squad limits, or Clans characters per player).
    /// </summary>
    void BindCaps(UiBindings b)
    {
        foreach (string name in HostedMode == "clans" ? CoopCapWidgets : ClansCapWidgets) b.Hidden.Add(name);
    }

    /// <summary>
    /// The transport button, only while the game offers more than one.
    /// </summary>
    void BindTransport(UiBindings b)
    {
        if (HostTransports.All.Count < 2)
        {
            b.Hidden.Add("lbTransport");
            b.Hidden.Add("TransportButton");
            return;
        }

        b.Text["TransportButton"] = ChosenTransport.Caption;
        Enable(b, "TransportButton");
    }

    /// <summary>
    /// The Join page: the address (with what it takes) and the recent servers.
    /// </summary>
    void BindJoinPage(UiBindings b)
    {
        b.Text["lbAddress"] = Loc.Tr("Server address");
        b.Text["lbAddressHint"] = Loc.Tr("An address (host:port), an invite link or a +connect text.");
        b.Text["lbRecent"] = Loc.Tr("Recent servers");
        float scale = player.UiScale;
        b.Columns["RecentList"] = [new(Loc.Tr("Address"), 170 * scale, MyGuiResizingPolicy.Fill), new(Loc.Tr("Joined"), 180 * scale)];
        b.Sorts["RecentList"] = (1, false);
        b.Lists["RecentList"] =
        [
            .. Settings.Recent.Select(r => new UiListItem(r.Address, r.Address,
                [r.Address, r.UsedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)],
                [r.Address.ToLowerInvariant(), r.UsedUtc.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)])),
        ];
        b.SelectedItems["RecentList"] = -1;
    }

    /// <summary>
    /// The status line (<see cref="Status"/>), an error in the bad colour.
    /// </summary>
    void BindStatus(UiBindings b)
    {
        var (text, error) = Status;
        b.Text["StatusText"] = text;
        if (error) b.Properties["StatusText"] = new Dictionary<string, string> { ["TextColour"] = PlayerInterface.BadColour };
    }

    /// <summary>
    /// The status line: a server's start with its seconds, else the last message and whether it is an error.
    /// </summary>
    internal (string Text, bool Error) Status =>
        Starting ? (Loc.Tr("Starting the server: loading the world ({1} s)...", _launcher.Seconds), false) : (_status, _statusError);

    /// <summary>
    /// The transport the Host page has chosen (<see cref="HostTransports"/>).
    /// </summary>
    internal HostTransport ChosenTransport => HostTransports.All.FirstOrDefault(t => t.Id == Settings.Transport) ?? HostTransports.All[0];

    /// <summary>
    /// The action button (Host or Join, off while a server starts) and Cancel.
    /// </summary>
    void BindButtons(UiBindings b)
    {
        b.Text["ActionButton"] = Hosting ? FrontendScreens.UpperCaption("Host") : FrontendScreens.UpperCaption("Join");
        Enable(b, "CancelButton");
        if (_launcher.State == HostLaunchState.Starting) return;

        Enable(b, "ActionButton");
        b.Properties["ActionButton"] = new Dictionary<string, string> { ["DefaultAction"] = "true" };
    }

    /// <summary>
    /// Makes the named buttons live.
    /// </summary>
    static void Enable(UiBindings b, params string[] names)
    {
        foreach (string name in names)
        {
            b.Disabled.Remove(name);
            b.Actions[name] = name;
        }
    }

    #endregion

    #region Actions

    /// <summary>
    /// An event of the window: a tab, a row, a button, or a box's text.
    /// </summary>
    public void Action(MyGuiEvent e)
    {
        if (e.Action != "text") player.InterfaceSounds.Sound("General_Click");
        if (_page == MultiplayerPage.Rules && Rules.Action(e)) return;
        if (_page == MultiplayerPage.Servers && Browser.Action(e)) return;

        switch (e.Widget)
        {
            case "CancelButton": Close(); break;
            case "HostTabButton" or "RulesTabButton" or "ServersTabButton" or "JoinTabButton":
                ChoosePage(Tabs.First(t => t.Button == e.Widget).Page);
                break;
            case "HostSaves" when e.Action == "select": Select(e.Text); break;
            case "RecentList" when e.Action == "select": SetText(AddressBox, e.Text); break;
            case "StartPrev" or "StartNext": StepStart(e.Widget == "StartNext" ? 1 : -1); break;
            case "ModeCoop" or "ModeClans": Settings.Mode = e.Widget == "ModeClans" ? "clans" : "coop"; break;
            case "TransportButton": NextTransport(); break;
            case PublicButton: ToggleListing(); break;
            case "ActionButton": Go(); break;
        }
    }

    /// <summary>
    /// Selects the Host page's row <paramref name="id"/> (<see cref="NewGameRow"/> or a save's folder); an empty id keeps the selection.
    /// </summary>
    internal void Select(string id)
    {
        if (id.Length > 0) _selection = id;
    }

    /// <summary>
    /// Shows <paramref name="page"/> (not while a server starts).
    /// </summary>
    internal void ChoosePage(MultiplayerPage page)
    {
        if (_launcher.State == HostLaunchState.Starting) return;

        _page = page;
        SetStatus("", false);
        if (page == MultiplayerPage.Servers) Browser.Shown();
    }

    /// <summary>
    /// Moves the new game's start by <paramref name="step"/> (the new game window's arrows).
    /// </summary>
    internal void StepStart(int step)
    {
        int count = player.Frontend.Starts.Count;
        if (count > 0) player.Frontend.StartIndex = (player.Frontend.StartIndex + step + count) % count;
    }

    /// <summary>
    /// The next transport of <see cref="HostTransports"/>.
    /// </summary>
    internal void NextTransport()
    {
        int at = HostTransports.All.ToList().FindIndex(t => t.Id == Settings.Transport);
        Settings.Transport = HostTransports.All[(at + 1) % HostTransports.All.Count].Id;
    }

    /// <summary>
    /// The window's own default action (Enter): Host or Join.
    /// </summary>
    internal void Go()
    {
        if (Starting) return;

        if (Hosting) StartHosting();
        else StartJoining();
    }

    #endregion

    #region Host and join

    /// <summary>
    /// Host: checks the boxes, remembers them (not the admin password) and starts the server.
    /// </summary>
    void StartHosting()
    {
        if (!TakeName(out string name) || !TakeMaxPlayers() || !TakeCharacterCaps() || !CheckRules()) return;

        if (!int.TryParse(Text(PortBox).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int port) || port is < 1 or > 65535)
        {
            SetStatus(Loc.Tr("The port is a number from 1 to 65535."), true);
            return;
        }

        Settings.Port = port;
        Settings.Save = _selection == NewGameRow ? "" : _selection;
        Settings.ServerName = Online.ServerText.CleanName(Text(ServerNameBox));
        SaveSettings?.Invoke();
        string? startId = _selection == NewGameRow && player.Frontend.Starts.Count > 0
            ? player.Frontend.Starts[Math.Clamp(player.Frontend.StartIndex, 0, player.Frontend.Starts.Count - 1)].Id : null;
        string? saveFolder = _selection == NewGameRow ? null : _selection;
        string adminPassword = Text(AdminPasswordBox);
        var request = new HostGameRequest(saveFolder, startId, port, HostedMode, Settings.Transport, name)
        {
            AdminPassword = adminPassword,
            MaxPlayers = Settings.MaxPlayers,
            CharactersPerPlayer = Settings.CharactersPerPlayer,
            CoopFactionSize = Settings.CoopFactionSize,
            CoopSquadSize = Settings.CoopSquadSize,
            CoopMaxSquads = Settings.CoopMaxSquads,
            RuleArguments = ServerRules.Arguments(Settings, HostedMode),
            Public = CanListPublicly && Settings.ListPublicly,
            ServerName = Settings.ServerName.Length > 0 ? Settings.ServerName : Loc.Tr("{1}'s game", name),
        };
        _launcher.Start(request);
        SetStatus("", false);
    }

    /// <summary>
    /// Join: checks the boxes, remembers the server and connects to it in this game (<see cref="Joins"/>): the Servers page's selected server, or
    /// the Join page's address.
    /// </summary>
    void StartJoining()
    {
        if (!TakeName(out string name)) return;

        bool browsing = _page == MultiplayerPage.Servers;
        string typed = browsing ? Browser.SelectedAddress : Text(AddressBox);
        if (browsing && typed.Length == 0)
        {
            SetStatus(Loc.Tr("Select a server to join."), true);
            return;
        }

        if (!JoinInput.TryParse(typed, out var request))
        {
            SetStatus(Loc.Tr("That is not an address. Use host:port, an invite link or a +connect text."), true);
            return;
        }

        if (!browsing) Settings.Address = typed.Trim();
        Settings.Remember(request.Display);
        SaveSettings?.Invoke();
        if (Joins?.Start(request, name) == true) SetStatus(Loc.Tr("Connecting to {1}...", request.Display), false);
    }

    /// <summary>
    /// The player limit box as <see cref="MultiplayerSettings.MaxPlayers"/> (empty: no limit); false, with the reason shown, for one out of range.
    /// </summary>
    bool TakeMaxPlayers()
    {
        string typed = Text(MaxPlayersBox).Trim();
        int most = Simulation.Replication.Hub.HubSettings.MostPlayers;
        if (typed.Length == 0)
        {
            Settings.MaxPlayers = 0;
            return true;
        }

        if (!int.TryParse(typed, NumberStyles.None, CultureInfo.InvariantCulture, out int max) || max > most)
        {
            SetStatus(Loc.Tr("The player limit is a number from 0 (no limit) to {1}.", most), true);
            return false;
        }

        Settings.MaxPlayers = max;
        return true;
    }

    /// <summary>
    /// Whether the save in <paramref name="folder"/> is a clans game's (its clans file's mode, docs/formats/save.md "Clans"); false for a save
    /// without the file or one that cannot be read.
    /// </summary>
    static bool SavedAsClans(string folder)
    {
        try
        {
            var save = SaveFolder.Open(folder);
            if (!save.Exists(SaveFolder.ClansName)) return false;

            return SaveClans.ReadJson(save.ReadAllBytes(SaveFolder.ClansName))?.Mode == (int)PlayerMode.FreeClans;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether the server takes every rule of the Server rules page; false, with the rule and its range shown, for a number it would refuse (the
    /// server would only stop with an exit code).
    /// </summary>
    bool CheckRules()
    {
        if (ServerRules.Invalid(Settings, HostedMode) is not { } rule) return true;

        string min = rule.Min.ToString("0.##", CultureInfo.InvariantCulture), max = rule.Max.ToString("0.##", CultureInfo.InvariantCulture);
        Rules.Select(rule.Key);
        _page = MultiplayerPage.Rules;
        SetStatus(Loc.Tr("{1} is a number from {2} to {3}.", Loc.Tr(rule.Caption), min, max), true);
        return false;
    }

    /// <summary>
    /// Reads and validates the character and squad limit boxes into <see cref="Settings"/>; false, with the reason shown, when any is out of range.
    /// </summary>
    bool TakeCharacterCaps()
    {
        if (!TryTakeCap(CharsPerPlayerBox, Simulation.ServerScaling.DefaultCharactersPerPlayer, out int perPlayer)
            || !TryTakeCap(CoopFactionSizeBox, Simulation.ServerScaling.DefaultCoopMaxFactionSize, out int faction)
            || !TryTakeCap(CoopSquadSizeBox, Simulation.ServerScaling.DefaultCoopMaxSquadSize, out int squad)
            || !TryTakeCap(CoopMaxSquadsBox, Simulation.ServerScaling.DefaultCoopMaxSquads, out int squads))
        {
            return false;
        }

        Settings.CharactersPerPlayer = perPlayer;
        Settings.CoopFactionSize = faction;
        Settings.CoopSquadSize = squad;
        Settings.CoopMaxSquads = squads;
        return true;
    }

    /// <summary>
    /// Parses one character/squad cap box (empty: <paramref name="fallback"/>; range 1 to 256); false with the status error when out of range.
    /// </summary>
    bool TryTakeCap(string box, int fallback, out int value)
    {
        string typed = Text(box).Trim();
        int min = Simulation.ServerScaling.MinCharacterCap, max = Simulation.ServerScaling.MaxCharacterCap;
        if (typed.Length == 0)
        {
            value = fallback;
            return true;
        }

        if (int.TryParse(typed, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= min && value <= max) return true;

        SetStatus(Loc.Tr("Character and squad limits must be numbers from {1} to {2}.", min, max), true);
        return false;
    }

    /// <summary>
    /// Clamps a saved cap value to the allowed range, using <paramref name="fallback"/> when zero or negative.
    /// </summary>
    static int NormalizedCap(int value, int fallback) => value <= 0
        ? fallback
        : Math.Clamp(value, Simulation.ServerScaling.MinCharacterCap, Simulation.ServerScaling.MaxCharacterCap);

    /// <summary>
    /// The name box as a player id, remembered; false (with the reason shown) for one the server would refuse.
    /// </summary>
    bool TakeName(out string name)
    {
        name = Text(NameBox).Trim();
        if (name.Length == 0) name = MultiplayerSettings.DefaultPlayerName;
        if (!HubProtocol.IsPlayerId(name))
        {
            SetStatus(Loc.Tr("The name has 1 to 64 characters and no control characters."), true);
            return false;
        }

        Settings.PlayerName = name;
        return true;
    }

    /// <summary>
    /// The step of a join or a server that is starting, once a frame while the window is open (whichever UI draws it): a join or server that failed is
    /// shown; a server that listens is joined as its host.
    /// </summary>
    internal void Step()
    {
        if (Joins?.TakeFailure() is { } failure) SetStatus(failure, true);
        if (_launcher.State == HostLaunchState.Failed) SetStatus(_launcher.Failure, true);
        if (_launcher.State != HostLaunchState.Ready || Joins is not { } joins) return;

        EnterHostedGame(joins);
    }

    /// <summary>
    /// The server listens: this game joins it as its host, with the server's token; the server ends with the hosted game.
    /// </summary>
    void EnterHostedGame(IServerJoin joins)
    {
        var (server, token, request) = _launcher.HandOver();
        string address = HostTransports.LocalAddress(request.Transport, request.Port);
        if (joins.StartHosted(new(["--connect", address], address), request.PlayerId, server, token))
            SetStatus(Loc.Tr("Starting the game..."), false);
    }

    /// <summary>
    /// The text of box <paramref name="widget"/>.
    /// </summary>
    internal string Text(string widget) => player.FaithfulScreens.GetText(MultiplayerLayouts.DialogScreen, widget);

    /// <summary>
    /// Sets the text of box <paramref name="widget"/>.
    /// </summary>
    internal void SetText(string widget, string text) => player.FaithfulScreens.SetText(MultiplayerLayouts.DialogScreen, widget, text);

    /// <summary>
    /// Shows <paramref name="text"/> under the pages.
    /// </summary>
    void SetStatus(string text, bool error) => (_status, _statusError) = (text, error);

    #endregion
}
