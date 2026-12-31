using System.Diagnostics;
using System.Globalization;
using Meitou.Data.Ui;
using Meitou.Game.Host.Replica;
using Meitou.Game.Title;
using Meitou.Game.Ui;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// The players window (docs/replication.md "Moderation") shows names, factions and connection status. The host and admins also see ping,
/// mute status, Kick (10 minutes), Warn (with a reason), Ban (with a reason, for a while or for good) and Mute for the player selected,
/// and for the host also Allow and the faction recovery; the bans in force, searched, with Unban; and the warnings, the selected player's or, with
/// none selected, everyone's. A click anywhere but on the players and what can be done to them leaves the player selected. Every button is a host
/// request the server checks itself (<see cref="HostRequestKind"/>); the lists are queries asked while the window is open. The Faithful UI shows it
/// in the original's widgets (<see cref="MultiplayerLayouts.Players"/>); the Meitou UI draws the same state and actions itself
/// (<see cref="MeitouPlayersWindow"/>).
/// </summary>
sealed class PlayersWindow(PlayerInterface player)
{
    #region State

    /// <summary>
    /// How often the players and the bans are asked while the window is open.
    /// </summary>
    static readonly TimeSpan AskEvery = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The ban's lengths offered, in minutes (0: for good; <see cref="DurationName"/> names each).
    /// </summary>
    static readonly int[] Durations = [60, 24 * 60, 7 * 24 * 60, 30 * 24 * 60, 0];

    /// <summary>
    /// Widget names for the reason, player search and ban search.
    /// </summary>
    internal const string ReasonBox = "ReasonEdit", PlayerSearchBox = "PlayerSearchEdit", SearchBox = "SearchEdit";

    /// <summary>
    /// The Faithful window's backdrop behind its widgets: a click on it leaves the player selected.
    /// </summary>
    internal const string Backdrop = "PlayersBackdrop";

    /// <summary>
    /// The clock when the lists were last asked.
    /// </summary>
    long _askedAt;

    /// <summary>
    /// The player selected in the list (their identity), or empty.
    /// </summary>
    string _player = "";

    /// <summary>
    /// The ban selected in the list (its identity), or empty.
    /// </summary>
    string _ban = "";

    /// <summary>
    /// The ban's length chosen (an index of <see cref="Durations"/>).
    /// </summary>
    int _duration;

    /// <summary>
    /// The connection to the server this game plays on (the host menu's); null when it plays no server's world.
    /// </summary>
    ReplicaConnection? Connection => player.HostMenu.Connection;

    /// <summary>
    /// The line under the buttons.
    /// </summary>
    internal HostRequestStatus Status { get; } = new();

    /// <summary>
    /// The faction recovery (the host's): the unclaimed factions and the one chosen.
    /// </summary>
    internal FactionRecovery Recovery { get; } = new(player);

    /// <summary>
    /// Whether this game may moderate its server: it is the host's or an admin's.
    /// </summary>
    public bool MayModerate => Connection is { IsAdmin: true };

    /// <summary>
    /// Whether this game is the host of its server (faction recovery is the host's alone).
    /// </summary>
    public bool IsHost => Connection is { IsHost: true };

    /// <summary>
    /// Whether the window is open.
    /// </summary>
    public bool IsOpen => player.FaithfulScreens.IsOpen(MultiplayerLayouts.PlayersScreen);

    /// <summary>
    /// Players matching the name or faction search, connected first in their original order.
    /// </summary>
    internal IReadOnlyList<HostPlayer> Players
    {
        get
        {
            string query = PlayerSearch.Trim();
            IEnumerable<HostPlayer> players = ListedPlayers();
            if (IsHost) players = players.Select(p => p.Seat == 0 ? p with { Faction = Loc.Tr("Waiting") } : p);
            if (query.Length > 0) players = players.Where(p => MatchesPlayer(p, query));

            return [.. players.OrderBy(p => !p.Connected)];
        }
    }

