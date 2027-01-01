using System.Globalization;
using Meitou.Data.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;

namespace Meitou.Game.Ui;

/// <summary>
/// The content of the overview's Clan tab (docs/simulation.md "Players", <b>Engine</b>, Meitou only), in both UI modes (the faithful tab,
/// <see cref="ClanTab"/>, and the Meitou UI draw its <see cref="Lines"/> and <see cref="LeaveLines"/> and hand their presses to
/// <see cref="Press"/>), shown while the session has more than one seat: the faction the viewer plays and its players, the Leave faction flow
/// (<see cref="ClanLeavePanel"/>) for a faction shared with others, the invitations the viewer holds (Accept, Decline, bringing the selected
/// characters when ticked), the other players to invite (found through a search box by player or faction name; also invited from another player's
/// character's menu, <see cref="InviteVerbs"/>); and in any mode the property
/// offers made to or by the viewer's faction (Accept, Decline, Withdraw; docs/simulation.md "Property transfer"). It reads the snapshot
/// (<see cref="WorldSnapshot.Players"/>, <see cref="SeatView.Mode"/>, <see cref="SeatView.Invites"/>, <see cref="SeatView.PropertyOffers"/>), so it
/// works on a replica as in a world, and its buttons send <see cref="ClanCommand"/>s and <see cref="PropertyCommand"/>s; the server's world decides
/// and posts what it refuses.
/// </summary>
sealed class ClanSection(PlayerInterface player)
{
    #region Constants and state

    /// <summary>
    /// The name edit box's widget name in the overview layout.
    /// </summary>
    internal const string NameBox = "ClanNameText";

    /// <summary>
    /// The invite search box's widget name in the overview layout.
    /// </summary>
    internal const string SearchBox = "ClanSearchText";

    /// <summary>
    /// The Leave faction picker's search box's widget name in the overview layout.
    /// </summary>
    internal const string LeaveSearchBox = "ClanLeaveSearchText";

    /// <summary>
    /// The prefix of the buttons' actions; the verb and the seat follow ("clan:invite:3").
    /// </summary>
    const string ActionPrefix = "clan:";

    /// <summary>
    /// Leave faction picker shared by the two overview layouts.
    /// </summary>
    readonly ClanLeavePanel _leave = new(player);

    /// <summary>
    /// The most other players listed to invite (of those the search matches) and the most invitations listed.
    /// </summary>
    const int MaxInviteRows = 5, MaxInvitations = 5;

    /// <summary>
    /// The most property offers listed.
    /// </summary>
    const int MaxOffers = 3;

    /// <summary>
    /// Wire cap on how many characters a clan leave or accept command may carry (<c>CommandGuards.MaxMovers</c>).
    /// </summary>
    internal const int MaxWireMovers = 64;

    /// <summary>
    /// The width of a row's button, a share of the row.
    /// </summary>
    internal const float ButtonShare = 0.4f;

    /// <summary>
    /// The text of the line the name box stands on: one character, so the line keeps its label column and its button its share of the row.
    /// </summary>
    internal const string BoxLabel = " ";

    /// <summary>
    /// What the search box holds: the players to invite are those whose name or faction's name contains it.
    /// </summary>
    internal string Search { get; set; } = "";

    #endregion

    #region Content

    /// <summary>
    /// The lines the edit boxes stand on in <see cref="Lines"/>: the clan name box's and the invite search box's, -1 for none.
    /// </summary>
    internal readonly record struct BoxLines(int Name, int Search)
    {
        /// <summary>
        /// No edit box.
        /// </summary>
        public static BoxLines None => new(-1, -1);
    }

    /// <summary>
    /// Show a selected shop counter in the standalone trade window.
    /// </summary>
    internal void Shop(string site) => player.Exchange.Open(-1, site);

    /// <summary>
    /// Whether the section shows: Clans mode with more than one player.
    /// </summary>
    internal static bool Shown(WorldSnapshot snapshot) =>
        snapshot.Viewer.Mode == PlayerMode.FreeClans && snapshot.Players.Count >= 2;

    /// <summary>
    /// Whether the Leave faction picker is currently shown in place of the regular Clan tab.
    /// </summary>
    internal bool IsLeaving => _leave.IsActive(player.Session.CurrentSnapshot);

