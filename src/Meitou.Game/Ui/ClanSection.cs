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
/// invitations the viewer holds (Accept, Decline, bringing the selected characters when ticked), the other players to invite and Leave for a faction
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
    /// The prefix of the buttons' actions; the verb and the seat follow ("clan:invite:3").
    /// </summary>
    const string ActionPrefix = "clan:";

    /// <summary>
    /// The most other players listed to invite and the most invitations listed.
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
    /// Where the name box was put into the overview layout (fractions of the information panel); put there again when the panel moves it.
    /// </summary>
    string? _boxPlace;

    /// <summary>
    /// The war and peace rows.
    /// </summary>
    readonly DiplomacySection _diplomacy = new(player);

    #endregion

    #region Content

    /// <summary>
    /// Adds the section over the information panel <paramref name="info"/> when the session has several players; the height it takes (the
    /// panel's other lines start below it), 0 when it is not shown.
    /// </summary>
    internal float AddContent(List<UiControl> controls, UiControl info, float scale)
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (!Shown(snapshot))
        {
            PutNameBox(info.Bounds, null);
            return 0;
        }

        var lines = Lines(snapshot, out int boxLine);
        float row = 26 * scale, top = 0.03f * info.Bounds.Height;
        player.AddLines(controls, "FactionInfoPanel", lines, row, player.StandardPixels, top: top);
        PutNameBox(info.Bounds, boxLine < 0 ? null : (top + boxLine * row, row));

        return lines.Count * row + row / 2;
    }

    /// <summary>
    /// Whether the section shows: the session has more than one player.
    /// </summary>
    internal static bool Shown(WorldSnapshot snapshot) => snapshot.Players.Count >= 2;

    /// <summary>
    /// The section's lines; <paramref name="boxLine"/> is the one the name box stands on, -1 for none. A line with an action is a button pressed
    /// through <see cref="Press"/>.
    /// </summary>
    internal List<PlayerInterface.HudLine> Lines(WorldSnapshot snapshot, out int boxLine)
    {
        var viewer = snapshot.Viewer;
        var lines = new List<PlayerInterface.HudLine> { new(Loc.Tr("---Clan---"), "", PlayerInterface.GreyColour) };
        lines.Add(new(Loc.Tr("Your faction"), FactionLabel(viewer.Faction)));
        lines.Add(new(Loc.Tr("Players"), string.Join(", ", snapshot.Players.Where(p => p.Faction == viewer.Faction).Select(PlayerLabel))));
        AddPropertyOffers(lines, snapshot);

        boxLine = -1;
        if (viewer.Mode != PlayerMode.FreeClans)
        {
            lines.Add(new(Loc.Tr("Clans need the free clans mode."), "", PlayerInterface.GreyColour));
            return lines;
        }

        lines.Add(new(Loc.Tr("Clan name"), "", PlayerInterface.GreyColour));
        boxLine = lines.Count;
        lines.Add(new(BoxLabel, Loc.Tr("Found clan"), Action: ActionPrefix + "found", ButtonWidth: ButtonShare,
            Tooltip: Loc.Tr("Found a clan of the selected characters and play it.")));
        AddLeave(lines, snapshot);
        AddInvitations(lines, snapshot);
        AddInvitable(lines, snapshot);
        _diplomacy.Add(lines, snapshot, ActionPrefix, BoxLabel);

        return lines;
    }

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
    /// The other players not in the viewer's faction, each with an Invite button (Invited once the viewer asked).
    /// </summary>
    void AddInvitable(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot)
    {
        var viewer = snapshot.Viewer;
        var others = snapshot.Players.Where(p => p.Faction != viewer.Faction && p.Seat != 0).Take(MaxInviteRows).ToList();
        if (others.Count == 0) return;

        lines.Add(new(Loc.Tr("---Invite a player---"), "", PlayerInterface.GreyColour));
        foreach (var other in others)
        {
            bool asked = viewer.Invites.Any(i => i.From == viewer.SeatId && i.To == other.Seat && i.Expires > snapshot.Tick);
            string label = PlayerLabel(other) + " | " + FactionLabel(other.Faction);
            lines.Add(new(label, asked ? Loc.Tr("Invited") : Loc.Tr("Invite"),
                Action: ActionPrefix + (asked ? "asked" : "invite:" + other.Seat.ToString(CultureInfo.InvariantCulture)), ButtonWidth: 0.3f));
        }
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

    #region Name box

    /// <summary>
    /// Puts the name box into the overview layout on the information panel <paramref name="panel"/> at the line given by <paramref name="line"/>
    /// (its top below the panel's and its height, pixels), or takes it out for none; the layout changes only when its place does.
    /// </summary>
    void PutNameBox(UiRect panel, (float Top, float Height)? line)
    {
        string? place = line is { } at && panel.Height > 0 && panel.Width > 0 ? Place(panel, at) : null;
        if (place == _boxPlace) return;

        _boxPlace = place;
        var layout = player.FaithfulScreens.Layout("overview");
        var box = place is null ? null : MyGuiTemplates.Expand(new MyGuiLayout(layout.Version, [Box(panel, line!.Value)]), player.UiResources).Roots[0];

        MyGuiWidget Put(MyGuiWidget w) => w.Name == "FactionInfoPanel"
            ? w with { Children = [.. w.Children.Where(c => c.Name != NameBox), .. box is null ? [] : new[] { box }] }
            : w with { Children = [.. w.Children.Select(Put)] };

        player.FaithfulScreens.Replace("overview", layout with { Roots = [.. layout.Roots.Select(Put)] });
    }

    /// <summary>
    /// The box's place as the text that says whether it moved.
    /// </summary>
    static string Place(UiRect panel, (float Top, float Height) line) =>
        string.Create(CultureInfo.InvariantCulture, $"{line.Top / panel.Height:0.0000} {line.Height / panel.Height:0.0000}");

    /// <summary>
    /// The edit box widget over the line's label column: from 3 % of the panel's width, as wide as the row less the button and a gap.
    /// </summary>
    static MyGuiWidget Box(UiRect panel, (float Top, float Height) line)
    {
        float width = 0.93f * (1 - ButtonShare) - 0.02f;
        var position = new UiRect(0.03f, line.Top / panel.Height, width, line.Height / panel.Height);

        return new MyGuiWidget("EditBox", NameBox, "Kenshi_EditBox", "", "Left Top", position, true,
            new Dictionary<string, string> { ["TextAlign"] = "Center" }, new Dictionary<string, string>(), []);
    }

    #endregion

    #region Presses

    /// <summary>
    /// A press of one of the section's buttons in the overview layout: sends the command it stands for; founding empties the name box.
    /// </summary>
    internal void Action(MyGuiEvent e)
    {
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
                player.Say(new ClanLeaveCommand(Selected()) { Tick = tick });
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
    /// The viewer's selected characters.
    /// </summary>
    List<CharacterId> Selected() =>
        [.. player.Session.CurrentSnapshot.Characters.Where(c => c.IsPlayer && c.Selected).Select(c => c.Id)];

    #endregion
}
