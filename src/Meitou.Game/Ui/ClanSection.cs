using System.Globalization;
using Meitou.Data.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Construction;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Player;

namespace Meitou.Game.Ui;

/// <summary>
/// The clan section of the Faction tab's information panel (docs/simulation.md "Players", <b>Engine</b>, Meitou only), in both UI modes (the Meitou
/// UI draws its <see cref="Lines"/> itself and hands its presses to <see cref="Press"/>), shown while the session has
/// more than one seat: the faction the viewer plays and its players, a name box and button to found a clan of the selected characters, the
/// invitations the viewer holds (Accept, Decline, bringing the selected characters when ticked), the other players to invite (found through a
/// search box by player or faction name; also invited from another player's character's menu, <see cref="InviteVerbs"/>) and Leave for a faction
/// shared with others, war and peace with the other clans (<see cref="DiplomacySection"/>); and in any mode the property offers made to or by the viewer's faction (Accept, Decline, Withdraw; docs/simulation.md
/// "Property transfer"). It reads the snapshot (<see cref="WorldSnapshot.Players"/>, <see cref="SeatView.Mode"/>, <see cref="SeatView.Invites"/>,
/// <see cref="SeatView.PropertyOffers"/>), so it works on a replica as in a world, and its buttons send <see cref="ClanCommand"/>s and
/// <see cref="PropertyCommand"/>s; the server's world decides and posts what it refuses.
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
    /// The prefix of the buttons' actions; the verb and the seat follow ("clan:invite:3").
    /// </summary>
    const string ActionPrefix = "clan:";

    /// <summary>
    /// The most other players listed to invite (of those the search matches) and the most invitations listed.
    /// </summary>
    const int MaxInviteRows = 5, MaxInvitations = 2;

    /// <summary>
    /// The most property offers listed.
    /// </summary>
    const int MaxOffers = 3;

    /// <summary>
    /// The width of a row's button, a share of the row.
    /// </summary>
    const float ButtonShare = 0.4f;

    /// <summary>
    /// The text of the line the name box stands on: one character, so the line keeps its label column and its button its share of the row.
    /// </summary>
    const string BoxLabel = " ";

    /// <summary>
    /// Whether an accepted invitation brings the selected characters (the tick under the invitations).
    /// </summary>
    bool _bring = true;

    /// <summary>
    /// Where the edit boxes were put into the overview layout (fractions of the information panel); put there again when the panel moves them.
    /// </summary>
    string? _boxPlace;

    /// <summary>
    /// What the search box holds: the players to invite are those whose name or faction's name contains it.
    /// </summary>
    internal string Search { get; set; } = "";

    /// <summary>
    /// The war and peace rows.
    /// </summary>
    readonly DiplomacySection _diplomacy = new(player);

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
    /// Adds the section over the information panel <paramref name="info"/> when the session has several players; the height it takes (the
    /// panel's other lines start below it), 0 when it is not shown.
    /// </summary>
    internal float AddContent(List<UiControl> controls, UiControl info, float scale)
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (!Shown(snapshot))
        {
            PutBoxes(info.Bounds, 0, 0, BoxLines.None);
            return 0;
        }

        var lines = Lines(snapshot, out var boxes);
        float row = 26 * scale, top = 0.03f * info.Bounds.Height;
        player.AddLines(controls, "FactionInfoPanel", lines, row, player.StandardPixels, top: top);
        PutBoxes(info.Bounds, top, row, boxes);

        return lines.Count * row + row / 2;
    }

    /// <summary>
    /// Whether the section shows: the session has more than one player.
    /// </summary>
    internal static bool Shown(WorldSnapshot snapshot) => snapshot.Players.Count >= 2;

    /// <summary>
    /// The section's lines; <paramref name="boxes"/> are the ones the edit boxes stand on. A line with an action is a button pressed through
    /// <see cref="Press"/>.
    /// </summary>
    internal List<PlayerInterface.HudLine> Lines(WorldSnapshot snapshot, out BoxLines boxes)
    {
        var viewer = snapshot.Viewer;
        var lines = new List<PlayerInterface.HudLine> { new(Loc.Tr("---Clan---"), "", PlayerInterface.GreyColour) };
        lines.Add(new(Loc.Tr("Your faction"), FactionLabel(viewer.Faction)));
        AddMembers(lines, snapshot);
        AddPropertyOffers(lines, snapshot);

        boxes = BoxLines.None;
        if (viewer.Mode != PlayerMode.FreeClans)
        {
            lines.Add(new(Loc.Tr("Clans need the free clans mode."), "", PlayerInterface.GreyColour));
            return lines;
        }

        lines.Add(new(Loc.Tr("Clan name"), "", PlayerInterface.GreyColour));
        int nameLine = lines.Count;
        lines.Add(new(BoxLabel, Loc.Tr("Found clan"), Action: ActionPrefix + "found", ButtonWidth: ButtonShare,
            Tooltip: Loc.Tr("Found a clan of the selected characters and play it.")));
        AddLeave(lines, snapshot);
        AddInvitations(lines, snapshot);
        boxes = new(nameLine, AddInvitable(lines, snapshot));
        _diplomacy.Add(lines, snapshot, ActionPrefix, BoxLabel);

        return lines;
    }

    /// <summary>
    /// The players of the viewer's faction, each with their role (docs/simulation.md "Ownership and leadership"); for the owner, Promote on a member
    /// and Demote on a leader.
    /// </summary>
    static void AddMembers(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot)
    {
        var viewer = snapshot.Viewer;
        bool owner = OwnsFaction(snapshot);
        lines.Add(new(Loc.Tr("---Members---"), "", PlayerInterface.GreyColour));
        foreach (var member in snapshot.Players.Where(p => p.Faction == viewer.Faction))
        {
            string label = PlayerLabel(member) + " | " + RoleName(member.Role);
            string seat = member.Seat.ToString(CultureInfo.InvariantCulture);
            if (!owner || member.Seat == viewer.SeatId || member.Role == FactionRole.Owner) lines.Add(new(label, ""));
            else if (member.Role == FactionRole.Leader)
                lines.Add(new(label, Loc.Tr("Demote"), Action: ActionPrefix + "demote:" + seat, ButtonWidth: 0.3f,
                    Tooltip: Loc.Tr("Make this player a member again: they can no longer declare war.")));
            else
                lines.Add(new(label, Loc.Tr("Promote"), Action: ActionPrefix + "promote:" + seat, ButtonWidth: 0.3f,
                    Tooltip: Loc.Tr("Make this player a leader: leaders can declare war.")));
        }
    }

    /// <summary>
    /// Whether the viewer owns its faction (its seat's role in <see cref="WorldSnapshot.Players"/>).
    /// </summary>
    internal static bool OwnsFaction(WorldSnapshot snapshot) => RoleOf(snapshot, snapshot.Viewer.SeatId) == FactionRole.Owner;

    /// <summary>
    /// The other players of the viewer's faction when the viewer owns it: the ones the squads' control ticks name (both UI styles); none otherwise.
    /// </summary>
    internal static List<SeatListing> ControlMembers(WorldSnapshot snapshot)
    {
        if (!OwnsFaction(snapshot)) return [];

        var viewer = snapshot.Viewer;
        return [.. snapshot.Players.Where(p => p.Faction == viewer.Faction && p.Seat != viewer.SeatId)];
    }

    /// <summary>
    /// Whether the viewer may declare war for its faction: its owner or a leader (the server's test is <c>Leadership.MayDeclareWar</c>).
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
        var viewer = snapshot.Viewer;
        if (viewer.SeatId == 0 || snapshot.Players.Count(p => p.Faction == viewer.Faction) < 2) return;

        lines.Add(new("", Loc.Tr("Leave faction"), Action: ActionPrefix + "leave",
            Tooltip: Loc.Tr("Leave this faction and found a clan of the selected characters.")));
    }

    /// <summary>
    /// The invitations the viewer holds: a row each with Accept and Decline, and the tick that brings the selected characters.
    /// </summary>
    void AddInvitations(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot)
    {
        var viewer = snapshot.Viewer;
        var held = viewer.Invites.Where(i => i.To == viewer.SeatId && i.Expires > snapshot.Tick).Take(MaxInvitations).ToList();
        if (held.Count == 0) return;

        lines.Add(new(Loc.Tr("---Invitations---"), "", PlayerInterface.GreyColour));
        foreach (var invite in held)
        {
            string from = invite.From.ToString(CultureInfo.InvariantCulture);
            lines.Add(new(SeatLabel(snapshot, invite.From) + " | " + FactionLabel(invite.Faction), Loc.Tr("Accept"),
                Action: ActionPrefix + "accept:" + from, ButtonWidth: 0.3f,
                Tooltip: Loc.Tr("Play this faction from now on, with the selected characters if ticked.")));
            lines.Add(new(BoxLabel, Loc.Tr("Decline"), Action: ActionPrefix + "decline:" + from, ButtonWidth: 0.3f));
        }

        lines.Add(new(BoxLabel, Loc.Tr("Bring selected characters"), Action: ActionPrefix + "bring", ButtonWidth: 0.7f) { Switched = _bring });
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
            if (offer.To != viewer.Faction)
            {
                lines.Add(new(offer.Name + " > " + FactionLabel(offer.To), Loc.Tr("Withdraw"), Action: ActionPrefix + "property-cancel:" + id,
                    ButtonWidth: 0.3f, Tooltip: preview));
                continue;
            }

            lines.Add(new(FactionLabel(offer.From) + " | " + offer.Name, Loc.Tr("Accept"), Action: ActionPrefix + "property-accept:" + id,
                ButtonWidth: 0.3f, Tooltip: preview));
            lines.Add(new(BoxLabel, Loc.Tr("Decline"), Action: ActionPrefix + "property-decline:" + id, ButtonWidth: 0.3f));
        }
    }

    /// <summary>
    /// The other players the viewer can invite: the search box's line, then those it matches, each with an Invite button (Invited once the viewer
    /// asked), at most <see cref="MaxInviteRows"/> and a line saying how many more match. The search box's line, -1 when nobody can be invited.
    /// </summary>
    int AddInvitable(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot)
    {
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
        bool asked = Asked(snapshot, other.Seat);
        string label = PlayerLabel(other) + " | " + FactionLabel(other.Faction);
        string action = asked ? "asked" : "invite:" + other.Seat.ToString(CultureInfo.InvariantCulture);
        lines.Add(new(label, asked ? Loc.Tr("Invited") : Loc.Tr("Invite"), Action: ActionPrefix + action, ButtonWidth: 0.3f));
    }

    /// <summary>
    /// Whether <paramref name="seat"/>'s player name or its faction's name contains the search text (any, when it is empty).
    /// </summary>
    bool Matches(SeatListing seat)
    {
        string query = Search.Trim();
        if (query.Length == 0) return true;

        return PlayerLabel(seat).Contains(query, StringComparison.OrdinalIgnoreCase)
            || FactionLabel(seat.Faction).Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    #endregion

    #region Invitations from a character's menu

    /// <summary>
    /// The context menu rows that invite the player of <paramref name="target"/>, a character of another human faction, to the viewer's faction in
    /// the free clans mode (docs/simulation.md "Players", Meitou only): Invite to Faction, or with several players in that faction one row naming
    /// each; unavailable once the viewer asked. None for any other character.
    /// </summary>
    internal List<(string Caption, Action Give)> InviteVerbs(CharacterSnapshot target)
    {
        var snapshot = player.Session.CurrentSnapshot;
        var viewer = snapshot.Viewer;
        if (viewer.Mode != PlayerMode.FreeClans || !target.IsPlayer || target.Body is { Dead: true }) return [];

        var seats = snapshot.Players.Where(p => p.Faction == target.Faction && Invitable(viewer, p)).ToList();
        return [.. seats.Select(seat => InviteVerb(snapshot, seat, seats.Count == 1))];
    }

    /// <summary>
    /// The row inviting <paramref name="seat"/>: Invite to Faction when it is the only player of its faction (<paramref name="alone"/>; English,
    /// as the other rows, so the mods' row overrides see it so and the menu translates it), else naming it.
    /// </summary>
    (string Caption, Action Give) InviteVerb(WorldSnapshot snapshot, SeatListing seat, bool alone)
    {
        string caption = alone ? "Invite to Faction" : Loc.Tr("Invite {1} to Faction", PlayerLabel(seat));
        string action = ActionPrefix + "invite:" + seat.Seat.ToString(CultureInfo.InvariantCulture);
        return player.ContextMenuWindow.Available(caption, () => Press(action, ""), !Asked(snapshot, seat.Seat));
    }

    /// <summary>
    /// Whether the viewer can invite <paramref name="seat"/>: it plays another faction and is not the host's seat (which keeps its faction).
    /// </summary>
    static bool Invitable(SeatView viewer, SeatListing seat) => seat.Faction != viewer.Faction && seat.Seat != 0;

    /// <summary>
    /// Whether the viewer has an open invitation out to seat <paramref name="seat"/>.
    /// </summary>
    static bool Asked(WorldSnapshot snapshot, int seat)
    {
        var viewer = snapshot.Viewer;
        return viewer.Invites.Any(i => i.From == viewer.SeatId && i.To == seat && i.Expires > snapshot.Tick);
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

    #region Edit boxes

    /// <summary>
    /// The width of the name box, a share of the panel: the row less the button and a gap.
    /// </summary>
    const float NameBoxWidth = 0.93f * (1 - ButtonShare) - 0.02f;

    /// <summary>
    /// The width of the search box, a share of the panel: the whole row.
    /// </summary>
    const float SearchBoxWidth = 0.93f;

    /// <summary>
    /// Puts the edit boxes into the overview layout on the information panel <paramref name="panel"/> at the lines <paramref name="boxes"/> names
    /// (the first line <paramref name="top"/> pixels below the panel's top, each <paramref name="row"/> high), taking out one with no line; the
    /// layout changes only when their places do. The boxes' texts are the screen's, so a move keeps them.
    /// </summary>
    void PutBoxes(UiRect panel, float top, float row, BoxLines boxes)
    {
        var placed = new List<(string Name, float Top, float Width)>();
        if (boxes.Name >= 0) placed.Add((NameBox, top + boxes.Name * row, NameBoxWidth));
        if (boxes.Search >= 0) placed.Add((SearchBox, top + boxes.Search * row, SearchBoxWidth));

        string? place = placed.Count > 0 && panel.Height > 0 && panel.Width > 0 ? Place(panel, row, placed) : null;
        if (place == _boxPlace) return;

        _boxPlace = place;
        var layout = player.FaithfulScreens.Layout("overview");
        var widgets = place is null ? [] : MyGuiTemplates.Expand(new MyGuiLayout(layout.Version, [.. placed.Select(b => Box(panel, row, b))]),
            player.UiResources).Roots;

        MyGuiWidget Put(MyGuiWidget w) => w.Name == "FactionInfoPanel"
            ? w with { Children = [.. w.Children.Where(c => c.Name is not (NameBox or SearchBox)), .. widgets] }
            : w with { Children = [.. w.Children.Select(Put)] };

        player.FaithfulScreens.Replace("overview", layout with { Roots = [.. layout.Roots.Select(Put)] });
    }

    /// <summary>
    /// The boxes' places as the text that says whether one moved.
    /// </summary>
    static string Place(UiRect panel, float row, List<(string Name, float Top, float Width)> placed) =>
        string.Join(";", placed.Select(b => BoxPlace(panel, row, b.Name, b.Top)));

    /// <summary>
    /// One box's place: its name, its top and height as fractions of the panel's height.
    /// </summary>
    static string BoxPlace(UiRect panel, float row, string name, float top) =>
        string.Create(CultureInfo.InvariantCulture, $"{name} {top / panel.Height:0.0000} {row / panel.Height:0.0000}");

    /// <summary>
    /// The edit box widget <paramref name="box"/> over its line: from 3 % of the panel's width, its width a share of the panel's.
    /// </summary>
    static MyGuiWidget Box(UiRect panel, float row, (string Name, float Top, float Width) box)
    {
        var position = new UiRect(0.03f, box.Top / panel.Height, box.Width, row / panel.Height);
        string align = box.Name == SearchBox ? "Left VCenter" : "Center";

        return new MyGuiWidget("EditBox", box.Name, "Kenshi_EditBox", "", "Left Top", position, true,
            new Dictionary<string, string> { ["TextAlign"] = align }, new Dictionary<string, string>(), []);
    }

    #endregion

    #region Presses

    /// <summary>
    /// A press of one of the section's buttons in the overview layout: sends the command it stands for; founding empties the name box. Typing in
    /// the search box changes <see cref="Search"/>.
    /// </summary>
    internal void Action(MyGuiEvent e)
    {
        if (e.Widget == SearchBox && e.Action == "text") Search = e.Text;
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
            case "found":
                player.Say(new ClanFoundCommand(clanName, Selected()) { Tick = tick });
                return true;
            case "leave":
                ConfirmLeave();
                break;
            case "promote" when number >= 0:
                player.Say(new FactionRoleCommand(number, true) { Tick = tick });
                break;
            case "demote" when number >= 0:
                player.Say(new FactionRoleCommand(number, false) { Tick = tick });
                break;
            case "invite" when number >= 0:
                player.Say(new ClanInviteCommand(number) { Tick = tick });
                break;
            case "accept" when number >= 0:
                player.Say(new ClanAcceptCommand(number, _bring ? Selected() : []) { Tick = tick });
                break;
            case "decline" when number >= 0:
                player.Say(new ClanDeclineCommand(number) { Tick = tick });
                break;
            case "bring":
                _bring = !_bring;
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
            default:
                _diplomacy.Press(parts[0], number, tick);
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
    /// Asks whether the viewer means to leave its faction, naming the characters it would take; Leave sends <see cref="ClanLeaveCommand"/>.
    /// </summary>
    void ConfirmLeave()
    {
        var taken = LeaveTakes(player.Session.CurrentSnapshot);
        string names = taken.Count > 0
            ? string.Join(", ", taken.Select(c => c.Name))
            : Loc.Tr("nobody. Select the characters to take with you first.");
        string text = Loc.Tr("Are you sure you want to exit the faction?\nYou will take: {1}", names);
        var ids = taken.Select(c => c.Id).ToList();

        player.Confirm(Loc.Tr("Leave faction"), text, () => player.Say(new ClanLeaveCommand(ids) { Tick = player.Session.CommandTick }),
            yes: Loc.Tr("Leave"), cancel: Loc.Tr("Cancel"));
    }

    /// <summary>
    /// The characters leaving would take, as the server picks them (<c>ClanMembership.Movers</c>): the viewer's selected living characters of its
    /// faction that no other present player of it selects, at most a squad's size, one staying behind when it would take them all.
    /// </summary>
    List<CharacterSnapshot> LeaveTakes(WorldSnapshot snapshot)
    {
        var viewer = snapshot.Viewer;
        var held = snapshot.SeatSelections.Where(s => s.Seat != viewer.SeatId).SelectMany(s => s.Selected).ToHashSet();
        int squadSize = player.SquadWindows.SquadLimits?.Invoke()?.MaxSquadSize ?? int.MaxValue;
        var taken = snapshot.Characters
            .Where(c => c.IsPlayer && c.Selected && c.Faction == viewer.Faction && c.Body is not { Dead: true } && !held.Contains(c.Id))
            .Take(squadSize)
            .ToList();

        return taken.Count >= snapshot.FactionHeads ? [.. taken.Take(Math.Max(0, snapshot.FactionHeads - 1))] : taken;
    }

    /// <summary>
    /// The viewer's selected characters.
    /// </summary>
    List<CharacterId> Selected() =>
        [.. player.Session.CurrentSnapshot.Characters.Where(c => c.IsPlayer && c.Selected).Select(c => c.Id)];

    #endregion
}