    /// <summary>
    /// The clan's lines; <paramref name="boxes"/> are the ones the edit boxes stand on. A line with an action is a button pressed through
    /// <see cref="Press"/>.
    /// </summary>
    internal List<PlayerInterface.HudLine> Lines(WorldSnapshot snapshot, out BoxLines boxes)
    {
        var viewer = snapshot.Viewer;
        if (_leave.IsActive(snapshot))
        {
            var leaveLines = _leave.LeftLines(snapshot, ActionPrefix, out int leaveName);
            boxes = new(leaveName, -1);
            return leaveLines;
        }

        var lines = new List<PlayerInterface.HudLine> { new(Loc.Tr("---Faction members---"), "", PlayerInterface.GreyColour) };
        lines.Add(new(Loc.Tr("Your faction"), FactionLabel(viewer.Faction)));
        AddMembers(lines, snapshot);
        AddPropertyOffers(lines, snapshot);

        boxes = BoxLines.None;
        if (viewer.Mode != PlayerMode.FreeClans)
        {
            lines.Add(new(Loc.Tr("Multiple player factions require Clans mode."), "", PlayerInterface.GreyColour));
            return lines;
        }

        AddLeave(lines, snapshot);
        AddInvitations(lines, snapshot);
        boxes = new(-1, AddInvitable(lines, snapshot));

        return lines;
    }

    /// <summary>
    /// The Leave faction character picker's lines while leaving, none otherwise; <paramref name="searchLine"/> is the one their search box stands on,
    /// -1 for none. A line with an action is a button pressed through <see cref="Press"/>.
    /// </summary>
    internal List<PlayerInterface.HudLine> LeaveLines(WorldSnapshot snapshot, out int searchLine)
    {
        searchLine = -1;
        return _leave.IsActive(snapshot) ? _leave.RightLines(snapshot, ActionPrefix, out searchLine) : [];
    }

    /// <summary>
    /// What the Leave faction picker's search box holds.
    /// </summary>
    internal string LeaveSearch
    {
        get => _leave.Search;
        set => _leave.Search = value;
    }

    /// <summary>
    /// The players of the viewer's faction, each with their role (docs/simulation.md "Ownership and leadership"); for the owner, Promote on a member
    /// and Demote on a leader.
    /// </summary>
    static void AddMembers(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot)
    {
        var viewer = snapshot.Viewer;
        bool owner = OwnsFaction(snapshot);
        lines.Add(new(Loc.Tr("---Players---"), "", PlayerInterface.GreyColour));
        foreach (var member in snapshot.Players.Where(p => p.Faction == viewer.Faction))
        {
            string label = PlayerLabel(member) + " | " + RoleName(member.Role);
            string seat = member.Seat.ToString(CultureInfo.InvariantCulture);
            if (!owner || member.Seat == viewer.SeatId || member.Role == FactionRole.Owner)
            {
                lines.Add(new(label, ""));
                continue;
            }

            if (member.Role == FactionRole.Leader)
                lines.Add(new(label, Loc.Tr("Demote"), Action: ActionPrefix + "demote:" + seat, ButtonWidth: 0.3f,
                    Tooltip: Loc.Tr("Make this player a member again: they can no longer lead diplomacy, invite players or assign squad control.")));
            else
                lines.Add(new(label, Loc.Tr("Promote"), Action: ActionPrefix + "promote:" + seat, ButtonWidth: 0.3f,
                    Tooltip: Loc.Tr("Make this player a leader: leaders can declare war, make alliances, invite players and assign squad control.")));

            lines.Add(new(BoxLabel, Loc.Tr("Make owner"), Action: ActionPrefix + "owner:" + seat, ButtonWidth: 0.3f,
                Tooltip: Loc.Tr("Transfer faction ownership to this player; you become a leader.")));
            if (viewer.Mode == PlayerMode.FreeClans && member.Seat != 0)
                lines.Add(new(BoxLabel, Loc.Tr("Kick"), Action: ActionPrefix + "kick:" + seat, ButtonWidth: 0.3f,
                    Tooltip: Loc.Tr("Remove this player from your faction into a new faction of their own.")));
        }

        int unseated = SquadPanel.UnseatedMembersOf(snapshot, viewer.Faction);
        if (unseated > 0) lines.Add(new(UnseatedLabel, unseated.ToString(CultureInfo.InvariantCulture), PlayerInterface.GreyColour));
    }