    /// <summary>
    /// Searches only the two fields visible to everyone.
    /// </summary>
    static bool MatchesPlayer(HostPlayer p, string query) =>
        p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || p.Faction.Contains(query, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The roster filter shared by both interfaces, independent of the ban search.
    /// </summary>
    internal string PlayerSearch
    {
        get => player.FaithfulScreens.GetText(MultiplayerLayouts.PlayersScreen, PlayerSearchBox);
        set => player.FaithfulScreens.SetText(MultiplayerLayouts.PlayersScreen, PlayerSearchBox, value);
    }

    /// <summary>
    /// The online and total counts for the whole roster, independent of the search.
    /// </summary>
    internal string PlayersCaption
    {
        get
        {
            var players = ListedPlayers();
            int connected = players.Count(p => p.Connected);

            return Loc.Tr("Players ({1} online of {2})", connected, players.Count);
        }
    }

    /// <summary>
    /// The players listed, unsorted.
    /// </summary>
    IReadOnlyList<HostPlayer> ListedPlayers() => MayModerate ? Connection?.HostPlayers ?? [] : PublicPlayers();

    /// <summary>
    /// Public rows use seat numbers as list keys. Seat zero runs the server and has no connected player.
    /// </summary>
    IReadOnlyList<HostPlayer> PublicPlayers()
    {
        var rows = new List<HostPlayer>();
        foreach (var seat in player.Session.CurrentSnapshot.Players)
        {
            if (seat.Seat == 0) continue;

            string key = seat.Seat.ToString(CultureInfo.InvariantCulture);
            string faction = player.ShownFactionName(seat.Faction) ?? "";
            rows.Add(new HostPlayer(seat.Seat, key, faction, -1, false, !seat.Away) { Name = seat.Name });
        }

        return rows;
    }

    /// <summary>
    /// The player selected; null when none or gone.
    /// </summary>
    internal HostPlayer? SelectedPlayer => Players.FirstOrDefault(p => p.PlayerId == _player);

    /// <summary>
    /// The bans the search finds, the newest first.
    /// </summary>
    internal IReadOnlyList<HostBan> Bans => [.. (Connection?.HostBans ?? []).Where(b => b.Matches(Search))];

    /// <summary>
    /// The ban selected; null when none or gone.
    /// </summary>
    internal HostBan? SelectedBan => Bans.FirstOrDefault(b => b.PlayerId == _ban);

    /// <summary>
    /// The warnings shown, the newest first: the selected player's, or everyone's while no player is selected.
    /// </summary>
    internal IReadOnlyList<HostWarning> Warnings
    {
        get
        {
            var all = Connection?.HostWarnings ?? [];
            return SelectedPlayer is { } p ? [.. all.Where(w => w.PlayerId == p.PlayerId)] : all;
        }
    }

    /// <summary>
    /// The warnings list's caption: whose warnings it shows.
    /// </summary>
    internal string WarningsCaption => SelectedPlayer is { } p ? Loc.Tr("Warnings of {1}", p.Name) : Loc.Tr("Warnings");

    /// <summary>
    /// How the ban's length chosen is named.
    /// </summary>
    internal string DurationName => _duration switch
    {
        0 => Loc.Tr("1 hour"),
        1 => Loc.Tr("1 day"),
        2 => Loc.Tr("1 week"),
        3 => Loc.Tr("30 days"),
        _ => Loc.Tr("For good"),
    };

    /// <summary>
    /// The text of the reason box.
    /// </summary>
    internal string Reason
    {
        get => player.FaithfulScreens.GetText(MultiplayerLayouts.PlayersScreen, ReasonBox);
        set => player.FaithfulScreens.SetText(MultiplayerLayouts.PlayersScreen, ReasonBox, value);
    }

    /// <summary>
    /// The text of the search box.
    /// </summary>
    internal string Search
    {
        get => player.FaithfulScreens.GetText(MultiplayerLayouts.PlayersScreen, SearchBox);
        set => player.FaithfulScreens.SetText(MultiplayerLayouts.PlayersScreen, SearchBox, value);
    }

    #endregion

    #region Open and close

    /// <summary>
    /// Opens the window on the players' page with the lists asked at once.
    /// </summary>
    public void Open()
    {
        if (Connection is null) return;

        _askedAt = 0;
        (_player, _ban, _duration) = ("", "", 0);
        Status.Reset(Connection);
        player.FaithfulScreens.Open(MultiplayerLayouts.PlayersScreen);
        (Reason, PlayerSearch, Search) = ("", "", "");
        player.UpdateMenuPause();
    }

    /// <summary>
    /// Closes the window.
    /// </summary>
    internal void Close()
    {
        player.FaithfulScreens.Close(MultiplayerLayouts.PlayersScreen);
        player.UpdateMenuPause();
    }

    #endregion

    #region Bindings

    /// <summary>
    /// The window's captions, lists and buttons for this frame: an admin's two columns, or the public list. Also asks the server for the lists.
    /// </summary>
    public void Bind(UiBindings b)
    {
        Step();
        b.Text["lbTitle"] = FrontendScreens.UpperCaption("Players");
        b.Text["lbPlayerSearch"] = Loc.Tr("Search");
        b.Text["CancelButton"] = FrontendScreens.UpperCaption("Close");
        Enable(b, "CancelButton");
        BindMuteVoiceButton(b);
        BindIgnoreButton(b);
        if (!MayModerate)
        {
            BindPublic(b);
            return;
        }

        b.Hidden.Add("PublicPlayers");
        b.Actions[Backdrop] = Backdrop;
        BindPlayers(b);
        BindPlayerButtons(b);
        BindReason(b);
        BindBan(b);
        BindRecovery(b);
        BindOwnership(b);
        BindBans(b);
        BindWarnings(b);

        var (text, error) = Status.Shown;
        b.Text["StatusText"] = text;
        if (error) b.Properties["StatusText"] = new Dictionary<string, string> { ["TextColour"] = PlayerInterface.BadColour };
    }

    /// <summary>
    /// The public list has no moderation controls, private identifiers or ping column; the title counts its players.
    /// </summary>
    void BindPublic(UiBindings b)
    {
        b.Hidden.UnionWith(MultiplayerLayouts.ModerationWidgets);
        b.Text["lbTitle"] = PlayersCaption.ToUpperInvariant();
        b.Columns["PublicPlayers"] =
        [
            new(Loc.Tr("Player"), 150 * player.UiScale, MyGuiResizingPolicy.Fill),
            new(Loc.Tr("Faction"), 180 * player.UiScale),
        ];
        var players = Players;
        b.Lists["PublicPlayers"] = [.. players.Select(PublicRow)];
        b.SelectedItems["PublicPlayers"] = players.ToList().FindIndex(p => p.PlayerId == _player);
    }

    /// <summary>
    /// The same away marker as the Meitou list, the row greyed for a player who left, and an ignored or voice-muted tag when locally muted.
    /// </summary>
    UiListItem PublicRow(HostPlayer p)
    {
        string name = PublicName(p);
        string faction = IsIgnored(p)
            ? Loc.Tr("{1} · ignored", p.Faction)
            : IsVoiceMuted(p) ? Loc.Tr("{1} · voice muted", p.Faction)
            : IsRemoteVoiceMuted(p) ? Loc.Tr("{1} · mic muted", p.Faction)
            : p.Faction;

        return new(p.PlayerId, name, [name, faction], null, RowColour(p));
    }

    /// <summary>
    /// Local voice mute button in the footer of the Players window, available to all players on a voice-enabled server.
    /// </summary>
    void BindMuteVoiceButton(UiBindings b)
    {
        if (!player.Voice.ServerEnabled)
        {
            b.Hidden.Add("MuteVoiceButton");
            return;
        }

        var target = SelectedPlayer;
        bool canMute = target is not null && !IsOwnSeat(target);
        b.Text["MuteVoiceButton"] = FrontendScreens.UpperCaption(target is not null && IsVoiceMuted(target) ? "Unmute voice" : "Mute voice");
        if (canMute) Enable(b, "MuteVoiceButton");
    }

    /// <summary>
    /// Local chat and voice ignore button in the footer of the Players window, available to all players.
    /// </summary>
    void BindIgnoreButton(UiBindings b)
    {
        var target = SelectedPlayer;
        bool canIgnore = target is not null && !IsOwnSeat(target);
        b.Text["IgnoreButton"] = FrontendScreens.UpperCaption(target is not null && IsIgnored(target) ? "Unignore" : "Ignore");
        if (canIgnore) Enable(b, "IgnoreButton");
    }

    /// <summary>
    /// The players' list: name (the host marked, a player who left greyed), faction, ping and whether muted.
    /// </summary>
    void BindPlayers(UiBindings b)
    {
        float scale = player.UiScale;
        b.Text["lbPlayers"] = PlayersCaption;
        b.Columns["PlayersList"] =
        [
            new(Loc.Tr("Player"), 150 * scale, MyGuiResizingPolicy.Fill), new(Loc.Tr("Faction"), 140 * scale), new(Loc.Tr("Ping"), 70 * scale),
            new(Loc.Tr("Chat"), 70 * scale),
        ];
        var players = Players;
        b.Lists["PlayersList"] = [.. players.Select(PlayerRow)];
        b.SelectedItems["PlayersList"] = players.ToList().FindIndex(p => p.PlayerId == _player);
    }

    /// <summary>
    /// The row of <paramref name="p"/>, keyed by its identity.
    /// </summary>
    UiListItem PlayerRow(HostPlayer p)
    {
        string name = ShownName(p);
        string chat = p.Muted
            ? Loc.Tr("muted")
            : IsIgnored(p) ? Loc.Tr("ignored")
            : IsVoiceMuted(p) ? Loc.Tr("voice muted")
            : IsRemoteVoiceMuted(p) ? Loc.Tr("mic muted")
            : "";
        return new(p.PlayerId, name, [name, p.Faction, PingText(p), chat], null, RowColour(p));
    }

    /// <summary>
    /// A row's colour in the Faithful lists: grey for a player who left, else the list's own.
    /// </summary>
    static string? RowColour(HostPlayer p) => p.Connected ? null : "0.6 0.6 0.6";

    /// <summary>
    /// Kick for a connected player selected, Mute or Unmute, and Make admin or Remove admin for another player who is not the host.
    /// </summary>
    void BindPlayerButtons(UiBindings b)
    {
        var target = SelectedPlayer;
        b.Text["KickButton"] = FrontendScreens.UpperCaption("Kick (10 min)");
        b.Text["MuteButton"] = FrontendScreens.UpperCaption(target is { Muted: true } ? "Unmute" : "Mute");
        b.Text["AdminButton"] = FrontendScreens.UpperCaption(target is { IsAdmin: true } ? "Remove admin" : "Make admin");
        if (target is { IsHost: false, Connected: true }) Enable(b, "KickButton");
        if (target is { IsHost: false }) Enable(b, "MuteButton");
        if (CanToggleAdmin(target)) Enable(b, "AdminButton");
    }

    /// <summary>
    /// The reason box, and Warn for a player selected who is not the host once a reason is typed.
    /// </summary>
    void BindReason(UiBindings b)
    {
        b.Text["lbReason"] = Loc.Tr("Reason");
        b.Text["WarnButton"] = FrontendScreens.UpperCaption("Warn");
        if (MayWarn) Enable(b, "WarnButton");
    }

    /// <summary>
    /// The ban's length chosen with the arrows, and Ban for a player selected who is not the host.
    /// </summary>
    void BindBan(UiBindings b)
    {
        b.Text["lbDuration"] = Loc.Tr("Ban for");
        (b.Text["DurationPrev"], b.Text["DurationName"], b.Text["DurationNext"]) = ("<", DurationName, ">");
        b.Text["BanButton"] = FrontendScreens.UpperCaption("Ban");
        Enable(b, "DurationPrev");
        Enable(b, "DurationNext");
        if (SelectedPlayer is { IsHost: false }) Enable(b, "BanButton");
    }

    /// <summary>
    /// The faction recovery's row (the host's): the unclaimed faction chosen and Give for the player selected; hidden for an admin or while no faction
    /// is unclaimed.
    /// </summary>
    void BindRecovery(UiBindings b)
    {
        string[] row = ["lbGive", "GivePrev", "GiveName", "GiveNext", "GiveButton"];
        if (!IsHost || Recovery.Chosen is null)
        {
            foreach (string name in row) b.Hidden.Add(name);
            return;
        }

        b.Text["lbGive"] = Loc.Tr("Give a faction");
        (b.Text["GivePrev"], b.Text["GiveName"], b.Text["GiveNext"]) = ("<", Recovery.ChosenName, ">");
        b.Text["GiveButton"] = FrontendScreens.UpperCaption("Give");
        Enable(b, "GivePrev");
        Enable(b, "GiveNext");
        if (SelectedPlayer is not null) Enable(b, "GiveButton");
    }

    /// <summary>
    /// Ownership recovery stays available even when every faction has a player.
    /// </summary>
    void BindOwnership(UiBindings b)
    {
        if (!IsHost)
        {
            b.Hidden.Add("OwnerButton");
            return;
        }

        b.Text["OwnerButton"] = FrontendScreens.UpperCaption("Make owner");
        if (OwnershipTarget is not null) Enable(b, "OwnerButton");
    }

    /// <summary>
    /// The bans: the search box, the bans found and Unban for the one selected.
    /// </summary>
    void BindBans(UiBindings b)
    {
        float scale = player.UiScale;
        b.Text["lbBans"] = Loc.Tr("Bans");
        b.Text["lbSearch"] = Loc.Tr("Search");
        b.Columns["BansList"] =
        [
            new(Loc.Tr("Player"), 130 * scale, MyGuiResizingPolicy.Fill), new(Loc.Tr("Until"), 130 * scale), new(Loc.Tr("Reason"), 150 * scale),
            new(Loc.Tr("Banned by"), 100 * scale),
        ];
        var bans = Bans;
        b.Lists["BansList"] = [.. bans.Select(ban => new UiListItem(ban.PlayerId, BanName(ban), [BanName(ban), Until(ban), ban.Reason, ban.ByName]))];
        b.SelectedItems["BansList"] = bans.ToList().FindIndex(ban => ban.PlayerId == _ban);
        b.Text["UnbanButton"] = FrontendScreens.UpperCaption("Unban");
        if (SelectedBan is not null) Enable(b, "UnbanButton");
    }

    /// <summary>
    /// The warnings shown (<see cref="Warnings"/>): who, when, why, by whom, and when the player confirmed it.
    /// </summary>
    void BindWarnings(UiBindings b)
    {
        float scale = player.UiScale;
        b.Text["lbWarnings"] = WarningsCaption;
        b.Columns["WarningsList"] =
        [
            new(Loc.Tr("Player"), 110 * scale, MyGuiResizingPolicy.Fill), new(Loc.Tr("When"), 120 * scale), new(Loc.Tr("Reason"), 170 * scale),
            new(Loc.Tr("Warned by"), 90 * scale), new(Loc.Tr("Confirmed"), 120 * scale),
        ];
        b.Lists["WarningsList"] = [.. Warnings.Select(WarningRow)];
    }

    /// <summary>
    /// The Faithful row of <paramref name="w"/>.
    /// </summary>
    static UiListItem WarningRow(HostWarning w)
    {
        string name = WarnedName(w);
        string id = w.Id.ToString(CultureInfo.InvariantCulture);
        return new(id, name, [name, LocalTime(w.AtUtcTicks), w.Reason, w.ByName, Confirmed(w)]);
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

    #region Texts

    /// <summary>
    /// How the windows name <paramref name="p"/>: the name it joined with, marking the host or an admin.
    /// </summary>
    internal static string ShownName(HostPlayer p) =>
        p.IsHost ? Loc.Tr("{1} (host)", p.Name)
        : p.IsAdmin ? Loc.Tr("{1} (admin)", p.Name)
        : p.Name;

    /// <summary>
    /// Connected seats show just their name. Disconnected seats carry the translated away label.
    /// </summary>
    internal static string PublicName(HostPlayer p) => p.Connected ? p.Name : Loc.Tr("{1}: {2}", p.Name, Loc.Tr("away"));

    /// <summary>
    /// A player's ping as the lists show it: "away" for one who left, "-" before it is known.
    /// </summary>
    internal static string PingText(HostPlayer p) =>
        !p.Connected ? Loc.Tr("away")
        : p.PingMs < 0 ? "-"
        : Loc.Tr("{1} ms", p.PingMs);

    /// <summary>
    /// How a ban names its player: the name they were known by, else their identity.
    /// </summary>
    internal static string BanName(HostBan ban) => ban.Name.Length > 0 ? ban.Name : ban.PlayerId;

    /// <summary>
    /// When a ban ends, in local time; "for good" for one that does not.
    /// </summary>
    internal static string Until(HostBan ban) => ban.UntilUtcTicks == 0 ? Loc.Tr("for good") : LocalTime(ban.UntilUtcTicks);

    /// <summary>
    /// A UTC time in ticks as the lists show it: local, to the minute.
    /// </summary>
    internal static string LocalTime(long utcTicks) =>
        new DateTime(utcTicks, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// How a warning names its player: the name they were known by, else their identity.
    /// </summary>
    internal static string WarnedName(HostWarning w) => w.Name.Length > 0 ? w.Name : w.PlayerId;

    /// <summary>
    /// When the player confirmed a warning, in local time; "not yet" while they have not.
    /// </summary>
    internal static string Confirmed(HostWarning w) => w.SeenUtcTicks == 0 ? Loc.Tr("not yet") : LocalTime(w.SeenUtcTicks);

    /// <summary>
    /// What the server's <paramref name="reply"/> means for the one moderating.
    /// </summary>
    static string Describe(HostReply reply) => reply.Result switch
    {
        HostResult.Ok => reply.Kind switch
        {
            HostRequestKind.Kick => Loc.Tr("The player was kicked for 10 minutes."),
            HostRequestKind.Ban => Loc.Tr("The player was banned."),
            HostRequestKind.Unban => Loc.Tr("The ban was lifted."),
            HostRequestKind.Mute => Loc.Tr("The player was muted."),
            HostRequestKind.Unmute => Loc.Tr("The player can chat again."),
            HostRequestKind.Warn => Loc.Tr("The player was warned."),
            HostRequestKind.GrantAdmin => Loc.Tr("The player is now an admin."),
            HostRequestKind.RevokeAdmin => Loc.Tr("Admin access was removed."),
            HostRequestKind.RecoverOwnership => Loc.Tr("Ownership transfer requested."),
            _ => Loc.Tr("The faction was given."),
        },
        HostResult.NotAdmin => Loc.Tr("Only the server's host and its admins can do this."),
        HostResult.NotHost => Loc.Tr("Only the server's host can do this."),
        HostResult.Protected when reply.Kind is HostRequestKind.GrantAdmin or HostRequestKind.RevokeAdmin =>
            Loc.Tr("The host and you yourself keep your current admin access."),
        HostResult.Protected => Loc.Tr("Neither the host nor you yourself can be kicked, banned or muted."),
        HostResult.NoModerationFile => Loc.Tr("The server's moderation file could not be read or written."),
        HostResult.NoSuchPlayer when reply.Kind is HostRequestKind.Unban or HostRequestKind.Unmute => Loc.Tr("That player is not banned or muted."),
        HostResult.NoSuchPlayer when reply.Kind == HostRequestKind.GrantAdmin => Loc.Tr("That player must be connected to become an admin."),
        HostResult.NoSuchPlayer when reply.Kind == HostRequestKind.RevokeAdmin => Loc.Tr("That player is not an admin."),
        HostResult.NoSuchPlayer => Loc.Tr("That player is not connected."),
        HostResult.Failed when reply.Kind is HostRequestKind.GrantAdmin or HostRequestKind.RevokeAdmin => Loc.Tr("Could not save the admin change."),
        HostResult.BadText when reply.Kind == HostRequestKind.RecoverOwnership => Loc.Tr("That player cannot become the owner."),
        _ => Loc.Tr("That name cannot be used."),
    };

    #endregion

    #region Server

    /// <summary>
    /// Once a frame while the window is open (whichever UI draws it): asks for the lists and shows the server's last answer. Closes the window when
    /// this game leaves the server.
    /// </summary>
    internal void Step()
    {
        if (Connection is null)
        {
            Close();
            return;
        }

        if (!MayModerate) return;

        Ask();
        Status.Take(Connection, Describe);
    }

    /// <summary>
    /// Asks the server for the players and the bans, once every <see cref="AskEvery"/>.
    /// </summary>
    void Ask()
    {
        if (Connection is not { } connection || (_askedAt != 0 && Stopwatch.GetElapsedTime(_askedAt) < AskEvery)) return;

        _askedAt = Stopwatch.GetTimestamp();
        connection.AskHostPlayers();
        connection.AskHostBans();
        connection.AskHostWarnings();
    }

    #endregion

    #region Actions

    /// <summary>
    /// An event of the Faithful window: a row picked, a button, a box typed in, or a click on the backdrop. One on the bans or the warnings, or on
    /// the backdrop, leaves the player selected.
    /// </summary>
    public void Action(MyGuiEvent e)
    {
        if (!MayModerate && e.Widget is not ("CancelButton" or "PublicPlayers" or "MuteVoiceButton" or "IgnoreButton")) return;
        if (e.Action != "text" && e.Widget != Backdrop) player.InterfaceSounds.Sound("General_Click");
        if (e.Widget is Backdrop or "BansList" or SearchBox or "UnbanButton" or "WarningsList") Deselect();

        switch (e.Widget)
        {
            case "CancelButton": Close(); break;
            case "PlayersList" or "PublicPlayers" when e.Action == "select": _player = e.Text; break;
            case "BansList" when e.Action == "select": _ban = e.Text; break;
            case "WarnButton": WarnSelected(); break;
            case "MuteVoiceButton": ToggleVoiceMuteSelected(); break;
            case "IgnoreButton": ToggleIgnoreSelected(); break;
            case "KickButton": KickSelected(); break;
            case "MuteButton": ToggleMuteSelected(); break;
            case "AdminButton": ToggleAdminSelected(); break;
            case "DurationPrev" or "DurationNext": StepDuration(e.Widget == "DurationNext" ? 1 : -1); break;
            case "BanButton": BanSelected(); break;
            case "GivePrev" or "GiveNext": Recovery.Step(e.Widget == "GiveNext" ? 1 : -1); break;
            case "GiveButton": GiveSelected(); break;
            case "OwnerButton":
                MakeOwner();
                break;
            case "UnbanButton": UnbanSelected(); break;
        }
    }

    /// <summary>
    /// Whether <paramref name="p"/> is this client's own seat.
    /// </summary>
    internal bool IsOwnSeat(HostPlayer p) => Connection?.Welcome?.Seat == p.Seat;

    /// <summary>
    /// Whether <paramref name="p"/> is locally muted in proximity voice chat.
    /// </summary>
    internal bool IsVoiceMuted(HostPlayer p) => player.Voice.IsSeatMuted(p.Seat);

    /// <summary>
    /// Whether <paramref name="p"/> is locally ignored in chat and proximity voice.
    /// </summary>
    internal bool IsIgnored(HostPlayer p) => player.Chat.Log.IsIgnoredName(p.Name);

    /// <summary>
    /// Whether <paramref name="p"/> has muted their own microphone or disabled proximity voice chat.
    /// </summary>
    internal bool IsRemoteVoiceMuted(HostPlayer p)
    {
        foreach (var seat in player.Session.CurrentSnapshot.Players)
        {
            if (seat.Seat == p.Seat) return seat.VoiceMuted;
        }

        return false;
    }

    /// <summary>
    /// Whether proximity voice chat is enabled on the current server.
    /// </summary>
    internal bool VoiceServerEnabled => player.Voice.ServerEnabled;

    /// <summary>
    /// Locally mutes or unmutes the selected remote player in proximity voice chat.
    /// </summary>
    internal void ToggleVoiceMuteSelected()
    {
        if (SelectedPlayer is not { } p) return;

        ToggleVoiceMute(p);
    }

    /// <summary>
    /// Locally mutes or unmutes remote player <paramref name="p"/> in proximity voice chat.
    /// </summary>
    internal void ToggleVoiceMute(HostPlayer p)
    {
        if (IsOwnSeat(p)) return;

        player.Voice.ToggleSeatMute(p.Seat, p.Name);
    }

    /// <summary>
    /// Locally ignores or unignores the selected remote player (muting both chat and proximity voice).
    /// </summary>
    internal void ToggleIgnoreSelected()
    {
        if (SelectedPlayer is not { } p) return;

        ToggleIgnore(p);
    }

    /// <summary>
    /// Locally ignores or unignores remote player <paramref name="p"/> (muting both chat and proximity voice).
    /// </summary>
    internal void ToggleIgnore(HostPlayer p)
    {
        if (IsOwnSeat(p)) return;

        if (IsIgnored(p)) player.Chat.Log.Unignore(p.Name);
        else player.Chat.Log.Ignore(p.Name);
    }

    /// <summary>
    /// Selects the player whose identity is <paramref name="playerId"/>.
    /// </summary>
    internal void SelectPlayer(string playerId) => _player = playerId;

    /// <summary>
    /// Leaves the player selected: the warnings list shows everyone's again.
    /// </summary>
    internal void Deselect() => _player = "";

    /// <summary>
    /// Selects the ban of the identity <paramref name="playerId"/>.
    /// </summary>
    internal void SelectBan(string playerId) => _ban = playerId;

    /// <summary>
    /// Chooses the ban's length <paramref name="delta"/> places on, round the list.
    /// </summary>
    internal void StepDuration(int delta) => _duration = (_duration + delta + Durations.Length) % Durations.Length;

    /// <summary>
    /// Kick, asked first, for the player selected.
    /// </summary>
    internal void KickSelected()
    {
        if (SelectedPlayer is not { IsHost: false, Connected: true } p) return;

        player.Confirm("Kick", Loc.Tr("Kick {1}? They cannot rejoin for 10 minutes.", p.Name), () => Request(HostRequestKind.Kick, p.PlayerId));
    }

    /// <summary>
    /// Mute (for the chosen duration, asked first) or Unmute when muted, for the player selected.
    /// </summary>
    internal void ToggleMuteSelected()
    {
        if (SelectedPlayer is not { IsHost: false } p) return;
        if (p.Muted)
        {
            Request(HostRequestKind.Unmute, p.PlayerId);
            return;
        }

        int minutes = Durations[_duration];
        string text = minutes == 0
            ? Loc.Tr("Mute {1} for good? They cannot chat or speak until unmuted.", p.Name)
            : Loc.Tr("Mute {1} for {2}? They cannot chat or speak until the mute ends or is lifted.", p.Name, DurationName);
        string request = RconCommands.MutePayload(p.PlayerId, minutes);
        player.Confirm("Mute", text, () => Request(HostRequestKind.Mute, request));
    }

    /// <summary>
    /// Whether this moderator may grant or remove admin access for <paramref name="target"/> (never the host or their own seat).
    /// </summary>
    internal bool CanToggleAdmin(HostPlayer? target) => target is { IsHost: false } && !IsOwnSeat(target);

    /// <summary>
    /// Grants or removes admin access for the player selected, asked first.
    /// </summary>
    internal void ToggleAdminSelected()
    {
        if (SelectedPlayer is not { } p || !CanToggleAdmin(p)) return;

        if (p.IsAdmin)
        {
            player.Confirm("Remove admin", Loc.Tr("Remove admin access from {1}?", p.Name),
                () => Request(HostRequestKind.RevokeAdmin, p.PlayerId));
        }
        else
        {
            player.Confirm("Make admin", Loc.Tr("Make {1} an admin? They can use moderation tools and cheats.", p.Name),
                () => Request(HostRequestKind.GrantAdmin, p.PlayerId));
        }
    }

    /// <summary>
    /// Ban, asked first, for the player selected: the reason typed and the length chosen.
    /// </summary>
    internal void BanSelected()
    {
        if (SelectedPlayer is not { IsHost: false } p) return;

        int minutes = Durations[_duration];
        string reason = Reason.Trim();
        string text = minutes == 0
            ? Loc.Tr("Ban {1} for good? They cannot rejoin until the ban is lifted.", p.Name)
            : Loc.Tr("Ban {1} for {2}? They cannot rejoin until the ban ends or is lifted.", p.Name, DurationName);
        string request = p.PlayerId + "\n" + minutes.ToString(CultureInfo.InvariantCulture) + "\n" + reason;
        player.Confirm("Ban", text, () => Request(HostRequestKind.Ban, request));
    }

    /// <summary>
    /// Whether Warn can be pressed: a player selected who is not the host, and a reason typed.
    /// </summary>
    internal bool MayWarn => SelectedPlayer is { IsHost: false } && Reason.Trim().Length > 0;

    /// <summary>
    /// Warn, asked first, for the player selected with the reason typed: the player is shown it until they confirm it.
    /// </summary>
    internal void WarnSelected()
    {
        if (!MayWarn || SelectedPlayer is not { } p) return;

        string reason = Reason.Trim();
        string text = Loc.Tr("Warn {1}? A window shows them the warning until they confirm it.", p.Name);
        player.Confirm("Warn", text, () => Request(HostRequestKind.Warn, p.PlayerId + "\n" + reason));
    }

    /// <summary>
    /// Unban, asked first, for the ban selected.
    /// </summary>
    internal void UnbanSelected()
    {
        if (SelectedBan is not { } ban) return;

        player.Confirm("Unban", Loc.Tr("Lift the ban of {1}? They can join again at once.", BanName(ban)),
            () => Request(HostRequestKind.Unban, ban.PlayerId));
    }

    /// <summary>
    /// The connected member and current faction the host can select for ownership recovery. Waiting players have no seat yet.
    /// </summary>
    internal (HostPlayer Player, HumanFactionView Faction)? OwnershipTarget
    {
        get
        {
            if (!IsHost || SelectedPlayer is not { Connected: true, Seat: > 0 } target) return null;

            var snapshot = player.Session.CurrentSnapshot;
            var seat = snapshot.Players.FirstOrDefault(p => p.Seat == target.Seat);
            if (seat.Seat == 0 || seat.Away || seat.Role == FactionRole.Owner) return null;

            var faction = snapshot.HumanFactions.FirstOrDefault(f => f.Index == seat.Faction);
            return faction.Id is null ? null : (target, faction);
        }
    }

    /// <summary>
    /// Confirms the player and faction together so a later selection change cannot redirect the transfer.
    /// </summary>
    internal void MakeOwner()
    {
        if (OwnershipTarget is not { } target) return;

        var (recipient, faction) = target;
        string name = player.ShownFactionName(faction.Index) ?? faction.Id;
        string text = Loc.Tr("Make {1} the owner of {2}? The previous owner becomes a leader.", recipient.Name, name);
        string request = recipient.PlayerId + "\n" + faction.Id;
        player.Confirm("Make owner", text, () => Request(HostRequestKind.RecoverOwnership, request));
    }

    /// <summary>
    /// Gives the faction chosen in the recovery to the player selected, asked first: they play it from then on.
    /// </summary>
    internal void GiveSelected()
    {
        if (SelectedPlayer is not { } p || Recovery.Chosen is not { } faction) return;

        string text = Loc.Tr("Give {1} to {2}? They play it from now on; the faction they play now keeps its characters.", Recovery.ChosenName, p.Name);
        player.Confirm("Give", text, () => Request(HostRequestKind.GiveFaction, p.PlayerId + "\n" + faction.Id));
    }

    /// <summary>
    /// Sends a host request; the answer comes back as the status.
    /// </summary>
    void Request(HostRequestKind kind, string text) => Status.Request(Connection, kind, text);

    #endregion
}
