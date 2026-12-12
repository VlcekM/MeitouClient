using System.Globalization;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Factions;

namespace Meitou.Game.Ui;

/// <summary>
/// The war and peace rows of the clan section (<see cref="ClanSection"/>; docs/simulation.md "War and peace", <b>Engine</b>): each other human
/// faction with its treaty and the one button it allows: Declare war (pressed twice, as it cannot be undone alone), Offer peace, Withdraw offer, or
/// Accept peace and Decline for an offer made to the viewer's faction. It reads the snapshot (<see cref="WorldSnapshot.HumanFactions"/>,
/// <see cref="WorldSnapshot.Treaties"/>, <see cref="SeatView.PeaceOffers"/>) and sends <see cref="DiplomacyCommand"/>s.
/// </summary>
sealed class DiplomacySection(PlayerInterface player)
{
    #region Rows

    /// <summary>
    /// The most other factions listed.
    /// </summary>
    const int MaxFactions = 6;

    /// <summary>
    /// The faction a first Declare war press named (its button then asks to confirm); -1 for none.
    /// </summary>
    int _armedWar = -1;

    /// <summary>
    /// Adds the rows under their heading, with each action prefixed by <paramref name="prefix"/>; nothing while there is no other human faction.
    /// </summary>
    internal void Add(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot, string prefix, string boxLabel)
    {
        int own = snapshot.Viewer.Faction;
        var others = snapshot.HumanFactions.Where(f => f.Index != own).Take(MaxFactions).ToList();
        if (others.Count == 0) return;

        lines.Add(new(Loc.Tr("---War and peace---"), "", PlayerInterface.GreyColour));
        foreach (var other in others) AddFaction(lines, snapshot, other.Index, prefix, boxLabel);
    }

    /// <summary>
    /// The row of faction <paramref name="other"/>: its name and treaty with the button its state allows, and Decline under an offer made to the
    /// viewer.
    /// </summary>
    void AddFaction(List<PlayerInterface.HudLine> lines, WorldSnapshot snapshot, int other, string prefix, string boxLabel)
    {
        int own = snapshot.Viewer.Faction;
        string number = other.ToString(CultureInfo.InvariantCulture);
        string name = player.ShownFactionName(other) ?? "";
        var treaty = TreatyOf(snapshot, own, other);
        if (treaty != FactionTreaty.War)
        {
            string caption = _armedWar == other ? Loc.Tr("Confirm war") : Loc.Tr("Declare war");
            lines.Add(new(name + " | " + TreatyName(treaty), caption, Action: prefix + "war:" + number, ButtonWidth: 0.3f,
                Tooltip: Loc.Tr("Declare war on this faction. Peace needs both sides to agree.")));
            return;
        }

        var offers = snapshot.Viewer.PeaceOffers;
        string label = name + " | " + Loc.Tr("At war");
        if (offers.Any(o => o.From == other && o.To == own && o.Expires > snapshot.Tick))
        {
            lines.Add(new(label, Loc.Tr("Accept peace"), Action: prefix + "peace:" + number, ButtonWidth: 0.3f));
            lines.Add(new(boxLabel, Loc.Tr("Decline"), Action: prefix + "peace-decline:" + number, ButtonWidth: 0.3f));
        }
        else if (offers.Any(o => o.From == own && o.To == other && o.Expires > snapshot.Tick))
            lines.Add(new(label, Loc.Tr("Withdraw offer"), Action: prefix + "peace-withdraw:" + number, ButtonWidth: 0.3f));
        else
            lines.Add(new(label, Loc.Tr("Offer peace"), Action: prefix + "peace:" + number, ButtonWidth: 0.3f));
    }

    /// <summary>
    /// The treaty between factions <paramref name="a"/> and <paramref name="b"/> the snapshot shows (neutral unless listed).
    /// </summary>
    static FactionTreaty TreatyOf(WorldSnapshot snapshot, int a, int b)
    {
        foreach (var t in snapshot.Treaties)
        {
            if (t.First == a && t.Second == b || t.First == b && t.Second == a) return t.Treaty;
        }

        return FactionTreaty.Neutral;
    }

    /// <summary>
    /// How a treaty other than war is named.
    /// </summary>
    static string TreatyName(FactionTreaty treaty) => treaty == FactionTreaty.Allied ? Loc.Tr("Allied") : Loc.Tr("Neutral");

    #endregion

    #region Presses

    /// <summary>
    /// A press of a row's button, <paramref name="verb"/> on faction <paramref name="faction"/>: sends its command (Declare war on the second press);
    /// false for a verb that is not this section's.
    /// </summary>
    internal bool Press(string verb, int faction, long tick)
    {
        if (faction < 0) return false;

        if (verb != "war") _armedWar = -1;
        switch (verb)
        {
            case "war" when _armedWar != faction:
                _armedWar = faction;
                return true;
            case "war":
                _armedWar = -1;
                player.Say(new DeclareWarCommand(faction) { Tick = tick });
                return true;
            case "peace":
                player.Say(new OfferPeaceCommand(faction) { Tick = tick });
                return true;
            case "peace-withdraw":
                player.Say(new WithdrawPeaceCommand(faction) { Tick = tick });
                return true;
            case "peace-decline":
                player.Say(new DeclinePeaceCommand(faction) { Tick = tick });
                return true;
            default:
                return false;
        }
    }

    #endregion
}