    /// <summary>
    /// What the member lists call the players without a seat yet (<see cref="SquadPanel.UnseatedMembersOf"/>), before their number: the server knows
    /// no name of theirs.
    /// </summary>
    internal static string UnseatedLabel => Loc.Tr("Not online since the server started");

    /// <summary>
    /// Whether the viewer owns its faction (its seat's role in <see cref="WorldSnapshot.Players"/>).
    /// </summary>
    internal static bool OwnsFaction(WorldSnapshot snapshot) => RoleOf(snapshot, snapshot.Viewer.SeatId) == FactionRole.Owner;

    /// <summary>
    /// Whether the viewer may control <paramref name="squad"/> of its faction: the owner unless they stepped back from it, the host's
    /// seat always when another player owns the faction, any other player when the squad is open to them. The one way for the interface to ask what
    /// the server's <c>PlayerSeat.MayControl</c> answers.
    /// </summary>
    internal static bool ViewerControls(WorldSnapshot snapshot, SquadView squad)
    {
        int seat = snapshot.Viewer.SeatId;
        bool owns = OwnsFaction(snapshot);
        return seat == 0 && !owns || squad.ControlledBy(seat, owns);
    }

    /// <summary>
    /// The players the control ticks of <paramref name="squad"/> name (both UI styles) when the viewer leads the faction: the viewer first, then
    /// the faction's others; none otherwise. Leaders who do not own the faction cannot change the owner's control (and seat 0 cannot toggle itself
    /// when another player owns the faction), so those rows are omitted. A solo seated owner has ticks only while the squad has offline controllers
    /// or they stepped back from it, so they can take it up again.
    /// </summary>
    internal static List<SeatListing> ControlMembers(WorldSnapshot snapshot, SquadView squad)
    {
        if (!LeadsFaction(snapshot)) return [];

        var viewer = snapshot.Viewer;
        bool owns = OwnsFaction(snapshot);
        int factionPlayers = 0;
        var members = new List<SeatListing>();
        foreach (var p in snapshot.Players)
        {
            if (p.Faction != viewer.Faction) continue;

            factionPlayers++;
            if (!owns && (p.Role == FactionRole.Owner || p.Seat == viewer.SeatId && viewer.SeatId == 0)) continue;

            members.Add(p);
        }

        // The viewer first (true sorts last, so descending); the rest keep their order.
        var ordered = members
            .OrderByDescending(p => p.Seat == viewer.SeatId)
            .ToList();
        bool show = factionPlayers > 1 || squad.OfflineControllers > 0 || (owns ? squad.OwnerSteppedBack : !ViewerControls(snapshot, squad));
        return show ? ordered : [];
    }

    /// <summary>
    /// Whether <paramref name="member"/>, of the squad's faction, may control <paramref name="squad"/>: what their control tick shows.
    /// </summary>
    internal static bool MemberControls(SquadView squad, SeatListing member) =>
        squad.ControlledBy(member.Seat, member.Role == FactionRole.Owner);

    /// <summary>
    /// Whether the viewer leads the faction for invitations, squad control, diplomacy and property transfers, matching the server's
    /// <c>Leadership.Leads</c>.
    /// </summary>
    internal static bool LeadsFaction(WorldSnapshot snapshot) =>
        snapshot.Viewer.SeatId == 0 || RoleOf(snapshot, snapshot.Viewer.SeatId) != FactionRole.Member;

    /// <summary>
    /// The role of seat <paramref name="seat"/>'s player in its faction, as the snapshot lists it.
    /// </summary>
    static FactionRole RoleOf(WorldSnapshot snapshot, int seat) => snapshot.Players.FirstOrDefault(p => p.Seat == seat).Role;

    /// <summary>
    /// How a role is named.
    /// </summary>
    static string RoleName(FactionRole role) => role switch
    {
        FactionRole.Owner => Loc.Tr("Owner"),
        FactionRole.Leader => Loc.Tr("Leader"),
        _ => Loc.Tr("Member"),
    };

    /// <summary>
    /// Leave, for a faction the viewer shares with another seat (the host's seat never leaves).
    /// </summary>
    static void AddLeave(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot)
    {
        if (!ClanLeavePanel.CanLeave(snapshot)) return;

        lines.Add(new("", Loc.Tr("Leave faction"), Action: ActionPrefix + "leave",
            Tooltip: Loc.Tr("Leave this faction and choose which characters to take into a new faction of your own.")));
    }

    /// <summary>
    /// The invitations the viewer holds: a row each with Accept and Decline.
    /// </summary>
    void AddInvitations(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot)
    {
        var viewer = snapshot.Viewer;
        var held = viewer.Invites.Where(i => i.To == viewer.SeatId && i.Expires > snapshot.Tick).Take(MaxInvitations).ToList();
        if (held.Count == 0) return;

        bool solo = IsSolo(snapshot);
        string acceptTip = solo
            ? Loc.Tr("Merge into this faction, combining all your characters, cats, properties and research (replaces your own allies and coalition).")
            : Loc.Tr("Choose which characters to bring into this faction.");

        lines.Add(new(Loc.Tr("---Invitations---"), "", PlayerInterface.GreyColour));
        foreach (var invite in held)
        {
            string from = invite.From.ToString(CultureInfo.InvariantCulture);
            lines.Add(new(SeatLabel(snapshot, invite.From) + " | " + FactionLabel(invite.Faction), Loc.Tr("Accept"),
                Action: ActionPrefix + "accept:" + from, ButtonWidth: 0.3f, Tooltip: acceptTip)
            {
                OfferRemaining = OfferCountdown.Remaining(player, invite.Expires, ClanInvites.LifeSeconds),
            });
            lines.Add(new(BoxLabel, Loc.Tr("Decline"), Action: ActionPrefix + "decline:" + from, ButtonWidth: 0.3f));
        }
    }

    /// <summary>
    /// Whether the viewer is the sole player of their current faction.
    /// </summary>
    internal static bool IsSolo(WorldSnapshot snapshot) =>
        SquadPanel.HumanMembersOf(snapshot, snapshot.Viewer.Faction) <= 1
        && snapshot.Players.Count(p => p.Faction == snapshot.Viewer.Faction) <= 1;

    /// <summary>
    /// Accepts <paramref name="invite"/>: asks for confirmation when solo (bringing all characters and assets automatically), or opens the two-column
    /// character picker on the Clan tab when leaving a shared faction.
    /// </summary>
    internal void AcceptInvite(WorldSnapshot snapshot, ClanInvite invite)
    {
        if (IsSolo(snapshot))
        {
            ConfirmSoloJoin(invite);
            return;
        }

        _leave.OpenAccept(snapshot, invite);
        player.FaithfulScreens.SetText("overview", LeaveSearchBox, "");
        player.FaithfulScreens.Open("overview");
        player.FaithfulScreens.SetTab("overview", "TabsMain", ClanTab.Index);
    }

    /// <summary>
    /// Opens a confirmation dialog before merging a solo player's faction into <paramref name="invite"/>'s target faction.
    /// </summary>
    void ConfirmSoloJoin(ClanInvite invite)
    {
        string body = Loc.Tr(
            "Join {1}? All your characters, cats, properties and research will be merged into this faction, and your current allies and coalition settings will be lost. To keep your own faction, offer an alliance or form a coalition instead.",
            FactionLabel(invite.Faction));
        player.Confirm("Join faction", body, () => SendAccept(invite.From), yes: "Join", cancel: "Cancel");
    }

    /// <summary>
    /// Sends <see cref="ClanAcceptCommand"/> for <paramref name="fromSeat"/> if the viewer is still solo.
    /// </summary>
    void SendAccept(int fromSeat)
    {
        var snap = player.Session.CurrentSnapshot;
        if (!IsSolo(snap)) return;

        player.Say(new ClanAcceptCommand(fromSeat, []) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// The property offers of the viewer's faction (docs/simulation.md "Property transfer"): one made to it with Accept and Decline, the preview of
    /// what it includes as the tooltip; one it made with Withdraw. In any mode: a gift needs only another human faction.
    /// </summary>
    void AddPropertyOffers(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot)
    {
        var viewer = snapshot.Viewer;
        var open = viewer.PropertyOffers.Where(o => o.Expires > snapshot.Tick).Take(MaxOffers).ToList();
        if (open.Count == 0) return;

        lines.Add(new(Loc.Tr("---Property offers---"), "", PlayerInterface.GreyColour));
        foreach (var offer in open)
        {
            string id = offer.Id.ToString(CultureInfo.InvariantCulture);
            string preview = Building.PropertyGifts.PreviewText(offer.Preview);
            float remaining = OfferCountdown.Remaining(player, offer.Expires, PropertyOffers.LifeSeconds);

            if (offer.To != viewer.Faction)
            {
                lines.Add(new(offer.Name + " > " + FactionLabel(offer.To), Loc.Tr("Withdraw"), Action: ActionPrefix + "property-cancel:" + id,
                    ButtonWidth: 0.3f, Tooltip: preview) { OfferRemaining = remaining });
                continue;
            }

            lines.Add(new(FactionLabel(offer.From) + " | " + offer.Name, Loc.Tr("Accept"), Action: ActionPrefix + "property-accept:" + id,
                ButtonWidth: 0.3f, Tooltip: preview) { OfferRemaining = remaining });
            lines.Add(new(BoxLabel, Loc.Tr("Decline"), Action: ActionPrefix + "property-decline:" + id, ButtonWidth: 0.3f));
        }
    }

    /// <summary>
    /// The other players the viewer can invite: the search box's line, then those it matches, each with an Invite button (Invited once the viewer
    /// asked), at most <see cref="MaxInviteRows"/> and a line saying how many more match. The search box's line, -1 when nobody can be invited.
    /// </summary>
    int AddInvitable(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot)
    {
        if (!LeadsFaction(snapshot)) return -1;

        var others = snapshot.Players.Where(p => Invitable(snapshot.Viewer, p)).ToList();
        if (others.Count == 0) return -1;

        lines.Add(new(Loc.Tr("---Invite a player---"), "", PlayerInterface.GreyColour));
        int searchLine = lines.Count;
        lines.Add(new(BoxLabel, ""));

        var matches = others.Where(Matches).ToList();
        foreach (var other in matches.Take(MaxInviteRows)) AddInviteRow(lines, snapshot, other);

        if (matches.Count == 0) lines.Add(new(Loc.Tr("No player matches the search."), "", PlayerInterface.GreyColour));
        else if (matches.Count > MaxInviteRows)
            lines.Add(new(Loc.Tr("{1} more: search to find them.", matches.Count - MaxInviteRows), "", PlayerInterface.GreyColour));

        return searchLine;
    }

    /// <summary>
    /// The row of player <paramref name="other"/>: its name and faction, Invite (Invited once the viewer asked).
    /// </summary>
    void AddInviteRow(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot, SeatListing other)
    {
        long expires = InviteExpiry(snapshot, other.Seat);
        bool asked = expires > snapshot.Tick;
        string label = PlayerLabel(other) + " | " + FactionLabel(other.Faction);
        string seat = other.Seat.ToString(CultureInfo.InvariantCulture);
        string action = (asked ? "withdraw:" : "invite:") + seat;
        lines.Add(new(label, asked ? Loc.Tr("Withdraw") : Loc.Tr("Invite"), Action: ActionPrefix + action, ButtonWidth: 0.3f,
            Tooltip: asked
                ? Loc.Tr("Withdraw your pending invitation.")
                : Loc.Tr("Invite this player to merge into your faction (shared cats, bases, research and squads). Use Allies or a Coalition to cooperate without merging."))
        {
            OfferRemaining = OfferCountdown.Remaining(player, expires, ClanInvites.LifeSeconds),
        });
    }

    /// <summary>
    /// Whether <paramref name="seat"/>'s player name or its faction's name contains the search text (any, when it is empty).
    /// </summary>
    bool Matches(SeatListing seat) => Matches(Search, PlayerLabel(seat)) || Matches(Search, FactionLabel(seat.Faction));

    /// <summary>
    /// Whether <paramref name="text"/> contains search box text <paramref name="search"/>, trimmed and in any case (any text, when it is empty): the
    /// test of the tab's search boxes.
    /// </summary>
    internal static bool Matches(string search, string text)
    {
        string query = search.Trim();
        return query.Length == 0 || text.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    #endregion

    #region Invitations from a character's menu

    /// <summary>
    /// The context menu rows that invite the player of <paramref name="target"/>, a character of another human faction, to the viewer's faction in
    /// the free clans mode (docs/simulation.md "Players", Meitou only): Invite to Faction, or with several players in that faction one row naming
    /// each. Only owners and leaders invite, while every member can trade with another faction.
    /// </summary>
    internal List<(string Caption, Action Give)> InviteVerbs(CharacterSnapshot target)
    {
        var snapshot = player.Session.CurrentSnapshot;
        var viewer = snapshot.Viewer;
        if (viewer.Mode != PlayerMode.FreeClans || !target.IsPlayer || target.Body is { Dead: true }) return [];

        var seats = LeadsFaction(snapshot)
            ? snapshot.Players.Where(p => p.Faction == target.Faction && Invitable(viewer, p)).ToList()
            : [];
        var verbs = seats.Select(seat => InviteVerb(snapshot, seat, seats.Count == 1)).ToList();

        if (target.Faction != viewer.Faction)
            verbs.Insert(0, (Loc.Tr("Trade"), () => player.Exchange.Open(target.Faction, "")));

        return verbs;
    }

    /// <summary>
    /// The row inviting <paramref name="seat"/>: Invite to Faction when it is the only player of its faction (<paramref name="alone"/>; English,
    /// as the other rows, so the mods' row overrides see it so and the menu translates it), else naming it.
    /// </summary>
    (string Caption, Action Give) InviteVerb(WorldSnapshot snapshot, SeatListing seat, bool alone)
    {
        string caption = alone ? "Invite to Faction" : Loc.Tr("Invite {1} to Faction", PlayerLabel(seat));
        string action = ActionPrefix + "invite:" + seat.Seat.ToString(CultureInfo.InvariantCulture);
        return ContextMenuWindow.Faction(
            player.ContextMenuWindow.Available(caption, () => Press(action, ""), InviteExpiry(snapshot, seat.Seat) <= snapshot.Tick));
    }

    /// <summary>
    /// Whether the viewer can invite <paramref name="seat"/>: it plays another faction and is not the host's seat (which keeps its faction).
    /// </summary>
    static bool Invitable(SeatView viewer, SeatListing seat) => seat.Faction != viewer.Faction && seat.Seat != 0;

    /// <summary>
    /// Expiry of the viewer's invitation to <paramref name="seat"/>, or zero.
    /// </summary>
    static long InviteExpiry(WorldSnapshot snapshot, int seat)
    {
        var viewer = snapshot.Viewer;
        return viewer.Invites.FirstOrDefault(i => i.From == viewer.SeatId && i.To == seat && i.Expires > snapshot.Tick).Expires;
    }

    #endregion

    #region Names

    /// <summary>
    /// The name of faction <paramref name="index"/> as the interface shows it.
    /// </summary>
    string FactionLabel(int index) => player.ShownFactionName(index) ?? "";

    /// <summary>
    /// How a seat is named: its player's id, else its number.
    /// </summary>
    static string PlayerLabel(SeatListing seat) => seat.Name;

    /// <summary>
    /// <see cref="PlayerLabel"/> of seat <paramref name="seat"/> in <paramref name="snapshot"/>.
    /// </summary>
    static string SeatLabel(WorldSnapshot snapshot, int seat) =>
        snapshot.Players.FirstOrDefault(p => p.Seat == seat) is { } found ? PlayerLabel(found) : PlayerSeat.NameOf(null, seat);

    #endregion

    #region Presses

    /// <summary>
    /// A press of one of the section's buttons in the overview layout: sends the command it stands for; founding empties the name box. Typing in
    /// the search boxes changes <see cref="Search"/> and <see cref="LeaveSearch"/>.
    /// </summary>
    internal void Action(MyGuiEvent e)
    {
        if (e.Widget == SearchBox && e.Action == "text") Search = e.Text;
        if (e.Widget == LeaveSearchBox && e.Action == "text") LeaveSearch = e.Text;
        if (!e.Action.StartsWith(ActionPrefix, StringComparison.Ordinal)) return;

        if (Press(e.Action, player.FaithfulScreens.GetText("overview", NameBox))) player.FaithfulScreens.SetText("overview", NameBox, "");
    }

    /// <summary>
    /// A press of the line whose action is <paramref name="action"/>: sends the command it stands for, a clan founded under
    /// <paramref name="clanName"/> (empty: the server names it). True when it founded a clan, so the caller empties its name box.
    /// </summary>
    internal bool Press(string action, string clanName)
    {
        if (!action.StartsWith(ActionPrefix, StringComparison.Ordinal)) return false;

        string[] parts = action[ActionPrefix.Length..].Split(':');

        // The seat, or the property offer, the action names (-1: none).
        int number = parts.Length > 1 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : -1;
        long tick = player.Session.CommandTick;

        switch (parts[0])
        {
            case "leave" when parts.Length > 1:
                bool done = _leave.Press(parts, clanName, tick);
                if (done) player.FaithfulScreens.SetText("overview", LeaveSearchBox, "");
                return done;
            case "leave":
                _leave.Open(player.Session.CurrentSnapshot);
                player.FaithfulScreens.SetText("overview", LeaveSearchBox, "");
                break;
            case "promote" when number >= 0:
                player.Say(new FactionRoleCommand(number, true) { Tick = tick });
                break;
            case "demote" when number >= 0:
                player.Say(new FactionRoleCommand(number, false) { Tick = tick });
                break;
            case "owner" when number >= 0:
                player.Say(new TransferOwnershipCommand(number) { Tick = tick });
                break;
            case "kick" when number >= 0:
                player.Say(new ClanKickCommand(number) { Tick = tick });
                break;
            case "invite" when number >= 0:
                player.Say(new ClanInviteCommand(number) { Tick = tick });
                break;
            case "withdraw" when number >= 0:
                player.Say(new ClanWithdrawInviteCommand(number) { Tick = tick });
                break;
            case "accept" when number >= 0:
                var snap = player.Session.CurrentSnapshot;
                var invite = snap.Viewer.Invites.FirstOrDefault(i => i.To == snap.Viewer.SeatId && i.From == number && i.Expires > snap.Tick);
                if (invite.Expires > snap.Tick) AcceptInvite(snap, invite);
                break;
            case "decline" when number >= 0:
                player.Say(new ClanDeclineCommand(number) { Tick = tick });
                break;
            case "property-accept" when OfferOf(number) is { } offer:
                player.Say(new PropertyAcceptCommand(offer.Id, offer.Property) { Tick = tick });
                break;
            case "property-decline" when number >= 0:
                player.Say(new PropertyDeclineCommand(number) { Tick = tick });
                break;
            case "property-cancel" when number >= 0:
                player.Say(new PropertyCancelCommand(number) { Tick = tick });
                break;
        }

        return false;
    }

    /// <summary>
    /// The property offer numbered <paramref name="id"/> the snapshot shows the viewer, or null.
    /// </summary>
    PropertyOffer? OfferOf(int id)
    {
        foreach (var offer in player.Session.CurrentSnapshot.Viewer.PropertyOffers)
        {
            if (offer.Id == id) return offer;
        }

        return null;
    }

    /// <summary>
    /// The characters to bring when accepting an invitation (capped at <see cref="MaxWireMovers"/>): the viewer's selected living characters, plus
    /// every remaining member of the viewer's squads when the viewer is the only player in their faction (so accepting from the invite banner or
    /// with nothing selected never orphans a solo player's characters).
    /// </summary>
    internal static List<CharacterId> CharactersToBring(WorldSnapshot snapshot)
    {
        var list = new List<CharacterId>();
        var seen = new HashSet<CharacterId>();
        foreach (var c in snapshot.Characters)
        {
            if (list.Count >= MaxWireMovers) return list;
            if (c.IsPlayer && c.Selected && c.Body is not { Dead: true } && seen.Add(c.Id)) list.Add(c.Id);
        }

        if (snapshot.Players.Count(p => p.Faction == snapshot.Viewer.Faction) > 1) return list;

        foreach (var squad in snapshot.PlayerSquads)
        {
            foreach (var id in squad.Members)
            {
                if (list.Count >= MaxWireMovers) return list;
                if (seen.Add(id)) list.Add(id);
            }
        }

        return list;
    }

    #endregion
}
